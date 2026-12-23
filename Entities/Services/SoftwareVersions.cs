using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Software versions: number taken from a tool's answer ("nginx version: nginx/1.18.0 (Ubuntu)" → 1.18.0), comparison of
///     two versions, endoflife.date branch that carries a version (1.18.0 → "1.18", 16.20.2 → "16"). Pure core, tested on real outputs.
/// </summary>
public static partial class SoftwareVersions
{
    /// <summary>
    ///     Version number of an answer ("ver=tool answer"); null if the answer carries none. Java 8 ("1.8.0_392") is returned as is;
    ///     MariaDB and MySQL: the server number ("Ver 10.3.39-MariaDB…"), never the client one ("Ver 15.1 Distrib").
    /// </summary>
    public static string? Extract(string tool, string text)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(text);
        var match = tool switch
        {
            "nginx" => NginxRegex().Match(text),
            "apache2" or "httpd" => ApacheRegex().Match(text),
            "php" => PhpRegex().Match(text),
            "node" or "caddy" => LeadingVRegex().Match(text),
            "java" => JavaRegex().Match(text),
            "python3" or "python" => PythonRegex().Match(text),
            "psql" or "postgres" => PostgresRegex().Match(text),
            "mysqld" or "mariadbd" => MysqlRegex().Match(text),
            "redis-server" => RedisRegex().Match(text),
            "mongod" => MongoRegex().Match(text),
            "traefik" => TraefikRegex().Match(text),
            "haproxy" => HaproxyRegex().Match(text),
            "lighttpd" => LighttpdRegex().Match(text),
            "dotnet" => DotnetRegex().Match(text),
            "iis" => LeadingNumberRegex().Match(text),
            "mssql" => LeadingNumberRegex().Match(text),
            _ => Match.Empty
        };
        return match.Success ? match.Groups["v"].Value : null;
    }

    /// <summary>.NET runtime of a "dotnet --list-runtimes" line ("Microsoft.NETCore.App 6.0.25 [/usr/share/dotnet/…]"): name, version.</summary>
    public static (string Runtime, string Version)? DotnetRuntime(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var match = DotnetRegex().Match(text);
        return match.Success ? (match.Groups["r"].Value, match.Groups["v"].Value) : null;
    }

    /// <summary>MariaDB (and not MySQL) according to the answer of mysqld or mariadbd.</summary>
    public static bool IsMariaDb(string text) => text.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Compares two versions by numeric components ("1.18.0" &lt; "1.20", "10.11" &gt; "10.3"); a component of pre-release
    ///     letters ("rc", "beta"…) precedes the final version ("1.0rc1" &lt; "1.0"), any other letter ("1.1.1k", "+deb12u1") is more
    ///     recent, two letter components are compared as text. Negative:
    ///     <paramref name="left" /> older.
    /// </summary>
    public static int Compare(string? left, string? right)
    {
        var a = Components(left);
        var b = Components(right);
        for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            var x = i < a.Count ? a[i] : "0";
            var y = i < b.Count ? b[i] : "0";
            var xNumber = long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var nx);
            var yNumber = long.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out var ny);
            // A pre-release word (rc, beta…) precedes the final version: older than a number or than a missing component; the other
            // letters (1.1.1k, +deb12u1, 1ubuntu1) are published versions, more recent, as before.
            var order = xNumber && yNumber ? nx.CompareTo(ny)
                : !xNumber && _Prerelease.Contains(x) && (yNumber || i >= b.Count) ? -1
                : !yNumber && _Prerelease.Contains(y) && (xNumber || i >= a.Count) ? 1
                : string.CompareOrdinal(x, y);
            if (order != 0)
                return order;
        }

        return 0;
    }

    /// <summary>
    ///     The version belongs to the branch ("7.4.3" to "7.4", "16.20.2" to "16", "20.04" to "20.04"): its first components are
    ///     those of the branch, compared as numbers ("10.00" equals "10.0").
    /// </summary>
    public static bool InCycle(string version, string cycle)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(cycle);
        var v = Components(version);
        var c = Components(cycle);
        if (c.Count == 0 || c.Count > v.Count)
            return false;
        for (var i = 0; i < c.Count; i++)
        {
            var same = long.TryParse(v[i], NumberStyles.None, CultureInfo.InvariantCulture, out var nv)
                       && long.TryParse(c[i], NumberStyles.None, CultureInfo.InvariantCulture, out var nc)
                ? nv == nc
                : string.Equals(v[i], c[i], StringComparison.OrdinalIgnoreCase);
            if (!same)
                return false;
        }

        return true;
    }

    /// <summary>The first components of a version ("7.4.3", 2 → "7.4"); Java 8 ("1.8.0_392") equals "8".</summary>
    public static string Prefix(string version, int count)
    {
        ArgumentNullException.ThrowIfNull(version);
        var parts = Components(version);
        if (parts is ["1", var major, ..] && version.Contains('_', StringComparison.Ordinal))
            return major;
        return string.Join('.', parts.Take(Math.Max(1, count)));
    }

    private static readonly HashSet<string> _Prerelease = new(StringComparer.OrdinalIgnoreCase) { "alpha", "beta", "pre", "preview", "rc", "dev", "snapshot" };

    private static List<string> Components(string? version) =>
        [.. ComponentRegex().Matches(version ?? "").Select(m => m.Value)];

    [GeneratedRegex(@"[0-9]+|[A-Za-z]+", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentRegex();

    [GeneratedRegex(@"nginx/(?<v>[0-9]+(\.[0-9]+)+)", RegexOptions.CultureInvariant)]
    private static partial Regex NginxRegex();

    [GeneratedRegex(@"Apache/(?<v>[0-9]+(\.[0-9]+)+)", RegexOptions.CultureInvariant)]
    private static partial Regex ApacheRegex();

    [GeneratedRegex(@"^PHP (?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PhpRegex();

    [GeneratedRegex(@"^v(?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingVRegex();

    [GeneratedRegex("""version "(?<v>[0-9]+(\.[0-9]+)*(_[0-9]+)?)""", RegexOptions.CultureInvariant)]
    private static partial Regex JavaRegex();

    [GeneratedRegex(@"^Python (?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PythonRegex();

    [GeneratedRegex(@"\(PostgreSQL\) (?<v>[0-9]+(\.[0-9]+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex PostgresRegex();

    [GeneratedRegex(@"Ver (?<v>[0-9]+\.[0-9]+\.[0-9]+)(?! Distrib)", RegexOptions.CultureInvariant)]
    private static partial Regex MysqlRegex();

    [GeneratedRegex(@"\bv=(?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex RedisRegex();

    [GeneratedRegex(@"db version v(?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex MongoRegex();

    [GeneratedRegex(@"^Version:\s+v?(?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex TraefikRegex();

    [GeneratedRegex(@"HA-?Proxy version (?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex HaproxyRegex();

    [GeneratedRegex(@"lighttpd/(?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex LighttpdRegex();

    [GeneratedRegex(@"^(?<r>Microsoft\.(NETCore|AspNetCore)\.App) (?<v>[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex DotnetRegex();

    [GeneratedRegex(@"^(?<v>[0-9]+(\.[0-9]+)+)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumberRegex();
}
