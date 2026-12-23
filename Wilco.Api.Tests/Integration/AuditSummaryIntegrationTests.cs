using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Audit log summary for the Administration page (GET /api/audit/summary): entries of the last days, denied accesses of the
///     last hours (who, where, without duplicates), last successful administration changes only, periods and number of
///     changes adjustable in the Settings page.
/// </summary>
[TestFixture]
public sealed class AuditSummaryIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task GetSummary_WhenAuditHasEntries_ShouldCountRecentEntriesAndDenialsAndListAdministrationChanges()
    {
        var now = DateTimeOffset.UtcNow;
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        await InsertAsync(audit, Entry(AuditActions.Start, AuditEntityTypes.VirtualMachine, now.AddDays(-10)));
        await InsertAsync(audit, Entry(AuditActions.AccessDenied, AuditEntityTypes.Security, now.AddHours(-30), "old@example.com"));
        await InsertAsync(audit, Entry(AuditActions.AccessDenied, AuditEntityTypes.Security, now, "karim@example.com", "Metz"));
        await InsertAsync(audit, Entry(AuditActions.AccessDenied, AuditEntityTypes.Security, now, "KARIM@example.com", "Metz"));
        await InsertAsync(audit, Entry(AuditActions.AccessDenied, AuditEntityTypes.Security, now, "lea@example.com"));
        await InsertAsync(audit, Entry(AuditActions.SettingUpdate, AuditEntityTypes.Setting, now, entity: "Durée de l'armement"));
        await InsertAsync(audit, Entry(AuditActions.IntegrationTest, AuditEntityTypes.Integration, now));
        await InsertAsync(audit, Entry(AuditActions.Update, AuditEntityTypes.Datacenter, now, entity: "Paris DC1"));
        await InsertAsync(audit, Entry(AuditActions.Update, AuditEntityTypes.VirtualMachine, now));
        await InsertAsync(audit, Entry(AuditActions.RightGrant, AuditEntityTypes.User, now, success: false));
        await InsertAsync(audit, Entry(AuditActions.ViewAsStart, AuditEntityTypes.User, now, entity: "Karim Benali"));
        await InsertAsync(audit, Entry(AuditActions.PasswordChange, AuditEntityTypes.User, now));
        await InsertAsync(audit, Entry(AuditActions.GroupCreate, AuditEntityTypes.Group, now, entity: "Support"));
        await InsertAsync(audit, Entry(AuditActions.RoleUpdate, AuditEntityTypes.Role, now, entity: "Support client"));
        var lastWeek = await audit.QueryAsync(new AuditQuery { From = now.AddDays(-7), PageSize = 5000 }, CancellationToken.None);

        var summary = await SummaryAsync();

        Assert.Multiple(() =>
        {
            Assert.That(summary.Days, Is.EqualTo(7));
            Assert.That(summary.Hours, Is.EqualTo(24));
            Assert.That(summary.Entries, Is.EqualTo(lastWeek.Items.Count), "entrées des 7 derniers jours, celle d'il y a 10 jours exclue");
            Assert.That(summary.AccessDenied, Is.EqualTo(3), "refus des 24 dernières heures");
            Assert.That(summary.DeniedUsers, Is.EqualTo(new[] { "lea@example.com", "KARIM@example.com" }), "le plus récent d'abord, sans doublon");
            Assert.That(summary.DeniedDatacenters, Is.EqualTo(new[] { "Metz" }));
            Assert.That(summary.Changes.Select(c => c.Action), Is.EqualTo(new[]
            {
                AuditActions.RoleUpdate, AuditActions.GroupCreate, AuditActions.Update, AuditActions.SettingUpdate
            }), "changements réussis de l'administration, 5 au plus, sans test, échec, « voir comme » ni changement sur son propre compte");
            Assert.That(summary.Changes.Single(c => c.Action == AuditActions.Update).EntityType, Is.EqualTo(AuditEntityTypes.Datacenter));
        });
    }

    [Test]
    public async Task GetSummary_WhenChangesSettingIsLowered_ShouldListThatManyChanges()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        await InsertAsync(audit, Entry(AuditActions.RoleUpdate, AuditEntityTypes.Role, DateTimeOffset.UtcNow, entity: "Support client"));
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{AuditSettings.SummaryChanges.Key}", new SettingUpdateRequest { Value = "2" });
        saved.EnsureSuccessStatusCode();

        var summary = await SummaryAsync();

        Assert.That(summary.Changes.Select(c => c.Action), Is.EqualTo(new[] { AuditActions.SettingUpdate, AuditActions.RoleUpdate }),
            "le réglage lui-même est le dernier changement");
    }

    private async Task<AuditSummaryDto> SummaryAsync()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<AuditSummaryDto>>("/api/audit/summary", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static Task InsertAsync(IAuditRepository audit, AuditRecord record) => audit.InsertAsync(record, CancellationToken.None);

    private static AuditRecord Entry(string action, string entityType, DateTimeOffset at, string user = "am@example.com", string? datacenter = null,
        string? entity = null, bool success = true) => new()
    {
        Timestamp = at,
        UserId = "user:" + user,
        UserEmail = user,
        Action = action,
        EntityType = entityType,
        EntityId = entity ?? action,
        EntityName = entity,
        DatacenterId = datacenter?.ToLowerInvariant(),
        DatacenterName = datacenter,
        Success = success
    };
}
