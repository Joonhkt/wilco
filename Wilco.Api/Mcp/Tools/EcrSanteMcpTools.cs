using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: Health, reports": Health decisions (ignore, re-enable, known DR risk), replication and
///     relaunch of a migration, capacity plan (CPU targets, reference), log alerts, report mail, vulnerability snoozes. Each
///     tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />), its rate limit and its audited refusals; actions towards
///     Proxmox go through the arming as on screen; a deletion requires the name retyped by the person, checked before any call. The 2FA
///     of root is set up in the application only: its secret never goes through an agent.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class EcrSanteMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IHealthService health,
    IHealthGestures2Service gestures,
    ILoadCapacityPlanStore plans,
    ILoadReportService load,
    ILogsService logs,
    ILogAlertService alerts,
    IReportMailService reportMail,
    IVulnerabilityService vulnerabilities,
    ILogger<EcrSanteMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Typed = "The exact name asked, typed by the user to confirm (never filled in by you).";
    private const string LayoutHelp = "Report layout as JSON, the body of PUT /api/report-mail: {\"blocks\":[...],\"keywords\":[...]}. Omit to use the saved one.";
    private const int Shown = 50;

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ 2FA de root (application seulement)

    [McpServerTool(Name = "start_health_root_totp", Title = "Set root's 2FA (step 1)", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Root 2FA (Health) is set in the app only: its TOTP secret and recovery codes never go through an agent. Checks the rights, then refuses.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.StartRootTotpAsync))]
    public Task<string> StartHealthRootTotpAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        RootTotpAsync(datacenter, ct);

    [McpServerTool(Name = "apply_health_root_totp", Title = "Set root's 2FA (step 2)", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Root 2FA (Health) is set in the app only: its TOTP secret and recovery codes never go through an agent. Checks the rights, then refuses.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.ApplyRootTotpAsync))]
    public Task<string> ApplyHealthRootTotpAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        RootTotpAsync(datacenter, ct);

    // ------------------------------------------------------------------ Health decisions

    [McpServerTool(Name = "ignore_health", Title = "Ignore a health alert", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Ignore a health alert (reference target/check/subject from get_health) for a while: it leaves the counters until then, or sooner if it gets worse. " +
                 "Scope check: that check everywhere (admins).")]
    [McpMirror(typeof(HealthController), nameof(HealthController.IgnoreAsync))]
    public Task<string> IgnoreHealthAsync([Description("target= of the alert in get_health (datacenter or PBS id).")] [Required] [MaxLength(64)] string target,
        [Description("check= of the alert in get_health.")] [Required] [MaxLength(64)] string check,
        [Description("subject= of the alert in get_health; omit when it has none.")] [MaxLength(200)] string? subject = null,
        [Description("Reason.")] [AllowedValues(nameof(HealthIgnoreReason.FalsePositive), nameof(HealthIgnoreReason.AcceptedRisk), nameof(HealthIgnoreReason.Planned),
            nameof(HealthIgnoreReason.NotApplicable), nameof(HealthIgnoreReason.Resolved))] string reason = nameof(HealthIgnoreReason.AcceptedRisk),
        [Description("Alert: this alert only; Check: this check everywhere (admins).")] [AllowedValues(nameof(HealthIgnoreScope.Alert), nameof(HealthIgnoreScope.Check))]
        string scope = nameof(HealthIgnoreScope.Alert),
        [Description("Comment (required for some reasons).")] [MaxLength(500)] string? comment = null,
        [Description("Duration in days among those offered by the settings; omit for the default.")] [Range(1, 3650)] int? days = null,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            // Target first: a visible PBS, otherwise a visible datacenter (unknown or outside the scope: refusal traced before the service).
            var section = await gate.IsPbsTargetAsync(target.Trim(), ct)
                ? target.Trim()
                : (await gate.DatacenterAsync(target, ct, McpMirrors.ToolName(GetType(), nameof(IgnoreHealthAsync)))).Id;
            var key = HealthAlertRules.Key(section, check.Trim(), string.IsNullOrWhiteSpace(subject) ? null : subject.Trim());
            var decision = await health.IgnoreAsync(gate.User, new HealthIgnoreRequest
            {
                Key = key, Reason = Enum.Parse<HealthIgnoreReason>(reason), Scope = Enum.Parse<HealthIgnoreScope>(scope), Comment = comment, Days = days
            }, EverywhereAllowed, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_Ignore, decision.Title), InfraMcpRules.Describe(decision, Shown));
        }, ct);

    [McpServerTool(Name = "reactivate_health", Title = "Reactivate an ignored health alert", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("End a decision to ignore a health alert (id from get_health_decisions): the alert counts again.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.ReactivateAsync))]
    public Task<string> ReactivateHealthAsync([Description("Decision id (see get_health_decisions).")] [Range(1, long.MaxValue)] long id, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var decision = await health.ReactivateAsync(gate.User, id, EverywhereAllowed, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_Reactivate, decision.Title));
        }, ct);

    [McpServerTool(Name = "ignore_report_pra_risk", Title = "Accept a DR risk", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Accept as a known risk a VM that cannot be relocated in the DR report (Reports > DR): it leaves the counters for a while.")]
    [McpMirror(typeof(ReportsController), nameof(ReportsController.IgnorePraRiskAsync))]
    public Task<string> IgnoreReportPraRiskAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Comment.")] [MaxLength(500)] string? comment = null,
        [Description("Duration in days among those offered by the settings; omit for the default.")] [Range(1, 3650)] int? days = null,
        CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
        {
            var decision = await health.IgnorePraRiskAsync(gate.User, new PraIgnoreRequest { DatacenterId = dc.Id, VmId = vmId, Comment = comment, Days = days }, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_PraRisk, vmId), InfraMcpRules.Describe(decision, Shown));
        }, ct);

    // ------------------------------------------------------------------ Health actions (armed)

    [McpServerTool(Name = "replicate_health", Title = "Replicate VMs to another node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create one ZFS replication per VM to another node (Health > VMs that cannot be relocated; choices from get_health_replication_plan)." + Arming)]
    [McpMirror(typeof(HealthGesturesController), nameof(HealthGesturesController.ReplicateAsync))]
    public Task<string> ReplicateHealthAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMIDs to replicate.")] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("Target node.")] [Required] [MaxLength(64)] string target,
        [Description("Interval in minutes among those of the window (e.g. 15).")] [Range(1, 1440)] int intervalMinutes = 15,
        CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
        {
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var ids = vmIds.Distinct().ToList();
            return await gate.RunArmedAsync([.. ids.Select(v => new McpGesture(record, TokenArmingRules.HealthReplicate, v))], async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_EcrSante_Replicate, target.Trim()), await gestures.ReplicateAsync(new ReplicationRequest
                {
                    DatacenterId = dc.Id, VmIds = ids, Target = target.Trim(), IntervalMinutes = intervalMinutes
                }, gate.User, ct)), ct);
        }, ct);

    [McpServerTool(Name = "rerun_health", Title = "Rerun a failed migration", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Rerun a failed migration (UPID from get_health_migrations) after its checks: target and mode read in its log unless given." + Arming)]
    [McpMirror(typeof(HealthGesturesController), nameof(HealthGesturesController.RerunAsync))]
    public Task<string> RerunHealthAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("UPID of the failed migration.")] [Required] [MaxLength(256)] string upid,
        [Description("Other target node; omit for the one of the log.")] [MaxLength(64)] string? target = null,
        [Description("Online migration; omit for the mode of the log.")] bool? online = null,
        [Description("Move local disks too; omit for the mode of the log.")] bool? withLocalDisks = null,
        CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
        {
            var other = string.IsNullOrWhiteSpace(target) ? null : target.Trim();
            // Plan re-read (read): the verified VM and target that the migration action names in the arming request.
            var plan = await gestures.MigrationPlanAsync(dc.Id, upid.Trim(), other, ct);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.Migrate, plan.Task.VmId, TargetNode: plan.Target)], async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_EcrSante_Rerun, plan.Task.VmName, plan.Target), await gestures.RerunMigrationAsync(new MigrationRerunRequest
                {
                    DatacenterId = dc.Id, Upid = upid.Trim(), Target = other ?? "", Online = online ?? plan.Online, WithLocalDisks = withLocalDisks ?? plan.LocalDisks
                }, gate.User, ct)), ct);
        }, ct);

    // ------------------------------------------------------------------ capacity plan

    [McpServerTool(Name = "save_load_capacity_plan_target", Title = "Set a node's CPU target", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the CPU planned for a node in the capacity plan (Reports > Load): model, cores, threads. Nothing changes in Proxmox.")]
    [McpMirror(typeof(LoadCapacityPlanController), nameof(LoadCapacityPlanController.SaveTargetAsync))]
    public Task<string> SaveLoadCapacityPlanTargetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("CPU model.")] [Required] [MaxLength(64)] string model,
        [Description("Cores.")] [Range(1, 2048)] int cores,
        [Description("Threads.")] [Range(1, 4096)] int threads, CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrSante_LoadTarget, node.Trim()), InfraMcpRules.Describe(await plans.SaveTargetAsync(dc.Id, node.Trim(),
                new LoadCpuTargetRequest { Model = model.Trim(), Cores = cores, Threads = threads }, gate.User, ct), Shown)), ct);

    [McpServerTool(Name = "remove_load_capacity_plan_target", Title = "Remove a node's CPU target", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove the CPU planned for a node in the capacity plan. Ask the user to type the node name and pass it as confirmName.")]
    [McpMirror(typeof(LoadCapacityPlanController), nameof(LoadCapacityPlanController.RemoveTargetAsync))]
    public Task<string> RemoveLoadCapacityPlanTargetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
        {
            await plans.RemoveTargetAsync(dc.Id, node.Trim(), gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_LoadTargetRemoved, node.Trim()));
        }, ct, _ => InfraMcpRules.ConfirmsObject(confirmName, node.Trim()));

    [McpServerTool(Name = "save_load_capacity_plan_reference", Title = "Save the capacity reference", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Save the current load figures of a datacenter as its capacity reference (Reports > Load); the previous one goes to history.")]
    [McpMirror(typeof(LoadCapacityPlanController), nameof(LoadCapacityPlanController.SaveReferenceAsync))]
    public Task<string> SaveLoadCapacityPlanReferenceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Period read.")] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [Description("Consolidation.")] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX", CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
        {
            var read = await load.GetAsync(dc.Id, null, timeframe, cf, ct);
            var figures = read.Datacenters.SingleOrDefault() ?? throw ApiException.InvalidState(Messages.Load_Reference_NoCapacity);
            await plans.SaveReferenceAsync(figures, timeframe, cf, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_LoadReference, dc.Name));
        }, ct);

    [McpServerTool(Name = "remove_load_capacity_plan_reference", Title = "Remove the capacity reference", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove the capacity reference of a datacenter (Reports > Load). Ask the user to type the datacenter name and pass it as confirmName.")]
    [McpMirror(typeof(LoadCapacityPlanController), nameof(LoadCapacityPlanController.RemoveReferenceAsync))]
    public Task<string> RemoveLoadCapacityPlanReferenceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
        {
            await plans.RemoveReferenceAsync(dc.Id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_LoadReferenceRemoved, dc.Name));
        }, ct, dc => InfraMcpRules.ConfirmsObject(confirmName, dc.Name));

    // ------------------------------------------------------------------ alertes de journaux

    private const string PatternHelp = "Text (or regular expression) searched in the log lines.";
    private const string SourcesHelp = "Log sources (ids from the Logs page); empty: all.";
    private const string LevelsHelp = "Levels: Error, Warning, Info; empty: all.";
    private const string SystemsHelp = "Where to send it: Smtp, Teams...; empty: the bell only.";

    [McpServerTool(Name = "preview_log_alert", Title = "Preview a log alert", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("What a log alert would have caught on the recent logs (times it would have fired, matching lines). Nothing is saved.")]
    [McpMirror(typeof(LogAlertsController), nameof(LogAlertsController.PreviewAsync))]
    public Task<string> PreviewLogAlertAsync([Description(PatternHelp)] [Required] [MaxLength(500)] string pattern,
        [Description("True when the pattern is a regular expression.")] bool isRegex = false,
        [Description(SourcesHelp)] [MaxLength(50)] string[]? sources = null,
        [Description(LevelsHelp)] [MaxLength(3)] string[]? levels = null,
        [Description("Lines that fire the alert.")] [Range(1, 100000)] int threshold = 5,
        [Description("Within this many minutes.")] [Range(1, 1440)] int minutes = 10, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Describe(await logs.PreviewAsync(
            LogAlert(pattern, isRegex, sources, levels, threshold, minutes, nameof(LogAlertSeverity.Warning), null, true), gate.User, ct), Shown), ct);

    [McpServerTool(Name = "create_log_alert", Title = "Create a log alert", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a log alert (Logs > Alerts): fires when the pattern appears threshold times within minutes, then rings the bell and the chosen systems.")]
    [McpMirror(typeof(LogAlertsController), nameof(LogAlertsController.CreateAsync))]
    public Task<string> CreateLogAlertAsync([Description(PatternHelp)] [Required] [MaxLength(500)] string pattern,
        [Description("True when the pattern is a regular expression.")] bool isRegex = false,
        [Description(SourcesHelp)] [MaxLength(50)] string[]? sources = null,
        [Description(LevelsHelp)] [MaxLength(3)] string[]? levels = null,
        [Description("Lines that fire the alert.")] [Range(1, 100000)] int threshold = 5,
        [Description("Within this many minutes.")] [Range(1, 1440)] int minutes = 10,
        [Description("Severity.")] [AllowedValues(nameof(LogAlertSeverity.Info), nameof(LogAlertSeverity.Warning), nameof(LogAlertSeverity.Critical))]
        string severity = nameof(LogAlertSeverity.Warning),
        [Description(SystemsHelp)] [MaxLength(10)] string[]? systems = null,
        [Description("False to save it switched off.")] bool enabled = true, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var saved = await alerts.CreateAsync(LogAlert(pattern, isRegex, sources, levels, threshold, minutes, severity, systems, enabled), gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_LogAlert, saved.Number), InfraMcpRules.Describe(saved, Shown));
        }, ct);

    [McpServerTool(Name = "update_log_alert", Title = "Change a log alert", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a log alert (its number, given by create_log_alert or the Logs > Alerts page); what is left out is kept.")]
    [McpMirror(typeof(LogAlertsController), nameof(LogAlertsController.UpdateAsync))]
    public Task<string> UpdateLogAlertAsync([Description("Alert number.")] [Range(1, int.MaxValue)] int number,
        [Description(PatternHelp + " Omit to keep it.")] [MaxLength(500)] string? pattern = null,
        [Description("True when the pattern is a regular expression. Omit to keep it.")] bool? isRegex = null,
        [Description(SourcesHelp + " Omit to keep them.")] [MaxLength(50)] string[]? sources = null,
        [Description(LevelsHelp + " Omit to keep them.")] [MaxLength(3)] string[]? levels = null,
        [Description("Lines that fire the alert. Omit to keep it.")] [Range(1, 100000)] int? threshold = null,
        [Description("Within this many minutes. Omit to keep it.")] [Range(1, 1440)] int? minutes = null,
        [Description("Severity. Omit to keep it.")] [AllowedValues(nameof(LogAlertSeverity.Info), nameof(LogAlertSeverity.Warning), nameof(LogAlertSeverity.Critical))]
        string? severity = null,
        [Description(SystemsHelp + " Omit to keep them.")] [MaxLength(10)] string[]? systems = null,
        [Description("On or off. Omit to keep it.")] bool? enabled = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var current = (await alerts.ListAsync(ct)).FirstOrDefault(a => a.Number == number)
                          ?? throw ApiException.NotFound(F(Messages.Mcp_EcrSante_LogAlert, number));
            var request = new LogAlertRequest
            {
                Pattern = pattern ?? current.Pattern, IsRegex = isRegex ?? current.IsRegex, Sources = sources is null ? current.Sources : Trimmed(sources),
                Levels = levels is null ? current.Levels : Parsed<LogLineLevel>(levels), Threshold = threshold ?? current.Threshold, Minutes = minutes ?? current.Minutes,
                Severity = severity is null ? current.Severity : Enum.Parse<LogAlertSeverity>(severity),
                Systems = systems is null ? current.Systems : Parsed<IntegrationType>(systems), Enabled = enabled ?? current.Enabled
            };
            var saved = await alerts.UpdateAsync(number, request, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_LogAlert, saved.Number), InfraMcpRules.Describe(saved, Shown));
        }, ct);

    [McpServerTool(Name = "delete_log_alert", Title = "Delete a log alert", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a log alert. Ask the user to type the alert number and pass it as confirmName.")]
    [McpMirror(typeof(LogAlertsController), nameof(LogAlertsController.DeleteAsync))]
    public Task<string> DeleteLogAlertAsync([Description("Alert number.")] [Range(1, int.MaxValue)] int number,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            await alerts.DeleteAsync(number, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_LogAlertDeleted, number));
        }, ct, InfraMcpRules.ConfirmsObject(confirmName, number.ToString(CultureInfo.InvariantCulture)));

    // ------------------------------------------------------------------ mail de rapport

    [McpServerTool(Name = "save_report_mail", Title = "Save the report mail", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Save the layout of the report mail (blocks and keywords), like Save in the report configurator. Nothing is sent.")]
    [McpMirror(typeof(ReportMailController), nameof(ReportMailController.SaveAsync))]
    public Task<string> SaveReportMailAsync([Description("Report layout as JSON, the body of PUT /api/report-mail: {\"blocks\":[...],\"keywords\":[...]}.")]
        [Required] [MaxLength(65536)] string layout, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var saved = await reportMail.SaveAsync(await LayoutAsync(layout, ct), gate.User, ct);
            return InfraMcpRules.Done(Messages.Mcp_EcrSante_ReportMail, InfraMcpRules.Describe(saved, Shown));
        }, ct);

    [McpServerTool(Name = "preview_report_mail", Title = "Preview the report mail", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Subject and text of the report mail built on the latest figures, for a layout or the saved one. Nothing is sent.")]
    [McpMirror(typeof(ReportMailController), nameof(ReportMailController.PreviewAsync))]
    public Task<string> PreviewReportMailAsync([Description(LayoutHelp)] [MaxLength(65536)] string? layout = null,
        [Description("True for the short version.")] bool? shortVersion = null,
        [Description("Max lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.ReportPreview(await reportMail.PreviewAsync(await LayoutAsync(layout, ct), shortVersion, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "values_report_mail", Title = "Values of the report keywords", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Value of each keyword of a layout (or the saved one) on the latest figures. Nothing is saved or sent.")]
    [McpMirror(typeof(ReportMailController), nameof(ReportMailController.Values))]
    public Task<string> ValuesReportMailAsync([Description(LayoutHelp)] [MaxLength(65536)] string? layout = null,
        [Description("Max lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Describe(reportMail.Values(await LayoutAsync(layout, ct)), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "test_report_mail", Title = "Send a test report mail", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Send the report mail once now (a layout or the saved one) to a recipient, or to the usual ones; says whether it left.")]
    [McpMirror(typeof(ReportMailController), nameof(ReportMailController.TestAsync))]
    public Task<string> TestReportMailAsync([Description(LayoutHelp)] [MaxLength(65536)] string? layout = null,
        [Description("True for the short version.")] bool? shortVersion = null,
        [Description("Recipient address; omit for the usual recipients.")] [MaxLength(320)] string? recipient = null, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Describe(await reportMail.TestAsync(await LayoutAsync(layout, ct), shortVersion,
            string.IsNullOrWhiteSpace(recipient) ? null : recipient.Trim(), gate.User, ct), Shown), ct);

    // ------------------------------------------------------------------ failles

    [McpServerTool(Name = "mute_vulnerability", Title = "Mute a vulnerability", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Mute a vulnerability (CVE) or a package until a review date (Vulnerabilities page): it stops counting; the mute of the same target is replaced.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.MuteAsync))]
    public Task<string> MuteVulnerabilityAsync(
        [Description("Vulnerability (a CVE) or Package.")] [AllowedValues(nameof(VulnerabilityMuteKind.Vulnerability), nameof(VulnerabilityMuteKind.Package))]
        string kind,
        [Description("CVE id (CVE-2026-1234) or package name.")] [Required] [MaxLength(128)] string value,
        [Description("Reason.")] [Required] [MaxLength(500)] string reason,
        [Description("Review date (ISO 8601, e.g. 2027-01-31), within the bounds of the settings.")] [Required] [MaxLength(10)] string reviewOn,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            if (!DateOnly.TryParseExact(reviewOn.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var review))
                throw new McpException(F(Messages.Mcp_EcrInfra_DateInvalid, reviewOn.Trim()));
            var muted = await vulnerabilities.MuteAsync(gate.User, new VulnerabilityMuteRequest
            {
                Kind = Enum.Parse<VulnerabilityMuteKind>(kind), Value = value.Trim(), Reason = reason.Trim(), ReviewOn = review
            }, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_Mute, muted.Value), InfraMcpRules.Describe(muted, Shown));
        }, ct);

    [McpServerTool(Name = "unmute_vulnerability", Title = "Unmute a vulnerability", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Lift a mute (id from get_vulnerability_mutes): the vulnerability or package counts again.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.UnmuteAsync))]
    public Task<string> UnmuteVulnerabilityAsync([Description("Mute id (see get_vulnerability_mutes).")] [Range(1, long.MaxValue)] long id,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            await vulnerabilities.UnmuteAsync(gate.User, id, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrSante_Unmute, id));
        }, ct);

    // ------------------------------------------------------------------ commun

    /// <summary>Scope "this type of check everywhere": reserved to the <see cref="UserRoles.IgnoreHealthChecks" /> set, like the API.</summary>
    private bool EverywhereAllowed =>
        UserRoles.IgnoreHealthChecks.Split(',', StringSplitOptions.TrimEntries).Any(r => gate.User.Roles.Contains(r, StringComparer.Ordinal));

    /// <summary>2FA of root: checks of the mirrored action (refusals audited), then traced refusal: the secret never goes through an agent.</summary>
    private Task<string> RootTotpAsync(string datacenter, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id), tool, true, ct);
            throw await gate.RefusedAsync(tool, StatusCodes.Status403Forbidden, Messages.Mcp_EcrSante_RootTotpInApp);
        });

    /// <summary>
    ///     Write without a datacenter: checks of the mirrored action (rights, function, rate limit, refusals audited), retyped name checked before any call,
    ///     then the screen's service; its refusal (right, unknown object) is traced under "MCP outil".
    /// </summary>
    private Task<string> WriteAsync(Func<Task<string>> act, CancellationToken ct, bool confirmed = true, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), tool, true, ct);
            if (!confirmed)
                throw await gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            return await AuditedAsync(act, tool);
        });

    /// <summary>Write on a visible datacenter: same thing, the datacenter resolved first (outside the scope: refusal traced).</summary>
    private Task<string> DatacenterWriteAsync(string datacenter, Func<DatacenterDto, Task<string>> act, CancellationToken ct,
        Func<DatacenterDto, bool>? confirmed = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id), tool, true, ct);
            if (confirmed is not null && !confirmed(dc))
                throw await gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            return await AuditedAsync(() => act(dc), tool);
        });

    /// <summary>Refusal of the service (right, unknown object) traced, then returned; a locked datacenter is left to the arming (request by link).</summary>
    private async Task<string> AuditedAsync(Func<Task<string>> act, string tool)
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
        }
    }

    /// <summary>Layout given as JSON, otherwise the saved one (or the default one), like the window which starts from the saved one.</summary>
    private async Task<ReportLayoutDto> LayoutAsync(string? json, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (await reportMail.GetAsync(ct)).Layout;
        var (layout, error) = InfraMcpRules.ReportLayout(json);
        return layout ?? throw new McpException(error!);
    }

    private static LogAlertRequest LogAlert(string pattern, bool isRegex, string[]? sources, string[]? levels, int threshold, int minutes, string severity,
        string[]? systems, bool enabled) => new()
    {
        Pattern = pattern, IsRegex = isRegex, Sources = Trimmed(sources), Levels = Parsed<LogLineLevel>(levels), Threshold = threshold, Minutes = minutes,
        Severity = Enum.Parse<LogAlertSeverity>(severity), Systems = Parsed<IntegrationType>(systems), Enabled = enabled
    };

    /// <summary>Values of an enumeration list written as text; an unknown value is refused with the list of allowed values.</summary>
    private static IReadOnlyList<T> Parsed<T>(string[]? values) where T : struct, Enum =>
    [
        .. (values ?? []).Select(v => (v ?? "").Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(v => Enum.TryParse<T>(v, true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : throw new McpException(F(Messages.Mcp_EcrSante_InvalidChoice, v, string.Join(", ", Enum.GetNames<T>()))))
    ];

    private static IReadOnlyList<string> Trimmed(string[]? items) =>
        [.. (items ?? []).Select(s => (s ?? "").Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal)];

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
