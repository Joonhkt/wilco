#!/usr/bin/env bash
# Update tool of the connector (Docker VM of the connector, root, systemd timer every 5 min).
# The core only ASKS (demande.json, written by the connector): everything is judged here, by the RUNNING image (already verified), in a
# throwaway container without network ("maj decider"): manifest signature against the pinned key, version never older (except signed
# rollback), maintenance window. Then: image pulled by its digest, switchover, health check (the new version must report
# within the configured timeout), otherwise automatic return to the previous image. Last run in resultat.json (shown by the core).
# Variables: WILCO_PILE (directory of docker-compose.yml and .env, /opt/wilco-connecteur), WILCO_MAJ_DOSSIER (/var/lib/wilco-connecteur-maj),
# WILCO_MAJ_VERROU (/run/wilco-connecteur-maj.lock), WILCO_MAJ_PAS (15 s between two health checks).
set -euo pipefail

pile="${WILCO_PILE:-/opt/wilco-connecteur}"
echange="${WILCO_MAJ_DOSSIER:-/var/lib/wilco-connecteur-maj}"
env_fichier="$pile/.env"
# Switchover in progress (previous image, its identifier, targeted version, time, timeout): next to the .env, owned by root. Never in the exchange
# directory, where the connector writes: it must not be able to choose the image restored by the rollback.
etat="$pile/.bascule-en-cours"
pas="${WILCO_MAJ_PAS:-15}"
re_version='^[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(\.[0-9]{1,4})?$'

exec 9>"${WILCO_MAJ_VERROU:-/run/wilco-connecteur-maj.lock}"
flock -n 9 || exit 0

# Exchange directory absent (tool installed before it, connector removed): nothing to do.
[[ -d "$echange" ]] || exit 0

entree="$(mktemp -d)"
chmod 755 "$entree"
# Writes to the exchange directory (where the connector writes too): prepared in a root-owned directory, alongside, on the same disk, then
# renamed (mv -T): a link put in place of the file is replaced, never followed.
prive="$(mktemp -d "$(dirname "$echange")/.wilco-connecteur-maj.XXXXXX")"
chmod 700 "$prive"
trap 'rm -rf "$entree" "$prive"' EXIT
if [[ "$(stat -c %d "$prive")" != "$(stat -c %d "$echange")" ]]; then
    echo "Exchange directory $echange is on another disk than $(dirname "$echange"): safe writing impossible" >&2
    exit 1
fi

ecrire_echange() { # name; content on standard input
    cat > "$prive/$1"
    chmod 644 "$prive/$1"
    mv -fT "$prive/$1" "$echange/$1"
}

# "maj" command of the running image: without network, configuration and exchange directory read-only.
outil() {
    docker run --rm --network none --read-only --cap-drop ALL --security-opt no-new-privileges:true --user 1654:1654 \
        -e "TZ=${TZ:-Europe/Paris}" -v /etc/wilco-connecteur:/etc/wilco-connecteur:ro \
        -v "$echange:/var/lib/wilco-connecteur/maj:ro" -v "$entree:/entree:ro" \
        --entrypoint dotnet "$courante_id" Wilco.Connecteur.Host.dll maj "$@"
}

resultat() { # issue code version
    printf '{"issue":"%s","code":"%s","version":"%s","depuis":"%s","le":"%s"}' "$1" "$2" "$3" "$courante" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
        | ecrire_echange resultat.json
    echo "Update: $1 $2 $3"
}

# Rollback: the previous tag is put back on the identifier pinned at the start (a reference by digest, "repository@sha256:…", cannot
# be moved), then the previous connector restarted.
retour_arriere() { # code
    [[ "$courante" == *@sha256:* ]] || docker tag "$courante_id" "$courante" || true
    sed -i "s|^WILCO_CONNECTEUR_IMAGE=.*|WILCO_CONNECTEUR_IMAGE=$courante|" "$env_fichier"
    if ! docker compose --project-directory "$pile" up -d connecteur >/dev/null; then
        # Switchover left for the next run, marked "retour": it redoes the rollback without judging health again.
        grep -qx retour "$etat" 2>/dev/null || echo retour >> "$etat"
        echo "Rollback: restarting the previous connector failed ($courante), new attempt at the next run" >&2
        exit 1
    fi
    resultat retour-arriere "$1" "$cible"
    rm -f "$echange/demande.json" "$etat"
    exit 0
}

# Health check until the deadline (switchover time + timeout + 1 min), at least one attempt: healthy → end, otherwise rollback.
controler_sante() {
    local echeance
    echeance=$(( $(date -u -d "$bascule" +%s) + minutes * 60 + 60 ))
    while :; do
        sleep "$pas"
        case "$(outil sante --version "$cible" --bascule "$bascule" || true)" in
            ok) resultat ok sain "$cible"; rm -f "$echange/demande.json" "$etat"; exit 0 ;;
            retour-arriere) break ;;
        esac
        (( $(date -u +%s) < echeance )) || break
    done
    retour_arriere sans-nouvelles
}

# Interrupted switchover (tool killed, VM restarted during the health check): finished or undone before anything else, with the previous image
# recorded at the time of the switchover (the .env already designates the new one).
if [[ -f "$etat" ]]; then
    phase=""
    { read -r courante; read -r courante_id; read -r cible; read -r bascule; read -r minutes; read -r phase; } < "$etat" || true
    if [[ -z "${courante:-}" || "$courante" == *'|'* || ! "${courante_id:-}" =~ ^sha256:[0-9a-f]{64}$ || ! "${cible:-}" =~ $re_version
          || ! "${bascule:-}" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ || ! "${minutes:-}" =~ ^[0-9]{1,4}$ ]]; then
        echo "Unreadable interrupted switchover ($etat): fix by hand (previous image in $echange/precedente)" >&2
        exit 1
    fi
    [[ "$phase" == retour ]] && retour_arriere sans-nouvelles
    echo "Switchover to $cible interrupted: health check resumed"
    controler_sante
fi

[[ -f "$echange/demande.json" ]] || exit 0

courante="$(sed -n 's/^WILCO_CONNECTEUR_IMAGE=//p' "$env_fichier" | tail -1)"
[[ -n "$courante" ]] || { echo "WILCO_CONNECTEUR_IMAGE missing from $env_fichier" >&2; exit 1; }
# Running image pinned by its identifier: a tag loaded later can change neither the decision tool nor the rollback.
courante_id="$(docker image inspect --format '{{.Id}}' "$courante" 2>/dev/null || true)"
[[ "$courante_id" =~ ^sha256:[0-9a-f]{64}$ ]] || { echo "Running image not found: $courante" >&2; exit 1; }

read -r source version < <(outil source; echo) || true
[[ -n "${source:-}" && "${version:-}" =~ $re_version ]] || { resultat refus source-absente "${version:-?}"; rm -f "$echange/demande.json"; exit 0; }
base="${source//\{version\}/$version}"
nom="wilco-connecteur-$version"

recuperer() { # file → $entree/<file>
    case "$base" in
        file://*) cp -f "${base#file://}/$1" "$entree/$1" 2>/dev/null ;;
        https://*) curl -fsSL --proto '=https' --proto-redir '=https' --max-time 600 -o "$entree/$1" "$base/$1" ;;
        *) return 1 ;;
    esac
}
recuperer "$nom.json" && recuperer "$nom.json.sig" || true
chmod 644 "$entree"/* 2>/dev/null || true

decision="$(outil decider --manifeste "/entree/$nom.json" --signature "/entree/$nom.json.sig")"
case "$decision" in
    rien) exit 0 ;;
    attendre\ *) resultat attente "${decision#attendre }" "$version"; exit 0 ;;
    refuser\ *) resultat refus "${decision#refuser }" "$version"; rm -f "$echange/demande.json"; exit 0 ;;
    appliquer\ *) read -r _ reference mode cible minutes archive <<< "$decision" ;;
    *) echo "Unreadable decision: $decision" >&2; exit 1 ;;
esac

# Image pulled by its signed digest (content addressed). An archive: signed SHA-256 verified BEFORE loading, a single image and no
# tag (nothing can overwrite an existing tag), then the loaded identifier compared with the signed digest.
empreinte="${reference##*@}"
archive_sure() { # file → 0 if the archive holds a single image, without tag
    local manifeste index
    manifeste="$(tar -xOf "$1" manifest.json 2>/dev/null)" || return 1
    [[ "$(grep -o '"Config"' <<< "$manifeste" | wc -l)" == 1 ]] || return 1
    grep -Eq '"RepoTags":[[:space:]]*\[[[:space:]]*"' <<< "$manifeste" && return 1
    index="$(tar -xOf "$1" index.json 2>/dev/null || true)"
    grep -Eq 'io\.containerd\.image\.name|org\.opencontainers\.image\.ref\.name' <<< "$index" && return 1
    return 0
}
if [[ "$mode" == registre ]]; then
    docker pull -q "$reference" >/dev/null || { resultat refus image-introuvable "$cible"; rm -f "$echange/demande.json"; exit 0; }
    nouvelle="$reference"
else
    recuperer "$nom.tar" || { resultat refus image-introuvable "$cible"; rm -f "$echange/demande.json"; exit 0; }
    if [[ ! "$archive" =~ ^sha256:[0-9a-f]{64}$ || "sha256:$(sha256sum "$entree/$nom.tar" | cut -d' ' -f1)" != "$archive" ]]; then
        resultat refus archive-differente "$cible"; rm -f "$echange/demande.json"; exit 0
    fi
    archive_sure "$entree/$nom.tar" || { resultat refus archive-etiquetee "$cible"; rm -f "$echange/demande.json"; exit 0; }
    # Loading or reading the archive failed (disk full, damaged archive): refusal written, the core learns of it.
    chargee="$(docker load -q -i "$entree/$nom.tar" | sed -n 's/^Loaded image\( ID\)\?: //p' | tail -1)" \
        || { resultat refus chargement-impossible "$cible"; rm -f "$echange/demande.json"; exit 0; }
    chargee_id="$(docker image inspect --format '{{.Id}}' "$chargee" 2>/dev/null || true)"
    # The identifier depends on the storage: digest of the manifest (containerd, Docker 29 of the publication workstation) or of the configuration
    # (overlay2, Debian's docker.io). The second is read from the archive, authentic since its signed SHA-256 has just been verified.
    config="sha256:$(tar -xOf "$entree/$nom.tar" manifest.json | sed -n 's|.*"Config":"\(blobs/sha256/\)\{0,1\}\([0-9a-f]\{64\}\).*|\2|p' | head -1)" \
        || { resultat refus chargement-impossible "$cible"; rm -f "$echange/demande.json"; exit 0; }
    if [[ -z "$chargee_id" || ( "$chargee_id" != "$empreinte" && "$chargee_id" != "$config" ) ]]; then
        resultat refus empreinte-differente "$cible"; rm -f "$echange/demande.json"; exit 0
    fi
    nouvelle="wilco-connecteur-verifiee:$cible"
    docker tag "$chargee_id" "$nouvelle"
fi

# Switchover: the previous image kept for the rollback (precedente: for reading; the switchover in progress is authoritative), recorded BEFORE the
# change of the .env; any failure afterwards leads to the rollback.
[[ "$minutes" =~ ^[0-9]{1,4}$ ]] || { echo "Unreadable health timeout: $minutes" >&2; exit 1; }
printf '%s\n' "$courante" | ecrire_echange precedente
bascule="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
printf '%s\n' "$courante" "$courante_id" "$cible" "$bascule" "$minutes" > "$etat.tmp"
chmod 600 "$etat.tmp"
mv -f "$etat.tmp" "$etat"
if ! sed -i "s|^WILCO_CONNECTEUR_IMAGE=.*|WILCO_CONNECTEUR_IMAGE=$nouvelle|" "$env_fichier" \
    || ! docker compose --project-directory "$pile" up -d connecteur >/dev/null; then
    retour_arriere bascule-en-echec
fi
controler_sante
