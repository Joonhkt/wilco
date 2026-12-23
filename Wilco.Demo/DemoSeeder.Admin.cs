using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>Demo, Administration space: fictitious people and groups, a week of activity in the audit log.</summary>
internal sealed partial class DemoSeeder
{
    /// <summary>Identifier of Bruno Petit, of the IT team: they configured the integrations and one demo setting.</summary>
    internal const string ItAdminLogin = DemoDatacenterOptions.ItAdminLogin;

    /// <summary>Datacenters of Wilco:DemoDatacenters (Paris DC1, Lyon Lab, Metz), then the PBS server, in the demo history.</summary>
    internal enum HistoryEndpoint
    {
        None = -1,
        Paris = 0,
        Lyon = 1,
        Metz = 2,
        Pbs = 3
    }

    /// <summary>
    ///     Fictitious people of the demo, one per profile, for the Permissions page and "view as". Shared password
    ///     (Wilco:DemoPassword) if provided, otherwise accounts without a password (visible, no sign-in). Two people per team,
    ///     one support person with a temporary password never used, and the IT team attached to the Entra ID group of the Dev mode user.
    /// </summary>
    private async Task SeedPeopleAsync(CancellationToken ct)
    {
        // Demo only: the production compose declares empty entries (DEMO_* variables not set).
        if (!AdminDemoActive() || (await rights.GetUsersAsync(ct)).Count > 0)
            return;

        var password = string.IsNullOrWhiteSpace(options.Value.DemoPassword) ? null : options.Value.DemoPassword;
        // Shared password with no forced change: several evaluators sign in under the same name (never in production).
        async Task<string> Person(string login, string name) =>
            (await rights.CreateDemoUserAsync(new UserUpsertRequest { Login = login, DisplayName = name, Email = DemoPeople.Email(login) }, password, ct)).Id;

        var sophie = await Person("sophie.laurent", "Sophie Laurent");
        var julie = await Person("julie.martin", "Julie Martin");
        var thomas = await Person("thomas.leroy", "Thomas Leroy");
        var karim = await Person("karim.benali", "Karim Benali");
        var marc = await Person("marc.dupuis", "Marc Dupuis");
        var bruno = await Person(ItAdminLogin, "Bruno Petit");
        // Recent arrival in support: temporary password given by the administrators, never used ("To handle" of the Administration page).
        var camille = (await rights.CreateUserAsync(new UserUpsertRequest { Login = "camille.roux", DisplayName = "Camille Roux", Email = DemoPeople.Email("camille.roux") },
            AppUser.System, ct)).User.Id;

        var support = await rights.CreateGroupAsync(new GroupUpsertRequest { Name = "Support", Description = "Support client de premier niveau" },
            AppUser.System, ct);
        var devs = await rights.CreateGroupAsync(new GroupUpsertRequest { Name = "Équipe dev", Description = "Développeurs de l'équipe" }, AppUser.System, ct);
        var it = await rights.CreateGroupAsync(new GroupUpsertRequest
        {
            Name = "Équipe IT", Description = "Exploitation et infrastructure", EntraGroupId = AdminDevGroups().FirstOrDefault()
        }, AppUser.System, ct);
        await rights.SetMembersAsync(support.Id, new GroupMembersRequest { UserIds = [karim, camille] }, AppUser.System, ct);
        await rights.SetMembersAsync(devs.Id, new GroupMembersRequest { UserIds = [julie, thomas] }, AppUser.System, ct);
        await rights.SetMembersAsync(it.Id, new GroupMembersRequest { UserIds = [bruno] }, AppUser.System, ct);

        async Task Grant(PrincipalType type, string id, string profile, ScopeType scope = ScopeType.All, string? scopeId = null, string? label = null) =>
            await rights.GrantAsync(new AssignmentRequest
            {
                PrincipalType = type, PrincipalId = id, Profile = profile, ScopeType = scope, ScopeId = scopeId, ScopeLabel = label
            }, AppUser.System, ct);

        // Their clients (Sophie: ACME and Boréal; Support: Citadelle and Delta) are given after the registry import (SeedClientsAsync).
        await Grant(PrincipalType.User, sophie, Profiles.Developpeur, ScopeType.Labo);
        await Grant(PrincipalType.Group, devs.Id, Profiles.Developpeur, ScopeType.Labo);
        await Grant(PrincipalType.Group, support.Id, Profiles.SupportClient, ScopeType.Labo);
        await Grant(PrincipalType.Group, it.Id, Profiles.AdminInfra);
        await Grant(PrincipalType.User, marc, Profiles.OperateurClient);

        await SeedExternalPeopleAsync(Grant, ct);

        // A setting changed by Bruno: the Administration page and the Settings page say "1 changed".
        await settings.SetAsync(SecuritySettings.ArmingMinutes.Key, "45", new AppUser(RightsService.UserPrincipalPrefix + bruno, ItAdminLogin, [], null, null), ct);
        logger.LogWarning("Personnes de démonstration enregistrées : Sophie, Julie, Thomas, Karim, Camille, Marc, Bruno{Password}",
            password is null ? " (sans mot de passe)" : "");
    }

    /// <summary>
    ///     Demo: people who came through OpenID and through the directory, as after their first sign-in (Dev mode has no
    ///     sign-in page); two linked groups (Infra admin, Infra read-only), one person still without any right. No provider nor secret.
    /// </summary>
    private async Task SeedExternalPeopleAsync(Func<PrincipalType, string, string, ScopeType, string?, string?, Task> grant, CancellationToken ct)
    {
        const string devOps = "6f1d2c3b-0000-4000-8000-000000000001";
        const string support = "6f1d2c3b-0000-4000-8000-000000000002";
        const string everyone = "6f1d2c3b-0000-4000-8000-000000000003";
        // Same DN as the fake directory of the demo "with sign-in page" (FakeLdap/annuaire.ldif): Léa Roux finds their group there.
        const string operators = "ldap:cn=opérateurs proxmox,ou=groupes,dc=example,dc=local";
        var now = time.GetUtcNow();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            ExternalPersonRow Person(string id, string source, string login, string name, (string Key, string Name)[] groups, TimeSpan ago) => new()
            {
                Id = id, Source = source, Login = login, DisplayName = name, Email = login.Contains('@', StringComparison.Ordinal) ? login : null,
                GroupKeys = [.. groups.Select(g => g.Key)], GroupNames = [.. groups.Select(g => g.Name)], FirstLoginAt = now - ago - TimeSpan.FromDays(3),
                LastLoginAt = now - ago
            };
            db.ExternalPeople.AddRange(
                Person("6f1d2c3b-0000-4000-9000-00000000000a", SignInRules.ConfigurationProviderId, "ana.costa@example.com", "Ana Costa",
                    [(devOps, "DevOps"), (everyone, "Tous les salariés")], TimeSpan.FromHours(2)),
                Person("ldap:6f1d2c3b-0000-4000-9000-00000000000b", SignInRules.DirectorySource, "lroux", "Léa Roux", [(operators, "Opérateurs Proxmox")],
                    TimeSpan.FromDays(1)),
                Person("6f1d2c3b-0000-4000-9000-00000000000c", SignInRules.ConfigurationProviderId, "paul.henry@example.com", "Paul Henry",
                    [(support, "Support"), (everyone, "Tous les salariés")], TimeSpan.FromMinutes(20)));
            db.Groups.AddRange(
                new GroupRow { Id = "demo-devops", Name = "DevOps", EntraGroupId = devOps, Source = SignInRules.ConfigurationProviderId, CreatedAt = now },
                new GroupRow { Id = "demo-operateurs", Name = "Opérateurs Proxmox", EntraGroupId = operators, Source = SignInRules.DirectorySource, CreatedAt = now });
            await db.SaveChangesAsync(ct);
        }

        await grant(PrincipalType.Group, "demo-devops", Profiles.AdminInfra, ScopeType.All, null, null);
        await grant(PrincipalType.Group, "demo-operateurs", Profiles.LectureInfra, ScopeType.All, null, null);
    }

    /// <summary>
    ///     New demo (no person, no audit entry older than a day): a week of activity in the audit log, written before
    ///     everything else so that the log stays in order. Demo already used: nothing more (append-only audit: the
    ///     numbers are given at seeding time, never afterwards).
    /// </summary>
    private async Task SeedAdministrationHistoryAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (!AdminDemoActive())
            return;
        if ((await rights.GetUsersAsync(ct)).Count > 0
            || (await auditLog.QueryAsync(new AuditQuery { To = now.AddDays(-1), PageSize = 1 }, ct)).Items.Count > 0)
            return;

        var demo = options.Value.DemoDatacenters;
        var registered = await datacenters.GetAllAsync(ct);
        var endpoints = new Dictionary<HistoryEndpoint, (string Id, string Name)>();
        for (var index = 0; index < demo.Count; index++)
        {
            if (registered.FirstOrDefault(d => string.Equals(d.Name, demo[index].Name, StringComparison.Ordinal)) is { } dc)
                endpoints[(HistoryEndpoint)index] = (dc.Id, dc.Name);
        }

        var servers = await pbsServers.GetAllAsync(ct);
        if (servers is [var pbs, ..])
            endpoints[HistoryEndpoint.Pbs] = (pbs.Id, pbs.Name);

        // Operation numbers: each entry gets its own, in time order, as if it had been launched that day.
        var numbers = registered.Concat(servers).ToDictionary(e => e.Id, e => (e.Number, e.Kind), StringComparer.Ordinal);
        var history = AdministrationHistory(now, authentication.Value.DevUser, endpoints);
        foreach (var record in history)
        {
            var (number, kind) = record.DatacenterId is { } id && numbers.TryGetValue(id, out var found) ? found : (0, EndpointKind.Pve);
            await auditLog.InsertAsync(record with
            {
                Code = OperationCodes.ForAudit(record.Action, record.EntityType, kind), DatacenterNumber = number,
                LocalTime = TimeZoneInfo.ConvertTime(record.Timestamp, time.LocalTimeZone)
            }, ct);
        }
        logger.LogWarning("Journal d'audit de démonstration : {Count} entrées sur une semaine", history.Count);
    }

    /// <summary>
    ///     A week of activity of the fictitious team, from oldest to newest: starts, stops, snapshots, backups,
    ///     migrations, client operations, administration changes, a refused snapshot (quota) and an access refused to Sophie in
    ///     the last hours. An entry on a datacenter absent from <paramref name="endpoints" /> is omitted.
    /// </summary>
    /// <param name="now">Instant of the new demo: all entries precede it.</param>
    /// <param name="presenter">Identifier of the Dev mode user, the administrator presenting.</param>
    /// <param name="endpoints">Demo datacenters and PBS server, by position in the history.</param>
    internal static IReadOnlyList<AuditRecord> AdministrationHistory(DateTimeOffset now, string presenter,
        IReadOnlyDictionary<HistoryEndpoint, (string Id, string Name)> endpoints)
    {
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var lines = new (DateTimeOffset At, string Who, string Action, string Type, string Id, string? Name, HistoryEndpoint Endpoint, bool Success, long Ms,
            string? Details)[]
            {
                (Day(7, 8, 5), ItAdminLogin, AuditActions.Create, AuditEntityTypes.Datacenter, Id(HistoryEndpoint.Metz), Name(HistoryEndpoint.Metz),
                    HistoryEndpoint.Metz, true, 850,
                    "datacenter des clients hébergés"),
                (Day(7, 8, 40), "marc.dupuis", AuditActions.Start, AuditEntityTypes.VirtualMachine, "5000", "acme-app-01", HistoryEndpoint.Metz, true, 12_000, null),
                (Day(7, 10, 15), "karim.benali", AuditActions.Console, AuditEntityTypes.VirtualMachine, "5020", "citadel-app-01", HistoryEndpoint.Metz, true, 0, null),
                (Day(7, 14, 30), presenter, AuditActions.Start, AuditEntityTypes.VirtualMachine, "105", "monitoring", HistoryEndpoint.Paris, true, 9_000, null),
                (Day(6, 9, 10), presenter, AuditActions.RightGrant, AuditEntityTypes.User, "sophie.laurent", "Sophie Laurent", HistoryEndpoint.None, true, 120,
                    "Support client (SupportClient) sur Client ACME Industrie"),
                (Day(6, 11, 5), "julie.martin", AuditActions.Start, AuditEntityTypes.VirtualMachine, "101", "lyon-dev-web-01", HistoryEndpoint.Lyon, true, 11_000, null),
                (Day(6, 15, 20), "marc.dupuis", AuditActions.SnapshotCreate, AuditEntityTypes.VirtualMachine, "5000", "acme-app-01", HistoryEndpoint.Metz, true, 8_000,
                    "avant-maj : avant la mise à jour"),
                (Day(6, 16, 45), "karim.benali", AuditActions.ClientRun, AuditEntityTypes.Client, "citadel", "Citadelle Assurances", HistoryEndpoint.Metz, true, 25_000,
                    "Redémarrer le service de l'application"),
                (Day(5, 9, 0), "marc.dupuis", AuditActions.ClientDeploy, AuditEntityTypes.Client, "eole", "Éole Énergie", HistoryEndpoint.Metz, true, 220_000,
                    "Déployer un client : eole-app-01, eole-db-01"),
                (Day(5, 10, 30), presenter, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "101", "dev-web-01", HistoryEndpoint.Paris, true, 48_000, null),
                (Day(5, 14, 10), ItAdminLogin, AuditActions.IntegrationSettings, AuditEntityTypes.Integration, nameof(IntegrationType.Teams), "Teams",
                    HistoryEndpoint.None, true, 300, "webhook du canal Équipe IT"),
                (Day(4, 8, 20), presenter, AuditActions.Arm, AuditEntityTypes.Datacenter, Id(HistoryEndpoint.Paris), Name(HistoryEndpoint.Paris),
                    HistoryEndpoint.Paris, true, 0, "armé pour 30 min"),
                (Day(4, 8, 25), presenter, AuditActions.Migrate, AuditEntityTypes.VirtualMachine, "112", "lyon-dev-front-01", HistoryEndpoint.Lyon, true, 192_000,
                    "lyon-pve-02 → lyon-pve-01"),
                (Day(4, 11, 40), "julie.martin", AuditActions.Shutdown, AuditEntityTypes.VirtualMachine, "114", "lyon-win-test-01", HistoryEndpoint.Lyon, true, 41_000, null),
                (Day(4, 13, 5), "marc.dupuis", AuditActions.Backup, AuditEntityTypes.VirtualMachine, "5010", "boreal-app-01", HistoryEndpoint.Metz, true, 125_000,
                    "sauvegarde manuelle vers PBS Paris"),
                (Day(4, 13, 40), "marc.dupuis", AuditActions.SnapshotCreate, AuditEntityTypes.VirtualMachine, "5011", "boreal-db-01", HistoryEndpoint.Metz, false, 3_000,
                    "Espace insuffisant sur ceph-vm : quota du pool atteint"),
                (Day(3, 9, 15), ItAdminLogin, AuditActions.UserCreate, AuditEntityTypes.User, "thomas.leroy", "Thomas Leroy", HistoryEndpoint.None, true, 140,
                    "login=thomas.leroy"),
                (Day(3, 10, 50), "julie.martin", AuditActions.Start, AuditEntityTypes.VirtualMachine, "100", "lyon-dev-sql-01", HistoryEndpoint.Lyon, true, 9_000, null),
                (Day(3, 14, 0), presenter, AuditActions.Shutdown, AuditEntityTypes.VirtualMachine, "111", "old-crm", HistoryEndpoint.Paris, true, 37_000, null),
                (Day(3, 16, 30), "karim.benali", AuditActions.ClientRun, AuditEntityTypes.Client, "delta", "Delta Santé", HistoryEndpoint.Metz, true, 31_000,
                    "Redémarrer le service de l'application"),
                (Day(2, 8, 50), "marc.dupuis", AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "5030", "delta-app-01", HistoryEndpoint.Metz, true, 52_000, null),
                (Day(2, 10, 20), presenter, AuditActions.PasswordReset, AuditEntityTypes.User, "camille.roux", "Camille Roux", HistoryEndpoint.None, true, 160,
                    "mot de passe provisoire, changement imposé"),
                (Day(2, 11, 30), "julie.martin", AuditActions.Console, AuditEntityTypes.VirtualMachine, "112", "lyon-dev-front-01", HistoryEndpoint.Lyon, true, 0, null),
                (Day(2, 15, 10), "marc.dupuis", AuditActions.PbsVerify, AuditEntityTypes.PbsServer, Id(HistoryEndpoint.Pbs), Name(HistoryEndpoint.Pbs),
                    HistoryEndpoint.Pbs, true, 340_000,
                    "datastore backups"),
                (Day(1, 9, 40), "marc.dupuis", AuditActions.Backup, AuditEntityTypes.VirtualMachine, "5000", "acme-app-01", HistoryEndpoint.Metz, true, 98_000,
                    "sauvegarde manuelle vers PBS Paris"),
                (Day(1, 11, 15), "julie.martin", AuditActions.Start, AuditEntityTypes.VirtualMachine, "109", "lyon-ldap-test", HistoryEndpoint.Lyon, true, 8_000, null),
                (Day(1, 14, 20), "karim.benali", AuditActions.ClientCheck, AuditEntityTypes.Client, "citadel", "Citadelle Assurances", HistoryEndpoint.Metz, true, 4_000, null),
                (Day(1, 16, 5), presenter, AuditActions.Migrate, AuditEntityTypes.VirtualMachine, "104", "ci-runner-02", HistoryEndpoint.Paris, true, 154_000,
                    "pve-node-03 → pve-node-02"),
                (now.AddMinutes(-190), "sophie.laurent", AuditActions.AccessDenied, AuditEntityTypes.Security,
                    $"POST /api/datacenters/{Id(HistoryEndpoint.Lyon)}/vms/112/start", null, HistoryEndpoint.Lyon, false, 0,
                    "HTTP 403 — Démarrer, arrêter une VM : hors de vos droits sur Lyon Lab"),
                (now.AddMinutes(-95), "marc.dupuis", AuditActions.Start, AuditEntityTypes.VirtualMachine, "5040", "eole-app-01", HistoryEndpoint.Metz, true, 10_000, null)
            };

        return
        [
            .. lines.Where(l => l.At < now && (l.Endpoint == HistoryEndpoint.None || endpoints.ContainsKey(l.Endpoint))).Select(l => new AuditRecord
            {
                Timestamp = l.At,
                UserId = l.Who == presenter ? DevAuthenticationHandler.PrincipalId(presenter) : RightsService.UserPrincipalPrefix + l.Who,
                UserEmail = l.Who,
                Action = l.Action,
                EntityType = l.Type,
                EntityId = l.Id,
                EntityName = l.Name,
                DatacenterId = l.Endpoint == HistoryEndpoint.None ? null : endpoints[l.Endpoint].Id,
                DatacenterName = l.Endpoint == HistoryEndpoint.None ? null : endpoints[l.Endpoint].Name,
                Details = l.Details,
                Success = l.Success,
                DurationMs = l.Ms,
                IpAddress = "172.21.250." + (20 + l.Who.Length),
                CorrelationId = Guid.NewGuid().ToString()
            })
        ];

        DateTimeOffset Day(int daysAgo, int hour, int minute) => today.AddDays(-daysAgo).AddHours(hour).AddMinutes(minute);
        string Id(HistoryEndpoint endpoint) => endpoints.TryGetValue(endpoint, out var found) ? found.Id : "";
        string Name(HistoryEndpoint endpoint) => endpoints.TryGetValue(endpoint, out var found) ? found.Name : "";
    }

    /// <summary>Demo only: at least one complete demo datacenter (the production compose declares empty entries).</summary>
    private bool AdminDemoActive() => options.Value.DemoDatacenters.Any(d => !string.IsNullOrWhiteSpace(d.Name) && !string.IsNullOrWhiteSpace(d.ApiUrl));

    /// <summary>Entra ID groups of the Dev mode user (Authentication:DevGroups), valid identifiers only.</summary>
    private IEnumerable<string> AdminDevGroups() =>
        authentication.Value.DevGroups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(g => Guid.TryParse(g, out _));
}
