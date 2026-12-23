using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Published port of a compose.yaml service: service, host port, container port, line of the file (0: the first).</summary>
public sealed record ComposePort(string Service, int HostPort, int ContainerPort, int Line);

/// <summary>.env variable: name, value, secret (password, token, key: copied as is, never shown).</summary>
public sealed record EnvVariable(string Name, string Value, bool Secret);

/// <summary>
///     Pure core of "Copy to another host": free name proposed on the destination, published ports and free
///     port proposed, named volumes (created empty), .env variables, files rewritten with the choices. Line by line reading of
///     compose.yaml (the common form: "services", "ports" as a list ""8082:8080"", top-level "volumes"). Tested.
/// </summary>
public static partial class DockerCopyRules
{
    /// <summary>
    ///     Why "Copy to another host" is greyed out: the source is the only Docker host (the dialog would lead to a
    ///     dead end); null if there is a destination.
    /// </summary>
    public static string? OtherHostRefusal(IEnumerable<DockerHostDto> hosts, DockerHostDto source)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(source);
        return hosts.Any(h => h.DatacenterId != source.DatacenterId || h.VmId != source.VmId) ? null : Messages.Docker_Copy_NoOtherHost;
    }

    /// <summary>Name proposed on the destination: the same if free, otherwise "name-2", "name-3"…</summary>
    public static string FreeName(string name, IEnumerable<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var used = taken.ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(name))
            return name;
        for (var i = 2; ; i++)
        {
            var candidate = $"{name}-{i.ToString(CultureInfo.InvariantCulture)}";
            if (!used.Contains(candidate))
                return candidate;
        }
    }

    /// <summary>Port proposed on the destination: the same if free, otherwise the next free one (8082 taken: 8083).</summary>
    public static int FreePort(int wanted, IEnumerable<int> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var used = taken.ToHashSet();
        var port = wanted;
        while (used.Contains(port) && port < 65535)
            port++;
        return port;
    }

    /// <summary>Published ports of each service ("- "8082:8080"", "- 127.0.0.1:8082:8080/tcp"); a port without host ("- 8080") is not published.</summary>
    public static IReadOnlyList<ComposePort> Ports(string compose)
    {
        var ports = new List<ComposePort>();
        var lines = Lines(compose);
        int? serviceIndent = null;
        string? service = null;
        var inServices = false;
        var portsIndent = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
                continue;
            var indent = line.Length - line.TrimStart().Length;
            if (indent == 0)
            {
                (inServices, service, serviceIndent, portsIndent) = (line.TrimEnd() == "services:", null, null, -1);
                continue;
            }

            if (!inServices)
                continue;
            if (KeyLine().Match(line) is { Success: true } key)
            {
                serviceIndent ??= indent;
                if (indent == serviceIndent)
                    (service, portsIndent) = (key.Groups["key"].Value, -1);
                else if (key.Groups["key"].Value == "ports")
                    portsIndent = indent;
                else if (indent <= portsIndent)
                    portsIndent = -1;
                continue;
            }

            if (portsIndent >= 0 && indent > portsIndent - 1 && service is not null && PortLine().Match(line) is { Success: true } port)
                ports.Add(new ComposePort(service, Int(port.Groups["host"].Value), Int(port.Groups["container"].Value), i));
        }

        return ports;
    }

    /// <summary>Named volumes (top-level "volumes:" block): created empty on the destination, their data is not copied.</summary>
    public static IReadOnlyList<string> Volumes(string compose)
    {
        var volumes = new List<string>();
        var inVolumes = false;
        int? childIndent = null;
        foreach (var line in Lines(compose))
        {
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
                continue;
            var indent = line.Length - line.TrimStart().Length;
            if (indent == 0)
            {
                (inVolumes, childIndent) = (line.TrimEnd() == "volumes:", null);
                continue;
            }

            if (inVolumes && VolumeLine().Match(line) is { Success: true } key && (childIndent ??= indent) == indent)
                volumes.Add(key.Groups["key"].Value);
        }

        return volumes;
    }

    /// <summary>.env variables ("NAME=value", comments and empty lines ignored); secret from the name; a name defined several times counts only once, with its last value (the one Compose keeps).</summary>
    public static IReadOnlyList<EnvVariable> Variables(string env) =>
        [.. Lines(env).Select(l => EnvLine().Match(l)).Where(m => m.Success)
            .Select(m => new EnvVariable(m.Groups["name"].Value, m.Groups["value"].Value, IsSecret(m.Groups["name"].Value)))
            .GroupBy(v => v.Name, StringComparer.Ordinal).Select(g => g.Last())];

    /// <summary>Name that carries a secret: password, token, key, secret.</summary>
    public static bool IsSecret(string name) => SecretName().IsMatch(name ?? "");

    /// <summary>.env rewritten with the chosen values (the other lines, comments included, kept as is).</summary>
    public static string WithVariables(string env, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var lines = Lines(env).Select(l => EnvLine().Match(l) is { Success: true } m && values.TryGetValue(m.Groups["name"].Value, out var value)
            ? $"{m.Groups["name"].Value}={value}"
            : l);
        return Joined(lines, env);
    }

    /// <summary>compose.yaml rewritten with the chosen host ports (by line), the rest as is.</summary>
    public static string WithPorts(string compose, IReadOnlyDictionary<int, int> hostPortByLine)
    {
        ArgumentNullException.ThrowIfNull(hostPortByLine);
        var lines = Lines(compose).Select((l, i) => hostPortByLine.TryGetValue(i, out var port) && PortLine().Match(l) is { Success: true } m
            ? l[..m.Groups["host"].Index] + port.ToString(CultureInfo.InvariantCulture) + l[(m.Groups["host"].Index + m.Groups["host"].Length)..]
            : l);
        return Joined(lines, compose);
    }

    /// <summary>Published ports already taken on a host: those of its containers (running or not).</summary>
    public static IReadOnlySet<int> TakenPorts(IEnumerable<DockerContainerDto> containers)
    {
        ArgumentNullException.ThrowIfNull(containers);
        return containers.SelectMany(c => c.Ports).Select(p => p.HostPort).OfType<int>().ToHashSet();
    }

    private static int Int(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    private static string[] Lines(string text) => (text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string Joined(IEnumerable<string> lines, string original) => string.Join('\n', lines) is var joined && original.Contains("\r\n", StringComparison.Ordinal)
        ? joined.Replace("\n", "\r\n", StringComparison.Ordinal)
        : joined;

    [GeneratedRegex(@"^(?<indent>\s+)(?<key>[A-Za-z0-9_.-]+):\s*(#.*)?$")]
    private static partial Regex KeyLine();

    // Named volume: "name:", or declared empty ("name: {}", "name: null", "name: ~").
    [GeneratedRegex(@"^(?<indent>\s+)(?<key>[A-Za-z0-9_.-]+):\s*(?:\{\s*\}|null|~)?\s*(#.*)?$")]
    private static partial Regex VolumeLine();

    [GeneratedRegex(@"^\s+-\s*[""']?(?:\d{1,3}(?:\.\d{1,3}){3}:)?(?<host>\d{1,5}):(?<container>\d{1,5})(?:/(?:tcp|udp))?[""']?\s*(#.*)?$")]
    private static partial Regex PortLine();

    [GeneratedRegex(@"^(?:export\s+)?(?<name>[A-Za-z_][A-Za-z0-9_]*)=(?<value>.*)$")]
    private static partial Regex EnvLine();

    [GeneratedRegex("PASS|SECRET|TOKEN|KEY|PWD", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();
}
