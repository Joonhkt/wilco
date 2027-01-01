using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Contrats.Modules;
using static Entities.Localization.Text;

namespace Wilco.Api.LinkedModules;

/// <summary>The orders of one job, as it sends them.</summary>
/// <param name="Orders">See <see cref="DockerModules.CarryOutAsync" />.</param>
/// <param name="IsSigned">The passkey covers the only one: no arming is asked for the job.</param>
internal sealed record DockerOrders(IReadOnlyList<ModuleCallRequest> Orders, bool IsSigned);

/// <summary>An order that left already, whose work goes on in its module.</summary>
internal sealed record DockerWork(string Place, Answer Answer);

/// <summary>The Docker hosts given to their module.</summary>
internal sealed class DockerModules(RecordKeepers keepers, ModuleService modules, ModuleOrders orders, ICurrentUserAccessor users, TimeProvider time)
{
    /// <summary>Between two looks at a work that runs.</summary>
    private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(1);

    /// <summary>A line of a live log is handed over at this size, ended or not.</summary>
    internal const int LongestLine = 64 * 1024;

    private const string _Kind = "docker";

    /// <summary>
    ///     Null: this host was never given to a module. One whose module is gone is an error, never null. <paramref name="asker" />: named to the module; null
    ///     is whoever sent the present request, that a job outlives.
    /// </summary>
    public async Task<DockerModule?> OfAsync(DockerHostRow host, AppUser? asker, CancellationToken ct)
    {
        var user = asker ?? users.Current;
        return await keepers.OfAsync(user, _Kind, Record(host.DatacenterId, host.VmId), RecordUse.Read, ct) is { } place ? new DockerModule(modules, orders, user, place) : null;
    }

    /// <summary>For a change that this person, key or job asks for. Null: the client of the core makes it, see <see cref="RecordKeepers.OfAsync" />.</summary>
    public async Task<DockerModule?> ToChangeAsync(AppUser user, DockerHostRow host, RecordUse use, CancellationToken ct) =>
        await keepers.OfAsync(user, _Kind, Record(host.DatacenterId, host.VmId), use, ct) is { } place ? new DockerModule(modules, orders, user, place) : null;

    /// <summary>
    ///     Is this one given to a module? The same error as above when its module is gone. <paramref name="asker" />: of a change, that its module may have
    ///     left to the client of the core (<see cref="ToChangeAsync" />).
    /// </summary>
    public async Task<bool> IsGivenAsync(string datacenterId, int vmId, AppUser? asker, CancellationToken ct) =>
        await keepers.OfAsync(asker ?? users.Current, _Kind, Record(datacenterId, vmId), asker is null ? RecordUse.Read : RecordUse.Change, ct) is not null;

    /// <summary>Several orders of one gesture, see <see cref="RecordKeepers.EnsureSignableAsync" />.</summary>
    public Task EnsureSignableAsync(AppUser user, DockerHostRow host, int count, CancellationToken ct) =>
        keepers.EnsureSignableAsync(user, _Kind, Record(host.DatacenterId, host.VmId), count, ct);

    /// <summary>The orders of one job: several that are signed are refused, only one that is not signed yet is shown. Nothing was started.</summary>
    public async Task<DockerOrders> ReadyAsync(AppUser user, DockerHostRow host, IReadOnlyList<ModuleCallRequest> asked, CancellationToken ct)
    {
        await EnsureSignableAsync(user, host, asked.Count, ct);
        var isSigned = asked.Count == 1 && await modules.IsSignedAsync(user, asked[0], ct);
        var ready = new List<ModuleCallRequest>();
        foreach (var order in asked)
            ready.Add(await orders.ReadyAsync(user, order, isSigned, ct));
        return new DockerOrders(ready, isSigned);
    }

    /// <summary>
    ///     Sends an order of a job and follows it to its end, its lines handed over as they come. Its lines, or why it failed: one whose end nobody knows is
    ///     told so, and is never sent again.
    /// </summary>
    public Task<(IReadOnlyList<string> Lines, string? Error)> CarryOutAsync(AppUser user, ModuleCallRequest order, TimeSpan limit,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct) =>
        FollowedAsync(user, order.Place, () => orders.SendReadyAsync(user, order, ct), limit, onLines, ct);

    /// <summary><see cref="CarryOutAsync" /> for an order that left already.</summary>
    public Task<(IReadOnlyList<string> Lines, string? Error)> CarryOnAsync(AppUser user, DockerWork work, TimeSpan limit, Func<IReadOnlyList<string>, Task> onLines,
        CancellationToken ct) =>
        FollowedAsync(user, work.Place, () => Task.FromResult(work.Answer), limit, onLines, ct);

    private async Task<(IReadOnlyList<string> Lines, string? Error)> FollowedAsync(AppUser user, string place, Func<Task<Answer>> send, TimeSpan limit,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        try
        {
            switch (await send())
            {
                case Answer.Started { Task: var task }:
                    return ((await EndedAsync(user, place, task, limit, onLines, ct)).Lines, null);
                case Answer.Done { Data: { ValueKind: JsonValueKind.Array } data }:
                    var lines = data.EnumerateArray().Select(l => l.ToString()).ToList();
                    await onLines(lines);
                    return (lines, null);
                default:
                    return ([], null);
            }
        }
        catch (ApiException error)
        {
            return ([], ModuleErrors.Told(error));
        }
    }

    /// <summary>All the lines of a work, and what it gave, once it ended well. A module that is away for a moment is asked again: the work goes on there.</summary>
    private async Task<(IReadOnlyList<string> Lines, JsonElement Data)> EndedAsync(AppUser user, string place, string task, TimeSpan limit,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + limit;
        var lines = new List<string>();
        IReadOnlyList<string> last = [];
        while (true)
        {
            if (await StateAsync(user, place, task, ct) is { } work)
            {
                if (Fresh(last, work.Lines) is { Count: > 0 } added)
                {
                    lines.AddRange(added);
                    await onLines(added);
                }

                last = work.Lines;
                if (!work.Running)
                {
                    return work.Result switch
                    {
                        "succeeded" or "warning" => (lines, work.Data),
                        "failed" or "stopped" => throw ModuleErrors.Failed(work.Code ?? "", work.Message ?? ""),
                        _ => throw ModuleErrors.OutcomeUnknown("", work.Message ?? "")
                    };
                }
            }

            if (time.GetUtcNow() >= deadline)
                throw ModuleErrors.OutcomeUnknown("", F(Messages.Docker_Timeout, task, (int)limit.TotalMinutes));
            await Task.Delay(_Pause, time, ct);
        }
    }

    private async Task<WorkRow?> StateAsync(AppUser user, string place, string task, CancellationToken ct)
    {
        try
        {
            return await modules.ReadAsync<WorkRow>(user, place, "task.state", ModuleOrders.Given(new { task }), ct);
        }
        catch (ApiException error) when (IsAway(error))
        {
            return null;
        }
        // It forgot this work, or this host is no longer one of its own: nothing more will ever be said of it.
        catch (ApiException error)
        {
            throw ModuleErrors.OutcomeUnknown("", ModuleErrors.Told(error));
        }
    }

    // For a moment: asked again, it may answer.
    private static bool IsAway(ApiException error) =>
        error.Code is ModuleErrorCodes.Unreachable or ModuleErrorCodes.Busy || error.ModuleCode is "busy" or "expired";

    /// <summary>The lines that were not there before: the module gives its last ones each time.</summary>
    internal static IReadOnlyList<string> Fresh(IReadOnlyList<string> before, IReadOnlyList<string> now)
    {
        var kept = Math.Min(before.Count, now.Count);
        while (kept > 0 && !before.Skip(before.Count - kept).SequenceEqual(now.Take(kept)))
            kept--;
        return [.. now.Skip(kept)];
    }

    /// <summary>
    ///     Of a work that the module goes on with after its answer: its last lines, <paramref name="Data" /> for what a long command gave, and once it ended its
    ///     <paramref name="Result" />, with the <paramref name="Code" /> of the failure that <paramref name="Message" /> tells.
    /// </summary>
    private sealed record WorkRow(bool Running, IReadOnlyList<string> Lines, string? Result = null, string? Message = null, string? Code = null, JsonElement Data = default);

    /// <summary>Runs a command in a container. A long one is a work of the module, followed until its end.</summary>
    public async Task<DockerExecuted> ExecAsync(AppUser user, ModuleCallRequest order, TimeSpan limit, CancellationToken ct)
    {
        var answer = await orders.SendAsync(user, order, ct);
        return ModuleService.Done<DockerExecuted>(answer is Answer.Started { Task: var task }
            ? new Answer.Done((await EndedAsync(user, order.Place, task, limit, _ => Task.CompletedTask, ct)).Data)
            : answer);
    }

    /// <summary>A terminal in a container. Its size is given once it is open: what was signed does not depend on the window. Closed, it ends there too.</summary>
    public async Task<IDockerTerminal> OpenTerminalAsync(ModuleCallRequest order, int columns, int rows, CancellationToken ct)
    {
        var user = users.Current;
        var stream = await modules.OpenAsync(user, order, ct);
        var terminal = new DockerModuleTerminal(stream, () => modules.OutcomeAsync(user, order, stream));
        terminal.Resize(columns, rows);
        return terminal;
    }

    /// <summary>Live logs (<see cref="DockerModule.Follow" />) until the module or the caller ends them. Null, or the reason of a failure.</summary>
    public async Task<string?> FollowAsync(ModuleCallRequest order, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var user = users.Current;
        await using var stream = await modules.OpenAsync(user, order, ct);
        var waiting = new List<byte>();
        while (await stream.ReadAsync(ct) is { } bytes)
        {
            waiting.AddRange(bytes.Span);
            if (WholeLines(waiting) is { Count: > 0 } lines)
                await onLines(lines);
        }

        if (waiting.Count > 0)
            await onLines([Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(waiting))]);
        return FaultOf(await modules.OutcomeAsync(user, order, stream));
    }

    /// <summary>What the module says of an order that it did not do; null: it did.</summary>
    internal static string? FaultOf(Answer answer) => answer switch
    {
        Answer.Failed { Code: var code, Text: var text } => ModuleErrors.Told(ModuleErrors.Failed(code, text)),
        Answer.Refused { Code: var code, Text: var text } => ModuleErrors.Told(ModuleErrors.Failed(ModuleViews.CodeOf(code), text)),
        _ => null
    };

    /// <summary>Takes the lines that are ended out of <paramref name="waiting" />; one that is too long goes as it is.</summary>
    internal static IReadOnlyList<string> WholeLines(List<byte> waiting)
    {
        var end = waiting.LastIndexOf((byte)'\n') + 1;
        if (end == 0 && waiting.Count >= LongestLine)
            end = waiting.Count;
        if (end == 0)
            return [];
        var text = Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(waiting)[..end]);
        waiting.RemoveRange(0, end);
        return [.. (text.EndsWith('\n') ? text[..^1] : text).Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l)];
    }

    private static string Record(string datacenterId, int vmId) => $"{datacenterId}/{vmId.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>A Docker host given to its module: its answers take the shapes that the core already reads.</summary>
/// <param name="modules">The modules.</param>
/// <param name="orders">Their orders, signed when it must be.</param>
/// <param name="user">Who asks.</param>
/// <param name="place">This host, for its module.</param>
internal sealed class DockerModule(ModuleService modules, ModuleOrders orders, AppUser user, string place)
{
    /// <summary>Time that a module gives to one search for updates.</summary>
    private const int _UpdatesSeconds = 110;

    /// <summary>Most lines of a log that a module gives before it goes on live, and at once.</summary>
    private const int _MostLines = 5000;

    private const int _MostLinesAtOnce = 50_000;

    // Of the answers, in the shapes of the module.
    private sealed record HostRows(IReadOnlyList<ContainerRow> Containers, IReadOnlyList<StackRow> Stacks);

    private sealed record ContainerRow(
        string Id, string Name, string Image, string State, string Status, IReadOnlyList<PortRow> Ports, string? Stack = null, string? Service = null,
        double? CpuPercent = null, long? MemoryBytes = null, long? CreatedAt = null, long? ImageCreatedAt = null);

    private sealed record PortRow(int Container, string Protocol, int? Host = null);

    private sealed record StackRow(
        string Name, string Directory, string File, IReadOnlyList<string> Files, int Running, int Total, string State, string? Sha256 = null, string? AppliedSha256 = null);

    private sealed record DiskRow(long Images = 0, long Containers = 0, long Volumes = 0, long BuildCache = 0);

    private sealed record ShownRow(string? Compose = null, string? Env = null, string? Applied = null, NotShownRow? NotShown = null);

    /// <summary>Why a file is not shown at all.</summary>
    private sealed record NotShownRow(string? Compose = null, string? Env = null, string? Applied = null);

    private sealed record CheckedRow(string Image, bool? HasUpdate = null);

    public Task CheckAsync(CancellationToken ct) => AskAsync<JsonElement>("host.check", new { }, ct);

    public async Task<DockerRightsProbe> RightsAsync(CancellationToken ct)
    {
        var read = await AskAsync<Dictionary<string, JsonElement>>("host.rights", new { }, ct);
        return HostRightsRules.ParseDocker(string.Join('\n', read.Where(r => r.Value.ValueKind == JsonValueKind.String).Select(r => $"{r.Key}={r.Value.GetString()}")));
    }

    public async Task<(IReadOnlyList<DockerContainerDto> Containers, IReadOnlyList<DockerStackDto> Stacks)> ReadAsync(bool stats, CancellationToken ct)
    {
        var read = await AskAsync<HostRows>("host.read", new { stats }, ct);
        return ([.. read.Containers.Select(Shown)], [.. read.Stacks.Select(Shown)]);
    }

    public async Task<DockerDiskDto> DiskAsync(CancellationToken ct)
    {
        var read = await AskAsync<DiskRow>("host.disk", new { }, ct);
        return new DockerDiskDto { Images = read.Images, Containers = read.Containers, Volumes = read.Volumes, BuildCache = read.BuildCache };
    }

    /// <param name="images">Those of the host.</param>
    /// <param name="seconds">Given to the registry for each image.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<DockerImageCheck>> UpdatesAsync(IReadOnlyList<string> images, long seconds, CancellationToken ct)
    {
        seconds = Math.Clamp(seconds, 1, 60);
        var checks = new List<DockerImageCheck>();
        foreach (var some in images.Chunk((int)(_UpdatesSeconds / seconds)))
            checks.AddRange((await AskAsync<IReadOnlyList<CheckedRow>>("host.updates", new { images = string.Join('\n', some), seconds }, ct)).Select(Checked));
        return checks;
    }

    public Task<IReadOnlyList<DockerPreviousImage>> ImagesInUseAsync(string stack, CancellationToken ct) =>
        AskAsync<IReadOnlyList<DockerPreviousImage>>("stack.images", new { stack }, ct);

    /// <summary>The end of the log, a little more than <paramref name="most" /> bytes of it.</summary>
    public async Task<string> LogsAsync(string container, int lines, long? since, int most, CancellationToken ct)
    {
        var order = ModuleOrders.Of(place, "container.logs", new { container, lines = Math.Clamp(lines, 1, _MostLinesAtOnce), since });
        await using var stream = await modules.OpenAsync(user, order, ct);
        var read = new List<byte>();
        while (await stream.ReadAsync(ct) is { } bytes)
        {
            read.AddRange(bytes.Span);
            if (read.Count > most * 4L)
                read.RemoveRange(0, read.Count - most * 2);
        }

        return DockerModules.FaultOf(await modules.OutcomeAsync(user, order, stream)) is { } fault
            ? throw ApiException.InvalidState(fault)
            : Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(read));
    }

    /// <summary>Live logs, for <see cref="DockerModules.FollowAsync" />.</summary>
    public ModuleCallRequest Follow(DockerTargetKind kind, string name, int lines)
    {
        lines = Math.Clamp(lines, 1, _MostLines);
        return kind == DockerTargetKind.Stack ? ModuleOrders.Of(place, "stack.follow", new { stack = name, lines }) : ModuleOrders.Of(place, "container.follow", new { container = name, lines });
    }

    /// <summary>For <see cref="DockerModules.OpenTerminalAsync" />.</summary>
    public ModuleCallRequest Terminal(string container) => ModuleOrders.Of(place, "container.terminal", new { container });

    /// <summary>For <see cref="DockerModules.ExecAsync" />.</summary>
    public ModuleCallRequest Exec(string container, string command, long seconds) =>
        ModuleOrders.Of(place, "container.exec", new { container, command, seconds = Math.Clamp(seconds, 1, GuestCommandRules.MaxSeconds) });

    /// <summary>An action on a stack or a container; <paramref name="erases" />: the folder of a stack that nothing uses goes too.</summary>
    public ModuleCallRequest Action(DockerTargetKind kind, string name, DockerAction action, bool erases)
    {
        var verb = action switch
        {
            DockerAction.Start => "start",
            DockerAction.Stop => "stop",
            DockerAction.Restart => "restart",
            DockerAction.Update => "update",
            DockerAction.Remove => erases ? "erase" : "remove",
            DockerAction.Kill => "kill",
            DockerAction.ForceRestart => "force-restart",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };
        return kind == DockerTargetKind.Stack ? ModuleOrders.Of(place, $"stack.{verb}", new { stack = name }) : ModuleOrders.Of(place, $"container.{verb}", new { container = name });
    }

    public ModuleCallRequest Clean() => ModuleOrders.Of(place, "host.clean", new { });

    /// <summary>The images of a stack, without a start.</summary>
    public ModuleCallRequest Pull(string stack) => ModuleOrders.Of(place, "stack.pull", new { stack });

    public ModuleCallRequest Revert(string stack, IEnumerable<DockerPreviousImage> images) =>
        ModuleOrders.Of(place, "stack.revert", new { stack, images = string.Join('\n', images.Select(i => $"{i.Service}|{i.Image}|{i.Id}|{i.Digest}")) });

    /// <summary>The files as they are, signed for themselves: they may hold secrets.</summary>
    public async Task<DockerModuleFiles> FilesAsync(string stack, CancellationToken ct) =>
        ModuleService.Done<DockerModuleFiles>(await orders.SendAsync(user, ModuleOrders.Of(place, "stack.edit", new { stack }), ct));

    /// <summary>The same with each value that may be a secret hidden by the module.</summary>
    public async Task<DockerModuleFiles> ShownFilesAsync(string stack, CancellationToken ct)
    {
        var read = await AskAsync<ShownRow>("stack.files", new { stack }, ct);
        // In place of a file that is not shown at all. Sent back as it is, the module refuses it.
        static string NotShown(string? why, string hidden) => $"# {(why ?? "").ReplaceLineEndings(" ")}\n{hidden}\n";
        return new DockerModuleFiles(read.Compose ?? NotShown(read.NotShown?.Compose, "x-hidden: '***'"), read.Env ?? NotShown(read.NotShown?.Env, "HIDDEN=***"),
            read.Applied ?? (read.NotShown?.Applied is { } why ? NotShown(why, "x-hidden: '***'") : null));
    }

    /// <summary>Checked by Compose, then written over the files that are there.</summary>
    public Task SaveAsync(string stack, string compose, string env, CancellationToken ct) =>
        orders.SendAsync(user, ModuleOrders.Of(place, "stack.save", new { stack, compose, env }), ct);

    /// <summary>A new stack; its images are pulled when it starts.</summary>
    public async Task<DockerWork> CreateAsync(string stack, string compose, string env, bool start, CancellationToken ct) =>
        new(place, await orders.SendAsync(user, ModuleOrders.Of(place, "stack.create", new { stack, compose, env, start }), ct));

    public Task WriteFileAsync(string path, string content, CancellationToken ct) =>
        orders.SendAsync(user, ModuleOrders.Of(place, "host.write-file", new { path, content }), ct);

    private Task<T> AskAsync<T>(string function, object given, CancellationToken ct) => modules.ReadAsync<T>(user, place, function, ModuleOrders.Given(given), ct);

    private static DockerContainerDto Shown(ContainerRow row) => new()
    {
        Id = row.Id, Name = row.Name, Image = row.Image, State = row.State, Status = row.Status, Stack = row.Stack, Service = row.Service,
        Ports = [.. row.Ports.Select(p => new DockerPortDto { HostPort = p.Host, ContainerPort = p.Container, Protocol = p.Protocol })],
        CpuPercent = row.CpuPercent, MemoryBytes = row.MemoryBytes, CreatedAt = At(row.CreatedAt), ImageCreatedAt = At(row.ImageCreatedAt)
    };

    private static DockerStackDto Shown(StackRow row) => new()
    {
        Name = row.Name, Directory = row.Directory, ComposeFile = row.File, ConfigFiles = row.Files, Running = row.Running, Total = row.Total,
        State = row.State switch
        {
            "running" => DockerStackState.Running,
            "partial" => DockerStackState.Partial,
            "stopped" => DockerStackState.Stopped,
            "paused" => DockerStackState.Paused,
            "failed" => DockerStackState.Failed,
            _ => DockerStackState.Empty
        },
        // The module keeps the file that it applied.
        ComposeChanged = row.AppliedSha256 is { } applied && applied != row.Sha256
    };

    // The module only says whether the registry has another image than the host: any two digests that differ say the same to the rules of the core.
    private static DockerImageCheck Checked(CheckedRow row)
    {
        static string digest(char digit) => $"sha256:{new string(digit, 64)}";
        return new DockerImageCheck(row.Image, row.HasUpdate is null ? [] : [digest('0')], row.HasUpdate is { } hasUpdate ? digest(hasUpdate ? '1' : '0') : "");
    }

    // Null out of the calendar.
    private static DateTimeOffset? At(long? seconds) =>
        seconds is { } at && at >= 0 && at <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
}

/// <summary>The files of a stack; <paramref name="Applied" />: the compose file that was applied last, kept by the module.</summary>
internal sealed record DockerModuleFiles(string Compose, string Env, string? Applied = null);

/// <summary>What a command gave in a container; <paramref name="Partial" />: the module cut its text.</summary>
internal sealed record DockerExecuted(int Code, string Text, bool Partial = false, bool TimedOut = false);

/// <summary>A terminal that a module opened. What it was refused for is told by its end.</summary>
internal sealed class DockerModuleTerminal(ModuleStream stream, Func<Task<Answer>> outcome) : IDockerTerminal
{
    // Read and not given yet.
    private ReadOnlyMemory<byte> _Rest;

    /// <summary>Of the module, which checks it.</summary>
    public string HostKey => "";

    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        while (_Rest.IsEmpty)
        {
            if (await stream.ReadAsync(ct) is not { } bytes)
                return DockerModules.FaultOf(await outcome()) is { } fault ? throw ApiException.InvalidState(fault) : 0;
            _Rest = bytes;
        }

        var read = Math.Min(buffer.Length, _Rest.Length);
        _Rest[..read].CopyTo(buffer);
        _Rest = _Rest[read..];
        return read;
    }

    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => stream.WriteAsync(data, ct);

    public void Resize(int columns, int rows) => _ = ResizedAsync(columns, rows);

    public ValueTask DisposeAsync() => stream.DisposeAsync();

    private async Task ResizedAsync(int columns, int rows)
    {
        try
        {
            await stream.ResizeAsync(columns, rows, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // It ended: whoever reads it is told.
        }
    }
}

/// <summary>Who reads what a command wrote on a Docker host, when an answer of a module is given back as it is.</summary>
internal sealed class DockerWorkOutput(ModuleService modules, ModulePlaces places, IInventoryService inventory, IAccessContext access)
{
    /// <summary>What anybody who may ask a module reads of a work: neither its lines nor its answer.</summary>
    private static readonly string[] _OfAnyWork = ["task", "function", "object", "running", "result", "code", "started", "ended", "partial"];

    /// <summary>
    ///     The output goes to whoever may run a command there; to a key, only in the answer of the command that it sent. The others have the state of the work
    ///     alone.
    /// </summary>
    public async Task<Answer> WithoutItAsync(AppUser user, ModuleCallRequest request, Answer answer, CancellationToken ct)
    {
        if (request.Function != "task.state" || answer is not Answer.Done { Data: { ValueKind: JsonValueKind.Object } data }
            || (await modules.PlacesAsync("docker", ct)).All(p => p.Id != request.Place) || await IsReadByAsync(user, request.Place, ct))
            return answer;
        var state = data.EnumerateObject().Where(p => _OfAnyWork.Contains(p.Name)).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        state["isOutputHidden"] = JsonSerializer.SerializeToElement(true);
        return new Answer.Done(JsonSerializer.SerializeToElement(state));
    }

    private async Task<bool> IsReadByAsync(AppUser user, string place, CancellationToken ct)
    {
        if (user.TokenId is not null || (await places.BehindAsync(place, ct)).FirstOrDefault(p => p.Kind == "docker")?.Record.Split('/') is not [var datacenterId, var vm]
            || !int.TryParse(vm, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return false;
        try
        {
            return access.Scope(Capabilities.VmCommand).CoversGuest(datacenterId, vmId, (await inventory.FindGuestAsync(datacenterId, vmId, ct)).Guest.Pool);
        }
        catch (ApiException)
        {
            return false;
        }
    }
}
