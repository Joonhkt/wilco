using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Figures summary of a Load report for the AI: text without any real name, and the alias → real name table to read back the reply.</summary>
public sealed record LoadAdviceSummary(string Text, IReadOnlyDictionary<string, string> Aliases);

/// <summary>
///     "Ask the AI" of the Load report (tested pure core): instructions, figures summary of the report (no secret, no token
///     name, no address; the names of datacenters, nodes, VMs and pools are replaced by aliases, restored in the reply), and reading
///     of the reply by axis.
/// </summary>
public static partial class LoadAdviceRules
{
    public const int MaxItemsPerAxis = 4;
    public const int MaxItemLength = 220;
    private const int _MaxListed = 10;

    private static readonly CultureInfo _Inv = CultureInfo.InvariantCulture;

    public static string SystemPrompt =>
        "Tu es un ingénieur d'exploitation Proxmox VE qui relit le rapport de charge d'un cluster pour une équipe informatique française. "
        + "Tu proposes des pistes d'amélioration concrètes, chiffrées d'après le rapport, sans rien inventer : si une donnée manque, tu ne conclus pas. "
        + "Pour chaque axe demandé, 1 à " + MaxItemsPerAxis + " pistes, une par ligne, commençant par « - », 140 caractères au plus, avec le chiffre qui la justifie. "
        + "Format exact, sans introduction ni conclusion : une ligne « ## <Axe> » (Configuration, Cpu, Ram, Storage, Network ou Hardware, tel quel), "
        + "puis ses lignes « - ». Ne répète pas les recommandations déjà calculées : apporte autre chose ou va plus loin. Les noms (dc-1, node-1, vm-1, pool-1) "
        + "sont des alias : reprends-les tels quels. Réponds en français.";

    /// <summary>Requested axes: at least one, without duplicates.</summary>
    public static string? Validate(AiLoadAdviceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Axes.Count == 0 ? Messages.Ai_LoadAdviceAxesMissing : null;
    }

    /// <summary>The message sent: requested axes, then the figures summary.</summary>
    public static string UserPrompt(LoadAdviceSummary summary, IReadOnlyList<LoadRecAxis> axes)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(axes);
        return $"Axes demandés : {string.Join(", ", axes.Distinct().Order())}\n\n{summary.Text}";
    }

    /// <summary>Figures summary of the report and of the already computed recommendations, names replaced by aliases.</summary>
    public static LoadAdviceSummary Summary(LoadReportDto report, IReadOnlyList<LoadRecommendation> recommendations)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(recommendations);
        var names = new Aliases();
        foreach (var dc in report.Datacenters)
            names.Add("dc", dc.DatacenterName);
        var text = new StringBuilder();
        text.Append(_Inv, $"Période : {report.Timeframe}, valeur {report.Cf}");
        if (report.Cf == "MAX")
            text.Append(" (la somme des vCPU des VM est un majorant)");
        text.Append('\n');
        foreach (var dc in report.Datacenters)
            Block(text, dc, names, recommendations.Where(r => r.DatacenterId == dc.DatacenterId).ToList(), report);
        return new LoadAdviceSummary(names.Mask(text.ToString()), names.Reverse());
    }

    private static void Block(StringBuilder text, LoadDatacenterDto dc, Aliases names, IReadOnlyList<LoadRecommendation> recommendations, LoadReportDto report)
    {
        text.Append(_Inv, $"\n[{dc.DatacenterName}]\n");
        if (dc.Error is not null)
        {
            text.Append("Datacenter illisible.\n");
            return;
        }

        text.Append(_Inv, $"VM lues : {dc.GuestsRead} sur {dc.GuestsTotal}. Pas de la RRD : {(dc.StepSeconds is { } step ? step + " s" : "inconnu")}.\n");
        text.Append("Nœuds (cœurs ; vCPU en marche / alloués ; pic de cœurs utilisés par l'hôte ; attente E/S pic ; RAM totale, pic de l'hôte, allouée en marche) :\n");
        foreach (var node in dc.Nodes)
        {
            var name = node.Node ?? "";
            names.Add("node", name);
            var host = dc.Hosts.FirstOrDefault(h => h.Node == name);
            var ram = dc.MemoryNodes.FirstOrDefault(m => m.Node == name);
            var specs = host?.Specs is { } s ? $" ; matériel {LoadReportDisplay.CpuText(s)}, {LoadReportDisplay.RamText(s)}, {LoadReportDisplay.DisksText(s)}" : "";
            text.Append(_Inv,
                $"- {name} : {N(node.Cores)} cœurs ; vCPU {node.AllocatedRunning} / {node.AllocatedAll} ; hôte pic {N(node.HostPeakCores)} ; attente E/S pic {Pct(host?.IowaitPeak)} ; "
                + $"RAM {Gib(ram?.HostTotal)} Gio, pic {Gib(ram?.HostPeak)}, allouée {Gib(ram?.AllocatedRunning)}{specs}\n");
        }

        var saturated = dc.Saturated.Take(_MaxListed).ToList();
        if (saturated.Count > 0)
        {
            text.Append(_Inv, $"VM aux vCPU saturés ({dc.Saturated.Count}, seuil {report.SaturationPercent} %) :\n");
            foreach (var vm in saturated)
            {
                names.Add("vm", vm.Name);
                text.Append(_Inv, $"- {vm.Name} sur {vm.Node}, {vm.VCpus} vCPU, saturée {vm.Share * 100:0} % du temps\n");
            }
        }

        var cpu = dc.CpuGuests.Where(g => g.VCpus >= 2).OrderByDescending(g => g.VCpus - g.PeakCores).Take(_MaxListed).ToList();
        if (cpu.Count > 0)
        {
            text.Append("VM en marche (vCPU ; pic de cœurs utilisés), les plus surdimensionnées :\n");
            foreach (var vm in cpu)
            {
                names.Add("vm", vm.Name);
                text.Append(_Inv, $"- {vm.Name} : {vm.VCpus} vCPU ; pic {vm.PeakCores:0.0}\n");
            }
        }

        var memory = dc.MemoryAboveAllocated.Take(_MaxListed).ToList();
        if (memory.Count > 0)
        {
            text.Append(_Inv, $"VM dont la RAM de la RRD dépasse {report.RamAboveAllocatedPercent} % de l'allouée :\n");
            foreach (var vm in memory)
            {
                names.Add("vm", vm.Name);
                text.Append(_Inv, $"- {vm.Name} : allouée {Gib(vm.Allocated)} Gio, pic {Gib(vm.Peak)} Gio\n");
            }
        }

        Ceph(text, dc.Ceph, names);
        // VMs beyond the lists (a recommendation may name one, "Reduce the vCPUs, for example …"): masked too.
        foreach (var name in dc.CpuGuests.Select(g => g.Name).Concat(dc.Saturated.Select(g => g.Name)).Concat(dc.MemoryAboveAllocated.Select(g => g.Name)))
            names.Add("vm", name);
        if (recommendations.Count > 0)
        {
            text.Append("Recommandations déjà calculées (ne pas les répéter) :\n");
            foreach (var rec in recommendations.Where(r => r.State == LoadRecState.Todo))
                text.Append(_Inv, $"- {rec.Axis} : {rec.Finding} ; {rec.Gesture}\n");
        }
    }

    private static void Ceph(StringBuilder text, LoadCephDto ceph, Aliases names)
    {
        if (!ceph.Installed || ceph.Error is not null)
        {
            text.Append(ceph.Installed ? "Ceph illisible.\n" : "Pas de Ceph.\n");
            return;
        }

        var used = ceph is { RawUsed: > 0, RawTotal: > 0 } ? $"{(double)ceph.RawUsed.Value / ceph.RawTotal.Value * 100:0} %" : "inconnue";
        text.Append(_Inv, $"Ceph (instantané) : santé {ceph.Health ?? "inconnue"}, occupation brute {used}, alerte nearfull à {ceph.NearfullRatio * 100:0} %, "
            + $"lecture {ceph.ReadOpsPerSecond} IOPS, écriture {ceph.WriteOpsPerSecond} IOPS.\n");
        foreach (var host in ceph.Hosts)
        {
            names.Add("node", host.Name);
            text.Append(_Inv, $"- hôte {host.Name} : {host.Osds} OSD, occupé à {(host.Total > 0 ? (double)host.Used / host.Total * 100 : 0):0} %\n");
        }

        foreach (var pool in ceph.Pools)
        {
            names.Add("pool", pool.Name);
            text.Append(_Inv, $"- pool {pool.Name} : {pool.Size} copies, classe {(string.IsNullOrEmpty(pool.DeviceClass) ? "toutes" : pool.DeviceClass)}\n");
        }

        var classes = ceph.Osds.Select(o => o.DeviceClass).Where(c => !string.IsNullOrEmpty(c)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (classes.Count > 0)
            text.Append(_Inv, $"- classes d'OSD : {string.Join(", ", classes)}\n");
        foreach (var osd in ceph.Osds.Where(o => o.CommitLatencyMs is not null).Take(3))
            text.Append(_Inv, $"- {osd.Name} ({osd.Host}) latence de commit {osd.CommitLatencyMs:0.#} ms\n");
    }

    /// <summary>
    ///     Reads the reply: "## Axis" lines then bullets. An axis not requested or unknown is ignored, an axis without bullets too; at most
    ///     <see cref="MaxItemsPerAxis" /> bullets of <see cref="MaxItemLength" /> characters. <paramref name="aliases" />: names restored.
    /// </summary>
    public static IReadOnlyList<AiLoadAdviceSection> Parse(string? answer, IReadOnlyList<LoadRecAxis> axes, IReadOnlyDictionary<string, string>? aliases = null)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return [];
        var wanted = axes.ToHashSet();
        var items = new Dictionary<LoadRecAxis, List<string>>();
        LoadRecAxis? current = null;
        foreach (var raw in answer.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (Header().Match(line) is { Success: true } header)
            {
                current = Enum.TryParse<LoadRecAxis>(header.Groups["axis"].Value, true, out var axis) && wanted.Contains(axis) ? axis : null;
                if (current is { } known)
                    items.TryAdd(known, []);
                continue;
            }

            if (current is { } axisNow && Bullet().Match(line) is { Success: true } bullet && items[axisNow].Count < MaxItemsPerAxis
                && bullet.Groups["text"].Value.Trim() is { Length: > 0 } item)
            {
                items[axisNow].Add(Restore(item.Length > MaxItemLength ? item[..MaxItemLength] : item, aliases));
            }
        }

        return [.. items.Where(i => i.Value.Count > 0).OrderBy(i => i.Key).Select(i => new AiLoadAdviceSection { Axis = i.Key, Items = i.Value })];
    }

    /// <summary>Aliases replaced back by their real name (the longest first: "node-12" before "node-1").</summary>
    public static string Restore(string text, IReadOnlyDictionary<string, string>? aliases)
    {
        if (aliases is null || aliases.Count == 0)
            return text;
        return ReplaceNames(text, aliases);
    }

    internal static Regex NameRegex(string name) => new($"(?<![A-Za-z0-9_.-]){Regex.Escape(name)}(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    ///     Each name of <paramref name="map" /> replaced by its value in a single pass (the longest first): an already replaced text
    ///     is never read again, a name that looks like an alias stays intact.
    /// </summary>
    private static string ReplaceNames(string text, IReadOnlyDictionary<string, string> map)
    {
        if (map.Count == 0)
            return text;
        var names = string.Join('|', map.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape));
        var regex = new Regex($"(?<![A-Za-z0-9_.-])(?:{names})(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return regex.Replace(text, m => map[m.Value]);
    }

    private static string N(double? value) => value is { } v ? v.ToString("0.#", _Inv) : "?";

    private static string Pct(double? fraction) => fraction is { } f ? $"{f * 100:0} %".Replace(',', '.') : "?";

    private static string Gib(double? bytes) => DisplayFormat.Gib(bytes, "?", _Inv);

    [GeneratedRegex(@"^(?:#{1,4}\s*|\*\*)\s*(?<axis>[A-Za-z]+)\s*(?:\*\*)?\s*:?\s*$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Header();

    [GeneratedRegex(@"^(?:[-*•]|\d+[.)])\s+(?<text>.+)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Bullet();

    /// <summary>Aliases per family (dc-1, node-1, vm-1, pool-1): a real name keeps the same alias throughout the summary.</summary>
    private sealed class Aliases
    {
        private readonly Dictionary<string, string> _Real = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _Counts = new(StringComparer.Ordinal);

        public void Add(string kind, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || _Real.ContainsKey(name))
                return;
            _Counts[kind] = _Counts.GetValueOrDefault(kind) + 1;
            _Real[name] = $"{kind}-{_Counts[kind]}";
        }

        public IReadOnlyDictionary<string, string> Reverse() => _Real.ToDictionary(r => r.Value, r => r.Key, StringComparer.Ordinal);

        /// <summary>Each real name replaced by its alias, the longest first.</summary>
        public string Mask(string text)
        {
            return ReplaceNames(text, _Real);
        }
    }
}
