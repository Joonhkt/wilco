using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health, disk actions by the API on the fake Proxmox: degraded ZFS pool (faulty disk named,
///     replaced by a large enough free disk), worn disk (attributes, "Prepare the replacement" takes its pool offline); refusal without
///     arming, refusal of a choice the diagnosis does not offer.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class DiskGesturesIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task ZfsReplace_WhenArmedWithAFreeDiskLargeEnough_ShouldReplaceTheFaultedDiskAndRefuseOtherwise()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync();
        factory.FakePveState.SpareDisks = true;
        using var client = factory.CreateClient();
        var dc = await ReadyAsync(client, "pve-node-01");
        var url = $"/api/health/fix/disk-zfs/pve-node-01/zfs-fast?target={dc.Id}";
        var fix = await GetAsync<HealthFixDto>(client, url);
        var zfs = fix.Zfs!;
        var big = zfs.Spares.Single(s => s.Name == "sdg");
        var small = zfs.Spares.Single(s => s.Name == "sdh");

        var locked = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = fix.Shown }, ApiFactory.Json);
        await client.ArmAsync(dc.Id);
        var tooSmall = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = DiskFixRules.Replace(small.Path!) }, ApiFactory.Json);
        var done = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = fix.Shown }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(zfs.Faulted, Does.StartWith("ata-").And.Contain("SDF"), fix.Blocker ?? fix.Cause);
            Assert.That(fix.Cause, Does.Contain(zfs.Faulted));
            Assert.That(big.Refusal, Is.Null);
            Assert.That(small.Refusal, Is.Not.Null, "plus petit que le disque à remplacer");
            Assert.That(fix.Shown, Is.EqualTo(DiskFixRules.Replace(big.Path!)));
            Assert.That(fix.Deletion, Is.True, "le disque neuf est effacé : nom à retaper");
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(tooSmall.IsSuccessStatusCode, Is.False, "disque trop petit : jamais lancé");
            Assert.That(done.IsSuccessStatusCode, Is.True, done.Content.ReadAsStringAsync().Result);
            Assert.That(factory.FakePveState.HealthCommands, Is.EqualTo(new[] { $"zpool-replace zfs-fast,{zfs.Faulted},{big.Path}" }));
        });
    }

    [Test]
    public async Task PrepareReplacement_WhenArmedOnAWornZfsDisk_ShouldShowItsAttributesAndTakeItOffline()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync();
        factory.FakePveState.WornDisk = "pve-node-02/dev/sdb";
        using var client = factory.CreateClient();
        var dc = await ReadyAsync(client, "pve-node-02");
        var url = $"/api/health/fix/disk-wearout/pve-node-02//dev/sdb?target={dc.Id}";
        var fix = await GetAsync<HealthFixDto>(client, url);
        var wear = fix.Wear!;

        var locked = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = DiskFixRules.Prepare }, ApiFactory.Json);
        await client.ArmAsync(dc.Id);
        var done = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = DiskFixRules.Prepare }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(fix.Shown, Is.EqualTo(DiskFixRules.Prepare), fix.Blocker ?? fix.Cause);
            Assert.That(wear.Life, Is.EqualTo(6));
            Assert.That(wear.Reallocated, Is.EqualTo(24));
            Assert.That(wear.Written, Is.GreaterThan(0));
            Assert.That(wear.EndOfLife, Is.Not.Null);
            Assert.That(wear.Steps.Select(s => (s.Kind, s.Name, s.Refusal)), Is.EqualTo(new[] { (DiskFixRules.KindZfs, "rpool", (string?)null) }));
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(done.IsSuccessStatusCode, Is.True, done.Content.ReadAsStringAsync().Result);
            Assert.That(factory.FakePveState.HealthCommands.Single(), Does.StartWith("zpool-offline rpool,ata-").And.EndWith("-part3"));
        });
    }

    /// <summary>Production datacenter, SSH key set and reached on <paramref name="node" />, Health reread.</summary>
    private static async Task<DatacenterDto> ReadyAsync(HttpClient client, string node)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).IsSuccessStatusCode, Is.True);
        Assert.That((await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null)).IsSuccessStatusCode, Is.True);
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        return dc;
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
