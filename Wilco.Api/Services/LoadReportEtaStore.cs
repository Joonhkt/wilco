using System.Collections.Concurrent;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>Actual durations of the Load report, in memory (lost on restart), for the loading bar.</summary>
public sealed class LoadReportEtaStore(ISettingsService settings)
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<double>> _History = new();

    public void Record(string? datacenter, string timeframe, bool refresh, TimeSpan elapsed) =>
        _History.AddOrUpdate(LoadReportEtaRules.Key(datacenter, timeframe, refresh), _ => LoadReportEtaRules.Add([], elapsed.TotalSeconds),
            (_, old) => LoadReportEtaRules.Add(old, elapsed.TotalSeconds));

    public double Seconds(string? datacenter, string timeframe, bool refresh) =>
        LoadReportEtaRules.Seconds(_History.GetValueOrDefault(LoadReportEtaRules.Key(datacenter, timeframe, refresh)) ?? [],
            settings.GetInteger(ChargeSettings.EtaDefault));
}
