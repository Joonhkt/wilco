#!/usr/bin/env bash
# Builds the LXC template of the connector: docker build, docker create then docker export, compressed with zstd.
# Usage: deploy/connecteur/lxc/build.sh <version>   →  artefacts/wilco-connecteur-<version>-debian13-amd64.tar.zst (+ .sha256)
# Without root: only Docker is required (and zstd, sha256sum, tar).
set -euo pipefail

version="${1:-}"
if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?$ ]]; then
    echo "Usage: $0 <version>  (e.g. 1.0.0)" >&2
    exit 2
fi
for outil in docker zstd sha256sum tar; do
    command -v "$outil" >/dev/null || { echo "Missing tool: $outil" >&2; exit 1; }
done

racine="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
sortie="${WILCO_ARTEFACTS:-$racine/artefacts}"
nom="wilco-connecteur-${version}-debian13-amd64"
image="wilco-connecteur-lxc:${version}"
mkdir -p "$sortie"

docker build --pull -f "$racine/deploy/connecteur/lxc/Dockerfile" --build-arg "VERSION=$version" -t "$image" "$racine"

conteneur="$(docker create "$image")"
temporaire="$(mktemp -d)"
trap 'docker rm -f "$conteneur" >/dev/null 2>&1 || true; rm -rf "$temporaire"' EXIT

docker export -o "$temporaire/rootfs.tar" "$conteneur"
# Docker traces that are pointless in an LXC container.
tar --delete -f "$temporaire/rootfs.tar" .dockerenv 2>/dev/null || true
zstd -q -19 -T0 -f "$temporaire/rootfs.tar" -o "$sortie/$nom.tar.zst"
(cd "$sortie" && sha256sum "$nom.tar.zst" > "$nom.tar.zst.sha256")

echo "Template: $sortie/$nom.tar.zst ($(du -h "$sortie/$nom.tar.zst" | cut -f1))"
echo "SHA-256: $(cut -d' ' -f1 "$sortie/$nom.tar.zst.sha256")"
