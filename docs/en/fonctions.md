# Functions by menu {#fonctions-par-menu}

Looking for where a function is? This page follows the sidebar menus and points, for each function, to the help page that explains it. In {app}, you only see the menus your [permissions](droits.md) open. The selector at the top of the bar switches between spaces.

## At a glance {#en-resume}

- **[Infrastructure space](#espace-infrastructure)**: monitor and operate your datacenters, your VMs and your backups.
- **[Administration](#administration)**: set up {app}, the permissions and the connections.
- **[Lab space](#espace-labo)**: create and manage test environments.
- **[Clients space](#espace-clients)**: monitor and troubleshoot hosted clients.
- **[Common to all spaces](#communs-a-tous-les-espaces)**: manage your account and find help.

## Infrastructure space {#espace-infrastructure}

This is the largest space. Its menus are listed in the order of the sidebar, followed by the administration and the top bar.

![Infrastructure space sidebar](../images/fonctions-1-en.png)

### Dashboard {#tableau-de-bord}

| Function | What it does | Help |
|---|---|---|
| Widgets and gauges | CPU, RAM, storage, load per node, N+1 reserve | [Widgets](dashboard.md) |
| Datacenter map | The state of each datacenter at a glance | [Map](dashboard.md#carte-des-datacenters) |
| Edit the dashboard | Add, move or remove widgets | [Edit](dashboard.md) |
| Wall screen | Show the dashboard full screen in the room | [Wall screen](dashboard.md#ecran-mural) |
| Getting started | The administrator's first steps | [Getting started](premiers-pas.md#pour-commencer) |
| Views | Capacity, Management and Support: ready-made boards, depending on your rights | [Views](dashboard.md#lectures) |

### Health {#sante}

| Function | What it does | Help |
|---|---|---|
| Checks | What needs a look, by severity | [Health](sante.md) |
| Thresholds | The values that raise an alert | [What is checked](sante.md) |
| Handle a point | Fix from the alert, or ignore it | [Handle a point](sante.md) |

### Datacenters

| Function | What it does | Help |
|---|---|---|
| Datacenter list | One card per datacenter, with its nodes | [Datacenters](datacenters.md) |
| Datacenter page | Nodes, storage, Ceph, SDN, pools, HA, replication, mappings, backups, tasks, firewall, options | [Datacenter page](datacenters.md#fiche-dun-datacenter) |
| Storages | Add, edit, remove a storage, prune its backups | [Storages](datacenters.md#stockages) |
| Scheduled backups | Create, run, follow the datacenter's ones (Backups tab) | [Datacenter page](datacenters.md#fiche-dun-datacenter) |
| Node page | State, network, hardware, logs, console | [Node page](datacenters.md#fiche-dun-noeud) |
| Add a node | Brings a server into the cluster | [Add a node](datacenters.md#ajouter-un-noeud) |
| Node maintenance | Drains, updates, restarts and brings the VMs back | [Maintenance](outils.md#maintenance-dun-noeud) |
| Ceph | State, capacity, OSDs, pools, CRUSH rules and CephFS | [Ceph](ceph.md) |

### Inventory {#inventaire}

| Function | What it does | Help |
|---|---|---|
| Search and filters | Find a VM by name, status, node, pool, tag | [Inventory](inventaire.md) |
| Create a VM | New VM, from a ready image or an ISO | [Create a VM](creer-une-vm.md) |
| Clone | Copy a VM or a template, from its page (**…**) | [Clone](fiche-vm.md#cloner) |
| Create an LXC or a stack | The other creations of the **Create** button | [New VM](inventaire.md#nouvelle-vm) |
| Bulk actions | Start, stop, migrate, back up several VMs | [Multiple selection](inventaire.md#selection-multiple-et-actions-groupees) |
| VM page | Summary, snapshots, backups, hardware, console | [VM page](fiche-vm.md) |
| Right click | The actions and links of a row | [Right click](inventaire.md#clic-droit) |

### Docker

| Function | What it does | Help |
|---|---|---|
| Docker hosts | Connects a VM that runs Docker | [Connect a host](docker.md#connecter) |
| Containers and stacks | List, start, stop, edit a stack | [Containers and stacks](docker.md) |
| Logs and terminal | Read the logs, open a terminal in a container | [Logs and terminal](docker.md#journaux) |

### Tools {#outils}

| Function | What it does | Help |
|---|---|---|
| Nodes | Maintenance, add a node (access, checks, network, cluster, hardware), bring a node back, rebalance the RAM | [Tools](outils.md); [Add a node](datacenters.md#ajouter-un-noeud) |
| Ceph (tile of the Nodes group) | Ceph tile, then the action: configure Ceph, restart Ceph on a node, repair and check (PGs, consistency), pause (noout, norebalance), OSDs, pools and quotas, make room, maintenance by zone | [Configure Ceph](outils.md#configurer-ceph); [Make room](ceph.md#faire-de-la-place) |
| Bulk VMs | Free RAM, move disks, change CPU, autostart, HA, Linux system, cloud-init drive, relaunch by migration, firewall profiles, guest agent | [The operations](outils.md) |
| Schedule | Backup and action planners | [Planner](outils.md#planificateur-de-sauvegardes) |
| Optimisations | CPU profile of the hosts, subscription banner | [Optimizations](outils.md#optimisations) |

### Reports {#rapports}

| Function | What it does | Help |
|---|---|---|
| Capacity after a failure | Can the VMs of a failed node restart elsewhere? | [Capacity](rapports.md#capacite-et-n1) |
| Updates | Nodes with pending packages | [Updates](rapports.md#mises-a-jour) |
| Ceph health | Placement groups to adjust per pool | [Ceph](rapports.md#ceph-et-placement-groups) |
| Network and tunnels | Addresses, VLANs, open ports, tunnels | [Network](reseau.md) |
| Services | Listening ports of each VM | [Services](rapports.md#services) |
| Vulnerabilities | Software out of support or with a known flaw | [Vulnerabilities](rapports.md#failles) |
| Backups | Protected VMs, runs, VMs without a recent backup | [Backups](rapports.md#sauvegardes) |
| Installed | One package searched on all VMs | [Installed](rapports.md#installe) |
| Availability | Nodes, clusters and PBS over 30 days, 90 days, 12 months | [Availability](rapports.md#disponibilite) |
| Load and optimization | Peaks, heat map, saturated VMs | [Load](rapports.md#charge) |
| Wall screens | Several walls, each with its own address | [Wall screens](rapports.md#ecrans-muraux) |

### Logs {#journaux}

| Function | What it does | Help |
|---|---|---|
| Read the logs | Lines from nodes, VMs and containers | [Read](journaux.md#lire) |
| Pattern alerts | Warns when a text comes back too often | [Alerts](journaux.md#alertes) |

### Backups {#sauvegardes}

| Function | What it does | Help |
|---|---|---|
| PBS servers | State, capacity, token rights | [Proxmox Backup Server](pbs.md) |
| Datastores | Content, snapshots, cleanup, verification | [Datastore content](pbs.md#contenu-dun-datastore) |
| Jobs | Backup, sync, verification | [Jobs](pbs.md#jobs-du-pbs) |
| A VM's backups | Back up, browse the files, restore | [VM page](fiche-vm.md#sauvegardes) |

### ISOs and images {#iso-et-images}

| Function | What it does | Help |
|---|---|---|
| ISOs | Upload, download, move or copy an ISO | [ISO page](inventaire.md) |
| Cloud-init models | Ready images to create a VM in minutes | [Models](inventaire.md#modeles-cloud-init) |

### Management {#pilotage}

For management, this is the only page in the bar, along with the help and their account.

| Function | What it does | Help |
|---|---|---|
| Lab usage and costs | RAM, teams, trend, monthly cost | [Management](pilotage.md) |
| Purchase decision | In how many weeks to buy, and what | [What to read](pilotage.md) |

### Reverse proxy, Web links, Help {#reverse-proxy-liens-web-aide}

Reverse proxy is at the top of the bar, after Docker. Web links and the help are at the bottom, above Tasks.

| Function | What it does | Help |
|---|---|---|
| Reverse proxy | Traefik and HAProxy sites: name to IP and port; add, edit, remove a site | [Reverse proxy](reverse-proxy.md) |
| Web links | Open Proxmox or PBS, or see the equivalent command | [Proxmox links](liens-proxmox.md) |
| Help | This help, with its search | [Navigation](navigation.md) |

### Tasks {#taches}

| Function | What it does | Help |
|---|---|---|
| My actions | What you started, running and finished | [Tasks](taches-audit.md#bandeau-des-taches) |
| Proxmox tasks | The tasks of every datacenter, as a list or a timeline | [Proxmox tasks](taches-audit.md#taches-proxmox) |
| Conversations | Your “Explain” requests and their solutions | [Conversations](taches-audit.md#conversations) |
| Operation page | Steps, log, interrupt, resume, retry | [Operation](taches-audit.md#page-dune-operation) |
| Scheduled tasks | The operations planned for later | [Scheduled](taches-audit.md#programmees) |
| Operations | The history of operations started from {app} (default tab) | [Operations](taches-audit.md#jobs-historique) |

### Administration

The button is at the foot of the bar. It only appears if your permissions allow it.

| Function | What it does | Help |
|---|---|---|
| Settings | Delays, thresholds and options, without redeploying | [Settings](parametres.md) |
| Integrations | Mail, Teams, Odoo, connectors | [Integrations](integrations.md) |
| Add a production | Link a production outside the stack through its connector | [A production outside the stack](installation.md#connecteur-distant) |
| Datacenters and PBS | Add or edit a datacenter, a PBS, a token | [Getting started](premiers-pas.md) |
| Certificates | Expiry dates, import, ACME | [Certificates](securite.md#certificats) |
| {app} status | Core, database, portal and connectors | [{app} status](etat-wilco.md) |
| Permissions | Accounts, roles, scopes, “view as” | [Permissions](droits.md) |
| Permissions › People | Each person's accounts, roles and scopes, “view as” | [Accounts](droits.md#comptes) |
| Permissions › Roles | Built-in roles and your own, with their functions | [Roles](droits.md#roles-integres) |
| Permissions › People › access requests (at the top) | Accept or refuse a linked group that would make someone admin | [Access request](droits.md#demande-d-acces) |
| Permissions › Objects | Object groups (VMs, pools, storages…) to give a right on | [Objects](droits.md#groupes-d-objets) |
| Permissions › Linked groups | Links an Entra ID or directory group to a role | [Linked groups](droits.md#connexion-par-openid-ou-par-l-annuaire) |
| Permissions › API/MCP keys | Everyone's active keys: rights, revoke | [API/MCP keys](droits.md#la-page) |
| Export / Import | Back up or restore the configuration | [Configuration](configuration.md) |
| Audit log | Who did what, and when | [Audit](taches-audit.md) |
| Bin | Restore what was deleted, 30 days | [Bin](taches-audit.md#corbeille) |

### Top bar {#barre-du-haut}

| Function | What it does | Help |
|---|---|---|
| Search | A page, a tool, a VM (F1 or Ctrl+K) | [Palette](navigation.md) |
| Connection pills | The link with each datacenter and PBS | [Connection](navigation.md#connexion-aux-infrastructures) |
| Bell | What needs your attention | [Bell](navigation.md#cloche) |
| Tasks | Your running and finished operations | [Task banner](taches-audit.md#bandeau-des-taches) |
| Light or dark theme | Changes the display for you only | [Themes](themes.md) |
| Your name | My account and log out | [My account](compte.md) |
| Where to receive each alert | Per family: bell, mail, Teams, webhook | [My account](compte.md#etapes) |
| My destinations | Your Teams and webhook for notifications | [My account](compte.md#etapes) |

## Lab space {#espace-labo}

The first two menus are for every lab user. The others require the right to administer the lab or to grant extensions.

![Lab space sidebar](../images/fonctions-2-en.png)

| Menu | What it does | Help |
|---|---|---|
| My lab | Your test environments, their state and lifetime | [My lab](labo.md#mon-labo) |
| New environment | Creates an environment from a model | [Create an environment](labo.md#creer-un-environnement) |
| All environments | The whole team's, for administrators | [All environments](labo-admin.md#tous-les-environnements) |
| Extensions | Grants or refuses duration requests | [Requests](labo-admin.md#demandes-de-prolongation) |
| Templates and models | Environment models, sizes of single VMs | [Templates and models](labo-admin.md#templates-et-modeles) |
| Lab settings | Where to create, lifetime, quotas, safeguards | [Settings](labo-admin.md#reglages-du-labo) |

## Clients space {#espace-clients}

These menus range from the daily monitoring of clients to the creation of their environment. Some functions open from another menu, given in brackets.

![Clients space sidebar](../images/fonctions-3-en.png)

| Menu | What it does | Help |
|---|---|---|
| Home | All clients and their state | [Home](clients.md#laccueil) |
| Alerts | What needs action at a client | [Alerts](clients.md) |
| New client | Deploys a new client's environment | [Deploy](clients-admin.md#deployer-un-nouveau-client) |
| Registry | Each client's sheet, bulk import | [Registry](clients-admin.md#le-registre-des-clients) |
| Detected clients (in the Registry) | Clients recognised by their VLANs, taken over in one click | [Detected](clients-admin.md#clients-detectes) |
| Compose an environment (in the Registry) | A client's machines, applications and monitoring, in 5 steps | [Compose](clients-admin.md#composer-un-environnement) |
| Application packages (Settings › Clients) | The packages installed on a client's machines | [Packages](clients-admin.md#paquets-dapplication) |
| Catalog | The operations offered on a client | [Catalog](clients-admin.md#le-catalogue-des-operations) |
| Client page (from Home) | Summary, checks, operations, network, history | [The page](clients.md#la-fiche-dun-client) |
| Partners (from the Registry) | The partners and their clients | [Partners](clients.md#partenaires) |

## Common to all spaces {#communs-a-tous-les-espaces}

These functions stay available whichever space is open.

| Function | What it does | Help |
|---|---|---|
| Help | The space's help, common pages included | [Navigation](navigation.md) |
| My account | Identity, password, SSH keys, passkeys, notifications by channel, API/MCP keys and their mandates | [My account](compte.md) |
| Claude Code | Drive the lab with a personal key (MCP) | [{app} by Claude](labo-mcp.md) |
