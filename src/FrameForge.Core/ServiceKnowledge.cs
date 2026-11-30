namespace FrameForge.Core;

public sealed record ServiceGuide(string Name, string Purpose, string Impact, string Risk, bool Critical);

/// <summary>Справочник по службам Windows. Информационный: FrameForge ничего здесь не отключает.</summary>
public static class ServiceKnowledge
{
    private static readonly Dictionary<string, ServiceGuide> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WinDefend"] = new("WinDefend", "Антивирусная защита Microsoft Defender.", "Работа в фоне при сканировании файлов.", "Отключение снижает защиту системы. Не отключается FrameForge.", true),
        ["mpssvc"] = new("mpssvc", "Брандмауэр Windows.", "Минимальное.", "Отключение открывает сеть для атак. Не отключается FrameForge.", true),
        ["wuauserv"] = new("wuauserv", "Центр обновления Windows.", "Фоновая загрузка и установка обновлений.", "Отключение оставляет систему без исправлений безопасности. Не отключается FrameForge.", true),
        ["BITS"] = new("BITS", "Фоновая интеллектуальная служба передачи (загрузки обновлений).", "Использует свободную полосу сети.", "Нужна обновлениям.", true),
        ["DoSvc"] = new("DoSvc", "Оптимизация доставки: загрузка обновлений, в том числе от других ПК.", "Может использовать исходящий канал. Режим можно ограничить политикой (см. каталог твиков).", "Службу лучше не отключать; достаточно ограничить режим загрузки.", false),
        ["WSearch"] = new("WSearch", "Индексирование файлов для поиска Windows.", "Дисковая и процессорная активность при индексации.", "При отключении поиск файлов замедляется. Решение необязательное.", false),
        ["SysMain"] = new("SysMain", "Superfetch: предзагрузка часто используемых программ в память.", "На SSD эффект невелик; Windows сама снижает активность на быстрых накопителях.", "Доказанного прироста FPS от отключения нет.", false),
        ["XblAuthManager"] = new("XblAuthManager", "Xbox Live: аутентификация.", "Нужна играм Microsoft Store/Xbox App и Game Pass.", "Отключение может сломать вход в Xbox-игры.", false),
        ["XblGameSave"] = new("XblGameSave", "Xbox Live: облачные сохранения.", "Нужна играм с облачными сохранениями Xbox.", "Отключение может нарушить синхронизацию сохранений.", false),
        ["XboxGipSvc"] = new("XboxGipSvc", "Аксессуары Xbox.", "Нужна геймпадам Xbox.", "Отключение может сломать геймпад.", false),
        ["XboxNetApiSvc"] = new("XboxNetApiSvc", "Сетевая служба Xbox Live.", "Нужна функциям Xbox Live.", "Отключение может нарушить сетевые функции Xbox.", false),
        ["DiagTrack"] = new("DiagTrack", "Телеметрия (Connected User Experiences and Telemetry).", "Небольшая фоновая нагрузка.", "Относится к приватности, а не к FPS.", false),
        ["Spooler"] = new("Spooler", "Диспетчер печати.", "Минимальное.", "Нужна для печати.", false),
        ["Themes"] = new("Themes", "Управление темами оформления.", "Минимальное.", "Отключение ломает оформление рабочего стола.", true),
        ["AudioSrv"] = new("AudioSrv", "Звук Windows.", "—", "Отключение отключает звук.", true),
        ["Dhcp"] = new("Dhcp", "DHCP-клиент (получение IP-адреса).", "—", "Отключение может оставить без сети.", true),
        ["Dnscache"] = new("Dnscache", "Кэш DNS-клиента.", "Ускоряет повторные DNS-запросы.", "Отключение вызывает проблемы с сетью.", true),
        ["EventLog"] = new("EventLog", "Журнал событий Windows.", "—", "Критическая служба.", true),
        ["Winmgmt"] = new("Winmgmt", "Инструментарий управления Windows (WMI).", "Используется многими программами, включая FrameForge.", "Критическая служба.", true),
        ["NvContainerLocalSystem"] = new("NvContainerLocalSystem", "NVIDIA Display Container LS (драйвер NVIDIA).", "Нужна панели управления NVIDIA и функциям драйвера.", "Часть функций драйвера перестанет работать.", false),
        ["EasyAntiCheat"] = new("EasyAntiCheat", "Античит Easy Anti-Cheat.", "Нужен играм с EAC, в том числе Fortnite.", "Нельзя трогать: игра перестанет запускаться.", true),
    };

    public static ServiceGuide? Find(string serviceName) => Map.TryGetValue(serviceName, out var g) ? g : null;
    public static IReadOnlyCollection<ServiceGuide> All => Map.Values;
}

public sealed record SecurityItem(string Name, string State, bool Healthy, string Details);

/// <summary>Читает состояние защиты Windows. Только чтение.</summary>
public static class SecurityStatusReader
{
    public static IReadOnlyList<SecurityItem> Read(IRegistryStore reg, IServiceCatalog services)
    {
        var all = services.GetServices().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        string Svc(string n) => all.TryGetValue(n, out var s) ? $"{s.Status}, запуск: {s.StartType}" : "не найдена";
        bool Running(string n) => all.TryGetValue(n, out var s) && s.Status.Equals("Running", StringComparison.OrdinalIgnoreCase);

        var list = new List<SecurityItem>();
        list.Add(new("Microsoft Defender (служба WinDefend)", Svc("WinDefend"), Running("WinDefend"),
            "Если установлен сторонний антивирус, Defender может быть остановлен штатно."));

        const string fw = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
        string FwProfile(string p)
        {
            var v = reg.GetValue(RegHive.LocalMachine, fw + "\\" + p, "EnableFirewall");
            return v is null ? "н/д" : (v.AsDWord() == 1 ? "включён" : "ВЫКЛЮЧЕН");
        }
        var fwDomain = FwProfile("DomainProfile"); var fwPriv = FwProfile("StandardProfile"); var fwPub = FwProfile("PublicProfile");
        list.Add(new("Брандмауэр Windows", $"служба: {Svc("mpssvc")}; домен: {fwDomain}; частная: {fwPriv}; общая: {fwPub}",
            Running("mpssvc") && fwPriv != "ВЫКЛЮЧЕН" && fwPub != "ВЫКЛЮЧЕН", "Профили читаются из реестра; значение «н/д» — параметр не задан."));

        var lua = reg.GetValue(RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA");
        list.Add(new("Контроль учётных записей (UAC)", lua is null ? "н/д" : (lua.AsDWord() == 1 ? "включён" : "ВЫКЛЮЧЕН"),
            lua is null || lua.AsDWord() == 1, "FrameForge не изменяет UAC."));

        list.Add(new("Центр обновления Windows (wuauserv)", Svc("wuauserv"), all.ContainsKey("wuauserv") && !all["wuauserv"].StartType.Equals("Disabled", StringComparison.OrdinalIgnoreCase),
            "Служба обычно запускается по требованию; состояние «Stopped» у запуска «Manual» — норма."));
        list.Add(new("Windows Search (WSearch)", Svc("WSearch"), true, "Информационно."));
        list.Add(new("SysMain", Svc("SysMain"), true, "Информационно."));
        list.Add(new("Оптимизация доставки (DoSvc)", Svc("DoSvc"), true, "Информационно."));
        foreach (var x in new[] { "XblAuthManager", "XblGameSave", "XboxGipSvc", "XboxNetApiSvc" })
            list.Add(new($"Xbox: {x}", Svc(x), true, "Информационно."));
        return list;
    }
}
