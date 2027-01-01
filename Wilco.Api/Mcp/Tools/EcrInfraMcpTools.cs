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
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: infrastructure": certificates, cloud-init templates, HA rules, scheduled backups, datacenter
///     options, ISOs and pools. Each tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />), its rate limit,
///     then the arming as on screen (action named in the request, <see cref="TokenArmingRules" />), and calls the same service; an action
///     that deletes requires the name retyped by the person, checked before any call.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class EcrInfraMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    ICertificatesService certificateService,
    ICloudModelService models,
    ICloudTemplateService templates,
    IClusterConfigService config,
    IIsoService isos,
    IIsoEjectService ejects,
    IIsoMoveService moves,
    IPoolsService pools,
    ILogger<EcrInfraMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Typed = "The exact name of the object, typed by the user to confirm (never filled in by you).";
    private const int Shown = 50;

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ certificats

    [McpServerTool(Name = "import_certificate_node", Title = "Import a node certificate", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Import a PEM certificate chain and its key on a node, like Import on the Certificates page. Key never logged, never returned." + Arming)]
    [McpMirror(typeof(CertificatesController), nameof(CertificatesController.ImportNodeAsync))]
    public Task<string> ImportCertificateNodeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("PEM certificate chain (server certificate first).")] [Required] [MaxLength(65536)] string certificates,
        [Description("PEM private key of the certificate. Never logged, never returned.")] [Required] [MaxLength(16384)] string key,
        CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.NodeCertificate, _ => Node(node), async dc =>
        {
            var result = await certificateService.ImportNodeAsync(dc.Id, Node(node), new NodeCertificateImportRequest { Certificates = certificates, Key = key },
                gate.User, ct);
            return InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Certificate, Node(node)), result)
                   + (result.Warning is { Length: > 0 } warning ? " " + warning : "");
        }, ct, invalid: Entities.Validation.ProxmoxValidator.NodeName(node.Trim()));

    [McpServerTool(Name = "accept_certificate_fingerprint", Title = "Accept the new TLS fingerprint", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Pin the new TLS fingerprint a datacenter presents (Certificates page); refused if either fingerprint changed meanwhile." + Arming)]
    [McpMirror(typeof(CertificatesController), nameof(CertificatesController.AcceptFingerprintAsync))]
    public Task<string> AcceptCertificateFingerprintAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Fingerprint pinned today (SHA-256, AA:BB:...).")] [Required] [MaxLength(128)] string oldFingerprint,
        [Description("New fingerprint presented by the datacenter.")] [Required] [MaxLength(128)] string newFingerprint,
        CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.Fingerprint,
            _ => Entities.Validation.ProxmoxValidator.NormalizeFingerprint(newFingerprint) ?? newFingerprint.Trim(), async dc =>
            {
                await certificateService.AcceptFingerprintAsync(dc.Id, new FingerprintAcceptRequest { OldFingerprint = oldFingerprint.Trim(), NewFingerprint = newFingerprint.Trim() },
                    gate.User, ct);
                return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_Fingerprint, dc.Name));
            }, ct);

    [McpServerTool(Name = "audit_certificate_wilco", Title = "Record the interface certificate import", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Write the audit line of an import or regeneration of the interface HTTPS certificate: subject, fingerprint, expiry, failure if any. Nothing else changes.")]
    [McpMirror(typeof(CertificatesController), nameof(CertificatesController.AuditWilcoAsync))]
    public Task<string> AuditCertificateWilcoAsync([Description("Certificate subject.")] [Required] [MaxLength(512)] string subject,
        [Description("SHA-256 fingerprint of the certificate.")] [Required] [MaxLength(128)] string fingerprint,
        [Description("Expiry date (ISO 8601, e.g. 2027-01-31).")] [Required] [MaxLength(40)] string notAfter,
        [Description("False when the import failed.")] bool success = true,
        [Description("True for a regenerated self-signed certificate, false for an import.")] bool regenerated = false,
        [Description("Failure reason when success is false.")] [MaxLength(500)] string? error = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            if (!DateTimeOffset.TryParse(notAfter.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expiry))
                throw new McpException(F(Messages.Mcp_EcrInfra_DateInvalid, notAfter.Trim()));
            await certificateService.AuditWilcoAsync(new WilcoCertificateAuditRequest
            {
                Subject = subject.Trim(), Fingerprint = fingerprint.Trim(), NotAfter = expiry, Success = success, Regenerated = regenerated, Error = error
            }, gate.User, ct);
            return InfraMcpRules.Done(Messages.Mcp_EcrInfra_CertificateAudit);
        });

    // ------------------------------------------------------------------ cloud-init templates

    [McpServerTool(Name = "start_cloud_model", Title = "Create or refresh a cloud-init template", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create or refresh the cloud-init template of a followed image (see get_cloud_models). A job: follow it with get_job." + Arming)]
    [McpMirror(typeof(CloudModelsController), nameof(CloudModelsController.StartAsync))]
    public Task<string> StartCloudModelAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Followed image id (e.g. debian-12, see get_cloud_models).")] [Required] [MaxLength(64)] string image,
        CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.CloudModel, _ => image.Trim(), async dc =>
            InfraMcpRules.Job(F(Messages.Mcp_EcrInfra_CloudModel, image.Trim()), await models.StartAsync(dc.Id, image.Trim(), gate.User, ct)), ct);

    [McpServerTool(Name = "fix_cloud_template", Title = "Fix a cloud-init template", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Fix the cloud-init settings of a QEMU template (drive, serial console, agent...), like Fix on ISO and images > Templates. " +
                 "Refused when nothing is to fix." + Arming)]
    [McpMirror(typeof(CloudTemplatesController), nameof(CloudTemplatesController.FixAsync))]
    public Task<string> FixCloudTemplateAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.CloudTemplateFix, vmId)], async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_CloudTemplate, guest.DisplayName), await templates.FixAsync(dc.Id, vmId, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ HA rules

    private const string HaNodes = "Nodes of the rule, 'node' or 'node:priority' (e.g. pve1:2). Node affinity only.";
    private const string HaResources = "HA resources of the rule (e.g. vm:101, ct:102).";

    [McpServerTool(Name = "create_cluster_ha", Title = "Create an HA rule", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create an HA rule like the HA tab: node affinity (nodes, priorities) or resource affinity (together or apart)." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.CreateHaAsync))]
    public Task<string> CreateClusterHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Rule name: letters, digits, '-' or '_'.")] [Required] [MaxLength(64)] string name,
        [Description("node-affinity, resource-affinity or group.")] [AllowedValues(HaRuleKinds.Node, HaRuleKinds.Resource, HaRuleKinds.Group)] string kind = HaRuleKinds.Node,
        [Description(HaNodes)] [MaxLength(64)] string[]? nodes = null,
        [Description(HaResources)] [MaxLength(500)] string[]? resources = null,
        [Description("Node affinity: only these nodes (strict).")] bool strict = false,
        [Description("Group only: move back to the preferred node.")] bool failback = true,
        [Description("Resource affinity: positive (together) or negative (apart).")] [AllowedValues(HaRuleKinds.Together, HaRuleKinds.Apart)] string? affinity = null,
        [Description("Comment.")] [MaxLength(200)] string? comment = null,
        [Description("False to save the rule switched off.")] bool enabled = true, CancellationToken ct = default) =>
        SaveHaAsync(datacenter, null, name, kind, nodes, resources, strict, failback, affinity, comment, enabled, ct);

    [McpServerTool(Name = "update_cluster_ha", Title = "Replace an HA rule", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Replace an HA rule (see get_cluster_ha) with the full definition given here, like the pencil of the HA tab." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.UpdateHaAsync))]
    public Task<string> UpdateClusterHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Rule name (see get_cluster_ha).")] [Required] [MaxLength(64)] string name,
        [Description("node-affinity, resource-affinity or group.")] [AllowedValues(HaRuleKinds.Node, HaRuleKinds.Resource, HaRuleKinds.Group)] string kind = HaRuleKinds.Node,
        [Description(HaNodes)] [MaxLength(64)] string[]? nodes = null,
        [Description(HaResources)] [MaxLength(500)] string[]? resources = null,
        [Description("Node affinity: only these nodes (strict).")] bool strict = false,
        [Description("Group only: move back to the preferred node.")] bool failback = true,
        [Description("Resource affinity: positive (together) or negative (apart).")] [AllowedValues(HaRuleKinds.Together, HaRuleKinds.Apart)] string? affinity = null,
        [Description("Comment.")] [MaxLength(200)] string? comment = null,
        [Description("False to switch the rule off.")] bool enabled = true, CancellationToken ct = default) =>
        SaveHaAsync(datacenter, name.Trim(), name, kind, nodes, resources, strict, failback, affinity, comment, enabled, ct);

    [McpServerTool(Name = "delete_cluster_ha", Title = "Delete an HA rule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete an HA rule or group. Ask the user to type the rule name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.DeleteHaAsync))]
    public Task<string> DeleteClusterHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Rule name (see get_cluster_ha).")] [Required] [MaxLength(64)] string name,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.HaRuleDelete, _ => name.Trim(), async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_HaRule, name.Trim()),
                InfraMcpRules.HaRules(await config.DeleteHaAsync(dc.Id, name.Trim(), confirmName.Trim(), gate.User, ct), Shown)), ct,
            confirmed: InfraMcpRules.ConfirmsObject(confirmName, name.Trim()));

    private Task<string> SaveHaAsync(string datacenter, string? existing, string name, string kind, string[]? nodes, string[]? resources, bool strict,
        bool failback, string? affinity, string? comment, bool enabled, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var (list, error) = InfraMcpRules.HaNodes(nodes);
        var request = new HaRuleRequest
        {
            Name = name.Trim(), Kind = kind, Nodes = list, Resources = [.. (resources ?? []).Select(r => r.Trim()).Where(r => r.Length > 0)], Strict = strict,
            Failback = failback, Affinity = affinity, Comment = comment, Enabled = enabled
        };
        return DatacenterGestureAsync(datacenter, TokenArmingRules.HaRule, _ => name.Trim(), async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_HaRule, name.Trim()),
                InfraMcpRules.HaRules(await config.SaveHaAsync(dc.Id, existing, request, gate.User, ct), Shown)), ct, invalid: error, method: method);
    }

    // ------------------------------------------------------------------ scheduled backups

    [McpServerTool(Name = "create_cluster_backup_job", Title = "Create a scheduled backup", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a scheduled backup job like New on the Backups tab: schedule, storage, mode, VMs (all, list or pool), retention." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.CreateBackupJobAsync))]
    public Task<string> CreateClusterBackupJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Job id: letters, digits, '-' or '_' (e.g. backup-nightly).")] [Required] [MaxLength(64)] string id,
        [Description("Proxmox calendar event (e.g. 'sun 01:00', '*-*-* 02:30').")] [Required] [MaxLength(100)] string schedule,
        [Description("Backup storage (see get_backup_storage).")] [Required] [MaxLength(64)] string storage,
        [Description("all, vmIds or pool.")] [AllowedValues("all", "vmIds", "pool")] string selection = "all",
        [Description("VMIDs when selection is vmIds.")] [MaxLength(TokenArmingRules.MaxObjects)] int[]? vmIds = null,
        [Description("VMIDs left out when selection is all.")] [MaxLength(TokenArmingRules.MaxObjects)] int[]? excluded = null,
        [Description("Pool when selection is pool.")] [MaxLength(64)] string? pool = null,
        [Description("Only the VMs of this node. Omit for all nodes.")] [MaxLength(64)] string? node = null,
        [Description("snapshot, suspend or stop.")] [AllowedValues("snapshot", "suspend", "stop")] string mode = "snapshot",
        [Description("zstd, lzo, gzip or 0 (none).")] [AllowedValues("zstd", "lzo", "gzip", "0")] string compress = "zstd",
        [Description("Keep the last N backups.")] [Range(0, 10000)] int? keepLast = null,
        [Description("Keep N hourly backups.")] [Range(0, 10000)] int? keepHourly = null,
        [Description("Keep N daily backups.")] [Range(0, 10000)] int? keepDaily = null,
        [Description("Keep N weekly backups.")] [Range(0, 10000)] int? keepWeekly = null,
        [Description("Keep N monthly backups.")] [Range(0, 10000)] int? keepMonthly = null,
        [Description("Note template ({{guestname}}, {{vmid}}...).")] [MaxLength(200)] string? notesTemplate = null,
        [Description("Comment.")] [MaxLength(200)] string? comment = null,
        [Description("Bandwidth limit in KiB/s.")] [Range(0, long.MaxValue)] long? bwLimitKib = null,
        [Description("Run a missed run at the next start.")] bool? repeatMissed = null,
        [Description("False to create it switched off.")] bool enabled = true, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.BackupJobEdit, _ => id.Trim(), async dc =>
        {
            var request = new BackupJobRequest
            {
                Id = id.Trim(), Enabled = enabled, Schedule = schedule.Trim(), Storage = storage.Trim(), Mode = mode, Compress = compress,
                Selection = Enum.Parse<BackupSelection>(selection, true), VmIds = vmIds ?? [], Excluded = excluded ?? [], Pool = pool?.Trim(), Node = node?.Trim(),
                KeepLast = keepLast, KeepHourly = keepHourly, KeepDaily = keepDaily, KeepWeekly = keepWeekly, KeepMonthly = keepMonthly,
                NotesTemplate = notesTemplate, Comment = comment, BwLimitKib = bwLimitKib, RepeatMissed = repeatMissed
            };
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_BackupJob, id.Trim()),
                InfraMcpRules.BackupJobs(await config.SaveBackupJobAsync(dc.Id, null, request, gate.User, ct), Shown));
        }, ct);

    [McpServerTool(Name = "delete_cluster_backup_job", Title = "Delete a scheduled backup", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a scheduled backup job (see list_backup_jobs); the backups already made stay. Ask the user to type the job id and pass " +
                 "it as confirmName." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.DeleteBackupJobAsync))]
    public Task<string> DeleteClusterBackupJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Backup job id (see list_backup_jobs).")] [Required] [MaxLength(64)] string id,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.BackupJobDelete, _ => id.Trim(), async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_BackupJob, id.Trim()),
                InfraMcpRules.BackupJobs(await config.DeleteBackupJobAsync(dc.Id, id.Trim(), confirmName.Trim(), gate.User, ct), Shown)), ct,
            confirmed: InfraMcpRules.ConfirmsObject(confirmName, id.Trim()));

    [McpServerTool(Name = "run_cluster_backup_job", Title = "Run a scheduled backup now", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a scheduled backup job now, like 'Run now' on the Backups tab: one backup task per node, follow them with list_tasks." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.RunBackupJobAsync))]
    public Task<string> RunClusterBackupJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Backup job id (see list_backup_jobs).")] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.BackupJobRun, _ => id.Trim(), async dc =>
        {
            await config.RunBackupJobAsync(dc.Id, id.Trim(), gate.User, ct);
            return string.Format(C, Messages.Mcp_Op_Started, F(Messages.Mcp_EcrInfra_BackupJob, id.Trim()));
        }, ct);

    [McpServerTool(Name = "change_cluster_backup_jobs", Title = "Change several scheduled backups", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change several scheduled backup jobs at once, like the bulk bar of the Backups tab: enable, disable, set the storage or the " +
                 "schedule (value)." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.ChangeBackupJobsAsync))]
    public Task<string> ChangeClusterBackupJobsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("enable, disable, storage or schedule.")] [Required] [AllowedValues("enable", "disable", "storage", "schedule")] string change,
        [Description("Backup job ids (see list_backup_jobs).")] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] string[] jobIds,
        [Description("New storage or schedule (storage and schedule only).")] [MaxLength(100)] string? value = null, CancellationToken ct = default)
    {
        var ids = jobIds.Select(j => (j ?? "").Trim()).Where(j => j.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var name = TokenArmingRules.ObjectName($"{change}{(string.IsNullOrWhiteSpace(value) ? "" : " " + value.Trim())} : {string.Join(' ', ids)}");
        return DatacenterGestureAsync(datacenter, TokenArmingRules.BackupJobEdit, _ => name, async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_BackupJob, string.Join(' ', ids)),
                InfraMcpRules.BackupJobs(await config.ChangeBackupJobsAsync(dc.Id, new BackupJobsChangeRequest
                {
                    Change = Enum.Parse<BackupJobsChange>(change, true), JobIds = ids, Value = value?.Trim()
                }, gate.User, ct), Shown)), ct);
    }

    // ------------------------------------------------------------------ datacenter options

    [McpServerTool(Name = "save_cluster_options", Title = "Change the datacenter options", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change one group of datacenter options (Options tab): JSON of the fields to change, camelCase (migrationType, bwMigration...)." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.SaveOptionsAsync))]
    public Task<string> SaveClusterOptionsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Migration, Bandwidth, Ha, NextId, Tags, Console or Misc.")] [Required]
        [AllowedValues("Migration", "Bandwidth", "Ha", "NextId", "Tags", "Console", "Misc")] string group,
        [Description("JSON object of the fields to change, e.g. {\"migrationType\":\"insecure\"}.")] [Required] [MaxLength(8192)] string values,
        CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.ClusterOptions, _ => group, async dc =>
        {
            var current = await config.GetOptionsAsync(dc.Id, ct);
            var (merged, error) = InfraMcpRules.MergeOptions(current.Values, values);
            if (merged is null)
                throw new McpException(error ?? Messages.Mcp_EcrInfra_OptionsInvalid);
            var saved = await config.SaveOptionsAsync(dc.Id, new ClusterOptionsRequest
            {
                Group = Enum.Parse<ClusterOptionsGroup>(group, true), Values = merged, Seen = current.Values
            }, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_Options, group), InfraMcpRules.ClusterOptions(saved));
        }, ct);

    // ------------------------------------------------------------------ ISO

    [McpServerTool(Name = "download_iso", Title = "Download an ISO from a URL", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Download an ISO or image from a URL into the ISO storage, like 'From a URL' on ISO and images; optional SHA-256 checked by " +
                 "Proxmox. Returns the Proxmox task to follow." + Arming)]
    [McpMirror(typeof(IsosController), nameof(IsosController.DownloadAsync))]
    public Task<string> DownloadIsoAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("http(s) URL of the file.")] [Required] [MaxLength(2048)] string url,
        [Description("File name to save (.iso or .img).")] [Required] [MaxLength(255)] string fileName,
        [Description("Node for a local ISO storage. Omit for the default.")] [MaxLength(64)] string? node = null,
        [Description("SHA-256 of the file (64 hex). Omit to skip the check.")] [MaxLength(64)] string? checksum = null,
        CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.IsoDownload, _ => fileName.Trim(), async dc =>
            InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Iso, fileName.Trim()), await isos.DownloadAsync(dc.Id, new IsoDownloadRequest
            {
                Url = url.Trim(), FileName = fileName.Trim(), Node = Blank(node), Checksum = Blank(checksum)
            }, gate.User, ct)), ct);

    [McpServerTool(Name = "eject_iso", Title = "Eject an ISO from the VM drives", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Eject an ISO (or every ISO) from the CD drives of the VMs that use it, like Eject on ISO and images; VMs outside your rights " +
                 "are left. A job: follow it with get_job." + Arming)]
    [McpMirror(typeof(IsosController), nameof(IsosController.EjectAsync))]
    public Task<string> EjectIsoAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("ISO volume id (see list_isos). Omit to eject every ISO.")] [MaxLength(512)] string? volId = null, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.IsoEject, _ => Blank(volId) ?? "*", async dc =>
            InfraMcpRules.Job(F(Messages.Mcp_EcrInfra_Iso, Blank(volId) ?? "*"),
                await ejects.EjectAsync(dc.Id, new IsoEjectRequest { VolId = Blank(volId) }, gate.User, ct)), ct);

    [McpServerTool(Name = "rename_iso", Title = "Rename an ISO", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Rename an ISO file, like Rename in the menu of ISO and images (once per node for a local storage); refused while the ISO is " +
                 "in a drive." + Arming)]
    [McpMirror(typeof(IsosController), nameof(IsosController.RenameAsync))]
    public Task<string> RenameIsoAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("ISO volume id (see list_isos).")] [Required] [MaxLength(512)] string volId,
        [Description("New file name (.iso or .img).")] [Required] [MaxLength(255)] string newName,
        [Description("Node for a local storage. Omit for every node.")] [MaxLength(64)] string? node = null, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.IsoRename, _ => $"{volId.Trim()} → {newName.Trim()}", async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_Iso, volId.Trim()), InfraMcpRules.Describe(await isos.RenameAsync(dc.Id, new IsoRenameRequest
            {
                VolId = volId.Trim(), NewName = newName.Trim(), Node = Blank(node)
            }, gate.User, ct), Shown)), ct);

    [McpServerTool(Name = "move_iso", Title = "Move or copy ISOs to another storage", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Move or copy ISOs to another storage (a job, see get_job). Moving every ISO needs the target storage typed as confirmName." + Arming)]
    [McpMirror(typeof(IsosController), nameof(IsosController.MoveAsync))]
    public Task<string> MoveIsoAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("ISO volume ids (see list_isos).")] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] string[] volIds,
        [Description("Node holding the ISOs (local storage); any node for a shared one.")] [Required] [MaxLength(64)] string node,
        [Description("Target ISO storage.")] [Required] [MaxLength(64)] string targetStorage,
        [Description("Target node for a local target storage.")] [MaxLength(64)] string? targetNode = null,
        [Description("Copy (true) or move (false, default).")] bool copy = false,
        [Description("Target storage name typed by the user, only when every ISO is moved.")] [MaxLength(64)] string? confirmName = null,
        CancellationToken ct = default)
    {
        var files = volIds.Select(v => (v ?? "").Trim()).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var name = TokenArmingRules.ObjectName($"{string.Join(' ', files.Select(InfraMcpRules.IsoFile))} → {targetStorage.Trim()}");
        return DatacenterGestureAsync(datacenter, TokenArmingRules.IsoMove, _ => name, async dc =>
            InfraMcpRules.Job(F(Messages.Mcp_EcrInfra_Iso, string.Join(' ', files.Select(InfraMcpRules.IsoFile))), await moves.MoveAsync(dc.Id, new IsoMoveRequest
            {
                Items = [.. files.Select(f => new IsoMoveItem(f, node.Trim()))], TargetStorage = targetStorage.Trim(), TargetNode = Blank(targetNode), Copy = copy,
                Confirm = Blank(confirmName)
            }, gate.User, ct)), ct);
    }

    [McpServerTool(Name = "delete_iso", Title = "Delete an ISO", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete an ISO file from its storage, like Delete on ISO and images; refused while a VM uses it. Ask the user to type the file " +
                 "name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(IsosController), nameof(IsosController.DeleteAsync))]
    public Task<string> DeleteIsoAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("ISO volume id (see list_isos).")] [Required] [MaxLength(512)] string volId,
        [Description(Typed)] [Required] [MaxLength(512)] string confirmName,
        [Description("Node for a local storage.")] [MaxLength(64)] string? node = null, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.IsoDelete, _ => volId.Trim(), async dc =>
            InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Iso, InfraMcpRules.IsoFile(volId)), await isos.DeleteAsync(dc.Id, volId.Trim(), Blank(node), gate.User, ct)), ct,
            confirmed: InfraMcpRules.ConfirmsObject(confirmName, InfraMcpRules.IsoFile(volId), volId.Trim()));

    // ------------------------------------------------------------------ pools

    [McpServerTool(Name = "create_pool", Title = "Create a resource pool", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a resource pool, like New on the Pools tab of the datacenter: comment, VMs and storages." + Arming)]
    [McpMirror(typeof(PoolsController), nameof(PoolsController.CreateAsync))]
    public Task<string> CreatePoolAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Pool id: letters, digits, '-' or '_'.")] [Required] [MaxLength(64)] string id,
        [Description("Comment.")] [MaxLength(200)] string? comment = null,
        [Description("VMIDs to put in the pool.")] [MaxLength(TokenArmingRules.MaxObjects)] int[]? vmIds = null,
        [Description("Storages of the pool.")] [MaxLength(50)] string[]? storages = null, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.Pool, _ => id.Trim(), async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_Pool, id.Trim()), InfraMcpRules.Pools(await pools.SaveAsync(dc.Id, null, new PoolRequest
            {
                Id = id.Trim(), Comment = comment, VmIds = vmIds ?? [], Storages = Trimmed(storages)
            }, gate.User, ct), Shown)), ct);

    [McpServerTool(Name = "update_pool", Title = "Change a resource pool", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a resource pool (see list_pools): comment, full list of its VMs, full list of its storages; what is left out is kept." + Arming)]
    [McpMirror(typeof(PoolsController), nameof(PoolsController.UpdateAsync))]
    public Task<string> UpdatePoolAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Pool id (see list_pools).")] [Required] [MaxLength(64)] string id,
        [Description("New comment. Omit to keep it.")] [MaxLength(200)] string? comment = null,
        [Description("Full list of the VMIDs of the pool. Omit to keep them.")] [MaxLength(TokenArmingRules.MaxObjects)] int[]? vmIds = null,
        [Description("Full list of the storages of the pool. Omit to keep them.")] [MaxLength(50)] string[]? storages = null, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.Pool, _ => id.Trim(), async dc =>
        {
            var current = (await pools.GetAsync(dc.Id, ct)).Pools.FirstOrDefault(p => p.Id == id.Trim())
                          ?? throw new McpException(F(Messages.Pools_NotFound, id.Trim()));
            var saved = await pools.SaveAsync(dc.Id, current.Id, new PoolRequest
            {
                Id = current.Id, Comment = comment ?? current.Comment, VmIds = vmIds ?? [.. current.Vms.Select(v => v.VmId)],
                Storages = storages is null ? current.Storages : Trimmed(storages), SeenVmIds = [.. current.Vms.Select(v => v.VmId)], SeenStorages = current.Storages
            }, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_Pool, current.Id), InfraMcpRules.Pools(saved, Shown));
        }, ct);

    [McpServerTool(Name = "delete_pool", Title = "Delete a resource pool", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete an empty resource pool (no VM, no storage). Ask the user to type the pool id and pass it as confirmName." + Arming)]
    [McpMirror(typeof(PoolsController), nameof(PoolsController.DeleteAsync))]
    public Task<string> DeletePoolAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Pool id (see list_pools).")] [Required] [MaxLength(64)] string id,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.PoolDelete, _ => id.Trim(), async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_Pool, id.Trim()),
                InfraMcpRules.Pools(await pools.DeleteAsync(dc.Id, id.Trim(), confirmName.Trim(), gate.User, ct), Shown)), ct,
            confirmed: InfraMcpRules.ConfirmsObject(confirmName, id.Trim()));

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Action on an object of the datacenter: checks of the mirrored action (rights, function, rate limit, refusals audited), retyped name and refused
    ///     value before any call, then arming (action and object named in the request, or the link to click) and the screen's service.
    /// </summary>
    private Task<string> DatacenterGestureAsync(string datacenter, string gesture, Func<DatacenterDto, string> name, Func<DatacenterDto, Task<string>> act,
        CancellationToken ct, bool confirmed = true, string? invalid = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id), tool, true, ct);
            if (!confirmed)
                throw McpCalls.NotConfirmed(Messages.Mcp_EcrInfra_NotConfirmed);
            if (invalid is not null)
                throw ApiException.Validation(invalid);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await gate.RunArmedAsync([new McpGesture(record, gesture, null, TokenArmingRules.ObjectName(name(dc)))], () => act(dc), ct);
        });

    private static string Node(string node) => node.Trim();

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static IReadOnlyList<string> Trimmed(string[]? items) =>
        [.. (items ?? []).Select(s => (s ?? "").Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal)];

    private static string F(string format, params object?[] args) => string.Format(C, format, args);

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
