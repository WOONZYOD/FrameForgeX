using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using FrameForge.Core;
using Microsoft.Win32;

namespace FrameForge.Windows;

public sealed class WindowsRegistryStore : IRegistryStore
{
    private static RegistryKey Base(RegHive h) => h == RegHive.CurrentUser ? Registry.CurrentUser : Registry.LocalMachine;

    public RegValue? GetValue(RegHive hive, string subKey, string name)
    {
        using var k = Base(hive).OpenSubKey(subKey, false);
        if (k is null) return null;
        var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (v is null) return null;
        return k.GetValueKind(name) switch
        {
            RegistryValueKind.DWord => RegValue.DWord(unchecked((uint)(int)v)),
            RegistryValueKind.QWord => RegValue.QWord(unchecked((ulong)(long)v)),
            RegistryValueKind.String => RegValue.Str((string)v),
            RegistryValueKind.ExpandString => RegValue.Expand((string)v),
            RegistryValueKind.Binary => RegValue.Binary((byte[])v),
            // Неподдерживаемые типы НЕ считаются «отсутствующим значением»: иначе откат мог бы удалить чужие данные.
            var other => throw new NotSupportedException($"Тип значения реестра {other} не поддерживается: {subKey}\\{name}")
        };
    }

    public void SetValue(RegHive hive, string subKey, string name, RegValue value)
    {
        using var k = Base(hive).CreateSubKey(subKey, true) ?? throw new InvalidOperationException("Не удалось открыть/создать раздел " + subKey);
        switch (value.Kind)
        {
            case RegKind.DWord: k.SetValue(name, unchecked((int)value.AsDWord()), RegistryValueKind.DWord); break;
            case RegKind.QWord: k.SetValue(name, unchecked((long)value.AsQWord()), RegistryValueKind.QWord); break;
            case RegKind.String: k.SetValue(name, value.Text, RegistryValueKind.String); break;
            case RegKind.ExpandString: k.SetValue(name, value.Text, RegistryValueKind.ExpandString); break;
            default: k.SetValue(name, value.AsBytes(), RegistryValueKind.Binary); break;
        }
    }

    public bool DeleteValue(RegHive hive, string subKey, string name)
    {
        using var k = Base(hive).OpenSubKey(subKey, true);
        if (k is null || k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is null) return false;
        k.DeleteValue(name, false);
        return true;
    }

    public bool KeyExists(RegHive hive, string subKey)
    {
        using var k = Base(hive).OpenSubKey(subKey, false);
        return k is not null;
    }

    public IReadOnlyList<string> GetValueNames(RegHive hive, string subKey)
    {
        using var k = Base(hive).OpenSubKey(subKey, false);
        return k?.GetValueNames() ?? Array.Empty<string>();
    }

    public IReadOnlyList<string> GetSubKeyNames(RegHive hive, string subKey)
    {
        using var k = Base(hive).OpenSubKey(subKey, false);
        return k?.GetSubKeyNames() ?? Array.Empty<string>();
    }
}

public sealed class WindowsElevation : IElevation
{
    public bool IsAdministrator
    {
        get
        {
            try { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }
    }
}

internal static class Exec
{
    public static (int Exit, string Output) Run(string exe, string args, int timeoutMs = 15000)
    {
        var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var oem = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            psi.StandardOutputEncoding = oem; psi.StandardErrorEncoding = oem;
        }
        catch { }
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить " + exe);
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } throw new TimeoutException(exe + " не ответил за отведённое время."); }
        return (p.ExitCode, stdout.Result + stderr.Result);
    }
}

public sealed class WindowsPowerPlanService : IPowerPlanService
{
    private static readonly Regex GuidRx = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    public string? GetActiveSchemeGuid()
    {
        try { var (code, o) = Exec.Run("powercfg", "/getactivescheme"); var m = GuidRx.Match(o); return code == 0 && m.Success ? m.Value.ToLowerInvariant() : null; }
        catch { return null; }
    }

    public IReadOnlyList<PowerScheme> List()
    {
        var list = new List<PowerScheme>();
        try
        {
            var (_, o) = Exec.Run("powercfg", "/list");
            foreach (var line in o.Split('\n'))
            {
                var m = GuidRx.Match(line);
                if (!m.Success) continue;
                var nm = Regex.Match(line, @"\(([^)]*)\)");
                list.Add(new PowerScheme(m.Value.ToLowerInvariant(), nm.Success ? nm.Groups[1].Value : m.Value, line.TrimEnd().EndsWith("*")));
            }
        }
        catch { }
        return list;
    }

    public OperationResult SetActive(string guid)
    {
        if (!GuidRx.IsMatch(guid)) return OperationResult.Fail("Некорректный GUID схемы питания.");
        if (!List().Any(s => s.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase)))
            return OperationResult.Fail("Схема питания не найдена в системе (на некоторых ПК она скрыта).");
        try { var (code, o) = Exec.Run("powercfg", "/setactive " + guid); return code == 0 ? OperationResult.Ok() : OperationResult.Fail("powercfg: " + o.Trim()); }
        catch (Exception ex) { return OperationResult.Fail(ex.Message, ex); }
    }
}

public sealed class WindowsRestorePointService : IRestorePointService
{
    public Task<OperationResult> CreateAsync(string description, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            using var cls = new ManagementClass(@"\\.\root\default", "SystemRestore", new ObjectGetOptions());
            var rv = cls.InvokeMethod("CreateRestorePoint", new object[] { description, 12, 100 });
            // Windows по умолчанию создаёт не более одной точки за 24 часа: повторный вызов может ничего не создать.
            return Convert.ToUInt32(rv) == 0
                ? OperationResult.Ok("Запрос на создание точки восстановления выполнен (Windows может пропустить её, если точка уже создавалась в течение 24 часов).")
                : OperationResult.Fail($"Не удалось создать точку восстановления (код {rv}). Защита системы может быть выключена.");
        }
        catch (Exception ex) { return OperationResult.Fail("Точка восстановления недоступна: " + ex.Message, ex); }
    }, ct);
}

public sealed class WindowsServiceCatalog : IServiceCatalog
{
    private readonly WindowsRegistryStore _reg = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

    private static string? Resolve(string? s)
    {
        if (string.IsNullOrEmpty(s) || s[0] != '@') return s;
        var sb = new StringBuilder(512);
        try { return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null; } catch { return null; }
    }

    public IReadOnlyList<ServiceInfo> GetServices()
    {
        var list = new List<ServiceInfo>();
        foreach (var sc in ServiceController.GetServices())
        {
            try
            {
                var key = @"SYSTEM\CurrentControlSet\Services\" + sc.ServiceName;
                string start;
                try { start = sc.StartType.ToString(); } catch { start = "н/д"; }
                var delayed = _reg.GetValue(RegHive.LocalMachine, key, "DelayedAutostart");
                if (start == "Automatic" && delayed is { Kind: RegKind.DWord } d && d.AsDWord() == 1) start = "Automatic (Delayed)";
                var desc = _reg.GetValue(RegHive.LocalMachine, key, "Description")?.Text;
                var img = _reg.GetValue(RegHive.LocalMachine, key, "ImagePath")?.Text;
                bool canStop = false; try { canStop = sc.CanStop; } catch { }
                list.Add(new ServiceInfo(sc.ServiceName, sc.DisplayName, sc.Status.ToString(), start, Resolve(desc),
                    sc.ServicesDependedOn.Select(x => x.ServiceName).ToList(), sc.DependentServices.Select(x => x.ServiceName).ToList(), img, canStop));
            }
            catch { }
            finally { sc.Dispose(); }
        }
        return list;
    }
}

public sealed class WindowsRecycleBin : IRecycleBinService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    public (long Bytes, long Items)? Query()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        try { return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : null; } catch { return null; }
    }

    public OperationResult Empty()
    {
        try
        {
            int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x7); // без подтверждений, окна прогресса и звука
            // 0x8000FFFF-подобные коды и S_FALSE при пустой корзине не считаются ошибкой
            return hr == 0 || hr == 1 ? OperationResult.Ok("Корзина очищена.") : OperationResult.Fail($"Код ошибки 0x{hr:X8}");
        }
        catch (Exception ex) { return OperationResult.Fail(ex.Message, ex); }
    }
}
