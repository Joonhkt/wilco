namespace Entities.Models;

/// <summary>Passkey of a person (My account › Passkeys): never its public key.</summary>
public sealed record PasskeyDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>True until an admin has countersigned it: it signs nothing.</summary>
    public bool Pending { get; init; }

    public DateTimeOffset AddedAt { get; init; }
    public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>Person who owns the passkey (passkeys to countersign).</summary>
    public string? Person { get; init; }
}

/// <summary>Carte Mon compte › Passkeys.</summary>
public sealed record PasskeysDto
{
    public IReadOnlyList<PasskeyDto> Items { get; init; } = [];

    /// <summary>False if wilco's address for passkeys is not set (outside the demo).</summary>
    public bool Available { get; init; }

    /// <summary>Address set for passkeys (Settings › Security), empty if not set: a passkey can only be created from this address.</summary>
    public string? Origin { get; init; }

    /// <summary>Simulated passkey (demo): the browser does not ask for any key.</summary>
    public bool Simulated { get; init; }

    /// <summary>True while "Production arming by passkey" is off: production is armed with a code, and a last passkey can be removed.</summary>
    public bool LastRemovable { get; init; }

    /// <summary>True for an admin while no administrator passkey is active.</summary>
    public bool NeedsAnchor { get; init; }

    /// <summary>True for an admin: they countersign the pending passkeys.</summary>
    public bool CanCountersign { get; init; }

    /// <summary>Passkeys of other people waiting for a countersignature (admins only).</summary>
    public IReadOnlyList<PasskeyDto> ToCountersign { get; init; } = [];
}

/// <summary>Challenge of a passkey: WebAuthn options (JSON) to pass to the browser.</summary>
public sealed record PasskeyChallengeDto
{
    public string ChallengeId { get; init; } = "";
    public string Options { get; init; } = "";
    public bool Simulated { get; init; }

    /// <summary>End of the signed scope (arming).</summary>
    public DateTimeOffset? Until { get; init; }
}

/// <summary>Browser response to a challenge.</summary>
public sealed record PasskeyResponseRequest
{
    public string? ChallengeId { get; init; }
    public string? Response { get; init; }

    public override string ToString() => $"PasskeyResponseRequest {{ ChallengeId = {ChallengeId}, Response = *** }}";
}

/// <summary>Name of a passkey.</summary>
public sealed record PasskeyNameRequest
{
    public string? Name { get; init; }
}

/// <summary>
///     Scope of a scheduled job to sign in advance (schedule, scheduled maintenance, API token): its nature ("plan",
///     "maintenance", "jeton") and what it allows; the end is set by the API ("Passkey scope of a schedule" setting).
/// </summary>
public sealed record PasskeyJobChallengeRequest
{
    public string Kind { get; init; } = "";
    public PasskeyScopeRequest Scope { get; init; } = new();

    /// <summary>Schedule on a backup server in production: the same signature names it.</summary>
    public string? PbsId { get; init; }

    /// <summary>API token ("jeton" nature): its rights; the API derives the families of signed actions from them (<see cref="Entities.Services.ApiTokenGestures" />).</summary>
    public string? TokenScope { get; init; }

    /// <summary>API token: lifetime in days; the signed scope ends at its expiry at the latest.</summary>
    public int TokenDays { get; init; }
}

/// <summary>Scope to sign: actions (object + function codes from docs/numeros.md), targets ("qemu/104"), number of operations.</summary>
public sealed record PasskeyScopeRequest
{
    public IReadOnlyList<string> Gestures { get; init; } = [];
    public IReadOnlyList<string> Targets { get; init; } = [];
    public int Count { get; init; } = 1;
}

/// <summary>Screen, terminal or both of a VM to open under one signature.</summary>
public sealed record ConsolePasskeyRequest
{
    public IReadOnlyList<ConsoleMode> Modes { get; init; } = [];
}

/// <summary>Files and folders of a backup to download under one signature.</summary>
public sealed record BackupFilesPasskeyRequest
{
    public string? Volume { get; init; }
    public IReadOnlyList<string> Paths { get; init; } = [];
}

/// <summary>Production arming by passkey, switched on now: number of schedules that go on, and names of those to sign again (remote connector).</summary>
/// <param name="Continuing">Go on without asking anything.</param>
/// <param name="ToSign">Names.</param>
/// <param name="ByModule">A module serves a backup server, a Docker host or an HAProxy: an action of several signatures is refused there.</param>
public sealed record PasskeySchedulesDto(int Continuing, IReadOnlyList<string> ToSign, bool ByModule = false);

/// <summary>What was signed opens until this time.</summary>
public sealed record PasskeyOpeningDto(DateTimeOffset Until);
