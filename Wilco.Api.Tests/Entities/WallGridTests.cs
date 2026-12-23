using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class WallGridTests
{
    private static WallBlockDto Block(WallBlockKind kind, int x, int y, int w, int h) => new(kind, x, y, w, h, null, null, null, null);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MoveTo_WhenTheBlockLandsOnAnother_ShouldPushTheOtherDownWithoutOverlap", MoveTo_WhenTheBlockLandsOnAnother_ShouldPushTheOtherDownWithoutOverlap),
            ("Add_Resize_ReadingOrder_ShouldStayInsideTheGridAndReadTopDownLeftRight", Add_Resize_ReadingOrder_ShouldStayInsideTheGridAndReadTopDownLeftRight),
            ("MigrateLegacy_WhenTwelveColumnWall_ShouldScaleToSixteenWithoutOverlapOrLostBlock", MigrateLegacy_WhenTwelveColumnWall_ShouldScaleToSixteenWithoutOverlapOrLostBlock),
            ("MigrateLegacy_WhenNeighbourRowsShrinkToTheSameRow_ShouldSlideTheSecondDown", MigrateLegacy_WhenNeighbourRowsShrinkToTheSameRow_ShouldSlideTheSecondDown),
            ("CompactPages_WhenAPageIsEmpty_ShouldRenumberWithoutGap", CompactPages_WhenAPageIsEmpty_ShouldRenumberWithoutGap),
            ("Update_WhenABlockIsSentToAnotherPage_ShouldPushTheBlockThereDown", Update_WhenABlockIsSentToAnotherPage_ShouldPushTheBlockThereDown),
            ("RowLayout_WhenBlocksSpanSeveralRows_ShouldKeepEachBlockAboveItsMinimumWithoutStretchingTheScreen", RowLayout_WhenBlocksSpanSeveralRows_ShouldKeepEachBlockAboveItsMinimumWithoutStretchingTheScreen),
            ("RowLayout_WhenStatusCardsAreOnTheWall_ShouldGiveThemTheirOwnTallerMinimum", RowLayout_WhenStatusCardsAreOnTheWall_ShouldGiveThemTheirOwnTallerMinimum),
            ("MinRem_WhenTheBackupsStateWrapsOnTwoLines_ShouldStillHoldTheWholeCard", MinRem_WhenTheBackupsStateWrapsOnTwoLines_ShouldStillHoldTheWholeCard));

        void RowLayout_WhenBlocksSpanSeveralRows_ShouldKeepEachBlockAboveItsMinimumWithoutStretchingTheScreen()
        {
            // Default wall: blocks of 2 and 4 rows, 8 useful rows out of 10: floor of 4.75 rem per row (2 rows = 11 rem), the empty bottom disappears.
            var (template, minHeight) = WallGrid.RowLayout([(0, 4), (4, 4), (4, 2), (6, 2), (4, 4)], WallGrid.ScreenRows);
            Assert.That(template, Is.EqualTo("repeat(8, minmax(4.75rem, 1fr)) repeat(2, minmax(0, 1fr))"));
            Assert.That(minHeight, Is.EqualTo(8 * 4.75 + 9 * WallGrid.GapRem).Within(0.001));
            // A one-row block imposes the full height; an empty wall keeps one row.
            Assert.That(WallGrid.RowMinRem([(0, 1), (1, 3)]), Is.EqualTo(WallGrid.BlockMinRem));
            Assert.That(WallGrid.RowLayout([], 3).Template, Is.EqualTo("repeat(1, minmax(11rem, 1fr)) repeat(2, minmax(0, 1fr))"));
        }



        void MinRem_WhenTheBackupsStateWrapsOnTwoLines_ShouldStillHoldTheWholeCard()
        {
            // Card measured at 1400 px (15 px root): margins 2.5 rem, title 1.4, "18 failed or late" on two lines 6,
            // three two-line rows 3 x 4, "+N" 1.07, five spaces of 0.6 rem: 25.97 rem (at 19 rem, the state and the "+N" overflowed).
            const double card = 2.5 + 1.4 + 6 + 3 * 4 + 1.07 + 5 * 0.6;
            Assert.That(WallGrid.MinRem(WallBlockKind.FailedBackups), Is.GreaterThanOrEqualTo(card));
        }

        void RowLayout_WhenStatusCardsAreOnTheWall_ShouldGiveThemTheirOwnTallerMinimum()
        {
            // Failed backups, failed tasks, certificates: title, state, three rows and "+N"; the other blocks keep 11 rem.
            foreach (var kind in new[] { WallBlockKind.FailedBackups, WallBlockKind.FailedTasks, WallBlockKind.Certificates })
                Assert.That(WallGrid.MinRem(kind), Is.GreaterThan(WallGrid.BlockMinRem), kind.ToString());
            Assert.That(WallGrid.MinRem(WallBlockKind.Probes), Is.EqualTo(WallGrid.BlockMinRem));
            // 2-row block: each row carries half of the minimum, minus half of the space.
            var (template, minHeight) = WallGrid.RowLayoutByKind([(0, 2, WallBlockKind.FailedTasks), (0, 2, WallBlockKind.RunningVms)], WallGrid.ScreenRows);
            var row = (WallGrid.MinRem(WallBlockKind.FailedTasks) - WallGrid.GapRem) / 2;
            Assert.That(template, Does.StartWith(FormattableString.Invariant($"repeat(2, minmax({row}rem, 1fr))")));
            Assert.That(minHeight, Is.EqualTo(2 * row + (WallGrid.ScreenRows - 1) * WallGrid.GapRem).Within(0.001));
            // Without a state card: the previous floor does not change.
            Assert.That(WallGrid.RowLayoutByKind([(0, 2, WallBlockKind.RunningVms)], WallGrid.ScreenRows).Template, Is.EqualTo(WallGrid.RowLayout([(0, 2)], WallGrid.ScreenRows).Template));
        }

        void Update_WhenABlockIsSentToAnotherPage_ShouldPushTheBlockThereDown()
        {
            // "Page" setting of the configurator (WallGrid.Update): the arriving block keeps its place, that of the targeted page slides below.
            var blocks = new[] { Block(WallBlockKind.Problems, 0, 0, 8, 3), Block(WallBlockKind.Ongoing, 0, 0, 8, 3) with { Page = 1 } };
            var moved = WallGrid.Update(blocks, 0, b => b with { Page = 1 });
            Assert.That(moved.Select(b => (b.Page, b.Y)), Is.EqualTo(new[] { (1, 0), (1, 3) }));
        }

        void MigrateLegacy_WhenNeighbourRowsShrinkToTheSameRow_ShouldSlideTheSecondDown()
        {
            // 24-row wall: A (Y=0) and B (Y=1), same columns, both fell in row 0 at the 10/24 ratio.
            var tall = new[] { Block(WallBlockKind.Problems, 0, 0, 6, 1), Block(WallBlockKind.Ongoing, 0, 1, 6, 1), Block(WallBlockKind.Probes, 6, 23, 6, 1) };
            var migrated = WallGrid.MigrateLegacy(tall);
            Assert.That(migrated.SelectMany((a, i) => migrated.Skip(i + 1).Select(b => a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H)), Has.None.True);
            Assert.That(migrated[1].Y, Is.GreaterThanOrEqualTo(migrated[0].Y + migrated[0].H), "B sous A");
        }

        void CompactPages_WhenAPageIsEmpty_ShouldRenumberWithoutGap()
        {
            var blocks = new[] { Block(WallBlockKind.Problems, 0, 0, 6, 2) with { Page = 2 }, Block(WallBlockKind.Ongoing, 0, 0, 6, 2) };
            var compacted = WallGrid.CompactPages(blocks);
            Assert.Multiple(() =>
            {
                Assert.That(compacted.Select(b => b.Page), Is.EqualTo(new[] { 1, 0 }), "pages 0 et 2 : 1 et 0, ordre des blocs gardé");
                Assert.That(WallGrid.Pages(compacted), Is.EqualTo(2), "la page vide ne tourne plus");
                Assert.That(WallGrid.CompactPages(compacted), Is.SameAs(compacted), "déjà sans trou : inchangé");
            });
        }

        void MigrateLegacy_WhenTwelveColumnWall_ShouldScaleToSixteenWithoutOverlapOrLostBlock()
        {
            // The earlier main wall (12 columns): same places as today on 16, nothing overlaps or goes out.
            var legacy = new[]
            {
                Block(WallBlockKind.Datacenters, 0, 0, 12, 4), Block(WallBlockKind.HealthAlerts, 0, 4, 4, 4), Block(WallBlockKind.RunningVms, 4, 4, 2, 2),
                Block(WallBlockKind.ClientIncidents, 4, 6, 2, 2), Block(WallBlockKind.Ongoing, 6, 4, 6, 4)
            };
            var tall = new[] { Block(WallBlockKind.Problems, 0, 0, 6, 12), Block(WallBlockKind.Ongoing, 6, 12, 6, 12) };
            var migrated = WallGrid.MigrateLegacy(legacy);
            var compressed = WallGrid.MigrateLegacy(tall);
            Assert.Multiple(() =>
            {
                Assert.That(migrated.Select(b => (b.X, b.W)), Is.EqualTo(WallRules.MainBlocks.Select(b => (b.X, b.W))), "le mur principal d'origine");
                Assert.That(migrated.All(b => b.X + b.W <= WallGrid.Columns && b.W >= 1), Is.True);
                Assert.That(migrated.SelectMany((a, i) => migrated.Skip(i + 1).Select(b => a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H)), Has.None.True);
                Assert.That(compressed.Max(b => b.Y + b.H), Is.EqualTo(WallGrid.ScreenRows), "plus haut que 10 rangées : ramené à 10");
                Assert.That(compressed[1].Y, Is.GreaterThanOrEqualTo(compressed[0].Y + compressed[0].H), "l'ordre vertical est gardé");
            });
        }

        void MoveTo_WhenTheBlockLandsOnAnother_ShouldPushTheOtherDownWithoutOverlap()
        {
            var blocks = new[] { Block(WallBlockKind.Datacenters, 0, 0, 16, 4), Block(WallBlockKind.RunningVms, 0, 4, 3, 2) };

            var moved = WallGrid.MoveTo(blocks, 1, 20, 1);

            Assert.Multiple(() =>
            {
                Assert.That(moved[1].X, Is.EqualTo(13), "borné à la grille (16 - largeur)");
                Assert.That(moved[1].Y, Is.EqualTo(1), "le bloc touché garde sa place");
                Assert.That(moved[0].Y, Is.EqualTo(3), "le bloc gêné glisse sous lui");
                Assert.That(WallGrid.Rows(moved, 1), Is.EqualTo(7));
                Assert.That(WallGrid.Rows(moved), Is.EqualTo(WallGrid.ScreenRows), "au moins l'écran de la télé");
            });
        }

        void Add_Resize_ReadingOrder_ShouldStayInsideTheGridAndReadTopDownLeftRight()
        {
            var blocks = WallGrid.Add(WallGrid.Add([], WallBlockKind.RunningVms), WallBlockKind.ClientIncidents);
            var wide = WallGrid.Resize(blocks, 1, 50, 0);
            var ordered = WallGrid.ReadingOrder([Block(WallBlockKind.Ongoing, 6, 2, 6, 3), Block(WallBlockKind.HealthAlerts, 6, 0, 6, 2), Block(WallBlockKind.Datacenters, 0, 0, 6, 2)]);

            Assert.Multiple(() =>
            {
                Assert.That((blocks[1].X, blocks[1].Y), Is.EqualTo((4, 0)), "première place libre, à droite du premier");
                Assert.That(wide[1].X + wide[1].W, Is.EqualTo(WallGrid.Columns), "jamais plus large que la grille");
                Assert.That(ordered.Select(b => b.Kind), Is.EqualTo(new[] { WallBlockKind.Datacenters, WallBlockKind.HealthAlerts, WallBlockKind.Ongoing }));
            });
        }
    }
}
