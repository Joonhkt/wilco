using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Setting changed: open sessions are notified (public settings only), instead of waiting for a reload.</summary>
[TestFixture]
public sealed class SettingsChangeBroadcasterTests
{
    [Test]
    public async Task Changed_WhenAPublicSettingChanges_ShouldTellTheFrontsAndOnlyThen()
    {
        var settings = Substitute.For<ISettingsService>();
        var notifier = Substitute.For<IHubNotifier>();
        var broadcaster = new SettingsChangeBroadcaster(settings, notifier);
        await broadcaster.StartAsync(CancellationToken.None);

        settings.Changed += Raise.Event<Action<SettingDefinition>>(TasksSettings.TrayRecentMinutes);
        settings.Changed += Raise.Event<Action<SettingDefinition>>(MaintenanceSettings.NotifyManualAction);
        await broadcaster.StopAsync(CancellationToken.None);
        settings.Changed += Raise.Event<Action<SettingDefinition>>(TasksSettings.TrayRecentMinutes);

        await notifier.Received(1).SettingsChangedAsync();
    }
}
