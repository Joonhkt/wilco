using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PilotageCalculatorTests
{
    private static readonly DateOnly _Today = new(2026, 10, 3);

    private static readonly PilotageHypothesesDto _Hypotheses = new()
    {
        RamCostPerGbMonth = 2, StorageCostPerTbMonth = 15, NodeRamGb = 512, MinutesSavedPerEnvironment = 90, HourlyCost = 50, ExtraPeople = 5,
        ProjectionDays = 30
    };

    private static readonly LaboOwnerUsage[] _Owners =
    [
        new("Julie Martin", "Équipe dev", TeamSource.Group, "Développeur", 2, 18432),
        new("Paul Durand", "Équipe dev", TeamSource.Group, "Développeur", 1, 10240),
        new("Sophie Laurent", "Support client", TeamSource.Profile, "Support client", 1, 8192),
        new("Inconnu", "Sans équipe", TeamSource.None, null, 1, 4096)
    ];

    private static UsageDayDto Day(int daysAgo, double ramGb, int created = 0) => new() { Day = _Today.AddDays(-daysAgo), LaboRamGb = ramGb, Created = created };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Purchase_ShouldProjectTheCeilingDateAndTheNodesForMorePeople", Purchase_ShouldProjectTheCeilingDateAndTheNodesForMorePeople),
            ("ByTeam_ShouldSumPeopleEnvironmentsRamAndCostMostConsumingFirst", ByTeam_ShouldSumPeopleEnvironmentsRamAndCostMostConsumingFirst),
            ("Roi_ShouldValueTheTimeSavedOverThirtyDaysAndPerMonth", Roi_ShouldValueTheTimeSavedOverThirtyDaysAndPerMonth),
            ("WeeksToCeiling_ShouldCoverReachedGrowingFlatAndUnknownCeiling", WeeksToCeiling_ShouldCoverReachedGrowingFlatAndUnknownCeiling),
            ("NodesFor_ShouldRoundUpToWholeNodes", NodesFor_ShouldRoundUpToWholeNodes),
            ("Top_ShouldRankByRamThenEnvironmentsAndKeepTheRequestedCount", Top_ShouldRankByRamThenEnvironmentsAndKeepTheRequestedCount),
            ("Slope_ShouldFindTheLeastSquaresLine", Slope_ShouldFindTheLeastSquaresLine),
            ("Purchase_WhenNobodyUsesTheLabo_ShouldNeedNoNode", Purchase_WhenNobodyUsesTheLabo_ShouldNeedNoNode),
            ("TeamOf_ShouldPreferTheFirstGroupThenTheProfileThenNoTeam", TeamOf_ShouldPreferTheFirstGroupThenTheProfileThenNoTeam),
            ("Deleted_ShouldBalanceBeforeCreatedAndNow", Deleted_ShouldBalanceBeforeCreatedAndNow),
            ("InfraCost_WhenSeveralDatacenters_ShouldMakeATotalEqualToTheShownLines", InfraCost_WhenSeveralDatacenters_ShouldMakeATotalEqualToTheShownLines),
            ("ByProfile_ShouldGroupOwnersWithoutProfileApart", ByProfile_ShouldGroupOwnersWithoutProfileApart),
            ("InfraCost_ShouldAddRamAndStorageAtTheirMonthlyUnitCost", InfraCost_ShouldAddRamAndStorageAtTheirMonthlyUnitCost),
            ("Roi_WhenTheLaboCostsNothing_ShouldGiveNoRatio", Roi_WhenTheLaboCostsNothing_ShouldGiveNoRatio));

        void Purchase_ShouldProjectTheCeilingDateAndTheNodesForMorePeople()
        {
            // +1 GB per day over 30 days, 100 GB today for 10 people, cap 170 GB.
            var history = Enumerable.Range(1, 29).Select(i => Day(i, 100 - i)).ToList();
            var labo = new PilotageLaboRamDto { Configured = true, ReservedGb = 100, People = 10, CeilingGb = 170, CeilingSource = CeilingSource.Cluster };

            var purchase = PilotageCalculator.Purchase(history, labo, _Hypotheses, 100, _Today);

            Assert.Multiple(() =>
            {
                Assert.That(purchase.GrowthGbPerWeek, Is.EqualTo(7));
                Assert.That(purchase.WeeksToCeiling, Is.EqualTo(10));
                Assert.That(purchase.CeilingDate, Is.EqualTo(_Today.AddDays(70)));
                Assert.That(purchase.HistoryDays, Is.EqualTo(30), "29 jours d'historique et aujourd'hui");
                Assert.That(purchase.RamPerPersonGb, Is.EqualTo(10));
                Assert.That(purchase.ExtraRamGb, Is.EqualTo(1000));
                Assert.That(purchase.FreeGb, Is.EqualTo(70), "le reste sous le plafond sert d'abord");
                Assert.That(purchase.NodesNeeded, Is.EqualTo(2), "930 Go en nœuds de 512 Go");
            });
        }

        void ByTeam_ShouldSumPeopleEnvironmentsRamAndCostMostConsumingFirst()
        {
            var teams = PilotageCalculator.ByTeam(_Owners, 2);

            Assert.Multiple(() =>
            {
                Assert.That(teams.Select(t => t.Name), Is.EqualTo(new[] { "Équipe dev", "Support client", "Sans équipe" }));
                Assert.That(teams[0].People, Is.EqualTo(2));
                Assert.That(teams[0].Environments, Is.EqualTo(3));
                Assert.That(teams[0].RamGb, Is.EqualTo(28));
                Assert.That(teams[0].MonthlyCost, Is.EqualTo(56));
                Assert.That(teams[1].Source, Is.EqualTo(TeamSource.Profile));
            });
        }

        void Roi_ShouldValueTheTimeSavedOverThirtyDaysAndPerMonth()
        {
            var history = new[] { Day(40, 50, created: 7), Day(10, 60, created: 4), Day(2, 61, created: 6) };

            var roi = PilotageCalculator.Roi(history, _Hypotheses, 100, _Today);

            Assert.Multiple(() =>
            {
                Assert.That(roi.CreatedLast30Days, Is.EqualTo(10));
                Assert.That(roi.HoursSavedLast30Days, Is.EqualTo(15), "10 × 90 min");
                Assert.That(roi.ValueSavedLast30Days, Is.EqualTo(750), "15 h × 50 €");
                Assert.That(roi.Ratio, Is.EqualTo(7.5));
                Assert.That(roi.Months.Select(m => (m.Month, m.Created)), Is.EqualTo(new[] { ("2026-08", 7), ("2026-09", 4), ("2026-10", 6) }));
            });
        }

        void WeeksToCeiling_ShouldCoverReachedGrowingFlatAndUnknownCeiling()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PilotageCalculator.WeeksToCeiling(100, 170, 1), Is.EqualTo(10));
                Assert.That(PilotageCalculator.WeeksToCeiling(200, 170, 1), Is.Zero, "déjà atteint");
                Assert.That(PilotageCalculator.WeeksToCeiling(100, 170, 0), Is.Null, "pas de croissance");
                Assert.That(PilotageCalculator.WeeksToCeiling(100, 170, -2), Is.Null);
                Assert.That(PilotageCalculator.WeeksToCeiling(100, null, 1), Is.Null, "plafond inconnu");
            });
        }

        void NodesFor_ShouldRoundUpToWholeNodes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PilotageCalculator.NodesFor(512, 512), Is.EqualTo(1));
                Assert.That(PilotageCalculator.NodesFor(513, 512), Is.EqualTo(2));
                Assert.That(PilotageCalculator.NodesFor(0, 512), Is.Zero);
                Assert.That(PilotageCalculator.NodesFor(100, 0), Is.Zero);
            });
        }

        void Top_ShouldRankByRamThenEnvironmentsAndKeepTheRequestedCount()
        {
            var top = PilotageCalculator.Top(_Owners, 2, 2);

            Assert.Multiple(() =>
            {
                Assert.That(top.Select(u => u.Name), Is.EqualTo(new[] { "Julie Martin", "Paul Durand" }));
                Assert.That(top[0].RamGb, Is.EqualTo(18));
                Assert.That(top[0].MonthlyCost, Is.EqualTo(36));
            });
        }

        void Slope_ShouldFindTheLeastSquaresLine()
        {
            var points = new[] { (_Today.AddDays(-2), 10.0), (_Today.AddDays(-1), 12.0), (_Today, 14.0) };

            Assert.Multiple(() =>
            {
                Assert.That(PilotageCalculator.Slope(points), Is.EqualTo(2).Within(1e-9));
                Assert.That(PilotageCalculator.Slope([(_Today, 3.0)]), Is.Null, "un seul jour");
                Assert.That(PilotageCalculator.Slope([(_Today, 3.0), (_Today, 5.0)]), Is.Null, "deux mesures du même jour");
            });
        }

        void Purchase_WhenNobodyUsesTheLabo_ShouldNeedNoNode()
        {
            var purchase = PilotageCalculator.Purchase([], new PilotageLaboRamDto { CeilingGb = 100 }, _Hypotheses, 5, _Today);

            Assert.Multiple(() =>
            {
                Assert.That(purchase.RamPerPersonGb, Is.Zero);
                Assert.That(purchase.NodesNeeded, Is.Zero);
                Assert.That(purchase.GrowthGbPerWeek, Is.Null, "un seul point : pas de rythme");
            });
        }

        void TeamOf_ShouldPreferTheFirstGroupThenTheProfileThenNoTeam()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PilotageCalculator.TeamOf(["Support", "Équipe dev"], ["Support client"]), Is.EqualTo(("Équipe dev", TeamSource.Group)));
                Assert.That(PilotageCalculator.TeamOf([], ["Support client", "Admin infra"]), Is.EqualTo(("Support client", TeamSource.Profile)));
                Assert.That(PilotageCalculator.TeamOf([" "], []), Is.EqualTo(("Sans équipe", TeamSource.None)));
            });
        }

        void Deleted_ShouldBalanceBeforeCreatedAndNow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PilotageCalculator.Deleted(10, 3, 11), Is.EqualTo(2));
                Assert.That(PilotageCalculator.Deleted(10, 0, 12), Is.Zero, "jamais négatif");
                Assert.That(PilotageCalculator.Deleted(null, 3, 2), Is.Zero, "sans instantané précédent");
            });
        }

        void InfraCost_WhenSeveralDatacenters_ShouldMakeATotalEqualToTheShownLines()
        {
            double[] lines = [PilotageCalculator.InfraCost(256, 7.03, 2, 15), PilotageCalculator.InfraCost(768, 26.62, 2, 15)];

            Assert.Multiple(() =>
            {
                Assert.That(lines, Is.EqualTo(new[] { 617d, 1935d }), "à l'euro près, comme affiché");
                Assert.That(lines.Sum(), Is.EqualTo(2552), "2 552 € : la somme des lignes, plus 2 553 €");
            });
        }

        void ByProfile_ShouldGroupOwnersWithoutProfileApart()
        {
            var profiles = PilotageCalculator.ByProfile(_Owners, 2);

            Assert.That(profiles.Select(p => (p.Name, p.People)), Is.EqualTo(new[]
            {
                ("Développeur", 2), ("Support client", 1), ("Sans profil", 1)
            }));
        }

        void InfraCost_ShouldAddRamAndStorageAtTheirMonthlyUnitCost() =>
            Assert.That(PilotageCalculator.InfraCost(768, 20.6, 2, 15), Is.EqualTo(768 * 2 + 309));

        void Roi_WhenTheLaboCostsNothing_ShouldGiveNoRatio() =>
            Assert.That(PilotageCalculator.Roi([], _Hypotheses, 0, _Today).Ratio, Is.Null);
    }
}
