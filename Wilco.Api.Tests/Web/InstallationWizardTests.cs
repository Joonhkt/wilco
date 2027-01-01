extern alias WilcoWeb;

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using FirstLaunchForm = WilcoWeb::Wilco.Services.Auth.FirstLaunchForm;
using InstallationStepRules = WilcoWeb::Wilco.Services.Auth.InstallationStepRules;
using InstallationUploads = WilcoWeb::Wilco.Services.Auth.InstallationUploads;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     First-installation wizard on the interface side: supplied certificate, reserve of files and secrets (never in the page), check of
///     each screen, and page guards (base theme only, never a native list, colours as tokens).
/// </summary>
[TestFixture]
public sealed partial class InstallationWizardTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (byte[] Pfx, byte[] CertPem, byte[] KeyPem) Certificate(DateTimeOffset notBefore, DateTimeOffset notAfter, string? pfxPassword = "pfx-pass")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=wilco.example.com", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(notBefore, notAfter);
        return (certificate.Export(X509ContentType.Pfx, pfxPassword), Encoding.ASCII.GetBytes(certificate.ExportCertificatePem()), Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem()));
    }

    /// <summary>The login proposed by default is reserved: "Finish" would refuse it. The person chooses theirs.</summary>
    [Test]
    public void FirstLaunch_WhenNothingIsTyped_ShouldProposeNoLogin() => Assert.That(FirstLaunchForm.From(new FirstLaunchDefaultsDto(), null).Login, Is.Empty);

    [Test]
    public void Read_WhenPfxWithItsPassword_ShouldGiveAPfxWithAFreshPassword()
    {
        var (pfx, _, _) = Certificate(_Now.AddDays(-1), _Now.AddDays(90));

        var reading = InstallationCertificate.Read(pfx, null, "pfx-pass", _Now);

        Assert.Multiple(() =>
        {
            Assert.That(reading.Ok, Is.True, reading.Error);
            Assert.That(reading.Password, Is.Not.EqualTo("pfx-pass").And.Length.GreaterThan(20), "mot de passe tiré au hasard, pas celui du fichier envoyé");
            Assert.That(reading.Subject, Does.Contain("wilco.example.com"));
            using var again = X509CertificateLoader.LoadPkcs12(reading.Pfx!, reading.Password);
            Assert.That(again.HasPrivateKey, Is.True);
        });
    }

    [Test]
    public void Read_WhenPemWithKeyInAnotherFile_ShouldGiveAPfx()
    {
        var (_, pem, key) = Certificate(_Now.AddDays(-1), _Now.AddDays(90));

        var reading = InstallationCertificate.Read(pem, key, null, _Now);

        Assert.That(reading.Ok, Is.True, reading.Error);
    }

    [Test]
    public void Read_WhenPemWithoutAnyKey_ShouldRefuseForTheMissingKey()
    {
        var (_, pem, _) = Certificate(_Now.AddDays(-1), _Now.AddDays(90));

        var reading = InstallationCertificate.Read(pem, null, null, _Now);

        Assert.That(reading.Ok, Is.False);
    }

    [Test]
    public void Read_WhenExpiredEmptyHugeOrGarbage_ShouldRefuse()
    {
        var (pfx, _, _) = Certificate(_Now.AddDays(-90), _Now.AddDays(-1));
        Assert.Multiple(() =>
        {
            Assert.That(InstallationCertificate.Read(pfx, null, "pfx-pass", _Now).Ok, Is.False, "expiré");
            Assert.That(InstallationCertificate.Read(null, null, null, _Now).Ok, Is.False, "rien envoyé");
            Assert.That(InstallationCertificate.Read(new byte[InstallationCertificate.MaxBytes + 1], null, null, _Now).Ok, Is.False, "trop gros");
            Assert.That(InstallationCertificate.Read("pas un certificat"u8.ToArray(), null, null, _Now).Ok, Is.False, "illisible");
            Assert.That(InstallationCertificate.Read(Certificate(_Now.AddDays(-1), _Now.AddDays(9)).Pfx, null, "mauvais", _Now).Ok, Is.False, "mauvais mot de passe");
        });
    }

    [Test]
    public void Uploads_WhenKeptThenExpiredOrRemoved_ShouldForgetThem()
    {
        var clock = new Clock(_Now);
        var uploads = new InstallationUploads(clock);

        var token = uploads.PutText("Labo-2026-octobre")!;
        var other = uploads.Put([1, 2, 3])!;
        uploads.Remove(other);
        var kept = uploads.GetText(token);
        clock.Now = _Now.AddHours(3);

        Assert.Multiple(() =>
        {
            Assert.That(token, Does.Not.Contain("Labo"), "le repère n'est pas le secret");
            Assert.That(kept, Is.EqualTo("Labo-2026-octobre"));
            Assert.That(uploads.Get(other), Is.Null, "retiré");
            Assert.That(uploads.Get(token), Is.Null, "périmé au bout de deux heures");
            Assert.That(uploads.Get("inconnu"), Is.Null);
        });
    }

    [Test]
    public void Values_WhenSecretsAreTyped_ShouldCarryOnlyTokens()
    {
        var uploads = new InstallationUploads(new Clock(_Now));
        var form = new FirstLaunchForm
        {
            Step = InstallationStep.Summary, ProviderSecret = uploads.PutText("secret-du-client")!, DirPassword = uploads.PutText("mdp-annuaire")!,
            Password = uploads.PutText("Labo-2026-octobre")!
        };

        var carried = string.Join("|", form.Values().Select(v => v.Value));

        Assert.That(carried, Does.Not.Contain("secret-du-client").And.Not.Contain("mdp-annuaire").And.Not.Contain("Labo-2026-octobre"));
    }

    [Test]
    public void ToRequest_WhenSecretsAreInTheStore_ShouldReadThemAndNotLogThem()
    {
        var uploads = new InstallationUploads(new Clock(_Now));
        var form = Complete(uploads) with
        {
            SignIn = FirstLaunchSignIn.Entra, Tenant = "contoso.onmicrosoft.com", ClientId = "11111111-2222-3333-4444-555555555555",
            ProviderSecret = uploads.PutText("secret-du-client")!
        };

        var request = form.ToRequest(uploads);

        Assert.Multiple(() =>
        {
            Assert.That(request?.Password, Is.EqualTo("Labo-2026-octobre"));
            Assert.That(request?.Provider?.Secret, Is.EqualTo("secret-du-client"));
            Assert.That(FirstLaunchRules.RequestError(request!), Is.Null);
            Assert.That(request!.ToString(), Does.Not.Contain("Labo-2026-octobre").And.Not.Contain("secret-du-client"));
        });
    }

    [Test]
    public void ToRequest_WhenThePasswordWasForgotten_ShouldGiveNothing()
    {
        var uploads = new InstallationUploads(new Clock(_Now));

        Assert.That((Complete(uploads) with { Password = "perdu" }).ToRequest(uploads), Is.Null);
    }

    [Test]
    public void Validate_WhenAScreenIsWrong_ShouldKeepThatScreenWithItsErrors()
    {
        var uploads = new InstallationUploads(new Clock(_Now));
        var form = Complete(uploads);

        FirstLaunchForm Check(FirstLaunchForm f, string? pw = null, string? confirm = null) => InstallationStepRules.Validate(f, uploads, pw, confirm);

        Assert.Multiple(() =>
        {
            Assert.That(Check(form with { Step = InstallationStep.Brand, Name = "" }).Error("name"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Brand, Skin = "Pas un slug" }).Error("skin"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Brand, Skin = "inconnu", Skins = [new SkinChoiceDto("wilco", "wilco")] }).Error("skin"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Brand }).Errors, Is.Empty);
            Assert.That(Check(form with { Step = InstallationStep.SignIn, SignIn = FirstLaunchSignIn.Directory }).Error("signIn"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Account, Password = "" }, "Labo-2026-octobre", "autre").Error("pwConfirm"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Address, HttpsMode = "off", Proxies = "" }).Error("proxies"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Address, HttpsMode = "file", CertPfx = "" }).Error("cert"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Address, Address = "http://x" }).Error("address"), Is.Not.Null);
            Assert.That(Check(form with { Step = InstallationStep.Connectors, Remote = true, TunnelAddress = "http://x" }).Error("tunnelAddress"), Is.Not.Null);
        });
    }

    [Test]
    public void Validate_WhenThePasswordIsRightAndAcceptedAgain_ShouldKeepItWithoutRetyping()
    {
        var uploads = new InstallationUploads(new Clock(_Now));
        var form = Complete(uploads) with { Step = InstallationStep.Account, Password = "" };

        var first = InstallationStepRules.Validate(form, uploads, "Labo-2026-octobre", "Labo-2026-octobre");
        var back = InstallationStepRules.Validate(first, uploads, "", "");

        Assert.Multiple(() =>
        {
            Assert.That(first.Errors, Is.Empty);
            Assert.That(uploads.GetText(first.Password), Is.EqualTo("Labo-2026-octobre"));
            Assert.That(back.Errors, Is.Empty, "retour sur l'écran sans rien retaper");
            Assert.That(back.Password, Is.EqualTo(first.Password));
        });
    }

    [Test]
    public void Validate_WhenTheAddressIsGivenWithoutRemoteConnectors_ShouldDeriveTheTunnelAddress()
    {
        var uploads = new InstallationUploads(new Clock(_Now));

        var form = InstallationStepRules.Validate(Complete(uploads) with { Step = InstallationStep.Address, TunnelAddress = "" }, uploads, null, null);

        Assert.That(form.TunnelAddress, Is.EqualTo("wss://wilco.example.com:7424/tunnel"));
    }

    [Test]
    public void Edited_WhenEveryStepIsListed_ShouldNeverShareAFieldNorNameASecret()
    {
        var steps = Enum.GetValues<InstallationStep>();
        var all = steps.SelectMany(s => FirstLaunchForm.Edited(s)).ToList();
        var names = new FirstLaunchForm().Values().Select(v => v.Name).ToHashSet();

        Assert.Multiple(() =>
        {
            Assert.That(all, Is.Unique, "un champ se saisit sur un seul écran");
            Assert.That(all.Where(n => !names.Contains(n)), Is.Empty, "chaque champ saisi est aussi un champ suivi");
            Assert.That(all, Does.Not.Contain("password").And.Not.Contain("providerSecret").And.Not.Contain("dirPassword").And.Not.Contain("certPass"),
                "les repères de secrets suivent toujours en champs cachés");
        });
    }

    // --- Page guards ---

    [Test]
    public void Page_WhenRead_ShouldUseTheBaseThemeOnly()
    {
        var page = Razor("Wilco.Web/Components/FirstLaunchPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Not.Contain("ThemeStyle"), "aucune marque n'est appliquée avant « Terminer » : le thème de base wilco seul");
            Assert.That(page, Does.Not.Contain("/theme/").And.Not.Contain("data-skin"));
            Assert.That(page, Does.Contain("/css/theme.css"), "les jetons du thème de base");
            Assert.That(Regex.IsMatch(page, "<select", RegexOptions.IgnoreCase), Is.False, "jamais de liste native (cartes à cocher)");
        });
    }

    [Test]
    public void Page_WhenRead_ShouldShowEveryStepOfTheWizard()
    {
        var page = Razor("Wilco.Web/Components/FirstLaunchPage.razor");

        Assert.Multiple(() =>
        {
            foreach (var step in new[] { "Code", "Brand", "SignIn", "Account", "Address", "Connectors" })
                Assert.That(page, Does.Contain($"case InstallationStep.{step}:"), step);
            Assert.That(page, Does.Contain("T(\"Terminer\")"));
            Assert.That(page, Does.Contain("FirstLaunchForm.Edited"), "les champs des autres écrans suivent en champs cachés");
        });
    }

    [Test]
    public void Stylesheet_WhenRead_ShouldHoldTokensOnly()
    {
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Components/FirstLaunchPage.razor.css"));

        Assert.That(Regex.IsMatch(css, @"#[0-9A-Fa-f]{3,8}\b|rgba?\(|hsla?\("), Is.False, "toute couleur est un jeton de theme.css");
    }

    [Test]
    public void Focus_WhenNothingIsWrong_ShouldTakeTheFirstFieldOfTheScreen()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new FirstLaunchForm { Step = InstallationStep.Code }.Focus, Is.EqualTo("code"));
            Assert.That(new FirstLaunchForm { Step = InstallationStep.Account }.Focus, Is.EqualTo("login"));
            Assert.That(new FirstLaunchForm { Step = InstallationStep.Summary }.Focus, Is.Null);
        });
    }

    [Test]
    public void Focus_WhenFieldsAreWrong_ShouldTakeTheFirstOneToRetype()
    {
        var form = new FirstLaunchForm { Step = InstallationStep.Address }.WithError("cert", "illisible");

        Assert.Multiple(() =>
        {
            Assert.That(form.Focus, Is.EqualTo("cert"), "un fichier refusé : son message prend le focus");
            Assert.That(FirstLaunchForm.IsTyped("cert"), Is.False);
            Assert.That(form.WithError("address", "invalide").Focus, Is.EqualTo("address"), "un champ à retaper passe avant");
        });
    }

    private static FirstLaunchForm Complete(InstallationUploads uploads) => new()
    {
        Step = InstallationStep.Summary, Code = "ABCD-EFGH", Name = "wilco Exemple", Language = "fr", Login = "jdupont", Password = uploads.PutText("Labo-2026-octobre")!,
        Address = "https://wilco.example.com:8443", HttpsMode = InstallationSettings.HttpsAuto
    };

    private static string Razor(string relative) => RazorComment().Replace(ReadSource(Path.Combine(RepositoryRoot(), relative)), "");

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();
}
