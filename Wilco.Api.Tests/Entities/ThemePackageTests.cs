using System.IO.Compression;
using System.Text;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     .zip of a theme, untrusted input: line-by-line check, first error, refusal of any
///     file that is neither theme.json nor an image, SVG with script, path going up, value that is not a color.
/// </summary>
[TestFixture]
public sealed class ThemePackageTests
{
    private const long Max = 5 * 1024 * 1024;

    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><circle cx="5" cy="5" r="4" fill="#BF551C"/></svg>""";

    private static readonly string _Colors = """{ "primary": "#BF551C", "bg-primary": "#EDEFF2", "bg-card": "#FFFFFF", "text-primary": "#0E1A2B", "sidebar-bg": "#0E1A2B" }""";

    private static byte[] Zip(params (string Name, string Content)[] files) => Zip(files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Content))).ToArray());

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

    private static string Manifest(string? dark = null, string extra = "") =>
        $$"""{ "name": "wilco", "radius": 18, "light": {{_Colors}}, "dark": {{dark ?? _Colors}}, "logo": "logo.svg"{{extra}} }""";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Read_WhenTheLogoIsAnUnsafeSvg_ShouldRefuseIt", Read_WhenTheLogoIsAnUnsafeSvg_ShouldRefuseIt),
            ("Read_WhenDarkPrimaryIsMissing_ShouldSayItAndSplitTheColorLines", Read_WhenDarkPrimaryIsMissing_ShouldSayItAndSplitTheColorLines),
            ("Read_WhenThemeIsComplete_ShouldListColorsRadiusLogoAndBackgrounds", Read_WhenThemeIsComplete_ShouldListColorsRadiusLogoAndBackgrounds),
            ("Zip_WhenReadBack_ShouldGiveTheSameTheme", Zip_WhenReadBack_ShouldGiveTheSameTheme),
            ("Read_WhenTooLargeOrNotAZip_ShouldSayIt", Read_WhenTooLargeOrNotAZip_ShouldSayIt),
            ("""Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme ("url(javascript:alert(1))")""", () => Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme("url(javascript:alert(1))")),
            ("""Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme ("red;} body{display:none")""", () => Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme("red;} body{display:none")),
            ("""Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme ("var(--x)")""", () => Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme("var(--x)")),
            ("""Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme ("expression(alert(1))")""", () => Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme("expression(alert(1))")),
            ("Read_WhenATokenIsUnknown_ShouldRefuseTheTheme", Read_WhenATokenIsUnknown_ShouldRefuseTheTheme),
            ("Read_WhenAStyleValueIsRefused_ShouldSayWhatTheTokenExpects", Read_WhenAStyleValueIsRefused_ShouldSayWhatTheTokenExpects),
            ("""Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt ("script.js")""", () => Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt("script.js")),
            ("""Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt ("theme.css")""", () => Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt("theme.css")),
            ("""Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt ("index.html")""", () => Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt("index.html")),
            ("""Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt ("../logo.svg")""", () => Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt("../logo.svg")),
            ("""Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt ("/etc/logo.svg")""", () => Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt("/etc/logo.svg")),
            ("IsSafeSvg_WhenEntitiesStayHarmless_ShouldKeepTheSvg", IsSafeSvg_WhenEntitiesStayHarmless_ShouldKeepTheSvg),
            ("Read_WhenAPngIsNotAPng_ShouldRefuseIt", Read_WhenAPngIsNotAPng_ShouldRefuseIt),
            ("Read_WhenTheMailLogoIsGiven_ShouldAcceptOnlyALightPng", Read_WhenTheMailLogoIsGiven_ShouldAcceptOnlyALightPng),
            ("Read_WhenTheSpinnerIsGiven_ShouldAcceptOnlyASafeSvg", Read_WhenTheSpinnerIsGiven_ShouldAcceptOnlyASafeSvg),
            ("Read_WhenSpinnerMotionIsGiven_ShouldAcceptRollSpinStillOnly", Read_WhenSpinnerMotionIsGiven_ShouldAcceptRollSpinStillOnly),
            ("Read_WhenAFileUnpacksBeyondTheLimit_ShouldStop", Read_WhenAFileUnpacksBeyondTheLimit_ShouldStop),
            ("""DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem ("&#106;avascript", "javascript")""", () => DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem("&#106;avascript", "javascript")),
            ("""DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem ("&#x6a;&#X41;", "jA")""", () => DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem("&#x6a;&#X41;", "jA")),
            ("""DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem ("&amp;#58;", ":")""", () => DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem("&amp;#58;", ":")),
            ("""DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem ("&#99999999;", "\uFFFD")""", () => DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem("&#99999999;", "\uFFFD")),
            ("""DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem ("&lt;&gt;&quot;&apos;", "<>\"'")""", () => DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem("&lt;&gt;&quot;&apos;", "<>\"'")));

        void Read_WhenTheLogoIsAnUnsafeSvg_ShouldRefuseIt()
        {
            var faults = new List<string>();
            string[] table =
            [
                ("""<svg><script>alert(1)</script></svg>"""),
                ("""<svg onload="alert(1)"></svg>"""),
                ("""<svg><image href="https://evil.example/x.png"/></svg>"""),
                ("""<svg><foreignObject><div/></foreignObject></svg>"""),
                ("""<!DOCTYPE svg [<!ENTITY x "y">]><svg/>"""),
                ("""<svg><a href="&#106;avascript:alert(1)"><rect/></a></svg>"""),
                ("""<svg><a href="&#x6A;&#X61;vascript&#58;alert(1)"><rect/></a></svg>"""),
                ("""<svg><a href="&#0000106avascript:alert(1)"><rect/></a></svg>"""),
                ("""<svg><a href="java&#9;script:alert(1)"><rect/></a></svg>"""),
                ("""<svg><a href="&amp;#106;avascript:alert(1)"><rect/></a></svg>"""),
                ("""<svg><image href="&#104;ttps://evil.example/x.png"/></svg>"""),
            ];

            foreach (var svg in table)
            {
                var error = ThemePackage.Read(Zip(("theme.json", Manifest()), ("logo.svg", svg)), Max).Error;
                if (error != "logo.svg refusé : un SVG ne doit contenir ni script, ni événement, ni lien externe.")
                    faults.Add($"SVG accepté ou mal refusé : {svg} -> {error}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void Read_WhenDarkPrimaryIsMissing_ShouldSayItAndSplitTheColorLines()
        {
            var dark = """{ "bg-primary": "#121726", "bg-card": "#1A2032", "text-primary": "#F2F4F8", "sidebar-bg": "#0A1422" }""";
            var zip = Zip(("theme.json", Manifest(dark)), ("logo.svg", Svg));

            var reading = ThemePackage.Read(zip, Max);

            Assert.Multiple(() =>
            {
                Assert.That(reading.Error, Is.EqualTo("theme.json : la couleur principale du mode sombre manque."));
                Assert.That(reading.Manifest, Is.Null);
                Assert.That(reading.Name, Is.EqualTo("wilco"));
                Assert.That(reading.Lines[0], Is.EqualTo(new ThemeCheckLine { Label = "Couleurs du clair", Value = "complètes", State = ThemeCheckState.Ok }));
                Assert.That(reading.Lines[1], Is.EqualTo(new ThemeCheckLine { Label = "Couleurs du sombre", Value = "primary manque", State = ThemeCheckState.Bad }));
                Assert.That(reading.Lines[^1].Value, Is.EqualTo("aucun, facultatif"));
            });
        }

        void Read_WhenThemeIsComplete_ShouldListColorsRadiusLogoAndBackgrounds()
        {
            var zip = Zip(("theme.json", Manifest(extra: """, "backgrounds": { "login": "shapes", "dashboard": "shapes" }""")), ("logo.svg", Svg));

            var reading = ThemePackage.Read(zip, Max);

            Assert.Multiple(() =>
            {
                Assert.That(reading.Error, Is.Null);
                Assert.That(reading.Manifest!.Name, Is.EqualTo("wilco"));
                Assert.That(reading.Lines.Select(l => $"{l.Label} : {l.Value}"),
                    Is.EqualTo(new[] { "Couleurs : clair et sombre", "Arrondi des fenêtres : 18 px", "Logo : logo.svg", "Fonds : Connexion, Tableau de bord" }));
                Assert.That(reading.Files["logo.svg"].ContentType, Is.EqualTo("image/svg+xml"));
            });
        }

        void Read_WhenTheMailLogoIsGiven_ShouldAcceptOnlyALightPng()
        {
            byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
            ThemeReading Read(string name, byte[] content) =>
                ThemePackage.Read(Zip(("theme.json", Encoding.UTF8.GetBytes(Manifest(extra: $$""", "logoMail": "{{name}}" """))), ("logo.svg", Encoding.UTF8.GetBytes(Svg)), (name, content)), Max);
            var good = Read("logo-mail.png", png);

            Assert.Multiple(() =>
            {
                Assert.That(good.Error, Is.Null);
                Assert.That(good.Manifest!.LogoMail, Is.EqualTo("logo-mail.png"));
                Assert.That(good.Files["logo-mail.png"].ContentType, Is.EqualTo("image/png"));
                Assert.That(good.Lines.Select(l => l.Label), Does.Contain("Logo des mails"));
                Assert.That(Read("logo-mail.svg", Encoding.UTF8.GetBytes(Svg)).Error, Does.Contain("doit être un PNG"), "SVG refusé");
                Assert.That(Read("logo-mail.jpg", [0xFF, 0xD8, 0xFF, 0]).Error, Does.Contain("doit être un PNG"), "JPEG refusé");
                Assert.That(Read("logo-mail.png", Encoding.UTF8.GetBytes("<svg/>")).Error, Does.Contain("n'est pas une image"), "faux PNG");
                Assert.That(Read("logo-mail.png", png.Concat(new byte[ThemePackage.MaxLogoMailBytes]).ToArray()).Error, Does.Contain("pèse au plus"), "trop lourd");
                Assert.That(ThemePackage.Read(Zip(("theme.json", Manifest(extra: """, "logoMail": "logo-mail.png" """)), ("logo.svg", Svg)), Max).Error,
                    Does.Contain("logo-mail.png"), "fichier absent");
            });
        }

        void Read_WhenTheSpinnerIsGiven_ShouldAcceptOnlyASafeSvg()
        {
            string? Error(string name, string content) =>
                ThemePackage.Read(Zip(("theme.json", Manifest(extra: $$""", "spinner": "{{name}}" """)), ("logo.svg", Svg), (name, content)), Max).Error;
            var good = ThemePackage.Read(Zip(("theme.json", Manifest(extra: """, "spinner": "spinner.svg" """)), ("logo.svg", Svg), ("spinner.svg", Svg)), Max);

            Assert.Multiple(() =>
            {
                Assert.That(good.Error, Is.Null);
                Assert.That(good.Manifest!.Spinner, Is.EqualTo("spinner.svg"));
                Assert.That(good.Lines.Select(l => l.Label), Does.Contain("Indicateur de chargement"));
                Assert.That(good.Files["spinner.svg"].ContentType, Is.EqualTo("image/svg+xml"));
                Assert.That(Error("spinner.png", "\u0089PNG"), Does.Contain("doit être un SVG"), "PNG refusé : un SVG seulement");
                Assert.That(Error("spinner.svg", """<svg><script>alert(1)</script></svg>"""), Does.Contain("refusé"), "script");
                Assert.That(Error("spinner.svg", """<svg onload="alert(1)"></svg>"""), Does.Contain("refusé"), "événement");
                Assert.That(Error("spinner.svg", """<svg><foreignObject><div/></foreignObject></svg>"""), Does.Contain("refusé"), "foreignObject");
                Assert.That(Error("spinner.svg", """<svg><image href="https://evil.example/x.png"/></svg>"""), Does.Contain("refusé"), "lien externe");
                Assert.That(ThemePackage.Read(Zip(("theme.json", Manifest(extra: """, "spinner": "spinner.svg" """)), ("logo.svg", Svg)), Max).Error,
                    Does.Contain("spinner.svg"), "fichier absent");
            });
        }

        void Read_WhenSpinnerMotionIsGiven_ShouldAcceptRollSpinStillOnly()
        {
            ThemeReading Read(string motion) => ThemePackage.Read(Zip(("theme.json", Manifest(extra: $$""", "spinnerMotion": "{{motion}}" """)), ("logo.svg", Svg)), Max);

            Assert.Multiple(() =>
            {
                foreach (var motion in new[] { "roll", "spin", "still" })
                    Assert.That(Read(motion).Manifest!.SpinnerMotion, Is.EqualTo(motion));
                Assert.That(Read("SPIN").Manifest!.SpinnerMotion, Is.EqualTo("spin"), "casse ignorée");
                Assert.That(Read("wobble").Error, Does.Contain("wobble"), "mouvement inconnu refusé");
                Assert.That(Read("spin").Lines.Select(l => l.Label), Does.Contain("Mouvement de l'indicateur de chargement"));
            });
        }

        void Zip_WhenReadBack_ShouldGiveTheSameTheme()
        {
            var zip = ThemePackage.Zip(BuiltInThemes.Base, new Dictionary<string, ThemeFileDto>());

            var reading = ThemePackage.Read(zip, Max);

            Assert.Multiple(() =>
            {
                Assert.That(reading.Error, Is.Null);
                Assert.That(reading.Manifest!.Radius, Is.EqualTo(0));
                Assert.That(reading.Manifest.Sober, Is.True, "le style sobre passe par le .zip");
                Assert.That(reading.Manifest.Dark, Is.EquivalentTo(BuiltInThemes.Base.Dark));
            });
        }

        void Read_WhenTooLargeOrNotAZip_ShouldSayIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ThemePackage.Read(new byte[11], 10).Error, Does.StartWith("Fichier trop gros"));
                Assert.That(ThemePackage.Read("not a zip"u8.ToArray(), Max).Error, Is.EqualTo("Ce fichier n'est pas un .zip lisible."));
                Assert.That(ThemePackage.Read(Zip(("logo.svg", Svg)), Max).Error, Is.EqualTo("theme.json manque à la racine du .zip."));
                Assert.That(ThemePackage.Read(Zip(("theme.json", "{ nope")), Max).Error, Is.EqualTo("theme.json illisible : JSON invalide."));
            });
        }

        void Read_WhenAColorIsNotAColor_ShouldRefuseTheTheme(string value)
        {
            var light = _Colors.Replace("\"#EDEFF2\"", System.Text.Json.JsonSerializer.Serialize(value), StringComparison.Ordinal);
            var zip = Zip(("theme.json", $$"""{ "name": "X", "light": {{light}}, "dark": {{_Colors}} }"""));

            Assert.That(ThemePackage.Read(zip, Max).Error, Does.Contain("bg-primary"));
        }

        void Read_WhenAStyleValueIsRefused_ShouldSayWhatTheTokenExpects()
        {
            // The old message talked about #hex, rgb() or rgba() even for a weight, a rounding, a font or a waiting text.
            (string Token, string Value, string Expected)[] cases =
            [
                ("btn-weight", "900", "400, 500, 600 ou 700"), ("tab-radius", "999px", "de 0px à 24px"), ("field-placeholder-style", "oblique", "normal ou italic"),
                ("font-num", "Inter; background:red", "familles séparées par des virgules")
            ];
            Assert.Multiple(() =>
            {
                foreach (var (token, value, expected) in cases)
                {
                    var light = _Colors.Replace("}", $", \"{token}\": \"{value}\" }}", StringComparison.Ordinal);
                    var error = ThemePackage.Read(Zip(("theme.json", $$"""{ "name": "X", "light": {{light}}, "dark": {{_Colors}} }""")), Max).Error;

                    Assert.That(error, Does.Contain($"« {token} »").And.Contain(expected).And.Not.Contain("#hex"), token);
                }
            });
        }

        void Read_WhenATokenIsUnknown_ShouldRefuseTheTheme()
        {
            var light = _Colors.Replace("}", ", \"font-family\": \"#000\" }", StringComparison.Ordinal);
            var zip = Zip(("theme.json", $$"""{ "name": "X", "light": {{light}}, "dark": {{_Colors}} }"""));

            Assert.That(ThemePackage.Read(zip, Max).Error, Is.EqualTo("theme.json : jeton « font-family » inconnu."));
        }

        void Read_WhenTheZipHoldsARefusedFile_ShouldRefuseIt(string name)
        {
            var zip = Zip(("theme.json", Manifest()), ("logo.svg", Svg), (name, "x"));

            Assert.That(ThemePackage.Read(zip, Max).Error, Does.StartWith("Le .zip contient un fichier refusé"));
        }

        void IsSafeSvg_WhenEntitiesStayHarmless_ShouldKeepTheSvg()
        {
            var svg = """<svg xmlns="http://www.w3.org/2000/svg"><a href="#logo"><text>A &amp; B &#233;t&#xE9;</text></a></svg>""";

            Assert.That(ThemePackage.IsSafeSvg(Encoding.UTF8.GetBytes(svg)), Is.True);
        }

        void Read_WhenAPngIsNotAPng_ShouldRefuseIt()
        {
            var zip = Zip(("theme.json", Manifest().Replace("logo.svg", "logo.png", StringComparison.Ordinal)), ("logo.png", "<svg/>"));

            Assert.That(ThemePackage.Read(zip, Max).Error, Is.EqualTo("logo.png n'est pas une image .svg, .png, .jpg ou .webp valable."));
        }

        void Read_WhenAFileUnpacksBeyondTheLimit_ShouldStop()
        {
            var zip = Zip(("theme.json", Manifest()), ("logo.svg", "<svg>" + new string(' ', 100_000) + "</svg>"));

            Assert.That(ThemePackage.Read(zip, 50_000).Error, Does.StartWith("Le .zip décompressé dépasse"));
        }

        void DecodeXmlReferences_WhenTextHoldsReferences_ShouldDecodeThem(string text, string expected) =>
            Assert.That(ThemePackage.DecodeXmlReferences(text), Is.EqualTo(expected));
    }

    [TestCase("<svg:script>alert(1)</svg:script>")]
    [TestCase("<x:foreignObject><div/></x:foreignObject>")]
    [TestCase("<svg:iframe src=\"a\"/>")]
    [TestCase("<a:embed/>")]
    [TestCase("<a.b-c:object/>")]
    [TestCase("< svg:script >")]
    public void IsSafeSvg_WhenPrefixedScriptElement_ShouldBeRefused(string element) =>
        Assert.That(ThemePackage.IsSafeSvg(Encoding.UTF8.GetBytes($"<svg xmlns=\"http://www.w3.org/2000/svg\">{element}</svg>")), Is.False);
}
