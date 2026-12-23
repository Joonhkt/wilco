using System.Globalization;
using System.Text;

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

    /// <summary>"listen": maximum packages returned per VM (bound of the script).</summary>
    public const int ListenMaxPackages = 5000;

    /// <summary>"listen": wait for the PowerShell of a Windows VM, in seconds (bound of the script).</summary>
    public const int WindowsProbeSeconds = 60;

    /// <summary>
    ///     Lines added to the "probe" (string between apostrophes in the script: never an apostrophe here). Each tool is run if it
    ///     exists, bounded in time; its first two lines come out ("ver=tool answer"; a PHP warning may precede the version).
    /// </summary>
    public const string SoftwareProbe =
        """
        PATH="$PATH:/usr/sbin:/sbin:/usr/local/sbin:/usr/local/bin"
                if [ -r /etc/os-release ]; then (. /etc/os-release; echo "os=${ID:-}|${VERSION_ID:-}|${PRETTY_NAME:-}"); fi
                c=$(tr -d "\000" < /proc/self/attr/current 2>/dev/null); [ -z "$c" ] || echo "ctx=$c"
                e=$(head -c 1 /sys/fs/selinux/enforce 2>/dev/null); [ -z "$e" ] || echo "enf=$e"
                ps -eo comm= 2>/dev/null | sort -u | head -n 300 | sed "s/^/proc=/"
                for t in nginx:-v apache2:-v httpd:-v php:-v node:-v java:-version python3:--version psql:--version mysqld:--version mariadbd:--version redis-server:--version mongod:--version caddy:version traefik:version haproxy:-v lighttpd:-v; do
                  b=${t%%:*}
                  command -v "$b" >/dev/null 2>&1 || continue
                  timeout 5 "$b" "${t#*:}" 2>&1 | head -n 2 | sed "s/^/ver=$b /"
                done
                if command -v dotnet >/dev/null 2>&1; then timeout 10 dotnet --list-runtimes 2>/dev/null | head -n 20 | sed "s/^/ver=dotnet /"; fi
                for f in $(timeout 10 find /var/www /srv /usr/share/nginx /home -maxdepth 5 -path "*/wp-includes/version.php" 2>/dev/null | head -n 20); do
                  w=$(sed -n "s/^.wp_version *= *.\([0-9][0-9.]*\).*/\1/p" "$f" | head -n 1)
                  [ -z "$w" ] || echo "wp=${f%/wp-includes/version.php} $w"
                done
                if command -v dpkg-query >/dev/null 2>&1; then
                  echo pkgs=dpkg
                  dpkg-query -W -f="\${db:Status-Abbrev}|\${Package}|\${Version}|\${source:Package}|\${source:Version}\n" 2>/dev/null | grep "^ii" | head -n @MAXPKGS@ | sed "s/^ii *|/pkg=/"
                elif command -v rpm >/dev/null 2>&1; then
                  echo pkgs=rpm
                  r=$(rpm -qa --qf "pkg=%{NAME}|%|EPOCH?{%{EPOCH}:}:{}|%{VERSION}-%{RELEASE}|%{SOURCERPM}|\n" 2>&1); e=$?
                  printf "%s\n" "$r" | grep "^pkg=" | head -n @MAXPKGS@
                  [ "$e" = 0 ] || printf "%s\n" "$r" | grep -v "^pkg=" | head -n 1 | head -c 200 | sed "s/^/pkgerr=rpm $e /"
                elif command -v apk >/dev/null 2>&1; then
                  echo pkgs=apk
                  apk list -I 2>/dev/null | head -n @MAXPKGS@ | awk "{n=\$1; sub(/-[^-]*-r[0-9]+\$/, \"\", n); v=substr(\$1, length(n) + 2); o=\$3; gsub(/[{}]/, \"\", o); print \"pkg=\" n \"|\" v \"|\" o \"|\" v}"
                fi
        """;

    /// <summary>
    ///     Headers and generator tag of a site already read for its title (same page, nothing more requested than the header of the
    ///     same address); replaces the reading of the title alone.
    /// </summary>
    public const string TitleAndHeaders =
        """
        page=$(get "$u" | tr "\r\n\t" "   " | head -c 262144)
                  t=$(printf "%s" "$page" | sed -n "s/.*<[Tt][Ii][Tt][Ll][Ee][^>]*>\([^<]*\)<.*/\1/p" | head -c 200)
                  [ -z "$t" ] || echo "title=$p $t"
                  g=$(printf "%s" "$page" | grep -io "<meta[^>]*generator[^>]*>" | head -n 1 | sed -n "s/.*content=.\([^\">]*\).*/\1/p" | tr -d "\047" | head -c 100)
                  [ -z "$g" ] || echo "gen=$p $g"
                  if command -v curl >/dev/null 2>&1; then curl -sk -m 3 -o /dev/null -D - "$u" 2>/dev/null | tr -d "\r" | grep -iE "^(server|x-powered-by|x-aspnet-version|x-aspnetmvc-version):" | head -n 4 | sed "s/^/hdr=$p /"; fi
        """;

    /// <summary>
    ///     PowerShell read in a Windows VM (5.1, without modules): system, running IIS and SQL Server services, IIS version, .NET
    ///     runtimes, SQL Server (registry), headers of the VM's sites (80, 443), installed programs (registry, like Programs and
    ///     Features); exact build (CurrentBuild, UBR, version, installation, edition, name, architecture) and installed KBs
    ///     (Get-HotFix).
    /// </summary>
    public const string WindowsProbe =
        """
        $ErrorActionPreference='SilentlyContinue'
        $o=New-Object System.Collections.Generic.List[string]
        $w=Get-CimInstance Win32_OperatingSystem
        if($w){$o.Add('os=windows|'+$w.Version+'|'+$w.Caption)}
        $c=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        if($c.CurrentBuild){$o.Add('winver='+$c.CurrentBuild+'|'+$c.UBR+'|'+$(if($c.DisplayVersion){$c.DisplayVersion}else{$c.ReleaseId})+'|'+$c.InstallationType+'|'+$c.EditionID+'|'+$c.ProductName+'|'+$env:PROCESSOR_ARCHITECTURE)}
        Get-HotFix | Select-Object -First 500 | ForEach-Object {if($_.HotFixID){$o.Add('kb='+$_.HotFixID)}}
        foreach($s in Get-Service){if($s.Status -eq 'Running' -and ($s.Name -eq 'W3SVC' -or $s.Name -like 'MSSQL*')){$o.Add('svc='+$s.Name)}}
        $i=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\InetStp'
        if($i.MajorVersion){$o.Add('ver=iis '+$i.MajorVersion+'.'+$i.MinorVersion)}
        $d=Get-Command dotnet
        if($d){& $d.Source --list-runtimes | Select-Object -First 20 | ForEach-Object {$o.Add('ver=dotnet '+$_)}}
        else{foreach($k in 'Microsoft.NETCore.App','Microsoft.AspNetCore.App'){$r=Get-Item ('HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\'+$k);if($r){foreach($v in $r.Property){$o.Add('ver=dotnet '+$k+' '+$v)}}}}
        $n=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL'
        if($n){foreach($p in $n.PSObject.Properties){if($p.Name -notlike 'PS*'){$x=Get-ItemProperty ('HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\'+$p.Value+'\Setup');if($x){$o.Add('ver=mssql '+$x.PatchLevel+'|'+$x.SP+'|'+$x.Edition+'|'+$p.Name)}}}}
        [Net.ServicePointManager]::ServerCertificateValidationCallback={$true}
        foreach($u in 'http://127.0.0.1:80/','https://127.0.0.1:443/'){
        $port=([Uri]$u).Port
        $q=$null
        try{$q=Invoke-WebRequest -Uri $u -UseBasicParsing -TimeoutSec 3 -MaximumRedirection 0}catch{$q=$_.Exception.Response}
        if($q){foreach($h in 'Server','X-Powered-By','X-AspNet-Version','X-AspNetMvc-Version'){$v=$q.Headers[$h];if($v){$o.Add('hdr='+$port+' '+$h+': '+$v)}}
        if($q.Content -match '<meta[^>]*generator[^>]*content="([^"]+)"'){$o.Add('gen='+$port+' '+$Matches[1])}}}
        $o.Add('pkgs=windows')
        foreach($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'){Get-ItemProperty $k | Where-Object {$_.DisplayName -and $_.DisplayVersion -and -not $_.SystemComponent} | Select-Object -First 1500 | ForEach-Object {$o.Add('pkg='+($_.DisplayName -replace '\|','/')+'|'+$_.DisplayVersion+'||')}}
        $o -join "`n"
        """;

    /// <summary>The PowerShell of <see cref="WindowsProbe" /> encoded for "powershell -EncodedCommand" (UTF-16 in base 64: no quote to pass).</summary>
    public static string WindowsProbeEncoded() => Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsProbe.Replace("\r\n", "\n", StringComparison.Ordinal)));

    /// <summary>Templates of the software readings placed in the script.</summary>
    private static string WithSoftware(string script) => script
        .Replace("@SOFTPROBE@", SoftwareProbe.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@TITLEHEADERS@", TitleAndHeaders.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@WINPROBE@", WindowsProbeEncoded(), StringComparison.Ordinal)
        .Replace("@WINSECONDS@", WindowsProbeSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@WINLIMIT@", (WindowsProbeSeconds + 10).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@MAXPKGS@", ListenMaxPackages.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
