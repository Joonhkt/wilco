#!/usr/bin/env bash
# Backs up the stack of this folder: the database, the volumes that go with it, the .env (pinned images), the version.
#   deploy/backup.sh [--stay-stopped] [folder]      by default ../wilco-backups/<date>, beside the sources
#   bash backup.sh [--stay-stopped] [folder]        next to docker-compose.yml, without the sources: by default wilco-backups/<date>
# wilco stops for the copy, so that the parts belong together, then starts again. SHA256SUMS is written last: a folder without it is not a
# backup, and deploy/restore.sh refuses it. cles.tgz holds the keys of wilco: keep it elsewhere, offline.
set -euo pipefail
umask 077
stay=; [[ "${1:-}" != "--stay-stopped" ]] || { stay=1; shift; }
root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd) backups=wilco-backups
[[ -f "$root/docker-compose.yml" ]] || root=$(dirname "$root") backups=../wilco-backups
folder=$(realpath -m "${1:-$root/$backups/$(date +%Y-%m-%d-%H%M%S)}")
cd "$root"

[[ ! -e "$folder" ]] || { echo "!! $folder already exists" >&2; exit 1; }
config=$(docker compose config)
project=$(sed -n 's/^name: //p' <<< "$config")
for volume in connecteur-data api-data cles; do
  docker volume inspect "${project}_$volume" > /dev/null
done

[[ -n "$(docker compose ps -q --status running postgres)" ]] || docker compose up -d --wait postgres
# The image in use, not the one of the new sources: nothing to download while wilco is stopped.
image=$(docker inspect --format '{{.Image}}' "$(docker compose ps -q postgres)")
mkdir -p "$folder"
mapfile -t others < <(docker compose ps -q | grep -vxF "$(docker compose ps -q postgres)")
finish() {
  [[ -n "$stay" || ${#others[@]} -eq 0 ]] || docker start "${others[@]}" > /dev/null
  [[ -f "$folder/SHA256SUMS" ]] || echo "!! No backup: $folder is not complete" >&2
}
trap finish EXIT
# Images of a service: the one of its container (nothing once wilco is down), the one that the .env and the compose file name.
used() { docker compose ps -aq "$1" 2> /dev/null | xargs -r docker inspect --format '{{.Image}}' | sed -n 1p; }
planned() { awk -v service="  $1:" '/^[^ ]/ { all = $0 == "services:" } /^  [^ ]/ { it = all && $0 == service } it && /^    image: / { print $2 }' <<< "$config"; }
# The tag that is a version: the image may have others, in any order. An image that is gone still has its name.
api=$(used api) || api=
api=${api:-$(planned api)}
version=$({ docker image inspect --format '{{join .RepoTags "\n"}}' "$api" 2> /dev/null || echo "$api"; } |
  sed -nE 's/^.*:([0-9]+\.[0-9]+\.[0-9]+(-[^:/]*)?)$/\1/p' | tail -n 1) || version=
# The .env may already name the next version: the copy keeps the images in use, the ones that go with this database.
touch "$folder/env"
[[ ! -f .env ]] || cp .env "$folder/env"
keep() { # variable, value
  sed -i "/^$1=/d" "$folder/env"
  [[ -z "$(tail -c 1 "$folder/env")" ]] || echo >> "$folder/env"
  echo "$1=$2" >> "$folder/env"
  echo "== env: $1 set to what is in use ($2)"
}
for service in api web portail; do
  now=$(used "$service") || now=
  next=$(planned "$service")
  [[ -z "$now" || -z "$next" || "$(docker image inspect --format '{{.Id}}' "$next" 2> /dev/null)" == "$now" ]] || keep "WILCO_${service^^}_IMAGE" "$now"
done
named=$(sed -n 's/^WILCO_VERSION=//p' "$folder/env" | tail -n 1)
[[ -z "$version" || -z "$named" || "$named" == "$version" ]] || keep WILCO_VERSION "$version"
[[ ${#others[@]} -eq 0 ]] || docker stop "${others[@]}" > /dev/null

docker compose exec -T postgres pg_dump -Fc -U wilco wilco > "$folder/wilco.dump"
for volume in connecteur-data api-data cles; do
  docker run --rm --network none --entrypoint tar -v "${project}_$volume:/from:ro" "$image" cz -C /from . > "$folder/$volume.tgz"
  tar tzf "$folder/$volume.tgz" > /dev/null
done
echo "${version:-unknown}" > "$folder/version"
sums=$(cd "$folder" && sha256sum wilco.dump connecteur-data.tgz api-data.tgz env version)
echo "$sums" > "$folder/SHA256SUMS"
echo "== $folder (wilco $(cat "$folder/version"))"
echo "== cles.tgz holds the keys of wilco: move it elsewhere, offline"
