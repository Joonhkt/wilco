using Entities.Interfaces;
using Entities.Services;
using Microsoft.AspNetCore.Components;

namespace Wilco.Services;

/// <summary>
///     Address of a page by name: "/datacenters/dc-a", "/pbs/sauvegardes" lead to the same identifier as the old
///     address; a still unknown name makes the list be read once more, an identifier goes through as is.
/// </summary>
internal sealed class RouteResolver(IProxmoxApiClient api, NavigationManager navigation)
{
    /// <summary>Identifier of the datacenter of an address (name or identifier).</summary>
    public async Task<string> DatacenterIdAsync(string segment)
    {
        if (RouteNames.DatacenterId(segment) is { } id)
            return id;
        var servers = await api.GetDatacentersAsync();
        if (RouteNames.DatacenterId(segment) is { } named)
            return named;
        // "/datacenters/1/…": the No. shown in the header opens the datacenter, and the address becomes that of the name.
        if (servers.Data is not { } list || RouteNames.IdByNumber(list, segment) is not { } byNumber)
            return segment;
        if (RouteNames.DatacenterUrlWithName(navigation.ToBaseRelativePath(navigation.Uri).Insert(0, "/"), segment, RouteNames.Datacenter(byNumber)) is { } url)
            navigation.NavigateTo(url, replace: true);
        return byNumber;
    }

    /// <summary>Datacenter of "?dc=" (name or identifier); if absent, it stays so.</summary>
    public async Task<string?> DatacenterQueryAsync(string? segment) =>
        string.IsNullOrEmpty(segment) ? segment : await DatacenterIdAsync(segment);

    /// <summary>Identifier of the PBS server of an address (name or identifier).</summary>
    public async Task<string> PbsIdAsync(string segment)
    {
        if (RouteNames.PbsId(segment) is { } id)
            return id;
        var servers = await api.GetPbsServersAsync();
        // "/pbs/1": the No. shown in the page header also opens the server.
        return RouteNames.PbsId(segment) ?? (servers.Data is { } list ? RouteNames.IdByNumber(list, segment) : null) ?? segment;
    }
}
