using System.Globalization;
using System.Net;

namespace Entities.Services;

/// <summary>Established TCP connection seen in a VM: local address and port, remote address and port, program (null: unknown).</summary>
public sealed record GuestConnection(string LocalAddress, int LocalPort, string PeerAddress, int PeerPort, string? Process);

/// <summary>Port of a container: container port, port published on the VM (null: reachable from the project only).</summary>
public sealed record DockerPort(int ContainerPort, int? HostPort);

/// <summary>
///     Running Docker container: name, image, ports, Compose project and service, services it depends on (Compose depends_on label),
///     databases named by its variables (POSTGRES_DB, MYSQL_DATABASE…).
/// </summary>
public sealed record DockerContainer(string Name, string Image, IReadOnlyList<DockerPort> Ports, string? Project, string? Service,
    IReadOnlyList<string> DependsOn, IReadOnlyList<string> Databases);

/// <summary>Database read in a server of the VM: engine ("pg", "mysql") and name.</summary>
public sealed record GuestDatabase(string Engine, string Name);

/// <summary>Client of a PostgreSQL database seen in the process list: database, client address.</summary>
public sealed record DatabaseClient(string Database, string Address);

/// <summary>What the reading of a VM names and links: web page titles, databases, containers, established connections, database clients.</summary>
public sealed record GuestProbe(
    IReadOnlyDictionary<int, string> Titles,
    IReadOnlyList<GuestDatabase> Databases,
    IReadOnlyList<DockerContainer> Containers,
    IReadOnlyList<GuestConnection> Connections,
    IReadOnlyList<DatabaseClient> DatabaseClients)
{
    public static GuestProbe Empty { get; } = new(new Dictionary<int, string>(), [], [], [], []);
}

/// <summary>
///     Lines added by "listen" after the listening ports: "title=port titre", "db=moteur nom",
///     "conn=…" (ss -tnpH state established, or netstat -tnp), "docker=nom|image|ports|projet|service|depends_on", "env=conteneur
///     VARIABLE=base", "pgconn=postgres: compte base client(port) état". An unreadable line is ignored. Pure core, tested.
/// </summary>
public static class GuestProbeParser
{
    private const int MaxTitle = 120;

    private static readonly HashSet<string> _SystemDatabases = new(StringComparer.OrdinalIgnoreCase)
        { "postgres", "template0", "template1", "information_schema", "mysql", "performance_schema", "sys" };

    private static readonly string[] _DatabaseVariables = ["POSTGRES_DB", "MYSQL_DATABASE", "MARIADB_DATABASE", "MONGO_INITDB_DATABASE"];

    public static GuestProbe Parse(string? text)
    {
        var titles = new Dictionary<int, string>();
        var databases = new List<GuestDatabase>();
        var containers = new List<DockerContainer>();
        var connections = new List<GuestConnection>();
        var clients = new List<DatabaseClient>();
        var variables = new List<(string Container, string Database)>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var equal = line.IndexOf('=', StringComparison.Ordinal);
            if (equal <= 0)
                continue;
            var value = line[(equal + 1)..];
            switch (line[..equal])
            {
                case "title" when Title(value) is { } titled:
                    titles.TryAdd(titled.Port, titled.Title);
                    break;
                case "db" when value.Split(' ', 2, StringSplitOptions.TrimEntries) is [var engine, var name] && name.Length > 0 && !_SystemDatabases.Contains(name):
                    databases.Add(new GuestDatabase(engine, name));
                    break;
                case "conn" when Connection(value) is { } connection:
                    connections.Add(connection);
                    break;
                case "docker" when Container(value) is { } container:
                    containers.Add(container);
                    break;
                case "env" when value.Split(' ', 2) is [var container, var variable] && variable.Split('=', 2) is [var key, var database]
                                                                                  && _DatabaseVariables.Contains(key, StringComparer.Ordinal)
                                                                                  && database.Trim().Length > 0:
                    variables.Add((container.TrimStart('/'), database.Trim()));
                    break;
                case "pgconn" when PostgresClient(value) is { } client:
                    clients.Add(client);
                    break;
            }
        }

        var named = containers.Select(c => c with { Databases = [.. variables.Where(v => v.Container == c.Name).Select(v => v.Database).Distinct(StringComparer.Ordinal)] })
            .ToList();
        return new GuestProbe(titles, [.. databases.Distinct()], named, connections, [.. clients.Distinct()]);
    }

    /// <summary>Established connections of "netstat -ano -p TCP" (Windows, any language: state "ESTABLISHED" or "ÉTABLI"), programs read from tasklist.</summary>
    public static IReadOnlyList<GuestConnection> ParseWindowsConnections(string? netstat, IReadOnlyDictionary<string, string> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);
        var list = new List<GuestConnection>();
        foreach (var line in (netstat ?? "").Split('\n').Select(l => l.Trim()))
        {
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 5 || tokens[0] != "TCP" || !IsEstablished(tokens[3]) || Endpoint(tokens[1]) is not { } local
                || Endpoint(tokens[2]) is not { } peer)
                continue;
            list.Add(new GuestConnection(local.Address, local.Port, peer.Address, peer.Port, programs.GetValueOrDefault(tokens[^1])));
        }

        return list;
    }

    /// <summary>"192.0.2.211:43210", "[::ffff:10.0.0.1]:22", "*:80": address (mapped IPv4 brought back to IPv4) and port.</summary>
    public static (string Address, int Port)? Endpoint(string? text)
    {
        var value = (text ?? "").Trim();
        var colon = value.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            return null;
        var address = value[..colon].Trim('[', ']');
        var percent = address.IndexOf('%', StringComparison.Ordinal);
        if (percent >= 0)
            address = address[..percent];
        if (address.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) && address.Contains('.', StringComparison.Ordinal))
            address = address[7..];
        return address.Length == 0 ? null : (address, port);
    }

    private static bool IsEstablished(string state) =>
        state.Contains("ESTAB", StringComparison.OrdinalIgnoreCase) || state.Contains("TABLI", StringComparison.OrdinalIgnoreCase);

    private static (int Port, string Title)? Title(string value)
    {
        var parts = value.Split(' ', 2);
        if (parts.Length < 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            return null;
        var title = string.Join(' ', WebUtility.HtmlDecode(parts[1]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (title.Length == 0)
            return null;
        return (port, title.Length > MaxTitle ? title[..MaxTitle].TrimEnd() + "…" : title);
    }

    /// <summary>
    ///     "0 0 192.0.2.211:43210 192.0.2.214:8080 users:(("nginx",pid=1204,fd=12))" (ss, filtered state, without a state column) or "tcp 0 0
    ///     local distant ESTABLISHED 1204/nginx" (netstat).
    /// </summary>
    private static GuestConnection? Connection(string value)
    {
        var tokens = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string? local, peer, process = null;
        if (tokens.Length >= 6 && tokens[0].StartsWith("tcp", StringComparison.Ordinal))
        {
            if (!IsEstablished(tokens[5]))
                return null;
            (local, peer) = (tokens[3], tokens[4]);
            if (tokens.Length >= 7 && tokens[6].IndexOf('/', StringComparison.Ordinal) is var slash and >= 0)
                process = tokens[6][(slash + 1)..];
        }
        else
        {
            // ss: the state column may be present (ESTAB) depending on the version.
            var start = tokens.Length > 0 && IsEstablished(tokens[0]) ? 1 : 0;
            if (tokens.Length < start + 4)
                return null;
            (local, peer) = (tokens[start + 2], tokens[start + 3]);
            var users = tokens.FirstOrDefault(t => t.StartsWith("users:((\"", StringComparison.Ordinal));
            process = users?[9..].Split('"')[0];
        }

        return Endpoint(local) is { } l && Endpoint(peer) is { } p
            ? new GuestConnection(l.Address, l.Port, p.Address, p.Port, string.IsNullOrEmpty(process) ? null : process)
            : null;
    }

    private static DockerContainer? Container(string value)
    {
        var fields = value.Split('|');
        if (fields.Length < 3 || fields[0].Trim().Length == 0)
            return null;
        string? Field(int index) => fields.Length > index && fields[index].Trim() is { Length: > 0 } text && text != "<no value>" ? text : null;
        var ports = new List<DockerPort>();
        foreach (var part in fields[2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!part.EndsWith("/tcp", StringComparison.Ordinal))
                continue;
            var arrow = part.IndexOf("->", StringComparison.Ordinal);
            var inner = (arrow >= 0 ? part[(arrow + 2)..] : part)[..^4];
            if (!int.TryParse(inner, NumberStyles.None, CultureInfo.InvariantCulture, out var containerPort))
                continue;
            int? hostPort = arrow >= 0 ? Endpoint(part[..arrow])?.Port : null;
            if (!ports.Contains(new DockerPort(containerPort, hostPort)))
                ports.Add(new DockerPort(containerPort, hostPort));
        }

        // The same port published in IPv4 and IPv6: once; a port both exposed and published: its published version.
        var distinct = ports.GroupBy(p => p.ContainerPort).Select(g => g.FirstOrDefault(p => p.HostPort is not null) ?? g.First()).OrderBy(p => p.ContainerPort).ToList();
        var dependsOn = (Field(5) ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Split(':')[0]).Where(d => d.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        return new DockerContainer(fields[0].Trim(), Field(1) ?? "", distinct, Field(3), Field(4), dependsOn, []);
    }

    /// <summary>"postgres: crm_app crm 192.0.2.214(43210) idle": database and client (local connections excluded).</summary>
    private static DatabaseClient? PostgresClient(string value)
    {
        var tokens = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 4 || tokens[0] != "postgres:")
            return null;
        var host = tokens[3];
        var paren = host.IndexOf('(', StringComparison.Ordinal);
        if (paren <= 0)
            return null;
        var address = host[..paren];
        if (address.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
            address = address[7..];
        return IPAddress.TryParse(address, out _) && !_SystemDatabases.Contains(tokens[2]) ? new DatabaseClient(tokens[2], address) : null;
    }
}
