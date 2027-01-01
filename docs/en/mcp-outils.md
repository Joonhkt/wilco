# Claude's tools by area {#mcp-outils}

This page is the catalog of the tools Claude receives when you connect it to {app}. Use it to find what Claude can read or do in an area, and the exact name of the tool. Each tool mirrors an action of the screen, with the same rights, the same arming and the limits of your key.

## At a glance {#en-resume}

- **[Connecting Claude Code](#brancher)**: create a key and connect the MCP server.
- **[Infrastructure](#infrastructure), [VMs](#vm-et-ct), [storage](#stockage), [nodes](#noeuds) and [network](#reseau)**: read the state of the estate and act on VMs.
- **[Health](#sante) and [jobs](#jobs)**: understand an alert and follow an operation.
- **[Lab](#labo) and [clients](#clients)**: look up test environments and clients.
- **[Infrastructure gestures](#gestes-infrastructure)**: change, delete or rerun, with a person's approval in production.
- **[Sensitive gestures](#sensibles-masse)**: act in bulk, on nodes, the firewall or Docker.
- **[Settings](#reglages)**: read the settings and the integrations, without ever seeing a secret.

## Connecting Claude Code {#brancher}

Three steps are enough for Claude Code to answer about your estate. Details, the first tools and examples are in [{app} through Claude](labo-mcp.md#brancher-claude-code).

1. In **My account › API/MCP keys**, type a **Name**, choose the **Permissions**, then click **Create**.

   ![Name and permissions of the key](../images/labo-mcp-2-en.png)

2. Copy the command shown (the key is shown only once) and run it in a terminal.

   ![The key and the command](../images/labo-mcp-3-en.png)

3. In Claude Code, type `/mcp`: **wilco** is connected, with the tools of your roles.

## Good to know {#bon-a-savoir}

- **Arming**: in production, an armed gesture does nothing on the first call. The tool returns a link, and a person approves the request with their passkey.
- **Typed name**: to delete or remove, the person types the exact name of the object themselves.
- **Preview**: some gestures first return a preview and its `previewId`. They only act with that `previewId`, which is only valid for the key that asked for it, until the API restarts.
- **Secrets**: a password, a token or a private key is never returned.

## Infrastructure {#infrastructure}

These tools give the overall view: the datacenters, the inventory, the map and the common actions.

| Tool | Effect |
|---|---|
| `describe_key` | What this key can do: its rights, its object groups, what is closed to it. |
| `get_availability` | Availability of hosts, clusters and PBS over 30 days, 90 days and 12 months. |
| `get_cloud_models` | Cloud-init models of a datacenter: state, image date, linked clones. |
| `get_latest_cloud_models` | Most recent image of each followed model, and where it is present. |
| `get_cluster_ha` | Node affinity rules or HA groups, and HA resources. |
| `get_cluster_folders` | One folder of a host: exists, free space, sub-folders. |
| `get_cluster_options` | Datacenter options under their Proxmox name. |
| `get_connectivity` | Connection state of each datacenter and PBS: ping, quorum, nodes online. |
| `get_datacenter` | Sheet of a datacenter, without token or secret. |
| `get_datacenter_overview` | Datacenter overview: totals, HA, nodes, storages. |
| `get_datacenter_guest_ips` | VM IP addresses, from the last Network report. |
| `get_datacenter_guest_vnets` | VM VNets, from the last Network report. |
| `get_datacenter_guest_agent_gaps` | VMs without an answering QEMU agent, with the reason. |
| `get_datacenter_guest_agent_triage` | Guest agent triage (read again with refresh). |
| `get_datacenter_token_rights_progress` | Progress of a Proxmox token rights check. |
| `get_app_status` | {app} status: core, database, portal, connectors, alerts. |
| `get_node_rights` | Rights of the token and the maintenance key on a node. |
| `get_docker_host_rights` | SSH account rights on a Docker host. |
| `list_isos` | ISOs of a datacenter, space and the VMs that use them. |
| `list_service_links` | Links between services seen in VMs, Docker and firewalls. |
| `list_guest_links` | Incoming and outgoing links of a VM. |
| `list_pools` | Pools of a datacenter: VMs, storages, comment. |
| `get_proxmox_alerts` | State of the native Proxmox alerts of a datacenter. |
| `get_ready_template_options` | Choices for a ready template: images, VMs, nodes, storages. |
| `list_replication_jobs` | Replication jobs: target, state, last and next run. |
| `get_replication_log` | Log of the last run of a replication job. |
| `get_reverse_proxies` | Reverse proxies and their sites (read again with refresh). |
| `get_reverse_proxy_config` | Proxies declared in Integrations, without password. |
| `list_services` | Services seen in VMs, new and gone ones of a period. |
| `get_services_progress` | Progress of the background reading of services. |
| `detect_services` | Starts the services detection (read only, in the background). |
| `list_datacenter_services` | Services of a datacenter's VMs, one line per VM. |
| `list_web_links` | Web links to the Proxmox VE and PBS interfaces. |

## VMs and CTs {#vm-et-ct}

Everything about a VM or a container is here: its page, its snapshots, its backups, its resources and its life cycle.

| Tool | Effect |
|---|---|
| `get_bulk_snapshot_last_plan` | Last snapshot of each ticked VM, and those left aside (read only). |
| `get_bulk_migration_targets` | Target nodes of a bulk migration, online or not, RAM used. |
| `get_node_ram_reduction` | VMs of a node: RAM used over 30 days and proposed RAM. |
| `get_node_io_load` | The five VMs of a node that read and write the most over the last hour. |
| `get_cpu_bulk_context` | QEMU VMs of a datacenter and the CPU types all its nodes accept. |
| `list_deleted_guests` | Deleted VMs that still have a backup, and the one to restore. |
| `get_docker_overview` | Connected Docker hosts, candidate VMs and the application public key. |
| `search_docker_containers` | Docker containers of all connected hosts, from the last reading. |
| `get_docker_host` | Docker connection of a VM: address, state, CPU and RAM, never the private key. |
| `check_docker_host_updates` | Docker stacks of a VM with a newer image (nothing is pulled). |
| `get_docker_stack_files` | Compose file of a stack, names of the .env variables without their values. |
| `get_docker_stack_previous` | Services and images kept before the last update of a stack. |
| `get_docker_host_disk` | Disk used by Docker on a VM: images, containers, volumes, cache. |
| `get_docker_stack_applied` | Last compose file applied on a stack, with date and person. |
| `get_guest_backup_volume_content` | Configuration held in a backup: CPU, RAM, disks, cards. |
| `get_guest_defender` | Microsoft Defender state of a Windows VM. |
| `get_guest_packages_plan` | Plan of a package update for VMs (read only). |
| `get_guest_packages_job` | Result of a package update job, VM by VM. |
| `get_guest_remains` | What is left of a VM id: backups, jobs, HA, client. |
| `get_guest_services` | Services seen in a VM at the last reading. |
| `refresh_guest_services` | Reads the services of a VM now (read only). |
| `list_guest_software_vulnerabilities` | Vulnerabilities of a VM filtered, sorted and paged like the Software tab. |
| `get_guest_addresses` | Known IP addresses of a VM. |
| `get_guest_file_systems` | File systems of a VM read by the QEMU agent. |
| `get_guest_rrd` | CPU, RAM, network and disk measures of a VM over a period. |
| `get_guest_startup` | Start at boot, order and delays of a VM. |
| `get_guest_cpu_type` | CPU type of a VM and accepted types. |
| `get_guest_io_limits` | Throughput and IOPS limits of each disk of a VM. |
| `get_guest_nic_link` | Link of a network card: state, addresses, VMs in conflict. |
| `get_guest_pool_tags_options` | Pools and tags a VM can take. |
| `get_guest_iso_choices` | ISO files a VM can mount in its drive. |
| `get_guest_clone_options` | Choices to clone a VM: nodes, storages, free VMID. |
| `get_guest_firewall` | Firewall of a VM: options, rules, IP sets. |
| `get_guest_firewall_log` | Last lines of the firewall log of a VM. |
| `get_guest_migration_plan` | What a migration needs: nodes, local disks, blockers. |
| `get_guest_disk_storages` | Storages the disks of a VM can move to. |
| `get_guest_lock` | Lock of a VM: who holds it, since when. |
| `list_guest_pve_tasks` | Recent Proxmox tasks of a VM, read from its node. |
| `get_guest_network_choices` | Bridges, VNets and VLANs a network card can take. |
| `get_guest_ha_groups` | HA groups or rules a VM can join. |
| `check_new_vm` | Checks a planned VM: address and room on a node (nothing is created). |
| `get_new_vm_helper_scripts` | Catalog of helper scripts to build a container. |

### Writes: configuration {#ecritures-configuration}

In production, each tool asks for arming for its own gesture. The request page says which one.

| Tool | Effect |
|---|---|
| `set_guest_onboot` | Start a VM or not when its node boots. |
| `set_guest_startup` | Start-up order, delay after start, shutdown timeout. |
| `set_guest_agent` | QEMU agent option, applied at the next start. |
| `set_guest_cpu_type` | CPU type of a VM, accepted by every node. |
| `set_guest_io_limits` | Rate and IOPS caps of a disk, live. |
| `set_guest_nic_link` | Connect or disconnect a network card. |
| `revert_guest_pending_config` | Keep current: a pending change reverted. |
| `set_guest_notes` | Note of a VM written, changed or removed. |
| `set_guest_tags` | Tags of a VM replaced. |
| `set_guest_pool` | VM moved to a pool, or out of any pool. |
| `set_guest_protection` | Proxmox protection set or lifted. |
| `convert_guest_to_template` | Stopped VM converted to a template, name typed. |
| `set_guest_cdrom` | ISO inserted in the CD drive, or CDs ejected. |
| `remove_guest_disk` | Disk deleted with its data, disk key typed. |
| `update_guest_disk` | Disk options: cache, discard, SSD, IO thread, backup. |
| `detach_guest_disk` | Disk detached, its volume kept unused. |
| `attach_guest_disk` | Unused volume attached on a bus. |
| `set_guest_boot_order` | Boot order of disks, drives and cards. |
| `add_guest_cloud_init_drive` | Cloud-init drive added on a node storage. |
| `update_guest_network` | Network card changed: network, VLAN, model, MAC, rate, MTU. |
| `remove_guest_network` | Network card removed, card key typed. |
| `update_guest_container_options` | Container options: swap, DNS, IPv6, features (NFS included; root ones also need "Node maintenance"), console. |

### Writes: firewall, disks, HA and relocations {#ecritures-pare-feu-disques-ha-et-demenagements}

| Tool | Effect |
|---|---|
| `add_guest_mount_point` | Mount point added to a container, new volume. |
| `convert_guest_container` | Container converted privileged or not, a job, name typed. |
| `add_guest_device` | PCI or USB device passed to a VM through a mapping. |
| `set_guest_user_password` | Password of a VM account through the agent, never returned. |
| `set_guest_firewall` | Firewall of a VM turned on or off. |
| `set_guest_firewall_options` | Firewall options: policies, filters, logs. |
| `add_guest_firewall_rule` | Rule added to the firewall of a VM. |
| `update_guest_firewall_rule` | Firewall rule changed or moved. |
| `delete_guest_firewall_rule` | Firewall rule deleted, VM name typed. |
| `migrate_guest_and_move_disks` | Migration then disk moves, a job. |
| `move_guest_disk` | One disk moved to another storage. |
| `move_guest_disks` | Several disks moved, a job. |
| `set_guest_ha` | VM put under HA, or its HA changed. |
| `remove_guest_ha` | VM removed from HA, name typed. |
| `repair_guest_ha` | HA service in error removed then put back. |
| `unlock_guest` | Lock left on a VM removed. |
| `answer_relocation` | Relocation step resumed, or VM left at its source. |
| `keep_relocation` | Original of a relocation kept 7 more days. |
| `delete_relocation_kept` | Kept original deleted, a job, name typed. |
| `return_relocation` | Back to the original: copy stopped, original started. |

## Storage {#stockage}

Here Claude reads the state of the storages, of Ceph and of the PBS servers.

| Tool | Effect |
|---|---|
| `get_ram_reclaim_analyse` | RAM that can be reclaimed, per node and per VM. |
| `get_ram_reclaim_node_summary` | Reclaimable RAM of a node and the Reclaim button. |
| `get_ram_reclaim_progress` | Progress of a RAM reclaim, VM by VM. |
| `get_relocation_plan` | Plan of a move to another datacenter (nothing is moved). |
| `check_relocation` | Verdict of the new addresses and arrival numbers of a move. |
| `get_relocation_by_job` | Moves started by a job. |
| `get_relocation_kept` | VMs kept stopped after a move. |
| `get_backup_restore_options` | Choices to restore a backup file as a new machine. |
| `get_backup_storage` | Backup storages of a datacenter, nodes and PBS datastore. |
| `get_ceph_datacenters` | Ceph of each datacenter: health, capacity, OSDs, alerts. |
| `get_ceph_pause` | Whether Ceph is paused, flags set. |
| `get_ceph_log` | Ceph log, most recent first. |
| `get_ceph_encryption` | OSDs and the encryption of their disk. |
| `get_ceph_plan` | Ceph setup plan: nodes, roles, free disks. |
| `get_ceph_restart_plan` | Ceph daemons of a node in order and Ceph's answer: can they stop. |
| `get_ceph_osd` | State of an OSD before restarting or removing it. |
| `get_ceph_failures` | Stopped Ceph services and whether they can be started again. |
| `get_ceph_alerts` | Recent Ceph crashes and alerts. |
| `get_ceph_consistency` | Ceph consistency gaps and their proposed repair. |
| `get_ceph_orphan` | Disk that still carries an OSD the cluster does not know. |
| `get_ceph_create_plan` | What a new Ceph pool needs. |
| `get_datacenter_backup` | Backups of each VM of a datacenter. |
| `list_pbs` | Configured PBS servers, without token. |
| `get_pbs` | Sheet of a PBS server, without token. |
| `get_pbs_overviews` | Overview of each PBS server: state, datastores, tasks. |
| `get_pbs_overview` | Overview of one PBS server. |
| `get_pbs_updates` | Packages to update on a PBS. |
| `get_pbs_history` | History of a PBS: usage and job outcomes. |
| `get_pbs_access` | Users, tokens and permissions of a PBS, no secret. |
| `get_pbs_content` | Content of a PBS datastore: backup groups. |
| `get_pbs_snapshots` | Snapshots of a PBS backup group. |
| `get_pbs_guest_backups` | PBS backups of a VM. |
| `get_pbs_tasks` | Recent PBS tasks, linked to the {app} job. |
| `get_pbs_simulate_prune` | What pruning a datastore would remove (nothing is removed). |
| `get_pbs_search` | What the global search finds on the PBS servers. |
| `get_pbs_config` | PBS configuration: datastores, jobs, remotes, namespaces. |
| `get_pbs_remote_fingerprint` | Certificate fingerprint of a remote read through a PBS. |
| `get_pbs_sync_runs` | Past runs of a PBS sync job. |
| `get_pbs_mute` | Why a PBS is silent, management card and power. |
| `get_pbs_restore_options` | Choices to restore a PBS backup as a new machine. |
| `get_pbs_restore_tests` | Restore tests already made for a machine of a PBS. |
| `get_storage_nfs_exports` | Shares of an NFS server before adding it. |
| `get_storage_pbs_fingerprint` | Fingerprint of a PBS before adding it as a storage. |
| `scan_storage` | What a node lists to add a storage (LVM groups, pools, CephFS, iSCSI targets). |
| `get_storage_disabled` | Disabled storages of a datacenter. |
| `get_storage_edit` | Settings of a storage and the VMs with a disk on it. |
| `get_storage_removal` | What removing a storage would do, and the VMs that forbid it. |
| `preview_storage` | Dry run of the prune rule of a storage (nothing is deleted). |

## Nodes {#noeuds}

This area covers the nodes, their maintenance, their updates and their hardware.

| Tool | Effect |
|---|---|
| `preview_cluster_node_certificates` | Preview of the certificate renewal of the nodes. |
| `get_cluster_power` | What a cluster shutdown would do, or what it stopped. |
| `get_corosync_link` | Corosync links, quorum and the reason nothing can be touched. |
| `get_host_backup` | Host backup of a node: copies, nights, what prevents it. |
| `get_maintenance_status` | Per node: VMs to bring back, maintenance running, RAM. |
| `get_maintenance_changelog` | Changelog of a package waiting for an update. |
| `preview_maintenance_from_body` | Preview of a node maintenance with the chosen steps. |
| `get_maintenance_simulate` | Dry run of the evacuation of a node (nothing is moved). |
| `preview_maintenance_cluster` | Preview of the update of the whole cluster. |
| `get_maintenance_plan_cluster` | Migration plan of a cluster update, in the chosen order. |
| `get_maintenance_simulate_cluster` | Dry run of a cluster update (nothing is moved). |
| `list_maintenance_schedule` | Scheduled maintenances, nearest first. |
| `get_node_device_smart` | SMART of a disk of a node. |
| `get_node_device_hardware` | PCI and USB devices of a node. |
| `get_node_device_mappings` | PCI and USB mappings of a datacenter. |
| `get_node_hardware` | Management card of a node and the hardware it reads (never the password). |
| `get_node_hardware_events` | Hardware event log of a node. |
| `get_node_network` | Interfaces, management chain and pending changes of a node. |
| `get_node_onboarding_checks` | Checks of a new host before adding it (no password). |
| `get_node_onboarding_reachable` | Whether a new host answers on its address. |
| `get_node_onboarding_cluster_state` | Cluster state of a new host before adding it. |
| `get_node_removal` | Nodes of a datacenter and the removal plan of a node. |
| `get_node_setting` | Repositories, time and DNS of a node compared with the other nodes. |
| `get_node_ssh` | State of the SSH maintenance key: public key, install command, hosts reached. |
| `get_node_ssh_script` | Maintenance script version on each reached host, nodes and PBS. |
| `get_node_tuning_datacenter` | Node optimisations: CPU governor, subscription banner, script version. |
| `get_node_tuning_pbs` | Optimisations of a PBS: subscription banner, script version. |
| `list_datacenters_nodes` | Each datacenter and its nodes: versions, reboot needed, updates, management card. |
| `get_datacenter_nodes` | One datacenter and its nodes, like the table of its sheet. |
| `get_node` | Sheet of a node: status, versions, subscription, certificates, VMs, storages, HA. |
| `get_node_interfaces` | Network of a node: bridges, bonds, VLANs, cards, link speeds. |
| `get_node_disks` | Disks of a node: SMART, wear, ZFS pools, LVM-thin, Ceph. |
| `get_node_disk_sed` | Hardware encryption (SED) of each disk of a node. |
| `get_node_services` | Services of a node and the state of the local HA agent. |
| `get_node_tasks` | Recent tasks of a node, linked to the app job that started them. |
| `preview_tool` | Preview of a tool, VM by VM (nothing is changed); "qemu-refresh": relaunch by migration. |
| `get_tool_evacuated` | VMs that left their node through a maintenance and are not back yet. |
| `get_tool_capacity` | Capacity: CPU and RAM overcommit per node, resilience to a node loss. |
| `get_tool_updates` | apt updates available per node. |

## Network {#reseau}

Here you will find the SDN, the address reservations and the firewall.

| Tool | Effect |
|---|---|
| `get_firewall` | Datacenter firewall: options, rules, lists, aliases, groups, the app's access. |
| `get_firewall_node` | Firewall of a node: options, rules, the app's access, locked rules. |
| `get_firewall_node_log` | Last lines of the firewall log of a node. |
| `get_firewall_group_usage` | Where each security group is cited: datacenter, nodes, VMs. |
| `get_firewall_vnet` | Firewall of a VNet: options and forwarding rules. |
| `list_firewall_profile` | Firewall profiles with their number of targets. |
| `get_network_report` | Network report: hosts, addresses, networks, VLANs, open ports, devices. |
| `get_network_alignment` | Proposal to align bridge names, nothing is applied. |
| `get_network_pin_arrivals` | Arrival storages to choose before pinning card names of nodes (nothing is pinned). |
| `get_sdn` | SDN of a datacenter: zones, VNets, subnets, pending changes. |
| `get_sdn_vnet_ips` | Addresses of a VNet: reserved, used, first free. |

## Jobs {#jobs}

These tools follow the operations, the tasks and the jobs of {app}.

| Tool | Effect |
|---|---|
| `list_planner` | Scheduled actions of the planner, maintenances and evacuations included. |
| `get_planner_agenda` | Planned runs of the planner between two dates. |
| `get_planner` | One schedule: steps, targets, calendar, last runs. |
| `get_backup_planner` | Scheduled backups, estimated durations and recent runs. |
| `get_backup_planner_run` | One backup run, VM by VM, read in the logs. |
| `list_jobs` | Recent {app} jobs, newest first. |
| `get_job_history` | Job history with filters, total and page. |
| `get_job` | One job with its sub-tasks and steps. |
| `wait_job` | Waits for the end of a job started by another tool, then gives its sheet. |
| `get_job_output` | Technical output of a step, last lines. |
| `get_job_screen` | Server screen capture taken during a step: when, type, size. |
| `get_job_journal` | Journal of a job, a sub-task or a step. |
| `get_operation` | One operation by its number: its job and its audit lines. |
| `get_task_page` | A slice of the Tasks page, older ones on request. |
| `get_task_gone_guest_page` | Tasks of a deleted VM. |
| `get_task_guest_life` | "Its life" of a VM: Proxmox tasks and {app} operations. |
| `get_task_gone_guest_life` | "Its life" of a deleted VM. |
| `get_task_tracked` | Tasks started from {app}: the "My tasks" list. |
| `get_task_follow` | Follows a task started outside {app}: it joins my tasks. |

## Health {#sante}

To know what is wrong and since when: Health, the audit, the statistics and the reports.

| Tool | Effect |
|---|---|
| `get_audit` | Audit journal, newest first, with filters, limited to the key's datacenters. |
| `get_audit_datacenters` | Datacenters and PBS servers present in the journal. |
| `get_audit_summary` | Administration summary: entries, access denied, last changes. |
| `export_audit` | CSV of the latest journal entries, with the same filters. |
| `get_audit_guest_deletion` | Last deletion of a VM number. |
| `get_audit_guest_life` | Life of a deleted VM read in the audit. |
| `refresh_health` | Runs every health check again, then gives the result. |
| `refresh_health_target` | Runs the checks of one datacenter or PBS server again. |
| `get_health_status` | Run in progress, last run and next one. |
| `get_health_history` | Last health runs. |
| `get_health_decisions` | Ignored items, with their reason. |
| `get_health_replication_plan` | "Replicate to another node" window of an item, without replicating. |
| `get_health_migrations` | Failed migrations that can be run again. |
| `get_health_migration_plan` | Checks before running a migration again, without running it. |
| `get_load_report` | Load report: vCPU, busiest hour, saturated VMs, RAM, hosts, Ceph. |
| `refresh_load_report` | The same report, hardware read again. |
| `get_load_report_raw` | Raw data zip of the report: the list of files, or the first lines of one file. |
| `get_load_report_eta` | Expected duration of reading the report. |
| `get_load_report_progress` | Steps of a report reading in progress. |
| `get_pilotage` | Steering figures: teams, profiles, costs, history, return on investment. |
| `get_report_history_runs` | Kept runs of a report. |
| `get_report_history_vulnerabilities` | Vulnerability history: open and fixed. |
| `get_report_mail` | Report mail: layout, keywords and values, places, last send (nothing is sent). |
| `get_report_summary` | Reports home: DR capacity, updates, Ceph and PGs, network and tunnels. |
| `refresh_report_backups` | Reads the Backups report again as a job seen in Tasks, then returns it. |
| `refresh_report` | Reads the DR capacity or the updates again as a job, and returns the finished job. |
| `get_vulnerability_mine` | The running VMs I created with the app, read in the log. |
| `scan_vulnerability` | Reads the software of all VMs again, then the vulnerability databases, as a job (id returned). |
| `refresh_vulnerability` | Reads the vulnerability databases (OSV, endoflife.date) again as a job, then returns the report. |
| `get_vulnerability_mutes` | Vulnerabilities and packages put on hold, with their reason and review date. |
| `get_vulnerability_ports` | Software, exposed version and risk of each port of the VMs. |
| `get_vulnerability_search` | Software installed on the VMs, or one package searched and ranked by version. |

## Lab {#labo}

This area gathers the test environments, the templates and the requests. An environment is given by its name or its id (parameter `environment`).

| Tool | Effect |
|---|---|
| `get_lab_vm_names` | Real VM names of a new environment (nothing is created). |
| `get_lab_pool` | VMs of the lab pool: mine, those of others read only, the shared ones. |
| `get_lab_capacity` | Capacity of the cluster and of the lab, and the ceilings of the safeguards. |
| `get_lab_credentials` | Administrator account of a VM of my environment; the password is never returned. |
| `get_lab_job` | Last job of a lab environment. |
| `get_lab_admin_settings` | Lab settings: datacenter, pool, storage, VLANs, hours, lifetimes, RAM ceilings. |
| `get_lab_admin_datacenters` | Datacenters offered for the lab, and the environments of each. |
| `get_lab_admin_storages` | Storages of a datacenter that accept the VM disks of the lab. |
| `get_lab_admin_guacamole_groups` | Connection groups read in Guacamole, for RDP in the browser. |
| `get_lab_admin_template_access` | Lab templates, who can use them, people and groups offered. |
| `get_lab_admin_quotas` | Lab quota of each role, with the role name. |
| `get_lab_admin_environments` | All the lab environments of all the people. |
| `get_lab_extension_requests` | Extension requests: the pending ones first, then the latest decisions. |
| `get_lab_extension_count_pending_requests` | Number of extension requests waiting. |

## Clients {#clients}

These tools cover the clients, their spaces and the portal.

| Tool | Effect |
|---|---|
| `get_client_action_lock` | Operation running on a client, with its progress. |
| `get_client_check` | Checks of a client: VPN, services, certificate, rules, version, backups, disks. |
| `get_client_visible` | Visible clients, with the code the other tools take. |
| `get_clients_overview` | Clients dashboard: VMs, alerts, state of each. |
| `get_client_alerts` | Alerts of the visible clients, oldest first. |
| `get_client_support` | Support dashboard: operations per day and availability. |
| `get_client` | Client page: VMs of its pool, alerts, totals. |
| `get_client_history` | History of a client: audit, Proxmox and Semaphore tasks. |
| `get_client_arming` | Arming of a client's datacenter for the token owner. |
| `list_client_operations` | Operations that can be run on a client and its latest runs. |
| `get_client_operation_my_runs` | Client operations started by the token owner. |
| `get_client_operation_run` | One run: status, parameters (secrets masked), last lines of its output. |
| `list_client_catalogs` | Catalog of the client operations. |
| `get_client_catalog_templates` | Semaphore templates of the clients project and the operations that use them. |
| `get_client_catalog_proposals` | Operations proposed from the templates not yet in the catalog. |
| `get_client_deploy_setup` | Client deployment rules read from Semaphore, failed deployments. |
| `get_client_deploy_plan` | Plan of a deployment: pool, number, VMs, collisions (nothing is created). |
| `get_client_deploy_recovery` | State of a failed deployment: parameters to replay, why retry or abandon is unavailable. |
| `list_client_directory_group` | Groups of the clients directory linked to a client or a partner. |
| `get_client_directory_group_search` | Search of a clients directory group by name. |
| `preview_client_directory_group` | Before linking a group: people already in another scope (nothing is linked). |
| `list_client_registry` | Client registry records. |
| `get_client_registry_datacenters` | Datacenters a client can be attached to. |
| `get_client_registry_semaphore_environments` | Semaphore environments to link to a client. |
| `preview_client_registry_import` | Pools of a datacenter matched with Semaphore environments (no client created). |
| `preview_client_registry_semaphore_import` | Semaphore environments that could become clients (no client created). |
| `list_partners` | Partners and the codes of their clients. |
| `get_partner` | A partner: its clients and own servers. |

## Settings {#reglages}

Claude can read back the settings, the rights, the accounts and the integrations.

### AI and connectors {#ia-et-connecteurs}

The AI help rereads your conversations and gives suggestions, without keeping anything. Explaining, retrying, noting a gesture or erasing a conversation stays in the interface. The connectors reread Semaphore, Guacamole and Uptime Kuma.

| Tool | Effect |
|---|---|
| `get_ai_status` | State of the AI help: on, key found and where it comes from (never the key). |
| `list_ai_conversations` | My conversations with the AI, newest first. |
| `get_ai_conversation` | One of my conversations: text sent, latest explanation, solutions tried. |
| `get_ai_load_advice` | AI suggestions per axis from the Load report (nothing applied or kept). |
| `get_ai_capacity_advice` | AI opinion on the capacity of one axis of a cluster (nothing kept). |
| `propose_ai_mail_template` | HTML template of the backup mail proposed by the AI (nothing saved). |
| `get_connector_projects` | Visible Semaphore projects. |
| `get_connector_semaphore_readiness` | What the application expects from Semaphore: projects, templates, environments. |
| `get_connector_registry_readiness` | Clients registry assistant: expected names, datacenters, unknown names. |
| `get_connector_templates` | Templates of a Semaphore project and their survey. |
| `get_connector_environments` | Environments of a Semaphore project (secret values hidden). |
| `get_connector_tasks` | Latest tasks of a Semaphore project (secret values hidden). |
| `get_connector_task` | One Semaphore task: state, dates, variables without their secrets. |
| `get_connector_task_output` | Log of a Semaphore task, the last lines. |
| `get_connector_connections` | Guacamole connections and their opening link. |
| `get_connector_monitors` | Uptime Kuma monitors and their last state. |

### Settings and common {#reglages-et-commun}

A secret reads “set / not set”, never its value. This applies to API keys, the secret and address of a webhook, a provider secret and a directory password.

| Tool | Effect |
|---|---|
| `get_notification_rule` | Notification rules per event: channels, systems, webhooks, threshold. |
| `get_notification_rule_pending` | Notifications waiting, with the reason for each. |
| `get_notification_silence` | Until when the notifications of a datacenter are cut, and by whom. |
| `get_public_address` | Public address of the application and where it comes from. |
| `get_sign_in_method` | Sign-in methods: accounts, providers, directory (secrets only "set"). |
| `get_probe_alerts` | Alert channels of the probes per client. |
| `get_probe_config` | Gatus file written from the probes (header and body values hidden). |
| `preview_probe_migration` | Uptime Kuma monitors that can move to Gatus (nothing migrated). |
| `get_probe_status` | Live state of the probes read from Gatus. |
| `list_trash` | Trash: what can still be restored. |
| `list_webhooks` | Webhooks: name, format, host, test (address and secret only "set"). |
| `list_my_ssh_key` | My SSH public keys. |

## Infrastructure gestures {#gestes-infrastructure}

These gestures cover certificates, cloud-init templates, HA rules, scheduled backups, datacenter options, ISOs and pools. A gesture towards Proxmox asks for arming in production, and a deletion for the typed name.

| Tool | Effect |
|---|---|
| `import_certificate_node` | Imports a certificate and its key on a node (key never returned). |
| `accept_certificate_fingerprint` | Pins the new TLS fingerprint a datacenter presents. |
| `audit_certificate_wilco` | Writes the audit line of the interface certificate import. |
| `start_cloud_model` | Creates or refreshes a followed cloud-init template (a job). |
| `fix_cloud_template` | Fixes the cloud-init settings of a QEMU template. |
| `create_cluster_ha` | Creates an HA rule: node or resource affinity. |
| `update_cluster_ha` | Replaces an HA rule with the definition given. |
| `delete_cluster_ha` | Deletes an HA rule, its name typed. |
| `create_cluster_backup_job` | Creates a scheduled backup of the datacenter. |
| `delete_cluster_backup_job` | Deletes a scheduled backup, its id typed. |
| `run_cluster_backup_job` | Runs a scheduled backup now. |
| `change_cluster_backup_jobs` | Enables, disables, sets the storage or schedule of several backups. |
| `save_cluster_options` | Changes one group of datacenter options (fields in JSON, others kept). |
| `download_iso` | Downloads an ISO from a web address. |
| `eject_iso` | Ejects an ISO (or all) from the VM drives (a job). |
| `rename_iso` | Renames an ISO. |
| `move_iso` | Moves or copies ISOs to another storage (a job). |
| `delete_iso` | Deletes an ISO, its name typed. |
| `create_pool` | Creates a resource pool. |
| `update_pool` | Changes a pool: comment, VMs, storages (the rest kept). |
| `delete_pool` | Deletes an empty pool, its id typed. |

## Infrastructure and VM gestures {#gestes-infrastructure-vm}

This list completes the previous one: Proxmox alerts, ready-to-use templates, replication, reverse proxies, web links and Windows Defender. It also covers the snapshots kept by an update and the HA leftovers of a deleted VM.

| Tool | Effect |
|---|---|
| `enable_proxmox_alert` | Sends the native Proxmox alerts to an e-mail address. |
| `disable_proxmox_alert` | Removes the target and rule of the Proxmox alerts. |
| `review_ready_template` | Checks a ready-to-use template before preparing it (nothing created). |
| `start_ready_template` | Prepares a ready-to-use template (a job; password never returned). |
| `allow_ready_template_snippets` | Allows snippets on the storage of a node. |
| `undo_ready_template` | Deletes the VM copy the assistant made, its name typed. |
| `run_replication` | Runs a replication now. |
| `update_replication` | Changes the schedule, rate or comment of a replication. |
| `set_replication_enabled` | Switches a replication off or back on. |
| `delete_replication` | Deletes a replication, its id typed. |
| `add_reverse_proxy_config` | Declares a reverse proxy in Integrations (secret never returned). |
| `update_reverse_proxy_config` | Changes a declared reverse proxy (the rest and the secret kept). |
| `delete_reverse_proxy_config` | Removes a reverse proxy from Integrations, its name typed. |
| `read_reverse_proxy` | Reads a reverse proxy now: sites, domains, ports. |
| `add_proxy_site` | Adds a site to a reverse proxy: preview, then armed write (4451). |
| `update_proxy_site` | Changes a site written by {app}: preview, then armed write (4452). |
| `remove_proxy_site` | Removes a site written by {app}, its name typed (4453). |
| `generate_web_link` | Regenerates the web links of a Proxmox VE or PBS interface. |
| `set_guest_defender` | Turns the Windows Defender real-time protection of a VM off or back on. |
| `delete_guest_packages_snapshots` | Deletes the snapshots kept by a package update (a job). |
| `cancel_guest_packages_auto_delete` | Keeps a snapshot whose automatic deletion was planned. |
| `remove_guest_remains_ha` | Removes the HA resource left by a deleted VM, its number typed. |

## Writes: silent PBS, jobs and tasks {#ecritures-stockage-jobs}

Three needs are covered: starting a silent PBS again (Health), interrupting a job and stopping a Proxmox task.

| Tool | Effect |
|---|---|
| `power_pbs_mute_on` | Powers on a PBS that is off through its management card. |
| `restart_pbs_mute_service` | Restarts the service of a PBS through the maintenance SSH key. |
| `save_pbs_mute_card` | Declares the management card of a PBS (password never returned). |
| `cancel_job` | Stops a job: no new step starts. |
| `stop_task` | Stops a running Proxmox task. |

## Writes: Health and reports {#ecritures-sante}

Claude can record Health decisions, rerun a replication or a migration, and set the capacity plan. It also handles the log alerts, the report mail and the vulnerability mutes.

| Tool | Effect |
|---|---|
| `start_health_root_totp` | Root 2FA: refused to Claude, it is set in the app. |
| `apply_health_root_totp` | Root 2FA: refused to Claude, it is set in the app. |
| `ignore_health` | Ignores a health alert for a while. |
| `reactivate_health` | Reactivates an ignored alert. |
| `replicate_health` | Replicates VMs that cannot be relocated to another node. |
| `rerun_health` | Reruns a failed migration after its checks. |
| `save_load_capacity_plan_target` | Sets the CPU planned for a node in the capacity plan. |
| `remove_load_capacity_plan_target` | Removes the CPU planned for a node, its name typed. |
| `save_load_capacity_plan_reference` | Saves the capacity reference of a datacenter. |
| `remove_load_capacity_plan_reference` | Removes the capacity reference, datacenter name typed. |
| `preview_log_alert` | What a log alert would have caught, without saving it. |
| `create_log_alert` | Creates a log alert. |
| `update_log_alert` | Changes a log alert (the rest kept). |
| `delete_log_alert` | Deletes a log alert, its number typed. |
| `save_report_mail` | Saves the layout of the report mail. |
| `preview_report_mail` | Subject and text of the report mail, without sending it. |
| `values_report_mail` | Value of each keyword of the report mail. |
| `test_report_mail` | Sends the report mail once, right now. |
| `ignore_report_pra_risk` | Accepts a VM of the DR report as a known risk. |
| `mute_vulnerability` | Mutes a vulnerability or a package until its review. |
| `unmute_vulnerability` | Lifts a mute. |

## Writes: Lab {#ecritures-labo}

The first tools act on an environment: reset to the clean state, snapshots, extension and options. Its name or its id goes in the `environment` parameter. The others administer the lab: settings, template access, models, quotas and extension requests.

| Tool | Effect |
|---|---|
| `reset_lab` | Brings a lab environment back to its clean state, its name typed. |
| `promote_lab` | Keeps the current state of an environment as its new clean state. |
| `create_lab_snapshot` | Takes a personal snapshot of an environment. |
| `restore_lab_snapshot` | Returns to a personal snapshot, its name typed. |
| `delete_lab_snapshot` | Deletes a personal snapshot, its name typed. |
| `request_lab_extension` | Asks the administrators for an extension, reason required. |
| `skip_lab_shutdown` | 'Not tonight': skips tonight's shutdown. |
| `set_lab_options` | Evening shutdown and night reset to the clean state. |
| `set_lab_note` | Note of an environment (why, ticket). |
| `save_lab_admin_settings` | Changes the lab settings, the rest kept. |
| `add_lab_admin_template_access` | Opens a template to a person, a group or everyone. |
| `remove_lab_admin_template_access` | Removes an access line, the template name typed. |
| `remove_lab_admin_template` | Removes a template from the lab, its name typed. |
| `create_lab_admin_model` | Creates an environment model (several VMs). |
| `update_lab_admin_model` | Changes an environment model, the rest kept. |
| `delete_lab_admin_model` | Deletes a model, its name typed. |
| `save_lab_admin_quotas` | Sets the lab quota of a role, the other roles kept. |
| `grant_lab_extension` | Grants an extension request. |
| `refuse_lab_extension` | Refuses an extension request, reason required. |

## Writes: settings and common {#ecritures-reglages-commun}

This area covers the notifications, the probes, the trash and the webhooks. Claude reads the list of your SSH keys, but adding and removing them is only done in My account.

| Tool | Effect |
|---|---|
| `save_notification_rule` | Notification rule of an event, the rest kept. |
| `set_notification_silence` | Silences a datacenter's notifications (1 h, 4 h, until 8 am). |
| `clear_notification_silence` | Restores a datacenter's notifications. |
| `set_probe_paused` | Pauses a probe or resumes it. |
| `set_probe_vm_paused` | Pauses or resumes the probes of a VM. |
| `set_probe_alerts` | Where the alerts of a client's probes go. |
| `write_probe_config` | Writes the probe file on the Gatus Docker host. |
| `migrate_probe` | Writes Uptime Kuma probes into Gatus. |
| `restore_trash` | Puts a trash item back in place. |
| `erase_trash` | Erases a trash item for good, its name typed. |
| `empty_trash` | Empties the trash: preview, then its id to erase. |
| `add_webhook` | Declares a webhook (address and secret never returned). |
| `update_webhook` | Changes a webhook, the rest kept (address and secret included). Another address needs the secret again. |
| `delete_webhook` | Deletes a webhook, its name typed. |
| `test_webhook_new` | Sends a test to a webhook not saved yet. |
| `test_webhook` | Sends a test to a saved webhook. |

## Sensitive gestures: storage and Ceph {#gestes-stockage-ceph}

These gestures change the datacenter storages and Ceph. They are armed in production, and ask for the typed name to remove, prune or wipe. Passwords are never returned.

| Tool | Effect |
|---|---|
| `add_storage` | Adds a storage to the whole cluster, then checks it on each node. |
| `add_storage_with_key` | Always refused: the key Proxmox generates never goes through Claude. |
| `cifs_storage_shares` | Lists the shares of an SMB server (password never returned). |
| `edit_storage` | Changes the contents, nodes, state or retention of a storage. |
| `remove_storage` | Removes a storage from Proxmox (data kept), its name typed. |
| `purge_storage` | Prunes a storage by its rule: preview, then its id. |
| `apply_ceph_pg` | Writes the PG count proposed for a pool. |
| `set_ceph_autoscale` | Sets the autoscaler of a pool. |
| `set_ceph_pause` | Pauses or resumes Ceph, or sets or removes one flag. |
| `edit_ceph_pool` | Changes the copies, minimum, target ratio or autoscaler of a pool. |
| `set_ceph_quota` | Sets or removes the size quota of a pool. |
| `create_ceph_pool` | Creates a Ceph pool and its storage. |
| `list_ceph_crush_rules` | Lists the CRUSH rules in plain words, with their pools. |
| `create_ceph_crush_rule` | Creates a replicated CRUSH rule (preview then previewId). |
| `delete_ceph_crush_rule` | Deletes an unused CRUSH rule (preview then previewId). |
| `create_ceph_fs` | Creates a CephFS, its metadata servers and its storage. |
| `scrub_ceph` | Starts a deep scrub of a PG or a pool. |
| `repair_ceph_pg` | Repairs a damaged PG. |
| `restart_ceph_osd` | Restarts an OSD (noout during the gesture). |
| `stop_ceph_osd` | Stops an OSD, when Ceph says it is safe. |
| `start_ceph_osd` | Starts a stopped OSD. |
| `add_ceph_osds` | Creates one OSD per chosen free disk. |
| `recreate_ceph_osd` | Recreates an OSD on its disk. |
| `remove_ceph_osd` | Removes an OSD for good, its name typed. |
| `wipe_ceph_orphan` | Wipes the disk of an orphan OSD, its name typed. |
| `unblock_ceph` | Unblocks and restarts a stopped OSD or a monitor out of quorum. |
| `start_ceph` | Sets up Ceph: install, monitors, managers, OSD, pool. |
| `clean_ceph_alerts` | Archives recent crashes and mutes past events. |
| `repair_ceph` | Repairs a Ceph consistency issue. |
| `sites_ceph` | Puts the nodes in their sites and spreads the copies. |
| `align_ceph` | Aligns the Ceph version of a node that lags behind. |
| `restart_ceph_node` | Restarts the Ceph daemons of a node one by one, each when Ceph agrees. |

## Sensitive writes: PBS {#ecritures-pbs}

Here you will find the PBS servers, their datastores, groups, backups, jobs and remotes. In production, the PBS is what must be armed. Adding, removing or testing a server only writes in {app}.

| Tool | Effect |
|---|---|
| `create_pbs` | Adds a PBS server, connection tested (secret never returned). |
| `update_pbs` | Edits a PBS server, the rest kept; in production, its connection and leaving production are armed. |
| `delete_pbs` | Removes a PBS server from {app}, its name typed. |
| `test_pbs` | Tests a PBS connection without saving it. |
| `power_pbs` | Reboots or shuts down a PBS, its name typed. |
| `upgrade_pbs` | Updates the packages of a PBS through the SSH key: a job. |
| `garbage_pbs_collect` | Cleans a datastore now. |
| `verify_pbs` | Verifies the backups of a datastore. |
| `prune_pbs` | Runs the scheduled prunes of a datastore: preview, then its id. |
| `run_pbs_groups` | Deletes, verifies, prunes, protects or gives back groups: a job. To delete, a first call returns what each group holds. |
| `run_pbs_snapshot` | Deletes, protects or notes one backup of a group. |
| `create_pbs_namespace` | Creates a namespace in a datastore. |
| `create_pbs_datastore` | Creates a datastore (folder, or disk formatted with its name typed). |
| `save_pbs_job` | Creates or edits a sync, prune or verify job. |
| `delete_pbs_job` | Deletes a PBS job, its id typed. |
| `run_pbs_job` | Runs a PBS job now. |
| `preview_pbs_prune_job` | What a prune would remove, nothing written. |
| `add_pbs_remote` | Adds a remote to the PBS (secret never returned). |
| `delete_pbs_remote` | Removes a remote, its name typed. |
| `create_pbs_sync_pair` | Syncs two PBS known to {app}, both armed. |

## Sensitive writes: restores {#ecritures-restaurations}

To get data back: the files of a PBS backup, the restore to a new VM and the backups of a VM outside PBS. In production, the datacenter is what must be armed.

| Tool | Effect |
|---|---|
| `list_backup_file` | Content of a folder of a PBS backup of a VM. |
| `get_backup_file_search` | Searches a name in a PBS backup of a VM. |
| `get_backup_file_access` | Rights the token lacks to browse these backups. |
| `restore_backup_file` | Puts a file back into the VM; Replace: name typed. |
| `restore_backup_restore` | Restores a NAS archive to a new VM. |
| `restore_pbs_restore` | Restores a PBS backup to a new VM. |
| `test_pbs_restore` | Tests the restore of a group in a temporary VM: a job. |
| `update_guest_backup_volumes` | Note and protection of a backup outside PBS, the rest kept. |
| `delete_guest_backup_volumes` | Deletes a backup outside PBS, the VM name typed. |

## Sensitive gestures: firewall {#gestes-pare-feu}

These gestures set the firewall of the datacenter, the nodes, the groups and the VNets. They are armed in production, and a deletion asks for the typed name. The automatic firewall rollback stays on.

| Tool | Effect |
|---|---|
| `set_firewall_options` | Turns the datacenter firewall on or off, sets its policies. |
| `add_firewall_rule` | Adds a rule to the datacenter firewall. |
| `update_firewall_rule` | Changes or moves a datacenter rule, the rest kept. |
| `delete_firewall_rule` | Deletes a datacenter rule, its name typed. |
| `add_firewall_ceph_rule` | Opens Ceph from the cluster network. |
| `add_firewall_access_rules` | Adds the missing {app} access rules (8006, 22). |
| `add_firewall_ip_set` | Creates an address list. |
| `delete_firewall_ip_set` | Deletes an address list, its name typed. |
| `add_firewall_ip_set_entry` | Adds an address to a list. |
| `delete_firewall_ip_set_entry` | Removes an address from a list, the address typed. |
| `add_firewall_alias` | Adds an alias. |
| `update_firewall_alias` | Changes the address or comment of an alias. |
| `delete_firewall_alias` | Deletes an alias, its name typed. |
| `set_firewall_node_options` | Sets a node firewall: on, nftables, log. |
| `add_firewall_node_rule` | Adds a rule to a node firewall. |
| `update_firewall_node_rule` | Changes or moves a node rule, the rest kept. |
| `delete_firewall_node_rule` | Deletes a node rule, the node name typed. |
| `add_firewall_node_access_rules` | Adds the missing {app} access rules to a node. |
| `add_firewall_group` | Creates a security group. |
| `update_firewall_group` | Changes the comment of a security group. |
| `delete_firewall_group` | Deletes a security group, its name typed. |
| `add_firewall_group_rule` | Adds a rule to a security group. |
| `update_firewall_group_rule` | Changes or moves a group rule, the rest kept. |
| `delete_firewall_group_rule` | Deletes a group rule, the group name typed. |
| `set_firewall_vnet_options` | Sets a VNet firewall: on, policy, log. |
| `add_firewall_vnet_rule` | Adds a forwarding rule to a VNet. |
| `update_firewall_vnet_rule` | Changes or moves a VNet rule, the rest kept. |
| `delete_firewall_vnet_rule` | Deletes a VNet rule, the VNet name typed. |
| `create_firewall_profile` | Creates a firewall profile, nothing sent to Proxmox. |
| `add_network_access_firewall` | Saves the access of a network report firewall. |
| `update_network_access_firewall` | Changes a firewall access, the secret kept. |
| `delete_network_access_firewall` | Deletes a firewall access, its name typed. |
| `read_network_access_firewall` | Reads the tunnels of a firewall now. |
| `add_network_access_unifi` | Saves a UniFi controller. |
| `update_network_access_unifi` | Changes a UniFi controller, the key kept. |
| `delete_network_access_unifi` | Deletes a UniFi controller, its name typed. |
| `read_network_access_unifi` | Reads a UniFi controller now. |

## Sensitive gestures: in bulk and Tools {#sensibles-masse}

This area mirrors the bulk bar of the Inventory, CPU and RAM in bulk, the tools and the updates of a node. A bulk gesture first returns the preview and its `previewId`. It names the VMs and only counts those outside your rights. It only acts with that `previewId`, under the arming of each VM.

| Tool | Effect |
|---|---|
| `get_guests_delete_plan` | What deleting these VMs would do (blockers, PBS backups). |
| `get_guests_protected` | Among these VMs, those whose protection is set. |
| `get_guests_bulk_migration_plan` | Plan of a bulk migration: targets, RAM, verdict per VM. |
| `bulk_guests_power` | Same power action on several VMs, result VM by VM. |
| `bulk_guests_power_job` | Same power action on several VMs, as one job. |
| `bulk_guests_ha` | HA of several VMs (add, ignored, disabled, remove), VM by VM. |
| `bulk_guests_ha_job` | HA of several VMs, as one job. |
| `bulk_guests_snapshot_rollback_job` | Rolls each VM back to its last snapshot, the text typed. |
| `bulk_guests_snapshot_rollback_delete_job` | Rolls back to the last snapshot then deletes it, the text typed. |
| `bulk_guests_snapshot_delete_job` | Deletes the last snapshot of each VM, the text typed. |
| `bulk_guests_protection_job` | Sets or removes the protection of several VMs, as one job. |
| `bulk_guests_agent_job` | Turns on the QEMU agent of several VMs, as one job. |
| `bulk_guests_migrate` | Migrates several VMs to one node, as one job. |
| `bulk_guests_backup` | Backs up several VMs now to one storage. |
| `bulk_guests_ram_reduction` | Reduces the RAM of several VMs (Health, "Reduce the RAM"). |
| `preview_cpu_bulk` | Preview of the CPU in bulk, VM by VM, and its `previewId`. |
| `apply_cpu_bulk` | Changes the CPU of several VMs, as one job. |
| `apply_ram_reclaim` | Frees the host RAM for several VMs, as one job. |
| `apply_tool` | Applies a tool (onboot, ha, ostype, evacuation, return, relaunch by migration) as one job. In production, the grant names the tool: a grant for onboot does not serve evacuate on the same VMs. |
| `refresh_tool_updates` | Reads the updates of a node again (`apt update`). |

## Sensitive gestures: job steps and planner {#sensibles-jobs}

These tools manage the schedules of the action planner and answer the steps of a job (maintenance, tools). The arming asked for is that of the job's datacenter.

| Tool | Effect |
|---|---|
| `create_planner` | Creates a schedule of the planner (API JSON). |
| `update_planner` | Replaces a schedule with the JSON given. |
| `delete_planner` | Deletes a schedule, its name typed. |
| `pause_planner` | Pauses a schedule. |
| `resume_planner` | Resumes a paused schedule. |
| `resolve_job_manual` | Answers a step that waits for a person (done, skipped, choice). |
| `pass_job_step` | Skips a step of a job that allows it. |
| `continue_job` | Continues a job stopped on a failed part. |
| `retry_job_phase` | Retries the failed part of a job. |
| `retry_job_step` | Runs the failed step of a job again. |

## Sensitive gestures: network and SDN {#gestes-reseau-sdn}

The corosync links, the node network, the aligned names, the SDN and the Network report are changed here. The gestures are armed in production, with the object and the value named. Removing asks for the typed name.

| Tool | Effect |
|---|---|
| `edit_corosync_link` | Changes corosync link 1 to 7, one node at a time; cluster name typed. |
| `remove_corosync_link` | Removes corosync link 1 to 7; cluster name typed. |
| `apply_network_alignment` | Renames minority bridges, one node at a time: a job. |
| `save_node_network` | Creates or changes a bridge, bond or VLAN of a node, as pending. |
| `delete_node_network` | Removes a node interface, as pending; its name typed. |
| `cancel_node_network` | Cancels the pending network of a node. |
| `apply_node_network` | Applies the network of a node with automatic rollback. |
| `keep_node_network` | Keeps the applied network of a node. |
| `revert_node_network` | Puts back the old network of a node at once. |
| `add_network_device` | Declares a device of the Network report (in {app} only). |
| `update_network_device` | Changes a device of the Network report, the rest kept. |
| `delete_network_device` | Deletes a device of the Network report; its name typed. |
| `add_network_tunnel` | Declares an IPsec tunnel of the Network report. |
| `update_network_tunnel` | Changes a declared tunnel, the rest kept. |
| `delete_network_tunnel` | Deletes a declared tunnel; its name typed. |
| `save_network_vlan` | Names a VLAN of a datacenter and gives it a color. |
| `create_sdn_zone` | Creates an SDN zone, as pending. |
| `update_sdn_zone` | Changes an SDN zone, the rest kept, as pending. |
| `delete_sdn_zone` | Deletes an SDN zone without VNet; its name typed. |
| `create_sdn_vnet` | Creates a VNet in a zone, as pending. |
| `update_sdn_vnet` | Changes a VNet, the rest kept, as pending. |
| `delete_sdn_vnet` | Deletes a VNet without subnet; its name typed. |
| `create_sdn_subnet` | Creates a subnet of a VNet, as pending. |
| `update_sdn_subnet` | Changes a subnet, the rest kept, as pending. |
| `reserve_sdn_ip` | Reserves an address in the IPAM of a VNet. |
| `release_sdn_ip` | Releases an address reserved by hand. |
| `apply_sdn` | Applies the pending changes: preview then `previewId`, a job. |
| `rollback_sdn` | Cancels the pending changes; datacenter name typed. |
| `create_sdn_vnet_job` | New VNet in one job: zone, VNet, subnet, applied. |

## Sensitive gestures: node maintenance {#sensibles-maintenance}

Claude can run the maintenance of a node or of the whole cluster, start a Helper-Scripts script and copy the host. These gestures are armed in production, and the preview with its `previewId` comes before the start.

| Tool | Effect |
|---|---|
| `launch_helper_script` | Creates a container with a Helper-Scripts script run as root on the node. |
| `backup_host_backup` | Backs up the host configuration to the PBS, right now. |
| `restore_host_backup` | Puts a host copy alongside on the node, its name typed. |
| `start_maintenance` | Starts the maintenance of a node after its preview. |
| `resume_maintenance` | Resumes a maintenance stopped before its end. |
| `schedule_maintenance` | Schedules the maintenance of a node at a given time. |
| `dismiss_maintenance_return` | Leaves the evacuated VMs where they are. |
| `start_maintenance_cluster` | Updates the whole cluster, server after server, after its plan. |
| `set_maintenance_ha_migrate_policy` | Sets the HA shutdown policy to « migrate ». |
| `cancel_maintenance_schedule` | Cancels a scheduled maintenance. |

## Sensitive gestures: power, cluster and management cards {#sensibles-courant}

These gestures touch the certificates and the SSH script of all nodes, the full shutdown of the cluster and the management card of a node. They are armed in production, and a shutdown asks for the typed name.

| Tool | Effect |
|---|---|
| `start_cluster_node_certificates` | Renews the certificates of the nodes, one after the other. |
| `start_cluster_node_scripts` | Updates the SSH script and removes the banner on the nodes. |
| `shutdown_cluster_power` | Shuts down the whole cluster in order, the datacenter name typed. |
| `start_cluster_power` | Starts the cluster again and restarts the kept VMs. |
| `forget_cluster_power` | Forgets the kept full shutdown. |
| `save_node_hardware_card` | Saves the management card of a node (password never returned). |
| `test_node_hardware_card` | Reads a management card without saving anything. |
| `power_node_hardware_on` | Powers on a node that is off through its card. |
| `power_node_hardware_off` | Cleanly shuts down a node through its card, its name typed. |
| `power_node_hardware_cycle` | Force-restarts a frozen node, its name typed. |
| `update_node_hardware_firmware` | Updates the firmwares of a node through its card. |

## Sensitive gestures: nodes {#sensibles-noeuds}

Here you will find the mapping, adding and removing a node, its settings, its SSH key and its tuning. These gestures are armed in production, and a removal asks for the typed name. The root password is never returned.

| Tool | Effect |
|---|---|
| `create_node_device_mapping` | Creates a PCI or USB mapping of the datacenter, one device per node. |
| `preview_node_join` | Checks before adding a node, nothing changes. |
| `join_node_join` | Adds the node to the cluster (pvecm add over the SSH key), one job; asks for its SSH fingerprint, compared by a person. |
| `resume_node_join` | Resumes an add stopped after the node entered the cluster. |
| `fix_node_onboarding` | Fixes a check of the new host over the SSH key. |
| `remove_node_removal` | Removes a node from the cluster in one job, its name typed. Dead node that nothing shows as off: `poweredOff`, once the person checked it. |
| `fix_node_setting` | Sets the repositories, NTP or DNS of a node like the others. |
| `create_node_ssh_key` | Creates the maintenance SSH key (the private one stays in {app}). |
| `delete_node_ssh_key` | Deletes the key and the fingerprints, its fingerprint typed. |
| `forget_node_ssh_host` | Forgets the pinned fingerprint of a reinstalled node or PBS. |
| `test_node_ssh` | Tries the key on a node or PBS, nothing changes. |
| `update_node_ssh_script` | Replaces the maintenance script of a node or PBS. |
| `start_node_ssh_script_pbs` | Runs the script and removes the banner of a PBS, one job. |
| `set_node_tuning_governor` | Sets the CPU governor of a node and remembers it. |
| `remove_node_tuning_nag` | Removes the subscription banner of a node. |
| `remove_node_tuning_pbs_nag` | Removes the subscription banner of a PBS. |

## Sensitive gestures: VM secrets {#sensibles-secrets-vm}

This area is about cloud-init, the team keys, the commands in the VM and the logs. The gestures are armed in production. A password is never returned, and secrets are masked.

| Tool | Effect |
|---|---|
| `get_cloud_init` | Cloud-init of a VM, password "set" or not only. |
| `get_cloud_init_network` | Free addresses of the VNet of a card. |
| `get_cloud_init_user_data` | Free user-data file of the VM, without its content. |
| `get_cloud_init_dump` | Configuration generated by Proxmox, secrets masked. |
| `set_cloud_init` | Changes the cloud-init of a VM, the rest kept, then regenerates. |
| `regenerate_cloud_init` | Regenerates the cloud-init image of a VM. |
| `list_cloud_init_keys` | Public SSH keys of the team. |
| `add_cloud_init_key` | Adds a public key of the team. |
| `set_cloud_init_key_default` | Ticks a team key by default, or not. |
| `delete_cloud_init_key` | Removes a team key, its name typed. |
| `run_ai_command` | Runs a read command proposed by the AI. |
| `get_guest_command_limits` | Limits of a command in the VM. |
| `probe_guest_command_docker_key` | Says whether the Docker key can go through the guest agent, or why not. |
| `install_guest_command_docker_key` | Installs the Docker key of {app} through the guest agent, at the host's level (`level` to change it). |
| `get_guest_errors` | Last errors of the VM journal, secrets masked. |
| `get_logs` | Logs of the nodes, VMs and containers of my scope. |
| `get_logs_progress` | Progress of a log read. |
| `get_logs_context` | Twenty lines before and after a log line. |
| `get_logs_alerts` | Pattern alerts of the logs and their firings. |

## Sensitive gestures: Docker {#gestes-docker}

Claude acts on the Docker hosts, their stacks and their containers. Connecting a host asks for no arming, as on the screen. The gestures on stacks and containers are armed in production, and the request names them. Deleting, forgetting or reverting asks for the typed name. Logs and terminal stay on the screen.

| Tool | Effect |
|---|---|
| `key_docker` | Creates the Docker key of {app} once; returns its public key and fingerprint. |
| `save_docker_host` | Connects a VM as Docker host (or changes its connection), then tries it. |
| `try_docker_host` | Tries a Docker connection without keeping it (version, stacks, fingerprint). |
| `test_docker_host` | Tests the saved connection of a Docker host. |
| `forget_docker_host` | Forgets the connection of a Docker host; VM name typed, armed in production. |
| `bulk_docker_host_power` | Starts, stops or restarts containers: preview then `previewId`. |
| `change_docker_host` | Updates or removes a stack or container; name typed to remove. |
| `bulk_docker_host_change` | Updates or removes containers: preview, `previewId`, number typed. |
| `create_docker_host_stack` | Creates a stack (compose.yaml, .env) and starts it in a job. |
| `compose_docker_host_url` | Reads a compose.yaml at an http(s) address, writes nothing. |
| `save_docker_host_files` | Saves compose.yaml and .env of a stack, omitted file kept. |
| `apply_docker_host` | Saves and applies a stack: images pulled, services restarted. |
| `revert_docker_host` | Goes back to the images before the last update; name typed. |
| `clean_docker_host` | Removes untagged images and build cache, never volumes. |
| `copy_docker_host_stack` | Recreates on this host a stack of another host, original kept. |

## Sensitive gestures: datacenters {#gestes-datacenters}

Adding, editing or removing a datacenter is done in {app} only. Changing the connection of a production datacenter, taking it out of production or removing it asks for arming. The token secret can be written but not read back. The address of the application can only be changed on the screen.

| Tool | Effect |
|---|---|
| `create_datacenter` | Adds a datacenter after a connection test; secret never returned. Refused if another {app} acted there recently: add it in the interface. |
| `update_datacenter` | Edits a datacenter, the rest kept; in production, its connection and leaving production are armed. |
| `set_datacenter_color` | Picks the color of a datacenter in the palette. |
| `delete_datacenter` | Removes a datacenter from {app} (nothing in Proxmox); its name typed. |
| `test_datacenter` | Tests a Proxmox connection without saving it. |
| `start_datacenter_token_rights` | Starts « Check the rights » of the token of a datacenter. |
| `test_public_address` | Tests an address of the application from the server, without changing it. |

## Rights, directory and sign-in rights {#lectures-droits}

Claude reads the Permissions page if you have the “Permissions and accounts” function on everything. A key limited to object groups cannot read it. Nothing is written here: accounts, profiles, assignments, groups, access requests, mandates and arming stay with people.

| Tool | Effect |
|---|---|
| `get_accounts_users` | Local accounts: login, name, mail, active, password set or to change. |
| `get_rights_groups` | Groups of people, their members and the linked directory group. |
| `get_rights_roles` | Built-in then custom profiles, their functions and assignments. |
| `get_rights_role_notifications` | Default notifications of a profile, per family and channel. |
| `get_rights_datacenters` | Datacenters to choose for a scope (Proxmox not read). |
| `get_rights_clients` | Clients of the register to choose for a « client » scope. |
| `get_rights_scope_options` | Pools and VMs of a datacenter, for a pool or VM scope. |
| `get_rights_assignments` | Who has which profile, on which scope. |
| `get_rights_admin_revocations` | Access requests waiting for another admin, read-only. |
| `get_rights_access` | Effective rights of a person or a group. |
| `get_rights_explanation` | What a person can do, per datacenter, with the reason. |
| `get_rights_suggestions` | Storages, networks and ISOs suggested for a pool of VMs. |
| `list_object_groups` | Object groups, those of the datacenters first. |
| `get_object_group` | One object group, its objects not found marked. |
| `get_object_group_holders` | For each object group: who holds it (person, group, key), their role and through which group. |
| `preview_object_group_change` | « What it changes » for an object group, nothing saved. |
| `preview_object_group_delete` | Before deleting an object group: named refusal or losses. |
| `get_object_usage` | « Where is it used? »: groups, people and keys that reach it. |
| `search_objects` | Inventory objects by name and kind, for a group. |
| `get_sign_in_rights_people` | People who came by OpenID or the directory, and their groups. |
| `get_sign_in_rights_linked_groups` | Groups linked to a profile and a scope. |
| `get_sign_in_rights_directory_counts` | Members of each linked Entra ID group, counted in Graph. |
| `get_sign_in_rights_directory_members` | Members of a linked group: came or not, profiles obtained. |
| `get_sign_in_rights_search` | Searches a group by name (Entra ID, directory, already seen). |
| `preview_sign_in_rights_change` | People touched if a linked group changes profile. |
| `preview_sign_in_rights_link` | People touched if a group is linked. |
| `preview_sign_in_rights` | « Test an account »: what it would get at its sign-in. |

## Sensitive gestures: settings and integrations {#sensibles-reglages}

This area covers the AI key, the configuration export, Grafana, the integrations, Loki, the settings and the Prometheus collection. Nothing goes to Proxmox, so there is no arming. A secret given never comes back.

| Tool | Effect |
|---|---|
| `get_ai_key` | Says where the AI API key comes from (settings, server, demo, none), never the key. |
| `set_ai_key` | Saves the AI API key, encrypted; audited without it. |
| `delete_ai_key` | Removes the AI API key typed in the settings; « Claude » typed. |
| `get_configuration_transfer` | Parts of an export and their line counts. |
| `export_configuration_transfer` | Exports the chosen parts as a .zip (base 64), without secrets or database. |
| `verify_configuration_transfer` | Checks an export file part by part, writing nothing. |
| `get_configuration_transfer_demo` | Says whether the demo package can be loaded. |
| `load_configuration_transfer_demo` | Loads the demo package (demo only, database with no datacenter). |
| `get_grafana` | Grafana state: set up, token stored or not, dashboards and last push. |
| `set_grafana_token` | Stores the Grafana token in the vault; audited without it. |
| `test_grafana` | Tests Grafana and says which dashboards were changed there. |
| `push_grafana` | Pushes the provided dashboards into Grafana, replacing those there. |
| `list_integrations` | Settings of each integration; a secret only as « set » or not. |
| `save_integration` | Saves an integration, the rest kept (secret included). |
| `test_integration` | Tests an integration (mail, Teams, Odoo, connector) without saving. |
| `get_loki` | Loki state: set up, secret stored or not. |
| `set_loki_secret` | Stores the Loki password or token in the vault; audited without it. |
| `test_loki` | Tests the Loki connection with the settings in use. |
| `list_pilotage_settings` | Settings of the steering group, value, default and bounds. |
| `set_pilotage_setting` | Changes a setting of the steering group; returns the value before. |
| `reset_pilotage_setting` | Resets a setting of the steering group; returns the value before. |
| `get_prometheus_collect` | State of the Prometheus collect, never the token. |
| `delete_prometheus_collect` | Revokes the Prometheus collect token; « Prometheus » typed. |
| `list_settings` | Settings of the Settings page, filtered by group. |
| `set_setting` | Changes a setting (not security nor address); returns the value before. |
| `reset_setting` | Resets a setting (not security); returns the value before. |

## Sensitive gestures: clients and partners {#sensibles-clients}

These gestures cover a client's page, its deployment, the catalog, the registry, the detected clients, the network and the partners. Arming is that of the screen: the client for its page, the datacenter for a takeover or the network. A key never creates nor removes the portal account.

| Tool | Effect |
|---|---|
| `run_client_action` | Runs a big button of the client page (relaunch, restart, stop, start all). |
| `check_client_check` | Runs the check of a client, then reads it again. |
| `launch_client_operation` | Runs a catalog operation on a client (values never returned). |
| `stop_client_operation_run` | Asks to stop a task started on a client. |
| `destroy_client_operation` | Destroys the environment of a client, its code typed and the reason given. |
| `power_client` | Starts, restarts or cleanly shuts down a VM of the pool of a client. |
| `deploy_client_deploy` | Deploys a new client after its plan and its `previewId`. |
| `retry_client_deploy` | Retries a failed deployment. |
| `abandon_client_deploy` | Abandons a failed deployment, the code typed. |
| `create_client_catalog` | Adds an operation to the catalog. |
| `import_client_catalog` | Adds the operations proposed by Semaphore templates. |
| `update_client_catalog` | Edits a catalog operation. |
| `import_client_registry` | Imports the pools of a clients datacenter as sheets. |
| `import_client_registry_semaphore` | Imports Semaphore environments as sheets. |
| `create_client_registry` | Adds a sheet by hand, its pool checked. |
| `update_client_registry` | Edits a sheet, what is not given kept. |
| `set_client_registry_active` | Activates or deactivates a client. |
| `create_client_registry_semaphore_environment` | Gives its Semaphore environment to a sheet without one. |
| `delete_client_registry` | Deletes the sheet of a never deployed client, its name typed. |
| `list_detected_clients` | Lists the clients detected on the clients datacenters. |
| `take_over_detected_client` | Takes over a detected client: its sheet only. |
| `get_client_environment` | Reads the network of a client: VLANs, OpenTofu state, gaps. |
| `get_client_portal_account` | Reads the portal account of a client, never a password. |
| `get_client_network_setup` | Reads what composing an environment needs. |
| `get_client_network_plan` | Computes the network of a new client, writing nothing. |
| `deploy_client_network` | Deploys the network of a new client by OpenTofu, code-NN (code and client number) typed. |
| `create_partner` | Adds a partner to the registry. |
| `update_partner` | Edits a partner. |
| `attach_partner` | Attaches clients to a partner. |
| `detach_partner` | Detaches a client from a partner. |
| `delete_partner` | Deletes a partner without client, its code typed. |
| `set_partner_servers` | Sorts the machines of a client (environment and role). |

## Major upgrade, mandates, Health, planner and packages {#trous}

Here you will find the functions that arrived last, including both major upgrades.

- **Upgrade of a node**: read the state, “Confirm”, then start. This needs the preview and its `previewId`, the datacenter name typed and the arming of the named node.
- **Upgrade of a Debian VM**: read the offer and the checks, then start it under arming, with the name typed. The start takes a snapshot, updates the packages and reboots the VM.

| Tool | Effect |
|---|---|
| `get_node_major_upgrade` | Reads the state of a node upgrade: versions, prerequisites, pve8to9, third-party repositories, validation. |
| `validate_node_major_upgrade` | « Validate » the upgrade of a node, required before starting it; nothing is written. |
| `start_node_major_upgrade` | Starts the upgrade of a node: the state and its `previewId`, then the datacenter name typed. |
| `get_guest_dist_upgrade_offer` | Tells whether a VM can move to the next Debian release. |
| `get_guest_dist_upgrade` | Reads the upgrade checks of a VM, its third-party repositories and what blocks. |
| `start_guest_dist_upgrade` | Upgrades a Debian VM to the next release (snapshot first), the VM name typed. |
| `list_key_mandates` | Lists the mandates of the calling key, never another one's. |
| `get_health_fix_rows` | Diagnoses the items of a Health block in one call. |
| `run_planner_now` | Runs a schedule right now, its name typed. |
| `list_app_packages` | Lists the application packages, withdrawn ones included. |
| `add_app_package` | Registers an application package (address and SHA-256), nothing is installed. |
| `verify_app_package` | Checks the sum of a package again: matching, it is offered again; different, it is withdrawn. |

## App templates {#modeles-applications}

Claude lists and runs the [app templates](modeles-applications.md) that are open to you. The key right **Apps (templates)** must be ticked on purpose, and arming is requested per template. It cannot create, edit or read a template.

| Tool | Effect |
|---|---|
| `list_app_templates` | Templates the key may run: key, name, source kind, parameters and secrets by name, never the lines. |
| `install_app_template` | Installs an app in a VM from a template (job Checks, Source, Install, Cleanup), waits for its end; refused under production arming by passkey. |
