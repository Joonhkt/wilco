#!/bin/sh
# wilco: the only commands allowed to its maintenance SSH key (authorized_keys: restrict,pty,command=... ; restrict,command=... for an old script).
# wilco-maint version=@VERSION@
set -eu
set -f
export DEBIAN_FRONTEND=noninteractive
version=@VERSION@
# Hash of the script content (two scripts with the same version but different content are not the same).
content=@SCRIPTHASH@
node=$(hostname)
self=/usr/local/sbin/wilco-maint
conf=/etc/wilco-maint
toolkit=/usr/share/javascript/proxmox-widget-toolkit/proxmoxlib.js
# Folder that holds the files of the automatic returns, moved by the tests alone: refused for root (sshd passes no such variable either).
root=${WILCO_MAINT_ROOT:-}
[ -z "$root" ] || [ "$(id -u)" -ne 0 ] || { echo "WILCO_MAINT_ROOT : réservé aux essais" >&2; exit 2; }
# wilco's public signing key (SubjectPublicKeyInfo in base64); empty: no replacement by self-update.
signing_key='@SIGNKEY@'
sig_marker='# wilco-signature ecdsa-p256-sha256 '
unit=/etc/systemd/system/wilco-cpu-governor.service
# Unit of the chosen governor, run again at each boot: rewritten only if it changes, enabled.
governor_unit() {
  printf '%s\n' '[Unit]' 'Description=wilco : governor CPU choisi (wilco-maint)' '' '[Service]' 'Type=oneshot' \
    'Environment=SSH_ORIGINAL_COMMAND=governor-boot' "ExecStart=$self" '' '[Install]' 'WantedBy=multi-user.target' > "$unit.new"
  if cmp -s "$unit.new" "$unit"; then rm -f "$unit.new"; else mv "$unit.new" "$unit"; systemctl daemon-reload; fi
  systemctl enable --quiet wilco-cpu-governor.service
}
# A command word and at most one argument, checked by the command that expects it: nothing else is accepted.
set -- ${SSH_ORIGINAL_COMMAND:-}
cmd=${1:-}
arg=${2:-}
refuse() { echo "commande refusée : ${SSH_ORIGINAL_COMMAND:-}" >&2; exit 2; }
[ $# -le 2 ] || refuse
no_arg() { [ -z "$arg" ] || refuse; }
# Script received through self-update signed by wilco (last line: marker then base64 DER ECDSA P-256 SHA-256 signature of
# all the lines before), verified by openssl with the key carried here; the file keeps only the signed lines.
signed_body() {
  [ -n "$signing_key" ] && command -v openssl >/dev/null 2>&1 || return 1
  last=$(tail -n 1 "$1")
  case "$last" in "$sig_marker"*) ;; *) return 1 ;; esac
  printf '%s\n' "${last#"$sig_marker"}" | base64 -d > "$1.sig" 2>/dev/null || return 1
  head -n -1 "$1" > "$1.body" || return 1
  { echo '-----BEGIN PUBLIC KEY-----'; printf '%s\n' "$signing_key" | fold -w 64; echo '-----END PUBLIC KEY-----'; } > "$1.pub"
  openssl dgst -sha256 -verify "$1.pub" -signature "$1.sig" "$1.body" >/dev/null 2>&1 || return 1
  mv "$1.body" "$1"
  rm -f "$1.sig" "$1.pub"
}
# True if version $1 is older than $2: an old integer before any version of wilco, a beta or an rc before its final version.
version_key() { case "$1" in *.*) printf '%s\n' "$1" | tr '-' '~' ;; *) printf '0~%s\n' "$1" ;; esac; }
version_older() {
  one=$(version_key "$1")
  two=$(version_key "$2")
  [ "$one" != "$two" ] && [ "$(printf '%s\n' "$one" "$two" | LC_ALL=C sort -V | head -n 1)" = "$one" ]
}
word_arg() { case "$arg" in ''|*[!a-z0-9_]*) refuse ;; esac; }
# Ceph service (osd.N without leading zero, mon, mgr or mds with a node name) then its systemd unit, checked before anything.
ceph_service_arg() {
  printf '%s' "$arg" | grep -Eq '^(osd\.(0|[1-9][0-9]{0,4})|(mon|mgr|mds)\.[A-Za-z0-9][A-Za-z0-9.-]{0,62})$' || refuse
  ceph_unit="ceph-${arg%%.*}@${arg#*.}.service"
}
# "osd-create": a whole disk (sdX, vdX, nvmeXnY); "osd-destroy": an OSD number without leading zero.
disk_arg() {
  printf '%s' "$arg" | grep -Eq '^(sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+)$' || refuse
  [ -b "/dev/$arg" ] || { echo "disque /dev/$arg introuvable sur $node" >&2; exit 3; }
}
# "osd-create disk:class:encrypted" (class hdd, ssd, nvme or _: detected; encrypted 0 or 1).
# "osd-create disk:class:encrypted:db:wal", DB and WAL on a separate whole disk (_: none), never the OSD's disk.
osd_opts() {
  opts=
  case "$arg" in
    *:*) rest=${arg#*:}
      arg=${arg%%:*}
      printf '%s' "$rest" | grep -Eq '^(_|hdd|ssd|nvme):(0|1)(:(_|sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+):(_|sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+))?$' || refuse
      oo_cls=${rest%%:*}
      rest=${rest#*:}
      [ "$oo_cls" = _ ] || opts="--crush-device-class $oo_cls"
      [ "${rest%%:*}" = 0 ] || opts="$opts --encrypted 1"
      case "$rest" in *:*) rest=${rest#*:}
        oo_db=${rest%%:*}
        oo_wal=${rest#*:}
        [ "$oo_db" != "$arg" ] && [ "$oo_wal" != "$arg" ] || refuse
        [ "$oo_db" = _ ] || opts="$opts --db_dev /dev/$oo_db"
        [ "$oo_wal" = _ ] || opts="$opts --wal_dev /dev/$oo_wal" ;;
      esac ;;
  esac
}
osd_arg() { case "$arg" in ''|*[!0-9]*|0?*) refuse ;; esac; [ ${#arg} -le 5 ] || refuse; }
# "crush-site": "site" or "site/zone" (each name: a letter or a digit then letters, digits, - _ . ; 64 at most;
# never default; zone distinct from the site), or "_" (outside any site). Hyphens, dots and capitals (existing CRUSH names);
# first character alphanumeric (never taken for an option), newline rejected before grep (which reads line by line).
crush_name() {
  case "$1" in ''|default|*'
'*) refuse ;; esac
  printf '%s' "$1" | LC_ALL=C grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' || refuse
}
site_arg() {
  site=
  zone=
  [ "$arg" = _ ] && return 0
  site=${arg%%/*}
  crush_name "$site"
  case "$arg" in */*) zone=${arg#*/}; crush_name "$zone"; [ "$zone" != "$site" ] || refuse ;; esac
}
# Levels of the sites and zones of the map, "site_type zone_type": the site is the level of the buckets already placed under
# the default root (datacenter, room, rack, zone…), datacenter if there are none; the zone, that of the buckets under these sites, otherwise
# room under a higher level, otherwise the level just below the site ("host": no zone possible).
crush_levels() {
  ceph osd crush dump -f json | python3 -c '
import json, sys
d = json.load(sys.stdin)
ids = {t["name"]: t["type_id"] for t in d["types"]}
names = {t["type_id"]: t["name"] for t in d["types"]}
bs = {b["id"]: b for b in d["buckets"]}
kids = lambda b: [bs[i["id"]] for i in b.get("items", []) if i["id"] in bs and bs[i["id"]]["type_name"] not in ("host", "osd")]
root = next((b for b in d["buckets"] if b["name"] == "default"), None)
sites = kids(root) if root else []
st = sites[0]["type_name"] if sites else "datacenter"
zones = [z for s in sites for z in kids(s)]
zt = zones[0]["type_name"] if zones else ("room" if ids.get("room", 99) < ids.get(st, 0) else names.get(ids.get(st, 2) - 1, "host"))
print(st, zt)'
}
# Bucket of a site or a zone, created with the wanted type if missing; if it exists, its type is kept (in $btype), except for a node, a
# disk or a root (rejected).
crush_bucket() {
  type=$(ceph osd crush dump -f json | python3 -c 'import json, sys; print(" ".join(b["type_name"] for b in json.load(sys.stdin)["buckets"] if b["name"] == sys.argv[1]))' "$1")
  case "$type" in
    '') ceph osd crush add-bucket "$1" "$2"; btype=$2 ;;
    host|osd|root|*' '*) echo "$1 : déjà un bucket $type" >&2; exit 3 ;;
    *) btype=$type ;;
  esac
}
# Current site and zone of a node, "site zone", "-" for none (like the reading of the sites): the site is the datacenter bucket above
# it, otherwise the first level under the root; the zone, the room bucket under the site, otherwise the next level.
crush_place() {
  ceph osd crush tree -f json | python3 -c 'import json, sys; ns = json.load(sys.stdin)["nodes"]; up = {c: n for n in ns for c in n.get("children", [])}; me = next((n for n in ns if n["name"] == sys.argv[1] and n["type"] == "host"), None); f = lambda n: [] if n is None else [n] + f(up.get(n["id"])); chain = list(reversed(f(me)[1:]))[1:]; i = next((k for k, n in enumerate(chain) if n["type"] == "datacenter"), 0); below = chain[i + 1:]; zone = next((n for n in below if n["type"] == "room"), below[0] if below else None); print(chain[i]["name"] if chain else "-", zone["name"] if chain and zone else "-")' "$1"
}
# Old site or old zone of the moved node: removed from the map if it is left empty and under the default root, nothing else.
drop_if_empty() {
  [ "$1" = - ] && return 0
  if ceph osd crush tree -f json | python3 -c 'import json, sys; ns = json.load(sys.stdin)["nodes"]; up = {c: n for n in ns for c in n.get("children", [])}; me = next((n for n in ns if n["name"] == sys.argv[1] and n["type"] not in ("host", "osd", "root")), None); f = lambda n: [] if n is None else [n] + f(up.get(n["id"])); sys.exit(0 if me is not None and not me.get("children") and f(me)[-1]["name"] == "default" else 1)' "$1"; then
    ceph osd crush rm "$1"
  fi
}
# "delnode": another node of the cluster (host name, never this one), whose state is read from /etc/pve/.members.
node_arg() {
  printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9.-]{0,62}$' || refuse
  [ "$arg" != "$node" ] || { echo "$arg est le nœud qui lance la commande : refusé" >&2; exit 3; }
}
member_state() {
  python3 -c 'import json, sys; n = json.load(open("/etc/pve/.members")).get("nodelist", {}).get(sys.argv[1]); print("absent" if n is None else ("online" if n.get("online") else "offline"))' "$1"
}
# The folder of a removed node is deleted: never with the configuration of a VM or of a container in it.
no_confs() {
  set +f
  for conf in "/etc/pve/nodes/$1"/qemu-server/*.conf "/etc/pve/nodes/$1"/lxc/*.conf; do
    if [ -e "$conf" ]; then echo "VM ou conteneur encore sur $1 ($conf) : à déplacer d'abord" >&2; exit 3; fi
  done
  set -f
}
# Node removal: "guest-confs", "conf-move", "conf-drop" target another node, offline.
offline_node() {
  state=$(member_state "$1")
  [ "$state" = offline ] || { echo "$1 n'est pas un nœud hors ligne du cluster ($state)" >&2; exit 3; }
}
# "node:vmid[:target]": names and numbers checked; the VM configuration on this node, in $conf (folder in $folder).
conf_arg() {
  case "$arg" in *:*) ;; *) refuse ;; esac
  src=${arg%%:*}
  rest=${arg#*:}
  vmid=${rest%%:*}
  dst=
  case "$rest" in *:*) dst=${rest#*:} ;; esac
  printf '%s' "$src" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9.-]{0,62}$' || refuse
  [ -z "$dst" ] || printf '%s' "$dst" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9.-]{0,62}$' || refuse
  case "$vmid" in ''|*[!0-9]*|0*) refuse ;; esac
  [ ${#vmid} -le 9 ] || refuse
  [ "$src" != "$node" ] || { echo "$src est le nœud qui lance la commande : refusé" >&2; exit 3; }
  offline_node "$src"
  conf=
  folder=
  for kind in qemu-server lxc; do
    if [ -f "/etc/pve/nodes/$src/$kind/$vmid.conf" ]; then conf="/etc/pve/nodes/$src/$kind/$vmid.conf"; folder=$kind; fi
  done
  [ -n "$conf" ] || { echo "VM $vmid introuvable sur $src" >&2; exit 3; }
}
# Non-shared storages of the disks of a configuration (storage.cfg read again: shared type or "shared 1"), CD drives excluded.
local_disks() {
  python3 -c '
import re, sys
shared = {"rbd", "cephfs", "nfs", "cifs", "glusterfs", "iscsi", "iscsidirect", "pbs", "zfs"}
st = {}
cur = None
for line in open("/etc/pve/storage.cfg"):
    m = re.match(r"^(\S+):\s*(\S+)", line)
    if m:
        cur = m.group(2)
        st[cur] = m.group(1) in shared
    elif cur and re.match(r"^\s+shared\s+1\s*$", line):
        st[cur] = True
bad = set()
for line in open(sys.argv[1]):
    if line.startswith("["):
        break
    m = re.match(r"^(?:(?:ide|sata|scsi|virtio|efidisk|tpmstate)\d+|rootfs|mp\d+):\s*([^,\s]+)(.*)$", line)
    if not m or m.group(1) == "none" or "media=cdrom" in m.group(2):
        continue
    vol = m.group(1)
    name = vol.split(":", 1)[0] if ":" in vol else vol
    if ":" not in vol or not st.get(name):
        bad.add(name)
print(" ".join(sorted(bad)))' "$1"
}
# Keys of a node in known_hosts: its lines (by name) and those with the same key (by address).
forget_host_keys() {
  python3 -c '
import sys
path, name = sys.argv[1], sys.argv[2]
lines = open(path).read().splitlines()
names = lambda l: l.split()[0].split(",") if l.split() else []
keys = {" ".join(l.split()[1:3]) for l in lines if name in names(l)}
kept = [l for l in lines if not (name in names(l) or (l.split() and " ".join(l.split()[1:3]) in keys))]
if len(kept) != len(lines):
    open(path, "w").write("\n".join(kept) + ("\n" if kept else ""))
print("known_hosts=" + str(len(lines) - len(kept)))' "$1" "$2"
}
# Monitor of a removed node taken out of ceph.conf: its [mon.node] section and its address in mon_host.
forget_mon_conf() {
  python3 -c '
import re, sys
name, path = sys.argv[1], "/etc/pve/ceph.conf"
text = open(path).read().splitlines()
out, addr, skip = [], None, False
for line in text:
    s = line.strip()
    if s.startswith("["):
        skip = s == "[mon." + name + "]"
    if skip:
        m = re.match(r"^(public_addr|mon_addr|public addr|mon addr)\s*=\s*(\S+)", s)
        if m:
            addr = m.group(2)
        continue
    out.append(line)
if addr:
    for i, line in enumerate(out):
        m = re.match(r"^(\s*mon[_ ]host\s*=\s*)(.*)$", line)
        if m:
            toks = [t for t in re.split(r"[\s,]+", m.group(2)) if t and t != addr and (addr + ":") not in t]
            out[i] = m.group(1) + " ".join(toks)
if out != text:
    open(path, "w").write("\n".join(out) + "\n")' "$1"
}
cpu_governor() { cat /sys/devices/system/cpu/cpu0/cpufreq/scaling_governor 2>/dev/null || true; }
cpu_governors() { cat /sys/devices/system/cpu/cpu0/cpufreq/scaling_available_governors 2>/dev/null || true; }
set_governor() {
  set +f
  for f in /sys/devices/system/cpu/cpu*/cpufreq/scaling_governor; do
    if [ -w "$f" ]; then echo "$1" > "$f"; fi
  done
  set -f
}
boot_governor() {
  if [ -s "$conf/governor" ] && systemctl is-enabled --quiet wilco-cpu-governor.service 2>/dev/null; then cat "$conf/governor"; fi
}
# Packages being installed: by the units of "upgrade" and "pve-upgrade", or by anybody else (lock of dpkg). The file itself is compared, not
# its inode number alone: the lock of a container, on another file system, may have the same one. Needs root, as on a node: another account
# does not see the open files of the others and would find nothing.
packages_busy() {
  systemctl is-active --quiet wilco-upgrade.service && return 0
  systemctl is-active --quiet wilco-major.service && return 0
  for pb_pid in $(awk '$2 == "POSIX" && $4 == "WRITE" { print $5 }' /proc/locks 2>/dev/null | sort -u); do
    for pb_fd in $(ls "/proc/$pb_pid/fd" 2>/dev/null || true); do
      if [ "/proc/$pb_pid/fd/$pb_fd" -ef /var/lib/dpkg/lock-frontend ] || [ "/proc/$pb_pid/fd/$pb_fd" -ef /var/lib/dpkg/lock ]; then return 0; fi
    done
  done
  return 1
}
# apt in a detached systemd unit (wilco-upgrade): the SSH connection may drop, the update runs to the end;
# its output is followed here until it ends. Already running (started by someone else): its end is awaited; its real
# outcome is returned (failed unit: code 1), no longer "succeeded" whatever happens.
# $1: what apt does; then the packages, if it does not update them all: the end of another update says nothing of them, theirs starts after it.
up_apt='apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold'
node_upgrade() {
  up_run=$1; shift
  upgrade_unit=wilco-upgrade.service
  apt_ready
  journalctl -f -n 0 -o cat -u "$upgrade_unit" &
  follow=$!
  status=0
  while [ $# -gt 0 ] && systemctl is-active --quiet "$upgrade_unit"; do sleep 2; done
  if [ $# -eq 0 ] && systemctl is-active --quiet "$upgrade_unit"; then
    echo "mise à jour déjà en cours : fin attendue"
    while systemctl is-active --quiet "$upgrade_unit"; do sleep 2; done
    if systemctl is-failed --quiet "$upgrade_unit"; then status=1; fi
  else
    systemctl reset-failed "$upgrade_unit" >/dev/null 2>&1 || true
    systemd-run --unit="$upgrade_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive sh -c "$up_run" sh "$@" || status=$?
  fi
  sleep 1
  kill "$follow" 2>/dev/null || true
  [ "$status" -eq 0 ] || { echo "mise à jour en échec (code $status) : journalctl -u $upgrade_unit" >&2; exit "$status"; }
}
nag_state() {
  if [ ! -f "$toolkit" ]; then echo unknown
  elif grep -q "void({ //Ext.Msg.show" "$toolkit"; then echo removed
  elif grep -q "No valid sub" "$toolkit"; then echo present
  else echo unknown; fi
}
ipv4() {
  case "$1" in ''|*[!0-9.]*|.*|*.|*..*) return 1 ;; esac
  n=0
  for octet in $(echo "$1" | tr '.' ' '); do
    n=$((n + 1))
    case "$octet" in 0?*) return 1 ;; esac
    [ ${#octet} -le 3 ] && [ "$octet" -le 255 ] || return 1
  done
  [ "$n" -eq 4 ]
}
# "route": hops:wait:ip,ip…; bounded here too, IPv4 only (no name, no option).
route_arg() {
  case "$arg" in ''|*[!0-9.,:]*) refuse ;; esac
  hops=${arg%%:*}; rest=${arg#*:}; wait=${rest%%:*}; targets=${rest#*:}
  case "$hops" in ''|*[!0-9]*) refuse ;; esac
  case "$wait" in ''|*[!0-9]*) refuse ;; esac
  case "$targets" in ''|*:*|,*|*,|*,,*) refuse ;; esac
  [ "$hops" -ge 1 ] && [ "$hops" -le 30 ] && [ "$wait" -ge 1 ] && [ "$wait" -le 5 ] || refuse
  targets=$(echo "$targets" | tr ',' ' ')
  count=0
  for target in $targets; do
    count=$((count + 1))
    ipv4 "$target" || refuse
  done
  [ "$count" -le 16 ] || refuse
}
# "join": "member,fingerprint,link0[,link1]", IPv4 and Proxmox SHA-256 fingerprint (uppercase hexadecimal), nothing else.
join_arg() {
  case "$arg" in ''|*[!0-9A-F.,:]*) refuse ;; esac
  [ "$(printf '%s' "$arg" | tr -cd , | wc -c)" -le 3 ] || refuse
  member=$(printf '%s' "$arg" | cut -d, -f1)
  fp=$(printf '%s' "$arg" | cut -d, -f2)
  link0=$(printf '%s' "$arg" | cut -d, -f3)
  link1=$(printf '%s' "$arg" | cut -d, -f4)
  ipv4 "$member" || refuse
  ipv4 "$link0" || refuse
  [ -z "$link1" ] || ipv4 "$link1" || refuse
  printf '%s' "$fp" | grep -Eq '^([0-9A-F]{2}:){31}[0-9A-F]{2}$' || refuse
}
# "listen": VM numbers separated by commas, without leading zero, bounded.

listen_arg() {
  case "$arg" in ''|*[!0-9,]*|,*|*,|*,,*) refuse ;; esac
  guests=$(echo "$arg" | tr ',' ' ')
  count=0
  for guest in $guests; do
    count=$((count + 1))
    case "$guest" in 0*) refuse ;; esac
  done
  [ "$count" -le 64 ] || refuse
}
# Runs a command that a guest answers and keeps in the file $3 the first $1 bytes of its two outputs. Through a pipe: with the file itself,
# root of a container could fill the node. Beyond, "stop" ends the command, "drop" lets it go on without the rest. A process left in the
# background of a container holds the pipe: once the command has ended, nobody reads it any more after one second without anything new, ten
# at most. The file "on" tells that the reader has started: on a loaded node, its silence before is not an end.
guest_keep() {
  gk_max=$1; gk_rest=$2; gk_f=$3; shift 3; gk_rc=0
  gk_d=$(mktemp -d) && mkfifo -m 600 "$gk_d/out" || { rm -rf "$gk_d"; echo "maint: no room in /tmp of $node" >&2; return 125; }
  timeout 3600 sh -c ': >"$3"; stdbuf -o0 head -c "$1"; [ "$2" = stop ] || exec cat >/dev/null' sh "$gk_max" "$gk_rest" "$gk_d/on" <"$gk_d/out" >"$gk_f" &
  gk_pid=$!
  ( "$@" ) >"$gk_d/out" 2>&1 || gk_rc=$?
  { gk_n=0
    while gk_s=$(wc -c <"$gk_f"); sleep 1; gk_n=$((gk_n + 1)); [ "$gk_n" -lt 10 ]; do
      [ -e "$gk_d/on" ] && [ "$(wc -c <"$gk_f")" = "$gk_s" ] && break
    done; kill "$gk_pid"; } </dev/null >/dev/null 2>&1 &
  gk_end=$!
  wait "$gk_pid" 2>/dev/null || true
  kill "$gk_end" 2>/dev/null || true
  rm -rf "$gk_d"
  return "$gk_rc"
}
# Output of a guest, read through a file, with its own guest=/guest-end= lines neutralised (a guest cannot forge the block of another).
# Longer than 491520 bytes, nothing of it is given, and the next guest is read.
guest_mark() {
  gm_f=$(mktemp); gm_rc=0
  guest_keep $((491520 + 1)) stop "$gm_f" "$@" || gm_rc=$?
  if [ "$(wc -c <"$gm_f")" -gt 491520 ]; then echo "wilco: output too long"; gm_rc=153
  else sed 's/^guest\(-end\)\{0,1\}=/_&/' "$gm_f"; fi
  rm -f "$gm_f"
  return "$gm_rc"
}
# A qm guest exec whose agent does not answer in time (host error got timeout
# from guest-exec-status, or agent is not running, on a loaded VM) made the whole read unreadable although the next try works.
# Replayed up to 3 times (read-only commands), only on those two host errors, never on an output of the VM.
guest_exec() {
  ge_limit=$1; ge_vm=$2; shift 2; ge_try=1
  while :; do
    # Its code goes by another way than its output, bounded before the memory of the node holds it.
    ge_f=$(mktemp)
    ge_rc=$({ { ge_c=0; timeout "$ge_limit" qm guest exec "$ge_vm" "$@" 2>&1 3>&- || ge_c=$?; echo "$ge_c" >&3; } | head -c $((491520 + 1)) >"$ge_f"; } 3>&1)
    ge_out=$(cat "$ge_f"); rm -f "$ge_f"
    if [ "$ge_rc" -ne 0 ] && [ "$ge_try" -lt 3 ]; then
      case "$ge_out" in
        *"qga command"*"got timeout"*|*"guest agent is not running"*) ge_try=$((ge_try + 1)); sleep 1; continue ;;
      esac
    fi
    break
  done
  printf '%s\n' "$ge_out"
  return "$ge_rc"
}
# "listen" read in the VM: listening ports, then what names and links them: established connections, titles of web
# pages, databases, Docker containers. Read-only; only the variables that name a database leave a container. A
# site that redirects (301, 302) gives the title of the destination page, 3 redirects at most. Software (system,
# programs, versions, headers and generator tag of sites, WordPress, dpkg or rpm packages, 5000 at most); Windows: an
# encoded PowerShell, 60 s at most. SELinux context of the script, rpm error, apk packages (Alpine).
# On Windows, exact build and installed KBs (MSRC vulnerabilities).
# Docker is read first, with a wider PATH (pct exec has the minimal PATH; a timeout cut the end of the output).
probe='ss -tlnpH 2>/dev/null || netstat -tlnp 2>/dev/null
PATH=$PATH:/usr/local/bin:/usr/bin:/snap/bin:/opt/bin; export PATH
if command -v docker >/dev/null 2>&1; then
  timeout 10 docker ps --format "{{.Names}}|{{.Image}}|{{.Ports}}|{{.Label \"com.docker.compose.project\"}}|{{.Label \"com.docker.compose.service\"}}|{{.Label \"com.docker.compose.depends_on\"}}" 2>/dev/null | head -n 100 | sed "s/^/docker=/"
  ids=$(timeout 10 docker ps -q 2>/dev/null | head -n 100)
  [ -z "$ids" ] || timeout 15 docker inspect --format "{{.Name}}{{range .Config.Env}}|{{.}}{{end}}" $ids 2>/dev/null | awk -F"|" "{n=substr(\$1,2); for(i=2;i<=NF;i++) if (\$i ~ /^(POSTGRES_DB|MYSQL_DATABASE|MARIADB_DATABASE|MONGO_INITDB_DATABASE)=/) print \"env=\" n \" \" \$i}"
fi
(ss -tnpH state established 2>/dev/null || netstat -tnp 2>/dev/null) | head -n 500 | sed "s/^/conn=/"
get() { if command -v curl >/dev/null 2>&1; then curl -skL --max-redirs 3 -m 3 --max-filesize 262144 "$1" 2>/dev/null; elif command -v wget >/dev/null 2>&1; then timeout 4 wget -qO- -T 2 --max-redirect=3 --no-check-certificate "$1" 2>/dev/null; fi; }
seen=" "; n=0
for l in $( (ss -tlnH 2>/dev/null || netstat -tln 2>/dev/null) | awk "{for(i=1;i<=NF;i++) if(\$i ~ /:[0-9]+\$/){print \$i; break}}"); do
  a=${l%:*}; p=${l##*:}
  case "$seen" in *" $p "*) continue ;; esac
  seen="$seen$p "
  case $p in 22|25|53|110|143|389|445|465|514|587|636|993|995|1433|1521|1883|2049|2181|3306|3389|4369|5044|5432|5671|5672|5900|6379|6443|8883|9092|9100|9200|10050|11211|12201|27017) continue ;; esac
  [ "$p" -lt 49152 ] && [ "$n" -lt 8 ] || continue
  n=$((n + 1))
  case $a in 0.0.0.0|\*|::|"[::]"|"") a=127.0.0.1 ;; \[*) ;; *:*) a="[$a]" ;; esac
  case $p in 443|4443|8443|9443) u="https://$a:$p/" ;; *) u="http://$a:$p/" ;; esac
  page=$(get "$u" | tr "\r\n\t" "   " | head -c 262144)
          t=$(printf "%s" "$page" | sed -n "s/.*<[Tt][Ii][Tt][Ll][Ee][^>]*>\([^<]*\)<.*/\1/p" | head -c 200)
          [ -z "$t" ] || echo "title=$p $t"
          g=$(printf "%s" "$page" | grep -io "<meta[^>]*generator[^>]*>" | head -n 1 | sed -n "s/.*content=.\([^\">]*\).*/\1/p" | tr -d "\047" | head -c 100)
          [ -z "$g" ] || echo "gen=$p $g"
          if command -v curl >/dev/null 2>&1; then curl -sk -m 3 -o /dev/null -D - "$u" 2>/dev/null | tr -d "\r" | grep -iE "^(server|x-powered-by|x-aspnet-version|x-aspnetmvc-version):" | head -n 4 | sed "s/^/hdr=$p /"; fi
done
if command -v psql >/dev/null 2>&1; then
  timeout 5 su postgres -s /bin/sh -c "psql -Atqc \"select datname from pg_database where not datistemplate\"" 2>/dev/null | head -n 50 | sed "s/^/db=pg /"
  ps -eo args= 2>/dev/null | grep "^postgres: " | head -n 200 | sed "s/^/pgconn=/"
fi
if command -v mysql >/dev/null 2>&1; then timeout 5 mysql -NBe "show databases" 2>/dev/null | head -n 50 | sed "s/^/db=mysql /"; fi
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
          dpkg-query -W -f="\${db:Status-Abbrev}|\${Package}|\${Version}|\${source:Package}|\${source:Version}\n" 2>/dev/null | grep "^ii" | head -n 5000 | sed "s/^ii *|/pkg=/"
        elif command -v rpm >/dev/null 2>&1; then
          echo pkgs=rpm
          r=$(rpm -qa --qf "pkg=%{NAME}|%|EPOCH?{%{EPOCH}:}:{}|%{VERSION}-%{RELEASE}|%{SOURCERPM}|\n" 2>&1); e=$?
          printf "%s\n" "$r" | grep "^pkg=" | head -n 5000
          [ "$e" = 0 ] || printf "%s\n" "$r" | grep -v "^pkg=" | head -n 1 | head -c 200 | sed "s/^/pkgerr=rpm $e /"
        elif command -v apk >/dev/null 2>&1; then
          echo pkgs=apk
          apk list -I 2>/dev/null | head -n 5000 | awk "{n=\$1; sub(/-[^-]*-r[0-9]+\$/, \"\", n); v=substr(\$1, length(n) + 2); o=\$3; gsub(/[{}]/, \"\", o); print \"pkg=\" n \"|\" v \"|\" o \"|\" v}"
        fi'
trace_tool() {
  for tool in traceroute mtr tracepath; do
    if command -v "$tool" >/dev/null 2>&1; then echo "$tool"; return 0; fi
  done
  echo none
}
# "dirs": an absolute path (letters, digits, . _ -, neither . nor .. as a folder), read without changing anything.
dir_arg() {
  printf '%s' "$arg" | grep -Eq '^/([A-Za-z0-9_.-]+(/[A-Za-z0-9_.-]+)*)?$' || refuse
  case "$arg/" in */./*|*/../*) refuse ;; esac
  [ ${#arg} -le 200 ] || refuse
}
# "helper-lxc": script:number:name:vcpu:ram:disk:storage:template-storage:bridge:ip/length:gateway:minutes, each
# value checked; the script always comes from https://raw.githubusercontent.com/community-scripts/ProxmoxVE/main/ct/ (never from an address that was sent).
helper_arg() {
  printf '%s' "$arg" | grep -Eq '^[a-z0-9][a-z0-9-]{0,62}:[1-9][0-9]{2,8}:[A-Za-z0-9][A-Za-z0-9.-]{0,62}:[1-9][0-9]{0,2}:[1-9][0-9]{2,6}:[1-9][0-9]{0,4}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z0-9][A-Za-z0-9_.-]{0,14}:[0-9.]{7,15}/[0-9]{1,2}:[0-9.]{7,15}:[1-9][0-9]{0,2}$' || refuse
  old_ifs=$IFS
  IFS=:
  set -- $arg
  IFS=$old_ifs
  app=$1; ctid=$2; host=$3; cpu=$4; ram=$5; disk=$6; store=$7; tstore=$8; bridge=$9; net=${10}; gw=${11}; minutes=${12}
  ipv4 "${net%/*}" || refuse
  ipv4 "$gw" || refuse
  [ "${net#*/}" -ge 1 ] && [ "${net#*/}" -le 32 ] && [ "$ram" -ge 128 ] && [ "$minutes" -le 240 ] || refuse
}
# Why a Helper-Scripts script made nothing, from its journal (standard input): its last error, without what it says of its own question that
# nobody could answer; otherwise its last line.
helper_why() {
  esc=$(printf '\033')
  tr '\r' '\n' | sed "s/$esc\[[0-9;?]*[A-Za-z]//g; s/[[:space:]]\{1,\}/ /g; s/^ //; s/ \$//" | awk '
    /pct destroy|Could not read your response/ { next }
    /^✖|^Error: |already in use/ { bad = $0 }
    NF { last = $0 }
    END { if (bad != "") last = bad; sub(/^✖[^ ]* ?/, "", last); print last }'
}
# Disk under a mount: nvme, ssd or hdd (the slowest of its disks); empty if it is not read (network mount, unreadable pool).
disk_kind() {
  devs=
  case "$1" in
    /dev/*) devs=$1 ;;
    *) if command -v zpool >/dev/null 2>&1; then devs=$(zpool list -vHP "${1%%/*}" 2>/dev/null | awk '$1 ~ /^\/dev\// { print $1 }'); fi ;;
  esac
  [ -n "$devs" ] || { echo; return 0; }
  lsblk -nsro NAME,ROTA,TYPE $devs 2>/dev/null | awk '$3 == "disk" { if ($1 ~ /^nvme/) n = 1; else if ($2 == "1") h = 1; else s = 1 } END { print (h ? "hdd" : (s ? "ssd" : (n ? "nvme" : ""))) }'
}
# "host-backup" and "host-restore": the host configuration to the PBS with proxmox-backup-client, never anything
# from the VMs. Namespace ("_": root) and repository "user@realm!token@host:port:datastore" checked; the token secret then
# the PBS fingerprint are read from standard input, never as arguments.
pbs_repo() {
  ns=$1
  repo=$2
  case "$repo" in ''|*[!A-Za-z0-9@!:._-]*) refuse ;; esac
  printf '%s' "$repo" | grep -Eq '^[A-Za-z0-9._-]+@[A-Za-z0-9._-]+(![A-Za-z0-9._-]+)?@[A-Za-z0-9.-]+:[0-9]{1,5}:[A-Za-z0-9_][A-Za-z0-9._-]*$' || refuse
  case "$ns" in _) ns= ;; ''|*[!A-Za-z0-9_/-]*|/*|*/|*//*) refuse ;; esac
  secret=
  fingerprint=
  IFS= read -r secret || true
  IFS= read -r fingerprint || true
  [ -n "$secret" ] || { echo "secret du jeton PBS manquant" >&2; exit 3; }
  case "$fingerprint" in *[!0-9a-f:]*) refuse ;; esac
  command -v proxmox-backup-client >/dev/null 2>&1 || { echo "proxmox-backup-client absent de $node" >&2; exit 3; }
  PBS_REPOSITORY=$repo
  PBS_PASSWORD=$secret
  export PBS_REPOSITORY PBS_PASSWORD
  if [ -n "$fingerprint" ]; then PBS_FINGERPRINT=$fingerprint; export PBS_FINGERPRINT; fi
}
# Id of the host/<id> group in the PBS: "datacenter-node", which always ends with this node's name (two clusters that each have
# a "pve1" neither read nor prune each other's copies; never those of another node).
host_id() {
  id=$1
  case "$id" in ''|*[!A-Za-z0-9._-]*|[!A-Za-z0-9_]*) refuse ;; esac
  [ ${#id} -le 100 ] || refuse
  case "$id" in *-"$node") ;; *) refuse ;; esac
}
# "host-restore": one archive of the copy restored once into $work/<archive>, then the wanted path copied under $dest.
host_archive() {
  [ -d "$work/$1" ] || proxmox-backup-client restore "host/$id/$when" "$1.pxar" "$work/$1" ${ns:+--ns} ${ns:+"$ns"}
}
host_keep() {
  [ -e "$work/$1/$3" ] || return 0
  mkdir -p "$(dirname "$dest$2/$3")"
  cp -a "$work/$1/$3" "$dest$2/$3"
}
host_keep_all() {
  mkdir -p "$dest$2"
  cp -a "$work/$1/." "$dest$2/"
}
# "filesystem|free space in bytes|disk" of a folder; 5 s at most: a frozen network mount blocks nothing.
dir_facts() {
  line=$(timeout 5 df -B1 --output=fstype,source,avail "$1" 2>/dev/null | tail -n 1) || line=
  set -- $line
  [ $# -ge 3 ] || { echo "||"; return 0; }
  echo "$1|$3|$(disk_kind "$2")"
}
product() {
  if command -v pveversion >/dev/null 2>&1; then echo pve
  elif command -v proxmox-backup-manager >/dev/null 2>&1; then echo pbs
  else echo other; fi
}
# New host: comma-separated list, 32 items at most, each checked by the given function.
each() {
  check=$1
  list=$2
  case "$list" in ''|,*|*,|*,,*) refuse ;; esac
  count=0
  for item in $(printf '%s' "$list" | tr ',' ' '); do
    count=$((count + 1))
    "$check" "$item" || refuse
  done
  [ "$count" -le 32 ] || refuse
}
host_name() { printf '%s' "$1" | grep -Eq '^[a-z0-9][a-z0-9.-]{0,252}$'; }
pbs_host() { ipv4 "$1" || host_name "$1"; }
nic_name() { printf '%s' "$1" | grep -Eq '^[a-z][a-z0-9]{0,14}$'; }
nic_pair() { nic_name "${1%%:*}" && nic_name "${1#*:}" && [ "${1%%:*}" != "${1#*:}" ]; }
nic_links() { find /usr/local/lib/systemd/network /etc/systemd/network -maxdepth 1 -name '*.link' 2>/dev/null | sort || true; }
# MAC address carried by a card of the node (address, or permanent address of a bond card): otherwise the .link that names it is stale.
mac_present() { ls /sys/class/net | while read -r n; do cat "/sys/class/net/$n/address" "/sys/class/net/$n/bonding_slave/perm_hwaddr" 2>/dev/null || true; done | grep -qixF "$1"; }
# Renaming of the card as a whole word ("ens18.100" → "nic0.100", never "ens180"), as the wilco check reads it back.
nic_rename() { perl -pe "s/(?<![A-Za-z0-9_-])$1(?![A-Za-z0-9_-])/$2/g" "$3"; }
# State of a link (UP, DOWN…, empty if it does not exist), its bridge ("-" without a bridge), and the active links held by the card before
# pinning: its VLANs (card.N) and the interfaces of /etc/network/interfaces.d (SDN: vmbr0vN, VNet), one "name bridge" line each.
nic_state() { ip -br link show dev "$1" 2>/dev/null | awk '{print $2}' || true; }
nic_master() { m=$(readlink "/sys/class/net/$1/master" 2>/dev/null || true); m=${m##*/}; echo "${m:--}"; }
nic_watch() { { ls /sys/class/net | grep -E "^$1\.[0-9]{1,4}$" || true; find /etc/network/interfaces.d -maxdepth 1 -type f -exec sed -n 's/^[[:space:]]*iface[[:space:]]\{1,\}\([^[:space:]]\{1,\}\).*/\1/p' {} + 2>/dev/null || true; } | sort -u | while read -r n; do [ "$(nic_state "$n")" = UP ] || continue; echo "$n $(nic_master "$n")"; done; }
iface_name() { printf '%s' "$1" | grep -Eq '^[a-z][a-z0-9]{0,14}(\.[0-9]{1,4})?$'; }
repo_handle() { printf '%s' "$1" | grep -Eq '^[a-z][a-z0-9-]{0,40}$'; }
unix_name() { printf '%s' "$1" | grep -Eq '^[a-z_][a-z0-9_-]{0,31}$' && [ "$1" != root ]; }
# "net-apply": one line of the plan, "create|update name key=value…", passed to pvesh; only the network API keys listed
# here, values made of letters, digits and . / : _ + - (a comma for a space), never an option.
net_line() {
  [ $# -ge 3 ] || refuse
  action=$1
  name=$2
  shift 2
  case "$action" in create|update) ;; *) refuse ;; esac
  iface_name "$name" || refuse
  n=$#
  for pair in "$@"; do
    case "$pair" in *=*) ;; *) refuse ;; esac
    key=${pair%%=*}
    value=${pair#*=}
    case "$key" in type|slaves|bond_mode|bond_xmit_hash_policy|bond-primary|bridge_ports|bridge_vlan_aware|bridge_vids|mtu|cidr|cidr6|gateway|vlan-raw-device|vlan-id|autostart|delete) ;; *) refuse ;; esac
    printf '%s' "$value" | grep -Eq '^[A-Za-z0-9./:_][A-Za-z0-9./:_+,-]{0,63}$' || refuse
    set -- "$@" "--$key" "$(printf '%s' "$value" | tr ',' ' ')"
  done
  shift "$n"
  if [ "$action" = create ]; then pvesh create "/nodes/$node/network" --iface "$name" "$@" >/dev/null
  else pvesh set "/nodes/$node/network/$name" "$@" >/dev/null; fi
}
nic_saved=/var/lib/wilco-maint/nic-pin
kept=$root/var/lib/wilco-maint
units=$root/etc/systemd/system
# Unit file $1, started by the unit $2 at each start of the node, its lines on standard input: written aside, then renamed. systemd reads it
# at the next start by itself.
unit_on() {
  mkdir -p "$units/$2.wants" && cat > "$units/$1.part" && sync "$units/$1.part" && mv -f "$units/$1.part" "$units/$1" \
    && ln -sfn "../$1" "$units/$2.wants/$1" && sync "$units/$2.wants" "$units"
}
# Automatic return of the network. Two ways back, for one copy (net_saved): the timer, and for a node that starts again before "net-keep" (the
# timer is gone) a unit that puts the copy back before the network comes up. "net-until" is dated from the end of the delay. Once the copy is
# back in place, net_copy, another name of the same file, stays until the node runs it.
net_dir=$root/etc/network
net_conf=$net_dir/interfaces
net_saved=$net_conf.wilco
net_copy=$net_conf.wilco-back
net_until=$kept/net-until
net_back=$kept/net-back
net_timer=wilco-net-revert.timer
net_unit=wilco-net-boot.service
# The lines of $1 in the file $2 of /etc/network, whole or not at all: written aside (not in interfaces.d, all of which is read), then renamed.
# The owner and the mode stay.
net_put() {
  np_part=$net_dir/.wilco-part
  np_like=$2
  [ -e "$2" ] || np_like=$1
  cp -p "$np_like" "$np_part" && cat "$1" > "$np_part" && sync "$np_part" && mv -f "$np_part" "$2" && sync "${2%/*}" || { rm -f "$np_part"; return 1; }
}
# One change at a time on this node, of the network ("net") or of the firewall ("fw"): held until this command ends, asked before it looks at
# anything. Not by what it starts, that outlives it (9>&-). $2: what is busy, when it stays taken; $3: seconds; $4: code.
one_change() { mkdir -p "$root/run/lock"; exec 9>"$root/run/lock/wilco-$1"; flock -w "${3:-30}" 9 || { echo "$2 occupé sur $node" >&2; exit "${4:-5}"; }; }
net_free() {
  [ ! -e "$net_saved" ] || { echo "réseau déjà appliqué sur $node, en attente de « Garder »" >&2; exit 3; }
  [ ! -e "$net_copy" ] || { echo "retour à l'ancien réseau pas terminé sur $node" >&2; exit 3; }
  [ ! -e "$units/networking.service.wants/$nn_unit" ] || { echo "cartes renommées sur $node : redémarrage du nœud d'abord" >&2; exit 3; }
}
# "nic-names": what it prepared, and the unit that ends it at the next start, never in the start that asked for it (boot).
nn_new=$kept/nic-names
nn_unit=wilco-names.service
nn_boot_unit() {
  printf '%s\n' '[Unit]' 'Description=wilco: names of the cards in the network file (wilco-maint)' 'DefaultDependencies=no' \
    'After=local-fs.target pvenetcommit.service systemd-udev-trigger.service ifupdown2-pre.service' 'Before=networking.service' \
    '' '[Service]' 'Type=oneshot' 'TimeoutStartSec=60' \
    "ExecStart=/bin/sh -c \"if cmp -s $nn_new/boot $root/proc/sys/kernel/random/boot_id; then exit 0; fi; udevadm settle --timeout=30 2>/dev/null; python3 $nn_new/names.py $net_conf $root/sys/class/net $nn_new && rm -f ${units:?}/${nn_unit:?} ${units:?}/networking.service.wants/${nn_unit:?} && rm -rf ${nn_new:?}; rmdir $units/networking.service.wants 2>/dev/null; true\"" \
    '' '[Install]' 'WantedBy=networking.service'
}
nn_forget() {
  rm -f "${units:?}/${nn_unit:?}" "${units:?}/${nn_unit:?}.part" "${units:?}/networking.service.wants/${nn_unit:?}"
  rmdir "$units/networking.service.wants" 2>/dev/null || true
  rm -rf "${nn_new:?}"
}
# At a start of the node, complete by itself (no script yet, no $, % or double quote for systemd). One renaming: whole or not at all, even on a
# full disk. The pending file goes before: Proxmox would apply it. After pvenetcommit.service, which moves interfaces.new; a delay still running
# (networking.service restarted by hand) is left to the timer; a file written after the delay is the work of somebody else.
net_boot_unit() {
  printf '%s\n' '[Unit]' 'Description=wilco: previous network put back after a restart (wilco-maint)' 'DefaultDependencies=no' \
    'After=local-fs.target pvenetcommit.service' 'Before=networking.service' '' '[Service]' 'Type=oneshot' 'TimeoutStartSec=30' \
    "ExecStart=/bin/sh -c \"[ -e $net_saved ] || [ -e $net_copy ] || exit 0; if systemctl is-active --quiet $net_timer || [ $net_conf -nt $net_until ]; then exit 0; fi; if [ -e $net_saved ]; then rm -f $net_conf.new; mv -f $net_saved $net_conf || exit 1; fi; sync $net_dir; rm -f $net_copy $units/$net_unit $units/networking.service.wants/$net_unit; rmdir $units/networking.service.wants 2>/dev/null; mv -f $net_until $net_back.boot; touch $net_back.boot\"" \
    '' '[Install]' 'WantedBy=networking.service'
}
# Starts this script again as "net-revert" in a unit of its own, $1 (the connection may drop), for the way $2, now or with the timer given after.
# The processes that ifreload starts (dhclient) outlive the unit.
net_run() {
  nu_unit=$1
  nu_way=$2
  shift 2
  systemd-run --quiet --unit="$nu_unit" "$@" --property=KillMode=process --setenv=SSH_ORIGINAL_COMMAND=net-revert --setenv=WILCO_MAINT_BACK="$nu_way" "$self"
}
net_running() { systemctl is-active --quiet wilco-net-back.service 2>/dev/null || systemctl is-active --quiet wilco-net-revert.service 2>/dev/null; }
# The node runs what its file says, by its own check; or that check says word for word what it already said before the change (net_hold),
# apart from the ports of the VMs, in brackets, that come and go.
net_runs() {
  nr_said=$(timeout 60 ifquery -c -a 9>&- 2>/dev/null) && return 0
  [ -n "$nr_said" ] && [ "$(printf '%s\n' "$nr_said" | net_words)" = "$(net_words 2>/dev/null < "$kept/net-check")" ]
}
net_words() { sed 's/ *([^()]*)//g'; }
# The way back $1, in its unit: the old file in place, in one renaming that "net-keep" may win, then the node must run it. ifreload gives up at
# once (89) while another one runs, that of the new network: tried again, for as long as the longest delay at most. Without success the copy and
# the unit of the next start stay.
net_return() {
  one_change net réseau 900 # The timer is over: nobody else would do it
  # Another file has taken the place of the old one since: a person asks again
  if [ ! -e "$net_saved" ] && [ -e "$net_copy" ] && ! cmp -s "$net_conf" "$net_copy"; then ln "$net_copy" "$net_saved"; fi
  if [ -e "$net_saved" ]; then
    rm -f "$net_conf.new"
    [ -e "$net_copy" ] || ln "$net_saved" "$net_copy" || true
    mv -f "$net_saved" "$net_conf" || { rm -f "$net_copy"; [ ! -e "$net_saved" ]; exit; }
    nr_put=1
    sync "$net_dir" || true
  fi
  # What is in place now, known without its other name, that a full disk may have refused
  nr_file=
  if [ -n "${nr_put:-}" ] || cmp -s "$net_conf" "$net_copy"; then nr_file=$(stat -c '%i %s %Y' "$net_conf"); fi
  nr_left=900
  while [ -n "$nr_file" ] && [ "$nr_file" = "$(stat -c '%i %s %Y' "$net_conf")" ]; do
    [ -e "$net_copy" ] || ln "$net_conf" "$net_copy" 2>/dev/null || true
    nr_code=0
    ifreload -a 9>&- || nr_code=$?
    if [ "$nr_code" -ne 89 ] && net_runs; then
      net_drop
      mv -f "$net_until" "$net_back.$1" 2>/dev/null || true
      touch "$net_back.$1" || true
      systemctl stop "$net_timer" >/dev/null 2>&1 || true
      return 0
    fi
    # Accepted without effect: tried less often than refused
    if [ "$nr_code" -eq 89 ]; then nr_left=$((nr_left - 5)); else nr_left=$((nr_left - 60)); fi
    if [ "$nr_left" -le 0 ]; then
      logger -t wilco-maint "réseau : ancien fichier remis sur $node, mais pas en service (ifreload : code $nr_code)" 2>/dev/null || true
      exit 5
    fi
    sleep 5
  done
}
# The copies and the unit of the next start: nothing puts the old network back any more.
net_drop() {
  rm -f "$net_saved" "$net_saved.part" "$net_copy" "$units/$net_unit" "$units/$net_unit.part" "$units/networking.service.wants/$net_unit"
  rmdir "$units/networking.service.wants" 2>/dev/null || true
}
net_forget() {
  net_drop
  if [ -d "$kept" ]; then find "$kept" -maxdepth 1 -name 'net-*' -delete; fi
}
# The clock went back since the change was written: its file would pass for one written after the delay (net_boot_unit).
net_dated() { [ ! "$net_conf.new" -nt "$net_until" ] || touch -r "$net_conf.new" "$net_until"; }
# "net-guard", "net-apply": the copy and its two ways back ($1: seconds); all of it, or nothing. "boot=1" tells wilco that a restart is covered.
net_hold() {
  net_free
  systemctl stop "$net_timer" >/dev/null 2>&1 || true
  systemctl reset-failed "$net_timer" wilco-net-revert.service wilco-net-back.service >/dev/null 2>&1 || true
  net_forget
  mkdir -p "$kept" && timeout 60 ifquery -c -a 9>&- > "$kept/net-check" 2>/dev/null || true
  { cp -p "$net_conf" "$net_saved.part" && cmp -s "$net_conf" "$net_saved.part" && sync "$net_saved.part" \
      && touch -d "@$(($(date +%s) + $1))" "$net_until" && net_dated && net_boot_unit | unit_on "$net_unit" networking.service \
      && mv "$net_saved.part" "$net_saved" && sync "$net_dir" "$kept" \
      && net_run wilco-net-revert timer --on-active="${1}s" --timer-property=AccuracySec=1s; } \
    || { net_forget; echo "retour automatique du réseau impossible à poser sur $node" >&2; exit 3; }
  echo "boot=1"
}
# "facts", for wilco to say what happened: "held <since> <end of the delay> timer|alone"; the same with "trying" (the old file is back, the node
# does not run it yet) or "stuck" (it was given up, until a restart or "net-revert"); "back <when> <way>" or "none".
net_state() {
  ns_copy=
  if [ -e "$net_saved" ]; then
    ns_copy=$net_saved
    if systemctl is-active --quiet "$net_timer" 2>/dev/null; then ns_by=timer; else ns_by=alone; fi
  elif [ -e "$net_copy" ]; then
    ns_copy=$net_copy
    if ! cmp -s "$net_conf" "$net_copy"; then ns_by=alone; elif net_running; then ns_by=trying; else ns_by=stuck; fi
  fi
  if [ -n "$ns_copy" ]; then
    echo "held $(stat -c %Z "$ns_copy") $(stat -c %Y "$net_until" 2>/dev/null || echo 0) $ns_by"
    return 0
  fi
  ns_back=$(find "$kept" -maxdepth 1 -name 'net-back.*' 2>/dev/null | head -n 1 || true)
  if [ -n "$ns_back" ]; then echo "back $(stat -c %Y "$ns_back") ${ns_back##*/net-back.}"; else echo none; fi
}
# Automatic firewall rollback (datacenter cluster.fw, node host.fw), copies outside /etc/pve, only one at a time. The timer starts a unit that
# tries again until /etc/pve can be written; the node starts it too when it comes up. "until" is dated from the end of the delay.
pve=$root/etc/pve
fw_saved=$kept/fw-saved
fw_timer=wilco-fw-revert.timer
fw_unit=wilco-fw-back.service
fw_back_unit() {
  printf '%s\n' '[Unit]' 'Description=wilco: previous firewall put back (wilco-maint)' "ConditionPathExists=$fw_saved" \
    'After=pve-cluster.service' 'StartLimitIntervalSec=0' '' '[Service]' 'Type=simple' \
    'Environment=SSH_ORIGINAL_COMMAND=fw-revert WILCO_MAINT_BACK=1' "ExecStart=$self" 'Restart=on-failure' 'RestartSec=30' '' \
    '[Install]' 'WantedBy=multi-user.target'
}
# The copies go first, in one renaming: nothing puts them back any more.
fw_forget() {
  rm -rf "$fw_saved.new"
  [ ! -e "$fw_saved" ] || mv "$fw_saved" "$fw_saved.new"
  rm -rf "$fw_saved.new"
  rm -f "$units/$fw_unit" "$units/$fw_unit.part" "$units/multi-user.target.wants/$fw_unit"
  sync "$kept" 2>/dev/null || true
}
# Copy of a firewall file (or its "absent" marker) into the folder of the change being applied.
fw_keep_copy() { if [ -e "$2" ]; then cp "$2" "$fw_saved.new/$1"; else : > "$fw_saved.new/$1.absent"; fi; }
fw_until() { [ -e "$fw_saved/until" ] || touch -d "@$(($(stat -c %Z "$fw_saved") + 900))" "$fw_saved/until"; }
# The unit of a node that was off at the end of the delay, and starts long after: the others have run the new cluster.fw since, which is shared.
fw_late() {
  [ -n "${WILCO_MAINT_BACK:-}" ] && fw_until || return 1
  fl_up=$(cut -d. -f1 "$root/proc/uptime" 2>/dev/null) || return 1
  [ "$(($(date +%s) - ${fl_up:-0}))" -gt "$(($(stat -c %Y "$fw_saved/until") + 900))" ] || return 1
  fw_others || { sleep 10; fw_others; } # The members may come just after the quorum
}
# Quorum, with at least one other node.
fw_others() {
  fo_said=$(tr -d ' \t\n' < "$pve/.members")
  case "$fo_said" in *'"quorate":1'*) ;; *) return 1 ;; esac
  case "$fo_said" in *'"online":1'*'"online":1'*) ;; *) return 1 ;; esac
}
# ".left": cluster.fw left to the others (fw_late). A copy that has disappeared is not the same as anything, and never comes back (fw_has).
fw_same() { if [ -e "$fw_saved/$1.absent" ]; then [ ! -e "$2" ]; else [ -e "$fw_saved/$1.left" ] || cmp -s "$fw_saved/$1" "$2" 2>/dev/null; fi; }
fw_has() { [ -e "$fw_saved/$1" ] || [ -e "$fw_saved/$1.absent" ] || [ -e "$fw_saved/$1.left" ]; }
# A copy has disappeared, and the other file is back: nothing more to try.
fw_lost() {
  if fw_has cluster.fw && fw_has host.fw; then return 1; fi
  { ! fw_has cluster.fw || fw_same cluster.fw "$pve/firewall/cluster.fw"; } && { ! fw_has host.fw || fw_same host.fw "$pve/nodes/$node/host.fw"; }
}
# Newer rules, of somebody else. The first try after the delay ("due", left by the timer) notes what is there: written before it, whatever the
# clocks of the nodes say; from then on, a file that changes is theirs. A node that starts again before its timer was over has only the date of
# the file, after the end of the delay (/etc/pve keeps that of the last write, whichever node made it).
# Removed: no date is left, so it counts as part of the change only if it was already gone at the end of the delay (".gone"). Copy of an older script, without "until": the longest delay.
fw_newer() {
  if [ -e "$fw_saved/due" ]; then
    for fn_file in "cluster.fw $pve/firewall/cluster.fw" "host.fw $pve/nodes/$node/host.fw"; do
      fw_has "${fn_file%% *}" || continue
      fn_seen=$fw_saved/${fn_file%% *}.seen
      fn_now=$(cksum 2>/dev/null < "${fn_file#* }" || echo gone)
      [ -e "$fn_seen" ] || { echo "$fn_now" > "$fn_seen.part" && mv "$fn_seen.part" "$fn_seen"; } 2>/dev/null || continue
      if ! fw_same "${fn_file%% *}" "${fn_file#* }" && [ "$fn_now" != "$(cat "$fn_seen")" ]; then return 0; fi
    done
    return 1
  fi
  if systemctl is-active --quiet "$fw_timer" 2>/dev/null; then return 1; fi # Asked before the end of the delay: it is the change
  fw_until
  for fn_file in "cluster.fw $pve/firewall/cluster.fw" "host.fw $pve/nodes/$node/host.fw"; do
    if fw_same "${fn_file%% *}" "${fn_file#* }" || ! fw_has "${fn_file%% *}"; then continue; fi
    if [ -e "${fn_file#* }" ]; then
      if [ "${fn_file#* }" -nt "$fw_saved/until" ]; then return 0; fi
    elif [ ! -e "$fw_saved/${fn_file%% *}.gone" ]; then
      if [ "$(date +%s)" -gt "$(($(stat -c %Y "$fw_saved/until") + 60))" ]; then return 0; fi
      : > "$fw_saved/${fn_file%% *}.gone"
    fi
  done
  return 1
}
# Why the copies are still there: the delay runs, newer rules (or a copy that has disappeared: a person decides too), or /etc/pve that cannot
# be written yet.
fw_why() {
  if systemctl is-active --quiet "$fw_timer" 2>/dev/null; then echo waiting; elif [ -e "$pve/.members" ] && { fw_newer || fw_lost; }; then echo newer; else echo retry; fi
}
# Restores a kept file if it has changed (written like Proxmox does: temporary file then renamed); absent before: removed.
fw_put() {
  if [ -e "$fw_saved/$1.absent" ]; then
    [ ! -e "$2" ] || rm -f "$2"
  elif [ ! -e "$fw_saved/$1.left" ]; then
    [ -e "$fw_saved/$1" ] || return 1
    cmp -s "$fw_saved/$1" "$2" || { cp "$fw_saved/$1" "$2.tmp.$$" && mv "$2.tmp.$$" "$2"; } || { rm -f "$2.tmp.$$" 2>/dev/null; return 1; }
  fi
}
exporter_installed() { dpkg-query -W -f='${Status}' prometheus-node-exporter 2>/dev/null | grep -q 'ok installed'; }
pkg_launch='r=$1; shift
        log=/var/log/wilco-paquets-$1.log
        [ ! -e "$log" ] || { echo "already started: $log" >&2; exit 3; }
        PATH=$PATH:/usr/local/sbin:/usr/local/bin; export PATH; tool=; app=
        if command -v pfSense-upgrade >/dev/null 2>&1 && [ -f /etc/version ]; then tool=pfsense; app=1
        elif command -v opnsense-update >/dev/null 2>&1 && command -v opnsense-version >/dev/null 2>&1; then tool=opnsense; app=1
        elif command -v midclt >/dev/null 2>&1; then if [ "$(uname -s)" = Linux ]; then tool=truenas; app=1; else tool=truenas-core; fi
        elif command -v apt-get >/dev/null 2>&1; then tool=apt
        elif command -v dnf >/dev/null 2>&1; then tool=dnf
        elif command -v yum >/dev/null 2>&1; then tool=yum; fi
        app_major() { printf "%s" "$1" | sed "s/^[^0-9]*//; s/^\([0-9]*\.[0-9]*\).*/\1/"; }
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
        PATH=$PATH:/usr/local/sbin:/usr/local/bin; export PATH; tool=; app=
        if command -v pfSense-upgrade >/dev/null 2>&1 && [ -f /etc/version ]; then tool=pfsense; app=1
        elif command -v opnsense-update >/dev/null 2>&1 && command -v opnsense-version >/dev/null 2>&1; then tool=opnsense; app=1
        elif command -v midclt >/dev/null 2>&1; then if [ "$(uname -s)" = Linux ]; then tool=truenas; app=1; else tool=truenas-core; fi
        elif command -v apt-get >/dev/null 2>&1; then tool=apt
        elif command -v dnf >/dev/null 2>&1; then tool=dnf
        elif command -v yum >/dev/null 2>&1; then tool=yum; fi
        app_major() { printf "%s" "$1" | sed "s/^[^0-9]*//; s/^\([0-9]*\.[0-9]*\).*/\1/"; }
        if [ -n "$app" ]; then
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
            nt=$(printf "%s" "$st" | python3 -c "import json,sys; d=json.load(sys.stdin); s=d.get(\"status\"); o=isinstance(s,dict); n=(s.get(\"new_version\") or {}) if o else {}; c=(s.get(\"current_version\") or {}) if o else {}; v=\"error\" if d.get(\"code\")==\"ERROR\" else (n.get(\"version\") if o else (d.get(\"version\") if s==\"AVAILABLE\" else (\"reboot\" if s==\"REBOOT_REQUIRED\" else None))); print(v or \"-\", c.get(\"train\") or \"-\")" 2>/dev/null); new=${nt%% *}; train=${nt#* }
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
        elif command -v apt-get >/dev/null 2>&1; then
          o="-o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold -o DPkg::Lock::Timeout=300"
          # End-of-life Debian repositories. Invariants: a repository file is never deleted; only the suites in
          # error are rewritten; backup (*.wilco-<date>) before any write; nothing on a non-Debian repository (only deb.,
          # security. and ftp.*.debian.org); no Debian version upgrade; a single retry; second run: nothing to change.
          apt_eol() { tail -n "+$1" "$log" | awk "function off(u) { sub(/^[^h]*/, \"\", u); return u ~ /^https?:\\/\\/(deb|security|ftp\\.[a-z0-9.-]+)\\.debian\\.org(\\/|\$)/ || u ~ /^https?:\\/\\/(archive|security|[a-z][a-z]\\.archive)\\.ubuntu\\.com(\\/|\$)/ }
function ok(s) { if (s ~ /^[a-z]+(-[a-z]+)*\$/) print s }
/^E: The repository / && / Release. (no longer has|does not have) a Release file/ { if (off(\$4)) ok(\$5); p = \"\"; next }
/^(Err|Ign):[0-9]+ / { p = \$0; next }
/^ *404 +Not Found/ { if (p != \"\") { split(p, a, \" \"); s = a[3]; sub(/\\/.*/, \"\", s); if (off(a[2])) ok(s) } p = \"\"; next }
{ p = \"\" }" | sort -u | tr "\n" " "; }
          apt_archive() {
            d=$(date +%Y%m%d-%H%M%S); t=/var/log/wilco-paquets-$id.tmp; ch=
            for f in /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources; do
              [ -f "$f" ] || continue
              awk -v suites=" $1 " "function dest(u) {
  if (u ~ /^https?:\\/\\/(deb|ftp\\.[a-z0-9.-]+)\\.debian\\.org\\/debian\\/?\$/) return \"http://archive.debian.org/debian\"
  if (u ~ /^https?:\\/\\/(deb|security|ftp\\.[a-z0-9.-]+)\\.debian\\.org\\/debian-security\\/?\$/ || u ~ /^https?:\\/\\/security\\.debian\\.org\\/?\$/) return \"http://archive.debian.org/debian-security\"
  if (u ~ /^https?:\\/\\/(archive|security|[a-z][a-z]\\.archive)\\.ubuntu\\.com\\/ubuntu\\/?\$/) return \"http://old-releases.ubuntu.com/ubuntu\"
  return \"\"
}
function has(s) { return index(suites, \" \" s \" \") > 0 }
function flush(   k, f, nu, ui, u, ns, all, cv, bad, j, nd) {
  nu = 0; ns = 0; cv = 0; bad = 0; all = 1
  for (k = 1; k <= n; k++) {
    if (b[k] ~ /^[ \\t]/) bad = 1
    else if (tolower(b[k]) ~ /^uris:/) { ui = k; nu = split(substr(b[k], 6), f, \" \"); u = f[1] }
    else if (tolower(b[k]) ~ /^suites:/) { ns = split(substr(b[k], 8), f, \" \"); for (j = 1; j <= ns; j++) if (!has(f[j])) all = 0 }
    else if (tolower(b[k]) ~ /^check-valid-until:/) cv = 1
  }
  nd = (nu == 1) ? dest(u) : \"\"
  for (k = 1; k <= n; k++) {
    if (!bad && nd != \"\" && ns > 0 && all && k == ui) { print \"URIs: \" nd; if (!cv && nd ~ /debian/) print \"Check-Valid-Until: no\" } else print b[k]
  }
  n = 0
}
FILENAME ~ /\\.sources\$/ { if (\$0 ~ /^[ \\t]*\$/) { flush(); print; next } b[++n] = \$0; next }
\$1 ~ /^deb(-src)?\$/ {
  i = 2
  if (\$2 ~ /^\\[/) { while (i < NF && \$i !~ /\\]\$/) i++; i++ }
  nd = dest(\$i)
  if (nd != \"\" && i < NF && has(\$(i + 1))) {
    \$i = nd
    if (\$0 !~ /check-valid-until/ && nd ~ /debian/) { if (i > 2) sub(/\\]\$/, \" check-valid-until=no]\", \$(i - 1)); else \$1 = \$1 \" [check-valid-until=no]\" }
    print; next
  }
}
{ print }
END { if (n) flush() }" "$f" > "$t" || continue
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
          apt-get -o DPkg::Lock::Timeout=300 update || true
          eol=$(apt_eol "$n")
          if [ -n "$eol" ] && apt_archive "$eol"; then apt-get -o DPkg::Lock::Timeout=300 update || true; fi
          n=$(($(wc -l < "$log") + 1))
          apt_mode
          if [ "$code" != 0 ]; then
            eol=$(apt_eol "$n")
            if [ -n "$eol" ] && apt_archive "$eol"; then echo "wilco: retry after archive"; code=0; apt-get -o DPkg::Lock::Timeout=300 update || true; apt_mode; fi
          fi
        else
          d=dnf; command -v dnf >/dev/null 2>&1 || d=yum
          # End-of-life CentOS 7/8, AlmaLinux and Rocky. Invariants: a .repo file is never deleted; only the
          # sections of an official mirror of the family in error are rewritten (mirrorlist commented out, baseurl to the vault); backup
          # (*.wilco-<date>, which yum does not read) before any write; RHEL never touched (no public repository); no version upgrade;
          # a single retry; second run: nothing to change.
          os=$(. /etc/os-release 2>/dev/null; echo "${ID:-}")
          yum_eol() { tail -n "+$1" "$log" | awk -v os="$os" "function say(f) { if (os == f) print f }
/mirrorlist\\.centos\\.org|mirror\\.centos\\.org/ && /resolve|404|Errno 14|curl#|Curl error/ { say(\"centos\"); next }
/No URLs in mirrorlist|Cannot find a valid baseurl/ { say(\"centos\") }
/No URLs in mirrorlist/ && /for repo .(baseos|appstream|extras|powertools|crb|ha|highavailability|resilientstorage|plus|devel|nfv|rt|sap|saphana)(-[a-z]+)?./ { say(\"almalinux\"); say(\"rocky\"); next }
/404/ && /almalinux\\.org/ { say(\"almalinux\"); next }
/404/ && /rockylinux\\.org/ { say(\"rocky\"); next }
/cdn\\.redhat\\.com/ && /403|404/ { say(\"rhel\") }" | sort -u | tr "\n" " "; }
          yum_archive() {
            dt=$(date +%Y%m%d-%H%M%S); t=/var/log/wilco-paquets-$id.tmp; ch=
            for f in /etc/yum.repos.d/*.repo; do
              [ -f "$f" ] || continue
              awk -v suites=" $1 " "function has(s) { return index(suites, \" \" s \" \") > 0 }
function dest(u) {
  if (has(\"centos\") && sub(/^https?:\\/\\/mirror\\.centos\\.org\\//, \"http://vault.centos.org/\", u)) return u
  if (has(\"almalinux\") && sub(/^https?:\\/\\/repo\\.almalinux\\.org\\/almalinux\\//, \"https://vault.almalinux.org/\", u)) return u
  if (has(\"rocky\") && sub(/^https?:\\/\\/dl\\.rockylinux\\.org\\/(\\\$contentdir|pub\\/rocky)\\//, \"https://dl.rockylinux.org/vault/rocky/\", u)) return u
  return \"\"
}
function own(u) { return u ~ /^https?:\\/\\/(mirrorlist\\.centos\\.org|mirrors\\.almalinux\\.org|mirrors\\.rockylinux\\.org)\\// }
function val(l) { sub(/^[^=]*=[ \\t]*/, \"\", l); return l }
function flush(   k, l, bu, nd, bad) {
  bu = 0; bad = 0
  for (k = 1; k <= n; k++) {
    l = b[k]
    if (l ~ /^#?[ \\t]*baseurl[ \\t]*=/ && !bu) bu = k
    else if (l ~ /^[ \\t]*(mirrorlist|metalink)[ \\t]*=/ && !own(val(l))) bad = 1
    else if (l ~ /^[ \\t]+[^ \\t#]/) bad = 1
  }
  nd = (bu && !bad) ? dest(val(b[bu])) : \"\"
  for (k = 1; k <= n; k++) {
    if (nd != \"\" && k == bu) print \"baseurl=\" nd
    else if (nd != \"\" && b[k] ~ /^[ \\t]*(mirrorlist|metalink)[ \\t]*=/) print \"#\" b[k]
    else print b[k]
  }
  n = 0
}
/^\\[/ { flush() }
{ b[++n] = \$0 }
END { flush() }" "$f" > "$t" || continue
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
        else rb_try() { rbt=; ! command -v timeout >/dev/null 2>&1 || rbt="timeout 120"; rbo=$($rbt "$@" 2>&1); rbr=$?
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
          rb_check; reboot=$rb; why=$rbwhy; fi
        echo "== fin code=$code reboot=$reboot $why"
        echo "$code $reboot $why" > "$rc"'
        pkg_status='log=/var/log/wilco-paquets-$1.log; rc=/var/log/wilco-paquets-$1.rc
        [ -e "$log" ] || { echo "no log: $log" >&2; exit 3; }
        fin=; [ ! -e "$rc" ] || fin=$(cat "$rc")
        total=$(wc -l < "$log" | tr -d " "); last=$(($2 + 400)); [ "$total" -ge "$last" ] || last=$total
        [ "$last" -le "$2" ] || sed -n "$(($2 + 1)),${last}p" "$log" | sed "s/^/out=/"
        echo "pos=$last"
        [ -z "$fin" ] || [ "$last" -lt "$total" ] || echo "end=$fin"'
        pkg_pending='export LC_ALL=C
        PATH=$PATH:/usr/local/sbin:/usr/local/bin; export PATH; tool=; app=
        if command -v pfSense-upgrade >/dev/null 2>&1 && [ -f /etc/version ]; then tool=pfsense; app=1
        elif command -v opnsense-update >/dev/null 2>&1 && command -v opnsense-version >/dev/null 2>&1; then tool=opnsense; app=1
        elif command -v midclt >/dev/null 2>&1; then if [ "$(uname -s)" = Linux ]; then tool=truenas; app=1; else tool=truenas-core; fi
        elif command -v apt-get >/dev/null 2>&1; then tool=apt
        elif command -v dnf >/dev/null 2>&1; then tool=dnf
        elif command -v yum >/dev/null 2>&1; then tool=yum; fi
        app_major() { printf "%s" "$1" | sed "s/^[^0-9]*//; s/^\([0-9]*\.[0-9]*\).*/\1/"; }
        if [ -n "$app" ] || [ "$tool" = truenas-core ]; then
          echo "tool=$tool"
          if [ "$tool" = truenas ]; then
            cur=$(midclt call system.version_short 2>/dev/null | tr -d "\"")
            st=$(timeout 120 midclt call update.status 2>/dev/null) || st=$(timeout 120 midclt call update.check_available 2>/dev/null)
            nt=$(printf "%s" "$st" | python3 -c "import json,sys; d=json.load(sys.stdin); s=d.get(\"status\"); o=isinstance(s,dict); n=(s.get(\"new_version\") or {}) if o else {}; c=(s.get(\"current_version\") or {}) if o else {}; v=\"error\" if d.get(\"code\")==\"ERROR\" else (n.get(\"version\") if o else (d.get(\"version\") if s==\"AVAILABLE\" else (\"reboot\" if s==\"REBOOT_REQUIRED\" else None))); print(v or \"-\", c.get(\"train\") or \"-\")" 2>/dev/null); new=${nt%% *}
            case $new in reboot) echo "reboot=1 TrueNAS" ;; error|-|"") ;; *) if [ "$(app_major "$new")" = "$(app_major "$cur")" ]; then echo "pend=TrueNAS $new"; else echo "major=$new"; fi ;; esac
          elif [ "$tool" != truenas-core ]; then
            if [ "$tool" = pfsense ]; then
              cur=$(cut -d- -f1 /etc/version 2>/dev/null)
              new=$(timeout 120 pfSense-upgrade -c 2>/dev/null | awk "/ version of .* is available/ {v = \$1} END {print v}")
              if [ -n "$new" ]; then if [ "$(app_major "$new")" = "$(app_major "$cur")" ]; then echo "pend=pfSense $new"; else echo "major=$new"; fi; fi
            elif timeout 120 opnsense-update -c -bk >/dev/null 2>&1; then echo "pend=opnsense-base-kernel"; fi
            timeout 120 pkg-static upgrade -n 2>/dev/null | awk "\$3 == \"->\" {sub(/:\$/, \"\", \$1); print \"pend=\" \$1 \" \" \$4}" | head -n 2000
            [ "$(freebsd-version -k 2>/dev/null)" = "$(uname -r)" ] || echo "reboot=1 kernel"
          fi
        elif command -v apt >/dev/null 2>&1; then
          echo tool=apt
          apt list --upgradable 2>/dev/null | grep "/" | head -n 2000 | sed "s/^/pend=/"
        elif command -v dnf >/dev/null 2>&1; then
          echo tool=dnf
          timeout 120 dnf -q check-update 2>/dev/null | awk "NF==3 && \$1 ~ /\\./ {print \"pend=\" \$1 \" \" \$2}" | head -n 2000
          timeout 120 dnf -q updateinfo list --security 2>/dev/null | awk "NF>=3 {print \"psec=\" \$3}" | head -n 2000
        fi
        if [ -e /var/run/reboot-required ]; then echo "reboot=1 $(tr "\n" " " < /var/run/reboot-required.pkgs 2>/dev/null | head -c 200)"
        elif [ -z "$app" ] && ! command -v apt-get >/dev/null 2>&1; then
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
        # "pkg-update no.:mode:id[:package,…]": mode all, security or pkg (named packages, 20 at most, and only those);
        # Windows: plus (everything and these extra updates: ticked drivers and upgrades), winget (programs).
        pkg_arg() {
          printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:(all|security|pkg|plus|winget):[a-z0-9]{6,16}(:[A-Za-z0-9][A-Za-z0-9+._-]{0,99}(,[A-Za-z0-9][A-Za-z0-9+._-]{0,99}){0,19})?$' || refuse
          guest=${arg%%:*}; rest=${arg#*:}; mode=${rest%%:*}; rest=${rest#*:}; run=${rest%%:*}; pkgs=
          case "$rest" in *:*) pkgs=${rest#*:} ;; esac
          case "$mode:$pkgs" in pkg:|plus:|all:?*|security:?*|winget:?*) refuse ;; esac
        }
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
          b=$( { printf "\$id='%s';\$mode='%s';\$extra='%s'\n" "$run" "$mode" "$pkgs"; printf '%s' "JEVycm9yQWN0aW9uUHJlZmVyZW5jZT0nQ29udGludWUnCnRyeXtbQ29uc29sZV06Ok91dHB1dEVuY29kaW5nPU5ldy1PYmplY3QgU3lzdGVtLlRleHQuVVRGOEVuY29kaW5nICRmYWxzZX1jYXRjaHt9CiRkPSdDOlxQcm9ncmFtRGF0YVx3aWxjby1wYXF1ZXRzJzskbG9nPSIkZFwkaWQubG9nIjskcmM9IiRkXCRpZC5yYyI7JHJiPSIkZFwkaWQucmVib290IgpmdW5jdGlvbiBMKCR0KXtBZGQtQ29udGVudCAtUGF0aCAkbG9nIC1WYWx1ZSAkdCAtRW5jb2RpbmcgVVRGOH0KJGNvZGU9MDskcmVib290PTA7JHdoeT0nJwppZigkbW9kZSAtZXEgJ3dpbmdldCcpewokdz1SZXNvbHZlLVBhdGggJ0M6XFByb2dyYW0gRmlsZXNcV2luZG93c0FwcHNcTWljcm9zb2Z0LkRlc2t0b3BBcHBJbnN0YWxsZXJfKl94NjRfXzh3ZWt5YjNkOGJid2Vcd2luZ2V0LmV4ZScgfCBTZWxlY3QtT2JqZWN0IC1MYXN0IDEKaWYoJHcpe0wgJ3dpbmdldCB1cGdyYWRlIC0tYWxsJzsmICR3LlBhdGggdXBncmFkZSAtLWFsbCAtLXNpbGVudCAtLWFjY2VwdC1zb3VyY2UtYWdyZWVtZW50cyAtLWFjY2VwdC1wYWNrYWdlLWFncmVlbWVudHMgLS1kaXNhYmxlLWludGVyYWN0aXZpdHkgMj4mMSB8IEZvckVhY2gtT2JqZWN0e0wgJF99O2lmKCRMQVNURVhJVENPREUpeyRjb2RlPSRMQVNURVhJVENPREV9fWVsc2V7TCAnd2luZ2V0IGFic2VudCc7JGNvZGU9M30KfWVsc2V7CnRyeXsKJFM9TmV3LU9iamVjdCAtQ29tT2JqZWN0IE1pY3Jvc29mdC5VcGRhdGUuU2Vzc2lvbjskUy5DbGllbnRBcHBsaWNhdGlvbklEPSd3aWxjbycKJGRvbmU9JFMuQ3JlYXRlVXBkYXRlU2VhcmNoZXIoKS5RdWVyeUhpc3RvcnkoMCwyMCl8V2hlcmUtT2JqZWN0eyRfLkRhdGUgLWd0IChHZXQtRGF0ZSkuQWRkSG91cnMoLTYpIC1hbmQgJF8uUmVzdWx0Q29kZSAtZXEgMn0KTCAoJ2hpc3Rvcnk6IHswfSBpbnN0YWxsZWQgaW4gdGhlIGxhc3QgNiBoJyAtZiBAKCRkb25lKS5Db3VudCkKTCAnTWljcm9zb2Z0LlVwZGF0ZS5TZXNzaW9uOiBzZWFyY2ggSXNJbnN0YWxsZWQ9MCBhbmQgSXNIaWRkZW49MCcKJHI9JFMuQ3JlYXRlVXBkYXRlU2VhcmNoZXIoKS5TZWFyY2goJ0lzSW5zdGFsbGVkPTAgYW5kIElzSGlkZGVuPTAnKQokc2VjPScwZmExMjAxZC00MzMwLTRmYTgtOGFlOS1iODc3NDczYjY0NDEnLCdlNmNmMTM1MC1jMDFiLTQxNGQtYTYxZi0yNjNkMTRkMTMzYjQnCiRza2lwPSczNjg5YmRjOC1iMjA1LTRhZjQtOGQ0YS1hNjM5MjRjNWU5ZDUnLCdlYmZjMWZjNS03MWE0LTRmN2ItOWFjYS0zYjlhNTAzMTA0YTAnCiR4PUAoJGV4dHJhIC1zcGxpdCAnLCcpCiRjPU5ldy1PYmplY3QgLUNvbU9iamVjdCBNaWNyb3NvZnQuVXBkYXRlLlVwZGF0ZUNvbGwKZm9yZWFjaCgkdSBpbiAkci5VcGRhdGVzKXskaWRzPUAoJHUuQ2F0ZWdvcmllc3xGb3JFYWNoLU9iamVjdHskXy5DYXRlZ29yeUlEfSk7JGs9QCgkdS5LQkFydGljbGVJRHN8Rm9yRWFjaC1PYmplY3R7J0tCJyskX30pOyR3YW50PSRmYWxzZQppZigoJHggLWNvbnRhaW5zICR1LklkZW50aXR5LlVwZGF0ZUlEKSAtb3IgQCgka3xXaGVyZS1PYmplY3R7JHggLWNvbnRhaW5zICRffSkuQ291bnQpeyR3YW50PSR0cnVlfQplbHNlaWYoJG1vZGUgLWVxICdzZWN1cml0eScpeyR3YW50PVtib29sXUAoJGlkc3xXaGVyZS1PYmplY3R7JHNlYyAtY29udGFpbnMgJF99KS5Db3VudH0KZWxzZWlmKCRtb2RlIC1lcSAnYWxsJyAtb3IgJG1vZGUgLWVxICdwbHVzJyl7JHdhbnQ9KC1ub3QgQCgkaWRzfFdoZXJlLU9iamVjdHskc2tpcCAtY29udGFpbnMgJF99KS5Db3VudCkgLWFuZCAkdS5UeXBlIC1uZSAyfQppZigkd2FudCl7aWYoLW5vdCAkdS5FdWxhQWNjZXB0ZWQpeyR1LkFjY2VwdEV1bGEoKX07W3ZvaWRdJGMuQWRkKCR1KX19CkwgKCd0byBpbnN0YWxsOiB7MH0nIC1mICRjLkNvdW50KQppZigkYy5Db3VudCAtZ3QgMCl7CiRnPSRTLkNyZWF0ZVVwZGF0ZURvd25sb2FkZXIoKTtpZigtbm90ICRnKXt0aHJvdyAnQ3JlYXRlVXBkYXRlRG93bmxvYWRlciByZXR1cm5lZCBub3RoaW5nJ307JGcuVXBkYXRlcz0kYztMICdkb3dubG9hZCc7JGRsPSRnLkRvd25sb2FkKCk7aWYoJGRsKXtMICgnZG93bmxvYWQ6IHJlc3VsdCB7MH0sIDB4ezE6WDh9JyAtZiAkZGwuUmVzdWx0Q29kZSwkZGwuSFJlc3VsdCl9CiRpPTAKZm9yZWFjaCgkdSBpbiAkYyl7JGkrKzskcmVzPSRudWxsOyRrPUAoJHUuS0JBcnRpY2xlSURzfEZvckVhY2gtT2JqZWN0eydLQicrJF99KVswXTtpZigtbm90ICRrKXskaz0nLSd9CnRyeXskb25lPU5ldy1PYmplY3QgLUNvbU9iamVjdCBNaWNyb3NvZnQuVXBkYXRlLlVwZGF0ZUNvbGw7W3ZvaWRdJG9uZS5BZGQoJHUpOyRuPSRTLkNyZWF0ZVVwZGF0ZUluc3RhbGxlcigpOyRuLlVwZGF0ZXM9JG9uZQokcmVzPSRuLkluc3RhbGwoKTskaD0nMHh7MDpYOH0nIC1mICRyZXMuSFJlc3VsdDtpZigkcmVzLlJlc3VsdENvZGUgLWVxIDIgLW9yICRyZXMuUmVzdWx0Q29kZSAtZXEgMyl7JHQ9J2luc3RhbGxlZCd9ZWxzZXskdD0nRkFJTEVEJzskY29kZT0xfQppZigkcmVzLlJlYm9vdFJlcXVpcmVkKXskcmVib290PTE7aWYoLW5vdCAkd2h5KXskd2h5PSRrfTtTZXQtQ29udGVudCAtUGF0aCAkcmIgLVZhbHVlICRrfX0KY2F0Y2h7JGg9JzB4ezA6WDh9ICB7MX0nIC1mICRfLkV4Y2VwdGlvbi5IUmVzdWx0LCgkXy5FeGNlcHRpb24uTWVzc2FnZSAtcmVwbGFjZSAnXHMrJywnICcpOyR0PSdGQUlMRUQnOyRjb2RlPTF9CkwgKCdbezB9L3sxfV0gezJ9ICB7M30gIHs0fSAgezV9ezZ9JyAtZiAkaSwkYy5Db3VudCwkaywkdS5UaXRsZSwkdCwkaCwkKGlmKCRyZXMuUmVib290UmVxdWlyZWQpeycgIHJlYm9vdCByZXF1aXJlZCd9KSl9fQp9Y2F0Y2h7JGlpPSRfLkludm9jYXRpb25JbmZvO0wgKCdlcnJvciB7MH0gezF9IChsaW5lIHsyfTogezN9KScgLWYgKCcweHswOlg4fScgLWYgJF8uRXhjZXB0aW9uLkhSZXN1bHQpLCgkXy5FeGNlcHRpb24uTWVzc2FnZSAtcmVwbGFjZSAnXHMrJywnICcpLCRpaS5TY3JpcHRMaW5lTnVtYmVyLCIkKCRpaS5MaW5lKSIuVHJpbSgpKTskY29kZT0yfQp0cnl7aWYoKE5ldy1PYmplY3QgLUNvbU9iamVjdCBNaWNyb3NvZnQuVXBkYXRlLlN5c3RlbUluZm8pLlJlYm9vdFJlcXVpcmVkKXskcmVib290PTF9fWNhdGNoe30KaWYoVGVzdC1QYXRoICdIS0xNOlxTT0ZUV0FSRVxNaWNyb3NvZnRcV2luZG93c1xDdXJyZW50VmVyc2lvblxXaW5kb3dzVXBkYXRlXEF1dG8gVXBkYXRlXFJlYm9vdFJlcXVpcmVkJyl7JHJlYm9vdD0xfQppZihUZXN0LVBhdGggJHJiKXskcmVib290PTE7aWYoLW5vdCAkd2h5KXskd2h5PSIkKEdldC1Db250ZW50ICRyYiAtUmF3KSIuVHJpbSgpfX0KfQpMICI9PSBmaW4gY29kZT0kY29kZSByZWJvb3Q9JHJlYm9vdCAkd2h5IgpTZXQtQ29udGVudCAtUGF0aCAkcmMgLVZhbHVlICIkY29kZSAkcmVib290ICR3aHki" | base64 -d; } | base64 -w 0)
          win_exec "$guest" 50 "$( { printf "\$id='%s';\$b='%s'\n" "$run" "$b"; printf '%s' "JGQ9J0M6XFByb2dyYW1EYXRhXHdpbGNvLXBhcXVldHMnO05ldy1JdGVtIC1JdGVtVHlwZSBEaXJlY3RvcnkgLUZvcmNlIC1QYXRoICRkIHwgT3V0LU51bGwKaWYoVGVzdC1QYXRoICIkZFwkaWQubG9nIil7W0NvbnNvbGVdOjpFcnJvci5Xcml0ZUxpbmUoImFscmVhZHkgc3RhcnRlZDogJGRcJGlkLmxvZyIpO2V4aXQgM30KJGY9IiRkXCRpZC5wczEiO1tJTy5GaWxlXTo6V3JpdGVBbGxUZXh0KCRmLFtUZXh0LkVuY29kaW5nXTo6VVRGOC5HZXRTdHJpbmcoW0NvbnZlcnRdOjpGcm9tQmFzZTY0U3RyaW5nKCRiKSkpCk5ldy1JdGVtIC1JdGVtVHlwZSBGaWxlIC1Gb3JjZSAtUGF0aCAiJGRcJGlkLmxvZyIgfCBPdXQtTnVsbApTdGFydC1Qcm9jZXNzIC1GaWxlUGF0aCBwb3dlcnNoZWxsLmV4ZSAtQXJndW1lbnRMaXN0ICctTm9Qcm9maWxlJywnLU5vbkludGVyYWN0aXZlJywnLUV4ZWN1dGlvblBvbGljeScsJ0J5cGFzcycsJy1GaWxlJywkZiAtV2luZG93U3R5bGUgSGlkZGVuCid0b29sPXdpbmRvd3MnCiJzdGFydGVkPSRpZCI=" | base64 -d; } | ps_enc)"
        }
        win_status() { win_exec "$guest" 30 "$( { printf "\$id='%s';\$from=%s\n" "$1" "$2"; printf '%s' "JGQ9J0M6XFByb2dyYW1EYXRhXHdpbGNvLXBhcXVldHMnOyRsb2c9IiRkXCRpZC5sb2ciOyRyYz0iJGRcJGlkLnJjIgppZigtbm90IChUZXN0LVBhdGggJGxvZykpe1tDb25zb2xlXTo6RXJyb3IuV3JpdGVMaW5lKCJubyBsb2c6ICRsb2ciKTtleGl0IDN9CiRmaW49JG51bGw7aWYoVGVzdC1QYXRoICRyYyl7JGZpbj0oR2V0LUNvbnRlbnQgJHJjIC1SYXcpLlRyaW0oKX0KJGE9QChHZXQtQ29udGVudCAkbG9nIC1FbmNvZGluZyBVVEY4KTskdD0kYS5Db3VudDskbGFzdD1bTWF0aF06Ok1pbigkdCwkZnJvbSs0MDApCiRvPU5ldy1PYmplY3QgU3lzdGVtLkNvbGxlY3Rpb25zLkdlbmVyaWMuTGlzdFtzdHJpbmddCmZvcigkaT0kZnJvbTskaSAtbHQgJGxhc3Q7JGkrKyl7JG8uQWRkKCdvdXQ9JyskYVskaV0pfQokby5BZGQoInBvcz0kbGFzdCIpO2lmKCRmaW4gLWFuZCAkbGFzdCAtZ2UgJHQpeyRvLkFkZCgiZW5kPSRmaW4iKX0KJGJ5dGVzPVtUZXh0LkVuY29kaW5nXTo6VVRGOC5HZXRCeXRlcygoJG8gLWpvaW4gImBuIikpOyRzbz1bQ29uc29sZV06Ok9wZW5TdGFuZGFyZE91dHB1dCgpOyRzby5Xcml0ZSgkYnl0ZXMsMCwkYnl0ZXMuTGVuZ3RoKTskc28uRmx1c2goKQ==" | base64 -d; } | ps_enc)"; }
dist_files() ( set +f; for f in /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources; do [ ! -f "$f" ] || echo "$f"; done; return 0 )
        dist_uris() { awk "/^[ \\t]*#/ { next }
/^[ \\t]*deb(-src)?[ \\t]/ { i = 2; if (\$i ~ /^\\[/) { while (i <= NF && \$i !~ /\\]\$/) i++; i++ } if (i <= NF) print \"uri=\" \$i \" \" \$(i + 1); next }
/^[ \\t]*URIs:/ { for (j = 2; j <= NF; j++) print \"uri=\" \$j; next }
/^[ \\t]*Suites:/ { for (j = 2; j <= NF; j++) print \"suite=\" \$j; next }" "$1"; }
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
        dist_swap() { awk -v from="$2" -v to="$3" "function sw(s) { if (s == from) return to; if (index(s, from \"-\") == 1) return to substr(s, length(from) + 1); return s }
{ line = \$0; ch = 0
  if (\$0 ~ /^[ \\t]*deb(-src)?[ \\t]/ || \$0 ~ /^[ \\t]*Suites:/) { for (i = 1; i <= NF; i++) { n = sw(\$i); if (n != \$i) { \$i = n; ch = 1 } } }
  if (ch) print; else print line }" "$1"; }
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
  dd=$(date +%Y%m%d-%H%M%S)
  mkdir -p /var/backups && tar -C / -czf "/var/backups/wilco-apt-$dd.tar.gz" etc/apt || { echo "backup of /etc/apt failed" >&2; exit 3; }
  echo "wilco: backup /var/backups/wilco-apt-$dd.tar.gz"
  dist_note "$1 $2" || { rm -f "${dist_undo:?}"; echo "no room for the note of the repositories" >&2; exit 3; }
  for f in $(dist_files); do
    case $(dist_kind "$f") in
      official|proxmox) if cp -p "$f" "$f.wilco-$dd" && cp -p "$f" "$f.part" && dist_swap "$f" "$1" "$2" > "$f.part" && sync "$f.wilco-$dd" "$f.part" && dist_note "$f.wilco-$dd $f" && mv -f "$f.part" "$f"; then echo "wilco: sources $f: $1 -> $2"; else rm -f "${f:?}.part"; dist_node_undo || exit 4; echo "rewrite failed: $f" >&2; exit 3; fi ;;
      third) if dist_note "$f.wilco-off-$dd $f" && mv "$f" "$f.wilco-off-$dd"; then echo "wilco: repo disabled: $f"; else dist_node_undo || exit 4; echo "rename failed: $f" >&2; exit 3; fi ;;
    esac
  done
}
dist_undo=$kept/dist-undo
dist_note() { mkdir -p "$kept" && echo "$1" >> "$dist_undo" && sync "$dist_undo"; }
dist_node_release() { ([ ! -r /etc/os-release ] || . /etc/os-release; echo "${VERSION_CODENAME:-}"); }
dist_node_undo() {
  [ -e "$dist_undo" ] || return 0
  read -r dnu_was dnu_next < "$dist_undo" || dnu_was=
  if [ "$dnu_was" != "$(dist_node_release)" ]; then rm -f "${dist_undo:?}"; echo "wilco: this node is no longer on ${dnu_was:-its former release}: sources left as they are"; return 0; fi
  while read -r dnu_from dnu_to; do
    [ "$dnu_from" != "$dnu_was" ] && [ -e "$dnu_from" ] || continue
    # Only over what wilco wrote: a file written since is the work of somebody.
    case "$dnu_from" in
      *.wilco-off-*) [ ! -e "$dnu_to" ] || { echo "wilco: $dnu_to written since, left as it is"; continue; } ;;
      *) dist_swap "$dnu_from" "$dnu_was" "$dnu_next" | cmp -s - "$dnu_to" || { cmp -s "$dnu_from" "$dnu_to" || echo "wilco: $dnu_to changed since, left as it is"; continue; } ;;
    esac
    mv -f "$dnu_from" "$dnu_to" || { echo "sources not restored on $node: $dnu_to" >&2; return 1; }
  done < "$dist_undo"
  rm -f "${dist_undo:?}"; echo "wilco: sources restored"
}
# Before any command that installs packages: the repositories of a major upgrade cut on its way are put back, and are of the release of the node.
apt_ready() {
  if systemctl is-active --quiet wilco-major.service; then echo "major upgrade running on $node" >&2; exit 5; fi
  one_change apt "dépôts apt"
  dist_node_undo
  dist_node_same
  exec 9>&-
}
dist_node_same() {
  cur=$(dist_node_release); older=; newer=; seen=
  for r in jessie stretch buster bullseye bookworm trixie forky duke; do
    if [ "$r" = "$cur" ]; then seen=1; elif [ -n "$seen" ]; then newer="$newer $r"; else older="$older $r"; fi
  done
  [ -n "$seen" ] || { newer=$older; older=; }
  for f in $(dist_files); do
    ! grep -Eiq '^Enabled:[[:space:]]*(no|false|0)' "$f" || continue
    kind=$(dist_kind "$f")
    case "$kind" in official|proxmox|mixed) ;; *) continue ;; esac
    for u in $(dist_uris "$f" | sed -n 's/^suite=//p; s/^uri=[^ ]* //p'); do
      name=${u%%[-/]*}
      case "$name" in "$cur"|stable|oldstable|oldoldstable|testing|unstable|sid|'') continue ;; esac
      # A forgotten line of a release that is over installs nothing newer; beside other repositories, only a known newer release counts.
      case " $older " in *" $name "*) continue ;; esac
      [ "$kind" != mixed ] || case " $newer " in *" $name "*) ;; *) continue ;; esac
      echo "$f: repositories of $u, this node is on ${cur:-an unknown release}: a major upgrade is started from its own window" >&2; exit 3
    done
  done
}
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
    if apt-get -o DPkg::Lock::Timeout=300 update >/dev/null 2>&1; then echo "wilco: repo enabled for $2: $t"
    else mv "$t" "$t.wilco-refused-$(date +%Y%m%d-%H%M%S)"; echo "wilco: repo refused by apt: $t"; fi
  done
  return 0
}
dist_check='export LC_ALL=C
        dist_files() ( set +f; for f in /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources; do [ ! -f "$f" ] || echo "$f"; done; return 0 )
        dist_uris() { awk "/^[ \\t]*#/ { next }
/^[ \\t]*deb(-src)?[ \\t]/ { i = 2; if (\$i ~ /^\\[/) { while (i <= NF && \$i !~ /\\]\$/) i++; i++ } if (i <= NF) print \"uri=\" \$i \" \" \$(i + 1); next }
/^[ \\t]*URIs:/ { for (j = 2; j <= NF; j++) print \"uri=\" \$j; next }
/^[ \\t]*Suites:/ { for (j = 2; j <= NF; j++) print \"suite=\" \$j; next }" "$1"; }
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
        dist_swap() { awk -v from="$2" -v to="$3" "function sw(s) { if (s == from) return to; if (index(s, from \"-\") == 1) return to substr(s, length(from) + 1); return s }
{ line = \$0; ch = 0
  if (\$0 ~ /^[ \\t]*deb(-src)?[ \\t]/ || \$0 ~ /^[ \\t]*Suites:/) { for (i = 1; i <= NF; i++) { n = sw(\$i); if (n != \$i) { \$i = n; ch = 1 } } }
  if (ch) print; else print line }" "$1"; }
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
        o="-o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold -o DPkg::Lock::Timeout=300"
        fin() { echo "== fin code=$1 reboot=$2 $3"; echo "$1 $2 $3" > "$rc"; exit 0; }
        dist_files() ( set +f; for f in /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources; do [ ! -f "$f" ] || echo "$f"; done; return 0 )
        dist_uris() { awk "/^[ \\t]*#/ { next }
/^[ \\t]*deb(-src)?[ \\t]/ { i = 2; if (\$i ~ /^\\[/) { while (i <= NF && \$i !~ /\\]\$/) i++; i++ } if (i <= NF) print \"uri=\" \$i \" \" \$(i + 1); next }
/^[ \\t]*URIs:/ { for (j = 2; j <= NF; j++) print \"uri=\" \$j; next }
/^[ \\t]*Suites:/ { for (j = 2; j <= NF; j++) print \"suite=\" \$j; next }" "$1"; }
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
        dist_swap() { awk -v from="$2" -v to="$3" "function sw(s) { if (s == from) return to; if (index(s, from \"-\") == 1) return to substr(s, length(from) + 1); return s }
{ line = \$0; ch = 0
  if (\$0 ~ /^[ \\t]*deb(-src)?[ \\t]/ || \$0 ~ /^[ \\t]*Suites:/) { for (i = 1; i <= NF; i++) { n = sw(\$i); if (n != \$i) { \$i = n; ch = 1 } } }
  if (ch) print; else print line }" "$1"; }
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
        apt-get -o DPkg::Lock::Timeout=300 update || { undo; fin 20 0 update; }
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
            if apt-get -o DPkg::Lock::Timeout=300 update >/dev/null 2>&1; then echo "wilco: repo enabled for $to: $f"
            else mv "$f" "$f.wilco-refused-$d"; echo "wilco: repo refused by apt: $f"; fi
          else echo "wilco: repo left disabled: $f"; fi
        done
        fin 0 1 dist-upgrade'
# Tools the script needs, installed once per version (apt-get install -y --no-install-recommends), log in
# $conf/deps.log and syslog; a failure is noted in $conf/deps-failed (reason) without stopping the command that triggered the installation.
# The deps-<version> marker means "already tried"; "self-update" clears it, so updating the script starts the installation again.
# The installation runs in a detached systemd unit (wilco-deps) and control is given back at once (deps=started);
# already running: deps=running. In the unit: manual index (man-db) suspended during the installation and put back whatever
# happens, each step bounded (timeout --kill-after: its whole group is stopped), then a bounded dpkg --configure -a after a
# timeout: no package left half configured. The deps-<version> marker is set at the end of the unit. Without systemd: as before.
any_tool() { for tool in "$@"; do if command -v "$tool" >/dev/null 2>&1; then return 0; fi; done; return 1; }
deps_unit=wilco-deps.service
mandb_flag=/var/lib/man-db/auto-update
deps_missing() {
  missing=
  any_tool iostat || missing="$missing sysstat"
  any_tool traceroute mtr tracepath || missing="$missing traceroute"
  any_tool curl wget || missing="$missing curl"
  any_tool ping || missing="$missing iputils-ping"
}
deps_forget() { set +f; rm -f "$conf"/deps-[0-9]* "$conf/deps-failed"; set -f; }
deps_state() {
  if command -v systemctl >/dev/null 2>&1 && systemctl is-active --quiet "$deps_unit"; then echo "deps=running"
  elif [ -s "$conf/deps-failed" ]; then echo "deps-failed=$(head -n 1 "$conf/deps-failed" | cut -c1-200)"; fi
  return 0
}
mandb_back() { if [ -e "$mandb_flag.wilco" ]; then mv -f "$mandb_flag.wilco" "$mandb_flag" || true; fi; return 0; }
deps_detach() {
  # Outside the unit and with systemd: the installation goes to the background (code 0); otherwise (in the unit, no systemd, refused): code 1.
  [ -z "${WILCO_MAINT_DEPS_UNIT:-}" ] || return 1
  if [ ! -d /run/systemd/system ] || ! command -v systemd-run >/dev/null 2>&1; then return 1; fi
  if systemctl is-active --quiet "$deps_unit"; then echo "deps=running$missing"; return 0; fi
  systemctl reset-failed "$deps_unit" >/dev/null 2>&1 || true
  systemd-run --unit="$deps_unit" --collect --quiet --property=RuntimeMaxSec=390 --setenv=WILCO_MAINT_DEPS_UNIT=1 \
    --setenv=DEBIAN_FRONTEND=noninteractive --setenv=SSH_ORIGINAL_COMMAND=check "$self" >/dev/null 2>&1 || return 1
  echo "deps=started$missing"
  return 0
}
deps_install() {
  deps_code=0
  if ! command -v apt-get >/dev/null 2>&1; then deps_code=127; return 0; fi
  # In its own shell: the command that asked for the tools goes on.
  if ! (apt_ready) >> "$deps_log" 2>&1; then deps_code=3; echo "E: apt is not ready on $node, see above" >> "$deps_log"; return 0; fi
  # The man-db trigger rebuilds the manual index (several minutes on some nodes): suspended, put back at the end.
  mandb_back
  if [ -e "$mandb_flag" ]; then mv -f "$mandb_flag" "$mandb_flag.wilco" || true; fi
  trap 'mandb_back' EXIT
  trap 'mandb_back; exit 143' TERM HUP INT
  DEBIAN_FRONTEND=noninteractive timeout --kill-after=10 60 apt-get -o DPkg::Lock::Timeout=30 update -q >> "$deps_log" 2>&1 || true
  DEBIAN_FRONTEND=noninteractive timeout --kill-after=10 240 apt-get -o DPkg::Lock::Timeout=30 install -y -q --no-install-recommends $missing >> "$deps_log" 2>&1 || deps_code=$?
  if [ "$deps_code" -eq 124 ] || [ "$deps_code" -eq 137 ]; then
    echo "$(date '+%F %T') wilco-maint $version : delay exceeded, dpkg --configure -a" >> "$deps_log"
    DEBIAN_FRONTEND=noninteractive timeout --kill-after=5 30 dpkg --configure -a >> "$deps_log" 2>&1 || true
  fi
  mandb_back
  trap - EXIT TERM HUP INT
  return 0
}
deps_run() {
  # The tests that run the script on the development machine set WILCO_MAINT_NO_DEPS: no package is installed there.
  # An SSH session with a restricted key cannot set an environment variable: on a node, it is always empty.
  [ -z "${WILCO_MAINT_NO_DEPS:-}" ] || return 0
  [ ! -e "$conf/deps-$version" ] || return 0
  deps_missing
  mkdir -p "$conf"
  deps_forget
  if [ -z "$missing" ]; then : > "$conf/deps-$version"; return 0; fi
  if deps_detach; then return 0; fi
  deps_log="$conf/deps.log"
  echo "$(date '+%F %T') wilco-maint $version : installing$missing" >> "$deps_log"
  logger -t wilco-maint "installing$missing" >/dev/null 2>&1 || true
  deps_install
  wanted=$missing
  deps_missing
  : > "$conf/deps-$version"
  if [ "$deps_code" -eq 0 ] && [ -z "$missing" ]; then
    echo "$(date '+%F %T') wilco-maint $version : installed$wanted" >> "$deps_log"
    logger -t wilco-maint "installed$wanted" >/dev/null 2>&1 || true
    echo "deps=installed$wanted"
    return 0
  fi
  deps_reason=$(tail -n 40 "$deps_log" | grep '^E:' | tail -n 1 | cut -c1-200)
  [ -n "$deps_reason" ] || deps_reason="apt-get code $deps_code"
  echo "${wanted# }: $deps_reason" > "$conf/deps-failed"
  echo "$(date '+%F %T') wilco-maint $version : failed$wanted : $deps_reason" >> "$deps_log"
  logger -t wilco-maint "failed$wanted : $deps_reason" >/dev/null 2>&1 || true
  echo "deps-failed=${wanted# }: $deps_reason"
  return 0
}
# Checks of the arguments of the Health actions (ZFS pool, by-id disk, LVM vg/pool).
hx_tok() { [ -n "$1" ] && [ ${#1} -le "$2" ] || refuse; case "$1" in *[!A-Za-z0-9_.:-]*|[!A-Za-z0-9]*) refuse ;; esac; }
hx_pool() { hx_tok "$1" 64; case "$1" in [!A-Za-z]*|*:*) refuse ;; esac; zpool list -H -o name "$1" >/dev/null 2>&1 || { echo "no zfs pool $1 on $node" >&2; exit 3; }; }
hx_byid() { case "$1" in /dev/disk/by-id/*) hx_tok "${1#/dev/disk/by-id/}" 128 ;; *) refuse ;; esac; [ -b "$1" ] || { echo "no disk $1 on $node" >&2; exit 3; }; }
hx_lv() { [ -n "$1" ] && [ ${#1} -le 64 ] || refuse; case "$1" in *[!A-Za-z0-9_.+-]*|[!A-Za-z0-9]*) refuse ;; esac; }
hx_free() { df -Pk / | awk 'NR==2 {print $4}'; }
hx_kb() { if [ -d "$1" ]; then du -sk "$1" 2>/dev/null | awk '{print $1}'; else echo 0; fi; }
case "$cmd" in
  # The "check" that follows the installation or replacement of the script installs what it needs, once per version.
  # Only the one run by the installation (root) or by "self-update" (armed, audited), or in the wilco-deps unit; a "check"
  # received through the key (read-only, neither armed nor audited) no longer installs anything. A restricted key cannot set WILCO_MAINT_DEPS.
  check) no_arg
    [ -z "${WILCO_MAINT_DEPS:-}${WILCO_MAINT_DEPS_UNIT:-}" ] || deps_run || true
    echo "wilco-maint $version $node"
    echo "script=$content" ;;
  facts) no_arg
    echo "version=$version"
    echo "node=$node"
    echo "product=$(product)"
    echo "governor=$(cpu_governor)"
    echo "governors=$(cpu_governors)"
    echo "governor-boot=$(boot_governor)"
    echo "nag=$(nag_state)"
    if packages_busy; then echo "packages=running"; else echo "packages=idle"; fi
    if [ -e "$dist_undo" ] && ! systemctl is-active --quiet wilco-major.service; then echo "repos=pending"; fi
    echo "net-back=$(net_state)"
    deps_state ;; # Outils en cours d'installation (deps=running) ou raison du dernier echec (deps-failed=)
  upgrade) no_arg
    node_upgrade "apt-get update && $up_apt dist-upgrade" ;;
  upgrade-only)
    # "upgrade-only pkg[,pkg…]": these packages alone (20 at most), leaving out those that are not installed. Simulated first: nothing is
    # installed if a package would be removed. "name-" means "remove" for apt: refused.
    printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z0-9][A-Za-z0-9+._-]{0,99}(,[A-Za-z0-9][A-Za-z0-9+._-]{0,99}){0,19}$' || refuse
    case "$arg," in *-,*) refuse ;; esac
    up_pkgs=
    for up_p in $(printf '%s' "$arg" | tr ',' ' '); do
      if dpkg-query -W -f='${db:Status-Abbrev}' "$up_p" 2>/dev/null | grep -q '^.i'; then up_pkgs="$up_pkgs $up_p"; fi
    done
    [ -n "$up_pkgs" ] || { echo "not installed on $node: $arg, nothing changed" >&2; exit 3; }
    node_upgrade 'apt-get update || exit
      if LC_ALL=C apt-get -s install --only-upgrade "$@" | grep "^Remv "; then echo "packages would be removed: nothing installed"; exit 3; fi
      '"$up_apt"' --no-remove install --only-upgrade "$@"' $up_pkgs ;;
  ha-enable) no_arg; ha-manager crm-command node-maintenance enable "$node" ;;
  ha-disable) no_arg; ha-manager crm-command node-maintenance disable "$node" ;;
  self-update) no_arg
    one_change script "script de wilco" # Two at the same time: the one that is checked must be the one that is put in place
    cat > "$self.new"
    if ! signed_body "$self.new"; then
      rm -f "$self.new" "$self.new.sig" "$self.new.pub" "$self.new.body"; echo "script non signé par Wilco : rien n'est remplacé" >&2; exit 3
    fi
    if [ "$(head -n 1 "$self.new")" != "#!/bin/sh" ] || ! grep -Eq "^# wilco-maint version=[0-9]" "$self.new" || ! sh -n "$self.new"; then
      rm -f "$self.new"; echo "script reçu invalide : rien n'est remplacé" >&2; exit 3
    fi
    received=$(sed -n 's/^# wilco-maint version=//p' "$self.new" | head -n 1)
    if version_older "$received" "$version"; then # Signed one day, with the faults corrected since
      rm -f "$self.new"; echo "script reçu ($received) plus ancien que celui de $node ($version) : rien n'est remplacé" >&2; exit 3
    fi
    chmod 755 "$self.new"
    sync "$self.new"
    mv "$self.new" "$self"
    exec 9>&-
    set +f; rm -f "$conf"/deps-[0-9]*; set -f # The dependencies are checked again by the "check" of the new script
    WILCO_MAINT_DEPS=1 SSH_ORIGINAL_COMMAND=check "$self" ;;
  governor) word_arg
    case " $(cpu_governors) " in
      *" $arg "*) ;;
      *) echo "governor « $arg » non proposé par $node (proposés : $(cpu_governors))" >&2; exit 3 ;;
    esac
    mkdir -p "$conf"
    echo "$arg" > "$conf/governor"
    governor_unit
    set_governor "$arg"
    echo "governor=$(cpu_governor)" ;;
  governor-boot) no_arg
    if [ -s "$conf/governor" ]; then set_governor "$(cat "$conf/governor")"; fi ;;
  nag-remove) no_arg
    state=$(nag_state)
    if [ "$state" = removed ]; then echo "nag=removed"; exit 0; fi
    if [ "$state" != present ]; then
      echo "bandeau d'abonnement introuvable dans $toolkit (version de proxmox-widget-toolkit non reconnue) : rien n'est modifié" >&2; exit 3
    fi
    cp -p "$toolkit" "$toolkit.wilco-orig"
    sed -Ezi "s/(Ext.Msg.show\(\{\s+title: gettext\('No valid sub)/void\(\{ \/\/\1/g" "$toolkit"
    if [ "$(nag_state)" != removed ]; then
      cp -p "$toolkit.wilco-orig" "$toolkit"; echo "remplacement sans effet : fichier d'origine remis" >&2; exit 3
    fi
    for service in pveproxy proxmox-backup-proxy; do
      if systemctl is-active --quiet "$service"; then systemctl reload-or-restart "$service"; fi
    done
    echo "nag=removed" ;;
  route) route_arg
    tool=$(trace_tool)
    echo "tool=$tool"
    ip -4 route show default 2>/dev/null | sed 's/^/default=/' || true
    limit=$((hops * wait + 10))
    for target in $targets; do
      echo "trace=$target"
      echo "via=$(ip -4 route get "$target" 2>/dev/null | head -n 1 || true)"
      case "$tool" in
        traceroute) timeout "$limit" traceroute -n -q 1 -w "$wait" -m "$hops" "$target" 2>&1 || true ;;
        mtr) timeout "$limit" mtr -r -n -c 1 -G "$wait" -m "$hops" "$target" 2>&1 || true ;;
        tracepath) timeout "$limit" tracepath -n -m "$hops" "$target" 2>&1 || true ;;
      esac
      echo "trace-end=$target"
    done ;;
  listen) listen_arg
    for guest in $guests; do
      echo "guest=$guest"
      if [ -f "/etc/pve/nodes/$node/lxc/$guest.conf" ]; then
        echo "type=lxc"
        guest_mark timeout 60 pct exec "$guest" -- sh -c "$probe" || echo "exit=$?"
      elif [ -f "/etc/pve/nodes/$node/qemu-server/$guest.conf" ]; then
        if timeout 10 qm guest cmd "$guest" get-osinfo 2>/dev/null | grep -q '"mswindows"'; then
          echo "type=windows"
          guest_mark guest_exec 40 "$guest" --timeout 30 -- netstat -ano -p TCP || echo "exit=$?"
          guest_mark guest_exec 40 "$guest" --timeout 30 -- tasklist /fo csv /nh || echo "exit=$?"
          guest_mark guest_exec 70 "$guest" --timeout 60 -- powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand JABFAHIAcgBvAHIAQQBjAHQAaQBvAG4AUAByAGUAZgBlAHIAZQBuAGMAZQA9ACcAUwBpAGwAZQBuAHQAbAB5AEMAbwBuAHQAaQBuAHUAZQAnAAoAJABvAD0ATgBlAHcALQBPAGIAagBlAGMAdAAgAFMAeQBzAHQAZQBtAC4AQwBvAGwAbABlAGMAdABpAG8AbgBzAC4ARwBlAG4AZQByAGkAYwAuAEwAaQBzAHQAWwBzAHQAcgBpAG4AZwBdAAoAJAB3AD0ARwBlAHQALQBDAGkAbQBJAG4AcwB0AGEAbgBjAGUAIABXAGkAbgAzADIAXwBPAHAAZQByAGEAdABpAG4AZwBTAHkAcwB0AGUAbQAKAGkAZgAoACQAdwApAHsAJABvAC4AQQBkAGQAKAAnAG8AcwA9AHcAaQBuAGQAbwB3AHMAfAAnACsAJAB3AC4AVgBlAHIAcwBpAG8AbgArACcAfAAnACsAJAB3AC4AQwBhAHAAdABpAG8AbgApAH0ACgAkAGMAPQBHAGUAdAAtAEkAdABlAG0AUAByAG8AcABlAHIAdAB5ACAAJwBIAEsATABNADoAXABTAE8ARgBUAFcAQQBSAEUAXABNAGkAYwByAG8AcwBvAGYAdABcAFcAaQBuAGQAbwB3AHMAIABOAFQAXABDAHUAcgByAGUAbgB0AFYAZQByAHMAaQBvAG4AJwAKAGkAZgAoACQAYwAuAEMAdQByAHIAZQBuAHQAQgB1AGkAbABkACkAewAkAG8ALgBBAGQAZAAoACcAdwBpAG4AdgBlAHIAPQAnACsAJABjAC4AQwB1AHIAcgBlAG4AdABCAHUAaQBsAGQAKwAnAHwAJwArACQAYwAuAFUAQgBSACsAJwB8ACcAKwAkACgAaQBmACgAJABjAC4ARABpAHMAcABsAGEAeQBWAGUAcgBzAGkAbwBuACkAewAkAGMALgBEAGkAcwBwAGwAYQB5AFYAZQByAHMAaQBvAG4AfQBlAGwAcwBlAHsAJABjAC4AUgBlAGwAZQBhAHMAZQBJAGQAfQApACsAJwB8ACcAKwAkAGMALgBJAG4AcwB0AGEAbABsAGEAdABpAG8AbgBUAHkAcABlACsAJwB8ACcAKwAkAGMALgBFAGQAaQB0AGkAbwBuAEkARAArACcAfAAnACsAJABjAC4AUAByAG8AZAB1AGMAdABOAGEAbQBlACsAJwB8ACcAKwAkAGUAbgB2ADoAUABSAE8AQwBFAFMAUwBPAFIAXwBBAFIAQwBIAEkAVABFAEMAVABVAFIARQApAH0ACgBHAGUAdAAtAEgAbwB0AEYAaQB4ACAAfAAgAFMAZQBsAGUAYwB0AC0ATwBiAGoAZQBjAHQAIAAtAEYAaQByAHMAdAAgADUAMAAwACAAfAAgAEYAbwByAEUAYQBjAGgALQBPAGIAagBlAGMAdAAgAHsAaQBmACgAJABfAC4ASABvAHQARgBpAHgASQBEACkAewAkAG8ALgBBAGQAZAAoACcAawBiAD0AJwArACQAXwAuAEgAbwB0AEYAaQB4AEkARAApAH0AfQAKAGYAbwByAGUAYQBjAGgAKAAkAHMAIABpAG4AIABHAGUAdAAtAFMAZQByAHYAaQBjAGUAKQB7AGkAZgAoACQAcwAuAFMAdABhAHQAdQBzACAALQBlAHEAIAAnAFIAdQBuAG4AaQBuAGcAJwAgAC0AYQBuAGQAIAAoACQAcwAuAE4AYQBtAGUAIAAtAGUAcQAgACcAVwAzAFMAVgBDACcAIAAtAG8AcgAgACQAcwAuAE4AYQBtAGUAIAAtAGwAaQBrAGUAIAAnAE0AUwBTAFEATAAqACcAKQApAHsAJABvAC4AQQBkAGQAKAAnAHMAdgBjAD0AJwArACQAcwAuAE4AYQBtAGUAKQB9AH0ACgAkAGkAPQBHAGUAdAAtAEkAdABlAG0AUAByAG8AcABlAHIAdAB5ACAAJwBIAEsATABNADoAXABTAE8ARgBUAFcAQQBSAEUAXABNAGkAYwByAG8AcwBvAGYAdABcAEkAbgBlAHQAUwB0AHAAJwAKAGkAZgAoACQAaQAuAE0AYQBqAG8AcgBWAGUAcgBzAGkAbwBuACkAewAkAG8ALgBBAGQAZAAoACcAdgBlAHIAPQBpAGkAcwAgACcAKwAkAGkALgBNAGEAagBvAHIAVgBlAHIAcwBpAG8AbgArACcALgAnACsAJABpAC4ATQBpAG4AbwByAFYAZQByAHMAaQBvAG4AKQB9AAoAJABkAD0ARwBlAHQALQBDAG8AbQBtAGEAbgBkACAAZABvAHQAbgBlAHQACgBpAGYAKAAkAGQAKQB7ACYAIAAkAGQALgBTAG8AdQByAGMAZQAgAC0ALQBsAGkAcwB0AC0AcgB1AG4AdABpAG0AZQBzACAAfAAgAFMAZQBsAGUAYwB0AC0ATwBiAGoAZQBjAHQAIAAtAEYAaQByAHMAdAAgADIAMAAgAHwAIABGAG8AcgBFAGEAYwBoAC0ATwBiAGoAZQBjAHQAIAB7ACQAbwAuAEEAZABkACgAJwB2AGUAcgA9AGQAbwB0AG4AZQB0ACAAJwArACQAXwApAH0AfQAKAGUAbABzAGUAewBmAG8AcgBlAGEAYwBoACgAJABrACAAaQBuACAAJwBNAGkAYwByAG8AcwBvAGYAdAAuAE4ARQBUAEMAbwByAGUALgBBAHAAcAAnACwAJwBNAGkAYwByAG8AcwBvAGYAdAAuAEEAcwBwAE4AZQB0AEMAbwByAGUALgBBAHAAcAAnACkAewAkAHIAPQBHAGUAdAAtAEkAdABlAG0AIAAoACcASABLAEwATQA6AFwAUwBPAEYAVABXAEEAUgBFAFwAZABvAHQAbgBlAHQAXABTAGUAdAB1AHAAXABJAG4AcwB0AGEAbABsAGUAZABWAGUAcgBzAGkAbwBuAHMAXAB4ADYANABcAHMAaABhAHIAZQBkAGYAeABcACcAKwAkAGsAKQA7AGkAZgAoACQAcgApAHsAZgBvAHIAZQBhAGMAaAAoACQAdgAgAGkAbgAgACQAcgAuAFAAcgBvAHAAZQByAHQAeQApAHsAJABvAC4AQQBkAGQAKAAnAHYAZQByAD0AZABvAHQAbgBlAHQAIAAnACsAJABrACsAJwAgACcAKwAkAHYAKQB9AH0AfQB9AAoAJABuAD0ARwBlAHQALQBJAHQAZQBtAFAAcgBvAHAAZQByAHQAeQAgACcASABLAEwATQA6AFwAUwBPAEYAVABXAEEAUgBFAFwATQBpAGMAcgBvAHMAbwBmAHQAXABNAGkAYwByAG8AcwBvAGYAdAAgAFMAUQBMACAAUwBlAHIAdgBlAHIAXABJAG4AcwB0AGEAbgBjAGUAIABOAGEAbQBlAHMAXABTAFEATAAnAAoAaQBmACgAJABuACkAewBmAG8AcgBlAGEAYwBoACgAJABwACAAaQBuACAAJABuAC4AUABTAE8AYgBqAGUAYwB0AC4AUAByAG8AcABlAHIAdABpAGUAcwApAHsAaQBmACgAJABwAC4ATgBhAG0AZQAgAC0AbgBvAHQAbABpAGsAZQAgACcAUABTACoAJwApAHsAJAB4AD0ARwBlAHQALQBJAHQAZQBtAFAAcgBvAHAAZQByAHQAeQAgACgAJwBIAEsATABNADoAXABTAE8ARgBUAFcAQQBSAEUAXABNAGkAYwByAG8AcwBvAGYAdABcAE0AaQBjAHIAbwBzAG8AZgB0ACAAUwBRAEwAIABTAGUAcgB2AGUAcgBcACcAKwAkAHAALgBWAGEAbAB1AGUAKwAnAFwAUwBlAHQAdQBwACcAKQA7AGkAZgAoACQAeAApAHsAJABvAC4AQQBkAGQAKAAnAHYAZQByAD0AbQBzAHMAcQBsACAAJwArACQAeAAuAFAAYQB0AGMAaABMAGUAdgBlAGwAKwAnAHwAJwArACQAeAAuAFMAUAArACcAfAAnACsAJAB4AC4ARQBkAGkAdABpAG8AbgArACcAfAAnACsAJABwAC4ATgBhAG0AZQApAH0AfQB9AH0ACgBbAE4AZQB0AC4AUwBlAHIAdgBpAGMAZQBQAG8AaQBuAHQATQBhAG4AYQBnAGUAcgBdADoAOgBTAGUAcgB2AGUAcgBDAGUAcgB0AGkAZgBpAGMAYQB0AGUAVgBhAGwAaQBkAGEAdABpAG8AbgBDAGEAbABsAGIAYQBjAGsAPQB7ACQAdAByAHUAZQB9AAoAZgBvAHIAZQBhAGMAaAAoACQAdQAgAGkAbgAgACcAaAB0AHQAcAA6AC8ALwAxADIANwAuADAALgAwAC4AMQA6ADgAMAAvACcALAAnAGgAdAB0AHAAcwA6AC8ALwAxADIANwAuADAALgAwAC4AMQA6ADQANAAzAC8AJwApAHsACgAkAHAAbwByAHQAPQAoAFsAVQByAGkAXQAkAHUAKQAuAFAAbwByAHQACgAkAHEAPQAkAG4AdQBsAGwACgB0AHIAeQB7ACQAcQA9AEkAbgB2AG8AawBlAC0AVwBlAGIAUgBlAHEAdQBlAHMAdAAgAC0AVQByAGkAIAAkAHUAIAAtAFUAcwBlAEIAYQBzAGkAYwBQAGEAcgBzAGkAbgBnACAALQBUAGkAbQBlAG8AdQB0AFMAZQBjACAAMwAgAC0ATQBhAHgAaQBtAHUAbQBSAGUAZABpAHIAZQBjAHQAaQBvAG4AIAAwAH0AYwBhAHQAYwBoAHsAJABxAD0AJABfAC4ARQB4AGMAZQBwAHQAaQBvAG4ALgBSAGUAcwBwAG8AbgBzAGUAfQAKAGkAZgAoACQAcQApAHsAZgBvAHIAZQBhAGMAaAAoACQAaAAgAGkAbgAgACcAUwBlAHIAdgBlAHIAJwAsACcAWAAtAFAAbwB3AGUAcgBlAGQALQBCAHkAJwAsACcAWAAtAEEAcwBwAE4AZQB0AC0AVgBlAHIAcwBpAG8AbgAnACwAJwBYAC0AQQBzAHAATgBlAHQATQB2AGMALQBWAGUAcgBzAGkAbwBuACcAKQB7ACQAdgA9ACQAcQAuAEgAZQBhAGQAZQByAHMAWwAkAGgAXQA7AGkAZgAoACQAdgApAHsAJABvAC4AQQBkAGQAKAAnAGgAZAByAD0AJwArACQAcABvAHIAdAArACcAIAAnACsAJABoACsAJwA6ACAAJwArACQAdgApAH0AfQAKAGkAZgAoACQAcQAuAEMAbwBuAHQAZQBuAHQAIAAtAG0AYQB0AGMAaAAgACcAPABtAGUAdABhAFsAXgA+AF0AKgBnAGUAbgBlAHIAYQB0AG8AcgBbAF4APgBdACoAYwBvAG4AdABlAG4AdAA9ACIAKABbAF4AIgBdACsAKQAiACcAKQB7ACQAbwAuAEEAZABkACgAJwBnAGUAbgA9ACcAKwAkAHAAbwByAHQAKwAnACAAJwArACQATQBhAHQAYwBoAGUAcwBbADEAXQApAH0AfQB9AAoAJABvAC4AQQBkAGQAKAAnAHAAawBnAHMAPQB3AGkAbgBkAG8AdwBzACcAKQAKAGYAbwByAGUAYQBjAGgAKAAkAGsAIABpAG4AIAAnAEgASwBMAE0AOgBcAFMATwBGAFQAVwBBAFIARQBcAE0AaQBjAHIAbwBzAG8AZgB0AFwAVwBpAG4AZABvAHcAcwBcAEMAdQByAHIAZQBuAHQAVgBlAHIAcwBpAG8AbgBcAFUAbgBpAG4AcwB0AGEAbABsAFwAKgAnACwAJwBIAEsATABNADoAXABTAE8ARgBUAFcAQQBSAEUAXABXAE8AVwA2ADQAMwAyAE4AbwBkAGUAXABNAGkAYwByAG8AcwBvAGYAdABcAFcAaQBuAGQAbwB3AHMAXABDAHUAcgByAGUAbgB0AFYAZQByAHMAaQBvAG4AXABVAG4AaQBuAHMAdABhAGwAbABcACoAJwApAHsARwBlAHQALQBJAHQAZQBtAFAAcgBvAHAAZQByAHQAeQAgACQAawAgAHwAIABXAGgAZQByAGUALQBPAGIAagBlAGMAdAAgAHsAJABfAC4ARABpAHMAcABsAGEAeQBOAGEAbQBlACAALQBhAG4AZAAgACQAXwAuAEQAaQBzAHAAbABhAHkAVgBlAHIAcwBpAG8AbgAgAC0AYQBuAGQAIAAtAG4AbwB0ACAAJABfAC4AUwB5AHMAdABlAG0AQwBvAG0AcABvAG4AZQBuAHQAfQAgAHwAIABTAGUAbABlAGMAdAAtAE8AYgBqAGUAYwB0ACAALQBGAGkAcgBzAHQAIAAxADUAMAAwACAAfAAgAEYAbwByAEUAYQBjAGgALQBPAGIAagBlAGMAdAAgAHsAJABvAC4AQQBkAGQAKAAnAHAAawBnAD0AJwArACgAJABfAC4ARABpAHMAcABsAGEAeQBOAGEAbQBlACAALQByAGUAcABsAGEAYwBlACAAJwBcAHwAJwAsACcALwAnACkAKwAnAHwAJwArACQAXwAuAEQAaQBzAHAAbABhAHkAVgBlAHIAcwBpAG8AbgArACcAfAB8ACcAKQB9AH0ACgAkAG8AIAAtAGoAbwBpAG4AIAAiAGAAbgAiAA== || echo "exit=$?"
        else
          echo "type=linux"
          guest_mark timeout 70 qm guest exec "$guest" --timeout 60 -- sh -c "$probe" || echo "exit=$?"
        fi
      else
        echo "type=absent"
      fi
      echo "guest-end=$guest"
    done ;;
  osd-create) osd_opts; disk_arg; pveceph osd create "/dev/$arg" $opts ;;
  osd-destroy) osd_arg; pveceph osd destroy "$arg" --cleanup 1 ;;
  crush-site) site_arg
    old=$(crush_place "$node")
    if [ "$arg" = _ ]; then
      ceph osd crush move "$node" root=default
    else
      levels=$(crush_levels)
      crush_bucket "$site" "${levels% *}"
      stype=$btype
      ceph osd crush move "$site" root=default
      if [ -n "$zone" ]; then
        [ "${levels#* }" != host ] || { echo "pas de niveau sous $stype pour une zone" >&2; exit 3; }
        crush_bucket "$zone" "${levels#* }"
        ceph osd crush move "$zone" "$stype=$site"
        ceph osd crush move "$node" "$btype=$zone"
      else
        ceph osd crush move "$node" "$stype=$site"
      fi
    fi
    drop_if_empty "${old#* }"
    drop_if_empty "${old% *}"
    echo "site=$arg" ;;
  # "crush-rule": 1, 2 or 2z (copies per site at most; 2z: in 2 zones), followed or not by "_class" (only those disks),
  # or "h_class" (one copy per node, one class: back to no sites).
  crush-rule) printf '%s' "$arg" | grep -Eq '^((1|2|2z)(_[a-z0-9_]{1,16})?|h_[a-z0-9_]{1,16})$' || refuse
    kind=${arg%%_*}
    class=
    case "$arg" in *_*) class=${arg#*_} ;; esac
    if [ "$kind" = h ]; then rule=wilco_hosts_$class; else rule=wilco_sites_$arg; fi
    if ceph osd crush rule ls | grep -qx "$rule"; then echo "rule=$rule"; exit 0; fi
    levels=$(crush_levels)
    case "$kind" in
      h) ceph osd crush rule create-replicated "$rule" default host "$class" ;;
      1) ceph osd crush rule create-replicated "$rule" default "${levels% *}" ${class:+"$class"} ;;
      *)
        # Two sites: one site chosen then 2 nodes in it (2z: 2 zones), then the other one (3 copies: 2 + 1, 4: 2 per site). Map
        # read again, rule inserted before the choose_args if any, map set again only if nobody changed it in the meantime
        # (version passed to setcrushmap).
        leaf=host
        [ "$kind" = 2 ] || leaf=${levels#* }
        take=default
        [ -z "$class" ] || take="default class $class"
        work=$(mktemp -d)
        trap 'rm -rf "$work"' EXIT
        epoch=$(ceph osd getcrushmap -o "$work/map" 2>&1 | tail -n 1 | awk '{print $NF}')
        crushtool -d "$work/map" -o "$work/map.txt"
        id=$(ceph osd crush rule dump -f json | python3 -c 'import json, sys; print(max([r["rule_id"] for r in json.load(sys.stdin)] + [-1]) + 1)')
        printf 'rule %s {\n\tid %s\n\ttype replicated\n\tstep take %s\n\tstep choose firstn 0 type %s\n\tstep chooseleaf firstn 2 type %s\n\tstep emit\n}\n' "$rule" "$id" "$take" "${levels% *}" "$leaf" > "$work/rule.txt"
        awk -v f="$work/rule.txt" '/^# choose_args/ && !done { while ((getline l < f) > 0) print l; done = 1 } { print } END { if (!done) while ((getline l < f) > 0) print l }' "$work/map.txt" > "$work/full.txt"
        crushtool -c "$work/full.txt" -o "$work/new"
        ceph osd setcrushmap -i "$work/new" "$epoch" ;;
    esac
    echo "rule=$rule" ;;
  # "crush-rule-prune": rules of the application that no pool uses are removed (Ceph itself refuses a rule in use).
  crush-rule-prune) no_arg
    used=" $(ceph osd pool ls detail -f json | python3 -c 'import json, sys; print(" ".join(str(p["crush_rule"]) for p in json.load(sys.stdin)))') "
    list=$(mktemp)
    trap 'rm -f "$list"' EXIT
    ceph osd crush rule dump -f json | python3 -c 'import json, re, sys; [print(r["rule_id"], r["rule_name"]) for r in json.load(sys.stdin) if re.fullmatch(r"wilco_(sites|hosts)_[a-z0-9_]{1,24}", r["rule_name"])]' > "$list"
    while read -r id rule; do
      case "$used" in *" $id "*) ;; *) ceph osd crush rule rm "$rule"; echo "removed=$rule" ;; esac
    done < "$list"
    echo "prune=done" ;;
  # "delnode": removes from the cluster a node that is dead or removed for good, run from an online node; nothing if it is online,
  # missing, or still holds a VM or a container.
  delnode) node_arg
    state=$(member_state "$arg")
    case "$state" in
      offline) ;;
      absent) echo "$arg n'est pas membre du cluster" >&2; exit 3 ;;
      *) echo "$arg est en ligne : à éteindre d'abord" >&2; exit 3 ;;
    esac
    no_confs "$arg"
    pvecm delnode "$arg"
    if [ -d "/etc/pve/nodes/$arg" ]; then rm -rf -- "/etc/pve/nodes/$arg"; fi
    echo "delnode=$arg" ;;
  # "guest-confs" (read-only): configuration of each VM and container of an offline node, main section only.
  guest-confs) node_arg; offline_node "$arg"
    set +f
    for conf in "/etc/pve/nodes/$arg"/qemu-server/*.conf "/etc/pve/nodes/$arg"/lxc/*.conf; do
      [ -e "$conf" ] || continue
      case "$conf" in */lxc/*) kind=lxc ;; *) kind=qemu ;; esac
      echo "conf=$kind $(basename "$conf" .conf)"
      sed '/^\[/,$d' "$conf"
      echo "conf-end"
    done
    set -f ;;
  # "conf-move": VM of an offline node taken over by an online node (Proxmox procedure for a dead node), shared disks only.
  conf-move) conf_arg
    [ -n "$dst" ] && [ "$dst" != "$src" ] || refuse
    [ "$(member_state "$dst")" = online ] || { echo "$dst n'est pas un nœud en ligne du cluster" >&2; exit 3; }
    bad=$(local_disks "$conf")
    [ -z "$bad" ] || { echo "VM $vmid : disque sur un stockage non partagé ($bad) : refusé" >&2; exit 3; }
    mv "$conf" "/etc/pve/nodes/$dst/$folder/$vmid.conf"
    echo "moved=$vmid $dst" ;;
  # "conf-drop": lost VM (local disk of an offline node), its configuration deleted.
  conf-drop) conf_arg
    [ -z "$dst" ] || refuse
    rm -f -- "$conf"
    echo "dropped=$vmid" ;;
  # "osd-purge": OSD removed from the map, from authentication and from CRUSH, from any node; never a running OSD.
  osd-purge) osd_arg
    up=$(ceph osd dump -f json | python3 -c 'import json, sys; o = [x for x in json.load(sys.stdin)["osds"] if x["osd"] == int(sys.argv[1])]; print("absent" if not o else o[0]["up"])' "$arg")
    case "$up" in
      absent) echo "osd.$arg absent : rien à purger"; exit 0 ;;
      0) ;;
      *) echo "osd.$arg est encore en marche : à arrêter d'abord" >&2; exit 3 ;;
    esac
    ceph osd purge "$arg" --yes-i-really-mean-it
    echo "purged=osd.$arg" ;;
  # "node-forget": traces of a node already out of the cluster (folder, known SSH keys, monitor, mgr and mds keys, empty CRUSH bucket).
  node-forget) node_arg
    [ "$(member_state "$arg")" = absent ] || { echo "$arg est encore membre du cluster : pvecm delnode d'abord" >&2; exit 3; }
    no_confs "$arg"
    if [ -d "/etc/pve/nodes/$arg" ]; then rm -rf -- "/etc/pve/nodes/$arg"; fi
    if [ -f /etc/pve/priv/known_hosts ]; then forget_host_keys /etc/pve/priv/known_hosts "$arg"; fi
    if command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ]; then
      if ceph mon dump -f json 2>/dev/null | python3 -c 'import json, sys; sys.exit(0 if any(m["name"] == sys.argv[1] for m in json.load(sys.stdin)["mons"]) else 1)' "$arg"; then
        ceph mon remove "$arg"
      fi
      forget_mon_conf "$arg"
      ceph auth del "mgr.$arg" 2>/dev/null || true
      ceph auth del "mds.$arg" 2>/dev/null || true
      if ceph osd crush ls "$arg" >/dev/null 2>&1; then
        if [ -z "$(ceph osd crush ls "$arg")" ]; then ceph osd crush remove "$arg"; else echo "bucket CRUSH $arg pas vide : laissé" >&2; fi
      fi
    fi
    echo "forgot=$arg" ;;
  # "client-ip": address the key connects from (wilco host seen from the nodes), digits, dots and colons only.
  # "join-facts" (read): node about to join a cluster; argument: the IPv4 of a member, tried with a ping.
  join-facts) ipv4 "$arg" || refuse
    echo "pve=$(pveversion 2>/dev/null | sed -n 's#^pve-manager/\([0-9.]*\).*#\1#p')"
    count=0
    set +f
    for conf in /etc/pve/nodes/"$node"/qemu-server/*.conf /etc/pve/nodes/"$node"/lxc/*.conf; do
      if [ -e "$conf" ]; then count=$((count + 1)); fi
    done
    set -f
    echo "guests=$count"
    if [ -e /etc/pve/corosync.conf ] || [ -e /etc/corosync/corosync.conf ]; then echo cluster=1; else echo cluster=0; fi
    if ping -c 1 -W 2 "$arg" >/dev/null 2>&1; then echo reach=1; else echo reach=0; fi ;;
  # "join": pvecm add on this node, empty and outside a cluster; cluster root password on standard input.
  join) join_arg
    [ ! -e /etc/pve/corosync.conf ] || { echo "$node est déjà dans un cluster" >&2; exit 3; }
    set +f
    for conf in /etc/pve/nodes/"$node"/qemu-server/*.conf /etc/pve/nodes/"$node"/lxc/*.conf; do
      if [ -e "$conf" ]; then echo "VM ou conteneur sur $node ($conf) : un nœud qui rejoint un cluster doit être vide" >&2; exit 3; fi
    done
    set -f
    password=
    IFS= read -r password || true
    [ -n "$password" ] || { echo "mot de passe root du cluster manquant" >&2; exit 3; }
    if [ -n "$link1" ]; then
      printf '%s\n' "$password" | pvecm add "$member" --fingerprint "$fp" --link0 "$link0" --link1 "$link1"
    else
      printf '%s\n' "$password" | pvecm add "$member" --fingerprint "$fp" --link0 "$link0"
    fi
    echo "joined=$node" ;;
  client-ip) no_arg
    client=${SSH_CLIENT:-}
    client=${client%% *}
    case "$client" in ''|*[!0-9A-Fa-f.:]*) echo "adresse du client illisible" >&2; exit 3 ;; esac
    echo "client-ip=$client" ;;
  # "updatecerts": self-signed certificate of the node regenerated by the cluster, then the web interface reloaded.
  updatecerts) no_arg
    pvecm updatecerts --force
    systemctl reload-or-restart pveproxy
    echo "certs=renewed" ;;
  # "unlock": lock left on a VM or a container of this node (crashed backup or migration) removed.
  unlock) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
    [ ${#arg} -le 9 ] || refuse
    if [ -e "/etc/pve/qemu-server/$arg.conf" ]; then qm unlock "$arg"
    elif [ -e "/etc/pve/lxc/$arg.conf" ]; then pct unlock "$arg"
    else echo "VM $arg absente de $node" >&2; exit 3; fi
    echo "unlocked=$arg" ;;
  # "dirs": the folder (or its closest existing parent: where it would be created), then its subfolders.
  dirs) dir_arg
    at=$arg
    while [ ! -d "$at" ]; do
      [ ! -e "$at" ] || { echo "$at n'est pas un dossier sur $node" >&2; exit 3; }
      at=$(dirname "$at")
    done
    if [ "$at" = "$arg" ]; then echo "exists=1"; else echo "exists=0"; fi
    echo "here=$(dir_facts "$at")"
    if [ "$at" = "$arg" ]; then
      timeout 10 find "$arg" -mindepth 1 -maxdepth 1 -type d ! -name '.*' -printf '%f\n' 2>/dev/null | sort | head -n 100 | while IFS= read -r name; do
        echo "dir=$(dir_facts "${arg%/}/$name")|$name"
      done
    fi ;;
  # "helper-lxc": community-scripts LXC script, the current day's one, in a
  # detached systemd unit (a lost connection does not stop it), bounded to the given duration; its output is followed until it ends. Without
  # questions: mode=generated takes the var_* values alone, where mode=default asks for the storages that its own default.vars does not name.
  helper-lxc) helper_arg
    [ -z "$(find /etc/pve/nodes -name "$ctid.conf" 2>/dev/null)" ] || { echo "n° $ctid déjà pris dans le cluster" >&2; exit 3; }
    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    curl -fsSL --max-time 60 "https://raw.githubusercontent.com/community-scripts/ProxmoxVE/main/ct/$app.sh" -o "$work/$app.sh" || { echo "script $app.sh introuvable sur https://raw.githubusercontent.com/community-scripts/ProxmoxVE/main/ct/" >&2; exit 3; }
    echo "script-sha=$(sha256sum "$work/$app.sh" | cut -c1-12)"
    helper_unit=wilco-helper-$ctid.service
    journalctl -f -n 0 -o cat -u "$helper_unit" &
    follow=$!
    status=0
    since=$(date +%s)
    systemctl reset-failed "$helper_unit" >/dev/null 2>&1 || true
    systemd-run --unit="$helper_unit" --wait --quiet --property=RuntimeMaxSec="${minutes}min" --setenv=TERM=dumb --setenv=mode=generated \
      --setenv=PHS_SILENT=1 \
      --setenv=var_ctid="$ctid" --setenv=var_hostname="$host" --setenv=var_cpu="$cpu" --setenv=var_ram="$ram" --setenv=var_disk="$disk" \
      --setenv=var_unprivileged=1 --setenv=var_brg="$bridge" --setenv=var_net="$net" --setenv=var_gateway="$gw" \
      --setenv=CONTAINER_STORAGE="$store" --setenv=TEMPLATE_STORAGE="$tstore" --setenv=var_container_storage="$store" \
      --setenv=var_template_storage="$tstore" bash "$work/$app.sh" || status=$?
    sleep 1
    kill "$follow" 2>/dev/null || true
    # Code 0 proves nothing: a question that nobody answers and a script withdrawn by its authors end with it, and a number still held by a
    # volume is replaced by the next one. Only the container of this number does.
    made=
    [ ! -e "/etc/pve/lxc/$ctid.conf" ] || made=1
    if [ "$status" -ne 0 ] || [ -z "$made" ]; then
      why=$(journalctl -q -o cat --since "@$since" "_SYSTEMD_UNIT=$helper_unit" 2>/dev/null | helper_why)
      if [ "$status" -ne 0 ]; then
        echo "script $app en échec (code $status) : ${why:-sans message}${made:+ ; le conteneur $ctid est resté sur $node}" >&2
      else
        status=3
        echo "script $app terminé sans créer le conteneur $ctid : ${why:-sans message}" >&2
      fi
      echo "journal complet : journalctl -u $helper_unit" >&2
      exit "$status"
    fi
    echo "helper=$ctid" ;;
  # "host-backup": copies kept (1 to 999), group id, namespace, repository; then the surplus copies are pruned (a
  # failed prune does not fail the backup: "prune=failed"). Copies already put in /root/restauration-* do not
  # go back into root.pxar.
  host-backup) case "$arg" in *,*,*,*) ;; *) refuse ;; esac
    keep=${arg%%,*}
    rest=${arg#*,}
    case "$keep" in ''|*[!0-9]*|0*) refuse ;; esac
    [ ${#keep} -le 3 ] || refuse
    host_id "${rest%%,*}"
    rest=${rest#*,}
    pbs_repo "${rest%%,*}" "${rest#*,}"
    set -- pve-cluster.pxar:/var/lib/pve-cluster etc.pxar:/etc root.pxar:/root
    if [ -d /var/spool/cron ]; then set -- "$@" cron.pxar:/var/spool/cron; fi
    proxmox-backup-client backup "$@" --exclude '/restauration-*' --backup-type host --backup-id "$id" ${ns:+--ns} ${ns:+"$ns"}
    if proxmox-backup-client prune "host/$id" --keep-last "$keep" ${ns:+--ns} ${ns:+"$ns"} >/dev/null; then echo "prune=done"; else echo "prune=failed"; fi
    echo "host-backup=done" ;;
  # "host-restore": snapshot time, parts (network, ssh, etc, cluster, root, cron, joined with +), "jj-mm-hhmm"
  # of the folder, group id, namespace, repository. Put aside in /root/restauration-jj-mm-hhmm (refused if it exists, removed if the
  # restore fails), never over existing files.
  host-restore) case "$arg" in *,*,*,*,*,*) ;; *) refuse ;; esac
    snap=${arg%%,*}
    rest=${arg#*,}
    parts=${rest%%,*}
    rest=${rest#*,}
    day=${rest%%,*}
    rest=${rest#*,}
    case "$snap" in ''|*[!0-9]*|0*) refuse ;; esac
    [ ${#snap} -le 11 ] || refuse
    case "$parts" in ''|*[!a-z+]*|+*|*+|*++*) refuse ;; esac
    printf '%s' "$day" | grep -Eq '^[0-3][0-9]-[01][0-9]-[0-2][0-9][0-5][0-9]$' || refuse
    host_id "${rest%%,*}"
    rest=${rest#*,}
    IFS=+
    set -- $parts
    unset IFS
    for part in "$@"; do
      case "$part" in network|ssh|etc|cluster|root|cron) ;; *) refuse ;; esac
    done
    pbs_repo "${rest%%,*}" "${rest#*,}"
    dest=/root/restauration-$day
    [ ! -e "$dest" ] || { echo "$dest existe déjà sur $node : rien n'est remplacé" >&2; exit 3; }
    when=$(date -u -d "@$snap" +%Y-%m-%dT%H:%M:%SZ)
    work=$dest/.archives
    # Failure on the way (missing copy, unreachable PBS): nothing is left, a new restore does not run into "existe déjà".
    trap 'rm -rf "$dest"' EXIT
    mkdir -p "$work"
    chmod 700 "$dest"
    for part in "$@"; do
      case "$part" in
        network) host_archive etc
          for file in network hosts hostname resolv.conf; do host_keep etc /etc "$file"; done ;;
        ssh) host_archive etc; host_archive root
          host_keep etc /etc ssh
          host_keep root /root .ssh ;;
        etc) host_archive etc; host_keep_all etc /etc ;;
        cluster) host_archive pve-cluster; host_keep_all pve-cluster /var/lib/pve-cluster ;;
        root) host_archive root; host_keep_all root /root ;;
        cron) host_archive etc
          host_keep etc /etc crontab
          host_keep etc /etc cron.d
          if host_archive cron 2>/dev/null; then host_keep_all cron /var/spool/cron; else echo "cron.pxar absent de la copie"; fi ;;
      esac
    done
    rm -rf "$work"
    trap - EXIT
    echo "restored=$dest" ;;
  # "host-facts ip,ip…[/ip,ip…]" (read): the host as seen by itself, time first, then what its API says (pvesh,
  # JSON), the subscription (its status only), NTP, the Prometheus exporter, the response time of the first addresses (ping) and the PBS
  # servers reachable (port 8007) among the second ones (IPv4 or names).
  host-facts) pings=${arg%%/*}
    tcps=
    case "$arg" in */*) tcps=${arg#*/} ;; esac
    [ -z "$pings" ] || each ipv4 "$pings"
    [ -z "$tcps" ] || each pbs_host "$tcps"
    echo "clock=$(date +%s)"
    for what in versions:apt/versions repositories:apt/repositories time:time dns:dns network:network; do
      printf '%s=' "${what%%:*}"
      pvesh get "/nodes/$node/${what#*:}" --output-format json 2>/dev/null | tr -d '\n'
      echo
    done
    echo "subscription=$(pvesh get "/nodes/$node/subscription" --output-format json 2>/dev/null | python3 -c 'import json, sys; print(json.load(sys.stdin).get("status", ""))' 2>/dev/null || true)"
    if chronyc -n tracking 2>/dev/null | grep -Eq '^Leap status +: Normal'; then echo ntp=1; else echo ntp=0; fi
    set +f
    servers=$(grep -hE '^(server|pool) ' /etc/chrony/chrony.conf /etc/chrony/sources.d/*.sources 2>/dev/null | awk '{print $2}' | paste -sd, - || true)
    set -f
    echo "ntp-servers=$servers"
    if exporter_installed; then echo exporter=1; else echo exporter=0; fi
    for ip in $(printf '%s' "$pings" | tr ',' ' '); do
      ms=$(ping -c 2 -i 0.2 -W 1 -q "$ip" 2>/dev/null | sed -n 's#^rtt [^=]*= [0-9.]*/\([0-9.]*\)/.*#\1#p' || true)
      echo "ping=$ip:${ms:--}"
    done
    for ip in $(printf '%s' "$tcps" | tr ',' ' '); do
      if python3 -c 'import socket, sys; s = socket.socket(); s.settimeout(2); sys.exit(s.connect_ex((sys.argv[1], 8007)))' "$ip" 2>/dev/null; then echo "tcp=$ip:1"; else echo "tcp=$ip:0"; fi
    done ;;
  # "ntp timezone,server[,server…]": timezone (_: unchanged) and chrony NTP servers as on the other
  # hosts (the original "pool" lines commented out), chrony restarted, the time set in one step.
  ntp) case "$arg" in *,*) ;; *) refuse ;; esac
    tz=${arg%%,*}
    servers=${arg#*,}
    if [ "$tz" != _ ]; then
      printf '%s' "$tz" | grep -Eq '^[A-Za-z][A-Za-z0-9_+-]*(/[A-Za-z0-9_+-]+){0,2}$' || refuse
      [ -e "/usr/share/zoneinfo/$tz" ] || { echo "fuseau $tz inconnu sur $node" >&2; exit 3; }
    fi
    each host_name "$servers"
    [ "$tz" = _ ] || timedatectl set-timezone "$tz"
    mkdir -p /etc/chrony/sources.d
    : > /etc/chrony/sources.d/wilco.sources
    for server in $(printf '%s' "$servers" | tr ',' ' '); do echo "server $server iburst" >> /etc/chrony/sources.d/wilco.sources; done
    sed -i 's/^pool /#wilco pool /' /etc/chrony/chrony.conf
    systemctl enable --quiet chrony
    systemctl restart chrony
    chronyc -a makestep >/dev/null 2>&1 || true
    echo "ntp=set" ;;
  # "repos repo[,repo…]": standard Proxmox repositories as on the other hosts (pvesh): those are added or
  # enabled, the other active standard repositories disabled (never deleted).
  repos) each repo_handle "$arg"
    for handle in $(printf '%s' "$arg" | tr ',' ' '); do
      status=$(pvesh get "/nodes/$node/apt/repositories" --output-format json | python3 -c 'import json, sys; print(next((str(r.get("status", "")) for r in json.load(sys.stdin)["standard-repos"] if r["handle"] == sys.argv[1]), "unknown"))' "$handle")
      case "$status" in
        1) ;;
        unknown) echo "dépôt $handle inconnu sur $node" >&2; exit 3 ;;
        *) pvesh set "/nodes/$node/apt/repositories" --handle "$handle" >/dev/null ;;
      esac
    done
    pvesh get "/nodes/$node/apt/repositories" --output-format json | python3 -c 'import json, sys
wanted = set(sys.argv[1].split(","))
kinds = {"pve-enterprise": "enterprise", "pve-no-subscription": "no-subscription", "pvetest": "test", "pve-test": "test"}
def handle(repo):
    components = repo.get("Components") or []
    for uri in repo.get("URIs") or []:
        if "/ceph-" in uri:
            release = uri.rstrip("/").split("/ceph-")[-1].split("/")[0]
            kind = components[0] if components else ""
            return "ceph-%s-%s" % (release, kind) if kind in ("enterprise", "no-subscription", "test") else ""
    return next((kinds[c] for c in components if c in kinds), "")
for f in json.load(sys.stdin)["files"]:
    for index, repo in enumerate(f["repositories"]):
        if repo.get("Enabled") and handle(repo) and handle(repo) not in wanted:
            print(f["path"], index)' "$arg" | while read -r path index; do
      pvesh create "/nodes/$node/apt/repositories" --path "$path" --index "$index" --enabled 0 >/dev/null
    done
    echo "repos=set" ;;
  # "dns domain,server[,server[,server]]": search domain and DNS servers (IPv4) as on the other hosts.
  dns) case "$arg" in *,*) ;; *) refuse ;; esac
    search=${arg%%,*}
    servers=${arg#*,}
    host_name "$search" || refuse
    each ipv4 "$servers"
    set -- --search "$search"
    i=0
    for server in $(printf '%s' "$servers" | tr ',' ' '); do
      i=$((i + 1))
      [ "$i" -le 3 ] || refuse
      set -- "$@" "--dns$i" "$server"
    done
    pvesh set "/nodes/$node/dns" "$@" >/dev/null
    echo "dns=set" ;;
  # "nic-names old:new[,…]": cards renamed as on the other hosts (systemd .link file by
  # MAC address, like pve-network-interface-pinning), /etc/network/interfaces updated (copy kept), then reboot in 5 s.
  nic-names) each nic_pair "$arg"
    one_change net réseau
    net_free # The return would bring back the old names
    [ ! -e "$net_conf.new" ] || { echo "modifications réseau en attente sur $node (interfaces.new) : à appliquer ou annuler d'abord" >&2; exit 3; }
    pairs=$(printf '%s' "$arg" | tr ',' ' ')
    for pair in $pairs; do
      [ -e "$root/sys/class/net/${pair%%:*}/address" ] || { echo "carte ${pair%%:*} introuvable sur $node" >&2; exit 3; }
    done
    for pair in $pairs; do
      new=${pair#*:}
      if [ -e "$root/sys/class/net/$new" ] && ! printf ' %s' "$pairs" | grep -q " $new:"; then echo "$new existe déjà sur $node" >&2; exit 3; fi
    done
    # Own address of the card: that of a bond card is its permanent address ("address" holds the MAC of the bond).
    nn_mac() { if [ -r "$root/sys/class/net/$1/bonding_slave/perm_hwaddr" ]; then cat "$root/sys/class/net/$1/bonding_slave/perm_hwaddr"; else cat "$root/sys/class/net/$1/address"; fi | tr 'A-F' 'a-f'; }
    nn_seen=
    for pair in $pairs; do
      nn_m=$(nn_mac "${pair%%:*}")
      case " $nn_seen " in *" $nn_m "*) echo "${pair%%:*}: same MAC address $nn_m as another card on $node" >&2; exit 3 ;; esac
      nn_seen="$nn_seen $nn_m"
    done
    # The first .link file that matches a card names it, in the order of the file names, whatever their folder: one that is alone for this card
    # (50-pmx-… of Proxmox, an older name) goes aside; another one that wins, or that nothing here can judge, refuses.
    nn_aside=$(for pair in $pairs; do echo "$(nn_mac "${pair%%:*}") $pair"; done | python3 -c 'import glob, os, re, sys
root = sys.argv[1] or "/"
def refuse(text): sys.exit(text + " (" + os.uname().nodename + ")")
places = [os.path.join(root, place, "systemd/network") for place in ("etc", "run", "usr/local/lib", "usr/lib")]
def dropin(name): return any(os.path.isdir(os.path.join(folder, name + ".d")) for folder in places)
def hexa(text): return re.sub("[:.-]", "", text).lower()
wanted = [line.split() for line in sys.stdin]
links = {"50-wilco-%s.link" % pair.split(":")[1]: (None, {"MACAddress": mac}, pair.split(":")[1]) for mac, pair in wanted}
for name in links:
    if dropin(name): refuse(name + ".d: changes the file of wilco")
for folder in places:
    for name in sorted(os.listdir(folder)) if os.path.isdir(folder) else []:
        path = os.path.join(folder, name)
        if not name.endswith(".link") or name in links and not (links[name][0] is None and folder in places[:2]): continue
        if name in links: refuse(path + ": hides the file of wilco")
        section, match, given = "", {}, None
        for line in open(path, errors="replace"):
            line = line.strip()
            if line[:1] == "[": section = line
            elif "=" in line and line[0] not in "#;":
                key, value = (part.strip() for part in line.split("=", 1))
                if section == "[Match]": match[key] = (match.get(key, "") + " " + value).strip() if value else ""
                elif section == "[Link]" and key == "Name": given = value
                elif section == "[Link]": match["[Link] " + key] = value
        if dropin(name): match["drop-in"] = "?"
        links[name] = (path, match, given)
present = {hexa(open(card).read().strip()) for card in glob.glob(os.path.join(root, "sys/class/net/*/address"))} - {hexa(mac) for mac, pair in wanted}
for path, match, given in links.values():
    if path and given in [pair.split(":")[1] for mac, pair in wanted] and present & set(map(hexa, match.get("MACAddress", "").split())):
        refuse(path + ": gives " + given + " to another card")
for mac, pair in wanted:
    for name in sorted(links):
        path, match, given = links[name]
        macs = [hexa(m) for key in ("MACAddress", "PermanentMACAddress") for m in match.get(key, "").split()]
        # A drop-in may change what the file matches: it is not judged, so never passed over.
        if "drop-in" not in match and (not any(match.values()) or macs and hexa(mac) not in macs or match.get("Type", "ether") != "ether"): continue
        if path is None: break
        if set(match) - {"Type"} in ({"MACAddress"}, {"PermanentMACAddress"}) and len(macs) == 1 and not re.search(r"\s", path) \
                and path.startswith((os.path.join(root, "etc/"), os.path.join(root, "usr/local/"))): print(path)
        else: refuse(path + ": would name " + pair.split(":")[0] + " before wilco")
    else: refuse(pair + ": no name after the restart")' "$root") || exit 3
    # Everything is ready before the first file changes; a failure puts back what was there, and the node does not start again. Cut at any point,
    # the next start ends the job: "names.py", before the network, makes the file cite the names that the cards then have.
    nn_links=$root/usr/local/lib/systemd/network
    rm -rf "${nn_new:?}"
    mkdir -p "$nn_links" "$nn_new/before"
    cp -p "$net_conf" "$net_conf.wilco-names"
    cp "$net_conf" "$nn_new/before/interfaces"
    cat "$root/proc/sys/kernel/random/boot_id" > "$nn_new/boot" 2>/dev/null || true
    for pair in $pairs; do
      nn_link=50-wilco-${pair#*:}.link
      echo "$(nn_mac "${pair%%:*}") ${pair%%:*} ${pair#*:}" >> "$nn_new/cards"
      printf '[Match]\nMACAddress=%s\nType=ether\n\n[Link]\nName=%s\n' "$(nn_mac "${pair%%:*}")" "${pair#*:}" > "$nn_new/$nn_link"
      [ ! -e "$nn_links/$nn_link" ] || cp -p "$nn_links/$nn_link" "$nn_new/before/$nn_link"
    done
    cat > "$nn_new/names.py" <<'PYTHON'
import glob, os, re, shutil, sys
conf, net, here = sys.argv[1:4]
cards = [line.split() for line in open(here + "/cards")]
before = open(here + "/before/interfaces").read()
def cite(names): return re.sub(r"\b(" + "|".join(re.escape(old) for mac, old, new in cards) + r")\b", lambda m: names[m[1]], before)
after = cite({old: new for mac, old, new in cards})
if len(sys.argv) > 4:
    sys.stdout.write(after)
    sys.exit()
have = {}
for card in sorted(glob.glob(net + "/*"), key=lambda card: os.path.exists(card + "/device")):
    if os.path.exists(card + "/address"): have[open(card + "/address").read().strip().lower()] = os.path.basename(card)
now, want = open(conf).read(), cite({old: have.get(mac, new) for mac, old, new in cards})
if now in (before, after) and now != want:
    part = os.path.dirname(conf) + "/.wilco-part"
    shutil.copy(conf, part)
    with open(part, "w") as out:
        out.write(want)
        out.flush()
        os.fsync(out.fileno())
    os.replace(part, conf)
    os.sync()
PYTHON
    python3 "$nn_new/names.py" "$net_conf" "$root/sys/class/net" "$nn_new" new > "$nn_new/interfaces"
    nn_done() {
      find "$nn_new" -type f -exec sync {} + && sync "$nn_new" "$kept" && nn_boot_unit | unit_on "$nn_unit" networking.service || return 1
      for pair in $pairs; do cp "$nn_new/50-wilco-${pair#*:}.link" "$nn_links/50-wilco-${pair#*:}.link.part" || return 1; done
      sync "$nn_links"
      for nn_f in $nn_aside; do mv -f "$nn_f" "$nn_f.wilco-names" || return 1; done
      for pair in $pairs; do mv -f "$nn_links/50-wilco-${pair#*:}.link.part" "$nn_links/50-wilco-${pair#*:}.link" || return 1; done
      sync "$nn_links" && net_put "$nn_new/interfaces" "$net_conf" \
        && { ! command -v update-initramfs >/dev/null || update-initramfs -u -k all >/dev/null 2>&1; }
    }
    if ! nn_done; then
      for nn_f in $nn_aside; do [ -e "$nn_f" ] || mv -f "$nn_f.wilco-names" "$nn_f"; done
      for pair in $pairs; do
        nn_link=50-wilco-${pair#*:}.link
        rm -f "${nn_links:?}/${nn_link:?}.part"
        if [ -e "$nn_new/before/$nn_link" ]; then cp -p "$nn_new/before/$nn_link" "$nn_links/"; else rm -f "${nn_links:?}/${nn_link:?}"; fi
      done
      cmp -s "$net_conf.wilco-names" "$net_conf" || net_put "$net_conf.wilco-names" "$net_conf"
      update-initramfs -u -k all >/dev/null 2>&1 || true
      nn_forget
      echo "cartes pas renommées sur $node (disque plein ou initramfs) : anciens noms remis, pas de redémarrage" >&2; exit 5
    fi
    systemd-run --quiet --on-active=5 --unit=wilco-reboot /bin/systemctl reboot # Before any line: the connection may be cut
    for nn_f in $nn_aside; do echo "aside=$nn_f.wilco-names"; done
    echo "renamed=$arg"
    echo "reboot=5" ;;
  # "net-apply seconds": plan read from standard input, one line per interface (net_line), written by pvesh
  # (interfaces.new, removed if a line is rejected) then applied in a systemd unit (the connection may drop, the apply runs
  # to the end); the old configuration comes back on its own after the given seconds (wilco-net-revert timer), unless "net-keep".
  net-apply) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
    [ "$arg" -ge 30 ] && [ "$arg" -le 900 ] || refuse
    one_change net réseau
    net_free
    [ ! -e "$net_conf.new" ] || { echo "modifications réseau en attente sur $node (interfaces.new) : à appliquer ou annuler d'abord" >&2; exit 3; }
    trap 'pvesh delete "/nodes/$node/network" >/dev/null 2>&1 || true' EXIT
    lines=0
    while IFS= read -r line; do
      [ -n "$line" ] || continue
      lines=$((lines + 1))
      [ "$lines" -le 32 ] || refuse
      net_line $line
    done
    [ -z "$line" ] || refuse # Cut on its way: the last line does not end
    [ "$lines" -gt 0 ] && [ -e "$net_conf.new" ] || { echo "rien à changer sur $node" >&2; exit 3; }
    net_hold "$arg"
    : > "$kept/net-apply"
    systemctl reset-failed wilco-net-apply.service >/dev/null 2>&1 || true
    trap - EXIT
    exec 9>&- # The way back never waits for a reload that does not end
    systemd-run --quiet --unit=wilco-net-apply --service-type=oneshot /usr/bin/pvesh set "/nodes/$node/network"
    echo "applied=$lines"
    echo "revert=$arg" ;;
  # "net-keep": the applied network is kept; the copy goes first, in one renaming (the timer may fire now), and nothing stays on the node. On the
  # disk before the answer: a power cut right after must not bring the copy back. Refused once the old file is back in place, and for a change of
  # "net-apply" as long as it is not applied, or if that failed. (After "net-guard", wilco asks for it too when it could apply nothing.)
  net-keep) no_arg
    one_change net réseau
    if [ -e "$kept/net-apply" ] && [ -e "$net_saved" ]; then
      case "$(systemctl show --property=ActiveState --value wilco-net-apply.service 2>/dev/null || true)" in
        ''|inactive) if cmp -s "$net_conf" "$net_saved"; then echo "nouveau réseau pas encore appliqué sur $node" >&2; exit 3; fi ;;
        failed) echo "nouveau réseau mal appliqué sur $node : l'ancien va revenir" >&2; exit 3 ;;
        *) echo "nouveau réseau en cours d'application sur $node" >&2; exit 3 ;;
      esac
    fi
    sync "$net_conf" 2>/dev/null || true
    mv "$net_saved" "$net_saved.part" 2>/dev/null || { [ -e "$net_copy" ] && ! cmp -s "$net_conf" "$net_copy"; } \
      || { echo "aucun réseau en attente sur $node" >&2; exit 3; }
    systemctl stop "$net_timer" >/dev/null 2>&1 || true
    net_forget
    sync "$net_dir" "$units" 2>/dev/null || true
    echo "kept=1" ;;
  # "net-revert": the old configuration comes back right away; also what its units run (net_return). Said done only once the node runs it: not yet
  # after 30 s, code 6, and "facts" says what follows.
  net-revert) no_arg
    if [ -n "${WILCO_MAINT_BACK:-}" ]; then net_return "$WILCO_MAINT_BACK"; exit 0; fi
    [ -e "$net_saved" ] || [ -e "$net_copy" ] || { echo "aucun réseau en attente sur $node" >&2; exit 3; }
    if ! net_running; then
      systemctl reset-failed wilco-net-back.service >/dev/null 2>&1 || true
      net_run wilco-net-back asked
    fi
    tries=15
    while { [ -e "$net_saved" ] || [ -e "$net_copy" ]; } && net_running && [ "$tries" -gt 0 ]; do sleep 2; tries=$((tries - 1)); done
    if [ -e "$net_saved" ] || [ -e "$net_copy" ]; then
      echo "ancien fichier réseau remis sur $node, mais pas encore en service" >&2; exit 6
    fi
    echo "reverted=1" ;;
  # "net-guard seconds": before wilco applies the pending changes (interfaces.new) through the API,
  # the old configuration is kept and comes back on its own after the given seconds (wilco-net-revert timer), unless "net-keep";
  # or if the node starts again before (net_hold); "net-revert" restores it right away. Nothing is applied here.
  net-guard) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
    [ "$arg" -ge 30 ] && [ "$arg" -le 900 ] || refuse
    one_change net réseau
    net_free
    [ -e "$net_conf.new" ] || { echo "aucun changement réseau en attente sur $node" >&2; exit 3; }
    net_hold "$arg"
    echo "guard=$arg" ;;
  # "fw-guard seconds": before wilco changes the firewall through the API, cluster.fw and the node's host.fw
  # are copied outside /etc/pve and a timer (wilco-fw-revert) starts the unit that runs this script again as "fw-revert" after the given
  # seconds, unless "fw-keep". Nothing is written to /etc/pve here. Copies still there: "held=<since> waiting|retry|newer", then refused.
  fw-guard) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
    [ "$arg" -ge 30 ] && [ "$arg" -le 900 ] || refuse
    one_change fw pare-feu
    # "arming": the command that made these copies was cut before it answered, so wilco changed nothing: there is nothing to put back.
    if [ -e "$fw_saved" ] && [ ! -e "$fw_saved/arming" ]; then
      echo "held=$(stat -c %Z "$fw_saved") $(fw_why)"
      echo "ancien pare-feu encore garde sur $node" >&2; exit 3
    fi
    [ -e "$pve/.members" ] && [ -d "$pve/nodes/$node" ] || { echo "/etc/pve absent sur $node" >&2; exit 3; }
    systemctl stop "$fw_timer" >/dev/null 2>&1 || true
    systemctl reset-failed "$fw_timer" wilco-fw-revert.service "$fw_unit" >/dev/null 2>&1 || true
    fw_forget
    { mkdir -p "$fw_saved.new" && fw_keep_copy cluster.fw "$pve/firewall/cluster.fw" && fw_keep_copy host.fw "$pve/nodes/$node/host.fw" \
        && touch -d "@$(($(date +%s) + arg))" "$fw_saved.new/until" && : > "$fw_saved.new/arming" && find "$fw_saved.new" -type f -exec sync {} + \
        && fw_back_unit | unit_on "$fw_unit" multi-user.target && systemctl daemon-reload \
        && mv "$fw_saved.new" "$fw_saved" && sync "$kept" \
        && systemd-run --quiet --unit=wilco-fw-revert --on-active="${arg}s" --timer-property=AccuracySec=1s /bin/sh -c "touch $fw_saved/due; exec systemctl start --no-block $fw_unit" \
        && rm -f "${fw_saved:?}/arming" && sync "$fw_saved"; } \
      || { fw_forget; echo "retour automatique du pare-feu impossible a poser sur $node" >&2; exit 3; }
    echo "boot=1"
    echo "guard=$arg" ;;
  # "fw-keep": the firewall change is kept (timer and unit stopped, copies deleted); also what drops copies left by an old change.
  fw-keep) no_arg
    one_change fw pare-feu
    [ -e "$fw_saved" ] || { echo "aucun pare-feu en attente sur $node" >&2; exit 3; }
    fw_forget
    systemctl stop "$fw_timer" "$fw_unit" >/dev/null 2>&1 || true
    echo "kept=1" ;;
  # "fw-revert": the kept firewall comes back right away (by wilco, or by the timer); a file already restored by
  # another node (cluster.fw is shared) is not rewritten. /etc/pve read-only (quorum lost) or not there yet: copies kept, code 5, the unit
  # tries again. Newer rules are never covered: copies kept, code 4 (the unit ends there), a person decides at the next change.
  fw-revert) no_arg
    one_change fw pare-feu
    if [ ! -e "$fw_saved" ]; then
      [ -z "${WILCO_MAINT_BACK:-}" ] || exit 0
      echo "aucun pare-feu en attente sur $node" >&2; exit 3
    fi
    if [ -e "$fw_saved/arming" ]; then
      fw_forget
      systemctl stop "$fw_timer" >/dev/null 2>&1 || true
      echo "reverted=1"; exit 0
    fi
    if [ -e "$pve/.members" ] && fw_late; then
      : > "$fw_saved/cluster.fw.left"; rm -f "$fw_saved/cluster.fw" "$fw_saved/cluster.fw.absent"
      logger -t wilco-maint "pare-feu : $node redémarre longtemps après le délai, cluster.fw laissé aux autres nœuds" 2>/dev/null || true
    fi
    if [ -e "$pve/.members" ] && fw_newer; then
      logger -t wilco-maint "pare-feu : regles plus recentes sur $node, ancien pare-feu pas remis (copies dans $fw_saved)" 2>/dev/null || true
      [ -z "${WILCO_MAINT_BACK:-}" ] || exit 0
      echo "regles plus recentes sur $node : ancien pare-feu pas remis" >&2; exit 4
    fi
    # Each file apart: one that cannot come back does not keep the other.
    fr=5
    if [ -e "$pve/.members" ]; then fr=0; fw_put cluster.fw "$pve/firewall/cluster.fw" || fr=5; fw_put host.fw "$pve/nodes/$node/host.fw" || fr=5; fi
    if [ "$fr" = 0 ]; then
      fw_forget
      systemctl stop "$fw_timer" >/dev/null 2>&1 || true
      echo "reverted=1"
    elif [ -e "$pve/.members" ] && fw_lost; then
      logger -t wilco-maint "pare-feu : une copie a disparu sur $node, le reste est remis" 2>/dev/null || true
      [ -z "${WILCO_MAINT_BACK:-}" ] || exit 0
      echo "une copie de l'ancien pare-feu a disparu sur $node ; le reste est remis" >&2; exit 5
    else
      logger -t wilco-maint "pare-feu : retour impossible sur $node (copies dans $fw_saved)" 2>/dev/null || true
      echo "retour du pare-feu impossible sur $node (/etc/pve en lecture seule ?) : copies gardees dans $fw_saved" >&2; exit 5
    fi ;;
  # "iperf-server": iperf3 installed if missing, server started for a single test (port 5201, stopped after 60 s).
  # "nic-pin card:name": name of the physical card pinned with the Proxmox tool (PVE 9, pve-network-interface-pinning:
  # .link file by MAC address, /etc/network/interfaces and SDN updated), effective at the next reboot, done by the node
  # maintenance (never here). A single card, a single argument; standard input closed: a question from the tool fails instead of waiting.
  # First backs up what the tool touches (/etc/network/interfaces, SDN, list of the .link files, MAC address) into a dated folder, read back by
  # "nic-pin-verify" and restored by "nic-pin-undo"; an older backup is never reused (pointer removed first).
  # A single .link already gives the target name to a MAC address absent from the node (stale pinning, e.g. installer of a cloned
  # node): the tool would refuse; this file (kept in the backup) receives the card's MAC address, then the card is renamed in
  # /etc/network/interfaces and the SDN as the tool does (whole word: iface, auto, bridge-ports, VLAN card.N), otherwise rejected.
  # /etc/network/interfaces.d (including "sdn", generated by the SDN with card.N hardcoded) backed up then renamed the same way (both
  # cases), otherwise rejected; active links held by the card (VLANs, SDN bridges) recorded in the backup, read again after the node is back.
  nic-pin) nic_pair "$arg" || refuse; [ "${SSH_ORIGINAL_COMMAND:-}" = "nic-pin $arg" ] || refuse
    one_change net réseau
    net_free # The return would bring back the old names
    command -v pve-network-interface-pinning >/dev/null 2>&1 || { echo "pve-network-interface-pinning absent sur $node (PVE 8)" >&2; exit 4; }
    from=${arg%%:*}
    to=${arg#*:}
    rm -f "$nic_saved/last-$from-$to"
    [ -e "/sys/class/net/$from/address" ] || { echo "carte $from introuvable sur $node" >&2; exit 3; }
    if [ -e "/sys/class/net/$to" ]; then echo "$to existe déjà sur $node" >&2; exit 3; fi
    stale=
    for f in $(nic_links); do if grep -qx "Name=$to" "$f"; then stale="$stale $f"; fi; done
    set -- $stale
    if [ $# -eq 1 ] && [ "$(grep -c '^MACAddress=' "$1")" -eq 1 ] && ! mac_present "$(sed -n 's/^MACAddress=//p' "$1")"; then stale=$1; else stale=; fi
    saved="$nic_saved/$(date +%Y%m%d-%H%M%S)-$from-$to"
    mkdir -p "$saved/sdn" "$saved/ifd"
    cp -p /etc/network/interfaces "$saved/interfaces"
    if [ -r "/sys/class/net/$from/bonding_slave/perm_hwaddr" ]; then cat "/sys/class/net/$from/bonding_slave/perm_hwaddr" > "$saved/mac"
    else cat "/sys/class/net/$from/address" > "$saved/mac"; fi
    nic_links > "$saved/links"
    if [ -d /etc/pve/sdn ]; then find /etc/pve/sdn -maxdepth 1 -name '*.cfg' -exec cp -p {} "$saved/sdn/" \; ; fi
    for f in $(find /etc/network/interfaces.d -maxdepth 1 -type f 2>/dev/null); do cp -p "$f" "$saved/ifd/"; done
    nic_watch "$from" > "$saved/vlans"
    # What waits for the next start, before the tool adds its own (Proxmox moves these files then): put back by "nic-pin-undo".
    for t in "$net_conf.new" "$pve/nodes/$node/host.fw.new"; do
      if [ -e "$t" ]; then cp "$t" "$saved/pending-${t##*/}"; else : > "$saved/pending-${t##*/}.absent"; fi
    done
    printf '%s\n' "$saved" > "$nic_saved/last-$from-$to"
    echo "backup=$saved"
    if [ -n "$stale" ]; then
      mac=$(tr 'A-F' 'a-f' < "$saved/mac")
      printf '%s' "$mac" | grep -Eqx '[0-9a-f]{2}(:[0-9a-f]{2}){5}' || { echo "adresse MAC de $from illisible sur $node" >&2; exit 5; }
      grep -qw "$from" /etc/network/interfaces || { echo "/etc/network/interfaces ne cite pas $from sur $node" >&2; exit 5; }
      cp -p "$stale" "$saved/link-orig"
      printf '%s\n' "$stale" > "$saved/link-path"
      echo "stale=$stale"
      sed "s/^MACAddress=.*/MACAddress=$mac/" "$saved/link-orig" > "$stale"
      nic_rename "$from" "$to" "$saved/interfaces" > "$saved/interfaces.new"
      net_put "$saved/interfaces.new" "$net_conf"
      # Left by the tool for another card: it takes the place of the file at the next start.
      if [ -e "$net_conf.new" ]; then nic_rename "$from" "$to" "$net_conf.new" > "$saved/new.renamed"; net_put "$saved/new.renamed" "$net_conf.new"; fi
      for f in $(find /etc/pve/sdn -maxdepth 1 -name '*.cfg' 2>/dev/null); do
        if grep -qw "$from" "$f"; then nic_rename "$from" "$to" "$f" > "$saved/sdn.new"; cat "$saved/sdn.new" > "$f"; echo "file=$f"; fi
      done
      if grep -qw "$from" /etc/network/interfaces; then echo "/etc/network/interfaces cite encore $from sur $node" >&2; exit 5; fi
    else
      timeout 120 pve-network-interface-pinning generate --interface "$from" --target-name "$to" </dev/null >&2
    fi
    for f in $(find "$saved/ifd" -maxdepth 1 -type f 2>/dev/null); do
      t="/etc/network/interfaces.d/${f##*/}"
      if grep -qw "$from" "$t"; then nic_rename "$from" "$to" "$t" > "$saved/ifd.new"; net_put "$saved/ifd.new" "$t"; echo "file=$t"; fi
    done
    if find /etc/network/interfaces.d -maxdepth 1 -type f -exec grep -lw "$from" {} + 2>/dev/null | grep -q .; then echo "/etc/network/interfaces.d cite encore $from sur $node" >&2; exit 5; fi
    files=$(find /usr/local/lib/systemd/network /etc/systemd/network -maxdepth 1 -name '*.link' -exec grep -lx "Name=$to" {} + 2>/dev/null || true)
    [ -n "$files" ] || { echo "aucun fichier .link ne porte $to sur $node" >&2; exit 5; }
    for f in $files; do echo "file=$f"; done
    if grep -qw "$to" /etc/network/interfaces; then echo "file=/etc/network/interfaces"; fi
    echo "pinned=$from:$to" ;;
  # "nic-pin-verify card:name" (read-only): check before reboot, judged by wilco: saved MAC address,
  # .link files that carry the target name (created or already there, their MAC), name already active, lines of /etc/network/interfaces and
  # the SDN changed since the backup, lines that still mention the card. A stale .link fixed by "nic-pin" is "fixed", its lines
  # changed since the backup read back (linkold=, linknew=). Changed lines of /etc/network/interfaces.d (ifdold=, ifdnew=,
  # ifdgone= vanished file, ifdleft= lines that still mention the card) and each link recorded at backup time under its new name
  # ("vlan=name expected-bridge state bridge", state "absent" if it does not exist): before the reboot, on the old name; read again once back.
  nic-pin-verify) nic_pair "$arg" || refuse; [ "${SSH_ORIGINAL_COMMAND:-}" = "nic-pin-verify $arg" ] || refuse
    from=${arg%%:*}
    to=${arg#*:}
    saved=$(cat "$nic_saved/last-$from-$to" 2>/dev/null || true)
    if [ -z "$saved" ] || [ ! -f "$saved/interfaces" ]; then echo "aucune sauvegarde de l'épinglage $from:$to sur $node" >&2; exit 3; fi
    echo "backup=$saved"
    echo "mac=$(cat "$saved/mac")"
    for f in $(nic_links); do
      if ! grep -qx "Name=$to" "$f"; then continue; fi
      if ! grep -qxF "$f" "$saved/links"; then state=new
      elif [ -f "$saved/link-orig" ] && [ "$(cat "$saved/link-path" 2>/dev/null)" = "$f" ] && ! cmp -s "$saved/link-orig" "$f"; then state=fixed
      else state=old; fi
      echo "link=$state $(sed -n 's/^MACAddress=//p' "$f" | head -n 1) $f"
      if [ "$state" = fixed ]; then diff "$saved/link-orig" "$f" | sed -n 's/^< /linkold=/p; s/^> /linknew=/p' || true; fi
    done
    if [ -e "/sys/class/net/$to" ]; then echo "taken=1"; fi
    diff "$saved/interfaces" /etc/network/interfaces | sed -n 's/^< /old=/p; s/^> /new=/p' || true
    for f in $(find "$saved/sdn" -maxdepth 1 -name '*.cfg' 2>/dev/null); do
      diff "$f" "/etc/pve/sdn/${f##*/}" 2>/dev/null | sed -n 's/^< /sdnold=/p; s/^> /sdnnew=/p' || true
    done
    for f in $(find "$saved/ifd" -maxdepth 1 -type f 2>/dev/null); do
      t="/etc/network/interfaces.d/${f##*/}"
      if [ -f "$t" ]; then diff "$f" "$t" | sed -n 's/^< /ifdold=/p; s/^> /ifdnew=/p' || true; else echo "ifdgone=$t"; fi
    done
    echo "ifdleft=$(find /etc/network/interfaces.d -maxdepth 1 -type f -exec cat {} + 2>/dev/null | grep -cw "$from" || true)"
    if [ -f "$saved/vlans" ]; then nic_rename "$from" "$to" "$saved/vlans" | while read -r n b; do s=$(nic_state "$n"); echo "vlan=$n $b ${s:-absent} $(nic_master "$n")"; done; fi
    echo "left=$(grep -cw "$from" /etc/network/interfaces || true)" ;;
  # "nic-pin-undo card:name": rollback of a pinning before any reboot: backup restored
  # (/etc/network/interfaces, SDN), .link files created for the target name removed, then read back; the backup pointer is removed.
  # Touches only what changed; a .link that existed before (fixed stale one) is restored as is, never removed;
  # "nothing=" when nothing had changed. /etc/network/interfaces.d restored too; a file that still differs from the
  # backup is named, with the backup path (all of them at once), instead of stopping at the first one.
  nic-pin-undo) nic_pair "$arg" || refuse; [ "${SSH_ORIGINAL_COMMAND:-}" = "nic-pin-undo $arg" ] || refuse
    from=${arg%%:*}
    to=${arg#*:}
    saved=$(cat "$nic_saved/last-$from-$to" 2>/dev/null || true)
    if [ -z "$saved" ] || [ ! -f "$saved/interfaces" ]; then echo "aucune sauvegarde de l'épinglage $from:$to sur $node" >&2; exit 3; fi
    changed=0
    if ! cmp -s "$saved/interfaces" /etc/network/interfaces; then net_put "$saved/interfaces" "$net_conf" || true; echo "restored=/etc/network/interfaces"; changed=1; fi
    for f in $(find "$saved/sdn" -maxdepth 1 -name '*.cfg' 2>/dev/null); do
      if ! cmp -s "$f" "/etc/pve/sdn/${f##*/}"; then cat "$f" > "/etc/pve/sdn/${f##*/}" || true; echo "restored=/etc/pve/sdn/${f##*/}"; changed=1; fi
    done
    for f in $(find "$saved/ifd" -maxdepth 1 -type f 2>/dev/null); do
      t="/etc/network/interfaces.d/${f##*/}"
      if ! cmp -s "$f" "$t"; then net_put "$f" "$t" || true; echo "restored=$t"; changed=1; fi
    done
    for t in "$net_conf.new" "$pve/nodes/$node/host.fw.new"; do
      f=$saved/pending-${t##*/}
      if [ -e "$f.absent" ] && [ -e "$t" ]; then rm -f "${t:?}" || true; echo "restored=$t"; changed=1; fi
      if [ -e "$f" ] && ! cmp -s "$f" "$t"; then { cp "$f" "$t.tmp.$$" && mv -f "$t.tmp.$$" "$t"; } || rm -f "${t:?}.tmp.$$"; echo "restored=$t"; changed=1; fi
    done
    orig=$(cat "$saved/link-path" 2>/dev/null || true)
    if [ -n "$orig" ] && [ -f "$saved/link-orig" ] && ! cmp -s "$saved/link-orig" "$orig"; then cat "$saved/link-orig" > "$orig" || true; echo "restored=$orig"; changed=1; fi
    for f in $(nic_links); do
      if grep -qxF "$f" "$saved/links" || ! grep -qx "Name=$to" "$f"; then continue; fi
      rm -f "$f" || true
      echo "removed=$f"
      changed=1
    done
    left=
    for t in "$net_conf.new" "$pve/nodes/$node/host.fw.new"; do
      f=$saved/pending-${t##*/}
      if [ -e "$f.absent" ] && [ -e "$t" ] || { [ -e "$f" ] && ! cmp -s "$f" "$t"; }; then left="$left $t"; fi
    done
    cmp -s "$saved/interfaces" /etc/network/interfaces || left="$left /etc/network/interfaces"
    for f in $(find "$saved/sdn" -maxdepth 1 -name '*.cfg' 2>/dev/null); do cmp -s "$f" "/etc/pve/sdn/${f##*/}" || left="$left /etc/pve/sdn/${f##*/}"; done
    for f in $(find "$saved/ifd" -maxdepth 1 -type f 2>/dev/null); do cmp -s "$f" "/etc/network/interfaces.d/${f##*/}" || left="$left /etc/network/interfaces.d/${f##*/}"; done
    if [ -n "$orig" ] && [ -f "$saved/link-orig" ] && ! cmp -s "$saved/link-orig" "$orig"; then left="$left $orig"; fi
    for f in $(nic_links); do
      if ! grep -qxF "$f" "$saved/links" && grep -qx "Name=$to" "$f"; then left="$left $f"; fi
    done
    if [ -n "$left" ]; then echo "fichiers encore modifiés sur $node :$left ; sauvegarde : $saved" >&2; exit 5; fi
    rm -f "$nic_saved/last-$from-$to"
    if [ "$changed" = 1 ]; then echo "undone=$from:$to"; else echo "nothing=$from:$to"; fi ;;
  # "nic-pin-check" (read-only): pinning tool present (tool=1) and pinned names (pinned=name); name
  # pinned to a MAC address absent from the node (stale=name: stale pinning, e.g. installer of a cloned node).
  nic-pin-check) no_arg
    if command -v pve-network-interface-pinning >/dev/null 2>&1; then echo "tool=1"; else echo "tool=0"; fi
    find /usr/local/lib/systemd/network /etc/systemd/network -maxdepth 1 -name '*.link' -exec sed -n 's/^Name=\([a-z][a-z0-9]*\)$/pinned=\1/p' {} + 2>/dev/null || true
    for f in $(nic_links); do
      n=$(sed -n 's/^Name=\([a-z][a-z0-9]*\)$/\1/p' "$f" | head -n 1)
      m=$(sed -n 's/^MACAddress=//p' "$f" | head -n 1)
      if [ -n "$n" ] && [ -n "$m" ] && ! mac_present "$m"; then echo "stale=$n"; fi
    done ;;
  iperf-server) no_arg
    command -v iperf3 >/dev/null 2>&1 || { apt_ready >&2; apt-get install -y -q iperf3 >/dev/null; }
    systemctl stop wilco-iperf.service >/dev/null 2>&1 || true
    systemctl reset-failed wilco-iperf.service >/dev/null 2>&1 || true
    systemd-run --quiet --unit=wilco-iperf /usr/bin/timeout 60 /usr/bin/iperf3 -s -1 -p 5201
    echo "iperf-server=5201" ;;
  # "iperf <ip>": iperf3 installed if missing, throughput to the server started on the other host (5 s), in Gbit/s.
  iperf) ipv4 "$arg" || refuse
    command -v iperf3 >/dev/null 2>&1 || { apt_ready >&2; apt-get install -y -q iperf3 >/dev/null; }
    sleep 1
    iperf3 -c "$arg" -p 5201 -t 5 -J | python3 -c 'import json, sys; print("gbits=%.2f" % (json.load(sys.stdin)["end"]["sum_received"]["bits_per_second"] / 1e9))' ;;
  # "accounts name[,name…]": Linux accounts of the cluster's @pam users created if missing (without password),
  # recorded for "accounts-remove", which removes only those.
  accounts) each unix_name "$arg"
    mkdir -p "$conf"
    for name in $(printf '%s' "$arg" | tr ',' ' '); do
      if id -u "$name" >/dev/null 2>&1; then continue; fi
      useradd -m -s /bin/bash "$name"
      echo "$name" >> "$conf/accounts"
      echo "created=$name"
    done ;;
  accounts-remove) each unix_name "$arg"
    for name in $(printf '%s' "$arg" | tr ',' ' '); do
      grep -qx "$name" "$conf/accounts" 2>/dev/null || { echo "compte $name pas créé par wilco : laissé" >&2; continue; }
      userdel -r "$name" >/dev/null 2>&1 || userdel "$name"
      sed -i "/^$name\$/d" "$conf/accounts"
      echo "removed=$name"
    done ;;
  # "exporter": Prometheus exporter installed if missing, recorded for "exporter-remove", which removes only it.
  exporter) no_arg
    if exporter_installed; then echo "exporter=present"; exit 0; fi
    apt_ready >&2
    apt-get update -q >/dev/null 2>&1 || true
    apt-get install -y -q prometheus-node-exporter >/dev/null
    mkdir -p "$conf"
    touch "$conf/exporter"
    echo "exporter=installed" ;;
  exporter-remove) no_arg
    [ -e "$conf/exporter" ] || { echo "exporteur pas installé par wilco sur $node : laissé" >&2; exit 3; }
    apt-get purge -y -q prometheus-node-exporter >/dev/null
    rm -f "$conf/exporter"
    echo "exporter=removed" ;;
  # "tfa-root code": TOTP of root@pam added with pvesh, otpauth:// address read from standard input (never as an
  # argument nor kept here), confirmed by the 6-digit code; recorded for "tfa-root-remove", which removes only it.
  tfa-root) case "$arg" in [0-9][0-9][0-9][0-9][0-9][0-9]) ;; *) refuse ;; esac
    uri=
    IFS= read -r uri || true
    case "$uri" in otpauth://totp/*) ;; *) echo "adresse TOTP manquante" >&2; exit 3 ;; esac
    case "$uri" in *[!A-Za-z0-9:/?=\&%._@+-]*) echo "adresse TOTP refusée" >&2; exit 3 ;; esac
    id=$(pvesh create /access/tfa/root@pam --type totp --totp "$uri" --value "$arg" --description wilco --output-format json | python3 -c 'import json, sys; print(json.load(sys.stdin)["id"])')
    mkdir -p "$conf"
    echo "$id" >> "$conf/tfa"
    echo "tfa=$id" ;;
  tfa-root-remove) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9-]{1,64}$' || refuse
    grep -qx "$arg" "$conf/tfa" 2>/dev/null || { echo "TOTP $arg pas posé par wilco : laissé" >&2; exit 3; }
    pvesh delete "/access/tfa/root@pam/$arg" >/dev/null
    sed -i "/^$arg\$/d" "$conf/tfa"
    echo "tfa-removed=$arg" ;;
  # "tfa-recovery": recovery codes of root@pam created by pvesh, returned only once on the output (never kept here
  # nor written to a log); pvesh refuses if root@pam already has some.
  tfa-recovery) no_arg
    out=$(pvesh create /access/tfa/root@pam --type recovery --output-format json) || exit 3
    printf '%s' "$out" | python3 -c 'import json, sys; c = json.load(sys.stdin).get("recovery") or []; print("\n".join("recovery=" + x for x in c)); sys.exit(0 if c else 3)' ;;
  host-packages) no_arg
    # Installed packages of the node and its system (host vulnerabilities), read-only.
    if [ -r /etc/os-release ]; then (. /etc/os-release; echo "os=${ID:-}|${VERSION_ID:-}|${PRETTY_NAME:-}"); fi
    echo pkgs=dpkg
    dpkg-query -W -f='${db:Status-Abbrev}|${Package}|${Version}|${source:Package}|${source:Version}\n' 2>/dev/null | grep '^ii' | head -n 5000 | sed 's/^ii *|/pkg=/' ;;
  packages-busy) no_arg
    [ -r /proc/locks ] || { echo "/proc/locks unreadable on $node" >&2; exit 3; }
    if packages_busy; then echo "packages-busy=1"; else echo "packages-busy=0"; fi ;;
  corosync-restart) no_arg; systemctl restart corosync; echo restarted=corosync ;;
  qdevice-restart) no_arg
      systemctl cat corosync-qdevice.service >/dev/null 2>&1 || { echo "corosync-qdevice not installed on $node" >&2; exit 3; }
      systemctl restart corosync-qdevice; echo restarted=corosync-qdevice ;;
  qdevice-install) no_arg
      if dpkg-query -W -f='${Status}' corosync-qdevice 2>/dev/null | grep -q 'ok installed'; then echo qdevice=present
      else apt_ready >&2; apt-get install -y corosync-qdevice >/dev/null; echo qdevice=installed; fi ;;
  qdevice-setup) ipv4 "$arg" || refuse
      command -v corosync-qdevice >/dev/null 2>&1 || { echo "corosync-qdevice not installed on $node" >&2; exit 3; }
      pvecm qdevice setup "$arg" </dev/null; echo "qdevice=$arg" ;;
  zpool-offline) case "$arg" in *,*,*|*,) refuse ;; *,*) ;; *) refuse ;; esac
      hx_pool "${arg%%,*}"; hx_tok "${arg#*,}" 128
      zpool offline "${arg%%,*}" "${arg#*,}"; echo "offline=${arg#*,}" ;;
  zpool-replace) case "$arg" in *,*,*,*) refuse ;; *,*,*) ;; *) refuse ;; esac
      hx_pool "${arg%%,*}"; zr_rest=${arg#*,}; hx_tok "${zr_rest%%,*}" 128; hx_byid "${zr_rest#*,}"
      zpool replace "${arg%%,*}" "${zr_rest%%,*}" "${zr_rest#*,}"; echo "replacing=${zr_rest#*,}" ;;
  zpool-clear) hx_pool "$arg"; zpool clear "$arg"; echo "cleared=$arg" ;;
  zpool-scrub) hx_pool "$arg"; zpool scrub "$arg"; echo "scrub=$arg" ;;
  lvthin-meta) case "$arg" in */*/*|*,*,*) refuse ;; */*,*) ;; *) refuse ;; esac
      lt_lv=${arg%%,*}; lt_mb=${arg#*,}
      hx_lv "${lt_lv%%/*}"; hx_lv "${lt_lv#*/}"
      case "$lt_mb" in ''|*[!0-9]*|0*) refuse ;; esac
      [ ${#lt_mb} -le 5 ] && [ "$lt_mb" -le 16384 ] || refuse
      lt_attr=$(lvs --noheadings -o lv_attr "$lt_lv" 2>/dev/null | tr -d ' ') || true
      case "$lt_attr" in t*) ;; *) echo "no thin pool $lt_lv on $node" >&2; exit 3 ;; esac
      lvextend --poolmetadatasize "+${lt_mb}m" "$lt_lv" >/dev/null; echo "grown=$lt_mb" ;;
  smart-test) case "$arg" in /dev/disk/by-id/*) hx_byid "$arg" ;;
        /dev/sd[a-z]|/dev/sd[a-z][a-z]|/dev/vd[a-z]|/dev/vd[a-z][a-z]|/dev/nvme[0-9]n[0-9]|/dev/nvme[0-9]n[0-9][0-9]|/dev/nvme[0-9][0-9]n[0-9]|/dev/nvme[0-9][0-9]n[0-9][0-9]) [ -b "$arg" ] || { echo "no disk $arg on $node" >&2; exit 3; } ;; *) refuse ;; esac
      command -v smartctl >/dev/null 2>&1 || { echo "smartctl missing on $node" >&2; exit 3; }
      smartctl -t long "$arg" >/dev/null; echo "started=smart" ;;
  pbs-probe) [ -n "$arg" ] && [ ${#arg} -le 253 ] || refuse
      case "$arg" in *[!A-Za-z0-9.-]*|[!A-Za-z0-9]*|*.|*..*) refuse ;; esac
      if LC_ALL=C ping -c 2 -i 0.3 -W 2 -q "$arg" >/dev/null 2>&1; then echo reach=1; else echo reach=0; fi
      pp_fp=$(timeout 10 openssl s_client -connect "$arg:8007" </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256 2>/dev/null | sed -n 's/^.*=//p') || true
      if [ -n "$pp_fp" ]; then echo port=1; echo "fingerprint=$pp_fp"; else echo port=0; fi ;;
  replicate-snap-del) case "$arg" in *@*@*) refuse ;; */*@__replicate_*__) ;; *) refuse ;; esac
      rs_ds=${arg%@*}; rs_snap=${arg#*@}
      hx_pool "${rs_ds%%/*}"
      case "$rs_ds" in *//*|*/) refuse ;; esac
      case "$rs_ds" in *[!A-Za-z0-9_.:/-]*) refuse ;; esac
      rs_id=${rs_snap#__replicate_}; rs_id=${rs_id%%-*}
      case "$rs_id" in ''|*[!0-9]*|0*) refuse ;; esac
      case "$rs_snap" in *[!A-Za-z0-9_-]*) refuse ;; esac
      case "${rs_ds##*/}" in *-"$rs_id"-*) ;; *) refuse ;; esac
      [ "$(zfs list -H -t snapshot -o name "$arg" 2>/dev/null)" = "$arg" ] || { echo "no snapshot $arg on $node" >&2; exit 3; }
      zfs destroy "$arg"; echo "destroyed=$arg" ;;
  sys-usage) no_arg
      echo "journal=$(hx_kb /var/log/journal)"; echo "apt=$(hx_kb /var/cache/apt/archives)"; echo "free=$(hx_free)"
      echo "vz=$(hx_kb /var/lib/vz)"; echo "iso=$(hx_kb /var/lib/vz/template/iso)"; echo "dump=$(hx_kb /var/lib/vz/dump)"
      # What "sys-clean" would remove, shown before the person says yes; "?": apt does not say it.
      if su_list=$(LC_ALL=C apt-get -s autoremove --purge 2>/dev/null); then
        echo "unused=$(printf '%s\n' "$su_list" | sed -n 's/^\(Purg\|Remv\) \([^ ]*\).*/\2/p' | sort -u | tr '\n' ' ' | sed 's/ $//')"
      else echo "unused=?"; fi ;;
  sys-clean) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
      [ ${#arg} -le 4 ] && [ "$arg" -ge 50 ] && [ "$arg" -le 2000 ] || refuse
      sc_before=$(hx_free)
      journalctl --vacuum-size="${arg}M" >/dev/null 2>&1 || true
      apt-get clean
      apt-get -y autoremove --purge >/dev/null
      if command -v proxmox-boot-tool >/dev/null 2>&1; then proxmox-boot-tool refresh >/dev/null 2>&1 || echo "proxmox-boot-tool refresh failed on $node" >&2; fi
      echo "freed=$(( $(hx_free) - sc_before ))" ;;
  root-pubkey) no_arg
      [ -s /root/.ssh/id_rsa.pub ] || { echo "no root key on $node" >&2; exit 3; }
      echo "pubkey=$(head -n 1 /root/.ssh/id_rsa.pub)" ;;
  qdevice-uninstall) no_arg
      if dpkg-query -W -f='${Status}' corosync-qdevice 2>/dev/null | grep -q 'ok installed'; then
        DEBIAN_FRONTEND=noninteractive apt-get remove -y corosync-qdevice >/dev/null; echo qdevice=removed
      else echo qdevice=absent; fi ;;
  qnetd-install) [ -n "$arg" ] && [ ${#arg} -le 12000 ] || refuse
      case "$arg" in *[!A-Za-z0-9+/=:,-]*|,*|*,|*,,*) refuse ;; esac
      qn_ifs=$IFS; IFS=,
      for qn_k in $arg; do
        case "$qn_k" in ssh-ed25519:?*|ssh-rsa:?*|ecdsa-sha2-nistp256:?*|ecdsa-sha2-nistp384:?*|ecdsa-sha2-nistp521:?*) ;; *) IFS=$qn_ifs; refuse ;; esac
        case "${qn_k#*:}" in *:*|*[!A-Za-z0-9+/=]*) IFS=$qn_ifs; refuse ;; esac
      done
      IFS=$qn_ifs
      if dpkg-query -W -f='${Status}' corosync-qnetd 2>/dev/null | grep -q 'ok installed'; then echo qnetd=present
      else apt_ready >&2; DEBIAN_FRONTEND=noninteractive apt-get install -y corosync-qnetd >/dev/null; echo qnetd=installed; fi
      mkdir -p /root/.ssh; chmod 700 /root/.ssh; touch /root/.ssh/authorized_keys; chmod 600 /root/.ssh/authorized_keys
      [ ! -s /root/.ssh/authorized_keys ] || [ -z "$(tail -c 1 /root/.ssh/authorized_keys)" ] || echo >> /root/.ssh/authorized_keys
      IFS=,
      for qn_k in $arg; do
        qn_line="${qn_k%%:*} ${qn_k#*:} wilco-qdevice"
        grep -qxF -- "$qn_line" /root/.ssh/authorized_keys || printf '%s\n' "$qn_line" >> /root/.ssh/authorized_keys
      done
      IFS=$qn_ifs
      echo keys=added ;;
  qnetd-remove) case "$arg" in keys|purge) ;; *) refuse ;; esac
      if [ -f /root/.ssh/authorized_keys ]; then sed -i '/ wilco-qdevice$/d' /root/.ssh/authorized_keys; fi
      if [ "$arg" = purge ]; then DEBIAN_FRONTEND=noninteractive apt-get purge -y corosync-qnetd >/dev/null 2>&1 || true; echo qnetd=removed
      else echo keys=removed; fi ;;
  pkg-update) pkg_arg
            if win_guest "$guest"; then win_update; else pkg_in "$guest" 50 "$pkg_launch" "$pkg_run" "$run" "$mode" "$pkgs"; fi ;;
          pkg-status) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:[a-z0-9]{6,16}:(0|[1-9][0-9]{0,8})$' || refuse
            guest=${arg%%:*}; rest=${arg#*:}
            if win_guest "$guest"; then win_status "${rest%%:*}" "${rest#*:}"; else pkg_in "$guest" 30 "$pkg_status" "${rest%%:*}" "${rest#*:}"; fi ;;
          pkg-pending) listen_arg
            for guest in $guests; do
              echo "guest=$guest"
              if win_guest "$guest"; then guest_mark win_exec "$guest" 280 JABFAHIAcgBvAHIAQQBjAHQAaQBvAG4AUAByAGUAZgBlAHIAZQBuAGMAZQA9ACcAUwBpAGwAZQBuAHQAbAB5AEMAbwBuAHQAaQBuAHUAZQAnAAoAdAByAHkAewBbAEMAbwBuAHMAbwBsAGUAXQA6ADoATwB1AHQAcAB1AHQARQBuAGMAbwBkAGkAbgBnAD0ATgBlAHcALQBPAGIAagBlAGMAdAAgAFMAeQBzAHQAZQBtAC4AVABlAHgAdAAuAFUAVABGADgARQBuAGMAbwBkAGkAbgBnACAAJABmAGEAbABzAGUAfQBjAGEAdABjAGgAewB9AAoAJABvAD0ATgBlAHcALQBPAGIAagBlAGMAdAAgAFMAeQBzAHQAZQBtAC4AQwBvAGwAbABlAGMAdABpAG8AbgBzAC4ARwBlAG4AZQByAGkAYwAuAEwAaQBzAHQAWwBzAHQAcgBpAG4AZwBdAAoAJABvAC4AQQBkAGQAKAAnAHQAbwBvAGwAPQB3AGkAbgBkAG8AdwBzACcAKQAKACQAcAA9AEcAZQB0AC0ASQB0AGUAbQBQAHIAbwBwAGUAcgB0AHkAIAAnAEgASwBMAE0AOgBcAFMATwBGAFQAVwBBAFIARQBcAFAAbwBsAGkAYwBpAGUAcwBcAE0AaQBjAHIAbwBzAG8AZgB0AFwAVwBpAG4AZABvAHcAcwBcAFcAaQBuAGQAbwB3AHMAVQBwAGQAYQB0AGUAJwAKAGkAZgAoACQAcAAuAEQAaQBzAGEAYgBsAGUAVwBpAG4AZABvAHcAcwBVAHAAZABhAHQAZQBBAGMAYwBlAHMAcwAgAC0AZQBxACAAMQApAHsAJABvAC4AQQBkAGQAKAAnAHcAdQBnAHAAbwA9AEQAaQBzAGEAYgBsAGUAVwBpAG4AZABvAHcAcwBVAHAAZABhAHQAZQBBAGMAYwBlAHMAcwAnACkAfQAKAGkAZgAoACQAcAAuAFcAVQBTAGUAcgB2AGUAcgApAHsAJABvAC4AQQBkAGQAKAAnAHcAcwB1AHMAPQAnACsAJABwAC4AVwBVAFMAZQByAHYAZQByACkAfQAKAHQAcgB5AHsAJAByAD0AKABOAGUAdwAtAE8AYgBqAGUAYwB0ACAALQBDAG8AbQBPAGIAagBlAGMAdAAgAE0AaQBjAHIAbwBzAG8AZgB0AC4AVQBwAGQAYQB0AGUALgBTAGUAcwBzAGkAbwBuACkALgBDAHIAZQBhAHQAZQBVAHAAZABhAHQAZQBTAGUAYQByAGMAaABlAHIAKAApAC4AUwBlAGEAcgBjAGgAKAAnAEkAcwBJAG4AcwB0AGEAbABsAGUAZAA9ADAAIABhAG4AZAAgAEkAcwBIAGkAZABkAGUAbgA9ADAAJwApAAoAZgBvAHIAZQBhAGMAaAAoACQAdQAgAGkAbgAgACQAcgAuAFUAcABkAGEAdABlAHMAKQB7ACQAawA9AEAAKAAkAHUALgBLAEIAQQByAHQAaQBjAGwAZQBJAEQAcwApAFsAMABdADsAJABjAD0AKABAACgAJAB1AC4AQwBhAHQAZQBnAG8AcgBpAGUAcwB8AEYAbwByAEUAYQBjAGgALQBPAGIAagBlAGMAdAB7ACQAXwAuAEMAYQB0AGUAZwBvAHIAeQBJAEQAfQApACAALQBqAG8AaQBuACAAJwAsACcAKQA7ACQAcwA9AFsAaQBuAHQAXQAoAFsAYgBvAG8AbABdACgAJAB1AC4ATQBzAHIAYwBTAGUAdgBlAHIAaQB0AHkAKQApADsAJABvAC4AQQBkAGQAKAAnAHcAdQA9ACcAKwAkAHUALgBJAGQAZQBuAHQAaQB0AHkALgBVAHAAZABhAHQAZQBJAEQAKwAnAHwAJwArACQAKABpAGYAKAAkAGsAKQB7ACcASwBCACcAKwAkAGsAfQApACsAJwB8ACcAKwAoACQAdQAuAFQAaQB0AGwAZQAgAC0AcgBlAHAAbABhAGMAZQAgACcAXAB8ACcALAAnAC8AJwApACsAJwB8ACcAKwAkAGMAKwAnAHwAJwArAFsAaQBuAHQAXQAoACQAdQAuAE0AYQB4AEQAbwB3AG4AbABvAGEAZABTAGkAegBlAC8AMQBNAEIAKQArACcAfAAnACsAJAB1AC4AVAB5AHAAZQArACcAfAAnACsAJABzACkAfQB9AAoAYwBhAHQAYwBoAHsAJABvAC4AQQBkAGQAKAAnAHcAdQBlAHIAcgA9ACcAKwAoACcAMAB4AHsAMAA6AFgAOAB9ACcAIAAtAGYAIAAkAF8ALgBFAHgAYwBlAHAAdABpAG8AbgAuAEgAUgBlAHMAdQBsAHQAKQApAH0ACgBpAGYAKABUAGUAcwB0AC0AUABhAHQAaAAgACcASABLAEwATQA6AFwAUwBPAEYAVABXAEEAUgBFAFwATQBpAGMAcgBvAHMAbwBmAHQAXABXAGkAbgBkAG8AdwBzAFwAQwB1AHIAcgBlAG4AdABWAGUAcgBzAGkAbwBuAFwAVwBpAG4AZABvAHcAcwBVAHAAZABhAHQAZQBcAEEAdQB0AG8AIABVAHAAZABhAHQAZQBcAFIAZQBiAG8AbwB0AFIAZQBxAHUAaQByAGUAZAAnACkAewAkAG8ALgBBAGQAZAAoACcAcgBlAGIAbwBvAHQAPQAxACcAKQB9AAoAJAB3AD0AUgBlAHMAbwBsAHYAZQAtAFAAYQB0AGgAIAAnAEMAOgBcAFAAcgBvAGcAcgBhAG0AIABGAGkAbABlAHMAXABXAGkAbgBkAG8AdwBzAEEAcABwAHMAXABNAGkAYwByAG8AcwBvAGYAdAAuAEQAZQBzAGsAdABvAHAAQQBwAHAASQBuAHMAdABhAGwAbABlAHIAXwAqAF8AeAA2ADQAXwBfADgAdwBlAGsAeQBiADMAZAA4AGIAYgB3AGUAXAB3AGkAbgBnAGUAdAAuAGUAeABlACcAIAB8ACAAUwBlAGwAZQBjAHQALQBPAGIAagBlAGMAdAAgAC0ATABhAHMAdAAgADEACgBpAGYAKAAkAHcAKQB7ACQAbwAuAEEAZABkACgAJwB3AGkAbgBnAGUAdAA9ADEAJwApADsAJgAgACQAdwAuAFAAYQB0AGgAIAB1AHAAZwByAGEAZABlACAALQAtAGEAYwBjAGUAcAB0AC0AcwBvAHUAcgBjAGUALQBhAGcAcgBlAGUAbQBlAG4AdABzACAALQAtAGQAaQBzAGEAYgBsAGUALQBpAG4AdABlAHIAYQBjAHQAaQB2AGkAdAB5ACAAfAAgAFMAZQBsAGUAYwB0AC0ATwBiAGoAZQBjAHQAIAAtAEYAaQByAHMAdAAgADIAMAAwACAAfAAgAEYAbwByAEUAYQBjAGgALQBPAGIAagBlAGMAdAB7ACQAbwAuAEEAZABkACgAJwB3AGcAPQAnACsAJABfACkAfQB9AGUAbABzAGUAewAkAG8ALgBBAGQAZAAoACcAdwBpAG4AZwBlAHQAPQAwACcAKQB9AAoAJABiAHkAdABlAHMAPQBbAFQAZQB4AHQALgBFAG4AYwBvAGQAaQBuAGcAXQA6ADoAVQBUAEYAOAAuAEcAZQB0AEIAeQB0AGUAcwAoACgAJABvACAALQBqAG8AaQBuACAAIgBgAG4AIgApACkAOwAkAHMAbwA9AFsAQwBvAG4AcwBvAGwAZQBdADoAOgBPAHAAZQBuAFMAdABhAG4AZABhAHIAZABPAHUAdABwAHUAdAAoACkAOwAkAHMAbwAuAFcAcgBpAHQAZQAoACQAYgB5AHQAZQBzACwAMAAsACQAYgB5AHQAZQBzAC4ATABlAG4AZwB0AGgAKQA7ACQAcwBvAC4ARgBsAHUAcwBoACgAKQA= || echo "exit=$?"
              else guest_mark pkg_in "$guest" 280 "$pkg_pending" || echo "exit=$?"; fi
              echo "guest-end=$guest"
            done ;;
                  # guest-run, a free command in a VM (QEMU agent) or a container (pct exec), never on the node itself.
                  # The command may hold a secret: neither a refusal nor the environment of what runs next keeps it.
                  guest-run) SSH_ORIGINAL_COMMAND="guest-run ${arg%:*}"
                    [ ${#arg} -le 11000 ] || refuse
                    printf '%s' "$arg" | LC_ALL=C grep -Eq '^(ct|vm)[1-9][0-9]{2,8}:[1-9][0-9]{0,2}:[1-9][0-9]{0,6}:[A-Za-z0-9+/]+={0,2}$' || refuse
                    gr_place=${arg%%:*}; gr_rest=${arg#*:}; gr_t=${gr_rest%%:*}; gr_rest=${gr_rest#*:}; gr_max=${gr_rest%%:*}; gr_b64=${gr_rest#*:}
                    gr_vm=${gr_place#??}
                    [ "$gr_t" -le 600 ] && [ "$gr_max" -le 1048576 ] || refuse
                    gr_cmd=$(printf '%s' "$gr_b64" | base64 -d 2>/dev/null) || refuse
                    [ -n "$gr_cmd" ] || refuse
                    # Output to a temporary file. What a command leaves in the background (cmd &) is not waited for.
                    gr_out=$(mktemp); trap 'rm -f "$gr_out"' EXIT; gr_rc=0; gr_launched=1
                    # The command goes on the standard input, never as an argument (ps, journal of the QEMU agent). What is fixed reads it whole
                    # then runs it without any input, as "sh -c" would; nothing received is an error, never a success.
                    gr_sh='wilco_c=$(cat); [ -n "$wilco_c" ] || { echo "maint: no command received" >&2; exit 125; }; exec </dev/null; eval "$wilco_c"'
                    # No file-size limit for a container: pct exec passes it to the command, which then could not write a file of its own. What
                    # is over the limit is dropped, and the command goes on.
                    case "$gr_place" in
                      ct*) if [ -f "/etc/pve/nodes/$node/lxc/$gr_vm.conf" ]; then
                             printf '%s' "$gr_cmd" | guest_keep $((gr_max + 1)) drop "$gr_out" env LC_ALL=C timeout -k 5 "$gr_t" pct exec "$gr_vm" -- /bin/sh -c "$gr_sh" || gr_rc=$?
                           else echo "maint: CT $gr_vm absent from $node" >"$gr_out"; gr_rc=3; gr_launched=0; fi ;;
                      vm*) # Disk bound for the node-side writer (qm_out): blocks of 512 bytes; bash counts 1024, still bounded.
                           ulimit -f $((gr_max / 512 + 2)) 2>/dev/null || true
                           if ! [ -f "/etc/pve/nodes/$node/qemu-server/$gr_vm.conf" ]; then echo "maint: VM $gr_vm absent from $node" >"$gr_out"; gr_rc=3; gr_launched=0
                           elif ! timeout -k 5 10 qm guest cmd "$gr_vm" ping >/dev/null 2>&1; then echo "maint: QEMU guest agent of VM $gr_vm not answering" >"$gr_out"; gr_rc=125; gr_launched=0
                           elif win_guest "$gr_vm"; then win_exec "$gr_vm" "$gr_t" "$(printf '%s' "$gr_cmd" | ps_enc)" </dev/null >"$gr_out" 2>&1 || gr_rc=$?
                           else { printf '%s' "$gr_cmd" | timeout -k 5 $((gr_t + 10)) qm guest exec "$gr_vm" --pass-stdin 1 --timeout "$gr_t" -- /bin/sh -c "$gr_sh" | qm_out; } >"$gr_out" 2>&1 || gr_rc=$?; fi ;;
                    esac
                    head -c "$gr_max" "$gr_out"
                    printf '\nwilco-launched=%s\nwilco-bytes=%s\nwilco-exit=%s\n' "$gr_launched" "$(wc -c <"$gr_out" | tr -d ' ')" "$gr_rc"
                    rm -f "$gr_out" ;;
                  defender-status) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}$' || refuse
                    win_guest "$arg" || { echo "VM $arg: not windows" >&2; exit 3; }
                    win_exec "$arg" 40 JABFAHIAcgBvAHIAQQBjAHQAaQBvAG4AUAByAGUAZgBlAHIAZQBuAGMAZQA9ACcAUwB0AG8AcAAnAAoAdAByAHkAewAkAHMAPQBHAGUAdAAtAE0AcABDAG8AbQBwAHUAdABlAHIAUwB0AGEAdAB1AHMAfQBjAGEAdABjAGgAewBbAEMAbwBuAHMAbwBsAGUAXQA6ADoARQByAHIAbwByAC4AVwByAGkAdABlAEwAaQBuAGUAKAAnAGQAZQBmAGUAbgBkAGUAcgA6ACAAJwArACQAXwAuAEUAeABjAGUAcAB0AGkAbwBuAC4ATQBlAHMAcwBhAGcAZQApADsAZQB4AGkAdAAgADQAfQAKACcAcgB0AHAAPQAnACsAWwBpAG4AdABdAFsAYgBvAG8AbABdACQAcwAuAFIAZQBhAGwAVABpAG0AZQBQAHIAbwB0AGUAYwB0AGkAbwBuAEUAbgBhAGIAbABlAGQACgAnAHMAdgBjAD0AJwArAFsAaQBuAHQAXQBbAGIAbwBvAGwAXQAkAHMALgBBAE0AUwBlAHIAdgBpAGMAZQBFAG4AYQBiAGwAZQBkAAoAJwB0AGEAbQBwAGUAcgA9ACcAKwBbAGkAbgB0AF0AWwBiAG8AbwBsAF0AJABzAC4ASQBzAFQAYQBtAHAAZQByAFAAcgBvAHQAZQBjAHQAZQBkAA== ;;
                  defender-set) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:(on|off)$' || refuse
                    guest=${arg%%:*}
                    win_guest "$guest" || { echo "VM $guest: not windows" >&2; exit 3; }
                    case "${arg#*:}" in on) win_exec "$guest" 60 JABFAHIAcgBvAHIAQQBjAHQAaQBvAG4AUAByAGUAZgBlAHIAZQBuAGMAZQA9ACcAUwB0AG8AcAAnAAoAdAByAHkAewBTAGUAdAAtAE0AcABQAHIAZQBmAGUAcgBlAG4AYwBlACAALQBEAGkAcwBhAGIAbABlAFIAZQBhAGwAdABpAG0AZQBNAG8AbgBpAHQAbwByAGkAbgBnACAAJABmAGEAbABzAGUAfQBjAGEAdABjAGgAewBbAEMAbwBuAHMAbwBsAGUAXQA6ADoARQByAHIAbwByAC4AVwByAGkAdABlAEwAaQBuAGUAKAAnAGQAZQBmAGUAbgBkAGUAcgA6ACAAJwArACQAXwAuAEUAeABjAGUAcAB0AGkAbwBuAC4ATQBlAHMAcwBhAGcAZQApAH0ACgBTAHQAYQByAHQALQBTAGwAZQBlAHAAIAAtAFMAZQBjAG8AbgBkAHMAIAAyAAoAdAByAHkAewAkAHMAPQBHAGUAdAAtAE0AcABDAG8AbQBwAHUAdABlAHIAUwB0AGEAdAB1AHMAfQBjAGEAdABjAGgAewBbAEMAbwBuAHMAbwBsAGUAXQA6ADoARQByAHIAbwByAC4AVwByAGkAdABlAEwAaQBuAGUAKAAnAGQAZQBmAGUAbgBkAGUAcgA6ACAAJwArACQAXwAuAEUAeABjAGUAcAB0AGkAbwBuAC4ATQBlAHMAcwBhAGcAZQApADsAZQB4AGkAdAAgADQAfQAKACcAcgB0AHAAPQAnACsAWwBpAG4AdABdAFsAYgBvAG8AbABdACQAcwAuAFIAZQBhAGwAVABpAG0AZQBQAHIAbwB0AGUAYwB0AGkAbwBuAEUAbgBhAGIAbABlAGQACgAnAHMAdgBjAD0AJwArAFsAaQBuAHQAXQBbAGIAbwBvAGwAXQAkAHMALgBBAE0AUwBlAHIAdgBpAGMAZQBFAG4AYQBiAGwAZQBkAAoAJwB0AGEAbQBwAGUAcgA9ACcAKwBbAGkAbgB0AF0AWwBiAG8AbwBsAF0AJABzAC4ASQBzAFQAYQBtAHAAZQByAFAAcgBvAHQAZQBjAHQAZQBkAAoAaQBmACgAWwBiAG8AbwBsAF0AJABzAC4AUgBlAGEAbABUAGkAbQBlAFAAcgBvAHQAZQBjAHQAaQBvAG4ARQBuAGEAYgBsAGUAZAAgAC0AZQBxACAAJABmAGEAbABzAGUAKQB7AGUAeABpAHQAIAA1AH0A ;; off) win_exec "$guest" 60 JABFAHIAcgBvAHIAQQBjAHQAaQBvAG4AUAByAGUAZgBlAHIAZQBuAGMAZQA9ACcAUwB0AG8AcAAnAAoAdAByAHkAewBTAGUAdAAtAE0AcABQAHIAZQBmAGUAcgBlAG4AYwBlACAALQBEAGkAcwBhAGIAbABlAFIAZQBhAGwAdABpAG0AZQBNAG8AbgBpAHQAbwByAGkAbgBnACAAJAB0AHIAdQBlAH0AYwBhAHQAYwBoAHsAWwBDAG8AbgBzAG8AbABlAF0AOgA6AEUAcgByAG8AcgAuAFcAcgBpAHQAZQBMAGkAbgBlACgAJwBkAGUAZgBlAG4AZABlAHIAOgAgACcAKwAkAF8ALgBFAHgAYwBlAHAAdABpAG8AbgAuAE0AZQBzAHMAYQBnAGUAKQB9AAoAUwB0AGEAcgB0AC0AUwBsAGUAZQBwACAALQBTAGUAYwBvAG4AZABzACAAMgAKAHQAcgB5AHsAJABzAD0ARwBlAHQALQBNAHAAQwBvAG0AcAB1AHQAZQByAFMAdABhAHQAdQBzAH0AYwBhAHQAYwBoAHsAWwBDAG8AbgBzAG8AbABlAF0AOgA6AEUAcgByAG8AcgAuAFcAcgBpAHQAZQBMAGkAbgBlACgAJwBkAGUAZgBlAG4AZABlAHIAOgAgACcAKwAkAF8ALgBFAHgAYwBlAHAAdABpAG8AbgAuAE0AZQBzAHMAYQBnAGUAKQA7AGUAeABpAHQAIAA0AH0ACgAnAHIAdABwAD0AJwArAFsAaQBuAHQAXQBbAGIAbwBvAGwAXQAkAHMALgBSAGUAYQBsAFQAaQBtAGUAUAByAG8AdABlAGMAdABpAG8AbgBFAG4AYQBiAGwAZQBkAAoAJwBzAHYAYwA9ACcAKwBbAGkAbgB0AF0AWwBiAG8AbwBsAF0AJABzAC4AQQBNAFMAZQByAHYAaQBjAGUARQBuAGEAYgBsAGUAZAAKACcAdABhAG0AcABlAHIAPQAnACsAWwBpAG4AdABdAFsAYgBvAG8AbABdACQAcwAuAEkAcwBUAGEAbQBwAGUAcgBQAHIAbwB0AGUAYwB0AGUAZAAKAGkAZgAoAFsAYgBvAG8AbABdACQAcwAuAFIAZQBhAGwAVABpAG0AZQBQAHIAbwB0AGUAYwB0AGkAbwBuAEUAbgBhAGIAbABlAGQAIAAtAGUAcQAgACQAdAByAHUAZQApAHsAZQB4AGkAdAAgADUAfQA= ;; *) refuse ;; esac ;;
  dist-check) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}$' || refuse
    pkg_in "$arg" 120 "$dist_check" ;;
  dist-upgrade) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:[a-z]{3,12}:[a-z]{3,12}:[a-z0-9]{6,16}(:[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)(,[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)){0,19})?$' || refuse
    guest=${arg%%:*}; rest=${arg#*:}; from=${rest%%:*}; rest=${rest#*:}; to=${rest%%:*}; rest=${rest#*:}; run=${rest%%:*}; keep=
    case "$rest" in *:*) keep=${rest#*:} ;; esac
    [ -f "/etc/pve/nodes/$node/qemu-server/$guest.conf" ] || { echo "VM $guest missing on $node" >&2; exit 3; }
    pkg_in "$guest" 50 "$pkg_launch" "$dist_run" "$run" "$from" "$to" "$keep" ;;
  pve8to9) no_arg
    command -v pve8to9 >/dev/null 2>&1 || { echo "pve8to9 absent: proxmox-ve 8.4 needed" >&2; exit 3; }
    timeout 600 pve8to9 --full 2>&1 | sed 's/\x1b\[[0-9;]*m//g' || true
    echo "wilco-sources:"
    (. /etc/os-release 2>/dev/null; echo "os=${ID:-} ver=${VERSION_ID:-} code=${VERSION_CODENAME:-}")
    for f in $(dist_files); do echo "file=$f"; dist_uris "$f" | head -n 40; done ;;
  pve-upgrade) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[a-z]{3,12}:[a-z]{3,12}$' || refuse
    major_unit=wilco-major.service
    journalctl -f -n 0 -o cat -u "$major_unit" &
    follow=$!
    trap 'kill "$follow" 2>/dev/null || true' EXIT
    status=0
    if systemctl is-active --quiet "$major_unit"; then
      echo "major upgrade already running: waiting for its end"
      while systemctl is-active --quiet "$major_unit"; do sleep 2; done
      if systemctl is-failed --quiet "$major_unit"; then status=1; fi
      one_change apt "dépôts apt" # The command that started it puts the repositories back first
    else
      if packages_busy; then echo "packages being installed on $node: nothing is changed" >&2; exit 3; fi
      one_change apt "dépôts apt" 30 3
      dist_node_undo || exit 4
      # Cut before the unit starts: put back here if this shell can, otherwise at the next run.
      trap 'kill "$follow" 2>/dev/null || true; systemctl is-active --quiet "$major_unit" || dist_node_undo' EXIT
      trap 'exit 1' HUP INT TERM PIPE
      dist_node_repos "${arg%%:*}" "${arg#*:}"
      echo "wilco: step=update"
      if ! apt-get -o APT::Update::Error-Mode=any -o DPkg::Lock::Timeout=300 update; then dist_node_undo || exit 4; kill "$follow" 2>/dev/null || true; echo "apt-get update failed: sources restored" >&2; exit 4; fi
      echo "wilco: step=dist-upgrade"
      systemctl reset-failed "$major_unit" >/dev/null 2>&1 || true
      systemd-run --unit="$major_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive --setenv=APT_LISTCHANGES_FRONTEND=none \
        sh -c 'apt-get -y -o DPkg::Lock::Timeout=300 --download-only dist-upgrade && rm -f "${1:?}" && apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold -o DPkg::Lock::Timeout=300 dist-upgrade' sh "$dist_undo" || status=$?
    fi
    # The note is still there, and nothing runs: nothing was installed.
    if [ -e "$dist_undo" ] && ! systemctl is-active --quiet "$major_unit"; then
      sleep 1; dist_node_undo || exit 4
      echo "major upgrade not started (code $status), sources restored: journalctl -u $major_unit" >&2; exit 4
    fi
    sleep 1
    kill "$follow" 2>/dev/null || true
    [ "$status" -eq 0 ] || { echo "major upgrade failed (code $status): journalctl -u $major_unit" >&2; exit 1; } ;;
  repo-back) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[a-z]{3,12}:[a-z]{3,12}(:[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)(,[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)){0,19})?$' || refuse
    from=${arg%%:*}; rest=${arg#*:}; to=${rest%%:*}; keep=
    case "$rest" in *:*) keep=${rest#*:} ;; esac
    dist_node_back "$from" "$to" "$keep" ;;
  snippet-agent) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}$' || refuse
            pvesm status --content snippets 2>/dev/null | awk 'NR > 1 { print $1 }' | grep -qxF "$arg" || { echo "storage $arg: no snippets content on $node" >&2; exit 3; }
            snippet=$(pvesm path "$arg:snippets/wilco-agent.yaml")
            mkdir -p "$(dirname "$snippet")"
            printf '%s\n' '#cloud-config' 'packages:' '  - qemu-guest-agent' 'write_files:' '  - path: /usr/local/sbin/wilco-qga-exec' '    permissions: "0755"' '    content: |' '      f=${QGA_SYSCONFIG:-/etc/sysconfig/qemu-ga}' '      [ -f "$f" ] || exit 0' '      p="$f.wilco-awk"' '      cat > "$p" <<\WILCO_AWK' '      function drop(list,   n, a, i, out) {' '        n = split(list, a, ",")' '        out = ""' '        for (i = 1; i <= n; i++)' '          if (a[i] != "" && a[i] != "guest-exec" && a[i] != "guest-exec-status")' '            out = out (out == "" ? "" : ",") a[i]' '        return out' '      }' '      function add(list,   n, a, i, ex, st, out) {' '        if (list == "") return list' '        n = split(list, a, ",")' '        for (i = 1; i <= n; i++) {' '          if (a[i] == "guest-exec") ex = 1' '          if (a[i] == "guest-exec-status") st = 1' '        }' '        out = list' '        if (!ex) out = out ",guest-exec"' '        if (!st) out = out ",guest-exec-status"' '        return out' '      }' '      /^[ \t]*(BLACKLIST_RPC|FILTER_RPC_ARGS)=/ {' '        line = $0' '        out = ""' '        while (match(line, /(BLACKLIST_RPC=|--blacklist=|--block-rpcs=|--allow-rpcs=)[\"\047]?[a-z0-9,-]*/)) {' '          seg = substr(line, RSTART, RLENGTH)' '          out = out substr(line, 1, RSTART - 1)' '          line = substr(line, RSTART + RLENGTH)' '          eq = index(seg, "=")' '          name = substr(seg, 1, eq - 1)' '          val = substr(seg, eq + 1)' '          q = ""' '          if (val ~ /^[\"\047]/) { q = substr(val, 1, 1); val = substr(val, 2) }' '          out = out name "=" q (name == "--allow-rpcs" ? add(val) : drop(val))' '        }' '        print out line' '        next' '      }' '      { print }' '      WILCO_AWK' '      awk -f "$p" "$f" > "$f.wilco-new" || { rm -f "$p" "$f.wilco-new"; exit 1; }' '      rm -f "$p"' '      if cmp -s "$f" "$f.wilco-new"; then rm -f "$f.wilco-new"; exit 0; fi' '      cp -p "$f" "$f.wilco-bak"' '      cat "$f.wilco-new" > "$f"' '      rm -f "$f.wilco-new"' '      [ -n "${QGA_SYSCONFIG:-}" ] || systemctl restart qemu-guest-agent' '      echo "wilco: guest-exec allowed in $f"' 'runcmd:' '  - [systemctl, enable, --now, qemu-guest-agent]' '  - [sh, /usr/local/sbin/wilco-qga-exec]' > "$snippet.new"
            mv -f "$snippet.new" "$snippet"
            echo "snippet=$arg:snippets/wilco-agent.yaml" ;;
  snippet-user) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}:[1-9][0-9]{2,8}(:[0-9a-f]{8})?$' || refuse
            [ "${SSH_ORIGINAL_COMMAND:-}" = "snippet-user $arg" ] || refuse
            ud_st=${arg%%:*}; ud_vm=${arg#*:}
            ud_dc=; case "$ud_vm" in *:*) ud_dc="-${ud_vm#*:}"; ud_vm=${ud_vm%%:*} ;; esac
            [ -f "/etc/pve/nodes/$node/qemu-server/$ud_vm.conf" ] || { echo "VM $ud_vm absent from $node" >&2; exit 3; }
            pvesm status --content snippets 2>/dev/null | awk 'NR > 1 { print $1 }' | grep -qxF "$ud_st" || { echo "storage $ud_st: no snippets content on $node" >&2; exit 3; }
            ud_b64=$(head -c 87385 | tr -d '\r\n')
            [ -n "$ud_b64" ] && [ ${#ud_b64} -le 87384 ] || refuse
            case "$ud_b64" in *[!A-Za-z0-9+/=]*) refuse ;; esac
            ud_file=$(pvesm path "$ud_st:snippets/wilco-$ud_vm$ud_dc-user.yaml")
            mkdir -p "$(dirname "$ud_file")"
            ud_new="$ud_file.new"
            printf '%s' "$ud_b64" | base64 -d > "$ud_new" 2>/dev/null || { rm -f -- "$ud_new"; refuse; }
            if [ ! -s "$ud_new" ] || [ "$(wc -c < "$ud_new")" -gt 65536 ] || [ "$(head -n 1 "$ud_new" | tr -d '\r')" != '#cloud-config' ]; then
              rm -f -- "$ud_new"; echo "refused: not a cloud-config user-data" >&2; exit 3; fi
            chmod 600 "$ud_new"
            mv -f -- "$ud_new" "$ud_file"
            echo "sha256=$(sha256sum "$ud_file" | cut -d ' ' -f 1)"
            echo "snippet=$ud_st:snippets/wilco-$ud_vm$ud_dc-user.yaml" ;;
  snippet-user-remove) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}:[1-9][0-9]{2,8}(:[0-9a-f]{8})?$' || refuse
            [ "${SSH_ORIGINAL_COMMAND:-}" = "snippet-user-remove $arg" ] || refuse
            ud_st=${arg%%:*}; ud_vm=${arg#*:}
            ud_dc=; case "$ud_vm" in *:*) ud_dc="-${ud_vm#*:}"; ud_vm=${ud_vm%%:*} ;; esac
            ud_file=$(pvesm path "$ud_st:snippets/wilco-$ud_vm$ud_dc-user.yaml")
            if [ -e "$ud_file" ]; then rm -f -- "$ud_file"; echo "removed=$ud_st:snippets/wilco-$ud_vm$ud_dc-user.yaml"
            else echo "absent=$ud_st:snippets/wilco-$ud_vm$ud_dc-user.yaml"; fi ;;
  ceph-diag) ceph_service_arg
              echo "unit=$ceph_unit"
              LC_ALL=C timeout 10 systemctl show "$ceph_unit" -p ActiveState -p SubState -p Result 2>/dev/null || true
              echo "journal-begin"
              LC_ALL=C timeout 15 journalctl -u "$ceph_unit" -n 20 --no-pager -o short 2>/dev/null || true
              echo "journal-end" ;;
          ceph-reset) ceph_service_arg
              systemctl reset-failed "$ceph_unit" >/dev/null 2>&1 || true
              echo "reset=$ceph_unit" ;;
          ceph-unblock) ceph_service_arg
              systemctl reset-failed "$ceph_unit" >/dev/null 2>&1 || true
              timeout 120 systemctl restart "$ceph_unit" || { echo "restart of $ceph_unit failed: journalctl -u $ceph_unit" >&2; exit 1; }
              echo "unblock=$ceph_unit" ;;
          ceph-layout) no_arg
              set +f
              for ceph_kind in mon mgr osd; do
                for ceph_dir in /var/lib/ceph/$ceph_kind/ceph-*; do
                  [ -d "$ceph_dir" ] || continue
                  ceph_id=${ceph_dir##*/ceph-}
                  case "$ceph_id" in ''|*[!A-Za-z0-9.-]*) continue ;; esac
                  echo "dir=$ceph_kind.$ceph_id"
                  if systemctl is-active --quiet "ceph-$ceph_kind@$ceph_id.service"; then echo "active=$ceph_kind.$ceph_id"; fi
                done
              done
              set -f
              echo "layout-end" ;;
          ceph-dir-clean) ceph_service_arg
              case "$arg" in mon.*|mgr.*) ;; *) refuse ;; esac
              ceph_kind=${arg%%.*}
              ceph_dir="/var/lib/ceph/$ceph_kind/ceph-${arg#*.}"
              [ -d "$ceph_dir" ] || { echo "absent=$arg"; exit 0; }
              if systemctl is-active --quiet "$ceph_unit"; then echo "$arg runs on $node: nothing moved" >&2; exit 3; fi
              mkdir -p /var/lib/ceph/wilco-aside && mv -- "$ceph_dir" "/var/lib/ceph/wilco-aside/$ceph_kind-${arg#*.}-$(date +%s)" || { echo "cannot move $ceph_dir" >&2; exit 1; }
              echo "aside=$arg" ;;
          ceph-conf-write) no_arg
              ceph_conf=/etc/pve/ceph.conf
              [ -f "$ceph_conf" ] || { echo "no ceph.conf on $node" >&2; exit 3; }
              ceph_new=$(mktemp) || exit 1
              cat > "$ceph_new"
              if [ ! -s "$ceph_new" ] || [ "$(wc -c < "$ceph_new")" -gt 65536 ] || ! grep -q '^\[global\]' "$ceph_new"; then rm -f -- "$ceph_new"; echo "refused: not a ceph.conf" >&2; exit 3; fi
              ceph_save="/var/lib/ceph/wilco-ceph.conf.$(date +%s)"
              cp -p -- "$ceph_conf" "$ceph_save" || { rm -f -- "$ceph_new"; echo "cannot save ceph.conf" >&2; exit 1; }
              cat "$ceph_new" > "$ceph_conf" || { rm -f -- "$ceph_new"; echo "cannot write ceph.conf" >&2; exit 1; }
              rm -f -- "$ceph_new"
              echo "saved=$ceph_save"
              echo "written=$ceph_conf" ;;
          ceph-crash-list) no_arg
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              crash_out=$(LC_ALL=C timeout 20 ceph crash ls-new -f json 2>&1) || { echo "ceph crash ls-new failed on $node: $(printf '%s' "$crash_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
              echo "crash-begin"
              printf '%s\n' "$crash_out" | head -c 400000
              echo "crash-end" ;;
          ceph-crash-archive) crash_ids=$(printf '%s' "$arg" | tr ',' ' ')
              [ -n "$crash_ids" ] || refuse
              crash_count=0
              for crash_id in $crash_ids; do
                printf '%s' "$crash_id" | grep -Eq '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]{8,16}Z_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' || refuse
                crash_count=$((crash_count + 1))
              done
              [ "$crash_count" -le 50 ] || refuse
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              for crash_id in $crash_ids; do
                LC_ALL=C timeout 20 ceph crash archive "$crash_id" >/dev/null 2>&1 || { echo "cannot archive $crash_id on $node" >&2; exit 1; }
                echo "archived=$crash_id"
              done ;;
          ceph-config-get) case "$arg" in bluestore_slow_ops_warn_lifetime) ;; *) refuse ;; esac
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              cfg_out=$(LC_ALL=C timeout 20 ceph config get osd "$arg" 2>&1) || { echo "ceph config get failed on $node: $(printf '%s' "$cfg_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
              cfg_out=${cfg_out%%.*}
              printf '%s' "$cfg_out" | grep -Eq '^[0-9]{1,10}$' || { echo "unexpected value for $arg on $node" >&2; exit 1; }
              echo "value=$cfg_out" ;;
          ceph-mute) mute_code=${arg%%:*}
              mute_secs=${arg#*:}
              [ "$mute_code" != "$arg" ] || refuse
              case "$mute_code" in BLUESTORE_SLOW_OP_ALERT) ;; *) refuse ;; esac
              case "$mute_secs" in ''|*[!0-9]*|0?*) refuse ;; esac
              [ ${#mute_secs} -le 7 ] && [ "$mute_secs" -ge 60 ] && [ "$mute_secs" -le 2592000 ] || refuse
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              mute_out=$(LC_ALL=C timeout 20 ceph health mute "$mute_code" "${mute_secs}s" 2>&1) || { echo "cannot mute $mute_code on $node: $(printf '%s' "$mute_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
              echo "muted=$mute_code seconds=$mute_secs" ;;
          ceph-events-clear) ev_hours=${arg%%:*}
              ev_codes=${arg#*:}
              [ "$ev_hours" != "$arg" ] && [ -n "$ev_codes" ] && [ ${#ev_codes} -le 200 ] || refuse
              case "$ev_hours" in ''|*[!0-9]*|0*) refuse ;; esac
              [ ${#ev_hours} -le 3 ] && [ "$ev_hours" -ge 1 ] && [ "$ev_hours" -le 168 ] || refuse
              case "$ev_codes" in *[!A-Z_,]*|,*|*,|*,,*) refuse ;; esac
              for ev_code in $(printf '%s' "$ev_codes" | tr ',' ' '); do
                  case "$ev_code" in BLUESTORE_SLOW_OP_ALERT|BLUESTORE_SPURIOUS_READ_ERRORS|OSD_SLOW_PING_TIME_BACK|OSD_SLOW_PING_TIME_FRONT) ;; *) refuse ;; esac
              done
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              for ev_code in $(printf '%s' "$ev_codes" | tr ',' ' '); do
                  ev_out=$(LC_ALL=C timeout 20 ceph health mute "$ev_code" "${ev_hours}h" 2>&1) || { echo "cannot mute $ev_code on $node: $(printf '%s' "$ev_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
                  echo "muted=$ev_code hours=$ev_hours"
              done ;;
          ceph-pg-repair) printf '%s' "$arg" | grep -Eq '^[0-9]{1,4}[.][0-9a-f]{1,8}$' || refuse
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              ceph_out=$(LC_ALL=C timeout 30 ceph pg repair "$arg" 2>&1) || { echo "cannot repair $arg on $node: $(printf '%s' "$ceph_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
              echo "repair=$arg" ;;
          ceph-deep-scrub) case "$arg" in pg:*) ceph_kind=pg; ceph_target=${arg#pg:} ;; pool:*) ceph_kind=pool; ceph_target=${arg#pool:} ;; *) refuse ;; esac
              if [ "$ceph_kind" = pg ]; then printf '%s' "$ceph_target" | grep -Eq '^[0-9]{1,4}[.][0-9a-f]{1,8}$' || refuse
              else printf '%s' "$ceph_target" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || refuse; fi
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              ceph_flags=$(LC_ALL=C timeout 20 ceph osd dump 2>/dev/null | grep -m1 '^flags' || true)
              case "$ceph_flags" in *nodeep-scrub*) echo "refused: nodeep-scrub is set on $node" >&2; exit 3 ;; *noscrub*) echo "refused: noscrub is set on $node" >&2; exit 3 ;; esac
              if [ "$ceph_kind" = pg ]; then ceph_out=$(LC_ALL=C timeout 30 ceph pg deep-scrub "$ceph_target" 2>&1)
              else ceph_out=$(LC_ALL=C timeout 30 ceph osd pool deep-scrub "$ceph_target" 2>&1); fi || { echo "cannot scrub $ceph_target on $node: $(printf '%s' "$ceph_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
              echo "scrub=$ceph_kind:$ceph_target" ;;
          ceph-pool-quota) ceph_pool=${arg%%:*}
              ceph_bytes=${arg#*:}
              [ "$ceph_pool" != "$arg" ] || refuse
              printf '%s' "$ceph_pool" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || refuse
              case "$ceph_bytes" in ''|*[!0-9]*) refuse ;; esac
              [ ${#ceph_bytes} -le 16 ] && [ "$ceph_bytes" -le 1125899906842624 ] || refuse
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              ceph_out=$(LC_ALL=C timeout 30 ceph osd pool set-quota "$ceph_pool" max_bytes "$ceph_bytes" 2>&1) || { echo "cannot set quota of $ceph_pool on $node: $(printf '%s' "$ceph_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
              echo "quota=$ceph_pool:$ceph_bytes" ;;
          ceph-pool-quotas) no_arg
              command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
              ceph_list=$(LC_ALL=C timeout 20 ceph osd pool ls detail 2>/dev/null) || { echo "cannot read pools on $node" >&2; exit 1; }
              echo "quotas-begin"
              printf '%s\n' "$ceph_list" | sed -n "s/^pool [0-9]* '\([^']*\)'.* max_bytes \([0-9][0-9]*\).*/quota=\1:\2/p"
              echo "quotas-end" ;;
          run-readonly) [ ${#arg} -le 400 ] || refuse
              case "$arg" in ''|*[!A-Za-z0-9._/@:=+,-]*|,*|*,|*,,*) refuse ;; esac
              # ro-check-begin
              ro_one() { ro_v=$1; shift; for ro_o in "$@"; do [ "$ro_v" = "$ro_o" ] && return 0; done; return 1; }
              ro_re() { printf '%s' "$1" | grep -Eq "$2"; }
              ro_path() { case "$1" in /*) ;; *) return 1 ;; esac
                [ ${#1} -le 200 ] || return 1
                ro_re "$1" '^/[A-Za-z0-9._/@:+-]*$' || return 1
                case "$1" in *//*) return 1 ;; esac
                case "$1/" in */../*|*/./*) return 1 ;; esac
                return 0; }
              ro_cat() { ro_path "$1" || return 1
                ro_ok=0
                case "$1" in /var/log/*|/proc/cpuinfo|/proc/meminfo|/proc/loadavg|/proc/uptime|/proc/version|/proc/mounts|/proc/diskstats) ro_ok=1 ;; esac
                case "$1" in /proc/partitions|/proc/mdstat|/proc/swaps|/proc/vmstat|/proc/stat|/proc/filesystems|/proc/interrupts|/proc/modules) ro_ok=1 ;; esac
                case "$1" in /proc/cmdline|/proc/pressure/*|/proc/net/dev|/proc/net/route|/proc/net/snmp|/proc/net/bonding/*|/proc/sys/*) ro_ok=1 ;; esac
                case "$1" in /proc/spl/kstat/zfs/*|/etc/hostname|/etc/hosts|/etc/os-release|/etc/debian_version|/etc/lsb-release) ro_ok=1 ;; esac
                case "$1" in /etc/redhat-release|/etc/issue|/etc/timezone|/etc/resolv.conf|/etc/nsswitch.conf|/etc/group) ro_ok=1 ;; esac
                case "$1" in /etc/network/interfaces|/etc/network/interfaces.d/*|/etc/sysconfig/network-scripts/ifcfg-*) ro_ok=1 ;; esac
                case "$1" in /etc/apt/sources.list|/etc/apt/sources.list.d/*|/etc/sysctl.conf|/etc/sysctl.d/*|/etc/modprobe.d/*) ro_ok=1 ;; esac
                case "$1" in /etc/modules|/etc/default/grub|/etc/kernel/cmdline|/etc/systemd/journald.conf|/etc/systemd/timesyncd.conf) ro_ok=1 ;; esac
                case "$1" in /etc/chrony/chrony.conf|/etc/chrony.conf|/etc/ntp.conf|/etc/security/limits.conf|/etc/docker/daemon.json) ro_ok=1 ;; esac
                case "$1" in /etc/ceph/ceph.conf|/etc/corosync/corosync.conf|/etc/pve/storage.cfg|/etc/pve/datacenter.cfg) ro_ok=1 ;; esac
                case "$1" in /etc/pve/corosync.conf|/etc/pve/ceph.conf|/etc/pve/replication.cfg|/etc/pve/jobs.cfg|/etc/pve/vzdump.cron) ro_ok=1 ;; esac
                case "$1" in /etc/pve/.version|/etc/pve/.members|/etc/pve/ha/*|/etc/pve/firewall/*|/etc/pve/nodes/*/host.fw) ro_ok=1 ;; esac
                case "$1" in /etc/pve/sdn/zones.cfg|/etc/pve/sdn/vnets.cfg|/etc/pve/sdn/subnets.cfg) ro_ok=1 ;; esac
                [ $ro_ok -eq 1 ] || return 1
                ro_low=$(printf '%s' "$1" | tr 'A-Z' 'a-z')
                case "$ro_low" in *shadow*|*sudoers*|*/priv/*|*/ssh/*|*/.ssh*|*key*|*secret*|*token*|*passw*|*credential*|*environ*|*kcore*|*kmsg*|*-maint*) return 1 ;; esac
                case "$ro_low" in *psk*|*wireguard*|*wpa_supplicant*|*system-connections*|*openvpn*|*/private*|*debian.cnf*) return 1 ;; esac
                case "$ro_low" in *.pem|*.p12|*.pfx|*/mem) return 1 ;; esac
                return 0; }
              ro_unit() { ro_re "$1" '^[A-Za-z0-9][A-Za-z0-9@._:-]{0,99}$'; }
              ro_check() { ro_where=$1; shift
                [ $# -ge 1 ] || return 1
                for ro_a in "$@"; do ro_re "$ro_a" '^[A-Za-z0-9._/@:=+-]+$' || return 1; done
                ro_tool=$1; shift
                case "$ro_tool" in ceph|qm|pct|pvecm|zpool) [ "$ro_where" = host ] || return 1 ;; esac
                case "$ro_tool" in
                  cat) [ $# -eq 1 ] && ro_cat "$1" ;;
                  ls) [ $# -le 2 ] || return 1
                    ro_opt=0; ro_pth=0
                    for ro_a in "$@"; do
                      if ro_one "$ro_a" -l -a -la -al -lh -hl -lah -alh -lha -1 -d -ld; then [ $ro_opt -eq 0 ] || return 1; ro_opt=1
                      else [ $ro_pth -eq 0 ] && ro_path "$ro_a" || return 1; ro_pth=1; fi
                    done
                    return 0 ;;
                  df) [ $# -eq 0 ] || { [ $# -eq 1 ] && ro_one "$1" -h -hT -Th -T -i -ih -hi; } ;;
                  du) [ $# -eq 2 ] && ro_one "$1" -sh -hs -s && ro_path "$2" ;;
                  free) [ $# -eq 0 ] || { [ $# -eq 1 ] && ro_one "$1" -h -m -g -k -b; } ;;
                  uptime) [ $# -eq 0 ] || { [ $# -eq 1 ] && [ "$1" = -p ]; } ;;
                  ip) [ $# -eq 1 ] && ro_one "$1" a addr route ;;
                  ss) [ $# -eq 1 ] && ro_one "$1" -tlnp -tulnp -tulpn -ltnp -lntp -tlpn ;;
                  lsblk) [ $# -eq 0 ] || { [ $# -eq 1 ] && [ "$1" = -f ]; } ;;
                  dmesg) [ $# -eq 0 ] || { [ $# -eq 1 ] && [ "$1" = -T ]; } ;;
                  systemctl) [ $# -ge 2 ] && [ $# -le 3 ] && [ "$1" = status ] || return 1
                    shift; ro_u=0; ro_np=0
                    for ro_a in "$@"; do
                      if [ "$ro_a" = --no-pager ]; then [ $ro_np -eq 0 ] || return 1; ro_np=1
                      else [ $ro_u -eq 0 ] && ro_unit "$ro_a" || return 1; ro_u=1; fi
                    done
                    [ $ro_u -eq 1 ] ;;
                  journalctl) ro_np=0; ro_n=0; ro_u=0; ro_b=0; ro_k=0; ro_p=0
                    while [ $# -gt 0 ]; do
                      case "$1" in
                        --no-pager) [ $ro_np -eq 0 ] || return 1; ro_np=1 ;;
                        -b) [ $ro_b -eq 0 ] || return 1; ro_b=1 ;;
                        -k) [ $ro_k -eq 0 ] || return 1; ro_k=1 ;;
                        -n) [ $ro_n -eq 0 ] && [ $# -ge 2 ] || return 1; shift
                          ro_re "$1" '^[1-9][0-9]{0,2}$' && [ "$1" -le 500 ] || return 1; ro_n=1 ;;
                        -u) [ $ro_u -eq 0 ] && [ $# -ge 2 ] || return 1; shift; ro_unit "$1" || return 1; ro_u=1 ;;
                        -p) [ $ro_p -eq 0 ] && [ $# -ge 2 ] || return 1; shift
                          ro_one "$1" 0 1 2 3 4 5 6 7 emerg alert crit err warning notice info debug || return 1; ro_p=1 ;;
                        *) return 1 ;;
                      esac
                      shift
                    done
                    [ $ro_np -eq 1 ] && [ $ro_n -eq 1 ] ;;
                  ceph) case "$*" in -s|status|health|'health detail'|'osd tree') return 0 ;; *) return 1 ;; esac ;;
                  qm|pct) { [ $# -eq 1 ] && [ "$1" = list ]; } || { [ $# -eq 2 ] && ro_one "$1" config status && ro_re "$2" '^[1-9][0-9]{0,8}$'; } ;;
                  pvecm) [ $# -eq 1 ] && [ "$1" = status ] ;;
                  zpool) [ $# -ge 1 ] && [ "$1" = status ] && { [ $# -eq 1 ] || { [ $# -eq 2 ] && ro_re "$2" '^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$'; }; } ;;
                  *) return 1 ;;
                esac
              }
              # ro-check-end
              ro_ifs=$IFS; IFS=,; set -- $arg; IFS=$ro_ifs
              ro_place=$1; ro_vm=
              case "$ro_place" in host) ;; ct[1-9]*|vm[1-9]*) ro_vm=${ro_place#??}; ro_re "$ro_vm" '^[1-9][0-9]{0,8}$' || refuse ;; *) refuse ;; esac
              ro_where=guest; [ "$ro_place" = host ] && ro_where=host
              shift
              ro_check "$ro_where" "$@" || refuse
              ro_rcfile=$(mktemp)
              {
                ro_rc=0
                case "$ro_place" in
                  host) LC_ALL=C timeout 20 "$@" </dev/null 2>&1 || ro_rc=$? ;;
                  ct*) LC_ALL=C timeout 25 pct exec "$ro_vm" -- "$@" </dev/null 2>&1 || ro_rc=$? ;;
                  vm*) LC_ALL=C timeout 30 qm guest exec "$ro_vm" --timeout 20 -- "$@" 2>&1 </dev/null | python3 -c 'import json, sys; raw = sys.stdin.read(); r = json.loads(raw) if raw.lstrip().startswith("{") else None; sys.stdout.write(raw if r is None else r.get("out-data", "") + r.get("err-data", "")); sys.exit(125 if r is None else (int(r.get("exitcode", 0)) if r.get("exited") else 124))' || ro_rc=$? ;;
                esac
                echo "$ro_rc" > "$ro_rcfile"
              } | if [ "$1" = dmesg ]; then tail -c 65536; else head -c 65536; fi
              printf '\nwilco-exit=%s\n' "$(cat "$ro_rcfile" 2>/dev/null || echo 125)"
              rm -f "$ro_rcfile" ;;
  # PBS service restarted (Health: silent PBS), only on a host that carries proxmox-backup-proxy; nothing else.
  pbs-service-restart) no_arg
    systemctl cat proxmox-backup-proxy.service >/dev/null 2>&1 || { echo "proxmox-backup-proxy absent on $node" >&2; exit 3; }
    systemctl restart proxmox-backup proxmox-backup-proxy; echo restarted=proxmox-backup-proxy ;;
  ceph-upgrade) no_arg
    ceph_pkgs=$(dpkg-query -W -f='${db:Status-Abbrev} ${Package}\n' 'ceph' 'ceph-*' 'libcephfs*' 'librados*' 'libradosstriper*' 'librbd*' 'librgw*' 'python3-ceph*' 'python3-cephfs' 'python3-rados' 'python3-rbd' 'python3-rgw' 2>/dev/null | awk '$1 == "ii" { print $2 }' | sort -u | tr '\n' ' ')
    [ -n "$ceph_pkgs" ] || { echo "no ceph package installed on $node" >&2; exit 3; }
    ceph_unit=wilco-ceph-upgrade.service
    systemctl is-active --quiet "$ceph_unit" || apt_ready >&2
    journalctl -f -n 0 -o cat -u "$ceph_unit" &
    follow=$!
    status=0
    if systemctl is-active --quiet "$ceph_unit"; then
      echo "ceph upgrade already running: waiting for its end"
      while systemctl is-active --quiet "$ceph_unit"; do sleep 2; done
      if systemctl is-failed --quiet "$ceph_unit"; then status=1; fi
    else
      systemctl reset-failed "$ceph_unit" >/dev/null 2>&1 || true
      systemd-run --unit="$ceph_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive \
        sh -c "apt-get update && apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install --only-upgrade $ceph_pkgs" || status=$?
    fi
    sleep 1
    kill "$follow" 2>/dev/null || true
    [ "$status" -eq 0 ] || { echo "ceph upgrade failed (code $status): journalctl -u $ceph_unit" >&2; exit "$status"; } ;;
  # Reads: boot-facts, dmi-memory, vhost-facts, ceph-ok-to-stop; writes:
  # kernel-purge, ceph-mds-fail, ct-features. An unreadable part gives ? or nothing, never a failure (except refuse).
  boot-facts) no_arg
    bf_run=$(uname -r 2>/dev/null || true)
    echo "running=${bf_run:-?}"
    if [ -d /sys/firmware/efi ]; then bf_efi=1; else bf_efi=0; fi
    echo "efi=$bf_efi"
    LC_ALL=C timeout 10 df -Pk /boot 2>/dev/null | awk 'NR == 2 { print "boot-free=" $4; print "boot-total=" $2; f = 1 } END { if (!f) { print "boot-free=?"; print "boot-total=?" } }' || true
    bf_mnt=$(LC_ALL=C timeout 10 df -P /boot 2>/dev/null | awk 'NR == 2 { print $6 }' || true)
    if [ "$bf_mnt" = /boot ]; then echo boot-own=1; else echo boot-own=0; fi
    LC_ALL=C timeout 20 dpkg-query -W -f='${db:Status-Abbrev} ${Package}\n' 'proxmox-kernel-*-pve*' 'pve-kernel-*-pve*' 2>/dev/null | awk '$1 ~ /^i/ { print "kernel=" $2 }' || true
    bf_new=$(LC_ALL=C timeout 10 find /boot -maxdepth 1 -name 'vmlinuz-*-pve' 2>/dev/null | sed 's|.*/vmlinuz-||' | sort -V | tail -n 1 || true)
    bf_size=0
    if [ -n "$bf_new" ]; then
      bf_size=$(LC_ALL=C timeout 10 du -k "/boot/vmlinuz-$bf_new" "/boot/initrd.img-$bf_new" 2>/dev/null | awk '{ s += $1 } END { print s + 0 }' || true)
    fi
    echo "kernel-size=${bf_size:-0}"
    # Pins of proxmox-boot-tool, read like kernel-purge: pin=<version> (kept by the purge), pin=? if unreadable.
    for bf_f in /etc/kernel/proxmox-boot-pin /etc/kernel/next-boot-pin; do
      [ -e "$bf_f" ] || continue
      bf_pin=$(awk '{ sub(/#.*/, ""); gsub(/^[ \t]+|[ \t]+$/, "") } $0 != "" { print; exit }' "$bf_f" 2>/dev/null) && [ -f "$bf_f" ] || bf_pin='?'
      case "$bf_pin" in '') continue ;; *[!A-Za-z0-9.+~-]*) bf_pin='?' ;; esac
      echo "pin=$bf_pin"
    done
    if command -v proxmox-boot-tool >/dev/null 2>&1 && [ -s /etc/kernel/proxmox-boot-uuids ]; then echo pbt=1; else echo pbt=0; fi
    bf_uuids=$(cat /etc/kernel/proxmox-boot-uuids 2>/dev/null || true)
    # FAT32 read without mounting it: bytes per sector (11), sectors per cluster (13), FSInfo sector (48), signature (484), free clusters (488).
    bf_u() { LC_ALL=C timeout 5 dd if="$1" bs=1 skip="$2" count="$3" 2>/dev/null | od -An -tu"$3" | tr -d ' \n' || true; }
    LC_ALL=C timeout 10 lsblk -bnPo PATH,PARTTYPE,UUID,SIZE,MOUNTPOINT 2>/dev/null \
      | awk -F'"' 'tolower($4) == "c12a7328-f81f-11d2-ba4b-00a0c93ec93b" { print $2, ($6 == "" ? "-" : $6), ($8 == "" ? 0 : $8), ($10 == "" ? "-" : $10) }' \
      | while read -r bf_dev bf_uuid bf_bytes bf_mp; do
      [ -n "$bf_dev" ] || continue
      case "$bf_bytes" in ''|*[!0-9]*) bf_total='?' ;; *) bf_total=$((bf_bytes / 1024)) ;; esac
      bf_free='?'
      if [ "$bf_mp" != - ]; then
        bf_free=$(LC_ALL=C timeout 10 df -Pk "$bf_mp" 2>/dev/null | awk 'NR == 2 { print $4 }' || true)
        case "$bf_free" in ''|*[!0-9]*) bf_free='?' ;; esac
      else
        bf_bps=$(bf_u "$bf_dev" 11 2)
        bf_spc=$(bf_u "$bf_dev" 13 1)
        bf_fsi=$(bf_u "$bf_dev" 48 2)
        case "$bf_bps:$bf_spc:$bf_fsi" in
          512:*|1024:*|2048:*|4096:*)
            case "$bf_spc:$bf_fsi" in
              *[!0-9:]*|:*|*:|0:*|*:0) ;;
              *)
                bf_sig=$(bf_u "$bf_dev" $((bf_fsi * bf_bps + 484)) 4)
                bf_fc=$(bf_u "$bf_dev" $((bf_fsi * bf_bps + 488)) 4)
                if [ "$bf_sig" = 1631679090 ]; then
                  case "$bf_fc" in ''|*[!0-9]*|4294967295) ;; *) bf_free=$((bf_fc * bf_spc * bf_bps / 1024)) ;; esac
                fi ;;
            esac ;;
        esac
      fi
      bf_tr=0
      if [ "$bf_uuid" != - ] && printf '%s\n' "$bf_uuids" | grep -qixF -- "$bf_uuid"; then bf_tr=1; fi
      echo "esp=$bf_dev uuid=$bf_uuid total=$bf_total free=$bf_free mounted=$bf_mp tracked=$bf_tr"
    done || true
    if [ "$bf_efi" = 1 ] && command -v efibootmgr >/dev/null 2>&1; then
      echo efibootmgr-begin
      LC_ALL=C timeout 10 efibootmgr 2>/dev/null | head -n 40 || true
      echo efibootmgr-end
    fi
    # ZFS ARC (zfs module loaded): size, maximum and minimum in force (arcstats), module values, RAM, zfs_arc_max of the files
    # in /etc/modprobe.d, root file system, size of the pools. Without the module: zfs=0. Unreadable: ? (never a failure).
    if [ -d /sys/module/zfs ]; then
      echo zfs=1
      za_num() { case "$1" in ''|*[!0-9]*) echo '?' ;; *) echo "$1" ;; esac; }
      za_stats=$(LC_ALL=C timeout 5 cat /proc/spl/kstat/zfs/arcstats 2>/dev/null || true)
      for za_k in size c_max c_min; do
        za_v=$(printf '%s\n' "$za_stats" | awk -v k="$za_k" '$1 == k { print $3; exit }' || true)
        echo "arc-$(printf '%s' "$za_k" | tr _ -)=$(za_num "$za_v")"
      done
      echo "arc-param-max=$(za_num "$(cat /sys/module/zfs/parameters/zfs_arc_max 2>/dev/null || true)")"
      echo "arc-param-min=$(za_num "$(cat /sys/module/zfs/parameters/zfs_arc_min 2>/dev/null || true)")"
      echo "mem-total-kb=$(za_num "$(awk '$1 == "MemTotal:" { print $2; exit }' /proc/meminfo 2>/dev/null || true)")"
      set +f
      for za_f in /etc/modprobe.d/*.conf; do
        set -f
        [ -f "$za_f" ] || continue
        for za_v in $(sed -n 's/^[[:space:]]*options[[:space:]][[:space:]]*zfs[[:space:]].*zfs[-_]arc[-_]max=\([^[:space:]]*\).*/\1/p' "$za_f" 2>/dev/null || true); do
          echo "arc-conf=$(za_num "$za_v") $za_f"
        done
      done
      set -f
      za_fs=$(LC_ALL=C timeout 10 findmnt -n -o FSTYPE / 2>/dev/null || true)
      [ -n "$za_fs" ] || za_fs=$(awk '$2 == "/" { t = $3 } END { print t }' /proc/mounts 2>/dev/null || true)
      case "$za_fs" in ''|*[!a-z0-9._-]*) za_fs='?' ;; esac
      echo "root-fs=$za_fs"
      if command -v zpool >/dev/null 2>&1; then
        # zpool list in a detached subshell, waited for 12 s at most: a stuck pool (zpool frozen in the kernel, which timeout cannot
        # kill) never holds boot-facts back. Unreadable or too long: zpool-size=? (no alert without the size of the pools).
        za_dir=$(mktemp -d 2>/dev/null || true)
        if [ -n "$za_dir" ] && [ -d "$za_dir" ]; then
          ( if LC_ALL=C timeout -k 2 10 zpool list -Hp -o size > "$za_dir/part" 2>/dev/null; then mv -f "$za_dir/part" "$za_dir/done"; else : > "$za_dir/failed"; fi ) </dev/null >/dev/null 2>&1 &
          za_n=0
          while [ ! -e "$za_dir/done" ] && [ ! -e "$za_dir/failed" ] && [ "$za_n" -lt 120 ]; do sleep 0.1; za_n=$((za_n + 1)); done
          if [ -e "$za_dir/done" ]; then
            awk '{ if ($1 ~ /^[0-9]+$/) print "zpool-size=" $1; else print "zpool-size=?" }' "$za_dir/done" 2>/dev/null || echo 'zpool-size=?'
          else
            echo 'zpool-size=?'
          fi
          rm -f "$za_dir/part" "$za_dir/done" "$za_dir/failed" 2>/dev/null || true
          rmdir "$za_dir" 2>/dev/null || true
        else
          echo 'zpool-size=?'
        fi
      fi
    else
      echo zfs=0
    fi
    echo boot-facts-end ;;
  # Purge of the old kernels: never the running one, the most recent one or the one pinned by proxmox-boot-tool
  # (kernel pin, and pin of the next boot: files read by "kernel list"); unreadable pin = nothing purged, reason on stderr.
  # List: each installed kernel package of a version that is not kept, plus each series package (proxmox-kernel-X.Y) whose series
  # is not the one of any kept version (on a node upgraded from series to series, it holds its kernel: autoremove offers nothing).
  # Required: a package of the list that an installed package outside the list depends on (Depends, Pre-Depends, each alternative) stays
  # (proxmox-default-kernel keeps the package of its series, a series package keeps its kernel): "kept=" line, the rest goes.
  # Guard: apt-get -s -y purge of the list; if apt would remove or install another package, would remove nothing, or the simulation
  # fails = nothing purged, reason on stderr. Then apt-get purge of the list only, detached like upgrade.
  kernel-purge) no_arg
    kp_pkgs() { LC_ALL=C timeout 30 dpkg-query -W -f='${db:Status-Abbrev} ${Package}\n' 'proxmox-kernel-*' 'pve-kernel-*' 2>/dev/null | awk '$1 ~ /^i/ { print $2 }' || true; }
    kp_list() { kp_pkgs | grep -E '^(proxmox|pve)-kernel-[0-9][A-Za-z0-9.+~-]*-pve(-signed)?$' || true; }
    kp_metas() { kp_pkgs | grep -E '^(proxmox|pve)-kernel-[0-9]+\.[0-9]+$' || true; }
    kp_ver() { sed -e 's/^proxmox-kernel-//' -e 's/^pve-kernel-//' -e 's/-signed$//'; }
    kp_ser() { sed -n 's/^\([0-9][0-9]*\.[0-9][0-9]*\).*/\1/p'; }
    kp_all=$(kp_list)
    kp_run=$(uname -r 2>/dev/null || true)
    [ -n "$kp_run" ] || { echo "running kernel unreadable on $node" >&2; exit 3; }
    kp_pins=''
    for kp_f in /etc/kernel/proxmox-boot-pin /etc/kernel/next-boot-pin; do
      [ -e "$kp_f" ] || continue
      kp_pin=$(awk '{ sub(/#.*/, ""); gsub(/^[ \t]+|[ \t]+$/, "") } $0 != "" { print; exit }' "$kp_f" 2>/dev/null) && [ -f "$kp_f" ] \
        || { echo "kernel pin unreadable on $node ($kp_f): nothing purged" >&2; exit 3; }
      case "$kp_pin" in *[!A-Za-z0-9.+~-]*) echo "kernel pin unreadable on $node ($kp_f): nothing purged" >&2; exit 3 ;; esac
      kp_pins="$kp_pins $kp_pin"
    done
    kp_keep() { [ "$1" = "$kp_run" ] || [ "$1" = "$kp_newv" ] || case "$kp_pins " in *" $1 "*) true ;; *) false ;; esac; }
    kp_newv=$(printf '%s\n' "$kp_all" | kp_ver | sort -V | tail -n 1)
    kp_kser=''
    for kp_v in $kp_run $kp_newv $kp_pins; do kp_kser="$kp_kser $(printf '%s\n' "$kp_v" | kp_ser)"; done
    kp_rm=''
    for kp_p in $kp_all; do
      kp_v=$(printf '%s\n' "$kp_p" | kp_ver)
      if kp_keep "$kp_v"; then continue; fi
      case "$kp_p" in *[!A-Za-z0-9.+~-]*) continue ;; esac
      case " $kp_rm " in *" $kp_p "*) continue ;; esac
      kp_rm="$kp_rm $kp_p"
    done
    for kp_p in $(kp_metas); do
      case "$kp_p" in *[!A-Za-z0-9.+~-]*) continue ;; esac
      case "$kp_kser " in *" ${kp_p##*-} "*) continue ;; esac
      case " $kp_rm " in *" $kp_p "*) continue ;; esac
      kp_rm="$kp_rm $kp_p"
    done
    kp_deps=$(LC_ALL=C timeout 30 dpkg-query -W -f='${db:Status-Abbrev}\t${Package}\t${Pre-Depends}, ${Depends}\n' 2>/dev/null | awk -F'\t' '$1 ~ /^i/ { print $2 "\t" $3 }' || true)
    while [ -n "$kp_rm" ]; do
      kp_req=$(printf '%s\n' "$kp_deps" | awk -F'\t' -v rm="$kp_rm " '
        index(rm, " " $1 " ") { next }
        { n = split($2, d, /[,|]/)
          for (i = 1; i <= n; i++) {
            p = d[i]; sub(/\(.*/, "", p); sub(/:.*/, "", p); gsub(/[ \t]/, "", p)
            if (p == "") continue
            b = p; sub(/-signed$/, "", b)
            if (index(rm, " " p " ")) print p
            if (index(rm, " " b " ")) print b
            if (index(rm, " " b "-signed ")) print b "-signed"
          } }' | sort -u | tr '\n' ' ')
      [ -n "$kp_req" ] || break
      kp_new=''
      for kp_p in $kp_rm; do
        case " $kp_req" in *" $kp_p "*) echo "kept=$kp_p (required by an installed package)" ;; *) kp_new="$kp_new $kp_p" ;; esac
      done
      kp_rm=$kp_new
    done
    if [ -n "$kp_rm" ]; then
      kp_sim=$(LC_ALL=C timeout 120 apt-get -s -y purge $kp_rm 2>&1) \
        || { echo "kernel purge refused: apt simulation failed on $node" >&2; printf '%s\n' "$kp_sim" | tail -n 20 >&2; exit 3; }
      kp_extra=''
      kp_add=''
      kp_seen=0
      for kp_p in $(printf '%s\n' "$kp_sim" | awk '$1 == "Remv" || $1 == "Purg" { sub(/:.*/, "", $2); print $2 } $1 == "Inst" { sub(/:.*/, "", $2); print "+" $2 }'); do
        case "$kp_p" in +*) kp_add="$kp_add ${kp_p#+}"; continue ;; esac
        case " $kp_rm " in *" $kp_p "*) kp_seen=$((kp_seen + 1)) ;; *) kp_extra="$kp_extra $kp_p" ;; esac
      done
      [ -z "$kp_extra" ] || { echo "kernel purge refused: apt would also remove$kp_extra" >&2; exit 3; }
      [ -z "$kp_add" ] || { echo "kernel purge refused: apt would install$kp_add" >&2; exit 3; }
      [ "$kp_seen" -gt 0 ] || { echo "kernel purge refused: apt simulation lists no removal on $node" >&2; printf '%s\n' "$kp_sim" | tail -n 20 >&2; exit 3; }
    fi
    for kp_p in $kp_all; do
      kp_v=$(printf '%s\n' "$kp_p" | kp_ver)
      if kp_keep "$kp_v"; then LC_ALL=C timeout 60 apt-mark manual "$kp_p" >/dev/null 2>&1 || true; fi
    done
    if [ -z "$kp_rm" ]; then
      echo purged=0
    else
      kp_unit=wilco-kernel-purge.service
      journalctl -f -n 0 -o cat -u "$kp_unit" &
      kp_follow=$!
      kp_status=0
      if systemctl is-active --quiet "$kp_unit"; then
        echo "kernel purge already running: waiting for its end"
        while systemctl is-active --quiet "$kp_unit"; do sleep 2; done
        if systemctl is-failed --quiet "$kp_unit"; then kp_status=1; fi
      else
        systemctl reset-failed "$kp_unit" >/dev/null 2>&1 || true
        systemd-run --unit="$kp_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive \
          sh -c "apt-get -y purge$kp_rm && if command -v proxmox-boot-tool >/dev/null 2>&1; then proxmox-boot-tool refresh || echo 'proxmox-boot-tool refresh failed' >&2; fi" || kp_status=$?
      fi
      sleep 1
      kill "$kp_follow" 2>/dev/null || true
      [ "$kp_status" -eq 0 ] || { echo "kernel purge failed (code $kp_status): journalctl -u $kp_unit" >&2; exit "$kp_status"; }
      kp_after=" $(kp_pkgs | tr '\n' ' ') "
      kp_n=0
      for kp_p in $kp_rm; do
        case "$kp_after" in *" $kp_p "*) continue ;; esac
        echo "removed=$kp_p"
        case "$kp_p" in *-pve|*-pve-signed) kp_n=$((kp_n + 1)) ;; esac
      done
      echo "purged=$kp_n"
    fi
    echo "kernels-left=$(kp_list | grep -c . || true)"
    LC_ALL=C timeout 10 df -Pk /boot 2>/dev/null | awk 'NR == 2 { print "boot-free=" $4; f = 1 } END { if (!f) print "boot-free=?" }' || true ;;
  # Memory modules (slot, size, type, speed); serial numbers never returned.
  dmi-memory) no_arg
    command -v dmidecode >/dev/null 2>&1 || { echo "dmidecode missing on $node" >&2; exit 3; }
    echo dmi-begin
    LC_ALL=C timeout 15 dmidecode -t memory 2>/dev/null | grep -E '^(Memory Device|Physical Memory Array)$|^[[:space:]]+(Size|Locator|Bank Locator|Type|Speed|Configured Memory Speed|Number Of Devices|Form Factor):' | head -n 2000 || true
    echo dmi-end ;;
  vhost-facts) no_arg
    if [ -r /sys/module/vhost/parameters/max_mem_regions ]; then
      echo "max-mem-regions=$(tr -cd '0-9' < /sys/module/vhost/parameters/max_mem_regions)"
    else
      echo vhost-loaded=0
    fi
    if LC_ALL=C timeout 10 grep -rqs '^options[[:space:]]\{1,\}vhost[[:space:]].*max_mem_regions' /etc/modprobe.d; then echo configured=1; else echo configured=0; fi ;;
  # Ceph says whether these daemons can stop TOGETHER; an unreadable answer is never ok (exit 1).
  ceph-ok-to-stop) case "$arg" in
      osd:*) co_kind=osd; co_ids=${arg#osd:}
        printf '%s\n' "$co_ids" | grep -Eqx '(0|[1-9][0-9]{0,4})(,(0|[1-9][0-9]{0,4})){0,255}' || refuse ;;
      mon:*|mds:*) co_kind=${arg%%:*}; co_ids=${arg#*:}
        printf '%s\n' "$co_ids" | grep -Eqx '[A-Za-z0-9][A-Za-z0-9.-]{0,62}(,[A-Za-z0-9][A-Za-z0-9.-]{0,62}){0,15}' || refuse ;;
      *) refuse ;;
    esac
    command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
    co_list=$(printf '%s' "$co_ids" | tr ',' ' ')
    set +e
    co_out=$(LC_ALL=C timeout 30 ceph "$co_kind" ok-to-stop $co_list 2>&1)
    co_rc=$?
    set -e
    if [ "$co_rc" -eq 0 ]; then
      co_ok=1
    elif [ "$co_rc" -eq 16 ] || printf '%s\n' "$co_out" | grep -q EBUSY; then
      co_ok=0
    else
      echo "ceph $co_kind ok-to-stop failed on $node: $(printf '%s\n' "$co_out" | grep . | tail -n 1 | cut -c1-300)" >&2
      exit 1
    fi
    echo "kind=$co_kind"
    echo "ok-to-stop=$co_ok"
    printf '%s\n' "$co_out" | grep . | tail -n 5 | cut -c1-300 | sed 's/^/detail=/' || true ;;
  # The active MDS hands over to a standby; refused if there is none (ceph mds ok-to-stop).
  ceph-mds-fail) printf '%s\n' "$arg" | grep -Eqx '[A-Za-z0-9][A-Za-z0-9.-]{0,62}' || refuse
    command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
    if ! LC_ALL=C timeout 30 ceph mds ok-to-stop "$arg" >/dev/null 2>&1; then echo "refused: no standby MDS can take over $arg" >&2; exit 3; fi
    LC_ALL=C timeout 30 ceph mds fail "$arg" >/dev/null 2>&1 || { echo "ceph mds fail $arg failed on $node" >&2; exit 1; }
    echo "failed=$arg" ;;
  # Container features written by root (pct set --features): allowlist, mount only on a privileged container.
  ct-features) case "$arg" in *:*) ;; *) refuse ;; esac
    cf_id=${arg%%:*}
    cf_line=${arg#*:}
    printf '%s\n' "$cf_id" | grep -Eqx '[1-9][0-9]{2,8}' || refuse
    cf_mount=0
    if [ "$cf_line" != _ ]; then
      case "$cf_line" in ''|,*|*,|*,,*) refuse ;; esac
      cf_n=0
      cf_seen=' '
      for cf_part in $(printf '%s' "$cf_line" | tr ',' ' '); do
        cf_n=$((cf_n + 1))
        if printf '%s\n' "$cf_part" | grep -Eqx '(nesting|keyctl|fuse|mknod|force_rw_sys)=[01]'; then
          :
        elif printf '%s\n' "$cf_part" | grep -Eqx 'mount=(nfs|cifs)(;(nfs|cifs))?'; then
          cf_mount=1
        else
          refuse
        fi
        cf_key=${cf_part%%=*}
        case "$cf_seen" in *" $cf_key "*) refuse ;; esac
        cf_seen="$cf_seen$cf_key "
      done
      [ "$cf_n" -ge 1 ] && [ "$cf_n" -le 6 ] || refuse
    fi
    cf_conf="/etc/pve/lxc/$cf_id.conf"
    [ -f "$cf_conf" ] || { echo "no container $cf_id on $node" >&2; exit 3; }
    if [ "$cf_mount" = 1 ] && sed -n '/^\[/q;p' "$cf_conf" | grep -q '^unprivileged:[[:space:]]*1'; then
      echo "refused: mount needs a privileged container" >&2; exit 3
    fi
    if [ "$cf_line" = _ ]; then
      LC_ALL=C timeout 60 pct set "$cf_id" --delete features
    else
      LC_ALL=C timeout 60 pct set "$cf_id" --features "$cf_line"
    fi
    echo "features=$cf_line" ;;
  # Monitor database compacted (MON_DISK_LOW alert); size of store.db before and after.
  ceph-mon-compact) printf '%s\n' "$arg" | grep -Eqx '[A-Za-z0-9][A-Za-z0-9.-]{0,62}' || refuse
    command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
    cm_size() { cm_s=$(LC_ALL=C timeout 60 du -sk "/var/lib/ceph/mon/ceph-$arg/store.db" 2>/dev/null | awk 'NR == 1 { print $1 }' || true); case "$cm_s" in ''|*[!0-9]*) echo '?' ;; *) echo "$cm_s" ;; esac; }
    echo "mon-store-before=$(cm_size)"
    LC_ALL=C timeout 600 ceph tell "mon.$arg" compact >/dev/null 2>&1 || { echo "ceph tell mon.$arg compact failed on $node" >&2; exit 1; }
    echo "mon-store-after=$(cm_size)"
    echo ceph-mon-compact-end ;;
  # Maximum of the ZFS ARC (bytes, 9 to 14 digits). Everything is checked before the first write: module, RAM, c_min, one at a time
  # (lock), readable root; root on ZFS: no package or initramfs work in progress (two update-initramfs at once damage the initrd);
  # zfs_arc_max on a line continued by "\": refused, to be fixed by hand. Then: set on the module and read back in arcstats (c_max:
  # ZFS keeps in the parameter a value that it ignores), saved in /etc/modprobe.d/zfs.conf first (option replaced, other lines
  # kept), zfs_arc_max of another file then commented out as "# wilco-arc:" (its other options kept). .wilco-bak copy of
  # each file touched, the first one kept (a link stays a link; empty: no file before); written through a temporary
  # file (file permissions kept, sync) then mv; a single value read back in the folder before rebuilding the initramfs
  # (root on ZFS, systemd unit followed). Value ignored by ZFS or zfs.conf not written: previous value put back, nothing is kept.
  zfs-arc-max) printf '%s\n' "$arg" | grep -Eqx '[1-9][0-9]{8,13}' || refuse
    [ -d /sys/module/zfs ] || { echo "no zfs module on $node" >&2; exit 3; }
    zm_mem=$(awk '$1 == "MemTotal:" { print $2; exit }' /proc/meminfo 2>/dev/null || true)
    case "$zm_mem" in ''|*[!0-9]*) echo "memory unreadable on $node" >&2; exit 3 ;; esac
    [ "$arg" -lt $((zm_mem * 1024)) ] || { echo "refused: $arg bytes is not below the memory of $node" >&2; exit 3; }
    zm_stats=/proc/spl/kstat/zfs/arcstats
    zm_min=$(awk '$1 == "c_min" { print $3; exit }' "$zm_stats" 2>/dev/null || true)
    case "$zm_min" in ''|*[!0-9]*) echo "arc c_min unreadable on $node" >&2; exit 3 ;; esac
    [ "$arg" -gt "$zm_min" ] || { echo "refused: zfs_arc_max must be above the arc minimum ($zm_min bytes) on $node" >&2; exit 3; }
    zm_param=/sys/module/zfs/parameters/zfs_arc_max
    zm_dir=/etc/modprobe.d
    zm_conf=$zm_dir/zfs.conf
    zm_unit=wilco-zfs-initramfs.service
    mkdir -p /run/lock
    exec 8>/run/lock/wilco-zfs-arc
    flock -n 8 || { echo "refused: zfs_arc_max is already being set on $node" >&2; exit 3; }
    zm_fs=$(LC_ALL=C timeout 10 findmnt -n -o FSTYPE / 2>/dev/null || true)
    [ -n "$zm_fs" ] || zm_fs=$(awk '$2 == "/" { t = $3 } END { print t }' /proc/mounts 2>/dev/null || true)
    case "$zm_fs" in ''|*[!a-z0-9._-]*) echo "refused: root filesystem unreadable on $node" >&2; exit 3 ;; esac
    if [ "$zm_fs" = zfs ]; then
      command -v update-initramfs >/dev/null 2>&1 || { echo "refused: no update-initramfs on $node (root on ZFS)" >&2; exit 3; }
      if systemctl is-active --quiet "$zm_unit"; then echo "refused: the initramfs of $node is still being rebuilt, retry later" >&2; exit 3; fi
      if pgrep -x 'apt|apt-get|dpkg|unattended-upgr|update-initramf|mkinitramfs|proxmox-boot-to' >/dev/null 2>&1; then
        echo "refused: packages or initramfs busy on $node (apt, dpkg, update-initramfs or proxmox-boot-tool running), retry later" >&2; exit 3
      fi
    fi
    mkdir -p "$zm_dir"
    set +f
    for zm_f in "$zm_dir"/*.conf; do
      set -f
      [ -f "$zm_f" ] || continue
      zm_cont=$(awk '{ line = buf $0
          if (line ~ /\\\r?$/) { sub(/\\\r?$/, " ", line); buf = line; joined = 1; next }
          if (joined && line ~ /^[ \t]*options[ \t]+zfs[ \t]/ && line ~ /zfs[-_]arc[-_]max=/) bad = 1
          buf = ""; joined = 0 }
        END { print bad + 0 }' "$zm_f" 2>/dev/null || true)
      [ "$zm_cont" = 0 ] || { echo "refused: zfs_arc_max sits on a continued line (or the file is unreadable) in $zm_f on $node: edit it by hand" >&2; exit 3; }
    done
    set -f
    zm_old=$(cat "$zm_param" 2>/dev/null || true)
    zm_back() { case "$zm_old" in ''|*[!0-9]*) ;; *) printf '%s\n' "$zm_old" > "$zm_param" 2>/dev/null || true ;; esac; }
    printf '%s\n' "$arg" > "$zm_param" || { echo "cannot write $zm_param on $node: nothing changed" >&2; exit 1; }
    zm_now=$(awk '$1 == "c_max" { print $3; exit }' "$zm_stats" 2>/dev/null || true)
    if [ "$zm_now" != "$arg" ]; then
      zm_back
      echo "zfs ignored zfs_arc_max=$arg on $node (arc maximum still ${zm_now:-?} bytes): nothing changed" >&2; exit 1
    fi
    # own=1: zfs.conf, the first zfs_arc_max option takes the value (added at the end otherwise), the next ones go away.
    # own=0: other file, line commented out, its other options rewritten on a separate line.
    zm_awk='/^[ \t]*options[ \t]+zfs[ \t]/ && /zfs[-_]arc[-_]max=/ {
        rest = ""
        for (i = 3; i <= NF; i++) {
          if ($i ~ /^zfs[-_]arc[-_]max=/) { if (own == 1 && !done) { rest = rest " zfs_arc_max=" v; done = 1 } }
          else rest = rest " " $i
        }
        if (own != 1) print "# wilco-arc: " $0
        if (rest != "") print "options zfs" rest
        next
      }
      { print }
      END { if (own == 1 && !done) print "options zfs zfs_arc_max=" v }'
    zm_write() {
      if [ ! -e "$1.wilco-bak" ] && [ ! -L "$1.wilco-bak" ]; then
        if [ -e "$1" ] || [ -L "$1" ]; then cp -a "$1" "$1.wilco-bak" || return 1; else : > "$1.wilco-bak" || return 1; fi
      fi
      zm_src=/dev/null
      if [ -f "$1" ]; then zm_src=$1; cp -p "$1" "$1.wilco-new" || return 1; fi
      awk -v own="$2" -v v="$arg" "$zm_awk" "$zm_src" > "$1.wilco-new" || return 1
      [ -s "$1.wilco-new" ] || return 1
      [ -f "$1" ] || chmod 644 "$1.wilco-new" || return 1
      sync "$1.wilco-new" 2>/dev/null || true
      mv -f "$1.wilco-new" "$1"
    }
    zm_write "$zm_conf" 1 || { zm_back; echo "cannot write $zm_conf on $node: nothing kept, previous zfs_arc_max put back on the module" >&2; exit 1; }
    set +f
    for zm_f in "$zm_dir"/*.conf; do
      set -f
      [ -f "$zm_f" ] && [ "$zm_f" != "$zm_conf" ] || continue
      grep -Eq '^[[:space:]]*options[[:space:]]+zfs[[:space:]].*zfs[-_]arc[-_]max=' "$zm_f" 2>/dev/null || continue
      zm_write "$zm_f" 0 || { echo "cannot write $zm_f on $node: zfs_arc_max applied and written to $zm_conf, but $zm_f still sets its own value (initramfs not rebuilt)" >&2; exit 1; }
      echo "commented=$zm_f"
    done
    set -f
    sync "$zm_dir" 2>/dev/null || true
    zm_seen=
    set +f
    for zm_f in "$zm_dir"/*.conf; do
      set -f
      [ -f "$zm_f" ] || continue
      for zm_v in $(sed -n 's/^[[:space:]]*options[[:space:]][[:space:]]*zfs[[:space:]].*zfs[-_]arc[-_]max=\([^[:space:]]*\).*/\1/p' "$zm_f" 2>/dev/null || true); do
        zm_seen="$zm_seen $zm_f=$zm_v"
      done
    done
    set -f
    [ "$zm_seen" = " $zm_conf=$arg" ] || { echo "unexpected zfs_arc_max left in $zm_dir on $node:$zm_seen (applied on the module; check these files before a reboot; initramfs not rebuilt)" >&2; exit 1; }
    if [ "$zm_fs" = zfs ]; then
      systemctl reset-failed "$zm_unit" >/dev/null 2>&1 || true
      journalctl -f -n 0 -o cat -u "$zm_unit" 8>&- &
      zm_follow=$!
      zm_status=0
      systemd-run --unit="$zm_unit" --wait --quiet update-initramfs -u -k all || zm_status=$?
      sleep 1
      kill "$zm_follow" 2>/dev/null || true
      [ "$zm_status" -eq 0 ] || { echo "update-initramfs failed (code $zm_status) on $node: zfs_arc_max applied and written to $zm_conf, initramfs not updated (journalctl -u $zm_unit)" >&2; exit 1; }
      zm_init=updated
    else
      zm_init=skipped
    fi
    echo "arc-max=$zm_now"
    echo "persisted=$zm_conf"
    echo "initramfs=$zm_init"
    echo "arc-size=$(awk '$1 == "size" { print $3; exit }' "$zm_stats" 2>/dev/null || true)" ;;
  # CRUSH rules of the Ceph page. Names: a letter or a digit, then letters, digits, . _ - (64 at most).
  crush-rule-new) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}:[A-Za-z0-9][A-Za-z0-9_.-]{0,63}:[a-z][a-z0-9_]{0,31}:(_|[a-z0-9][a-z0-9_]{0,15})$' || refuse
    cr_name=${arg%%:*}; cr_rest=${arg#*:}; cr_root=${cr_rest%%:*}; cr_rest=${cr_rest#*:}; cr_type=${cr_rest%%:*}; cr_class=${cr_rest#*:}
    [ "$cr_class" != _ ] || cr_class=
    case "$cr_name" in wilco_sites_*|wilco_hosts_*) echo "reserved rule name" >&2; exit 3 ;; esac
    if ceph osd crush rule ls | grep -qxF -- "$cr_name"; then echo "rule $cr_name exists" >&2; exit 3; fi
    ceph osd crush rule create-replicated "$cr_name" "$cr_root" "$cr_type" ${cr_class:+"$cr_class"}
    echo "rule=$cr_name" ;;
  crush-rule-rm) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' || refuse
    [ "$arg" != replicated_rule ] || { echo "default rule kept" >&2; exit 3; }
    ceph osd crush rule rm "$arg"
    echo "removed=$arg" ;;
  crush-rule-rename) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}:[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' || refuse
    cr_from=${arg%%:*}; cr_to=${arg#*:}
    # Only use: the temporary rule of a change takes its name back (x-new to x; long name: first 60 characters).
    case "$cr_from" in *-new) ;; *) refuse ;; esac
    case "$cr_to" in "${cr_from%-new}"*) ;; *) refuse ;; esac
    case "$cr_to" in replicated_rule|wilco_sites_*|wilco_hosts_*) refuse ;; esac
    if ceph osd crush rule ls | grep -qxF -- "$cr_to"; then echo "rule $cr_to exists" >&2; exit 3; fi
    ceph osd crush rule rename "$cr_from" "$cr_to"
    echo "renamed=$cr_to" ;;
  # Free up space (Ceph). Pools: letters, digits, . _ - (64 at most).
  ceph-space) no_arg
    command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
    echo ceph-space-begin
    set +f
    cs_dirs=$(for cs_dir in /var/lib/ceph/mon/ceph-*; do [ ! -d "$cs_dir/store.db" ] || echo "$cs_dir"; done)
    set -f
    for cs_dir in $cs_dirs; do
      cs_kb=$(LC_ALL=C timeout 60 du -sk "$cs_dir/store.db" 2>/dev/null | awk 'NR == 1 { print $1 }' || true)
      case "$cs_kb" in ''|*[!0-9]*) ;; *) echo "mon-store=${cs_dir##*/ceph-}:$cs_kb" ;; esac
    done
    if [ -d /var/lib/ceph/mon ]; then
      cs_pct=$(LC_ALL=C df -P /var/lib/ceph/mon 2>/dev/null | awk 'NR == 2 { sub("%", "", $5); print $5 }' || true)
      case "$cs_pct" in ''|*[!0-9]*) ;; *) echo "mon-disk=$cs_pct" ;; esac
    fi
    cs_j=$(LC_ALL=C timeout 30 du -sk /var/log/journal 2>/dev/null | awk 'NR == 1 { print $1 }' || true)
    case "$cs_j" in ''|*[!0-9]*) ;; *) echo "journal=$cs_j" ;; esac
    cs_bal=$(LC_ALL=C timeout 20 ceph balancer status 2>/dev/null | tr -d ' \n' || true)
    cs_mode=$(printf '%s' "$cs_bal" | sed -n 's/.*"mode":"\([a-z-]*\)".*/\1/p')
    case "$cs_bal" in *'"active":true'*) cs_on=1 ;; *) cs_on=0 ;; esac
    [ -z "$cs_mode" ] || echo "balancer=$cs_mode:$cs_on"
    for cs_pool in $(LC_ALL=C timeout 20 ceph osd pool ls 2>/dev/null || true); do
      printf '%s' "$cs_pool" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || continue
      LC_ALL=C timeout 20 ceph osd pool application get "$cs_pool" rbd >/dev/null 2>&1 || continue
      cs_n=$(LC_ALL=C timeout 30 rbd trash ls --pool "$cs_pool" 2>/dev/null | grep -c . || true)
      echo "trash=$cs_pool:${cs_n:-0}"
    done
    echo ceph-space-end ;;
  ceph-trash-purge) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || refuse
    command -v rbd >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
    ct_before=$(LC_ALL=C timeout 30 rbd trash ls --pool "$arg" 2>/dev/null | grep -c . || true)
    ct_out=$(LC_ALL=C timeout 1800 rbd trash purge --pool "$arg" 2>&1) || { echo "cannot purge trash of $arg on $node: $(printf '%s' "$ct_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
    ct_after=$(LC_ALL=C timeout 30 rbd trash ls --pool "$arg" 2>/dev/null | grep -c . || true)
    echo "trash-before=${ct_before:-0}"
    echo "trash-after=${ct_after:-0}" ;;
  ceph-balancer-upmap) no_arg
    command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
    cb_cc=$(LC_ALL=C timeout 20 ceph osd get-require-min-compat-client 2>/dev/null || true)
    case "$cb_cc" in ''|firefly|hammer|jewel|kraken) echo "refused: require-min-compat-client is ${cb_cc:-unknown}, upmap needs luminous" >&2; exit 3 ;; esac
    LC_ALL=C timeout 30 ceph balancer mode upmap >/dev/null 2>&1 || { echo "cannot set balancer mode upmap on $node" >&2; exit 1; }
    LC_ALL=C timeout 30 ceph balancer on >/dev/null 2>&1 || { echo "cannot turn the balancer on on $node" >&2; exit 1; }
    echo "balancer=upmap:1" ;;
  disk-io) case "$arg" in [1-9]|10) ;; *) refuse ;; esac
    io_tmp=$(mktemp)
    trap 'rm -f "$io_tmp"' EXIT
    if command -v zpool >/dev/null 2>&1; then
      LC_ALL=C timeout 30 zpool iostat -Hpy -l "$arg" 1 > "$io_tmp" 2>/dev/null &
      io_pid=$!
    else
      io_pid=
    fi
    if command -v iostat >/dev/null 2>&1; then
      echo "iostat-begin"
      LC_ALL=C S_COLORS=never timeout 30 iostat -dxyN "$arg" 1 2>/dev/null || true
      echo "iostat-end"
    else
      echo "iostat-absent"
      # The script could not set sysstat up: its reason (one line, 200 characters at most).
      if [ -s "$conf/deps-failed" ]; then echo "iostat-failed: $(head -n 1 "$conf/deps-failed" | cut -c1-200)"; fi
    fi
    if [ -n "$io_pid" ]; then
      wait "$io_pid" || true
      echo "zpool-begin"
      cat "$io_tmp"
      echo "zpool-end"
    else
      echo "zpool-absent"
    fi ;;
  # Hardware encryption (SED) of each disk, read-only. nvme security-recv protocol 1 ComID 1 =
  # TCG level 0 discovery (read-only). Nothing is put on the node; never a security-send or a command that changes the state of a disk.
  disk-sed-scan) no_arg
    for sd_dev in $(lsblk -dn -o NAME,TYPE 2>/dev/null | awk '$2 == "disk" { print $1 }'); do
      case "$sd_dev" in sd*|nvme*|hd*|vd*) ;; *) continue ;; esac
      sd_path="/dev/$sd_dev"
      sd_tran=$(lsblk -dn -o TRAN "$sd_path" 2>/dev/null | tr -cd 'a-z0-9')
      echo "disk=$sd_path tran=$sd_tran"
      if command -v sedutil-cli >/dev/null 2>&1; then
        echo "sedutil-begin"
        LC_ALL=C timeout 15 sedutil-cli --query "$sd_path" 2>&1 | head -n 80 || true
        echo "sedutil-end"
      fi
      case "$sd_dev" in
        nvme*)
          if command -v nvme >/dev/null 2>&1; then
            echo "oacs=$(LC_ALL=C timeout 10 nvme id-ctrl "$sd_path" 2>/dev/null | awk -F: '$1 ~ /^oacs/ { gsub(/ /, "", $2); print $2; exit }')"
            echo "l0=$(LC_ALL=C timeout 10 nvme security-recv "$sd_path" --secp=1 --spsp=1 --size=2048 --al=2048 --raw-binary 2>/dev/null | od -An -v -tx1 | tr -cd '0-9a-f' | cut -c1-4096)"
          else
            echo "nvme-absent"
          fi ;;
      esac
      if command -v smartctl >/dev/null 2>&1; then
        echo "smart-begin"
        LC_ALL=C timeout 15 smartctl -i "$sd_path" 2>/dev/null | grep -E '^(ATA Security is|Optional Admin Commands|Transport protocol)' | head -n 5 || true
        echo "smart-end"
        case "$sd_dev" in
          sd*|hd*)
            echo "identify-begin"
            LC_ALL=C timeout 15 smartctl --identify "$sd_path" 2>/dev/null | grep -i 'Trusted Computing' | head -n 5 || true
            echo "identify-end" ;;
        esac
      fi
    done
    echo "sed-scan-end" ;;
  # corosync-link-edit, address of a link 1 to 7, link removed or priority; link 0 never touched, quorum and votes checked again.
  corosync-ping) size=
      case "$arg" in *,*) size=${arg#*,}; arg=${arg%%,*}; case "$size" in ''|0*|*[!0-9]*|??????*) refuse ;; esac ;; esac
      printf '%s' "$arg" | grep -Eq '^([0-9]{1,3}[.]){3}[0-9]{1,3}$|^[0-9A-Fa-f:]{2,39}$' || refuse
      if LC_ALL=C ping -c 2 -i 0.3 -W 2 -q ${size:+-M do -s "$size"} "$arg" >/dev/null 2>&1; then echo reach=1; else echo reach=0; fi ;;
  corosync-links) no_arg
      command -v corosync-cfgtool >/dev/null 2>&1 || { echo "corosync missing on $node" >&2; exit 3; }
      LC_ALL=C corosync-cfgtool -s ;;
  chrony-tracking) no_arg
      command -v chronyc >/dev/null 2>&1 || { echo "chrony missing on $node" >&2; exit 3; }
      LC_ALL=C chronyc tracking ;;
  nic-speeds) no_arg
      set +f
      for nic_p in /sys/class/net/*; do
          [ -e "$nic_p/device" ] || continue
          nic_n=${nic_p##*/}
          nic_s=""
          if command -v ethtool >/dev/null 2>&1; then nic_s=$(LC_ALL=C ethtool "$nic_n" 2>/dev/null | sed -n 's/^[[:space:]]*Speed:[[:space:]]*\([0-9]\{1,7\}\)Mb.*$/\1/p' | head -n 1); fi
          [ -n "$nic_s" ] || nic_s=$(cat "$nic_p/speed" 2>/dev/null || true)
          case "$nic_s" in ''|*[!0-9]*) nic_s=0 ;; esac
          echo "nic=$nic_n speed=$nic_s"
      done
      set -f ;;
  corosync-conf-read) no_arg
      [ -f /etc/pve/corosync.conf ] || { echo "no corosync.conf on $node" >&2; exit 3; }
      [ "$(wc -c < /etc/pve/corosync.conf)" -le 65536 ] || { echo "corosync.conf too large on $node" >&2; exit 3; }
      cat /etc/pve/corosync.conf ;;
  corosync-link-write) no_arg
      cs_conf=/etc/pve/corosync.conf
      [ -f "$cs_conf" ] || { echo "no corosync.conf on $node" >&2; exit 3; }
      cs_quorate() { LC_ALL=C corosync-quorumtool -s 2>/dev/null | grep -Eq '^Quorate:[[:space:]]+Yes'; }
      cs_ver() { sed -n 's/^[[:space:]]*config_version:[[:space:]]*\([0-9]\{1,9\}\)[[:space:]]*$/\1/p' "$1" 2>/dev/null | head -n 1; }
      cs_put() { cp -- "$1" /etc/pve/corosync.conf.new && mv -f -- /etc/pve/corosync.conf.new "$cs_conf"; }
      cs_reload() { cs_w=0; while [ "$cs_w" -lt 60 ]; do sleep 2; cs_w=$((cs_w + 2)); [ "$(cs_ver /etc/corosync/corosync.conf)" = "$1" ] && break; done; corosync-cfgtool -R >/dev/null 2>&1 || true; }
      cs_quorate || { echo "cluster not quorate on $node: nothing written" >&2; exit 3; }
      cs_new=$(mktemp) || exit 1
      head -c 65537 > "$cs_new"
      cs_old_ver=$(cs_ver "$cs_conf")
      cs_new_ver=$(cs_ver "$cs_new")
      cs_keep='^[[:space:]]*(name|nodeid|quorum_votes|ring0_addr|link0_addr|cluster_name|secauth|version|ip_version|link_mode|provider):'
      cs_add='^>[[:space:]]*((ring|link)[1-7]_addr:[[:space:]]*[0-9A-Fa-f.:]{2,45}|interface[[:space:]]*[{]|linknumber:[[:space:]]*[1-7]|[}]|config_version:[[:space:]]*[0-9]{1,9})[[:space:]]*$'
      cs_bad=""
      { [ -s "$cs_new" ] && [ "$(wc -c < "$cs_new")" -le 65536 ]; } || cs_bad="size"
      { [ -n "$cs_old_ver" ] && [ -n "$cs_new_ver" ] && [ "$cs_new_ver" -eq $((cs_old_ver + 1)) ]; } || cs_bad="$cs_bad version"
      [ "$(grep -E "$cs_keep" "$cs_conf" || true)" = "$(grep -E "$cs_keep" "$cs_new" || true)" ] || cs_bad="$cs_bad link0"
      cs_diff=$(LC_ALL=C diff -- "$cs_conf" "$cs_new" || true)
      cs_rm=$(printf '%s\n' "$cs_diff" | grep '^<' | grep -Evc '^<[[:space:]]*config_version:' || true)
      cs_in=$(printf '%s\n' "$cs_diff" | grep '^>' | grep -Evc "$cs_add" || true)
      cs_links=$(printf '%s\n' "$cs_diff" | grep -Ec '^>[[:space:]]*(ring|link)[1-7]_addr:' || true)
      [ "$cs_rm" = 0 ] || cs_bad="$cs_bad removed"
      [ "$cs_in" = 0 ] || cs_bad="$cs_bad added"
      [ "$cs_links" != 0 ] || cs_bad="$cs_bad nolink"
      if [ -n "$cs_bad" ]; then rm -f -- "$cs_new"; echo "refused:$cs_bad" >&2; exit 3; fi
      cs_save="/root/wilco-corosync.conf.$(date +%s)"
      cp -p -- "$cs_conf" "$cs_save" || { rm -f -- "$cs_new"; echo "cannot save corosync.conf" >&2; exit 1; }
      echo "saved=$cs_save"
      cs_put "$cs_new" || { rm -f -- "$cs_new" /etc/pve/corosync.conf.new; echo "cannot write corosync.conf: nothing changed" >&2; exit 1; }
      rm -f -- "$cs_new"
      echo "written=$cs_new_ver"
      cs_reload "$cs_new_ver"
      cs_t=0
      while [ "$cs_t" -lt 60 ]; do
        cs_run=$(LC_ALL=C corosync-cmapctl -g totem.config_version 2>/dev/null | sed -n 's/^.*= *//p')
        if [ "$cs_run" = "$cs_new_ver" ] && cs_quorate; then echo "applied=$cs_new_ver"; exit 0; fi
        sleep 2; cs_t=$((cs_t + 2))
      done
      echo "not applied within 60 s" >&2
      if cs_quorate; then
        cs_back_ver=$((cs_new_ver + 1))
        cs_back=$(mktemp) || exit 1
        sed "s/^\([[:space:]]*config_version:[[:space:]]*\)[0-9]\{1,9\}[[:space:]]*$/\1$cs_back_ver/" "$cs_save" > "$cs_back"
        if cs_put "$cs_back"; then rm -f -- "$cs_back"; cs_reload "$cs_back_ver"; echo "rolledback=$cs_back_ver"; echo "rolled back to $cs_save (config_version $cs_back_ver)" >&2; exit 4; fi
        rm -f -- "$cs_back" /etc/pve/corosync.conf.new
      fi
      echo "quorum lost: restore $cs_save by hand, config_version above $cs_new_ver" >&2
      exit 5 ;;
  corosync-link-edit) no_arg
      ce_conf=/etc/pve/corosync.conf
      [ -f "$ce_conf" ] || { echo "no corosync.conf on $node" >&2; exit 3; }
      ce_quorate() { LC_ALL=C corosync-quorumtool -s 2>/dev/null | grep -Eq '^Quorate:[[:space:]]+Yes'; }
      ce_votes() { LC_ALL=C corosync-quorumtool -s 2>/dev/null | sed -n 's/^Total votes:[[:space:]]*\([0-9]\{1,4\}\)[[:space:]]*$/\1/p' | head -n 1; }
      ce_ver() { sed -n 's/^[[:space:]]*config_version:[[:space:]]*\([0-9]\{1,9\}\)[[:space:]]*$/\1/p' "$1" 2>/dev/null | head -n 1; }
      ce_put() { cp -- "$1" /etc/pve/corosync.conf.new && mv -f -- /etc/pve/corosync.conf.new "$ce_conf"; }
      ce_reload() { ce_w=0; while [ "$ce_w" -lt 60 ]; do sleep 2; ce_w=$((ce_w + 2)); [ "$(ce_ver /etc/corosync/corosync.conf)" = "$1" ] && break; done; corosync-cfgtool -R >/dev/null 2>&1 || true; }
      ce_quorate || { echo "cluster not quorate on $node: nothing written" >&2; exit 3; }
      ce_before=$(ce_votes)
      [ -n "$ce_before" ] || { echo "cannot read votes on $node: nothing written" >&2; exit 3; }
      echo "votes-before=$ce_before"
      ce_new=$(mktemp) || exit 1
      head -c 65537 > "$ce_new"
      ce_old_ver=$(ce_ver "$ce_conf")
      ce_new_ver=$(ce_ver "$ce_new")
      ce_keep='^[[:space:]]*(name|nodeid|quorum_votes|ring0_addr|link0_addr|cluster_name|secauth|version|ip_version|link_mode|provider|transport):'
      ce_ok='^[<>][[:space:]]*((ring|link)[1-7]_addr:[[:space:]]*[0-9A-Fa-f.:]{2,45}|interface[[:space:]]*[{]|linknumber:[[:space:]]*[1-7]|knet_link_priority:[[:space:]]*[0-9]{1,3}|[}]|config_version:[[:space:]]*[0-9]{1,9})[[:space:]]*$'
      ce_bad=""
      { [ -s "$ce_new" ] && [ "$(wc -c < "$ce_new")" -le 65536 ]; } || ce_bad="size"
      { [ -n "$ce_old_ver" ] && [ -n "$ce_new_ver" ] && [ "$ce_new_ver" -eq $((ce_old_ver + 1)) ]; } || ce_bad="$ce_bad version"
      [ "$(grep -E "$ce_keep" "$ce_conf" || true)" = "$(grep -E "$ce_keep" "$ce_new" || true)" ] || ce_bad="$ce_bad link0"
      [ "$(grep -Ec '^[[:space:]]*linknumber:[[:space:]]*0[[:space:]]*$' "$ce_conf" || true)" = "$(grep -Ec '^[[:space:]]*linknumber:[[:space:]]*0[[:space:]]*$' "$ce_new" || true)" ] || ce_bad="$ce_bad link0"
      [ "$(grep -Ec '[{][[:space:]]*$' "$ce_new" || true)" = "$(grep -Ec '^[[:space:]]*[}][[:space:]]*$' "$ce_new" || true)" ] || ce_bad="$ce_bad braces"
      ce_diff=$(LC_ALL=C diff -- "$ce_conf" "$ce_new" | grep '^[<>]' || true)
      ce_other=$(printf '%s\n' "$ce_diff" | grep -v '^$' | grep -Evc "$ce_ok" || true)
      ce_links=$(printf '%s\n' "$ce_diff" | grep -Ec '^[<>][[:space:]]*((ring|link)[1-7]_addr|knet_link_priority):' || true)
      [ "$ce_other" = 0 ] || ce_bad="$ce_bad changed"
      [ "$ce_links" != 0 ] || ce_bad="$ce_bad nolink"
      if [ -n "$ce_bad" ]; then rm -f -- "$ce_new"; echo "refused:$ce_bad" >&2; exit 3; fi
      ce_save="/root/wilco-corosync.conf.$(date +%s)"
      cp -p -- "$ce_conf" "$ce_save" || { rm -f -- "$ce_new"; echo "cannot save corosync.conf" >&2; exit 1; }
      echo "saved=$ce_save"
      ce_put "$ce_new" || { rm -f -- "$ce_new" /etc/pve/corosync.conf.new; echo "cannot write corosync.conf: nothing changed" >&2; exit 1; }
      rm -f -- "$ce_new"
      echo "written=$ce_new_ver"
      ce_reload "$ce_new_ver"
      ce_t=0
      while [ "$ce_t" -lt 60 ]; do
        ce_run=$(LC_ALL=C corosync-cmapctl -g totem.config_version 2>/dev/null | sed -n 's/^.*= *//p')
        ce_now=$(ce_votes)
        if [ "$ce_run" = "$ce_new_ver" ] && ce_quorate && [ -n "$ce_now" ] && [ "$ce_now" -ge "$ce_before" ]; then echo "votes-after=$ce_now"; echo "applied=$ce_new_ver"; exit 0; fi
        sleep 2; ce_t=$((ce_t + 2))
      done
      echo "votes-after=$(ce_votes)"
      echo "not applied or votes lost within 60 s" >&2
      if ce_quorate; then
        ce_back_ver=$((ce_new_ver + 1))
        ce_back=$(mktemp) || exit 1
        sed "s/^\([[:space:]]*config_version:[[:space:]]*\)[0-9]\{1,9\}[[:space:]]*$/\1$ce_back_ver/" "$ce_save" > "$ce_back"
        if ce_put "$ce_back"; then rm -f -- "$ce_back"; ce_reload "$ce_back_ver"; echo "rolledback=$ce_back_ver"; echo "rolled back to $ce_save (config_version $ce_back_ver)" >&2; exit 4; fi
        rm -f -- "$ce_back" /etc/pve/corosync.conf.new
      fi
      echo "quorum lost: restore $ce_save by hand, config_version above $ce_new_ver" >&2
      exit 5 ;;
  # Root shell of a node's shell, only in the pseudo-terminal given by sshd (restrict,pty); without it, refused.
  # iso-rename storage:old:new, an ISO of the storage renamed on this node; names checked (letters, digits,
  # dot, hyphen, underscore, iso or img extension), storage that takes iso content, never any overwrite; nothing other than this mv.
  iso-rename) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}:[A-Za-z0-9][A-Za-z0-9._-]{0,200}\.([iI][sS][oO]|[iI][mM][gG]):[A-Za-z0-9][A-Za-z0-9._-]{0,200}\.([iI][sS][oO]|[iI][mM][gG])$' || refuse
    [ "${SSH_ORIGINAL_COMMAND:-}" = "iso-rename $arg" ] || refuse
    ir_st=${arg%%:*}; ir_rest=${arg#*:}; ir_old=${ir_rest%%:*}; ir_new=${ir_rest#*:}
    pvesm status --content iso 2>/dev/null | awk 'NR > 1 { print $1 }' | grep -qxF "$ir_st" || { echo "storage $ir_st: no iso content on $node" >&2; exit 3; }
    ir_dir=$(dirname "$(pvesm path "$ir_st:iso/$ir_old")")
    [ -f "$ir_dir/$ir_old" ] || { echo "ISO $ir_old absent from $ir_st on $node" >&2; exit 3; }
    [ ! -e "$ir_dir/$ir_new" ] || { echo "ISO $ir_new already exists on $ir_st" >&2; exit 3; }
    mv -n -- "$ir_dir/$ir_old" "$ir_dir/$ir_new" && [ -f "$ir_dir/$ir_new" ] || { echo "mv failed on $node" >&2; exit 3; }
    echo "renamed=$ir_st:iso/$ir_new" ;;
  # dir-create /path, folder of a Directory storage created on this node (mkdir -p, root, 0755); path checked
  # (absolute, under /mnt, /media, /srv, /data, /backup or /var/lib/vz, without . or .. or symbolic link); already there: kept as is.
  # ceph-pool-delete 1 sets Ceph's authorized destruction (mon_allow_pool_delete) for the time of destroying a pool
  # or a CephFS through the API; ceph-pool-delete 0 removes it (ceph config rm), even after a failure. Nothing else.
  ceph-pool-delete) case "$arg" in 1|0) ;; *) refuse ;; esac
    command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
    if [ "$arg" = 1 ]; then cpd_out=$(LC_ALL=C timeout 30 ceph config set mon mon_allow_pool_delete true 2>&1)
    else cpd_out=$(LC_ALL=C timeout 30 ceph config rm mon mon_allow_pool_delete 2>&1); fi || { echo "cannot set mon_allow_pool_delete on $node: $(printf '%s' "$cpd_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
    echo "pool-delete=$arg" ;;
  dir-create) printf '%s' "$arg" | LC_ALL=C grep -Eq '^/(mnt|media|srv|data|backup|var/lib/vz)(/[A-Za-z0-9_][A-Za-z0-9._-]{0,63}){1,8}$' || refuse
    [ "${SSH_ORIGINAL_COMMAND:-}" = "dir-create $arg" ] || refuse
    case "$arg/" in */./*|*/../*) refuse ;; esac
    dc_p=$arg; while [ ! -e "$dc_p" ] && [ ! -L "$dc_p" ]; do dc_p=$(dirname "$dc_p"); done
    [ "$(readlink -f -- "$dc_p")" = "$dc_p" ] || { echo "symlink in $dc_p on $node" >&2; exit 3; }
    if [ "$dc_p" = "$arg" ]; then [ -d "$arg" ] || { echo "$arg exists and is not a folder on $node" >&2; exit 3; }; echo "exists=$arg"
    else (umask 022 && mkdir -p -- "$arg") && chown root:root -- "$arg" && chmod 0755 -- "$arg" && [ -d "$arg" ] || { echo "mkdir $arg failed on $node" >&2; exit 3; }
      echo "created=$arg"; fi ;;
  # iso-move source:name:target, an ISO copied from one storage to another, both seen by this node and taking iso
  # content; copy to .name.part in the target's iso folder (never listed by Proxmox), progress at most every 10 s, size then
  # sha256 compared, then mv -n to the final name (never any overwrite). The source is NEVER deleted here: wilco removes it through the API after
  # this check. The only file erased is the .part of this copy (trap: interruption, failure, different checksum).
  iso-move) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}:[A-Za-z0-9][A-Za-z0-9._-]{0,200}\.([iI][sS][oO]|[iI][mM][gG]):[A-Za-z][A-Za-z0-9._-]{0,63}$' || refuse
    [ "${SSH_ORIGINAL_COMMAND:-}" = "iso-move $arg" ] || refuse
    im_src=${arg%%:*}; im_rest=${arg#*:}; im_name=${im_rest%%:*}; im_dst=${im_rest#*:}
    [ "$im_src" != "$im_dst" ] || { echo "same storage $im_src" >&2; exit 3; }
    for im_st in "$im_src" "$im_dst"; do
      pvesm status --content iso 2>/dev/null | awk 'NR > 1 { print $1 }' | grep -qxF "$im_st" || { echo "storage $im_st: no iso content on $node" >&2; exit 3; }
    done
    im_from=$(pvesm path "$im_src:iso/$im_name")
    im_dir=$(dirname "$(pvesm path "$im_dst:iso/$im_name")")
    [ -f "$im_from" ] || { echo "ISO $im_name absent from $im_src on $node" >&2; exit 3; }
    [ -d "$im_dir" ] || { echo "iso folder of $im_dst missing on $node" >&2; exit 3; }
    [ ! -e "$im_dir/$im_name" ] || { echo "ISO $im_name already exists on $im_dst" >&2; exit 3; }
    im_size=$(stat -c %s "$im_from")
    im_free=$(df -P -B1 "$im_dir" | awk 'NR == 2 { print $4 }')
    [ "${im_free:-0}" -gt "$im_size" ] || { echo "not enough space on $im_dst: ${im_free:-0} < $im_size" >&2; exit 3; }
    im_part="$im_dir/.$im_name.part"; im_pid=
    trap 'if [ -n "$im_pid" ]; then kill "$im_pid" 2>/dev/null || true; fi; rm -f -- "$im_part"' EXIT
    trap 'exit 5' HUP INT TERM
    rm -f -- "$im_part"
    echo "copy=$im_size"
    cp -- "$im_from" "$im_part" & im_pid=$!
    im_tick=0
    while kill -0 "$im_pid" 2>/dev/null; do
      sleep 1; im_tick=$((im_tick + 1))
      if [ $((im_tick % 10)) -eq 0 ]; then echo "progress=$(stat -c %s "$im_part" 2>/dev/null || echo 0)/$im_size"; fi
    done
    im_rc=0; wait "$im_pid" || im_rc=$?; im_pid=
    [ "$im_rc" -eq 0 ] || { echo "copy failed on $node ($im_rc)" >&2; exit 4; }
    [ "$(stat -c %s "$im_part")" = "$im_size" ] || { echo "size differs after copy: copy removed, original kept" >&2; exit 4; }
    echo "verify=sha256"
    im_a=$(sha256sum < "$im_from" | cut -d ' ' -f 1)
    im_b=$(sha256sum < "$im_part" | cut -d ' ' -f 1)
    [ -n "$im_a" ] && [ "$im_a" = "$im_b" ] || { echo "sha256 differs: copy removed, original kept" >&2; exit 4; }
    mv -n -- "$im_part" "$im_dir/$im_name"
    [ ! -e "$im_part" ] && [ -f "$im_dir/$im_name" ] || { echo "ISO $im_name appeared on $im_dst during the copy: copy removed, original kept" >&2; exit 3; }
    trap - EXIT HUP INT TERM
    echo "moved=$im_dst:iso/$im_name sha256=$im_a" ;;
  shell) no_arg
    [ -t 0 ] && [ -t 1 ] || { echo "shell refuse sans pseudo-terminal" >&2; exit 2; }
    unset DEBIAN_FRONTEND
    cd /root
    exec /bin/bash -l ;;
  *) echo "commande refusée : ${SSH_ORIGINAL_COMMAND:-}" >&2; exit 2 ;;
esac