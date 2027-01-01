using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class PbsContentScopeTests
{
    [Test]
    public void Linkable_WhenTheMatchedVmIsOutsideTheReaderRights_ShouldMarkItWithoutLink()
    {
        // Account limited to the acme pool; VM 213 (boreal pool) has no link to "No VM no. 213".
        static PbsGroupDto Group(int vmId, string pool) => new()
        {
            BackupType = "vm", BackupId = vmId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Match = new PbsGuestMatchDto { Kind = PbsMatchKind.Matched, DatacenterId = "labo", VmId = vmId, Name = "vm" + vmId, Pool = pool, Status = "running" }
        };
        var content = new PbsDatastoreContentDto { Store = "s1", Groups = [Group(101, "acme"), Group(213, "boreal")] };
        var scope = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, AccessRules.PoolScopeId("labo", "acme"), null)], Capabilities.Infrastructure);

        var shown = PbsService.Linkable(scope, content).Groups.Select(g => (g.Match.Name, g.Match.OutOfScope, g.Match.Status)).ToList();

        Assert.That(shown, Is.EqualTo(new[] { ("vm101", false, "running"), ("vm213", true, (string?)null) }));
    }

    [TestCase(0L, null)]
    [TestCase(null, null)]
    [TestCase(1_793_700_000L, 1_793_700_000L)]
    public void Group_WhenEmpty_ShouldHaveNoLastBackup(long? sent, long? shown) =>
        Assert.That(PbsService.GroupDto(new PbsGroup { BackupType = "vm", BackupId = "100", LastBackup = sent }, "").LastBackup?.ToUnixTimeSeconds(), Is.EqualTo(shown));
}
