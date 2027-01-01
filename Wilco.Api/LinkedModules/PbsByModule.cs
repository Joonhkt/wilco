using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.WebUtilities;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats.Modules;
using static Entities.Localization.Text;

namespace Wilco.Api.LinkedModules;

/// <summary>A change of a PBS, as its module takes it.</summary>
internal abstract record PbsOrder
{
    private PbsOrder()
    {
    }

    /// <summary>Its function and its arguments (an object, or their names and values), for a write of its own.</summary>
    internal sealed record Asked(string Function, object Arguments) : PbsOrder;

    /// <summary>One of those that were prepared for a job: by the module, and nobody else.</summary>
    internal sealed record Ready(ModuleCallRequest Request) : PbsOrder;
}

/// <summary>The PBS that were given to a module: put before every client of the core that reads or changes one, and the one way to change them.</summary>
internal sealed class PbsModules(
    ModulePlaces places,
    RecordKeepers keepers,
    ModuleService modules,
    ModuleOrders orders,
    ICurrentUserAccessor users,
    ILogger<PbsModules> logger)
{
    /// <summary>Product of the module, and kind of the record that it serves.</summary>
    public const string Product = "pbs";

    /// <param name="server">The PBS.</param>
    /// <param name="writer">Who changes it; null: a client that only reads.</param>
    /// <param name="direct">The client of the core, for a PBS that was never given to a module.</param>
    public IProxmoxTransport Before(DatacenterRecord server, AppUser? writer, IProxmoxTransport direct) => new PbsByModule(
        server.Name, server.ApiUrl,
        ct => places.OfAsync(Product, server.Id, ct),
        async ct => writer is null || await PlaceToChangeAsync(writer, server, ct) is not null,
        (place, function, arguments, ct) => modules.ReadAsync<JsonElement>(writer ?? users.Current, place, function, arguments, ct),
        direct, logger);

    /// <summary>The place that makes the changes of this person or key; null: the client of the core, see <see cref="RecordKeepers.OfAsync" />.</summary>
    public async Task<string?> PlaceToChangeAsync(AppUser user, DatacenterRecord server, CancellationToken ct) =>
        server.Kind == EndpointKind.Pbs ? await keepers.OfAsync(user, Product, server.Id, RecordUse.Change, ct) : null;

    /// <summary>A change by the module of this PBS, or else by <paramref name="direct" />; the task that it started, if any.</summary>
    /// <param name="user">Who asks for it.</param>
    /// <param name="server">The PBS.</param>
    /// <param name="order">The same change for the module; null: a job was prepared before the PBS was given to one, and stops there.</param>
    /// <param name="direct">The write of the client of the core.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<string?> WriteAsync(AppUser user, DatacenterRecord server, PbsOrder? order, Func<Task<string?>> direct, CancellationToken ct)
    {
        if (order is PbsOrder.Ready ready)
            return await TaskOfAsync(orders.SendReadyAsync(user, ready.Request, ct));
        if (await PlaceToChangeAsync(user, server, ct) is not { } place)
            return await direct();
        return order is PbsOrder.Asked asked ? await TaskOfAsync(orders.SendAsync(user, ModuleOrders.Of(place, asked.Function, asked.Arguments), ct))
            : throw ApiException.InvalidState(F(Messages.Docker_NotByModule, server.Name));
    }

    /// <summary>
    ///     The orders of one job, as it sends them later: see <see cref="ModuleOrders.ReadyAsync" />. Several that are signed: refused, nothing is started.
    /// </summary>
    /// <returns>Null: the client of the core makes them. IsSigned: the passkey covers the only one, no arming is asked for the job.</returns>
    public async Task<(IReadOnlyList<PbsOrder> Orders, bool IsSigned)?> ForJobAsync(AppUser user, DatacenterRecord server, IReadOnlyList<PbsOrder.Asked> asked, CancellationToken ct)
    {
        if (await PlaceToChangeAsync(user, server, ct) is not { } place)
            return null;
        await keepers.EnsureSignableAsync(user, Product, server.Id, asked.Count, ct);
        var requests = asked.Select(one => ModuleOrders.Of(place, one.Function, one.Arguments)).ToList();
        var isSigned = requests.Count == 1 && await modules.IsSignedAsync(user, requests[0], ct);
        var ready = new List<PbsOrder>();
        foreach (var request in requests)
            ready.Add(new PbsOrder.Ready(await orders.ReadyAsync(user, request, isSigned, ct)));
        return (ready, isSigned);
    }

    /// <summary>For what a job changes without a page to sign on: refused before it starts where this person signs each change of this PBS.</summary>
    public Task EnsureNotSignedAsync(AppUser user, string server, CancellationToken ct) => keepers.EnsureSignableAsync(user, Product, server, 2, ct);

    /// <summary>The backups of a group as its module reads them now, with the digests that go back with its deletion. Some are missing: refused.</summary>
    public async Task<PbsBackupRows> GroupAsync(AppUser user, string place, string store, PbsGroupDto group, CancellationToken ct)
    {
        PbsBackupRows read;
        try
        {
            read = PbsByModule.RowsOf<PbsBackupRows>(await modules.ReadAsync<JsonElement>(user, place, "backup.list",
                ModuleOrders.Given(new { store, @namespace = group.Namespace, kind = group.BackupType, id = group.BackupId }), ct));
        }
        catch (ApiException ex)
        {
            throw PbsByModule.AsReadOfAPbs(ex);
        }

        return read.IsPartial ? throw ApiException.InvalidState(Messages.PbsOps_GroupNotWhole) : read;
    }

    private static async Task<string?> TaskOfAsync(Task<Answer> sent)
    {
        try
        {
            return await sent is Answer.Started { Task: var task } ? task : null;
        }
        catch (ApiException ex)
        {
            throw PbsByModule.AsFaultOfAPbs(ex);
        }
    }
}

/// <summary>What a function of the module gives for these arguments.</summary>
internal delegate Task<JsonElement> ReadOfAPlace(string place, string function, IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken ct);

/// <summary>
///     Requests to a PBS. Given to a module, it is read through it: the rows of the module take the shapes of the API of PBS and its faults the kind of an
///     answer of Proxmox, so the services do not know which one answered. A module that does not answer is an error, never a way back to the PBS. A read that
///     the module does not have, or a change by a caller that did not ask who keeps this PBS, is refused.
/// </summary>
internal sealed class PbsByModule(
    string name,
    string address,
    Func<CancellationToken, Task<string?>> placeOf,
    Func<CancellationToken, Task<bool>> isChangedByModule,
    ReadOfAPlace read,
    IProxmoxTransport direct,
    ILogger logger) : IProxmoxTransport
{
    /// <summary>Most tasks, and most lines of a log, that a module gives at once.</summary>
    private const int _MostTasks = 2000;
    private const int _MostLines = 5000;

    /// <summary>Groups read at the same time.</summary>
    private const int _AtOnce = 8;

    private static readonly JsonSerializerOptions _Shape = new(PveJson.Options) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    // The pages ask for the storages and for the jobs in several requests at once, that one answer of the module covers.
    private readonly ConcurrentDictionary<string, Lazy<Task<JsonElement>>> _Reading = new(StringComparer.Ordinal);

    /// <summary>The place that serves this PBS; null: the client of the core.</summary>
    public Task<string?> PlaceAsync(CancellationToken ct) => placeOf(ct);

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct)
    {
        if (await placeOf(ct) is not { } place)
            return await direct.SendAsync(method, path, form, body, timeout, ct);
        if (method == HttpMethod.Get)
            return await ReadAsync(place, path, ct);
        if (await isChangedByModule(ct))
            throw NotByModule();
        return await direct.SendAsync(method, path, form, body, timeout, ct);
    }

    public async Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
        await placeOf(ct) is null ? await direct.DownloadAsync(path, query, timeout, ct) : throw NotByModule();

    /// <summary>
    ///     Which addresses of the PBS answer. Given to a module, only the one that it reaches is known, with the time that its answer took. Not read by the
    ///     module: said so, apart from what the PBS itself refuses.
    /// </summary>
    public async Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (await placeOf(ct) is not { } place)
                return await direct.ProbeEntryPointsAsync(timeout, ct);
            deadline.CancelAfter(timeout);
            var status = await StatusAsync(place, deadline.Token);
            return [new EntryPointProbe(address, 0, null, stopwatch.Elapsed) { Version = status.Version, ByModule = true }];
        }
        catch (ApiException error)
        {
            return [Silent(error.ModuleCode is null ? error.Message : AsReadOfAPbs(error).Message, FailureOf(error))];
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The module waits for the PBS, or is the one that is slow: it does not say.
            return [Silent(Messages.Connectivity_ModuleTooSlow, ProbeFailure.Timeout)];
        }
    }

    private EntryPointProbe Silent(string error, ProbeFailure failure) => new(address, 0, error) { Failure = failure, ByModule = true };

    // Without a word of the module, nothing is known of the PBS.
    private static ProbeFailure FailureOf(ApiException error) => error.ModuleCode is null ? ProbeFailure.Module : AsReadOfAPbs(error) switch
    {
        ProxmoxApiException { Tls: true } => ProbeFailure.Certificate,
        ProxmoxApiException { ProxmoxStatus: StatusCodes.Status403Forbidden } => ProbeFailure.Token,
        ProxmoxApiException { ProxmoxStatus: null } => ProbeFailure.Connection,
        _ => ProbeFailure.BadAnswer
    };

    private ApiException NotByModule() => ApiException.InvalidState(F(Messages.Docker_NotByModule, name));

    private async Task<JsonElement> ReadAsync(string place, string path, CancellationToken ct)
    {
        var cut = path.IndexOf('?', StringComparison.Ordinal);
        var query = QueryHelpers.ParseQuery(cut < 0 ? "" : path[cut..]);
        string? Asked(string key) => query.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value) ? value.ToString() : null;
        try
        {
            var (data, total) = await AnswerAsync(place, [.. (cut < 0 ? path : path[..cut]).Trim('/').Split('/').Select(Uri.UnescapeDataString)], Asked, ct);
            return JsonSerializer.SerializeToElement(data is Listed list ? new { data = list.Items, total, partial = list.IsPartial ? true : (bool?)null }
                : new { data, total, partial = (bool?)null }, _Shape);
        }
        catch (ApiException ex)
        {
            throw AsReadOfAPbs(ex);
        }
    }

    /// <param name="Items">The list.</param>
    /// <param name="IsPartial">Some may be missing: nothing is concluded from what is not in it, see <see cref="ProxmoxClient.GetListAsync" />.</param>
    private sealed record Listed(object Items, bool IsPartial);

    // The requests that the core makes to a PBS, one line each.
    private async Task<(object Data, long? Total)> AnswerAsync(string place, string[] path, Func<string, string?> asked, CancellationToken ct) => path switch
    {
        ["version"] => (VersionOf(await StatusAsync(place, ct)), null),
        ["nodes", "localhost", "status"] => (StateOf(await StatusAsync(place, ct)), null),
        ["status", "datastore-usage"] => ((await StoresAsync(place, ct)).Select(s => s.Usage), null),
        ["admin", "datastore"] => ((await StoresAsync(place, ct)).Select(s => s.Item), null),
        ["config", "datastore"] => ((await StoresAsync(place, ct)).Select(s => s.Config), null),
        ["admin", "datastore", var store, "status"] => (await StoreAsync(place, store, ct), null),
        ["admin", "datastore", var store, "namespace"] => (await NamespacesAsync(place, store, ct), null),
        ["admin", "datastore", var store, "groups"] => (await GroupsAsync(place, store, asked("ns"), ct), null),
        ["admin", "datastore", var store, "snapshots"] => (await BackupsAsync(place, store, asked("ns"), asked("backup-type"), asked("backup-id"), ct), null),
        ["admin", "datastore", var store, "rrd"] => (await HistoryAsync(place, store, asked, ct), null),
        ["nodes", "localhost", "rrd"] => (await HistoryAsync(place, null, asked, ct), null),
        // The module tells the last cleanup with the jobs.
        ["admin", "datastore", _, "gc"] => (new { }, null),
        ["admin", ("gc" or "verify" or "prune" or "sync") and var type] => ((await JobsAsync(place, type, ct)).Select(j => j.WithRun()), null),
        ["config", ("verify" or "prune" or "sync") and var type] => ((await JobsAsync(place, type, ct)).Select(j => j.AsSet()), null),
        ["config", "remote"] => ((await AskAsync<PbsRemoteRows>(place, "remote.list", [], ct)).Remotes.Select(r => r.AsPbs()), null),
        ["nodes", "localhost", "disks", "list"] => ((await AskAsync<PbsDiskRows>(place, "disk.list", [], ct)).Disks.Select(d => d.AsPbs()), null),
        // The module tells the datastore of each disk with the disk.
        ["nodes", "localhost", "disks", "directory"] => (Array.Empty<object>(), null),
        ["nodes", "localhost", "tasks"] => (await TasksAsync(place, asked, ct), null),
        ["nodes", "localhost", "tasks", var task, "status"] => ((await AskAsync<PbsTaskRow>(place, "task.state", [("task", task)], ct)).AsState(), null),
        ["nodes", "localhost", "tasks", var task, "log"] => await LogAsync(place, task, asked, ct),
        ["nodes", "localhost", "apt", "update"] => ((await AskAsync<List<PbsUpdateRow>>(place, "server.updates", [], ct)).Select(u => u.AsPbs()), null),
        ["nodes", "localhost", "certificates", "info"] =>
            ((await AskAsync<List<PbsCertificateRow>>(place, "server.certificate", [], ct)).Select(c => c.AsPbs()), null),
        ["nodes", "localhost", "network"] => ((await AskAsync<List<Dictionary<string, JsonElement>>>(place, "server.network", [], ct)).Select(PbsNetwork.AsPbs), null),
        ["access", "permissions"] when asked("path") is { } of => (new Dictionary<string, object>
        {
            [of] = (await AskAsync<PbsRightsRow>(place, "server.rights", [("path", of)], ct)).Privileges.Distinct().ToDictionary(p => p, _ => true)
        }, null),
        _ => throw ModuleErrors.Of(new ModuleRefusedException(ModuleErrorCodes.UnknownFunction, string.Join('/', path)))
    };

    private Task<PbsStatusRow> StatusAsync(string place, CancellationToken ct) => SharedAsync<PbsStatusRow>(place, "server.status", ct);

    private static PveVersion VersionOf(PbsStatusRow status) => new(status.Version, status.Release, null);

    // Refused or unreadable: the version is given without the state.
    private PbsNodeStatus StateOf(PbsStatusRow status) => status.Partial ? throw Proxmox(Messages.Module_Reason_NoRight, 403) : status.AsState();

    private async Task<IEnumerable<PbsStoreRow>> StoresAsync(string place, CancellationToken ct) =>
        (await SharedAsync<PbsStoreRows>(place, "datastore.list", ct)).Datastores;

    private async Task<PbsDatastoreStatus> StoreAsync(string place, string store, CancellationToken ct) =>
        (await StoresAsync(place, ct)).FirstOrDefault(s => s.Name == store)?.AsStatus() ?? throw Proxmox(F(Messages.Error_Pbs_DatastoreNotFound, store, name), 404);

    private async Task<Listed> NamespacesAsync(string place, string store, CancellationToken ct)
    {
        var read = await AskAsync<PbsNamespaceRows>(place, "namespace.list", [("store", store)], ct);
        if (read.Partial)
            logger.LogWarning("{Place}/{Store}: the namespaces may not all be listed", place, store);
        return new Listed(read.Namespaces.Select(n => new PbsNamespaceItem { Ns = n.Namespace, Comment = n.Comment }), read.Partial);
    }

    private async Task<Listed> GroupsAsync(string place, string store, string? ns, CancellationToken ct)
    {
        var groups = await GroupRowsAsync(place, store, ns, ct);
        return new Listed(groups.Groups.Select(g => g.AsPbs()), groups.Partial);
    }

    private async Task<PbsGroupRows> GroupRowsAsync(string place, string store, string? ns, CancellationToken ct)
    {
        var groups = await AskAsync<PbsGroupRows>(place, "group.list", [("store", store), ("namespace", ns)], ct);
        if (groups.Partial)
            logger.LogWarning("{Place}/{Store}: the groups of \"{Namespace}\" may not all be listed", place, store, ns);
        return groups;
    }

    private async Task<Listed> BackupsAsync(string place, string store, string? ns, string? kind, string? id, CancellationToken ct)
    {
        async Task<PbsBackupRows> OfAsync(string? ofKind, string? ofId, CancellationToken token)
        {
            var some = await AskAsync<PbsBackupRows>(place, "backup.list", [("store", store), ("namespace", ns), ("kind", ofKind), ("id", ofId)], token);
            if (some.Unreadable > 0)
                logger.LogWarning("{Place}/{Store}: {Count} backups without a date, left out", place, store, some.Unreadable);
            return some;
        }

        // The module takes both, or none.
        var all = kind is null || id is null ? await OfAsync(null, null, ct) : await OfAsync(kind, id, ct);
        if (!all.IsPartial || (kind is not null && id is not null))
            return ListOf([all], all.IsPartial);
        // Too many for one answer, or a right that is missing: it does not say which. Group by group, nothing is cut.
        var listed = await GroupRowsAsync(place, store, ns, ct);
        var groups = listed.Groups.Where(g => kind is null || g.Kind == kind).ToList();
        var read = new PbsBackupRows[groups.Count];
        await Parallel.ForAsync(0, groups.Count, new ParallelOptions { MaxDegreeOfParallelism = _AtOnce, CancellationToken = ct },
            async (i, token) => read[i] = await OfAsync(groups[i].Kind, groups[i].Id, token));
        return ListOf(read, listed.Partial || read.Any(r => r.IsPartial));

        Listed ListOf(IEnumerable<PbsBackupRows> rows, bool isPartial)
        {
            if (isPartial)
                logger.LogWarning("{Place}/{Store}: the backups of \"{Namespace}\" may not all be listed", place, store, ns);
            return new Listed(rows.SelectMany(r => r.Backups).Where(b => kind is null || b.Kind == kind).Select(b => b.AsPbs()), isPartial);
        }
    }

    private async Task<IEnumerable<PbsJobRow>> JobsAsync(string place, string type, CancellationToken ct)
    {
        var kind = type == "gc" ? "clean" : type;
        var jobs = await SharedAsync<PbsJobRows>(place, "job.list", ct);
        // One kind may be unreadable without the others.
        return jobs.Errors.FirstOrDefault(e => e.Kind == kind) is { } error ? throw Proxmox(error.Text, 500) : jobs.Jobs.Where(j => j.Kind == kind);
    }

    private async Task<IEnumerable<PbsTaskListItem>> TasksAsync(string place, Func<string, string?> asked, CancellationToken ct)
    {
        var tasks = await AskAsync<PbsTaskRows>(place, "task.list",
        [
            ("kind", asked("typefilter")), ("running", asked("running") is null ? null : true), ("start", Positive(asked("start"))),
            ("limit", Positive(asked("limit")) is { } limit ? Math.Min(limit, _MostTasks) : null), ("since", Positive(asked("since"))), ("until", Positive(asked("until")))
        ], ct);
        return tasks.Tasks.Select(t => t.AsItem());
    }

    private async Task<(object, long?)> LogAsync(string place, string task, Func<string, string?> asked, CancellationToken ct)
    {
        var start = Positive(asked("start")) ?? 0;
        var left = Positive(asked("limit")) ?? _MostLines;
        var lines = new List<PveTaskLogLine>();
        while (true)
        {
            var most = Math.Min(left, _MostLines);
            var some = await AskAsync<PbsLogRow>(place, "task.log", [("task", task), ("start", start), ("limit", most)], ct);
            // Numbered from 1, as Proxmox does.
            lines.AddRange(some.Lines.Select((text, i) => new PveTaskLogLine((int)start + i + 1, text)));
            left -= some.Lines.Count;
            start += some.Lines.Count;
            // An answer that was cut for its size goes on from its last line.
            if (left <= 0 || some.Lines.Count == 0 || (some.Total is { } total ? start >= total : some.Lines.Count < most))
                return (lines, some.Total);
        }
    }

    private async Task<IEnumerable<PbsRrdPoint>> HistoryAsync(string place, string? store, Func<string, string?> asked, CancellationToken ct) =>
        (await AskAsync<List<PbsLoadRow>>(place, store is null ? "server.history" : "datastore.history",
            [("store", store), ("period", asked("timeframe")), ("of", asked("cf") == "MAX" ? "most" : "average")], ct)).Select(l => l.AsPbs());

    private static long? Positive(string? number) =>
        long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    // What has no value is left out.
    private async Task<T> AskAsync<T>(string place, string function, (string Name, object? Value)[] arguments, CancellationToken ct) => RowsOf<T>(await read(place, function,
        arguments.Where(a => a.Value is not null).ToImmutableDictionary(a => a.Name, a => JsonSerializer.SerializeToElement(a.Value)), ct));

    /// <summary>A read without arguments, once for those who ask for it at the same time: one who leaves does not take it away from the others.</summary>
    private async Task<T> SharedAsync<T>(string place, string function, CancellationToken ct)
    {
        var reading = _Reading.GetOrAdd(function, _ => new Lazy<Task<JsonElement>>(() => read(place, function, ImmutableDictionary<string, JsonElement>.Empty, CancellationToken.None)));
        try
        {
            return RowsOf<T>(await reading.Value.WaitAsync(ct));
        }
        finally
        {
            _Reading.TryRemove(KeyValuePair.Create(function, reading));
        }
    }

    internal static T RowsOf<T>(JsonElement data)
    {
        try
        {
            return data.Deserialize<T>(JsonSerializerOptions.Web) ?? throw ModuleErrors.BadAnswer();
        }
        catch (JsonException)
        {
            throw ModuleErrors.BadAnswer();
        }
    }

    private ProxmoxApiException Proxmox(string message, int status) =>
        new(ModuleErrorCodes.Failed, message, StatusCodes.Status502BadGateway, status, null, name);

    /// <summary>The callers tell a missing right, an unknown object and a silent PBS by the kind of the error of Proxmox. Any other refusal stays as it is.</summary>
    internal static ApiException AsReadOfAPbs(ApiException error) => error switch
    {
        ProxmoxApiException => error,
        // A read whose answer is lost was only not read.
        { Code: ModuleErrorCodes.Unreachable or ModuleErrorCodes.OutcomeUnknown } => AsAnswer(error, null),
        { Code: ModuleErrorCodes.BadAnswer or ModuleErrorCodes.Busy } => AsAnswer(error, StatusCodes.Status503ServiceUnavailable),
        _ => AsFaultOfAPbs(error)
    };

    /// <summary>What the module said, as an answer of Proxmox. An order whose end nobody knows stays so: it was not refused.</summary>
    internal static ApiException AsFaultOfAPbs(ApiException error) => error.ModuleCode switch
    {
        null => error,
        _ when error.Code == ModuleErrorCodes.OutcomeUnknown => error,
        "no-right" => AsAnswer(error, 403),
        "not-found" => AsAnswer(error, 404),
        "refused" or "no-account" => AsAnswer(error, 400),
        "changed" => AsAnswer(error, 409),
        "unreachable" or "timeout" or "no-answer" => AsAnswer(error, null),
        "certificate" => AsAnswer(error, null, isTls: true),
        _ => AsAnswer(error, 500)
    };

    private static ProxmoxApiException AsAnswer(ApiException error, int? status, bool isTls = false)
    {
        var (message, details) = error.ModuleCode switch
        {
            "no-account" => (Messages.Pbs_NoAccountForPerson, error.Context),
            // Its own words, when its code has no sentence: they say more than "the module could not do it".
            { } code when ModuleReasons.Sentence(code) is null && !string.IsNullOrWhiteSpace(error.Context) => (error.Context, error.TechnicalDetails),
            _ => (error.Message, error.TechnicalDetails)
        };
        return new ProxmoxApiException(error.Code, message, error.StatusCode, status, details, error.Context ?? "")
        {
            Tls = isTls, AnswerLost = error.AnswerLost, ModuleCode = error.ModuleCode
        };
    }
}
