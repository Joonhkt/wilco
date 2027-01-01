namespace Wilco.Api.LinkedModules;

/// <summary>The modules installed with wilco that could not be linked by themselves, for the page.</summary>
internal sealed class FirstLinksRefused(ModuleHub hub, FirstConnectorLink connector)
{
    private volatile IReadOnlyList<string> _Names = [];

    public void Show(FirstLinks.Mark? mark) => _Names = [.. mark?.Refused ?? []];

    /// <summary>As shown in the list, without the ones that somebody linked since.</summary>
    public async Task<IReadOnlyList<string>> NotLinkedAsync(CancellationToken ct)
    {
        var names = _Names;
        if (names.Count == 0)
            return [];
        var modules = await hub.AllAsync(ct);
        return
        [
            .. FirstLinks.Names.Where(n => names.Contains(n.Name)
                && !(n.Name == FirstConnectorLink.Name ? connector.IsLinked : modules.Any(v => v.Module.IsLinked && v.Module.Origin.Picked == n.Name))).Select(n => n.Shown)
        ];
    }

    public async Task<bool> IsConnectedAsync(string name, CancellationToken ct) => name == FirstConnectorLink.Name
        ? connector.IsConnected
        : (await hub.AllAsync(ct)).Any(v => v.Module.Origin.Picked == name && v.ConnectedSince is not null);
}
