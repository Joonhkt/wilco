using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Pinned names of physical network cards ("Align names"). "nic-pin carte:nom" records the pinning (refused if the
///     card is missing or if the name is taken), effective when the node comes back from a reboot (<see cref="ApplyNicPins" />): the card changes
///     name, bridges and bonds follow; "nic-pin-check" returns the tool presence and the pinned names; "nic-pin-verify" returns the check
///     before reboot (mismatch can be simulated), "nic-pin-undo" removes the pinning. Stale installer pinning can be simulated
///     (<see cref="StaleInstallerPins" />): "nic-pin-check" reports it, "nic-pin" fixes its MAC, "nic-pin-undo" puts it back.
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<string, Dictionary<string, string>> _NicPins = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes where "nic-pin" fails (code 5, like a tool that wrote nothing).</summary>
    internal HashSet<string> FailNicPinOn { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes where the pinning is not applied at reboot (the card keeps its name).</summary>
    internal HashSet<string> IgnoreNicPinOn { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests and demo: nodes whose check before reboot finds a changed address (rollback expected).</summary>
    internal HashSet<string> BadNicPinVerifyOn { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests and demo: node → name already pinned by the installer on an absent MAC address (cloned node).</summary>
    internal Dictionary<string, string> StaleInstallerPins { get; } = new(StringComparer.Ordinal);

    /// <summary>
    ///     Pinnings taken at reboot (the backup pointer stays on the node, like the real script): "nic-pin-verify"
    ///     read again after the return reports the links read (SDN VLAN carte.140 and its bridge vmbr0v140) under the new name.
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, string>> _NicPinsTaken = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes whose SDN VLAN (carte.140) does not come back after the reboot (interfaces.d/sdn left on the old name).</summary>
    internal HashSet<string> LostVlanAfterPinOn { get; } = new(StringComparer.Ordinal);

    /// <summary>Rollbacks received ("node card:name"), for the tests.</summary>
    internal List<string> NicPinUndone { get; } = [];

    internal FakeShellAnswer? NicPinSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("nic-pin", StringComparison.Ordinal) || Shell(node).Version < 43)
            return null;
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        FakeShellAnswer Refused() => new(2, [$"commande refusée : {command}"]);
        if (parts[0] == "nic-pin-check")
        {
            if (parts.Length > 1)
                return Refused();
            lock (_Lock)
            {
                // The stale pinning (name kept by the installer) stays listed as long as our pinning of the same name is not recorded.
                var stale = StaleInstallerPins.GetValueOrDefault(node) is { } name && _NicPins.GetValueOrDefault(node)?.ContainsValue(name) != true ? name : null;
                return new FakeShellAnswer(0,
                [
                    "tool=1", .. _NicPins.GetValueOrDefault(node)?.Values.Select(v => $"pinned={v}") ?? [],
                    .. stale is null ? Array.Empty<string>() : [$"pinned={stale}", $"stale={stale}"]
                ]);
            }
        }

        if (parts[0] is "nic-pin-verify" or "nic-pin-undo" && parts.Length == 2 && NicPairRegex().Match(parts[1]) is { Success: true } checkedPair)
            return NicPinVerifyOrUndo(node, parts[0], checkedPair.Groups[1].Value, checkedPair.Groups[2].Value);
        if (parts[0] != "nic-pin" || parts.Length != 2 || NicPairRegex().Match(parts[1]) is not { Success: true } pair || pair.Groups[1].Value == pair.Groups[2].Value)
            return Refused();
        var (from, to) = (pair.Groups[1].Value, pair.Groups[2].Value);
        lock (_Lock)
        {
            var network = Network(node);
            if (network.All(i => (string?)i["iface"] != from))
                return new FakeShellAnswer(3, [$"carte {from} introuvable sur {node}"]);
            if (network.Any(i => (string?)i["iface"] == to))
                return new FakeShellAnswer(3, [$"{to} existe déjà sur {node}"]);
            // Backup made before the tool (like the real script): a failure of the tool leaves the means to roll back.
            if (!_NicPins.TryGetValue(node, out var pins))
                _NicPins[node] = pins = new Dictionary<string, string>(StringComparer.Ordinal);
            pins[from] = to;
            if (FailNicPinOn.Contains(node))
                return new FakeShellAnswer(5, [$"backup={BackupDir(from, to)}"]) { Errors = [$"aucun fichier .link ne porte {to} sur {node}"] };
        }

        return new FakeShellAnswer(0,
        [
            $"backup={BackupDir(from, to)}", .. IsStale(node, to) ? [$"stale={LinkFile(to)}"] : Array.Empty<string>(), $"file={LinkFile(to)}",
            "file=/etc/network/interfaces", $"pinned={from}:{to}"
        ]);
    }

    /// <summary>"nic-pin-verify" (read-only, like the real script) and "nic-pin-undo" of a pinning recorded and not yet taken.</summary>
    private FakeShellAnswer NicPinVerifyOrUndo(string node, string command, string from, string to)
    {
        const string mac = "bc:24:11:5e:00:01";
        lock (_Lock)
        {
            var taken = _NicPins.GetValueOrDefault(node)?.GetValueOrDefault(from) != to;
            if (taken && (command != "nic-pin-verify" || _NicPinsTaken.GetValueOrDefault(node)?.GetValueOrDefault(from) != to))
                return new FakeShellAnswer(3, [$"aucune sauvegarde de l'épinglage {from}:{to} sur {node}"]);
            if (command == "nic-pin-undo")
            {
                _NicPins[node].Remove(from);
                NicPinUndone.Add($"{node} {from}:{to}");
                return new FakeShellAnswer(0,
                    ["restored=/etc/network/interfaces", IsStale(node, to) ? $"restored={LinkFile(to)}" : $"removed={LinkFile(to)}", $"undone={from}:{to}"]);
            }

            List<string> lines =
            [
                $"backup={BackupDir(from, to)}", $"mac={mac}",
                .. IsStale(node, to)
                    ? [$"link=fixed {mac} {LinkFile(to)}", "linkold=MACAddress=bc:24:11:0d:8b:de", $"linknew=MACAddress={mac}"]
                    : new[] { $"link=new {mac} {LinkFile(to)}" },
                $"old=iface {from} inet manual", $"new=iface {to} inet manual", $"old=\tbridge-ports {from}", $"new=\tbridge-ports {to}"
            ];
            if (BadNicPinVerifyOn.Contains(node))
                lines.AddRange(["old=\taddress 10.0.0.12/24", "new=\taddress 10.0.0.99/24"]);
            // /etc/network/interfaces.d/sdn (SDN VLAN zone, card hardcoded) renamed; links read: absent under the new name before the
            // reboot, active in their bridge afterwards (except for a simulated lost VLAN).
            var vlan = !taken ? "absent -" : LostVlanAfterPinOn.Contains(node) ? "absent -" : "UP vmbr0v140";
            lines.AddRange([$"ifdold=\tbridge-ports {from}.140 pr_vnet140", $"ifdnew=\tbridge-ports {to}.140 pr_vnet140", "ifdleft=0",
                $"vlan={to}.140 vmbr0v140 {vlan}", "vlan=vmbr0v140 - UP -", "left=0"]);
            return new FakeShellAnswer(0, lines);
        }
    }

    private bool IsStale(string node, string to) => StaleInstallerPins.GetValueOrDefault(node) == to;

    private static string LinkFile(string to) => $"/usr/local/lib/systemd/network/50-pmx-{to}.link";

    private static string BackupDir(string from, string to) => $"/var/lib/wilco-maint/nic-pin/{DateTime.UtcNow:yyyyMMdd-HHmmss}-{from}-{to}";

    /// <summary>Return of the node after a reboot: the pinned cards take their new name, bridges and bonds follow.</summary>
    private void ApplyNicPins(string node)
    {
        if (!_NicPins.Remove(node, out var pins))
            return;
        _NicPinsTaken[node] = pins;
        if (IgnoreNicPinOn.Contains(node))
            return;
        var network = Network(node);
        foreach (var iface in network)
        {
            if (pins.TryGetValue((string)iface["iface"]!, out var renamed))
            {
                iface["iface"] = renamed;
                iface["active"] = 1;
            }

            foreach (var key in new[] { "bridge_ports", "slaves" })
            {
                if (iface.GetValueOrDefault(key) is string ports)
                    iface[key] = string.Join(' ', ports.Split(' ').Select(p => pins.GetValueOrDefault(p, p)));
            }
        }

        _LiveNetwork[node] = network;
    }

    /// <summary>Tests: the card <paramref name="from" /> of the node bears the name <paramref name="to" /> (bridges and bonds follow), without a reboot.</summary>
    internal void RenameCardForTest(string node, string from, string to)
    {
        lock (_Lock)
        {
            _NicPins[node] = new Dictionary<string, string>(StringComparer.Ordinal) { [from] = to };
            ApplyNicPins(node);
        }
    }

    [GeneratedRegex("^([a-z][a-z0-9]{0,14}):([a-z][a-z0-9]{0,14})$")]
    private static partial Regex NicPairRegex();
}
