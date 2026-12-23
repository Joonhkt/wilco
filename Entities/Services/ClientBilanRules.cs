using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Availability of a service in the report (null: no reading).</summary>
public sealed record ClientBilanService(string Name, double? Percent);

/// <summary>Last backup of a VM in the report (null: none).</summary>
public sealed record ClientBilanBackup(string Vm, DateTimeOffset? Last);

/// <summary>
///     One-page report of a client: 30-day availability per service, backups and restore test, version, operations
///     of the last 30 days, what is wrong. Nothing is written: everything comes from the client page and the checks already read.
/// </summary>
public sealed record ClientBilan
{
    public required string Name { get; init; }
    public required string Code { get; init; }
    public DateTimeOffset At { get; init; }
    public IReadOnlyList<ClientBilanService> Services { get; init; } = [];
    public IReadOnlyList<ClientBilanBackup> Backups { get; init; } = [];
    public DateTimeOffset? RestoreTest { get; init; }
    public string? Installed { get; init; }
    public string? Latest { get; init; }
    public bool UpdateAvailable { get; init; }
    public DateTimeOffset? LastUpdate { get; init; }

    /// <summary>Successful operations of the last 30 days (null: history not read).</summary>
    public int? OperationsDone { get; init; }

    /// <summary>Failed operations of the last 30 days.</summary>
    public int OperationsFailed { get; init; }

    /// <summary>What is wrong: one sentence per item (empty: nothing to report).</summary>
    public IReadOnlyList<string> Issues { get; init; } = [];
}

/// <summary>Computation of a client's report (pure core) and its email text.</summary>
public static class ClientBilanRules
{
    /// <summary>Days covered by the operations of the report.</summary>
    public const int OperationDays = 30;

    public static ClientBilan Build(ClientDetailDto detail, ClientChecksDto? checks, ClientHistoryDto? history, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var read = checks is { Pending: false } ? checks : null;
        var since = now.AddDays(-OperationDays);
        var month = history?.Entries.Where(e => e.At >= since && e.Success is not null).ToList();
        var backups = read is not null && read.Backups.Vms.Count > 0
            ? read.Backups.Vms.Select(b => new ClientBilanBackup(b.VmName, b.LastBackup)).ToList()
            : detail.Vms.Select(v => new ClientBilanBackup(v.Name, v.LastBackup?.At)).ToList();
        var issues = new List<string>();
        issues.AddRange(detail.Alerts.Where(a => !string.IsNullOrWhiteSpace(a.Message)).Select(a => T("{0} : {1}", a.Subject, a.Message)));
        if (read is not null)
            issues.AddRange(read.Problems.Select(p => p.Label).Where(l => !issues.Contains(l)));
        // A failure counted in "Operations" must also appear in "What is wrong" (never "1 failed" together with "nothing to report").
        if (month?.Count(e => e.Success == false) is > 0 and var failed)
            issues.Add(T("{0} sur 30 jours", Words.N(failed, T("opération en échec"), T("opérations en échec"))));
        return new ClientBilan
        {
            Name = detail.Client.Name,
            Code = detail.Client.Code,
            At = now,
            Services = [.. (read?.Availability ?? []).Select(s => new ClientBilanService(s.Name, s.Percent))],
            Backups = backups,
            RestoreTest = read?.RestoreTest.LastSuccess,
            Installed = read?.Version.Installed is { Length: > 0 } installed ? installed : detail.Client.AppVersion,
            Latest = read?.Version.Latest,
            UpdateAvailable = read?.Version.UpdateAvailable ?? false,
            LastUpdate = detail.LastUpdate,
            OperationsDone = month?.Count(e => e.Success == true),
            OperationsFailed = month?.Count(e => e.Success == false) ?? 0,
            Issues = issues
        };
    }

    /// <summary>Readable availability percentage ("99.9%"), "—" without a reading.</summary>
    public static string Percent(double? value) =>
        value is { } v ? DisplayFormat.Percent(v) : "—";

    /// <summary>Date of a backup or "none".</summary>
    public static string DateOrNone(DateTimeOffset? at) => at is { } value ? DisplayFormat.Date(value) : T("aucune");

    /// <summary>Operations of the 30 days: "12 succeeded, 1 failed"; "not read" without a history.</summary>
    public static string Operations(ClientBilan bilan)
    {
        ArgumentNullException.ThrowIfNull(bilan);
        if (bilan.OperationsDone is not { } done)
            return T("non lues");
        return bilan.OperationsFailed == 0 ? T("{0} réussies", done) : T("{0} réussies, {1} en échec", done, bilan.OperationsFailed);
    }

    /// <summary>Version: "1.2.3 (up to date)" or "1.2.3, 1.3.0 is available".</summary>
    public static string Version(ClientBilan bilan)
    {
        ArgumentNullException.ThrowIfNull(bilan);
        if (string.IsNullOrWhiteSpace(bilan.Installed))
            return "—";
        return bilan.UpdateAvailable && !string.IsNullOrWhiteSpace(bilan.Latest)
            ? T("{0}, la {1} est disponible", bilan.Installed, bilan.Latest)
            : T("{0} (à jour)", bilan.Installed);
    }

    /// <summary>Text of the report, to paste into an email: a title, then one block per subject.</summary>
    public static string Text(ClientBilan bilan)
    {
        ArgumentNullException.ThrowIfNull(bilan);
        var lines = new List<string>
        {
            T("Bilan de {0} ({1}) au {2}", bilan.Name, bilan.Code, DisplayFormat.Date(bilan.At)),
            "",
            T("Disponibilité sur 30 jours")
        };
        lines.AddRange(bilan.Services.Count == 0 ? ["- " + T("pas encore lue")] : bilan.Services.Select(s => $"- {s.Name} : {Percent(s.Percent)}"));
        lines.AddRange(["", T("Sauvegardes")]);
        lines.AddRange(bilan.Backups.Select(b => $"- {b.Vm} : {DateOrNone(b.Last)}"));
        lines.Add("- " + T("Test de restauration : {0}", bilan.RestoreTest is { } test ? DisplayFormat.Date(test) : T("jamais fait")));
        lines.AddRange(["", T("Version"), "- " + Version(bilan)]);
        if (bilan.LastUpdate is { } update)
            lines.Add("- " + T("Dernière mise à jour : {0}", DisplayFormat.Date(update)));
        lines.AddRange(["", T("Opérations des 30 derniers jours"), "- " + Operations(bilan), "", T("Ce qui cloche")]);
        lines.AddRange(bilan.Issues.Count == 0 ? ["- " + T("rien à signaler")] : bilan.Issues.Select(i => "- " + i));
        return string.Join('\n', lines);
    }
}
