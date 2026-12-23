using System.Text;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class FirstLaunchRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RequestError_WhenAnyFieldIsWrong_ShouldRefuse", RequestError_WhenAnyFieldIsWrong_ShouldRefuse),
            ("NewCode_WhenDrawn_ShouldUseEightCharactersOfTheAlphabet", NewCode_WhenDrawn_ShouldUseEightCharactersOfTheAlphabet),
            ("NameError_WhenEmptyOrInvalid_ShouldRefuse", NameError_WhenEmptyOrInvalid_ShouldRefuse),
            ("AccountErrors_WhenConfirmDiffers_ShouldRefuseOnlyTheConfirmation", AccountErrors_WhenConfirmDiffers_ShouldRefuseOnlyTheConfirmation),
            ("Normalize_WhenDisplayed_ShouldDropTheDash", () => Normalize_WhenTyped_ShouldGiveTheCode("7KQ2-M9XA", "7KQ2M9XA")),
            ("Normalize_WhenLowercaseWithSpaces_ShouldReadIt", () => Normalize_WhenTyped_ShouldGiveTheCode(" 7kq2 m9xa ", "7KQ2M9XA")),
            ("Normalize_WhenLetterO_ShouldReadZero", () => Normalize_WhenTyped_ShouldGiveTheCode("7KQ2-M9XO", "7KQ2M9X0")),
            ("Normalize_WhenLettersIAndL_ShouldReadOne", () => Normalize_WhenTyped_ShouldGiveTheCode("IL00-0000", "11000000")),
            ("Normalize_WhenTooShort_ShouldRefuse", () => Normalize_WhenTyped_ShouldGiveTheCode("7KQ2-M9X", null)),
            ("Normalize_WhenTooLong_ShouldRefuse", () => Normalize_WhenTyped_ShouldGiveTheCode("7KQ2-M9XAB", null)),
            ("Normalize_WhenLetterU_ShouldRefuse", () => Normalize_WhenTyped_ShouldGiveTheCode("7KQ2-M9XU", null)),
            ("Normalize_WhenEmpty_ShouldRefuse", () => Normalize_WhenTyped_ShouldGiveTheCode("", null)),
            ("IsInstalled_WhenFirstLaunchDone_ShouldBeTrue", () => IsInstalled_WhenAnythingExists_ShouldBeTrue(true, 0, 0, 0, 0)),
            ("IsInstalled_WhenAnAccountExists_ShouldBeTrue", () => IsInstalled_WhenAnythingExists_ShouldBeTrue(false, 1, 0, 0, 0)),
            ("IsInstalled_WhenAPersonSignedIn_ShouldBeTrue", () => IsInstalled_WhenAnythingExists_ShouldBeTrue(false, 0, 1, 0, 0)),
            ("IsInstalled_WhenARoleIsGiven_ShouldBeTrue", () => IsInstalled_WhenAnythingExists_ShouldBeTrue(false, 0, 0, 1, 0)),
            ("IsInstalled_WhenADatacenterExists_ShouldBeTrue", () => IsInstalled_WhenAnythingExists_ShouldBeTrue(false, 0, 0, 0, 1)),
            ("RequestError_WhenComplete_ShouldAccept", RequestError_WhenComplete_ShouldAccept),
            ("ToString_WhenRequestLogged_ShouldNeverShowThePassword", ToString_WhenRequestLogged_ShouldNeverShowThePassword),
            ("Display_WhenCode_ShouldSplitItInTwo", Display_WhenCode_ShouldSplitItInTwo),
            ("IsInstalled_WhenEmptyBase_ShouldBeFalse", IsInstalled_WhenEmptyBase_ShouldBeFalse),
            ("NextAndPrevious_WhenWalkingTheSteps_ShouldStayInsideTheWizard", NextAndPrevious_WhenWalkingTheSteps_ShouldStayInsideTheWizard),
            ("SuggestAddress_WhenBrowserHost_ShouldGiveHttpsAndTheHttpsPort", SuggestAddress_WhenBrowserHost_ShouldGiveHttpsAndTheHttpsPort),
            ("AddressError_WhenEmptyOrNotHttps_ShouldRefuse", AddressError_WhenEmptyOrNotHttps_ShouldRefuse),
            ("HttpsNamesError_WhenNotHostNames_ShouldRefuse", HttpsNamesError_WhenNotHostNames_ShouldRefuse),
            ("ProxiesError_WhenProxyModeWithoutAddress_ShouldRefuse", ProxiesError_WhenProxyModeWithoutAddress_ShouldRefuse),
            ("TunnelAddressFor_WhenAddressGiven_ShouldPointAtThePortOfTheTunnel", TunnelAddressFor_WhenAddressGiven_ShouldPointAtThePortOfTheTunnel),
            ("ConnectorsError_WhenRemoteWithoutWss_ShouldRefuse", ConnectorsError_WhenRemoteWithoutWss_ShouldRefuse),
            ("SignInError_WhenMethodHasNoSetting_ShouldRefuse", SignInError_WhenMethodHasNoSetting_ShouldRefuse),
            ("SignInError_WhenSettingIsComplete_ShouldAccept", SignInError_WhenSettingIsComplete_ShouldAccept),
            ("RequestError_WhenLocalSignIn_ShouldStillDemandTheFallbackAccount", RequestError_WhenLocalSignIn_ShouldStillDemandTheFallbackAccount),
            ("SkinError_WhenIdIsNotASlug_ShouldRefuse", SkinError_WhenIdIsNotASlug_ShouldRefuse),
            ("HttpsSettings_WhenCatalogRead_ShouldBeDeclaredWithTheModesOfTlsPlan", HttpsSettings_WhenCatalogRead_ShouldBeDeclaredWithTheModesOfTlsPlan));

        void RequestError_WhenAnyFieldIsWrong_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.RequestError(Request() with { Name = "" }), Is.EqualTo("Le nom est obligatoire."));
                Assert.That(FirstLaunchRules.RequestError(Request() with { Language = "de" }), Is.EqualTo("Langue inconnue."));
                Assert.That(FirstLaunchRules.RequestError(Request() with { Password = "court" }), Is.EqualTo("Mot de passe : au moins 12 caractères."));
                Assert.That(FirstLaunchRules.RequestError(Request() with { Login = "" }), Does.StartWith("Identifiant : 2 à 50 caractères en minuscules (lettres, chiff"));
                Assert.That(FirstLaunchRules.RequestError(Request() with { PublicAddress = "" }), Is.EqualTo("L'adresse de l'application est obligatoire."));
                Assert.That(FirstLaunchRules.RequestError(Request() with { HttpsMode = "x" }), Is.EqualTo("Mode HTTPS inconnu."));
                Assert.That(FirstLaunchRules.RequestError(Request() with { RemoteConnectors = true, TunnelAddress = "" }), Is.EqualTo("Adresse du tunnel invalide : wss://hôte:7424/tunnel."));
            });
        }

        void NewCode_WhenDrawn_ShouldUseEightCharactersOfTheAlphabet()
        {
            var random = new Random(7);
            var code = FirstLaunchRules.NewCode(random.Next);
            Assert.Multiple(() =>
            {
                Assert.That(code, Has.Length.EqualTo(FirstLaunchRules.CodeLength));
                Assert.That(code.All(c => FirstLaunchRules.Alphabet.Contains(c, StringComparison.Ordinal)), Is.True);
                Assert.That(FirstLaunchRules.Alphabet, Does.Not.Contain("I").And.Not.Contain("L").And.Not.Contain("O").And.Not.Contain("U"));
            });
        }

        void NameError_WhenEmptyOrInvalid_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.NameError("  "), Is.Not.Null);
                Assert.That(FirstLaunchRules.NameError("wilco {x}"), Is.Not.Null);
                Assert.That(FirstLaunchRules.NameError(new string('a', 61)), Is.Not.Null);
                Assert.That(FirstLaunchRules.NameError("wilco Exemple"), Is.Null);
            });
        }

        void AccountErrors_WhenConfirmDiffers_ShouldRefuseOnlyTheConfirmation()
        {
            var (login, password, confirm) = FirstLaunchRules.AccountErrors("jdupont", "Labo-2026-octobre", "Labo-2026-octobr");
            Assert.Multiple(() =>
            {
                Assert.That(login, Is.Null);
                Assert.That(password, Is.Null);
                Assert.That(confirm, Is.Not.Null);
            });
        }

        void Normalize_WhenTyped_ShouldGiveTheCode(string input, string? expected) =>
            Assert.That(FirstLaunchRules.Normalize(input), Is.EqualTo(expected));

        void IsInstalled_WhenAnythingExists_ShouldBeTrue(bool done, int accounts, int people, int assignments, int endpoints) =>
            Assert.That(FirstLaunchRules.IsInstalled(new InstallationFacts(done, accounts, people, assignments, endpoints)), Is.True);

        void RequestError_WhenComplete_ShouldAccept() =>
            Assert.That(FirstLaunchRules.RequestError(Request()), Is.Null);

        void ToString_WhenRequestLogged_ShouldNeverShowThePassword() =>
            Assert.That((Request() with { Provider = new SignInProviderRequest { Secret = "SECRET-DU-CLIENT" } }).ToString(),
                Does.Not.Contain("Labo-2026-octobre").And.Not.Contain("ABCD").And.Not.Contain("SECRET-DU-CLIENT"));

        void Display_WhenCode_ShouldSplitItInTwo() => Assert.That(FirstLaunchRules.Display("7KQ2M9XA"), Is.EqualTo("7KQ2-M9XA"));

        void IsInstalled_WhenEmptyBase_ShouldBeFalse() => Assert.That(FirstLaunchRules.IsInstalled(new InstallationFacts(false, 0, 0, 0, 0)), Is.False);

        void NextAndPrevious_WhenWalkingTheSteps_ShouldStayInsideTheWizard()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.Next(InstallationStep.Code), Is.EqualTo(InstallationStep.Brand));
                Assert.That(FirstLaunchRules.Next(InstallationStep.Connectors), Is.EqualTo(InstallationStep.Summary));
                Assert.That(FirstLaunchRules.Next(InstallationStep.Summary), Is.EqualTo(InstallationStep.Summary));
                Assert.That(FirstLaunchRules.Previous(InstallationStep.Brand), Is.EqualTo(InstallationStep.Code));
                Assert.That(FirstLaunchRules.Previous(InstallationStep.Code), Is.EqualTo(InstallationStep.Code));
                Assert.That(FirstLaunchRules.StepCount, Is.EqualTo(6));
                Assert.That(Enum.GetValues<InstallationStep>(), Is.EqualTo(new[]
                {
                    InstallationStep.Code, InstallationStep.Brand, InstallationStep.SignIn, InstallationStep.Account, InstallationStep.Address,
                    InstallationStep.Connectors, InstallationStep.Summary
                }));
            });
        }

        void SuggestAddress_WhenBrowserHost_ShouldGiveHttpsAndTheHttpsPort()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.SuggestAddress("wilco.example.com:8443"), Is.EqualTo("https://wilco.example.com:8443"));
                Assert.That(FirstLaunchRules.SuggestAddress("10.0.0.5:8080"), Is.EqualTo("https://10.0.0.5:8443"));
                Assert.That(FirstLaunchRules.SuggestAddress("wilco.example.com"), Is.EqualTo("https://wilco.example.com"));
                Assert.That(FirstLaunchRules.SuggestAddress(" "), Is.Null);
                Assert.That(FirstLaunchRules.SuggestAddress(null), Is.Null);
            });
        }

        void AddressError_WhenEmptyOrNotHttps_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.AddressError(""), Is.Not.Null);
                Assert.That(FirstLaunchRules.AddressError("http://wilco.example.com"), Is.Not.Null);
                Assert.That(FirstLaunchRules.AddressError("https://wilco.example.com/chemin"), Is.Not.Null);
                Assert.That(FirstLaunchRules.AddressError("https://wilco.example.com:8443"), Is.Null);
            });
        }

        void HttpsNamesError_WhenNotHostNames_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.HttpsNamesError(""), Is.Null);
                Assert.That(FirstLaunchRules.HttpsNamesError("wilco.example.com, 10.0.0.5"), Is.Null);
                Assert.That(FirstLaunchRules.HttpsNamesError("pas un nom!"), Is.Not.Null);
                Assert.That(FirstLaunchRules.HttpsNamesError(string.Join(",", Enumerable.Range(0, 31).Select(i => $"h{i}.example.com"))), Is.Not.Null);
            });
        }

        void ProxiesError_WhenProxyModeWithoutAddress_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.ProxiesError(InstallationSettings.HttpsOff, ""), Is.Not.Null);
                Assert.That(FirstLaunchRules.ProxiesError(InstallationSettings.HttpsOff, "10.0.0.5, 10.20.0.0/16"), Is.Null);
                Assert.That(FirstLaunchRules.ProxiesError(InstallationSettings.HttpsOff, "pas-une-ip"), Is.Not.Null);
                Assert.That(FirstLaunchRules.ProxiesError(InstallationSettings.HttpsAuto, ""), Is.Null);
            });
        }

        void TunnelAddressFor_WhenAddressGiven_ShouldPointAtThePortOfTheTunnel()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.TunnelAddressFor("https://wilco.example.com:8443"), Is.EqualTo("wss://wilco.example.com:7424/tunnel"));
                Assert.That(FirstLaunchRules.TunnelAddressFor("n'importe quoi"), Is.Empty);
            });
        }

        void ConnectorsError_WhenRemoteWithoutWss_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.ConnectorsError(false, ""), Is.Null);
                Assert.That(FirstLaunchRules.ConnectorsError(true, "wss://wilco.example.com:7424/tunnel"), Is.Null);
                Assert.That(FirstLaunchRules.ConnectorsError(true, "https://wilco.example.com:7424/tunnel"), Is.Not.Null);
                Assert.That(FirstLaunchRules.ConnectorsError(true, ""), Is.Not.Null);
            });
        }

        void SignInError_WhenMethodHasNoSetting_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.Local, null, null), Is.Null);
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.Entra, null, null), Is.Not.Null);
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.Directory, null, null), Is.Not.Null);
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.OpenId, Entra(), null), Is.Not.Null, "un fournisseur Entra n'est pas un autre OpenID");
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.Entra, Entra() with { Secret = "" }, null), Is.Not.Null);
            });
        }

        void SignInError_WhenSettingIsComplete_ShouldAccept()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.Entra, Entra(), null), Is.Null);
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.OpenId,
                    new SignInProviderRequest { Kind = SignInProviderKind.Other, ButtonName = "SSO", Issuer = "https://sso.example.com/realms/equipe", ClientId = "wilco", Secret = "s3cret" }, null), Is.Null);
                Assert.That(FirstLaunchRules.SignInError(FirstLaunchSignIn.Directory, null,
                    new DirectorySettingsRequest { Server = "ldaps://ad.example.com:636", BindUser = "svc-wilco", Password = "x", BaseDn = "dc=example,dc=com" }), Is.Null);
            });
        }

        void RequestError_WhenLocalSignIn_ShouldStillDemandTheFallbackAccount() =>
            Assert.That(FirstLaunchRules.RequestError(Request() with { SignIn = FirstLaunchSignIn.Entra, Provider = Entra(), Login = "", Password = null }), Does.StartWith("Identifiant : 2 à 50 caractères en minuscules (lettres, chiff"));

        void SkinError_WhenIdIsNotASlug_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirstLaunchRules.SkinError(""), Is.Null);
                Assert.That(FirstLaunchRules.SkinError("wilco"), Is.Null);
                Assert.That(FirstLaunchRules.SkinError("../etc"), Is.Not.Null);
                Assert.That(FirstLaunchRules.SkinError("Majuscule"), Is.Not.Null);
            });
        }

        void HttpsSettings_WhenCatalogRead_ShouldBeDeclaredWithTheModesOfTlsPlan()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingsCatalog.Find(SecuritySettings.WebHttpsMode.Key), Is.SameAs(SecuritySettings.WebHttpsMode));
                Assert.That(SecuritySettings.WebHttpsMode.Choices!.Select(c => c.Value),
                    Is.EquivalentTo(Enum.GetNames<TlsMode>().Select(n => n.ToLowerInvariant())));
                Assert.That(SettingRules.Validate(SecuritySettings.WebTrustedProxies, "10.0.0.1, nope"), Is.Not.Null);
                Assert.That(SettingRules.Validate(SecuritySettings.WebTrustedProxies, "10.0.0.1, 172.18.0.0/16"), Is.Null);
            });
        }
    }

    private static SignInProviderRequest Entra() => new()
    {
        Kind = SignInProviderKind.Entra, ButtonName = "Microsoft", Tenant = "contoso.onmicrosoft.com", ClientId = "11111111-2222-3333-4444-555555555555", Secret = "s3cret"
    };

    internal static FirstLaunchRequest Request() => new()
    {
        Code = "ABCD-EFGH", Name = "wilco Exemple", Language = "fr", Login = "jdupont", Password = "Labo-2026-octobre", PublicAddress = "https://wilco.example.com:8443",
        HttpsMode = InstallationSettings.HttpsAuto
    };
}

[TestFixture]
public sealed class BrandRulesTests
{
    private static readonly byte[] _Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CheckLogo_WhenOtherFormatEmptyOrTooHeavy_ShouldRefuse", CheckLogo_WhenOtherFormatEmptyOrTooHeavy_ShouldRefuse),
            ("SupportUrlLabel_WhenLink_ShouldShowHostAndPath", SupportUrlLabel_WhenLink_ShouldShowHostAndPath),
            ("CheckLogo_WhenPlainSvg_ShouldAcceptIt", CheckLogo_WhenPlainSvg_ShouldAcceptIt),
            ("CheckLogo_WhenSvgHasAScript_ShouldRefuse", () => CheckLogo_WhenSvgCouldAct_ShouldRefuse("<svg><script>alert(1)</script></svg>")),
            ("CheckLogo_WhenSvgHasAnEventHandler_ShouldRefuse", () => CheckLogo_WhenSvgCouldAct_ShouldRefuse("<svg onload=\"alert(1)\"></svg>")),
            ("CheckLogo_WhenSvgHasJavascriptLink_ShouldRefuse", () => CheckLogo_WhenSvgCouldAct_ShouldRefuse("<svg><a href=\"javascript:alert(1)\"/></svg>")),
            ("CheckLogo_WhenSvgLoadsAnExternalImage_ShouldRefuse", () => CheckLogo_WhenSvgCouldAct_ShouldRefuse("<svg><image href=\"https://example.com/x.png\"/></svg>")),
            ("CheckLogo_WhenSvgEmbedsHtml_ShouldRefuse", () => CheckLogo_WhenSvgCouldAct_ShouldRefuse("<svg><foreignObject><div/></foreignObject></svg>")),
            ("CheckLogo_WhenSvgDeclaresAnEntity_ShouldRefuse", () => CheckLogo_WhenSvgCouldAct_ShouldRefuse("<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg>&x;</svg>")),
            ("SupportUrlError_WhenEmpty_ShouldAccept", () => SupportUrlError_WhenLink_ShouldAcceptOnlyWebAddresses("", true)),
            ("SupportUrlError_WhenHttps_ShouldAccept", () => SupportUrlError_WhenLink_ShouldAcceptOnlyWebAddresses("https://support.example.com", true)),
            ("SupportUrlError_WhenHttpWithPath_ShouldAccept", () => SupportUrlError_WhenLink_ShouldAcceptOnlyWebAddresses("http://aide.example.com/wilco", true)),
            ("SupportUrlError_WhenNotAnAddress_ShouldRefuse", () => SupportUrlError_WhenLink_ShouldAcceptOnlyWebAddresses("support example", false)),
            ("SupportUrlError_WhenJavascript_ShouldRefuse", () => SupportUrlError_WhenLink_ShouldAcceptOnlyWebAddresses("javascript:alert(1)", false)),
            ("SupportUrlError_WhenOtherScheme_ShouldRefuse", () => SupportUrlError_WhenLink_ShouldAcceptOnlyWebAddresses("ftp://example.com", false)),
            ("CheckLogo_WhenPng_ShouldAcceptIt", CheckLogo_WhenPng_ShouldAcceptIt));

        void CheckLogo_WhenOtherFormatEmptyOrTooHeavy_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BrandRules.CheckLogo(Utf8("GIF89a")).Error, Is.EqualTo("Refusé : SVG ou PNG, 1 Mo au plus."));
                Assert.That(BrandRules.CheckLogo([]).Error, Is.EqualTo("Refusé : SVG ou PNG, 1 Mo au plus."));
                Assert.That(BrandRules.CheckLogo(_Png.Concat(new byte[BrandRules.LogoMaxBytes]).ToArray()).Error, Is.EqualTo("Refusé : SVG ou PNG, 1 Mo au plus."));
            });
        }

        void SupportUrlLabel_WhenLink_ShouldShowHostAndPath()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BrandRules.SupportUrlLabel("https://support.example.com/"), Is.EqualTo("support.example.com"));
                Assert.That(BrandRules.SupportUrlLabel("https://example.com/aide/"), Is.EqualTo("example.com/aide"));
                Assert.That(BrandRules.SupportUrlLabel(""), Is.Null);
            });
        }

        void CheckLogo_WhenPlainSvg_ShouldAcceptIt() =>
            Assert.That(BrandRules.CheckLogo(Utf8("<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 32 32\"><rect width=\"32\" height=\"32\"/></svg>")).ContentType,
                Is.EqualTo(BrandRules.SvgType));

        void CheckLogo_WhenSvgCouldAct_ShouldRefuse(string svg) =>
            Assert.That(BrandRules.CheckLogo(Utf8(svg)), Is.EqualTo(((string?)null, global::Entities.Resources.Messages.Brand_Logo_Unsafe)));

        void SupportUrlError_WhenLink_ShouldAcceptOnlyWebAddresses(string url, bool valid) =>
            Assert.That(BrandRules.SupportUrlError(url) is null, Is.EqualTo(valid));

        void CheckLogo_WhenPng_ShouldAcceptIt() => Assert.That(BrandRules.CheckLogo(_Png), Is.EqualTo((BrandRules.PngType, (string?)null)));
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
