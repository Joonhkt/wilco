namespace Entities.Services;

/// <summary>
///     "listen" (Versions and vulnerabilities): what the script additionally reads in each VM, read only. Linux and containers:
///     system (/etc/os-release), running programs, exact versions of servers, languages and databases (nginx -v, php -v, dotnet
///     --list-runtimes…), WordPress (wp-includes/version.php), headers and generator tag of the sites already read for their title,
///     installed packages (dpkg or rpm). Windows: an encoded PowerShell (IIS, .NET, SQL Server, services, site headers, programs
///     from the registry). Security context of the script ("ctx=": SELinux confining the QEMU agent), rpm error ("pkgerr="), apk
///     packages. On Windows, exact build ("winver=") and installed KBs ("kb="), for MSRC vulnerabilities.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that reads the software of VMs.</summary>
    public const int SoftwareSince = 21;

    /// <summary>Alpine packages (apk) and reason for unread packages (SELinux, rpm error).</summary>
    public const int SoftwareReasonsSince = 22;

    /// <summary>"listen": wait for the PowerShell of a Windows VM, in seconds (bound of the script).</summary>
    public const int WindowsProbeSeconds = 60;
}
