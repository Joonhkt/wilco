using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Header bell, pure core: the rows of each family drawn from their sources (client alerts, my failed
///     jobs and tasks, Move reminders, admin requests, critical vulnerabilities, connections), a stable key per object; then the
///     person's panel (new ones, then read ones kept for the configured time, families without rights or muted removed, counts per family),
///     the reads to forget and the short time of a row. The toast answers the action; the bell keeps what happens without me, and my failures.
/// </summary>
public static class BellRules
{
    /// <summary>Families in the order of the panel filters and of the My account switches.</summary>
    public static IReadOnlyList<BellFamily> Families { get; } =
        [BellFamily.Clients, BellFamily.Tasks, BellFamily.Admin, BellFamily.Vulnerabilities, BellFamily.Nodes, BellFamily.Backups, BellFamily.Operations, BellFamily.Labo];

    /// <summary>
    ///     Families opened by these functions (the same rules as a person's bell): Tasks always; Clients (view clients); Admin (manage rights);
    ///     Vulnerabilities, Nodes, Backups and Operations (view the infrastructure); Lab (use the Lab or grant extensions).
    /// </summary>
    public static IReadOnlyList<BellFamily> FamiliesOpenedBy(IEnumerable<string> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        var all = FunctionCatalog.Expand(functions).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. Families.Where(f => f switch
            {
                BellFamily.Clients => all.Contains(Capabilities.ClientsView),
                BellFamily.Admin => all.Contains(Capabilities.RightsManage),
                BellFamily.Vulnerabilities or BellFamily.Nodes or BellFamily.Backups or BellFamily.Operations => all.Contains(Capabilities.Infrastructure),
                BellFamily.Labo => all.Contains(Capabilities.LaboUse) || all.Contains(Capabilities.LaboExtensions),
                _ => true
            })
        ];
    }

    /// <summary>
    ///     "State" family: its row lasts as long as the problem does; once read then gone, its read mark is forgotten at once and a new outage
    ///     rings again. The others (task, request, vulnerability) have a unique object: their read mark is kept.
    /// </summary>
    public static bool IsLive(BellFamily family) => family is BellFamily.Clients or BellFamily.Nodes;

    // ================================================================================================ sources

    /// <summary>Client alerts that go into the bell: failed checks (probe down, VPN cut, certificate about to expire).</summary>
    public static IReadOnlyList<BellItemDto> FromClientAlerts(IEnumerable<ClientAlertItemDto> alerts)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        return
        [
            .. alerts.Where(a => a.Category == ClientAlertCategory.Check).Select(a => new BellItemDto
            {
                Key = Key("clients", a.Code, a.Kind, a.Subject, a.Since?.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
                Family = BellFamily.Clients, Title = F(Messages.Bell_Pair, a.Name, Comma(a.Label)), Link = ClientAlertsBoard.Link(a), Icon = "bi-buildings",
                Tone = a.Kind == ClientAlertsBoard.CertificateKind ? BellTone.Warning : BellTone.Danger, At = a.Since
            })
        ];
    }

    /// <summary>
    ///     Name of a task in the person's language: the label of its type (application resources, like a job title) then its
    ///     target; the text kept at creation (written in the language of whoever started it) only for an unknown type.
    /// </summary>
    public static string TaskName(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (TaskDisplay.TypeLabel(task.Type) is { Length: > 0 } label)
        {
            // Without a target name (started from Proxmox, name not re-read): its number rather than nothing ("Start 5031"); never the text kept at
            // creation, written in the language of whoever started it.
            if (task.TargetName is { Length: > 0 } target)
                return $"{label} {target}";
            return task.TargetId is { Length: > 0 } id ? $"{label} {id}" : label;
        }
        return task.Description is { Length: > 0 } description ? description : task.TargetName is { } name ? $"{task.Type} {name}" : task.Type;
    }

    /// <summary>
    ///     My jobs that failed, partially failed (bulk action: one VM out of two) or were interrupted, finished since <paramref name="since" /> (a
    ///     running job stays in the Tasks menu). A "With warnings" job without a failed step (Create VM: IP not yet given by the agent,
    ///     Proxmox task finished with "WARNINGS") succeeded entirely: no alert.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromJobs(IEnumerable<JobSummaryDto> jobs, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return
        [
            .. jobs.Where(j => IsFailure(j) && (j.EndedAt ?? j.StartedAt) >= since).Select(j => new BellItemDto
            {
                Key = Key("tasks", "job", j.Id), Family = BellFamily.Tasks,
                Title = F(j.State switch { JobState.Interrupted => Messages.Bell_JobInterrupted, JobState.Warning => Messages.Bell_JobPartial, _ => Messages.Bell_Failed }, j.Title),
                Detail = Join(j.DatacenterName, OperationNumber.ShortOf(j.OperationNumber)), Link = JobRules.PagePath(j.Id), Icon = "bi-x-circle", Tone = j.State == JobState.Warning ? BellTone.Warning : BellTone.Danger,
                At = j.EndedAt ?? j.StartedAt
            })
        ];
    }

    /// <summary>Job to report: failed, interrupted, or finished with at least one step that really failed (not just with warnings).</summary>
    public static bool IsFailure(JobSummaryDto job) =>
        job.State is JobState.Error or JobState.Interrupted || job is { State: JobState.Warning, FailedCount: > 0 };

    /// <summary>
    ///     My jobs waiting for my action (manual step, decision): the bell instead of a mail for a local account without an address;
    ///     the row lasts as long as the job is waiting.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromWaitingJobs(IEnumerable<JobSummaryDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return
        [
            .. jobs.Where(j => j.State == JobState.Waiting).Select(j => new BellItemDto
            {
                Key = Key("tasks", "wait", j.Id), Family = BellFamily.Tasks, Title = F(Messages.Bell_JobWaiting, j.Title),
                Detail = Join(j.DatacenterName, OperationNumber.ShortOf(j.OperationNumber)), Link = JobRules.PagePath(j.Id), Icon = "bi-hand-index",
                Tone = BellTone.Warning, At = j.StartedAt
            })
        ];
    }

    /// <summary>My standalone Proxmox tasks (outside a job) that failed, finished since <paramref name="since" />.</summary>
    public static IReadOnlyList<BellItemDto> FromTasks(IEnumerable<TaskDto> tasks, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        return
        [
            .. tasks.Where(t => t is { State: TaskState.Error, JobId: null, BulkId: null } && (t.EndedAt ?? t.StartedAt) >= since)
                .DistinctBy(t => t.Upid, StringComparer.Ordinal)
                .Select(t => new BellItemDto
                {
                    Key = Key("tasks", "task", t.Upid), Family = BellFamily.Tasks,
                    Title = F(Messages.Bell_Failed, TaskName(t)),
                    Detail = Join(t.DatacenterName, OperationNumber.ShortOf(t.OperationNumber)), Link = TaskLinks.Href(t.DatacenterId, t.Upid), Icon = "bi-x-circle",
                    Tone = BellTone.Danger, At = t.EndedAt ?? t.StartedAt
                }),
            .. FromBulks(tasks, since)
        ];
    }

    /// <summary>
    ///     Bulk action without a job (shut down 12 VMs): one row for the whole action, at the end of its launch and if one of its tasks failed
    ///     (PopRules: never one row per VM); "n / N" gives the failures, the row leads to the first failed task.
    /// </summary>
    private static IReadOnlyList<BellItemDto> FromBulks(IEnumerable<TaskDto> tasks, DateTimeOffset since) =>
    [
        .. tasks.Where(t => t is { JobId: null, BulkId: not null }).DistinctBy(t => t.Upid, StringComparer.Ordinal).GroupBy(t => t.BulkId!, StringComparer.Ordinal)
            .Where(g => g.All(t => t is { BulkOpen: false, IsFinished: true }) && g.Any(t => t.State == TaskState.Error && (t.EndedAt ?? t.StartedAt) >= since))
            .Select(g =>
            {
                var failed = g.Where(t => t.State == TaskState.Error).OrderBy(t => t.StartedAt).ToList();
                var first = failed[0];
                return new BellItemDto
                {
                    Key = Key("tasks", "bulk", g.Key), Family = BellFamily.Tasks, Title = F(Messages.Bell_Failed, first.BulkTitle ?? TaskName(first)),
                    Detail = Join(first.DatacenterName, OperationNumber.ShortOf(first.OperationNumber), $"{failed.Count} / {g.Count()}"),
                    Link = TaskLinks.Href(first.DatacenterId, first.Upid), Icon = "bi-x-circle", Tone = BellTone.Danger, At = g.Max(t => t.EndedAt ?? t.StartedAt)
                };
            })
    ];

    /// <summary>
    ///     Due Move reminders (original VMs kept stopped), one per move; "Open" leads to the move, where
    ///     Delete and Keep are. "Keep N more days" postpones the reminder: the next one rings again.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromReminders(IEnumerable<RelocationDto> reminders, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminders);
        return
        [
            .. reminders.GroupBy(r => r.JobId ?? r.Id.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal).Select(g =>
            {
                var first = g.First();
                var finished = g.Min(r => r.FinishedAt ?? r.StartedAt);
                var days = Math.Max(1, (int)Math.Round((now - finished).TotalDays));
                var since = Words.N(days, Messages.Bell_Day, Messages.Bell_Days);
                var due = g.Max(r => r.ReminderAt ?? finished);
                return new BellItemDto
                {
                    Key = Key("tasks", "reminder", g.Key, due.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture)), Family = BellFamily.Tasks,
                    Title = g.Count() == 1 ? F(Messages.Bell_Reminder_One, first.Name, since) : F(Messages.Bell_Reminder_Many, g.Count(), since),
                    Detail = Messages.Bell_Reminder_Detail, Link = first.JobId is { } job ? JobRules.PagePath(job) : "/tasks?tab=jobs",
                    Icon = "bi-clock-history", Tone = BellTone.Muted, At = due
                };
            })
        ];
    }

    /// <summary>Pending admin actions for another admin to confirm; those I requested are not included (I can only cancel them).</summary>
    public static IReadOnlyList<BellItemDto> FromRevocations(IEnumerable<AdminRevocationDto> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return
        [
            .. requests.Where(r => r is { Status: AdminRevocationStatus.Pending, Mine: false }).Select(r => r.Gesture == AdminGesture.GroupArrival
                ? new BellItemDto
                {
                    // Access request: "X requests Infra admin access", Accept and Reject in the row.
                    Key = Key("admin", r.Id), Family = BellFamily.Admin, Title = F(Messages.Bell_AccessRequest, Who(r.PrincipalName), FunctionCatalog.RoleNameFromStored(r.RoleName)),
                    Detail = F(Messages.Bell_AccessDetail, r.GroupName), Link = AccessRequestRules.LinkPath(r.Id), Icon = "bi-person-plus", Tone = BellTone.Warning,
                    At = r.RequestedAt,
                    Actions =
                    [
                        new BellActionDto { Label = Messages.Bell_Action_Accept, Kind = BellActionKind.AccessAccept, Target = r.Id, Primary = true },
                        new BellActionDto { Label = Messages.Bell_Action_Refuse, Kind = BellActionKind.AccessRefuse, Target = r.Id }
                    ]
                }
                : new BellItemDto
                {
                    Key = Key("admin", r.Id), Family = BellFamily.Admin,
                    Title = r.Gesture == AdminGesture.RoleRevoke
                        ? F(Messages.Bell_RoleRevoke, Who(r.RequestedByName), FunctionCatalog.RoleNameFromStored(r.RoleName), r.PrincipalName)
                        : F(Messages.Bell_AdminGesture, Who(r.RequestedByName), r.Summary),
                    Detail = Messages.Bell_AdminDetail, Link = "/rights", Icon = "bi-shield-check", Tone = BellTone.Info, At = r.RequestedAt
                })
        ];
    }

    /// <summary>
    ///     Server scripts updated at startup (<c>WILCO_SCRIPTS_AUTO</c>): one row per startup for the admins, the summary
    ///     already rendered in their language ("Server scripts: 2 updated, 1 ignored, 1 failed; failed: …"); a click opens the SSH key
    ///     (Integrations). As a warning if there is a failure.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromScriptsAuto(IEnumerable<ScriptsAutoLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return
        [
            .. lines.Select(l => new BellItemDto
            {
                Key = Key("admin", "scripts-auto", l.Id), Family = BellFamily.Admin, Title = l.Text, Link = ScriptsAutoLink, Icon = "bi-file-earmark-code",
                Tone = l.Success ? BellTone.Info : BellTone.Warning, At = l.At
            })
        ];
    }

    /// <summary>Page of the maintenance SSH key (Integrations), where each server gives the state of its script.</summary>
    public const string ScriptsAutoLink = "/integrations";

    /// <summary>
    ///     New administrator: one row per admin role received ("New administrator" audit), for the admins;
    ///     <c>Detail</c>: role, scope and who gave it, already rendered in the person's language.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromAdminGrants(IEnumerable<AdminGrantedLine> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);
        return
        [
            .. grants.Select(g => new BellItemDto
            {
                Key = Key("admin", "granted", g.Id), Family = BellFamily.Admin, Title = F(Messages.Bell_AdminGranted, g.PersonName),
                Detail = g.Detail, Link = "/rights?account=" + Uri.EscapeDataString(g.PersonId), Icon = "bi-shield-plus", Tone = BellTone.Warning, At = g.At
            })
        ];
    }

    /// <summary>
    ///     Deleted VM removed from one of my schedules, or schedule disabled for lack of a VM (number reused): one row per audit
    ///     line, for the author; <c>Text</c> is already rendered in their language ("VM web1 (108) removed from the Night schedule: deleted").
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromScheduleGuests(IEnumerable<ScheduleGuestLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return
        [
            .. lines.Select(l => new BellItemDto
            {
                Key = Key("tasks", "plan-guest", l.Id), Family = BellFamily.Tasks, Title = l.Text, Detail = l.DatacenterName, Link = ScheduleGuestsLink,
                Icon = "bi-calendar-x", Tone = BellTone.Warning, At = l.At
            })
        ];
    }

    /// <summary>
    ///     Refused run of one of my schedules made through an API/MCP key: key revoked or expired, or no longer opening the action or the
    ///     target; one row per audit line, for the author; <c>Text</c> already rendered in their language.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromScheduleKeys(IEnumerable<ScheduleGuestLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return
        [
            .. lines.Select(l => new BellItemDto
            {
                Key = Key("tasks", "plan-key", l.Id), Family = BellFamily.Tasks, Title = l.Text, Detail = l.DatacenterName, Link = ScheduleGuestsLink,
                Icon = "bi-key", Tone = BellTone.Danger, At = l.At
            })
        ];
    }

    /// <summary>Signature of a schedule close to its end: days left.</summary>
    public const int SignatureDays = 7;

    /// <summary>Signature of a schedule close to its end: runs left.</summary>
    public const int SignatureRuns = 10;

    /// <summary>
    ///     Passkey signature of one of my schedules that ends soon (remote connector: a date and a number of runs), for its author; one row per signature,
    ///     gone once the schedule is saved again.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromScheduleSignatures(IEnumerable<ScheduleSignatureLine> lines, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return
        [
            .. lines.Where(l => l.End <= now.AddDays(SignatureDays) || l.RunsLeft <= SignatureRuns).Select(l => new BellItemDto
            {
                Key = Key("tasks", "plan-signature", l.Id, l.End.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)), Family = BellFamily.Tasks,
                Title = F(l.End <= now || l.RunsLeft <= 0 ? Messages.Bell_ScheduleSignature_Over : Messages.Bell_ScheduleSignature, l.Name),
                Detail = F(Messages.Bell_ScheduleSignature_Detail, l.DatacenterName, l.End.ToLocalTime().ToString("d", CultureInfo.CurrentCulture), Math.Max(0, l.RunsLeft)),
                Link = ScheduleGuestsLink, Icon = "bi-fingerprint", Tone = BellTone.Warning, At = l.At
            })
        ];
    }

    /// <summary>Audit text (Messages key) that the author's bell shows for a run refused because of the key.</summary>
    public static readonly string ScheduleKeyKey = nameof(Messages.Schedule_Audit_KeyRefused);

    /// <summary>
    ///     Arming code requested in an MCP client: one row for the key's owner, for as long as the code is valid; the code
    ///     exists only in memory (never in the database, never in the audit or a log).
    /// </summary>
    public static BellItemDto FromArmingCode(string id, string code, string what, int seconds, DateTimeOffset at) => new()
    {
        Key = Key("tasks", "arming-code", id), Family = BellFamily.Tasks, Title = F(Messages.Bell_ArmingCode, code), Detail = F(Messages.Bell_ArmingCode_Detail, what, seconds),
        Link = "/account", Icon = "bi-shield-lock", Tone = BellTone.Warning, At = at
    };

    /// <summary>Schedules page (Tools › Action scheduler).</summary>
    public const string ScheduleGuestsLink = "/tools/action-planner";

    /// <summary>Audit texts (Messages keys) that the author's bell shows: VM removed, schedule emptied or without its Docker host, schedule to save again.</summary>
    public static readonly IReadOnlyList<string> ScheduleGuestKeys =
        [
            nameof(Messages.ActionPlanner_Audit_GuestRemoved), nameof(Messages.ActionPlanner_Audit_Emptied), nameof(Messages.ActionPlanner_Audit_HostGone),
            nameof(Messages.ActionPlanner_Audit_ToSave)
        ];

    /// <summary>Audit text (Messages key) that the administrators' bell shows: schedules that wait, their author gone.</summary>
    public static readonly string ScheduleAuthorGoneKey = nameof(Messages.ActionPlanner_Audit_AuthorGone);

    /// <summary>Schedules that wait to be saved again, their author gone: one row per audit line, for the admins; <c>Text</c> already rendered.</summary>
    public static IReadOnlyList<BellItemDto> FromAuthorGone(IEnumerable<ScheduleGuestLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return
        [
            .. lines.Select(l => new BellItemDto
            {
                Key = Key("admin", "plan-author", l.Id), Family = BellFamily.Admin, Title = l.Text, Detail = l.DatacenterName, Link = ScheduleGuestsLink,
                Icon = "bi-calendar-x", Tone = BellTone.Warning, At = l.At
            })
        ];
    }

    /// <summary>
    ///     Entra ID secret about to expire (within the warning period) or expired: one row per provider, for the admins, because sign-in through
    ///     that provider breaks without any other signal. The date is in the key: a replaced secret makes the next time ring.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromSecrets(IEnumerable<SignInProviderDto> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        return
        [
            .. providers.Where(p => p is { Kind: SignInProviderKind.Entra, Enabled: true, FromConfiguration: false, SecretExpiresOn: not null, SecretDaysLeft: not null }
                                    && p.SecretExpiry is SecretExpiryState.Soon or SecretExpiryState.Expired).Select(p =>
            {
                var expired = p.SecretExpiry == SecretExpiryState.Expired;
                var expires = p.SecretExpiresOn!.Value;
                return new BellItemDto
                {
                    Key = Key("admin", "secret", p.Id, expires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), Family = BellFamily.Admin,
                    Title = expired ? F(Messages.Bell_SecretExpired, p.ButtonName)
                        : p.SecretDaysLeft == 0 ? F(Messages.Bell_SecretToday, p.ButtonName)
                        : F(Messages.Bell_SecretSoon, p.ButtonName, p.SecretDaysLeft!.Value),
                    Detail = Messages.Bell_SecretDetail,
                    Link = $"/settings?g={SettingGroups.Slug(SettingGroups.Security)}#sp-sec-connexion", Icon = "bi-key-fill",
                    Tone = expired ? BellTone.Danger : BellTone.Warning,
                    At = expired ? new DateTimeOffset(expires.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null
                };
            })
        ];
    }

    /// <summary>
    ///     Vulnerabilities that are critical (critical severity according to the configured score) or currently exploited: one row with its detail
    ///     when there is only one, a single row for all ("48 critical CVE vulnerabilities") as soon as there are several, so that they do not
    ///     drown out the failures; its key follows the list of vulnerabilities, a new one makes it ring again. The full list is in the
    ///     Vulnerabilities report.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromVulnerabilities(IEnumerable<VulnerableSoftwareDto> software)
    {
        ArgumentNullException.ThrowIfNull(software);
        var found = software.SelectMany(s => s.Vulnerabilities.Where(IsCritical).Select(v => (Software: s, Vulnerability: v)));
        var cves = found.GroupBy(f => f.Vulnerability.Id, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var worst = g.Select(f => f.Vulnerability).OrderByDescending(v => v.Exploited).ThenByDescending(v => v.Score ?? 0).First();
            var vms = g.SelectMany(f => f.Software.Guests).Select(x => (x.DatacenterId, x.VmId)).Distinct().Count();
            var names = string.Join(", ", g.Select(f => f.Software.Name).Distinct(StringComparer.OrdinalIgnoreCase));
            return (Id: g.Key, Worst: worst, Vms: vms, Names: names);
        }).OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToList();
        DateTimeOffset? Since(VulnerabilityDto v) => v.ExploitedSince is { } day ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        string? Score(VulnerabilityDto v) => v.Score is { } score ? F(Messages.Bell_VulnScore, score.ToString("0.0", CultureInfo.CurrentCulture)) : null;

        if (cves.Count > 1)
        {
            var worst = cves.OrderByDescending(c => c.Worst.Exploited).ThenByDescending(c => c.Worst.Score ?? 0).First();
            var exploited = cves.Count(c => c.Worst.Exploited);
            var ids = string.Join(',', cves.Select(c => c.Id.ToUpperInvariant()));
            return
            [
                new BellItemDto
                {
                    Key = Key("vuln", "group", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ids)))[..12]),
                    Family = BellFamily.Vulnerabilities, Title = F(Messages.Bell_VulnGroup, cves.Count),
                    Detail = Join(exploited > 0 ? F(Messages.Bell_VulnGroupExploited, exploited) : null,
                        F(Messages.Bell_VulnGroupWorst, Score(worst.Worst) is { } score ? $"{worst.Id}, {score}" : worst.Id)),
                    Link = "/reports/vulnerabilities", Icon = "wi-shield-breach", Tone = BellTone.Warning,
                    At = cves.Select(c => Since(c.Worst)).Max()
                }
            ];
        }

        return
        [
            .. cves.Select(c => new BellItemDto
            {
                Key = Key("vuln", c.Id.ToUpperInvariant()), Family = BellFamily.Vulnerabilities,
                Title = F(c.Worst.Severity == VulnerabilitySeverity.Critical ? Messages.Bell_VulnCritical : Messages.Bell_VulnExploited, c.Id, c.Names, c.Vms),
                Detail = Join(Score(c.Worst), c.Worst.Exploited ? Messages.Bell_VulnExploitedWord : null),
                Link = $"/reports/vulnerabilities?q={Uri.EscapeDataString(c.Id)}", Icon = "wi-shield-breach", Tone = BellTone.Warning, At = Since(c.Worst)
            })
        ];
    }

    /// <summary>
    ///     Fixes released for vulnerabilities that were waiting: one row per VM and per vulnerability ("Fix available for CVE-… on
    ///     docker-demo1: update"), leading to the Software tab of the page; several: a single row leading to the report. It stays until
    ///     the fix is installed.
    /// </summary>
    public static IReadOnlyList<BellItemDto> FromFixes(IEnumerable<FixAppearedDto> fixes)
    {
        ArgumentNullException.ThrowIfNull(fixes);
        var list = fixes.ToList();
        if (list.Count > 1)
        {
            var ids = string.Join(',', list.Select(f => $"{f.Guest.DatacenterId}/{f.Guest.VmId}/{f.Id.ToUpperInvariant()}").Order(StringComparer.Ordinal));
            return
            [
                new BellItemDto
                {
                    Key = Key("vuln", "fix", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ids)))[..12]),
                    Family = BellFamily.Vulnerabilities, Title = F(Messages.Bell_VulnFixGroup, list.Count),
                    Detail = string.Join(", ", list.Select(f => f.Guest.Name).Distinct(StringComparer.CurrentCulture)),
                    Link = "/reports/vulnerabilities", Icon = "bi-bandaid", Tone = BellTone.Info, At = list.Max(f => f.At)
                }
            ];
        }

        return
        [
            .. list.Select(f => new BellItemDto
            {
                Key = Key("vuln", "fix", f.Guest.DatacenterId, f.Guest.VmId.ToString(CultureInfo.InvariantCulture), f.Id.ToUpperInvariant()),
                Family = BellFamily.Vulnerabilities, Title = F(Messages.Vuln_Fix_One, f.Id, f.Guest.Name),
                Detail = f.Version is { } version ? F(Messages.Bell_VulnFixDetail, f.Package, version) : f.Package,
                Link = AppLinks.Guest(f.Guest.DatacenterId, f.Guest.VmId, "software"), Icon = "bi-bandaid", Tone = BellTone.Info, At = f.At
            })
        ];
    }

    /// <summary>Vulnerability that rings: critical according to its score, or currently exploited (KEV list).</summary>
    public static bool IsCritical(VulnerabilityDto vulnerability)
    {
        ArgumentNullException.ThrowIfNull(vulnerability);
        return vulnerability.Severity == VulnerabilitySeverity.Critical || vulnerability.Exploited;
    }

    /// <summary>Unreachable datacenters and PBS servers (red), then offline nodes of a datacenter that responds.</summary>
    /// <summary>A trigger of a pattern alert on the Logs: one row per trigger, leading to its lines.</summary>
    public static BellItemDto FromLogAlert(int number, string pattern, string sources, DateTimeOffset at, bool critical, string link) => new()
    {
        Key = Key("nodes", "log", number.ToString(System.Globalization.CultureInfo.InvariantCulture), at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        Family = BellFamily.Nodes, Title = F(Messages.Bell_LogAlert, number, pattern), Detail = sources, Link = link, Icon = "bi-journal-text",
        Tone = critical ? BellTone.Danger : BellTone.Warning, At = at
    };

    public static IReadOnlyList<BellItemDto> FromConnectivity(IEnumerable<InfraStatusDto> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        var items = new List<BellItemDto>();
        foreach (var status in statuses)
        {
            var link = status.Kind == EndpointKind.Pbs ? AppLinks.Pbs(status.Id) : AppLinks.Datacenter(status.Id);
            if (status.State == InfraState.Down)
            {
                var issue = status.Issues.Count > 0 ? status.Issues[0] : null;
                items.Add(new BellItemDto
                {
                    Key = Key("nodes", "dc", status.Id), Family = BellFamily.Nodes,
                    Title = issue is null or { Kind: ConnectivityIssueKind.Unreachable }
                        ? F(Messages.Bell_Unreachable, status.Name)
                        : F(Messages.Bell_Pair, status.Name, issue.Text),
                    Link = link, Icon = "bi-hdd-network", Tone = BellTone.Danger
                });
                continue;
            }

            items.AddRange(status.NodesOffline.Select(node => new BellItemDto
            {
                Key = Key("nodes", "node", status.Id, node), Family = BellFamily.Nodes, Title = F(Messages.Bell_Unreachable, node), Detail = status.Name,
                Link = AppLinks.Node(status.Id, node), Icon = "bi-hdd-network", Tone = BellTone.Danger
            }));
        }

        return items;
    }

    // ================================================================================================ panneau

    /// <summary>
    ///     The person's panel: rows of the families opened by their rights and followed; new ones first (most recent on top), then
    ///     those read less than <paramref name="readDays" /> days ago (last read on top); counts per family; badge = new ones.
    /// </summary>
    /// <param name="items">Rows from all sources (a duplicate key counts only once).</param>
    /// <param name="reads">The person's read marks: key → date.</param>
    /// <param name="allowed">Families their rights open.</param>
    /// <param name="muted">Families muted in My account.</param>
    /// <param name="readDays">Days a read row stays (Settings).</param>
    /// <param name="now">Now.</param>
    /// <param name="notes">Unreadable sources.</param>
    public static BellDto Build(IEnumerable<BellItemDto> items, IReadOnlyDictionary<string, DateTimeOffset> reads, IReadOnlySet<BellFamily> allowed,
        IReadOnlySet<BellFamily> muted, int readDays, DateTimeOffset now, IReadOnlyList<string>? notes = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(allowed);
        ArgumentNullException.ThrowIfNull(muted);
        var keep = now.AddDays(-Math.Max(1, readDays));
        // Pending access request: never hidden by a muted family or a read mark, as long as no admin has settled it.
        var shown = items.DistinctBy(i => i.Key, StringComparer.Ordinal)
            .Where(i => allowed.Contains(i.Family) && (!muted.Contains(i.Family) || Pinned(i)))
            .Select(i => i with { ReadAt = !Pinned(i) && reads.TryGetValue(i.Key, out var at) ? at : null })
            .Where(i => i.ReadAt is null || i.ReadAt >= keep)
            .ToList();
        var fresh = shown.Where(i => i.ReadAt is null).OrderBy(i => i.At is null).ThenByDescending(i => i.At).ThenBy(i => i.Family).ThenBy(i => i.Title, StringComparer.CurrentCulture);
        var read = shown.Where(i => i.ReadAt is not null).OrderByDescending(i => i.ReadAt).ThenBy(i => i.Title, StringComparer.CurrentCulture);
        return new BellDto
        {
            Items = [.. fresh, .. read],
            Families =
            [
                .. Families.Select(f => new BellFamilyDto
                {
                    Family = f, Allowed = allowed.Contains(f), Followed = !muted.Contains(f),
                    New = shown.Count(i => i.Family == f && i.ReadAt is null), Total = shown.Count(i => i.Family == f)
                })
            ],
            New = shown.Count(i => i.ReadAt is null), ReadDays = Math.Max(1, readDays), Notes = notes ?? []
        };
    }

    /// <summary>
    ///     Row that stays in the admins' bell as long as it is pending:
    ///     an access request, with "Accept". Neither a My account choice, nor a role default, nor "Mark all read" hides it.
    /// </summary>
    public static bool Pinned(BellItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Actions.Any(a => a.Kind == BellActionKind.AccessAccept);
    }

    /// <summary>Rows of the chosen filter (null: all), in their order.</summary>
    public static IReadOnlyList<BellItemDto> Filter(IEnumerable<BellItemDto> items, BellFamily? family)
    {
        ArgumentNullException.ThrowIfNull(items);
        return [.. items.Where(i => family is null || i.Family == family)];
    }

    /// <summary>"Mark all read": the keys of the new rows of the chosen filter (null: all families).</summary>
    public static IReadOnlyList<string> UnreadKeys(BellDto bell, BellFamily? family)
    {
        ArgumentNullException.ThrowIfNull(bell);
        return [.. Filter(bell.Items, family).Where(i => i.ReadAt is null).Select(i => i.Key)];
    }

    /// <summary>
    ///     Read marks to forget: those of a row missing from a source that was read without failure, at once for a state family (a new outage
    ///     will ring), after <paramref name="readDays" /> days for the others; a failed source keeps all its read marks.
    /// </summary>
    public static IReadOnlyList<string> StaleReads(IEnumerable<(string Key, BellFamily Family, DateTimeOffset ReadAt)> reads, IEnumerable<string> present,
        IReadOnlySet<BellFamily> readFamilies, int readDays, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(present);
        ArgumentNullException.ThrowIfNull(readFamilies);
        var here = present.ToHashSet(StringComparer.Ordinal);
        var keep = now.AddDays(-Math.Max(1, readDays));
        return
        [
            .. reads.Where(r => readFamilies.Contains(r.Family) && !here.Contains(r.Key) && (IsLive(r.Family) || r.ReadAt < keep)).Select(r => r.Key)
        ];
    }

    /// <summary>Key readable by a family (its prefix): that of a row, otherwise null.</summary>
    public static BellFamily? FamilyOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.Split(':', 2)[0] switch
        {
            "clients" => BellFamily.Clients,
            "tasks" => BellFamily.Tasks,
            "admin" => BellFamily.Admin,
            "vuln" => BellFamily.Vulnerabilities,
            "nodes" => BellFamily.Nodes,
            "backups" => BellFamily.Backups,
            "ops" => BellFamily.Operations,
            "labo" => BellFamily.Labo,
            _ => null
        };
    }

    /// <summary>Muted families, saved as text ("Nodes,Vulnerabilities").</summary>
    public static string FormatMuted(IEnumerable<BellFamily> muted)
    {
        ArgumentNullException.ThrowIfNull(muted);
        return string.Join(',', muted.Distinct().Order());
    }

    /// <summary>
    ///     Families muted by default for anyone who has not set anything in My account yet: a client-facing role does not receive
    ///     the vulnerabilities or nodes of the infrastructure; the others follow everything. A saved setting replaces this preset.
    /// </summary>
    public static IReadOnlySet<BellFamily> DefaultMuted(bool clientsFirst, IReadOnlySet<BellFamily> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        return clientsFirst && allowed.Contains(BellFamily.Clients) ? new HashSet<BellFamily> { BellFamily.Vulnerabilities, BellFamily.Nodes } : new HashSet<BellFamily>();
    }

    /// <summary>Muted families read back; an unknown name is ignored.</summary>
    public static IReadOnlySet<BellFamily> ParseMuted(string? text) =>
        TextRules.CommaList(text)
        .Select(p => Enum.TryParse<BellFamily>(p, ignoreCase: false, out var family) && Enum.IsDefined(family) ? family : (BellFamily?)null)
        .OfType<BellFamily>().ToHashSet();

    /// <summary>Subline of a bell row: family · detail · time, without repeating the family when the detail says it again ("Lab · Lab").</summary>
    public static string SubLine(string family, string? detail, string? when) =>
        string.Join(" · ", new[] { family, string.Equals(detail, family, StringComparison.OrdinalIgnoreCase) ? null : OneLine(detail), when }.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>Detail of a bell row on a single line (truncated preview): "sentence:\na\nb" becomes "sentence: a, b"; one object per line in the opened detail (notification log).</summary>
    private static string? OneLine(string? detail) =>
        detail?.Replace(":\n", ": ", StringComparison.Ordinal).Replace("\n", ", ", StringComparison.Ordinal);

    /// <summary>Short time of a row: "just now", "4 min ago", "15:02" (today), "yesterday 18:40", otherwise "20/10".</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var age = now - at;
        if (age < TimeSpan.FromMinutes(1))
            return Messages.Bell_JustNow;
        if (age < TimeSpan.FromHours(1))
            return F(Messages.Bell_MinutesAgo, (int)age.TotalMinutes);
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.Date == today ? time
            : local.Date == today.AddDays(-1) ? F(Messages.Bell_Yesterday, time)
            : local.ToString("dd/MM", CultureInfo.InvariantCulture);
    }

    private static string Who(string name) => name.Split('@')[0];

    /// <summary>"certificate: 23 d left" after "ACME:": a single colon per title ("ACME: certificate, 23 d left").</summary>
    private static string Comma(string label) =>
        label.IndexOf(':', StringComparison.Ordinal) is > 0 and var i ? $"{label[..i].TrimEnd()}, {label[(i + 1)..].TrimStart()}" : label;

    private static string Key(params string?[] parts) => string.Join(':', parts.Select(p => p ?? ""));

    private static string? Join(params string?[] parts) =>
        parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() is { Count: > 0 } list ? string.Join(" · ", list) : null;
}

/// <summary>An admin role received, read from the audit for the bell: audit line number, person, rendered detail, when.</summary>
public sealed record AdminGrantedLine(string Id, string PersonId, string PersonName, string? Detail, DateTimeOffset At);

/// <summary>Summary of a script update at startup, read from the audit for the admins' bell (text already rendered).</summary>
public sealed record ScriptsAutoLine(string Id, string Text, bool Success, DateTimeOffset At);

/// <summary>Dated passkey signature of an active schedule: schedule, its server, end, runs left, last run (or signature).</summary>
public sealed record ScheduleSignatureLine(string Id, string Name, string DatacenterName, DateTimeOffset End, int RunsLeft, DateTimeOffset At);

/// <summary>A VM removed from a schedule (or a schedule disabled for lack of a VM), read from the audit for its author's bell.</summary>
public sealed record ScheduleGuestLine(string Id, string Text, string? DatacenterName, DateTimeOffset At);
