using System.Text.RegularExpressions;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Proxmox error that "Configure Ceph" knows.</summary>
public enum CephKnownError
{
    /// <summary>
    ///     "monitor address '192.0.2.13' already in use": the address is still in ceph.conf (mon_host), or taken by a monitor of the monmap.
    /// </summary>
    MonitorAddressInUse,

    /// <summary>"monitor directory '…' already exists": directory left over on the node.</summary>
    MonitorDirExists,

    /// <summary>"monitor 'x' already exists": the monitor is already created.</summary>
    MonitorExists,

    /// <summary>"ceph manager directory '…' already exists": the manager is running (step done), otherwise it has to be restarted.</summary>
    ManagerDirExists,

    /// <summary>"no such monitor id 'x'": removal of a monitor that is no longer in the monmap.</summary>
    NoSuchMonitor,

    /// <summary>"No address from ceph public network … found on node": the node has no address in the Ceph network.</summary>
    NoNetworkAddress,

    /// <summary>"binary not installed": Ceph packages missing from the node.</summary>
    NotInstalled,

    /// <summary>"not initialized": pveceph init has not been run.</summary>
    NotInitialized
}

/// <summary>Recognized Proxmox error, its cause in plain words and its solution.</summary>
public sealed record CephErrorHelp(CephKnownError Error, string Cause, string Solution);

/// <summary>
///     Known Proxmox errors for Ceph (pure core): each one is classified from its message, with its cause in plain words and its
///     solution, in the spirit of first-level troubleshooting (<see cref="CephRescueRules" />). An unknown message is left as is.
/// </summary>
public static partial class CephPveErrors
{
    /// <summary>Classifies the message of a Proxmox error; null if it is not known.</summary>
    public static CephErrorHelp? Classify(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;
        if (MonitorAddress().IsMatch(message))
            return Help(CephKnownError.MonitorAddressInUse, Messages.CephErr_MonitorAddressInUse_Cause, Messages.CephErr_MonitorAddressInUse_Solution);
        if (MonitorDir().IsMatch(message))
            return Help(CephKnownError.MonitorDirExists, Messages.CephErr_MonitorDirExists_Cause, Messages.CephErr_MonitorDirExists_Solution);
        if (MonitorExists().IsMatch(message))
            return Help(CephKnownError.MonitorExists, Messages.CephErr_MonitorExists_Cause, Messages.CephErr_MonitorExists_Solution);
        if (ManagerDir().IsMatch(message))
            return Help(CephKnownError.ManagerDirExists, Messages.CephErr_ManagerDirExists_Cause, Messages.CephErr_ManagerDirExists_Solution);
        if (NoSuchMonitor().IsMatch(message))
            return Help(CephKnownError.NoSuchMonitor, Messages.CephErr_NoSuchMonitor_Cause, Messages.CephErr_NoSuchMonitor_Solution);
        if (NoAddress().IsMatch(message))
            return Help(CephKnownError.NoNetworkAddress, Messages.CephErr_NoNetworkAddress_Cause, Messages.CephErr_NoNetworkAddress_Solution);
        if (message.Contains("binary not installed", StringComparison.OrdinalIgnoreCase))
            return Help(CephKnownError.NotInstalled, Messages.CephErr_NotInstalled_Cause, Messages.CephErr_NotInstalled_Solution);
        if (message.Contains("not initialized", StringComparison.OrdinalIgnoreCase))
            return Help(CephKnownError.NotInitialized, Messages.CephErr_NotInitialized_Cause, Messages.CephErr_NotInitialized_Solution);
        return null;
    }

    /// <summary>Proxmox's message followed by its cause and solution when it is known; otherwise as is.</summary>
    public static string Explain(string message) =>
        Classify(message) is { } help ? F(Messages.CephErr_Explained, message.TrimEnd(), help.Cause, help.Solution) : message;

    private static CephErrorHelp Help(CephKnownError error, string cause, string solution) => new(error, cause, solution);

    [GeneratedRegex(@"monitor address '?[^'\s]+'? already in use", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MonitorAddress();

    [GeneratedRegex(@"monitor (directory|path)\b.*already exists", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MonitorDir();

    [GeneratedRegex(@"monitor '[^']+' already exists", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MonitorExists();

    [GeneratedRegex(@"(ceph )?manager directory\b.*already exists", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ManagerDir();

    [GeneratedRegex(@"no such monitor id", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoSuchMonitor();

    [GeneratedRegex(@"No address from ceph (public|cluster) network", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoAddress();
}
