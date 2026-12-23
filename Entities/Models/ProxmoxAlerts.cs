namespace Entities.Models;

/// <summary>"Proxmox alerts" of a datacenter (Parameters › Notifications): state read from Proxmox.</summary>
public sealed record ProxmoxAlertsDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }

    /// <summary>wilco target and rule in place: Proxmox alerts go to <see cref="MailTo" />.</summary>
    public bool Enabled { get; init; }

    /// <summary>Address of the wilco target, if it exists.</summary>
    public string? MailTo { get; init; }

    /// <summary>Suggested address: the first recipient of wilco's mail settings.</summary>
    public string DefaultAddress { get; init; } = "";

    /// <summary>Notifications unreadable (token rights, Proxmox before 8.1): the reason.</summary>
    public string? Error { get; init; }

    /// <summary>After enabling: the test mail refused by the relay (the target stays in place); null otherwise.</summary>
    public string? TestError { get; init; }
}

/// <summary>Enable the Proxmox alerts: the address, and the test mail right away (checked by default).</summary>
public sealed record ProxmoxAlertsRequest
{
    public string Address { get; init; } = "";
    public bool SendTest { get; init; } = true;
}
