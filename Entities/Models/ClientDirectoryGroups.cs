namespace Entities.Models;

/// <summary>Directory a linked group comes from: the team's internal Entra, or the separate directory for clients.</summary>
public enum GroupDirectory
{
    Staff,
    Clients,
}

/// <summary>Scope of a group of the client directory: a client, or a partner (all its attached clients).</summary>
public enum PortalScopeType
{
    Client,
    Partner,
}

/// <summary>Portal role given by a group of the client directory: viewing (see) or operation (start, stop, restore).</summary>
public enum PortalRole
{
    Consultation,
    Exploitation,
}

/// <summary>Group of the client directory linked to a client or a partner, with its portal role.</summary>
public sealed record ClientDirectoryLinkDto(
    string GroupId,
    string? GroupName,
    PortalRole Role,
    PortalScopeType ScopeType,
    string ScopeCode,
    string ScopeName,
    DateTimeOffset UpdatedAt,
    string UpdatedBy);

/// <summary>"Linked groups" tab, client directory side: the links, the partners that can be chosen, and whether Graph is readable.</summary>
public sealed record ClientDirectoryGroupsDto(IReadOnlyList<ClientDirectoryLinkDto> Links, IReadOnlyList<PartnerChoiceDto> Partners, bool DirectoryReadable);

public sealed record PartnerChoiceDto(string Code, string Name, IReadOnlyList<string> Clients);

/// <summary>Group found in the client directory (Graph); null name: read without Graph (pasted identifier), "unknown name".</summary>
public sealed record ClientDirectoryGroupDto(string Id, string? Name, int? MemberCount, IReadOnlyList<string> Members);

/// <summary>Search in the client directory: Readable is false as long as the directory engine has no Graph token.</summary>
public sealed record ClientDirectoryGroupSearchDto(bool Readable, IReadOnlyList<ClientDirectoryGroupDto> Groups);

/// <summary>Link (or edit) a group of the client directory.</summary>
public sealed record ClientDirectoryLinkRequest
{
    public string GroupId { get; init; } = "";
    public string? GroupName { get; init; }
    public PortalRole Role { get; init; }
    public PortalScopeType ScopeType { get; init; }
    public string ScopeCode { get; init; } = "";
}

/// <summary>State ⑥ before linking: people of the group already in another group linked elsewhere (the portal will ask them which one to open).</summary>
public sealed record ClientDirectoryPreviewDto(bool Readable, IReadOnlyList<SharedPersonDto> Shared, bool Partial = false);

public sealed record SharedPersonDto(string Person, string Group);
