using System.Security.Claims;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>An operation by its number (short or full); unknown and not visible receive the same response, nothing is revealed.</summary>
[TestFixture]
public sealed class OperationsControllerTests
{
    private static AuditEntryDto Entry(long id, string user, string dc) => new()
    {
        Id = id, UserId = user, UserEmail = $"{user}@x.example", Action = AuditActions.Reboot, EntityType = AuditEntityTypes.VirtualMachine, EntityId = "104", DatacenterId = dc,
        OperationNumber = "11131.26A-42"
    };

    private static OperationsController Controller(IInfraScope scope, IReadOnlyList<AuditEntryDto> entries, params string[] roles)
    {
        var audits = Substitute.For<IAuditRepository>();
        audits.QueryAsync(Arg.Any<AuditQuery>(), Arg.Any<CancellationToken>()).Returns(new AuditPage { Items = entries });
        return Controller(scope, audits, new JobPage(), null, roles);
    }

    private static OperationsController Controller(IInfraScope scope, IAuditRepository audits, JobPage found, JobDto? full, params string[] roles)
    {
        var views = Substitute.For<IMaintenanceViews>();
        views.CallerMaskAsync(Arg.Any<JobDto>(), Arg.Any<CancellationToken>()).Returns(GuestMask.None);
        return Controller(scope, audits, found, full, views, roles);
    }

    private static OperationsController Controller(IInfraScope scope, IAuditRepository audits, JobPage found, JobDto? full, IMaintenanceViews views, params string[] roles)
    {
        var jobs = Substitute.For<IJobRepository>();
        jobs.SearchAsync(Arg.Any<JobQuery>(), Arg.Any<CancellationToken>()).Returns(found);
        jobs.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(full);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        return new OperationsController(audits, jobs, scope, access, views)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test")) } }
        };
    }

    [Test]
    public async Task Get_WhenUnknownOrNotVisible_ShouldAnswerTheSameNotFound()
    {
        var scope = Substitute.For<IInfraScope>();
        scope.TextMaskAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(GuestMask.None);
        scope.SeesJob("dc1", "marie").Returns(false);
        scope.SeesJob("dc1", "paul").Returns(true);
        var entries = new[] { Entry(1, "marie", "dc1") };

        var unknown = await Assert.ThrowsAsync<ApiException>(async () => await Controller(scope, [], "Admin").GetAsync("26A-99", CancellationToken.None)) ?? throw new InvalidOperationException();
        var unreadable = await Assert.ThrowsAsync<ApiException>(async () => await Controller(scope, entries, "Operator").GetAsync("26a 42", CancellationToken.None)) ?? throw new InvalidOperationException();
        var garbage = await Assert.ThrowsAsync<ApiException>(async () => await Controller(scope, entries).GetAsync("hello", CancellationToken.None)) ?? throw new InvalidOperationException();
        var auditor = await Controller(scope, entries, UserRoles.ReadAudit.Split(',')[0]).GetAsync("11131.26A-42", CancellationToken.None);
        var mine = await Controller(scope, [Entry(2, "paul", "dc1")], "Operator").GetAsync("26A-42", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(unreadable.Message, Is.EqualTo(unknown.Message), "même texte, rien n'est révélé");
            Assert.That(garbage.Message, Is.EqualTo(unknown.Message));
            Assert.That((unreadable.StatusCode, unreadable.Code), Is.EqualTo((unknown.StatusCode, unknown.Code)));
            Assert.That(((ApiResponse<OperationDto>)((OkObjectResult)auditor.Result!).Value!).Data?.Number, Is.EqualTo("11131.26A-42"), "lecture de l'audit : tout se voit");
            Assert.That(((ApiResponse<OperationDto>)((OkObjectResult)mine.Result!).Value!).Data?.Entries, Has.Count.EqualTo(1), "le périmètre de la personne suffit");
        });
    }

    [Test]
    public async Task Get_WhenMoreThan200Entries_ShouldReadAllOrFlagTruncated()
    {
        var scope = Substitute.For<IInfraScope>();
        scope.TextMaskAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(GuestMask.None);
        scope.SeesJob(Arg.Any<string>(), Arg.Any<string?>()).Returns(true);
        var audits = Substitute.For<IAuditRepository>();
        // Two pages: the most recent (ids 201-400) then the oldest (ids 1-200).
        audits.QueryAsync(Arg.Is<AuditQuery>(q => q.Before == null), Arg.Any<CancellationToken>())
            .Returns(new AuditPage { Items = [.. Enumerable.Range(201, 200).Select(i => Entry(i, "paul", "dc1"))], NextCursor = 201 });
        audits.QueryAsync(Arg.Is<AuditQuery>(q => q.Before == 201), Arg.Any<CancellationToken>())
            .Returns(new AuditPage { Items = [.. Enumerable.Range(1, 200).Select(i => Entry(i, "paul", "dc1"))] });
        var complete = ((ApiResponse<OperationDto>)((OkObjectResult)(await Controller(scope, audits, new JobPage(), null, "Operator").GetAsync("26A-42", CancellationToken.None)).Result!).Value!).Data!;

        var endless = Substitute.For<IAuditRepository>();
        endless.QueryAsync(Arg.Any<AuditQuery>(), Arg.Any<CancellationToken>()).Returns(call =>
            new AuditPage { Items = [Entry(call.Arg<AuditQuery>().Before ?? 1_000_000, "paul", "dc1")], NextCursor = (call.Arg<AuditQuery>().Before ?? 1_000_000) - 1 });
        var capped = ((ApiResponse<OperationDto>)((OkObjectResult)(await Controller(scope, endless, new JobPage(), null, "Operator").GetAsync("26A-42", CancellationToken.None)).Result!).Value!).Data!;

        Assert.Multiple(() =>
        {
            Assert.That(complete.Entries, Has.Count.EqualTo(400), "toutes les pages lues, le début du job y est");
            Assert.That(complete.Truncated, Is.False);
            Assert.That(capped.Truncated, Is.True, "plafond atteint : la page le dit");
        });
    }

    [Test]
    public async Task Get_WhenCallerSeesOnlyPartOfDatacenter_ShouldMaskMaintenanceJob()
    {
        var scope = Substitute.For<IInfraScope>();
        scope.SeesJob(Arg.Any<string>(), Arg.Any<string?>()).Returns(true);
        var summary = new JobSummaryDto { Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "DC", RequestedBy = "paul", OperationNumber = "11131.26A-42" };
        var full = new JobDto
        {
            Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "DC", RequestedBy = "paul", OperationNumber = "11131.26A-42",
            Steps = [new JobStepDto { Index = 0, Label = "Migrer web-secret", Guest = new GuestTarget { DatacenterId = "dc1", VmId = 100 } }, new JobStepDto { Index = 1, Label = "Migrer web-ok", Guest = new GuestTarget { DatacenterId = "dc1", VmId = 101 } }]
        };
        var views = Substitute.For<IMaintenanceViews>();
        views.CallerMaskAsync(Arg.Any<JobDto>(), Arg.Any<CancellationToken>()).Returns(GuestMask.Of([(100, "web-secret")]));
        scope.TextMaskAsync("dc1", Arg.Any<CancellationToken>()).Returns(GuestMask.Of([(100, "web-secret")], ["pve-hidden"]));
        // Audit entries of the steps (launched under the requester's identity, so visible to them): the hidden VM disappears, the texts are
        // masked.
        var audits = Substitute.For<IAuditRepository>();
        audits.QueryAsync(Arg.Any<AuditQuery>(), Arg.Any<CancellationToken>()).Returns(new AuditPage
        {
            Items =
            [
                Entry(1, "paul", "dc1") with { EntityId = "100", EntityName = "web-secret" },
                Entry(2, "paul", "dc1") with { EntityId = "101", EntityName = "web-ok", Details = "Migrer web-ok vers pve-hidden" }
            ]
        });

        var response = await Controller(scope, audits, new JobPage { Items = [summary] }, full, views, "Operator").GetAsync("26A-42", CancellationToken.None);
        var operation = ((ApiResponse<OperationDto>)((OkObjectResult)response.Result!).Value!).Data!;
        var job = operation.Job!;

        Assert.Multiple(() =>
        {
            Assert.That(string.Join(" | ", job.Steps.Select(s => s.Label)), Does.Not.Contain("web-secret").And.Contain("web-ok"), "la VM hors périmètre n'est jamais nommée");
            Assert.That(operation.Entries.Select(e => e.EntityId), Is.EqualTo(new[] { "101" }), "l'entrée d'audit de la VM masquée est écartée");
            Assert.That(operation.Entries[0].Details, Does.Not.Contain("pve-hidden"), "le nœud hors périmètre est masqué dans les détails");
        });
    }
}
