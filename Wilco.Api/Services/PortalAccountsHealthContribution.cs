using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Services;

/// <summary>
///     Proxmox accounts of the portal clients ("one per client infrastructure"): a portal action only goes out with the account of ITS
///     client, never with <c>wilco-systeme</c> or the datacenter token. One item per datacenter that has active clients and at least one action
///     allowed on the portal: Proxmox identities not active (all their actions are refused), or clients whose account is not ready (named).
/// </summary>
internal sealed class PortalAccountsHealthContribution(IProxmoxIdentityAdmin identities, IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings)
    : IHealthContribution
{
    public string Name => Messages.Sante_Check_PortalAccounts;

    /// <summary>Clients (display name) whose account is not ready, sorted; all of them if identities are not active; none before the first pass.</summary>
    internal static IReadOnlyList<string> Missing(IEnumerable<(string Code, string Name)> clients, PortalAccountsState state)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(state);
        if (state.Enabled && !state.Known)
            return [];
        return
        [
            .. clients.Where(c => !state.Enabled || ProxmoxIdentityRules.ClientUserId(c.Code) is not { } user || !state.Ready.Contains(user, StringComparer.Ordinal))
                .Select(c => c.Name).Order(StringComparer.CurrentCulture)
        ];
    }

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        if (dc.Kind != EndpointKind.Pve || IdentityPrep.PortalPrivileges(settings.GetText(PortailSettings.AllowedGestures)).Count == 0)
            return;
        List<(string Code, string Name)> clients;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            clients = (await db.Clients.AsNoTracking().Where(c => c.Active && c.DatacenterId == dc.Id).Select(c => new { c.Code, c.Name }).ToListAsync(ct))
                .Select(c => (c.Code, c.Name)).ToList();
        if (clients.Count == 0)
            return;
        var state = identities.PortalAccounts(dc);
        var missing = Missing(clients, state);
        if (missing.Count == 0)
            return;
        var link = $"/datacenters/{Uri.EscapeDataString(dc.Id)}";
        if (!state.Enabled)
        {
            add(new HealthService.AlertId(HealthCheckIds.PortalAccounts), HealthSeverity.Warning, () => Messages.Sante_Category_Security,
                () => Messages.Health_PortalAccounts_Disabled, () => Messages.Health_PortalAccounts_Disabled_Detail, link,
                () => [.. missing.Select(name => new HealthItemDto { Label = name, Link = link })]);
            return;
        }

        add(new HealthService.AlertId(HealthCheckIds.PortalAccounts), HealthSeverity.Warning, () => Messages.Sante_Category_Security,
            () => string.Format(CultureInfo.CurrentCulture, Words.Of(missing.Count, Messages.Health_PortalAccounts_Missing_One, Messages.Health_PortalAccounts_Missing_Many),
                missing.Count),
            () => Messages.Health_PortalAccounts_Missing_Detail, link, () => [.. missing.Select(name => new HealthItemDto { Label = name, Link = link })]);
    }
}
