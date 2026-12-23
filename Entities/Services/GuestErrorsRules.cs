using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Last errors" from the log of a VM or a container: the read command, fixed, chosen by the code according to the system (never an
///     input). Linux and containers: <c>journalctl -p err</c>, looked up with <c>command -v</c> then by full path (the QEMU agent of
///     AlmaLinux / RHEL runs without a usable PATH), otherwise the end of <c>/var/log/messages</c>; Windows: <c>Get-WinEvent</c> of the
///     System and Application logs, Error level. Run through the path of the command in the guest (QEMU agent, <c>pct exec</c>). Pure core,
///     tested.
/// </summary>
public static class GuestErrorsRules
{
    /// <summary>Bounded lines, whatever the setting read.</summary>
    public const int MinLines = 1;

    public const int MaxLines = 500;

    /// <summary>A Windows VM (ostype of its configuration): read with PowerShell; a container or another system: Linux.</summary>
    public static bool IsWindows(GuestType type, string? osType) => type == GuestType.Qemu && OsFamilies.Of(osType) == OsFamily.Windows;

    /// <summary>
    ///     Command run for a guest, the only source for the API and for the passkey of the VM page: the passkey signs the fingerprint of this
    ///     exact command (<see cref="PasskeyPlan.ForGuestCommand" />), without which the connector refuses the reading.
    /// </summary>
    public static string CommandFor(GuestType type, string? osType, long lines) =>
        Command(IsWindows(type, osType), (int)Math.Clamp(lines, MinLines, MaxLines));

    /// <summary>The command reading the last <paramref name="lines" /> errors; <paramref name="windows" />: a Windows VM (PowerShell).</summary>
    public static string Command(bool windows, int lines)
    {
        var count = Math.Clamp(lines, MinLines, MaxLines).ToString(CultureInfo.InvariantCulture);
        return windows
            ? "Get-WinEvent -FilterHashtable @{LogName='System','Application';Level=2} -MaxEvents " + count + " -ErrorAction SilentlyContinue | " +
              "ForEach-Object { '{0:yyyy-MM-dd HH:mm:ss} {1} {2} (id {3}) {4}' -f $_.TimeCreated, $_.LogName, $_.ProviderName, $_.Id, ((\"$($_.Message)\" -split '\\r?\\n')[0]) }"
            : "N=" + count + "; for J in \"$(command -v journalctl)\" /usr/bin/journalctl /bin/journalctl; do [ -x \"$J\" ] && exec \"$J\" -p err -n \"$N\" --no-pager 2>&1; done; " +
              "for T in /usr/bin/tail /bin/tail; do [ -x \"$T\" ] && [ -r /var/log/messages ] && exec \"$T\" -n \"$N\" /var/log/messages 2>&1; done; " +
              // Nothing readable: access denied (SELinux confines the QEMU agent of AlmaLinux / RHEL: "Permission denied", guac-demo) or nothing to read.
              "case \"$(ls -d /var/log /usr/bin/journalctl /var/log/messages 2>&1)\" in *'ermission denied'*) echo '" + DeniedMarker + "';; *) echo '" +
              NoneMarker + "';; esac";
    }

    /// <summary>End of the Linux reading when the agent is not allowed to read anything (SELinux).</summary>
    public const string DeniedMarker = "WILCO_ERRORS_DENIED";

    /// <summary>End of the Linux reading when the VM has neither journalctl nor /var/log/messages.</summary>
    public const string NoneMarker = "WILCO_ERRORS_NONE";

    /// <summary>
    ///     Output shown to the person: the real reason in plain words instead of a mark of the command, or of a journalctl run without the
    ///     right to read the journal; otherwise the output as is.
    /// </summary>
    public static string Explain(string? output)
    {
        var text = output ?? "";
        if (text.Contains(DeniedMarker, StringComparison.Ordinal)
            || text.Contains("No journal files were opened due to insufficient permissions", StringComparison.Ordinal))
            return Messages.GuestErrors_Denied;
        return text.Contains(NoneMarker, StringComparison.Ordinal) ? Messages.GuestErrors_NoJournal : text;
    }
}
