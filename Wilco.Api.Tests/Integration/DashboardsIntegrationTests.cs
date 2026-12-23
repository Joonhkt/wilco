using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Dashboards end to end: layout per person and default of a role, widget rights, management view (steering,
///     daily snapshots), connection badges filtered by rights.
/// </summary>
[TestFixture]
public sealed class DashboardsIntegrationTests
{
    private const string Layout = "/api/dashboards/home/layout";

    /// <summary>Encryption key shared by all factories of the class: they read the same token secrets in the database.</summary>
    private static readonly string _MasterKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Encryption:MasterKey"] = _MasterKey });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        // Test datacenter (armed by default): it also serves as the lab cluster.
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    /// <summary>Another person, on the same database (other identity, other roles), with their own fake Proxmox and PBS.</summary>
    private async Task<ApiFactory> OtherAsync(string user, string roles)
    {
        var factory = new ApiFactory(roles, new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString, ["Authentication:DevUser"] = user, ["Encryption:MasterKey"] = _MasterKey
        });
        await factory.InitializeFakePveAsync();
        return factory;
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? content = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (content is not null)
            request.Content = JsonContent.Create(content, options: ApiFactory.Json);
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private static DashboardLayoutRequest Request(params string[] types)
    {
        IReadOnlyList<WidgetPlacement> widgets = [];
        foreach (var type in types)
            widgets = DashboardLayouts.Add(widgets, type);
        return new DashboardLayoutRequest { Widgets = widgets };
    }

    // ------------------------------------------------------------------ Layouts

    [Test]
    public async Task Layout_WhenNothingSaved_ShouldGiveTheBuiltInLayoutOfTheRole()
    {
        await using var fresh = await OtherAsync("neuf@example.com", UserRoles.Proxmox);
        using var client = fresh.CreateClient();
        await using var it = await OtherAsync("it@example.com", UserRoles.IT);
        using var itClient = it.CreateClient();

        var layout = await GetAsync<DashboardLayoutDto>(client, Layout);
        var itLayout = await GetAsync<DashboardLayoutDto>(itClient, Layout);

        Assert.Multiple(() =>
        {
            Assert.That(layout.Source, Is.EqualTo(DashboardLayoutSource.BuiltIn));
            Assert.That(layout.Role, Is.EqualTo(UserRoles.Proxmox));
            Assert.That(layout.Widgets.Select(w => w.Type), Is.EqualTo(DashboardLayouts.BuiltIn(DashboardCatalog.Home, UserRoles.Proxmox).Select(w => w.Type)));
            Assert.That(itLayout.Role, Is.EqualTo(UserRoles.DevOps), "IT reçoit le profil Admin infra, donc la mise en page de DevOps");
        });
    }

    [Test]
    public async Task Layout_WhenSaved_ShouldBeKeptForThatPersonOnlyUntilReset()
    {
        var request = Request(DashboardCatalog.Health, DashboardCatalog.Jobs);
        request = request with
        {
            Widgets = DashboardLayouts.Configure(DashboardLayouts.Resize(request.Widgets, "jobs", WidgetSize.Full), "jobs", DashboardCatalog.CountKey, "12")
        };

        var saved = await SendAsync<DashboardLayoutDto>(_Client, HttpMethod.Put, Layout, request);
        var reread = await GetAsync<DashboardLayoutDto>(_Client, Layout);
        await using var other = await OtherAsync("collegue@example.com", UserRoles.DevOps);
        using var otherClient = other.CreateClient();
        var colleague = await GetAsync<DashboardLayoutDto>(otherClient, Layout);
        var reset = await SendAsync<DashboardLayoutDto>(_Client, HttpMethod.Delete, Layout);

        Assert.Multiple(() =>
        {
            Assert.That(saved.Source, Is.EqualTo(DashboardLayoutSource.Personal));
            Assert.That(reread.Widgets.Select(w => (w.Type, w.Size)), Is.EqualTo(new[]
            {
                (DashboardCatalog.Health, WidgetSize.Small), (DashboardCatalog.Jobs, WidgetSize.Full)
            }));
            Assert.That(reread.Widgets[1].Settings[DashboardCatalog.CountKey], Is.EqualTo("12"));
            Assert.That(reread.UpdatedBy, Is.EqualTo("tester@example.com"));
            Assert.That(colleague.Source, Is.EqualTo(DashboardLayoutSource.BuiltIn), "la mise en page est personnelle");
            Assert.That(reset.Source, Is.EqualTo(DashboardLayoutSource.BuiltIn));
        });
    }

    [Test]
    public async Task Layout_WhenTheSavedRowIsUnreadable_ShouldFallBackToTheBuiltInLayout()
    {
        await using var person = await OtherAsync("abime@example.com", UserRoles.Proxmox);
        using var client = person.CreateClient();
        await SendAsync<DashboardLayoutDto>(client, HttpMethod.Put, Layout, Request(DashboardCatalog.Jobs));
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            // Hand-written row: JSON valid for PostgreSQL, but not a list of widgets.
            await db.Database.ExecuteSqlRawAsync("UPDATE dashboard_layouts SET widgets_json = jsonb_build_object('abime', 1) WHERE updated_by = 'abime@example.com'");
        }

        var layout = await GetAsync<DashboardLayoutDto>(client, Layout);

        Assert.Multiple(() =>
        {
            Assert.That(layout.Source, Is.EqualTo(DashboardLayoutSource.BuiltIn));
            Assert.That(layout.Widgets.Select(w => w.Type), Is.EqualTo(DashboardLayouts.BuiltIn(DashboardCatalog.Home, UserRoles.Proxmox).Select(w => w.Type)));
        });
    }

    [Test]
    public async Task Layout_WhenInvalid_ShouldRefuseWithAReadableMessage()
    {
        var unknown = await _Client.PutAsJsonAsync(Layout, new DashboardLayoutRequest
        {
            Widgets = [new WidgetPlacement { Id = "x", Type = "inconnu", Size = WidgetSize.Medium }]
        });
        var board = await _Client.GetAsync("/api/dashboards/autre/layout");

        Assert.Multiple(async () =>
        {
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await unknown.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!.Error!.Message, Does.Contain("inconnu"));
            Assert.That(board.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Layout_WhenAWidgetNeedsARightThePersonLacks_ShouldRefuse()
    {
        // Proxmox operator: the infrastructure, not the steering.
        await using var operatorFactory = await OtherAsync("operateur@example.com", UserRoles.Proxmox);
        using var client = operatorFactory.CreateClient();

        var response = await client.PutAsJsonAsync(Layout, Request(DashboardCatalog.Gauges, DashboardCatalog.Purchase));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task RoleDefault_WhenSavedByAnAdmin_ShouldApplyToThatRoleWithoutForbiddenWidgetsAndBeAudited()
    {
        var saved = await SendAsync<DashboardDefaultDto>(_Client, HttpMethod.Put, "/api/dashboards/home/defaults/Support",
            Request(DashboardCatalog.Health, DashboardCatalog.Roi, DashboardCatalog.Jobs));
        await using var support = await OtherAsync("support@example.com", UserRoles.Support);
        using var supportClient = support.CreateClient();
        var seen = await GetAsync<DashboardLayoutDto>(supportClient, Layout);
        var defaults = await GetAsync<IReadOnlyList<DashboardDefaultDto>>(_Client, "/api/dashboards/home/defaults");
        var forbidden = await supportClient.PutAsJsonAsync("/api/dashboards/home/defaults/Support", Request(DashboardCatalog.Health));
        var audit = await GetAsync<AuditPage>(_Client, $"/api/audit?Action={AuditActions.DashboardDefault}");
        await SendAsync<DashboardDefaultDto>(_Client, HttpMethod.Delete, "/api/dashboards/home/defaults/Support");

        Assert.Multiple(() =>
        {
            Assert.That(saved.Dropped, Is.EqualTo(1), "le retour sur investissement est réservé au pilotage");
            Assert.That(saved.Widgets.Select(w => w.Type), Is.EqualTo(new[] { DashboardCatalog.Health, DashboardCatalog.Jobs }));
            Assert.That(seen.Source, Is.EqualTo(DashboardLayoutSource.RoleDefault));
            Assert.That(seen.Widgets.Select(w => w.Type), Is.EqualTo(new[] { DashboardCatalog.Health, DashboardCatalog.Jobs }));
            Assert.That(defaults.Select(d => d.Role), Is.EqualTo(DashboardLayouts.Roles));
            Assert.That(defaults.Single(d => d.Role == UserRoles.Support).Saved, Is.True);
            Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "réservé aux admins");
            Assert.That(audit.Items.Select(a => a.EntityId), Does.Contain("home/Support"));
            Assert.That(audit.Items.First(a => a.EntityId == "home/Support").DetailParts, Does.Contain("AuditText_Dashboard_SavedDropped"), "détail traduisible, pas de français en dur");
        });
    }

    [Test]
    public async Task RoleDefault_WhenRoleUnknown_ShouldRefuse()
    {
        var response = await _Client.PutAsJsonAsync("/api/dashboards/home/defaults/Wilco.Labo", Request(DashboardCatalog.Health));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Layout_WhenViewingAs_ShouldShowThePersonsDashboardReadOnly()
    {
        // Entra identity (Dev mode) which only has the Management profile.
        const string principal = "dev-vue.direction@example.com";
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.User, PrincipalId = principal, Profile = Profiles.Direction, ScopeType = ScopeType.All,
                CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test"
            });
            await db.SaveChangesAsync();
        }

        HttpRequestMessage AsDirection(HttpMethod method, object? content = null)
        {
            var request = new HttpRequestMessage(method, Layout);
            if (content is not null)
                request.Content = JsonContent.Create(content, options: ApiFactory.Json);
            request.Headers.Add("X-Wilco-View-As", principal);
            return request;
        }

        using var read = AsDirection(HttpMethod.Get);
        var seen = await (await _Client.SendAsync(read)).Content.ReadFromJsonAsync<ApiResponse<DashboardLayoutDto>>(ApiFactory.Json);
        using var save = AsDirection(HttpMethod.Put, Request(DashboardCatalog.Roi));
        var saveResponse = await _Client.SendAsync(save);
        using var reset = AsDirection(HttpMethod.Delete);
        var resetResponse = await _Client.SendAsync(reset);

        await using var check = await contexts.CreateDbContextAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(seen?.Success, Is.True, seen?.Error?.Message);
            Assert.That(seen!.Data!.Role, Is.EqualTo(UserRoles.WilcoPilotage), "la mise en page de la personne vue, pas celle de l'admin");
            Assert.That(seen.Data.Widgets.Select(w => DashboardCatalog.Find(w.Type)!.Category), Has.All.EqualTo(WidgetCategory.Direction));
            Assert.That(saveResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "« voir comme » est en lecture seule");
            Assert.That(resetResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await check.DashboardLayouts.CountAsync(r => r.OwnerId == principal), Is.Zero);
        });
    }

    // ------------------------------------------------------------------ Direction

    [Test]
    public async Task Direction_ShouldReadItsDashboardAndPilotageButNeitherTheInventoryNorTheInfrastructure()
    {
        await using var direction = await OtherAsync("directrice@example.com", UserRoles.WilcoPilotage);
        using var client = direction.CreateClient();

        var layout = await GetAsync<DashboardLayoutDto>(client, Layout);
        var pilotage = await GetAsync<PilotageDto>(client, "/api/pilotage");
        var connectivity = await GetAsync<IReadOnlyList<InfraStatusDto>>(client, "/api/connectivity");
        var dashboard = await client.GetAsync("/api/dashboard");
        var datacenters = await client.GetAsync("/api/datacenters");
        var infraWidget = await client.PutAsJsonAsync(Layout, Request(DashboardCatalog.Gauges));
        var ownWidgets = await client.PutAsJsonAsync(Layout, Request(DashboardCatalog.Roi, DashboardCatalog.LaboTeams));

        Assert.Multiple(() =>
        {
            Assert.That(layout.Role, Is.EqualTo(UserRoles.WilcoPilotage));
            Assert.That(layout.Widgets.Select(w => DashboardCatalog.Find(w.Type)!.Category), Has.All.EqualTo(WidgetCategory.Direction));
            Assert.That(pilotage.Hypotheses.MinutesSavedPerEnvironment, Is.EqualTo(90));
            Assert.That(pilotage.Infrastructure.Select(d => d.Datacenter), Does.Contain(_Datacenter.Name), "chiffres agrégés, sans accès à l'inventaire");
            Assert.That(connectivity, Is.Empty, "la direction n'a pas de pastille d'infrastructure");
            Assert.That(dashboard.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(infraWidget.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(ownWidgets.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Pilotage_ShouldGroupTheLaboByTeamAndKeepADailySnapshot()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var envIds = await SeedLaboAsync();

        await _Factory.Services.GetRequiredService<UsageSnapshotService>().TakeAsync(today, CancellationToken.None);
        var pilotage = await GetAsync<PilotageDto>(_Client, "/api/pilotage");

        Assert.Multiple(() =>
        {
            Assert.That(pilotage.Labo.Configured, Is.True);
            Assert.That(pilotage.Labo.Environments, Is.EqualTo(3));
            Assert.That(pilotage.Labo.People, Is.EqualTo(2));
            Assert.That(pilotage.Labo.ReservedGb, Is.EqualTo(20));
            Assert.That(pilotage.Labo.CeilingSource, Is.EqualTo(CeilingSource.Cluster));
            Assert.That(pilotage.Labo.CeilingGb, Is.GreaterThan(0));
            Assert.That(pilotage.Teams.Select(t => (t.Name, t.People, t.Environments, t.RamGb)), Is.EqualTo(new[]
            {
                ("Équipe pilote", 1, 2, 16.0), ("Sans équipe", 1, 1, 4.0)
            }));
            Assert.That(pilotage.Teams[0].MonthlyCost, Is.EqualTo(32), "16 Go × 2 € par mois");
            Assert.That(pilotage.TopUsers[0].Name, Is.EqualTo("Lucie Pilote"));
            Assert.That(pilotage.History.Single(d => d.Day == today).Created, Is.EqualTo(envIds.Count), "créations lues dans l'audit");
            Assert.That(pilotage.History.Single(d => d.Day == today).LaboRamGb, Is.EqualTo(20));
            Assert.That(pilotage.Roi.CreatedLast30Days, Is.EqualTo(envIds.Count));
            Assert.That(pilotage.Roi.ValueSavedLast30Days, Is.EqualTo(envIds.Count * 1.5 * 50));
        });

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.LaboEnvironments.Where(e => envIds.Contains(e.Id)).ExecuteDeleteAsync();
    }

    [Test]
    public async Task Pilotage_WhenTheLaboHasARamCeiling_ShouldUseItBeforeTheSetting()
    {
        // Lab settings only (the full preparation creates a group already present for the neighboring test).
        await SendAsync<LaboSettingsDto>(_Client, HttpMethod.Put, "/api/labo/admin/settings",
            new LaboSettingsDto { DatacenterId = _Datacenter.Id, Pool = "labo", Bridge = "vmbr1" });
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.LaboSettings.ExecuteUpdateAsync(s => s.SetProperty(r => r.LaboRamMaxGb, 64));

        var pilotage = await GetAsync<PilotageDto>(_Client, "/api/pilotage");

        await db.LaboSettings.ExecuteUpdateAsync(s => s.SetProperty(r => r.LaboRamMaxGb, 0));
        Assert.Multiple(() =>
        {
            Assert.That(pilotage.Labo.CeilingSource, Is.EqualTo(CeilingSource.LaboSettings), "le garde-fou du labo est le plafond appliqué");
            Assert.That(pilotage.Labo.CeilingGb, Is.EqualTo(64));
            Assert.That(pilotage.Labo.RemainingGb, Is.EqualTo(64 - pilotage.Labo.ReservedGb));
        });
    }

    [Test]
    public async Task Snapshot_WhenTakenTwice_ShouldKeepOneRowPerDayAndCountDeletions()
    {
        var day = DateOnly.FromDateTime(DateTime.Now).AddDays(-400);
        var service = _Factory.Services.GetRequiredService<UsageSnapshotService>();

        await service.TakeAsync(day, CancellationToken.None);
        await service.TakeAsync(day, CancellationToken.None);

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.That(await db.UsageSnapshots.CountAsync(s => s.Day == day), Is.EqualTo(1));
        await db.UsageSnapshots.Where(s => s.Day == day).ExecuteDeleteAsync();
    }

    /// <summary>
    ///     Lab set on the test datacenter, and three environments written to the database as the lab writes them: two for Lucie (local
    ///     account of the "Équipe pilote" group), one for an Entra identity without assignment; their creation is traced in the audit.
    /// </summary>
    private async Task<IReadOnlyList<string>> SeedLaboAsync()
    {
        await SendAsync<LaboSettingsDto>(_Client, HttpMethod.Put, "/api/labo/admin/settings",
            new LaboSettingsDto { DatacenterId = _Datacenter.Id, Pool = "labo", Bridge = "vmbr1" });

        var services = _Factory.Services;
        var now = DateTimeOffset.UtcNow;
        var userId = Guid.NewGuid().ToString("N");
        var groupId = Guid.NewGuid().ToString("N");
        var ids = new[] { Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N") };
        await using (var db = await services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = userId, Login = "lucie.pilote", DisplayName = "Lucie Pilote", CreatedAt = now });
            db.Groups.Add(new GroupRow { Id = groupId, Name = "Équipe pilote", CreatedAt = now });
            db.GroupMembers.Add(new GroupMemberRow { GroupId = groupId, UserId = userId });
            LaboEnvironmentRow Env(string id, string owner, string name, long memoryMb) => new()
            {
                Id = id, Name = name, OwnerId = owner, OwnerName = owner.StartsWith("user:", StringComparison.Ordinal) ? "Lucie Pilote" : "Paul Entra",
                DatacenterId = _Datacenter.Id, ModelName = "Combo", State = LaboState.Ready, CreatedAt = now, ExpiresAt = now.AddDays(7), MemoryMb = memoryMb
            };
            db.LaboEnvironments.AddRange(Env(ids[0], "user:" + userId, "pilote-a", 8192), Env(ids[1], "user:" + userId, "pilote-b", 8192),
                Env(ids[2], "entra-paul", "entra-c", 4096));
            await db.SaveChangesAsync();
        }

        var audit = services.GetRequiredService<IAuditService>();
        foreach (var id in ids)
            await audit.LogAsync(global::Wilco.Api.Auth.AppUser.System, AuditActions.LaboEnvironment, AuditEntityTypes.LaboEnvironment, id,
                new AuditContext { Details = "création depuis « Combo »" });
        return ids;
    }

    // ------------------------------------------------------------------ Pastilles de connexion

    [Test]
    public async Task Connectivity_AsInfrastructure_ShouldPingEveryDatacenterAndPbs()
    {
        var pbs = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6]));
        await _Factory.Services.GetRequiredService<IConnectivityService>().CheckAllAsync(CancellationToken.None);

        var statuses = await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity");
        var dc = statuses.Single(s => s.Id == _Datacenter.Id);
        var backup = statuses.Single(s => s.Id == pbs.Id);

        Assert.Multiple(() =>
        {
            Assert.That(dc.State, Is.EqualTo(InfraState.Up), dc.Reason);
            Assert.That(dc.Kind, Is.EqualTo(EndpointKind.Pve));
            Assert.That(dc.LatencyMs, Is.Not.Null);
            Assert.That(dc.AverageLatencyMs, Is.Not.Null);
            Assert.That(dc.Quorate, Is.True);
            Assert.That(dc.NodesTotal, Is.EqualTo(3));
            Assert.That(dc.NodesOnline, Is.EqualTo(3));
            Assert.That(dc.Version, Is.Not.Empty, "version de l'URL active (cartes et schéma de la page Infrastructure)");
            Assert.That(dc.DatastoreCount, Is.Null);
            Assert.That(dc.ActiveUrl, Is.EqualTo("http://fake-pve.test:8006"));
            Assert.That(dc.Link, Is.EqualTo($"/datacenters/{_Datacenter.Id}"));
            Assert.That(backup.Kind, Is.EqualTo(EndpointKind.Pbs));
            Assert.That(backup.State, Is.EqualTo(InfraState.Up), backup.Reason);
            Assert.That(backup.Version, Is.Not.Empty);
            Assert.That(backup.DatastoreCount, Is.GreaterThan(0), "datastores visibles par le jeton du faux PBS");
            Assert.That(backup.Link, Is.EqualTo($"/pbs/{pbs.Id}"));
        });
    }

    [Test]
    public async Task Connectivity_WhenAnInfrastructureIsAddedOrRemoved_ShouldShowItGreyThenCheckedAndDropItAtOnce()
    {
        var connectivity = _Factory.Services.GetRequiredService<IConnectivityService>();
        await connectivity.CheckAllAsync(CancellationToken.None);
        var dc = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Nouveau " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test));

        var added = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == dc.Id);
        await connectivity.CheckAllAsync(CancellationToken.None);
        var checkedNow = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == dc.Id);
        await _Client.DeleteAsync($"/api/datacenters/{dc.Id}");
        var removed = await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity");

        Assert.Multiple(() =>
        {
            // Grey as long as no pass has checked it (a background pass can fall between the two calls: green then).
            Assert.That(added.State, Is.AnyOf(InfraState.Unknown, InfraState.Up));
            Assert.That(added.Link, Is.EqualTo($"/datacenters/{dc.Id}"));
            Assert.That(checkedNow.State, Is.EqualTo(InfraState.Up), checkedNow.Reason);
            Assert.That(removed.Select(s => s.Id), Does.Not.Contain(dc.Id), "un datacenter supprimé disparaît sans attendre la passe suivante");
        });
    }

    [Test]
    public async Task Connectivity_WhenTheHostStopsAnswering_ShouldTurnDegradedThenDownPushAndComeBack()
    {
        const string host = "pve-ping.test";
        var dc = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Ping " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with { ApiUrl = $"http://{host}:8006" });
        var connectivity = _Factory.Services.GetRequiredService<IConnectivityService>();
        await connectivity.CheckAllAsync(CancellationToken.None);

        var pushes = new ConcurrentQueue<DateTime>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_Client.BaseAddress!, HubMethods.HubPath), options =>
            {
                options.HttpMessageHandlerFactory = _ => _Factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        hub.On(HubMethods.InfraStatusChanged, () => pushes.Enqueue(DateTime.UtcNow));
        await hub.StartAsync();

        _Factory.Network.Kill(host);
        try
        {
            await connectivity.CheckAllAsync(CancellationToken.None);
            var first = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == dc.Id);
            await connectivity.CheckAllAsync(CancellationToken.None);
            var second = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == dc.Id);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && pushes.IsEmpty)
                await Task.Delay(100);

            Assert.Multiple(() =>
            {
                Assert.That(first.State, Is.AnyOf(InfraState.Degraded, InfraState.Down), "un échec isolé : orange, rouge après le seuil");
                Assert.That(second.State, Is.EqualTo(InfraState.Down));
                Assert.That(second.Reason, Does.Contain("injoignable"));
                Assert.That(second.LatencyMs, Is.Null);
                Assert.That(pushes, Is.Not.Empty, "changement d'état poussé par le hub");
            });
        }
        finally
        {
            _Factory.Network.Revive(host);
        }

        await connectivity.CheckAllAsync(CancellationToken.None);
        var back = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == dc.Id);
        Assert.That(back.State, Is.EqualTo(InfraState.Up), back.Reason);
        await _Client.DeleteAsync($"/api/datacenters/{dc.Id}");
    }

    [Test]
    public async Task Connectivity_AsALaboUser_ShouldOnlySeeTheLaboDatacenterWithoutAddresses()
    {
        await SendAsync<LaboSettingsDto>(_Client, HttpMethod.Put, "/api/labo/admin/settings",
            new LaboSettingsDto { DatacenterId = _Datacenter.Id, Pool = "labo", Bridge = "vmbr1" });
        var other = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Autre " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test));
        // Entra identity (Dev mode) which has the Developer profile on the lab.
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.User, PrincipalId = "dev-dev.labo@example.com", Profile = Profiles.Developpeur, ScopeType = ScopeType.Labo,
                CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test"
            });
            await db.SaveChangesAsync();
        }

        await using var labo = await OtherAsync("dev.labo@example.com", "");
        using var client = labo.CreateClient();
        var statuses = await GetAsync<IReadOnlyList<InfraStatusDto>>(client, "/api/connectivity");

        Assert.Multiple(() =>
        {
            Assert.That(statuses.Select(s => s.Id), Is.EqualTo(new[] { _Datacenter.Id }), "ni l'autre datacenter ni les PBS");
            Assert.That(statuses[0].ActiveUrl, Is.Null);
            Assert.That(statuses[0].Entries, Is.Empty);
            Assert.That(statuses[0].Link, Is.Null);
        });
        await _Client.DeleteAsync($"/api/datacenters/{other.Id}");
    }

    [Test]
    public async Task Connectivity_WhenTheHostIsSlowAndItsClockIsOff_ShouldTurnOrangeWithBothReasons()
    {
        const string host = "pve-slow.test";
        var dc = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Lent " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with { ApiUrl = $"http://{host}:8006" });
        var connectivity = _Factory.Services.GetRequiredService<IConnectivityService>();
        await SendAsync<SettingDto>(_Client, HttpMethod.Put, $"/api/settings/{DashboardSettings.PingSlowMs.Key}", new SettingUpdateRequest { Value = "150" });
        _Factory.Network.Slow(host, TimeSpan.FromMilliseconds(300));
        _Factory.Network.SkewClock(host, TimeSpan.FromMinutes(-2));
        try
        {
            await connectivity.CheckAllAsync(CancellationToken.None);
            var status = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == dc.Id);

            Assert.Multiple(() =>
            {
                Assert.That(status.State, Is.EqualTo(InfraState.Degraded), status.Reason);
                Assert.That(status.Issues.Select(i => i.Kind), Is.EqualTo(new[] { ConnectivityIssueKind.Slow, ConnectivityIssueKind.ClockSkew }));
                Assert.That(status.Issues[0].Text, Does.StartWith("lent : "));
                // Simulated delay of 300 ms, measured in whole milliseconds: 299 happens (Windows clock), hence the margin; the threshold is at 150.
                Assert.That(status.LatencyMs, Is.GreaterThanOrEqualTo(250));
                Assert.That(status.ClockSkewSeconds, Is.InRange(-121, -119));
                Assert.That(status.Reason, Does.Contain("horloge du serveur en retard de"));
            });
        }
        finally
        {
            _Factory.Network.Slow(host, null);
            _Factory.Network.SkewClock(host, null);
            using var reset = await _Client.DeleteAsync($"/api/settings/{DashboardSettings.PingSlowMs.Key}");
            await _Client.DeleteAsync($"/api/datacenters/{dc.Id}");
        }
    }

    [Test]
    public async Task Connectivity_WhenAnswersAreIntermittent_ShouldTurnOrangeButNotAfterARealOutage()
    {
        const string host = "pve-loss.test";
        var dc = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Pertes " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with { ApiUrl = $"http://{host}:8006" });
        var connectivity = _Factory.Services.GetRequiredService<IConnectivityService>();
        await connectivity.CheckAllAsync(CancellationToken.None);

        // Two isolated failures (one check each, below the red threshold): intermittent responses.
        for (var i = 0; i < 2; i++)
        {
            _Factory.Network.Kill(host);
            try
            {
                await connectivity.CheckAllAsync(CancellationToken.None);
            }
            finally
            {
                _Factory.Network.Revive(host);
            }

            await connectivity.CheckAllAsync(CancellationToken.None);
        }

        var status = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == dc.Id);
        await _Client.DeleteAsync($"/api/datacenters/{dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(status.State, Is.EqualTo(InfraState.Degraded), status.Reason);
            Assert.That(status.Issues.Single().Kind, Is.EqualTo(ConnectivityIssueKind.Intermittent));
            Assert.That(status.RecentFailures, Is.EqualTo(2));
            Assert.That(status.Issues[0].Text, Is.EqualTo($"pertes : 2/{status.RecentChecks}"));
        });
    }

    [Test]
    public async Task Connectivity_WhenThePbsTokenSeesNoDatastore_ShouldSayTheTokenRightsAreIncomplete()
    {
        var pbs = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6]));
        var connectivity = _Factory.Services.GetRequiredService<IConnectivityService>();
        _Factory.Network.Tamper("/admin/datastore", """{"data":[]}""");
        InfraStatusDto status;
        try
        {
            await connectivity.CheckAllAsync(CancellationToken.None);
            status = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == pbs.Id);
        }
        finally
        {
            _Factory.Network.Untamper("/admin/datastore");
        }

        await connectivity.CheckAllAsync(CancellationToken.None);
        var back = (await GetAsync<IReadOnlyList<InfraStatusDto>>(_Client, "/api/connectivity")).Single(s => s.Id == pbs.Id);
        await _Client.DeleteAsync($"/api/pbs/{pbs.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(status.State, Is.EqualTo(InfraState.Degraded), status.Reason);
            Assert.That(status.Issues.Single().Kind, Is.EqualTo(ConnectivityIssueKind.RightsIncomplete));
            Assert.That(status.Reason, Does.StartWith("aucun datastore visible"));
            Assert.That(back.State, Is.EqualTo(InfraState.Up), back.Reason);
        });
    }
}
