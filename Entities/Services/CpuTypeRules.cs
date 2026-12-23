using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     CPU type of a VM (pure core): the best one common to all hosts of the cluster, so that the VM can migrate anywhere. Rule: a
///     named model if all hosts are of the same server family (EPYC, Xeon Scalable), the oldest generation of the cluster,
///     checked against the flags of each host; otherwise the highest x86-64 level they all have (v4: AVX-512, v3: AVX2, BMI, FMA, v2-AES);
///     never "host" (manual choice only). Each type must also be accepted by each node (capabilities/qemu/cpu).
/// </summary>
public static partial class CpuTypeRules
{
    /// <summary>Type the Proxmox interface sets by default (and the application as long as a host is not read).</summary>
    public const string Default = "x86-64-v2-AES";

    /// <summary>The host processor as is: the fastest, but the VM no longer migrates to a different host.</summary>
    public const string Host = "host";

    /// <summary>Proxmox type when the configuration says nothing.</summary>
    public const string ProxmoxDefault = "kvm64";

    private static readonly string[] _V2 = ["cx16", "lahf_lm", "popcnt", "pni", "sse4_1", "sse4_2", "ssse3"];
    private static readonly string[] _V2Aes = [.. _V2, "aes"];
    private static readonly string[] _V3 = [.. _V2Aes, "avx", "avx2", "bmi1", "bmi2", "f16c", "fma", "abm", "movbe", "xsave"];
    private static readonly string[] _V4 = [.. _V3, "avx512f", "avx512bw", "avx512cd", "avx512dq", "avx512vl"];

    /// <summary>x86-64 levels, best to worst, with the /proc/cpuinfo flags they require.</summary>
    private static readonly CpuModel[] _Levels =
    [
        new("x86-64-v4", null, 0, 40, _V4),
        new("x86-64-v3", null, 0, 30, _V3),
        new(Default, null, 0, 25, _V2Aes),
        new("x86-64-v2", null, 0, 20, _V2),
        new(ProxmoxDefault, null, 0, 0, [])
    ];

    private static readonly string[] _Rome = [.. _V3, "sha_ni", "xsaves", "clzero", "clwb", "wbnoinvd", "rdpid", "umip"];
    private static readonly string[] _Milan = [.. _Rome, "pku", "invpcid", "vaes", "vpclmulqdq", "fsrm"];

    private static readonly string[] _Genoa =
        [.. _Milan, .. _V4[_V3.Length..], "avx512ifma", "avx512vbmi", "avx512_vbmi2", "avx512_vnni", "avx512_bf16", "gfni", "avx512_bitalg", "avx512_vpopcntdq"];

    private static readonly string[] _Skylake = [.. _V4, "clwb", "pku"];
    private static readonly string[] _Cascade = [.. _Skylake, "avx512_vnni"];
    private static readonly string[] _Icelake = [.. _Cascade, "avx512vbmi", "avx512_vbmi2", "gfni", "vaes", "vpclmulqdq", "avx512_bitalg", "avx512_vpopcntdq"];
    private static readonly string[] _Tsx = ["hle", "rtm"];
    private static readonly string[] _Sapphire = [.. _Icelake, .. _Tsx, "avx512_bf16", "avx512_fp16", "amx_tile", "amx_bf16", "amx_int8", "serialize"];

    /// <summary>
    ///     Named models by family and generation (EPYC: last digit of the number, 7313P → 3; Xeon Scalable: second digit, Gold 6338
    ///     → 3), best first; the variant with TSX comes before the one without.
    /// </summary>
    private static readonly CpuModel[] _Named =
    [
        new("EPYC-Turin", Vendor.Amd, 5, 45, [.. _Genoa, "avx_vnni", "movdiri", "movdir64b", "avx512_vp2intersect"]),
        new("EPYC-Genoa", Vendor.Amd, 4, 44, _Genoa),
        new("EPYC-Milan", Vendor.Amd, 3, 33, _Milan),
        new("EPYC-Rome", Vendor.Amd, 2, 32, _Rome),
        new("EPYC", Vendor.Amd, 1, 31, [.. _V3, "sha_ni", "xsaves", "clzero"]),
        new("GraniteRapids", Vendor.Intel, 6, 46, [.. _Sapphire, "amx_fp16", "prefetchiti"]),
        new("SapphireRapids", Vendor.Intel, 4, 45, _Sapphire),
        new("Icelake-Server", Vendor.Intel, 3, 44, [.. _Icelake, .. _Tsx]),
        new("Icelake-Server-noTSX", Vendor.Intel, 3, 44, _Icelake),
        new("Cascadelake-Server", Vendor.Intel, 2, 43, [.. _Cascade, .. _Tsx]),
        new("Cascadelake-Server-noTSX", Vendor.Intel, 2, 43, _Cascade),
        new("Skylake-Server", Vendor.Intel, 1, 42, [.. _Skylake, .. _Tsx]),
        new("Skylake-Server-noTSX-IBRS", Vendor.Intel, 1, 42, _Skylake)
    ];

    /// <summary>
    ///     Best type common to the hosts, and those that work on all of them (best first, custom "custom-" models accepted by
    ///     all at the end). An unreadable host: <see cref="Default" /> kept (we do not know what it accepts).
    /// </summary>
    public static CpuChoiceDto Choose(IReadOnlyList<CpuHostFacts> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        var read = hosts.Where(h => !string.IsNullOrWhiteSpace(h.Flags)).ToList();
        if (read.Count == 0)
            return new CpuChoiceDto { Best = Default, Hosts = hosts.Count, Unread = hosts.Count > 0 ? hosts[0].Node : null, Choices = [Default] };

        var common = read.Select(h => Flags(h.Flags)).Aggregate((a, b) => [.. a.Intersect(b, StringComparer.Ordinal)]);
        var named = Named(read, common).ToList();
        var levels = _Levels.Where(l => Fits(l, read, common)).Select(l => l.Name).ToList();
        var custom = read.Select(h => (IEnumerable<string>)(h.Types ?? []))
            .Aggregate((a, b) => a.Intersect(b, StringComparer.Ordinal))
            .Where(t => t.StartsWith("custom-", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        // Unreadable host: nothing above the default type, it might not have it.
        var unread = hosts.FirstOrDefault(h => string.IsNullOrWhiteSpace(h.Flags))?.Node;
        if (unread is not null)
            return new CpuChoiceDto { Best = Default, Hosts = hosts.Count, Unread = unread, Choices = [Default, .. levels.SkipWhile(l => l != Default).Skip(1)] };
        var best = named.FirstOrDefault() ?? levels.FirstOrDefault() ?? Default;
        return new CpuChoiceDto
        {
            Best = best, Hosts = hosts.Count, Choices = [.. new[] { best }.Concat(named).Concat(levels).Concat(custom).Distinct(StringComparer.Ordinal)]
        };
    }

    /// <summary>
    ///     Type from the configuration of a VM ("cpu: x86-64-v2-AES,flags=+aes" or "cputype=host,hidden=1"); without "cpu", the
    ///     Proxmox one (kvm64).
    /// </summary>
    public static string TypeOf(string? cpu)
    {
        var first = cpu?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(p => !p.Contains('=', StringComparison.Ordinal) || p.StartsWith("cputype=", StringComparison.Ordinal));
        return string.IsNullOrEmpty(first) ? ProxmoxDefault : first.StartsWith("cputype=", StringComparison.Ordinal) ? first["cputype=".Length..] : first;
    }

    /// <summary>"cpu" value with another type: its other options (flags, hidden…) kept in place.</summary>
    public static string WithType(string? cpu, string type)
    {
        var parts = TextRules.CommaList(cpu).ToList();
        var index = parts.FindIndex(p => !p.Contains('=', StringComparison.Ordinal) || p.StartsWith("cputype=", StringComparison.Ordinal));
        if (index >= 0)
            parts[index] = type;
        else
            parts.Insert(0, type);
        return string.Join(',', parts);
    }

    /// <summary>
    ///     The best common type, if it is better than the VM type; null otherwise, and for "host", an unknown or custom model (a
    ///     manual choice, never contradicted).
    /// </summary>
    public static string? Better(string current, string best) =>
        Score(current) is { } now && Score(best) is { } wanted && wanted > now ? best : null;

    /// <summary>"host": the VM no longer migrates to a different host.</summary>
    public static bool IsHost(string? type) => string.Equals(type, Host, StringComparison.Ordinal);

    /// <summary>
    ///     Live migration of a VM of type "host" to a node with a processor of another model: it crashes or freezes on arrival and
    ///     Proxmox does not say so. False if the VM is stopped, of another type, or if one of the two models is unknown.
    /// </summary>
    public static bool HostModelDiffers(string? vmCpuType, bool running, string? sourceModel, string? targetModel) =>
        running && IsHost(vmCpuType) && !string.IsNullOrWhiteSpace(sourceModel) && !string.IsNullOrWhiteSpace(targetModel)
        && !string.Equals(sourceModel.Trim(), targetModel.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Windows can only enable VBS (Memory integrity) if the VM has nested virtualization, hence "host"; any other type
    ///     rules it out (VBS = change the CPU type of the VM).
    /// </summary>
    public static bool AllowsVbs(string? type) => IsHost(type);

    /// <summary>Rank of a known type (higher: better); null for host, a custom or unknown model.</summary>
    private static int? Score(string type) => type == "qemu64" ? 0 : _Levels.Concat(_Named).FirstOrDefault(m => m.Name == type)?.Score;

    /// <summary>Named models of the common family, the oldest generation of the cluster and below, checked host by host.</summary>
    private static IEnumerable<string> Named(IReadOnlyList<CpuHostFacts> hosts, IReadOnlySet<string> common)
    {
        var families = hosts.Select(h => Family(h.Model)).ToList();
        if (families.Any(f => f is null) || families.Select(f => f!.Value.Vendor).Distinct().Count() != 1)
            return [];
        var vendor = families[0]!.Value.Vendor;
        var generation = families.Min(f => f!.Value.Generation);
        return _Named.Where(m => m.Vendor == vendor && m.Generation <= generation && Fits(m, hosts, common)).Select(m => m.Name);
    }

    /// <summary>Flags present on all hosts, and type accepted by each node (unreadable: x86-64 levels only, present since Proxmox 8).</summary>
    private static bool Fits(CpuModel model, IReadOnlyList<CpuHostFacts> hosts, IReadOnlySet<string> common) =>
        model.Flags.All(common.Contains) && hosts.All(h => h.Types?.Contains(model.Name, StringComparer.Ordinal) ?? model.Vendor is null);

    /// <summary>Server family of a processor model ("AMD EPYC 7313P 16-Core Processor": AMD, 3); null: other.</summary>
    private static (Vendor Vendor, int Generation)? Family(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        if (EpycRegex().Match(model) is { Success: true } epyc)
            return (Vendor.Amd, epyc.Groups[1].Value[0] - '0');
        if (XeonScalableRegex().Match(model) is { Success: true } xeon)
            return (Vendor.Intel, Math.Min(4, xeon.Groups[1].Value[0] - '0'));
        return XeonSixRegex().IsMatch(model) ? (Vendor.Intel, 6) : null;
    }

    private static HashSet<string> Flags(string? flags) =>
        (flags ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>EPYC 7313P, 9354P, 4344P: the last digit is the generation (1 Naples … 5 Turin).</summary>
    [GeneratedRegex(@"\bEPYC\s+\d{3}([1-5])[A-Z]*\b", RegexOptions.CultureInvariant)]
    private static partial Regex EpycRegex();

    /// <summary>Xeon Gold 6338, Silver 4314: the second digit is the generation (1 Skylake … 5 Emerald Rapids, like Sapphire Rapids).</summary>
    [GeneratedRegex(@"\b(?:Bronze|Silver|Gold|Platinum)\s+\d([1-5])\d{2}[A-Z]*\b", RegexOptions.CultureInvariant)]
    private static partial Regex XeonScalableRegex();

    /// <summary>Xeon 6 with P-cores (6980P, Granite Rapids); E-cores (6780E) have no AVX-512.</summary>
    [GeneratedRegex(@"\bXeon\(R\)\s+6\d{3}P\b", RegexOptions.CultureInvariant)]
    private static partial Regex XeonSixRegex();

    private enum Vendor
    {
        Amd,
        Intel
    }

    /// <summary>Known CPU type: Proxmox name, family (null: x86-64 level), generation, rank, required /proc/cpuinfo flags.</summary>
    private sealed record CpuModel(string Name, Vendor? Vendor, int Generation, int Score, string[] Flags);
}
