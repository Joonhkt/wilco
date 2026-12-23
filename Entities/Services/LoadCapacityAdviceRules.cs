using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Ask the AI" of a capacity tile (tested pure core): instructions centered on capacity (shortage, when, what to do,
///     never health), figures summary of one axis for a cluster (node names replaced by aliases, restored in the reply) and reading
///     of the reply.
/// </summary>
public static class LoadCapacityAdviceRules
{
    public const int MaxItems = 4;
    public const int MaxItemLength = 220;

    private static readonly CultureInfo _Inv = CultureInfo.InvariantCulture;

    public static string SystemPrompt =>
        "Tu es un ingénieur capacity planning Proxmox VE qui relit les chiffres d'UN axe de capacité (CPU, RAM, stockage ou attente E/S) d'un cluster, "
        + "pour une équipe informatique française. Tu parles uniquement de capacité : ce qui manque, à quelle échéance, quoi faire "
        + "(ajouter, rééquilibrer, réduire, acheter). Tu ne parles ni de santé ni d'état de forme. Tu t'appuies sur les chiffres fournis, sans rien inventer : "
        + "si une donnée manque (« inconnu »), tu le dis au lieu de conclure. Réponds par " + MaxItems + " lignes au plus, une par ligne, commençant par « - », "
        + "140 caractères au plus, chiffrées, sans titre, sans introduction ni conclusion. Les noms (node-1…) sont des alias : reprends-les tels quels. Réponds en français.";

    public static string? Validate(AiCapacityAdviceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return string.IsNullOrWhiteSpace(request.Datacenter) || !Enum.IsDefined(request.Axis) ? Messages.Ai_CapacityAdviceInvalid : null;
    }

    /// <summary>The message sent: the requested axis, then the figures summary.</summary>
    public static string UserPrompt(LoadAdviceSummary summary, LoadAxis axis)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return $"Axe demandé : {AxisName(axis)}\n\n{summary.Text}";
    }

    public static string AxisName(LoadAxis axis) => axis switch
    {
        LoadAxis.Cpu => "CPU (threads)",
        LoadAxis.Ram => "RAM",
        LoadAxis.Storage => "Stockage",
        _ => "Attente E/S (IOwait, en % du temps CPU)"
    };

    /// <summary>
    ///     Summary of the axis for a cluster: fill (average, p95, peak), verdict, projection, shortage, rows of hosts, "If a node goes down"
    ///     (CPU and RAM) and limiting factors of the axis.
    /// </summary>
    public static LoadAdviceSummary Summary(LoadReportDto report, LoadDatacenterDto dc, LoadCapacityDto capacity, LoadAxis axis)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(capacity);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        string Node(string name)
        {
            if (!aliases.TryGetValue(name, out var alias))
                aliases[name] = alias = $"node-{aliases.Count + 1}";
            return alias;
        }

        foreach (var name in capacity.Hosts.Select(h => h.Node).Concat(dc.Nodes.Select(n => n.Node ?? "")).Where(n => n.Length > 0))
            Node(name);
        var text = new StringBuilder();
        var th = capacity.Thresholds;
        text.Append(_Inv, $"Période : {report.Timeframe}, valeur {report.Cf}");
        text.Append(report.Cf == "MAX" ? " (les pics sont des majorants)\n" : "\n");
        text.Append(_Inv, $"Seuil de manque de l'axe : {LoadCapacityTopDisplay.Threshold(axis, th)} % ; remplissage visé : {th.TargetPercent} % ; fenêtre de tendance : {th.TrendDays} jours.\n");
        if (capacity.Axes.FirstOrDefault(a => a.Axis == axis) is not { } fill)
        {
            text.Append("Axe inconnu : aucune mesure.\n");
            return new LoadAdviceSummary(text.ToString(), new Dictionary<string, string>());
        }

        text.Append("Cluster :\n").Append(FillLine(fill, axis)).Append('\n');
        var hosts = capacity.Hosts.Select(h => (Name: h.Node, Fill: h.Axes.FirstOrDefault(a => a.Axis == axis))).Where(h => h.Fill is not null).ToList();
        if (hosts.Count > 0)
        {
            text.Append("Hôtes :\n");
            foreach (var (name, hostFill) in hosts)
                text.Append("- ").Append(Node(name)).Append(" : ").Append(FillLine(hostFill!, axis)).Append('\n');
        }

        if (capacity.N1 is { } n1 && axis is LoadAxis.Cpu or LoadAxis.Ram)
        {
            text.Append(_Inv, $"Si un nœud tombe (retrait de {Node(n1.Node)}) : ").Append(n1.Fits ? "tout tient. " : "ne tient pas. ");
            text.Append(axis == LoadAxis.Cpu
                ? $"CPU : {N(n1.CpuUsedP95)} threads utilisés au p95 pour {N(n1.ThreadsLeft)} restants ({Pct(n1.CpuPercent)}), manque {N(n1.CpuMissing)} threads.\n"
                : $"RAM : {Gib(n1.RamAllocatedRunning)} Gio utilisés par les VM en marche pour {Gib(n1.RamLeft)} Gio restants ({Pct(n1.RamPercent)}), manque {Gib(n1.RamMissing)} Gio.\n");
        }

        var limits = capacity.Limits.Where(l => Relevant(l.Kind, axis)).Take(5).ToList();
        if (limits.Count > 0)
        {
            text.Append("Éléments limitants de l'axe :\n");
            foreach (var l in limits)
                text.Append(_Inv, $"- {Mask(l.Finding, aliases)} : mesure {l.Measure:0.#} {l.Unit}, seuil {l.Threshold:0.#} {l.Unit} ; nœuds : {string.Join(", ", l.Nodes.Select(Node))}\n");
        }

        return new LoadAdviceSummary(text.ToString(), aliases.ToDictionary(a => a.Value, a => a.Key, StringComparer.Ordinal));
    }

    /// <summary>
    ///     "Chat with the AI" of the report: the same conversation as "Explain", with as context the displayed capacity
    ///     figures (one block per datacenter, never a sum across datacenters): CPU, RAM, storage, I/O wait, "if a node goes down" and limiting
    ///     factors. The node names are aliases and those of the datacenter and of the nodes are also masked by the API. Null without capacity figures.
    /// </summary>
    public static AiExplainRequest? ConversationRequest(LoadReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var dcs = report.Datacenters.Where(d => d.Capacity is not null).ToList();
        if (dcs.Count == 0)
            return null;
        var text = new StringBuilder("Rapport de capacité d'un cluster Proxmox. Dis où est le manque, à quelle échéance et que faire.\n");
        // Alias ("node-1") → real name: the API puts them back in the reply. The same alias for two names (several datacenters) is left as is.
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < dcs.Count; i++)
        {
            if (dcs.Count > 1)
                text.Append(_Inv, $"\nDatacenter {i + 1} :\n");
            foreach (var axis in new[] { LoadAxis.Cpu, LoadAxis.Ram, LoadAxis.Storage, LoadAxis.Iowait })
            {
                var summary = Summary(report, dcs[i], dcs[i].Capacity!, axis);
                text.Append(summary.Text).Append('\n');
                foreach (var (alias, real) in summary.Aliases)
                {
                    if (!aliases.TryAdd(alias, real) && aliases[alias] != real)
                        ambiguous.Add(alias);
                }
            }
        }

        foreach (var alias in ambiguous)
            aliases.Remove(alias);

        var value = text.Length > AiExplainRules.MaxText ? text.ToString(0, AiExplainRules.MaxText) : text.ToString();
        var subject = "Capacité : " + string.Join(", ", dcs.Select(d => d.DatacenterName));
        return new AiExplainRequest
        {
            Text = value, Check = "capacité", Kind = "Capacité", Subject = subject.Length > AiExplainRules.MaxSubject ? subject[..AiExplainRules.MaxSubject] : subject,
            Names = AiExplainRules.NamesOf([.. dcs.Select(d => d.DatacenterName), .. dcs.SelectMany(d => d.Nodes.Select(n => n.Node)), .. dcs.SelectMany(d => d.Capacity!.Hosts.Select(h => h.Node))]),
            Aliases = aliases
        };
    }

    /// <summary>Bullets of the reply ("-" or numbers), names restored; at most <see cref="MaxItems" /> lines of <see cref="MaxItemLength" /> characters.</summary>
    public static IReadOnlyList<string> Parse(string? answer, IReadOnlyDictionary<string, string>? aliases = null)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return [];
        var items = new List<string>();
        foreach (var raw in answer.Split('\n'))
        {
            var line = raw.Trim().TrimStart('-', '*', '•').Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            items.Add(LoadAdviceRules.Restore(line.Length > MaxItemLength ? line[..MaxItemLength] : line, aliases));
            if (items.Count == MaxItems)
                break;
        }

        return items;
    }

    private static string Mask(string text, IReadOnlyDictionary<string, string> aliases)
    {
        // Free text (finding): real node names replaced by their alias, the longest first.
        foreach (var (real, alias) in aliases.OrderByDescending(a => a.Key.Length).ToList())
            text = LoadAdviceRules.NameRegex(real).Replace(text, _ => alias);
        return text;
    }

    private static bool Relevant(LoadLimitKind kind, LoadAxis axis) => axis switch
    {
        LoadAxis.Cpu => kind is LoadLimitKind.HostCpu or LoadLimitKind.Contention or LoadLimitKind.VmUndersized or LoadLimitKind.VmAnomaly or LoadLimitKind.VmBurst or LoadLimitKind.N1,
        LoadAxis.Ram => kind is LoadLimitKind.RamOvercommit or LoadLimitKind.Swap or LoadLimitKind.N1,
        LoadAxis.Storage => kind is LoadLimitKind.Ceph,
        _ => kind is LoadLimitKind.LocalDisk or LoadLimitKind.Ceph
    };

    private static string FillLine(LoadFillDto f, LoadAxis axis)
    {
        var sb = new StringBuilder();
        sb.Append(_Inv, $"moyenne {Pct(f.Average)}, p95 {Pct(f.P95)}, pic {Pct(f.Max)}");
        if (axis != LoadAxis.Iowait && f.Total is not null)
            sb.Append(axis == LoadAxis.Cpu
                ? $", {N(f.Used)} threads utilisés sur {N(f.Total)}"
                : $", {Gib(f.Used)} Gio utilisés sur {Gib(f.Total)}");
        sb.Append(_Inv, $" ; verdict : {(string.IsNullOrEmpty(f.VerdictText) ? "inconnu" : f.VerdictText)}");
        sb.Append(_Inv, $" ; projection : {(string.IsNullOrEmpty(f.ProjectionText) ? "inconnue" : f.ProjectionText)}");
        if (f.MonthsToFull is { } months)
            sb.Append(_Inv, $" (~{months:0.#} mois avant plein)");
        if (f.Missing is { } missing)
            sb.Append(axis == LoadAxis.Cpu ? $" ; manque {N(missing)} threads pour repasser sous la cible" : $" ; manque {Gib(missing)} Gio pour repasser sous la cible");
        return sb.ToString();
    }

    private static string N(double? value) => value is { } v ? v.ToString("0.#", _Inv) : "inconnu";

    private static string Pct(double? value) => value is { } v ? $"{v.ToString("0.#", _Inv)} %" : "inconnu";

    private static string Gib(double? bytes) => DisplayFormat.Gib(bytes, "inconnu", _Inv);
}
