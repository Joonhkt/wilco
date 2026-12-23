#!/usr/bin/env bash
# Publishes the connector of a version, in ONE command (after validation), SIGNED image (manifest signed by the publication key,
# off the core: maj/image-key.sh):
#   WILCO_REGISTRE=<registry> deploy/connecteur/publish.sh <version>
#     WILCO_REGISTRE=localhost:5000            local registry (test): image pushed, manifest in WILCO_MANIFESTES (artefacts/maj)
#     WILCO_REGISTRE=fichier:/srv/wilco-maj    without registry (test): docker save archive + manifest in that directory
#     WILCO_GHCR=<GitHub owner>                ghcr.io/<owner>: image, LXC template and GitHub release with the manifest
# 1. image <registry>/wilco-connecteur:<version> (+ :latest), pushed (docker login done beforehand);
# 2. signed wilco-connecteur-<version>.json manifest (version, image digest): WILCO_CLE_IMAGES (private key, outside the repository);
# 3. with WILCO_GHCR only: LXC template (build.sh) and GitHub release v<version> of the WILCO_DEPOT repository (default <owner>/wilco).
set -euo pipefail

version="${1:-}"
if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?$ ]]; then
    echo "Usage: WILCO_REGISTRE=<registry>|fichier:<directory> (or WILCO_GHCR=<owner>) $0 <version>  (e.g. 1.0.0)" >&2
    exit 2
fi
registre="${WILCO_REGISTRE:-}"
if [[ -z "$registre" && -n "${WILCO_GHCR:-}" ]]; then
    registre="ghcr.io/${WILCO_GHCR,,}"
fi
if [[ -z "$registre" ]]; then
    echo "WILCO_REGISTRE (or WILCO_GHCR) not set: where to publish the connector image." >&2
    exit 2
fi
racine="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
sortie="${WILCO_ARTEFACTS:-$racine/artefacts}"
manifestes="${WILCO_MANIFESTES:-$sortie/maj}"
signer="$racine/deploy/connecteur/maj/sign.sh"
[[ -r "${WILCO_CLE_IMAGES:-$HOME/.config/wilco-publication/cle-images.key}" ]] \
    || { echo "Publication key not found: deploy/connecteur/maj/image-key.sh, then WILCO_CLE_IMAGES=<private key>." >&2; exit 1; }
depot="${WILCO_DEPOT:-${WILCO_GHCR:+${WILCO_GHCR,,}/wilco}}"

build_image() { # tags…
    # WILCO_IMAGE_LOCALE: image already built on this workstation (test without access to the base images): tagged, neither built nor pulled.
    if [[ -n "${WILCO_IMAGE_LOCALE:-}" ]]; then
        docker image inspect "$WILCO_IMAGE_LOCALE" >/dev/null || { echo "Local image not found: $WILCO_IMAGE_LOCALE" >&2; exit 1; }
        for e in "$@"; do docker tag "$WILCO_IMAGE_LOCALE" "$e"; done
        return 0
    fi
    local etiquettes=()
    for e in "$@"; do etiquettes+=(-t "$e"); done
    docker build --pull -f "$racine/Wilco.Connecteur.Host/Dockerfile" \
        --build-arg "VERSION=$version" --build-arg "SOURCE=${depot:+https://github.com/$depot}" "${etiquettes[@]}" "$racine"
}

if [[ "$registre" == fichier:* ]]; then
    dossier="${registre#fichier:}"
    mkdir -p "$dossier"
    echo "› Archive $dossier/wilco-connecteur-$version.tar"
    build_image "wilco-connecteur:$version"
    id="$(docker image inspect --format '{{.Id}}' "wilco-connecteur:$version")"
    # By identifier: the archive carries no tag (the VM refuses any archive that is tagged or has several images).
    docker save -o "$dossier/wilco-connecteur-$version.tar" "$id"
    "$signer" "$version" wilco-connecteur "$id" archive "$dossier"
    echo "Source to set on the connector: file://$dossier"
    exit 0
fi

image="${registre,,}/wilco-connecteur"
echo "› Image $image:$version"
build_image "$image:$version" "$image:latest"
docker push "$image:$version"
docker push "$image:latest"
empreinte="$(docker image inspect --format '{{range .RepoDigests}}{{println .}}{{end}}' "$image:$version" | sed -n "s|^$image@||p" | head -1)"
[[ "$empreinte" =~ ^sha256:[0-9a-f]{64}$ ]] || { echo "Digest of $image:$version not found after the push." >&2; exit 1; }
"$signer" "$version" "$image" "$empreinte" registre "$manifestes"

if [[ -z "${WILCO_GHCR:-}" ]]; then
    echo "Manifests to serve (https:// or file://): $manifestes; image: $image@$empreinte"
    exit 0
fi

nom="wilco-connecteur-${version}-debian13-amd64"
url_release="https://github.com/$depot/releases/download/v$version"
echo "› LXC template"
WILCO_ARTEFACTS="$sortie" "$racine/deploy/connecteur/lxc/build.sh" "$version"

echo "› Helper script (template address of v$version)"
# Sum of the template pinned IN the published script: a trusted script holds its template (not only the .sha256 next to it).
somme_lxc="$(awk '{ print $1; exit }' "$sortie/$nom.tar.zst.sha256")"
[[ "$somme_lxc" =~ ^[0-9a-f]{64}$ ]] || { echo "Unreadable template SHA-256 checksum: $sortie/$nom.tar.zst.sha256" >&2; exit 1; }
sed -e "s|__WILCO_LXC_URL__|$url_release/$nom.tar.zst|" -e "s|__WILCO_LXC_SHA256__|$somme_lxc|" \
    "$racine/deploy/connecteur/lxc/wilco-connecteur-lxc.sh" > "$sortie/wilco-connecteur-lxc.sh"
chmod 755 "$sortie/wilco-connecteur-lxc.sh"

fichiers=("$sortie/$nom.tar.zst" "$sortie/$nom.tar.zst.sha256" "$sortie/wilco-connecteur-lxc.sh"
    "$manifestes/wilco-connecteur-$version.json" "$manifestes/wilco-connecteur-$version.json.sig")
if command -v gh >/dev/null; then
    echo "› Release v$version on $depot"
    gh release create "v$version" "${fichiers[@]}" --repo "$depot" --title "wilco $version: connector" \
        --notes "Image: \`$image@$empreinte\` (signed manifest attached). Debian 13 LXC template and install script for a Proxmox node: \`bash -c \"\$(curl -fsSL $url_release/wilco-connecteur-lxc.sh)\"\`."
else
    echo "gh not found: upload by hand to release v$version of $depot:"
    printf '  %s\n' "${fichiers[@]}"
fi
echo "Source to set on the connectors: https://github.com/$depot/releases/download/v{version}"
echo "Script address to put in Settings › Security › Connector LXC install script:"
echo "  $url_release/wilco-connecteur-lxc.sh"
