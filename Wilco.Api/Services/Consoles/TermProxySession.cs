using System.Net.WebSockets;
using System.Text;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services.Consoles;

/// <summary>
///     What distinguishes one terminal session from another (node update, Ceph installation): timeouts, step texts, manual
///     action, end. The texts are already formatted for the node.
/// </summary>
internal sealed record TermProxyScript
{
    /// <summary>Silence beyond which the session is stopped.</summary>
    public required TimeSpan Silence { get; init; }

    /// <summary>Maximum duration: beyond it, the session is stopped.</summary>
    public required DateTimeOffset Deadline { get; init; }

    public required Func<string> SilenceText { get; init; }
    public required Func<string> TimeoutText { get; init; }

    /// <summary>Authentication refused: text, built from the server response.</summary>
    public required Func<string, string> AuthRefusedText { get; init; }

    /// <summary>apt confirmation sent.</summary>
    public required Func<string> ConfirmedText { get; init; }

    /// <summary>apt or dpkg error: text, built from the error.</summary>
    public required Func<string?, string> FailedText { get; init; }

    /// <summary>Unexpected question: text, built from the question.</summary>
    public required Func<string?, string> QuestionText { get; init; }

    /// <summary>End recognized: report text.</summary>
    public required Func<string> SucceededText { get; init; }

    /// <summary>Session closed by Proxmox before the end was recognized.</summary>
    public required Func<string> ClosedText { get; init; }

    /// <summary>Manual action raised on stop: instruction, then end of the output (context).</summary>
    public required Func<string, string, JobManualActionRequiredException> Manual { get; init; }

    /// <summary>Connection cut during the session (log).</summary>
    public required Action<Exception> ConnectionLost { get; init; }

    /// <summary>End recognized: leave the shell opened afterwards ("exit", pveupgrade).</summary>
    public bool ExitOnSuccess { get; init; }

    /// <summary>Completed lines read from the output (progress of an update); never blocks the session.</summary>
    public Func<IReadOnlyList<string>, Task>? LinesRead { get; init; }

    /// <summary>Session closed by Proxmox: still counts as success (end seen before the closing, Ceph installation).</summary>
    public Func<bool>? SucceededWhenClosed { get; init; }
}

/// <summary>
///     Proxmox terminal session (termproxy, relayed by vncwebsocket) shared by the node update and the Ceph installation:
///     authentication, output kept in the step as it arrives, apt confirmation, keep-alive, end recognized by the parser.
///     Unexpected question, error, prolonged silence, maximum duration or closed session: session closed, manual action with the end of the output.
/// </summary>
internal static class TermProxySession
{
    /// <summary>Terminal keep-alive, like the Proxmox UI (xterm.js): a "2" every 30 s.</summary>
    private static readonly TimeSpan _PingInterval = TimeSpan.FromSeconds(30);

    /// <summary>Polite closing of a WebSocket: bounded, so as never to wait for a terminal that no longer answers.</summary>
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Announced terminal size: wide enough for apt not to cut its lines.</summary>
    private const int Columns = 200;

    private const int Rows = 50;

    /// <summary>Lines at the end of the output shown with a manual action (the question asked, the error).</summary>
    public const int ContextLines = 40;

    public static async Task<string?> RunAsync(WebSocket socket, PveVncProxy session, ITermProxyConsoleParser parser, TermProxyScript script,
        JobStepContext context, TimeProvider time, CancellationToken ct)
    {
        var tail = new Queue<string>();
        var decoder = Encoding.UTF8.GetDecoder();
        var buffer = new byte[16 * 1024];
        var authenticated = false;

        async Task KeepAsync(IReadOnlyList<string> lines)
        {
            foreach (var line in lines)
            {
                tail.Enqueue(line);
                if (tail.Count > ContextLines)
                    tail.Dequeue();
            }

            await context.AppendOutputAsync(lines);
            if (script.LinesRead is { } read)
            {
                try
                {
                    await read(lines);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Displaying the progress never blocks the update.
                }
            }
        }

        string Context() => string.Join('\n', tail.Append(parser.PendingLine).Where(l => l.Length > 0));

        async Task<JobManualActionRequiredException> StopAsync(string instruction)
        {
            if (parser.Flush() is { } pending)
                await KeepAsync([pending]);
            await CloseAsync(socket);
            return script.Manual(instruction, Context());
        }

        await SendAsync(socket, TermProxyProtocol.Auth(session.User ?? "", session.Ticket), ct);
        var lastOutput = time.GetUtcNow();
        var receive = socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
        while (true)
        {
            var tick = Task.Delay(script.Silence < _PingInterval ? script.Silence : _PingInterval, time, ct);
            if (await Task.WhenAny(receive, tick) == tick)
            {
                await tick;
                var now = time.GetUtcNow();
                if (now - lastOutput >= script.Silence)
                    throw await StopAsync(script.SilenceText());
                if (now >= script.Deadline)
                    throw await StopAsync(script.TimeoutText());
                await SendAsync(socket, TermProxyProtocol.Ping, ct);
                continue;
            }

            WebSocketReceiveResult result;
            try
            {
                result = await receive;
            }
            catch (Exception ex) when (IsConnectionLost(ex))
            {
                // Connection cut (node, network): like a closed session, manual action with the output received.
                script.ConnectionLost(ex);
                break;
            }

            if (result.MessageType == WebSocketMessageType.Close)
                break;

            var chars = new char[decoder.GetCharCount(buffer, 0, result.Count)];
            decoder.GetChars(buffer, 0, result.Count, chars, 0);
            var text = new string(chars);
            lastOutput = time.GetUtcNow();
            if (!authenticated)
            {
                if (!TermProxyProtocol.IsAuthenticated(text))
                    throw await StopAsync(script.AuthRefusedText(text.Trim()));
                authenticated = true;
                await SendAsync(socket, TermProxyProtocol.Resize(Columns, Rows), ct);
                text = text[2..];
            }

            var step = parser.Feed(text);
            if (step.Lines.Count > 0)
                await KeepAsync(step.Lines);
            if (step.Answer is { } answer)
            {
                await SendAsync(socket, TermProxyProtocol.Input(answer), ct);
                await context.ReportAsync(script.ConfirmedText());
            }

            switch (step.Outcome)
            {
                case UpgradeConsoleOutcome.Succeeded:
                    if (script.ExitOnSuccess)
                        await SendAsync(socket, TermProxyProtocol.Input("exit\n"), ct);
                    if (parser.Flush() is { } pending)
                        await KeepAsync([pending]);
                    await CloseAsync(socket);
                    await context.ReportAsync(script.SucceededText());
                    return null;
                case UpgradeConsoleOutcome.Failed:
                    throw await StopAsync(script.FailedText(step.Reason));
                case UpgradeConsoleOutcome.Question:
                    throw await StopAsync(script.QuestionText(step.Reason));
            }

            if (time.GetUtcNow() >= script.Deadline)
                throw await StopAsync(script.TimeoutText());
            receive = socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
        }

        // Session closed by Proxmox before the end was recognized.
        if (parser.Flush() is { } last)
            await KeepAsync([last]);
        if (script.SucceededWhenClosed?.Invoke() == true)
        {
            await context.ReportAsync(script.SucceededText());
            return null;
        }

        throw script.Manual(parser.Error is { } error ? script.FailedText(error) : script.ClosedText(), Context());
    }

    /// <summary>Sending to the terminal; a cut connection is not an error here: the receive that follows notices it.</summary>
    private static async Task SendAsync(WebSocket socket, string text, CancellationToken ct)
    {
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Binary, true, ct);
        }
        catch (Exception ex) when (IsConnectionLost(ex))
        {
            // Noticed at the next receive.
        }
    }

    /// <summary>Connection to the terminal lost or already closed (WebSocket, underlying stream).</summary>
    private static bool IsConnectionLost(Exception ex) => ex is WebSocketException or IOException or ObjectDisposedException;

    /// <summary>Polite closing of the session (bounded), without error if Proxmox has already closed it.</summary>
    private static async Task CloseAsync(WebSocket socket)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        try
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
        }
        catch (Exception ex) when (IsConnectionLost(ex) || ex is OperationCanceledException)
        {
            // Already closed on the other side.
        }
    }
}
