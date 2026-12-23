using System.Text;

namespace Entities.Services;

/// <summary>
///     Windows VMs (Windows part): Windows Update through the QEMU agent, in PowerShell (COM API Microsoft.Update.Session: search,
///     download, installation KB by KB, HRESULT code of each one, reboot requested), without RDP or WinRM; programs through winget
///     if it is there. Same commands as Linux (pkg-update, pkg-status, pkg-pending): the node script recognizes a Windows VM through
///     the agent (get-osinfo). The PowerShell scripts are installed encoded (base 64): their variables (id, mode, additional
///     updates) are added by the node script after checking the argument, never received as is.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>
    ///     Windows Update categories (stable identifiers, whatever the Windows language): security and critical ("Security only"),
    ///     drivers and upgrades (excluded by default from "All").
    /// </summary>
    public const string CategorySecurity = "0fa1201d-4330-4fa8-8ae9-b877473b6441";

    public const string CategoryCritical = "e6cf1350-c01b-414d-a61f-263d14d133b4";
    public const string CategoryUpgrades = "3689bdc8-b205-4af4-8d4a-a63924c5e9d5";
    public const string CategoryDrivers = "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0";

    /// <summary>
    ///     Pending updates of a Windows VM (read): policy that disables Windows Update, each offered update
    ///     ("wu=id|KB|title|categories|MB|type|security"), search error ("wuerr=0x8024002E"), pending reboot, winget and its programs to
    ///     update ("wg=": the winget upgrade table, read by wilco).
    /// </summary>
    public const string WindowsPending =
        """
        $ErrorActionPreference='SilentlyContinue'
        try{[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding $false}catch{}
        $o=New-Object System.Collections.Generic.List[string]
        $o.Add('tool=windows')
        $p=Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
        if($p.DisableWindowsUpdateAccess -eq 1){$o.Add('wugpo=DisableWindowsUpdateAccess')}
        if($p.WUServer){$o.Add('wsus='+$p.WUServer)}
        try{$r=(New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher().Search('IsInstalled=0 and IsHidden=0')
        foreach($u in $r.Updates){$k=@($u.KBArticleIDs)[0];$c=(@($u.Categories|ForEach-Object{$_.CategoryID}) -join ',');$s=[int]([bool]($u.MsrcSeverity));$o.Add('wu='+$u.Identity.UpdateID+'|'+$(if($k){'KB'+$k})+'|'+($u.Title -replace '\|','/')+'|'+$c+'|'+[int]($u.MaxDownloadSize/1MB)+'|'+$u.Type+'|'+$s)}}
        catch{$o.Add('wuerr='+('0x{0:X8}' -f $_.Exception.HResult))}
        if(Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'){$o.Add('reboot=1')}
        $w=Resolve-Path 'C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe\winget.exe' | Select-Object -Last 1
        if($w){$o.Add('winget=1');& $w.Path upgrade --accept-source-agreements --disable-interactivity | Select-Object -First 200 | ForEach-Object{$o.Add('wg='+$_)}}else{$o.Add('winget=0')}
        $bytes=[Text.Encoding]::UTF8.GetBytes(($o -join "`n"));$so=[Console]::OpenStandardOutput();$so.Write($bytes,0,$bytes.Length);$so.Flush()
        """;

    /// <summary>
    ///     Update of a Windows VM, detached (Start-Process): $id, $mode (all, security, plus: all plus these additional updates, winget)
    ///     and $extra (checked KBs or update identifiers) are placed before. Line-by-line log, KB by KB with its HRESULT code, then the
    ///     end (code, reboot requested and by which KB) in a .rc file. Each KB is run entirely inside its own try (a KB that breaks does
    ///     not cut off the following ones), the requested reboot is also recorded in a .reboot file read again in the summary, together
    ///     with the RebootRequired registry key; the error says its line without ever rethrowing.
    /// </summary>
    public const string WindowsRun =
        """
        $ErrorActionPreference='Continue'
        try{[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding $false}catch{}
        $d='C:\ProgramData\wilco-paquets';$log="$d\$id.log";$rc="$d\$id.rc";$rb="$d\$id.reboot"
        function L($t){Add-Content -Path $log -Value $t -Encoding UTF8}
        $code=0;$reboot=0;$why=''
        if($mode -eq 'winget'){
        $w=Resolve-Path 'C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe\winget.exe' | Select-Object -Last 1
        if($w){L 'winget upgrade --all';& $w.Path upgrade --all --silent --accept-source-agreements --accept-package-agreements --disable-interactivity 2>&1 | ForEach-Object{L $_};if($LASTEXITCODE){$code=$LASTEXITCODE}}else{L 'winget absent';$code=3}
        }else{
        try{
        $S=New-Object -ComObject Microsoft.Update.Session;$S.ClientApplicationID='wilco'
        $done=$S.CreateUpdateSearcher().QueryHistory(0,20)|Where-Object{$_.Date -gt (Get-Date).AddHours(-6) -and $_.ResultCode -eq 2}
        L ('history: {0} installed in the last 6 h' -f @($done).Count)
        L 'Microsoft.Update.Session: search IsInstalled=0 and IsHidden=0'
        $r=$S.CreateUpdateSearcher().Search('IsInstalled=0 and IsHidden=0')
        $sec='0fa1201d-4330-4fa8-8ae9-b877473b6441','e6cf1350-c01b-414d-a61f-263d14d133b4'
        $skip='3689bdc8-b205-4af4-8d4a-a63924c5e9d5','ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0'
        $x=@($extra -split ',')
        $c=New-Object -ComObject Microsoft.Update.UpdateColl
        foreach($u in $r.Updates){$ids=@($u.Categories|ForEach-Object{$_.CategoryID});$k=@($u.KBArticleIDs|ForEach-Object{'KB'+$_});$want=$false
        if(($x -contains $u.Identity.UpdateID) -or @($k|Where-Object{$x -contains $_}).Count){$want=$true}
        elseif($mode -eq 'security'){$want=[bool]@($ids|Where-Object{$sec -contains $_}).Count}
        elseif($mode -eq 'all' -or $mode -eq 'plus'){$want=(-not @($ids|Where-Object{$skip -contains $_}).Count) -and $u.Type -ne 2}
        if($want){if(-not $u.EulaAccepted){$u.AcceptEula()};[void]$c.Add($u)}}
        L ('to install: {0}' -f $c.Count)
        if($c.Count -gt 0){
        $g=$S.CreateUpdateDownloader();if(-not $g){throw 'CreateUpdateDownloader returned nothing'};$g.Updates=$c;L 'download';$dl=$g.Download();if($dl){L ('download: result {0}, 0x{1:X8}' -f $dl.ResultCode,$dl.HResult)}
        $i=0
        foreach($u in $c){$i++;$res=$null;$k=@($u.KBArticleIDs|ForEach-Object{'KB'+$_})[0];if(-not $k){$k='-'}
        try{$one=New-Object -ComObject Microsoft.Update.UpdateColl;[void]$one.Add($u);$n=$S.CreateUpdateInstaller();$n.Updates=$one
        $res=$n.Install();$h='0x{0:X8}' -f $res.HResult;if($res.ResultCode -eq 2 -or $res.ResultCode -eq 3){$t='installed'}else{$t='FAILED';$code=1}
        if($res.RebootRequired){$reboot=1;if(-not $why){$why=$k};Set-Content -Path $rb -Value $k}}
        catch{$h='0x{0:X8}  {1}' -f $_.Exception.HResult,($_.Exception.Message -replace '\s+',' ');$t='FAILED';$code=1}
        L ('[{0}/{1}] {2}  {3}  {4}  {5}{6}' -f $i,$c.Count,$k,$u.Title,$t,$h,$(if($res.RebootRequired){'  reboot required'}))}}
        }catch{$ii=$_.InvocationInfo;L ('error {0} {1} (line {2}: {3})' -f ('0x{0:X8}' -f $_.Exception.HResult),($_.Exception.Message -replace '\s+',' '),$ii.ScriptLineNumber,"$($ii.Line)".Trim());$code=2}
        try{if((New-Object -ComObject Microsoft.Update.SystemInfo).RebootRequired){$reboot=1}}catch{}
        if(Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'){$reboot=1}
        if(Test-Path $rb){$reboot=1;if(-not $why){$why="$(Get-Content $rb -Raw)".Trim()}}
        }
        L "== fin code=$code reboot=$reboot $why"
        Set-Content -Path $rc -Value "$code $reboot $why"
        """;

    /// <summary>Launcher in the Windows VM: refuses an id already started, writes the script received ($b, UTF-8 in base 64), runs it detached, returns.</summary>
    public const string WindowsLaunch =
        """
        $d='C:\ProgramData\wilco-paquets';New-Item -ItemType Directory -Force -Path $d | Out-Null
        if(Test-Path "$d\$id.log"){[Console]::Error.WriteLine("already started: $d\$id.log");exit 3}
        $f="$d\$id.ps1";[IO.File]::WriteAllText($f,[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($b)))
        New-Item -ItemType File -Force -Path "$d\$id.log" | Out-Null
        Start-Process -FilePath powershell.exe -ArgumentList '-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$f -WindowStyle Hidden
        'tool=windows'
        "started=$id"
        """;

    /// <summary>Output of a Windows update from a line ($id, $from placed before), then its end, as for Linux.</summary>
    public const string WindowsStatus =
        """
        $d='C:\ProgramData\wilco-paquets';$log="$d\$id.log";$rc="$d\$id.rc"
        if(-not (Test-Path $log)){[Console]::Error.WriteLine("no log: $log");exit 3}
        $fin=$null;if(Test-Path $rc){$fin=(Get-Content $rc -Raw).Trim()}
        $a=@(Get-Content $log -Encoding UTF8);$t=$a.Count;$last=[Math]::Min($t,$from+400)
        $o=New-Object System.Collections.Generic.List[string]
        for($i=$from;$i -lt $last;$i++){$o.Add('out='+$a[$i])}
        $o.Add("pos=$last");if($fin -and $last -ge $t){$o.Add("end=$fin")}
        $bytes=[Text.Encoding]::UTF8.GetBytes(($o -join "`n"));$so=[Console]::OpenStandardOutput();$so.Write($bytes,0,$bytes.Length);$so.Flush()
        """;

    /// <summary>Windows part of the node script: recognize a Windows VM, encode and run a PowerShell through the QEMU agent.</summary>
    public const string WindowsHelpers =
        """
        # Windows VM (QEMU agent); PowerShell in base 64 UTF-16 for -EncodedCommand; agent output decoded by qm_out.
        # Windows VM recognized first by its system type (ostype: win10, w2k8...), without waiting for the busy agent.
        # The VM writes in UTF-8, the agent returns each byte as a character (Latin-1): qm_out rebuilds the UTF-8 (otherwise the text as is).
                win_guest() { [ -f "/etc/pve/nodes/$node/qemu-server/$1.conf" ] || return 1; grep -q '^ostype: *w' "/etc/pve/nodes/$node/qemu-server/$1.conf" && return 0
                  timeout 10 qm guest cmd "$1" get-osinfo 2>/dev/null | grep -q '"mswindows"'; }
                ps_enc() { iconv -f UTF-8 -t UTF-16LE | base64 -w 0; }
                qm_out() { python3 -c 'import json, sys
        def text(s):
            try:
                s = s.encode("latin-1").decode("utf-8")
            except UnicodeError:
                pass
            return s.lstrip("\ufeff")
        try:
            r = json.load(sys.stdin)
        except ValueError:
            sys.exit(125)
        sys.stdout.buffer.write(text(r.get("out-data", "")).encode("utf-8", "replace"))
        sys.stderr.buffer.write(text(r.get("err-data", "")).encode("utf-8", "replace"))
        sys.exit(r.get("exitcode", 1) if r.get("exited") else 124)'; }
                win_exec() { timeout $(($2 + 10)) qm guest exec "$1" --timeout "$2" -- powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand "$3" | qm_out; }
                win_update() {
                  b=$( { printf "\$id='%s';\$mode='%s';\$extra='%s'\n" "$run" "$mode" "$pkgs"; printf '%s' "@WINRUN64@" | base64 -d; } | base64 -w 0)
                  win_exec "$guest" 50 "$( { printf "\$id='%s';\$b='%s'\n" "$run" "$b"; printf '%s' "@WINLAUNCH64@" | base64 -d; } | ps_enc)"
                }
                win_status() { win_exec "$guest" 30 "$( { printf "\$id='%s';\$from=%s\n" "$1" "$2"; printf '%s' "@WINSTATUS64@" | base64 -d; } | ps_enc)"; }
        """;

    private static string Utf8Base64(string script) => Convert.ToBase64String(Encoding.UTF8.GetBytes(script.Replace("\r\n", "\n", StringComparison.Ordinal)));

    /// <summary>The PowerShell of pending updates, encoded for -EncodedCommand (UTF-16 in base 64).</summary>
    public static string WindowsPendingEncoded() => Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsPending.Replace("\r\n", "\n", StringComparison.Ordinal)));

    /// <summary>Windows templates placed in the script.</summary>
    private static string WithWindows(string script) => script
        .Replace("@WINHELPERS@", WindowsHelpers.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@WINRUN64@", Utf8Base64(WindowsRun), StringComparison.Ordinal)
        .Replace("@WINLAUNCH64@", Utf8Base64(WindowsLaunch), StringComparison.Ordinal)
        .Replace("@WINSTATUS64@", Utf8Base64(WindowsStatus), StringComparison.Ordinal)
        .Replace("@WINPENDINGENC@", WindowsPendingEncoded(), StringComparison.Ordinal);
}
