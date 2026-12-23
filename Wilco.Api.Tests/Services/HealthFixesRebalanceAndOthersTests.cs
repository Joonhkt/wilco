using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Rebalance the RAM" greyed out when the tool has nothing to propose; "Set up root 2FA" says how things stand for the other
/// accounts.</summary>
[TestFixture]
public sealed class HealthFixesRebalanceAndOthersTests
{
    private static readonly AppUser Admin = new("user:jules", "jules@example.com", [], null, null);

    private static HealthFixContext Context(string check = "node-swap") =>
        new(Admin, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = "pve-demo2" });

    private static ToolPreviewDto Preview(int moves) =>
        new() { Tool = "rebalance", Datacenter = new DatacenterRef("dc1", "dc", DatacenterProtection.Test), Items = [.. Enumerable.Range(1, moves).Select(i => new ToolItemDto { VmId = i, Name = $"vm{i}" })] };

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("OtherAccountsNote_WhenRootTotpLeavesOtherAccounts_ShouldSayWhatToDoWithThem", () => { OtherAccountsNote_WhenRootTotpLeavesOtherAccounts_ShouldSayWhatToDoWithThem(); return Task.CompletedTask; }),
            ("Diagnose_WhenTheRebalanceToolProposesAMoveOrCannotBeRead_ShouldKeepTheGesture", Diagnose_WhenTheRebalanceToolProposesAMoveOrCannotBeRead_ShouldKeepTheGesture),
            ("Diagnose_WhenTheRebalanceToolHasNothingToMove_ShouldBlockTheGestureWithItsReason", Diagnose_WhenTheRebalanceToolHasNothingToMove_ShouldBlockTheGestureWithItsReason),
            ("RebalanceBlocker_WhenAMassGestureRuns_ShouldGiveItsReasonEvenWithMoves", () => { RebalanceBlocker_WhenAMassGestureRuns_ShouldGiveItsReasonEvenWithMoves(); return Task.CompletedTask; }),
            ("RowGestureOf_WhenAnExistingGestureIsBlocked_ShouldBeBlockedNotAVerb", () => { RowGestureOf_WhenAnExistingGestureIsBlocked_ShouldBeBlockedNotAVerb(); return Task.CompletedTask; }),
            ("Diagnose_WhenAnotherPointIsExisting_ShouldNotCallTheRebalanceTool", Diagnose_WhenAnotherPointIsExisting_ShouldNotCallTheRebalanceTool),
            ("RebalanceBlocker_WhenTheToolProposesNoMove_ShouldGiveTheReason (0, true)", () => { RebalanceBlocker_WhenTheToolProposesNoMove_ShouldGiveTheReason(0, true); return Task.CompletedTask; }),
            ("RebalanceBlocker_WhenTheToolProposesNoMove_ShouldGiveTheReason (1, false)", () => { RebalanceBlocker_WhenTheToolProposesNoMove_ShouldGiveTheReason(1, false); return Task.CompletedTask; }),
            ("RebalanceBlocker_WhenTheToolProposesNoMove_ShouldGiveTheReason (4, false)", () => { RebalanceBlocker_WhenTheToolProposesNoMove_ShouldGiveTheReason(4, false); return Task.CompletedTask; }),
            ("""NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground ("node-swap")""", () => { NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground("node-swap"); return Task.CompletedTask; }),
            ("""NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground ("node-swap")""", () => { NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground("node-swap"); return Task.CompletedTask; }),
            ("""NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground ("node-ram-assigned")""", () => { NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground("node-ram-assigned"); return Task.CompletedTask; }),
            ("""NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground ("capacity-n1")""", () => { NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground("capacity-n1"); return Task.CompletedTask; }),
            ("""NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground ("capacity-ram-imbalance")""", () => { NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground("capacity-ram-imbalance"); return Task.CompletedTask; }));

        void OtherAccountsNote_WhenRootTotpLeavesOtherAccounts_ShouldSayWhatToDoWithThem()
        {
            static HealthFixDto Fix(bool rootTotp, int others, bool inactive) =>
                new() { Check = "account-2fa", Cause = "c", RootTotp = rootTotp, OtherAccountsCount = others, OtherAccounts = inactive };
            Assert.Multiple(() =>
            {
                Assert.That(HealthSolutionRules.OtherAccountsNote(Fix(true, 2, false), true), Does.Contain("2").And.Contain("Proxmox"));
                Assert.That(HealthSolutionRules.OtherAccountsNote(Fix(true, 2, true), true), Does.Contain("2").And.Contain("inactifs"));
                Assert.That(HealthSolutionRules.OtherAccountsNote(Fix(true, 0, false), true), Is.Null, "root seul");
                Assert.That(HealthSolutionRules.OtherAccountsNote(Fix(false, 2, false), true), Is.Null, "autre geste");
                Assert.That(HealthSolutionRules.OtherAccountsNote(null, true), Is.Null);
                var withoutButton = HealthSolutionRules.OtherAccountsNote(Fix(true, 2, true), false);
                Assert.That(withoutButton, Does.Contain("2").And.Contain("Proxmox").And.Not.Contain("inactifs"), "pas de renvoi à un bouton inutilisable");
            });
        }

        async Task Diagnose_WhenTheRebalanceToolProposesAMoveOrCannotBeRead_ShouldKeepTheGesture()
        {
            var tools = Substitute.For<IToolsService>();
            tools.PreviewAsync("dc1", "rebalance", null, false, false, Arg.Any<CancellationToken>()).Returns(Preview(2));
            var broken = Substitute.For<IToolsService>();
            broken.PreviewAsync("dc1", "rebalance", null, false, false, Arg.Any<CancellationToken>()).Returns<ToolPreviewDto>(_ => throw ApiException.NotFound("dc"));
            Assert.Multiple(async () =>
            {
                Assert.That((await new ExistingHealthGestures(tools).DiagnoseAsync(Context("capacity-ram-imbalance"), CancellationToken.None)).Blocker, Is.Null);
                Assert.That((await new ExistingHealthGestures(broken).DiagnoseAsync(Context(), CancellationToken.None)).Blocker, Is.Null);
                Assert.That((await new ExistingHealthGestures().DiagnoseAsync(Context(), CancellationToken.None)).Blocker, Is.Null, "sans outil : comme avant");
            });
        }

        async Task Diagnose_WhenTheRebalanceToolHasNothingToMove_ShouldBlockTheGestureWithItsReason()
        {
            var tools = Substitute.For<IToolsService>();
            tools.PreviewAsync("dc1", "rebalance", null, false, false, Arg.Any<CancellationToken>()).Returns(Preview(0));
            var diagnosis = await new ExistingHealthGestures(tools).DiagnoseAsync(Context(), CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.Blocker, Is.EqualTo(HealthSolutionRules.RebalanceBlocker(0)));
                Assert.That(diagnosis.Gesture, Is.EqualTo(HealthSolutionRules.Rebalance.Label));
            });
        }

        void RowGestureOf_WhenAnExistingGestureIsBlocked_ShouldBeBlockedNotAVerb()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthSolutionRules.RowGestureOf(new HealthFixDto { Check = "node-ram", Cause = "c", Gesture = "Rééquilibrer la RAM", Existing = true, Blocker = "Rien à déplacer" }),
                    Is.EqualTo(HealthSolutionRules.RowGesture.Blocked));
                Assert.That(HealthSolutionRules.RowGestureOf(new HealthFixDto { Check = "node-ram", Cause = "c", Gesture = "Rééquilibrer la RAM", Existing = true }),
                    Is.EqualTo(HealthSolutionRules.RowGesture.Verb));
            });
        }

        async Task Diagnose_WhenAnotherPointIsExisting_ShouldNotCallTheRebalanceTool()
        {
            var tools = Substitute.For<IToolsService>();
            var diagnosis = await new ExistingHealthGestures(tools).DiagnoseAsync(Context("node-reboot"), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.Null);
            await tools.DidNotReceiveWithAnyArgs().PreviewAsync(default!, default!, default, default, default, default);
        }

        void RebalanceBlocker_WhenTheToolProposesNoMove_ShouldGiveTheReason(int moves, bool blocked) =>
            Assert.That(HealthSolutionRules.RebalanceBlocker(moves) is not null, Is.EqualTo(blocked));

        void RebalanceBlocker_WhenAMassGestureRuns_ShouldGiveItsReasonEvenWithMoves() =>
            Assert.Multiple(() =>
            {
                Assert.That(HealthSolutionRules.RebalanceBlocker(3, "« Maintenance de pve2 » en cours sur ce cluster : un geste de masse à la fois."),
                    Is.EqualTo("« Maintenance de pve2 » en cours sur ce cluster : un geste de masse à la fois."));
                Assert.That(HealthSolutionRules.RebalanceBlocker(3, null), Is.Null);
                Assert.That(HealthSolutionRules.RebalanceBlocker(0, ""), Is.EqualTo(HealthSolutionRules.RebalanceBlocker(0)));
            });

        void NeedsDiagnosis_WhenThePointLeadsToTheRebalanceTool_ShouldReadTheDiagnosisInTheBackground(string check) =>
            Assert.That(HealthSolutionRules.NeedsDiagnosis(check, []), Is.True);
    }
}
