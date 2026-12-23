using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Software of the simulated VMs: what "listen" reads, in the format of the real commands (os-release, nginx -v, php -v, dpkg-query,
///     rpm, PowerShell), derived from the VM number and its services (see FakePveState.Ss). An Ubuntu 20.04 VM (no. % 9 = 6) carries
///     nginx 1.18, an end-of-life PHP 7.4 and WordPress; the nginx sites of Debian 12 have an HTTP/2 vulnerability; an odd Windows VM
///     serves IIS and .NET 6, an even one SQL Server 2014 SP3; one in five is on Windows Server 2012 R2; an odd one on 2022 lacks the
///     October 2026 cumulative update (fake MSRC); one AlmaLinux in four has its packages refused by SELinux.
/// </summary>
public static class FakeSoftware
{
    /// <summary>System of a Linux VM: id, version, name (os-release), as the QEMU agent returns it.</summary>
    public static (string Id, string Name, string Pretty, string Version) LinuxOs(int vmId) =>
        vmId % 9 == 6 ? ("ubuntu", "Ubuntu", "Ubuntu 20.04.6 LTS", "20.04")
        : (vmId % 3) switch
        {
            0 => ("debian", "Debian GNU/Linux", "Debian GNU/Linux 12 (bookworm)", "12"),
            1 => ("almalinux", "AlmaLinux", "AlmaLinux 9.6 (Sage Margay)", "9.6"),
            _ => ("ubuntu", "Ubuntu", "Ubuntu 24.04.3 LTS", "24.04")
        };

    /// <summary>Kernel (kernel-release of get-osinfo) of a simulated Linux, in the real format of its distribution.</summary>
    public static string LinuxKernel(string id, string version) => (id, version) switch
    {
        ("debian", "13") => "6.12.48+deb13-amd64",
        ("debian", _) => "6.1.0-37-amd64",
        ("almalinux" or "rocky", _) => "5.14.0-570.12.1.el9_6.x86_64",
        ("ubuntu", "20.04") => "5.4.0-216-generic",
        ("ubuntu", _) => "6.8.0-71-generic",
        _ => "6.1.0-37-amd64"
    };

    /// <summary>
    ///     Linux system from an ISO, an image or a template ("debian-13.0.0-amd64-netinst.iso", "noble-server-cloudimg-amd64.img",
    ///     "wilco-modele=rocky-9"); null if the name says nothing about it.
    /// </summary>
    public static (string Id, string Name, string Pretty, string Version)? LinuxOsFrom(string? source)
    {
        var text = (source ?? "").ToLowerInvariant();
        bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.Ordinal));
        if (Has("debian-13", "debian13", "trixie"))
            return ("debian", "Debian GNU/Linux", "Debian GNU/Linux 13 (trixie)", "13");
        if (Has("debian-12", "debian12", "bookworm"))
            return ("debian", "Debian GNU/Linux", "Debian GNU/Linux 12 (bookworm)", "12");
        if (Has("ubuntu-24.04", "ubuntu-2404", "ubuntu24", "noble"))
            return ("ubuntu", "Ubuntu", "Ubuntu 24.04.3 LTS", "24.04");
        if (Has("ubuntu-20.04", "ubuntu-2004", "focal"))
            return ("ubuntu", "Ubuntu", "Ubuntu 20.04.6 LTS", "20.04");
        if (Has("alma"))
            return ("almalinux", "AlmaLinux", "AlmaLinux 9.6 (Sage Margay)", "9.6");
        if (Has("rocky"))
            return ("rocky", "Rocky Linux", "Rocky Linux 9.6 (Blue Onyx)", "9.6");
        return null;
    }

    /// <summary>System family for packages: Rocky Linux like AlmaLinux (rpm, dnf).</summary>
    public static string Family(string id) => id == "rocky" ? "almalinux" : id;

    /// <summary>System of a Windows VM (agent, Win32_OperatingSystem): 2012 R2 for one in five, otherwise 2022.</summary>
    public static (string Pretty, string Version, string Build) WindowsOs(int vmId) =>
        vmId % 5 == 0 ? ("Windows Server 2012 R2 Standard", "2012", "6.3.9600") : ("Windows Server 2022 Standard", "2022", "10.0.20348");

    /// <summary>
    ///     Software lines of a Linux VM or a container: system (the given one, otherwise derived from the number; Debian 12 for a container),
    ///     programs, versions, sites, packages.
    /// </summary>
    public static IEnumerable<string> LinuxLines(int vmId, bool container, bool nginx, bool postgres, bool java, bool redis,
        (string Id, string Name, string Pretty, string Version)? system = null)
    {
        var (osId, _, pretty, version) = container ? ("debian", "Debian GNU/Linux", "Debian GNU/Linux 12 (bookworm)", "12") : system ?? LinuxOs(vmId);
        var id = Family(osId);
        var old = id == "ubuntu" && version == "20.04";
        yield return $"os={osId}|{version}|{pretty}";
        foreach (var process in new[] { "agetty", "cron", "dbus-daemon", "sshd", "systemd", "systemd-journal", "systemd-logind", "unattended-upgr", "python3" })
            yield return $"proc={process}";
        if (nginx)
            yield return "proc=nginx";
        if (old)
            yield return "proc=php-fpm7.4";
        if (postgres)
            yield return "proc=postgres";
        if (java)
            yield return "proc=java";
        if (redis)
            yield return "proc=redis-server";

        if (nginx)
            yield return old ? "ver=nginx nginx version: nginx/1.18.0 (Ubuntu)" : id == "almalinux" ? "ver=nginx nginx version: nginx/1.20.1" : "ver=nginx nginx version: nginx/1.22.1";
        if (old)
            yield return "ver=php PHP 7.4.3-4ubuntu2.22 (cli) (built: Jun  1 2024 15:44:23) ( NTS )";
        if (java)
            yield return "ver=java openjdk version \"17.0.16\" 2025-07-15";
        yield return id switch
        {
            "almalinux" => "ver=python3 Python 3.9.21",
            "debian" => "ver=python3 Python 3.11.2",
            _ => old ? "ver=python3 Python 3.8.10" : "ver=python3 Python 3.12.3"
        };
        if (postgres)
        {
            yield return id switch
            {
                "debian" => "ver=psql psql (PostgreSQL) 15.14 (Debian 15.14-0+deb12u1)",
                "almalinux" => "ver=psql psql (PostgreSQL) 13.22",
                _ => "ver=psql psql (PostgreSQL) 16.10 (Ubuntu 16.10-0ubuntu0.24.04.1)"
            };
        }

        if (redis)
            yield return old ? "ver=redis-server Redis server v=5.0.7 sha=00000000:0 malloc=jemalloc-5.2.1 bits=64 build=636cde3b5c7a3923"
                : "ver=redis-server Redis server v=7.0.15 sha=00000000:0 malloc=jemalloc-5.3.0 bits=64 build=c3cf95b9c3cd5a42";
        if (nginx)
        {
            yield return old ? "hdr=443 Server: nginx/1.18.0 (Ubuntu)" : "hdr=443 Server: nginx";
            yield return old ? "hdr=80 Server: nginx/1.18.0 (Ubuntu)" : "hdr=80 Server: nginx/1.22.1";
            if (old)
            {
                yield return "hdr=443 X-Powered-By: PHP/7.4.3";
                yield return "gen=443 WordPress 6.2.2";
                yield return "wp=/var/www/boutique 6.2.2";
            }
        }

        var manager = id == "almalinux" ? "rpm" : "dpkg";
        // AlmaLinux whose number is a multiple of 4: SELinux confines the QEMU agent, rpm refused (packages not checked, reason shown).
        var confined = id == "almalinux" && !container && vmId % 4 == 0;
        if (confined)
            yield return "ctx=system_u:system_r:virt_qemu_ga_t:s0";
        yield return $"pkgs={manager}";
        foreach (var package in confined ? [] : Packages(id, version, nginx, postgres, java, redis, osId))
            yield return "pkg=" + package;
    }

    /// <summary>Output of the software PowerShell of a Windows VM (one "ver=…" per line).</summary>
    public static string WindowsOutput(int vmId)
    {
        var (pretty, _, build) = WindowsOs(vmId);
        var lines = new List<string> { $"os=windows|{build}|Microsoft {pretty}" };
        // Exact build and KB (Get-HotFix); an odd VM on 2022 is at the September 2026 cumulative update (KB5122882), an even one at
        // October's (KB5126655), 2012 R2 at September (KB5123066).
        var current = vmId % 2 == 0;
        lines.AddRange(vmId % 5 == 0
            ? ["winver=9600|23398||Server|ServerStandard|Windows Server 2012 R2 Standard|AMD64", "kb=KB5123066", "kb=KB5012170"]
            : [$"winver=20348|{(current ? 5761 : 5622)}|21H2|Server|ServerStandard|Windows Server 2022 Standard|AMD64", current ? "kb=KB5126655" : "kb=KB5122882", "kb=KB5012170"]);
        if (vmId % 2 == 1)
        {
            lines.AddRange([
                "svc=W3SVC", "ver=iis 10.0",
                @"ver=dotnet Microsoft.AspNetCore.App 6.0.25 [C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App]",
                @"ver=dotnet Microsoft.NETCore.App 6.0.25 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]",
                "hdr=80 Server: Microsoft-IIS/10.0", "hdr=80 X-Powered-By: ASP.NET"
            ]);
        }
        else
            lines.AddRange(["svc=MSSQLSERVER", "ver=mssql 12.3.6024.0|3|Standard Edition|MSSQLSERVER"]);

        lines.Add("pkgs=windows");
        lines.AddRange([
            "pkg=7-Zip 23.01 (x64)|23.01||", "pkg=Google Chrome|130.0.6723.92||", "pkg=Microsoft Edge|130.0.2849.68||",
            "pkg=Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.38.33135|14.38.33135.0||", "pkg=Notepad++ (64-bit x64)|8.6.2||",
            "pkg=QEMU guest agent|108.0.2||", "pkg=Virtio-win-driver-installer|0.1.262||"
        ]);
        if (vmId % 2 == 1)
            lines.AddRange(["pkg=Microsoft .NET Runtime - 6.0.25 (x64)|48.103.2851||", "pkg=Microsoft ASP.NET Core 6.0.25 - Shared Framework (x64)|6.0.25.23574||"]);
        else
            lines.AddRange(["pkg=Microsoft SQL Server 2014 (64-bit)|12.3.6024.0||", "pkg=SQL Server Management Studio|20.2.30.0||"]);
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    ///     Output of "host-packages" on a fake node: its system and its dpkg packages, those of a Debian 12 of the demo (known
    ///     vulnerabilities of the fake OSV) and those of Proxmox.
    /// </summary>
    public static IEnumerable<string> HostLines()
    {
        yield return "os=debian|12|Debian GNU/Linux 12 (bookworm)";
        yield return "pkgs=dpkg";
        foreach (var line in Packages("debian", "12", false, false, false, false))
            yield return $"pkg={line}";
        yield return "pkg=pve-manager|8.4.1|pve-manager|8.4.1";
        yield return "pkg=proxmox-ve|8.4.0|proxmox-ve|8.4.0";
    }

    /// <summary>
    ///     Installed packages ("name|version|source|source version" from dpkg-query, "name|epoch:version-release|.src.rpm|" from rpm): the
    ///     system base and the software packages.
    /// </summary>
    private static IEnumerable<string> Packages(string os, string version, bool nginx, bool postgres, bool java, bool redis, string? release = null)
    {
        string Deb(string name, string v, string? source = null, string? sourceVersion = null) => $"{name}|{v}|{source ?? name}|{sourceVersion ?? v}";
        if (os == "almalinux")
        {
            string Rpm(string name, string v, string? source = null) =>
                $"{name}|{v}|{source ?? name}-{(v.Contains(':', StringComparison.Ordinal) ? v[(v.IndexOf(':', StringComparison.Ordinal) + 1)..] : v)}.src.rpm|";
            yield return Rpm($"{release ?? os}-release", "9.6-1.el9");
            yield return Rpm("bash", "5.1.8-9.el9");
            yield return Rpm("curl", "7.76.1-31.el9");
            yield return Rpm("openssl", "1:3.2.2-6.el9_5.1");
            yield return Rpm("openssl-libs", "1:3.2.2-6.el9_5.1", "openssl");
            yield return Rpm("openssh-server", "8.7p1-45.el9", "openssh");
            yield return Rpm("sudo", "1.9.5p2-10.el9_3");
            yield return Rpm("python3", "3.9.21-2.el9", "python3.9");
            yield return Rpm("kernel", "5.14.0-570.12.1.el9_6");
            if (nginx)
                yield return Rpm("nginx", "2:1.20.1-22.el9_6.3");
            if (postgres)
                yield return Rpm("postgresql-server", "13.22-1.el9_6", "postgresql");
            if (java)
                yield return Rpm("java-17-openjdk-headless", "1:17.0.16.0.8-2.el9", "java-17-openjdk");
            if (redis)
                yield return Rpm("redis", "6.2.19-1.el9_6");
            yield break;
        }

        if (os == "ubuntu" && version == "20.04")
        {
            yield return Deb("adduser", "3.118ubuntu2");
            yield return Deb("apt", "2.0.10");
            yield return Deb("base-files", "11ubuntu5.8");
            yield return Deb("bash", "5.0-6ubuntu1.2");
            yield return Deb("ca-certificates", "20240203~20.04.1");
            yield return Deb("curl", "7.68.0-1ubuntu2.24");
            yield return Deb("libssl1.1", "1.1.1f-1ubuntu2.20", "openssl");
            yield return Deb("linux-image-5.4.0-216-generic", "5.4.0-216.236", "linux-signed");
            yield return Deb("openssh-server", "1:8.2p1-4ubuntu0.13", "openssh");
            yield return Deb("openssl", "1.1.1f-1ubuntu2.20");
            yield return Deb("python3-openssl", "19.0.0-1build1", "pyopenssl");
            yield return Deb("python3.8-minimal", "3.8.10-0ubuntu1~20.04.18", "python3.8");
            yield return Deb("ssl-cert", "1.0.39");
            yield return Deb("sudo", "1.8.31-1ubuntu1.5");
            if (nginx)
            {
                yield return Deb("nginx-common", "1.18.0-0ubuntu1.4", "nginx");
                yield return Deb("nginx-core", "1.18.0-0ubuntu1.4", "nginx");
                yield return Deb("php7.4-cli", "7.4.3-4ubuntu2.22", "php7.4");
                yield return Deb("php7.4-fpm", "7.4.3-4ubuntu2.22", "php7.4");
                yield return Deb("php7.4-mysql", "7.4.3-4ubuntu2.22", "php7.4");
            }

            if (redis)
                yield return Deb("redis-server", "5:5.0.7-2ubuntu0.1", "redis");
            if (postgres)
                yield return Deb("postgresql-12", "12.22-0ubuntu0.20.04.2");
            if (java)
                yield return Deb("openjdk-17-jre-headless", "17.0.16+8~us1-0ubuntu1~20.04.1", "openjdk-17");
            yield break;
        }

        var debian = os == "debian";
        yield return Deb("adduser", debian ? "3.134" : "3.137ubuntu1");
        yield return Deb("apt", debian ? "2.6.1" : "2.8.3");
        yield return Deb("base-files", debian ? "12.4+deb12u12" : "13ubuntu10.3");
        yield return Deb("bash", debian ? "5.2.15-2+b8" : "5.2.21-2ubuntu4");
        yield return Deb("curl", debian ? "7.88.1-10+deb12u14" : "8.5.0-2ubuntu10.6");
        yield return Deb(debian ? "libssl3" : "libssl3t64", debian ? "3.0.17-1~deb12u2" : "3.0.13-0ubuntu3.5", "openssl");
        yield return Deb("openssh-server", debian ? "1:9.2p1-2+deb12u7" : "1:9.6p1-3ubuntu13.13", "openssh");
        yield return Deb("openssl", debian ? "3.0.17-1~deb12u2" : "3.0.13-0ubuntu3.5");
        yield return Deb("sudo", debian ? "1.9.13p3-1+deb12u2" : "1.9.15p5-3ubuntu5.24.04.1");
        yield return Deb(debian ? "python3.11-minimal" : "python3.12-minimal", debian ? "3.11.2-6+deb12u6" : "3.12.3-1ubuntu0.8", debian ? "python3.11" : "python3.12");
        if (nginx)
        {
            yield return Deb("nginx", debian ? "1.22.1-9+deb12u2" : "1.24.0-2ubuntu7.5");
            yield return Deb("nginx-common", debian ? "1.22.1-9+deb12u2" : "1.24.0-2ubuntu7.5", "nginx");
        }

        if (postgres)
            yield return Deb(debian ? "postgresql-15" : "postgresql-16", debian ? "15.14-0+deb12u1" : "16.10-0ubuntu0.24.04.1");
        if (java)
            yield return Deb("openjdk-17-jre-headless", debian ? "17.0.16+8-1~deb12u1" : "17.0.16+8~us1-0ubuntu1~24.04.1", "openjdk-17");
        if (redis)
            yield return Deb("redis-server", debian ? "5:7.0.15-1~deb12u5" : "5:7.0.15-1ubuntu0.24.04.2", "redis");
    }

    /// <summary>Key of a query to the fake OSV.</summary>
    internal static string Key(string ecosystem, string name, string version) => string.Create(CultureInfo.InvariantCulture, $"{ecosystem}|{name}|{version}");
}
