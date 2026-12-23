# {app} — documentation

{app} brings three spaces together, each with its own help:

- **Infrastructure** is for running the **Proxmox VE datacenters** and the **Proxmox Backup Server servers** from a single place.
- **Lab** gives self-service test environments.
- **Clients** is for monitoring and troubleshooting clients.

The help is read in the application, through the **Help** menu limited to your spaces, and in `docs/en/` (French original in `docs/`). Screenshots come from the demo (“Paris DC1” in production, “Lyon Lab” for testing, “Metz” for the clients, “PBS Paris”): their names and figures are made up.

![Dashboard](../images/dashboard-en.png)

Each section below is a help, whose first page is its home. The “Common” pages are added to each of them ([add a page](developpement.md#documentation)).

## Infrastructure

For the infrastructure team: administrators, Proxmox operators, read-only users.

- [The Infrastructure space](espace-infrastructure.md) — who it is for, where to start.

### Setting up

- [Installation](installation.md) — containers, configuration, sign-in, updates.
- [First steps](premiers-pas.md) — API tokens, adding a datacenter or a PBS.
- [Security and safeguards](securite.md) — roles, arming, one window per action, audit.
- [Permissions](droits.md) — roles, functions, scopes and “view as”.
- [Settings](parametres.md) — adjustable delays, thresholds and options.
- [Integrations](integrations.md) — mail, Teams, Odoo and the Clients space connectors.

### Using

- [Dashboard](dashboard.md) — widgets to arrange, load per node, connection dots.
- [Datacenters and nodes](datacenters.md) — the nodes of each datacenter and a node's page.
- [Management](pilotage.md) — for management: lab usage, costs, purchase decisions.
- [Health](sante.md) — what is checked, the thresholds, what to do.
- [Inventory](inventaire.md) — search, filters, bulk actions.
- [Create a VM](creer-une-vm.md) — step by step, 7 illustrated steps.
- [Docker](docker.md) — VM containers and stacks: connection, actions, editing, logs, terminal.
- [Logs](journaux.md) — nodes, VMs and containers: search, Top 5, pattern alerts.
- [VM page and console](fiche-vm.md) — everything about a VM, console included.
- [Tools](outils.md) — evacuate, bring back, rebalance, move disks.
- [App templates](modeles-applications.md) — install an app in a VM from a template, on screen or by MCP.
- [Reports](rapports.md) — Capacity on failure, updates, Ceph, network.
- [Network](reseau.md) — sites, links, VLANs, open ports, tunnels, firewall, UniFi.
- [Reverse proxy](reverse-proxy.md) — Traefik and HAProxy sites: name → IP:port, access to grant.
- [Ceph](ceph.md) — status, capacity, OSDs, and what to do for each message.
- [Proxmox Backup Server](pbs.md) — datastores, content, token rights, jobs.
- [Tasks, operations, audit and exports](taches-audit.md) — task tracking, operations, audit log, CSV export.
- [Proxmox links and CLI equivalent](liens-proxmox.md) — open Proxmox or the equivalent command.

### When something goes wrong

- [Troubleshooting](depannage.md) — common error messages and their causes.
- [Break-glass](secours.md) — root access without {app}, cutting {app} off, coming back, test checklist.

## Lab

For developers, support and consultants: test environments ready in a few minutes.

- [The Lab space](espace-labo.md) — who it is for, where to start, the lab's words.
- [Lab guide](labo.md) — create, use and extend an environment.
- [{app} through Claude (MCP)](labo-mcp.md) — Claude Code reads the infrastructure, creates your test VMs and performs the usual actions (personal key).
- [Claude's tools by area](mcp-outils.md) — the MCP tools of each area, with their effect.
- [MCP server tools](mcp-changelog.md) — the list of tools, area by area, and what each one returns.

### For administrators

- [Lab administration](labo-admin.md) — settings, safeguards, templates, quotas, requests.

### Evolving the application

- [Development](developpement.md) — architecture, fake Proxmox, tests, conventions.

## Clients

For support, consultants and client operators.

- [The Clients space](espace-clients.md) — who it is for, where to start, the space's words.
- [Clients space guide](clients.md) — home, client page, checks, operations.

### For administrators

- [Clients space administration](clients-admin.md) — registry, operations catalog, deployment, destruction.

## Common

Useful to everyone, added to each help.

- [Functions by menu](fonctions.md) — each sidebar menu, its functions and their help page.
- [Navigation and shortcuts](navigation.md) — spaces, sidebar, Ctrl+K palette, theme, Trash (recycle bin).
- [My account](compte.md) — identity, password, rights.
- [Themes](themes.md) — choose your theme, default theme, add a theme as a .zip.
- [Operation numbers](numeros.md) — reading a number such as 11131.26A-42, objects and functions.
- [Export and import the configuration](configuration.md) — parts, encrypted or excluded secrets, check before import.
- [{app} status](etat-wilco.md) — flow diagram: core, database, portal, connectors, alerts.
- [{app} architecture](architecture.md) — the parts, two diagrams, glossary (PDP, PEP, tunnel, vault, passkeys).
- [Metrics and Prometheus](metriques.md) — fine chart history, /metrics page, exporter and metrics.
