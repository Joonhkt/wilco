using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Pending config changes (GET …/pending): what counts as a change (a key with <c>pending</c> or <c>delete</c>), nothing
///     for a stopped VM (Proxmox applies everything at startup), labels and "current → at restart" values of the VM page. Pure core.
/// </summary>
public static class PendingConfigRules
{
    private const long Mib = ByteUnits.Mib;

    /// <summary>"agent" option (QEMU agent) of the configuration.</summary>
    public const string AgentKey = "agent";

    /// <summary>Key of the boot order ("order=scsi0;net0").</summary>
    public const string BootKey = "boot";

    // Order of the Resources card: processor, memory, disks, network, then the rest.
    private static readonly string[] _Order = ["sockets", "cores", "vcpus", "cpu", "memory", "balloon"];

    /// <summary>
    ///     A /pending line is a change to apply at the next restart: a pending value that really differs from the current one,
    ///     or the removal of a key that still exists. Do not count ("pending config" that never went away): a value
    ///     identical to the current one (written otherwise: options in another order, uppercase of a MAC address), a removal of a key already
    ///     absent, an empty value on an absent key, and the cloud-init keys (they only go away by regenerating the cloud-init drive:
    ///     a state of its own on the page, <see cref="CloudInitRules.State" />, not a restart).
    /// </summary>
    public static bool IsChange(PendingConfigItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (CloudInitRules.IsCloudInitKey(item.Key))
            return false;
        if (item.Delete)
            return item.Value is not null;
        return item.Pending is not null && !SameValue(item.Value, item.Pending);
    }

    /// <summary>Same value, written identically or with the same options in another order ("bridge=vmbr0,tag=20" = "tag=20,bridge=vmbr0").</summary>
    private static bool SameValue(string? current, string pending)
    {
        if (current is null)
            return pending.Trim().Length == 0;
        var (a, b) = (current.Trim(), pending.Trim());
        if (string.Equals(a, b, StringComparison.Ordinal))
            return true;
        var tokens = new HashSet<string>(a.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
        return tokens.SetEquals(b.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Changes of a VM, in the order of the Resources card; none for a stopped VM (nothing is waiting).</summary>
    public static IReadOnlyList<PendingConfigItem> Changes(IEnumerable<PendingConfigItem> items, bool running)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (!running)
            return [];
        return items.Where(IsChange)
            .OrderBy(i => Rank(i.Key))
            .ThenBy(i => i.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Key accepted for "Keep current" (revert): Proxmox key name (letters, digits, dash, underscore).</summary>
    public static bool IsValidKey(string? key) =>
        !string.IsNullOrEmpty(key) && key.Length <= 32 && char.IsAsciiLetterLower(key[0]) && key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');

    /// <summary>Readable name of a key: "Memory", "CPU type", "QEMU agent", "Carte net1", "Disque scsi1", otherwise the key.</summary>
    public static string Label(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key switch
        {
            "memory" => Messages.PendingConfig_Memory,
            "cpu" => Messages.PendingConfig_CpuType,
            "cores" => Messages.PendingConfig_Cores,
            "sockets" => Messages.PendingConfig_Sockets,
            AgentKey => Messages.PendingConfig_Agent,
            BootKey => Messages.PendingConfig_Boot,
            _ when IsNetwork(key) => string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_Network, key),
            _ when ProxmoxValidator.DiskKey(key) is null => string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_Disk, key),
            _ => key
        };
    }

    /// <summary>
    ///     Readable current value ("8,0 Go", "host", "vmbr1 · VLAN 20"); "—" for an added key, except the QEMU agent (absent:
    ///     disabled).
    /// </summary>
    public static string Before(PendingConfigItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Value is null)
            return item.Key == AgentKey ? Display(AgentKey, "0") : "—";
        return DiskChange(item) is { } disk ? disk.Before : Display(item.Key, item.Value);
    }

    /// <summary>Value at restart: "16,0 Go", "x86-64-v2-AES", "retirée" (card) or "retiré".</summary>
    public static string After(PendingConfigItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Delete)
            return IsNetwork(item.Key) ? Messages.PendingConfig_RemovedFeminine : Messages.PendingConfig_Removed;
        if (item.Pending is null)
            return "—";
        return DiskChange(item) is { } disk ? disk.After : Display(item.Key, item.Pending);
    }

    /// <summary>
    ///     Modified disk (same volume, a value before and after): the storage and size if they change, otherwise only the options that
    ///     change, in words ("pas SSD" → "SSD", "cache par défaut" → "cache writeback"), never the same line twice. Null for
    ///     another change.
    /// </summary>
    private static (string Before, string After)? DiskChange(PendingConfigItem item)
    {
        if (item.Delete || item.Value is null || item.Pending is null || ProxmoxValidator.DiskKey(item.Key) is not null
            || item.Value.Contains("media=cdrom", StringComparison.Ordinal) || item.Pending.Contains("media=cdrom", StringComparison.Ordinal))
            return null;
        var (before, after) = (Options(item.Value), Options(item.Pending));
        var keys = DiskOptionKeys.Concat(before.Keys.Concat(after.Keys).Where(k => k != "size" && !DiskOptionKeys.Contains(k)).Distinct().Order(StringComparer.Ordinal));
        var phrases = keys.Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k)).ToList();
        var (volumeBefore, volumeAfter) = (Display(item.Key, item.Value), Display(item.Key, item.Pending));
        var changedOptions = (Before: string.Join(", ", phrases.Select(k => OptionPhrase(k, before.GetValueOrDefault(k)))),
            After: string.Join(", ", phrases.Select(k => OptionPhrase(k, after.GetValueOrDefault(k)))));
        if (volumeBefore == volumeAfter)
            return phrases.Count == 0 ? null : changedOptions;
        return phrases.Count == 0 ? null : (volumeBefore + " · " + changedOptions.Before, volumeAfter + " · " + changedOptions.After);
    }

    private static readonly string[] DiskOptionKeys = ["ssd", "discard", "cache", "iothread", "aio", "backup"];

    /// <summary>A disk option in words: "SSD", "pas SSD", "cache writeback", "cache par défaut", "hors sauvegarde".</summary>
    private static string OptionPhrase(string key, string? value) => key switch
    {
        "ssd" => value == "1" ? Messages.PendingConfig_DiskSsd : Messages.PendingConfig_DiskNoSsd,
        "discard" => value == "on" ? Messages.PendingConfig_DiskDiscard : Messages.PendingConfig_DiskNoDiscard,
        "iothread" => value == "1" ? Messages.PendingConfig_DiskIoThread : Messages.PendingConfig_DiskNoIoThread,
        "backup" => value == "0" ? Messages.PendingConfig_DiskBackupOff : Messages.PendingConfig_DiskBackupOn,
        "cache" => string.IsNullOrEmpty(value) ? Messages.PendingConfig_DiskCacheDefault : string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_DiskCache, value),
        "aio" => string.IsNullOrEmpty(value) ? Messages.PendingConfig_DiskAioDefault : string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_DiskAio, value),
        _ => string.IsNullOrEmpty(value) ? $"{key} {Messages.PendingConfig_Removed}" : $"{key}={value}"
    };

    /// <summary>Size of a Proxmox disk ("32G", "512M") made readable ("32,0 Go"); the text as is if it is not readable.</summary>
    private static string ReadableSize(string size)
    {
        if (size.Length < 2 || !double.TryParse(size[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !char.IsLetter(size[^1]) || ByteUnits.Binary(size[^1]) <= 1)
            return size;
        return DisplayFormat.Bytes((long)(number * ByteUnits.Binary(size[^1])));
    }

    /// <summary>The boot order in plain words: "net0, scsi0"; "none" if it is empty.</summary>
    private static string BootDisplay(string value)
    {
        var order = BootOrderRules.Order(value);
        return order.Count == 0 ? Messages.PendingConfig_BootNone : string.Join(", ", order);
    }

    /// <summary>Value of a key in plain words: memory in GB, CPU type alone, network card as "bridge · VLAN", disk as "storage · size".</summary>
    public static string Display(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        if (key == "memory" && MemoryMb(value) is { } mb)
            return DisplayFormat.Bytes(mb * Mib);
        if (key == "cpu")
            return CpuTypeRules.TypeOf(value);
        if (key == BootKey)
            return BootDisplay(value);
        if (key == AgentKey)
            return GuestAgentRules.IsEnabled(value) ? Messages.PendingConfig_AgentOn : Messages.PendingConfig_AgentOff;
        if (IsNetwork(key))
        {
            var options = Options(value);
            var bridge = options.GetValueOrDefault("bridge");
            if (!string.IsNullOrEmpty(bridge))
                return options.TryGetValue("tag", out var tag) ? $"{bridge} · VLAN {tag}" : bridge;
        }

        if (ProxmoxValidator.DiskKey(key) is null && !value.Contains("media=cdrom", StringComparison.Ordinal))
        {
            var storage = value.Split(',')[0].Split(':')[0];
            var size = Options(value).GetValueOrDefault("size");
            if (storage.Length > 0)
                return size is null ? storage : $"{storage} · {ReadableSize(size)}";
        }

        return value;
    }

    /// <summary>The change of this key, if there is one.</summary>
    public static PendingConfigItem? Find(IReadOnlyList<PendingConfigItem>? changes, string key) =>
        changes?.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));

    /// <summary>
    ///     QEMU agent at the next start (true: enabled), null if the option is not pending: on a running VM, Proxmox does not plug
    ///     the agent hot, ticking or unticking waits for the restart (removing the option: disabled).
    /// </summary>
    public static bool? PendingAgent(IReadOnlyList<PendingConfigItem>? changes) =>
        Find(changes, AgentKey) is { } change ? !change.Delete && GuestAgentRules.IsEnabled(change.Pending) : null;

    /// <summary>RAM at restart (MiB), null if it does not change.</summary>
    public static long? PendingMemoryMb(IReadOnlyList<PendingConfigItem>? changes) =>
        Find(changes, "memory") is { Delete: false, Pending: { } pending } ? MemoryMb(pending) : null;

    /// <summary>
    ///     Current RAM (MiB): the "current" value of the pending change, like the Restart window; otherwise that of the config (which
    ///     Proxmox already reads with the pending values).
    /// </summary>
    public static long CurrentMemoryMb(IReadOnlyList<PendingConfigItem>? changes, long configMb) =>
        Find(changes, "memory") is { Value: { } value } && MemoryMb(value) is { } mb ? mb : configMb;

    /// <summary>Current vCPU (sockets × cores): the "current" values of the pending changes, otherwise those of the config.</summary>
    public static int CurrentVcpus(IReadOnlyList<PendingConfigItem>? changes, int sockets, int cores)
    {
        int Read(string key, int config) => Find(changes, key) is { Value: { } v } && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : config;
        return Read("sockets", sockets) * Read("cores", cores);
    }

    /// <summary>vCPU at restart (sockets × cores), null if neither one changes.</summary>
    public static int? PendingVcpus(IReadOnlyList<PendingConfigItem>? changes, int sockets, int cores)
    {
        int? Read(string key) => Find(changes, key) is { Delete: false, Pending: { } p } && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        var newSockets = Read("sockets");
        var newCores = Read("cores");
        return newSockets is null && newCores is null ? null : (newSockets ?? sockets) * (newCores ?? cores);
    }

    /// <summary>
    ///     A change in one line, with the values of the Restart window: "Mémoire : 1,0 Go → 2,0 Go", "Agent QEMU : activé",
    ///     "Disque scsi1 : ajouté (local-lvm · 32G)", "Carte net1 : retirée".
    /// </summary>
    public static string Line(PendingConfigItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var value = item.Key == AgentKey ? Display(AgentKey, item.Delete ? "0" : item.Pending ?? "0")
            : item.Delete ? After(item)
            : item.Value is null ? string.Format(CultureInfo.CurrentCulture, IsNetwork(item.Key) ? Messages.PendingConfig_AddedFeminine : Messages.PendingConfig_Added, After(item))
            : $"{Before(item)} → {After(item)}";
        return string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_Line, Label(item.Key), value);
    }

    /// <summary>
    ///     Lines of the tooltip of a VM: the first <paramref name="max" /> changes (setting
    ///     <c>ConfigAttenteSettings.TooltipMax</c>), then "and N more".
    /// </summary>
    public static IReadOnlyList<string> Lines(IReadOnlyList<PendingConfigItem> changes, int max)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return Capped([.. changes.Select(Line)], max);
    }

    /// <summary>Title of the tooltip: "3 changements de config en attente, pour le prochain redémarrage : ".</summary>
    public static string Heading(int count) =>
        string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_Summary, Words.N(count, Messages.PendingConfig_One, Messages.PendingConfig_Many));

    /// <summary>
    ///     Tooltip of the signal (title attribute): the title then one change per line, "Mémoire : 1,0 Go → 2,0 Go", <paramref name="max" />
    ///     at most and "and N more".
    /// </summary>
    public static string Summary(IReadOnlyList<PendingConfigItem> changes, int max)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return string.Join('\n', Lines(changes, max).Prepend(Heading(changes.Count)));
    }

    /// <summary>
    ///     Tooltip of the "Pending config" tile and filter: one change per line, preceded by its VM ("web01 · Mémoire : 1,0 Go →
    ///     2,0 Go"), <paramref name="max" /> at most and "and N more"; empty if no VM has a change.
    /// </summary>
    public static string Overview(IEnumerable<GuestSummary> guests, int max)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return string.Join('\n', Capped([.. guests.Where(g => g.HasPendingConfig)
            .SelectMany(g => g.PendingChanges.Select(c => string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_VmLine, g.Name, Line(c))))], max));
    }

    /// <summary>Memory in MiB: "8192" or the named form of Proxmox VE 8 and 9 ("current=8192[,…]").</summary>
    public static long? MemoryMb(string? value)
    {
        var current = value?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(p => !p.Contains('=', StringComparison.Ordinal) || p.StartsWith("current=", StringComparison.Ordinal));
        var text = current?.StartsWith("current=", StringComparison.Ordinal) == true ? current["current=".Length..] : current;
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var mb) ? mb : null;
    }

    private static IReadOnlyList<string> Capped(IReadOnlyList<string> lines, int max)
    {
        max = Math.Max(1, max);
        return lines.Count <= max
            ? lines
            : [.. lines.Take(max), string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_AndOthers,
                Words.N(lines.Count - max, Messages.PendingConfig_Other, Messages.PendingConfig_Others))];
    }

    private static bool IsNetwork(string key) => key.Length > 3 && key.StartsWith("net", StringComparison.Ordinal) && key[3..].All(char.IsAsciiDigit);

    private static int Rank(string key)
    {
        var index = Array.IndexOf(_Order, key);
        if (index >= 0)
            return index;
        if (ProxmoxValidator.DiskKey(key) is null)
            return _Order.Length;
        return IsNetwork(key) ? _Order.Length + 1 : _Order.Length + 2;
    }

    private static Dictionary<string, string> Options(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.Ordinal);
}
