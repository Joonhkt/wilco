using System.Security.Claims;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Auth;

/// <summary>Email address read from the identity (lab reminders, answers to extension requests).</summary>
[TestFixture]
public sealed class AppUserTests
{
    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims ("upn")""", () => ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims("upn")),
            ("ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims (ClaimTypes.Upn)", () => ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims(ClaimTypes.Upn)),
            ("""ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims ("email")""", () => ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims("email")),
            ("ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims (ClaimTypes.Email)", () => ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims(ClaimTypes.Email)),
            ("""ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims ("unique_name")""", () => ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims("unique_name")),
            ("ResolveMailAddress_WhenEntraV2Token_ShouldUsePreferredUsername", ResolveMailAddress_WhenEntraV2Token_ShouldUsePreferredUsername),
            ("ResolveMailAddress_WhenTheFirstClaimIsNotAnAddress_ShouldSkipIt", ResolveMailAddress_WhenTheFirstClaimIsNotAnAddress_ShouldSkipIt),
            ("ResolveMailAddress_WhenNoClaimIsAnAddress_ShouldBeNull", ResolveMailAddress_WhenNoClaimIsAnAddress_ShouldBeNull));

        void ResolveMailAddress_WhenEntraV1TokenWithoutPreferredUsername_ShouldReadTheOtherClaims(string claim) =>
            // v1 token: neither "preferred_username" nor an address in the display name; the address is in "upn", "email" or "unique_name".
            Assert.That(AppUser.ResolveMailAddress(Principal((ClaimTypes.Name, "Léa Garnier"), (claim, "lea.garnier@example.com"))),
                Is.EqualTo("lea.garnier@example.com"));

        void ResolveMailAddress_WhenEntraV2Token_ShouldUsePreferredUsername() =>
            Assert.That(AppUser.ResolveMailAddress(Principal(("preferred_username", "lea.garnier@example.com"), ("name", "Léa Garnier"))),
                Is.EqualTo("lea.garnier@example.com"));

        void ResolveMailAddress_WhenTheFirstClaimIsNotAnAddress_ShouldSkipIt() =>
            // Local account: "preferred_username" is the sign-in identifier; a later claim may carry the address.
            Assert.That(AppUser.ResolveMailAddress(Principal(("preferred_username", "lea.garnier"), ("email", "lea@example.com"))), Is.EqualTo("lea@example.com"));

        void ResolveMailAddress_WhenNoClaimIsAnAddress_ShouldBeNull() =>
            Assert.That(AppUser.ResolveMailAddress(Principal(("preferred_username", "admin"), (ClaimTypes.Name, "Administrateur"))), Is.Null);
    }
}
