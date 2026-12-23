using System.Globalization;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Proxmox;

/// <summary>Summary of a QEMU / LXC configuration.</summary>
internal sealed record GuestConfig
{
    public string? Name { get; init; }
    public bool Onboot { get; init; }

    /// <summary>Proxmox protection ("protection: 1"): no deletion, no restore over it, as long as it is set.</summary>
    public bool Protected { get; init; }

    /// <summary>The VM has snapshots ("parent" key of the configuration, set as soon as one exists).</summary>
    public bool HasSnapshots { get; init; }
    public string? OsType { get; init; }
    public int Sockets { get; init; } = 1;
    public int Cores { get; init; }

    /// <summary>Active vCPUs ("vcpus", CPU hotplug), null without them: then sockets × cores.</summary>
    public int? Vcpus { get; init; }
    public long MemoryMb { get; init; }
    public string? Bios { get; init; }
    public string? Machine { get; init; }
    public bool? Agent { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<GuestDisk> Disks { get; init; } = [];
    public IReadOnlyList<GuestNetwork> Networks { get; init; } = [];
}

/// <summary>
///     Reading of GET /nodes/{node}/{qemu|lxc}/{vmid}/config. Disks have the form
///     "storage:volume,option=value,size=32G"; interfaces "model=MAC,bridge=vmbr0,tag=10" (QEMU)
///     or "name=eth0,bridge=vmbr0,ip=10.0.0.5/24" (LXC).
/// </summary>
internal static class GuestConfigParser
{
    private static readonly string[] _NicModels = ["virtio", "e1000", "e1000e", "rtl8139", "vmxnet3"];

    public static GuestConfig Parse(GuestType type, IReadOnlyDictionary<string, string> config)
    {
        string? Get(string key) => config.TryGetValue(key, out var value) ? value : null;

        var disks = config
            .Where(kv => ProxmoxValidator.DiskKey(kv.Key) is null)
            .Select(kv => ParseDisk(kv.Key, kv.Value))
            .Where(d => d is not null)
            .Select(d => d!)
            .OrderBy(d => DiskOrder(d.Key))
            .ThenBy(d => d.Key, StringComparer.Ordinal)
            .ToList();

        var networks = config
            .Where(kv => kv.Key.StartsWith("net", StringComparison.Ordinal) && kv.Key.Length > 3 && char.IsDigit(kv.Key[3]))
            .Select(kv => ParseNetwork(type, kv.Key, kv.Value))
            .OrderBy(n => n.Key, StringComparer.Ordinal)
            .ToList();

        return new GuestConfig
        {
            Name = Get(type == GuestType.Lxc ? "hostname" : "name"),
            Onboot = Get("onboot") == "1",
            Protected = Get("protection") == "1",
            HasSnapshots = !string.IsNullOrEmpty(Get("parent")),
            OsType = Get("ostype"),
            Sockets = ParseInt(Get("sockets")) ?? 1,
            // Container without "cores": no limit, all the host's cores (Proxmox default); 0 says so. VM: 1 core by default.
            Cores = ParseInt(Get("cores")) ?? (type == GuestType.Lxc ? 0 : 1),
            // Missing key: the Proxmox default value (512 MiB, VM and container alike), the one the VM really gets.
            Vcpus = type == GuestType.Qemu ? ParseInt(Get("vcpus")) : null,
            MemoryMb = ParseMemory(Get("memory")) ?? 512,
            Bios = Get("bios"),
            Machine = Get("machine"),
            Agent = Get("agent") is { } agent ? GuestAgentRules.IsEnabled(agent) : null,
            Description = Get("description"),
            Tags = SplitTags(Get("tags")),
            Disks = disks,
            Networks = networks
        };
    }

    /// <summary>
    ///     Creation of the VM, read from "meta: creation-qemu=9.0.2,ctime=1729000000" (QEMU VMs created by Proxmox 7 and later); null without
    ///     it (container, older VM).
    /// </summary>
    public static DateTimeOffset? CreatedAt(IReadOnlyDictionary<string, string> raw) =>
        raw.GetValueOrDefault("meta") is { } meta
        && meta.Split(',').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0] == "ctime") is [_, var value]
        && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    public static IReadOnlyList<string> SplitTags(string? tags) =>
        string.IsNullOrWhiteSpace(tags)
            ? []
            : tags.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static GuestDisk? ParseDisk(string key, string value)
    {
        var parts = value.Split(',');
        var volumeSpec = parts[0];
        var options = ParseOptions(parts.Skip(1));

        // "none": empty drive; "cdrom": physical drive; otherwise storage:volume (or absolute path).
        var isCdrom = options.TryGetValue("media", out var media) && media == "cdrom";
        string? storage = null;
        var volume = volumeSpec;
        var colon = volumeSpec.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && !volumeSpec.StartsWith('/'))
        {
            storage = volumeSpec[..colon];
            volume = volumeSpec[(colon + 1)..];
        }

        var isUnused = key.StartsWith("unused", StringComparison.Ordinal);
        var isCloudInit = volume.Contains("cloudinit", StringComparison.OrdinalIgnoreCase);
        var isEfiOrTpm = key.StartsWith("efidisk", StringComparison.Ordinal) || key.StartsWith("tpmstate", StringComparison.Ordinal);
        options.TryGetValue("size", out var size);

        return new GuestDisk
        {
            Key = key,
            Storage = storage,
            Volume = volume,
            Size = size,
            SizeBytes = ParseSize(size),
            IsCdrom = isCdrom,
            IsCloudInit = isCloudInit,
            IsEfiOrTpm = isEfiOrTpm,
            IsUnused = isUnused,
            Movable = storage is not null && !isCdrom && !isCloudInit && !isUnused && volumeSpec != "none",
            Cache = options.GetValueOrDefault("cache"),
            Aio = options.GetValueOrDefault("aio"),
            Discard = options.GetValueOrDefault("discard") is "on" or "ignore",
            Ssd = options.GetValueOrDefault("ssd") == "1",
            IoThread = options.GetValueOrDefault("iothread") == "1",
            BackupOff = !isUnused && !isCdrom && options.GetValueOrDefault("backup") is "0" or "no" or "false" or "off",
            MountPath = key.StartsWith("mp", StringComparison.Ordinal) ? options.GetValueOrDefault("mp") : null,
            ReadOnly = options.GetValueOrDefault("ro") == "1",
            Acl = options.GetValueOrDefault("acl") == "1",
            Quota = options.GetValueOrDefault("quota") == "1",
            MountBackup = options.GetValueOrDefault("backup") is "1" or "yes" or "true" or "on",
            IsBind = key.StartsWith("mp", StringComparison.Ordinal) && volumeSpec.StartsWith('/')
        };
    }

    internal static GuestNetwork ParseNetwork(GuestType type, string key, string value)
    {
        var options = ParseOptions(value.Split(','));
        string? model = null;
        string? mac = null;

        if (type == GuestType.Qemu)
        {
            // The model carries the MAC: virtio=BC:24:11:00:00:01
            foreach (var candidate in _NicModels)
            {
                if (options.TryGetValue(candidate, out var address))
                {
                    model = candidate;
                    mac = address;
                    break;
                }
            }

            // Model outside the list (e1000-82545em, pcnet…): the first option whose value is a MAC.
            if (model is null && value.Split(',')[0].Split('=', 2) is [var firstKey, var firstValue] && NicEditRules.IsMac(firstValue))
                (model, mac) = (firstKey, firstValue);
        }
        else
        {
            model = options.GetValueOrDefault("name");
            mac = options.GetValueOrDefault("hwaddr");
        }

        return new GuestNetwork
        {
            Key = key,
            Model = model,
            Mac = mac,
            Bridge = options.GetValueOrDefault("bridge"),
            VlanTag = ParseInt(options.GetValueOrDefault("tag")),
            Firewall = options.GetValueOrDefault("firewall") == "1",
            RateMbps = double.TryParse(options.GetValueOrDefault("rate"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) && rate > 0 ? Math.Max(1, (int)Math.Round(rate, MidpointRounding.AwayFromZero)) : null,
            Mtu = ParseInt(options.GetValueOrDefault("mtu")),
            LinkDown = NicLinkRules.IsLinkDown(value),
            Ip = options.GetValueOrDefault("ip")
        };
    }

    /// <summary>Proxmox size ("32G", "512M", "4M", "1T") in bytes.</summary>
    internal static long? ParseSize(string? size)
    {
        if (string.IsNullOrWhiteSpace(size))
            return null;

        var unit = size[^1];
        var multiplier = ByteUnits.Binary(unit);
        var number = char.IsDigit(unit) ? size : size[..^1];
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? (long)(value * multiplier) : null;
    }

    private static Dictionary<string, string> ParseOptions(IEnumerable<string> parts)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
                options[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }

        return options;
    }

    private static int DiskOrder(string key) => key switch
    {
        _ when key == "rootfs" => 0,
        _ when key.StartsWith("unused", StringComparison.Ordinal) => 3,
        _ when key.StartsWith("efidisk", StringComparison.Ordinal) || key.StartsWith("tpmstate", StringComparison.Ordinal) => 2,
        _ => 1
    };

    private static int? ParseInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : null;

    /// <summary>Memory in MiB: "2048" or the named form of Proxmox VE 8 and 9 ("current=2048[,max=…]").</summary>
    private static long? ParseMemory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var current = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(p => !p.Contains('=', StringComparison.Ordinal) || p.StartsWith("current=", StringComparison.Ordinal));
        return ParseLong(current?.StartsWith("current=", StringComparison.Ordinal) == true ? current["current=".Length..] : current);
    }

    private static long? ParseLong(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : null;
}
