# Permissions: accounts, roles, scopes and “view as” {#droits-comptes-roles-perimetres-et-voir-comme}

The **Administration › Permissions** page decides what each person sees and does in {app}. There you give a **role** to a person or a group, on a **scope**. You need the **Permissions and accounts** function to change anything there.

![Permissions page](../images/droits-1-en.png)

## At a glance {#en-resume}

- **[Give permissions](#donner-des-droits)**: choose a person, a role and where it applies.
- **[View as](#voir-comme)**: check what a person really sees.
- **[Roles](#roles)**: use the built-in roles or build your own, from the [function catalog](#catalogue-des-fonctions).
- **[Object groups](#groupes-d-objets)**: gather the VMs, pools, storages and networks to give a permission on.
- **[Accounts](#comptes)**: create, reset, disable or delete a local account.
- **[Admins](#retrait-admin)**: give or remove an admin role, with another admin's agreement.
- **[Linked groups](#connexion-par-openid-ou-par-l-annuaire)**: give a role to an Entra ID or directory group.

## Give someone permissions {#donner-des-droits}

An assistant guides you, from the person to the summary of what they will get.

1. Open **Administration › Permissions** and click the person in the list.

   ![The chosen person](../images/droits-2-en.png)

2. Click **Give rights**.

   ![Give rights](../images/droits-3-en.png)

3. **What for?** Click the role: each card says what it allows.

   ![The role](../images/droits-4-en.png)

4. **Where?** Click **Object groups** and tick one or more object groups (for example “Datacenter Paris DC1”).

   ![Where](../images/droits-5-en.png)

5. Read the **Summary** (what the person will have), then click **Give**.

   ![Summary](../images/droits-6-en.png)

The permission applies within 5 min, without signing in again. A person with no role is listed under **No permissions**. A role on **All** is given from the **Choose the role** row of the record.

## Create a role {#creer-un-role}

When no built-in role fits, build your own, from scratch or from a similar role.

1. Open the **Roles** tab, then click **New role** (or **Duplicate** a close one).

   ![Roles](../images/droits-7-en.png)

2. Type a unique **Name** and a description.
3. Set each domain with its slider: **None**, **See**, **Act** or **All**.

   ![The role editor](../images/droits-8-en.png)

4. Fine-tune with a function's switch (the **i** shows its description), then save.

A role can only be deleted when it is no longer given. Built-in roles can be edited, not deleted.

## View as someone {#voir-comme}

To check a permission you have just given, display the application as the person sees it.

1. Open the person's record, then click **View as**.

   ![View as](../images/droits-9-en.png)

2. Browse the application: menus, buttons and pages follow their rights, read-only.

   ![The banner](../images/droits-10-en.png)

3. Click **Leave “view as”** in the banner.

## Good to know {#bon-a-savoir}

- **Blocked** always wins: the person has no permissions, whatever their other roles and groups.
- A permission is given on **All** or on **object groups** (VMs, pools, storages, networks, ISOs), never directly on a node.
- With **Permissions and accounts**, you can only give, remove or change a role whose every function you hold yourself, on that scope or a wider one. The other roles are greyed out, with the reason on hover.
- Only Infra admin has no such ceiling, and only Infra admin can import permissions, or export the secrets or the database.
- An admin role is only given or removed with another admin ([details](#retrait-admin)).
- Every change is logged in the [audit log](taches-audit.md).

## The model in one sentence {#le-modele-en-une-phrase}

A permission is a **role** (a set of **functions**) given to a **person** or a **group**, on a **scope**. A group's permissions add up to those of its members, except **Blocked**, which always wins.

## The page {#la-page}

Here is what each part of the Permissions page shows, and what its symbols mean.

- The tabs are **People**, **Linked groups**, **Objects**, **Roles** and **API/MCP keys**.
- **On the left**, search for a person or a group by name, login or role. The padlock marks you, the key a temporary password, the cross a reserved username and the crossed-out circle a disabled account.
- **On the right**, the record shows the identity, the last sign-in and the **Assignments**: the role, the scope and who gave it. Those that come from a group are in grey. The **…** menu lets you reset, edit, disable or delete the account.
- **No permissions**, at the top of the list, gathers local accounts with no role and people who came in through OpenID or the directory with no linked group ([details](#connexion-par-openid-ou-par-l-annuaire)).
- **API/MCP keys** lists the active keys per person. **Permissions** changes them within the person's own permissions, and an object group can only be narrowed. **Revoke** cuts the key at once.
- `/rights?account=<id>` opens the page on a person.

## Roles

A role says what a person can do. {app} comes with eight of them, and you can add your own.

### Built-in roles {#roles-integres}

| Role | Identifier | What it allows |
|---|---|---|
| Infra admin | `AdminInfra` | All functions on everything; on a datacenter, those given there, on it alone. Locked. |
| Infra read-only | `LectureInfra` | See the infrastructure without changing anything. Ideal for on-call or monitoring. |
| Infra operator | `OperateurInfra` | Read, plus everyday operations on VMs. No deletion, no datacenters, no rights. |
| Client operator | `OperateurClient` | Clients: view, VM access, support, updates, deployment, destruction, registry, catalog. |
| Customer support | `SupportClient` | Clients: view, VM access (Guacamole and console), restart a VM, restart a service; lab environments. |
| Developer | `Developpeur` | Lab environments (build, client / server / Entra ID combos). |
| Management | `Direction` | Management dashboard (usage, capacity, costs), read-only. |
| Blocked | `Bloque` | No permissions, whatever their other roles and groups: always wins. Locked. |

**Developer** does not get the console of its lab VMs by default: an administrator gives **VM console** on the lab datacenter ([lab](labo.md#se-connecter)). Without it, you get in through SSH, with the key from My account, or through RDP.

**Infra admin** is locked and has every function, even future ones.

- It is given on “all” or on a datacenter. On a datacenter, it only opens the functions given there, on it alone.
- The functions reserved for “all” then stay closed: Permissions and accounts, Settings, Certificates, Datacenters, Audit, PBS, Lab…
- Only an Infra admin on “all” counts as an admin for confirmations and for the protection of the last admin.

**Blocked** is locked too, and is only given on “all”.

- Given to a person or to one of their groups, it cancels all their permissions, keys included. They see “waiting for permissions” or a refusal, never any data.
- To unblock them, remove the role or take the person out of the group.
- To reset their password, take them out of a blocked group, or delete that group or link it elsewhere, you must hold every permission they would have without Blocked.

The other built-in roles can be edited, not deleted. A *modified* badge shows it, and **Back to the original functions** undoes your changes. **Client operator** and **Developer** can be renamed by the [presets file](installation.md#prereglages).

### Custom roles {#roles-personnalises}

Click **New role** or **Duplicate**. You need a unique name, a description and at least one function ([Create a role](#creer-un-role)).

### Default notifications {#notifications-par-defaut}

Under the editor of an existing role, a grid sets the channels of each alert family: **Bell**, **Mail**, **Teams**, **Webhook**. It is the same grid as in [My account](compte.md).

- These values apply to people who chose nothing. A person's own choice always comes first, and with several roles the most open value counts.
- A greyed family is not opened by the role. An alert never reaches someone who cannot see the object concerned.
- Teams and Webhook only go to a person who has set their destination.

### The role editor {#lediteur-de-role}

Functions are grouped by domain, with a counter (“4 / 9”) and a slider:

- **None** gives no function of the domain.
- **See** gives the read functions.
- **Act** adds the everyday actions (✎), arming included.
- **All** adds the actions with no way back, marked with a red padlock.

A step that adds nothing is not offered. If you change a function by hand, the slider moves to **Custom**. A function can **imply** others: their switch is on and greyed out. A change applies at once to everyone who has the role.

- **Set the costs** without **Settings** opens the Settings page reduced to the Management group.
- **Grant extensions** alone opens the *Extension requests* page.
- Whoever started an operation can always **interrupt** it.

## Function catalog {#catalogue-des-fonctions}

Each action of the application requires a function. The ✎ sign marks those that change things: in production, you must also arm.

| Group | Function | What it allows | Scopes | Also gives |
|---|---|---|---|---|
| Infrastructure | **See the infrastructure** | Datacenters, dashboard, inventory, VM pages, tasks, health, reports, Ctrl+K palette. On a pool or a VM: those VMs only. | all, datacenter, pool, VM | — |
| Infrastructure | **VM lifecycle** ✎ | Start, stop, power off, restart, suspend, resume; autostart. Bulk actions included. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **VM console** ✎ | Open a VM's VNC console in the page (operation logged, without arming). Also Docker container logs. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **VM command** ✎ | Run a command in a VM or container, through the QEMU agent or the SSH key (armed, logged). Everything worth root in the VM needs it too: password of a VM account, account, password, SSH keys and free user-data of the cloud-init, Docker stacks (create, copy, edit, apply, change their folder), a container terminal, « Run » a read suggested by the AI. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **Snapshots** ✎ | Take a snapshot, roll back to a snapshot (confirmation with arming; VM names asked only for the bulk “Roll back to the latest”). | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **Delete snapshots** ✎ | Delete a snapshot (irreversible: confirmation with arming). | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **Backups** ✎ | Start a backup (vzdump) of a VM, alone or in a group, and restore one of its backups onto it (VM stopped, overwritten). | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **VM migration** ✎ | Migrate a VM to another node (target RAM checked, reserve included), alone or in a group. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **High availability** ✎ | Add a VM to HA, change its requested state, remove it; take several VMs out of HA from the inventory, VM by VM. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **Disk moves** ✎ | Move a VM's disk to another storage. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **Install an app** ✎ | Run an app template open to the person in a VM (armed, logged), without seeing or writing a command. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **VM configuration** ✎ | Change CPU, RAM and network cards; add or grow a disk; CD drive, QEMU agent. What opens the VM (password, account and keys of the cloud-init, free user-data) needs **VM command**. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **VM creation and deletion** ✎ | Create a VM from an ISO (VNet and IP chosen), clone a VM, or delete a stopped VM (and its PBS backups). | all, datacenter | See the infrastructure, Arm a datacenter |
| Infrastructure | **Stop tasks and operations** ✎ | Stop a running Proxmox task, or a tool operation on a whole datacenter. | all, datacenter, pool, VM | See the infrastructure, Arm a datacenter |
| Infrastructure | **Batch tools** ✎ | Tools on a datacenter's VMs: autostart, HA, OS type, disks, evacuation, return, cloud-init. | all, datacenter | See the infrastructure, Arm a datacenter |
| Infrastructure | **Node updates** ✎ | Read a node's repositories again (apt update) from the updates report. On all or on a whole datacenter. | all, datacenter | See the infrastructure, Arm a datacenter |
| Infrastructure | **Node maintenance** ✎ | Node maintenance wizard (evacuation, update, reboot, VM return); ignore a Health alert. Also gives the hosts' root shell, Ceph, SDN, firewall and cluster options, storage addition, node addition and removal, scripts on the hosts. | all, datacenter | See the infrastructure, Arm a datacenter |
| Infrastructure | **Arm a datacenter** | Arm a production datacenter for yourself. Given with any function that changes Proxmox, same scope. | all, datacenter, pool, VM | See the infrastructure |
| Infrastructure | **See the PBS servers** | PBS servers: datastores, backups, tasks. A PBS server put in an object group opens all its backups, as a datacenter opens all its VMs. A PBS task's log can be read with this function alone. | all | — |
| Infrastructure | **Operate the PBS servers** ✎ | Start a garbage collection or datastore verification; arm a production PBS server. Also: shut down, restart and update the server, delete, protect, prune and change the owner of backups, SSH script. Stop a running task of a PBS server (“Stop tasks” is not enough there). | all | See the PBS servers |
| Lab | **Use the lab** ✎ | Create your test environments within the role's quota, start them, stop them, go back to the clean state, your snapshots, your credentials. | all, lab | — |
| Lab | **Administer the lab** ✎ | Lab settings, templates, models, quotas per role, everyone's environments. | all | Use the lab, Grant extensions |
| Lab | **Grant extensions** ✎ | Grant or refuse extension requests for lab environments. | all | Use the lab |
| Clients | **See the clients** | Clients space: pages of the clients in scope, their VMs and their state. | all, datacenter, client, VM | — |
| Clients | **VM access** | Open the Guacamole connections and the console of the VMs of the clients in scope. | all, datacenter, client, VM | See the clients |
| Clients | **Operate the clients** ✎ | Restart a client's VM, restart a service; level 1 actions. | all, datacenter, client, VM | See the clients |
| Clients | **Update the clients** ✎ | Start the updates of a client's servers; on its page, level 2 actions: restart all, stop all or start all. | all, datacenter, client, VM | See the clients |
| Clients | **Deploy a client** ✎ | Create a new client's environment. | all, datacenter, client, VM | See the clients |
| Clients | **Destroy a client** ✎ | Destroy a client's environment (irreversible). | all, datacenter, client, VM | See the clients |
| Clients | **Client registry** ✎ | Registry: import the pools, create, complete, disable entries. | all | See the clients |
| Clients | **Operations catalog** ✎ | Define the operations offered on clients (template run, function required, confirmation). | all | See the clients |
| Administration | **Manage app templates** ✎ | Create, edit, delete app templates and their files: their lines run as root in the VMs. | all | See the infrastructure |
| Administration | **Datacenters and PBS servers** ✎ | Add, edit, delete and test datacenters and PBS servers (tokens, fallback URLs, certificates). | all | See the infrastructure, See the PBS servers |
| Administration | **Certificates** ✎ | See all certificates, import one, enable ACME on a node, regenerate the interface one (armed, logged). | all | See the infrastructure, Arm a datacenter |
| Administration | **Audit log** | Read and export the audit log. On a datacenter: its entries only; entries without a datacenter stay with "all". On everything: read-only admin, also reads `/metrics` (Prometheus collection token). | all, datacenter | — |
| Administration | **Permissions and accounts** ✎ | Local accounts, groups, roles and assignments; what each person sees. | all | — |
| Administration | **View as** | Show the application as another person sees it, read-only (start and end logged in the audit). | all | — |
| Administration | **Integrations** ✎ | Mail, Teams, Odoo and connectors: settings, tests, notification log. | all | — |
| Administration | **Settings** ✎ | Delays, thresholds, limits and application options (Settings page); OpenID providers and sign-in directory. Break-glass accounts stay with the infra admin. | all | — |
| Administration | **Export / import the configuration** ✎ | Export the application configuration and import it again (Settings page). Exporting secrets or the database, or importing rights, also needs **Rights and accounts**; secrets, database, rights, datacenters and integrations need every datacenter armed. | all | — |
| Management | **Management** | Management dashboard: lab usage per team, capacity, costs, purchase projection. | all | — |
| Management | **Set the costs** ✎ | Management settings: RAM and storage costs, standard node, purchase assumptions, snapshots. | all | Management |

## Scopes {#perimetres}

The scope says where a role applies. It ranges from the whole installation to a single VM.

| Scope | Effect |
|---|---|
| All | Everything the role covers. |
| A datacenter | The whole datacenter: nodes, storages, health, reports, Ceph, tools, VMs, clients. |
| A pool | The VMs of this Proxmox pool. |
| A VM | This VM only. |
| A client | This client ([registry](clients-admin.md)). |
| The lab | Lab environments, within the role's quotas. |

- A datacenter covers its pools and its VMs. The **node** does not count: a migrated VM keeps its permissions.
- A function only applies on the scopes listed in the catalog.
- A permission is given on **All**, **object groups**, a client or the lab. A datacenter, a pool or a VM is given through an object group: the API and the configuration import refuse a direct permission.

## Objects and object groups {#groupes-d-objets}

An object group gathers what something needs to run: VMs, pool, storage, network, ISO, template and other groups. The **Objects** tab manages them.

- **Object groups** shows each group, its content and **who it is given to**. Each datacenter has its **built-in** group (“Datacenter Paris”), which cannot be edited.
- **All objects** lists everything {app} knows from the inventory. Search by name and filter by type.
- **In the editor**, a group can contain others, but never itself. **What it changes** shows before saving.
- **Where is it used?** gives the groups that contain the object, then the people, groups and keys that hold these groups. A permission on **All**, the datacenter or the pool is not listed.
- An object deleted in Proxmox stays listed as “not found”: remove it from the group.
- **VM or pool deleted**: what was given on it is **suspended**, and says so. The next VM of the same number, or the next pool of the same name, gets nothing from it. Give the permission again if it really is the same VM, for example after a restore.
- A group given to someone or to a key cannot be deleted. The refusal says to whom.
- **A template** in an object group can be seen and cloned. It can be neither deleted nor configured.

### “Give rights” assistant {#assistant-droits}

**Assistant** or **Give rights** opens a single window: **Who?**, **What for?**, **Where?** and **Summary**. For “Where?”, you have two choices:

- **An existing object group**: tick one or more groups.
- **Start from a VM pool**: the assistant reads the pool's VMs and proposes what they need. The pool, and the storages and networks of the same name, are ticked. Those used by its VMs, and their ISOs, are proposed unticked. **Keep as an object group** names the group it creates.

The **summary** says what the person will have, and what they will not see.

### What a person has a right to {#a-quoi-a-droit}

A person's or group's record shows **What … has a right to**: per datacenter, what they see and what they do. Under each line, **why** names the role, the object groups and the group of people that bring it. **Never** says what stays closed.

### Creation windows with object groups {#fenetres-de-creation}

A person who has object groups, without the whole datacenter, is only offered **their** pools, storages, networks and ISOs. This applies to **New VM**, **Clone**, **Add a disk**, **Add a network card**, **Insert a CD**, **Move disks** and **Restore**. The API refuses everything else (403) and names the resource.

- **A VM is born in one of their pools**: no pool, no creation. An LXC or a Docker stack requires the whole datacenter.
- **The node** is chosen among those in their groups. If they have none, **New VM** takes the freest one, and **Clone** lists the nodes that see one of their storages.
- **A clone** lands in one of their pools, on their networks. It is refused if a card of the template is outside their networks.
- **A linked clone** and a clone “on the source's storage” require all the datacenter's storages.
- **VirtIO drivers** are only mounted if they are in their groups.
- When a list is empty, a line says what is missing.

### Health, Docker, Reverse proxy and Tools of a limited account {#perimetre-vm}

With pools or VMs, without the whole datacenter, a person only sees what concerns **their** VMs. The API refuses everything else (404).

- [Health](sante.md) shows the items of their VMs, [Docker](docker.md) the hosts that are their VMs, and the [Reverse proxy](reverse-proxy.md) the sites that lead to their VMs.
- In [Tools](outils.md), “VM configuration” opens **Align autostart**, **Fix the system of Linux VMs** and **Fix the cloud-init drive**. Restarting the VMs also requires “VM lifecycle”.
- “Disk moves” opens **Moving disks**, to a storage of their groups.
- The node and cluster tools require the whole datacenter.

### A node in one's groups {#noeud-membre}

A node that belongs to a group opens its page and its actions, but not what applies to the whole cluster. Two actions are special:

- **Shell** requires the **whole datacenter**, because root on one node is root on the whole cluster. Otherwise the button does not show and the API refuses (403, logged).
- **Apply** the node network requires the whole datacenter, or “Start / stop” on **every** VM of the node. Otherwise the button is greyed out with the reason “other VMs run on this node”.

### What a person with a restricted scope sees {#ce-que-voit-une-personne-au-perimetre-restreint}

- **On a datacenter**, they see that datacenter only. The others answer 404.
- **On a pool or a VM**, they see their VMs, without the nodes, the storages or Ceph. Health, reports and tools are reduced to their VMs ([details](#perimetre-vm)).
- **PBS servers** require “See the PBS servers” on all.
- **Their own tasks** always stay visible.
- **Each operation** checks the function on the targeted VM: 404 outside the scope, 403 without the function. Every refusal is logged. **Arm** requires a function that changes things on that scope.
- **Scheduled actions**: they only see the schedules of their VMs, and create some with the actions they hold there ([details](outils.md#planificateur-dactions)).
- **Clients space**: they only see the clients of their scope ([details](clients-admin.md#droits-par-client)).

## Roles, Entra ID and configuration accounts {#roles-entra-id-et-comptes-de-configuration}

Some permissions do not come from this page, but from an Entra ID role or from the server configuration.

- The Entra roles **DevOps** and **IT**, and the `LOCAL_ADMIN_USER` account, count as **Infra admin**.
- The Entra role **Proxmox** gives every infrastructure function, and **Support** counts as **Infra read-only**.

## Examples {#exemples}

Here are four common needs, with the role and the scope that suit them.

- **On-call**: give **Infra read-only** on “Metz”.
- **Operator of a client pool**: give **Infra operator** on “pool acme (Metz)”.
- **Monitoring**: give **See the infrastructure** and **See the PBS servers** on all.
- **Backup robot**: give **Backups** only, on a datacenter.

## Lab quotas {#quotas-du-labo}

A person's role also sets what they can create in the lab. Quotas are set in *Lab › Lab settings* ([details](labo-admin.md#quotas-par-role)). A role with no quota follows the default one: 2 environments, 16 GB and 30 days ([Settings](parametres.md#labo)).

## Accounts {#comptes}

This section covers the life of a local account, from creation to deletion, and the protections specific to admin accounts.

- **New person** creates a local account with a **temporary password**, shown **only once**. Pass it on through a safe channel. The person has no permissions until they replace it ([My account](compte.md)).
- **Same roles as** gives them the direct roles of an existing person. An admin role waits for another admin.
- **Reset** gives a new temporary password and removes the permissions at once, until it is replaced. For an admin, see [below](#mot-de-passe-admin).
- **Disable** prevents sign-in and closes the session within 5 min. The permissions are kept.
- **Delete** removes the account. The audit keeps its actions.
- **Reserved usernames**: an account cannot carry the login of a configuration account (`Authentication:ReservedLogins`, `admin` by default). The *reserved username* badge marks an account to rename.
- **Your own account** cannot be disabled, deleted or reset by you. Nor can you block yourself, remove your last admin right, or block the last admin.
- **An imported schedule** belongs to the person who imports it and runs with their current permissions.

### Removing an admin role {#retrait-admin}

An admin role is Infra admin, or any role that gives “Permissions and accounts” on “all”. **Remove** creates a **request**, and nothing changes until **another** admin confirms it, even in an emergency session. Any other role is removed right away.

- The other admins receive a mail with a **personal link** that works once. With no mail set up, everything is done in the page.
- The request shows at the top of **People**, with **Confirm** (the role is removed) and **Refuse** (it stays).
- The requester can neither confirm nor refuse, but they can **Cancel the request**.
- With no answer within 24 h, the request expires and the role stays. The requester is told in their bell. This delay is *Admin removal request validity* in the [Settings](parametres.md).
- Deleting an account or a group automatically refuses its pending requests.

**The same request** is made for any action that would take admin away from someone:

- deleting, disabling or blocking their account;
- taking them out of an admin group, deleting or unlinking that group, or changing the linked directory group;
- removing “Permissions and accounts” from a role.

The message says who would lose admin. If the person stays admin through another source, the action is done right away.

### Giving an admin role {#donner-admin}

Giving admin also waits for another admin's confirmation. This is the case when you give an admin role, add a person to an admin group, link a directory group, add “Permissions and accounts” to a role, re-enable an admin account, remove *Blocked* from an admin or create an account that is already admin.

The request shows at the top of **People** with “Receives admin: …”. Two cases are done right away, and logged:

- No other admin can confirm, for example on first launch.
- You are in an emergency session. A mail then warns the admins.

When a person becomes admin, whatever the path, the admins receive the **New administrator** notification in their bell, and by mail and Teams by default ([Settings › Notifications](parametres.md#notifications)). It is also sent for a role that gives “Permissions and accounts” on a single scope. It is sent only once per role received.

### Admin access request {#demande-d-acces}

A person who comes through OpenID or the directory may arrive in a linked group that would make them admin. That group is then held back, the others apply, and an **access request** goes to the other admins. If there is no other admin, access is granted right away.

- The request is handled in every admin's **bell**, at the top of **People** or on the **person's record**. It is also sent by mail and Teams by default. It stays in the bell even if the Admin family is muted.
- **Accept** asks you to copy a **4-digit code**, which works once. Its validity and number of tries are those of arming (`securite.armement.code-validite`, `securite.armement.code-essais`). If “Code to copy to arm” is off, one click is enough.
- **Refuse** takes one click. The request does not come back while the person stays in the group.
- The person does not see the request and cannot accept it themselves.
- The request **does not expire**. Only the mail link expires, after `securite.droits.retrait-admin` hours (24 by default): then open the request in the bell or in Permissions.

### An admin's password {#mot-de-passe-admin}

An admin's temporary password is **never shown** to the person who resets it: otherwise they could sign in as them.

- If the admin's address is **verified** and mail is set up, the password goes to them by mail.
- Otherwise, a **request** goes to another admin. Whoever confirms receives the password **only once** and hands it over through a safe channel.
- An address changed by someone else is no longer verified: nothing is sent there until the person verifies it ([My account](compte.md)).

## Groups {#groupes}

A group gathers people. An **Entra ID** group is attached by its object ID or, more simply, through the **Linked groups** tab, where you search for it by name. The list says where each group comes from (**local**, Entra ID or **Directory**) and counts its members.

## Sign-in through OpenID or the directory {#connexion-par-openid-ou-par-l-annuaire}

The methods are set in [Settings › Security](parametres.md#connexion). Local accounts always remain possible.

### When a person arrives or leaves {#arrivee-et-depart}

- **At first sign-in**, the person appears in **People** with their groups. With no permissions, they see “waiting for permissions”, and the application opens as soon as they are given one. The admins receive the **New person with no rights** notification ([Settings › Notifications](parametres.md#notifications)).
- **If their account is disabled in the directory**, they lose their permissions and their session, and their API/MCP keys are revoked. **If the directory no longer finds them**, their keys are only suspended: they work again as soon as it does. The check runs at most every 15 min. If the directory is unreachable, nothing changes.
- **If you disable or delete the directory or the OpenID provider**, the people who came through it lose their session and their permissions at the next request, and their API/MCP keys are revoked. This is refused if no admin could sign in any more: first create a local admin account or an [emergency account](parametres.md#connexion).
- **The address of the directory** is refused on save if it is the machine of {app} itself or its link-local network.
- **If a local account has the same name**, even disabled, signing in through the directory is refused: the password of a local account is never sent to the directory. `DOMAIN\name` and `name@domain` count as `name`.
- **Test an account** shows a person's groups, then each role, its scope and the group that gives it, even before their first sign-in. With Entra ID, the Graph permission must be granted.

### Linking a group {#relier-un-groupe}

- **Link a group** searches for the group by name, in Entra ID or Active Directory. For Keycloak and the others, type the name as it arrives in the token.
- Give it a **role** and a **scope**: all, the lab, an object group or a client. **Blocked** is only given on “all”, and Infra admin on “all” or an object group, including a datacenter's.
- **What it changes** lists, before saving, the people who already came and what they get or lose.
- With several groups, permissions add up, except **Blocked**, which removes everything.
- **For a client portal**, first choose the directory: **Team (internal Entra)** or **Clients (separate directory)** ([portal](integrations.md#identites)). The latter only gets **Portal: view** or **Portal: operate** (start, restore), on a **Client** or a **Partner**. Linking a group to a client's portal requires the Clients functions on that client.

### Following the members {#membres-d-un-groupe-relie}

- The **People** column counts the members in Entra and those who already came. **See members** lists them with their last sign-in and their roles, with filters and a CSV export.
- Members are read again every 15 min by default. A person who already came gains or loses their permissions without signing in again.
- **Refresh** reads them again from Microsoft right away, without waiting, and says who arrives, who leaves and who is waiting for another admin.
- This requires the `GroupMember.Read.All` permission. Without it, nothing is read again, [Health](sante.md) reports it, and the page offers **Grant in Entra ID**.
- Schedules follow the same rule: without this permission, they keep the groups of their author's last sign-in, even if that person has left a group since.

## What a person sees, “view as” {#ce-que-voit-une-personne-voir-comme}

**View as** shows the application as the person sees it, **read-only**. The start and the end are logged.

- Menus, buttons, pages and totals follow their permissions, never beyond yours. What goes beyond your permissions answers as if it did not exist.
- The banner unfolds the **allowed actions** of that person.
- Reloading the page (F5) or typing an address stops “view as”.
- The **View as** function alone, on all, opens the Permissions page read-only, with the account list.

When a person's permissions change, their open pages refresh with the message “Your rights have changed”. The audit keeps every change of account, role or assignment, never a password.
