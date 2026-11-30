namespace FrameForge.FortniteIntegration;

/// <summary>
/// Low-visual-cost Fortnite preset with minimum view distance.
/// Keeps 3D resolution at 100% to avoid unnecessary blur.
/// This preset changes only existing GameUserSettings.ini keys through the existing safe apply flow.
/// </summary>
public static class PotatoMaximumFpsProfile
{
    public static FortniteProfile Create() => new(
        Id: "potato-maximum-fps",
        Name: "Potato — Maximum FPS",
        Description: "Минимальные графические параметры, включая низкую дальность прорисовки. 3D-разрешение оставлено на 100%, чтобы не размывать изображение.",
        Tradeoffs: "Дальние объекты и детали будут отображаться на минимальном уровне; часть объектов может появляться позже. Тени, эффекты, постобработка, текстуры, сглаживание, растительность и шейдинг — на минимуме. Это не гарантирует 600/1000 FPS: результат зависит от сцены, CPU/GPU, режима рендеринга и лимита кадров.",
        Settings: new FortniteSetting[]
        {
            new("sg.ResolutionQuality", "100.000000", "3D-разрешение 100% — без дополнительного размытия"),
            new("sg.ViewDistanceQuality", "0", "Дальность прорисовки — минимум"),
            new("sg.ShadowQuality", "0", "Тени — минимум"),
            new("sg.EffectsQuality", "0", "Эффекты — минимум"),
            new("sg.PostProcessQuality", "0", "Постобработка — минимум"),
            new("sg.TextureQuality", "0", "Текстуры — минимум"),
            new("sg.AntiAliasingQuality", "0", "Сглаживание — минимум"),
            new("sg.FoliageQuality", "0", "Растительность — минимум; это не делает объекты прозрачными"),
            new("sg.ShadingQuality", "0", "Шейдинг — минимум"),
            new("bUseVSync", "False", "Вертикальная синхронизация выключена"),
        },
        ControlsFpsLimit: true);
}
