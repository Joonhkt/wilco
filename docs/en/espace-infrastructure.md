# The Infrastructure space {#lespace-infrastructure}

The Infrastructure space brings all your Proxmox VE datacenters and Proxmox Backup Server servers together in one place. You see what is running and what needs a look, and you start operations, tools and reports there.

![Dashboard](../images/dashboard-en.png)

## Who it is for {#a-qui-il-sert}

What you can do here depends on your role, and sometimes on a scope.

| Who | What they can do |
|---|---|
| Infra admin (Entra DevOps and IT roles, setup account) | Everything, administration included. |
| Proxmox operator (Entra Proxmox role) | All operations, without administering the datacenters. |
| Infra operator | Everyday operations on the VMs of their scope. |
| Infra read-only (Entra Support role) | See everything in their scope, change nothing. |
| Custom role | The ticked functions, on their scope. |

The [Permissions](droits.md) and [Security and safeguards](securite.md) pages give the details.

## Getting started {#par-ou-commencer}

Follow these four steps on a new installation. If {app} is already in place, start at the third one.

1. **Install**: [Installation](installation.md).
2. **First steps**: [API token and datacenter](premiers-pas.md).
3. **Look around**: [Dashboard](dashboard.md), [Datacenters](datacenters.md), [Health](sante.md).
4. **Act on a VM**: [Inventory](inventaire.md), then [Create a VM](creer-une-vm.md) or the [VM page](fiche-vm.md).

The [Functions by menu](fonctions.md) page says what each menu offers.

## Key points {#a-retenir}

These rules apply throughout the space, whatever the action.

- **Production** stays read-only until you **arm** it with a 4-digit code, for 30 min. **Test** is armed by default.
- Each action has a single window, which shows **the targeted datacenter**. A deletion asks you to type the name again.
- Everything is logged, success and failure alike ([Tasks and audit](taches-audit.md)).
- **CLI equivalent** gives the matching Proxmox commands ([Proxmox links](liens-proxmox.md)).

## The other spaces {#les-autres-espaces}

The selector at the top of the sidebar switches to **Lab** and **Clients**. The help tabs do the same.
