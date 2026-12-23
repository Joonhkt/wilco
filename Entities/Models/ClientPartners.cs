namespace Entities.Models;

/// <summary>Environment of a server of a client or a partner: kept in wilco only, never a Proxmox tag.</summary>
public enum ServerEnvironment
{
    Production = 1,
    Test = 2,
    Staging = 3
}

/// <summary>Role of a server (the portal sorts servers by role).</summary>
public enum ServerRole
{
    /// <summary>The client's application.</summary>
    Application = 1,
    Database = 2,
    Firewall = 3
}

/// <summary>Partner: organization that groups clients, with its own servers (pool of a datacenter, optional).</summary>
public sealed record PartnerDto
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public string? DatacenterId { get; init; }
    public string? DatacenterName { get; init; }
    public string? Pool { get; init; }

    /// <summary>Codes of its clients.</summary>
    public IReadOnlyList<string> Clients { get; init; } = [];
}

/// <summary>Creation or change of a partner.</summary>
public sealed record PartnerUpsertRequest
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? DatacenterId { get; init; }
    public string? Pool { get; init; }
}

/// <summary>Attach clients to a partner (a client attached to another one is removed from it).</summary>
public sealed record PartnerAttachRequest
{
    public IReadOnlyList<string> Clients { get; init; } = [];
}

/// <summary>Partner of a client, shown on its page.</summary>
public sealed record ClientPartnerRef(string Code, string Name);

/// <summary>A client seen from a partner's page: servers, environments, health (alerts).</summary>
public sealed record PartnerClientDto
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public int Servers { get; init; }
    public IReadOnlyList<ServerEnvironment> Environments { get; init; } = [];
    public int Alerts { get; init; }

    /// <summary>Datacenter illisible : serveurs inconnus.</summary>
    public bool Unknown { get; init; }
}

/// <summary>A partner's own server (pool of its servers).</summary>
public sealed record PartnerServerDto
{
    public int VmId { get; init; }
    public required string Name { get; init; }
    public string Status { get; init; } = "unknown";
    public ServerEnvironment? Environment { get; init; }
    public ServerRole? Role { get; init; }
}

/// <summary>Page of a partner: its figures, its clients, its own servers.</summary>
public sealed record PartnerDetailDto
{
    public required PartnerDto Partner { get; init; }
    public IReadOnlyList<PartnerClientDto> Clients { get; init; } = [];
    public IReadOnlyList<PartnerServerDto> Servers { get; init; } = [];

    /// <summary>Servers per environment (clients and own servers).</summary>
    public IReadOnlyDictionary<ServerEnvironment, int> ByEnvironment { get; init; } = new Dictionary<ServerEnvironment, int>();
    public int TotalServers { get; init; }
}

/// <summary>Environment and role of a server, saved from the "Sort the machines" window.</summary>
public sealed record ServerClassItem
{
    public int VmId { get; init; }
    public ServerEnvironment? Environment { get; init; }
    public ServerRole? Role { get; init; }
}

/// <summary>"Sort the machines" of a client: one line per machine.</summary>
public sealed record ServerClassesRequest
{
    public IReadOnlyList<ServerClassItem> Items { get; init; } = [];
}
