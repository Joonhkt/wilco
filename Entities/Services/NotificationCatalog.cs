using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;

namespace Entities.Services;

/// <summary>
///     Catalog of the events of Settings › Notifications and the rules that follow from it (pure core, tested): default values,
///     effective threshold, systems kept among those configured, and "node offline" which cuts the other notifications of that node.
///     The identifiers of the Health checks are those of <c>HealthCheckIds</c> (a test checks it).
/// </summary>
public static class NotificationCatalog
{
    public const string NodeOffline = "node-offline";
    public const string QuorumLost = "quorum-lost";
    public const string HostAbove = "host-above";
    public const string StorageFull = "storage-full";
    public const string HaError = "ha-error";
    public const string Certificate = "certificate";
    public const string UpdatesPending = "updates-pending";
    public const string BackupFailed = "backup-failed";
    public const string BackupMissed = "backup-missed";
    public const string BackupWarnings = "backup-warnings";
    public const string BackupEach = "backup-each";
    public const string PbsFullSoon = "pbs-full-soon";
    public const string VmNoBackup = "vm-no-backup";
    public const string TaskFailed = "task-failed";
    public const string Maintenance = "maintenance";
    public const string VmLocked = "vm-locked";
    public const string StorageUnreachable = "storage-unreachable";
    public const string DockerStopped = "docker-stopped";
    public const string DockerFailing = "docker-failing";
    public const string DockerHostUnreadable = "docker-host-unreadable";
    public const string LaboExpiring = "labo-expiring";
    public const string LaboExtension = "labo-extension";
    public const string ClientCheckFailed = "client-check-failed";
    public const string LocalLoginBlocked = "local-login-blocked";
    public const string ApiToken = "api-token";
    public const string TokenArming = "token-arming";
    public const string PersonPending = "person-pending";
    public const string BreakGlassLogin = "break-glass-login";
    public const string AdminGranted = "admin-granted";
    public const string AccessRequest = "access-request";
    public const string RightsRequestExpired = "rights-request-expired";
    public const string VulnerabilityFixAvailable = "vuln-fix-available";

    private static string Infra => Messages.Notif_Group_Infrastructure;
    private static string Backups => Messages.Notif_Group_Sauvegardes;
    private static string Ops => Messages.Notif_Group_Operations;
    private static string LaboClients => Messages.Notif_Group_LaboEtClients;
    private static string Security => Messages.Notif_Group_Securite;

    private static readonly IntegrationType[] _MailTeams = [IntegrationType.Smtp, IntegrationType.Teams];
    private static readonly IntegrationType[] _Mail = [IntegrationType.Smtp];

    /// <summary>The events, in page order, with the boxes checked by default.</summary>
    public static IReadOnlyList<NotificationEventDef> Events => _Events.Value;

    private static readonly PerLanguage<IReadOnlyList<NotificationEventDef>> _Events = new(() =>
    [
        new()
        {
            Id = NodeOffline, Group = Infra, Label = Messages.Notif_Event_NoeudHorsLigne, Threshold = NotificationThresholdKind.Duration, HealthChecks = ["node-offline"],
            Note = Messages.Notif_Note_CoupeLesAutresNotificationsDeCeNoeudTant, DefaultHealth = true, DefaultReport = true, DefaultImmediate = true,
            DefaultSystems = _MailTeams
        },
        new()
        {
            Id = QuorumLost, Group = Infra, Label = Messages.Notif_Event_QuorumPerdu, Threshold = NotificationThresholdKind.Duration, HealthChecks = ["dc-quorum"],
            DefaultHealth = true, DefaultReport = true, DefaultImmediate = true,
            DefaultSystems = [IntegrationType.Smtp, IntegrationType.Teams, IntegrationType.Odoo]
        },
        new()
        {
            Id = HostAbove, Group = Infra, Label = Messages.Notif_Event_HoteAuDessusDuSeuilCpuRam, Threshold = NotificationThresholdKind.Fill,
            HealthChecks = ["node-cpu", "node-ram", "node-swap", "node-peak-cpu", "node-peak-ram"], DefaultHealth = true, DefaultReport = true
        },
        new()
        {
            Id = StorageFull, Group = Infra, Label = Messages.Notif_Event_StockageOuCephRempli, Threshold = NotificationThresholdKind.Fill,
            HealthChecks = ["storage-full", "ceph-capacity", "pbs-datastore-full"], DefaultHealth = true, DefaultReport = true, DefaultImmediate = true,
            DefaultSystems = _Mail
        },
        // An inactive shared or PBS storage alerts after an adjustable delay (minutes), instead of waiting for a fill level that never comes.
        new()
        {
            Id = StorageUnreachable, Group = Infra, Label = Messages.Notif_Event_StockageInjoignable, Threshold = NotificationThresholdKind.Duration,
            HealthChecks = ["shared-storage-inactive", "pbs-storage-inactive"], DefaultHealth = true, DefaultReport = true, DefaultImmediate = true, DefaultSystems = _Mail
        },
        new()
        {
            Id = HaError, Group = Infra, Label = Messages.Notif_Event_RessourceHaEnErreur, Threshold = NotificationThresholdKind.Duration, HealthChecks = ["ha-error"],
            DefaultHealth = true, DefaultReport = true, DefaultImmediate = true, DefaultSystems = _Mail
        },
        new()
        {
            Id = Certificate, Group = Infra, Label = Messages.Notif_Event_CertificatQuiExpire, Threshold = NotificationThresholdKind.Deadline, HealthChecks = ["certificate"],
            DefaultHealth = true, DefaultReport = true
        },
        new() { Id = UpdatesPending, Group = Infra, Label = Messages.Notif_Event_MisesAJourEnAttente, DefaultReport = true },

        new() { Id = BackupFailed, Group = Backups, Label = Messages.Notif_Event_PassageEnEchec, DefaultReport = true, DefaultImmediate = true, DefaultSystems = _MailTeams },
        new() { Id = BackupMissed, Group = Backups, Label = Messages.Notif_Event_PassageNonLance, DefaultReport = true, DefaultImmediate = true, DefaultSystems = _Mail },
        new() { Id = BackupWarnings, Group = Backups, Label = Messages.Notif_Event_PassageAvecAvertissements, DefaultReport = true, DefaultImmediate = true, ImmediateInBell = true },
        new()
        {
            Id = BackupEach, Group = Backups, Label = Messages.Notif_Event_ChaquePassageBilan, ReportApplicable = false, DefaultImmediate = true, DefaultSystems = _Mail,
            Note = Messages.Notif_Note_LeMailDeSauvegardeAChaquePassage
        },
        new()
        {
            Id = PbsFullSoon, Group = Backups, Label = Messages.Notif_Event_DatastorePbsBientotPlein, Threshold = NotificationThresholdKind.Deadline,
            HealthChecks = ["pbs-full-soon"], DefaultHealth = true, DefaultReport = true
        },
        new()
        {
            Id = VmNoBackup, Group = Backups, Label = Messages.Notif_Event_VmSansSauvegarde, Threshold = NotificationThresholdKind.Deadline,
            HealthChecks = ["backups-missing", "backups-late"], DefaultHealth = true, DefaultReport = true
        },

        new()
        {
            Id = TaskFailed, Group = Ops, Label = Messages.Notif_Event_TCheProxmoxEnEchec, HealthChecks = ["tasks-failed"], DefaultHealth = true, DefaultReport = true
        },
        new()
        {
            Id = Maintenance, Group = Ops, Label = Messages.Notif_Event_MaintenanceFinieOuSuspendue, DefaultReport = true, DefaultImmediate = true,
            DefaultSystems = [IntegrationType.Teams]
        },
        new()
        {
            Id = VmLocked, Group = Ops, Label = Messages.Notif_Event_VmVerrouilleeTropLongtemps, Threshold = NotificationThresholdKind.Duration, HealthChecks = ["vm-locked"],
            DefaultHealth = true
        },
        new() { Id = DockerStopped, Group = Ops, Label = Messages.Notif_Event_ConteneurDockerArrete, Threshold = NotificationThresholdKind.Duration, DefaultReport = true },
        new() { Id = DockerFailing, Group = Ops, Label = Messages.Notif_Event_ConteneurDockerEnEchec, Threshold = NotificationThresholdKind.Duration, DefaultReport = true },
        new() { Id = DockerHostUnreadable, Group = Ops, Label = Messages.Notif_Event_HoteDockerIllisible, Threshold = NotificationThresholdKind.Duration, DefaultReport = true },

        new()
        {
            Id = LaboExpiring, Group = LaboClients, Label = Messages.Notif_Event_EnvironnementDuLaboQuiExpire, Threshold = NotificationThresholdKind.Deadline,
            DefaultReport = true, DefaultImmediate = true, DefaultSystems = _Mail
        },
        // Odoo ticket by default: the administrators handle the request from their helpdesk.
        new()
        {
            Id = LaboExtension, Group = LaboClients, Label = Messages.Notif_Event_DemandeDeProlongation, DefaultImmediate = true,
            DefaultSystems = [IntegrationType.Smtp, IntegrationType.Teams, IntegrationType.Odoo]
        },
        new()
        {
            Id = ClientCheckFailed, Group = LaboClients, Label = Messages.Notif_Event_VerificationDUnClientEnEchec, Threshold = NotificationThresholdKind.Duration,
            DefaultReport = true, DefaultImmediate = true, DefaultSystems = [IntegrationType.Odoo]
        },

        new()
        {
            Id = LocalLoginBlocked, Group = Security, Label = Messages.Notif_Event_ConnexionLocaleRefuseeOuBloquee, Threshold = NotificationThresholdKind.Count,
            DefaultReport = true, DefaultImmediate = true, DefaultSystems = _Mail
        },
        new() { Id = ApiToken, Group = Security, Label = Messages.Notif_Event_JetonDApiCreeOuRevoque, DefaultReport = true },
        // Arming request of a token: sent right away, with the "See the request" link; never an approval button.
        new()
        {
            Id = TokenArming, Group = Security, Label = Messages.Notif_Event_DemandeDArmement, ReportApplicable = false, DefaultImmediate = true,
            DefaultSystems = _MailTeams
        },
        // Person coming through OpenID or the directory, without any right: the admins link them to a role from Permissions.
        new()
        {
            Id = PersonPending, Group = Security, Label = Messages.Notif_Event_PersonneSansDroit, ReportApplicable = false, DefaultImmediate = true,
            DefaultSystems = _MailTeams
        },
        // New administrator: a person receives an admin role (role, group, linked group, extended role), once,
        // right away, to the admins; never the break-glass sign-in ("Sign-in with an emergency account" below).
        new()
        {
            Id = AdminGranted, Group = Security, Label = Messages.Notif_Event_AdminGranted, ReportApplicable = false, DefaultImmediate = true,
            DefaultSystems = _MailTeams
        },
        // Access request: a person arrives through a linked group that would make them admin; right away, to the admins, with
        // "Accept" and "Refuse" (another admin, sign-in required).
        new()
        {
            Id = AccessRequest, Group = Security, Label = Messages.Notif_Event_AccessRequest, ReportApplicable = false, DefaultImmediate = true,
            DefaultSystems = _MailTeams
        },
        // Request of an admin action that expires after 24 h without confirmation: once, to the admin who made it (bell by default; mail or Teams to check).
        new()
        {
            Id = RightsRequestExpired, Group = Security, Label = Messages.Notif_Event_RightsRequestExpired, ReportApplicable = false, DefaultImmediate = true,
            ImmediateInBell = true
        },
        // Sign-in with a break-glass account: every time, right away, to the admins.
        new()
        {
            Id = BreakGlassLogin, Group = Security, Label = Messages.Notif_Event_BreakGlassLogin, ReportApplicable = false, DefaultImmediate = true,
            DefaultSystems = _MailTeams
        },
        // Fix released for a vulnerability that was waiting: one mail per VM, when the vulnerabilities are read again.
        new()
        {
            Id = VulnerabilityFixAvailable, Group = Security, Label = Messages.Notif_Event_VulnerabilityFixAvailable, ReportApplicable = false, DefaultImmediate = true,
            DefaultSystems = _Mail
        },
        // Module events (Entities/Modules, NotificationEvents), after these; French texts translated here.
        .. Modules.ModuleCatalog.NotificationEvents.Select(e => e with
        {
            Group = Localization.Text.T(e.Group), Label = Localization.Text.T(e.Label), Note = e.Note is null ? null : Localization.Text.T(e.Note)
        })
    ]);

    /// <summary>Own thresholds set by default (storage at 85 %, VM without backup 7 d, lock 1 h, lab 3 d).</summary>
    private static readonly IReadOnlyDictionary<string, int> _DefaultOverrides = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [StorageFull] = 85, [VmNoBackup] = 7, [VmLocked] = 60, [StorageUnreachable] = 15, [LaboExpiring] = 3
    };

    public static NotificationEventDef? Find(string? id) => Events.FirstOrDefault(e => e.Id == id);

    /// <summary>Default rule of an event (no row saved).</summary>
    public static NotificationRuleDto Default(NotificationEventDef def)
    {
        ArgumentNullException.ThrowIfNull(def);
        return new NotificationRuleDto
        {
            EventId = def.Id, Health = def.HealthApplicable && def.DefaultHealth, Report = def.ReportApplicable && def.DefaultReport,
            Immediate = def.DefaultImmediate, Systems = def.DefaultSystems, Threshold = _DefaultOverrides.TryGetValue(def.Id, out var v) ? v : null
        };
    }

    /// <summary>Rules of all rows: the saved one if it exists, otherwise the default one; Health and report forced to false when they do not apply.</summary>
    public static IReadOnlyList<NotificationRuleDto> Effective(IEnumerable<NotificationRuleDto> saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var byId = saved.GroupBy(r => r.EventId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        return
        [
            .. Events.Select(def => byId.TryGetValue(def.Id, out var rule)
                ? rule with
                {
                    Health = def.HealthApplicable && rule.Health, Report = def.ReportApplicable && rule.Report, Systems = [.. rule.Systems.Distinct()],
                    Webhooks = [.. rule.Webhooks.Distinct(StringComparer.Ordinal)]
                }
                : Default(def))
        ];
    }

    /// <summary>Default thresholds after saving the setting <paramref name="settingKey" /> to <paramref name="value" />.</summary>
    public static NotificationDefaultsDto WithDefault(NotificationDefaultsDto defaults, string settingKey, int value)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        if (settingKey == NotificationsSettings.DefaultDurationMinutes.Key)
            return defaults with { DurationMinutes = value };
        if (settingKey == NotificationsSettings.DefaultFillPercent.Key)
            return defaults with { FillPercent = value };
        if (settingKey == NotificationsSettings.DefaultDeadlineDays.Key)
            return defaults with { DeadlineDays = value };
        return settingKey == NotificationsSettings.DefaultCount.Key ? defaults with { Count = value } : defaults;
    }

    /// <summary>Effective threshold of a rule: its own, otherwise the default of its kind; null for an event without a threshold.</summary>
    public static int? Threshold(NotificationEventDef def, NotificationRuleDto rule, NotificationDefaultsDto defaults)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(defaults);
        return def.Threshold switch
        {
            NotificationThresholdKind.None => null,
            _ when rule.Threshold is { } own => own,
            NotificationThresholdKind.Duration => defaults.DurationMinutes,
            NotificationThresholdKind.Fill => defaults.FillPercent,
            NotificationThresholdKind.Deadline => defaults.DeadlineDays,
            _ => defaults.Count
        };
    }

    /// <summary>Displayed threshold: "1 min", "1 h", "80 %", "30 d", "5 times".</summary>
    public static string ThresholdText(NotificationThresholdKind kind, int value) => kind switch
    {
        NotificationThresholdKind.Duration when value >= 60 && value % 60 == 0 => string.Create(CultureInfo.InvariantCulture, $"{value / 60} h"),
        NotificationThresholdKind.Duration => string.Create(CultureInfo.InvariantCulture, $"{value} min"),
        NotificationThresholdKind.Fill => string.Create(CultureInfo.InvariantCulture, $"{value} %"),
        NotificationThresholdKind.Deadline => Localization.Text.T("{0} j", value),
        NotificationThresholdKind.Count => Localization.Text.T("{0} fois", value),
        _ => "—"
    };

    /// <summary>Bounds of an own threshold, per kind; plain-language refusal outside the bounds.</summary>
    public static string? ThresholdRefusal(NotificationThresholdKind kind, int? value) => value is not { } v ? null : kind switch
    {
        NotificationThresholdKind.None => Messages.Notif_Refusal_CetEvenementNAPasDeSeuil,
        NotificationThresholdKind.Duration when v is < 1 or > 10080 => Messages.Notif_Refusal_DureeDe1MinA7Jours,
        NotificationThresholdKind.Fill when v is < 1 or > 100 => Messages.Notif_Refusal_RemplissageDe1A100,
        NotificationThresholdKind.Deadline when v is < 1 or > 365 => Messages.Notif_Refusal_EcheanceDe1A365Jours,
        NotificationThresholdKind.Count when v is < 1 or > 1000 => Messages.Notif_Refusal_RepetitionsDe1A1000,
        _ => null
    };

    /// <summary>
    ///     "Run failed" and "Every run (summary)" both go out right away to exactly the same systems (and webhooks): a failed run then
    ///     alerts the same people twice (warning in Settings › Notifications, nothing is refused).
    /// </summary>
    public static bool BackupFailureAndSummaryShareRecipients(NotificationRuleDto failed, NotificationRuleDto summary) =>
        failed.Immediate && summary.Immediate && (failed.Systems.Count > 0 || failed.Webhooks.Count > 0)
        && failed.Systems.Order().SequenceEqual(summary.Systems.Order())
        && failed.Webhooks.Order(StringComparer.Ordinal).SequenceEqual(summary.Webhooks.Order(StringComparer.Ordinal));

    /// <summary>Systems to send to right away: those chosen, among those configured; none if immediate sending is unchecked.</summary>
    public static IReadOnlyList<IntegrationType> Targets(NotificationRuleDto rule, IReadOnlyCollection<IntegrationType> configured)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(configured);
        return rule.Immediate ? [.. rule.Systems.Where(configured.Contains).Distinct()] : [];
    }

    /// <summary>Webhooks to send to right away: those chosen, among those ready (enabled); none if immediate sending is unchecked.</summary>
    public static IReadOnlyList<string> WebhookTargets(NotificationRuleDto rule, IReadOnlyCollection<string> ready)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(ready);
        return rule.Immediate ? [.. rule.Webhooks.Where(ready.Contains).Distinct(StringComparer.Ordinal)] : [];
    }

    /// <summary>Health checks to hide from the page: those of the events whose Health column is unchecked.</summary>
    public static IReadOnlySet<string> HiddenHealthChecks(IEnumerable<NotificationRuleDto> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var off = rules.Where(r => !r.Health).Select(r => r.EventId).ToHashSet(StringComparer.Ordinal);
        return Events.Where(e => e.HealthApplicable && off.Contains(e.Id)).SelectMany(e => e.HealthChecks).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Event of a Health check (null: none).</summary>
    public static NotificationEventDef? OfHealthCheck(string? check) =>
        check is null ? null : Events.FirstOrDefault(e => e.HealthChecks.Contains(check, StringComparer.Ordinal));

    /// <summary>
    ///     "Node offline" cuts the others: an event of a node (<paramref name="node" />) declared offline is not sent, except "node
    ///     offline" itself.
    /// </summary>
    public static bool Suppressed(string eventId, string? node, IReadOnlySet<string> offlineNodes)
    {
        ArgumentNullException.ThrowIfNull(offlineNodes);
        return eventId != NodeOffline && node is not null && offlineNodes.Contains(node);
    }
}
