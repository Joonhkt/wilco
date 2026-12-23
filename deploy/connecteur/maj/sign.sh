#!/usr/bin/env bash
# Signs the manifest of a connector image (off the core, on the publication workstation):
#   WILCO_CLE_IMAGES=<private key> deploy/connecteur/maj/sign.sh <version> <repository> <sha256:…> <registre|archive> <directory> [--retour-depuis <version>]
# → <directory>/wilco-connecteur-<version>.json and .json.sig (ECDSA P-256 / SHA-256 signature in DER, base64: cosign sign-blob format).
# --retour-depuis: signed rollback order, allowed only from that exact version (never by default).
# Archive mode: <directory>/wilco-connecteur-<version>.tar must exist (docker save by identifier, without tag); its SHA-256 is signed
# in the manifest ("archive" field) and verified by the VM before any docker load.
set -euo pipefail
version="${1:-}"; depot="${2:-}"; empreinte="${3:-}"; mode="${4:-}"; dossier="${5:-}"
retour=""
if [[ "${6:-}" == "--retour-depuis" ]]; then retour="${7:-}"; fi
re_version='^[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(\.[0-9]{1,4})?$'
if [[ ! "$version" =~ $re_version || ! "$empreinte" =~ ^sha256:[0-9a-f]{64}$ || ! "$mode" =~ ^(registre|archive)$ || -z "$dossier" \
      || ! "$depot" =~ ^[a-z0-9][a-z0-9._/:-]{0,199}$ || ( -n "$retour" && ! "$retour" =~ $re_version ) ]]; then
    echo "Usage: WILCO_CLE_IMAGES=<key> $0 <version> <repository> <sha256:…> <registre|archive> <directory> [--retour-depuis <version>]" >&2
    exit 2
fi
cle="${WILCO_CLE_IMAGES:-$HOME/.config/wilco-publication/cle-images.key}"
[[ -r "$cle" ]] || { echo "Unreadable private key: $cle (create it with image-key.sh)" >&2; exit 1; }
racine="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
case "$(realpath "$cle")" in "$racine"/*) echo "Refused: private key inside the repository." >&2; exit 2 ;; esac

mkdir -p "$dossier"
nom="$dossier/wilco-connecteur-$version.json"
emis="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
champ_retour=""
[[ -n "$retour" ]] && champ_retour=",\"retourDepuis\":\"$retour\""
if [[ "$mode" == archive ]]; then
    archive="$dossier/wilco-connecteur-$version.tar"
    [[ -f "$archive" ]] || { echo "Archive not found: $archive" >&2; exit 1; }
    champ_retour="$champ_retour,\"archive\":\"sha256:$(sha256sum "$archive" | cut -d' ' -f1)\""
fi
# Exact bytes signed: one line, without a final newline (the connector verifies the file as is).
printf '{"produit":"wilco-connecteur","version":"%s","image":"%s","empreinte":"%s","mode":"%s","emis":"%s"%s}' \
    "$version" "$depot" "$empreinte" "$mode" "$emis" "$champ_retour" > "$nom"
if grep -q "SIGSTORE PRIVATE KEY" "$cle"; then
    command -v cosign >/dev/null || { echo "cosign key: the cosign tool is missing." >&2; exit 1; }
    cosign sign-blob --yes --key "$cle" --tlog-upload=false --output-signature "$nom.sig" "$nom" >/dev/null
else
    openssl dgst -sha256 -sign "$cle" "$nom" | base64 -w0 > "$nom.sig"
fi
echo "Signed manifest: $nom (+ .sig)"
