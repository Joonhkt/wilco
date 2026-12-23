using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using LaboCatalog = Entities.Settings.LaboSettings;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo, Lab space: settings, open templates and models at first startup; RDP in the browser to the fake Guacamole; then,
///     at each startup, a set of environments ready to show (<see cref="LaboDemoPlan" />). The fake Proxmox keeps its VMs in memory:
///     an environment whose VMs have disappeared is recreated, a line that no longer refers to anything is removed.
/// </summary>
internal sealed partial class DemoSeeder
{
    /// <summary>Settling before the clean state, in the demo: the fake Proxmox starts its VMs right away, no need to wait two minutes.</summary>
    private const int DemoStabilizationSeconds = 5;

    /// <summary>Wait for a demo lab operation (creation, deletion, snapshot) before considering it stuck.</summary>
    private static readonly TimeSpan _LaboDemoWait = TimeSpan.FromMinutes(10);

    /// <summary>Name of the connection group of the fake Guacamole that receives the lab connections.</summary>
    private const string DemoGuacamoleGroup = "Labo";

    /// <summary>Person of a demo environment: their identity and rights, as a request would have them.</summary>
    private sealed record LaboDemoOwner(AppUser User, EffectiveAccessDto Access);

    private bool DemoDatacentersConfigured =>
        options.Value.DemoDatacenters.Any(d => !string.IsNullOrWhiteSpace(d.Name) && !string.IsNullOrWhiteSpace(d.ApiUrl));

    /// <summary>
    ///     Demo: lab configured on the test datacenter (capacity guardrails, lifetime of one month and two extensions, per-environment
    ///     VLAN disabled), open templates (workstations to everyone, build and AD to the developer group, support workstation to
    ///     support, AD to Sophie) and models of the mockups.
    /// </summary>
    /// <returns>True if the demo lab is ready (or not applicable), false if it must be retried.</returns>
    private async Task<bool> SeedLaboAsync(CancellationToken ct)
    {
        if (!DemoDatacentersConfigured)
            return true;

        var all = await datacenters.GetAllAsync(ct);
        var target = all.FirstOrDefault(d => d.Protection == DatacenterProtection.Test) ?? (all.Count > 0 ? all[0] : null);
        if (target is null)
            return false;

        try
        {
            if ((await labo.GetSettingsAsync(ct)).DatacenterId is null)
            {
                await labo.SaveSettingsAsync(new LaboSettingsDto
                {
                    DatacenterId = target.Id, Pool = "labo", Bridge = "vmbr0", VlanTag = 30, ClusterRamMaxPercent = 85, NodeRamMaxPercent = 90, LaboRamMaxGb = 96,
                    LifetimeDays = 30, ExtensionDays = 30, MaxExtensions = 2, VlanPerEnvironment = false
                }, AppUser.System, ct);
            }

            // Access to the templates: workstations to everyone, build and Entra ID AD to developers, support workstation to support,
            // AD to Sophie (consultant, Entra ID combos).
            var groups = await rights.GetGroupsAsync(ct);
            var devs = groups.FirstOrDefault(g => g.Name == "Équipe dev")?.Id;
            var support = groups.FirstOrDefault(g => g.Name == "Support")?.Id;
            var sophie = (await rights.GetUsersAsync(ct)).FirstOrDefault(u => u.Login == LaboDemoPlan.Sophie) is { } person
                ? RightsService.UserPrincipalPrefix + person.Id
                : null;
            var existing = (await labo.GetTemplateAccessAsync(ct)).Lines;
            var lines = new (int VmId, LaboPrincipalType Type, string? Id)[]
            {
                (9002, LaboPrincipalType.Everyone, ""), (9003, LaboPrincipalType.Everyone, ""), (9001, LaboPrincipalType.Group, devs),
                (9004, LaboPrincipalType.Group, devs), (9005, LaboPrincipalType.Group, support), (9004, LaboPrincipalType.User, sophie),
                (LaboDemoPlan.DebianTemplate, LaboPrincipalType.Everyone, "")
            };
            foreach (var (vmId, type, id) in lines.Where(l => l.Id is not null))
            {
                if (!existing.Any(l => l.TemplateVmId == vmId && l.PrincipalType == type && l.PrincipalId == id))
                    await labo.AddTemplateAccessAsync(new LaboTemplateAccessRequest { TemplateVmId = vmId, PrincipalType = type, PrincipalId = id! }, AppUser.System, ct);
            }

            // Access lines completed at each startup (an already configured demo receives the new ones); models created only once.
            if ((await labo.GetModelsAsync(ct)).Count > 0)
                return true;

            async Task Model(string name, string description, string[] profiles, params (int Template, string Role)[] vms) =>
                await labo.SaveModelAsync(null, new LaboModelRequest
                {
                    Name = name, Description = description, Profiles = profiles,
                    Vms = vms.Select(v => new LaboModelVm { TemplateVmId = v.Template, Role = v.Role }).ToList()
                }, AppUser.System, ct);

            await Model(LaboDemoPlan.ModelBuild, "Windows Server, Build Tools, SDK et sources prêts à compiler.", [Profiles.Developpeur],
                (9001, "Compilation"));
            await Model(LaboDemoPlan.ModelCombo, "Serveur applicatif et poste client sur le même réseau.",
                [Profiles.Developpeur, Profiles.SupportClient], (9002, "Serveur applicatif"), (9003, "Poste client"));
            await Model(LaboDemoPlan.ModelComboEntra, "Serveur, poste client et contrôleur AD synchronisé Entra ID de test.",
                [Profiles.Developpeur], (9002, "Serveur applicatif"), (9003, "Poste client"), (9004, "Entra ID / AD"));
            await Model(LaboDemoPlan.ModelSupport, "Windows 11 avec l'outil de conception et les outils du support.", [Profiles.SupportClient],
                (9005, "Poste support"));
            logger.LogWarning("Labo de démonstration réglé sur {Datacenter} : {Lines} lignes d'accès aux templates, 4 modèles", target.Name, lines.Length);
            return true;
        }
        catch (Wilco.Api.Exceptions.ApiException ex)
        {
            logger.LogInformation("Labo de démonstration pas encore réglé (faux Proxmox en démarrage ?) : {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Demo: RDP in the browser enabled towards the fake Guacamole ("Labo" group), only if the Guacamole demo values are
    ///     set and once the lab is configured. Only once (group never chosen): a setting made in the application is never overwritten.
    /// </summary>
    /// <returns>True if done (or not applicable), false if it must be retried (lab, connector or fake Guacamole not ready yet).</returns>
    private async Task<bool> SeedLaboGuacamoleAsync(CancellationToken ct)
    {
        var demo = integrations.Value;
        if (string.IsNullOrWhiteSpace(demo.GuacamoleUrl) || string.IsNullOrWhiteSpace(demo.GuacamoleUser) || string.IsNullOrWhiteSpace(demo.GuacamolePassword))
            return true;
        try
        {
            var settings = await labo.GetSettingsAsync(ct);
            if (settings.GuacamoleGroup is not null)
                return true;
            if (settings.DatacenterId is null || !await guacamole.IsConfiguredAsync(ct))
                return false;
            var group = (await guacamole.GetConnectionGroupsAsync(ct))
                .FirstOrDefault(g => g.Name == DemoGuacamoleGroup && g.ParentIdentifier is null or "ROOT");
            if (group is null)
            {
                logger.LogWarning("RDP dans le navigateur de démonstration non activé : pas de groupe « {Group} » dans Guacamole", DemoGuacamoleGroup);
                return true;
            }

            await labo.SaveSettingsAsync(settings with { GuacamoleEnabled = true, GuacamoleGroup = group.Identifier }, AppUser.System, ct);
            logger.LogWarning("RDP dans le navigateur de démonstration activé : groupe Guacamole « {Group} » (n° {Id})", group.Name, group.Identifier);
            return true;
        }
        catch (Wilco.Api.Exceptions.ApiException ex)
        {
            logger.LogInformation("RDP dans le navigateur de démonstration pas encore activé (faux Guacamole en démarrage ?) : {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Demo, at each startup: removes the environments whose VMs have all disappeared from the fake Proxmox, then (re)creates those of the
    ///     demonstration set that are not ready to show, with their history (age, expiry, extensions, snapshots, requests).
    /// </summary>
    /// <returns>True if the set is ready (or not applicable), false if it must be retried.</returns>
    private async Task<bool> SeedLaboEnvironmentsAsync(CancellationToken ct)
    {
        if (!DemoDatacentersConfigured)
            return true;
        try
        {
            var settings = await labo.GetSettingsAsync(ct);
            // Readable inventory (templates found): otherwise all VMs would seem absent, and everything would be wrongly recreated.
            if (settings.DatacenterId is null || !(await labo.GetTemplatesAsync(ct)).Any(t => t.Present))
                return false;
            await UseDemoStabilizationAsync(ct);

            var models = (await labo.GetModelsAsync(ct)).ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
            var owners = await LaboDemoOwnersAsync(ct);
            var current = (await labo.GetAllEnvironmentsAsync(ct)).ToList();
            await RemoveVanishedAsync(current, ct);
            await SeedLaboHistoryAsync(ct);

            var ready = true;
            foreach (var spec in LaboDemoPlan.Environments)
            {
                // A single VM from a template, or a model.
                LaboModelDto? model = null;
                if (!owners.TryGetValue(spec.Owner ?? "", out var owner) || (spec.Template is null && !models.TryGetValue(spec.Model, out model)))
                    continue;
                var existing = current.FirstOrDefault(e => e.OwnerId == owner.User.Id && e.Name == spec.Name);
                if (existing is not null && LaboDemoPlan.Healthy(existing, model?.Vms.Count ?? 1))
                    continue;
                ready &= await BuildLaboEnvironmentAsync(spec, model, owner, existing, settings, ct);
            }

            return ready;
        }
        catch (ObjectDisposedException)
        {
            // Application stopped during preparation (end of a test): nothing to retry.
            return true;
        }
        catch (Exception ex) when (ex is Wilco.Api.Exceptions.ApiException or DbUpdateException)
        {
            logger.LogInformation("Environnements du labo de démonstration pas encore prêts : {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Demo: settling of a few seconds ("Settling before the clean state" setting), if it is longer.</summary>
    private async Task UseDemoStabilizationAsync(CancellationToken ct)
    {
        if (settings.GetInteger(LaboCatalog.StabilizationSeconds) > DemoStabilizationSeconds)
            await settings.SetAsync(LaboCatalog.StabilizationSeconds.Key, DemoStabilizationSeconds.ToString(CultureInfo.InvariantCulture), AppUser.Demo, ct);
    }

    /// <summary>Owners of the set: the fictitious people of the lab, and the person presenting (Dev mode user, empty key).</summary>
    private async Task<Dictionary<string, LaboDemoOwner>> LaboDemoOwnersAsync(CancellationToken ct)
    {
        var owners = new Dictionary<string, LaboDemoOwner>(StringComparer.Ordinal);
        foreach (var person in (await rights.GetUsersAsync(ct)).Where(u => u.Enabled && u.Login is LaboDemoPlan.Julie or LaboDemoPlan.Karim or LaboDemoPlan.Sophie))
        {
            var subject = RightsService.UserPrincipalPrefix + person.Id;
            owners[person.Login] = new LaboDemoOwner(new AppUser(subject, person.Login, [], null, null), await access.ResolveAsync(subject, person.Login, [], [], ct));
        }

        var auth = authentication.Value;
        if (auth.IsDev && !string.IsNullOrWhiteSpace(auth.DevUser))
        {
            var id = DevAuthenticationHandler.PrincipalId(auth.DevUser);
            var roles = auth.DevRoles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            var presenter = new AppUser(id, auth.DevUser, roles, null, null) { MailAddress = IntegrationValidator.Email(auth.DevUser) is null ? auth.DevUser : null };
            owners[""] = new LaboDemoOwner(presenter, await access.ResolveAsync(id, auth.DevUser, roles, [], ct));
        }

        return owners;
    }

    /// <summary>Environments of which no VM exists any more (fake Proxmox restarted): their lines are removed, nothing else to delete.</summary>
    private async Task RemoveVanishedAsync(List<LaboEnvironmentDto> current, CancellationToken ct)
    {
        var vanished = current.Where(LaboDemoPlan.Vanished).ToList();
        if (vanished.Count == 0)
            return;
        var ids = vanished.Select(e => e.Id).ToList();
        await using (var db = await contexts.CreateDbContextAsync(ct))
            await db.LaboEnvironments.Where(e => ids.Contains(e.Id)).ExecuteDeleteAsync(ct);
        current.RemoveAll(e => ids.Contains(e.Id));
        foreach (var env in vanished)
            logger.LogWarning("Labo de démonstration : {Environment} de {Owner} retiré, ses VM ont disparu du faux Proxmox", env.Name, env.OwnerName);
    }

    /// <summary>
    ///     (Re)creates an environment of the set as from the interface, then gives it its history. The old one (VMs partly present, in
    ///     failure) is first deleted by the lab, and its extension requests removed (they are recreated with it).
    /// </summary>
    /// <returns>True if done or impossible (refused by the lab, recorded); false if it must be retried.</returns>
    private async Task<bool> BuildLaboEnvironmentAsync(LaboDemoEnvironment spec, LaboModelDto? model, LaboDemoOwner owner, LaboEnvironmentDto? existing,
        LaboSettingsDto settings, CancellationToken ct)
    {
        try
        {
            if (existing is not null)
            {
                if (existing.JobId is not null)
                    return false;
                await labo.DeleteAsync(existing.Id, owner.User, owner.Access, ct);
                if (!await WaitForEnvironmentAsync(existing.Id, row => row is null, ct))
                    return false;
            }

            await using (var db = await contexts.CreateDbContextAsync(ct))
                await db.LaboExtensionRequests.Where(r => r.OwnerId == owner.User.Id && r.EnvironmentName == spec.Name).ExecuteDeleteAsync(ct);

            var env = await labo.CreateAsync(new LaboCreateRequest
            {
                ModelId = model?.Id ?? 0, TemplateVmId = spec.Template, Size = spec.Size, Name = spec.Name, Days = LaboDemoPlan.CreationDays,
                AppVersion = spec.Version
            }, owner.User, owner.Access, ct);
            if (!await WaitForEnvironmentAsync(env.Id, row => row is null || row.State != LaboState.Creating, ct))
                return false;
            if (await LaboStateAsync(env.Id, ct) != LaboState.Ready)
            {
                logger.LogWarning("Labo de démonstration : création de {Environment} en échec, nouvel essai au prochain passage", spec.Name);
                return false;
            }

            // The inventory cache may still see the clones powered off: see them started first, otherwise the stop would skip them. The creation
            // job finished too: the environment is already ready during its last steps, and the lab refuses any other action while it
            // runs ("An operation is already in progress"), which left the environment without its history on a loaded machine.
            if (!await WaitEnvironmentAsync(env.Id, owner, e => e.JobId is null && e.Vms.All(v => v.Status == "running"), ct))
                return false;

            foreach (var snapshot in spec.Snapshots)
            {
                await labo.CreateSnapshotAsync(env.Id, snapshot, owner.User, owner.Access, ct);
                if (!await WaitEnvironmentAsync(env.Id, owner, e => e.JobId is null, ct))
                    return false;
            }

            if (!spec.Running)
            {
                await labo.PowerAsync(env.Id, LaboPowerAction.Shutdown, owner.User, owner.Access, ct);
                if (!await WaitEnvironmentAsync(env.Id, owner, e => e.Vms.All(v => v.Status != "running"), ct))
                    return false;
            }

            var dates = await ApplyLaboStoryAsync(env.Id, spec, settings, ct);
            if (spec.Pending is { } pending)
            {
                var request = await labo.RequestExtensionAsync(env.Id, new LaboExtensionRequestCreate { Reason = LaboDemoPlan.Reason(pending, dates.ExpiresAt, time.LocalTimeZone) },
                    owner.User, owner.Access, ct);
                var asked = time.GetUtcNow().AddHours(-pending.AgeHours);
                await using var db = await contexts.CreateDbContextAsync(ct);
                await db.LaboExtensionRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.CreatedAt, asked), ct);
            }

            if (spec.Decision is { } decision)
                await AddLaboDecisionAsync(env.Id, decision, ct);
            await RemoveEarlierLaboJobsAsync(env.Id, spec.Name, ct);
            if (spec.Owner is null)
                await HandLaboJobsToDemoAsync(env.Id, ct);
            logger.LogWarning("Labo de démonstration : {Environment} de {Owner} prêt ({Model})", spec.Name, owner.Access.DisplayName, spec.Model);
            return true;
        }
        catch (Wilco.Api.Exceptions.ApiException ex)
        {
            // Refused by the lab (quota, capacity, datacenter locked): recorded, without looping on it.
            logger.LogWarning("Labo de démonstration : {Environment} non créé : {Message}", spec.Name, ex.Message);
            return true;
        }
    }

    /// <summary>
    ///     Lab jobs of a recreated demonstration environment (fake Proxmox restarted, previous attempt failed): those of the previous
    ///     versions are removed from the history, the lab jobs appear only once in it (otherwise seeded three times).
    /// </summary>
    private async Task RemoveEarlierLaboJobsAsync(string environmentId, string name, CancellationToken ct)
    {
        var current = $"/lab/environments/{Uri.EscapeDataString(environmentId)}";
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Only the jobs of environments that no longer exist: the same name under another owner is left intact.
        var live = (await db.LaboEnvironments.Select(e => e.Id).ToListAsync(ct)).Select(id => $"/lab/environments/{Uri.EscapeDataString(id)}").ToList();
        var removed = await db.Jobs.Where(j => j.Tool == LaboService.ToolId && j.Origin != null && j.Origin.StartsWith("/lab/environments/")
                                                && j.Origin != current && !live.Contains(j.Origin) && j.Title.EndsWith(" " + name))
            .ExecuteDeleteAsync(ct);
        if (removed > 0)
            logger.LogInformation("Labo de démonstration : {Count} job(s) des versions précédentes de {Environment} retiré(s)", removed, name);
    }

    /// <summary>
    ///     Environment of the person presenting: the jobs that seeded it (creation, snapshots, power-off) are moved to the demo's name, that
    ///     person did not launch them (neither in "My actions", nor in their task counter).
    /// </summary>
    private Task HandLaboJobsToDemoAsync(string environmentId, CancellationToken ct) =>
        jobs.HandOverFinishedAsync($"/lab/environments/{Uri.EscapeDataString(environmentId)}", AppUser.Demo.Email, ct);

    /// <summary>Age, expiry, extensions, state (expired), reminders already sent and last evening power-off, written on the environment.</summary>
    private async Task<LaboDemoDates> ApplyLaboStoryAsync(string id, LaboDemoEnvironment spec, LaboSettingsDto settings, CancellationToken ct)
    {
        var dates = LaboDemoPlan.Dates(time.GetLocalNow(), spec, settings.ReminderDays, settings.ShutdownHour);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboEnvironments.FirstAsync(e => e.Id == id, ct);
        row.CreatedAt = dates.CreatedAt;
        row.ExpiresAt = dates.ExpiresAt;
        row.CleanAt = dates.CleanAt;
        row.Extensions = spec.Extensions;
        row.State = spec.DaysLeft < 0 ? LaboState.Expired : LaboState.Ready;
        row.ReminderSentAt = dates.ReminderSentAt;
        row.ExpiredNoticeAt = dates.ExpiredNoticeAt;
        row.LastAutoShutdownAt = dates.LastAutoShutdownAt;
        row.LastNightlyResetAt = dates.CreatedAt;
        row.Notice = null;
        await db.SaveChangesAsync(ct);
        return dates;
    }

    /// <summary>Request already handled by the person presenting, on an environment of the set.</summary>
    private async Task AddLaboDecisionAsync(string id, LaboDemoDecision decision, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var env = await db.LaboEnvironments.AsNoTracking().FirstAsync(e => e.Id == id, ct);
        db.LaboExtensionRequests.Add(Decided(env.Id, env.Name, env.OwnerId, env.OwnerName, env.OwnerEmail, decision));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>History of the requests on environments deleted since: added once.</summary>
    private async Task SeedLaboHistoryAsync(CancellationToken ct)
    {
        var people = await rights.GetUsersAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        foreach (var history in LaboDemoPlan.History)
        {
            if (people.FirstOrDefault(u => u.Login == history.Owner) is not { } person)
                continue;
            var ownerId = RightsService.UserPrincipalPrefix + person.Id;
            if (await db.LaboExtensionRequests.AnyAsync(r => r.OwnerId == ownerId && r.EnvironmentName == history.Environment, ct))
                continue;
            db.LaboExtensionRequests.Add(Decided(Guid.NewGuid().ToString("N"), history.Environment, ownerId, person.DisplayName, person.Email, history.Decision));
        }

        await db.SaveChangesAsync(ct);
    }

    private LaboExtensionRequestRow Decided(string environmentId, string environmentName, string ownerId, string ownerName, string? email, LaboDemoDecision decision)
    {
        var now = time.GetUtcNow();
        return new LaboExtensionRequestRow
        {
            EnvironmentId = environmentId, EnvironmentName = environmentName, OwnerId = ownerId, OwnerName = ownerName, RequesterId = ownerId,
            RequesterName = ownerName, RequesterEmail = email, Reason = decision.Reason, Response = decision.Response,
            State = decision.Granted ? LaboExtensionState.Granted : LaboExtensionState.Refused, CreatedAt = now.AddDays(-decision.AskedDaysAgo).AddHours(-2),
            DecidedAt = now.AddDays(-decision.DecidedDaysAgo), DecidedBy = authentication.Value.DevUser
        };
    }

    private async Task<LaboState?> LaboStateAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.LaboEnvironments.AsNoTracking().Where(e => e.Id == id).Select(e => (LaboState?)e.State).FirstOrDefaultAsync(ct);
    }

    /// <summary>Waits until the line of the environment satisfies <paramref name="done" /> (at most <see cref="_LaboDemoWait" />).</summary>
    private async Task<bool> WaitForEnvironmentAsync(string id, Func<LaboEnvironmentRow?, bool> done, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + _LaboDemoWait;
        while (true)
        {
            await using (var db = await contexts.CreateDbContextAsync(ct))
            {
                if (done(await db.LaboEnvironments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct)))
                    return true;
            }

            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(TimeSpan.FromSeconds(1), time, ct);
        }
    }

    /// <summary>Waits until the environment, as the lab shows it, satisfies <paramref name="done" /> (end of a snapshot, VMs powered off).</summary>
    private async Task<bool> WaitEnvironmentAsync(string id, LaboDemoOwner owner, Func<LaboEnvironmentDto, bool> done, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + _LaboDemoWait;
        while (!done(await labo.GetEnvironmentAsync(id, owner.User, owner.Access, ct)))
        {
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(TimeSpan.FromSeconds(1), time, ct);
        }

        return true;
    }
}
