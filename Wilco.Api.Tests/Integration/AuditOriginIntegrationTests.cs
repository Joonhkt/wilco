using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>Audit log: origin filter (the screen counts the earlier entries) and "Hide sign-ins".</summary>
[TestFixture]
public sealed class AuditOriginIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task QueryAsync_WhenHidingLogins_ShouldKeepFailedLoginsAndOtherActions()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        await InsertAsync(audit, AuditActions.LocalLogin, true, null);
        await InsertAsync(audit, AuditActions.LocalLogin, false, null);
        await InsertAsync(audit, AuditActions.Start, true, null);

        var page = await audit.QueryAsync(new AuditQuery { HideLogins = true, PageSize = 100 }, CancellationToken.None);

        Assert.That(page.Items.Where(e => e.EntityType == AuditEntityTypes.User).Select(e => (e.Action, e.Success)),
            Is.EquivalentTo(new[] { (AuditActions.LocalLogin, false), (AuditActions.Start, true) }), "l'échec de connexion reste visible");
    }

    [Test]
    public async Task QueryAsync_WhenFilteringByOrigin_ShouldCountEntriesWithoutOriginAsTheScreen()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        await InsertAsync(audit, AuditActions.Start, true, null);
        await InsertAsync(audit, AuditActions.Stop, true, AuditOrigins.Ui);
        await InsertAsync(audit, AuditActions.Reboot, true, AuditOrigins.Mcp);
        await InsertAsync(audit, AuditActions.Update, true, AuditOrigins.Token);

        var screen = await audit.QueryAsync(new AuditQuery { Origins = [AuditOrigins.Ui], PageSize = 100 }, CancellationToken.None);
        var apis = await audit.QueryAsync(new AuditQuery { Origins = [AuditOrigins.Mcp, AuditOrigins.Token], PageSize = 100 }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(screen.Items.Where(e => e.EntityType == AuditEntityTypes.User).Select(e => e.Action), Is.EquivalentTo(new[] { AuditActions.Start, AuditActions.Stop }));
            Assert.That(apis.Items.Where(e => e.EntityType == AuditEntityTypes.User).Select(e => e.Action), Is.EquivalentTo(new[] { AuditActions.Reboot, AuditActions.Update }));
        });
    }

    private static Task InsertAsync(IAuditRepository audit, string action, bool success, string? origin) => audit.InsertAsync(new AuditRecord
    {
        Timestamp = DateTimeOffset.UtcNow, UserId = "user:am@example.com", UserEmail = "am@example.com", Action = action, EntityType = AuditEntityTypes.User,
        EntityId = action, Success = success, Origin = origin
    }, CancellationToken.None);
}
