using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Package updates in VMs: three script commands, all on a VM of the node (QEMU agent, qm guest exec) or a container (pct exec),
///     never on the node itself. "pkg-update" runs apt or dnf detached in the VM (systemd unit wilco-paquets-&lt;id&gt;, otherwise
///     setsid: the QEMU agent may restart during its own update) and returns at once; "pkg-status" reads the output again from a
///     line, then the end (code, reboot needed); "pkg-pending" reads the pending updates (read only). Arguments checked by the
///     script; packages are passed as arguments, never in a script.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that updates the packages of VMs.</summary>
    public const int PackagesSince = 25;

    /// <summary>
    ///     Everything sent into the VM in pure ASCII (the QEMU agent of Debian 13 fails on an accented argument: code 125 on every VM).
    ///     The three commands require it: an older script is updated before "pkg-update", and reads are refused ("old script") rather
    ///     than run.
    /// </summary>
    public const int PackagesAsciiSince = 26;

    /// <summary>"pkg-update": maximum named packages ("one package" mode: the package and those of its source).</summary>
    public const int PackagesMax = 20;

    /// <summary>"pkg-status": maximum output lines returned per call (bound of the script).</summary>
    public const int PackagesStatusLines = 400;

    /// <summary>"pkg-pending": maximum pending updates returned per VM (bound of the script).</summary>
    public const int PackagesPendingMax = 2000;

    /// <summary>
    ///     "Reboot needed?" for rpm VMs (AlmaLinux, Rocky, RHEL, CentOS, Fedora), where the "needs-restarting" binary (yum-utils) no
    ///     longer exists: "needs-restarting -r", then "dnf needs-restarting -r", then "dnf5 needs-restarting -r" (exit 1 and "Reboot is
    ///     required" = yes, 0 = no, any other case = command absent or failed), as a last resort the running kernel compared with the
    ///     newest installed one (rpm). Returns rb = 0 (no), 1 (yes) or ? (unknown: never "no" without having read it) and rbwhy (what
    ///     requires it). Pure ASCII, without apostrophes (script string). Debian and Ubuntu: /var/run/reboot-required only, as before.
    /// </summary>
    public const string PackagesRebootCheck =
        """
        rb_try() { rbt=; ! command -v timeout >/dev/null 2>&1 || rbt="timeout 120"; rbo=$($rbt "$@" 2>&1); rbr=$?
            [ $rbr != 0 ] || return 0
            if [ $rbr = 1 ]; then case $rbo in *"eboot is required"*) rbwhy=$(printf "%s\n" "$rbo" | sed -n "s/^ *[*] *//p" | tr "\n" " " | head -c 200); return 1 ;; esac; fi
            return 2; }
          rb_kernel() {
            rbk=$(uname -r); rbl=$(rpm -q --qf "%{VERSION}-%{RELEASE}.%{ARCH}\n" kernel-core kernel 2>/dev/null | grep -E "^[0-9]" | sort -uV)
            [ -n "$rbl" ] || return 2
            printf "%s\n" "$rbl" | grep -Fxq "$rbk" || return 2
            [ "$(printf "%s\n" "$rbl" | tail -n 1)" != "$rbk" ] || return 0
            rbwhy="kernel-$(printf "%s\n" "$rbl" | tail -n 1)"; return 1
          }
          rb_check() {
            rb="?"; rbwhy=
            for rbc in "needs-restarting" "dnf needs-restarting" "dnf5 needs-restarting"; do
              set -- $rbc -r; command -v "$1" >/dev/null 2>&1 || continue
              rb_try "$@"; rbx=$?; [ $rbx != 2 ] || continue
              rb=$rbx; return 0
            done
            if command -v rpm >/dev/null 2>&1; then rb_kernel; rbx=$?; [ $rbx = 2 ] || rb=$rbx; fi
            return 0
          }
        """;

    /// <summary>
    ///     Scripts run in the VM (strings between apostrophes in the node script: never an apostrophe here). "launch": refuses an id
    ///     already started, says which tool, detaches "run"; "run": apt or dnf depending on the mode (configuration files kept, dpkg
    ///     lock waited for), then the reboot needed (/var/run/reboot-required, needs-restarting -r); "status": output from a line, end;
    ///     "pending": pending updates, read only (lists already cached for apt, dnf check-update). In pure ASCII, like everything sent
    ///     into the VM (the QEMU agent of Debian 13 fails on an accented argument); the messages read by the application are stable
    ///     codes ("already started", "no log", "no apt or dnf"), translated by it.
    /// </summary>
    public const string PackagesProbe =
        """
        pkg_launch='r=$1; shift
                log=/var/log/wilco-paquets-$1.log
                [ ! -e "$log" ] || { echo "already started: $log" >&2; exit 3; }
                @APPTOOL@
                [ "$tool" != truenas-core ] || { echo "truenas core: out of support" >&2; exit 4; }
                [ -n "$tool" ] || { echo "no apt or dnf in the VM" >&2; exit 4; }
                echo "tool=$tool"
                : > "$log"
                if [ -d /run/systemd/system ] && command -v systemd-run >/dev/null 2>&1; then
                  systemd-run --unit="wilco-paquets-$1" --quiet --collect /bin/sh -c "$r" sh "$@"
                elif command -v setsid >/dev/null 2>&1; then
                  setsid sh -c "$r" sh "$@" </dev/null >/dev/null 2>&1 &
                else
                  daemon -f sh -c "$r" sh "$@" </dev/null >/dev/null 2>&1
                fi
                echo "started=$1"'
                pkg_run='id=$1; mode=$2; pkgs=$(printf "%s" "${3:-}" | tr "," " ")
                log=/var/log/wilco-paquets-$id.log; rc=/var/log/wilco-paquets-$id.rc
                exec >>"$log" 2>&1
                export DEBIAN_FRONTEND=noninteractive LC_ALL=C
                code=0; reboot=0; why=
                @APPTOOL@
                if [ -n "$app" ]; then
                  @APPRUN@
                elif command -v apt-get >/dev/null 2>&1; then
                  o="-o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold -o DPkg::Lock::Timeout=@LOCKWAIT@"
                  # End-of-life Debian repositories. Invariants: a repository file is never deleted; only the suites in
                  # error are rewritten; backup (*.wilco-<date>) before any write; nothing on a non-Debian repository (only deb.,
                  # security. and ftp.*.debian.org); no Debian version upgrade; a single retry; second run: nothing to change.
                  apt_eol() { tail -n "+$1" "$log" | awk "@EOLAWK@" | sort -u | tr "\n" " "; }
                  apt_archive() {
                    d=$(date +%Y%m%d-%H%M%S); t=/var/log/wilco-paquets-$id.tmp; ch=
                    for f in /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources; do
                      [ -f "$f" ] || continue
                      awk -v suites=" $1 " "@ARCHAWK@" "$f" > "$t" || continue
                      if [ -s "$t" ] && ! cmp -s "$f" "$t"; then cp -p "$f" "$f.wilco-$d" && cat "$t" > "$f" && ch=1 && echo "wilco: rewritten $f (backup $f.wilco-$d)"; fi
                    done
                    rm -f "$t"
                    a=archive.debian.org; ! grep -qs "^ID=ubuntu" /etc/os-release || a=old-releases.ubuntu.com
                    if [ -n "$ch" ]; then for s in $1; do echo "wilco: archived repo: $s -> $a"; done; return 0; fi
                    echo "wilco: end of life repo left as is: $1"; return 1
                  }
                  apt_mode() {
                    case $mode in
                      all) apt-get -y $o --with-new-pkgs upgrade || code=$? ;;
                      security) sec=$(apt-get -s --with-new-pkgs upgrade 2>/dev/null | awk "/^Inst / && /-security/ {print \$2}" | sort -u | tr "\n" " ")
                        if [ -n "$sec" ]; then apt-get -y $o install --only-upgrade $sec || code=$?; else echo "0 upgraded, 0 newly installed: no security update"; fi ;;
                      pkg) apt-get -y $o install --only-upgrade $pkgs || code=$? ;;
                      *) echo "mode $mode: Windows only"; code=2 ;;
                    esac
                  }
                  n=$(($(wc -l < "$log") + 1))
                  apt-get -o DPkg::Lock::Timeout=@LOCKWAIT@ update || true
                  eol=$(apt_eol "$n")
                  if [ -n "$eol" ] && apt_archive "$eol"; then apt-get -o DPkg::Lock::Timeout=@LOCKWAIT@ update || true; fi
                  n=$(($(wc -l < "$log") + 1))
                  apt_mode
                  if [ "$code" != 0 ]; then
                    eol=$(apt_eol "$n")
                    if [ -n "$eol" ] && apt_archive "$eol"; then echo "wilco: retry after archive"; code=0; apt-get -o DPkg::Lock::Timeout=@LOCKWAIT@ update || true; apt_mode; fi
                  fi
                else
                  d=dnf; command -v dnf >/dev/null 2>&1 || d=yum
                  # End-of-life CentOS 7/8, AlmaLinux and Rocky. Invariants: a .repo file is never deleted; only the
                  # sections of an official mirror of the family in error are rewritten (mirrorlist commented out, baseurl to the vault); backup
                  # (*.wilco-<date>, which yum does not read) before any write; RHEL never touched (no public repository); no version upgrade;
                  # a single retry; second run: nothing to change.
                  os=$(. /etc/os-release 2>/dev/null; echo "${ID:-}")
                  yum_eol() { tail -n "+$1" "$log" | awk -v os="$os" "@YUMEOLAWK@" | sort -u | tr "\n" " "; }
                  yum_archive() {
                    dt=$(date +%Y%m%d-%H%M%S); t=/var/log/wilco-paquets-$id.tmp; ch=
                    for f in /etc/yum.repos.d/*.repo; do
                      [ -f "$f" ] || continue
                      awk -v suites=" $1 " "@YUMARCHAWK@" "$f" > "$t" || continue
                      if [ -s "$t" ] && ! cmp -s "$f" "$t"; then cp -p "$f" "$f.wilco-$dt" && cat "$t" > "$f" && ch=1 && echo "wilco: rewritten $f (backup $f.wilco-$dt)"; fi
                    done
                    rm -f "$t"
                    if [ -n "$ch" ]; then for s in $1; do echo "wilco: archived repo: $s -> vault"; done; $d clean all >/dev/null 2>&1 || true; return 0; fi
                    echo "wilco: end of life repo left as is: $1"; return 1
                  }
                  yum_mode() {
                    case $mode in
                      all) $d -y upgrade || code=$? ;;
                      security) $d -y upgrade --security || code=$? ;;
                      pkg) $d -y upgrade $pkgs || code=$? ;;
                      *) echo "mode $mode: Windows only"; code=2 ;;
                    esac
                  }
                  n=$(($(wc -l < "$log") + 1))
                  yum_mode
                  if [ "$code" != 0 ]; then
                    eol=$(yum_eol "$n")
                    if [ -n "$eol" ] && yum_archive "$eol"; then echo "wilco: retry after archive"; code=0; yum_mode; fi
                  fi
                fi
                if [ "$reboot" != 0 ]; then :
                elif [ -e /var/run/reboot-required ]; then reboot=1; why=$(tr "\n" " " < /var/run/reboot-required.pkgs 2>/dev/null | head -c 200)
                elif [ -n "$app" ] || command -v apt-get >/dev/null 2>&1; then :
                else @RBCHECK@
                  rb_check; reboot=$rb; why=$rbwhy; fi
                echo "== fin code=$code reboot=$reboot $why"
                echo "$code $reboot $why" > "$rc"'
                pkg_status='log=/var/log/wilco-paquets-$1.log; rc=/var/log/wilco-paquets-$1.rc
                [ -e "$log" ] || { echo "no log: $log" >&2; exit 3; }
                fin=; [ ! -e "$rc" ] || fin=$(cat "$rc")
                total=$(wc -l < "$log" | tr -d " "); last=$(($2 + @STATUSLINES@)); [ "$total" -ge "$last" ] || last=$total
                [ "$last" -le "$2" ] || sed -n "$(($2 + 1)),${last}p" "$log" | sed "s/^/out=/"
                echo "pos=$last"
                [ -z "$fin" ] || [ "$last" -lt "$total" ] || echo "end=$fin"'
                pkg_pending='export LC_ALL=C
                @APPTOOL@
                if [ -n "$app" ] || [ "$tool" = truenas-core ]; then
                  @APPPENDING@
                elif command -v apt >/dev/null 2>&1; then
                  echo tool=apt
                  apt list --upgradable 2>/dev/null | grep "/" | head -n @MAXPENDING@ | sed "s/^/pend=/"
                elif command -v dnf >/dev/null 2>&1; then
                  echo tool=dnf
                  timeout 120 dnf -q check-update 2>/dev/null | awk "NF==3 && \$1 ~ /\\./ {print \"pend=\" \$1 \" \" \$2}" | head -n @MAXPENDING@
                  timeout 120 dnf -q updateinfo list --security 2>/dev/null | awk "NF>=3 {print \"psec=\" \$3}" | head -n @MAXPENDING@
                fi
                if [ -e /var/run/reboot-required ]; then echo "reboot=1 $(tr "\n" " " < /var/run/reboot-required.pkgs 2>/dev/null | head -c 200)"
                elif [ -z "$app" ] && ! command -v apt-get >/dev/null 2>&1; then
                  @RBCHECK@
                  rb_check; [ "$rb" = 0 ] || echo "reboot=$rb $rbwhy"; fi'
                # A script (and its arguments) run in a VM of the node or a container, bounded in time; output of the QEMU agent
                # decoded (out-data, err-data, code; qm_out, for Linux too). Windows: goes through win_guest first;
                # recognized here only if the agent answered after the 10 s of win_guest, "agent busy" (code 75), to be read again later.
                pkg_in() {
                  g=$1; secs=$2; s=$3; shift 3
                  if [ -f "/etc/pve/nodes/$node/lxc/$g.conf" ]; then
                    timeout $((secs + 10)) pct exec "$g" -- sh -c "$s" sh "$@"
                  elif [ -f "/etc/pve/nodes/$node/qemu-server/$g.conf" ]; then
                    if timeout 10 qm guest cmd "$g" get-osinfo 2>/dev/null | grep -q '"mswindows"'; then echo "windows guest: agent busy (get-osinfo over 10 s), retry later" >&2; return 75; fi
                    timeout $((secs + 10)) qm guest exec "$g" --timeout "$secs" -- sh -c "$s" sh "$@" | qm_out
                  else
                    echo "VM $g missing on $node" >&2; return 3
                  fi
                }
                # "pkg-update no.:mode:id[:package,…]": mode all, security or pkg (named packages, @MAXPKGNAMES@ at most, and only those);
                # Windows: plus (everything and these extra updates: ticked drivers and upgrades), winget (programs).
                pkg_arg() {
                  printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:(all|security|pkg|plus|winget):[a-z0-9]{6,16}(:[A-Za-z0-9][A-Za-z0-9+._-]{0,99}(,[A-Za-z0-9][A-Za-z0-9+._-]{0,99}){0,@MAXPKGMORE@})?$' || refuse
                  guest=${arg%%:*}; rest=${arg#*:}; mode=${rest%%:*}; rest=${rest#*:}; run=${rest%%:*}; pkgs=
                  case "$rest" in *:*) pkgs=${rest#*:} ;; esac
                  case "$mode:$pkgs" in pkg:|plus:|all:?*|security:?*|winget:?*) refuse ;; esac
                }
                @WINHELPERS@
        """;

    /// <summary>
    ///     An official Debian suite at end of life (Release missing or 404, packages 404 on the security mirror) is switched to
    ///     archive.debian.org during "pkg-update", then the update is run again once. <see cref="NodeSshCommand.PkgUpdate" /> requires it.
    /// </summary>
    public const int PackagesArchiveSince = 45;

    /// <summary>
    ///     Official Debian suites (deb., security., ftp.*.debian.org) in error in the apt output: "no longer has a Release file", or an
    ///     "Err: " line followed by "404 Not Found" (Release or package). One suite per line. Never an apostrophe (script string).
    /// </summary>
    public const string PackagesEolAwk =
        """
        function off(u) { sub(/^[^h]*/, "", u); return u ~ /^https?:\/\/(deb|security|ftp\.[a-z0-9.-]+)\.debian\.org(\/|$)/ || u ~ /^https?:\/\/(archive|security|[a-z][a-z]\.archive)\.ubuntu\.com(\/|$)/ }
        function ok(s) { if (s ~ /^[a-z]+(-[a-z]+)*$/) print s }
        /^E: The repository / && / Release. (no longer has|does not have) a Release file/ { if (off($4)) ok($5); p = ""; next }
        /^(Err|Ign):[0-9]+ / { p = $0; next }
        /^ *404 +Not Found/ { if (p != "") { split(p, a, " "); s = a[3]; sub(/\/.*/, "", s); if (off(a[2])) ok(s) } p = ""; next }
        { p = "" }
        """;

    /// <summary>
    ///     Rewrite of a repository file to archive.debian.org: only the "deb" / "deb-src" lines of an official Debian URL (/debian,
    ///     /debian-security) whose suite is in "suites", with "check-valid-until=no" on those lines only; in deb822 (.sources), a stanza
    ///     with a single URL whose suites are all in error (otherwise left). Everything else copied as is.
    /// </summary>
    public const string PackagesArchiveAwk =
        """
        function dest(u) {
          if (u ~ /^https?:\/\/(deb|ftp\.[a-z0-9.-]+)\.debian\.org\/debian\/?$/) return "http://archive.debian.org/debian"
          if (u ~ /^https?:\/\/(deb|security|ftp\.[a-z0-9.-]+)\.debian\.org\/debian-security\/?$/ || u ~ /^https?:\/\/security\.debian\.org\/?$/) return "http://archive.debian.org/debian-security"
          if (u ~ /^https?:\/\/(archive|security|[a-z][a-z]\.archive)\.ubuntu\.com\/ubuntu\/?$/) return "http://old-releases.ubuntu.com/ubuntu"
          return ""
        }
        function has(s) { return index(suites, " " s " ") > 0 }
        function flush(   k, f, nu, ui, u, ns, all, cv, bad, j, nd) {
          nu = 0; ns = 0; cv = 0; bad = 0; all = 1
          for (k = 1; k <= n; k++) {
            if (b[k] ~ /^[ \t]/) bad = 1
            else if (tolower(b[k]) ~ /^uris:/) { ui = k; nu = split(substr(b[k], 6), f, " "); u = f[1] }
            else if (tolower(b[k]) ~ /^suites:/) { ns = split(substr(b[k], 8), f, " "); for (j = 1; j <= ns; j++) if (!has(f[j])) all = 0 }
            else if (tolower(b[k]) ~ /^check-valid-until:/) cv = 1
          }
          nd = (nu == 1) ? dest(u) : ""
          for (k = 1; k <= n; k++) {
            if (!bad && nd != "" && ns > 0 && all && k == ui) { print "URIs: " nd; if (!cv && nd ~ /debian/) print "Check-Valid-Until: no" } else print b[k]
          }
          n = 0
        }
        FILENAME ~ /\.sources$/ { if ($0 ~ /^[ \t]*$/) { flush(); print; next } b[++n] = $0; next }
        $1 ~ /^deb(-src)?$/ {
          i = 2
          if ($2 ~ /^\[/) { while (i < NF && $i !~ /\]$/) i++; i++ }
          nd = dest($i)
          if (nd != "" && i < NF && has($(i + 1))) {
            $i = nd
            if ($0 !~ /check-valid-until/ && nd ~ /debian/) { if (i > 2) sub(/\]$/, " check-valid-until=no]", $(i - 1)); else $1 = $1 " [check-valid-until=no]" }
            print; next
          }
        }
        { print }
        END { if (n) flush() }
        """;

    /// <summary>
    ///     CentOS 7 / 8 (mirror.centos.org mirrors removed), AlmaLinux and Rocky at end of life are switched to their vault during
    ///     "pkg-update", then the update is run again once; RHEL is only named (no public repository).
    ///     <see cref="NodeSshCommand.PkgUpdate" /> requires it.
    /// </summary>
    public const int PackagesVaultSince = 46;

    /// <summary>
    ///     End-of-life families in the dnf / yum output (variable "os" = ID from /etc/os-release): CentOS on any failure of an official
    ///     mirror (empty mirrorlist, baseurl not found, 404, name removed from DNS); AlmaLinux / Rocky only on a 404 from their own
    ///     mirror or an empty mirrorlist of an official repository (never a DNS outage or a third-party repository); RHEL on a 403 / 404
    ///     from the Red Hat CDN.
    /// </summary>
    public const string PackagesYumEolAwk =
        """
        function say(f) { if (os == f) print f }
        /mirrorlist\.centos\.org|mirror\.centos\.org/ && /resolve|404|Errno 14|curl#|Curl error/ { say("centos"); next }
        /No URLs in mirrorlist|Cannot find a valid baseurl/ { say("centos") }
        /No URLs in mirrorlist/ && /for repo .(baseos|appstream|extras|powertools|crb|ha|highavailability|resilientstorage|plus|devel|nfv|rt|sap|saphana)(-[a-z]+)?./ { say("almalinux"); say("rocky"); next }
        /404/ && /almalinux\.org/ { say("almalinux"); next }
        /404/ && /rockylinux\.org/ { say("rocky"); next }
        /cdn\.redhat\.com/ && /403|404/ { say("rhel") }
        """;

    /// <summary>
    ///     Rewrite of a .repo file to the vault of each family in "suites": in a section whose baseurl (active or commented out) is an
    ///     official mirror of the family and whose mirrorlist / metalink, if any, is official too, the mirrorlist and the metalink are
    ///     commented out and the baseurl points to the vault (mirror.centos.org → vault.centos.org, repo.almalinux.org/almalinux →
    ///     vault.almalinux.org, dl.rockylinux.org/$contentdir → dl.rockylinux.org/vault/rocky). Everything else copied as is.
    /// </summary>
    public const string PackagesYumArchiveAwk =
        """
        function has(s) { return index(suites, " " s " ") > 0 }
        function dest(u) {
          if (has("centos") && sub(/^https?:\/\/mirror\.centos\.org\//, "http://vault.centos.org/", u)) return u
          if (has("almalinux") && sub(/^https?:\/\/repo\.almalinux\.org\/almalinux\//, "https://vault.almalinux.org/", u)) return u
          if (has("rocky") && sub(/^https?:\/\/dl\.rockylinux\.org\/(\$contentdir|pub\/rocky)\//, "https://dl.rockylinux.org/vault/rocky/", u)) return u
          return ""
        }
        function own(u) { return u ~ /^https?:\/\/(mirrorlist\.centos\.org|mirrors\.almalinux\.org|mirrors\.rockylinux\.org)\// }
        function val(l) { sub(/^[^=]*=[ \t]*/, "", l); return l }
        function flush(   k, l, bu, nd, bad) {
          bu = 0; bad = 0
          for (k = 1; k <= n; k++) {
            l = b[k]
            if (l ~ /^#?[ \t]*baseurl[ \t]*=/ && !bu) bu = k
            else if (l ~ /^[ \t]*(mirrorlist|metalink)[ \t]*=/ && !own(val(l))) bad = 1
            else if (l ~ /^[ \t]+[^ \t#]/) bad = 1
          }
          nd = (bu && !bad) ? dest(val(b[bu])) : ""
          for (k = 1; k <= n; k++) {
            if (nd != "" && k == bu) print "baseurl=" nd
            else if (nd != "" && b[k] ~ /^[ \t]*(mirrorlist|metalink)[ \t]*=/) print "#" b[k]
            else print b[k]
          }
          n = 0
        }
        /^\[/ { flush() }
        { b[++n] = $0 }
        END { flush() }
        """;

    /// <summary>
    ///     PfSense, OPNsense and TrueNAS SCALE updated like other VMs (same button, snapshot before, output followed).
    ///     Invariants: never an automatic reboot of a firewall or a NAS (reboot offered and armed); "all" mode only; never a major
    ///     update (same pfSense branch, same OPNsense series, same TrueNAS train); TrueNAS CORE (FreeBSD) refused.
    ///     <see cref="NodeSshCommand.PkgUpdate" /> requires it.
    /// </summary>
    public const int PackagesAppliancesSince = 48;

    /// <summary>
    ///     Tool of the VM (placed at the head of "launch", "run" and "pending"): appliances first (TrueNAS SCALE keeps a disabled
    ///     apt-get), then apt, dnf, yum. FreeBSD: POSIX /bin/sh, the QEMU agent's PATH without /usr/local. "app_major": the "2.7",
    ///     "25.04" level of a version ("2.7.2_1", "25.04.2.1").
    /// </summary>
    public const string PackagesApplianceTool =
        """
        PATH=$PATH:/usr/local/sbin:/usr/local/bin; export PATH; tool=; app=
                if command -v pfSense-upgrade >/dev/null 2>&1 && [ -f /etc/version ]; then tool=pfsense; app=1
                elif command -v opnsense-update >/dev/null 2>&1 && command -v opnsense-version >/dev/null 2>&1; then tool=opnsense; app=1
                elif command -v midclt >/dev/null 2>&1; then if [ "$(uname -s)" = Linux ]; then tool=truenas; app=1; else tool=truenas-core; fi
                elif command -v apt-get >/dev/null 2>&1; then tool=apt
                elif command -v dnf >/dev/null 2>&1; then tool=dnf
                elif command -v yum >/dev/null 2>&1; then tool=yum; fi
                app_major() { printf "%s" "$1" | sed "s/^[^0-9]*//; s/^\([0-9]*\.[0-9]*\).*/\1/"; }
        """;

    /// <summary>
    ///     "run" for an appliance ("all" mode only). Sources: pfSense-upgrade (github.com/pfsense/FreeBSD-ports,
    ///     sysutils/pfSense-upgrade: "-c" returns 2 and "&lt;version&gt; version of pfSense is available", "-R" does not reboot);
    ///     opnsense-update (github.com/opnsense/update, opnsense-update.8: "-p" packages of the series, "-c -bk" returns 0 if base or
    ///     kernel to install, "-u" major never passed, never a reboot); TrueNAS (api.truenas.com: 25.10 "update.status" and
    ///     "update.run" {reboot, train, version}; before that, "update.check_available" and "update.update" {reboot}).
    /// </summary>
    public const string PackagesApplianceRun =
        """
        # Appliances. Invariants: never an automatic reboot (offered and armed like the other VMs); mode all only;
                  # never a major upgrade (same pfSense branch, same OPNsense series, same TrueNAS train); TrueNAS CORE refused at launch.
                  case $mode in all) ;; *) echo "mode $mode: not for $tool"; code=2 ;; esac
                  if [ "$code" != 0 ]; then :
                  elif [ "$tool" = pfsense ]; then
                    cur=$(cut -d- -f1 /etc/version 2>/dev/null); chk=$(pfSense-upgrade -c 2>&1); rc=$?; printf "%s\n" "$chk"
                    new=$(printf "%s\n" "$chk" | awk "/ version of .* is available/ {v = \$1} END {print v}")
                    if [ "$rc" = 2 ] && [ -n "$new" ] && [ "$(app_major "$new")" != "$(app_major "$cur")" ]; then echo "wilco: major upgrade $cur -> $new not run"; code=6
                    elif [ "$rc" = 0 ] || [ "$rc" = 2 ]; then pfSense-upgrade -y -R || code=$?
                    else code=$rc; fi
                    kp=$(pkg-static query -g %n "pfSense-kernel-*" 2>/dev/null | head -n 1)
                    if [ -n "$kp" ] && [ -n "$(pkg-static annotate -q -S "$kp" next_stage 2>/dev/null)" ]; then reboot=1; why="pfSense $new"
                    elif [ "$(freebsd-version -k 2>/dev/null)" != "$(uname -r)" ]; then reboot=1; why="pfSense kernel"; fi
                  elif [ "$tool" = opnsense ]; then
                    opnsense-update -p || code=$?
                    if [ "$code" = 0 ] && opnsense-update -c -bk; then opnsense-update -bk || code=$?; [ "$code" != 0 ] || { reboot=1; why="OPNsense base kernel"; }; fi
                  else
                    cur=$(midclt call system.version_short 2>/dev/null | tr -d "\""); api=run
                    st=$(midclt call update.status 2>/dev/null) || { api=update; st=$(midclt call update.check_available 2>&1) || code=$?; }
                    printf "%s\n" "$st" | head -c 4000; echo
                    nt=$(printf "%s" "$st" | python3 -c "@TNPY@" 2>/dev/null); new=${nt%% *}; train=${nt#* }
                    if [ "$code" != 0 ]; then :
                    elif [ "$new" = error ]; then echo "wilco: truenas update status error"; code=7
                    elif [ "$new" = reboot ]; then reboot=1; why="TrueNAS"
                    elif [ -z "$new" ] || [ "$new" = - ]; then echo "0 upgraded: TrueNAS $cur up to date"
                    elif [ "$(app_major "$new")" != "$(app_major "$cur")" ]; then echo "wilco: major upgrade $cur -> $new not run"; code=6
                    elif [ "$api" = run ]; then t=null; [ "$train" = - ] || t="\"$train\""
                      midclt call --job update.run "{\"reboot\": false, \"train\": $t, \"version\": \"$new\"}" || code=$?
                      [ "$code" != 0 ] || { reboot=1; why="TrueNAS $new"; }
                    else midclt call --job update.update "{\"reboot\": false}" || code=$?; [ "$code" != 0 ] || { reboot=1; why="TrueNAS $new"; }; fi
                  fi
        """;

    /// <summary>
    ///     "pending" for an appliance, read only: an available major comes out as "major=" (never as "pend="); packages through
    ///     "pkg-static upgrade -n" (FreeBSD); TrueNAS CORE: the tool only (unsupported).
    /// </summary>
    public const string PackagesAppliancePending =
        """
        echo "tool=$tool"
                  if [ "$tool" = truenas ]; then
                    cur=$(midclt call system.version_short 2>/dev/null | tr -d "\"")
                    st=$(timeout 120 midclt call update.status 2>/dev/null) || st=$(timeout 120 midclt call update.check_available 2>/dev/null)
                    nt=$(printf "%s" "$st" | python3 -c "@TNPY@" 2>/dev/null); new=${nt%% *}
                    case $new in reboot) echo "reboot=1 TrueNAS" ;; error|-|"") ;; *) if [ "$(app_major "$new")" = "$(app_major "$cur")" ]; then echo "pend=TrueNAS $new"; else echo "major=$new"; fi ;; esac
                  elif [ "$tool" != truenas-core ]; then
                    if [ "$tool" = pfsense ]; then
                      cur=$(cut -d- -f1 /etc/version 2>/dev/null)
                      new=$(timeout 120 pfSense-upgrade -c 2>/dev/null | awk "/ version of .* is available/ {v = \$1} END {print v}")
                      if [ -n "$new" ]; then if [ "$(app_major "$new")" = "$(app_major "$cur")" ]; then echo "pend=pfSense $new"; else echo "major=$new"; fi; fi
                    elif timeout 120 opnsense-update -c -bk >/dev/null 2>&1; then echo "pend=opnsense-base-kernel"; fi
                    timeout 120 pkg-static upgrade -n 2>/dev/null | awk "\$3 == \"->\" {sub(/:\$/, \"\", \$1); print \"pend=\" \$1 \" \" \$4}" | head -n @MAXPENDING@
                    [ "$(freebsd-version -k 2>/dev/null)" = "$(uname -r)" ] || echo "reboot=1 kernel"
                  fi
        """;

    /// <summary>
    ///     TrueNAS update status (JSON output of "update.status" in 25.10, otherwise of "update.check_available") reduced to
    ///     "version train": "error", "reboot" (already installed) or "-" (nothing) instead of the version. One line (python3 -c).
    /// </summary>
    public const string PackagesTrueNasPy =
        """import json,sys; d=json.load(sys.stdin); s=d.get("status"); o=isinstance(s,dict); n=(s.get("new_version") or {}) if o else {}; c=(s.get("current_version") or {}) if o else {}; v="error" if d.get("code")=="ERROR" else (n.get("version") if o else (d.get("version") if s=="AVAILABLE" else ("reboot" if s=="REBOOT_REQUIRED" else None))); print(v or "-", c.get("train") or "-")""";

    /// <summary>awk program placed between double quotes in the script: backslash, dollar, quote and backtick escaped.</summary>
    public static string ShDoubleQuoted(string awk) => awk.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("\\", "\\\\", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal).Replace("`", "\\`", StringComparison.Ordinal);

    /// <summary>Cases of the commands placed in the script's "case".</summary>
    public const string PackagesCommands =
        """
        pkg-update) pkg_arg
                    if win_guest "$guest"; then win_update; else pkg_in "$guest" 50 "$pkg_launch" "$pkg_run" "$run" "$mode" "$pkgs"; fi ;;
                  pkg-status) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:[a-z0-9]{6,16}:(0|[1-9][0-9]{0,8})$' || refuse
                    guest=${arg%%:*}; rest=${arg#*:}
                    if win_guest "$guest"; then win_status "${rest%%:*}" "${rest#*:}"; else pkg_in "$guest" 30 "$pkg_status" "${rest%%:*}" "${rest#*:}"; fi ;;
                  pkg-pending) listen_arg
                    for guest in $guests; do
                      echo "guest=$guest"
                      if win_guest "$guest"; then guest_mark win_exec "$guest" 280 @WINPENDINGENC@ || echo "exit=$?"
                      else guest_mark pkg_in "$guest" 280 "$pkg_pending" || echo "exit=$?"; fi
                      echo "guest-end=$guest"
                    done ;;
        """;

    /// <summary>"pkg-update" and "pkg-status" wait for the dpkg lock (unattended-upgrades) at most this number of seconds (bound of the script).</summary>
    public const int PackagesLockWaitSeconds = 300;

    /// <summary>Templates placed in the script.</summary>
    private static string WithPackages(string script) => WithWindows(script
        .Replace("@PACKAGES@", PackagesProbe.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@APPRUN@", PackagesApplianceRun.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@APPPENDING@", PackagesAppliancePending.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@RBCHECK@", PackagesRebootCheck.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@APPTOOL@", PackagesApplianceTool.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@TNPY@", ShDoubleQuoted(PackagesTrueNasPy), StringComparison.Ordinal)
        .Replace("@EOLAWK@", ShDoubleQuoted(PackagesEolAwk), StringComparison.Ordinal)
        .Replace("@ARCHAWK@", ShDoubleQuoted(PackagesArchiveAwk), StringComparison.Ordinal)
        .Replace("@YUMEOLAWK@", ShDoubleQuoted(PackagesYumEolAwk), StringComparison.Ordinal)
        .Replace("@YUMARCHAWK@", ShDoubleQuoted(PackagesYumArchiveAwk), StringComparison.Ordinal)
        .Replace("@PKGCOMMANDS@", PackagesCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@LOCKWAIT@", PackagesLockWaitSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@STATUSLINES@", PackagesStatusLines.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@MAXPENDING@", PackagesPendingMax.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@MAXPKGNAMES@", PackagesMax.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@MAXPKGMORE@", (PackagesMax - 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
}
