# Clients space administration {#administration-de-lespace-clients}

This page is for Infra admins and client operators. It shows how to bring a client into {app}, whether it already exists or everything has to be created, then how to choose the operations support can run for it. Day-to-day use is in the [Clients space guide](clients.md). Semaphore, Guacamole and Uptime Kuma are set up in [Integrations](integrations.md#connecteurs-de-lespace-clients).

![Clients space administration](../images/page-clients-admin-en.png)

## At a glance {#en-resume}

- **[Adding clients](#ajouter-des-clients)**: import the existing Proxmox pools or Semaphore environments.
- **[Detected clients](#clients-detectes)**: take over a client built by hand, recognised by its VLANs.
- **[Compose an environment](#composer-un-environnement)**: create the network, machines, applications and probes of a new client.
- **[Deploying a new client](#deployer-un-nouveau-client)**: start the Semaphore deployment, retry it or abandon it.
- **[Catalog](#le-catalogue-des-operations)**: turn a Semaphore template into a button for support.
- **[Destroying](#detruire-un-client) or [deleting a page](#supprimer-la-fiche)**: remove a client, or a page created for nothing.
- **[Rights per client](#droits-par-client)**: choose who sees, operates or deploys.

## Adding clients {#ajouter-des-clients}

Do your clients already have their pool in Proxmox? The quickest way is to import them all at once. The import rules are in [Importing clients](#importer-des-clients).

1. Open **Clients › Registry**.

   ![Client registry](../images/clients-admin-1-en.png)

2. Click **Import**, choose **From the pools**, then the clients datacenter.

   ![From the pools](../images/clients-admin-2-en.png)

3. Read the preview: each row says its **status**; untick the ones to leave out.

   ![Import preview](../images/clients-admin-3-en.png)

4. Click **Import N clients**: only the registry entries are created.

   ![Import N clients](../images/clients-admin-4-en.png)

5. Confirm in the window. Running the import again creates nothing more.

   ![Confirmation](../images/clients-admin-5-en.png)

## Taking over a detected client {#reprendre-un-client-detecte}

A client built by hand is not in the registry, but {app} can recognise it by its VLANs. These steps create its page without touching what is running.

1. Click the **Detected clients** tab: one client per number, with its VLANs, machines and **State**.

   ![Detected clients](../images/clients-admin-6-en.png)

2. Click **Take over** on a client outside the registry; arm the datacenter if the window asks.

   ![Take over a client](../images/clients-admin-7-en.png)

3. Click **Take over** in the window: its page is created, nothing is written to Proxmox or Terrakube.
4. Open the page, **Network** tab: its VLANs, the differences with the OpenTofu state and the origin of each machine.

   ![A client's network](../images/clients-admin-11-en.png)

## Adding operations to the catalog {#ajouter-des-operations}

Support can only run the operations of the catalog. Here is how to add your Semaphore templates to it in one go.

1. Open **Clients › Catalog**, click **Bulk add** under the map: the Semaphore templates not added yet are ticked.

   ![Bulk add](../images/clients-admin-8-en.png)

2. Untick the ones that do not fit, click **Add N operations**.

   ![Add N operations](../images/clients-admin-9-en.png)

3. Each template becomes a support button, filed in its category (**Update**, **Maintenance**…).

   ![Catalog](../images/clients-admin-10-en.png)

## Good to know {#bon-a-savoir}

- A deployed client is **never deleted** from the registry. Only an abandoned deployment or a page never deployed goes away.
- **Add a sheet** creates an entry by hand. **Create the N in Semaphore** fills in the missing environments.

## The client registry {#le-registre-des-clients}

The registry (`/clients/registry`) is the list of your clients and of each one's links with Proxmox, Semaphore, Guacamole and Uptime Kuma. It needs the **Client registry** function on all, which Infra admins and **Client operators** have by default. These are the fields of an entry:

| Field | Role |
|---|---|
| Code | Lowercase letters, digits, “_”, “-” (40 at most, starting with a letter or a digit); used for **rights** and addresses, never changes. Reserved (addresses of the Clients space): `wilco`, `accueil`, `registre`, `catalogue`, `nouveau`, `deployer`, `deploiement`, `operations`, `alertes`, `alerts`, `registry`, `catalog`, `partners`, `new`, `support`, `runs`, `sondes`, `detected`, `compose`. |
| Company name | The name shown. |
| Datacenter and pool | Pool of its VMs, on a **client datacenter**; never the lab pool; one pool, one client. |
| Semaphore environment | Sent with each operation ([below](#environnement-semaphore-dun-client)). |
| Guacamole group | Empty: the group named like the company name, or the connections starting with the code. |
| Uptime Kuma filter | Status page group, or beginning of the probes' names. |
| Application version | Updated by a successful update; empty: the one read by the checks, in the registry. |
| Contact, notes | Visible on the page. |
| Active | Unticked: the client leaves the home page and its servers disappear from the portal for its people; page, rights and history stay. |

- A click on a key figure filters the list: **Active**, **To complete**, **Failed**, **Disabled** or **Destroyed**.
- In the **Page** column, a blue chip is filled in, a dotted chip is automatic, an orange chip is missing.
- You can also filter by [channel](clients.md#canaux-de-versions), or see the clients with **No channel** and **No version**. The search covers the client, the code, the version and the channel name.
- **Create the N in Semaphore** creates the missing environments of the active entries, with one confirmation.
- **New client** deploys an environment, whereas **Add a sheet** only writes the entry. **Resume** opens a failed deployment.
- The registry writes nothing other than the client's Semaphore environment.

## Importing clients {#importer-des-clients}

The import creates entries from what already exists. A preview gives the **status** of each row before anything is created, and running the import again creates no duplicate.

- **From the pools**: the pool gives the code and its comment the company name. The Semaphore environment is found by the same name or by `client_code`.
- **From Semaphore**: each client environment gives an entry, from `client_code`, `client_name`, `pool`, `datacenter` and `app_version`. Those whose name starts with “.” are ignored.

| Status | Meaning |
|---|---|
| **new** | Will be created. |
| **already in the registry** | Same code, pool or environment as an entry. |
| **no VM: ignored** | Empty pool. |
| **lab: excluded** | The lab pool. |
| **invalid code**, **reserved code**, **invalid pool** | To be created by hand. |
| **duplicate** | Same code or pool as a previous row. |
| **unknown datacenter** | Not a clients datacenter. |
| **pool missing from the datacenter** | Created anyway, to complete. |

To read the pools, the Proxmox token must have `Pool.Audit` ([First steps](premiers-pas.md)). The import is logged.

## Detected clients {#clients-detectes}

**Registry › Detected clients** lists the clients that {app} recognises by their VLANs in the client datacenters, without writing anything. You will see here how they are recognised and what taking one over does.

- A client has a number from 00 to 99 and one VLAN per zone, according to the [addressing plan](#plan-dadressage-des-clients).
- Its pool is the one named like one of its VNets, `cl-` followed by its number or `cl` followed by its number. Otherwise, it is the one holding its `clNN-…` machines.
- Its **State** is **Complete**, or says what is **missing**: a VLAN, the pool, the backups (no job covers its machines) or the probes (if Gatus is set up).
- **Open** leads to its page if it is already in the registry.
- **Take over** creates its page with the pool name as the code and its comment as the name. The datacenter must be armed, and nothing is deployed. Taking a client over is logged, even when refused.

If [Terrakube](integrations.md) is set up, {app} reads the OpenTofu state of each workspace. The **Network** tab of the page then shows its VLANs (**Up to date**, **Gap**), the differences and the origin of each machine. A machine missing from this state is only flagged **Outside OpenTofu**.

### Clients' addressing plan {#plan-dadressage-des-clients}

The plan gives each client its VLANs, VNets and ranges from its number. It is set in [Settings › Clients](parametres.md#clients). For client number N and zone Z (1, 2 or 3):

| What | Rule | By default (client no. 38) |
|---|---|---|
| Zones | `name:suffix` separated by `;` | Security (`sec`), Front (`front`), Back (`back`) |
| VLAN | base + 10 × N + Z | 2381, 2382, 2383 |
| VNet | suffix and two-digit number | `sec38`, `front38`, `back38` |
| Range | `A.(B + Z).N.0/24`, gateway `.1` (prefix `A.B`) | `172.17.38.0/24`, `172.18.38.0/24`, `172.19.38.0/24` |

The 1st zone gets the firewall, the 2nd the application and the web, the 3rd the database. Changing these settings touches nothing that exists, but only the clients on the VLANs of the new plan are then recognised.

## Compose an environment {#composer-un-environnement}

**Registry › Compose an environment** creates a new client from end to end: OpenTofu builds its network and machines, Ansible installs its applications, then {app} sets up its probes and backups. You need the “Deploy a client” function. The wizard has five steps, and nothing is done before the last one.

1. **Client**: give the name, the code in lowercase and the client datacenter. {app} finds the next free number, the network of each zone ([addressing plan](#plan-dadressage-des-clients)) and the pool (`cl-` followed by the number) on its own. A collision (number, VNet, pool, code) blocks **Next**.

2. **Machines**: start from one of the 3 models, then set each machine: VM or LXC, system, size S, M or L. The name, the zones and the address are computed.

   ![Machines step](../images/clients-admin-12-en.png)

3. **Applications**: tick the applications of each machine. **Add a package** offers the [application packages](#paquets-dapplication) of its system, with their questions.

4. **Monitoring and backups**: choose the probes, who to warn (Teams, email), the backups and, with a package, **Snapshot before each installation** (yes by default).

   ![Monitoring and backups step](../images/clients-admin-13-en.png)

5. **Plan**: read what will be created, who will be warned (**Notify**) and **Who launches?** (Semaphore by default, or Terrakube). Arm the datacenter, type `code-NN` again (client code and number), then click **Deploy**.

### The choices of the wizard {#composer-choix}

- The models are: a firewall with a Windows application server and a database, all Linux in LXC, or a single Windows machine. The systems are Debian and Windows Server 2022 and later. Windows is always a VM.
- The firewall is on all 3 zones, the database on the 3rd, the rest on the 2nd. Addresses start at `.11` in the zone's range.
- An application greyed out **soon** is not installed by the deployment yet. The firewall is mandatory.
- A password asked for by a package is generated and kept encrypted.
- The probes check the ping of each machine, the port of each application, the site and its certificate. The site address is in http(s), with no space and no “$”.
- The **resources** probe warns when the CPU, the RAM or the disk goes over a % threshold, set in Settings › Clients. With 0 or the box unticked, it is **disabled**. An empty field is refused. It stays paused until the machine's measuring agent is installed.
- Backups run every night, with the time, the duration and the storage set in Settings › Clients. Without a storage set, the step sends you there.

### What the deployment does {#composer-deploiement}

The deployment is a job. Each step waits for the previous one to succeed:

1. **OpenTofu plan**: the plan is run, then read. If it destroys or replaces anything, it is **refused**: nothing is applied, the page is removed, and **Back to the plan** takes you back to the wizard.
2. **OpenTofu apply**: the plan that was read is confirmed in Semaphore, or approved in Terrakube.
3. **Install by Ansible**: the checksum of each package is checked again, then the playbook installs it. Secrets are sent as a secret variable.
4. **Client backup**: the scheduled backup of the pool is created (`wilco-<code>`, daily retention).
5. **Probes and page**: the Gatus probes are created, with an alert after 3 failures, then the page is activated.

- With **Snapshot before each installation**, the machine first gets an `avant-install-DDMM-HHMMSS` snapshot. It is removed if the installation succeeds, kept otherwise so that you can roll back. If the snapshot fails, nothing is installed.
- The page is created **inactive** at launch, and activated at the end.
- The state of the plan is read again in the launcher before approving or refusing it. If it was decided there in the meantime, it is not approved here.
- Arming is checked again right before applying. If the datacenter was disarmed in the meantime, nothing is applied, the plan keeps waiting in the launcher and the page is kept, inactive.
- If the launcher stops answering, {app} reads its state again several times. When the plan may still be applied, the page **stays**, inactive: check in the launcher before deleting it.
- OpenTofu writes to Proxmox with the access of Semaphore or Terrakube, not with that of {app}. {app} keeps the launch and logs each step.

### Preparing Semaphore or Terrakube {#composer-preparer}

These settings are for the person who writes the OpenTofu module and the playbooks. The OpenTofu state always stays in Terrakube, in the workspace `cl-` followed by the number.

- **Semaphore**: an OpenTofu template that waits for the plan to be confirmed (`clients.reseau.template-semaphore`).
- **Terrakube**: the organization and a job template with plan, approval and apply. The workspace is created if it is missing, with the module set (`clients.reseau.depot-module`, branch and folder).
- **Packages**: the installation playbook (`clients.paquets.template-semaphore`).

| Received by | Variables |
|---|---|
| OpenTofu module | `client_cc`, `client_code`, `client_name`, `pool`, `sdn_zone`, `terrakube_workspace`, `target`, `vlans`, `machines` |
| `target` | The chosen datacenter: id, name, protection, API address. The module's provider must bind to it. |
| `vlans`, under the suffix of each zone (`sec`, `front`, `back` by default) | `vnet_name`, `vlan_id`, `subnet`, `gateway`, `alias` |
| `machines`, by name | `role`, `kind` (`vm` or `lxc`), `os`, `windows`, `cores`, `memory` in MB, `disk` in GB, `networks` (`vlan`, `vnet`, `address`, `gateway`) |
| Package playbook | `client_code`, `target_host`, `target_address`, `target_windows`, `package_url`, `package_sha256`, `package_command`, and the secrets in `package_secrets` (the command refers to them with `{{ package_secrets.name }}`) |

### Application packages {#paquets-dapplication}

A package is a zip archive with its `manifest.yaml`. **Add a package**, in **Settings › Clients › Application packages**, asks for its download address and its SHA-256 checksum. You need the Settings rights.

The Semaphore check playbook (`clients.paquets.template-verification`) downloads the archive and returns its checksum and its manifest. {app} compares the checksum and reads the manifest, without installing anything. Example of a manifest:

```yaml
name: Demo application
version: 2.4.1
systems: [windows-2022, windows-2025]      # debian-12, debian-13, windows-2022, windows-2025
install: "installer.exe install --port {port_web} --db-password {db_password} --host {machine} --silent"
update: "installer.exe update --silent"
port: 8443                                  # TCP probe
parameters:
  - { name: port_web, label: Web port, type: number, default: "8443" }
  - { name: db_password, label: Database password, type: secret }
```

- The command only accepts the questions of the manifest, `{machine}` and `{address}`. An answer only keeps letters, digits and `. _ : / @ + = , -`.
- **Check** downloads the archive again and compares the checksum. If it is different, here or before an installation, the package is **withdrawn**: it is no longer offered or installed, and Health reports it until a matching check.
- The check playbook receives `package_url` and `package_max_mb`. It writes in its log `WILCO_PAQUET_SHA256=<checksum>` and `WILCO_PAQUET_FICHE=<manifest.yaml in base64>`, or nothing for the manifest if the archive has none.

## A client's Semaphore environment {#environnement-semaphore-dun-client}

Each client has a Semaphore environment whose variables are sent with each operation: `client_code`, `client_name`, `pool`, `app_version`, `vlan`, `vms` and `datacenter`. {app} **creates** it and **keeps it up to date**, without ever touching its secrets:

| When | What is written |
|---|---|
| Company name or version changed | `client_name`, `app_version` (Semaphore silent: warning, save again). |
| Successful **update** | Its version (`version_cible`) becomes that of the entry and of the environment. |
| **Create the environment** | An environment named like the code; an environment that already carries the code is **attached** as it is. |

## The operations catalog {#le-catalogue-des-operations}

The catalog (`/clients/catalog`) chooses the **Semaphore templates** that become buttons of the **Operations** tab ([guide](clients.md#operations)). It needs the **Operations catalog** function on all, and nothing is written in Semaphore. **Propose** adds one template, **Bulk add** adds several. This is what you set for each one:

| Field | Role |
|---|---|
| Semaphore template | The playbook run. |
| Label, description | The button, for support. |
| Category | **Update**, **Maintenance**, **Deployment**, **Destruction**. |
| Required function | **Operate**, **Update**, **Deploy** or **Destroy a client**. |
| Confirmation | **Simple**, **type the client code again**, or **type again and arm** (always for a destruction). |
| Parameters | Taken from the template's survey (20 at most). |
| Rank, active | Order; when disabled, it leaves the pages. Never deleted. |

The playbook always receives `client_code` and `client_name`, then the environment's variables. A parameter entered in the form takes precedence over them.

## Deploying a new client {#deployer-un-nouveau-client}

The **New client** wizard (`/clients/new`) runs your own Semaphore deployment template, with VMIDs, VLANs and names computed from your rules. It needs **Deploy a client** on the clients datacenter. If a setting is missing, the **Deployment to configure** block says which one.

1. **The new client**: give the code (used for the pool, the environment and the rights), the company name and the parameters.
2. Click **Compute and check**: the **plan** shows the pool, the **VLAN**, the **VMs**, the environment and the entry, in green if free, in red if taken. Nothing is created.
3. Click **Deploy**: the environment and the entry are created, then the deployment is started and followed. If it succeeds, **the entry becomes active**. Otherwise, [retry or abandon](#reprendre-un-deploiement-en-echec).

If numbers of the plan were taken in the meantime, the deployment is refused and the new plan is shown: read it again, then confirm.

The rules are read in the “.regles” Semaphore environment, which {app} never changes:

| Variable | Role |
|---|---|
| `vmid_base`, `vmid_step` | Slot n: `vmid_base + n × vmid_step`, one VMID per role. |
| `roles` | VM roles (`["app","db"]`). |
| `vm_name` | Name pattern (`{code}-{role}-01`). |
| `pool` | Pool pattern (`{code}`). |
| `vlan_base` | VLAN of slot n: `vlan_base + n`. |
| `template_<role>`, `storage` | Passed to the playbook. |
| `datacenter` | Where to deploy. |

{app} takes the first free slot and checks for collisions: code, pool, VMID, name, environment and VLAN. A chip reminds you to tick **Deployment rules validated** ([Settings](parametres.md#clients)) until it is done.

### Resuming a failed deployment {#reprendre-un-deploiement-en-echec}

The page's banner and the wizard offer two choices:

- **Retry the deployment** starts again with the same environment and the previous parameters. A secret has to be typed again.
- **Abandon** deletes the entry and the environment created by the wizard, once you have typed the code again. The **code becomes free again**: the rights given on this client and its partner links go with the entry.
- Abandoning is **refused** if the pool exists (go through [Destroying a client](#detruire-un-client)) or if a portal account is attached (remove it first).

## Destroying a client {#detruire-un-client}

Destroying deletes a client's VMs and pool, with no way back. The action is in the **⋯** menu of the **Operations** tab of its page. It asks for a reason, the client's code and the armed datacenter.

- If the destruction succeeds, the entry is **marked destroyed**. It is kept, but can no longer be reactivated. The Semaphore environment stays as it is.
- If it fails, nothing is marked.
- It is refused if a VM number of the Semaphore environment is taken by a machine outside the client's pool, or if these numbers cannot be read.

## Deleting the page of a client never deployed {#supprimer-la-fiche}

For a page created by mistake, or a client that was never deployed in the end, use **⋯ › Delete the page** on its page. You need the registry right, the client's name typed again and the armed datacenter. The action is audited.

- The page goes with its tasks, its partner links and the rights given on this client. A page created again with the same code does not inherit them. Nothing is touched in Proxmox or in Semaphore.
- Deletion is refused, with the reason, in these cases:
  - The client is destroyed: its page is kept for the history.
  - A machine is in its pool, or a task is running.
  - A deployment has already been started. If it failed, use **Abandon**.
  - Probes or a portal account are attached. Remove the account first: it would open a page created again with the same code.

## Rights per client {#droits-par-client}

These functions are given in *Administration › Permissions* ([Permissions](droits.md)). You can limit them to a datacenter, to a client or even to a VM.

| Function | What it opens |
|---|---|
| **See the clients** | Home, page, history. |
| **VM access** | Guacamole and RDP access, console. |
| **Operate the clients** | Level 1 big buttons, maintenance operations; arm the client's datacenter. |
| **Update the clients** | Level 2 big buttons, catalog updates. |
| **Deploy a client** | [Wizard](#deployer-un-nouveau-client) and [retry](#reprendre-un-deploiement-en-echec). |
| **Destroy a client** | The [destruction](#detruire-un-client). |
| **Client registry** | The registry (on all). |
| **Operations catalog** | The [catalog](#le-catalogue-des-operations) (on all). |

- The **Customer support** role can view, open the access to the VMs, operate and use the lab. The **Client operator** role has everything else as well.
- A function is given on **all**, **a datacenter**, **a client** or **a VM**. In the last case, the person sees the client with this VM only.

## What is logged {#ce-qui-est-trace}

To find out who did what, filter the audit log on the **Clients** module. These are the actions it contains:

| Action | When |
|---|---|
| *ClientImport*, *ClientCreate* | Entry created (import or by hand). |
| *ClientTakeOver* | Detected client taken over, or refused. |
| *ClientNetworkDeploy*, *ClientNetworkPlanRefused* | Client network launched, applied, failed or refused; OpenTofu plan refused. |
| *AppPackageAdd*, *AppPackageVerify* | Application package added or refused; checksum checked again, matching or package withdrawn. |
| *ClientAppInstall*, *ClientProbesCreate* | Package installed by Ansible, or the failure; environment probes created, page activated. |
| *ClientUpdate* | Entry changed (before → after), or version taken over. |
| *ClientDeactivate*, *ClientActivate* | Client disabled or enabled again. |
| *ClientOperation* | Action on a VM from the page. |
| *ClientRun*, *ClientRunEnd*, *ClientRunStop* | Operation started (or refused), finished, stopped. |
| *ClientDeploy*, *ClientDeployRetry*, *ClientDeployAbandon* | Deployment started, retried, abandoned or refused. |
| *ClientDelete* | Page of a never-deployed client deleted, or refused. |
| *ClientDestroy* | Destruction started (with reason) or refused. |
| *ClientCheck* | Check started from the page. |
| *ClientSemaphoreSync* | Semaphore environment written, or the failure. |
| *ClientCatalogCreate*, *ClientCatalogUpdate* | Catalog operation added or changed. |

A refused access is logged as *AccessDenied*, an arming as *Arm* / *Disarm*.

## Settings {#parametres}

The settings of this page are in the **Clients** group of the [Settings](parametres.md#clients). The others are in the [guide](clients.md#parametres-utiles).

- **Datacenters**: those that hold clients.
- **Deployment rules**: their environment (`.regles`) and their validation.
- **Versions**: the target version variable (`version_cible`), the channels and the beginning of the update templates' names.
- **Display**: the task tracking and the number of history rows.
