using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Paste" in the VNC console: text → keys of the keyboard of the VM, never a wrong text.</summary>
[TestFixture]
public sealed class ConsoleTypingRulesTests
{
    private static readonly ConsoleKeyboard _French = new() { Layout = "fr", Windows = false };

    /// <summary>What the VM reads: the key, its Shift or its AltGr, a dead key then the next one.</summary>
    private static string Read(IReadOnlyList<KeyPress> keys, KeyboardLayout layout, bool windows)
    {
        var text = "";
        char? dead = null;
        foreach (var key in keys)
        {
            var place = Array.IndexOf(KeyboardLayouts.Codes, key.Code);
            var read = key.Code switch
            {
                "Space" => ' ', "Enter" => '\n', "Tab" => '\t', _ => (key.AltGr ? windows ? layout.WindowsAltGr : layout.LinuxAltGr : key.Shift ? layout.Shift : layout.Plain)[place]
            };
            if (read is >= '\u0300' and <= '\u036f')
                dead = read;
            else if (dead is { } accent)
                (text, dead) = (text + (read == ' ' ? accent switch { '\u0300' => "`", '\u0302' => "^", '\u0303' => "~", _ => "?" } : $"{read}{accent}".Normalize()), null);
            else
                text += read;
        }

        return text + dead;
    }

    [Test]
    public void Plan_ForEachKeyboard_ShouldGiveBackEveryPrintableCharacter([Values] bool windows, [ValueSource(typeof(KeyboardLayouts), nameof(KeyboardLayouts.Names))] string name)
    {
        var layout = KeyboardLayouts.Find(name)!;
        var ascii = string.Concat(Enumerable.Range(' ', 95).Select(c => (char)c));
        // The usual French keyboards of Linux do not have it at the same place.
        if (name == "fr" && !windows)
            ascii = ascii.Replace("`", "", StringComparison.Ordinal);
        // The only key of a Belgian Windows for it cannot be reached through QEMU.
        if (name == "fr-be" && windows)
            ascii = ascii.Replace("\\", "", StringComparison.Ordinal);
        // Beyond ASCII: what the keyboard engraves, and what its dead keys compose.
        var text = ascii + name switch { "en-us" => "", "en-gb" => "£€", "de" => "€äöüßÄéèÂÊû", _ => "€éèàçÂÊîôûëü" } + "\ta\nb";

        var plan = ConsoleTypingRules.Plan(text, new ConsoleKeyboard { Layout = name, Windows = windows });

        Assert.Multiple(() =>
        {
            Assert.That(new[] { layout.Plain, layout.Shift, layout.LinuxAltGr, layout.WindowsAltGr }.Select(r => r.Length), Has.All.EqualTo(KeyboardLayouts.Codes.Length));
            Assert.That(plan.Missing, Is.Empty);
            Assert.That(Read(plan.Keys, layout, windows), Is.EqualTo(text));
        });
    }

    /// <summary>Known keys, written here by hand: the tables are not only right with themselves.</summary>
    [TestCase("en-us", "A!@", "Shift+KeyA Shift+Digit1 Shift+Digit2")]
    [TestCase("en-gb", "\"@£€", "Shift+Digit2 Shift+Quote Shift+Digit3 AltGr+Digit4")]
    [TestCase("fr", "aA1&@€ê", "KeyQ Shift+KeyQ Shift+Digit1 Digit1 AltGr+Digit0 AltGr+KeyE BracketLeft KeyE")]
    [TestCase("fr-be", "m!@{[", "Semicolon Digit8 AltGr+Digit2 AltGr+Digit9 AltGr+BracketLeft")]
    [TestCase("fr-ch", "zé!@^", "KeyY Semicolon Shift+BracketRight AltGr+Digit2 Equal Space")]
    [TestCase("de", "yß/@^", "KeyZ Minus Shift+Digit7 AltGr+KeyQ Backquote Space")]
    public void Plan_ShouldPressTheKeyWithItsShiftOrAltGr(string layout, string text, string keys)
    {
        var plan = ConsoleTypingRules.Plan(text + "\r\n", new ConsoleKeyboard { Layout = layout });

        Assert.That(string.Join(' ', plan.Keys.Select(k => $"{(k.Shift ? "Shift+" : "")}{(k.AltGr ? "AltGr+" : "")}{k.Code}")), Is.EqualTo(keys), "without Enter at the end");
    }

    [Test]
    public void Plan_ShouldNameTheKeysLikeTheKeymapOfQemu()
    {
        // With a "keyboard" on the VM, QEMU looks for the keysym in its own keymap: dead keys are "^" there on fr, "dead_circumflex" on fr-be.
        Assert.Multiple(() =>
        {
            Assert.That(ConsoleTypingRules.Plan("Aê€", _French).Keys.Select(k => k.Keysym), Is.EqualTo(new[] { 'A', '^', 'e', 0x20ac }));
            Assert.That(ConsoleTypingRules.Plan("ê", new ConsoleKeyboard { Layout = "fr-be" }).Keys.Select(k => k.Keysym), Is.EqualTo(new[] { 0xfe52, 'e' }));
        });
    }

    /// <summary>Played through the keymaps of QEMU 9.2 and 11.2: "{" itself leads there to Digit7 on fr-be, empty under Windows, and "&gt;" releases another key.</summary>
    [TestCase("fr-be", '{', 'ç', 'ç')]
    [TestCase("fr-be", '[', 0xfe52, 0xfe52)]
    [TestCase("fr-ch", '|', '7', '7')]
    [TestCase("fr-ch", '}', 0xfe55, '$')]
    [TestCase("fr", '>', '>', '<')]
    [TestCase("fr", '€', 0x20ac, 'e')]
    [TestCase("de", '°', '°', '^')]
    public void Plan_WhenTheKeymapOfQemuLeadsElsewhere_ShouldPressAndReleaseTheRightKey(string layout, char character, int pressed, int released)
    {
        var key = ConsoleTypingRules.Plan(character.ToString(), new ConsoleKeyboard { Layout = layout, Windows = true }).Keys.Single();

        Assert.That((key.Keysym, key.Release), Is.EqualTo((pressed, released)));
    }

    [Test]
    public void Plan_WhenACharacterHasNoSureKey_ShouldTypeNothingAndNameItAlone()
    {
        var plan = ConsoleTypingRules.Plan("Sécret œÉ\u00a0É`1", _French);
        var unknownSystem = ConsoleTypingRules.Plan("a~b", new ConsoleKeyboard { Layout = "fr" });

        Assert.Multiple(() =>
        {
            Assert.That((plan.Keys.Count, plan.Refusal), Is.EqualTo((0, ConsoleTypingRefusal.MissingKeys)));
            Assert.That(plan.Missing, Is.EqualTo(new[] { "`", "U+00A0", "É", "œ" }), "each once, sorted: not their place in a password");
            Assert.That(ConsoleTypingRules.Plan("x\u0302a", _French).Missing, Is.EqualTo(new[] { "U+0302" }), "an accent alone never goes to the next letter");
            Assert.That(unknownSystem.Missing, Is.EqualTo(new[] { "~" }), "a dead key under Windows, not under Linux");
            Assert.That(ConsoleTypingRules.Plan("a", new ConsoleKeyboard { Layout = "da" }).Refusal, Is.EqualTo(ConsoleTypingRefusal.UnknownLayout));
            Assert.That(ConsoleTypingRules.Plan("a", new ConsoleKeyboard()).Refusal, Is.EqualTo(ConsoleTypingRefusal.UnreadLayout));
            Assert.That(ConsoleTypingRules.Plan("a", null).Refusal, Is.EqualTo(ConsoleTypingRefusal.UnreadLayout));
        });
    }

    [Test]
    public void Plan_WhenTheScreenDoesNotGoThroughQemu_ShouldSendTheCharactersAsTheyAre()
    {
        var plan = ConsoleTypingRules.Plan("Aé€œ\r\nb\tc\n", new ConsoleKeyboard { ByKeysym = true });

        Assert.That(plan.Keys, Is.EqualTo(new[] { 0x41, 0xe9, 0x010020ac, 0x01000153, 0xff0d, 0x62, 0xff09, 0x63 }.Select(k => new KeyPress(k))));
    }

    [Test]
    public void Layout_ShouldComeFromTheVmThenTheDatacenterThenEnUs()
    {
        static Dictionary<string, string> Vm(string key = "name", string value = "web", string osType = "l26") => new() { ["ostype"] = osType, [key] = value };

        Assert.Multiple(() =>
        {
            Assert.That(KeyboardLayouts.Of(GuestType.Qemu, Vm("keyboard", "de"), true, "fr"), Is.EqualTo(new ConsoleKeyboard { Layout = "de", Windows = false }));
            Assert.That(KeyboardLayouts.Of(GuestType.Qemu, Vm(osType: "win11"), true, "fr"), Is.EqualTo(new ConsoleKeyboard { Layout = "fr", Windows = true }));
            Assert.That(KeyboardLayouts.Of(GuestType.Qemu, Vm(osType: "other"), true, null), Is.EqualTo(new ConsoleKeyboard { Layout = "en-us" }));
            Assert.That(KeyboardLayouts.Of(GuestType.Qemu, Vm(), false, null).Layout, Is.Null, "datacenter not read: no guess");
            Assert.That(KeyboardLayouts.Of(GuestType.Qemu, null, true, "fr").Layout, Is.Null, "VM not read: no guess");
            Assert.That(KeyboardLayouts.Of(GuestType.Qemu, Vm("vga", "serial0"), true, "fr"), Is.EqualTo(new ConsoleKeyboard { ByKeysym = true }));
            Assert.That(KeyboardLayouts.Of(GuestType.Lxc, null, false, null), Is.EqualTo(new ConsoleKeyboard { ByKeysym = true }));
        });
    }
}
