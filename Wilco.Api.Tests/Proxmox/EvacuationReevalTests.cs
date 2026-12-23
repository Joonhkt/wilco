using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class EvacuationReevalTests
{
    private const long Gib = 1L << 30;
    private static readonly Dictionary<string, long> _None = [];

    private static MigrationCandidate Node(string name, long usedGib, long totalGib = 100, bool allowed = true, bool online = true) => new()
    {
        Node = name, Online = online, Allowed = allowed, MemUsed = usedGib * Gib, MemTotal = totalGib * Gib
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Decide_WhenANodeHoldsItUnderTheCeilingOnceTheOthersMoved_ShouldMigrateToTheFreest", Decide_WhenANodeHoldsItUnderTheCeilingOnceTheOthersMoved_ShouldMigrateToTheFreest),
            ("Decide_WhenTheFreestNodeLandsBetweenTheCeilingAndTheGuardRail_ShouldAskWithTryAnyway", Decide_WhenTheFreestNodeLandsBetweenTheCeilingAndTheGuardRail_ShouldAskWithTryAnyway),
            ("Decide_WhenEveryNodeWouldGoAboveTheGuardRail_ShouldRefuseWithoutTryAnyway", Decide_WhenEveryNodeWouldGoAboveTheGuardRail_ShouldRefuseWithoutTryAnyway),
            ("Decide_WhenTheNodeHoldsItPhysicallyButAboveTheGuardRail_ShouldStillRefuse", Decide_WhenTheNodeHoldsItPhysicallyButAboveTheGuardRail_ShouldStillRefuse),
            ("Decide_WhenTheNodeLandsExactlyOnTheGuardRail_ShouldAsk", Decide_WhenTheNodeLandsExactlyOnTheGuardRail_ShouldAsk),
            ("Decide_WhenTheCeilingIsSetAboveTheGuardRail_ShouldLetTheGuardRailWin", Decide_WhenTheCeilingIsSetAboveTheGuardRail_ShouldLetTheGuardRailWin),
            ("Decide_WhenNoNodeIsPossible_ShouldRefuseWithoutANode", Decide_WhenNoNodeIsPossible_ShouldRefuseWithoutANode),
            ("Decide_WhenMigrationsAreStillArriving_ShouldCountTheirRam", Decide_WhenMigrationsAreStillArriving_ShouldCountTheirRam),
            ("Decide_WhenNodesAreUnavailableOfflineOrRefused_ShouldSkipThem", Decide_WhenNodesAreUnavailableOfflineOrRefused_ShouldSkipThem),
            ("Retarget_WhenThePlannedNodeStillHoldsIt_ShouldKeepIt", Retarget_WhenThePlannedNodeStillHoldsIt_ShouldKeepIt),
            ("Retarget_WhenThePlannedNodeFilledUp_ShouldTakeTheFreestUnderTheReserve", Retarget_WhenThePlannedNodeFilledUp_ShouldTakeTheFreestUnderTheReserve),
            ("Retarget_WhenNoNodeHoldsItUnderTheReserve_ShouldReturnNull", Retarget_WhenNoNodeHoldsItUnderTheReserve_ShouldReturnNull),
            ("Default_WhenNobodyAnswers_ShouldLeaveHaVmsToTheHaAndShutTheOthers", Default_WhenNobodyAnswers_ShouldLeaveHaVmsToTheHaAndShutTheOthers),
            ("Choices_WhenAskedForOneVm_ShouldBeTheVmPageButtonsWithTheirHintUnder", Choices_WhenAskedForOneVm_ShouldBeTheVmPageButtonsWithTheirHintUnder),
            ("Choices_WhenTheVmIsNotLeftToTheHa_ShouldNotOfferTheHa", Choices_WhenTheVmIsNotLeftToTheHa_ShouldNotOfferTheHa),
            ("Percent_WhenJustAboveTheGuardRail_ShouldNeverReadAsTheGuardRail", Percent_WhenJustAboveTheGuardRail_ShouldNeverReadAsTheGuardRail));

        void Decide_WhenANodeHoldsItUnderTheCeilingOnceTheOthersMoved_ShouldMigrateToTheFreest()
        {
            // The plan saw pve2 and pve3 full; read again after the other migrations, they have room under 95%.
            var decision = EvacuationReeval.Decide([Node("pve1", 10), Node("pve2", 80), Node("pve3", 70)], "pve1", [], _None, 4 * Gib, 95, 99);

            Assert.Multiple(() =>
            {
                Assert.That(decision.Verdict, Is.EqualTo(ReevalVerdict.Migrate));
                Assert.That(decision.Target, Is.EqualTo("pve3"));
                Assert.That(decision.Percent, Is.EqualTo(74).Within(0.01));
            });
        }

        void Decide_WhenTheFreestNodeLandsBetweenTheCeilingAndTheGuardRail_ShouldAskWithTryAnyway()
        {
            var decision = EvacuationReeval.Decide([Node("pve2", 93), Node("pve3", 92)], "pve1", [], _None, 4 * Gib, 95, 99);

            Assert.Multiple(() =>
            {
                Assert.That(decision.Verdict, Is.EqualTo(ReevalVerdict.Ask));
                Assert.That(decision.Target, Is.Null, "rien ne part sans réponse");
                Assert.That(decision.Forced, Is.EqualTo("pve3"));
                Assert.That(decision.Percent, Is.EqualTo(96).Within(0.01), "la RAM du nœud après l'arrivée, dite dans la question");
            });
        }

        void Decide_WhenEveryNodeWouldGoAboveTheGuardRail_ShouldRefuseWithoutTryAnyway()
        {
            var decision = EvacuationReeval.Decide([Node("pve2", 98), Node("pve3", 97)], "pve1", [], _None, 4 * Gib, 95, 99);

            Assert.Multiple(() =>
            {
                Assert.That(decision.Verdict, Is.EqualTo(ReevalVerdict.Refused));
                Assert.That(decision.Forced, Is.Null);
                Assert.That(decision.Node, Is.EqualTo("pve3"), "le nœud qui dépasserait le moins, dit dans la question");
                Assert.That(EvacuationReeval.Choices(true, decision.Forced).Select(c => c.Id), Is.EqualTo(new[] { EvacuationReeval.LeaveToHa, EvacuationReeval.ShutDown }));
            });
        }

        void Decide_WhenTheNodeHoldsItPhysicallyButAboveTheGuardRail_ShouldStillRefuse()
        {
            // 96 + 4 = 100%: the physical RAM holds it, not the 99% safeguard ("even on Try anyway").
            var decision = EvacuationReeval.Decide([Node("pve2", 96)], "pve1", [], _None, 4 * Gib, 95, 99);

            Assert.That((decision.Verdict, decision.Forced), Is.EqualTo((ReevalVerdict.Refused, (string?)null)));
        }

        void Decide_WhenTheNodeLandsExactlyOnTheGuardRail_ShouldAsk()
        {
            var decision = EvacuationReeval.Decide([Node("pve2", 95)], "pve1", [], _None, 4 * Gib, 95, 99);

            Assert.That((decision.Verdict, decision.Forced), Is.EqualTo((ReevalVerdict.Ask, "pve2")));
        }

        void Decide_WhenTheCeilingIsSetAboveTheGuardRail_ShouldLetTheGuardRailWin()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationReeval.Decide([Node("pve2", 96)], "pve1", [], _None, 4 * Gib, 100, 99).Verdict, Is.EqualTo(ReevalVerdict.Refused));
                Assert.That(EvacuationReeval.Decide([Node("pve2", 94)], "pve1", [], _None, 4 * Gib, 100, 99).Verdict, Is.EqualTo(ReevalVerdict.Migrate));
                Assert.That(EvacuationReeval.GuardReserve(99), Is.EqualTo(1));
            });
        }

        void Decide_WhenNoNodeIsPossible_ShouldRefuseWithoutANode() =>
            Assert.That(EvacuationReeval.Decide([Node("pve1", 10), Node("pve2", 10, online: false)], "pve1", [], _None, 4 * Gib, 95, 99),
                Is.EqualTo(new ReevalDecision(ReevalVerdict.Refused)));

        void Decide_WhenMigrationsAreStillArriving_ShouldCountTheirRam()
        {
            // pve3 looks the freest, but 20 GiB are still arriving there: pve2 takes it.
            var arriving = new Dictionary<string, long> { ["pve3"] = 20 * Gib };

            var decision = EvacuationReeval.Decide([Node("pve2", 80), Node("pve3", 70)], "pve1", [], arriving, 4 * Gib, 95, 99);

            Assert.That(decision.Target, Is.EqualTo("pve2"));
        }

        void Decide_WhenNodesAreUnavailableOfflineOrRefused_ShouldSkipThem()
        {
            var decision = EvacuationReeval.Decide(
                [Node("pve1", 0), Node("pve2", 10), Node("pve3", 10, online: false), Node("pve4", 10, allowed: false), Node("pve5", 50)], "pve1", ["pve2"], _None,
                4 * Gib, 95, 99);

            Assert.That(decision.Target, Is.EqualTo("pve5"));
        }

        void Retarget_WhenThePlannedNodeStillHoldsIt_ShouldKeepIt() =>
            Assert.That(EvacuationReeval.Retarget([Node("pve2", 80), Node("pve3", 10)], "pve1", "pve2", [], _None, 4 * Gib, 5), Is.EqualTo("pve2"));

        void Retarget_WhenThePlannedNodeFilledUp_ShouldTakeTheFreestUnderTheReserve() =>
            Assert.That(EvacuationReeval.Retarget([Node("pve2", 93), Node("pve3", 60), Node("pve4", 50)], "pve1", "pve2", [], _None, 4 * Gib, 5),
                Is.EqualTo("pve4"));

        void Retarget_WhenNoNodeHoldsItUnderTheReserve_ShouldReturnNull() =>
            Assert.That(EvacuationReeval.Retarget([Node("pve2", 93), Node("pve3", 94)], "pve1", "pve2", [], _None, 4 * Gib, 5), Is.Null);

        void Default_WhenNobodyAnswers_ShouldLeaveHaVmsToTheHaAndShutTheOthers()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationReeval.Default(leftToHa: true), Is.EqualTo(EvacuationReeval.LeaveToHa));
                Assert.That(EvacuationReeval.Default(leftToHa: false), Is.EqualTo(EvacuationReeval.ShutDown), "hors HA : la demande disait « les éteindre »");
            });
        }

        void Choices_WhenAskedForOneVm_ShouldBeTheVmPageButtonsWithTheirHintUnder()
        {
            var choices = EvacuationReeval.Choices(true, "pve2", 96.3);

            Assert.Multiple(() =>
            {
                Assert.That(choices.Select(c => c.Id), Is.EqualTo(new[] { EvacuationReeval.MoveAnyway, EvacuationReeval.LeaveToHa, EvacuationReeval.ShutDown }));
                Assert.That(choices.Select(c => c.Tone), Is.EqualTo(new ActionTone?[] { ActionTone.Violet, ActionTone.Grey, ActionTone.Red }));
                Assert.That(choices.Select(c => c.Icon), Is.EqualTo(new[] { "bi-arrow-left-right", "bi-shield-check", "bi-power" }), "Migrer et Éteindre de la fiche VM");
                Assert.That(choices.Select(c => c.Label), Is.EqualTo(new[] { "Essayer quand même", "Laisser la HA", "Éteindre" }), "le verbe seul dans le bouton");
                Assert.That(choices[0].Hint, Does.Contain("pve2").And.Contain(EvacuationReeval.Percent(96.3)), "le nœud et sa RAM après, sous le bouton");
                Assert.That(choices.Select(c => c.Hint), Has.None.Null.And.None.Empty);
            });
        }

        void Choices_WhenTheVmIsNotLeftToTheHa_ShouldNotOfferTheHa()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationReeval.Choices(false, "pve2").Select(c => c.Id), Is.EqualTo(new[] { EvacuationReeval.MoveAnyway, EvacuationReeval.ShutDown }));
                Assert.That(EvacuationReeval.Choices(false, null).Select(c => c.Id), Is.EqualTo(new[] { EvacuationReeval.ShutDown }), "un seul choix : appliqué");
            });
        }

        void Percent_WhenJustAboveTheGuardRail_ShouldNeverReadAsTheGuardRail()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationReeval.Percent(99.04), Is.Not.EqualTo("99"));
                Assert.That(EvacuationReeval.Percent(96), Is.EqualTo("96"));
            });
        }
    }
}
