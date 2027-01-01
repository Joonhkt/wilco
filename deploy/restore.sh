#!/usr/bin/env bash
# Puts back a backup of deploy/backup.sh, on the installation that made it:
#   deploy/restore.sh <folder>      or, next to docker-compose.yml without the sources: bash restore.sh <folder>
# Everything is checked before anything changes, and the present state is backed up first. wilco stays stopped: the last lines say how to
# start the version of the backup. The keys (cles.tgz) are not touched.
set -euo pipefail
folder=$(realpath -e "${1:?usage: deploy/restore.sh <folder>}")
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd) root=
[[ -f "$here/docker-compose.yml" ]] && root=$here || root=$(dirname "$here")
cd "$root"

[[ -f "$folder/SHA256SUMS" ]] || { echo "!! $folder is not a complete backup" >&2; exit 1; }
for part in wilco.dump connecteur-data.tgz api-data.tgz env version; do
  grep -q "  $part\$" "$folder/SHA256SUMS" || { echo "!! $part is missing" >&2; exit 1; }
done
(cd "$folder" && sha256sum --check --quiet --strict SHA256SUMS)
# The sums only say that the files did not change since the backup: an archive that was already cut is refused here.
for volume in connecteur-data api-data; do
  tar tzf "$folder/$volume.tgz" > /dev/null || { echo "!! $volume.tgz cannot be read: nothing was changed" >&2; exit 1; }
done
version=$(cat "$folder/version")
start="Start wilco $version" checkout="git checkout v$version" env="cp $folder/env .env"
[[ "$version" != unknown ]] || start="Its number could not be read. Start the version of this backup" checkout="git checkout <its tag>"
# Without the sources: the file of that version, from its release page. It names its images: pinned ones would hold back the next update.
[[ "$root" != "$here" ]] || env="grep -v '_IMAGE=sha256:' $folder/env > .env" checkout="curl -LO https://github.com/Joonhkt/wilco/releases/download/v$version/docker-compose.yml"
project=$(docker compose config | sed -n 's/^name: //p')

echo "Everything done in wilco since this backup of wilco $version will be lost: $folder"
read -r -p "Type yes to go on: " answer || answer=
[[ "$answer" == yes ]] || { echo "Nothing was changed."; exit 1; }

now="$(dirname "$folder")/before-restore-$(date +%Y-%m-%d-%H%M%S)"
bash "$here/backup.sh" --stay-stopped "$now"
image=$(docker inspect --format '{{.Image}}' "$(docker compose ps -q postgres)")
state="nothing was changed, docker compose up -d starts wilco again"
trap '[[ -z "$state" ]] || echo "!! Stopped: $state" >&2' EXIT

on_postgres() { docker compose exec -T postgres "$@"; }
on_postgres dropdb --if-exists -U wilco wilco_back
on_postgres createdb -U wilco wilco_back
on_postgres pg_restore --single-transaction --exit-on-error -U wilco -d wilco_back < "$folder/wilco.dump"

state="wilco is half restored, bash $here/restore.sh $now puts back what was there"
on_postgres dropdb --if-exists -U wilco wilco_old
on_postgres psql -q -1 -v ON_ERROR_STOP=1 -U wilco -d postgres \
  -c 'ALTER DATABASE wilco RENAME TO wilco_old' -c 'ALTER DATABASE wilco_back RENAME TO wilco'
for volume in connecteur-data api-data; do
  docker run --rm -i --network none --entrypoint sh -v "${project}_$volume:/to" "$image" \
    -c 'find /to -mindepth 1 -delete && tar xzp -C /to' < "$folder/$volume.tgz"
done
on_postgres dropdb -U wilco wilco_old
state=

cat <<END
== Restored. $start, with its own files and its own images:
  $checkout
  $env
  docker compose up -d
What was there before is in $now. To come back to it: the files of that version again, then bash $here/restore.sh $now
END
