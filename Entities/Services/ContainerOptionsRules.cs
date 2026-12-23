using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Options of a container (CT page › Options): swap, DNS server, search domain, IPv6 of net0, features (nesting,
///     keyctl, fuse, NFS) and console type. Reading of the configuration and computation of what changes, tested pure core. "Privileged" is never
///     written (Proxmox sets it at creation). Proxmox reserves for root every feature except nesting (and all of them on a privileged container): those
///     go through the maintenance SSH key ("ct-features"). "NFS" only adds or removes "nfs" in "mount=": the
///     other types (cifs) and unknown options are kept as is.
/// </summary>
public static class ContainerOptionsRules
{
    /// <summary>Highest accepted swap, in MiB (0: none).</summary>
    public const int MaxSwapMb = 4_194_304;

    /// <summary>Swap of a container without a "swap" key: the Proxmox default.</summary>
    public const int DefaultSwapMb = 512;

    /// <summary>Features the dialog offers; "nfs" is the "nfs" type of "mount=".</summary>
    public static readonly IReadOnlyList<string> Features = ["nesting", "keyctl", "fuse", Nfs];

    public const string Nfs = "nfs";

    /// <summary>"features" keys that the maintenance SSH key script ("ct-features") accepts.</summary>
    private static readonly string[] _ScriptFlags = ["nesting", "keyctl", "fuse", "mknod", "force_rw_sys"];

    private static readonly string[] _MountTypes = ["nfs", "cifs"];

    /// <summary>Console types of a container (<c>cmode</c>); "tty": a terminal of the host.</summary>
    public static readonly IReadOnlyList<string> Consoles = ["tty", "console", "shell"];

    /// <summary>Console of a container without a "cmode" key: the Proxmox default.</summary>
    public const string DefaultConsole = "tty";

    public const string IpNone = "none";
    public const string IpDhcp = "dhcp";
    public const string IpAuto = "auto";
    public const string IpStatic = "static";

    /// <summary>Options read from the raw configuration of a container.</summary>
    public static GuestContainerOptions Read(IReadOnlyDictionary<string, string> raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var features = Pairs(raw.GetValueOrDefault("features"));
        var net0 = Pairs(raw.GetValueOrDefault("net0"));
        var ip6 = net0.GetValueOrDefault("ip6");
        return new GuestContainerOptions
        {
            Unprivileged = raw.GetValueOrDefault("unprivileged") == "1",
            SwapMb = int.TryParse(raw.GetValueOrDefault("swap"), NumberStyles.None, CultureInfo.InvariantCulture, out var swap) ? swap : DefaultSwapMb,
            Nameserver = TextRules.NullIfBlank(raw.GetValueOrDefault("nameserver")),
            Searchdomain = TextRules.NullIfBlank(raw.GetValueOrDefault("searchdomain")),
            HasNet0 = raw.ContainsKey("net0"),
            Ip6Mode = ip6 switch { null => IpNone, "dhcp" => IpDhcp, "auto" => IpAuto, "manual" => IpNone, _ => IpStatic },
            Ip6Address = ip6 is not (null or "dhcp" or "auto" or "manual") ? ip6 : null,
            Ip6Gateway = net0.GetValueOrDefault("gw6"),
            Features = [.. Features.Where(f => f == Nfs ? MountTypes(features.GetValueOrDefault("mount")).Contains(Nfs, StringComparer.Ordinal) : features.GetValueOrDefault(f) == "1")],
            MountFeatures = TextRules.NullIfBlank(features.GetValueOrDefault("mount")),
            Console = raw.GetValueOrDefault("cmode") is { Length: > 0 } cmode ? cmode : DefaultConsole
        };
    }

    /// <summary>First error message of the request, or null if it is valid.</summary>
    public static string? Refusal(UpdateContainerOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SwapMb is { } swap and (< 0 or > MaxSwapMb))
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CtSwap, MaxSwapMb);
        if (!string.IsNullOrWhiteSpace(request.Nameserver) && !Servers(request.Nameserver, out _))
            return Messages.Validation_CtNameserver;
        if (!string.IsNullOrWhiteSpace(request.Searchdomain) && !Domains(request.Searchdomain, out _))
            return Messages.Validation_CtSearchdomain;
        if (request.Features.Any(f => !Features.Contains(f, StringComparer.Ordinal)))
            return Messages.Validation_CtFeature;
        if (!string.IsNullOrEmpty(request.Console) && !Consoles.Contains(request.Console, StringComparer.Ordinal))
            return Messages.Validation_CtConsole;
        return Ip6Refusal(request);
    }

    /// <summary>
    ///     NFS requested on an unprivileged container (Proxmox does not mount NFS there): the message, or null. Only a newly ticked NFS box is
    ///     refused: a "mount=nfs" already there does not block saving the rest.
    /// </summary>
    public static string? NfsRefusal(IReadOnlyDictionary<string, string> raw, IEnumerable<string>? wanted)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var current = Read(raw);
        return current.Unprivileged && (wanted ?? []).Contains(Nfs, StringComparer.Ordinal) && !current.Features.Contains(Nfs, StringComparer.Ordinal)
            ? Messages.Container_NfsPrivilegedOnly
            : null;
    }

    private static string? Ip6Refusal(UpdateContainerOptionsRequest request)
    {
        switch (request.Ip6Mode)
        {
            case null or "" or IpNone or IpDhcp or IpAuto:
                return null;
            case IpStatic:
                if (!Cidr6(request.Ip6Address))
                    return Messages.Validation_CtIp6Address;
                return string.IsNullOrWhiteSpace(request.Ip6Gateway) || Address6(request.Ip6Gateway.Trim()) ? null : Messages.Validation_CtIp6Gateway;
            default:
                return Messages.Validation_CtIp6Mode;
        }
    }

    /// <summary>
    ///     Keys to write (value) or remove (null value) to go from the <paramref name="raw" /> configuration to the request; only what
    ///     changes. Empty: nothing to do. Unknown options of "features" and net0 are kept.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> Changes(IReadOnlyDictionary<string, string> raw, UpdateContainerOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(request);
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        var current = Read(raw);
        if (request.SwapMb is { } swap && swap != current.SwapMb)
            changes["swap"] = swap.ToString(CultureInfo.InvariantCulture);
        Text(changes, "nameserver", current.Nameserver, Servers(request.Nameserver, out var servers) ? servers : null);
        Text(changes, "searchdomain", current.Searchdomain, Domains(request.Searchdomain, out var domains) ? domains : null);
        if (!string.IsNullOrEmpty(request.Console) && request.Console != current.Console)
            changes["cmode"] = request.Console;
        var features = FeaturesLine(raw.GetValueOrDefault("features"), request.Features);
        // Compared as sets: the same set in another order is not rewritten (Proxmox refuses "features"
        // on a privileged CT even unchanged).
        if (!SameParts(features, raw.GetValueOrDefault("features")))
            changes["features"] = features;
        if (current.HasNet0 && !SameIp6(current, request) && NetLine(raw["net0"], request) is { } net && net != raw["net0"])
            changes["net0"] = net;
        return changes;
    }

    /// <summary>
    ///     Two "key=value,…" lines that carry the same parts, in any order (empty = none); a feature written "=0" equals
    ///     an absent feature.
    /// </summary>
    public static bool SameParts(string? a, string? b)
    {
        static HashSet<string> Parts(string? line) =>
            (line ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => !p.EndsWith("=0", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        return Parts(a).SetEquals(Parts(b));
    }

    /// <summary>Body of <c>PUT …/config</c> for these changes: the keys to write, and <c>delete</c> for those to remove.</summary>
    public static Dictionary<string, string?> Form(IReadOnlyDictionary<string, string?> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var form = changes.Where(c => c.Value is not null).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        var delete = changes.Where(c => c.Value is null).Select(c => c.Key).Order(StringComparer.Ordinal).ToList();
        if (delete.Count > 0)
            form["delete"] = string.Join(',', delete);
        return form;
    }

    /// <summary>Summary of the changes for the audit and the task ("swap=1024; nameserver=1.1.1.1").</summary>
    public static string Detail(IReadOnlyDictionary<string, string?> changes) =>
        string.Join("; ", changes.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Value is null ? $"{c.Key} retiré" : $"{c.Key}={c.Value}"));

    /// <summary>
    ///     Features an API token cannot change (Proxmox: "changing feature flags (except nesting) is only allowed for root@pam",
    ///     and none on a privileged container): the first one the request changes, or null. Those go through the maintenance SSH key.
    /// </summary>
    public static string? RootOnlyFeature(IReadOnlyDictionary<string, string> raw, IEnumerable<string>? wanted)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var current = Read(raw);
        var chosen = (wanted ?? []).ToHashSet(StringComparer.Ordinal);
        return Features.FirstOrDefault(f => chosen.Contains(f) != current.Features.Contains(f, StringComparer.Ordinal) && (f != "nesting" || !current.Unprivileged));
    }

    /// <summary>The request changes a feature that only root can write: it goes through the maintenance SSH key.</summary>
    public static bool NeedsRoot(IReadOnlyDictionary<string, string> raw, IEnumerable<string>? wanted) => RootOnlyFeature(raw, wanted) is not null;

    /// <summary>
    ///     First "features" option the script cannot write (key other than nesting, keyctl, fuse, mknod, force_rw_sys, mount; value
    ///     other than 0 or 1; "mount" type other than nfs or cifs), or null. Checked before writing through the key, which rewrites the whole line.
    /// </summary>
    public static string? UnknownFeatureOption(IReadOnlyDictionary<string, string> raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        foreach (var (key, value) in Pairs(raw.GetValueOrDefault("features")))
        {
            if (key == "mount")
            {
                var types = MountTypes(value);
                if (types.Length is 0 or > 2 || types.Any(t => !_MountTypes.Contains(t, StringComparer.Ordinal)) || types.Distinct(StringComparer.Ordinal).Count() != types.Length)
                    return key;
            }
            else if (!_ScriptFlags.Contains(key, StringComparer.Ordinal) || value is not ("0" or "1"))
                return key;
        }

        return null;
    }

    /// <summary>
    ///     "features" line: the ticked features at 1, the others removed; "nfs" added to or removed from "mount=" (other types kept, in
    ///     order); unknown options kept; null: none.
    /// </summary>
    public static string? FeaturesLine(string? current, IEnumerable<string>? wanted)
    {
        var chosen = (wanted ?? []).ToHashSet(StringComparer.Ordinal);
        var parts = Features.Where(f => f != Nfs && chosen.Contains(f)).Select(f => $"{f}=1").ToList();
        var mountDone = false;
        foreach (var (key, value) in Pairs(current))
        {
            if (Features.Contains(key, StringComparer.Ordinal))
                continue;
            if (key == "mount")
            {
                mountDone = true;
                if (MountValue(value, chosen.Contains(Nfs)) is { } mount)
                    parts.Add($"mount={mount}");
            }
            else
                parts.Add($"{key}={value}");
        }

        if (!mountDone && chosen.Contains(Nfs))
            parts.Add("mount=nfs");
        return parts.Count == 0 ? null : string.Join(',', parts);
    }

    /// <summary>Value of "mount" with "nfs" set or removed, other types kept; null: no type left.</summary>
    private static string? MountValue(string current, bool nfs)
    {
        var all = MountTypes(current);
        // "nfs" already there and wanted: the Proxmox value is kept as is ("nfs;cifs" does not become "cifs;nfs", which would be a false change).
        if (nfs && all.Contains(Nfs, StringComparer.Ordinal))
            return current;
        var types = all.Where(t => t != Nfs).ToList();
        if (nfs)
            types.Add(Nfs);
        return types.Count == 0 ? null : string.Join(';', types);
    }

    /// <summary>
    ///     Features of a container as text: the active ones, then "mount …" for the mount types that no feature already carries
    ///     ("nfs" is already in the list: never "nfs · mount nfs"). Empty: none.
    /// </summary>
    public static IReadOnlyList<string> FeatureLabels(GuestContainerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var others = MountTypes(options.MountFeatures).Where(t => !options.Features.Contains(t, StringComparer.Ordinal)).ToList();
        return others.Count == 0 ? options.Features : [.. options.Features, $"mount {string.Join(';', others)}"];
    }

    private static string[] MountTypes(string? value) => (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The request says what net0 already carries (mode, address and gateway compared by value, "manual" included): the line is not rewritten.</summary>
    private static bool SameIp6(GuestContainerOptions current, UpdateContainerOptionsRequest request)
    {
        if (request.Ip6Mode != current.Ip6Mode)
            return false;
        return request.Ip6Mode != IpStatic
               || (request.Ip6Address?.Trim() == current.Ip6Address && TextRules.NullIfBlank(request.Ip6Gateway?.Trim()) == TextRules.NullIfBlank(current.Ip6Gateway));
    }

    /// <summary>net0 line with ip6 and gw6 rebuilt according to the request; other options kept in order. null: IPv6 not touched.</summary>
    private static string? NetLine(string current, UpdateContainerOptionsRequest request)
    {
        if (string.IsNullOrEmpty(request.Ip6Mode))
            return null;
        var parts = current.Split(',').Where(p => !p.StartsWith("ip6=", StringComparison.Ordinal) && !p.StartsWith("gw6=", StringComparison.Ordinal)).ToList();
        switch (request.Ip6Mode)
        {
            case IpDhcp or IpAuto:
                parts.Add("ip6=" + request.Ip6Mode);
                break;
            case IpStatic:
                parts.Add("ip6=" + request.Ip6Address!.Trim());
                if (!string.IsNullOrWhiteSpace(request.Ip6Gateway))
                    parts.Add("gw6=" + request.Ip6Gateway.Trim());
                break;
        }

        return string.Join(',', parts);
    }

    private static void Text(Dictionary<string, string?> changes, string key, string? current, string? wanted)
    {
        if (wanted != current)
            changes[key] = wanted;
    }

    /// <summary>DNS servers: one to three IP addresses separated by spaces or commas; returned separated by a space.</summary>
    public static bool Servers(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        var items = value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (items.Length is 0 or > 3 || items.Any(i => !IPAddress.TryParse(i, out _) || !(i.Contains('.', StringComparison.Ordinal) || i.Contains(':', StringComparison.Ordinal)) || i.Contains('%', StringComparison.Ordinal)))
            return false;
        normalized = string.Join(' ', items);
        return true;
    }

    /// <summary>Search domains: DNS names (letters, digits, hyphens, dots) separated by spaces; 253 characters at most.</summary>
    public static bool Domains(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        var items = value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (items.Length == 0 || items.Any(i => i.Length > 253 || !IsDnsName(i)))
            return false;
        normalized = string.Join(' ', items);
        return true;
    }

    private static bool IsDnsName(string name) =>
        name.Split('.').All(label => label.Length is > 0 and <= 63 && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && label[0] != '-' && label[^1] != '-');

    private static bool Address6(string value) => IPAddress.TryParse(value, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 && !value.Contains('%', StringComparison.Ordinal);

    /// <summary>Static IPv6 address in CIDR ("2001:db8::5/64"), prefix from 1 to 128.</summary>
    public static bool Cidr6(string? value)
    {
        var parts = (value ?? "").Trim().Split('/');
        return parts.Length == 2 && Address6(parts[0]) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var length) && length is >= 1 and <= 128;
    }

    private static Dictionary<string, string> Pairs(string? line)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in TextRules.CommaList(line))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
                result[part[..eq]] = part[(eq + 1)..];
        }

        return result;
    }
}
