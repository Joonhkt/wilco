using System.Security.Claims;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Middleware;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     Arming refusal (locked datacenter): logged once, by the operation or, failing that, by the refusal audit middleware. Rate
///     exceeded outside /mcp: grouped per person.
/// </summary>
[TestFixture]
public sealed class SecurityAuditMiddlewareTests
{
    private IAuditService _Audit = null!;
    private RefusalAuditThrottle _Throttle = null!;

    [SetUp]
    public void SetUp()
    {
        _Audit = Substitute.For<IAuditService>();
        _Throttle = new RefusalAuditThrottle(Substitute.For<ISettingsService>(), TimeProvider.System);
    }

    private static DefaultHttpContext Request()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/datacenters/dc1/node-tuning/pve1/governor";
        return context;
    }

    [Test]
    public async Task InvokeAsync_WhenLockedRefusalIsNotAuditedByItsOperation_ShouldAuditIt()
    {
        var context = Request();
        var middleware = new SecurityAuditMiddleware(_ => throw ApiException.Locked("Datacenter Paris verrouillé", "Paris"));

        await Assert.ThrowsAsync<ApiException>(() => middleware.InvokeAsync(context, _Audit, _Throttle));

        await _Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.AccessDenied, AuditEntityTypes.Security,
            "POST /api/datacenters/dc1/node-tuning/pve1/governor", Arg.Is<AuditContext>(c => !c.Success && c.CurrentDetail!.ToString().Contains("verrouillé")));
    }

    [Test]
    public async Task InvokeAsync_WhenOperationAuditedItsLockedRefusal_ShouldNotAuditItTwice()
    {
        var context = Request();
        var middleware = new SecurityAuditMiddleware(c =>
        {
            SecurityAuditMiddleware.MarkFailureAudited(c);
            throw ApiException.Locked("Datacenter Paris verrouillé", "Paris");
        });

        await Assert.ThrowsAsync<ApiException>(() => middleware.InvokeAsync(context, _Audit, _Throttle));

        await _Audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default!, default!);
    }

    private static DefaultHttpContext RateLimited(string person)
    {
        var context = Request();
        context.Request.Path = "/api/datacenters";
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", person)], "Test"));
        return context;
    }

    [Test]
    public async Task InvokeAsync_WhenTheApiRateIsExceededAgain_ShouldGroupTheAuditPerPerson()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ApiTokenSettings.RefusalGroupSeconds).Returns(600);
        var throttle = new RefusalAuditThrottle(settings, TimeProvider.System);
        var middleware = new SecurityAuditMiddleware(c =>
        {
            c.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(RateLimited("user:alice"), _Audit, throttle);
        await middleware.InvokeAsync(RateLimited("user:alice"), _Audit, throttle);
        await middleware.InvokeAsync(RateLimited("user:alice"), _Audit, throttle);
        await middleware.InvokeAsync(RateLimited("user:bob"), _Audit, throttle);

        await _Audit.Received(2).LogAsync(Arg.Any<AppUser>(), AuditActions.AccessDenied, AuditEntityTypes.Security, "POST /api/datacenters",
            Arg.Is<AuditContext>(c => !c.Success && c.CurrentDetail!.ToString().StartsWith("HTTP 429")));
        await _Audit.Received(1).LogAsync(Arg.Is<AppUser>(u => u.Id == "user:alice"), AuditActions.AccessDenied, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<AuditContext>());
    }

    [Test]
    public async Task InvokeAsync_WhenPrefetchIsRefused_ShouldNotAuditAnAccessDenied()
    {
        foreach (var status in new[] { StatusCodes.Status429TooManyRequests, StatusCodes.Status403Forbidden })
        {
            var middleware = new SecurityAuditMiddleware(c =>
            {
                c.Response.StatusCode = status;
                return Task.CompletedTask;
            });
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/api/prefetch";
            await middleware.InvokeAsync(context, _Audit, _Throttle);
        }

        await _Audit.DidNotReceive().LogAsync(Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<AuditContext>());
    }
}
