namespace Entities.Models;

/// <summary>Source of a ready-to-use template: official cloud image, existing VM (copied first), Windows Server ISO.</summary>
public enum ReadyTemplateSource
{
    CloudImage,
    Vm,
    WindowsIso
}

/// <summary>Verdict of a check: nothing to do, done by wilco, to do by hand (action given), impossible as is.</summary>
public enum ReadyCheckVerdict
{
    Ok,
    Wilco,
    Manual,
    Impossible
}

/// <summary>Version of an official cloud image read from the vendor's site ("Debian 13", cloud.debian.org).</summary>
public sealed record ReadyImageDto
{
    /// <summary>"debian-13", "ubuntu-2404".</summary>
    public required string Id { get; init; }

    public required string Label { get; init; }
    public required string Host { get; init; }

    /// <summary>QEMU agent in the image (AlmaLinux, Rocky).</summary>
    public bool Agent { get; init; }

    /// <summary>Usual account of the image (ciuser of the template).</summary>
    public required string User { get; init; }

    /// <summary>Date of the last published image (Last-Modified header), null if unreadable.</summary>
    public DateOnly? Published { get; init; }
}

/// <summary>VM that can be prepared (QEMU, not a template).</summary>
public sealed record ReadyVmDto
{
    public int VmId { get; init; }
    public required string Name { get; init; }
    public required string Node { get; init; }
    public bool Running { get; init; }
    public bool Windows { get; init; }
}

/// <summary>Choices of the wizard: official images, VMs, Windows ISOs, nodes, storages, free number.</summary>
public sealed record ReadyTemplateOptionsDto
{
    public IReadOnlyList<ReadyImageDto> Images { get; init; } = [];
    public IReadOnlyList<ReadyVmDto> Vms { get; init; } = [];

    /// <summary>Windows ISOs seen from the nodes ("local:iso/SERVER_EVAL_x64FRE_fr-fr.iso" volumes).</summary>
    public IReadOnlyList<string> WindowsIsos { get; init; } = [];

    public IReadOnlyList<NewVmNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<NewVmStorageDto> Storages { get; init; } = [];
    public int NextVmId { get; init; }

    /// <summary>"Templates: snippets storage" setting (empty: none).</summary>
    public string SnippetStorage { get; init; } = "";

    /// <summary>Nodes where this storage accepts snippets.</summary>
    public IReadOnlyList<string> SnippetNodes { get; init; } = [];

    /// <summary>Per node without snippets: storage where "Allow snippets" would add them (absent: nothing to offer).</summary>
    public IReadOnlyDictionary<string, string> SnippetFixes { get; init; } = new Dictionary<string, string>();
}

/// <summary>Wizard request (checks and start). The password is never kept nor written to a log.</summary>
public sealed record ReadyTemplateRequest
{
    public ReadyTemplateSource Source { get; init; }

    /// <summary>Official image ("debian-13"), CloudImage source.</summary>
    public string? Image { get; init; }

    /// <summary>VM to prepare, Vm source.</summary>
    public int? SourceVmId { get; init; }

    /// <summary>Work on a copy (default); without a copy, the VM name retyped (<see cref="ConfirmName" />).</summary>
    public bool Copy { get; init; } = true;

    public string? ConfirmName { get; init; }

    /// <summary>ISO Windows Server (volume), source WindowsIso.</summary>
    public string? WindowsIso { get; init; }

    /// <summary>
    ///     Index of the image in install.wim of the Server ISOs (1 Standard without desktop, 2 Standard with desktop, 3 and 4 Datacenter); 1 by default:
    ///     the shortest installation, the desktop experience takes longer.
    /// </summary>
    public int WindowsEdition { get; init; } = 1;

    /// <summary>Administrator password of the installation (never kept: written to the answer ISO, deleted at the end).</summary>
    public string? AdminPassword { get; init; }

    /// <summary>Product key (empty: evaluation ISO).</summary>
    public string? ProductKey { get; init; }

    /// <summary>Continue without the QEMU agent (no snippets storage for an image that does not include it).</summary>
    public bool NoAgent { get; init; }

    public string Node { get; init; } = "";
    public string Storage { get; init; } = "";
    public int VmId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Public SSH key set by default in the template (Linux); empty: none. Never a private key.</summary>
    public string? SshKey { get; init; }

    /// <summary>Never the password nor the product key.</summary>
    public override string ToString() =>
        $"ReadyTemplateRequest {{ Source = {Source}, Image = {Image}, SourceVmId = {SourceVmId}, Copy = {Copy}, WindowsIso = {WindowsIso}, Node = {Node}, Storage = {Storage}, VmId = {VmId}, Name = {Name} }}";
}

/// <summary>"Undo: delete the copy": the copy made by the wizard (marked), its name retyped.</summary>
public sealed record ReadyTemplateUndoRequest
{
    public int VmId { get; init; }
    public string ConfirmName { get; init; } = "";
}

/// <summary>A check of step ②: what is seen, who does it, the manual action.</summary>
public sealed record ReadyCheckDto
{
    public required string Label { get; init; }
    public required string Detail { get; init; }
    public ReadyCheckVerdict Verdict { get; init; }

    /// <summary>Command to copy ("by hand" verdict).</summary>
    public string? Command { get; init; }
}

/// <summary>A line of step ③ (what wilco does), in the order of the job.</summary>
public sealed record ReadyStepDto
{
    public required string Label { get; init; }
    public string Detail { get; init; } = "";
}

/// <summary>Checks and plan of a request: steps ② and ③ of the wizard.</summary>
public sealed record ReadyTemplateReviewDto
{
    public required string Name { get; init; }
    public string User { get; init; } = "";
    public int VmId { get; init; }
    public bool Windows { get; init; }
    public IReadOnlyList<ReadyCheckDto> Checks { get; init; } = [];
    public IReadOnlyList<ReadyStepDto> Steps { get; init; } = [];

    /// <summary>An "impossible" or "by hand" check that blocks "Next".</summary>
    public bool Blocked { get; init; }
}

/// <summary>"Allow snippets": node chosen in the wizard (the storage is recomputed by the API).</summary>
public sealed record ReadySnippetsRequest
{
    public required string Node { get; init; }
}
