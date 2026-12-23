using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Sorting a table: pinned rows on top in both directions.</summary>
[TestFixture]
public sealed class TableSortTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Sort_WhenRowsArePinned_ShouldKeepThemFirstInBothDirections (true, new[] { 5, 3, 4, 2, 1 })", () => Sort_WhenRowsArePinned_ShouldKeepThemFirstInBothDirections(true, new[] { 5, 3, 4, 2, 1 })),
            ("Sort_WhenRowsArePinned_ShouldKeepThemFirstInBothDirections (false, new[] { 3, 5, 1, 2, 4 })", () => Sort_WhenRowsArePinned_ShouldKeepThemFirstInBothDirections(false, new[] { 3, 5, 1, 2, 4 })),
            ("Sort_WithoutPinnedRows_ShouldFollowTheColumn (true, new[] { 3, 2, 1 })", () => Sort_WithoutPinnedRows_ShouldFollowTheColumn(true, new[] { 3, 2, 1 })),
            ("Sort_WithoutPinnedRows_ShouldFollowTheColumn (false, new[] { 1, 2, 3 })", () => Sort_WithoutPinnedRows_ShouldFollowTheColumn(false, new[] { 1, 2, 3 })));

        void Sort_WhenRowsArePinned_ShouldKeepThemFirstInBothDirections(bool descending, int[] expected) =>
            Assert.That(TableSort.Sort([1, 2, 3, 4, 5], n => n, descending, n => n is 3 or 5), Is.EqualTo(expected));

        void Sort_WithoutPinnedRows_ShouldFollowTheColumn(bool descending, int[] expected) =>
            Assert.That(TableSort.Sort([2, 3, 1], n => n, descending), Is.EqualTo(expected));
    }
}
