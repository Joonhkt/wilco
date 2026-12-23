using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Rows of a client's history (pure core): one row per operation, a short detail ("Succeeded in 20 s", "Import of pool
///     acme") and the rest on hover, with close repetitions grouped ("Console × 6").
/// </summary>
public static partial class ClientHistoryLines
{
    /// <summary>Maximum gap between two identical rows that are grouped.</summary>
    private static readonly TimeSpan _Repeat = TimeSpan.FromMinutes(15);

    private const int MaxDetail = 60;

    /// <summary>
    ///     Short outcome of a task: "Succeeded in 20 s", "Failed after 2 min 05 s", "Running for 3 min 10 s"; empty without a known
    ///     start or with an unknown outcome (the status says the rest).
    /// </summary>
    public static string Outcome(SemaphoreTaskStatus status, DateTimeOffset? start, DateTimeOffset? end, DateTimeOffset now)
    {
        if (start is null)
            return "";
        var elapsed = JobRules.Elapsed(start, end, now);
        return status switch
        {
            SemaphoreTaskStatus.Success => F(Messages.ClientHistory_Succeeded, elapsed),
            SemaphoreTaskStatus.Error => F(Messages.ClientHistory_Failed, elapsed),
            SemaphoreTaskStatus.Stopped => F(Messages.ClientHistory_Stopped, elapsed),
            SemaphoreTaskStatus.Unknown => "",
            _ => F(Messages.ClientHistory_Running, elapsed)
        };
    }

    /// <summary>
    ///     The essentials of an audit detail: its first element (before ";"), without the HTTP code of a refusal ("HTTP 403 — "), the
    ///     details in parentheses or the UPID, cut to 60 characters between two words and never inside « », followed by "…" (the whole detail
    ///     remains on hover); "3 machine(s) rangée(s)" becomes
    ///     "3 machines rangées" (the plural follows the leading number); "Import du pool acme (3 VM) ; environnement…" → "Import du pool acme".
    /// </summary>
    public static string? Short(string? details)
    {
        if (string.IsNullOrWhiteSpace(details))
            return null;
        var first = HttpStatusPrefixRegex().Replace(details.Split(';', 2)[0], "");
        first = PluralMarkerRegex().Replace(first, m => PluralFor(first) ? m.Groups[1].Value : "");
        var text = TextRules.Spaces().Replace(UpidRegex().Replace(ParenthesesRegex().Replace(first, ""), ""), " ").Trim(' ', ',', ':', '—', '-');
        if (text.Length == 0)
            return null;
        if (text.Length <= MaxDetail)
            return text;
        // Too long: the essentials before " : " ("3 machines rangées : a = …, b = …"), otherwise cut at the last comma or space.
        var colon = text.IndexOf(" : ", StringComparison.Ordinal);
        if (colon > 0 && Balanced(text[..colon]))
            return text[..colon].TrimEnd();
        // Room kept for "…".
        var cut = text[..(MaxDetail - 1)];
        var boundary = cut.LastIndexOfAny([',', ' ']);
        if (boundary > MaxDetail / 2)
            cut = cut[..boundary];
        // Never cut inside « »: before the opened name, or up to its end if it starts too early to keep any meaning.
        var open = cut.LastIndexOf('«');
        if (open >= 0 && cut.IndexOf('»', open) < 0)
        {
            var close = text.IndexOf('»', open);
            cut = open > MaxDetail / 3 || close < 0 ? cut[..open] : text[..(close + 1)];
        }

        return cut.Trim(' ', ',', ':', '—', '-') + "…";
    }

    /// <summary>As many « as »: no opened name is cut.</summary>
    private static bool Balanced(string text) => text.Count(c => c == '«') == text.Count(c => c == '»');

    /// <summary>The number at the start of the text is greater than 1: the "(s)" marks read as plurals.</summary>
    private static bool PluralFor(string text)
    {
        var digits = new string([.. text.TrimStart().TakeWhile(char.IsAsciiDigit)]);
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 1;
    }

    /// <summary>
    ///     Close identical rows (same source, subject, detail, person and outcome, less than a quarter of an hour apart) merged into a
    ///     single one, the most recent, followed by "× n". Rows arrive most recent first.
    /// </summary>
    public static IReadOnlyList<ClientHistoryEntryDto> Collapse(IReadOnlyList<ClientHistoryEntryDto> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var result = new List<(ClientHistoryEntryDto Entry, DateTimeOffset Oldest, int Count)>();
        foreach (var entry in entries)
        {
            if (result.Count > 0 && result[^1] is var (last, oldest, count) && Same(last, entry) && (oldest - entry.At).Duration() <= _Repeat)
                result[^1] = (last, entry.At, count + 1);
            else
                result.Add((entry, entry.At, 1));
        }

        return
        [
            .. result.Select(r => r.Count == 1
                ? r.Entry
                : r.Entry with { Title = string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_Times, r.Entry.Title, r.Count) })
        ];
    }

    /// <summary>
    ///     Task of the last VPN check: its result ("VPN down", "VPN up") instead of "Succeeded in 16 s", with the duration
    ///     on hover; a VPN that is down or a ping lost entirely marks the row as failed; a ping partly lost marks it "To watch"
    ///     (orange), never "OK". The other rows do not change.
    /// </summary>
    public static IReadOnlyList<ClientHistoryEntryDto> WithVpnResult(IEnumerable<ClientHistoryEntryDto> entries, ClientCheckSummaryDto? checks)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var result = checks is { VpnTaskId: not null } ? VpnResult(checks) : null;
        return
        [
            .. entries.Select(e => result is null || e.SemaphoreTaskId != checks!.VpnTaskId || e.Success is not true
                ? e
                : e with
                {
                    Detail = result,
                    Hint = string.IsNullOrWhiteSpace(e.Detail) ? e.Hint : string.Join(Environment.NewLine, new[] { e.Hint, e.Detail }.Where(t => !string.IsNullOrWhiteSpace(t))),
                    Success = checks.Vpn is ClientCheckLevel.Ok or ClientCheckLevel.Warning,
                    Warning = checks.Vpn == ClientCheckLevel.Warning
                })
        ];
    }

    private static string? VpnResult(ClientCheckSummaryDto checks) => checks.VpnState switch
    {
        ClientVpnState.Up => Messages.ClientHistory_VpnUp,
        ClientVpnState.TunnelDown => Messages.ClientProblem_VpnDown,
        ClientVpnState.PingFailed => checks.Vpn == ClientCheckLevel.Critical ? Messages.ClientProblem_VpnDown : Messages.ClientHistory_VpnPingLost,
        _ => null
    };

    private static bool Same(ClientHistoryEntryDto a, ClientHistoryEntryDto b) =>
        a.Source == b.Source && a.Success == b.Success && a.SemaphoreTaskId is null && b.SemaphoreTaskId is null
        && string.Equals(a.Title, b.Title, StringComparison.Ordinal) && string.Equals(a.Detail, b.Detail, StringComparison.Ordinal)
        && string.Equals(a.User, b.User, StringComparison.Ordinal);

    [GeneratedRegex(@"\((s|x|es)\)")]
    private static partial Regex PluralMarkerRegex();

    [GeneratedRegex(@"\s*\([^)]*\)")]
    private static partial Regex ParenthesesRegex();

    [GeneratedRegex(@"UPID:\S+")]
    private static partial Regex UpidRegex();

    /// <summary>HTTP code at the start of a logged refusal ("HTTP 403 — …"): technical, the message follows.</summary>
    [GeneratedRegex(@"^\s*HTTP \d{3} — ")]
    private static partial Regex HttpStatusPrefixRegex();
}
