using System.Net.WebSockets;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Simulated root shell of a node (termproxy without a command): "user:ticket" authentication, "OK" reply, "root@node:~#" prompt,
///     echo of keystrokes, a few commands (pveversion, hostname, uptime); "exit" closes the session. Input "0:length:data", resizes "1:…"
///     and keep-alives "2" like Proxmox.
/// </summary>
/// <param name="socket">WebSocket of the client (the application).</param>
/// <param name="state">State of the fake Proxmox.</param>
/// <param name="node">Node of the shell.</param>
/// <param name="ticket">Ticket expected at authentication.</param>
/// <param name="host">Terminal of a guest (termproxy of a VM or a container): its host name, instead of the node's.</param>
/// <param name="login">
///     Like Proxmox for a token outside the pam realm (or FAKEPVE_SHELL_LOGIN): /bin/login instead of the shell ("node login:"), nothing
///     else.
/// </param>
internal sealed class FakeShellTerminal(WebSocket socket, FakePveState state, string node, string ticket, bool login = false, string? host = null)
{
    private readonly byte[] _Buffer = new byte[4096];
    private readonly StringBuilder _Line = new();

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var auth = await ReceiveAsync(ct);
            if (auth is null || auth != $"{state.Options.TokenId}:{ticket}\n")
                return;
            await SendAsync("OK", ct);
            if (login)
            {
                await SendAsync($"\r\n{node} login: ", ct);
                while (await ReceiveAsync(ct) is not null)
                {
                }

                return;
            }

            await SendAsync($"Linux {host ?? node} 6.14.11-2-pve #1 SMP PREEMPT_DYNAMIC x86_64\r\n\r\n{Prompt}", ct);
            while (await ReceiveAsync(ct) is { } message)
            {
                if (!message.StartsWith("0:", StringComparison.Ordinal))
                    continue;
                var colon = message.IndexOf(':', 2);
                if (colon < 0)
                    continue;
                foreach (var c in message[(colon + 1)..])
                {
                    if (!await TypeAsync(c, ct))
                        return;
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Client parti.
        }
    }

    private string Prompt => $"root@{host ?? node}:~# ";

    /// <summary>One keystroke: echo, erase, or submitted line (command played); false when the session closes.</summary>
    private async Task<bool> TypeAsync(char c, CancellationToken ct)
    {
        switch (c)
        {
            case '\r' or '\n':
                var command = _Line.ToString().Trim();
                _Line.Clear();
                if (command == "exit")
                {
                    await SendAsync("\r\nlogout\r\n", ct);
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                    return false;
                }

                await SendAsync("\r\n" + Run(command) + Prompt, ct);
                return true;
            case '\u007f' or '\b':
                if (_Line.Length > 0)
                {
                    _Line.Length--;
                    await SendAsync("\b \b", ct);
                }

                return true;
            case < ' ':
                return true;
            default:
                _Line.Append(c);
                await SendAsync(c.ToString(), ct);
                return true;
        }
    }

    private string Run(string command) => command switch
    {
        "" => "",
        "pveversion" => $"pve-manager/{((Dictionary<string, object?>)FakePveState.Version())["version"]}/fake1234 (running kernel: 6.14.11-2-pve)\r\n",
        "hostname" => (host ?? node) + "\r\n",
        "uptime" => " 10:42:00 up 12 days,  3:14,  1 user,  load average: 0.42, 0.38, 0.35\r\n",
        _ => $"-bash: {command.Split(' ')[0]}: command not found (shell simulé de la démo)\r\n"
    };

    private Task SendAsync(string text, CancellationToken ct) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Binary, true, ct);

    private async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var result = await socket.ReceiveAsync(_Buffer, ct);
        return result.MessageType == WebSocketMessageType.Close ? null : Encoding.UTF8.GetString(_Buffer, 0, result.Count);
    }
}
