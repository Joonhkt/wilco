using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public interface IProxmoxAlertsService
{
    /// <summary>State of the Proxmox alerts of a datacenter (read-only; a refused read gives its reason without failing).</summary>
    Task<ProxmoxAlertsDto> GetAsync(string datacenterId, CancellationToken ct);

    /// <summary>Sets (or updates) wilco's sendmail target and "all" rule, then the test email if requested; armed, audited.</summary>
    Task<ProxmoxAlertsDto> EnableAsync(string datacenterId, ProxmoxAlertsRequest request, AppUser user, CancellationToken ct);

    /// <summary>Removes wilco's rule then target: alerts go back to root@host; armed, audited.</summary>
    Task<ProxmoxAlertsDto> DisableAsync(string datacenterId, AppUser user, CancellationToken ct);
}

/// <summary>
///     "Proxmox alerts". Rules: <see cref="ProxmoxAlertsRules" />. Every write goes through the armed client (veto); nothing
///     else is touched in Proxmox (neither the "mail-to-root" target, nor the default rule); no wilco secret is written there.
/// </summary>
internal sealed class ProxmoxAlertsService(IInventoryService inventory, IProxmoxClientFactory clients, IIntegrationStore integrations, IAuditService audit)
    : IProxmoxAlertsService
{
    private const string Targets = "cluster/notifications/endpoints/sendmail";
    private const string Matchers = "cluster/notifications/matchers";

    public async Task<ProxmoxAlertsDto> GetAsync(string datacenterId, CancellationToken ct) =>
        await ReadAsync(await inventory.GetDatacenterAsync(datacenterId, ct), null, ct);

    public async Task<ProxmoxAlertsDto> EnableAsync(string datacenterId, ProxmoxAlertsRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Details = ProxmoxAlertsRules.Describe(request.Address, null, null) };
        if (ProxmoxAlertsRules.Address(request.Address) is { } error)
        {
            await audit.LogAsync(user, AuditActions.ProxmoxAlertsOn, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(error));
            throw ApiException.Validation(error);
        }

        string? testError = null;
        try
        {
            var reader = clients.CreateReader(datacenter);
            var targetExists = ProxmoxAlertsRules.Exists(await reader.GetAsync<JsonElement>(Targets, ct: ct));
            var matcherExists = ProxmoxAlertsRules.Exists(await reader.GetAsync<JsonElement>(Matchers, ct: ct));
            var writer = clients.CreateWriter(datacenter, user);
            // The target first: the rule names it, Proxmox refuses a rule towards a missing target.
            if (targetExists)
                await writer.PutAsync($"{Targets}/{ProxmoxAlertsRules.Name}", ProxmoxAlertsRules.TargetForm(request.Address, create: false), ct);
            else
                await writer.PostAsync(Targets, ProxmoxAlertsRules.TargetForm(request.Address, create: true), ct);
            if (matcherExists)
                await writer.PutAsync($"{Matchers}/{ProxmoxAlertsRules.Name}", ProxmoxAlertsRules.MatcherForm(create: false), ct);
            else
                await writer.PostAsync(Matchers, ProxmoxAlertsRules.MatcherForm(create: true), ct);
            if (request.SendTest)
            {
                // Test refused: the target stays set, the relay's message comes back to the dialog.
                try
                {
                    await writer.PostAsync($"cluster/notifications/targets/{ProxmoxAlertsRules.Name}/test", null, ct);
                }
                catch (ProxmoxApiException ex)
                {
                    testError = ex.Message;
                }
            }
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.ProxmoxAlertsOn, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message));
            throw;
        }

        await audit.LogAsync(user, AuditActions.ProxmoxAlertsOn, AuditEntityTypes.Datacenter, datacenter.Id,
            context with { Details = ProxmoxAlertsRules.Describe(request.Address, request.SendTest ? true : null, testError) });
        return await ReadAsync(datacenter, testError, ct);
    }

    public async Task<ProxmoxAlertsDto> DisableAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter };
        try
        {
            var reader = clients.CreateReader(datacenter);
            var targetExists = ProxmoxAlertsRules.Exists(await reader.GetAsync<JsonElement>(Targets, ct: ct));
            var matcherExists = ProxmoxAlertsRules.Exists(await reader.GetAsync<JsonElement>(Matchers, ct: ct));
            var writer = clients.CreateWriter(datacenter, user);
            // The rule first: a target still cited by a rule cannot be deleted.
            if (matcherExists)
                await writer.DeleteAsync($"{Matchers}/{ProxmoxAlertsRules.Name}", ct: ct);
            if (targetExists)
                await writer.DeleteAsync($"{Targets}/{ProxmoxAlertsRules.Name}", ct: ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.ProxmoxAlertsOff, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message));
            throw;
        }

        await audit.LogAsync(user, AuditActions.ProxmoxAlertsOff, AuditEntityTypes.Datacenter, datacenter.Id, context);
        return await ReadAsync(datacenter, null, ct);
    }

    private async Task<ProxmoxAlertsDto> ReadAsync(DatacenterRecord datacenter, string? testError, CancellationToken ct)
    {
        var address = ProxmoxAlertsRules.DefaultAddress((await integrations.GetAsync(IntegrationType.Smtp, ct)).Options.ItRecipients);
        var dto = new ProxmoxAlertsDto { DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, DefaultAddress = address, TestError = testError };
        try
        {
            var reader = clients.CreateReader(datacenter);
            var (enabled, mailTo) = ProxmoxAlertsRules.State(await reader.GetAsync<JsonElement>(Targets, ct: ct), await reader.GetAsync<JsonElement>(Matchers, ct: ct));
            return dto with { Enabled = enabled, MailTo = mailTo };
        }
        catch (ApiException ex)
        {
            return dto with { Error = ex.Message };
        }
    }
}
