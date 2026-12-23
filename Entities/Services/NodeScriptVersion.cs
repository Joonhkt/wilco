using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Version of a node's maintenance script: the script number follows that of the wilco version.
///     The script carries the wilco version (Directory.Build.props); an old script, an integer. Both are compared through an integer
///     rank (database column, "&gt;= …Since" comparisons unchanged): an old integer keeps its value (1 to 999,999), a wilco version
///     is worth <see cref="AppBase" /> or more, so every old integer is older than any wilco version.
///     Rank of a version "a.b.c.d": AppBase + a × 10^8 + b × 10^6 + c × 10^4 + d (a ≤ 9, b and c ≤ 99, d ≤ 8,999); a prerelease
///     "a.b.c-beta.n" sorts just before "a.b.c" (rank of a.b.c − 1,000 + n, n ≤ 499), an "a.b.c-rc.n" between the betas and the final
///     release (rank of a.b.c − 500 + n, n ≤ 499). An unreadable text is worth <see cref="Garbage" />:
///     older than everything, never "newer" by mistake.
/// </summary>
public static class NodeScriptVersion
{
    /// <summary>Rank of the lowest wilco version (0.0.0.0); a lower rank is an old integer.</summary>
    public const int AppBase = 1_000_000_000;

    /// <summary>Weight of each part of a wilco version in the rank.</summary>
    public const int Major = 100_000_000, Minor = 1_000_000, Build = 10_000;

    /// <summary>Largest old integer read as such (beyond: unreadable).</summary>
    public const int LegacyMax = 999_999;

    /// <summary>Rank of an unreadable version: the oldest that can update itself with the key (the button is offered, nothing is pasted again).</summary>
    public const int Garbage = 2;

    /// <summary>
    ///     Rank of a script that carries the application version but not its content (different fingerprint, or command of this version
    ///     refused): placed among the old integers, it can update itself with the key and the readings of this version wait for its
    ///     update.
    /// </summary>
    public const int Stale = LegacyMax;

    private const int MaxRevision = 8_999, PreReleaseSpan = 1_000, CandidateOffset = PreReleaseSpan / 2;

    private const string Candidate = "rc";

    /// <summary>Rank of the wilco version "a.b.c.d" (bounds not checked: code constants only).</summary>
    public static int Of(int major, int minor, int build, int revision = 0) => AppBase + major * Major + minor * Minor + build * Build + revision;

    /// <summary>Embedded wilco version (that of this assembly, Directory.Build.props), as text.</summary>
    public static string AppText { get; } = BuildVersion.Of(typeof(NodeScriptVersion).Assembly);

    /// <summary>Rank of the embedded wilco version (<see cref="AppBase" /> if unreadable, never an old integer).</summary>
    public static int App { get; } = Parse(AppText) is { } rank and >= AppBase ? rank : AppBase;

    /// <summary>
    ///     Rank of a version read (script response, "version=" line): null if nothing was read; an old integer (1 to
    ///     <see cref="LegacyMax" />); a wilco version; otherwise <see cref="Garbage" />.
    /// </summary>
    public static int? Parse(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var legacy))
            return legacy is >= 1 and <= LegacyMax ? legacy : Garbage;
        var dash = value.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? value : value[..dash];
        if (core.Split('.') is not { Length: >= 2 and <= 4 } parts || !parts.All(IsNumber))
            return Garbage;
        var numbers = parts.Select(p => int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture)).Concat([0, 0]).Take(4).ToArray();
        if (numbers[0] > 9 || numbers[1] > 99 || numbers[2] > 99 || numbers[3] > MaxRevision)
            return Garbage;
        var rank = Of(numbers[0], numbers[1], numbers[2], numbers[3]);
        if (dash < 0)
            return rank;
        // Prerelease ("1.0.0-beta.2", "1.0.0-rc.1"): on three parts only, its final number sorts it before the final version;
        // an rc after all the betas.
        var suffix = value[(dash + 1)..];
        var digits = suffix[(suffix.LastIndexOf('.') + 1)..];
        if (parts.Length != 3 || suffix.Length == 0 || !suffix.All(c => char.IsAsciiLetterOrDigit(c) || c == '.'))
            return Garbage;
        var number = IsNumber(digits) && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var slot = (IsCandidate(suffix) ? CandidateOffset : 0) + number;
        return number < CandidateOffset && rank - PreReleaseSpan + slot >= AppBase ? rank - PreReleaseSpan + slot : Garbage;
    }

    /// <summary>Text of a rank: "12" for an old integer, "1.0.0" ("1.0.0-beta.2", "1.0.0-rc.1") for a wilco version, "?" without a version.</summary>
    public static string Text(int? rank)
    {
        if (rank is not { } value)
            return "?";
        if (value == Stale)
            return string.Format(CultureInfo.CurrentCulture, Resources.Messages.NodeScript_StaleText, AppText);
        if (value < AppBase)
            return value.ToString(CultureInfo.InvariantCulture);
        var offset = value - AppBase;
        var revision = offset % Build;
        if (revision > MaxRevision)
        {
            var final = offset - revision + Build;
            var slot = revision - MaxRevision - 1;
            var label = slot < CandidateOffset
                ? string.Create(CultureInfo.InvariantCulture, $"beta.{slot}")
                : string.Create(CultureInfo.InvariantCulture, $"{Candidate}.{slot - CandidateOffset}");
            return string.Create(CultureInfo.InvariantCulture, $"{final / Major}.{final % Major / Minor}.{final % Minor / Build}-{label}");
        }

        var text = string.Create(CultureInfo.InvariantCulture, $"{offset / Major}.{offset % Major / Minor}.{offset % Minor / Build}");
        return revision == 0 ? text : string.Create(CultureInfo.InvariantCulture, $"{text}.{revision}");
    }

    /// <summary>Release candidate prerelease ("rc", "rc.2"): sorted after the betas.</summary>
    private static bool IsCandidate(string suffix) =>
        suffix.Equals(Candidate, StringComparison.OrdinalIgnoreCase) || suffix.StartsWith(Candidate + ".", StringComparison.OrdinalIgnoreCase);

    private static bool IsNumber(string part) => part.Length is > 0 and <= 4 && part.All(char.IsAsciiDigit);
}
