using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ToolHaMaintenanceTests
{
    private static ToolPreviewDto Preview(bool inMaintenance = false, bool haManaged = true) => new()
    {
        Tool = ToolIds.Evacuate, Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test), NodeHaMaintenance = inMaintenance,
        NodeHaManaged = haManaged
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Step_WhenTheJobIsPlanned_ShouldMatchTheNodeState", Step_WhenTheJobIsPlanned_ShouldMatchTheNodeState),
            ("Seen_WhenTheLrmStateIsRead_ShouldDetectTheEntryAndTheExit", Seen_WhenTheLrmStateIsRead_ShouldDetectTheEntryAndTheExit),
            ("Seen_WhenTheHaIsUnreadableOrTheNodeIsMissing_ShouldDetectNothing", Seen_WhenTheHaIsUnreadableOrTheNodeIsMissing_ShouldDetectNothing),
            ("Offer_WhenEvacuatingANodeWithHaGuests_ShouldBeOfferedUnchecked", Offer_WhenEvacuatingANodeWithHaGuests_ShouldBeOfferedUnchecked),
            ("Offer_WhenTheNodeIsAlreadyInHaMaintenance_ShouldBeGreyedOutWithTheReason", Offer_WhenTheNodeIsAlreadyInHaMaintenance_ShouldBeGreyedOutWithTheReason),
            ("Offer_WhenNoGuestOfTheNodeIsUnderHa_ShouldBeGreyedOutLikeTheMaintenanceWizard", Offer_WhenNoGuestOfTheNodeIsUnderHa_ShouldBeGreyedOutLikeTheMaintenanceWizard),
            ("Offer_WhenReturningToANodeInHaMaintenance_ShouldBeCheckedByDefault", Offer_WhenReturningToANodeInHaMaintenance_ShouldBeCheckedByDefault),
            ("Offer_WhenThePreviewIsNotLoadedYet_ShouldBeVisibleButGreyedOut", Offer_WhenThePreviewIsNotLoadedYet_ShouldBeVisibleButGreyedOut),
            ("Offer_WhenReturningToANodeOutOfHaMaintenance_ShouldBeHidden", Offer_WhenReturningToANodeOutOfHaMaintenance_ShouldBeHidden),
            ("Offer_WhenTheToolHasNoHaMaintenance_ShouldBeHidden (ToolIds.Onboot)", () => Offer_WhenTheToolHasNoHaMaintenance_ShouldBeHidden(ToolIds.Onboot)),
            ("Offer_WhenTheToolHasNoHaMaintenance_ShouldBeHidden (ToolIds.Rebalance)", () => Offer_WhenTheToolHasNoHaMaintenance_ShouldBeHidden(ToolIds.Rebalance)),
            ("Offer_WhenTheToolHasNoHaMaintenance_ShouldBeHidden (ToolIds.DiskMove)", () => Offer_WhenTheToolHasNoHaMaintenance_ShouldBeHidden(ToolIds.DiskMove)),
            ("Offer_WhenNoNodeIsChosen_ShouldBeHidden", Offer_WhenNoNodeIsChosen_ShouldBeHidden),
            ("Effective_WhenTheBoxIsGreyedOut_ShouldNeverBeChecked", Effective_WhenTheBoxIsGreyedOut_ShouldNeverBeChecked),
            ("Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault (null, false)", () => Assert.That(Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault(null, false), Is.EqualTo(false))),
            ("Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault (null, true)", () => Assert.That(Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault(null, true), Is.EqualTo(true))),
            ("Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault (true, false)", () => Assert.That(Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault(true, false), Is.EqualTo(true))),
            ("Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault (false, true)", () => Assert.That(Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault(false, true), Is.EqualTo(false))));

        void Step_WhenTheJobIsPlanned_ShouldMatchTheNodeState()
        {
            (string tool, bool requested, bool inMaintenance, bool haManaged, ToolHaStep expected)[] table =
            [
                (ToolIds.Evacuate, false, false, true, ToolHaStep.None),
                (ToolIds.Evacuate, true, false, true, ToolHaStep.Enable),
                (ToolIds.Evacuate, true, true, true, ToolHaStep.AlreadyOn),
                (ToolIds.Evacuate, true, false, false, ToolHaStep.NotNeeded),
                (ToolIds.ReturnGuests, true, true, false, ToolHaStep.Disable),
                (ToolIds.ReturnGuests, true, false, true, ToolHaStep.NotInMaintenance),
                (ToolIds.ReturnGuests, false, true, true, ToolHaStep.None),
                (ToolIds.Onboot, true, true, true, ToolHaStep.None),
            ];
            var fautes = new List<string>();
            foreach (var (tool, requested, inMaintenance, haManaged, expected) in table)
                try { Step_WhenTheJobIsPlanned_ShouldMatchTheNodeStateCas(tool, requested, inMaintenance, haManaged, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({tool}, {requested}, {inMaintenance}, {haManaged}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Seen_WhenTheLrmStateIsRead_ShouldDetectTheEntryAndTheExit()
        {
            (string state, bool maintenance, bool attendu)[] table =
            [
                ("maintenance", true, true),
                ("active", true, false),
                ("active", false, true),
                ("idle", false, true),
                ("maintenance", false, false),
                ("unknown", false, false),
            ];
            var fautes = new List<string>();
            foreach (var (state, maintenance, attendu) in table)
                try { Assert.That(Seen_WhenTheLrmStateIsRead_ShouldDetectTheEntryAndTheExitCas(state, maintenance), Is.EqualTo(attendu)); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({state}, {maintenance}, {attendu}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Seen_WhenTheHaIsUnreadableOrTheNodeIsMissing_ShouldDetectNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ToolHaMaintenance.Seen(null, "pve-node-03", maintenance: true), Is.False);
                Assert.That(ToolHaMaintenance.Seen(null, "pve-node-03", maintenance: false), Is.False, "HA illisible : pas une sortie constatée");
                Assert.That(ToolHaMaintenance.Seen(new Dictionary<string, string> { ["pve-node-01"] = "active" }, "pve-node-03", maintenance: false), Is.False);
            });
        }

        void Offer_WhenEvacuatingANodeWithHaGuests_ShouldBeOfferedUnchecked()
        {
            var offer = ToolHaMaintenance.Offer(ToolIds.Evacuate, "pve-node-03", Preview());

            Assert.Multiple(() =>
            {
                Assert.That(offer is { Visible: true, Enabled: true, Default: false }, Is.True);
                Assert.That(offer.Hint, Does.Contain("ha-manager crm-command node-maintenance enable pve-node-03"));
            });
        }

        void Offer_WhenTheNodeIsAlreadyInHaMaintenance_ShouldBeGreyedOutWithTheReason()
        {
            var offer = ToolHaMaintenance.Offer(ToolIds.Evacuate, "pve-node-03", Preview(inMaintenance: true));

            Assert.Multiple(() =>
            {
                Assert.That(offer is { Visible: true, Enabled: false }, Is.True);
                Assert.That(offer.Hint, Does.Contain("déjà en maintenance HA"));
            });
        }

        void Offer_WhenNoGuestOfTheNodeIsUnderHa_ShouldBeGreyedOutLikeTheMaintenanceWizard()
        {
            var offer = ToolHaMaintenance.Offer(ToolIds.Evacuate, "pve-node-03", Preview(haManaged: false));

            Assert.Multiple(() =>
            {
                Assert.That(offer.Enabled, Is.False);
                Assert.That(offer.Hint, Does.Contain("maintenance HA inutile"));
            });
        }

        void Offer_WhenReturningToANodeInHaMaintenance_ShouldBeCheckedByDefault()
        {
            var offer = ToolHaMaintenance.Offer(ToolIds.ReturnGuests, "pve-node-03", Preview(inMaintenance: true));

            Assert.Multiple(() =>
            {
                Assert.That(offer is { Visible: true, Enabled: true, Default: true }, Is.True);
                Assert.That(offer.Hint, Does.Contain("node-maintenance disable pve-node-03"));
            });
        }

        void Offer_WhenThePreviewIsNotLoadedYet_ShouldBeVisibleButGreyedOut()
        {
            Assert.That(ToolHaMaintenance.Offer(ToolIds.Evacuate, "pve-node-03", null) is { Visible: true, Enabled: false, Hint: null }, Is.True);
        }

        void Offer_WhenReturningToANodeOutOfHaMaintenance_ShouldBeHidden()
        {
            Assert.That(ToolHaMaintenance.Offer(ToolIds.ReturnGuests, "pve-node-03", Preview()), Is.EqualTo(ToolHaOffer.Hidden));
        }

        void Offer_WhenTheToolHasNoHaMaintenance_ShouldBeHidden(string tool)
        {
            Assert.That(ToolHaMaintenance.Offer(tool, "pve-node-03", Preview(inMaintenance: true)).Visible, Is.False);
        }

        void Offer_WhenNoNodeIsChosen_ShouldBeHidden()
        {
            Assert.That(ToolHaMaintenance.Offer(ToolIds.Evacuate, null, Preview()).Visible, Is.False);
        }

        void Effective_WhenTheBoxIsGreyedOut_ShouldNeverBeChecked()
        {
            Assert.That(ToolHaMaintenance.Effective(new ToolHaOffer(true, false, true, null), true), Is.False);
        }

        bool Effective_WhenTheBoxIsEnabled_ShouldFollowTheChoiceThenTheDefault(bool? chosen, bool byDefault) =>
            ToolHaMaintenance.Effective(new ToolHaOffer(true, true, byDefault, null), chosen);
    }

    private static void Step_WhenTheJobIsPlanned_ShouldMatchTheNodeStateCas(string tool, bool requested, bool inMaintenance, bool haManaged, ToolHaStep expected)
    {
        Assert.That(ToolHaMaintenance.Step(tool, requested, inMaintenance, haManaged), Is.EqualTo(expected));
    }

    private static bool Seen_WhenTheLrmStateIsRead_ShouldDetectTheEntryAndTheExitCas(string state, bool maintenance) =>
        ToolHaMaintenance.Seen(new Dictionary<string, string> { ["pve-node-03"] = state, ["pve-node-01"] = "maintenance" }, "pve-node-03", maintenance);
}
