using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Protocol of the Proxmox terminal (termproxy, relayed by vncwebsocket) as its interface (xterm.js) speaks it: the first
///     frame carries "user:ticket\n" and the server answers "OK"; then, each input goes as "0:length:data" (length
///     in UTF-8 bytes), a resize as "1:columns:rows:", a keep-alive as "2". The server returns the raw
///     output of the terminal (ANSI sequences included).
/// </summary>
internal static class TermProxyProtocol
{
    public static string Auth(string user, string ticket) => $"{user}:{ticket}\n";

    public static string Input(string data) => $"0:{Encoding.UTF8.GetByteCount(data)}:{data}";

    public static string Resize(int columns, int rows) => $"1:{columns}:{rows}:";

    public const string Ping = "2";

    /// <summary>Server answer to authentication.</summary>
    public static bool IsAuthenticated(string firstMessage) => firstMessage.StartsWith("OK", StringComparison.Ordinal);
}

/// <summary>Outcome of the update read in the console output.</summary>
internal enum UpgradeConsoleOutcome
{
    /// <summary>In progress: nothing decisive.</summary>
    Running,

    /// <summary>pveupgrade finished without error ("starting shell"): close the session.</summary>
    Succeeded,

    /// <summary>apt or dpkg reported an error ("E: …"): stop, the output says which one.</summary>
    Failed,

    /// <summary>Question the application cannot settle (modified configuration file…): stop for manual action.</summary>
    Question
}

/// <summary>What to do after a chunk of output: finished lines to keep, answer to send, outcome.</summary>
internal sealed record UpgradeConsoleStep(IReadOnlyList<string> Lines, string? Answer, UpgradeConsoleOutcome Outcome, string? Reason);

/// <summary>On-the-fly reading of a terminal output (node update, Ceph installation): what the session expects from it.</summary>
internal interface ITermProxyConsoleParser
{
    /// <summary>First apt or dpkg error seen.</summary>
    string? Error { get; }

    /// <summary>Current line, cleaned up.</summary>
    string PendingLine { get; }

    UpgradeConsoleStep Feed(string chunk);

    /// <summary>Current line returned (end of the session), or null if there is none.</summary>
    string? Flush();
}

/// <summary>
///     On-the-fly reading of the output of "pveupgrade --shell" ("Upgrade" button of the Proxmox interface) (pure core, tested):
///     ANSI sequences removed, carriage returns of the progress bar applied, lines split across several frames rebuilt.
///     Only the expected apt confirmation ("Do you want to continue? [Y/n] ") gets an answer ("y"); any other question
///     stops everything (never a random answer). End: "starting shell" (pveupgrade starts a shell once finished); an
///     "E: …" line from apt or a dpkg error causes a failure.
/// </summary>
internal sealed partial class UpgradeConsoleParser : ITermProxyConsoleParser
{
    private enum Escape
    {
        None,
        Start,
        Csi,
        Osc,
        OscEnd,
        Charset
    }

    private readonly StringBuilder _Line = new();
    private Escape _Escape;
    private bool _CarriageReturn;

    /// <summary>Length of the current line when the confirmation was given on it (not two answers to the same question).</summary>
    private int _AnsweredAt = -1;

    private bool _Finished;

    /// <summary>Packages apt announced it would remove since the last confirmation (block "The following packages will be REMOVED: ").</summary>
    private readonly List<string> _Removed = [];

    private bool _InRemovedBlock;

    /// <summary>apt summary "N to remove" with N &gt; 0 seen since the last confirmation.</summary>
    private bool _RemovalCounted;

    /// <summary>pveupgrade reports a new kernel installed (reboot to be planned).</summary>
    public bool KernelUpdated { get; private set; }

    /// <summary>Nothing to update ("Your System is up-to-date").</summary>
    public bool UpToDate { get; private set; }

    /// <summary>First apt or dpkg error seen.</summary>
    public string? Error { get; private set; }

    /// <summary>Confirmations given to apt.</summary>
    public int Answers { get; private set; }

    /// <summary>Current line (not yet ended by a newline), cleaned.</summary>
    public string PendingLine => _Line.ToString();

    public UpgradeConsoleStep Feed(string chunk)
    {
        var lines = new List<string>();
        foreach (var c in chunk)
            Consume(c, lines);

        foreach (var line in lines)
            Inspect(line);

        if (_Finished)
            return new UpgradeConsoleStep(lines, null, Error is null ? UpgradeConsoleOutcome.Succeeded : UpgradeConsoleOutcome.Failed, Error);

        var pending = PendingLine;
        if (ContinuePrompt().IsMatch(pending))
        {
            if (_AnsweredAt == pending.Length)
                return new UpgradeConsoleStep(lines, null, UpgradeConsoleOutcome.Running, null);
            // apt removes packages: never confirmed blindly, except old kernels; the page shows the list and waits.
            if ((_RemovalCounted && _Removed.Count == 0) || _Removed.Any(p => !OldKernel().IsMatch(p)))
                return new UpgradeConsoleStep(lines, null, UpgradeConsoleOutcome.Question,
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Maintenance_Console_Removals,
                        _Removed.Count == 0 ? " ?" : Entities.Services.ObjectList.Block(_Removed)));
            _AnsweredAt = pending.Length;
            Answers++;
            _Removed.Clear();
            _RemovalCounted = false;
            return new UpgradeConsoleStep(lines, "y\n", UpgradeConsoleOutcome.Running, null);
        }

        if (UnexpectedPrompt().IsMatch(pending))
            return new UpgradeConsoleStep(lines, null, UpgradeConsoleOutcome.Question, pending.Trim());

        // Shell returned without "starting shell" (output cut off): the command is finished.
        if (Answers > 0 && ShellPrompt().IsMatch(pending))
        {
            _Finished = true;
            return new UpgradeConsoleStep(lines, null, Error is null ? UpgradeConsoleOutcome.Succeeded : UpgradeConsoleOutcome.Failed, Error);
        }

        return new UpgradeConsoleStep(lines, null, UpgradeConsoleOutcome.Running, null);
    }

    /// <summary>Current line, to keep in the log when the session closes.</summary>
    public string? Flush()
    {
        var pending = PendingLine;
        _Line.Clear();
        return pending.Length == 0 ? null : pending;
    }

    private void Consume(char c, List<string> lines)
    {
        switch (_Escape)
        {
            case Escape.Start:
                _Escape = c switch { '[' => Escape.Csi, ']' => Escape.Osc, '(' or ')' or '#' or '%' => Escape.Charset, _ => Escape.None };
                return;
            case Escape.Csi:
                if (c is >= '@' and <= '~')
                    _Escape = Escape.None;
                return;
            case Escape.Osc:
                if (c == '\a')
                    _Escape = Escape.None;
                else if (c == '\u001b')
                    _Escape = Escape.OscEnd;
                return;
            case Escape.OscEnd or Escape.Charset:
                _Escape = Escape.None;
                return;
        }

        switch (c)
        {
            case '\u001b':
                _Escape = Escape.Start;
                return;
            case '\n':
                lines.Add(_Line.ToString().TrimEnd());
                _Line.Clear();
                _CarriageReturn = false;
                _AnsweredAt = -1;
                return;
            case '\r':
                _CarriageReturn = true;
                return;
            case '\b':
                if (_Line.Length > 0)
                    _Line.Length--;
                return;
            case '\t':
                break;
            case < ' ':
                return;
        }

        // Carriage return without a newline: the progress bar rewrites the line.
        if (_CarriageReturn)
        {
            _Line.Clear();
            _CarriageReturn = false;
            _AnsweredAt = -1;
        }

        _Line.Append(c);
    }

    private void Inspect(string line)
    {
        if (line.StartsWith("The following packages will be REMOVED", StringComparison.Ordinal))
            _InRemovedBlock = true;
        else if (_InRemovedBlock && line.StartsWith(' '))
            _Removed.AddRange(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.TrimEnd('*')));
        else
            _InRemovedBlock = false;
        if (RemoveSummary().Match(line) is { Success: true } summary && summary.Groups[1].Value != "0")
            _RemovalCounted = true;
        if (Error is null && ErrorLine().IsMatch(line))
            Error = line.Trim();
        if (line.Contains("Seems you installed a kernel update", StringComparison.Ordinal))
            KernelUpdated = true;
        if (line.Contains("Your System is up-to-date", StringComparison.Ordinal))
            UpToDate = true;
        if (line.Trim() == "starting shell")
            _Finished = true;
    }

    /// <summary>apt-get dist-upgrade confirmation, the only one the application answers (at the start of a line: not the echo of a script).</summary>
    [GeneratedRegex(@"^Do you want to continue\? \[Y/n\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ContinuePrompt();

    /// <summary>apt summary: "2 upgraded, 0 newly installed, 1 to remove and 0 not upgraded."</summary>
    [GeneratedRegex(@"\b(\d+) to remove\b", RegexOptions.CultureInvariant)]
    private static partial Regex RemoveSummary();

    /// <summary>
    ///     Old kernel (or its headers) of a precise version, which can be removed without asking: "proxmox-kernel-6.8.12-4-pve-signed",
    ///     "pve-kernel-5.15.30-2-pve", "linux-image-6.1.0-18-amd64". Never a metapackage ("proxmox-kernel-6.8").
    /// </summary>
    [GeneratedRegex(@"^((pve|proxmox)-(kernel|headers)-\d+\.\d+\.\d+-\d+-pve(-signed)?|linux-(image|headers)-\d+\.\d+\.\d+-\d+-[a-z0-9-]+)(:[a-z0-9]+)?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex OldKernel();

    /// <summary>
    ///     Recognised unexpected questions: modified configuration file (dpkg, "(Y/I/N/O/D/Z) [default=N] ?"), risky
    ///     apt confirmation ("[y/N]", "Yes, do as I say!" and its "?]" prompt), pager, "press Enter", yes/no, debconf
    ///     configuration screen. A question
    ///     of another form is seen through the silence of the console ("maintenance.console.silence" setting): nothing is guessed from a line
    ///     cut into two frames.
    /// </summary>
    [GeneratedRegex(@"(\(Y/I/N/O/D/Z\)|\[y/N\]|\[Y/n\]|\(yes/no\)|\[yes/no\]|--More--|Press \[?(ENTER|Enter|enter|RETURN|Return|return)|Yes, do as I say|Package configuration|^\s*\?\]\s*$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex UnexpectedPrompt();

    /// <summary>Shell prompt ("root@pve-node-01:~# ").</summary>
    [GeneratedRegex(@"^[\w.-]+@[\w.-]+:[^\s]*\s?[#$]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ShellPrompt();

    /// <summary>Error from apt ("E: …") or dpkg.</summary>
    [GeneratedRegex(@"^(E: |dpkg: error|Errors were encountered while processing|apt-get dist-upgrade failed|command '.*' failed)", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();
}
