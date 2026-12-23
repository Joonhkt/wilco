using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>"Check rights" of the token of a PVE datacenter: reads only, then the pure rule <see cref="PveTokenRights" />.</summary>
public interface ITokenRightsService
{
    /// <summary>Full check, awaited to the end (audit included).</summary>
    Task<PveTokenRightsDto> CheckAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>Launches the check without waiting for it: the functions are ticked one by one, read through <see cref="Progress" />.</summary>
    Task<TokenRightsProgressDto> StartAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>State of a check launched by this user on this datacenter.</summary>
    TokenRightsProgressDto Progress(string datacenterId, string runId, AppUser user);
}

/// <summary>
///     Reads, through the datacenter's reader (never a write, no arming): cluster/status, storages and ACLs in one go, then the effective
///     permissions of the token path by path (/, /vms, /sdn, each node and storage, the deeper paths where an ACL exists), with bounded
///     parallelism and each with a short timeout (never the full read of /access/permissions, which computes the permissions of the whole cluster).
///     A read that exceeds its timeout renders its functions "Not checked". Audited once, like a connection test (2193).
/// </summary>
internal sealed class TokenRightsService(IDatacenterService datacenters, IProxmoxClientFactory clients, IAuditService audit, ISettingsService settings,
    TimeProvider time, IHostApplicationLifetime lifetime, ILogger<TokenRightsService> logger) : ITokenRightsService
{
    private static readonly TimeSpan _Keep = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, Run> _Runs = new(StringComparer.Ordinal);

    public async Task<PveTokenRightsDto> CheckAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var run = await LaunchAsync(datacenterId, user, ct);
        await run.Task.WaitAsync(ct);
        return run.Result!;
    }

    public async Task<TokenRightsProgressDto> StartAsync(string datacenterId, AppUser user, CancellationToken ct) =>
        Snapshot(await LaunchAsync(datacenterId, user, ct));

    public TokenRightsProgressDto Progress(string datacenterId, string runId, AppUser user)
    {
        if (!_Runs.TryGetValue(runId, out var run) || run.DatacenterId != datacenterId || run.UserId != user.Id)
            throw ApiException.NotFound(F(Messages.TokenRights_RunUnknown, runId));
        // Safety net: a stuck execution (it never returns, so its own overall timeout does not fire) is closed here, with a
        // clear message, at most 5 s after the overall timeout; reading the progress never stays on "0 of 19".
        if (run.Result is null && PveTokenRights.IsOverdue(run.Started, time.GetUtcNow(), PerReadTimeout()))
            run.Result ??= TimedOut(run);
        return Snapshot(run);
    }

    private TimeSpan PerReadTimeout() => TimeSpan.FromSeconds(settings.GetInteger(ProxmoxSettings.TokenRightsTimeoutSeconds));

    private async Task<Run> LaunchAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var record = await datacenters.GetRecordAsync(datacenterId, ct);
        var reader = clients.CreateReader(record);
        foreach (var old in _Runs.Where(r => time.GetUtcNow() - r.Value.Started > _Keep).Select(r => r.Key))
            _Runs.TryRemove(old, out _);
        lock (_Runs)
        {
            // Check already running for this person and this token: joined (a reopened window or a double click does not rerun
            // all the permission reads on the cluster).
            var now = time.GetUtcNow();
            if (_Runs.Values.FirstOrDefault(r => r.DatacenterId == record.Id && r.UserId == user.Id && r.TokenId == record.TokenId && r.Result is null
                                                 && !PveTokenRights.IsOverdue(r.Started, now, PerReadTimeout())) is { } current)
                return current;
            var run = new Run(Guid.NewGuid().ToString("N"), record.Id, user.Id, record.TokenId, now);
            _Runs[run.Id] = run;
            run.Task = Task.Run(() => ExecuteAsync(run, record, reader, user), CancellationToken.None);
            return run;
        }
    }

    private async Task ExecuteAsync(Run run, DatacenterRecord record, ProxmoxClient reader, AppUser user)
    {
        PveTokenRightsDto rights;
        // Overall timeout: past this delay, the reads are cut and what is not read ends as "Not checked", never pending.
        var total = PveTokenRights.TotalTimeout(PerReadTimeout());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        try
        {
            rights = await Task.Run(() => ReadAsync(run, reader, stop.Token), CancellationToken.None).WaitAsync(total, time, lifetime.ApplicationStopping);
        }
        catch (TimeoutException)
        {
            await stop.CancelAsync();
            logger.LogWarning("Vérifier les droits : délai global de {Seconds} s dépassé, lectures arrêtées", total.TotalSeconds);
            rights = TimedOut(run);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Vérifier les droits : échec inattendu");
            rights = Unreadable(run.TokenId, ex.Message);
        }

        // The result is returned before the audit: a slow or failed audit write never holds up the dialog.
        run.Result ??= rights;
        try
        {
            await audit.LogAsync(user, AuditActions.TestConnection, AuditEntityTypes.Datacenter, record.Id, new AuditContext
            {
                EntityName = record.Name, Datacenter = record, Success = rights.PermissionsRead,
                Details = rights.PermissionsRead
                    ? F(Messages.TokenRights_AuditDetails, rights.GrantedCount, rights.Functions.Count, rights.MaskedPaths.Count)
                    : rights.PermissionsError
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Vérifier les droits : audit non écrit");
        }
    }

    private async Task<PveTokenRightsDto> ReadAsync(Run run, ProxmoxClient reader, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(settings.GetInteger(ProxmoxSettings.TokenRightsTimeoutSeconds));
        // The three lists in one go: an unreadable read does not hold back the others.
        var nodesRead = TryAsync(async () => (await reader.GetAsync<List<PveClusterStatusItem>>("cluster/status", null, timeout, ct))
            .Where(s => s.Type == "node" && !string.IsNullOrEmpty(s.Name)).Select(s => s.Name!).ToList(), "nœuds");
        var storagesRead = TryAsync(async () => (await reader.GetAsync<List<PveStorageConfig>>("storage", null, timeout, ct)).Select(s => s.Storage)
            .Where(s => s.Length > 0).ToList(), "stockages");
        var aclRead = TryAsync(async () => (IReadOnlyList<PveAclEntry>)(await reader.GetAsync<List<PveAcl>>("access/acl", null, timeout, ct))
            .Select(a => new PveAclEntry(a.Path, a.Type, a.Ugid, a.Roleid)).ToList(), "ACL");
        var versionRead = TryAsync(async () => (await reader.GetAsync<PveVersion>("version", null, timeout, ct)).Version ?? "", "version");
        run.PveMajor = PveTokenRights.MajorOf(await versionRead);
        var nodes = await nodesRead ?? [];
        var storages = await storagesRead ?? [];
        var acl = await aclRead;
        var plan = PveTokenRights.ReadPlan(nodes, storages, acl?.Select(a => a.Path), (int)settings.GetInteger(ProxmoxSettings.TokenRightsMaxPaths));
        run.Context = new Plan(nodes, storages, acl, plan);

        // A path without any privilege (NoAccess role) does not appear in a read without a path: one call per path, "/" first.
        var errors = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        await ReadPathsAsync(reader, plan, null, timeout, (path, privileges, error) =>
        {
            run.Read[path] = privileges;
            if (error is not null)
                errors[path] = error;
        }, ct);

        if (run.Read.TryGetValue("/", out var root) && root is null)
            return Unreadable(run.TokenId, errors.GetValueOrDefault("/") ?? "");

        // ACLs unreadable or empty: the permissions of the token's user, on the same paths, tell whether the token has separated privileges and which ACL to fix.
        Dictionary<string, IReadOnlySet<string>>? user = null;
        if (acl is not { Count: > 0 })
        {
            var userRead = new ConcurrentDictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
            await ReadPathsAsync(reader, plan, TokenCommands.UserOf(run.TokenId), timeout, (path, privileges, _) =>
            {
                if (privileges is not null)
                    userRead[path] = privileges;
            }, ct);
            user = userRead.ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
        }

        return PveTokenRights.Evaluate(InputOf(run, user)!, time.GetUtcNow());
    }

    private async Task ReadPathsAsync(ProxmoxClient reader, IReadOnlyList<string> paths, string? userId, TimeSpan timeout,
        Action<string, IReadOnlySet<string>?, string?> done, CancellationToken ct) =>
        await Parallel.ForEachAsync(paths, new ParallelOptions
        {
            MaxDegreeOfParallelism = (int)Math.Max(1, settings.GetInteger(ProxmoxSettings.TokenRightsParallel)), CancellationToken = ct
        }, async (path, token) =>
        {
            try
            {
                var query = new Dictionary<string, string?> { ["path"] = path, ["userid"] = userId };
                done(path, PermissionsParser.At(PermissionsParser.Parse(await reader.GetAsync<JsonElement>("access/permissions", query, timeout, token)), path), null);
            }
            catch (ProxmoxApiException ex)
            {
                done(path, null, ex.Message);
            }
        });

    private PveTokenRightsDto Unreadable(string tokenId, string reason) => new()
    {
        TokenId = tokenId, PermissionsRead = false, CheckedAt = time.GetUtcNow(),
        PermissionsError = F(Messages.Pbs_Access_Unreadable, reason),
        CheckCommand = PveTokenRights.CheckCommand(tokenId, "/"), RoleCommands = PveTokenRights.RoleCommands(tokenId, null)
    };

    /// <summary>Overall timeout exceeded: the result of what is read (the rest "Not checked"); without a plan or permissions on "/", unreadable "Not checked".</summary>
    private PveTokenRightsDto TimedOut(Run run) =>
        run.Context is { } plan && InputOf(run) is { } input && input.TokenPermissions.ContainsKey("/")
            ? PveTokenRights.TimedOut(input, plan.Paths, time.GetUtcNow())
            : Unreadable(run.TokenId, F(Messages.TokenRights_TimedOut, (int)PveTokenRights.TotalTimeout(PerReadTimeout()).TotalSeconds));

    private static PveTokenRights.Input? InputOf(Run run, IReadOnlyDictionary<string, IReadOnlySet<string>>? user = null) =>
        run.Context is not { } plan
            ? null
            : new PveTokenRights.Input(run.TokenId, run.Read.Where(r => r.Value is not null).ToDictionary(r => r.Key, r => r.Value!, StringComparer.Ordinal),
                user, plan.Acl, plan.Nodes, plan.Storages)
            { PveMajor = run.PveMajor, Unread = run.Read.Where(r => r.Value is null).Select(r => r.Key).ToHashSet(StringComparer.Ordinal) };

    private static TokenRightsProgressDto Snapshot(Run run)
    {
        var result = run.Result;
        var input = InputOf(run);
        return new TokenRightsProgressDto
        {
            RunId = run.Id, Done = result is not null, Result = result,
            Functions = result is { PermissionsRead: true } ? result.Functions
                : input is null || result is not null
                    ? PveTokenRights.Catalog.Select(r => new TokenFunctionCheckDto { Function = r.Function, Family = r.Family, State = TokenRightState.Pending }).ToList()
                    : PveTokenRights.Progress(input, run.Context!.Paths)
        };
    }

    private sealed record Plan(IReadOnlyCollection<string> Nodes, IReadOnlyCollection<string> Storages, IReadOnlyList<PveAclEntry>? Acl, IReadOnlyList<string> Paths);

    /// <summary>One check: paths read so far (null: timeout or refusal), then the result.</summary>
    private sealed class Run(string id, string datacenterId, string userId, string tokenId, DateTimeOffset started)
    {
        public string Id { get; } = id;
        public string DatacenterId { get; } = datacenterId;
        public string UserId { get; } = userId;
        public string TokenId { get; } = tokenId;
        public DateTimeOffset Started { get; } = started;
        public ConcurrentDictionary<string, IReadOnlySet<string>?> Read { get; } = new(StringComparer.Ordinal);
        public int? PveMajor { get; set; }
        public volatile Plan? Context;
        public volatile PveTokenRightsDto? Result;
        public Task Task { get; set; } = Task.CompletedTask;
    }

    /// <summary>Backup read: refused or in error, null (the check is done with what was read).</summary>
    /// <summary>Cluster ACLs (GET /access/acl) to name the token's role in a catch-up command; null if unreadable ("&lt;rôle&gt;").</summary>
    internal static async Task<IReadOnlyList<PveAclEntry>?> ReadAclOrNullAsync(ProxmoxClient reader, TimeSpan? timeout, CancellationToken ct)
    {
        try
        {
            var read = timeout is { } t ? await reader.GetAsync<List<PveAcl>>("access/acl", null, t, ct) : await reader.GetAsync<List<PveAcl>>("access/acl", null, ct);
            return read.Select(a => new PveAclEntry(a.Path, a.Type, a.Ugid, a.Roleid)).ToList();
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<T?> TryAsync<T>(Func<Task<T>> read, string what) where T : class
    {
        try
        {
            return await read();
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogDebug("Vérifier les droits : {What} illisibles ({Reason})", what, ex.Message);
            return null;
        }
    }

    /// <summary>Entry of GET /access/acl.</summary>
    internal sealed record PveAcl
    {
        public string Path { get; init; } = "";
        public string Type { get; init; } = "";
        public string Ugid { get; init; } = "";
        public string Roleid { get; init; } = "";
    }
}
