# Clients space guide {#guide-de-lespace-clients}

For each client, the Clients space brings together the state of its VMs, VPN, certificate and backups, with the actions to fix a problem. This guide is for support, consultants and client operators. To add or deploy a client, see [Clients space administration](clients-admin.md).

![Clients space guide](../images/page-clients-en.png)

## At a glance {#en-resume}

- **[Troubleshooting](#depanner-un-client)**: start from an alert and restart what is down.
- **[Summary](#synthese)**: see a client's VPN, certificate, backup, version and VMs in one look.
- **[Checks](#controles) and [Monitors](#sondes)**: find where the problem is and since when.
- **[Operations](#operations)**: start a restart, a maintenance or an update, and follow it live.
- **[Portal](#donner-un-acces-au-portail)**: give the client their own access.
- **[Partners](#partenaires) and [version channels](#canaux-de-versions)**: sort the clients and choose which versions they get.

## Troubleshooting a client {#depanner-un-client}

A client calls or an alert comes in: here is the shortest path, from the report to the restart.

1. Open **Alerts** in the sidebar: the oldest comes first; **Open** leads to the client's page.

   ![Alerts page](../images/clients-1-en.png)

2. Read the red banner on the page: the problem and since when, with the **To tell the client** sentence when the alert has one.

   ![Banner and big buttons](../images/clients-2-en.png)

3. Click the right big button, for example **Restart the application**, then **Restart** in the window.

   ![Restart the application](../images/clients-3-en.png)

4. Open the client's application or machine with the quick access: **RDP** and the address of their application.

   ![Quick access](../images/clients-4-en.png)

5. Read the **Summary**: VPN, certificate, backup, version, vulnerabilities, then the cards of its VMs.

   ![Summary](../images/clients-5-en.png)

6. To run an operation (restart, maintenance), open **Operations**, click its tile, fill in the form, then **Run**.

## Giving access to the portal {#donner-un-acces-au-portail}

The client signs in to the portal with an account of their own, which you create from their page. The rules of this account are in [Portal account](#compte-du-portail).

1. Open the client's page, **Summary**: the **Portal** line is under the contacts (it needs the [client directory](integrations.md#identites)).
2. Click **Create the account** (the pencil to change it): type the address and choose the role, **Portal: consultation** or **Portal: operation**.
3. Click **Save**: the client gets a code at that address at each sign-in, with no password.
4. To cut access, click **Remove the account** and confirm: its sessions are cut right away.

## Good to know {#bon-a-savoir}

- While an operation runs, the client is locked: the blue banner says so.
- Without the **Operate the clients** function, the big buttons and the operations of the page are hidden or greyed.
- Every action is logged under the client's name.

## The home page {#laccueil}

The home page (`/clients`) lists the **active clients in your scope**, those with an issue first. It is the page to keep open to know who needs you.

At the top are three key figures: **Alerts**, **VPNs down** and **Certificates to renew**. **More figures** shows the rest. Below, you search for a client by name, code, version or channel, and the table can be exported to CSV.

| Column | What it says |
|---|---|
| Client | Company name and code; *partial* if your scope only covers some VMs. A click opens the page. |
| VMs | Running / in the pool: green if everything runs, orange otherwise; *unreadable* if the datacenter does not answer. |
| Alerts | Red (**stopped VM**, **Monitor down**, **Pool missing**) or orange (**No backup**, **Old backup**); *OK* otherwise. |
| Last update | Last **successful** Semaphore task whose template starts with the set beginning (“Mettre à jour” in the demo). |
| Monitors | The worst Uptime Kuma probe and the number online. |
| VPN | State at the last [check](#verifications): *up*, *ping lost*, *tunnel missing*, *check failed*, *never checked*. |
| Certificate | Days before expiry: orange under 30, red under 7, then *expired*. |
| Version | Application version of the entry, otherwise the one read by the checks, with the badge of its [channel](#canaux-de-versions). |

If a read fails, **Partial read** is shown and the rest of the page stays up to date.

### Alerts {#les-alertes}

| Alert | Rule |
|---|---|
| VM stopped | A VM of the pool is not running (except an intended HA stop). |
| No backup | A running VM has no backup (PBS included). |
| Old backup | Last backup beyond the Health threshold (7 days). |
| Monitor down | One of the client's Uptime Kuma probes is *Down*. |
| Disk full | A VM volume is almost full (orange from 85 %, red from 95 %, the checks thresholds): "Disk of delta-web-01 full at 96 %". "Open" leads to the Checks tab. |
| Operating system out of support | A VM's system is no longer updated (end of support passed; "soon" does not count), read as on the Vulnerabilities page. The client page banner carries the **To tell the client** sentence. |
| Pool missing | The client's pool no longer exists in its datacenter (deleted, renamed): its VMs are unknown. |

- No backup is expected from a VM that is stopped, from the lab or tagged `nobackup`.
- From the bell, the dashboard ring or Health, the home page opens filtered on a state (`?state=ok|surveiller|incident`). The cross of the chip removes this filter.

### Alerts page {#page-alertes}

The **Alerts** menu brings together the alerts of all your clients, with their number in a chip. First come those that users notice (monitor down, VPN cut), then the oldest ones.

- The chips filter by type: **Backups**, **Checks** (probe, VPN, certificate) and **Stopped**.
- **Open** leads to the client's page, on the tab concerned.
- During a client's **maintenance window**, its alerts are greyed “Planned maintenance”. They send no notification and have no **To tell the client** sentence. An alert still there when the window ends becomes normal again and notifies.

## A client's page {#la-fiche-dun-client}

The page (`/clients/<code>`) opens on the [summary](#synthese): what is wrong, with the right action. This section describes the page from top to bottom, then tab by tab.

### Header {#en-tete}

- The header gives the name, the code, the datacenter and the application version, with the badge of its [channel](#canaux-de-versions).
- **Semaphore ↗** and **Uptime Kuma ↗** open these tools. One click on the arming state arms or disarms.
- The **⋯** menu holds **Refresh**, the registry entry, **Reproduce in the lab** and **Status**.
- **Copy status** copies a few lines to paste in a ticket: the state of the VMs, the VPN, the certificate and the backup, the version, the last operation and the time of the read.
- **Status** opens a page to send to the client or to print: availability over 30 days, backups, version, operations of the month and what is wrong. **Copy** turns it into the text of an email. Nothing is written, and no arming is asked for.

### Banners {#bandeaux}

- **Red**: the problems and since when (“delta-web-01 stopped for 2 h”), with a link to the checks. Under each one, **To tell the client** gives a ready-made sentence, with no technical detail, that you copy in one click.
- **Blue**: an operation is running, and **View the task** follows it. The client is **locked** until the end, but the quick access stays usable.
- **Grey**: a started task is no longer followed, because the Semaphore connector is off. It no longer locks the client. Its result is read once Semaphore is set up.

### Big buttons {#gros-boutons}

These buttons of the **Summary** act on the **whole client**. The target, the arming and the confirmation are in the same window, and each action is logged. **Level 1** needs the “Operate the clients” function, **level 2** “Update the clients”.

| Button | Level and function | What it does |
|---|---|---|
| **Restart the application** | “Operate the clients” | Restarts web, API and scheduler without restarting the VMs. |
| **Check all** | “Operate the clients” | Checks the VPN and reads the firewall rules again ([Checks](#verifications)). |
| Restart the VPN (VPN square) | “Operate the clients” | Restarts the tunnel on the firewall. |
| **Restart all** ▾ **Shut down all**, **Force stop** | “Update the clients” | Restarts the database, then the application. The ▾ holds **Shut down all** (stops the application then the database) and **Force stop** (powers off the VMs); **Start all** if a VM is stopped. |
| **Update the application** | “Update the clients” | Catalog *Update* to the latest version of its channel ([Channels](#canaux-de-versions)). |

- **Restart all**, **Shut down all** and **Force stop** cut the client off. You therefore have to type its code again on top of arming, as for **Destroy**.
- VMs are handled one by one, 10 minutes at most each, and the sequence stops at the first failure. Each VM is read again just before: if it has left the client's pool or if another machine has taken its number, the sequence stops before it.
- At the end of a restart, a message gives its result and the state read just after (“Web still down, read at 00:02”).
- A button is hidden if its template is missing, if the entry has no Semaphore environment or if you do not have the function.

### Quick access {#acces-rapides}

**Guacamole** and **RDP** open one of the client's VMs, which you choose with ▾. They need the **VM access** function, and the `.rdp` file contains no password. **Portal** and the application address open what the client sees. A quick access only shows if it is set up (Settings › Clients).

### The page's tabs and states {#onglets-et-etats-de-la-fiche}

The page has the tabs *Summary*, *Checks*, *Network*, *Monitors*, *Operations* and *History*. A badge marks a client that is *disabled*, *destroyed*, in *partial view* or with a *deployment in progress*. After a *deployment failed*, choose **Retry the deployment** or **Abandon** ([details](clients-admin.md#reprendre-un-deploiement-en-echec)).

### Summary {#synthese}

| Block | What it shows |
|---|---|
| **The client** | Application units, machines, CPU, memory, storage, maintenance window, contacts and registry notes. The notes are recalled in the confirmations. |
| **VPN** square | Up, ping lost or down, remote IP; restart button (level 1). |
| **Certificate** square | Days before expiry, or domain that does not point to the client. |
| **Application backup** square | Age of the oldest of the latest backups. |
| **Vulnerabilities** square | The client's VMs at critical risk, targeted by known attacks (KEV list) or out of support. One click unfolds the VMs concerned. The link to the Vulnerabilities report needs access to Infrastructure. |
| **Version** square | Version, channel and latest version of the channel. **Change channel** (level 2) moves to the latest version of a newer channel. |
| VM cards | Role, state, CPU, RAM (24 h maximum dotted) and fullest volume. **Reboot** (or **Start**) and **Console** need “Operate the clients” and “VM access”. The console opens without arming and is logged; its Power menu only offers **Reboot**. |
| **Latest operations** | The client's last 5 audit rows. |

An action on a VM outside the client's pool is always refused, and the refusal is logged.

#### Portal account {#compte-du-portail}

The **Portal** line, under the contacts, shows the client's account: its address, its `client-<name>` group and its role. It is shown if you manage rights and if the [client directory](integrations.md#identites) exists.

- A client has a single account. It signs in with a code sent to its address, without a password.
- An address already used by another client is refused.
- Changing the address replaces the account. The old one loses access right away, open sessions included.
- **Remove the account** cuts its sessions. The account is deleted from the directory if it is in no other group.
- These actions need arming on a production and a sign-in to the client directory (**Resume the creation** or **Renew the secret** in Integrations › Identities). Each one is logged.
- {app} creates the `client-<name>` group of each client and renames it with the client. All the groups are brought up to date when an operator reruns the directory or renews its secret.

### Checks {#controles}

This tab is the diagnosis of the client. It is filled in by the [background read](#la-lecture-de-fond), every 30 minutes.

#### Access chain {#chaine-dacces}

The diagram follows the users' path: DNS, HTTPS, firewall, VM, and the VPN of the client's site if there is one. A broken link is red, an unchecked link is grey. **Check the VPN** (level 1) checks it again.

#### Availability per day {#disponibilite-par-jour}

Each service has one bar per day over 30 days: green from 99.5%, orange from 95%, red below. One dot per month gives the average of the last 12 months (a duration you can change). A month without readings stays empty.

#### VM volumes {#volumes-des-vm}

The volumes seen by the QEMU agent turn orange from 85% and red from 95%. CD drives and volumes without a letter are left out.

#### Backups and restore test {#sauvegardes-et-test-de-restauration}

- The last backup of a VM turns orange beyond 7 days, and red if there is none.
- **Last restore test** gives the last success of the “Essai de restauration” template, in orange beyond 90 days. {app} never starts this test.

#### Firewall rules {#regles-du-pare-feu}

The firewall rules are compared with the model: **added** (green), **changed** or **missing** (orange). **Read the rules again** (level 1) reads them once more.

#### Configuration and version {#configuration-et-version}

The client's Semaphore variables are compared with the model environment (`.reference`): **missing**, **different** or **extra**. A version older than the latest of its [channel](#canaux-de-versions) is in orange, and **Update the application** offers it.

### Network {#reseau}

The tab lists the **public IPs**, the **NAT**, the **whitelist**, the **VPN peers** and the **VM IPs**. Each value can be copied. The first four come from the variables `public_ips`, `nat_rules`, `whitelist` and `vpn_peers`.

### Monitors {#sondes}

This tab shows the client's probes in Gatus, their state and their availability over 30 days. You need the right to read probes.

- **Add a probe** asks for a type (website, port, ping, DNS, certificate, SSH, gRPC, SCTP and the other Gatus types), a name, an address and the expected answer. You also set the interval between two checks and the number of failures before the alert.
- Alerts (Teams, mail, webhook) are set once per client. Secret addresses stay in Gatus, as variables.
- {app} writes `wilco.yaml` after each change if its location is set in the integration. Otherwise, the tab shows the YAML to copy.
- If monitoring is not set up, a banner says so and an administrator finds **Set up monitoring** there. If Gatus is unreachable, the probes stay listed without a state, and you can still add some.

### History {#historique}

The tab brings together the client's audit, the Proxmox tasks of its VMs (who stopped a VM, and when) and its Semaphore tasks, 150 rows at most.

- **Source** filters the list, **Copy** prepares it for a ticket.
- A VPN check is **To watch** if part of the ping is lost, and **Failed** if all of it is lost.
- If Proxmox has given the number of an old VM to a new one, only the audit since the current VM was created is shown. If that date is unknown, everything stays on screen.

### Operations {#operations}

Support operations are **Semaphore templates** chosen in the [catalog](clients-admin.md#le-catalogue-des-operations). The tab needs **Operate the clients**, **Update the clients** or **Destroy a client**. In partial view, no operation is offered. The form of an operation (`*` = required) also carries its confirmation:

| Confirmation (catalog) | What is asked |
|---|---|
| Simple | Nothing more. |
| Type the client code again | Copy the code (`acme`). |
| Type the client code again and arm | The code, and the datacenter armed. |

- The task goes with the client's Semaphore environment, `client_code`, `client_name` and your parameters. {app} never keeps a secret: it goes in the task's secret field, which Semaphore encrypts and never shows again.
- A finished task is summed up in one line (“Ansible: 12 hosts OK, 1 failed”), and one click unfolds its log. **Explain** (AI) says what the log shows and what to do.
- A greyed-out tile is not available for this client (no Semaphore environment) or for your role.

### Following a started task {#suivre-une-tache-lancee}

**Tasks** shows the last 20, running ones first. A click opens the **live tracking** of the Ansible log, read again every 2 seconds.

If Semaphore does not answer the launch, the task may be running: {app} looks for it in Semaphore, and the client stays locked meanwhile. Not found after ten minutes, it becomes “unknown”: check in Semaphore before launching it again.

**Stop** stops the task in Semaphore, and this is logged. If it is already over there, it is left alone: its real end is recorded. Stopping a destruction or a deployment leaves the client half done: the datacenter must then be armed.

### Destroying a client's environment {#detruire-lenvironnement-dun-client}

**Destroy** is in the **⋯** menu, at the bottom of the Operations tab, with the **Destroy a client** function. It deletes the VMs and the pool: it is **irreversible**. It asks for a reason, the client's code and the armed datacenter. The entry stays, **marked destroyed** ([details](clients-admin.md#detruire-un-client)).

## Partners {#partenaires}

A **partner** groups clients, and sometimes its own servers. You will see here how to create one and attach clients to it. It is a classification in {app}, audited, that does not touch Proxmox. It needs the client registry function ([Permissions](droits.md)) and opens from the **Partners** pill of the registry.

- **Add a partner** asks for a name and a code, fixed at creation. The datacenter and the pool of its own servers are optional, but go together.
- **Attach a client** opens a tick list. A client has only one partner: the window warns you if attaching it removes it from another.
- **Remove** takes a client out of the portal of the people in the group linked to the partner, and the window says what they lose. The client stays in the registry and its servers do not change.
- **Arrange the machines**, in a client's Summary, gives each machine its **environment** (Production, Test, Staging) and its **role**. No arming is asked for.
- The partner, the environment and the role of the servers are sent to the portal, which uses them for the partner's view.

## Version channels {#canaux-de-versions}

A channel groups the versions of the same major, for example **Stable** (1) in grey and **Beta** (2) in orange. Its badge follows the client everywhere: home page, registry, client page and [lab](labo.md#creer-un-environnement). This section says how to set the channels and how a client moves to another one.

- Channels are set in Settings › Clients › **Version channels**: name, colour, major and order.
- A version older than every channel takes the one with the smallest major. Above the last channel, there is no badge.
- If you remove a channel, its clients stay, **without a channel**. The **No channel · N** filter of the registry finds them.
- An update only offers the latest version of the client's channel. It is “Latest application version” if that belongs to the channel, otherwise the highest known version (registry, lab, model).
- **Change channel**, in the **Version** square of the client page, only goes to a higher major: going back is refused. The update then opens on the latest version of the new channel.

## Checks {#verifications}

A client's checks come from two sources: a regular read in the background, and the checks you start yourself. This section also says what to prepare in Semaphore and Uptime Kuma for them to work.

### The background read {#la-lecture-de-fond}

Every 30 minutes, {app} reads each active client again: VPN, firewall rules, restore, services, certificates, DNS, volumes, variables and backups. Opening a page therefore calls no connector. If a source is unreadable, the check is *unknown*, in grey, with the reason.

### “Check all” {#verifier-tout}

**Check all** reads the VPN and the firewall rules again. **Check the VPN** and **Read the rules again** only start one of them. Arming depends on the datacenter, and each check is logged. If the template is not found, the button is greyed out.

### Expected Semaphore templates {#templates-semaphore-attendus}

{app} looks for these templates in the client's project, by name (ignoring case) or by number. A task belongs to a client if it has its environment or its `client_code`.

| Template | Started by | What its log must show |
|---|---|---|
| “Contrôler le tunnel VPN” | Check the VPN, Check all | `swanctl --list-sas` (`ESTABLISHED`), then `ping` of the remote IP. |
| “Lire les règles du pare-feu” | Read the rules again, Check all | Model between `BEGIN / END firewall-model`, rules between `BEGIN / END firewall-rules`. |
| “Essai de restauration” | A schedule in Semaphore | Only the date of the last success counts. |
| “Relancer l'application” | Restart the application | Services restarted, without a reboot. |
| “Relancer le tunnel VPN” | VPN square button | Tunnel restarted. |

### Expected environment variables {#variables-denvironnement-attendues}

The client's Semaphore environment already carries `client_code`, `client_name`, `pool`, `app_version`, `vlan` and `vms` ([Administration](clients-admin.md#environnement-semaphore-dun-client)). These variables complete it:

| Variable | Content | Used for |
|---|---|---|
| `app_url` | Address of their application, or its domain. | Quick access, certificate, DNS. |
| `units` | Application units. | “The client” card. |
| `public_ips` | List, or comma-separated text. | Network, expected DNS. |
| `nat_rules` | “public → private”, or `public` / `private` / `comment` objects. | Network. |
| `whitelist` | IPs or networks (text, or `ip` / `comment` objects). | Network. |
| `vpn_peers` | `peer` / `networks` / `comment` objects. | Network, VPN. |
| `maintenance_window` | “mar,jeu 20:00-23:00”, if the entry has none. | Card, confirmations. |
| `contacts` | Text or list, if the entry has none. | Card, confirmations. |

The **model** environment (`.reference`) carries the shared settings and the latest version. {app} reads it and never changes it.

### Uptime Kuma

- A client's services are the probes of its entry's filter, or those whose `client` **tag** is equal to its code. A probe “acme-lyon-…” goes to the client `acme-lyon`, not to `acme`. Their family comes from their name.
- On the status page, turn on **Show tags** and **Show certificate expiry**.
- The availability comes from each probe's badge, read again at most every hour.

## Reproducing in the lab {#reproduire-au-labo}

To look into a problem without touching the client, **Reproduce in the lab** opens *New environment* with its version. The note is already filled in: “Reproduction pour ACME Industrie (version 1.3.0)” ([Lab guide](labo.md#creer-un-environnement)).

## What you see {#ce-que-vous-voyez}

The Clients space adapts to your rights. This table says what it shows depending on your scope, and the text below what each function allows.

| Your scope | What the Clients space shows |
|---|---|
| All | All active clients. |
| A datacenter | Its clients. |
| A client | That client only (the others: “Client not found”). |
| A VM | Its client, with that VM only (*partial*), without catalog operations. |

The functions are **See the clients**, **VM access**, **Operate the clients** (level 1), **Update the clients** (level 2) and **Destroy a client**. **Deploy a client** opens the [wizard](clients-admin.md#deployer-un-nouveau-client). See [Permissions](droits.md) and [rights per client](clients-admin.md#droits-par-client).

## Useful settings {#parametres-utiles}

An administrator sets these values in the **Clients** group of the [Settings](parametres.md#clients). They explain the thresholds and delays mentioned above.

| For | Settings |
|---|---|
| The background read | Checks refresh (30 min), availability refresh (60 min). |
| The templates | VPN, firewall rules, restore test, “Relancer l'application”, “Relancer le VPN”. |
| The thresholds | Certificate (30 and 7 days), VM disk (85 and 95 %), restore test (90 days), availability (99.5 and 95 %). |
| Semaphore | Model environment, variables specific to each client, latest version, client variables. |
| Uptime Kuma | Client tag (`client`), service families. |
| Quick access | Guacamole, link of a VM, RDP port and user, portal link (empty: button hidden). |
| The big buttons | Wait for each VM (600 s), rows per overview block (5). |

## Common messages {#messages-frequents}

Look here for the message shown on screen: the right-hand column says what to do.

| Message | What to do |
|---|---|
| “Datacenter locked” | Arm it at the bottom of the window (code to copy). |
| “Operation in progress on …” | Wait until it ends (blue banner). |
| “The VM … does not belong to the client …” | Reload the page. |
| “You do not have the “Operate the clients” function on …” | Ask an administrator for it (Rights page). |
| “<datacenter> does not answer: VMs and backups unknown” | Try again, or warn the infrastructure team. |
| “… does not host clients (“Clients datacenters” setting…)” | Warn an administrator. |
| “Client not found” | Outside your scope, or wrong code. |
| “The entry of … has no Semaphore environment” | To choose in the registry entry. |
| “Type the client's code (“acme”) again to confirm.” | Copy the code at the bottom of the window. |
| “Operations apply to the whole client” | Ask for the function on the whole client. |
| “The environment of … has been destroyed” | Entry kept for the history. |
| “Pool “…” present on …: use “Destroy a client”” | Destroy the client with **Destroy a client**. |
| “The Semaphore environment “…” (no. …) no longer exists” | Abandon, then start again with the wizard. |
| “The entry is saved, but the Semaphore environment “…” was not updated” | Save again when Semaphore answers. |
| A *Failed* task | Read its Ansible log; **Copy** for the ticket. |
| “Template not found: set “…”” | Fix the setting or create the template ([Templates](#templates-semaphore-attendus)). |
| “Never checked” | Run **Check all**. |
| “Log of task no. … without BEGIN / END markers …” | Add the markers to the firewall rules playbook. |
| “Model environment “…” not found” | Create it, or set its name. |
| *First read of the checks in progress…* | The page completes itself. |

## Support FAQ {#faq-support}

The questions support hears most often, with the place to find the answer.

| Question | Answer |
|---|---|
| The client calls: what do I tell them? | The **To tell the client** sentence of the red banner on their page. **Copy** puts it on the clipboard for the ticket or the email. |
| A client VM is stopped: since when, by whom? | The banner says so (“stopped for 2 h”); the **History** tab names who stopped it. |
| Which clients have an issue right now? | **Alerts** menu of the Clients space: the oldest first (VPN, probes, backups, stopped VMs). |
| An operation failed: why? | **Operations** tab: the Ansible summary says how many hosts failed; **Explain** reads the log. |
| A VM in Health: which client? | The client chip next to the point; a click opens its page. |
| Support wants its own dashboard | Dashboard, pencil, **“Support” layout**, then **Save**. |
| A registry entry is incomplete | Registry, **To complete** filter; **Create the N in Semaphore** creates the missing environments in one go. |
