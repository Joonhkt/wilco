# Security and safeguards {#securite-et-garde-fous}

This page explains how {app} protects your production and your secrets. A **production** datacenter stays read-only until you **arm** it, each action goes through a single window, and everything is logged.

![Security and safeguards](../images/page-securite-en.png)

## At a glance {#en-resume}

- **[Arming](#armer)**: open writing on a production, for you only and for a limited time.
- **[Confirmations](#une-seule-fenetre-par-action)**: know what you are asked before each action.
- **[Console](#console-vnc)**: know the limits of a session opened in a VM or on a node.
- **[Secrets](#secrets)**: know how passwords and tokens are kept.
- **[Certificates](#certificats)**: see what expires, then import or renew.
- **[Audit](#audit)**: find every action and every refusal.

## Arm a production datacenter {#armer}

You arm at the moment you act, in the action's own window. Here is the example of shutting down a VM.

1. Open the action you want (here **Shut down** on a production VM): the window opens **read only**.

   ![Read-only window](../images/securite-1-en.png)

2. Click **Arm**: the 4-digit code appears in the window.

   ![The code](../images/securite-2-en.png)

3. Copy the code: “armed until…” shows. Click the action's button (here **Shut down**): it starts.

   ![Confirm](../images/securite-3-en.png)

4. Find the action in **Administration › Audit log**, success and failure alike.

   ![Audit log](../images/securite-4-en.png)

Already armed, the window says “armed until 15:42” and the action starts directly. To disarm: click “Armed until…” at the top of the page.

## Good to know {#bon-a-savoir}

- Arming lasts 30 min by default and only applies to you. The duration is set in Settings › Security.
- A **test** datacenter is armed by default.
- An API/MCP key never arms. It only writes in production if a person grants its arming request, with their passkey if the production is armed that way ([Claude Code](labo-mcp.md#armement)).
- An automation key can also receive a **mandate**, to act alone on an object group for 30 days by default and 90 at most. It is given with a 4-digit code, never on a production armed by passkey, and never covers an action that opens root access ([My account](compte.md#mandat)).
- If {app} is unavailable or compromised, follow the [Break-glass](secours.md) page.

## Roles and functions {#roles-et-fonctions}

Each API call checks that you have the right **function** on the right **scope**. A VM outside your scope answers 404, a missing function 403. This table links each technical set of roles to its function; to give permissions, use the [Permissions](droits.md#catalogue-des-fonctions) page.

| Set | Function | Allows |
|---|---|---|
| `ReadInventory` | See the infrastructure | Read datacenters, inventory, pages, tasks, health, reports, Ceph |
| `PowerVm` | VM lifecycle | Start, stop, restart, suspend, autostart |
| `ConsoleVm` | VM console | VNC console |
| `SnapshotVm` / `DeleteSnapshotVm` | Snapshots / Delete snapshots | Take, restore / delete |
| `BackupVm` | Backups | Back up, restore |
| `MigrateVm` | VM migration | Migrate |
| `HaVm` | High availability | HA |
| `MoveDiskVm` | Disk moves | Move a disk |
| `ConfigureVm` | VM configuration | CPU, RAM, network, disks, CD, agent |
| `CreateVm` | VM creation and deletion | “New VM”, “Clone”, “Delete” |
| `StopTasks` | Stop tasks and operations | Stop a task or an operation |
| `ApplyTools` | Batch tools | Run a tool |
| `RefreshNodeUpdates` | Node updates | `apt update` |
| `MaintainNodes` | Node maintenance | Maintenance wizard, Ceph PGs |
| `LaunchHelperScripts` | Node maintenance (and VM creation and deletion) | Helper-Scripts script (root on the node) |
| `ArmDatacenter` | Arm a datacenter | Arm, disarm |
| `ReadPbs` / `OperatePbs` | See / Operate the PBS servers | PBS / GC, verification |
| `ManageDatacenters` | Datacenters and PBS servers | Add, edit, delete |
| `ReadAudit` | Audit log | Audit, export |
| `ManageRights` | Permissions and accounts | Accounts, groups, roles |
| `ViewAs` | View as | “View as” (read, logged) |
| `ManageIntegrations` / `ManageSettings` | Integrations / Settings | Their pages |
| `UseLabo` / `ManageLabo` / `ApproveLaboExtensions` | Lab | Environments / settings / extensions |
| `UseClients` / `AccessClients` / `OperateClients` | Clients | View / Guacamole / operate |
| `ManageClientsRegistry` / `ManageClientsCatalog` | Registry / Catalog | Entries / operations offered |
| `RunClientOperations` / `DeployClients` / `DestroyClients` | Operations, deployment, destruction | — |
| `ReadPilotage` / `ManagePilotageCosts` | Management / Set the costs | — |

## Production datacenters: read-only until armed {#datacenters-de-production-lecture-seule-tant-quon-ne-les-arme-pas}

Each datacenter and each PBS is declared **Production** or **Test**. Here is what arming opens, and what does not need it.

- **In production**, you arm for yourself only, and it is logged. An API restart locks everything again.
- **An operation started while armed** keeps the arming for its own writes, until it ends and for 24 h at most ([setting](parametres.md)). The person who started it can retry it, repair the HA service of a step or resume it after an API restart without arming again.
- An operation that is stopped, finished or disarmed loses this arming. If you disarm before or after an API restart, resuming it asks for arming again.
- **Without arming**, three actions remain possible because they have no effect on the VM: the **console**, a **VM backup** (outside stop mode) and a **node backup** to the PBS ([its configuration](datacenters.md#sauvegarde-de-lhote)).
- Any other write to Proxmox is refused. The datacenter's protection is **read again on every write**.

### Arming with a code to copy {#armer-avec-un-code-a-recopier}

- The 4-digit code prevents arming with an absent-minded click. It is **single use**, valid **2 min**, with **3 attempts**. Each refusal is logged, never the code.
- The **Code to copy to arm** setting can remove it: one click is then enough.
- Your arming does not let your keys write. A key's grant applies to that key only ([details](labo-mcp.md#armement)).
- A key opens no console, terminal or shell (403 refusal).
- If you arm or disarm in another tab, the open window follows on its own.

## One window per action {#une-seule-fenetre-par-action}

You always confirm in a single place, and the riskier the action, the more you are asked. A window with a form (Migrate, Add a disk, Restore) shows the **targeted datacenter** and the **arming** at the bottom, and its button acts directly. An action without a form opens a single confirmation:

| Level | Examples | What is asked |
|---|---|---|
| Simple | start, snapshot, backup | Confirm |
| Danger (red) | stop, force stop, reset, revert to a snapshot, restore, bulk actions | Confirm (datacenter armed) |
| Deletion | VM, environment, datacenter | Type the name again |

## VNC console {#console-vnc}

The console requires the “VM console” function, without arming, and each opening is logged. If production is armed by passkey, opening it is signed ([Passkeys](compte.md#passkeys)). Your browser never talks directly to Proxmox.

- The session is single use, for you only. It must be opened within 60 s and lasts 8 h at most.
- Your permissions are checked again every 5 min. If you lose them, the console closes and says why.

## Node shell {#shell-dun-nud}

The shell gives root access to a node, and therefore to the whole cluster. That is why its conditions are stricter than the console's.

- You need the “Node maintenance” function on the **whole** datacenter. A node that belongs to an object group is not enough (403 refusal, logged).
- You must **arm**, in the window itself. Opening and closing are logged, and the session follows the console's rules.
- {app} goes through the **maintenance SSH key**, limited to a signed script. Its install command is pasted again once per cluster ([Integrations](integrations.md#cle-ssh-de-maintenance)).
- Without that key, {app} goes through the Proxmox terminal (`termproxy`), which requires an account of the `pam` realm with `Sys.Console`. Another token is refused with the reason. If only the “login:” prompt shows, sign in by hand.

## Proxmox token: the useful minimum {#jeton-proxmox-le-minimum-utile}

{app}'s token only has the privileges it uses. The recommended role is described in [First steps](premiers-pas.md).

- Set this role **once, on `/`**, and **no other role** on a deeper path, except the lab's on `/pool/labo`.
- Updating through the Proxmox console is reserved to `root@pam`. {app} never asks for the root password to do it.

## Secrets

Here is how {app} keeps passwords and tokens, and when it asks you for them again.

- **Proxmox tokens** are encrypted (AES-256-GCM, `ENCRYPTION_MASTER_KEY`) and only go to the **registered address**. If you change the URL or the TLS, you must **enter the secret again**.
- **Integrations**: their secrets are never shown again, nor written in a log or the audit. Changing the address of Loki, Prometheus or Grafana erases their token: give it again for the new address.
- **OpenID and directory** ([Settings](parametres.md#connexion)): their secrets are encrypted and never shown again. Changing the issuer, tenant, client, server or read account requires entering them again. The directory is always reached encrypted (LDAPS or StartTLS), and an empty password is refused.
- **Lab VMs**: their password is encrypted and shown only to the owner, with a trace. It is also written into their Guacamole connection ([RDP](labo.md#rdp-navigateur)).
- **Local accounts**: passwords are hashed (PBKDF2-SHA256, 600,000 iterations). An account is locked for 5 min after 5 failures, according to *Failures before lockout* and *Lockout duration* ([Settings](parametres.md)). The administrator never knows the password in use: the temporary one gives no permissions.
- **Log out** closes the person's open pages, consoles and terminals everywhere. Open pages also check the account, the password and the permissions again every 60 s by default ([Settings](parametres.md)).
- **Display in a frame**: no other site can embed {app} (`X-Frame-Options: DENY`, `frame-ancestors 'none'`).

## HTTPS of the interface {#https-de-l-interface}

{app} opens over HTTPS on port 8443, with a self-signed certificate created at first start. Your browser therefore shows a warning the first time.

- Before accepting it, compare the SHA-256 fingerprint with the one in the `web` container log.
- Port 8080 redirects to HTTPS, except for the API and MCP, refused with 400: use the `https://` address.
- To serve your own certificate or go through a TLS reverse proxy, see [Installation › HTTPS](installation.md#https).

## Certificates {#certificats}

**Administration › Certificates** gathers every certificate {app} knows, so you can see which ones expire and replace them. The page requires the **Certificates** function, given to the infra admin by default.

### Reading the list {#lire-les-certificats}

- Certificates are grouped by origin: {app}, the nodes, the PBS servers (port 8007), the pinned fingerprints of the datacenters and of the IPMI, and the sites watched by Gatus. The PBS servers, the pinned IPMI fingerprints and the Gatus sites are read only.
- Expiry is shown in days: orange under 30 days, red under 7 days or expired. These thresholds are those of Health and are set in Settings.
- The three figures at the top filter the list. A click on a row opens the detail, with the SHA-256 fingerprint to copy.
- “Changed” marks an IPMI or a node that presents a certificate other than the pinned one. For an IPMI, a link leads to the node page.

### A node's certificate {#certificat-d-un-noeud}

These actions require arming and are logged.

- **Import a certificate** accepts a PFX, or a PEM and its key. {app} checks the key and the expiry at once, then the node interface reloads. {app} never keeps the key.
- **Enable ACME** creates the account if it is missing, then orders the certificate. You need an email, a domain and a challenge: HTTP, with port 80 reachable, or DNS, with the Proxmox plugin and its variables.
- **Renew with ACME** starts the renewal and follows the task. If the order fails, the old certificate stays. In Health, **Certificate expiring soon** carries this button when the node has ACME.
- A certificate from the Let's Encrypt test directory shows a **Test** badge. **Enable ACME** is then offered again to switch to the real one.

### When the fingerprint is pinned {#empreinte-epinglee}

If the datacenter pins this node's certificate, a new certificate must also update the fingerprint.

- **After an import**, {app} queries the main URL and re-pins only if the node presents exactly the certificate just imported. Otherwise the fingerprint stays. The wait is set by `proxmox.certificat.attente`.
- **After an ACME renewal**, nothing is re-pinned automatically. The line turns to “Changed”, and its detail shows the old and the new fingerprint.
- **Accept the new fingerprint** requires arming, reads the certificate again and re-pins only if it is exactly the one shown.

### {app}'s certificate {#certificat-de-l-application}

These actions apply in “auto” HTTPS mode, without arming, because nothing is written to Proxmox. In “file” mode, the certificate is replaced in the server configuration.

- **Import a certificate for {app}** accepts a PFX and its password, or a PEM and its key. It is served without a restart.
- **Regenerate** creates a new self-signed certificate for the same names, served at once. The fingerprint changes, and browsers ask again to trust it.
- **Download** gives the public certificate (.crt) to install on workstations, never the key.

## TLS and fallback URLs {#tls-et-url-de-secours}

When you add a datacenter, you choose how {app} recognises the Proxmox certificate. It checks it **before sending** the token.

| Mode | What is accepted |
|---|---|
| Cluster CA (recommended) | Any certificate signed by the pasted CA: all nodes, renewed certificates included. |
| Pinned fingerprint | This certificate only. |
| Verify | A certificate recognised by the container, with the right name. |

A certificate that nothing recognises is refused. A datacenter or a PBS saved with the former "Do not verify" mode no longer answers until its fingerprint is accepted: Health › **Infrastructure** opens its form, compare the fingerprint, then **Pin and test again** and save. The token secret is not asked again.

With [fallback URLs](premiers-pas.md#url-de-secours), a change is only sent elsewhere if it could not leave.

## Audit

The log keeps every action, successful or not, and every refusal (*AccessDenied*). The correlation ID links everything an action triggered ([Tasks, operations, audit](taches-audit.md)).

If the log can no longer be written (database full or down), every action that changes something is refused before it starts, including orders to Proxmox, consoles and showing a secret. Disarming, revoking, signing in and signing out remain possible.
