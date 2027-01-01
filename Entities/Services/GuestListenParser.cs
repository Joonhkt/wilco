using System.Globalization;
using System.Text.Json;

namespace Entities.Services;

/// <summary>TCP port listening in a VM: port, listening address, program (null: unknown).</summary>
public sealed record GuestListener(int Port, string Address, string? Process);

/// <summary>Why the services of a VM could not be read.</summary>
public enum GuestListenFailure
{
    None,

    /// <summary>QEMU agent missing or stopped in the VM.</summary>
    NoAgent,

    /// <summary>The agent refuses to run a command (guest-exec blocked, by default on Red Hat and derivatives).</summary>
    ExecBlocked,

    /// <summary>Failed command or unreadable output.</summary>
    Unreadable,

    /// <summary>The VM is no longer on this node (migrated meanwhile).</summary>
    Absent
}

/// <summary>
///     Reading of a VM by "listen": listening ports (excluding loopback, one per port) and what names and links them
///     (<see cref="GuestProbe" />); or the reason for the failure.
/// </summary>
public sealed record GuestListenRead(int VmId, IReadOnlyList<GuestListener> Listeners, GuestListenFailure Failure = GuestListenFailure.None)
{
    public GuestProbe Probe { get; init; } = GuestProbe.Empty;

    /// <summary>Software read; null: script too old, or failed software reading.</summary>
    public GuestSoftwareRead? Software { get; init; }

    /// <summary>Windows: the software PowerShell did not answer in time.</summary>
    public bool SoftwareTimedOut { get; init; }
}

/// <summary>
///     Output of "listen" (SSH key script): one "guest=n°" … "guest-end=n°" block per VM, with "type=lxc" (raw output of ss or netstat),
///     "type=linux" (JSON of qm guest exec), "type=windows" (JSON of netstat -ano then of tasklist) or "type=absent". Pure core, tested.
/// </summary>
public static class GuestListenParser
{
    public static IReadOnlyList<GuestListenRead> Parse(string? output)
    {
        var reads = new List<GuestListenRead>();
        int? vmId = null;
        string? type = null;
        var block = new List<string>();
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("guest=", StringComparison.Ordinal))
            {
                vmId = int.TryParse(line[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
                type = null;
                block.Clear();
            }
            else if (vmId is { } current && line == "guest-end=" + current.ToString(CultureInfo.InvariantCulture))
            {
                reads.Add(Read(current, type, block));
                vmId = null;
            }
            else if (vmId is not null && type is null && line.StartsWith("type=", StringComparison.Ordinal))
                type = line[5..];
            else if (vmId is not null)
                block.Add(line);
        }

        return reads;
    }

    /// <summary>Listening ports of an output of "ss -tlnpH" or "netstat -tlnp" (Linux).</summary>
    public static IReadOnlyList<GuestListener> ParseUnix(string? text)
    {
        var listeners = new List<GuestListener>();
        foreach (var line in Lines(text))
        {
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens is ["LISTEN", _, _, var local, ..])
            {
                var users = tokens.FirstOrDefault(t => t.StartsWith("users:((\"", StringComparison.Ordinal));
                Add(listeners, local, users?[9..].Split('"')[0]);
            }
            else if (tokens.Length >= 6 && tokens[0].StartsWith("tcp", StringComparison.Ordinal) && tokens[5] == "LISTEN")
            {
                var program = tokens.Length >= 7 ? tokens[6] : "-";
                var slash = program.IndexOf('/', StringComparison.Ordinal);
                Add(listeners, tokens[3], slash >= 0 ? program[(slash + 1)..].TrimEnd(':') : null);
            }
        }

        return Distinct(listeners);
    }

    /// <summary>
    ///     Listening ports of "netstat -ano -p TCP" (Windows, any language: remote address as ":0"), programs read from "tasklist /fo csv /nh"
    ///     (without ".exe").
    /// </summary>
    public static IReadOnlyList<GuestListener> ParseWindows(string? netstat, string? tasklist)
    {
        var names = Programs(tasklist);
        var listeners = new List<GuestListener>();
        foreach (var line in Lines(netstat))
        {
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 5 && tokens[0] == "TCP" && tokens[2].EndsWith(":0", StringComparison.Ordinal))
                Add(listeners, tokens[1], names.GetValueOrDefault(tokens[^1]));
        }

        return Distinct(listeners);
    }

    /// <summary>Programs of "tasklist /fo csv /nh" by process number, without ".exe".</summary>
    private static Dictionary<string, string> Programs(string? tasklist)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Lines(tasklist))
        {
            var fields = line.Split("\",\"");
            if (fields.Length >= 2)
            {
                var name = fields[0].TrimStart('"');
                names[fields[1]] = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
            }
        }

        return names;
    }

    private static GuestListenRead Read(int vmId, string? type, IReadOnlyList<string> block)
    {
        if (type == "absent")
            return new GuestListenRead(vmId, [], GuestListenFailure.Absent);
        if (type == "lxc")
        {
            var text = string.Join('\n', block);
            var listeners = ParseUnix(text);
            return listeners.Count == 0 && block.Any(l => l.StartsWith("exit=", StringComparison.Ordinal))
                ? new GuestListenRead(vmId, [], GuestListenFailure.Unreadable)
                : new GuestListenRead(vmId, listeners) { Probe = GuestProbeParser.Parse(text), Software = SoftwareProbeParser.Parse(text) };
        }

        var all = AgentOutputs(block);
        // Windows: the software PowerShell, third, may be missing or fail without depriving the VM of its services.
        var outputs = type == "windows" && all.Count >= 3 ? all.Take(2).ToList() : all;
        if (outputs.Count == 0 || outputs.Any(o => o.Data is null))
            return new GuestListenRead(vmId, [], Failure(block));
        return type switch
        {
            "linux" => new GuestListenRead(vmId, ParseUnix(outputs[0].Data)) { Probe = GuestProbeParser.Parse(outputs[0].Data), Software = SoftwareProbeParser.Parse(outputs[0].Data) },
            "windows" when outputs.Count >= 2 => new GuestListenRead(vmId, ParseWindows(outputs[0].Data, outputs[1].Data))
            {
                Probe = GuestProbe.Empty with { Connections = GuestProbeParser.ParseWindowsConnections(outputs[0].Data, Programs(outputs[1].Data)) },
                Software = all.Count >= 3 ? SoftwareProbeParser.Parse(all[2].Data) : null,
                SoftwareTimedOut = all.Count >= 3 && all[2].TimedOut
            },
            _ => new GuestListenRead(vmId, [], GuestListenFailure.Unreadable)
        };
    }

    /// <summary>
    ///     Outputs of the "qm guest exec" calls of a block (JSON objects, a lone brace at start and end); null: command failed; timeout
    ///     exceeded: the command had not finished ("exited" at 0).
    /// </summary>
    private static List<(string? Data, bool TimedOut)> AgentOutputs(IReadOnlyList<string> block)
    {
        var outputs = new List<(string?, bool)>();
        List<string>? json = null;
        var text = new List<string>();
        var afterJson = false;
        foreach (var line in block)
        {
            if (line == "{")
                json = [];
            if (json is null)
            {
                // A command that only returned a host error ("qga command … got timeout", "agent is not running") then "exit=N" keeps its place:
                // without it, the next output would be taken for its own (tasklist for netstat, PowerShell for tasklist).
                // The "exit=N" that follows a JSON object is that of this command, already counted.
                if (!line.StartsWith("exit=", StringComparison.Ordinal))
                    text.Add(line);
                else if (!afterJson)
                    outputs.Add((null, text.Exists(t => t.Contains("got timeout", StringComparison.Ordinal))));
                if (line.StartsWith("exit=", StringComparison.Ordinal))
                    text.Clear();
                afterJson = false;
                continue;
            }

            json.Add(line);
            if (line != "}")
                continue;
            try
            {
                using var document = JsonDocument.Parse(string.Join('\n', json));
                var root = document.RootElement;
                // The agent belongs to the VM: a number that is no integer is a failed command, never an error that stops the reading of the others.
                var exit = root.TryGetProperty("exitcode", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) ? number : -1;
                var data = root.TryGetProperty("out-data", out var outData) && outData.ValueKind == JsonValueKind.String ? outData.GetString() : null;
                var unfinished = root.TryGetProperty("exited", out var exited) && exited.ValueKind == JsonValueKind.Number && exited.GetInt32() == 0;
                outputs.Add((exit == 0 || !string.IsNullOrEmpty(data) ? data ?? "" : null, unfinished));
            }
            // Half a character in a text, number that is not whole: written by the VM, unreadable like an invalid JSON.
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                outputs.Add((null, false));
            }

            json = null;
            afterJson = true;
            text.Clear();
        }

        return outputs;
    }

    private static GuestListenFailure Failure(IReadOnlyList<string> block)
    {
        var text = string.Join('\n', block);
        if (text.Contains("has been disabled", StringComparison.OrdinalIgnoreCase) || text.Contains("not allowed", StringComparison.OrdinalIgnoreCase))
            return GuestListenFailure.ExecBlocked;
        return text.Contains("not running", StringComparison.OrdinalIgnoreCase) || text.Contains("No QEMU guest agent", StringComparison.OrdinalIgnoreCase)
            ? GuestListenFailure.NoAgent
            : GuestListenFailure.Unreadable;
    }

    private static IEnumerable<string> Lines(string? text) =>
        (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    /// <summary>"0.0.0.0:22", "[::]:443", "*:80", "127.0.0.53%lo:53": port and address; a loopback listener is ignored.</summary>
    private static void Add(List<GuestListener> listeners, string local, string? process)
    {
        var colon = local.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(local[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            return;
        var address = local[..colon].Trim('[', ']');
        var percent = address.IndexOf('%', StringComparison.Ordinal);
        if (percent >= 0)
            address = address[..percent];
        if (address.StartsWith("127.", StringComparison.Ordinal) || address is "::1" or "localhost" || address.StartsWith("::ffff:127.", StringComparison.Ordinal))
            return;
        listeners.Add(new GuestListener(port, address, string.IsNullOrEmpty(process) ? null : process));
    }

    /// <summary>
    ///     A port once (listened on in IPv4 and IPv6, or on several addresses), with its program if known; by port. The address kept is the
    ///     most open one (all interfaces, then a public address): "exposed" and "open to the whole network" depend on it.
    /// </summary>
    private static IReadOnlyList<GuestListener> Distinct(IEnumerable<GuestListener> listeners) =>
    [
        .. listeners.GroupBy(l => l.Port)
            .Select(g => g.OrderBy(Openness).First() with { Process = g.Select(l => l.Process).FirstOrDefault(p => p is not null) })
            .OrderBy(l => l.Port)
    ];

    /// <summary>0: all interfaces; 1: public address; 2: other (private, IPv6).</summary>
    private static int Openness(GuestListener listener) =>
        GuestServiceRules.ListensEverywhere(listener.Address) ? 0 : GuestServiceRules.PublicAddress([listener.Address]) is not null ? 1 : 2;
}
