using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Major version upgrade: "dist-check" (reading of a VM: system, space, held packages, pending ones, failed units,
///     repositories), "dist-upgrade" (Debian VM, detached like "pkg-update", read back by "pkg-status"), "pve8to9" (reading of
///     Proxmox's checks), "pve-upgrade" (repositories of a node rewritten then dist-upgrade in a detached systemd unit) and
///     "repo-back" (accepted third-party repositories restored for the target version). Invariants: a repository file is never
///     deleted; a copy (*.wilco-&lt;date&gt;) before any rewrite and a tar backup of /etc/apt; a third-party repository only renamed
///     (*.wilco-off-&lt;date&gt;); a file mixing Debian or Proxmox with a third party, or Proxmox in a VM: refusal before any write;
///     apt-get update failure: repositories put back as before; everything in ASCII, without apostrophes (strings of the VM).
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows the verbs of the version upgrade.</summary>
    public const int DistUpgradeSince = 71;

    /// <summary>"pve8to9": line that separates its output from the reading of the node's repositories ("dist-check" format).</summary>
    public const string SourcesMarker = "wilco-sources:";

    /// <summary>Systemd unit of "pve-upgrade".</summary>
    public const string MajorUpgradeUnit = "wilco-major.service";

    /// <summary>
    ///     Addresses and suites of a repository file: "uri=address suite" (.list, [..] options skipped), "uri=" and "suite=" (.sources);
    ///     comments ignored. Read by <see cref="DistUpgradeRules.ParseCheck" />.
    /// </summary>
    public const string DistUriAwk =
        """
        /^[ \t]*#/ { next }
        /^[ \t]*deb(-src)?[ \t]/ { i = 2; if ($i ~ /^\[/) { while (i <= NF && $i !~ /\]$/) i++; i++ } if (i <= NF) print "uri=" $i " " $(i + 1); next }
        /^[ \t]*URIs:/ { for (j = 2; j <= NF; j++) print "uri=" $j; next }
        /^[ \t]*Suites:/ { for (j = 2; j <= NF; j++) print "suite=" $j; next }
        """;

    /// <summary>Release name replaced word by word on the deb / deb-src / Suites: lines only (mirror of <see cref="DistUpgradeRules.SwapLine" />).</summary>
    public const string DistSwapAwk =
        """
        function sw(s) { if (s == from) return to; if (index(s, from "-") == 1) return to substr(s, length(from) + 1); return s }
        { line = $0; ch = 0
          if ($0 ~ /^[ \t]*deb(-src)?[ \t]/ || $0 ~ /^[ \t]*Suites:/) { for (i = 1; i <= NF; i++) { n = sw($i); if (n != $i) { $i = n; ch = 1 } } }
          if (ch) print; else print line }
        """;

    /// <summary>Common functions (node and VM): repository files, addresses, kind (mirror of <see cref="DistUpgradeRules.Kind" />), rewrite.</summary>
    public const string DistFunctions =
        """
        dist_files() ( set +f; for f in /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources; do [ ! -f "$f" ] || echo "$f"; done; return 0 )
                dist_uris() { awk "@DISTURIAWK@" "$1"; }
                dist_kind() {
                  o=; p=; t=
                  for u in $(dist_uris "$1" | sed -n "s/^uri=\([^ ]*\).*/\1/p"); do
                    h=$(printf "%s" "$u" | sed -n -E "s#^([a-z]+[+])?https?://([A-Za-z0-9.-]+).*#\2#p" | tr "A-Z" "a-z")
                    case "$h" in
                      debian.org|*.debian.org) o=1 ;;
                      download.proxmox.com|enterprise.proxmox.com) p=1 ;;
                      *) t=1 ;;
                    esac
                  done
                  if [ -n "$t" ] && [ -n "$o$p" ]; then echo mixed; elif [ -n "$t" ]; then echo third; elif [ -n "$p" ]; then echo proxmox; elif [ -n "$o" ]; then echo official; else echo empty; fi
                }
                dist_swap() { awk -v from="$2" -v to="$3" "@DISTSWAPAWK@" "$1"; }
        """;

    /// <summary>
    ///     Scripts run in the VM (strings between apostrophes in the node script: never an apostrophe here). "dist_check": read only.
    ///     "dist_run" (started by pkg_launch, log and end read back by "pkg-status"): system read again, refusal before any write (mixed
    ///     file, Proxmox, no Debian repository), tar backup, Debian repositories rewritten, third parties renamed, apt-get update
    ///     (failure: everything put back, code 20), upgrade --without-new-pkgs then full-upgrade (modified configuration files kept),
    ///     then accepted third-party repositories restored for the target version (refused by apt: disabled again). End:
    ///     "code reboot reason". Codes: 10-14 refusal without touching anything, 20 repositories put back, 21-22 packages partly
    ///     changed (return to the snapshot offered).
    /// </summary>
    public const string DistUpgradeProbe =
        """
        @DISTNODEFUNCS@
        dist_check='export LC_ALL=C
                @DISTFUNCS@
                [ ! -r /etc/os-release ] || . /etc/os-release
                echo "os=${ID:-} ver=${VERSION_ID:-} code=${VERSION_CODENAME:-}"
                echo "free=$(df -Pk / | awk "NR==2 {print \$4}")"
                if mountpoint -q /boot 2>/dev/null; then echo "boot=$(df -Pk /boot | awk "NR==2 {print \$4}")"; fi
                if command -v apt-get >/dev/null 2>&1; then
                  apt-mark showhold 2>/dev/null | head -n 50 | sed "s/^/held=/"
                  echo "pend=$(apt-get -s -o Debug::NoLocking=1 dist-upgrade 2>/dev/null | grep -c "^Inst ")"
                fi
                echo "failed=$(systemctl --failed --no-legend --plain 2>/dev/null | grep -c .)"
                for f in $(dist_files); do echo "file=$f"; dist_uris "$f" | head -n 40; done'
                dist_run='id=$1; from=$2; to=$3; keep=$(printf "%s" "${4:-}" | tr "," " ")
                log=/var/log/wilco-paquets-$id.log; rc=/var/log/wilco-paquets-$id.rc
                exec >>"$log" 2>&1
                export DEBIAN_FRONTEND=noninteractive APT_LISTCHANGES_FRONTEND=none NEEDRESTART_MODE=a LC_ALL=C
                o="-o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold -o DPkg::Lock::Timeout=@LOCKWAIT@"
                fin() { echo "== fin code=$1 reboot=$2 $3"; echo "$1 $2 $3" > "$rc"; exit 0; }
                @DISTFUNCS@
                cur=$([ ! -r /etc/os-release ] || . /etc/os-release; echo "${ID:-}:${VERSION_CODENAME:-}")
                [ "$cur" = "debian:$from" ] || { echo "wilco: refused: system $cur is not debian:$from"; fin 10 0 "not-$from"; }
                echo "wilco: step=checks"
                n=0
                for f in $(dist_files); do
                  case $(dist_kind "$f") in
                    mixed) echo "wilco: refused: $f mixes debian and another repo"; fin 13 0 mixed ;;
                    proxmox) echo "wilco: refused: $f is a proxmox repo"; fin 13 0 proxmox ;;
                    official) n=$((n + 1)) ;;
                  esac
                done
                [ "$n" -gt 0 ] || { echo "wilco: refused: no debian repo"; fin 14 0 no-debian; }
                d=$(date +%Y%m%d-%H%M%S); sw=; off=
                echo "wilco: step=backup"
                mkdir -p /var/backups && tar -C / -czf "/var/backups/wilco-apt-$d.tar.gz" etc/apt || fin 11 0 backup
                echo "wilco: backup /var/backups/wilco-apt-$d.tar.gz"
                undo() { for f in $sw; do cat "$f.wilco-$d" > "$f"; done; for f in $off; do mv "$f.wilco-off-$d" "$f"; done; echo "wilco: sources restored"; }
                echo "wilco: step=sources"
                for f in $(dist_files); do
                  case $(dist_kind "$f") in
                    official) if cp -p "$f" "$f.wilco-$d" && dist_swap "$f.wilco-$d" "$from" "$to" > "$f"; then sw="$sw $f"; echo "wilco: sources $f: $from -> $to"; else undo; fin 12 0 sources; fi ;;
                    third) if mv "$f" "$f.wilco-off-$d"; then off="$off $f"; echo "wilco: repo disabled: $f"; else undo; fin 12 0 sources; fi ;;
                  esac
                done
                echo "wilco: step=update"
                apt-get -o DPkg::Lock::Timeout=@LOCKWAIT@ update || { undo; fin 20 0 update; }
                echo "wilco: step=upgrade"
                apt-get -y $o upgrade --without-new-pkgs || fin 21 0 upgrade
                echo "wilco: step=full-upgrade"
                apt-get -y $o full-upgrade || fin 22 0 full-upgrade
                echo "wilco: step=repos"
                for f in $off; do
                  b=${f##*/}; k=
                  for x in $keep; do [ "$x" != "$b" ] || k=1; done
                  if [ -n "$k" ] && [ "${f%/*}" = /etc/apt/sources.list.d ]; then
                    dist_swap "$f.wilco-off-$d" "$from" "$to" > "$f"
                    if apt-get -o DPkg::Lock::Timeout=@LOCKWAIT@ update >/dev/null 2>&1; then echo "wilco: repo enabled for $to: $f"
                    else mv "$f" "$f.wilco-refused-$d"; echo "wilco: repo refused by apt: $f"; fi
                  else echo "wilco: repo left disabled: $f"; fi
                done
                fin 0 1 dist-upgrade'
        """;

    /// <summary>
    ///     Node functions (outside the strings of the VM): "dist_node_repos from to" rewrites the Debian and Proxmox repositories,
    ///     renames the third-party ones; refusal before any write (system not on "from", Ceph repository older than Squid, mixed file,
    ///     no Debian or Proxmox repository); "dist_node_undo" puts them back. "dist_node_back from to files" restores the accepted
    ///     third-party repositories.
    /// </summary>
    public const string DistNodeFunctions =
        """
        @DISTFUNCS@
        dist_node_repos() {
          cur=$([ ! -r /etc/os-release ] || . /etc/os-release; echo "${VERSION_CODENAME:-}")
          [ "$cur" = "$1" ] || { echo "system is $cur, not $1" >&2; exit 3; }
          for f in $(dist_files); do
            if grep -Eq "ceph-(reef|quincy|pacific)" "$f" && [ "$(dist_kind "$f")" != empty ]; then echo "ceph repo older than squid in $f: upgrade ceph first" >&2; exit 3; fi
          done
          n=0
          for f in $(dist_files); do
            case $(dist_kind "$f") in
              mixed) echo "$f mixes debian or proxmox with another repo" >&2; exit 3 ;;
              official|proxmox) n=$((n + 1)) ;;
            esac
          done
          [ "$n" -gt 0 ] || { echo "no debian or proxmox repo" >&2; exit 3; }
          dd=$(date +%Y%m%d-%H%M%S); dsw=; doff=
          mkdir -p /var/backups && tar -C / -czf "/var/backups/wilco-apt-$dd.tar.gz" etc/apt || { echo "backup of /etc/apt failed" >&2; exit 3; }
          echo "wilco: backup /var/backups/wilco-apt-$dd.tar.gz"
          for f in $(dist_files); do
            case $(dist_kind "$f") in
              official|proxmox) if cp -p "$f" "$f.wilco-$dd" && dist_swap "$f.wilco-$dd" "$1" "$2" > "$f"; then dsw="$dsw $f"; echo "wilco: sources $f: $1 -> $2"; else dist_node_undo; echo "rewrite failed: $f" >&2; exit 3; fi ;;
              third) if mv "$f" "$f.wilco-off-$dd"; then doff="$doff $f"; echo "wilco: repo disabled: $f"; else dist_node_undo; exit 3; fi ;;
            esac
          done
        }
        dist_node_undo() { for f in $dsw; do cat "$f.wilco-$dd" > "$f"; done; for f in $doff; do mv "$f.wilco-off-$dd" "$f"; done; echo "wilco: sources restored"; }
        dist_node_back() {
          set +f
          dnb_files=$(for f in /etc/apt/sources.list.d/*.wilco-off-*; do [ ! -f "$f" ] || echo "$f"; done)
          set -f
          for f in $dnb_files; do
            [ -f "$f" ] || continue
            b=${f##*/}; b=${b%%.wilco-off-*}; k=
            for x in $(printf "%s" "$3" | tr "," " "); do [ "$x" != "$b" ] || k=1; done
            t=/etc/apt/sources.list.d/$b
            if [ -z "$k" ]; then echo "wilco: repo left disabled: $t"; continue; fi
            [ ! -e "$t" ] || { echo "wilco: repo already present: $t"; continue; }
            dist_swap "$f" "$1" "$2" > "$t"
            if apt-get -o DPkg::Lock::Timeout=@LOCKWAIT@ update >/dev/null 2>&1; then echo "wilco: repo enabled for $2: $t"
            else mv "$t" "$t.wilco-refused-$(date +%Y%m%d-%H%M%S)"; echo "wilco: repo refused by apt: $t"; fi
          done
          return 0
        }
        """;

    /// <summary>Cases placed in the script's "case".</summary>
    public const string DistUpgradeCommands =
        """
        dist-check) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}$' || refuse
            pkg_in "$arg" 120 "$dist_check" ;;
          dist-upgrade) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:[a-z]{3,12}:[a-z]{3,12}:[a-z0-9]{6,16}(:@REPONAME@(,@REPONAME@){0,@KEEPMORE@})?$' || refuse
            guest=${arg%%:*}; rest=${arg#*:}; from=${rest%%:*}; rest=${rest#*:}; to=${rest%%:*}; rest=${rest#*:}; run=${rest%%:*}; keep=
            case "$rest" in *:*) keep=${rest#*:} ;; esac
            [ -f "/etc/pve/nodes/$node/qemu-server/$guest.conf" ] || { echo "VM $guest missing on $node" >&2; exit 3; }
            pkg_in "$guest" 50 "$pkg_launch" "$dist_run" "$run" "$from" "$to" "$keep" ;;
          pve8to9) no_arg
            command -v pve8to9 >/dev/null 2>&1 || { echo "pve8to9 absent: proxmox-ve 8.4 needed" >&2; exit 3; }
            timeout 600 pve8to9 --full 2>&1 | sed 's/\x1b\[[0-9;]*m//g' || true
            echo "@SOURCESMARK@"
            (. /etc/os-release 2>/dev/null; echo "os=${ID:-} ver=${VERSION_ID:-} code=${VERSION_CODENAME:-}")
            for f in $(dist_files); do echo "file=$f"; dist_uris "$f" | head -n 40; done ;;
          pve-upgrade) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[a-z]{3,12}:[a-z]{3,12}$' || refuse
            major_unit=@MAJORUNIT@
            journalctl -f -n 0 -o cat -u "$major_unit" &
            follow=$!
            trap 'kill "$follow" 2>/dev/null || true' EXIT
            status=0
            if systemctl is-active --quiet "$major_unit"; then
              echo "major upgrade already running: waiting for its end"
              while systemctl is-active --quiet "$major_unit"; do sleep 2; done
              if systemctl is-failed --quiet "$major_unit"; then status=1; fi
            else
              dist_node_repos "${arg%%:*}" "${arg#*:}"
              echo "wilco: step=update"
              if ! apt-get -o DPkg::Lock::Timeout=@LOCKWAIT@ update; then dist_node_undo; kill "$follow" 2>/dev/null || true; echo "apt-get update failed: sources restored" >&2; exit 4; fi
              echo "wilco: step=dist-upgrade"
              systemctl reset-failed "$major_unit" >/dev/null 2>&1 || true
              systemd-run --unit="$major_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive --setenv=APT_LISTCHANGES_FRONTEND=none \
                sh -c 'apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold -o DPkg::Lock::Timeout=@LOCKWAIT@ dist-upgrade' || status=$?
            fi
            sleep 1
            kill "$follow" 2>/dev/null || true
            [ "$status" -eq 0 ] || { echo "major upgrade failed (code $status): journalctl -u $major_unit" >&2; exit 1; } ;;
          repo-back) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[a-z]{3,12}:[a-z]{3,12}(:@REPONAME@(,@REPONAME@){0,@KEEPMORE@})?$' || refuse
            from=${arg%%:*}; rest=${arg#*:}; to=${rest%%:*}; keep=
            case "$rest" in *:*) keep=${rest#*:} ;; esac
            dist_node_back "$from" "$to" "$keep" ;;
        """;

    /// <summary>Repository file name accepted by the script (like <see cref="DistUpgradeRules.IsRepoName" />).</summary>
    private const string RepoNamePattern = @"[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)";

    /// <summary>Templates placed in the script.</summary>
    private static string WithDistUpgrade(string script)
    {
        static string Lf(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal);
        var functions = Lf(DistFunctions)
            .Replace("@DISTURIAWK@", ShDoubleQuoted(DistUriAwk), StringComparison.Ordinal)
            .Replace("@DISTSWAPAWK@", ShDoubleQuoted(DistSwapAwk), StringComparison.Ordinal);
        return script
            .Replace("@DISTUPGRADE@", Lf(DistUpgradeProbe), StringComparison.Ordinal)
            .Replace("@DISTNODEFUNCS@", Lf(DistNodeFunctions), StringComparison.Ordinal)
            .Replace("@DISTFUNCS@", functions, StringComparison.Ordinal)
            .Replace("@DISTCOMMANDS@", Lf(DistUpgradeCommands), StringComparison.Ordinal)
            .Replace("@MAJORUNIT@", MajorUpgradeUnit, StringComparison.Ordinal)
            .Replace("@SOURCESMARK@", SourcesMarker, StringComparison.Ordinal)
            .Replace("@REPONAME@", RepoNamePattern, StringComparison.Ordinal)
            .Replace("@KEEPMORE@", (DistUpgradeRules.KeepMax - 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@LOCKWAIT@", PackagesLockWaitSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
