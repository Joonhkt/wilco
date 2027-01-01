using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;


namespace Wilco.Demo;

internal sealed partial class DemoSeeder
{
    /// <summary>
    ///     Demo: wilco SSH key created if needed, then each node of the fake datacenters reached ("Try"), as
    ///     the administrator would do in Integrations; the Services page and the Links view thus have their VMs read. False: datacenters not ready yet.
    /// </summary>
    private async Task<bool> SeedNodeSshAsync(CancellationToken ct)
    {
        try
        {
            if (!await nodeSsh.IsReadyAsync(ct))
                await nodeSsh.CreateKeyAsync(AppUser.System, ct);
            var all = await datacenters.GetAllAsync(ct);
            if (all.Count == 0)
                return false;
            foreach (var datacenter in all)
            {
                var joined = await nodeSsh.JoinedAsync(datacenter.Id, ct);
                foreach (var node in (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online && !joined.ContainsKey(n.Name)))
                    await nodeSsh.TestAsync(datacenter.Id, node.Name, AppUser.System, ct);
            }

            // As if the administrator had compared the fingerprints of the fake nodes.
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.AppSettings.Where(s => s.Key.StartsWith(HostKeys.Nodes)).ExecuteDeleteAsync(ct);

            logger.LogInformation("Démo : nœuds joints par la clé SSH (services des VM lus)");
            return true;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogDebug("Démo : nœuds pas encore joints ({Message})", ex.Message);
            return false;
        }
    }
}
