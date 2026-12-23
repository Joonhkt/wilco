using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Lines added to the VM page of the MCP server (<c>get_guest</c>): CPU, memory, disk details, tags, HA, affinity.
///     Pure core: one "key: value" line per topic, "—" for an absent field, Proxmox default value written when the field is absent, no
///     QEMU-specific field for a container. The existing lines of the page are never touched.
/// </summary>
public static class GuestSheetLines
{
    /// <summary>CPU type when "cpu" is absent from the configuration.</summary>
    public const string DefaultCpuType = "kvm64/x86-64-v2-AES";

    private const string None = "—";
    private const string DefaultCpuUnits = "100";
    private const string DefaultSwapMb = "512";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    /// <summary>The lines in order: "CPU", "Mémoire", "Disques détail", "Tags", "HA détail", "Affinité".</summary>
    public static IReadOnlyList<string> Lines(GuestSheetFacts facts, IEnumerable<string> diskKeys)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(diskKeys);
        return [Cpu(facts), Memory(facts), Disks(facts, diskKeys), Tags(facts), Ha(facts), Affinity(facts)];
    }

    /// <summary>"CPU : type host, numa 0, cpulimit —, cpuunits 100" (container: cpulimit and cpuunits only).</summary>
    public static string Cpu(GuestSheetFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var limit = Value(facts, "cpulimit");
        var units = Value(facts, "cpuunits", DefaultCpuUnits);
        if (facts.IsLxc)
            return string.Format(C, Messages.Mcp_Facts_Cpu, string.Format(C, Messages.Mcp_Facts_CpuLxc, limit, units));
        var cpu = Value(facts, "cpu");
        var type = cpu == None ? string.Format(C, Messages.Mcp_Facts_CpuDefault, DefaultCpuType) : CpuType(cpu);
        return string.Format(C, Messages.Mcp_Facts_Cpu, string.Format(C, Messages.Mcp_Facts_CpuQemu, type, Value(facts, "numa", "0"), limit, units));
    }

    /// <summary>"Mémoire : balloon actif, min 2048 Mio"; 0: "balloon désactivé"; absent: "balloon actif, min = memory" (container: swap).</summary>
    public static string Memory(GuestSheetFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.IsLxc)
            return string.Format(C, Messages.Mcp_Facts_Memory, string.Format(C, Messages.Mcp_Facts_Swap, Value(facts, "swap", DefaultSwapMb)));
        var balloon = Value(facts, "balloon");
        var text = balloon == None ? Messages.Mcp_Facts_BalloonDefault
            : balloon == "0" ? Messages.Mcp_Facts_BalloonOff
            : string.Format(C, Messages.Mcp_Facts_BalloonOn, balloon);
        return string.Format(C, Messages.Mcp_Facts_Memory, text);
    }

    /// <summary>
    ///     "Disques détail : scsi0 cache=none iothread=1 aio=io_uring discard=on ssd=1 ; efidisk0 efitype=4m pre-enrolled-keys=1 ; tpmstate0
    ///     version=v2.0": options written, Proxmox default otherwise.
    /// </summary>
    public static string Disks(GuestSheetFacts facts, IEnumerable<string> diskKeys)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(diskKeys);
        var items = diskKeys.Select(key => Disk(facts, key)).ToList();
        return string.Format(C, Messages.Mcp_Facts_Disks, items.Count == 0 ? None : string.Join(Words.Semicolon, items));
    }

    /// <summary>"Tags : prod;web" as written by Proxmox.</summary>
    public static string Tags(GuestSheetFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return string.Format(C, Messages.Mcp_Facts_Tags, Value(facts, "tags"));
    }

    /// <summary>
    ///     "HA détail : started, règle ha-rule-1, max_restart 1, max_relocate 1"; "non géré" without an HA resource, "illisible" if it could
    ///     not be read. Group (PVE 8) or node rule (PVE 9); limits not set: the Proxmox default (1).
    /// </summary>
    public static string Ha(GuestSheetFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.HaReadable)
            return string.Format(C, Messages.Mcp_Facts_Ha, Messages.Mcp_Facts_Unreadable);
        if (facts.Ha is not { } ha)
            return string.Format(C, Messages.Mcp_Facts_Ha, Messages.Mcp_Facts_HaUnmanaged);
        var rules = Citing(facts).Where(r => r.Type == "node-affinity").Select(r => r.Name).ToList();
        var placement = ha.Group is { Length: > 0 } group ? string.Format(C, Messages.Mcp_Facts_HaGroup, group)
            : rules.Count > 0 ? string.Format(C, Messages.Mcp_Facts_HaRule, string.Join(", ", rules))
            : string.Format(C, Messages.Mcp_Facts_HaGroup, None);
        return string.Format(C, Messages.Mcp_Facts_Ha, string.Join(", ", ha.State is { Length: > 0 } state ? state : None, placement,
            $"max_restart {Number(ha.MaxRestart, 1)}", $"max_relocate {Number(ha.MaxRelocate, 1)}"));
    }

    /// <summary>
    ///     "Affinité : node-affinity "regle-x" (pve-node-11:2, pve-node-12:1, strict 0) ; resource-affinity "regle-y" (positive : vm:104, vm:105)":
    ///     the rules that mention the VM; "—" without a rule, "illisible" if they could not be read.
    /// </summary>
    public static string Affinity(GuestSheetFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Rules is null)
            return string.Format(C, Messages.Mcp_Facts_Affinity, Messages.Mcp_Facts_Unreadable);
        var items = Citing(facts).Select(Rule).ToList();
        return string.Format(C, Messages.Mcp_Facts_Affinity, items.Count == 0 ? None : string.Join(Words.Semicolon, items));
    }

    private static string Rule(GuestHaRuleFact rule)
    {
        var type = rule.Type is { Length: > 0 } t ? t : None;
        var detail = rule.Type == "resource-affinity"
            ? $"{(rule.Affinity is { Length: > 0 } a ? a : None)} : {string.Join(", ", Split(rule.Resources))}"
            : string.Join(", ", [.. Split(rule.Nodes), $"strict {Number(rule.Strict, 0)}"]);
        return $"{type} \"{rule.Name}\" ({detail}){(rule.Disabled ? Messages.Mcp_Facts_RuleDisabled : "")}";
    }

    private static IEnumerable<GuestHaRuleFact> Citing(GuestSheetFacts facts) =>
        (facts.Rules ?? []).Where(r => Split(r.Resources).Contains(facts.Sid, StringComparer.Ordinal));

    private static List<string> Split(string? list) =>
        [.. TextRules.CommaList(list)];

    private static string Number(int? value, int fallback) => (value ?? fallback).ToString(CultureInfo.InvariantCulture);

    private static string Value(GuestSheetFacts facts, string key, string fallback = None) =>
        facts.Config.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;

    /// <summary>"host", "cputype=host,flags=+aes" or "x86-64-v2-AES,flags=…": the type alone.</summary>
    private static string CpuType(string raw)
    {
        var first = raw.Split(',', 2)[0].Trim();
        return first.StartsWith("cputype=", StringComparison.Ordinal) ? first["cputype=".Length..] : first;
    }

    private static string Disk(GuestSheetFacts facts, string key)
    {
        var options = Options(Value(facts, key, ""));
        string Option(string name, string fallback) => options.TryGetValue(name, out var value) && value.Length > 0 ? value : fallback;

        if (facts.IsLxc)
            return $"{key} ro={Option("ro", "0")} mountoptions={Option("mountoptions", None)}";
        if (key.StartsWith("efidisk", StringComparison.Ordinal))
            return $"{key} efitype={Option("efitype", "2m")} pre-enrolled-keys={Option("pre-enrolled-keys", "0")}";
        if (key.StartsWith("tpmstate", StringComparison.Ordinal))
            return $"{key} version={Option("version", "v1.2")}";
        return $"{key} cache={Option("cache", "none")} iothread={Option("iothread", "0")} aio={Option("aio", "io_uring")} " +
               $"discard={Option("discard", "ignore")} ssd={Option("ssd", "0")}";
    }

    /// <summary>Options of a disk ("stockage:volume,cache=none,iothread=1"): name → value, the volume (first element) left aside.</summary>
    private static Dictionary<string, string> Options(string value)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in value.Split(',').Skip(1))
        {
            var at = part.IndexOf('=', StringComparison.Ordinal);
            if (at > 0)
                map[part[..at].Trim()] = part[(at + 1)..].Trim();
        }

        return map;
    }
}
