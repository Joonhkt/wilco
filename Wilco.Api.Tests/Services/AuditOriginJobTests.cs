using System.Security.Claims;
using Entities.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>The audit of a job step executed after the request keeps the origin of the launch (token, MCP, screen), never
/// "system".</summary>
[TestFixture]
public sealed class AuditOriginJobTests
{
    private static async Task<string?> OriginWrittenAsync(AppUser user, HttpContext? current, AuditContext? context = null) =>
        (await WrittenAsync(user, current, context))?.Origin;

    private static async Task<AuditRecord?> WrittenAsync(AppUser user, HttpContext? current, AuditContext? context)
    {
        AuditRecord? written = null;
        var repository = Substitute.For<IAuditRepository>();
        repository.InsertAsync(Arg.Do<AuditRecord>(r => written = r), Arg.Any<CancellationToken>()).Returns("n");
        var http = Substitute.For<IHttpContextAccessor>();
        http.HttpContext.Returns(current);
        var service = new AuditService(repository, TimeProvider.System, http, NullLogger<AuditService>.Instance);

        await service.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, "job1", context);

        return written;
    }

    // Job launched by a request: its first audit write may happen while the request is ending (context already returned, IFeatureCollection
    // disposed). The entry is written with the origin of the launch; nothing throws (otherwise the job stops "on an unexpected error", with no
    // step).
    [TestCase(true)]
    [TestCase(false)]
    public async Task LogAsync_WhenTheLaunchingRequestIsAlreadyDisposed_ShouldWriteTheEntryWithoutThrowing(bool success)
    {
        var request = new DefaultHttpContext { Request = { Path = "/api/v1/jobs" } };
        var launcher = AppUser.FromHttpContext(request);
        request.Uninitialize();

        Assert.That(await OriginWrittenAsync(launcher, request, new AuditContext { Success = success }), Is.EqualTo(AuditOrigins.Ui));
    }

    [TestCase("/api/v1/datacenters", AuditOrigins.Ui)]
    [TestCase("/mcp", AuditOrigins.Mcp)]
    public async Task LogAsync_WhenAStepRunsAfterTheRequestEnded_ShouldKeepTheLaunchOrigin(string path, string expected)
    {
        var request = new DefaultHttpContext { Request = { Path = path } };
        var launcher = AppUser.FromHttpContext(request);

        // No more request (null HttpContext): job step executed as a background task.
        Assert.That(await OriginWrittenAsync(launcher, null), Is.EqualTo(expected));
    }

    // Job launched by an API/MCP key: its steps, written after the request (context cleared or returned), keep the key's number (leak,
    // revocation).
    [TestCase(false)]
    [TestCase(true)]
    public async Task LogAsync_WhenATokenLaunchedJobWritesAfterTheRequest_ShouldKeepTheTokenNumber(bool disposed)
    {
        var request = new DefaultHttpContext { Request = { Path = "/api/v1/jobs" } };
        request.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("oid", "u-limited"), new Claim("preferred_username", "limited@x"), new Claim(ApiTokenService.TokenIdClaim, "42")], "PersonalToken"));
        var launcher = AppUser.FromHttpContext(request);
        request.Uninitialize();

        var written = await WrittenAsync(launcher, disposed ? request : null, new AuditContext { Details = "step" });

        Assert.That(written?.Details, Does.Contain("42"));
    }

    [Test]
    public async Task LogAsync_WhenNobodyLaunchedIt_ShouldBeSystem() =>
        Assert.That(await OriginWrittenAsync(new AppUser("u", "u@x", [], null, null), null), Is.EqualTo(AuditOrigins.System));

    // The termproxy of a node shell recorded with its UPID (author recovered), never "running" (not resumed).
    [Test]
    public async Task LogAsync_WhenASessionUpidIsGiven_ShouldStoreItAsFinishedNotRunning()
    {
        AuditRecord? written = null;
        var repository = Substitute.For<IAuditRepository>();
        repository.InsertAsync(Arg.Do<AuditRecord>(r => written = r), Arg.Any<CancellationToken>()).Returns("n");
        var service = new AuditService(repository, TimeProvider.System, Substitute.For<IHttpContextAccessor>(), NullLogger<AuditService>.Instance);
        const string upid = "UPID:pve1:00001234:00005678:6728A000:termproxy:shell:wilco@pam:";

        await service.LogAsync(new AppUser("u", "u@x", [], null, null), AuditActions.NodeShell, AuditEntityTypes.Node, "pve1", new AuditContext { SessionUpid = upid });

        Assert.That((written?.Upid, written?.TaskStatus), Is.EqualTo((upid, nameof(TaskState.Ok))));
    }
}
