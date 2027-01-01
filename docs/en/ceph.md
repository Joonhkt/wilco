# Ceph

The **Ceph** page shows the health of a datacenter's storage and lets you carry out the usual actions without a shell. Open it when a Ceph alert appears, before you change a disk, or to create a pool. Actions require arming and are all logged.

![Ceph](../images/page-ceph-en.png)

## At a glance {#en-resume}

- **[Status and alerts](#statut-et-alertes)**: find out whether Ceph is healthy and understand [each message](#messages-frequents).
- **[OSDs](#osd)**: restart, take out, recreate or remove an OSD, and [add disks](#ajouter-des-disques).
- **[Pools and CephFS](#pools-gestes)**: fix the PGs, set a quota, [create a pool](#nouveau-pool) and choose its [CRUSH rule](#regles-crush).
- **[Room](#faire-de-la-place)**: find what fills Ceph and clean it up.
- **[Sites](#sites)**: spread the copies to survive the loss of a site.
- **[Maintenance](#maintenance-ceph)**: pause Ceph during an intervention, or [restart Ceph on a node](#redemarrer-ceph).

## Opening the page {#ouvrir-la-page}

Each datacenter has its own Ceph page, in a tab of the datacenter's page.

1. Open **Datacenters**, click the datacenter, then the **Ceph** tab.

- You can also open it from the **Ceph health** tile of **Reports**, the **Ceph** widget of the [Dashboard](dashboard.md), [Health](sante.md#ceph) or the [Ceph base](datacenters.md#socle-ceph).
- With **Ctrl+K**, type the name of the datacenter then “Ceph”.

## Datacenters concerned {#datacenters-concernes}

The page only exists for datacenters where **Proxmox manages Ceph** (`pveceph`). An external Ceph does not appear. To install Ceph, see [Configure Ceph](outils.md#configurer-ceph).

Ceph is read on the first online node that has it. If a part cannot be read, the page shows “Partial read”.

## Read the page {#lire}

The page reads from top to bottom: the general state, the alerts, the performance, then the details in the tabs.

1. Look at the top of the page: the status **badge**, the version (yellow if nodes differ), the raw capacity **ring**, then **OSD up and in**, **monitors in quorum** and **healthy PGs**.

   ![Status and key figures](../images/ceph-1-en.png)

2. Read **Alerts**: one card per `ceph health detail` check. **What to do?** leads to the [common messages](#messages-frequents).

   ![Alerts](../images/ceph-2-en.png)

3. Under **Performance**, follow the throughput, the IOPS and the average access time of the OSDs. A click on a curve opens the detail.

4. Go through the tabs: **OSD**, **Pools**, **CRUSH rules**, **Checks** (only when Ceph reports something), **Monitors and managers**, **Placement groups**, **Capacity**, **Flags**, **Log**.

   ![The tabs](../images/ceph-3-en.png)

## Good to know {#bon-a-savoir}

- On opening, the page shows the last read at once, then reads again in the background. **Reread Ceph** reads everything.
- After an action on an OSD, the page keeps reading by itself until Ceph is healthy, for 15 minutes at most.
- Only one Ceph operation can run at a time per datacenter. Another one is refused, with the name of the one running.
- Actions require the “Node maintenance” right.

## Status and alerts {#statut-et-alertes}

You will learn here what each colour means, and what you can do straight from an alert.

| Status | Meaning |
|---|---|
| **Healthy** (green) | All is well. |
| **To watch** (orange) | A plain Ceph warning (`HEALTH_WARN`). |
| **Degraded** (red) | Some data groups are unhealthy, or an OSD or a monitor is down. |
| **In error** (red) | Ceph is in error (`HEALTH_ERR`). |

- The raw capacity ring turns orange at 75% and red at 85%, the thresholds of [Health](sante.md#ceph). A marker shows 80%.
- Each alert gives its code on hover and Ceph's own message under **details**.
- A slow OSD is named with its node and its latency. Check its disk (SMART), and take the OSD out if it stays slow.
- A **muted** alert (`ceph health mute`) is greyed out and counted nowhere. If a rule of [Health](sante.md#ignorer-une-alerte) ignores an alert, **See the rule** opens it.

### Mixed Ceph versions {#versions-melees}

When a node has an older version than the others, a banner names it and offers **Align** (Ceph admin).

- {app} installs the node's Ceph packages through the SSH key, then restarts its daemons [one by one](#redemarrer-ceph).
- The operation is refused before any package if Ceph is not healthy, if a monitor is out of quorum or if Ceph cannot say that its daemons can stop.
- The `noout` set by **Align** is removed at the end. One set by someone else stays.
- Aligning can also be scheduled in Tools › Action planner, Cluster target. The nodes that are behind are then handled one after the other.

## Act on an OSD {#osd}

An OSD is the service that manages one Ceph disk. *up* means that it runs, *in* that it holds data. This section covers the actions on an OSD, troubleshooting it, adding disks and encrypting the network.

1. Open the **OSD** tab.

   ![The OSD list](../images/ceph-4-en.png)

2. Click the row icon: **Restart**, **Stop** (or **Start** if the OSD is stopped), **Take out** (or **Put back in** if it is out), **Recreate**, **Remove**.

3. In the window, read Ceph's state: **Ready**, or **Not ready** with all the reasons (button greyed out).

   ![Recreate an OSD](../images/ceph-6-en.png)

4. Arm the datacenter, then run. For **Remove**, retype the OSD name.

An OSD that is *down* but still *in* means one copy fewer. Ceph takes it out by itself after 10 minutes, unless `noout` is set. A latency far above the others (50 ms and more, in red) often betrays a tiring disk.

### What each action does {#gestes-osd}

- **Restart** restarts the OSD only, not the node. Like **Start**, it lifts the systemd block and waits for the OSD to come back. It also sets `noout` in the meantime. It is refused if Ceph judges the stop risky, except for an OSD that is already down.
- **Stop** does not pause rebalancing: after a few minutes, Ceph takes the OSD out and copies its data again. For a short intervention, prefer node maintenance.
- **Take out** keeps the OSD running, but Ceph copies its data to the others. **Put back in** returns it to the cluster.
- **Recreate** drains the OSD, deletes it and recreates it on the same disk, which is **wiped**.
- **Remove** drains the OSD then deletes it. Its disk is **wiped** and nothing is recreated.

### When an action is refused {#refus-osd}

- **Take out** is refused if a pool would keep fewer copies or running OSDs than its `min_size`, if the other OSDs would exceed `nearfull`, or if the pools cannot be read. OSDs that are already down count.
- **Recreate** and **Remove** are refused if Ceph is not healthy, if `nobackfill`, `norecover` or `norebalance` is set, or if the other OSDs would exceed `nearfull` (85%). A single OSD that is down can still be handled.
- **Recreate** is also refused if the disk carries several OSDs, or a separate DB or WAL.
- Proxmox reserves deleting and creating an OSD to root@pam. {app} therefore goes through the node's [SSH key](integrations.md). Without it, you run two commands yourself, given to copy, and {app} notices the result.

### Stopped OSD or monitor out of quorum {#osd-arrete}

{app} reads the cause on the node and shows it in plain words: quorum not there yet, too many restarts, missing disk or key refused, for example.

- **Unblock and restart** (OSD) or **Restart the monitor** waits for the quorum, lifts the systemd block and restarts the daemon. The operation then follows the rebuild until `HEALTH_OK`.
- The script of the node's [SSH key](integrations.md#cle-ssh-de-maintenance) must be up to date. Otherwise the answer is “SSH key not ready”.

### Inconsistent Ceph configuration {#config-incoherente}

Before configuring Ceph, adding disks, or restarting, recreating, removing or unblocking an OSD, {app} compares the monmap, `ceph.conf`, the `/var/lib/ceph` folders and the services of each node.

If it finds a gap, the action waits and each gap offers its repair. When `ceph.conf` is rewritten, the old one is kept in `/var/lib/ceph/wilco-ceph.conf.<date>`. **Go ahead anyway, on my own responsibility** runs the action despite the gap, and the audit log notes it.

### Add disks {#ajouter-des-disques}

1. In the **OSD** tab, click **Add disks**.

   ![Add disks](../images/ceph-8-en.png)

2. Check the free disks of each node (they will be **wiped**), verify the class (detected by default) and the encryption.

3. Arm, then run. Each disk gets one OSD, one at a time, and everything stops at the first failure.

- The button is greyed out, with the reason, when there is no free disk, when Ceph is not healthy or when it is in maintenance.
- **DB disk** and **WAL disk** are optional. They place the database and the journal of the OSDs on a fast disk that has the same name on each node (`/dev/nvme0n1`). It cannot be a checked disk.
- An **orphan OSD** is a disk marked `osd.N` that the cluster no longer knows. In the Storage tab of the node, **Wipe** makes it usable again, after you type the disk name. It is refused if the OSD is still in the cluster.

### Encrypting the disks {#chiffrement-disques}

- The encryption of a new OSD is **Hardware (SED)**, **Ceph (dm-crypt)** or **None**.
- **Hardware (SED)** requires every checked disk to have its SED enabled. It is never chosen by default, and you must confirm that each disk locks at power off.
- The **Encryption** column of the OSD list says *SED enabled*, *SED possible (Opal)*, *dm-crypt (Ceph)*, *none* or *unknown*.

### Encrypted network {#reseau-chiffre}

The header says whether the Ceph network is encrypted, partly encrypted, not encrypted, or whether encryption is preferred without being enforced. A click opens **Encrypt the Ceph network**.

- Proxmox cannot write this setting. The window therefore gives the commands to run as root on a node (`ceph config set global … "secure crc"`).
- {app} restarts no daemon: each one takes the setting at its next restart. The window then gives the commands that enforce “secure” alone.
- Encryption costs a little CPU.

## Restart Ceph on a node {#redemarrer-ceph}

This action restarts the Ceph daemons of a node one by one, without rebooting the node or touching the VMs. You find it in Tools › Ceph, and it needs the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance).

1. Choose the node. For each family of daemons, the window says whether Ceph accepts the stop, refuses it, or whether a safe stop could not be checked.
2. Read the order: monitor, manager, OSDs by number, then MDS. It is the order of a Ceph upgrade.
3. Arm, then click **Restart Ceph**. `noout` is set during the operation.

- Before each daemon, {app} asks Ceph whether it can stop. A “no” is asked again until the `ceph.osd.retour` delay, then the operation stops. An unreadable answer counts as “no”. Ceph has no such question for the manager.
- Each daemon must be back, with healthy PGs, before the next one. A failed step stops the rest.
- An active MDS first hands over to a standby. Without a standby it is not restarted, because CephFS would stop.
- It is refused if Ceph is not healthy, if a monitor is out of quorum, if the node has no daemon, without a key, or during a maintenance or another Ceph operation.
- It is also refused while `noup` or `nodown` is set, because a restarted daemon would not come back. The rule applies to **Align** and to the maintenance of a node that restarts. For adding OSDs, the flags are `noup` and `noin`.
- The `noout` set by the operation is removed at the end, even after a failure, or at startup if {app} restarted in the meantime. If Ceph cannot be read or if production is not armed, it stays, and Health offers **Remove noout**.

## Make room {#faire-de-la-place}

Use this window when OSDs, a pool or a monitor's disk are too full. It first shows what takes the room, then offers actions. Open it with **Clean up** on a space alert of [Health](sante.md), the tile in Tools › Ceph or **Ceph ▾** on a node's page.

1. Read the **Diagnostics**, which change nothing. **Who takes the room** details each pool on click: images, RBD trash, quota and old snapshots. For the monitors, you see their disk and the size of their store.
2. Click **See the gestures** and check the ones you want. Nothing is checked by default, and each line states its risk.
3. Arm the datacenter, then click **Clean up**. At the end, Ceph is read again and the window says what remains.

- **Empty the RBD trash** of a pool is **permanent**. Images still protected by their delay stay.
- **Rebalance** turns on Ceph's balancer (`upmap` mode), with I/O while the data moves. It needs a healthy Ceph and `luminous` clients or newer.
- **Compact the store of monitor** and **Clean the old logs** (system journal and apt cache) act on the monitor's node.
- **Old snapshots** are only listed. Delete them from the page of each VM.
- An action that is no longer useful at launch time is refused.
- {app} never raises the `nearfull` threshold: it would push back the alert, not the failure.

## Spread over several sites {#sites}

Spread the copies over your sites so that losing one of them does not take every copy of a piece of data. Sites and zones are also used by maintenance [zone by zone](outils.md#zone-par-zone).

1. In the **OSD** tab, click **Sites** (greyed out if Ceph is not healthy).

   ![Sites](../images/ceph-7-en.png)

2. Give each node's site (letters, digits, `-`, `_`, `.`; 64 at most). Its disks follow. A **zone** (room, rack) is optional.

3. Choose the number of copies according to the number of sites, click **Diagram** to see the build, then run.

### Choosing the number of copies {#copies-par-site}

| Choice | If a site is lost | Cost |
|---|---|---|
| Two sites, **3 copies: 2 + 1** | If it is the site with 2 copies, writes stop. Nothing is lost. | Same space. |
| Two sites, **4 copies: 2 per site** | Everything continues. | 33% more space, and at least 2 nodes per site. |
| Three sites or more, one copy per site (3 at most) | Writes continue. | Depends on the number of copies. |

If all the nodes have a zone, the 2 copies of a site go to 2 zones.

### What the operation does {#operation-sites}

- {app} places the nodes in their site, creates the rule (`wilco_sites_1`, `wilco_sites_2` or `wilco_sites_2z`) and applies it to each replicated pool. Copying the data again can take hours.
- A pool limited to a disk class keeps its class (rule `…_ssd`).
- The minimum number of copies to write is never raised to the number of copies. With 2 copies on 3 sites or more, it stays at 1: losing a site does not freeze writes.
- If you go back to one site or to none, the pools first return to a per-node rule, then the nodes move.
- It is refused if Ceph is not healthy, if `norebalance`, `nobackfill` or `norecover` is set, or without an SSH key.
- Afterwards, the OSD tab is grouped by site and by zone. Each pool carries the badge **N sites** or **only one site possible**.

### A hand-made map or rule {#sites-a-la-main}

- {app} also reads your own CRUSH map. The site is the `datacenter` level, otherwise the first level under the root. The zone is the `room` level, otherwise the next level.
- Your rule spreads properly if it can never put two copies in the same site. Otherwise [Health](sante.md#ceph) reports it and **Set up** spreads the pools concerned.
- **Set up** handles one pool at a time by default. The next one starts when Ceph is clean again, or if it has moved nothing after `ceph.sites.prise-regle`. Everything stops on `HEALTH_ERR` or inactive PGs.

## Pools: autoscaler, quota, check {#pools-gestes}

The **Pools** tab lets you keep a suitable number of PGs, limit the size of a pool and verify its data.

1. Open the **Pools** tab.

   ![The pools](../images/ceph-9-en.png)

2. Fix a pool's PGs in orange (“32 → 64”, [rule](rapports.md#ceph-et-placement-groups)) with **Apply**. A big increase goes in steps, shown underneath.

3. Set the pool's **Autoscaler** (**Enabled**, **Warn only**, **Disabled**), its **Quota**, or click **Check**.

- **Quota** takes a size in GB, and 0 removes it. It counts the data before replication. It turns orange at 80% by default, then red at 100%: Ceph then refuses writes. It needs the SSH key.
- **Check** reads all the copies of the pool again (deep scrub).

## Create a pool or a CephFS {#nouveau-pool}

A pool holds VM disks or objects, a CephFS holds files. This section goes from creation to deletion.

1. In the **Pools** tab, click **New pool** (or **New CephFS**).

2. Fill in the window: name, use (**RBD**, **CephFS**, **RGW**), copies (3 by default, at most the number of nodes with OSDs) and **Add to Proxmox storages** (RBD). An impossible choice is refused as you type.

   ![New Ceph pool](../images/ceph-11-en.png)

3. Arm, then run.

### Advanced settings of a pool {#reglages-pool}

- You can change the minimum number of copies to write (2), the autoscaler, the CRUSH rule, the starting PGs (128) and the target size.
- The minimum cannot exceed the number of copies. The CRUSH rule must be able to place every copy: it counts one copy per node, room or site that has OSDs in service.

### New CephFS {#nouveau-cephfs}

- The name is `cephfs` by default. {app} creates the `name_data` and `name_metadata` pools and, if you ask for it, the storage.
- A free metadata server (MDS) is needed. If there is none, {app} creates one per checked node, two by default.
- If the CephFS fails, the servers created stay, harmlessly. Run it again: creation resumes at the CephFS.

### Edit or destroy {#modifier-pool}

- **Edit the pool** (pencil) changes the copies, the minimum to write, the target ratio, the autoscaler and the rule. The name does not change. The window warns you if the copies go down and says how much data moves.
- The minimum to write cannot be raised to the number of copies from 2 copies up: the slightest failure would freeze writes.
- A new rule is refused while Ceph is not healthy, if it is not of the pool's type or if it cannot place every copy.
- **Destroy** (bin) asks for the name. It is refused for an internal pool, a pool of a CephFS, a pool that holds VM disks and a CephFS still declared as a storage. It is also refused if another datacenter uses it, or if its storages cannot be read.
- For an empty pool, you can **Also remove the related storage**. Proxmox requires destruction to be allowed: {app} allows it through the SSH key for the time of the action. If a restart cuts the action, [Health](sante.md) says that destruction is still allowed and offers **Forbid again**.

## CRUSH rules {#regles-crush}

A CRUSH rule tells Ceph where to place the copies of a pool: one copy per node, per room or per site, under a root, on all disks or one class only (ssd, hdd). This section shows how to create one and give it to a pool.

1. Open the **CRUSH rules** tab. Each line says a rule in plain words and the pools that use it. A multi-step rule has to be read in Ceph. The list exports to CSV.

   ![The CRUSH rules tab](../images/ceph-12-en.png)

2. Click **Create a rule**: give the name, the root, the level (one copy per) and the disks. Arm, then run.

   ![New CRUSH rule](../images/ceph-13-en.png)

3. Then pick the rule in **New pool** or **Edit the pool**. Only those of the pool's type are offered. Changing the rule of a pool moves its data.

- **Edit** (pencil) works for a simple replicated rule, except Ceph's default one (`replicated_rule`) and those of the sites. {app} creates the new rule, moves the pools to it one by one, then removes the old one.
- Editing needs a healthy Ceph if pools move. It is refused if the rule cannot place every copy of a pool.
- A failed step stops everything without touching the rest. **Fixed, try again** resumes there. If the edit was interrupted, use **Edit** again with the same choices.
- **Delete** (bin) is refused for the default rule and while a pool uses the rule.
- An erasure coding rule is created in Ceph, not here.
- These actions go through the maintenance SSH key, because Ceph reserves them to root.

## Ceph maintenance and flags {#maintenance-ceph}

Before working by hand, for example to stop a node or change a disk, put Ceph in maintenance so that it does not move the data. This section also explains the flags that are then set.

1. At the top of the page, click **Ceph maintenance**.

   ![Put Ceph in maintenance](../images/ceph-5-en.png)

2. Arm the datacenter, then confirm: `noout` (a stopped disk stays in the cluster) and `norebalance` (no rebalancing) are set.

3. When the intervention is over, click **End the maintenance** in the **Ceph in maintenance** banner: the flags that were set are removed.

- If `noout` was already set before the maintenance, {app} asks you whether to keep it or remove it. Without an answer within 60 s (`ceph.pause.noout-question.attente`), it is **kept** and the audit log notes it. Closing the window sends nothing.
- Maintenance is refused during another Ceph operation.
- [Node maintenance](outils.md#maintenance-dun-noeud) and the [full shutdown of the cluster](datacenters.md#operations-du-cluster) set and remove their flags by themselves.

### Flags {#flags}

The **Flags** tab says “No flag set” when all is normal. **Remove** takes a flag off, **Set the flag** adds one, one at a time. Each action requires arming.

![The Flags tab](../images/ceph-10-en.png)

- `noout` is set in maintenance and removed right after.
- `norebalance`, `norecover` and `nobackfill` suspend putting the data back in order.
- `noscrub` and `nodeep-scrub` suspend the checks.
- `pause` freezes all I/O.

## Clear past events {#effacer-evenements}

After an intervention, Ceph keeps alerts that no longer mean anything. This action puts them away, without deleting anything and without touching the current alerts.

1. In **Alerts**, click **Clear past events**: the window lists the alerts; **View the commands** shows the exact commands.

2. Arm, then run.

- Past crashes (`RECENT_CRASH`) are archived, only those shown.
- A slow disk, a slow network or reads to redo (`BLUESTORE_SLOW_OP_ALERT`, `OSD_SLOW_PING_TIME_BACK/FRONT`, `BLUESTORE_SPURIOUS_READ_ERRORS`) are muted for 24 h, an adjustable duration. The alert comes back if the problem happens again.
- These are never cleared: a slowness in progress (`SLOW_OPS`), an OSD down or out, degraded, inactive or incomplete PGs, a full disk and `HEALTH_ERR`.

## Placement groups {#placement-groups}

Ceph splits each pool into placement groups (PGs). This tab shows their state, the progress of a rebuild and the client I/O. The table tells you which states are urgent.

| State | Meaning |
|---|---|
| `active+clean` (and `+scrubbing`, `+snaptrim`) | Normal. |
| `degraded`, `undersized` | Fewer copies than planned. |
| `recovering`, `recovery_wait` | Rebuilding, or waiting. |
| `remapped`, `backfilling`, `backfill_wait` | Data being moved. |
| `peering` | Normal if it does not last. |
| `inactive`, `incomplete`, `stale`, `down` | Unreachable: VM I/O blocked. Urgent. |

Under the table, the page lists the PGs that Ceph names in its alerts:

- A **damaged** PG (`PG_DAMAGED`) offers **Repair** (`ceph pg repair <id>`).
- A PG **not checked in time** (`PG_NOT_DEEP_SCRUBBED`) offers **Check**. It is refused if `noscrub` or `nodeep-scrub` is set.
- Both require arming and an up-to-date SSH key on an online node.

## Raw capacity {#capacite-brute}

Raw capacity counts every copy: with 3 copies, one byte of data takes three. Here are Ceph's thresholds and their effect. They apply **per OSD**:

| Threshold | Default | Effect |
|---|---|---|
| `nearfull` | 85% | Warning (`OSD_NEARFULL`). |
| `backfillfull` | 90% | No more rebuilding towards this OSD. |
| `full` | 95% | Writes blocked. |

- The fullest OSD reaches these thresholds before the average. `ceph osd dump | grep ratio` shows them.
- **Max available** is the room still free for your data, before replication (`MAX AVAIL` of `ceph df`).

## Monitors and managers {#moniteurs-managers}

These services hold no data, but Ceph depends on them. A **majority** of monitors in quorum is essential, for example 2 of 3. Without a manager, there are no more metrics or autoscaler.

## Health {#sante}

You do not need to watch this page all the time. [Health](sante.md#ceph) takes up its alerts, the OSDs out of service, the capacity and the flags, and each point leads here.

## CLI equivalent {#equivalent-cli}

These commands, to run on a node, give the same information as the page. They are there to check or to learn. You find them again at the bottom of the page and under **CLI equivalent**.

| Command | What it shows |
|---|---|
| `ceph -s` | Full status. |
| `ceph health detail` | Active checks. |
| `ceph df detail` | Raw capacity and per pool. |
| `ceph osd df tree` | OSDs per node. |
| `ceph osd perf` | OSD latencies. |
| `ceph osd pool ls detail` | Pools: `size`, `pg_num`, CRUSH rule. |
| `ceph osd pool autoscale-status` | Autoscaler targets. |
| `ceph osd crush rule dump` | CRUSH rules: starting bucket and device class. |
| `ceph quorum_status -f json-pretty` | Monitors and quorum. |
| `ceph mgr stat` | Active manager and standby managers. |
| `ceph pg stat` | PG distribution by state. |
| `ceph osd dump \| grep flags` | Flags set. |
| `ceph osd ok-to-stop <id>` | Ceph says whether these OSDs can stop without making data unavailable. |
| `ceph mon ok-to-stop <name>` | Ceph says whether this monitor can stop without losing the quorum. |
| `ceph mds fail <name>` | The active MDS hands over to a standby MDS. |
| `pvesh get /nodes/<node>/ceph/status` | The same read through the Proxmox API, as this page does. |

## Common messages {#messages-frequents}

Look up here the code shown when you hover over an alert. Each message is explained, with what {app} offers and the commands to run on the node if you prefer to act by hand.

### OSD_DOWN

**Some OSDs are stopped.** `OSD_HOST_DOWN` concerns a whole node. {app} gives the cause and offers **Unblock and restart** ([details](#osd-arrete)).

- By hand, look at `systemctl status ceph-osd@<id>`, `journalctl -u ceph-osd@<id> -n 100` and `smartctl -a /dev/<disk>`, then run `systemctl start ceph-osd@<id>`.
- If the disk is dead, run `ceph osd out <id>`, let Ceph rebuild, then replace the disk.

### OSD_NEARFULL, OSD_BACKFILLFULL, OSD_FULL

**Some OSDs exceed 85, 90 or 95%.** At `full`, writes are blocked. [Make room](#faire-de-la-place): delete useless snapshots and disks, empty the trash (`rbd trash ls <pool>`). You can also add OSDs, rebalance (`ceph balancer status`) or review the PGs ([Ceph report](rapports.md#ceph-et-placement-groups)).

### PG_DEGRADED

**Some copies are missing** and Ceph rebuilds them by itself. If nothing moves, check the `norecover` and `nobackfill` flags, and the stopped OSDs.

### PG_AVAILABILITY

**Some PGs are inactive**: the VMs have no more I/O. It is urgent. Restart the OSDs, then look at `ceph pg <pgid> query`.

### PG_DAMAGED, OSD_SCRUB_ERRORS

**Some copies are not identical.** Look at `rados list-inconsistent-obj <pgid> --format=json-pretty` and check the disk. Then click **Repair** in the Placement groups tab (`ceph pg repair <pgid>`).

### POOL_TOO_FEW_PGS, POOL_TOO_MANY_PGS

**The number of PGs of a pool (`pg_num`) is far from the target.** See the [Ceph report](rapports.md#ceph-et-placement-groups), or enable the pool's **Autoscaler** in the Pools tab (`ceph osd pool set <pool> pg_autoscale_mode on`).

### Configuration gaps {#ecarts-de-configuration}

- **`monitor address '…' already in use`**: remove the extra section and address from `ceph.conf`.
- **`ceph manager directory … already exists`**: the step is done if the manager runs. Otherwise, restart it.
- **Monitor in the monmap but stopped**: click **Remove from the monmap then recreate**. The quorum is checked first.

### OSDMAP_FLAGS

**Some flags are set.** This is normal during maintenance. Remove them afterwards with the button of the alert, or `ceph osd unset <flag>`.

### MON_DOWN

**A monitor is out of quorum.** {app} gives the cause and offers **Restart the monitor** ([details](#osd-arrete)). By hand, look at `systemctl status ceph-mon@<name>`, the network and the space in `/var/lib/ceph/mon`.

### MON_CLOCK_SKEW

**The clocks have drifted** by more than 0.05 s. Look at `chronyc tracking` and `chronyc sources`.

### MON_DISK_LOW

**A monitor's disk is almost full**: less than 30% free, critical under 5%. The system partition has to be freed.

- In [Health](sante.md), **Free the monitor disk** reduces the journal, empties the apt cache, removes unused packages and compacts the monitor store. Only the nodes named are handled, and nothing else is deleted.
- Ceph is then read again for 60 s by default. “Still under the threshold” shows if the monitor stays low after that delay.

### MGR_DOWN

**No manager is active.** Run `systemctl start ceph-mgr@<name>`, or create one in Proxmox (*Ceph › Monitor*).

### SLOW_OPS

**Some requests take more than 30 s**, because of a disk or the network. Compare the latencies of the OSDs, then look at `ceph daemon osd.<id> dump_ops_in_flight`.

### RECENT_CRASH

**A daemon crashed.** Look at `ceph crash ls` and `ceph crash info <id>`. Once you understand the cause, [clear the event](#effacer-evenements) or run `ceph crash archive <id>`.

### PG_NOT_SCRUBBED, PG_NOT_DEEP_SCRUBBED

**Some checks are late**: the cluster is under load, or `noscrub` was left set. **Check**, in the Placement groups tab or on the pool, runs a deep scrub.

### POOL_NO_REDUNDANCY

**A pool has a single copy.** **Go to 3 copies**, in [Health](sante.md), does it in the safe order: 3 copies with a minimum of 1, wait for the copies, then a minimum of 2. By hand:

```sh
ceph osd pool set <pool> size 3
ceph osd pool set <pool> min_size 1
# once Ceph is back to HEALTH_OK
ceph osd pool set <pool> min_size 2
```

A minimum of 2 set too early blocks the VMs of the pool until the copy ends. {app} refuses without 3 nodes with an OSD in service, or without enough room.

## Required rights {#droits}

Your rights in {app} and those of the Proxmox token both count.

- To read the page, you need “See the infrastructure” on everything or on the whole datacenter ([Permissions](droits.md)). The token needs `Sys.Audit` on `/` ([First steps](premiers-pas.md)).
- To act, you need “Node maintenance”. Restarting or recreating an OSD also requires `Sys.Modify` on `/` for the token.
