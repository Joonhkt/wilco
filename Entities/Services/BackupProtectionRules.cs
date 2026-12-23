using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A VM for the backup rule: template or not, last successful backup, last failed run.</summary>
public sealed record BackupProtectionGuest(bool IsTemplate, DateTimeOffset? LastSuccess, DateTimeOffset? LastFailure);

/// <summary>Backup figures: VMs counted, protected, failed, over a period in hours.</summary>
/// <remarks><see cref="Uncertain" />: VMs "to check", backed up only on a shared storage without a proven owner (neither protected nor late).</remarks>
public sealed record BackupProtection(int Guests, int Protected, int Failed, int Hours, int Uncertain = 0);

/// <summary>
///     One rule, one figure: report mail, Reports › Backups and the Reports home page count the same way. VM counted: existing
///     VM, not a template (and not the VM of a PBS, a Lab one, or one left out by the coverage of Reports › Backups);
///     protected: at least one successful backup within the period ("No backup for more than" setting, shared with the mail and the
///     list of late VMs); failed: its last run failed (failure more recent than its last success).
/// </summary>
public static class BackupProtectionRules
{
    public static BackupProtection Count(IEnumerable<BackupProtectionGuest> guests, DateTimeOffset now, int hours)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var since = now - TimeSpan.FromHours(hours);
        var counted = guests.Where(g => !g.IsTemplate).ToList();
        return new BackupProtection(counted.Count, counted.Count(g => g.LastSuccess >= since),
            counted.Count(g => g.LastFailure is { } failed && (g.LastSuccess is not { } ok || failed > ok)), hours);
    }

    /// <summary>A backup whose verification (PBS) failed does not protect: its copy may be corrupted.</summary>
    public static bool Protects(string? verificationState) => !string.Equals(verificationState, "failed", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Backups that really belong to their VM: the same archive (file, date, size, number) read by several datacenters comes from a
    ///     shared storage (same NAS, same PBS) and was written by only one of them. If its note (VM name, Proxmox default template)
    ///     designates a single one of them: it belongs to that one and is left out of the others (proof that it is not theirs). Otherwise (no
    ///     note, other note template, or the same VM on both sides) its owner is uncertain: it counts for each datacenter that has a VM with
    ///     this number, marked "uncertain owner" (never a real VM said to be "without backup" without proof).
    /// </summary>
    public static IReadOnlyList<Models.BackupCopyDto> Owned(IReadOnlyList<Models.BackupCopyDto> copies, Func<string, int, string?> guestName)
    {
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(guestName);
        var dropped = new HashSet<Models.BackupCopyDto>(ReferenceEqualityComparer.Instance);
        var uncertain = new HashSet<Models.BackupCopyDto>(ReferenceEqualityComparer.Instance);
        foreach (var archive in copies.Where(c => File(c.VolId) is not null).GroupBy(c => (File(c.VolId), c.At, c.Size, c.VmId)))
        {
            if (archive.Select(c => c.DatacenterId).Distinct(StringComparer.Ordinal).Count() < 2)
                continue;
            var owners = archive.Where(c => c.Notes?.Trim() is { Length: > 0 } note && string.Equals(guestName(c.DatacenterId, c.VmId), note, StringComparison.Ordinal))
                .Select(c => c.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
            foreach (var copy in archive)
                if (owners.Count == 1 ? copy.DatacenterId != owners[0] : guestName(copy.DatacenterId, copy.VmId) is null)
                    dropped.Add(copy);
                else if (owners.Count != 1)
                    uncertain.Add(copy);
        }

        return dropped.Count == 0 && uncertain.Count == 0
            ? copies
            : [.. copies.Where(c => !dropped.Contains(c)).Select(c => uncertain.Contains(c) ? c with { UncertainOwner = true } : c)];

        static string? File(string? volId) => volId?.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon ? volId[(colon + 1)..] : null;
    }

    /// <summary>Figures of an already computed backup report.</summary>
    public static BackupProtection Of(Models.BackupsReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new BackupProtection(report.Guests, report.Protected, report.Failed, report.NoBackupHours, report.UncertainOwner.Count);
    }

    /// <summary>"3 of 5 backed up within the last 24 h, 1 VM failed": same text everywhere.</summary>
    public static string Text(BackupProtection p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var text = ReportCountTexts.SavedOf(p.Protected, p.Guests, p.Hours);
        if (p.Uncertain > 0)
            text += ", " + UncertainText(p.Uncertain);
        return p.Failed == 0 ? text : text + ", " + FailedText(p.Failed);
    }

    /// <summary>"1 VM failed", "2 VMs failed".</summary>
    /// <summary>"2 to check (backup on a shared storage without an owner)": never counted as protected.</summary>
    public static string UncertainText(int count) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, T("{0} à vérifier (sauvegarde d'un stockage partagé sans propriétaire)"), count);

    /// <summary>"2 VMs to check: backup on a shared storage without an owner" (Health item, subtitle of the Reports home page).</summary>
    public static string ToCheckText(int count) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, count == 1
            ? T("1 VM à vérifier : sauvegarde d'un stockage partagé sans propriétaire")
            : T("{0} VM à vérifier : sauvegarde d'un stockage partagé sans propriétaire"), count);

    /// <summary>
    ///     "VM without a backup" block of Reports › Backups: late VMs (red badge, their number, the list); otherwise VMs to check
    ///     (orange badge, their number, never "all"); otherwise "All VMs have a backup less than N h old" (green).
    /// </summary>
    public static BackupLatePanel LatePanel(Models.BackupsReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.LateGuests.Count > 0)
            return new BackupLatePanel("bad", report.LateGuests.Count, null);
        if (report.Guests == 0)
            return new BackupLatePanel("ok", 0, T("Aucune VM."));
        return report.UncertainOwner.Count > 0
            ? new BackupLatePanel("warn", report.UncertainOwner.Count, ToCheckText(report.UncertainOwner.Count))
            : new BackupLatePanel("ok", 0, string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Toutes les VM ont une sauvegarde de moins de {0} h."), report.NoBackupHours));
    }

    /// <summary>
    ///     Subtitle of the Backups tile on the Reports home page: no VM, late VMs, VMs to check, otherwise "all backed up"
    ///     (never as long as one remains to be checked: it is not provably backed up).
    /// </summary>
    public static string Subtitle(Models.BackupsReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Guests == 0)
            return T("aucune VM");
        if (report.LateGuests.Count > 0)
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, T("{0} sans sauvegarde depuis plus de {1} h"), report.LateGuests.Count, report.NoBackupHours);
        return report.UncertainOwner.Count > 0 ? ToCheckText(report.UncertainOwner.Count) : ReportCountTexts.AllSaved(report.Guests, report.NoBackupHours);
    }

    public static string FailedText(int failed) => string.Format(System.Globalization.CultureInfo.CurrentCulture, FailedFormat(failed), failed);

    /// <summary>Format of <see cref="FailedText" /> ({0} = number), for a badge in the mail.</summary>
    public static string FailedFormat(int failed) => failed == 1 ? T("1 VM en échec") : T("{0} VM en échec");
}

/// <summary>Badge ("bad", "warn", "ok") and number of the "VMs without backup" block; <see cref="Hint" />: sentence in place of the list (null: the list).</summary>
public sealed record BackupLatePanel(string Tone, int Count, string? Hint);
