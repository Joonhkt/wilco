using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ToolStepsTests
{
    /// <summary>Evacuate: one choice (node), no target.</summary>
    private static ToolStepInput Evacuate(bool datacenter = false, bool choice = false) => new(true, false, datacenter, choice, false);

    /// <summary>Move disks: source and target.</summary>
    private static ToolStepInput DiskMove(bool datacenter = false, bool choice = false, bool target = false) => new(true, true, datacenter, choice, target);

    /// <summary>Rebalance, Automatic start…: neither choice nor target.</summary>
    private static ToolStepInput Rebalance(bool datacenter = false) => new(false, false, datacenter, false, false);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Initial_WhenADirectLinkFillsEverything_ShouldOpenThePreview", Initial_WhenADirectLinkFillsEverything_ShouldOpenThePreview),
            ("Views_WhenTheChoiceIsOpen_ShouldFoldDoneStepsAndGreyOutTheNextOnes", Views_WhenTheChoiceIsOpen_ShouldFoldDoneStepsAndGreyOutTheNextOnes),
            ("Views_WhenThePreviewIsOpen_ShouldShowTheOptionsAsDone", Views_WhenThePreviewIsOpen_ShouldShowTheOptionsAsDone),
            ("Kinds_WhenToolHasAChoice_ShouldNumberDatacenterChoiceOptionsAndPreview", Kinds_WhenToolHasAChoice_ShouldNumberDatacenterChoiceOptionsAndPreview),
            ("Kinds_WhenToolHasATarget_ShouldAskItAfterTheChoice", Kinds_WhenToolHasATarget_ShouldAskItAfterTheChoice),
            ("Views_WhenOptionsAreOpen_ShouldOfferThePreviewAsReady", Views_WhenOptionsAreOpen_ShouldOfferThePreviewAsReady),
            ("Kinds_WhenToolHasNoChoice_ShouldSkipTheChoiceStep", Kinds_WhenToolHasNoChoice_ShouldSkipTheChoiceStep),
            ("Initial_WhenNothingIsChosen_ShouldOpenTheDatacenterStep", Initial_WhenNothingIsChosen_ShouldOpenTheDatacenterStep),
            ("Initial_WhenOnlyTheDatacenterIsChosen_ShouldOpenTheChoiceStep", Initial_WhenOnlyTheDatacenterIsChosen_ShouldOpenTheChoiceStep),
            ("Initial_WhenTheTargetIsMissing_ShouldOpenTheTargetStep", Initial_WhenTheTargetIsMissing_ShouldOpenTheTargetStep),
            ("Next_WhenToolHasOptions_ShouldOpenThemBeforeThePreview", Next_WhenToolHasOptions_ShouldOpenThemBeforeThePreview),
            ("Next_WhenToolHasNoOptions_ShouldGoStraightToThePreview", Next_WhenToolHasNoOptions_ShouldGoStraightToThePreview),
            ("Next_WhenTheDatacenterIsChosen_ShouldOpenTheChoice", Next_WhenTheDatacenterIsChosen_ShouldOpenTheChoice),
            ("Next_WhenTheSourceIsChosen_ShouldOpenTheTarget", Next_WhenTheSourceIsChosen_ShouldOpenTheTarget),
            ("Open_WhenTheWantedStepIsNotReachable_ShouldOpenTheFirstMissingOne", Open_WhenTheWantedStepIsNotReachable_ShouldOpenTheFirstMissingOne),
            ("Reachable_WhenTheStepIsNotPartOfTheTool_ShouldBeFalse", Reachable_WhenTheStepIsNotPartOfTheTool_ShouldBeFalse));

        void Initial_WhenADirectLinkFillsEverything_ShouldOpenThePreview()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ToolSteps.Initial(Evacuate(datacenter: true, choice: true)), Is.EqualTo(ToolStepKind.Preview));
                Assert.That(ToolSteps.Initial(Rebalance(datacenter: true)), Is.EqualTo(ToolStepKind.Preview));
            });
        }

        void Views_WhenTheChoiceIsOpen_ShouldFoldDoneStepsAndGreyOutTheNextOnes()
        {
            var views = ToolSteps.Views(Evacuate(datacenter: true), ToolStepKind.Choice);

            Assert.That(views.Select(v => (v.Number, v.State)), Is.EqualTo(new[]
            {
                (1, ToolStepState.Done), (2, ToolStepState.Current), (3, ToolStepState.Locked), (4, ToolStepState.Locked)
            }));
        }

        void Views_WhenThePreviewIsOpen_ShouldShowTheOptionsAsDone()
        {
            var views = ToolSteps.Views(Rebalance(datacenter: true), ToolStepKind.Preview);

            Assert.That(views.Select(v => (v.Kind, v.Number, v.State)), Is.EqualTo(new[]
            {
                (ToolStepKind.Datacenter, 1, ToolStepState.Done), (ToolStepKind.Options, 2, ToolStepState.Done), (ToolStepKind.Preview, 3, ToolStepState.Current)
            }));
        }

        void Kinds_WhenToolHasAChoice_ShouldNumberDatacenterChoiceOptionsAndPreview()
        {
            Assert.That(ToolSteps.Kinds(Evacuate()),
                Is.EqualTo(new[] { ToolStepKind.Datacenter, ToolStepKind.Choice, ToolStepKind.Options, ToolStepKind.Preview }));
        }

        void Kinds_WhenToolHasATarget_ShouldAskItAfterTheChoice()
        {
            Assert.That(ToolSteps.Kinds(DiskMove()),
                Is.EqualTo(new[] { ToolStepKind.Datacenter, ToolStepKind.Choice, ToolStepKind.Target, ToolStepKind.Options, ToolStepKind.Preview }));
        }

        void Views_WhenOptionsAreOpen_ShouldOfferThePreviewAsReady()
        {
            var views = ToolSteps.Views(Evacuate(datacenter: true, choice: true), ToolStepKind.Options);

            Assert.That(views.Select(v => v.State), Is.EqualTo(new[] { ToolStepState.Done, ToolStepState.Done, ToolStepState.Current, ToolStepState.Ready }));
        }

        void Kinds_WhenToolHasNoChoice_ShouldSkipTheChoiceStep()
        {
            Assert.That(ToolSteps.Kinds(Rebalance()), Is.EqualTo(new[] { ToolStepKind.Datacenter, ToolStepKind.Options, ToolStepKind.Preview }));
        }

        void Initial_WhenNothingIsChosen_ShouldOpenTheDatacenterStep()
        {
            Assert.That(ToolSteps.Initial(Evacuate()), Is.EqualTo(ToolStepKind.Datacenter));
        }

        void Initial_WhenOnlyTheDatacenterIsChosen_ShouldOpenTheChoiceStep()
        {
            Assert.That(ToolSteps.Initial(Evacuate(datacenter: true)), Is.EqualTo(ToolStepKind.Choice));
        }

        void Initial_WhenTheTargetIsMissing_ShouldOpenTheTargetStep()
        {
            Assert.That(ToolSteps.Initial(DiskMove(datacenter: true, choice: true)), Is.EqualTo(ToolStepKind.Target));
        }

        void Next_WhenToolHasOptions_ShouldOpenThemBeforeThePreview()
        {
            Assert.That(ToolSteps.Next(ToolStepKind.Choice, Evacuate(datacenter: true, choice: true), hasOptions: true), Is.EqualTo(ToolStepKind.Options));
        }

        void Next_WhenToolHasNoOptions_ShouldGoStraightToThePreview()
        {
            Assert.That(ToolSteps.Next(ToolStepKind.Datacenter, Rebalance(datacenter: true), hasOptions: false), Is.EqualTo(ToolStepKind.Preview));
        }

        void Next_WhenTheDatacenterIsChosen_ShouldOpenTheChoice()
        {
            Assert.That(ToolSteps.Next(ToolStepKind.Datacenter, Evacuate(datacenter: true), hasOptions: true), Is.EqualTo(ToolStepKind.Choice));
        }

        void Next_WhenTheSourceIsChosen_ShouldOpenTheTarget()
        {
            Assert.That(ToolSteps.Next(ToolStepKind.Choice, DiskMove(datacenter: true, choice: true), hasOptions: true), Is.EqualTo(ToolStepKind.Target));
        }

        void Open_WhenTheWantedStepIsNotReachable_ShouldOpenTheFirstMissingOne()
        {
            Assert.That(ToolSteps.Open(ToolStepKind.Preview, Evacuate(datacenter: true)), Is.EqualTo(ToolStepKind.Choice));
        }

        void Reachable_WhenTheStepIsNotPartOfTheTool_ShouldBeFalse()
        {
            Assert.That(ToolSteps.Reachable(ToolStepKind.Target, Evacuate(datacenter: true, choice: true)), Is.False);
        }
    }
}
