using System.Globalization;
using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>
///     Lab environment of the demo and its story: owner (identifier of a fictional person, null for the presenting person),
///     blueprint (or template of a single VM, with its size), age, due date (negative: expired since), extensions, VMs on or not, personal
///     snapshots, extension request.
/// </summary>
internal sealed record LaboDemoEnvironment(
    string? Owner,
    string Name,
    string Model,
    int AgeDays,
    int DaysLeft,
    int Extensions,
    bool Running,
    IReadOnlyList<string> Snapshots,
    LaboDemoPending? Pending = null,
    LaboDemoDecision? Decision = null,
    int? Template = null,
    LaboSize Size = LaboSize.Template,
    string? Version = null);

/// <summary>Pending extension request: reason ("{0:dd/MM}" = expiry + <paramref name="UntilDays" />), sent a few hours ago.</summary>
internal sealed record LaboDemoPending(string Reason, int UntilDays, int AgeHours);

/// <summary>Request already processed: granted or refused, with the answer, requested then decided a few days ago.</summary>
internal sealed record LaboDemoDecision(bool Granted, string Reason, string Response, int AskedDaysAgo, int DecidedDaysAgo);

/// <summary>Processed request on an environment deleted since (history only).</summary>
internal sealed record LaboDemoHistory(string Owner, string Environment, LaboDemoDecision Decision);

/// <summary>Dates of a demo environment, in UTC (creation, expiry, clean state, reminders, last evening shutdown).</summary>
internal sealed record LaboDemoDates(
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CleanAt,
    DateTimeOffset? ReminderSentAt,
    DateTimeOffset? ExpiredNoticeAt,
    DateTimeOffset LastAutoShutdownAt);

/// <summary>
///     Demo lab: a lively and consistent fleet (presenting person, developer, support, consultant), dates relative to
///     startup, and the rule that says which environment to rebuild when the fake Proxmox, whose state does not survive a restart,
///     has lost its VMs.
/// </summary>
internal static class LaboDemoPlan
{
    public const string Julie = "julie.martin";
    public const string Karim = "karim.benali";
    public const string Sophie = "sophie.laurent";

    public const string ModelCombo = "Combo client / serveur";
    public const string ModelComboEntra = "Combo client / serveur + Entra ID";
    public const string ModelBuild = "Compilation";
    public const string ModelSupport = "Poste support";

    /// <summary>Linux cloud-init template of the demo (fake Proxmox), open to everyone: a single VM, over SSH.</summary>
    public const int DebianTemplate = 9010;

    /// <summary>Duration requested at creation (allowed by all the demo quotas), before the story sets the real due date.</summary>
    public const int CreationDays = 14;

    /// <summary>Environments, in creation order (the biggest first, while the cluster has some margin).</summary>
    public static IReadOnlyList<LaboDemoEnvironment> Environments { get; } =
    [
        new(Sophie, "demo-sso-delta", ModelComboEntra, 65, 9, 2, true, [],
            new LaboDemoPending("Formation Delta Santé le {0:dd/MM} : je le garde jusque-là.", 4, 3), Version: "1.2.0"),
        new(null, "recette-2-3", ModelCombo, 27, 3, 0, true, ["apres-install-2-3", "avant-migration"], Version: "2.3.0"),
        new(null, "test-api", "tpl-debian13-cloud", 1, 6, 0, true, ["avant-migration"], Template: DebianTemplate, Size: LaboSize.Medium),
        new(Julie, "debug-export-pdf", ModelCombo, 93, -3, 2, false, [],
            Decision: new LaboDemoDecision(false, "Bug de l'export PDF pas encore corrigé : encore deux semaines.", "Utilisez l'environnement commun du labo.", 6, 5),
            Version: "1.2.0"),
        new(Julie, "compil", ModelBuild, 88, 2, 2, true, ["avant-test"],
            new LaboDemoPending("Recette de la 3.0 chez Citadelle Assurances : j'en ai besoin jusqu'au {0:dd/MM}.", 25, 20), Version: "3.0.1"),
        new(Karim, "support-citadelle", ModelSupport, 2, 12, 0, false, [], Version: "2.2.0")
    ];

    /// <summary>History: an extension granted on an environment deleted since.</summary>
    public static IReadOnlyList<LaboDemoHistory> History { get; } =
    [
        new(Karim, "recette-boreal",
            new LaboDemoDecision(true, "Recette de la mise à jour chez Boréal Distribution la semaine prochaine.", "OK, bonne recette.", 8, 7))
    ];

    /// <summary>
    ///     Ready to show: ready or expired, without a running operation, all its VMs present on the datacenter. Otherwise (fake Proxmox restarted,
    ///     creation interrupted or failed), it is rebuilt.
    /// </summary>
    public static bool Healthy(LaboEnvironmentDto env, int expectedVms)
    {
        ArgumentNullException.ThrowIfNull(env);
        return env.State is LaboState.Ready or LaboState.Expired && env.JobId is null && env.Vms.Count == expectedVms
               && env.Vms.All(v => v.Status != LaboService.AbsentVm);
    }

    /// <summary>No VM left on the datacenter and no running operation: the row no longer designates anything, it is removed.</summary>
    public static bool Vanished(LaboEnvironmentDto env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return env.JobId is null && env.State != LaboState.Creating && env.Vms.All(v => v.Status == LaboService.AbsentVm);
    }

    /// <summary>
    ///     Dates of the story, from now (lab local time): expiry reminder already sent when the due date is close,
    ///     expiry notice for an expired one, last evening shutdown for a stopped environment (now for a running one).
    /// </summary>
    public static LaboDemoDates Dates(DateTimeOffset nowLocal, LaboDemoEnvironment env, int reminderDays, int shutdownHour)
    {
        ArgumentNullException.ThrowIfNull(env);
        var created = nowLocal.AddDays(-env.AgeDays).AddHours(-3);
        var expires = nowLocal.AddDays(env.DaysLeft);
        var remindAt = expires.AddDays(-reminderDays);
        DateTimeOffset? reminder = reminderDays > 0 && remindAt <= nowLocal && remindAt > created ? remindAt : null;
        DateTimeOffset? expired = expires <= nowLocal ? expires.AddMinutes(1) : null;
        var shutdownToday = new DateTimeOffset(nowLocal.Year, nowLocal.Month, nowLocal.Day, shutdownHour, 0, 0, nowLocal.Offset);
        var lastShutdown = env.Running ? nowLocal : shutdownToday <= nowLocal ? shutdownToday : shutdownToday.AddDays(-1);
        return new LaboDemoDates(created.ToUniversalTime(), expires.ToUniversalTime(), created.AddMinutes(25).ToUniversalTime(),
            reminder?.ToUniversalTime(), expired?.ToUniversalTime(), lastShutdown.ToUniversalTime());
    }

    /// <summary>Reason of a pending request, the date computed from the environment expiry (local time).</summary>
    public static string Reason(LaboDemoPending pending, DateTimeOffset expiresAt, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return string.Format(CultureInfo.InvariantCulture, pending.Reason,
            TimeZoneInfo.ConvertTime(expiresAt.AddDays(pending.UntilDays), zone));
    }
}
