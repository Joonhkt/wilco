# {app} architecture {#architecture-de}

This page presents the parts of {app} and how they talk to each other. Read it before choosing where to install each part, or to understand why a write is refused. The principle fits in one sentence: **the core decides, the connector double-checks and runs**. Behind a remote connector, with [arming by passkey](#passkeys-archi), a hacked core therefore cannot write just anything to Proxmox.

## At a glance {#en-resume}

- **[Everything in one stack](#tout-en-un)**: see the starting installation.
- **[Separate productions](#separee)**: isolate a production with its own connector.
- **[Connectors](#connecteurs)**: understand these proxies placed in front of Proxmox, local or remote.
- **[Signed orders](#ordres-signes), [arming](#armement) and [passkeys](#passkeys-archi)**: know what protects a write.
- **[Proxmox](#identites-proxmox) and [PBS](#identites-pbs) identities**: prepare one account per person and follow its state.
- **[Glossary](#glossaire)**: look up the meaning of a term.

## Default: everything in one stack {#tout-en-un}

This is the starting installation, and the right one as long as the stack can reach all your Proxmox servers.

![Everything in one stack](../images/architecture-tout-en-un-en.svg)

One Docker Compose stack contains the core, the database, the local connector and, if you want it, the portal. There is nothing else to install ([Installation](installation.md)).

## One core, separate productions {#separee}

Choose this setup to isolate your productions from the network where the core runs.

![One core, two connectors, a portal in the DMZ](../images/architecture-separee-en.svg)

Each production has its own connector, in its own VM or LXC container. The core has no route to the productions. The client portal sits in the DMZ.

## The parts {#pieces}

Each part has a precise role and limits. Here you will find what it does, what it knows and what it refuses, then the details of the accounts that {app} creates on Proxmox and PBS.

### Core {#coeur}

It holds the interface, the database and the rights. It decides what is allowed and signs every order. It keeps no Proxmox secret.

### Connectors {#connecteurs}

The connectors are not part of the core: they are proxies placed in front of Proxmox. They all follow the same path: the order is signed by the core, checked by the connector, then logged.

### Internal connector {#connecteur-interne}

Also called the local connector, it ships with the {app} stack. It serves the datacenters that the stack can reach.

### External connector {#connecteur-externe}

Also called a remote connector, it runs in its own VM or LXC, and there can be several. It has no inbound port: it opens the tunnel to the core itself.

There are three ways to install it: a **Compose stack** on a Debian VM with Docker, an unprivileged **LXC template**, or an **install script** run as root on a Proxmox node. Details are in [A production outside the stack](installation.md#connecteur-distant) and [First steps](premiers-pas.md#connecteur-d-une-prod).

### Client portal {#portail-client}

- It lives in the DMZ and knows neither Proxmox nor the core: the core pushes the clients' view to it, in one direction only ([Portal](installation.md#portail)).
- Clients see their servers there and make a few gestures from a closed list, which the core checks again.
- Each gesture runs with the [client's Proxmox account](#comptes-des-clients), limited to its pool. Without that account ready, the gesture is refused and Health names the clients concerned.

### Tunnel 7424 {#tunnel}

This is the link between an external connector and the core: an encrypted WebSocket, with a certificate on each side (mTLS) and the internal CA only. Port 7424 stays closed until a production uses it. If the tunnel drops, an order in flight is never replayed.

### Vault {#coffre}

Proxmox tokens, the SSH key and BMC access are kept encrypted in the connector, never in the core database. For an external connector, they are entered on its VM. The local connector's vault is the `connecteur-data` volume: [back it up](installation.md#donnees-et-sauvegarde).

### Signed orders {#ordres-signes}

- Every write leaves the core as a signed order. It works only once, is valid for a few minutes and is addressed to one connector.
- The connector refuses a forged, replayed, expired or misaddressed order. For a production armed by passkey, the order also carries the proof of it.
- The key that signs orders is changed from [{app} status](etat-wilco.md#changer-la-cle-du-coeur), with an administrator passkey.

### Arming {#armement}

A production is read-only until you arm it. Arming lasts 30 minutes by default and covers only the person who gave it ([Security](securite.md)). The connector checks it again on every write.

### Passkeys {#passkeys-archi}

A passkey signs the scope of the arming: the datacenter, the allowed gestures, their number and the duration. It proves that a person is present and limits the damage ([My account](compte.md#passkeys)). The 4-digit code stays for the lab and tests.

- **Production served by a remote connector**: the connector judges the proof, with **its own** trusted keys. The production's administrator places them on the VM, in the `passkeys.json` file, next to the certificate.
- **What this connector checks**: the passkey, the connector and datacenter targeted, the end of the scope, the gestures and the targets. It counts the writes itself (`portees-comptees.json`), and a restart does not reset this count. A compromised core therefore cannot raise the cap.
- **Signing address**: set `OriginePasskeys` on the VM, with the {app} address where the passkeys are signed. Without it, every non-exempt write is refused.
- **Revocation**: disarming revokes the current arming. Removing a passkey, disabling the person or removing one of their rights revokes all their scopes, also on the remote connector.
- **Tunnel down**: the connector keeps the revocations (`portees-revoquees.json`). After an outage longer than “Remote connector outage” ([Settings](parametres.md), 60 min), it refuses every scope seen before. They must be signed again.
- **Scheduled jobs and API/MCP keys**: the scope is signed at scheduling time, then checked again and counted at each run. For a schedule that the core judges itself, it has no end date and no number of runs; for a key or a remote connector, it has both. Removing the passkey, a right or the account stops the jobs signed by that person; disarming does not. Each operation is limited to 200 writes (“Writes per key or job operation”).

### Chained audit {#audit-chaine}

Each line of the log carries the fingerprint of the previous one. A line that is changed, deleted or added breaks the chain, and Health says so ([{app} status](etat-wilco.md)).

### Proxmox identities {#identites-proxmox}

Each person has their own Proxmox account (realm `wilco`) and token: a write made by Marie is in Marie's name in Proxmox's own log. Automatic actions use the `!auto` token. The delays are set in the [Settings](parametres.md).

#### Preparing the cluster {#identites-preparation}

The preparation is done once per cluster, as root. The complete commands are on the datacenter page › Proxmox identities › “See the preparation”, and **Copy** takes the whole block. They create:

- the `wilco` realm, closed (OpenID `https://wilco-ferme.invalid`): nobody signs in to the Proxmox interface through it;
- one `wilco-<profile>` group per profile, plus `wilco-systeme`, `wilco-labo` and `wilco-modeles`. Each has its role of the same name on `/`, or on its own pool only for the lab, never with `Permissions.Modify` or `Sys.Modify`;
- the `wilco-provision@pve` account, which creates the other accounts. It has `Realm.AllocateUser` on `/access/realm/wilco`, `User.Modify` on each `wilco-*` group, and `WilcoProvScope` (`Permissions.Modify` only) on `/pool`, `/vms`, `/storage`, `/sdn` and `/nodes`, never on `/`;
- its `provision` token, then the check `pveum acl list | grep wilco`.

Proxmox shows the token secret only once: paste it straight into {app} (**Paste the creation token**). For a remote connector, the window gives the command `wilco-connecteur jeton-provisionnement <datacenter>`, to run on its VM. Without this token in the vault, identities stay disabled.

{app} only uses this token to create the accounts and to set `wilco-*` roles on `@wilco` accounts. The connector refuses any other ACL write.

#### Following the state {#identites-etat}

The **Proxmox identities** block is in the Summary of the datacenter page. You must be an Infra admin, with the “Permissions and accounts” function.

| State | Meaning |
|---|---|
| **Disabled** | Writes go with the shared token. |
| **First pass** | The accounts are being created. |
| **On** | Each person writes with their own account. |
| **Blocked** | A `wilco-*` group holds an account from another realm or a right that is refused. While it is doubtful, no account or right is given; departures and removals go through. |
| **Could not be read** | The last pass failed. |
| **Stopped** | There are no more passes, and writes go with the shared token. |

- The block gives the next pass, **Run the pass again**, **Check the token rights** and a table per person (CSV).
- A person without a ready account, new or just given a right, has their write refused. It is never made with the shared token.
- Their sign-in or that refusal starts a pass, at most one per set delay. They try again a minute later.
- If the address of the server changes, {app} erases the creation token and the tokens of the people, which never go to the new one. Writes are refused meanwhile: disable the identities, then paste a new creation token.

#### Disabling the identities {#identites-desactiver}

- **Stop only** keeps the accounts, but no longer renews them: their tokens last until their end. Writes go back to the shared token, in nobody's name. The creation token is erased.
- **Stop and delete** deletes the tokens and the accounts. This is **irreversible**. To come back, go through “See the preparation” again with a new creation token: the accounts are recreated with the same names and new tokens.

#### Scope of the rights {#identites-portee}

- **Whole datacenter**: a right on “everything”, on a datacenter or on an object group that holds all of it puts the person in their profile's group.
- **Finer scope**: the person goes into the `wilco-portee` group, which has no ACL. They get their profile's role on their own objects only.
- **Priority**: a right on the whole datacenter wins over fine rights, and **Blocked** wins over everything.
- Each pass recomputes these ACLs: an object that leaves the scope loses its own.
- An ACL that {app} does not set on a `@wilco` account (another role, `/`, `Permissions.Modify`) also blocks whatever gives a right.

| Object | ACL path |
|---|---|
| Pool, client | `/pool/<pool>` |
| VM, template, Docker host | `/vms/<id>` |
| Storage, ISO | `/storage/<storage>` |
| Network | `/sdn/zones/<zone>[/<vnet>]` |
| Node | `/nodes/<node>` |
| Lab | Its pool, with the profile's lab role |

**Storages and networks**: a profile that writes there gets the reduced role `wilco-ressources`, which allows using them, not administering them.

- This role has `Datastore.AllocateSpace`, `Datastore.Audit`, `SDN.Use` and `SDN.Audit`. A profile that only reads keeps its role.
- Do not add another privilege to this role: the connector would refuse to set it. If it is missing on the cluster, the pass reports “missing role” and sets nothing on storages and networks.

#### Client portal accounts {#comptes-des-clients}

- Each active client has a `wilco-client-<code>@wilco` account, without a group, with a single token in the vault. It is renewed like personal ones. If no gesture is allowed on the portal, no account is created.
- This account has the `wilco-portail` role on `/pool/<client pool>` only. A server that moves in or out of the pool follows on its own.
- The role only holds the privileges of the allowed gestures (“Gestures allowed to clients” setting):
  - `VM.PowerMgmt` to start, stop and restart;
  - `VM.GuestAgent.Unrestricted` (PVE 8: `VM.Monitor`) to restart a service;
  - `VM.Backup` and `VM.Allocate` to restore.
- It never has `Datastore.*`, `Sys.*`, `SDN.*` or `Permissions.Modify`. An extra right on this account, or a right anywhere but on a pool, blocks the pass.
- When a client is removed, its account and token are deleted.

#### PBS identities {#identites-pbs}

The model is the same on each PBS server: one account per person, without a password, named `wilco~<Proxmox name>@pbs`, with the `wilco` and `auto` tokens. System orders use `wilco-systeme@pbs`. Portal clients have no PBS account: their restores go through Proxmox.

PBS has neither groups nor custom roles. Each account and each of its tokens therefore gets its own ACLs, with the built-in roles only. Only the “Operate the PBS servers” function writes, and reads keep the server token.

| Right in {app} | ACL set on PBS |
|---|---|
| “Operate the PBS servers” on “everything” or on the server (object group) | `Admin` on `/` |
| Datastore member of an object group | `DatastoreAdmin` on `/datastore/<store>` |
| Namespace member | `DatastoreAdmin` on `/datastore/<store>/<ns>` |
| Whole datacenter, its “pbs” storage writes into a namespace | `DatastoreAdmin` on that namespace |
| Whole datacenter, its storage writes at the root | `DatastoreAdmin` on `/datastore/<store>`, not propagated |
| Read only, Blocked | no account |

- **PBS is less fine-grained than {app}**: `Admin` covers the whole server (reboot, disks, sync accounts). At a datastore root, `DatastoreAdmin` also allows its garbage collection. {app} keeps the fine rule and refuses the rest.
- **Preparation**: once per server, as root, on the PBS server page › PBS identities › “See the preparation”. It creates the `wilco-provision@pbs` account, its `provision` token and the `Admin` role on `/access`.
- **Trade-off**: PBS only grants `Permissions.Modify` through `Admin`, so this token can set any ACL. {app} keeps it in the vault and only uses it for the `wilco~…` and `wilco-systeme` accounts, with the `DatastoreAdmin` (on a datastore) and `Admin` (on `/`) roles. It never sets a password.
- **On**: a write without a ready account is refused (“No PBS identity ready”), never made again with the server token.
- **Disabled**: writes go with the server token.

## Glossary {#glossaire}

These terms come up throughout the help and in the interface. The table gives the meaning of each one in a line.

| Term | Meaning |
|---|---|
| Core | The application: interface, database, rights. Decides and signs. |
| Connector | The proxy placed in front of Proxmox, PBS, SSH and BMC, outside the core. Checks, then runs. |
| Internal connector | The local connector, shipped with the {app} stack. |
| External connector | A remote connector, in its VM or LXC, with no inbound port. There can be several. |
| Client portal | Clients' page in the DMZ, fed by the core, one direction. |
| DMZ | Buffer network between the Internet and the inside. |
| Tunnel 7424 | Encrypted link (mTLS) opened by the connector to the core. |
| mTLS | TLS where each side proves its identity with a certificate. |
| Vault | Encrypted store of secrets, inside the connector. |
| Signed order | Write signed by the core, single use and short-lived. |
| PDP | Decision point: the core, which decides. |
| PEP | Enforcement point: the connector, which checks again and runs. |
| Arming | Right to write to a production, 30 minutes, for one person. |
| Scope | What arming allows: datacenter, gestures, count, duration. |
| Passkey | Security key (Touch ID, Windows Hello…) that signs the scope. |
| Chained audit | Log where each line holds the fingerprint of the previous one. |
| Proxmox identity | Proxmox account and token of each person. |
| Gesture | Named action from a closed list, no free command. |
