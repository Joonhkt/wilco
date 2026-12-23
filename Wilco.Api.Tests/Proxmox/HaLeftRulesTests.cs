using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class HaLeftRulesTests
{
    private static GuestSummary Guest(int vmId, string node = "pve2", string? haState = "started") => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Name = $"vm-{vmId}", Node = node, Status = "running", HaState = haState
    };

    private static readonly GuestSummary[] _Guests = [Guest(101), Guest(102), Guest(103), Guest(104, haState: null), Guest(105, "pve1")];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Noting_WhenTheStepIsPassedWhileRunning_ShouldNoteItBeforeSettling", Noting_WhenTheStepIsPassedWhileRunning_ShouldNoteItBeforeSettling),
            ("Noting_WhenTheStepIsPassedBeforeItsTurn_ShouldNoteItThenGiveThePlace", Noting_WhenTheStepIsPassedBeforeItsTurn_ShouldNoteItThenGiveThePlace),
            ("ToMove_WhenNothingWasLeft_ShouldMoveEveryHaVmStillOnTheNode", ToMove_WhenNothingWasLeft_ShouldMoveEveryHaVmStillOnTheNode),
            ("ToMove_WhenVmsWereLeftByChoiceOrToTheHa_ShouldNeitherMoveNorBlockOnThem", ToMove_WhenVmsWereLeftByChoiceOrToTheHa_ShouldNeitherMoveNorBlockOnThem),
            ("LeftToHa_WhenVmsWereLeft_ShouldNameOnlyThoseStillRunningOnTheNode", LeftToHa_WhenVmsWereLeft_ShouldNameOnlyThoseStillRunningOnTheNode));

        void Noting_WhenTheStepIsPassedWhileRunning_ShouldNoteItBeforeSettling()
        {
            var passed = 0;
            var settledAfterNote = false;
            var pass = new JobStepPass(JobPassKind.Guest, _ => Task.FromResult(new JobPassPlace("vm-101", "?")))
            {
                Settle = (_, _) =>
                {
                    settledAfterNote = passed == 1;
                    return Task.FromResult(new JobPassPlace("vm-101", "pve2"));
                }
            }.Noting(() => passed++);

            _ = pass.Settle!(null!, CancellationToken.None).Result;

            Assert.That(settledAfterNote, Is.True);
        }

        void Noting_WhenTheStepIsPassedBeforeItsTurn_ShouldNoteItThenGiveThePlace()
        {
            var passed = 0;
            var pass = new JobStepPass(JobPassKind.Guest, _ => Task.FromResult(new JobPassPlace("vm-101", "pve2"))).Noting(() => passed++);

            var place = pass.Where(CancellationToken.None).Result;

            Assert.That((passed, place.Where), Is.EqualTo((1, "pve2")));
            Assert.That(pass.Settle, Is.Null);
        }

        void ToMove_WhenNothingWasLeft_ShouldMoveEveryHaVmStillOnTheNode()
        {
            var moves = HaLeftRules.ToMove(_Guests, "pve2", new HashSet<int>(), new HashSet<int>());

            Assert.That(moves.Select(g => g.VmId), Is.EqualTo(new[] { 101, 102, 103 }));
        }

        void ToMove_WhenVmsWereLeftByChoiceOrToTheHa_ShouldNeitherMoveNorBlockOnThem()
        {
            var moves = HaLeftRules.ToMove(_Guests, "pve2", new HashSet<int> { 101 }, new HashSet<int> { 103 });

            Assert.That(moves.Select(g => g.VmId), Is.EqualTo(new[] { 102 }), "laissée allumée, gardée ou passée : la maintenance HA la prend");
        }

        void LeftToHa_WhenVmsWereLeft_ShouldNameOnlyThoseStillRunningOnTheNode()
        {
            var left = HaLeftRules.LeftToHa(_Guests, "pve2", new HashSet<int> { 101, 105 }, new HashSet<int> { 103 });

            Assert.That(left.Select(g => g.VmId), Is.EqualTo(new[] { 101, 103 }), "105 est déjà ailleurs");
        }
    }
}
