# First steps {#premiers-pas}

This page takes you from the installation to your first datacenter visible in {app}. You need root access to a Proxmox node. Follow the sections in order the first time, then come back to them for each new datacenter.

## At a glance {#en-resume}

- **[Wizard](#assistant-de-premiere-installation)**: set the brand, the sign-in and the first account.
- **[API token](#creer-le-jeton-dapi-sur-proxmox-ve)**: give {app} access to Proxmox, full or read only.
- **[PBS token](#creer-le-jeton-sur-proxmox-backup-server-facultatif)**: do the same for a backup server.
- **[Datacenter](#ajouter-un-datacenter)**: add it, choose its protection and test the connection.
- **[Check rights](#verifier-les-droits)**: see what the token allows, and fix what is missing.
- **[Connector](#connecteur-d-une-prod)**: link a production located on another site.

## The first-install wizard {#assistant-de-premiere-installation}

On first start, a wizard opens in the browser and sets everything, with no file to edit.

1. **The code**: read it in `docker compose logs api` (8 characters, valid for 1 h, 5 tries, usable once). Every wrong try and every code issued is in the audit log.
2. **Brand**: the name, the logo, the theme (base, shipped or an uploaded `.zip`), the language, and if you have one a [presets file](installation.md#prereglages). Yours applies after **Finish**.
3. **Sign-in**: local accounts only, **Microsoft Entra ID**, a **directory** (LDAP, Active Directory) or **another OpenID**. **Test** tries the setting before you go on.
4. **First account**: login and password of the **local break-glass account** (all rights): it signs in even when Microsoft or the directory is down.
5. **Address**: the address where the team opens {app} (suggested from your browser's) and the HTTPS: {app}'s own certificate (created and renewed by itself), **your certificate** (`.pfx`, or `.pem` with its key) or **an HTTPS proxy in front**.
6. **Connectors**: your Proxmox are **reachable from here** (the built-in connector is enough) or **also on other sites** (the tunnel listener opens, port 7424).
7. **Summary**, then **Finish**: everything is saved at once, you are signed in, the wizard never comes back.

The wizard does not ask for a datacenter: it is the first step of the **Getting started** card. All these choices can be changed later in **Administration › Settings**.

## Getting started {#pour-commencer}

Once signed in, you find a **Getting started** card on the **Dashboard**, which guides the administrator's first steps.

- It offers to add a datacenter, invite the team, connect the mail and back up the volumes. Each line opens the right screen.
- **Back up the volumes** leads to [Data and backup](installation.md#donnees-et-sauvegarde). Keep the `cles` volume separately, offline.
- **Close** hides the card for good.

## 1. Creating the API token on Proxmox VE {#creer-le-jeton-dapi-sur-proxmox-ve}

{app} connects to Proxmox with an **API token**, which belongs to a dedicated user of the `pve` realm. One token is enough for the whole cluster. {app} can [create it for you](#ajouter-un-datacenter); to do it yourself, run these commands as root on **one** node:

```sh
pveum user add {app-id}@pve --comment "{app} jeton-auto"
pveum role add Wilco --privs "VM.Audit,VM.Console,VM.PowerMgmt,VM.Snapshot,VM.Snapshot.Rollback,VM.Backup,VM.Migrate,VM.Allocate,VM.Clone,VM.Config.Disk,VM.Config.CDROM,VM.Config.HWType,VM.Config.Options,VM.Config.CPU,VM.Config.Memory,VM.Config.Network,VM.Config.Cloudinit,VM.GuestAgent.Audit,SDN.Use,SDN.Audit,SDN.Allocate,Datastore.Audit,Datastore.AllocateSpace,Datastore.AllocateTemplate,Datastore.Allocate,Pool.Audit,Pool.Allocate,Sys.Audit,Sys.Console,Sys.Modify,Sys.PowerMgmt,Sys.Syslog,Sys.Incoming,Mapping.Audit,Mapping.Modify"
pveum aclmod / -user {app-id}@pve -role Wilco
pveum user token add {app-id}@pve {app-id} --privsep 0
```

- The **secret** is shown only once.
- *Administration › Datacenters and PBS › API tokens* writes these commands **for your token**. That script also works on PVE 8, where it sets `VM.Monitor` instead of `VM.GuestAgent.Audit`.
- If the token already exists, the script stops before creating anything. Remove the old one with `pveum user token remove`, then run it again.

> **Set this role once, on `/`, and no other role on a deeper path** (`/nodes`, `/storage`…), except the lab's on `/pool/labo`. A deeper role **replaces** the one on `/`: statistics at 0, console refused.

![Token guide](../images/jetons-en.png)

### Choosing the access {#acces-du-jeton}

- **Read and write** sets the `Wilco` role above. Writes remain subject to [arming](securite.md).
- **Read only** sets `PVEAuditor`, a Proxmox built-in role. {app} sees everything, but Proxmox refuses every action, even when armed.
- In read only, the node logs are empty, because `PVEAuditor` does not give `Sys.Syslog`. On PVE 8, the addresses read by the QEMU agent are missing too, for lack of `VM.Monitor`.

### What each privilege is for {#privileges-du-jeton}

| Privilege | Used for |
|---|---|
| `VM.Audit` | VM configuration, state, metrics |
| `VM.Console` | Built-in console |
| `VM.PowerMgmt` | Start, stop, restart, suspend |
| `VM.Snapshot`, `VM.Snapshot.Rollback` | Snapshots |
| `VM.Backup` + `Datastore.AllocateSpace` | Backups |
| `VM.Migrate` | Migrations, evacuation, rebalancing |
| `VM.Config.Disk` + `Datastore.AllocateSpace` | Add, move, grow disks |
| `VM.Config.CDROM` | CD drive |
| `VM.Config.Cloudinit` | Cloud-init on SCSI |
| `VM.Config.Options` | onboot, OS type, agent |
| `VM.Config.CPU`, `VM.Config.Memory` | CPU and RAM from the VM page |
| `VM.Config.Network` + `SDN.Use` | Bridge and VLAN of a card |
| `SDN.Audit` | SDN zones |
| `SDN.Allocate` | Create zones, VNets and subnets (“New VNet” of the SDN page) |
| `VM.GuestAgent.Audit` | Addresses seen by the QEMU agent |
| `VM.GuestAgent.Unrestricted` (optional) | Password of an account in the VM (VM sheet); PVE 8: `VM.Monitor` |
| `Datastore.Audit` | Storages and backups |
| `Datastore.AllocateTemplate` | Upload and download ISOs |
| `Datastore.Allocate` | Delete an ISO (existing role: `pveum role modify Wilco --append 1 --privs Datastore.Allocate`) |
| `VM.Allocate`, `VM.Config.HWType` | New VM (checked before starting it) |
| `VM.Clone` (optional) | New VM from a template |
| `Pool.Audit` | Pools (without it, **no error**: empty pools) |
| `Pool.Allocate` | Put a VM in a pool (new VM, pool change) |
| `Sys.Audit` | Cluster, tasks, HA, disks, Ceph, certificates, nodes |
| `Sys.Console` | HA resources |
| `Sys.Modify` | Maintenance `noout`, `apt update`, stopping a task started elsewhere |
| `Sys.PowerMgmt` | Restarting and shutting down a node |
| `Sys.Syslog` | Node logs (Logs page; existing role: `pveum role modify Wilco --append 1 --privs Sys.Syslog`) |

Updating a node **through the Proxmox console** is reserved to `root@pam` in a session, never to a token. Use the SSH key, Semaphore or do it by hand. Cloning a VM also requires `VM.Clone` and `VM.Allocate`.

### On the lab cluster {#jeton-du-labo}

The lab requires one more role, on this cluster only:

```sh
# Lab: clones placed in the lab pool (here "labo"); the lab templates must be in this pool
pveum role add WilcoLabo --privs "VM.Clone,VM.Allocate,VM.Config.Cloudinit,Pool.Allocate,Pool.Audit"
pveum aclmod /pool/labo -user {app-id}@pve -role WilcoLabo
```

### Node statistics at 0: a role was left on `/nodes` {#noeuds-sans-statistiques}

The nodes are online, but show “0 cores” and empty bars, and evacuation is refused for “insufficient RAM”. This means a role was set on `/nodes`.

- **Check rights** ([below](#verifier-les-droits)) shows each masked node and the command that frees it. The figures come back at the next refresh.
- A missing privilege, by contrast, only blocks its own operation (“Permission check failed”).

## 2. Creating the token on Proxmox Backup Server (optional) {#creer-le-jeton-sur-proxmox-backup-server-facultatif}

If you have a PBS, it needs its own token, always created by hand. Run these commands as root on the PBS; the *API tokens* guide writes them for your token:

```sh
proxmox-backup-manager user create {app-id}@pbs --comment "{app}"
proxmox-backup-manager user generate-token {app-id}@pbs {app-id}
proxmox-backup-manager acl update / Audit --auth-id {app-id}@pbs
proxmox-backup-manager acl update / Audit --auth-id '{app-id}@pbs!{app-id}'
# Optional: sync operations (Remote.Audit, which the Audit role does not give)
proxmox-backup-manager acl update /remote RemoteAudit --auth-id {app-id}@pbs
proxmox-backup-manager acl update /remote RemoteAudit --auth-id '{app-id}@pbs!{app-id}'
# Optional: garbage collection and verifications from the application
proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id {app-id}@pbs
proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id '{app-id}@pbs!{app-id}'
# Optional: stop a task started elsewhere (Sys.Modify on /system/tasks, PBS Admin role)
proxmox-backup-manager acl update /system/tasks Admin --auth-id {app-id}@pbs
proxmox-backup-manager acl update /system/tasks Admin --auth-id '{app-id}@pbs!{app-id}'
# Check: the token's effective rights (Datastore.Audit and Sys.Audit must appear)
proxmox-backup-manager user permissions '{app-id}@pbs!{app-id}' --path /
```

- On PBS, each role is granted **twice**: to the user and to the token.
- Only give `Admin` on `/system/tasks`, never on `/`.
- Without these rights, PBS returns **empty** lists. {app} detects it and gives the missing commands ([diagnosis](pbs.md#droits-du-jeton-et-diagnostic)).
- In **Read only**, the guide keeps only `Audit` on `/` and `RemoteAudit` on `/remote`. You can then neither run a garbage collection or a verification, nor stop a task.

## 3. Adding the datacenter {#ajouter-un-datacenter}

A wizard asks for the address, the token, the certificate and the protection, then you test the connection.

1. Open **Administration › Datacenters and PBS**, then click **New datacenter** (**New PBS server** for a PBS).

   ![New datacenter](../images/premiers-pas-1-en.png)

2. **Address** step: type the **Name** and the **API URL** (`https://<a-node-ip>:8006`; PBS: 8007), then **Next**.

   ![Address](../images/premiers-pas-2-en.png)

3. **Token** step: choose **{app} creates the token**. Type the **Account** (`root@pam` by default) and its **Password**, choose the **Access**, then click **Create the token** ([what {app} creates](#jeton-cree-pour-vous)). If you already have a token, choose **Do it myself**, then type its ID (`{app-id}@pve!{app-id}`) and its secret.

   ![Token](../images/premiers-pas-3-en.png)

4. **Certificate** step: choose **Cluster CA** (recommended) and paste the output of `cat /etc/pve/pve-root-ca.pem`. For a PBS or a standalone node, choose **Pin the fingerprint**.

   ![Certificate](../images/premiers-pas-4-en.png)

5. **Protection** step: choose **Production** (read-only until armed) or **Test** (armed by default), then **Save**. If another {app} already seems to manage this Proxmox, the step says so; if it acted there less than 24 h ago (`proxmox.ajout.autre-wilco`), adding it asks for a confirmation: the passkey of an administrator if arming by passkey is on; otherwise arm a production datacenter, or copy a code while there is none.

   ![Protection](../images/premiers-pas-5-en.png)

6. On the datacenter's card, click **Test the connection**: the version and the nodes show up. For a PBS, these are the datastores and the token rights.

   ![Test the connection](../images/premiers-pas-6-en.png)

The secret is encrypted and never shown again. When editing, leave it empty to keep it. You must enter it again if a URL or the TLS policy changes. A URL that leads to another cluster is refused: declare a new datacenter.

The warning about another {app} is not a protection: an account with a name chosen by hand is not recognised. It concerns neither a change of address nor a configuration import.

### When {app} creates the token {#jeton-cree-pour-vous}

{app} creates the user, the role, the rights and the token, as the commands would, then keeps the secret.

- **Password**: it is used only once. It is neither stored, nor logged, nor written in the audit. No MCP tool offers this action, because a root password does not go through an AI.
- **Self-signed certificate**: {app} stops **before** sending the password and shows the fingerprint. Compare it in Proxmox, then click **This is the right fingerprint**. It is carried over to the **Certificate** step.
- **Second factor (TOTP)**: the **One-time code** field appears when Proxmox asks for it.
- **Owner of the token**: it is never `root@pam` nor the account you typed, because the token would get all their rights.

If one of these items already exists and does not fit, {app} changes nothing and proposes another name:

- **A token with the same name** is never replaced (`-2`).
- **A user** is reused only if it carries the {app} marker in its comment, is in no group, and has no rights or exactly those of the chosen access (otherwise `-2`). The token would otherwise inherit its rights.
- **A role** (`Wilco`, `WilcoLabo`) is reused only if it has exactly the privileges of the chosen access (otherwise `Wilco-2`).

### Check rights {#verifier-les-droits}

**Check rights** shows what {app} can do with its token, without writing anything. The button is on a datacenter's card, under **Test the connection**, and at the top right of its page.

![Token rights](../images/premiers-pas-7-en.png)

- **The verdict** counts the possible functions: “{app} can do 14 functions of 19”.
- **The functions** are grouped by family: ✓ possible, ✗ impossible, ⚠ possible on some of the nodes or storages. One click gives the missing right, the path and the nodes affected.
- **“Not checked (timeout)”** marks a read that took too long. The timeout is set in Settings.
- **Masked rights** marks a role set on a lower path (`/nodes/<node>`), which **replaces** the one on `/`. Each path says what it lost, with the `pveum acl delete` command to copy.
- **Fix** gives the privileges to add, the roles to remove and the check command. Run them in a node's shell, then click **Check again**. `<rôle>` is the role that was set, shown by `pveum acl list`.
- If that role is a Proxmox built-in one (`PVEAuditor`…), {app} proposes to create the `Wilco` role beside it, never to modify it.
- **All rights of {app}** lists each privilege of the role, granted or not, and the commands of the full role.

The same button exists on each host, for people who manage the datacenters:

- **On a node**, it checks the token function by function, then the maintenance SSH key. The key is only tried if the node is already joined.
- **On a Docker host**, it checks the SSH connection, the docker group (no sudo), the `docker compose` and `buildx` plugins, write access to the stacks folder and whether the private registry has credentials.
- **On a PBS**, it shows the token rights, with the commands to run.

### Default backup {#sauvegarde-par-defaut}

This is the storage that is **preselected** when you back up a VM ([VM page](fiche-vm.md#sauvegardes), [bulk actions](inventaire.md#selection-multiple-et-actions-groupees)), with its mode and compression. If it does not exist on the VM's node, {app} takes the only PBS, otherwise the first storage.

### Pinning the cluster CA {#epingler-la-ca-du-cluster}

The CA is the same on all the nodes of a cluster. With it, {app} accepts **all nodes**, hence the fallback URLs, and **renewed** certificates.

1. On a node, run `cat /etc/pve/pve-root-ca.pem`.
2. Paste the whole block (`BEGIN` … `END CERTIFICATE`) into **Cluster CA**.
3. Click **Test the connection**: each URL must answer.

A node certificate or a private key is refused.

### Pinning the TLS fingerprint {#epingler-lempreinte-tls}

The fingerprint suits a PBS or a node without a CA. It is only valid for **one** node.

1. Click **Test the connection** without a fingerprint. {app} stops **before sending the token** and shows the server's one.
2. Compare it with Proxmox: `openssl x509 -in /etc/pve/local/pve-ssl.pem -noout -fingerprint -sha256`.
3. Click **Pin and test again**.

- A fingerprint that changes is refused. Check it before replacing it.
- With a **publicly trusted certificate** (Let's Encrypt or similar), the fingerprint would break at every renewal. The test then offers **Switch to "Verify" and test again**, which clears the fingerprint and verifies the certificate.

### Fallback URLs {#url-de-secours}

Without fallback URLs, the datacenter may become unreachable when its entry node restarts. You can give up to 4 of them, to other nodes, over `https` and with the CA pinned.

- A URL that does not answer (refusal, certificate, 5 s without a connection) hands over to the next one. The main URL is tried again every 2 min.
- A change sent without an answer is never sent elsewhere.
- The console opens on the node in use.
- **If you give none**, {app} automatically goes through the other nodes of the cluster, with the CA or the fingerprint pinned. With the system authorities, fallback URLs are needed.

## 4. Checking {#verifier}

The datacenter now appears in the [Dashboard](dashboard.md), and [Health](sante.md) lists what needs a look.

### The Datacenters and PBS page {#la-page-datacenters-et-pbs}

*Administration › Datacenters and PBS* is shown as **Cards** or as a **Diagram**. In the diagram, a green line is the main URL, orange dashes a fallback URL, and red dots mean that nothing answers.

![Infrastructure](../images/infrastructure-en.png)

- The **⋯** menu lets you edit the datacenter, open its web interface, see the token commands or delete it.
- Deletion is refused for the lab's datacenter, and for a datacenter that holds environments or has a job running.
- A new address or a new token is refused if it leads to another cluster, or if it no longer sees any VM: rights, groups and schedules are kept by VM number. For another cluster, add a datacenter.
- **Allow the automatic tasks**: on a datacenter or a PBS just added, {app} does nothing by itself (accounts for people, nightly node backup, safe fixes of Health, templates and scripts) until you click this button, once for each. What you ask for or plan there works. Those that were there before the update go on as before.

## 5. A production with its own connector {#connecteur-d-une-prod}

A production installed on another site is linked to {app} through a connector, on its own VM. The lab datacenter does not need one, because its connector is already inside {app}. First open port 7424 of the core ([A production outside the stack](installation.md#connecteur-distant)), then prepare this VM, which you can clone for each production:

| Item | Value |
|---|---|
| System | Minimal Debian 13, Docker Engine 24+; or an LXC container from the connector template |
| Size | 1 vCPU, 512 MB of RAM, 8 GB of disk |
| Network | outbound to the core (7424) and to port 8006 of the production's nodes; **no inbound port** |
| Time | NTP running: a core order is accepted only within a few seconds (*Settings › Security*) |
| Folder | `sudo install -d -o 1654 -g 1654 -m 750 /etc/wilco-connecteur` (the image's `app` user) |

1. On the *Administration* page, click *Add a production*. Give a name and the datacenters concerned, then **copy the command** and run it on the VM.
2. Compare the **12-character code** shown on the VM and on screen, then link with your passkey. If one side shows 6 digits, it is older: cancel and update it first. If the VM refuses the number it receives, update {app} then start again. If the passkey is turned off, arm the datacenters.
3. Start the connector. Its key, its certificate and the CA are in `/etc/wilco-connecteur`.
   - With the [connector stack](installation.md#connecteur-compose): `docker compose --profile connecteur up -d connecteur`.
   - With Docker alone: `docker run -d --name wilco-connecteur --restart unless-stopped --read-only --cap-drop ALL --security-opt no-new-privileges --tmpfs /tmp -v /etc/wilco-connecteur:/etc/wilco-connecteur:ro -v wilco-connecteur-coffre:/var/lib/wilco-connecteur <image>`.
   - In LXC, the [script](installation.md#connecteur-modele-lxc) starts the service. Otherwise: `pct exec <CTID> -- systemctl start wilco-connecteur`.
4. Check that the tunnel appears in [{app} status](etat-wilco.md).
