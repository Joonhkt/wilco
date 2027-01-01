# Release notes

## 1.0.0-beta.4

<img src="docs/images/presentation/beta-4/banner.svg" width="100%" alt="wilco 1.0.0-beta.4, the one that checks twice, under the snow of the New Year">

#### 🎉 Happy New Year, everyone!

May your nodes stay green, your backups restore and your nights be quiet.

#### In this release

wilco acts on real servers. For this version I worked mostly on the resilience of its actions: check again right before acting, touch only what you chose, pick up after a cut, and say clearly what was done.

- 😴 **Automatic actions**: approved once, when you save the schedule.
- 🤝 **Adding a server**: you check its fingerprint once, then wilco pins it.
- 🚚 **Migrating a replicated VM**: wilco shows which node already has its copy.
- 🔗 **Production on another site**: linked with one code to compare.
- 🚪 **Sign-in page**: a new look, light and dark.
- 🧰 **VM page and vulnerabilities**: fewer windows, and each flaw leads to its fix.
- ⏪ **Updating wilco**: back up and go back, in one command each.

| Bugs fixed | |
|---|---|
| **Major** | **18** |
| **Medium** | **38** |
| Small | the rest, folded below |

Recommended to everyone.

#### Before you update

The database changes, and an older version refuses to start on it: the backup is your way back. Get the sources of this version, then:

```sh
deploy/backup.sh && deploy/build-images.sh 1.0.0-beta.4 && WILCO_VERSION=1.0.0-beta.4 docker compose up -d
```

What may ask something of you:

- Datacenter or PBS saved with “Do not verify”: it stops answering until you accept its fingerprint, from Health.
- Production schedule that has never started, or did not start last time: paused until you save it again. A notification names it.
- Remote connector: update it before the core.
- Node where a passkey signs the orders: sign “Update the script” once, before creating a container from a Helper-Script.
- Client portal with a remote connector: list the pools in the file of the connector.
- Two datacenters that share a backup storage: a scheduled backup with retention that is already in place keeps running as before. If a VM or container has the same number in both, remove the retention from these schedules, or give each datacenter its own storage or PBS namespace.
- wilco used in French: add `WILCO_LANGUAGE=fr` to the `.env`, otherwise the sign-in page is in English in a new browser.

The [installation guide](docs/en/installation.md#mise-a-jour-de-lapplication) says how to go back.

#### Highlights

##### 😴 Automatic actions: say yes once, then sleep well

Snapshots, updates of your VMs, backups, restarts, maintenance of your nodes: schedule them every day, every week or every month, and wilco runs them on time. On a production datacenter, you arm the schedule when you save it, and all its runs are covered.

- Only a change to the schedule asks again. Renaming it does not.
- A schedule that waits for you says so, in the list of schedules and by the bell.

![A weekly schedule, armed once when it is saved, for all its runs](docs/images/presentation/beta-4/schedule.png)

##### 🤝 Adding a server: no more blind dates

When you add a Proxmox datacenter or a PBS, “Do not verify” is gone from the certificate step. wilco shows the fingerprint of the server, you compare it once and pin it.

- wilco never sends its token to a server whose fingerprint nobody accepted.
- For a server already saved with “Do not verify”, you accept its fingerprint from Health, without typing the token again.

![Adding a datacenter: the fingerprint of the server to compare, then “Pin and test again”](docs/images/presentation/beta-4/fingerprint.png)

##### 🚚 Migrating a replicated VM: wilco knows where its copy is

When a VM is replicated by Proxmox (ZFS), its “Migrate” window now says what each node changes, before anything moves. For example:

> pve-03 already has a copy of its disks, from 02:00: only what changed since is copied.

- The node that has the copy is the one to choose for a running VM, and the window says why the others are refused.
- Its snapshots are kept when it goes to that node.
- After the move, the replication goes the other way.

##### 🔗 Production on another site: one handshake

“Add a production” links wilco to a connector installed on the other site.

- The code that you compare between wilco and the connector has 12 characters instead of 6 digits.
- The window says when the connector is linked.
- The datacenters behind it show their real state, no longer always “Unreachable”.

<img src="docs/images/presentation/beta-4/linked.png" width="566" alt="Adding a production: the window says that it is linked">

##### 🚪 Sign-in page: a new front door

The sign-in page and the pages of the very first launch have a new look, light and dark.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/presentation/beta-4/signin-dark.png">
  <img src="docs/images/presentation/beta-4/signin.png" alt="Sign-in page, with the drawing of the clusters">
</picture>

##### 🧰 VM page and vulnerabilities: straight to the point

Fewer windows, and a vulnerability that leads to its fix.

- **Resources of a VM**: one window for the disks and CDs, one for the network cards, one for the CPU and the RAM. Everything unfolds in it, under its line.
- **New VM without SDN**: on a bridge of the node, with DHCP or a fixed address.
- **Services report**: a badge says “High vulnerability”, and opens the window that updates the software.
- **Proxmox hosts**: update a single package or all of them. If one needs a restart, such as a kernel, wilco recommends the maintenance, which moves the VMs first.

##### ⏪ Updating wilco: with an undo

Back up wilco before the update, and put the previous version back if you need to, in one command each:

```sh
deploy/backup.sh
deploy/restore.sh <folder of the backup>
```

#### Major bugs fixed (18)

They concern what matters most: your data, your VMs and clusters, and who can reach them.

<img src="docs/images/presentation/beta-4/chat.svg" width="600" alt="Restart pve-03. Wilco! Wait, web-01 is running on it again. I only restart an empty node. Good catch, move it first. Done! pve-03 is back, web-01 is safe.">

##### Your data

- **Storage shared by two datacenters**: the backups of the other one are never removed, by a newly saved retention, a pruning or a deleted VM, and its Ceph pool cannot be deleted.
- **Erasing disks (Ceph, PBS) or a PBS backup group**: what is erased is what was shown. Disks are matched by serial number, and a group that changed is left alone.
- **“Back up now” on a VM**: no longer removes its older backups.
- **VM deleted, then its number given to another VM**: a restore that fails, a resumed maintenance or a full shutdown never touches the new one.
- **VMs that the Proxmox token no longer sees**: not taken as deleted.
- **Removing a dead node from its cluster**: refused while it still answers, and a VM with a copy elsewhere is never erased.
- **Lab environments**: a nightly return to the snapshot that runs late no longer erases the work of the day.
- **Docker stacks**: a cut while a file is sent no longer empties the files of the stack.

##### Your VMs and clusters

- **Restart, stop or removal of a node**: only when it is empty, the quorum is safe and no network change waits. After a lost quorum, each node must be back before the next one.
- **VM moved to another datacenter**: the original and its copy never run together, and the original starts again if the move fails.
- **Network and firewall changes**: VMs stay connected and protected while a change is applied.
- **Ceph, three copies**: writes go on while the copies are made.

##### Who can reach them

- **Sign-in with a local account**: its password is never sent to the LDAP directory.
- **Directory or provider turned off**: the sessions of its people end at once. A reused login no longer inherits the old API keys.
- **API keys and AI agents**: a revoked key stops writing at once, an MCP session answers only the key that opened it, and secrets are masked in what they read.
- **Arming a production with a passkey**: this protection is turned off only with an administrator's passkey, and a removed passkey leaves nothing armed.
- **Importing a wilco database**: only its rows are read, the file runs no code.
- **Web link that starts a VM**: wilco always asks first.

#### Medium bugs fixed (38)

Actions that now reach their end, answers that are now right, protections that now cover more.

##### Access

- **Signing in and out**: signing out holds after a restart, password attempts are judged one at a time, and many sign-ins at once no longer take the whole processor.
- **Identity providers (Entra ID, Keycloak, LDAP)**: one that is turned off stays off, the one of the only administrators cannot be turned off, and the test of a Keycloak client is now right.
- **Person or group that leaves**: rights, schedules and approvals given to API keys end at once.
- **Directory or Proxmox that does not answer**: nobody loses their rights, account or tokens by mistake.
- **Request to become an administrator**: opening the link of the mail alone never accepts it.
- **AI agents (MCP)**: the preview of an action is only valid for the key and the list it was made for, and a key only sees the conversations of its own scope.
- **Actions signed with a passkey**: those refused by mistake now go through, and one signature covers one action only.
- **Disarming a production**: also stops a job that waits, has several steps or is resumed.
- **Passwords and tokens (Docker, templates, HAProxy)**: no longer shown in tasks, logs or the process list.
- **Accounts with limited permissions**: no longer see the names, numbers, notes or alerts of others.
- **Audit log**: erased or unwritten lines are reported, and a task stopped by hand is never recorded as successful.

##### Actions

- **Groups, pools, scheduled backups and firewall opened in two windows**: the older window can no longer overwrite the changes of the other.
- **Actions and schedules**: a double click, a late schedule or a resumed job never runs the same thing twice.
- **Scheduled return to a snapshot**: goes to the last snapshot taken before the run, on the VM you chose.
- **Maintenance of a node**: backups, Ceph and VMs are put back as they were, even after a cut, a node is not stopped while packages are being installed, a restart is only confirmed once it has happened, and the plan names the containers that will restart. The snapshots that would block a VM are found by the analysis, which asks what to do before anything starts.
- **Emptying a node before maintenance**: a stopped VM on ZFS leaves with its snapshots, and a running replicated VM goes where its copy is.
- **Shutting down a VM**: it keeps its whole delay before a forced stop, and a paused VM is seen.
- **Migrating a VM to another node**: what Proxmox would refuse is said first, and snapshots are kept until every check has passed.
- **Moving a VM to another datacenter**: one move at a time for each VM, refused if its IP address is taken there, and never copied twice when resumed.
- **Restoring a VM or its files**: the VM stopped for it starts again if it is refused, previous copies of files are kept, and restoring over a VM names the snapshots deleted with it.
- **Changing the disks or settings of a VM**: refused if the VM changed since you opened it, a size typed with decimals (1.5) is read as typed, and shared cloud-init files are kept.

##### Infrastructure

- **Firmware, IPMI and removal of a node**: wilco checks the node and the quorum again right before acting.
- **wilco script on the nodes**: never replaced by an older one.
- **Node network and SDN**: the automatic rollback stays in place if an answer is lost, and nothing is removed under a connected VM.
- **Firewall**: a change that would cut access to the VM that runs wilco is refused, and a rollback reaches every node that answers.
- **Backups and PBS**: only backups proven yours can be touched, and the tasks of two servers no longer mix.
- **Deleting a CephFS or an ISO**: every pool that goes with it is named, and an ISO in use is kept.
- **Connector of a remote site**: reconnects by itself, shows the real state of its datacenters, and closes everything once removed.
- **Health page**: shows what a cut operation left behind, names what it could not read, and no longer says a datacenter is unreachable once it is back, even after a short outage.
- **Traefik and HAProxy**: a site saved halfway, or that the proxy does not load, is put back as it was.

##### Tools

- **VM consoles and terminals**: closed for good as soon as you leave the page.
- **Docker stacks**: deleting removes exactly what you confirmed, and a file edited in wilco keeps its owner.
- **App templates installed on a VM**: a cancelled installation is no longer shown as a success.
- **Lab environments that expire**: the deletion delay starts when the owner has been told, and no VM is forgotten.
- **Database import and rescue copy of the secrets**: the import is applied completely or not at all, and the copy keeps every secret.
- **Notification mails**: one refused address no longer blocks the others.
- **Every page**: a late answer never shows under another object, and nothing is loaded from outside wilco.
- **Clients and their portal (optional, off by default)**: rights and VMs are checked again before each action.

<details>
<summary>What else changes (131)</summary>

**Everywhere**

- Sign-in and first launch: new layout, light and dark, with the clusters drawing.
- Back button: it follows the theme's corners, so it is square in the wilco theme.

**Installation**

- Installation: one file to download, with ready-made images. One more for the demo. Nothing to build.
- New installation: in English, or in French with `WILCO_LANGUAGE=fr`. An installed wilco keeps its language once signed in.
- Container logs: bounded (5 files of 10 MB each), adjustable.
- Database container: at most 1 GB of memory, adjustable.
- End of the first-launch wizard: opens the Dashboard at once, instead of a “Session expired”.
- wilco opened by another address than the one in Settings, such as its IP: pages stay live.
- Older version on a newer database: refused if it would lose a protection.
- Second wilco on the same database: refused while the first one runs.
- First start of several databases on a new PostgreSQL server: no longer refused.
- Backup and way back: two commands, `deploy/backup.sh` and `restore.sh`.
- Database image: PostgreSQL 18.7 instead of 18.6. On a server without Internet access, load `postgres:18.7-alpine3.25` first.
- Libraries: at their versions of December 2026.

**API tokens and AI agents**

- Production armed by passkey: a request is approved with it, never a code.
- Request whose VM changed since: can no longer be approved.
- One approval: one action, with the exact content shown, once.
- Actions that give root: never covered by a mandate.
- Production: a change kept in wilco alone, such as removing a datacenter, also needs a person's approval when a token asks for it.
- Approval not used yet: ended when wilco restarts.
- Your account, email and password: no longer changed by a token.
- Firewall rules by position: the list version is now required.

**Permissions**

- Password of a VM, account and keys of its cloud-init: need “VM command”.
- Docker: another stacks folder needs “VM command”.
- VM or pool deleted: its rights are suspended, the next one of the same number or name no longer inherits them.

**Arming**

- Several VMs signed with a passkey: each one is signed.
- Docker with a passkey: each action asks for its own signature.
- Passkey on: lab, client, PBS and settings windows can be signed.
- Lab: its arming opens the lab only, not the other VMs.
- Datacenter leaving production: asks for its own signature.

**Audit**

- Audit log that cannot be written: changes are refused until it can.

**Settings**

- Cut accepted during a package update: adjustable, 15 min by default.
- Imported schedules: arrive switched off, to turn on one by one.
- Imported Docker host: its fingerprint is checked before any action.
- Secret export: asks for the full Infra admin rights.
- Secret export and import: arm the backup servers too.
- Webhook: a new address asks for its secret again.

**Tasks and schedules**

- Schedule: approved once, when it is saved, then it runs on its own.
- Changed schedule: approved again, except for its name alone.
- Disarming: no longer stops the schedules already approved.
- Older production schedule that has never started, or did not start last time: paused until it is saved again.
- Schedule that waits: said in the list, in the audit and by the bell.
- Schedule that waits, once saved with an approval: runs again at its next time.
- Schedule paused by hand: stays paused when it is saved.
- Server that went into production: its schedules wait to be saved.
- Step resumed after an answer: shows what it does, no longer the instruction already followed.

**Datacenters**

- New address: refused if it leads to another cluster.
- New address: the tokens of its people are erased.
- Proxmox used by another wilco: said, then confirmed before it is added.
- A certificate that nothing recognises is always refused.
- "Do not verify" is gone, for datacenters and PBS servers.
- At the update, those saved that way stop answering.
- Open them from Health, compare the fingerprint, pin it.
- The secret of the token is not asked again.
- New datacenter or PBS: wilco does nothing by itself at first.
- "Allow the automatic tasks" on its card starts them, once for each.
- Those that you already have go on as before.

**Remote connector**

- Client portal actions: only the pools listed in its own file.
- Code to compare: 12 characters instead of 6 digits.
- Number of a new connector: ends with a mark of its own key.
- Docker image: answers to `wilco-connecteur`, like the container.
- Node never seen by the connector: read first, changed afterwards.
- Node known only by another connector: read only until its key is confirmed.
- Maintenance SSH key: that of the connector is enough, none in the core.
- Node that does not answer the connector: said so, nothing was started.
- Node with another SSH key: the refusal says which key was seen.

**Health**

- Ceph usable space: counts the copies of the pools, instead of showing more room than there is.
- Audit of a scheduled backup: its own name, as on its page, not its comment.
- Datacenter that stops answering during its checks: reported as unreachable, with the points already known kept.
- Migration of a container, relocation of a VM: raw output of Proxmox is no longer shown as their progress.
- Node back from a restart: no longer said “not stopped yet” during its first seconds.
- Service still starting after a node restart no longer stays “failed” until the next day.
- Test of a maintenance: a datacenter that is not armed is only information, arming is asked at launch.
- Production armed with a code: administrators are invited to use a passkey.

**Nodes**

- Removal of a silent node: asks you to confirm that it is off.
- Management card: its removal asks for arming.
- New SSH fingerprint: to check once in Integrations before any change.
- New node: its SSH fingerprint is checked before the password is sent.
- Container with a snapshot its storage cannot send: said before the maintenance or the migration, and never stopped for nothing.
- Maintenance, snapshots that block a move: the analysis asks what to do for each VM or container, delete them or shut it down.
- Network change: refused while VMs under HA run on the node, evacuate it first.
- Maintenance plan: says at first sight when it removes the Ceph noout left by an unfinished maintenance.

**VM page**

- Cloud-init: a small card, in the same row as the QEMU agent and the start with the node.
- Restore: always a job, with its number and its steps.
- Restore over a VM that fails halfway: says that the VM is erased, and which backup to restore again.
- Disk growth through the API: its starting size is now required.
- Migration window: says what the replication changes for each node, before leaving.

**Relocation**

- “Delete the original” and “Return”, at the end of a relocation: confirmed first, with the place of the copy.
- Relocation cut by a restart of wilco: the original no longer starts while its copy runs.
- Relocation cut by a node going down: the unfinished copy is named as such, and the only whole VM cannot be deleted first.
- Relocation cut: the instructions lead back to the waiting operation, never to a second move.
- Relocation cut, and an arrival that no longer answers: the original cannot be deleted until it does.
- Relocation stopped on an error: what it left on arrival can be deleted without closing the operation first.
- VM with disks left out of its backups: refused.
- End of a move: says where the VM is, no longer that it runs when it is stopped.
- End of a live relocation: no false error when the copy already runs.
- Inventory, VM page beside the list: its “…” menu is no longer cut by the page header.
- Relocate: a VM or a container with snapshots is refused before the start, with the reason.
- Relocate: the window says that a running container is stopped during its copy.
- Relocate: a VM that has just started is seen as running, not as stopped.
- Relocate: the page of the original kept after a move leads to “Delete or bring back”.
- Relocate: a new move is refused before the start when the copy of an earlier one is still at the destination.
- Relocate: the button waits for the plan of the destination and node just chosen, no longer starts with the previous one.
- Relocate: after a return, the deletion names the copy, its number and its datacenter, no longer “the original”.
- Relocate: the page of the copy left after a return says so, and leads to its deletion.
- Relocate: after a cut copy, the unlocked original keeps its start with the node.
- Relocate: after a cut copy, the message says to unlock the original too, and how to delete a locked VM.
- Relocate: a refusal by Proxmox names the disk and its reason, not only “check log”.
- Relocate: a single “Close” button once the relocation has started.
- Original kept: "Return to" is also on the page of the job, with the right time since it stopped.

**Rebalancing**

- Schedule: also asks for the “Tools” permission.
- RAM rebalancing: “Run” waits for the new plan after a node is excluded, no longer sends the previous one.

**App templates**

- Sent file: refused without a checksum.
- Changed source or command: its secrets are typed again.

**Docker**

- Copy of a stack: asks for the “VM command” permission.
- New server: its SSH fingerprint is checked once, before any action.
- Containers of wilco: terminal and commands from their server only.
- Terminal of a container: asks for arming in production, not the logs.
- Stack of wilco: stopped, updated or deleted from its server only.
- Copy a stack: the ports are checked again when the copy starts.

**Client portal**

- Copy restored beside a server: no longer started, nor with its node.

**VMs and containers**

- New VM: possible without SDN, on a bridge of the node, with DHCP or a fixed address.
- New VM: an address that already answers is named in the refusal.
- New VM in series: a first name typed again is followed by the next ones.
- Vulnerabilities: the packages of a host are read again right after its update.
- New container: "Create" waits for a storage with enough room, as for a VM.
- Migration of several at once: says that a container restarts, when there is one.
- "Back up now": says when the storage holds its maximum of backups.
- Then "Back up and prune" erases the oldest ones, once armed.
- Moving through a PBS or converting: refused before the VM is stopped.
- Back up, move disks, restore: a very fast click never prunes, deletes snapshots or stops a VM that its button did not name.

</details>

<details>
<summary>Every fix, line by line</summary>

**Everywhere**

- Scroll bars in Firefox: in the colours of the theme, light and dark.
- Buttons: an inactive one no longer looks active in the light theme.
- Windows: a late answer never shows under another object.
- Windows: a double click no longer runs an action twice.
- Windows: typed secrets are forgotten when they close.
- Windows: an earlier action no longer closes a reopened one.
- Confirmation: only answers the request that asked for it.
- Search: Enter opens the highlighted line.
- Counters and bell: keep the most recent count.
- Messages: in the language of the person who reads them.
- Page error: its technical details no longer show on screen.
- Icons: served by wilco itself, shown without Internet access.
- Pages: load, run and contact nothing outside wilco.
- First launch: the login field starts empty; the proposed “admin” was refused at the end.
- Migration, PBS restore, backup job and SDN: a click made before the window is ready does nothing.
- Small screen: “Delete”, in the ⋯ menu of the ticked VMs, is no longer hidden by the “My tasks” banner.

**Sign-in**

- Sign-out: still holds after a restart of the interface.
- Local account: its password is never sent to the directory.
- Password attempts: judged one at a time for each account.
- Many sign-ins at once: no longer take the whole processor.
- Identity providers: their redirects are no longer followed.
- Keycloak client without a service account: its test no longer says that the secret is refused.
- Provider turned off: stays off when it is edited.
- Disabled source: the sessions of its people end at once.
- Source of the only administrators: can no longer be turned off.
- Directory: its address is checked when it is saved.
- First launch: a wrong installation code is logged as a failure.

**My account**

- Changed email: the previous address is told.
- “Password changed”: only said when it is true.

**Permissions**

- Directory group left: its rights are also removed from schedules.
- Person who left the directory: their schedules no longer run.
- Reused directory login: no longer inherits the old API keys.
- Entra ID disconnected: its group rights end at once.
- Entra members that cannot be read: an error, no longer zero.
- Group saved from an old window: removed members stay removed.
- Pool saved from an old window: the changes of others are kept.
- Admin change: names who gains and who loses the role.
- Access request: opening its link alone never accepts it.
- “View as”: menus follow the last rights asked for.
- Silent datacenter: its people keep their backup rights.
- Person out of a group, or group deleted: the passkey approvals it allowed end too.
- Action waiting for a busy VM: the rights are checked again when its turn comes.
- Entra ID secret that cannot be read: nobody loses their Proxmox account.
- Giving rights: the login is shown next to the name.
- “Blocked” given to a local account itself: its Proxmox and PBS accounts lose their rights too.

**API tokens and AI agents**

- Token revoked during its renewal: no valid token is left.
- Token revoked during a job: the job stops writing.
- Withdrawn mandate: the approval it had opened ends too.
- Person missing from the directory: tokens suspended, not revoked.
- MCP server: a session answers only the key that opened it, never another key.
- Preview: only valid for the key that asked for it.
- Changed list or reused VM number: a new preview is needed.
- Key limited to groups: never shown as “everywhere”.
- AI conversations: a key only sees those within its own scope.
- AI: nothing is sent when the client names cannot be masked.
- Settings shown to a key: secrets are masked at every depth.
- Right, passkey or account removed: the approvals given to the person's keys end at once.

**Arming**

- Passkey arming: turned off only with an administrator's passkey.
- Console signature: opens the console only.
- Single action signed with a passkey, such as a VM start: now accepted.
- VM deleted with its PBS backups: each backup is signed on its own.
- IPMI action signed with a passkey: its whole request is checked.
- Maintenance signed with a passkey: an old node script is said first.
- Action queued behind a busy VM: keeps its passkey signature.
- Firmware with VMs to move: signed as a maintenance.
- Node script update signed with a passkey: no longer stops halfway.
- Disarming: also holds for a job resumed later.
- Removed passkey: no longer leaves a datacenter armed.
- Action signed then refused, such as a backup note or a Health fix: now accepted.
- Health fix: one signature covers this fix alone, on its own objects.
- Two production backup servers: each one asks for its own code or signature.
- Approval withdrawn while arming by passkey is off: stays withdrawn when it is on again.

**Audit**

- Lines erased at the end: reported even after new writes.
- Line that could not be written: shown in Health and on wilco status.
- Very long address refused: recorded again.
- Outcome of a task: written again after a database cut.
- Task stopped by hand: never recorded as successful.
- Step or subtask skipped by a person: recorded as “skipped” and shown so, no longer “not started” with a green check.
- Damaged fingerprint: no longer blocks the check or the writes.
- Lost answer of a node command: recorded.
- Changed sign-in provider: its old and new addresses are recorded.
- Job stopped on request, or ended with failures: no longer shown with a green check.
- Job whose steps were all skipped by a person: reads “Skipped”, no longer “OK”.
- CSV export and AI agents: the same status as the page, no longer “OK” for an interruption.
- Job cut by a restart of wilco: reads “Interrupted” as in Tasks, no longer “Error”.
- Job with partial failures: reads “Warnings”, no longer “Error”.
- Page of an operation whose job is no longer kept: its header says how the job ended, no longer “Succeeded”.
- Audit log: the times in the details are local, no longer in UTC.
- Logs of a VM without a QEMU agent: no more failed command in the audit log each time they are read.
- Refused signature: its reason is in words, no longer a technical code.
- Action on a running operation: has its own label, no longer a second “Tool started”.

**Settings**

- Database import: only rows are read, the file runs no code.
- Loki, Prometheus, Grafana: a failed reading is said, with “Retry”.
- Prometheus: the address to scrape is the one that answers.
- Database import: applied completely or not at all.
- Database import: everyone has to sign in again, sessions of the previous database close.
- Database import: a failure is shown beside the button.
- Database import: refused while tasks run, and names them.
- Database import: no schedule or deletion starts on old dates.
- Database import: the audit log is no longer reported as cut.
- Database export: cancelled, it stops at once.
- Configuration import: a datacenter or a PBS can be added afterwards.
- Configuration import: a number already taken here is replaced by a free one.
- Configuration import: names the accounts and rights it changes.
- Configuration import: an existing administrator keeps their password.
- Configuration import: a permission or a schedule already here is no longer replaced by another one with the same number.
- Configuration import: refused if no administrator could sign in afterwards.
- Configuration import: “Replace” always keeps the account of the person importing.
- Configuration import: what the database would refuse is said first.
- Configuration import: only the parts of the file are ticked, so schedules alone no longer ask for arming.
- Configuration import: a file that was only checked reads “Configuration checked”, no longer “imported”.
- Configuration import: a changed server address drops its secret.
- Configuration import: removed accounts lose their API tokens.
- Configuration check: recorded in the audit log.
- Vault rescue copy: holds the client directory secret.
- Vault rescue copy: keeps the secrets that the vault has lost.
- New vault rescue code: shown even if the window was closed.
- New vault rescue code: never erases in silence what only the old copy has.
- Preset with two roles of the same name: wilco starts.
- Theme: a damaged archive is refused with a clear message.
- Configuration import: a changed schedule loses its passkey signature.
- Vault: a secret replaced by the one of the database is named in the log.
- Import: schedules without their datacenter are refused in clear words, and the list stays.
- Import: its result stays readable when it removes your own right.

**Datacenters**

- Card of a datacenter: the Ceph block has its background again in the wilco theme.
- Cores of a node with several sockets: counted once, in the summary and in the capacity report.
- VMs that the token no longer sees: not taken as deleted.
- Shared storage: only backups proven yours can be touched.
- Deleted datacenter: its personal tokens are erased too.
- New address: the nodes of the former one are forgotten.
- Doubtful Proxmox group: accounts of people who leave still go.
- Doubtful Proxmox group: a person moved out keeps its rights until it is safe.

**Remote connector**

- Add a production: its command also works when arming by passkey is off.
- Tunnel cut: said unreachable; a running task is no longer declared lost.
- Silent network cut: reconnects by itself.
- Removed while it connects: no longer served.
- Removal: an error is shown if it cannot be saved.
- Linked a moment ago: its removal asks for arming.
- Certificates: at most three renewals an hour.
- Command made for a closed window: revoked.
- Add a production: once linked, the window says so, no longer back to the command.
- Add a production with a self-signed certificate: the refusal says what to add to the command, and the LXC script accepts it.
- Revoked core key: the link and its consoles close at once.
- Datacenter or PBS behind a remote connector: shown with its real state, no longer always “Unreachable”.

**Health**

- VM left off by a cut operation: shown, with “Start”.
- Temporary storage left by a cut restore: shown, with “Remove”.
- Points that cannot be read: named, no longer hidden.
- Ignored alert: shows no name outside your permissions.
- Replications: the VMs left out are named.
- Replication being removed: never started again.
- PBS sync that removes backups: no longer started by itself.
- Lost quorum: corosync not restarted if the quorum is back.
- Lost quorum: each node must be back before the next one.
- Fix: nothing done when its new diagnosis cannot be read.
- Repositories: kept when apt update ends with warnings.
- Node that has just started: no alert about pvescheduler while it still starts its VMs.

**Maintenance**

- Backups: turned back on even if their state could not be read at first.
- Backups: turning them back on is tried again, those still off are named.
- Ceph: noout removed even if the answer of Proxmox was lost.
- Ceph: a noout set by someone else is never removed.
- Node: checked empty again right before it restarts.
- Upgrade to 9: node checked empty again right before it.
- Node: not stopped when the quorum cannot be checked.
- Node: not stopped while anyone installs packages on it.
- Unapplied network change on a node: its restart is refused.
- VM shut down for it: started again even without a return.
- Interrupted while a VM shuts down: “Restart the VMs shut down” counts that VM too.
- Snapshot taken after the preview: never deleted.
- Resumed: never touches another VM that took a number.
- Resumed: a node already restarted is not restarted again.
- Resumed: moved disks return to their storage.
- Scheduled: not started if a chosen VM number was reused.
- Scheduled by a key: runs and is logged under that key.
- Update through Semaphore: arming checked right before it starts.
- Client network: arming checked again right before the plan is applied.
- Cluster: refused if a VM would be shut down without notice.
- Cluster restart: VMs that did not start are kept for later.
- Full shutdown: asks before powering off nodes with running VMs.
- Full shutdown: never stops another VM that took a number.
- Full shutdown: a VM that could not be read is left running, and named.
- VM being shut down: keeps its whole delay before a forced stop.
- Evacuation: a stopped VM on ZFS leaves with its snapshots.
- Evacuation: a running replicated VM goes where its copy is.
- Evacuation: the memory of a paused VM is counted, and its shutdown is never suggested.
- Ceph: once noout is removed, the page of an old maintenance no longer says that it is still set.
- Node that restarts: wilco says that it answers on the network, no longer “ping”.

**Nodes**

- Removal of a dead node: refused while it still answers.
- Removal of a dead node: a lost VM stays while HA cannot be read.
- Removal of a dead node: a VM or container with a copy elsewhere is never erased.
- Removal of a dead node: the copy and the commands to take it over are shown.
- Removal: checked empty again before its OSDs and its shutdown.
- Update: “Done” is refused while apt is still running.
- Firmware: VMs and quorum read again right before the restart.
- Firmware: nothing follows a flash with no known end.
- IPMI: one node at a time, never one in maintenance.
- QDevice: a PBS that is a VM of the cluster is not offered.
- QDevice: a failed setup says if the cluster still declares it.
- QDevice: only the PBS servers you may operate are listed.
- QDevice: a PBS is set up for one cluster at a time.
- Adding a node: only an infra administrator sets the 2FA of root.
- Adding a node: undoing the firewall copy keeps the other rules.
- Adding a node: keeps a fixed IPv6, refuses an automatic one.
- Network card names: a cut no longer leaves a half-written file.
- Endless output of a container: no longer fills the memory.
- First SSH connections at once: the first host key is kept.
- Node script: never replaced by an older one.
- Node script: has its own version number, apart from wilco's.
- Node script: its scheduled update skips a node already up to date.
- Node or cluster stop: a paused VM, or one in an unknown state, is seen.
- Remove a node: the quorum is read again before the stop and removal.
- Remove a node: refused if its stop alone would lose the quorum.
- Node in maintenance or being removed: not started until it is over, except after a stop by a schedule.

**Node network and SDN**

- “Apply”: refused if the changes are not those shown.
- “Apply” of the SDN: refused if a VM would lose its VNet.
- “Keep” and “Revert now”: wait for the reload to end.
- “Keep”: refused if the node has lost its quorum.
- Interface edited: keeps its IPv6 address and its VLAN list.
- Answer lost: the automatic rollback stays in place.
- Bridge removal: refused when the cards of a VM cannot be read.
- Align names: asks for the automatic rollback.
- Align names: “Stop” no longer leaves VM cards disconnected.
- Align names: never renames the bridge of the VM that runs wilco.
- VNet: deletion refused while VMs are connected, with their names.
- Subnet over a network of the nodes: refused in a Simple zone.
- Corosync link: a node with no answer is read again and put back.

**Firewall**

- Profile: new rules are added before the old ones are removed.
- Profile: applying or saving an outdated one is refused.
- Rule changes: refused if the list is no longer the one shown.
- VM that runs wilco: a change that would close it is refused.
- Rollback: one node cut off no longer stops the others.
- Refused change: what someone else has just changed stays in place.

**Storage**

- Ceph, three copies: writes go on while the copies are made.
- Ceph pool used by another datacenter: its deletion is refused.
- CephFS that stays: keeps its metadata servers.
- CephFS to destroy: every pool that goes with it is named.
- Ceph deletion cut by a restart: closed again, or said in Health.
- Disks to erase: matched by serial number, Ceph and PBS.
- Pruning: refused if another datacenter writes there.
- ISO: kept when the settings of a VM cannot be read.
- ISO on a shared storage: kept while a VM of another datacenter has it in its drive.

**Backups and PBS**

- Packages of a PBS whose SSH key is not installed: the message says so, and what to do.
- VM taken out of its scheduled backup: the page says that no new one is planned, no longer that the old ones were started by hand.
- VM deleted then restored: the window says to check its scheduled backups.
- Empty backup group: shown as never saved, not as a backup of 1970.
- Two servers copied from the same image: their tasks no longer mix.
- Production armed by passkey: downloading backup files is signed.
- Production armed by passkey: file restore signs that file.
- Scheduled backup: an outdated page can no longer overwrite it.
- Scheduled backup: keeps the VMs that the token cannot see.
- Scheduled backup: “monday 02:00” and “semi-annually” can be edited.
- PBS group changed since it was shown: not deleted, by an AI agent either.
- PBS page, right through a datacenter only: loses only backups proven yours.
- PBS owner: not changed if another datacenter may own the group.
- PBS prune job: keeps its namespace depth, and shows it.
- PBS remote: a fingerprint read for another host is never kept.
- PBS sync that removes backups: another source asks for its name again.
- Encrypted PBS: a generated key whose answer was lost is given again.
- Scheduled backup with retention: never removes the backups of another datacenter.
- PBS accounts: people who left are still recorded when the rights cannot be read.
- `deploy/backup.sh`: keeps the version when wilco is down, and saves the images really in use.

**VM page**

- Switches of the QEMU agent and of the start with the node: drawn whole, the knob inside its frame.
- Resources: one window per tile (disks and CDs, network cards, CPU and RAM); every action unfolds in it, under its line.
- Resources: the buttons of a disk, a CD or a network card are on the tile, and open its window on that action.
- CPU and RAM: sockets, cores, CPU type, RAM and minimum of the dynamic RAM are applied together.
- CPU and RAM: "Advanced" sets the CPU limit, the CPU weight, and the weight of the dynamic RAM.
- CPU and RAM: a minimum memory set as high as the RAM comes down with it.
- CPU and RAM: a dynamic RAM that waits for a restart is shown as it was asked.
- IP addresses: each address of the list lights up under the mouse, and says when it is copied.
- Package update: the follow-up holds through a short cut.
- Return snapshot: kept when the update was interrupted.
- Refused restore: the VM stopped for it is started again.
- Restore of a running VM: a long shutdown no longer makes wilco refuse it and leave the VM off.
- Restore: a VM whose stop could not be checked is read again; the restore goes on, or says that its state is unknown.
- Restore whose follow-up was lost: “Retry the task” no longer takes its own restore for another machine.
- Restore whose follow-up was lost: never said erased while Proxmox may still be writing it.
- Restore retried after a lost follow-up: the VM is started when “start afterwards” was asked.
- Failed restore without “start afterwards”: the message and Health say that the VM is off.
- Conversion of a container: a long shutdown no longer leaves it off; when wilco cannot start it again, it says so and where its backup is.
- Move of the volumes of a container: it is started again after an interruption, never under a copy that is still running.
- Start after a restore, a conversion or a move of volumes: when its answer is lost, the VM is read again before wilco says that it is off.
- Conversion and move of volumes: the container is started again even when the list of the cluster still shows it running.
- Restore, conversion and move of volumes: a VM that someone shut down while they waited is never started again.
- Move of the volumes of a container: renamed meanwhile, it is still started again.
- Move of the volumes of a container: if another machine took its number meanwhile, wilco does not start it.
- Return of a moved VM: when it fails, the message says that the copy is stopped.
- Deletion refused after the stop: the message says that the VM is stopped, not deleted.
- Deletion cut or failed after the stop, lab included: Health recalls the VM left off, and the message says when its state cannot be read.
- Backup in stop mode that fails or is stopped: Health recalls the VM left off.
- Rollback to a snapshot that fails halfway: Health recalls the VM left off, and wilco says to roll back again before starting it, even once unlocked.
- Deletion of a lab VM whose stop failed: the message no longer says that it is stopped.
- Restore, conversion and move of volumes: a forced stop is said on the step, and the restore windows warn about it.
- Relocation and its return: a forced stop is said on the step.
- Failed restore: its cleaning never deletes another VM.
- Restore stopped halfway under a passkey: says how to delete the VM.
- Temporary storage of a restore: said when it may have stayed.
- Restore over a container: refused if a volume is not in the backup.
- Restart of wilco during a stop: the VM left off is named in the API log.
- Lost answer to a stop: no forced stop at once.
- Deletion: keeps backups that another datacenter may have written.
- Deletion: refused while the VM moves to another datacenter.
- Deletion with its backups: a refused one no longer stops the others.
- Deletion: a storage whose backups cannot be read is named.
- Disks and boot order: refused if the VM changed since you opened it.
- Detached disk: the boot order changes in the same write.
- Migration under HA to another storage: refused, snapshots kept.
- Migration that deletes snapshots: none is deleted before every other check.
- Migration to the node that has the copy: the snapshots are kept.
- Migration of a replicated VM to another node: refused before, with what to do.
- Migration under HA: a node without the storage is refused from the start.
- Migration of a container: a node without its storage is refused from the start.
- After a wait: the VM and its disks are checked again.
- Wait: survives a short loss of contact with Proxmox.
- “Back up now”: no longer removes older backups.
- “Back up now”: a VM that just moved is no longer said backed up.
- Container conversion: the original starts again if it fails.
- File restored in place twice: every previous copy is kept.
- RAM reclaim: one at a time per VM, the balloon is given back.
- CPU, RAM, tags and pool: only what you changed is sent.
- Link that starts a VM: always asks first.
- Cloud-init: passwords on several lines are masked.
- Cloud-init drive moved to SCSI: waits for the VM to be off, HA included, and says when it could not be started again.
- Power action refused while Proxmox does not answer: always audited.
- Migration with its disks: a running VM with a TPM is refused before anything is done.
- Cloud-init: a user-data file that another VM or a snapshot uses is kept.
- Copy left halfway by a move: its page no longer says that it runs, and only offers what can work.
- Restore cut on the way: “Start” is greyed out, and the page says why.
- Move to another datacenter: the page no longer says that the lock was left without a task.
- Latest tasks: still name the person after a restart of wilco.
- VM restarted from wilco: the start that follows belongs to the same person.
- Migration: “Recalculate” keeps the node you chose, or says that it is no longer possible.
- LXC by a Helper-Scripts script: goes in the storage you chose, and the task fails with the reason when no container was created.
- LXC by a Helper-Scripts script: the window says when the public catalog gives no script.

**Bulk migration**

- Only the VMs of the plan shown are moved.
- Stopped VM on a local disk: only the storages that Proxmox accepts.

**Relocation**

- VM moved to another datacenter: its copy no longer starts while the original runs.
- Return cut by a restart of wilco: run again, it still starts the original, once the copy is read as stopped.
- Relocation through the PBS, interrupted or cut by a restart of wilco: the original is started again, or named as off.
- Return: successful only once the original is seen running.
- Return interrupted once the copy is stopped: the message says that the copy is off.
- Return of a VM whose copy did not come back from its restart: the original is started.
- “Start” of Health, on a VM stopped by a relocation: refused when the other datacenter cannot be read.
- Start of a relocated VM that waited for a lock: the other one is read again just before.
- End of a relocation with a new address: successful only once the VM is seen running after its restart.
- Relocate: an option that Proxmox keeps to root@pam (args, hookscript, host device…) is named before anything is stopped.
- Relocate: changes that wait for a restart of the VM are named, the copy does not take them over.
- Page of a relocation: the VM kept behind reads “kept for…”, no longer “stopped” while it may run.
- “Start” of Health refused because the other VM runs: written in the audit too.
- One move of the same VM at a time.
- Original: kept while its copy is locked, no longer starts by itself.
- Original: never deleted if it ran right after its copy, even through a rollback.
- Original unlocked by hand: does not start with its node beside its copy.
- Resumed: the copy is not sent a second time.
- Cut: shown as failed, with where the VM is.
- Address already taken on arrival: refused.
- VM under HA: what follows waits until it is seen stopped.
- Failed move: the original is started again, unless a copy may be there or its number was reused.
- Resumed: refused if the original ran since its copy.

**Consoles**

- Production armed by passkey: opening a screen or terminal is signed.
- Signed screen or terminal: reopens for 60 min, then closes.
- Console, “Paste” (was “Type”): capitals, symbols and accents arrive right in the VM, for its keyboard; a character without a key there, and nothing is typed. One click is enough, Ctrl+V if the browser refuses.
- Console left while it connects: closed for good.
- Terminal left: its shell closes right away.
- AI console: a double click no longer opens two shells.

**Tasks and schedules**

- Tasks on a phone: each operation shows its result, its start and its duration under its title.
- Task stopped in Proxmox: its step now fails.
- Error of Proxmox: shown short, without the configuration of the VM.
- Restart by a tool, a schedule, a package update or a bulk action: fails if the VM does not come back on, and Health offers “Start”.
- Page of a running task: shows what changed while it opened.
- Scheduled maintenance that cannot be read: said, with “Retry”.
- SSH script: the button also says when it removes the subscription banner.
- Backup agenda: a row shows both days of its night, a click after midnight plans the second one.
- Schedule: never runs twice at the same time.
- Schedule that fails after its “Shut down”: the VM is started again if “Start” was to follow, otherwise the message says that it stays off.
- Schedule on a node: “Start”, “Shut down”, “Reboot” and “Migrate” say that they act on all its VMs.
- VM page: “Insert a CD” no longer flickers and shakes the page at some window sizes.
- Page of an operation: the use of the datacenter token no longer reads as a success, nor stands for the operation itself.
- Page of an operation: a refused arming reads as refused.
- Task on several VMs: a VM that ends with a warning reads “Warning”, no longer “Partial failures”.
- Task interrupted by a restart: its steps no longer keep counting.
- Schedule run once: the list says how its operation ended, no longer “Done” after a failure or an interruption.
- Tasks of a VM: a scheduled run cut by a restart reads “Interrupted”, no longer “In progress”.
- Page of an operation: the launch of a schedule no longer reads as its end, a failure has the time its task ended, and a job stopped on request reads “Interrupted”.
- Schedule on a node: when a VM fails, the task names it and the VMs that were not handled.
- Schedule: skipped if another run ended after its set time.
- Schedule that ran once: saved with a new date, it runs again.
- Paused schedule: its page says that it does not run.
- Scheduled rollback: to the last snapshot before the run started.
- Scheduled rollback: refused if nothing proves it is the VM you chose.
- Snapshot taken again under the same name: not the one shown, refused.
- Resumed twice at once: the steps run once.
- Two clusters: their authors are no longer mixed.
- Hidden VMs: their numbers no longer show in tasks and logs.
- Removed datacenter: its tasks no longer show to PBS readers.
- Task list: a task no longer loses its steps when another one starts.
- Proxmox tasks: the number of errors says how many tasks it is counted on.
- Interrupted task: says when a step was cut, no longer that every step went to its end.
- Page of a task: counts what really succeeded; a step passed over reads “Skipped”, no longer “Succeeded”.
- Subtask skipped by a person: counted once, no longer also as “not started”.
- Steps skipped by a person: said in the history export and to AI agents, no longer counted as done; nor in the details of a job and its copied text.
- Page of an operation: its lines follow the time, and a migration that was tried again has its real end.
- Scheduled maintenance: the list says how it ended, even when it was resumed.
- Scheduled maintenance that failed: never reads “Done”, whatever the node name or the language.
- Scheduled maintenance: keeps its own operation, never takes the result of a sequence on the same node.
- Scheduled maintenances read by AI agents: say how each one ended, no longer “Done” as soon as it started.
- Scheduled maintenance being started: reads “Scheduled”, no longer “Paused”, and is noted as started even if wilco stops right after.
- Schedule: “Last time” no longer leads to the run of another schedule.
- Deleted VM: its task says when it had to be stopped by force.
- Rebalancing: the same figures above and below, and the confirmation names the node each VM goes to.
- Schedule: “Arm and schedule” stays greyed out until a target is ticked.
- Schedule: its errors no longer mix English and French.
- Sequence on a node: one count for all its VMs, and a failure names them.
- Scheduler: “Shut down” is written the same way everywhere, and the legend has “Restart”.
- Dates of next year: written with their year.
- Maintenance window of 24 hours: reads “all day”.
- Scheduler, read only: no longer says that a click changes a line.
- Stopped VM moved with its Ceph disks: shows a percentage, no longer raw lines.
- Operation whose only step was skipped: says “Skipped”, no longer “Succeeded”.
- Schedule without a datacenter: asks to choose one, no longer “The data sent is invalid”.
- Rebalancing: a move that would gain too little says so, no longer that there is no room.
- Maintenance interrupted after an action was answered: no longer says that it was still waiting for it.
- Page of an operation: also says what an interrupted maintenance left to clean up, such as noout.

**ISO**

- Datacenter changed while loading: no ISO of the previous one shown.
- Insert: lists the right VMs; Retry works again.

**Lab**

- Deletion delay: starts when the owner has been told, failures included.
- Late nightly return: no longer erases the work of the day.
- VM created without an answer: no longer forgotten.
- Unreadable inventory: an error, no longer “no VM”.
- Failed environment started again: keeps its name.

**Docker**

- Terminal: closed when the “VM command” permission is removed.
- Terminal closed: its shell also ends in the container.
- Update of a stack: does not start if its images cannot be read.
- Saved file: keeps its owner, or nothing is written and it is said.
- Docker stopped on a host: said, no longer “failed (code 3)”.
- Stacks folder missing or owned by root: set up when you connect.
- Deleted stack: exactly what you confirmed, folder or not.
- Cut transfer: no longer empties the files of a stack.
- .env: its values no longer show in the task.
- Action on several containers: none is skipped when the page closes.
- Job with several steps: stops if production is disarmed meanwhile.

**App templates**

- A template open to a group or to a local account, by its name, is now offered to them.
- The name of an external account never stands for a group or a local account.
- Secrets: no longer in the process list of Linux VMs.
- Two saves at once: no longer overwrite each other.
- Cancelled installation: no longer a success.
- Accounts in a package address: never shown or logged.
- Ready template: the allocated cores of each node are counted.
- Hidden VM: answers like an unknown one.
- Another file sent: the secrets are typed again.

**Clients**

- Packages and imported client names: Ansible templates refused.
- Destruction: refused if another VM took a number of the client.
- Launcher changed since the plan: the plan is refused.
- Semaphore task with a lost answer: looked for, never run twice.
- Snapshot before an installation: only of the client's own VM.
- One VM of a client: no longer shows its contact and notes.
- Stopping a task already over in Semaphore: its real end is kept.
- Plan approved or refused: its state is read in the launcher first.
- Semaphore log: read to its end, no longer cut at the last lines.
- Terrakube: the output of a plan is read, no longer refused.

**Client portal**

- Backups that may come from another datacenter: hidden.
- Account: capped by the permissions of who creates it.
- Request made before a restart of wilco: to be asked again.
- Pool and client of a server: checked again before each action.
- Results: survive a cut of the link.
- New address or fingerprint: closes the open link.
- Disabled client or action: stops the waiting requests too.
- Actions on a server: wait for its running restore.
- Portal that stops answering: disconnected.
- Directory account with a role: never deleted.
- Directory sign-in: follows no redirect, and its return is limited.
- One visitor: can no longer block the sign-in of the others.
- Directory unreachable: a message, no longer an error page.
- Intermediate certificates: sent with its own.
- Session keys and database: readable by the portal only.
- Emptied database: refused instead of reused.

**Certificates and reverse proxy**

- wilco certificate: never replaced without its audit entry.
- Certificates page: a datacenter that gives an unreadable answer is named, the others stay.
- Traefik: a write cut halfway is checked again, then undone.
- HAProxy: a refused line no longer shows its password.
- HAProxy: a file that it does not load is put back as it was.
- HAProxy: the read account keeps its access after a change.
- HAProxy: run Connect again to write; reading goes on without it.
- Traefik: remove write access, then give it again, to limit its key.
- Traefik: a removed site still served has its file put back.
- Write key of a proxy: limited to the script of wilco by Connect.
- Site saved after a wait: refused if production was disarmed meanwhile.
- Proxy in a stopped VM: its VM is found, no longer said outside the managed datacenters.
- Proxy read with something left to check: “To check” says what.

**Vulnerabilities**

- Failed refresh: the muted entries are kept.
- A single package of a host can be updated, or all of them.
- Host package that needs a restart (kernel): named, and maintenance is recommended first.
- VMs or hosts: filtered in one click.

**Notifications**

- Personal links: masked in the log, even when no mail is sent.
- Mail: one refused address no longer blocks the others.

**Logs**

- Alerts: limited accounts only see those of their datacenters.
- Nodes of the same name in two datacenters: kept apart.

**Reports and walls**

- Services report: web links work from the first reading, and follow the VM's address if it changes.
- Services: the badge says “High vulnerability”, and opens the window that updates.
- Services: nothing to update from here, the badge opens the detail of the vulnerability on the VM page.
- Services: the severity on the badges can be hidden.
- Installed: the versions of a software say “High vulnerability”, no longer only “high”.
- “Updates” tile: only counts the PBS servers you hold.
- Copied wall: no longer shows blocks of hidden datacenters.

**Bin**

- Emptying: erases only what was shown.

</details>

#### Known limits

- Arming by passkey: a few windows and steps may still be refused.
- Maintenance by passkey: also allows pausing another scheduled backup.
- Vault rescue code: account creation tokens are to be entered again.
- Old backup restored: keys and passkeys revoked since are valid again, check them.
- Network change: no automatic return if the node restarts before it.
- Remote connector: update it first, an older one refuses the new script.
- Older remote connector: “Back up now” asks for arming in production.
- Firewall change: no automatic return while the cluster has no quorum.
- Other writes refused while Proxmox does not answer: not audited.
- Schedule behind a remote connector with a passkey: 365 days, 100 runs.
- Person disabled: the job that they started goes on to its end.
- Local account in no group: no Proxmox account, its changes are refused. Use a group.
- Remote connector: certificates and connection tests are still read by wilco itself.
- Dead node: a VM with a copy elsewhere is taken over by hand, wilco gives the commands.
- `restore.sh`: asks to type “yes” before it starts.

#### Coming next: 1.0.0-beta.5

**The main goal: take the products out of the core.** Each one gets its own module, which keeps its own secrets, in the zone that you choose.

<img src="docs/images/presentation/beta-4/next.svg" width="600" alt="wilco linked to four modules: Proxmox, PBS, Docker and HAProxy, each with its secrets">

Important and breaking changes come with it. This is the plan, it may still move.

##### What beta.5 will break, or ask of you

- Installation: more containers, one per product that you use.
- Secrets: those of a product move to its module, then can be erased from wilco.
- Direct access: once a server is given to its module, the core no longer reaches it.
- Later, direct access from the core goes away, product by product: a module becomes mandatory.
- Remote connectors: to be updated together with the core.
- Backup: each module keeps its secrets on its own server, to be backed up there.
- Going back: only by restoring the backup made before the update.

##### What is planned

- **Rust**: wilco is being rewritten in Rust. The reasons and the details will come with its release.
- **Modules**: Proxmox, PBS, Docker and HAProxy each get their own container, with their own secrets.
- **Command line**: read your infrastructure and run a few useful actions from a terminal.
- **Infrastructure in files**: export what wilco sees to TOML, and compare it with what runs.
- **Design**: clearer pages, and a second theme with rounded corners.
- **VM page**: memory and CPU each with their own advanced options, as in Proxmox.
- **Logs**: one click on the number of refused accesses shows them.

##### Each product leaves the core for a module

Today the container of the core talks to every product and holds their secrets, except behind a remote connector. Each product leaves the core for a module: a container of its own, with only the access it needs. The secrets stay in place, in the module that uses them, and no longer in the core. This follows more closely the ANSSI recommendations on separating services (ANSSI-BP-028, R65 and R78). It is not a certification.

| Leaves the core | Products | When |
|---|---|---|
| Hypervisor | Proxmox VE | starts in beta.5, ends in beta.6 |
| Backup | Proxmox Backup Server | beta.5 |
| Containers | Docker | beta.5 |
| Reverse proxy | HAProxy | beta.5 |
| Reverse proxy | Traefik | later |
| Firewall and network | pfSense, Stormshield, strongSwan, UniFi | later |
| Automation | Semaphore, Terrakube | later |
| Remote access | Guacamole | later |
| Monitoring | Uptime Kuma, Gatus, Prometheus, Loki, Grafana | later |

Sign-in, permissions, arming, audit log, mail and Teams messages stay in the core.

## 1.0.0-beta.3

First public release. This is where wilco starts in public: one self-hosted web interface for all your Proxmox VE clusters and Proxmox Backup
Servers.

#### What wilco does

- **Health**: every site on one page. What is wrong, sorted by severity, and often the button that fixes it.
- **Inventory**: all your VMs and containers in one list. Search by name, IP or tag, act on one or on many.
- **Maintenance**: pick a node. wilco works out where each VM goes, then evacuates, updates, reboots and brings them back.
- **Vulnerabilities**: the software of your VMs and nodes, checked against public databases. Flaws already being attacked come first.
- **Capacity**: what happens if a node fails, and which resource runs out first.
- **Services and network**: what runs where, on which port, behind which proxy, on a map that draws itself.
- **Lab**: developers get ready-to-use VMs on their own, within the limits that you set.
- **API and AI assistants**: everything through a REST API and a built-in MCP server.

#### Made for production

- A production datacenter is read-only until you arm it, for a limited time.
- Every action says what it will do before it starts, and is written to the audit log.
- If wilco stops, your VMs, HA and backups carry on without it.

#### Known limits

- Client portal: in French only for now.

## 1.0.0-beta.2

Not published. Stabilisation and requests from the first review.

- App templates: templates defined in Tools (command line, file to download or file on the server), installed in a VM through the QEMU guest agent, on screen or by MCP; “Manage app templates” and “Install an app” permissions; single-use download link; parameters passed as read-only variables, values checked against a list of allowed characters; on a datacenter armed by passkey, installation on screen only, every command signed.
- Ceph: a single tile in Tools › Nodes, then the action; “Make room” (RBD trash, rebalancing, monitor compaction and logs, snapshots listed); take an OSD out or put it back, with the min_size guard of Health; “Ceph” menu on the node page.
- Tools: “Add a node” tile.
- Reverse proxy and Docker: write account installed through the QEMU guest agent (account and group created if needed); without the agent, a ready-to-paste command and “Check”.
- Health: warnings of the same type grouped with their count; “Maintenance of the whole datacenter” from a group; kernel purge that says what it did and what the system kept; node maintenance script flagged as needing an update by its fingerprint.
- Operations: hide an operation from “In progress” (PBS verifications hidden by default); wider “My tasks”, with “+ N more”.
- Vulnerabilities and Services: datacenter bar like Inventory (from two datacenters); Services by VM; banner for the machines awaiting a patch.
- Theme: typography and fonts in the theme zip, also on the portal.
- Windows: wider confirmations; CPU and RAM in a separate window; loading indicator after 1 s, waiting message after 5 s; reconnection with the page indicator.
- Notifications: backups with warnings in the bell; expiry of a permission request reported to the requester.
- Security: datacenter check before an in-place restore; MCP approval per tool; lab capacity without node details for those without infrastructure access; secrets never in the logs or the audit.
- Fixes: lab settings displayed immediately, Integrations loaded card by card, English texts and plurals, help aligned with the screens.

## 1.0.0-beta.1

First beta, not published. The idea dates back to 2025, and development started in July 2026.

The application help (features, installation, development) is in [`docs/`](docs/README.md).
