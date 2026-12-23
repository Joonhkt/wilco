# Proxmox links and CLI equivalent {#liens-proxmox-et-equivalent-cli}

Some things are better done in Proxmox itself, or checked from the command line. This page shows you how to go from {app} to the Proxmox interface of the object you are looking at, and how to get the command that matches an action.

![Proxmox links and CLI equivalent](../images/page-liens-proxmox-en.png)

## Steps {#etapes}

These steps use the **Web links** page, which brings together the interface of each datacenter, node, PBS and datastore.

1. Open **Web links** (bottom of the menu, above **Help**): one card per datacenter and per PBS.

   ![One card per datacenter](../images/liens-proxmox-1-en.png)

2. Click the orange button (**Proxmox VE**): the datacenter's Proxmox interface opens in a new tab.

   ![Open Proxmox](../images/liens-proxmox-2-en.png)

3. Click a node's address to open it directly.

   ![A node by its address](../images/liens-proxmox-3-en.png)

4. If you have many cards, type a datacenter, node or datastore name, or choose a type.

   ![Search a link](../images/liens-proxmox-4-en.png)

5. After adding a node or datastore, click the **↻** button (**Regenerate the links**) on the card to read the links again.

   ![Regenerate the links](../images/liens-proxmox-5-en.png)

## Good to know {#bon-a-savoir}

- Links open with your usual Proxmox account.
- If a fallback URL is in use, all links open the URL that answers.

## Links to the Proxmox interfaces {#liens-vers-les-interfaces-proxmox}

The **Web links** page is not the only way to Proxmox. You will see here the shortcuts, when the links are updated and who can see them.

- On the page of a VM, a node or a storage and in the inventory, the link icon opens the object in Proxmox.
- With **Ctrl+K**, type the name of a datacenter or a node, then “Proxmox interface”.
- The same cards are at the bottom of the [Tools](outils.md) page.
- Links are read when the datacenter or the PBS is added, then kept. If it does not answer at that moment, the card shows “Nodes not read yet”, and the links arrive as soon as it answers.
- **Regenerate the links** requires the “Datacenters and PBS servers” function. The footer of the card gives the date of the last generation.
- To see the address of a datacenter, you must be able to read the **whole** datacenter. The token, the CA or fingerprint and the fallback URLs stay reserved to the “Datacenters and PBS servers” function.

![Web links](../images/liens-en.png)

## Datacenter page {#fiche-datacenter}

The page of a datacenter brings together its cluster, tasks, storages and HA, with a link to the **Proxmox** interface. Open it from **Datacenters**, the inventory, the dashboard or the palette. It is described in [Datacenters and nodes](datacenters.md).

![Datacenter page](../images/datacenter-en.png)

## CLI equivalent {#equivalent-cli}

The **CLI equivalent** button shows the Proxmox commands that do the same thing as the page (`pvesh`, `qm`, `pct`, `ha-manager`, `proxmox-backup-manager`…). Use it to check on a node, or to learn.

- You find it on the pages of VMs, datacenters and PBS, and in the tasks.
- In the dashboard, it is in the **⋯** menu. In the inventory, it is the terminal icon at the end of the filter bar.
