<p align="center">
  <img src="Wilco.Web/wwwroot/logo-grand.svg" alt="wilco logo" width="280">
</p>

<h1 align="center">wilco</h1>

<p align="center">
  One web interface for all your Proxmox VE datacenters and Proxmox Backup Servers.
</p>

<p align="center">
  <a href="docs/en/README.md">Documentation</a> ·
  <a href="#getting-started">Getting started</a> ·
  <a href="LICENSE">AGPL-3.0</a>
</p>

## What it is for

wilco is a self-hosted web interface to run several Proxmox VE clusters and Proxmox Backup Servers from one place. It is made for the
people who look after them every day: see what is there, see what is wrong, fix it, maintain the nodes, and give colleagues the VMs they
need without handing them the keys to production.

![wilco dashboard](docs/images/presentation/dashboard.png)

> **Beta.** Try it on a test cluster first. Screenshots come from the built-in demo: all names, addresses and figures are fictional.

## Where it comes from

I am a system administrator, and I wrote wilco because keeping track of the infrastructure had become a daily struggle.

Proxmox does its job very well. The hard part was everything around it: several clusters on several sites, each with its own interface, and
the same questions coming back every day.

- **What is this VM?** Which system, what runs on it, who uses it, and can it be stopped?
- **Is it up to date, and really backed up?**
- **What happens if a node fails?** Is there enough room for its VMs elsewhere?
- **Which container runs where, and which reverse proxy leads to it?**
- **What does the network look like today**, not on last year's diagram?
- **What needs attention this morning, across all the sites?**

Then there was the work itself. Updating the hosts was always long and complicated, mostly before the first command: which VMs go where, is
there enough RAM on the other nodes, what does Ceph allow, in which order. Patching the VMs was one more round of repeated steps. Setting up
a small, typical infrastructure took far longer than it should, and developers had to wait for it.

wilco started as one page that answered the questions. Then came the actions, the automation, and the safeguards to use it all in production
without fear.

## What makes it useful

### The health of every site on one page

Daily checks on nodes, VMs, storage, Ceph, backups and certificates, sorted by severity. Each point says what to do, and often offers the
button that does it.

![Health page](docs/images/presentation/health.png)

### Everything in one inventory

VMs and containers from every cluster in a single list, with their system, addresses, tags, backups and support status. Search by name, IP,
node or tag, then act on one machine or on many at once.

![Inventory](docs/images/presentation/inventory.png)

### Host maintenance, calculated for you

Pick a node, or the whole cluster. wilco works out where each VM will go, shows the RAM of every target before and after, and says what
blocks. Test the plan without changing anything, then launch it: evacuate, update, reboot and bring the VMs back, in one operation.

![Maintenance plan](docs/images/presentation/maintenance.png)

### Patching by real risk

The software of your VMs and nodes is checked against public vulnerability databases. Flaws that are already being exploited come first,
then exposed software, then the rest. Tick the machines and update them from the report, with a snapshot first.

![Vulnerabilities report](docs/images/presentation/vulnerabilities.png)

### Capacity you can plan

Simulate the loss of a node on real figures. See which resource will run out and roughly when, and which VMs are too big or too small.

![Failover capacity report](docs/images/presentation/capacity.png)

### Services and network, mapped for you

What runs in each VM, on which port, in which version, and whether it is exposed. Docker stacks and containers from every host in one list,
with logs, terminal and updates. Traefik and HAProxy sites are linked to the machine behind them.

The network map is read from the infrastructure itself: sites, links, VLANs, tunnels and open ports. No diagram to maintain by hand.

![Network map](docs/images/presentation/network.png)

### A lab where developers help themselves

The administrator defines everything in advance: templates, network, storage, quotas. Developers pick a model, give it a name, and get
machines that are ready to use, without caring about IP addresses, VLANs or which node has room. Evening shutdown and expiry dates keep it
clean.

![Lab](docs/images/presentation/lab.png)

### API and AI assistants

Everything goes through a REST API, with personal keys limited to the rights, areas and objects you choose. A built-in
[MCP server](docs/en/labo-mcp.md) opens the same functions to AI assistants such as Claude:

> "Why is this VM no longer backed up?"
>
> "Which machines in Paris are out of support?"
>
> "Make me a medium Debian VM to test my fix."

A key never has more rights than its owner. In production, it asks and a person approves, unless it was given a limited mandate.

## Safe in production

- A production datacenter is **read-only until you arm it**, for a limited time.
- Every action has one window that says what will happen, and every action is logged, whether it succeeds or fails.
- Roles apply to a scope: everything, a datacenter, a pool, a VM or the lab. "View as" shows exactly what someone else sees.
- Secrets are encrypted and never sent back to the interface.
- **Nothing depends on wilco.** If it stops, your VMs, HA, backups and Ceph carry on. A [break-glass guide](docs/en/secours.md) explains how
  to work without it, and how to cut it off.

More: [security](docs/en/securite.md), [permissions](docs/en/droits.md).

## Architecture

The core decides, but never talks to Proxmox itself. Connectors do: they are proxies placed in front of your datacenters, and each datacenter
is only reached through its own connector.

![wilco architecture](docs/images/presentation/architecture.svg)

1. You ask, from your browser, through MCP, or through the REST API.
2. The core checks your rights, and that the datacenter is armed if it is a production.
3. It signs an order: single use, valid for a few minutes, for one connector only.
4. The order goes to the connector that serves this datacenter:
    - the **local connector**, shipped with the wilco stack, for the datacenters it can reach;
    - a **remote connector**, in its own VM or LXC on another site. It opens the tunnel itself, so the site needs no inbound port. Add as many
      as you need.
5. The connector checks the order again: signature, expiry, arming.
6. It runs the action, with keys that only it holds.
7. The result is written to the audit log, which can only be added to.

One Docker Compose stack is enough to start, with the local connector. Built with .NET 10. More in
[Architecture](docs/en/architecture.md).

## Getting started

You need a Linux x86-64 machine with Docker Engine 26 or later and the Compose plugin. No images are published yet, so you build them
locally:

```sh
git clone https://github.com/Joonhkt/wilco.git
cd wilco
```

**Demo**, with simulated Proxmox clusters (never expose it, it has no login):

```sh
deploy/build-images.sh 1.0.0-beta.3 demo
docker compose -p wilco-demo --env-file .env.demo --profile demo up -d
```

Then open <http://localhost:8080>. It starts in French: pick **English** on <http://localhost:8080/account>. The demo has its own data and
only answers on this machine. To erase it, run the same command with `down -v` instead of `up -d`.

**Real installation**:

```sh
deploy/build-images.sh 1.0.0-beta.3
docker compose up -d
```

Then follow the [installation guide](docs/en/installation.md) and [first steps](docs/en/premiers-pas.md).

**Development** (.NET 10 SDK, PostgreSQL for the integration tests):

```sh
dotnet build Wilco.slnx
dotnet test Wilco.slnx
```

See the [development guide](docs/en/developpement.md). Comments and commit messages are in English. In the code, interface texts are written in French, with their English translation in `Entities/Resources/Ui/en`.

## Customization

Name, organization, thresholds and integrations are set in *Administration › Settings*. Colors, fonts and logo come from a theme file.

## License

[GNU Affero General Public License v3.0](LICENSE) (AGPL-3.0-only). You can use, modify and share wilco freely. If you distribute it, or
let others use a modified version over a network, you must offer them its source code under the same license.

Third-party components: [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

Copyright (C) 2026 jme
