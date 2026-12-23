using System.Text;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>Active theme of the core pushed with the views (the whole interface in the theme): validation, splitting, storage.</summary>
[TestFixture]
public sealed class ThemePortailTests
{
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 8 8\"><circle cx=\"4\" cy=\"4\" r=\"3\"/></svg>";
    private const string Feuille = ":root[data-theme=\"dark\"]{--primary:#BF551C;}\n.marque{background:url(\"/theme-logo\") center/contain no-repeat}\n";

    private static ThemePortail Bon(string css = Feuille, string version = "v1") => new(version, css, Encoding.UTF8.GetBytes(Svg), "image/svg+xml");

    [Test]
    public void EstValide_WhenSheetOrImageCarriesAnythingExecutable_ShouldRefuseIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RegleThemePortail.EstValide(Bon()), Is.True);
            Assert.That(RegleThemePortail.EstValide(Bon("@import url(\"/theme-logo\");")), Is.False, "@import");
            Assert.That(RegleThemePortail.EstValide(Bon(".a{background:url(\"https://x.example/a.png\")}")), Is.False, "image distante");
            Assert.That(RegleThemePortail.EstValide(Bon(".a{}</style><script>")), Is.False, "balise");
            Assert.That(RegleThemePortail.EstValide(Bon(".a{background:url(\"/theme-spinner\")}")), Is.False, "adresse d'une image absente");
            Assert.That(RegleThemePortail.EstValide(Bon() with { Logo = Encoding.UTF8.GetBytes("<svg onload=\"x()\"></svg>") }), Is.False, "événement");
            Assert.That(RegleThemePortail.EstValide(Bon() with { Logo = Encoding.UTF8.GetBytes("<svg><script>x()</script></svg>") }), Is.False, "script");
            Assert.That(RegleThemePortail.EstValide(Bon() with { TypeLogo = "text/html" }), Is.False, "type");
        });
    }

    // url( in uppercase and the other functions that take an address as a string.
    [TestCase(".a{background:URL(\"https://x.example/a.png\")}")]
    [TestCase(".a{background:Url(\"//x.example/a.png\")}")]
    [TestCase(".a{background:image-set(\"https://x.example/a.png\" 1x)}")]
    [TestCase(".a{background:-webkit-image-set(\"https://x.example/a.png\" 1x)}")]
    [TestCase(".a{background:image(\"https://x.example/a.png\")}")]
    [TestCase(".a{background:src(\"https://x.example/a.png\")}")]
    public void CssValide_WhenAnAddressHidesBehindCaseOrAnotherFunction_ShouldRefuse(string css) =>
        Assert.That(RegleThemePortail.CssValide(css), Is.False);

    // An event stuck to the tag or to the previous value, without a space.
    [TestCase("<svg/onload=alert(1)></svg>")]
    [TestCase("<svg><g id=\"a\"onclick=\"x()\"/></svg>")]
    [TestCase("<svg><g id='a'onclick='x()'/></svg>")]
    public void ImageValide_WhenAnEventHandlerHasNoSpaceBeforeIt_ShouldRefuse(string svg) =>
        Assert.That(RegleThemePortail.ImageValide(Encoding.UTF8.GetBytes(svg), "image/svg+xml"), Is.False);

    // The first view does not fit next to the theme: it opens page 2, page 1 never exceeds the limit.
    [Test]
    public void Decouper_WhenTheFirstViewDoesNotFitBesideTheTheme_ShouldOpenPageTwo()
    {
        var logo = "<svg xmlns=\"http://www.w3.org/2000/svg\">" + string.Concat(Enumerable.Repeat("<g></g>", 2500)) + "</svg>";
        var theme = Bon() with { Logo = Encoding.UTF8.GetBytes(logo) };
        var serveurs = Enumerable.Range(0, 120).Select(i => new ServeurClient("s" + i, "serveur-" + i, EtatServeur.Allume, 1, 2, 3)).ToList();
        var poussee = new PousseeVues(RegleSync.Version, DateTimeOffset.UnixEpoch, [new VueClient("c1", "Client 1", serveurs)], Theme: theme);

        var decoupage = DecoupageSync.Decouper(poussee, 30_000);

        Assert.Multiple(() =>
        {
            Assert.That(decoupage.Ecartees, Is.Empty);
            Assert.That(decoupage.Pages[0].Theme, Is.Not.Null);
            Assert.That(decoupage.Pages.SelectMany(p => p.Vues).Select(v => v.Client), Is.EqualTo(new[] { "c1" }));
            Assert.That(decoupage.Pages.Select(p => SerialisationSync.Ecrire(p).Length), Is.All.LessThanOrEqualTo(30_000));
        });
    }

    [Test]
    public void Decouper_WhenThemeRidesAnOversizedPush_ShouldStayOnTheFirstPageOnly()
    {
        var serveurs = Enumerable.Range(0, 5).Select(i => new ServeurClient("s" + i, "serveur-" + i, EtatServeur.Allume, 1, 2, 3)).ToList();
        var vues = Enumerable.Range(0, 60).Select(i => new VueClient("c" + i, "Client " + i, serveurs)).ToList();

        var decoupage = DecoupageSync.Decouper(new PousseeVues(RegleSync.Version, DateTimeOffset.UnixEpoch, vues, Theme: Bon()), 20_000);

        Assert.Multiple(() =>
        {
            Assert.That(decoupage.Pages.Count, Is.GreaterThan(1));
            Assert.That(decoupage.Pages[0].Theme, Is.Not.Null);
            Assert.That(decoupage.Pages.Skip(1).Select(p => p.Theme), Is.All.Null);
            Assert.That(decoupage.Ecartees, Does.Not.Contain(DecoupageSync.ThemeEcarte));
        });
    }

    [Test]
    public void Recevoir_WhenThemePushed_ShouldKeepItAcrossARestartAndIgnoreARefusedOne()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "portail-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dossier);
        try
        {
            var magasin = new MagasinPortail(Path.Combine(dossier, "portail.db"));
            var theme = new ThemeActifPortail(magasin);
            var sync = new ServeurSync(magasin, TimeProvider.System, theme: theme);

            sync.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UnixEpoch, [], Theme: Bon()));
            sync.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UnixEpoch, [], Theme: Bon(".a{}</style>", "v2")));
            sync.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UnixEpoch, []));
            var relu = new ThemeActifPortail(magasin).Courant;

            Assert.Multiple(() =>
            {
                Assert.That(theme.Courant?.Version, Is.EqualTo("v1"), "un thème refusé ou absent laisse celui d'avant");
                Assert.That(relu?.Version, Is.EqualTo("v1"), "gardé après un redémarrage");
                Assert.That(Encoding.UTF8.GetString(relu!.Css), Does.Contain("--primary:#BF551C"));
                Assert.That(relu.TypeLogo, Is.EqualTo("image/svg+xml"));
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dossier, true);
        }
    }

    private static byte[] Police(string signature = "wOF2") => [.. Encoding.ASCII.GetBytes(signature), .. new byte[64]];

    private const string FeuillePolice = "@font-face{font-family:'Acme Sans';font-style:normal;font-weight:400;font-display:swap;src:url(\"/theme-police/0\") format('woff2');unicode-range:U+0000-00FF, U+0131}\n"
        + ":root:root{--font-sans:'Acme Sans', system-ui, sans-serif}\n";

    private static ThemePortail AvecPolice(string css = FeuillePolice, byte[]? octets = null, string type = "font/woff2") =>
        Bon(css) with { Polices = [new PoliceThemePortail(octets ?? Police(), type)] };

    [Test]
    public void EstValide_WhenTheThemeCarriesFonts_ShouldAcceptOnlyRealFontsCitedByTheirPortalAddress()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RegleThemePortail.EstValide(AvecPolice()), Is.True);
            Assert.That(RegleThemePortail.EstValide(AvecPolice(octets: Police("<htm"))), Is.False, "entête qui n'est pas celui d'une police");
            Assert.That(RegleThemePortail.EstValide(AvecPolice(octets: Police("OTTO"))), Is.False, "entête et type qui ne s'accordent pas");
            Assert.That(RegleThemePortail.EstValide(AvecPolice(type: "text/html")), Is.False, "type");
            Assert.That(RegleThemePortail.EstValide(AvecPolice(octets: [0x77, 0x4F, 0x46, 0x32])), Is.False, "trop court");
            Assert.That(RegleThemePortail.EstValide(AvecPolice(octets: [.. Police(), .. new byte[RegleThemePortail.PoliceMax]])), Is.False, "trop grosse");
            Assert.That(RegleThemePortail.EstValide(Bon(FeuillePolice.Replace("/theme-police/0", "/theme-police/3", StringComparison.Ordinal))), Is.False, "adresse d'une police absente");
            Assert.That(RegleThemePortail.EstValide(AvecPolice(FeuillePolice.Replace("/theme-police/0", "https://x.example/a.woff2", StringComparison.Ordinal))), Is.False, "police distante");
            Assert.That(RegleThemePortail.EstValide(AvecPolice(FeuillePolice.Replace("/theme-police/0", "/theme-police/../theme-logo", StringComparison.Ordinal))), Is.False, "chemin");
            Assert.That(RegleThemePortail.EstValide(AvecPolice(FeuillePolice + "@font-feature-values X{}")), Is.False, "autre règle @");
            Assert.That(RegleThemePortail.EstValide(Bon() with { Polices = [.. Enumerable.Repeat(new PoliceThemePortail(Police(), "font/woff2"), RegleThemePortail.PolicesMax + 1)] }), Is.False, "trop de polices");
        });
    }

    [Test]
    public void Recevoir_WhenThemeCarriesFonts_ShouldServeThemAndKeepThemAcrossARestart()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "portail-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dossier);
        try
        {
            var magasin = new MagasinPortail(Path.Combine(dossier, "portail.db"));
            var theme = new ThemeActifPortail(magasin);
            Assert.That(theme.Recevoir(AvecPolice()), Is.True);
            var relu = new ThemeActifPortail(magasin).Courant;
            Assert.Multiple(() =>
            {
                Assert.That(theme.Courant?.Polices, Has.Count.EqualTo(1));
                Assert.That(theme.Courant!.Polices![0].Type, Is.EqualTo("font/woff2"));
                Assert.That(relu?.Polices, Has.Count.EqualTo(1), "gardées après un redémarrage");
                Assert.That(relu!.Polices![0].Octets, Is.EqualTo(Police()));
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dossier, true);
        }
    }

    [Test]
    public void Recevoir_WhenThemeHasNoFonts_ShouldServeNoneAsBefore()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "portail-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dossier);
        try
        {
            var theme = new ThemeActifPortail(new MagasinPortail(Path.Combine(dossier, "portail.db")));
            Assert.Multiple(() =>
            {
                Assert.That(theme.Recevoir(Bon()), Is.True);
                Assert.That(theme.Courant!.Polices, Is.Null.Or.Empty);
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dossier, true);
        }
    }
}
