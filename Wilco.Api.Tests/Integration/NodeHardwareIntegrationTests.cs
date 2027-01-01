using System.Net;
using System.Net.Http.Json;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Hardware of a host through its management card, end to end against the fake Redfish and the fake IPMI (UDP, also reached by
///     ipmitool): card saved (password never returned), firmwares compared with the catalog, power-on and clean shutdown of the host, firmware
///     update under arming (alone, or "Empty then update" through Maintenance), audited, refusals included.
/// </summary>
[TestFixture]
public sealed class NodeHardwareIntegrationTests
{
    private const string Password = "mot-de-passe-idrac";
    private const string IpmiPassword = "mot-de-passe-ipmi";
    private const string Catalog = "BIOS|2.21.0|http://depot.test/bios-2.21.0.exe; PERC|52.30.0|http://depot.test/perc-52.30.0.exe; Remote Access Controller|7.10.30";

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Test = null!;

    private FakeRedfishState Bmcs => _Services.Services.GetRequiredService<FakeRedfishState>();

    private FakeIpmiState Ipmis => _Services.Services.GetRequiredService<FakeIpmiState>();

    private string IpmiAddress => $"127.0.0.1:{_Services.Services.GetRequiredService<FakeIpmiServer>().Port}";

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, Redfish = new FakeRedfishOptions { User = "root", Password = Password, TaskDuration = TimeSpan.FromMilliseconds(200) },
            Ipmi = new FakeIpmiOptions { Port = 0, BindAddress = "127.0.0.1", Password = IpmiPassword }
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory
        {
            FakeServices = () => _Services.GetTestServer(),
            SavedSettings = new Dictionary<string, string>
            {
                [MaterielSettings.FirmwareCatalog.Key] = Catalog, [MaterielSettings.TaskPollSeconds.Key] = "1", [MaterielSettings.ReadAttempts.Key] = "1",
                [MaterielSettings.CallSeconds.Key] = "5", [MaintenanceSettings.PollSeconds.Key] = "1"
            }
        };
        // Healthy Ceph with no flag: "Empty then update" passes the maintenance checks.
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    private static string Path(DatacenterDto dc, string node) => $"/api/datacenters/{dc.Id}/nodes/{node}/hardware";

    private static ManagementCardRequest Card(string node, string? password = Password) =>
        new() { Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{node}", Username = "root", Password = password };

    private async Task<(HttpStatusCode Status, ApiResponse<T> Body, string Raw)> SendAsync<T>(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, options: ApiFactory.Json) };
        using var response = await _Client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, System.Text.Json.JsonSerializer.Deserialize<ApiResponse<T>>(raw, ApiFactory.Json)!, raw);
    }

    private async Task<NodeHardwareDto> SaveAsync(DatacenterDto dc, string node)
    {
        var (status, body, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(dc, node) + "/card", Card(node));
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), raw);
        return body.Data!;
    }

    /// <summary>Card declared without going through the API (which requires arming on a production datacenter): to exercise the actions that read it.</summary>
    private async Task SeedCardAsync(DatacenterDto dc, string node)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        _Factory.Services.GetRequiredService<Wilco.Connecteur.Coffre.ICoffreSecrets>().Ecrire(Wilco.Connecteur.Coffre.CleSecret.DeLaCarte(dc.Id, node), Password);
        db.NodeManagementCards.Add(new NodeManagementCardRow { DatacenterId = dc.Id, Node = node, Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{node}", Username = "root", Password = "" });
        await db.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action, DatacenterDto dc) =>
        (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={action}&datacenterId={dc.Id}", ApiFactory.Json))!.Data!.Items;

    private async Task<JobDto> WaitAsync(string id, int seconds = 60, bool resolveManualSteps = false)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        var answered = new HashSet<int>();
        while (true)
        {
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished || DateTime.UtcNow > deadline)
                return job;
            // Guided HA maintenance (no SSH key in the tests): "Done", like a person.
            foreach (var step in job.Steps.Where(s => resolveManualSteps && s is { State: JobState.Waiting, Manual: not null } && answered.Add(s.Index)))
            {
                var done = await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{step.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done },
                    ApiFactory.Json);
                Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK), step.Label);
            }

            await Task.Delay(100);
        }
    }

    private async Task<string> BusyNodeAsync()
    {
        var inventory = _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        var datacenter = await inventory.GetDatacenterAsync(_Test.Id, CancellationToken.None);
        inventory.Invalidate(datacenter.Id);
        return (await inventory.GetGuestsAsync(datacenter, CancellationToken.None)).First(g => g.IsRunning && !g.IsTemplate).Node;
    }

    private async Task<IReadOnlyList<GuestSummary>> RunningOnAsync(string node)
    {
        var inventory = _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        var datacenter = await inventory.GetDatacenterAsync(_Test.Id, CancellationToken.None);
        inventory.Invalidate(datacenter.Id);
        return [.. (await inventory.GetGuestsAsync(datacenter, CancellationToken.None)).Where(g => g.Node == node && g.IsRunning && !g.IsTemplate)];
    }

    private ManagementCardRequest IpmiCard(string node, string password = IpmiPassword) =>
        new() { Kind = ManagementCardKind.Ipmi, Address = IpmiAddress, Username = node, Password = password };

    [Test]
    public async Task SaveCard_WhenSaved_ShouldReadTheFirmwaresAndNeverReturnThePassword()
    {
        var (missing, _, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, "pve-node-05") + "/card", Card("pve-node-05", null));
        var saved = await SaveAsync(_Test, "pve-node-05");
        var (_, read, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(_Test, "pve-node-05"));
        var audit = await AuditAsync(AuditActions.NodeManagementCard, _Test);

        Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest), "sans mot de passe la première fois");
        Assert.That(saved.Card, Is.Not.Null.And.Property(nameof(ManagementCardDto.HasPassword)).True);
        Assert.That(raw, Does.Not.Contain(Password));
        var hardware = read.Data!;
        Assert.That(hardware.Read, Is.True, hardware.Error);
        Assert.That(hardware.Power, Is.EqualTo(HostPowerState.On));
        Assert.That(hardware.Model, Is.EqualTo("Dell Inc. PowerEdge R650"));
        Assert.That(hardware.Firmwares.Where(f => f.Status != FirmwareStatus.Unknown).Select(f => (f.Category, f.Installed, f.Status)), Is.EqualTo(new[]
        {
            (FirmwareCategory.Bios, "2.19.1", FirmwareStatus.Outdated), (FirmwareCategory.ManagementCard, "7.10.30.00", FirmwareStatus.UpToDate),
            (FirmwareCategory.Controller, "52.26.0-5179", FirmwareStatus.Outdated)
        }));
        Assert.That(hardware.Outdated, Is.EqualTo(2));
        Assert.That(audit.Select(a => a.Details), Has.Some.Contains("http://bmc.test/pve-node-05").And.All.Not.Contain(Password));
    }

    [Test]
    public async Task Get_WhenPasswordRefused_ShouldSayItWithoutFailing()
    {
        var (status, _, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, "pve-node-06") + "/card", Card("pve-node-06", "mauvais"));
        var hardware = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<NodeHardwareDto>>(raw, ApiFactory.Json)!.Data!;

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), raw);
        Assert.That(hardware.Read, Is.False);
        Assert.That(hardware.Error, Does.Contain("refusé").And.Not.Contain("mauvais"));
    }

    [Test]
    public async Task PowerOn_WhenHostIsOff_ShouldStartItByItsCardAndAuditIt()
    {
        await SaveAsync(_Test, "pve-node-07");
        var (already, _, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, "pve-node-07") + "/power-on");
        var bmc = Bmcs.Get("pve-node-07");
        lock (bmc.Lock)
            bmc.PowerState = "Off";
        var (_, off, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(_Test, "pve-node-07"));
        var (status, started, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, "pve-node-07") + "/power-on");
        var audit = await AuditAsync(AuditActions.NodePowerOn, _Test);

        Assert.That(already, Is.EqualTo(HttpStatusCode.Conflict), "déjà allumé");
        Assert.That(off.Data!, Has.Property(nameof(NodeHardwareDto.Power)).EqualTo(HostPowerState.Off).And.Property(nameof(NodeHardwareDto.CanPowerOn)).True);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), raw);
        Assert.That(started.Data!.Power, Is.EqualTo(HostPowerState.On));
        Assert.That(bmc.Actions, Does.Contain("Reset On"));
        Assert.That(audit.Select(a => a.Success), Does.Contain(true).And.Contain(false));
    }

    /// <summary>Off because somebody works on it, or because it leaves the cluster (its VMs were moved, they would run twice).</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task PowerOn_WhenTheNodeIsInMaintenanceOrBeingRemoved_ShouldRefuseUntilItEnds(bool removal)
    {
        const string node = "pve-node-07";
        await SaveAsync(_Test, node);
        var card = Bmcs.Get(node);
        lock (card.Lock)
            card.PowerState = "Off";
        var actions = card.Actions.Count;
        var services = _Factory.Services;
        var end = new TaskCompletionSource();
        var datacenter = await services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Test.Id, CancellationToken.None);
        var job = await services.GetRequiredService<IJobRunner>().StartAsync(removal ? ToolIds.NodeRemove : ToolIds.Maintenance, "work under way", datacenter, AppUser.System,
            [new JobStep("work", async (_, _) => { await end.Task; return null; })], 1, null);
        var maintenances = services.GetRequiredService<MaintenanceRegistry>();
        if (removal)
            maintenances.RegisterRemoval(_Test.Id, node, job.Id);
        else
            maintenances.Register(_Test.Id, node, job.Id);

        var (held, _, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, node) + "/power-on");
        var during = card.Actions.Count;
        end.SetResult();
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(services.GetRequiredService<IJobRunner>().Get(job.Id) is null or { IsFinished: true }));
        var (free, _, freeRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, node) + "/power-on");

        Assert.Multiple(() =>
        {
            Assert.That(held, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(during, Is.EqualTo(actions), "the card was not touched");
            Assert.That(free, Is.EqualTo(HttpStatusCode.OK), freeRaw);
        });
    }

    /// <summary>Stopped by a schedule: its maintenance waits for the start of the morning, nobody works on the node.</summary>
    [Test]
    public async Task PowerOn_WhenAScheduleStoppedTheNode_ShouldStartItDuringItsMaintenance()
    {
        const string node = "pve-node-07";
        await SaveAsync(_Test, node);
        var card = Bmcs.Get(node);
        lock (card.Lock)
            card.PowerState = "Off";
        var services = _Factory.Services;
        var end = new TaskCompletionSource();
        var datacenter = await services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Test.Id, CancellationToken.None);
        var job = await services.GetRequiredService<IJobRunner>().StartAsync(ToolIds.Maintenance, "stop of the evening", datacenter, AppUser.System,
            [new JobStep("start the node", async (_, _) => { await end.Task; return null; })], 1, null);
        var maintenances = services.GetRequiredService<MaintenanceRegistry>();
        maintenances.Register(_Test.Id, node, job.Id);
        maintenances.NoteScheduledStop(job.Id);

        var (status, _, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, node) + "/power-on");
        var open = maintenances.Active(_Test.Id, node);
        end.SetResult();
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(services.GetRequiredService<IJobRunner>().Get(job.Id) is null or { IsFinished: true }));

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), raw);
            Assert.That(open, Is.Not.Null);
        });
    }

    [Test]
    public async Task PowerCycle_WhenTheNodeStillAnswersProxmox_ShouldRefuseBeforeTouchingTheCardAndAuditIt()
    {
        var inventory = _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        var datacenter = await inventory.GetDatacenterAsync(_Test.Id, CancellationToken.None);
        var node = (await inventory.GetNodesAsync(datacenter, CancellationToken.None)).First(n => n.Online).Name;
        await SaveAsync(_Test, node);
        var (_, read, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(_Test, node));
        var (status, _, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, node) + "/power-cycle");
        var audit = await AuditAsync(AuditActions.NodePowerCycle, _Test);

        Assert.Multiple(() =>
        {
            Assert.That(read.Data!.ProxmoxOnline, Is.True, "en ligne : pas de redémarrage forcé proposé");
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain(node));
            Assert.That(Bmcs.Get(node).Actions, Has.None.Contains("PowerCycle").And.None.Contains("ForceRestart"));
            Assert.That(audit, Has.Some.Property(nameof(AuditEntryDto.Success)).False);
        });
    }

    [Test]
    public async Task Events_WhenRedfishOrIpmiCard_ShouldReadTheLatestEntriesNewestFirstWithoutChangingAnything()
    {
        await SaveAsync(_Test, "pve-node-04");
        var (redfish, redfishEvents, redfishRaw) = await SendAsync<IReadOnlyList<HardwareEventDto>>(HttpMethod.Get, Path(_Test, "pve-node-04") + "/events");
        var (saved, _, savedRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, "pve-node-03") + "/card", IpmiCard("pve-node-03"));
        var (ipmi, ipmiEvents, ipmiRaw) = await SendAsync<IReadOnlyList<HardwareEventDto>>(HttpMethod.Get, Path(_Test, "pve-node-03") + "/events");

        Assert.Multiple(() =>
        {
            Assert.That(redfish, Is.EqualTo(HttpStatusCode.OK), redfishRaw);
            Assert.That(redfishEvents.Data!, Has.Count.EqualTo(4));
            Assert.That(redfishEvents.Data![0].Text, Does.Contain("memory"));
            Assert.That(saved, Is.EqualTo(HttpStatusCode.OK), savedRaw);
            Assert.That(ipmi, Is.EqualTo(HttpStatusCode.OK), ipmiRaw);
            Assert.That(ipmiEvents.Data!.Select(e => e.Text), Is.EqualTo(new[]
            {
                "Memory #0x08: Correctable ECC", "Temperature #0x30: Upper Non-critical going high", "System Boot Initiated #0x02: Initiated by power up",
                "Power Unit #0x01: AC lost"
            }));
            Assert.That(Ipmis.Get("pve-node-03").Actions, Is.Empty);
        });
    }

    [Test]
    public async Task PowerOn_WhenProductionNotArmed_ShouldRefuseBeforeTouchingTheCard()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        await SeedCardAsync(production, "pve-node-08");
        var bmc = Bmcs.Get("pve-node-08");
        lock (bmc.Lock)
            bmc.PowerState = "Off";
        var (status, _, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(production, "pve-node-08") + "/power-on");
        var (update, _, _) = await SendAsync<JobDto>(HttpMethod.Post, Path(production, "pve-node-08") + "/firmware-update", new FirmwareUpdateRequest());
        var audit = await AuditAsync(AuditActions.NodePowerOn, production);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), raw);
        Assert.That(update, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(bmc.PowerState, Is.EqualTo("Off"));
        Assert.That(bmc.Actions, Is.Empty);
        Assert.That(audit, Has.Some.Property(nameof(AuditEntryDto.Success)).False);
    }

    [Test]
    public async Task UpdateFirmware_WhenOutdated_ShouldUpdateOneByOneThenRestartTheHost()
    {
        await SaveAsync(_Test, "pve-node-09");
        var (status, started, raw) = await SendAsync<JobDto>(HttpMethod.Post, Path(_Test, "pve-node-09") + "/firmware-update", new FirmwareUpdateRequest());
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), raw);
        var (again, _, _) = await SendAsync<JobDto>(HttpMethod.Post, Path(_Test, "pve-node-09") + "/firmware-update", new FirmwareUpdateRequest());
        var job = await WaitAsync(started.Data!.Id);
        var (_, read, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(_Test, "pve-node-09"));
        var bmc = Bmcs.Get("pve-node-09");

        Assert.That(again, Is.EqualTo(HttpStatusCode.Conflict), "déjà en cours");
        Assert.That(job.Steps.Select(s => s.State), Has.All.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
        Assert.That(job.Steps, Has.Count.EqualTo(4));
        Assert.That(read.Data!.Firmwares.Where(f => f.Category is FirmwareCategory.Bios or FirmwareCategory.Controller).Select(f => f.Installed),
            Is.EqualTo(new[] { "2.21.0", "52.30.0" }));
        Assert.That(read.Data!.Outdated, Is.Zero);
        Assert.That(bmc.Actions, Is.EqualTo(new[] { "SimpleUpdate http://depot.test/bios-2.21.0.exe", "SimpleUpdate http://depot.test/perc-52.30.0.exe", "Reset GracefulRestart" }));
        Assert.That(await AuditAsync(AuditActions.NodeFirmwareUpdate, _Test), Has.Some.Property(nameof(AuditEntryDto.Details)).Contains("bios-2.21.0.exe"));
    }

    /// <summary>The host is not cut while an image is being written on it.</summary>
    [Test]
    public async Task PowerOff_WhenAFirmwareUpdateRuns_ShouldRefuseWithoutTouchingTheHost()
    {
        await SaveAsync(_Test, "pve-node-12");
        var (_, started, raw) = await SendAsync<JobDto>(HttpMethod.Post, Path(_Test, "pve-node-12") + "/firmware-update", new FirmwareUpdateRequest());
        Assert.That(started.Data, Is.Not.Null, raw);
        var (off, _, offRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, "pve-node-12") + "/power-off");
        var (cycle, _, cycleRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, "pve-node-12") + "/power-cycle");
        var job = await WaitAsync(started.Data!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(off, Is.EqualTo(HttpStatusCode.Conflict), offRaw);
            Assert.That(cycle, Is.EqualTo(HttpStatusCode.Conflict), cycleRaw);
            Assert.That(offRaw, Does.Contain("mise à jour").IgnoreCase);
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(Bmcs.Get("pve-node-12").Actions.Where(a => a.StartsWith("Reset", StringComparison.Ordinal)), Is.EqualTo(new[] { "Reset GracefulRestart" }));
        });
    }

    [Test]
    public async Task UpdateFirmware_WhenVmsRunOnTheNodeWithoutDrain_ShouldRefuseBeforeAnyUpdate()
    {
        var busy = await BusyNodeAsync();
        // Its own card (firmwares still old, whatever the order of the tests of the class).
        var (_, saved, savedRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, busy) + "/card", Card(busy) with { Address = $"http://bmc.test/{busy}-occupe" });
        var (status, _, raw) = await SendAsync<JobDto>(HttpMethod.Post, Path(_Test, busy) + "/firmware-update", new FirmwareUpdateRequest());
        var audit = await AuditAsync(AuditActions.NodeFirmwareUpdate, _Test);

        Assert.Multiple(() =>
        {
            Assert.That(saved.Data?.RunningGuests, Is.GreaterThan(0), "VM en marche comptées : « Vider puis mettre à jour » proposé ; " + savedRaw);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("Vider puis mettre à jour"));
            Assert.That(Bmcs.Get($"{busy}-occupe").Actions, Is.Empty);
            Assert.That(audit, Has.Some.Matches<AuditEntryDto>(a => a is { Success: false } && (a.Details ?? "").Contains("Vider puis mettre à jour", StringComparison.Ordinal)));
        });
    }

    [Test]
    public async Task UpdateFirmware_WhenVmRunning_ShouldFormatListLikePowerRefusals()
    {
        var busy = await BusyNodeAsync();
        await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, busy) + "/card", Card(busy) with { Address = $"http://bmc.test/{busy}-liste" });
        var (status, _, raw) = await SendAsync<JobDto>(HttpMethod.Post, Path(_Test, busy) + "/firmware-update", new FirmwareUpdateRequest());

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Not.Contain("VM en marche :  "), "un seul espace avant une VM");
            Assert.That(raw, Does.Not.Contain("\\n\\n"), "pas de ligne vide en trop entre les VM");
        });
    }

    [Test]
    public async Task UpdateFirmware_WhenDrainAsked_ShouldEmptyTheNodeUpdateRestartThenBringTheVmsBack()
    {
        var busy = await BusyNodeAsync();
        var moving = (await RunningOnAsync(busy)).Select(g => g.VmId).ToList();
        await SaveAsync(_Test, busy);
        var bmc = Bmcs.Get(busy);
        lock (bmc.Lock)
            bmc.Actions.Clear();

        // Local disks absent from the target: the window offers the destination storage per target node (maintenance preview), never by default.
        var (_, preview, previewRaw) = await SendAsync<MaintenancePreviewDto>(HttpMethod.Post, $"/api/datacenters/{_Test.Id}/maintenance/{busy}/preview",
            new MaintenanceRequest { Operations = MaintenanceOperations.All, Reboot = MaintenanceRebootMode.Always });
        Assert.That(preview.Data?.ArrivalChoices, Is.Not.Empty, previewRaw);
        var arrivals = preview.Data!.ArrivalChoices.ToDictionary(c => c.Node, c => c.Storages[0].Storage, StringComparer.Ordinal);

        var (status, started, raw) = await SendAsync<JobDto>(HttpMethod.Post, Path(_Test, busy) + "/firmware-update",
            new FirmwareUpdateRequest { Drain = true, ArrivalStorages = arrivals });
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), raw);
        var (_, during, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(_Test, busy));
        var job = await WaitAsync(started.Data!.Id, seconds: 150, resolveManualSteps: true);
        var back = (await RunningOnAsync(busy)).Select(g => g.VmId).ToList();
        var (_, read, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(_Test, busy));

        Assert.Multiple(() =>
        {
            Assert.That(job.Title, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Hardware_Drain_Title, busy)));
            Assert.That(job.Tool, Is.EqualTo(ToolIds.Maintenance), "la Maintenance existante vide et ramène");
            Assert.That(job.OperationNumber, Does.StartWith("2397"), "vider le nœud est une maintenance, signée comme telle");
            Assert.That(job.State, Is.Not.EqualTo(JobState.Error), string.Join(" | ", job.Steps.Where(s => s.State == JobState.Error).Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Steps.Where(s => s.State == JobState.Error), Is.Empty);
            Assert.That(job.Phases.Select(p => p.Label), Is.EqualTo(new[]
            {
                Messages.Maintenance_Op_Checks, Messages.Maintenance_Op_Prepare, Messages.Maintenance_Op_Evacuate, Messages.Maintenance_Op_HaMaintenance,
                Messages.Maintenance_Op_Update, Messages.Maintenance_Op_Reboot, Messages.Maintenance_Op_Control, Messages.Maintenance_Op_HaExit,
                Messages.Maintenance_Op_Return
            }));
            Assert.That(during.Data!.ActiveJobId, Is.EqualTo(started.Data!.Id), "« Voir la mise à jour en cours » pendant la maintenance");
            Assert.That(bmc.Actions, Is.EqualTo(new[] { "SimpleUpdate http://depot.test/bios-2.21.0.exe", "SimpleUpdate http://depot.test/perc-52.30.0.exe", "Reset GracefulRestart" }),
                "un firmware à la fois, puis le redémarrage par la carte");
            Assert.That(read.Data!.Outdated, Is.Zero);
            Assert.That(back, Is.SupersetOf(moving), "VM ramenées sur leur nœud");
        });
    }

    [Test]
    public async Task Ipmi_WhenCardSaved_ShouldReadThePowerThenStopAndStartTheHost()
    {
        const string node = "pve-node-10";
        var (saveStatus, saved, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, node) + "/card", IpmiCard(node));
        Assert.That(saveStatus, Is.EqualTo(HttpStatusCode.OK), raw);
        var (offStatus, stopping, offRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, node) + "/power-off");
        var (_, off, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(_Test, node));
        var (onStatus, started, onRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, node) + "/power-on");
        var (update, _, updateRaw) = await SendAsync<JobDto>(HttpMethod.Post, Path(_Test, node) + "/firmware-update", new FirmwareUpdateRequest());
        var shutdowns = await AuditAsync(AuditActions.NodeShutdown, _Test);

        Assert.Multiple(() =>
        {
            var hardware = saved.Data!;
            Assert.That(hardware.Read, Is.True, hardware.Error);
            Assert.That((hardware.Power, hardware.CanPowerOff, hardware.CanPowerOn), Is.EqualTo((HostPowerState.On, true, false)));
            Assert.That(hardware.Firmwares, Is.Empty, "pas de firmwares en IPMI");
            Assert.That(raw, Does.Not.Contain(IpmiPassword));
            Assert.That(offStatus, Is.EqualTo(HttpStatusCode.OK), offRaw);
            Assert.That(stopping.Data!.Power, Is.EqualTo(HostPowerState.Off));
            Assert.That((off.Data!.Power, off.Data.CanPowerOn), Is.EqualTo((HostPowerState.Off, true)));
            Assert.That(onStatus, Is.EqualTo(HttpStatusCode.OK), onRaw);
            Assert.That(started.Data!.Power, Is.EqualTo(HostPowerState.On));
            Assert.That(Ipmis.Get(node).Actions, Is.EqualTo(new[] { "soft", "power up" }), "arrêt propre (ACPI), puis démarrage");
            Assert.That(update, Is.EqualTo(HttpStatusCode.Conflict), updateRaw);
            Assert.That(updateRaw, Does.Contain("IPMI"));
            Assert.That(shutdowns, Has.Some.Matches<AuditEntryDto>(a => a is { Success: true } && (a.Details ?? "").Contains("soft", StringComparison.Ordinal)));
        });
    }

    [Test]
    public async Task Ipmi_WhenPasswordRefused_ShouldSayItWithoutFailing()
    {
        var (status, read, raw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, "pve-node-11") + "/card", IpmiCard("pve-node-11", "mauvais"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), raw);
        Assert.That(read.Data!.Read, Is.False);
        Assert.That(read.Data.Error, Does.Contain("refusé").And.Not.Contain("mauvais"));
    }

    [Test]
    public async Task PowerOff_WhenVmsRunOrProductionNotArmed_ShouldRefuseBeforeTouchingTheCard()
    {
        var busy = await BusyNodeAsync();
        var (busyStatus, _, busyRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(_Test, busy) + "/card", IpmiCard(busy));
        Assert.That(busyStatus, Is.EqualTo(HttpStatusCode.OK), busyRaw);
        var (running, _, runningRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(_Test, busy) + "/power-off");
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        await SeedCardAsync(production, "pve-node-12");
        var (locked, _, lockedRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Post, Path(production, "pve-node-12") + "/power-off");
        var audit = await AuditAsync(AuditActions.NodeShutdown, production);

        Assert.Multiple(() =>
        {
            Assert.That(running, Is.EqualTo(HttpStatusCode.Conflict), runningRaw);
            Assert.That(runningRaw, Does.Contain("Videz-le d'abord"));
            Assert.That(Ipmis.Get(busy).Actions, Is.Empty);
            Assert.That(locked, Is.EqualTo(HttpStatusCode.Forbidden), lockedRaw);
            Assert.That(Ipmis.Get("pve-node-12").Actions, Is.Empty);
            Assert.That(audit, Has.Some.Property(nameof(AuditEntryDto.Success)).False);
        });
    }

    [Test]
    public async Task Get_WhenDatacenterUnknown_ShouldBeNotFound()
    {
        var (status, _, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, "/api/datacenters/inconnu/nodes/pve-node-01/hardware");

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task SaveCard_WhenProductionNotArmed_ShouldRefuseAndKeepNoCard()
    {
        // The address of the card sets where the card password goes on the next "Power on": an armed action like the other writes of a production
        // datacenter.
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        var (refused, _, refusedRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(production, "pve-node-13") + "/card", Card("pve-node-13"));
        var (before, read, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(production, "pve-node-13"));
        await _Client.ArmAsync(production.Id);
        var (armed, _, armedRaw) = await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(production, "pve-node-13") + "/card", Card("pve-node-13"));

        Assert.Multiple(() =>
        {
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Forbidden), refusedRaw);
            Assert.That(before, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(read.Data!.Card, Is.Null, "rien n'est enregistré sans armement");
            Assert.That(armed, Is.EqualTo(HttpStatusCode.OK), armedRaw);
        });
    }

    [Test]
    public async Task DeleteCard_WhenProductionNotArmed_ShouldRefuseAndKeepTheCard()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(production.Id);
        await SendAsync<NodeHardwareDto>(HttpMethod.Put, Path(production, "pve-node-13") + "/card", Card("pve-node-13"));
        using (await _Client.DeleteAsync($"/api/datacenters/{production.Id}/arming"))
        {
        }

        using var refused = await _Client.DeleteAsync(Path(production, "pve-node-13") + "/card");
        var (_, read, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(production, "pve-node-13"));
        await _Client.ArmAsync(production.Id);
        using var armed = await _Client.DeleteAsync(Path(production, "pve-node-13") + "/card");
        var (_, after, _) = await SendAsync<NodeHardwareDto>(HttpMethod.Get, Path(production, "pve-node-13"));

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(read.Data!.Card, Is.Not.Null, "la carte reste sans armement");
            Assert.That(armed.IsSuccessStatusCode, Is.True);
            Assert.That(after.Data!.Card, Is.Null);
        });
    }

    [Test]
    public async Task SavePbsCard_WhenProductionNotArmed_ShouldRefuseAndKeepNoCard()
    {
        var create = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS carte " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Production), ApiFactory.Json);
        var id = (await create.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!.Id;
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = "http://bmc.test/pbs", Username = "root", Password = Password };
        var refused = await _Client.PutAsJsonAsync($"/api/pbs/{id}/mute/card", card, ApiFactory.Json);
        var state = (await _Client.GetFromJsonAsync<ApiResponse<PbsMuteDto>>($"/api/pbs/{id}/mute", ApiFactory.Json))!.Data!;
        await _Client.ArmPbsAsync(id);
        var armed = await _Client.PutAsJsonAsync($"/api/pbs/{id}/mute/card", card, ApiFactory.Json);
        var (refusedRaw, armedRaw) = (await refused.Content.ReadAsStringAsync(), await armed.Content.ReadAsStringAsync());

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), refusedRaw);
            Assert.That(state.Card, Is.Null, "rien n'est enregistré sans armement");
            Assert.That(armed.StatusCode, Is.EqualTo(HttpStatusCode.OK), armedRaw);
        });
    }

    /// <summary>The card of a node or of a PBS is only kept here: the core asks for the signature of that action, on that server.</summary>
    [Test]
    public async Task SaveCard_WhenAnotherActionIsSigned_ShouldRefuseAndKeepNoCard()
    {
        async Task<string> PbsAsync()
        {
            var create = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS carte " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Production), ApiFactory.Json);
            return (await create.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!.Id;
        }

        var (node, pbs, otherPbs) = (await ApiFactory.CreateDatacenterAsync(_Client), await PbsAsync(), await PbsAsync());
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        try
        {
            async Task<HttpStatusCode> SaveAsync(string id, string signedOn, PasskeyPlan plan)
            {
                await ProductionPasskeyTestSetup.SignAsync(_Client, signedOn, plan);
                using var saved = id == node.Id
                    ? await _Client.PutAsJsonAsync(Path(node, "pve-node-13") + "/card", Card("pve-node-13"), ApiFactory.Json)
                    : await _Client.PutAsJsonAsync($"/api/pbs/{id}/mute/card", Card("pbs"), ApiFactory.Json);
                return saved.StatusCode;
            }

            var card = PasskeyPlan.ForAudit(AuditActions.PbsManagementCard, kind: EndpointKind.Pbs);
            var refused = new[]
            {
                await SaveAsync(node.Id, node.Id, PasskeyPlan.ForAudit(AuditActions.CephPool)),
                await SaveAsync(pbs, pbs, PasskeyPlan.ForAudit(AuditActions.PbsRemote, kind: EndpointKind.Pbs)),
                await SaveAsync(pbs, otherPbs, card)
            };
            var accepted = new[] { await SaveAsync(node.Id, node.Id, PasskeyPlan.ForNodeHardware(false)), await SaveAsync(pbs, pbs, card) };

            Assert.Multiple(() =>
            {
                Assert.That(refused, Is.All.EqualTo(HttpStatusCode.Forbidden), "pool Ceph, remote PBS, carte d'un autre PBS");
                Assert.That(accepted, Is.All.EqualTo(HttpStatusCode.OK), "ce que la fenêtre fait signer");
            });
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }
}
