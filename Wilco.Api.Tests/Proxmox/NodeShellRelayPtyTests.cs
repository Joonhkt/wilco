using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Entities.Services;
using Wilco.Api.Hubs;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Shell relay through the maintenance key: output, keystrokes, size, end of the shell, closing without input.</summary>
[TestFixture]
public sealed class NodeShellRelayPtyTests
{
    [Test]
    public async Task RunPtyAsync_WhenScenarios_ShouldRelayAndClose()
    {
        // Keystrokes, size, output, then end of the shell (exit): normal closing, without a reason.
        var (server, client, sockets) = await PairAsync();
        using (sockets)
        {
            var pty = new FakePty();
            var run = NodeShellRelay.RunPtyAsync(server, pty, 1024, TimeSpan.FromHours(1), "idle", NeverAsync,
                TimeProvider.System, CancellationToken.None);
            await client.SendAsync(Encoding.UTF8.GetBytes("ils\r"), WebSocketMessageType.Text, true, CancellationToken.None);
            await client.SendAsync(Encoding.UTF8.GetBytes("r120x40"), WebSocketMessageType.Text, true, CancellationToken.None);
            await client.SendAsync(Encoding.UTF8.GetBytes("zautre"), WebSocketMessageType.Text, true, CancellationToken.None);
            Assert.That(await pty.Written.Reader.ReadAsync(), Is.EqualTo("ls\r"));
            Assert.That(await pty.Sizes.Reader.ReadAsync(), Is.EqualTo((120, 40)));
            pty.Output.Writer.TryWrite(Encoding.UTF8.GetBytes("root@pve1:~# "));
            var buffer = new byte[256];
            var got = await client.ReceiveAsync(buffer, CancellationToken.None);
            Assert.That(Encoding.UTF8.GetString(buffer, 0, got.Count), Is.EqualTo("root@pve1:~# "));
            pty.Output.Writer.TryComplete();
            var (reason, success) = await run;
            Assert.That((reason, success), Is.EqualTo(((string?)null, true)));
            Assert.That(pty.Written.Reader.TryRead(out _), Is.False, "un message inconnu n'est pas tapé");
        }

        // No input: closing with the given reason.
        (server, client, sockets) = await PairAsync();
        using (sockets)
        {
            var (reason, _) = await NodeShellRelay.RunPtyAsync(server, new FakePty(), 1024, TimeSpan.FromSeconds(1), "inactif",
                NeverAsync, TimeProvider.System, CancellationToken.None);
            Assert.That(reason, Is.EqualTo("inactif"));
        }
    }

    // Terminal of a guest opened under a signature: at its end, the browser is closed with the reason.
    [Test]
    public async Task RunAsync_WhenTheSignatureEnds_ShouldCloseWithItsReason()
    {
        var (server, client, sockets) = await PairAsync();
        var (proxmox, far, farSockets) = await PairAsync();
        using (sockets)
        using (farSockets)
        {
            var clock = new FiredTimer();
            using var signed = new SocketSigne(proxmox, DateTimeOffset.UtcNow.AddHours(1), clock);
            var run = NodeShellRelay.RunAsync(server, signed, "root@pam", "ticket", "refusé", null, NodeShellStartDetector.Started(), 1024, NeverAsync,
                TimeProvider.System, CancellationToken.None);
            await far.SendAsync("OK$ "u8.ToArray(), WebSocketMessageType.Binary, true, CancellationToken.None);
            var buffer = new byte[256];
            var shown = await client.ReceiveAsync(buffer, CancellationToken.None);
            clock.Fire();
            var closed = await client.ReceiveAsync(buffer, CancellationToken.None);
            var (reason, success) = await run;

            Assert.Multiple(() =>
            {
                Assert.That(shown.MessageType, Is.Not.EqualTo(WebSocketMessageType.Close));
                Assert.That(closed.CloseStatusDescription, Is.EqualTo(WebSocketRelay.SignatureEndedReason));
                Assert.That((reason, success), Is.EqualTo((WebSocketRelay.SignatureEndedReason, true)));
            });
        }
    }

    /// <summary>Clock whose only timer goes off when the test says so.</summary>
    private sealed class FiredTimer : TimeProvider
    {
        private Action _Callback = () => { };

        public void Fire() => _Callback();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _Callback = () => callback(state);
            return Substitute.For<ITimer>();
        }
    }

    private static async Task<string?> NeverAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return null;
    }

    private static async Task<(WebSocket Server, WebSocket Client, IDisposable Sockets)> PairAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var tcp = new TcpClient();
        var accepted = listener.AcceptTcpClientAsync();
        await tcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var served = await accepted;
        var server = WebSocket.CreateFromStream(served.GetStream(), new WebSocketCreationOptions { IsServer = true });
        var client = WebSocket.CreateFromStream(tcp.GetStream(), new WebSocketCreationOptions { IsServer = false });
        return (server, client, new Both(server, client, served, tcp));
    }

    private sealed class Both(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items)
                item.Dispose();
        }
    }

    private sealed class FakePty : INodePty
    {
        public Channel<byte[]> Output { get; } = Channel.CreateUnbounded<byte[]>();
        public Channel<string> Written { get; } = Channel.CreateUnbounded<string>();
        public Channel<(int, int)> Sizes { get; } = Channel.CreateUnbounded<(int, int)>();

        public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
        {
            if (!await Output.Reader.WaitToReadAsync(ct) || !Output.Reader.TryRead(out var chunk))
                return 0;
            chunk.CopyTo(buffer);
            return chunk.Length;
        }

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => Written.Writer.WriteAsync(Encoding.UTF8.GetString(data.Span), ct).AsTask();

        public void Resize(int columns, int rows) => Sizes.Writer.TryWrite((columns, rows));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
