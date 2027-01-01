using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Version of the simulated maintenance script, ranked like Entities.Services.NodeScriptVersion (the fake does not reference Entities;
///     the two are kept equal by a test): an old integer keeps its value, a wilco version is worth 10^9 and more, a prerelease
///     "a.b.c-beta.n" sorts just before "a.b.c". The script has its own version, which does not follow wilco's.
/// </summary>
internal static class FakeScriptVersion
{
    private const int AppBase = 1_000_000_000, Major = 100_000_000, Minor = 1_000_000, Build = 10_000, MaxRevision = 8_999, PreRelease = 1_000;

    /// <summary>Rank of the wilco version "a.b.c.d".</summary>
    public static int Of(int major, int minor, int build, int revision = 0) => AppBase + major * Major + minor * Minor + build * Build + revision;

    /// <summary>Version of the script embedded in the application (1.0.0-beta.6), as a rank: default of the simulated nodes' script.</summary>
    public static readonly int Script = Of(1, 0, 0) - PreRelease + 6;

    /// <summary>First version that knows "packages-busy" (1.0.0-beta.4, NodeSshRules.SharedScriptSince).</summary>
    public static readonly int PackagesBusySince = Of(1, 0, 0) - PreRelease + 4;

    /// <summary>First version whose "helper-lxc" is used (1.0.0-beta.5, NodeSshRules.HelperScriptSince).</summary>
    public static readonly int HelperScriptSince = Of(1, 0, 0) - PreRelease + 5;

    /// <summary>First version that knows "upgrade-only" (1.0.0-beta.6, NodeSshRules.UpgradeOnlySince).</summary>
    public static readonly int UpgradeOnlySince = Of(1, 0, 0) - PreRelease + 6;

    /// <summary>Rank of a version written in a script (old integer or wilco version); null if unreadable.</summary>
    public static int? Parse(string text)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var legacy))
            return legacy;
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var parts = (dash < 0 ? text : text[..dash]).Split('.');
        if (parts.Length is < 2 or > 4 || !parts.All(p => p.Length is > 0 and <= 4 && p.All(char.IsAsciiDigit)))
            return null;
        var n = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).Concat([0, 0]).Take(4).ToArray();
        var rank = Of(n[0], n[1], n[2], n[3]);
        if (dash < 0)
            return rank;
        var tail = text[(text.LastIndexOf('.') + 1)..];
        return rank - PreRelease + (int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var pre) && pre < PreRelease ? pre : 0);
    }

    /// <summary>Text of a rank, as the script writes it ("1.0.0", "12").</summary>
    public static string Text(int rank)
    {
        if (rank < AppBase)
            return rank.ToString(CultureInfo.InvariantCulture);
        var offset = rank - AppBase;
        var revision = offset % Build;
        if (revision > MaxRevision)
        {
            var final = offset - revision + Build;
            return string.Create(CultureInfo.InvariantCulture, $"{final / Major}.{final % Major / Minor}.{final % Minor / Build}-beta.{revision - MaxRevision - 1}");
        }

        var text = string.Create(CultureInfo.InvariantCulture, $"{offset / Major}.{offset % Major / Minor}.{offset % Minor / Build}");
        return revision == 0 ? text : string.Create(CultureInfo.InvariantCulture, $"{text}.{revision}");
    }
}
