# {app} par Claude (MCP)

Dites à Claude « fais-moi une VM pour tester mon truc » ou « pourquoi compta2 n'est plus sauvegardée ? ». Il lit l'infrastructure, crée vos VM de test dans le labo et fait les gestes courants sur les VM. Il agit **avec vos droits, jamais plus** : mêmes contrôles, mêmes garde-fous, même armement et même audit qu'à l'écran.

## En résumé {#en-resume}

- **[Brancher Claude Code](#brancher-claude-code)** : créer une clé et connecter Claude en quatre étapes.
- **[Exemples de phrases](#exemples-de-phrases)** : savoir quoi lui demander.
- **[Ce que Claude peut faire](#ce-que-claude-peut-faire)** : trouver l'outil qui correspond à un geste.
- **[Mesurer](#mesures)** : lire l'historique et les pics de charge pour dimensionner.
- **[Armement](#armement)** : comprendre ce qui se passe quand Claude veut agir en production.

## Brancher Claude Code {#brancher-claude-code}

Il vous faut Claude Code installé sur votre poste et un compte {app}. Le branchement se fait une seule fois.

1. Ouvrez **Mon compte**, puis cliquez **Clés API/MCP**.

   ![Mon compte, Clés API/MCP](images/labo-mcp-1.png)

2. Tapez un **Nom** (« Claude Code »), choisissez les **Droits** (**Écriture de tout** pour que Claude agisse), puis cliquez **Créer**.

   ![Nom et droits de la clé](images/labo-mcp-2.png)

3. Copiez la commande affichée (la clé ne s'affiche **qu'une fois**) et lancez-la dans un terminal.

   ![La clé et la commande](images/labo-mcp-3.png)

```sh
claude mcp add --transport http wilco https://wilco.example.com/mcp --header "Authorization: Bearer wlc_…"
```

4. Dans Claude Code, tapez `/mcp` : **wilco** est connecté. L'adresse du serveur est celle du site, suivie de `/mcp`.

Claude ne voit que les outils de vos rôles : ceux du labo si vous avez le labo, ceux de l'infrastructure si vous la lisez.

## Exemples de phrases

Parlez-lui comme à un collègue, en nommant la VM ou le datacenter. Voici quelques demandes qui marchent, de la simple lecture au geste sensible.

- « Quels modèles du labo puis-je créer ? » ; « Fais-moi une VM Debian taille M pour tester mon correctif. »
- « Quelles VM de Paris sont arrêtées ? » ; « Montre-moi la fiche de compta2. »
- « Qu'y a-t-il à voir dans la Santé ? » ; « Quelles VM ne sont dans aucune sauvegarde programmée ? »
- « Redémarre compta2. » ; « Prends un snapshot de web01 avant ma mise à jour. »
- « Passe web01 à 8 Gio de RAM. » ; « Migre web01 sur pve2. »
- « Supprime test-old. » (Claude vous demande de taper son nom.)

## Ce que Claude peut faire

Vous n'avez pas à connaître ces outils : Claude choisit le bon. Ces tableaux servent à vérifier qu'un geste existe et ce qu'il fait. Ils couvrent le labo, la lecture de l'infrastructure et les gestes sur les VM. Les autres sont dans [Outils de Claude par zone](mcp-outils.md).

**Labo.** Claude n'agit que sur vos propres environnements, même si vous administrez le labo, et un refus est audité. Un environnement se désigne par son nom ou son identifiant (paramètre `environment`).

| Outil | Effet |
|---|---|
| `list_templates` | Modèles et templates permis, tailles S/M/L, durée de vie, quota. |
| `list_environments` · `get_environment` | Mes environnements : état, IP, commande SSH ou RDP. |
| `create_environment` | Crée (modèle, taille, nom, durée), attend qu'il soit prêt, puis rend IP et commande. |
| `start_environment` · `stop_environment` | Démarre / éteint proprement. |
| `extend_environment` | Prolonge, comme **Prolonger** sur sa page (dans la limite des prolongations en libre-service). |
| `delete_environment` | Supprime un de **mes** environnements, après que vous avez tapé son nom exact. |

**Lire l'infrastructure.** Ces outils ne demandent aucun armement, sauf `fix_health_point`, qui agit.

| Outil | Effet |
|---|---|
| `list_datacenters` | Datacenters, n°, production ou test. Un datacenter se désigne par son identifiant, son nom, son n° ou le nom de ses adresses (`lyon-lab`). |
| `list_nodes` · `list_guests` | Nœuds ; VM et LXC avec leurs IP, leur OS et sa fin de support. Filtres : datacenter, nœud, type, état, pool, OS ou `hors-support`, et texte (nom, étiquette, n°, IP même partielle). |
| `get_guest` | Fiche d'une VM : état, ressources, réseau, IP, sauvegarde programmée, config en attente, OS et fin de support, puis six [lignes de détail](#fiche-vm). |
| `get_health` | Points à voir de la [Santé](sante.md), chacun avec sa référence (`target`, `check`, `subject`) et « geste possible » quand il en a un. |
| `diagnose_health_point` | Diagnostic d'un point : cause, geste proposé, cible, et s'il est réalisable maintenant. |
| `fix_health_point` | Applique le geste proposé par le diagnostic, jamais un autre, avec les droits de la page Santé : armement, la demande nomme le point, la cible et le geste. Quand le geste porte sur une liste ou un choix, le diagnostic donne un `previewId`, à redonner. |
| `list_tasks` · `list_guest_tasks` | Tâches récentes, ou celles d'une VM (UPID et n° de l'opération). |
| `get_task_log` | Journal d'une tâche (UPID) : état, code de fin, dernières lignes. |
| `wait_task` | Attend la fin d'une tâche (UPID rendu par une action), puis rend son état et la fin du journal. L'attente est limitée par le réglage « Attente d'une tâche par Claude ». |
| `get_backups` · `list_guest_backups` · `list_backup_jobs` | Rapport des sauvegardes (VM non couvertes) ; sauvegardes d'une VM ; sauvegardes programmées. |
| `get_guest_vulnerabilities` | Failles d'une VM, la plus grave d'abord, avec la version qui corrige et les paquets pour `update_guest_packages`. |
| `get_guest_updates` | Mises à jour en attente d'une VM (dont sécurité), redémarrage requis avec sa raison, geste possible ou ce qui le bloque ; rien n'est lancé. |
| `get_guest_audit` | Dernières lignes du journal d'audit d'une VM, les plus récentes d'abord : heure, personne, action, résultat (échecs et refus compris). |
| `get_vulnerabilities` | Rapport Failles : par logiciel, VM touchées et failles comptées à part, chaque VM avec son datacenter. |
| `list_snapshots` · `get_new_vm_options` | Snapshots d'une VM ; choix d'une nouvelle VM (VNets, nœuds, stockages, modèles, ISO), modèles de conteneurs. |
| `get_history` | Historique de charge d'une VM, d'un nœud, d'un stockage, ou de toutes les VM d'un nœud ou d'un datacenter ([détail](#mesures)). |
| `get_peaks` | Pics d'un datacenter ou d'un nœud : vCPU simultanés, 95e et 99e centiles, heures et jours de pointe, VM saturées, RAM allouée et utilisée. |
| `get_ceph` · `get_pressure` | Ceph (santé, débit, IOPS, latences de chaque OSD, pools) ; pression PSI des nœuds, ARC ZFS et KSM. |

**Gestes sur les VM.** Chacun demande le même droit qu'à l'écran ([Droits](droits.md)).

| Outil | Effet |
|---|---|
| `start_guest` · `shutdown_guest` · `reboot_guest` · `stop_guest` · `suspend_guest` · `resume_guest` | Démarrer, arrêter proprement, redémarrer, forcer l'arrêt, suspendre, reprendre. |
| `backup_guest` · `add_guest_to_backup_job` · `restore_guest` | Sauvegarder maintenant ; ajouter à une sauvegarde programmée ; restaurer par-dessus (nom tapé). |
| `create_snapshot` · `rollback_snapshot` · `delete_snapshot` | Snapshot : créer ; revenir, supprimer (nom tapé). |
| `create_snapshots` | Snapshot de plusieurs VM d'un datacenter, sous un même nom : une opération, une étape par VM, une seule demande d'armement ; un modèle coché est écarté et nommé. |
| `set_guest_resources` · `add_guest_disk` | RAM et CPU, comme la carte Configuration de la fiche ; ajouter un disque. |
| `add_guest_network` | Ajouter une carte réseau (`netN` au premier numéro libre) : pont ou VNet, VLAN, modèle (VM), pare-feu ; armement. |
| `update_guest_packages` | [Mettre à jour les paquets](fiche-vm.md#mettre-a-jour-les-paquets) d'une VM en marche : tout, sécurité ou paquets nommés, avec un snapshot d'abord. Jamais de redémarrage sans le demander. Pour pfSense, OPNsense et TrueNAS SCALE : mode « tout » seul, jamais de version majeure. |
| `run_guest_command` | Lancer une commande dans une VM en marche (agent QEMU requis) ou un conteneur, jamais sur un nœud. Voir [Lancer des commandes](#commandes). |
| `run_docker_command` | Lancer une commande dans un conteneur Docker en marche d'un hôte Docker enregistré (`docker exec`, sans terminal). Mêmes règles que `run_guest_command`. |
| `docker_logs` | Dernières lignes des journaux d'un conteneur Docker (sans suivre). Droit **Commandes** de la clé, audité comme une console. |
| `restart_container` | Redémarrer un conteneur Docker (bouton Redémarrer de la page Docker) : armement, la demande nomme la VM et le conteneur ; tâche à suivre avec `list_tasks`. |
| `get_guest_balloon` · `set_guest_balloon` · `balloon_now` | RAM dynamique d'une VM : état et minimum proposé, régler le minimum, récupérer tout de suite (fiche de la VM). |
| `pin_network_cards` | Épingler les noms des cartes d'un nœud puis le **redémarrer**, comme « Épingler et redémarrer » de Santé. Armement : la demande nomme le nœud et les cartes (`pve1 : enp1s0 → nic0`). |
| `list_certificates` | Certificats de la page [Certificats](securite.md#certificats) : interface, nœuds, PBS, IPMI, Gatus, état et jours restants. |
| `enable_acme` | Activer ACME sur un nœud (compte, e-mail, domaine, défi HTTP ou DNS) : armement, la demande nomme le nœud. |
| `list_probes` · `create_probe` · `update_probe` · `delete_probe` | Sondes Gatus (tous les types, SCTP et gRPC compris), mêmes contrôles que la page Sondes ; variables `$` refusées. |
| `list_docker_containers` | Conteneurs d'un hôte Docker : nom, image, état, date de l'image ; tri `name` ou `image-date`. |
| `set_guest_network` | Changer une carte réseau : pont, VLAN, et pour un conteneur IP et passerelle ; l'IP d'une VM se règle dans la VM. |
| `why_hidden` | Dit pourquoi un outil est caché ou refusé : clé resserrée ou en lecture, droit Commandes, droit du domaine, ou fonction de la personne de la clé. |
| `create_vm` · `clone_guest` · `migrate_guest` · `relocate_guest` · `delete_guest` | Créer (avec pool et tags, sur un VNet ou un pont), cloner, migrer, déménager vers un autre datacenter, supprimer (nom tapé). |
| `create_container` | Créer un conteneur LXC non privilégié, comme la fenêtre Nouveau LXC : modèle présent ou du dépôt, réseau (VNet ou pont), mot de passe root ou clés SSH, jamais journalisés. |

- Chaque geste répond en une ligne, avec la tâche Proxmox et le [n° de l'opération](numeros.md) pour le suivre. Il est tracé sous le n° du même geste à l'écran, avec le n° de la clé.
- Un paramètre absent, inconnu ou hors des valeurs permises est refusé. La réponse le nomme et donne la liste des paramètres de l'outil.
- Un snapshot se nomme par `snapshot` dans les trois outils.

### Lancer des commandes {#commandes}

`run_guest_command` et `run_docker_command` sont les outils les plus sensibles.

- Il faut être Admin infra, et avoir coché exprès le droit **Commandes dans une VM ou un CT** de la clé. « Écriture de tout » et « Tous mes droits » ne le comprennent jamais.
- L'armement est demandé. Si « Armement de la prod par passkey » est activé, l'outil est refusé : chaque commande se signe alors dans l'interface.
- L'accord porte sur **cette commande-là** : la demande affiche son texte exact et son empreinte. Il sert une seule fois. Une autre commande, ou la même une seconde fois, redemande un accord.
- La durée, la longueur de la commande et la taille de la sortie sont limitées (Paramètres › Opérations).
- La commande, son code, sa durée et sa sortie vont à l'audit, et **les secrets n'y sont pas masqués**.

## Mesurer pour dimensionner {#mesures}

Faut-il plus de vCPU ou de RAM à cette VM ? Quatre outils en lecture seule donnent les chiffres pour en décider. Ils demandent de lire le datacenter entier, sauf `get_history` pour une seule VM.

| Outil | Paramètres | Exemple |
|---|---|---|
| `get_history` | `datacenter` ; `vmId`, ou `node`, ou `node` + `storage`, ou `allGuests` (avec ou sans `node`) ; `timeframe` (`hour`, `day`, `week`, `month`, `year`, défaut `day`) ; `cf` (`AVERAGE` ou `MAX`) ; `limit` | « Historique d'une semaine, en max, de toutes les VM de angersh » |
| `get_peaks` | `datacenter` ; `node` ; `timeframe` (défaut `week`) ; `cf` (défaut `MAX`) ; `limit` (VM saturées listées) | « Pics de CPU de angersh sur le mois » |
| `get_ceph` | `datacenter` | « Latence des OSD de angersh » |
| `get_pressure` | `datacenter` ; `node` | « Pression CPU des nœuds de angersh » |

- La réponse commence par le **pas réel** (« step 1800 s »), puis donne une ligne par point, en heure UTC.
- Le CPU est en vCPU pour une VM, en cœurs utilisés pour un nœud. `MAX` garde le pic de chaque pas.
- Un appel sur toutes les VM en rend 300 au plus (`labo.mcp.historique-max`), et compte le reste. Une VM est saturée à partir de 95 % de ses vCPU (`labo.mcp.pics-seuil`).
- `get_peaks` donne ses dates, ses heures et ses jours de pointe à l'heure locale de l'application (Europe/Paris), heure d'été comprise.
- La pression PSI et l'ARC ZFS demandent Proxmox VE 9. L'API Proxmox ne donne pas le débit par pool Ceph.
- Une clé en lecture seule ne voit que les outils de lecture. Un outil d'écriture appelé quand même est refusé.

`get_peaks` compare aussi l'hôte à ses VM, sur la même période. En `MAX`, la somme des VM est un majorant.

| Champ | Contenu |
|---|---|
| `host cores used p95` et `p99` | Cœurs utilisés par l'hôte. |
| `at host peak (date)` | Au pic de l'hôte : `host cores` (cœurs de l'hôte), `guest vcpu` (somme des vCPU des VM), `outside guests` (la différence : Ceph, Proxmox). |
| `swap used peak` | Pic de swap, en Gio. |
| `iowait peak` et `p95` | Attente E/S, en %. |

## Détail de la fiche d'une VM {#fiche-vm}

Pour comparer finement deux VM, `get_guest` ajoute à la fiche une ligne `Clé : valeur` par sujet, lue dans la configuration de la VM et dans la HA. Quand un champ est absent, la ligne donne le défaut de Proxmox, sinon `—`. Un conteneur n'a pas les champs propres à QEMU.

| Ligne | Contenu |
|---|---|
| `CPU` | `type host, numa 0, cpulimit —, cpuunits 100` ; type absent : `défaut (kvm64/x86-64-v2-AES)`. Conteneur : `cpulimit` et `cpuunits` seulement. |
| `Mémoire` | `balloon actif, min 2048 Mio` ; `balloon 0` : `balloon désactivé` ; absent : `balloon actif, min = memory`. Conteneur : `swap`. |
| `Disques détail` | Par disque `cache`, `iothread`, `aio`, `discard`, `ssd` (défauts `none`, `0`, `io_uring`, `ignore`, `0`) ; `efidisk0` : `efitype`, `pre-enrolled-keys` ; `tpmstate0` : `version`. |
| `Tags` | Les tags tels que Proxmox les garde (`prod;web`). |
| `HA détail` | `started, règle ha-rule-1, max_restart 1, max_relocate 1` ; `non géré` sans ressource HA ; `illisible` si elle n'a pas pu être lue. La ligne `HA` donne l'état seul. |
| `Affinité` | Les règles node-affinity et resource-affinity (PVE 9) qui citent la VM, avec nœuds et priorités ou l'affinité et ses VM ; `—` sans règle. |

## Armement {#armement}

Claude suit les mêmes règles que l'écran ([Sécurité](securite.md)). Sur un datacenter de test, armé d'office, il agit tout de suite. En production, il doit d'abord obtenir l'accord d'une personne, et cette section dit comment.

### En production {#armement-production}

1. Au premier appel, Claude ne fait **rien**. Il vous donne un lien vers la demande d'armement, qui montre le geste, la VM et l'appel exact : l'outil et toutes ses valeurs, sauf les secrets (•••). Elle arrive aussi en notification, avec **Voir la demande**.
2. Une personne dont l'armement couvre toutes les VM de la demande clique **Autoriser** ou **Refuser**. Si une VM de la demande a changé depuis, rien n'est accordé. Pour créer ou recevoir une VM, il faut couvrir le datacenter entier. Pour les autres personnes, la demande est introuvable.
3. Claude rappelle l'outil avec les mêmes valeurs. L'accord sert **une seule fois**, dans les 15 minutes par défaut. Un appel différent, ou le même une seconde fois, redemande un accord. Sans réponse en 10 minutes, la demande tombe.

- Certains gestes n'écrivent que dans {app}, et l'écran ne les arme pas. Une clé demande quand même l'accord d'une personne : changer la connexion d'un datacenter ou d'un PBS de production ou le retirer, supprimer la clé SSH de maintenance, cocher d'office une clé d'équipe, déployer un client, interrompre un job, déprogrammer une maintenance, supprimer ou reprendre une programmation, couper les notifications, oublier un hôte Docker.

Pour un **serveur PBS** ou un **client** de production, la demande est la même. L'accorde qui a **Opérer les PBS** sur ce serveur, ou **Opérer les clients** sur le client entier. L'accord ne vaut que pour lui.

### Signer avec une passkey {#armement-passkey}

Si « Armement de la prod par passkey » est activé, **Autoriser** demande votre [passkey](compte.md#passkeys).

- Elle signe cette demande exacte, une seule fois. Refuser n'en demande pas.
- Sans passkey active, personne ne peut autoriser : ajoutez la vôtre dans **Mon compte**.
- {app} n'envoie alors aucun code. Si Claude vous en demande un, ne le donnez pas.

### Répondre par un code dans Claude Code {#armement-code}

Sans l'armement par passkey, et si votre propre armement couvre la demande, vous pouvez l'accorder sans quitter Claude Code. {app} vous envoie un code à 4 chiffres par mail et dans votre cloche, jamais par Teams. Claude Code vous le demande, avec le geste, la VM et le datacenter. Le bon code vaut **Autoriser**.

- Le code sert une fois, pendant 2 minutes, avec 3 essais. Un nouvel appel ne remet pas les essais à zéro. Chaque refus est tracé, jamais le code.
- Après trop d'essais, un code échu, une question fermée ou une VM qui a changé, il reste le lien.
- Une clé d'API utilisée sans Claude Code passe toujours par le lien.

### Sans demande {#armement-sans-demande}

- Un **mandat** en cours sur la clé, pour ce geste et un groupe qui contient la VM, laisse passer l'appel, sauf les gestes qui ouvrent l'accès root. Il est tracé avec le n° du mandat. Sans mandat, la page de la demande propose **Donner un mandat** ([Mon compte](compte.md#mandat)).
- Une sauvegarde hors mode `stop` ne demande jamais d'armement, comme à l'écran.

### Ce que Claude ne peut jamais faire {#armement-limites}

- Pour supprimer une VM, restaurer par-dessus, revenir à un snapshot ou en supprimer un, il faut le nom ou le n° de la VM, **tapé par vous**. Pour un environnement du labo (`confirmName`), il faut son nom. Les majuscules sont libres.
- Une clé n'arme jamais elle-même et ne décide jamais d'une demande. Le code ne passe que par votre mail et votre cloche, qui ne le montre pas à une clé.
- Votre armement dans l'interface ne vaut pas pour vos clés, ni pour une programmation faite par une clé : enregistrez-la vous-même pour la reprendre à votre nom. L'accord d'une clé ne vaut ni pour une autre clé, ni pour vous.
- La console, le terminal Docker et le shell de nœud restent fermés à une clé. Claude passe par les outils de commande, avec le droit **Commandes**.

## Bon à savoir

- **Clé API/MCP** : si elle fuite, révoquez-la dans **Mon compte**. Elle est refusée dès l'appel suivant, et une opération qu'elle a lancée s'arrête à la prochaine écriture, après avoir remis en état ce qu'elle avait changé. Changer votre mot de passe révoque toutes vos clés, comme la désactivation ou la suppression du compte.
- **Langue** : Claude reçoit les réponses dans votre langue (**Mon compte**), comme vos mails.
- **Fonctions fermées aux clés** : les comptes, les droits, les clés et l'armement sont refusés à Claude, et ces outils ne lui sont pas montrés.
- **Débit** : les gestes de Claude comptent dans la même limite par minute que vos modifications à l'écran.
- **Labo en production** : armez-le d'abord dans **Mon labo** ([Guide du labo](labo.md)), puis relancez Claude.
- **Création longue** : si Claude répond « en création », redemandez l'état une minute plus tard.
- **Mots de passe Windows** : ils se lisent dans **Mon labo**, jamais par Claude.
- **Version et formats** : le serveur a la version de l'application. Ce que rend chaque outil est dans la [liste des outils du serveur MCP](mcp-changelog.md).
- **Désactiver** : un administrateur coupe les clés avec `securite.jetons.actifs` et le serveur MCP avec `labo.mcp.actif` ([Paramètres](parametres.md)).
