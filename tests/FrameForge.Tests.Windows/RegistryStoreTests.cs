using FrameForge.Core;
using FrameForge.Windows;
using Microsoft.Win32;
using Xunit;

namespace FrameForge.Tests.Windows;

/// <summary>Работают с реальным реестром, но только в отдельной ветке HKCU\Software\FrameForgeTests (удаляется после теста).</summary>
public class RegistryStoreTests : IDisposable
{
    private const string Root = @"Software\FrameForgeTests";
    private readonly WindowsRegistryStore _store = new();
    public void Dispose() { try { Registry.CurrentUser.DeleteSubKeyTree(Root, false); } catch { } }

    [Fact]
    public void DWord_RoundTrip()
    {
        _store.SetValue(RegHive.CurrentUser, Root, "V", RegValue.DWord(7));
        Assert.Equal(7u, _store.GetValue(RegHive.CurrentUser, Root, "V")!.AsDWord());
    }

    [Fact]
    public void Delete_RemovesValue()
    {
        _store.SetValue(RegHive.CurrentUser, Root, "V", RegValue.Str("x"));
        Assert.True(_store.DeleteValue(RegHive.CurrentUser, Root, "V"));
        Assert.Null(_store.GetValue(RegHive.CurrentUser, Root, "V"));
    }

    [Fact]
    public void Binary_RoundTrip()
    {
        _store.SetValue(RegHive.CurrentUser, Root, "B", RegValue.Binary(new byte[] { 3, 0, 1 }));
        Assert.Equal(new byte[] { 3, 0, 1 }, _store.GetValue(RegHive.CurrentUser, Root, "B")!.AsBytes());
    }
}
