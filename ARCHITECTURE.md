# How wilco works

The technical side of the [README](README.md): what runs where, who holds which secret, and what changes with the modules. The words and the
accounts created on Proxmox are explained in the [help](docs/en/architecture.md).

## Today: 1.0.0-beta.4

![In beta.4, the core holds the keys of the products](docs/images/presentation/modules-beta4.svg)

| Container | What it does | Keeps |
|---|---|---|
| `web` | Screens. Passes the API, MCP and the consoles on to the core | cookie keys, HTTPS certificate |
| `api` | The core and the local connector | the vault of the local connector |
| `postgres` | Database | inventory, settings, audit log |
| `connecteur` | Remote connector, on another site | its own vault |

Two more: `cles` creates the missing keys at the first start, then stops. `portail` is an optional client portal, off by default.

- **Networks**: `postgres` is on a network with no way out, that only `api` shares.
- **Containers**: no Linux capability and a read-only file system for `web`, `api` and `connecteur`.
- **Database**: the application account cannot touch the audit log. Another account can only read it and add to it, and each line carries a hash
  of the one before.

### The path of a change

1. A person asks, from the screens, the API or MCP.
2. The core checks the rights of the person, and the arming if the datacenter is in production.
3. It writes an order and signs it (ECDSA P-256, SHA-256). An order has a single-use number, names one connector, and lives two minutes at most.
4. The order goes to the connector that serves the datacenter: in the same container for the local one, over mTLS for a remote one.
5. The connector checks the signature, the number, the date, the recipient and the arming. It refuses anything else.
6. It runs the order with its own secrets, on the account of the person when Proxmox identities are on.
7. The connector sends back the result, success or failure. The core writes it to the audit log.

The other products (Docker, proxies, firewalls, automation, monitoring) have no steps 3 to 5 in this version: the core calls them itself. With its
module, each of them gets the seven steps.

A remote connector opens the link itself, over mTLS with a certificate on each side. Its site needs no inbound port.

### Where the secrets are

| Secret | Where |
|---|---|
| Proxmox and PBS tokens, SSH keys, BMC passwords | vault of the connector that serves the datacenter |
| Docker, proxies, firewalls, automation, monitoring | vault of the local connector |
| Key that signs the orders, database password, master key | `cles` volume, apart from the database |

**The limit of this version**: the local connector runs in the container of the core. Its vault is encrypted and is not in the database, but
someone who takes over this container reaches it. A remote connector does not have this limit. This is what the modules change for every product.

## Next: one module per product

![From beta.5, each module runs in the zone that you choose, with its own keys](docs/images/presentation/modules-next.svg)

**One module per product, each in its zone, and you choose the zone.** For something simple, install everything on
the same Docker host: each module stays in its own container, with its own keys. For more separation, put each module in the network of its product. The zones of the diagram are examples.

| Your choice | Good for |
|---|---|
| Every module on the Docker host of the core | one server, one network |
| A module in the network of its product | a backup network or a DMZ that the core must not reach |
| The same module several times | several sites, each with its own secrets |

| | beta.4 | With its module |
|---|---|---|
| Runs in | the container of the core | a container of its own |
| Secrets | one vault, next to the core | one vault per module, never sent to the core |
| Network | the core reaches every product | each module reaches its own product, from the zone that you chose |
| Commands of the product | written by the core | written by the module |
| If the core is taken over | every secret is within reach | no secret of the product to take |

In the diagram, the arrows are the orders: from the core to the module. The link that carries them is opened by the module.

How a module will work:

- **It calls the core**, over mTLS, like a remote connector today. Its zone only needs a way out to the core.
- **It announces what it can do.** The administrator chooses what to accept. A new function waits for a new yes.
- **It receives signed orders only**, and checks each one before it runs it.
- **It sends back the result of each order**, and only that, for the audit log. Its secrets never leave it.
- **It writes the commands itself**: the core says “start this VM”, the module knows how. Proxmox gets there in two steps, beta.5 for the
  container and its secrets, beta.6 for the commands.
- **A passkey can be required in production.** The module checks it itself, so a core that was taken over cannot approve a change alone. Without
  a passkey, the module trusts the orders that the core signs.
- **Without a module**, the pages of its product are not shown. If a module stops, the others go on.

Separating services this way follows [ANSSI-BP-028](https://messervices.cyber.gouv.fr/guides/recommandations-de-securite-relatives-un-systeme-gnulinux)
(R65 and R78). A container is not a virtual machine: all of them share the kernel of the host, which must be kept up to date. For more
separation, run a module on another machine.

This part is the plan, it may still move. The products and the versions are in the [README](README.md#where-it-is-going-one-module-per-product).
