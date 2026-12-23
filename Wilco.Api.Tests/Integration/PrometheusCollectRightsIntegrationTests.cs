using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Prometheus scrape key and /metrics page reserved to admins: a read-only admin ("Audit log" on everything) sees the state, a settings
///     admin creates and revokes; Support, Proxmox, a limited role or an admin of a single datacenter are refused, by role as by function.
/// </summary>
[TestFixture]
public sealed class PrometheusCollectRightsIntegrationTests
{
    private const string Collect = "/api/prometheus/collect";
    private const string Me = "dev-tester@example.com";

    [TestCase(UserRoles.Support)]
    [TestCase(UserRoles.Proxmox)]
    public async Task Collect_WhenBaseRoleIsNotAdmin_ShouldRefuseStateCreationAndMetrics(string role)
    {
        await using var factory = new ApiFactory(roles: role);
        using var client = factory.CreateClient();

        using var state = await client.GetAsync(Collect);
        using var created = await client.PostAsync(Collect, null);
        using var metrics = await client.GetAsync("/metrics");

        Assert.Multiple(() =>
        {
            Assert.That(state.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(metrics.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Collect_WhenAdminReadOnly_ShouldShowTheStateButNotCreate()
    {
        // "Read-only admin" role: only the "Audit log" function, on everything (created by an admin, then the person's only role).
        await using var factory = new ApiFactory(roles: "Aucun");
        using var client = factory.CreateClient();
        await AssignAsync(factory, Profiles.AdminInfra, ScopeType.All, null);
        using var role = await client.PostAsJsonAsync("/api/rights/roles",
            new RoleUpsertRequest { Name = "Admin en lecture", Description = "Journal d'audit", Functions = [Capabilities.AuditRead] });
        var roleId = (await role.Content.ReadFromJsonAsync<ApiResponse<RoleDto>>(ApiFactory.Json))!.Data!.Id;
        await AssignAsync(factory, roleId, ScopeType.All, null);

        using var state = await client.GetAsync(Collect);
        using var created = await client.PostAsync(Collect, null);
        using var metrics = await client.GetAsync("/metrics");

        Assert.Multiple(() =>
        {
            Assert.That(state.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(metrics.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "admise, page coupée par défaut");
        });
    }

    [Test]
    public async Task Collect_WhenSettingsManagerWithoutAuditRead_ShouldRefuseWith403()
    {
        // "Settings" alone: the page opens, but the scrape key (metrics:r) requires admin or audit on everything: flat refusal, not a 400.
        await using var factory = new ApiFactory(roles: "Aucun");
        using var client = factory.CreateClient();
        await AssignAsync(factory, Profiles.AdminInfra, ScopeType.All, null);
        using var role = await client.PostAsJsonAsync("/api/rights/roles",
            new RoleUpsertRequest { Name = "Paramètres seuls", Description = "Paramètres", Functions = [Capabilities.SettingsManage] });
        var roleId = (await role.Content.ReadFromJsonAsync<ApiResponse<RoleDto>>(ApiFactory.Json))!.Data!.Id;
        await AssignAsync(factory, roleId, ScopeType.All, null);

        using var created = await client.PostAsync(Collect, null);
        var body = await created.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body?.Error?.Message, Is.EqualTo(global::Entities.Resources.Messages.Error_Prometheus_CollectNeedsAudit));
        });
    }

    [Test]
    public async Task Collect_WhenOnlyTheAuditFunctionClaimWithoutAssignment_ShouldRefuse()
    {
        // A function role received from the identity provider opens the door (set of roles), not the function on everything.
        await using var factory = new ApiFactory(roles: UserRoles.Of(Capabilities.AuditRead));
        using var client = factory.CreateClient();

        var (state, metrics) = await StatusAsync(client);

        Assert.That((state, metrics), Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)));
    }

    [Test]
    public async Task Collect_WhenRightsComeFromAssignments_ShouldOpenOnlyToAnAdminOnEverything()
    {
        // No base role: only the assignments of the Permissions page count (functions, scopes).
        await using var factory = new ApiFactory(roles: "Aucun");
        using var client = factory.CreateClient();

        var none = await StatusAsync(client);
        await AssignAsync(factory, Profiles.OperateurInfra, ScopeType.All, null);
        var operatorRole = await StatusAsync(client);
        await AssignAsync(factory, Profiles.AdminInfra, ScopeType.Datacenter, "dc-autre");
        var datacenterAdmin = await StatusAsync(client);
        await AssignAsync(factory, Profiles.AdminInfra, ScopeType.All, null);
        using var created = await client.PostAsync(Collect, null);
        var admin = await StatusAsync(client);

        Assert.Multiple(() =>
        {
            Assert.That(none, Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)));
            Assert.That(operatorRole, Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)));
            Assert.That(datacenterAdmin, Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)), "admin d'un seul datacenter");
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(admin, Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)), "clé créée : page ouverte");
        });
    }

    private static async Task<(HttpStatusCode State, HttpStatusCode Metrics)> StatusAsync(HttpClient client)
    {
        using var state = await client.GetAsync(Collect);
        using var metrics = await client.GetAsync("/metrics");
        return (state.StatusCode, metrics.StatusCode);
    }

    /// <summary>Replaces the person's assignments with a single one.</summary>
    private static async Task AssignAsync(ApiFactory factory, string profile, ScopeType scope, string? scopeId)
    {
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.RoleAssignments.RemoveRange(db.RoleAssignments.Where(a => a.PrincipalId == Me));
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.User, PrincipalId = Me, Profile = profile, ScopeType = scope, ScopeId = scopeId, CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = "test"
            });
            await db.SaveChangesAsync();
        }

        factory.Services.GetRequiredService<IAccessResolver>().Invalidate();
    }
}
