# MCP server tools {#changelog}

This page says what each tool of the MCP server returns, area by area. Read it to understand an answer from Claude or to write an automation. What each tool does is in [Claude's tools by area](mcp-outils.md).

The MCP server version is the application's: it is the `serverInfo.version` field of the `initialize` response, visible in the page [{app} through Claude (MCP)](labo-mcp.md).

> Tools removed since: `delete_my_ssh_key` and `add_my_ssh_key` (no tool manages personal SSH keys any more), `install_docker_host_key` (replaced by `install_guest_command_docker_key` and `key_docker`).

## At a glance {#en-resume}

- **[Common rules](#regles-communes)**: know what applies to every tool, for reads and for writes.
- **[Closed functions](#fonctions-fermees-aux-cles)**: understand why a tool is hidden.
- **[Reads](#lectures-des-vm-et-ct)**: see the shape of the answers and what is masked.
- **[Writes](#ecritures-des-vm-et-ct)**: change a VM, the storage, the Lab or the settings.
- **[Sensitive gestures](#gestes-sensibles-stockage-et-ceph)**: know the name to type and the arming requested.

## Common rules {#regles-communes}

These rules apply to every tool on the page. Each section then only gives what is specific to it.

- **Reads**: the answer has one `Key: value` line per object or per fact, and one `- …` line per list item.
- **Secrets**: no tool returns a secret (token, password, private key). It reads “set / not set”, or `***` in place of the value.
- **Writes**: a tool has the same rights, the same key limit, the same rate and the same audit as the screen action. Every refusal leaves a trace.
- **Arming**: in production, the first call of an armed gesture does nothing. It returns the link of the request, which names the object and the wanted value. A person allows it with their passkey.
- **Typed name**: a destructive gesture needs `confirmName`, the exact name typed by the person. It is checked before any call.
- **Firewall rules**: changing or deleting a rule needs `digest`, the version returned when the list is read. The tool refuses if the list has changed since.
- **Preview**: a bulk gesture, a maintenance or a deployment first returns a preview and its `previewId`, then only acts with it.

## Functions closed to keys {#fonctions-fermees-aux-cles}

The API refuses some functions to every key, such as accounts and rights. Here is what Claude receives in that case.

| Case | Returns |
|---|---|
| Tool of a function the API refuses to every key (accounts, rights, keys) | Hidden from the list; called anyway, the API's refusal word for word (for example `A key does not manage accounts, roles or passwords: use the interface.`). |
| `why_hidden` on such a tool | `<tool> is hidden: the API refuses this action to every key.` followed by the API's refusal. |

## Infrastructure reads {#lectures-de-linfrastructure}

These tools read the datacenters, the inventory and the map. Details in [Claude's tools by area](mcp-outils.md#infrastructure).

## VM and CT reads {#lectures-des-vm-et-ct}

These tools read the page of a VM or a container. Details in [Claude's tools by area](mcp-outils.md#vm-et-ct).

Of a stack's `.env` file, only the variable names are returned. The VMs of a bulk action go through the same scope as the API.

## Storage, Ceph and PBS reads {#lectures-du-stockage-de-ceph-et-de-pbs}

Here you will find RAM reclaim, relocations, backups, Ceph and the PBS servers. Details in [Claude's tools by area](mcp-outils.md#stockage).

- `check_relocation` takes the cards as text (`cards`, `VM number, card key, arrival network, address`), and the arrival numbers too (`numbers`, `source:target` or `source:auto`).
- `get_relocation_plan` and `check_relocation` check the “VM migration” function on each VM given.

| Tool | Returns |
|---|---|
| `get_ram_reclaim_analyse`, `get_ram_reclaim_node_summary`, `get_ram_reclaim_progress` | The analysis, the summary of a node and the progress of a RAM reclaim. |
| `get_relocation_plan`, `check_relocation`, `get_relocation_by_job`, `get_relocation_kept` | Plan, verdict of the addresses, moves of a job and kept VMs. |
| `get_backup_restore_options`, `get_backup_storage`, `get_datacenter_backup` | Choices to restore a file, backup storages, backups per VM. |
| `get_ceph_datacenters`, `get_ceph_pause`, `get_ceph_log`, `get_ceph_encryption`, `get_ceph_plan`, `get_ceph_osd`, `get_ceph_failures`, `get_ceph_alerts`, `get_ceph_consistency`, `get_ceph_orphan`, `get_ceph_create_plan` | What the Ceph screen reads, changing nothing. |
| `list_pbs`, `get_pbs`, `get_pbs_overviews`, `get_pbs_overview`, `get_pbs_updates`, `get_pbs_history`, `get_pbs_access`, `get_pbs_content`, `get_pbs_snapshots`, `get_pbs_guest_backups`, `get_pbs_tasks`, `get_pbs_simulate_prune`, `get_pbs_search`, `get_pbs_config`, `get_pbs_remote_fingerprint`, `get_pbs_sync_runs`, `get_pbs_mute` | The reads of the PBS servers. |
| `get_pbs_restore_options`, `get_pbs_restore_tests`, `get_storage_nfs_exports`, `get_storage_pbs_fingerprint` | Restoring a PBS backup and adding an NFS or PBS storage. |

## Storage reads {#lectures-du-stockage}

These tools read the storages themselves, field by field. Details in [Claude's tools by area](mcp-outils.md#stockage).

## Node and maintenance reads {#lectures-des-nuds-et-de-la-maintenance}

These tools prepare a maintenance or the addition of a node without starting anything. Details in [Claude's tools by area](mcp-outils.md#noeuds).

- A preview starts nothing, and adding a node takes no password.
- Maintenance previews and dry runs take simple arguments: steps separated by commas, update mode, reboot, VMs that cannot migrate, server order. Fine per-VM choices stay in the interface.

## Reads of nodes, Tools, network, SDN and firewall {#lectures-des-nuds-des-outils-du-reseau-du-sdn-et-du-pare-feu}

These tools read the page of a node, the previews of the Tools and the whole network. Details in [Claude's tools by area](mcp-outils.md#noeuds) and [Network](mcp-outils.md#reseau).

As in the API, the management card is left out of the nodes and the link speed of a node's cards is given. The Network report is read again in a job (`refresh`).

| Tool | Returns |
|---|---|
| `get_node_setting`, `get_node_ssh`, `get_node_ssh_script`, `get_node_tuning_datacenter`, `get_node_tuning_pbs` | Settings of a node, SSH maintenance key, script version, optimisations. |
| `list_datacenters_nodes`, `get_datacenter_nodes`, `get_node`, `get_node_interfaces`, `get_node_disks`, `get_node_disk_sed`, `get_node_services`, `get_node_tasks` | Datacenters and nodes, sheet of a node, network, disks, services and tasks. |
| `preview_tool`, `get_tool_evacuated`, `get_tool_capacity`, `get_tool_updates` | Preview of a tool, evacuated VMs, capacity, updates. |
| `get_firewall`, `get_firewall_node`, `get_firewall_node_log`, `get_firewall_group_usage`, `get_firewall_vnet`, `list_firewall_profile` | Firewall of the datacenter, a node and a VNet, groups, profiles. |
| `get_network_report`, `get_network_alignment`, `get_network_pin_arrivals`, `get_sdn`, `get_sdn_vnet_ips` | Network report, bridge-name alignment, SDN and addresses of a VNet. |

## Operation, task and job reads {#lectures-des-operations-des-taches-et-des-jobs}

When a gesture starts a job, the tool returns its number: these reads let you follow it to the end. Details in [Claude's tools by area](mcp-outils.md#jobs).

- `wait_job` waits for the end of the job, at most the “Wait for a task by Claude” setting (`seconds` shortens it). It also stops when the job is waiting for a person. If the job is still running, it says so, and you call it again.
- A job the key cannot see does not exist for it: this is the same 404 as the API.
- `get_job_output` and `get_job_journal` return the last lines. `get_job_screen` returns the date, type and size of the capture, not the image, which stays in the application.
- `get_task_follow` adds the task to “My tasks” and changes nothing in Proxmox.

| Tool | Returns |
|---|---|
| `list_planner`, `get_planner_agenda`, `get_planner`, `get_backup_planner`, `get_backup_planner_run` | Action and backup planner. |
| `list_jobs`, `get_job_history`, `get_job`, `wait_job` | Recent jobs, history, one job, wait for a job. |
| `get_job_output`, `get_job_screen`, `get_job_journal` | Output, capture and journal of a step or a job. |
| `get_operation` | One operation by its number. |
| `get_task_page`, `get_task_gone_guest_page`, `get_task_guest_life`, `get_task_gone_guest_life`, `get_task_tracked`, `get_task_follow` | Tasks page, life of a VM, followed tasks. |

## Health, audit and report reads {#lectures-de-la-sante-de-laudit-et-des-rapports}

These tools give the Health points, the audit log and the load report. Details in [Claude's tools by area](mcp-outils.md#sante).

- The audit log stays limited to the datacenters the key reads.
- `refresh_health`, `refresh_health_target` and `refresh_load_report` read Proxmox again without changing anything, at the “strict” rate.
- `export_audit` returns the CSV of the latest entries (`limit`, at most the export setting). The export is itself audited.
- `get_load_report` returns one block per datacenter, with the busiest hour, without the hour-by-hour heatmap.
- `get_load_report_raw` lists the files of the zip, or gives the first lines of one of them (`file`).

| Tool | Returns |
|---|---|
| `get_audit`, `get_audit_datacenters`, `get_audit_summary`, `export_audit`, `get_audit_guest_deletion`, `get_audit_guest_life` | Audit journal, summary, export, deletion and life of a VM. |
| `refresh_health`, `refresh_health_target`, `get_health_status`, `get_health_history`, `get_health_decisions` | Health checks, state, history, ignored items. |
| `get_health_replication_plan`, `get_health_migrations`, `get_health_migration_plan` | Replication and migration rerun windows (nothing is run). |
| `get_load_report`, `refresh_load_report`, `get_load_report_raw`, `get_load_report_eta`, `get_load_report_progress` | Load report. |
| `get_pilotage` | Steering figures. |
| `get_report_history_runs`, `get_report_history_vulnerabilities` | Report and vulnerability history. |

## Reads of reports, vulnerabilities and the lab {#lectures-des-rapports-des-failles-et-du-labo}

This area brings together the reports, the vulnerability scan and the test environments. Details in [Claude's tools by area](mcp-outils.md#sante) and [Lab](mcp-outils.md#labo).

- The password of a lab VM is never returned. `get_lab_credentials` gives the account only, and the access is audited as on the screen.
- The re-reads and the scan only read. They keep their “strict” or “bulk” rate, and their job is visible in Tasks (`scan_vulnerability` returns the job number).

| Tool | Returns |
|---|---|
| `get_report_mail`, `get_report_summary`, `refresh_report_backups`, `refresh_report` | Report mail, Reports home, re-reads of the Backups, DR and updates reports. |
| `get_vulnerability_mine`, `scan_vulnerability`, `refresh_vulnerability`, `get_vulnerability_mutes`, `get_vulnerability_ports`, `get_vulnerability_search` | My VMs, scan and re-read of the databases, mutes, ports, installed software. |
| `get_lab_vm_names`, `get_lab_pool`, `get_lab_capacity`, `get_lab_credentials`, `get_lab_job` | VM names, pool, capacity, account of a VM, job of an environment. |
| `get_lab_admin_settings`, `get_lab_admin_datacenters`, `get_lab_admin_storages`, `get_lab_admin_guacamole_groups`, `get_lab_admin_template_access`, `get_lab_admin_quotas`, `get_lab_admin_environments` | Lab administration: settings, datacenters, storages, Guacamole, template access, quotas, all the environments. |
| `get_lab_extension_requests`, `get_lab_extension_count_pending_requests` | Extension requests and how many are waiting. |

## Reads of the AI, connectors, settings and common {#lectures-de-lia-des-connecteurs-des-reglages-et-du-commun}

These tools read back the configuration of {app} and the connected services. Details in [Claude's tools by area](mcp-outils.md#reglages).

- These read “set / not set”: the AI key, the secret and address of a webhook, a provider secret and the directory password.
- The variables of a Semaphore task or environment and the headers of the Gatus file are masked.
- Five AI actions that keep or erase a conversation have no tool: explain, retry, note a gesture, erase one conversation, erase all.

| Tool | Returns |
|---|---|
| `get_ai_status`, `list_ai_conversations`, `get_ai_conversation` | State of the AI help and my conversations. |
| `get_ai_load_advice`, `get_ai_capacity_advice`, `propose_ai_mail_template` | AI suggestions and templates (a call to the Claude API, nothing kept). |
| `get_connector_projects`, `get_connector_semaphore_readiness`, `get_connector_registry_readiness`, `get_connector_templates`, `get_connector_environments`, `get_connector_tasks`, `get_connector_task`, `get_connector_task_output`, `get_connector_connections`, `get_connector_monitors` | Semaphore, Guacamole and Uptime Kuma. |
| `get_notification_rule`, `get_notification_rule_pending`, `get_notification_silence`, `get_public_address`, `get_sign_in_method` | Notifications, public address, sign-in methods. |
| `get_probe_alerts`, `get_probe_config`, `preview_probe_migration`, `get_probe_status`, `list_trash`, `list_webhooks`, `list_my_ssh_key` | Probes, trash, webhooks, my SSH keys. |

## Reads of the Clients space, registry and partners {#lectures-de-lespace-clients-du-registre-et-des-partenaires}

These tools read the clients' pages, their operations and the partners. Details in [Claude's tools by area](mcp-outils.md#clients).

- A client outside the key's scope (rights, object groups) is unknown, as in the API.
- Tokens, invitations, passwords and the raw JSON of the deployment rules are never written.
- `get_client_operation_run` returns the last `limit` lines of a run. A password, a token or an authorization header is masked there.
- `get_client_deploy_plan` takes the operation's parameters as text (`values`, `name=value`) and never repeats them. It creates nothing.

| Tool | Returns |
|---|---|
| `get_client_visible`, `get_clients_overview`, `get_client_alerts`, `get_client_support`, `get_client` | Visible clients, dashboard, alerts, support dashboard, client page. |
| `get_client_check`, `get_client_history`, `get_client_action_lock`, `get_client_arming` | Checks, history, running operation and arming of a client. |
| `list_client_operations`, `get_client_operation_my_runs`, `get_client_operation_run` | Operations that can be run, the person's runs, one run and its output. |
| `list_client_catalogs`, `get_client_catalog_templates`, `get_client_catalog_proposals` | Operation catalog, Semaphore templates, proposals. |
| `get_client_deploy_setup`, `get_client_deploy_plan`, `get_client_deploy_recovery` | New client wizard: rules, plan, recovery. |
| `list_client_directory_group`, `get_client_directory_group_search`, `preview_client_directory_group` | Linked clients directory groups, search, preview. |
| `list_client_registry`, `get_client_registry_datacenters`, `get_client_registry_semaphore_environments`, `preview_client_registry_import`, `preview_client_registry_semaphore_import` | Client registry and import previews (nothing is created). |
| `list_partners`, `get_partner` | Partners and their page. |

## Infrastructure and VM gestures {#gestes-sur-linfrastructure-et-les-vm}

These gestures change the infrastructure or the settings linked to a VM. Details in [Claude's tools by area](mcp-outils.md#gestes-infrastructure).

A gesture towards Proxmox asks for arming in production. A gesture that stays in the application asks for none: reverse proxy, web links, certificate log, planned snapshot deletion.

| Tool | Returns |
|---|---|
| `import_certificate_node`, `fix_cloud_template`, `download_iso`, `delete_iso`, `run_replication`, `update_replication`, `set_replication_enabled`, `delete_replication`, `set_guest_defender`, `remove_guest_remains_ha` | `<gesture>: started.`, the Proxmox task and the operation number if any. |
| `start_cloud_model`, `eject_iso`, `move_iso`, `start_ready_template`, `undo_ready_template`, `delete_guest_packages_snapshots` | The job started, its steps and number; follow it with `get_job`. |
| `create_cluster_ha`, `update_cluster_ha`, `delete_cluster_ha`, `create_cluster_backup_job`, `delete_cluster_backup_job`, `change_cluster_backup_jobs`, `save_cluster_options`, `rename_iso`, `create_pool`, `update_pool`, `delete_pool`, `enable_proxmox_alert`, `disable_proxmox_alert`, `allow_ready_template_snippets` | `<object>: done.` then the object read again, one line per item. |
| `run_cluster_backup_job` | `<backup>: started.`; follow the tasks with `list_tasks`. |
| `accept_certificate_fingerprint`, `audit_certificate_wilco`, `cancel_guest_packages_auto_delete` | `<object>: done.` |
| `add_reverse_proxy_config`, `update_reverse_proxy_config`, `delete_reverse_proxy_config`, `generate_web_link` | `<object>: done.` then the proxy line (secret "set" or not) or the links. |
| `review_ready_template`, `read_reverse_proxy` | The check or the reading, one line per fact; nothing is created or changed. |
| Production without a grant | `Nothing done` and the link of the arming request; call the tool again after the click. |

## VM and CT writes {#ecritures-des-vm-et-ct}

These tools change the configuration of a VM or a container, under arming in production. Details in [Claude's tools by area](mcp-outils.md#vm-et-ct).

- An omitted value keeps the current one (disk, card, container options, firewall).
- The name to type is the disk or card key, otherwise the VM name.

| Tool | Returns |
|---|---|
| `set_guest_onboot`, `set_guest_startup`, `set_guest_agent`, `set_guest_cpu_type`, `set_guest_io_limits`, `set_guest_nic_link`, `revert_guest_pending_config`, `set_guest_notes`, `set_guest_tags`, `set_guest_pool`, `set_guest_protection`, `convert_guest_to_template`, `set_guest_cdrom`, `remove_guest_disk`, `update_guest_disk`, `detach_guest_disk`, `attach_guest_disk`, `set_guest_boot_order`, `add_guest_cloud_init_drive`, `update_guest_network`, `remove_guest_network`, `update_guest_container_options` | `<What>: started.`, then the Proxmox task (`wait_task`) and the operation number. |
| `add_guest_mount_point`, `convert_guest_container`, `add_guest_device`, `set_guest_user_password`, `set_guest_firewall`, `set_guest_firewall_options`, `add_guest_firewall_rule`, `update_guest_firewall_rule`, `delete_guest_firewall_rule`, `migrate_guest_and_move_disks`, `move_guest_disk`, `move_guest_disks`, `set_guest_ha`, `remove_guest_ha`, `repair_guest_ha`, `unlock_guest`, `answer_relocation`, `keep_relocation`, `delete_relocation_kept`, `return_relocation` | Same; a job adds ` Job: <id>; wait for its end with wait_job.`; `keep_relocation`: `<VM> (<id>): kept stopped at <datacenter> until <date>.` |

## Storage, jobs, Health and reports writes {#ecritures-du-stockage-des-jobs-de-la-sante-et-des-rapports}

These writes are mostly used to restart what is stopped or has failed. Details in [Claude's tools by area](mcp-outils.md#ecritures-stockage-jobs).

- These ask for arming in production: starting a PBS, restarting its service, stopping a task, replicating or rerunning a migration. The rest is written in the application only.
- The name to type is the node, the datacenter name or the alert number.
- Root 2FA is refused: its secret never goes through an agent.
- An unknown job is refused, with a trace.

| Tool | Returns |
|---|---|
| `power_pbs_mute_on`, `save_pbs_mute_card` | `<object>: done.` then the PBS state read again (card without password, power). |
| `restart_pbs_mute_service`, `remove_load_capacity_plan_target`, `save_load_capacity_plan_reference`, `remove_load_capacity_plan_reference`, `reactivate_health`, `delete_log_alert`, `unmute_vulnerability` | `<object>: done.` |
| `cancel_job` | The stop asked, or "already over". |
| `stop_task`, `replicate_health`, `rerun_health` | `<gesture>: started.`, the Proxmox task and the operation number if any. |
| `ignore_health`, `ignore_report_pra_risk`, `save_load_capacity_plan_target`, `create_log_alert`, `update_log_alert`, `save_report_mail`, `mute_vulnerability` | `<object>: done.` then the saved object, one line per fact. |
| `preview_log_alert`, `values_report_mail`, `test_report_mail` | The result, one line per fact; nothing is saved. |
| `preview_report_mail` | `Subject: …` then the text of the mail, one line per paragraph, never HTML. |
| `start_health_root_totp`, `apply_health_root_totp` | Always a refusal: root 2FA is set in the app. |
| Production without a grant | `Nothing done` and the link of the arming request; call the tool again after the click. |

## Writes of the Lab, settings and common {#ecritures-du-labo-des-reglages-et-du-commun}

These tools act on the test environments and on the common settings. Details in [Claude's tools by area](mcp-outils.md#ecritures-labo).

- None asks for arming. The lab service refuses a production datacenter that is not armed, and the settings do not talk to Proxmox.
- A deletion or a return to an earlier state asks for the typed name.
- The address and the secret of a webhook are never returned, nor written to the audit.

| Tool | Returns |
|---|---|
| `reset_lab`, `promote_lab`, `create_lab_snapshot`, `restore_lab_snapshot`, `delete_lab_snapshot`, `skip_lab_shutdown`, `set_lab_options`, `set_lab_note` | `<gesture>: done.` then the environment read again, and the job to follow with `wait_job`. |
| `request_lab_extension`, `grant_lab_extension`, `refuse_lab_extension` | `<gesture>: done.` then the extension request. |
| `save_lab_admin_settings`, `add_lab_admin_template_access`, `create_lab_admin_model`, `update_lab_admin_model`, `save_lab_admin_quotas` | `<object>: done.` then the saved object, one line per fact. |
| `remove_lab_admin_template_access`, `remove_lab_admin_template`, `delete_lab_admin_model`, `erase_trash`, `delete_webhook`, `delete_my_ssh_key` | `<object>: done.` |
| `save_notification_rule`, `set_notification_silence`, `clear_notification_silence`, `set_probe_paused`, `set_probe_vm_paused`, `set_probe_alerts`, `write_probe_config`, `restore_trash`, `add_webhook`, `update_webhook`, `add_my_ssh_key` | `<object>: done.` then the saved object (secrets: "set" only). |
| `migrate_probe`, `empty_trash` | `<gesture>: done.`; `empty_trash` without `previewId` does nothing and returns the preview and its id. |
| `test_webhook_new`, `test_webhook` | Delivered or not, the message and the delivery reference; never the address. |

## Sensitive gestures: storage and Ceph {#gestes-sensibles-stockage-et-ceph}

These gestures can erase data: each one asks for arming in production. Details in [Claude's tools by area](mcp-outils.md#gestes-stockage-ceph).

- You need the node maintenance function on the whole datacenter, even for a single OSD.
- Removing or pruning a storage, removing an OSD and wiping an orphan disk ask for the typed name. The prune returns its preview first.
- The key generated by Proxmox is refused. The keyring and a pasted key are never returned.

| Tool | Returns |
|---|---|
| `add_storage`, `purge_storage`, `edit_ceph_pool`, `create_ceph_pool`, `create_ceph_fs`, `restart_ceph_osd`, `stop_ceph_osd`, `start_ceph_osd`, `add_ceph_osds`, `recreate_ceph_osd`, `remove_ceph_osd`, `wipe_ceph_orphan`, `unblock_ceph`, `start_ceph`, `repair_ceph`, `sites_ceph`, `align_ceph` | `<object>: operation "…" started`, its number and `Job: <id>` to follow with `wait_job`. |
| `edit_storage`, `remove_storage`, `apply_ceph_pg`, `set_ceph_autoscale`, `set_ceph_pause`, `set_ceph_quota`, `scrub_ceph`, `repair_ceph_pg` | `<object>: started.`, the Proxmox task and the operation number if any. |
| `purge_storage` without `previewId` or with an old one | `Nothing is pruned`, the id, then the preview, one line per VM. |
| `cifs_storage_shares` | One share per line. |
| `clean_ceph_alerts` | Crashes archived, events muted, health, then the alerts left. |
| `add_storage_with_key` | Always a refusal: this storage is added in the app. |
| Production without a grant | `Nothing is done` and the link of the arming request; call the tool again after the click. |

## Sensitive writes: PBS and restores {#ecritures-sensibles-pbs-et-restaurations}

Here you will find the gestures on PBS servers and the restores. Details in [Claude's tools by area](mcp-outils.md#ecritures-pbs).

- Rights are checked on the PBS, the datastore or the VM.
- A gesture on a production PBS asks for the arming of that PBS, through the request link. The sync between two PBS asks for both.
- A restore or a gesture on a VM backup asks for the arming of the datacenter.
- Adding, removing or testing a PBS server only writes in {app}, like the preview of a prune.
- Deleting, shutting down, replacing a file or formatting a disk asks for `confirmName`.

| Tool | Returns |
|---|---|
| `create_pbs`, `update_pbs` | `<object>: done.` then the server sheet (secret: "set" only). |
| `delete_pbs` | The server removed from wilco. |
| `test_pbs`, `preview_pbs_prune_job` | The result, one line per fact; nothing is saved. |
| `power_pbs`, `garbage_pbs_collect`, `verify_pbs`, `prune_pbs`, `create_pbs_namespace`, `create_pbs_datastore`, `save_pbs_job`, `delete_pbs_job`, `run_pbs_job`, `add_pbs_remote`, `delete_pbs_remote`, `create_pbs_sync_pair`, `restore_backup_restore`, `restore_pbs_restore`, `update_guest_backup_volumes`, `delete_guest_backup_volumes` | `<gesture>: started.`, the task (`wait_task`) or the job (`wait_job`) and the operation number if any. |
| `upgrade_pbs`, `run_pbs_groups`, `test_pbs_restore` | The job started, its steps and its number (`wait_job`). |
| `run_pbs_groups` to delete, without the count and the date | What each group holds, and the form to send back (`vm/100@12@1793700000`). |
| `run_pbs_snapshot` | `<object>: done.` |
| `list_backup_file`, `get_backup_file_search` | `path: kind, size, date`, one line per item; a search cut at the cap says so. |
| `get_backup_file_access` | The rights the token lacks, or that nothing lacks. |
| `restore_backup_file` | Where the file is written, the previous one kept, read back or not. |
| `prune_pbs` without `previewId` or with an old one | `Nothing is pruned`, the id, then what the prune would remove. |
| Production without a grant | `Nothing is done` and the arming request link; call the tool again after the click. |

## Sensitive gestures: firewall {#gestes-sensibles-pare-feu}

These gestures set the firewall, with the protections of the screen. Details in [Claude's tools by area](mcp-outils.md#gestes-pare-feu).

- You need the node maintenance function on the whole datacenter.
- Each gesture towards Proxmox asks for arming in production, and the request also names the scope.
- {app} refuses to cut its own access, and the automatic firewall rollback applies.
- The profile and the accesses of the Network report are saved in {app} only.

| Tool | Returns |
|---|---|
| `*_firewall_*` tools of the datacenter, a node, a group or a VNet | `Firewall <scope> of datacenter <name>: done.` and the operation number. |
| `create_firewall_profile`, `add_network_access_*`, `update_network_access_*` | `<object>: done.` then the saved object (secret: "set" only). |
| `delete_network_access_*` | `<object>: done.` |
| `read_network_access_*` | Worked or not, and the message of the reading. |
| Production without a grant | `Nothing is done` and the link of the arming request; call the tool again after the click. |

## Sensitive gestures: in bulk, Tools, job steps and planner {#gestes-sensibles-en-masse-outils-etapes-des-jobs-et-planificateur}

A single call can touch many VMs, so the preview always comes first. Details in [Claude's tools by area](mcp-outils.md#sensibles-masse).

- The gesture asks for the arming of each of its VMs. A VM outside your rights is counted, never named.
- Deleting the last snapshot of each VM asks you to type the text of the screen. Deleting a schedule asks for its name.

| Tool | Returns |
|---|---|
| `get_guests_delete_plan`, `get_guests_bulk_migration_plan` | The plan, one line per fact. |
| `get_guests_protected` | One line per protected VM. |
| `bulk_guests_*`, `apply_cpu_bulk`, `apply_ram_reclaim`, `apply_tool` (no `previewId`, or a stale one) | `Preview (<gesture>): N VMs of datacenter ...`, one line per VM, those left out counted, then the `previewId`. |
| `bulk_guests_power`, `bulk_guests_ha`, `bulk_guests_backup`, `bulk_guests_ram_reduction` | `<gesture>: N done, N failed, N left aside.` then one line per VM. |
| `bulk_guests_*_job`, `bulk_guests_migrate`, `apply_cpu_bulk`, `apply_ram_reclaim`, `apply_tool` | The operation started, its number, and the job to follow with `wait_job`. |
| `preview_cpu_bulk` | The preview and its `previewId`. |
| `refresh_tool_updates` | The Proxmox task to follow with `wait_task`. |
| `create_planner`, `update_planner`, `delete_planner`, `pause_planner`, `resume_planner` | `Schedule '...' created (id N).` (changed, deleted, paused, resumed). |
| `resolve_job_manual`, `pass_job_step`, `continue_job`, `retry_job_phase`, `retry_job_step` | `<gesture>: done. Job '...': <state>.` and the job to follow with `wait_job`. |

## Sensitive gestures: network and SDN {#gestes-sensibles-reseau-et-sdn}

A mistake here can cut off a node or a cluster: the person types the name of what they change. Details in [Claude's tools by area](mcp-outils.md#gestes-reseau-sdn).

- You need the node maintenance function on the datacenter. For the network of a node, it is checked on the whole datacenter.
- Each gesture towards Proxmox asks for arming in production. The Network report (devices, tunnels, VLANs) only writes in {app}, without arming.
- **Name to type**: the cluster for a corosync link, the datacenter to cancel the SDN changes. To delete a device, a tunnel, an interface, a zone or a VNet, it is its own name.
- “Apply” of the SDN first returns the preview and its `previewId`.

| Tool | Returns |
|---|---|
| `edit_corosync_link`, `remove_corosync_link`, `apply_network_alignment`, `apply_sdn`, `create_sdn_vnet_job` | `<object>: operation « … » started`, its number and `Job: <id>` to follow with `wait_job`. |
| `apply_sdn` without `previewId` or with an old one | `Nothing is applied`, the id, then one pending change per line. |
| `save_node_network`, `delete_node_network`, `cancel_node_network`, `apply_node_network`, `keep_node_network`, `revert_node_network` | `Network of <node>: done.` then the node network read again. |
| `create_sdn_zone`, `update_sdn_zone`, `delete_sdn_zone`, `create_sdn_vnet`, `update_sdn_vnet`, `delete_sdn_vnet`, `create_sdn_subnet`, `update_sdn_subnet`, `reserve_sdn_ip`, `release_sdn_ip`, `rollback_sdn` | `<object>: done.` |
| `add_network_device`, `update_network_device`, `delete_network_device`, `add_network_tunnel`, `update_network_tunnel`, `delete_network_tunnel`, `save_network_vlan` | `<object>: done.` (id given when added). |
| Production without grant | `Nothing is done` and the link of the arming request; call the tool again after the click. |

## Sensitive gestures: maintenance, power and management cards {#gestes-sensibles-maintenance-courant-et-cartes-de-gestion}

These gestures stop or restart servers. Details in [Claude's tools by area](mcp-outils.md#sensibles-maintenance).

- A maintenance first returns its preview and its `previewId`.
- With a right on a single node, through an object group, you start the maintenance of that node. The VMs of others are counted, never named.
- The host copy, the full shutdown and the forced shutdown or restart of a node ask for the typed name.

| Tool | Returns |
|---|---|
| `start_maintenance`, `schedule_maintenance`, `start_maintenance_cluster` (without `previewId` or stale) | `Nothing is done. previewId: …`, then the preview or the plan, one line per fact. |
| `launch_helper_script`, `start_maintenance`, `resume_maintenance`, `start_maintenance_cluster`, `start_cluster_node_*`, `shutdown_cluster_power`, `start_cluster_power`, `update_node_hardware_firmware` | The operation started, its number, and the job to follow with `wait_job`. |
| `schedule_maintenance` | `Maintenance scheduled (id N): …, on …`. |
| `cancel_maintenance_schedule`, `dismiss_maintenance_return` | `Schedule N cancelled.`, `Return dismissed on …: N VMs stay where they are.` |
| `backup_host_backup`, `restore_host_backup`, `set_maintenance_ha_migrate_policy`, `forget_cluster_power`, `save_node_hardware_card`, `power_node_hardware_*` | `<gesture>: done.` then the object read again, one line per fact. |
| `test_node_hardware_card` | The result of the read, one line per fact. |

## Sensitive gestures: nodes and VM secrets {#gestes-sensibles-nuds-et-secrets-des-vm}

Here you will find the gestures on nodes and on the passwords of VMs. Details in [Claude's tools by area](mcp-outils.md#sensibles-noeuds).

- A node of an object group only opens that node.
- Each gesture towards a node, a PBS or a VM asks for arming in production.
- Removing a node, deleting the SSH key or a team key asks for the typed name.
- A root or cloud-init password is written only: it is neither returned nor audited. Secrets are masked in the generated configuration, the errors and the logs.

| Tool | Returns |
|---|---|
| `join_node_join`, `resume_node_join`, `remove_node_removal`, `start_node_ssh_script_pbs` | The started operation, its number, and the job to follow with `wait_job`. |
| `create_node_device_mapping`, `fix_node_onboarding`, `fix_node_setting`, `set_node_tuning_governor`, `remove_node_tuning_*` | `<object>: done.` then the state read again, one line per fact. |
| `set_cloud_init`, `regenerate_cloud_init` | `Cloud-init of <VM>: started.`, the Proxmox task and the operation number. |
| `get_cloud_init` | One line per fact; password: `set` or `not set`. |
| `get_logs`, `get_logs_context`, `get_guest_errors`, `run_ai_command` | One line per message, secrets replaced by `<secret>`. |
| Production without a grant | `Nothing is done` and the link of the arming request; call the tool again after the click. |

## Sensitive gestures: Docker and datacenters {#gestes-sensibles-docker-et-datacenters}

These tools act on the Docker hosts and on the list of datacenters. Details in [Claude's tools by area](mcp-outils.md#gestes-docker) and [datacenters](mcp-outils.md#gestes-datacenters).

- A Docker host is its VM: rights are checked on it. For datacenters, you need the function that manages them.
- The Docker gestures armed on the screen are armed here too, with the host VM and the stack or the containers named. A bulk gesture returns its preview first.
- These ask for no arming: connecting, trying, testing or forgetting a host, managing the key, reading a compose at an address.
- A datacenter is added, coloured, tested or removed in {app} only. Only taking it out of production is armed.
- A `.env` file is never returned nor logged. Docker logs and terminal have no tool.
- `change_docker_host` only removes a stack without containers with `withFolder: true`, because its whole folder goes with it.

| Tool | Returns |
|---|---|
| `bulk_docker_host_power`, `change_docker_host`, `bulk_docker_host_change`, `create_docker_host_stack`, `apply_docker_host`, `revert_docker_host`, `clean_docker_host`, `copy_docker_host_stack` | `<object>: operation « … » started`, its number and `Job: <id>` to follow with `wait_job`. |
| `bulk_docker_host_power`, `bulk_docker_host_change` without `previewId` or with an old one | `Nothing is done`, the id, then one container per line with its state. |
| `key_docker` | Public key and fingerprint. |
| `save_docker_host`, `test_docker_host`, `try_docker_host`, `install_docker_host_key` | The connection read again, or the outcome of the try. |
| `forget_docker_host`, `save_docker_host_files`, `set_datacenter_color` | `<object>: done.` |
| `compose_docker_host_url` | The lines of the compose.yaml read. |
| `create_datacenter`, `update_datacenter` | `Datacenter <name>: done.` then its sheet (secret: set or not). |
| `delete_datacenter` | `Datacenter <name> removed from the app`. |
| `test_datacenter`, `start_datacenter_token_rights`, `test_public_address` | The result of the test or check, without raw technical detail. |

## Rights, directory and sign-in rights {#droits-annuaire-et-droits-de-connexion}

Claude can read back who has which right, without ever changing it. Details in [Claude's tools by area](mcp-outils.md#lectures-droits).

- You need the “Permissions and accounts” function on everything. A key limited to object groups does not have these tools.
- These have no tool and stay with people: rights, object and linked groups, access requests (4-digit code), mandates, the scope of a key and arming.

| Tool | Returns |
|---|---|
| Reads `get_*`, `list_object_groups`, `search_objects` | One line per item, « Key: value », cut at `limit`. |
| `preview_object_group_change`, `preview_object_group_delete`, `preview_sign_in_rights_change`, `preview_sign_in_rights_link`, `preview_sign_in_rights` | The preview, one line per fact; nothing is changed. |
| `preview_object_group_change` with an unreadable object | `Unreadable object: « … »` and the expected form `kind:id`. |

## Sensitive gestures: settings and integrations {#gestes-sensibles-reglages-et-integrations}

Nothing here talks to Proxmox, so no arming is requested. Details in [Claude's tools by area](mcp-outils.md#sensibles-reglages).

- The rights are those of the screen: settings, integrations, configuration export or steering costs.
- The AI key, the Grafana and Loki tokens, an integration secret and an export password never come back.
- The export holds neither secrets nor the database. The import and the creation of the Prometheus token stay on the screen.
- A key can change neither the security settings nor the address of the application.
- To remove the AI key or the collection token, the person types “Claude” or “Prometheus”.

| Tool | Returns |
|---|---|
| `get_ai_key`, `get_grafana`, `get_loki`, `get_prometheus_collect`, `get_configuration_transfer_demo`, `test_grafana`, `test_loki` | One line per fact « Key: value », a secret only as « set » or not. |
| `list_settings`, `list_pilotage_settings`, `list_integrations`, `get_configuration_transfer` | One line per setting, integration or part, cut at `limit`. |
| `set_ai_key`, `delete_ai_key`, `set_grafana_token`, `set_loki_secret`, `push_grafana`, `save_integration`, `delete_prometheus_collect`, `load_configuration_transfer_demo` | `<object>: done.` then the state read again. |
| `set_setting`, `reset_setting`, `set_pilotage_setting`, `reset_pilotage_setting` | `Setting '<label>': done.`, the setting line and `Before: <value>`. |
| `export_configuration_transfer` | File name and parts, then the .zip content in base 64 on the last line. |
| `verify_configuration_transfer`, `test_integration` | The report part by part, or the test result, without technical detail nor confirmation code. |

## Sensitive gestures: clients and partners {#gestes-sensibles-clients-et-partenaires}

These gestures follow the life of a client, from deployment to destruction. Details in [Claude's tools by area](mcp-outils.md#sensibles-clients).

- Arming follows the screen: the request targets the client for its page, the datacenter for a takeover or the network.
- A deployment first returns its plan and its `previewId`.
- Destroying, abandoning, deleting a page or a partner asks for the code or the name to be typed.
- A value entered is never returned nor traced.

| Tool | Returns |
|---|---|
| `deploy_client_deploy`, `deploy_client_network` (without `previewId` or stale) | `Nothing is done. previewId: …`, then the plan, one line per fact. |
| `deploy_client_network` | The network started, its number, and the job to follow with `wait_job`. |
| Other gestures | `<object>: done.` then what the service returns, one line per fact. |
| `list_detected_clients`, `get_client_*` | One line per fact, never a password nor a token. |

## Major upgrade, mandates, Health, planner and packages {#montee-de-version-mandats-sante-planificateur-et-paquets}

Here you will find the major upgrades and the latest functions added. Details in [Claude's tools by area](mcp-outils.md#trous).

- For a node, first call `validate_node_major_upgrade`. The start returns the state and its `previewId`, then asks for the datacenter name to be typed and for the arming of the named node.
- The upgrade of a VM and the immediate run of a schedule ask for the typed name, and for arming as on the screen.

| Tool | Returns |
|---|---|
| `start_node_major_upgrade` (without `previewId` or stale) | `Nothing is done. previewId: …`, then the state, one line per fact. |
| `start_node_major_upgrade`, `start_guest_dist_upgrade`, `run_planner_now` | The operation started, its number, and the job to follow with `wait_job`. |
| `add_app_package`, `verify_app_package` | `Application package <name> <version>: done.` then the package read again. |
| Other tools | One line per fact; `get_health_fix_rows`: one line per item. |

## Waiting, updates and audit of a VM {#attente-mises-a-jour-et-audit-dune-vm}

These three tools only read: they wait for an operation or give information about a VM.

| Tool | Returns |
|---|---|
| `wait_task` | The log like `get_task_log` (`Task UPID: state. Last lines…`) after waiting for the task to end; still running at the end of the wait, a last line `Still running after N s…`. |
| `get_guest_updates` | Four lines: `Pending updates`, `Reboot required`, `Update with update_guest_packages`, then `Windows Update` and `winget` if any. |
| `get_guest_audit` | One line per operation, most recent first: `time · person · action · result · detail`. |
