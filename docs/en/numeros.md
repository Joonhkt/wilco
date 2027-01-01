# Operation numbers {#numero-des-operations}

Every operation in {app} has a readable number, for example **11131.26A-42**: a VM restarted on datacenter 1, the 42nd operation of October 2026. Give it to support, or search for it yourself, to open that operation directly. Here you will see where to read this number and how to understand it, then the list of all the codes.

## At a glance {#en-resume}

- **[Find an operation](#support-retrouver-une-operation)**: open it from its short form.
- **[Where to find it](#ou-le-trouver)**: read and copy a number in the tasks, the VM sheet and the audit.
- **[Reading a number](#lire-un-numero)**: understand each of its parts.
- **[Objects](#objets)** and **[function families](#familles-de-fonctions)**: decode the first four digits.
- **[Machines](#machines)** and **[infrastructure](#infrastructure)**: look up a code that starts with 1 or 2.
- **[Storage, backup and network](#stockage-sauvegarde-et-reseau)**: look up a code that starts with 3 or 4.
- **[Clients and lab](#clients-et-labo)** and **[{app}](#wilco)**: look up a code that starts with 5 or 9.

## Support: finding an operation {#support-retrouver-une-operation}

When someone reports a problem, the short form is enough to open the operation and read what happened.

1. Ask for the short form, read in **My tasks** or the task bar (“26B-46”).
2. Open **Tasks** and type it in the search: the operation comes up, on its own.

   ![Searching a number in Tasks](../images/numeros-1-en.png)

3. Click the row: object, function, duration, cause of a failure and **Log**. The full number is at the top.

   ![Operation details](../images/numeros-2-en.png)

## Where to find it {#ou-le-trouver}

The number follows the operation wherever it is shown. The lists show its short form, such as “26A-42”.

- **My tasks** shows it at the end of the line, after the message (“Reboot of compta2”).
- The **task bar** and the **Tasks** page show it at the start of the row. The full number appears on hover and is copied in one click. A click on a numbered task opens the operation's details.
- The **VM sheet** shows it before each **Last task**. In the sheet's menu, **Operations** lists the VM's latest operations, with the “Audit log” function. A click opens the details, and **See all** opens Tasks on this VM only.
- The **task log** and the **job details** carry the number at the top, with **Copy the number**.
- The **audit log** has a **No.** column. All the entries of an operation, from launch to end, carry the same one.
- A **datacenter** and a **PBS server** show their own number, “No. 1”, before their name and on their page.

### Search for a number {#chercher-un-numero}

- The search of Tasks, jobs and the log accepts `26A-42`, `26a 42`, `26A42` or the full number. It only shows that operation.
- In **{app} jobs**, a number without a job points to its Proxmox task. A grouped job is also found by the name of one of its VMs.

### What keeps the same number or the same code {#meme-numero}

- A job (tool, grouped action, maintenance, client sequence, lab action) has a single number. Its steps, their tasks, their audit entries and its end all reuse it.
- An action performed by Claude ([{app} through Claude](labo-mcp.md)) carries the code of the same action on screen, for example `1111` to start. Its arming request, approval, refusal and expiry go from `2151` to `2154`.
- The **Solution** button, under **Explain**, keeps the code of the action applied, for example `1157` to unlock.
- An operation on a PBS carries the PBS's number instead of the datacenter's. The action keeps its code: restarting gives `3113` for a PBS and `2313` for a node.

## Reading a number {#lire-un-numero}

The number reads from left to right: the object, the action, the datacenter, then the month and the rank of the operation. The table details the example **11131.26A-42**.

| Part | Example | Meaning |
|---|---|---|
| Object | `11` | what the operation is about (2 digits, table below) |
| Function | `13` | the family (1 digit) then the action (1 digit) |
| Datacenter | `1` | its number, given when added and never reused; `0` outside a datacenter (accounts, settings) |
| `.` | | |
| Year and month | `26A` | 2 digits for the year, the month in hexadecimal (1 to 9, then A, B, C) |
| `-` no. | `42` | number of the operation in the month, for the whole of {app}, starting from 1 |

- Spoken aloud, **26A-42** is enough to find the operation. The beginning describes it.
- The number is given at launch and never changes. The date, time and node are in the operation's details.
- The datacenter and the number take as many digits as needed: the number has no fixed width.
- A code is never reused. New ones are only added.

## Objects {#objets}

The first two digits say what the operation is about. In each family, the objects go from largest to smallest.

| Family | Objects |
|---|---|
| 1 Machines | `11` VM · `12` LXC · `13` Docker container · `14` template · `15` Docker stack · `16` Docker host · `17` app template |
| 2 Infrastructure | `21` datacenter · `22` cluster · `23` node |
| 3 Storage and backup | `31` PBS · `32` Ceph · `33` storage · `34` ISOs and images |
| 4 Network | `41` SDN · `42` firewall · `43` switch · `44` other active device (router, access point) |
| 5 Clients and lab | `51` client · `52` client catalog · `53` lab environment · `54` lab template · `55` partner |
| 9 {app} | `91` account · `92` group and rights · `93` role · `94` setting · `95` integration · `96` health · `97` VM services · `98` vulnerability · `99` probe |

## Function families {#familles-de-fonctions}

The next two digits say what was done: first the family, then the action. The same action keeps the same digit on every object.

| Family | Actions |
|---|---|
| 1 Power | 1 start · 2 shut down · 3 restart · 4 stop (forced) · 5 reset · 6 suspend · 7 resume · 8 start at boot · 9 restart a service |
| 2 Moving and HA | 0 relocate · 1 migrate · 2 move a disk · 3 put under HA · 4 change HA · 5 remove from HA · 6 HA rule · 7 HA policy · 8 HA maintenance · 9 return ignored |
| 3 Backup | 1 back up · 2 restore · 3 backup job · 4 verify · 5 prune · 6 garbage collect · 7 delete a backup · 8 delete a group · 9 protect |
| 4 Snapshot | 1 create · 2 roll back · 3 delete |
| 5 Configuration | actions specific to each object (tables below) |
| 6 Disks and media | 1 OSD · 2 grow a disk · 3 add a disk · 4 CD drive · 5 upload an ISO · 6 delete an ISO · 7 download a cloud image · 8 plug or unplug a network card |
| 7 Life cycle | 1 create, add · 2 clone · 3 delete, remove · 4 convert to template · 5 edit · 6 import · 7 enable · 8 disable · 9 refresh |
| 8 Maintenance | 1 update · 2 refresh packages · 3 SSH script · 4 CPU governor · 5 subscription banner · 6 certificate · 7 schedule a maintenance · 8 deploy · 9 synchronise |
| 9 Access and tools | 0 read command suggested by the AI · 1 console · 2 shell, terminal · 3 test · 4 arm · 5 disarm · 6 access denied · 7 run a tool · 8 interrupt a job · 9 stop a task |

## All functions {#toutes-les-fonctions}

Here are all the codes, sorted by family of objects. Read the code after the object's number: `13` on a VM (`11`) gives `1113`. A row marked “—” is a read, without a number.

### Machines

This table covers VMs, LXC containers, Docker and templates.

| Code | Function | Objects |
|---|---|---|
| 11 · 12 · 13 · 14 | start · shut down · restart · stop (forced) | VM, LXC, Docker container and stack |
| 19 | restart a known service in the VM, among those of the setting “Services that can be restarted in a VM” (`systemctl restart`, or `Restart-Service` on Windows); also requested from the client portal | VM |
| 12 | shut down with its timeout and a forced stop at the deadline (Shut down window, `timeout` and `forceStop` of `status/shutdown`): same code, timeout and force in the detail; in bulk under 97 | VM, LXC |
| 13 · 14 | force restart (no stop delay) · force stop (kill), also from the scheduler | Docker container and stack |
| 15 | reset | VM |
| 16 · 17 | suspend · resume | VM, LXC |
| 18 | start at boot; startup order (order, delay, shutdown timeout) under the same code | VM, LXC |
| 20 | relocate to another datacenter (direct link or shared PBS, one job; “Keep 7 more days” of the original under the same code); deleting the original: 73, going back: 12 then 11 | VM, LXC |
| 21 · 22 | migrate · move a disk | VM, LXC |
| 26 | relaunch by live migration (Tools › Bulk VMs) the VMs on an old QEMU, or every VM on Ceph after a key change. One job, one step per VM: each migration keeps 21, each disk moved away and back keeps 22 | VM |
| 23 · 24 · 25 | put under HA · change · remove, including the HA resource left by a deleted VM (“Clean up”). “Repair the HA service” removes then adds back a service in error, without stopping the VM, under 24. “Take the VM out of HA and migrate it”, in a maintenance, writes 25, 21 then 23 | VM, LXC |
| 24 | edit HA: restarts in place and relocations (`max_restart`, `max_relocate`, High availability window): same code | VM, LXC |
| 31 · 32 · 37 | back up · restore · delete a backup outside PBS (with the VM). A VM is restored onto itself, to a new VM from PBS › Content, or from a NAS backup of the VM page, without touching the original. The start, the rate limit, the temporary PBS storage and the removal of a half-restored VM keep the same number. The client portal can also request a restore, beside or in place (setting “Gestures allowed to clients”) | VM, LXC |
| 30 | download files from a PBS backup (page › Backups › Browse files: a file as is, a folder or a selection as .zip; nothing is written, no arming) | VM, LXC |
| 32 | restore a file from a PBS backup into the VM through the guest agent (60 KB at most). “Beside”, it is written as .restauré; “in place”, the current one is kept as .avant (.avant-2 if it exists). The file is then read again and compared | VM |
| 39 | Proxmox protection set or removed (page › … › Protect, bulk bar of the Inventory: one job, one step per VM, under the same number) | VM, LXC |
| 37 | NAS backup deleted from the VM page (⋯ menu of the row: VM name retyped, refused when protected); reading a backup's content before a restore is a read, without a number | VM, LXC |
| 41 · 42 · 43 | snapshot: create · roll back · delete. Creating in bulk (bulk bar, MCP tool `create_snapshots`) and deleting those a package update kept (page of its job) each make one job, with one step per VM, under 41 and under 43. Rolling back to the last snapshot and deleting it (▾ menu of Snapshot) makes one job, under 42 then 43 | VM, LXC |
| 50 | keep current: a pending configuration change cancelled (Restart window of the page, revert of the key) | VM, LXC |
| 51 | configuration (resources, network, options; RAM reduced from Health, "Reduce RAM") | VM, LXC; files of a Docker stack |
| 51 | “Save and apply”: files checked and saved, images pulled, services restarted, one job; “Restore the applied one” and “Apply the host's one” under the same code | Docker stack |
| 52 · 53 | QEMU agent (VM sheet; in bulk: Tools › Guest agent, “Enable the agent”) · OS type | VM |
| 40 | PCI or USB device passed to a VM through a mapping (VM sheet › Hardware): refused under HA, applied at next start; failure included | VM |
| 54 · 55 · 56 | cloud-init · cloud-init key · switch to cloud-init; free user-data (file `wilco-<n°>-user.yaml` written or removed through the SSH key, `cicustom: user=`) under 54 | VM |
| 76 | personal SSH key added or removed (My account › My SSH keys) | VM |
| 57 | unlock (leftover lock) | VM, LXC |
| 58 | note (Proxmox description written from the page; edited or removed under the same code) | VM, LXC |
| 59 | CPU type (“Change” on the page: the best common to the nodes) | VM |
| 85 | CPU of several VMs (Tools › Bulk VMs › Change the CPU): type, sockets and cores, limit and weight. One job, one step per VM, hot when possible or at the next restart. An immediate restart (through HA for an HA VM) writes a 13 under the same number | VM |
| 86 | RAM reclaimed (Tools › Bulk VMs › Free host RAM): the cache is dropped in the Linux VM, then the balloon is inflated to the used RAM plus the margin, and given back. One job, one step per VM, each VM audited. The balloon kept is recorded under 66, the command in the VM under 92 | VM |
| 65 · 66 | Dynamic RAM (balloon): minimum memory set (`balloon`, VM page or Health “Enable dynamic RAM”) · balloon forced right away (“Reclaim now”, `balloon` command of the QEMU monitor) | VM |
| 60 · 61 | VM tags (sheet pencil, `tags` of the configuration) · VM pool (added to the new pool, removed from the old one) | VM, LXC |
| 62 | grow a disk | VM, LXC |
| 68 | plug or unplug a network card (page › Resources › Network, “Plug back” / “Unplug”: `link_down` of netN, the rest of the line kept) | VM, LXC |
| 63 · 64 | add a disk · CD drive | VM |
| 84 | I/O cap of a disk (Health › I/O wait, "Cap I/O": `mbps_rd`, `mbps_wr`, `iops_rd`, `iops_wr` of the disk line, hot, set or removed) | VM |
| 80 | remove a disk (sheet › Resources › Disks, “Delete the disk”, name retyped): it is detached then deleted in one gesture. Also covers an unused volume | VM, LXC |
| 79 · 83 | change a network device (sheet › Resources › Network, pencil): network, VLAN, firewall, model, MAC address, rate and MTU, the rest of the line kept · remove a network device, with the VM's `ipconfigN` | VM, LXC |
| 44 · 45 · 46 | container options (CT sheet › Options card): swap, DNS, search domain, IPv6, console and the nesting, keyctl, fuse and NFS features. Those Proxmox reserves to root go through the maintenance SSH key and also require the “Node maintenance” function · mount point added, on a new volume, never a host folder · privileged ↔ unprivileged conversion: one job backs up, restores under a new number, checks, then swaps the names | LXC |
| 93 · 94 · 95 | change a disk (sheet › Resources › Disks, pencil): cache, discard, SSD, backup, IOThread and I/O mode, the rest of the line kept · detach a disk, whose volume stays “unused” (with “and delete”: 80) · attach an unused volume, its options kept | VM |
| 96 · 98 | boot order (sheet › Resources › Boot) of the ticked disks, drives and cards · cloud-init drive added, created empty (4 MiB) | VM |
| 70 | add a network device (sheet › Resources › Network: first free `netN`, bridge or VNet, VLAN, model, firewall; live; MCP tool `add_guest_network`: same code, its own arming gesture) | VM, LXC |
| 75 | password of a VM account changed through the QEMU agent (QEMU agent card › Password, `agent/set-user-password`; only the account is audited) | VM |
| 71 · 72 · 74 | create · clone · convert to template | VM, LXC, template; create: Docker stack too |
| 72 | copy to another host: folder, files, volumes created empty, images, startup, one job; the original stack is not touched | Docker stack |
| 71 | new VM from a ready image (clone of a cloud-init template), an ISO or a home-made template. The chosen system sets the OS type, disk, card and agent. The VirtIO drivers, mounted by default for Windows, are downloaded first if missing. The code is the same in every case | VM |
| 71 | new VMs in a series (“Number” of New VM): one job, one non-blocking sub-task per VM, a single number for all | VM |
| 83 | create with a Helper-Scripts script (“SSH script” action; job and “helper-lxc” command of the SSH key, script version noted; catalog re-read in the background: no number) | LXC |
| 71 · 79 · 73 | cloud-init template (ISOs and images › Templates): create · refresh under the same number (in one click or on its own) · delete the expired old ones | template |
| 71 | ready-to-use template: from an official cloud image (checksum verified), a VM (copy first) or a Windows Server ISO (unattended install); one job, one step per gesture, under the same code | template |
| 73 | ready-to-use template: "Undo", delete the copy made by the assistant (marked, name retyped, stopped first) | VM |
| 73 | delete | VM, LXC, template, Docker container and stack |
| 81 | update | Docker container and stack |
| 42 | go back to the previous version: the images noted before the last “Update” are pinned by a temporary compose override, then the services are restarted. The compose.yaml is not modified. A single way back is kept. One job, with arming and audit | Docker stack |
| — | check image updates: local and registry digests compared, nothing is pulled or restarted; a read, no number | Docker stack |
| 81 | update packages (apt or dnf through the QEMU agent, `pct exec` for a container, Windows Update for a Windows VM; snapshot before and restart at the end under the same number); in bulk: 97 | VM, LXC |
| 77 · 78 | Windows Defender of a Windows VM: turn real-time protection back on · off (SSH key → QEMU agent); reading the state has no number | VM |
| 71 · 75 · 73 | connect · edit · remove | Docker host |
| 55 · 57 | “Connect” read-only · “Remove write access”, by the guest agent or by hand. The account is outside the docker group (57 removes it) and its key only runs {app}'s read script: every write action is refused afterwards. It takes the right to connect a Docker host, and arming | Docker host |
| 52 | install {app}'s key with the account password: **retired** (kept for the audit, never reused) | Docker host |
| 54 | install {app}'s key through the guest agent (default way of “Connect”): the QEMU agent runs the command as root in the VM, checks Docker and sudo, and creates the account if missing. It takes the right to connect a Docker host, and arming | Docker host |
| 93 | test the saved connection | Docker host |
| 37 | clean: untagged images and build cache removed, never volumes nor images in use; one job, arming, audit; the space read (`docker system df`) is a read, no number | Docker host |
| 91 | live logs | Docker container and stack |
| 91 | console | VM, LXC |
| 90 | “Run” a read command suggested by the AI in the VM or container (Explain): allow-list checked again on the node, armed, output kept with the conversation; refused outside the allow-list (audited) | VM, LXC |
| 92 | run a free command in the VM or container (“Run a command” window of the VM page, MCP tool `run_guest_command`), one VM per command. It is armed, and the token's “commands” right must be ticked on purpose. If “Production arming by passkey” is on, the exact command and the VM are signed with a passkey on every datacenter, and MCP is refused. The detail keeps the command, exit code, duration and line count, never the output. Refusals before running are audited | VM, LXC |
| 92 | “Last errors” (sheet › Summary): a fixed read command chosen from the system (`journalctl -p err`, or `Get-WinEvent` on Windows), same path, same arming and same audit as the free command; nothing is typed | VM, LXC |
| 92 | terminal | Docker container |
| 71 · 75 · 73 | app template (Tools › App templates, function “Manage app templates”, never with an API key nor MCP): create · edit · delete. The detail keeps the old and new text, the file hash and the revision, never a secret | app template |
| 88 | install an app in a VM from a template (VM page, Tools › App templates, MCP tool `install_app_template`), armed on the VM's datacenter. The job runs Checks, Source, Install and Cleanup through the QEMU agent. The detail keeps the template, revision, parameters (secrets masked), hash, code and duration of each step. The VM fetches an uploaded file through a one-time link. Refusals before launch are audited | VM (its datacenter in the no.) |
| 97 | grouped job (one action on several VMs or containers, a single number for all) | VM, Docker container |
| 99 | stop a task (the task's object: VM, LXC, node or PBS) | VM, LXC |
| 21 · 43 | migrate after deleting the snapshots that block it: one job, snapshots deleted under 43 then the migration under 21; no new code | VM, LXC |
| 67 | replication run right now (Health "Run the replication", `schedule_now`; the extra `__replicate_` snapshot on the target deleted under 43) | VM, LXC |
| 82 | ZFS replication created for a VM (Health › VMs that cannot move, "Replicate to another node", `cluster/replication`); one line per VM | VM, LXC |
| 82 | replication created from a VM page (Summary › “Replicate”): same window and same code as Health | VM, LXC |
| 87 · 88 · 89 | replication (datacenter page › Replication): edit (schedule, rate, comment) · disable or enable · delete (target copy erased at the next run); “Run now”: 67; log read only, no number | VM, LXC |
| 69 | orphan disk deleted (Health "Free space", leftovers of a deleted VM, ticked by hand) | VM, LXC |
| 47 | upgrade the release of a Debian VM (page › “Upgrade the release”: 11 → 12, 12 → 13), with checks, mandatory snapshot, reboot and check after. Third-party repositories are disabled, then proposed. In bulk from the Inventory: 97, one VM at a time. Roll back to the snapshot: 42 | VM |

### Infrastructure

This table covers datacenters, clusters and nodes. It also points out the actions of a node that apply to a PBS (`31`).

| Code | Function | Objects |
|---|---|---|
| 71 · 75 · 73 | add · edit (colour included) · remove | 21, 31 (PBS) |
| 93 · 94 · 95 · 96 | test the connection · arm · disarm · access denied | 21, 31 |
| 92 | parameter refused for an MCP gesture (wrong typed name, unknown parameter, value out of the list): VM and reason in the detail | 21 |
| 93 | check the token permissions: read only, no arming, under the code of the connection test; the verdict (functions, masked paths) in the detail | 21 |
| 76 | datacenter token created by {app} with a root account (“New datacenter” wizard): user, role, rights and token. The gesture fails if the token already exists, if the user lacks the {app} marker, if a role of that name has other privileges or if the account is refused. The password and the secret are never in the detail | 21 |
| 81 · 82 · 83 · 84 · 85 · 86 | action scheduler: create · edit · delete · pause · run (one job, one step per VM; refusal at the scheduled time under 85) · resume | 21 |
| 71 · 75 · 73 | “Add a production”: enrolment token issued · production linked by the link code, then a passkey or arming (certificate issued) · enrolment cancelled or connector removed (certificate revoked, tunnel closed). The token and the keys are never in the detail | 21 |
| 75 | core signing key renewed (“Change the core key”, {app} status), signed by an admin passkey, otherwise armed. The new key is announced to the connectors, and the old one stays accepted during the set overlap. Refusals are audited under the same code. The private key is never in the detail | 21 |
| 81 | production connector updated in its next window ({app} status): request armed on each of its datacenters, audited even when refused; image signed outside the core, version and window judged on the VM; never a key | 21 |
| 51 · 52 · 53 · 54 | arming requested by an API/MCP key · granted · refused · request expired (all four under the request's number) | 21 |
| 51 · 52 · 53 · 54 | arming requested by an MCP tool: same codes, valid for that tool only. Extra actions: relocate 20, restore 32, scheduled backup 33, resources 51, disk 63, network card 70, create 71, clone 72, delete 73. The request names its target to pin a node's cards (2359), restart a Docker container (13), enable ACME (2355) and for a Health gesture (2380), which keeps its own code | 21 |
| 31 | run a scheduled backup now (row ⋯ menu, Proxmox “Run now”: one `vzdump` per node with its settings and VMs); success and failure | 21 |
| 33 | backup job (scheduler included: enable, disable, storage, schedule; “Clean up” of a deleted VM it lists) | 21 |
| 33 | backup job from a VM's page: “Add to” (the VM added, the rest unchanged), “Enable” a disabled one | 21 |
| 33 | backup job, advanced settings: hourly retention, rate, catch-up of a missed run, notification mode; “Stop Proxmox's mail” (`mailto` removed); same code, none new | 21 |
| 97 · 98 | run a tool · interrupt a job | 21 |
| 57 · 58 | silence the datacenter notifications (page, 1 h, 4 h or until 8 am; end in the detail) · restore them | 21 |
| 77 · 78 | Proxmox alerts (Settings › Notifications): {app}'s target and “all” matcher set (sendmail, host relay), test mail in the detail · removed; never a {app} secret | 21 |
| 61 · 62 · 63 · 64 | a person's Proxmox identity (realm `wilco`): user or token created · group changed · token or user deleted · provisioning refused (suspect group, doubtful person). {app} creates it when rights are given to a group. The token secret is never in the detail | 21 |
| 65 | writes with the datacenter token: Proxmox identities not active on this datacenter, one line per datacenter at the first write | 21 |
| 66 · 67 · 68 | Proxmox identities, block of the datacenter sheet: stop only (accounts kept) · stop and delete (accounts and tokens, datacenter name retyped) · creation token set (refusals included, never the secret); armed | 21 |
| 69 | Proxmox identities, block of the datacenter sheet: pass requested (« Run the pass again »), on this datacenter only | 21 |
| 55 | capacity baseline (Reports › Load, "Save as baseline": aggregates only, the previous one goes to the history; "Remove") | 21 |
| 97 | run a grouped job (backup groups) | 31 |
| 26 · 27 · 51 | HA rule · HA policy · cluster options, one window per group of the Options tab: migration, bandwidth, HA, VM IDs, tags, console and keyboard, other. “Restore the default” keeps the same code | 22 |
| 51 | cluster options: HA VM placement (`crs` basic, static, dynamic), continuous rebalancing, replication network, HTTP proxy; “static” placement set from Health (“Set to static”): same code | 22 |
| 71 · 75 · 73 | resource pool (datacenter page › Pools): create · edit (comment, storages; VMs added or removed under each VM's 61) · delete (empty pool only) | 22 |
| 26 | HA rule “keep together” or “keep apart” (PVE 9, `resource-affinity`), comment, disable or enable a rule: same code as the other HA rules | 22 |
| 12 · 13 | shut down · restart | 23 |
| 11 | start a powered-off node through its IPMI (iDRAC, iLO, Redfish, IPMI; refusal included) | 23 |
| 12 | shut down a node cleanly through its IPMI (Redfish GracefulShutdown, IPMI soft; empty node; refusal included) | 23 |
| 91 | node screen captured through its IPMI (iDRAC) while a maintenance waits for it to stop and come back (one entry per step; refusal included) | 23 |
| 54 | IPMI certificate of a node: another certificate presented, connection refused before the password (audited with both fingerprints); "Accept the new certificate" (Health, admin infra, arming) | 23 |
| 94 | test a node's IPMI (“IPMI” window): read without saving or changing anything; failure included | 23 |
| 51 · 52 | a node's IPMI (save, edit, remove; password never recorded) · firmware updated through it (job, one firmware at a time; the restart that applies them: 13) | 23 |
| 53 | a node's target CPU (Reports › Load, host detail: model, cores, threads; save, edit, remove; {app} data, nothing is written to Proxmox) | 23 |
| 52 | “Empty then update”: the node maintenance (empty, firmware, restart, bring the VMs back) under the maintenance's number, a single job | 23 |
| 28 · 29 | HA maintenance · return ignored | 23 |
| 81 · 82 · 83 · 84 · 85 · 86 · 87 | update · packages · SSH script · governor · banner · certificate · schedule a maintenance (“Unschedule” keeps this code, with its own audit line). “Update only”, in place, without emptying or rebooting, is under 81, for everything as for a single package. In a maintenance, “Remove the CD then migrate” writes 64 then 21. “VMs without room in the plan” is a job question, with no code of its own: a migrated VM writes 21, a VM shut down keeps the code of those the maintenance shuts down | 23 (81, 83, 85: 31 too) |
| 58 | resume a stopped maintenance, or a node addition stopped after joining the cluster (the entry keeps the number of the resumed job) | 23 |
| 83 · 85 | “SSH script” window (node page, Health, points to check, Cluster menu): script updated, banner removed, on the ticked nodes; one job per datacenter or PBS (no new code) | 23 (31 too) |
| 88 | SSH script updated at {app} startup (`WILCO_SCRIPTS_AUTO=true` in the docker compose), under the “{app} (démarrage)” account, one server at a time. There is no arming: the compose consent covers this single gesture. The audit keeps one line per server and one summary line, which also goes to the admins' bell | 23 (31 too) |
| 97 | run a maintenance right away (“run a tool”; scheduled: 87); “Zone by zone”: same code | 23 |
| 47 | upgrade a node (Proxmox VE 8 → 9, node maintenance › “Upgrade to 9”), one node at a time, with “Confirm” mandatory before. Repositories and dist-upgrade go through the SSH key. Third-party repositories are given back if you accept. Reading pve8to9 has no number | 23 |
| 71 · 73 | add · remove a node | 23 |
| 52 | prepare a new node through the SSH key (“Add a node”): clock and NTP, repositories, DNS, card names, accounts, Prometheus exporter, and their removals | 23 |
| 52 | repositories, NTP or DNS of a node in place set through the SSH key (node sheet, “Set up the host”): same gesture, same code; failures included | 23 |
| 52 | cluster repositories set from Health (“Switch to the no-subscription repository”): one job, one node at a time, `apt update` read back. The job stops at the first failed node and rolls back | 23 |
| 56 | a new node's network (bond, VLAN, jumbo): applied with automatic rollback, kept or rolled back, under the same code | 23 |
| 57 | align the names of the nodes' network (Health, "Align names"): one job, one node at a time; bridge recreated under the majority name, VM NICs reconnected, applied and read again; failure, revert and refusal included | 23 |
| 59 | pin physical card names then restart (“Align names”): one job, one node at a time, with its maintenance (drain, restart, bring back), then the name read again. The MCP tool `pin_network_cards` keeps this code, with its own arming request, which names the node and the cards | 23 |
| 93 | iperf3 throughput between a new node and the model node | 23 |
| 21 | HA test of a new node: a VM migrated to it, then back (job; the migrations keep their VM code) | 23 |
| 52 | root's 2FA: TOTP set or removed, backup codes created (“Add a node”; Health “Set up root 2FA”; never the secret nor the codes) | 22 |
| 75 | edit (console link) | 23 |
| 92 | shell (opening, then closing under the same number) | 23 |
| 90 | “Run” a read command suggested by the AI on the node (Explain: ceph -s, qm config…); terminal ready (command typed without Enter): under the shell's code (`2392`) or the console's (`1191`), the conversation in the detail | 23 |
| 31 · 32 | back up the node's configuration to the PBS (at night or on demand) · restore (copy placed alongside) | 23 |
| 30 | "Back up the host" step of a maintenance: failed copy skipped with "Continue without backup" (the person's choice); the copy itself keeps 31 | 23 |
| 99 | stop a task (task of a node, of a PBS) | 23, 31 |
| 75 | datacenter entry URL replaced or removed, fallback URL made the entry (Health): same "edit" gesture | 21 |
| 56 | TLS fingerprint accepted after a change (Health): old and new in the detail, security confirmation; “Accept the new fingerprint” (Certificates): same code, arming, fingerprint read again at the click, failure audited | 21, 31 |
| 75 | TLS fingerprint re-pinned after importing a certificate set by {app} on the pinned node (Certificates): same "edit" gesture, old and new in the detail; failure audited | 21, 31 |
| 53 · 54 · 55 · 56 | cluster: corosync link added (second link, or a node's missing link; rollback in the detail) · corosync restarted on a node · QDevice set up (third-party host chosen each time) · QDevice restarted | 22 |
| 58 · 59 | corosync link changed (addresses, priority), one node at a time, the quorum read again after each, with automatic rollback · removed, never link 0 nor the last reachable one. The cluster name is typed and the gesture armed. A failure and its rollback are in the detail | 22 |
| 61 | datacenter PCI or USB mapping created (Datacenter › Mappings): token right `Mapping.Modify` required, arming, failure included | 22 |
| 24 · 25 | HA disarmed before the full shutdown (PVE 9.1, `disarm-ha` in “freeze”, only if quorum is not at risk) · re-armed on bringing back up or when the shutdown is forgotten (`arm-ha`); failure included | 22 |
| 55 | QDevice added from Health (“Add a QDevice”): qnetd is installed on a PBS joined by the key. The nodes' root keys are authorised for the time of `pvecm qdevice setup`, then removed. One job, with rollback on failure | 22 |
| 78 | Proxmox account disabled (Health: inactive or expired account, `enable=0`); root 2FA: 52 | 22 |
| 57 | 2FA enforced on a Proxmox realm (Health "Enforce 2FA on the realm", `tfa=type=oath`, admin infra, realm name retyped); refusal audited | 22 |
| 15 | cold reboot through the IPMI (power cycle, Health "Restart through the IPMI", a node frozen with no running VM visible; refusals included; page › IPMI › "Force restart", node name typed); power on: 11 | 23 |
| 54 | IPMI fingerprint accepted (IPMI: new fingerprint seen, old and new in the detail) | 23 |
| 55 | ACME enabled on a node (account and domain) | 23 |
| 80 | gesture of a Health item asked by an MCP tool (`fix_health_point`, arming: the item, the target and the gesture named; the applied gesture keeps its own code) | 23 |
| 86 | certificate of a node or a PBS imported · certificate renewed by ACME: same "certificate" gesture; PBS under 3186 | 23, 31 |
| 50 | MTU aligned (bridge and bridge ports, Health "Align the MTU"): applied with automatic rollback, kept or reverted | 23 |
| 60 | system disk cleaned (journal, apt cache, old kernels, Health "Free the system disk"; space gained in the detail); "Purge old kernels" (Health, maintenance before the update, SSH key `kernel-purge`): same code | 23 |
| 64 | a node's ZFS ARC maximum set (Health “Reduce the ZFS ARC”), applied right away and kept in `/etc/modprobe.d/zfs.conf` (initramfs rebuilt if the root is on ZFS). Armed, with the old and new maximum in the detail | 23 |
| 69 | ZFS disk replaced (offline, LED, replaced, resilver followed; Health "Replace the disk"); long SMART test: 95; time zones aligned: 52 | 23 |
| 95 | long SMART test of a disk outside an OSD (Health "Run a long test", SSH key `smart-test`, armed, never on its own; result read at the next check) | 23 |
| 61 | Proxmox node service restarted (Health "Restart the service", `POST nodes/{n}/services/{s}/restart`) | 23 |
| 62 · 63 | node network (Network tab): bridge, bond or VLAN created, changed or removed as pending · applied with automatic return (SSH key `net-guard`), kept, reverted, or pending cancelled; arming, failure included | 23 |

### Storage, backup and network {#stockage-sauvegarde-et-reseau}

Here you will find the PBS, Ceph, the storages and the ISOs, then the SDN, the firewall and the network devices.

| Code | Function | Objects |
|---|---|---|
| 34 · 35 · 36 | verify · prune · garbage collect | 31 |
| 12 · 13 | shut down · reboot the PBS server (PBS page, scheduler) | 31 |
| 81 | update the PBS server packages with the SSH key (one job) | 31 |
| 93 | test the connection of a saved PBS (scheduler) | 31 |
| 32 | test the restore of a group's latest backup (PBS › Content), armed. One job restores a temporary VM with a marked name, network cards unplugged, starts it, awaits the agent, then stops and deletes it, even on failure. Each of these gestures keeps its code | 31 |
| 97 | grouped job on ticked backup groups (content; scheduler: verify the chosen groups) | 31 |
| 37 · 38 · 39 | delete a backup · delete a group · protect | 31 |
| 51 · 52 | notes · owner | 31 |
| 51 · 52 · 53 | flags (Ceph maintenance; set or remove a single flag, Flags tab) · PG · sites | 32 |
| 54 | pool autoscaler (Pools tab, "On / Warn only / Off" selector); pool size quota ("Quota", 0 removes it; SSH key) | 32 |
| 55 | check a PG or a pool (deep scrub, "Check" button; SSH key): refused when `noscrub` or `nodeep-scrub` is set | 32 |
| 56 | repair a damaged PG (`ceph pg repair`, "Repair" button in the Placement groups tab; SSH key) | 32 |
| 57 | create a pool (Pools tab, "New pool"): name, usage (RBD, CephFS, RGW), copies, Proxmox storage added; advanced settings folded (minimum, autoscaler, CRUSH rule, PGs, target size); a job, through the API | 32 |
| 58 | create a metadata server (MDS) for a CephFS ("New CephFS"): one per chosen node, before the CephFS; through the API | 32 |
| 75 · 73 · 74 | edit a pool (pencil): replicas, minimum, target ratio, autoscaler · destroy a pool · destroy a CephFS and its pools (bin, name retyped). Deletion is only allowed for the time of the gesture, even if it fails. It is refused while a VM has a disk on it or a storage declares the CephFS | 32 |
| 76 · 77 · 78 | CRUSH rules (CRUSH rules tab): create a replicated rule (root, one copy per level, disk class) · edit a simple replicated rule, made again then renamed, the pools moved one by one · delete a rule no pool uses. The default rule is never touched | 32 |
| 59 | create a CephFS (Pools tab, "New CephFS"): pools "name_data" and "name_metadata", Proxmox storage added; a second CephFS is allowed; a job (missing MDS, wait, CephFS), through the API | 32 |
| 61 · 71 | OSD: add, remove, recreate, restart, “Unblock and restart” a stopped OSD, “Restart the monitor” out of quorum · configure Ceph, or repair its consistency (ceph.conf, monitor recreated, manager restarted) | 32 |
| 61 | stop or start an OSD (icons of the Ceph page): same code as restart, no new one | 32 |
| 61 | take an OSD out or put it back in (`ceph osd out` / `in`, icons of the Ceph page): refused if a pool would fall under its `min_size`; same code, no new one | 32 |
| 93 | make room (Health "Clean", Tools › Ceph, a node's Ceph menu): RBD trash emptied, `upmap` rebalance, a monitor store compacted, old logs, through the SSH key (`ceph-trash-purge`, `ceph-balancer-upmap`, `ceph-mon-compact`, `sys-clean`); one job, one step per gesture | 32 |
| 91 | clean up Ceph alerts (Ceph page): recent daemon crashes (ceph crash ls-new) listed first, then archived through the SSH key; an alert still active is never hidden | 32 |
| 92 | clear past Ceph events (Ceph page): transient alerts (slow disk, slow network, spurious reads) muted non-sticky through the SSH key; crashes keep `3291`; a data alert is never muted | 32 |
| 81 | align Ceph versions (Ceph page, "Mixed Ceph versions" banner): the lagging node's Ceph packages by the SSH key, then monitor, manager and OSDs restarted one by one; one job | 32 |
| 13 | restart the Ceph daemons of a node, one by one (Tools › Ceph). Ceph gives its agreement before each stop, and an active MDS first hands over to a standby. This MDS handover keeps the same code before a node restarts in maintenance | 32 |
| 71 | add a storage (including the fleecing folder created with a scheduled backup; reading the nodes' folders: read-only, no number) | 33 |
| 71 | encrypted PBS storage: key generated by Proxmox (shown once) or pasted, optional master key; never the key in the audit | 33 |
| 71 | PBS storage restricted to some nodes opened to a new node, “Cancel” under the same code | 33 |
| 65 · 66 · 67 | upload an ISO · delete an ISO · download a cloud image or an LXC template | 34 |
| 75 | rename an ISO (⋯ menu): `mv` through the maintenance SSH key on the node (once per node for local storage); refused while the ISO is in a drive | 34 |
| 22 · 72 | move · copy ISOs to another storage (checkbox or ⋯ menu): one job, one step per ISO, size and sha256 compared. “Move” only removes the original (`66`) after this check, and first ejects it from a drive (`1164`). An ISO only present on another node is downloaded again from its origin address, under the same code | 34 |
| 65 | download an ISO to another datacenter (⋯ menu): the same “From a URL” window, filled in (source address kept, name, checksum), same gesture and same code on the chosen datacenter | 34 |
| 51 | edit | 41, 42 |
| 51 | SDN: discard the pending changes (“Discard the changes” of the Apply window, `POST /cluster/sdn/rollback`): same code as edit | 41 |
| 71 · 51 | QinQ SDN zone (service VLAN, protocol) and zone nodes (`nodes`), at creation or edit: same codes as create and edit | 41 |
| 51 | a VM's firewall: enable, add, edit, enable or disable a rule, delete a rule | 42 |
| 51 | a new node's firewall copied from the model node (options and rules), “Cancel” under the same code | 42 |
| 52 | firewall profiles applied (Tools › Firewall profiles) to VMs, LXCs, nodes or datacenters: one job per datacenter, one step per target. Only the rules marked `[wilco-profil:key]` are replaced. The gesture is refused if it cuts {app}'s access (8006, 22). Saving a profile also updates its targets | 42 |
| 53 | firewall profile removed from a VM or LXC (VM page › Firewall, “Remove from this VM”): only the rules marked with this profile are deleted, never hand-written rules or another profile's; the stored application is forgotten | 42 |
| 71 · 75 · 73 | firewall profile created (also “Duplicate” and “Restore templates”) · edited · deleted: nothing to Proxmox, datacenter `0`; rules already set stay on deletion | 42 |
| 51 | node firewall (node's Firewall tab): options, rules and {app} access rules. The gesture is refused if it cuts {app}'s access (8006, 22), even with the firewall off. Reading the log has no number | 42 |
| 51 | VM firewall options ("Firewall options" card): policies, MAC and IP filters, log; log read only, no number: same code as modify | 42 |
| 51 | datacenter security group: create, comment, delete (refused while a rule cites it), add, modify, delete a group rule; refused if {app}'s access would be cut: same code as modify | 42 |
| 51 | firewall automatic return for a datacenter, a node, a group or profiles: timer set before the change (`fw-guard`), then change kept (`fw-keep`) or previous firewall put back (`fw-revert`). A group is read-only, and refused, if a node's firewall is unreadable | 42 |
| 51 | VNet firewall (SDN, PVE 8.3+): options (on, forward policy and log), forward rules: same code as modify | 42 |
| 51 | VNet addresses (IPAM): reserve an address (first free suggested), release an address reserved by hand: same code as modify | 41 |
| 71 · 51 | SDN zone: IPAM, DNS server, reverse DNS and DNS zone, at creation or modification: same codes as create and modify | 41 |
| 71 · 75 · 73 | add · edit · remove (Network report: device, tunnel, VLAN) | 44 |
| 51 · 52 · 53 | reverse proxy site added · changed · removed from {app} (Reverse proxy page, MCP tools): armed on production, preview first; refused by the proxy (router in error, `haproxy -c`, reload), the previous file is put back under the same code | 44 |
| 54 | reverse proxy write account installed through the guest agent (“Install the write account”), when the proxy server is a VM of a managed datacenter. The account is created if missing, {app}'s key replaces the old one and an SSH test follows. Armed on the VM's datacenter. The command is also logged as the free command | 44 |
| 55 · 56 · 57 | “Connect” a reverse proxy through the guest agent read-only · read and write · remove write access. The proxy server must be a VM of a managed datacenter. On HAProxy, reading creates an account limited to the file; Traefik is read through its API. Writing adds the account of 54. Removing it takes away {app}'s rights and key, and keeps the account. Armed on the VM's datacenter. The command is also logged as the free command | 44 |
| 11 | power on the PBS server through its IPMI (Health "Power on the PBS") | 31 |
| 54 | PBS service restarted (`proxmox-backup-proxy`, Health "Restart the service", SSH key verb) | 31 |
| 55 | PBS management card declared (Health "Power on"): type, address, account; password in the vault, never in the audit | 31 |
| 34 · 35 · 89 | PBS job rerun from Health: verify · prune · sync | 31 |
| 33 | PBS job (Jobs tab): sync, prune or verify created, edited or deleted; “remove vanished” ticked: job name retyped; armed; “Run” keeps 34 · 35 · 89 | 31 |
| 56 | PBS remote added (fingerprint read by {app}) or removed (refused while a sync job uses it); never the secret in the audit | 31 |
| 57 | namespace created in a datastore (Datastores tab) | 31 |
| 58 | datastore created (Datastores tab), in an existing folder or on a free disk formatted as ext4 or xfs. The disk is refused if PBS does not call it “unused”, or if it holds a partition or a datastore. Its name is retyped. One job, with a scheduled garbage collection afterwards | 31 |
| 59 | sync between two PBS known to {app} (Jobs tab, “Sync to / from another PBS”), armed and audited on both. The source gets the account `wilco-sync@pbs`, its own token for the target and the `DatastoreReader` role on the datastore read. The target gets the remote `wilco-<source>` and the sync job. The secret is never in the audit | 31 |
| 75 · 62 | storage edited (PBS fingerprint updated, re-enabled, nodes, Health) · LVM-thin pool metadata enlarged | 33 |
| 75 | storage: snippets allowed from « Prepare a ready-to-use template »: « snippets » content added (directory, NFS, CephFS), snippets storage setting filled if it was empty | 33 |
| 75 · 77 · 78 · 73 | storage from the datacenter's Storage tab: edit (content, nodes, retention) · enable · disable · remove from Proxmox (declaration only, data kept); refused while a VM has a disk or an ISO on it; Health's "re-enabled" keeps 75 | 33 |
| 71 | add an SMB, directory or iSCSI storage | 33 |
| 71 | add an existing CephFS, RBD, LVM, LVM-thin or ZFS storage (declared only); reading the node's CephFS, pools and volumes: read, no number | 33 |
| 35 | prune a storage by its retention rule (row menu of the Storage tab): Proxmox preview, name retyped, one job (one step per node of a local storage) | 33 |
| 51 | folder of a "Directory" storage created on a chosen node (`dir-create` of the SSH key); an existing folder is kept, never deleted | 33 |
| 34 · 36 · 37 | ZFS (Health): scrub started · errors cleared (`zpool clear`) · content deleted from a storage (backup, never a VM's last one; ticked by hand) | 33 |
| 39 | note and protection of a NAS backup (VM page, ⋯ menu of the row): set or removed together, armed, audited | 33 |
| 51 · 52 · 53 · 91 | Ceph gestures started from Health, under the same codes as the Ceph page. OSD: 61. Monitor and manager restarted: 71. PGs: 52. 2-site rule: 53. Pool application: 51. Crashes: 91 | 32 |

### Clients and lab {#clients-et-labo}

These codes concern the clients, their catalog, the partners and the lab environments.

| Code | Function | Objects |
|---|---|---|
| 71 · 76 · 75 · 77 · 78 · 73 | create · import · edit · enable · disable · delete | 51 |
| 51 · 52 · 53 · 54 | operation requested (sequence: its VMs under this number) · launch · end of run (launch number) · stop the run | 51 |
| 88 · 89 · 93 | deploy · synchronise Semaphore · check | 51 |
| 55 | arrange the machines (environment Production, Test or Staging, role): classification in {app} only, no arming nor Proxmox write, one line per save | 51 |
| 66 · 67 · 68 | client portal account, in the client directory: created, reused, replaced or role changed · removed, and deleted if in no other group (the group is recreated) · `client-<name>` group created, renamed or deleted by the groups pass. Armed, address and group in the detail | 51 |
| 71 · 75 · 73 | create · edit (name, datacenter and pool of its own servers) · delete (only with no attached client nor linked directory group, name typed again) | 55 |
| 51 · 52 | attach clients (a client at another partner is removed from it, said in the detail) · remove a client; no arming | 55 |
| 58 · 59 | retry the deployment · abandon it | 51 |
| 79 | take over a detected client: its page created from the VLANs of its zones, its pool and its OpenTofu state as read, nothing written to Proxmox or Terrakube; datacenter armed, refusals included | 51 |
| 56 · 57 | deploy a client's network with OpenTofu: one job, plan launched by Semaphore or Terrakube, reviewed, then applied. The datacenter is armed, and the code `code-NN` (code and client number) retyped · plan refused if it destroys, replaces or is unreadable: nothing is applied | 51 |
| 60 · 61 · 62 · 63 | application packages: add (SHA-256 checksum compared, manifest read; Admin infra) · check the checksum again, on demand or before each install (different: package withdrawn) · install a package by Ansible (Semaphore) on a machine of a composed environment · environment probes created and sheet activated | 51 |
| 74 | delete the page of a client never deployed: no VM in its pool, no deployment nor probe; name typed again, datacenter armed; distinct from 73 (destroy the environment) | 51 |
| 52 · 73 · 88 | job that follows a client's Semaphore task: the code of its launch, i.e. run (`5152`), destroy (`5173`) or deploy (`5188`) | 51 |
| 91 | a VM's console from a client's page (Support), without arming, under the VM console's code (`1191`), the client in the detail. Restarting or starting from the VM's card writes the client page's code (51) and the VM's | VM |
| 71 · 75 | create · edit | 52 |
| 52 | change channel (page, Version square): the update started towards the latest version of another channel, launch number; channel chips and filter: read-only, no number | 51 |
| 71 · 73 | create · delete the environment (its job and its “environment” entry have the same number); the version chosen at creation is noted under the same number | 53 |
| 41 · 42 · 43 | snapshot: take (clean state included) · roll back (back to the clean state, rollback at night) · delete | 53 |
| 12 · 51 · 52 · 53 · 91 | shut down (expiry) · configure · credentials · extend · remote desktop | 53 |
| 54 | “Not tonight”: skips tonight's shutdown, it resumes the next day | 53 |
| 75 | edit the environment note (why, ticket) | 53 |
| 51 | access to the template | 54 |
| — | Reports › Vulnerabilities › "Mutes": list of active mutes, read-only, no number; "Unmute" keeps the 52 | 98 |
| — | Settings › Notifications › "In progress": events the engine sees and the reason for each, read-only, no number | 94 |
| — | Reports › Load and optimization › "Add VMs": local simulation on the report already read, read-only, no number | 94 |
| — | Client page › ⋯ menu › Status report: read-only, no number (copy or print of the checks already read, nothing is written) | 51 |

### {app} {#wilco}

These codes concern {app} itself: accounts, rights, settings, integrations, Health, VM services, vulnerabilities and probes.

| Code | Function | Objects |
|---|---|---|
| 71 · 75 · 73 | create · edit · delete | 91, 92, 93 |
| 51 · 52 · 53 · 54 | password set · reset · changed · my account | 91 |
| 52 | an admin's password reset: mailed to their verified address, otherwise requested · confirmed by another admin (54 · 55, like an admin removal), never the password | 91 |
| 55 · 56 · 57 · 58 | key created · revoked · view as · end of view as | 91 |
| 60 | API/MCP key rights changed, by the person or by an administrator, or its object groups (My account and Rights › API/MCP keys). Before and after are in the detail. An administrator can only tighten the object groups | 91 |
| 61 · 62 · 63 · 64 | API/MCP key mandate (My account › API/MCP keys): signed with a passkey (without a signature nothing is given, and the refusal is logged) · withdrawn · used without asking for approval again, under the operation number when there is one · fallen, written by the system (key revoked or narrowed, rights or arming lost, group deleted) | 91 |
| 59 | local sign-in (successful, refused, blocked; with the IP) | 91 |
| 59 | sign-in through an OpenID provider or through the directory: same “sign-in” action, the method in the details | 91 |
| 93 | test an account: what a person would get before their first sign-in | 91 |
| — | VNC console: “Capture” of the screen as a PNG: downloaded by the browser, nothing sent or changed, no number | 91 |
| — | alerts “Docker container failing” (unhealthy, restart loop) and “Docker host unreadable”: notification, no number | 91 |
| 71 · 52 · 73 | emergency account (break glass, Settings › Security): create · new strong password · delete (never the password); its sign-in: 59 | 91 |
| 54 · 75 | notification choices: bell, mail, Teams and webhook per family, by the person (My account, 91) · defaults of a profile (Permissions, 93); before and after in the detail; “Back to my profile's values”: same numbers | 91, 93 |
| 54 | personal destination (My account): Teams linked, webhook saved or removed (format and host in the detail, never the address) | 91 |
| 93 | test of a personal destination (My account › My destinations › Test, Teams or webhook; the result in the detail, never the address) | 95 |
| 77 | email address verified by a code (My account): code sent, code refused, address verified, under the same code (never the code) | 91 |
| — | sign-in with an emergency account: notification to the admins, in the notification log, no number | 91 |
| 71 · 52 · 53 | link a group from a provider or the directory: group created, right granted, right removed | 92 |
| — | linked group: “What it changes” preview before a role or a scope is changed: read-only, no number; saving: 52 · 53 | 92 |
| 52 · 53 | group of the client directory linked to a client or a partner with a portal role (Permissions › Linked groups), linked or changed · removed. The group, role and scope are in the detail. The old setting “securite.portail.annuaire.acces” is imported only once, under 52. The name lookup is read-only, no number | 92 |
| 51 · 52 · 53 | members · right granted · right removed | 92 |
| 54 · 55 · 56 · 57 | removal of an admin role: requested · confirmed by another admin (the removal itself: 53) · refused · expired | 92 |
| 54 · 55 · 56 · 57 | admin given (role, group, directory group, extended role, account reactivated or created): same numbers as the removal; the action itself keeps its own | 92 |
| 58 | new administrator: a person has just received an admin role (role, group, linked group, Entra group re-read, sign-in, extended role). The role, scope and who granted it are in the detail. The admins are told by the “New administrator” notification and the bell | 92 |
| 87 · 88 · 89 · 90 | access request: a person who came through OpenID or the directory arrives through a linked group that would make them admin, and this group is held back · accepted by another admin (the group is given, then 58) · refused or cancelled · expired. The group and role are in the detail | 92 |
| 79 | refresh a linked Entra group: members re-read right away in Graph; arrived, left, held back (access request) and never came in the details; member changes: 51 | 92 |
| 56 | an admin gesture request cancelled by whoever made it, or refused automatically when its account or group is deleted: under the refusal number | 92 |
| 81 · 82 · 83 | object group (Rights › Objects): created · edited (objects before and after, people and keys affected in the detail) · deleted. A deletion also writes an 82 for each parent group, under the same number. A refusal keeps the gesture's code | 92 |
| 84 | scope changed by Proxmox: a VM changes pool, who sees it more or less; written by the system | 92 |
| 51 · 52 · 53 | setting · lab settings · default dashboard | 94 |
| 75 | application address changed (Settings › Security, armed): before → after, and the redirect URIs to update if the host changes; refusal without arming audited | 94 |
| 94 | wall screen: created, saved (pages, columns and block settings included), renamed, duplicated, deleted (Reports › Wall screens) | 94 |
| 32 · 37 · 36 · 35 | bin (Administration › Bin): object restored, under another name if its own is taken (what was lost is in the detail) · erased for good · bin emptied · purge of items older than “Bin: duration”. Putting an object in the bin keeps the code of its deletion | 94 |
| 71 · 73 | display link of a wall screen (“Share”): created (name, start of the token, end of validity; never the token) · revoked | 94 |
| 71 · 52 · 51 | first launch (empty database): first account created, Admin infra role given, name, links and settings saved as a setting (never the code or the password) | 91, 92, 94 |
| 71 · 52 · 51 | first installation (wizard): local fallback account created, Admin infra role given, then brand, theme, sign-in, address, HTTPS and connectors saved as settings. The issued code and wrong attempts are audited, never the code, the password nor a secret | 91, 92, 94 |
| 51 | brand logo (Settings › Brand): uploaded or removed, saved as a setting | 94 |
| 54 · 93 | sign-in method (OpenID provider, directory: add, edit, remove; never the secret) · test it | 94 |
| 55 | audit log exported to CSV: filters, number of lines, cap reached | 94 |
| 58 | audit chain resumed: lines written without a hash after a rollback to a version without chained audit, covered by a mark written by the log (first and last line numbers) | 94 |
| 59 | audit chain resume requested by an admin (`POST api/audit/chaine/reprise`): only this request allows mark 58, written with it; nothing to cover: the request drops | 94 |
| 31 · 50 | vault rescue code ({app} status): created, with an encrypted copy of the secrets and of the audit key (the previous code no longer opens anything) · vault restored with this code. Reserved to the infra admin, with arming. Refusals are audited, never the code | 94 |
| 56 · 57 | configuration exported · imported (Administration › Export / Import): parts, mode, secrets excluded or encrypted (never the export password) | 94 |
| — | new person without rights: notification in the notification log, no number | 91 |
| 51 · 52 · 93 | edit · nodes' SSH key · test (test of an outgoing webhook included) | 95 |
| 71 · 75 · 73 | add · edit · remove an outgoing webhook; its sends in the notification log, no number | 95 |
| 51 · 52 | ignore · re-enable | 96 |
| 79 | run the detection: reading of all VMs started by hand (Reports › Services › Reading); “Detect” on a single VM is read-only, no number | 97 |
| 79 | run the vulnerability scan of a datacenter (planner): its VMs read again, then the databases; success and failure | 98 |
| 97 | send the report by mail right away (planner): to the report recipients; success and failure | 94 |
| 51 · 52 | mute a vulnerability or a package without a published fix (reason, review date) · reactivate it; once the fix is out and the review is past: it comes back by itself, no number | 98 |
| — | email for a backup run (notification log, no number); its template, suggested by the AI or not, is saved as a setting (51) | 94 |
| — | rules of Settings › Notifications: saved as a setting (51); “As soon as it happens” sends in the notification log, no number | 94 |
| — | report email: layout and keywords saved as a setting (51); scheduled send and test in the notification log, no number | 94 |
| — | Settings › Cloud-init: offered images: ticked, number given by default; saved as a setting (51); “Latest image” column: read-only, no number | 94 |
| — | major versions of the version channels (Settings › Clients): saved as a setting (51) | 94 |
| — | list of the version channels (Settings › Clients): add, rename, colour, major version, order, remove; saved as a setting (51) | 94 |
| — | Reports › Backups: read-only, no number; its threshold “no backup for more than”, set in place, is saved as a setting (51) | 94 |
| — | Reports › Vulnerabilities and Installed, VM page › Software: read-only, no number. “Retry” and “Scan all VMs and LXCs” read again without changing anything. Their settings are saved as a setting (51), the SSH key's script like the others (83) | 94 |
| — | Reports › Availability: read-only, no number; its settings are saved like a setting (51) | 94 |
| — | Reports › Load and optimisation: read-only, no number (reads the RRD of nodes and VMs, Ceph and KSM; nothing is changed); its threshold “RRD RAM above allocated” is saved as a setting (51) | 94 |
| 71 · 75 · 73 | Gatus connector added · edited · removed; never the secret | 95 |
| 71 · 75 · 93 | portal client directory (Entra External ID): steps done or resumed, their status in the detail · application secret rotated · operator sign-in by device code. Armed, never the secret nor a token in the detail | 95 |
| 71 · 93 | team connection to Entra ID (Integrations › Identities): “{app}” app created or resumed, each step's status in the detail · operator sign-in by device code. Armed, never the secret nor a token in the detail | 95 |
| 53 | Gatus `wilco.yaml` written: generated probes, file and fingerprint in the detail | 95 |
| 71 · 75 · 73 · 76 | Gatus probe added · edited · removed · imported from Uptime Kuma; probes migrated together: one job, one number | 99 |
| 77 · 78 | Gatus probe paused · resumed | 99 |
| 76 · 86 | {app} certificate imported · regenerated (Settings › Security); never the private key | 94 |
| 53 | safe gesture applied on its own (Health): audited report; the applied gesture keeps its own code and number, `auto` in the detail | 96 |
| 71 · 75 · 73 · 77 · 78 | Logs pattern alert added · changed · removed · paused · resumed; its firings: bell, Health and notification log, no number | 96 |
| — | Logs (Infrastructure › Logs): read only, no number (node syslog through the API); a VM is read under the code of "Latest errors" (92), a container under the one of Docker logs (91) | 96 |
