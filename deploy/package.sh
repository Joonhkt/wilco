#!/usr/bin/env bash
# The files of a release page, for a server that downloads the images instead of building them:
#   deploy/package.sh <registry> <folder>      e.g. ghcr.io/joonhkt/
# docker-compose.yml with this registry by default (enough to start), demo.env (the demo), wilco-backup.tar.gz (backup.sh and restore.sh).
set -euo pipefail
registry=${1:?usage: deploy/package.sh <registry> <folder>}
out=$(realpath -e "${2:?usage: deploy/package.sh <registry> <folder>}")
cd "$(dirname "${BASH_SOURCE[0]}")/.."
[[ "$registry" =~ ^[a-z0-9.:/-]+/$ ]] || { echo "!! The registry ends with a slash: ghcr.io/joonhkt/" >&2; exit 1; }
[[ "$out" != "$PWD" ]] || { echo "!! Another folder than the sources: their docker-compose.yml would be replaced" >&2; exit 1; }
sed -e "s/\r\$//" -e "s|\${WILCO_REGISTRY-}|\${WILCO_REGISTRY-$registry}|g" docker-compose.yml > "$out/docker-compose.yml"
cat > "$out/demo.env" <<'DEMO'
# The demo, with fake Proxmox clusters and its own data: docker compose --env-file demo.env up -d     then http://localhost:8088
# It has no sign-in: reachable from this machine only. Its own ports: a real wilco can run beside it.
COMPOSE_PROJECT_NAME=wilco-demo
COMPOSE_PROFILES=demo
WILCO_EDITION=-demo
WILCO_BIND=127.0.0.1:
WILCO_HTTP_PORT=8088
WILCO_PORT=8453
WILCO_TUNNEL_PORT=7434
WILCO_PORTAIL_PORT=8454
DEMO
tar czf "$out/wilco-backup.tar.gz" --owner=0 --group=0 --mode=755 -C deploy backup.sh restore.sh
echo "== $out"
