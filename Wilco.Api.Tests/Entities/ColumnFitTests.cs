using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Columns folded at medium width (inventory, Docker): the name keeps its place without horizontal scrolling.</summary>
[TestFixture]
public sealed class ColumnFitTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Thresholds_ShouldFoldEachColumnWhenTheNameWouldLoseItsPlace", Thresholds_ShouldFoldEachColumnWhenTheNameWouldLoseItsPlace),
            ("Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum (905)", () => Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(905)),
            ("Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum (985)", () => Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(985)),
            ("Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum (1071)", () => Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(1071)),
            ("Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum (1130)", () => Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(1130)),
            ("Docker_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum (900)", () => Docker_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(900)),
            ("Docker_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum (760)", () => Docker_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(760)),
            ("MinWidth_ShouldCountOnlyTheColumnsThatStay", MinWidth_ShouldCountOnlyTheColumnsThatStay),
            ("Query_ShouldStopJustBelowTheThreshold", Query_ShouldStopJustBelowTheThreshold));

        void Thresholds_ShouldFoldEachColumnWhenTheNameWouldLoseItsPlace()
        {
            var thresholds = ColumnFit.Thresholds(840, 200, [new FoldingColumn(7, 160), new FoldingColumn(8, 52)]);

            Assert.That(thresholds.Select(t => (t.Column.Position, t.HiddenBelow)), Is.EqualTo(new[] { (7, 1052), (8, 892) }));
        }

        void Inventory_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(int listWidth)
        {
            var shown = InventoryColumns.Fixed.Sum() - InventoryColumns.Thresholds.Where(t => listWidth < t.HiddenBelow).Sum(t => t.Column.Width);

            Assert.That(listWidth - ColumnFit.Slack - shown, Is.GreaterThanOrEqualTo(InventoryColumns.NameMin));
        }

        void Docker_WhenListIsMediumWide_ShouldLeaveTheNameAtLeastItsMinimum(int listWidth)
        {
            var shown = DockerColumns.Fixed.Sum() - DockerColumns.Thresholds.Where(t => listWidth < t.HiddenBelow).Sum(t => t.Column.Width);

            Assert.That(listWidth - ColumnFit.Slack - shown, Is.GreaterThanOrEqualTo(DockerColumns.NameMin));
        }

        void MinWidth_ShouldCountOnlyTheColumnsThatStay() =>
            Assert.That(ColumnFit.MinWidth(840, 200, [new FoldingColumn(7, 160), new FoldingColumn(8, 52)]), Is.EqualTo(828));

        void Query_ShouldStopJustBelowTheThreshold() =>
            Assert.That(ColumnFit.Query("inv", 1052), Is.EqualTo("@container inv (max-width: 1051.98px)"));
    }
}
