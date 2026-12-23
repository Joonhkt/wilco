using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo, Clients space: registry (import of the pools of the fake Metz cluster, pages in every state), operation catalog, rights
///     per client, then at each startup the reconciliation with the fake services that start again from zero (tasks launched from
///     the application, contacts, availability of the last 30 days).
/// </summary>
internal sealed partial class DemoSeeder
{
    /// <summary>Index of the clients' datacenter in Wilco:DemoDatacenters ("Metz", 3rd fake cluster).</summary>
    private const int MetzIndex = 2;

    /// <summary>Pools of the fake Metz cluster left out of the registry: the "Import" panel has something to show.</summary>
    private static readonly string[] _NotImported = ["opale", "pleiade"];

    /// <summary>Half-done deployments (failed, in progress): inactive pages created by the wizard, not imported.</summary>
    private static readonly string[] _Deploying = ["kappa", "lumiere"];

    /// <summary>Disabled client of the demo.</summary>
    private const string DisabledClient = "mistral";

    /// <summary>Destroyed client of the demo (neither pool nor environment: its page and its destruction task).</summary>
    private const string DestroyedClient = "nova";

    /// <summary>
    ///     Demo: at first startup (empty registry), imports the pools of the Metz datacenter into the client registry (matched with the
    ///     environments of the fake Semaphore), except those left for the import and the unfinished deployments; adds the pages of a
    ///     disabled client, of two deployments (failed, in progress) and of a destroyed client; then grants the demo rights per client: Sophie
    ///     (consultant) on ACME and Boréal, the Support group (Karim) on Citadelle and Delta; Marc (Client operator) has them all, Julie
    ///     (lab) none.
    /// </summary>
    /// <param name="last">Last attempt: the import is done even if Semaphore does not answer yet (pages without environment).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True if done (or not applicable), false if it must be retried.</returns>
    private async Task<bool> SeedClientsAsync(bool last, CancellationToken ct)
    {
        var demo = options.Value.DemoDatacenters;
        if (demo.Count <= MetzIndex || string.IsNullOrWhiteSpace(demo[MetzIndex].Name) || string.IsNullOrWhiteSpace(demo[MetzIndex].ApiUrl)
            || (await clients.GetAllAsync(ct)).Count > 0)
            return true;
        var metz = (await datacenters.GetAllAsync(ct)).FirstOrDefault(d => string.Equals(d.Name, demo[MetzIndex].Name, StringComparison.Ordinal));
        if (metz is null)
            return false;
        foreach (var (key, value) in ClientDemoSettings.Values)
            await settings.SetAsync(key, value, AppUser.System, ct);

        try
        {
            var preview = await clients.PreviewImportAsync(metz.Id, ct);
            // Demo Semaphore not registered yet (IntegrationsDemoSeeder runs in parallel) or silent: new attempt, otherwise the pages
            // would stay without environment, hence without contact or tasks.
            var semaphoreExpected = !string.IsNullOrWhiteSpace(integrations.Value.SemaphoreUrl);
            if ((preview.SemaphoreError is not null || (semaphoreExpected && !preview.SemaphoreConfigured)) && !last)
                return false;
            var pools = preview.Items.Where(i => i.Importable && !_NotImported.Contains(i.Pool) && !_Deploying.Contains(i.Pool)).Select(i => i.Pool).ToList();
            if (pools.Count == 0)
                return last;
            var imported = await clients.ImportAsync(new ClientImportRequest { DatacenterId = metz.Id, Pools = pools }, AppUser.System, ct);
            logger.LogWarning("Clients de démonstration importés depuis {Datacenter} : {Clients}", metz.Name, string.Join(", ", imported.Created.Select(c => c.Code)));
            await SeedRegistryStatesAsync(metz, preview, ct);
            await GrantClientsAsync(imported.Created, ct);
            return true;
        }
        catch (Wilco.Api.Exceptions.ApiException ex)
        {
            logger.LogInformation("Clients de démonstration pas encore importés (faux Proxmox en démarrage ?) : {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Registry pages in the other states: disabled client (contract suspended), deployments created by the wizard (inactive, with
    ///     their Semaphore environment; their state comes from their task, set at reconciliation), client destroyed a few weeks ago.
    /// </summary>
    private async Task SeedRegistryStatesAsync(DatacenterRecord metz, ClientImportPreviewDto preview, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.Clients.FirstOrDefaultAsync(c => c.Code == DisabledClient, ct) is { } disabled)
        {
            disabled.Active = false;
            disabled.Notes = "Contrat suspendu.";
            disabled.UpdatedAt = now;
            disabled.UpdatedBy = AppUser.System.Email;
        }

        foreach (var item in preview.Items.Where(i => _Deploying.Contains(i.Pool)))
        {
            db.Clients.Add(new ClientRow
            {
                Code = item.Code, Name = item.Name, DatacenterId = metz.Id, Pool = item.Pool, SemaphoreProjectId = preview.SemaphoreProjectId,
                SemaphoreEnvironmentId = item.SemaphoreEnvironmentId, SemaphoreEnvironmentName = item.SemaphoreEnvironmentName,
                AppVersion = item.AppVersion, Active = false, CreatedAt = now, CreatedBy = AppUser.System.Email
            });
        }

        db.Clients.Add(new ClientRow
        {
            Code = DestroyedClient, Name = "Nova Pharma", DatacenterId = metz.Id, Pool = DestroyedClient, AppVersion = "1.1.4", Active = false,
            Notes = "Fin de contrat.", CreatedAt = now.AddYears(-2), CreatedBy = AppUser.System.Email, DestroyedAt = now.AddDays(-27),
            DestroyedBy = AppUser.System.Email
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     Demo: the client operation catalog, as long as it is empty, receives the operations proposed from the templates of the fake
    ///     Semaphore (restarts, checks, updates, deployment, destruction), as the
    ///     bulk addition of the proposals would do. Semaphore not configured at the last attempt: nothing.
    /// </summary>
    /// <param name="last">Last attempt.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True if done (or not applicable), false if it must be retried.</returns>
    private async Task<bool> SeedCatalogAsync(bool last, CancellationToken ct)
    {
        var demo = options.Value.DemoDatacenters;
        if (demo.Count <= MetzIndex || string.IsNullOrWhiteSpace(demo[MetzIndex].Name) || (await catalog.GetAllAsync(ct)).Count > 0)
            return true;
        try
        {
            var proposals = await catalog.ProposeAsync(ct);
            // Demo integrations not registered yet, or fake Semaphore still starting: new attempt.
            if (!proposals.Configured || proposals.Error is not null || proposals.Proposals.Count == 0)
                return last;
            var added = await catalog.ImportAsync(new ClientCatalogImportRequest { Operations = [.. proposals.Proposals.Select(p => p.Operation)] },
                AppUser.System, ct);
            logger.LogWarning("Catalogue des opérations de démonstration : {Operations}", string.Join(", ", added.Select(o => o.Label)));
            return true;
        }
        catch (Wilco.Api.Exceptions.ApiException ex)
        {
            logger.LogInformation("Catalogue des opérations de démonstration pas encore proposé : {Message}", ex.Message);
            return last;
        }
    }

    /// <summary>
    ///     At each demo startup: the fake services (Semaphore, Uptime Kuma) start again from zero, the database does not. Deployment rules
    ///     validated, page contacts taken from Semaphore, tasks launched from the application matched with the tasks of the fake Semaphore,
    ///     availability of the last 30 days of each probe.
    /// </summary>
    /// <returns>True if done (or not applicable), false if it must be retried.</returns>
    private async Task<bool> SeedClientDemoAsync(bool last, CancellationToken ct)
    {
        var demo = options.Value.DemoDatacenters;
        if (demo.Count <= MetzIndex || string.IsNullOrWhiteSpace(demo[MetzIndex].Name))
            return true;
        var registry = await clients.GetAllAsync(ct);
        if (registry.Count == 0)
            return last;
        try
        {
            if (!settings.GetBoolean(ClientsSettings.DeployRulesValidated))
                await settings.SetAsync(ClientsSettings.DeployRulesValidated.Key, "true", AppUser.Demo, ct);
            if (!await semaphore.IsConfiguredAsync(ct))
                return last;
            var project = registry.Select(c => c.SemaphoreProjectId).FirstOrDefault(p => p is not null) ?? await semaphore.GetDefaultProjectIdAsync(ct);
            if (project is not { } projectId)
                return last;
            if (await AttachEnvironmentsAsync(registry, ct))
                registry = await clients.GetAllAsync(ct);
            var contactsDone = await SeedContactsAsync(registry, projectId, ct);
            await ReconcileRunsAsync(registry, projectId, ct);
            // Uptime Kuma configured after Semaphore, environments not all listed yet: new attempt (what is matched no longer moves).
            var daysDone = await SeedServiceDaysAsync(registry, ct);
            return (daysDone && contactsDone) || last;
        }
        catch (Wilco.Api.Exceptions.ApiException ex)
        {
            logger.LogInformation("Démonstration des clients pas encore rapprochée des faux services : {Message}", ex.Message);
            return last;
        }
    }

    /// <summary>
    ///     Active pages without a Semaphore environment (import done before the fake Semaphore answered): attached to
    ///     the environment of their name, otherwise created, at each startup, like the button of the page.
    /// </summary>
    private async Task<bool> AttachEnvironmentsAsync(IReadOnlyList<ClientDto> registry, CancellationToken ct)
    {
        var attached = false;
        // Demo deployments (in progress, failed): their environment comes from their deployment, they stay as they are.
        foreach (var orphan in registry.Where(c => c is { Active: true, DestroyedAt: null, SemaphoreEnvironmentId: null } && !_Deploying.Contains(c.Pool)))
        {
            try
            {
                await clients.CreateSemaphoreEnvironmentAsync(orphan.Code, AppUser.System, ct);
                attached = true;
            }
            catch (Wilco.Api.Exceptions.ApiException ex)
            {
                logger.LogInformation("Environnement Semaphore de la fiche de démonstration {Code} pas encore rattaché : {Message}", orphan.Code, ex.Message);
            }
        }

        return attached;
    }

    /// <summary>Contact of the active pages that have none: that of their Semaphore environment (contacts variable, Settings).</summary>
    /// <returns>False if the environment of one of these pages is not listed by Semaphore yet (new attempt).</returns>
    private async Task<bool> SeedContactsAsync(IReadOnlyList<ClientDto> registry, int project, CancellationToken ct)
    {
        var variable = settings.GetText(ClientChecksSettings.ContactsVariable);
        var environments = (await semaphore.GetEnvironmentsAsync(project, ct)).ToDictionary(e => e.Id);
        var contacts = registry.Where(c => c.Active && string.IsNullOrWhiteSpace(c.Contact) && c.SemaphoreEnvironmentId is { } id && environments.ContainsKey(id))
            .Select(c => (c.Code, Contact: ClientNetworkRules.Text(environments[c.SemaphoreEnvironmentId!.Value].ExtraVarsJson, variable)))
            .Where(c => !string.IsNullOrWhiteSpace(c.Contact))
            .ToDictionary(c => c.Code, c => c.Contact!, StringComparer.Ordinal);
        var allListed = registry.Where(c => c.Active && string.IsNullOrWhiteSpace(c.Contact) && c.SemaphoreEnvironmentId is not null)
            .All(c => environments.ContainsKey(c.SemaphoreEnvironmentId!.Value));
        if (contacts.Count == 0)
            return allListed;
        await using var db = await contexts.CreateDbContextAsync(ct);
        foreach (var row in await db.Clients.Where(c => contacts.Keys.Contains(c.Code)).ToListAsync(ct))
            row.Contact = contacts[row.Code];
        await db.SaveChangesAsync(ct);
        return allListed;
    }

    /// <summary>
    ///     Tasks launched from the application: the fake Semaphore starts again from zero at each startup (same numbers, other times). The lines
    ///     whose task has disappeared or changed are removed, then each task of the service account (neither a person nor a schedule) of a
    ///     client in the registry gets its line, in the name of a fictitious person; the page of the destroyed client takes its destruction date.
    /// </summary>
    private async Task ReconcileRunsAsync(IReadOnlyList<ClientDto> registry, int project, CancellationToken ct)
    {
        var tasks = await semaphore.GetTasksAsync(project, null, 200, ct);
        var byId = tasks.ToDictionary(t => t.Id);
        var people = (await rights.GetUsersAsync(ct)).ToDictionary(u => u.Login, StringComparer.OrdinalIgnoreCase);
        var operations = (await catalog.GetAllAsync(ct)).Where(o => o.ProjectId == project).ToList();
        var relaunch = settings.GetText(ClientsOperatorSettings.RelaunchTemplate);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var runs = await db.ClientRuns.Where(r => r.ProjectId == project).ToListAsync(ct);
        var stale = runs.Where(r => !byId.TryGetValue(r.TaskId, out var task) || !SameTask(r, task)).ToList();
        db.ClientRuns.RemoveRange(stale);
        var known = runs.Except(stale).Select(r => r.TaskId).ToHashSet();

        var added = 0;
        foreach (var task in tasks.Where(t => !known.Contains(t.Id) && !string.IsNullOrWhiteSpace(t.User) && !people.ContainsKey(t.User!)))
        {
            if (registry.FirstOrDefault(c => ClientRules.BelongsTo(task, c)) is not { } client)
                continue;
            var operation = operations.FirstOrDefault(o => o.TemplateId == task.TemplateId);
            var action = operation is null && string.Equals(task.TemplateName, relaunch, StringComparison.OrdinalIgnoreCase);
            if (operation is null && !action)
                continue;
            var kind = action ? ClientRunKind.Action
                : operation!.Category switch
                {
                    ClientOperationCategory.Deploy => ClientRunKind.Deploy,
                    ClientOperationCategory.Destroy => ClientRunKind.Destroy,
                    _ => ClientRunKind.Operation
                };
            var category = operation?.Category ?? ClientOperationCategory.Maintenance;
            if (!people.TryGetValue(DemoLauncher(category), out var person))
                continue;
            db.ClientRuns.Add(new ClientRunRow
            {
                ClientCode = client.Code, ClientName = client.Name, DatacenterId = client.DatacenterId, Kind = kind, OperationId = operation?.Id,
                Label = operation?.Label ?? Messages.ClientActions_RelaunchApp, Category = category,
                Capability = operation?.Capability ?? Capabilities.ClientsOperate, ProjectId = project, TemplateId = task.TemplateId, TaskId = task.Id,
                EnvironmentId = client.SemaphoreEnvironmentId, Status = task.Status, StartedAt = task.Created ?? time.GetUtcNow(),
                EndedAt = task.IsFinished ? task.End ?? task.Created : null, UserId = RightsService.UserPrincipalPrefix + person.Id, UserEmail = person.Email ?? person.Login,
                Values = operation is null
                    ? []
                    : ClientOperationRules.Display(operation.Parameters,
                        operation.Parameters.ToDictionary(p => p.Name, p => ClientNetworkRules.Text(task.ExtraVarsJson, p.Name), StringComparer.OrdinalIgnoreCase)),
                Reason = kind == ClientRunKind.Destroy ? "Fin de contrat." : null
            });
            added++;
        }

        // Destroyed page: the date and author of its destruction follow the task (the fake Semaphore recreates it at each startup).
        var destroyed = db.ClientRuns.Local.FirstOrDefault(r => r is { ClientCode: DestroyedClient, Kind: ClientRunKind.Destroy, EndedAt: not null });
        if (destroyed is not null && await db.Clients.FirstOrDefaultAsync(c => c.Code == DestroyedClient, ct) is { DestroyedAt: not null } row)
        {
            row.DestroyedAt = destroyed.EndedAt;
            row.DestroyedBy = destroyed.UserEmail;
            row.UpdatedAt = destroyed.EndedAt;
            row.UpdatedBy = destroyed.UserEmail;
        }

        await db.SaveChangesAsync(ct);
        if (stale.Count > 0 || added > 0)
            logger.LogWarning("Tâches des clients de démonstration rapprochées du faux Semaphore : {Stale} retirée(s), {Added} ajoutée(s)", stale.Count, added);
    }

    // Same task: same template, created at the same minute (the restarted fake Semaphore reuses the same numbers at other times).
    private static bool SameTask(ClientRunRow run, SemaphoreTaskDto task) =>
        task.TemplateId == run.TemplateId && task.Created is { } created && (created - run.StartedAt).Duration() < TimeSpan.FromMinutes(1);

    /// <summary>
    ///     Fictitious person who launched a demo task: Marc (client operator) the updates, deployments and destructions; Karim
    ///     (support) the rest.
    /// </summary>
    internal static string DemoLauncher(ClientOperationCategory category) => category switch
    {
        ClientOperationCategory.Update or ClientOperationCategory.Deploy or ClientOperationCategory.Destroy => "marc.dupuis",
        _ => "karim.benali"
    };

    /// <summary>
    ///     Availability of the last 30 days (today excluded: the checks reading keeps it) of each probe of the active clients, for
    ///     the days that have none; false as long as Uptime Kuma is not configured.
    /// </summary>
    private async Task<bool> SeedServiceDaysAsync(IReadOnlyList<ClientDto> registry, CancellationToken ct)
    {
        if (!await uptime.IsConfiguredAsync(ct))
            return false;
        var monitors = await uptime.GetMonitorsAsync(ct);
        var tag = settings.GetText(ClientChecksSettings.MonitorTag);
        var codes = registry.Select(c => c.Code).ToList();
        var days = (int)settings.GetInteger(ClientsOperatorSettings.AvailabilityDays);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var first = today.AddDays(1 - days);
        var existing = (await db.ClientServiceDays.Where(r => r.Day >= first).Select(r => new { r.ClientCode, r.MonitorId, r.Day }).ToListAsync(ct))
            .Select(r => (r.ClientCode, r.MonitorId, r.Day)).ToHashSet();
        foreach (var client in registry.Where(c => c.Active))
        {
            foreach (var monitor in ClientRules.Monitors(monitors, client, tag, codes))
            {
                for (var ago = 1; ago < days; ago++)
                {
                    var day = today.AddDays(-ago);
                    if (!existing.Contains((client.Code, monitor.Id, day)))
                        db.ClientServiceDays.Add(new ClientServiceDayRow { ClientCode = client.Code, MonitorId = monitor.Id, Day = day, Uptime = DemoUptime(client.Code, monitor.Name, ago), ReadAt = now });
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    ///     Demo availability of a probe on a past day: full, with a few realistic dips (Citadelle: application outage 11 days ago,
    ///     degraded since yesterday; Delta: database at 99.2% 8 days ago; Éole: database maintenance 3 days ago; ACME: short outage
    ///     18 days ago) and rare lost minutes elsewhere.
    /// </summary>
    internal static double DemoUptime(string code, string monitor, int daysAgo)
    {
        var web = monitor.EndsWith(" · app", StringComparison.OrdinalIgnoreCase);
        return (code, web, daysAgo) switch
        {
            ("citadel", true, 1) => 0.968,
            ("citadel", true, 11) => 0.70,
            ("delta", false, 8) => 0.992,
            ("eole", false, 3) => 0.875,
            ("acme", true, 18) => 0.997,
            _ => (code.Length * 7 + monitor.Length + daysAgo * 13) % 17 == 0 ? 0.999 : 1
        };
    }

    /// <summary>Demo rights per client, granted only once, to the fictitious people who exist (absent codes are ignored).</summary>
    private async Task GrantClientsAsync(IReadOnlyList<ClientDto> imported, CancellationToken ct)
    {
        var users = await rights.GetUsersAsync(ct);
        var groups = await rights.GetGroupsAsync(ct);
        var targets = new (PrincipalType Type, string? Id, string Profile, string[] Codes)[]
        {
            (PrincipalType.User, users.FirstOrDefault(u => u.Login == "sophie.laurent")?.Id, Profiles.SupportClient, ["acme", "boreal"]),
            (PrincipalType.Group, groups.FirstOrDefault(g => g.Name == "Support")?.Id, Profiles.SupportClient, ["citadel", "delta"])
        };
        await ReplaceObsoleteDemoGrantsAsync(targets.Where(t => t.Id is not null).Select(t => (t.Type, t.Id!, t.Profile)).ToList(), ct);
        foreach (var (type, id, profile, codes) in targets)
        {
            if (id is null)
                continue;
            foreach (var client in imported.Where(c => codes.Contains(c.Code, StringComparer.Ordinal)))
            {
                await rights.GrantAsync(new AssignmentRequest
                {
                    PrincipalType = type, PrincipalId = id, Profile = profile, ScopeType = ScopeType.Client, ScopeId = client.Code, ScopeLabel = client.Name
                }, AppUser.System, ct);
            }
        }
    }

    /// <summary>
    ///     Demo installed before the client registry (database volume kept): its people have kept the demo rights of that time, which the
    ///     per-client rights replace. Only once (at the first registry import), removes their Clients assignments on "All" (the
    ///     Support group: Karim would have seen all clients) and on clients absent from the registry ("tlf", "cvr" of Sophie), then
    ///     gives them the lab as on a new demo if they lack it.
    /// </summary>
    private async Task ReplaceObsoleteDemoGrantsAsync(IReadOnlyList<(PrincipalType Type, string Id, string Profile)> people, CancellationToken ct)
    {
        var known = (await clients.GetAllAsync(ct)).Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        var assignments = await rights.GetAssignmentsAsync(ct);
        foreach (var (type, id, profile) in people)
        {
            var mine = assignments.Where(a => a.PrincipalType == type && a.PrincipalId == id && a.Profile == profile).ToList();
            foreach (var obsolete in ObsoleteClientGrants(mine, known))
            {
                await rights.RevokeAsync(obsolete.Id, AppUser.System, ct);
                logger.LogWarning("Droit de démonstration d'avant le registre des clients retiré : {Profile} de {Principal} sur {Scope} {ScopeId}", obsolete.Profile,
                    id, obsolete.ScopeType, obsolete.ScopeId);
            }

            if (mine.All(a => a.ScopeType != ScopeType.Labo))
                await rights.GrantAsync(new AssignmentRequest { PrincipalType = type, PrincipalId = id, Profile = profile, ScopeType = ScopeType.Labo }, AppUser.System, ct);
        }
    }

    /// <summary>
    ///     Demo assignments of a person that became wrong with the client registry: on "All" (all clients), or on a client
    ///     absent from the registry.
    /// </summary>
    internal static IReadOnlyList<AssignmentDto> ObsoleteClientGrants(IEnumerable<AssignmentDto> assignments, IReadOnlySet<string> registry) =>
        [.. assignments.Where(a => a.ScopeType == ScopeType.All || (a.ScopeType == ScopeType.Client && !registry.Contains(a.ScopeId ?? "")))];
}
