# Inventory {#inventaire}

The **Inventory** brings together the VMs, templates, LXC containers and Docker containers of all your datacenters. This is where you find a machine, act on one or several at once, and create new ones. The end of the page is about ISO images and templates.

![Inventory](../images/page-inventaire-en.png)

## At a glance {#en-resume}

- **[Search and filters](#rechercher-et-filtrer)**: find a machine by its name, IP, system or state.
- **[Bulk actions](#selection-multiple-et-actions-groupees)**: act on several VMs in a single operation.
- **[New VM](#nouvelle-vm)**: create a VM, an LXC container or a Docker stack.
- **[ISOs](#page-iso-et-images)**: add, mount, move or copy installation images.
- **[Templates](#modeles-cloud-init)**: prepare the templates used to create VMs in a minute.
- **[Readable addresses](#adresses-lisibles)**: share a direct link to a VM or a node.

## Find a VM and act on it {#etapes}

These steps take you from searching for a VM to acting on it, or on several at once.

1. Open **Inventory**, then a datacenter's tab, or **All**.

   ![Inventory tabs](../images/inventaire-1-en.png)

2. Type in the search: name, VMID, node, tag, stack, image, IP or MAC address.

   ![Search](../images/inventaire-2-en.png)

3. Narrow down with the filters: **Status**, **Node**, **Pool**, **OS**, **Tags**. One click checks, several values can be checked.

   ![Status filter](../images/inventaire-3-en.png)

4. Click the name to open the VM page. Right-click: the actions, without opening it.

   ![Right-click on a VM](../images/inventaire-4-en.png)

5. Tick several VMs: the bulk actions bar appears at the bottom.

   ![Bulk actions](../images/inventaire-5-en.png)

6. To keep the list: the **CSV** icon exports it, and the page address remembers search and filters.

## Good to know {#bon-a-savoir}

- **N filtered items**, at the end of the search, counts what the filters hide. A click resets them.
- To create a VM step by step, see [Create a VM](creer-une-vm.md). All the settings of the form are in [New VM](#nouvelle-vm).

## Views and layouts {#vues-et-dispositions}

You can adapt the list to the way you work: what it shows, how it is arranged and where a VM page opens.

- The type buttons (**VM**, **Templates**, **LXC**, **Docker**) are checked and unchecked with a click. A double-click keeps that type alone.
- **Grouping**: **List** shows the VMs alone, with their node on hover. **By node** puts them under their node, with its load.
- **Layout**: a VM page opens in **Full page**, **Side by side** with the list, or in a **Panel** over the list. **Expand** switches it to the full page, **✕** or Esc closes it.
- Your browser remembers these choices. **List** and **Full page** are the defaults.

## Key figures {#chiffres-cles}

The tiles at the top sum up the state of your machines and act as shortcuts. A click on a tile filters the list, and a second click removes the filter. Each tile takes the other filters into account.

- **templates** are counted apart: the total is the sum of the running, stopped and paused VMs and the templates.
- **under HA** is circled in red if a resource is in error or without quorum.
- **pending config** counts the running VMs with a change waiting for the next restart. The tooltip says what is waiting, VM by VM. To apply these changes, tick the VMs, then click **Reboot**.
- **evacuated** counts the VMs that left their node during a maintenance and have not been brought back yet. Their row shows the original node.
- These last two tiles only appear when some VMs are concerned. Pending changes are read again every 5 minutes (Settings). Those of cloud-init are not included: you can see them on the VM page.

## Nodes {#noeuds}

With the **By node** grouping, each node has its own header. Here is how to read it.

- The header of a node gives its running VMs (“7/8”), the state of its HA agent (shield) and its CPU and RAM load. A click collapses the node, and its box ticks all its VMs.
- On the node page, hovering over the RAM splits it between the running VMs, the system, the cache and Ceph.

## Searching and filtering {#rechercher-et-filtrer}

With many machines, search and filters combine to show only the ones you need. You will see here what each of them recognises, and how to share the result.

### Searching {#rechercher}

- The search covers the name, VMID, node, tag, pool, system read by the agent, stack, image, IP address and MAC address. A client's name finds its VMs.
- If you type several words, they must all be found (`docker 01`).
- You can search for a full IP, a part of it (`172.21.3.`, `110.112`) or a network (`172.21.3.0/24`). You can search for a full MAC address or its start (`aa:bb:cc` or `aa-bb-cc`).

### Filtering {#filtrer}

- The [filters](navigation.md#listes-deroulantes-et-filtres) are **Status**, **HA**, **Node**, **Pool**, **OS**, **Tags** and **VNet**. **VNet** only appears if SDN is used.
- **Status** also offers cases to watch:
  - **Without QEMU agent**: the option is disabled on the VM.
  - **Silent QEMU agent**: the VM is running, but the agent does not answer.
  - **Recently restarted**: the VM has been running for less than 24 hours ([adjustable threshold](parametres.md#interface)).
  - **Deleted**: the VM is deleted, but a backup remains. These VMs are shown by default: uncheck to hide them.
- **OS** also offers **Out of support**. The OS column flags a version that has reached its end of life, or soon will.
- The type buttons are not filters: **N filtered items** neither counts nor resets them.

### Sorting and sharing {#trier-et-partager}

- A click on a column title sorts the list. For **CPU** and **RAM**, each click moves to the next sort: allocated, used, then 24-hour maximum. Stopped VMs stay at the bottom.
- The search, type and filters are written in the address (`/inventory?dc=paris-dc1&status=stopped&q=compta`). A copied link therefore gives the same list.

## Rows {#lignes}

A row gives the essentials of a machine without opening its page. This section explains its icons, colours and columns.

- A padlock in place of the status means a Proxmox lock. The grey icon before the name is that of the system.
- **IP** shows the public address, otherwise the one read by the agent. “+N” means there are other addresses.
- **CPU** and **RAM** show the configured value. The fill follows the usage: blue, orange from 80%, red from 95% (RAM thresholds of [Health](sante.md)). The exact usage is on hover, and the shape is set in [Settings](parametres.md#interface).
- **Disk** adds up all the disks of the VM, not only the boot disk.
- “pending config”, in orange, means that changes are waiting for a restart. The tooltip lists them, and the VM page gives the details in **Resources**.
- On the right are the **console**, visible on hover, and the **…** menu of actions. A template can be neither started nor shut down, and has no console.

### Deleted VM {#vm-supprimee}

A deleted VM that still has a backup is greyed, at the bottom of its datacenter. A click opens its page, which tells **Its life**. The only possible action is **Restore**, which creates a new VM from the latest PBS backup. The row goes away when no backup is left, or when the VM comes back.

## Right-click {#clic-droit}

A right-click is the shortest way to an action, without opening the page. Its menu depends on the item you point at.

- On a **VM**: power, console, migration, backup and disk moves.
- On a **VM ticked among several**, the action applies to all the ticked VMs, and the menu says so: “Start the 3”.
- On a **node**: maintenance, reboot, creation, VMs of the node and updates.
- On a **storage**: the storages of the node. On the **tab of a datacenter**: creation, inventory and reports.
- All these menus offer **Open in Proxmox**.

When a datacenter is chosen, its arming button is in the Inventory header. It is not in **All**.

## New VM {#nouvelle-vm}

**Create** opens a form for a VM, an LXC container or a Docker stack. It needs the **VM creation and deletion** function. Everything is already chosen, based on your latest choices on this datacenter. This section explains each setting, in the order of the form.

### Datacenter and name {#nouvelle-vm-nom}

- From **All**, {app} asks which datacenter to create on. A datacenter that is unreachable, or where you do not have the right, is greyed out with its reason.
- The pill at the top of the window changes the datacenter. The node, storage and network are then chosen again, and the rest is kept.
- The suggested **Name** follows that of the last VM created here (web-01, then web-02).
- **Count** creates up to 10 VMs at once (“VMs at once, at most” setting). The names and IPs follow one another. If you change a name by hand, **Restore the sequence** puts the suggested one back.

### System {#nouvelle-vm-systeme}

- **Ready image** starts from a cloud-init template of the [Templates](#modeles-cloud-init) tab: the VM is ready in about a minute. It is the default if the datacenter has one.
- **Install from an ISO** lists the ISOs of the node, with the most recent one checked. **Upload an ISO** adds one.
- **From a template** appears if you have your own templates. A line says whether the template is **ready to use** or **to finish by hand**: without cloud-init (cloudbase-init for Windows), it is cloned as is, with no IP and no system name.
- An incomplete template is greyed out with what it lacks: cloud-init drive, QEMU agent or serial console. You can complete it in [ISOs and images](#page-iso-et-images).

With an ISO, {app} guesses the system from its name, and a click changes it. The hardware follows:

| System | Disk | Network card | QEMU agent |
|---|---|---|---|
| Linux | SCSI | virtio | enabled |
| Windows, VirtIO drivers present | SCSI | virtio | enabled |
| Windows, without the drivers | SATA | e1000 | enabled |
| BSD | SCSI | virtio | not enabled |
| Solaris, Other | SATA | e1000 | not enabled |

- For Windows, the VirtIO drivers are mounted automatically in a 2nd drive. If the node does not have them, **Download the VirtIO drivers** has them downloaded before the creation, and they stay for the next VMs.

### Network {#nouvelle-vm-reseau}

- The **VNet** gives the start of the IP, and you type the **last number**. It is checked as you type: the address must not be taken, in the DHCP range, or that of the gateway. **Take .N** enters the first free one.
- The last number goes from 2 to 254 by default ([adjustable](parametres.md)). The number of the VM is derived from it (172.21.3.2 gives 213002).
- If a PBS still keeps backups of an old VM under this number, the window warns you without blocking.
- A VNet is greyed out if its network is unknown, or if the SDN has not been applied yet. **Add a subnet in SDN** or **Apply in SDN** takes you there.
- **Automatic IP (DHCP)** lets the VNet give the address. The last number is then only used for the number of the VM.
- The list also offers the **bridges** of the node (vmbr0). Without SDN, the first bridge is already chosen. The **VLAN** is optional, and the number of the VM is the next free one.
- On a bridge, the address comes from **DHCP**. Untick it to type a fixed address (192.0.2.10/24) and its gateway. {app} refuses an address that is already taken.
- On a bridge, the address of a VM installed from an ISO is set in its system. Several VMs at once use DHCP. A Helper-Scripts script needs a fixed address, without a VLAN.
- With a ready template, the operation waits for the QEMU agent to give the IP, then shows **ready: IP**. If there is no answer in time, the VM may still be starting.

### First configuration {#premiere-configuration}

With an image or a ready template, one line sums up the first configuration, and **Edit** opens it.

- There you set the user, the SSH keys, the DNS and the package update. **Ready for Docker** adds the Docker key of {app}.
- A pasted text that is not an SSH key blocks the creation.
- The **QEMU agent** of a Linux image is installed at first boot, if the “Templates: snippets storage” setting is filled in ([Settings](parametres.md)). The storage must accept the “snippets” content in Proxmox. Otherwise, the window warns you and the VM is created without the agent.

### Node and resources {#nouvelle-vm-ressources}

- The recommended **Node** is the one with the most free RAM. If the VM fits nowhere, none is recommended and the reason is written below.
- The RAM of the node after the creation turns orange, then red, at the thresholds of [Health](sante.md): 80 and 95% by default, or those of the datacenter.
- If you change the node, the chosen image or ISO is kept when the new node can see it.
- The suggested **CPU** is the best type common to all the nodes, so that the VM can migrate anywhere. If a node is off or unreadable, it is x86-64-v2-AES. **Advanced** lets you change it, but **host** blocks migration to a different node.
- **Pool** and **Tags** can be changed later from the VM page. A tag accepts lowercase letters, digits and `- _ + .`.

For each disk, **Advanced** sets three options:

- **write back cache** speeds up writes, but the last ones are lost if the node goes down. Its default state comes from the Settings.
- **discard** really frees the erased space. It is ticked by default.
- **IO thread** gives the disk its own thread. It is ticked by default, and greyed out on a SATA disk.

The first disk of a template keeps the options of the template.

### LXC container {#nouveau-lxc}

- **Template** offers the container templates of the node and those of the Proxmox repository, downloaded at the start of the creation. **Root access** takes a password and the team's keys.
- **Helper-Scripts script** offers the LXC catalog of community-scripts, read again every night. You choose a script, adjust its values, then click **Run the script**.
- The script runs **as root on the node**, through the maintenance SSH key. It therefore also needs the **Node maintenance** function on the whole datacenter, and a key already tried on that node. In the task menu, **Open the console** shows its output live. If the script does not create the container, the task fails and gives its last error.

### Docker stack {#nouvelle-pile-docker}

- Choose a connected Docker host ([Docker](docker.md)), then give the `compose.yaml`: pasted, read from a URL, or taken from a supplied template. The `.env` is optional, and its content is masked.
- The URL cannot point to {app}, nor to a loopback or link-local address. An address on the private network must be listed in [Docker: allowed private addresses](parametres.md#operations-sur-les-vm-et-les-nuds).
- **Create the stack** checks the files, pulls the images, then starts the stack.

### After the creation {#apres-la-creation}

You can follow the creation in the task banner. If the VM is in no scheduled backup, the [operation page](taches-audit.md#page-dune-operation) offers **Add to “…”**. This needs the **Node maintenance** function.

## High availability {#haute-disponibilite}

High availability (HA) restarts a VM on another node when its own goes down. In the list, a shield gives its state. It is green when the VM is started, grey when it is stopped and red in case of error.

## Multiple selection and bulk actions {#selection-multiple-et-actions-groupees}

The same action can apply to several machines at once. Tick VMs, a node or the whole list: the bulk actions bar appears at the bottom of the screen. You can place it at the top in [My account](compte.md). Hovering over a greyed button gives the reason.

![Selecting a node and bulk migration](../images/inventaire-groupe-en.png)

### The actions {#actions-groupees}

- **Copy** puts one line per VM in the clipboard: name, number, IP, datacenter and node. It is open to every role.
- **Back up** uses the usual storage of each VM by default.
- **Snapshot** takes the same name for all the VMs. **With the RAM** only applies to running VMs. Templates and busy VMs are left out.
- The **▾** arrow of **Snapshot** lets you delete the latest snapshot of each VM, or roll back to it. The ticked VMs must be in the same datacenter.
- **Migrate** shows the plan, with the RAM of each target node and the recommended target.

The **⋯** menu contains the rest:

- **Update packages** updates each VM. Stopped VMs are left out, with their reason ([details](fiche-vm.md#mettre-a-jour-les-paquets)).
- **Upgrade the release** moves Debian VMs to the next version, one at a time, with a mandatory snapshot. The first failure stops everything ([details](fiche-vm.md#monter-de-version)).
- **Relocate** sends the VMs to another datacenter ([details](fiche-vm.md#demenager)). The original, kept stopped, is dimmed in the list.
- **Put under HA** adds the VMs to high availability. **Remove from HA** takes them out, or leaves them there in **ignored** or **disabled** mode.
- **Protect** prevents a VM from being deleted or restored over. **Remove the protection** undoes it.
- **Delete** first shuts down the running VMs. **Force stop right away**, unticked by default, skips the clean shutdown.
- **Schedule an action** opens the [action planner](outils.md#planificateur-dactions) with the ticked VMs.

### What you should know {#actions-groupees-regles}

- **Migrate**, **Relocate**, **Upgrade the release**, **Delete** and **Schedule an action** need VMs from a single datacenter.
- The window shows each targeted datacenter, its VMs and its arming.
- An action starts a single operation per datacenter, with one step per VM and a few VMs at a time. A VM that fails or is refused does not stop the others, except for **Upgrade the release**.
- In the task banner, the title of the operation opens its page. A VM in yellow is waiting for another task to finish. A failed VM shows its reason and its **Log**.
- The audit log keeps a record for each VM.

### From the Vulnerabilities report {#depuis-le-rapport-failles}

From [Reports › Vulnerabilities](rapports.md#failles), the list can open limited to the up-to-date VMs that are waiting for a fix from their distribution. A banner says so, and **See all VMs** removes this limit.

### From the Health page {#depuis-la-page-sante}

In [Health](sante.md), **Select these VMs** opens the inventory limited to these VMs, already ticked. **See all VMs** removes this limit.

![Selection coming from the Health page](../images/inventaire-selection-en.png)

## Export {#export}

To work on the list in a spreadsheet, **CSV** exports the filtered rows, in the order shown ([exports](taches-audit.md#export-csv-des-tableaux)).

## Services {#services}

{app} reads what runs in each VM: websites, databases, Docker containers. You can reach them straight from the list.

- The **Services** column expands the services read in the VM. A website opens, remote desktop gives an `.rdp` file, and SSH copies its command.
- The services of all the VMs are in the [Reports](rapports.md#services). Their **Links** view shows who uses what.

## Readable addresses {#adresses-lisibles}

These addresses can be typed by hand or shared, for example in a ticket, to open the right page directly. The datacenter is written as its name in lowercase without accents, its identifier or its number.

- `/paris-dc1/vm/web1` opens the page of a VM or an LXC, by its name or number. `?tab=…` chooses the tab.
- `/paris-dc1/vm/web1?shutdown` opens the page and asks you to confirm the action. `?reboot`, `?start` and `?stop` do the same.
- `/paris-dc1/host/pve2` opens the page of a node, and `/paris-dc1/vms` the inventory of the datacenter.

If two VMs have the same name, the page gives their numbers: use one of them instead of the name.

## ISOs and images page {#page-iso-et-images}

The `/isos` page shows the ISO images of the storages, per datacenter. You will see here how to add them, mount them in a VM and move them, and how to prepare the templates used to create VMs.

### Adding an ISO {#ajouter-une-iso}

- **Upload** takes a file from your computer. It is refused if the node's system disk, which is used for transit, lacks space.
- **Download** gives an address to Proxmox, which downloads the file itself. The address is in https. http is only accepted on the internal network.
- **VirtIO drivers** suggests the address of the drivers. Once the file is there, the **⋯** menu lets you **Replace with the latest version**.
- **Download to another datacenter**, in the **…** menu of an ISO that came from an address, reopens the window already filled in. You only have to choose the datacenter.

### Using and managing ISOs {#gerer-les-iso}

- Each ISO says which VMs have it in their drive. As long as there is one, the ISO can be neither renamed nor deleted.
- **Insert** puts the ISO into a VM. The **…** menu ejects it from one VM, or from all of them with **Eject everywhere**.
- **Eject all** empties the drives of all the VMs, without ever touching the cloud-init drive.
- Inserting and ejecting need the **VM configuration** function, and only target the VMs within your reach.
- **Rename** goes through the maintenance SSH key. On a local storage, a failure on a node is reported, with **Retry**.

### Moving or copying ISOs {#deplacer-des-iso}

Tick some ISOs, then click **Move to**. Choose **Move** or **Copy**, then the target storage. If you take all the ISOs, you have to retype the name of the storage.

- Each ISO is copied through the maintenance SSH key, then checked (size and sha256 checksum). **Move** only removes the original after this check, and a failure always keeps the original.
- An ISO in the drive of a VM is ejected before the original is removed.
- If the name is already taken on the target, the ISO is skipped, never overwritten.
- A node handles only one move at a time. A margin of space stays free on the target (Settings).
- An ISO that is only on another node is downloaded again from its original address. **Move** also requires its checksum. Otherwise the ISO is refused, with the command to run by hand.

### Templates {#modeles-cloud-init}

The **Templates** tab gathers the cloud-init templates used by **New VM** and the Lab. It has one row per followed image (Settings › Cloud-init) and one column per datacenter.

- Each box gives the number of the template and its state: **up to date**, **image from DD/MM** when a newer one has been published, **Create** when it does not exist yet, or **no. taken** when another template holds this number.
- A click on **Create** or on an outdated box creates or refreshes the template. The old one is kept for 7 days under another number, then deleted.
- Templates refresh by themselves, on Sunday at 04:00 by default, on **test** datacenters only. In production, you have to click the box and arm.
- A template that still has **linked clones** is not refreshed, because Proxmox refuses to delete it. The Lab creates linked clones by default.
- A template that has the expected name (“tpl-debian-13”) is refreshed, even if it was not made by {app}. Any other template found under this number is never copied nor deleted.
- If the template has changed since it was displayed, the operation is refused before the download.

### Preparing a ready-to-use template {#preparer-un-modele}

This wizard turns a source into a cloud-init template, offered first in **New VM**. It opens from the **Templates** tab, or from the **⋯** menu of a VM. The source can be:

- **an official cloud image**, downloaded by the node;
- **an existing VM**, Linux or Windows. It is copied, and the original keeps running. If you untick **Work on a copy**, the VM is stopped then converted **with no way back**, and its name must be retyped;
- **a Windows Server ISO**, installed unattended. You give the edition and the administrator password. The product key is optional: without it, {app} uses the public KMS key. The ISO must already be in ISOs and images.

Then choose the node, the storage and the name, and click **Prepare the template**.

- A check says what is blocking, with a button to solve it: allow snippets on a storage, choose another one, or **Continue without the agent**.
- If a step fails, **Retry** resumes at that step.
- For a copy, **Undo: delete the copy** erases it, after you retype its name.

### Other templates {#autres-modeles}

**Other templates** lists the templates of the datacenter that do not come from the followed images, with what uses them. A template is **ready** if it has a cloud-init drive, the QEMU agent and, for Linux, a serial console. **Complete** adds what is missing.
