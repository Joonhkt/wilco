using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: health, audit, load, steering and report histories". Reads only: each tool
///     takes over the checks of an API action (<see cref="McpMirrorAttribute" />) and calls the same service. The audit log stays
///     limited to the datacenters that the key reads; rerunning the checks or re-reading the load report modifies nothing in
///     Proxmox ("read" actions of the API, at the "strict" rate limit).
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectSante1McpTools(
    InfraMcpGate gate,
    IAuditRepository audits,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    IAccessContext access,
    IInventoryService inventory,
    IHealthService health,
    HealthFixRegistry fixes,
    IHealthGestures2Service gestures,
    ILoadReportService report,
    LoadReportEtaStore eta,
    LoadReportProgressStore progress,
    IPilotageService pilotage,
    IReportHistory history,
    IDatacenterRepository datacenters,
    ILogger<LectSante1McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string TimeframeHelp = "Period read: hour, day, week, month (default) or year.";
    private const string FunctionHelp = "MAX (default) or AVERAGE.";
    private const string AuditDatacenterHelp = "Datacenter or PBS server id, as listed by get_audit_datacenters.";

    [McpServerTool(Name = "get_audit", Title = "Read the audit journal", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Audit journal, newest first, on the datacenters the key reads. Filters: text (UPID: finds the task), period, module, action, type, datacenter, user, failures. Older: 'before'.")]
    [McpMirror(typeof(AuditController), nameof(AuditController.GetAsync))]
    public Task<string> GetAuditAsync([Description("Text to find.")] [MaxLength(200)] string? search = null,
        [Description("From (included), ISO date or date-time.")] DateTimeOffset? from = null,
        [Description("Until (excluded), ISO date or date-time.")] DateTimeOffset? to = null,
        [Description("Module of the entry.")] [MaxLength(64)] string? module = null,
        [Description("Action of the entry.")] [MaxLength(64)] string? action = null,
        [Description("Type of object, e.g. VM, Datacenter.")] [MaxLength(64)] string? entityType = null,
        [Description(AuditDatacenterHelp)] [MaxLength(64)] string? datacenterId = null,
        [Description("Correlation id (exact): the whole chain of one action.")] [MaxLength(64)] string? correlationId = null,
        [Description("Who did it: e-mail or id, contains.")] [MaxLength(128)] string? user = null,
        [Description("Object id (exact).")] [MaxLength(128)] string? entityId = null,
        [Description("Only the failures and refusals.")] bool failuresOnly = false,
        [Description("Marker of the previous answer (next page, older entries).")] [Range(0, long.MaxValue)] long? before = null,
        [Description("Entries per page (default 100, at most 500; also capped by the setting of the audit page).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var query = AuditQueryOf(search, from, to, module, action, entityType, datacenterId, correlationId, user, entityId, failuresOnly, before);
            Validate(query);
            query = query with { AllowedDatacenters = Allowed() };
            var size = Math.Clamp(InfraMcpRules.Limit(limit), 1, (int)settings.GetInteger(AuditSettings.PageMaxEntries));
            var page = await audits.QueryAsync(query with { PageSize = size }, ct);
            if (query.Before is null)
            {
                // First page: the count of filtered entries, capped.
                var cap = (int)settings.GetInteger(AuditSettings.CountMaxEntries);
                var count = await audits.CountAsync(query, cap, ct);
                page = page with { Total = Math.Min(count, cap), TotalCapped = count > cap };
            }

            return InfraMcpRules.AuditPageText(page, size);
        }, ct);

    [McpServerTool(Name = "get_audit_datacenters", Title = "List the datacenters of the audit", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Datacenters and PBS servers present in the audit journal (id and name only): the choices of the datacenter filter of get_audit, within the key's reach.")]
    [McpMirror(typeof(AuditController), nameof(AuditController.GetDatacentersAsync))]
    public Task<string> GetAuditDatacentersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await audits.GetDatacentersAsync(ct, Allowed()), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_audit_summary", Title = "Get the audit summary", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Summary of the administration page: entries of the last days, access denied in the last hours (who, on which datacenters) and the last successful administration changes.")]
    [McpMirror(typeof(AuditController), nameof(AuditController.GetSummaryAsync))]
    public Task<string> GetAuditSummaryAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var days = (int)settings.GetInteger(AuditSettings.SummaryDays);
            var hours = (int)settings.GetInteger(AuditSettings.SummaryHours);
            var now = time.GetUtcNow();
            var summary = await audits.SummarizeAsync(now.AddDays(-days), now.AddHours(-hours), (int)settings.GetInteger(AuditSettings.SummaryChanges), ct, Allowed());
            return InfraMcpRules.AuditSummary(summary with { Days = days, Hours = hours }, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "export_audit", Title = "Export the audit journal as CSV", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("CSV (';' separated) of the most recent audit entries with the same filters as get_audit, at most 'limit' lines. The export itself is written to the audit journal.")]
    [McpMirror(typeof(AuditController), nameof(AuditController.ExportAsync))]
    public Task<string> ExportAuditAsync([Description("Text to find.")] [MaxLength(200)] string? search = null,
        [Description("From (included), ISO date or date-time.")] DateTimeOffset? from = null,
        [Description("Until (excluded), ISO date or date-time.")] DateTimeOffset? to = null,
        [Description("Module of the entry.")] [MaxLength(64)] string? module = null,
        [Description("Action of the entry.")] [MaxLength(64)] string? action = null,
        [Description("Type of object, e.g. VM, Datacenter.")] [MaxLength(64)] string? entityType = null,
        [Description(AuditDatacenterHelp)] [MaxLength(64)] string? datacenterId = null,
        [Description("Correlation id (exact).")] [MaxLength(64)] string? correlationId = null,
        [Description("Who did it: e-mail or id, contains.")] [MaxLength(128)] string? user = null,
        [Description("Object id (exact).")] [MaxLength(128)] string? entityId = null,
        [Description("Only the failures and refusals.")] bool failuresOnly = false,
        [Description("Entries exported (default 100, at most 500; also capped by the export setting).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var query = AuditQueryOf(search, from, to, module, action, entityType, datacenterId, correlationId, user, entityId, failuresOnly, null);
            Validate(query);
            query = query with { AllowedDatacenters = Allowed() };
            var cap = Math.Min(InfraMcpRules.Limit(limit), (int)settings.GetInteger(AuditSettings.ExportMaxEntries));
            var page = await audits.QueryAsync(query with { PageSize = cap, Before = null }, ct);
            // There is one entry more than the cap: the file only has the most recent ones, and says so.
            int? truncatedAt = page.HasMore ? cap : null;
            var csv = AuditCsv.Build(page.Items, truncatedAt);
            await audit.LogAsync(Gate.User, AuditActions.AuditExport, AuditEntityTypes.Security, "audit", new AuditContext
            {
                EntityName = "Journal d'audit",
                Detail = AuditDetail.Of(nameof(Messages.AuditText_ExportEntries), page.Items.Count)
                         + (truncatedAt is null ? null : AuditDetail.Of(nameof(Messages.AuditText_ExportLimit), cap))
                         + AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditCsv.FilterSummary(query)
            });
            return csv;
        }, ct);

    [McpServerTool(Name = "get_audit_guest_deletion", Title = "Get the deletion of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last successful deletion of a VM number (who, when), read in the audit journal. A number that still carries a VM outside my rights answers like a number never seen.")]
    [McpMirror(typeof(AuditController), nameof(AuditController.GetGuestDeletionAsync))]
    public Task<string> GetAuditGuestDeletionAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Number the VM had.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc =>
            await AuditController.HidesLiveGuestAsync(inventory, access, dc, vmId, ct) ? Messages.Mcp_List_Empty
                : InfraMcpRules.Describe(await audits.GetGuestDeletionAsync(dc, vmId, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_audit_guest_life", Title = "Get the life of a deleted VM from the audit", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Life of a deleted VM read in the audit journal since the deletion of an older VM of the same number: creation, migrations and deletion, newest first.")]
    [McpMirror(typeof(AuditController), nameof(AuditController.GetGuestLifeAsync))]
    public Task<string> GetAuditGuestLifeAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Number the VM had.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc =>
            await AuditController.HidesLiveGuestAsync(inventory, access, dc, vmId, ct) ? Messages.Mcp_List_Empty
                : InfraMcpRules.Describe(await audits.GetGuestLifeAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "refresh_health", Title = "Run the health checks again", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Run every health check again (joins the run in progress), then give the items to look at, critical first, like get_health. Reads Proxmox, changes nothing; one run at a time.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.RefreshAsync))]
    public Task<string> RefreshHealthAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Health(await health.RefreshAsync(Gate.User, null, ct), null, InfraMcpRules.Limit(limit), FixableHealth), ct);

    [McpServerTool(Name = "refresh_health_target", Title = "Run the health checks of one datacenter again", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Run the health checks of one datacenter or PBS server again (the button of its block), then give the items to look at like get_health. Reads Proxmox, changes nothing.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.RefreshTargetAsync))]
    public Task<string> RefreshHealthTargetAsync([Description(DatacenterHelp + " Or a PBS server id (see list_pbs).")] [Required] [MaxLength(64)] string target,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var isPbs = await Gate.IsPbsTargetAsync(target.Trim(), ct);
            var datacenter = isPbs ? null : await Gate.DatacenterAsync(target, ct);
            var result = await health.RefreshAsync(Gate.User, isPbs ? target.Trim() : datacenter!.Id, ct);
            return InfraMcpRules.Health(result, datacenter?.Name, InfraMcpRules.Limit(limit), FixableHealth);
        }, ct);

    [McpServerTool(Name = "get_health_status", Title = "Get the state of the health checks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of the health checks: the run in progress (progress), the last complete run and the next automatic one; reduced to the datacenters the key reads.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.GetStatusAsync))]
    public Task<string> GetHealthStatusAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await health.GetStatusAsync(Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_health_history", Title = "Get the health history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last health runs, newest first: date, trigger, who, duration and items per severity; runs outside the key's datacenters are hidden.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.GetHistoryAsync))]
    public Task<string> GetHealthHistoryAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await health.GetHistoryAsync(Gate.User, InfraMcpRules.Limit(limit), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_health_decisions", Title = "Get the ignored health items", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Health items someone chose to ignore: those in force first, then the latest finished (reactivated, expired, lifted because the alert got worse), with the reason.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.GetDecisionsAsync))]
    public Task<string> GetHealthDecisionsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await health.GetDecisionsAsync(Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_health_replication_plan", Title = "Plan the replication of a health item", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Window 'Replicate to another node' of a health item: eligible VMs (ZFS), target nodes and free space. Read only: nothing is replicated.")]
    [McpMirror(typeof(HealthGesturesController), nameof(HealthGesturesController.ReplicationPlanAsync))]
    public Task<string> GetHealthReplicationPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("VM or CT numbers of the item (100 at most).")] [Required] [MinLength(1)] [MaxLength(100)] int[] vmIds,
        [Description("Source node. Omit for the node that carries the most eligible VMs.")] [MaxLength(64)] string? source = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await gestures.ReplicationPlanAsync(dc, [.. vmIds.Where(v => v > 0).Distinct().Take(100)],
            string.IsNullOrWhiteSpace(source) ? null : source.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_health_migrations", Title = "List the failed migrations", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Failed migrations of a datacenter that can be run again: VM, source and target, task and reason. Nothing is run again.")]
    [McpMirror(typeof(HealthGesturesController), nameof(HealthGesturesController.MigrationsAsync))]
    public Task<string> GetHealthMigrationsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await gestures.FailedMigrationsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_health_migration_plan", Title = "Plan the rerun of a failed migration", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Window 'Run the migration again': the log, the target and mode read in it, and the four checks, for a failed migration task (UPID of get_health_migrations). Nothing is run.")]
    [McpMirror(typeof(HealthGesturesController), nameof(HealthGesturesController.MigrationPlanAsync))]
    public Task<string> GetHealthMigrationPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("UPID of the failed migration task.")] [Required] [MaxLength(256)] string upid,
        [Description("Another target node to check. Omit for the one of the log.")] [MaxLength(64)] string? target = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await gestures.MigrationPlanAsync(dc, upid.Trim(),
            string.IsNullOrWhiteSpace(target) ? null : target.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_load_report", Title = "Get the load report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Load and optimisation report from the Proxmox RRD, one block per datacenter read in full (never summed): vCPU, busiest hour, saturated VMs, RAM, hosts, Ceph. Facts, no advice.")]
    [McpMirror(typeof(LoadReportController), nameof(LoadReportController.GetAsync))]
    public Task<string> GetLoadReportAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description("Nodes, comma separated. Omit for all.")] [MaxLength(1024)] string? node = null,
        [Description(TimeframeHelp)] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [Description(FunctionHelp)] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX",
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(() => LoadAsync(datacenter, node, timeframe, cf, false, limit, ct), ct);

    [McpServerTool(Name = "refresh_load_report", Title = "Read the load report again", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Like get_load_report, but the hardware kept in memory for these datacenters (management card, SSH of each node) is forgotten and read again. Reads only; slower, limited rate.")]
    [McpMirror(typeof(LoadReportController), nameof(LoadReportController.RefreshAsync))]
    public Task<string> RefreshLoadReportAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description("Nodes, comma separated. Omit for all.")] [MaxLength(1024)] string? node = null,
        [Description(TimeframeHelp)] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [Description(FunctionHelp)] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX",
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(() => LoadAsync(datacenter, node, timeframe, cf, true, limit, ct), ct);

    [McpServerTool(Name = "get_load_report_raw", Title = "Get the raw data of the load report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Raw data zip of the load report (csv files, no secret): without 'file' the list of files with lines and size; with 'file' its first lines.")]
    [McpMirror(typeof(LoadReportController), nameof(LoadReportController.GetRawAsync))]
    public Task<string> GetLoadReportRawAsync([Description(DatacenterHelp + " Omit for all (one folder each).")] [MaxLength(64)] string? datacenter = null,
        [Description("Nodes, comma separated. Omit for all.")] [MaxLength(1024)] string? node = null,
        [Description(TimeframeHelp)] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [Description(FunctionHelp)] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX",
        [Description("File of the list to read, e.g. inventaire.csv (or folder/inventaire.csv). Omit to list the files.")] [MaxLength(200)] string? file = null,
        [Description("Lines of the file to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var export = await report.ExportAsync(await DatacenterIdAsync(datacenter, ct), Blank(node), timeframe, cf, ct);
            await using var zip = new MemoryStream();
            await export.WriteToAsync(zip, ct);
            zip.Position = 0;
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            var files = new List<(string Name, IReadOnlyList<string> Lines, long Bytes)>();
            foreach (var entry in archive.Entries.Where(e => e.Length > 0))
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                files.Add((entry.FullName, InfraMcpRules.RawLines(await reader.ReadToEndAsync(ct)), entry.Length));
            }

            if (string.IsNullOrWhiteSpace(file))
                return InfraMcpRules.LoadRawFiles([.. files.Select(f => (f.Name, f.Lines.Count, f.Bytes))], InfraMcpRules.MaxLimit);
            var wanted = file.Trim();
            var found = files.FirstOrDefault(f => string.Equals(f.Name, wanted, StringComparison.OrdinalIgnoreCase)
                                                  || f.Name.EndsWith("/" + wanted, StringComparison.OrdinalIgnoreCase));
            return found.Name is null
                ? InfraMcpRules.LoadRawFiles([.. files.Select(f => (f.Name, f.Lines.Count, f.Bytes))], InfraMcpRules.MaxLimit)
                : InfraMcpRules.LoadRawFile(found.Name, found.Lines, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_load_report_eta", Title = "Get the expected duration of the load report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Expected duration in seconds of reading the load report (median of the last readings with the same key, else the catalogue duration).")]
    [McpMirror(typeof(LoadReportController), nameof(LoadReportController.GetEta))]
    public Task<string> GetLoadReportEtaAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description(TimeframeHelp)] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [Description("The refresh button (reads the hardware too).")] bool refresh = false, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(new LoadReportEtaDto(eta.Seconds(await DatacenterIdAsync(datacenter, ct), timeframe, refresh)), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_load_report_progress", Title = "Get the progress of a load report reading", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Real steps of a load report reading started by the page with a read id: rank out of total, step, progress, failure, time left. Unknown id: known = no.")]
    [McpMirror(typeof(LoadReportController), nameof(LoadReportController.GetProgress))]
    public Task<string> GetLoadReportProgressAsync([Description("Read id given to the reading by the page.")] [MaxLength(64)] string? readId = null, CancellationToken ct = default) =>
        ReadAsync(() => Task.FromResult(InfraMcpRules.Describe(progress.Snapshot(Blank(readId)), InfraMcpRules.MaxLimit)), ct);

    [McpServerTool(Name = "get_pilotage", Title = "Get the steering figures", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Steering widgets data with the settings assumptions (costs, minutes saved): teams, profiles, top users, infrastructure and lab costs, 90-day history, return on investment.")]
    [McpMirror(typeof(PilotageController), nameof(PilotageController.GetAsync))]
    public Task<string> GetPilotageAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await pilotage.GetAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_report_history_runs", Title = "Get the kept runs of a report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Kept runs of a report (its History tab), newest first, on the datacenters the key reads. Empty: nothing kept yet.")]
    [McpMirror(typeof(ReportHistoryController), nameof(ReportHistoryController.GetRunsAsync))]
    public Task<string> GetReportHistoryRunsAsync([Description("Report.")] [Required] [AllowedValues("Vulnerabilities", "Backups", "Updates", "Capacity", "Ceph")] string kind,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await history.GetRunsAsync(Enum.Parse<ReportHistoryKind>(kind), Reads, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_report_history_vulnerabilities", Title = "Get the vulnerability history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Vulnerabilities of the visible VMs: open ones (first seen on) and fixed ones within the set delay (fixed on). Empty: nothing kept yet.")]
    [McpMirror(typeof(ReportHistoryController), nameof(ReportHistoryController.GetVulnerabilitiesAsync))]
    public Task<string> GetReportHistoryVulnerabilitiesAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var found = await history.GetVulnerabilityHistoryAsync(Reads,
                await ReportsPerimeter.PartialAsync(access.Scope(Capabilities.Infrastructure), datacenters, inventory, ct), ct);
            var names = await NodeNamesAsync(found.Open.Select(o => (o.DatacenterId, o.VmId)).Concat(found.Fixed.Select(f => (f.DatacenterId, f.VmId))), ct);
            return InfraMcpRules.VulnerabilityHistory(found, (dc, key) => names.GetValueOrDefault((dc, key)), InfraMcpRules.Limit(limit));
        }, ct);

    /// <summary>
    ///     Names of the nodes carrying a vulnerability (negative internal number), read from the inventory of the fully read datacenters only;
    ///     unreadable inventory: no name (the line says "node").
    /// </summary>
    private async Task<Dictionary<(string, int), string>> NodeNamesAsync(IEnumerable<(string DatacenterId, int VmId)> findings, CancellationToken ct)
    {
        var names = new Dictionary<(string, int), string>();
        var wanted = findings.Where(k => HostSoftwareRules.IsNode(k.VmId)).Select(k => k.DatacenterId).Distinct(StringComparer.Ordinal).Where(Reads).ToList();
        if (wanted.Count == 0)
            return names;
        foreach (var record in (await datacenters.GetAllAsync(ct)).Where(d => wanted.Contains(d.Id, StringComparer.Ordinal)))
        {
            try
            {
                foreach (var node in await inventory.GetNodesAsync(record, ct))
                    names[(record.Id, HostSoftwareRules.NodeKey(node.Name))] = node.Name;
            }
            catch (ApiException)
            {
                // Nodes unreadable for now: the vulnerability remains, said as "node".
            }
        }

        return names;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private bool FixableHealth(string check) => fixes.Find(check) is { IsExisting: false };

    private bool Reads(string datacenterId) => access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId);

    /// <summary>Datacenters whose log the key reads: null with the right on "all".</summary>
    private IReadOnlyList<string>? Allowed() => AuditRules.AllowedDatacenters(access.Scope(Capabilities.AuditRead));

    private async Task<string?> DatacenterIdAsync(string? datacenter, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(datacenter) ? null : (await Gate.DatacenterAsync(datacenter, ct)).Id;

    private static AuditQuery AuditQueryOf(string? search, DateTimeOffset? from, DateTimeOffset? to, string? module, string? action, string? entityType, string? datacenterId,
        string? correlationId, string? user, string? entityId, bool failuresOnly, long? before) =>
        new()
        {
            Search = Blank(search),
            From = from,
            To = to,
            Module = Blank(module),
            Action = Blank(action),
            EntityType = Blank(entityType),
            DatacenterId = Blank(datacenterId),
            CorrelationId = Blank(correlationId),
            User = Blank(user),
            EntityId = Blank(entityId),
            FailuresOnly = failuresOnly,
            Before = before
        };

    private static void Validate(AuditQuery query)
    {
        if (HistoryValidator.Audit(query) is { } error)
            throw ApiException.Validation(error);
    }

    private async Task<string> LoadAsync(string? datacenter, string? node, string timeframe, string cf, bool refresh, int? limit, CancellationToken ct)
    {
        var dc = await DatacenterIdAsync(datacenter, ct);
        var result = await TimedAsync(dc, timeframe, refresh, token => report.GetAsync(dc, Blank(node), timeframe, cf, refresh, token), ct);
        return InfraMcpRules.LoadReportText(result, InfraMcpRules.Limit(limit));
    }

    /// <summary>Like the API: the duration of the read is kept to predict the next one.</summary>
    private async Task<LoadReportDto> TimedAsync(string? datacenter, string timeframe, bool refresh, Func<CancellationToken, Task<LoadReportDto>> read, CancellationToken ct)
    {
        using var scope = progress.Begin(null, eta.Seconds(datacenter, timeframe, refresh));
        var watch = Stopwatch.StartNew();
        var result = await read(ct);
        eta.Record(datacenter, timeframe, refresh, watch.Elapsed);
        return result;
    }
}
