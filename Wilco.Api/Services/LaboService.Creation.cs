using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using LaboCatalog = Entities.Settings.LaboSettings;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Lab: creation of an environment. Checks (blueprint or template open to the person, quota, lifetime, capacity, VLAN)
///     then job: clone (reserved VMID), configure, start each VM, wait for the end of the first boot (QEMU agent), stabilize,
///     take the clean state (with the RAM according to the setting).
/// </summary>
internal sealed partial class LaboService
{
    /// <summary>Capacity check and recording of a creation, one at a time: two simultaneous creations do not exceed a cap.</summary>
    private readonly SemaphoreSlim _CreationGate = new(1, 1);

    /// <summary>
    ///     Free number then clone, one at a time: two simultaneous creations never get the same VMID from /cluster/nextid (the
    ///     clone, once posted, reserves its number in Proxmox).
    /// </summary>
    private readonly SemaphoreSlim _VmIdGate = new(1, 1);

    /// <summary>
    ///     VM names reserved by the creations in progress, as long as their clones have not written their rows: two creations close together
    ///     (same person, neighbouring environment names) never get the same machine name. Released at the end of the job.
    /// </summary>
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _ReservedNames = new(StringComparer.Ordinal);

    /// <summary>Machine names already taken on the lab network: lab VMs, datacenter VMs, names reserved by a creation in progress.</summary>
    private async Task<HashSet<string>> TakenVmNamesAsync(WilcoDbContext db, IReadOnlyDictionary<int, GuestSummary> live, CancellationToken ct) =>
        (await db.LaboVms.AsNoTracking().Select(v => v.Name).ToListAsync(ct))
        .Concat(live.Values.Select(g => g.Name))
        .Concat(_ReservedNames.Values.SelectMany(n => n))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Prefix of the person's VMs (<see cref="LaboRules.OwnerPrefix" />), from the names of the existing lab VMs: never that of another
    /// person.</summary>
    private static async Task<string> OwnerPrefixAsync(WilcoDbContext db, string ownerId, string ownerName, CancellationToken ct)
    {
        var rows = await db.LaboVms.AsNoTracking()
            .Join(db.LaboEnvironments.AsNoTracking(), v => v.EnvironmentId, e => e.Id, (v, e) => new { e.OwnerId, v.Name }).ToListAsync(ct);
        string PrefixOf(string name) => name.Contains('-', StringComparison.Ordinal) ? name[..name.IndexOf('-', StringComparison.Ordinal)] : name;
        return LaboRules.OwnerPrefix(ownerName, rows.Where(r => r.OwnerId == ownerId).Select(r => PrefixOf(r.Name)),
            rows.Where(r => r.OwnerId != ownerId).Select(r => PrefixOf(r.Name)));
    }

    public async Task<IReadOnlyList<string>> PreviewVmNamesAsync(string name, int count, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        // Same computation as the creation (names already taken included), without reserving anything; the name follows the same rules as the field.
        if (LaboValidator.EnvironmentName(name?.Trim() ?? "") is not null || count < 1 || count > LaboRules.MaxPreviewVms)
            return [];
        var settings = await RequireSettingsAsync(ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);
        if (!LaboAccessRules.CanUse(access.Grants, datacenter.Id))
            return [];
        var live = await LiveGuestsAsync(datacenter, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var owner = string.IsNullOrWhiteSpace(access.DisplayName) ? user.Email : access.DisplayName;
        return LaboRules.VmNames(owner, name!.Trim(), count, await TakenVmNamesAsync(db, live, ct), await OwnerPrefixAsync(db, user.Id, owner, ct));
    }

    public async Task<LaboEnvironmentDto> CreateAsync(LaboCreateRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        if (LaboValidator.EnvironmentName(request.Name) is { } nameError)
            throw ApiException.Validation(nameError);
        var version = TextRules.NullIfBlank(request.AppVersion);
        if (LaboValidator.Note(request.Note?.Trim()) is { } noteError)
            throw ApiException.BadRequest(noteError);
        if (LaboValidator.AppVersion(version) is { } versionError)
            throw ApiException.Validation(versionError);

        var settings = await RequireSettingsAsync(ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);
        // Lab per datacenter: creation only on a datacenter where "Use the lab" is granted (the refusal is traced).
        if (!LaboAccessRules.CanUse(access.Grants, datacenter.Id))
        {
            await AuditRefusalAsync(user, datacenter, request.Name, AuditDetail.Of(nameof(Messages.AuditText_Labo_DatacenterRefused)));
            throw ApiException.Forbidden(F(Messages.Error_Labo_DatacenterNotAllowed, datacenter.Name));
        }

        var live = await LiveGuestsAsync(datacenter, ct, strict: true);
        var templates = await RetainedTemplatesAsync(settings, ct, live);
        var visible = await VisibleTemplatesAsync(templates.Select(t => t.Dto.VmId), access, ct);
        var (modelId, modelName, specs, memoryMb, size) = await ResolveContentAsync(request, templates, visible, access, ct);
        var quota = LaboRules.EffectiveQuota(await GetQuotasAsync(ct), LaboRoles(access)) ?? throw ApiException.Forbidden(Messages.Error_Labo_NoQuota);
        if (LaboLifetime.CheckInitialDays(settings, quota, request.Days) is { } lifetimeError)
            throw ApiException.Validation(lifetimeError);

        LaboEnvironmentRow? env = null;
        LaboEnvironmentRow? replaced = null;
        IReadOnlyList<string> placement;
        IReadOnlyList<string> vmNames;
        await _CreationGate.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var all = await db.LaboEnvironments.AsNoTracking().Where(e => e.OwnerId == user.Id).ToListAsync(ct);
            // "Start again": the person's failed creation, replaced by this one (neither its name nor its quota counts against them).
            if (!string.IsNullOrEmpty(request.ReplacesEnvironmentId))
                replaced = all.FirstOrDefault(e => e.Id == request.ReplacesEnvironmentId && e.State == LaboState.Failed)
                           ?? throw ApiException.InvalidState(Messages.Error_Labo_RetryNotFailed);
            var mine = all.Where(e => e.State != LaboState.Deleting && e.Id != replaced?.Id).ToList();
            if (all.Any(e => e.Name == request.Name && e.Id != replaced?.Id))
                throw ApiException.Conflict(F(Messages.Error_Labo_NameExists, request.Name));
            if (LaboRules.CheckQuota(quota, mine.Count, mine.Sum(e => e.MemoryMb), memoryMb, request.Days) is { } quotaError)
                throw ApiException.Validation(quotaError);

            // Capacity safeguard before any clone: clear refusal (409), traced in the audit.
            var capacity = await CapacityAsync(datacenter, settings, templates, live, ct);
            var vms = LaboCapacity.Templates(capacity, specs.Select(s => s.TemplateVmId))
                      ?? throw ApiException.Validation(F(Messages.Error_Labo_TemplateMissing,
                          specs.First(s => capacity.Templates.All(t => t.VmId != s.TemplateVmId)).TemplateVmId));
            var check = LaboCapacity.Check(capacity, size is null ? vms : [.. vms.Select(v => v with { MemoryMb = size.MemoryMb })]);
            if (!check.Accepted)
            {
                await AuditRefusalAsync(user, datacenter, request.Name, AuditDetail.Of(nameof(Messages.AuditText_Labo_CreateGuardRefused), check.Reason));
                // The node detail stays in the audit; the person without a right on the infrastructure only receives a general refusal.
                throw ApiException.InvalidState(check.NodeReason && !SeesNodes(access, datacenter.Id) ? Messages.Labo_Capacity_Full : check.Reason!);
            }

            placement = check.Placement;
            var now = time.GetUtcNow();
            env = new LaboEnvironmentRow
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = request.Name,
                OwnerId = user.Id,
                OwnerName = string.IsNullOrWhiteSpace(access.DisplayName) ? user.Email : access.DisplayName,
                OwnerEmail = await OwnerEmailAsync(db, user, ct),
                DatacenterId = datacenter.Id,
                ModelId = modelId,
                ModelName = modelName,
                State = LaboState.Creating,
                CreatedAt = now,
                ExpiresAt = now.AddDays(request.Days),
                AutoShutdown = request.AutoShutdown,
                NightlyReset = request.NightlyReset,
                AppVersion = version,
                Note = TextRules.NullIfBlank(request.Note),
                MemoryMb = memoryMb,
                // Daily events start from the creation: created at 9 pm, it is not shut down within the minute (nor reset).
                LastAutoShutdownAt = now,
                LastNightlyResetAt = now
            };
            // The name is unique per person: the one replaced leaves it to the new one, until its deletion.
            if (replaced?.Name == env.Name)
                await UpdateEnvironmentAsync(replaced.Id, e => e.Name = NameAside(replaced), CancellationToken.None);
            if (!await InsertEnvironmentAsync(env, settings, ct))
            {
                // VLAN range exhausted: clear refusal (409), traced in the audit like a safeguard refusal.
                var exhausted = F(Messages.Labo_Error_VlanExhausted, settings.VlanRangeStart, settings.VlanRangeEnd);
                await AuditRefusalAsync(user, datacenter, request.Name, AuditDetail.Of(nameof(Messages.AuditText_Labo_CreateRefused), exhausted));
                throw ApiException.InvalidState(exhausted);
            }

            // Unique machine names on the lab network: neither a lab VM (even being deleted), nor a datacenter VM, nor
            // a name reserved by a creation still in progress (its clones have not all written their row); chosen and reserved under the
            // same lock as the recording.
            var taken = await TakenVmNamesAsync(db, live, ct);
            vmNames = LaboRules.VmNames(env.OwnerName, env.Name, specs.Count, taken, await OwnerPrefixAsync(db, env.OwnerId, env.OwnerName, ct));
            _ReservedNames[env.Id] = vmNames;
        }
        catch (Exception) when (env is not null)
        {
            await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None))
                await db.LaboEnvironments.Where(e => e.Id == env.Id).ExecuteDeleteAsync(CancellationToken.None);
            await GiveNameBackAsync(replaced);
            throw;
        }
        finally
        {
            _CreationGate.Release();
        }

        // VLAN of the VMs: that of the environment (one per environment), otherwise that of the person's role, otherwise that of the lab Settings.
        var vlan = env.VlanTag ?? LaboIpRules.ProfileVlan(appSettings.GetText(LaboCatalog.ProfileVlans), LaboRoles(access)) ?? settings.VlanTag;
        JobDto job;
        LaboAddressing? addressing;
        try
        {
            var linux = new LinuxAccess(LinuxUser(), await KeyLinesAsync(user.Id, request.ExcludedKeys, ct));
            addressing = await ChooseAddressesAsync(env, vlan, specs.Count, (placement.Count > 0 ? placement[0] : null), datacenter, user, ct);
            var steps = CreationSteps(env, specs, vmNames, placement, templates, settings, datacenter, user, size, linux, vlan, addressing);
            job = await StartJobAsync(env.Id, F(Messages.Labo_Job_Create, env.Name), datacenter, user, steps, OperationCodes.LaboGestures.Create);
        }
        catch (Exception)
        {
            // Job refused (production datacenter not armed…), IPs not found, or request cut off during the choice of addresses (tab closed,
            // proxy timeout): no VM has started, the environment does not stay "being created" without a job, its names and IPs reserved.
            _ReservedNames.TryRemove(env.Id, out _);
            _ReservedIps.TryRemove(env.Id, out _);
            await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None))
                await db.LaboEnvironments.Where(e => e.Id == env.Id).ExecuteDeleteAsync(CancellationToken.None);
            await GiveNameBackAsync(replaced);
            throw;
        }

        await AuditEnvironmentAsync(user, datacenter, env,
            AuditDetail.Of(nameof(Messages.AuditText_Labo_Created), modelName, specs.Count,
                size is null ? "" : AuditDetail.Of(nameof(Messages.AuditText_Labo_CreatedSize), size.Label), request.Days, string.Join(", ", placement))
            + (vlan is { } tag ? AuditDetail.Of(nameof(Messages.AuditText_Labo_CreatedVlan), tag) : null)
            + (addressing is null ? null : AuditDetail.Of(nameof(Messages.AuditText_Labo_CreatedIps), string.Join(", ", AddressesOf(addressing))))
            + (env.AppVersion is { } appVersion ? AuditDetail.Of(nameof(Messages.AuditText_Labo_CreatedVersion), appVersion) : null), job: job);
        // The failed environment disappears at the time of the new creation; a refusal here does not undo the started creation (its card remains deletable).
        if (replaced is not null)
        {
            try
            {
                await DeleteAsync(replaced.Id, user, access, ct);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Environnement {Id} en échec : suppression après « Recommencer » refusée ({Reason})", replaced.Id, ex.Message);
            }
        }

        return (await ToDtoAsync(env, [], new Dictionary<int, GuestSummary>(), settings, withSnapshots: false, ct)) with { JobId = job.Id, OperationNumber = job.OperationNumber };
    }

    /// <summary>Name set aside: "~" is refused in a name that a person chooses.</summary>
    private static string NameAside(LaboEnvironmentRow replaced) => $"{(replaced.Name.Length > 33 ? replaced.Name[..33] : replaced.Name)}~{replaced.Id[..6]}";

    /// <summary>Nothing was created: the failed environment is found again under its name. Best effort, it stays deletable whatever its name.</summary>
    private async Task GiveNameBackAsync(LaboEnvironmentRow? replaced)
    {
        if (replaced is null)
            return;
        try
        {
            await UpdateEnvironmentAsync(replaced.Id, e => e.Name = replaced.Name, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Labo : environnement en échec {Id} non remis sous son nom", replaced.Id);
        }
    }

    /// <summary>What the environment will contain: a blueprint (allowed profile, all its templates visible) or a VM from a visible template.</summary>
    private async Task<(long? ModelId, string Name, IReadOnlyList<LaboModelVm> Vms, long MemoryMb, LaboSizeDto? Size)> ResolveContentAsync(
        LaboCreateRequest request, IReadOnlyList<TemplateInfo> templates, IReadOnlySet<int> visible, EffectiveAccessDto access, CancellationToken ct)
    {
        if (request.TemplateVmId is { } templateId)
        {
            var template = templates.FirstOrDefault(t => t.Dto.VmId == templateId && t.Dto.Present)
                           ?? throw ApiException.NotFound(F(Messages.Error_Labo_TemplateMissing, templateId));
            if (!visible.Contains(templateId))
                throw ApiException.Forbidden(F(Messages.Labo_Error_TemplateNotVisible, template.Dto.Name));
            // A single VM takes the requested size (vCPU and RAM from the Settings), otherwise that of the template.
            var size = LaboRules.Size(Sizes(), request.Size);
            return (null, template.Dto.Name, [new LaboModelVm { TemplateVmId = templateId, Role = template.Dto.Name }], size?.MemoryMb ?? template.Dto.MemoryMb,
                size);
        }

        var memory = templates.ToDictionary(t => t.Dto.VmId, t => t.Dto.MemoryMb);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.ModelId, ct) ?? throw ApiException.NotFound(Messages.Error_Labo_ModelNotFound);
        var model = ToDto(row, memory);
        if (!ModelAllowed(model, access))
            throw ApiException.Forbidden(Messages.Error_Labo_ModelNotAllowed);
        if (!LaboTemplateAccess.ModelVisible(model, visible))
            throw ApiException.Forbidden(Messages.Labo_Error_ModelTemplatesHidden);
        return (model.Id, model.Name, model.Vms, model.MemoryMb, null);
    }

    /// <summary>
    ///     Records the environment, with the smallest free VLAN of the range if the option is active (unique in the database: a simultaneous
    ///     creation that took the same one takes another). False, without recording anything, if the range is exhausted.
    /// </summary>
    private async Task<bool> InsertEnvironmentAsync(LaboEnvironmentRow env, LaboSettingsDto settings, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            if (settings is { VlanPerEnvironment: true, VlanRangeStart: { } start, VlanRangeEnd: { } end })
            {
                var used = await db.LaboEnvironments.AsNoTracking().Select(e => e.VlanTag).ToListAsync(ct);
                env.VlanTag = LaboNetwork.NextVlan(start, end, used);
                if (env.VlanTag is null)
                    return false;
            }

            db.LaboEnvironments.Add(env);
            try
            {
                await db.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } pg)
            {
                if (pg.ConstraintName?.Contains("vlan", StringComparison.Ordinal) == true && attempt < 5)
                    continue;
                // Double click: the second creation of the same name loses the race.
                throw ApiException.Conflict(F(Messages.Error_Labo_NameExists, env.Name));
            }
        }
    }

    /// <summary>
    ///     Owner's email for the reminders: that of the local account, otherwise that of the identity (Entra ID, v1 included: "upn",
    ///     "email"), if it is one.
    /// </summary>
    private static async Task<string?> OwnerEmailAsync(WilcoDbContext db, AppUser user, CancellationToken ct)
    {
        if (AccountRules.LocalId(user.Id) is { } localId)
            return await db.Users.AsNoTracking().Where(u => u.Id == localId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        return user.MailAddress ?? (IntegrationValidator.Email(user.Email) is null ? user.Email : null);
    }

    /// <summary>Access to Linux VMs: cloud-init account from the Settings, team keys ticked by default and the person's keys.</summary>
    private sealed record LinuxAccess(string User, IReadOnlyList<string> Keys);

    private List<JobStep> CreationSteps(LaboEnvironmentRow env, IReadOnlyList<LaboModelVm> specs, IReadOnlyList<string> names, IReadOnlyList<string> placement,
        IReadOnlyList<TemplateInfo> templates, LaboSettingsDto settings, DatacenterRecord datacenter, AppUser user, LaboSizeDto? size, LinuxAccess linux,
        int? vlan, LaboAddressing? addressing)
    {
        var steps = new List<JobStep>();
        var count = specs.Count;
        var cloned = new int?[count];
        var configured = new bool[count];
        var started = new bool[count];
        var cleaned = new bool[count];
        var withoutRam = new bool[count];

        // 1. For each VM: clone on the chosen node, configure, start (the VMs start together, the first boots overlap).
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var spec = specs[i];
            var name = names[index];
            var node = placement.Count > index ? placement[index] : null;
            var password = PasswordGenerator.Generate();
            var template = templates.FirstOrDefault(t => t.Dto.VmId == spec.TemplateVmId)?.Dto;
            var templateNode = template?.Node;
            // Linux VM (OS type l24 / l26): SSH connection with the keys, account of the template otherwise that of the Settings; otherwise (Windows),
            // administrator account and password.
            var sshUser = LaboRules.IsLinux(template?.OsType) ? LaboRules.LinuxUser(template?.CloudInitUser, linux.User) : null;
            var cloneLabel = node is null || node == templateNode
                ? F(Messages.Labo_Step_Clone, spec.TemplateVmId, name)
                : F(Messages.Labo_Step_CloneOn, spec.TemplateVmId, name, node);

            steps.Add(new JobStep(cloneLabel, async token =>
            {
                var (vmId, upid) = await CloneAsync(env, spec, index, name, password, sshUser, node, settings, datacenter, user, token);
                cloned[index] = vmId;
                return upid;
            }));

            steps.Add(new JobStep(vlan is { } tagged
                    ? F(Messages.Labo_Step_ConfigureVlan, name, tagged)
                    : F(Messages.Labo_Step_Configure, name), async token =>
                {
                    var vmId = Require(cloned[index]);
                    var ipConfig = addressing is null ? null : LaboIpRules.IpConfig(addressing.Vnet, addressing.Octets[index]);
                    var values = await CloneConfigurationAsync(datacenter, vmId, env, settings, password, size, sshUser, linux.Keys, vlan, ipConfig, token);
                    var network = (vlan is { } tag ? $", VLAN {tag.ToString(CultureInfo.InvariantCulture)}" : "") + (ipConfig is null ? "" : $", {ipConfig}");
                    var keys = sshUser is null ? "" : $", {linux.Keys.Count.ToString(CultureInfo.InvariantCulture)} clé(s) SSH";
                    var resources = size is null ? "" : string.Create(CultureInfo.InvariantCulture, $", taille {size.Label} ({size.Cores} vCPU, {size.MemoryMb / 1024} Go)");
                    return (await guests.ConfigureAsync(datacenter.Id, vmId, values, AuditActions.LaboConfigure,
                        $"labo {env.Name} : ciuser={sshUser ?? settings.AdminUser}, mot de passe généré{keys}{resources}, réseau={settings.Bridge ?? "template"}{network}",
                        user, token)).Upid;
                }, _ =>
                {
                    configured[index] = true;
                    return Task.CompletedTask;
                }));

            steps.Add(new JobStep(F(Messages.Labo_Step_Start, name), async token =>
            {
                Require(configured[index]);
                return (await guests.PowerAsync(datacenter.Id, Require(cloned[index]), PowerAction.Start, user, token)).Upid;
            }, _ =>
            {
                started[index] = true;
                return Task.CompletedTask;
            }));
        }

        // 2. End of the first boot (Windows, cloudbase-init): the QEMU agent responds, then a stabilization time.
        if (appSettings.GetInteger(LaboCatalog.AgentWaitMinutes) > 0)
        {
            for (var i = 0; i < count; i++)
            {
                var index = i;
                steps.Add(new JobStep(F(Messages.Labo_Step_WaitBoot, names[index]), token =>
                {
                    Require(started[index]);
                    return WaitForBootAsync(datacenter, Require(cloned[index]), names[index], user, () => withoutRam[index] = true, token);
                }));
            }
        }

        // Stabilization: the time left to Windows to finish booting; an all-Linux environment does without it.
        var stabilization = appSettings.GetInteger(LaboCatalog.StabilizationSeconds);
        var windows = specs.Any(s => !LaboRules.IsLinux(templates.FirstOrDefault(t => t.Dto.VmId == s.TemplateVmId)?.Dto.OsType));
        if (stabilization > 0 && windows)
        {
            steps.Add(new JobStep(F(Messages.Labo_Step_Stabilize, stabilization), async token =>
            {
                if (started.Any(s => s))
                    await Task.Delay(TimeSpan.FromSeconds(stabilization), time, token);
                return null;
            }));
        }

        // 3. Clean state of each VM, started: with the RAM (setting), returning to the clean state brings back Windows already booted.
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var label = settings.SnapshotWithRam ? Messages.Labo_Step_CleanRam : Messages.Labo_Step_Clean;
            steps.Add(new JobStep(F(label, names[index]), async token =>
            {
                Require(started[index]);
                return (await guests.CreateSnapshotAsync(datacenter.Id, Require(cloned[index]), new SnapshotCreateRequest
                {
                    Name = LaboRules.CleanSnapshot,
                    Description = Messages.Labo_Snapshot_CleanCreated,
                    IncludeRam = settings.SnapshotWithRam && !withoutRam[index]
                }, user, token)).Upid;
            }, _ =>
            {
                cleaned[index] = true;
                return Task.CompletedTask;
            }));
        }

        // Always started, even after a job interruption: the environment never stays "being created" without a job.
        steps.Add(new JobStep(Messages.Labo_Step_Finish, async token =>
        {
            // The clones have written their rows (or failed): their names no longer need to be reserved.
            _ReservedNames.TryRemove(env.Id, out _);
            _ReservedIps.TryRemove(env.Id, out _);
            var ok = cloned.All(c => c is not null) && configured.All(d => d) && started.All(d => d) && cleaned.All(d => d);
            var silent = names.Where((_, i) => withoutRam[i]).ToList();
            await UpdateEnvironmentAsync(env.Id, e =>
            {
                e.State = ok ? LaboState.Ready : LaboState.Failed;
                e.CleanAt = ok ? time.GetUtcNow() : null;
                e.LastError = ok ? null : Messages.Labo_Error_CreationFailed;
                e.Notice = ok && settings.SnapshotWithRam && silent.Count > 0
                    ? F(Messages.Labo_Notice_AgentSilent, ObjectList.Block(silent))
                    : null;
            }, token);
            return null;
        }) { Closing = true, Always = true });
        return steps;
    }

    private static T Require<T>(T? value) where T : struct => value ?? throw ApiException.InvalidState(Messages.Labo_Error_StepFailed);

    private static void Require(bool previous)
    {
        if (!previous)
            throw ApiException.InvalidState(Messages.Labo_Error_StepFailed);
    }

    /// <summary>
    ///     Clones a VM with a reserved number: the VM row is written before the clone (a restart in the middle of a clone leaves no orphan
    ///     VM: deletion finds it by its name); if Proxmox says the number was taken in the meantime, the clone starts again with the next one.
    /// </summary>
    private async Task<(int VmId, string? Upid)> CloneAsync(LaboEnvironmentRow env, LaboModelVm spec, int index, string name, string password,
        string? sshUser, string? node, LaboSettingsDto settings, DatacenterRecord datacenter, AppUser user, CancellationToken ct)
    {
        var attempts = (int)Math.Max(1, appSettings.GetInteger(LaboCatalog.VmIdAttempts));
        for (var attempt = 1; ; attempt++)
        {
            await _VmIdGate.WaitAsync(ct);
            try
            {
                var vmId = await NextVmIdAsync(datacenter, ct);
                await using (var db = await contexts.CreateDbContextAsync(ct))
                {
                    db.LaboVms.Add(new LaboVmRow
                    {
                        EnvironmentId = env.Id, VmId = vmId, Name = name, Role = spec.Role, TemplateVmId = spec.TemplateVmId, Index = index,
                        PasswordEncrypted = encryption.Encrypt(password), SshUser = sshUser
                    });
                    await db.SaveChangesAsync(ct);
                }

                try
                {
                    var result = await guests.CloneTemplateAsync(datacenter.Id, spec.TemplateVmId, vmId, name, settings.Pool, !settings.LinkedClone,
                        settings.Storage, node, user, ct);
                    return (vmId, result.Upid);
                }
                // No answer: the VM may be there. Its row stays, the deletion of the environment finds the VM by its name.
                catch (ApiException ex) when (SurelyNotCloned(ex))
                {
                    await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
                    await db.LaboVms.Where(v => v.EnvironmentId == env.Id && v.VmId == vmId).ExecuteDeleteAsync(CancellationToken.None);
                    if (attempt >= attempts || !ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
                        throw;
                    logger.LogWarning("Labo {Environment} : VMID {VmId} pris entre-temps, clone de {Name} relancé avec le suivant", env.Name, vmId, name);
                }
            }
            finally
            {
                _VmIdGate.Release();
            }
        }
    }

    /// <summary>Refused, by wilco or by Proxmox: nothing was started. No answer, or a proxy that lost it (502, 504, 596 to 599): it is not known.</summary>
    internal static bool SurelyNotCloned(ApiException error) =>
        error is not UnknownOutcomeException and not ProxmoxApiException { ProxmoxStatus: null or 502 or 504 or (>= 596 and <= 599) };

    /// <summary>
    ///     Waits for the end of the first boot: the QEMU agent answers "agent ping" (POST, hence through the write client; the arming is
    ///     extended during the wait). Beyond the configured timeout, the clean state will be taken without the RAM: the step says so, without
    ///     blocking the rest.
    /// </summary>
    private async Task<string?> WaitForBootAsync(DatacenterRecord datacenter, int vmId, string name, AppUser user, Action silent, CancellationToken ct)
    {
        var minutes = appSettings.GetInteger(LaboCatalog.AgentWaitMinutes);
        var poll = TimeSpan.FromSeconds(Math.Max(1, appSettings.GetInteger(LaboCatalog.AgentPollSeconds)));
        var deadline = time.GetUtcNow().AddMinutes(minutes);

        // Agent disabled in the configuration (template without the "agent" option): it will never answer, no point waiting for the timeout.
        var clone = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
        var config = GuestConfigParser.Parse(GuestType.Qemu,
            PveJson.TextMap(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"{clone.Path}/config", ct: ct)));
        if (config.Agent != true)
        {
            silent();
            throw ApiException.InvalidState(F(Messages.Labo_Step_AgentDisabled, name));
        }

        var answered = await PollUntilAsync(async token =>
        {
            // No "KeepArmed": the step writes under the authorization kept by the job; the person's arming expires at its time.
            try
            {
                var context = await inventory.FindGuestAsync(datacenter.Id, vmId, token);
                await clients.CreateWriter(datacenter, user).PostAsync($"{context.Path}/agent/ping", null, token);
                return true;
            }
            catch (ApiException ex) when (ex.Code != ApiErrorCodes.DatacenterLocked)
            {
                // Windows still booting ("QEMU guest agent is not running"): try again.
                logger.LogDebug("Labo : agent QEMU de {Vm} pas encore joignable : {Message}", name, ex.Message);
                return false;
            }
        }, deadline, poll, time, ct);
        if (answered)
            return null;

        silent();
        throw ApiException.InvalidState(F(Messages.Labo_Step_AgentTimeout, name, minutes));
    }

    /// <summary>
    ///     Repeats <paramref name="attempt" /> every <paramref name="poll" /> until it succeeds (true) or
    ///     <paramref name="deadline" /> has passed (false); a last attempt is always made at the deadline.
    /// </summary>
    internal static async Task<bool> PollUntilAsync(Func<CancellationToken, Task<bool>> attempt, DateTimeOffset deadline, TimeSpan poll, TimeProvider time,
        CancellationToken ct)
    {
        while (true)
        {
            if (await attempt(ct))
                return true;
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(poll, time, ct);
        }
    }

    /// <summary>
    ///     Configuration keys of a clone: cloud-init (account, password, fixed IP or DHCP; SSH keys for a Linux VM), size of a single
    ///     VM, tags, lab network and VLAN (<paramref name="vlan" />).
    /// </summary>
    private async Task<Dictionary<string, string?>> CloneConfigurationAsync(DatacenterRecord datacenter, int vmId, LaboEnvironmentRow env,
        LaboSettingsDto settings, string password, LaboSizeDto? size, string? sshUser, IReadOnlyList<string> keys, int? vlan, string? ipConfig,
        CancellationToken ct)
    {
        var values = new Dictionary<string, string?>
        {
            ["ciuser"] = sshUser ?? settings.AdminUser,
            ["cipassword"] = password,
            ["ipconfig0"] = ipConfig ?? "ip=dhcp",
            ["onboot"] = "0",
            ["tags"] = $"{LaboRules.Tag};{TagSlug(env.OwnerName)}",
            ["description"] = string.Create(CultureInfo.InvariantCulture,
                $"Labo {AppIdentity.Name} — environnement « {env.Name} » de {env.OwnerName}, {env.ModelName}. {LaboLifetime.NoteDates(env.ExpiresAt, settings.GraceDays)}")
        };
        if (sshUser is not null && keys.Count > 0)
            values["sshkeys"] = CloudInitRules.EncodeKeys(keys);
        if (size is not null)
        {
            values["cores"] = size.Cores.ToString(CultureInfo.InvariantCulture);
            values["memory"] = size.MemoryMb.ToString(CultureInfo.InvariantCulture);
        }

        // Lab network: that of the template adjusted (bridge, VLAN); a template without a network card (cloud-init template prepared by the
        // application) receives one, on the lab bridge.
        var context = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
        var raw = PveJson.TextMap(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        if (!raw.TryGetValue("net0", out var net0))
            values["net0"] = GuestConfigEdit.WithBridgeAndVlan("virtio", settings.Bridge ?? "vmbr0", vlan);
        else if (settings.Bridge is not null || vlan is not null)
        {
            var current = GuestConfigParser.ParseNetwork(GuestType.Qemu, "net0", net0);
            values["net0"] = GuestConfigEdit.WithBridgeAndVlan(net0, settings.Bridge ?? current.Bridge ?? "vmbr0", vlan ?? current.VlanTag);
        }

        return values;
    }

    private Task<int> NextVmIdAsync(DatacenterRecord datacenter, CancellationToken ct) => VmIds.NextAsync(clients.CreateReader(datacenter), ct);
}
