using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Public parameter saved or reset: the frontends are notified (SignalR), each open session forgets the parameters it
///     keeps and reads them again at the next need; without this, a changed setting was only seen by the other sessions on page reload.
/// </summary>
internal sealed class SettingsChangeBroadcaster(ISettingsService settings, IHubNotifier notifier) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        settings.Changed += OnChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= OnChanged;
        return Task.CompletedTask;
    }

    // The broadcast never throws (HubNotifier): saving the parameter does not wait for the frontends.
    private void OnChanged(SettingDefinition definition)
    {
        if (definition.Public)
            _ = notifier.SettingsChangedAsync();
    }
}
