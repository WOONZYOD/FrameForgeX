using FrameForge.Benchmark;
using FrameForge.BackupRestore;
using FrameForge.Cleanup;
using FrameForge.Core;
using FrameForge.FortniteIntegration;
using FrameForge.HardwareMonitoring;
using FrameForge.ProcessManager;
using System.Diagnostics;
using FrameForge.Tweaks;
using Xunit;

namespace FrameForge.Tests;

public class FortnitePresetTests
{
    [Fact]
    public void PotatoMaximumFps_UsesMinimumViewDistanceAndKeepsFull3DResolution()
    {
        var profile = PotatoMaximumFpsProfile.Create();
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sg.ResolutionQuality"] = "100.000000",
            ["sg.ViewDistanceQuality"] = "0",
            ["sg.ShadowQuality"] = "0",
            ["sg.EffectsQuality"] = "0",
            ["sg.PostProcessQuality"] = "0",
            ["sg.TextureQuality"] = "0",
            ["sg.AntiAliasingQuality"] = "0",
            ["sg.FoliageQuality"] = "0",
            ["sg.ShadingQuality"] = "0",
            ["bUseVSync"] = "False",
        };

        Assert.Equal(expected.Count, profile.Settings.Count);
        foreach (var setting in expected)
            Assert.Equal(setting.Value, profile.Settings.Single(x => x.Key.Equals(setting.Key, StringComparison.OrdinalIgnoreCase)).Value);

        Assert.True(profile.ControlsFpsLimit);
        Assert.All(profile.Settings, s => Assert.False(string.IsNullOrWhiteSpace(s.Key)));
        Assert.Equal(profile.Settings.Count, profile.Settings.Select(s => s.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}

public class StatsTests
{
    [Fact]
    public void Median_OfOddList_IsMiddle() => Assert.Equal(3, StatsMath.Median(new double[] { 5, 1, 3 }));

    [Fact]
    public void Bytes_FormatsUnits() => Assert.Contains("ГБ", StatsMath.Bytes(3L * 1024 * 1024 * 1024));
}

public class FrameAnalyzerTests
{
    [Fact]
    public void ConstantFrames_GiveExpectedFps()
    {
        var s = FrameAnalyzer.Analyze(Enumerable.Repeat(16.6667, 600).ToList())!;
        Assert.Equal(60.0, s.AvgFps, 1);
        Assert.Equal(60.0, s.Low1Fps, 1);
        Assert.Equal(0, s.StutterCount);
        Assert.Equal(0, s.PacingMeanAbsDiffMs, 3);
    }

    [Fact]
    public void Stutters_LowerLowsAndAreCounted()
    {
        var ft = Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(100.0, 10)).ToList();
        var s = FrameAnalyzer.Analyze(ft)!;
        Assert.True(s.Low1Fps < 15);
        Assert.Equal(10, s.StutterCount);
        Assert.True(s.Low01Fps <= s.Low1Fps);
    }

    [Fact]
    public void TooFewFrames_ReturnsNull() => Assert.Null(FrameAnalyzer.Analyze(new[] { 16.0 }));

    [Fact]
    public void InvalidValues_AreIgnored()
    {
        var s = FrameAnalyzer.Analyze(new[] { 10.0, double.NaN, -5, 0, 10.0, 10.0 })!;
        Assert.Equal(3, s.Frames);
    }
}

public class PresentMonCsvTests
{
    [Fact]
    public void Parse_ReadsMsBetweenPresents_AndFiltersProcess()
    {
        var csv = "Application,ProcessID,MsBetweenPresents\nFortniteClient-Win64-Shipping.exe,1,16.5\nchrome.exe,2,5\nFortniteClient-Win64-Shipping.exe,1,17.5\n";
        var r = PresentMonCsv.Parse(new StringReader(csv), "FortniteClient-Win64-Shipping");
        Assert.True(r.Success);
        Assert.Equal(new[] { 16.5, 17.5 }, r.Value!.ToArray());
    }

    [Fact]
    public void Parse_WithoutKnownColumn_Fails()
    {
        var r = PresentMonCsv.Parse(new StringReader("A,B\n1,2\n"));
        Assert.False(r.Success);
    }

    [Fact]
    public void Parse_WithProcessFilterButNoProcessColumn_FailsInsteadOfMixingProcesses()
    {
        var csv = "FrameTime,PID\n16.5,1\n17.5,1\n";
        var r = PresentMonCsv.Parse(new StringReader(csv), "FortniteClient-Win64-Shipping");
        Assert.False(r.Success);
        Assert.Contains("нет столбца", r.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public class BenchmarkComparisonTests
{
    [Fact]
    public void DifferentProfiles_AreReportedAsDifferentConditions()
    {
        var stats = FrameAnalyzer.Analyze(new[] { 16.0, 16.0, 16.0 })!;
        var before = new BenchmarkRun("before", "До", DateTimeOffset.UtcNow,
            new BenchmarkConditions("Одна сцена", "1920x1080", "DX12", "Без лимита", "Balanced", 60), stats, null, null);
        var after = new BenchmarkRun("after", "После", DateTimeOffset.UtcNow,
            new BenchmarkConditions("Одна сцена", "1920x1080", "DX12", "Без лимита", "Potato", 60), stats, null, null);

        var result = BenchmarkComparison.Compare(before, after);
        Assert.Contains(result.Warnings, w => w.Contains("профиль", StringComparison.OrdinalIgnoreCase));
    }
}

public class ProcessIdentityTests
{
    [Fact]
    public void CurrentProcess_MatchesItsExactStartTime()
    {
        using var current = Process.GetCurrentProcess();
        Assert.True(new SystemProcessControl().IsSameProcess(current.Id, current.StartTime));
    }

    [Fact]
    public void MissingOrDifferentStartTime_IsRejected()
    {
        using var current = Process.GetCurrentProcess();
        var control = new SystemProcessControl();
        Assert.False(control.IsSameProcess(current.Id, null));
        Assert.False(control.IsSameProcess(current.Id, current.StartTime.AddSeconds(5)));
    }
}

public class LeakDetectorTests
{
    [Fact]
    public void SteadyGrowth_IsSuspected()
    {
        var t0 = DateTimeOffset.UtcNow;
        var series = Enumerable.Range(0, 30).Select(i => (t0.AddMinutes(i), 1e9 + i * 50.0 * 1024 * 1024)).ToList();
        Assert.True(LeakDetector.Analyze(series).Suspected);
    }

    [Fact]
    public void FlatSeries_IsNotSuspected()
    {
        var t0 = DateTimeOffset.UtcNow;
        var series = Enumerable.Range(0, 30).Select(i => (t0.AddMinutes(i), 1e9 + (i % 2) * 1e6)).ToList();
        Assert.False(LeakDetector.Analyze(series).Suspected);
    }

    [Fact]
    public void ShortObservation_GivesNoVerdict()
    {
        var t0 = DateTimeOffset.UtcNow;
        var series = Enumerable.Range(0, 12).Select(i => (t0.AddSeconds(i * 5), 1e9 + i * 1e8)).ToList();
        Assert.False(LeakDetector.Analyze(series).Suspected);
    }
}

public class BottleneckTests
{
    private static List<MonitorSample> Make(double cpu, double gpu) =>
        Enumerable.Range(0, 20).Select(i => new MonitorSample { CpuTotalPct = cpu, GpuUtilPct = gpu }).ToList();

    [Fact] public void HighGpu_IsGpuBound() => Assert.Equal(BottleneckKind.GpuBound, BottleneckAnalyzer.Analyze(Make(40, 98)).Kind);
    [Fact] public void HighCpuLowGpu_IsCpuBound() => Assert.Equal(BottleneckKind.CpuBound, BottleneckAnalyzer.Analyze(Make(95, 60)).Kind);
    [Fact] public void FewSamples_IsInsufficient() => Assert.Equal(BottleneckKind.Insufficient, BottleneckAnalyzer.Analyze(Make(50, 50).Take(3).ToList()).Kind);
}

public class CleanupSafetyTests
{
    [Fact]
    public void DriveRoot_IsDangerous() => Assert.True(CleanupSafety.IsDangerousRoot(Path.GetPathRoot(Path.GetTempPath())!));

    [Fact]
    public void UserProfile_IsDangerous() => Assert.True(CleanupSafety.IsDangerousRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

    [Fact]
    public void SiblingWithSamePrefix_IsNotInside()
    {
        var root = Path.Combine(Path.GetTempPath(), "ff_root");
        Assert.True(CleanupSafety.IsInside(root, Path.Combine(root, "a", "b.tmp")));
        Assert.False(CleanupSafety.IsInside(root, root + "_evil" + Path.DirectorySeparatorChar + "x.tmp"));
    }

    [Fact]
    public void ExistingFileInsideNormalRoot_IsSafe()
    {
        var root = Path.Combine(Path.GetTempPath(), "ff_safe_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "cache.tmp");
        File.WriteAllText(file, "x");
        try { Assert.True(CleanupSafety.IsPathSafe(root, file)); }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SymlinkRoot_IsRejectedWhenPlatformAllowsCreatingIt()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "ff_link_" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(baseDir, "target");
        var link = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "cache.tmp"), "x");
        try
        {
            try { Directory.CreateSymbolicLink(link, target); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException or IOException) { return; }
            Assert.False(CleanupSafety.IsPathSafe(link, Path.Combine(link, "cache.tmp")));
        }
        finally
        {
            try { if (Directory.Exists(link)) Directory.Delete(link); } catch { }
            try { Directory.Delete(baseDir, true); } catch { }
        }
    }
}

public class StartupApprovedTests
{
    [Fact] public void OddFirstByte_MeansDisabled() => Assert.False(StartupApprovedKeys.IsEnabled(RegValue.Binary(new byte[] { 3, 0, 0, 0 })));
    [Fact] public void EvenFirstByte_MeansEnabled() => Assert.True(StartupApprovedKeys.IsEnabled(RegValue.Binary(new byte[] { 2, 0, 0, 0 })));
    [Fact] public void MissingValue_MeansEnabled() => Assert.True(StartupApprovedKeys.IsEnabled(null));
}

public class IniDocumentTests
{
    [Fact]
    public void TrySet_ChangesOnlyExistingKey_AndKeepsOtherLines()
    {
        var doc = IniDocument.Parse("[Section]\r\nA=1\r\n; comment\r\nB=2\r\n");
        Assert.True(doc.TrySet("A", "9", "Section"));
        Assert.False(doc.TrySet("Missing", "1", "Section"));
        var text = doc.ToText();
        Assert.Contains("A=9", text);
        Assert.Contains("; comment", text);
        Assert.DoesNotContain("Missing", text);
    }

    [Fact]
    public void Restore_PreservesExistingReadOnlyAttribute()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ff_fortnite_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var config = Path.Combine(dir, "GameUserSettings.ini");
        var backupPath = Path.Combine(dir, "backup.ini");
        File.WriteAllText(config, "Current=1");
        File.WriteAllText(backupPath, "Previous=1");
        try
        {
            File.SetAttributes(config, File.GetAttributes(config) | FileAttributes.ReadOnly);
            var service = new FortniteSettingsService(config, Path.Combine(dir, "backups"), new MemoryLog(), () => false);
            var result = service.Restore(new FortniteBackup(backupPath, DateTimeOffset.UtcNow, "test"), new UserConfirmation(true));
            Assert.True(result.Success, result.Message);
            Assert.True((File.GetAttributes(config) & FileAttributes.ReadOnly) != 0);
            Assert.Equal("Previous=1", File.ReadAllText(config));
        }
        finally
        {
            try { File.SetAttributes(config, FileAttributes.Normal); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

public class TweakEngineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ff_test_" + Guid.NewGuid().ToString("N"));
    private readonly InMemoryRegistryStore _reg = new();
    private readonly MemoryLog _log = new();

    private sealed class FakePower : IPowerPlanService
    {
        public string? GetActiveSchemeGuid() => "381b4222-f694-41f0-9685-ff5bb260df2e";
        public IReadOnlyList<PowerScheme> List() => Array.Empty<PowerScheme>();
        public OperationResult SetActive(string guid) => OperationResult.Ok();
    }

    public TweakEngineTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private TweakEngine Engine(bool admin = false) =>
        new(_reg, new FakePower(), new FixedElevation(admin), new ChangeHistoryStore(Path.Combine(_dir, "h.db")), _log, null, null, _dir);

    [Fact]
    public async Task Apply_WithoutConfirmation_ChangesNothing()
    {
        var e = Engine(); var d = TweakCatalog.Find("gaming.gamemode.on")!;
        var r = await e.ApplyAsync(d, UserConfirmation.Denied);
        Assert.False(r.Success);
        Assert.Empty(_reg.GetValueNames(RegHive.CurrentUser, @"Software\Microsoft\GameBar"));
    }

    [Fact]
    public async Task Apply_ThenRollback_RestoresPreviousState()
    {
        var e = Engine(); var d = TweakCatalog.Find("gaming.gamemode.on")!;
        _reg.SetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode", RegValue.DWord(0));
        var r = await e.ApplyAsync(d, new UserConfirmation(true));
        Assert.True(r.Success, r.Message);
        Assert.Equal(1u, _reg.GetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode")!.AsDWord());

        var back = await e.RollbackAsync(r.Value!.ChangeId, new UserConfirmation(true));
        Assert.True(back.Success, back.Message);
        Assert.Equal(0u, _reg.GetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode")!.AsDWord());
        Assert.Null(_reg.GetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"));
    }

    [Fact]
    public async Task FailedWrite_RestoresAndReportsFailure()
    {
        var e = Engine(); var d = TweakCatalog.Find("gaming.gamemode.on")!;
        _reg.SetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode", RegValue.DWord(0));
        _reg.FailWrite = (_, _, name) => name == "AutoGameModeEnabled";
        var r = await e.ApplyAsync(d, new UserConfirmation(true));
        Assert.False(r.Success);
        Assert.Equal(0u, _reg.GetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode")!.AsDWord());
    }

    [Fact]
    public async Task RollbackAll_IncludesPendingRecordLeftByInterruptedOperation()
    {
        const string key = @"Software\FrameForge\Interrupted";
        _reg.SetValue(RegHive.CurrentUser, key, "Value", RegValue.DWord(2));
        var history = new ChangeHistoryStore(Path.Combine(_dir, "h.db"));
        var record = new ChangeRecord
        {
            ChangeId = Guid.NewGuid().ToString("N"), TweakId = "test.interrupted", Description = "Прерванная операция",
            CreatedUtc = DateTimeOffset.UtcNow, Status = ChangeStatus.Pending,
            Registry = new() { new RegistrySnapshot(RegHive.CurrentUser, key, "Value", RegValue.DWord(1)) }
        };
        history.Save(record);

        var result = await Engine().RollbackAllAsync(new UserConfirmation(true));

        Assert.True(result.Success, result.Message);
        Assert.Equal(1u, _reg.GetValue(RegHive.CurrentUser, key, "Value")!.AsDWord());
        Assert.Equal(ChangeStatus.RolledBack, history.Get(record.ChangeId)!.Status);
    }

    [Fact]
    public async Task FailedAutomaticRollback_IsMarkedRecoverableAndRollbackAllRetriesIt()
    {
        var d = TweakCatalog.Find("gaming.gamemode.on")!;
        _reg.SetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode", RegValue.DWord(0));
        bool secondWriteFailed = false;
        _reg.FailWrite = (_, _, name) =>
        {
            if (name == "AutoGameModeEnabled") { secondWriteFailed = true; return true; }
            return secondWriteFailed && name == "AllowAutoGameMode";
        };

        var engine = Engine();
        var applied = await engine.ApplyAsync(d, new UserConfirmation(true));
        Assert.False(applied.Success);
        var failed = engine.History().Single(h => h.TweakId == d.Id);
        Assert.Equal(ChangeStatus.RollbackFailed, failed.Status);

        _reg.FailWrite = null;
        var rollback = await engine.RollbackAllAsync(new UserConfirmation(true));
        Assert.True(rollback.Success, rollback.Message);
        Assert.Equal(0u, _reg.GetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode")!.AsDWord());
        Assert.Null(_reg.GetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"));
    }

    [Fact]
    public void Catalog_HasUniqueIds_AndNoDefenderOrFirewallTweaks()
    {
        Assert.Equal(TweakCatalog.All.Count, TweakCatalog.All.Select(t => t.Id).Distinct().Count());
        foreach (var t in TweakCatalog.All.Where(t => t.IsApplicable))
            foreach (var c in t.Changes)
            {
                var path = c.SubKey.ToLowerInvariant();
                Assert.DoesNotContain("windows defender", path);
                Assert.DoesNotContain("firewall", path);
                Assert.DoesNotContain("wuauserv", path);
                Assert.False(path.Contains(@"policies\system") && c.Name.Equals("EnableLUA", StringComparison.OrdinalIgnoreCase));
            }
    }

    [Fact]
    public void Profiles_ReferenceExistingTweaks()
    {
        foreach (var p in TweakProfiles.All)
            foreach (var id in p.TweakIds) Assert.NotNull(TweakCatalog.Find(id));
    }
}
