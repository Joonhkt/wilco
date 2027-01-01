# {app} through Claude (MCP) {#app-par-claude-mcp}

Tell Claude “make me a VM to test my thing” or “why is compta2 no longer backed up?”. It reads the infrastructure, creates your test VMs in the lab and performs the usual actions on VMs. It acts **with your rights, never more**: same checks, same safeguards, same arming and same audit as on screen.

## At a glance {#en-resume}

- **[Connecting Claude Code](#brancher-claude-code)**: create a key and connect Claude in four steps.
- **[Example prompts](#exemples-de-phrases)**: know what to ask.
- **[What Claude can do](#ce-que-claude-peut-faire)**: find the tool that matches an action.
- **[Measuring](#mesures)**: read the load history and peaks to size your VMs.
- **[Arming](#armement)**: understand what happens when Claude wants to act in production.

## Connecting Claude Code {#brancher-claude-code}

You need Claude Code installed on your computer and a {app} account. You only have to connect it once.

1. Open **My account**, then click **API/MCP keys**.

   ![My account, API/MCP keys](../images/labo-mcp-1-en.png)

2. Type a **Name** (“Claude Code”), choose the **Permissions** (**Write everything** so that Claude can act), then click **Create**.

   ![Name and permissions of the key](../images/labo-mcp-2-en.png)

3. Copy the command shown (the key is shown **only once**) and run it in a terminal.

   ![The key and the command](../images/labo-mcp-3-en.png)

```sh
claude mcp add --transport http wilco https://wilco.example.com/mcp --header "Authorization: Bearer wlc_…"
```

4. In Claude Code, type `/mcp`: **wilco** is connected. The server address is that of the site, followed by `/mcp`.

Claude only sees the tools of your roles: those of the lab if you have the lab, those of the infrastructure if you can read it.

## Example prompts {#exemples-de-phrases}

Talk to it as you would to a colleague, naming the VM or the datacenter. Here are a few requests that work, from a simple read to a sensitive action.

- “Which lab models can I create?”; “Make me a size M Debian VM to test my fix.”
- “Which VMs in Paris are stopped?”; “Show me the sheet of compta2.”
- “What is there to look at in Health?”; “Which VMs are in no backup operation?”
- “Reboot compta2.”; “Take a snapshot of web01 before my update.”
- “Give web01 8 GiB of RAM.”; “Migrate web01 to pve2.”
- “Delete test-old.” (Claude asks you to type its name.)

## What Claude can do {#ce-que-claude-peut-faire}

You do not have to know these tools: Claude picks the right one. These tables are for checking that an action exists and what it does. They cover the lab, reading the infrastructure and the actions on VMs. The others are in [Claude's tools by area](mcp-outils.md).

**Lab.** Claude only acts on your own environments, even if you administer the lab, and a refusal is audited. An environment is given by its name or its id (parameter `environment`).

| Tool | Effect |
|---|---|
| `list_templates` | Allowed models and templates, S/M/L sizes, lifetime, quota. |
| `list_environments` · `get_environment` | My environments: state, IP, SSH or RDP command. |
| `create_environment` | Creates (model, size, name, duration), waits until it is ready, then returns IP and command. |
| `start_environment` · `stop_environment` | Starts / shuts down cleanly. |
| `extend_environment` | Extends it, like **Extend** on its page (within the self-service extensions). |
| `delete_environment` | Deletes one of **my** environments, after you typed its exact name. |

**Reading the infrastructure.** These tools need no arming, except `fix_health_point`, which acts.

| Tool | Effect |
|---|---|
| `list_datacenters` | Datacenters, number, production or test. A datacenter is named by its id, its name, its number or the name in its addresses (`lyon-lab`). |
| `list_nodes` · `list_guests` | Nodes; VMs and LXC with their IPs, their OS and its end of support. Filters: datacenter, node, type, status, pool, OS or `out-of-support`, and text (name, tag, number, even a partial IP). |
| `get_guest` | Sheet of a VM: status, resources, network, IPs, scheduled backup, pending configuration, OS and end of support, then six [detail lines](#fiche-vm). |
| `get_health` | Items to look at in [Health](sante.md), each with its reference (`target`, `check`, `subject`) and “gesture available” when it has one. |
| `diagnose_health_point` | Diagnosis of an item: cause, proposed gesture, target, and whether it can be done now. |
| `fix_health_point` | Applies the gesture proposed by the diagnosis, never another one, with the rights of the Health page: arming, the request names the item, the target and the gesture. When the gesture works on a list or a choice, the diagnosis gives a `previewId`, to give back. |
| `list_tasks` · `list_guest_tasks` | Recent tasks, or those of a VM (UPID and operation number). |
| `get_task_log` | Log of a task (UPID): state, exit status, last lines. |
| `wait_task` | Waits for a task to end (UPID returned by an action), then gives its state and the end of the log. The wait is limited by the “Wait for a task by Claude” setting. |
| `get_backups` · `list_guest_backups` · `list_backup_jobs` | Backups report (uncovered VMs); backups of a VM; backup operations. |
| `get_guest_vulnerabilities` | Vulnerabilities of a VM, worst first, with the fixed version and the packages for `update_guest_packages`. |
| `get_guest_updates` | Pending updates of a VM (security ones counted), reboot required with its reason, whether the update can run or what blocks it; nothing is started. |
| `get_guest_audit` | Latest lines of the audit log of a VM, most recent first: time, person, action, result (failed and refused ones included). |
| `get_vulnerabilities` | Vulnerabilities report: per software, affected VMs and vulnerabilities counted apart, each VM with its datacenter. |
| `list_snapshots` · `get_new_vm_options` | Snapshots of a VM; choices for a new VM (VNets, nodes, storages, templates, ISOs). |
| `get_history` | Load history of a VM, a node, a storage, or every VM of a node or a datacenter ([details](#mesures)). |
| `get_peaks` | Peaks of a datacenter or a node: simultaneous vCPUs, 95th and 99th percentiles, busiest hours and days, saturated VMs, RAM allocated and used. |
| `get_ceph` · `get_pressure` | Ceph (health, throughput, IOPS, latency of each OSD, pools); PSI pressure of the nodes, ZFS ARC and KSM. |

**Actions on VMs.** Each one needs the same right as on screen ([Permissions](droits.md)).

| Tool | Effect |
|---|---|
| `start_guest` · `shutdown_guest` · `reboot_guest` · `stop_guest` · `suspend_guest` · `resume_guest` | Start, shut down cleanly, reboot, force stop, suspend, resume. |
| `backup_guest` · `add_guest_to_backup_job` · `restore_guest` | Back up now; add to a backup operation; restore over it (typed name). |
| `create_snapshot` · `rollback_snapshot` · `delete_snapshot` | Snapshot: create; roll back, delete (typed name). |
| `create_snapshots` | Snapshot of several VMs of one datacenter, under one name: one operation, one step per VM, a single arming request; a ticked template is skipped and named. |
| `set_guest_resources` · `add_guest_disk` | RAM and CPU, like the Configuration card of the sheet; add a disk. |
| `add_guest_network` | Add a network card (`netN` at the first free number): bridge or VNet, VLAN, model (VM), firewall; arming. |
| `update_guest_packages` | [Update the packages](fiche-vm.md#mettre-a-jour-les-paquets) of a running VM: all, security or named packages, with a snapshot first. Never a reboot unless asked. For pfSense, OPNsense and TrueNAS SCALE: mode “all” only, never a major version. |
| `run_guest_command` | Run a command in a running VM (QEMU guest agent required) or container, never on a node. See [Running commands](#commandes). |
| `run_docker_command` | Run a command in a running Docker container of a registered Docker host (`docker exec`, no terminal). Same rules as `run_guest_command`. |
| `docker_logs` | Last lines of the logs of a Docker container (not followed). The key's **Commands** right, audited like a console. |
| `restart_container` | Restart a Docker container (Restart button of the Docker page): arming, the request names the VM and the container; a task to follow with `list_tasks`. |
| `get_guest_balloon` · `set_guest_balloon` · `balloon_now` | Dynamic RAM of a VM: state and proposed minimum, set the minimum, reclaim right now (VM sheet). |
| `pin_network_cards` | Pin the network card names of a node then **restart it**, like “Pin and restart” in Health. Arming: the request names the node and the cards (`pve1 : enp1s0 → nic0`). |
| `list_certificates` | Certificates of the [Certificates](securite.md#certificats) page: interface, nodes, PBS, IPMI, Gatus, state and days left. |
| `enable_acme` | Enable ACME on a node (account, e-mail, domain, HTTP or DNS challenge): arming, the request names the node. |
| `list_probes` · `create_probe` · `update_probe` · `delete_probe` | Gatus probes (all types, SCTP and gRPC included), same checks as the Probes page; `$` variables refused. |
| `list_docker_containers` | Containers of a Docker host: name, image, state, image date; sort `name` or `image-date`. |
| `set_guest_network` | Change a network card: bridge, VLAN, and for a container IP and gateway; a VM's IP is set inside the VM. |
| `why_hidden` | Says why a tool is hidden or refused: narrowed or read-only key, the Commands right, the domain right, or the key owner's function. |
| `create_vm` · `clone_guest` · `migrate_guest` · `relocate_guest` · `delete_guest` | Create (with pool and tags, on a VNet or a bridge), clone, migrate, relocate to another datacenter, delete (typed name). |
| `create_container` | Create an unprivileged LXC container, like the New LXC window: template on the node or from the repository, network (VNet or bridge), root password or SSH keys, never logged. |

- Each action answers in one line, with the Proxmox task and the [operation number](numeros.md) to follow it. It is logged under the number of the same action on screen, with the key number.
- A parameter that is missing, unknown or outside the allowed values is refused. The answer names it and gives the list of the tool's parameters.
- A snapshot is named by `snapshot` in all three tools.

### Running commands {#commandes}

`run_guest_command` and `run_docker_command` are the most sensitive tools.

- You must be Infra admin, and have ticked the key's **Commands in a VM or CT** right on purpose. “Write everything” and “All my rights” never include it.
- Arming is required. If “Production arming by passkey” is on, the tool is refused: each command is then signed in the interface.
- The approval covers **that command only**: the request shows its exact text and its fingerprint. It works once. Another command, or the same one a second time, asks for approval again.
- The duration, the length of the command and the size of the output are limited (Settings › Operations).
- The command, its exit code, its duration and its output go to the audit log, and **secrets are not masked there**.

## Measuring to size {#mesures}

Does this VM need more vCPUs or RAM? Four read-only tools give the figures to decide. They need the right to read the whole datacenter, except `get_history` for a single VM.

| Tool | Parameters | Example |
|---|---|---|
| `get_history` | `datacenter`; `vmId`, or `node`, or `node` + `storage`, or `allGuests` (with or without `node`); `timeframe` (`hour`, `day`, `week`, `month`, `year`, default `day`); `cf` (`AVERAGE` or `MAX`); `limit` | "One week of max history of every VM of angersh" |
| `get_peaks` | `datacenter`; `node`; `timeframe` (default `week`); `cf` (default `MAX`); `limit` (saturated VMs listed) | "CPU peaks of angersh over the month" |
| `get_ceph` | `datacenter` | "OSD latency of angersh" |
| `get_pressure` | `datacenter`; `node` | "CPU pressure of the angersh nodes" |

- The answer starts with the **real step** (“step 1800 s”), then gives one line per point, in UTC time.
- CPU is in vCPUs for a VM, in cores used for a node. `MAX` keeps the peak of each step.
- A call on every VM returns 300 at most (`labo.mcp.historique-max`), and counts the rest. A VM is saturated from 95% of its vCPUs (`labo.mcp.pics-seuil`).
- `get_peaks` gives its dates and its busiest hours and days in the local time of the application (Europe/Paris), daylight saving included.
- PSI pressure and ZFS ARC need Proxmox VE 9. The Proxmox API does not give the throughput per Ceph pool.
- A read-only key only sees the reading tools. A writing tool called anyway is refused.

`get_peaks` also compares the host with its VMs, over the same period. With `MAX`, the sum of the VMs is an upper bound.

| Field | Content |
|---|---|
| `host cores used p95` and `p99` | Cores used by the host. |
| `at host peak (date)` | At the host's peak: `host cores` (cores of the host), `guest vcpu` (sum of the VMs' vCPUs), `outside guests` (the difference: Ceph, Proxmox). |
| `swap used peak` | Swap peak, in GiB. |
| `iowait peak` and `p95` | I/O wait, in %. |

## VM sheet detail {#fiche-vm}

To compare two VMs closely, `get_guest` adds one `Key: value` line per subject to the sheet, read in the VM configuration and in HA. When a field is absent, the line gives the Proxmox default, otherwise `—`. A container does not have the QEMU-only fields.

| Line | Content |
|---|---|
| `CPU` | `type host, numa 0, cpulimit —, cpuunits 100`; type absent: `default (kvm64/x86-64-v2-AES)`. Container: `cpulimit` and `cpuunits` only. |
| `Memory` | `balloon active, min 2048 MiB`; `balloon 0`: `balloon disabled`; absent: `balloon active, min = memory`. Container: `swap`. |
| `Disks detail` | Per disk `cache`, `iothread`, `aio`, `discard`, `ssd` (defaults `none`, `0`, `io_uring`, `ignore`, `0`); `efidisk0`: `efitype`, `pre-enrolled-keys`; `tpmstate0`: `version`. |
| `Tags` | The tags as Proxmox stores them (`prod;web`). |
| `HA detail` | `started, rule ha-rule-1, max_restart 1, max_relocate 1`; `not managed` without an HA resource; `unreadable` if it could not be read. The `HA` line gives the state only. |
| `Affinity` | The node-affinity and resource-affinity rules (PVE 9) that cite the VM, with nodes and priorities or the affinity and its VMs; `—` if none. |

## Arming {#armement}

Claude follows the same rules as the screen ([Security](securite.md)). On a test datacenter, armed by default, it acts at once. In production, it first has to get a person's approval, and this section says how.

### In production {#armement-production}

1. On the first call, Claude does **nothing**. It gives you a link to the arming request, which shows the action, the VM and the exact call: the tool and all its values, except secrets (•••). The request also arrives as a notification, with **See the request**.
2. Someone whose arming covers every VM of the request clicks **Allow** or **Refuse**. If a VM of the request has changed since, nothing is granted. To create or receive a VM, they must cover the whole datacenter. For anyone else, the request is not found.
3. Claude calls the tool again with the same values. The approval works **once**, within 15 minutes by default. A different call, or the same one a second time, asks for approval again. Without an answer within 10 minutes, the request lapses.

- Some actions only write in {app}, and the screen does not arm them. A key still asks for a person's approval: changing the connection of a production datacenter or PBS or removing it, deleting the maintenance SSH key, ticking a team key by default, deploying a client, stopping a job, unscheduling a maintenance, deleting or resuming a schedule, silencing the notifications, forgetting a Docker host.

For a production **PBS server** or **client**, the request is the same. It is granted by someone who has **Operate PBS** on that server, or **Operate the clients** on the whole client. The approval counts for it only.

### Signing with a passkey {#armement-passkey}

If “Production arming by passkey” is on, **Allow** asks for your [passkey](compte.md#passkeys).

- It signs this exact request, once. Refusing does not need one.
- Without an active passkey, nobody can allow the request: add yours in **My account**.
- {app} then sends no code. If Claude asks you for one, do not give it.

### Answering with a code in Claude Code {#armement-code}

Without arming by passkey, and if your own arming covers the request, you can grant it without leaving Claude Code. {app} sends you a 4-digit code by email and in your bell, never through Teams. Claude Code asks you for it, with the action, the VM and the datacenter. The right code counts as **Allow**.

- The code works once, for 2 minutes, with 3 tries. A new call does not reset the tries. Each refusal is logged, never the code.
- After too many tries, an expired code, a closed question or a VM that changed, the link is still there.
- An API key used without Claude Code always goes through the link.

### Without a request {#armement-sans-demande}

- A running **mandate** on the key, for this action and a group that contains the VM, lets the call through, except actions that open root access. It is logged with the mandate number. Without a mandate, the request page offers **Give a mandate** ([My account](compte.md#mandat)).
- A backup outside `stop` mode never needs arming, as on screen.

### What Claude can never do {#armement-limites}

- To delete a VM, restore over it, roll back to a snapshot or delete one, the name or number of the VM is needed, **typed by you**. For a lab environment (`confirmName`), it is its name. Letter case does not matter.
- A key never arms by itself and never decides on a request. The code only goes through your email and your bell, which does not show it to a key.
- Your arming in the interface does not count for your keys, nor for a schedule made by a key: save it yourself to take it over under your name. One key's approval counts neither for another key nor for you.
- The console, the Docker terminal and the node shell stay closed to a key. Claude goes through the command tools, with the **Commands** right.

## Good to know {#bon-a-savoir}

- **API/MCP key**: if it leaks, revoke it in **My account**. It is refused from the next call, and an operation it started stops at its next write, after putting back what it had changed. Changing your password revokes all your keys, as does disabling or deleting the account.
- **Language**: Claude gets the answers in your language (**My account**), like your emails.
- **Functions closed to keys**: accounts, rights, keys and arming are refused to Claude, and these tools are not shown to it.
- **Rate**: Claude's actions count in the same per-minute limit as your changes on screen.
- **Lab in production**: arm it first in **My lab** ([Lab guide](labo.md)), then run Claude again.
- **Long creation**: if Claude answers “being created”, ask for the state again a minute later.
- **Windows passwords**: they are read in **My lab**, never through Claude.
- **Version and formats**: the server has the version of the application. What each tool returns is in the [MCP server tools list](mcp-changelog.md).
- **Disable**: an administrator turns off keys with `securite.jetons.actifs` and the MCP server with `labo.mcp.actif` ([Settings](parametres.md)).
