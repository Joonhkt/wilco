#!/usr/bin/env bash
# Builds the images of the stack (docker-compose.yml has no "build:"):
#   deploy/build-images.sh <version> [demo]
# Tags: ${WILCO_REGISTRY}wilco-<name>[-demo]:<version>, the ones the compose file reads (no prefix by default: local images). Then:
#   docker compose up -d
# With "demo": wilco-api-demo and wilco-web-demo images (Dev mode, demo package), fake Proxmox and fake directory, plus the portal (no
# edition, also started by the demo). Without "demo": api, web, portal, connector. Can be run from anywhere, always builds from the root of
# the repository. The demo has no sign-in: its images are pinned in .env.demo, NEVER in the .env, which a real installation reads. Start it with:
#   docker compose -p wilco-demo --env-file .env.demo --profile demo up -d
# --pull: base images (aspnet, sdk, alpine) are read again from the registry at every build, never the cached ones (security fixes).
# Pinning (try it on a test installation first): api, web and portal are pinned by their local ID (sha256:<.Id>, always present, even for
# an image built here and never pushed: no RepoDigests) in image-digests-<version>.env (record of the version, with the base images) and in
# the .env of the stack next to the compose file (created if missing; WILCO_API_IMAGE, WILCO_WEB_IMAGE, WILCO_PORTAIL_IMAGE, read by
# docker-compose.yml): docker compose up -d starts exactly these images, even if a tag is moved later. Only the .env of this folder is
# (or its .env.demo) is rewritten: the previous installation (.prev) keeps its own IDs. To go back to a version: copy the lines of its record into the .env (the
# image must still be on the host). Unreadable ID: stop, .env untouched.
set -euo pipefail
version=${1:?usage: deploy/build-images.sh <version> [demo]}
edition=${2:-}
registry=${WILCO_REGISTRY-}
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"

[[ -z "$edition" || "$edition" == "demo" ]] || { echo "Unknown edition: $edition (demo, or nothing)" >&2; exit 1; }
source_version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props 2>/dev/null | tr -d "\r" | head -1 || true)
[[ -z "$source_version" || "$source_version" == "$version" ]] \
  || echo "!! These sources are version $source_version, not $version: get the sources of $version first." >&2

declare -A pins=() names=()

# Digest of <image:tag> in the local store (RepoDigests of the same repository), empty if the store has none (base images).
digest() {
  local image=$1
  { docker image inspect --format '{{range .RepoDigests}}{{println .}}{{end}}' "$image" 2>/dev/null || true; } \
    | awk -F@ -v repo="${image%:*}" '$1 == repo { print $2; exit }'
}

# Local ID of <image:tag> (sha256:<64 hex>), empty if unreadable.
local_id() {
  local id
  id=$(docker image inspect --format '{{.Id}}' "$1" 2>/dev/null || true)
  [[ "$id" =~ ^sha256:[0-9a-f]{64}$ ]] && echo "$id"
  return 0
}

build() { # <name> <dockerfile> [target] [compose variable]
  local name=$1 dockerfile=$2 target=${3:-} variable=${4:-} image e
  image="${registry}${name}:${version}"
  echo "== $name:$version"
  # The base images carry their own version label (24.04): replaced by that of wilco.
  docker build --pull -f "$dockerfile" ${target:+--target "$target"} --label "org.opencontainers.image.version=${version}" -t "$image" .
  [[ -n "$variable" ]] || return 0
  e=$(local_id "$image")
  [[ -n "$e" ]] || { echo "!! $image: unreadable local ID, stopping (.env unchanged)" >&2; exit 1; }
  pins[$variable]="$e"
  names[$variable]="$image"
}

# Record of the version and .env of the stack (.env.demo for the demo): only the WILCO_*_IMAGE lines built here are replaced (content, permissions and owner of
# the .env are kept).
pin() {
  local record="$root/image-digests-${version}${edition:+-$edition}.env" env="$root/.env${edition:+.$edition}" variables tmp base b
  variables=$(printf '%s\n' "${!pins[@]}" | sort)
  {
    echo "# Images of wilco $version${edition:+ ($edition)}, built on $(date -u +%Y-%m-%dT%H:%MZ): copy into the .env${edition:+.$edition} of the stack."
    for base in mcr.microsoft.com/dotnet/aspnet:10.0 mcr.microsoft.com/dotnet/sdk:10.0; do
      b=$(digest "$base")
      echo "# base: $base${b:+@$b}"
    done
    for v in $variables; do echo "# $v: ${names[$v]}"; echo "$v=${pins[$v]}"; done
  } > "$record"
  echo "== digests: $record"
  grep -v '^#' "$record"
  if [[ ! -f "$env" && "$edition" == "demo" ]]; then
    # The demo has no sign-in: reachable from this machine only.
    cat > "$env" <<DEMO
# wilco demo: docker compose -p wilco-demo --env-file .env.demo --profile demo up -d
WILCO_EDITION=-demo
WILCO_BIND=127.0.0.1:
DEMO
  fi
  [[ -f "$env" ]] || touch "$env"
  if [[ "$edition" == "demo" ]]; then
    # The fake services have no pinned variable: the demo reads them by prefix and version.
    tmp=$(mktemp)
    grep -vE '^WILCO_(REGISTRY|VERSION)=' "$env" > "$tmp" || true
    printf 'WILCO_REGISTRY=%s\nWILCO_VERSION=%s\n' "$registry" "$version" >> "$tmp"
    cat "$tmp" > "$env"
    rm -f "$tmp"
  fi
  tmp=$(mktemp)
  grep -vE "^($(printf '%s\n' $variables | paste -sd'|'))=" "$env" > "$tmp" || true
  grep -v '^#' "$record" >> "$tmp"
  cat "$tmp" > "$env"
  rm -f "$tmp"
  echo "== $env: images pinned"
}

if [[ "$edition" == "demo" ]]; then
  build wilco-api-demo Wilco.Api/Dockerfile demo WILCO_API_IMAGE
  build wilco-web-demo Wilco.Web/Dockerfile demo WILCO_WEB_IMAGE
  build wilco-portail Wilco.Portail/Dockerfile "" WILCO_PORTAIL_IMAGE
  build wilco-fakepve Wilco.FakePve/Dockerfile
  echo "== wilco-fakeldap:$version"
  docker build --pull -f Wilco.FakePve/FakeLdap/Dockerfile -t "${registry}wilco-fakeldap:${version}" Wilco.FakePve/FakeLdap
else
  build wilco-api Wilco.Api/Dockerfile "" WILCO_API_IMAGE
  build wilco-web Wilco.Web/Dockerfile "" WILCO_WEB_IMAGE
  build wilco-portail Wilco.Portail/Dockerfile "" WILCO_PORTAIL_IMAGE
  # Connector: pinned on its VM by the signed manifest (deploy/connecteur/publish.sh, update tool), not by this .env.
  build wilco-connecteur Wilco.Connecteur.Host/Dockerfile
fi
pin
