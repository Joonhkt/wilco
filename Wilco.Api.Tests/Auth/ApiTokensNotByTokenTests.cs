using System.Reflection;
using System.Security.Claims;
using Entities.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     An API token does not manage tokens (its owner's in My account, other people's in Permissions › Tokens): no creation,
///     renewal, rights change or revocation; otherwise a stolen token widens or extends itself. The lists stay open to it.
/// </summary>
[TestFixture]
public sealed class ApiTokensNotByTokenTests
{
    private IApiTokenService _Tokens = null!;

    [SetUp]
    public void SetUp() => _Tokens = Substitute.For<IApiTokenService>();

    [TestCase(nameof(ApiTokensController.CreateAsync), 2)]
    [TestCase(nameof(ApiTokensController.RenewAsync), 2)]
    [TestCase(nameof(ApiTokensController.UpdateScopeAsync), 3)]
    [TestCase(nameof(ApiTokensController.RevokeAsync), 2)]
    public async Task MyToken_WhenWrittenByAnApiToken_ShouldBeRefusedBeforeTheService(string action, int parameters) =>
        await AssertRefusedAsync(Mine(PersonalTokenAuthenticationHandler.SchemeName), action, parameters);

    [TestCase(nameof(ApiTokensAdminController.UpdateScopeAsync), 3)]
    [TestCase(nameof(ApiTokensAdminController.RevokeAsync), 2)]
    public async Task AnyToken_WhenWrittenByAnApiToken_ShouldBeRefusedBeforeTheService(string action, int parameters) =>
        await AssertRefusedAsync(Admin(PersonalTokenAuthenticationHandler.SchemeName), action, parameters);

    [Test]
    public async Task Revoke_WhenCalledFromAPersonSession_ShouldReachTheService()
    {
        Assert.Multiple(async () =>
        {
            Assert.That(await RefusalAsync(Mine("Cookies"), nameof(ApiTokensController.RevokeAsync), 7L, CancellationToken.None), Is.Null);
            Assert.That(await RefusalAsync(Admin("Cookies"), nameof(ApiTokensAdminController.RevokeAsync), 8L, CancellationToken.None), Is.Null);
        });
        await _Tokens.Received(1).RevokeAsync(7L, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        await _Tokens.Received(1).RevokeAnyAsync(8L, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task List_WhenCalledByAnApiToken_ShouldStayOpen() =>
        Assert.Multiple(async () =>
        {
            Assert.That(await RefusalAsync(Mine(PersonalTokenAuthenticationHandler.SchemeName), nameof(ApiTokensController.ListAsync), CancellationToken.None), Is.Null);
            Assert.That(await RefusalAsync(Admin(PersonalTokenAuthenticationHandler.SchemeName), nameof(ApiTokensAdminController.ListAsync), CancellationToken.None), Is.Null);
        });

    private async Task AssertRefusedAsync(ControllerBase controller, string action, int parameters)
    {
        // The refusal comes before any read of the parameters: they stay empty, the cancellation token last.
        var refusal = await RefusalAsync(controller, action, [.. Enumerable.Repeat<object?>(null, parameters - 1), CancellationToken.None]);

        Assert.Multiple(() =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden), "geste ouvert à un jeton d'API");
            Assert.That(refusal?.Message, Is.EqualTo(Messages.Error_ApiToken_ViaToken));
            Assert.That(_Tokens.ReceivedCalls(), Is.Empty);
        });
    }

    /// <summary>The action's refusal, whether it comes from a filter (attribute) or from the action itself; null if it passes.</summary>
    private static async Task<ApiException?> RefusalAsync(ControllerBase controller, string action, params object?[] arguments)
    {
        var method = controller.GetType().GetMethod(action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
        var scheme = controller.HttpContext.User.Identity!.AuthenticationType!;
        if (AccountsNotByTokenTests.Run(method, scheme) is { } filtered)
            return filtered;
        var defaults = method.GetParameters().Select((p, i) => arguments[i] ?? (p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)).ToArray();
        try
        {
            await (Task)method.Invoke(controller, defaults)!;
            return null;
        }
        catch (ApiException refused)
        {
            return refused;
        }
        catch (TargetInvocationException e) when (e.InnerException is ApiException refused)
        {
            return refused;
        }
    }

    private ApiTokensController Mine(string scheme) =>
        new(_Tokens, Substitute.For<IAccessContext>(), Substitute.For<ICurrentUserAccessor>()) { ControllerContext = Context(scheme) };

    private ApiTokensAdminController Admin(string scheme) => new(_Tokens, Substitute.For<ICurrentUserAccessor>()) { ControllerContext = Context(scheme) };

    private static ControllerContext Context(string scheme) =>
        new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], scheme)) } };
}
