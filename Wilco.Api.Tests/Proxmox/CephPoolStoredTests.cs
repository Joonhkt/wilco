using System.Text.Json;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class CephPoolStoredTests
{
    private const long Gb = 1_000_000_000L;

    // Ceph: "stored" = data before replication and compression (what the Proxmox storage counts), "bytes_used" = bytes actually allocated
    // (compression, rounding), %USED = stored / (stored + MAX AVAIL).
    private static PveCephPool Pool(long stored, long allocated, long maxAvailable, bool withStored = true)
    {
        var percent = (stored / (double)(stored + maxAvailable)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var logical = withStored ? ",\"logical_used\":" + stored : "";
        return JsonSerializer.Deserialize<PveCephPool>("{\"pool_name\":\"ceph-test\",\"type\":\"replicated\",\"size\":3,\"bytes_used\":" + allocated
            + ",\"percent_used\":" + percent + ",\"autoscale_status\":{\"raw_used_rate\":3.0" + logical + "}}")!;
    }

    [Test]
    public void Pool_WhenTheDataIsCompressed_ShouldGiveTheSameUsedAndTotalAsTheStorageList()
    {
        // Storage list: 166.4 out of 249.7 GB; allocated bytes 435.7 GB (less than 3 x 166.4: compression).
        var dto = CephOverviewBuilder.Pool(Pool(166_400_000_000L, 435_700_000_000L, 83_300_000_000L), null, null);

        Assert.Multiple(() =>
        {
            Assert.That(CephPoolRules.NetUsed(dto), Is.EqualTo(166_400_000_000L).Within(Gb / 100), "utilisé = stored");
            Assert.That(CephPoolRules.NetTotal(dto), Is.EqualTo(249_700_000_000L).Within(Gb / 100), "utile = stored + MAX AVAIL");
            Assert.That(dto.MaxAvailable, Is.EqualTo(83_300_000_000L).Within(Gb / 100), "disponible");
            Assert.That(dto.BytesUsed, Is.EqualTo(435_700_000_000L), "l'occupation brute reste celle de ceph df");
        });
    }

    [Test]
    public void Pool_WhenStoredIsUnknown_ShouldFallBackOnTheRawUsageDividedByTheReplication()
    {
        var dto = CephOverviewBuilder.Pool(Pool(150 * Gb, 450 * Gb, 50 * Gb, withStored: false), null, null);

        Assert.Multiple(() =>
        {
            Assert.That(CephPoolRules.NetUsed(dto), Is.EqualTo(150 * Gb).Within(Gb / 100));
            Assert.That(dto.MaxAvailable, Is.EqualTo(50 * Gb).Within(Gb / 100));
        });
    }
}
