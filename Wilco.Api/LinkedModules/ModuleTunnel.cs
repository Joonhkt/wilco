using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Flux;
using Wilco.Contrats;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>Frames of contract 3. Those of the connectors keep their own list, and refuse what is only here.</summary>
internal enum ModuleFrame : byte
{
    Hello = 1,
    Order = 2,
    Outcome = 4,
    AskOutcome = 5,
    AskedOutcome = 6,
    Data = 7,
    Close = 8,
    Credit = 9,
    Renew = 10,
    Certificate = 11,
    KeyAnnouncement = 12,
    AskHealth = 13,
    Health = 14
}

/// <summary>
///     Tunnel of one module: orders are signed and frames are read here, <see cref="ModuleHub" /> decides what leaves and what an answer is worth. A frame out
///     of the contract ends the tunnel: nothing is guessed.
/// </summary>
internal sealed class ModuleTunnel(WebSocket socket, ClesCoeur keys, TimeProvider time, ILogger logger) : IModuleTunnel, IAsyncDisposable
{
    /// <summary>Largest frame, header included.</summary>
    internal const int Largest = Trame.TailleMaxDefaut;

    // Most bytes of a refused module read before it is cut.
    private const int _MostUnheard = 4 * Largest;

    // Given to a frame that began to leave.
    private static readonly TimeSpan _Frozen = TimeSpan.FromSeconds(20);

    private readonly SemaphoreSlim _Sending = new(1, 1);
    private readonly CancellationTokenSource _Ended = new();

    // Core keys already announced here.
    private readonly HashSet<EnveloppeSignee> _Told = [];

    private MultiplexeurFlux? _Channels;

    // The last one opened. Never used twice on a tunnel.
    private uint _LastChannel = Trame.CanalOrdres;

    private MultiplexeurFlux Channels => LazyInitializer.EnsureInitialized(ref _Channels, () => new MultiplexeurFlux(LeaveAsync));

    private sealed class Stream(CanalFlux channel) : IModuleStream
    {
        private readonly SemaphoreSlim _Leaving = new(1, 1);

        public async ValueTask<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken ct) => (await channel.RecevoirAsync(ct))?.Octets;

        public Task WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct) => LeaveAsync(bytes, false, ct);

        public Task ResizeAsync(int columns, int rows, CancellationToken ct) => LeaveAsync(JsonSerializer.SerializeToUtf8Bytes(new { columns, rows }), true, ct);

        // One message after the other, never one inside another.
        private async Task LeaveAsync(ReadOnlyMemory<byte> bytes, bool isText, CancellationToken ct)
        {
            await _Leaving.WaitAsync(ct);
            try
            {
                do
                {
                    var part = bytes[..Math.Min(bytes.Length, CanalFlux.TailleSegment)];
                    bytes = bytes[part.Length..];
                    await channel.EnvoyerAsync(part, isText, bytes.IsEmpty, ct);
                } while (!bytes.IsEmpty);
            }
            finally
            {
                _Leaving.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await channel.DisposeAsync();
            _Leaving.Dispose();
        }
    }

    public async Task<bool> SendAsync(Order order, CancellationToken ct)
    {
        // Signed first: a key that changes meanwhile is then among those announced.
        if (Envelope.Of(order, keys.Signataire) is not { } envelope)
            return false;
        return await LeaveAsync(ModuleFrame.Order, ModuleJson.Write(envelope), ct, withKeys: true);
    }

    /// <summary>The order goes on the channel of its stream; the module answers it on the one of the orders.</summary>
    public async Task<IModuleStream?> OpenAsync(Order order, CancellationToken ct)
    {
        if (Envelope.Of(order, keys.Signataire) is not { } envelope)
            return null;
        CanalFlux channel;
        try
        {
            channel = Channels.Ouvrir(Interlocked.Increment(ref _LastChannel));
        }
        catch (InvalidOperationException)
        {
            // Too many of them.
            return null;
        }

        if (await LeaveAsync(ModuleFrame.Order, ModuleJson.Write(envelope), ct, withKeys: true, channel: channel.Numero))
            return new Stream(channel);
        // The module never heard of it: nothing to close there.
        channel.FermerParPair("");
        return null;
    }

    public Task<bool> AskOutcomeAsync(string number, CancellationToken ct) => LeaveAsync(ModuleFrame.AskOutcome, Encoding.UTF8.GetBytes(number), ct);

    public Task<bool> AskHealthAsync(CancellationToken ct) => LeaveAsync(ModuleFrame.AskHealth, [], ct);

    /// <summary>Without a closing message: nothing more leaves nor comes.</summary>
    public void Close(string why)
    {
        logger.LogInformation("Tunnel of a module closed: {Why}", why);
        End();
    }

    /// <summary>
    ///     Refuses a module that has not opened yet, and says why. What it still sends is read and thrown away until it closes too: a connection ended with bytes
    ///     unread is reset, and the reason lost with it.
    /// </summary>
    public async Task RefuseAsync(WebSocketCloseStatus status, string why)
    {
        try
        {
            using var frozen = new CancellationTokenSource(TimeSpan.FromSeconds(5), time);
            await socket.CloseOutputAsync(status, why, frozen.Token);
            var buffer = new byte[16 * 1024];
            for (var unheard = 0; unheard < _MostUnheard;)
            {
                var part = await socket.ReceiveAsync(buffer.AsMemory(), frozen.Token);
                if (part.MessageType == WebSocketMessageType.Close)
                    return;
                unheard += part.Count;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Gone already.
        }
    }

    /// <summary>First message, if it is a hello of this contract.</summary>
    public async Task<Hello?> HelloAsync(CancellationToken ct)
    {
        try
        {
            return await NextAsync(ct) is (Trame.CanalOrdres, ModuleFrame.Hello, var payload) && ModuleJson.Read<Hello>(payload) is { } hello && hello.Contracts.Contains(ModuleContract.Number)
                ? hello
                : null;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Serves a module that proved who it is, until its tunnel ends.</summary>
    /// <param name="hub">The modules.</param>
    /// <param name="id">Of its certificate.</param>
    /// <param name="hello">Its first message.</param>
    /// <param name="renew">New certificate for a request; null: refused.</param>
    /// <param name="isAdmitted">Is its certificate still admitted?</param>
    /// <param name="ct">End of the certificate, or of the connection.</param>
    public async Task ServeAsync(ModuleHub hub, string id, Hello hello, Func<string, string?> renew, Func<bool> isAdmitted, CancellationToken ct)
    {
        ModuleSession session;
        try
        {
            session = await hub.OpenedAsync(id, hello.Declaration, this, ct);
        }
        catch (ModuleRefusedException refused)
        {
            logger.LogWarning("Module {Id}: declaration refused: {Why}", id, Registry.Plain(refused.Message, ModuleHub.LongestText));
            await RefuseAsync(WebSocketCloseStatus.PolicyViolation, refused.Code);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Module {Id}: not opened, the list cannot be written", id);
            await RefuseAsync(WebSocketCloseStatus.InternalServerError, "not available");
            return;
        }

        var why = "certificate not admitted any more";
        try
        {
            // Removed while its tunnel opened: never served.
            if (isAdmitted())
                why = await ReadAsync(hub, session, renew, ct);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            why = "link lost";
        }
        finally
        {
            End();
            logger.LogInformation("Tunnel of the module {Id} ended: {Why}", id, why);
            try
            {
                await hub.ClosedAsync(session, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogError(ex, "Module {Id}: its last contact cannot be written", id);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        End();
        // Nobody waits for a turn any more; the one that has it finishes.
        await _Sending.WaitAsync();
        _Sending.Dispose();
        socket.Dispose();
        _Ended.Dispose();
    }

    private async Task<string> ReadAsync(ModuleHub hub, ModuleSession session, Func<string, string?> renew, CancellationToken ct)
    {
        const string unreadable = "frame out of the contract";
        while (await NextAsync(ct) is var (channel, kind, payload))
        {
            if (channel != Trame.CanalOrdres)
            {
                // One that was never opened: nobody asked for it.
                if (channel > Volatile.Read(ref _LastChannel) || !Enum.IsDefined(kind))
                    return unreadable;
                Channels.Recevoir(new Trame(channel, (TypeTrame)kind, payload));
                continue;
            }

            var received = Received.Taken;
            switch (kind)
            {
                case ModuleFrame.Outcome or ModuleFrame.AskedOutcome:
                    if (ModuleJson.Read<Outcome>(payload) is not { } outcome)
                        return unreadable;
                    received = hub.Answered(session, outcome.Number, outcome.Answer);
                    break;
                case ModuleFrame.Health:
                    if (ModuleJson.Read<AllHealth>(payload) is not { } health)
                        return unreadable;
                    received = hub.ToldHealth(session, health);
                    break;
                case ModuleFrame.Renew:
                    // Empty: refused.
                    if (!await LeaveAsync(ModuleFrame.Certificate, Encoding.UTF8.GetBytes(renew(Encoding.UTF8.GetString(payload)) ?? ""), ct))
                        return "the module takes nothing any more";
                    break;
                default:
                    return unreadable;
            }

            if (received == Received.Cut)
                return "too many faults";
        }

        return "closed, or " + unreadable;
    }

    /// <summary>Next frame; null: closed by the module, or not a frame of this contract.</summary>
    private async Task<(uint Channel, ModuleFrame Kind, byte[] Payload)?> NextAsync(CancellationToken ct)
    {
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(ct, _Ended.Token);
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), ends.Token);
            if (part.MessageType != WebSocketMessageType.Binary || message.Length + part.Count > Largest)
                return null;
            message.Write(buffer, 0, part.Count);
            if (part.EndOfMessage)
                break;
        }

        var bytes = message.ToArray();
        return bytes.Length < Trame.TailleEntete ? null : (BinaryPrimitives.ReadUInt32BigEndian(bytes), (ModuleFrame)bytes[4], bytes[Trame.TailleEntete..]);
    }

    // A frame of a stream.
    private async Task LeaveAsync(Trame frame, CancellationToken ct)
    {
        if (!await LeaveAsync((ModuleFrame)frame.Type, frame.Charge.ToArray(), ct, channel: frame.Canal))
            throw new IOException("the tunnel ended");
    }

    /// <summary>False: nothing of it left. <paramref name="ct" /> counts until its turn comes; what began then goes to its end, or ends the tunnel.</summary>
    private async Task<bool> LeaveAsync(ModuleFrame kind, byte[] payload, CancellationToken ct, bool withKeys = false, uint channel = Trame.CanalOrdres)
    {
        try
        {
            using var ends = CancellationTokenSource.CreateLinkedTokenSource(ct, _Ended.Token);
            await _Sending.WaitAsync(ends.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }

        var hasBegun = false;
        try
        {
            using var frozen = new CancellationTokenSource(_Frozen, time);
            foreach (var key in withKeys ? keys.Annonces : [])
            {
                if (_Told.Contains(key))
                    continue;
                await WriteAsync(Trame.CanalOrdres, ModuleFrame.KeyAnnouncement, SerialisationContrat.Ecrire(key), frozen.Token);
                _Told.Add(key);
            }

            if (_Ended.IsCancellationRequested || socket.State != WebSocketState.Open)
                return false;
            hasBegun = true;
            await WriteAsync(channel, kind, payload, frozen.Token);
            return true;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
            End();
            return hasBegun;
        }
        finally
        {
            _Sending.Release();
        }
    }

    private async Task WriteAsync(uint channel, ModuleFrame kind, byte[] payload, CancellationToken ct)
    {
        var frame = new byte[Trame.TailleEntete + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, channel);
        frame[4] = (byte)kind;
        payload.CopyTo(frame, Trame.TailleEntete);
        await socket.SendAsync(frame.AsMemory(), WebSocketMessageType.Binary, WebSocketMessageFlags.EndOfMessage, ct);
    }

    private void End()
    {
        try
        {
            _Ended.Cancel();
            socket.Abort();
        }
        catch (ObjectDisposedException)
        {
            // Ended already.
        }

        Volatile.Read(ref _Channels)?.FermerTous("the tunnel ended");
    }
}
