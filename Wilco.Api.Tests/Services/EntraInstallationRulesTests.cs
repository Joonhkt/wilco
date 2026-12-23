using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Tag of the installation and Entra application shared between installations.</summary>
[TestFixture]
public sealed class EntraInstallationRulesTests
{
    private const string Prod = "https://wilco.example.org";
    private const string Labo = "https://labo-wilco.example.org";

    [TestCase(null, "WilcoTeamSignIn")]
    [TestCase("", "WilcoTeamSignIn")]
    [TestCase("  ", "WilcoTeamSignIn")]
    [TestCase("lab", "WilcoTeamSignIn-lab")]
    [TestCase(" Lab ", "WilcoTeamSignIn-lab")]
    public void AppTag_WhenTagEmptyOrSet_ShouldKeepCommonTagOrSuffixIt(string? tag, string expected) =>
        Assert.That(EntraInstallationRules.AppTag(tag), Is.EqualTo(expected));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("lab")]
    [TestCase("labo-2")]
    [TestCase("ABC")]
    [TestCase("a2345678901234567890")]
    public void Error_WhenTagValidOrEmpty_ShouldBeNull(string? tag) =>
        Assert.That(EntraInstallationRules.Error(tag), Is.Null);

    [TestCase("a23456789012345678901")]
    [TestCase("-lab")]
    [TestCase("lab-")]
    [TestCase("la b")]
    [TestCase("lab')")]
    [TestCase("é")]
    public void Error_WhenTagTooLongOrWithOtherCharacters_ShouldRefuse(string tag) =>
        Assert.That(EntraInstallationRules.Error(tag), Is.Not.Null);

    [Test]
    public void KeepsApplication_WhenTagsReadOrNot_ShouldKeepOnlyTheExactTag()
    {
        Assert.Multiple(() =>
        {
            Assert.That(EntraInstallationRules.KeepsApplication(["WilcoTeamSignIn"], "WilcoTeamSignIn"), Is.True, "prod : son application gardée");
            Assert.That(EntraInstallationRules.KeepsApplication(["WilcoTeamSignIn"], "WilcoTeamSignIn-lab"), Is.False, "Labo étiqueté : l'application commune n'est pas la sienne");
            Assert.That(EntraInstallationRules.KeepsApplication(["WilcoTeamSignIn-lab"], "WilcoTeamSignIn-lab"), Is.True);
            Assert.That(EntraInstallationRules.KeepsApplication(["WilcoTeamSignIn-lab"], "WilcoTeamSignIn"), Is.False, "jamais par préfixe");
            Assert.That(EntraInstallationRules.KeepsApplication(["WilcoTeamSignIn-labo"], "WilcoTeamSignIn-lab"), Is.False);
            Assert.That(EntraInstallationRules.KeepsApplication(null, "WilcoTeamSignIn"), Is.True, "sans étiquette lue : la commune la garde");
            Assert.That(EntraInstallationRules.KeepsApplication([], "WilcoTeamSignIn-lab"), Is.False);
        });
    }

    [Test]
    public void OtherInstallations_WhenAppHoldsAnotherPublicAddress_ShouldListItsRootOnce()
    {
        string[] registered =
        [
            Prod + "/signin/callback", Prod + "/signin-oidc", Prod + "/signout-callback-oidc", Labo + "/signin/callback", "https://outil.example.com/auth",
            "https://old.example.com/connexion/retour",
        ];

        Assert.Multiple(() =>
        {
            Assert.That(EntraInstallationRules.OtherInstallations(registered, Labo + "/"), Is.EqualTo(new[] { Prod, "https://old.example.com" }),
                "adresse ajoutée à la main ignorée, la nôtre aussi");
            Assert.That(EntraInstallationRules.OtherInstallations([Labo + "/signin/callback", Labo + "/signin-oidc"], Labo), Is.Empty);
            Assert.That(EntraInstallationRules.OtherInstallations([LaboUpper()], Labo), Is.Empty, "casse indifférente");
            Assert.That(EntraInstallationRules.OtherInstallations(registered, null), Is.Empty, "sans adresse publique : on ne sait pas");
            Assert.That(EntraInstallationRules.OtherInstallations(["https://h.example.com/wilco/signin-oidc"], "https://h.example.com"),
                Is.EqualTo(new[] { "https://h.example.com/wilco" }), "installation sous un chemin");
        });
    }

    [Test]
    public void WithoutInstallations_WhenReplacing_ShouldRemoveOnlyTheirWilcoAddresses()
    {
        string[] registered = [Prod + "/signin/callback", "https://outil.example.com/auth", Labo + "/signin/callback", Prod + "/signin-oidc"];

        Assert.That(EntraInstallationRules.WithoutInstallations(registered, [Prod]),
            Is.EqualTo(new[] { "https://outil.example.com/auth", Labo + "/signin/callback" }));
    }

    [TestCase("https://wilco.example.org", true)]
    [TestCase(" HTTPS://wilco.example.org/ ", true)]
    [TestCase("wilco.example.org", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void ConfirmsRoot_WhenAddressRetyped_ShouldMatchIgnoringCaseAndSlash(string? typed, bool expected) =>
        Assert.That(EntraInstallationRules.ConfirmsRoot(typed, Prod), Is.EqualTo(expected));

    [TestCase("https://labo-wilco.example.org", "labo-wilco")]
    [TestCase("https://lab.example.com:8082/", "lab")]
    [TestCase("https://198.51.100.2:8082", "198-51-100-2")]
    [TestCase("https://un-nom-d-hote-bien-trop-long-pour-ca.example.com", "un-nom-d-hote-bien-t")]
    [TestCase(null, null)]
    public void Suggest_WhenPublicAddressKnown_ShouldProposeTheFirstHostWord(string? address, string? expected) =>
        Assert.That(EntraInstallationRules.Suggest(address), Is.EqualTo(expected));

    private static string LaboUpper() => Labo.ToUpperInvariant() + "/SIGNIN/CALLBACK";
}
