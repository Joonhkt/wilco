using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Recommendation of the week written by the AI, pure and tested core: the facts of the week go out without any name (storages,
///     hosts and datacenters become markers [S1], [H1], [D1]), the answer comes back with the real names; empty, too long or
///     meaningless: the rule takes over again.
/// </summary>
public static partial class ReportAiRules
{
    public const int MaxAnswer = 400;

    public const string SystemPrompt =
        "Tu aides une équipe d'exploitation Proxmox VE. À partir des faits de la semaine, écris LA recommandation de la semaine : une ou deux "
        + "phrases en français, 300 caractères au plus, concrètes (quoi faire, où, avant quand), sans formule de politesse, sans markdown, sans "
        + "liste. Désigne les objets uniquement par leurs repères entre crochets ([S1], [H1], [N1], [J1], [P1], [D1]), tels quels. Si rien n'est urgent, propose "
        + "le geste d'entretien le plus utile. Écris en français courant, sans anglicisme technique (« nettoyage des anciennes sauvegardes » "
        + "plutôt que « prune », « garbage collection »). Ne relie pas deux faits qui ne sont pas liés dans la liste : une VM sans sauvegarde "
        + "n'est pas forcément dans une sauvegarde en échec : si aucune sauvegarde ne la prend, propose de l'ajouter à la sauvegarde indiquée ([J1]).";

    private static readonly CultureInfo _Invariant = CultureInfo.InvariantCulture;

    /// <summary>Message sent to the AI (without any name) and markers to put back in the answer (marker → name).</summary>
    public static (string Prompt, IReadOnlyDictionary<string, string> Tokens) Prompt(ReportView view, int threshold)
    {
        ArgumentNullException.ThrowIfNull(view);
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        var datacenters = view.Data.Datacenters.Select((d, i) => (d.Name, Token: $"[D{i + 1}]")).ToDictionary(p => p.Name, p => p.Token, StringComparer.Ordinal);
        foreach (var (name, token) in datacenters)
            tokens[token] = name;

        var facts = new StringBuilder();
        var stats = ReportMailRules.Backups(view.Data, ReportPeriod.Week, view.Now);
        facts.Append(_Invariant, $"Sauvegardes programmées de la semaine : {stats.Ok} réussies, {stats.Warnings} avec avertissements, {stats.Failed} en échec, {stats.Missed} non lancées.\n");
        var noBackup = ReportMailRules.NoBackup(view);
        facts.Append(_Invariant, $"VM sans sauvegarde depuis plus de {view.NoBackupHours} h : {noBackup.Count}, dont {noBackup.Count(n => !n.Covered)} qu'aucune sauvegarde programmée ne prend.\n");
        var jobs = 0;
        foreach (var group in noBackup.Where(n => !n.Covered).GroupBy(n => n.DatacenterId))
        {
            if (!view.Data.BackupJobs.TryGetValue(group.Key, out var job))
                continue;
            var token = $"[J{++jobs}]";
            tokens[token] = job;
            facts.Append(_Invariant, $"Sauvegarde programmée {token} ({datacenters.GetValueOrDefault(group.First().DatacenterName, "?")}) : peut prendre les {group.Count()} VM qu'aucune sauvegarde ne prend.\n");
        }


        var storages = view.Data.Storages.Where(s => s.Total > 0).OrderByDescending(s => s.Used / s.Total).Take(5).ToList();
        for (var i = 0; i < storages.Count; i++)
        {
            var storage = storages[i];
            var token = $"[S{i + 1}]";
            tokens[token] = ReportMailRules.Label(storage);
            var series = ReportMailRules.Window(storage.History.GetValueOrDefault(ReportPeriod.Month) ?? [], ReportPeriod.Month, view.Now)
                .Select(s => s with { Avg = s.Avg / storage.Total }).ToList();
            var days = ReportMailRules.DaysToFull(series);
            facts.Append(_Invariant, $"Stockage {token} ({Kind(storage.Kind)}) : rempli à {Math.Round(storage.Used * 100 / storage.Total)} %")
                .Append(days is { } d ? string.Create(_Invariant, $", plein dans {Math.Round(d)} jours à ce rythme") : ", stable ou en baisse").Append(".\n");
        }

        var hosts = ReportMailRules.AboveThreshold(view, threshold).Take(5).ToList();
        for (var i = 0; i < hosts.Count; i++)
        {
            var token = $"[H{i + 1}]";
            tokens[token] = hosts[i].Node.Name;
            facts.Append(_Invariant, $"Hôte {token} ({datacenters.GetValueOrDefault(hosts[i].Node.DatacenterName, "?")}) : pic CPU {Math.Round(hosts[i].CpuPeak * 100)} %, pic RAM {Math.Round(hosts[i].RamPeak * 100)} %, au-dessus de {threshold} % {hosts[i].DaysAbove} jour(s).\n");
        }

        var reboot = view.Data.RebootNodes.Take(5).ToList();
        for (var i = 0; i < reboot.Count; i++)
        {
            var token = $"[N{i + 1}]";
            tokens[token] = reboot[i];
            facts.Append(_Invariant, $"Nœud {token} : redémarrage attendu (nouveau noyau installé).\n");
        }

        facts.Append(_Invariant, $"Paquets en attente sur les nœuds : {view.Data.Packages}.\n");
        var servers = view.Data.PbsUpdates.Where(u => u.Packages > 0).Take(5).ToList();
        for (var i = 0; i < servers.Count; i++)
        {
            var token = $"[P{i + 1}]";
            tokens[token] = servers[i].Name;
            facts.Append(_Invariant, $"Serveur PBS {token} : {servers[i].Packages} paquets en attente.\n");
        }

        var critical = view.Data.Findings.Count(f => f.Severity == HealthSeverity.Critical);
        var warnings = view.Data.Findings.Count(f => f.Severity == HealthSeverity.Warning);
        facts.Append(_Invariant, $"Santé : {critical} points critiques, {warnings} avertissements.\n");
        foreach (var group in view.Data.Findings.Where(f => f.Severity == HealthSeverity.Critical && f.Check is not null).GroupBy(f => f.Check).Take(5))
            facts.Append(_Invariant, $"Point critique « {group.Key} » : {group.Count()} fois.\n");
        var labo = view.Data.Labo.Count(l => l.ExpiresAt <= view.Now + ReportMailRules.Length(ReportPeriod.Week));
        facts.Append(_Invariant, $"Environnements du labo qui expirent cette semaine : {labo}.\n");
        return (facts.ToString(), tokens);
    }

    /// <summary>Answer of the AI with the real names; null if it is empty, too long or quotes an unknown marker.</summary>
    public static string? Restore(string? answer, IReadOnlyDictionary<string, string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var text = answer?.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Replace("**", "", StringComparison.Ordinal).Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxAnswer)
            return null;
        foreach (var (token, name) in tokens.OrderByDescending(t => t.Key.Length))
            text = text.Replace(token, name, StringComparison.Ordinal);
        return LeftToken().IsMatch(text) ? null : text;
    }

    [GeneratedRegex(@"\[[A-Z]\d+\]")]
    private static partial Regex LeftToken();

    private static string Kind(ReportStorageKind kind) => kind switch
    {
        ReportStorageKind.Ceph => "Ceph",
        ReportStorageKind.Pbs => "datastore PBS",
        _ => "stockage Proxmox"
    };
}
