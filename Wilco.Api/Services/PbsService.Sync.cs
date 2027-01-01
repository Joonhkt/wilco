using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Sync between two PBS known to wilco: wilco itself sets, on the
///     source, the read account and its token (role <see cref="PbsSyncPairRules.ReaderRole" /> on the datastore read), then on the target the
///     remote (address and pinned fingerprint of the source) and the job. The token secret goes from the source's response to the target's
///     remote, in memory: never returned, logged, audited or kept (a vanished remote causes the token to be replaced). Both PBS armed; every
///     write through their writer client (veto); each action audited on the PBS where it is done.
/// </summary>
internal sealed partial class PbsService
{
    public async Task<OperationResult> CreateSyncPairAsync(string serverId, PbsSyncPairRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var here = await GetServerAsync(serverId, ct);
        var other = await repository.GetAsync(request.OtherServerId, ct) ?? throw ApiException.Validation(Messages.PbsSync_OtherNotPbs);
        var (source, target) = PbsSyncPairRules.Ends(here, other, request.Direction);
        var entity = request.JobId;

        var sourcePlace = await modules.PlaceToChangeAsync(user, source, ct);
        // Writing directly on one of them would go round its module.
        if (sourcePlace is null != await modules.PlaceToChangeAsync(user, target, ct) is null)
            throw await RefuseConfigAsync(user, AuditActions.PbsSyncPair, target, entity, ApiException.InvalidState(Messages.PbsSync_OneModule), ct);

        // Both PBS armed before any write: otherwise an account would be created on the source with no remote on the target.
        if (sourcePlace is null && new[] { source, target }.FirstOrDefault(s => !arming.IsArmed(user.ArmingId, s)) is { } unarmed)
            throw await RefuseConfigAsync(user, AuditActions.PbsSyncPair, target, entity,
                ApiException.InvalidState(F(Messages.PbsSync_NotArmed, unarmed.Name)), ct);

        var sourceReader = clients.CreateReader(source);
        var targetConfig = await ReadConfigAsync(target, ct);
        if ((targetConfig.JobsError ?? targetConfig.RemotesError) is { } unreadable)
            throw await RefuseConfigAsync(user, AuditActions.PbsSyncPair, target, entity, ApiException.InvalidState(Unreadable(unreadable)), ct);
        var targetStores = targetConfig.DatastoresError is null
            ? targetConfig.Datastores.Select(d => d.Name).ToList()
            : [.. await VisibleStoresAsync(clients.CreateReader(target), ct)];
        IReadOnlyCollection<string> sourceStores;
        // The module judges the rights of its own tokens, and finds the account again.
        bool userExists = true, tokenExists = true;
        IReadOnlyList<string> missing = [];
        try
        {
            sourceStores = await VisibleStoresAsync(sourceReader, ct);
            if (sourcePlace is null)
            {
                // The rights of the client that writes below.
                var accounts = clients.CreateOwnTokenReader(source);
                var sourceRights = await TokenPrivileges.ReadManyAsync(accounts, PbsSyncPairRules.SourcePaths, ct);
                var targetRights = await TokenPrivileges.ReadManyAsync(clients.CreateOwnTokenReader(target), PbsSyncPairRules.TargetPaths, ct);
                missing = PbsSyncPairRules.MissingRights(source.Name, p => sourceRights[p], target.Name, p => targetRights[p]);
                // Accounts then tokens of the read account (reads allowed by the veto: "access/users" without parameter, then its tokens).
                var users = await accounts.GetAsync<List<PbsAccessUserItem>>("access/users", ct: ct);
                userExists = users.Any(u => u.Userid == PbsSyncPairRules.SyncUser);
                var wanted = PbsSyncPairRules.TokenName(Endpoint(target));
                tokenExists = userExists && (await accounts.GetAsync<List<PbsAccessTokenItem>>(
                        $"access/users/{Uri.EscapeDataString(PbsSyncPairRules.SyncUser)}/token", ct: ct))
                    .Any(t => t.Tokenid == wanted || t.Tokenid == PbsSyncPairRules.TokenId(wanted));
            }
        }
        catch (ApiException ex)
        {
            throw await RefuseConfigAsync(user, AuditActions.PbsSyncPair, target, entity, ApiException.InvalidState(Unreadable(ex.Message)), ct);
        }

        var sourceEnd = Endpoint(source);
        var targetEnd = Endpoint(target);
        if (missing.Count > 0)
            throw await RefuseConfigAsync(user, AuditActions.PbsSyncPair, target, entity,
                ApiException.InvalidState(F(Messages.PbsSync_Rights, string.Join(", ", missing))), ct);
        // Addresses of all known PBS: a remote with wilco's token towards another address belongs to another source, otherwise it is refused.
        var known = (await repository.GetAllAsync(ct)).Select(s => (Server: s, End: PbsContentRules.ApiEndpoint(s.ApiUrl))).Where(k => k.End is not null)
            .Select(k => new PbsSyncEndpoint(k.Server.Id, k.Server.Name, k.End!.Value.Host, k.End.Value.Port, null)).ToList();
        // A wilco remote that targets a known PBS by its IP (or by another name): compared on the resolved addresses.
        IReadOnlyList<PbsSyncEndpoint> knownAll = known;
        if (targetConfig.Remotes.Any(r => r.AuthId?.StartsWith(PbsSyncPairRules.SyncUser + "!", StringComparison.Ordinal) == true))
        {
            var resolved = new Dictionary<string, IReadOnlyCollection<System.Net.IPAddress>>(StringComparer.OrdinalIgnoreCase);
            foreach (var host in known.Select(k => k.Host).Concat(targetConfig.Remotes.Select(r => r.Host)).Distinct(StringComparer.OrdinalIgnoreCase))
                resolved[host] = await AddressesAsync(host, ct);
            knownAll = PbsSyncPairRules.WithAliases(known, targetConfig.Remotes, host => resolved.GetValueOrDefault(host) ?? []);
        }

        if (PbsSyncPairRules.Refusal(sourceEnd, targetEnd, request, [.. sourceStores], targetStores, targetConfig.Remotes, targetConfig.Jobs, knownAll) is { } refusal)
            throw await RefuseConfigAsync(user, AuditActions.PbsSyncPair, target, entity, ApiException.Validation(refusal), ct);

        var plan = PbsSyncPairRules.Plan(sourceEnd, targetEnd, request, targetConfig.Remotes, userExists, tokenExists);
        var comment = F(Messages.PbsSync_Comment, source.Name, target.Name);
        var userPath = $"access/users/{Uri.EscapeDataString(PbsSyncPairRules.SyncUser)}";
        var tokenPath = $"{userPath}/token/{Uri.EscapeDataString(plan.TokenName)}";

        var job = plan.Job;
        var form = PbsConfigRules.JobForm(job, null);
        var jobDetails = $"sync/{job.Id} ; créé ; {source.Name}/{request.SourceStore} → {target.Name}/{request.TargetStore} ; " +
                         string.Join(", ", form.Where(f => f.Key != "id").Select(f => $"{f.Key}={f.Value}"));
        // One order for the module: the account, its token and its right on the source, then the remote and the job.
        var pair = sourcePlace is null ? null : new PbsOrder.Asked("sync.pair", new Dictionary<string, object?>
        {
            ["source"] = sourcePlace, ["id"] = job.Id, ["store"] = job.Store, ["namespace"] = job.Ns, ["schedule"] = job.Schedule.Trim(), ["comment"] = comment,
            ["remote-store"] = job.RemoteStore, ["remote-namespace"] = job.RemoteNs, ["remove-vanished"] = job.RemoveVanished, ["confirm"] = job.Confirm
        });
        Task<OperationResult> SaveJobAsync() => ConfigWriteAsync(target, user, AuditActions.PbsSyncPair, $"sync/{job.Id}", jobDetails, pair,
            client => client.PostAsync("config/sync", form, ct), ct);
        if (pair is not null)
            return await SaveJobAsync();

        // 1. Source: read account, token specific to the target, read role on the datastore read (account and token: PBS takes the intersection).
        if (plan.CreateUser)
            await ConfigWriteAsync(source, user, AuditActions.PbsSyncPair, PbsSyncPairRules.SyncUser, $"{PbsSyncPairRules.SyncUser} ; compte de lecture créé", null,
                client => client.PostAsync("access/users", [new("userid", PbsSyncPairRules.SyncUser), new("comment", comment)], ct), ct);
        string? secret = null;
        if (plan.CreateRemote)
        {
            if (plan.ReplaceToken)
                await ConfigWriteAsync(source, user, AuditActions.PbsSyncPair, plan.TokenId, $"{plan.TokenId} ; ancien jeton retiré (son remote a disparu)", null,
                    client => client.DeleteAsync(tokenPath, ct: ct), ct);
            await ConfigWriteAsync(source, user, AuditActions.PbsSyncPair, plan.TokenId, $"{plan.TokenId} ; jeton créé pour {target.Name}", null, async client =>
            {
                secret = (await client.PostDataAsync<PbsTokenCreated>(tokenPath, [new("comment", comment)], ct)).Value;
                return null;
            }, ct);
        }

        foreach (var authId in new[] { PbsSyncPairRules.SyncUser, plan.TokenId })
        {
            await ConfigWriteAsync(source, user, AuditActions.PbsSyncPair, plan.AclPath, $"{plan.AclPath} ; {PbsSyncPairRules.ReaderRole} à {authId}", null,
                client => client.PutAsync("access/acl",
                    [new("path", plan.AclPath), new("role", PbsSyncPairRules.ReaderRole), new("auth-id", authId), new("propagate", "1")], ct), ct);
        }

        // 2. Target: the remote towards the source (fingerprint pinned by wilco), then the sync job.
        if (plan.CreateRemote)
        {
            var remote = new PbsRemoteRequest
            {
                Name = plan.RemoteName, Host = sourceEnd.Host, Port = sourceEnd.Port == PbsContentRules.DefaultPort ? null : sourceEnd.Port, AuthId = plan.TokenId,
                Password = secret ?? "", Fingerprint = sourceEnd.Fingerprint, Comment = comment
            };
            var details = $"{plan.RemoteName} ; ajouté ; {sourceEnd.Host}:{sourceEnd.Port.ToString(CultureInfo.InvariantCulture)} ; {plan.TokenId} ; " +
                          $"empreinte {sourceEnd.Fingerprint ?? "—"}";
            await ConfigWriteAsync(target, user, AuditActions.PbsSyncPair, plan.RemoteName, details, null,
                client => client.PostAsync("config/remote", PbsConfigRules.RemoteForm(remote), ct), ct);
        }

        return await SaveJobAsync();
    }

    public async Task<IReadOnlyList<PbsSyncRunDto>> GetSyncRunsAsync(string serverId, string jobId, CancellationToken ct)
    {
        if (PbsConfigRules.Name(jobId) is { } invalid)
            throw ApiException.Validation(invalid);
        var server = await GetServerAsync(serverId, ct);
        var reader = clients.CreateReader(server);
        var query = new Dictionary<string, string?>
        {
            ["typefilter"] = "syncjob", ["limit"] = settings.GetInteger(PbsSettings.TaskCount).ToString(CultureInfo.InvariantCulture)
        };
        var runs = (await reader.GetAsync<List<PbsTaskListItem>>("nodes/localhost/tasks", query, ct))
            .Where(t => t.Upid is not null && PbsSyncPairRules.IsRunOf(t.WorkerId, jobId))
            .OrderByDescending(t => t.StartTime)
            .Take((int)settings.GetInteger(PbsSettings.SyncHistoryCount))
            .ToList();
        return await Task.WhenAll(runs.Select(async t =>
        {
            // Volume copied: the end of the log of a finished run (unreadable: no volume, the run stays).
            var transferred = t.EndTime is > 0 ? await TransferredAsync(reader, t.Upid!, ct) : null;
            return new PbsSyncRunDto
            {
                Upid = t.Upid!, StartedAt = PbsUnixTime.FromSeconds(t.StartTime ?? 0),
                EndedAt = t.EndTime is > 0 ? PbsUnixTime.FromSeconds(t.EndTime.Value) : null, State = t.EndTime is > 0 ? t.Status : null,
                TransferredBytes = transferred?.Bytes, Chunks = transferred?.Chunks
            };
        }));
    }

    private static async Task<(long Bytes, int Chunks)?> TransferredAsync(ProxmoxClient reader, string upid, CancellationToken ct)
    {
        try
        {
            // PBS reads from the beginning without "start"; the summary is at the end of the log: the total (one line) gives the rank of the last 500.
            var path = $"nodes/localhost/tasks/{Uri.EscapeDataString(upid)}/log";
            var count = await reader.GetEnvelopeAsync($"{path}?limit=1", ct);
            var total = count.ValueKind == JsonValueKind.Object && count.TryGetProperty("total", out var t) && t.TryGetInt32(out var n) ? n : 0;
            var log = await reader.GetAsync<List<PveTaskLogLine>>(path, new Dictionary<string, string?>
            {
                ["start"] = Math.Max(0, total - 500).ToString(CultureInfo.InvariantCulture), ["limit"] = "500"
            }, ct);
            return PbsSyncPairRules.Transferred(log.Select(l => l.T ?? ""));
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>The PBS as seen by the sync: the host and port of its API address, the fingerprint pinned by wilco.</summary>
    /// <summary>Addresses of a name (a written IP stands for itself); empty if it does not resolve.</summary>
    private static async Task<IReadOnlyCollection<System.Net.IPAddress>> AddressesAsync(string host, CancellationToken ct)
    {
        if (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var literal))
            return [literal];
        try
        {
            return await System.Net.Dns.GetHostAddressesAsync(host, ct);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return [];
        }
    }

    private static PbsSyncEndpoint Endpoint(DatacenterRecord server)
    {
        var (host, port) = PbsContentRules.ApiEndpoint(server.ApiUrl) ?? throw new UriFormatException(server.ApiUrl);
        return new PbsSyncEndpoint(server.Id, server.Name, host, port,
            string.IsNullOrWhiteSpace(server.TlsFingerprint) ? null : server.TlsFingerprint.Trim().ToLowerInvariant());
    }
}
