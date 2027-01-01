# wilco connector: packages

Connector of a production: no inbound port, it opens the tunnel to the core (7424, mTLS). Three ways to install it,
one image and one binary. Full help: `docs/en/installation.md#connecteur-distant`.

Command names, options and values are in French: type them as shown.

| File | Role |
|---|---|
| `docker-compose.yml` at the root (`connecteur` profile) and its `.env` | stack on a Docker VM: services `connecteur` (read-only), `enroler`, `datacenter` and `maj` (tools, started with `run --rm`) |
| `lxc/Dockerfile`, `lxc/build.sh <version>` | Debian 13 LXC template → `artefacts/wilco-connecteur-<version>-debian13-amd64.tar.zst` (+ `.sha256`) |
| `lxc/wilco-connecteur.service`, `lxc/wilco-connecteur` | hardened systemd service (user `wilco`, uid 1654) and command `enroler` / `etat` / `revoquer-coeur` / `jeton-provisionnement` / `datacenter` |
| `lxc/wilco-connecteur-lxc.sh` | script to run as root on a Proxmox node: creates the container, enrols it, starts the service (`--aide` for help) |
| `publish.sh <version>` | signed image to `WILCO_REGISTRE` (local registry, or `fichier:<folder>` for a trial); with `WILCO_GHCR`: ghcr.io, LXC template and GitHub release |
| `maj/image-key.sh`, `maj/sign.sh` | publishing key (kept out of the repository and of the core) and signed manifest of an image |
| `maj/wilco-connecteur-maj.sh`, `.service`, `.timer` | update tool of the Docker VM (root, every 5 min) |

Stack: `install -d -o 1654 -g 1654 -m 750 /etc/wilco-connecteur`, `.env` next to `docker-compose.yml` (`WILCO_VERSION`: version of the core),
`docker compose --profile connecteur run --rm enroler --coeur … --jeton … --empreinte-ac …`, then `docker compose --profile connecteur up -d connecteur`.

Datacenter served, before linking: `wilco-connecteur datacenter ajouter <id> --nom … --url https://<node>:8006 --jeton-id …
--empreinte … [--ac ac-<id>.pem] [--protection test] < secret-file` (stack: `docker compose --profile connecteur run --rm -T datacenter ajouter …`), then restart
the service; `datacenter retirer <id>` removes it along with its secret. `--ac`: CA of the cluster (`/etc/pve/pve-root-ca.pem`, also valid for the
`--secours` addresses), first copied to `/etc/wilco-connecteur/` (readable by 1654); give the file name only.

Proxmox identities of a production: `wilco-connecteur jeton-provisionnement <datacenter> < secret-file` (stack:
`docker compose --profile connecteur run --rm -T connecteur jeton-provisionnement <datacenter> < file`) puts the token in the VM's vault
(`/var/lib/wilco-connecteur`); an empty input removes it.

Certificate: the connector renews it on its own (last 10 days) in `/var/lib/wilco-connecteur/tls` (vault, writable), read at startup
before the one in `/etc/wilco-connecteur` (read-only, fallback). Connector already enrolled: nothing to do.

Core keys: the accepted rotation and `revoquer-coeur` are written to `/var/lib/wilco-connecteur/cles-coeur/<enrolment>` (keyring read before
the one in `/etc`, revocations of both combined); a damaged keyring means it refuses to start (restore it, delete it to start again from `/etc`,
or enrol again). To revoke: `wilco-connecteur revoquer-coeur` (LXC, as user `wilco`); stack:
`docker compose --profile connecteur run --rm connecteur revoquer-coeur` (the service applies it within 2 s: the tunnel, consoles
and file transfers close, and it stays closed until a new enrolment).

LXC with the script: `bash -c "$(curl -fsSL <url>/wilco-connecteur-lxc.sh)" -- --coeur … --jeton … --empreinte-ac …`.

Publishing to ghcr.io (after `docker login ghcr.io` and `gh auth login`): `WILCO_GHCR=<owner> deploy/connecteur/publish.sh 1.0.2`.
Make the ghcr package public once (package settings on GitHub). The script URL shown at the end goes into the connector's LXC install
script setting (*Settings › Security*).

## Updates with signed images

The core only shows the state (version, pending request, last run: *Administration*, wilco status, connector panel) and asks to update
in the next window (armed on each datacenter of the connector, audited, no. 2181). Everything else is decided on the VM, by the running image:

- only an image whose manifest (version, `sha256:` digest) is signed by the key pinned at installation;
- never an older version, except with a rollback manifest signed by hand (`--retour-depuis <running version>`);
- only within the maintenance window set on the connector;
- after the switch, the new version must open its tunnel within the set delay (10 min by default), otherwise it goes back to the previous
  image on its own.

Docker stack installed in an LXC: no update tool (new template by hand); the core's request is refused there.

### Publishing workstation (once)

```sh
deploy/connecteur/maj/image-key.sh            # → ~/.config/wilco-publication/cle-images.key (private) and .pem (public)
```

The private key stays offline (backed up separately), never on the core nor in the repository (the script refuses a folder of the repository).
A cosign key (`cosign generate-key-pair`, ECDSA P-256) works too: `sign.sh` then uses `cosign sign-blob`.

### Publishing a version

```sh
# Trial, local registry: image pushed, signed manifest in artefacts/maj (serve it over https:// or copy it to the VM)
WILCO_REGISTRE=localhost:5000 WILCO_CLE_IMAGES=~/.config/wilco-publication/cle-images.key deploy/connecteur/publish.sh 1.0.1
# Trial without a registry: docker save archive + signed manifest in the folder (source file:///srv/wilco-maj on the VM)
WILCO_REGISTRE=fichier:/srv/wilco-maj deploy/connecteur/publish.sh 1.0.1
# Trial without access to the base images: an image already built on this machine, tagged as is (no build, no pull)
WILCO_IMAGE_LOCALE=wilco-connecteur:1.0.2 WILCO_REGISTRE=fichier:/srv/wilco-maj deploy/connecteur/publish.sh 1.0.2
# Rollback allowed from 1.0.1 only (order signed by hand, image 1.0.0 already published):
deploy/connecteur/maj/sign.sh 1.0.0 localhost:5000/wilco-connecteur sha256:<digest of 1.0.0> registre artefacts/maj --retour-depuis 1.0.1
```

### Installing the tool on the VM (root, once)

```sh
install -d -o 1654 -g 1654 -m 750 /var/lib/wilco-connecteur-maj
cd /opt/wilco-connecteur                         # folder of docker-compose.yml and .env
docker compose --profile connecteur run --rm -T maj cle < cle-images.pem   # pinned public key; the fingerprint shown = the one from image-key.sh
docker compose --profile connecteur run --rm maj regler --fenetre "dim 02:00-04:00" --delai 10 --source https://depot.example/wilco-maj
docker compose --profile connecteur up -d connecteur   # the core sees the window when the connector reconnects
install -m 755 maj/wilco-connecteur-maj.sh /usr/local/sbin/wilco-connecteur-maj
install -m 644 maj/wilco-connecteur-maj.service maj/wilco-connecteur-maj.timer /etc/systemd/system/
systemctl daemon-reload && systemctl enable --now wilco-connecteur-maj.timer
```

Window: `days HH:MM-HH:MM`, days `lun,mar,mer,jeu,ven,sam,dim` (Monday to Sunday) or `*`, ranges separated by `;` (`sam 23:00-02:00` runs past midnight).
Source: `https://…` or `file:///…`; `{version}` is replaced by the requested version (GitHub release:
`https://github.com/<repository>/releases/download/v{version}`). The source provides `wilco-connecteur-<version>.json` and `.json.sig` (and
`.tar` for an archive).

### Following up, requesting by hand

```sh
docker compose --profile connecteur run --rm connecteur maj etat               # version, window, request, last run
docker compose --profile connecteur run --rm maj demander 1.0.1               # local request, without the core
journalctl -u wilco-connecteur-maj --since today          # runs of the tool
cat /var/lib/wilco-connecteur-maj/resultat.json           # ok, refus (refused), attente (waiting) or retour-arriere (rolled back), with the reason
```

| Reason | Meaning |
|---|---|
| `signature-invalide`, `cle-absente`, `manifeste-invalide` | invalid signature, missing key, invalid manifest |
| `version-differente`, `empreinte-differente` | version or digest does not match |
| `deja-a-jour`, `retour-interdit` | already up to date, rollback not allowed |
| `hors-fenetre`, `fenetre-absente` | outside the window, no window set |
| `source-absente`, `image-introuvable` | no source set, image not found |
| `chargement-impossible` | docker load failed or archive unreadable |
| `sans-nouvelles` | no news from the new version: rolled back |

Rolling back by hand: put the image from `/var/lib/wilco-connecteur-maj/precedente` back in `.env`, then `docker compose --profile connecteur up -d connecteur`.
