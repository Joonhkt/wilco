namespace Entities.Services;

/// <summary>
///     Windows Defender of a Windows VM: "defender-status n" reads the state (Get-MpComputerStatus), "defender-set n:on|off" turns
///     real-time protection back on or off (Set-MpPreference -DisableRealtimeMonitoring), then reads the state again. Two fixed
///     PowerShell scripts, chosen by the script according to "on" or "off" (allowlist): nothing from the user reaches the command
///     line. The WinDefend service is not touched (protected service: Windows refuses to stop it, and reactivating it would require
///     a reboot).
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>"defender-status" and "defender-set".</summary>
    public const int DefenderSince = 37;
}
