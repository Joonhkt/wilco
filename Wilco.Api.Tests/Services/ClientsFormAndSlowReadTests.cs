using Wilco.Api.Diagnostics;

namespace Wilco.Api.Tests.Services;

/// <summary>Clients: form error out of view, 101 taken for a slow read.</summary>
[TestFixture]
public sealed class ClientsFormAndSlowReadTests
{
    [TestCase("GET", 101, 3000, 500, false)]
    [TestCase("GET", 200, 3000, 500, true)]
    [TestCase("GET", 200, 100, 500, false)]
    [TestCase("POST", 200, 3000, 500, false)]
    [TestCase("GET", 200, 3000, 0, false)]
    public void IsSlowRead_WhenRequestIsCompared_ShouldIgnoreWebSocketUpgrades(string method, int status, long elapsed, int threshold, bool expected) =>
        Assert.That(RequestTimings.IsSlowRead(method, status, elapsed, threshold), Is.EqualTo(expected));

    [Test]
    public async Task GetGuestTasksAsync_WhenTheAlertsPageIsReopened_ShouldReadWhoStoppedTheVmOncePerCacheDelay()
    {
        // Alerts page in 0.6 to 1.15 s; who stopped each VM is kept for the duration of "Rereading … of the clients".
        var settings = Substitute.For<global::Wilco.Api.Services.ISettingsService>();
        settings.GetInteger(global::Entities.Settings.ClientsSettings.StateCacheSeconds).Returns(60);
        var time = TimeProvider.System;
        var state = new global::Wilco.Api.Services.ClientState(Substitute.For<global::Wilco.Api.Services.IInventoryService>(),
            Substitute.For<global::Wilco.Api.Proxmox.IProxmoxClientFactory>(), new global::Wilco.Api.Services.BackupInventoryReader(settings, Substitute.For<global::Wilco.Api.Data.IAuditRepository>(), global::Microsoft.Extensions.Logging.Abstractions.NullLogger<global::Wilco.Api.Services.BackupInventoryReader>.Instance),
            new global::Wilco.Api.Services.BackupListCache(time, settings), Substitute.For<global::Wilco.Api.Connectors.ISemaphoreClient>(), settings, time);
        var reads = 0;

        for (var i = 0; i < 2; i++)
            await state.GetGuestTasksAsync("dc", 101, _ => { reads++; return Task.FromResult<IReadOnlyList<global::Entities.Models.TaskDto>>([]); }, CancellationToken.None);

        Assert.That(reads, Is.EqualTo(1));
    }

    [Test]
    public void FormError_WhenAMessageAppears_ShouldBringItIntoView()
    {
        var source = RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Shared", "Components", "FormError.razor"));
        var script = RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "dialog-helper.js"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("formHelper.revealError"), "FormError fait défiler jusqu'à son message");
            Assert.That(script, Does.Contain("revealError"));
        });
    }

    [Test]
    public void ClientsRegistry_WhenPartnersTabIsShown_ShouldHideClientButtonsAndDeletionShouldReturnToPartners()
    {
        var registry = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Clients", "ClientsRegistry.razor"));
        var detail = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Clients", "PartnerDetail.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(registry.IndexOf("@if (!_ShowPartners)", StringComparison.Ordinal), Is.LessThan(registry.IndexOf("@T(\"Importer\")", StringComparison.Ordinal)));
            Assert.That(detail, Does.Contain("AppLinks.PartnersRegistry"));
        });
    }
}
