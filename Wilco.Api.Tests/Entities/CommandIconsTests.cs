using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class CommandIconsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Power_WhenStartShutdownOrStop_ShouldGiveTheCommandIcons", Power_WhenStartShutdownOrStop_ShouldGiveTheCommandIcons),
            ("LaboPower_WhenEachAction_ShouldGiveTheIconOfTheSameVmAction", LaboPower_WhenEachAction_ShouldGiveTheIconOfTheSameVmAction),
            ("Constants_WhenShownBeforeAButtonText_ShouldNeverBeAPlus", Constants_WhenShownBeforeAButtonText_ShouldNeverBeAPlus),
            ("Power_WhenEachAction_ShouldGiveADistinctBootstrapIcon", Power_WhenEachAction_ShouldGiveADistinctBootstrapIcon),
            ("Power_WhenShutdownOrReboot_ShouldDifferFromForcedStopAndRefresh", Power_WhenShutdownOrReboot_ShouldDifferFromForcedStopAndRefresh));

        void Power_WhenStartShutdownOrStop_ShouldGiveTheCommandIcons()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CommandIcons.Power(PowerAction.Start), Is.EqualTo("bi-play-fill"));
                Assert.That(CommandIcons.Power(PowerAction.Shutdown), Is.EqualTo("bi-stop-fill"));
                Assert.That(CommandIcons.Power(PowerAction.Reboot), Is.EqualTo("bi-arrow-repeat"));
                Assert.That(CommandIcons.Power(PowerAction.Stop), Is.EqualTo(CommandIcons.Stop));
            });
        }

        void LaboPower_WhenEachAction_ShouldGiveTheIconOfTheSameVmAction()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CommandIcons.LaboPower(LaboPowerAction.Start), Is.EqualTo(CommandIcons.Power(PowerAction.Start)));
                Assert.That(CommandIcons.LaboPower(LaboPowerAction.Shutdown), Is.EqualTo(CommandIcons.Power(PowerAction.Shutdown)));
                Assert.That(CommandIcons.LaboPower(LaboPowerAction.Reboot), Is.EqualTo(CommandIcons.Power(PowerAction.Reboot)));
                Assert.That(CommandIcons.LaboPower(LaboPowerAction.Stop), Is.EqualTo(CommandIcons.Power(PowerAction.Stop)));
            });
        }

        void Constants_WhenShownBeforeAButtonText_ShouldNeverBeAPlus()
        {
            // Command icons precede the text of confirmation buttons (btn-cmd): never a "+" in front of a button.
            var icons = typeof(CommandIcons).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue()!)
                .ToList();

            Assert.That(icons, Is.Not.Empty);
            Assert.That(icons, Has.None.StartsWith("bi-plus"));
        }

        void Power_WhenEachAction_ShouldGiveADistinctBootstrapIcon()
        {
            var icons = Enum.GetValues<PowerAction>().Select(CommandIcons.Power).ToList();

            Assert.That(icons, Is.Unique);
            Assert.That(icons, Has.All.StartsWith("bi-"));
        }

        void Power_WhenShutdownOrReboot_ShouldDifferFromForcedStopAndRefresh()
        {
            // Clean shutdown and forced stop are not confused; "Reboot" does not look like the "Refresh" of the same page.
            Assert.That(CommandIcons.Power(PowerAction.Shutdown), Is.Not.EqualTo(CommandIcons.Power(PowerAction.Stop)));
            Assert.That(CommandIcons.Power(PowerAction.Reboot), Is.Not.EqualTo(CommandIcons.Refresh));
        }
    }
}
