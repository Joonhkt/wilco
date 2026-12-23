using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NodeDetailSetupRulesTests
{
    private static HostSetupLine Line(HostSetupState state, HostSetupAction action) => new(state, action);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Done_ShouldCountConfiguredLinesOnly", Done_ShouldCountConfiguredLinesOnly),
            ("DoneOnceRead_WhenAReadIsPending_ShouldShowNoCount", DoneOnceRead_WhenAReadIsPending_ShouldShowNoCount),
            ("SshKey_WhenNoKey_ShouldBeToDoWithAdd", SshKey_WhenNoKey_ShouldBeToDoWithAdd),
            ("SshKey_WhenNeverTriedOnTheNode_ShouldBeToCheckWithFix (null)", () => SshKey_WhenNeverTriedOnTheNode_ShouldBeToCheckWithFix(null)),
            ("SshKey_WhenNeverTriedOnTheNode_ShouldBeToCheckWithFix (NodeSshScriptState.Unknown)", () => SshKey_WhenNeverTriedOnTheNode_ShouldBeToCheckWithFix(NodeSshScriptState.Unknown)),
            ("SshKey_WhenTriedOnTheNode_ShouldBeConfigured (NodeSshScriptState.Current)", () => SshKey_WhenTriedOnTheNode_ShouldBeConfigured(NodeSshScriptState.Current)),
            ("SshKey_WhenTriedOnTheNode_ShouldBeConfigured (NodeSshScriptState.SelfUpdate)", () => SshKey_WhenTriedOnTheNode_ShouldBeConfigured(NodeSshScriptState.SelfUpdate)),
            ("SshKey_WhenTriedOnTheNode_ShouldBeConfigured (NodeSshScriptState.Reinstall)", () => SshKey_WhenTriedOnTheNode_ShouldBeConfigured(NodeSshScriptState.Reinstall)),
            ("Script_WhenTheKeyDoesNotWorkYet_ShouldBeToDoWithoutAction (false, NodeSshScriptState.Current)", () => Script_WhenTheKeyDoesNotWorkYet_ShouldBeToDoWithoutAction(false, NodeSshScriptState.Current)),
            ("Script_WhenTheKeyDoesNotWorkYet_ShouldBeToDoWithoutAction (true, null)", () => Script_WhenTheKeyDoesNotWorkYet_ShouldBeToDoWithoutAction(true, null)),
            ("Script_WhenTheKeyDoesNotWorkYet_ShouldBeToDoWithoutAction (true, NodeSshScriptState.Unknown)", () => Script_WhenTheKeyDoesNotWorkYet_ShouldBeToDoWithoutAction(true, NodeSshScriptState.Unknown)),
            ("Script_WhenTheKeyWorks_ShouldFollowTheScriptState (NodeSshScriptState.SelfUpdate, HostSetupState.Late, HostSetupAction.Update)", () => Script_WhenTheKeyWorks_ShouldFollowTheScriptState(NodeSshScriptState.SelfUpdate, HostSetupState.Late, HostSetupAction.Update)),
            ("Script_WhenTheKeyWorks_ShouldFollowTheScriptState (NodeSshScriptState.Reinstall, HostSetupState.ToCheck, HostSetupAction.Fix)", () => Script_WhenTheKeyWorks_ShouldFollowTheScriptState(NodeSshScriptState.Reinstall, HostSetupState.ToCheck, HostSetupAction.Fix)),
            ("Script_WhenTheNodeRefusedThePty_ShouldBeToCheckWithFix", Script_WhenTheNodeRefusedThePty_ShouldBeToCheckWithFix),
            ("Script_WhenTheKeyWorks_ShouldFollowTheScriptState (NodeSshScriptState.Current, HostSetupState.Configured, HostSetupAction.None)", () => Script_WhenTheKeyWorks_ShouldFollowTheScriptState(NodeSshScriptState.Current, HostSetupState.Configured, HostSetupAction.None)),
            ("Script_WhenTheKeyWorks_ShouldFollowTheScriptState (NodeSshScriptState.Newer, HostSetupState.Configured, HostSetupAction.None)", () => Script_WhenTheKeyWorks_ShouldFollowTheScriptState(NodeSshScriptState.Newer, HostSetupState.Configured, HostSetupAction.None)),
            ("Card_WhenNoCard_ShouldBeToDoWithAdd", Card_WhenNoCard_ShouldBeToDoWithAdd),
            ("Card_WhenSavedButUnreachable_ShouldStayToCheckWithFix", Card_WhenSavedButUnreachable_ShouldStayToCheckWithFix),
            ("Card_WhenRead_ShouldBeConfigured", Card_WhenRead_ShouldBeConfigured),
            ("Firmwares_WhenTheCardIsNotRead_ShouldBeToDoWithoutAction (false, false)", () => Firmwares_WhenTheCardIsNotRead_ShouldBeToDoWithoutAction(false, false)),
            ("Firmwares_WhenTheCardIsNotRead_ShouldBeToDoWithoutAction (true, false)", () => Firmwares_WhenTheCardIsNotRead_ShouldBeToDoWithoutAction(true, false)),
            ("Firmwares_WhenIpmi_ShouldBeConfiguredSinceItDoesNotReadThem", Firmwares_WhenIpmi_ShouldBeConfiguredSinceItDoesNotReadThem),
            ("Firmwares_WhenSomeOutdated_ShouldBeLateWithUpdate", Firmwares_WhenSomeOutdated_ShouldBeLateWithUpdate),
            ("Firmwares_WhenAllCurrent_ShouldBeConfigured", Firmwares_WhenAllCurrent_ShouldBeConfigured),
            ("Setting_WhenAlignedWithTheOtherNodes_ShouldBeConfigured", Setting_WhenAlignedWithTheOtherNodes_ShouldBeConfigured),
            ("Setting_WhenDifferentAndFixable_ShouldBeToCheckWithFix", Setting_WhenDifferentAndFixable_ShouldBeToCheckWithFix),
            ("Setting_WhenUnreadableOrNotFixableHere_ShouldBeToDoWithoutAction", Setting_WhenUnreadableOrNotFixableHere_ShouldBeToDoWithoutAction),
            ("Card_WhenHardwareNotReadYet_ShouldBeNull", Card_WhenHardwareNotReadYet_ShouldBeNull),
            ("Setting_WhenNotReadYet_ShouldBeNull", Setting_WhenNotReadYet_ShouldBeNull),
            ("Lines_ShouldCountTheSevenLinesOfTheZone", Lines_ShouldCountTheSevenLinesOfTheZone));

        void DoneOnceRead_WhenAReadIsPending_ShouldShowNoCount() => Assert.Multiple(() =>
        {
            Assert.That(NodeDetailSetupRules.DoneOnceRead(true, Line(HostSetupState.Configured, HostSetupAction.None), null), Is.Null, "« 2 sur 7 » jamais montré en cours");
            Assert.That(NodeDetailSetupRules.DoneOnceRead(false, Line(HostSetupState.Configured, HostSetupAction.None), null), Is.EqualTo(1), "tout lu (échec compris)");
        });

        void Done_ShouldCountConfiguredLinesOnly() =>
            Assert.That(NodeDetailSetupRules.Done(Line(HostSetupState.Configured, HostSetupAction.None), Line(HostSetupState.Late, HostSetupAction.Update), null,
                Line(HostSetupState.Configured, HostSetupAction.None)), Is.EqualTo(2));

        void SshKey_WhenNoKey_ShouldBeToDoWithAdd() =>
            Assert.That(NodeDetailSetupRules.SshKey(false, NodeSshScriptState.Current), Is.EqualTo(Line(HostSetupState.ToDo, HostSetupAction.Add)));

        void SshKey_WhenNeverTriedOnTheNode_ShouldBeToCheckWithFix(NodeSshScriptState? host) =>
            Assert.That(NodeDetailSetupRules.SshKey(true, host), Is.EqualTo(Line(HostSetupState.ToCheck, HostSetupAction.Fix)));

        void SshKey_WhenTriedOnTheNode_ShouldBeConfigured(NodeSshScriptState host) =>
            Assert.That(NodeDetailSetupRules.SshKey(true, host).State, Is.EqualTo(HostSetupState.Configured));

        void Script_WhenTheKeyDoesNotWorkYet_ShouldBeToDoWithoutAction(bool hasKey, NodeSshScriptState? host) =>
            Assert.That(NodeDetailSetupRules.Script(hasKey, host), Is.EqualTo(Line(HostSetupState.ToDo, HostSetupAction.None)));

        void Script_WhenTheKeyWorks_ShouldFollowTheScriptState(NodeSshScriptState host, HostSetupState state, HostSetupAction action) =>
            Assert.That(NodeDetailSetupRules.Script(true, host), Is.EqualTo(Line(state, action)));

        // Script up to date, but authorized_keys line without "pty": the shell falls back to the login, key to paste again.
        void Script_WhenTheNodeRefusedThePty_ShouldBeToCheckWithFix()
        {
            Assert.That(NodeDetailSetupRules.Script(true, NodeSshScriptState.Current, ptyRefused: true), Is.EqualTo(Line(HostSetupState.ToCheck, HostSetupAction.Fix)));
            Assert.That(NodeDetailSetupRules.Script(true, NodeSshScriptState.Current).State, Is.EqualTo(HostSetupState.Configured));
        }

        void Card_WhenNoCard_ShouldBeToDoWithAdd() =>
            Assert.That(NodeDetailSetupRules.Card(false, false), Is.EqualTo(Line(HostSetupState.ToDo, HostSetupAction.Add)));

        void Card_WhenSavedButUnreachable_ShouldStayToCheckWithFix() =>
            Assert.That(NodeDetailSetupRules.Card(true, false), Is.EqualTo(Line(HostSetupState.ToCheck, HostSetupAction.Fix)));

        void Card_WhenRead_ShouldBeConfigured() =>
            Assert.That(NodeDetailSetupRules.Card(true, true), Is.EqualTo(Line(HostSetupState.Configured, HostSetupAction.None)));

        void Firmwares_WhenTheCardIsNotRead_ShouldBeToDoWithoutAction(bool hasCard, bool read) =>
            Assert.That(NodeDetailSetupRules.Firmwares(hasCard, read, false, 3), Is.EqualTo(Line(HostSetupState.ToDo, HostSetupAction.None)));

        void Firmwares_WhenIpmi_ShouldBeConfiguredSinceItDoesNotReadThem() =>
            Assert.That(NodeDetailSetupRules.Firmwares(true, true, true, 0)!.State, Is.EqualTo(HostSetupState.Configured));

        void Firmwares_WhenSomeOutdated_ShouldBeLateWithUpdate() =>
            Assert.That(NodeDetailSetupRules.Firmwares(true, true, false, 2), Is.EqualTo(Line(HostSetupState.Late, HostSetupAction.Update)));

        void Firmwares_WhenAllCurrent_ShouldBeConfigured() =>
            Assert.That(NodeDetailSetupRules.Firmwares(true, true, false, 0)!.State, Is.EqualTo(HostSetupState.Configured));

        void Setting_WhenAlignedWithTheOtherNodes_ShouldBeConfigured() =>
            Assert.That(NodeDetailSetupRules.Setting(NodeCheckState.Ok), Is.EqualTo(Line(HostSetupState.Configured, HostSetupAction.None)));

        void Setting_WhenDifferentAndFixable_ShouldBeToCheckWithFix() =>
            Assert.That(NodeDetailSetupRules.Setting(NodeCheckState.Fix), Is.EqualTo(Line(HostSetupState.ToCheck, HostSetupAction.Fix)));

        void Setting_WhenUnreadableOrNotFixableHere_ShouldBeToDoWithoutAction() =>
            Assert.That(NodeDetailSetupRules.Setting(NodeCheckState.Later), Is.EqualTo(Line(HostSetupState.ToDo, HostSetupAction.None)));

        void Card_WhenHardwareNotReadYet_ShouldBeNull() => Assert.That(NodeDetailSetupRules.Card(null, false), Is.Null);

        void Setting_WhenNotReadYet_ShouldBeNull() => Assert.That(NodeDetailSetupRules.Setting(null), Is.Null);

        void Lines_ShouldCountTheSevenLinesOfTheZone() => Assert.That(NodeDetailSetupRules.Lines, Is.EqualTo(7));
    }
}
