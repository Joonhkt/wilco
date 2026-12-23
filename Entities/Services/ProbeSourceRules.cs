using Entities.Models;

namespace Entities.Services;

/// <summary>Source of the status probes: Gatus or Uptime Kuma, a single one for the Clients Home tile, the client page and the checks.</summary>
public enum ProbeSource
{
    None,
    Gatus,
    UptimeKuma
}

/// <summary>Pure rule of the choice of the probe source and formatting of Gatus probes like those of Uptime Kuma.</summary>
public static class ProbeSourceRules
{
    public const string ChoiceAuto = "auto";
    public const string ChoiceGatus = "gatus";
    public const string ChoiceUptimeKuma = "uptime-kuma";

    /// <summary>Name of the source for display (proper names, not translated); empty without a source.</summary>
    public static string Name(ProbeSource source) => source switch { ProbeSource.Gatus => "Gatus", ProbeSource.UptimeKuma => "Uptime Kuma", _ => "" };

    /// <summary>Message of a client without a probe, which names the source read (Gatus: group with the client code; Uptime Kuma: registry filter
    /// and label).</summary>
    public static string NoProbeMessage(ProbeSource source) => source switch
    {
        ProbeSource.Gatus => Resources.Messages.ClientChecks_NoProbe_Gatus,
        ProbeSource.UptimeKuma => Resources.Messages.ClientChecks_NoProbe_UptimeKuma,
        _ => Resources.Messages.ClientChecks_NoProbe_NoSource
    };

    /// <summary>Message of a certificate whose expiry is unknown: how the source read publishes it (Gatus: [CERTIFICATE_EXPIRATION] condition;
    /// Uptime Kuma: display option).</summary>
    public static string NoCertificateMessage(ProbeSource source) => source switch
    {
        ProbeSource.Gatus => Resources.Messages.ClientChecks_NoCertificate_Gatus,
        ProbeSource.UptimeKuma => Resources.Messages.ClientChecks_NoCertificate,
        _ => Resources.Messages.ClientChecks_NoCertificate_NoSource
    };

    /// <summary>The setting decides; "auto": Gatus if it is set up, otherwise Uptime Kuma if it is set up, otherwise none. A source chosen but not
    /// set up: none.</summary>
    public static ProbeSource Choose(string? choice, bool gatusReady, bool uptimeKumaReady) => choice?.Trim().ToLowerInvariant() switch
    {
        ChoiceGatus => gatusReady ? ProbeSource.Gatus : ProbeSource.None,
        ChoiceUptimeKuma => uptimeKumaReady ? ProbeSource.UptimeKuma : ProbeSource.None,
        _ => gatusReady ? ProbeSource.Gatus : uptimeKumaReady ? ProbeSource.UptimeKuma : ProbeSource.None
    };

    /// <summary>Gatus probes in the form of Uptime Kuma ones (the Gatus group is the client code).</summary>
    public static IReadOnlyList<UptimeMonitorDto> FromGatus(IEnumerable<GatusEndpointDto> endpoints) =>
    [
        .. endpoints.Select(e => new UptimeMonitorDto
        {
            Id = StableId(e.Key), Name = e.Name, GroupName = e.Group, Status = e.Healthy ? UptimeStatus.Up : UptimeStatus.Down,
            PingMs = e.LastDurationMs > 0 ? (int)Math.Min(e.LastDurationMs, int.MaxValue) : null, LastCheck = e.LastCheck,
            Message = e.FailedCondition, Uptime30d = e.Uptime30d, CertExpiryDays = e.CertificateDays
        })
    ];

    /// <summary>Probes of the client: those of the Gatus group that carries its code (same characters changed to "-" as in the Gatus key).</summary>
    public static IReadOnlyList<UptimeMonitorDto> OfClient(IEnumerable<UptimeMonitorDto> monitors, string clientCode)
    {
        var key = GatusConfigRules.GatusKey(clientCode, "");
        return [.. monitors.Where(m => string.Equals(GatusConfigRules.GatusKey(m.GroupName ?? "", ""), key, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>Stable number (FNV-1a) taken from the Gatus key, which has no number.</summary>
    private static int StableId(string key)
    {
        var hash = 2166136261u;
        foreach (var c in key)
            hash = (hash ^ c) * 16777619u;
        return (int)(hash & 0x7FFFFFFF);
    }
}
