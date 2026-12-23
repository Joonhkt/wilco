using System.Reflection;
using System.Threading.Channels;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Wilco.Connecteur.Ssh;

/// <summary>
///     SSH "exec" channel with pseudo-terminal (pty-req then exec): the command is run directly, without an interactive shell of the host.
///     SSH.NET does not expose it (ShellStream opens an interactive shell, SshCommand has no pseudo-terminal): the session channel is
///     driven by reflection on its internal members, bound once at startup (<see cref="BindingError" />, checked by a test so
///     that an SSH.NET update that would change them is seen right away). Output: bytes received, end (0) when the channel closes.
/// </summary>
internal sealed class SshPtyExec : IAsyncDisposable
{
    /// <summary>Output chunks waiting to be read: beyond that, SSH reception waits (back-pressure from an endless "yes").</summary>
    private const int PendingChunks = 256;

    private static readonly Lazy<Members?> _Members = new(() => Members.Bind(out _));

    private readonly IDisposable _Channel;
    private readonly Channel<byte[]> _Output = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(PendingChunks)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.Wait
    });

    private readonly CancellationTokenSource _Closing = new();
    private byte[]? _Pending;
    private int _Offset;

    private SshPtyExec(IDisposable channel) => _Channel = channel;

    /// <summary>Reason why the SSH.NET internal members are not found; null: everything is bound.</summary>
    public static string? BindingError
    {
        get
        {
            Members.Bind(out var error);
            return error;
        }
    }

    /// <summary>Opens the channel on an established connection, requests the pseudo-terminal, then runs <paramref name="command" />.</summary>
    public static async Task<SshPtyExec> StartAsync(SshClient client, string command, int columns, int rows, CancellationToken ct)
    {
        var m = _Members.Value ?? throw new NodeShellUnreachableException(BindingError ?? "SSH.NET : canal de session introuvable");
        var session = m.Session.GetValue(client) ?? throw new NodeShellUnreachableException("SSH : pas de session");
        var channel = (IDisposable)Invoke(m.CreateChannel, session)!;
        var exec = new SshPtyExec(channel);
        m.DataReceived.AddEventHandler(channel, Delegate.CreateDelegate(m.DataReceived.EventHandlerType!, exec, m.OnData));
        m.ExtendedDataReceived.AddEventHandler(channel, Delegate.CreateDelegate(m.ExtendedDataReceived.EventHandlerType!, exec, m.OnData));
        m.Closed.AddEventHandler(channel, Delegate.CreateDelegate(m.Closed.EventHandlerType!, exec, m.OnClosed));
        try
        {
            // Open waits for the server's confirmation (blocking): off the request thread.
            await Task.Run(() =>
            {
                Invoke(m.Open, channel);
                if (Invoke(m.PtyRequest, channel, "xterm-256color", (uint)columns, (uint)rows, 0u, 0u, new Dictionary<TerminalModes, uint>()) is not true)
                    throw new NodeShellUnreachableException("pseudo-terminal refusé") { PtyRefused = true };
                if (Invoke(m.ExecRequest, channel, command) is not true)
                    throw new NodeShellUnreachableException("commande refusée");
            }, ct);
            return exec;
        }
        catch
        {
            await exec.DisposeAsync();
            throw;
        }
    }

    /// <summary>Reads the output; 0: channel closed (command finished).</summary>
    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (_Pending is null || _Offset >= _Pending.Length)
        {
            if (!await _Output.Reader.WaitToReadAsync(ct) || !_Output.Reader.TryRead(out _Pending))
                return 0;
            _Offset = 0;
        }

        var count = Math.Min(buffer.Length, _Pending.Length - _Offset);
        _Pending.AsMemory(_Offset, count).CopyTo(buffer);
        _Offset += count;
        return count;
    }

    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var bytes = data.ToArray();
        return Task.Run(() => Invoke(_Members.Value!.SendData, _Channel, bytes, 0, bytes.Length), ct);
    }

    public void Resize(int columns, int rows) => Invoke(_Members.Value!.WindowChange, _Channel, (uint)columns, (uint)rows, 0u, 0u);

    public ValueTask DisposeAsync()
    {
        _Closing.Cancel();
        _Output.Writer.TryComplete();
        try
        {
            _Channel.Dispose();
        }
        catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException)
        {
            // Channel already closed by the server.
        }

        _Closing.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>Channel output (standard and errors): copied, reception waits if too much is pending.</summary>
    private void OnData(object? sender, EventArgs e)
    {
        if (_Members.Value is not { } m || m.Data.GetValue(e) is not ArraySegment<byte> segment || segment.Count == 0)
            return;
        try
        {
            _Output.Writer.WriteAsync(segment.ToArray(), _Closing.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException or ObjectDisposedException)
        {
            // Terminal closed on the browser side.
        }
    }

    private void OnClosed(object? sender, EventArgs e) => _Output.Writer.TryComplete();

    private static object? Invoke(MethodInfo method, object target, params object?[] args) =>
        method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, args, null);

    /// <summary>SSH.NET internal members used, bound once.</summary>
    private sealed class Members
    {
        public required PropertyInfo Session { get; init; }
        public required MethodInfo CreateChannel { get; init; }
        public required MethodInfo Open { get; init; }
        public required MethodInfo PtyRequest { get; init; }
        public required MethodInfo ExecRequest { get; init; }
        public required MethodInfo WindowChange { get; init; }
        public required MethodInfo SendData { get; init; }
        public required EventInfo DataReceived { get; init; }
        public required EventInfo ExtendedDataReceived { get; init; }
        public required EventInfo Closed { get; init; }
        public required PropertyInfo Data { get; init; }
        public required MethodInfo OnData { get; init; }
        public required MethodInfo OnClosed { get; init; }

        public static Members? Bind(out string? error)
        {
            const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var assembly = typeof(SshClient).Assembly;
            var isession = assembly.GetType("Renci.SshNet.ISession");
            var ichannel = assembly.GetType("Renci.SshNet.Channels.IChannel");
            var ichannelSession = assembly.GetType("Renci.SshNet.Channels.IChannelSession");
            var dataArgs = assembly.GetType("Renci.SshNet.Common.ChannelDataEventArgs");
            var members = new Members
            {
                Session = typeof(BaseClient).GetProperty("Session", Instance)!,
                CreateChannel = isession?.GetMethod("CreateChannelSession", Type.EmptyTypes)!,
                Open = ichannelSession?.GetMethod("Open", Type.EmptyTypes)!,
                PtyRequest = ichannelSession?.GetMethod("SendPseudoTerminalRequest",
                    [typeof(string), typeof(uint), typeof(uint), typeof(uint), typeof(uint), typeof(IDictionary<TerminalModes, uint>)])!,
                ExecRequest = ichannelSession?.GetMethod("SendExecRequest", [typeof(string)])!,
                WindowChange = ichannelSession?.GetMethod("SendWindowChangeRequest", [typeof(uint), typeof(uint), typeof(uint), typeof(uint)])!,
                SendData = ichannel?.GetMethod("SendData", [typeof(byte[]), typeof(int), typeof(int)])!,
                DataReceived = ichannel?.GetEvent("DataReceived")!,
                ExtendedDataReceived = ichannel?.GetEvent("ExtendedDataReceived")!,
                Closed = ichannel?.GetEvent("Closed")!,
                Data = dataArgs?.GetProperty("Data", Instance)!,
                OnData = typeof(SshPtyExec).GetMethod(nameof(SshPtyExec.OnData), BindingFlags.Instance | BindingFlags.NonPublic)!,
                OnClosed = typeof(SshPtyExec).GetMethod(nameof(SshPtyExec.OnClosed), BindingFlags.Instance | BindingFlags.NonPublic)!
            };
            var missing = typeof(Members).GetProperties().Where(p => p.GetValue(members) is null).Select(p => p.Name).ToList();
            if (members.Data is { } data && data.PropertyType != typeof(ArraySegment<byte>))
                missing.Add("Data (ArraySegment<byte>)");
            error = missing.Count == 0 ? null : "SSH.NET : membres introuvables (" + string.Join(", ", missing) + ")";
            return missing.Count == 0 ? members : null;
        }
    }
}
