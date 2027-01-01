using System.Globalization;
using System.Text.Json;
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
using Wilco.Api.LinkedModules;

namespace Wilco.Api.Services;

/// <summary>Gatus probes: kept in the database, written to wilco.yaml (or returned as text to copy), each change audited.</summary>
public interface ISondesService
{
    Task<IReadOnlyList<ProbeDto>> ListAsync(string? clientCode, CancellationToken ct);
    Task<ProbeDto> AddAsync(ProbeRequest request, AppUser user, CancellationToken ct);
    Task<ProbeDto> UpdateAsync(int id, ProbeRequest request, AppUser user, CancellationToken ct);
    Task DeleteAsync(int id, AppUser user, CancellationToken ct);

    /// <summary>Pauses or resumes a probe (9977 / 9978); wilco.yaml is rewritten.</summary>
    Task<ProbeDto> SetPausedAsync(int id, bool paused, AppUser user, CancellationToken ct);

    /// <summary>Pauses or resumes all probes of a VM; returns those that changed.</summary>
    Task<IReadOnlyList<ProbeDto>> SetVmPausedAsync(string datacenterId, int vmId, bool paused, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<ProbeClientAlerts>> GetAlertsAsync(CancellationToken ct);
    Task<ProbeClientAlerts> SetAlertsAsync(ProbeClientAlerts alerts, AppUser user, CancellationToken ct);

    /// <summary>The generated wilco.yaml (without writing it): text to copy if no location is set.</summary>
    Task<GatusConfigDto> GetConfigAsync(CancellationToken ct);

    /// <summary>Writes wilco.yaml on the set Docker host (without arming: the target is visible), audited; without a location: 409.</summary>
    Task<GatusConfigDto> WriteConfigAsync(AppUser user, CancellationToken ct);

    /// <summary>Uptime Kuma probes, ready or left aside (nothing is modified).</summary>
    Task<ProbeMigrationPreview> PreviewMigrationAsync(CancellationToken ct);

    /// <summary>Writes the chosen probes to Gatus (9976); Uptime Kuma is not modified. Returns the number of probes added.</summary>
    Task<int> MigrateAsync(ProbeMigrationRequest request, AppUser user, CancellationToken ct);
}

internal sealed class SondesService(IDbContextFactory<WilcoDbContext> contexts, IIntegrationStore integrations, IDockerService docker, IAuditService audit,
    IUptimeKumaClient kuma, ILogger<SondesService> logger)
    : ISondesService
{
    public async Task<IReadOnlyList<ProbeDto>> ListAsync(string? clientCode, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Probes.AsNoTracking().Where(p => clientCode == null || p.ClientCode == clientCode).OrderBy(p => p.ClientCode).ThenBy(p => p.Name).ToListAsync(ct);
        return [.. rows.Select(ToDto)];
    }

    public async Task<ProbeDto> AddAsync(ProbeRequest request, AppUser user, CancellationToken ct)
    {
        Validate(request);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = new ProbeRow { ClientCode = request.ClientCode, Name = request.Name, Type = request.Type.ToString(), Target = request.Target };
        Fill(row, request);
        await EnsureFreeAsync(db, row, ct);
        db.Probes.Add(row);
        await db.SaveChangesAsync(ct);
        await LogAsync(user, AuditActions.Create, row, nameof(Messages.Probe_Audit_Added));
        await AutoWriteAsync(user, ct);
        return ToDto(row);
    }

    public async Task<ProbeDto> UpdateAsync(int id, ProbeRequest request, AppUser user, CancellationToken ct)
    {
        Validate(request);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Probes.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Probe_NotFound);
        Fill(row, request);
        await EnsureFreeAsync(db, row, ct);
        await db.SaveChangesAsync(ct);
        await LogAsync(user, AuditActions.Update, row, nameof(Messages.Probe_Audit_Changed));
        await AutoWriteAsync(user, ct);
        return ToDto(row);
    }

    public async Task<ProbeDto> SetPausedAsync(int id, bool paused, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Probes.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Probe_NotFound);
        if (row.Paused != paused)
        {
            row.Paused = paused;
            await db.SaveChangesAsync(ct);
            await LogPauseAsync(user, row, paused);
            await AutoWriteAsync(user, ct);
        }

        return ToDto(row);
    }

    public async Task<IReadOnlyList<ProbeDto>> SetVmPausedAsync(string datacenterId, int vmId, bool paused, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Probes.Where(p => p.DatacenterId == datacenterId && p.VmId == vmId && p.Paused != paused).ToListAsync(ct);
        if (rows.Count == 0)
            return [];
        foreach (var row in rows)
            row.Paused = paused;
        await db.SaveChangesAsync(ct);
        foreach (var row in rows)
            await LogPauseAsync(user, row, paused);
        await AutoWriteAsync(user, ct);
        return [.. rows.Select(ToDto)];
    }

    private Task LogPauseAsync(AppUser user, ProbeRow row, bool paused) =>
        audit.LogAsync(user, AuditActions.Update, AuditEntityTypes.Probe, row.Id.ToString(CultureInfo.InvariantCulture),
            new AuditContext
            {
                EntityName = row.Name, Success = true, Code = new OperationCode(OperationObjects.Probe, paused ? ProbeCodes.Pause : ProbeCodes.Resume),
                Detail = AuditDetail.Of(paused ? nameof(Messages.Probe_Audit_Paused) : nameof(Messages.Probe_Audit_Resumed), row.Name, row.Type, row.ClientCode)
            });

    public async Task DeleteAsync(int id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Probes.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Probe_NotFound);
        // Trash: the probe goes there; restored, it comes back paused.
        TrashBin.Add(db, TrashKinds.Probe, row.Name, row, user, TimeProvider.System.GetUtcNow(), row.DatacenterId, row.ClientCode);
        db.Probes.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Probe, id.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = row.Name, Success = true, Detail = AuditDetail.Of(nameof(Messages.Probe_Audit_Removed), row.Name, row.ClientCode) });
        await AutoWriteAsync(user, ct);
    }

    public async Task<IReadOnlyList<ProbeClientAlerts>> GetAlertsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return [.. (await db.ProbeClientAlerts.AsNoTracking().OrderBy(a => a.ClientCode).ToListAsync(ct))
            .Select(a => new ProbeClientAlerts { ClientCode = a.ClientCode, Teams = a.Teams, EmailTo = a.EmailTo, Webhook = a.Webhook })];
    }

    public async Task<ProbeClientAlerts> SetAlertsAsync(ProbeClientAlerts alerts, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        if (ProbeValidator.Alerts(alerts) is { } invalid)
            throw ApiException.Validation(invalid);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ProbeClientAlerts.FirstOrDefaultAsync(a => a.ClientCode == alerts.ClientCode, ct);
        if (row is null)
            db.ProbeClientAlerts.Add(row = new ProbeClientAlertRow { ClientCode = alerts.ClientCode });
        (row.Teams, row.EmailTo, row.Webhook) = (alerts.Teams, TextRules.NullIfBlank(alerts.EmailTo), alerts.Webhook);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.Update, AuditEntityTypes.Probe, alerts.ClientCode,
            new AuditContext { EntityName = alerts.ClientCode, Success = true, Detail = AuditDetail.Of(nameof(Messages.Probe_Audit_Alerts), alerts.ClientCode) });
        await AutoWriteAsync(user, ct);
        return alerts with { EmailTo = row.EmailTo };
    }

    public async Task<GatusConfigDto> GetConfigAsync(CancellationToken ct)
    {
        var (probes, alerts, gatus) = (await ListAsync(null, ct), await GetAlertsAsync(ct), await integrations.GetAsync(IntegrationType.Gatus, ct));
        var yaml = GatusConfigRules.Generate(probes, alerts);
        var o = gatus.Options;
        return new GatusConfigDto
        {
            Yaml = yaml, Variables = GatusConfigRules.Variables(probes, alerts), CanWrite = gatus.Enabled && IntegrationValidator.GatusLocation(o) is null && o.GatusVmId is not null,
            Path = o.GatusConfigPath, Sha256 = Hash(yaml)
        };
    }

    /// <summary>Generation and writing of wilco.yaml one at a time: the last write always carries the most recent state of the database.</summary>
    private static readonly SemaphoreSlim _Write = new(1, 1);

    public async Task<GatusConfigDto> WriteConfigAsync(AppUser user, CancellationToken ct)
    {
        await _Write.WaitAsync(ct);
        try
        {
            return await WriteConfigLockedAsync(user, ct);
        }
        finally
        {
            _Write.Release();
        }
    }

    private async Task<GatusConfigDto> WriteConfigLockedAsync(AppUser user, CancellationToken ct)
    {
        var config = await GetConfigAsync(ct);
        var o = (await integrations.GetAsync(IntegrationType.Gatus, ct)).Options;
        if (!config.CanWrite || o.GatusVmId is not { } vmId || o.GatusDatacenterId is not { } datacenterId || o.GatusConfigPath is not { } path)
            throw ApiException.InvalidState(Messages.Error_Gatus_NoLocation);
        var count = (await ListAsync(null, ct)).Count;
        string? failure = null;
        var isTried = true;
        try
        {
            await docker.WriteHostFileAsync(datacenterId, vmId, path, config.Yaml, user, ct);
        }
        catch (Exception ex)
        {
            // Any error (SSH cut, request cancelled…): never audited as a success.
            failure = ex.Message;
            isTried = !ModuleOrders.IsToSign(ex);
            throw;
        }
        finally
        {
            // Success as well as failure audited; never the text of the file, only its fingerprint. Waiting for its signature: nothing was tried.
            if (isTried)
                await audit.LogAsync(user, AuditActions.GatusConfigWrite, AuditEntityTypes.Integration, nameof(IntegrationType.Gatus),
                new AuditContext
                {
                    EntityName = path, Success = failure is null,
                    Detail = AuditDetail.Of(nameof(Messages.Gatus_Audit_ConfigWritten), count.ToString(CultureInfo.InvariantCulture), path, config.Sha256[..12])
                             + (failure is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + failure)
                });
        }

        return config;
    }

    /// <summary>
    ///     PO rule: wilco writes wilco.yaml itself after each change when the location is set. A failure (unreachable host)
    ///     does not undo the change: it is audited by the write, and the page offers "Write" or the YAML to copy.
    /// </summary>
    private async Task AutoWriteAsync(AppUser user, CancellationToken ct)
    {
        if (!(await GetConfigAsync(ct)).CanWrite)
            return;
        try
        {
            await WriteConfigAsync(user, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Audited by WriteConfigAsync; the saved change stays (never a 500 error for the caller).
            logger.LogWarning("wilco.yaml non écrit après un changement de sonde : {Message}", ex.Message);
        }
    }

    public async Task<ProbeMigrationPreview> PreviewMigrationAsync(CancellationToken ct)
    {
        var monitors = await kuma.IsConfiguredAsync(ct) ? await kuma.GetMonitorsAsync(ct) : [];
        var config = await GetConfigAsync(ct);
        return new ProbeMigrationPreview { Items = [.. monitors.Select(ProbeMigrationRules.Map)], CanWrite = config.CanWrite, Path = config.Path };
    }

    public async Task<int> MigrateAsync(ProbeMigrationRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = (await PreviewMigrationAsync(ct)).Items.Where(i => i.Ready).ToDictionary(i => i.MonitorId);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var added = 0;
        var known = (await db.Probes.AsNoTracking().Select(p => new { p.ClientCode, p.Name }).ToListAsync(ct)).ConvertAll(p => (p.ClientCode, p.Name));
        foreach (var choice in request.Items)
        {
            if (!items.TryGetValue(choice.MonitorId, out var item))
                continue;
            var probe = new ProbeRequest { ClientCode = choice.ClientCode, Name = item.Name, Type = item.Type, Target = item.Target };
            Validate(probe);
            var row = new ProbeRow { ClientCode = "", Name = "", Type = "", Target = "" };
            Fill(row, probe);
            // The probes added in this request are not in the database yet: their pairs are kept, and the Gatus key decides the duplicate.
            if (GatusConfigRules.KeyTaken(known, row.ClientCode, row.Name))
                continue;
            known.Add((row.ClientCode, row.Name));
            db.Probes.Add(row);
            added++;
        }

        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.ProbeMigrate, AuditEntityTypes.Probe, "migration",
            new AuditContext { EntityName = "Uptime Kuma", Success = true, Detail = AuditDetail.Of(nameof(Messages.Probe_Audit_Migrated), added.ToString(CultureInfo.InvariantCulture)) });
        await AutoWriteAsync(user, ct);
        return added;
    }

    private static string Hash(string text) => TextRules.Sha256Hex(text);

    private static void Validate(ProbeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ProbeValidator.Probe(request) is { } invalid)
            throw ApiException.Validation(invalid);
    }

    private static void Fill(ProbeRow row, ProbeRequest r)
    {
        row.ClientCode = r.ClientCode.Trim();
        row.DatacenterId = TextRules.NullIfBlank(r.DatacenterId);
        row.VmId = r.VmId;
        row.Name = r.Name.Trim();
        row.Type = r.Type.ToString();
        row.Target = r.Target.Trim();
        row.Conditions = JsonSerializer.Serialize(r.Conditions.Select(c => c.Trim()).Where(c => c.Length > 0));
        row.IntervalSeconds = r.IntervalSeconds;
        row.AlertAfterFailures = r.AlertAfterFailures;
        row.Options = JsonSerializer.Serialize(r.Options);
    }

    private static async Task EnsureFreeAsync(WilcoDbContext db, ProbeRow row, CancellationToken ct)
    {
        // Gatus keeps "group_name" with "/ _ space , . # + &" changed to "-": "Site web" and "Site-web" (or "acme-sa" and "acme_sa") clash.
        var others = (await db.Probes.AsNoTracking().Where(p => p.Id != row.Id).Select(p => new { p.ClientCode, p.Name }).ToListAsync(ct))
            .ConvertAll(p => (p.ClientCode, p.Name));
        if (GatusConfigRules.KeyTaken(others, row.ClientCode, row.Name))
            throw ApiException.Conflict(Messages.Validation_Probe_Name);
    }

    private Task LogAsync(AppUser user, string action, ProbeRow row, string message) =>
        audit.LogAsync(user, action, AuditEntityTypes.Probe, row.Id.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = row.Name, Success = true, Detail = AuditDetail.Of(message, row.Name, row.Type, row.ClientCode) });

    private static ProbeDto ToDto(ProbeRow row) => new()
    {
        Id = row.Id, ClientCode = row.ClientCode, DatacenterId = row.DatacenterId, VmId = row.VmId, Name = row.Name,
        Type = Enum.TryParse<ProbeType>(row.Type, out var type) ? type : ProbeType.Http, Target = row.Target,
        Conditions = JsonSerializer.Deserialize<string[]>(row.Conditions) ?? [], IntervalSeconds = row.IntervalSeconds,
        AlertAfterFailures = row.AlertAfterFailures, Options = JsonSerializer.Deserialize<ProbeOptions>(row.Options) ?? new ProbeOptions(), Paused = row.Paused
    };
}
