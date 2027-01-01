namespace Entities.Models;

/// <summary>
///     State of an API/MCP key mandate: active, ending soon (reminder), ended, withdrawn by a person, lapsed
///     (key revoked or reduced, rights lost, group deleted).
/// </summary>
public enum ApiTokenMandateState
{
    Active,
    EndingSoon,
    Ended,
    Withdrawn,
    Fallen
}

/// <summary>Why a mandate lapsed. Stored values: only ever appended at the end.</summary>
public enum ApiTokenMandateFall
{
    /// <summary>The key is revoked, expired or deleted.</summary>
    KeyRevoked = 1,

    /// <summary>The key can no longer do one of the actions on the whole group (rights or object groups reduced).</summary>
    KeyNarrowed = 2,

    /// <summary>The person who gave it no longer has one of the actions, or no longer has arming, on the whole group.</summary>
    GiverLost = 3,

    /// <summary>The object group no longer exists.</summary>
    GroupGone = 4,

    /// <summary>Given without knowing that it touches a production: never set here, read as is when another version wrote it.</summary>
    Unsigned = 5
}

/// <summary>A mandate of a key: what the key can do on its own, without asking for approval again, on an object group until a given date.</summary>
public sealed record ApiTokenMandateDto
{
    public long Id { get; init; }
    public long TokenId { get; init; }

    /// <summary>Actions (<see cref="Services.TokenArmingRules.Gestures" />: "start", "snapshot"…).</summary>
    public IReadOnlyList<string> Gestures { get; init; } = [];

    /// <summary>Labels of the actions, in the language of the request.</summary>
    public IReadOnlyList<string> GestureLabels { get; init; } = [];

    public string GroupId { get; init; } = "";
    public string GroupName { get; init; } = "";
    public string GivenBy { get; init; } = "";
    public DateTimeOffset StartsAt { get; init; }
    public DateTimeOffset EndsAt { get; init; }
    public ApiTokenMandateState State { get; init; }

    /// <summary>Reason why a mandate lapsed, in one sentence; null otherwise.</summary>
    public string? FallText { get; init; }

    /// <summary>Day when it lapsed or was withdrawn; null otherwise.</summary>
    public DateTimeOffset? StoppedAt { get; init; }

    /// <summary>Days left (rounded up) for an active mandate; null otherwise.</summary>
    public int? DaysLeft { get; init; }

    public int Uses { get; init; }
    public DateTimeOffset? LastUsedAt { get; init; }
}

/// <summary>A "Last uses" row: when, what (audit text), use (true) or lapse, link to the audit row.</summary>
public sealed record ApiTokenMandateUseDto(DateTimeOffset At, string Text, bool Used, string Link);

/// <summary>An action offered in "Give a mandate": those that the key cannot do are greyed out.</summary>
public sealed record ApiTokenMandateGestureDto(string Id, string Label, bool Allowed);

/// <summary>An object group offered: those of the key (or all those of the person for an "everywhere" key).</summary>
public sealed record ApiTokenMandateGroupDto(string Id, string Name);

/// <summary>Mandates of a key and what the "Give a mandate" window offers.</summary>
public sealed record ApiTokenMandateListDto
{
    public long TokenId { get; init; }
    public string TokenName { get; init; } = "";
    public IReadOnlyList<ApiTokenMandateDto> Mandates { get; init; } = [];

    /// <summary>Last uses and lapses ("Last uses" card, My account only).</summary>
    public IReadOnlyList<ApiTokenMandateUseDto> Uses { get; init; } = [];

    public IReadOnlyList<ApiTokenMandateGestureDto> Gestures { get; init; } = [];
    public IReadOnlyList<ApiTokenMandateGroupDto> Groups { get; init; } = [];
    public int DefaultDays { get; init; }
    public int MaxDays { get; init; }
}

/// <summary>Mandate to give: actions, group, duration; the copied code of step 2 (empty at step 1).</summary>
public sealed record ApiTokenMandateCreate
{
    public IReadOnlyList<string> Gestures { get; init; } = [];
    public string GroupId { get; init; } = "";
    public int? Days { get; init; }
    public string? ChallengeId { get; init; }
    public string? Code { get; init; }

    /// <summary>Never the copied code in a trace.</summary>
    public override string ToString() =>
        $"ApiTokenMandateCreate {{ Gestures = {string.Join(',', Gestures)}, GroupId = {GroupId}, Days = {Days}, ChallengeId = {ChallengeId}, Code = {(Code is null ? "null" : "***")} }}";
}

/// <summary>
///     Step 2 of "Give a mandate": whether a code is needed (its identifier; the code itself is sent by mail and in the bell, never here) and what
///     will be given.
/// </summary>
public sealed record ApiTokenMandateChallengeDto
{
    public ArmingChallengeDto Challenge { get; init; } = new();
    public string Sentence { get; init; } = "";
    public DateTimeOffset EndsAt { get; init; }
    public int Days { get; init; }
}
