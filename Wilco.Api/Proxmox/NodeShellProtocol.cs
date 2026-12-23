using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Translation of a node's shell (pure core, tested): the browser talks like the Docker terminal ("i" then the keystrokes,
///     "r" then "columns x rows"), Proxmox talks termproxy ("0:length:data", "1:columns:rows:",
///     <see cref="TermProxyProtocol" />). Any other message from the browser is ignored.
/// </summary>
internal static class NodeShellProtocol
{
    /// <summary>Allowed size of a terminal (columns or rows): beyond it, the resize is ignored.</summary>
    internal const int MaxSize = 1000;

    /// <summary>termproxy message for a browser message, null if it gives none.</summary>
    public static string? ToTermProxy(string? message) =>
        ToPty(message) is not { } parsed ? null
        : parsed.Input is { } input ? TermProxyProtocol.Input(input)
        : TermProxyProtocol.Resize(parsed.Columns, parsed.Rows);

    /// <summary>
    ///     Browser message for the SSH terminal (shell through the maintenance key): keystrokes ("i…") or size ("rCxL",
    ///     bounded like for termproxy); null for any other message.
    /// </summary>
    public static NodePtyMessage? ToPty(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return null;
        if (message[0] == 'i')
            return message.Length > 1 ? new NodePtyMessage(message[1..], 0, 0) : null;
        if (message[0] != 'r' || message[1..].Split('x') is not [var c, var r])
            return null;
        return Size(c) is { } columns && Size(r) is { } rows ? new NodePtyMessage(null, columns, rows) : null;
    }

    /// <summary>
    ///     Output bytes to keep in the first Proxmox frame, which starts with "OK" when the session is accepted; -1 if it
    ///     is refused.
    /// </summary>
    public static int AuthenticatedSkip(ReadOnlySpan<byte> first) => first.Length >= 2 && first[0] == (byte)'O' && first[1] == (byte)'K' ? 2 : -1;

    /// <summary>
    ///     Realm of a token's account ("wilco@pve!wilco" → "pve", "root@pam" → "pam"); null if unreadable. Proxmox
    ///     only opens a root shell through termproxy to an account of the pam realm: elsewhere, /bin/login.
    /// </summary>
    public static string? Realm(string? tokenId)
    {
        var user = (tokenId ?? "").Split('!')[0].Trim();
        var at = user.LastIndexOf('@');
        return at > 0 && at < user.Length - 1 ? user[(at + 1)..] : null;
    }

    private static int? Size(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value is > 0 and <= MaxSize ? value : null;
}

/// <summary>Keystrokes to write into the SSH terminal (<see cref="Input" />), otherwise its new size.</summary>
internal readonly record struct NodePtyMessage(string? Input, int Columns, int Rows);

/// <summary>What the start of the session shows: nothing decisive yet, a shell, or the Proxmox login prompt.</summary>
internal enum NodeShellStart
{
    Pending,
    Shell,
    Login
}

/// <summary>
///     Start of a node shell (pure core, tested): Proxmox opens /bin/login instead of a root shell for a token that
///     is not of root@pam in a session ("pve-demo1 login:"). The output is kept until a recognised prompt: shell prompt
///     ("#", "$", ">" at the end of the text), login prompt, or beyond <see cref="MaxBytes" /> (a chatty shell: shell). A keystroke
///     from the person also settles it (shell). ANSI sequences removed before reading.
/// </summary>
internal sealed partial class NodeShellStartDetector
{
    /// <summary>Output kept at most before deciding (technical limit of the protocol, not a setting).</summary>
    internal const int MaxBytes = 8 * 1024;

    /// <summary>
    ///     Terminal already decided: nothing to keep or wait for (terminal of a VM or container: a silent serial port shows
    ///     nothing before the first keystroke, and the console of a container shows its own login).
    /// </summary>
    public static NodeShellStartDetector Started() => new(NodeShellStart.Shell);

    public NodeShellStartDetector() : this(NodeShellStart.Pending)
    {
    }

    private NodeShellStartDetector(NodeShellStart state) => State = state;

    private readonly Decoder _Decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _Text = new();
    private int _Bytes;

    /// <summary>Output (read from Proxmox) and keystrokes (read from the browser) come from two tasks.</summary>
    private readonly Lock _Lock = new();

    public NodeShellStart State { get; private set; }

    /// <summary>A chunk of output; returns the state after it (once decided, it no longer changes).</summary>
    public NodeShellStart Feed(ReadOnlySpan<byte> output)
    {
        lock (_Lock)
        {
            if (State != NodeShellStart.Pending)
                return State;
            _Bytes += output.Length;
            var chars = new char[_Decoder.GetCharCount(output, flush: false)];
            _Decoder.GetChars(output, chars, flush: false);
            _Text.Append(chars);
            var text = Ansi().Replace(_Text.ToString(), "").TrimEnd(' ', '\t');
            State = LoginPrompt().IsMatch(text) ? NodeShellStart.Login
                : ShellPrompt().IsMatch(text) || _Bytes >= MaxBytes ? NodeShellStart.Shell
                : NodeShellStart.Pending;
            return State;
        }
    }

    /// <summary>The person types: it is a shell (an unknown prompt does not block the session).</summary>
    public void Typed()
    {
        lock (_Lock)
        {
            if (State == NodeShellStart.Pending)
                State = NodeShellStart.Shell;
        }
    }

    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]|\x1b\][^\x07]*\x07")]
    private static partial Regex Ansi();

    [GeneratedRegex(@"\blogin:$", RegexOptions.IgnoreCase)]
    private static partial Regex LoginPrompt();

    [GeneratedRegex(@"[#$>]$")]
    private static partial Regex ShellPrompt();
}
