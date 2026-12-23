using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Tooltip of the inventory's Back up panel: the compression quoted is that of the single targeted datacenter, never guessed for several.</summary>
[TestFixture]
public sealed class InventoryBackupHintTests
{
    [Test]
    public void BackupTaskHint_WhenSeveralDatacenters_ShouldNotNameOneCompression()
    {
        var hint = InventoryBulkRules.BackupTaskHint(singleDatacenter: false, compression: null);

        Assert.Multiple(() =>
        {
            Assert.That(hint, Does.Not.Contain("zstd"));
            Assert.That(hint, Does.Contain("par défaut de chaque datacenter"));
        });
    }

    [Test]
    public void BackupTaskHint_WhenOneDatacenter_ShouldNameItsCompression()
    {
        Assert.Multiple(() =>
        {
            Assert.That(InventoryBulkRules.BackupTaskHint(singleDatacenter: true, compression: "Lzo"), Does.Contain("compression lzo"));
            Assert.That(InventoryBulkRules.BackupTaskHint(singleDatacenter: true, compression: null), Does.Contain("compression zstd"));
        });
    }
}
