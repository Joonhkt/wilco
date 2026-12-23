using Entities.Interfaces;
using Entities.Localization;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Services;

/// <summary>
///     Public settings of the Settings page that the interface needs (search threshold of drop-down lists…): read once per
///     circuit, at the first need, and read again after a save on the Settings page. An unreachable API or an unreadable value
///     give the setting's default (new attempt at the next need).
/// </summary>
internal sealed class PublicSettingsState(IProxmoxApiClient api)
{
    private IReadOnlyDictionary<string, string>? _Values;
    private Task<IReadOnlyDictionary<string, string>?>? _Loading;

    public async Task<long> GetIntegerAsync(SettingDefinition setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var values = await ValuesAsync();
        return SettingRules.AsInteger(setting, values is not null && values.TryGetValue(setting.Key, out var value) ? value : setting.Default);
    }

    /// <summary>Application channels of the list in Settings › Clients; the default ones if they are not read.</summary>
    public async Task<AppChannels> GetAppChannelsAsync() => AppChannels.From(await ValuesAsync());

    /// <summary>Text (or choice) value of a public setting, its default if it is not read.</summary>
    public async Task<string> GetTextAsync(SettingDefinition setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var values = await ValuesAsync();
        return values is not null && values.TryGetValue(setting.Key, out var value) ? value : setting.Default;
    }

    /// <summary>All the public settings (thresholds read at once: Ceph capacity, page rereads); null if they are unreadable.</summary>
    public Task<IReadOnlyDictionary<string, string>?> GetValuesAsync() => ValuesAsync();

    /// <summary>Thresholds of the raw capacity of Ceph (single rule <see cref="CephCapacityThresholds" />), read from the public settings.</summary>
    public async Task<CephCapacityThresholds> GetCephThresholdsAsync() => CephCapacityThresholds.From(await ValuesAsync());

    /// <summary>
    ///     Wait before reading a page again after a change signaled in real time (setting "interface.relecture.regroupement"):
    ///     a burst of changes gives only one reread. Cancelled by <paramref name="ct" /> when a new change arrives.
    /// </summary>
    public async Task DebounceAsync(CancellationToken ct) =>
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, await GetIntegerAsync(InterfaceSettings.ReloadDebounceMilliseconds))), ct);

    /// <summary>To be called after a setting change: the next value is read again from the API.</summary>
    public void Invalidate() => (_Values, _Loading) = (null, null);

    // Only one read at a time (two lists opened in quick succession share it). Only a successful read is kept, and a read
    // started before an Invalidate does not replace the following one.
    private async Task<IReadOnlyDictionary<string, string>?> ValuesAsync()
    {
        if (_Values is not null)
            return _Values;

        var loading = _Loading ??= LoadAsync();
        var values = await loading;
        if (ReferenceEquals(loading, _Loading))
        {
            _Loading = null;
            _Values = values;
        }

        return values;
    }

    private async Task<IReadOnlyDictionary<string, string>?> LoadAsync()
    {
        var response = await api.GetPublicSettingsAsync();
        if (response is not { Success: true })
            return null;
        // Application name (white label): each successful read updates it for all the interface texts.
        if (response.Data?.TryGetValue(IdentitySettings.AppName.Key, out var name) == true)
            AppIdentity.Set(name);
        // Gauge thresholds ("Gauges in orange / in red"): the same on all pages (DisplayFormat.UsageLevel).
        UsageThresholds.Set(UsageThresholds.From(response.Data));
        return response.Data;
    }
}
