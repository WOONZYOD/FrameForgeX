using FrameForge.Core;

namespace FrameForge.ProcessManager;

public sealed record KnownApp(string Id, string DisplayName, ProcessCategory Category, string[] ProcessNames,
    string OnClose, CloseSafety DefaultSafety, string? PathContains = null);

/// <summary>Справочник известных программ. Список не ограничивает сканер: остальные процессы тоже показываются.</summary>
public static class KnownApps
{
    private static KnownApp A(string id, string name, ProcessCategory cat, string[] procs, string onClose, CloseSafety safety = CloseSafety.Safe, string? path = null)
        => new(id, name, cat, procs, onClose, safety, path);

    // Записи с PathContains должны идти раньше общих (Opera GX раньше Opera).
    public static readonly IReadOnlyList<KnownApp> All = new[]
    {
        A("opera-gx", "Opera GX", ProcessCategory.UserApplication, new[] { "opera" }, "Браузер закроется; несохранённые вкладки могут быть восстановлены при следующем запуске.", CloseSafety.SafeWithWarning, "Opera GX"),
        A("opera", "Opera", ProcessCategory.UserApplication, new[] { "opera" }, "Браузер закроется; вкладки восстанавливаются при запуске.", CloseSafety.SafeWithWarning),
        A("chrome", "Google Chrome", ProcessCategory.UserApplication, new[] { "chrome" }, "Браузер закроется; вкладки восстанавливаются при запуске. Фоновые расширения остановятся.", CloseSafety.SafeWithWarning),
        A("edge", "Microsoft Edge", ProcessCategory.UserApplication, new[] { "msedge" }, "Браузер закроется. Не затрагивает компоненты WebView2 других программ.", CloseSafety.SafeWithWarning),
        A("firefox", "Mozilla Firefox", ProcessCategory.UserApplication, new[] { "firefox" }, "Браузер закроется; вкладки восстанавливаются при запуске.", CloseSafety.SafeWithWarning),
        A("yandex-browser", "Яндекс Браузер", ProcessCategory.UserApplication, new[] { "browser" }, "Браузер закроется; вкладки восстанавливаются при запуске.", CloseSafety.SafeWithWarning, "Yandex"),
        A("brave", "Brave", ProcessCategory.UserApplication, new[] { "brave" }, "Браузер закроется; вкладки восстанавливаются при запуске.", CloseSafety.SafeWithWarning),
        A("vivaldi", "Vivaldi", ProcessCategory.UserApplication, new[] { "vivaldi" }, "Браузер закроется; вкладки восстанавливаются при запуске.", CloseSafety.SafeWithWarning),
        A("webview2", "Microsoft Edge WebView2 (компонент приложений)", ProcessCategory.Driver, new[] { "msedgewebview2" }, "Используется другими приложениями (Steam, Epic, Teams и др.). Не закрывается.", CloseSafety.Protected),

        A("telegram", "Telegram", ProcessCategory.UserApplication, new[] { "telegram" }, "Telegram закроется; уведомления о сообщениях не будут приходить, пока приложение не запущено.", CloseSafety.Safe),
        A("whatsapp", "WhatsApp", ProcessCategory.UserApplication, new[] { "whatsapp", "whatsapp.root" }, "WhatsApp закроется; уведомления не будут приходить.", CloseSafety.Safe),
        A("discord", "Discord", ProcessCategory.UserApplication, new[] { "discord", "discordptb", "discordcanary" }, "Discord закроется; голосовой чат отключится.", CloseSafety.SafeWithWarning),
        A("viber", "Viber", ProcessCategory.UserApplication, new[] { "viber" }, "Viber закроется.", CloseSafety.Safe),
        A("skype", "Skype", ProcessCategory.UserApplication, new[] { "skype" }, "Skype закроется.", CloseSafety.Safe),
        A("zoom", "Zoom", ProcessCategory.UserApplication, new[] { "zoom" }, "Если идёт звонок, он прервётся.", CloseSafety.SafeWithWarning),
        A("teams", "Microsoft Teams", ProcessCategory.UserApplication, new[] { "ms-teams", "teams" }, "Teams закроется; уведомления не будут приходить.", CloseSafety.SafeWithWarning),
        A("slack", "Slack", ProcessCategory.UserApplication, new[] { "slack" }, "Slack закроется.", CloseSafety.Safe),
        A("spotify", "Spotify", ProcessCategory.UserApplication, new[] { "spotify" }, "Музыка остановится.", CloseSafety.Safe),

        A("onedrive", "OneDrive", ProcessCategory.UserApplication, new[] { "onedrive" }, "Синхронизация файлов приостановится до следующего запуска.", CloseSafety.SafeWithWarning),
        A("dropbox", "Dropbox", ProcessCategory.UserApplication, new[] { "dropbox" }, "Синхронизация приостановится.", CloseSafety.SafeWithWarning),
        A("gdrive", "Google Drive", ProcessCategory.UserApplication, new[] { "googledrivefs" }, "Синхронизация приостановится; виртуальный диск Google Drive станет недоступен.", CloseSafety.SafeWithWarning),
        A("yadisk", "Яндекс Диск", ProcessCategory.UserApplication, new[] { "yandexdisk2", "yandexdisk" }, "Синхронизация приостановится.", CloseSafety.SafeWithWarning),

        A("steam", "Steam", ProcessCategory.Gaming, new[] { "steam", "steamwebhelper" }, "Steam закроется; загрузки остановятся, игры Steam не запустятся без клиента.", CloseSafety.SafeWithWarning),
        A("steam-service", "Steam Client Service", ProcessCategory.Gaming, new[] { "steamservice" }, "Служба клиента Steam. Не закрывается.", CloseSafety.Protected),
        A("battlenet", "Battle.net", ProcessCategory.Gaming, new[] { "battle.net" }, "Лаунчер закроется.", CloseSafety.SafeWithWarning),
        A("gog", "GOG Galaxy", ProcessCategory.Gaming, new[] { "galaxyclient", "galaxyclient helper" }, "Лаунчер закроется.", CloseSafety.SafeWithWarning),
        A("ea", "EA app", ProcessCategory.Gaming, new[] { "eadesktop", "eabackgroundservice" }, "Лаунчер закроется.", CloseSafety.SafeWithWarning),
        A("ubisoft", "Ubisoft Connect", ProcessCategory.Gaming, new[] { "ubisoftconnect", "upc" }, "Лаунчер закроется.", CloseSafety.SafeWithWarning),
        A("xbox-app", "Xbox / Game Bar", ProcessCategory.Gaming, new[] { "xboxpcapp", "xboxpcappft", "gamebar", "gamebarftserver", "gamebarpresencewriter" }, "Приложения Xbox закроются; Game Bar пересоздаётся Windows при необходимости.", CloseSafety.SafeWithWarning),

        // Защищённые игровые компоненты: нужны для запуска и работы Fortnite.
        A("epic-launcher", "Epic Games Launcher", ProcessCategory.Gaming, new[] { "epicgameslauncher", "epicwebhelper" }, "НУЖЕН для запуска и работы Fortnite. FrameForge не закрывает его.", CloseSafety.Protected),
        A("fortnite", "Fortnite", ProcessCategory.Gaming, new[] { "fortniteclient-win64-shipping", "fortnitelauncher", "fortniteclient-win64-shipping_be", "fortniteclient-win64-shipping_eac" }, "Игра. Не закрывается.", CloseSafety.Protected),
        A("anticheat", "Античит (Easy Anti-Cheat / BattlEye)", ProcessCategory.Security, new[] { "easyanticheat", "easyanticheat_eos", "easyanticheat_launcher", "beservice", "beservice_x64" }, "Защита игры. Не закрывается.", CloseSafety.Protected),

        // Утилиты, о которых пользователь должен знать, но которые FrameForge не закрывает по умолчанию.
        A("nvidia-app", "NVIDIA app / GeForce Experience", ProcessCategory.Driver, new[] { "nvidia app", "nvidia geforce experience", "nvcontainer", "nvdisplay.container", "nvbackend", "nvidia share", "nvidia web helper", "nvtelemetrycontainer" }, "Компоненты драйвера NVIDIA. Не закрываются.", CloseSafety.Protected),
        A("afterburner", "MSI Afterburner / RTSS", ProcessCategory.Gaming, new[] { "msiafterburner", "rtss", "rtsshooksloader64" }, "Оверлей/разгон. Закрытие сбросит применённые профили Afterburner.", CloseSafety.Protected),
        A("obs", "OBS Studio", ProcessCategory.UserApplication, new[] { "obs64", "obs32" }, "Если идёт запись или трансляция, она прервётся.", CloseSafety.SafeWithWarning),
        A("wallpaper-engine", "Wallpaper Engine", ProcessCategory.UserApplication, new[] { "wallpaper64", "wallpaper32", "wallpaper_engine" }, "Живые обои остановятся; нагрузка на GPU снизится.", CloseSafety.Safe),
    };

    public static string Normalize(string processName)
    {
        var n = processName.Trim().ToLowerInvariant();
        return n.EndsWith(".exe", StringComparison.Ordinal) ? n[..^4] : n;
    }

    public static KnownApp? Match(string processName, string? path)
    {
        var n = Normalize(processName);
        foreach (var k in All)
        {
            if (!k.ProcessNames.Contains(n)) continue;
            if (k.PathContains is not null && (path is null || path.IndexOf(k.PathContains, StringComparison.OrdinalIgnoreCase) < 0)) continue;
            return k;
        }
        return null;
    }
}
