using FrameForge.Core;

namespace FrameForge.Tweaks;

/// <summary>
/// Каталог настроек. В каталог включены ТОЛЬКО записи, для которых известен механизм и надёжный откат.
/// Популярные, но недоказанные или рискованные «твики» намеренно исключены (см. docs/REJECTED_TWEAKS.md).
/// </summary>
public static class TweakCatalog
{
    private const RegHive CU = RegHive.CurrentUser;
    private const RegHive LM = RegHive.LocalMachine;

    private const string GameBar = @"Software\Microsoft\GameBar";
    private const string GameDvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string GameConfig = @"System\GameConfigStore";
    private const string GfxDrivers = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string ExplorerAdv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string ContentDelivery = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

    public const string HighPerformanceScheme = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static RegistryChange Dw(RegHive h, string key, string name, uint v) => new(h, key, name, RegValue.DWord(v));
    private static RegistryChange Sz(RegHive h, string key, string name, string v) => new(h, key, name, RegValue.Str(v));

    private static TweakDefinition Reg(string id, string title, TweakCategory cat, string desc, string tech, EvidenceLevel ev,
        string effect, string risks, RiskLevel risk, RequiredRights rights, bool reboot, string[] sources, params RegistryChange[] changes) => new()
    {
        Id = id, Title = title, Category = cat, Description = desc, TechnicalChange = tech, Evidence = ev,
        ExpectedEffect = effect, Risks = risks, Risk = risk, Rights = rights, RequiresReboot = reboot,
        Changes = changes, Sources = sources
    };

    private static TweakDefinition Check(string id, string title, TweakCategory cat, string desc, Func<TweakContext, InspectionResult> inspect) => new()
    {
        Id = id, Title = title, Category = cat, Kind = TweakKind.Inspect, Description = desc,
        TechnicalChange = "Только чтение. Ничего не изменяется.", Evidence = EvidenceLevel.Diagnostic,
        ExpectedEffect = "Диагностика: показывает текущее состояние и даёт рекомендацию.", Risks = "Нет.", Risk = RiskLevel.None,
        Inspect = inspect
    };

    private static InspectionResult FromAdvice(TweakContext c, string adviceId, string ok, Func<HardwareSummary, string> current)
    {
        if (c.Hardware is null) return new(InspectionLevel.Unknown, "Данные об оборудовании ещё не собраны", "Запустите сканирование.");
        var a = HardwareAdvisor.Analyze(c.Hardware).FirstOrDefault(x => x.Id == adviceId || x.Id.StartsWith(adviceId + ".", StringComparison.Ordinal));
        return a is null
            ? new(InspectionLevel.Ok, current(c.Hardware), ok)
            : new(a.Severity == AdviceSeverity.Warning ? InspectionLevel.Warning : InspectionLevel.Info, current(c.Hardware), a.Title + ". " + a.Detail);
    }

    public static readonly IReadOnlyList<TweakDefinition> All = Build();

    public static TweakDefinition? Find(string id) => All.FirstOrDefault(t => t.Id == id);

    private static List<TweakDefinition> Build()
    {
        var gameModeSrc = new[] { "Microsoft Support: Game Mode / Параметры → Игры → Игровой режим" };
        var l = new List<TweakDefinition>
        {
            // ================= GAMING =================
            Reg("gaming.gamemode.on", "Включить игровой режим Windows", TweakCategory.Gaming,
                "Игровой режим Windows приоритизирует игру и ограничивает фоновые задачи Windows Update (установка драйверов и уведомления об обновлениях) во время игры.",
                @"HKCU\Software\Microsoft\GameBar: AllowAutoGameMode=1, AutoGameModeEnabled=1",
                EvidenceLevel.Plausible, "Эффект зависит от игры и сборки Windows; на современных системах обычно небольшой или не заметен. Измеряйте в Benchmark.",
                "Редкие случаи конфликтов с отдельными играми; отключается откатом.", RiskLevel.Low, RequiredRights.User, false, gameModeSrc,
                Dw(CU, GameBar, "AllowAutoGameMode", 1), Dw(CU, GameBar, "AutoGameModeEnabled", 1)),

            Reg("gaming.dvr.capture.off", "Отключить фоновую запись и захват Xbox Game Bar для пользователя", TweakCategory.Gaming,
                "Отключает механизм захвата игры (Game DVR) на уровне пользователя, чтобы исключить фоновую запись.",
                @"HKCU\System\GameConfigStore: GameDVR_Enabled=0; HKCU\...\GameDVR: AppCaptureEnabled=0",
                EvidenceLevel.Plausible, "Снимает потенциальную нагрузку записи. Если вы не пользуетесь записью Game Bar, потери нет.",
                "Перестанут работать встроенные клавиши записи Game Bar (Win+Alt+R).", RiskLevel.Low, RequiredRights.User, false,
                new[] { "Параметры → Игры → Захваты" },
                Dw(CU, GameConfig, "GameDVR_Enabled", 0), Dw(CU, GameDvr, "AppCaptureEnabled", 0)),

            Reg("gaming.dvr.background.off", "Отключить запись «в фоне» (Записывать, пока играю)", TweakCategory.Gaming,
                "Отключает постоянную фоновую запись последних минут игры.",
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR: HistoricalCaptureEnabled=0",
                EvidenceLevel.Plausible, "Исключает постоянное кодирование видео в фоне, если оно было включено.",
                "Не будет функции «записать последние 30 секунд».", RiskLevel.Low, RequiredRights.User, false,
                new[] { "Параметры → Игры → Захваты" },
                Dw(CU, GameDvr, "HistoricalCaptureEnabled", 0)),

            Reg("gaming.dvr.policy.off", "Запретить Game DVR политикой (для всех пользователей)", TweakCategory.Gaming,
                "Устанавливает групповую политику «Включить или отключить Windows Game Recording and Broadcasting».",
                @"HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR: AllowGameDVR=0",
                EvidenceLevel.Plausible, "Жёстко запрещает запись Game DVR независимо от пользовательских настроек.",
                "В параметрах Windows часть пунктов может показывать «управляется организацией».", RiskLevel.Low, RequiredRights.Administrator, false,
                new[] { "Политика Windows Game Recording and Broadcasting (ADMX)" },
                Dw(LM, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0)),

            Reg("gaming.gamebar.startup.off", "Не показывать стартовую панель Game Bar и не открывать её кнопкой геймпада", TweakCategory.Gaming,
                "Убирает всплывающие подсказки Game Bar при запуске игр и открытие панели кнопкой Xbox на геймпаде.",
                @"HKCU\Software\Microsoft\GameBar: ShowStartupPanel=0, UseNexusForGameBarEnabled=0",
                EvidenceLevel.Cosmetic, "Убирает отвлекающие всплывающие окна; прироста FPS не ожидается.",
                "Кнопка Xbox на геймпаде перестанет открывать Game Bar.", RiskLevel.Low, RequiredRights.User, false,
                new[] { "Параметры → Игры → Xbox Game Bar" },
                Dw(CU, GameBar, "ShowStartupPanel", 0), Dw(CU, GameBar, "UseNexusForGameBarEnabled", 0)),

            Reg("gaming.hags.on", "Включить аппаратное планирование GPU (HAGS)", TweakCategory.Gaming,
                "Перекладывает часть планирования очереди кадров с ЦП на видеокарту. Требует поддерживаемой видеокарты и драйвера; необходимо для некоторых функций (например, генерации кадров DLSS в части игр).",
                @"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers: HwSchMode=2",
                EvidenceLevel.Plausible, "Результаты неоднозначны: в одних играх небольшое улучшение, в других — ничего или ухудшение. Проверяйте измерением.",
                "Возможны артефакты/вылеты в отдельных играх и драйверах. Откат — возвращение прежнего значения и перезагрузка.",
                RiskLevel.Medium, RequiredRights.Administrator, true,
                new[] { "DirectX Developer Blog: Hardware Accelerated GPU Scheduling" },
                Dw(LM, GfxDrivers, "HwSchMode", 2)),

            Reg("input.mouse.accel.off", "Отключить «Повышенную точность установки указателя» (акселерацию мыши)", TweakCategory.Input,
                "Делает перемещение курсора линейным (без ускорения), что даёт стабильную мышечную память в играх.",
                @"HKCU\Control Panel\Mouse: MouseSpeed=0, MouseThreshold1=0, MouseThreshold2=0",
                EvidenceLevel.Established, "Не влияет на FPS. Влияет на единообразие управления курсором на рабочем столе. Большинство игр используют raw input и не зависят от этой настройки.",
                "Курсор на рабочем столе будет двигаться иначе. Изменение применяется после повторного входа в систему.", RiskLevel.Low, RequiredRights.User, false,
                new[] { "Параметры → Bluetooth и устройства → Мышь" },
                Sz(CU, @"Control Panel\Mouse", "MouseSpeed", "0"), Sz(CU, @"Control Panel\Mouse", "MouseThreshold1", "0"), Sz(CU, @"Control Panel\Mouse", "MouseThreshold2", "0")),

            Reg("input.accessibility.hotkeys.off", "Отключить всплывающие окна залипания клавиш при быстрых нажатиях Shift/Num Lock", TweakCategory.Input,
                "Запрещает горячие клавиши специальных возможностей (5×Shift, удержание Num Lock), которые сворачивают игру.",
                @"HKCU\Control Panel\Accessibility: StickyKeys\Flags=506, ToggleKeys\Flags=58, Keyboard Response\Flags=122",
                EvidenceLevel.Cosmetic, "Исключает случайное сворачивание игры диалогом. К FPS отношения не имеет.",
                "Не будет быстрого вызова залипания клавиш с клавиатуры (при необходимости включается в Параметрах).", RiskLevel.Low, RequiredRights.User, false,
                new[] { "Специальные возможности Windows" },
                Sz(CU, @"Control Panel\Accessibility\StickyKeys", "Flags", "506"),
                Sz(CU, @"Control Panel\Accessibility\ToggleKeys", "Flags", "58"),
                Sz(CU, @"Control Panel\Accessibility\Keyboard Response", "Flags", "122")),

            Reg("gaming.notifications.off", "Отключить всплывающие уведомления Windows", TweakCategory.Gaming,
                "Отключает toast-уведомления, которые могут перекрывать игру или сворачивать её в полноэкранном режиме.",
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\PushNotifications: ToastEnabled=0",
                EvidenceLevel.Cosmetic, "Исключает всплывающие окна во время игры. К FPS отношения не имеет.",
                "Вы не будете видеть уведомления приложений, пока настройка включена. Не забудьте откатить после игры.", RiskLevel.Low, RequiredRights.User, false,
                new[] { "Параметры → Система → Уведомления" },
                Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled", 0)),

            // ================= PERFORMANCE =================
            new TweakDefinition
            {
                Id = "perf.powerplan.high", Title = "Схема питания «Высокая производительность»", Category = TweakCategory.Performance,
                Kind = TweakKind.PowerPlan, PowerSchemeGuid = HighPerformanceScheme,
                Description = "Переключает активную схему питания на «Высокая производительность»: процессор реже снижает частоту, меньше задержек при смене нагрузки. " +
                              "Если у вас установлена схема «AMD Ryzen Balanced» из драйвера чипсета, она тоже допустима — сравните измерением.",
                TechnicalChange = "powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
                Evidence = EvidenceLevel.Plausible,
                ExpectedEffect = "Возможно более стабильные частоты и 1% Low в CPU-ограниченных сценах. Величина зависит от системы.",
                Risks = "Повышенное энергопотребление и нагрев в простое. Не рекомендуется для ноутбуков на батарее.",
                Risk = RiskLevel.Low, Rights = RequiredRights.User, RequiresReboot = false,
                Sources = new[] { "Microsoft Learn: Power policy settings / powercfg command-line options" }
            },

            Reg("perf.transparency.off", "Отключить эффекты прозрачности", TweakCategory.Performance,
                "Отключает прозрачность окон и панели задач.",
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize: EnableTransparency=0",
                EvidenceLevel.Cosmetic, "Небольшое снижение нагрузки на GPU рабочего стола; на FPS в играх практически не влияет.",
                "Изменяется внешний вид интерфейса.", RiskLevel.None, RequiredRights.User, false,
                new[] { "Параметры → Персонализация → Цвета" },
                Dw(CU, Personalize, "EnableTransparency", 0)),

            Reg("perf.animations.window.off", "Отключить анимацию сворачивания/разворачивания окон", TweakCategory.Performance,
                "Убирает анимацию окон при сворачивании.",
                @"HKCU\Control Panel\Desktop\WindowMetrics: MinAnimate=0",
                EvidenceLevel.Cosmetic, "Интерфейс отзывчивее на вид; FPS в играх не затрагивается.",
                "Изменяется внешний вид.", RiskLevel.None, RequiredRights.User, false,
                new[] { "sysdm.cpl → Быстродействие" },
                Sz(CU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0")),

            Reg("perf.animations.taskbar.off", "Отключить анимацию панели задач", TweakCategory.Performance,
                "Убирает анимацию элементов панели задач.",
                @"HKCU\...\Explorer\Advanced: TaskbarAnimations=0",
                EvidenceLevel.Cosmetic, "Косметическая настройка.", "Изменяется внешний вид.", RiskLevel.None, RequiredRights.User, false,
                new[] { "sysdm.cpl → Быстродействие" },
                Dw(CU, ExplorerAdv, "TaskbarAnimations", 0)),

            Reg("perf.menu.delay.off", "Убрать задержку появления меню", TweakCategory.Performance,
                "Меню открываются без задержки 400 мс.",
                @"HKCU\Control Panel\Desktop: MenuShowDelay=0",
                EvidenceLevel.Cosmetic, "Косметическая настройка отзывчивости интерфейса.", "Подменю могут раскрываться «слишком быстро».", RiskLevel.None, RequiredRights.User, false,
                new[] { "Реестр Windows (документированный параметр рабочего стола)" },
                Sz(CU, @"Control Panel\Desktop", "MenuShowDelay", "0")),

            Reg("perf.startup.delay.off", "Убрать задержку запуска программ автозагрузки", TweakCategory.Performance,
                "Windows по умолчанию откладывает запуск элементов автозагрузки на несколько секунд после входа.",
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize: StartupDelayInMSec=0",
                EvidenceLevel.Cosmetic, "Автозагрузка стартует раньше; общая нагрузка после входа не уменьшается.",
                "Сразу после входа возможна повышенная нагрузка на диск.", RiskLevel.Low, RequiredRights.User, false,
                new[] { "Параметр Explorer\\Serialize" },
                Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", 0)),

            Reg("perf.tips.off", "Отключить советы, предложения и рекламу в Windows", TweakCategory.Performance,
                "Отключает «предложения» в меню Пуск, советы на экране блокировки и автоустановку рекомендованных приложений.",
                @"HKCU\...\ContentDeliveryManager: SystemPaneSuggestionsEnabled=0, SubscribedContent-338388Enabled=0, SubscribedContent-338389Enabled=0, SoftLandingEnabled=0",
                EvidenceLevel.Cosmetic, "Меньше фоновой сетевой активности Windows и отвлекающих предложений; прироста FPS не ожидается.",
                "Не будет «рекомендаций» Windows.", RiskLevel.None, RequiredRights.User, false,
                new[] { "Параметры → Персонализация → Пуск / Система → Уведомления" },
                Dw(CU, ContentDelivery, "SystemPaneSuggestionsEnabled", 0), Dw(CU, ContentDelivery, "SubscribedContent-338388Enabled", 0),
                Dw(CU, ContentDelivery, "SubscribedContent-338389Enabled", 0), Dw(CU, ContentDelivery, "SoftLandingEnabled", 0)),

            Reg("perf.search.highlights.off", "Отключить «Основные моменты поиска»", TweakCategory.Performance,
                "Убирает динамические иллюстрации в поле поиска.",
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings: IsDynamicSearchBoxEnabled=0",
                EvidenceLevel.Cosmetic, "Меньше сетевых запросов поиска; прироста FPS не ожидается.", "Изменяется оформление поиска.", RiskLevel.None, RequiredRights.User, false,
                new[] { "Параметры → Конфиденциальность → Поиск в Windows" },
                Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0)),

            // ================= NETWORK =================
            Reg("net.delivery.optimization.http", "Оптимизация доставки: только загрузка с серверов Microsoft (без обмена с другими ПК)", TweakCategory.Network,
                "Запрещает Windows раздавать загруженные обновления другим компьютерам, не отключая сами обновления.",
                @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization: DODownloadMode=0 (HTTP only, без пиринга)",
                EvidenceLevel.Plausible, "Исключает исходящий трафик раздачи обновлений, который может занимать канал. Влияние на ping нужно проверять в Network Lab.",
                "Обновления продолжают работать; возможна чуть более медленная загрузка в сетях с несколькими ПК.", RiskLevel.Low, RequiredRights.Administrator, false,
                new[] { "Microsoft Learn: Delivery Optimization reference (DODownloadMode)" },
                Dw(LM, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0)),

            // ================= PRIVACY (не про FPS) =================
            Reg("privacy.advertising.id.off", "Отключить рекламный идентификатор", TweakCategory.Privacy,
                "Приложения не смогут использовать рекламный ID для персонализации рекламы.",
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo: Enabled=0",
                EvidenceLevel.Cosmetic, "Конфиденциальность. К производительности отношения не имеет.", "Реклама в приложениях станет менее персонализированной.", RiskLevel.None, RequiredRights.User, false,
                new[] { "Параметры → Конфиденциальность → Общие" },
                Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0)),

            Reg("privacy.tailored.experiences.off", "Отключить «персонализированные возможности» на основе диагностических данных", TweakCategory.Privacy,
                "Windows не будет использовать диагностические данные для советов и рекламы.",
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\Privacy: TailoredExperiencesWithDiagnosticDataEnabled=0",
                EvidenceLevel.Cosmetic, "Конфиденциальность. К производительности отношения не имеет.", "Меньше персонализированных советов.", RiskLevel.None, RequiredRights.User, false,
                new[] { "Параметры → Конфиденциальность → Диагностика и отзывы" },
                Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0)),
        };

        // ================= ДИАГНОСТИКА (ничего не меняет) =================
        l.AddRange(new[]
        {
            Check("check.gpu.hags", "Проверка HAGS (аппаратное планирование GPU)", TweakCategory.Gpu,
                "Показывает, включено ли аппаратное планирование GPU в реестре.", c =>
                {
                    var v = c.Registry.GetValue(LM, GfxDrivers, "HwSchMode");
                    if (v is null) return new(InspectionLevel.Info, "HwSchMode не задан (решает драйвер/Windows по умолчанию)", "Состояние видно в Параметры → Система → Дисплей → Графика → Параметры графики по умолчанию.");
                    var n = v.AsDWord();
                    return new(InspectionLevel.Ok, n == 2 ? "HAGS включён (HwSchMode=2)" : n == 1 ? "HAGS выключен (HwSchMode=1)" : $"HwSchMode={n}",
                        "Включать или нет — проверяйте измерением в вашей игре.");
                }),
            Check("check.gpu.driver", "Проверка драйвера видеокарты", TweakCategory.Gpu,
                "Показывает версию и дату драйвера видеокарты.", c =>
                {
                    if (c.Hardware is null) return new(InspectionLevel.Unknown, "н/д", "Запустите сканирование.");
                    var lines = c.Hardware.Gpus.Select(g =>
                    {
                        var nv = g.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || g.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
                            ? NvidiaDriverVersion.FromWindowsVersion(g.DriverVersion) : null;
                        return $"{g.Name}: драйвер {nv ?? g.DriverVersion ?? "н/д"}{(g.DriverDate is { } d ? $" от {d:dd.MM.yyyy}" : "")}";
                    });
                    var adv = HardwareAdvisor.Analyze(c.Hardware).FirstOrDefault(a => a.Id == "gpu.driver");
                    return new(adv is null ? InspectionLevel.Ok : InspectionLevel.Info, string.Join("; ", lines), adv?.Detail ?? "Версия драйвера в порядке по возрасту.");
                }),
            Check("check.gpu.multi", "Проверка выбора видеокарты (iGPU + дискретная)", TweakCategory.Gpu,
                "У процессоров серии G есть встроенная графика: игра должна работать на дискретной карте.", c =>
                    FromAdvice(c, "gpu.multi", "Конфликтующих видеокарт не обнаружено.",
                        h => string.Join("; ", h.Gpus.Select(g => g.Name + (g.IsDiscrete ? " (дискретная)" : " (встроенная)"))))),
            Check("check.gpu.pcie", "Проверка пропускной способности PCIe для видеокарты", TweakCategory.Gpu,
                "RTX 4060 использует 8 линий PCIe; на платформе PCIe 3.0 она работает в режиме 3.0 x8.", c =>
                    FromAdvice(c, "gpu.pcie", "Особых замечаний нет.", h => string.Join("; ", h.Gpus.Where(g => g.IsDiscrete).Select(g => g.Name)))),
            Check("check.gpu.refresh", "Проверка частоты обновления дисплея", TweakCategory.Gpu,
                "Показывает текущую частоту обновления, которую видит Windows.", c =>
                {
                    var r = c.Hardware?.Gpus.Select(g => g.CurrentRefreshRate).FirstOrDefault(x => x is > 0);
                    return r is null ? new(InspectionLevel.Unknown, "н/д", "Запустите сканирование.")
                        : new(InspectionLevel.Info, $"{r} Гц", "Убедитесь, что она равна максимальной частоте вашего монитора: Параметры → Система → Дисплей → Расширенный дисплей. Также проверьте лимит FPS и V-Sync в игре.");
                }),
            Check("check.cpu.profile", "Профиль процессора", TweakCategory.Cpu,
                "Определяет модель процессора и показывает справочные сведения.", c =>
                {
                    if (c.Hardware is null) return new(InspectionLevel.Unknown, "н/д", "Запустите сканирование.");
                    var k = KnownCpus.Find(c.Hardware.CpuName);
                    return new(InspectionLevel.Info, $"{c.Hardware.CpuName}: {c.Hardware.PhysicalCores} ядер / {c.Hardware.LogicalCores} потоков, базовая {c.Hardware.BaseMhz} МГц",
                        k is null ? "Модель не входит в справочник; общие рекомендации применимы." : k.Notes + $" Заявленная максимальная частота {k.BoostMhz} МГц; фактическая зависит от охлаждения и питания, программно её не поднять.");
                }),
            Check("check.cpu.powerplan", "Проверка схемы питания", TweakCategory.Cpu,
                "Показывает активную схему питания Windows.", c =>
                {
                    var a = c.Power.GetActiveSchemeGuid();
                    var name = c.Power.List().FirstOrDefault(s => s.IsActive)?.Name;
                    var high = string.Equals(a, HighPerformanceScheme, StringComparison.OrdinalIgnoreCase);
                    return new(high ? InspectionLevel.Ok : InspectionLevel.Info, $"{name ?? "н/д"} ({a ?? "н/д"})",
                        high ? "Активна «Высокая производительность»." : "Для игр на стационарном ПК может подойти «Высокая производительность» или схема AMD из драйвера чипсета. Сравните измерением.");
                }),
            Check("check.mem.channels", "Проверка двухканального режима памяти", TweakCategory.Memory,
                "Определяет по числу установленных планок, вероятен ли двухканальный режим.", c =>
                    FromAdvice(c, "memory.channels", "Установлено несколько планок — двухканальный режим вероятен.",
                        h => $"Планок: {h.RamModules.Count}, объём {StatsMath.Bytes(h.RamInstalledBytes)}")),
            Check("check.mem.xmp", "Проверка частоты памяти (XMP/DOCP/EXPO)", TweakCategory.Memory,
                "Сравнивает рабочую частоту модулей с номинальной.", c =>
                    FromAdvice(c, "memory.xmp", "Рабочая частота соответствует номиналу модулей.",
                        h => string.Join("; ", h.RamModules.Select(m => $"{m.Slot}: {m.ConfiguredMhz} МГц (номинал {m.SpeedMhz} МГц)")))),
            Check("check.mem.total", "Проверка объёма ОЗУ", TweakCategory.Memory,
                "Показывает установленный и доступный Windows объём ОЗУ.", c =>
                    FromAdvice(c, "memory.total", "Объёма ОЗУ достаточно.",
                        h => $"Установлено {StatsMath.Bytes(h.RamInstalledBytes)}, доступно Windows {StatsMath.Bytes(h.RamUsableBytes)}")),
            Check("check.storage.free", "Проверка свободного места на дисках", TweakCategory.Storage,
                "Показывает свободное место на всех томах.", c =>
                    FromAdvice(c, "disk.free", "Свободного места достаточно.",
                        h => string.Join("; ", h.Volumes.Select(v => $"{v.Letter} свободно {StatsMath.Bytes(v.FreeBytes)} из {StatsMath.Bytes(v.SizeBytes)}")))),
            Check("check.storage.type", "Проверка типа накопителей", TweakCategory.Storage,
                "Определяет тип накопителей (SSD/HDD).", c =>
                    FromAdvice(c, "disk.hdd", "HDD не обнаружено.",
                        h => string.Join("; ", h.Disks.Select(d => $"{d.Model}: {d.MediaType} {StatsMath.Bytes(d.SizeBytes)}")))),
            Check("check.security.vbs", "Проверка VBS / целостности памяти", TweakCategory.Security,
                "Показывает, работает ли изоляция ядра на основе виртуализации. FrameForge её не отключает.", c =>
                    FromAdvice(c, "security.vbs", "VBS не активна.", h => h.VbsRunning is null ? "н/д" : h.VbsRunning.Value ? "VBS работает" : "VBS не работает")),
            Check("check.net.link", "Проверка Ethernet-подключения", TweakCategory.Network,
                "Показывает скорость и состояние сетевых адаптеров.", c =>
                {
                    if (c.Hardware is null) return new(InspectionLevel.Unknown, "н/д", "Запустите сканирование.");
                    var eth = c.Hardware.NetAdapters.Where(a => a.IsEthernet && a.Status == "Up").ToList();
                    if (eth.Count == 0) return new(InspectionLevel.Warning, "Активного Ethernet-адаптера не найдено", "Проверьте кабель и драйвер. Для игр предпочтительно проводное подключение.");
                    var slow = eth.Any(a => a.SpeedBps > 0 && a.SpeedBps < 1_000_000_000);
                    return new(slow ? InspectionLevel.Warning : InspectionLevel.Ok,
                        string.Join("; ", eth.Select(a => $"{a.Name}: {a.SpeedBps / 1_000_000} Мбит/с, MTU {a.Mtu?.ToString() ?? "н/д"}")),
                        slow ? "Линк ниже 1 Гбит/с: проверьте кабель (категория), порт роутера и драйвер. Для игры этого обычно достаточно, но это признак проблем с кабелем." : "Линк 1 Гбит/с и выше.");
                }),
            Check("check.os.build", "Проверка версии Windows", TweakCategory.Performance,
                "Показывает версию и сборку Windows.", c =>
                    FromAdvice(c, "os.build", "Сборка Windows актуальна для всех функций FrameForge.", h => $"{h.OsCaption} {h.OsVersion} (сборка {h.OsBuild})")),
        });

        return l;
    }
}

public static class TweakProfiles
{
    public static readonly IReadOnlyList<TweakProfile> All = new[]
    {
        new TweakProfile("profile.gaming.safe", "Игровой минимум (безопасный)",
            "Минимальный набор: игровой режим и отключение фоновой записи. Не требует прав администратора.",
            new[] { "gaming.gamemode.on", "gaming.dvr.capture.off", "gaming.dvr.background.off" }),
        new TweakProfile("profile.gaming.competitive", "Соревновательный (Fortnite)",
            "Добавляет схему питания, отключение уведомлений и акселерации мыши, подавление всплывающих окон. Все изменения откатываются.",
            new[] { "gaming.gamemode.on", "gaming.dvr.capture.off", "gaming.dvr.background.off", "gaming.gamebar.startup.off",
                    "input.mouse.accel.off", "input.accessibility.hotkeys.off", "gaming.notifications.off", "perf.powerplan.high" }),
        new TweakProfile("profile.cosmetic.light", "Лёгкий интерфейс (косметика)",
            "Отключает прозрачность и анимации Windows. К FPS в играх отношения не имеет.",
            new[] { "perf.transparency.off", "perf.animations.window.off", "perf.animations.taskbar.off", "perf.menu.delay.off" }),
    };

    public static TweakProfile? Find(string id) => All.FirstOrDefault(p => p.Id == id);
}
