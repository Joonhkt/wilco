# Proxmox Backup Server

La page **Sauvegardes** montre vos serveurs PBS : leur place, leurs sauvegardes et ce qui a échoué. Vous pouvez aussi y restaurer une VM, même supprimée, régler les jobs et rendre de la place.

![Proxmox Backup Server](images/page-pbs.png)

## En résumé {#en-resume}

- **[Surveiller](#vue-densemble)** : voir la place restante et les échecs de chaque serveur.
- **[Piloter un serveur](#fiche-dun-serveur)** : le vérifier, le purger, le nettoyer, le mettre à jour ou le redémarrer.
- **[Régler les jobs](#jobs-du-pbs)** : programmer une copie, une purge ou une vérification, ou synchroniser deux PBS.
- **[Ajouter de la place](#datastores-et-disques)** : créer un datastore ou un namespace.
- **[Restaurer une VM](#restaurer)** : la recréer ou la remplacer, même si elle a été supprimée.
- **[Tester une restauration](#tester-la-restauration)** : prouver qu'une sauvegarde est utilisable.
- **[Diagnostiquer](#droits-du-jeton-et-diagnostic)** : trouver les droits qui manquent au jeton.

## Les étapes {#etapes}

Ces étapes vont de l'état général de vos serveurs à une sauvegarde précise, puis au nettoyage d'un datastore.

1. Ouvrez **Sauvegardes** : une carte par serveur PBS, un anneau par datastore (son occupation).

   ![Une carte par serveur PBS](images/pbs-1.png)

2. Cliquez le nom du serveur : sa fiche s'ouvre, avec **Vérifier**, **Purger** et **Nettoyer** en haut.

   ![Fiche d'un serveur PBS](images/pbs-2.png)

3. Ouvrez l'onglet **Contenu**, choisissez le datastore, tapez un n° de VM, puis cliquez le groupe pour voir ses sauvegardes.

   ![Chercher un groupe](images/pbs-3.png)

4. Cliquez **⋯** sur une sauvegarde, puis **Protéger** : aucune purge ne l'efface.

   ![Protéger une sauvegarde](images/pbs-4.png)

5. Ouvrez l'onglet **Jobs** : cliquez **▶** pour lancer un job tout de suite.

   ![Les jobs du serveur](images/pbs-5.png)

6. Pour rendre de la place, cliquez **Nettoyer** et choisissez le datastore.

   ![Nettoyer un datastore](images/pbs-6.png)

## Bon à savoir {#bon-a-savoir}

- En production, chaque geste demande l'**armement** dans sa fenêtre et reste audité.
- Pour restaurer une VM qui existe encore, ouvrez l'onglet **Sauvegardes** de sa [fiche](fiche-vm.md#sauvegardes). Pour une VM supprimée, passez par le [contenu du datastore](#restaurer).
- Si la page reste à zéro alors que le serveur sauvegarde, le jeton manque de droits ([diagnostic](#droits-du-jeton-et-diagnostic)).

## Ajouter un serveur PBS {#ajouter-un-serveur-pbs}

Un serveur PBS se déclare une fois, avec un [jeton](premiers-pas.md#creer-le-jeton-sur-proxmox-backup-server-facultatif), dans *Administration › Datacenters et PBS › Serveurs PBS*. Vous choisissez s'il est en Production, donc à armer, ou en Test.

Les droits « Voir » et « Opérer les serveurs PBS » se donnent sur « tout », ou par un groupe d'objets qui contient le serveur ou un datastore ([Droits](droits.md)).

## Droits du jeton et diagnostic {#droits-du-jeton-et-diagnostic}

Consultez cette section quand un chiffre manque ou qu'un bouton est grisé. Sur PBS, une lecture interdite revient **vide**, sans erreur. {app} lit donc les **droits effectifs** du jeton et les compare à ses besoins :

| Pour | Privilège | Chemin | Indispensable |
|---|---|---|---|
| Datastores (occupation, contenu, jobs) | `Datastore.Audit` | `/datastore/<datastore>` | Oui |
| État du serveur | `Sys.Audit` | `/system/status` | Oui |
| Toutes les tâches | `Sys.Audit` | `/system/tasks` | Oui |
| Jobs de synchronisation | `Remote.Audit` | `/remote` | Non |
| Certificat du serveur (page Certificats) | `Sys.Audit` | `/system/certificates` | Non |
| Garbage collection | `Datastore.Modify` | `/datastore/<datastore>` | Non (action) |
| Vérification | `Datastore.Verify` | `/datastore/<datastore>` | Non (action) |
| Redémarrer, éteindre le serveur | `Sys.PowerManagement` | `/system/status` | Non (action, rôle `Admin`) |

- Un jeton n'a que les droits que son utilisateur a **aussi**. Accordez donc chaque rôle aux deux.
- Ce qui manque s'affiche au test de connexion, sur la page du serveur et dans la [Santé](sante.md#proxmox-backup-server). La page du serveur donne les commandes à copier pour votre jeton, puis **Revérifier les droits**.

```sh
proxmox-backup-manager acl update / Audit --auth-id wilco@pbs
proxmox-backup-manager acl update / Audit --auth-id 'wilco@pbs!wilco'
proxmox-backup-manager acl update /remote RemoteAudit --auth-id wilco@pbs
proxmox-backup-manager acl update /remote RemoteAudit --auth-id 'wilco@pbs!wilco'
proxmox-backup-manager user permissions 'wilco@pbs!wilco' --path /
```

## Vue d'ensemble {#vue-densemble}

La première page répond à deux questions : reste-t-il de la place, et quelque chose a-t-il échoué ?

![Serveurs PBS](images/pbs.png)

- L'**occupation** passe à l'orange à 70 % et au rouge à 90 %. **Jours avant plein** donne la saturation estimée la plus proche.
- Chaque **anneau** est un datastore. Un clic ouvre son contenu. Un datastore illisible affiche « ? », jamais 0 %.
- La **RAM** est celle que PBS compte, sans le cache disque. Dans un conteneur, c'est celle du conteneur, souvent basse.
- **Sauvegardes programmées →** ouvre le [Planificateur de sauvegardes](outils.md#planificateur-de-sauvegardes), qui règle ce qui remplit ces serveurs.

## Fiche d'un serveur {#fiche-dun-serveur}

La fiche rassemble l'état d'un serveur, ses actions et ses réglages, comme la fiche d'un nœud.

![Fiche d'un PBS](images/pbs-detail.png)

### Les actions {#actions-du-serveur}

- **Vérifier** contrôle les sauvegardes jamais vérifiées.
- **Purger** lance les purges planifiées, l'une après l'autre. La fenêtre simule d'abord le résultat : les sauvegardes retirées et la place récupérée au prochain nettoyage.
  - Pendant une purge, supprimer ou purger un groupe attend son tour, et supprimer une sauvegarde est refusé.
- **Nettoyer** (GC) rend vraiment la place. C'est long et cela sollicite beaucoup les disques.
- **Mettre à jour** installe les paquets du serveur par la clé SSH (apt full-upgrade).
- **Redémarrer** et **Éteindre** arrêtent proprement le serveur.
- **Shell** et **Retirer le bandeau d'abonnement** ([outil](outils.md)) complètent la barre. Sur un écran étroit, le second est dans **⋯**.
- **Actions de masse ▾** agit sur des groupes à cocher, sur les sauvegardes jamais vérifiées, ou sur les orphelines.

Un bouton est grisé quand le jeton n'a pas le privilège voulu. Redémarrer et Éteindre demandent `Sys.PowerManagement` sur `/system/status` (rôle `Admin` sur ce seul chemin) :

```sh
proxmox-backup-manager acl update /system/status Admin --auth-id wilco@pbs
proxmox-backup-manager acl update /system/status Admin --auth-id 'wilco@pbs!wilco'
```

Arrêter une tâche lancée ailleurs demande `Sys.Modify` sur `/system/tasks` (rôle `Admin`, **jamais sur `/`**) :

```sh
proxmox-backup-manager acl update /system/tasks Admin --auth-id wilco@pbs
proxmox-backup-manager acl update /system/tasks Admin --auth-id 'wilco@pbs!wilco'
```

### Les onglets {#onglets}

| Onglet | Contenu |
|---|---|
| Résumé | CPU, RAM et datastores ; caractéristiques ; qui y sauvegarde ; plus gros groupes ; jobs ; courbes des dernières 24 h ; occupation sur 30 jours. « Plein dans environ N jours » suit la croissance moyenne sur la période. Il est absent si l'occupation est stable ou baisse, et orange sous le seuil réglable. |
| Contenu | Les datastores en pastilles, puis le [contenu](#contenu-dun-datastore) de celui choisi. |
| Jobs | Les [jobs](#jobs-du-pbs) (synchro, purge, vérification, nettoyage) et les remotes. Un job désactivé dans PBS porte « désactivé », et « Purger » ne le lance pas. |
| Datastores | Les [datastores](#datastores-et-disques) (chemin, occupation, namespaces) et les disques du serveur. |
| Mises à jour | Paquets en attente. |
| Tâches | Filtres, journal (**Copier**) ; une tâche en cours s'interrompt (« Opérer les serveurs PBS », armement). |

### Droits, comptes et clé SSH {#comptes-et-cle}

- La pastille **jeton OK** ouvre le diagnostic des droits du jeton.
- **Disponibilité 30 j** est verte quand l'objectif est tenu, et mène au rapport [Disponibilité](rapports.md#disponibilite).
- **Identités PBS**, en bas du résumé, gère les comptes PBS des personnes et leurs **Droits PBS**. Il faut être Admin infra ([Identités PBS](architecture.md#identites-pbs)).
- **Clé SSH de maintenance**, en bas du résumé, donne l'état de la clé sur ce serveur, avec **Vérifier**, **Essayer** et **Oublier**. Elle demande les mêmes droits que la page [Intégrations](integrations.md#cle-ssh-de-maintenance).
- **Script SSH** ouvre la fenêtre du script de cette clé, pour qui opère les PBS.

## Jobs du PBS {#jobs-du-pbs}

L'onglet **Jobs** règle ce que le serveur fait seul : copier, purger, vérifier. Il est ouvert à qui opère les PBS, et chaque geste demande l'armement du serveur.

Chaque ligne montre la planification, ce que fait le job et son dernier passage. Vous pouvez le lancer tout de suite, le modifier ou le supprimer. Les sauvegardes déjà faites restent.

### Créer un job {#creer-un-job}

**Nouveau job** propose trois types :

- **Synchro** copie un datastore distant, lu par un remote, vers un datastore local.
- **Purge** garde les N dernières sauvegardes, et une par jour, par semaine ou par mois. L'aperçu montre ce que le prochain passage retirerait. Les sauvegardes protégées sont gardées.
- **Vérification** relit les données et saute celles vérifiées depuis moins de N jours.

Les **Réglages avancés** ajoutent les namespaces, la limite de débit, une note et, pour une purge, la garde par heure et par an.

Attention à **Retirer ce qui a disparu à la source**, décochée d'office : si le remote se vide, les sauvegardes locales sont supprimées aussi. La fenêtre chiffre ce que vous pouvez perdre et demande le nom du job.

### Synchroniser deux PBS {#synchroniser-deux-pbs}

**Synchroniser avec un autre PBS** relie deux serveurs déjà déclarés dans {app}, dans une seule fenêtre. Il faut gérer les datacenters.

1. Choisissez l'autre serveur et le sens : **vers** l'autre (ce PBS est la source) ou **depuis** l'autre (ce PBS reçoit).
2. Choisissez le datastore et le namespace de chaque côté, puis le nom du job et sa planification.

- {app} crée sur la source le compte `wilco-sync@pbs` et un jeton, qui ne peut que lire ce datastore (rôle `DatastoreReader`). Il crée ensuite le remote et le job sur la cible.
- Le secret du jeton n'est ni affiché, ni journalisé, ni gardé.
- Les deux PBS doivent être armés. Le jeton de {app} doit avoir `Permissions.Modify` sur la source et `Remote.Modify` sur la cible.

### Passages et remotes {#passages-et-remotes}

- **Passages**, l'horloge d'un job de synchro, liste ses derniers passages, avec le volume copié et la raison d'un échec. Un échec remonte aussi dans la **Santé**.
- **Ajouter un remote** demande un nom, un serveur, un utilisateur ou un jeton, et un secret qui ne revient jamais. **Lire** relève l'empreinte du certificat : comparez-la avec l'écran du PBS distant. Il faut gérer les datacenters.
- **Retirer** un remote est refusé tant qu'un job de synchro s'en sert.

Le jeton de {app} doit avoir `Datastore.Modify` sur le datastore pour les jobs, `Remote.Read` sur le remote pour une synchro, et `Remote.Modify` sur `/remote` pour les remotes.

## Datastores et disques {#datastores-et-disques}

L'onglet **Datastores** sert à ranger les sauvegardes et à ajouter de la place. Il montre aussi les disques du serveur : taille, modèle, usage et état SMART.

- **Nouveau namespace** demande où le placer dans l'arbre, puis son nom. Un namespace par client garde ses sauvegardes à part.
- **Nouveau datastore**, pour qui gère les datacenters, propose deux emplacements :
  - un **dossier existant** sur un disque déjà monté, jamais un dossier du système ;
  - un **disque libre**, formaté pour l'occasion (ext4 conseillé, ou xfs) et monté sous `/mnt/datastore/<nom>`.
- Le nettoyage planifié est posé juste après la création. Une fois par jour (daily) est conseillé.

**Formater est sans retour.** La fenêtre montre le modèle, la taille, le n° de série et le contenu du disque, puis demande son nom. {app} relit les disques avant d'agir, et refuse un disque monté, partitionné, ou que PBS ne dit pas libre.

Le jeton doit avoir `Datastore.Allocate` sur `/datastore` pour créer, `Sys.Modify` sur `/system/disks` pour formater et `Sys.Audit` sur `/system/disks` pour lire les disques.

## Contenu d'un datastore {#contenu-dun-datastore}

C'est ici que vous retrouvez les sauvegardes d'une VM, pour les protéger, les supprimer ou les restaurer. La liste montre les groupes (`vm/150011`, `ct/103049`) de **tous les namespaces**, avec une recherche et des [filtres](navigation.md#listes-deroulantes-et-filtres).

### Lire la liste {#lire-la-liste}

- **VM / CT** dit à quelle machine appartient le groupe. Le rapprochement se fait par le namespace, sinon « par VMID ».
  - **collision** : des VM de plusieurs datacenters ont le même VMID dans un namespace. Utilisez un namespace par cluster.
  - **orpheline** : la VM a disparu. Un template n'est jamais orphelin, et porte la pastille « template ».
  - **non vérifiable** : le datacenter est illisible, donc le groupe n'est pas compté orphelin.
- **Dernière sauvegarde** passe à l'orange après 26 h et au rouge après 72 h.
- Un clic sur le groupe déplie ses **snapshots**, avec la date, la taille, la vérification, la protection et les notes.

### Supprimer et purger {#supprimer-et-purger}

- Un groupe qui garde des sauvegardes protégées ne peut pas être supprimé. **Déprotéger** s'ouvre dans la même fenêtre, puis cliquez de nouveau **Supprimer**.
- Si votre droit vient seulement d'un datacenter, et qu'un autre datacenter écrit aussi dans ce namespace, vous ne supprimez, purgez et déprotégez que les sauvegardes prouvées être celles de vos VM (même uuid).
- La suppression d'un groupe est refusée si son contenu a changé depuis l'affichage. Rouvrez la fenêtre pour voir ce qu'il contient.
- **Purger** ne traite que les groupes couverts par un job de purge actif. Les autres sont écartés, avec la raison au survol.
- La fenêtre de purge peut déplier la liste de ce qui sera retiré, avec une recherche et un export CSV.

### Restaurer une VM {#restaurer}

**Restaurer**, sur chaque snapshot, propose deux destinations :

- **vers une nouvelle VM**, même si l'originale a été supprimée. Il faut la fonction « Création et suppression de VM ». L'ancien n° est proposé s'il est libre, sinon le prochain ;
- **à sa place**, si la VM existe encore. Il faut la fonction « Sauvegardes ». La VM est d'abord arrêtée, et ce qu'elle a écrit depuis la sauvegarde est **perdu**.

Sur un groupe orphelin dont le n° est libre, **Récupérer la VM** ouvre directement la restauration de la dernière sauvegarde.

Une nouvelle VM est une **copie de restauration** :

- Elle garde le nom et les adresses MAC d'origine. Cochez **Régénérer les adresses MAC** pour en avoir de neuves.
- Elle ne démarre pas avec le nœud, porte le tag `restauration` à la place de ses tags, et n'est dans aucun pool. Elle ne compte donc dans aucun client.
- Tant que l'originale existe, **Carte réseau débranchée** est cochée d'office pour éviter un conflit d'IP. Sans cette case, la copie ne peut pas démarrer après la restauration. Pour la remettre sur le réseau, ouvrez sa fiche, Ressources › Réseau, puis **Rebrancher**.

Quelques points sur l'emplacement et le déroulement :

- La restauration passe par un datacenter qui écrit dans ce datastore.
- L'hôte d'origine est choisi d'office, et le nœud conseillé est marqué. **Stockages d'origine** est grisé sur un nœud qui ne les a pas : le stockage le plus libre est alors proposé.
- Plusieurs restaurations sur le même stockage d'un nœud passent **une à la fois**. Les suivantes attendent, avec leur rang.
- Le débit, le temps restant et l'avancée de chaque disque se lisent dans les [Tâches](taches-audit.md#page-dune-operation).
- Si la restauration échoue, la nouvelle VM restée à moitié est supprimée. Une VM qui existait avant n'est jamais touchée.

### Sauvegarde en clair sur un stockage à clé {#sauvegarde-en-clair}

Proxmox refuse de restaurer une sauvegarde non chiffrée par un stockage PBS qui a une clé. La fenêtre le dit avant, et rien n'est arrêté.

- **Restaurer par un stockage temporaire sans clé** contourne ce refus, vers une nouvelle VM seulement. {app} ajoute le stockage `wilco-tmp-<n°>` sur ce nœud, restaure par lui, puis le retire, même en échec. Si {app} redémarre au milieu, il le retire ensuite hors production ; en production, [Santé](sante.md) le montre avec **Retirer**.
- Le jeton PBS de {app} doit pouvoir lire le datastore. Sinon, le choix est grisé : ajoutez vous-même dans Proxmox un second stockage PBS sans clé vers ce datastore, restaurez depuis lui, puis retirez-le.

### Tester une restauration {#tester-la-restauration}

**Tester la restauration** prouve qu'une sauvegarde est utilisable, sans toucher à la VM d'origine. Il faut la création des VM et l'armement.

- La dernière sauvegarde est restaurée dans une VM temporaire `wilco-test-restau-…`, cartes réseau débranchées, puis démarrée.
- Le test réussit si la VM tourne et que son agent QEMU répond dans le délai réglé (`pbs.test-restauration.delai`).
- La VM temporaire est ensuite supprimée, même en échec. Si {app} redémarre pendant le test, elle est supprimée au début du test suivant sur ce datacenter.
- Le dernier résultat s'affiche sur le groupe.

## Propriétaire incohérent {#proprietaire-incoherent}

Cette section vous aide quand les sauvegardes d'une VM échouent avec `backup owner check failed`. PBS n'accepte une sauvegarde que du **propriétaire** du groupe. Un groupe créé par `root@pam` refuse donc celles d'un stockage qui écrit avec `bkp@pbs`.

{app} le signale sur le groupe et dans la [Santé](sante.md#proxmox-backup-server). Vérifiez d'abord qu'il ne s'agit pas d'une collision de VMID. Cliquez ensuite **⋯** sur le groupe, puis **Changer le propriétaire**, ou lancez la commande donnée :

```sh
proxmox-backup-client change-owner ct/103049 'bkp@pbs' --ns pve-cobalt --repository 'root@pam@192.0.2.40:backups'
```

Vous pouvez aussi le faire dans PBS : *Datastore › Contenu › clic droit › Changer le propriétaire*.

Le changement est refusé, et la commande n'est pas donnée, quand le groupe peut appartenir à un autre datacenter : même VMID dans le même espace, datacenter illisible, ou groupe tenu par son compte. La rétention effacerait alors les sauvegardes de l'autre VM. Donnez d'abord un namespace à chaque datacenter.

## Sauvegardes d'une VM vues du PBS {#sauvegardes-dune-vm-vues-du-pbs}

L'onglet **Sauvegardes** de la [fiche VM](fiche-vm.md#sauvegardes) montre le groupe de la VM sur chaque PBS, avec son namespace, sa dernière sauvegarde et son propriétaire.

Vous pouvez supprimer une VM avec ses sauvegardes. C'est refusé si un autre datacenter écrit dans le même datastore et le même namespace, ou si un datacenter illisible y écrivait d'après sa dernière lecture.

## Paramètres {#parametres}

Les seuils, les délais, le nombre de tâches lues et la taille des listes se règlent dans *Paramètres › Sauvegardes et PBS* ([détail](parametres.md#sauvegardes-et-pbs)).
