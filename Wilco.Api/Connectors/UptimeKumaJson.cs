using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Connectors;

/// <summary>
///     Monitor of an Uptime Kuma status page: identifier, name, group of the page; tags ("Show Tags" option),
///     certificate expiry ("Show Certificate Expiry" option) and address ("sendUrl") when the page publishes them.
/// </summary>
internal sealed record KumaMonitor(int Id, string Name, string? GroupName)
{
    public IReadOnlyList<UptimeTagDto> Tags { get; init; } = [];
    public int? CertExpiryDays { get; init; }
    public bool? CertValid { get; init; }
    public string? Url { get; init; }
}

/// <summary>Last heartbeat of a monitor and its availability over 24 h; last down heartbeat among those published.</summary>
internal sealed record KumaBeat(UptimeStatus Status, DateTimeOffset? Time, string? Message, int? PingMs)
{
    public DateTimeOffset? LastDown { get; init; }

    /// <summary>Start of the ongoing outage (first down heartbeat of the series that ends the list); null if the monitor is not down.</summary>
    public DateTimeOffset? DownSince { get; init; }
}

/// <summary>
///     Pure core of the Uptime Kuma public status pages (1.x and 2.x): <c>GET /api/status-page/{slug}</c> (groups and monitors) and
///     <c>GET /api/status-page/heartbeat/{slug}</c> (recent heartbeats per monitor, availability "{id}_24").
/// </summary>
internal static partial class UptimeKumaJson
{
    private static readonly string[] _TimeFormats = ["yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss"];

    /// <summary>Monitors of the page, in the order of the page (groups then monitors).</summary>
    public static IReadOnlyList<KumaMonitor> ReadStatusPage(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = Object(document.RootElement);
        if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
            throw new InvalidOperationException(JsonRead.StrOrNum(root, "msg") ?? "Page de statut refusée.");
        if (!root.TryGetProperty("publicGroupList", out var groups) || groups.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Réponse sans publicGroupList : est-ce bien une page de statut Uptime Kuma ?");

        var monitors = new List<KumaMonitor>();
        foreach (var group in groups.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.Object))
        {
            var groupName = JsonRead.StrOrNum(group, "name");
            if (!group.TryGetProperty("monitorList", out var list) || list.ValueKind != JsonValueKind.Array)
                continue;
            monitors.AddRange(list.EnumerateArray()
                .Where(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty("id", out var id) && id.TryGetInt32(out _))
                .Select(m => new KumaMonitor(m.GetProperty("id").GetInt32(), JsonRead.StrOrNum(m, "name") ?? "", string.IsNullOrWhiteSpace(groupName) ? null : groupName)
                {
                    Tags = Tags(m),
                    CertExpiryDays = m.TryGetProperty("certExpiryDaysRemaining", out var days) && days.ValueKind == JsonValueKind.Number
                        ? (int)Math.Floor(days.GetDouble())
                        : null,
                    CertValid = m.TryGetProperty("validCert", out var valid) ? Flag(valid) : null,
                    Url = JsonRead.StrOrNum(m, "url") is { Length: > 0 } url && url != "https://" && url != "http://" ? url : null
                }));
        }

        return monitors;
    }

    /// <summary>Last heartbeat of each monitor (the most recent, whatever the order of the list) and availability over 24 h.</summary>
    public static (IReadOnlyDictionary<int, KumaBeat> Beats, IReadOnlyDictionary<int, double> Uptime24h) ReadHeartbeats(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = Object(document.RootElement);
        var beats = new Dictionary<int, KumaBeat>();
        if (root.TryGetProperty("heartbeatList", out var list) && list.ValueKind == JsonValueKind.Object)
        {
            foreach (var monitor in list.EnumerateObject())
            {
                if (!int.TryParse(monitor.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || monitor.Value.ValueKind != JsonValueKind.Array)
                    continue;
                var ordered = monitor.Value.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object).Select(Beat)
                    .Select((beat, index) => (beat, index)).OrderBy(b => b.beat.Time ?? DateTimeOffset.MinValue).ThenBy(b => b.index)
                    .Select(b => b.beat).ToList();
                if (ordered.Count > 0)
                {
                    beats[id] = ordered[^1] with
                    {
                        LastDown = ordered.LastOrDefault(b => b.Status == UptimeStatus.Down)?.Time, DownSince = DownSince(ordered)
                    };
                }
            }
        }

        var uptime = new Dictionary<int, double>();
        if (root.TryGetProperty("uptimeList", out var uptimes) && uptimes.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in uptimes.EnumerateObject())
            {
                // "12_24": monitor 12, over 24 hours (status pages publish no other).
                var parts = entry.Name.Split('_');
                if (parts is [var monitorId, "24"] && int.TryParse(monitorId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                                                   && entry.Value.ValueKind == JsonValueKind.Number)
                    uptime[id] = Math.Clamp(entry.Value.GetDouble(), 0, 1);
            }
        }

        return (beats, uptime);
    }

    /// <summary>
    ///     Start of the ongoing outage: the first down heartbeat after the last one that is not, in time order;
    ///     whole list down: the oldest published (the outage started there at the latest); last heartbeat not down: null.
    /// </summary>
    public static DateTimeOffset? DownSince(IReadOnlyList<KumaBeat> ordered)
    {
        if (ordered.Count == 0 || ordered[^1].Status != UptimeStatus.Down)
            return null;
        var start = ordered.Count - 1;
        while (start > 0 && ordered[start - 1].Status == UptimeStatus.Down)
            start--;
        return ordered[start].Time;
    }

    /// <summary>Monitors with their last state: "Unknown" without a heartbeat.</summary>
    public static IReadOnlyList<UptimeMonitorDto> Combine(IReadOnlyList<KumaMonitor> monitors, IReadOnlyDictionary<int, KumaBeat> beats,
        IReadOnlyDictionary<int, double> uptime24h) =>
        monitors.Select(m =>
        {
            var beat = beats.GetValueOrDefault(m.Id);
            return new UptimeMonitorDto
            {
                Id = m.Id,
                Name = m.Name,
                GroupName = m.GroupName,
                Status = beat?.Status ?? UptimeStatus.Unknown,
                Uptime24h = uptime24h.TryGetValue(m.Id, out var value) ? value : null,
                PingMs = beat?.PingMs,
                LastCheck = beat?.Time,
                Message = beat?.Message,
                LastDownAt = beat?.LastDown,
                DownSince = beat?.DownSince,
                Tags = m.Tags,
                CertExpiryDays = m.CertExpiryDays,
                CertValid = m.CertValid,
                Url = m.Url
            };
        }).ToList();

    /// <summary>
    ///     Availability read from an Uptime Kuma badge (<c>GET /api/badge/{id}/uptime/720</c>, badge-maker SVG): the percentage of the
    ///     accessible label ("Uptime (30d): 99.98%"), brought to 0..1; null if the badge carries none ("N/A", monitor not public).
    /// </summary>
    public static double? ReadBadgePercent(string? svg)
    {
        if (string.IsNullOrWhiteSpace(svg))
            return null;
        var label = BadgeLabelRegex().Match(svg) is { Success: true } aria ? aria.Groups["label"].Value
            : BadgeTitleRegex().Match(svg) is { Success: true } title ? title.Groups["label"].Value
            : null;
        if (label is null || BadgePercentRegex().Matches(label) is not { Count: > 0 } matches)
            return null;
        return double.TryParse(matches[^1].Groups["value"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
            ? Math.Clamp(percent / 100, 0, 1)
            : null;
    }

    private static IReadOnlyList<UptimeTagDto> Tags(JsonElement monitor)
    {
        if (!monitor.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Array)
            return [];
        return
        [
            .. tags.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object && !string.IsNullOrWhiteSpace(JsonRead.StrOrNum(t, "name")))
                .Select(t => new UptimeTagDto(JsonRead.StrOrNum(t, "name")!.Trim(), string.IsNullOrWhiteSpace(JsonRead.StrOrNum(t, "value")) ? null : JsonRead.StrOrNum(t, "value")!.Trim()))
        ];
    }

    // Uptime Kuma boolean: true / false, or 0 / 1 depending on the version.
    private static bool? Flag(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => value.GetDouble() != 0,
        _ => null
    };

    /// <summary>
    ///     Uptime Kuma refusal (unknown or unpublished page): <c>{"ok": false, "msg": …}</c> or <c>{"status": "fail", "msg": …}</c>;
    ///     null if the body is not one.
    /// </summary>
    public static string? ReadFailure(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var failed = (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False) || JsonRead.StrOrNum(root, "status") == "fail";
            return failed ? JsonRead.StrOrNum(root, "msg") ?? "" : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Status of a heartbeat: 0 down, 1 up, 2 pending, 3 maintenance; other value: unknown.</summary>
    public static UptimeStatus Status(int value) => value is >= 0 and <= 3 ? (UptimeStatus)value : UptimeStatus.Unknown;

    /// <summary>
    ///     Time of a heartbeat: "2026-10-03 08:15:42.123" in UTC (format of the Uptime Kuma database), or ISO 8601; null if unreadable.
    /// </summary>
    public static DateTimeOffset? Time(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (DateTime.TryParseExact(value.Trim(), _TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var utc))
            return new DateTimeOffset(utc, TimeSpan.Zero);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
    }

    private static KumaBeat Beat(JsonElement beat) => new(
        beat.TryGetProperty("status", out var status) && status.TryGetInt32(out var code) ? Status(code) : UptimeStatus.Unknown,
        Time(JsonRead.StrOrNum(beat, "time")),
        string.IsNullOrWhiteSpace(JsonRead.StrOrNum(beat, "msg")) ? null : JsonRead.StrOrNum(beat, "msg"),
        beat.TryGetProperty("ping", out var ping) && ping.ValueKind == JsonValueKind.Number ? (int)Math.Round(ping.GetDouble()) : null);

    private static JsonElement Object(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object ? root : throw new InvalidOperationException($"Objet JSON attendu, reçu {root.ValueKind}.");

    [GeneratedRegex(@"aria-label=""(?<label>[^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex BadgeLabelRegex();

    [GeneratedRegex(@"<title>(?<label>[^<]*)</title>", RegexOptions.CultureInvariant)]
    private static partial Regex BadgeTitleRegex();

    [GeneratedRegex(@"(?<value>\d+(?:[.,]\d+)?)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex BadgePercentRegex();
}
