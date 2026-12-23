using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Reused VM number: at the end of a VM's life, what wilco kept for its number in the database and in memory
///     is forgotten (only what was noted before the end), the history and those of the other VMs remain; the system of a deleted container does
///     not carry over to the new VM with the same number (FakePve + PostgreSQL).
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class GuestLivesIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task ForgetGuests_WhenAVmEnds_ShouldForgetItsRowsNotedBeforeAndKeepHistoryAndOtherVms()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (ended, other) = await TwoGuestsAsync(factory, client, dc.Id);
        var now = DateTimeOffset.UtcNow;
        var old = now.AddHours(-2);
        var after = now.AddHours(1);
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            foreach (var vmId in new[] { ended, other })
                AddRows(db, dc.Id, vmId, old, "old");
            // Fixed vulnerability of the old VM: report history, kept.
            db.VulnerabilityFindings.Add(Finding(dc.Id, ended, old, "fixed", fixedAt: old.AddMinutes(30)));
            await db.SaveChangesAsync();
        }

        await factory.Services.GetRequiredService<GuestLives>().EndedAsync(dc.Id, ended);
        // Noted after the end: belongs to the new VM with the number, never forgotten by a deletion task read again later (restart).
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.GuestServicePorts.Add(new GuestServicePortRow { DatacenterId = dc.Id, VmId = ended, Port = 8080, Name = "new", FirstSeen = after, LastSeen = after });
            await db.SaveChangesAsync();
        }

        await factory.Services.GetRequiredService<GuestLives>().EndedAsync(dc.Id, ended);
        var left = await RowsAsync(contexts, dc.Id, ended, other);

        Assert.Multiple(() =>
        {
            Assert.That(left[ended], Is.EqualTo(new[] { "finding fixed", "port 8080" }), "VM finie : seuls l'historique et ce de la VM neuve restent");
            Assert.That(left[other], Has.Count.EqualTo(8), "autre VM : rien d'oublié");
        });
    }

    [Test]
    public async Task RetainGuests_WhenANumberIsAbsentFromTheInventory_ShouldForgetItsRowsButKeepHistory()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (ended, other) = await TwoGuestsAsync(factory, client, dc.Id);
        var at = DateTimeOffset.UtcNow.AddHours(-1);
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            AddRows(db, dc.Id, ended, at, "old");
            AddRows(db, dc.Id, other, at, "old");
            db.VulnerabilityFindings.Add(Finding(dc.Id, ended, at, "fixed", fixedAt: at.AddMinutes(5)));
            await db.SaveChangesAsync();
        }

        var keepers = factory.Services.GetServices<IGuestStateKeeper>().ToList();
        foreach (var keeper in keepers.OfType<GuestRowsKeeper>().Cast<IGuestStateKeeper>().Concat(keepers.OfType<IVulnerabilityService>().Cast<IGuestStateKeeper>()))
            await keeper.RetainGuestsAsync(dc.Id, new HashSet<int> { other }, CancellationToken.None);
        var left = await RowsAsync(contexts, dc.Id, ended, other);

        Assert.Multiple(() =>
        {
            Assert.That(left[ended], Is.EqualTo(new[] { "finding fixed" }), "n° absent : seul l'historique reste");
            Assert.That(left[other], Has.Count.EqualTo(8), "n° présent : rien d'oublié");
        });
    }

    // On API restart, 738 open node vulnerabilities (negative numbers) forgotten as if they were missing VMs.
    [Test]
    public async Task RetainGuests_WhenNodesHaveRows_ShouldKeepThem()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (_, other) = await TwoGuestsAsync(factory, client, dc.Id);
        var node = HostSoftwareRules.NodeKey("pve-demo1");
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            await db.VulnerabilityFindings.Where(r => r.DatacenterId == dc.Id && r.VmId == node).ExecuteDeleteAsync();
            AddRows(db, dc.Id, node, DateTimeOffset.UtcNow.AddHours(-1), "node");
            await db.SaveChangesAsync();
        }

        // Restart: the 1st inventory reading passes the living VMs to all the keepers.
        foreach (var keeper in factory.Services.GetServices<IGuestStateKeeper>().Distinct())
            await keeper.RetainGuestsAsync(dc.Id, new HashSet<int> { other }, CancellationToken.None);
        var left = await RowsAsync(contexts, dc.Id, node);

        Assert.That(left[node], Has.Count.EqualTo(8), "nœud (n° négatif) : jamais pris pour une VM absente, ses failles ouvertes restent");
    }

    // The address of the deleted VM stayed 4 min in the Inventory on the new CT with the same number.
    [Test]
    public async Task GuestIps_WhenTheVmOfANumberEnds_ShouldNotServeTheAddressesReadForTheOldVm()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await GetAsync<GuestAgentTriageDto>(client, $"/api/datacenters/{dc.Id}/guest-agents/triage?refresh=true");
        var before = await GetAsync<List<GuestIpsDto>>(client, $"/api/datacenters/{dc.Id}/guest-ips");
        Assert.That(before, Has.Count.GreaterThanOrEqualTo(2), "faux Proxmox : des VM avec adresses");
        var (ended, other) = (before[0].VmId, before[1].VmId);

        await factory.Services.GetRequiredService<GuestLives>().EndedAsync(dc.Id, ended);
        var after = (await GetAsync<List<GuestIpsDto>>(client, $"/api/datacenters/{dc.Id}/guest-ips")).Select(g => g.VmId).ToList();
        await GetAsync<GuestAgentTriageDto>(client, $"/api/datacenters/{dc.Id}/guest-agents/triage?refresh=true");
        var reread = (await GetAsync<List<GuestIpsDto>>(client, $"/api/datacenters/{dc.Id}/guest-ips")).Select(g => g.VmId).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(after, Does.Not.Contain(ended), "lecture d'avant la fin : adresses de l'ancienne VM, plus servies");
            Assert.That(after, Does.Contain(other), "autre VM : gardée");
            Assert.That(reread, Does.Contain(ended), "lecture suivante : adresses de la VM du n°");
        });
    }

    [Test]
    public async Task Keepers_ShouldIncludeRowsServicesAndVulnerabilities()
    {
        var factory = await _Hosts.GetAsync();
        var keepers = factory.Services.GetServices<IGuestStateKeeper>().Select(k => k.GetType().Name).ToList();

        Assert.That(keepers, Is.SupersetOf(new[]
            { nameof(GuestRowsKeeper), nameof(GuestServicesService), nameof(VulnerabilityService), nameof(FirewallProfileStore), nameof(NetworkService), nameof(GuestOperationsService) }));
    }

    [Test]
    public async Task ForgetGuests_WhenAVmEnds_ShouldForgetTheLastReadOfItsServices()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        Assert.That((await client.PutAsJsonAsync($"/api/settings/{ServicesSettings.Datacenters.Key}", new SettingUpdateRequest { Value = "*" })).IsSuccessStatusCode, Is.True);
        var guests = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests;
        var vm = guests.First(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu });
        var services = factory.Services.GetRequiredService<IGuestServicesService>();
        using (factory.Services.GetRequiredService<IAccessContext>().Unrestricted())
            await services.RefreshGuestAsync(dc.Id, vm.VmId, CancellationToken.None);
        var before = services.GetGuest(dc.Id, vm.VmId);

        await factory.Services.GetRequiredService<GuestLives>().EndedAsync(dc.Id, vm.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.Not.Null, "lecture gardée avant la fin");
            Assert.That(services.GetGuest(dc.Id, vm.VmId), Is.Null, "VM finie : la VM neuve du n° ne montre pas les services de l'ancienne");
        });
    }

    [Test]
    public async Task OsLabel_WhenADeletedContainerNumberIsTakenByANewVm_ShouldBeTheVmsNotTheContainers()
    {
        // "Debian 12 (bookworm)" of a deleted container shown on the new AlmaLinux VM with the same number.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var guests = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests;
        var ct = guests.First(g => g is { Type: GuestType.Lxc, IsTemplate: false });
        var store = factory.Services.GetRequiredService<IGuestSoftwareStore>();
        store.Record(new GuestSoftwareRecord(dc.Id, ct.VmId, ct.Name, "Debian GNU/Linux 12 (bookworm)", GuestSoftwareRead.Empty, [], new HashSet<int>(),
            DateTimeOffset.UtcNow, null, Type: GuestType.Lxc));
        var ctLabel = (await GetAsync<GuestDetailDto>(client, $"/api/datacenters/{dc.Id}/guests/{ct.VmId}")).Summary.OsLabel;

        var fake = factory.FakePveState.Guest(ct.Node, "lxc", ct.VmId);
        fake.Config.Remove("protection");
        fake.Status = "stopped";
        factory.FakePveState.Destroy(fake);
        await UntilAsync(async () => !(await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == ct.VmId));
        factory.FakePveState.CreateVm(ct.Node, ct.VmId, new Dictionary<string, string> { ["name"] = "alma-neuve", ["ostype"] = "l26", ["memory"] = "1024" });
        GuestSummary? vm = null;
        await UntilAsync(async () =>
        {
            vm = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.FirstOrDefault(g => g.VmId == ct.VmId);
            if (vm?.Type != GuestType.Qemu)
                return false;
            vm = (await GetAsync<GuestDetailDto>(client, $"/api/datacenters/{dc.Id}/guests/{ct.VmId}")).Summary;
            return !(vm.OsLabel ?? "").Contains("Debian", StringComparison.Ordinal);
        });
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var kept = await db.GuestOs.AsNoTracking().Where(r => r.DatacenterId == dc.Id && r.VmId == ct.VmId).Select(r => r.Label).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(ctLabel, Does.Contain("Debian 12"), "conteneur lu : son système");
            Assert.That(vm?.Type, Is.EqualTo(GuestType.Qemu), "VM neuve sous le n° du conteneur");
            Assert.That(vm?.OsLabel ?? "", Does.Not.Contain("Debian"), "VM neuve : jamais le système du conteneur supprimé");
            Assert.That(kept, Has.None.Contains("Debian"), "système gardé en base : celui du conteneur oublié");
        });
    }

    /// <summary>
    ///     Two VMs of the fake Proxmox, after the first inventory reading and its forgetting (absent numbers) are over: nothing in the background
    ///     then erases the rows added by the test; their possible leftovers erased.
    /// </summary>
    private static async Task<(int Ended, int Other)> TwoGuestsAsync(ApiFactory factory, HttpClient client, string dc)
    {
        var guests = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc}&refresh=true")).Guests.Select(g => g.VmId).Distinct().Order().ToList();
        await factory.Services.GetRequiredService<GuestLives>().EndedAsync(dc, -1);
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var ids = guests.Take(2).ToList();
        await db.ServerClasses.Where(r => r.DatacenterId == dc && ids.Contains(r.VmId)).ExecuteDeleteAsync();
        await db.GuestOs.Where(r => r.DatacenterId == dc && ids.Contains(r.VmId)).ExecuteDeleteAsync();
        await db.GuestServicePorts.Where(r => r.DatacenterId == dc && ids.Contains(r.VmId)).ExecuteDeleteAsync();
        await db.DockerHosts.Where(r => r.DatacenterId == dc && ids.Contains(r.VmId)).ExecuteDeleteAsync();
        return (ids[0], ids[1]);
    }

    private static void AddRows(WilcoDbContext db, string dc, int vmId, DateTimeOffset at, string tag)
    {
        db.ServerClasses.Add(new ServerClassRow { DatacenterId = dc, VmId = vmId, Environment = 1, Role = 2, UpdatedAt = at, UpdatedBy = "test" });
        db.VulnerabilityFindings.Add(Finding(dc, vmId, at, tag));
        db.VulnerabilityWaits.Add(new VulnerabilityWaitRow { DatacenterId = dc, VmId = vmId, VulnerabilityId = "CVE-2026-1", Package = "openssl", Since = at });
        db.GuestServicePorts.Add(new GuestServicePortRow { DatacenterId = dc, VmId = vmId, Port = 22, Name = tag, FirstSeen = at, LastSeen = at });
        db.DockerHosts.Add(new DockerHostRow { DatacenterId = dc, VmId = vmId, Address = "10.0.0.9", User = "docker", StacksDir = "/srv", CreatedAt = at });
        db.DockerComposes.Add(new DockerComposeRow
            { DatacenterId = dc, VmId = vmId, Stack = "web", ComposeFile = "compose.yaml", Compose = "services: {}", Hash = "00", AppliedAt = at });
        db.DockerPreviousImages.Add(new DockerPreviousImageRow { DatacenterId = dc, VmId = vmId, Stack = "web", Service = "app", ImageId = "sha256:1", SavedAt = at });
        db.GuestOs.Add(new GuestOsRow { DatacenterId = dc, VmId = vmId, Label = "Debian 12 (bookworm)", ReadAt = at });
    }

    private static VulnerabilityFindingRow Finding(string dc, int vmId, DateTimeOffset at, string tag, DateTimeOffset? fixedAt = null) => new()
    {
        DatacenterId = dc, VmId = vmId, GuestName = tag, VulnerabilityId = $"CVE-{tag}", Package = "openssl", FirstSeen = at, LastSeen = at, FixedAt = fixedAt
    };

    /// <summary>Remaining rows per number (one label per table).</summary>
    private static async Task<Dictionary<int, List<string>>> RowsAsync(IDbContextFactory<WilcoDbContext> contexts, string dc, params int[] vmIds)
    {
        var left = new Dictionary<int, List<string>>();
        foreach (var vmId in vmIds)
        {
            await using var db = await contexts.CreateDbContextAsync();
            var rows = new List<string>();
            rows.AddRange((await db.ServerClasses.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(_ => "class"));
            rows.AddRange((await db.VulnerabilityFindings.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(r => $"finding {r.GuestName}"));
            rows.AddRange((await db.VulnerabilityWaits.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(_ => "wait"));
            rows.AddRange((await db.GuestServicePorts.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(r => $"port {r.Port}"));
            rows.AddRange((await db.DockerHosts.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(_ => "docker host"));
            rows.AddRange((await db.DockerComposes.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(_ => "compose"));
            rows.AddRange((await db.DockerPreviousImages.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(_ => "image"));
            rows.AddRange((await db.GuestOs.Where(r => r.DatacenterId == dc && r.VmId == vmId).ToListAsync()).Select(_ => "os"));
            left[vmId] = [.. rows.Order(StringComparer.Ordinal)];
        }

        return left;
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await done() && DateTime.UtcNow < deadline)
            await Task.Delay(200);
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
