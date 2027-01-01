# Lab guide {#guide-du-labo}

The lab gives you disposable VMs to try something, reproduce a problem or learn, without asking anyone. They shut down in the evening and delete themselves when you no longer need them. This guide goes from creation to deletion; the settings are in [Lab administration](labo-admin.md).

![Lab guide](../images/page-labo-en.png)

## At a glance {#en-resume}

- **[Create](#creer-un-environnement)**: get a Linux or Windows VM, or a model with several VMs.
- **[Connect](#se-connecter)**: open the VM over SSH, RDP or the console.
- **[Personal snapshots](#snapshots-perso)**: try something risky, then roll back.
- **[Evening shutdown](#extinction-du-soir)**: keep your VMs on for a night.
- **[Extend](#duree-de-vie-prolongations-et-demande-aux-administrateurs)**: keep an environment longer, or ask for it.
- **[Quotas](#quotas-et-capacite)**: know how many environments and how much RAM you have.

## The steps {#etapes}

These steps take you from nothing to a VM you are connected to, then to rolling it back and extending it.

1. Click **New environment** (at the top of **My lab**).

   ![New environment](../images/labo-1-en.png)

2. Choose **What** (a template or a model), then the **Size**: S, M or L.

   ![What and Size](../images/labo-2-en.png)

3. Type the **Name**, choose the **Duration**; the **Note** is optional.

   ![Name, duration and note](../images/labo-3-en.png)

4. Check **My quota**, then click **Create**.

   ![Quota and Create](../images/labo-4-en.png)

5. Follow the card: the environment is ready when it is **running**.

   ![The environment card](../images/labo-5-en.png)

6. Open the environment, then copy the **ssh** command (Windows: **Password** and **RDP**).

   ![Connect](../images/labo-6-en.png)

7. Before a risky test, type a name and click **Take a snapshot**; **Roll back** restores the clean state.

   ![Roll back](../images/labo-7-en.png)

8. Need more time? Click **+1 d**, **+3 d**, **+7 d** or **+30 d** under **Lifetime**.

   ![Lifetime](../images/labo-8-en.png)

## Good to know {#bon-a-savoir}

- If your quota is reached, **New environment** is greyed out and says why. Until an administrator has set up the lab, nothing can be created.
- VMs shut down every evening at 8 pm. **Not tonight** skips only today's shutdown.
- The Windows password is visible only to you.

## My lab {#mon-labo}

**My lab** is your home page: it shows your environments, what is left of your quota and the time of the evening shutdown.

- Each environment has a card, with its state, its expiry and the command of the moment (**Start**, **Extend**…). During an operation, the card shows the progress.
- **All lab VMs** also unfolds other people's, read-only. The list can be exported to CSV.

## Creating an environment {#creer-un-environnement}

The **New environment** window takes a few seconds to fill in. Here is what each choice means. It also opens from a client, through [Reproduce in the lab](clients.md#reproduire-au-labo), with the version and the note already filled in.

- **What** offers the templates open to you and the **models** with several VMs. A model too big for your quota is greyed out.
- **Size** (**S**, **M** or **L**) only applies to a single VM. The vCPUs and RAM of each size are set in the Settings.
- **Version** only applies to models with several VMs. The latest version of the first [channel](clients.md#canaux-de-versions) is ticked by default. **Other version** accepts another one, which starts with its major (“1.3.0”).
- **Name** has 2 to 31 characters. Your VMs carry your initials, this name and a number (`ab-test-sso-1`), in 15 characters at most. A name that is too long is cut, and the window tells you.
- **Duration** offers 1, 3, 7, 14 days or the duration set by the administrator (30 days by default), without going beyond your profile's maximum.
- If you go over your quota, **Create** stays active and tells you why when you click.

### SSH keys and password {#cles-et-mot-de-passe}

- A Linux VM gets **your SSH keys** ([My account](compte.md)) and the team's. You can untick yours for this environment. With no key at all, you will not be able to connect: the window shows **No SSH key**, and the card carries **no key**.
- A Windows VM gets an administrator account and a generated password, for you only.

### During creation {#pendant-la-creation}

Creation takes one minute for Linux, a few minutes for Windows. {app} clones the VM, configures it, starts it, then takes its **clean state**. If a step fails, **Start again** reopens the window with the same choices. The failed environment is deleted when the new creation starts.

## An environment {#un-environnement}

The page of an environment brings together everything you can do with it: connect to it, roll it back, extend it, shut it down or delete it. **Machine details** gives the number, the node, the IP, the CPU and the RAM. The **note** is edited under the name.

### Connecting {#se-connecter}

- **Linux**: copy the command `ssh debian@192.0.2.12`. The account is that of the template, otherwise that of the Settings.
- **Windows**: **Password** shows the generated account and password. Each display is logged. **Open over RDP** goes through the browser, and the **.rdp file** through your RDP client (account `.\Administrateur`), if you can reach the lab network.
- **Address**: the QEMU agent gives it once the VM has started. Without an agent in the template, it stays “pending”.
- **Console**: it opens the VM's Proxmox console. You need the “VM console” function on the lab's datacenter, which an administrator grants by hand. Without it, the button is greyed out.
- **Ansible inventory**: a button copies the inventory of the running Linux VMs (name, `ansible_host`, `ansible_user`), to replay a playbook.

### RDP in the browser {#rdp-navigateur}

If the administrator has enabled it, **RDP** opens the VM in Guacamole with your Guacamole account, **password already filled in**. The connection is created for you only, and each opening is logged. The button is greyed out if the VM is off, has no address or is busy with an operation.

### The clean state {#letat-propre}

The clean state is taken after the first boot, with the RAM.

- **Roll back to the clean state** puts all the VMs of the environment back into it. Your personal snapshots stay.
- **Make the current state the clean state** replaces it with what you have now.
- **Clean state every night** makes this return every night, then shuts the VMs down. More than an hour late ({app} stopped, for example), the return is skipped: your work of the day is never erased.

### Personal snapshots {#snapshots-perso}

A personal snapshot covers all the VMs of the environment at once. You can keep three. **Roll back** restores it, the bin deletes it.

### Evening shutdown {#extinction-du-soir}

VMs stop every evening at 8 pm, **weekends included**.

- For an overnight test, click **Not tonight**. The shutdown resumes by itself the next day. The button is only offered before the shutdown time, and not with **Clean state every night**, which shuts the VMs down anyway.
- To stop the shutdown altogether, untick **shut down every evening**.

### Lifetime, extensions and request to the administrators {#duree-de-vie-prolongations-et-demande-aux-administrateurs}

- At expiry, the VMs are shut down. Without an extension, the environment is **deleted automatically** 7 days later. An environment whose creation failed has the same delay, counted from the notice sent to its owner.
- **Extend** adds 1, 3 or 7 days, or the set length (30 days by default). You have two self-service extensions, whatever their length. An expired environment becomes usable again.
- The total lifetime, counted from creation, never goes beyond your profile's maximum. This also applies to an administrator, unless “Lab: admin extension without duration cap” is on.
- Beyond that, **Ask the administrators** sends your reason. The answer comes by email and in your bell.
- You get a reminder 3 days before expiry, at expiry and the day before deletion, in your bell and on the channels you chose. The days before deletion count from the expiry message: until it has been sent, nothing is deleted.

### Extension requests {#demandes-de-prolongation}

This page of the lab menu is reserved for those who have the **Grant extensions** right. You do not need to administer the lab to have it. Each pending request has its card, and the history is below.

- **Grant** extends the environment from its current expiry. The window shows the new expiry and deletion dates.
- **Refuse** leaves the deletion date as it is.
- The requester gets your answer by email, or in their bell if they have no address.
- You cannot grant your own request: another administrator decides it. The “Labo: grant one's own extension request” setting, off by default, lifts this rule.

### Deleting {#supprimer}

**Delete**, at the bottom of the page, erases the VMs and their disks. It is **final**, and your quota is freed at once.

## Network of the VMs {#reseau-des-vm}

Where does the address of your VMs come from? By default, from DHCP. If the **Lab: fixed VM IPs** setting is on, each VM gets a free fixed IP in the “VM IPs” range of New VM. Its VLAN comes from your role (**Lab: VLAN by profile**), unless a VLAN is chosen for the environment.

## Quotas and capacity {#quotas-et-capacite}

Each profile has its quota. These are the default values; the ones that apply to you are shown on *My lab*.

| Profile | Environments | RAM | Maximum duration |
|---|---|---|---|
| Developer | 2 | 16 GB | 30 days |
| Customer support | 1 | 8 GB | 14 days |
| Infra admin | 3 | 32 GB | 60 days |

- With several profiles, you get the widest value.
- Even under your quota, a creation is refused if the RAM of the cluster goes over 85%, that of a node over 90%, or if the lab's ceiling is reached.

## Production datacenter {#datacenter-de-production}

If the lab is on a production datacenter, it has to be armed before you act. Your first action offers to do it: you copy a code, and the datacenter is armed for you for 30 minutes. **Armed until HH:MM** disarms it. This arming is only for the lab: it does not open the other VMs of the datacenter.

## Common messages {#messages-frequents}

Look here for the message shown on screen: the right-hand column says what to do.

| Message | What to do |
|---|---|
| “Environment quota reached (N): delete one first.” | Delete an environment, or ask for an increase. |
| “This model needs X GB of RAM, you have Y GB left.” | Delete an environment, or pick a smaller model. |
| “The cluster would reach X % of RAM used, ceiling Y %” | Try again later. |
| “No free VLAN left in the lab range” | Delete an environment, or ask the administrators. |
| “The template … is not open to you in the lab” | Ask an administrator for access. |
| “Self-service extensions all used (N)” | Request an extension from the administrators. |
| “You already have an environment “name”.” | Choose another name. |
| “An operation is already running on this environment.” | Wait until it ends. |
| “VM address unknown” | Start the VM, wait, then try again. |
| “Guacamole account “…” not found” | Sign in to Guacamole once, then click **RDP** again. |
| “N personal snapshots at most” | Delete a personal snapshot. |
| “These VMs no longer match the environment” | Delete the environment and create it again. |
| “The lab is not set up yet” | An administrator must set it up. |
| “No known network for VLAN N” | The VNet is missing, has no IPv4 subnet, or the SDN is not applied: ask the administrators. |
| “Not enough free IPs on “X” (VLAN N) for N VMs” | Widen the “VM IPs” range, or delete an environment. |
