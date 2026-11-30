using System.Globalization;

namespace FrameForge.Core;

public enum RegHive { CurrentUser, LocalMachine }

public enum RegKind { DWord, QWord, String, ExpandString, Binary }

/// <summary>Значение реестра в сериализуемом виде. DWord/QWord — десятичный текст без знака, Binary — HEX.</summary>
public sealed record RegValue(RegKind Kind, string Text)
{
    public static RegValue DWord(uint v) => new(RegKind.DWord, v.ToString(CultureInfo.InvariantCulture));
    public static RegValue QWord(ulong v) => new(RegKind.QWord, v.ToString(CultureInfo.InvariantCulture));
    public static RegValue Str(string s) => new(RegKind.String, s);
    public static RegValue Expand(string s) => new(RegKind.ExpandString, s);
    public static RegValue Binary(byte[] b) => new(RegKind.Binary, Convert.ToHexString(b));

    public uint AsDWord() => uint.Parse(Text, CultureInfo.InvariantCulture);
    public ulong AsQWord() => ulong.Parse(Text, CultureInfo.InvariantCulture);
    public byte[] AsBytes() => Convert.FromHexString(Text);

    public string Display() => Kind switch
    {
        RegKind.DWord => $"REG_DWORD {Text}",
        RegKind.QWord => $"REG_QWORD {Text}",
        RegKind.String => $"REG_SZ \"{Text}\"",
        RegKind.ExpandString => $"REG_EXPAND_SZ \"{Text}\"",
        _ => $"REG_BINARY {Text}"
    };
}

public interface IRegistryStore
{
    RegValue? GetValue(RegHive hive, string subKey, string name);
    void SetValue(RegHive hive, string subKey, string name, RegValue value);
    /// <returns>true, если значение существовало и было удалено.</returns>
    bool DeleteValue(RegHive hive, string subKey, string name);
    bool KeyExists(RegHive hive, string subKey);
    IReadOnlyList<string> GetValueNames(RegHive hive, string subKey);
    IReadOnlyList<string> GetSubKeyNames(RegHive hive, string subKey);
}

public static class RegistryPaths
{
    public static string HiveName(RegHive h) => h == RegHive.CurrentUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";
    public static string Describe(RegHive h, string subKey, string name) =>
        $"{HiveName(h)}\\{subKey}\\{(name.Length == 0 ? "(По умолчанию)" : name)}";
}

/// <summary>Реестр в памяти: для тестов и режима демонстрации. Не трогает систему.</summary>
public sealed class InMemoryRegistryStore : IRegistryStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, RegValue> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Если вернёт true — SetValue бросит исключение (имитация отказа записи).</summary>
    public Func<RegHive, string, string, bool>? FailWrite { get; set; }

    private static string Norm(string s) => s.Trim('\\');
    private static string K(RegHive h, string key, string name) => $"{h}|{Norm(key)}|{name}";

    public RegValue? GetValue(RegHive hive, string subKey, string name)
    {
        lock (_gate) return _values.TryGetValue(K(hive, subKey, name), out var v) ? v : null;
    }

    public void SetValue(RegHive hive, string subKey, string name, RegValue value)
    {
        if (FailWrite?.Invoke(hive, subKey, name) == true)
            throw new UnauthorizedAccessException($"Отказ записи (тест): {subKey}\\{name}");
        lock (_gate)
        {
            _values[K(hive, subKey, name)] = value;
            AddKeyChain(hive, subKey);
        }
    }

    public bool DeleteValue(RegHive hive, string subKey, string name)
    {
        lock (_gate) return _values.Remove(K(hive, subKey, name));
    }

    public bool KeyExists(RegHive hive, string subKey)
    {
        lock (_gate) return _keys.Contains($"{hive}|{Norm(subKey)}");
    }

    public IReadOnlyList<string> GetValueNames(RegHive hive, string subKey)
    {
        var prefix = $"{hive}|{Norm(subKey)}|";
        lock (_gate)
            return _values.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(k => k.Substring(prefix.Length)).ToList();
    }

    public IReadOnlyList<string> GetSubKeyNames(RegHive hive, string subKey)
    {
        var prefix = $"{hive}|{Norm(subKey)}\\";
        lock (_gate)
            return _keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(k => k.Substring(prefix.Length))
                .Where(rest => rest.Length > 0 && !rest.Contains('\\')).ToList();
    }

    public void CreateKey(RegHive hive, string subKey) { lock (_gate) AddKeyChain(hive, subKey); }

    private void AddKeyChain(RegHive hive, string subKey)
    {
        var parts = Norm(subKey).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var cur = "";
        foreach (var p in parts)
        {
            cur = cur.Length == 0 ? p : cur + "\\" + p;
            _keys.Add($"{hive}|{cur}");
        }
    }
}
