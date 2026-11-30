using System.Windows;
using FrameForge.App.Infrastructure;
using FrameForge.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FrameForge.App;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    private AppCore? _core;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _core = AppCore.Create();
            DispatcherUnhandledException += (_, ex) =>
            {
                _core.Log.Error("App", "Необработанная ошибка интерфейса", ex.Exception);
                MessageBox.Show("Произошла ошибка: " + ex.Exception.Message + "\nПодробности записаны в журнал (раздел «Журнал»).", "FrameForge", MessageBoxButton.OK, MessageBoxImage.Warning);
                ex.Handled = true;
            };

            var sc = new ServiceCollection();
            sc.AddSingleton(_core);
            sc.AddSingleton<IDialogService, DialogService>();
            foreach (var t in PageTypes.All)
            {
                var type = t;
                sc.AddSingleton(type);
                sc.AddSingleton<PageViewModel>(sp => (PageViewModel)sp.GetRequiredService(type));
            }
            sc.AddSingleton<MainViewModel>();
            Services = sc.BuildServiceProvider();

            var main = new MainWindow { DataContext = Services.GetRequiredService<MainViewModel>() };
            MainWindow = main;
            main.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось запустить FrameForge:\n" + ex.Message, "FrameForge", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _core?.SaveSettings();
        _core?.Dispose(); // останавливает мониторинг и опрос игры: приложение полностью завершается
        base.OnExit(e);
    }
}
