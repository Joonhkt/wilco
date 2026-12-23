using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Labels of "New VM": ISO groups and details, VNets, nodes on hover, CPU type and its choices.</summary>
public static class NewVmLabelRules
{
    /// <summary>Name of the ISO group in the list: Linux, Windows, Others.</summary>
    public static string IsoGroupName(IsoKind kind) => kind switch
    {
        IsoKind.Linux => "Linux",
        IsoKind.Windows => "Windows",
        _ => T("Autres")
    };

    /// <summary>Size and age of an ISO in the list: "650 MB · 12 days ago".</summary>
    public static string IsoMeta(NewVmIsoDto iso, DateTimeOffset now) =>
        iso.CTime > 0 ? $"{DisplayFormat.Bytes(iso.Size)} · {IsoNames.Age(DateTimeOffset.FromUnixTimeSeconds(iso.CTime), now)}" : DisplayFormat.Bytes(iso.Size);

    /// <summary>"v1253 · dmz · VLAN 253 · 198.51.100.x".</summary>
    public static string VnetLabel(NewVmVnetDto vnet) => VnetLabel(vnet.Name, vnet.Alias, vnet.Tag, vnet.Prefix);

    /// <summary>Without <paramref name="prefix" />: VNet without a known network (greyed out).</summary>
    public static string VnetLabel(string name, string? alias, int? tag, string? prefix) =>
        string.Join(" · ", new[]
        {
            name, alias is { } shown && shown != name ? shown : null,
            tag is { } vlan ? $"VLAN {vlan.ToString(CultureInfo.InvariantCulture)}" : null, prefix is null ? null : $"{prefix}.x"
        }.OfType<string>());

    /// <summary>On hover over a node: free RAM, allocated vCPUs over physical cores (unknown cores, limited account: free RAM only).</summary>
    public static string NodeTitle(NewVmNodeDto node)
    {
        var free = DisplayFormat.Bytes(node.MemTotal > 0 ? Math.Max(0, node.MemTotal - node.MemUsed) : node.MemFree);
        return node.Cores > 0 ? T("{0} de RAM libres · {1} vCPU attribués pour {2} cœurs", free, node.AllocatedCores, node.Cores) : T("{0} de RAM libres", free);
    }

    /// <summary>"CPU: x86-64-v3, the best common to the 3 hosts" (hosts not counted, limited account: "the best available"); chosen in "Advanced", or unreadable host: the default type.</summary>
    public static string CpuText(string? chosenType, CpuChoiceDto cpu) => chosenType is { } chosen ? T("CPU : {0}, choisi à la main", chosen)
        : cpu.Unread is { } unread ? T("CPU : {0}, d'office ({1} non lu)", cpu.Best, unread)
        : cpu.Hosts == 0 ? T("CPU : {0}, le meilleur disponible", cpu.Best)
        : cpu.Hosts == 1 ? T("CPU : {0}, le meilleur pour le nœud", cpu.Best)
        : T("CPU : {0}, le meilleur commun aux {1} nœuds", cpu.Best, cpu.Hosts);

    /// <summary>Types that work on all hosts, the best first, then "host" with its warning.</summary>
    public static List<SelectOption<string>> CpuOptions(CpuChoiceDto cpu) =>
    [
        .. cpu.Choices.Select(c => new SelectOption<string>(c, c) { Hint = c == cpu.Best ? T("conseillé") : null }),
        new(CpuTypeRules.Host, CpuTypeRules.Host) { Hint = cpu.Hosts != 1 ? T("bloque la migration vers un nœud différent") : T("le processeur du nœud") }
    ];
}
