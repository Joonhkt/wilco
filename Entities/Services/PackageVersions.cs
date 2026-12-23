using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Order of package versions as their manager sorts them (pure core, tested): Debian and Ubuntu like dpkg (epoch, "~" before
///     everything, even before the end), rpm families like rpmvercmp (missing epoch = 0, numeric segment newer than a letter
///     segment, "~" before everything); other ecosystems (Alpine, NuGet…): <see cref="SoftwareVersions.Compare" />.
/// </summary>
public static class PackageVersions
{
    /// <summary>Version comparer of an OSV ecosystem ("Debian:12", "Ubuntu:22.04:LTS", "AlmaLinux:9", "Red Hat:…").</summary>
    public static Comparer<string> For(string? ecosystem) => Comparer<string>.Create(Kind(ecosystem) switch
    {
        'd' => Dpkg,
        'r' => Rpm,
        _ => SoftwareVersions.Compare
    });

    /// <summary>Comparer according to the package tool read in the VM ("dpkg", "rpm"); any other: <see cref="SoftwareVersions.Compare" />.</summary>
    public static Comparer<string> ForManager(string? manager) => Comparer<string>.Create(manager switch
    {
        "dpkg" => Dpkg,
        "rpm" => Rpm,
        _ => SoftwareVersions.Compare
    });

    private static char Kind(string? ecosystem) => (ecosystem ?? "").Split(':')[0] switch
    {
        "Debian" or "Ubuntu" => 'd',
        "AlmaLinux" or "Rocky Linux" or "Red Hat" or "openSUSE" => 'r',
        _ => '?'
    };

    /// <summary>dpkg order ("epoch:upstream-revision"); negative: <paramref name="left" /> older.</summary>
    public static int Dpkg(string? left, string? right)
    {
        var (ea, ua, ra) = SplitDeb(left ?? "");
        var (eb, ub, rb) = SplitDeb(right ?? "");
        var order = ea.CompareTo(eb);
        if (order != 0)
            return order;
        order = DebPart(ua, ub);
        return order != 0 ? order : DebPart(ra, rb);
    }

    /// <summary>rpm order ("epoch:version-release"); negative: <paramref name="left" /> older.</summary>
    public static int Rpm(string? left, string? right)
    {
        var (ea, va, ra) = SplitRpm(left ?? "");
        var (eb, vb, rb) = SplitRpm(right ?? "");
        var order = ea.CompareTo(eb);
        if (order != 0)
            return order;
        order = RpmPart(va, vb);
        return order != 0 ? order : RpmPart(ra, rb);
    }

    private static (long Epoch, string Upstream, string Revision) SplitDeb(string version)
    {
        var (epoch, rest) = Epoch(version.Trim());
        var dash = rest.LastIndexOf('-');
        return dash < 0 ? (epoch, rest, "") : (epoch, rest[..dash], rest[(dash + 1)..]);
    }

    private static (long Epoch, string Version, string Release) SplitRpm(string version)
    {
        var (epoch, rest) = Epoch(version.Trim());
        var dash = rest.LastIndexOf('-');
        return dash < 0 ? (epoch, rest, "") : (epoch, rest[..dash], rest[(dash + 1)..]);
    }

    private static (long Epoch, string Remainder) Epoch(string version)
    {
        var colon = version.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && long.TryParse(version[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var epoch)
            ? (epoch, version[(colon + 1)..])
            : (0, version);
    }

    /// <summary>dpkg verrevcmp: non-numeric parts ("~" &lt; end &lt; letters &lt; the rest), then numeric ones, alternating.</summary>
    private static int DebPart(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length || j < b.Length)
        {
            while ((i < a.Length && !char.IsAsciiDigit(a[i])) || (j < b.Length && !char.IsAsciiDigit(b[j])))
            {
                var order = DebWeight(a, i).CompareTo(DebWeight(b, j));
                if (order != 0)
                    return order;
                i++;
                j++;
            }

            while (i < a.Length && a[i] == '0')
                i++;
            while (j < b.Length && b[j] == '0')
                j++;
            var first = 0;
            while (i < a.Length && char.IsAsciiDigit(a[i]) && j < b.Length && char.IsAsciiDigit(b[j]))
            {
                if (first == 0)
                    first = a[i] - b[j];
                i++;
                j++;
            }

            if (i < a.Length && char.IsAsciiDigit(a[i]))
                return 1;
            if (j < b.Length && char.IsAsciiDigit(b[j]))
                return -1;
            if (first != 0)
                return first;
        }

        return 0;
    }

    private static int DebWeight(string text, int index)
    {
        if (index >= text.Length || char.IsAsciiDigit(text[index]))
            return 0;
        var c = text[index];
        return c == '~' ? -1 : char.IsAsciiLetter(c) ? c : c + 256;
    }

    /// <summary>rpmvercmp: segments of digits or letters (the rest separates), "~" before everything, "^" after the end only.</summary>
    private static int RpmPart(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
            return 0;
        int i = 0, j = 0;
        while (true)
        {
            while (i < a.Length && !char.IsAsciiLetterOrDigit(a[i]) && a[i] is not ('~' or '^'))
                i++;
            while (j < b.Length && !char.IsAsciiLetterOrDigit(b[j]) && b[j] is not ('~' or '^'))
                j++;
            if ((i < a.Length && a[i] == '~') || (j < b.Length && b[j] == '~'))
            {
                if (i >= a.Length || a[i] != '~')
                    return 1;
                if (j >= b.Length || b[j] != '~')
                    return -1;
                i++;
                j++;
                continue;
            }

            if ((i < a.Length && a[i] == '^') || (j < b.Length && b[j] == '^'))
            {
                if (i >= a.Length)
                    return -1;
                if (j >= b.Length)
                    return 1;
                if (a[i] != '^')
                    return 1;
                if (b[j] != '^')
                    return -1;
                i++;
                j++;
                continue;
            }

            if (i >= a.Length || j >= b.Length)
                break;
            var numeric = char.IsAsciiDigit(a[i]);
            int si = i, sj = j;
            while (i < a.Length && (numeric ? char.IsAsciiDigit(a[i]) : char.IsAsciiLetter(a[i])))
                i++;
            while (j < b.Length && (numeric ? char.IsAsciiDigit(b[j]) : char.IsAsciiLetter(b[j])))
                j++;
            if (sj == j)
                return numeric ? 1 : -1;
            var x = a[si..i];
            var y = b[sj..j];
            int order;
            if (numeric)
            {
                x = x.TrimStart('0');
                y = y.TrimStart('0');
                order = x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
            }
            else
                order = string.CompareOrdinal(x, y);

            if (order != 0)
                return Math.Sign(order);
        }

        return i >= a.Length && j >= b.Length ? 0 : i >= a.Length ? -1 : 1;
    }
}
