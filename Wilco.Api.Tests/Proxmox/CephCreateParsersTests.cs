using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Reads of "New CephFS": GET /ceph/mds, /ceph/fs and /ceph/rules in the Proxmox format.</summary>
[TestFixture]
public sealed class CephCreateParsersTests
{
    [Test]
    public void Mds_WhenProxmoxListsServers_ShouldKeepNameHostAndStateAndSkipNameless()
    {
        var data = JsonDocument.Parse("""
            [{"name":"pve-demo1","host":"pve-demo1","addr":"10.0.0.1:6800/1","state":"up:active","rank":0,"standby_replay":0},
             {"name":"pve-demo2","host":"pve-demo2","state":"up:standby"},{"host":"x"},"oops"]
            """).RootElement;
        var mds = CephCreateParsers.Mds(data);
        Assert.Multiple(() =>
        {
            Assert.That(mds.Select(m => (m.Name, m.Host, m.State)), Is.EqualTo(new[] { ("pve-demo1", "pve-demo1", "up:active"), ("pve-demo2", "pve-demo2", "up:standby") }));
            Assert.That(CephCreateParsers.Mds(JsonDocument.Parse("null").RootElement), Is.Empty);
        });
    }

    [Test]
    public void FileSystems_WhenACephFsHasSeveralDataPools_ShouldNameThemAll()
    {
        var data = JsonDocument.Parse("""
            [{"name":"files","data_pool":"a","data_pools":["a","b"],"metadata_pool":"m"},{"name":"old","data_pool":"c","metadata_pool":"n"}]
            """).RootElement;

        Assert.That(CephCreateParsers.FileSystems(data).Select(f => $"{f.Name}: {string.Join(' ', f.Pools)}"), Is.EqualTo(new[] { "files: a b m", "old: c n" }));
    }

    [Test]
    public void Names_WhenProxmoxListsFileSystemsOrRules_ShouldReturnSortedDistinctNames()
    {
        var data = JsonDocument.Parse("""[{"name":"media","data_pool":"media_data"},{"name":"cephfs"},{"name":"cephfs"},{"name":""}]""").RootElement;
        Assert.That(CephCreateParsers.Names(data), Is.EqualTo(new[] { "cephfs", "media" }));
    }
}
