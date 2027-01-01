# Reports {#rapports}

Reports answer the questions you ask about the infrastructure: would it survive the loss of a node, what needs updating, what is not backed up? There are eleven of them, all read-only. This page says what each one shows, how to read it and what it does not count. To act: [Tools](outils.md).

![Reports](../images/page-rapports-en.png)

## At a glance {#en-resume}

- **[Capacity in case of failure](#capacite-et-n1)**: simulate the loss of a node and see which VMs restart.
- **[Updates](#mises-a-jour) and [Vulnerabilities](#failles)**: spot what needs fixing, then start the update.
- **[Backups](#sauvegardes)**: find the VMs that are late or have no backup.
- **[Services](#services), [Links](#liens) and [Installed](#installe)**: know what runs on each VM and who uses it.
- **[Availability](#disponibilite), [Ceph](#ceph-et-placement-groups) and [Network](#reseau-et-tunnels)**: follow the nodes, the storage and the VPNs.
- **[Load and optimization](#charge)**: plan whether you need more RAM, CPU or disk.
- **[Wall screens](#ecrans-muraux)**: show the state of the infrastructure on a TV.

## Open a report {#ouvrir}

All reports are opened and filtered in the same way.

1. Open **Reports** in the **Infra** menu.

   ![The report tiles](../images/rapports-1-en.png)

2. Click the report's tile. **Only items to handle** (checked by default) folds what is fine, **Collapse all** folds everything. The ⓘ icon gives the equivalent commands.

3. **Read now** (icon at the top right) reads everything again at once.

## Good to know {#bon-a-savoir}

- Reports are read in the background, at startup then every 5 minutes, so they open without a wait. Only datacenters read in full are shown.
- If a datacenter or a PBS is unreachable, the banner “**Data from** <time>: X unreachable” warns you that the report shows the last read.
- In PRA, Services and Network, clicking a key figure leads to its part of the page or to its list.
- An **Audit log** card is added if you have the right to read the log.

### With a limited account {#compte-limite}

An account limited to pools or VMs ([Permissions](droits.md#perimetre-vm)) only sees its own VMs in Services, Backups, Vulnerabilities, Installed and Load. Capacity, Updates, Ceph, Network and Availability are not offered. It has neither the raw data zip nor the node filter.

### History {#historique}

- **History** (clock icon) lists the runs of the Vulnerabilities, Backups, Updates, PRA and Ceph reports, per datacenter. A click shows the figures and lines of a run.
- It lets you follow each vulnerability of each VM (first seen, last seen, fixed on) and the backup coverage day by day.
- Runs are kept for **180 days** (Settings › Interface). If a write fails, [Health](sante.md) reports it.

## Capacity in case of failure {#capacite-et-n1}

This report simulates the loss of a node and says whether its VMs restart elsewhere. Each datacenter gets a verdict: **Everything restarts**, **Partial**, **Known risks**, **Quorum uncertain** (quorum unreadable: nothing is claimed), **Quorum at risk** (one more node would lose it) or **Quorum lost**.

1. Open the **Capacity on failure** tile: one block per datacenter, folded by its title.

2. Click a node: its loss is simulated. Read its RAM **to rehome**, the RAM **received** by the others (“61% → 84%”) under the dotted **threshold**, and where each VM restarts (**HA**, or **to restart manually**).

   ![Simulate the loss of a node](../images/rapports-2-en.png)

3. Read **Would stay stopped**, with the reason. **Ignore** accepts a VM as a **known risk** (same decision as in [Health](sante.md)).

### How the calculation works {#capacite-calcul}

- The **used** RAM of the lost node's VMs must fit in the free RAM of the others, without going over the [Health](sante.md) RAM threshold. VMs are placed one by one, the biggest first.
- The “N+1 calculation basis” setting counts the VMs' footprint on the host (default) or their used RAM.
- A VM tied to a local disk or to a device of the node does not restart, except on replicated ZFS. If the quorum is lost, nothing restarts.
- **Reserved cores** turns orange at 4 vCPUs per core and red at 8. **Reserved RAM** (configured / physical) turns orange at 100% and red at 150%.

### Rebalancing {#reequilibrage}

Beyond a 10-point gap, **Rebalance →** opens [Rebalance the RAM](outils.md#reequilibrer-la-ram) on this cluster.

## Updates {#mises-a-jour}

Here you will see which nodes need an update or a reboot, and how to start them from the report.

1. Open the **Updates** tile. The counters (a click filters): **up to date**, **to update**, **urgent or many**, **awaiting reboot**.

2. Spot a node to handle: its version (“9.0.10 → 9.0.11”), its packages (green, orange beyond the threshold, red for a security fix) and its badges **Kernel pending**, **Ceph**, **Urgent security**.

   ![The nodes' updates](../images/rapports-3-en.png)

3. Click **Update** or **Reboot** ([assistant](outils.md#maintenance-dun-noeud), or **The whole cluster**), **Refresh the list** (`apt update`, installs nothing) or **View the packages**.

- A node that is offline or unreadable is in no counter: its block says “1 unread”. PBS servers have their own block.

## Ceph and placement groups {#ceph-et-placement-groups}

The tile opens the [Ceph page](ceph.md) of the datacenter, or the list if several have Ceph. This section explains the number of placement groups advised for each pool (“32 → 128 PG”). **Apply** changes it: this needs the “Node maintenance” function and an armed datacenter.

- **Recommended PGs** = OSDs of the CRUSH rule × 100 × share of data / replicas, rounded to the nearest power of 2, with a **minimum of 16**.
- Only the OSDs of the pool's CRUSH rule count: an SSD pool only counts the SSDs. The share of data is the usage of the pool, and takes `target_size_ratio` or `target_size_bytes` into account.
- A gap is reported from a factor of 2. Reducing is not urgent.
- For a big increase (× 4 and more) on a full pool, go **in steps** and outside production hours: double it, then wait for `HEALTH_OK`.

## Services {#services}

This report says which service runs on which VM, on which port, and who uses it. {app} reads each running VM through its node (QEMU agent, or `pct exec` for a container), every 24 hours.

1. Open the **Services** tile: choose **By category** or **By VM**, a datacenter (tabs next to the title, with the number of services), or type a search (service, VM, port, address, version).

   ![Services by category](../images/rapports-4-en.png)

2. Read the tiles: **coverage** (VMs read), **to check** (database open to the whole network), **exposed** (public address), **new** and gone (period: **1 d**, **1 w**, **1 mo** or **All**).

3. Click a port: the web opens, remote desktop downloads (RDP file), SSH is **copied** (`ssh user@IP`).

### Reading the list {#services-liste}

- **Cards / List** changes the layout. In the list, services stay grouped by VM, even when you sort.
- The **High vulnerability** badge (or critical, medium, low, **End of support**) gives the worst vulnerability of the service. A click opens the window that updates this software on the VM. If there is nothing to update from here (no fix yet, software outside the packages, missing right), it opens its detail in the **Software** tab of the VM.
- **Vulnerability severity**, at the top, shows the severity or not: without it, the badge only says **Vulnerability**. {app} remembers the choice.
- **Monitored** means that an Uptime Kuma probe targets the VM. The probe is recognised by the VM's IP, or by its exact name in the probe's name or address.
- The **Client** filter (`?client=acme`) keeps only the VMs of the client's pool.
- The [Network](reseau.md) report compares these services with the open ports of the firewall.

### A VM is not read {#services-non-lues}

- **Not read** gives the reason. The **Reading** view says, VM by VM, what is left to do.
- Red Hat, Alma and Rocky block the read by default. A new VM created from a cloud-init template with the agent snippet is unblocked by itself. For any other, **Copy the command** gives the command to paste in the VM as administrator.
- **Run the detection** reads all VMs again at once, **Detect** a single one. ↻ **Refresh the display** only reads the screen again.

### Links {#liens}

Who uses what: the connections seen in the VMs, the Docker Compose dependencies and the connections of the firewalls. A link that is no longer seen is forgotten after 7 days.

1. Open the **Services** tile, then the **Links** view (`/reports/services?view=links`).

   ![The Links view](../images/rapports-11-en.png)

2. Read the **sources read** (VMs, Docker, each firewall; “to authorise” if its account cannot read the connections), then the **diagram** from entry to data: a click on a box keeps only its links, a double click opens its page.

3. **All links** (from, to, service, seen by, last time) and **By VM** give the detail. The Services tab of the VM page shows a small diagram of them.

- Names are read in the VM: title of the web page, databases, Docker containers. Containers need the SSH key script. 301 and 302 redirects are followed.
- A firewall is read with a read-only account:
  - **Stormshield**: the `log_read` level.
  - **pfSense**: the `api-v2-firewall-states-get` privilege.
  - **Shorewall**: the `conntrack` package, as root or through `sudo -n` with the rule `wilco ALL=(root) NOPASSWD: /usr/sbin/conntrack -L -p tcp --state ESTABLISHED`.
- A Red Hat, Alma or Rocky VM needs `guest-exec` to be allowed ([A VM is not read](#services-non-lues)), then `setsebool -P virt_qemu_ga_run_unconfined on`.
- The address of {app} is read on a node. If it is not found, enter it in Settings › “Links: {app} address (forced)”. To name another address that does not belong to a VM, use Settings › “Links: named addresses”.

## Availability {#disponibilite}

How long have your nodes, clusters and PBS been answering without an outage? The measurement is made at each connection check.

1. Open the **Availability** tile. Three **tiles** filter: on target, below target, below the red threshold.

2. Read the table: availability over **30 d**, **90 d** and **12 months**, then the number and total duration of **outages** over 30 days. Hover over a cell for the detail.

   ![Availability](../images/rapports-7-en.png)

- A maintenance started by {app} is left out of the calculation. A period without a measurement, for example when the application is stopped, counts neither for nor against.
- The target, the red threshold, the delay without a measurement and the retention are set in [Settings › Interface](parametres.md#interface).
- The **Availability 30 d** tile on the page of a [datacenter](datacenters.md), a [node](datacenters.md#fiche-dun-noeud) or a [PBS](pbs.md) leads here.

## Wall screens {#ecrans-muraux}

A wall screen shows the state of the infrastructure on a TV, readable from afar, with no action possible. You will see here how to build one and share it. You need to see the inventory to read them, and the right to set dashboards to create, change or share them ([Permissions](droits.md)). Each change is audited.

1. Open the **Wall screens** tile: the list of walls, each with its address.

   ![The list of walls](../images/rapports-8-en.png)

2. Click **New wall**, give a name (“Technical room TV”), then **Create**: the configurator opens. **Open the screen** displays it in a new tab.

3. Set the **pages** (one tab per page, rotating on the TV every 30 s), **2, 3 or 4 columns** per page, then **Add a block**: the gallery has a search, categories and a preview per block.

4. Set a block with its **cogwheel**: **What** (datacenters, nodes, client, pools, tags), **How** (measure, sort, number of rows, size S, M or L), **Alert and refresh**. **Save** keeps everything.

### Building a wall {#composer-un-mur}

- The **Main** wall keeps the `/wall` address and cannot be deleted. Every other wall opens on `/wall/` followed by its name.
- **Preview** shows the TV screen in 16/9, with the unsaved changes.
- Drag a block by its bar. With the keyboard, the **arrows** change its row and column, and **Enter** opens its settings.
- A block can be limited to nodes, tags, pools or clients. With no scope chosen, it takes everything.
- An older wall without columns is arranged in columns the first time it is opened. The TV keeps the old grid until the next **Save**.

### Who sees which wall {#qui-voit-quel-mur}

- An account that sees the whole inventory sees every wall. A limited account only sees the **Main** wall and the ones it created: the address of the others answers “not found”.
- The author of a wall created before 1.0 is taken from the audit log. Without a trace, only accounts that see everything see it.
- A name already taken is refused, without saying by which wall. A copy made by a limited account gets a random name (`<name>-copie-3fa91c`).
- Health alerts sent by email or to a channel, or shown on the TV of a link, name no wall.

### Share {#partager-un-mur}

1. In the configurator, click **Share**: the window shows the **display link** and its **QR code**, only once, with **Copy the link**. A **name** helps you recognise it (“Server room TV”).

2. Open the link on the TV: it displays the wall without signing in, at `/tv#<token>`.

- The link can only display this wall, with no menu, button or action. It gives access to nothing else, and a block never shows more than the link allows.
- It is valid for 90 days by default, adjustable from 1 to 365 (`interface.murs.lien-jours`).
- The datacenters of a shared wall are **frozen when the link is created**.
- **Active links of this wall** gives the name of each link, the start of its token and its creation and expiry dates. **Revoke** (a second click confirms) stops the link at the TV's next read.
- The token is never kept in clear. Creation and revocation are audited, without the token.

## Backups {#sauvegardes}

This report answers a simple question: which VMs are not protected? It gathers the backups of all datacenters read in full, and says further down which VMs it counts.

1. Open the **Backups** tile: the tiles give the protected VMs, the successful runs over 7 days, the fullest datastore and the volume written.

2. Read **Runs of the week** (one row per scheduled backup, one cell per day; a click opens the run page) and **Coverage**: protected, late, in no scheduled backup.

   ![The backups](../images/rapports-5-en.png)

3. Further down: **Volume written per day**, **PBS datastores** (fill, “full in N d”), **VMs with no backup for more than 24 h** (**Back up now** opens the VM's window) and **The biggest backups**.

### Which VMs are counted {#sauvegardes-comptees}

- A VM is **protected** if its last backup is more recent than the threshold. A PBS copy whose verification failed does not count.
- When two datacenters read the same storage, the note of the archive says which datacenter it belongs to. The archive does not count for the other one.
- If the note does not decide, the VM is **to check**, in orange: “backup on a shared storage without an owner”. It is neither protected nor late. While one is left, the page never says “All VMs have a backup”. The email and the Reports home report it too.
- Templates, the VMs of a PBS, and stopped, test or no-backup-tagged VMs are not counted.
- VMs tagged “labo” are left out of the rates. The “and N from the Lab, apart” tile counts them.
- If the scheduled backups of a datacenter are unreadable, it is shown as unread.
- The **Client** filter (`?client=acme`) works as in Services.

## Vulnerabilities {#failles}

This report lists the VMs' software at end of support or with a known vulnerability, and says what to do. Running VMs are read with their services, every 24 hours. Vulnerabilities and end-of-support dates are read again every night.

1. Open the **Vulnerabilities** tile: a **tile** at the top (known attacks, critical…) filters the list; a second click restores it entirely.

   ![The Vulnerabilities report](../images/rapports-6-en.png)

2. Choose **By software** (default) or **By VM**, a datacenter (tabs next to the title, with the number of vulnerable machines), the **OS** list (several possible) or a search (VM, software, CVE). Hosts are read too: **All**, **VM** or **Hosts** filters them in one click.

3. Sort by **Severity** (default) or **Real risk**: first the vulnerabilities with **known attacks** (CISA KEV list), then **exposed** software, then the rest, by exploitation probability (EPSS).

4. Click a row: the detail opens below (known attacks with **Fix**, short list of CVEs, **fixed in**, OSV and NVD links, distribution advisory, then **What to do** with the command to copy).

5. Fix: **Update** on a row, or tick rows (by software) or VMs (by VM) then **Update packages**: [the window](fiche-vm.md#mettre-a-jour-les-paquets), VM by VM, snapshot first. A host has its own window ([below](#failles-hote)), and the VMs go first.

### Updating a host {#failles-hote}

From this report, or from the **Vulnerabilities** tab of a node, **Update** opens the window of the host.

1. Choose **Only** the package of the vulnerability (with those of the same source), or **Update everything**.
2. If a package needs a restart (kernel, microcode), the window names it and recommends **Go through maintenance**, which moves the VMs to safety first. **Update anyway** stays possible.
3. Arm the datacenter, then launch. The VMs stay on the host and nothing restarts; a restart that is needed is said at the end.

- With several hosts, each has its line, and you launch them one at a time: the next one waits until the previous one has succeeded.
- If updating a single package would remove another one, nothing is installed and the operation says so.
- **Only** is greyed out if the host's [SSH key script](datacenters.md#script-de-la-cle-ssh) is old: nothing is then chosen in advance. Update the script, or choose **Update everything**.
- You need the “Node maintenance” right on the datacenter.

### Reading the report {#failles-lire}

- The **severity** follows the CVSS v3 score of the worst vulnerability: critical from 9, high from 7, medium from 4, otherwise low. These thresholds can be changed. In the **Exploitation** column, the EPSS turns orange from 10%.
- System packages (openssl, sudo…) only appear here for a critical or high vulnerability. The rest is in [Installed](#installe), and the kernel in [Updates](#mises-a-jour).
- For Windows, the vulnerabilities come from the missing KBs (MSRC). **What to do** lists the KBs, with **Install KB**.
- The **Fixed** section keeps the vulnerabilities of the last 30 days, a duration you can change.
- **My VMs** keeps only the VMs you created, and the **Client** filter those of a client. **CSV** exports the view.
- **Scan all VMs and LXCs** reads the software of the running machines again at once, without changing anything. The operation is tracked in **Tasks**.

### Vulnerabilities without a fix {#failles-sans-correctif}

- The detail separates **Fixable now** and **No released fix**, from the Debian security tracker, read every night.
- A VM where everything that can be fixed is installed carries **Up to date, waiting**. A banner at the top of the report counts these machines.
- **Mute** removes a vulnerability or a package from all counts. The reason is required. On the review date (90 days by default, 365 at most), the vulnerability comes back into the counts. **Mutes · N** lists them and **Re-enable** restores them.
- When the fix is released, the vulnerability goes back to **Fixable now** with “Fix released on …”. A notification and a line in the bell tell you.

### What is not checked {#failles-limites}

- **VMs read**: a click gives the unread VMs and the reason.
- **Unverified packages** reports a system absent from the database (Oracle Linux, CentOS, Fedora, SUSE Enterprise…) or unreadable packages (SELinux, rpm error).
- Apart from the system, the software recognised is nginx, Apache, IIS, Caddy, Traefik, HAProxy, lighttpd, PHP, Node.js, Java, Python, .NET, PostgreSQL, MariaDB, MySQL, MongoDB, SQL Server, Redis and WordPress.
- The sources (OSV, [endoflife.date](https://endoflife.date), MSRC, KEV, EPSS) are free and need no key. If one is unreachable, the last read stays on screen with its date and the reason. Addresses, timeout and thresholds: Settings › Vulnerabilities.
- This report creates no Health alert. Only the release of an awaited fix sends a notification.

## Installed {#installe}

To know where a software is installed and in which version, without signing in to the VMs. The report has one row per software, with its possible vulnerability and what is late.

1. Open the **Installed** tile: the key figures are filters (all software, VMs read, **to update**, **vulnerable**).

   ![The installed software](../images/rapports-9-en.png)

2. Filter by **Datacenter**, **System** and **State**, or search for a software (`/reports/installed?q=openssl`): one row per version, its vulnerabilities, its systems and its VMs.

- On Windows, these are the programs of the registry.
- For the packages of a single VM, open its page, [Software](fiche-vm.md#logiciels) tab.

## Network and tunnels {#reseau-et-tunnels}

This report draws your sites and the links between them: VPN established, direct, negotiating or down. Each site has its section, with its gateway, ports, hops, hosts, **VLANs** and their VMs. **Full detail** unfolds the rest. The full walkthrough is in [Network](reseau.md).

## Load and optimization {#charge}

Do you need more RAM, CPU or disk? This report answers with **facts** drawn from Proxmox's RRD, one datacenter at a time, never adding two datacenters together. Nothing is read on opening: you start the read yourself.

1. Open the **Load and optimization** tile, choose the datacenter (the last choice is preselected).

2. Set the **node**, the **period** (hour, day, week, month, year) and the **value** (**Maximum** by default, or Average), then **Run** (an address with `?dc=` runs by itself).

3. Read the cluster verdict and the four tiles: **CPU**, **RAM**, **Storage**, **IOwait**, each with the period's p95, a short verdict (“Short of RAM”, “Enough CPU”), the projection (“full in ~4 months”) and the gap with the previous period.

   ![The cluster capacity](../images/rapports-10-en.png)

4. Follow the **limiting factors** (most serious to least: finding, measure, threshold, proposed action, when), the **node health** (one light per resource) and the **hosts** (a click unfolds the curves).

### Simulate and export {#charge-simuler}

- **If a node goes down** removes the biggest node and says whether the load fits on the others, otherwise what is missing.
- **Add VMs** shows the projected fill. It is a local calculation: nothing is written.
- **Refresh** reads the nodes' hardware again, which is kept for 1 hour.
- **Raw data (zip)** downloads the CSVs (`inventaire.csv`, `vm-metrics.csv`, `node-metrics.csv`, `ceph.csv`, `source.txt`), with no token or secret. Each table also has its **CSV** button.
- **Chat with the AI** opens a conversation with the figures shown.

### Reading the tables {#charge-tableaux}

- **Saturated VMs** lists the VMs at 95% or more of their vCPUs. The **heat map** covers 7 days × 24 hours.
- The **RRD > allocated** badge shows the VMs whose RAM read in the RRD exceeds the allocated RAM by more than the threshold (105%).
- The RAM modules of the hosts are read by the IPMI, otherwise by the maintenance SSH key.
- The **Ceph** figures are those at the time of the read, not of the period.

### Capacity: the sections {#charge-capacite-sections}

Under the top of each datacenter's page, sections can be unfolded. The tooltip of a figure gives its source, period, step and value.

- **CPU breakdown** compares the cores used by the dev, ci and other VMs with the cores and threads of the hosts. Each host shows its 5 hungriest VMs.
- **Contention** gives the CPU pressure (PSI) per node, and **Disks** the IOwait per node.
- **Simultaneous builds** and **Saturated VMs** count hours: by number of builds at the same time, and at saturation.
- **RAM** compares the allocated RAM with the physical RAM that would be left if a node goes down.
- **Power** stays “not read yet” until the IPMI and the reference are read.

### Planning a new CPU {#charge-cpu-cible}

- In the detail of a host, an administrator enters the CPU on order (model, cores, threads). The page adds the load and the margin with that CPU, and says whether the cluster holds without its biggest node.
- **Save as reference** keeps the capacity figures, then **Before / after** shows the gaps. Only one reference is active, and 5 are kept by default (“Load: baselines kept”).
- This data stays in {app}: nothing is written to Proxmox.

### Recommendations {#charge-recommandations}

**Recommendations** proposes actions computed from this report, **without AI**. Each card gives a finding with its figures, the proposed action and a button to the section or tool concerned. The 6 most important ones are visible, and a recommendation already settled becomes **Done**.

- For Ceph: a host that is too full, 3 copies on 3 OSD hosts while a node has none, pools on OSDs of mixed classes, a slow OSD.
- For nodes and VMs: the I/O wait of a node, the RAM gap between nodes, the VMs with more vCPUs than the cores used at peak.
- The thresholds are set in Settings › Interface (“Load: …”).

### Ask the AI {#charge-ia}

- **Ask the AI** sends a **summary in figures** of the report and the ticked axes. It contains no password, key, token name or address. The names of datacenters, nodes, VMs and pools are replaced by aliases, then restored in the answer.
- The answer is shown per axis, with **Copy** and **Does not apply**. The AI proposes, nothing is applied.
- If the button is greyed out, it says why: the AI is not configured (**Set up AI**), nothing has been read yet, or the capacity figures are missing.
