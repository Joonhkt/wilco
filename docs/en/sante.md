# Health {#sante}

Health gathers what needs a look, across **all** your datacenters and PBS servers. Each point says what is wrong and where, then leads to the action that fixes it. You will also find here the list of everything that is checked, with each threshold.

![Health](../images/page-sante-en.png)

## At a glance {#en-resume}

- **[Handle a point](#gestes)**: start the action that fixes it, from its button.
- **[Understand an alert](#expliquer)**: ask the AI what it means and what to do.
- **[Ignore an alert](#ignorer-une-alerte)**: take what you accept out of the counters, for a while or everywhere.
- **[Set the checks](#parametres)**: change the thresholds, the time and the actions done on their own.
- **[See what is checked](#ce-qui-est-verifie)**: find each rule, its threshold and its solution.
- **[Find a lead](#traiter-un-point)**: know what to do, point by point.

## Steps {#etapes}

These steps go from the first look to a point that is fixed, or ignored if you accept it.

1. Open **Health**, then read **To handle first**: the three most severe points, production first.

   ![To handle first](../images/sante-2-en.png)

2. Further down, each datacenter and each PBS has its ring, with its **points to see**.

   ![The Health rings](../images/sante-1-en.png)

3. Click a point's **title** for its details: the full text and every object concerned.

   ![A point's details](../images/sante-3-en.png)

4. Click the **action button** (for example **Restart the service**): a window shows the target, asks for arming, then acts.

   ![Action button](../images/sante-4-en.png)

5. For a known and accepted point, click **Ignore**, then choose the **reason**, the **duration** and the **scope** (this alert, or this check type everywhere).

   ![Ignore an alert](../images/sante-5-en.png)

6. To check again right away, click **Run the checks again**: the point disappears once fixed.

   ![Run the checks again](../images/sante-6-en.png)

## Good to know {#bon-a-savoir}

- Opening the page runs nothing: it shows the last result.
- A point without a direct action has **Why** (or **Explain** if the AI is not set up), and a lead in [Handling a point](#traiter-un-point).
- Every check and its threshold are in [What is checked](#ce-qui-est-verifie).

## When the checks run {#quand-les-verifications-tournent}

The checks run on their own, and you can also start them. This table says what triggers them. Only one runs at a time: a request joins the one in progress.

| When | What |
|---|---|
| **When the API starts**, **when a datacenter or PBS is added** | Everything at startup (“Check at startup”), its block only when it is added. |
| **Every 24 h**, from the start of the last full check | Everything is checked. With “Time of the check” (`sante.heure`, HH:MM, server time, [Settings](parametres.md)), a check also starts every day at that time. “Next” shows it. |
| **On demand** | **Run the checks again** for everything, a block's round button for that block only. |
| **After a maintenance** of a node or the cluster | Its datacenter's block. |
| **After a change** to what is checked (lock removed, node added or removed, VM deleted, SSH key script updated, certificates renewed, backup changed, Ceph pause ended, CPU profile applied, Evacuate, Bring back, Rebalance, OSD action) | The datacenter concerned, in the background. The 24 h deadline does not move. |

The top of the page shows the end and duration of the last check, the next due time and the progress. Clicking one of the **three counters** filters by its severity, like the address `/health?severity=critical|warning|info`.

## Reading the page {#lire-la-page}

The page has two views: the summary to see the most severe first, the list to go through everything. What you see there depends on your rights ([Permissions](droits.md)).

- With a restricted scope, you see the datacenters you read in full, and the PBS servers if you read them. The address `/health?dc=…` opens a single block.
- With an account limited to pools or VMs, you only see the points of **your** VMs: backups, snapshots, lock, HA, replication, QEMU, disks left out of backups and inflated RAM. No point about a node, a storage, Ceph or the cluster is shown.
- That same account has no “Set up”, no **Run the checks again** and no history, because they need the whole datacenter. “VMs on an old QEMU” is always informational there, with a link to the Inventory.
- An administrator also sees, while production is armed with a code, an invitation to use a passkey. It is not a point: nothing is counted or blocked ([Settings](parametres.md)).

### Summary view {#vue-synthese}

- A **ring** splits the points by severity. In the centre, the **points to see** count the alerts and warnings, like the datacenter's card and page. “Check not possible” means the server could not be read.
- Clicking the ring opens its list, and the round button checks it again.
- Each point of **To handle first** has its button (or **Select these VMs**), **Explain** and **Ignore**.
- If you follow the clients, a **Clients** line counts the alerts and the clients in incident. **See the alerts** leads to Clients › Alerts.

### List view {#vue-liste}

- You can **filter** by severity, family or block, and search for a text or a VM name. The **Ignored** points follow the same filters.
- A point's title opens its **details**, and the arrow on the right opens the page concerned. Each **chip** opens the page of a VM, a node or a task.
- The technical term (N+1, DRP, noout, ACME, fingerprint) is in a badge, and the command is folded. A hardware point adds “Hardware side: …” (cable, bay, indicator).
- **Not done** lists what could not be checked, and why. A refused read is never an anomaly.
- **Latest checks** keeps the last 50.

### Points of the same type {#points-de-meme-type}

- Several points of the same check, severity and block form **one row**. One click opens it, and each point keeps its action, its **Ignore** and its link.
- The counters, the rings and the “points to see” always count points one by one.
- **Maintenance of the whole datacenter** appears when a maintenance fixes these points: pending updates, reboot due, old kernels or /boot space. It opens the “The whole cluster” wizard, which goes through the nodes one by one. You need the maintenance right on that datacenter.

### The actions of a point {#gestes}

When {app} can fix a point, a button **named after the action** opens the usual window, with the target and the arming. The check runs again after the action. The button is hidden if you do not have the right, and in “view as”.

| Button | For |
|---|---|
| **Add to a backup job**, then **Back up now** (if every VM is already in a job) | VMs without backup. One VM opens its Back up window, several open the inventory, VMs ticked. |
| **Update** / **Update the script** | SSH key script too old |
| **Check rights** | A datacenter's or PBS's token |
| **Renew the certificate** | The node's window |
| **Update the repositories / the time / the DNS** | Configure the node's host |
| **Clean up the events**, **End the Ceph maintenance** | Ceph page (`noout`, `norebalance` flags) |
| **Update the node**, **Maintenance** | Maintenance assistant (“Update” or “Reboot” chosen in advance) |
| **Re-enable the job** | Backups tab |
| **Unlock the VM**, **Rename the VM** | The VM's page |
| **Clean up the datastore**, **Prune the datastore** | The PBS's page (prune, then GC) |
| **Move the disks** | Tool |
| **Rebalance the RAM**, **Update the CPU profile** | Tools, on the point's datacenter |
| **Reduce RAM** | A node's allocated RAM. For each running VM, the window proposes the RAM peak over 30 days plus a margin, to the GB (`sante.ram-reduite.marge`, `sante.ram-reduite.jours`). Without a balloon, the new RAM counts after a restart, never chosen by default. |
| **Cap I/O**, **Remove the cap** | I/O wait. For the VMs that read and write the most over 1 h, the window proposes a cap at `sante.plafond-es.part` of the average throughput, without a restart. A container cannot be capped. |
| **Replicate to another node** | “VMs that cannot be relocated”. You choose a target node with the same ZFS storage and the frequency. The ZFS VMs are ticked and do not move. |
| **Rerun the migration** | “Failed tasks”. The target and the mode come from the log and can be changed. |
| **Power on**, **Restart the service** | “PBS server unreachable” |
| **Enforce 2FA on the realm** | Proxmox accounts without a second factor. Every account of the chosen realm will need one. You can tick the accounts that never signed in to disable them. Infra admins only, with arming. |
| **Add the node to the storage** | Fleecing storage missing on a node. It is kept and added to the nodes that do not see it. |

- Reducing the RAM and capping the I/O need the right to configure a VM. Replication and PBS actions need node maintenance, and a migration needs the right to migrate.
- Without a direct action, **Set up** looks for the cause, says in one line why the point matters, then offers the action {app} does itself.
- **Migrate the VM** asks for the arrival storage if a local disk is on a storage missing on the target node. It is preselected when there is only one.

### Select these VMs and Explain {#selectionner-ces-vm-et-expliquer}

**Select these VMs** opens the [inventory](inventaire.md) with these VMs **ticked**, ready for a bulk action.

![Selecting VMs from the Health page](../images/inventaire-selection-en.png)

### Explain with the AI {#expliquer}

**Explain** asks the AI (Claude) what the alert means, its likely cause and what to do. No IP address, name or secret is sent.

- It needs an [API key](parametres.md#sante). The button is also under each log, and as **Explain the failure** on an operation.
- On a VM, the AI can suggest an action: start, shut down, force stop, restart or unblock. The **Solution: Force stop** button, for example, opens the usual confirmation, with the arming. It is hidden without the right.
- **It doesn't work** asks for other solutions and adds a console of the VM, or the node's shell. The rights and arming are those of the console.
- **Paste the command** types it without Enter: you read it and run it yourself. If the VM has no text terminal, the command is copied.

## Gatus unreachable {#gatus-injoignable}

This point appears when the Gatus connector is set but its API does not answer. It gives the error and leads to [Integrations](integrations.md). Only reads are paused, and they are tried again every 30 s at most (setting “Re-read of Gatus probes”).

## Ignoring an alert {#ignorer-une-alerte}

You can set aside a known and accepted alert. It leaves every counter as long as your decision holds, in Health as well as on the dashboard and in Datacenters.

- **The reason** is *False positive*, *Accepted risk*, *Planned*, *Not applicable here* or *Fixed*. An accepted risk needs a **comment**.
- *Fixed* has no duration or scope: a check starts right away, and the alert comes back if the problem is still there.
- **The duration** is 7, 30 or 90 days, or *Until further notice*. **The scope** is *this alert* or, for an administrator, *this check type everywhere*.
- The alert **comes back** at the due date, or earlier if it **gets worse**: higher severity or, for *this alert*, a new element concerned. A changing figure does not count: “RAM at 85 %” then “87 %” stays the same alert.
- For “Promised RAM”, the decision ends when the promised RAM goes back under the threshold.
- You need the *Node maintenance* right on the datacenter, or on “all” for a PBS. The audit log keeps each decision (*HealthIgnore*, *HealthReactivate*).

### Reviewing your decisions {#revoir-ses-decisions}

- **Ignored · n** says who ignored, when, why and until when. **Re-enable** puts the alert back in the counters.
- An “Until further notice” rule that is 14 days old or more shows its age and **Review**. The alert then counts again, to see whether the rule is still justified.
- An accepted risk on Capacity on failure carries “applies to Capacity on failure”.
- An ignored Ceph alert stays visible on the [Ceph page](ceph.md#statut-et-alertes): “Alert ignored since …, by …”, with **See the rule**.

## Settings {#parametres}

These settings define the thresholds and the pace of the checks. They are in the Health group of the [Settings](parametres.md), and a change applies at the next check.

**Safe actions done on their own** (enabled by default) lets {app} rerun a replication, a PBS job or a cleanup by itself, because these actions are safe and reversible.

- They only start by themselves in Test. In Production, you start them from Health.
- Each one runs once per point and per **Safe actions window** (24 h), with a report (notification and log).
- A deletion is never done on its own.

| Setting | Default |
|---|---|
| Interval of automatic checks | 24 h |
| Time of the check (HH:MM, server time) | Empty (interval only) |
| Check at startup | Enabled |
| Checks kept in the history | 50 |
| “To handle first” points / chips per point | 3 / 3 |
| Report new critical points (email to the administrators, Teams) | Disabled |
| N+1 calculation basis | Host footprint |
| Storage filled: warning / critical | 85 / 95 % |
| A node's RAM / CPU | 80 / 90 % |
| A node's allocated RAM | 100 % |
| A node's non-reclaimable RAM | 2 GB |
| A node's I/O wait (1 h average) | 20 % |
| Node peaks (CPU, RAM, system disk) over the period | Enabled, 90 %, 24 h |
| RAM gap between nodes | 10 points |
| Maximum age of the last backup | 7 days |
| Account without 2FA inactive after | 90 days |
| A node's or the interface's certificate: warning / critical | 30 / 7 days |
| PBS soon full | 14 days |
| Failed tasks: period looked at | 24 h |
| Read timeout of a backup storage | 120 s |
| Late replication | 24 h |
| Proxmox subscription: warning | 30 days |
| Node swap | 20 % |
| A node's clock offset | 5 s |
| Node clock offset, Ceph threshold | 50 ms |
| SSD wear: warning / critical | 20 / 10 % |
| LVM-thin metadata: warning / critical | 75 / 90 % |
| Ceph raw capacity: warning / critical | 75 / 85 % |
| Ceph pool quota: warning | 80% |
| Items listed per point / lines of a Ceph alert | 50 / 5 |
| Reduced RAM: margin over the peak | 40% |
| Reduced RAM: days of measures required | 30 d |
| I/O cap: share of the average throughput | 70% |
| Entry node response timeout | 10 s |
| Ignore an alert: durations offered | 7 / 30 / 90 days |

## For other screens and automation {#pour-les-autres-ecrans-et-lautomatisation}

The API serves the last result to your screens and scripts. A restricted caller only sees their blocks.

- **Read**, without running again: `GET /api/health`, `/api/health/summary`, `/api/health/status` and `/api/health/history`.
- **Run again**: `POST /api/health/refresh` for everything, or `POST /api/health/{datacenter or PBS}/refresh` for one block.
- **Manage the decisions**: `GET` and `POST /api/health/decisions` (`key`, `reason`, `comment`, `days`, `scope`), then `DELETE /api/health/decisions/{id}`.

## What is checked {#ce-qui-est-verifie}

These tables list every check, by family, with its threshold and the action that fixes it. “Nothing” means that no point is shown. A point about the whole application appears only once, with the first block.

### Datacenters and nodes {#datacenters-et-noeuds}

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| Datacenter unreachable | No URL answers: “X unreachable since <time>”, from the first check that saw it. Health runs again as soon as the connection dot turns red, and as soon as the datacenter answers again. Earlier points stay, with “Data from <time>”, and their actions are on hold. | Critical | Datacenter page | **Power on** tests ping, port 8006 and the IPMI of each entry node. The diagnosis says which one is off, without pveproxy or frozen, and powers on the nodes that are off through the IPMI. |
| Entry node unreachable | A [fallback URL](premiers-pas.md#url-de-secours) silent for **10 s** while the datacenter answers. | Warning | Datacenter page | **Pause the URL** (the alert comes back if the node stays silent), or **Switch to the fallback URL** if the main one is dead |
| Single entry point | The cluster has several nodes, but no [fallback URL](premiers-pas.md#url-de-secours) and no pinned CA or fingerprint, which would let {app} go through another node. If the entry node restarts (maintenance), {app} loses access. | Info | Datacenter page | Add another node's URL as a fallback URL (the maintenance preview offers it too, URL already filled in) |
| Quorum lost | The cluster no longer has quorum. | Critical | Datacenter page | **Power the nodes on** (through the IPMI) |
| 2-node cluster without QDevice | Losing a node would lose quorum. | Warning | Datacenter page | **Add a QDevice** |
| QDevice unreachable | 2-node cluster whose QDevice does not answer; unreadable: “Checks not done”. | Warning | Datacenter page | **Restart the QDevice** (diagnosis) |
| Corosync: a single link | Cluster of at least **2** nodes with **1** single corosync link (`/cluster/config/nodes`). List unreadable (`Sys.Audit` right on `/`): nothing. | Warning | Datacenter page | **Add the link** |
| Corosync: link missing on a node | A node lacks a link the others declare (`ring1_addr`…): no fallback if its link goes down. | Warning | Node's Network tab | **Add the link** |
| Corosync: link down on a node | A declared link is `disconnected` towards an online node (read through the SSH key). The point gives the node and the link number. Script too old or no key: nothing. | Warning | Node's Network tab | **Restart corosync** (SSH key, armed), on the one node whose link is down |
| Node offline | Node missing or `offline`. | Critical | [Node page](datacenters.md) | **Power on** (through the IPMI). On according to the IPMI but silent, with no running VM visible: **Restart through the IPMI**. The node's VMs go down. |
| IPMI certificate changed | The IPMI presents another certificate than at first contact. The connection is refused before the password, and audited. | Critical | [Node page](datacenters.md) | **Accept the new certificate** (admin infra, arming) |
| Management card unreachable | Reading the power state through the saved card (iDRAC, iLO, IPMI) fails: changed password, cable, address. A card with a changed certificate has its own item. | Warning | [Node page](datacenters.md) | Hardware, then **Test**; **Explain** only: a silent card takes no order |
| A node's RAM | RAM used **≥ 80 %** (warning) or **≥ 95 %** (critical). A datacenter can have its own thresholds (its form). No VM is placed beyond the warning. | Warning, critical | [Node page](datacenters.md) | **Migrate the VM** that uses the most, otherwise the next one that has room. None has room: **Free the RAM** (Free host RAM tool, on this node). |
| A node's allocated RAM | Configured RAM of the running VMs **> 100 %** of the node's RAM (“promised RAM N %”). With a lower threshold set: “above the N % threshold”. The largest VMs are listed. | Warning | [Node page](datacenters.md) | Rebalance the RAM |
| A node's non-reclaimable RAM | The balloon of running QEMU VMs can give nothing back (disabled, no minimum memory, driver missing), and their **estimated reclaimable RAM** (allocated − (used + 512 MB)) exceeds **2 GB** per node. RAM is only given back gradually, when the host exceeds about 80 %. A VM without the driver carries the VirtIO drivers link. | Information | [Node page](datacenters.md) | Enable dynamic RAM |
| Balloon left inflated | “Free the RAM” inflated a VM's balloon without giving it back (API restarted, or arming lost during the give-back). A VM stopped, deleted or renamed since is forgotten. | Warning | [Free the RAM](outils.md) | **Give the balloons back** gives each VM its assigned RAM back, with arming. You need the right to run the tools. |
| A node's CPU | CPU **≥ 90 %**. | Warning | [Node page](datacenters.md) | **Migrate the VM** |
| A node's I/O wait | Average I/O wait of the last hour **≥ 20 %** (`rrddata` “hour” history). Unreadable: “Checks not done”. | Warning | [Node page](datacenters.md) | **Migrate the VM** that reads and writes the most. On shared storage, migrating does not relieve the disk: diagnosis only. The same applies if no VM is at fault, because the cause is then on the host. |
| Node swap | Swap used at **20 % or more** at the last point of the `rrddata` “hour” history. | Warning | [Node page](datacenters.md) | **Rebalance the RAM** |
| A node's peak over the period | CPU, RAM or system disk **≥ 90 %** at least once over **24 h**, even if it came back down. | Warning | [Node page](datacenters.md) | **Migrate the VM**. No VM has room elsewhere: **Free the RAM** for RAM, **Migrate the VM** greyed with the reason for CPU. System disk: **Free the system disk** shrinks the journal and removes the apt cache and unused packages (SSH key, armed). |
| No room left for a new kernel | Less than **150 MB** free on /boot or on an EFI partition tracked by proxmox-boot-tool, or less than the size of a kernel + 20 %. Critical below half of that room. Read every hour through the maintenance SSH key. | Warning, critical | [Node page](datacenters.md) | **Purge old kernels** (armed) keeps the running kernel, the newest, the pinned one and those an installed package requires. The packages of old series go with their kernels. If apt wants to touch another package, nothing is purged. |
| Kernels installed | More than **3** kernels installed on a node. | Information | [Node page](datacenters.md) | **Purge old kernels** |
| ZFS ARC too large | A node's ZFS cache (ARC) and its allowed maximum (`c_max`) exceed **25 %** of its RAM, and this maximum is larger than the proposed one. The proposal is the larger of **2 GB + 1 GB per TB** of ZFS pool (Proxmox floor) and **10 %** of the RAM (**16 GB** at most). It stays under the threshold, unless the floor is higher. Read every hour through the maintenance SSH key. No zfs module, unreadable pool sizes or script too old: nothing. | Warning | [Node page](datacenters.md) | **Reduce the ZFS ARC** (armed) sets the maximum right away, then the ARC goes down gradually. The value can be changed, in whole GB, between the floor and the current maximum, which it never raises. If ZFS ignores it, nothing is kept. Otherwise, it is kept in `/etc/modprobe.d/zfs.conf` (previous copy in `.wilco-bak`), and a `zfs_arc_max` in another file is commented out. With the root on ZFS, the initramfs is rebuilt: refused while apt, dpkg or another initramfs runs, blocked if /boot or an EFI partition has no room left for a kernel (purge first). |
| Node statistics unreadable | An online node has **neither** CPU **nor** RAM, because the token lacks `Sys.Audit` on `/nodes/<node>`. N+1 is not calculated while this point is there. | Warning | [Check rights](premiers-pas.md#verifier-les-droits) | **Check rights** (datacenter card) shows each masked node. |
| Missing SDN.Audit right | The token lacks `SDN.Audit` on `/sdn/zones`: Proxmox returns empty zones and VNets, without an error. Warning if SDN is seen on the first online node, information otherwise. Rights unreadable: nothing. | Warning / Information | Datacenter's SDN tab | Check the rights |
| SDN changes not applied | SDN zones, VNets or subnets saved but not applied for more than **24 h** (setting “SDN: unapplied changes reported after”). A restart of {app} starts the delay again. Unreadable: nothing. | Warning | Datacenter's SDN tab | **Apply the SDN** opens the SDN tab and its Apply window. |
| Restart required | Installed kernel newer than the running one. | Warning | Node's Updates tab | **Maintenance** opens this node's wizard, “Reboot” chosen in advance: evacuate, reboot, return, reintegrate. With updates pending, it offers “Update, then reboot”. |
| Updates pending | At least **10 packages** are waiting on a node (the “Updates: many packages” setting in [Settings](parametres.md)), or a Proxmox package (`pve-manager`, `proxmox-ve`) or a kernel is waiting. Offline node or unreadable list: nothing. | Warning | Node's Updates tab | **Update the node** opens the maintenance wizard, “Update” chosen in advance. |
| Service failed | On an online node, a service has failed, or is stopped while enabled at boot. There is one point per service, the node as a chip. A disabled service, or corosync on a standalone node, is not reported. The point is read again in the following minutes: a service that was still starting with its node clears by itself. | Critical for a Proxmox service (pveproxy, pve-cluster, corosync…); warning for the others | Node's Services tab | **Restart the service** (armed) |
| A node's certificate | Expires in **less than 30 days**; less than 7 or expired: critical. | Warning / Critical | Node page | With ACME set up on the node: **Renew with ACME** (armed), no command to type. Otherwise, import the certificate from Administration › Certificates. |
| A node's default certificate | The node serves its default certificate (`pve-ssl.pem`, nothing imported, no ACME): browsers show a warning. One item per node. | Info | [Certificates](securite.md#certificats) (Administration) | Import a certificate or enable ACME, from the Certificates page |
| Interface on a self-signed certificate | {app}'s HTTPS certificate is signed by no authority: browsers show a warning. Nothing behind a reverse proxy that handles HTTPS. | Warning | [Certificates](securite.md#certificats) (Administration) | **Import a certificate** or **Enable ACME**, from the Certificates page |
| Public address not set | Mail, Teams or Odoo is set, but neither the application address (Settings › Security) nor `PUBLIC_URL`. Mails, cards and tickets go out without a link or an **Open** button. | Warning | Settings › Security | **Set the address** opens its window |
| Interface certificate | The certificate {app} serves expires in **less than 30 days** (same threshold as nodes); less than 7 or expired: critical. | Warning / Critical | [Certificates](securite.md#certificats) (Administration) | Import a certificate or enable ACME, from the Certificates page |
| Traefik API open | The Traefik API of a declared reverse proxy answers **without an account** to the whole network, dashboard included. One point per proxy, read as on the Reverse proxy page (kept 5 min). | Warning | [Reverse proxy](reverse-proxy.md#api-ouverte) | Remove `api.insecure`, or protect the API with an account then declare it in Integrations. |
| Mail: test mailbox | The SMTP server set is a test mailbox (Mailpit, MailHog): mails stay there, nothing is sent. The point says which one and gives its address. | Information | Integrations › Mail | **Set up the mail** (Mail wizard; integrations right) |
| Linked Entra ID group members not read | The `GroupMember.Read.All` permission is missing, and no member of the linked Entra groups is read. A person added to a group gets their rights only at their next sign-in, a person removed keeps them until then. | Warning | Application permissions in Entra ID | **Grant in Entra ID** |
| Entra application shared with another installation | The Azure application of “Connect to Entra ID” holds the return addresses of another {app} address. A **Restart** on one side can cut the sign-in of the other. | Warning | Integrations › Identities, Entra ID sign-in | **Set up**: opens the window at the **Installation label** field ([Integrations](integrations.md#identites)) |
| Client portal secret | The client directory application's secret expires in less than **30 days** (setting `securite.portail.annuaire.alerte-jours`); expired: clients can no longer sign in. | Warning, critical once expired | Settings › Security › Client portal | **Renew the secret** there (the old one stays valid 24 h) |

### Nodes and security {#hotes}

These checks compare the nodes of a datacenter, which is mostly useful when a **new node** arrives. The API reads each online node, read-only. A refused read (`Sys.Audit` right on `/nodes/<node>`) goes to “Not done”.

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| Different versions | A Proxmox package is older than on another node. A package missing from a node (Ceph) does not count, and kernels are left to “Restart required”. | Warning | Node's Updates tab | **Update the node** |
| No active Proxmox repository | Neither enterprise, nor no-subscription, nor test (`apt/repositories`, “standard-repos”): no more updates. | Warning | Node's Updates tab | **Switch to the no-subscription repository** |
| Test repository active | Proxmox or Ceph `test` repository active. | Warning | Node's Updates tab | **Switch to the no-subscription repository** |
| Enterprise repository without subscription | Enterprise repository (Proxmox or Ceph) active without an active subscription: `apt update` fails. Subscription unreadable: nothing. | Warning | Node's Updates tab | **Switch to the no-subscription repository** |
| Different repositories | The nodes do not follow the same repositories. | Information | Datacenter page | **Switch to the no-subscription repository** |
| Subscription expiring | The subscription expires in **less than 30 days**. The point is critical once the due date is past, unless the host left the enterprise repository: the date is then ignored. No subscription or unreadable: nothing. | Warning, then critical | Node's Updates tab | **Explain** only: the subscription key comes from the Proxmox account |
| Clock offset | The node's clock is **more than 5 s** off {app}'s (to the second), or **more than 50 ms** off its time source (read through the SSH key). Ceph complains from 50 ms, and a “not yet valid” certificate often comes from a clock running late. | Warning | Node's Services tab | Update the time |
| Different time zones | The nodes do not share the same time zone: scheduled backups start at local time. | Information | Datacenter page | **Align the time zones** offers the majority time zone, or one chosen by default on a tie. You can change it in the list before confirming. |
| No DNS server | Neither `dns1`, nor `dns2`, nor `dns3` (`/nodes/<node>/dns`). | Warning | Node's Network tab | Update the DNS |
| Different DNS | Servers or search domain differ from one node to another. | Information | Datacenter page | Update the DNS |
| Bridge MTU differs | The same bridge (`vmbr1`) does not have the same MTU on all nodes (no value: 1500). | Warning | Datacenter page | **Align the MTU** |
| Port smaller than its bridge | A port (NIC, bond, VLAN) of a bridge has a smaller MTU than the bridge: jumbo frames get lost there. | Warning | Node's Network tab | **Raise the port MTU** |
| Network with different names | A bridge, a bond, a VLAN or a NIC carrying them does not have the same name on all nodes, or not the same ports as most. A free NIC is not compared. The title says whether the gap comes from bridges, cards or both. | Warning | Node's Network tab | **Align names** ([bridges](reseau.md#aligner-les-noms), [cards](reseau.md#epingler-les-cartes)) |
| Old SSH key script | A node's [SSH key](integrations.md#cle-ssh-de-maintenance) script is older than {app}'s, at the version read at the last contact. The title names the blocked features. No key: nothing. One point per datacenter, shown in its points to see. | Warning | **Update**: [script window](datacenters.md#script-de-la-cle-ssh), the nodes behind checked | Update |
| Accounts without 2FA | Active Proxmox account without a second factor (TOTP, WebAuthn, Yubico; recovery codes alone do not count) nor 2FA enforced by its realm. Disabled or expired accounts, OpenID realms and {app}'s token account are left out. Without `Sys.Audit` or `User.Modify` on `/access/groups`: “Not done”. **Security** family. | Warning | Datacenter page | **Disable the accounts** targets those with no token and no login for 90 days (read with `Sys.Syslog`), never root@pam nor {app}'s token account. If root@pam has no 2FA, **Set up root 2FA** comes first, through the SSH key: the 6-digit code is checked before any write, then 10 recovery codes are shown only once. Refused if root already has 2FA; recovery codes already present stay valid. **Disable the inactive accounts instead** skips this step. All of it needs admin infra and arming. Root@pam alone in the point: **Why** only (**Explain** without the AI). |
| VMs moved to another pool | A VM was moved to another pool in Proxmox, and people or keys no longer see it through their object group. The point covers the **last 7 days** (setting “Moved VMs: alert kept”, `securite.droits.perimetre-jours`), 50 VMs at most. **Security** family. | Warning | Audit log | No button: the log says who. Give the access back in [Permissions](droits.md). |

**New node** ([Add a node](datacenters.md#ajouter-un-noeud), Checks step): the same rules apply to the new node alone. It is read through the SSH key before it joins the cluster, then compared with the others. **Fix** says what changes, then does it. “Later” means that the point is handled at the Network or Cluster step.

| Point | Good when | Fix |
|---|---|---|
| Versions aligned | No Proxmox package older than on another node (kernels aside). | Package upgrade (operation). |
| Repositories | The same standard repositories as most nodes. Enterprise without a subscription: later. | The cluster's repositories enabled, the others disabled. |
| Clock | NTP synchronised (chrony), offset of **5 s** at most (clock offset setting), same time zone. | NTP servers of the model node (otherwise `hotes.nouveau.ntp`), time zone, time set right. |
| DNS | Same servers and search domain as most nodes. | DNS of the model node, otherwise those of the setting “New node: default DNS” (`hotes.nouveau.dns`). |
| Network cards | Each card that carries a bridge or a bond elsewhere exists under that name. | Cards renamed (MAC address), then restart. |
| MTU | Each jumbo-frame bridge of the others exists with that MTU. | Later: Network step. |
| Corosync | Each address of the others' links answers ping (highest latency shown). | Later: Network step. |
| PBS | Each PBS of the cluster's storages answers (port 8007). | Later: check the network. |
| Root 2FA | root@pam has a second factor. | Later: Cluster step. |

### Storage, HA and VMs {#stockage-ha-et-vm}

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| Storage filled | **≥ 85 %**, critical at **≥ 95 %**; a shared storage counted once. | Warning / Critical | Datacenter page | **Free up** (armed) lists the old backups by VM and ticks the oldest ones, just enough to get back under the threshold. The latest backup of a VM and the protected ones are always kept. The action is refused if a ticked backup has changed meanwhile, or if another datacenter writes, or may write, on this storage. Nothing to free (VM disks): Move disks tool. |
| PBS storage unreachable | `pbs` storage inactive on an online node (server, datastore or fingerprint); a disabled storage is not counted. Its nodes listed. | Warning | Node's Storage tab | {app} tests the PBS: ping, port 8007 and fingerprint. Fingerprint changed: **Update the fingerprint** shows the old and the new one (armed). Recognised certificate (Let's Encrypt or similar): **Remove the fingerprint (recognised certificate)**, because it would break at every renewal. Silent PBS or same fingerprint: diagnosis only. |
| Inactive shared storage | A storage marked shared (CIFS, NFS…) is inactive on an online node. A disabled storage is not counted. Its nodes are listed. | Warning | The node's Storage tab | **Diagnose** tests ping and the port of this storage's server, then says the cause in one line. It is read-only. |
| HA resource in error | `error`, `fence` or `recovery`. | Critical | VM's HA tab | **Repair the HA service** removes the resource then adds it back with the same options, without stopping the VM. A stopped VM that is requested as started starts. Refused if adding it back would stop the VM or if the Proxmox version is unreadable. If adding it back fails, the `ha-manager add` command to run is given. During a maintenance, you choose **Take the VM out of HA and migrate it** or **Shut it down**. Node offline: **Power on** (through the IPMI). |
| VM taken out of HA, not put back | The VM was taken out of HA for a repair or a maintenance and was not put back: API stopped, arming expired or Proxmox refusal. Put-backs in progress excluded. | Critical | VM's HA tab | **Put back under HA** (armed) uses the same options, and says beforehand whether the VM starts and whether failback is on. Refused if it would stop the VM. After an API restart, the put-back is redone by itself. |
| Temporary storage left on this cluster | A restore through a [temporary storage](pbs.md#sauvegarde-en-clair) was cut: the `wilco-tmp-<no.>` storage is still declared, with its PBS token. A storage that a restore still uses does not count. | Warning | Datacenter's Storages tab | **Remove** (armed) reads again, then removes this storage alone. No backup is touched. Outside production, {app} also removes it by itself. |
| VM turned off by {app}, not started again | An operation (restore, conversion, disk move, cloud-init drive, restart, schedule, relocation, deletion, rollback to a snapshot, backup in stop mode) stopped the VM and did not start it again: API restarted in the middle, or start refused. A VM running again, or an operation still running, does not count. | Warning | VM page | **Start** shows since when it is off and during which operation, then starts it (armed). After an unfinished rollback to a snapshot, it warns that the disks may be from two different dates. Never done on its own. |
| HA placement of the VMs | The cluster has at least 2 nodes and one VM under HA, and its placement (`crs: ha`) is “basic” or absent. “static” and “dynamic” are not flagged. | Information | Datacenter › Options › HA | **Set to static** writes `crs: ha=static` (armed). Nothing is moved. |
| VM locked | A Proxmox lock remains without a running task, after an interrupted operation. The original kept after a relocation (“migrate”) and a hibernated VM (“suspended”) do not count. | Warning | VM page | **Unlock the VM** |
| VMs on an old QEMU | Running VM whose QEMU is older than the one installed on its node. Warning when more than half of the running VMs are concerned. Read again every **60 min** at most (setting “VMs on an old QEMU: re-read”). | Information | Relaunch VMs by live migration tool | **Relaunch by migration** |
| Old snapshot | The oldest snapshot of a VM or container (templates excluded) is at least **14 days** old (setting “Old snapshot reported after”). One line per VM, which opens its Snapshots tab. Unreadable VM: nothing. | Warning | VM's Snapshots tab | **Delete the snapshots** (armed) deletes the oldest one of each VM shown. |
| Disk left out of backups | A VM has a disk marked `backup=0`, or a container a volume mount point without `backup=1` (templates and `nobackup` tag excluded). One line per VM, with its disks. Unreadable configuration: nothing. | Information | VM page | **Explain** only: only a person knows whether the exclusion is on purpose |
| API token expiring | The datacenter's token expires in less than **14 days** (setting “API token: reported before it expires from”). Critical once expired. Without the `User.Modify` right, the date stays unknown, with no point. No expiry: nothing. | Warning | Datacenter page | **Explain** only: the new token is created in Proxmox |
| Logs alert | A pattern alert ([Logs](journaux.md)) fired in the **last 24 hours**. The point takes its severity (Info, Warning, Critical). The nodes are read again every **300 s** (setting “Logs: pattern alerts reread”). | Alert severity | **See the lines** | |
| Same name | **2 VMs or more** of the datacenter have the same name, case ignored. With templates and fewer than 2 VMs, it is a simple remark. | Warning (remark) | Each VM's page | **Rename the VM** offers a free name by default (its own followed by -2, -3…). |
| Failed tasks | Tasks in error over **24 h** (50 listed at most), in Proxmox or in the task archive. Each chip shows the short cause and the date. | Warning | The task's log (several: Tasks page) | **Run again** redoes a VM's backup, start or replication (right of that action). Failed migration: **Rerun the migration**. Otherwise **Explain**: the cause is in each task's log. |
| VM without a backup | **Running** VM without a backup **less than 7 days** old (read limited to **120 s**). Left out: templates, lab, `nobackup` tag, PBS VM (same name as a declared PBS server) and prefixes set in Settings › Coverage: prefixes left out. | Warning | Backups tab | **Back up now** opens the VM's Back up window, or the inventory with these VMs ticked. **Add to a backup job** is next to it, or under “⋯”. |
| Late backup | Last backup **more than 48 h** old, without exceeding 7 days. Same exclusions. | Warning | Backups tab | **Back up now** handles the late VMs, on their job's storage. A VM that is locked, or whose last failure is “full”, is left out. |
| VM to check | The only backup is on a shared storage read by several datacenters (same NAS, same PBS), with no note proving its VM: it is “to check” in [Reports › Backups](rapports.md). The VM is never counted as backed up. | Warning | Backups tab | **Back up now** (the note of the new copy proves its VM) |
| Scheduled backup disabled | One of the datacenter's scheduled backups is disabled. | Warning | Backups tab | **Re-enable the job** |
| Fleecing: storage missing from a node | An active scheduled backup uses fleecing, but one of its nodes does not have the fleecing storage, or has it inactive. It is typically a node added afterwards. One alert per backup. | Warning | Backups tab | **Change the fleecing storage** (a disk storage present on all its nodes, local first) |

### Disks and replication {#disques-et-replication}

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| ZFS pool degraded | `DEGRADED`; any other state than `ONLINE`: critical. | Warning / Critical | Datacenter page | `ONLINE` pool with past errors: **Clear the errors and check** (SSH key, armed). Degraded pool: diagnosis only, choosing the new disk is to come. |
| Disk failing SMART | SMART result other than `PASSED`, `OK` or `UNKNOWN` (no SMART: virtual disk, RAID controller). | Critical | Datacenter page | **Prepare the replacement**. OSD disk: **Take the OSD out** copies its data, and this is refused if redundancy does not allow it. Outside an OSD: **Run a long test** (armed), whose result is read at the next check. |
| Worn disk | Remaining life **≤ 20 %**; **≤ 10 %**: critical. | Warning / Critical | Datacenter page | **Prepare the replacement**: like a disk failing SMART |
| LVM-thin metadata | **≥ 75 %**, critical at **≥ 90 %** (when full, they freeze the pool). | Warning / Critical | Datacenter page | **Grow the metadata** takes the group's free space, 16 GB at most (SSH key, armed). Full group: free some space first. |
| Replication failed | Active job failed or in error. | Warning | VM page | **Run replication now** (done on its own in Test). Extra `__replicate_` snapshot: **Delete the replication snapshot** (armed) only removes the failed job's one, then restarts the job. Full target, or job being removed: left out. |
| Late replication | No successful sync for **24 h**, except a job being removed. | Warning | VM page | **Run replication now** (done on its own in Test) |

### Capacity {#capacite}

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| Loss of a node not absorbed | The **used** RAM of a node's relocatable VMs does not fit on the **others**, filled up to the warning threshold of their RAM (**80 %**). The VMs are placed one by one, the largest first. | Warning | [Capacity report](rapports.md#capacite-et-n1) | Rebalance the RAM |
| N+1 on configured RAM | Fits on used RAM, not on configured RAM. | Information | [Capacity report](rapports.md#capacite-et-n1) | **Capacity report**: this is information, there is no action to take. |
| VMs that cannot be relocated | Local disk not replicated, or node device. | Information | Capacity report | **Move the disks** (tool, the point's VMs already ticked), or **Replicate to another node** (ZFS disks) |
| RAM gap between nodes | More than **10 points**: [rebalancing](rapports.md#reequilibrage) offered. | Information | Capacity report | Rebalance the RAM |

### Ceph

These checks cover each datacenter where Proxmox manages Ceph. All points lead to the [Ceph page](ceph.md).

- If Ceph is unreadable, or only a part of it (pools, OSD tree, flags, CRUSH map), a “Checks not done” line says so. Its points are then not checked, and nothing silently turns green.
- A stopped OSD (“OSD out of service”, `OSD_DOWN`) or a monitor out of quorum (`MON_DOWN`) gives its cause in plain words: quorum not there yet, systemd block, missing disk, key refused or other. The button is the one of the Ceph page, **Unblock and restart** or **Restart the monitor** ([details](ceph.md#osd)).

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| Ceph alert | Each check of `ceph health detail` (5 lines at most), excluding muted ones. | `HEALTH_WARN`: warning; `HEALTH_ERR`: critical | [Ceph page](ceph.md) | Past crash: **Clean up the events**. BlueStore slowness: **Reboot the OSD**, then take it out if it is still slow. Stopped monitor: **Restart the monitor**. Monitor disk nearly full: **Free the monitor disk**. OSD nearly full: **Add OSDs**. Otherwise: **Set up**. |
| OSD out of service | An OSD `down`, destroyed or `out`. | Critical | [Ceph page](ceph.md) | Depending on the cause read: **Restart the OSD** (blocked service), **Reboot the OSD** (noout set then removed), **Bring the OSD back** (running but out) or **Take the OSD out** (missing disk). Taking it out copies the data, then says “you can pull the disk”. This is refused if pool redundancy does not allow it, and nothing is ever destroyed. |
| Slow OSD | The median latency of an OSD (apply or commit) reaches “Latency of a slow OSD” ([Settings](parametres.md#interface) › Interface, **50 ms** by default). It covers the last 3 sampling intervals (30 min by default). It is what turns the OSD red on the Ceph page (“23 / 23 ms (median 55 ms)”). Absent when Ceph itself reports slow operations. | Warning | [Ceph page](ceph.md) | **Reboot the OSD** (noout set then removed). If it is still slow: **Take the OSD out**. |
| Raw capacity | **≥ 75 %**: warning; **≥ 85 %** (`nearfull`): critical. `full` (95 %) blocks writes. | Warning / Critical | [Ceph page](ceph.md) | **Add OSDs** on the free disks of the Ceph nodes. Without a free disk, free some space from the Ceph page. |
| Pool not spread across sites | With at least 2 Ceph sites, the rule of a replicated pool can keep all its copies in a single site. This is the case if it takes only one site, if it splits the copies below the site level and a site holds at least 2 of these elements, or if a single element gets all the copies. The detail says why (“site dc1 holds 2 rooms (a, b)”). Unreadable map or rule: nothing. | Warning | [Ceph page](ceph.md#sites) | **Spread the pools across sites** handles every pool concerned, and shows the volume to move. The rule is reused, or created (`wilco_sites_…`). By default, one pool at a time: the next one starts once Ceph has moved then is clean, or has moved nothing after `ceph.sites.prise-regle`, and everything stops on HEALTH_ERR or inactive PGs. You can also do them all at once. Refused if Ceph is not healthy or if a site lacks disks. |
| Pool quota | Pool data at **80%** of its size quota (setting “Ceph pool quota: warning”). Critical when the quota is reached: writes to the pool are refused. Read through the SSH key: without it, nothing is checked. | Warning / Critical | [Ceph page](ceph.md#pools-gestes) | **Raise the quota** (armed) brings current usage back to 60% of the quota, rounded up to the next GiB. |
| Ceph waits before rebuilding (`noout`) | `noout` is set, which is normal during maintenance. The point says when, and by which node's maintenance (“noout set on … by the maintenance of X”). Remove it afterwards (`ceph osd unset noout`). | Information | [Ceph page](ceph.md) | End the Ceph maintenance |
| noout set for a long time | `noout` has been set for more than **12 h** (setting “Maximum noout duration”, `sante.seuils.ceph-noout-heures`): Ceph does not rebuild a failed disk. The point says since when and, if known, by which node's maintenance. | Warning | [Ceph page](ceph.md) | **Remove noout** (armed) |
| Destroying pools still allowed | Ceph keeps `mon_allow_pool_delete` while no Ceph operation runs: a restart cut a destruction, and closing it needed production to be armed. Read in Ceph's configuration, so also seen when someone allowed it by hand. | Critical | [Ceph page](ceph.md) | **Forbid again** (armed, through the SSH key) |
| Other flags | `norebalance`, `norecover`, `nobackfill`, `noscrub`, `pause`… | Warning | [Ceph page](ceph.md) | End the Ceph maintenance |
| Disks without encryption | OSD encrypted neither by Ceph (dm-crypt) nor by its disk (SED enabled). Each line says whether the disk can encrypt (“SED possible (Opal 2.0), faster”). A SED that was not read stays “unknown”, never counted “without encryption”; if none is read, the point becomes “Encryption of N OSDs not read”. Read through the SSH key, kept **60 min**. Setting “Disks without encryption” (`sante.chiffrement.actif`, enabled). | Information | **See the disks** (Ceph page) | Recreate the OSD with **Ceph (dm-crypt)**, or **Hardware (SED)** if its disk already encrypts |
| Ceph network not encrypted between sites | Ceph is spread over two sites or more, and `ms_cluster_mode` is not “secure” alone. The network is in clear, or in “secure crc”: encryption is then preferred, not enforced, and the point stays. Setting “Ceph network not encrypted between sites” (`sante.chiffrement-reseau.actif`, enabled). | Information | **Encrypt the network** (Ceph page) | Run the given commands on a node, then restart the daemons one by one. |
| Degraded status without details | `HEALTH_WARN` or `HEALTH_ERR` without a readable check. | Warning / Critical | [Ceph page](ceph.md) | **Set up**: gesture of the stopped OSD, else of the slow OSD |

### Proxmox Backup Server

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| PBS server unreachable | The PBS API does not answer (“unreachable since <time>”). The point gives the likely cause: name not found, port 8007, fingerprint, timeout or token. Earlier points are kept. | Critical | PBS page | **Power on** through the PBS management card, to set up once in the window (type, address, account, password). **Restart the service** through the maintenance SSH key; running jobs resume at their next schedule. Without a card: **Explain** only. |
| Entry node unreachable | A fallback URL silent for **10 s**. | Warning | PBS page | **Set up** |
| Datastore filled | **≥ 85 %**, critical at **≥ 95 %**, with the estimated saturation. | Warning / Critical | PBS page | **Prune the datastore** (PBS page: prune, then GC) |
| PBS soon full | Saturation estimated by PBS (“full on …”) in **less than 14 days**, datastore not yet filled to the threshold. | Warning | PBS page | **Prune the datastore** (PBS page: prune, then GC) |
| Garbage collection failed | Last GC in error, or “ran with warnings” (`WARNINGS: n`, orange, not a failure). | Warning | PBS page | **Clean up the datastore** (done on its own in Test). Full datastore: prune first. |
| Job failed | Last verify, prune or sync in error, or “ran with warnings” (`WARNINGS: n`). | Warning | PBS page | **Run the job again** (done on its own in Test, except a prune or a sync that removes vanished backups). Full datastore: prune first. |
| PBS token rights | `Datastore.Audit` or `Sys.Audit` missing (`/system/status`, `/system/tasks`). | Warning | PBS page | Check the rights |
| PBS default certificate | The PBS serves its default certificate (subject = issuer; `/nodes/localhost/certificates/info`). Token without `Sys.Audit`: “Not done” (missing right), not an error. | Info | [Certificates](securite.md#certificats) | Import a certificate |
| Groups with an inconsistent owner | Owner other than the storage's user (50 listed). | Critical if a vzdump failure within **72 h** confirms it, warning otherwise | Datastore content | **Take the backups back** gives the groups back to the storage's account. |
| Abnormally small backup | Latest backup of a group at least **50%** smaller than the previous one (empty disk, broken VM, encryption); "Abnormal size" badge in the datastore content (50 listed). | Warning | Datastore content | **Explain** only: only a person knows whether the drop is intended |

### Optimisations

These points suggest a better setting, without anything being broken. They are read through the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance), on the nodes where it has been tried.

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| CPU profile | Governor different from the wanted one (*Tools › Host CPU profile*, otherwise **performance**). Node without cpufreq: ignored. The line says why: SSH key script behind, no boot service, service of another profile, or the right service but not applied (node rebooted, or set by hand). | Information | Tool *Host CPU profile* | Update the CPU profile |
| vhost memory regions | On a node that runs VMs, `max_mem_regions` is below the need (RAM/2 + 4 per VM + 2 per CT + 50, + 30%). The advised value is this need rounded up to 64, 128, 256, 512, 1024 or 2048. vhost module not loaded: no point. | Information | Node page | No action: the command is given in “Explain”, nothing is applied. |

### Connectors, portal and audit {#wilco-lui-meme}

These are the alerts of the [{app} status](etat-wilco.md) page. They are checked once for the whole application, with the first block.

| Point | Rule | Severity | Leads to | Solution |
|---|---|---|---|---|
| Production without isolation | A Production datacenter is served by the connector of the core's stack (same VM). | Warning | {app} status | [Move the connector out](etat-wilco.md#prod-sans-isolement) into its own VM |
| Silent connector | A connector's tunnel is down for more than **2 min** (adjustable), or was never opened. | Warning | {app} status | No button. Check by hand the VM, port 7424 and the connector's certificate. |
| Silent portal | No exchange with the portal has succeeded for more than **5 min** (adjustable), or since the core started. The portal keeps its last view, which ages. | Warning | {app} status | No button. Check by hand the portal VM, the link and the certificate. |
| Proxmox accounts of portal clients | The datacenter has active clients and at least one action allowed to the portal, but its Proxmox identities are off (every client action is refused), or the `wilco-client-<code>@wilco` account of named clients is not ready. Nothing before the first pass. | Warning | Datacenter page | No button: turn on [Proxmox identities](architecture.md#identites-proxmox) or run the pass again. |
| Link certificate | A connector or portal certificate expires in **14 days** or less (adjustable); expired: critical. | Warning, critical if expired | {app} status | [Renew the certificate](etat-wilco.md#certificats-des-liens) |
| Schedules stopped by a departure | A person no longer has a Proxmox identity (account gone): their schedules no longer run. One item per former author, with their count. | Warning | Tools › Scheduled actions | No button here: **Resume** each schedule in [Scheduled actions](outils.md#planificateur-dactions). Whoever resumes it becomes its author. |
| Audit chain broken | An audit log line was modified, deleted or inserted. Lines without a fingerprint (rollback to a version without an audit chain) also count, until an admin requests the resume (`POST api/audit/chaine/reprise`). Read again at most every **10 min**. | Critical | Audit log | Open the log at the line shown |
| Audit key changed | Earlier lines can no longer be verified with the current key. The key was lost or replaced in the vault, or lines were edited: the check cannot tell them apart. {app} starts anyway. Read again at most every **10 min**. | Critical | {app} status | See the breaks listed on the {app} status page. |
| Audit line not written | The database refused a line of the audit log since startup: an action left no trace. | Critical | {app} status | [See the technical log](etat-wilco.md#ligne-d-audit-non-ecrite), then request the resume (`POST api/audit/chaine/reprise`) |
| Vault rescue code | No vault rescue code has been created. If the vault (connector volume) is lost, its secrets and the audit key are lost too. | Warning | {app} status | **Create a rescue code** on the {app} status page, then keep it outside {app}, held by two people. |
| Automatic tasks not allowed | A datacenter or a PBS has just been added: {app} does nothing there by itself, no node backup at night, no accounts for people, no safe fixes. It is a choice, not a failure. | Information | Datacenters and PBS | **Allow the automatic tasks** on its card, once. |
| Wall screen link of an inactive account | An active link was created by an Entra ID or configuration account (rights held from the token) that has done nothing in {app} for **30 days** (setting: `interface.murs.lien-createur-jours`). | Warning | Wall page | No button: revoke the link on the wall page. |
| Application package withdrawn | A package's SHA-256 checksum has changed since the first check. It is no longer offered nor installed. | Warning | Settings › Clients | No button: "Check" on the package. |
| Report history not written | The last run of a report could not be written to the database ([history](rapports.md#historique)). The point disappears at the next successful write. | Warning | Reports | No button: check the {app} database |
| Portal view too big | A client's view does not fit in a message to the portal (**3072 KB**, adjustable). The curves then the older backups are removed (warning). Still too big, or directory too big: the client no longer gets its view (critical). | Warning, critical if left out | {app} State | Reduce the backups shown or raise the size of a message to the portal |

## Handling a point {#traiter-un-point}

This table gives a lead for each point: the button to use, or the command to run yourself when there is none.

| Point | Lead |
|---|---|
| A node's RAM, RAM gap | [Rebalance RAM](outils.md#reequilibrer-la-ram). |
| Node statistics unreadable | `pveum acl delete /nodes --users <user> --roles <role>`, role completed on `/`, then `pveum user token permissions <user> <token> --path /nodes/<node>`. |
| Missing SDN.Audit right | `pveum role modify <role> --append 1 --privs SDN.Audit`, then `pveum user token permissions <user> <token> --path /sdn/zones`. |
| Loss of a node not absorbed | Rebalance, stop VMs, shrink a large VM, or add RAM / a node. |
| VMs that cannot be relocated | Disk to a shared storage ([tool](outils.md#deplacer-les-disques-dun-stockage), opened with the point's VMs already ticked), or ZFS replication. |
| Quorum lost | **Power the nodes on** powers on, through the IPMI, each node the cluster sees as off (armed), except a node in maintenance. If they are all on, a node is cut off: **Restart corosync** on each node, one at a time (SSH key, armed). Never run `pvecm expected 1`. With HA, a node that comes back alone may fence itself. If the quorum is back in the meantime, nothing is restarted. Each corosync must be back before the next one; otherwise everything stops there, the node named. |
| QDevice unreachable | **Restart the QDevice** first tests port 5403 of the qnetd. If it answers, the QDevice is restarted on each node, one at a time (SSH key, armed). Otherwise, run `systemctl restart corosync-qnetd` on the third host. |
| Bridge MTU, smaller port | **Align the MTU** takes that of most nodes (on a tie, the largest), and **Raise the port MTU** that of the bridge (SSH key). Smaller NICs, bonds and VLANs are raised first; a smaller OVS port is refused, like an interface whose IPv6 address is automatic. One node at a time: the old configuration comes back on its own after the *New host* delay, unless the node answers with the right MTU. A switch that refuses the MTU cuts the node until the rollback. |
| 2-node cluster without QDevice | **Add a QDevice** (armed) installs qnetd on a PBS outside the cluster, joined by the SSH key, and corosync-qdevice on each node. The nodes' root keys are allowed only while it connects, then removed. A PBS that is a VM of this cluster is refused: it would stop with its node. A PBS takes one connection at a time. A failure is rolled back, and what could not be is named. Without such a PBS, by hand: `pvecm qdevice setup <qnetd-ip>`. Until then, [Put VMs under HA](outils.md#mettre-les-vm-sous-ha) is refused. |
| Corosync: a single link | **Add the link** creates link 1 on a network present on every node, outside link 0, which is never touched. Each node's address is suggested and can be corrected: inside that network, unique and different from the link 0 one. Each address is tested from the other nodes, which must all be online and quorate. The old `corosync.conf` is kept in `/root/wilco-corosync.conf.<date>`, and put back without quorum or the new version after 60 s. By hand: `ring1_addr` of each node in `/etc/pve/corosync.conf` (`config_version` + 1). |
| Corosync: link missing on a node | **Add the link** takes its address on the network of the others' link, with the same checks. By hand: its `ring1_addr` in `/etc/pve/corosync.conf` (`config_version` + 1). |
| Different versions | For several lagging nodes, make one **The whole cluster** pass of the [maintenance](outils.md#maintenance-dun-noeud), one node at a time. For a single one, do its own update. |
| Repositories | Updates tab › repositories: a single Proxmox repository, the same on all nodes. |
| Clock offset | `systemctl status chrony`, then `chronyc sources`: one reachable NTP server per node. |
| Network names | **Align names** on the item; excluded bridges (management, corosync, VLAN, SDN) are changed by hand; cards: **Pin and restart**. |
| MTU, network names | Same names and same MTU in `/etc/network/interfaces` of each node, then `ifreload -a`. |
| Accounts without 2FA | Datacenter › Permissions › Two Factor in Proxmox, or 2FA enforced by the realm (`tfa` of the realm). |
| CPU profile | *Tools › Host CPU profile*: “Apply”, or keep this governor for this node. |
| Old SSH key script | **Update** on the point; very first script: paste the installation command again (node page or Integrations). |
| Restart required | [Node maintenance](outils.md#maintenance-dun-noeud). |
| Service failed | **Restart the service** on the item; if it does not come back: `journalctl -u <service> --since "-1h"` on the node gives the cause. |
| ZFS pool degraded, SMART disk | `zpool status -x`, then `zpool replace`. |
| LVM-thin metadata | `lvextend --poolmetadatasize +1G pve/data`. |
| Replication failed | `pvesr status` on the source node. |
| VM without a backup, late | Check the backup operations; throwaway VM: `nobackup` tag. |
| Scheduled backup disabled | Datacenter's Backups tab: enable it again (pencil) or delete it. |
| Fleecing: storage missing from a node | `pvesm set <storage> --nodes <nodes>` (given by the alert; Proxmox creates the folder), or another fleecing in the backup. Inactive: the node's folder or mount. |
| VM locked | No running task? `qm unlock <vmid>`. |
| Failed task | The chip opens its log. |
| Certificate | `pvecm updatecerts` or ACME, then pin the fingerprint again (nothing with the CA). |
| Entry node unreachable | Node, `pveproxy`, network or URL; automatic return to the main URL. |
| Ceph | [Ceph page](ceph.md#messages-frequents); PGs in the [Ceph report](rapports.md#ceph-et-placement-groups). |
| PBS GC failed, datastore full | Prune, then run the GC again. |
| PBS token rights | Commands on the page, then **Check the rights again** ([details](pbs.md#droits-du-jeton-et-diagnostic)). |
| Inconsistent owner | Rule out a VMID collision, then change the owner ([details](pbs.md#proprietaire-incoherent)). |
