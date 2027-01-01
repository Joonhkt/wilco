#!/usr/bin/env bash
# wilco connector as an LXC container: to run as root on a Proxmox VE node (in the manner of the "Proxmox helper" scripts):
#   bash -c "$(curl -fsSL <url of this script>)" -- --coeur https://wilco.example:8443 --jeton … --empreinte-ac …
# Creates an UNprivileged container from the connector's .tar.zst template (SHA-256 verified), starts it, then enrolls it:
# the pairing code is shown here, to compare with that of "Add a production", then the service starts.
# Without a terminal (or NON_INTERACTIF=1), everything is set by variables: CTID=… STOCKAGE=… PONT=… IP=… (see --aide).
set -euo pipefail

# Replaced by publish.sh in the copy uploaded to the release: address of the template of the same version and its SHA-256 sum, pinned here
# (the .sha256 next to the template only proves the transfer, not the origin).
WILCO_LXC_URL="${WILCO_LXC_URL:-__WILCO_LXC_URL__}"
WILCO_LXC_SHA256="${WILCO_LXC_SHA256:-__WILCO_LXC_SHA256__}"

aide() {
    cat <<'AIDE'
wilco connector as an LXC container (Proxmox VE node, as root).

Usage: wilco-connecteur-lxc.sh [--coeur <url>] [--jeton <token>] [--empreinte-ac <fingerprint>] [--empreinte-tls <fingerprint>] [--aide]
  --coeur, --jeton, --empreinte-ac: the command of the LXC tab of “Add a production”. Without them, the token is
  asked without echo (terminal), or the enrollment is left to do (no terminal). --jeton -: token read from the input
  (absent from the process list and the history).
  --empreinte-tls: SHA-256 fingerprint of the certificate of wilco, only when it is self-signed.

Variables (default value in brackets):
  CTID               container number (the next free one in the cluster)
  NOM                host name (wilco-connecteur)
  STOCKAGE           disk storage (the first one that accepts containers)
  STOCKAGE_MODELES   template storage (the first one that accepts templates)
  PONT               network bridge (vmbr0)     VLAN: VLAN tag (none)
  IP                 dhcp, or address/mask (e.g. 10.0.0.20/24); PASSERELLE (gateway) with a fixed IP
  CPU (1)  RAM in MB (512)  DISQUE (disk) in GB (4)
  NESTING            1 (default: the sandboxing of systemd services needs it) or 0
  WILCO_LXC_URL      address of the .tar.zst template (its checksum: same address + .sha256)
  WILCO_LXC_SHA256   expected SHA-256 checksum (pinned in the published script; unpublished copy: read from <WILCO_LXC_URL>.sha256)
  NON_INTERACTIF=1   no question: default values and variables
AIDE
}

erreur() {
    echo "Error: $*" >&2
    exit 1
}

info() { echo "› $*"; }

coeur=""
jeton=""
empreinte=""
tls=()
while [[ $# -gt 0 ]]; do
    case "$1" in
        --coeur | --jeton | --empreinte-ac | --empreinte-tls) [[ -n "${2:-}" ]] || erreur "$1: value expected (see --aide)." ;;
    esac
    case "$1" in
        --coeur) coeur="${2:-}"; shift 2 ;;
        --jeton) jeton="${2:-}"; shift 2 ;;
        --empreinte-ac) empreinte="${2:-}"; shift 2 ;;
        --empreinte-tls) tls=(--empreinte-tls "${2:-}"); shift 2 ;;
        --aide | -h | --help) aide; exit 0 ;;
        --) shift ;;
        *) erreur "unknown option: $1 (see --aide)" ;;
    esac
done

# --jeton -: read from the input (never in the process list or the history), without echo to the terminal.
if [[ "$jeton" == "-" ]]; then
    if [[ -t 0 ]]; then
        read -r -s -p "Token (no echo): " jeton || true
        echo
    else
        IFS= read -r jeton || true
    fi
    [[ -n "$jeton" ]] || erreur "--jeton -: no token read from the input."
fi

[[ "$(id -u)" -eq 0 ]] || erreur "run as root on a Proxmox VE node."
for outil in pct pvesh pvesm curl sha256sum; do
    command -v "$outil" >/dev/null || erreur "command $outil not found: this script runs on a Proxmox VE node."
done
[[ "$WILCO_LXC_URL" == https://* ]] || erreur "WILCO_LXC_URL: https address of the .tar.zst template expected."

interactif=0
if [[ -z "${NON_INTERACTIF:-}" && -t 0 ]]; then
    interactif=1
fi

# Question with a default value (in non-interactive mode: the variable, otherwise the default).
demander() {
    local libelle="$1" defaut="$2" reponse=""
    if [[ "$interactif" -eq 1 ]]; then
        read -r -p "$libelle [$defaut]: " reponse
    fi
    echo "${reponse:-$defaut}"
}

premier_stockage() {
    pvesm status -content "$1" 2>/dev/null | awk 'NR > 1 && $3 == "active" { print $1; exit }'
}

CTID="$(demander "Container number" "${CTID:-$(pvesh get /cluster/nextid)}")"
NOM="$(demander "Host name" "${NOM:-wilco-connecteur}")"
STOCKAGE="$(demander "Disk storage" "${STOCKAGE:-$(premier_stockage rootdir)}")"
STOCKAGE_MODELES="$(demander "Template storage" "${STOCKAGE_MODELES:-$(premier_stockage vztmpl)}")"
PONT="$(demander "Network bridge" "${PONT:-vmbr0}")"
IP="$(demander "IP address (dhcp or address/mask)" "${IP:-dhcp}")"
PASSERELLE="${PASSERELLE:-}"
if [[ "$IP" != "dhcp" ]]; then
    PASSERELLE="$(demander "Gateway" "$PASSERELLE")"
fi
CPU="$(demander "vCPU" "${CPU:-1}")"
RAM="$(demander "Memory (MB)" "${RAM:-512}")"
DISQUE="$(demander "Disk (GB)" "${DISQUE:-4}")"
NESTING="${NESTING:-1}"
VLAN="${VLAN:-}"

[[ "$CTID" =~ ^[0-9]+$ ]] || erreur "CTID: number expected."
[[ "$NOM" =~ ^[A-Za-z0-9][A-Za-z0-9.-]{0,62}$ ]] || erreur "NOM: invalid host name."
[[ -n "$STOCKAGE" ]] || erreur "STOCKAGE: no storage for containers found."
[[ -n "$STOCKAGE_MODELES" ]] || erreur "STOCKAGE_MODELES: no template storage found."
[[ "$IP" == "dhcp" || "$IP" =~ ^[0-9.]+/[0-9]+$ ]] || erreur "IP: dhcp or address/mask expected."
# Values pasted into --net0 "key=value,…": a comma would add options there.
[[ "$PONT" =~ ^[A-Za-z0-9_.-]{1,32}$ ]] || erreur "PONT: invalid bridge name (e.g. vmbr0)."
[[ -z "$PASSERELLE" || "$PASSERELLE" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || erreur "PASSERELLE: IPv4 address expected."
[[ -z "$VLAN" || ( "$VLAN" =~ ^[0-9]{1,4}$ && "$VLAN" -ge 1 && "$VLAN" -le 4094 ) ]] || erreur "VLAN: tag from 1 to 4094 expected."
[[ "$CPU" =~ ^[0-9]+$ && "$RAM" =~ ^[0-9]+$ && "$DISQUE" =~ ^[0-9]+$ ]] || erreur "CPU, RAM and DISQUE: numbers expected."
[[ "$NESTING" == "0" || "$NESTING" == "1" ]] || erreur "NESTING: 0 or 1."
if pct status "$CTID" >/dev/null 2>&1; then
    erreur "container $CTID already exists."
fi

# Template: downloaded into the template storage, kept only if its SHA-256 sum is the right one.
fichier="$(basename "${WILCO_LXC_URL%%\?*}")"
[[ "$fichier" == *.tar.zst ]] || erreur "WILCO_LXC_URL: a .tar.zst file is expected."
chemin="$(pvesm path "$STOCKAGE_MODELES:vztmpl/$fichier")"
if [[ "$WILCO_LXC_SHA256" =~ ^[0-9a-f]{64}$ ]]; then
    attendu="$WILCO_LXC_SHA256"
else
    info "Template checksum not pinned (unpublished copy): read from $WILCO_LXC_URL.sha256"
    attendu="$(curl -fsSL --proto '=https' --proto-redir '=https' "$WILCO_LXC_URL.sha256" | awk '{ print $1; exit }')"
fi
[[ "$attendu" =~ ^[0-9a-f]{64}$ ]] || erreur "template SHA-256 checksum not found ($WILCO_LXC_URL.sha256)."
if [[ -f "$chemin" ]] && [[ "$(sha256sum "$chemin" | cut -d' ' -f1)" == "$attendu" ]]; then
    info "Template already there: $chemin"
else
    info "Downloading template $fichier"
    mkdir -p "$(dirname "$chemin")"
    temporaire="$(mktemp "$chemin.XXXXXX")"
    trap 'rm -f "$temporaire"' EXIT
    curl -fSL --proto '=https' --proto-redir '=https' --progress-bar -o "$temporaire" "$WILCO_LXC_URL"
    [[ "$(sha256sum "$temporaire" | cut -d' ' -f1)" == "$attendu" ]] || erreur "template SHA-256 checksum differs: file discarded."
    mv -f "$temporaire" "$chemin"
    trap - EXIT
fi

reseau="name=eth0,bridge=$PONT,ip=$IP"
if [[ "$IP" != "dhcp" && -n "$PASSERELLE" ]]; then
    reseau+=",gw=$PASSERELLE"
fi
if [[ -n "$VLAN" ]]; then
    reseau+=",tag=$VLAN"
fi

info "Creating container $CTID ($NOM)"
pct create "$CTID" "$STOCKAGE_MODELES:vztmpl/$fichier" \
    --hostname "$NOM" --ostype debian --unprivileged 1 --features "nesting=$NESTING" --onboot 1 \
    --cores "$CPU" --memory "$RAM" --swap 256 --rootfs "$STOCKAGE:$DISQUE" --net0 "$reseau" \
    --description "wilco connector: outbound tunnel to the core, no inbound port."
pct start "$CTID"

info "Waiting for the container network"
# Default route; with a fixed IP without a gateway (core on the same subnet), the address set on eth0 is enough.
test_reseau='ip -4 route show default | grep -q .'
if [[ "$IP" != "dhcp" && -z "$PASSERELLE" ]]; then
    test_reseau='ip -4 addr show dev eth0 scope global | grep -q inet'
fi
reseau_pret=0
for _ in $(seq 1 30); do
    if pct exec "$CTID" -- sh -c "$test_reseau" 2>/dev/null; then
        reseau_pret=1
        break
    fi
    sleep 2
done
if [[ "$reseau_pret" -eq 0 ]]; then
    echo "Error: no network in container $CTID after 60 s (bridge $PONT, IP $IP): enrollment not started." >&2
    echo "  Once the network is fixed: pct exec $CTID -- wilco-connecteur enroler --coeur <url> --jeton - --empreinte-ac <fingerprint>" >&2
    exit 1
fi


if [[ -z "$coeur" || -z "$empreinte" || -z "$jeton" ]] && [[ "$interactif" -eq 1 ]]; then
    echo "Enrollment: values from the LXC tab of “Add a production”."
    [[ -n "$coeur" ]] || read -r -p "Core address (--coeur): " coeur
    [[ -n "$empreinte" ]] || read -r -p "CA fingerprint (--empreinte-ac): " empreinte
    [[ -n "$jeton" ]] || { read -r -s -p "Token (--jeton, no echo): " jeton; echo; }
fi
if [[ -z "$coeur" || -z "$empreinte" || -z "$jeton" ]]; then
    info "Container $CTID ready, not enrolled yet. To link it:"
    echo "  pct exec $CTID -- wilco-connecteur enroler --coeur <url> --jeton - --empreinte-ac <fingerprint>   (token on the input)"
    echo "  pct exec $CTID -- systemctl start wilco-connecteur"
    exit 0
fi

info "Enrollment: compare the link code below with the one in wilco, then approve."
# Token on the input of the container command: absent from the process list of the node.
pct exec "$CTID" -- wilco-connecteur enroler --coeur "$coeur" --jeton - --empreinte-ac "$empreinte" "${tls[@]}" <<< "$jeton"
jeton=""
pct exec "$CTID" -- systemctl start wilco-connecteur
info "Connector $CTID linked and started. Status: pct exec $CTID -- wilco-connecteur etat"
