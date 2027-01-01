# Network {#reseau}

The **Network** report replaces hand-maintained diagrams. It shows how your sites are linked, through which gateways they go out, which ports are open and where each VLAN runs. {app} builds it by reading the Proxmox VE and PBS APIs every 10 minutes, without ever writing anything on Proxmox or on a firewall.

![Network](../images/page-reseau-en.png)

## At a glance {#en-resume}

- **[Report](#lire)**: see the state of the links between your sites and the items to handle.
- **[Full diagram](#tout-le-detail)**: find a VM, an IP or a VLAN on the network.
- **[Tunnels](#tunnels)**: declare your IPsec VPNs and follow their state.
- **[Firewalls](#acces-pare-feu) and [devices](#appareils)**: complete the report with your firewalls, your switches and UniFi.
- **[Bridges](#aligner-les-noms) and [cards](#epingler-les-cartes)**: give the network the same names on all the nodes.

## Read the report {#lire}

Start here to know whether everything is properly linked. The steps go from the overview to the details of a site.

1. Open **Reports**, then the **Network and tunnels** tile.

2. Look at the **diagram**: a VPN that is up is green, negotiating is orange, down is red. A direct link is orange-brown. A click on a site opens its section.

   ![Diagram of the sites](../images/reseau-1-en.png)

3. Read **Links between sites**: the type of link, the latency and the state, with the reason for a link that is down.

   ![Links between sites](../images/reseau-2-en.png)

4. Open the section of a site. The points of attention come first, then the **gateway**, the **ports** and the hosts per network.

   ![Gateway, ports and hosts](../images/reseau-3-en.png)

5. Further down, the **VLAN** block has one badge per VLAN. A click opens its panel: subnet, gateway, bridge and VMs.

   ![The VLANs](../images/reseau-4-en.png)

6. Click **Read now**, the icon at the top right, to read everything again at once.

## Good to know {#bon-a-savoir}

- **Only items to handle**, checked by default, folds the sites that have no problem.
- Without a declared tunnel, the sites are linked by their pings. The line is dotted, and red when there is no answer.
- You only see the datacenters you can read in full, and the PBS servers if you have access to them.

## All the details {#tout-le-detail}

The full diagram shows every network, gateway and host. Use it to locate a machine or to understand which way it goes.

1. In the report, click **Full detail**.

2. Choose a datacenter (**All** by default), or search for a VM, a host, an IP, a network, a VLAN, a bridge or a device. The result is highlighted on the diagram.

3. Read the **diagram**. A gateway that is a VM has an orange frame. An unknown gateway is dotted, with **identify**. The **Open ports**, **VMs and VLANs** and **Network path** options add layers.

   ![The full diagram](../images/reseau-5-en.png)

- A gateway that is a VM is a **point of attention**: if its node goes down, the hosts lose their way out.
- An unknown gateway, different or missing ways out and whatever could not be read are flagged too.
- Under the diagram, the **Open ports** and **Hosts** tables can be exported to CSV.

## Declare an IPsec tunnel {#tunnels}

Declare your tunnels so that the report knows which sites they link. {app} does not create any VPN: it follows the state of those that exist.

1. In **IPsec VPN tunnels**, click **Declare a tunnel**.

   ![The tunnels](../images/reseau-7-en.png)

2. Fill in the name, the two ends and the networks on each side (CIDR, comma-separated), then **Save**.

   ![Declare a tunnel](../images/reseau-8-en.png)

- The tunnel links the datacenters that carry these networks.
- Its **state** is read on the firewalls and UniFi: *up*, *negotiating*, *not up*, *missing from the firewall* or *not read*.
- A tunnel found on a firewall but not declared is shown too.

## Give access to a firewall {#acces-pare-feu}

To know the real state of the tunnels, {app} must be able to query your firewalls. Read-only access is enough.

1. Click the badge of the gateway (“pfSense · 2/3 tunnels up”), or **firewall access** on its card.

   ![Firewall access](../images/reseau-6-en.png)

2. Choose the **Type** and the **Access**, fill in the address and the key, then **Save**. **Read now** reads again at once.

| Type | Access |
|---|---|
| pfSense | REST API (pfSense-pkg-RESTAPI v2 package or pfSense Plus, API key) or SSH |
| Stormshield | API, read-only account |
| strongSwan (Shorewall) | SSH |

- Over **SSH**, {app} uses the [maintenance SSH key](integrations.md#cle-ssh-de-maintenance). Put it on a read-only account, preferably with `restrict`.
- Limit the sudo of this account to `swanctl --list-sas`, `swanctl --list-conns` and `ipsec statusall`.
- The host key of the firewall is remembered at the first read.
- The secret is encrypted and never shown again. You have to retype it if the address, the type or the mode changes.

## Add a device or a UniFi controller {#appareils}

Proxmox does not know your routers or your switches. Add them from the detail page so that the diagram can name them.

- **Add a device** asks for a name, an IP, a role (gateway, firewall, router or switch) and a description. A gateway that has the same address takes its name.
- **Add a UniFi controller** asks for a name, an address, a site (initially `default`) and an API key, which is encrypted.
- {app} reads UniFi in read-only mode. The report gains the devices, the gateway, the **UniFi port** of each host and the state of the site-to-site VPNs.

## How the report reads the network {#reference}

This section explains where each piece of information comes from. It helps you when the report shows an unexpected value.

### Gateways and VLANs {#passerelles-et-vlan}

- The **gateway** is that of the host's default route. {app} looks for it among the VMs and containers, then the nodes, the PBS servers and the added devices. Otherwise, it is **unknown**.
- A PBS is placed in the datacenter that has a node on the same network.
- A **VLAN** has the name you give it (pencil), otherwise the alias of its SDN VNet, otherwise “VLAN n”.
- The network of a VLAN comes from a node interface. Failing that, it is deduced from the addresses of the VMs and marked “≈”.

### Open ports {#ports-ouverts}

Open ports are deduced from the configuration, not from a network scan.

| Flow | Source |
|---|---|
| Nodes → PBS, 8007/tcp | The datacenter's PBS storages |
| PBS → PBS, 8007/tcp | A PBS's remotes |
| Nodes ⇄ nodes: 5405–5412/udp, 22/tcp, 60000–60050/tcp | Cluster of several nodes |
| Source → nodes | Inbound rules of the datacenter PVE firewall |
| All → VM | Rule of a VM that opens a sensitive port to all |

- The PVE firewall of a VM only counts if it is active in three places: at the datacenter, in the VM and on its network card.
- A **sensitive port** (22, 3389 and 8006, adjustable) open to all sources is **to check**.
- A port open towards a VM where **nobody listens** is flagged.
- A database open to the whole network, or an exposed service, becomes a point of attention ([Services](rapports.md#services)).

### Network path {#chemin-reseau}

- After each read, each node reached by the maintenance SSH key traces its path to the gateway of the other datacenters and to each PBS. It uses `traceroute`, `mtr` or `tracepath`, without changing anything.
- “not read” says why: key missing, node offline or script too old. In the last case, click **Update the script** in [Integrations](integrations.md#cle-ssh-de-maintenance).

## Align bridge names {#aligner-les-noms}

Health shows “Network with different names” when a bridge links the same ports but has another name depending on the node. {app} can rename them for you.

1. Click **Align names**. For each node, the window shows the old name, the new one and the VMs affected.

2. Change a target name with **Edit** if needed. The suggested one is used by most of the nodes.

3. Arm, then click **Apply**.

- Nodes are handled one at a time: the bridge is recreated, the network reloaded, then the VM cards reconnected. A card that could not be reconnected is listed in the summary.
- A VM connected to this bridge loses the network for a few seconds. If the bridge carries an address (Ceph, storage, migration), that network is cut for a moment, and the window says so.
- A failure puts the old bridge back and stops the operation. The node also puts it back by itself if it no longer answers {app} (`noeuds.reseau.retour`). Without a maintenance key, or with a script that is too old, nothing is therefore renamed.
- **Stop** cancels what is not applied yet. If the bridge is already renamed, the cards are still reconnected.
- Some cases are greyed out and never touched: the management or corosync interface, the bridge that carries the VM of {app}, the one of a VLAN or of the SDN, an ambiguous bond, a name already taken, and a node with pending network changes.
- If the cards of a VM, the SDN or the addresses of the cluster cannot be read, nothing is renamed and the reason is given.

## Pin card names {#epingler-les-cartes}

A physical card that holds the same place can also have another name depending on the node (`nic0` here, `ens18` there). Pinning sets its name. It is done in the same window, in the **Physical cards** section, and it **restarts each node**.

1. Check the suggested target name and the command shown (`pve-network-interface-pinning generate --interface ens18 --target-name nic0`). {app} prefers a `nicN` already used, otherwise the most common name.

2. Check the nodes, unchecked at the start, then click **Pin and restart**. You must arm and have the maintenance rights.

### What happens {#epinglage-deroulement}

- The nodes go one at a time through the [node maintenance](outils.md#maintenance-dun-noeud). Each one is checked, emptied, pinned, restarted and read again, then its VMs come back.
- Pinning goes through the maintenance SSH key, with an up-to-date script. It first saves `/etc/network/interfaces`, the SDN and the `.link` files.
- Before restarting, {app} checks that the `.link` exists for the MAC address, that the target name is free, that only the name has changed, and that the address and gateway are intact.
- If a check fails, the backup is put back, the node is not restarted, its VMs come back and the operation stops with the reason.
- The node comes back with the same IP, because its address is on the bridge.
- During the operation, **Apply** (bridges) is refused on this datacenter.

### Excluded cards {#epinglage-exclusions}

- These are greyed out: a card that itself carries an address (or its VLAN `card.N`), an OVS bridge, a name already taken and a node with pending changes.
- Before PVE 9, rename by hand: create one `.link` file per MAC address in `/etc/systemd/network`, change `/etc/network/interfaces`, then restart.

## Rights, settings, prerequisites {#droits}

Here is what {app} and your account need for the report to be complete.

- **Your account**: declaring or changing a device, a tunnel, a VLAN, an access or a controller needs the “Datacenters and PBS servers” function. Each change is logged, never a secret.
- **The Proxmox token**: `PVEAuditor` on `/` is enough. To read addresses through the agent, it also needs `VM.GuestAgent.Audit` (PVE 9) or `VM.Monitor` (PVE 8).
- **The PBS token**: `Sys.Audit` on `/system` and `Remote.Audit` on `/remote`.
- **The network**: the `api` container must reach the API (HTTPS) or the SSH of the firewalls, and each UniFi controller (443 or 8443).
- **The settings**: *Network report re-read*, *Ports to check*, *Hops*, *Firewall tunnels* and *UniFi* ([Settings](parametres.md#interface)).
