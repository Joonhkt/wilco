using System.Globalization;
using System.Text.Json;

namespace Entities.Services;

/// <summary>
///     A branch of a product of endoflife.date: name ("7.4", "2012-r2"), release label if different, release date, end of support
///     (date; null with <see cref="Ended" /> false: supported without a date), long term (LTS, from a date or not).
/// </summary>
public sealed record EndOfLifeCycle(string Cycle, string? Label, DateOnly? Released, DateOnly? Eol, bool Ended, bool Lts, DateOnly? LtsFrom);

/// <summary>End of support of a version: the branch found, ended or not (since, until); null: unknown branch.</summary>
public sealed record EndOfLifeStatus(EndOfLifeCycle Cycle, bool Ended, DateOnly? Date);

/// <summary>
///     endoflife.date ends of support ("/api/{product}.json"): branches of a product, that of a version (the longest one that carries it:
///     "7.4" for 7.4.3), its state at a date, and the advised version: the oldest branch still supported beyond the margin of
///     Settings, an LTS branch if there is one. Pure core, tested on real responses.
/// </summary>
public static class EndOfLifeRules
{
    public static IReadOnlyList<EndOfLifeCycle> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return [];
        var cycles = new List<EndOfLifeCycle>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("cycle", out var cycleValue))
                continue;
            var cycle = cycleValue.ValueKind switch
            {
                JsonValueKind.String => cycleValue.GetString(),
                JsonValueKind.Number => cycleValue.GetRawText(),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(cycle))
                continue;
            var (eol, ended) = item.TryGetProperty("eol", out var e) ? DateOrFlag(e) : (null, false);
            var (ltsFrom, lts) = item.TryGetProperty("lts", out var l) ? DateOrFlag(l) : (null, false);
            var label = item.TryGetProperty("releaseLabel", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            DateOnly? released = item.TryGetProperty("releaseDate", out var d) && d.ValueKind == JsonValueKind.String && Date(d.GetString()) is { } date ? date : null;
            cycles.Add(new EndOfLifeCycle(cycle, CleanLabel(label, cycle), released, eol, ended || eol is not null, lts || ltsFrom is not null, ltsFrom));
        }

        return cycles;
    }

    /// <summary>
    ///     Branch that carries a version: the one whose name is the version, otherwise the longest one whose components the version starts with
    ///     ("7.4.3" → "7.4", "16.20.2" → "16"); SQL Server: "12.0" and its service pack ("12.0-sp3"); Windows Server: "2012-r2".
    /// </summary>
    public static EndOfLifeCycle? CycleOf(IReadOnlyList<EndOfLifeCycle> cycles, string version)
    {
        ArgumentNullException.ThrowIfNull(cycles);
        ArgumentNullException.ThrowIfNull(version);
        if (cycles.FirstOrDefault(c => string.Equals(c.Cycle, version, StringComparison.OrdinalIgnoreCase)) is { } exact)
            return exact;
        var servicePack = version.Split(" SP", 2) is [var main, var sp] ? (main, $"-sp{sp}") : (version, "");
        if (servicePack.Item2.Length > 0 || cycles.Any(c => c.Cycle.Contains("-sp", StringComparison.Ordinal)))
        {
            var bare = SoftwareVersions.Prefix(servicePack.Item1, 2);
            var withPack = cycles.FirstOrDefault(c => c.Cycle.Split('-', 2) is [var b, var rest] && SoftwareVersions.InCycle(bare, b) && SoftwareVersions.InCycle(b, bare)
                                                      && "-" + rest == servicePack.Item2);
            if (withPack is not null)
                return withPack;
            var plain = cycles.FirstOrDefault(c => !c.Cycle.Contains('-', StringComparison.Ordinal) && SoftwareVersions.InCycle(bare, c.Cycle) && SoftwareVersions.InCycle(c.Cycle, bare));
            if (plain is not null && servicePack.Item2.Length == 0)
                return plain;
        }

        if (cycles.FirstOrDefault(c => c.Cycle.StartsWith(version + "-", StringComparison.OrdinalIgnoreCase)) is { } prefixed)
            return prefixed;
        return cycles.Where(c => !c.Cycle.Contains('-', StringComparison.Ordinal) && SoftwareVersions.InCycle(version, c.Cycle))
            .OrderByDescending(c => c.Cycle.Count(ch => ch == '.')).FirstOrDefault();
    }

    /// <summary>State of a version at a date: end of support since the date of the branch (past), or supported until it; null: unknown branch.</summary>
    public static EndOfLifeStatus? Status(IReadOnlyList<EndOfLifeCycle> cycles, string version, DateOnly today)
    {
        if (CycleOf(cycles, version) is not { } cycle)
            return null;
        var ended = cycle.Eol is { } eol ? eol <= today : cycle.Ended;
        return new EndOfLifeStatus(cycle, ended, cycle.Eol);
    }

    /// <summary>
    ///     Advised version: the oldest released branch supported at least <paramref name="marginMonths" /> months after today (or with no known
    ///     end), an LTS if there is one; null: none. Never a branch older than the version read.
    /// </summary>
    public static EndOfLifeCycle? Advice(IReadOnlyList<EndOfLifeCycle> cycles, string? current, DateOnly today, int marginMonths) =>
        Pool(cycles, current, today, marginMonths).OrderBy(c => c.Released ?? DateOnly.MaxValue)
            .ThenBy(c => c.Cycle, Comparer<string>.Create(SoftwareVersions.Compare)).FirstOrDefault();

    /// <summary>
    ///     Most recent branch among the same candidates (an LTS if there is one): the upgrade that lasts longest, advised along with
    ///     the nearest one ("24.04, the most recent LTS; at the nearest: 22.04").
    /// </summary>
    public static EndOfLifeCycle? Latest(IReadOnlyList<EndOfLifeCycle> cycles, string? current, DateOnly today, int marginMonths) =>
        Pool(cycles, current, today, marginMonths).OrderByDescending(c => c.Released ?? DateOnly.MinValue)
            .ThenByDescending(c => c.Cycle, Comparer<string>.Create(SoftwareVersions.Compare)).FirstOrDefault();

    /// <summary>Advisable branches: released, supported beyond the margin, more recent than the version read; only the LTS ones if there are any.</summary>
    private static List<EndOfLifeCycle> Pool(IReadOnlyList<EndOfLifeCycle> cycles, string? current, DateOnly today, int marginMonths)
    {
        ArgumentNullException.ThrowIfNull(cycles);
        var limit = today.AddMonths(Math.Max(0, marginMonths));
        var candidates = cycles.Where(c => c.Released is null || c.Released <= today)
            .Where(c => c.Eol is { } eol ? eol > limit : !c.Ended)
            .Where(c => !c.Cycle.Contains("-sac", StringComparison.Ordinal) && !c.Cycle.Contains("-ac", StringComparison.Ordinal)
                                                                             && !c.Cycle.Contains("-acp", StringComparison.Ordinal))
            .Where(c => current is null || SoftwareVersions.Compare(BaseOf(c.Cycle), BaseOf(current)) > 0)
            .ToList();
        var lts = candidates.Where(c => c.Lts && (c.LtsFrom is null || c.LtsFrom <= today)).ToList();
        return lts.Count > 0 ? lts : candidates;
    }

    /// <summary>Shown name of a branch: its release label if there is one ("Windows Server 2012 R2", "2014 SP3"), otherwise its name.</summary>
    public static string Shown(EndOfLifeCycle cycle)
    {
        ArgumentNullException.ThrowIfNull(cycle);
        return cycle.Label ?? cycle.Cycle;
    }

    /// <summary>"12.0-sp3" → "12.0", "2012-r2" → "2012" (to compare two branches).</summary>
    private static string BaseOf(string cycle) => cycle.Split('-', 2)[0].Split(' ', 2)[0];

    /// <summary>
    ///     "2014 '__CODENAME__' SP3" → "2014 SP3", "Core __RELEASE_CYCLE__" → "Core 3.1" (templates left in some labels).
    /// </summary>
    private static string? CleanLabel(string? label, string cycle)
    {
        if (string.IsNullOrWhiteSpace(label))
            return null;
        var cleaned = string.Join(' ', label.Replace("'__CODENAME__'", "", StringComparison.Ordinal).Replace("__RELEASE_CYCLE__", cycle, StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length > 0 ? cleaned : null;
    }

    private static (DateOnly? Date, bool Flag) DateOrFlag(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => (null, true),
        JsonValueKind.String when Date(value.GetString()) is { } date => (date, true),
        _ => (null, false)
    };

    private static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
