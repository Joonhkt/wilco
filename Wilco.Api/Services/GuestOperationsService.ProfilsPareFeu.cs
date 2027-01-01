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

public partial interface IGuestOperationsService
{
    /// <summary>Firewall of a VM read for profiles: enabled, policies, and the plan of their application; nothing is written.</summary>
    Task<GuestFirewallProfileRead> PreviewFirewallProfilesAsync(string datacenterId, int vmId, IReadOnlyList<FirewallProfileResolved> profiles, CancellationToken ct);

    /// <summary>
    ///     Applies profiles to the firewall of a VM: options set, only the marked rules of these profiles replaced (never those
    ///     written by hand), by <c>ExecuteAsync</c> (arming veto, success and failure audit); null: already in place, nothing written.
    /// </summary>
    /// <remarks><paramref name="tickNics" />: "Proxmox firewall" ticked on the cards that don't have it, in the same write.</remarks>
    Task<OperationResult?> ApplyFirewallProfilesAsync(string datacenterId, int vmId, IReadOnlyList<FirewallProfileResolved> profiles, AppUser user,
        CancellationToken ct, bool tickNics = false);

    /// <summary>
    ///     "Remove from this VM": only the marked rules of this profile are deleted (never those written by hand nor of another
    ///     profile), by <c>ExecuteAsync</c> (arming veto, success and failure audit); null: no rule of this profile, nothing written.
    /// </summary>
    Task<OperationResult?> RemoveFirewallProfileAsync(string datacenterId, int vmId, string profileKey, string profileName, AppUser user, CancellationToken ct);
}

/// <summary>Firewall of a VM read for profiles: name, state, plan and options to change.</summary>
public sealed record GuestFirewallProfileRead(
    string Name,
    bool Enabled,
    string PolicyIn,
    string PolicyOut,
    FirewallProfilePlan Plan,
    IReadOnlyList<KeyValuePair<string, string?>> Options,
    IReadOnlyList<KeyValuePair<string, string>> NicsWithoutFirewall);

/// <summary>Firewall profiles applied to a VM or LXC (Tools › Firewall profiles, page › Firewall, Inventory).</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<GuestFirewallProfileRead> PreviewFirewallProfilesAsync(string datacenterId, int vmId, IReadOnlyList<FirewallProfileResolved> profiles,
        CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await KnownProfileNamesAsync(context, profiles, ct);
        return (await ReadForProfilesAsync(context, profiles, ct)).Read;
    }

    /// <summary>
    ///     An alias or IPSet cited by a rule of a profile ("Administration from" = "abc") must exist on the VM or the
    ///     datacenter, refused from the preview with its name; otherwise Proxmox applied some of the rules and refused the rest in English.
    /// </summary>
    private async Task KnownProfileNamesAsync(GuestContext context, IReadOnlyList<FirewallProfileResolved> profiles, CancellationToken ct)
    {
        var rules = profiles.SelectMany(p => p.Rules).ToList();
        bool Cites(Func<string?, string?> unknown) => rules.Any(r => unknown(r.Source) is not null || unknown(r.Dest) is not null);
        if (!Cites(v => FirewallValidator.UnknownAlias(v, [])) && !Cites(v => FirewallValidator.UnknownIpSet(v, [])))
            return;
        var reader = clients.CreateReader(context.Datacenter);
        var aliases = Cites(v => FirewallValidator.UnknownAlias(v, [])) ? await AliasNamesAsync(reader, context, ct) : null;
        var ipSets = Cites(v => FirewallValidator.UnknownIpSet(v, [])) ? await IpSetNamesAsync(reader, context, ct) : null;
        foreach (var rule in rules)
        {
            if (aliases is not null && (FirewallValidator.UnknownAlias(rule.Source, aliases) ?? FirewallValidator.UnknownAlias(rule.Dest, aliases)) is { } alias)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallAliasUnknown, alias));
            if (ipSets is not null && (FirewallValidator.UnknownIpSet(rule.Source, ipSets) ?? FirewallValidator.UnknownIpSet(rule.Dest, ipSets)) is { } ipSet)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallIpSetUnknown, ipSet));
        }
    }

    public async Task<OperationResult?> ApplyFirewallProfilesAsync(string datacenterId, int vmId, IReadOnlyList<FirewallProfileResolved> profiles, AppUser user,
        CancellationToken ct, bool tickNics = false)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await KnownProfileNamesAsync(context, profiles, ct);
        var (read, rules, configDigest) = await ReadForProfilesAsync(context, profiles, ct);
        var nics = tickNics ? read.NicsWithoutFirewall : [];
        if (read.Plan.RulesUnchanged && read.Options.Count == 0 && nics.Count == 0)
            return null;
        var names = string.Join(", ", profiles.Select(p => p.Name));
        var description = string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_Applied, names, context.Guest.Name);
        var details = $"profils {names} : {read.Plan.Adds.Count} règle(s) posée(s), {read.Plan.Deletes.Count} retirée(s)"
                      + (read.Options.Count > 0 ? $", options {string.Join(", ", read.Options.Select(o => $"{o.Key}={o.Value}"))}" : "")
                      + (nics.Count > 0 ? $", pare-feu coché sur {string.Join(", ", nics.Select(n => n.Key))}" : "");
        return await FirewallChangeAsync(context, user, description, details, async client =>
        {
            await KeepOwnVmOpenAsync(context, state => state with
            {
                Rules = read.Plan.Result, Enabled = state.Enabled || profiles.Any(p => p.EnableFirewall),
                PolicyIn = FirewallProfileRules.PolicyIn(profiles) ?? state.PolicyIn
            }, ct);
            await ClusterFirewallService.WriteProfileRulesAsync(client, $"{context.Path}/firewall", rules, read.Plan, read.Options, ct);
            if (nics.Count > 0)
            {
                // Lines sent back whole: with the version read, a card changed in the meantime is refused, never undone.
                var form = nics.ToDictionary(n => n.Key, n => (string?)NicEditRules.WithFirewall(n.Value));
                if (configDigest is { Length: > 0 })
                    form["digest"] = configDigest;
                await client.PutAsync($"{context.Path}/config", form, ct);
            }

            return null;
        }, AuditActions.FirewallProfileApply, ct);
    }

    public async Task<OperationResult?> RemoveFirewallProfileAsync(string datacenterId, int vmId, string profileKey, string profileName, AppUser user,
        CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var rules = ClusterFirewallParsers.Rules(await reader.GetAsync<JsonElement>($"{context.Path}/firewall/rules", ct: ct));
        var plan = FirewallProfileRules.RemovalPlan(rules, profileKey);
        if (plan.RulesUnchanged)
            return null;
        var description = string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_Removed, profileName, context.Guest.Name);
        return await FirewallChangeAsync(context, user, description, $"profil {profileName} retiré : {plan.Deletes.Count} règle(s) retirée(s)", async client =>
        {
            await KeepOwnVmOpenAsync(context, state => state with { Rules = plan.Result }, ct);
            await ClusterFirewallService.WriteProfileRulesAsync(client, $"{context.Path}/firewall", rules, plan, [], ct);
            return null;
        }, AuditActions.FirewallProfileRemove, ct);
    }

    /// <summary>Options and rules read, profile plan, options to change (activation, policies set and different), version of the configuration read.</summary>
    private async Task<(GuestFirewallProfileRead Read, IReadOnlyList<FirewallRuleDto> Rules, string? ConfigDigest)> ReadForProfilesAsync(GuestContext context, IReadOnlyList<FirewallProfileResolved> profiles,
        CancellationToken ct)
    {
        var reader = clients.CreateReader(context.Datacenter);
        var optionsTask = reader.GetAsync<JsonElement>($"{context.Path}/firewall/options", ct: ct);
        var configTask = reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct);
        var rules = ClusterFirewallParsers.Rules(await reader.GetAsync<JsonElement>($"{context.Path}/firewall/rules", ct: ct));
        var optionsJson = await optionsTask;
        var config = PveJson.TextMap(await configTask);
        var nics = NicEditRules.WithoutFirewall(config);
        var (enabled, policyIn, policyOut) = ClusterFirewallParsers.Options(optionsJson);
        var plan = FirewallProfileRules.Plan(rules, profiles);
        var options = new List<KeyValuePair<string, string?>>();
        if (profiles.Any(p => p.EnableFirewall) && !enabled)
            options.Add(new("enable", "1"));
        if (FirewallProfileRules.PolicyIn(profiles) is { } wantIn && wantIn != policyIn)
            options.Add(new("policy_in", wantIn));
        if (FirewallProfileRules.PolicyOut(profiles) is { } wantOut && wantOut != policyOut)
            options.Add(new("policy_out", wantOut));
        return (new GuestFirewallProfileRead(context.Guest.Name, enabled, policyIn, policyOut, plan, options, nics), rules,
            config.GetValueOrDefault("digest"));
    }
}
