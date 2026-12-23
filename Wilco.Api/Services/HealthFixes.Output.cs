using System.Text;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Console of a Health action: the output of each command of the SSH key script run by <see cref="HealthFixScript.RunAsync" />
///     during this action, returned folded in the dialog (<c>OperationResult.Output</c>, or technical details of a failure). One collector per
///     action, carried by the asynchronous flow (<see cref="Start" /> in <c>HealthFixService.ApplyAsync</c>): no action has to pass it. Only the
///     script output goes in (never a command, an argument nor a secret), bounded to the last <see cref="MaxLines" /> lines and
///     <see cref="MaxChars" /> characters.
/// </summary>
internal sealed class HealthFixOutput
{
    /// <summary>Maximum lines kept (the last ones).</summary>
    public const int MaxLines = 200;

    /// <summary>Maximum characters kept (64 KB, the end).</summary>
    public const int MaxChars = 64 * 1024;

    private static readonly AsyncLocal<HealthFixOutput?> _Current = new();

    private readonly Lock _Gate = new();
    private readonly StringBuilder _Text = new();

    /// <summary>Collector of the action in progress in this flow; null outside an action (nothing is kept).</summary>
    public static HealthFixOutput? Current => _Current.Value;

    /// <summary>Opens the collector of the action: applies to the rest of this asynchronous flow and what it calls.</summary>
    public static HealthFixOutput Start() => _Current.Value = new HealthFixOutput();

    /// <summary>
    ///     Closes the collector of this flow: what then runs in the background (Health rerun after the action, safe actions done on their own from
    ///     its result) does not inherit it and never writes into the console of an action already returned.
    /// </summary>
    public static void Stop() => _Current.Value = null;

    /// <summary>Kept output, bounded; null if no command wrote anything.</summary>
    public string? Text
    {
        get
        {
            lock (_Gate)
                return _Text.Length == 0 ? null : Bounded(_Text.ToString());
        }
    }

    /// <summary>Characters kept in memory (at most twice <see cref="MaxChars" />).</summary>
    internal int KeptChars
    {
        get
        {
            lock (_Gate)
                return _Text.Length;
        }
    }

    /// <summary>Adds the output of a command (and its error output, if not already in it), preceded by "# node : command".</summary>
    public void Add(string node, NodeSshCommand command, string? output, string? stderr)
    {
        var block = Block(node, command, output, stderr);
        if (block is null)
            return;
        lock (_Gate)
        {
            _Text.Append(block);
            // Only the end is returned: the beginning is dropped as it goes, memory stays bounded even if the collector lives long.
            if (_Text.Length > 2 * MaxChars)
                _Text.Remove(0, _Text.Length - MaxChars);
        }
    }

    /// <summary>Block of a command: null if it wrote nothing.</summary>
    public static string? Block(string node, NodeSshCommand command, string? output, string? stderr)
    {
        var text = (output ?? "").TrimEnd('\n', '\r');
        var errors = (stderr ?? "").TrimEnd('\n', '\r');
        if (errors.Length > 0 && !text.Contains(errors, StringComparison.Ordinal))
            text = text.Length == 0 ? errors : text + "\n" + errors;
        return text.Length == 0 ? null : $"# {node} : {NodeSshRules.Wire(command)}\n{text}\n";
    }

    /// <summary>The last <see cref="MaxLines" /> lines, then the last <see cref="MaxChars" /> characters.</summary>
    public static string Bounded(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.TrimEnd('\n').Split('\n');
        var kept = lines.Length > MaxLines ? string.Join('\n', lines[^MaxLines..]) : string.Join('\n', lines);
        return kept.Length > MaxChars ? kept[^MaxChars..] : kept;
    }
}
