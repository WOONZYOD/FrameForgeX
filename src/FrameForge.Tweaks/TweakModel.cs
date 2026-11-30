using FrameForge.Core;

namespace FrameForge.Tweaks;

public enum TweakKind { Registry, PowerPlan, Inspect }

public enum TweakState { NotApplied, Applied, Partial, NotApplicable, Unknown }

public enum InspectionLevel { Ok, Info, Warning, Unknown }

public sealed record InspectionResult(InspectionLevel Level, string Current, string Recommendation);

public sealed record TweakContext(IRegistryStore Registry, IPowerPlanService Power, HardwareSummary? Hardware);

/// <summary>Одно изменение параметра реестра. Matches позволяет задать «эквивалентные» значения (например, флаг автозагрузки).</summary>
public sealed record RegistryChange(RegHive Hive, string SubKey, string Name, RegValue NewValue, Func<RegValue?, bool>? Matches = null)
{
    public bool IsSatisfiedBy(RegValue? current) => Matches is not null ? Matches(current) : Equals(current, NewValue);
}

public sealed record TweakDefinition
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required TweakCategory Category { get; init; }
    public required string Description { get; init; }
    public TweakKind Kind { get; init; } = TweakKind.Registry;
    public string TechnicalChange { get; init; } = "";
    public EvidenceLevel Evidence { get; init; } = EvidenceLevel.Plausible;
    public string ExpectedEffect { get; init; } = "";
    public string Risks { get; init; } = "Существенных рисков не выявлено.";
    public RiskLevel Risk { get; init; } = RiskLevel.Low;
    public string Compatibility { get; init; } = "Windows 10 22H2 / Windows 11";
    public RequiredRights Rights { get; init; } = RequiredRights.User;
    public bool RequiresReboot { get; init; }
    public IReadOnlyList<RegistryChange> Changes { get; init; } = Array.Empty<RegistryChange>();
    public string? PowerSchemeGuid { get; init; }
    public Func<TweakContext, InspectionResult>? Inspect { get; init; }
    public string[] Sources { get; init; } = Array.Empty<string>();

    public bool IsApplicable => Kind != TweakKind.Inspect;

    public string BackupDescription => Kind switch
    {
        TweakKind.Registry => "Перед изменением исходные значения (или факт их отсутствия) сохраняются в базу истории и в файл .reg.",
        TweakKind.PowerPlan => "Перед изменением запоминается GUID активной схемы питания.",
        _ => "Не требуется: настройка ничего не меняет."
    };
}

public sealed record TweakEvaluation(TweakState State, string Current, string Proposed, InspectionResult? Inspection);

public sealed record TweakProfile(string Id, string Name, string Description, IReadOnlyList<string> TweakIds);

public sealed record ProfileApplyResult(string RunId, IReadOnlyList<(string TweakId, OperationResult Result)> Items, bool RebootRequired, string? RestorePointMessage);
