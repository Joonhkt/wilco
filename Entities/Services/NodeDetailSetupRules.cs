using Entities.Models;

namespace Entities.Services;

/// <summary>State of a "Set up the host" line (four possible states).</summary>
public enum HostSetupState
{
    /// <summary>Nothing in place: "To do".</summary>
    ToDo,

    /// <summary>In place, to be fixed (unreachable card, key never tried, script to paste again): "To check", in orange.</summary>
    ToCheck,

    /// <summary>In place, too old (script, firmware): "Behind".</summary>
    Late,

    /// <summary>Nothing to do: "Configured".</summary>
    Configured
}

/// <summary>The only action of a line: Add, Configure, Update; none ("up to date", "after the key").</summary>
public enum HostSetupAction
{
    None,
    Add,
    Fix,
    Update
}

/// <summary>A "Set up the host" line: its state and its action.</summary>
public sealed record HostSetupLine(HostSetupState State, HostSetupAction Action);

/// <summary>
///     Pure core of the "Set up the host" area of a node page: the state of its seven lines (SSH key, script, IPMI,
///     firmware, repositories, NTP, DNS) according to what the page reads. Null: not read yet.
/// </summary>
public static class NodeDetailSetupRules
{
    /// <summary>Number of lines of the area ("1 of 7").</summary>
    public const int Lines = 7;

    /// <summary>SSH key: no key, to be created; key never tried on this node (or unreadable state), to be configured; otherwise configured.</summary>
    /// <param name="hasKey">A maintenance key exists (Integrations).</param>
    /// <param name="host">State of the script read by the key on this node; null: never tried.</param>
    public static HostSetupLine SshKey(bool hasKey, NodeSshScriptState? host) => (hasKey, host) switch
    {
        (false, _) => new(HostSetupState.ToDo, HostSetupAction.Add),
        (true, null or NodeSshScriptState.Unknown) => new(HostSetupState.ToCheck, HostSetupAction.Fix),
        _ => new(HostSetupState.Configured, HostSetupAction.None)
    };

    /// <summary>
    ///     Maintenance script: put in place by the key (to do as long as it does not work); behind: Update; to paste again: Configure. To paste again
    ///     too when the node refuses the pseudo-terminal (<paramref name="ptyRefused" />, line without "pty"): the shell falls back to the login.
    /// </summary>
    public static HostSetupLine Script(bool hasKey, NodeSshScriptState? host, bool ptyRefused = false) => (hasKey, host) switch
    {
        (false, _) or (_, null or NodeSshScriptState.Unknown) => new(HostSetupState.ToDo, HostSetupAction.None),
        (_, NodeSshScriptState.SelfUpdate) => new(HostSetupState.Late, HostSetupAction.Update),
        (_, NodeSshScriptState.Reinstall) => new(HostSetupState.ToCheck, HostSetupAction.Fix),
        _ when ptyRefused => new(HostSetupState.ToCheck, HostSetupAction.Fix),
        _ => new(HostSetupState.Configured, HostSetupAction.None)
    };

    /// <summary>
    ///     IPMI: no card, to be added; recorded but not read (failed test, unreachable): "to check" until the next
    ///     successful reading; read: configured.
    /// </summary>
    /// <param name="hasCard">A card is recorded; null: hardware not read yet.</param>
    /// <param name="read">The card answered.</param>
    public static HostSetupLine? Card(bool? hasCard, bool read) => hasCard switch
    {
        null => null,
        false => new(HostSetupState.ToDo, HostSetupAction.Add),
        true when !read => new(HostSetupState.ToCheck, HostSetupAction.Fix),
        true => new(HostSetupState.Configured, HostSetupAction.None)
    };

    /// <summary>
    ///     Firmware, read by the card: to do as long as it is not read; IPMI does not read it (nothing to do); behind: Update.
    /// </summary>
    public static HostSetupLine? Firmwares(bool? hasCard, bool read, bool ipmi, int outdated) => (hasCard, read) switch
    {
        (null, _) => null,
        (false, _) or (true, false) => new(HostSetupState.ToDo, HostSetupAction.None),
        _ when ipmi => new(HostSetupState.Configured, HostSetupAction.None),
        _ when outdated > 0 => new(HostSetupState.Late, HostSetupAction.Update),
        _ => new(HostSetupState.Configured, HostSetupAction.None)
    };

    /// <summary>
    ///     Repositories, NTP or DNS, from the "Add a node" check replayed on the node in place (compared with the other nodes): compliant,
    ///     configured; different and adjustable with the key, "To check" with Configure; not readable or not adjustable from here (no key,
    ///     enterprise repository without a subscription), "To do" without an action. Null: not read yet.
    /// </summary>
    public static HostSetupLine? Setting(NodeCheckState? state) => state switch
    {
        null => null,
        NodeCheckState.Ok => new(HostSetupState.Configured, HostSetupAction.None),
        NodeCheckState.Fix => new(HostSetupState.ToCheck, HostSetupAction.Fix),
        _ => new(HostSetupState.ToDo, HostSetupAction.None)
    };

    /// <summary>Configured lines ("1 of 4"); a line not read yet does not count.</summary>
    /// <summary>
    ///     "5 of 7" count shown only when all readings are finished (<paramref name="reading" /> false): never "2 of 7" then
    ///     "5 of 7"; null: the card says "Reading".
    /// </summary>
    public static int? DoneOnceRead(bool reading, params HostSetupLine?[] lines) => reading ? null : Done(lines);

    public static int Done(params HostSetupLine?[] lines) => lines.Count(l => l?.State == HostSetupState.Configured);
}
