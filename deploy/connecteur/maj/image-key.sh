#!/usr/bin/env bash
# Publication key of the connector images (ECDSA P-256), created ONCE on the publication workstation, OUTSIDE the repository and the core:
#   deploy/connecteur/maj/image-key.sh [directory]   (default ~/.config/wilco-publication)
# → cle-images.key (private, 0600: keep it offline, never copied to the core or committed) and cle-images.pem (public: pinned on
#   each connector at installation by "maj cle"). A cosign key (cosign generate-key-pair) is accepted too: same curve, same format.
set -euo pipefail
umask 077
racine="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
dossier="$(realpath -m "${1:-$HOME/.config/wilco-publication}")"
case "$dossier/" in
    "$racine"/*) echo "Refused: the private key never goes into the repository ($racine)." >&2; exit 2 ;;
esac
command -v openssl >/dev/null || { echo "Missing tool: openssl" >&2; exit 1; }
mkdir -p "$dossier"
if [[ -e "$dossier/cle-images.key" ]]; then
    echo "A key already exists: $dossier/cle-images.key (nothing is replaced)." >&2
    exit 1
fi
openssl ecparam -name prime256v1 -genkey -noout -out "$dossier/cle-images.key"
openssl ec -in "$dossier/cle-images.key" -pubout -out "$dossier/cle-images.pem" 2>/dev/null
chmod 600 "$dossier/cle-images.key"
chmod 644 "$dossier/cle-images.pem"
echo "Private key: $dossier/cle-images.key (offline, backed up separately)"
echo "Public key: $dossier/cle-images.pem"
echo "SHA-256 fingerprint: $(openssl pkey -pubin -in "$dossier/cle-images.pem" -outform DER | sha256sum | cut -d' ' -f1)"
