using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Recycle bin page: "Empty" only touches what the type filter shows.</summary>
[TestFixture]
public sealed class TrashPageTests
{
    private static TrashItemDto Item(long id, string kind) => new() { Id = id, Kind = kind, Name = "n" + id, DeletedBy = "alice", DeletedAt = DateTimeOffset.UnixEpoch };

    [Test]
    public void Empty_WhenKindFilter_ShouldEraseOnlyShown()
    {
        IReadOnlyList<TrashItemDto> items = [Item(1, TrashKinds.Wall), Item(2, TrashKinds.Theme), Item(3, TrashKinds.Wall), Item(4, TrashKinds.Probe)];
        var walls = new HashSet<string>(StringComparer.Ordinal) { TrashKinds.Wall };
        var everything = new HashSet<string>(StringComparer.Ordinal) { TrashKinds.Wall, TrashKinds.Theme, TrashKinds.Probe };

        Assert.Multiple(() =>
        {
            Assert.That(TrashRules.IdsToEmptyUnderFilter(items, walls), Is.EqualTo(new long[] { 1, 3 }), "seuls les murs vus partent, un par un");
            Assert.That(TrashRules.IdsToEmptyUnderFilter(items, new HashSet<string>()), Is.Null, "sans filtre : toute la corbeille");
            Assert.That(TrashRules.IdsToEmptyUnderFilter(items, everything), Is.Null, "un filtre qui montre tout : toute la corbeille");
        });
    }
}
