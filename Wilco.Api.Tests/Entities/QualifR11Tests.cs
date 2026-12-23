using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>R11 qualification (V9A break): unmarked cloud template judged on its name; only the old template copied by wilco is cleaned up.</summary>
[TestFixture]
public sealed class QualifR11Tests
{
    private static readonly CloudModelEntry _Debian13 = new(CloudImages.Find("debian-13")!, 9010);

    [TestCase("golden-win2022", null, false)]
    [TestCase("tpl-debian-13", null, true)]
    [TestCase("tpl-debian13-cloud", "Notes", false)]
    [TestCase("golden-win2022", "wilco-modele=debian-13;image=2026-09-01", true)]
    [TestCase("tpl-debian-13", "wilco-modele=debian-12;image=2026-09-01", false)]
    public void Replaceable_WhenTheTemplateHasNoMark_ShouldNeedTheWilcoModelName(string name, string? description, bool expected) =>
        Assert.That(CloudModelRules.Replaceable(description, name, _Debian13.Image), Is.EqualTo(expected));

    [TestCase("golden-win2022", CloudModelState.Taken)]
    [TestCase(null, CloudModelState.Taken)]
    [TestCase("tpl-debian-13", CloudModelState.Stale)]
    public void State_WhenAnUnmarkedTemplateSitsOnTheSlot_ShouldBeTakenUnlessItHasTheModelName(string? name, CloudModelState expected) =>
        Assert.That(CloudModelRules.State(_Debian13, new CloudModelFound(true, null, null, new DateOnly(2026, 9, 1), name), new DateOnly(2026, 10, 10)).State,
            Is.EqualTo(expected));

    [Test]
    public void OwnOldModel_WhenTheCopyIsNotNamedByWilco_ShouldBeNull()
    {
        var replaced = new DateOnly(2026, 11, 27);
        var mark = CloudModelRules.OldMark("debian-13", 9010, replaced);
        Assert.Multiple(() =>
        {
            Assert.That(CloudModelRules.OwnOldModel(mark, "tpl-debian-13-ancien-1127"), Is.EqualTo(replaced), "copie faite par wilco de son modèle");
            Assert.That(CloudModelRules.OwnOldModel(mark, "golden-win2022-ancien-1127"), Is.Null, "copie d'un template étranger : jamais détruite d'office");
            Assert.That(CloudModelRules.OwnOldModel("Notes", "tpl-debian-13-ancien-1127"), Is.Null, "sans marque");
        });
    }

    /// <summary>Markers of the "move disk" VMs taken at wizard validation: kept with the job request (resume after a stop).</summary>
    [Test]
    public void LocalDiskMoveIdentities_WhenTheRequestIsSavedForResume_ShouldKeepNameAndCreation()
    {
        var created = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        var request = new MaintenanceRequest
        {
            LocalDiskMoves = new Dictionary<int, string> { [105] = "ceph-vm" },
            LocalDiskMoveIdentities = [new GuestIdentity("dc", 105, "app-01", created, "uuid=a")]
        };
        var back = JsonSerializer.Deserialize<MaintenanceRequest>(JsonSerializer.Serialize(request, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
        Assert.That(back.LocalDiskMoveIdentities, Is.EqualTo(request.LocalDiskMoveIdentities));
    }
}
