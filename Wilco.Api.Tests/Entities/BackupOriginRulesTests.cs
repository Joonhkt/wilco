using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>A backup of a storage of several datacenters is that of the machine only by its SMBIOS uuid.</summary>
[TestFixture]
public sealed class BackupOriginRulesTests
{
    private const string Uuid = "0f7c2f5e-1111-4a4a-8b8b-000000000001";

    private static readonly Dictionary<string, string> _Current = new()
        { ["name"] = "db-01", ["net0"] = "virtio=BC:24:11:AA:00:01,bridge=vmbr0", ["smbios1"] = $"uuid={Uuid}" };

    [TestCase("name: renommee\nsmbios1: base64=1,uuid=0F7C2F5E-1111-4A4A-8B8B-000000000001\n", true, TestName = "ProvenOwn_WhenTheUuidIsTheSame_ShouldBeTrueWhateverTheName")]
    [TestCase("name: db-01\nnet0: virtio=BC:24:11:AA:00:01,bridge=vmbr0\nsmbios1: uuid=0f7c2f5e-1111-4a4a-8b8b-000000000002\n", false, TestName = "ProvenOwn_WhenOnlyTheNameAndTheCardAreTheSame_ShouldBeFalse")]
    [TestCase("name: db-01\nnet0: virtio=BC:24:11:AA:00:01,bridge=vmbr0\n", false, TestName = "ProvenOwn_WhenTheBackupHasNoUuid_ShouldBeFalse")]
    [TestCase("name: db-01\n[snap]\nsmbios1: uuid=0f7c2f5e-1111-4a4a-8b8b-000000000001\n", false, TestName = "ProvenOwn_WhenTheUuidIsThatOfASnapshotSection_ShouldBeFalse")]
    [TestCase(null, false, TestName = "ProvenOwn_WhenTheConfigurationIsUnreadable_ShouldBeFalse")]
    public void ProvenOwn(string? archive, bool expected) => Assert.That(BackupOriginRules.ProvenOwn(archive, _Current), Is.EqualTo(expected));

    [Test]
    public void ProvenOwn_WhenNeitherHasAUuid_ShouldBeFalseEvenWithTheSameNameAndCard()
    {
        var container = new Dictionary<string, string> { ["hostname"] = "ct-01", ["net0"] = "name=eth0,hwaddr=BC:24:11:AA:00:01" };

        Assert.That(BackupOriginRules.ProvenOwn("hostname: ct-01\nnet0: name=eth0,hwaddr=BC:24:11:AA:00:01\n", container), Is.False);
    }
}
