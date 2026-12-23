using System.Text;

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

    /// <summary>Reading the state: "rtp=", "svc=", "tamper=" (0 or 1); Defender unreadable (third-party antivirus): code 4.</summary>
    public const string DefenderStatusScript =
        """
        $ErrorActionPreference='Stop'
        try{$s=Get-MpComputerStatus}catch{[Console]::Error.WriteLine('defender: '+$_.Exception.Message);exit 4}
        'rtp='+[int][bool]$s.RealTimeProtectionEnabled
        'svc='+[int][bool]$s.AMServiceEnabled
        'tamper='+[int][bool]$s.IsTamperProtected
        """;

    /// <summary>
    ///     Disable or resume (@DISABLE@: $true or $false), then the state read again; code 5 if the wanted state is not reached (tamper
    ///     protection: Windows ignores the request without an error).
    /// </summary>
    private const string DefenderSetScript =
        """
        $ErrorActionPreference='Stop'
        try{Set-MpPreference -DisableRealtimeMonitoring @DISABLE@}catch{[Console]::Error.WriteLine('defender: '+$_.Exception.Message)}
        Start-Sleep -Seconds 2
        try{$s=Get-MpComputerStatus}catch{[Console]::Error.WriteLine('defender: '+$_.Exception.Message);exit 4}
        'rtp='+[int][bool]$s.RealTimeProtectionEnabled
        'svc='+[int][bool]$s.AMServiceEnabled
        'tamper='+[int][bool]$s.IsTamperProtected
        if([bool]$s.RealTimeProtectionEnabled -eq @DISABLE@){exit 5}
        """;

    /// <summary>Cases added to those of the packages in the script's "case".</summary>
    public const string DefenderCommands =
        """

                          defender-status) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}$' || refuse
                            win_guest "$arg" || { echo "VM $arg: not windows" >&2; exit 3; }
                            win_exec "$arg" 40 @WINDEFSTATUSENC@ ;;
                          defender-set) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:(on|off)$' || refuse
                            guest=${arg%%:*}
                            win_guest "$guest" || { echo "VM $guest: not windows" >&2; exit 3; }
                            case "${arg#*:}" in on) win_exec "$guest" 60 @WINDEFONENC@ ;; off) win_exec "$guest" 60 @WINDEFOFFENC@ ;; *) refuse ;; esac ;;
        """;

    /// <summary>A PowerShell script encoded for -EncodedCommand (UTF-16 in base 64).</summary>
    private static string PowerShellEncoded(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script.Replace("\r\n", "\n", StringComparison.Ordinal)));

    /// <summary>Script templates: their cases follow those of the packages (added afterwards by WithPackages).</summary>
    private static string WithDefender(string script) => script
        .Replace("@PKGCOMMANDS@", "@PKGCOMMANDS@" + DefenderCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("@WINDEFSTATUSENC@", PowerShellEncoded(DefenderStatusScript), StringComparison.Ordinal)
            .Replace("@WINDEFONENC@", PowerShellEncoded(DefenderSetScript.Replace("@DISABLE@", "$false", StringComparison.Ordinal)), StringComparison.Ordinal)
            .Replace("@WINDEFOFFENC@", PowerShellEncoded(DefenderSetScript.Replace("@DISABLE@", "$true", StringComparison.Ordinal)), StringComparison.Ordinal),
            StringComparison.Ordinal);
}
