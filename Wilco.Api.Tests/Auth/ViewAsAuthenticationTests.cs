extern alias WilcoWeb;

using System.Security.Claims;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components.Authorization;
using AccessState = WilcoWeb::Wilco.Services.AccessState;
using ViewAsProvider = WilcoWeb::Wilco.Services.Auth.ViewAsAuthenticationStateProvider;
using ViewAsState = WilcoWeb::Wilco.Services.ViewAsState;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     "View as": the provider specific to this mode gives the interface (AuthorizeView, IsInRole) the roles of the viewed person.
///     On the API side, already covered: viewed rights limited to the caller's (AccessRulesTests.Within_WhenViewerCoversTheSeenScope_…),
///     read-only and refusal of a non-admin (RightsIntegrationTests.ViewAs_…).
/// </summary>
[TestFixture]
public sealed class ViewAsAuthenticationTests
{
    private sealed class SessionProvider(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }

    private static ClaimsPrincipal Admin() => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, "local:admin"), new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, "Admin"), new Claim("roles", "DevOps")],
        "Cookies"));

    [Test]
    public void GetAuthenticationStateAsync_WhenViewingAs_ShouldGiveTheInterfaceOnlyTheSeenRoles()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        ViewAsState viewAs = new();
        AccessState access = new(api, viewAs);
        ViewAsProvider provider = new(new SessionProvider(Admin()), viewAs, access);
        var notified = 0;
        provider.AuthenticationStateChanged += _ => notified++;
        async Task<ClaimsPrincipal> UserAsync() => (await provider.GetAuthenticationStateAsync()).User;
        async Task SeeAsync(params string[] roles)
        {
            api.GetMyAccessAsync(Arg.Any<CancellationToken>())
                .Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "user:7", Roles = roles, ViewAs = true }));
            viewAs.Start("user:7", "Zoé");
            await access.ReloadAsync();
        }

        Scenarios.RunEach(null, () =>
            {
                if (viewAs.Target is not null)
                    viewAs.Stop();
                api.ClearReceivedCalls();
            },
            ("V1 : AuthorizeView et IsInRole lisent les seuls rôles de la personne vue", () =>
            {
                SeeAsync("LectureInfra").GetAwaiter().GetResult();
                var user = UserAsync().GetAwaiter().GetResult();
                Assert.That(user.IsInRole("LectureInfra"), Is.True);
                Assert.That(user.IsInRole("Admin") || user.IsInRole("DevOps") || user.HasClaim("roles", "DevOps"), Is.False, "rôles de l'admin retirés");
                Assert.That((user.Identity?.Name, user.Identity?.IsAuthenticated, user.FindFirst(ClaimTypes.NameIdentifier)?.Value),
                    Is.EqualTo(("admin", (bool?)true, "local:admin")), "même session : l'API et l'audit restent ceux de l'admin");
            }),
            ("V3 : droits de la personne vue pas encore lus, aucun rôle", () =>
            {
                api.GetMyAccessAsync(Arg.Any<CancellationToken>())
                    .Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "local:admin", Roles = ["Admin"] }));
                access.ReloadAsync().GetAwaiter().GetResult();
                viewAs.Start("user:7", "Zoé");
                Assert.That(UserAsync().GetAwaiter().GetResult().Claims.Any(c => c.Type == ClaimTypes.Role), Is.False);
            }),
            ("V5 : quitter le mode rend les vrais rôles tout de suite, et le dit à l'interface", () =>
            {
                SeeAsync("LectureInfra").GetAwaiter().GetResult();
                notified = 0;
                viewAs.Stop();
                var user = UserAsync().GetAwaiter().GetResult();
                Assert.That((user.IsInRole("Admin"), user.IsInRole("LectureInfra"), notified), Is.EqualTo((true, false, 1)));
            }),
            ("V6 : circuit neuf (F5, adresse tapée) : hors du mode, vrais rôles", () =>
            {
                var fresh = new ViewAsState();
                var user = new ViewAsProvider(new SessionProvider(Admin()), fresh, new AccessState(api, fresh)).GetAuthenticationStateAsync().GetAwaiter().GetResult().User;
                Assert.That(user.IsInRole("Admin"), Is.True);
            }),
            ("V2 : jamais de rôle ajouté à une session qui n'en a pas (anonyme)", () =>
            {
                Assert.That(ViewAsPrincipal.Of(new ClaimsPrincipal(new ClaimsIdentity()), ["Admin"]).IsInRole("Admin"), Is.False);
            }));
    }
}
