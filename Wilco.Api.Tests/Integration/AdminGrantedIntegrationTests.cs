using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "New administrator" in notifications: a granted admin role notifies once
///     (notification and audit read by the bell), a new save does not notify, neither does an ordinary role, and an action awaiting
///     another admin only notifies once confirmed.
/// </summary>
[TestFixture]
public sealed class AdminGrantedIntegrationTests
{
    private readonly CapturingEvents _Events = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<INotificationEvents>();
            services.AddSingleton<INotificationEvents>(_Events);
        }));
        _Client = _Api.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    /// <summary>Each test starts without a local admin: a granted admin role takes effect immediately (no other admin to confirm it with).</summary>
    [TearDown]
    public async Task TearDown()
    {
        await using var db = await Db();
        await db.RoleAssignments.Where(a => a.Profile == Profiles.AdminInfra).ExecuteDeleteAsync();
        await db.GroupMembers.ExecuteDeleteAsync();
    }

    [Test]
    public async Task Grant_WhenAdminInfraIsGiven_ShouldNotifyOnceAndAuditIt()
    {
        var user = await UserAsync("nouvel.admin");

        await GrantAsync(user, Profiles.AdminInfra, HttpStatusCode.OK);
        var sent = await SentAsync(user, 1);

        Assert.Multiple(async () =>
        {
            Assert.That(sent, Has.Count.EqualTo(1));
            Assert.That(sent[0].Title.ToString(), Does.Contain("nouvel.admin"));
            Assert.That(sent[0].Link, Is.EqualTo("/rights?account=" + user));
            Assert.That(await AuditCountAsync(user), Is.EqualTo(1), "ligne « Nouvel administrateur » lue par la cloche");
            Assert.That(await _Client.GetStringAsync("/api/bell"), Does.Contain("admin:granted:").And.Contain("nouvel.admin"), "cloche des admins");
        });
    }

    [Test]
    public async Task SetMembers_WhenSavedAgainUnchanged_ShouldNotNotifyTwice()
    {
        var user = await UserAsync("membre.admin");
        await using (var db = await Db())
        {
            db.Groups.Add(new GroupRow { Id = "g-admins", Name = "Admins", Description = "", CreatedAt = DateTimeOffset.UtcNow });
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.Group, PrincipalId = "g-admins", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = "test"
            });
            await db.SaveChangesAsync();
        }

        var first = await _Client.PutAsJsonAsync("/api/rights/groups/g-admins/members", new GroupMembersRequest { UserIds = [user] });
        await SentAsync(user, 1);
        var again = await _Client.PutAsJsonAsync("/api/rights/groups/g-admins/members", new GroupMembersRequest { UserIds = [user] });
        await Task.Delay(300);

        Assert.Multiple(async () =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK), await first.Content.ReadAsStringAsync());
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.OK), await again.Content.ReadAsStringAsync());
            Assert.That(_Events.For(user), Has.Count.EqualTo(1), "une seule fois par rôle reçu");
            Assert.That(await AuditCountAsync(user), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Grant_WhenTheRoleIsNotAnAdminRole_ShouldNotNotify()
    {
        var user = await UserAsync("simple.lecteur");

        await GrantAsync(user, Profiles.LectureInfra, HttpStatusCode.OK);
        await Task.Delay(300);

        Assert.Multiple(async () =>
        {
            Assert.That(_Events.For(user), Is.Empty);
            Assert.That(await AuditCountAsync(user), Is.Zero);
        });
    }

    [Test]
    public async Task Grant_WhenItWaitsForAnotherAdmin_ShouldNotNotifyBeforeTheConfirmation()
    {
        var first = await UserAsync("premier.admin");
        await GrantAsync(first, Profiles.AdminInfra, HttpStatusCode.OK);
        var second = await UserAsync("second.admin");

        await GrantAsync(second, Profiles.AdminInfra, HttpStatusCode.Accepted);
        await Task.Delay(300);

        Assert.Multiple(async () =>
        {
            Assert.That(_Events.For(second), Is.Empty, "demande envoyée, rien de donné");
            Assert.That(await AuditCountAsync(second), Is.Zero);
        });
    }

    private async Task<string> UserAsync(string login)
    {
        var response = await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login, Enabled = true });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json))!.Data!.User.Id;
    }

    private async Task GrantAsync(string user, string profile, HttpStatusCode expected)
    {
        var response = await _Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = user, Profile = profile, ScopeType = ScopeType.All });
        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
    }

    /// <summary>The notification goes out separately (Task.Run): waited for up to 5 s.</summary>
    private async Task<IReadOnlyList<NotificationOccurrence>> SentAsync(string user, int count)
    {
        for (var i = 0; i < 50 && _Events.For(user).Count < count; i++)
            await Task.Delay(100);
        return _Events.For(user);
    }

    private async Task<int> AuditCountAsync(string user)
    {
        await using var db = await _Api.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.CountAsync(a => a.Action == AuditActions.AdminGranted && a.EntityId == user);
    }

    private Task<WilcoDbContext> Db() => _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    /// <summary>One-off events kept in memory: no mail or Teams.</summary>
    private sealed class CapturingEvents : INotificationEvents
    {
        private readonly ConcurrentQueue<NotificationOccurrence> _Raised = new();

        public IReadOnlyList<NotificationOccurrence> For(string subject) =>
            [.. _Raised.Where(o => o.EventId == NotificationCatalog.AdminGranted && o.Subject == subject)];

        public Task<IReadOnlyList<IntegrationType>> TargetsAsync(NotificationOccurrence occurrence, CancellationToken ct) => Task.FromResult<IReadOnlyList<IntegrationType>>([]);
        public Task<IReadOnlyList<IntegrationType>> ChosenAsync(string eventId, CancellationToken ct) => Task.FromResult<IReadOnlyList<IntegrationType>>([]);
        public Task<bool> IsSilencedAsync(string datacenter, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> SendsAsync(NotificationOccurrence occurrence, CancellationToken ct) => Task.FromResult(false);

        public Task RaiseAsync(NotificationOccurrence occurrence)
        {
            _Raised.Enqueue(occurrence);
            return Task.CompletedTask;
        }

        public Task RaiseWebhooksAsync(NotificationOccurrence occurrence) => Task.CompletedTask;
    }
}
