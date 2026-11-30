using System.Diagnostics;
using System.Text;
using System.Windows;
using FrameForge.Core;
using FrameForge.Tweaks;

namespace FrameForge.App.Infrastructure;

public interface IDialogService
{
    bool Confirm(string title, string question, string details, string yes = "ДА, ПРИМЕНИТЬ", string no = "НЕТ, ОТМЕНИТЬ");
    void Info(string title, string message);
    /// <summary>Показывает запрос на перезагрузку. Возвращает true, если пользователь выбрал «ПЕРЕЗАГРУЗИТЬ СЕЙЧАС».</summary>
    bool AskReboot();
    string? PickOpenFile(string filter);
    string? PickSaveFile(string filter, string defaultName);
}

public sealed class DialogService : IDialogService
{
    public bool Confirm(string title, string question, string details, string yes = "ДА, ПРИМЕНИТЬ", string no = "НЕТ, ОТМЕНИТЬ") =>
        Application.Current.Dispatcher.Invoke(() =>
        {
            var w = new ConfirmWindow(title, question, details, yes, no);
            if (Application.Current.MainWindow is { IsLoaded: true } owner && !ReferenceEquals(owner, w)) w.Owner = owner;
            return w.ShowDialog() == true;
        });

    public void Info(string title, string message) =>
        Application.Current.Dispatcher.Invoke(() => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information));

    public bool AskReboot()
    {
        var yes = Confirm("Требуется перезагрузка", "Для применения некоторых изменений требуется перезагрузка компьютера.",
            "Компьютер не будет перезагружен без вашего выбора. Сохраните открытые документы перед перезагрузкой.",
            "ПЕРЕЗАГРУЗИТЬ СЕЙЧАС", "ПРИМЕНИТЬ ПОЗЖЕ");
        if (!yes) return false;
        try { Process.Start(new ProcessStartInfo("shutdown", "/r /t 10 /c \"FrameForge: перезагрузка по вашему запросу\"") { CreateNoWindow = true, UseShellExecute = false }); }
        catch { }
        return true;
    }

    public string? PickOpenFile(string filter)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = filter };
        return d.ShowDialog() == true ? d.FileName : null;
    }

    public string? PickSaveFile(string filter, string defaultName)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = defaultName };
        return d.ShowDialog() == true ? d.FileName : null;
    }
}

public static class ConfirmTexts
{
    public static string ForTweak(TweakDefinition d, TweakEvaluation e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"НАСТРОЙКА: {d.Title}  [{d.Id}]");
        sb.AppendLine();
        sb.AppendLine("ЧТО БУДЕТ ИЗМЕНЕНО:");
        sb.AppendLine(d.TechnicalChange);
        sb.AppendLine();
        sb.AppendLine("СЕЙЧАС:"); sb.AppendLine(e.Current);
        sb.AppendLine(); sb.AppendLine("ПОСЛЕ:"); sb.AppendLine(e.Proposed);
        sb.AppendLine();
        sb.AppendLine("РИСКИ: " + d.Risks);
        sb.AppendLine("ПРАВА: " + (d.Rights == RequiredRights.Administrator ? "требуются права администратора" : "права администратора не нужны"));
        if (d.RequiresReboot) sb.AppendLine("ПЕРЕЗАГРУЗКА: потребуется (автоматически выполнена не будет).");
        sb.AppendLine();
        sb.AppendLine("РЕЗЕРВНАЯ КОПИЯ: " + d.BackupDescription);
        sb.AppendLine("ОТКАТ: раздел «Центр восстановления» или кнопка «Откатить» у этой настройки.");
        return sb.ToString();
    }
}
