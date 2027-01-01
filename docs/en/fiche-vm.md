# VM page and console {#fiche-vm-et-console}

The VM page brings together everything about a VM or a container: its state, its resources, its backups, its software and its console. This is where you shut it down, change it, update it, move it or restore it. Each action has its section, in the order in which you will most often need them.

![VM page and console](../images/page-fiche-vm-en.png)

## At a glance {#en-resume}

- **[Power](#alimentation)**: start, shut down or reboot the VM.
- **[Snapshots](#snapshots) and [backups](#sauvegardes)**: keep a state of the VM, then roll back to it or restore it.
- **[Resources](#ressources)**: change the processor, the memory, the disks and the network.
- **[Migrate and clone](#migrer-ajouter-un-disque-cloner), [relocate](#demenager)**: change node or datacenter, or copy the VM.
- **[Software](#logiciels) and [updates](#mettre-a-jour-les-paquets)**: see the vulnerabilities and install the fixes.
- **[Console](#console-vnc-integree) and [commands](#lancer-une-commande)**: act inside the VM from your browser.
- **[Unlocking](#vm-verrouillee) and [deletion](#supprimer)**: free a locked VM, or erase it without picking the wrong machine.

## Open the page and read the header {#en-tete}

The header stays visible in every tab. It tells you which machine this is, what state it is in, and what you can do to it.

1. Open **Inventory**, then click the VM name.

2. Read the header: the name (its **pencil** renames it), the **state**, the number, the datacenter, the [node](datacenters.md#fiche-dun-noeud), the system and the tags. A client's VM also carries **Client: … ›**.

   ![The page header](../images/fiche-vm-1-en.png)

3. Use the buttons: **Start** (**Resume** for a paused VM), **Shut down**, **Reboot**, **Back up**, **Snapshot** and **Migrate**. Hovering over a greyed button says why it is greyed.

4. Open the **…** menu for the other actions: **Clone**, **Relocate**, **Run a command**, **Protect**, **Delete** and more.

## Good to know {#bon-a-savoir}

- The actions available depend on your **functions on this VM** ([Permissions](droits.md)).
- In production, you have to arm first: **Read-only** opens the code entry, and **Armed** disarms with a click. On a **test** datacenter, **Start** and **Autostart** go in one click.
- Each action opens in a single window. At the bottom it shows the targeted datacenter, the arming and, for a deletion, the name to retype.
- The pencil of the info line changes the **tags** and the **pool**. If the new pool changes the VM's client, the window says so.
- **+ Add a note** writes in the Proxmox description of the VM.
- **Schedule an action**, in the **…** menu, opens the [action planner](outils.md#planificateur-dactions) already filled in with this VM.
- A VM that left its node during a maintenance carries the badge **Evacuated from pve2 on 30/10**. **Bring back** returns it to its original node.

## Shut down, start, reboot {#alimentation}

You can ask the system of the VM for a clean shutdown, or cut it off by force if it no longer answers.

1. Click **Shut down** (the ▾ arrow offers **Force stop**) or **Reboot** (▾ **Reset**).

2. Set the **Shutdown timeout**, from 10 seconds to 1 hour. The suggested value comes from the [Settings](parametres.md). If needed, tick **Force off if the OS does not shut down within the timeout**.

   ![Shut down a VM](../images/fiche-vm-4-en.png)

3. Arm the datacenter, then click the action button.

- During a stop, a start or a reboot, even one launched in Proxmox, only **Force stop** remains possible. The operation in progress is shown next to the state.
- A **hibernated** VM cannot be changed. **Start** resumes it.

## Take a snapshot {#snapshots}

A snapshot keeps the state of the VM at a given moment, so that you can return to it after a trial or an update. It does not replace a [backup](#sauvegardes).

1. Click **Snapshot** in the header, or open the **Snapshots** tab.

2. Type the **Name** and a **Description**, tick **Include the RAM** if needed and choose **Delete after** (Never by default). Click **Create**.

   ![The Snapshots tab](../images/fiche-vm-5-en.png)

3. To go back, click **Roll back to the snapshot**. {app} offers to take a snapshot of the current state first (“avant-retour-DDMM-HHMM”). Keep the box ticked: if the rollback was a mistake, you will be able to undo it.

- The ▾ arrow of the **Snapshot** button lets you delete the latest snapshot, roll back to it, or roll back to it and then delete it. You have to retype the VM name.
- The **By** column names the person who took the snapshot in {app}. It shows “—” if it was taken elsewhere.
- A template does not take snapshots.

## Read the summary {#resume}

The **Summary** tab shows how the VM is doing: its activity, its addresses, its actual space and its main options. It is also where you set the QEMU agent, cloud-init and high availability.

1. Open the **Summary** tab. The tiles at the top follow the activity live, and a click opens the [details](navigation.md#en-direct) per interface and per disk. Nothing is recorded.

   ![Tabs and tiles](../images/fiche-vm-2-en.png)

2. Further down, read the **IP addresses** (**SSH** copies the connection command), the **Actual space** of each volume, then the state of the **QEMU agent**, **Autostart**, **HA** and **Replication**.

3. In **Activity**, choose a period from 1 hour to 1 year. **Dedicated page** opens one measure in large. **All tasks** opens the Tasks page on this VM.

For **CPU and RAM**, the bar and the big figure give the average of the last 5 minutes. They turn orange at 70% and red at 90%. The dotted line marks the 24-hour maximum.

### QEMU agent and password {#agent-qemu}

- **QEMU agent** is turned on with a switch. On a running VM, the option only takes effect at restart, and {app} offers to do it right away. “enabled, not answering” means that the agent is missing or stopped inside the VM.
- **Password** changes that of an account of the VM through the agent, without a console. The VM must be running and the agent must answer. The password is kept nowhere. With PVE 9, the token needs `VM.GuestAgent.Unrestricted`.
- **Last errors**, in the header, shows the last 50 errors of the VM's log, without changing anything. Passwords and tokens are masked, and the reading is audited. If SELinux blocks it, run `setsebool -P virt_qemu_ga_run_unconfined on` in the VM.

### Cloud-init {#cloud-init}

- The pencil changes the user, the SSH keys, the DNS and the address of each card. **Take a free IP** suggests the first free one of the VNet, with its gateway.
- When the state is **pending**, **Regenerate** applies your changes. **See the generated configuration** shows the result.
- **Free user-data** accepts a `#cloud-config` of 64 KB at most. It **replaces** the account, password and keys set in Proxmox. **Remove** takes it away.
- This file is written to `snippets/wilco-<no.>-user.yaml`, on a storage that already accepts snippets. To allow it, tick **Snippets** in the Content of the storage, on the Proxmox side.

### Autostart, HA and replication {#ha-et-demarrage}

- The pencil of **Autostart** sets the order, the startup delay and the shutdown timeout. Under HA, this order is ignored.
- **HA** sets the state, the group, the number of restarts in place, then of moves to another node (from 0 to 10, 1 by default for each).
- **Replicate to another node** creates a replication for this VM. Replications are then managed in the **Replication** tab of the [datacenter](datacenters.md).

## Change the resources {#ressources}

The **Resources** frame is used to adjust the processor, memory, disks and network of a VM. Some changes apply live, others wait for a restart: the window tells you for each field.

1. In **Resources**, click the **pencil** of the tile to change: **CPU and RAM**, **Disks** or **Network**. Its window holds everything that changes there. The buttons of the tile (**Add**, **Eject**, **Unplug**…) open the same window, directly on their action.

   ![The resources](../images/fiche-vm-3-en.png)

2. Change the value, and read whether it applies **live** or **at next restart**. The sockets and cores of a running VM always wait for the restart.

3. Arm, then confirm.

- **Pending changes**: the Resources header counts them in orange. A click lists them, and **Keep current** cancels one. Only the **Reboot** of {app} applies them. A reboot launched inside the VM, or **Reset**, does not.
- **CPU type** (**CPU and RAM** window): the new type is taken at the next stop followed by a start. Under Windows, only “host” leaves the possibility to enable VBS.
- **Dynamic RAM** (same window): tick it, and **Advanced** opens on its **minimum memory** and its **RAM weight**. The VM gives RAM back when the host goes above about 80%, without going below the minimum you set. **Reclaim now** does it right away, and needs `VM.Monitor` (PVE 8) or `Sys.Modify` (PVE 9) on the token. Windows needs the VirtIO drivers.
- **Advanced** (same window) also shows the **CPU limit** (in cores, 0: no limit) and the **CPU weight** (100: normal). These settings apply live, to VMs and containers alike. Folded, it says what differs from the usual values.
- **RAM weight**: among the VMs of one host, the one with the highest weight keeps the most RAM. 1000 is the normal value, and 0 keeps the host from taking RAM back by itself.
- The RAM of a VM cannot go below the minimum of its dynamic RAM.
- In **Disks** and **Network**, each action unfolds under the line of the disk or the card, in the same window. An added disk becomes one more line.
- A disk is enlarged in the **Disks** window: type the GB to add. It cannot be reduced.
- **Insert a CD** (**Disks** window) mounts an ISO. **Eject** removes it. If the drive is busy, you can replace the CD or add a 2nd drive. **Boot from it at next start** puts the drive first in the boot order.
- **Unplug** (**Network** window) cuts a network card without removing it, and **Plug back in** restores it. {app} warns you if a running machine has the same IP.

## Migrate, add a disk, clone {#migrer-ajouter-un-disque-cloner}

This section covers deeper changes: moving the VM to another node, making a copy of it, or changing its hardware.

### Migrate to another node {#migrer}

1. Click **Migrate**.

2. Choose the target node in the plan. It shows the RAM after migration, reserve included, and the refusals of Proxmox. A VM under HA migrates through HA.

   ![Migrate a VM](../images/fiche-vm-7-en.png)

3. Tick **Also migrate the disks** if needed (**One for all** or **One per disk**), arm, then launch.

- If a local storage of the VM does not exist on the target, you have to choose where its disks arrive.
- A VM under HA cannot change storage while migrating: Proxmox ignores this choice. The nodes without its storage are refused, and {app} refuses before touching the snapshots. Take it out of HA, migrate it, then put it back.
- **Migrate anyway (above 80 %)** exceeds the RAM reserve, for this migration only.
- A VM with a **host** CPU should migrate cold to a processor of another model. The window flags these targets: they remain possible, but not advised.
- A snapshot on a local disk blocks the migration with disks. For a container, only on a storage that cannot send its snapshots (LVM-thin for example). **Delete the snapshot, then migrate** removes the obstacle, if you have the right to delete snapshots.
- Replicated VM: for each target, the window says whether the copy is already there and how old it is, whether the replication fails, or whether it goes elsewhere. Running, a replicated VM only goes to the node that has its copy, and its snapshots follow. Stopped, it can go elsewhere, but everything is copied again and the replication may stop afterwards.
- A template migrates stopped. Proxmox refuses to migrate a template on a local disk that has linked clones.

### Clone {#cloner}

1. Open the **…** menu, then click **Clone**.

2. Check the **Name**, the **No.**, the **Node** and the **Storage**. Prefer Ceph or a shared storage to a NAS. A **linked** clone starts from a template.

   ![Clone a VM](../images/fiche-vm-8-en.png)

3. If the VM has a fixed IP set by cloud-init, type the **Clone IP**, different from that of the source. **Take .N** suggests the first free one in the VM IP range ([adjustable](parametres.md)). Arm, then launch.

**Start once cloned** is ticked by default when the clone gets its own IP.

### Add a disk {#ajouter-un-disque}

1. In **Resources**, click **Add** on the **Disks** tile.

2. Type the **size** and choose the **storage**. **Advanced** sets the write back cache, discard and IO thread, as for a [new VM](inventaire.md#nouvelle-vm-ressources).

   ![Add a disk](../images/fiche-vm-13-en.png)

3. Arm, then confirm.

### Other actions on disks {#disques}

Everything is in the **Disks** window, opened by its pencil or by the buttons of the tile.

- **Options** sets the cache of a disk, discard, SSD and **Include in backups**. An excluded disk carries “outside backups”.
- **Detach only** removes the disk from the VM and keeps the volume, which **Attach** puts back. **Detach and delete** erases it, after you retype the name. **Delete**, on an unused volume, does the same.
- **Move the disks** sends them to another storage of the node. The old volumes are only deleted if you tick the box. If the VM has snapshots, you choose to delete them (VM name to retype), or to keep them with the source.
- **Boot** sets the boot order: drag the disks, CDs and network cards. An unticked item is no longer tried. The same window adds a cloud-init drive to a VM that has none.
- If the configuration of the VM changed since the window was opened, nothing is written and {app} asks you to read the VM again.

### Other hardware actions {#materiel}

Everything is in the **Network** window, opened by its pencil or by the buttons of the tile.

- **Add a network device** asks for the network, an optional VLAN, the model (virtio by default) and the firewall. With virtio, it is added live.
- **Edit** on a card also changes its MAC address, rate limit and MTU. **Remove** asks for confirmation.
- **PCI/USB** gives the VM a device of the node, among the mappings of the datacenter. It is taken at the next start. The VM can then no longer migrate live, and this action is refused under HA.

### Containers {#conteneurs}

- **Options** sets the swap, DNS, domain, IPv6, console and features (nesting, keyctl, fuse, NFS). Those that Proxmox reserves to root also need the “Node maintenance” function and go through the maintenance SSH key.
- **Add a mount point** creates a new volume, included in backups by default. A system path, or one already mounted, is refused.
- **Convert** makes a privileged container unprivileged, or the reverse. {app} backs it up, restores it under a new number, checks it, then swaps the names.
- After a conversion, the original stays stopped under the name “name-ancien”. Delete it after checking, and never start both: they have the same MAC and IP.
- The conversion is refused if the container is protected, under HA, or if it has snapshots or a mount outside backups.
- If the original is started during the conversion, the names are not swapped: what was written there would be missing from the new one. If the conversion fails, the original is started again.

## The tabs {#onglets}

The rest of the page is arranged in tabs. This table says what each one contains, and the sections that follow detail **Services**, **Firewall** and **Software**.

| Tab | Content |
|---|---|
| Summary | [Above](#resume). |
| **Services** (only if the VM has services) | The services read in the VM: **Open** a site, an RDP file or an SSH command to copy, and their [links](rapports.md#liens). **Detect** reads this VM again. |
| **Software** | The software and its vulnerabilities ([details](#logiciels)). |
| **Console** | The console, in the page ([below](#console-vnc-integree)). |
| Snapshots | [Create, roll back, delete](#snapshots). |
| Backup | The backups of the VM, also seen from PBS ([details](#sauvegardes)). |
| **Firewall** | The rules and the log ([below](#pare-feu)). |
| Tasks | The Proxmox tasks of the VM, even from before a migration, with their log. At the top, **Its life** retraces the VM since its creation, with a CSV export. |

### Services {#services}

Services are read by the QEMU agent, or by the node for a container, with no traffic to the VM. The [maintenance SSH key](integrations.md#cle-ssh-de-maintenance) must be in place. If the reading is impossible, the reason is shown.

![The Services tab](../images/fiche-vm-16-en.png)

### Firewall {#pare-feu}

This tab enables or disables the Proxmox firewall of the VM, adds rules and applies [profiles](outils.md#profils-de-pare-feu).

![The Firewall tab](../images/fiche-vm-17-en.png)

- “No effect” is shown when the firewall of the datacenter is disabled: the rules of the VM are then useless.
- A rule that opens SSH to any address is flagged “SSH open to all”.
- **Firewall options** sets the default behaviour for incoming and outgoing traffic, the MAC and IP filters, and the logs.
- On the VM that runs {app}, a change after which nobody could open {app} is refused (port of the public address, 8443 or 8080). First add an inbound ACCEPT rule for that port.

### Software {#logiciels}

{app} reads the software of the VM every 24 hours and compares it with the vulnerability databases. The badge of the tab counts the software at risk.

![The Software tab](../images/fiche-vm-15-en.png)

- **Summary** gives the version of the system, its end of support, the kernel and the pending updates. **Read again** repeats the reading right away.
- **Detected vulnerabilities** sorts them by severity, or by **Real risk** like the [Vulnerabilities report](rapports.md#failles). A click says what to do, and **Fix** opens the update of the packages concerned.
- A vulnerability without a fix can be muted, with a reason and a review date. It no longer counts, and **Re-enable** brings it back.
- **What runs** gives, for each piece of software, its exact version, the exposed version, its support ([endoflife.date](https://endoflife.date)) and its vulnerabilities ([OSV](https://osv.dev)).
- **Installed** lists all the packages, or the programs under Windows. Those with a vulnerability come first.
- Under Windows, the vulnerabilities come from the missing KBs (MSRC), and **Pending updates** lists those offered by Windows Update.
- Debian, Ubuntu, AlmaLinux, Rocky, Red Hat (7 to 10), openSUSE Leap and Alpine are supported. A row without a vulnerability says why on hover: **none** known, or search not done yet. If the packages are not read, see [Troubleshooting](depannage.md).

## Update packages {#mettre-a-jour-les-paquets}

{app} runs apt, dnf or Windows Update in the VM, without you having to connect to it. It goes through the QEMU agent (`pct exec` for a container) and the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance).

1. Open the **…** menu, then **Update packages**. For several VMs, tick them in the inventory or in the [Vulnerabilities report](rapports.md#failles).

2. Choose **What**: **Update everything** (default), **Security only**, or a single package from the details of a vulnerability.

   ![Update packages](../images/fiche-vm-12-en.png)

3. Keep **Snapshot before the update** ticked (your default choice is in [My account](compte.md#preferences)), and set **Delete automatically after**. Tick **Restart at the end if needed** if you want it: the box is unticked by default.

4. Arm, then launch. You can follow the operation in the banner, with its output live.

### Snapshot and restart {#maj-snapshot}

- The snapshot is called “avant-maj-DDMM-HHMMSS”. With **After update**, it is only deleted if the QEMU agent answers after the update and the restart. Otherwise it is kept. It is also kept if the update was interrupted.
- If a disk is on a storage without snapshots, the box is greyed out. In bulk, these VMs are updated **without a snapshot**, and the window names them.
- The operation page lets you cancel the automatic deletion, delete the snapshots and retry the failed VMs ([Tasks](taches-audit.md#page-dune-operation)).
- The **reboot needed ›** badge stays until the reboot. The software is read again at the end.
- With several VMs, a VM that fails does not stop the others.

### Windows VMs {#maj-windows}

- **Update Windows** lists the KBs to install. Drivers and version upgrades are left out by default, and **Programs too (winget)** is unticked.
- If you tick the restart, the VM reboots each time Windows asks for it. The tracking is limited to 20 minutes of waiting for the agent, 3 reboots and 3 hours in total ([adjustable](parametres.md)).
- If the agent does not come back in time, check the **Console**, then click **Resume tracking**.

### Unsupported systems and appliances {#maj-cas-particuliers}

- Unsupported **Debian** and **Ubuntu** versions switch to their archive repositories (archive.debian.org, old-releases.ubuntu.com), then the update is retried. CentOS 7 and 8, AlmaLinux and Rocky switch to their vault. The version of the system never changes.
- **RHEL** has no public repository: the update fails with “OS out of support”. The same goes for Windows Server 2012 R2 and older, if nothing gets installed.
- **pfSense, OPNsense and TrueNAS SCALE** are updated in full, within the same major version. They never reboot by themselves. TrueNAS CORE is refused.

The button is greyed out, with its reason, if the VM is stopped, if it is a template, if the agent or the SSH key is missing, if SELinux blocks the agent, or if a policy disables Windows Update. An assistant connected through MCP can launch the update with the `update_guest_packages` tool.

## Upgrade to a new version {#monter-de-version}

You can move a **Debian** VM to the next version, from 11 to 12 or from 12 to 13. The **Upgrade the release** button of the **⋯** menu does not exist for other systems.

1. Read the **checks**, made without writing anything in the VM. It must be [up to date](#mettre-a-jour-les-paquets), with 2 GB free on `/`, 100 MB on `/boot` and a snapshot possible. Held packages and repositories are checked too. A check that blocks says what to do.

2. Accept or refuse each **third-party repository** (Docker, PostgreSQL). They are cut off during the upgrade, never deleted. A file that mixes Debian and a third-party repository blocks: split them first.

3. Type the VM name, arm, then launch. The **snapshot** (`avant-trixie-…`) is mandatory and kept: it is the only way back.

- {app} keeps your modified configuration files and saves the sources in `/var/backups`. It reboots the VM, then reads its version and services again.
- The first failure stops everything and says what to do next.
- From the Inventory, the ticked VMs of one datacenter go one at a time, until the first failure.

## Run a command {#lancer-une-commande}

For a quick check or fix, you can run a command in a running VM without opening a console. You need the “VM command” function ([Permissions](droits.md)).

1. Open the **⋯** menu, then **Run a command**. Type the **Command**: it is run by `sh`, or by PowerShell on Windows.

2. Arm, or sign with your **passkey**, then launch. The signature covers this exact command and this VM.

- The command is limited to 4,096 bytes and 60 seconds, and its output to 64 KB (`operations.commande-vm.*`). Beyond that, it is interrupted or its output is truncated.
- Closing the window does not stop the command.
- The audit log keeps the command and its exit code, never the output.

## Windows Defender {#windows-defender}

On a Windows VM, you can see and turn off the real-time protection, for example during an installation. Open the **⋯** menu, then **Windows Defender**: a single button offers **Disable** or **Re-enable**.

- The action requires arming, and it is audited. The VM must be running, with the QEMU agent and the maintenance SSH key.
- If Windows refuses, disable tamper protection in Windows Security, then try again.

## Relocate to another datacenter {#demenager}

**Relocate** sends one or several VMs to another datacenter, with their MAC addresses. To change only the node, use [Migrate](#migrer).

1. Open the **…** menu, then **Relocate**. For several VMs, tick them in the inventory.

2. Choose **To**, the destination datacenter. The window says which [path](#demenager-chemins) the VM will take.

   ![Relocate a VM](../images/fiche-vm-14-en.png)

3. Choose the destination **Node** and **Storage**, then the **Network** and the **No.** Another network requires a **new IP**. With several VMs, also choose how many leave **at a time**.

4. Arm both datacenters with a single code, on the “departure → arrival” line, then launch.

### The two paths {#demenager-chemins}

- **Direct link, live**: the VM keeps running. A container is stopped during the copy. It uses `remote_migrate`, and the token needs `Sys.Incoming` on `/` and `VM.Allocate` on `/vms`.
- **Through the shared PBS**: the VM is stopped, backed up, restored at the destination, then started. Both datacenters must use the same server, datastore and namespace.
- A VM or a container that has a snapshot, running or stopped, does not go through the direct link: delete its snapshots first.
- Proxmox recreates some options for `root@pam` only, never with an API token. {app} names them and refuses the departure: remove them, or move the machine by hand as root.
  - Direct link, VM: `args`, `hookscript`, `affinity`, `hugepages`, serial or parallel port of the host, disk given by its path (`/dev/…`).
  - Direct link, container: `hookscript`, `devN`, `features` other than `nesting`.
  - Both paths, container: `lxc.*` lines and folders of the host.
- Direct link, VM: Proxmox copies the running values. The changes that wait for a restart do not follow; the window names them. Restart the VM first to keep them.
- If neither is possible, the datacenter is greyed out with its reason. A node without KVM is refused for a VM.

### Number, address and original {#demenager-suite}

- The suggested number comes from the destination IP (10.0.120.10 gives 120010), otherwise it is the same. If it is taken, {app} suggests the first free one.
- Cloud-init sets the new IP, with a reboot of about 1 minute. Without cloud-init, the end of the operation says what to change in the VM.
- New or kept, the address must be free at the destination. It is read again before the copy, then before the start.
- In case of error, you choose to **Resume**, or to leave the VM at its departure. Through the PBS, resuming backs the VM up again. A copy that arrived although its follow-up was cut is not sent twice.
- If the whole copy arrived but the end failed (network, start), the original is kept: you can **go back** or delete it. Starting the original is refused while the copy runs, even if {app} was cut during the copy. An unfinished copy is named as such: delete it, the original is the only whole one. Deleting it is refused if it ran since.
- A VM moves only once at a time. Through the PBS, a disk left out of the backups blocks the departure, and the copy is started only if every disk is there.
- **The original stays stopped** at the departure, even if its node restarts, and is never deleted by itself. A reminder arrives after 7 days (adjustable): you delete it, or keep it for 7 more days.
- **Returning to the departure** is done from the relocation window, or later from the page of its task: the page of the original leads there, through **Delete or bring back**. The copy stops, the original restarts and starts with its node again.
- Remember to add the VM to a scheduled backup of the destination: the operation page offers it.

## Backups {#sauvegardes}

You can back up the VM right away, check that a scheduled backup takes it, and restore it. Backups on a NAS and on a PBS are in the same tab.

1. Click **Back up**. The suggested storage is that of the datacenter's [default backup](premiers-pas.md#sauvegarde-par-defaut), otherwise the only PBS of the node. Choose the mode, and type a note if needed.

   ![New backup](../images/fiche-vm-9-en.png)

2. Click **Back up**. Arming is only required in stop mode, or for **Back up and prune**: this button takes its place when the storage already holds its maximum of backups of the VM. The oldest ones are then erased, by the retention of the storage.

3. Open the **Backups** tab. It shows the **scheduled backup** that takes the VM, then all its backups.

- A VM that is in no scheduled backup carries **No scheduled backup ›** in orange. **Add to “…”** adds it to one of them.
- The line is grey, with no alarm, when no backup is expected: template, PBS server, test or stopped VM, `nobackup` or `labo` tag.
- “cannot check” means that the token lacks the `Sys.Audit` right on `/`.
- The **State** column says whether the PBS has verified the backup: **verified**, **verif. failed** or **not checked**.
- The **⋯** menu of a backup on a NAS lets you protect it, annotate it or delete it (VM name to retype). A protected backup cannot be deleted.

### Restore {#restaurer}

1. In the **Backups** tab, click **Restore** on the backup. The window shows its content. A disk marked **outside backups** is not in it.

2. Choose the options, then restore. **The VM is replaced, with no way back**, and stopped first if it is running. If Proxmox refuses the restore, it is started again.

3. To keep the VM, choose **Restore to a new VM** instead. You need the “VM creation and deletion” function.

- **Start during the disk copy** gets the VM running right away, from a PBS backup. **Rate limit**, in MB/s, spares the network.
- A backup whose storage is also declared by another datacenter, or by an unreadable one, cannot overwrite the VM, because it may come from the other one. Restore it to a new VM.
- Restoring over a VM also deletes its **snapshots**: the window names them first.
- A container is not overwritten if one of its volumes is missing from the backup (mount point without the **Backup** option, unused volume): Proxmox would erase it. {app} names these volumes. Restore to a new container.
- On such a storage, deleting, protecting, annotating or browsing a backup requires it to carry the same identifier (UUID) as the VM. A person limited to some VMs sees no backup there.
- For a copy, **Network card unplugged** is ticked by default as long as the original exists, to avoid two machines at the same address.
- During the restore, a card shows the progress, then the reason in case of failure.

### Recover files {#parcourir-les-fichiers}

- **Browse files**, on a PBS backup, opens its tree with a search. **Download as .zip** takes what you have ticked, 99 items at most per signature if production is armed by [passkey](compte.md#passkeys).
- **Restore into the VM** puts back a file of 60 KB at most, next to the original or in its place. In its place, the current one is kept as `.avant`, then `.avant-2` and so on. The other limits are in the [Settings](parametres.md#sauvegardes-et-pbs).
- **PBS views** shows the group of the VM on each PBS. If the owner differs, the [command to fix it](pbs.md#proprietaire-incoherent) is given.

## Built-in VNC console {#console-vnc-integree}

The console gives you the screen and keyboard of the VM in your browser, even if its network is down. It chooses the right mode by itself: VNC for a VM, terminal for a container or for a VM whose screen is the serial port (`vga: serial0`).

1. Open the **Console** tab. The VM must be started, and there is no need to arm. If production is armed by [passkey](compte.md#passkeys), sign the opening.

2. Choose **VNC** or **Terminal** to force a mode. The terminal of a VM needs a `serial0` serial port.

3. Use the bar: **Ctrl+Alt+Del**, **Paste** (types the last copied text into the VM, without Enter), **Capture**, **Keys** (Ctrl+Alt+F1 to F6), **Full screen** and **Disconnect**.

- **Paste** types for the keyboard of the VM: its `keyboard` option, otherwise the one of the datacenter, otherwise `en-us`. The tooltip of the button says which one. If the VM uses another keyboard, set this option. Supported keyboards: `fr`, `fr-be`, `fr-ch`, `de`, `en-us`, `en-gb`.
- If a character has no sure key on this keyboard (`É` on `fr`), nothing is pasted and the message names it.
- Under Linux, keep the standard variant of the keyboard: with a variant without dead keys (`nodeadkeys`), `^` and `` ` `` arrive followed by a space.
- "The keyboard could not be read": set the `keyboard` option of the VM, or give `Sys.Audit` on `/` to the token.
- If the browser shows its own "Paste" button, click it. If it refuses to give the text, press Ctrl+V.
- If a mode does not open within 8 seconds ([adjustable](parametres.md)), the other one takes over.
- Each session is logged. It closes after 8 hours, or if you lose the right.
- The token needs `VM.Console`. If {app} is behind a reverse proxy, it must let WebSockets through.

## Locked VM {#vm-verrouillee}

Proxmox locks a VM during a backup, a migration or a restore. A **blue banner** then shows the task and its progress, and the commands are greyed out. The console and the logs stay open.

- **Stop the backup** needs the “Stop tasks and operations” function and the arming. If the backup covers several VMs, it stops for all of them.
- If you launch an action on a busy VM, {app} offers to add it after the current task. It waits in yellow, with an estimated time, then starts by itself.
- Only one action can wait per VM. It is dropped after 4 hours (`operations.verrou.attente-max`).

### Stale lock {#verrou-reste}

A crashed backup or migration sometimes leaves its lock behind, with no task running. The **Stale lock ›** badge shows the task that set it and its errors.

- **Unlock the VM** removes the lock through the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance). You need the “VM configuration” function and the arming.
- Unlocking is refused if a task still holds the VM.
- “rollback” lock: the rollback to a snapshot did not finish, and the disks may be from two different dates. Unlock the VM, then roll back again **before starting it**. Until then, the **Unfinished rollback ›** label stays at the top of the page and **Start** reminds you of it.

## Delete a VM {#supprimer}

A deletion erases the VM and its disks, **with no way back**. You will see here the choices of the window, then the protections that keep you from deleting the wrong machine.

1. Open the **…** menu, then click **Delete**.

2. Retype the VM name (for several, “delete 6 VMs”). A running VM is shut down first. **Force stop right away** skips the clean shutdown, at the risk of cutting the system in the middle of its work.

3. Tick its backups if they must disappear with it, arm, then confirm.

- A **protected** VM can be neither deleted nor overwritten by a restore. The **⋯** menu protects it, or removes the protection.
- A backup is not deleted with the VM if another datacenter writes, or may write, to the same storage (NAS or PBS). The window says so.
- A VM that is being moved to another datacenter cannot be deleted.
- The VM is also removed from the scheduled backups that take it. The window names them.
- **Convert to template** has no way back either. The VM must be stopped, and its name must be retyped.

### Checking the machine {#verification-de-la-machine}

A VM number can be reused. Just before destroying or overwriting, {app} therefore checks that the number still holds the machine you confirmed.

- It compares the creation date, the SMBIOS uuid, the vmgenid and the MAC addresses. If one of them has changed, or if the machine has been deleted, recreated or restored in the meantime, the action is refused.
- A machine with none of these markers is flagged in the window. This is the case of a container without a network card, or of a VM from an old Proxmox. The action must then start within 120 seconds, waiting included (`operations.identite.sans-repere`). After that, confirm again from its page.
- The same check comes before bulk actions and those in several steps. A VM recreated under the same number is left out. Only a bulk start is not subject to the delay.

### After the deletion {#apres-la-suppression}

The page of a deleted VM can still be opened. It says who deleted it and when, and what remains of it: its backups, a scheduled backup or an HA resource to **Clean up**. **Restore the latest backup** brings it back from a PBS.
