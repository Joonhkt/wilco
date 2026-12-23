using System.Security.Claims;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Hubs;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     A `docker:w` or `vms:w` token could open a shell (Docker terminal, console, node shell) through the WebSocket
///     relays, without `commands:w`, without arming or passkey, and the session survived its revocation. The relays and the 4 session
///     openings now refuse the personal token; the interface (its session) still gets through.
/// </summary>
[TestFixture]
public sealed class RelaysNotByTokenTests
{
    [Test]
    public async Task RequireRelayAuthorization_WhenCalledByAPersonalToken_ShouldFailWithTheShellMessage()
    {
        var requirements = Requirements(endpoints => endpoints.MapGet("/relais", () => "").RequireRelayAuthorization("Wilco.Console"));
        var token = await RunAsync(requirements, PersonalTokenAuthenticationHandler.SchemeName);
        var person = await RunAsync(requirements, "Bearer");

        Assert.Multiple(() =>
        {
            Assert.That(token.Succeeded, Is.False);
            Assert.That(ApiAuthorizationResultHandler.Denied(token.Failure), Is.EqualTo(Messages.Error_ApiToken_NoShell));
            Assert.That(person.Succeeded, Is.True, "l'interface garde ses relais");
        });
    }

    [Test]
    public void Denied_WhenTheHubRefusesAToken_ShouldKeepTheHubMessage() =>
        Assert.That(ApiAuthorizationResultHandler.Denied(AuthorizationFailure.Failed([new NotByTokenRequirement()])), Is.EqualTo(Messages.Error_ApiToken_NoHub));

    [TestCase(typeof(DockerHostController), nameof(DockerHostController.TerminalAsync))]
    [TestCase(typeof(DockerHostController), nameof(DockerHostController.LogsAsync))]
    [TestCase(typeof(DockerHostController), nameof(DockerHostController.AbandonSession))]
    [TestCase(typeof(GuestsController), nameof(GuestsController.OpenConsoleAsync))]
    [TestCase(typeof(NodesController), nameof(NodesController.OpenShellAsync))]
    public void OpenSession_WhenCalledByAnApiToken_ShouldBeRefused(Type controller, string action)
    {
        var refusal = AccountsNotByTokenTests.Run(controller.GetMethod(action)!, PersonalTokenAuthenticationHandler.SchemeName);

        Assert.Multiple(() =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(refusal?.Message, Is.EqualTo(Messages.Error_ApiToken_NoShell));
            Assert.That(AccountsNotByTokenTests.Run(controller.GetMethod(action)!, "Cookies"), Is.Null, "session de l'interface");
        });
    }

    [TestCase("DockerRelay")]
    [TestCase("ConsoleRelay")]
    [TestCase("NodeShellRelay")]
    public void Relay_WhenMapped_ShouldUseTheRelayAuthorization(string relay)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Hubs", relay + ".cs"));

        Assert.That(source, Does.Contain(".RequireRelayAuthorization(").And.Not.Contain(".RequireAuthorization(new AuthorizeAttribute"));
    }

    [Test]
    public void ShellMessage_ShouldExistInFrenchAndEnglish() =>
        Assert.That(Messages.ResourceManager.GetString(nameof(Messages.Error_ApiToken_NoShell), System.Globalization.CultureInfo.GetCultureInfo("en")),
            Is.Not.EqualTo(Messages.ResourceManager.GetString(nameof(Messages.Error_ApiToken_NoShell), System.Globalization.CultureInfo.GetCultureInfo("fr"))));

    private static List<IAuthorizationRequirement> Requirements(Action<IEndpointRouteBuilder> map)
    {
        var app = WebApplication.CreateBuilder().Build();
        map(app);
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).Single();
        var requirements = endpoint.Metadata.OfType<AuthorizationPolicy>().SelectMany(p => p.Requirements).ToList();
        requirements.AddRange(endpoint.Metadata.OfType<AuthorizeAttribute>().Where(a => a.Roles is not null)
            .Select(a => new Microsoft.AspNetCore.Authorization.Infrastructure.RolesAuthorizationRequirement(a.Roles!.Split(','))));
        return requirements;
    }

    private static async Task<AuthorizationResult> RunAsync(IReadOnlyList<IAuthorizationRequirement> requirements, string scheme)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice"), new Claim(ClaimTypes.Role, "Wilco.Console")], scheme));
        var context = new AuthorizationHandlerContext(requirements, user, null);
        foreach (var handler in requirements.OfType<IAuthorizationHandler>())
            await handler.HandleAsync(context);
        foreach (var roles in requirements.OfType<Microsoft.AspNetCore.Authorization.Infrastructure.RolesAuthorizationRequirement>())
            await roles.HandleAsync(context);
        return context.HasSucceeded ? AuthorizationResult.Success() : AuthorizationResult.Failed(AuthorizationFailure.Failed(context.PendingRequirements));
    }
}
