using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Lab: self-service test environments (one or more VMs cloned from the templates open to the person), clean state
///     taken after the first boot, personal snapshots, quotas, capacity safeguards, lifetime and extensions, one VLAN per
///     environment. Every Proxmox write goes through <see cref="IGuestOperationsService" /> or the write client (arming veto).
/// </summary>
public interface ILaboService
{
    Task<LaboSettingsDto> GetSettingsAsync(CancellationToken ct);

    /// <summary>
    ///     Saves the settings; creates the lab's Proxmox pool if it is missing (arming required on a production datacenter). The datacenter
    ///     does not change while environments remain elsewhere (409): their VMs would become orphans.
    /// </summary>
    Task<LaboSettingsDto> SaveSettingsAsync(LaboSettingsDto settings, AppUser user, CancellationToken ct);

    /// <summary>Datacenters offered in the settings (readable without "See the infrastructure"), with the number of environments of each.</summary>
    Task<IReadOnlyList<LaboDatacenterDto>> GetDatacentersAsync(CancellationToken ct);

    /// <summary>Storages of a datacenter that accept VM disks (full clones of the Lab).</summary>
    Task<IReadOnlyList<string>> GetStoragesAsync(string datacenterId, CancellationToken ct);

    Task<IReadOnlyList<LaboTemplateDto>> GetTemplatesAsync(CancellationToken ct);
    Task<LaboTemplateDto> AddTemplateAsync(LaboTemplateRequest request, AppUser user, CancellationToken ct);

    /// <summary>Removes a template from the lab, and its access rows (the Proxmox VM stays).</summary>
    Task RemoveTemplateAsync(long id, AppUser user, CancellationToken ct);

    Task<IReadOnlyList<LaboModelDto>> GetModelsAsync(CancellationToken ct);
    Task<LaboModelDto> SaveModelAsync(long? id, LaboModelRequest request, AppUser user, CancellationToken ct);
    Task DeleteModelAsync(long id, AppUser user, CancellationToken ct);
    /// <summary>
    ///     Configured quotas, plus the default quota (settings "Default quota of a role without a set quota", <see cref="LaboQuotaDto.IsDefault" />)
    ///     for each role that grants "Use the lab" without a configured quota.
    /// </summary>
    Task<IReadOnlyList<LaboQuotaDto>> GetQuotasAsync(CancellationToken ct);

    /// <summary>Replaces the configured quotas; a quota marked <see cref="LaboQuotaDto.IsDefault" /> is not saved (the role follows the default).</summary>
    Task<IReadOnlyList<LaboQuotaDto>> SaveQuotasAsync(IReadOnlyList<LaboQuotaDto> quotas, AppUser user, CancellationToken ct);

    /// <summary>"Template access" page: all the templates of the lab datacenter, the "template → who" rows, the possible choices.</summary>
    Task<LaboTemplateAccessPageDto> GetTemplateAccessAsync(CancellationToken ct);

    /// <summary>Adds an access row; the template becomes retained for the lab if it was not.</summary>
    Task<LaboTemplateAccessDto> AddTemplateAccessAsync(LaboTemplateAccessRequest request, AppUser user, CancellationToken ct);

    Task RemoveTemplateAccessAsync(long id, AppUser user, CancellationToken ct);

    Task<AccueilLaboDto> GetAccueilAsync(AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Actual names of the VMs of a new environment (names already taken included); empty if the name is invalid.</summary>
    Task<IReadOnlyList<string>> PreviewVmNamesAsync(string name, int count, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Adds one of my SSH keys (placed in my Linux VMs); audited.</summary>
    Task<LaboSshKeyDto> AddKeyAsync(LaboSshKeyRequest request, AppUser user, CancellationToken ct);

    /// <summary>Removes one of my SSH keys; audited.</summary>
    Task DeleteKeyAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>A person's SSH keys (My account › My SSH keys).</summary>
    Task<IReadOnlyList<LaboSshKeyDto>> ListKeysAsync(string ownerId, CancellationToken ct);
    Task<IReadOnlyList<LaboEnvironmentDto>> GetAllEnvironmentsAsync(CancellationToken ct);

    /// <summary>VMs of the lab's Proxmox pool: the person's first, those of others read only, the shared infrastructure VMs.</summary>
    Task<LaboPoolDto> GetPoolAsync(AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Capacity of the cluster and of the lab, and configured caps (null if the lab is not set up).</summary>
    Task<LaboCapacityDto?> GetCapacityAsync(EffectiveAccessDto access, CancellationToken ct);

    Task<LaboEnvironmentDto> GetEnvironmentAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboEnvironmentDto> CreateAsync(LaboCreateRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboEnvironmentDto> PowerAsync(string id, LaboPowerAction action, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboEnvironmentDto> ResetAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboEnvironmentDto> PromoteAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboEnvironmentDto> CreateSnapshotAsync(string id, string name, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboEnvironmentDto> RestoreSnapshotAsync(string id, string name, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboEnvironmentDto> DeleteSnapshotAsync(string id, string name, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Extends by one extension from the current expiry, as long as the self-service maximum is not reached (an admin: always).</summary>
    Task<LaboEnvironmentDto> ExtendAsync(string id, int? days, AppUser user, EffectiveAccessDto access, CancellationToken ct, bool selfService = false);

    /// <summary>Asks the administrators for an extension (self-service extensions exhausted): email to the mail recipients, Odoo ticket, Teams.</summary>
    Task<LaboExtensionRequestDto> RequestExtensionAsync(string id, LaboExtensionRequestCreate request, AppUser user, EffectiveAccessDto access,
        CancellationToken ct);

    /// <summary>Extension requests (admins): pending first, then the last decisions.</summary>
    Task<IReadOnlyList<LaboExtensionRequestDto>> GetExtensionRequestsAsync(bool pendingOnly, CancellationToken ct);

    Task<int> CountPendingRequestsAsync(CancellationToken ct);

    /// <summary>Grants (one more extension) or refuses a request; the requester is notified by email.</summary>
    Task<LaboExtensionRequestDto> DecideExtensionAsync(long id, bool grant, LaboExtensionDecision decision, AppUser user, CancellationToken ct);

    Task<LaboEnvironmentDto> SetOptionsAsync(string id, LaboOptionsRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Note of the environment (why, ticket): empty, removed. Audited.</summary>
    Task<LaboEnvironmentDto> SetNoteAsync(string id, LaboNoteRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>"Not tonight": skips only tonight's shutdown, without touching the option; it resumes the next day.</summary>
    Task<LaboEnvironmentDto> SkipShutdownAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    Task<LaboEnvironmentDto> DeleteAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<LaboCredentialsDto> GetCredentialsAsync(string id, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<string> GetRdpFileAsync(string id, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>
    ///     RDP in the browser, for the owner only (not an admin either): creates the Guacamole connection of the running VM, or updates
    ///     it if its address changed (local account and password of the VM, never returned), gives read access to the owner's
    ///     Guacamole account alone and returns the link that opens it. Audited, refusal included.
    /// </summary>
    Task<LaboGuacamoleLinkDto> OpenGuacamoleAsync(string id, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Connection groups read from Guacamole, to choose that of the lab (settings).</summary>
    Task<IReadOnlyList<GuacamoleGroupDto>> GetGuacamoleGroupsAsync(CancellationToken ct);

    /// <summary>Last job of the environment (creation, return to the clean state…), or null.</summary>
    Task<JobDto?> GetJobAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Arming of the lab datacenter for the caller (lab profiles do not have the general arming).</summary>
    Task<ArmingStatusDto> GetArmingAsync(AppUser user, CancellationToken ct);

    /// <summary>4-digit code to copy to arm the lab datacenter (production; no code for a test datacenter).</summary>
    Task<ArmingChallengeDto> ArmingChallengeAsync(AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Arms the lab datacenter for the caller, with the copied code; a refusal is audited.</summary>
    Task<ArmingStatusDto> ArmAsync(AppUser user, EffectiveAccessDto access, ArmRequest? request, CancellationToken ct);

    /// <summary>Disarms the lab datacenter for the caller, before its arming ends (audited); no effect on a test datacenter.</summary>
    Task<ArmingStatusDto> DisarmAsync(AppUser user, CancellationToken ct);

    /// <summary>Scheduler: evening shutdown, return for the night, expiry, deletion, reminders (lab local time).</summary>
    Task RunScheduleAsync(DateTimeOffset now, CancellationToken ct);

    /// <summary>At scheduler startup: puts the date sentence of the VM notes back to the real dates of the environment (nothing if already
    /// right).</summary>
    Task RefreshNotesAtStartAsync(CancellationToken ct);

    /// <summary>
    ///     At startup: environments left "being created" or "being removed" by a stopped process go to failed, with a
    ///     message saying what to do; nothing is destroyed. Returns their number.
    /// </summary>
    Task<int> RecoverInterruptedAsync(DateTimeOffset processStartedAt, CancellationToken ct);
}

internal sealed partial class LaboService(
    IDbContextFactory<WilcoDbContext> contexts,
    IInventoryService inventory,
    IGuestOperationsService guests,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    IArmingService arming,
    IAuditService audit,
    IRightsService rights,
    IEncryptionService encryption,
    INotificationService notifications,
    INotificationEvents events,
    ISettingsService appSettings,
    IDatacenterRepository datacenters,
    IRoleCatalog roles,
    IGuacamoleClient guacamole,
    MaintenanceRegistry maintenances,
    ICloudModelService models,
    INewVmService newVms,
    IHubNotifier notifier,
    TimeProvider time,
    ILogger<LaboService> logger,
    IGuestStopStore stops,
    IPasskeyService? passkeys = null) : ILaboService, IDisposable
{
    public const string ToolId = "labo";

    /// <summary>Technical account of the scheduler, never armed itself: each pass on an environment is opened alone (<see cref="OpenPassAsync" />).</summary>
    internal static readonly AppUser SchedulerUser = new("system:labo", "planificateur du labo", [], null, null);

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>State of an environment VM missing from the datacenter (deleted by hand, number reused, fake Proxmox restarted).</summary>
    internal const string AbsentVm = LaboRules.AbsentVmStatus;

    /// <summary>Quotas as long as none is saved.</summary>
    internal static readonly IReadOnlyList<LaboQuotaDto> DefaultQuotas =
    [
        new() { Profile = Profiles.AdminInfra, MaxEnvironments = 3, MaxMemoryMb = 32 * 1024, MaxDays = 60 },
        new() { Profile = Profiles.Developpeur, MaxEnvironments = 2, MaxMemoryMb = 16 * 1024, MaxDays = 30 },
        new() { Profile = Profiles.SupportClient, MaxEnvironments = 1, MaxMemoryMb = 8 * 1024, MaxDays = 14 }
    ];

    public void Dispose()
    {
        _CreationGate.Dispose();
        _VmIdGate.Dispose();
        _IpGate.Dispose();
    }

    // =========================================================================================== Settings (admin)

    public async Task<LaboSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return ToDto(await db.LaboSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new LaboSettingsRow());
    }

    public async Task<LaboSettingsDto> SaveSettingsAsync(LaboSettingsDto settings, AppUser user, CancellationToken ct)
    {
        if (LaboValidator.Settings(settings) is { } error)
            throw ApiException.Validation(error);
        await EnsureGuacamoleGroupAsync(settings, ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);
        await EnsureNoEnvironmentElsewhereAsync(datacenter, user, ct);
        // Pool created before saving: an unarmed production datacenter refuses, and nothing is half saved.
        var poolCreated = await EnsurePoolAsync(datacenter, settings.Pool, user, ct);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboSettings.FirstOrDefaultAsync(ct);
        if (row is null)
        {
            row = new LaboSettingsRow();
            db.LaboSettings.Add(row);
        }

        row.DatacenterId = datacenter.Id;
        row.Pool = settings.Pool;
        row.Storage = TextRules.NullIfBlank(settings.Storage);
        row.Bridge = TextRules.NullIfBlank(settings.Bridge);
        row.VlanTag = settings.VlanTag;
        row.LinkedClone = settings.LinkedClone;
        row.ShutdownHour = settings.ShutdownHour;
        row.NightlyResetHour = settings.NightlyResetHour;
        row.ReminderDays = settings.ReminderDays;
        row.GraceDays = settings.GraceDays;
        row.AdminUser = settings.AdminUser;
        row.ClusterRamMaxPercent = settings.ClusterRamMaxPercent;
        row.NodeRamMaxPercent = settings.NodeRamMaxPercent;
        row.LaboRamMaxGb = settings.LaboRamMaxGb;
        row.LifetimeDays = settings.LifetimeDays;
        row.ExtensionDays = settings.ExtensionDays;
        row.MaxExtensions = settings.MaxExtensions;
        row.SnapshotWithRam = settings.SnapshotWithRam;
        row.ReminderTeams = settings.ReminderTeams;
        row.VlanPerEnvironment = settings.VlanPerEnvironment;
        row.VlanRangeStart = settings.VlanRangeStart;
        row.VlanRangeEnd = settings.VlanRangeEnd;
        row.GuacamoleEnabled = settings.GuacamoleEnabled;
        row.GuacamoleGroup = TextRules.NullIfBlank(settings.GuacamoleGroup);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_Settings), row.Pool,
                poolCreated ? AuditDetail.Of(nameof(Messages.AuditText_Labo_PoolCreated)) : "",
                row.LinkedClone ? AuditDetail.Of(nameof(Messages.AuditText_Labo_LinkedClone)) : AuditDetail.Of(nameof(Messages.AuditText_Labo_FullClone), row.Storage),
                row.Bridge ?? "template",
                row.VlanPerEnvironment ? AuditDetail.Of(nameof(Messages.AuditText_Labo_VlanPerEnv), row.VlanRangeStart, row.VlanRangeEnd) : row.VlanTag?.ToString(CultureInfo.InvariantCulture) ?? "-",
                row.ShutdownHour, row.ClusterRamMaxPercent, row.NodeRamMaxPercent, row.LaboRamMaxGb, row.LifetimeDays, row.MaxExtensions, row.ExtensionDays,
                row.SnapshotWithRam, row.GuacamoleEnabled, row.GuacamoleGroup ?? "-")
        });
        return ToDto(row);
    }

    /// <summary>
    ///     Refusal (409, traced) to change the lab datacenter while environments remain on another one: they would be read, extended and
    ///     deleted on the new one, where their VMs do not exist (orphans in the old one).
    /// </summary>
    private async Task EnsureNoEnvironmentElsewhereAsync(DatacenterRecord datacenter, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var elsewhere = await db.LaboEnvironments.AsNoTracking().Where(e => e.DatacenterId != datacenter.Id).Select(e => e.DatacenterId).ToListAsync(ct);
        if (elsewhere.Count == 0)
            return;

        var names = new List<string>();
        foreach (var id in elsewhere.Distinct(StringComparer.Ordinal))
            names.Add((await datacenters.GetAsync(id, ct))?.Name ?? id);
        var refusal = F(Messages.Labo_Error_DatacenterInUse, elsewhere.Count, ObjectList.Block(names));
        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_DatacenterChangeRefused), refusal)
        });
        throw ApiException.Conflict(refusal);
    }

    public async Task<IReadOnlyList<LaboDatacenterDto>> GetDatacentersAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var counts = (await db.LaboEnvironments.AsNoTracking().Select(e => e.DatacenterId).ToListAsync(ct))
            .GroupBy(id => id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return (await datacenters.GetAllAsync(ct)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(d => new LaboDatacenterDto { Id = d.Id, Name = d.Name, Protection = d.Protection, Environments = counts.GetValueOrDefault(d.Id) })
            .ToList();
    }

    public async Task<IReadOnlyList<string>> GetStoragesAsync(string datacenterId, CancellationToken ct) =>
        (await StoragesAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct))
        .Where(s => s.Content.Split(',').Contains("images", StringComparer.Ordinal)).Select(s => s.Storage).Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal).ToList();

    public async Task<IReadOnlyList<LaboTemplateDto>> GetTemplatesAsync(CancellationToken ct) =>
        (await RetainedTemplatesAsync(await GetSettingsAsync(ct), ct)).Select(t => t.Dto).ToList();

    public async Task<LaboTemplateDto> AddTemplateAsync(LaboTemplateRequest request, AppUser user, CancellationToken ct)
    {
        var settings = await RequireSettingsAsync(ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);
        await RetainAsync(datacenter, request.VmId, user, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboTemplates.AsNoTracking().FirstAsync(t => t.VmId == request.VmId, ct);
        var live = await LiveGuestsAsync(datacenter, ct);
        return (await DescribeAsync(datacenter, [(row.Id, row.VmId)], live, ct))[0].Dto;
    }

    public async Task RemoveTemplateAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboTemplates.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Labo_TemplateNotFound);
        // Cloud-init template: retained by default, it is managed in ISOs and images › Templates.
        if (models.Catalog().Any(e => e.VmId == row.VmId))
            throw ApiException.InvalidState(F(Messages.Labo_Error_TemplateIsModel, $"VM {row.VmId}"));
        // An environment blueprint using it: refused (409) with the list, otherwise its creation would fail with "Template not found".
        var usedBy = new List<string>();
        foreach (var model in await db.LaboModels.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct))
        {
            if ((JsonSerializer.Deserialize<List<LaboModelVm>>(model.VmsJson, _Json) ?? []).Any(v => v.TemplateVmId == row.VmId))
                usedBy.Add(model.Name);
        }

        if (usedBy.Count > 0)
            throw ApiException.Conflict(F(Messages.Labo_Error_TemplateInModels, $"VM {row.VmId}", ObjectList.Block(usedBy)));
        var lines = await db.LaboTemplateAccess.Where(a => a.TemplateVmId == row.VmId).ExecuteDeleteAsync(ct);
        db.LaboTemplates.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.VirtualMachine, row.VmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_TemplateRemoved), lines) });
    }

    public async Task<IReadOnlyList<LaboModelDto>> GetModelsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.LaboModels.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct);
        var memory = (await GetTemplatesAsync(ct)).ToDictionary(t => t.VmId, t => t.MemoryMb);
        return rows.Select(r => ToDto(r, memory)).ToList();
    }

    public async Task<LaboModelDto> SaveModelAsync(long? id, LaboModelRequest request, AppUser user, CancellationToken ct)
    {
        if (LaboValidator.Model(request) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var known = (await db.LaboTemplates.Select(t => t.VmId).ToListAsync(ct)).Concat(models.Catalog().Select(e => e.VmId)).ToList();
        if (request.Vms.FirstOrDefault(v => !known.Contains(v.TemplateVmId)) is { } missing)
            throw ApiException.Validation(F(Messages.Error_Labo_TemplateMissing, missing.TemplateVmId));

        var wanted = request.Name.Trim();
        if ((await db.LaboModels.AsNoTracking().Where(m => m.Id != (id ?? 0)).Select(m => m.Name).ToListAsync(ct)).Any(n => string.Equals(n.Trim(), wanted, StringComparison.OrdinalIgnoreCase)))
            throw ApiException.Conflict(F(Messages.Labo_Error_ModelNameTaken, request.Name.Trim()));

        LaboModelRow row;
        if (id is { } existing)
            row = await db.LaboModels.FirstOrDefaultAsync(m => m.Id == existing, ct) ?? throw ApiException.NotFound(Messages.Error_Labo_ModelNotFound);
        else
        {
            row = new LaboModelRow { Name = request.Name };
            db.LaboModels.Add(row);
        }

        row.Name = request.Name.Trim();
        row.Description = request.Description.Trim();
        row.VmsJson = JsonSerializer.Serialize(request.Vms.Select(v => v with { Role = v.Role.Trim() }), _Json);
        row.Profiles = [.. request.Profiles.Distinct(StringComparer.Ordinal)];
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.LaboEnvironment, "model:" + row.Id.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_Model), request.Vms.Count, ObjectList.Block(row.Profiles)) });
        return ToDto(row, (await GetTemplatesAsync(ct)).ToDictionary(t => t.VmId, t => t.MemoryMb));
    }

    public async Task DeleteModelAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboModels.FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Labo_ModelNotFound);
        db.LaboModels.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.LaboEnvironment, "model:" + id.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_ModelDeleted)) });
    }

    public async Task<IReadOnlyList<LaboQuotaDto>> GetQuotasAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.LaboQuotas.AsNoTracking().ToListAsync(ct);
        var set = rows.Count == 0
            ? DefaultQuotas
            : rows.Select(r => new LaboQuotaDto { Profile = r.Profile, MaxEnvironments = r.MaxEnvironments, MaxMemoryMb = r.MaxMemoryMb, MaxDays = r.MaxDays })
                .OrderBy(q => Profiles.All.ToList().IndexOf(q.Profile)).ToList();
        // Role that grants "Use the lab" without a configured quota (custom role, "Grant extensions"…): default quota.
        var laboRoles = (await roles.GetAsync(ct)).Values.Where(r => FunctionCatalog.Expand(r.Functions).Contains(Capabilities.LaboUse)).Select(r => r.Id);
        return LaboRules.WithDefaults(set, laboRoles, new LaboQuotaDto
        {
            MaxEnvironments = (int)appSettings.GetInteger(Entities.Settings.LaboSettings.DefaultQuotaEnvironments),
            MaxMemoryMb = appSettings.GetInteger(Entities.Settings.LaboSettings.DefaultQuotaMemoryGb) * 1024,
            MaxDays = (int)appSettings.GetInteger(Entities.Settings.LaboSettings.DefaultQuotaDays)
        });
    }

    public async Task<IReadOnlyList<LaboQuotaDto>> SaveQuotasAsync(IReadOnlyList<LaboQuotaDto> quotas, AppUser user, CancellationToken ct)
    {
        // A role sent back with the default quota keeps it: it is not configured (a change of the setting will follow it).
        quotas = quotas.Where(q => !q.IsDefault).ToList();
        if (quotas.Select(LaboValidator.Quota).FirstOrDefault(e => e is not null) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        // Deletion and rewriting in a single transaction: a failed write does not leave all quotas lost.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LaboQuotas.ExecuteDeleteAsync(ct);
            db.LaboQuotas.AddRange(quotas.DistinctBy(q => q.Profile).Select(q => new LaboQuotaRow
            {
                Profile = q.Profile, MaxEnvironments = q.MaxEnvironments, MaxMemoryMb = q.MaxMemoryMb, MaxDays = q.MaxDays
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.LaboEnvironment, "quotas", new AuditContext
        {
            Detail = AuditDetail.Join("; ", quotas.Select(q => AuditDetail.Of(nameof(Messages.AuditText_Labo_Quota), q.Profile, q.MaxEnvironments, q.MaxMemoryMb / 1024, q.MaxDays)))
        });
        return await GetQuotasAsync(ct);
    }

    // =========================================================================================== Environnements

    public async Task<AccueilLaboDto> GetAccueilAsync(AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        var effective = LaboRules.EffectiveQuota(await GetQuotasAsync(ct), LaboRoles(access));
        var quota = effective ?? new LaboQuotaDto { MaxEnvironments = 0, MaxMemoryMb = 0 };
        // Same rule as ExtendAsync: capped by the profile, the admin too unless the "admin without cap" setting.
        int? capDays = IsAdmin(access) && appSettings.GetBoolean(Entities.Settings.LaboSettings.AdminExtensionUncapped) ? null : effective?.MaxDays;
        // Read without calling Guacamole: the "RDP" button is greyed out with the reason if the connector is not set up.
        var guacamoleConfigured = await guacamole.IsConfiguredAsync(ct);
        if (settings.DatacenterId is null)
            return new AccueilLaboDto { Settings = settings, Quota = quota, ExtensionCapDays = capDays, GuacamoleConfigured = guacamoleConfigured };

        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId, ct);
        // Lab per datacenter: without a right on the lab datacenter, no quota, no blueprints, no templates; their environments
        // from another datacenter or non-member ones are set aside.
        var canCreate = LaboAccessRules.CanUse(access.Grants, datacenter.Id);
        if (!canCreate)
            quota = new LaboQuotaDto { MaxEnvironments = 0, MaxMemoryMb = 0 };
        var seesNodes = SeesNodes(access, datacenter.Id);
        var live = await LiveGuestsAsync(datacenter, ct);
        // The template description (one Proxmox call each) is read while the VM addresses are collected, not before.
        var templatesRead = canCreate || seesNodes ? RetainedTemplatesAsync(settings, ct, live) : Task.FromResult<IReadOnlyList<TemplateInfo>>([]);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var owner = OwnerOf(user, access);
        var envs = (await db.LaboEnvironments.AsNoTracking().Where(e => e.OwnerId == owner).OrderBy(e => e.CreatedAt).ToListAsync(ct))
            .Where(e => LaboAccessRules.CanSee(access.Grants, e.DatacenterId, e.Id)).ToList();
        // Missing reminder address (environment created when the identity gave no readable one, Entra ID v1 token): taken up from
        // the person's identity when they open their application (never in "view as").
        if (!access.ViewAs && envs.Any(e => e.OwnerEmail is null) && await OwnerEmailAsync(db, user, ct) is { } email)
            await db.LaboEnvironments.Where(e => e.OwnerId == user.Id && e.OwnerEmail == null).ExecuteUpdateAsync(set => set.SetProperty(e => e.OwnerEmail, email), ct);
        var envIds = envs.Select(e => e.Id).ToList();
        var vms = await db.LaboVms.AsNoTracking().Where(v => envIds.Contains(v.EnvironmentId)).ToListAsync(ct);
        var requests = await LastRequestsAsync(db, envIds, ct);
        var active = envs.Where(e => e.State != LaboState.Deleting).ToList();
        var keys = await KeysAsync(db, owner, ct);
        // Each environment is read on its datacenter (that of its creation), not necessarily that of the lab.
        var sites = await SitesAsync(envs.Select(e => e.DatacenterId), ct, datacenter, live);
        // One table per datacenter: a VM number only designates a VM within its own.
        var addresses = new Dictionary<string, IReadOnlyDictionary<int, string>>(StringComparer.Ordinal);
        foreach (var (id, site) in sites.Where(s => s.Value.Datacenter is not null))
        {
            var here = envs.Where(e => e.DatacenterId == id).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            addresses[id] = await AddressesAsync(site.Datacenter!, vms.Where(v => here.Contains(v.EnvironmentId)).ToList(), site.Live, ct, kept: true);
        }

        var templates = await templatesRead;
        var capacity = canCreate || seesNodes ? await CapacityAsync(datacenter, settings, templates, live, ct) : null;
        var visible = await VisibleTemplatesAsync(templates.Select(t => t.Dto.VmId), access, ct);
        var memory = templates.ToDictionary(t => t.Dto.VmId, t => t.Dto.MemoryMb);
        var models = !canCreate ? [] : (await db.LaboModels.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct)).Select(r => ToDto(r, memory))
            .Where(m => ModelAllowed(m, access) && LaboTemplateAccess.ModelVisible(m, visible)).ToList();
        // One environment after another = one Proxmox snapshot reading after another: read together.
        var result = (await Task.WhenAll(envs.Select(env => ToDtoAsync(env, vms.Where(v => v.EnvironmentId == env.Id).ToList(), sites[env.DatacenterId].Live, settings,
            withSnapshots: true, ct, requests.GetValueOrDefault(env.Id), addresses.GetValueOrDefault(env.DatacenterId))))).ToList();

        return new AccueilLaboDto
        {
            Configured = true,
            Datacenter = datacenter.ToRef(),
            Settings = settings,
            Quota = quota,
            ExtensionCapDays = capDays,
            UsedEnvironments = active.Count,
            UsedMemoryMb = active.Sum(e => e.MemoryMb),
            Environments = result,
            Models = models,
            Templates = templates.Where(t => t.Dto.Present && visible.Contains(t.Dto.VmId)).Select(t => t.Dto).ToList(),
            Capacity = CapacityFor(capacity, access, datacenter.Id),
            GuacamoleConfigured = guacamoleConfigured,
            Sizes = Sizes(),
            LinuxUser = LinuxUser(),
            MyKeys = keys.Mine,
            TeamKeys = keys.Team,
            Versions = await ChannelVersionsAsync(db, ct)
        };
    }

    /// <summary>
    ///     Latest application version of each channel, offered in one click in "New environment": same computation as the page of a
    ///     client (<see cref="AppVersions" />: setting "Latest application version" for its channel, otherwise the highest of the
    ///     registry and the lab environments).
    /// </summary>
    private async Task<IReadOnlyList<AppChannelVersion>> ChannelVersionsAsync(WilcoDbContext db, CancellationToken ct) =>
        AppChannels.Parse(appSettings.GetText(Entities.Settings.ClientsSettings.Channels))
            .LatestByChannel(await AppVersions.KnownAsync(db, ct), AppVersions.Proposed(appSettings));

    public async Task<IReadOnlyList<LaboEnvironmentDto>> GetAllEnvironmentsAsync(CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings.DatacenterId is null)
            return [];
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var envs = await db.LaboEnvironments.AsNoTracking().OrderBy(e => e.OwnerName).ThenBy(e => e.Name).ToListAsync(ct);
        var vms = await db.LaboVms.AsNoTracking().ToListAsync(ct);
        var requests = await LastRequestsAsync(db, envs.Select(e => e.Id).ToList(), ct);
        var sites = await SitesAsync(envs.Select(e => e.DatacenterId), ct, datacenter, await LiveGuestsAsync(datacenter, ct));
        var result = new List<LaboEnvironmentDto>();
        foreach (var env in envs)
            result.Add(await ToDtoAsync(env, vms.Where(v => v.EnvironmentId == env.Id).ToList(), sites[env.DatacenterId].Live, settings, withSnapshots: false,
                ct, requests.GetValueOrDefault(env.Id)));
        return result;
    }

    public async Task<LaboEnvironmentDto> GetEnvironmentAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct, concealOthers: true);
        var live = await LiveGuestsAsync(datacenter, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var requests = await LastRequestsAsync(db, [env.Id], ct);
        return await ToDtoAsync(env, vms, live, await GetSettingsAsync(ct), withSnapshots: true, ct, requests.GetValueOrDefault(env.Id),
            await AddressesAsync(datacenter, vms, live, ct, kept: true));
    }

    public async Task<LaboEnvironmentDto> PowerAsync(string id, LaboPowerAction action, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureReady(env, allowExpired: action is not LaboPowerAction.Start);
        // No shutdown or start during a job (return to the clean state, snapshot…): it would find its VMs in another state.
        using var claim = await ClaimAsync(env.Id, ct);
        var power = action switch
        {
            LaboPowerAction.Start => PowerAction.Start,
            LaboPowerAction.Shutdown => PowerAction.Shutdown,
            LaboPowerAction.Reboot => PowerAction.Reboot,
            _ => PowerAction.Stop
        };
        var live = await LiveGuestsAsync(datacenter, ct, strict: true);
        // Start: a VM "running" in the cache is re-read at the source. During a clean shutdown it still says it is running; skipped,
        // it would end up stopped under a start answered as done: clear refusal, before touching anything (no VM half started).
        var source = new Dictionary<int, bool>();
        if (power == PowerAction.Start)
        {
            foreach (var vm in Ours(vms, live).Where(v => live[v.VmId].IsRunning))
            {
                var state = await guests.LiveStateAsync(datacenter.Id, vm.VmId, ct);
                if (state.ShuttingDown)
                    throw ApiException.InvalidState(F(Messages.Error_Labo_StartDuringShutdown, vm.Name));
                source[vm.VmId] = state.Running;
            }
        }

        foreach (var vm in Ours(vms, live))
        {
            var running = source.TryGetValue(vm.VmId, out var read) ? read : live[vm.VmId].IsRunning;
            // Start what is stopped, stop or restart what is running: no error for a VM already in the wanted state.
            if (power == PowerAction.Start ? running : !running)
                continue;
            await guests.PowerAsync(datacenter.Id, vm.VmId, power, user, ct);
        }

        // Powered on again after the evening shutdown: on until the next evening.
        if (power == PowerAction.Start)
            await UpdateEnvironmentAsync(env.Id, e => e.LastAutoShutdownAt = time.GetUtcNow(), ct);
        return await ToDtoAsync(env, vms, await LiveGuestsAsync(datacenter, ct), await GetSettingsAsync(ct), withSnapshots: false, ct);
    }

    public async Task<LaboEnvironmentDto> ResetAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureReady(env);
        // A clean state with the RAM brings back Windows booted, whatever the state of the VM before the return.
        return await RunSnapshotJobAsync(env, vms, datacenter, user, F(Messages.Labo_Job_Reset, env.Name), OperationCodes.LaboGestures.Rollback,
            (vm, running) => new JobStep(F(Messages.Labo_Step_Clean, vm.Name),
                token => RollbackAsync(datacenter, vm, LaboRules.CleanSnapshot, running, user, token)), ct);
    }

    public async Task<LaboEnvironmentDto> PromoteAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureReady(env);
        using var claim = await ClaimAsync(env.Id, ct);
        EnsureAllOurs(vms, await LiveGuestsAsync(datacenter, ct, strict: true));
        var settings = await GetSettingsAsync(ct);
        var steps = new List<JobStep>();
        // New clean state taken, VM by VM: the date of the clean state only changes if it is taken for all.
        var renewed = new HashSet<int>();
        foreach (var vm in vms.OrderBy(v => v.Index))
        {
            steps.Add(new JobStep(F(Messages.Labo_Step_OldClean, vm.Name),
                async token => (await guests.DeleteSnapshotAsync(datacenter.Id, vm.VmId, LaboRules.CleanSnapshot, vm.Name, user, token)).Upid));
            // With the RAM (setting) if the VM is running: the return will bring back Windows booted, where it was.
            steps.Add(new JobStep(F(Messages.Labo_Step_NewClean, vm.Name), async token => (await guests.CreateSnapshotAsync(datacenter.Id, vm.VmId,
                new SnapshotCreateRequest
                {
                    Name = LaboRules.CleanSnapshot, Description = Messages.Labo_Snapshot_CleanKept, IncludeRam = settings.SnapshotWithRam
                }, user, token)).Upid, _ =>
            {
                lock (renewed)
                    renewed.Add(vm.VmId);
                return Task.CompletedTask;
            }));
        }

        // Always started, even after a job interruption: the environment says if the clean state was not taken everywhere.
        steps.Add(new JobStep(Messages.Labo_Step_Finish, async token =>
        {
            var missing = vms.OrderBy(v => v.Index).Where(v => !renewed.Contains(v.VmId)).Select(v => v.Name).ToList();
            await UpdateEnvironmentAsync(env.Id, e =>
            {
                if (missing.Count == 0)
                {
                    e.CleanAt = time.GetUtcNow();
                    e.Notice = null;
                }
                else
                    e.Notice = F(Messages.Labo_Notice_PromoteIncomplete, ObjectList.Block(missing));
            }, token);
            return null;
        }) { Closing = true, Always = true });
        var job = await StartJobAsync(env.Id, F(Messages.Labo_Job_Promote, env.Name), datacenter, user, steps, OperationCodes.LaboGestures.Snapshot);
        await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_Promoted)), job: job);
        return await ToDtoAsync(env, vms, await LiveGuestsAsync(datacenter, ct), settings, withSnapshots: false, ct) with { JobId = job.Id, OperationNumber = job.OperationNumber };
    }

    public async Task<LaboEnvironmentDto> CreateSnapshotAsync(string id, string name, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        if (LaboValidator.SnapshotName(name) is { } error)
            throw ApiException.Validation(error);
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureReady(env);
        var existing = await PersonalSnapshotsAsync(datacenter, vms, ct);
        if (LaboValidator.SnapshotNameTaken(name, existing.Select(s => s.Name)) is { } taken)
            throw ApiException.InvalidState(taken);
        var max = (int)Math.Max(1, appSettings.GetInteger(Entities.Settings.LaboSettings.MaxPersonalSnapshots));
        if (existing.Count >= max)
            throw ApiException.InvalidState(F(Messages.Error_Labo_SnapshotLimit, max));

        var snapshot = LaboRules.PersonalPrefix + name;
        var withRam = (await GetSettingsAsync(ct)).SnapshotWithRam;
        return await RunSnapshotJobAsync(env, vms, datacenter, user, F(Messages.Labo_Job_Snapshot, name, env.Name), OperationCodes.LaboGestures.Snapshot,
            (vm, _) => new JobStep(F(Messages.Labo_Step_Snapshot, vm.Name), async token => (await guests.CreateSnapshotAsync(datacenter.Id, vm.VmId,
                new SnapshotCreateRequest { Name = snapshot, Description = F(Messages.Labo_Snapshot_Personal, name), IncludeRam = withRam }, user,
                token)).Upid), ct);
    }

    public async Task<LaboEnvironmentDto> RestoreSnapshotAsync(string id, string name, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureReady(env);
        var snapshot = await ExistingPersonalAsync(datacenter, vms, name, ct);
        return await RunSnapshotJobAsync(env, vms, datacenter, user, F(Messages.Labo_Job_Restore, name, env.Name), OperationCodes.LaboGestures.Rollback,
            (vm, running) => new JobStep(F(Messages.Labo_Step_Snapshot, vm.Name), token => RollbackAsync(datacenter, vm, snapshot, running, user, token)), ct);
    }

    public async Task<LaboEnvironmentDto> DeleteSnapshotAsync(string id, string name, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureReady(env, allowExpired: true);
        var snapshot = await ExistingPersonalAsync(datacenter, vms, name, ct);
        return await RunSnapshotJobAsync(env, vms, datacenter, user, F(Messages.Labo_Job_DeleteSnapshot, name, env.Name), OperationCodes.LaboGestures.SnapshotDelete,
            (vm, _) => new JobStep(F(Messages.Labo_Step_Snapshot, vm.Name),
                async token => (await guests.DeleteSnapshotAsync(datacenter.Id, vm.VmId, snapshot, vm.Name, user, token)).Upid), ct);
    }

    public async Task<LaboEnvironmentDto> SetNoteAsync(string id, LaboNoteRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var note = TextRules.NullIfBlank(request.Note);
        if (LaboValidator.Note(note) is { } error)
            throw ApiException.BadRequest(error);
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        await UpdateEnvironmentAsync(env.Id, e => e.Note = note, ct);
        await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_Note), note ?? "—"),
            action: AuditActions.LaboConfigure, code: OperationCodes.LaboGestures.Note);
        env.Note = note;
        return await ToDtoAsync(env, vms, await LiveGuestsAsync(datacenter, ct), await GetSettingsAsync(ct), withSnapshots: false, ct);
    }

    public async Task<LaboEnvironmentDto> SetOptionsAsync(string id, LaboOptionsRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        var now = time.GetUtcNow();
        await UpdateEnvironmentAsync(env.Id, e =>
        {
            // An option ticked starts from now: "return for the night" ticked at 3 pm waits for the night, without a reset within the minute.
            if (request.AutoShutdown && !e.AutoShutdown)
                e.LastAutoShutdownAt = now;
            if (request.NightlyReset && !e.NightlyReset)
                e.LastNightlyResetAt = now;
            e.AutoShutdown = request.AutoShutdown;
            e.NightlyReset = request.NightlyReset;
        }, ct);
        await AuditEnvironmentAsync(user, datacenter, env,
            AuditDetail.Of(nameof(Messages.AuditText_Labo_Configured), AuditDetail.Of(request.AutoShutdown ? nameof(Messages.AuditText_Yes) : nameof(Messages.AuditText_No)),
                AuditDetail.Of(request.NightlyReset ? nameof(Messages.AuditText_Yes) : nameof(Messages.AuditText_No))),
            code: OperationCodes.LaboGestures.Configure);
        env.AutoShutdown = request.AutoShutdown;
        env.NightlyReset = request.NightlyReset;
        return await ToDtoAsync(env, vms, await LiveGuestsAsync(datacenter, ct), await GetSettingsAsync(ct), withSnapshots: false, ct);
    }

    public async Task<LaboEnvironmentDto> SkipShutdownAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        var settings = await GetSettingsAsync(ct);
        var now = time.GetLocalNow();
        if (!LaboRules.CanSkipShutdown(now, settings.ShutdownHour, env.AutoShutdown, env.NightlyReset))
            throw ApiException.InvalidState(Messages.Labo_Error_SkipShutdownNotOffered);
        var stamp = LaboRules.SkipShutdownStamp(now, settings.ShutdownHour);
        await UpdateEnvironmentAsync(env.Id, e => e.LastAutoShutdownAt = stamp.ToUniversalTime(), ct);
        await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_ShutdownSkipped)), code: OperationCodes.LaboGestures.SkipShutdown);
        env.LastAutoShutdownAt = stamp.ToUniversalTime();
        return await ToDtoAsync(env, vms, await LiveGuestsAsync(datacenter, ct), settings, withSnapshots: false, ct);
    }

    public async Task<LaboEnvironmentDto> DeleteAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        return await StartDeletionAsync(env, vms, datacenter, user, ct);
    }

    public async Task<LaboCredentialsDto> GetCredentialsAsync(string id, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureConnectable(env);
        // A VM's password is only shown to its owner (an admin operates the environment, without reading its secrets).
        if (env.OwnerId != user.Id)
            throw ApiException.Forbidden(F(Messages.Error_Labo_NotOwner, env.OwnerName));
        var vm = vms.FirstOrDefault(v => v.VmId == vmId && v.PasswordEncrypted is not null)
                 ?? throw ApiException.NotFound(F(Messages.Error_Labo_VmNotFound, vmId));
        var settings = await GetSettingsAsync(ct);
        // A secret given by a read: refused here if the audit cannot be written (the filter of the API only stops what writes).
        await audit.EnsureWritableAsync(ct);
        await audit.LogAsync(user, AuditActions.LaboCredentials, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = vm.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_Credentials), env.Name) });
        return new LaboCredentialsDto { User = vm.SshUser ?? settings.AdminUser, Password = encryption.Decrypt(vm.PasswordEncrypted!) };
    }

    public async Task<string> GetRdpFileAsync(string id, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        EnsureConnectable(env);
        var vm = vms.FirstOrDefault(v => v.VmId == vmId)
                 ?? throw ApiException.NotFound(F(Messages.Error_Labo_VmNotFound, vmId));
        var live = await LiveGuestsAsync(datacenter, ct, strict: true);
        // Neither APIPA (169.254, Windows without DHCP), nor loopback, nor IPv6 link-local: the .rdp only points to a reachable address.
        var address = (await AddressesAsync(datacenter, [vm], live, ct)).GetValueOrDefault(vm.VmId)
                      ?? throw ApiException.InvalidState(Messages.Error_Labo_NoAddress);
        var settings = await GetSettingsAsync(ct);
        return LaboNetwork.RdpFile(address, settings.AdminUser, vm.Name);
    }

    public async Task<JobDto?> GetJobAsync(string id, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (env, _, _) = await LoadOwnedAsync(id, user, access, ct);
        // Re-read from the history if needed: the last job remains visible after an API restart.
        return env.JobId is null ? null : await jobs.GetAsync(env.JobId, ct);
    }

    /// <summary>Arming follows the creation: only on a lab datacenter where "Use the lab" is granted.</summary>
    private static void EnsureLaboDatacenter(EffectiveAccessDto access, DatacenterRecord datacenter)
    {
        if (!LaboAccessRules.CanUse(access.Grants, datacenter.Id))
            throw ApiException.Forbidden(F(Messages.Error_Labo_DatacenterNotAllowed, datacenter.Name));
    }

    public async Task<ArmingStatusDto> GetArmingAsync(AppUser user, CancellationToken ct)
    {
        var settings = await RequireSettingsAsync(ct);
        return arming.LaboStatus(user.ArmingId, await inventory.GetDatacenterAsync(settings.DatacenterId!, ct));
    }

    public async Task<ArmingChallengeDto> ArmingChallengeAsync(AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var settings = await RequireSettingsAsync(ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);
        EnsureLaboDatacenter(access, datacenter);
        return arming.Challenge(user.Id, datacenter);
    }

    public async Task<ArmingStatusDto> ArmAsync(AppUser user, EffectiveAccessDto access, ArmRequest? request, CancellationToken ct)
    {
        var settings = await RequireSettingsAsync(ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);
        EnsureLaboDatacenter(access, datacenter);
        // As for a datacenter (EndpointService): code checked, refusal audited, "Security" entry in both cases.
        await arming.VerifyCodeAuditedAsync(audit, user, datacenter, request, AuditEntityTypes.Security, "Armement pour le labo : ");
        // The gestures of the lab only: the other machines of the datacenter ask for their own arming.
        var status = arming.ArmLabo(user.ArmingId, datacenter);
        await audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, datacenter.Id,
            new AuditContext
            {
                EntityName = datacenter.Name,
                Datacenter = datacenter,
                Detail = status.ArmedUntil is { } until ? AuditDetail.Of(nameof(Messages.AuditText_Labo_ArmUntil), until.ToString("O", CultureInfo.InvariantCulture))
                    : AuditDetail.Of(nameof(Messages.AuditText_Labo_ArmTest))
            });
        // Windows open elsewhere (another tab) follow, as for a datacenter.
        await notifier.ArmingChangedAsync(user.Id, datacenter.Id);
        return status;
    }

    public async Task<ArmingStatusDto> DisarmAsync(AppUser user, CancellationToken ct)
    {
        var settings = await RequireSettingsAsync(ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);
        var status = arming.Disarm(user.ArmingId, datacenter);
        // As for a datacenter (EndpointService): "Security" entry, Disarm action.
        await audit.LogAsync(user, AuditActions.Disarm, AuditEntityTypes.Security, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_Disarm)) });
        await notifier.ArmingChangedAsync(user.Id, datacenter.Id);
        return status;
    }

    // =========================================================================================== Jobs

    private async Task<LaboEnvironmentDto> RunSnapshotJobAsync(LaboEnvironmentRow env, IReadOnlyList<LaboVmRow> vms, DatacenterRecord datacenter, AppUser user,
        string title, OperationCode code, Func<LaboVmRow, bool, JobStep> step, CancellationToken ct, IReadOnlyList<JobStep>? after = null)
    {
        using var claim = await ClaimAsync(env.Id, ct);
        var live = await LiveGuestsAsync(datacenter, ct, strict: true);
        var steps = EnsureAllOurs(vms, live).Select(v => step(v, live[v.VmId].IsRunning)).Concat(after ?? []).ToList();
        var job = await StartJobAsync(env.Id, title, datacenter, user, steps, code);
        await AuditEnvironmentAsync(user, datacenter, env, title, job: job);
        return await ToDtoAsync(env, vms, live, await GetSettingsAsync(ct), withSnapshots: false, ct) with { JobId = job.Id, OperationNumber = job.OperationNumber };
    }

    private async Task<LaboEnvironmentDto> StartDeletionAsync(LaboEnvironmentRow env, IReadOnlyList<LaboVmRow> vms, DatacenterRecord datacenter, AppUser user,
        CancellationToken ct)
    {
        using var claim = await ClaimAsync(env.Id, ct);
        var live = await LiveGuestsAsync(datacenter, ct, strict: true);
        var ours = Ours(vms, live);
        // A VMID present but no longer the lab VM (deleted by hand, number reused) is never stopped or deleted.
        // Its row does not prevent the end of the environment: without this, it would stay "failed" forever (nothing to delete by hand).
        var foreign = vms.Where(v => live.ContainsKey(v.VmId) && !ours.Contains(v)).Select(v => $"{v.VmId} ({live[v.VmId].Name})").ToList();
        var steps = new List<JobStep>();
        var destroyed = new HashSet<int>();
        // Lab VMs confirmed (name, creation re-read in Proxmox): re-checked just before deletion, retry included.
        var identities = new Dictionary<int, GuestIdentity>();
        foreach (var vm in ours.ToList())
        {
            if (await guests.CaptureIdentityAsync(datacenter.Id, vm.VmId, ct) is not { } identity)
                continue;
            // The inventory may be a little old: the name read just now in the configuration must still be that of the lab VM.
            if (string.Equals(identity.Name, vm.Name, StringComparison.Ordinal))
                identities[vm.VmId] = identity;
            else
            {
                ours.Remove(vm);
                foreign.Add($"{vm.VmId} ({identity.Name})");
            }
        }

        // VMs to which this job sent a stop: its time does not count, and a refusal says whether the VM is off (its status is read again).
        var stopped = new ConcurrentDictionary<int, bool>();
        async Task<string?> StopAsync(LaboVmRow vm, CancellationToken token)
        {
            if (await guests.EnsureSameGuestAsync(identities.GetValueOrDefault(vm.VmId), token) != GuestIdentityMatch.Same)
                return null;
            // Noted before the stop: cut before the deletion, wilco still knows that this VM is off because of it.
            await stops.AddAsync(new GuestStopRecord(datacenter.Id, vm.VmId, vm.Name, live[vm.VmId].Node, ArmingService.CurrentJobId, time.GetUtcNow()), token);
            var upid = await StopBeforeDeletionAsync(datacenter, vm, user, token);
            if (upid is not null)
                stopped[vm.VmId] = true;
            return upid;
        }

        async Task<string?> DestroyAsync(LaboVmRow vm, CancellationToken token)
        {
            var off = stopped.ContainsKey(vm.VmId);
            try
            {
                if (await guests.EnsureSameGuestAsync(identities.GetValueOrDefault(vm.VmId), token, off) != GuestIdentityMatch.Same)
                    return null;
            }
            catch (GuestIdentityUnprovenException ex) when (off)
            {
                throw ApiException.InvalidState(await guests.GetKeptAfterStopAsync(datacenter.Id, vm.VmId, vm.Name, ex.Message, token) ?? ex.Message);
            }
            // Another machine has the number: nothing recalls the VM that was off.
            catch (GuestReplacedException)
            {
                await ForgetStopAsync(datacenter.Id, vm.VmId);
                throw;
            }

            try
            {
                return (await guests.DestroyAsync(datacenter.Id, vm.VmId, user, token)).Upid;
            }
            catch (ApiException ex) when (off && ex is not UnknownOutcomeException)
            {
                throw ApiException.InvalidState(await guests.GetKeptAfterStopAsync(datacenter.Id, vm.VmId, vm.Name, ex.Message, token) ?? ex.Message);
            }
        }

        foreach (var vm in ours)
        {
            if (live[vm.VmId].IsRunning)
                steps.Add(new JobStep(F(Messages.Labo_Step_Stop, vm.Name), token => StopAsync(vm, token)));
            steps.Add(new JobStep(F(Messages.Labo_Step_Destroy, vm.Name), token => DestroyAsync(vm, token), _ =>
            {
                lock (destroyed)
                    destroyed.Add(vm.VmId);
                return ForgetStopAsync(datacenter.Id, vm.VmId);
            })
            {
                Explain = async (message, token) => stopped.ContainsKey(vm.VmId) ? await guests.GetKeptAfterStopAsync(datacenter.Id, vm.VmId, vm.Name, message, token) : null
            });
        }

        // Guacamole connections of the VMs (RDP in the browser): removed before the end, without blocking the deletion if Guacamole is down.
        if (vms.Any(v => v.GuacamoleConnectionId is not null) || (await GetSettingsAsync(ct)).GuacamoleEnabled)
            steps.Add(GuacamoleCleanupStep(env, datacenter, user));

        // Always started, even after a job interruption: the environment never stays "being removed" without a job.
        steps.Add(new JobStep(Messages.Labo_Step_Finish, async token =>
        {
            if (ours.All(v => destroyed.Contains(v.VmId)))
            {
                await using (var db = await contexts.CreateDbContextAsync(token))
                    await db.LaboEnvironments.Where(e => e.Id == env.Id).ExecuteDeleteAsync(token);
                if (foreign.Count > 0)
                    await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_DeleteForeign), ObjectList.Block(foreign)),
                        code: OperationCodes.LaboGestures.Delete);
                await CloseRequestsAsync(env, user, token);
                return null;
            }

            // Incomplete deletion: the environment stays visible (failed) so that no VM becomes an orphan.
            var left = ours.Where(v => !destroyed.Contains(v.VmId)).Select(v => v.Name).ToList();
            await UpdateEnvironmentAsync(env.Id, e =>
            {
                e.State = LaboState.Failed;
                e.LastError = F(Messages.Error_Labo_DeleteIncomplete, ObjectList.Block(left));
            }, token);
            return null;
        }) { Closing = true, Always = true });
        var previous = env.State;
        // "Being deleted" only if the environment has not changed since it was read: an extension granted at the time of the
        // scheduled deletion never lets an environment that has just been extended be destroyed.
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var marked = await db.LaboEnvironments.Where(e => e.Id == env.Id && e.State == env.State && e.ExpiresAt == env.ExpiresAt)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.State, LaboState.Deleting), ct);
            if (marked == 0)
            {
                await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_DeleteChanged)), success: false,
                    code: OperationCodes.LaboGestures.Delete);
                throw ApiException.InvalidState(Messages.Error_Labo_Busy);
            }
        }

        JobDto job;
        try
        {
            job = await StartJobAsync(env.Id, F(Messages.Labo_Job_Delete, env.Name), datacenter, user, steps, OperationCodes.LaboGestures.Delete);
        }
        catch (Exception ex)
        {
            // Job refused (production datacenter not armed…): nothing has started, the environment takes back its state instead of staying
            // "being removed" without a job (stuck until the next restart).
            await UpdateEnvironmentAsync(env.Id, e =>
            {
                if (e.State == LaboState.Deleting)
                    e.State = previous;
            }, CancellationToken.None);
            await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_DeleteRefused), ex.Message), success: false,
                code: OperationCodes.LaboGestures.Delete);
            throw;
        }

        await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_Deleted)), job: job);
        env.State = LaboState.Deleting;
        return await ToDtoAsync(env, vms, live, await GetSettingsAsync(ct), withSnapshots: false, ct) with { JobId = job.Id, OperationNumber = job.OperationNumber };
    }

    /// <summary>
    ///     Extension requests still pending for a deleted environment: closed (refused, with an answer saying so) instead of
    ///     staying pending for nothing; each is traced.
    /// </summary>
    private async Task CloseRequestsAsync(LaboEnvironmentRow env, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var pending = await db.LaboExtensionRequests.Where(r => r.EnvironmentId == env.Id && r.State == LaboExtensionState.Pending).ToListAsync(ct);
        if (pending.Count == 0)
            return;
        var now = time.GetUtcNow();
        foreach (var row in pending)
        {
            row.State = LaboExtensionState.Refused;
            row.Response = Messages.Labo_Request_ClosedDeleted;
            row.DecidedAt = now;
            row.DecidedBy = user.Email;
        }

        await db.SaveChangesAsync(ct);
        foreach (var row in pending)
        {
            await audit.LogAsync(user, AuditActions.LaboExtension, AuditEntityTypes.LaboEnvironment, env.Id, new AuditContext
            {
                EntityName = $"{env.Name} ({env.OwnerName})",
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtensionClosed), row.Id)
            });
        }
    }

    /// <summary>VM deleted, or its number taken: the note of its stop goes away; a database error does not undo what is done.</summary>
    private async Task ForgetStopAsync(string datacenterId, int vmId)
    {
        try
        {
            await stops.CloseAsync(datacenterId, vmId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Labo : VM {VmId} arrêtée pour sa suppression : note non effacée", vmId);
        }
    }

    /// <summary>
    ///     "Stop" step of a deletion, planned because the VM was running when the job was prepared. It may have stopped since (evening
    ///     shutdown, stop by hand, another job): the forced stop, which re-reads the state at the source, is then refused ("état actuel stopped"). This
    ///     refusal, confirmed by a new reading of the state, is not an error: nothing to stop, the step succeeds without a task and the
    ///     deletion follows. Any other refusal propagates.
    /// </summary>
    private async Task<string?> StopBeforeDeletionAsync(DatacenterRecord datacenter, LaboVmRow vm, AppUser user, CancellationToken ct)
    {
        try
        {
            return (await guests.PowerAsync(datacenter.Id, vm.VmId, PowerAction.Stop, user, ct)).Upid;
        }
        catch (ApiException)
        {
            // Refusal from wilco (InvalidState) or from Proxmox ("VM n not running"): the VM stopped between the inventory reading and the stop.
            if ((await guests.GetDetailAsync(datacenter.Id, vm.VmId, false, ct)).Summary.Status != "stopped")
                throw;
            logger.LogInformation("Labo : {Vm} ({VmId}) déjà arrêtée au moment de sa suppression", vm.Name, vm.VmId);
            return null;
        }
    }

    private async Task<JobDto> StartJobAsync(string environmentId, string title, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobStep> steps,
        OperationCode code)
    {
        // Origin: the environment page ("Back to the origin" link of the operation page); ID with the action code (53 xx).
        var job = await jobs.StartAsync(ToolId, title, datacenter, user, steps, parallelism: 1, origin: $"/lab/environments/{Uri.EscapeDataString(environmentId)}",
            code: code);
        await UpdateEnvironmentAsync(environmentId, e => e.JobId = job.Id, CancellationToken.None);
        return job;
    }

    private async Task<string?> RollbackAsync(DatacenterRecord datacenter, LaboVmRow vm, string snapshot, bool startAfter, AppUser user, CancellationToken ct) =>
        (await guests.RollbackSnapshotAsync(datacenter.Id, vm.VmId, snapshot, new SnapshotRollbackRequest { ConfirmName = vm.Name, StartAfter = startAfter },
            user, ct)).Upid;

    // =========================================================================================== Outils

    private async Task<(LaboEnvironmentRow Env, List<LaboVmRow> Vms, DatacenterRecord Datacenter)> LoadOwnedAsync(string id, AppUser user,
        EffectiveAccessDto access, CancellationToken ct, bool concealOthers = false)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var env = await db.LaboEnvironments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct)
                  ?? throw ApiException.NotFound(F(Messages.Error_Labo_EnvironmentNotFound, id));
        // Lab per datacenter: an environment outside the person's scope (other datacenter, not a member) is not found for them.
        if (!IsAdmin(access) && !LaboAccessRules.CanSee(access.Grants, env.DatacenterId, env.Id))
            throw ApiException.NotFound(F(Messages.Error_Labo_EnvironmentNotFound, id));
        if (env.OwnerId != OwnerOf(user, access) && !IsAdmin(access))
        {
            // Someone else's page is "not found": neither its owner nor even its existence is revealed.
            throw concealOthers
                ? ApiException.NotFound(F(Messages.Error_Labo_EnvironmentNotFound, id))
                : ApiException.Forbidden(F(Messages.Error_Labo_NotOwner, env.OwnerName));
        }

        var vms = await db.LaboVms.AsNoTracking().Where(v => v.EnvironmentId == id).ToListAsync(ct);
        return (env, vms, await inventory.GetDatacenterAsync(env.DatacenterId, ct));
    }

    /// <summary>Owner seen by the request: in "view as", the person viewed (read only), otherwise the caller.</summary>
    private static string OwnerOf(AppUser user, EffectiveAccessDto access) => access.ViewAs ? access.PrincipalId : user.Id;

    /// <summary>
    ///     VMs of the environment still present and really its own: same name (set from the clone, unique per person and
    ///     environment), not a template. A VMID reused by another VM (the lab one deleted by hand, then the number reassigned)
    ///     is set aside. The "labo" tag is not required: a clone interrupted before its configuration does not have it yet, and must remain deletable.
    /// </summary>
    private static List<LaboVmRow> Ours(IReadOnlyList<LaboVmRow> vms, IReadOnlyDictionary<int, GuestSummary> live) =>
        vms.OrderBy(v => v.Index)
            .Where(v => live.TryGetValue(v.VmId, out var g) && !g.IsTemplate && string.Equals(g.Name, v.Name, StringComparison.Ordinal))
            .ToList();

    /// <summary>All the VMs of the environment, if all are still its own (see <see cref="Ours" />); otherwise refusal.</summary>
    private static List<LaboVmRow> EnsureAllOurs(IReadOnlyList<LaboVmRow> vms, IReadOnlyDictionary<int, GuestSummary> live)
    {
        var ours = Ours(vms, live);
        if (ours.Count != vms.Count)
            throw ApiException.InvalidState(F(Messages.Error_Labo_VmMismatch,
                ObjectList.Block(vms.Except(ours).Select(v => v.Name))));
        return ours;
    }

    /// <summary>Proxmox name of an existing personal snapshot (read on the first VM, like the list on the page); otherwise 400 or 404.</summary>
    private async Task<string> ExistingPersonalAsync(DatacenterRecord datacenter, IReadOnlyList<LaboVmRow> vms, string name, CancellationToken ct)
    {
        if (LaboValidator.SnapshotName(name) is { } error)
            throw ApiException.Validation(error);
        if ((await PersonalSnapshotsAsync(datacenter, vms, ct)).All(s => s.Name != name))
            throw ApiException.NotFound(F(Messages.Error_Labo_SnapshotNotFound, name));
        return LaboRules.PersonalPrefix + name;
    }

    /// <summary>The node detail (names, RAM of each, maintenance reasons) is only given to the admin or to whoever reads the infrastructure of this
    /// datacenter.</summary>
    private static bool SeesNodes(EffectiveAccessDto access, string datacenterId) =>
        IsAdmin(access) || AccessScope.Of(access.Grants, Capabilities.Infrastructure).CoversDatacenter(datacenterId);

    /// <summary>Capacity seen by this person: whole, or the totals only (caps, lab RAM) without nodes (see LaboCapacity.Restrict); nothing without a
    /// right on the lab datacenter.</summary>
    private static LaboCapacityDto? CapacityFor(LaboCapacityDto? capacity, EffectiveAccessDto access, string datacenterId) =>
        capacity is null ? null
        : SeesNodes(access, datacenterId) ? capacity
        : LaboAccessRules.CanUse(access.Grants, datacenterId) ? LaboCapacity.Restrict(capacity)
        : null;

    private static bool IsAdmin(EffectiveAccessDto access) => AccessRules.Allows(access.Grants, Capabilities.Administration, ScopeType.All, null);

    private static bool ModelAllowed(LaboModelDto model, EffectiveAccessDto access) =>
        IsAdmin(access) || model.Profiles.Count == 0 || model.Profiles.Any(p => LaboRoles(access).Contains(p));

    /// <summary>Roles counted for the lab: those given on "everything" or on the lab.</summary>
    private static IReadOnlyList<string> LaboRoles(EffectiveAccessDto access) => access.LaboProfiles ?? access.Profiles;

    /// <summary>Connecting (password, .rdp file, Guacamole): refused on an expired environment, like "Start".</summary>
    private static void EnsureConnectable(LaboEnvironmentRow env)
    {
        if (!LaboLifetime.AllowsConnection(env.State))
            throw ApiException.InvalidState(Messages.Error_Labo_Expired);
    }

    private static void EnsureReady(LaboEnvironmentRow env, bool allowExpired = false)
    {
        if (!allowExpired && env.State == LaboState.Expired)
            throw ApiException.InvalidState(Messages.Error_Labo_Expired);
        if (env.State == LaboState.Ready || (allowExpired && env.State == LaboState.Expired))
            return;
        throw ApiException.InvalidState(Messages.Error_Labo_Busy);
    }

    /// <summary>
    ///     Environments for which an operation is being prepared: the "no running job" check and the start are done under this reservation,
    ///     so that two simultaneous requests (double click, scheduler) never start two operations on the same environment.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _Claims = new(StringComparer.Ordinal);

    /// <summary>Last deletion started by the scheduler, per environment: a failure is only retried after "labo.suppression.nouvel-essai".</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _ScheduledDeletions = new(StringComparer.Ordinal);

    /// <summary>
    ///     Reserves the environment while an operation is prepared and started; refusal (409) if another is being prepared or if a job is running (re-read
    ///     from the database: the one a neighbouring request has just started counts too).
    /// </summary>
    private async Task<IDisposable> ClaimAsync(string environmentId, CancellationToken ct)
    {
        if (!_Claims.TryAdd(environmentId, 0))
            throw ApiException.InvalidState(Messages.Error_Labo_Busy);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var jobId = await db.LaboEnvironments.AsNoTracking().Where(e => e.Id == environmentId).Select(e => e.JobId).FirstOrDefaultAsync(ct);
            if (jobId is not null && jobs.Get(jobId) is { IsFinished: false })
                throw ApiException.InvalidState(Messages.Error_Labo_Busy);
            return new EnvironmentClaim(_Claims, environmentId);
        }
        catch
        {
            _Claims.TryRemove(environmentId, out _);
            throw;
        }
    }

    private sealed class EnvironmentClaim(ConcurrentDictionary<string, byte> claims, string environmentId) : IDisposable
    {
        public void Dispose() => claims.TryRemove(environmentId, out _);
    }

    private async Task<LaboSettingsDto> RequireSettingsAsync(CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        return settings.DatacenterId is null ? throw ApiException.InvalidState(Messages.Error_Labo_NotConfigured) : settings;
    }

    private async Task UpdateEnvironmentAsync(string id, Action<LaboEnvironmentRow> change, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboEnvironments.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (row is null)
            return;
        change(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Row erased between the reading and the write (a very short deletion job finished before): nothing to update.
        }
    }

    /// <summary>
    ///     Traces an action on the environment: under the ID of its <paramref name="job" /> (one operation, one ID), otherwise under an ID with the code
    ///     <paramref name="code" /> (that of the action by default).
    /// </summary>
    private async Task AuditEnvironmentAsync(AppUser user, DatacenterRecord datacenter, LaboEnvironmentRow env, AuditDetail details, bool success = true,
        string action = AuditActions.LaboEnvironment, OperationCode? code = null, JobDto? job = null) =>
        await audit.LogAsync(user, action, AuditEntityTypes.LaboEnvironment, env.Id, new AuditContext
        {
            EntityName = $"{env.Name} ({env.OwnerName})", Datacenter = datacenter, Detail = details, Success = success, Code = code,
            OperationNumber = job?.OperationNumber
        });

    /// <summary>Creation refused before any clone (capacity safeguard, VLAN range exhausted): traced as a failure, under the requested name.</summary>
    private async Task AuditRefusalAsync(AppUser user, DatacenterRecord datacenter, string name, AuditDetail details) =>
        await audit.LogAsync(user, AuditActions.LaboEnvironment, AuditEntityTypes.LaboEnvironment, name,
            new AuditContext { EntityName = name, Datacenter = datacenter, Success = false, Detail = details, Code = OperationCodes.LaboGestures.Create });

    /// <param name="datacenter">Lab datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="strict">True: a read error propagates (what acts on the VMs must never believe they are missing). Otherwise the page is shown without them.</param>
    private async Task<Dictionary<int, GuestSummary>> LiveGuestsAsync(DatacenterRecord datacenter, CancellationToken ct, bool strict = false)
    {
        try
        {
            return (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First());
        }
        catch (ApiException ex) when (!strict)
        {
            logger.LogWarning("Inventaire du labo illisible : {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>Environments datacenter and its inventory (empty if unreadable); datacenter null if it was deleted.</summary>
    private sealed record EnvironmentSite(DatacenterRecord? Datacenter, Dictionary<int, GuestSummary> Live);

    /// <summary>
    ///     Inventory of each datacenter carrying these environments: each is read, operated and deleted on the datacenter of its creation,
    ///     even if the lab has changed datacenter since. The lab datacenter, already read, is not re-read. <paramref name="onlyRead" /> (scheduler): an
    ///     unreadable datacenter counts as absent, its environments wait for the next pass instead of being taken as without VMs.
    /// </summary>
    private async Task<Dictionary<string, EnvironmentSite>> SitesAsync(IEnumerable<string> datacenterIds, CancellationToken ct,
        DatacenterRecord? labo = null, Dictionary<int, GuestSummary>? laboLive = null, bool onlyRead = false)
    {
        var sites = new Dictionary<string, EnvironmentSite>(StringComparer.Ordinal);
        if (labo is not null && laboLive is not null)
            sites[labo.Id] = new EnvironmentSite(labo, laboLive);
        foreach (var id in datacenterIds.Distinct(StringComparer.Ordinal).Where(id => !sites.ContainsKey(id)).ToList())
        {
            var datacenter = await datacenters.GetAsync(id, ct);
            if (datacenter is null)
                logger.LogWarning("Labo : datacenter {DatacenterId} d'environnements introuvable", id);
            try
            {
                sites[id] = new EnvironmentSite(datacenter, datacenter is null ? [] : await LiveGuestsAsync(datacenter, ct, strict: onlyRead));
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Labo : {Datacenter} illisible, environnements laissés pour ce passage : {Message}", datacenter?.Name, ex.Message);
                sites[id] = new EnvironmentSite(null, []);
            }
        }

        return sites;
    }

    private async Task<IReadOnlyList<SnapshotDto>> PersonalSnapshotsAsync(DatacenterRecord datacenter, IReadOnlyList<LaboVmRow> vms, CancellationToken ct)
    {
        if (vms.OrderBy(v => v.Index).FirstOrDefault() is not { } first)
            return [];
        return (await guests.GetSnapshotsAsync(datacenter.Id, first.VmId, ct))
            .Where(s => s.Name.StartsWith(LaboRules.PersonalPrefix, StringComparison.Ordinal))
            .Select(s => s with { Name = s.Name[LaboRules.PersonalPrefix.Length..] })
            .ToList();
    }

    /// <summary>
    ///     Address of each running VM (QEMU agent), without APIPA, loopback or IPv6 link-local; the VMs are read in parallel, each
    ///     within the configured timeout (a VM whose agent is slow stays without an address, without delaying the page).
    /// </summary>
    /// <remarks>
    ///     <c>kept</c> (home, page of an environment): an address read less than "labo.adresses.gardees" ago is
    ///     reused, and a VM without an address is re-read. Actions (connection, Guacamole) always re-read. At most "labo.adresses.paralleles" VMs
    ///     queried at a time, each within its timeout.
    /// </remarks>
    private async Task<IReadOnlyDictionary<int, string>> AddressesAsync(DatacenterRecord datacenter, IReadOnlyList<LaboVmRow> vms,
        IReadOnlyDictionary<int, GuestSummary> live, CancellationToken ct, bool kept = false)
    {
        var running = Ours(vms, live).Where(v => live[v.VmId].IsRunning).ToList();
        if (running.Count == 0)
            return new Dictionary<int, string>();
        var reader = clients.CreateReader(datacenter);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, appSettings.GetInteger(Entities.Settings.LaboSettings.AddressSeconds)));
        var keep = kept ? TimeSpan.FromSeconds(Math.Max(0, appSettings.GetInteger(Entities.Settings.LaboSettings.AddressKeepSeconds))) : TimeSpan.Zero;
        var miss = kept ? TimeSpan.FromSeconds(Math.Max(0, appSettings.GetInteger(Entities.Settings.LaboSettings.AddressMissSeconds))) : TimeSpan.Zero;
        var parallel = (int)Math.Clamp(appSettings.GetInteger(Entities.Settings.LaboSettings.AddressParallel), 1, 32);
        var found = new string?[running.Count];
        // Very old addresses (deleted VMs included) and stale failures forgotten: the dictionaries stay bounded; an address older
        // than "keep" remains the fallback for a silent agent (VM frozen by a snapshot).
        if (keep > TimeSpan.Zero)
            foreach (var old in _Addresses.Where(a => time.GetUtcNow() - a.Value.At >= keep * 10).ToList())
                _Addresses.TryRemove(old);
        if (miss > TimeSpan.Zero)
            foreach (var old in _AddressMisses.Where(a => time.GetUtcNow() - a.Value >= miss).ToList())
                _AddressMisses.TryRemove(old);
        await Parallel.ForEachAsync(Enumerable.Range(0, running.Count), new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct },
            async (i, token) =>
            {
                var vm = running[i];
                var guest = live[vm.VmId];
                var key = LaboRules.AddressKey(datacenter.Id, guest.VmId, guest.Node, guest.Name);
                if (keep > TimeSpan.Zero && _Addresses.TryGetValue(key, out var known) && time.GetUtcNow() - known.At < keep)
                {
                    found[i] = known.Address;
                    return;
                }

                // Agent silent for less than "miss": no re-reading (the page does not wait 3 s again), fallback to the last known address.
                if (miss > TimeSpan.Zero && _AddressMisses.ContainsKey(key))
                {
                    found[i] = LastKnown(key, kept);
                    return;
                }

                // An already known address is returned right away and re-read in the background; the page never waits for the agent
                // of a VM that is restarting (3 s), only a VM never read waits for it.
                if (LastKnown(key, kept) is { } last)
                {
                    found[i] = last;
                    if (_AddressReads.TryAdd(key, 0))
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await ReadAddressAsync(reader, guest, key, vm.Name, timeout, miss, CancellationToken.None);
                            }
                            finally
                            {
                                _AddressReads.TryRemove(key, out _);
                            }
                        }, CancellationToken.None);
                    return;
                }

                found[i] = await ReadAddressAsync(reader, guest, key, vm.Name, timeout, miss, token) ?? LastKnown(key, kept);
            });
        return running.Select((vm, i) => (vm.VmId, Address: found[i])).Where(f => f.Address is not null).ToDictionary(f => f.VmId, f => f.Address!);
    }

    private readonly ConcurrentDictionary<string, (string Address, DateTimeOffset At)> _Addresses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _AddressMisses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _AddressReads = new(StringComparer.Ordinal);

    /// <summary>Address read by the QEMU agent, noted (read or silent) for the following readings; null if the agent does not give it.</summary>
    private async Task<string?> ReadAddressAsync(ProxmoxClient reader, GuestSummary guest, string key, string name, TimeSpan timeout, TimeSpan miss,
        CancellationToken ct)
    {
        string? address = null;
        try
        {
            var data = await reader.GetAsync<JsonElement>($"nodes/{guest.Node}/qemu/{guest.VmId}/agent/network-get-interfaces", null, timeout, ct);
            address = LaboNetwork.ConnectAddress(GuestIpParser.FromAgent(data));
        }
        catch (ApiException ex)
        {
            // Agent not started yet, Windows in the middle of booting, frozen VM: the address stays unknown (or the last known one).
            logger.LogDebug("Adresse de {Vm} illisible : {Message}", name, ex.Message);
        }

        if (address is not null)
        {
            _Addresses[key] = (address, time.GetUtcNow());
            _AddressMisses.TryRemove(key, out _);
        }
        else if (miss > TimeSpan.Zero)
            _AddressMisses[key] = time.GetUtcNow();
        return address;
    }

    /// <summary>Last address read of a VM that is still running (page, not action: an action never acts on a stale address).</summary>
    private string? LastKnown(string key, bool kept) => kept && _Addresses.TryGetValue(key, out var known) ? known.Address : null;

    private async Task<LaboEnvironmentDto> ToDtoAsync(LaboEnvironmentRow env, IReadOnlyList<LaboVmRow> vms, IReadOnlyDictionary<int, GuestSummary> live,
        LaboSettingsDto settings, bool withSnapshots, CancellationToken ct, LaboExtensionRequestDto? lastRequest = null,
        IReadOnlyDictionary<int, string>? addresses = null)
    {
        IReadOnlyList<SnapshotDto> snapshots = [];
        if (withSnapshots && env.State is (LaboState.Ready or LaboState.Expired) && await datacenters.GetAsync(env.DatacenterId, ct) is { } home)
        {
            try
            {
                snapshots = await PersonalSnapshotsAsync(home, vms, ct);
            }
            catch (ApiException ex)
            {
                // The page is shown without them; an action on the snapshots, itself, returns the error.
                logger.LogDebug("Snapshots de l'environnement {Environment} illisibles : {Message}", env.Id, ex.Message);
            }
        }

        var job = env.JobId is null ? null : jobs.Get(env.JobId);
        return new LaboEnvironmentDto
        {
            Id = env.Id,
            Name = env.Name,
            OwnerId = env.OwnerId,
            OwnerName = env.OwnerName,
            DatacenterId = env.DatacenterId,
            ModelName = env.ModelName,
            State = env.State,
            CreatedAt = env.CreatedAt,
            ExpiresAt = env.ExpiresAt,
            DeleteAt = LaboLifetime.DeleteAt(env.ExpiresAt, env.ExpiredNoticeAt, settings.GraceDays),
            Extensions = env.Extensions,
            ExtensionsLeft = LaboLifetime.ExtensionsLeft(env.Extensions, settings.MaxExtensions),
            VlanTag = env.VlanTag,
            LastRequest = lastRequest,
            Notice = env.Notice,
            AppVersion = env.AppVersion,
            Note = env.Note,
            AutoShutdown = env.AutoShutdown,
            NightlyReset = env.NightlyReset,
            ShutdownSkipped = env.AutoShutdown && LaboRules.ShutdownSkipped(time.GetLocalNow(), settings.ShutdownHour, env.LastAutoShutdownAt),
            CanSkipShutdown = LaboRules.CanSkipShutdown(time.GetLocalNow(), settings.ShutdownHour, env.AutoShutdown, env.NightlyReset),
            CleanAt = env.CleanAt,
            MemoryMb = env.MemoryMb,
            LastError = env.LastError,
            JobId = job is { IsFinished: false } ? job.Id : null,
            PersonalSnapshots = snapshots,
            Vms = vms.OrderBy(v => v.Index).Select(v => live.TryGetValue(v.VmId, out var g)
                ? new LaboVmDto
                {
                    VmId = v.VmId, Name = v.Name, Role = v.Role, Status = g.Status, Node = g.Node, CpuUsage = g.CpuUsage, MemUsed = g.MemUsed,
                    MemTotal = g.MemTotal, CpuPeak = g.CpuPeak, MemPeak = g.MemPeak, HasCredentials = v.PasswordEncrypted is not null, DeployedBy = env.OwnerName,
                    Ip = g.IsRunning ? addresses?.GetValueOrDefault(v.VmId) : null, SshUser = v.SshUser
                }
                : new LaboVmDto
                {
                    VmId = v.VmId, Name = v.Name, Role = v.Role, Status = AbsentVm, HasCredentials = v.PasswordEncrypted is not null, DeployedBy = env.OwnerName,
                    SshUser = v.SshUser
                }).ToList()
        };
    }

    private static LaboSettingsDto ToDto(LaboSettingsRow row) => new()
    {
        DatacenterId = row.DatacenterId,
        Pool = row.Pool,
        Storage = row.Storage,
        Bridge = row.Bridge,
        VlanTag = row.VlanTag,
        LinkedClone = row.LinkedClone,
        ShutdownHour = row.ShutdownHour,
        NightlyResetHour = row.NightlyResetHour,
        ReminderDays = row.ReminderDays,
        GraceDays = row.GraceDays,
        AdminUser = row.AdminUser,
        ClusterRamMaxPercent = row.ClusterRamMaxPercent,
        NodeRamMaxPercent = row.NodeRamMaxPercent,
        LaboRamMaxGb = row.LaboRamMaxGb,
        LifetimeDays = row.LifetimeDays,
        ExtensionDays = row.ExtensionDays,
        MaxExtensions = row.MaxExtensions,
        SnapshotWithRam = row.SnapshotWithRam,
        ReminderTeams = row.ReminderTeams,
        VlanPerEnvironment = row.VlanPerEnvironment,
        VlanRangeStart = row.VlanRangeStart,
        VlanRangeEnd = row.VlanRangeEnd,
        GuacamoleEnabled = row.GuacamoleEnabled,
        GuacamoleGroup = row.GuacamoleGroup
    };

    private static LaboModelDto ToDto(LaboModelRow row, IReadOnlyDictionary<int, long> memory)
    {
        var vms = JsonSerializer.Deserialize<List<LaboModelVm>>(row.VmsJson, _Json) ?? [];
        return new LaboModelDto
        {
            Id = row.Id, Name = row.Name, Description = row.Description, Vms = vms, Profiles = row.Profiles,
            MemoryMb = vms.Sum(v => memory.GetValueOrDefault(v.TemplateVmId))
        };
    }

    /// <summary>Proxmox tag of the owner: lowercase letters, digits and hyphens.</summary>
    private static string TagSlug(string owner)
    {
        var builder = new StringBuilder("owner-");
        foreach (var c in owner.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
                builder.Append(c);
            else if (c is ' ' or '.' or '-' or '_' && builder[^1] != '-')
                builder.Append('-');
        }

        return builder.ToString().TrimEnd('-');
    }
}
