# Outils de Claude par zone {#mcp-outils}

Cette page est le catalogue des outils que Claude reçoit quand vous le branchez à {app}. Cherchez-y ce qu'il sait lire ou faire dans une zone, et le nom exact de l'outil. Chaque outil reprend une action de l'écran, avec les mêmes droits, le même armement et les limites de votre clé.

## En résumé {#en-resume}

- **[Brancher Claude Code](#brancher)** : créer une clé et connecter le serveur MCP.
- **[Infrastructure](#infrastructure), [VM](#vm-et-ct), [stockage](#stockage), [nœuds](#noeuds) et [réseau](#reseau)** : lire l'état du parc et agir sur les VM.
- **[Santé](#sante) et [jobs](#jobs)** : comprendre une alerte et suivre une opération.
- **[Labo](#labo) et [clients](#clients)** : consulter les environnements de test et les clients.
- **[Gestes sur l'infrastructure](#gestes-infrastructure)** : modifier, supprimer ou relancer, avec l'accord d'une personne en production.
- **[Gestes sensibles](#sensibles-masse)** : agir en masse, sur les nœuds, le pare-feu ou Docker.
- **[Réglages](#reglages)** : lire les paramètres et les intégrations, sans jamais voir un secret.

## Brancher Claude Code {#brancher}

Trois étapes suffisent pour que Claude Code réponde sur votre parc. Le détail, les premiers outils et des exemples sont dans [{app} par Claude](labo-mcp.md#brancher-claude-code).

1. Dans **Mon compte › Clés API/MCP**, tapez un **Nom**, choisissez les **Droits**, puis cliquez **Créer**.

   ![Nom et droits de la clé](images/labo-mcp-2.png)

2. Copiez la commande affichée (la clé ne s'affiche qu'une fois) et lancez-la dans un terminal.

   ![La clé et la commande](images/labo-mcp-3.png)

3. Dans Claude Code, tapez `/mcp` : **wilco** est connecté, avec les outils de vos rôles.

## Bon à savoir {#bon-a-savoir}

- **Armement** : en production, un geste armé ne fait rien au premier appel. L'outil rend un lien, et une personne accorde la demande avec sa passkey.
- **Nom recopié** : pour supprimer ou retirer, la personne tape elle-même le nom exact de l'objet.
- **Aperçu** : certains gestes rendent d'abord un aperçu et son `previewId`. Ils n'agissent qu'avec ce `previewId`, qui ne vaut que pour la clé qui l'a demandé et jusqu'au redémarrage de l'API.
- **Secrets** : un mot de passe, un jeton ou une clé privée n'est jamais rendu.

## Infrastructure {#infrastructure}

Ces outils donnent la vue d'ensemble : les datacenters, l'inventaire, la carte et les gestes communs.

| Outil | Effet |
|---|---|
| `describe_key` | Ce que peut faire cette clé : ses droits, ses groupes d'objets, ce qui lui est fermé. |
| `get_availability` | Disponibilité des hôtes, clusters et PBS sur 30 jours, 90 jours et 12 mois. |
| `get_cloud_models` | Modèles cloud-init d'un datacenter : état, date de l'image, clones liés. |
| `get_latest_cloud_models` | Image la plus récente de chaque modèle suivi, et où elle est présente. |
| `get_cluster_ha` | Règles d'affinité de nœud ou groupes HA, et ressources HA. |
| `get_cluster_folders` | Un dossier d'un hôte : existe, place libre, sous-dossiers. |
| `get_cluster_options` | Options du datacenter sous leur nom Proxmox. |
| `get_connectivity` | État de connexion de chaque datacenter et PBS : ping, quorum, nœuds en ligne. |
| `get_datacenter` | Fiche d'un datacenter, sans jeton ni secret. |
| `get_datacenter_overview` | Vue d'un datacenter : totaux, HA, nœuds, stockages. |
| `get_datacenter_guest_ips` | Adresses IP des VM, d'après le dernier rapport Réseau. |
| `get_datacenter_guest_vnets` | VNets des VM, d'après le dernier rapport Réseau. |
| `get_datacenter_guest_agent_gaps` | VM sans agent QEMU qui répond, avec la raison. |
| `get_datacenter_guest_agent_triage` | Triage de l'agent invité (relecture avec refresh). |
| `get_datacenter_token_rights_progress` | Avancement d'une vérification des droits du jeton Proxmox. |
| `get_app_status` | État de {app} : cœur, base, portail, connecteurs, alertes. |
| `get_node_rights` | Droits du jeton et de la clé de maintenance sur un nœud. |
| `get_docker_host_rights` | Droits du compte SSH sur un hôte Docker. |
| `list_isos` | ISO d'un datacenter, place et VM qui les utilisent. |
| `list_service_links` | Liens entre services vus dans les VM, Docker et pare-feu. |
| `list_guest_links` | Liens entrants et sortants d'une VM. |
| `list_pools` | Pools d'un datacenter : VM, stockages, commentaire. |
| `get_proxmox_alerts` | État des alertes natives de Proxmox d'un datacenter. |
| `get_ready_template_options` | Choix pour un modèle prêt : images, VM, nœuds, stockages. |
| `list_replication_jobs` | Jobs de réplication : cible, état, dernier et prochain passage. |
| `get_replication_log` | Journal du dernier passage d'un job de réplication. |
| `get_reverse_proxies` | Reverse proxys et leurs sites (relecture avec refresh). |
| `get_reverse_proxy_config` | Proxys déclarés dans Intégrations, sans mot de passe. |
| `list_services` | Services vus dans les VM, nouveaux et disparus d'une période. |
| `get_services_progress` | Avancement de la lecture en fond des services. |
| `detect_services` | Lance la détection des services (lecture seule, en fond). |
| `list_datacenter_services` | Services des VM d'un datacenter, une ligne par VM. |
| `list_web_links` | Liens web des interfaces Proxmox VE et PBS. |

## VM et CT {#vm-et-ct}

Tout ce qui concerne une VM ou un conteneur est ici : sa fiche, ses snapshots, ses sauvegardes, ses ressources et son cycle de vie.

| Outil | Effet |
|---|---|
| `get_bulk_snapshot_last_plan` | Dernier snapshot de chaque VM cochée, et celles laissées de côté (lecture seule). |
| `get_bulk_migration_targets` | Nœuds cibles d'une migration groupée, en ligne ou non, RAM utilisée. |
| `get_node_ram_reduction` | VM d'un nœud : RAM utilisée sur 30 jours et RAM proposée. |
| `get_node_io_load` | Les cinq VM d'un nœud qui lisent et écrivent le plus sur la dernière heure. |
| `get_cpu_bulk_context` | VM QEMU d'un datacenter et types de CPU acceptés par tous ses nœuds. |
| `list_deleted_guests` | VM supprimées dont une sauvegarde reste, et la restaurable. |
| `get_docker_overview` | Hôtes Docker connectés, VM candidates et clé publique de l'application. |
| `search_docker_containers` | Conteneurs Docker de tous les hôtes connectés, d'après la dernière lecture. |
| `get_docker_host` | Connexion Docker d'une VM : adresse, état, CPU et RAM, jamais la clé privée. |
| `check_docker_host_updates` | Piles Docker d'une VM qui ont une image plus récente (rien n'est tiré). |
| `get_docker_stack_files` | Fichier compose d'une pile, noms des variables du .env sans leurs valeurs. |
| `get_docker_stack_previous` | Services et images gardés avant la dernière mise à jour d'une pile. |
| `get_docker_host_disk` | Disque utilisé par Docker sur une VM : images, conteneurs, volumes, cache. |
| `get_docker_stack_applied` | Dernier fichier compose appliqué sur une pile, avec date et personne. |
| `get_guest_backup_volume_content` | Configuration contenue dans une sauvegarde : CPU, RAM, disques, cartes. |
| `get_guest_defender` | État de Microsoft Defender d'une VM Windows. |
| `get_guest_packages_plan` | Plan d'une mise à jour de paquets pour des VM (lecture seule). |
| `get_guest_packages_job` | Bilan d'un job de mise à jour de paquets, VM par VM. |
| `get_guest_remains` | Ce qui reste d'un numéro de VM : sauvegardes, jobs, HA, client. |
| `get_guest_services` | Services vus dans une VM à la dernière lecture. |
| `refresh_guest_services` | Relit les services d'une VM maintenant (lecture seule). |
| `list_guest_software_vulnerabilities` | Vulnérabilités d'une VM filtrées, triées et paginées comme l'onglet Logiciels. |
| `get_guest_addresses` | Adresses IP connues d'une VM. |
| `get_guest_file_systems` | Systèmes de fichiers d'une VM lus par l'agent QEMU. |
| `get_guest_rrd` | Mesures CPU, RAM, réseau et disque d'une VM sur une période. |
| `get_guest_startup` | Démarrage au boot, ordre et délais d'une VM. |
| `get_guest_cpu_type` | Type de CPU d'une VM et types acceptés. |
| `get_guest_io_limits` | Limites de débit et d'IOPS de chaque disque d'une VM. |
| `get_guest_nic_link` | Lien d'une carte réseau : état, adresses, VM en conflit. |
| `get_guest_pool_tags_options` | Pools et étiquettes qu'une VM peut prendre. |
| `get_guest_iso_choices` | ISO qu'une VM peut monter dans son lecteur. |
| `get_guest_clone_options` | Choix pour cloner une VM : nœuds, stockages, VMID libre. |
| `get_guest_firewall` | Pare-feu d'une VM : options, règles, ensembles d'IP. |
| `get_guest_firewall_log` | Dernières lignes du journal du pare-feu d'une VM. |
| `get_guest_migration_plan` | Ce qu'une migration demande : nœuds, disques locaux, blocages. |
| `get_guest_disk_storages` | Stockages où les disques d'une VM peuvent aller. |
| `get_guest_lock` | Verrou d'une VM : qui le tient, depuis quand. |
| `list_guest_pve_tasks` | Tâches Proxmox récentes d'une VM, lues sur son nœud. |
| `get_guest_network_choices` | Ponts, VNets et VLAN qu'une carte réseau peut prendre. |
| `get_guest_ha_groups` | Groupes ou règles HA qu'une VM peut rejoindre. |
| `check_new_vm` | Vérifie une VM prévue : adresse et place sur un nœud (rien n'est créé). |
| `get_new_vm_helper_scripts` | Catalogue des scripts d'aide pour créer un conteneur. |

### Écritures : configuration

En production, chaque outil demande l'armement pour son propre geste. La page de la demande dit lequel.

| Outil | Effet |
|---|---|
| `set_guest_onboot` | Démarrage auto d'une VM au démarrage de son nœud. |
| `set_guest_startup` | Ordre de démarrage, pause après le démarrage, délai d'arrêt. |
| `set_guest_agent` | Option de l'agent QEMU, prise au prochain démarrage. |
| `set_guest_cpu_type` | Type de CPU d'une VM, accepté par tous les nœuds. |
| `set_guest_io_limits` | Plafond de débit et d'IOPS d'un disque, à chaud. |
| `set_guest_nic_link` | Brancher ou débrancher une carte réseau. |
| `revert_guest_pending_config` | Garder l'actuel : un changement en attente annulé. |
| `set_guest_notes` | Note d'une VM écrite, changée ou retirée. |
| `set_guest_tags` | Tags d'une VM remplacés. |
| `set_guest_pool` | VM mise dans un pool, ou sortie de tout pool. |
| `set_guest_protection` | Protection Proxmox posée ou retirée. |
| `convert_guest_to_template` | VM arrêtée convertie en modèle, nom recopié. |
| `set_guest_cdrom` | ISO insérée dans le lecteur CD, ou CD éjectés. |
| `remove_guest_disk` | Disque supprimé avec ses données, clé du disque recopiée. |
| `update_guest_disk` | Options d'un disque : cache, rejet, SSD, IO thread, sauvegarde. |
| `detach_guest_disk` | Disque détaché, son volume gardé inutilisé. |
| `attach_guest_disk` | Volume inutilisé rattaché sur un bus. |
| `set_guest_boot_order` | Ordre de démarrage des disques, lecteurs et cartes. |
| `add_guest_cloud_init_drive` | Lecteur cloud-init ajouté sur un stockage du nœud. |
| `update_guest_network` | Carte réseau modifiée : réseau, VLAN, modèle, MAC, débit, MTU. |
| `remove_guest_network` | Carte réseau retirée, clé de la carte recopiée. |
| `update_guest_container_options` | Options d'un conteneur : swap, DNS, IPv6, fonctions (dont NFS ; celles de root demandent aussi « Maintenance des nœuds »), console. |

### Écritures : pare-feu, disques, HA et déménagements

| Outil | Effet |
|---|---|
| `add_guest_mount_point` | Point de montage ajouté à un conteneur, volume neuf. |
| `convert_guest_container` | Conteneur converti privilégié ou non, un job, nom recopié. |
| `add_guest_device` | Périphérique PCI ou USB passé à une VM par un mapping. |
| `set_guest_user_password` | Mot de passe d'un compte de la VM par l'agent, jamais rendu. |
| `set_guest_firewall` | Pare-feu d'une VM activé ou coupé. |
| `set_guest_firewall_options` | Options du pare-feu : politiques, filtres, journal. |
| `add_guest_firewall_rule` | Règle ajoutée au pare-feu d'une VM. |
| `update_guest_firewall_rule` | Règle du pare-feu modifiée ou déplacée. |
| `delete_guest_firewall_rule` | Règle du pare-feu supprimée, nom de la VM recopié. |
| `migrate_guest_and_move_disks` | Migration puis déplacement de disques, un job. |
| `move_guest_disk` | Un disque déplacé vers un autre stockage. |
| `move_guest_disks` | Plusieurs disques déplacés, un job. |
| `set_guest_ha` | VM mise sous HA, ou sa HA modifiée. |
| `remove_guest_ha` | VM retirée de la HA, nom recopié. |
| `repair_guest_ha` | Service HA en erreur retiré puis remis. |
| `unlock_guest` | Verrou resté sur une VM retiré. |
| `answer_relocation` | Étape d'un déménagement reprise, ou VM laissée au départ. |
| `keep_relocation` | Originale d'un déménagement gardée 7 jours de plus. |
| `delete_relocation_kept` | Originale gardée supprimée, un job, nom recopié. |
| `return_relocation` | Retour à l'originale : copie arrêtée, originale relancée. |

## Stockage {#stockage}

Claude lit ici l'état des stockages, de Ceph et des serveurs PBS.

| Outil | Effet |
|---|---|
| `get_ram_reclaim_analyse` | Analyse de la RAM récupérable par nœud et par VM. |
| `get_ram_reclaim_node_summary` | RAM récupérable d'un nœud et bouton Libérer. |
| `get_ram_reclaim_progress` | Suivi d'une libération de RAM, VM par VM. |
| `get_relocation_plan` | Plan d'un déménagement vers un autre datacenter (rien n'est déplacé). |
| `check_relocation` | Verdict des nouvelles adresses et des n° d'arrivée d'un déménagement. |
| `get_relocation_by_job` | Déménagements lancés par un job. |
| `get_relocation_kept` | VM gardées arrêtées après un déménagement. |
| `get_backup_restore_options` | Choix pour restaurer un fichier de sauvegarde en nouvelle machine. |
| `get_backup_storage` | Stockages de sauvegarde d'un datacenter, nœuds et datastore PBS. |
| `get_ceph_datacenters` | Ceph de chaque datacenter : santé, capacité, OSD, alertes. |
| `get_ceph_pause` | Ceph en pause ou non, drapeaux posés. |
| `get_ceph_log` | Journal de Ceph, le plus récent d'abord. |
| `get_ceph_encryption` | OSD et chiffrement de leur disque. |
| `get_ceph_plan` | Plan de configuration de Ceph : nœuds, rôles, disques libres. |
| `get_ceph_restart_plan` | Démons Ceph d'un nœud dans l'ordre et réponse de Ceph : peuvent-ils s'arrêter. |
| `get_ceph_osd` | État d'un OSD avant de le redémarrer ou de le retirer. |
| `get_ceph_failures` | Services Ceph arrêtés et pourquoi les relancer ou non. |
| `get_ceph_alerts` | Plantages et alertes récents de Ceph. |
| `get_ceph_consistency` | Écarts de cohérence de Ceph et leur réparation proposée. |
| `get_ceph_orphan` | Disque qui porte encore un OSD inconnu du cluster. |
| `get_ceph_create_plan` | Ce qu'il faut pour créer un pool Ceph. |
| `get_datacenter_backup` | Sauvegardes de chaque VM d'un datacenter. |
| `list_pbs` | Serveurs PBS configurés, sans jeton. |
| `get_pbs` | Fiche d'un serveur PBS, sans jeton. |
| `get_pbs_overviews` | Vue de chaque serveur PBS : état, datastores, tâches. |
| `get_pbs_overview` | Vue d'un serveur PBS. |
| `get_pbs_updates` | Paquets à mettre à jour sur un PBS. |
| `get_pbs_history` | Historique d'un PBS : usage et résultats des jobs. |
| `get_pbs_access` | Utilisateurs, jetons et permissions d'un PBS, sans secret. |
| `get_pbs_content` | Contenu d'un datastore PBS : groupes de sauvegarde. |
| `get_pbs_snapshots` | Snapshots d'un groupe de sauvegarde PBS. |
| `get_pbs_guest_backups` | Sauvegardes PBS d'une VM. |
| `get_pbs_tasks` | Tâches récentes d'un PBS, liées au job de {app}. |
| `get_pbs_simulate_prune` | Ce que l'élagage d'un datastore retirerait (rien n'est retiré). |
| `get_pbs_search` | Ce que la recherche globale trouve sur les PBS. |
| `get_pbs_config` | Configuration d'un PBS : datastores, jobs, remotes, namespaces. |
| `get_pbs_remote_fingerprint` | Empreinte du certificat d'un remote lue par un PBS. |
| `get_pbs_sync_runs` | Passages passés d'un job de synchronisation PBS. |
| `get_pbs_mute` | Pourquoi un PBS est muet, carte de gestion et alimentation. |
| `get_pbs_restore_options` | Choix pour restaurer une sauvegarde PBS en nouvelle machine. |
| `get_pbs_restore_tests` | Tests de restauration déjà faits pour une machine d'un PBS. |
| `get_storage_nfs_exports` | Partages d'un serveur NFS avant de l'ajouter. |
| `get_storage_pbs_fingerprint` | Empreinte d'un PBS avant de l'ajouter en stockage. |
| `scan_storage` | Ce qu'un nœud liste pour ajouter un stockage (groupes LVM, pools, CephFS, cibles iSCSI). |
| `get_storage_disabled` | Stockages désactivés d'un datacenter. |
| `get_storage_edit` | Réglages d'un stockage et VM qui ont un disque dessus. |
| `get_storage_removal` | Ce que le retrait d'un stockage ferait, et les VM qui l'empêchent. |
| `preview_storage` | Essai à blanc de la règle de purge d'un stockage (rien n'est supprimé). |

## Nœuds {#noeuds}

Cette zone couvre les nœuds, leur maintenance, leurs mises à jour et leur matériel.

| Outil | Effet |
|---|---|
| `preview_cluster_node_certificates` | Aperçu du renouvellement des certificats des nœuds. |
| `get_cluster_power` | Ce que ferait l'arrêt du cluster, ou ce qu'il a arrêté. |
| `get_corosync_link` | Liens Corosync, quorum et raison de ne rien toucher. |
| `get_host_backup` | Sauvegarde de l'hôte d'un nœud : copies, nuits, ce qui l'empêche. |
| `get_maintenance_status` | Par nœud : VM à ramener, maintenance en cours, RAM. |
| `get_maintenance_changelog` | Journal des changements d'un paquet en attente. |
| `preview_maintenance_from_body` | Aperçu de la maintenance d'un nœud avec les étapes choisies. |
| `get_maintenance_simulate` | Essai à blanc de l'évacuation d'un nœud (rien n'est déplacé). |
| `preview_maintenance_cluster` | Aperçu de la mise à jour de tout le cluster. |
| `get_maintenance_plan_cluster` | Plan de migration d'une mise à jour du cluster, dans l'ordre choisi. |
| `get_maintenance_simulate_cluster` | Essai à blanc d'une mise à jour du cluster (rien n'est déplacé). |
| `list_maintenance_schedule` | Maintenances programmées, la plus proche d'abord. |
| `get_node_device_smart` | SMART d'un disque d'un nœud. |
| `get_node_device_hardware` | Périphériques PCI et USB d'un nœud. |
| `get_node_device_mappings` | Mappings PCI et USB d'un datacenter. |
| `get_node_hardware` | Carte de gestion d'un nœud et matériel lu (jamais le mot de passe). |
| `get_node_hardware_events` | Journal des événements matériels d'un nœud. |
| `get_node_network` | Interfaces, chaîne de gestion et changements en attente d'un nœud. |
| `get_node_onboarding_checks` | Vérifications d'un nouvel hôte avant de l'ajouter (sans mot de passe). |
| `get_node_onboarding_reachable` | Un nouvel hôte répond-il sur son adresse. |
| `get_node_onboarding_cluster_state` | État de cluster d'un nouvel hôte avant de l'ajouter. |
| `get_node_removal` | Nœuds d'un datacenter et plan du retrait d'un nœud. |
| `get_node_setting` | Dépôts, heure et DNS d'un nœud comparés aux autres nœuds. |
| `get_node_ssh` | État de la clé SSH de maintenance : clé publique, commande d'installation, hôtes joints. |
| `get_node_ssh_script` | Version du script de maintenance de chaque hôte joint, nœuds et PBS. |
| `get_node_tuning_datacenter` | Optimisations des nœuds : governor CPU, bandeau d'abonnement, version du script. |
| `get_node_tuning_pbs` | Optimisations d'un PBS : bandeau d'abonnement, version du script. |
| `list_datacenters_nodes` | Chaque datacenter et ses nœuds : versions, redémarrage requis, mises à jour, carte de gestion. |
| `get_datacenter_nodes` | Un datacenter et ses nœuds, comme le tableau de sa fiche. |
| `get_node` | Fiche d'un nœud : statut, versions, abonnement, certificats, VM, stockages, HA. |
| `get_node_interfaces` | Réseau d'un nœud : ponts, bonds, VLAN, cartes, vitesse des liens. |
| `get_node_disks` | Disques d'un nœud : SMART, usure, pools ZFS, LVM-thin, Ceph. |
| `get_node_disk_sed` | Chiffrement matériel (SED) de chaque disque d'un nœud. |
| `get_node_services` | Services d'un nœud et état de l'agent HA local. |
| `get_node_tasks` | Tâches récentes d'un nœud, liées au job de {app} qui les a lancées. |
| `preview_tool` | Aperçu d'un outil, VM par VM (rien n'est modifié) ; « qemu-refresh » : relancer par migration. |
| `get_tool_evacuated` | VM parties de leur nœud par une maintenance et pas encore revenues. |
| `get_tool_capacity` | Capacité : surallocation CPU et RAM par nœud, tenue à la perte d'un nœud. |
| `get_tool_updates` | Mises à jour apt disponibles par nœud. |

## Réseau {#reseau}

Vous trouverez ici le SDN, les réservations d'adresses et le pare-feu.

| Outil | Effet |
|---|---|
| `get_firewall` | Pare-feu d'un datacenter : options, règles, listes, alias, groupes, accès de wilco. |
| `get_firewall_node` | Pare-feu d'un nœud : options, règles, accès de {app}, règles verrouillées. |
| `get_firewall_node_log` | Dernières lignes du journal du pare-feu d'un nœud. |
| `get_firewall_group_usage` | Où chaque groupe de sécurité est cité : datacenter, nœuds, VM. |
| `get_firewall_vnet` | Pare-feu d'un VNet : options et règles de transfert. |
| `list_firewall_profile` | Profils de pare-feu avec leur nombre de cibles. |
| `get_network_report` | Rapport Réseau : hôtes, adresses, réseaux, VLAN, ports ouverts, appareils. |
| `get_network_alignment` | Proposition d'alignement des noms de ponts, rien n'est appliqué. |
| `get_network_pin_arrivals` | Stockages d'arrivée à choisir avant d'épingler les cartes de nœuds (rien n'est épinglé). |
| `get_sdn` | SDN d'un datacenter : zones, VNets, sous-réseaux, changements en attente. |
| `get_sdn_vnet_ips` | Adresses d'un VNet : réservées, utilisées, première libre. |

## Jobs {#jobs}

Ces outils suivent les opérations, les tâches et les jobs de {app}.

| Outil | Effet |
|---|---|
| `list_planner` | Actions programmées du planificateur, maintenances et évacuations comprises. |
| `get_planner_agenda` | Passages prévus du planificateur entre deux dates. |
| `get_planner` | Une programmation : étapes, cibles, calendrier, derniers passages. |
| `get_backup_planner` | Sauvegardes programmées, durées estimées et passages récents. |
| `get_backup_planner_run` | Un passage de sauvegarde, VM par VM, lu dans les journaux. |
| `list_jobs` | Jobs récents de {app}, le plus récent d'abord. |
| `get_job_history` | Historique des jobs avec filtres, total et page. |
| `get_job` | Un job avec ses sous-tâches et ses étapes. |
| `wait_job` | Attend la fin d'un job lancé par un autre outil, puis donne sa fiche. |
| `get_job_output` | Sortie technique d'une étape, dernières lignes. |
| `get_job_screen` | Capture d'écran du serveur prise pendant une étape : quand, type, taille. |
| `get_job_journal` | Journal d'un job, d'une sous-tâche ou d'une étape. |
| `get_operation` | Une opération par son n° : son job et ses lignes d'audit. |
| `get_task_page` | Une tranche de la page Tâches, plus anciennes à la demande. |
| `get_task_gone_guest_page` | Tâches d'une VM supprimée. |
| `get_task_guest_life` | « Sa vie » d'une VM : tâches Proxmox et opérations de {app}. |
| `get_task_gone_guest_life` | « Sa vie » d'une VM supprimée. |
| `get_task_tracked` | Tâches lancées depuis {app} : la liste « Mes tâches ». |
| `get_task_follow` | Suit une tâche lancée hors de {app} : elle rejoint mes tâches. |

## Santé {#sante}

Pour savoir ce qui va mal et depuis quand : la Santé, l'audit, les statistiques et les rapports.

| Outil | Effet |
|---|---|
| `get_audit` | Journal d'audit, le plus récent d'abord, avec filtres, limité aux datacenters de la clé. |
| `get_audit_datacenters` | Datacenters et PBS présents dans le journal. |
| `get_audit_summary` | Résumé de l'administration : entrées, accès refusés, derniers changements. |
| `export_audit` | CSV des dernières entrées du journal, avec les mêmes filtres. |
| `get_audit_guest_deletion` | Dernière suppression d'un n° de VM. |
| `get_audit_guest_life` | Vie d'une VM supprimée lue dans l'audit. |
| `refresh_health` | Relance toutes les vérifications de la Santé puis rend le résultat. |
| `refresh_health_target` | Relance les vérifications d'un datacenter ou d'un PBS. |
| `get_health_status` | Exécution en cours, dernière exécution et prochaine. |
| `get_health_history` | Dernières exécutions de la Santé. |
| `get_health_decisions` | Points ignorés, avec leur raison. |
| `get_health_replication_plan` | Fenêtre « Répliquer vers un autre nœud » d'un point, sans répliquer. |
| `get_health_migrations` | Migrations en échec relançables. |
| `get_health_migration_plan` | Contrôles avant de relancer une migration, sans la lancer. |
| `get_load_report` | Rapport de charge : vCPU, heure la plus chargée, VM saturées, RAM, hôtes, Ceph. |
| `refresh_load_report` | Le même rapport, matériel relu. |
| `get_load_report_raw` | Zip des données brutes du rapport : liste des fichiers, ou les premières lignes d'un fichier. |
| `get_load_report_eta` | Durée prévue de la lecture du rapport. |
| `get_load_report_progress` | Étapes d'une lecture du rapport en cours. |
| `get_pilotage` | Chiffres du pilotage : équipes, profils, coûts, historique, retour sur investissement. |
| `get_report_history_runs` | Passages gardés d'un rapport. |
| `get_report_history_vulnerabilities` | Historique des failles : ouvertes et corrigées. |
| `get_report_mail` | Mail de rapport : mise en page, mots-clés et valeurs, lieux, dernier envoi (rien n'est envoyé). |
| `get_report_summary` | Accueil des Rapports : capacité de PRA, mises à jour, Ceph et PG, réseau et tunnels. |
| `refresh_report_backups` | Relit le rapport Sauvegardes dans un job vu dans Tâches, puis le rend. |
| `refresh_report` | Relit la capacité de PRA ou les mises à jour dans un job, et rend le job fini. |
| `get_vulnerability_mine` | Les VM en marche que j'ai créées avec {app}, lues dans le journal. |
| `scan_vulnerability` | Relit les logiciels de toutes les VM puis les bases de failles, dans un job (n° rendu). |
| `refresh_vulnerability` | Relit les bases de failles (OSV, endoflife.date) dans un job, puis rend le rapport. |
| `get_vulnerability_mutes` | Failles et paquets mis en sourdine, avec leur raison et leur date de revue. |
| `get_vulnerability_ports` | Logiciel, version exposée et risque de chaque port des VM. |
| `get_vulnerability_search` | Logiciels installés sur les VM, ou un paquet cherché rangé par version. |

## Labo {#labo}

Cette zone regroupe les environnements de test, les modèles et les demandes. Un environnement se désigne par son nom ou son identifiant (paramètre `environment`).

| Outil | Effet |
|---|---|
| `get_lab_vm_names` | Noms réels des VM d'un nouvel environnement (rien n'est créé). |
| `get_lab_pool` | VM du pool du labo : les miennes, celles des autres en lecture seule, les partagées. |
| `get_lab_capacity` | Capacité du cluster et du labo, et plafonds des garde-fous. |
| `get_lab_credentials` | Compte administrateur d'une VM de mon environnement ; le mot de passe n'est jamais rendu. |
| `get_lab_job` | Dernier job d'un environnement du labo. |
| `get_lab_admin_settings` | Réglages du labo : datacenter, pool, stockage, VLAN, heures, durées, plafonds de RAM. |
| `get_lab_admin_datacenters` | Datacenters proposés pour le labo, et les environnements de chacun. |
| `get_lab_admin_storages` | Stockages d'un datacenter qui acceptent les disques de VM du labo. |
| `get_lab_admin_guacamole_groups` | Groupes de connexions lus dans Guacamole, pour le RDP dans le navigateur. |
| `get_lab_admin_template_access` | Templates du labo, qui peut les utiliser, personnes et groupes proposés. |
| `get_lab_admin_quotas` | Quota du labo de chaque rôle, avec le nom du rôle. |
| `get_lab_admin_environments` | Tous les environnements du labo, de toutes les personnes. |
| `get_lab_extension_requests` | Demandes de prolongation : en attente d'abord, puis les dernières décisions. |
| `get_lab_extension_count_pending_requests` | Nombre de demandes de prolongation en attente. |

## Clients {#clients}

Ces outils portent sur les clients, leurs espaces et le portail.

| Outil | Effet |
|---|---|
| `get_client_action_lock` | Opération en cours sur un client, avec son avancement. |
| `get_client_check` | Contrôles d'un client : VPN, services, certificat, règles, version, sauvegardes, disques. |
| `get_client_visible` | Clients visibles, avec leur code pour les autres outils. |
| `get_clients_overview` | Tableau de bord des clients : VM, alertes, état de chacun. |
| `get_client_alerts` | Alertes des clients visibles, la plus vieille d'abord. |
| `get_client_support` | Tableau de bord du support : opérations par jour et disponibilité. |
| `get_client` | Fiche d'un client : VM de son pool, alertes, totaux. |
| `get_client_history` | Historique d'un client : audit, tâches Proxmox et Semaphore. |
| `get_client_arming` | Armement du datacenter d'un client pour la personne du jeton. |
| `list_client_operations` | Opérations qu'on peut lancer sur un client et derniers passages. |
| `get_client_operation_my_runs` | Opérations de clients lancées par la personne du jeton. |
| `get_client_operation_run` | Un passage : état, paramètres (secrets masqués), dernières lignes du suivi. |
| `list_client_catalogs` | Catalogue des opérations des clients. |
| `get_client_catalog_templates` | Templates Semaphore du projet des clients et opérations qui les utilisent. |
| `get_client_catalog_proposals` | Opérations proposées depuis les templates pas encore au catalogue. |
| `get_client_deploy_setup` | Règles de déploiement d'un client lues dans Semaphore, déploiements en échec. |
| `get_client_deploy_plan` | Plan d'un déploiement : pool, n°, VM, collisions (rien n'est créé). |
| `get_client_deploy_recovery` | État d'un déploiement en échec : paramètres à rejouer, pourquoi réessayer ou abandonner est impossible. |
| `list_client_directory_group` | Groupes de l'annuaire des clients reliés à un client ou un partenaire. |
| `get_client_directory_group_search` | Recherche d'un groupe de l'annuaire des clients par son nom. |
| `preview_client_directory_group` | Avant de relier un groupe : personnes déjà dans un autre périmètre (rien n'est relié). |
| `list_client_registry` | Fiches du registre des clients. |
| `get_client_registry_datacenters` | Datacenters auxquels un client peut être rattaché. |
| `get_client_registry_semaphore_environments` | Environnements Semaphore à relier à un client. |
| `preview_client_registry_import` | Pools d'un datacenter rapprochés des environnements Semaphore (aucun client créé). |
| `preview_client_registry_semaphore_import` | Environnements Semaphore qui pourraient devenir des clients (aucun client créé). |
| `list_partners` | Partenaires et codes de leurs clients. |
| `get_partner` | Fiche d'un partenaire : clients et serveurs propres. |

## Réglages {#reglages}

Claude peut relire les paramètres, les droits, les comptes et les intégrations.

### IA et connecteurs

L'aide de l'IA relit vos conversations et donne des pistes, sans rien garder. Expliquer, réessayer, noter un geste ou effacer une conversation reste dans l'interface. Les connecteurs relisent Semaphore, Guacamole et Uptime Kuma.

| Outil | Effet |
|---|---|
| `get_ai_status` | État de l'aide de l'IA : activée, clé trouvée et d'où elle vient (jamais la clé). |
| `list_ai_conversations` | Mes conversations avec l'IA, les plus récentes d'abord. |
| `get_ai_conversation` | Une de mes conversations : texte envoyé, dernière explication, solutions essayées. |
| `get_ai_load_advice` | Pistes de l'IA par axe d'après le rapport Charge (rien n'est appliqué ni gardé). |
| `get_ai_capacity_advice` | Avis de l'IA sur la capacité d'un axe d'un cluster (rien n'est gardé). |
| `propose_ai_mail_template` | Modèle HTML du mail de sauvegarde proposé par l'IA (rien n'est enregistré). |
| `get_connector_projects` | Projets Semaphore visibles. |
| `get_connector_semaphore_readiness` | Ce que l'application attend de Semaphore : projets, templates, environnements. |
| `get_connector_registry_readiness` | Assistant du registre des clients : noms attendus, datacenters, noms inconnus. |
| `get_connector_templates` | Templates d'un projet Semaphore et leur questionnaire. |
| `get_connector_environments` | Environnements d'un projet Semaphore (valeurs secrètes masquées). |
| `get_connector_tasks` | Dernières tâches d'un projet Semaphore (valeurs secrètes masquées). |
| `get_connector_task` | Une tâche Semaphore : état, dates, variables sans leurs secrets. |
| `get_connector_task_output` | Journal d'une tâche Semaphore, les dernières lignes. |
| `get_connector_connections` | Connexions Guacamole et leur lien d'ouverture. |
| `get_connector_monitors` | Sondes Uptime Kuma et leur dernier état. |

### Réglages et commun

Un secret se lit « défini / non défini », jamais sa valeur. Cela vaut pour les clés d'API, le secret et l'adresse d'un webhook, le secret d'un fournisseur et le mot de passe d'un annuaire.

| Outil | Effet |
|---|---|
| `get_notification_rule` | Règles de notification par événement : canaux, systèmes, webhooks, seuil. |
| `get_notification_rule_pending` | Notifications en attente, avec la raison de chacune. |
| `get_notification_silence` | Jusqu'à quand les notifications d'un datacenter sont coupées, et par qui. |
| `get_public_address` | Adresse publique de l'application et d'où elle vient. |
| `get_sign_in_method` | Méthodes de connexion : comptes, fournisseurs, annuaire (secrets seulement « défini »). |
| `get_probe_alerts` | Canaux d'alerte des sondes par client. |
| `get_probe_config` | Fichier Gatus écrit d'après les sondes (valeurs d'en-têtes et de corps masquées). |
| `preview_probe_migration` | Sondes Uptime Kuma qui peuvent passer à Gatus (rien n'est migré). |
| `get_probe_status` | État en direct des sondes lu dans Gatus. |
| `list_trash` | Corbeille : ce qui peut encore être restauré. |
| `list_webhooks` | Webhooks : nom, format, hôte, essai (adresse et secret seulement « défini »). |
| `list_my_ssh_key` | Mes clés SSH publiques. |

## Gestes sur l'infrastructure {#gestes-infrastructure}

Ces gestes portent sur les certificats, les modèles cloud-init, les règles HA, les sauvegardes programmées, les options du datacenter, les ISO et les pools. Un geste vers Proxmox demande l'armement en production, et une suppression le nom recopié.

| Outil | Effet |
|---|---|
| `import_certificate_node` | Importe un certificat et sa clé sur un nœud (clé jamais rendue). |
| `accept_certificate_fingerprint` | Épingle la nouvelle empreinte TLS présentée par un datacenter. |
| `audit_certificate_wilco` | Écrit au journal d'audit l'import du certificat de l'interface. |
| `start_cloud_model` | Crée ou rafraîchit un modèle cloud-init suivi (un job). |
| `fix_cloud_template` | Répare les réglages cloud-init d'un modèle QEMU. |
| `create_cluster_ha` | Crée une règle HA : affinité de nœud ou de ressources. |
| `update_cluster_ha` | Remplace une règle HA par la définition donnée. |
| `delete_cluster_ha` | Supprime une règle HA, son nom recopié. |
| `create_cluster_backup_job` | Crée une sauvegarde programmée du datacenter. |
| `delete_cluster_backup_job` | Supprime une sauvegarde programmée, son id recopié. |
| `run_cluster_backup_job` | Lance une sauvegarde programmée tout de suite. |
| `change_cluster_backup_jobs` | Active, coupe, change le stockage ou l'horaire de plusieurs sauvegardes. |
| `save_cluster_options` | Change un groupe d'options du datacenter (champs en JSON, les autres gardés). |
| `download_iso` | Télécharge une ISO depuis une adresse web. |
| `eject_iso` | Éjecte une ISO (ou toutes) des lecteurs des VM (un job). |
| `rename_iso` | Renomme une ISO. |
| `move_iso` | Déplace ou copie des ISO vers un autre stockage (un job). |
| `delete_iso` | Supprime une ISO, son nom recopié. |
| `create_pool` | Crée un pool de ressources. |
| `update_pool` | Modifie un pool : commentaire, VM, stockages (le reste gardé). |
| `delete_pool` | Supprime un pool vide, son id recopié. |

## Gestes sur l'infrastructure et les VM {#gestes-infrastructure-vm}

Cette liste complète la précédente : alertes de Proxmox, modèles prêts à l'emploi, réplication, reverse proxys, liens web et Windows Defender. Elle couvre aussi les snapshots gardés d'une mise à jour et les restes HA d'une VM supprimée.

| Outil | Effet |
|---|---|
| `enable_proxmox_alert` | Envoie les alertes natives de Proxmox vers une adresse mail. |
| `disable_proxmox_alert` | Retire la cible et la règle des alertes de Proxmox. |
| `review_ready_template` | Vérifie un modèle prêt à l'emploi avant de le préparer (rien n'est créé). |
| `start_ready_template` | Prépare un modèle prêt à l'emploi (un job ; mot de passe jamais rendu). |
| `allow_ready_template_snippets` | Autorise les snippets sur le stockage d'un nœud. |
| `undo_ready_template` | Supprime la copie de VM faite par l'assistant, son nom recopié. |
| `run_replication` | Lance une réplication tout de suite. |
| `update_replication` | Change l'horaire, le débit ou le commentaire d'une réplication. |
| `set_replication_enabled` | Coupe ou remet une réplication. |
| `delete_replication` | Supprime une réplication, son id recopié. |
| `add_reverse_proxy_config` | Déclare un reverse proxy dans Intégrations (secret jamais rendu). |
| `update_reverse_proxy_config` | Modifie un reverse proxy déclaré (le reste et le secret gardés). |
| `delete_reverse_proxy_config` | Retire un reverse proxy d'Intégrations, son nom recopié. |
| `read_reverse_proxy` | Relit un reverse proxy maintenant : sites, domaines, ports. |
| `add_proxy_site` | Ajoute un site à un reverse proxy : aperçu, puis écriture armée (4451). |
| `update_proxy_site` | Modifie un site écrit par {app} : aperçu, puis écriture armée (4452). |
| `remove_proxy_site` | Retire un site écrit par {app}, son nom recopié (4453). |
| `generate_web_link` | Régénère les liens web d'une interface Proxmox VE ou PBS. |
| `set_guest_defender` | Coupe ou remet la protection en temps réel de Windows Defender d'une VM. |
| `delete_guest_packages_snapshots` | Supprime les snapshots gardés par une mise à jour des paquets (un job). |
| `cancel_guest_packages_auto_delete` | Garde un snapshot dont la suppression automatique était prévue. |
| `remove_guest_remains_ha` | Retire la ressource HA restée d'une VM supprimée, son n° recopié. |

## Écritures : PBS muet, jobs et tâches {#ecritures-stockage-jobs}

Trois besoins sont couverts : rallumer un PBS muet (Santé), interrompre un job et arrêter une tâche Proxmox.

| Outil | Effet |
|---|---|
| `power_pbs_mute_on` | Allume un PBS éteint par sa carte de gestion. |
| `restart_pbs_mute_service` | Relance le service d'un PBS par la clé SSH de maintenance. |
| `save_pbs_mute_card` | Déclare la carte de gestion d'un PBS (mot de passe jamais rendu). |
| `cancel_job` | Interrompt un job : plus aucune étape lancée. |
| `stop_task` | Arrête une tâche Proxmox en cours. |

## Écritures : Santé et rapports {#ecritures-sante}

Claude peut noter les décisions de la Santé, relancer une réplication ou une migration, et régler le plan de capacité. Il gère aussi les alertes de journaux, le mail de rapport et les sourdines des failles.

| Outil | Effet |
|---|---|
| `start_health_root_totp` | 2FA de root : refusée par Claude, elle se pose dans l'application. |
| `apply_health_root_totp` | 2FA de root : refusée par Claude, elle se pose dans l'application. |
| `ignore_health` | Ignore une alerte de la Santé pour un temps. |
| `reactivate_health` | Réactive une alerte ignorée. |
| `replicate_health` | Réplique des VM non relogeables vers un autre nœud. |
| `rerun_health` | Relance une migration en échec après ses contrôles. |
| `save_load_capacity_plan_target` | Fixe le CPU prévu d'un nœud dans le plan de capacité. |
| `remove_load_capacity_plan_target` | Retire le CPU prévu d'un nœud, son nom recopié. |
| `save_load_capacity_plan_reference` | Enregistre la référence de capacité d'un datacenter. |
| `remove_load_capacity_plan_reference` | Retire la référence de capacité, nom du datacenter recopié. |
| `preview_log_alert` | Ce qu'une alerte de journaux aurait trouvé, sans l'enregistrer. |
| `create_log_alert` | Crée une alerte de journaux. |
| `update_log_alert` | Modifie une alerte de journaux (le reste gardé). |
| `delete_log_alert` | Supprime une alerte de journaux, son n° recopié. |
| `save_report_mail` | Enregistre la mise en page du mail de rapport. |
| `preview_report_mail` | Objet et texte du mail de rapport, sans l'envoyer. |
| `values_report_mail` | Valeur de chaque mot-clé du mail de rapport. |
| `test_report_mail` | Envoie le mail de rapport une fois, tout de suite. |
| `ignore_report_pra_risk` | Accepte comme risque connu une VM non relogeable du PRA. |
| `mute_vulnerability` | Met une faille ou un paquet en sourdine jusqu'à sa revue. |
| `unmute_vulnerability` | Lève une sourdine. |

## Écritures : Labo {#ecritures-labo}

Les premiers outils agissent sur un environnement : retour à l'état propre, snapshots, prolongation et options. Son nom ou son identifiant va dans le paramètre `environment`. Les autres administrent le labo : réglages, accès aux templates, modèles, quotas et demandes de prolongation.

| Outil | Effet |
|---|---|
| `reset_lab` | Ramène un environnement du labo à son état propre, son nom recopié. |
| `promote_lab` | Garde l'état actuel d'un environnement comme nouvel état propre. |
| `create_lab_snapshot` | Prend un snapshot perso d'un environnement. |
| `restore_lab_snapshot` | Revient à un snapshot perso, son nom recopié. |
| `delete_lab_snapshot` | Supprime un snapshot perso, son nom recopié. |
| `request_lab_extension` | Demande une prolongation aux administrateurs, motif obligatoire. |
| `skip_lab_shutdown` | « Pas ce soir » : saute l'extinction de ce soir. |
| `set_lab_options` | Extinction du soir et retour à l'état propre de nuit. |
| `set_lab_note` | Note d'un environnement (pourquoi, ticket). |
| `save_lab_admin_settings` | Change les réglages du labo, le reste gardé. |
| `add_lab_admin_template_access` | Ouvre un template à une personne, un groupe ou tout le monde. |
| `remove_lab_admin_template_access` | Retire une ligne d'accès, le nom du template recopié. |
| `remove_lab_admin_template` | Retire un template du labo, son nom recopié. |
| `create_lab_admin_model` | Crée un modèle d'environnement (plusieurs VM). |
| `update_lab_admin_model` | Modifie un modèle d'environnement, le reste gardé. |
| `delete_lab_admin_model` | Supprime un modèle, son nom recopié. |
| `save_lab_admin_quotas` | Fixe le quota du labo d'un rôle, les autres rôles gardés. |
| `grant_lab_extension` | Accorde une demande de prolongation. |
| `refuse_lab_extension` | Refuse une demande de prolongation, motif obligatoire. |

## Écritures : réglages et commun {#ecritures-reglages-commun}

Cette zone couvre les notifications, les sondes, la corbeille et les webhooks. Claude lit la liste de vos clés SSH, mais l'ajout et le retrait se font seulement dans Mon compte.

| Outil | Effet |
|---|---|
| `save_notification_rule` | Règle de notification d'un événement, le reste gardé. |
| `set_notification_silence` | Coupe les notifications d'un datacenter (1 h, 4 h, jusqu'à 8 h). |
| `clear_notification_silence` | Rétablit les notifications d'un datacenter. |
| `set_probe_paused` | Met une sonde en pause ou la reprend. |
| `set_probe_vm_paused` | Met en pause ou reprend les sondes d'une VM. |
| `set_probe_alerts` | Où partent les alertes des sondes d'un client. |
| `write_probe_config` | Écrit le fichier des sondes sur l'hôte Docker de Gatus. |
| `migrate_probe` | Écrit dans Gatus des sondes d'Uptime Kuma. |
| `restore_trash` | Remet un élément de la corbeille en place. |
| `erase_trash` | Efface un élément de la corbeille pour de bon, son nom recopié. |
| `empty_trash` | Vide la corbeille : aperçu, puis son identifiant pour effacer. |
| `add_webhook` | Déclare un webhook (adresse et secret jamais rendus). |
| `update_webhook` | Modifie un webhook, le reste gardé (adresse et secret compris). Une autre adresse demande de redonner le secret. |
| `delete_webhook` | Supprime un webhook, son nom recopié. |
| `test_webhook_new` | Envoie un essai à un webhook pas encore enregistré. |
| `test_webhook` | Envoie un essai à un webhook enregistré. |

## Gestes sensibles : stockage et Ceph {#gestes-stockage-ceph}

Ces gestes modifient les stockages du datacenter et Ceph. Ils sont armés en production, et demandent le nom recopié pour retirer, purger ou effacer. Les mots de passe ne sont jamais rendus.

| Outil | Effet |
|---|---|
| `add_storage` | Ajoute un stockage à tout le cluster, puis le vérifie sur chaque nœud. |
| `add_storage_with_key` | Toujours refusé : la clé générée par Proxmox ne passe pas par Claude. |
| `cifs_storage_shares` | Liste les partages d'un serveur SMB (mot de passe jamais rendu). |
| `edit_storage` | Modifie contenu, nœuds, activation ou rétention d'un stockage. |
| `remove_storage` | Retire un stockage de Proxmox (données gardées), son nom recopié. |
| `purge_storage` | Purge un stockage selon sa règle : aperçu, puis son identifiant. |
| `apply_ceph_pg` | Écrit le nombre de PG proposé pour un pool. |
| `set_ceph_autoscale` | Règle l'autoscaler d'un pool. |
| `set_ceph_pause` | Met Ceph en pause, le reprend, ou pose ou retire un flag. |
| `edit_ceph_pool` | Modifie copies, minimum, ratio cible ou autoscaler d'un pool. |
| `set_ceph_quota` | Pose ou retire le quota de taille d'un pool. |
| `create_ceph_pool` | Crée un pool Ceph et son stockage. |
| `list_ceph_crush_rules` | Liste les règles CRUSH, dites en clair, et leurs pools. |
| `create_ceph_crush_rule` | Crée une règle CRUSH répliquée (aperçu puis previewId). |
| `delete_ceph_crush_rule` | Supprime une règle CRUSH inutilisée (aperçu puis previewId). |
| `create_ceph_fs` | Crée un CephFS, ses serveurs de métadonnées et son stockage. |
| `scrub_ceph` | Lance la vérification profonde d'un PG ou d'un pool. |
| `repair_ceph_pg` | Répare un PG endommagé. |
| `restart_ceph_osd` | Redémarre un OSD (noout le temps du geste). |
| `stop_ceph_osd` | Arrête un OSD, si Ceph le dit sûr. |
| `start_ceph_osd` | Démarre un OSD arrêté. |
| `add_ceph_osds` | Crée un OSD par disque libre choisi. |
| `recreate_ceph_osd` | Recrée un OSD sur son disque. |
| `remove_ceph_osd` | Retire un OSD pour de bon, son nom recopié. |
| `wipe_ceph_orphan` | Efface le disque d'un OSD orphelin, son nom recopié. |
| `unblock_ceph` | Débloque et relance un OSD arrêté ou un moniteur hors quorum. |
| `start_ceph` | Configure Ceph : installation, moniteurs, managers, OSD, pool. |
| `clean_ceph_alerts` | Archive les plantages récents et met en sourdine les événements passés. |
| `repair_ceph` | Répare un écart de cohérence de Ceph. |
| `sites_ceph` | Place les nœuds dans leurs sites et répartit les copies. |
| `align_ceph` | Aligne la version de Ceph d'un nœud en retard. |
| `restart_ceph_node` | Redémarre les démons Ceph d'un nœud un par un, chacun sur l'accord de Ceph. |

## Écritures sensibles : PBS {#ecritures-pbs}

Vous trouverez ici les serveurs PBS, leurs datastores, groupes, sauvegardes, jobs et remotes. En production, c'est le PBS qu'il faut armer. Ajouter, retirer ou tester un serveur n'écrit que dans {app}.

| Outil | Effet |
|---|---|
| `create_pbs` | Ajoute un serveur PBS, connexion testée (secret jamais rendu). |
| `update_pbs` | Modifie un serveur PBS, le reste gardé ; en production, sa connexion et la sortie de la production sont armées. |
| `delete_pbs` | Retire un serveur PBS de {app}, son nom recopié. |
| `test_pbs` | Teste une connexion PBS sans l'enregistrer. |
| `power_pbs` | Redémarre ou éteint un PBS, son nom recopié. |
| `upgrade_pbs` | Met à jour les paquets d'un PBS par la clé SSH : un job. |
| `garbage_pbs_collect` | Nettoie un datastore tout de suite. |
| `verify_pbs` | Vérifie les sauvegardes d'un datastore. |
| `prune_pbs` | Lance les purges planifiées d'un datastore : aperçu, puis son identifiant. |
| `run_pbs_groups` | Supprime, vérifie, purge, protège ou rend des groupes : un job. Pour supprimer, un premier appel rend ce que tient chaque groupe. |
| `run_pbs_snapshot` | Supprime, protège ou annote une sauvegarde d'un groupe. |
| `create_pbs_namespace` | Crée un namespace dans un datastore. |
| `create_pbs_datastore` | Crée un datastore (dossier, ou disque formaté au nom recopié). |
| `save_pbs_job` | Crée ou modifie un job de synchro, purge ou vérification. |
| `delete_pbs_job` | Supprime un job du PBS, son n° recopié. |
| `run_pbs_job` | Lance un job du PBS tout de suite. |
| `preview_pbs_prune_job` | Ce qu'une purge retirerait, sans rien écrire. |
| `add_pbs_remote` | Ajoute un remote au PBS (secret jamais rendu). |
| `delete_pbs_remote` | Retire un remote, son nom recopié. |
| `create_pbs_sync_pair` | Synchronise deux PBS connus de {app}, les deux armés. |

## Écritures sensibles : restaurations {#ecritures-restaurations}

Pour retrouver des données : les fichiers d'une sauvegarde PBS, la restauration vers une nouvelle VM et les sauvegardes d'une VM hors PBS. En production, c'est le datacenter qu'il faut armer.

| Outil | Effet |
|---|---|
| `list_backup_file` | Contenu d'un dossier d'une sauvegarde PBS d'une VM. |
| `get_backup_file_search` | Cherche un nom dans une sauvegarde PBS d'une VM. |
| `get_backup_file_access` | Droits qui manquent au jeton pour parcourir ces sauvegardes. |
| `restore_backup_file` | Remet un fichier dans la VM ; « à la place » : nom recopié. |
| `restore_backup_restore` | Restaure une archive NAS vers une nouvelle VM. |
| `restore_pbs_restore` | Restaure une sauvegarde PBS vers une nouvelle VM. |
| `test_pbs_restore` | Teste la restauration d'un groupe dans une VM temporaire : un job. |
| `update_guest_backup_volumes` | Note et protection d'une sauvegarde hors PBS, le reste gardé. |
| `delete_guest_backup_volumes` | Supprime une sauvegarde hors PBS, le nom de la VM recopié. |

## Gestes sensibles : pare-feu {#gestes-pare-feu}

Ces gestes règlent le pare-feu du datacenter, des nœuds, des groupes et des VNet. Ils sont armés en production, et une suppression demande le nom recopié. Le retour automatique du pare-feu reste actif.

| Outil | Effet |
|---|---|
| `set_firewall_options` | Active ou coupe le pare-feu du datacenter, règle ses politiques. |
| `add_firewall_rule` | Ajoute une règle au pare-feu du datacenter. |
| `update_firewall_rule` | Modifie ou déplace une règle du datacenter, le reste gardé. |
| `delete_firewall_rule` | Supprime une règle du datacenter, son nom recopié. |
| `add_firewall_ceph_rule` | Ouvre Ceph depuis le réseau du cluster. |
| `add_firewall_access_rules` | Ajoute les règles d'accès de {app} (8006, 22) qui manquent. |
| `add_firewall_ip_set` | Crée une liste d'adresses. |
| `delete_firewall_ip_set` | Supprime une liste d'adresses, son nom recopié. |
| `add_firewall_ip_set_entry` | Ajoute une adresse à une liste. |
| `delete_firewall_ip_set_entry` | Retire une adresse d'une liste, l'adresse recopiée. |
| `add_firewall_alias` | Ajoute un alias. |
| `update_firewall_alias` | Change l'adresse ou le commentaire d'un alias. |
| `delete_firewall_alias` | Supprime un alias, son nom recopié. |
| `set_firewall_node_options` | Règle le pare-feu d'un nœud : activé, nftables, journal. |
| `add_firewall_node_rule` | Ajoute une règle au pare-feu d'un nœud. |
| `update_firewall_node_rule` | Modifie ou déplace une règle d'un nœud, le reste gardé. |
| `delete_firewall_node_rule` | Supprime une règle d'un nœud, son nom recopié. |
| `add_firewall_node_access_rules` | Ajoute au nœud les règles d'accès de {app} qui manquent. |
| `add_firewall_group` | Crée un groupe de sécurité. |
| `update_firewall_group` | Change le commentaire d'un groupe de sécurité. |
| `delete_firewall_group` | Supprime un groupe de sécurité, son nom recopié. |
| `add_firewall_group_rule` | Ajoute une règle à un groupe de sécurité. |
| `update_firewall_group_rule` | Modifie ou déplace une règle d'un groupe, le reste gardé. |
| `delete_firewall_group_rule` | Supprime une règle d'un groupe, son nom recopié. |
| `set_firewall_vnet_options` | Règle le pare-feu d'un VNet : activé, politique, journal. |
| `add_firewall_vnet_rule` | Ajoute une règle de transfert à un VNet. |
| `update_firewall_vnet_rule` | Modifie ou déplace une règle d'un VNet, le reste gardé. |
| `delete_firewall_vnet_rule` | Supprime une règle d'un VNet, son nom recopié. |
| `create_firewall_profile` | Crée un profil de pare-feu, rien vers Proxmox. |
| `add_network_access_firewall` | Enregistre l'accès d'un pare-feu du rapport Réseau. |
| `update_network_access_firewall` | Modifie l'accès d'un pare-feu, le secret gardé. |
| `delete_network_access_firewall` | Supprime l'accès d'un pare-feu, son nom recopié. |
| `read_network_access_firewall` | Lit aussitôt les tunnels d'un pare-feu. |
| `add_network_access_unifi` | Enregistre un contrôleur UniFi. |
| `update_network_access_unifi` | Modifie un contrôleur UniFi, la clé gardée. |
| `delete_network_access_unifi` | Supprime un contrôleur UniFi, son nom recopié. |
| `read_network_access_unifi` | Lit aussitôt un contrôleur UniFi. |

## Gestes sensibles : en masse et Outils {#sensibles-masse}

Cette zone reprend la barre groupée de l'Inventaire, la CPU et la RAM en masse, les outils et les mises à jour d'un nœud. Un geste en masse rend d'abord l'aperçu et son `previewId`. Il nomme les VM et ne fait que compter celles hors de vos droits. Il n'agit qu'avec ce `previewId`, sous l'armement de chaque VM.

| Outil | Effet |
|---|---|
| `get_guests_delete_plan` | Ce que supprimerait la suppression de ces VM (blocages, sauvegardes PBS). |
| `get_guests_protected` | Parmi ces VM, celles dont la protection est posée. |
| `get_guests_bulk_migration_plan` | Plan d'une migration groupée : cibles, RAM, verdict par VM. |
| `bulk_guests_power` | Même geste d'alimentation sur plusieurs VM, résultat VM par VM. |
| `bulk_guests_power_job` | Même geste d'alimentation sur plusieurs VM, en un job. |
| `bulk_guests_ha` | HA de plusieurs VM (ajout, ignorée, désactivée, retrait), VM par VM. |
| `bulk_guests_ha_job` | HA de plusieurs VM, en un job. |
| `bulk_guests_snapshot_rollback_job` | Retour au dernier snapshot de chaque VM, le texte recopié. |
| `bulk_guests_snapshot_rollback_delete_job` | Retour au dernier snapshot puis sa suppression, le texte recopié. |
| `bulk_guests_snapshot_delete_job` | Supprime le dernier snapshot de chaque VM, le texte recopié. |
| `bulk_guests_protection_job` | Pose ou retire la protection de plusieurs VM, en un job. |
| `bulk_guests_agent_job` | Active l'agent QEMU de plusieurs VM, en un job. |
| `bulk_guests_migrate` | Migre plusieurs VM vers un même nœud, en un job. |
| `bulk_guests_backup` | Sauvegarde plusieurs VM tout de suite vers un stockage. |
| `bulk_guests_ram_reduction` | Réduit la RAM de plusieurs VM (Santé, « Réduire la RAM »). |
| `preview_cpu_bulk` | Aperçu du CPU en masse, VM par VM, et son `previewId`. |
| `apply_cpu_bulk` | Change le CPU de plusieurs VM, en un job. |
| `apply_ram_reclaim` | Libère la RAM des hôtes pour plusieurs VM, en un job. |
| `apply_tool` | Applique un outil (onboot, ha, ostype, évacuation, retour, relancer par migration) en un job. En production, l'accord nomme l'outil : un accord pour onboot ne sert pas à evacuate sur les mêmes VM. |
| `refresh_tool_updates` | Relit les mises à jour d'un nœud (`apt update`). |

## Gestes sensibles : étapes des jobs et planificateur {#sensibles-jobs}

Ces outils gèrent les programmations du planificateur d'actions et répondent aux étapes d'un job (maintenance, outils). L'armement demandé est celui du datacenter du job.

| Outil | Effet |
|---|---|
| `create_planner` | Crée une programmation du planificateur (JSON de l'API). |
| `update_planner` | Remplace une programmation par le JSON donné. |
| `delete_planner` | Supprime une programmation, son nom recopié. |
| `pause_planner` | Met une programmation en pause. |
| `resume_planner` | Reprend une programmation en pause. |
| `resolve_job_manual` | Répond à une étape qui attend une personne (fait, passée, choix). |
| `pass_job_step` | Passe une étape d'un job qui le permet. |
| `continue_job` | Continue un job arrêté sur une partie en échec. |
| `retry_job_phase` | Réessaie la partie en échec d'un job. |
| `retry_job_step` | Relance l'étape en échec d'un job. |

## Gestes sensibles : réseau et SDN {#gestes-reseau-sdn}

Les liens corosync, le réseau des nœuds, les noms alignés, le SDN et le rapport Réseau se modifient ici. Les gestes sont armés en production, avec l'objet et la valeur nommés. Retirer demande le nom recopié.

| Outil | Effet |
|---|---|
| `edit_corosync_link` | Modifie un lien corosync 1 à 7, un nœud à la fois ; nom du cluster recopié. |
| `remove_corosync_link` | Retire un lien corosync 1 à 7 ; nom du cluster recopié. |
| `apply_network_alignment` | Renomme les ponts au nom minoritaire, un nœud à la fois : un job. |
| `save_node_network` | Crée ou modifie un pont, un bond ou un VLAN d'un nœud, en attente. |
| `delete_node_network` | Retire une interface d'un nœud, en attente ; son nom recopié. |
| `cancel_node_network` | Annule le réseau en attente d'un nœud. |
| `apply_node_network` | Applique le réseau d'un nœud avec retour automatique. |
| `keep_node_network` | Garde le réseau appliqué d'un nœud. |
| `revert_node_network` | Remet tout de suite l'ancien réseau d'un nœud. |
| `add_network_device` | Déclare un appareil du rapport Réseau (dans {app} seulement). |
| `update_network_device` | Modifie un appareil du rapport Réseau, le reste gardé. |
| `delete_network_device` | Supprime un appareil du rapport Réseau ; son nom recopié. |
| `add_network_tunnel` | Déclare un tunnel IPsec du rapport Réseau. |
| `update_network_tunnel` | Modifie un tunnel déclaré, le reste gardé. |
| `delete_network_tunnel` | Supprime un tunnel déclaré ; son nom recopié. |
| `save_network_vlan` | Nomme un VLAN d'un datacenter et lui donne une couleur. |
| `create_sdn_zone` | Crée une zone SDN, en attente. |
| `update_sdn_zone` | Modifie une zone SDN, le reste gardé, en attente. |
| `delete_sdn_zone` | Supprime une zone SDN sans VNet ; son nom recopié. |
| `create_sdn_vnet` | Crée un VNet dans une zone, en attente. |
| `update_sdn_vnet` | Modifie un VNet, le reste gardé, en attente. |
| `delete_sdn_vnet` | Supprime un VNet sans sous-réseau ; son nom recopié. |
| `create_sdn_subnet` | Crée un sous-réseau d'un VNet, en attente. |
| `update_sdn_subnet` | Modifie un sous-réseau, le reste gardé, en attente. |
| `reserve_sdn_ip` | Réserve une adresse dans l'IPAM d'un VNet. |
| `release_sdn_ip` | Libère une adresse réservée à la main. |
| `apply_sdn` | Applique les changements en attente : aperçu puis `previewId`, un job. |
| `rollback_sdn` | Annule les changements en attente ; nom du datacenter recopié. |
| `create_sdn_vnet_job` | Nouveau VNet en un job : zone, VNet, sous-réseau, appliqués. |

## Gestes sensibles : maintenance des nœuds {#sensibles-maintenance}

Claude peut mener la maintenance d'un nœud ou de tout le cluster, lancer un script Helper-Scripts et copier l'hôte. Ces gestes sont armés en production, et l'aperçu avec son `previewId` vient avant le lancement.

| Outil | Effet |
|---|---|
| `launch_helper_script` | Crée un conteneur par un script Helper-Scripts lancé en root sur le nœud. |
| `backup_host_backup` | Sauvegarde la configuration de l'hôte vers le PBS, tout de suite. |
| `restore_host_backup` | Pose une copie de l'hôte à côté sur le nœud, son nom recopié. |
| `start_maintenance` | Lance la maintenance d'un nœud après son aperçu. |
| `resume_maintenance` | Reprend une maintenance arrêtée avant la fin. |
| `schedule_maintenance` | Programme la maintenance d'un nœud à une heure donnée. |
| `dismiss_maintenance_return` | Laisse les VM évacuées où elles sont. |
| `start_maintenance_cluster` | Met à jour tout le cluster, serveur après serveur, après son plan. |
| `set_maintenance_ha_migrate_policy` | Passe la politique d'arrêt HA en « migrate ». |
| `cancel_maintenance_schedule` | Annule une maintenance programmée. |

## Gestes sensibles : courant, cluster et cartes de gestion {#sensibles-courant}

Ces gestes touchent aux certificats et au script SSH de tous les nœuds, à l'arrêt complet du cluster et à la carte de gestion d'un nœud. Ils sont armés en production, et un arrêt demande le nom recopié.

| Outil | Effet |
|---|---|
| `start_cluster_node_certificates` | Renouvelle les certificats des nœuds, l'un après l'autre. |
| `start_cluster_node_scripts` | Met à jour le script SSH et retire le bandeau sur les nœuds. |
| `shutdown_cluster_power` | Arrête tout le cluster dans l'ordre, le nom du datacenter recopié. |
| `start_cluster_power` | Remet le cluster en route et relance les VM gardées. |
| `forget_cluster_power` | Oublie l'arrêt complet gardé. |
| `save_node_hardware_card` | Enregistre la carte de gestion d'un nœud (mot de passe jamais rendu). |
| `test_node_hardware_card` | Lit une carte de gestion sans rien enregistrer. |
| `power_node_hardware_on` | Démarre un nœud éteint par sa carte. |
| `power_node_hardware_off` | Arrête proprement un nœud par sa carte, son nom recopié. |
| `power_node_hardware_cycle` | Redémarre de force un nœud figé, son nom recopié. |
| `update_node_hardware_firmware` | Met à jour les firmwares d'un nœud par sa carte. |

## Gestes sensibles : nœuds {#sensibles-noeuds}

Vous trouverez ici le mapping, l'ajout et le retrait d'un nœud, ses réglages, sa clé SSH et ses optimisations. Ces gestes sont armés en production, et un retrait demande le nom recopié. Le mot de passe root n'est jamais rendu.

| Outil | Effet |
|---|---|
| `create_node_device_mapping` | Crée un mapping PCI ou USB du datacenter, un matériel par nœud. |
| `preview_node_join` | Vérifications avant d'ajouter un nœud, rien n'est changé. |
| `join_node_join` | Ajoute le nœud au cluster (pvecm add par la clé SSH), un job ; demande son empreinte SSH, comparée par une personne. |
| `resume_node_join` | Reprend un ajout arrêté après l'entrée au cluster. |
| `fix_node_onboarding` | Corrige une vérification du nouvel hôte par la clé SSH. |
| `remove_node_removal` | Retire un nœud du cluster en un job, son nom recopié. Nœud mort que rien ne dit éteint : `poweredOff`, une fois vérifié par la personne. |
| `fix_node_setting` | Règle les dépôts, le NTP ou le DNS d'un nœud comme les autres. |
| `create_node_ssh_key` | Crée la clé SSH de maintenance (la privée reste dans {app}). |
| `delete_node_ssh_key` | Supprime la clé et les empreintes, son empreinte recopiée. |
| `forget_node_ssh_host` | Oublie l'empreinte retenue d'un nœud ou d'un PBS réinstallé. |
| `test_node_ssh` | Essaie la clé sur un nœud ou un PBS, rien n'est changé. |
| `update_node_ssh_script` | Remplace le script de maintenance d'un nœud ou d'un PBS. |
| `start_node_ssh_script_pbs` | Passe le script et retire le bandeau d'un PBS, un job. |
| `set_node_tuning_governor` | Règle le governor CPU d'un nœud et le retient. |
| `remove_node_tuning_nag` | Retire le bandeau d'abonnement d'un nœud. |
| `remove_node_tuning_pbs_nag` | Retire le bandeau d'abonnement d'un PBS. |

## Gestes sensibles : secrets des VM {#sensibles-secrets-vm}

Cette zone concerne cloud-init, les clés de l'équipe, les commandes dans la VM et les journaux. Les gestes sont armés en production. Un mot de passe n'est jamais rendu, et les secrets sont masqués.

| Outil | Effet |
|---|---|
| `get_cloud_init` | Cloud-init d'une VM, mot de passe « défini » ou non seulement. |
| `get_cloud_init_network` | Adresses libres du VNet d'une carte. |
| `get_cloud_init_user_data` | Fichier user-data libre de la VM, sans son contenu. |
| `get_cloud_init_dump` | Configuration générée par Proxmox, secrets masqués. |
| `set_cloud_init` | Change le cloud-init d'une VM, le reste gardé, puis régénère. |
| `regenerate_cloud_init` | Régénère l'image cloud-init d'une VM. |
| `list_cloud_init_keys` | Clés SSH publiques de l'équipe. |
| `add_cloud_init_key` | Ajoute une clé publique de l'équipe. |
| `set_cloud_init_key_default` | Coche d'office une clé de l'équipe, ou non. |
| `delete_cloud_init_key` | Retire une clé de l'équipe, son nom recopié. |
| `run_ai_command` | Lance une commande de lecture proposée par l'IA. |
| `get_guest_command_limits` | Limites d'une commande dans la VM. |
| `probe_guest_command_docker_key` | Dit si la clé Docker peut passer par l'agent invité, sinon pourquoi. |
| `install_guest_command_docker_key` | Pose la clé Docker de {app} par l'agent invité, au niveau de l'hôte (`level` pour en changer). |
| `get_guest_errors` | Dernières erreurs du journal de la VM, secrets masqués. |
| `get_logs` | Journaux des nœuds, VM et conteneurs de mon périmètre. |
| `get_logs_progress` | Avancement d'une lecture des journaux. |
| `get_logs_context` | Vingt lignes avant et après une ligne de journal. |
| `get_logs_alerts` | Alertes sur motif des journaux et leurs déclenchements. |

## Gestes sensibles : Docker {#gestes-docker}

Claude agit sur les hôtes Docker, leurs piles et leurs conteneurs. Connecter un hôte ne demande pas d'armement, comme à l'écran. Les gestes sur les piles et les conteneurs sont armés en production, et la demande les nomme. Supprimer, oublier ou revenir en arrière demande le nom recopié. Les journaux et le terminal restent à l'écran.

| Outil | Effet |
|---|---|
| `key_docker` | Crée une fois la clé Docker de {app} ; rend sa clé publique et son empreinte. |
| `save_docker_host` | Connecte une VM comme hôte Docker (ou change sa connexion), puis l'essaie. |
| `try_docker_host` | Essaie une connexion Docker sans la garder (version, piles, empreinte). |
| `test_docker_host` | Teste la connexion enregistrée d'un hôte Docker. |
| `forget_docker_host` | Oublie la connexion d'un hôte Docker ; nom de la VM recopié, armé en production. |
| `bulk_docker_host_power` | Démarre, arrête ou redémarre des conteneurs : aperçu puis `previewId`. |
| `change_docker_host` | Met à jour ou supprime une pile ou un conteneur ; nom recopié pour supprimer. |
| `bulk_docker_host_change` | Met à jour ou supprime des conteneurs : aperçu, `previewId`, nombre recopié. |
| `create_docker_host_stack` | Crée une pile (compose.yaml, .env) et la lance dans un job. |
| `compose_docker_host_url` | Lit un compose.yaml à une adresse http(s), sans rien écrire. |
| `save_docker_host_files` | Enregistre compose.yaml et .env d'une pile, fichier omis gardé. |
| `apply_docker_host` | Enregistre et applique une pile : images tirées, services relancés. |
| `revert_docker_host` | Revient aux images d'avant la dernière mise à jour ; nom recopié. |
| `clean_docker_host` | Supprime images sans étiquette et cache de build, jamais les volumes. |
| `copy_docker_host_stack` | Recrée sur cet hôte une pile d'un autre hôte, l'originale gardée. |

## Gestes sensibles : datacenters {#gestes-datacenters}

Ajouter, modifier ou retirer un datacenter se fait dans {app} seulement. Changer la connexion d'un datacenter de production, l'en sortir ou le retirer demande l'armement. Le secret du jeton s'écrit mais ne se relit pas. L'adresse de l'application ne se change qu'à l'écran.

| Outil | Effet |
|---|---|
| `create_datacenter` | Ajoute un datacenter après un test de connexion ; secret jamais rendu. Refusé si un autre {app} y a agi récemment : ajoutez-le dans l'interface. |
| `update_datacenter` | Modifie un datacenter, le reste gardé ; en production, sa connexion et la sortie de la production sont armées. |
| `set_datacenter_color` | Choisit la couleur d'un datacenter dans la palette. |
| `delete_datacenter` | Retire un datacenter de {app} (rien dans Proxmox) ; son nom recopié. |
| `test_datacenter` | Teste une connexion Proxmox sans l'enregistrer. |
| `start_datacenter_token_rights` | Lance « Vérifier les droits » du jeton d'un datacenter. |
| `test_public_address` | Teste une adresse de l'application depuis le serveur, sans la changer. |

## Droits, annuaire et droits de connexion {#lectures-droits}

Claude lit la page Droits si vous avez la fonction « Droits et comptes » sur tout. Une clé limitée à des groupes d'objets ne la lit pas. Rien ne s'écrit ici : comptes, profils, attributions, groupes, demandes d'accès, mandats et armement restent aux personnes.

| Outil | Effet |
|---|---|
| `get_accounts_users` | Comptes locaux : identifiant, nom, mail, actif, mot de passe défini ou à changer. |
| `get_rights_groups` | Groupes de personnes, leurs membres et le groupe d'annuaire rattaché. |
| `get_rights_roles` | Profils intégrés puis personnalisés, leurs fonctions et leurs attributions. |
| `get_rights_role_notifications` | Notifications par défaut d'un profil, par famille et par moyen. |
| `get_rights_datacenters` | Datacenters à choisir pour un périmètre (sans lire Proxmox). |
| `get_rights_clients` | Clients du registre à choisir pour un périmètre « client ». |
| `get_rights_scope_options` | Pools et VM d'un datacenter, pour un périmètre pool ou VM. |
| `get_rights_assignments` | Qui a quel profil, sur quel périmètre. |
| `get_rights_admin_revocations` | Demandes d'accès en attente d'un autre admin, en lecture. |
| `get_rights_access` | Droits effectifs d'une personne ou d'un groupe. |
| `get_rights_explanation` | « À quoi a droit » une personne, par datacenter, avec le pourquoi. |
| `get_rights_suggestions` | Stockages, réseaux et ISO proposés pour un pool de VM. |
| `list_object_groups` | Groupes d'objets, ceux des datacenters d'abord. |
| `get_object_group` | Un groupe d'objets, ses objets introuvables marqués. |
| `get_object_group_holders` | Pour chaque groupe d'objets : qui le tient (personne, groupe, clé), son rôle et par quel groupe. |
| `preview_object_group_change` | « Ce que ça change » d'un groupe d'objets, sans rien enregistrer. |
| `preview_object_group_delete` | Avant de supprimer un groupe d'objets : refus nommé ou pertes. |
| `get_object_usage` | « Où est-il utilisé ? » : groupes, personnes et clés qui l'atteignent. |
| `search_objects` | Objets de l'inventaire par nom et nature, pour un groupe. |
| `get_sign_in_rights_people` | Personnes venues par OpenID ou l'annuaire, et leurs groupes. |
| `get_sign_in_rights_linked_groups` | Groupes reliés à un profil et un périmètre. |
| `get_sign_in_rights_directory_counts` | Membres de chaque groupe Entra ID relié, comptés dans Graph. |
| `get_sign_in_rights_directory_members` | Membres d'un groupe relié : venus ou non, profils obtenus. |
| `get_sign_in_rights_search` | Cherche un groupe par son nom (Entra ID, annuaire, déjà vus). |
| `preview_sign_in_rights_change` | Personnes touchées si un groupe relié change de profil. |
| `preview_sign_in_rights_link` | Personnes touchées si un groupe est relié. |
| `preview_sign_in_rights` | « Tester un compte » : ce qu'il obtiendrait à sa connexion. |

## Gestes sensibles : réglages et intégrations {#sensibles-reglages}

Cette zone couvre la clé de l'IA, l'export de la configuration, Grafana, les intégrations, Loki, les paramètres et la collecte de Prometheus. Rien ne part vers Proxmox, donc il n'y a pas d'armement. Un secret donné ne ressort jamais.

| Outil | Effet |
|---|---|
| `get_ai_key` | Dit d'où vient la clé d'API de l'IA (Paramètres, serveur, démo, aucune), jamais la clé. |
| `set_ai_key` | Enregistre la clé d'API de l'IA, chiffrée ; auditée sans elle. |
| `delete_ai_key` | Retire la clé d'API saisie ; « Claude » recopié. |
| `get_configuration_transfer` | Parties d'un export et leur nombre de lignes. |
| `export_configuration_transfer` | Exporte les parties choisies en .zip (base 64), sans secret ni base. |
| `verify_configuration_transfer` | Vérifie un fichier d'export partie par partie, sans rien écrire. |
| `get_configuration_transfer_demo` | Dit si le paquet de démo peut être chargé. |
| `load_configuration_transfer_demo` | Charge le paquet de démo (démo seulement, base sans datacenter). |
| `get_grafana` | État de Grafana : réglé, jeton au coffre ou non, tableaux et dernière poussée. |
| `set_grafana_token` | Range le jeton de Grafana au coffre ; audité sans lui. |
| `test_grafana` | Teste Grafana et dit quels tableaux y ont été modifiés. |
| `push_grafana` | Pousse les tableaux fournis dans Grafana, en remplaçant ceux qui y sont. |
| `list_integrations` | Réglages de chaque intégration ; un secret seulement « défini » ou non. |
| `save_integration` | Enregistre une intégration, le reste gardé (secret compris). |
| `test_integration` | Teste une intégration (mail, Teams, Odoo, connecteur) sans rien enregistrer. |
| `get_loki` | État de Loki : réglé, secret au coffre ou non. |
| `set_loki_secret` | Range le mot de passe ou le jeton de Loki au coffre ; audité sans lui. |
| `test_loki` | Teste la connexion à Loki avec les réglages en service. |
| `list_pilotage_settings` | Paramètres du groupe Pilotage, valeur, défaut et bornes. |
| `set_pilotage_setting` | Change un paramètre du groupe Pilotage ; rend la valeur d'avant. |
| `reset_pilotage_setting` | Remet un paramètre du groupe Pilotage par défaut ; rend la valeur d'avant. |
| `get_prometheus_collect` | État de la collecte de Prometheus, jamais le jeton. |
| `delete_prometheus_collect` | Révoque le jeton de collecte de Prometheus ; « Prometheus » recopié. |
| `list_settings` | Paramètres de la page Paramètres, filtrables par groupe. |
| `set_setting` | Change un paramètre (sauf sécurité et adresse) ; rend la valeur d'avant. |
| `reset_setting` | Remet un paramètre par défaut (sauf sécurité) ; rend la valeur d'avant. |

## Gestes sensibles : clients et partenaires {#sensibles-clients}

Ces gestes portent sur la fiche d'un client, son déploiement, le catalogue, le registre, les clients détectés, le réseau et les partenaires. L'armement est celui de l'écran : le client pour sa fiche, le datacenter pour une reprise ou le réseau. Une clé ne crée ni ne retire jamais le compte du portail.

| Outil | Effet |
|---|---|
| `run_client_action` | Lance un gros bouton de la fiche (relance, redémarrer, arrêter, démarrer tout). |
| `check_client_check` | Lance la vérification d'un client, puis la relit. |
| `launch_client_operation` | Lance une opération du catalogue sur un client (valeurs jamais rendues). |
| `stop_client_operation_run` | Demande l'arrêt d'une tâche lancée sur un client. |
| `destroy_client_operation` | Détruit l'environnement d'un client, son code recopié et le motif donné. |
| `power_client` | Démarre, redémarre ou arrête proprement une VM du pool d'un client. |
| `deploy_client_deploy` | Déploie un nouveau client après son plan et son `previewId`. |
| `retry_client_deploy` | Relance un déploiement en échec. |
| `abandon_client_deploy` | Abandonne un déploiement en échec, le code recopié. |
| `create_client_catalog` | Ajoute une opération au catalogue. |
| `import_client_catalog` | Ajoute les opérations proposées par des templates Semaphore. |
| `update_client_catalog` | Modifie une opération du catalogue. |
| `import_client_registry` | Importe les pools d'un datacenter des clients en fiches. |
| `import_client_registry_semaphore` | Importe des environnements Semaphore en fiches. |
| `create_client_registry` | Crée une fiche à la main, son pool vérifié. |
| `update_client_registry` | Modifie une fiche, ce qui n'est pas donné gardé. |
| `set_client_registry_active` | Active ou désactive un client. |
| `create_client_registry_semaphore_environment` | Donne son environnement Semaphore à une fiche qui n'en a pas. |
| `delete_client_registry` | Supprime la fiche d'un client jamais déployé, son nom recopié. |
| `list_detected_clients` | Liste les clients détectés sur les datacenters des clients. |
| `take_over_detected_client` | Reprend un client détecté : sa fiche seule. |
| `get_client_environment` | Lit le réseau d'un client : VLAN, état OpenTofu, écarts. |
| `get_client_portal_account` | Lit le compte du portail d'un client, jamais un mot de passe. |
| `get_client_network_setup` | Lit ce qu'il faut pour composer un environnement. |
| `get_client_network_plan` | Calcule le réseau d'un nouveau client, sans rien écrire. |
| `deploy_client_network` | Déploie le réseau d'un nouveau client par OpenTofu, code-NN (code et n° du client) recopié. |
| `create_partner` | Ajoute un partenaire au registre. |
| `update_partner` | Modifie un partenaire. |
| `attach_partner` | Rattache des clients à un partenaire. |
| `detach_partner` | Retire un client d'un partenaire. |
| `delete_partner` | Supprime un partenaire sans client, son code recopié. |
| `set_partner_servers` | Range les machines d'un client (environnement et rôle). |

## Montée de version, mandats, Santé, planificateur et paquets {#trous}

Vous trouverez ici les fonctions arrivées en dernier, dont les deux montées de version.

- **Montée d'un nœud** : lire l'état, « Valider », puis lancer. Il faut l'aperçu et son `previewId`, le nom du datacenter recopié et l'armement du nœud nommé.
- **Montée d'une VM Debian** : lire l'offre et les contrôles, puis lancer sous armement, avec le nom recopié. Le lancement fait un snapshot, met à jour les paquets et redémarre la VM.

| Outil | Effet |
|---|---|
| `get_node_major_upgrade` | Lit l'état de la montée d'un nœud : versions, prérequis, pve8to9, dépôts tiers, validation. |
| `validate_node_major_upgrade` | « Valider » la montée d'un nœud, obligatoire avant de la lancer ; rien n'est écrit. |
| `start_node_major_upgrade` | Lance la montée d'un nœud : l'état et son `previewId`, puis le nom du datacenter recopié. |
| `get_guest_dist_upgrade_offer` | Dit si une VM peut monter à la version suivante de Debian. |
| `get_guest_dist_upgrade` | Lit les contrôles de la montée d'une VM, ses dépôts tiers et ce qui bloque. |
| `start_guest_dist_upgrade` | Monte une VM Debian à la version suivante (snapshot d'abord), le nom de la VM recopié. |
| `list_key_mandates` | Liste les mandats de la clé qui appelle, jamais ceux d'une autre. |
| `get_health_fix_rows` | Diagnostique d'un coup les points d'un bloc de la Santé. |
| `run_planner_now` | Exécute une programmation tout de suite, son nom recopié. |
| `list_app_packages` | Liste les paquets d'application, retirés compris. |
| `add_app_package` | Enregistre un paquet d'application (adresse et somme SHA-256), rien n'est installé. |
| `verify_app_package` | Revérifie la somme d'un paquet : conforme, il est reproposé ; différente, il est retiré. |

## Modèles d'application {#modeles-applications}

Claude liste et lance les [modèles d'application](modeles-applications.md) qui vous sont ouverts. Il faut cocher exprès le droit **Applications (modèles)** de la clé, et l'armement se demande par modèle. Il ne peut ni créer, ni modifier, ni lire un modèle.

| Outil | Effet |
|---|---|
| `list_app_templates` | Modèles que la clé peut lancer : clé, nom, genre de source, paramètres et secrets par nom, jamais les lignes. |
| `install_app_template` | Installe une application dans une VM depuis un modèle (job Contrôles, Source, Installation, Nettoyage), attend sa fin ; refusé sous l'armement de la prod par passkey. |
