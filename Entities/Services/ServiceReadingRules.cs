using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Reading of a VM ("Reading" view of Reports › Services): read, blocked by the agent, unreadable, or stopped (never read).</summary>
public enum ReadingState
{
    Ok,
    Blocked,
    Unreadable,
    Stopped
}

/// <summary>Agent of the VM according to the last reading: responds, missing, or container (read by pct exec, without agent), unknown if the reading could not tell.</summary>
public enum ReadingAgent
{
    Unknown,
    Responds,
    Absent,
    Container
}

/// <summary>What remains to be done for a VM to be read: nothing, copy the command that unblocks guest-exec, install the agent, or open the VM page.</summary>
public enum ReadingTodo
{
    None,
    CopyUnblock,
    InstallAgent,
    OpenGuest
}

/// <summary>Pill filters of the Reading view.</summary>
public enum ReadingFilter
{
    All,
    Todo,
    Ok,
    Stopped
}

/// <summary>State of a row of the Reading view: reading, agent, to do, short reason (the full text is that of the reading).</summary>
public sealed record GuestReading(ReadingState State, ReadingAgent Agent, ReadingTodo Todo, string Reason);

/// <summary>
///     "Reading" view of the VMs, pure core: from the last reading already in memory (no extra call to Proxmox), the state of
///     each VM or container, what there is to do, and the command that installs the agent according to the system.
/// </summary>
public static class ServiceReadingRules
{
    /// <summary>State of a running VM or container according to its last reading.</summary>
    public static GuestReading Of(GuestServicesDto read)
    {
        var container = read.Type == GuestType.Lxc;
        if (read.Error is null)
            return new GuestReading(ReadingState.Ok, container ? ReadingAgent.Container : ReadingAgent.Responds, ReadingTodo.None, "");
        var reason = read.Error.Trim().TrimEnd('.');
        if (read.Error == Messages.Services_ExecBlocked)
            return new GuestReading(ReadingState.Blocked, ReadingAgent.Responds, ReadingTodo.CopyUnblock, reason);
        if (read.Error == Messages.Services_NoAgent)
            return new GuestReading(ReadingState.Unreadable, ReadingAgent.Absent, ReadingTodo.InstallAgent, reason);
        return new GuestReading(ReadingState.Unreadable, container ? ReadingAgent.Container : ReadingAgent.Unknown, ReadingTodo.OpenGuest, reason);
    }

    /// <summary>
    ///     The kept reading says "agent missing" while the agent responds (addresses read through it): read before it started, it is redone
    ///     once; redone and still "missing", it is no longer run again (<paramref name="alreadyRetried" />).
    /// </summary>
    public static bool IsStaleNoAgent(GuestServicesDto? read, bool running, bool agentAnswers, bool alreadyRetried) =>
        running && agentAnswers && !alreadyRetried && read is { Error: { } error } && error == Messages.Services_NoAgent;

    /// <summary>A stopped VM is not read: nothing to do.</summary>
    public static GuestReading OfStopped() => new(ReadingState.Stopped, ReadingAgent.Unknown, ReadingTodo.None, "");

    public static bool Matches(GuestReading reading, ReadingFilter filter) => filter switch
    {
        ReadingFilter.Todo => reading.Todo != ReadingTodo.None,
        ReadingFilter.Ok => reading.State == ReadingState.Ok,
        ReadingFilter.Stopped => reading.State == ReadingState.Stopped,
        _ => true
    };

    /// <summary>
    ///     Command to copy and run in the VM (as administrator) to install the QEMU agent and start it, according to the system; without a
    ///     known system, a command that detects the package manager. wilco never runs it remotely.
    /// </summary>
    public static string InstallCommand(OsFamily family) => family switch
    {
        OsFamily.Windows => @"msiexec /i D:\guest-agent\qemu-ga-x86_64.msi /qn",
        OsFamily.Debian or OsFamily.Ubuntu => "sudo apt-get install -y qemu-guest-agent && sudo systemctl enable --now qemu-guest-agent",
        OsFamily.Alma or OsFamily.Rocky or OsFamily.Rhel or OsFamily.Fedora => "sudo dnf install -y qemu-guest-agent && sudo systemctl enable --now qemu-guest-agent",
        OsFamily.OpenSuse => "sudo zypper install -y qemu-guest-agent && sudo systemctl enable --now qemu-guest-agent",
        OsFamily.Arch => "sudo pacman -S --noconfirm qemu-guest-agent && sudo systemctl enable --now qemu-guest-agent",
        OsFamily.Alpine => "sudo apk add qemu-guest-agent && sudo rc-update add qemu-guest-agent && sudo rc-service qemu-guest-agent start",
        OsFamily.FreeBsd or OsFamily.PfSense or OsFamily.OpnSense => "sudo pkg install -y qemu-guest-agent && sudo sysrc qemu_guest_agent_enable=YES && sudo service qemu-guest-agent start",
        _ => "sudo sh -c 'if command -v apt-get >/dev/null; then apt-get install -y qemu-guest-agent; "
             + "elif command -v dnf >/dev/null; then dnf install -y qemu-guest-agent; "
             + "elif command -v zypper >/dev/null; then zypper install -y qemu-guest-agent; "
             + "elif command -v apk >/dev/null; then apk add qemu-guest-agent; fi; systemctl enable --now qemu-guest-agent'"
    };

    /// <summary>Time of the most recent reading, null if no VM has been read.</summary>
    public static DateTimeOffset? LastRead(IEnumerable<GuestServicesDto> reads) =>
        reads.Select(r => (DateTimeOffset?)r.ReadAt).Max();
}
