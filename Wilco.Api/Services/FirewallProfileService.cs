using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Firewall profiles (Tools › Firewall profiles).</summary>
public interface IFirewallProfileService
{
    Task<IReadOnlyList<FirewallProfileDto>> ListAsync(CancellationToken ct);

    /// <summary>Applications recorded on these targets (VM page, datacenter) or of a profile (save window).</summary>
    Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsAsync(string? profileKey, IReadOnlyCollection<string>? targetIds, CancellationToken ct);

    Task<FirewallProfileDto> CreateAsync(FirewallProfileRequest request, AppUser user, CancellationToken ct);

    /// <summary>Saves the profile (version +1) then updates all its targets: one job per datacenter, one step per target.</summary>
    Task<FirewallProfileSaveDto> UpdateAsync(string key, FirewallProfileRequest request, AppUser user, CancellationToken ct);

    Task<FirewallProfileDto> DuplicateAsync(string key, AppUser user, CancellationToken ct);
    Task DeleteAsync(string key, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<FirewallProfileDto>> RestoreBuiltinsAsync(AppUser user, CancellationToken ct);
    Task<FirewallProfilePreviewDto> PreviewAsync(FirewallProfileApplyRequest request, CancellationToken ct);

    /// <summary>Removes a profile from a VM or an LXC: its marked rules deleted, its application forgotten; null: none of its rules was set.</summary>
    Task<OperationResult?> RemoveFromGuestAsync(string key, string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>Sets the chosen profiles on the targets: one job per datacenter, one step per target, each audited.</summary>
    Task<FirewallProfileJobsDto> ApplyAsync(FirewallProfileApplyRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Firewall profiles: modifying, duplicating, deleting, restoring the templates only writes in wilco (audited, nothing to Proxmox);
///     applying and the automatic update on save write into Proxmox through the armed client (veto), as a job, one step per
///     target: VMs and LXCs through <see cref="IGuestOperationsService" /> (ExecuteAsync), node and datacenter through <see
///     cref="IClusterFirewallService" />
///     (refused if wilco's access to the nodes would be cut). Only the marked rules of the profiles are replaced.
/// </summary>
internal sealed class FirewallProfileService(
    IFirewallProfileStore store,
    IInventoryService inventory,
    IGuestOperationsService guests,
    IClusterFirewallService cluster,
    IJobRunner jobs,
    IAuditService audit,
    ISettingsService? settings = null,
    IAccessContext? access = null,
    IProxmoxClientFactory? clients = null) : IFirewallProfileService
{
    private const string Origin = "/tools/firewall-profiles";

    public async Task<IReadOnlyList<FirewallProfileDto>> ListAsync(CancellationToken ct)
    {
        var all = await store.ListAsync(ct);
        // Profile member of an object group: whoever only reads the infrastructure through profiles only sees theirs; as before otherwise.
        return access?.Scope(Capabilities.Infrastructure) is { } read ? [.. all.Where(p => FirewallProfileMemberRules.Visible(read, p.Key))] : all;
    }

    public async Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsAsync(string? profileKey, IReadOnlyCollection<string>? targetIds, CancellationToken ct)
    {
        // "Apply" window of a target: never the profiles set on a previous VM with the same number (ticked by default on the new VM).
        var list = targetIds is { Count: > 0 } ? await CurrentGuestsOnlyAsync(await store.ApplicationsOfAsync(targetIds, ct), ct) : await store.ApplicationsAsync(profileKey, ct);
        if (profileKey is not null)
            list = list.Where(a => a.ProfileKey == profileKey).ToList();
        var named = new List<FirewallProfileApplicationDto>();
        // "See the infrastructure" scope of the caller: an account limited to a pool only reads its VMs.
        var scope = access?.Scope(Capabilities.Infrastructure) ?? AccessScope.Everything;
        foreach (var application in list)
            if (scope.IsEverything || await CoversAsync(scope, application.Target, ct))
                named.Add(application with { TargetName = await TargetNameAsync(application.Target, ct) });
        return named;
    }

    public async Task<FirewallProfileDto> CreateAsync(FirewallProfileRequest request, AppUser user, CancellationToken ct)
    {
        Valid(request);
        await NameFreeAsync(request.Name, null, ct);
        var created = await store.CreateAsync(request, null, user.Email, ct);
        await LogAsync(user, AuditActions.FirewallProfileCreate, created, $"profil créé : {Summary(created)}");
        return created;
    }

    public async Task<FirewallProfileSaveDto> UpdateAsync(string key, FirewallProfileRequest request, AppUser user, CancellationToken ct)
    {
        Valid(request);
        await NameFreeAsync(request.Name, key, ct);
        var before = await ShownAsync(key, request.Version, ct);
        // A vanished target (VM, node, datacenter deleted) has nothing left to update: its application is removed (audited), not run to failure.
        var (applications, removed) = await DropVanishedAsync(before, await store.ApplicationsAsync(key, ct), user, ct);
        // A new mandatory answer without a proposed value would make each target fail: refused before saving.
        var candidate = FirewallProfileStoreView(before, request);
        foreach (var application in applications)
        {
            if (FirewallProfileRules.Resolve(candidate, application.Values).Error is { } error)
                throw ApiException.Validation(error);
        }

        // Policy changed: the other profiles set on the same target must not set inbound or outbound differently (refusal of the
        // "Apply" window), listed target by target; a profile that does not touch the policies overwrites nothing.
        if (before.PolicyIn != request.PolicyIn || before.PolicyOut != request.PolicyOut)
            await RefuseOtherProfileConflictsAsync(key, candidate, applications, ct);

        // The targets are updated through armed writes: without the arming of each of their datacenters, nothing is saved.
        await EnsureArmedAsync(before, applications, user, ct);
        await ShownAsync(key, request.Version, ct);
        var saved = await store.UpdateAsync(key, request, user.Email, ct) ?? throw Unknown(key);
        await LogAsync(user, AuditActions.FirewallProfileUpdate, saved, $"profil modifié (version {saved.Version}) : {Summary(saved)} ; {applications.Count} cible(s) à mettre à jour");
        var jobsLaunched = applications.Count == 0
            ? []
            : await LaunchAsync(applications.Select(a => (a.Target, a.Values)).ToList(), [saved],
                count => string.Format(CultureInfo.CurrentCulture, Words.Of(count, Messages.FwProfile_Job_Update_One, Messages.FwProfile_Job_Update_Many), count, saved.Name), user, ct);
        return new FirewallProfileSaveDto { Profile = saved, Jobs = jobsLaunched, RemovedTargets = removed };
    }

    /// <summary>Arming checked for each datacenter of the targets; a refusal is audited (failure) before being raised.</summary>
    private async Task EnsureArmedAsync(FirewallProfileDto profile, IReadOnlyList<FirewallProfileApplicationDto> applications, AppUser user, CancellationToken ct)
    {
        if (clients is null)
            return;
        foreach (var datacenterId in applications.Select(a => a.Target.DatacenterId).Distinct(StringComparer.Ordinal))
        {
            try
            {
                await clients.EnsureArmedAsync(await inventory.GetDatacenterAsync(datacenterId, ct), user, OperationCodes.ForTool(ToolIds.FirewallProfiles), ct);
            }
            catch (ApiException ex)
            {
                await audit.LogAsync(user, AuditActions.FirewallProfileUpdate, AuditEntityTypes.Setting, profile.Key,
                    new AuditContext { EntityName = profile.Name, Details = ex.Message, Success = false });
                throw;
            }
        }
    }

    /// <summary>Applications whose target still exists; the others are removed from the database with one audit line each.</summary>
    private async Task<(IReadOnlyList<FirewallProfileApplicationDto> Alive, int Removed)> DropVanishedAsync(FirewallProfileDto profile,
        IReadOnlyList<FirewallProfileApplicationDto> applications, AppUser user, CancellationToken ct)
    {
        var alive = new List<FirewallProfileApplicationDto>();
        var removed = 0;
        foreach (var application in applications)
        {
            if (!await TargetGoneAsync(application.Target, ct))
            {
                // Set on a previous VM with the same number: nothing is pushed to the new VM, the application is forgotten.
                if (await EarlierGuestAsync(application, ct) is not { } born)
                    alive.Add(application);
                else
                {
                    await store.ForgetGuestsAsync(application.Target.DatacenterId, [application.Target.VmId!.Value], born, ct);
                    await LogAsync(user, AuditActions.FirewallProfileUpdate, profile, $"VM remplacée sous le même n°, cible retirée : {application.Target.Id}");
                    removed++;
                }

                continue;
            }

            foreach (var profileKey in await store.RemoveTargetAsync(application.Target.Id, ct))
            {
                var owner = profileKey == profile.Key ? profile : await store.GetAsync(profileKey, ct);
                if (owner is not null)
                    await LogAsync(user, AuditActions.FirewallProfileUpdate, owner, $"cible disparue retirée : {application.Target.Id}");
            }

            removed++;
        }

        return (alive, removed);
    }

    /// <summary>
    ///     Application set on a previous VM with the same number (before the creation of the current VM, margin included): the instant before which
    ///     everything set on this number belongs to the old VM; null for a node, a datacenter, a VM whose creation is unknown or unreadable.
    /// </summary>
    private async Task<DateTimeOffset?> EarlierGuestAsync(FirewallProfileApplicationDto application, CancellationToken ct)
    {
        if (application.Target is not { Kind: FirewallTargetKind.Guest, VmId: { } vmId } target)
            return null;
        try
        {
            var margin = TimeSpan.FromSeconds(settings?.GetInteger(InventaireSettings.ReusedNumberMarginSeconds) ?? 60);
            var born = (await guests.GetCreationAsync(target.DatacenterId, vmId, ct))?.Latest;
            return GuestLifeRules.FromEarlierLife(application.AppliedAt, born, margin) ? born!.Value - margin : null;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>Applications without those set on a previous VM with the same number (forgotten along the way).</summary>
    private async Task<IReadOnlyList<FirewallProfileApplicationDto>> CurrentGuestsOnlyAsync(IReadOnlyList<FirewallProfileApplicationDto> applications,
        CancellationToken ct)
    {
        var kept = new List<FirewallProfileApplicationDto>(applications.Count);
        foreach (var application in applications)
        {
            if (await EarlierGuestAsync(application, ct) is { } born)
                await store.ForgetGuestsAsync(application.Target.DatacenterId, [application.Target.VmId!.Value], born, ct);
            else
                kept.Add(application);
        }

        return kept;
    }

    /// <summary>True only if Proxmox or wilco answer "unknown" (404); a failed read removes nothing.</summary>
    private async Task<bool> TargetGoneAsync(FirewallProfileTarget target, CancellationToken ct)
    {
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(target.DatacenterId, ct);
            switch (target.Kind)
            {
                case FirewallTargetKind.Guest:
                    await inventory.FindGuestAsync(target.DatacenterId, target.VmId!.Value, ct);
                    return false;
                case FirewallTargetKind.Node:
                    var nodes = await inventory.GetNodesAsync(datacenter, ct);
                    return nodes.Count > 0 && nodes.All(n => n.Name != target.Node);
                default:
                    return false;
            }
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return true;
        }
    }

    /// <summary>The modified profile with each of the other profiles set on each target: same check as the "Apply" window (<see
    /// cref="FirewallProfileRules.Conflict" />).</summary>
    private async Task RefuseOtherProfileConflictsAsync(string key, FirewallProfileDto candidate, IReadOnlyList<FirewallProfileApplicationDto> applications,
        CancellationToken ct)
    {
        var lines = new List<string>();
        foreach (var application in applications)
        {
            var together = new List<FirewallProfileResolved>();
            if (FirewallProfileRules.Resolve(candidate, application.Values).Profile is { } mine)
                together.Add(mine);
            foreach (var other in await store.ApplicationsOfAsync([application.Target.Id], ct))
            {
                if (other.ProfileKey != key && await store.GetAsync(other.ProfileKey, ct) is { } profile
                    && FirewallProfileRules.Resolve(profile, other.Values).Profile is { } resolved)
                    together.Add(resolved);
            }

            if (FirewallProfileRules.Conflict(together) is { } conflict)
                lines.Add(string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_UpdateConflictLine, await TargetNameAsync(application.Target, ct), conflict));
        }

        if (lines.Count > 0)
            throw ApiException.Validation(string.Join('\n', lines));
    }

    public async Task<FirewallProfileDto> DuplicateAsync(string key, AppUser user, CancellationToken ct)
    {
        var source = await GetAsync(key, ct);
        var names = (await store.ListAsync(ct)).Select(p => p.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var name = FirewallProfileRules.CopyName(source.Name, 1);
        for (var n = 2; names.Contains(name); n++)
            name = FirewallProfileRules.CopyName(source.Name, n);
        var copy = await store.CreateAsync(new FirewallProfileRequest
        {
            Name = name, Description = source.Description, PolicyIn = source.PolicyIn, PolicyOut = source.PolicyOut, EnableFirewall = source.EnableFirewall,
            Rules = source.Rules, Variables = source.Variables
        }, null, user.Email, ct);
        await LogAsync(user, AuditActions.FirewallProfileCreate, copy, $"copie de {source.Name} : {Summary(copy)}");
        return copy;
    }

    public async Task DeleteAsync(string key, AppUser user, CancellationToken ct)
    {
        var deleted = await store.DeleteAsync(key, user, ct) ?? throw Unknown(key);
        await LogAsync(user, AuditActions.FirewallProfileDelete, deleted, "profil mis à la corbeille ; ses règles posées restent dans Proxmox");
    }

    public async Task<IReadOnlyList<FirewallProfileDto>> RestoreBuiltinsAsync(AppUser user, CancellationToken ct)
    {
        var added = await store.RestoreBuiltinsAsync(user.Email, ct);
        foreach (var profile in added)
            await LogAsync(user, AuditActions.FirewallProfileCreate, profile, $"modèle restauré : {Summary(profile)}");
        return added;
    }

    public async Task<FirewallProfilePreviewDto> PreviewAsync(FirewallProfileApplyRequest request, CancellationToken ct)
    {
        await EnsureMayApplyAsync(request.Profiles.Select(p => p.Key).ToList(), request.Targets, ct);
        var profiles = await ResolveAsync(request, ct);
        var previews = new List<FirewallProfileTargetPreviewDto>();
        foreach (var target in Targets(request))
            previews.Add(await PreviewTargetAsync(target, profiles, ct));
        return new FirewallProfilePreviewDto { Targets = previews };
    }

    public async Task<FirewallProfileJobsDto> ApplyAsync(FirewallProfileApplyRequest request, AppUser user, CancellationToken ct)
    {
        // Like the grouped actions: each targeted VM carries the name shown, otherwise refusal before anything (never a skipped identity check).
        GuestOperationsService.RequireShown(request.Targets.Where(t => t.Kind == FirewallTargetKind.Guest)
            .Select(t => new GuestTarget { DatacenterId = t.DatacenterId, VmId = t.VmId ?? 0, Name = t.GuestName }));
        await EnsureMayApplyAsync(request.Profiles.Select(p => p.Key).ToList(), request.Targets, ct);
        var resolved = await ResolveAsync(request, ct);
        var stored = new List<FirewallProfileDto>();
        foreach (var choice in request.Profiles)
            stored.Add(await ShownAsync(choice.Key, choice.Version, ct));
        var values = request.Profiles.ToDictionary(c => c.Key, c => c.Values, StringComparer.Ordinal);
        var targets = Targets(request);
        var title = resolved.Count == 1 ? resolved[0].Name : string.Join(" + ", resolved.Select(p => p.Name));
        var launched = await LaunchAsync(targets.Select(t => (t, (IReadOnlyDictionary<string, string>)new Dictionary<string, string>())).ToList(), stored,
            count => string.Format(CultureInfo.CurrentCulture, Words.Of(count, Messages.FwProfile_Job_Apply_One, Messages.FwProfile_Job_Apply_Many), count, title), user, ct, values,
            request.TickNicFirewall);
        return new FirewallProfileJobsDto { Jobs = launched };
    }

    public async Task<OperationResult?> RemoveFromGuestAsync(string key, string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        await EnsureMayApplyAsync([key], [new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = datacenterId, VmId = vmId }], ct);
        var profile = await GetAsync(key, ct);
        // "See the infrastructure" scope of the caller: never a VM outside their rights.
        var scope = access?.Scope(Capabilities.Infrastructure) ?? AccessScope.Everything;
        var target = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = datacenterId, VmId = vmId };
        if (!scope.IsEverything && !await CoversAsync(scope, target, ct))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, vmId, datacenterId));
        var result = await guests.RemoveFirewallProfileAsync(datacenterId, vmId, key, profile.Name, user, ct);
        await store.ForgetAsync(target.Id, key, ct);
        return result;
    }

    /// <summary>
    ///     Apply, preview or remove a profile: "Node maintenance" on all, as before; otherwise member profiles
    ///     of an object group on VMs one configures (<see cref="FirewallProfileMemberRules.MayApply" />). 403 refusal traced as before, under
    ///     the refused request ("POST /api/firewall-profiles/apply"), by <see cref="Middleware.SecurityAuditMiddleware" />.
    /// </summary>
    private async Task EnsureMayApplyAsync(IReadOnlyCollection<string> keys, IReadOnlyList<FirewallProfileTarget> targets, CancellationToken ct)
    {
        if (access is null || access.Scope(Capabilities.NodesMaintenance) is not { IsEverything: false } whole)
            return;
        var resolved = new List<FirewallMemberTarget>(targets.Count);
        foreach (var target in targets)
        {
            if (target.Kind != FirewallTargetKind.Guest || target.VmId is not > 0)
            {
                resolved.Add(new FirewallMemberTarget(target.DatacenterId, null, null));
                continue;
            }

            try
            {
                var guest = await inventory.FindGuestAsync(target.DatacenterId, target.VmId.Value, ct);
                resolved.Add(new FirewallMemberTarget(target.DatacenterId, target.VmId, guest.Guest.Pool));
            }
            catch (ApiException)
            {
                resolved.Add(new FirewallMemberTarget(target.DatacenterId, null, null));
            }
        }

        if (FirewallProfileMemberRules.MayApply(whole, access.Scope(Capabilities.VmConfig), keys, resolved))
            return;
        var label = FunctionCatalog.Find(Capabilities.NodesMaintenance)?.Label ?? Capabilities.NodesMaintenance;
        throw ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionDenied, label, Messages.Roles_Scope_Everything));
    }

    // ------------------------------------------------------------------ jobs

    /// <summary>
    ///     One job per datacenter, one step per target: the profiles resolved with the answers of the target (update) or of the request
    ///     (application), set, then the application recorded (version, answers); a failed step does not stop the others.
    /// </summary>
    private async Task<IReadOnlyList<JobDto>> LaunchAsync(IReadOnlyList<(FirewallProfileTarget Target, IReadOnlyDictionary<string, string> Values)> targets,
        IReadOnlyList<FirewallProfileDto> profiles, Func<int, string> title, AppUser user, CancellationToken ct,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? requestValues = null, bool tickNics = false)
    {
        var launched = new List<JobDto>();
        ApiException? failure = null;
        foreach (var group in targets.GroupBy(t => t.Target.DatacenterId, StringComparer.Ordinal))
        {
            try
            {
                launched.Add(await LaunchOneAsync(group));
            }
            catch (ApiException ex)
            {
                // The other datacenters still receive the profile; the first refusal is then given.
                failure ??= ex;
            }
        }

        return failure is null ? launched : throw failure;

        async Task<JobDto> LaunchOneAsync(IGrouping<string, (FirewallProfileTarget Target, IReadOnlyDictionary<string, string> Values)> group)
        {
            var datacenter = await inventory.GetDatacenterAsync(group.Key, ct);
            // VMs of the preview confirmed here (stable markers): each step rechecks them through the common identity gate.
            var gate = await guests.ConfirmShownAsync([.. group.Where(t => t.Target.Kind == FirewallTargetKind.Guest)
                .Select(t => new GuestTarget { DatacenterId = t.Target.DatacenterId, VmId = t.Target.VmId!.Value, Name = t.Target.GuestName })], ct);
            var steps = new List<JobStep>();
            foreach (var (target, targetValues) in group)
            {
                var name = await TargetNameAsync(target, ct);
                var answers = profiles.ToDictionary(p => p.Key, p => requestValues?.GetValueOrDefault(p.Key) ?? targetValues, StringComparer.Ordinal);
                steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_Step, name), async token =>
                {
                    var resolved = profiles.Select(p => FirewallProfileRules.Resolve(p, answers[p.Key]) is { Profile: { } r } ? r : throw ApiException.Validation(
                        FirewallProfileRules.Resolve(p, answers[p.Key]).Error ?? p.Name)).ToList();
                    // VM of the preview re-read just before (retry included): number taken over by another VM, nothing is applied.
                    if (target.Kind == FirewallTargetKind.Guest)
                        await gate.PassAsync(new GuestTarget { DatacenterId = target.DatacenterId, VmId = target.VmId!.Value, Name = target.GuestName }, token);
                    var number = await ApplyTargetAsync(target, resolved, user, tickNics, token);
                    foreach (var profile in profiles)
                        await store.RecordAsync(target, profile.Key, profile.Version, answers[profile.Key], user.Email, token);
                    return number;
                }) { Guest = target.Kind == FirewallTargetKind.Guest ? new GuestTarget { DatacenterId = target.DatacenterId, VmId = target.VmId!.Value } : null });
            }

            return await jobs.StartAsync(ToolIds.FirewallProfiles, title(steps.Count), datacenter, user, steps, 1, Origin);
        }
    }

    /// <summary>Sets on one target; returns null (step without a Proxmox task): the number of the operation is that of the job.</summary>
    private async Task<string?> ApplyTargetAsync(FirewallProfileTarget target, IReadOnlyList<FirewallProfileResolved> profiles, AppUser user, bool tickNics,
        CancellationToken ct)
    {
        switch (target.Kind)
        {
            case FirewallTargetKind.Guest:
                await guests.ApplyFirewallProfilesAsync(target.DatacenterId, target.VmId!.Value, profiles, user, ct, tickNics);
                break;
            case FirewallTargetKind.Node:
                await cluster.ApplyProfilesAsync(target.DatacenterId, target.Node, profiles, user, ct);
                break;
            default:
                await cluster.ApplyProfilesAsync(target.DatacenterId, null, profiles, user, ct);
                break;
        }

        return null;
    }

    // ------------------------------------------------------------------ preview

    private async Task<FirewallProfileTargetPreviewDto> PreviewTargetAsync(FirewallProfileTarget target, IReadOnlyList<FirewallProfileResolved> profiles,
        CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(target.DatacenterId, ct);
        var name = await TargetNameAsync(target, ct);
        var policyIn = FirewallProfileRules.PolicyIn(profiles);
        var policyOut = FirewallProfileRules.PolicyOut(profiles);
        var enable = profiles.Any(p => p.EnableFirewall);
        var preview = new FirewallProfileTargetPreviewDto
        {
            Target = target, Name = name, Datacenter = datacenter.ToRef(), PolicyIn = policyIn, PolicyOut = policyOut, EnableFirewall = enable
        };
        try
        {
            switch (target.Kind)
            {
                case FirewallTargetKind.Guest:
                {
                    var read = await guests.PreviewFirewallProfilesAsync(target.DatacenterId, target.VmId!.Value, profiles, ct);
                    return preview with
                    {
                        Lines = read.Plan.Lines, Unchanged = read.Plan.RulesUnchanged && read.Options.Count == 0, Warnings = FirewallProfileRules.Warnings(read.Plan),
                        NicsWithoutFirewall = [.. read.NicsWithoutFirewall.Select(n => n.Key)]
                    };
                }
                default:
                {
                    var node = target.Kind == FirewallTargetKind.Node ? target.Node : null;
                    var read = await cluster.PreviewProfilesAsync(target.DatacenterId, node, profiles, ct);
                    var warnings = FirewallProfileRules.Warnings(read.Plan).ToList();
                    if (node is not null && (policyIn is not null || policyOut is not null))
                        warnings.Add(Messages.FwProfile_NodePolicies);
                    var optionsSame = (!enable || read.Enabled) && (node is not null || ((policyIn ?? read.PolicyIn) == read.PolicyIn && (policyOut ?? read.PolicyOut) == read.PolicyOut));
                    return preview with { Lines = read.Plan.Lines, Unchanged = read.Plan.RulesUnchanged && optionsSame, Warnings = warnings, Error = read.Refusal };
                }
            }
        }
        catch (ApiException ex)
        {
            // Refusal of a rule (unknown alias): its reason as is, the VM can be read.
            return preview with { Error = ex.Code == ApiErrorCodes.ValidationError ? ex.Message : string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_TargetUnreadable, name, ex.Message) };
        }
    }

    // ------------------------------------------------------------------ outils

    /// <summary>Chosen profiles resolved with their answers; refused if one is missing, if an answer is missing or if two set a policy differently.</summary>
    private async Task<IReadOnlyList<FirewallProfileResolved>> ResolveAsync(FirewallProfileApplyRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Profiles.Count == 0)
            throw ApiException.Validation(Messages.FwProfile_NoProfile);
        if (request.Targets.Count == 0)
            throw ApiException.Validation(Messages.FwProfile_NoTarget);
        if (request.Profiles.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count() < request.Profiles.Count)
            throw ApiException.Validation(Messages.FwProfile_Twice);
        var resolved = new List<FirewallProfileResolved>();
        foreach (var choice in request.Profiles)
        {
            var profile = await ShownAsync(choice.Key, choice.Version, ct);
            foreach (var variable in profile.Variables)
            {
                if (FirewallProfileValidator.Answer(variable, choice.Values.GetValueOrDefault(variable.Name)) is { } bad)
                    throw ApiException.Validation(FirewallProfileRules.AnswerError(variable, bad));
            }

            var (result, error) = FirewallProfileRules.Resolve(profile, choice.Values);
            resolved.Add(result ?? throw ApiException.Validation(error!));
        }

        if (FirewallProfileRules.Conflict(resolved) is { } conflict)
            throw ApiException.Validation(conflict);
        return resolved;
    }

    /// <summary>Targets without duplicates; a VM without a number, a node without a name: refused.</summary>
    private static IReadOnlyList<FirewallProfileTarget> Targets(FirewallProfileApplyRequest request)
    {
        foreach (var target in request.Targets)
        {
            var bad = string.IsNullOrWhiteSpace(target.DatacenterId)
                      || target.Kind == FirewallTargetKind.Guest && target.VmId is not > 0
                      || target.Kind == FirewallTargetKind.Node && string.IsNullOrWhiteSpace(target.Node);
            if (bad)
                throw ApiException.Validation(Messages.FwProfile_NoTarget);
        }

        return request.Targets.DistinctBy(t => t.Id, StringComparer.Ordinal).ToList();
    }

    private async Task<bool> CoversAsync(AccessScope scope, FirewallProfileTarget target, CancellationToken ct)
    {
        if (target.Kind != FirewallTargetKind.Guest)
            return scope.CoversDatacenter(target.DatacenterId);
        try
        {
            var guest = await inventory.FindGuestAsync(target.DatacenterId, target.VmId!.Value, ct);
            return scope.CoversGuest(target.DatacenterId, target.VmId.Value, guest.Guest.Pool);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    private async Task<string> TargetNameAsync(FirewallProfileTarget target, CancellationToken ct)
    {
        try
        {
            return target.Kind switch
            {
                FirewallTargetKind.Guest => (await inventory.FindGuestAsync(target.DatacenterId, target.VmId!.Value, ct)).DisplayName,
                FirewallTargetKind.Node => target.Node!,
                _ => (await inventory.GetDatacenterAsync(target.DatacenterId, ct)).Name
            };
        }
        catch (ApiException)
        {
            return target.Kind == FirewallTargetKind.Guest ? target.VmId?.ToString(CultureInfo.InvariantCulture) ?? target.Id : target.Node ?? target.DatacenterId;
        }
    }

    private async Task<FirewallProfileDto> GetAsync(string key, CancellationToken ct) => await store.GetAsync(key, ct) ?? throw Unknown(key);

    /// <summary>The profile, refused (409) if it is no longer the version shown.</summary>
    private async Task<FirewallProfileDto> ShownAsync(string key, int? version, CancellationToken ct)
    {
        var profile = await GetAsync(key, ct);
        return version is null || version == profile.Version
            ? profile
            : throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_Changed, profile.Name));
    }

    private async Task NameFreeAsync(string name, string? key, CancellationToken ct)
    {
        if ((await store.ListAsync(ct)).Any(p => p.Key != key && string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_NameTaken, name.Trim()));
    }

    private static FirewallProfileDto FirewallProfileStoreView(FirewallProfileDto before, FirewallProfileRequest request) => before with
    {
        Name = request.Name.Trim(), PolicyIn = request.PolicyIn, PolicyOut = request.PolicyOut, EnableFirewall = request.EnableFirewall, Rules = request.Rules,
        Variables = request.Variables
    };

    private static void Valid(FirewallProfileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (FirewallProfileValidator.Profile(request) is { } error)
            throw ApiException.Validation(error);
    }

    private static ApiException Unknown(string key) => ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_Unknown, key));

    private static string Summary(FirewallProfileDto profile) =>
        $"{profile.Name} ({profile.Key}), {profile.Rules.Count} règle(s), entrée {profile.PolicyIn ?? "inchangée"}, sortie {profile.PolicyOut ?? "inchangée"}";

    private Task LogAsync(AppUser user, string action, FirewallProfileDto profile, string details) =>
        audit.LogAsync(user, action, AuditEntityTypes.Setting, profile.Key, new AuditContext { EntityName = profile.Name, Details = details });
}
