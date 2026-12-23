using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     A known software: key, name, family, programs that run it, endoflife.date product, distribution packages that
///     carry it (patterns), upstream package in OSV (ecosystem, name; "{rid}": win-x64 or linux-x64) when it does not come from a package.
/// </summary>
public sealed record KnownSoftware(
    string Key,
    string Name,
    SoftwareCategory Category,
    IReadOnlyList<string> Programs,
    string? EndOfLife,
    IReadOnlyList<string> Packages,
    (string Ecosystem, string Name)[]? Upstream = null);

/// <summary>A software found in a VM, before the vulnerabilities: what it is, its version, where it comes from, whether it runs, its ports.</summary>
public sealed record DetectedSoftware(
    KnownSoftware Known,
    string Version,
    InstalledPackage? Package,
    string? Path,
    bool Running,
    IReadOnlyList<int> Ports)
{
    public string Key => Known.Key;
    /// <summary>"nginx 1.18.0"; SQL Server by its sales name ("SQL Server 2014 SP3").</summary>
    public string Label => Key == "mssqlserver" && SoftwareCatalog.SqlServerRelease(Version) is { } release
        ? $"{Known.Name} {release}{(Version.Split(" SP", 2) is [_, var sp] ? " SP" + sp : "")}"
        : $"{Known.Name} {Version}";
}

/// <summary>
///     Software recognized in a VM: the system, the web servers, languages, databases and CMS whose version has been read, and what
///     links them to the listening ports (engine and version of Reports › Services). "What runs": a running program, a held port, or
///     a started Windows service; a language only if it holds a port or runs (php-fpm). Pure core, tested.
/// </summary>
public static partial class SoftwareCatalog
{
    public static readonly KnownSoftware Nginx = new("nginx", "nginx", SoftwareCategory.WebServer, ["nginx"], "nginx", ["nginx-core", "nginx-full", "nginx-light", "nginx-extras", "nginx"]);
    public static readonly KnownSoftware Apache = new("apache", "Apache", SoftwareCategory.WebServer, ["apache2", "httpd"], "apache-http-server", ["apache2", "httpd"]);
    public static readonly KnownSoftware Iis = new("iis", "IIS", SoftwareCategory.WebServer, ["w3wp"], null, []);
    public static readonly KnownSoftware Caddy = new("caddy", "Caddy", SoftwareCategory.WebServer, ["caddy"], null, ["caddy"]);
    public static readonly KnownSoftware Traefik = new("traefik", "Traefik", SoftwareCategory.WebServer, ["traefik"], "traefik", ["traefik"]);
    public static readonly KnownSoftware Haproxy = new("haproxy", "HAProxy", SoftwareCategory.WebServer, ["haproxy"], "haproxy", ["haproxy"]);
    public static readonly KnownSoftware Lighttpd = new("lighttpd", "lighttpd", SoftwareCategory.WebServer, ["lighttpd"], null, ["lighttpd"]);
    public static readonly KnownSoftware Php = new("php", "PHP", SoftwareCategory.Language, ["php-fpm", "php"], "php", ["php*-fpm", "php*-cli", "libapache2-mod-php*", "php-fpm", "php-cli", "php"]);
    public static readonly KnownSoftware Node = new("nodejs", "Node.js", SoftwareCategory.Language, ["node"], "nodejs", ["nodejs"]);
    public static readonly KnownSoftware Java = new("java", "Java", SoftwareCategory.Language, ["java"], "eclipse-temurin", ["openjdk-*-jre-headless", "java-*-openjdk-headless"]);
    public static readonly KnownSoftware Python = new("python", "Python", SoftwareCategory.Language, ["python3", "python"], "python", ["python3.*-minimal", "python3"]);

    public static readonly KnownSoftware Dotnet = new("dotnet", ".NET", SoftwareCategory.Language, ["dotnet"], "dotnet", ["dotnet-runtime-*", "aspnetcore-runtime-*"],
        [("NuGet", "Microsoft.NetCore.App.Runtime.{rid}"), ("NuGet", "Microsoft.AspNetCore.App.Runtime.{rid}")]);

    public static readonly KnownSoftware Postgres = new("postgresql", "PostgreSQL", SoftwareCategory.Database, ["postgres", "postmaster"], "postgresql", ["postgresql-*", "postgresql-server"]);
    public static readonly KnownSoftware MariaDb = new("mariadb", "MariaDB", SoftwareCategory.Database, ["mariadbd", "mysqld"], "mariadb", ["mariadb-server-core*", "mariadb-server*"]);
    public static readonly KnownSoftware MySql = new("mysql", "MySQL", SoftwareCategory.Database, ["mysqld"], "mysql", ["mysql-server-core-*", "mysql-server*"]);
    public static readonly KnownSoftware Mongo = new("mongodb", "MongoDB", SoftwareCategory.Database, ["mongod"], "mongodb", ["mongodb-org-server", "mongodb-server"]);
    public static readonly KnownSoftware SqlServer = new("mssqlserver", "SQL Server", SoftwareCategory.Database, ["sqlservr"], "mssqlserver", []);
    public static readonly KnownSoftware Redis = new("redis", "Redis", SoftwareCategory.Cache, ["redis-server"], "redis", ["redis-server", "redis"]);
    public static readonly KnownSoftware WordPress = new("wordpress", "WordPress", SoftwareCategory.Cms, [], "wordpress", []);

    /// <summary>Tool of "ver=" → software.</summary>
    private static readonly IReadOnlyDictionary<string, KnownSoftware> _Tools = new Dictionary<string, KnownSoftware>(StringComparer.Ordinal)
    {
        ["nginx"] = Nginx, ["apache2"] = Apache, ["httpd"] = Apache, ["iis"] = Iis, ["caddy"] = Caddy, ["traefik"] = Traefik, ["haproxy"] = Haproxy,
        ["lighttpd"] = Lighttpd, ["php"] = Php, ["node"] = Node, ["java"] = Java, ["python3"] = Python, ["psql"] = Postgres, ["redis-server"] = Redis,
        ["mongod"] = Mongo, ["mssql"] = SqlServer
    };

    /// <summary>Languages that run only if they hold a port (python3 runs on every Ubuntu without serving).</summary>
    private static readonly HashSet<string> _ShownWhenServing = new(StringComparer.Ordinal) { "nodejs", "java", "python", "dotnet" };

    /// <summary>System of a VM: endoflife.date key and displayed name, by os-release identifier.</summary>
    private static readonly IReadOnlyDictionary<string, (string Product, string Name)> _Systems = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["ubuntu"] = ("ubuntu", "Ubuntu"), ["debian"] = ("debian", "Debian"), ["almalinux"] = ("almalinux", "AlmaLinux"), ["rocky"] = ("rocky-linux", "Rocky Linux"),
        ["rhel"] = ("rhel", "Red Hat Enterprise Linux"), ["centos"] = ("centos", "CentOS"), ["alpine"] = ("alpine-linux", "Alpine"),
        ["opensuse-leap"] = ("opensuse", "openSUSE Leap"), ["sles"] = ("sles", "SUSE Linux Enterprise Server"), ["fedora"] = ("fedora", "Fedora"),
        ["ol"] = ("oracle-linux", "Oracle Linux"), ["amzn"] = ("amazon-linux", "Amazon Linux")
    };

    /// <summary>All known software (the help and the tests list them).</summary>
    public static IReadOnlyList<KnownSoftware> All { get; } =
        [Nginx, Apache, Iis, Caddy, Traefik, Haproxy, Lighttpd, Php, Node, Java, Python, Dotnet, Postgres, MariaDb, MySql, Mongo, SqlServer, Redis, WordPress];

    /// <summary>
    ///     The system of the VM, like a software: name and short version ("Ubuntu 20.04", "Windows Server 2012 R2"), endoflife.date
    ///     product and branch; the package that gives its exact version (base-files, *-release). Null: unknown system.
    /// </summary>
    public static (KnownSoftware Known, string Version, string? Cycle, InstalledPackage? Package)? System(GuestOsRelease? os, string? agentOs,
        IReadOnlyList<InstalledPackage> packages, string? hint = null)
    {
        ArgumentNullException.ThrowIfNull(packages);
        if (OsAppliances.Detect(os?.Pretty, agentOs, hint) is { } appliance)
            return (new KnownSoftware(appliance.Product, appliance.Name, SoftwareCategory.System, [], appliance.Product, []), appliance.Version, appliance.Cycle, null);
        if (os is { Id: "windows" } || (os is null && agentOs?.Contains("Windows", StringComparison.OrdinalIgnoreCase) == true))
        {
            var caption = os?.Pretty is { Length: > 0 } pretty ? pretty : agentOs ?? "";
            var server = WindowsServerRegex().Match(caption);
            if (!server.Success)
            {
                var client = WindowsClientRegex().Match(caption);
                return (new KnownSoftware("windows", "Windows", SoftwareCategory.System, [], client.Success ? "windows-client" : null, []),
                    WindowsNameRegex().Replace(caption, "") is { Length: > 0 } shortName ? shortName : caption, client.Success ? client.Groups["v"].Value : null, null);
            }

            var r2 = server.Groups["r2"].Success;
            var version = server.Groups["y"].Value + (r2 ? " R2" : "");
            return (new KnownSoftware("windows-server", "Windows Server", SoftwareCategory.System, [], "windows-server", []), version,
                server.Groups["y"].Value + (r2 ? "-r2" : ""), null);
        }

        if (os is null || !_Systems.TryGetValue(os.Id, out var system))
            return null;
        var cycle = os.Id switch
        {
            "ubuntu" => SoftwareVersions.Prefix(os.Version, 2),
            "alpine" => SoftwareVersions.Prefix(os.Version, 2),
            "opensuse-leap" or "fedora" => os.Version,
            _ => SoftwareVersions.Prefix(os.Version, 1)
        };
        var shown = os.Id == "ubuntu" ? cycle : os.Id == "debian" ? OsLabelRules.DebianVersion(SoftwareVersions.Prefix(os.Version, 1), os.Pretty) : os.Version;
        var package = packages.FirstOrDefault(p => p.Name is "base-files" or "almalinux-release" or "rocky-release" or "redhat-release" or "centos-release" or "oraclelinux-release");
        var stream = os.Id == "centos" && os.Pretty.Contains("Stream", StringComparison.OrdinalIgnoreCase);
        return (new KnownSoftware(os.Id, stream ? "CentOS Stream" : system.Name, SoftwareCategory.System, [], stream ? "centos-stream" : system.Product, []), shown, cycle, package);
    }

    /// <summary>
    ///     Software read in the VM (excluding the system), with its ports: one version per software (.NET: the most recent of its runtimes), the
    ///     package that carries it if any, whether it runs. WordPress: one per site read.
    /// </summary>
    public static IReadOnlyList<DetectedSoftware> Detect(GuestSoftwareRead read, IReadOnlyList<GuestListener> listeners)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(listeners);
        var found = new List<DetectedSoftware>();
        var windows = read.Os?.Id == "windows" || string.Equals(read.Manager, "windows", StringComparison.Ordinal);
        foreach (var group in read.Versions.GroupBy(v => v.Tool, StringComparer.Ordinal))
        {
            if (group.Key == "dotnet")
            {
                var runtimes = group.Select(v => SoftwareVersions.DotnetRuntime(v.Text)).OfType<(string Runtime, string Version)>()
                    .Where(r => r.Runtime == "Microsoft.NETCore.App").Select(r => r.Version).ToList();
                if (runtimes.Count > 0)
                    found.Add(Make(Dotnet, runtimes.OrderBy(v => v, Comparer<string>.Create(SoftwareVersions.Compare)).Last(), read, listeners, windows));
                continue;
            }

            // First readable line of the tool (a "PHP Warning: …" warning may precede the version).
            var line = group.FirstOrDefault(v => SoftwareVersions.Extract(group.Key, v.Text) is not null)?.Text;
            if (line is null)
                continue;
            if (group.Key is "mysqld" or "mariadbd")
            {
                found.Add(Make(SoftwareVersions.IsMariaDb(line) ? MariaDb : MySql, SoftwareVersions.Extract(group.Key, line)!, read, listeners, windows));
                continue;
            }

            if (_Tools.TryGetValue(group.Key, out var known))
                found.Add(Make(known, known == SqlServer ? SqlServerVersion(line) : SoftwareVersions.Extract(group.Key, line)!, read, listeners, windows));
        }

        foreach (var site in read.Sites.Where(s => s.Cms == "wordpress"))
            found.Add(new DetectedSoftware(WordPress, site.Version, null, site.Path, true, [.. listeners.Where(l => IsWebPort(l.Port)).Select(l => l.Port)]));

        // A software once (apache2 and httpd, mysqld and mariadbd); only what runs, and PHP (Apache module, without a program of its own).
        return
        [
            .. found.GroupBy(s => (s.Key, s.Path)).Select(g => g.First())
                .Where(s => s.Running || s.Key == "php" || s.Known.Category == SoftwareCategory.Cms || (windows && s.Key == "dotnet"))
        ];
    }

    /// <summary>
    ///     Engine and version of a port ("nginx 1.18.0 · PHP 7.4.3"): the software that holds the port, then the language that runs behind a
    ///     site (otherwise its CMS); the software involved, for the port risk.
    /// </summary>
    public static IReadOnlyList<DetectedSoftware> OnPort(int port, IReadOnlyList<DetectedSoftware> software, bool web)
    {
        ArgumentNullException.ThrowIfNull(software);
        var holder = software.Where(s => s.Ports.Contains(port) && s.Known.Category != SoftwareCategory.Cms && s.Known.Category != SoftwareCategory.Language).Take(1)
            .Concat(software.Where(s => s.Ports.Contains(port) && s.Known.Category == SoftwareCategory.Language).Take(1)).ToList();
        // A language that serves its port itself (Java, Node.js): nothing behind it.
        if (!web || (holder.Count > 0 && holder.All(s => s.Known.Category == SoftwareCategory.Language)))
            return holder;
        // Behind a site: a language that runs without a port of its own (php-fpm); Java or Node.js that serve their own port are not there.
        var language = software.FirstOrDefault(s => s.Known.Category == SoftwareCategory.Language && s.Running && s.Ports.Count == 0 && !holder.Contains(s));
        var cms = software.FirstOrDefault(s => s.Known.Category == SoftwareCategory.Cms);
        if (holder.All(s => s.Known.Category != SoftwareCategory.Language) && language is not null)
            holder.Add(language);
        else if (cms is not null && holder.Count < 2)
            holder.Add(cms);
        return holder;
    }

    /// <summary>Engine text of a port: up to two software, separated by "·"; null: none.</summary>
    public static string? Engine(IReadOnlyList<DetectedSoftware> onPort) =>
        onPort.Count == 0 ? null : string.Join(" · ", onPort.Take(2).Select(s => s.Label));

    /// <summary>
    ///     Version of a port seen from outside: the values of the headers and of the generator tag that carry a number ("nginx/1.18.0 (Ubuntu)",
    ///     "PHP/7.4.3"); "": the site answers without a number (hidden).
    /// </summary>
    public static string Exposed(int port, IReadOnlyList<HttpExposure> exposures)
    {
        ArgumentNullException.ThrowIfNull(exposures);
        return string.Join(" · ", exposures.Where(e => e.Port == port && e.Value.Any(char.IsAsciiDigit)).Select(e => e.Value).Distinct(StringComparer.Ordinal));
    }

    /// <summary>
    ///     Exposed version of a software: the values that name it ("nginx/…", "PHP/…", "Microsoft-IIS/…", "WordPress …",
    ///     X-AspNet-Version for .NET); "": a web server or a language of a site that does not name itself (hidden); null: not exposed (database,
    ///     cache, system).
    /// </summary>
    public static string? Exposed(DetectedSoftware software, IReadOnlyList<HttpExposure> exposures, bool servesWeb)
    {
        ArgumentNullException.ThrowIfNull(software);
        ArgumentNullException.ThrowIfNull(exposures);
        if (software.Known.Category is SoftwareCategory.System or SoftwareCategory.Database or SoftwareCategory.Cache or SoftwareCategory.Package || !servesWeb)
            return null;
        var token = software.Key switch
        {
            "iis" => "Microsoft-IIS",
            "apache" => "Apache",
            "dotnet" => "X-AspNet",
            _ => software.Known.Name
        };
        var named = exposures.Where(e => e.Value.Any(char.IsAsciiDigit)
                                         && (e.Value.Contains(token, StringComparison.OrdinalIgnoreCase)
                                             || (token == "X-AspNet" && e.Name.StartsWith("X-AspNet", StringComparison.OrdinalIgnoreCase))))
            .Select(e => token == "X-AspNet" ? $"{e.Name}: {e.Value}" : e.Value).Distinct(StringComparer.Ordinal).ToList();
        return string.Join(" · ", named);
    }

    /// <summary>Port of a web site (read by the script: 80, 443, 8080, 8443…).</summary>
    public static bool IsWebPort(int port) => port is 80 or 443 or 8080 or 8443 or 8000 or 8081 or 3000 or 5000;

    /// <summary>
    ///     Distribution package that carries the software: the first installed package whose name follows one of its patterns ("php*-fpm"), in
    ///     pattern order; null: not installed by a package.
    /// </summary>
    public static InstalledPackage? PackageOf(KnownSoftware known, IReadOnlyList<InstalledPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(packages);
        foreach (var pattern in known.Packages)
        {
            var regex = new Regex("^" + Regex.Escape(pattern).Replace(@"\*", "[A-Za-z0-9.+-]*", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant);
            if (packages.FirstOrDefault(p => regex.IsMatch(p.Name)) is { } package)
                return package;
        }

        return null;
    }

    /// <summary>
    ///     SQL Server from a "ver=mssql version|SP|edition|instance" line (registry): version and service pack ("12.0.6024.0", SP 3 →
    ///     "12.0.6024.0 SP3").
    /// </summary>
    private static string SqlServerVersion(string text)
    {
        var fields = text.Split('|');
        var version = SoftwareVersions.Extract("mssql", fields[0]) ?? fields[0];
        // The registry carries the service pack in the 2nd number ("12.3.6024.0": 2014 SP3, "10.53…": 2008 R2 SP3): product version
        // put back ("12.0.6024.0", "10.50…").
        var parts = version.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
            version = string.Join('.', new[] { parts[0], (minor - minor % 10).ToString(CultureInfo.InvariantCulture) }.Concat(parts.Skip(2)));
        return fields.Length > 1 && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var sp) && sp > 0 ? $"{version} SP{sp}" : version;
    }

    /// <summary>Sales name of a SQL Server version (12 → 2014, 10.50 → 2008 R2), null if unknown.</summary>
    public static string? SqlServerRelease(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return SoftwareVersions.Prefix(version, 2) switch
        {
            "9.0" or "9.00" => "2005",
            "10.0" or "10.00" => "2008",
            "10.50" => "2008 R2",
            "11.0" => "2012",
            "12.0" => "2014",
            "13.0" => "2016",
            "14.0" => "2017",
            "15.0" => "2019",
            "16.0" => "2022",
            "17.0" => "2025",
            _ => null
        };
    }

    private static DetectedSoftware Make(KnownSoftware known, string version, GuestSoftwareRead read, IReadOnlyList<GuestListener> listeners, bool windows)
    {
        var ports = listeners.Where(l => l.Process is { } p && known.Programs.Any(name => Matches(p, name))).Select(l => l.Port).ToList();
        // IIS: http.sys holds the ports ("System" program); its sites are those of the VM as soon as the W3SVC service runs.
        if (known == Iis && read.Services.Contains("W3SVC"))
            ports.AddRange(listeners.Where(l => IsWebPort(l.Port) && !ports.Contains(l.Port)).Select(l => l.Port));
        // .NET on Windows: served by IIS (ASP.NET Core); SQL Server: its service.
        if (known == Dotnet && windows && read.Services.Contains("W3SVC"))
            ports.AddRange(listeners.Where(l => IsWebPort(l.Port) && !ports.Contains(l.Port)).Select(l => l.Port));
        // A language runs if it holds a port (python3 runs on every Ubuntu without serving anything); a server, if its program runs.
        var running = ports.Count > 0
                      || (!_ShownWhenServing.Contains(known.Key)
                          && (read.Processes.Any(p => known.Programs.Any(name => Matches(p, name)))
                              || (known == Iis && read.Services.Contains("W3SVC"))
                              || (known == SqlServer && read.Services.Any(s => s.StartsWith("MSSQL", StringComparison.OrdinalIgnoreCase)))
                              || (read.Processes.Count == 0 && !windows)));
        return new DetectedSoftware(known, version, PackageOf(known, read.Packages), null, running, ports);
    }

    /// <summary>Program of a process ("php-fpm7.4", "php-fpm: master process") that is that of a software ("php-fpm").</summary>
    private static bool Matches(string process, string program) =>
        string.Equals(process, program, StringComparison.OrdinalIgnoreCase)
        || (program.Length >= 4 && process.StartsWith(program, StringComparison.OrdinalIgnoreCase) && program != "php"
            && (process.Length == program.Length || !(char.IsAsciiLetter(process[program.Length]) || process[program.Length] == '_')));

    // "Microsoft Windows 11 Pro": the title already adds "Windows" before the version.
    [GeneratedRegex(@"^(Microsoft )?Windows\s+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsNameRegex();

    [GeneratedRegex(@"Windows (?<v>7|8\.1|8|10|11)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsClientRegex();

    [GeneratedRegex(@"Windows Server (?<y>[0-9]{4})(?<r2> R2)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsServerRegex();
}
