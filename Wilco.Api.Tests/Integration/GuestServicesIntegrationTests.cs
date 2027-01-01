using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.TestHost;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     VM services end to end against the fake Proxmox (SSH key played by it, Wilco:SimulatedNodeShell): "listen" run through the
///     key on the reached nodes, listening ports described, reason kept for an unreadable VM or an unreached node, progress reset to zero.
/// </summary>
[TestFixture]
public sealed class GuestServicesIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task RefreshAll_WhenOneNodeIsJoined_ShouldReadItsGuestsAndGiveTheReasonForTheOthers()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var join = await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null);
        Assert.That((await join.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json))!.Data!.Success, Is.True);

        var services = _Factory.Services.GetRequiredService<IGuestServicesService>();
        await services.RefreshAllAsync(onlyNew: false, CancellationToken.None);

        var running = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!.Guests
            .Where(g => g is { IsRunning: true, IsTemplate: false }).ToList();
        var read = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterServicesDto>>($"/api/datacenters/{dc.Id}/services", ApiFactory.Json))!.Data!.Guests
            .ToDictionary(g => g.VmId);
        var joined = running.Where(g => g.Node == "pve-node-01").ToList();
        var others = running.Where(g => g.Node != "pve-node-01").ToList();
        Assert.Multiple(() =>
        {
            Assert.That(read.Keys, Is.EquivalentTo(running.Select(g => g.VmId)), "chaque VM en marche est lue");
            Assert.That(joined.Where(g => read[g.VmId].Error is null).SelectMany(g => read[g.VmId].Services), Is.Not.Empty);
            Assert.That(joined.SelectMany(g => read[g.VmId].Services).Select(s => s.Port), Has.None.EqualTo(53), "écoute de bouclage cachée");
            Assert.That(others.Select(g => read[g.VmId].Error),
                Is.EqualTo(others.Select(g => string.Format(CultureInfo.CurrentCulture, Messages.NodeSsh_NotJoined, g.Node))), "jamais de premier contact");
            Assert.That(services.Progress is { Running: false } p && p.Done == p.Total && p.Total == running.Count, Is.True);
        });
    }

    [Test]
    public async Task RefreshAll_ShouldNameServicesByProgramFlagOpenDatabasesAndReadTheSystem()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-03", null);

        var services = _Factory.Services.GetRequiredService<IGuestServicesService>();
        await services.RefreshAllAsync(onlyNew: false, CancellationToken.None);
        await services.RefreshAllAsync(onlyNew: false, CancellationToken.None);

        // 102 runs on pve-node-03: PostgreSQL open to the whole network (0.0.0.0:5432), SSH, system read through the agent.
        var all = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterServicesDto>>($"/api/datacenters/{dc.Id}/services", ApiFactory.Json))!.Data!.Guests;
        var vm = all.Single(g => g.VmId == 102);
        var postgres = vm.Services.Single(s => s.Port == 5432);
        var containers = all.Where(g => g.Type == GuestType.Lxc && g.Error is null).ToList();
        Assert.Multiple(() =>
        {
            Assert.That((postgres.Name, postgres.Family, postgres.Review), Is.EqualTo(("PostgreSQL", GuestServiceFamily.Data, true)));
            Assert.That(vm.Services.Single(s => s.Port == 22).Family, Is.EqualTo(GuestServiceFamily.Remote));
            Assert.That(vm.Os, Is.EqualTo("Debian GNU/Linux 12"));
            Assert.That((vm.OsFull, vm.Kernel), Is.EqualTo(("Debian GNU/Linux 12 (bookworm)", "6.1.0-37-amd64")), "version complète et noyau lus par l'agent, sans nouvel appel");
            Assert.That(containers, Is.Not.Empty);
            Assert.That(containers.Select(c => c.Kernel), Has.All.Matches<string?>(k => k is { Length: > 0 }), "conteneur : noyau du nœud");
            Assert.That(containers.Select(c => c.OsFull), Has.All.Matches<string?>(k => k is { Length: > 0 }), "conteneur : os-release déjà lu");
            Assert.That(vm.Services.Any(s => s.New), Is.False, "une seconde lecture sans changement : rien de nouveau");
        });
    }

    [Test]
    public async Task RefreshAll_WhenTheNetworkWasNeverRead_ShouldAskEachVmItsAddressAndGiveTheWebLinks()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        var services = _Factory.Services.GetRequiredService<IGuestServicesService>();
        var network = _Factory.Services.GetRequiredService<INetworkService>();
        async Task<IReadOnlyList<GuestServicesDto>> ReadAsync()
        {
            await services.RefreshAllAsync(onlyNew: true, CancellationToken.None);
            return (await _Client.GetFromJsonAsync<ApiResponse<DatacenterServicesDto>>($"/api/datacenters/{dc.Id}/services", ApiFactory.Json))!.Data!.Guests;
        }

        static List<int> Dead(IEnumerable<GuestServicesDto> guests) =>
            [.. guests.Where(g => g.Services.Any(s => s is { Kind: GuestServiceKind.Web, Internal: false, Url: null })).Select(g => g.VmId)];

        Assert.That(network.LatestGuestIps(dc.Id), Is.Empty, "datacenter just added: the Network report has not read it yet");
        var first = await ReadAsync();
        await network.RefreshAllAsync(CancellationToken.None);
        var known = network.LatestGuestIps(dc.Id).Where(g => GuestServiceRules.ServiceAddress(g.Ips) is not null).Select(g => g.VmId).ToHashSet();
        var again = await ReadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(first.Where(g => known.Contains(g.VmId)).SelectMany(g => g.Services).Where(s => s.Url is not null), Is.Not.Empty);
            Assert.That(Dead(first).Where(known.Contains), Is.Empty, "every web service has its link from the first reading");
            Assert.That(again.Select(g => (g.VmId, g.ReadAt)), Is.EquivalentTo(first.Select(g => (g.VmId, g.ReadAt))), "same addresses in the Network report: nobody is read again");
        });
    }

    [Test]
    public async Task RefreshAll_WhenAVmWasReadByHandAfterItsAddressChanged_ShouldKeepTheNewLinkUntilTheNetworkReport()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        var services = _Factory.Services.GetRequiredService<IGuestServicesService>();
        var network = _Factory.Services.GetRequiredService<INetworkService>();
        async Task<GuestServicesDto> NextMinuteAsync(int vmId)
        {
            await services.RefreshAllAsync(onlyNew: true, CancellationToken.None);
            return services.GetGuest(dc.Id, vmId)!;
        }

        const string address = "10.99.99.9";
        await network.RefreshAllAsync(CancellationToken.None);
        var before = await NextMinuteAsync(104);
        _Factory.FakePveState.Guest(before.Node, "qemu", 104).Config["ipconfig0"] = $"ip={address}/24";

        var byHand = await services.RefreshGuestAsync(dc.Id, 104, CancellationToken.None);
        var nextMinute = await NextMinuteAsync(104);
        await network.RefreshAllAsync(CancellationToken.None);
        var afterTheReport = await NextMinuteAsync(104);

        Assert.Multiple(() =>
        {
            Assert.That(before.Address, Is.Not.Empty.And.Not.EqualTo(address));
            Assert.That(byHand.Address, Is.EqualTo(address));
            Assert.That(nextMinute.Address, Is.EqualTo(address), "the Network report, read before the VM, still has the old address");
            Assert.That(nextMinute.Services.Where(s => s.Url is not null).Select(s => s.Url), Is.Not.Empty.And.All.Contains(address));
            Assert.That(afterTheReport.ReadAt, Is.EqualTo(nextMinute.ReadAt), "same address in the new report: not read again");
        });
    }

    [Test]
    public async Task RefreshGuest_WhenOneVmIsReadAgain_ShouldUpdateOnlyItsRowAndListTheStoppedGuests()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-03", null);
        var services = _Factory.Services.GetRequiredService<IGuestServicesService>();
        await services.RefreshAllAsync(onlyNew: false, CancellationToken.None);

        // Reading view: "Read again" on a VM goes through the API endpoint of the page (strict, read-only) and changes its row only.
        var before = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterServicesDto>>($"/api/datacenters/{dc.Id}/services", ApiFactory.Json))!.Data!;
        var other = before.Guests.First(g => g.VmId != 102);
        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/guests/102/services/refresh", null);
        var fresh = (await response.Content.ReadFromJsonAsync<ApiResponse<GuestServicesDto>>(ApiFactory.Json))!.Data!;
        var after = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterServicesDto>>($"/api/datacenters/{dc.Id}/services", ApiFactory.Json))!.Data!;

        var inventory = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!.Guests;
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((fresh.VmId, fresh.Type, fresh.Error), Is.EqualTo((102, GuestType.Qemu, (string?)null)));
            Assert.That(after.Guests.Single(g => g.VmId == 102).ReadAt, Is.EqualTo(fresh.ReadAt), "la ligne relue montre la nouvelle lecture");
            Assert.That(after.Guests.Single(g => g.VmId == other.VmId).ReadAt, Is.EqualTo(other.ReadAt), "les autres lignes ne bougent pas");
            Assert.That(after.Guests.Select(g => g.Type), Has.All.Matches<GuestType>(t => Enum.IsDefined(t)));
            Assert.That(after.Stopped.Select(g => g.VmId),
                Is.EquivalentTo(inventory.Where(g => g is { IsStopped: true, IsTemplate: false }).Select(g => g.VmId)), "arrêtées : lignes de la vue Lecture, sans lecture");
            Assert.That(after.Stopped.Select(g => g.VmId).Intersect(after.Guests.Select(g => g.VmId)), Is.Empty);
        });
    }

    [Test]
    public async Task Detect_WhenLaunchedByHand_ShouldRunTheBackgroundPassAsAJob()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-03", null);
        var services = _Factory.Services.GetRequiredService<IGuestServicesService>();
        var detection = _Factory.Services.GetRequiredService<IServicesDetectionService>();
        Assert.That(detection.Blocked, Is.Null, "rien ne tourne");

        // "Run the detection": the background pass (the 24 h one) starts right away, as a job.
        var response = await _Client.PostAsync("/api/services/detect", null);
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<ServicesDetectStartDto>>(ApiFactory.Json))!.Data!;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (detection.Blocked is not null && DateTime.UtcNow < deadline)
            await Task.Delay(100);

        var read = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterServicesDto>>($"/api/datacenters/{dc.Id}/services", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(started.JobId, Is.Not.Empty, "le n° du job est rendu");
            Assert.That(read.Guests, Is.Not.Empty, "chaque VM en marche a été lue par la passe");
            Assert.That(services.Progress, Is.Not.Null.And.Property(nameof(ServicesProgressDto.Running)).False);
        });
    }

    [Test]
    public async Task Links_WhenNodesAreRead_ShouldNameVmsDatabasesAndDockerProject()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);

        // As at startup: the Network report gives the VM addresses, then the services are read.
        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        await _Factory.Services.GetRequiredService<IWilcoAddress>().RefreshAsync(CancellationToken.None);

        var links = (await _Client.GetFromJsonAsync<ApiResponse<LinksDto>>("/api/service-links", ApiFactory.Json))!.Data!;
        var vm102 = (await _Client.GetFromJsonAsync<ApiResponse<LinksDto>>($"/api/datacenters/{dc.Id}/guests/102/service-links", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(links.Links, Is.Not.Empty);
            Assert.That(links.Links.Where(l => l.From.Kind == LinkEndKind.Vm && l.To.Kind == LinkEndKind.Vm), Is.Not.Empty, "deux VM reliées et nommées");
            Assert.That(vm102.Links.Where(l => l.To.VmId == 102 && l.Port == 5432).Select(l => l.Database), Has.All.EqualTo("crm"));
            Assert.That(vm102.Links.All(l => l.From.VmId == 102 || l.To.VmId == 102), Is.True, "seuls les liens de la VM");
            Assert.That(links.Sources.Select(s => s.Kind), Does.Contain(LinkSource.Vm));
            Assert.That(links.Links.Select(l => l.From).Where(e => e.IsWilco).Select(e => (e.Name, e.Address)).Distinct(),
                Is.EqualTo(new[] { ("wilco", Wilco.FakePve.FakePveState.WilcoAddress) }), "adresse de wilco lue par la clé, sans saisie");
        });
    }

    [Test]
    public async Task LinkRepository_WhenAnExpiredLinkIsSeenAgain_ShouldRecreateItWithoutFailing()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var repository = _Factory.Services.GetRequiredService<Wilco.Api.Data.IGuestLinkRepository>();
        var link = new global::Entities.Services.LinkObservation("10.99.0.1", "", "10.99.0.2", "", 5432, LinkSource.Vm, Database: "crm");
        var now = DateTimeOffset.UtcNow;

        await repository.RecordAsync([link], now.AddDays(-10), TimeSpan.FromDays(7), CancellationToken.None);
        await repository.RecordAsync([link, link with { Port = 6379 }], now, TimeSpan.FromDays(7), CancellationToken.None);
        await repository.RecordAsync([link], now.AddMinutes(1), TimeSpan.FromDays(7), CancellationToken.None);

        var kept = (await repository.GetAsync(now.AddDays(-1), CancellationToken.None)).Where(l => l.Link.FromAddress == "10.99.0.1").ToList();
        Assert.Multiple(() =>
        {
            Assert.That(kept.Select(l => l.Link.Port), Is.EquivalentTo(new[] { 5432, 6379 }), "un lien par port, l'expiré recréé");
            Assert.That(kept.Single(l => l.Link.Port == 5432).Link.Database, Is.EqualTo("crm"));
        });
    }
    [Test]
    public async Task PortRepository_WhenAPortStopsListening_ShouldNoteTheReadThatSawItGoneUntilItComesBack()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var repository = _Factory.Services.GetRequiredService<Wilco.Api.Data.IGuestServicePortRepository>();
        var now = DateTimeOffset.UtcNow;

        await repository.RecordAsync(dc.Id, 9001, [(80, "nginx"), (22, "SSH")], now.AddDays(-20), CancellationToken.None);
        var gone = await repository.RecordAsync(dc.Id, 9001, [(22, "SSH")], now.AddDays(-10), CancellationToken.None);
        var later = await repository.RecordAsync(dc.Id, 9001, [(22, "SSH")], now, CancellationToken.None);
        var back = await repository.RecordAsync(dc.Id, 9001, [(22, "SSH"), (80, "nginx")], now.AddMinutes(1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(gone.Single(p => p.Port == 80).GoneAt, Is.EqualTo(now.AddDays(-10)).Within(TimeSpan.FromMilliseconds(1)), "lecture qui l'a vu absent");
            Assert.That(later.Single(p => p.Port == 80).GoneAt, Is.EqualTo(now.AddDays(-10)).Within(TimeSpan.FromMilliseconds(1)),
                "la date d'absence ne bouge pas");
            Assert.That(back.Single(p => p.Port == 80).GoneAt, Is.Null, "revenu : il écoute");
            Assert.That(back.Single(p => p.Port == 80).FirstSeen, Is.EqualTo(now.AddDays(-20)).Within(TimeSpan.FromMilliseconds(1)));
        });
    }

    [Test]
    public async Task PortRepository_WhenAPortWentAwayLongAgo_ShouldKeepItAsGoneWithoutAnyPurge()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var repository = _Factory.Services.GetRequiredService<Wilco.Api.Data.IGuestServicePortRepository>();
        var now = DateTimeOffset.UtcNow;

        await repository.RecordAsync(dc.Id, 9002, [(80, "nginx"), (22, "SSH")], now.AddDays(-400), CancellationToken.None);
        await repository.RecordAsync(dc.Id, 9002, [(22, "SSH")], now.AddDays(-40), CancellationToken.None);
        var today = await repository.RecordAsync(dc.Id, 9002, [(22, "SSH")], now, CancellationToken.None);

        var gone = today.Single(p => p.Port == 80);
        Assert.Multiple(() =>
        {
            Assert.That(gone.GoneAt, Is.EqualTo(now.AddDays(-40)).Within(TimeSpan.FromMilliseconds(1)), "disparu il y a 40 jours : toujours listé");
            Assert.That(gone.FirstSeen, Is.EqualTo(now.AddDays(-400)).Within(TimeSpan.FromMilliseconds(1)), "première lecture d'il y a plus d'un an gardée");
        });
    }

    [Test]
    public async Task GetAll_WhenPeriodIsGiven_ShouldAcceptItEvenFromTheStartOfTimeOrRefuseItWhenReversedOrEndingInTheFuture()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var now = DateTimeOffset.UtcNow;
        string Url(DateTimeOffset from, DateTimeOffset to) =>
            $"/api/services?from={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}&to={Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture))}";

        var month = await _Client.GetAsync(Url(now.AddDays(-30), now));
        var reversed = await _Client.GetAsync(Url(now, now.AddDays(-7)));
        var all = await _Client.GetAsync(Url(DateTimeOffset.UnixEpoch, now));
        var future = await _Client.GetAsync(Url(now, now.AddDays(10)));
        var reason = (await reversed.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!.Error!.Message;

        Assert.Multiple(() =>
        {
            Assert.That(month.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(reversed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(reason, Is.EqualTo(Messages.Jobs_Validation_Period));
            Assert.That(all.StatusCode, Is.EqualTo(HttpStatusCode.OK), "Tous : aucune borne en arrière, l'historique n'est jamais purgé");
            Assert.That(future.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "la fin au plus demain");
        });
    }

    [Test]
    public async Task RefreshAll_WhenOneGuestWritesWithoutEnd_ShouldCutItAndStillReadTheOthersOfItsGroup()
    {
        await using var plain = new ApiFactory();
        await plain.InitializeFakePveAsync();
        FloodingShell? shell = null;
        await using var factory = plain.WithWebHostBuilder(builder => builder.ConfigureTestServices(s =>
            s.AddSingleton<INodeShell>(sp => shell = new FloodingShell(new SimulatedNodeShell(sp.GetRequiredService<IProxmoxClientFactory>())))));
        _Client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-03", null);
        shell!.Guest = 102;

        await factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);

        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterServicesDto>>($"/api/datacenters/{dc.Id}/services", ApiFactory.Json))!.Data!.Guests
            .Where(g => g.Node == "pve-node-03").ToList();
        Assert.Multiple(() =>
        {
            Assert.That(shell.Delivered, Is.LessThan(FloodingShell.Lines), "la commande est coupée, pas lue jusqu'au bout");
            Assert.That(guests.Single(g => g.VmId == 102).Error, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Docker_OutputTooLarge, "pve-node-03", 4)));
            Assert.That(guests.Where(g => g.VmId != 102).Select(g => g.Error), Is.Not.Empty.And.Some.Null, "les autres VM du groupe sont lues");
            Assert.That(guests.Where(g => g.VmId != 102 && g.Error?.Contains("Mo", StringComparison.Ordinal) == true), Is.Empty, "la limite ne touche que la VM en cause");
        });
    }

    /// <summary>Fake nodes, except one VM that prints short lines without end, as root of a container can.</summary>
    private sealed class FloodingShell(INodeShell inner) : INodeShell
    {
        public const int Lines = 1_000_000;

        public int Guest { get; set; }

        /// <summary>Most lines delivered by one command.</summary>
        public int Delivered { get; private set; }

        public async Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            if (Guest > 0 && command.StartsWith("listen ", StringComparison.Ordinal) && command.Contains(Guest.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                for (var i = 1; i <= Lines; i++)
                {
                    await onLines(["LISTEN 0 128 0.0.0.0:22"]);
                    Delivered = Math.Max(Delivered, i);
                }
            }

            return await inner.ExecuteAsync(target, command, onLines, ct);
        }
    }
}
