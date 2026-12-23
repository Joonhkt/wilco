using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Automatic console: mode opened first, fallback, verdict of the timeout.</summary>
[TestFixture]
public sealed class ConsoleModeRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("VgaIsSerial_ShouldReadTheDisplayType", VgaIsSerial_ShouldReadTheDisplayType),
            ("Next_ShouldGiveTheModeAfterTheFailedOneAndNothingAfterTheLast", Next_ShouldGiveTheModeAfterTheFailedOneAndNothingAfterTheLast),
            ("OnDelayElapsed_ShouldFailVncWithoutImageAndKeepAQuietOpenTerminal", OnDelayElapsed_ShouldFailVncWithoutImageAndKeepAQuietOpenTerminal),
            ("Available_ShouldOfferTheTerminalOfAVmOnlyWithASerialPort", Available_ShouldOfferTheTerminalOfAVmOnlyWithASerialPort),
            ("Order_WhenTheGuestIsAContainer_ShouldOpenTheTerminalThenVnc", Order_WhenTheGuestIsAContainer_ShouldOpenTheTerminalThenVnc),
            ("Order_WhenTheVmHasNoSerialPort_ShouldOnlyOpenVnc", Order_WhenTheVmHasNoSerialPort_ShouldOnlyOpenVnc),
            ("Order_WhenTheVmHasASerialPort_ShouldOpenVncThenTheTerminal", Order_WhenTheVmHasASerialPort_ShouldOpenVncThenTheTerminal),
            ("Order_WhenTheVmScreenIsItsSerialPort_ShouldOpenTheTerminalFirst", Order_WhenTheVmScreenIsItsSerialPort_ShouldOpenTheTerminalFirst),
            ("Order_WhenThePersonForcesAMode_ShouldTryItAlone (GuestType.Lxc, false, ConsoleMode.Vnc)", () => Order_WhenThePersonForcesAMode_ShouldTryItAlone(GuestType.Lxc, false, ConsoleMode.Vnc)),
            ("Order_WhenThePersonForcesAMode_ShouldTryItAlone (GuestType.Lxc, false, ConsoleMode.Terminal)", () => Order_WhenThePersonForcesAMode_ShouldTryItAlone(GuestType.Lxc, false, ConsoleMode.Terminal)),
            ("Order_WhenThePersonForcesAMode_ShouldTryItAlone (GuestType.Qemu, true, ConsoleMode.Terminal)", () => Order_WhenThePersonForcesAMode_ShouldTryItAlone(GuestType.Qemu, true, ConsoleMode.Terminal)),
            ("Order_WhenThePersonForcesAMode_ShouldTryItAlone (GuestType.Qemu, true, ConsoleMode.Vnc)", () => Order_WhenThePersonForcesAMode_ShouldTryItAlone(GuestType.Qemu, true, ConsoleMode.Vnc)),
            ("Order_WhenThePersonForcesAModeTheVmDoesNotHave_ShouldKeepTheAutomaticOrder", Order_WhenThePersonForcesAModeTheVmDoesNotHave_ShouldKeepTheAutomaticOrder),
            ("""HasSerial_ShouldReadTheSerial0Value ("socket", true)""", () => HasSerial_ShouldReadTheSerial0Value("socket", true)),
            ("""HasSerial_ShouldReadTheSerial0Value ("/dev/ttyS0", true)""", () => HasSerial_ShouldReadTheSerial0Value("/dev/ttyS0", true)),
            ("""HasSerial_ShouldReadTheSerial0Value ("", false)""", () => HasSerial_ShouldReadTheSerial0Value("", false)),
            ("""HasSerial_ShouldReadTheSerial0Value ("  ", false)""", () => HasSerial_ShouldReadTheSerial0Value("  ", false)),
            ("HasSerial_ShouldReadTheSerial0Value (null, false)", () => HasSerial_ShouldReadTheSerial0Value(null, false)));

        void VgaIsSerial_ShouldReadTheDisplayType()
        {
            var fautes = new List<string>();
            foreach (var (vga, expected) in VgaIsSerial_ShouldReadTheDisplayTypeCases)
            {
                try { Check(vga, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({vga}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? vga, bool expected)
            {
                Assert.That(ConsoleModeRules.VgaIsSerial(vga), Is.EqualTo(expected));
            }
        }

        void Next_ShouldGiveTheModeAfterTheFailedOneAndNothingAfterTheLast()
        {
            ConsoleMode[] order = [ConsoleMode.Terminal, ConsoleMode.Vnc];

            Assert.Multiple(() =>
            {
                Assert.That(ConsoleModeRules.Next(order, ConsoleMode.Terminal), Is.EqualTo(ConsoleMode.Vnc));
                Assert.That(ConsoleModeRules.Next(order, ConsoleMode.Vnc), Is.Null, "tout a été essayé");
                Assert.That(ConsoleModeRules.Next([ConsoleMode.Vnc], ConsoleMode.Vnc), Is.Null, "mode forcé : pas de repli");
                Assert.That(ConsoleModeRules.Next([ConsoleMode.Vnc], ConsoleMode.Terminal), Is.Null, "mode hors liste");
            });
        }

        void OnDelayElapsed_ShouldFailVncWithoutImageAndKeepAQuietOpenTerminal()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConsoleModeRules.OnDelayElapsed(ConsoleMode.Vnc, socketOpen: true), Is.EqualTo(ConsoleAttempt.Failed), "VNC sans première image");
                Assert.That(ConsoleModeRules.OnDelayElapsed(ConsoleMode.Vnc, socketOpen: false), Is.EqualTo(ConsoleAttempt.Failed));
                Assert.That(ConsoleModeRules.OnDelayElapsed(ConsoleMode.Terminal, socketOpen: true), Is.EqualTo(ConsoleAttempt.Ready), "port série muet");
                Assert.That(ConsoleModeRules.OnDelayElapsed(ConsoleMode.Terminal, socketOpen: false), Is.EqualTo(ConsoleAttempt.Failed), "fermé avant le premier octet");
            });
        }

        void Available_ShouldOfferTheTerminalOfAVmOnlyWithASerialPort()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConsoleModeRules.Available(GuestType.Lxc, false), Has.Count.EqualTo(2));
                Assert.That(ConsoleModeRules.Available(GuestType.Qemu, true), Has.Count.EqualTo(2));
                Assert.That(ConsoleModeRules.Available(GuestType.Qemu, false), Is.EqualTo(new[] { ConsoleMode.Vnc }));
            });
        }

        void Order_WhenTheGuestIsAContainer_ShouldOpenTheTerminalThenVnc()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConsoleModeRules.Order(GuestType.Lxc, hasSerial: false, vgaIsSerial: false), Is.EqualTo(new[] { ConsoleMode.Terminal, ConsoleMode.Vnc }));
                Assert.That(ConsoleModeRules.Order(GuestType.Lxc, hasSerial: true, vgaIsSerial: true), Is.EqualTo(new[] { ConsoleMode.Terminal, ConsoleMode.Vnc }),
                    "un conteneur ignore serial0 et vga");
            });
        }

        void Order_WhenTheVmHasNoSerialPort_ShouldOnlyOpenVnc()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConsoleModeRules.Order(GuestType.Qemu, hasSerial: false, vgaIsSerial: false), Is.EqualTo(new[] { ConsoleMode.Vnc }));
                Assert.That(ConsoleModeRules.Order(GuestType.Qemu, hasSerial: false, vgaIsSerial: true), Is.EqualTo(new[] { ConsoleMode.Vnc }),
                    "pas de terminal sans port série, même si vga le nomme");
            });
        }

        void Order_WhenTheVmHasASerialPort_ShouldOpenVncThenTheTerminal()
        {
            Assert.That(ConsoleModeRules.Order(GuestType.Qemu, hasSerial: true, vgaIsSerial: false), Is.EqualTo(new[] { ConsoleMode.Vnc, ConsoleMode.Terminal }));
        }

        void Order_WhenTheVmScreenIsItsSerialPort_ShouldOpenTheTerminalFirst()
        {
            Assert.That(ConsoleModeRules.Order(GuestType.Qemu, hasSerial: true, vgaIsSerial: true), Is.EqualTo(new[] { ConsoleMode.Terminal, ConsoleMode.Vnc }));
        }

        void Order_WhenThePersonForcesAMode_ShouldTryItAlone(GuestType type, bool hasSerial, ConsoleMode forced)
        {
            Assert.That(ConsoleModeRules.Order(type, hasSerial, vgaIsSerial: false, forced), Is.EqualTo(new[] { forced }), "sans repli");
        }

        void Order_WhenThePersonForcesAModeTheVmDoesNotHave_ShouldKeepTheAutomaticOrder()
        {
            Assert.That(ConsoleModeRules.Order(GuestType.Qemu, hasSerial: false, vgaIsSerial: false, ConsoleMode.Terminal), Is.EqualTo(new[] { ConsoleMode.Vnc }));
        }

        void HasSerial_ShouldReadTheSerial0Value(string? serial0, bool expected)
        {
            Assert.That(ConsoleModeRules.HasSerial(serial0), Is.EqualTo(expected));
        }
    }

    private static readonly (string? vga, bool expected)[] VgaIsSerial_ShouldReadTheDisplayTypeCases =
    [
        ("serial0", true),
        ("type=serial0", true),
        ("serial1,memory=16", true),
        ("type=serial2,clipboard=vnc", true),
        ("std", false),
        ("qxl,memory=32", false),
        ("memory=16,type=serial0", false),
        ("", false),
        (null, false),
    ];
}
