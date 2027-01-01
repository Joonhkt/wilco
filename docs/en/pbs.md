# Proxmox Backup Server

The **Backups** page shows your PBS servers: their space, their backups and what failed. You can also restore a VM there, even a deleted one, set up the jobs and free space.

![Proxmox Backup Server](../images/page-pbs-en.png)

## At a glance {#en-resume}

- **[Monitor](#vue-densemble)**: see the space left and the failures of each server.
- **[Control a server](#fiche-dun-serveur)**: check it, prune it, clean it up, update it or reboot it.
- **[Set up the jobs](#jobs-du-pbs)**: schedule a copy, a prune or a verification, or sync two PBS.
- **[Add space](#datastores-et-disques)**: create a datastore or a namespace.
- **[Restore a VM](#restaurer)**: recreate it or replace it, even if it was deleted.
- **[Test a restore](#tester-la-restauration)**: prove that a backup is usable.
- **[Diagnose](#droits-du-jeton-et-diagnostic)**: find the rights that the token lacks.

## Steps {#etapes}

These steps go from the general state of your servers to one precise backup, then to the cleanup of a datastore.

1. Open **Backups**: one card per PBS server, one ring per datastore (its usage).

   ![One card per PBS server](../images/pbs-1-en.png)

2. Click the server name: its page opens, with **Check**, **Prune** and **Clean up** at the top.

   ![A PBS server page](../images/pbs-2-en.png)

3. Open the **Content** tab, choose the datastore, type a VM number, then click the group to see its backups.

   ![Find a group](../images/pbs-3-en.png)

4. Click **⋯** on a backup, then **Protect**: no prune removes it.

   ![Protect a backup](../images/pbs-4-en.png)

5. Open the **Jobs** tab: click **▶** to run a job right now.

   ![The server's jobs](../images/pbs-5-en.png)

6. To free space, click **Clean up** and choose the datastore.

   ![Clean up a datastore](../images/pbs-6-en.png)

## Good to know {#bon-a-savoir}

- In production, every action asks for **arming** in its window and stays audited.
- To restore a VM that still exists, open the **Backups** tab of its [page](fiche-vm.md#sauvegardes). For a deleted VM, go through the [content of the datastore](#restaurer).
- If the page stays at zero while the server is backing up, the token lacks rights ([diagnosis](#droits-du-jeton-et-diagnostic)).

## Add a PBS server {#ajouter-un-serveur-pbs}

A PBS server is declared once, with a [token](premiers-pas.md#creer-le-jeton-sur-proxmox-backup-server-facultatif), in *Administration › Datacenters and PBS › PBS servers*. You choose whether it is in Production, and therefore needs arming, or in Test.

The “See” and “Operate the PBS servers” rights are granted on “all”, or through an object group that holds the server or a datastore ([Permissions](droits.md)).

## Token rights and diagnosis {#droits-du-jeton-et-diagnostic}

Read this section when a figure is missing or a button is greyed out. On PBS, a forbidden read comes back **empty**, without an error. {app} therefore reads the token's **effective rights** and compares them with its needs:

| For | Privilege | Path | Required |
|---|---|---|---|
| Datastores (usage, content, jobs) | `Datastore.Audit` | `/datastore/<datastore>` | Yes |
| Server status | `Sys.Audit` | `/system/status` | Yes |
| All tasks | `Sys.Audit` | `/system/tasks` | Yes |
| Sync jobs | `Remote.Audit` | `/remote` | No |
| Server certificate (Certificates page) | `Sys.Audit` | `/system/certificates` | No |
| Garbage collection | `Datastore.Modify` | `/datastore/<datastore>` | No (action) |
| Verification | `Datastore.Verify` | `/datastore/<datastore>` | No (action) |
| Reboot, shut down the server | `Sys.PowerManagement` | `/system/status` | No (action, `Admin` role) |

- A token only has the rights that its user **also** has. So grant each role to both.
- What is missing is shown on the connection test, on the server page and in [Health](sante.md#proxmox-backup-server). The server page gives the commands to copy for your token, then **Check the rights again**.

```sh
proxmox-backup-manager acl update / Audit --auth-id wilco@pbs
proxmox-backup-manager acl update / Audit --auth-id 'wilco@pbs!wilco'
proxmox-backup-manager acl update /remote RemoteAudit --auth-id wilco@pbs
proxmox-backup-manager acl update /remote RemoteAudit --auth-id 'wilco@pbs!wilco'
proxmox-backup-manager user permissions 'wilco@pbs!wilco' --path /
```

## Overview {#vue-densemble}

The first page answers two questions: is there any space left, and did something fail?

![PBS servers](../images/pbs-en.png)

- **Usage** turns orange at 70% and red at 90%. **Days before full** gives the nearest estimated saturation.
- Each **ring** is a datastore. A click opens its content. An unreadable datastore shows “?”, never 0%.
- **RAM** is what PBS counts, without the disk cache. In a container, it is that of the container, often low.
- **Scheduled backups →** opens the [Backup planner](outils.md#planificateur-de-sauvegardes), which sets what fills these servers.

## A server's page {#fiche-dun-serveur}

This page brings together the state of a server, its actions and its settings, like a node's page.

![A PBS page](../images/pbs-detail-en.png)

### The actions {#actions-du-serveur}

- **Check** verifies the backups that were never verified.
- **Prune** runs the scheduled prunes, one after the other. The window first simulates the result: the backups removed and the space recovered at the next cleanup.
  - During a prune, deleting or pruning a group waits its turn, and deleting a backup is refused.
- **Clean up** (GC) is what really frees the space. It is long and puts a heavy load on the disks.
- **Update** installs the server's packages through the SSH key (apt full-upgrade).
- **Reboot** and **Shut down** stop the server cleanly.
- **Shell** and **Remove the subscription banner** ([tool](outils.md)) complete the bar. On a narrow screen, the second one is under **⋯**.
- **Bulk actions ▾** acts on groups to tick, on the backups never verified, or on the orphans.

A button is greyed out when the token lacks the required privilege. Reboot and Shut down require `Sys.PowerManagement` on `/system/status` (`Admin` role on that path only):

```sh
proxmox-backup-manager acl update /system/status Admin --auth-id wilco@pbs
proxmox-backup-manager acl update /system/status Admin --auth-id 'wilco@pbs!wilco'
```

Stopping a task started elsewhere requires `Sys.Modify` on `/system/tasks` (`Admin` role, **never on `/`**):

```sh
proxmox-backup-manager acl update /system/tasks Admin --auth-id wilco@pbs
proxmox-backup-manager acl update /system/tasks Admin --auth-id 'wilco@pbs!wilco'
```

### The tabs {#onglets}

| Tab | Content |
|---|---|
| Summary | CPU, RAM and datastores; specifications; who backs up there; largest groups; jobs; last 24 h charts; usage over 30 days. “Full in about N days” follows the average growth over the period. It is absent if usage is stable or falling, and orange below the adjustable threshold. |
| Content | The datastores as chips, then the [content](#contenu-dun-datastore) of the one chosen. |
| Jobs | The [jobs](#jobs-du-pbs) (sync, prune, verify, garbage collection) and the remotes. A job disabled in PBS shows “disabled”, and “Prune” does not run it. |
| Datastores | The [datastores](#datastores-et-disques) (path, usage, namespaces) and the server disks. |
| Updates | Pending packages. |
| Tasks | Filters, log (**Copy**); a running task can be stopped (“Operate the PBS servers”, arming). |

### Rights, accounts and SSH key {#comptes-et-cle}

- The **token OK** badge opens the diagnosis of the token's rights.
- **Availability 30 d** is green when the objective is met, and leads to the [Availability](rapports.md#disponibilite) report.
- **PBS identities**, at the bottom of the summary, manages people's PBS accounts and their **PBS rights**. You must be an Infra admin ([PBS identities](architecture.md#identites-pbs)).
- **Maintenance SSH key**, at the bottom of the summary, gives the state of the key on this server, with **Check**, **Try** and **Forget**. It needs the same rights as the [Integrations](integrations.md#cle-ssh-de-maintenance) page.
- **SSH script** opens the script window of this key, for those who operate PBS.

## PBS jobs {#jobs-du-pbs}

The **Jobs** tab sets what the server does by itself: copy, prune, verify. It is open to those who operate PBS, and every action asks for the server's arming.

Each row shows the schedule, what the job does and its last run. You can run it right away, edit it or delete it. The backups already made stay.

### Creating a job {#creer-un-job}

**New job** offers three types:

- **Sync** copies a remote datastore, read through a remote, to a local datastore.
- **Prune** keeps the last N backups, and one per day, per week or per month. The preview shows what the next run would remove. Protected backups are kept.
- **Verification** reads the data again and skips what was verified less than N days ago.

The **Advanced settings** add the namespaces, the rate limit, a note and, for a prune, hourly and yearly keeping.

Beware of **Remove what vanished at the source**, unticked by default: if the remote empties, the local backups are deleted too. The window counts what you can lose and asks for the job name.

### Syncing two PBS {#synchroniser-deux-pbs}

**Sync with another PBS** links two servers already declared in {app}, in a single window. You must manage the datacenters.

1. Choose the other server and the direction: **to** the other (this PBS is the source) or **from** the other (this PBS receives).
2. Choose the datastore and the namespace on each side, then the job name and its schedule.

- {app} creates on the source the `wilco-sync@pbs` account and a token, which can only read this datastore (`DatastoreReader` role). It then creates the remote and the job on the target.
- The token's secret is never shown, logged or kept.
- Both PBS must be armed. {app}'s token must have `Permissions.Modify` on the source and `Remote.Modify` on the target.

### Runs and remotes {#passages-et-remotes}

- **Runs**, the clock of a sync job, lists its latest runs, with the size copied and the reason for a failure. A failure also shows up in **Health**.
- **Add a remote** asks for a name, a server, a user or a token, and a secret that never comes back. **Read** fetches the certificate fingerprint: compare it with the screen of the remote PBS. You must manage the datacenters.
- **Remove** is refused while a sync job uses the remote.

{app}'s token must have `Datastore.Modify` on the datastore for jobs, `Remote.Read` on the remote for a sync, and `Remote.Modify` on `/remote` for remotes.

## Datastores and disks {#datastores-et-disques}

The **Datastores** tab is for organising the backups and adding space. It also shows the server's disks: size, model, usage and SMART state.

- **New namespace** asks where to put it in the tree, then its name. One namespace per client keeps its backups apart.
- **New datastore**, for those who manage the datacenters, offers two locations:
  - an **existing folder** on a disk already mounted, never a system folder;
  - a **free disk**, formatted for the occasion (ext4 advised, or xfs) and mounted under `/mnt/datastore/<name>`.
- The scheduled garbage collection is set right after the creation. Once a day (daily) is advised.

**Formatting cannot be undone.** The window shows the model, the size, the serial number and the content of the disk, then asks for its name. {app} reads the disks again before acting, and refuses a disk that is mounted, partitioned, or that PBS does not call unused.

The token must have `Datastore.Allocate` on `/datastore` to create, `Sys.Modify` on `/system/disks` to format and `Sys.Audit` on `/system/disks` to read the disks.

## A datastore's content {#contenu-dun-datastore}

This is where you find the backups of a VM, to protect, delete or restore them. The list shows the groups (`vm/150011`, `ct/103049`) of **all namespaces**, with a search and [filters](navigation.md#listes-deroulantes-et-filtres).

### Reading the list {#lire-la-liste}

- **VM / CT** tells which machine the group belongs to. The match is made by namespace, or else “by VMID”.
  - **collision**: VMs of several datacenters have the same VMID in one namespace. Use one namespace per cluster.
  - **orphaned**: the VM is gone. A template is never orphaned, and carries the “template” badge.
  - **cannot tell**: the datacenter is unreadable, so the group is not counted as orphaned.
- **Latest backup** turns orange after 26 h and red after 72 h.
- A click on the group unfolds its **snapshots**, with the date, the size, the verification, the protection and the notes.

### Deleting and pruning {#supprimer-et-purger}

- A group that keeps protected backups cannot be deleted. **Unprotect** opens in the same window, then click **Delete** again.
- If your right comes from a datacenter only, and another datacenter also writes to this namespace, you delete, prune and unprotect only the backups proven to be those of your VMs (same uuid).
- Deleting a group is refused if its content has changed since it was shown. Open the window again to see what it holds.
- **Prune** only handles the groups covered by an active prune job. The others are left out, with the reason on hover.
- The prune window can unfold the list of what will be removed, with a search and a CSV export.

### Restoring a VM {#restaurer}

**Restore**, on each snapshot, offers two destinations:

- **to a new VM**, even if the original was deleted. You need the “VM creation and deletion” function. The old number is proposed if it is free, otherwise the next one;
- **in its place**, if the VM still exists. You need the “Backups” function. The VM is stopped first, and what it wrote since the backup is **lost**.

On an orphaned group whose number is free, **Recover the VM** directly opens the restore of the latest backup.

A new VM is a **restore copy**:

- It keeps the original name and MAC addresses. Tick **Regenerate MAC addresses** to get new ones.
- It does not start with the node, carries the `restauration` tag instead of its tags, and is in no pool. It therefore counts in no client.
- While the original exists, **Network card unplugged** is ticked by default to avoid an IP conflict. Without this box, the copy cannot start after the restore. To put it back on the network, open its page, Resources › Network, then **Plug back in**.

A few points about the location and the progress:

- The restore goes through a datacenter that writes to this datastore.
- The original host is chosen by default, and the recommended node is marked. **Original storages** is greyed out on a node that lacks them: the storage with the most free space is then proposed.
- Several restores on the same storage of a node run **one at a time**. The next ones wait, with their rank.
- The throughput, the time left and the progress of each disk can be read in the [Tasks](taches-audit.md#page-dune-operation).
- If the restore fails, the half-restored new VM is deleted. A VM that existed before is never touched.

### Unencrypted backup on a storage with a key {#sauvegarde-en-clair}

Proxmox refuses to restore an unencrypted backup through a PBS storage that has a key. The window says so beforehand, and nothing is stopped.

- **Restore through a temporary storage without key** works around this refusal, to a new VM only. {app} adds the `wilco-tmp-<no.>` storage on this node, restores through it, then removes it, even on failure. If {app} restarts in the middle, it removes it afterwards outside production; on a production, [Health](sante.md) shows it with **Remove**.
- {app}'s PBS token must be able to read the datastore. Otherwise, the choice is greyed out: in Proxmox, add a second PBS storage without a key to this datastore yourself, restore from it, then remove it.

### Testing a restore {#tester-la-restauration}

**Test the restore** proves that a backup is usable, without touching the original VM. You need VM creation and arming.

- The latest backup is restored into a temporary VM `wilco-test-restau-…`, with its network cards unplugged, then started.
- The test passes if the VM runs and its QEMU agent answers within the set delay (`pbs.test-restauration.delai`).
- The temporary VM is then deleted, even on failure. If {app} restarts during the test, it is deleted at the start of the next test on that datacenter.
- The latest result shows on the group.

## Inconsistent owner {#proprietaire-incoherent}

This section helps when the backups of a VM fail with `backup owner check failed`. PBS only accepts a backup from the group's **owner**. A group created by `root@pam` therefore refuses those of a storage that writes with `bkp@pbs`.

{app} reports it on the group and in [Health](sante.md#proxmox-backup-server). First check that it is not a VMID collision. Then click **⋯** on the group and **Change owner**, or run the command given:

```sh
proxmox-backup-client change-owner ct/103049 'bkp@pbs' --ns pve-cobalt --repository 'root@pam@192.0.2.40:backups'
```

You can also do it in PBS: *Datastore › Content › right click › Change owner*.

The change is refused, and the command not given, when the group may belong to another datacenter: same VMID in the same space, unreadable datacenter, or group held by its account. Retention would then erase the backups of the other VM. Give each datacenter its own namespace first.

## A VM's backups seen from PBS {#sauvegardes-dune-vm-vues-du-pbs}

The **Backups** tab of the [VM page](fiche-vm.md#sauvegardes) shows the VM's group on each PBS, with its namespace, its latest backup and its owner.

You can delete a VM with its backups. This is refused if another datacenter writes to the same datastore and namespace, or if an unreadable datacenter wrote there according to its last read.

## Settings {#parametres}

The thresholds, the delays, the number of tasks read and the size of the lists are set in *Settings › Backups and PBS* ([details](parametres.md#sauvegardes-et-pbs)).
