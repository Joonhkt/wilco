using System.IO.Compression;
using System.Text;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Typography of a theme, untrusted input: font recognized by its header and extension, family name, strict family list and character
///     range (nothing that escapes a CSS declaration), file with a safe name; a theme without a typography block changes nothing.
/// </summary>
[TestFixture]
public sealed class ThemeTypographyRulesTests
{
    private const long Max = 5 * 1024 * 1024;

    private const string Colors = """{ "primary": "#BF551C", "bg-primary": "#EDEFF2", "bg-card": "#FFFFFF", "text-primary": "#0E1A2B", "sidebar-bg": "#0E1A2B" }""";

    private static readonly byte[] _Woff2 = [.. "wOF2"u8, .. new byte[60]];

    private static byte[] Zip(params (string Name, byte[] Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, content) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }

        return stream.ToArray();
    }

    private static byte[] Manifest(string typography) =>
        Encoding.UTF8.GetBytes($$"""{ "name": "Exemple", "light": {{Colors}}, "dark": {{Colors}}, "typography": {{typography}} }""");

    private const string Typography = """
        { "body": "'Exemple Sans', system-ui, sans-serif", "title": "'Exemple Sans'", "mono": "'Exemple Mono', monospace",
          "fonts": [ { "family": "Exemple Sans", "file": "fonts/exemple-400.woff2", "weight": 400 },
                     { "family": "Exemple Sans", "file": "fonts/exemple-600.woff2", "weight": 600, "style": "italic", "unicodeRange": "U+0000-00FF, U+0131" } ] }
        """;

    [TestCase("a.woff2", "wOF2", "font/woff2")]
    [TestCase("a.WOFF", "wOFF", "font/woff")]
    [TestCase("a.ttf", "\0\u0001\0\0", "font/ttf")]
    [TestCase("a.ttf", "true", "font/ttf")]
    [TestCase("a.otf", "OTTO", "font/otf")]
    [TestCase("a.woff", "wOF2", null)]
    [TestCase("a.woff2", "\u0089PNG", null)]
    [TestCase("a.woff2", "<svg", null)]
    [TestCase("a.svg", "wOF2", null)]
    public void FontType_WhenHeaderAndExtensionAreRead_ShouldNameOnlyARealFont(string path, string header, string? expected)
    {
        var content = Encoding.Latin1.GetBytes(header).Concat(new byte[40]).ToArray();

        Assert.That(ThemeTypographyRules.FontType(path, content), Is.EqualTo(expected));
    }

    [Test]
    public void FontType_WhenTheFileIsOnlyAHeader_ShouldRefuseIt() =>
        Assert.That(ThemeTypographyRules.FontType("a.woff2", "wOF2"u8.ToArray()), Is.Null);

    [TestCase("Exemple Sans", true)]
    [TestCase("Exemple-Mono_2.1", true)]
    [TestCase("Ex'ample", false)]
    [TestCase("Ex\"ample", false)]
    [TestCase("a;b", false)]
    [TestCase("a}b", false)]
    [TestCase("url(x)", false)]
    [TestCase(" ", false)]
    [TestCase("Abcdefghijabcdefghijabcdefghijabcdefghijk", false)]
    public void IsFamily_WhenANameIsGiven_ShouldKeepOnlyPlainNames(string name, bool expected) =>
        Assert.That(ThemeTypographyRules.IsFamily(name), Is.EqualTo(expected));

    [TestCase("U+0000-00FF, U+0131, U+2000-206F", true)]
    [TestCase("U+4??", true)]
    [TestCase("U+0000-00FF;}body{display:none", false)]
    [TestCase("url(x)", false)]
    [TestCase("", false)]
    public void IsUnicodeRange_WhenARangeIsGiven_ShouldKeepOnlyUnicodeRanges(string range, bool expected) =>
        Assert.That(ThemeTypographyRules.IsUnicodeRange(range), Is.EqualTo(expected));

    [TestCase("fonts/exemple-400.woff2", true)]
    [TestCase("fonts/a'b.woff2", false)]
    [TestCase("fonts/a\").woff2", false)]
    [TestCase("fonts/a b.woff2", false)]
    [TestCase("fonts/a.png", false)]
    public void IsFontFile_WhenAPathIsGiven_ShouldKeepOnlySafeFontNames(string path, bool expected) =>
        Assert.That(ThemeTypographyRules.IsFontFile(path), Is.EqualTo(expected));

    [Test]
    public void Read_WhenTheZipCarriesFonts_ShouldKeepTypographyAndFiles()
    {
        var zip = Zip(("theme.json", Manifest(Typography)), ("fonts/exemple-400.woff2", _Woff2), ("fonts/exemple-600.woff2", _Woff2), ("fonts/OFL.txt", "licence"u8.ToArray()));

        var reading = ThemePackage.Read(zip, Max);

        Assert.Multiple(() =>
        {
            Assert.That(reading.Error, Is.Null);
            Assert.That(reading.Files.ContainsKey("fonts/OFL.txt"), Is.False, "la licence reste dans le .zip, jamais servie");
            Assert.That(reading.Manifest!.Typography!.Body, Is.EqualTo("'Exemple Sans', system-ui, sans-serif"));
            Assert.That(reading.Manifest.Typography.Fonts, Has.Count.EqualTo(2));
            Assert.That(reading.Manifest.Typography.Fonts[1].Style, Is.EqualTo("italic"));
            Assert.That(reading.Files["fonts/exemple-400.woff2"].ContentType, Is.EqualTo("font/woff2"));
            Assert.That(reading.Lines.Single(l => l.Label == "Typographie").Value, Is.EqualTo("Exemple Sans · fichiers de police : 2"));
        });
    }

    [Test]
    public void Read_WhenThereIsNoTypography_ShouldLeaveTheThemeAsBefore()
    {
        var zip = Zip(("theme.json", Encoding.UTF8.GetBytes($$"""{ "name": "Exemple", "light": {{Colors}}, "dark": {{Colors}} }""")));

        var reading = ThemePackage.Read(zip, Max);

        Assert.Multiple(() =>
        {
            Assert.That(reading.Error, Is.Null);
            Assert.That(reading.Manifest!.Typography, Is.Null);
            Assert.That(reading.Lines.Any(l => l.Label == "Typographie"), Is.False);
            Assert.That(ThemeCss.Build(reading.Manifest, p => p), Does.Not.Contain("@font-face").And.Not.Contain("--font-title"));
        });
    }

    [TestCase("""{ "body": "'X';} body{display:none" }""")]
    [TestCase("""{ "title": "url(https://evil.example/x)" }""")]
    [TestCase("""{ "fonts": [ { "family": "X'}", "file": "fonts/exemple-400.woff2" } ] }""")]
    [TestCase("""{ "fonts": [ { "family": "X", "file": "fonts/exemple-400.woff2", "weight": 450 } ] }""")]
    [TestCase("""{ "fonts": [ { "family": "X", "file": "fonts/exemple-400.woff2", "style": "oblique;}" } ] }""")]
    [TestCase("""{ "fonts": [ { "family": "X", "file": "fonts/exemple-400.woff2", "unicodeRange": "U+0-FF;}" } ] }""")]
    [TestCase("""{ "fonts": [ { "family": "X", "file": "fonts/absent.woff2" } ] }""")]
    [TestCase("""{ "fonts": [ { "family": "X", "file": "logo.png" } ] }""")]
    public void Read_WhenTypographyIsUnsafe_ShouldRefuseTheTheme(string typography)
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var zip = Zip(("theme.json", Manifest(typography)), ("fonts/exemple-400.woff2", _Woff2), ("logo.png", png));

        var reading = ThemePackage.Read(zip, Max);

        Assert.That(reading.Error, Is.Not.Null.And.StartsWith("Typographie").Or.StartsWith("Police"));
    }

    [Test]
    public void Read_WhenAFontFileIsNotAFont_ShouldRefuseIt()
    {
        var zip = Zip(("theme.json", Manifest("""{ "fonts": [ { "family": "X", "file": "fonts/exemple-400.woff2" } ] }""")),
            ("fonts/exemple-400.woff2", "<script>alert(1)</script>"u8.ToArray()));

        Assert.That(ThemePackage.Read(zip, Max).Error, Does.StartWith("Police fonts/exemple-400.woff2"));
    }

    [Test]
    public void Css_WhenTheThemeCarriesFonts_ShouldDeclareThemAndSetTheTokens()
    {
        var reading = ThemePackage.Read(Zip(("theme.json", Manifest(Typography)), ("fonts/exemple-400.woff2", _Woff2), ("fonts/exemple-600.woff2", _Woff2)), Max);

        var css = ThemeCss.Build(reading.Manifest!, path => "/f/" + path);

        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain("@font-face{font-family:'Exemple Sans';font-style:normal;font-weight:400;font-display:swap;src:url(\"/f/fonts/exemple-400.woff2\") format('woff2')}"));
            Assert.That(css, Does.Contain("font-style:italic;font-weight:600;font-display:swap;src:url(\"/f/fonts/exemple-600.woff2\") format('woff2');unicode-range:U+0000-00FF, U+0131}"));
            Assert.That(css, Does.Contain(":root:root{--font-sans:'Exemple Sans', system-ui, sans-serif;--font-title:'Exemple Sans';--font-mono:'Exemple Mono', monospace}"));
            Assert.That(css, Does.Contain("html:root :is(h1,h2,h3,h4,h5,h6,.h1,.h2,.h3,.h4,.h5,.h6){font-family:var(--font-title)}"));
            // The mode tokens (placed after) take precedence over the typography block.
            Assert.That(css.IndexOf("--font-sans:'Exemple", StringComparison.Ordinal), Is.LessThan(css.IndexOf("@media (prefers-color-scheme: light)", StringComparison.Ordinal)));
        });
    }

    [Test]
    public void Zip_WhenReadBack_ShouldKeepTypographyAndFonts()
    {
        var reading = ThemePackage.Read(Zip(("theme.json", Manifest(Typography)), ("fonts/exemple-400.woff2", _Woff2), ("fonts/exemple-600.woff2", _Woff2)), Max);

        var again = ThemePackage.Read(ThemePackage.Zip(reading.Manifest!, reading.Files), Max);

        Assert.Multiple(() =>
        {
            Assert.That(again.Error, Is.Null);
            Assert.That(again.Manifest!.Typography, Is.EqualTo(reading.Manifest!.Typography).Using<ThemeTypography>((a, b) =>
                a.Body == b.Body && a.Title == b.Title && a.Mono == b.Mono && a.Fonts.SequenceEqual(b.Fonts)));
            Assert.That(again.Files.Keys, Is.EquivalentTo(new[] { "fonts/exemple-400.woff2", "fonts/exemple-600.woff2" }));
        });
    }

    [TestCase("'Exemple Sans', system-ui, sans-serif", "Exemple Sans")]
    [TestCase("\"Exemple Mono\", monospace", "Exemple Mono")]
    [TestCase("system-ui", "system-ui")]
    public void FirstFamily_WhenAStackIsGiven_ShouldGiveItsFirstName(string stack, string expected) =>
        Assert.That(ThemeTypographyRules.FirstFamily(stack), Is.EqualTo(expected));
}
