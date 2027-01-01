using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>A server that wilco knows and that no module serves, to link by hand to a place of its product.</summary>
/// <param name="Record">Its identifier, for the link.</param>
/// <param name="Name">As wilco shows it.</param>
/// <param name="Address">Where wilco reaches it. The module only gives the name of its place: the person compares.</param>
/// <param name="Schedules">That use it.</param>
public sealed record ModuleFreeServerDto(string Record, string Name, string Address, int Schedules);

/// <summary>How wilco reaches again by itself a server that a module serves. Typed on the server of wilco: the page starts nothing.</summary>
/// <param name="Name">As wilco shows it.</param>
/// <param name="Commands">To paste, in the folder of its compose file.</param>
/// <param name="Left">What is left to do afterwards, in words; null: nothing.</param>
public sealed record ModuleWayBackDto(string Name, string Commands, string? Left);

/// <summary>The form of a server that a module may keep: its product, and the guest of a Docker host.</summary>
public sealed record PlaceForm(PlaceFormKind Kind, string DatacenterId = "", int VmId = 0);

public enum PlaceFormKind
{
    Pbs,
    Docker,
    HaProxy
}

/// <summary>What the form of a server shows of the module that keeps it, or of those that may keep a new one.</summary>
public sealed record PlaceOfferDto
{
    /// <summary>Null: a new server, or one that wilco reaches itself.</summary>
    public PlaceServedDto? Served { get; init; }

    /// <summary>For a new server. Empty: wilco keeps it itself.</summary>
    public IReadOnlyList<PlaceModuleDto> Modules { get; init; } = [];

    /// <summary>Several modules of the product are linked: the person chooses, nothing is guessed.</summary>
    public bool MustChoose { get; init; }
}

public sealed record PlaceModuleDto(string Id, string Name);

/// <summary>A server that a module serves.</summary>
public sealed record PlaceServedDto
{
    /// <summary>Null: it is no longer there.</summary>
    public PlaceModuleDto? Module { get; init; }

    /// <summary>Several modules of the product are linked: the form names this one.</summary>
    public bool IsNamed { get; init; }

    /// <summary>Its module changes and removes it from this form; otherwise that is done on the server of the module.</summary>
    public bool IsAdded { get; init; }

    /// <summary>What its removal here leaves in the module; null: nothing.</summary>
    public string? Stays { get; init; }

    /// <summary>The module opens it with a key of its own, that this form shows.</summary>
    public bool HasKey { get; init; }

    /// <summary>Why the module does not reach it; null: it does.</summary>
    public string? Trouble { get; init; }
}

/// <summary>A server that wilco reaches itself, and the place of the module that serves it from now on.</summary>
public sealed record ModulePlaceLinkRequest
{
    /// <summary><c>pbs</c>, <c>docker</c>, <c>haproxy</c> or <c>traefik</c>.</summary>
    public string Kind { get; init; } = "";

    /// <summary>Identifier of the server; of a Docker host, <c>datacenter/number of the VM</c>.</summary>
    public string Record { get; init; } = "";

    public string Place { get; init; } = "";

    /// <summary>wilco erases its own secret for this server, once the module has read it with its own and the link is saved.</summary>
    public bool ForgetSecret { get; init; }

    /// <summary>After <see cref="ModuleErrorCodes.PlaceUnproven" />: a person compared them, and they are the same server.</summary>
    public bool Confirmed { get; init; }
}

/// <summary>What a person compares, in the <see cref="ErrorDetail.Context" /> of <see cref="ModuleErrorCodes.PlaceUnproven" />, as JSON.</summary>
/// <param name="Server">Name of the server in wilco.</param>
/// <param name="Address">Where wilco reaches it.</param>
/// <param name="Module">Name of the module.</param>
/// <param name="Place">Name of the place.</param>
/// <param name="PlaceAddress">Where the module reaches it; null: it does not say.</param>
public sealed record ModulePlaceUnprovenDto(string Server, string Address, string Module, string Place, string? PlaceAddress);

/// <param name="SecretForgotten">wilco no longer has a secret for this server.</param>
/// <param name="SecretKept">Asked to erase it, why it did not; otherwise null.</param>
public sealed record ModulePlaceLinkedDto(bool SecretForgotten, string? SecretKept);

/// <summary>What answers at an address, before anything is saved.</summary>
public sealed record PlaceProbeRequest
{
    public string Address { get; init; } = "";

    /// <summary>Server being changed; null: a new one.</summary>
    public string? Record { get; init; }

    /// <summary>Module chosen for a new one, see <see cref="PlaceOfferDto.MustChoose" />.</summary>
    public string? Module { get; init; }
}

/// <summary>What the server shows to the module, for the person who compares it.</summary>
public sealed record PlacePrintDto
{
    public string? HostKey { get; init; }

    /// <summary>SHA-256 fingerprint, <c>AA:BB:…</c>.</summary>
    public string? Certificate { get; init; }

    public string Issuer { get; init; } = "";
    public DateTimeOffset? NotAfter { get; init; }

    /// <summary>Recognised like the certificate of any site.</summary>
    public bool Trusted { get; init; }
}

[JsonConverter(typeof(ModuleNameConverter<PlaceKeyStep>))]
public enum PlaceKeyStep
{
    Read,

    /// <summary>Read, after trying to open the server with it.</summary>
    Try,

    /// <summary>Prepares another key, beside the one in use.</summary>
    New,

    /// <summary>The new key takes the place of the old one.</summary>
    Use
}

/// <summary><see cref="Record" /> is not read for a Docker host, which the address of the request names.</summary>
public sealed record PlaceKeyRequest(PlaceKeyStep Step, string Record = "");

/// <summary>The key with which a module opens a server: only its public lines.</summary>
public sealed record PlaceKeyDto
{
    /// <summary>To paste on the server.</summary>
    public IReadOnlyList<PlaceLineDto> Lines { get; init; } = [];

    /// <summary>Those of the key that waits.</summary>
    public IReadOnlyList<PlaceLineDto> Next { get; init; } = [];

    /// <summary>Those that nobody uses any more.</summary>
    public IReadOnlyList<PlaceLineDto> Removable { get; init; } = [];

    /// <summary>Of <see cref="PlaceKeyStep.Try" />; null: not tried.</summary>
    public bool? Works { get; init; }

    public string? Refusal { get; init; }

    /// <summary>Docker: the whole access in one command, account and folder included.</summary>
    public string? Command { get; init; }
}

/// <summary>One line of <c>authorized_keys</c>, for this account, and what it opens there.</summary>
public sealed record PlaceLineDto(string User, string Line, string Opens = "");
