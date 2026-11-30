using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using FrameForge.App.Infrastructure;
using FrameForge.Automation;
using FrameForge.Core;

namespace FrameForge.App.ViewModels;

public abstract class PageViewModel : ObservableObject
{
    protected readonly AppCore Core;
    protected readonly IDialogService Dialogs;

    protected PageViewModel(AppCore core, IDialogService dialogs) { Core = core; Dialogs = dialogs; }

    public abstract string Title { get; }
    public virtual string Subtitle => "";

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }

    /// <summary>Вызывается при открытии раздела.</summary>
    public virtual Task ActivateAsync() => Task.CompletedTask;

    /// <summary>Команда с единым обработчиком ошибок: сообщение в статус и запись в журнал.</summary>
    protected ICommand Cmd(Func<Task> action, Func<bool>? can = null, bool allowReentry = false) => new AsyncRelayCommand(async _ =>
    {
        try { IsBusy = true; await action(); }
        catch (OperationCanceledException) { Status = "Отменено."; }
        catch (Exception ex) { Status = "Ошибка: " + ex.Message; Core.Log.Error(Title, "Ошибка выполнения команды", ex); }
        finally { IsBusy = false; }
    }, can, allowReentry);

    protected static UserConfirmation Confirmed => new(true, "UI");

    protected void OfferReboot(bool needed)
    {
        if (needed) Dialogs.AskReboot();
    }
}

public sealed class NavItem
{
    public NavItem(PageViewModel page) { Page = page; }
    public PageViewModel Page { get; }
    public string Title => Page.Title;
}

public sealed class MainViewModel : ObservableObject
{
    private readonly AppCore _core;
    private readonly IDialogService _dialogs;
    private PageViewModel? _current;
    private NavItem? _selected;
    private string _banner = "";

    public MainViewModel(AppCore core, IDialogService dialogs, IEnumerable<PageViewModel> pages)
    {
        _core = core; _dialogs = dialogs;
        Pages = pages.Select(p => new NavItem(p)).ToList();
        DismissBannerCommand = new RelayCommand(() => Banner = "");
        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin, _ => !IsAdmin);
        Selected = Pages[0];

        _core.Monitoring.Start(TimeSpan.FromMilliseconds(Math.Clamp(_core.Settings.RefreshIntervalMs, 500, 10000)));
        _ = _core.EnsureHardwareAsync();
        _core.Watcher.GameStarted += () => UI.Post(OnGameStarted);
        _core.Watcher.GameExited += () => UI.Post(() => { if (Banner.Length > 0) Banner = "Игра закрыта."; });
        _core.Watcher.Start();
    }

    public IReadOnlyList<NavItem> Pages { get; }

    public NavItem? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value) || value is null) return;
            Current = value.Page;
            _ = value.Page.ActivateAsync();
        }
    }

    public PageViewModel? Current { get => _current; private set => Set(ref _current, value); }
    public string Banner { get => _banner; set { Set(ref _banner, value); Raise(nameof(HasBanner)); } }
    public bool HasBanner => Banner.Length > 0;
    public bool IsAdmin => _core.Elevation.IsAdministrator;
    public string AdminText => IsAdmin ? "Режим администратора" : "Без прав администратора";
    public string VersionText => "v" + AppCore.Version;

    public ICommand DismissBannerCommand { get; }
    public ICommand RestartAsAdminCommand { get; }

    private void OnGameStarted()
    {
        if (!_core.Settings.AutoSuggest) return;
        Banner = "Обнаружен запуск Fortnite. Откройте раздел «Игровой режим», чтобы подготовить систему (ничего не меняется без вашего подтверждения).";
        var approved = _core.Settings.AutoApplyApproved ? _core.ApprovedPlans.Load() : null;
        if (approved is { AutoApply: true })
        {
            // Автоматика применяет ТОЛЬКО заранее одобренный план и никогда — настройки, требующие прав администратора.
            _core.Log.Info("Automation", $"Применение заранее одобренного плана от {approved.ApprovedUtc:u}");
            Banner = "Применяется заранее одобренный вами план игрового режима…";
            _ = Pages.Select(p => p.Page).OfType<GamingModeViewModel>().First().StartApprovedAsync(approved);
        }
    }

    private void RestartAsAdmin()
    {
        if (!_dialogs.Confirm("Перезапуск с правами администратора",
                "Перезапустить FrameForge от имени администратора?",
                "Права администратора нужны только для части настроек (например, HAGS, политики Windows). Windows покажет запрос UAC. Текущее окно будет закрыто.",
                "ДА, ПЕРЕЗАПУСТИТЬ", "НЕТ, ОТМЕНИТЬ")) return;
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (Exception ex) { _core.Log.Warn("App", "Перезапуск отменён или не удался: " + ex.Message); }
    }
}

public static class PageTypes
{
    public static readonly Type[] All =
    {
        typeof(DashboardViewModel), typeof(ScannerViewModel), typeof(BackgroundKillerViewModel), typeof(GamingModeViewModel),
        typeof(TweaksViewModel), typeof(CpuLabViewModel), typeof(GpuLabViewModel), typeof(MemoryLabViewModel), typeof(StorageLabViewModel),
        typeof(NetworkLabViewModel), typeof(FortniteLabViewModel), typeof(BenchmarkViewModel), typeof(CleanupViewModel),
        typeof(ServicesViewModel), typeof(RestoreCenterViewModel), typeof(SettingsViewModel), typeof(LogsViewModel)
    };
}
