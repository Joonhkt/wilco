using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using Wilco.Api.Tests.Support;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>Modules "dns" and "other", linked, nothing declared; the far end of a tunnel is only a list of what it received.</summary>
internal sealed class ModuleHouse : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 25, 20, 0, 0, TimeSpan.Zero);

    public ModuleHouse()
    {
        Store = new Kept([Linked("dns", "Our DNS"), Linked("other", "Other")]);
        Hub = new ModuleHub(Store, "the-host", Time);
    }

    public SteppedTimeProvider Time { get; } = new(Start);
    public Kept Store { get; }
    public ModuleHub Hub { get; }

    public void Dispose() => Hub.Dispose();

    internal sealed class Kept(IReadOnlyCollection<Module> modules) : IModuleStore
    {
        public IReadOnlyCollection<Module> Modules { get; private set; } = modules;

        public Task<IReadOnlyList<Module>> AllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Module>>([.. Modules]);

        public Task SaveAsync(IReadOnlyCollection<Module> modules, CancellationToken ct)
        {
            Modules = [.. modules];
            return Task.CompletedTask;
        }
    }

    internal sealed class Far : IModuleTunnel
    {
        private readonly Lock _Lock = new();
        private readonly List<Order> _Orders = [];

        public List<string> Asked { get; } = [];
        public List<string> Closed { get; } = [];

        public int Received
        {
            get
            {
                lock (_Lock)
                    return _Orders.Count;
            }
        }

        public Task<bool> SendAsync(Order order, CancellationToken ct)
        {
            lock (_Lock)
                _Orders.Add(order);
            return Task.FromResult(true);
        }

        /// <summary>The streams opened, each on its order.</summary>
        public List<FarStream> Streams { get; } = [];

        public Task<IModuleStream?> OpenAsync(Order order, CancellationToken ct)
        {
            var stream = new FarStream();
            Streams.Add(stream);
            lock (_Lock)
                _Orders.Add(order);
            return Task.FromResult<IModuleStream?>(stream);
        }

        public Task<bool> AskOutcomeAsync(string number, CancellationToken ct)
        {
            Asked.Add(number);
            return Task.FromResult(true);
        }

        /// <summary>What it does when its health is asked.</summary>
        public Action? OnHealth { get; set; }

        public Task<bool> AskHealthAsync(CancellationToken ct)
        {
            OnHealth?.Invoke();
            return Task.FromResult(true);
        }

        public void Close(string why) => Closed.Add(why);

        /// <summary>Waits until that many orders came, and gives the last one.</summary>
        public async Task<Order> OrderAsync(int count = 1)
        {
            for (var i = 0; i < 1000 && Received < count; i++)
                await Task.Delay(5);
            lock (_Lock)
                return _Orders[count - 1];
        }
    }

    /// <summary>What a module writes on a stream, until it ends it or the core closes it.</summary>
    internal sealed class FarStream : IModuleStream
    {
        private readonly Channel<ReadOnlyMemory<byte>> _Written = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();

        public bool IsClosed { get; private set; }

        public FarStream Write(string text)
        {
            _Written.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
            return this;
        }

        public void End() => _Written.Writer.TryComplete();

        public async ValueTask<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken ct) =>
            await _Written.Reader.WaitToReadAsync(ct) && _Written.Reader.TryRead(out var bytes) ? bytes : default(ReadOnlyMemory<byte>?);

        /// <summary>What the core sent, a size as "120x40".</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> Typed { get; } = new();

        /// <summary>Done with what was typed.</summary>
        public Action<string>? OnTyped { get; set; }

        public Task WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
        {
            var text = Encoding.UTF8.GetString(bytes.Span);
            Typed.Enqueue(text);
            OnTyped?.Invoke(text);
            return Task.CompletedTask;
        }

        public Task ResizeAsync(int columns, int rows, CancellationToken ct)
        {
            Typed.Enqueue($"{columns}x{rows}");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsClosed = true;
            End();
            return ValueTask.CompletedTask;
        }
    }

    public static Function Function(string name, Kind kind) => new(name, 1, kind, 5, [new Parameter("record", new Accepts.Text(20))], Shape.Values);

    public static Declaration Declaration(string place, Protection protection) => new("dns-example", "Example", "1.2.0", [new Place(place, "Main DNS", protection)],
        [Function("record.list", Kind.Read), Function("record.add", Kind.Change), Function("record.delete", Kind.Danger)]);

    /// <summary>All that is declared.</summary>
    public static Acceptance AllOf(Declaration declaration, string? request = null) => new(request,
        declaration.Functions.ToDictionary(f => f.Name, f => new Yes(f.Version, f.Kind, f.Root, Digests.OfFunction(f))),
        [.. declaration.Places.Where(p => p.Protection == Protection.Test).Select(p => p.Id)]);

    /// <summary>The same, with another choice for one function; null: left out.</summary>
    public static Acceptance With(Acceptance acceptance, string function, Func<Yes, Yes>? change)
    {
        var functions = acceptance.Functions.ToDictionary();
        if (change is null)
            functions.Remove(function);
        else
            functions[function] = change(functions[function]);
        return acceptance with { Functions = functions };
    }

    public static Declaration Changed(Declaration declaration, int function, Func<Function, Function> change) =>
        declaration with { Functions = [.. declaration.Functions.Select((f, i) => i == function ? change(f) : f)] };

    public static Module Linked(string id, string name) => new(id, name, new Origin(null, "", null), null, Contrats.Modules.Declaration.Empty, Acceptance.Nothing,
        new Dictionary<string, string>(), new Dictionary<string, Floor>());

    public static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    public static Wish Wish(string function, string? key = null) =>
        new("dns-1", function, new Dictionary<string, JsonElement> { ["record"] = Json("\"www\"") }, new By("ana", "ana@example.com", null, key));

    public static Answer Done(string data = """{"ok":true}""") => new Answer.Done(Json(data));

    public async Task<(Far Far, ModuleSession Session)> OpenAsync(string id, Declaration declaration)
    {
        var far = new Far();
        return (far, await Hub.OpenedAsync(id, declaration, far, CancellationToken.None));
    }

    /// <summary>"dns" open, with all its functions accepted.</summary>
    public static async Task<(ModuleHouse House, Far Far, ModuleSession Session)> ReadyAsync(Protection protection)
    {
        var house = new ModuleHouse();
        var declared = Declaration("dns-1", protection);
        var (far, session) = await house.OpenAsync("dns", declared);
        await house.AcceptAsync(AllOf(declared));
        return (house, far, session);
    }

    public Task AcceptAsync(Acceptance acceptance) => Hub.ChangeAsync(registry => registry.Accept("dns", acceptance), CancellationToken.None);

    /// <summary>Called by somebody who is armed.</summary>
    public Task<Answer> CallAsync(Wish wish) => Hub.CallAsync(wish, _ => Task.FromResult<Proof?>(null), CancellationToken.None);

    public Task<Answer> CallAsync(string function) => CallAsync(Wish(function));

    public Task<ModuleView> DnsAsync() => Hub.FindAsync("dns", CancellationToken.None);

    /// <summary>Code of the refusal; null: accepted.</summary>
    public static async Task<string?> RefusalOf(Task call)
    {
        try
        {
            await call.WaitAsync(TimeSpan.FromSeconds(30));
            return null;
        }
        catch (ModuleRefusedException refused)
        {
            return refused.Code;
        }
    }

    public static string? RefusalOf(Action change)
    {
        try
        {
            change();
            return null;
        }
        catch (ModuleRefusedException refused)
        {
            return refused.Code;
        }
    }
}
