using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>What the portal keeps and what a stranger can make it do: files, sign-in limits, calls to the directory, certificate of the screens.</summary>
[TestFixture]
public sealed class BornesPortailTests
{
    private const string ServeurA = "AAAAAAAAAAAAAAAAAAAAAA";
    private const string ServeurB = "BBBBBBBBBBBBBBBBBBBBBB";
    private const UnixFileMode PourLuiSeul = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly DateTimeOffset _Debut = new(2026, 11, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly ConfigAnnuaire _Annuaire = new("https://contoso.ciamlogin.com/11111111-1111-1111-1111-111111111111/v2.0",
        "22222222-2222-2222-2222-222222222222", "secret-de-test", []);

    private static PousseeVues Poussee(params VueClient[] vues) => new(RegleSync.Version, _Debut, vues);

    private static VueClient Vue(string client, string serveur, string? partenaire = null) =>
        new(client, client.ToUpperInvariant(), [new ServeurClient(serveur, "srv-" + client, EtatServeur.Allume, 1, 1, 1)], Partenaire: partenaire);

    private static void Sql(string chemin, string sql)
    {
        using var cnx = new SqliteConnection($"Data Source={chemin};Pooling=False");
        cnx.Open();
        using var cmd = cnx.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Test]
    public void Magasin_WhenCreatedOrOpenedAgain_ShouldBeReadableByThePortalOnly()
    {
        if (OperatingSystem.IsWindows())
            return;
        var chemin = BasesTest.NouvelleBase();
        _ = new MagasinPortail(chemin);
        var cree = File.GetUnixFileMode(chemin);
        File.SetUnixFileMode(chemin, PourLuiSeul | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        _ = new MagasinPortail(chemin);

        Assert.That((cree, File.GetUnixFileMode(chemin)), Is.EqualTo((PourLuiSeul, PourLuiSeul)));
    }

    [Test]
    public void Magasin_WhenItsFileIsEmptied_ShouldRefuseToStartOverInSilence()
    {
        var chemin = BasesTest.NouvelleBase();
        File.WriteAllBytes(chemin, []);

        Assert.That(() => new MagasinPortail(chemin), Throws.InvalidOperationException.With.Message.Contains(chemin));
    }

    [Test]
    public void Magasin_WhenItsFileDisappearsWhileRunning_ShouldFailInsteadOfForgettingTheClosedSessions()
    {
        var chemin = BasesTest.NouvelleBase();
        var magasin = new MagasinPortail(chemin);
        magasin.FermerSession("s1", _Debut.AddHours(1), _Debut);
        File.Delete(chemin);

        Assert.That(() => magasin.SessionFermee("s1"), Throws.InstanceOf<SqliteException>());
        Assert.That(File.Exists(chemin), Is.False);
    }

    [Test]
    public void LireVue_WhenTheContentNamesAnotherClient_ShouldShowNothing()
    {
        var chemin = BasesTest.NouvelleBase();
        var magasin = new MagasinPortail(chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA, "delta"), Vue("beta", ServeurB, "delta")), _Debut);
        Sql(chemin, "UPDATE vues SET json = (SELECT json FROM vues WHERE client = 'beta') WHERE client = 'alpha'");

        Assert.Multiple(() =>
        {
            Assert.That(magasin.LireVue("alpha"), Is.Null);
            Assert.That(magasin.LireVuesPartenaire("delta").Select(v => v.Vue.Client), Is.EqualTo(new[] { "beta" }));
        });
    }

    [Test]
    public async Task Session_WhenItsKeysAreWritten_ShouldKeepThemForThePortalOnly()
    {
        if (OperatingSystem.IsWindows())
            return;
        await using var banc = await BancPortail.DemarrerAsync(_Debut, new() { ["Portail:Identite:Demo:0"] = "marie@acme|Marie|alpha" });
        await banc.Nav.GetAsync("/signin");
        var dossier = Path.Combine(banc.Dossier, "session");

        var cles = Directory.GetFiles(dossier);

        Assert.That(cles, Is.Not.Empty);
        Assert.That(cles.Select(File.GetUnixFileMode), Is.All.EqualTo(PourLuiSeul));
        Assert.That(File.GetUnixFileMode(dossier), Is.EqualTo(PourLuiSeul | UnixFileMode.UserExecute));
    }

    private static async Task<int> LireAsync(BancPortail banc, string depuis, string chemin = "/signin", string? transmise = null) =>
        (await banc.App.GetTestServer().SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Get;
            c.Request.Scheme = "https";
            c.Request.Host = new HostString("localhost");
            c.Request.Path = chemin;
            c.Connection.RemoteIpAddress = IPAddress.Parse(depuis);
            if (transmise is not null)
                c.Request.Headers["X-Forwarded-For"] = transmise;
        })).Response.StatusCode;

    [Test]
    public async Task SigninOidc_WhenOneVisitorCallsItTooOften_ShouldBeLimitedLikeSignin()
    {
        await using var banc = await BancPortail.DemarrerAsync(_Debut, []);
        for (var i = 0; i < LimiteConnexion.ParVisiteur; i++)
            Assert.That(await LireAsync(banc, "198.51.100.7", "/signin-oidc"), Is.Not.EqualTo(StatusCodes.Status429TooManyRequests));

        Assert.Multiple(async () =>
        {
            Assert.That(await LireAsync(banc, "198.51.100.7", "/signin-oidc"), Is.EqualTo(StatusCodes.Status429TooManyRequests));
            Assert.That(await LireAsync(banc, "198.51.100.7"), Is.Not.EqualTo(StatusCodes.Status429TooManyRequests), "counted apart from the sign-in page");
        });
    }

    [Test]
    public async Task Signin_WhenOneVisitorIsRefusedAgainAndAgain_ShouldNotCloseTheSignInToTheOthers()
    {
        await using var banc = await BancPortail.DemarrerAsync(_Debut, []);
        for (var i = 0; i < LimiteConnexion.Commune + 10; i++)
            await LireAsync(banc, "198.51.100.7");

        Assert.That(await LireAsync(banc, "198.51.100.8"), Is.EqualTo(StatusCodes.Status200OK));
    }

    [Test]
    public async Task Signin_WhenTheForwardedVisitorsAreMany_ShouldStillHoldTheCommonCap()
    {
        await using var banc = await BancPortail.DemarrerAsync(_Debut, []);
        for (var i = 0; i < LimiteConnexion.Commune; i++)
            await LireAsync(banc, "10.0.90.1", transmise: $"203.0.{i / 200}.{i % 200}");

        Assert.That(await LireAsync(banc, "10.0.90.1", transmise: "203.0.113.250"), Is.EqualTo(StatusCodes.Status429TooManyRequests));
    }

    [TestCase("2001:db8:1:2::5", null, false, "2001:db8:1:2::/64")]
    [TestCase("2001:db8:1:2:ffff::9", null, true, "2001:db8:1:2::/64")]
    [TestCase("10.0.90.1", "2001:db8:1:2:3::4", false, "10.0.90.1>2001:db8:1:2::/64")]
    [TestCase("::ffff:198.51.100.7", null, true, "198.51.100.7")]
    [TestCase("::1", null, false, "::1")]
    public void Cle_WhenTheVisitorIsInIpv6_ShouldCountItsNetwork(string source, string? transmise, bool regles, string attendue) =>
        Assert.That(LimiteConnexion.Cle(IPAddress.Parse(source), transmise, regles), Is.EqualTo(attendue));

    [Test]
    public async Task Annuaire_WhenItsHandlerIsBuilt_ShouldFollowNoRedirectAndNameItsSignatureAlgorithms()
    {
        await using var banc = await BancPortail.DemarrerAsync(_Debut, []);
        banc.App.Services.GetRequiredService<AnnuairePortail>().Remplacer(_Annuaire);

        var options = banc.App.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(EcransPortail.SchemaAnnuaire);

        Assert.That((options.BackchannelHttpHandler as SocketsHttpHandler)?.AllowAutoRedirect, Is.False);
        Assert.That(options.TokenValidationParameters.ValidAlgorithms,
            Is.EquivalentTo(new[] { SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.EcdsaSha256 }));
    }

    private sealed class AnnuaireInjoignable : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => throw new InvalidOperationException("IDX20803: Unable to obtain configuration");

        public void RequestRefresh()
        {
        }
    }

    [Test]
    public async Task SigninAndSignout_WhenTheDirectoryIsOutOfReach_ShouldSayItInsteadOfAnError()
    {
        await using var banc = await BancPortail.DemarrerAsync(_Debut, new() { ["Portail:Identite:Demo:0"] = "marie@acme|Marie|alpha" },
            b => b.Services.PostConfigure<OpenIdConnectOptions>(EcransPortail.SchemaAnnuaire, o => o.ConfigurationManager = new AnnuaireInjoignable()));
        await banc.Nav.GetAsync("/signin");
        var jeton = banc.Nav.Jeton();
        banc.App.Services.GetRequiredService<AnnuairePortail>().Remplacer(_Annuaire);

        var entree = await banc.Nav.GetAsync("/signin");
        var sortie = await banc.Nav.PostAsync("/signout", ("jeton", jeton));

        Assert.Multiple(() =>
        {
            Assert.That((entree.StatusCode, entree.Headers.Location?.OriginalString), Is.EqualTo((HttpStatusCode.Redirect, "/signin?m=echec")));
            Assert.That((sortie.StatusCode, sortie.Headers.Location?.OriginalString), Is.EqualTo((HttpStatusCode.Redirect, "/signin?m=sortie")));
        });
    }

    [Test]
    public void Charger_WhenTheFileCarriesAnIntermediate_ShouldKeepItForTheVisitors()
    {
        using var cleAc = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var demandeAc = new CertificateRequest("CN=intermediaire", cleAc, HashAlgorithmName.SHA256);
        demandeAc.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ac = demandeAc.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var feuille = new CertificateRequest("CN=portail.example.com", cle, HashAlgorithmName.SHA256)
            .Create(ac, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10), [1, 2, 3]);
        var dossier = Directory.CreateDirectory(BasesTest.NouvelleBase() + ".d").FullName;
        File.WriteAllText(Path.Combine(dossier, "c.crt"), feuille.ExportCertificatePem() + "\n" + ac.ExportCertificatePem());
        File.WriteAllText(Path.Combine(dossier, "c.key"), cle.ExportPkcs8PrivateKeyPem());

        var charge = ChargeurEcrans.Charger(Path.Combine(dossier, "c.crt"), Path.Combine(dossier, "c.key"));

        Assert.That(charge.Certificat?.Subject, Is.EqualTo("CN=portail.example.com"));
        Assert.That(charge.Chaine?.Select(c => c.Subject), Is.EqualTo(new[] { "CN=intermediaire" }));
    }

    [Test]
    public void Entrer_WhenOneAddressHoldsTooManyConnections_ShouldRefuseTheNextUntilOneEnds()
    {
        var limite = new ConnexionsParAdresse(2, a => a.Equals(IPAddress.Parse("10.0.90.1")));
        var une = limite.Entrer(IPAddress.Parse("2001:db8:1:2::5"));
        var deux = limite.Entrer(IPAddress.Parse("2001:db8:1:2::6"));

        Assert.Multiple(() =>
        {
            Assert.That(une, Is.Not.Null);
            Assert.That(deux, Is.Not.Null);
            Assert.That(limite.Entrer(IPAddress.Parse("2001:db8:1:2::7")), Is.Null, "same network");
            Assert.That(limite.Entrer(IPAddress.Parse("198.51.100.7")), Is.Not.Null, "another visitor");
            Assert.That(Enumerable.Range(0, 5).Select(_ => limite.Entrer(IPAddress.Parse("10.0.90.1"))), Is.All.Not.Null, "a proxy speaks for many people");
        });
        une!.Dispose();
        une.Dispose();
        Assert.That(limite.Entrer(IPAddress.Parse("2001:db8:1:2::7")), Is.Not.Null);
        Assert.That(limite.Entrer(IPAddress.Parse("2001:db8:1:2::8")), Is.Null);
    }
}
