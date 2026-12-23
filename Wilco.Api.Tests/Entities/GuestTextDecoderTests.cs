using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Text from a Windows VM: UTF-8 redone, OEM 850 code page recognized, readable text left as is (Logs).</summary>
[TestFixture]
public sealed class GuestTextDecoderTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Repair_WhenLineIsOem850ReadAsLatin1_ShouldGiveAccentAndNonBreakingSpace", Repair_WhenLineIsOem850ReadAsLatin1_ShouldGiveAccentAndNonBreakingSpace),
            ("Repair_WhenLineIsUtf8SeenByteByByte_ShouldGiveNarrowNonBreakingSpace", Repair_WhenLineIsUtf8SeenByteByByte_ShouldGiveNarrowNonBreakingSpace),
            ("Repair_WhenOneLineIsOemAndTheNextIsUtf8_ShouldRepairEachLine", Repair_WhenOneLineIsOemAndTheNextIsUtf8_ShouldRepairEachLine),
            ("Repair_WhenOnlyNonBreakingSpaceBeforeColon_ShouldStillRepairIt", Repair_WhenOnlyNonBreakingSpaceBeforeColon_ShouldStillRepairIt),
            ("""Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged ("Service started")""", () => Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged("Service started")),
            ("""Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged ("Cr\u00E9\u00E9 \u00E0 14 h : \u00E9chec")""", () => Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged("Cr\u00E9\u00E9 \u00E0 14 h : \u00E9chec")),
            ("""Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged ("Erreur \u202F: d\u00E9j\u00E0 lisible")""", () => Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged("Erreur \u202F: d\u00E9j\u00E0 lisible")),
            ("""Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged ("")""", () => Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged("")),
            ("Repair_WhenNull_ShouldReturnEmpty", Repair_WhenNull_ShouldReturnEmpty));

        void Repair_WhenLineIsOem850ReadAsLatin1_ShouldGiveAccentAndNonBreakingSpace()
        {
            // Real bytes of the SPP service line (code page 850): É = 0x90, non-breaking space = 0xFF, seen one by one as characters.
            var raw = "\u0090chec de l'activation des licences logicielles, motif suivant\u00FF: 0xC004F074";

            Assert.That(GuestTextDecoder.Repair(raw), Is.EqualTo("\u00C9chec de l'activation des licences logicielles, motif suivant\u00A0: 0xC004F074"));
        }

        void Repair_WhenLineIsUtf8SeenByteByByte_ShouldGiveNarrowNonBreakingSpace()
        {
            // "suivant" + U+202F + ":" in UTF-8 (E2 80 AF) and "é" (C3 A9), seen byte by byte.
            var raw = "Erreur suivant\u00E2\u0080\u00AF: \u00C3\u00A9chec";

            Assert.That(GuestTextDecoder.Repair(raw), Is.EqualTo("Erreur suivant\u202F: \u00E9chec"));
        }

        void Repair_WhenOneLineIsOemAndTheNextIsUtf8_ShouldRepairEachLine()
        {
            var raw = "\u0090chec\r\n\u00C3\u00A9tat";

            Assert.That(GuestTextDecoder.Repair(raw), Is.EqualTo("\u00C9chec\r\n\u00E9tat"));
        }

        void Repair_WhenOnlyNonBreakingSpaceBeforeColon_ShouldStillRepairIt()
        {
            Assert.That(GuestTextDecoder.Repair("Le service a renvoye suivant\u00FF: erreur"), Is.EqualTo("Le service a renvoye suivant\u00A0: erreur"));
        }

        void Repair_WhenTextIsAlreadyReadable_ShouldReturnItUnchanged(string text) =>
            Assert.That(GuestTextDecoder.Repair(text), Is.EqualTo(text));

        void Repair_WhenNull_ShouldReturnEmpty() => Assert.That(GuestTextDecoder.Repair(null), Is.Empty);
    }
}
