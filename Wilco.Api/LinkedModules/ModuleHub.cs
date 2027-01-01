using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Wilco.Api.Data;
using Wilco.Contrats;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>What is asked, by the names that the module declared.</summary>
/// <param name="Place">Identifier of a place.</param>
/// <param name="Function">Name of a function.</param>
/// <param name="Arguments">Judged against its parameters.</param>
/// <param name="By">Who asks.</param>
/// <param name="DryRun">Only the steps.</param>
internal sealed record Wish(string Place, string Function, IReadOnlyDictionary<string, JsonElement> Arguments, By By, bool DryRun = false)
{
    /// <summary>
    ///     Of a change only: called once if its outcome comes when nobody waits for it any more; null: the module never saw the order, or forgot it.
    /// </summary>
    public Action<Answer?>? Late { get; init; }

    public override string ToString() => $"Wish({Function} on {Place})";
}

/// <summary>The link to one module. False: nothing left, and nothing will.</summary>
internal interface IModuleTunnel
{
    Task<bool> SendAsync(Order order, CancellationToken ct);

    /// <summary>Sends an order with its stream. Null: nothing left, and nothing will.</summary>
    Task<IModuleStream?> OpenAsync(Order order, CancellationToken ct);

    Task<bool> AskOutcomeAsync(string number, CancellationToken ct);

    Task<bool> AskHealthAsync(CancellationToken ct);

    void Close(string why);
}

/// <summary>What a module gives by a stream. Disposed, it is closed on both sides.</summary>
internal interface IModuleStream : IAsyncDisposable
{
    /// <summary>Null: the module ended it, or its tunnel did.</summary>
    ValueTask<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken ct);

    /// <summary>What is typed. An <see cref="IOException" /> once it ended.</summary>
    Task WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct);

    /// <summary>The size of the window of a terminal.</summary>
    Task ResizeAsync(int columns, int rows, CancellationToken ct);
}

/// <summary>An order that left with its stream. Disposed, the module stops the work; the outcome of a change then goes to the audit.</summary>
internal sealed class ModuleStream(IModuleStream stream, bool isChange, Func<Task<Answer>> ended, Action leave, CancellationTokenSource longest) : IAsyncDisposable
{
    public bool IsChange { get; } = isChange;

    /// <summary>Null: it ended.</summary>
    public ValueTask<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken ct) => stream.ReadAsync(ct);

    public Task WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct) => stream.WriteAsync(bytes, ct);

    public Task ResizeAsync(int columns, int rows, CancellationToken ct) => stream.ResizeAsync(columns, rows, ct);

    /// <summary>How the order ended, once its stream has: the module says it before it closes the stream.</summary>
    public async Task<Answer> OutcomeAsync()
    {
        await stream.DisposeAsync();
        return await ended();
    }

    public async ValueTask DisposeAsync()
    {
        leave();
        await stream.DisposeAsync();
        longest.Dispose();
    }
}

/// <summary>One opening of a tunnel.</summary>
internal sealed record ModuleSession(string Module, long Number);

/// <summary>What to do with the tunnel after an answer.</summary>
internal enum Received
{
    Taken,

    /// <summary>Not taken: no such order was sent to this module, or not in the declared shape.</summary>
    Fault,

    /// <summary>One fault too many, or not the tunnel in use: close it.</summary>
    Cut
}

/// <summary>What a change asks of the person.</summary>
internal enum ModuleArming
{
    /// <summary>A rehearsal, or a test place.</summary>
    Free,

    /// <summary>Armed on production; signed, where a passkey arms it.</summary>
    Armed,

    /// <summary>What cannot be undone on a production, and what opens root anywhere: always signed, unless the module leaves the arming to the core.</summary>
    Signed
}

/// <summary>What the arming judges, before a change.</summary>
internal sealed record Question(Target Target, IReadOnlyDictionary<string, JsonElement> Arguments, bool DryRun)
{
    public ModuleArming Arming =>
        DryRun ? ModuleArming.Free
        : Target.Function.Root ? ModuleArming.Signed
        : Target.Protection != Protection.Production ? ModuleArming.Free
        : Target.Function.Kind == Kind.Danger ? ModuleArming.Signed
        : ModuleArming.Armed;

    public override string ToString() => $"Question({Target.Function.Name} on {Target.Place})";
}

/// <summary>A module as the screens show it.</summary>
/// <param name="Module">Of the list.</param>
/// <param name="State">Its step.</param>
/// <param name="LastContact">Last message; null: never seen.</param>
/// <param name="ConnectedSince">Null: not connected.</param>
/// <param name="Reach">Before the link: which of its places the module reaches, as it says.</param>
/// <param name="Protections">What is applied to each place.</param>
/// <param name="Health">What was told on this tunnel; a place that is not there is unknown.</param>
/// <param name="Proof">What it asks of a change on a production; null: not told on this tunnel.</param>
/// <param name="Passkeys">Those that it trusts, and those that wait on its server; null: it said nothing of them.</param>
internal sealed record ModuleView(
    Module Module, ModuleState State, DateTimeOffset? LastContact, DateTimeOffset? ConnectedSince, IReadOnlyDictionary<string, bool> Reach,
    IReadOnlyDictionary<string, Protection> Protections, IReadOnlyDictionary<string, Health> Health, ProofBy? Proof,
    ShownPasskeys? Passkeys = null);

/// <summary>
///     The modules, their open tunnels and the orders in flight: the only way to send an order. An answer counts only on the tunnel of the module that the
///     order was for. After a cut nobody knows whether a change was made: its outcome is asked for under the same number, and the order never leaves again.
/// </summary>
/// <param name="store">Keeps the list, which is written before memory changes.</param>
/// <param name="ownHost">Place of the host that runs wilco; null: not known.</param>
/// <param name="time">Clock.</param>
internal sealed class ModuleHub(IModuleStore store, string? ownHost, TimeProvider time) : IDisposable
{
    /// <summary>A change whose outcome is unknown is asked about for this long, as long as a module keeps it.</summary>
    internal static readonly TimeSpan Kept = TimeSpan.FromMinutes(15);

    /// <summary>A stream is cut afterwards: no proof lasts longer.</summary>
    internal static readonly TimeSpan LongestStream = TimeSpan.FromHours(25);

    /// <summary>Orders without an answer, for one module.</summary>
    internal const int MostInFlight = 32;

    /// <summary>Passkeys that a module takes at most, and that are read of each of its lists.</summary>
    internal const int MostPasskeys = 32;

    /// <summary>Longest text of a module that is shown, and longest identifier of a task.</summary>
    internal const int LongestText = 500;

    // Answers that nobody asked for, or out of their shape: the last one cuts the tunnel.
    private const int _Faults = 3;

    // Left to a module that takes nothing any more.
    private static readonly TimeSpan _Frozen = TimeSpan.FromSeconds(20);

    // Added to the time that the function declares. A change waits longer: its module may come back and say how it ended.
    private static readonly TimeSpan _Margin = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _MarginOfAChange = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _HealthWithin = TimeSpan.FromSeconds(10);

    // One change of the list at a time, from its reading to its writing.
    private readonly SemaphoreSlim _Writing = new(1, 1);
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, Live> _Live = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Pending> _Orders = new(StringComparer.Ordinal);
    private readonly HashSet<Revocation> _Revocations = [];
    private readonly Dictionary<string, DateTimeOffset> _Seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyDictionary<string, bool>> _Reach = new(StringComparer.Ordinal);
    private long _Sessions;

    // Never modified in place: replaced once written.
    private volatile Registry? _Registry;

    private sealed class Live(long number, DateTimeOffset since, IModuleTunnel tunnel)
    {
        public long Number { get; } = number;
        public DateTimeOffset Since { get; } = since;
        public IModuleTunnel Tunnel { get; } = tunnel;
        public int Faults { get; set; }
        public IReadOnlyDictionary<string, Health>? Health { get; set; }

        /// <summary>Null: not told yet.</summary>
        public ProofBy? Proof { get; set; }

        public ShownPasskeys? Passkeys { get; set; }

        /// <summary>Ends when the health asked for last is told.</summary>
        public TaskCompletionSource Told { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>An arming to take back, until the module says it is done.</summary>
    private sealed record Revocation(string Module, Proof.Armed Proof, By By);

    private abstract record Ending
    {
        public sealed record Said(Answer Answer) : Ending;

        /// <summary>The module never saw the order, or forgot it.</summary>
        public sealed record NotKnown : Ending;

        public sealed record Unreadable : Ending;

        public sealed record Lost : Ending;
    }

    private sealed class Pending(string module, Shape shape, bool isChange, DateTimeOffset sent, Action<Answer?>? late, bool isStream = false)
    {
        public string Module { get; } = module;
        public bool IsChange { get; } = isChange;
        public DateTimeOffset Sent { get; } = sent;

        /// <summary>Forgotten then.</summary>
        public DateTimeOffset Until { get; set; } = sent + (isStream ? LongestStream + Kept : Kept);

        public TaskCompletionSource<Ending> Waits { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsOver { get; private set; }

        /// <summary>Nobody waits any more: the outcome goes to the audit.</summary>
        public bool IsAlone { get; set; }

        /// <summary>In the declared shape? What went through a stream is not in the answer.</summary>
        public bool Takes(Answer answer) => isStream && answer is Answer.Done { Data: var data } ? data.ValueKind == JsonValueKind.Null : answer.Fits(shape);

        /// <summary>To its caller, or to the audit if nobody waits. Once. Gives what is left to call, outside the lock.</summary>
        public Action? End(Ending ending)
        {
            if (IsOver)
                return null;
            IsOver = true;
            if (!IsAlone)
            {
                Waits.TrySetResult(ending);
                return null;
            }

            return !IsChange || late is null || ending is Ending.Lost ? null : () => late((ending as Ending.Said)?.Answer);
        }
    }

    /// <summary>Changes the list: kept first, then in force. A refusal changes nothing.</summary>
    public async Task<T> ChangeAsync<T>(Func<Registry, T> work, CancellationToken ct)
    {
        await _Writing.WaitAsync(ct);
        try
        {
            var registry = (_Registry ?? await LoadAsync(ct)).Copy();
            registry.ForgetExpired(time.GetUtcNow());
            var value = work(registry);
            await store.SaveAsync(registry.All, ct);
            _Registry = registry;
            return value;
        }
        finally
        {
            _Writing.Release();
        }
    }

    public Task ChangeAsync(Action<Registry> work, CancellationToken ct) => ChangeAsync(registry =>
    {
        work(registry);
        return true;
    }, ct);

    /// <summary>
    ///     Links an invited module. The one that it replaces is cut at once, and not known any more: the caller then revokes its certificate.
    /// </summary>
    public async Task LinkAsync(string id, string certified, Acceptance acceptance, CancellationToken ct)
    {
        var old = (await ReadyAsync(ct)).Known(id)?.Invitation?.Replaces;
        if (old is not null)
            Cut(old, "module replaced");
        await ChangeAsync(registry => registry.Link(id, certified, acceptance), ct);
        // Opened again in between.
        if (old is not null)
            Cut(old, "module replaced");
    }

    /// <summary>Cuts it at once, whatever the store says next: its certificate is revoked by the caller, before.</summary>
    public async Task<Module> RemoveAsync(string id, CancellationToken ct)
    {
        Cut(id, "module removed");
        var removed = await ChangeAsync(registry => registry.Remove(id), ct);
        // Opened again in between.
        Cut(id, "module removed");
        return removed;
    }

    /// <summary>
    ///     A module that proved who it is opened its tunnel. Refused: close it; the list then says why. Its changes without an outcome are asked about.
    /// </summary>
    public async Task<ModuleSession> OpenedAsync(string id, Declaration declaration, IModuleTunnel tunnel, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        try
        {
            await ChangeAsync(registry =>
            {
                registry.Declare(id, declaration);
                registry.Note(id, now, null);
            }, ct);
        }
        catch (ModuleRefusedException refused) when (refused.Code != ModuleErrorCodes.Unknown)
        {
            await ChangeAsync(registry =>
            {
                if (registry.Known(id) is not null)
                    registry.Note(id, now, Registry.Plain(refused.Message, LongestText));
            }, ct);
            throw;
        }

        ModuleSession session;
        List<string> asked;
        List<Revocation> taken;
        IModuleTunnel? previous;
        List<Action> late;
        lock (_Lock)
        {
            // Removed meanwhile.
            _ = _Registry!.Find(id);
            ForgetOld(now);
            session = new ModuleSession(id, ++_Sessions);
            previous = _Live.GetValueOrDefault(id)?.Tunnel;
            _Live[id] = new Live(session.Number, now, tunnel);
            late = Lose(id, forGood: false);
            _Seen[id] = now;
            _Revocations.RemoveWhere(r => r.Proof.End <= now.ToUnixTimeSeconds());
            taken = [.. _Revocations.Where(r => r.Module == id)];
            asked = [.. _Orders.Where(o => o.Value.Module == id && !o.Value.IsOver).Select(o => o.Key)];
        }

        previous?.Close("replaced by a new one");
        late.ForEach(tell => tell());
        foreach (var number in asked)
        {
            using var frozen = new CancellationTokenSource(_Frozen, time);
            // Not asked: the next opening will.
            await tunnel.AskOutcomeAsync(number, frozen.Token);
        }

        foreach (var one in taken)
            await TakeBackAsync(tunnel, one);

        return session;
    }

    /// <summary>The tunnel ended. What it was told is not shown as fresh any more.</summary>
    public async Task ClosedAsync(ModuleSession session, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<Action> late;
        lock (_Lock)
        {
            if (Current(session) is not { } live)
                return;
            _Live.Remove(session.Module);
            live.Told.TrySetResult();
            _Seen[session.Module] = now;
            late = Lose(session.Module, forGood: false);
        }

        late.ForEach(tell => tell());
        await ChangeAsync(registry =>
        {
            if (registry.Known(session.Module) is { } module)
                registry.Note(module.Id, now, module.LastError);
        }, ct);
    }

    /// <summary>Outcome of an order, sent by itself or asked for. Null: the module does not know this number.</summary>
    public Received Answered(ModuleSession session, string number, Answer? answer)
    {
        Action? late;
        Received received;
        lock (_Lock)
        {
            if (Current(session) is not { } live)
                return Received.Cut;
            _Seen[session.Module] = time.GetUtcNow();
            if (!_Orders.TryGetValue(number, out var order) || order.Module != session.Module)
                return Fault(live);
            // Sent by itself and asked for: the first one counts.
            if (order.IsOver)
                return Received.Taken;
            var said = answer is null ? null : Quoted(answer);
            var isSound = answer is null || (said is not null && order.Takes(said));
            late = order.End(answer is null ? new Ending.NotKnown() : isSound ? new Ending.Said(said!) : new Ending.Unreadable());
            received = isSound ? Received.Taken : Fault(live);
        }

        late?.Invoke();
        return received;
    }

    /// <summary>Health of its own places only, and the proof that it asks.</summary>
    public Received ToldHealth(ModuleSession session, AllHealth told)
    {
        lock (_Lock)
        {
            if (Current(session) is not { } live || _Registry!.Known(session.Module) is not { } module)
                return Received.Cut;
            _Seen[session.Module] = time.GetUtcNow();
            if (told.Places.Any(h => h.Value is null || module.Declared.Places.All(p => p.Id != h.Key)))
                return Fault(live);
            live.Proof = told.Proof;
            live.Passkeys = told.Passkeys is { } passkeys ? new ShownPasskeys(passkeys.Fixed, Quoted(passkeys.Trusted), Quoted(passkeys.Waiting)) : null;
            live.Health = told.Places.ToDictionary(h => h.Key, h => Quoted(h.Value));
            live.Told.TrySetResult();
            return Received.Taken;
        }
    }

    /// <summary>What an invited module reaches while it waits. Shown only.</summary>
    public async Task ToldReachAsync(string id, IReadOnlyDictionary<string, bool> reach, CancellationToken ct)
    {
        var registry = await ReadyAsync(ct);
        lock (_Lock)
        {
            foreach (var gone in _Reach.Keys.Where(known => registry.Known(known) is not { IsLinked: false }).ToList())
                _Reach.Remove(gone);
            if (registry.Known(id) is { } module)
                _Reach[id] = reach.Where(r => module.Declared.Places.Any(p => p.Id == r.Key)).ToDictionary();
        }
    }

    /// <summary>Asks the module, then shows it. A module that does not answer in time leaves its places unknown.</summary>
    public async Task<ModuleView> HealthAsync(string id, CancellationToken ct)
    {
        (await ReadyAsync(ct)).Find(id);
        IModuleTunnel? tunnel = null;
        var told = Task.CompletedTask;
        lock (_Lock)
        {
            if (_Live.TryGetValue(id, out var live))
            {
                live.Health = null;
                if (live.Told.Task.IsCompleted)
                    live.Told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                (tunnel, told) = (live.Tunnel, live.Told.Task);
            }
        }

        if (tunnel is not null)
        {
            using var within = new CancellationTokenSource(_HealthWithin, time);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, within.Token);
            try
            {
                if (await tunnel.AskHealthAsync(both.Token))
                    await told.WaitAsync(both.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Its places stay unknown.
            }
        }

        return await FindAsync(id, ct);
    }

    /// <summary>The proof that the module of <paramref name="target" /> asks on a production, as it says; asked for if it was not told on this tunnel.</summary>
    public async Task<ProofBy> ProofByAsync(Target target, CancellationToken ct)
    {
        if (Told() is { } known)
            return known;
        await HealthAsync(target.Module, ct);
        return Told() ?? throw Unreachable(target);

        ProofBy? Told()
        {
            lock (_Lock)
                return _Live.GetValueOrDefault(target.Module)?.Proof;
        }
    }

    /// <summary>Takes an arming back before its end. A module that is off, or that does not say it is done, is told again when it comes back.</summary>
    public async Task RevokeAsync(string module, Proof.Armed proof, By by)
    {
        var taken = new Revocation(module, proof, by);
        IModuleTunnel? tunnel;
        lock (_Lock)
        {
            _Revocations.Add(taken);
            tunnel = _Live.GetValueOrDefault(module)?.Tunnel;
        }

        if (tunnel is not null)
            await TakeBackAsync(tunnel, taken);
    }

    /// <summary>
    ///     Sends an order that no module declares, which nobody signs and which may be sent again: the passkeys of the core. False: not told, or not done.
    /// </summary>
    public async Task<bool> TellAsync(string module, string function, IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken ct)
    {
        IModuleTunnel? tunnel;
        lock (_Lock)
            tunnel = _Live.GetValueOrDefault(module)?.Tunnel;
        var pending = new Pending(module, Shape.Values, false, time.GetUtcNow(), null);
        if (tunnel is null || !await SendOwnAsync(tunnel, pending, module, new By(Product.Id, Product.Id, null, null), function, arguments))
            return false;
        try
        {
            return await pending.Waits.Task.WaitAsync(_HealthWithin, time, ct) is Ending.Said { Answer: Answer.Done };
        }
        catch (TimeoutException)
        {
            lock (_Lock)
                pending.IsAlone = true;
            return false;
        }
    }

    public async Task<IReadOnlyList<ModuleView>> AllAsync(CancellationToken ct)
    {
        var registry = await ReadyAsync(ct);
        var now = time.GetUtcNow();
        lock (_Lock)
            return [.. registry.All.Where(m => !m.IsExpired(now)).Select(m => View(registry, m))];
    }

    public async Task<ModuleView> FindAsync(string id, CancellationToken ct)
    {
        var registry = await ReadyAsync(ct);
        lock (_Lock)
            return View(registry, registry.Find(id));
    }

    /// <summary>Judged before the signature is asked for: see <see cref="Registry.CheckAcceptance" />.</summary>
    public async Task CheckAcceptanceAsync(string id, Acceptance acceptance, CancellationToken ct) => (await ReadyAsync(ct)).CheckAcceptance(id, acceptance);

    /// <summary>The one function that a wish names, if it may be asked now with these arguments.</summary>
    public async Task<Target> CheckAsync(Wish wish, CancellationToken ct)
    {
        await ReadyAsync(ct);
        lock (_Lock)
            return Check(wish);
    }

    /// <summary>
    ///     With <see cref="OpenAsync" />, the only way to send an order. <paramref name="judge" />: the arming, asked for every change, on a test place too; it refuses by an exception of
    ///     its own, or gives what the person signed, for the module to check it again.
    /// </summary>
    public async Task<Answer> CallAsync(Wish wish, Func<Question, Task<Proof?>> judge, CancellationToken ct)
    {
        // Before the arming: a refusal must use up nothing of what was signed.
        var target = await CheckAsync(wish, ct);
        if (!wish.DryRun && target.Function.Result is Shape.Terminal or Shape.File)
            throw new ModuleRefusedException(ModuleErrorCodes.NeedsStream);
        var proof = await JudgedAsync(target, wish, judge);
        // What changes something is waited for to the end, even if its caller left: its outcome is written.
        if (IsChange(target))
            ct = CancellationToken.None;
        var (number, pending) = await LeaveAsync(target, wish, proof, false, (tunnel, order, until) => tunnel.SendAsync(order, until), ct);
        return await EndedAsync(target, number, pending, TimeSpan.FromSeconds(target.Function.Seconds) + (IsChange(target) ? _MarginOfAChange : _Margin), ct);
    }

    /// <summary>
    ///     <see cref="CallAsync" /> for an order whose bytes come by a stream, which the caller disposes. A refusal of the module comes as the outcome of a stream
    ///     that ends at once.
    /// </summary>
    public async Task<ModuleStream> OpenAsync(Wish wish, Func<Question, Task<Proof?>> judge, CancellationToken ct)
    {
        var target = await CheckAsync(wish, ct);
        if (wish.DryRun || target.Function.Result is not (Shape.Terminal or Shape.File or Shape.Log))
            throw new ModuleRefusedException(ModuleErrorCodes.BadArgument, "this function has no stream");
        var proof = await JudgedAsync(target, wish, judge);
        IModuleStream? stream = null;
        var (number, pending) = await LeaveAsync(target, wish, proof, true,
            async (tunnel, order, until) => (stream = await tunnel.OpenAsync(order, until)) is not null, ct);
        var opened = stream!;
        var longest = new CancellationTokenSource(LongestStream, time);
        longest.Token.Register(() => _ = opened.DisposeAsync().AsTask());
        return new ModuleStream(opened, pending.IsChange, () => EndedAsync(target, number, pending, _MarginOfAChange, CancellationToken.None), () =>
        {
            lock (_Lock)
                pending.IsAlone = true;
        }, longest);
    }

    public void Dispose() => _Writing.Dispose();

    private static bool IsChange(Target target) => target.Function.Kind != Kind.Read || target.Function.Root;

    private static async Task<Proof?> JudgedAsync(Target target, Wish wish, Func<Question, Task<Proof?>> judge) =>
        IsChange(target) ? await judge(new Question(target, wish.Arguments, wish.DryRun)) : null;

    /// <summary>The order, written down before it leaves. One that does not leave is an error.</summary>
    private async Task<(string Number, Pending Pending)> LeaveAsync(
        Target target, Wish wish, Proof? proof, bool isStream, Func<IModuleTunnel, Order, CancellationToken, Task<bool>> leave, CancellationToken ct)
    {
        var number = NumeroOrdre.Nouveau();
        var now = time.GetUtcNow();
        // The steps of a rehearsal are lines, whatever the function gives.
        var pending = new Pending(target.Module, wish.DryRun ? Shape.Log : target.Function.Result, IsChange(target), now, wish.Late, isStream);
        IModuleTunnel tunnel;
        lock (_Lock)
        {
            ForgetOld(now);
            // What was judged must still be what is sent.
            if (!Check(wish).IsSame(target))
                throw new ModuleRefusedException(ModuleErrorCodes.DeclarationChanged);
            tunnel = _Live[target.Module].Tunnel;
            _Orders.Add(number, pending);
        }

        var issued = now.ToUnixTimeSeconds();
        var order = new Order(ModuleContract.Number, number, issued, issued + (long)Order.Lasts.TotalSeconds, target.Module, wish.Place, wish.By, wish.Function,
            target.Function.Version, wish.Arguments, wish.DryRun, proof);
        var hasLeft = false;
        try
        {
            using var frozen = new CancellationTokenSource(_Frozen, time);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, frozen.Token);
            hasLeft = await leave(tunnel, order, both.Token);
        }
        finally
        {
            if (!hasLeft)
                lock (_Lock)
                    _Orders.Remove(number);
        }

        return hasLeft ? (number, pending) : throw Unreachable(target);
    }

    private async Task<Answer> EndedAsync(Target target, string number, Pending pending, TimeSpan limit, CancellationToken ct)
    {
        Ending ending;
        try
        {
            ending = await pending.Waits.Task.WaitAsync(limit, time, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            lock (_Lock)
            {
                pending.IsAlone = true;
                // It came at this very moment.
                ending = pending.Waits.Task is { IsCompletedSuccessfully: true, Result: var said } ? said : new Ending.Lost();
            }

            if (ending is Ending.Lost && ex is OperationCanceledException)
                throw;
        }

        return ending switch
        {
            Ending.Said { Answer: var answer } => answer,
            Ending.Unreadable => throw new ModuleRefusedException(ModuleErrorCodes.BadAnswer) { Number = number },
            // A read without an answer changes nothing: it may be asked again.
            _ when !pending.IsChange => throw Unreachable(target),
            _ => throw new ModuleRefusedException(ModuleErrorCodes.OutcomeUnknown) { Number = number }
        };
    }

    private async Task<Registry> LoadAsync(CancellationToken ct) => _Registry = new Registry(await store.AllAsync(ct), ownHost);

    private async ValueTask<Registry> ReadyAsync(CancellationToken ct)
    {
        if (_Registry is { } registry)
            return registry;
        await _Writing.WaitAsync(ct);
        try
        {
            return _Registry ?? await LoadAsync(ct);
        }
        finally
        {
            _Writing.Release();
        }
    }

    private void Cut(string id, string why)
    {
        List<Action> late;
        Live? live;
        lock (_Lock)
        {
            _Live.Remove(id, out live);
            late = Lose(id, forGood: true);
        }

        live?.Told.TrySetResult();
        live?.Tunnel.Close(why);
        late.ForEach(tell => tell());
    }

    private Live? Current(ModuleSession session) => _Live.TryGetValue(session.Module, out var live) && live.Number == session.Number ? live : null;

    // It only takes away, so it has no proof and nobody accepts it.
    private async Task TakeBackAsync(IModuleTunnel tunnel, Revocation taken)
    {
        var pending = new Pending(taken.Module, Shape.Values, true, time.GetUtcNow(), answer =>
        {
            if (answer is not Answer.Done)
                return;
            lock (_Lock)
                _Revocations.Remove(taken);
        }) { IsAlone = true };
        var arguments = new Dictionary<string, JsonElement>
        {
            ["scope"] = JsonSerializer.SerializeToElement(taken.Proof.Arming), ["end"] = JsonSerializer.SerializeToElement(taken.Proof.End)
        };
        await SendOwnAsync(tunnel, pending, taken.Proof.Place, taken.By, ModuleContract.Revoke, arguments);
    }

    // An order of the contract itself, without a proof. False: it did not leave.
    private async Task<bool> SendOwnAsync(
        IModuleTunnel tunnel, Pending pending, string place, By by, string function, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var number = NumeroOrdre.Nouveau();
        lock (_Lock)
            _Orders.Add(number, pending);
        var issued = pending.Sent.ToUnixTimeSeconds();
        using var frozen = new CancellationTokenSource(_Frozen, time);
        if (await tunnel.SendAsync(new Order(ModuleContract.Number, number, issued, issued + (long)Order.Lasts.TotalSeconds, pending.Module, place, by, function, 1,
                arguments, false, null), frozen.Token))
            return true;
        lock (_Lock)
            _Orders.Remove(number);
        return false;
    }

    // The orders of a tunnel that ended: a read is lost, a change waits for its outcome, unless its module is gone for good.
    private List<Action> Lose(string id, bool forGood)
    {
        var mine = _Orders.Values.Where(o => o.Module == id).ToList();
        // A stream ends with its tunnel.
        var until = time.GetUtcNow() + Kept;
        foreach (var order in mine.Where(o => o.Until > until))
            order.Until = until;
        return [.. mine.Where(o => forGood || !o.IsChange).Select(o => o.End(new Ending.Lost())).OfType<Action>()];
    }

    private void ForgetOld(DateTimeOffset now)
    {
        foreach (var old in _Orders.Where(o => now > o.Value.Until).Select(o => o.Key).ToList())
            _Orders.Remove(old);
    }

    private static Received Fault(Live live) => ++live.Faults >= _Faults ? Received.Cut : Received.Fault;

    private Target Check(Wish wish)
    {
        var target = _Registry!.TargetOf(wish.Place, wish.Function);
        if (target.Function.FaultOf(wish.Arguments) is { } fault)
            throw new ModuleRefusedException(ModuleErrorCodes.BadArgument, fault);
        if (wish.By.Key is not null && (target.Function.Root || target.Function.Keys is false || ModuleContract.IsOfModule(target.Function.Name)))
            throw new ModuleRefusedException(ModuleErrorCodes.RootByKey);
        if (!_Live.ContainsKey(target.Module))
            throw Unreachable(target);
        // A read that nobody waits for any more takes no place.
        if (_Orders.Values.Count(o => o.Module == target.Module && !o.IsOver && (o.IsChange || !o.IsAlone)) >= MostInFlight)
            throw new ModuleRefusedException(ModuleErrorCodes.Busy);
        return target;
    }

    private ModuleRefusedException Unreachable(Target target)
    {
        lock (_Lock)
            return new ModuleRefusedException(ModuleErrorCodes.Unreachable, target.ModuleName)
            {
                Since = _Registry!.Known(target.Module) is { } module ? LastContact(module) : null
            };
    }

    private DateTimeOffset? LastContact(Module module) => _Seen.TryGetValue(module.Id, out var seen) ? seen : module.LastContact;

    private ModuleView View(Registry registry, Module module)
    {
        var live = _Live.GetValueOrDefault(module.Id);
        var state = module.Invitation is { } invitation ? invitation.Request is null ? ModuleState.Invited : ModuleState.AwaitsLink
            : live is null ? ModuleState.Unreachable
            : module.Accepted.Functions.Count == 0 ? ModuleState.AwaitsAcceptance
            : ModuleState.Reachable;
        return new ModuleView(module, state, LastContact(module), live?.Since, _Reach.GetValueOrDefault(module.Id) ?? new Dictionary<string, bool>(),
            module.Declared.Places.ToDictionary(p => p.Id, p => registry.ProtectionOf(module, p.Id)), live?.Health ?? new Dictionary<string, Health>(),
            live?.Proof, live?.Passkeys);
    }

    // Without a fingerprint of the right form, a passkey is none: the page puts it in a command to paste.
    private static List<ShownPasskey> Quoted(IReadOnlyList<ShownPasskey> passkeys) =>
    [
        .. passkeys.Where(p => p is not null && Digests.IsPasskey(p.Fingerprint)).Take(MostPasskeys).Select(p => p with
        {
            Person = Registry.Plain(p.Person, ModuleContract.LongestLabel), Name = Registry.Plain(p.Name, ModuleContract.LongestLabel)
        })
    ];

    // Texts of the module as wilco shows them; null for an identifier of a task that is none.
    private static Answer? Quoted(Answer answer) => answer switch
    {
        Answer.Started { Task: var task } => task.Length > 0 && Registry.Plain(task, LongestText) == task ? answer : null,
        Answer.Refused refused => refused with { Text = Registry.Plain(refused.Text, LongestText) },
        Answer.Failed failed => new Answer.Failed(Registry.Plain(failed.Code, ModuleContract.LongestName), Registry.Plain(failed.Text, LongestText)),
        _ => answer
    };

    private static Health Quoted(Health health) => health switch
    {
        Health.Up { Version: { } version } => new Health.Up(Registry.Plain(version, ModuleContract.LongestLabel)),
        Health.Down { Why: var why } => new Health.Down(Registry.Plain(why, LongestText)),
        Health.NeedsSecret { Missing: var missing } =>
            new Health.NeedsSecret([.. missing.Take(ModuleContract.MostParameters).Select(name => Registry.Plain(name ?? "", ModuleContract.LongestName))]),
        _ => health
    };
}
