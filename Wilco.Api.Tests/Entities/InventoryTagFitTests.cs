using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Inventory tags: those that fit in the column, the others as "+N".</summary>
[TestFixture]
public sealed class InventoryTagFitTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Split_WhenTagsOverflow_ShouldKeepRoomForTheMoreChip", Split_WhenTagsOverflow_ShouldKeepRoomForTheMoreChip),
            ("Split_WhenAllTagsFit_ShouldShowThemAll", Split_WhenAllTagsFit_ShouldShowThemAll),
            ("Split_WhenFirstTagIsTooLong_ShouldStillShowIt", Split_WhenFirstTagIsTooLong_ShouldStillShowIt),
            ("Split_WhenNoTag_ShouldShowNothing", Split_WhenNoTag_ShouldShowNothing));

        void Split_WhenTagsOverflow_ShouldKeepRoomForTheMoreChip()
        {
            // Four tags do not fit: the first two and the room for the "+2".
            var (shown, hidden) = InventoryTagFit.Split(["prod", "web", "client", "backup"]);

            Assert.Multiple(() =>
            {
                Assert.That(shown, Is.EqualTo(new[] { "prod", "web" }));
                Assert.That(hidden, Is.EqualTo(new[] { "client", "backup" }));
            });
        }

        void Split_WhenAllTagsFit_ShouldShowThemAll()
        {
            var (shown, hidden) = InventoryTagFit.Split(["prod", "web"]);

            Assert.Multiple(() =>
            {
                Assert.That(shown, Is.EqualTo(new[] { "prod", "web" }));
                Assert.That(hidden, Is.Empty);
            });
        }

        void Split_WhenFirstTagIsTooLong_ShouldStillShowIt()
        {
            var (shown, hidden) = InventoryTagFit.Split(["un-tag-vraiment-tres-long", "web"]);

            Assert.Multiple(() =>
            {
                Assert.That(shown, Is.EqualTo(new[] { "un-tag-vraiment-tres-long" }), "le premier reste, coupé par une ellipse");
                Assert.That(hidden, Is.EqualTo(new[] { "web" }));
            });
        }

        void Split_WhenNoTag_ShouldShowNothing()
        {
            var (shown, hidden) = InventoryTagFit.Split([]);

            Assert.That(shown.Concat(hidden), Is.Empty);
        }
    }
}
