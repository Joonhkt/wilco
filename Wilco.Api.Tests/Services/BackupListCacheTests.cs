using Wilco.Api.Services;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Services;

/// <summary>Backup lists kept server side: one read serves several calls, emptied after a write, never kept if 0.</summary>
[TestFixture]
public sealed class BackupListCacheTests
{
    private static BackupListCache Cache(long seconds)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(OperationsSettings.BackupListCacheSeconds).Returns(seconds);
        return new BackupListCache(TimeProvider.System, settings);
    }

    private static Func<CancellationToken, Task<IReadOnlyList<StorageBackup>>> Reader(int[] reads) => _ =>
    {
        reads[0]++;
        return Task.FromResult<IReadOnlyList<StorageBackup>>([Backup(100), Backup(101), Backup(null)]);
    };

    private static StorageBackup Backup(int? vmId) => new(vmId, new BackupDto { VolId = $"pbs:backup/vm/{vmId}", Storage = "pbs" });

    [Test]
    public async Task StorageAsync_WhenCalledTwiceWithinTheDelay_ShouldReadOnce()
    {
        var cache = Cache(30);
        var reads = new[] { 0 };
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        var first = await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        var other = await cache.StorageAsync("dc1", "n1", "pbs", 101, Reader(reads), CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(reads[0], Is.EqualTo(1), "le contenu du stockage sert aussi la fiche d'une autre VM");
            Assert.That(first.Select(b => b.VolId), Is.EqualTo(new[] { "pbs:backup/vm/100" }), "une sauvegarde sans n° n'est à aucune VM");
            Assert.That(other.Select(b => b.VolId), Is.EqualTo(new[] { "pbs:backup/vm/101" }));
        });
    }

    [Test]
    public async Task Invalidate_WhenAfterABackup_ShouldReadAgainOnlyThatDatacenter()
    {
        var cache = Cache(30);
        var reads = new[] { 0 };
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        await cache.StorageAsync("dc2", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        cache.Invalidate("dc1");
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        await cache.StorageAsync("dc2", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        Assert.That(reads[0], Is.EqualTo(3));
    }

    [Test]
    public async Task InvalidateAndWarm_WhenABackupEnds_ShouldReadAgainInTheBackgroundSoTheNextVisitIsWarm()
    {
        var cache = Cache(30);
        var reads = new[] { 0 };
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        await cache.StorageAsync("dc2", "n1", "pbs", 100, Reader(reads), CancellationToken.None);

        cache.InvalidateAndWarm("dc1");
        for (var i = 0; i < 100 && reads[0] < 3; i++)
            await Task.Delay(20);
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);

        Assert.That(reads[0], Is.EqualTo(3), "relue en fond (dc1 seul), la visite suivante ne relit pas");
    }

    [Test]
    public void Changed_WhenBackupsAreDeleted_ShouldTellTheDatacenterOrAll()
    {
        var cache = Cache(30);
        var told = new List<string?>();
        cache.Changed += told.Add;
        cache.Invalidate("dc1");
        cache.InvalidateAll();
        Assert.That(told, Is.EqualTo(new string?[] { "dc1", null }), "les listes dérivées (VM supprimées, état client) se vident avec les sauvegardes");
    }

    [Test]
    public async Task InvalidateAll_WhenAPbsGroupIsDeleted_ShouldReadAgainEverything()
    {
        var cache = Cache(30);
        var reads = new[] { 0 };
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        await cache.StorageAsync("dc2", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        cache.InvalidateAll();
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        await cache.StorageAsync("dc2", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        Assert.That(reads[0], Is.EqualTo(4));
    }

    [Test]
    public async Task StorageAsync_WhenTheDelayIsZero_ShouldReadEveryTime()
    {
        var cache = Cache(0);
        var reads = new[] { 0 };
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        Assert.That(reads[0], Is.EqualTo(2));
    }

    [Test]
    public async Task StorageAsync_WhenTheReadFails_ShouldNotKeepTheFailure()
    {
        var cache = Cache(30);
        var reads = new[] { 0 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.StorageAsync("dc1", "n1", "pbs", 100, _ => throw new InvalidOperationException("x"), CancellationToken.None));
        await cache.StorageAsync("dc1", "n1", "pbs", 100, Reader(reads), CancellationToken.None);
        Assert.That(reads[0], Is.EqualTo(1));
    }

    [Test]
    public async Task FolderAsync_WhenSameFolderTwice_ShouldReadOnceAndKeepAnotherFolderApart()
    {
        var cache = Cache(30);
        var reads = 0;
        Task<IReadOnlyList<BackupFileEntry>> Read(CancellationToken _)
        {
            reads++;
            return Task.FromResult<IReadOnlyList<BackupFileEntry>>([]);
        }

        await cache.FolderAsync("dc1", "n1", "pbs", "vol", "/", Read, CancellationToken.None);
        await cache.FolderAsync("dc1", "n1", "pbs", "vol", "/", Read, CancellationToken.None);
        await cache.FolderAsync("dc1", "n1", "pbs", "vol", "/etc", Read, CancellationToken.None);
        Assert.That(reads, Is.EqualTo(2));
    }
}
