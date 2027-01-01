using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Entities.Resources;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure core of sign-in through OpenID Connect and through the directory.</summary>
[TestFixture]
public sealed class SignInRulesTests
{
    /// <summary>An Entra group name (not an object id) never takes the key of a directory group.</summary>
    [Test]
    public void GroupKey_WhenEntraSendsANameInsteadOfAnId_ShouldNotCollideWithTheDirectory()
    {
        var directory = SignInRules.GroupKey(null, SignInRules.DirectorySource, "cn=admins,dc=x");

        Assert.Multiple(() =>
        {
            Assert.That(SignInRules.GroupKey(SignInProviderKind.Entra, "entra", directory), Is.Not.EqualTo(directory));
            Assert.That(SignInRules.GroupKey(SignInProviderKind.Entra, "entra", " 6F1C0A1E-0000-4000-8000-000000000001 "), Is.EqualTo("6f1c0a1e-0000-4000-8000-000000000001"));
        });
    }

    [TestCase(SignInProviderKind.Entra, "contoso.onmicrosoft.com", null, "https://login.microsoftonline.com/contoso.onmicrosoft.com/v2.0")]
    [TestCase(SignInProviderKind.Google, null, null, "https://accounts.google.com")]
    [TestCase(SignInProviderKind.Keycloak, null, "https://sso.example.com/realms/labo/", "https://sso.example.com/realms/labo")]
    [TestCase(SignInProviderKind.Entra, " ", null, null)]
    [TestCase(SignInProviderKind.Other, null, null, null)]
    public void Authority_WhenKindAndAddressGiven_ShouldGiveTheIssuer(SignInProviderKind kind, string? tenant, string? issuer, string? expected) =>
        Assert.That(SignInRules.Authority(kind, tenant, issuer), Is.EqualTo(expected));

    [TestCase(null, "openid profile email")]
    [TestCase("profile groups", "openid profile groups")]
    [TestCase("email openid  email", "openid email")]
    public void Scopes_WhenGiven_ShouldAlwaysStartWithOpenId(string? scopes, string expected) =>
        Assert.That(SignInRules.Scopes(scopes), Is.EqualTo(expected));

    [TestCase(SignInProviderKind.Keycloak, "", "groups")]
    [TestCase(SignInProviderKind.Google, "", null)]
    [TestCase(SignInProviderKind.Authentik, " ak_groups ", "ak_groups")]
    public void GroupsClaim_WhenEmpty_ShouldDefaultToGroupsExceptForGoogle(SignInProviderKind kind, string claim, string? expected) =>
        Assert.That(SignInRules.GroupsClaim(kind, claim), Is.EqualTo(expected));

    [Test]
    public void OpenIdPrincipal_WhenEntraId_ShouldKeepTheObjectIdSoThatPastRightsFollow() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInRules.OpenIdPrincipal(SignInProviderKind.Entra, "p1", "sub", "8F3A-OID"), Is.EqualTo("8f3a-oid"));
            Assert.That(SignInRules.OpenIdPrincipal(SignInProviderKind.Keycloak, "p1", "abc", null), Is.EqualTo("oidc:p1:abc"));
            Assert.That(AccountRules.KindOf("oidc:p1:abc", false), Is.EqualTo(AccountKind.OpenId));
            Assert.That(AccountRules.KindOf(SignInRules.DirectoryPrincipal("GUID", "CN=x"), false), Is.EqualTo(AccountKind.Directory));
        });

    [TestCase(SignInProviderKind.Entra, "8F3A0000-0000-0000-0000-000000000001", "8f3a0000-0000-0000-0000-000000000001")]
    [TestCase(SignInProviderKind.Keycloak, "/labo-dev", "oidc:kc:labo-dev")]
    [TestCase(null, "CN=Support,OU=Groupes,DC=Example,DC=Local", "ldap:cn=support,ou=groupes,dc=example,dc=local")]
    public void GroupKey_WhenSourceGiven_ShouldBeStable(SignInProviderKind? kind, string value, string expected) =>
        Assert.That(SignInRules.GroupKey(kind, "kc", value), Is.EqualTo(expected));

    [TestCase("ldap:cn=support,dc=x", "ldap")]
    [TestCase("oidc:kc1:labo", "kc1")]
    [TestCase("8f3a0000-0000-0000-0000-000000000001", null)]
    public void SourceOfKey_WhenKeyGiven_ShouldTellItsSource(string key, string? expected) =>
        Assert.That(SignInRules.SourceOfKey(key), Is.EqualTo(expected));

    [TestCase("ldaps://dc1.example.local:636", "dc1.example.local", 636, true)]
    [TestCase("ldap://dc1.example.local", "dc1.example.local", 389, false)]
    [TestCase("dc2.example.local:3269", "dc2.example.local", 3269, true)]
    [TestCase("LDAPS://10.0.0.5/", "10.0.0.5", 636, true)]
    public void ParseServer_WhenAddressReadable_ShouldGiveHostPortAndTls(string value, string host, int port, bool ldaps) =>
        Assert.That(SignInRules.ParseServer(value), Is.EqualTo(new DirectoryServer(host, port, ldaps)));

    [TestCase("")]
    [TestCase("http://dc1")]
    [TestCase("ldaps://dc1:99999")]
    [TestCase("ldaps://bad host")]
    public void ParseServer_WhenAddressUnreadable_ShouldBeNull(string value) => Assert.That(SignInRules.ParseServer(value), Is.Null);

    [Test]
    public void EscapeFilter_WhenValueHasFilterCharacters_ShouldNeverInjectAFilter() =>
        Assert.That(SignInRules.EscapeFilter("*)(uid=*))(|(uid=\\"), Is.EqualTo(@"\2a\29\28uid=\2a\29\29\28|\28uid=\5c"));

    [TestCase(@"EXAMPLE\jdupont", DirectoryLoginField.Username, "jdupont")]
    [TestCase("jdupont@example.local", DirectoryLoginField.Username, "jdupont")]
    [TestCase(" jean.dupont@example.com ", DirectoryLoginField.Mail, "jean.dupont@example.com")]
    public void NormalizeDirectoryLogin_WhenDomainTyped_ShouldKeepWhatTheDirectoryKnows(string login, DirectoryLoginField field, string expected) =>
        Assert.That(SignInRules.NormalizeDirectoryLogin(login, field), Is.EqualTo(expected));

    [Test]
    public void PersonFilter_WhenExtraFilterGiven_ShouldAddItAndEscapeTheLogin()
    {
        var filter = SignInRules.PersonFilter(DirectoryLoginField.Username, "j*", "(memberOf=CN=Wilco,DC=x)");

        Assert.Multiple(() =>
        {
            Assert.That(filter, Does.Contain(@"(sAMAccountName=j\2a)"));
            Assert.That(filter, Does.EndWith("(memberOf=CN=Wilco,DC=x))"));
            Assert.That(filter, Does.StartWith("(&"));
        });
    }

    [TestCase("DC=example,DC=local", "example.local")]
    [TestCase("OU=Gens,DC=example,DC=local", "example.local")]
    [TestCase("o=entreprise", "o=entreprise")]
    public void DomainOf_WhenBaseGiven_ShouldGiveTheDomain(string baseDn, string expected) => Assert.That(SignInRules.DomainOf(baseDn), Is.EqualTo(expected));

    [TestCase("CN=Support expert,OU=Groupes,DC=x", "Support expert")]
    [TestCase(@"CN=Dupont\, Jean,OU=Gens,DC=x", "Dupont, Jean")]
    [TestCase("cn=labo", "labo")]
    public void CommonName_WhenDnGiven_ShouldGiveItsName(string dn, string expected) => Assert.That(SignInRules.CommonName(dn), Is.EqualTo(expected));

    [TestCase("unauthorized_client", null, false, true)]
    [TestCase("unauthorized_client", "Client not enabled to retrieve service account", true, true)]
    [TestCase("unauthorized_client", "Invalid client or Invalid client credentials", true, false)]
    [TestCase("invalid_scope", "Client not enabled to retrieve service account", true, false)]
    [TestCase("invalid_client", null, false, false)]
    public void SecretSeenAtSignIn_WhenNoTokenForAnApplication_ShouldNeverAcceptAWrongSecret(string error, string? description, bool isUnauthorized, bool expected) =>
        Assert.That(SignInRules.SecretSeenAtSignIn(error, description, isUnauthorized), Is.EqualTo(expected));

    [Test]
    public void EntraErrorCode_WhenDescriptionHasACode_ShouldExtractIt() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInRules.EntraErrorCode("AADSTS7000215: Invalid client secret provided."), Is.EqualTo("AADSTS7000215"));
            Assert.That(SignInRules.EntraErrorCode("invalid_client"), Is.Null);
        });

    [Test]
    public void ObjectGuid_WhenSixteenBytes_ShouldBeAGuid() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInRules.ObjectGuid(new byte[16]), Is.EqualTo(Guid.Empty.ToString()));
            Assert.That(SignInRules.ObjectGuid([1, 2, 3]), Is.Null);
        });
}

/// <summary>Validation shared by the OpenID wizard and "Set up Active Directory".</summary>
[TestFixture]
public sealed class SignInValidatorTests
{
    private static SignInProviderRequest Entra() => new()
    {
        Kind = SignInProviderKind.Entra, ButtonName = "Microsoft", Tenant = "contoso.onmicrosoft.com", ClientId = "3f2a8c51-6b0e-4d7a-9e12-0c55a7e391c4", Secret = "s3cr3t"
    };

    private static readonly DateOnly _Today = new(2026, 10, 23);

    [TestCase(null, SecretExpiryState.Unknown)]
    [TestCase("2027-10-23", SecretExpiryState.Valid)]
    [TestCase("2026-11-23", SecretExpiryState.Valid)]
    [TestCase("2026-11-22", SecretExpiryState.Soon)]
    [TestCase("2026-10-23", SecretExpiryState.Soon)]
    [TestCase("2026-10-22", SecretExpiryState.Expired)]
    public void SecretExpiry_WhenDateGiven_ShouldWarn30DaysBeforeAndFlagExpiredTheDayAfter(string? date, SecretExpiryState expected) =>
        Assert.That(SignInRules.SecretExpiry(date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), _Today, 30), Is.EqualTo(expected));

    [TestCase("http://198.51.100.2:8082/signin/callback", true)]
    [TestCase("http://labo.example.com/signin/callback", true)]
    [TestCase("https://labo.example.com/signin/callback", false)]
    [TestCase("http://localhost:5000/signin/callback", false)]
    [TestCase("http://127.0.0.1:5000/signin/callback", false)]
    [TestCase(null, false)]
    public void RedirectNeedsHttps_WhenTheReturnAddressIsHttpOutsideLocalhost_ShouldWarn(string? uri, bool expected) =>
        Assert.That(SignInRules.RedirectNeedsHttps(uri), Is.EqualTo(expected), "m6 : Entra ID refuse http hors localhost");

    [TestCase("https://w.example.com/signin/callback", "/connexion/retour", "https://w.example.com/connexion/retour")]
    [TestCase("https://w.example.com/signin/callback", "/signin/callback", "https://w.example.com/signin/callback")]
    [TestCase("https://w.example.com/base/signin/callback", null, "https://w.example.com/base/signin/callback")]
    [TestCase("https://w.example.com/connexion/retour", "/signin/callback", "https://w.example.com/signin/callback")]
    [TestCase("https://w.example.com/autre", "/signin/callback", null)]
    [TestCase("https://w.example.com/signin/callback?x=1", "/signin/callback", null)]
    [TestCase("javascript:alert(1)//signin/callback", "/signin/callback", null)]
    public void RedirectFor_WhenProviderHasItsOwnReturnPath_ShouldSendTheRegisteredOne(string requested, string? providerPath, string? expected) =>
        Assert.That(SignInRules.RedirectFor(requested, providerPath), Is.EqualTo(expected),
            "fournisseur d'avant = ancienne adresse inscrite, nouveau = /signin/callback");

    [TestCase("/signin/callback", true)]
    [TestCase("/base/signin/callback", true)]
    [TestCase("/connexion/retour", true)]
    [TestCase("/signin-oidc", false)]
    [TestCase("/signin/callback/autre", false)]
    public void IsReturnPath_WhenNewOrLegacyCallback_ShouldAccept(string path, bool expected) =>
        Assert.That(SignInRules.IsReturnPath(path), Is.EqualTo(expected), "nouveau chemin, ancien servi une version");

    [TestCase(SecretExpiryState.Valid, true)]
    [TestCase(SecretExpiryState.Soon, true)]
    [TestCase(SecretExpiryState.Expired, false)]
    [TestCase(SecretExpiryState.Unknown, false)]
    public void ReplacementExpiry_WhenTheSecretIsReplaced_ShouldProposeTheCurrentDateOnlyWhileItHolds(SecretExpiryState state, bool proposed)
    {
        var provider = new SignInProviderDto { Id = "p", SecretExpiry = state, SecretExpiresOn = state == SecretExpiryState.Unknown ? null : new DateOnly(2027, 1, 5) };

        Assert.That(SignInRules.ReplacementExpiry(provider), Is.EqualTo(proposed ? new DateOnly(2027, 1, 5) : (DateOnly?)null));
    }

    [Test]
    public void SecretExpiry_WhenWarningDelayChanged_ShouldFollowIt() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInRules.SecretExpiry(_Today.AddDays(45), _Today, 30), Is.EqualTo(SecretExpiryState.Valid));
            Assert.That(SignInRules.SecretExpiry(_Today.AddDays(45), _Today, 60), Is.EqualTo(SecretExpiryState.Soon));
            Assert.That(SignInRules.SecretDaysLeft(_Today.AddDays(12), _Today), Is.EqualTo(12));
            Assert.That(SignInRules.SecretDaysLeft(_Today.AddDays(-3), _Today), Is.EqualTo(-3));
        });

    [Test]
    public void Provider_WhenSecretExpiryOutOfRange_ShouldRefuseOnlyThat() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInValidator.Provider(Entra() with { SecretExpiresOn = new DateOnly(2027, 5, 1) }, false), Is.Null);
            Assert.That(SignInValidator.Provider(Entra() with { SecretExpiresOn = null }, false), Is.Null);
            Assert.That(SignInValidator.Provider(Entra() with { SecretExpiresOn = new DateOnly(1999, 1, 1) }, false), Is.Not.Null);
            Assert.That(SignInValidator.Provider(Entra() with { SecretExpiresOn = new DateOnly(2101, 1, 1) }, false), Is.Not.Null);
        });

    [Test]
    public void Provider_WhenEntraComplete_ShouldPass() => Assert.That(SignInValidator.Provider(Entra(), false), Is.Null);

    [Test]
    public void Provider_WhenSecretMissing_ShouldPassOnlyIfOneIsStored() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInValidator.Provider(Entra() with { Secret = null }, false), Is.EqualTo("Le secret est demandé."));
            Assert.That(SignInValidator.Provider(Entra() with { Secret = null }, true), Is.Null);
        });

    [TestCase("pas un domaine")]
    [TestCase("")]
    public void Provider_WhenTenantUnreadable_ShouldFail(string tenant) =>
        Assert.That(SignInValidator.Provider(Entra() with { Tenant = tenant }, true), Does.StartWith("Locataire : un domaine (contoso.onmicrosoft.com) ou son ident"));

    [TestCase("https://sso.example.com/realms/labo", true)]
    [TestCase("http://localhost:8080/realms/labo", true)]
    [TestCase("http://sso.example.com/realms/labo", false)]
    [TestCase("https://sso.example.com/?x=1", false)]
    [TestCase("pas une adresse", false)]
    public void Issuer_WhenAddressGiven_ShouldRequireHttpsExceptOnLoopback(string issuer, bool valid) =>
        Assert.That(SignInValidator.Issuer(issuer) is null, Is.EqualTo(valid));

    [Test]
    public void Provider_WhenGoogle_ShouldNotAskForAnIssuer() =>
        Assert.That(SignInValidator.Provider(new SignInProviderRequest
        {
            Kind = SignInProviderKind.Google, ButtonName = "Google", ClientId = "123.apps.googleusercontent.com", Secret = "x"
        }, false), Is.Null);

    [Test]
    public void Provider_WhenScopesOrClaimHaveSpacesOrQuotes_ShouldFail() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInValidator.Provider(Entra() with { Scopes = "openid \"x\"" }, true), Is.EqualTo("Scopes : des mots séparés par une espace."));
            Assert.That(SignInValidator.Provider(Entra() with { GroupsClaim = "mes groupes" }, true), Is.EqualTo(Messages.Connexion_Validation_GroupsClaim));
        });

    private static DirectorySettingsRequest Directory() => new()
    {
        Server = "ldaps://dc1.example.local:636", BindUser = "svc-wilco@example.local", Password = "x", BaseDn = "DC=example,DC=local"
    };

    [Test]
    public void Directory_WhenComplete_ShouldPass() => Assert.That(SignInValidator.Directory(Directory(), false), Is.Null);

    [TestCase("(memberOf=CN=Wilco,DC=x)", true)]
    [TestCase("(&(a=b)(c=d))", true)]
    [TestCase("memberOf=x", false)]
    [TestCase("(a=b))(", false)]
    [TestCase("(a=b)(c=d)", false)]
    public void Directory_WhenFilterGiven_ShouldBeOneBalancedFilter(string filter, bool valid) =>
        Assert.That(SignInValidator.Directory(Directory() with { UserFilter = filter }, true) is null, Is.EqualTo(valid));

    [Test]
    public void Directory_WhenPasswordMissing_ShouldPassOnlyIfOneIsStored() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInValidator.Directory(Directory() with { Password = null }, false), Is.EqualTo("Le mot de passe du compte de lecture est demandé."));
            Assert.That(SignInValidator.Directory(Directory() with { Password = null }, true), Is.Null);
        });

    [Test]
    public void Directory_WhenServerInClear_ShouldStillUseStartTls() =>
        Assert.That(SignInRules.ParseServer("ldap://dc1.example.local")!.Ldaps, Is.False, "ldap:// : StartTLS imposé, jamais en clair");

    [Test]
    public void SecretRequests_WhenLogged_ShouldNeverShowTheSecret() =>
        Assert.Multiple(() =>
        {
            Assert.That(Entra().ToString(), Does.Not.Contain("s3cr3t"));
            Assert.That((Directory() with { Password = "p4ss" }).ToString(), Does.Not.Contain("p4ss"));
            Assert.That(new DirectoryLoginRequest { Login = "j", Password = "p4ss" }.ToString(), Does.Not.Contain("p4ss"));
        });

    // In "mail address" mode, presence is read back by the address, never by the kept user name.
    [TestCase(DirectoryLoginField.Mail, "jdupont", "jean.dupont@corp.example", "jean.dupont@corp.example")]
    [TestCase(DirectoryLoginField.Mail, "jdupont", null, null)]
    [TestCase(DirectoryLoginField.Username, "jdupont", "jean.dupont@corp.example", "jdupont")]
    public void PresenceLogin_WhenTheDirectorySignsInByMail_ShouldUseTheAddress(DirectoryLoginField with, string login, string? email, string? expected) =>
        Assert.That(SignInRules.PresenceLogin(with, login, email), Is.EqualTo(expected));

    // Disabled AD account (ACCOUNTDISABLE) = gone.
    [TestCase("514", true)]
    [TestCase("66050", true)]
    [TestCase("512", false)]
    [TestCase("66048", false)]
    [TestCase(null, false)]
    public void AccountDisabled_WhenUserAccountControlHasTheDisabledBit_ShouldBeTrue(string? flags, bool expected) =>
        Assert.That(SignInRules.AccountDisabled(flags), Is.EqualTo(expected));
}
