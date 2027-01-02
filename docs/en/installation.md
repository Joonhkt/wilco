# Installation

{app} installs with a single file, `docker-compose.yml`, and a single command, with nothing to set beforehand. Three steps are enough to get started; the other sections can be read when needed, from going to production to updates.

## At a glance {#en-resume}

- **[Install](#installer)**: start the kit and open the assistant.
- **[Demo](#demo)**: try {app} with fake data, without Proxmox.
- **[Production](#surcharges-facultatives)**: set the ports, the memory, the sign-in and the [HTTPS certificate](#https).
- **[Portal](#portail)**: give your clients a page where they see their servers.
- **[Remote connector](#connecteur-distant)**: serve an isolated production, with no inbound port.
- **[Backup](#donnees-et-sauvegarde)**: know what to keep to get everything back.
- **[Update](#mise-a-jour-de-lapplication)**: move to a new version.

## Install in three steps {#installer}

You need a server with Docker ([prerequisites](#prerequis)). At the end of these steps, the interface is open and the assistant guides you through the rest.

1. Download `docker-compose.yml` from the page of the release on GitHub: this file is enough, the images are downloaded at the first start. To build the images yourself, take the sources instead and run `deploy/build-images.sh <version>`: the images stay on this host.
2. Start the kit: `docker compose up -d`. There is no `.env` file and no secret to prepare: the `cles` service creates the keys in the `cles` volume.
3. Open `https://<host>:8443` and read the installation code in `docker compose logs api`, then follow [the assistant](premiers-pas.md#assistant-de-premiere-installation).

Filter ports 7424 (connector tunnel) and 8444 (portal screens) in the firewall. They are published, but nothing listens on them until a setting opens them.

## What the kit contains {#ce-que-contient-le-kit}

The kit starts five containers. Here is the role of each one, what it exposes on the network and what the server must be able to reach.

| Container | Role | Exposed |
|---|---|---|
| `web` | Blazor Server interface (pages, VNC console) | Yes, HTTPS on 8443 and HTTP on 8080 (redirect) |
| `api` | Core: REST API + SignalR, audit, notifications. The local connector, a proxy in front of Proxmox, ships in the same image | No (7424 published, closed until the tunnel is opened) |
| `postgres` | PostgreSQL 18, on an internal network with the API only | No |
| `portail` | Client portal, in its hardened network: the core pushes the clients' view to it | 8444 published, screens off by default ([Portal](#portail)) |
| `cles` | Creates once the missing keys (database password, master key, signing key), then stops | No |

```
browser ──► web ──HTTP / SignalR / WebSocket──► api ──HTTPS + token──► Proxmox VE / PBS
                                                 └──► SMTP, Teams, Odoo, Semaphore, Guacamole, Uptime Kuma, node SSH
```

The browser never talks to Proxmox or to the API.

### Prerequisites {#prerequis}

- You need a Linux x86-64 host with Docker Engine 26 or later, Compose and 2 GB of disk for the images.
- The `api` container must reach port 8006 of each cluster, port 8007 of each PBS and the [Integrations](integrations.md).
- It must also reach port 22 of the nodes for the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance).

## Try the demo, without Proxmox or Entra ID {#demo}

The demo shows every page with fake data, on your workstation or a test server. It touches no real system.

1. Download `docker-compose.yml` and `demo.env` from the page of the release, in the same folder.
2. `docker compose --env-file demo.env up -d`
3. Open `http://localhost:8088`.

From the sources: `deploy/build-images.sh <version> demo`, then `docker compose -p wilco-demo --env-file .env.demo --profile demo up -d`, and `http://localhost:8080`.

- **Never expose the demo**: its `Dev` authentication makes every visitor an administrator. The script writes its settings in `.env.demo`, where the ports only answer on this machine.
- **It never touches a real installation**: it has its own project name (`wilco-demo`), so its own volumes, and never writes in the `.env`.
- It contains fake servers: “Paris DC1” (production), “Lyon Lab” (test), “Metz” (the clients) and “PBS Paris”.
- “View as” shows the application through the eyes of fictitious people, including **Hélène Garnier**, from Management ([steering](pilotage.md)).
- `fake-services` plays mail, Teams, Odoo, Semaphore, Guacamole and Uptime Kuma (`http://localhost:8090`).
- The demo settings are only written on first start, into an empty database. To start from scratch, run `docker compose -p wilco-demo --env-file .env.demo --profile demo down -v`: the volumes are erased.
- For several stacks on one host, give each a project name (`-p wilco-demo`) and, if needed, its own ports: `WILCO_PORT`, `WILCO_HTTP_PORT`, `WILCO_TUNNEL_PORT`, `WILCO_PORTAIL_PORT`.

### Demo with a sign-in page {#demo-avec-page-de-connexion}

`docker compose -p wilco-demo --env-file .env.demo --profile demo --profile demo-connexion up -d` adds a fake Active Directory (`fake-ldap`, LDAPS) and a fake OpenID provider (“SSO Example”, `http://localhost:8095`).

| Account | Through | Result |
|---|---|---|
| `admin` / `demo` | Local account (configuration administrator) | Everything, including Settings › Security |
| `bruno.petit` / `demo` | Local account (demo people) | Infra admin |
| Hugo Blanc (`hugo.blanc`) | SSO Example or directory | Infra admin (DevOps group) |
| Léa Roux (`lroux`) | SSO Example or directory | Infra read-only (Opérateurs Proxmox group) |
| Inès Moreau (`ines.moreau`) | SSO Example or directory | Waiting for rights (Support group, to link) |
| Nina Faure (`nina.faure`) | SSO Example or directory | Blocked (Prestataires group) |

With SSO Example, pick the person, without a password. With the directory, type the username and the password `demo`.

## Production

For a real installation, follow the steps [above](#installer). Here you will find what can be set around it: ports, memory, versions, sign-in and HTTPS certificate.

Everything else (public address, HTTPS, sign-in, delays, thresholds) is set in the first-installation wizard, then in **Administration › Settings**, in most cases without restarting.

For several stacks on one host (production, Lab), give each a project name: `docker compose -p wilco-test up -d`. Volumes carry that name (`wilco_postgres-data`), so each stack has its own.

### Optional overrides {#surcharges-facultatives}

No variable is required. To change a value, put it in the environment or in a `.env` file next to the compose. Never put a secret there.

| Variable | Role | Default |
|---|---|---|
| `WILCO_PORT` | Published HTTPS port | 8443 |
| `WILCO_HTTP_PORT` | Published HTTP port (redirect, or plain HTTP behind a TLS proxy) | 8080 |
| `WILCO_TUNNEL_PORT` | Published port of the remote connectors' tunnel | 7424 |
| `WILCO_PORTAIL_PORT` | Published port of the portal screens | 8444 |
| `WILCO_BIND` | Address in front of these four ports, with its colon (`127.0.0.1:` for this machine only) | every address |
| `WILCO_VERSION` | Image version | that of the delivered file |
| `WILCO_REGISTRY` | Image prefix, for a registry (empty: local images) | empty |
| `WILCO_EDITION` | `-demo` for the demo images | empty |
| `WILCO_LANGUAGE` | Language of a new installation: `en` or `fr`. An existing installation keeps its own (Settings), except its sign-in page, which follows this variable in a new browser | `en` |
| `WILCO_CONNECTEUR_IMAGE` | Full image of a remote site's connector | that of the version |
| `WILCO_API_IMAGE`, `WILCO_WEB_IMAGE`, `WILCO_PORTAIL_IMAGE` | Image pinned by its local ID (`sha256:…`), written by `build-images.sh` | that of the version |
| `WILCO_API_MEMOIRE`, `WILCO_API_PROCESSUS` | Maximum memory and processes of the API | 2g, 1024 |
| `WILCO_WEB_MEMOIRE`, `WILCO_WEB_PROCESSUS` | Same for the interface | 1g, 512 |
| `WILCO_PORTAIL_MEMOIRE`, `WILCO_PORTAIL_PROCESSUS` | Same for the portal | 512m, 256 |
| `WILCO_POSTGRES_MEMOIRE` | Maximum memory of the PostgreSQL database | 1g |
| `WILCO_JOURNAUX_TAILLE`, `WILCO_JOURNAUX_FICHIERS` | Log of each container: size of a file and number of files kept, the oldest goes first | 10m, 5 |
| `WILCO_SCRIPTS_AUTO` | `true`: at startup, the scripts of nodes and PBS older than {app} are updated ([Maintenance SSH key](integrations.md#cle-ssh-de-maintenance)) | `false` |

- **API memory**: the .NET heap is capped at 75% of `WILCO_API_MEMOIRE`, the rest is for native code (SSH, TLS). Under load, raise `WILCO_API_MEMOIRE` (3g) rather than lowering this cap. A pause longer than 500 ms is written to the log (“Pause de l'API”, settings `observabilite.pauses.*`).

### Pinned images {#images-epinglees}

- `deploy/build-images.sh <version>` writes the local ID of each image (`sha256:…`) in the `.env`, created if missing, and in `image-digests-<version>.env`. The demo has its own files (`.env.demo`, `image-digests-<version>-demo.env`). This ID wins over `WILCO_VERSION`.
- To go back to a version, copy the lines of its `image-digests-<version>.env` record into the `.env`. The image must still be on the host.

### Services on the loopback {#boucle-locale}

- By default, {app} refuses to reach a loopback address: datacenters, PBS, Loki, Prometheus, Grafana, OpenID, cards and webhooks. In a container, 127.0.0.1 is the container itself: use the name or the private address of your services.
- For a test stack, or an API run outside Docker, give the API the `Wilco__Sortant__BouclageAutorise=true` variable. It is neither in the docker compose nor in Settings. A warning is logged at startup and the {app} status page shows it.
- Link-local and metadata addresses always stay refused.

### Sign-in and sessions {#connexion-et-sessions}

- **Without HTTPS, the password travels in clear**: stay on an administration network, or put a TLS reverse proxy in front.
- People sign in with a local account, Microsoft Entra ID or a directory. This is set in [Permissions](droits.md) and in Settings › Security.
- A session lasts 8 h and is extended with use, never beyond 7 days (*Maximum session length*, [Settings](parametres.md)). After 5 failures, sign-in is blocked for 5 minutes.
- Changing your password closes your other sessions within 5 minutes and revokes your API/MCP keys.
- **Log out**, in your name menu, also closes your open consoles and terminals.

### Presets file (white label) {#prereglages}

A JSON file gives the values specific to an organisation: displayed name, default theme, IP ranges, prefixes or name of the Operator profile. Upload it at the **Brand** step of the [first-install wizard](premiers-pas.md#assistant-de-premiere-installation), which then offers its values.

- It is read once and only fills the settings that have no value yet. An unknown key or a refused value is dropped.
- **`reglages`** holds `"catalog key": "value"` lines. Each value goes through the check of the [Settings](parametres.md) page.
- **`roles`**, optional, renames an unlocked built-in role: “Developer” becomes for example “<brand> Developer”. Without it, the role is called **Developer** ([Permissions](droits.md#roles-integres)).

### HTTPS {#https}

The interface is served over HTTPS on `WILCO_PORT` (8443), and `WILCO_HTTP_PORT` (8080) only redirects to it. Open 8443 in the firewall and keep 8080 for the redirect. The *HTTPS* setting has three modes:

| Mode | Certificate |
|---|---|
| `auto` (default) | Self-signed, created at first start (`web-tls` volume), valid 825 days, recreated 30 days before expiry or when the names change. |
| `file` | Your own: `.pfx`, or `.pem` with its key, and its password if protected. |
| `off` | None: plain HTTP on 8080, for a TLS reverse proxy in front. |

- **Certificate names**: give the DNS names and IP addresses of the server, separated by commas. The host of the public address and `localhost` are added.
- **Self-signed certificate**: before accepting the browser warning, compare the fingerprint it shows (padlock › certificate) with the one from `docker compose logs web | grep "empreinte SHA-256"`.
- **Your certificate**: upload it in the wizard. It is read again as soon as the file changes, without restarting.
- **Your certificate, by hand**: mount the folder read-only (`./certs:/certs:ro`) in a `docker-compose.override.yml`, then choose the `file` mode with `/certs/wilco.pfx`. The file must be readable by the `app` user (uid 1654).
- **HSTS** is only on in `file` mode, and behind a proxy in `off` mode.
- **API and MCP**: always use the `https://` address (8443). Over HTTP, a request to `/api` or `/mcp`, or one carrying a token, gets a 400 refusal. It is never redirected, so that the token never travels in clear.
- **Entra ID**: the redirect URI of the application is `https://<host>:8443/signin-oidc`, and the public address starts with `https://`.
- **403 error on the console or the live interface**: a reverse proxy in front of {app} does not pass on the address of the browser. Add that address to the certificate names (Settings › Security), or to the `WILCO_WS_ORIGINES` list (commas, empty by default). The public address is always accepted.

### TLS reverse proxy {#reverse-proxy-tls}

- Choose the `off` mode. The `X-Forwarded-*` headers are taken into account.
- **Let WebSockets through**: `Upgrade` and `Connection` headers, with an idle timeout of a few minutes.
- The console (noVNC) requires HTTPS and warns when it is missing.

## Portal {#portail}

The portal is the page where your clients see their servers. This section explains how to open its screens, sign clients in and choose what they can do.

The portal starts with the kit, once the core is healthy. It has no database and no access to the core: the core opens the `/sync` link (mTLS, one way) and pushes the clients' view to it. Each side accepts only the other's fingerprint. The [{app} status](etat-wilco.md) page shows the link, its latency and the end dates of the certificates.

### Opening the screens {#portail-ecrans}

- The screens are published on `WILCO_PORTAIL_PORT` (8444), but stay off until they have a readable certificate. The link with the core works all the same.
- For the beta, this certificate is set by hand, with two variables in a `docker-compose.override.yml`. Follow the procedure in `deploy/portail-ecrans.md`.
- **Behind a reverse proxy**, give its addresses or networks, separated by commas, to the `WILCO_PORTAIL_PROXYS` variable (`Portail__ProxysDeConfiance` in the container). Otherwise, the limit of 10 sign-ins per minute and per address is shared by everyone.
- The alert threshold, the age past which data is called old and the brand's support link are set in the core ([Settings](parametres.md) › Security › *Portal screens*). They apply at the next push, without a restart.

### Client sign-in {#portail-connexion}

- Clients identify themselves at Microsoft, once the client directory is set ([Integrations › Identities](integrations.md#identites)). Without a directory, only the demo provider opens the portal, if it is allowed.
- Register both portal addresses at Microsoft, `/signin-oidc` and `/signout-callback-oidc`, and fill in the *Client directory: portal address* setting.
- Link people to their clients in [Permissions › Linked groups](droits.md). With no linked client, the person sees the “no access” page. With one, it opens. With several, they choose.

### Client gestures {#portail-gestes}

- Each gesture runs with the client's Proxmox account, `wilco-client-<code>@wilco`, limited to its pool. [Proxmox identities](architecture.md#identites-proxmox) must be on for the clients' datacenter, and “See the preparation” replayed (`wilco-portail` role). Otherwise, gestures are refused and Health says so.
- **Restore** is not allowed by default: tick it in Settings › Security › *Gestures allowed to clients*.
- **Current limit**: Proxmox also asks for `Datastore.AllocateSpace` on the backup and server storages. The client's account does not have this right, so a restore through the portal is refused until that right is decided.
- Clients only see the backups made since the server was created, within the limit of *Backups shown to clients*. On a storage used by several datacenters, a backup whose origin is not proven stays hidden. Only one restore runs at a time per server.
- **Alongside** (recommended, “À côté” on the portal) creates a “<server>-restauration” copy in the client's pool.
- **In place** (“Sur place”) stops the server then replaces it, **with no way back**. The client retypes the name to confirm, and the **Stop** gesture must be allowed. {app} waits 120 s for the stop (*Wait for shutdown before an in-place restore*).

### Portal certificates and host {#portail-certificats}

- At the first start, the core issues the certificates of the link with its internal CA: its own (`coeur-pki` volume, never mounted in the portal) and the portal's (`portail-pki` volume, read-only in the portal).
- They last 365 days ([Settings](parametres.md) › Security › *Portal link certificates*). They are reissued on their own when less than a third of their life is left, without restarting the portal.
- For a portal on another machine, fill in Settings › Security › *Portal on another host*: the `wss://…:7424/sync` address and the SHA-256 fingerprint of its certificate. The change applies at the next API start. When empty, these settings keep the installation's portal.

## A production outside the stack {#connecteur-distant}

The local connector, shipped with the stack, serves the datacenters that the stack can reach. A separate production has its own connector, in its VM or LXC container, and there can be several.

Each one opens the tunnel to the core itself, on port **7424** (mTLS, internal CA only), with no inbound port. This section shows how to install it, update it and manage its certificates.

1. Open the tunnel in Settings › Security: tick *Other-site connectors: listener open*, and give the core address as seen from the productions, `wss://<core name>:7424/tunnel`. Then restart {app}. In the firewall, open 7424 to the production VMs only.
2. In *Administration*, click *Add a production*. Copy the `docker run … enroler …` command shown onto the VM, then compare the linking code. To prepare the VM, see [First steps](premiers-pas.md#connecteur-d-une-prod).

- The token in the command works only once, for one hour. The CA fingerprint is pinned in it.
- **Self-signed certificate** (the default one): add `--empreinte-tls <fingerprint>` at the end of the command. The fingerprint is given by `docker compose logs web | grep "empreinte SHA-256"`, on the {app} server.
- The address after `--coeur` is the one of your browser: replace it if the VM reaches {app} under another name.
- The image is `ghcr.io/<owner>/wilco-connecteur:<version>` (public), or the kit's own (`wilco-connecteur:<WILCO_VERSION>`, `WILCO_REGISTRY` in front). `WILCO_CONNECTEUR_IMAGE` changes the name quoted by the command.
- **Production armed by [passkey](architecture.md#passkeys-archi)**: its administrator places the `passkeys.json` file (trusted public keys) on the VM, next to the certificate. They also set `OriginePasskeys`, the {app} address where the passkeys are signed.
- **Client portal**: no client gesture is accepted until the administrator of the production writes two things in `connecteur.json`. These are the pools of the clients (`PoolsClients`, on the datacenter) and the gestures allowed (`securite.portail.gestes`, in `Reglages`). A server outside these pools is refused.
- The counter of signed writes, `portees-comptees.json`, is in the data volume: back it up, never erase it.
- A linked production stays served by its connector, even a stopped one: no screen gives it back to the local connector yet.

The connector installs in three ways. *Add a production* shows the enrolment command of each, in the *Docker* and *LXC* tabs.

### Docker Compose stack {#connecteur-compose}

On a Debian VM with Docker, copy `docker-compose.yml`, the same file as for the core. Put a `.env` next to it with `WILCO_VERSION`, at the core's version. Every command carries `--profile connecteur`.

1. Create the two folders:
   `sudo install -d -o 1654 -g 1654 -m 750 /etc/wilco-connecteur` and `sudo install -d -o 1654 -g 1654 -m 750 /var/lib/wilco-connecteur-maj`.
2. Add the served datacenter **before** linking, because the core sends it to the connector as soon as linking is done:
   `docker compose --profile connecteur run --rm -T datacenter ajouter <id> --nom … --url https://<node>:8006 --jeton-id … --empreinte … < secret-file`
3. Enrol the connector with the end of the *Docker* tab command, then compare the code:
   `docker compose --profile connecteur run --rm enroler --coeur … --jeton … --empreinte-ac …`
4. Start it: `docker compose --profile connecteur up -d connecteur`. The container is read-only, with no capability and no port.

The options of `datacenter ajouter`:

- `<id>` is the datacenter's identifier in {app}. Adding it twice replaces the entry.
- The token secret is read on stdin, then kept 0400 in `/etc/wilco-connecteur/secrets`. If a secret or an option is unreadable, nothing is written.
- `--ac ac-<id>.pem` replaces `--empreinte` for a cluster with a pinned CA. First copy the `/etc/pve/pve-root-ca.pem` file under this name into `/etc/wilco-connecteur/`. It also applies to the fallback addresses.
- `--secours <url>` adds a fallback address in `https://`. The option can be repeated.
- `--protection test|production` is `production` by default.
- `datacenter retirer <id>` removes a datacenter and its secret. Restart the connector afterwards.

### LXC template {#connecteur-modele-lxc}

1. Put the Debian 13 template `wilco-connecteur-<version>-debian13-amd64.tar.zst` (its sum is in the `.sha256` file) in a storage's templates.
2. Create an **unprivileged** container (1 vCPU, 512 MB, 4 GB), then start it.
3. Add the datacenter, with the [same options as the stack](#connecteur-compose):
   `pct exec <CTID> -- wilco-connecteur datacenter ajouter <id> … < secret-file`
4. Enrol the connector: `pct exec <CTID> -- wilco-connecteur enroler --coeur … --jeton … --empreinte-ac …`
5. Start the service, which runs under the `wilco` user: `pct exec <CTID> -- systemctl start wilco-connecteur`

### Install script on a node {#connecteur-script-lxc}

As root on a Proxmox node, run the command of the *LXC* tab: `bash -c "$(curl -fsSL <script>)" -- --coeur … --jeton … --empreinte-ac …`.

- The script checks the SHA-256 sum of the template, creates the container, enrols it while showing the code, then starts the service.
- It asks its questions with default values. You can also give variables (`CTID`, `STOCKAGE`, `PONT`, `IP`), all listed by `--aide`.
- The script address is set in *Settings › Security › Connector LXC install script*. If it is empty, the *LXC* tab shows the `pct exec` command.

### SSH keys of the nodes {#connecteur-cles-hotes}

- The connector has its own maintenance key: **Create the key** in Integrations is not needed for the nodes it serves.
- At the first read of a node, the connector keeps its host key in `cles-hotes.json`, in its state folder. Before that, it refuses any command that changes the node: click **Try** first in [Integrations](integrations.md).
- Another key is then refused. If the node was reinstalled, remove its line from this file, then click **Forget** and **Try** in Integrations.

### Connector update {#connecteur-maj}

Update the connector before the scripts of its nodes. An older connector may refuse the new script: until it is updated, the commands that change a node are refused too.

The core shows the state and asks for **Update in the next window** ([{app} status](etat-wilco.md)). The connector VM is the one that decides:

- it only accepts an image whose manifest (version, `sha256:` fingerprint) is signed by the key pinned at install;
- it refuses an older version, except with a rollback manifest signed by hand;
- it only acts in the maintenance window set on the connector;
- if the new version does not open its tunnel within the set delay (10 min by default), it goes back to the previous image on its own.

On a Docker VM, the `wilco-connecteur-maj` tool runs every 5 minutes. In LXC there is no tool: the core's request is refused, and you install the new template by hand. Details are in `deploy/connecteur/README.md`.

### Connector certificate {#connecteur-certificat}

- The connector renews its own certificate in its last 10 days. It writes it in `/var/lib/wilco-connecteur/tls`, because `/etc/wilco-connecteur` stays read-only.
- At start, it reads this folder first, then the enrolment pair as a fallback. A new enrolment wins when it is more recent.

### Core keys on the connector {#connecteur-cles-coeur}

- An accepted rotation or a revocation is written in `/var/lib/wilco-connecteur/cles-coeur`, read before `/etc/wilco-connecteur`. The revocations of both folders add up. A new enrolment starts again from the key it receives.
- To revoke the core key, run `wilco-connecteur revoquer-coeur` (LXC) or `docker compose --profile connecteur run --rm connecteur revoquer-coeur` (stack). The link closes within about 2 seconds, with the open screens, terminals and file transfers, and stays closed until a new enrolment.
- If this trust store is damaged, the connector refuses to start rather than going back to an older key. Restore it, delete it to start again from `/etc`, or enrol the connector again.

## Connecting the systems {#brancher-les-systemes}

Once {app} is installed, it needs access to your systems. This section gives the suggested order, the service accounts to create and the checks to make at the end.

Connect [Proxmox VE](premiers-pas.md) first, with one token per cluster, then Proxmox Backup Server (same page). For the Clients space, add Semaphore, Guacamole and Uptime Kuma ([Integrations](integrations.md)).

- **Write down each secret when it is shown**: Proxmox, PBS and Semaphore never show it again.
- Type passwords with `read -s`: they stay out of the shell history.

### Semaphore service account {#compte-de-service-semaphore}

Create a dedicated account (Semaphore 2.10 and later).

```sh
read -s -p "Account password: " SVC_PASS; echo
semaphore user add --login svc-{app-id} --name "{app}" --email svc-{app-id}@example.com --password "$SVC_PASS"
# With Docker: docker exec -it <semaphore-container> semaphore user add (same options)
```

In Semaphore, add this account to the clients project (*clients project › Team › Add*) with the **Manager** role. Then create its API token:

```sh
read -rsp "svc-{app-id} password: " SVC_PASS; echo
SEMAPHORE=https://<semaphore-url>
c=$(mktemp)
curl -s -c "$c" -H 'Content-Type: application/json' \
  -d "{\"auth\":\"svc-{app-id}\",\"password\":\"$SVC_PASS\"}" "$SEMAPHORE/api/auth/login"
curl -s -b "$c" -X POST "$SEMAPHORE/api/user/tokens"     # the "id" field of the reply IS the token
rm -f "$c"; unset SVC_PASS
```

- The password briefly shows in the process list: run these commands on a machine you control.
- To check, `curl -s -H "Authorization: Bearer <token>" "$SEMAPHORE/api/projects"` gives the number of the clients project.
- This project holds one environment per client, named like its pool, and `.regles`, the wizard rules.
- Its update templates start with the beginning set in Settings › Clients, for example `Mettre à jour`.

### Guacamole service account {#compte-de-service-guacamole}

1. In *Settings › Users › New user*, create `svc-{app-id}` with “Create new connections” and “Administer system”. For clients only, reading connections is enough.
2. Create the `Labo` connection group **with this account**: its creator receives all rights ([required rights](integrations.md)).

### Uptime Kuma

There is no account to create. In *Status Pages › New Status Page*, create the page with the identifier `clients`, with **one group per client** (named like its code) and its monitors, then *Save*. To check: `curl -s <uptime-kuma-url>/api/status-page/clients`.

### First checks {#premiers-controles}

1. Check that every datacenter, PBS and connector is **Tested**. Rerun the [Health](sante.md) checks: the header dots must be green.
2. On the clients cluster, `pvesh get /pools` lists one pool per client. *Clients › Client registry › Import* matches them to the Semaphore environment of the same name. Then complete each record (Guacamole group, Uptime Kuma filter, contact).
3. *Clients › New client › Rules* shows the rules read from `.regles`. Once you have checked them, tick *Settings › “Deployment rules validated”*.
4. In *Clients › Catalog › Bulk add* (or with **Propose** on a template), review the confirmation of each operation.
5. In *Administration › Permissions*, set each person's functions and scopes, then check them with “View as”.
6. In the Lab, create a test environment, open the RDP in the browser, then delete it. This checks the Guacamole rights.

{app} writes nothing to Proxmox, Semaphore or Guacamole until a person starts an action. A **Production** datacenter stays read-only until it is armed.

## Data and backup {#donnees-et-sauvegarde}

Everything {app} keeps is in Docker volumes. One command backs up what it takes to get everything back:

```sh
deploy/backup.sh
```

{app} stops during the copy, then starts again. The backup goes to `../wilco-backups/<date>`, or to the folder given to the command. Its files **only work as a set**:

- `wilco.dump`: the database;
- `connecteur-data.tgz`: the **vault** of Proxmox tokens and keys. Losing it means re-entering every token;
- `api-data.tgz`: linked connectors, passkeys and files of the app templates;
- `env` and `version`: the version of {app} and its pinned images;
- `cles.tgz` (**database password, master key, signing key**): move it elsewhere, offline. Without it, the database and the vault are unreadable.

The other volumes:

| Volume | Content |
|---|---|
| `postgres-data` | The database, backed up above. |
| `web-keys` | The cookie keys. |
| `web-tls` | The HTTPS certificate. |
| `portail-data` | The portal's data. |
| `coeur-pki`, `portail-pki` | The certificates of the portal link, reissued on their own if missing. |

## Updating the application {#mise-a-jour-de-lapplication}

> **Back up first.** {app} 1.0.0-beta.3 does not start on a database updated by 1.0.0-beta.4 or later: without the backup, there is no way back.

Installed from the release page: download `wilco-backup.tar.gz` and the new `docker-compose.yml` there, over the old one, then run `tar xzf wilco-backup.tar.gz && bash backup.sh && docker compose up -d`. The `.env` and the data stay. The backup goes to `wilco-backups`, next to them, and `bash restore.sh <folder>` puts it back. From the sources:

1. Get the sources of the new version (`git pull`).
2. Back up, build the new images and restart the kit. If a step fails, the next ones do not run:

```sh
deploy/backup.sh && deploy/build-images.sh <version> && WILCO_VERSION=<version> docker compose up -d
```

- The script pins the new images in the `.env` ([Pinned images](#images-epinglees)).
- The database is migrated when the API starts, and the volumes are kept.
- If a client carries a reserved code (alerts, support), an application page would hide its record. The API log names it at start: give it a new code.

### Going back to the version before {#revenir-a-la-version-d-avant}

Everything done since the backup is lost. {app} is down during the operation.

```sh
deploy/restore.sh ../wilco-backups/<date>
```

- The script checks the whole backup before changing anything, and refuses a file that is missing or cut.
- It then asks to type `yes`. Any other answer stops it, and nothing is changed.
- It also backs up the present state, in `before-restore-<date>`, next to it.
- At the end, it gives the commands that start the version before, with its sources and its images.
- The keys (`cles`) do not change: the return is done on the original installation.

If the version before does not start, `docker compose logs api` says why. "This database was updated…": the backup was not put back.
