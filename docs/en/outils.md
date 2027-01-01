# Tools {#outils}

The **Tools** page brings together the operations work you would otherwise do by hand or with a script: looking after a node, spreading the load, acting on many VMs at once, scheduling backups. Each tool is an assistant in three stages, **1 Prepare**, **2 Check**, **3 Run**. Here you will find how to use them, then one section per tool.

![Tools](../images/page-outils-en.png)

## At a glance {#en-resume}

- **[Node maintenance](#maintenance-dun-noeud)**: update, reboot or [evacuate](#evacuer-un-noeud) a node without interrupting its VMs.
- **[Rebalance the RAM](#reequilibrer-la-ram)**: spread the VMs between the nodes, or [give unused RAM back](#liberer-la-ram) to the hosts.
- **[Bulk VMs](#changer-le-cpu)**: change the CPU, apply [firewall rules](#profils-de-pare-feu), enable the [agent](#agent-invite) or [put under HA](#mettre-les-vm-sous-ha) several VMs at once.
- **[Backup planner](#planificateur-de-sauvegardes)**: see, shift and check the scheduled backups.
- **[Action planner](#planificateur-dactions)**: schedule a sequence of actions, once or repeatedly.
- **[Ceph](#gestes-ceph)**: install Ceph and run its actions from a single tile.
- **[Danger zone](#zone-dangereuse)**: remove a node from the cluster for good.

## Run a tool {#lancer-un-outil}

All tools are run the same way. The example in the pictures is the RAM rebalancing. The number of steps varies slightly from one tool to another.

1. Open **Tools** in the **Infra** menu.

   ![The node tools](../images/outils-1-en.png)

2. Click the tile of the tool. A red triangle marks the tools that migrate, stop or move.

   ![The bulk VM tools](../images/outils-2-en.png)

3. Choose the **datacenter** (chosen for you if there is only one), then what the tool asks for: node to empty, source storage, etc.

   ![The three steps](../images/outils-3-en.png)

4. Set the **Options**, including **In parallel**, then click **See the preview**.

5. Read the **preview**: it says what will be done VM by VM, and why some are excluded. It changes nothing.

   ![Rebalancing preview](../images/outils-13-en.png)

6. Arm the datacenter, then click **Run**. An **operation** opens, followed step by step.

## Good to know {#bon-a-savoir}

- The tiles are arranged in groups: **Nodes**, **Bulk VMs**, **Schedule**, **Optimisations** and **Danger zone**.
- The **Ceph** tile of the **Nodes** group brings together every Ceph action: Configure Ceph, Restart Ceph, Repair / consistency, Pause, OSD, Pools and quotas, Make room, Maintenance by zone ([details](#gestes-ceph)).
- Seeing the preview needs the “See the infrastructure” function, and running needs “Batch tools” ([Permissions](droits.md)).
- An account limited to pools or VMs has only four tools, on **its** VMs only: **Align autostart**, **Fix the system of Linux VMs**, **Fix the cloud-init drive** and **Move the disks** ([Permissions](droits.md#perimetre-vm)).
- **Origin**, on the page of an operation, opens the assistant again, already filled in, on the preview.

## The operations {#les-operations}

Once started, a tool becomes an operation that you follow live. This section explains how it runs and what its result means.

- **One bulk action at a time per cluster**: maintenance, evacuation, bringing a node back, rebalancing, full shutdown, adding or removing a node, grouped migration from the Inventory. The others are refused in the meantime, with a link to the operation in progress.
- **In parallel** never goes beyond the maximum of the [Settings](parametres.md).
- A failure does not stop the other steps. The operation then ends as “Partial failures”, or as “Error” if nothing succeeded.
- The step of a **VM under HA** is only **OK** when the VM runs on the target. It fails if nothing starts within 3 minutes, or after one hour.
- **Stop** starts no further step. Those in progress run to their end.
- The page of the operation shows the [subtasks and manual actions](taches-audit.md#sous-taches-et-actions-manuelles). The history is in the Tasks page, Operations tab.

## Node maintenance {#maintenance-dun-noeud}

Use this tool to update or reboot a node without interrupting its VMs. It empties the node, updates it, reboots it and brings the VMs back, in **a single operation**. The [updates report](rapports.md#mises-a-jour) says which node needs it.

1. Click **Node maintenance** in **Tools**, or **Update packages** on the [node page](datacenters.md#fiche-dun-noeud).

2. Choose the **datacenter**, then the **server** or **The whole cluster**. With the whole cluster, the servers go one after the other and the first failure stops the rest.

3. Choose the **action** among the six cards ([details](#actions-maintenance)).

   ![The six actions](../images/outils-4-en.png)

4. Check the **timeline** and the settings. A ticked step can go from the lightning bolt (**automatic**) to the hand (**by hand**): the operation then waits for **Start the step**.

   ![The maintenance timeline](../images/outils-5-en.png)

5. Answer the choices under **To decide**: VM that cannot leave, not enough room, stopped VMs.

   ![To decide](../images/outils-6-en.png)

6. Read **Where the VMs go**: one block per target, with a RAM bar before and after. A click on a node excludes it from the plan.

   ![Where the VMs go](../images/outils-7-en.png)

7. Click **Test without changing anything**, then **Run** (or **Test, then launch**).

   ![Checks and launch](../images/outils-8-en.png)

### The six actions {#actions-maintenance}

| Card | What it does |
|---|---|
| **All** (“Update, then reboot” when packages are waiting) | The whole cycle: evacuate, update, reboot, bring the VMs back. |
| **Update only** | Updates in place, without evacuating or rebooting. The VMs stay. For a single package: [Vulnerabilities](rapports.md#failles-hote). |
| **Reboot** | Evacuates, reboots and brings the VMs back, without an update. |
| **Evacuate** | Empties the node and checks that it is empty, without updating it. |
| **Node already empty** | Does the maintenance without evacuating. |
| **Bring back** | Brings the evacuated VMs back. |

With **The whole cluster**, **Maintenance rehearsal** empties each server then brings its VMs back, without an update or a reboot. It is used to test the distribution. A server that is already up to date is marked “skipped”.

### What is done, in order {#operations-a-cocher}

All the steps are ticked, except **Stop**. {app} also ticks those another step depends on: the node is evacuated before an update or a reboot (except with **Update only**), **Check** follows **Prepare** and **Stop**, and **Leave maintenance** follows **Put in maintenance**.

1. **Checks**: they are done again at launch ([what prevents the launch](#refus-maintenance)).
2. **Prepare**: {app} sets `noout` on Ceph and pauses, until **Check**, the backups of this node planned within 12 hours (`maintenance.sauvegardes.*`). If Ceph is unreadable, you choose **Retry**, **Continue without the Ceph guards** or **Stop the maintenance**.
3. **Evacuate**: every VM that can migrate leaves, HA included. If the target of the plan no longer has the room, the VM goes to the freest node. A migration is tried 3 times. **A node that is not empty is never rebooted, nor updated**, except with **Update only**.
4. **Put in maintenance**: the node goes into HA maintenance through the [SSH key](integrations.md#cle-ssh-de-maintenance), or through a guided action. This never happens while a VM under HA is still running on it.
5. **Update**: through the SSH key, **Semaphore**, the Proxmox console or **by hand**. A failure becomes a manual action. Past the time limit, “Done” is refused while apt is still running. Through the SSH key, old kernels are purged if /boot lacks room, never the running one, the newest or the pinned one (`maintenance.noyaux.purger`).
6. **Reboot** or **Stop**: refused while packages are being installed on the node, even started by hand or by another tool (seen through the SSH key, with an up-to-date script). The operation waits for the node to be back in the cluster. After a stop, it is up to you to power it on again. With an iDRAC card, the output shows the screen of the server.
7. **Check**: the node must be online and Ceph in `HEALTH_OK`, with its PGs `active+clean`. {app} then removes its `noout` and turns the backups on again.
8. **Leave maintenance**: the node leaves HA maintenance.
9. **Bring back**: the evacuated VMs return, those shut down start again, and a local disk that went elsewhere returns to its storage. If the RAM reserve refuses a VM, you choose **Bring back anyway** or **Leave it where it is**.

### What prevents the launch {#refus-maintenance}

- Another maintenance, a bulk action, a Ceph operation or a backup (`vzdump`) is in progress.
- The quorum is at risk, for example with 2 nodes without a QDevice. If the QDevice is unreadable and the answer depends on it, it is a warning.
- Ceph has an OSD out of service, PGs that are not `active+clean`, or it is in `HEALTH_ERR`.
- The other nodes do not have enough RAM.
- The token lacks `Sys.PowerMgmt` on the node (reboot, stop) or `Sys.Modify` on `/` (`noout`).
- A network change is prepared and not applied on a node to reboot or stop, or its network cannot be read ([Node network](datacenters.md#reseau-du-noeud)).

If the obstacle is temporary, such as a backup, **Run** turns on by itself as soon as it ends. A scheduled maintenance is retried for an adjustable time.

### Quorum and Ceph guard {#garde-quorum-ceph}

- If the cluster would not hold without the node, the step **waits** and continues by itself as soon as all is well.
- It stops waiting after 2 deteriorations, after 30 minutes, or if the quorum would not hold. It then warns the requester and the administrators, and the rest waits for a decision.
- Before a reboot or a stop, it also asks Ceph, through the SSH key, whether the OSDs and the monitor of the node can stop (`maintenance.ceph.arret-sur`). Without the key, the step notes “Safe stop not checked” and the other checks decide.
- The **active MDS** of the node first hands over to a standby MDS, so that CephFS does not pause (`maintenance.ceph.mds-bascule`). Without a standby, the step says so and the maintenance goes on.

### The choices during maintenance {#choix-maintenance}

**The VMs that raise a question**

- **VMs that cannot migrate** (local disk, PCI or USB device, mounted CD): choose **Move** or **Shut down** (the VM is powered on again at the return). The maintenance does not start without an answer when the node has to reboot or stop. If it stays on, you can also **Leave** the VM on it.
- **VMs on local disk**: **Migrate** takes longer but has no downtime, and it is the default up to 100 GB (Settings). Otherwise, choose **Shut down**. A stopped VM may ask for a shared **arrival storage**, if no node has the same type of storage.
- **Stopped VMs**: choose **Migrate** (default) or **Leave on the node**.
- **Snapshots in the way**: for each VM or container, the analysis asks what to do: **Move** (deletes the snapshots), or **Shut down** (snapshots kept). Without an answer, the operation asks again. Only those named by the window are deleted. If another one was taken since, all are kept and the VM stays in place, with the reason.
- **Running VMs** (partial maintenance): choose **Migrate**, **Shut down** or **Leave it running**. If a VM gets stuck along the way, you can also ignore it: it stays on and the maintenance continues.

**The RAM**

- **Not enough room**: beyond 95% of RAM (`maintenance.ram.plafond-question`), one question is asked per VM: **Try anyway**, **Leave it to HA** or **Shut down**. Without an answer within 15 minutes, a VM under HA is left to HA and any other is shut down.
- **99% guard** (`maintenance.ram.garde-fou`): no migration starts if it would put the arrival node beyond it, even with “Try anyway”. {app} then asks again for that VM.

**Shutting down VMs**

- If a VM is still on just before the update, choose **Migrate the VMs (retry)**, **Force the stop**, **Leave this node alone, go to the next one** or **Stop the maintenance**. **Force the stop** stops only the VM shown, if it is still on that node.
- {app} shuts down, moves and powers on a VM only if its number still refers to the machine seen at launch, even after **Resume**. Another machine under that number, even with the same name, is left alone and the step names it. A VM that was only renamed stays the same. A container without a network card is checked by its name, its type and the task history.

**After a failure or a stop**

- If a blocking step fails, the rest is suspended and the requester is warned. Choose **Fixed, try again**, **Continue anyway** or **Stop**. A reboot that is tried again first goes through the quorum and Ceph guard.
- **Skip** leaves a VM or a disk where it is, without a failure.
- **Resume**, on the page of the operation, restarts a maintenance that stopped before the end. The completed subtasks stay.
- If you do not resume, do the **Cleanup to do by hand** (`ceph osd unset noout`, end of HA maintenance), or run the **Bring back** action, which takes care of it. {app} removes only the `noout` it set, even if the maintenance was cut while setting it. Someone else's stays.

### Migration plan (The whole cluster) {#plan-migration}

The plan shows one column per server, the RAM after each step and a verdict: feasible, reserve dipped into or impossible at step N.

- An impossible plan greys out **Run** and gives the reason. **Shut it down during step N** offers to shut down the VM that has no room.
- Drag a card to change the order. **Proposed order** restores it, with the HA master last.
- **Don't bring VMs back between servers** is faster. They return afterwards with **Bring back**.
- The **maintenance ceiling** is 95% by default (Settings). It is never below the Health threshold of the datacenter, nor beyond its critical threshold. The calculation counts the allocated RAM of the VMs.
- A node without KVM is never a target. A VM under HA that the plan leaves is moved by HA, never shut down.
- **Updates** lists the packages and their changelog. If a reboot is needed but not requested, **Schedule a reboot** offers it.

### Zone by zone {#zone-par-zone}

With **The whole cluster**, **Zone by zone** reboots together the servers of one Ceph zone ([Spread over several sites](ceph.md#sites)). There is then only one wait and one Ceph recovery per zone.

- The button only appears if a zone has at least two servers to handle, and never with **Maintenance rehearsal**. **Maintenance by zone** (Tools › Ceph) opens the assistant with this option on, if it is possible.
- Only the reboots go **together**. The rest is done one server at a time. No VM goes to a server of its own zone, and none returns before the whole zone is back.
- Before the launch, each zone shows **together** or **node by node**, with the reason. If this verdict has changed at launch, nothing is started and the plan is updated.
- A zone goes **node by node** if the quorum would not hold, if Ceph refuses the stop or does not answer (through the [SSH key](integrations.md#cle-ssh-de-maintenance)), if there is not enough RAM to empty it at once, or if it holds every entry point of {app}.
- Just before the reboots, a guard reads everything again for the whole zone. If it fails, no reboot of the zone is sent, even with **Continue anyway**.
- Two zones are never down at the same time, and a reboot is never forced. At most 4 servers reboot at once (`maintenance.zone.noeuds-max`): a larger zone goes in several passes.
- The order is that of the zones and cannot be changed server by server. The zone of the HA master goes last.

### Scheduling {#programmer}

1. In the launch window, choose **Later**, then the day and the time (30 days ahead at most, [adjustable](parametres.md)).

2. Click the button, which says for example “Schedule on 18/10 at 01:00”.

- The arming given when scheduling holds for this schedule, until it is started or cancelled. Your rights and your roles are read again at that time. With Entra ID, your groups are too, if {app} has the permission to read them ([Permissions](droits.md#membres-d-un-groupe-relie)).
- The checks are done again at the due time. If one fails, nothing is started and the reason stays in [Tasks](taches-audit.md#programmees).
- Nothing is started either if it is more than 30 minutes late because {app} was stopped, or if the datacenter has gone from test to production in the meantime. You then have to schedule it again.
- Nothing is started either if another VM has taken the number of a chosen VM (to shut down, to leave, to move anyway…). The reason names it.
- **Evacuate** and **Bring a node back** are scheduled in the same way.

### By hand (fallback) {#a-la-main}

1. Check the [health](sante.md) and the [N+1 capacity](rapports.md).
2. Run `ceph osd set noout`, then `ha-manager crm-command node-maintenance enable <node>`.
3. Evacuate the VMs outside HA with Node maintenance, **Evacuate** mode.
4. Run `apt update && apt full-upgrade`, reboot if required, then wait for Ceph in `HEALTH_OK`.
5. Run `ha-manager crm-command node-maintenance disable <node>`, then **Bring a node back**. Once all the nodes are done, run `ceph osd unset noout`.

### Upgrading to 9 {#monter-en-9}

On a **Proxmox VE 8** node, the assistant shows the **Upgrade to 9** card under “Run”. A node that has moved to 9 cannot go back: keep the IPMI console at hand. The upgrade to 10 is not offered yet.

1. Read the **prerequisites**. Nothing is written at this step.

2. Accept or refuse, one by one, the **third-party repositories**. They are cut during the upgrade, and those you accept are restored for trixie.

3. Click **Confirm**, type the name of the cluster, arm, then click **Start the upgrade**. The confirmation is valid for 30 minutes, for you only.

- All the nodes must be online, on **8.4** or already on 9, with **Ceph Squid** (19) everywhere. No other maintenance is running, `pve8to9 --full` reports no failure and the repositories are readable.
- The upgrade is refused if there is no room for a new kernel on /boot and the EFI partitions. An EFI partition that is not up to date or a UEFI entry outside the boot order gives a warning.
- The upgrade is a maintenance, **one node at a time**: the VMs are evacuated, then brought back once the version, the quorum and Ceph have been checked. `/etc/apt` is copied before any change.
- The first failure stops everything, without a reboot. The cluster stays in mixed versions, which works, and the operation says what to do (IPMI console, `journalctl -u wilco-major`).

## Evacuating a node {#evacuer-un-noeud}

Evacuating empties a node without updating it, for example before work on the hardware. It is the **Evacuate** action of [node maintenance](#maintenance-dun-noeud): you run it or [schedule](#programmer) it in the same window.

- Each VM goes to the node with the most free RAM, under the RAM threshold of [Health](sante.md). A node in maintenance or with [unreadable](sante.md#datacenters-et-noeuds) statistics is never chosen.
- A VM with a PCI or USB device, or a snapshot on a local disk, stays in place with the reason ([local disks and snapshots](datacenters.md#disques-locaux-et-snapshots)). Stopped VMs leave too if you tick the option.
- The step checks that each running VM does run on its new node. The final summary names the VMs that stayed, and those moved are noted for bringing them back.
- For VMs under HA, the preview follows the groups (PVE 8) and the affinity rules (PVE 9). The right way to move them is still the **HA maintenance mode**.

### Put the node in HA maintenance after the evacuation {#evacuer-maintenance-ha}

If you tick this option, {app} empties the node following the plan, then puts it in HA maintenance through a guided action that is validated by itself. HA then only moves what is left. A VM already in the HA queue is waited for, never migrated twice.

## Bringing a node back {#reintegrer-un-noeud}

After an evacuation, this tool brings the VMs back to their original node, if the RAM allows it. It is the same assistant as [maintenance](#maintenance-dun-noeud), and it can be [scheduled](#programmer) too.

If the node is in HA maintenance, **Take the node out of HA maintenance** is ticked by default and HA brings its VMs back.

## Rebalancing the RAM {#reequilibrer-la-ram}

When a node is much more loaded than the others, this tool live-migrates VMs to the least loaded ones. At each step, it chooses the migration that reduces the gap most.

1. Click **Rebalance the RAM**, then choose the datacenter. The [capacity report](rapports.md#reequilibrage) also leads there with **Rebalance →**.

2. In **Options**, set **In parallel**, the number of migrations started at once (2 by default, setting “Parallel moves (offered by default)”).

3. Read the preview: the RAM **before → after** of each node. A click on a node **excludes** it, as a source and as a target. Another click puts it back.

4. Arm, then click **Run**.

- The plan stops within **5 points** of the average, when nothing more reduces the gap, or after **10 migrations**. If it stops far from the goal, it says why.
- Only running QEMU VMs move. Each one counts for its allocated RAM.
- The planned RAM turns orange then red at the “Node RAM” thresholds of [Health](sante.md) (80 and 95%).

## Relaunching VMs by live migration {#relancer-par-migration}

Some updates only benefit a VM once its QEMU process has been restarted. This tool restarts it without stopping the VM, by live-migrating it to another node. It is used in two cases:

- **Outdated QEMU** (default): after an update of `pve-qemu-kvm`, it takes the VMs still running the old version.
- **Every VM on Ceph**: after a change of the Ceph keys, it takes each VM that has a disk on Ceph, so that it reads the new key.

1. Click **Relaunch by migration** (**Bulk VMs**), choose the datacenter, then the case in the **Options** step.
2. Read the preview: version and arrival node of each VM. Arm, then click **Run**.

- The VMs go one at a time by default. Each one goes to a node with the newest QEMU, never beyond the RAM reserve, and **stays on this new host**.
- Before each migration, the tool waits for Ceph to be healthy, 15 minutes at most (setting “Relaunch by migration: Ceph wait”).
- A VM that has already been relaunched is skipped. For **Every VM on Ceph**, a new run after an unfinished operation also skips those already done, within the maximum duration of an armed operation (24 hours by default).
- The tool is refused if Ceph is in error, or during a maintenance, an evacuation or a rebalancing. The reverse is true too.
- A VM that cannot migrate live (local disk, local ISO, PCI or USB) is marked **to reboot**, and its local disk is never copied. A locked VM has to be relaunched later.
- For **Every VM on Ceph**, such a VM avoids the reboot if its Ceph disks total 10 GB at most. They are **moved to a temporary storage and back**. This storage must be shared, outside Ceph and present on every node.
- A disk that does not come back is named, never deleted. The next preview offers **Put back in place**. A `tpmstate` on Ceph cannot move live: the VM has to be rebooted.

## Freeing the RAM of the hosts {#liberer-la-ram}

A VM often keeps RAM it no longer uses. This tool gives it back to the host, without changing the RAM allocated to the VM. It is at the top of **Bulk VMs**, and **Free** appears on the RAM tile of a node above 10 GB that can be reclaimed.

1. Choose the datacenter and the nodes. The **analysis**, which is read-only, ranks the nodes by RAM that can be reclaimed and ticks the VMs of at least 2 GB.

2. Arm, then click **Free**. The operation handles 2 VMs at a time per node.

- On Linux, {app} drops the cache of the VM through the SSH key of the node, then inflates its balloon up to the used RAM plus a 10% margin. On Windows, or with the `wilco-sans-vidage` tag, only the balloon is used.
- The balloon is **released** after 60 seconds, even after a failure. The configuration of the VM does not change.
- **Ignored VMs** gives the reason for each exclusion: ballooning disabled, agent or balloon driver absent or silent, VM stopped, template or locked VM.
- **Result** shows the RAM of each node before and after. **Retry** takes up the VMs that were partial or failed.

## Changing the CPU {#changer-le-cpu}

This tool changes the processor type, the cores or the CPU limit of several VMs of a datacenter at once.

1. Click **Change the CPU** (Bulk VMs).

   ![Change the CPU](../images/outils-10-en.png)

2. Choose the **datacenter**, filter (**Node**, **Pool**, **Tag**, **System**), then tick the VMs.

3. In **What to change**, set the **CPU type**, **Sockets × cores**, and if needed **CPU limit and weight**. Each setting stays on **Do not change** by default.

4. Choose **When to apply it**: **Hot when possible, otherwise at the next restart**, or **Restart now**.

5. Read the preview, arm, then click **Change the CPU**.

- The type and the cores need a reboot. The limit and the weight are always set live.
- With the **host** type, the VM only migrates between nodes with the same processor, and HA can no longer restart it on a different node. On Windows, any type other than host rules out VBS.
- The VMs go 2 at a time. The result says, for each one, whether the change is applied, waits for a reboot or is refused. You can then reboot those that are pending or retry the failures.

## Firewall profiles {#profils-de-pare-feu}

A profile is a set of rules that you apply in one action to a VM, an LXC, a node or the datacenter. This section shows how to apply it and what it changes in the rules already there. The tile is in **Bulk VMs**.

1. Open a profile, or create one with **New profile**. Nothing is written to Proxmox.

2. Apply it: VM page › **Firewall** › **Apply profiles**, datacenter page › **Firewall**, or **Inventory**, ticked VMs › **Firewall**.

3. Read the **preview** per target: each rule is **added**, **same**, **replaced** or **kept**. Arm, then run.

- Nine **supplied templates** cover the common cases: Website, SSH server only, Application, Windows Remote Desktop, Database, Ping, Application server (8080 and 8443), Open outbound and Minimal outbound. **Restore templates** brings them back.
- A profile can ask for **variables** when you apply it (`{ports}`, `{source}`).
- **Only the rules of the profile are replaced**. They carry the `[wilco-profil:key]` mark in their note. Rules written by hand are never touched. **Remove from this VM** deletes only the rules of that profile.
- Editing a profile that is already applied updates all its targets, which the window lists.
- The new rules are added before the old ones are removed: an interrupted write never leaves a VM without rules. Apply the profile again to finish.
- If someone else changed the profile since the window was opened, applying and saving are refused: open it again.
- A rule that would cut the access of {app} to the nodes (8006, 22) is refused. SSH open to everyone gives a warning. A card without “Proxmox firewall” is flagged, and the window offers to tick it.
- The profiles are part of the configuration export.

## Guest agent {#agent-invite}

Without the `qemu-guest-agent` agent, {app} and Proxmox see little of the inside of a VM. This tool lists the QEMU VMs where it does not answer, and enables it in bulk. The tile is in **Bulk VMs**.

1. Open **Guest agent**. The VMs are in three groups: **Agent missing from the configuration**, **Enabled but not answering**, **Stopped: unknown**.

2. Tick the VMs of the first group, then click **Enable the agent**.

3. Arm, then run.

- The option only takes effect **at the next start** of the VM. Stop it then start it: a reboot from inside the VM is not enough.
- The agent must then be installed in the VM. **How to install it** gives the command to copy for each system present. On Windows, attach the virtio-win ISO and run `virtio-win-guest-tools.exe`.
- The list comes from the last read of the [Network report](reseau.md). **Refresh** reads it again and **CSV** exports it.

## Moving the disks of a storage {#deplacer-les-disques-dun-stockage}

This tool is used to empty a storage. It moves the ticked disks to another one, VM by VM, live if the VM is running. The target storage must be present on the nodes concerned.

- Choose the datacenter, the source storage, the target storage and the **Options**, then read the preview. It is computed again at launch.
- **Delete the source disk after copy** is ticked by default to free the space. A VM that has a snapshot keeps its source.

## Aligning autostart {#aligner-le-demarrage-automatique}

This tool sets `onboot=1` on running VMs and `onboot=0` on stopped VMs. After a reboot of the node, you thus find the same state as before.

## Putting VMs under HA {#mettre-les-vm-sous-ha}

This tool adds to HA the VMs that are not in it, in their current state (`started` or `stopped`). Those HA can restart elsewhere are ticked by default.

| VM | In the preview |
|---|---|
| Disk on a non-shared storage | Excluded (“local disk on zfs-fast”). |
| Node device (PCI, USB, serial, physical disk) | Excluded (“PCI hostpci0”). |
| Replicated local ZFS disk | To tick by hand: it is restarted on the target without the latest writes. |
| Lab VM (tag `labo`) | To tick by hand. |
| ISO mounted from a local storage | Ticked, with the ISO to eject. |
| Template | Not listed. |

The tool is refused on a single node, on **2 nodes without a QDevice**, or if the QDevice is unreadable. Run `pvecm qdevice setup <qnetd-ip>` first.

## Fixing the OS type {#corriger-le-type-dos}

The **Linux system** tile sets to `l26` the Linux VMs that are in `other` or without a type. The change is taken into account at the next start.

**Restart the running VMs after the fix** does it straight away, but is not ticked by default. A stopped VM is never started.

## Fixing the cloud-init drive {#corriger-le-lecteur-cloud-init}

This tool recreates in SCSI (q35) the cloud-init drive that is in IDE. The VM is shut down cleanly, then restarted.

## Backup planner {#planificateur-de-sauvegardes}

The planner shows the scheduled backups of your datacenters on a calendar. You see which ones get in each other's way, you shift them and you find the result of the runs. **Open the planner**, in the Backups tab of a datacenter, leads there too.

1. Open the **Backup planner** tile. The **Schedule** tab shows the week, with one row per night and one block per planned run.

   ![Backup schedule](../images/outils-9-en.png)

2. Spot the **orange** blocks (same destination or same node at the same time) and the **grey** ones (first time, unknown duration).

3. Click an empty cell or a day of the month (**Schedule here**). The **New scheduled backup** window opens for that moment.

4. **Drag a block** to shift all its runs, to the nearest quarter of an hour. A window shows before and after, then asks for the arming.

- Editing needs “Node maintenance” on the datacenter. Without this right, the planner is read-only.
- **Average** or **The longest** sets the width of the blocks according to the duration of the runs.
- In the **Backups** tab, tick several backups to enable them, disable them or **Change storage**. The **⋯** menu also lets you **Run now**.
- The **History** tab shows the real runs, those **not started** and those **outside the schedule**, with the **Log** of each node. On the page of a run, **Explain** (AI) helps you read the errors.
- An orange dot on **Average end** means that the last 3 runs ended after the [deadline](parametres.md) (7 a.m.).

### Backup email {#mail-de-sauvegarde}

- The [mail service](integrations.md) sends one email per run of a scheduled backup. The subject gives the summary (“Nightly · Paris DC1: 24 succeeded, 3 warnings”), and the email lists the VMs to look at.
- It is sent at each run, or only after a warning, a failure or a run that did not start.
- It goes to the recipients set in [Settings › Backups and PBS](parametres.md#sauvegardes-et-pbs), otherwise to those of the mail service. An address that already receives the “Run failed” alert does not get it twice when the alert says it all.
- **Edit the template** (Settings, “Backup email: HTML template”) opens the **HTML** and its fields (`{{sauvegarde}}`, `{{bilan}}`, `{{a_regarder}}`, `{{lien}}`…), with a preview on a sample run.
- **With AI** writes the template from your description. It needs a Claude API key. The AI never receives backup data.

## Action planner {#planificateur-dactions}

A schedule chains actions on a target of a datacenter, once or repeatedly: shutting down VMs every evening, for example. This section shows how to create one, then what happens at the due time.

1. Open the **Scheduled actions** tile, then **New schedule**. From the **Inventory**, tick VMs then **⋯** › **Schedule an action**.

2. **1 Target**: choose the datacenter, then the target: **VM**, **Nodes**, Cluster, **Datacenter**, PBS server or Docker host.

3. **2 Sequence of actions**: add the actions and arrange them. Each action opens its usual window.

4. **3 When**: choose **Once** or **Repeat** (every day, week or month, in server time).

   ![New schedule](../images/outils-12-en.png)

5. Give it a name, then click **Arm and schedule**.

**The target and the actions**

- A schedule has only one type of target. The VMs and nodes you tick stay a fixed list. The VMs of a node or a datacenter are read again at each run.
- On VMs, you can schedule power actions, a backup, a snapshot or a return to the last one, a package update, a migration, putting under HA, unplugging the network cards or ejecting the CDs.
- On nodes, you can schedule power actions, a maintenance, an evacuation, an update, the CPU profile or the backup of their configuration.
- On a datacenter, you can back up all the VMs, scan for vulnerabilities, detect the services, check the rights of the token or align the Ceph versions. PBS and Docker offer the actions of their pages.
- **Move the disks** sends every movable disk of each VM to the chosen storage. The old volumes are kept.
- An **account limited** to pools or VMs can only target its own VMs, with the actions it holds on them. It only sees the schedules of its VMs.

**At the due time**

- The **arming** is given once, when saving. It is checked again at each run and opens that run only: neither you nor your other tasks are armed. **Disarm** does not stop it.
- Changing the target, the actions or the time asks for the arming again. Changing only the name, disabling or deleting does not.
- If the approval no longer holds (schedule taken over by someone else, imported, or changed outside {app}), nothing starts. The schedule is paused and the bell says so: open it and save it with your approval. It goes on at its next time, never for a time already passed.
- A schedule that you **paused** yourself stays paused when you save it: **Resume** starts it again.
- With **production arming by passkey**, the signature also holds for every run. It stops if the passkey is removed, if your account is disabled or if one of your rights is removed.
- Behind a **remote connector**, the signature has an end: 365 days and 100 runs at most. The bell warns 7 days or 10 runs before.
- A run is an operation, with 4 VMs at a time by default (setting “Scheduled actions: VMs run at the same time”). A failed action only stops the VM concerned.
- A schedule never runs twice at once. If the previous run is not finished, the new one is refused, at the due time or by hand. The run of the due time is also refused if another one ended since that time.
- **Go back to the last snapshot** targets the last one of each VM at the start. A snapshot taken during the run is never chosen.
- A VM deleted or replaced since then is ignored. A schedule left with no VM is disabled, never deleted.
- A schedule made by an **API or MCP key** depends on that key. If it is revoked, or no longer opens the action or the target, nothing is started and its author is told in the bell.

**List** and **Schedule** show the same schedules, with the scheduled maintenances and evacuations. The **⋯** menu lets you edit them, run them now, pause them or delete them. The settings are in Settings › Operations.

## Configuring Ceph {#configurer-ceph}

This page installs Ceph on the nodes of a datacenter and configures it, from the monitors to the first pool. At the top, the **consistency check** shows each gap in the configuration with its repair button ([Ceph](ceph.md#config-incoherente)).

1. Open **Configure Ceph**, then choose the datacenter.

2. Tick what must be done on each node: **Install**, **Monitor** and **Manager** (3 offered), **Disks**, **Ceph network** (optional), **Create a pool and its storage**. Each ticked disk becomes an OSD and is **wiped**.

3. Arm, then click **Configure Ceph**. An operation follows each step.

- You need the “Node maintenance” right. Only one Ceph operation runs at a time per datacenter.
- Proxmox reserves the installation and the creation of OSDs to root@pam. With a token, the step becomes a manual action: copy the command, and the step is validated by itself as soon as Ceph is installed.
- Everything is ticked by default, so check the disks. Those already in use, or seen on several nodes, are never offered. An **Orphan OSD** is offered “to wipe, then OSD”, but never ticked by default.
- The pool is ticked by default if the cluster has none. It has as many copies as there are nodes with OSDs, 3 at most (`min_size` 2, or 1 with a single node).

## Restarting Ceph on a node {#redemarrer-ceph-noeud}

In Tools › Ceph, this action restarts the Ceph daemons of a node one by one. Each one waits for Ceph to accept its stop, and the active MDS first hands over to a standby ([Ceph](ceph.md#redemarrer-ceph)).

## Actions of the Ceph page {#gestes-ceph}

The **Ceph** tile is the common entry to every action on Ceph. It asks for the datacenter, then the action, and **Continue** opens the right window or page. An action you cannot run is greyed out, with the reason.

Five actions open the [Ceph page](ceph.md) of the datacenter, in the right place:

- **Repair / consistency** checks and repairs the configuration of Ceph, or a PG.
- **Pause** sets `noout` and `norebalance`, or removes them if Ceph is already paused.
- **OSD** acts on one OSD from its row, or on several disks at once.
- **Pools and quotas** opens the Pools tab.
- **Make room** opens the window [of the same name](ceph.md#faire-de-la-place).

You need “Node maintenance” on the datacenter. The search (Ctrl+K) also finds each action by its name.

## Optimisations {#optimisations}

These two node settings go through the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance). They need “Node maintenance” on the datacenter and the arming.

- **Host CPU profile** shows the governor of each node, **In place** and **Wanted**. **Apply** sets it on all the cores and keeps it at reboot. A node without cpufreq cannot be set.
- The wanted profile is “performance” by default (`optimisations.governor.defaut` in the [Settings](parametres.md)). You can choose another one per node, and **Back to the setting** restores the common setting ([Health](sante.md#optimisations)).
- **Subscription banner** removes the “no subscription” message from the interface of a node or a PBS, after a copy of `proxmoxlib.js`. It is removed again after each update started from {app}. If it still shows, clear the browser cache.

## Danger zone {#zone-dangereuse}

This zone, in red at the bottom of the page, brings together the irreversible actions. They need the “Node maintenance” right.

### Removing a node from the cluster {#retirer-un-noeud}

The node leaves the cluster for good. To come back, it must be reinstalled. For a stop of a few hours, use [maintenance](#maintenance-dun-noeud).

1. Click **Remove a node from the cluster** (or **⋯ › Remove from the cluster** on the node page), then choose the datacenter and the **node to remove**.

2. Read what will be done, in order, for this node.

   ![Remove a node](../images/outils-11-en.png)

3. Type the name of the node, arm, then click the red **Remove <node>** button.

| Step | What is done |
|---|---|
| Take the node out of HA | The node first leaves the HA groups and the affinity rules, otherwise HA would bring its VMs back to it. |
| Move the VMs (online node) | Each VM and container, templates included, migrates to another node. Local disks go to a shared storage. The node must then be empty. |
| Take over the VMs (dead node) | A VM whose disks are all on a shared storage moves, stopped, to the freest online node. |
| Lost VMs (dead node) | VMs on a local disk without a replicated copy are named **before** the launch. They leave HA and their configuration is deleted. |
| Empty Ceph | The OSDs go out, the rebalancing is waited for, then they are stopped and purged. The monitor, the manager and the MDS are removed. This is refused if fewer than half of the monitors would stay in quorum, or if the online node holds the only manager or the only running MDS of a CephFS. |
| Clean the config | The node is removed from `storage.cfg`, with the storages limited to it alone. Its replications are deleted. |
| Shut down (online node) | The shutdown is requested, then waited for. |
| `pvecm delnode` | Run from another online node, through the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance). |
| Erase its traces | `/etc/pve/nodes/<node>`, its keys in `known_hosts` and its empty CRUSH bucket are deleted. |

- The operation **stops at the first error**. Everything is read again at the click, then at the start of each step.
- The removal is refused if the quorum would be lost, if Ceph would be too small without its OSDs, or if Ceph or the VMs of the dead node are unreadable.
- A dead node that **still answers** (ping, port 8006 or 22, or a management card that does not say it is off) is not removed: its VMs may still run there, and starting them elsewhere would damage their disks. Checked before the launch, before taking over the VMs and before `pvecm delnode`. If no management card says it is off, the plan says so and asks you to confirm that you checked it: a node cut from the network is as silent as a node that is off.
- A VM that arrives on the online node during the removal stops it before Ceph is emptied and before the node is shut down; it is named.
- It is also refused if the SSH key reaches no node, if the name typed is wrong, if the datacenter is not armed, or if another operation is in progress.
