using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ActionWordsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ActionWords_WhenActionIsGiven_ShouldReturnCurrentLabelIconToneAndDanger", ActionWords_WhenActionIsGiven_ShouldReturnCurrentLabelIconToneAndDanger),
            ("ActionWords_WhenWarning_ShouldReturnCurrentTexts", ActionWords_WhenWarning_ShouldReturnCurrentTexts),
            ("Of_WhenEachPowerAction_ShouldGiveOneDistinctName", Of_WhenEachPowerAction_ShouldGiveOneDistinctName),
            ("""InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord (GuestStatuses.Running, 0L, "En marche")""", () => InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord(GuestStatuses.Running, 0L, "En marche")),
            ("""InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord (GuestStatuses.Stopped, 0L, "Arrêtée")""", () => InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord(GuestStatuses.Stopped, 0L, "Arrêtée")),
            ("""InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord (GuestStatuses.Suspended, 0L, "Suspendue")""", () => InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord(GuestStatuses.Suspended, 0L, "Suspendue")),
            ("""InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord (GuestStatuses.Unknown, 0L, "Nœud injoignable")""", () => InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord(GuestStatuses.Unknown, 0L, "Nœud injoignable")),
            ("""InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord ("prelaunch", 0L, "prelaunch")""", () => InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord("prelaunch", 0L, "prelaunch")));

        void ActionWords_WhenActionIsGiven_ShouldReturnCurrentLabelIconToneAndDanger()
        {
            var fautes = new List<string>();
            foreach (var (action, label, tone, danger, warned, groupDanger) in ActionWords_WhenActionIsGiven_ShouldReturnCurrentLabelIconToneAndDangerCases)
            {
                try { Check(action, label, tone, danger, warned, groupDanger); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({action}, {label}, {tone}, {danger}, {warned}, {groupDanger}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(PowerAction action, string label, ActionTone tone, bool danger, bool warned, bool groupDanger)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(ActionWords.Of(action), Is.EqualTo(label));
                    Assert.That(ActionWords.Icon(action), Is.EqualTo(CommandIcons.Power(action)));
                    Assert.That(ActionWords.Tone(action), Is.EqualTo(tone));
                    Assert.That(ActionWords.Danger(action), Is.EqualTo(danger));
                    Assert.That(ActionWords.Danger(action, group: true), Is.EqualTo(groupDanger));
                    Assert.That(ActionWords.Warning(action, group: true), warned ? Is.Not.Empty : Is.Empty);
                });
            }
        }

        void ActionWords_WhenWarning_ShouldReturnCurrentTexts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ActionWords.Warning(PowerAction.Stop), Is.EqualTo(Messages.Ui_Power_StopWarning));
                Assert.That(ActionWords.Warning(PowerAction.Reset), Is.EqualTo(Messages.Ui_Power_ResetWarning));
                Assert.That(ActionWords.Warning(PowerAction.Shutdown), Is.EqualTo(Messages.Ui_Power_ShutdownInfo));
                Assert.That(ActionWords.Warning(PowerAction.Suspend), Is.EqualTo(Messages.Ui_Power_SuspendInfo));
                Assert.That(ActionWords.Warning(PowerAction.Suspend, group: true), Is.Empty);
                Assert.That(ActionWords.Warning(PowerAction.Start), Is.Empty);
                Assert.That(ActionWords.Warning(PowerAction.Reboot), Is.Empty);
            });
        }

        void Of_WhenEachPowerAction_ShouldGiveOneDistinctName()
        {
            var names = Enum.GetValues<PowerAction>().Select(ActionWords.Of).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(ActionWords.Of(PowerAction.Stop), Is.EqualTo(Messages.Power_Stop));
                Assert.That(names, Is.Unique);
                Assert.That(names, Has.None.Empty);
            });
        }

        void InventoryStatusLabel_ShouldCapitalizeTheGuestStatusWord(string status, long uptime, string expected) =>
            Assert.That(InventoryFigures.StatusLabel(status, uptime, null), Is.EqualTo(expected));
    }

    private static readonly (PowerAction action, string label, ActionTone tone, bool danger, bool warned, bool groupDanger)[] ActionWords_WhenActionIsGiven_ShouldReturnCurrentLabelIconToneAndDangerCases =
    [
        (PowerAction.Start, "Démarrer", ActionTone.Green, false, false, false),
        (PowerAction.Shutdown, "Éteindre", ActionTone.Red, true, true, true),
        (PowerAction.Stop, "Forcer l'arrêt", ActionTone.Red, true, true, true),
        (PowerAction.Reboot, "Redémarrer", ActionTone.Yellow, true, false, true),
        (PowerAction.Reset, "Réinitialiser", ActionTone.Red, true, true, true),
        (PowerAction.Suspend, "Suspendre", ActionTone.Neutral, false, false, true),
        (PowerAction.Resume, "Reprendre", ActionTone.Neutral, false, false, true),
    ];
}
