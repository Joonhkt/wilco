using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the Loki connector: filters of the Logs page as LogQL, <c>query_range</c> response as lines. Expected labels
///     (rsyslog → promtail or Alloy → Loki): <c>host</c> (node name, configurable), the line carrying the syslog text. The level is deduced
///     from the words of the text, as in direct reading (the level filters pushed to Loki therefore say the same thing as the page).
/// </summary>
public static partial class LokiRules
{
    public const string DefaultHostLabel = "host";

    /// <summary>Node label valid for Loki (otherwise the default value).</summary>
    public static string HostLabel(string? configured) =>
        configured is { Length: > 0 } label && LabelName().IsMatch(label.Trim()) ? label.Trim() : DefaultHostLabel;

    /// <summary>
    ///     LogQL query of a node: <c>{host="pve1"} |~ "(?i)texte" |~ "(?i)(mots d'erreur|d'avertissement)"</c>. Texts: all present;
    ///     levels: word filter only if Info is not ticked (otherwise nothing is discarded here, the page decides).
    /// </summary>
    public static string BuildQuery(string hostLabel, string node, LogStoreFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var query = new StringBuilder("{").Append(HostLabel(hostLabel)).Append('=').Append(Quote(node)).Append('}');
        foreach (var term in filter.Terms.Where(t => t.Length > 0))
            query.Append(" |~ ").Append(Quote("(?i)" + EscapeRegex(term)));
        foreach (var levels in new[] { filter.Levels, filter.SearchLevels })
            if (LevelPattern(levels) is { } pattern)
                query.Append(" |~ ").Append(Quote("(?i)" + pattern));
        return query.ToString();
    }

    /// <summary>Words of the ticked levels, or <c>null</c> if all (or Info, which no word designates): nothing to push.</summary>
    public static string? LevelPattern(IReadOnlyCollection<LogLineLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        if (levels.Count == 0 || levels.Contains(LogLineLevel.Info))
            return null;
        var parts = new List<string>();
        if (levels.Contains(LogLineLevel.Error))
            parts.Add(LogRules.ErrorWordsPattern);
        if (levels.Contains(LogLineLevel.Warning))
            parts.Add(LogRules.WarningWordsPattern);
        return string.Join('|', parts.Select(p => $"(?:{p})"));
    }

    /// <summary>Parameters of <c>/loki/api/v1/query_range</c>: from newest to oldest, limited to the last lines.</summary>
    public static string BuildQueryString(string logql, DateTimeOffset from, DateTimeOffset to, int limit) =>
        string.Create(CultureInfo.InvariantCulture,
            $"query={Uri.EscapeDataString(logql)}&start={Nanoseconds(from)}&end={Nanoseconds(to)}&limit={Math.Clamp(limit, 1, 5000)}&direction=backward");

    /// <summary>Valid base address (http or https), without trailing slash; <c>null</c> if empty or invalid.</summary>
    /// <summary>Grafana address: https only, its bearer token (writing dashboards) is never sent in clear text.</summary>
    public static Uri? SecureBaseAddress(string? url) => BaseAddress(url) is { Scheme: "https" } uri ? uri : null;

    public static Uri? BaseAddress(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri))
            return null;
        return uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) ? uri : null;
    }

    /// <summary>
    ///     Lines of a <c>query_range</c> response (streams, values "[ns, line]"), from oldest to newest. The level comes from the
    ///     words of the line; the host, from the node label, otherwise <paramref name="node" />. Throws <see cref="FormatException" /> if it is not a successful Loki response.
    /// </summary>
    public static IReadOnlyList<LogEntry> ParseResponse(string json, string hostLabel, string node)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException(Messages.Loki_Response_Unreadable, ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("status", out var status) || status.GetString() != "success"
                || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
                throw new FormatException(Messages.Loki_Response_Unexpected);
            var label = HostLabel(hostLabel);
            var entries = new List<LogEntry>();
            foreach (var stream in result.EnumerateArray())
            {
                var labels = stream.TryGetProperty("stream", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
                var host = JsonRead.Str(labels, label) is { Length: > 0 } h ? h : node;
                if (!stream.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var value in values.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < 2
                        || !long.TryParse(value[0].GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var ns))
                        continue;
                    var message = (value[1].GetString() ?? "").Trim();
                    if (message.Length > 0)
                        entries.Add(new LogEntry(FromNanoseconds(ns), host, LogRules.LevelOf(message), message));
                }
            }

            return [.. entries.OrderBy(e => e.At)];
        }
    }

    public static long Nanoseconds(DateTimeOffset at) => (at.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 100;

    public static DateTimeOffset FromNanoseconds(long ns) => DateTimeOffset.UnixEpoch.AddTicks(ns / 100);

    /// <summary>LogQL string in quotes (backslash and quote escaped).</summary>
    public static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal) + "\"";

    /// <summary>Literal text for an RE2 regular expression (all special characters escaped).</summary>
    public static string EscapeRegex(string text) => RegexSpecials().Replace(text, "\\$0");

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex LabelName();

    [GeneratedRegex(@"[\\.+*?()|\[\]{}^$]")]
    private static partial Regex RegexSpecials();
}
