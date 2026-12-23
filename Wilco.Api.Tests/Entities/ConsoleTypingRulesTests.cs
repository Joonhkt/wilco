using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Type" the clipboard into the VNC console: text → keystrokes.</summary>
[TestFixture]
public sealed class ConsoleTypingRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Keysyms_WhenAscii_ShouldUseCharacterCodes", Keysyms_WhenAscii_ShouldUseCharacterCodes),
            ("Keysyms_WhenLatin1AndUnicode_ShouldMapLatin1DirectlyAndOthersTo0x01000000", Keysyms_WhenLatin1AndUnicode_ShouldMapLatin1DirectlyAndOthersTo0x01000000),
            ("Keysyms_WhenTrailingNewline_ShouldNotEndWithEnter", Keysyms_WhenTrailingNewline_ShouldNotEndWithEnter),
            ("Keysyms_WhenNewlineAndTabInside_ShouldSendEnterAndTab", Keysyms_WhenNewlineAndTabInside_ShouldSendEnterAndTab),
            ("Keysyms_WhenNothingToType_ShouldBeEmpty (null)", () => Keysyms_WhenNothingToType_ShouldBeEmpty(null)),
            ("""Keysyms_WhenNothingToType_ShouldBeEmpty ("")""", () => Keysyms_WhenNothingToType_ShouldBeEmpty("")),
            ("""Keysyms_WhenNothingToType_ShouldBeEmpty ("\n")""", () => Keysyms_WhenNothingToType_ShouldBeEmpty("\n")));

        void Keysyms_WhenAscii_ShouldUseCharacterCodes() =>
            Assert.That(ConsoleTypingRules.Keysyms("aB 1"), Is.EqualTo(new[] { 0x61, 0x42, 0x20, 0x31 }));

        void Keysyms_WhenLatin1AndUnicode_ShouldMapLatin1DirectlyAndOthersTo0x01000000() =>
            Assert.That(ConsoleTypingRules.Keysyms("é€"), Is.EqualTo(new[] { 0xe9, 0x01000000 + 0x20ac }));

        void Keysyms_WhenTrailingNewline_ShouldNotEndWithEnter() =>
            Assert.That(ConsoleTypingRules.Keysyms("ls -l\r\n"), Is.EqualTo(new[] { 0x6c, 0x73, 0x20, 0x2d, 0x6c }));

        void Keysyms_WhenNewlineAndTabInside_ShouldSendEnterAndTab() =>
            Assert.That(ConsoleTypingRules.Keysyms("a\r\nb\tc"), Is.EqualTo(new[] { 0x61, 0xff0d, 0x62, 0xff09, 0x63 }));

        void Keysyms_WhenNothingToType_ShouldBeEmpty(string? text) => Assert.That(ConsoleTypingRules.Keysyms(text), Is.Empty);
    }
}
