using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     What is needed to restore through a temporary PBS storage without a key: source storage (its configuration without password,
///     which Proxmox never returns), node, name of the temporary storage, and the token that wilco holds for this PBS server. The secret never
///     leaves
///     this object except to POST /storage (ToString overridden).
/// </summary>
internal sealed class PbsKeylessPlan(IReadOnlyDictionary<string, string?> source, string storage, string node, string label, string tokenId, string secret)
{
    public IReadOnlyDictionary<string, string?> Source { get; } = source;
    public string Storage { get; } = storage;
    public string Node { get; } = node;
    public string Label { get; } = label;
    public string TokenId { get; } = tokenId;
    public string Secret { get; } = secret;

    /// <summary>Storage set by this restore: only this one is removed at the end (never that of another).</summary>
    public bool Created { get; set; }

    /// <summary>POST cut (network, cancellation): Proxmox may have set the storage; the removal first checks that it exists.</summary>
    public bool MaybeCreated { get; set; }

    public override string ToString() => $"{nameof(PbsKeylessPlan)} {{ Storage = {Storage}, Node = {Node}, TokenId = {TokenId}, Secret = *** }}";
}

/// <summary>
///     Restore of a plaintext backup from a PBS storage that has a key: Proxmox refuses ("manifest has no
///     signature, but an encryption key is set"). Reading of the storage key, datastore read right by wilco's PBS token,
///     job steps: temporary storage without a key set (veto, audited), then always removed (closing step, even on failure). A temporary
///     storage left over from an interrupted restore (API stopped) is removed at the next start, or at the next keyless restore on this datacenter, if it
///     does not belong to this API and no restore of its number is running; on a production, nobody has armed after a restart: Health shows it, with "Remove".
/// </summary>
internal sealed class PbsKeylessRestore(IProxmoxClientFactory clients, IAuditService audit, ILogger<PbsKeylessRestore> logger)
{
    /// <summary>Temporary storages set by this API and not yet removed: never removed by the cleanup.</summary>
    private readonly ConcurrentDictionary<(string DatacenterId, string Storage), byte> _Live = new();

    /// <summary>
    ///     Configuration of a storage (GET /storage/{id}, values as text; Proxmox never puts the password in it); null if unreadable:
    ///     the restore behaves as before.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string?>?> StorageConfigAsync(DatacenterRecord datacenter, string storage, CancellationToken ct)
    {
        try
        {
            var config = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"storage/{Uri.EscapeDataString(storage)}", ct: ct);
            if (config.ValueKind != JsonValueKind.Object)
                return null;
            return config.EnumerateObject().ToDictionary(p => p.Name,
                p => p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number => p.Value.GetRawText(),
                    _ => null
                }, StringComparer.Ordinal);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Configuration du stockage {Storage} de {Datacenter} illisible : {Message}", storage, datacenter.Name, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Why the keyless path is not possible: wilco's token for this PBS server has no secret, or no Datastore.Read on
    ///     this datastore (and this namespace), or its rights are unreadable; the text then describes the manual path. Null: possible.
    /// </summary>
    public async Task<string?> RefusalAsync(DatacenterRecord server, string store, string? ns, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(server.TokenId) || string.IsNullOrEmpty(server.TokenSecret))
            return $"{F(Messages.Error_Proxmox_NoSecret, server.Name)} {Messages.PbsRestore_KeylessManual}";
        var path = PbsPrivileges.DatastorePath(store) + (string.IsNullOrEmpty(ns) ? "" : "/" + ns);
        try
        {
            return (await TokenPrivileges.ReadAsync(clients.CreateOwnTokenReader(server), path, ct)).Contains("Datastore.Read") ? null : Messages.PbsRestore_KeylessManual;
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Droits du jeton de {Server} sur {Path} illisibles : {Message}", server.Name, path, ex.Message);
            return Messages.PbsRestore_KeylessManual;
        }
    }

    /// <summary>
    ///     "Temporary storage without a key" step: cleanup of leftovers, then POST /storage (veto, audited success and failure); precondition.
    /// </summary>
    public JobStep CreateStep(DatacenterRecord datacenter, AppUser user, PbsKeylessPlan plan) =>
        new(F(Messages.PbsRestore_KeylessCreateStep, plan.Storage), async (context, ct) =>
        {
            await SweepAsync(datacenter, user, ct, plan.Storage);
            var detail = Audit(datacenter, plan);
            // Already marked by another restore to the same number: its mark is not ours to take away.
            var own = _Live.TryAdd((datacenter.Id, plan.Storage), 0);
            try
            {
                await clients.CreateWriter(datacenter, user).PostAsync("storage",
                    PbsRestoreRules.TempStorageForm(plan.Source, plan.Storage, plan.Node, plan.TokenId, plan.Secret), ct);
                plan.Created = true;
            }
            catch (ApiException ex)
            {
                // Unreachable, timeout or gateway (504): Proxmox may have set the storage; the removal step looks for it. A clear refusal
                // from Proxmox (4xx) has set nothing.
                if (ex is not ProxmoxApiException { ProxmoxStatus: >= 400 and < 500 })
                    plan.MaybeCreated = true;
                if (own)
                    _Live.TryRemove((datacenter.Id, plan.Storage), out _);
                var reason = Scrub(ex.Message, plan.Secret);
                await audit.LogAsync(user, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, detail.Failed(reason));
                throw ApiException.InvalidState(reason);
            }
            catch
            {
                // Cut or network: Proxmox may have set the storage; the removal step looks for it and removes it if it is there.
                plan.MaybeCreated = true;
                if (own)
                    _Live.TryRemove((datacenter.Id, plan.Storage), out _);
                throw;
            }

            await audit.LogAsync(user, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, detail);
            await context.ReportAsync(F(Messages.PbsRestore_KeylessCreated, plan.Storage, plan.Node));
            return null;
        }) { Guard = true };

    /// <summary>
    ///     Closing step "Removal of the temporary storage": always attempted (failure, interruption), only the storage set by THIS restore.
    /// </summary>
    public JobStep RemoveStep(DatacenterRecord datacenter, AppUser user, PbsKeylessPlan plan) =>
        new(F(Messages.PbsRestore_KeylessRemoveStep, plan.Storage), async (context, unused) =>
        {
            // Maybe set: removed if it exists and no other restore has taken it over in the meantime.
            if (!plan.Created && !(plan.MaybeCreated && !_Live.ContainsKey((datacenter.Id, plan.Storage)) && await ExistsAsync(datacenter, plan.Storage)))
                return null;
            try
            {
                // Own token: a closing step does not let itself be cut before having removed the storage.
                await RemoveAsync(datacenter, user, plan.Storage, Audit(datacenter, plan), CancellationToken.None);
                plan.Created = false;
            }
            finally
            {
                // Removed or not: it is no longer "in progress"; a failed removal is retried by the cleanup of the next restore.
                _Live.TryRemove((datacenter.Id, plan.Storage), out _);
            }

            await context.ReportAsync(F(Messages.PbsRestore_KeylessRemoved, plan.Storage));
            return null;
        }) { Closing = true, Always = true };

    /// <summary>The job, cut by a restart of the API, was to put a temporary storage: it may still be declared in Proxmox, with its secret.</summary>
    public static bool MayHaveLeft(JobDto job) => job.Steps.Any(s => s.Label.Contains(PbsRestoreRules.TempStoragePrefix, StringComparison.Ordinal));

    /// <summary>Cleanup after a restart, in the name of who launched the interrupted restore (<see cref="SweepAsync" />).</summary>
    public Task SweepLeftAsync(DatacenterRecord datacenter, JobDto job, CancellationToken ct) =>
        SweepAsync(datacenter, new AppUser(job.RequestedById ?? AppUser.System.Id, job.RequestedBy, [], null, job.CorrelationId), ct);

    /// <summary>
    ///     Cleanup: each "wilco-tmp-N" storage of the datacenter that does not belong to this API and for which no restore of number N is running
    ///     (a restore launched before an API stop continues in Proxmox) is removed, audited. A refused reading: nothing removed. On a production, only the one
    ///     whose name the restore needs (<paramref name="needed" />): the others wait for "Remove" in Health.
    /// </summary>
    private async Task SweepAsync(DatacenterRecord datacenter, AppUser user, CancellationToken ct, string? needed = null)
    {
        var all = datacenter.Protection != DatacenterProtection.Production;
        if (!all && needed is null)
            return;
        try
        {
            foreach (var storage in (await LeftoversAsync(datacenter, ct)).Where(s => all || s == needed))
                await RemoveLeftAsync(datacenter, user, storage, ct);
        }
        catch (ApiException ex)
        {
            // The cleanup never blocks the restore: the rest will be removed next time.
            logger.LogInformation("Ménage des stockages temporaires de {Datacenter} non fait : {Message}", datacenter.Name, ex.Message);
        }
    }

    /// <summary>Temporary storages that no restore uses any more: neither one of this API, nor one still running in Proxmox. A refused reading is thrown.</summary>
    public async Task<IReadOnlyList<string>> LeftoversAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var storages = await reader.GetAsync<JsonElement>("storage", new Dictionary<string, string?> { ["type"] = "pbs" }, ct);
        var leftovers = storages.ValueKind != JsonValueKind.Array ? []
            : storages.EnumerateArray().Select(s => s.TryGetProperty("storage", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null)
                .Where(id => PbsRestoreRules.TempStorageVmId(id) is not null && !_Live.ContainsKey((datacenter.Id, id!))).Select(id => id!).ToList();
        if (leftovers.Count == 0)
            return [];
        var tasks = await reader.GetAsync<JsonElement>("cluster/tasks", ct: ct);
        var running = tasks.ValueKind != JsonValueKind.Array ? []
            : tasks.EnumerateArray().Where(t => !t.TryGetProperty("endtime", out var end) || end.ValueKind is JsonValueKind.Null)
                .Where(t => t.TryGetProperty("type", out var type) && type.GetString() is "qmrestore" or "vzrestore")
                .Select(t => t.TryGetProperty("id", out var id) ? id.ToString() : "").ToHashSet(StringComparer.Ordinal);
        return [.. leftovers.Where(s => !running.Contains(PbsRestoreRules.TempStorageVmId(s)!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
    }

    /// <summary>Removes one of <see cref="LeftoversAsync" />; returns its operation number.</summary>
    public Task<string?> RemoveLeftAsync(DatacenterRecord datacenter, AppUser user, string storage, CancellationToken ct) =>
        RemoveAsync(datacenter, user, storage, new AuditContext
        {
            Datacenter = datacenter, EntityName = storage, Detail = AuditDetail.Of(nameof(Messages.PbsRestore_KeylessLeftover), storage)
        }, ct);

    /// <summary>
    ///     The storage is declared in Proxmox. Read in the list: the answer for one storage is the same error when it is absent and when it cannot be read.
    ///     A list that cannot be read is not an absence: thrown, with the name of the storage that may have stayed.
    /// </summary>
    private async Task<bool> ExistsAsync(DatacenterRecord datacenter, string storage)
    {
        try
        {
            // Own token: read from a closing step, which does not let itself be cut.
            var storages = await clients.CreateReader(datacenter)
                .GetAsync<JsonElement>("storage", new Dictionary<string, string?> { ["type"] = "pbs" }, CancellationToken.None);
            if (storages.ValueKind == JsonValueKind.Array)
                return storages.EnumerateArray().Any(s => s.TryGetProperty("storage", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == storage);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or JsonException or OperationCanceledException)
        {
            logger.LogWarning(ex, "Stockage temporaire {Storage} de {Datacenter} : présence illisible", storage, datacenter.Name);
        }

        throw ApiException.InvalidState(F(Messages.PbsRestore_KeylessUnknown, storage));
    }

    /// <summary>DELETE /storage/{id} (veto), audited success and failure; a failure goes up.</summary>
    private async Task<string?> RemoveAsync(DatacenterRecord datacenter, AppUser user, string storage, AuditContext detail, CancellationToken ct)
    {
        try
        {
            await clients.CreateWriter(datacenter, user).DeleteAsync($"storage/{Uri.EscapeDataString(storage)}", ct: ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.StorageRemove, AuditEntityTypes.Datacenter, datacenter.Id, detail.Failed(ex.Message));
            throw;
        }

        return await audit.LogAsync(user, AuditActions.StorageRemove, AuditEntityTypes.Datacenter, datacenter.Id, detail);
    }

    private static AuditContext Audit(DatacenterRecord datacenter, PbsKeylessPlan plan) => new()
    {
        Datacenter = datacenter, EntityName = plan.Storage,
        Detail = AuditDetail.Of(nameof(Messages.PbsRestore_KeylessAudit), plan.Storage, plan.Label, plan.Source.GetValueOrDefault("datastore") ?? "")
    };

    /// <summary>The secret removed from an error message (Proxmox does not return it, but nothing guarantees it).</summary>
    internal static string Scrub(string message, string secret) =>
        string.IsNullOrEmpty(secret) ? message : message.Replace(secret, "***", StringComparison.Ordinal);
}
