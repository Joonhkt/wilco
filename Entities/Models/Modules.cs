using System.Text.Json;
using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Modules of contract 3 and the address that they call.</summary>
public sealed record ModulesDto
{
    public IReadOnlyList<ModuleDto> Items { get; init; } = [];

    /// <summary>Tunnel that the modules call, <c>wss://…/tunnel</c>; null: not set.</summary>
    public string? Core { get; init; }

    /// <summary>SHA-256 fingerprint of the internal authority.</summary>
    public string Authority { get; init; } = "";

    /// <summary>Installed with wilco, and could not be linked by themselves: to add by hand.</summary>
    public IReadOnlyList<string> FirstLinksRefused { get; init; } = [];
}

public sealed record ModuleDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>Said by the module: an icon and a family, never a right.</summary>
    public string Product { get; init; } = "";

    public string Maker { get; init; } = "";
    public string Version { get; init; } = "";

    /// <summary>Product that the administrator picked; null: not made by wilco, whatever the module says.</summary>
    public string? Picked { get; init; }

    public string? Server { get; init; }

    /// <summary>Place of the Docker module that installed it.</summary>
    public string? DockerPlace { get; init; }

    /// <summary>Schedules that use one of its places.</summary>
    public int Schedules { get; init; }

    public DateTimeOffset? ConnectedSince { get; init; }
    public DateTimeOffset? CertificateEnd { get; init; }
    public ModuleState State { get; init; }
    public DateTimeOffset? LastContact { get; init; }
    public string? LastError { get; init; }

    /// <summary>Who proves a change in production, from its last health answer: <c>core</c> or <c>passkey</c>; null: not known yet.</summary>
    public string? Proof { get; init; }

    /// <summary>Whom it trusts, from its last health answer; null: it said nothing of them.</summary>
    public ModulePasskeysDto? Passkeys { get; init; }

    /// <summary>Null once linked.</summary>
    public ModuleInvitationStateDto? Invitation { get; init; }

    /// <summary>Functions and test places that wait for a yes.</summary>
    public int Waiting { get; init; }

    public IReadOnlyList<ModulePlaceDto> Places { get; init; } = [];
    public IReadOnlyList<ModuleFunctionDto> Functions { get; init; } = [];
}

/// <summary>
///     Passkeys that a module trusts, and those that wait on its server until somebody trusts them there. <see cref="Fixed" />: the list is a file of the
///     administrator of the module, wilco changes nothing in it.
/// </summary>
public sealed record ModulePasskeysDto(bool Fixed, IReadOnlyList<ModulePasskeyDto> Trusted, IReadOnlyList<ModulePasskeyDto> Waiting);

/// <summary><see cref="Fingerprint" />: to compare, <c>0a1b-2c3d-4e5f-6071-8293</c>.</summary>
public sealed record ModulePasskeyDto(string Person, string Name, bool Admin, string Fingerprint);

/// <summary>Names of the contract in the JSON: <c>awaits-link</c>, never a number.</summary>
public sealed class ModuleNameConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false)
    where T : struct, Enum;

[JsonConverter(typeof(ModuleNameConverter<ModuleState>))]
public enum ModuleState
{
    Invited,
    AwaitsLink,
    AwaitsAcceptance,
    Reachable,
    Unreachable
}

public sealed record ModuleInvitationStateDto
{
    public DateTimeOffset Expires { get; init; }
    public string? Replaces { get; init; }

    /// <summary>Fingerprint of the certificate request; null until the module calls.</summary>
    public string? Request { get; init; }

    /// <summary>To compare with the one that the module shows; null although <see cref="Request" /> is there: that one is typed by hand.</summary>
    public string? Code { get; init; }

    /// <summary>Places that the module reaches, by identifier: shown only.</summary>
    public IReadOnlyDictionary<string, ModuleReach> Reach { get; init; } = new Dictionary<string, ModuleReach>();
}

[JsonConverter(typeof(ModuleNameConverter<ModuleReach>))]
public enum ModuleReach
{
    Up,
    Down
}

public sealed record ModulePlaceDto
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";

    /// <summary>What is applied.</summary>
    public ModuleProtection Protection { get; init; } = ModuleProtection.Production;

    /// <summary>The module says <c>test</c>: an administrator may accept it.</summary>
    public bool DeclaredTest { get; init; }

    public ModuleHealthDto Health { get; init; } = new ModuleHealthDto.Unknown();

    /// <summary>Of a product whose servers are added from wilco: none of them uses it.</summary>
    public bool Unused { get; init; }
}

[JsonConverter(typeof(ModuleNameConverter<ModuleProtection>))]
public enum ModuleProtection
{
    Test,
    Production
}

/// <summary>State of the service behind a place.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(Up), "up")]
[JsonDerivedType(typeof(Down), "down")]
[JsonDerivedType(typeof(NeedsSecret), "needs-secret")]
[JsonDerivedType(typeof(Unknown), "unknown")]
public abstract record ModuleHealthDto
{
    public sealed record Up(string? Version = null) : ModuleHealthDto;

    public sealed record Down(string? Why = null) : ModuleHealthDto;

    /// <summary>Names of the secrets to type on the server of the module, never a value.</summary>
    public sealed record NeedsSecret(IReadOnlyList<string> Missing) : ModuleHealthDto;

    public sealed record Unknown : ModuleHealthDto;
}

public sealed record ModuleFunctionDto
{
    public string Name { get; init; } = "";
    public int Version { get; init; }

    /// <summary>What is applied, and the least that may be chosen.</summary>
    public ModuleKind Kind { get; init; } = ModuleKind.Danger;

    public ModuleKind DeclaredKind { get; init; } = ModuleKind.Danger;

    /// <summary>Opens root: never for an API key. What is applied; may be raised when accepting, never lowered.</summary>
    public bool Root { get; init; }

    public int Seconds { get; init; }

    /// <summary>As declared: <c>name</c>, <c>type</c>, <c>optional</c> and the limits of the type.</summary>
    public IReadOnlyList<JsonElement> Parameters { get; init; } = [];

    public string Result { get; init; } = "";
    public ModuleStanding Standing { get; init; } = ModuleStanding.New;

    /// <summary>How to show it at first: a new danger is not ticked.</summary>
    public bool Ticked { get; init; }

    public string Digest { get; init; } = "";
}

/// <summary>From the least to the most dangerous.</summary>
[JsonConverter(typeof(ModuleNameConverter<ModuleKind>))]
public enum ModuleKind
{
    Read,
    Change,
    Danger
}

[JsonConverter(typeof(ModuleNameConverter<ModuleStanding>))]
public enum ModuleStanding
{
    Yes,
    New,

    /// <summary>Accepted once, and not the same any more.</summary>
    Changed,
    Refused
}

public sealed record ModuleAddRequest
{
    public string Name { get; init; } = "";

    /// <summary>Module that leaves its place to this one.</summary>
    public string? Replaces { get; init; }

    public string? Picked { get; init; }
    public string? Server { get; init; }
    public string? DockerPlace { get; init; }
}

/// <summary>The token is given this once.</summary>
public sealed record ModuleInvitationDto
{
    public string Id { get; init; } = "";
    public string Token { get; init; } = "";
    public DateTimeOffset Expires { get; init; }
    public string Core { get; init; } = "";
    public string Authority { get; init; } = "";

    public override string ToString() => $"{nameof(ModuleInvitationDto)} {{ Id = {Id}, Token = *** }}";
}

/// <summary>The whole choice: what is left out is no longer accepted.</summary>
public sealed record ModuleAcceptanceRequest
{
    /// <summary>Certificate request that was shown; null once linked, as <see cref="Code" />, compared or typed by hand.</summary>
    public string? Request { get; init; }

    public string? Code { get; init; }
    public IReadOnlyList<ModuleChoiceDto> Functions { get; init; } = [];
    public IReadOnlyList<string> TestPlaces { get; init; } = [];
}

public sealed record ModuleChoiceDto
{
    public string Name { get; init; } = "";
    public int Version { get; init; }
    public ModuleKind Kind { get; init; } = ModuleKind.Danger;
    public bool Root { get; init; }
    public string Digest { get; init; } = "";
}

public sealed record ModuleRefuseRequest
{
    public IReadOnlyList<ModuleRefusedDto> Functions { get; init; } = [];
}

public sealed record ModuleRefusedDto
{
    public string Name { get; init; } = "";
    public string Digest { get; init; } = "";
}

/// <summary>An argument may be a secret: none is ever printed.</summary>
public sealed record ModuleCallRequest
{
    public string Place { get; init; } = "";
    public string Function { get; init; } = "";
    public IReadOnlyDictionary<string, JsonElement> Arguments { get; init; } = new Dictionary<string, JsonElement>();
    public bool DryRun { get; init; }
    public ModuleProofDto? Proof { get; init; }

    public override string ToString() => $"{nameof(ModuleCallRequest)} {{ Place = {Place}, Function = {Function}, Arguments = *** }}";
}

/// <summary>
///     What a page shows and has signed before it sends the same request again, with <see cref="Constants.ApiHeaders.ModuleProof" />: context of
///     <see cref="ApiErrorCodes.PasskeySignatureRequired" />, in JSON.
/// </summary>
public sealed record ModuleToSignDto
{
    public required PasskeyChallengeDto Challenge { get; init; }

    /// <summary>What the module would do, in its words.</summary>
    public required IReadOnlyList<string> Steps { get; init; }
}

/// <summary>Answer of a passkey, for one call only.</summary>
public sealed record ModuleProofDto
{
    public string ChallengeId { get; init; } = "";
    public string Response { get; init; } = "";

    public override string ToString() => $"{nameof(ModuleProofDto)} {{ ChallengeId = {ChallengeId}, Response = *** }}";
}

/// <summary>Answer of a module. Every text of a module is shown as a quote, as plain text.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(Done), "done")]
[JsonDerivedType(typeof(Started), "started")]
[JsonDerivedType(typeof(Refused), "refused")]
[JsonDerivedType(typeof(Failed), "failed")]
public abstract record ModuleAnswerDto
{
    /// <summary><c>values</c>: an object; <c>table</c>: a list of objects; <c>text</c>: a text; <c>log</c> and a dry run: a list of texts.</summary>
    public sealed record Done(JsonElement Data) : ModuleAnswerDto;

    public sealed record Started(string Task) : ModuleAnswerDto;

    public sealed record Refused(string Code, string Text) : ModuleAnswerDto;

    public sealed record Failed(string Code, string Text) : ModuleAnswerDto;
}

/// <summary>What a module sends with its token, through the web.</summary>
public sealed record ModuleEnrolmentRequest
{
    public string Token { get; init; } = "";

    /// <summary>Certificate request, in PEM.</summary>
    public string Request { get; init; } = "";

    /// <summary>JSON of what it declares, in base64url: the code to compare covers these very bytes.</summary>
    public string Declaration { get; init; } = "";

    public override string ToString() => $"{nameof(ModuleEnrolmentRequest)} {{ Token = *** }}";
}

public sealed record ModuleEnrolmentDto
{
    /// <summary>To pick up the certificate.</summary>
    public string Ticket { get; init; } = "";

    /// <summary>Internal authority, in PEM.</summary>
    public string Ca { get; init; } = "";

    public override string ToString() => $"{nameof(ModuleEnrolmentDto)} {{ Ticket = *** }}";
}

public sealed record ModulePickUpRequest
{
    public string Ticket { get; init; } = "";
    public IReadOnlyDictionary<string, ModuleReach> Reach { get; init; } = new Dictionary<string, ModuleReach>();

    public override string ToString() => $"{nameof(ModulePickUpRequest)} {{ Ticket = *** }}";
}

/// <summary><see cref="State" />: <c>waiting</c>, <c>refused</c> or <c>ready</c>, the only one with the rest.</summary>
public sealed record ModulePickUpDto
{
    public string State { get; init; } = "";
    public string? Certificate { get; init; }
    public string? Ca { get; init; }
    public string? Tunnel { get; init; }
    public string? CoreKeyId { get; init; }

    /// <summary>SubjectPublicKeyInfo, DER, in base64url without padding.</summary>
    public string? CoreKey { get; init; }
}

/// <summary>Change to sign with a passkey: the context of the refusal that asked for it.</summary>
public sealed record PasskeySettingRequest
{
    public string? Change { get; init; }
}

/// <summary>Refusals of the modules, in <see cref="ErrorDetail.Code" />.</summary>
public static class ModuleErrorCodes
{
    public const string Unknown = "module-unknown";
    public const string UnknownPlace = "module-unknown-place";
    public const string UnknownFunction = "module-unknown-function";
    public const string BadName = "module-bad-name";
    public const string BadIdentifier = "module-bad-identifier";
    public const string BadDeclaration = "module-bad-declaration";
    public const string BadArgument = "module-bad-argument";
    public const string PlaceTaken = "module-place-taken";

    /// <summary>Written in the settings of the module: changed or removed there only.</summary>
    public const string FixedPlace = "module-fixed-place";

    /// <summary>The server was not saved, and the module still has it with its secret.</summary>
    public const string PlaceLeft = "module-place-left";

    /// <summary>The server already has a module, or the place already serves another one.</summary>
    public const string PlaceNotFree = "module-place-not-free";

    /// <summary>What the module reads there is not what wilco reads on this server. Nobody may confirm it.</summary>
    public const string OtherServer = "module-other-server";

    /// <summary>Nothing says whether they are the same server: a person compares them, see <see cref="ModulePlaceUnprovenDto" />.</summary>
    public const string PlaceUnproven = "module-place-unproven";

    /// <summary>Not what was shown: read the module again.</summary>
    public const string DeclarationChanged = "module-declaration-changed";

    public const string KindLowered = "module-kind-lowered";

    /// <summary>Already linked, not called yet, or wrong code.</summary>
    public const string NotWaiting = "module-not-waiting";

    /// <summary>The function waits for a yes.</summary>
    public const string NotAccepted = "module-not-accepted";

    public const string RootByKey = "module-root-by-key";
    public const string NeedsStream = "module-needs-stream";

    /// <summary><see cref="ErrorDetail.Context" />: since when.</summary>
    public const string Unreachable = "module-unreachable";

    public const string Busy = "module-busy";

    /// <summary>Nobody knows how it ended: never offer to try again. <see cref="ErrorDetail.Context" />: its number.</summary>
    public const string OutcomeUnknown = "module-outcome-unknown";

    public const string BadAnswer = "module-bad-answer";

    /// <summary>The module refused or failed, for a screen that has no place for its answer: its text is in <see cref="ErrorDetail.Context" />.</summary>
    public const string Failed = "module-failed";
}
