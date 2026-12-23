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
self=@SCRIPT@
conf=/etc/wilco-maint
toolkit=/usr/share/javascript/proxmox-widget-toolkit/proxmoxlib.js
# wilco's public signing key (SubjectPublicKeyInfo in base64); empty: no replacement by self-update.
signing_key='@SIGNKEY@'
sig_marker='@SIGMARKER@'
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
  [ "$hops" -ge 1 ] && [ "$hops" -le @MAXHOPS@ ] && [ "$wait" -ge 1 ] && [ "$wait" -le @MAXWAIT@ ] || refuse
  targets=$(echo "$targets" | tr ',' ' ')
  count=0
  for target in $targets; do
    count=$((count + 1))
    ipv4 "$target" || refuse
  done
  [ "$count" -le @MAXTARGETS@ ] || refuse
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
  [ "$count" -le @MAXGUESTS@ ] || refuse
}
# Output of a guest, read through a file, with its own guest=/guest-end= lines neutralised (a guest cannot forge the block of another).
guest_mark() { gm_f=$(mktemp); gm_rc=0; "$@" >"$gm_f" 2>&1 || gm_rc=$?; sed 's/^guest\(-end\)\{0,1\}=/_&/' "$gm_f"; rm -f "$gm_f"; return "$gm_rc"; }
# A qm guest exec whose agent does not answer in time (host error got timeout
# from guest-exec-status, or agent is not running, on a loaded VM) made the whole read unreadable although the next try works.
# Replayed up to 3 times (read-only commands), only on those two host errors, never on an output of the VM.
guest_exec() {
  ge_limit=$1; ge_vm=$2; shift 2; ge_try=1
  while :; do
    ge_rc=0; ge_out=$(timeout "$ge_limit" qm guest exec "$ge_vm" "$@" 2>&1) || ge_rc=$?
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
# site that redirects (301, 302) gives the title of the destination page, @MAXREDIRS@ redirects at most. Software (system,
# programs, versions, headers and generator tag of sites, WordPress, dpkg or rpm packages, @MAXPKGS@ at most); Windows: an
# encoded PowerShell, @WINSECONDS@ s at most. SELinux context of the script, rpm error, apk packages (Alpine).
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
get() { if command -v curl >/dev/null 2>&1; then curl -skL --max-redirs @MAXREDIRS@ -m 3 --max-filesize 262144 "$1" 2>/dev/null; elif command -v wget >/dev/null 2>&1; then timeout 4 wget -qO- -T 2 --max-redirect=@MAXREDIRS@ --no-check-certificate "$1" 2>/dev/null; fi; }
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
  @TITLEHEADERS@
done
if command -v psql >/dev/null 2>&1; then
  timeout 5 su postgres -s /bin/sh -c "psql -Atqc \"select datname from pg_database where not datistemplate\"" 2>/dev/null | head -n 50 | sed "s/^/db=pg /"
  ps -eo args= 2>/dev/null | grep "^postgres: " | head -n 200 | sed "s/^/pgconn=/"
fi
if command -v mysql >/dev/null 2>&1; then timeout 5 mysql -NBe "show databases" 2>/dev/null | head -n 50 | sed "s/^/db=mysql /"; fi
@SOFTPROBE@'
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
  [ ${#arg} -le @MAXPATH@ ] || refuse
}
# "helper-lxc": script:number:name:vcpu:ram:disk:storage:template-storage:bridge:ip/length:gateway:minutes, each
# value checked; the script always comes from @HELPERBASE@ (never from an address that was sent).
helper_arg() {
  printf '%s' "$arg" | grep -Eq '^[a-z0-9][a-z0-9-]{0,62}:[1-9][0-9]{2,8}:[A-Za-z0-9][A-Za-z0-9.-]{0,62}:[1-9][0-9]{0,2}:[1-9][0-9]{2,6}:[1-9][0-9]{0,4}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z0-9][A-Za-z0-9_.-]{0,14}:[0-9.]{7,15}/[0-9]{1,2}:[0-9.]{7,15}:[1-9][0-9]{0,2}$' || refuse
  old_ifs=$IFS
  IFS=:
  set -- $arg
  IFS=$old_ifs
  app=$1; ctid=$2; host=$3; cpu=$4; ram=$5; disk=$6; store=$7; tstore=$8; bridge=$9; net=${10}; gw=${11}; minutes=${12}
  ipv4 "${net%/*}" || refuse
  ipv4 "$gw" || refuse
  [ "${net#*/}" -ge 1 ] && [ "${net#*/}" -le 32 ] && [ "$ram" -ge 128 ] && [ "$minutes" -le @MAXMINUTES@ ] || refuse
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
    case "$key" in type|slaves|bond_mode|bond_xmit_hash_policy|bond-primary|bridge_ports|bridge_vlan_aware|bridge_vids|mtu|cidr|gateway|vlan-raw-device|vlan-id|autostart|delete) ;; *) refuse ;; esac
    printf '%s' "$value" | grep -Eq '^[A-Za-z0-9./:_][A-Za-z0-9./:_+,-]{0,63}$' || refuse
    set -- "$@" "--$key" "$(printf '%s' "$value" | tr ',' ' ')"
  done
  shift "$n"
  if [ "$action" = create ]; then pvesh create "/nodes/$node/network" --iface "$name" "$@" >/dev/null
  else pvesh set "/nodes/$node/network/$name" "$@" >/dev/null; fi
}
net_saved=/etc/network/interfaces.wilco
nic_saved=/var/lib/wilco-maint/nic-pin
net_timer=wilco-net-revert.timer
net_back="cp -p $net_saved /etc/network/interfaces && rm -f $net_saved /etc/network/interfaces.new && ifreload -a"
# Automatic firewall rollback (datacenter cluster.fw, node host.fw), copies outside /etc/pve, only one at a time.
fw_saved=/var/lib/wilco-maint/fw-saved
fw_timer=wilco-fw-revert.timer
# Copy of a firewall file (or its "absent" marker) into the folder of the change being applied.
fw_keep_copy() { if [ -e "$2" ]; then cp "$2" "$fw_saved.new/$1"; else : > "$fw_saved.new/$1.absent"; fi; }
# Restores a kept file if it has changed (written like Proxmox does: temporary file then renamed); absent before: removed.
fw_put() {
  if [ -e "$fw_saved/$1.absent" ]; then
    [ ! -e "$2" ] || rm -f "$2"
  elif [ -e "$fw_saved/$1" ]; then
    cmp -s "$fw_saved/$1" "$2" || { cp "$fw_saved/$1" "$2.tmp.$$" && mv "$2.tmp.$$" "$2"; }
  fi
}
fw_lock() { mkdir -p /run/lock; exec 9>/run/lock/wilco-fw; flock -w 30 9 || { echo "pare-feu occupe sur $node" >&2; exit 3; }; }
exporter_installed() { dpkg-query -W -f='${Status}' prometheus-node-exporter 2>/dev/null | grep -q 'ok installed'; }
@PACKAGES@
@DISTUPGRADE@
@DEPENDENCIES@
# Checks of the arguments of the Health actions (ZFS pool, by-id disk, LVM vg/pool).
@HEALTHFUNCTIONS@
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
    deps_state ;; # Outils en cours d'installation (deps=running) ou raison du dernier echec (deps-failed=)
  upgrade) no_arg
    # apt in a detached systemd unit (wilco-upgrade): the SSH connection may drop, the update runs to the end;
    # its output is followed here until it ends. Already running (started by someone else): its end is awaited; its real
    # outcome is returned (failed unit: code 1), no longer "succeeded" whatever happens.
    upgrade_unit=wilco-upgrade.service
    journalctl -f -n 0 -o cat -u "$upgrade_unit" &
    follow=$!
    status=0
    if systemctl is-active --quiet "$upgrade_unit"; then
      echo "mise à jour déjà en cours : fin attendue"
      while systemctl is-active --quiet "$upgrade_unit"; do sleep 2; done
      if systemctl is-failed --quiet "$upgrade_unit"; then status=1; fi
    else
      systemctl reset-failed "$upgrade_unit" >/dev/null 2>&1 || true
      systemd-run --unit="$upgrade_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive \
        sh -c 'apt-get update && apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold dist-upgrade' || status=$?
    fi
    sleep 1
    kill "$follow" 2>/dev/null || true
    [ "$status" -eq 0 ] || { echo "mise à jour en échec (code $status) : journalctl -u $upgrade_unit" >&2; exit "$status"; } ;;
  ha-enable) no_arg; ha-manager crm-command node-maintenance enable "$node" ;;
  ha-disable) no_arg; ha-manager crm-command node-maintenance disable "$node" ;;
  self-update) no_arg
    cat > "$self.new"
    if ! signed_body "$self.new"; then
      rm -f "$self.new" "$self.new.sig" "$self.new.pub" "$self.new.body"; echo "script non signé par Wilco : rien n'est remplacé" >&2; exit 3
    fi
    if [ "$(head -n 1 "$self.new")" != "#!/bin/sh" ] || ! grep -Eq "^# wilco-maint version=[0-9]" "$self.new" || ! sh -n "$self.new"; then
      rm -f "$self.new"; echo "script reçu invalide : rien n'est remplacé" >&2; exit 3
    fi
    chmod 755 "$self.new"
    mv "$self.new" "$self"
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
          guest_mark guest_exec @WINLIMIT@ "$guest" --timeout @WINSECONDS@ -- powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand @WINPROBE@ || echo "exit=$?"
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
    set +f
    for conf in "/etc/pve/nodes/$arg"/qemu-server/*.conf "/etc/pve/nodes/$arg"/lxc/*.conf; do
      if [ -e "$conf" ]; then echo "VM ou conteneur encore sur $arg ($conf) : à déplacer d'abord" >&2; exit 3; fi
    done
    set -f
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
      timeout 10 find "$arg" -mindepth 1 -maxdepth 1 -type d ! -name '.*' -printf '%f\n' 2>/dev/null | sort | head -n @MAXDIRS@ | while IFS= read -r name; do
        echo "dir=$(dir_facts "${arg%/}/$name")|$name"
      done
    fi ;;
  # "helper-lxc": community-scripts LXC script, the current day's one, without questions (mode=default, var_* values), in
  # a detached systemd unit (a lost connection does not stop it), bounded to the given duration; its output is followed until it ends.
  helper-lxc) helper_arg
    [ -z "$(find /etc/pve/nodes -name "$ctid.conf" 2>/dev/null)" ] || { echo "n° $ctid déjà pris dans le cluster" >&2; exit 3; }
    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    curl -fsSL --max-time 60 "@HELPERBASE@$app.sh" -o "$work/$app.sh" || { echo "script $app.sh introuvable sur @HELPERBASE@" >&2; exit 3; }
    echo "script-sha=$(sha256sum "$work/$app.sh" | cut -c1-12)"
    helper_unit=wilco-helper-$ctid.service
    journalctl -f -n 0 -o cat -u "$helper_unit" &
    follow=$!
    status=0
    systemctl reset-failed "$helper_unit" >/dev/null 2>&1 || true
    systemd-run --unit="$helper_unit" --wait --quiet --property=RuntimeMaxSec="${minutes}min" --setenv=TERM=dumb --setenv=mode=default \
      --setenv=var_ctid="$ctid" --setenv=var_hostname="$host" --setenv=var_cpu="$cpu" --setenv=var_ram="$ram" --setenv=var_disk="$disk" \
      --setenv=var_unprivileged=1 --setenv=var_brg="$bridge" --setenv=var_net="$net" --setenv=var_gateway="$gw" \
      --setenv=CONTAINER_STORAGE="$store" --setenv=TEMPLATE_STORAGE="$tstore" --setenv=var_container_storage="$store" \
      --setenv=var_template_storage="$tstore" bash "$work/$app.sh" || status=$?
    sleep 1
    kill "$follow" 2>/dev/null || true
    [ "$status" -eq 0 ] || { echo "script $app en échec (code $status) : journalctl -u $helper_unit" >&2; exit "$status"; }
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
    pairs=$(printf '%s' "$arg" | tr ',' ' ')
    for pair in $pairs; do
      [ -e "/sys/class/net/${pair%%:*}/address" ] || { echo "carte ${pair%%:*} introuvable sur $node" >&2; exit 3; }
    done
    for pair in $pairs; do
      new=${pair#*:}
      if [ -e "/sys/class/net/$new" ] && ! printf ' %s' "$pairs" | grep -q " $new:"; then echo "$new existe déjà sur $node" >&2; exit 3; fi
    done
    # Own address of the card: that of a bond card is its permanent address ("address" holds the MAC of the bond).
    nn_mac() { if [ -r "/sys/class/net/$1/bonding_slave/perm_hwaddr" ]; then cat "/sys/class/net/$1/bonding_slave/perm_hwaddr"; else cat "/sys/class/net/$1/address"; fi | tr 'A-F' 'a-f'; }
    nn_seen=
    for pair in $pairs; do
      nn_m=$(nn_mac "${pair%%:*}")
      case " $nn_seen " in *" $nn_m "*) echo "${pair%%:*}: same MAC address $nn_m as another card on $node" >&2; exit 3 ;; esac
      nn_seen="$nn_seen $nn_m"
    done
    mkdir -p /usr/local/lib/systemd/network
    cp -p /etc/network/interfaces /etc/network/interfaces.wilco-names
    for pair in $pairs; do
      printf '[Match]\nMACAddress=%s\nType=ether\n\n[Link]\nName=%s\n' "$(nn_mac "${pair%%:*}")" "${pair#*:}" > "/usr/local/lib/systemd/network/50-wilco-${pair#*:}.link"
    done
    python3 -c 'import re, sys
path = "/etc/network/interfaces"
pairs = dict(p.split(":") for p in sys.argv[1].split())
text = open(path).read()
text = re.sub(r"\b(" + "|".join(map(re.escape, pairs)) + r")\b", lambda m: pairs[m.group(1)], text)
open(path, "w").write(text)' "$pairs"
    update-initramfs -u -k all >/dev/null 2>&1 || true
    systemd-run --quiet --on-active=5 --unit=wilco-reboot /bin/systemctl reboot
    echo "renamed=$arg"
    echo "reboot=5" ;;
  # "net-apply seconds": plan read from standard input, one line per interface (net_line), written by pvesh
  # (interfaces.new, removed if a line is rejected) then applied in a systemd unit (the connection may drop, the apply runs
  # to the end); the old configuration comes back on its own after the given seconds (wilco-net-revert timer), unless "net-keep".
  net-apply) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
    [ "$arg" -ge @MINREVERT@ ] && [ "$arg" -le @MAXREVERT@ ] || refuse
    [ ! -e "$net_saved" ] || { echo "réseau déjà appliqué sur $node, en attente de « Garder »" >&2; exit 3; }
    [ ! -e /etc/network/interfaces.new ] || { echo "modifications réseau en attente sur $node (interfaces.new) : à appliquer ou annuler d'abord" >&2; exit 3; }
    trap 'pvesh delete "/nodes/$node/network" >/dev/null 2>&1 || true' EXIT
    lines=0
    while IFS= read -r line; do
      [ -n "$line" ] || continue
      lines=$((lines + 1))
      [ "$lines" -le 32 ] || refuse
      net_line $line
    done
    [ "$lines" -gt 0 ] && [ -e /etc/network/interfaces.new ] || { echo "rien à changer sur $node" >&2; exit 3; }
    cp -p /etc/network/interfaces /etc/network/interfaces.wilco
    systemctl reset-failed wilco-net-revert.timer wilco-net-revert.service wilco-net-apply.service >/dev/null 2>&1 || true
    systemd-run --quiet --unit=wilco-net-revert --on-active="${arg}s" /bin/sh -c "$net_back"
    trap - EXIT
    systemd-run --quiet --unit=wilco-net-apply --service-type=oneshot /usr/bin/pvesh set "/nodes/$node/network"
    echo "applied=$lines"
    echo "revert=$arg" ;;
  # "net-keep": the applied network is kept (rollback timer stopped).
  net-keep) no_arg
    [ -e "$net_saved" ] || { echo "aucun réseau en attente sur $node : l'ancienne configuration est revenue" >&2; exit 3; }
    systemctl stop "$net_timer" >/dev/null 2>&1 || true
    rm -f "$net_saved"
    echo "kept=1" ;;
  # "net-revert": the old configuration comes back right away (systemd unit: the connection may drop).
  net-revert) no_arg
    [ -e "$net_saved" ] || { echo "aucun réseau en attente sur $node : l'ancienne configuration est déjà revenue" >&2; exit 3; }
    systemctl stop "$net_timer" >/dev/null 2>&1 || true
    systemctl reset-failed wilco-net-back.service >/dev/null 2>&1 || true
    systemd-run --quiet --unit=wilco-net-back --service-type=oneshot /bin/sh -c "$net_back"
    echo "reverted=1" ;;
  # "net-guard seconds": before wilco applies the pending changes (interfaces.new) through the API,
  # the old configuration is kept and comes back on its own after the given seconds (wilco-net-revert timer), unless "net-keep";
  # "net-revert" restores it right away. Nothing is written or applied here.
  net-guard) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
    [ "$arg" -ge @MINREVERT@ ] && [ "$arg" -le @MAXREVERT@ ] || refuse
    [ ! -e "$net_saved" ] || { echo "réseau déjà appliqué sur $node, en attente de « Garder »" >&2; exit 3; }
    [ -e /etc/network/interfaces.new ] || { echo "aucun changement réseau en attente sur $node" >&2; exit 3; }
    cp -p /etc/network/interfaces "$net_saved"
    systemctl reset-failed wilco-net-revert.timer wilco-net-revert.service >/dev/null 2>&1 || true
    systemd-run --quiet --unit=wilco-net-revert --on-active="${arg}s" /bin/sh -c "$net_back" || { rm -f "$net_saved"; echo "minuterie du retour impossible sur $node" >&2; exit 3; }
    echo "guard=$arg" ;;
  # "fw-guard seconds": before wilco changes the firewall through the API, cluster.fw and the node's host.fw
  # are copied outside /etc/pve and a timer (wilco-fw-revert) runs this script again as "fw-revert" after the given seconds,
  # unless "fw-keep". Nothing is written to /etc/pve here.
  fw-guard) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
    [ "$arg" -ge @MINREVERT@ ] && [ "$arg" -le @MAXREVERT@ ] || refuse
    fw_lock
    [ ! -e "$fw_saved" ] || { echo "pare-feu deja en attente sur $node, en attente de « Garder »" >&2; exit 3; }
    rm -rf "$fw_saved.new"; mkdir -p "$fw_saved.new"
    fw_keep_copy cluster.fw /etc/pve/firewall/cluster.fw
    fw_keep_copy host.fw "/etc/pve/nodes/$node/host.fw"
    mv "$fw_saved.new" "$fw_saved"
    systemctl reset-failed wilco-fw-revert.timer wilco-fw-revert.service >/dev/null 2>&1 || true
    systemd-run --quiet --unit=wilco-fw-revert --on-active="${arg}s" --setenv=SSH_ORIGINAL_COMMAND=fw-revert "$self" \
      || { rm -rf "$fw_saved"; echo "minuterie du retour impossible sur $node" >&2; exit 3; }
    echo "guard=$arg" ;;
  # "fw-keep": the firewall change is kept (timer stopped, copies deleted).
  fw-keep) no_arg
    fw_lock
    [ -e "$fw_saved" ] || { echo "aucun pare-feu en attente sur $node : l'ancien est revenu" >&2; exit 3; }
    systemctl stop "$fw_timer" >/dev/null 2>&1 || true
    rm -rf "$fw_saved"
    echo "kept=1" ;;
  # "fw-revert": the kept firewall comes back right away (by wilco, or by the timer); a file already restored by
  # another node (cluster.fw is shared) is not rewritten. /etc/pve read-only (quorum lost): copies kept, failure reported.
  fw-revert) no_arg
    fw_lock
    [ -e "$fw_saved" ] || { echo "aucun pare-feu en attente sur $node : l'ancien est deja revenu" >&2; exit 3; }
    systemctl stop "$fw_timer" >/dev/null 2>&1 || true
    if fw_put cluster.fw /etc/pve/firewall/cluster.fw && fw_put host.fw "/etc/pve/nodes/$node/host.fw"; then
      rm -rf "$fw_saved"
      echo "reverted=1"
    else
      logger -t wilco-maint "pare-feu : retour impossible sur $node (copies dans $fw_saved)" 2>/dev/null || true
      echo "retour du pare-feu impossible sur $node (/etc/pve en lecture seule ?) : copies gardees dans $fw_saved" >&2; exit 3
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
      cat "$saved/interfaces.new" > /etc/network/interfaces
      for f in $(find /etc/pve/sdn -maxdepth 1 -name '*.cfg' 2>/dev/null); do
        if grep -qw "$from" "$f"; then nic_rename "$from" "$to" "$f" > "$saved/sdn.new"; cat "$saved/sdn.new" > "$f"; echo "file=$f"; fi
      done
      if grep -qw "$from" /etc/network/interfaces; then echo "/etc/network/interfaces cite encore $from sur $node" >&2; exit 5; fi
    else
      timeout 120 pve-network-interface-pinning generate --interface "$from" --target-name "$to" </dev/null >&2
    fi
    for f in $(find "$saved/ifd" -maxdepth 1 -type f 2>/dev/null); do
      t="/etc/network/interfaces.d/${f##*/}"
      if grep -qw "$from" "$t"; then nic_rename "$from" "$to" "$t" > "$saved/ifd.new"; cat "$saved/ifd.new" > "$t"; echo "file=$t"; fi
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
    if ! cmp -s "$saved/interfaces" /etc/network/interfaces; then cp -p "$saved/interfaces" /etc/network/interfaces || true; echo "restored=/etc/network/interfaces"; changed=1; fi
    for f in $(find "$saved/sdn" -maxdepth 1 -name '*.cfg' 2>/dev/null); do
      if ! cmp -s "$f" "/etc/pve/sdn/${f##*/}"; then cat "$f" > "/etc/pve/sdn/${f##*/}" || true; echo "restored=/etc/pve/sdn/${f##*/}"; changed=1; fi
    done
    for f in $(find "$saved/ifd" -maxdepth 1 -type f 2>/dev/null); do
      t="/etc/network/interfaces.d/${f##*/}"
      if ! cmp -s "$f" "$t"; then cp -p "$f" "$t" || true; echo "restored=$t"; changed=1; fi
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
    command -v iperf3 >/dev/null 2>&1 || apt-get install -y -q iperf3 >/dev/null
    systemctl stop wilco-iperf.service >/dev/null 2>&1 || true
    systemctl reset-failed wilco-iperf.service >/dev/null 2>&1 || true
    systemd-run --quiet --unit=wilco-iperf /usr/bin/timeout 60 /usr/bin/iperf3 -s -1 -p 5201
    echo "iperf-server=5201" ;;
  # "iperf <ip>": iperf3 installed if missing, throughput to the server started on the other host (5 s), in Gbit/s.
  iperf) ipv4 "$arg" || refuse
    command -v iperf3 >/dev/null 2>&1 || apt-get install -y -q iperf3 >/dev/null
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
  @HEALTHCOMMANDS@
  @PKGCOMMANDS@
  @DISTCOMMANDS@
  @SNIPPETCOMMANDS@
  @RESCUECOMMANDS@
  # PBS service restarted (Health: silent PBS), only on a host that carries proxmox-backup-proxy; nothing else.
  pbs-service-restart) no_arg
    systemctl cat proxmox-backup-proxy.service >/dev/null 2>&1 || { echo "proxmox-backup-proxy absent on $node" >&2; exit 3; }
    systemctl restart proxmox-backup proxmox-backup-proxy; echo restarted=proxmox-backup-proxy ;;
  @CEPHCOMMANDS@
  @BOOTCEPHCOMMANDS@
  @ZFSARCCOMMANDS@
  @CRUSHRULECOMMANDS@
  @CEPHCLEANUPCOMMANDS@
  @IOCOMMANDS@
  @SEDCOMMANDS@
  # corosync-link-edit, address of a link 1 to 7, link removed or priority; link 0 never touched, quorum and votes checked again.
  @COROSYNCCOMMANDS@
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
