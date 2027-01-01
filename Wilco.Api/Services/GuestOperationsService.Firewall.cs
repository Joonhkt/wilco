using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Firewall of a VM (Firewall tab of the page): read (enabled, policies, rules), enabled or disabled,
///     a rule added at the top. Each write goes through <see cref="ExecuteAsync" />: arming, audit of success as of failure.
/// </summary>
internal sealed partial class GuestOperationsService
{
    public async Task<GuestFirewallDto> GetFirewallAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var optionsTask = reader.GetAsync<JsonElement>($"{context.Path}/firewall/options", ct: ct);
        var rulesTask = reader.GetAsync<JsonElement>($"{context.Path}/firewall/rules", ct: ct);
        var clusterTask = DatacenterFirewallEnabledAsync(reader, context, ct);
        var macrosTask = ClusterFirewallService.MacrosAsync(reader, logger, ct);
        var aliasesTask = AliasNamesAsync(reader, context, ct);
        var ipSetsTask = IpSetNamesAsync(reader, context, ct);
        var options = await optionsTask;
        var rules = await rulesTask;
        var (enabled, policyIn, policyOut) = ClusterFirewallParsers.Options(options);
        var isObject = options.ValueKind == JsonValueKind.Object;
        return new GuestFirewallDto
        {
            Enabled = enabled, PolicyIn = policyIn, PolicyOut = policyOut, Rules = ClusterFirewallParsers.Rules(rules),
            // MAC filter active by default in Proxmox (absent: active), IP filter inactive by default.
            MacFilter = !isObject || !options.TryGetProperty("macfilter", out _) || NodeParsers.Flag(options, "macfilter"),
            IpFilter = isObject && NodeParsers.Flag(options, "ipfilter"),
            LogLevelIn = (isObject ? NodeParsers.Text(options, "log_level_in") : null) ?? "nolog",
            LogLevelOut = (isObject ? NodeParsers.Text(options, "log_level_out") : null) ?? "nolog",
            Digest = ClusterFirewallParsers.Digest(rules, options), DatacenterEnabled = await clusterTask, Macros = await macrosTask,
            Aliases = await aliasesTask, IpSets = await ipSetsTask
        };
    }

    /// <summary>Rule checked as in the front end, macro included against those read on this Proxmox.</summary>
    private async Task ValidRuleAsync(GuestContext context, FirewallRuleRequest request, CancellationToken ct)
    {
        var reader = clients.CreateReader(context.Datacenter);
        var macros = string.IsNullOrWhiteSpace(request.Macro) ? null : await ClusterFirewallService.MacrosAsync(reader, logger, ct);
        // Aliases read only if a source or destination references one (otherwise no extra call); unreadable: Proxmox decides.
        var aliases = FirewallValidator.UnknownAlias(request.Source, []) is null && FirewallValidator.UnknownAlias(request.Dest, []) is null ? null : await AliasNamesAsync(reader, context, ct);
        // IPSets read only if a source or destination references one ("+name"): Proxmox answered "no such ipset" in English.
        var ipSets = FirewallValidator.UnknownIpSet(request.Source, []) is null && FirewallValidator.UnknownIpSet(request.Dest, []) is null ? null : await IpSetNamesAsync(reader, context, ct);
        if (FirewallValidator.Rule(request, macros, aliases, ipSets) is { } error)
            throw ApiException.Validation(error);
    }

    /// <summary>IPSets of the VM and of the datacenter (GET …/firewall/ipset); null if they cannot be read (missing right…): nothing is then
    /// checked.</summary>
    private async Task<IReadOnlyList<string>?> IpSetNamesAsync(ProxmoxClient reader, GuestContext context, CancellationToken ct)
    {
        try
        {
            var guestTask = reader.GetAsync<JsonElement>($"{context.Path}/firewall/ipset", ct: ct);
            var clusterTask = reader.GetAsync<JsonElement>("cluster/firewall/ipset", ct: ct);
            return [.. ClusterFirewallParsers.Names(await guestTask, "name").Concat(ClusterFirewallParsers.Names(await clusterTask, "name")).Select(s => s.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("IPSets du pare-feu de {Guest} illisibles : {Message}", context.Guest.Name, ex.Message);
            return null;
        }
    }

    /// <summary>Aliases of the VM and of the datacenter (GET …/firewall/aliases); null if they cannot be read (missing right…): nothing is
    /// then checked.</summary>
    private async Task<IReadOnlyList<string>?> AliasNamesAsync(ProxmoxClient reader, GuestContext context, CancellationToken ct)
    {
        try
        {
            var guestTask = reader.GetAsync<JsonElement>($"{context.Path}/firewall/aliases", ct: ct);
            var clusterTask = reader.GetAsync<JsonElement>("cluster/firewall/aliases", ct: ct);
            return [.. ClusterFirewallParsers.Aliases(await guestTask).Concat(ClusterFirewallParsers.Aliases(await clusterTask)).Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Alias du pare-feu de {Guest} illisibles : {Message}", context.Guest.Name, ex.Message);
            return null;
        }
    }

    /// <summary>Datacenter firewall enabled (GET /cluster/firewall/options); null if it cannot be read (missing right…).</summary>
    private async Task<bool?> DatacenterFirewallEnabledAsync(ProxmoxClient reader, GuestContext context, CancellationToken ct)
    {
        try
        {
            return ClusterFirewallParsers.Options(await reader.GetAsync<JsonElement>("cluster/firewall/options", ct: ct)).Enabled;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Pare-feu du datacenter {Datacenter} illisible : {Message}", context.Datacenter.Name, ex.Message);
            return null;
        }
    }

    public async Task<OperationResult> SetFirewallAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var description = string.Format(CultureInfo.CurrentCulture, enabled ? Messages.GuestFirewall_Enabled : Messages.GuestFirewall_Disabled, context.Guest.Name);
        return await ExecuteAsync(context, user, AuditActions.Firewall, description, enabled ? "pare-feu de la VM activé" : "pare-feu de la VM désactivé",
            async client =>
            {
                await KeepOwnVmOpenAsync(context, state => state with { Enabled = enabled }, ct);
                return await client.PutAsync($"{context.Path}/firewall/options", [new("enable", enabled ? "1" : "0")], ct);
            }, ct: ct);
    }

    /// <summary>
    ///     "Firewall options" card: enabled, inbound and outbound policies, MAC and IP filters, log
    ///     levels, in one armed and audited write.
    /// </summary>
    public async Task<OperationResult> SetFirewallOptionsAsync(string datacenterId, int vmId, GuestFirewallOptionsRequest request, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (FirewallValidator.GuestOptions(request) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var description = string.Format(CultureInfo.CurrentCulture, Messages.GuestFirewall_OptionsSaved, context.Guest.Name);
        var details = $"options du pare-feu : {(request.Enabled ? "activé" : "désactivé")}, entrée {request.PolicyIn}, sortie {request.PolicyOut}, "
                      + $"MAC {(request.MacFilter ? "oui" : "non")}, IP {(request.IpFilter ? "oui" : "non")}, journal {request.LogLevelIn}/{request.LogLevelOut}";
        return await FirewallChangeAsync(context, user, description, details,
            async client =>
            {
                await KeepOwnVmOpenAsync(context, state => state with { Enabled = request.Enabled, PolicyIn = request.PolicyIn }, ct);
                return await client.PutAsync($"{context.Path}/firewall/options",
                [
                    new("enable", request.Enabled ? "1" : "0"), new("policy_in", request.PolicyIn), new("policy_out", request.PolicyOut),
                    new("macfilter", request.MacFilter ? "1" : "0"), new("ipfilter", request.IpFilter ? "1" : "0"), new("log_level_in", request.LogLevelIn),
                    new("log_level_out", request.LogLevelOut)
                ], ct);
            }, ct);
    }

    public async Task<IReadOnlyList<FirewallLogLineDto>> GetFirewallLogAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var lines = (int)Math.Clamp(settings.GetInteger(Entities.Settings.ReseauSettings.FirewallLogLines), 10, 1000);
        return await ClusterFirewallService.ReadLogAsync(clients.CreateReader(context.Datacenter), $"{context.Path}/firewall/log", lines, ct);
    }

    public async Task<OperationResult> AddFirewallRuleAsync(string datacenterId, int vmId, FirewallRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await ValidRuleAsync(context, request, ct);
        var rule = ClusterFirewallRules.ToRule(request, 0);
        var description = string.Format(CultureInfo.CurrentCulture, Messages.GuestFirewall_RuleAdded, context.Guest.Name);
        return await ExecuteAsync(context, user, AuditActions.Firewall, description, $"règle ajoutée en tête : {ClusterFirewallRules.Describe(rule)}",
            async client =>
            {
                await KeepOwnVmOpenAsync(context, state => state with { Rules = ClusterFirewallRules.Added(state.Rules, rule) }, ct);
                return await client.PostAsync($"{context.Path}/firewall/rules", ClusterFirewallRules.Form(request, null), ct);
            }, ct: ct);
    }

    /// <summary>
    ///     Modifies the rule at this position ("Edit" reopens the add window; the "Active" box too): re-read just before,
    ///     emptied fields cleared, read version sent (refused if the list has changed). Allowed with the firewall disabled.
    /// </summary>
    public async Task<OperationResult> UpdateFirewallRuleAsync(string datacenterId, int vmId, int pos, FirewallRuleRequest request, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await ValidRuleAsync(context, request, ct);
        var (current, digest) = await RuleAtAsync(context, pos, request.Digest, ct);
        var rule = ClusterFirewallRules.ToRule(request, pos) with { Sport = current.Sport };
        var description = string.Format(CultureInfo.CurrentCulture, Messages.GuestFirewall_RuleUpdated, pos + 1, context.Guest.Name);
        return await FirewallChangeAsync(context, user, description, $"règle {pos + 1} modifiée : {ClusterFirewallRules.DescribeChange(current, rule)}",
            async client =>
            {
                await KeepOwnVmOpenAsync(context, state => state with { Rules = ClusterFirewallRules.Replaced(state.Rules, pos, rule) }, ct);
                return await client.PutAsync($"{context.Path}/firewall/rules/{Pos(pos)}", [.. ClusterFirewallRules.Form(request, current), .. Digest(digest)], ct);
            }, ct);
    }

    /// <summary>Deletes the rule at this position (one window: the rule, the target, the arming); the others keep their order.</summary>
    public async Task<OperationResult> DeleteFirewallRuleAsync(string datacenterId, int vmId, int pos, string? digest, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (current, read) = await RuleAtAsync(context, pos, digest, ct);
        var description = string.Format(CultureInfo.CurrentCulture, Messages.GuestFirewall_RuleDeleted, pos + 1, context.Guest.Name);
        return await FirewallChangeAsync(context, user, description, $"règle {pos + 1} supprimée : {ClusterFirewallRules.Describe(current)}",
            async client =>
            {
                await KeepOwnVmOpenAsync(context, state => state with { Rules = ClusterFirewallRules.Removed(state.Rules, pos) }, ct);
                return await client.DeleteAsync($"{context.Path}/firewall/rules/{Pos(pos)}", Digest(read).ToDictionary(), ct);
            }, ct);
    }

    /// <summary>Refuses a change after which nobody could open the application any more, on the VM that carries it (<see cref="OwnVmFirewall" />).</summary>
    private Task KeepOwnVmOpenAsync(GuestContext context, Func<FirewallState, FirewallState> change, CancellationToken ct) =>
        services.GetService<OwnVmFirewall>()?.CheckGuestAsync(context, change, ct) ?? Task.CompletedTask;

    /// <summary>Rule re-read at its position and firewall version; refused if the version read by the window is missing or no longer the right one.</summary>
    private async Task<(FirewallRuleDto Rule, string? Digest)> RuleAtAsync(GuestContext context, int pos, string? expected, CancellationToken ct)
    {
        var known = ClusterFirewallService.ReadVersion(expected);
        var reader = clients.CreateReader(context.Datacenter);
        var optionsTask = reader.GetAsync<JsonElement>($"{context.Path}/firewall/options", ct: ct);
        var rulesJson = await reader.GetAsync<JsonElement>($"{context.Path}/firewall/rules", ct: ct);
        var digest = ClusterFirewallParsers.Digest(rulesJson, await optionsTask);
        if (!string.Equals(known, digest, StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Firewall_Changed);
        var rules = ClusterFirewallParsers.Rules(rulesJson);
        var rule = rules.FirstOrDefault(r => r.Pos == pos) ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Firewall_RuleUnknown, pos));
        return (rule, digest);
    }

    /// <summary>Write of a rule through <see cref="ExecuteAsync" />; a version refused by Proxmox (list changed in the meantime) becomes the
    /// clear refusal.</summary>
    private async Task<OperationResult> FirewallChangeAsync(GuestContext context, AppUser user, string description, string details,
        Func<ProxmoxClient, Task<string?>> write, CancellationToken ct) =>
        await FirewallChangeAsync(context, user, description, details, write, AuditActions.Firewall, ct);

    private async Task<OperationResult> FirewallChangeAsync(GuestContext context, AppUser user, string description, string details,
        Func<ProxmoxClient, Task<string?>> write, string action, CancellationToken ct)
    {
        try
        {
            return await ExecuteAsync(context, user, action, description, details, write, ct: ct);
        }
        catch (ApiException ex) when (ex.Message.Contains("detected modified configuration", StringComparison.OrdinalIgnoreCase))
        {
            throw ApiException.Conflict(Messages.Firewall_Changed);
        }
    }

    private static string Pos(int pos) => pos.ToString(CultureInfo.InvariantCulture);

    private static List<KeyValuePair<string, string?>> Digest(string? digest) => digest is { Length: > 0 } ? [new("digest", digest)] : [];
}
