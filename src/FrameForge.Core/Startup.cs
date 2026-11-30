namespace FrameForge.Core;

public static class StartupApprovedKeys
{
    public static (RegHive Hive, string Key, bool NeedsAdmin) For(StartupSource s) => s switch
    {
        StartupSource.RunHkcu => (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", false),
        StartupSource.RunHklm => (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true),
        StartupSource.RunHklm32 => (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32", true),
        StartupSource.FolderUser => (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", false),
        _ => (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", true),
    };

    /// <summary>Первый байт нечётный (03) — элемент отключён, чётный (02/06) — включён.</summary>
    public static bool IsEnabled(RegValue? approved) =>
        approved is not { Kind: RegKind.Binary } || approved.AsBytes().Length == 0 || (approved.AsBytes()[0] & 1) == 0;
}
