# Outils du serveur MCP {#changelog}

Cette page dit ce que rend chaque outil du serveur MCP, zone par zone. Lisez-la pour comprendre une réponse de Claude ou écrire une automatisation. Ce que fait chaque outil est dans [Outils de Claude par zone](mcp-outils.md).

La version du serveur MCP est celle de l'application : c'est le champ `serverInfo.version` de la réponse `initialize`, visible dans la page [{app} par Claude (MCP)](labo-mcp.md).

> Outils retirés depuis : `delete_my_ssh_key` et `add_my_ssh_key` (aucun outil ne gère plus les clés SSH personnelles), `install_docker_host_key` (remplacé par `install_guest_command_docker_key` et `key_docker`).

## En résumé {#en-resume}

- **[Règles communes](#regles-communes)** : savoir ce qui vaut pour tous les outils, en lecture comme en écriture.
- **[Fonctions fermées](#fonctions-fermees-aux-cles)** : comprendre pourquoi un outil est caché.
- **[Lectures](#lectures-des-vm-et-ct)** : voir la forme des réponses et ce qui est masqué.
- **[Écritures](#ecritures-des-vm-et-ct)** : modifier une VM, le stockage, le Labo ou les réglages.
- **[Gestes sensibles](#gestes-sensibles-stockage-et-ceph)** : connaître le nom à recopier et l'armement demandé.

## Règles communes {#regles-communes}

Ces règles valent pour tous les outils de la page. Chaque section ne donne ensuite que ce qui lui est propre.

- **Lectures** : la réponse a une ligne `Clé : valeur` par objet ou par fait, et une ligne `- …` par élément d'une liste.
- **Secrets** : aucun outil ne rend un secret (jeton, mot de passe, clé privée). Il se lit « défini / non défini », ou `***` à la place de la valeur.
- **Écritures** : un outil a les mêmes droits, la même limite de la clé, le même débit et le même audit que l'action de l'écran. Tout refus laisse une trace.
- **Armement** : en production, le premier appel d'un geste armé ne fait rien. Il rend le lien de la demande, qui nomme l'objet et la valeur voulue. Une personne l'accorde avec sa passkey.
- **Nom recopié** : un geste destructif exige `confirmName`, le nom exact tapé par la personne. Il est vérifié avant tout appel.
- **Règles de pare-feu** : modifier ou supprimer une règle demande `digest`, la version rendue par la lecture de la liste. L'outil refuse si la liste a changé depuis.
- **Aperçu** : un geste en masse, une maintenance ou un déploiement rend d'abord un aperçu et son `previewId`, puis n'agit qu'avec lui.

## Fonctions fermées aux clés

L'API refuse certaines fonctions à toute clé, comme les comptes et les droits. Voici ce que Claude reçoit dans ce cas.

| Cas | Rend |
|---|---|
| Outil d'une fonction que l'API refuse à toute clé (comptes, droits, clés) | Caché de la liste ; appelé quand même, le refus de l'API mot pour mot (par exemple `Une clé ne gère pas les comptes, les rôles ni les mots de passe : passez par l'interface.`). |
| `why_hidden` sur un tel outil | `<outil> est caché : l'API refuse cette action à toute clé.` suivi du refus de l'API. |

## Lectures de l'infrastructure

Ces outils lisent les datacenters, l'inventaire et la carte. Détail dans [Outils de Claude par zone](mcp-outils.md#infrastructure).

## Lectures des VM et CT

Ces outils lisent la fiche d'une VM ou d'un conteneur. Détail dans [Outils de Claude par zone](mcp-outils.md#vm-et-ct).

Du fichier `.env` d'une pile, seuls les noms des variables sont rendus. Les VM d'une action groupée passent par le même périmètre que l'API.

## Lectures du stockage, de Ceph et de PBS

Vous trouverez ici la libération de RAM, les déménagements, les sauvegardes, Ceph et les serveurs PBS. Détail dans [Outils de Claude par zone](mcp-outils.md#stockage).

- `check_relocation` prend les cartes en texte (`cards`, `n° de VM, clé de la carte, réseau d'arrivée, adresse`), de même que les n° d'arrivée (`numbers`, `départ:arrivée` ou `départ:auto`).
- `get_relocation_plan` et `check_relocation` vérifient la fonction « Migration des VM » sur chaque VM donnée.

| Outil | Rend |
|---|---|
| `get_ram_reclaim_analyse`, `get_ram_reclaim_node_summary`, `get_ram_reclaim_progress` | L'analyse, le résumé d'un nœud et le suivi d'une libération de RAM. |
| `get_relocation_plan`, `check_relocation`, `get_relocation_by_job`, `get_relocation_kept` | Plan, verdict des adresses, déménagements d'un job et VM gardées. |
| `get_backup_restore_options`, `get_backup_storage`, `get_datacenter_backup` | Choix de restauration d'un fichier, stockages de sauvegarde, sauvegardes par VM. |
| `get_ceph_datacenters`, `get_ceph_pause`, `get_ceph_log`, `get_ceph_encryption`, `get_ceph_plan`, `get_ceph_osd`, `get_ceph_failures`, `get_ceph_alerts`, `get_ceph_consistency`, `get_ceph_orphan`, `get_ceph_create_plan` | Ce que l'écran Ceph lit, sans rien changer. |
| `list_pbs`, `get_pbs`, `get_pbs_overviews`, `get_pbs_overview`, `get_pbs_updates`, `get_pbs_history`, `get_pbs_access`, `get_pbs_content`, `get_pbs_snapshots`, `get_pbs_guest_backups`, `get_pbs_tasks`, `get_pbs_simulate_prune`, `get_pbs_search`, `get_pbs_config`, `get_pbs_remote_fingerprint`, `get_pbs_sync_runs`, `get_pbs_mute` | Les lectures des serveurs PBS. |
| `get_pbs_restore_options`, `get_pbs_restore_tests`, `get_storage_nfs_exports`, `get_storage_pbs_fingerprint` | Restauration d'une sauvegarde PBS et ajout d'un stockage NFS ou PBS. |

## Lectures du stockage

Ces outils lisent les stockages eux-mêmes, champ par champ. Détail dans [Outils de Claude par zone](mcp-outils.md#stockage).

## Lectures des nœuds et de la maintenance

Ces outils préparent une maintenance ou l'ajout d'un nœud sans rien lancer. Détail dans [Outils de Claude par zone](mcp-outils.md#noeuds).

- Un aperçu ne lance rien, et l'ajout d'un nœud ne prend aucun mot de passe.
- Les aperçus et les essais de maintenance prennent des arguments simples : étapes séparées par des virgules, mode de mise à jour, redémarrage, VM non migrables, ordre des serveurs. Les choix fins par VM restent dans l'interface.

## Lectures des nœuds, des Outils, du réseau, du SDN et du pare-feu

Ces outils lisent la fiche d'un nœud, les aperçus des Outils et tout le réseau. Détail dans [Outils de Claude par zone](mcp-outils.md#noeuds) et [Réseau](mcp-outils.md#reseau).

Comme dans l'API, la carte de gestion est absente des nœuds et la vitesse des cartes d'un nœud est donnée. Le rapport Réseau se relit dans un job (`refresh`).

| Outil | Rend |
|---|---|
| `get_node_setting`, `get_node_ssh`, `get_node_ssh_script`, `get_node_tuning_datacenter`, `get_node_tuning_pbs` | Réglages d'un nœud, clé SSH de maintenance, version du script, optimisations. |
| `list_datacenters_nodes`, `get_datacenter_nodes`, `get_node`, `get_node_interfaces`, `get_node_disks`, `get_node_disk_sed`, `get_node_services`, `get_node_tasks` | Datacenters et nœuds, fiche d'un nœud, réseau, disques, services et tâches. |
| `preview_tool`, `get_tool_evacuated`, `get_tool_capacity`, `get_tool_updates` | Aperçu d'un outil, VM évacuées, capacité, mises à jour. |
| `get_firewall`, `get_firewall_node`, `get_firewall_node_log`, `get_firewall_group_usage`, `get_firewall_vnet`, `list_firewall_profile` | Pare-feu du datacenter, d'un nœud et d'un VNet, groupes, profils. |
| `get_network_report`, `get_network_alignment`, `get_network_pin_arrivals`, `get_sdn`, `get_sdn_vnet_ips` | Rapport Réseau, alignement des noms de ponts, SDN et adresses d'un VNet. |

## Lectures des opérations, des tâches et des jobs

Quand un geste lance un job, l'outil rend son numéro : ces lectures permettent de le suivre jusqu'au bout. Détail dans [Outils de Claude par zone](mcp-outils.md#jobs).

- `wait_job` attend la fin du job, au plus le réglage « Attente d'une tâche par Claude » (`seconds` le raccourcit). Il s'arrête aussi quand le job attend une personne. Si le job tourne encore, il le dit, et on le rappelle.
- Un job que la clé ne voit pas n'existe pas pour elle : c'est le même 404 que l'API.
- `get_job_output` et `get_job_journal` rendent les dernières lignes. `get_job_screen` rend la date, le type et la taille de la capture, pas l'image, qui reste dans l'application.
- `get_task_follow` ajoute la tâche à « Mes tâches » sans rien changer dans Proxmox.

| Outil | Rend |
|---|---|
| `list_planner`, `get_planner_agenda`, `get_planner`, `get_backup_planner`, `get_backup_planner_run` | Planificateur d'actions et de sauvegardes. |
| `list_jobs`, `get_job_history`, `get_job`, `wait_job` | Jobs récents, historique, un job, attendre un job. |
| `get_job_output`, `get_job_screen`, `get_job_journal` | Sortie, capture et journal d'une étape ou d'un job. |
| `get_operation` | Une opération par son n°. |
| `get_task_page`, `get_task_gone_guest_page`, `get_task_guest_life`, `get_task_gone_guest_life`, `get_task_tracked`, `get_task_follow` | Page Tâches, vie d'une VM, tâches suivies. |

## Lectures de la Santé, de l'audit et des rapports

Ces outils donnent les points de la Santé, le journal d'audit et le rapport de charge. Détail dans [Outils de Claude par zone](mcp-outils.md#sante).

- Le journal d'audit reste limité aux datacenters que la clé lit.
- `refresh_health`, `refresh_health_target` et `refresh_load_report` relisent Proxmox sans rien y changer, au débit « strict ».
- `export_audit` rend le CSV des dernières entrées (`limit`, au plus le réglage d'export). L'export est lui-même audité.
- `get_load_report` rend un bloc par datacenter, avec l'heure la plus chargée, sans la carte de chaleur heure par heure.
- `get_load_report_raw` liste les fichiers du zip, ou donne les premières lignes de l'un d'eux (`file`).

| Outil | Rend |
|---|---|
| `get_audit`, `get_audit_datacenters`, `get_audit_summary`, `export_audit`, `get_audit_guest_deletion`, `get_audit_guest_life` | Journal d'audit, résumé, export, suppression et vie d'une VM. |
| `refresh_health`, `refresh_health_target`, `get_health_status`, `get_health_history`, `get_health_decisions` | Vérifications de la Santé, état, historique, points ignorés. |
| `get_health_replication_plan`, `get_health_migrations`, `get_health_migration_plan` | Fenêtres de réplication et de relance d'une migration (rien n'est lancé). |
| `get_load_report`, `refresh_load_report`, `get_load_report_raw`, `get_load_report_eta`, `get_load_report_progress` | Rapport de charge. |
| `get_pilotage` | Chiffres du pilotage. |
| `get_report_history_runs`, `get_report_history_vulnerabilities` | Historique des rapports et des failles. |

## Lectures des rapports, des failles et du labo

Cette zone réunit les rapports, le scan des failles et les environnements de test. Détail dans [Outils de Claude par zone](mcp-outils.md#sante) et [Labo](mcp-outils.md#labo).

- Le mot de passe d'une VM du labo n'est jamais rendu. `get_lab_credentials` donne le compte seulement, et l'accès est audité comme à l'écran.
- Les relectures et le scan ne font que lire. Ils gardent leur débit « strict » ou « bulk », et leur job est visible dans Tâches (`scan_vulnerability` rend le n° du job).

| Outil | Rend |
|---|---|
| `get_report_mail`, `get_report_summary`, `refresh_report_backups`, `refresh_report` | Mail de rapport, accueil des Rapports, relectures des rapports Sauvegardes, PRA et mises à jour. |
| `get_vulnerability_mine`, `scan_vulnerability`, `refresh_vulnerability`, `get_vulnerability_mutes`, `get_vulnerability_ports`, `get_vulnerability_search` | Mes VM, scan et relecture des bases, sourdines, ports, logiciels installés. |
| `get_lab_vm_names`, `get_lab_pool`, `get_lab_capacity`, `get_lab_credentials`, `get_lab_job` | Noms de VM, pool, capacité, compte d'une VM, job d'un environnement. |
| `get_lab_admin_settings`, `get_lab_admin_datacenters`, `get_lab_admin_storages`, `get_lab_admin_guacamole_groups`, `get_lab_admin_template_access`, `get_lab_admin_quotas`, `get_lab_admin_environments` | Administration du labo : réglages, datacenters, stockages, Guacamole, accès aux templates, quotas, tous les environnements. |
| `get_lab_extension_requests`, `get_lab_extension_count_pending_requests` | Demandes de prolongation et leur nombre en attente. |

## Lectures de l'IA, des connecteurs, des réglages et du commun

Ces outils relisent la configuration de {app} et les services branchés. Détail dans [Outils de Claude par zone](mcp-outils.md#reglages).

- Se lisent « défini / non défini » : la clé de l'IA, le secret et l'adresse d'un webhook, le secret d'un fournisseur et le mot de passe de l'annuaire.
- Les variables d'une tâche ou d'un environnement Semaphore et les en-têtes du fichier Gatus sont masqués.
- Cinq actions de l'IA qui gardent ou effacent une conversation n'ont pas d'outil : expliquer, réessayer, noter un geste, effacer une conversation, tout effacer.

| Outil | Rend |
|---|---|
| `get_ai_status`, `list_ai_conversations`, `get_ai_conversation` | État de l'aide de l'IA et mes conversations. |
| `get_ai_load_advice`, `get_ai_capacity_advice`, `propose_ai_mail_template` | Pistes et modèles de l'IA (appel à l'API Claude, rien n'est gardé). |
| `get_connector_projects`, `get_connector_semaphore_readiness`, `get_connector_registry_readiness`, `get_connector_templates`, `get_connector_environments`, `get_connector_tasks`, `get_connector_task`, `get_connector_task_output`, `get_connector_connections`, `get_connector_monitors` | Semaphore, Guacamole et Uptime Kuma. |
| `get_notification_rule`, `get_notification_rule_pending`, `get_notification_silence`, `get_public_address`, `get_sign_in_method` | Notifications, adresse publique, méthodes de connexion. |
| `get_probe_alerts`, `get_probe_config`, `preview_probe_migration`, `get_probe_status`, `list_trash`, `list_webhooks`, `list_my_ssh_key` | Sondes, corbeille, webhooks, mes clés SSH. |

## Lectures de l'espace Clients, du registre et des partenaires

Ces outils lisent les fiches des clients, leurs opérations et les partenaires. Détail dans [Outils de Claude par zone](mcp-outils.md#clients).

- Un client hors du périmètre de la clé (droits, groupes d'objets) est inconnu, comme dans l'API.
- Les jetons, les invitations, les mots de passe et le JSON brut des règles de déploiement ne sont jamais écrits.
- `get_client_operation_run` rend les `limit` dernières lignes d'un passage. Un mot de passe, un jeton ou un en-tête d'autorisation y est masqué.
- `get_client_deploy_plan` prend les paramètres de l'opération en texte (`values`, `nom=valeur`) et ne les redit jamais. Il ne crée rien.

| Outil | Rend |
|---|---|
| `get_client_visible`, `get_clients_overview`, `get_client_alerts`, `get_client_support`, `get_client` | Clients visibles, tableau de bord, alertes, tableau du support, fiche d'un client. |
| `get_client_check`, `get_client_history`, `get_client_action_lock`, `get_client_arming` | Contrôles, historique, opération en cours et armement d'un client. |
| `list_client_operations`, `get_client_operation_my_runs`, `get_client_operation_run` | Opérations lançables, passages de la personne, un passage et son suivi. |
| `list_client_catalogs`, `get_client_catalog_templates`, `get_client_catalog_proposals` | Catalogue des opérations, templates Semaphore, propositions. |
| `get_client_deploy_setup`, `get_client_deploy_plan`, `get_client_deploy_recovery` | Assistant de déploiement d'un client : règles, plan, reprise. |
| `list_client_directory_group`, `get_client_directory_group_search`, `preview_client_directory_group` | Groupes de l'annuaire des clients reliés, recherche, aperçu. |
| `list_client_registry`, `get_client_registry_datacenters`, `get_client_registry_semaphore_environments`, `preview_client_registry_import`, `preview_client_registry_semaphore_import` | Registre des clients et aperçus d'import (rien n'est créé). |
| `list_partners`, `get_partner` | Partenaires et leur fiche. |

## Gestes sur l'infrastructure et les VM

Ces gestes modifient l'infrastructure ou les réglages liés à une VM. Détail dans [Outils de Claude par zone](mcp-outils.md#gestes-infrastructure).

Un geste vers Proxmox demande l'armement en production. Un geste propre à l'application n'en demande pas : reverse proxy, liens web, journal du certificat, suppression prévue d'un snapshot.

| Outil | Rend |
|---|---|
| `import_certificate_node`, `fix_cloud_template`, `download_iso`, `delete_iso`, `run_replication`, `update_replication`, `set_replication_enabled`, `delete_replication`, `set_guest_defender`, `remove_guest_remains_ha` | `<geste> : c'est lancé.`, la tâche Proxmox et le n° de l'opération s'il y en a. |
| `start_cloud_model`, `eject_iso`, `move_iso`, `start_ready_template`, `undo_ready_template`, `delete_guest_packages_snapshots` | Le job lancé, ses étapes et son n° ; le suivre avec `get_job`. |
| `create_cluster_ha`, `update_cluster_ha`, `delete_cluster_ha`, `create_cluster_backup_job`, `delete_cluster_backup_job`, `change_cluster_backup_jobs`, `save_cluster_options`, `rename_iso`, `create_pool`, `update_pool`, `delete_pool`, `enable_proxmox_alert`, `disable_proxmox_alert`, `allow_ready_template_snippets` | `<objet> : fait.` puis l'objet relu, une ligne par élément. |
| `run_cluster_backup_job` | `<sauvegarde> : c'est lancé.` ; les tâches se suivent avec `list_tasks`. |
| `accept_certificate_fingerprint`, `audit_certificate_wilco`, `cancel_guest_packages_auto_delete` | `<objet> : fait.` |
| `add_reverse_proxy_config`, `update_reverse_proxy_config`, `delete_reverse_proxy_config`, `generate_web_link` | `<objet> : fait.` puis la ligne du proxy (secret « défini » ou non) ou des liens. |
| `review_ready_template`, `read_reverse_proxy` | Le contrôle ou la lecture, une ligne par fait ; rien n'est créé ni changé. |
| Production sans accord | `Rien n'est fait` et le lien de la demande d'armement ; rappeler l'outil après le clic. |

## Écritures des VM et CT

Ces outils changent la configuration d'une VM ou d'un conteneur, sous armement en production. Détail dans [Outils de Claude par zone](mcp-outils.md#vm-et-ct).

- Une valeur omise garde la valeur actuelle (disque, carte, options d'un conteneur, pare-feu).
- Le nom à recopier est la clé du disque ou de la carte, sinon le nom de la VM.

| Outil | Rend |
|---|---|
| `set_guest_onboot`, `set_guest_startup`, `set_guest_agent`, `set_guest_cpu_type`, `set_guest_io_limits`, `set_guest_nic_link`, `revert_guest_pending_config`, `set_guest_notes`, `set_guest_tags`, `set_guest_pool`, `set_guest_protection`, `convert_guest_to_template`, `set_guest_cdrom`, `remove_guest_disk`, `update_guest_disk`, `detach_guest_disk`, `attach_guest_disk`, `set_guest_boot_order`, `add_guest_cloud_init_drive`, `update_guest_network`, `remove_guest_network`, `update_guest_container_options` | `<Quoi> : c'est lancé.`, puis la tâche Proxmox (`wait_task`) et le n° de l'opération. |
| `add_guest_mount_point`, `convert_guest_container`, `add_guest_device`, `set_guest_user_password`, `set_guest_firewall`, `set_guest_firewall_options`, `add_guest_firewall_rule`, `update_guest_firewall_rule`, `delete_guest_firewall_rule`, `migrate_guest_and_move_disks`, `move_guest_disk`, `move_guest_disks`, `set_guest_ha`, `remove_guest_ha`, `repair_guest_ha`, `unlock_guest`, `answer_relocation`, `keep_relocation`, `delete_relocation_kept`, `return_relocation` | Pareil ; un job ajoute ` Job : <id> ; attendre sa fin avec wait_job.` ; `keep_relocation` : `<VM> (<n°>) : gardée arrêtée à <datacenter> jusqu'au <date>.` |

## Écritures du stockage, des jobs, de la Santé et des rapports

Ces écritures servent surtout à relancer ce qui est arrêté ou en échec. Détail dans [Outils de Claude par zone](mcp-outils.md#ecritures-stockage-jobs).

- Demandent l'armement en production : allumer un PBS, relancer son service, arrêter une tâche, répliquer ou relancer une migration. Le reste s'écrit dans l'application seule.
- Le nom à recopier est le nœud, le nom du datacenter ou le n° de l'alerte.
- La 2FA de root est refusée : son secret ne passe jamais par un agent.
- Un job inconnu est refusé, avec une trace.

| Outil | Rend |
|---|---|
| `power_pbs_mute_on`, `save_pbs_mute_card` | `<objet> : fait.` puis l'état du PBS relu (carte sans mot de passe, alimentation). |
| `restart_pbs_mute_service`, `remove_load_capacity_plan_target`, `save_load_capacity_plan_reference`, `remove_load_capacity_plan_reference`, `reactivate_health`, `delete_log_alert`, `unmute_vulnerability` | `<objet> : fait.` |
| `cancel_job` | L'interruption demandée, ou « déjà fini ». |
| `stop_task`, `replicate_health`, `rerun_health` | `<geste> : c'est lancé.`, la tâche Proxmox et le n° de l'opération s'il y en a. |
| `ignore_health`, `ignore_report_pra_risk`, `save_load_capacity_plan_target`, `create_log_alert`, `update_log_alert`, `save_report_mail`, `mute_vulnerability` | `<objet> : fait.` puis l'objet enregistré, une ligne par fait. |
| `preview_log_alert`, `values_report_mail`, `test_report_mail` | Le résultat, une ligne par fait ; rien n'est enregistré. |
| `preview_report_mail` | `Objet : …` puis le texte du mail, une ligne par paragraphe, jamais de HTML. |
| `start_health_root_totp`, `apply_health_root_totp` | Toujours un refus : la 2FA de root se pose dans l'application. |
| Production sans accord | `Rien n'est fait` et le lien de la demande d'armement ; rappeler l'outil après le clic. |

## Écritures du Labo, des réglages et du commun

Ces outils agissent sur les environnements de test et sur les réglages communs. Détail dans [Outils de Claude par zone](mcp-outils.md#ecritures-labo).

- Aucun ne demande d'armement. Le service du labo refuse un datacenter de production non armé, et les réglages ne parlent pas à Proxmox.
- Une suppression ou un retour en arrière demande le nom recopié.
- L'adresse et le secret d'un webhook ne sont jamais rendus, ni notés à l'audit.

| Outil | Rend |
|---|---|
| `reset_lab`, `promote_lab`, `create_lab_snapshot`, `restore_lab_snapshot`, `delete_lab_snapshot`, `skip_lab_shutdown`, `set_lab_options`, `set_lab_note` | `<geste> : fait.` puis l'environnement relu, et le job à suivre avec `wait_job`. |
| `request_lab_extension`, `grant_lab_extension`, `refuse_lab_extension` | `<geste> : fait.` puis la demande de prolongation. |
| `save_lab_admin_settings`, `add_lab_admin_template_access`, `create_lab_admin_model`, `update_lab_admin_model`, `save_lab_admin_quotas` | `<objet> : fait.` puis l'objet enregistré, une ligne par fait. |
| `remove_lab_admin_template_access`, `remove_lab_admin_template`, `delete_lab_admin_model`, `erase_trash`, `delete_webhook`, `delete_my_ssh_key` | `<objet> : fait.` |
| `save_notification_rule`, `set_notification_silence`, `clear_notification_silence`, `set_probe_paused`, `set_probe_vm_paused`, `set_probe_alerts`, `write_probe_config`, `restore_trash`, `add_webhook`, `update_webhook`, `add_my_ssh_key` | `<objet> : fait.` puis l'objet enregistré (secrets : « défini » seulement). |
| `migrate_probe`, `empty_trash` | `<geste> : fait.` ; `empty_trash` sans `previewId` ne fait rien et rend l'aperçu et son identifiant. |
| `test_webhook_new`, `test_webhook` | Réussi ou non, le message et la référence de livraison ; jamais l'adresse. |

## Gestes sensibles : stockage et Ceph

Ces gestes peuvent effacer des données : chacun demande l'armement en production. Détail dans [Outils de Claude par zone](mcp-outils.md#gestes-stockage-ceph).

- Il faut la fonction de maintenance des nœuds sur le datacenter entier, même pour un seul OSD.
- Retirer ou purger un stockage, retirer un OSD et effacer un disque orphelin demandent le nom recopié. La purge rend d'abord son aperçu.
- La clé générée par Proxmox est refusée. Le trousseau et une clé collée ne sont jamais rendus.

| Outil | Rend |
|---|---|
| `add_storage`, `purge_storage`, `edit_ceph_pool`, `create_ceph_pool`, `create_ceph_fs`, `restart_ceph_osd`, `stop_ceph_osd`, `start_ceph_osd`, `add_ceph_osds`, `recreate_ceph_osd`, `remove_ceph_osd`, `wipe_ceph_orphan`, `unblock_ceph`, `start_ceph`, `repair_ceph`, `sites_ceph`, `align_ceph` | `<objet> : opération « … » lancée`, son n° et `Job : <id>` à suivre avec `wait_job`. |
| `edit_storage`, `remove_storage`, `apply_ceph_pg`, `set_ceph_autoscale`, `set_ceph_pause`, `set_ceph_quota`, `scrub_ceph`, `repair_ceph_pg` | `<objet> : c'est lancé.`, la tâche Proxmox et le n° de l'opération s'il y en a. |
| `purge_storage` sans `previewId` ou avec un ancien | `Rien n'est purgé`, l'identifiant, puis l'aperçu, une ligne par VM. |
| `cifs_storage_shares` | Un partage par ligne. |
| `clean_ceph_alerts` | Plantages archivés, événements en sourdine, santé, puis les alertes qui restent. |
| `add_storage_with_key` | Toujours un refus : ce stockage s'ajoute dans l'application. |
| Production sans accord | `Rien n'est fait` et le lien de la demande d'armement ; rappeler l'outil après le clic. |

## Écritures sensibles : PBS et restaurations

Vous trouverez ici les gestes sur les serveurs PBS et les restaurations. Détail dans [Outils de Claude par zone](mcp-outils.md#ecritures-pbs).

- Les droits se vérifient sur le PBS, le datastore ou la VM.
- Un geste sur un PBS de production demande l'armement de ce PBS, par le lien de la demande. La synchro entre deux PBS demande les deux.
- Une restauration ou un geste sur une sauvegarde de VM demande l'armement du datacenter.
- Ajouter, retirer ou tester un serveur PBS n'écrit que dans {app}, comme l'aperçu d'une purge.
- Supprimer, éteindre, remplacer un fichier ou formater un disque demande `confirmName`.

| Outil | Rend |
|---|---|
| `create_pbs`, `update_pbs` | `<objet> : fait.` puis la fiche du serveur (secret : « défini » seulement). |
| `delete_pbs` | Le serveur retiré de wilco. |
| `test_pbs`, `preview_pbs_prune_job` | Le résultat, une ligne par fait ; rien n'est enregistré. |
| `power_pbs`, `garbage_pbs_collect`, `verify_pbs`, `prune_pbs`, `create_pbs_namespace`, `create_pbs_datastore`, `save_pbs_job`, `delete_pbs_job`, `run_pbs_job`, `add_pbs_remote`, `delete_pbs_remote`, `create_pbs_sync_pair`, `restore_backup_restore`, `restore_pbs_restore`, `update_guest_backup_volumes`, `delete_guest_backup_volumes` | `<geste> : c'est lancé.`, la tâche (`wait_task`) ou le job (`wait_job`) et le n° de l'opération s'il y en a. |
| `upgrade_pbs`, `run_pbs_groups`, `test_pbs_restore` | Le job lancé, ses étapes et son n° (`wait_job`). |
| `run_pbs_groups` pour supprimer, sans le nombre et la date | Ce que tient chaque groupe, et la forme à renvoyer (`vm/100@12@1793700000`). |
| `run_pbs_snapshot` | `<objet> : fait.` |
| `list_backup_file`, `get_backup_file_search` | `chemin : nature, taille, date`, une ligne par élément ; recherche coupée au plafond : dit. |
| `get_backup_file_access` | Les droits qui manquent au jeton, ou que rien ne manque. |
| `restore_backup_file` | Où le fichier est écrit, l'ancien gardé, relu ou non. |
| `prune_pbs` sans `previewId` ou avec un ancien | `Rien n'est purgé`, l'identifiant, puis ce que la purge retirerait. |
| Production sans accord | `Rien n'est fait` et le lien de la demande d'armement ; rappeler l'outil après le clic. |

## Gestes sensibles : pare-feu

Ces gestes règlent le pare-feu, avec les protections de l'écran. Détail dans [Outils de Claude par zone](mcp-outils.md#gestes-pare-feu).

- Il faut la fonction de maintenance des nœuds sur le datacenter entier.
- Chaque geste vers Proxmox demande l'armement en production, et la demande nomme aussi la portée.
- {app} refuse de couper son propre accès, et le retour automatique du pare-feu s'applique.
- Le profil et les accès du rapport Réseau s'enregistrent dans {app} seulement.

| Outil | Rend |
|---|---|
| Outils `*_firewall_*` du datacenter, d'un nœud, d'un groupe ou d'un VNet | `Pare-feu <portée> du datacenter <nom> : fait.` et le n° de l'opération. |
| `create_firewall_profile`, `add_network_access_*`, `update_network_access_*` | `<objet> : fait.` puis l'objet enregistré (secret : « défini » seulement). |
| `delete_network_access_*` | `<objet> : fait.` |
| `read_network_access_*` | Réussi ou non, et le message de la lecture. |
| Production sans accord | `Rien n'est fait` et le lien de la demande d'armement ; rappeler l'outil après le clic. |

## Gestes sensibles : en masse, Outils, étapes des jobs et planificateur

Un seul appel peut toucher beaucoup de VM : l'aperçu vient donc toujours en premier. Détail dans [Outils de Claude par zone](mcp-outils.md#sensibles-masse).

- Le geste demande l'armement de chacune de ses VM. Une VM hors de vos droits est comptée, jamais nommée.
- Supprimer le dernier snapshot de chaque VM demande de recopier le texte de l'écran. Supprimer une programmation demande son nom.

| Outil | Rend |
|---|---|
| `get_guests_delete_plan`, `get_guests_bulk_migration_plan` | Le plan, une ligne par fait. |
| `get_guests_protected` | Une ligne par VM protégée. |
| `bulk_guests_*`, `apply_cpu_bulk`, `apply_ram_reclaim`, `apply_tool` (sans `previewId` ou périmé) | `Aperçu (<geste>) : N VM du datacenter …`, une ligne par VM, les écartées comptées, puis le `previewId`. |
| `bulk_guests_power`, `bulk_guests_ha`, `bulk_guests_backup`, `bulk_guests_ram_reduction` | `<geste> : N faites, N en échec, N laissées de côté.` puis une ligne par VM. |
| `bulk_guests_*_job`, `bulk_guests_migrate`, `apply_cpu_bulk`, `apply_ram_reclaim`, `apply_tool` | L'opération lancée, son n°, et le job à suivre avec `wait_job`. |
| `preview_cpu_bulk` | L'aperçu et son `previewId`. |
| `refresh_tool_updates` | La tâche Proxmox à suivre avec `wait_task`. |
| `create_planner`, `update_planner`, `delete_planner`, `pause_planner`, `resume_planner` | `Programmation « … » créée (id N).` (modifiée, supprimée, en pause, reprise). |
| `resolve_job_manual`, `pass_job_step`, `continue_job`, `retry_job_phase`, `retry_job_step` | `<geste> : fait. Job « … » : <état>.` et le job à suivre avec `wait_job`. |

## Gestes sensibles : réseau et SDN

Une erreur ici peut couper un nœud ou un cluster : la personne recopie le nom de ce qu'elle change. Détail dans [Outils de Claude par zone](mcp-outils.md#gestes-reseau-sdn).

- Il faut la fonction de maintenance des nœuds sur le datacenter. Pour le réseau d'un nœud, elle est vérifiée sur le datacenter entier.
- Chaque geste vers Proxmox demande l'armement en production. Le rapport Réseau (appareils, tunnels, VLAN) n'écrit que dans {app}, sans armement.
- **Nom à recopier** : le cluster pour un lien corosync, le datacenter pour annuler les changements du SDN. Pour supprimer un appareil, un tunnel, une interface, une zone ou un VNet, c'est son propre nom.
- « Appliquer » le SDN rend d'abord l'aperçu et son `previewId`.

| Outil | Rend |
|---|---|
| `edit_corosync_link`, `remove_corosync_link`, `apply_network_alignment`, `apply_sdn`, `create_sdn_vnet_job` | `<objet> : opération « … » lancée`, son n° et `Job : <id>` à suivre avec `wait_job`. |
| `apply_sdn` sans `previewId` ou avec un ancien | `Rien n'est appliqué`, l'identifiant, puis un changement en attente par ligne. |
| `save_node_network`, `delete_node_network`, `cancel_node_network`, `apply_node_network`, `keep_node_network`, `revert_node_network` | `Réseau de <nœud> : fait.` puis le réseau du nœud relu. |
| `create_sdn_zone`, `update_sdn_zone`, `delete_sdn_zone`, `create_sdn_vnet`, `update_sdn_vnet`, `delete_sdn_vnet`, `create_sdn_subnet`, `update_sdn_subnet`, `reserve_sdn_ip`, `release_sdn_ip`, `rollback_sdn` | `<objet> : fait.` |
| `add_network_device`, `update_network_device`, `delete_network_device`, `add_network_tunnel`, `update_network_tunnel`, `delete_network_tunnel`, `save_network_vlan` | `<objet> : fait.` (identifiant donné à l'ajout). |
| Production sans accord | `Rien n'est fait` et le lien de la demande d'armement ; rappeler l'outil après le clic. |

## Gestes sensibles : maintenance, courant et cartes de gestion

Ces gestes arrêtent ou redémarrent des serveurs. Détail dans [Outils de Claude par zone](mcp-outils.md#sensibles-maintenance).

- Une maintenance rend d'abord son aperçu et son `previewId`.
- Avec un droit sur un seul nœud, par un groupe d'objets, vous lancez la maintenance de ce nœud. Les VM des autres sont comptées, jamais nommées.
- La copie de l'hôte, l'arrêt complet et l'arrêt ou le redémarrage forcé d'un nœud demandent le nom recopié.

| Outil | Rend |
|---|---|
| `start_maintenance`, `schedule_maintenance`, `start_maintenance_cluster` (sans `previewId` ou périmé) | `Rien n'est fait. previewId : …`, puis l'aperçu ou le plan, une ligne par fait. |
| `launch_helper_script`, `start_maintenance`, `resume_maintenance`, `start_maintenance_cluster`, `start_cluster_node_*`, `shutdown_cluster_power`, `start_cluster_power`, `update_node_hardware_firmware` | L'opération lancée, son n°, et le job à suivre avec `wait_job`. |
| `schedule_maintenance` | `Maintenance programmée (id N) : …, le …`. |
| `cancel_maintenance_schedule`, `dismiss_maintenance_return` | `Programmation N annulée.`, `Retour ignoré sur … : N VM restent où elles sont.` |
| `backup_host_backup`, `restore_host_backup`, `set_maintenance_ha_migrate_policy`, `forget_cluster_power`, `save_node_hardware_card`, `power_node_hardware_*` | `<geste> : fait.` puis l'objet relu, une ligne par fait. |
| `test_node_hardware_card` | Le résultat de la lecture, une ligne par fait. |

## Gestes sensibles : nœuds et secrets des VM

Vous trouverez ici les gestes sur les nœuds et sur les mots de passe des VM. Détail dans [Outils de Claude par zone](mcp-outils.md#sensibles-noeuds).

- Un nœud d'un groupe d'objets n'ouvre que ce nœud.
- Chaque geste vers un nœud, un PBS ou une VM demande l'armement en production.
- Retirer un nœud, supprimer la clé SSH ou une clé de l'équipe demande le nom recopié.
- Un mot de passe root ou cloud-init s'écrit seulement : il n'est ni rendu ni audité. Les secrets sont masqués dans la configuration générée, les erreurs et les journaux.

| Outil | Rend |
|---|---|
| `join_node_join`, `resume_node_join`, `remove_node_removal`, `start_node_ssh_script_pbs` | L'opération lancée, son n°, et le job à suivre avec `wait_job`. |
| `create_node_device_mapping`, `fix_node_onboarding`, `fix_node_setting`, `set_node_tuning_governor`, `remove_node_tuning_*` | `<objet> : fait.` puis l'état relu, une ligne par fait. |
| `set_cloud_init`, `regenerate_cloud_init` | `Cloud-init de <VM> : c'est lancé.`, la tâche Proxmox et le n° de l'opération. |
| `get_cloud_init` | Une ligne par fait ; mot de passe : `défini` ou `non défini`. |
| `get_logs`, `get_logs_context`, `get_guest_errors`, `run_ai_command` | Une ligne par message, secrets remplacés par `<secret>`. |
| Production sans accord | `Rien n'est fait` et le lien de la demande d'armement ; rappeler l'outil après le clic. |

## Gestes sensibles : Docker et datacenters

Ces outils agissent sur les hôtes Docker et sur la liste des datacenters. Détail dans [Outils de Claude par zone](mcp-outils.md#gestes-docker) et [datacenters](mcp-outils.md#gestes-datacenters).

- Un hôte Docker est sa VM : les droits se vérifient sur elle. Pour les datacenters, il faut la fonction qui les gère.
- Les gestes Docker armés à l'écran le sont aussi ici, avec la VM hôte et la pile ou les conteneurs nommés. Un geste groupé rend d'abord son aperçu.
- Ne demandent pas d'armement : connecter, essayer, tester ou oublier un hôte, gérer la clé, lire un compose à une adresse.
- Un datacenter s'ajoute, se colore, se teste ou se retire dans {app} seulement. Seule sa sortie de la production est armée.
- Un fichier `.env` n'est jamais rendu ni journalisé. Les journaux et le terminal Docker n'ont pas d'outil.
- `change_docker_host` supprime une pile sans conteneurs seulement avec `withFolder: true`, car tout son dossier part avec elle.

| Outil | Rend |
|---|---|
| `bulk_docker_host_power`, `change_docker_host`, `bulk_docker_host_change`, `create_docker_host_stack`, `apply_docker_host`, `revert_docker_host`, `clean_docker_host`, `copy_docker_host_stack` | `<objet> : opération « … » lancée`, son n° et `Job : <id>` à suivre avec `wait_job`. |
| `bulk_docker_host_power`, `bulk_docker_host_change` sans `previewId` ou avec un ancien | `Rien n'est fait`, l'identifiant, puis un conteneur par ligne avec son état. |
| `key_docker` | Clé publique et empreinte. |
| `save_docker_host`, `test_docker_host`, `try_docker_host`, `install_docker_host_key` | La connexion relue, ou l'issue de l'essai. |
| `forget_docker_host`, `save_docker_host_files`, `set_datacenter_color` | `<objet> : fait.` |
| `compose_docker_host_url` | Les lignes du compose.yaml lu. |
| `create_datacenter`, `update_datacenter` | `Datacenter <nom> : fait.` puis sa fiche (secret : défini ou non). |
| `delete_datacenter` | `Datacenter <nom> retiré de l'application`. |
| `test_datacenter`, `start_datacenter_token_rights`, `test_public_address` | Le résultat du test ou de la vérification, sans détail technique brut. |

## Droits, annuaire et droits de connexion

Claude peut relire qui a quel droit, sans jamais le changer. Détail dans [Outils de Claude par zone](mcp-outils.md#lectures-droits).

- Il faut la fonction « Droits et comptes » sur tout. Une clé limitée à des groupes d'objets n'a pas ces outils.
- N'ont pas d'outil et restent aux personnes : les droits, les groupes d'objets et reliés, les demandes d'accès (code à 4 chiffres), les mandats, le périmètre d'une clé et l'armement.

| Outil | Rend |
|---|---|
| Lectures `get_*`, `list_object_groups`, `search_objects` | Une ligne par élément, « Clé : valeur », coupées à `limit`. |
| `preview_object_group_change`, `preview_object_group_delete`, `preview_sign_in_rights_change`, `preview_sign_in_rights_link`, `preview_sign_in_rights` | L'aperçu, une ligne par fait ; rien n'est changé. |
| `preview_object_group_change` avec un objet illisible | `Objet illisible : « … »` et la forme attendue `nature:identifiant`. |

## Gestes sensibles : réglages et intégrations

Rien ici ne parle à Proxmox, donc aucun armement n'est demandé. Détail dans [Outils de Claude par zone](mcp-outils.md#sensibles-reglages).

- Les droits sont ceux de l'écran : réglages, intégrations, export de la configuration ou coûts du pilotage.
- La clé de l'IA, les jetons de Grafana et de Loki, le secret d'une intégration et le mot de passe d'un export ne ressortent jamais.
- L'export ne contient ni secret ni base. L'import et la création du jeton de Prometheus restent à l'écran.
- Une clé ne peut changer ni les réglages de sécurité ni l'adresse de l'application.
- Pour retirer la clé de l'IA ou le jeton de collecte, la personne recopie « Claude » ou « Prometheus ».

| Outil | Rend |
|---|---|
| `get_ai_key`, `get_grafana`, `get_loki`, `get_prometheus_collect`, `get_configuration_transfer_demo`, `test_grafana`, `test_loki` | Une ligne par fait « Clé : valeur », un secret seulement « défini » ou non. |
| `list_settings`, `list_pilotage_settings`, `list_integrations`, `get_configuration_transfer` | Une ligne par paramètre, intégration ou partie, coupée à `limit`. |
| `set_ai_key`, `delete_ai_key`, `set_grafana_token`, `set_loki_secret`, `push_grafana`, `save_integration`, `delete_prometheus_collect`, `load_configuration_transfer_demo` | `<objet> : fait.` puis l'état relu. |
| `set_setting`, `reset_setting`, `set_pilotage_setting`, `reset_pilotage_setting` | `Paramètre « <libellé> » : fait.`, la ligne du paramètre et `Avant : <valeur>`. |
| `export_configuration_transfer` | Nom du fichier et parties, puis le contenu du .zip en base 64 sur la dernière ligne. |
| `verify_configuration_transfer`, `test_integration` | Le bilan partie par partie, ou le résultat du test, sans détail technique ni code de confirmation. |

## Gestes sensibles : clients et partenaires

Ces gestes suivent la vie d'un client, de son déploiement à sa destruction. Détail dans [Outils de Claude par zone](mcp-outils.md#sensibles-clients).

- L'armement suit l'écran : la demande vise le client pour sa fiche, le datacenter pour une reprise ou le réseau.
- Un déploiement rend d'abord son plan et son `previewId`.
- Détruire, abandonner, supprimer une fiche ou un partenaire demande le code ou le nom recopié.
- Une valeur saisie n'est jamais rendue ni tracée.

| Outil | Rend |
|---|---|
| `deploy_client_deploy`, `deploy_client_network` (sans `previewId` ou périmé) | `Rien n'est fait. previewId : …`, puis le plan, une ligne par fait. |
| `deploy_client_network` | Le réseau lancé, son n°, et le job à suivre avec `wait_job`. |
| Autres gestes | `<objet> : fait.` puis ce que rend le service, une ligne par fait. |
| `list_detected_clients`, `get_client_*` | Une ligne par fait, jamais un mot de passe ni un jeton. |

## Montée de version, mandats, Santé, planificateur et paquets

Vous trouverez ici les montées de version et les dernières fonctions ajoutées. Détail dans [Outils de Claude par zone](mcp-outils.md#trous).

- Pour un nœud, appelez d'abord `validate_node_major_upgrade`. Le lancement rend l'état et son `previewId`, puis demande le nom du datacenter recopié et l'armement du nœud nommé.
- La montée d'une VM et l'exécution immédiate d'une programmation demandent le nom recopié, et l'armement comme à l'écran.

| Outil | Rend |
|---|---|
| `start_node_major_upgrade` (sans `previewId` ou périmé) | `Rien n'est fait. previewId : …`, puis l'état, une ligne par fait. |
| `start_node_major_upgrade`, `start_guest_dist_upgrade`, `run_planner_now` | L'opération lancée, son n°, et le job à suivre avec `wait_job`. |
| `add_app_package`, `verify_app_package` | `Paquet d'application <nom> <version> : fait.` puis le paquet relu. |
| Autres outils | Une ligne par fait ; `get_health_fix_rows` : une ligne par point. |

## Attente, mises à jour et audit d'une VM

Ces trois outils ne font que lire : ils attendent une opération ou renseignent sur une VM.

| Outil | Rend |
|---|---|
| `wait_task` | Le journal comme `get_task_log` (`Tâche UPID : état. Dernières lignes…`) après avoir attendu la fin de la tâche ; encore en cours à la fin de l'attente, une dernière ligne `Toujours en cours après N s…`. |
| `get_guest_updates` | Quatre lignes : `Mises à jour en attente`, `Redémarrage requis`, `Mise à jour par update_guest_packages`, puis `Windows Update` et `winget` s'il y en a. |
| `get_guest_audit` | Une ligne par opération, la plus récente d'abord : `heure · personne · action · résultat · détail`. |
