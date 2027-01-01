#!/usr/bin/env bash
# The installation kit of a release, for a server that downloads the images instead of building them:
#   deploy/package.sh <registry> [folder]      e.g. ghcr.io/joonhkt/ ; writes wilco-<version>.tar.gz in the folder (the current one by default)
# Inside, in wilco/: docker-compose.yml with this registry by default, demo.env (the demo), backup.sh and restore.sh, the license.
set -euo pipefail
registry=${1:?usage: deploy/package.sh <registry> [folder]}
out=$(realpath "${2:-.}")
cd "$(dirname "${BASH_SOURCE[0]}")/.."
[[ "$registry" =~ ^[a-z0-9.:/-]+/$ ]] || { echo "!! The registry ends with a slash: ghcr.io/joonhkt/" >&2; exit 1; }
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | tr -d "\r" | head -1)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/wilco/deploy"
sed -e "s/\r\$//" -e "s|\${WILCO_REGISTRY-}|\${WILCO_REGISTRY-$registry}|g" docker-compose.yml > "$work/wilco/docker-compose.yml"
cat > "$work/wilco/demo.env" <<'DEMO'
# The demo, with fake Proxmox clusters and its own data: docker compose --env-file demo.env up -d     then http://localhost:8080
# It has no sign-in: reachable from this machine only.
COMPOSE_PROJECT_NAME=wilco-demo
COMPOSE_PROFILES=demo
WILCO_EDITION=-demo
WILCO_BIND=127.0.0.1:
DEMO
cp deploy/backup.sh deploy/restore.sh "$work/wilco/deploy/"
cp LICENSE "$work/wilco/"
tar czf "$out/wilco-$version.tar.gz" --owner=0 --group=0 -C "$work" wilco
echo "== $out/wilco-$version.tar.gz"
