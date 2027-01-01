# Datacenters and nodes {#datacenters-et-nuds}

The **Datacenters** menu shows at a glance whether your Proxmox clusters are healthy. It also opens the page of each datacenter and each node, where you start maintenance, add a node, and manage the network, the storages and the backups.

![Datacenters and nodes](../images/page-datacenters-en.png)

## At a glance {#en-resume}

- **[Overview](#page-datacenters)**: spot the node or the datacenter that has a problem.
- **[A datacenter's page](#fiche-dun-datacenter)**: follow a cluster, start its backups and silence its notifications.
- **[Cluster operations](#operations-du-cluster)**: restart all the nodes, or stop everything before a power cut.
- **[Cluster settings](#onglets)**: manage the SDN, the storages, HA, replication, the firewall and the options.
- **[A node's page](#fiche-dun-noeud)**: read its load, open its shell, set its network and its hardware.
- **[Add a node](#ajouter-un-noeud) or [remove it](#retirer-un-noeud-du-cluster)**: grow or shrink the cluster step by step.
- **[Back up](#sauvegarde-de-lhote) and [reinstall](#reinstaller-un-noeud) a node**: keep its configuration and start again after a failure.

## See a datacenter, then a node {#etapes}

These steps take you from the overview to the page of one node. Follow them when something turns orange or red.

1. Open **Datacenters**: one card per datacenter, with its CPU, RAM, storage and VM rings, one brick per node and the Ceph base.

   ![A datacenter's card](../images/datacenters-1-en.png)

2. Read a brick: node state (green circle, orange triangle, red square), CPU and RAM load, running VMs over the total.

   ![A node's brick](../images/datacenters-2-en.png)

3. Click the datacenter's name: its page, with its buttons (**Cluster maintenance**, **Back up**, **Put under HA**) and its tabs.

   ![A datacenter's page](../images/datacenters-3-en.png)

4. Open the **Nodes** tab: one block per node, and **Add a node**.

   ![Nodes tab](../images/datacenters-4-en.png)

5. Click **Add a node** (or the same tile in Tools, which asks for the datacenter first). The window has five steps: **Access**, **Checks**, **Network**, **Cluster** and **Hardware**. Nothing changes before **Fix** or **Apply**.

   ![Add a node](../images/datacenters-5-en.png)

6. Click a node's name: its page, with **Maintenance**, **Update packages**, **Evacuate** and its tabs.

   ![A node's page](../images/datacenters-6-en.png)

## Good to know {#bon-a-savoir}

- Everything is **read-only**, except actions on VMs, [node maintenance](#maintenance-dun-noeud) and cluster administration, which requires the node maintenance right.
- You add and edit a datacenter in *Administration › Datacenters and PBS* ([First steps](premiers-pas.md)).

## Datacenters page {#page-datacenters}

This page brings all your datacenters together. You will see here how to read a card, what the icons on the bricks mean and when the figures are updated.

- The header counts the nodes online, the running VMs and the critical points of [Health](sante.md). **Disarm all** appears when a datacenter is armed: it disarms them all in one click, without confirmation.
- Each card shows the [number](numeros.md) of the datacenter, its Health, protection, arming (padlock), quorum, version and HA. Its name opens the [datacenter's page](#fiche-dun-datacenter).
- The storage ring counts Ceph and the node disks, without the NAS. It turns yellow at 70% and red at 90%.
- The bottom of the card gives the **active URL** and the **Proxmox** link. It is orange if a fallback URL is in use.
- An unreachable datacenter shows its error without disturbing the others.

### Datacenter colour {#couleur-dun-datacenter}

Each datacenter has its own colour, used on its tabs in the other pages. To change it, click its swatch in the [backup planner](outils.md#planificateur-de-sauvegardes) and choose one of 8 colours. You need the “Datacenters and PBS servers” function.

### Node bricks {#briques-des-noeuds}

| On the brick | Meaning |
|---|---|
| Green dot, orange triangle, red square | Online; to look at; offline. |
| Star | HA master. |
| Shield | HA agent to look at. |
| Circular arrows, orange | Restart required. |
| Blue clock | New kernel pending. |
| Down arrow, number | Pending packages. |
| Incoming arrow, number | Evacuated VMs, to bring back. |
| Spinning gear | Maintenance in progress. |
| CPU and RAM bars | Load. |
| “Unreadable” | The token lacks `Sys.Audit` on this node: Proxmox gives neither CPU nor RAM. It is not 0%. The orange banner offers “Check rights”. |
| “16 / 18” | Running VMs / VMs of the node. |

### Ceph base {#socle-ceph}

The base shows the state of Ceph (`HEALTH_OK`, `WARN`, `ERR`), its raw capacity with a marker at 80%, its OSDs, PGs and flags. The thresholds are those of [Health](sante.md#ceph). A click opens the [Ceph page](ceph.md).

### Refresh {#rafraichissement}

The page is read again at the end of each task and every **30 s**. Versions and updates are kept for 2 minutes. Alerts come from the last Health report.

## A datacenter's page {#fiche-dun-datacenter}

This page (`/datacenters/<datacenter>`) is the starting point for anything that concerns a whole cluster. This section follows the order of the screen: the header and its menus, the summary, then each tab. The VMs are in the [inventory](inventaire.md), which the header opens already filtered.

![Datacenter page](../images/datacenter-en.png)

### Header {#en-tete}

- The state badge gives the worst point of the datacenter: red if it is critical, orange otherwise, green if all is well. A click opens Health.
- The **No.** is given when the datacenter is added and is never reused. It goes into the [operation number](numeros.md).
- **Check rights** shows what the token allows, for people who manage datacenters ([details](premiers-pas.md#verifier-les-droits)).
- **Back up** and **Put under HA** open the inventory, ready for that action. Their **▾** arrow lets you retry last night's failures, back up the VMs without a backup or remove VMs from HA.
- **Bulk actions ▾** starts or shuts down all the VMs. A busy VM starts at the end of its task, and a migrating VM is left aside.
- **Administration ▾** groups maintenance, RAM rebalancing, updates, evacuation, the [SSH script](#script-de-la-cle-ssh) and the [cluster operations](#operations-du-cluster). It requires the node maintenance right.
- The **⋯** menu opens Proxmox, the access addresses, **Tools**, **Datacenter options** and the CLI equivalent.

### Silencing notifications {#couper-les-notifications}

Before working on a switch or a UPS, open the **⋯** menu and silence the notifications of the datacenter for 1 h, 4 h or until 8 am.

- Mail, Teams and webhooks are silenced. Health and on-screen alerts stay.
- **Let critical events through** is checked by default. A node offline, a lost quorum, an HA error or a storage that is full or unreachable is then sent anyway.
- **Restore**, in the banner, ends the silence. At the end, an event that is still ongoing is sent normally.
- The maximum duration is set in the [Settings](parametres.md).

### Cluster operations {#operations-du-cluster}

These actions affect every node. They are at the bottom of the **Administration ▾** menu.

- **Reboot** handles all the nodes one after the other. Each one is emptied, restarted and waited for, then its VMs come back. It is the [maintenance wizard](outils.md#maintenance-dun-noeud), set to **The whole cluster**.
- **Renew the certificates** renews those expiring in less than 30 days (`maintenance.certificats.jours`), one node after the other. Proxmox renews ACME certificates. Self-signed ones go through the [SSH key](integrations.md#cle-ssh-de-maintenance).

**Full shutdown** prepares for a power cut:

1. The VMs stop in the reverse of the Proxmox startup order, including HA VMs and paused VMs. A forced stop is flagged. A VM whose configuration could not be read at the launch keeps running, and the job says so.
2. Ceph goes into maintenance: nothing moves or is written during the cut.
3. The nodes shut down one after the other. The one through which {app} reaches Proxmox goes last.

If a VM is still running after step 1, {app} names it and asks before going further: **Power off anyway** or **Stop here**. Without an answer, the nodes are powered off once the time shown has passed.

To start again, power the nodes on, then click **Full shutdown** › **Bring back up**. {app} waits for quorum, ends the Ceph maintenance and starts the VMs again in startup order.

- If the shutdown did not finish, you can choose **Resume the shutdown**, **Bring back up** or **Forget the shutdown**. The last one removes the Ceph flags the shutdown had set.
- A VM that could not start again (node still off, start refused) stays kept and is named at the end. Run **Bring back up** again once its node is back, or choose **Forget the shutdown**. If another VM now has its number, even under the same name, it is neither stopped nor started.
- With Proxmox 9.1 or later, the shutdown also disarms HA before powering the nodes off, only if they are all online. Otherwise it says so and waits for the HA agents. **Bring back up** and **Forget the shutdown** arm it again.

### SSH key script {#script-de-la-cle-ssh}

This script, installed on each node, runs the actions of the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance). An orange chip shows a script that is behind on the node's page, in the *Nodes* tab, in [Health](sante.md#hotes) and in the **Administration ▾** menu.

- A script that is behind only blocks reads, such as the software and vulnerabilities of VMs. A command that writes first updates the script itself.
- Troubleshooting a [Ceph](ceph.md#osd-arrete) OSD or monitor needs an up-to-date script. Otherwise it stops with “SSH key not ready”.

The same window opens everywhere:

1. Choose the features. **Update the script** installs the new one and checks it on the spot. **Remove the subscription banner** is applied again after each update started by {app}.
2. Check the nodes. A node that has nothing to receive, is offline or needs its script pasted again by hand is greyed out.
3. Arm each checked datacenter or PBS, then run. There is one operation per datacenter, one node after the other.

If the key reaches no node of the datacenter, the window gives the installation command to paste. From Health, the list covers all the datacenters and the joined PBS.

### Summary {#vue-densemble-dun-datacenter}

- The **tiles** are live. A click on a curve opens the [live detail](navigation.md#en-direct), and the **↗** arrow opens the statistics page of the datacenter, from 1 h to 1 year, with one curve per node. A limited account only sees its own nodes there.
- On the **CPU** and **RAM** tiles, the dotted line marks the maximum of the period.
- **Ceph used** counts the data without its copies. Raw space and local disks are shown underneath. Without Ceph, the tile shows the storage, excluding NAS.
- **VLAN** counts the VLANs and SDN VNets, and opens the [Network report](reseau.md).
- **Availability 30 d** is green at the objective, orange below it and red under the threshold. It opens the [report](rapports.md#disponibilite).
- **Disks · IOPS** shows the reads and writes of the node disks, read through the SSH key. The detail gives IOPS, throughput and wait per ZFS pool or volume.
- **Tasks** shows the latest tasks and, under **Coming up**, the next backups and maintenances. Their number is set in the [Settings](parametres.md).
- **Busiest VMs** gives the top 5 for CPU and for RAM. If the datacenter no longer answers, these are the maxima of the period.

### Cluster {#plan-du-cluster}

- One card per node shows its state, its labels, its local storages and three rings: **CPU**, **RAM** and **IO delay**. The last one measures the disk wait and is full at 10%.
- The “promised 112%” label points out a node whose VMs were given more RAM than it has. The border is then orange. It is red for an offline node.
- The numbers of VMs and LXC open the inventory, limited to that type.

### Tabs {#onglets}

| Tab | Content |
|---|---|
| Summary | [Tiles, specifications, cluster](#vue-densemble-dun-datacenter). |
| Nodes | One card per node, [**Add a node**](#ajouter-un-noeud), the [corosync links](#liens-corosync) and the [nodes table](#tableau-des-hotes). **Next node to update** highlights the node to restart that carries the fewest VMs, without breaking quorum. |
| Ceph | The [Ceph page](ceph.md), if Ceph is installed. |
| SDN | Zones, VNets and subnets ([details](#sdn)). |
| Storage | Storages, with their type, content, usage and state ([details](#stockages)). |
| Pools | Resource pools, for example one per customer or per project. A VM added to a pool leaves the old one. Only what you change is saved: a VM that joined the pool while the window was open stays in it. A pool that has members cannot be deleted. |
| Mappings | **PCI** and **USB** mappings. **New mapping** asks for one device per node. It is greyed out while the token lacks `Mapping.Modify`. |
| HA | Manager, groups, rules and resources ([details](#ha)). |
| Replication | ZFS replication jobs ([details](#replication)). |
| Firewall | Policies, rules, address lists, aliases and security groups ([details](#pare-feu)). |
| Options | [Cluster options](#options-du-cluster) (datacenter.cfg) in seven cards. |
| Backups | Scheduled backups, VMs not covered and last backup of each VM ([details](#sauvegardes)). |
| Tasks | Recent tasks (50). |

The address follows the tab, for example `?tab=nodes`, `sdn` or `backups`: you can share the link. `&state=error` shows only the failures, and `&job=…` brings a scheduled backup into view.

### SDN {#sdn}

**New VNet** opens a window in three steps:

1. Choose a zone, or **New zone** (VLAN, Simple or VXLAN) on a bridge present on all nodes. The network of the nodes is never changed.
2. Name the VNet, with 8 characters at most. The proposed name follows the existing VNets. **Also on** creates the same VLAN in other datacenters.
3. Give the subnet and its gateway, which are mandatory. A DHCP range is only possible in a Simple zone, the only one where Proxmox serves it.

- A change is saved, but only takes effect after **Apply**. Before that, **Discard the changes** puts the configuration back (Proxmox 8.4 or later, arming required).
- The **⋯** menu of a VNet offers **Addresses**: the reserved addresses, those of the VMs and the gateways. You can reserve an address there, and release only those reserved by hand. An external IPAM (NetBox, phpIPAM) is managed in its own tool.
- It also offers **Firewall**, for the forward rules (Proxmox 8.3 or later).
- A zone can be limited to some **Nodes**: if none is checked, it exists on all of them. It can use a DNS server declared in Proxmox, and the **DNS zone** is then mandatory.
- **Apply** and **New VNet** reload the network of every node. They are refused, with the name of the node, while a node has pending network changes or is waiting for “Keep”, and during an alignment of the names or a maintenance.
- A VNet with VMs or containers connected to it cannot be deleted: the list is shown, connect them elsewhere first.
- **Apply** counts these VMs again: it is refused, with their name, if one of them would lose its VNet (deleted, or missing on its node), or if its cards cannot be read.
- **New VNet** is refused while other SDN changes are waiting: they would leave with it. **Discard the changes** is refused if the list is no longer the one shown.
- In a Simple or EVPN zone, a subnet that overlaps a network of the nodes is refused: the nodes carry the gateway of these zones and would lose their route.
- Without `SDN.Audit`, the token cannot read the SDN. Without `SDN.Allocate`, it cannot create anything there. The tab says which right is missing.

### Storages {#stockages}

**Add a storage** asks for the type first, then a few fields. Access is then checked on each node. If a node fails, the window says so and the storage stays declared.

- **CephFS** and **RBD** are chosen from those of the datacenter's Ceph, addresses and key included.
- **LVM**, **LVM-thin** and **ZFS** are chosen from what exists on the checked nodes. {app} creates no volume and formats no disk.
- **SMB**: leave the user empty for guest access. The password is passed to Proxmox, never kept by {app}.
- **Directory**: {app} creates the folder where it is missing, under `/mnt`, `/media`, `/srv`, `/data`, `/backup` or `/var/lib/vz`. An existing folder is kept and nothing is formatted.
- **iSCSI**: uncheck **Use LUNs directly** to make it the base of an LVM.

Right-click a row for the other actions:

- **Edit** changes the content, the nodes, the enabled state and the retention. To change the server or the share, remove the storage then add it again.
- **Remove from Proxmox** only removes the declaration: the data stays. It is refused while a VM has a disk or an ISO on it.
- Disabling a storage, or taking a content or a node away from it, is refused if VMs depend on it. The list of VMs is given.
- If scheduled backups target this storage, a warning names them: they will fail at every run.
- **Prune by the retention rule** first shows what will be deleted, then asks for the storage name. Protected backups and the last one of each VM stay. Pruning is refused without a rule, with nothing to delete, or if a VM would lose all its backups. It is also refused when another datacenter writes on this storage, or may write on it and cannot be read.

#### Encrypted PBS {#pbs-chiffre}

When you add a PBS, you can encrypt its backups: **Generate a key** or **Send a key**. The default is **None**. A master key is possible under **Advanced settings**.

**A generated key is shown only once.** Download or copy it before you check “I have saved this key”. Encrypted backups then carry a purple padlock.

If the answer was lost (connection cut), {app} keeps the key for 30 minutes, for you only (`stockage.ajout.cle`). Run the same addition again to receive it; it is then erased.

### HA {#ha}

- The tab shows the master, the shutdown policy, the rules and the resources with their state.
- A rule can give **Preferred nodes**, **Keep together** some VMs or **Keep apart** some VMs (Proxmox 9, with at least two VMs under HA).
- An impossible rule is refused before it is saved: too many VMs to keep apart for the online nodes, or a contrary rule. The type of a rule cannot be changed.

### Replication {#replication}

- Each job shows its target, schedule, runs and state, with the reason for a failure.
- You can run it, read its log, disable it, or change its schedule, rate and comment. The target cannot be changed.
- **Delete** asks for the job number. The copy on the target is erased at the next run.
- You create a job with **Replication**, on a [VM's page](fiche-vm.md), or from Health.

### Firewall {#pare-feu}

**What is refused.** Before sending it, {app} refuses a change that would cut a necessary access, and names that access:

- its own access to the nodes: interface (8006) and SSH (22). First click **Add the access rules**, with the address of {app} given in the [Settings](parametres.md);
- the traffic between nodes: API (8006), SSH (22), corosync (UDP 5405-5412) and Ceph (3300, 6789, 6800-7300);
- insecure migration (60000-60050), if it is chosen, and the PBS servers (8007) outbound.

**Automatic return.** Before each change, every targeted node keeps its previous firewall. {app} then checks that it still reaches each node:

- If it reaches them, the change is kept without a click from you.
- If it no longer reaches one, the previous firewall comes back at once. Without news from {app}, the node restores it by itself after 60 s (`parefeu.retour.secondes`).
- This return goes through the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance). If a node does not have it, changes are greyed out with the reason.

**Rules and groups.**

- Click a rule to open it. Addresses and lists are checked, and a rule already in place is refused.
- A macro is picked from the Proxmox list, without protocol or ports.
- An alias, a list or a security group still used by a rule cannot be deleted.
- A security group is read-only while the firewall of a node cannot be read.
- If an input policy blocks Ceph between the nodes, **Add the Ceph rule** prepares the rule.

### Backups {#sauvegardes}

- A scheduled backup takes **All** the VMs except those you exclude, **Chosen** VMs, or **A pool**. A VM deleted since then stays listed as “not found”.
- If you choose nothing, the mode and the compression are those of `vzdump.conf` on the node.
- If the backup changed since the window was opened, saving is refused: open it again.
- **More options** sets the retention, the maximum rate, the notification and the catch-up of a missed run.
- If Proxmox already sends a mail for this job, **Stop Proxmox's mail** saves you from receiving it twice.
- **No backup for more than 24 h** lists the VMs that are late and offers **Back up now**.
- **VMs not covered** lists the VMs that no active backup takes. Check them to add them to an existing backup.
- **Backup log** shows who changed what. **Open the planner** opens the [planner](outils.md#planificateur-de-sauvegardes).

### RAM thresholds {#seuils-de-ram}

In the **Edit** window of the datacenter, unfold the RAM thresholds to keep those of the Settings or give the datacenter its own.

- [Health](sante.md) warns at the first threshold and goes critical at the second.
- A migration or a rebalancing never places a VM beyond the warning.
- A maintenance can go up to 95% (`maintenance.ram.plafond`) and says so. It never goes beyond the critical threshold.

### Cluster options {#options-du-cluster}

These Proxmox options (datacenter.cfg) apply to all the nodes. A changed value carries the **Different from the default** badge, with the default underneath.

| Card | Settings |
|---|---|
| Migration | Secure (SSH, default) or insecure (in clear); network present on every online node; replication network (default: the migration one), same check. |
| Bandwidth | MB/s default, migration, disk move, restore, clone (empty: no limit; 1 to 10,240). |
| HA | Host shutdown (conditional, migrate, failover, freeze); HA VM placement (number of VMs, reserved CPU and RAM, actual load on Proxmox 9.1+); continuous rebalancing (9.1+, its fine settings kept); rebalance on start; isolation (fencing), folded. |
| VM IDs | First (100 to 999,999,999) and last suggested ID (excluded, default 1,000,000). |
| Tags | Shape, case, order, registered tags, who can create them; colours kept as they are. |
| Console and keyboard | Viewer (automatic, HTML5, xterm.js, SPICE, Applet) and keyboard. |
| Other | Mail sender, MAC prefix (even first byte), parallel tasks, cluster notes, Proxmox HTTP proxy (`http://host:port`, no password). |

- **Edit** shows the current value next to the default. Only the changed options are written.
- **Restore the default** removes the option from Proxmox.
- Without the right (DevOps, IT, Proxmox), the tab is read-only.
- WebAuthn, U2F, the language and the consent text are set in Proxmox.

### Nodes table {#tableau-des-hotes}

- The table of the *Nodes* tab can be sorted and exported to CSV. **Columns** chooses [what it shows](taches-audit.md#page-taches), and your choice stays in this browser.
- The **Script** column is orange for a script that is behind. On hover, it says what it blocks.
- Below, the **Maintenance SSH key** card says whether the key is installed. Unfold it to install, check, try or forget the key on the nodes of this datacenter. You need the same rights as for Integrations.

### Corosync links {#liens-corosync}

This card of the *Nodes* tab shows the quorum, the links of the cluster and the address of each node on each link. **Add a link** opens [Health](sante.md), on the “Single corosync link” point.

- **Edit** (pencil, links 1 to 7) changes the addresses and the priority. The link with the lowest priority is used last. You have to type the cluster name and arm.
- {app} first tests the new addresses, then changes **one node at a time** through the SSH key. If the quorum drops, every node already changed goes back. You can close the window: the task goes on.
- **Remove** (bin) is refused for link 0 and for the last link that reaches every node.
- Nothing is possible during another cluster operation, with a node off or without a complete quorum.
- The time given to the quorum is set with `maintenance.corosync.verification`. If the quorum is lost anyway, {app} writes nothing more and gives the copy to put back (`/root/wilco-corosync.conf.*`).

### Partial view {#vue-partielle}

If your rights only cover a pool or some VMs, the page is limited to the *Summary* and *Tasks* tabs, reduced to your VMs.

## A node's page {#fiche-dun-noeud}

A node's page (`/datacenters/<datacenter>/nodes/<node>`) lets you watch it and work on it. You will find here how to read its map, set its network and its hardware, back it up, add it to the cluster or remove it.

### Header {#en-tete-1}

- **Maintenance**, **Update packages** and **Evacuate** open the [wizard](outils.md#maintenance-dun-noeud). **Rebalance the RAM** only appears if the RAM of the nodes is unbalanced.
- **Bulk actions ▾** starts, migrates, reboots or stops the VMs you check, or all those of the node.
- **Console** opens the [hardware console](#console-materielle) if the IPMI is saved. Otherwise the node carries the **No IPMI** pill, and a button of the Nodes tab keeps only those nodes.
- After a maintenance, a banner offers to **Bring back** the evacuated VMs. **Ignore** leaves them where they are.
- **Ceph ▾** groups the Ceph actions of the node. It requires “Node maintenance” on the whole datacenter.
- The **⋯** menu renews the certificate of this node. It also lets you reboot it or shut it down, after emptying it, and [remove it from the cluster](#retirer-un-noeud-du-cluster).

### Shell {#shell}

**Shell** opens a root terminal of the node inside {app}. It requires arming and the “Node maintenance” right. Opening and closing are logged. As long as the [SSH fingerprint](integrations.md) of the node is not ticked, it goes through Proxmox.

- **Save** keeps the text of the session in a .log file. A pager such as `less` leaves only the screen shown: add `--no-pager`, for example `journalctl --no-pager -u pveproxy`.
- The shell is refused if the token is not in the pam realm. If Proxmox only shows “login:”, sign in by hand.

### Hardware console {#console-materielle}

The web console of the [IPMI](#materiel-de-lhote) (iDRAC, iLO) reaches the node when Proxmox no longer answers. It opens in a new tab, from the header, the **IPMI** window or the “Node offline” banner. A [maintenance](outils.md#maintenance-dun-noeud) waiting for the node to come back offers it too.

### Node map {#plan-du-nud}

- Under **Now**, the bar and the figure for CPU and RAM are the **average of the last 5 minutes**. The dashed mark is the 24 h maximum, and the small curve shows the last 2 minutes. These durations are set in the [Settings](parametres.md).
- The system disk I/O is the sum of that of the node's VMs. **I/O wait** has its own tile.
- **Disks · IOPS** needs iostat. If it is missing, the tile says so: updating the [maintenance script](#script-de-la-cle-ssh) installs it.
- **Busiest VMs** ranks the VMs by their maximum over 24 h. Click a curve to see those that use the most right now.
- **Load** goes from 1 h to 30 days. The [Health](sante.md) threshold is dashed.
- The **History** tab lists the maintenances, evacuations and VM returns. A click on the date opens the operation.

### Detailed views {#vues-detaillees}

| View | Content |
|---|---|
| VMs and CTs | State, CPU, RAM, uptime, HA, tags; start, stop, restart. |
| Storage | Type, content and usage; below, the [disks](#disques), ZFS, LVM-thin and **Ceph on this node**. |
| Network | Bridges, SDN bridges (with their VLAN), bonds, VLANs, cards, addresses and MTU ([Node network](#reseau-du-noeud)). |
| Hardware | Memory modules per slot, IOMMU, **PCI** and **USB** devices. **Create a mapping** on a free row is greyed out while the token lacks `Mapping.Modify`. |
| Firewall | State, options, node rules and last lines of the log. The node rules come before those of the datacenter, which keeps the policies. The rule that keeps {app}'s access (8006, 22) is “protected”: neither deleted nor disabled. |
| Services | Proxmox services first; diagnostic commands. |
| Updates | Restart required, new kernel, packages (installed → available). |
| Certificates | Expiry, fingerprint, **subscription** (key never shown). |
| Vulnerabilities | Vulnerabilities in the node's packages, like a VM's Software tab, and their [update](rapports.md#failles-hote) (for those who see the whole datacenter). |
| Tasks | Recent tasks (50). |

### Node network {#reseau-du-noeud}

In the **Network** tab, **Create** adds a bridge, a bond or a VLAN. The pencil and the bin act on one row. With LACP, the switch must be set too.

1. Make your changes. They stay pending, and **Discard the changes** clears them.
2. Click **Apply**. The banner counts the seconds.
3. Click **Keep** if all is well, or **Revert now**.

- Without **Keep** within 90 s (`noeuds.reseau.retour`), the node restores the previous configuration by itself, even if {app} no longer reaches it. **Keep** is refused if {app} no longer reaches the node, or if the node has lost its cluster or the quorum.
- If the network fails to reload, the previous configuration comes back at once. If the answer of the node is lost, the automatic rollback stays in place and its time is given.
- **Keep** and **Revert now** wait for the end of the network reload. **Keep** is refused while the change is still pending on the node.
- **Apply** and **Discard the changes** are refused if the pending changes are no longer the ones shown, or during an SDN operation.
- If the addresses of the cluster or the cards of a VM cannot be read, the change or the removal is refused, saying what is missing.
- The management interface, its ports, the cards of its bond and the interface of its VLAN can never be removed. Changing them asks you to confirm that you can reach the console of the node. The management address cannot be emptied.
- An impossible change is refused with the reason: port already used, interface still in use, bridge with VMs connected or second gateway, for example.
- **Apply** is greyed out without a maintenance key, with a script that is too old, or if another node of the datacenter is waiting for “Keep”. It also is while VMs under HA are active on the node, because Proxmox would restart it before the automatic return: click **Evacuate**, then wait about 10 minutes. **Align names** and the MTU fix follow the same rule.
- A change left pending would be applied by Proxmox when the node starts, without automatic rollback. So {app} refuses to restart or power off that node (maintenance, firmware, full shutdown, removal from the cluster, **Stop** through IPMI) until it is applied or discarded, or if the network of the node cannot be read.

### Disks {#disques}

- In **Disk details**, the **Encryption** column says *SED enabled*, *SED possible (Opal)*, *dm-crypt (Ceph)*, *none* or *unknown*. The reason for an *unknown* shows on hover. This read goes through the SSH key and is kept for 60 min.
- **SMART** gives the verdict of the disk and the attributes to watch. No test is started.

### What is flagged {#ce-qui-est-signale}

| Point | Threshold |
|---|---|
| Node offline | red |
| Restart required | orange |
| Disk: SMART failed | red |
| Disk: remaining lifetime | 20% (10%: red) |
| Disk marked `osd.N` missing from Ceph | orange (“orphan OSD”) |
| ZFS pool | DEGRADED: orange; FAULTED, UNAVAIL: red |
| LVM-thin: metadata | 75% (90%: red) |
| Service | failed: red; stopped but enabled: red (Proxmox) or orange |
| Certificate | less than 30 days: orange; 7 days or expired: red |
| Storage | 85%: yellow; 95%: red |

These thresholds are those of [Health](sante.md). An unreadable part shows its reason. The token only needs `Sys.Audit`.

### Node backup {#sauvegarde-de-lhote}

- **What is kept**: the cluster configuration (`/var/lib/pve-cluster`), the network, the SSH keys, `/etc`, `/root` and the cron jobs. Nothing from the VMs.
- **Where**: in the default PBS of the datacenter, group `host/dc<datacenter number>-<node>`, for example `host/dc3-pve1`.
- **When**: every night at 03:10, with 14 copies kept ([Settings](parametres.md)). **Back up now** does not require arming.
- **Grid**: green is a copy, red a missed night, grey a night before the first copy.
- **Restore** places the chosen copy **next to** the existing files, in `/root/restauration-jj-mm-hhmm`, never on top of them. The window gives the `diff` command to compare. Arming is required.
- **You need** an SSH key already tried on the node ([Integrations](integrations.md)), an up-to-date script and `Datastore.Backup` for the PBS token.
- Copies under the old name (`host/<datacenter name>-<node>`) can still be restored, but are no longer pruned. Delete them in the PBS once you no longer need them.

### Adding a node {#ajouter-un-noeud}

The new node is read and set up through the [SSH key](integrations.md#cle-ssh-de-maintenance) before it enters the cluster. It is compared with the **model node**, the first online node. Every change requires arming in production and is logged.

| Step | What it does |
|---|---|
| Access | Give the name and address of the node, the address of the second Corosync link if the cluster has two, and the IPMI if you wish. **Check** verifies the SSH key, the name, the version, that the node is empty, the quorum and the Corosync network. If the key is missing, the command to paste is given. Compare the **SSH fingerprint** of the node and tick it to continue. |
| Checks | The [health points of the node](sante.md#hotes) are counted. **Fix** shows what changes, then does it. **Fix all** chains them after showing a list, except the packages, confirmed separately. Renaming the cards restarts the node. |
| Network | The network of the model node is copied: bond, VLANs and MTU. The address and the gateway of the node do not change, nor does its fixed IPv6 address; an interface to change whose IPv6 is automatic is refused. After **Apply**, the node goes back to its previous configuration by itself after **2 min** (`hotes.nouveau.reseau.retour`), unless you click **Keep**. **Skip the network** skips the step. |
| Cluster | **Join** asks for the root password of a member, never kept. The settings [after joining](#apres-l-entree) come next. |
| Hardware | IPMI (iDRAC, iLO, Redfish) and firmware: [Host hardware](#materiel-de-lhote). |

- The address of a node of another datacenter or of a PBS is refused.
- A step left without applying anything keeps a “skipped” pill, never the green tick.
- To measure the throughput to the model node, {app} installs iperf3 if it is missing on the two nodes.

#### After joining the cluster {#apres-l-entree}

- You can create the Ceph OSDs on the free NVMe and SSD disks, and take the Ceph site, the PBS storages and the firewall from the model.
- You can also set NTP, the Linux accounts of the `@pam` users, the Prometheus exporter and the CPU governor.
- **Root 2FA** shows its QR code **only once**. The code from your phone confirms it. Only an Infra admin can do it.
- **HA test** migrates a running VM to the node, then brings it back.
- Each action done has its **Undo**, in reverse order. The one of the firewall is refused if the copied rules have changed on the node since.
- If the process stops after joining the cluster, **Resume**, on the page of the operation, goes on without running `pvecm add` again.

### Set up the host {#configurer-lhote}

This card shows in seven lines what is set on the host, with one action per line.

| Line | Action |
|---|---|
| SSH key | **Add** or **Set up**: [Integrations](integrations.md#cle-ssh-de-maintenance) (create the key, try it) |
| SSH key script | **Update the script** or **Set up**: [SSH key script](#script-de-la-cle-ssh) window, on this node alone |
| IPMI | **Add** or **Set up**: **IPMI** window ([below](#materiel-de-lhote)) |
| Firmware | **Update**: same window; “after the card” until it is read; not read over IPMI |
| Repositories | **Set up**: enabled repositories aligned with the other nodes |
| NTP | **Set up**: NTP on, servers and time zone of the model node; “unreadable” without the SSH key |
| DNS | **Set up**: servers and search domain of the other nodes |

- **To do**: nothing is set. An enterprise repository without a subscription stays in this state.
- **To check**: it is set, but needs fixing. For example, the card does not answer, the key was never tried or the script must be pasted again.
- **Behind**: the script or the firmware is old.
- **Configured**: there is nothing to do.

For repositories, NTP and DNS, **Set up** shows what changes and asks for arming before acting through the SSH key.

### Host hardware {#materiel-de-lhote}

The **IPMI** window shows the host as seen by its management card, outside Proxmox. You need the “Node maintenance” right.

#### Saving the card {#enregistrer-ipmi}

- Choose iDRAC, iLO, Redfish or IPMI, then give the address, the account and the password. With IPMI, the UDP port is 623 by default. The password is encrypted and never shown again: you have to type it again to change the type, the address or the account.
- **Test** reads the card without saving or changing anything. After a failure, you can save anyway: the line stays “To check”.
- At the first read, {app} remembers the fingerprint of the card's certificate. If the certificate changes, the password is no longer sent and Health reports it. An Infra admin can click **Accept the new certificate**, with arming. Changing the address clears the fingerprint.
- On an old server without Redfish, IPMI only gives the power state. The firmware is updated with the vendor's tool.

#### Updating the firmware {#firmwares}

- The window compares the installed versions with the latest ones in the **firmware catalog** of the [Settings](parametres.md). It covers the BIOS, the card, the RAID, the disks and the network.
- **Update** works on an empty node, one firmware at a time. The node then restarts if a firmware requires it.
- **Empty then update** is for a node with running VMs. It is a full [node maintenance](#maintenance-dun-noeud), including the return of the VMs. It is refused if another maintenance is running on the cluster.
- Everything requires arming. The update is refused if the restart would lose the quorum or if Ceph could not take the stop, and during another cluster operation (maintenance, full shutdown, removal of a node, other firmware).

#### Start, stop, force restart {#alimentation}

- **Start** powers on a node that is off.
- **Stop** shuts it down cleanly. The node must be empty, the cluster must keep its quorum and Ceph must accept the stop. It is refused if the quorum cannot be checked, if {app} is still installing packages on the node, and during another cluster operation. A node on its way down already counts as off, even if Proxmox still shows it online.
- **Force restart** power-cycles a frozen host: on according to its card, but offline for Proxmox. You have to type its name. It is refused if the host still answers Proxmox, is missing from the node list, still has running VMs, or is in maintenance or having its firmware updated.
- These three actions require arming and are logged, refusals included.

#### Reading the hardware {#lire-le-materiel}

- **Card log** shows its 10 latest events. Their number is set in the [Settings](parametres.md).
- The “Load and optimization” report and the `list_nodes` MCP tool give the processor, the memory and the disks. The type and speed of the RAM come from the card over Redfish: without it, they stay “—”, and an SSD stays “SATA or SAS”.

### Reinstalling a node {#reinstaller-un-noeud}

1. Reinstall Proxmox VE with the **same name** and the **same address**.
2. In Integrations, click **Forget** for the fingerprint of the node, paste the key installation command again, then click **Try**.
3. On the node's page, click **Restore**: take the last copy, with the **network** and the **SSH keys**. It is placed next to the existing files.
4. Compare with `diff`, put `/etc/network/interfaces` back by hand, then join the cluster with **Add a node**.

### Node maintenance {#maintenance-dun-noeud}

You can start a maintenance from the node's page, the nodes table, the cluster map, a right click or *Tools › Node maintenance*. While it runs, a gear leads to the operation. Everything is described in the [wizard](outils.md#maintenance-dun-noeud).

#### Local disks and snapshots {#disques-locaux-et-snapshots}

When a node is evacuated:

- **A VM on a local disk leaves anyway.** Its disk is copied to the target's shared storage with the most free space, otherwise to another of its storages. The preview says so. Only a device of the node (PCI, USB) holds it back.
- **A VM with a snapshot on a local disk stays**, because Proxmox refuses this move. The **Blocking snapshots** chip of the wizard lets you **keep them**, and their VMs stay, or **delete them** just before the migrations, for running VMs.
- If you choose to delete them, the preview names them and the list is read again at launch. A VM whose snapshot is still there does not leave.
- For a single VM, **Migrate**, on the [VM's page](fiche-vm.md#migrer-ajouter-un-disque-cloner), also offers to delete the snapshot.

### Removing a node from the cluster {#retirer-un-noeud-du-cluster}

**⋯ › Remove from the cluster** opens [Remove a node from the cluster](outils.md#retirer-un-noeud), with the node already chosen. You need the **node maintenance** right.

- **It is final**: to come back, the node must be reinstalled. For an absence of a few hours, use **Maintenance**.
- {app} does everything, whether the node is online or dead: HA, VMs, Ceph, storages, shutdown and `pvecm delnode`.
- It is refused if the quorum would be lost or cannot be read, with the node only stopped as well as once removed, if Ceph would be too small without its OSDs, if a scheduled backup is limited to this node, or if another operation is running on the datacenter.
- If the node is dead and a VM has a replicated copy on another node, the removal waits: {app} says where the copy is and which commands to type, and erases nothing. First check that the dead node is off and will not start again: otherwise the VM would run twice.
- During the removal, any VM migration is refused.

## Links and CLI equivalent {#liens-et-equivalent-cli}

To check a figure at the source, use the Proxmox interface or the command line. This section also tells you which datacenter actions can be scheduled.

- Proxmox links open the **active URL**.
- **CLI equivalent** gives the commands for a node: `pvesh get /nodes/<node>/status`, `pveversion -v`, `pvecm status`, `zpool status -x`, `ha-manager status`, `apt list --upgradable`, `pvenode cert info`, `pvesubscription get`…
- In Tools › Action planner, you can schedule on a datacenter: testing the connection, checking the token rights, cleaning up backup jobs, enabling or disabling a job, sending the report, scanning for vulnerabilities and detecting services.
