using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Maintenance SSH key of the nodes, as seen from the interface: never the private key.</summary>
public sealed record NodeSshStatusDto
{
    public bool HasKey { get; init; }

    /// <summary>Datacenters and PBS served by a remote connector, which has its own key: <see cref="HasKey" /> is not needed there. Null: none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RemoteKeyEndpoints { get; init; }

    /// <summary>OpenSSH line of the public key.</summary>
    public string? PublicKey { get; init; }

    public string? Fingerprint { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public string? CreatedBy { get; init; }

    /// <summary>Command to paste as root on each node (installs the restricted script and the key limited to that script).</summary>
    public string? InstallCommand { get; init; }

    /// <summary>Demo: SSH played by the fake Proxmox, no real connection.</summary>
    public bool Simulated { get; init; }

    /// <summary>Version of the script embedded in the application (the one the install command installs).</summary>
    public int ScriptVersion { get; init; }

    /// <summary>The same, readable ("1.0.0", "12" for an old script, "?"): <see cref="ScriptVersion" /> is a rank in <see cref="Services.NodeScriptVersion" />.</summary>
    public string ScriptVersionText => Services.NodeScriptVersion.Text(ScriptVersion);

    /// <summary>"What the script does": commands and packages installed, generated from the script's command list (in the person's language).</summary>
    public NodeSshScriptDocDto? Doc { get; init; }

    /// <summary>Nodes and PBS servers already joined, with the stored fingerprint of their host key.</summary>
    public IReadOnlyList<NodeSshHostDto> Hosts { get; init; } = [];
}

/// <summary>Host key fingerprint of a node or a PBS, stored at the first connection, and version of its script.</summary>
public sealed record NodeSshHostDto
{
    /// <summary>Datacenter of the node, or PBS server.</summary>
    public required string DatacenterId { get; init; }

    public required string DatacenterName { get; init; }
    public EndpointKind Kind { get; init; }

    /// <summary>Node ("localhost" for a PBS, like its API).</summary>
    public required string Node { get; init; }

    public required string Address { get; init; }
    public required string Fingerprint { get; init; }
    public DateTimeOffset PinnedAt { get; init; }

    /// <summary>Version of the script read at the last connection (null: not read yet).</summary>
    public int? ScriptVersion { get; init; }

    /// <summary>The same, readable ("1.0.0", "12" for an old script, "?"): <see cref="ScriptVersion" /> is a rank in <see cref="Services.NodeScriptVersion" />.</summary>
    public string ScriptVersionText => Services.NodeScriptVersion.Text(ScriptVersion);

    public Services.NodeSshScriptState ScriptState { get; init; }

    /// <summary>Nobody has compared this fingerprint yet: the host is only read. Absent once confirmed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unconfirmed { get; init; }
}

/// <summary>A person compared the fingerprint shown for a node or a PBS with the one of the machine.</summary>
public sealed record HostKeyConfirmRequest
{
    /// <summary>Fingerprint that was shown: refused if it is no longer the one kept.</summary>
    public string Fingerprint { get; init; } = "";
}

/// <summary>Result of a trial of the key on a node ("Test").</summary>
public sealed record NodeSshTestDto
{
    public bool Success { get; init; }
    public required string Message { get; init; }

    /// <summary>Version of the script read on the machine (null: not read, trial failed).</summary>
    public int? ScriptVersion { get; init; }

    /// <summary>The same, readable ("1.0.0", "12" for an old script, "?"): <see cref="ScriptVersion" /> is a rank in <see cref="Services.NodeScriptVersion" />.</summary>
    public string ScriptVersionText => Services.NodeScriptVersion.Text(ScriptVersion);

    /// <summary>Why the trial failed ("Check" says it in a few words); <see cref="NodeSshVerifyReason.None" /> if it succeeded.</summary>
    public NodeSshVerifyReason Reason { get; init; }
}

/// <summary>Cause of a failed trial of the SSH key, for the short line of "Check".</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<NodeSshVerifyReason>))]
public enum NodeSshVerifyReason
{
    None,

    /// <summary>The machine refuses the key: command not pasted yet.</summary>
    KeyMissing,

    /// <summary>SSH connection impossible (powered off, firewall, fingerprint changed).</summary>
    Unreachable,

    /// <summary>The key is accepted but the maintenance script is not there.</summary>
    ScriptMissing,

    /// <summary>Maintenance script too old for the command: to be updated ("Update the script" button).</summary>
    ScriptOld,

    /// <summary>Other failure: the full message gives the reason.</summary>
    Other
}

/// <summary>
///     SSH key script of each joined host (nodes and PBS servers that the person sees), for the node page, the Nodes tab, the Cluster
///     menu and the "SSH script" window: version read at the last contact, nothing is read again on the hosts.
/// </summary>
public sealed record NodeSshScriptHostsDto
{
    /// <summary>The maintenance SSH key exists.</summary>
    public bool HasKey { get; init; }

    /// <summary>Version of the script embedded in the application (the one targeted by the update).</summary>
    public int ScriptVersion { get; init; }

    /// <summary>The same, readable ("1.0.0", "12" for an old script, "?"): <see cref="ScriptVersion" /> is a rank in <see cref="Services.NodeScriptVersion" />.</summary>
    public string ScriptVersionText => Services.NodeScriptVersion.Text(ScriptVersion);

    /// <summary>Install command, only if a host needs it pasted again; null otherwise.</summary>
    public string? InstallCommand { get; init; }

    /// <summary>Joined hosts, datacenters then PBS servers, each by name.</summary>
    public IReadOnlyList<NodeSshScriptHostDto> Hosts { get; init; } = [];
}

/// <summary>A host joined through the key: its datacenter (or its PBS), its script version, its banner.</summary>
public sealed record NodeSshScriptHostDto
{
    public required string EndpointId { get; init; }
    public required string EndpointName { get; init; }
    public EndpointKind Kind { get; init; }
    public DatacenterProtection Protection { get; init; }

    /// <summary>Node ("localhost" for a PBS).</summary>
    public required string Node { get; init; }

    /// <summary>Displayed name: the node, or the name of the PBS.</summary>
    public required string Label { get; init; }

    public bool Online { get; init; } = true;
    public int? ScriptVersion { get; init; }

    /// <summary>The same, readable ("1.0.0", "12" for an old script, "?"): <see cref="ScriptVersion" /> is a rank in <see cref="Services.NodeScriptVersion" />.</summary>
    public string ScriptVersionText => Services.NodeScriptVersion.Text(ScriptVersion);
    public Services.NodeSshScriptState ScriptState { get; init; }

    /// <summary>
    ///     The node refused the pseudo-terminal to the shell through the key (authorized_keys line without "pty"): the key must be pasted again for
    ///     the shell without login.
    /// </summary>
    public bool PtyRefused { get; init; }

    /// <summary>The banner was removed by the application (and the removal is reapplied after each update it starts).</summary>
    public bool NagRemoved { get; init; }
}

/// <summary>"SSH script" window: ticked hosts of a datacenter (or the PBS) and functions to run.</summary>
public sealed record NodeScriptsRequest
{
    /// <summary>Ticked nodes; empty: all the joined nodes (former "SSH script and banner" entry). Ignored for a PBS.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    public bool UpdateScript { get; init; } = true;
    public bool RemoveNag { get; init; } = true;
}

/// <summary>A command of the maintenance script, described for an administrator: its keyword, whether it only reads, and what it reads or changes.</summary>
public sealed record NodeSshDocCommandDto
{
    public required string Word { get; init; }
    public bool ReadOnly { get; init; }
    public required string Text { get; init; }
}

/// <summary>A package that the script installs, with the tool it brings and the commands that call it.</summary>
public sealed record NodeSshDocPackageDto
{
    public required string Package { get; init; }

    /// <summary>Installed with the script (once per version); false: installed by the command that uses it, on the first call.</summary>
    public bool WithScript { get; init; }

    public required string Text { get; init; }
}

/// <summary>"What the script does": introductory text, commands and packages installed, all generated from the script's lists.</summary>
public sealed record NodeSshScriptDocDto
{
    public int Version { get; init; }
    public string Intro { get; init; } = "";
    public string PackagesIntro { get; init; } = "";
    public IReadOnlyList<NodeSshDocCommandDto> Commands { get; init; } = [];
    public IReadOnlyList<NodeSshDocPackageDto> Packages { get; init; } = [];
}
