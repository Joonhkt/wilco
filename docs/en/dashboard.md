# Dashboard {#tableau-de-bord}

The dashboard is the home page of {app} (`/`). It brings together **widgets** that everyone chooses and arranges in their own way, to see at a glance the state of the infrastructure, the clients and the lab. Here you will find how to compose yours and what each widget shows.

![Dashboard](../images/page-dashboard-en.png)

## At a glance {#en-resume}

- **[Arrange](#etapes)**: add, move and remove widgets.
- **[Views](#lectures)**: open a ready-made view on capacity, management or support.
- **[The widgets](#les-widgets)**: choose from the full list.
- **[Wall screen](#ecran-mural)**: show the state of the infrastructure in large on a wall.
- **[Print](#imprimer)**: keep a dated copy, or paste the status into a ticket.

## Arrange your dashboard {#etapes}

These steps compose your own layout. Only you can see it.

1. Open **Dashboard**, then choose a view: **My layout**, **Capacity**, **Management** or **Support**.

   ![Views and pencil](../images/dashboard-1-en.png)

2. Click the **pencil** to open edit mode. Nothing is kept before **Save**.

   ![Edit mode](../images/dashboard-2-en.png)

3. Click **Add a widget**, search for it by name, then click its card.

   ![Widget catalog](../images/dashboard-3-en.png)

4. Adjust each widget: **←** and **→** to move it, **S**, **M**, **L**, **↔** for its width, the cross to remove it.

   ![A widget's controls](../images/dashboard-4-en.png)

5. Click **Save**, or **Cancel** to leave everything as before.

   ![Save](../images/dashboard-5-en.png)

## Good to know {#bon-a-savoir}

- Hover over an element of a chart (or Tab to it) to see its value, its total and its threshold.
- A click on CPU, RAM or Storage, in the header, leads to the [datacenters](datacenters.md).
- If a widget follows a datacenter, one tab per datacenter appears. A red dot marks one that is unreachable.

## What everyone sees {#ce-que-chacun-voit}

Not everyone has the same home page. {app} takes the first layout that exists, in this order:

1. **Yours**, if you have saved one.
2. **Your role's**. If you have several roles, the widest one wins.
3. **The one shipped** with {app}: the datacenter map, **To handle** and **Ongoing** for the infrastructure, [management](pilotage.md) for the managers.

A widget outside your rights is never shown. The figures of the header cover all the datacenters read, and a missing one is named next to them (“without Lyon (unreachable)”).

## Views {#lectures}

A view is a ready-made layout that answers a question without anything to compose. The chips under the header offer those your rights open.

| View | Content |
|---|---|
| **Capacity** | RAM trend, where the RAM goes, against the thresholds, little-used vCPUs. |
| **Management** | [Management](pilotage.md): purchase decision, return on investment, costs, lab. |
| **Support** | Client status, clients to handle, incidents, availability, certificates, operations, ongoing. |

**⋯ › Take it into my layout** makes it your draft, to edit then save. A view also has its direct link, for example `/?reading=capacity`.

## Header {#en-tete}

The header gives the CPU, RAM and storage of all the datacenters. On the right, **Refresh** reads everything again, the pencil opens editing, and the **⋯** menu offers **Print**, **Copy status**, **Wall screen** and **CLI equivalent**.

## Editing the dashboard {#modifier-le-dashboard}

Here is everything that edit mode allows, once opened with the **pencil**. A dashboard holds 30 widgets at most. On a phone, they are stacked.

| Action | How |
|---|---|
| Add | **Add a widget** opens the catalog, limited to your rights. **Search for a widget** looks in the names and the descriptions. |
| Start from a ready layout | Open a [view](#lectures), then **⋯ › Take it into my layout**. |
| Remove | The widget's cross. |
| Move | Drag, or **←** / **→**. |
| Resize | **S**, **M**, **L**, **↔**. |
| Adjust | The sliders set the datacenter (follow the tab, all, or one), the period, the number of rows, etc. |
| Back to default | Your layout is forgotten, and you get your role's layout back. |

### Default layouts of the roles {#mises-en-page-par-defaut-des-roles}

An Infra admin can prepare the home page of others. In edit mode, they choose the role under **Layout:** (Infra admin, Proxmox operator, Support, Management), compose the page, then click **Save for role**. This change is logged.

## The widgets {#les-widgets}

This table lists all the widgets of the catalog. Those that need an explanation are detailed just after it.

| Widget | Content |
|---|---|
| Datacenter map | Datacenters, nodes, RAM, Ceph, PBS ([below](#carte-des-datacenters)). |
| To handle | The five most severe points of [Health](sante.md). A counter opens Health filtered on its severity. |
| Ongoing | Running or pending operations, then the recent failures. The crossed-out eye icon **hides** a row or its kind ([details](taches-audit.md#masquer)). |
| Gauges | CPU, RAM, storage, running VMs, nodes online. |
| Load per node | CPU and RAM bars ([below](#charge-par-noeud)). |
| VMs by state, by datacenter or node | A click opens the filtered inventory. |
| Ceph | Status and raw capacity, to the [Ceph](ceph.md) page. |
| Recent operations | Latest operations, to their log. |
| N+1 capacity | Is the loss of a node absorbed? ([report](rapports.md)). |
| PBS backups | Datastore usage, failed jobs. |
| Lab, costs, purchase decision, return on investment | The management view: [Management](pilotage.md). |
| Key figures | Running VMs, nodes online, points to handle, failures in 24 h. |
| Half-circle gauges | CPU, RAM, storage (24 h maximum as a line), VMs by state. |
| Datacenters as gauges | Per datacenter: RAM, CPU, Ceph or storage, N+1, RAM of each node. |
| RAM by datacenter, by node | Pie chart; bars used, reserved N+1, free ([below](#reserve-n1)). |
| Tasks this week | Successful and failed, day by day. |
| PBS backups as rings | Usage of each datastore, failed jobs. |
| RAM trend | Curve, projection and days before the threshold ([below](#tendance-de-la-ram)). |
| Where the RAM goes | Total, N+1 reserve, used, free. |
| Against the thresholds | RAM, Ceph and PBS against the RAM threshold (80%) and the critical threshold (90%). The blue line is the 24 h maximum. |
| vCPUs given and CPU used | One dot per VM. Those with at least 2 vCPUs that stayed under 10% over 24 h are flagged. |
| Node CPU over 24 h | One curve per node. |
| Ceph fill | Half pie at the [Health](sante.md) thresholds, status, OSDs, free space. |
| RAM by hour | The highest value of each hour, per node. Orange beyond the RAM threshold. |
| Who takes the RAM | The running VMs with the most RAM, the rest in grey. A click opens the page. |
| Nodes as rings | RAM of each node, its VMs, its CPU over 24 h; RAM peak flagged. |
| Client status | No issue, to watch (alert, orange check) or in incident (probe or VM down, red check). A click on the legend opens the clients in that state. |
| Operations over 14 days | Operations run on the clients: updates, others. |
| Availability | The least available clients, day by day (the worst of their services), and what is wrong. |
| Certificates | One square per client, orange or red if it expires soon. Hovering gives the client and its state. |
| Clients to handle | Clients in incident or to watch, worst first (number of rows adjustable). A click opens the client, **All** opens the clients home. |
| Incidents | The worst day across all clients, as a calendar (days kept: [Settings](parametres.md)). Hovering names the clients involved. |

### Datacenter map {#carte-des-datacenters}

- The header of a card shows the state of the datacenter, a padlock (production) or a flask (test), and an **N+1 shield**.
- Each node has its tile: a ring for the RAM and the CPU curve of the last 5 minutes, live. Its edge is orange above 80% of RAM, red if the node is offline.
- If a datacenter no longer answers, its card says so and its curves stop at the time of the outage. They resume by themselves when it is back.
- Under the cards, one strip per PBS shows its datastores and its failed jobs. A dotted line links it to the datacenters that back up to it.

### Gauges {#jauges}

The gauges turn orange at 70% and red at 90%. The CPU is weighted by the cores. The storage counts Ceph in usable capacity and the local disks of the nodes, but not NAS, NFS, CIFS and PBS.

The **Layout** setting offers two presentations:

- **Five rings** (default): CPU, RAM, storage, active VMs and nodes online.
- **One figure, one chart, one table**: the most loaded resource in large type, the CPU and the RAM over 24 hours, then the five figures as a table. Storage has no history.

### Load per node {#charge-par-noeud}

Each node has a row, under a **Total** row split by node. The solid part shows the current load, the dotted part the maximum over 24 hours and the vertical line the 80% threshold. The percentage is shown on hover. A node without statistics is **hatched** ([Health](sante.md#datacenters-et-noeuds)).

![Load per node](../images/dashboard-datacenter-en.png)

### RAM trend {#tendance-de-la-ram}

This widget estimates in how many days the RAM will reach its threshold (“94 days before 80%”). It adds up the Proxmox history of each node, over a month or a year.

- It computes the slope of the maximum of each day over the last 30 and the last 90 days (adjustable), then keeps the steeper one.
- Under the value, it says which pace it used. The tooltip gives both slopes.
- It shows **stable** if the RAM does not rise.

### N+1 reserve {#reserve-n1}

This is the RAM a node would have to take over if the largest of the others went down. The RAM used by the VMs of that large node is shared between the remaining nodes, within the limit of their free RAM.

## Wall screen {#ecran-mural}

The wall screen (`/wall`) is a dark full-screen view, readable from afar, for a screen in an office or a control room. It is refreshed at the pace of the dashboard.

- It shows each datacenter in large, with its RAM, its CPU, its storage and one dot per node.
- It also shows the points to handle (the first three critical ones are named), the running VMs, the clients with an incident and what is running.
- The cross goes back to the dashboard. To compose other walls, open [Reports › Wall screens](rapports.md#ecrans-muraux).

## Print {#imprimer}

The **⋯** menu offers two ways to share the state of the moment.

- **Print** opens a clean, dated view that your browser can save as a PDF.
- **Copy status** copies a dated sentence to paste into a ticket: “14:32: 3 of 3 datacenters responding, 0 critical, 1 alert, 2 failures in 24 h”.

## Refresh {#rafraichissement}

The dashboard keeps itself up to date, every 30 seconds and at the end of each task. The costly widgets (health, Ceph, N+1, PBS, management, trend) are only read again every 5 minutes, or when you click **Refresh**.

If a read takes longer than the **Dashboard read timeout** (8 seconds by default, Settings › Interface), the widget keeps its last figures and a banner gives their time (“Data from …”). The cause is a datacenter or a PBS that is unreachable, or slow. The [connection badge](navigation.md#connexion-aux-infrastructures) says which one.
