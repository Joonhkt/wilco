# Lab administration {#administration-du-labo}

The lab lets your users create their own VMs, within limits that you set once. This page explains how to get it running, what each setting changes and what {app} then does on its own. Everyday use is in the [lab guide](labo.md).

![Lab administration](../images/page-labo-admin-en.png)

## At a glance {#en-resume}

- **[Lab settings](#reglages-du-labo)**: choose where to create, for how long and with which safeguards.
- **[Quotas per role](#quotas-par-role)**: limit the environments, the RAM and the duration.
- **[Templates and models](#templates-et-modeles)**: decide who sees which template and build models with several VMs.
- **[Extension requests](#demandes-de-prolongation)**: grant or refuse them.
- **[All environments](#tous-les-environnements)**: follow everyone's and act on them.
- **[In Proxmox](#ce-qui-est-fait-dans-proxmox)**: know the commands that are run and the rights of the token.

## The steps {#etapes}

Eight steps are enough to open the lab. The default values are fine in most cases: only the datacenter and the access to the templates have to be chosen.

1. Open **Lab › Lab settings**, then set the **life of an environment**: duration, reminder, extensions (the defaults are fine).

   ![Life of an environment](../images/labo-admin-2-en.png)

2. Set the **safeguards**: RAM ceilings for the cluster, a node and the lab.

   ![Safeguards](../images/labo-admin-3-en.png)

3. In **Location**, choose the lab's **Datacenter** (a test datacenter is recommended).

   ![Location](../images/labo-admin-1-en.png)

4. Click **Save the settings** (at the top of the page).

   ![Save the settings](../images/labo-admin-4-en.png)

5. At the bottom of the page, adjust the **quotas per role**: environments, RAM, duration.

   ![Quotas per role](../images/labo-admin-6-en.png)

6. Open **Templates and models**, then click **Give access**.

   ![Give access](../images/labo-admin-5-en.png)

7. In **Who sees what**, click a cell: it gives or removes access to a template.

   ![Who sees what](../images/labo-admin-7-en.png)

8. Open **Extensions**: click **Grant** or **Refuse** on each request.

## Good to know {#bon-a-savoir}

- While no datacenter is chosen, the lab is not set up and nothing can be created.
- The datacenter stays fixed as long as environments exist.
- Without a quota set for a role, the default quota from [Settings](parametres.md#labo) applies.

## Lab settings {#reglages-du-labo}

The *Lab › Lab settings* page decides where environments live, for how long and within which limits. **Save the settings** saves everything, except the quotas per role.

### Where to create environments {#ou-creer-les-environnements}

| Setting | Effect |
|---|---|
| Datacenter | The lab cluster (a **test** datacenter is recommended). Frozen as long as environments remain. |
| VM group (pool) | Proxmox pool of the lab VMs (`labo`), created if missing. |
| Network (bridge) | Bridge of the clones; empty: the template's. |
| Clones | **Fast** (linked clones) or **Full** (independent). |
| Clone account | Account set by cloudbase-init (`Administrateur`), password generated per VM. |

In **Options**, **Shared VLAN** puts all the lab VMs on the same VLAN. It is optional.

### An environment's life: lifetime and extensions {#vie-dun-environnement-duree-de-vie-et-prolongations}

| Setting | Default | Effect |
|---|---|---|
| Lifetime | 30 days | Offered at creation, capped by the profile. |
| Reminder before expiry (D-n) | 3 days | Date in orange and email (0: no reminder before). |
| Delay before deletion | 7 days | Between expiry (VMs off) and deletion. |
| Length of an extension | 30 days | Added from the expiry. |
| Self-service extensions | 2 | Beyond that, request to the administrators. |
| Reminders also in Teams | No | Each reminder is also sent to Teams. |

### A day {#une-journee}

Every night at 2 am, the environments that asked for it go back to the clean state, then their VMs are shut down. The **evening shutdown** is at 8 pm, weekends included.

### Capacity safeguards {#garde-fous-de-capacite}

{app} checks these ceilings before each creation. A refusal names the ceiling concerned and is logged. The bars show the real RAM, in orange at 85% of the ceiling. Drag the dot of a bar to move its ceiling.

| Setting | Default | Effect |
|---|---|---|
| Max RAM used by the cluster | 85 % | Refusal beyond. |
| Max RAM used by a node | 90 % | No lab VM on a node that would go above. |
| Max total lab RAM | 0 (none) | Sum of the RAM reserved by the environments. |

If the template is on **shared storage**, the VM goes to the node that keeps the most margin. Otherwise, it stays on the template's node.

### Clean state {#etat-propre}

**Snapshots with RAM** (**Options**, on by default) makes a Windows VM resume already started after a rollback. These snapshots take more space.

### Network isolation: one VLAN per environment {#isolation-reseau-un-vlan-par-environnement}

**VLAN per env.** (**Options**) gives each environment the **lowest free VLAN** of the range. The bridge must carry this range (VLAN aware or trunk), and each VLAN must be **routed and served by DHCP**.

### RDP in the browser (Guacamole) {#rdp-navigateur}

**Browser RDP** (**Options**) lets everyone open **their** VMs in Guacamole, with the credentials already filled in ([guide](labo.md#rdp-navigateur)).

- You need the [Guacamole connector](integrations.md#regler-guacamole) and a dedicated **connection group** (`Labo`). {app} writes nowhere else in Guacamole.
- The connection is only given to the **owner's Guacamole account**, which must already exist. With SSO, turn on the automatic creation of accounts. The “A person's Guacamole account” setting says whether it is recognised by the email address or the username.
- An administrator cannot open other people's VMs. Each opening is logged.

### Quotas per role {#quotas-par-role}

Each role that grants “Use the lab” has its tile: from 0 to 20 environments, from 0 to 512 GB of RAM and from 1 to 365 days.

- Without a set quota, the **default quota** of the [Settings](parametres.md#labo) applies: 2 environments, 16 GB and 30 days. A set quota wins, **even at 0**.
- With several profiles, the widest value counts.

| Role | Environments | RAM | Maximum duration |
|---|---|---|---|
| Infra admin | 3 | 32 GB | 60 days |
| Developer | 2 | 16 GB | 30 days |
| Customer support | 1 | 8 GB | 14 days |

## Templates and models {#templates-et-modeles}

Nobody can create anything without access to a template. The *Lab › Templates and models* page (`/lab/templates`) gives this access and puts several VMs together into an environment model.

- **Who sees what** has one row per template and one column per recipient (**Everyone**, groups, people). A click on a cell gives the access or removes it. The access is checked again at each creation.
- **To check** counts the templates without cloudbase-init, without any access given or missing from the datacenter.
- **…** removes a template from the lab, without touching the VM.
- The cloud-init templates of [ISOs and images › Templates](inventaire.md#modeles-cloud-init) are offered by default, with the **template** chip. They cannot be removed from here.

### Environment models {#modeles-denvironnement}

- A model has a name, a description and 1 to 6 VMs, each with its template and its role. You can reserve it for certain **roles**; with none chosen, everyone has it.
- It is only offered to those who see **all** its templates. If it goes over their RAM quota, it is greyed out.
- Deleting a model does not touch the environments already created.

### Single VMs: sizes and Linux {#vm-seules-tailles-et-linux}

- A single VM takes the size **S**, **M** or **L**, set in the Settings (`labo.taille.*`). A model keeps the sizes of its templates.
- A Linux VM (OS type `l26`) gets the cloud-init account of the Settings and the SSH keys of the team and of the person.
- Start from a [cloud-init template](inventaire.md#modeles-cloud-init) **with the QEMU agent**. AlmaLinux and Rocky already have it; for Debian and Ubuntu, install it in the template. Without it, {app} knows neither the address of the VM nor the end of its first boot.

## Extension requests {#demandes-de-prolongation}

A user who has used up their extensions, or reached their profile's maximum lifetime, sends you a request. It arrives in *Lab › Extensions* (`/lab/requests`). The **Grant extensions** function is enough to open this page.

- Each card shows the requester, the reason, the Odoo ticket and the effect of an approval on the dates.
- **Grant** accepts an optional answer, **Refuse** requires a reason. The requester gets your answer, and the action is logged.

## All environments {#tous-les-environnements}

The *Lab › All environments* page (`/lab/all`) is for seeing who uses what, and for making room. It shows the RAM of the cluster and of the lab, then one row per environment with its owner and its due date.

- **Shut down** or **Start** appears on hover, the other actions are in the **⋯** menu. Each one is logged.
- **Extend** is greyed out, with the reason, once the profile's maximum lifetime is reached.
- An administrator does not read passwords and does not open other people's VMs.

## The scheduler {#le-planificateur}

The scheduler takes care of the shutdowns, the reminders and the deletions on its own. It runs every minute, at the server's local time:

| When | What is done |
|---|---|
| Every evening, at shutdown | Clean shutdown of the VMs that asked for it. |
| Every night, at the return | Return to the clean state, then shutdown. |
| At expiry | VMs stopped, environment “expired”. |
| After the delay | Expired environment not extended is deleted; a failed environment is too, after the same delay past its expiry date. |
| Reminders | Before expiry, at expiry, the day before deletion; also in Teams if set. |

- A busy environment is taken up at the next pass.
- When the API starts, an environment left “being created” or “being deleted” becomes “failed”. Nothing is destroyed blindly.

## What is done in Proxmox {#ce-qui-est-fait-dans-proxmox}

This table gives the Proxmox command equivalent to each lab action, to check it or do it again by hand.

| Action | Proxmox |
|---|---|
| Save settings | `pvesh create /pools --poolid labo` if the pool is missing |
| Create | Per VM: `qm clone` (reserved VMID), `qm set` (cloud-init: account, password, SSH keys for Linux; size; VLAN; `labo;owner-…` tags), `qm start`, wait for the agent, `qm snapshot <vmid> etat-propre --vmstate 1` |
| Roll back to the clean state | `qm rollback <vmid> etat-propre` |
| Keep the current state | `qm delsnapshot`, then `qm snapshot <vmid> etat-propre` |
| Personal snapshots | `qm snapshot <vmid> perso-<name>` / `qm rollback` / `qm delsnapshot` |
| Delete | `qm stop`, then `qm destroy <vmid> --purge --destroy-unreferenced-disks` |

- Before stopping, restoring or deleting, {app} checks the VMID **and** the name. A VM taken over by hand is therefore never touched.
- The token must have `VM.Clone`, `VM.Allocate`, `VM.Config.Cloudinit`, `Pool.Allocate` and `Pool.Audit` on the pool (role `WilcoLabo`, [First steps](premiers-pas.md)).

## What is done in Guacamole {#ce-qui-est-fait-dans-guacamole}

If RDP in the browser is on, {app} also manages the Guacamole connections of the lab VMs.

| Action | Guacamole |
|---|---|
| First opening of a VM | An RDP connection in the lab group, and `READ` for the owner. |
| Next opening | Nothing, or address update. |
| Deletion of the environment | The connection is removed (on failure: “to delete by hand”). |

{app} never touches a connection that is no longer its own. The password is only written in the Guacamole connection.

## Technical delays {#delais-techniques}

If a creation fails because your storage or your network is slow, you can lengthen the waits in the **Lab** group of the [Settings](parametres.md). There you will find the agent wait, the settling time, the VMID attempts, the IP read, the scheduler, the number of personal snapshots and the retry of a reminder.
