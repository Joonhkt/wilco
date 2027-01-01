# Datacenters et nœuds {#datacenters-et-nuds}

Le menu **Datacenters** montre d'un coup d'œil si vos clusters Proxmox vont bien. Il ouvre aussi la fiche de chaque datacenter et de chaque nœud, d'où partent la maintenance, l'ajout d'un nœud, le réseau, les stockages et les sauvegardes.

![Datacenters et nœuds](images/page-datacenters.png)

## En résumé {#en-resume}

- **[Vue d'ensemble](#page-datacenters)** : repérer le nœud ou le datacenter qui a un problème.
- **[Fiche d'un datacenter](#fiche-dun-datacenter)** : suivre un cluster, lancer ses sauvegardes et couper ses notifications.
- **[Opérations du cluster](#operations-du-cluster)** : redémarrer tous les nœuds ou tout arrêter avant une coupure électrique.
- **[Réglages du cluster](#onglets)** : gérer le SDN, les stockages, la HA, la réplication, le pare-feu et les options.
- **[Fiche d'un nœud](#fiche-dun-noeud)** : lire sa charge, ouvrir son shell, régler son réseau et son matériel.
- **[Ajouter un nœud](#ajouter-un-noeud) ou le [retirer](#retirer-un-noeud-du-cluster)** : agrandir ou réduire le cluster pas à pas.
- **[Sauvegarder](#sauvegarde-de-lhote) et [réinstaller](#reinstaller-un-noeud) un nœud** : garder sa configuration et repartir après une panne.

## Voir un datacenter, puis un nœud {#etapes}

Ces étapes vous mènent de la vue d'ensemble à la fiche d'un nœud. C'est le chemin à suivre quand quelque chose passe à l'orange ou au rouge.

1. Ouvrez **Datacenters** : une carte par datacenter, avec ses anneaux CPU, RAM, stockage et VM, une brique par nœud et le socle Ceph.

   ![Carte d'un datacenter](images/datacenters-1.png)

2. Lisez une brique : état du nœud (rond vert, triangle orange, carré rouge), charge CPU et RAM, VM en marche sur le total.

   ![Brique d'un nœud](images/datacenters-2.png)

3. Cliquez le nom du datacenter : sa fiche, avec ses boutons (**Maintenance du cluster**, **Sauvegarder**, **Mettre sous HA**) et ses onglets.

   ![Fiche d'un datacenter](images/datacenters-3.png)

4. Ouvrez l'onglet **Nœuds** : un bloc par nœud, et **Ajouter un nœud**.

   ![Onglet Nœuds](images/datacenters-4.png)

5. Cliquez **Ajouter un nœud** (ou la même tuile dans Outils, qui demande d'abord le datacenter). La fenêtre a cinq étapes : **Accès**, **Vérifications**, **Réseau**, **Cluster** et **Matériel**. Rien ne change avant **Corriger** ou **Appliquer**.

   ![Ajouter un nœud](images/datacenters-5.png)

6. Cliquez le nom d'un nœud : sa fiche, avec **Maintenance**, **Mettre à jour les paquets**, **Évacuer** et ses onglets.

   ![Fiche d'un nœud](images/datacenters-6.png)

## Bon à savoir {#bon-a-savoir}

- Tout est en **lecture**, sauf les actions sur les VM, la [maintenance d'un nœud](#maintenance-dun-noeud) et l'administration du cluster, qui demande le droit de maintenance des nœuds.
- Un datacenter s'ajoute et se modifie dans *Administration › Datacenters et PBS* ([Premiers pas](premiers-pas.md)).

## Page Datacenters {#page-datacenters}

Cette page réunit tous vos datacenters. Vous verrez ici comment lire une carte, ce que veulent dire les icônes des briques et quand les chiffres se mettent à jour.

- L'en-tête compte les nœuds en ligne, les VM en marche et les points critiques de la [Santé](sante.md). **Désarmer tout** apparaît quand un datacenter est armé : il les désarme tous d'un clic, sans confirmation.
- Chaque carte montre le [numéro](numeros.md) du datacenter, sa Santé, sa protection, son armement (cadenas), le quorum, la version et la HA. Son nom ouvre la [fiche](#fiche-dun-datacenter).
- L'anneau de stockage compte Ceph et les disques des nœuds, sans les NAS. Il passe au jaune à 70 % et au rouge à 90 %.
- Le pied de la carte donne l'**URL active** et le lien **Proxmox**. Il est orange si une URL de secours sert.
- Un datacenter injoignable affiche son erreur sans gêner les autres.

### Couleur d'un datacenter {#couleur-dun-datacenter}

Chaque datacenter a sa couleur, reprise sur ses onglets dans les autres pages. Pour la changer, cliquez sa pastille dans le [planificateur de sauvegardes](outils.md#planificateur-de-sauvegardes) et choisissez parmi 8 couleurs. Il faut la fonction « Datacenters et serveurs PBS ».

### Briques des nœuds {#briques-des-noeuds}

| Sur la brique | Sens |
|---|---|
| Rond vert, triangle orange, carré rouge | En ligne ; à regarder ; hors ligne. |
| Étoile | Maître de la HA. |
| Bouclier | Agent HA à regarder. |
| Flèches en cercle, orange | Redémarrage requis. |
| Horloge bleue | Nouveau noyau en attente. |
| Flèche vers le bas, nombre | Paquets en attente. |
| Flèche entrante, nombre | VM évacuées, à récupérer. |
| Roue dentée animée | Maintenance en cours. |
| Barres CPU et RAM | Charge. |
| « Illisible » | Le jeton n'a pas `Sys.Audit` sur ce nœud : Proxmox ne donne ni CPU ni RAM. Ce n'est pas 0 %. Le bandeau orange propose « Vérifier les droits ». |
| « 16 / 18 » | VM en marche / VM du nœud. |

### Socle Ceph {#socle-ceph}

Le socle montre l'état de Ceph (`HEALTH_OK`, `WARN`, `ERR`), sa capacité brute avec un repère à 80 %, ses OSD, ses PG et ses flags. Les seuils sont ceux de la [Santé](sante.md#ceph). Un clic ouvre la [page Ceph](ceph.md).

### Rafraîchissement {#rafraichissement}

La page se relit à la fin de chaque tâche et toutes les **30 s**. Les versions et les mises à jour sont gardées 2 minutes. Les alertes viennent du dernier rapport de la Santé.

## Fiche d'un datacenter {#fiche-dun-datacenter}

La fiche (`/datacenters/<datacenter>`) est le point de départ de tout ce qui touche un cluster entier. Cette section suit l'ordre de l'écran : l'en-tête et ses menus, le résumé, puis chaque onglet. Les VM sont dans l'[inventaire](inventaire.md), que l'en-tête ouvre déjà filtré.

![Fiche datacenter](images/datacenter.png)

### En-tête {#en-tete}

- La pastille d'état donne le pire point du datacenter : rouge s'il est critique, orange sinon, verte si tout va bien. Un clic ouvre la Santé.
- Le **N°** est donné à l'ajout et n'est jamais réutilisé. Il entre dans le [numéro des opérations](numeros.md).
- **Vérifier les droits** montre ce que le jeton permet, pour les personnes qui gèrent les datacenters ([détail](premiers-pas.md#verifier-les-droits)).
- **Sauvegarder** et **Mettre sous HA** ouvrent l'inventaire, prêt pour ce geste. Leur flèche **▾** propose de relancer les échecs de la nuit, de sauvegarder les VM sans sauvegarde ou de sortir des VM de la HA.
- **Actions de masse ▾** démarre ou éteint toutes les VM. Une VM occupée démarre à la fin de sa tâche, une VM en migration est laissée de côté.
- **Administration ▾** regroupe la maintenance, le rééquilibrage de la RAM, les mises à jour, l'évacuation, le [script SSH](#script-de-la-cle-ssh) et les [opérations du cluster](#operations-du-cluster). Il demande le droit de maintenance des nœuds.
- Le menu **⋯** ouvre Proxmox, les adresses d'accès, **Outils**, **Options du datacenter** et l'équivalent CLI.

### Couper les notifications {#couper-les-notifications}

Avant une intervention sur un switch ou un onduleur, ouvrez le menu **⋯** et coupez les notifications du datacenter pour 1 h, 4 h ou jusqu'à 8 h.

- Les mails, Teams et les webhooks sont coupés. La Santé et les alertes à l'écran restent.
- **Laisser passer les critiques** est coché d'office. Un nœud hors ligne, un quorum perdu, une HA en erreur ou un stockage plein ou injoignable sont alors envoyés quand même.
- **Rétablir**, dans le bandeau, met fin à la coupure. À la fin, un événement toujours en cours est envoyé normalement.
- La durée maximale se règle dans les [Paramètres](parametres.md).

### Opérations du cluster {#operations-du-cluster}

Ces gestes touchent tous les nœuds. Ils sont en bas du menu **Administration ▾**.

- **Redémarrer** traite tous les nœuds l'un après l'autre. Chacun est vidé, redémarré et attendu, puis ses VM reviennent. C'est l'[assistant de maintenance](outils.md#maintenance-dun-noeud), réglé sur **Tout le cluster**.
- **Renouveler les certificats** renouvelle ceux qui expirent dans moins de 30 jours (`maintenance.certificats.jours`), un nœud après l'autre. Proxmox renouvelle les certificats ACME. Les certificats auto-signés passent par la [clé SSH](integrations.md#cle-ssh-de-maintenance).

**Arrêt complet** prépare une coupure électrique :

1. Les VM s'arrêtent dans l'ordre inverse du démarrage de Proxmox, HA et VM en pause comprises. Un arrêt forcé est signalé. Une VM dont la configuration était illisible au lancement reste en marche, et le job le dit.
2. Ceph passe en maintenance : rien ne bouge ni ne s'écrit pendant la coupure.
3. Les nœuds s'éteignent l'un après l'autre. Celui par lequel {app} joint Proxmox s'éteint en dernier.

Si une VM tourne encore après l'étape 1, {app} la nomme et demande avant d'aller plus loin : **Éteindre quand même** ou **Arrêter là**. Sans réponse, les nœuds s'éteignent au bout du délai affiché.

Pour repartir, rallumez les nœuds, puis cliquez **Arrêt complet** › **Remettre en route**. {app} attend le quorum, termine la maintenance Ceph et relance les VM dans l'ordre de démarrage.

- Si l'arrêt n'est pas allé au bout, vous pouvez choisir **Reprendre l'arrêt**, **Remettre en route** ou **Oublier l'arrêt**. Ce dernier retire les flags Ceph que l'arrêt avait posés.
- Une VM qui n'a pas pu redémarrer (nœud encore éteint, démarrage refusé) reste gardée et nommée à la fin. Relancez **Remettre en route** quand son nœud est revenu, ou choisissez **Oublier l'arrêt**. Si une autre VM porte maintenant son numéro, même sous le même nom, elle n'est ni arrêtée ni démarrée.
- Avec Proxmox 9.1 ou plus, l'arrêt désarme aussi la HA avant d'éteindre les nœuds, seulement si tous sont en ligne. Sinon, il le dit et attend les agents HA. **Remettre en route** et **Oublier l'arrêt** la réarment.

### Script de la clé SSH {#script-de-la-cle-ssh}

Ce script, posé sur chaque nœud, exécute les gestes de la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance). Une pastille orange signale un script en retard sur la fiche du nœud, dans l'onglet *Nœuds*, dans la [Santé](sante.md#hotes) et dans le menu **Administration ▾**.

- Un script en retard bloque seulement des lectures, comme les logiciels et les failles des VM. Une commande qui écrit met d'abord le script à jour elle-même.
- Le dépannage d'un OSD ou d'un moniteur [Ceph](ceph.md#osd-arrete) demande un script à jour. Sinon, il s'arrête sur « clé SSH pas prête ».

La même fenêtre s'ouvre partout :

1. Choisissez les fonctions. **Mettre à jour le script** pose le nouveau et le contrôle sur place. **Retirer le bandeau d'abonnement** est refait après chaque mise à jour lancée par {app}.
2. Cochez les nœuds. Un nœud qui n'a rien à recevoir, qui est hors ligne ou dont le script est à recoller à la main est grisé.
3. Armez chaque datacenter ou PBS coché, puis lancez. Il y a une opération par datacenter, un nœud après l'autre.

Si la clé ne joint aucun nœud du datacenter, la fenêtre donne la commande d'installation à coller. Depuis la Santé, la liste couvre tous les datacenters et les PBS joints.

### Résumé {#vue-densemble-dun-datacenter}

- Les **tuiles** sont en direct. Un clic sur une courbe ouvre le [détail en direct](navigation.md#en-direct), et la flèche **↗** ouvre la page de statistiques du datacenter, de 1 h à 1 an, avec une courbe par nœud. Un compte limité n'y voit que ses nœuds.
- Sur les tuiles **CPU** et **RAM**, les pointillés marquent le maximum de la période.
- **Ceph utilisé** compte les données sans leurs copies. L'espace brut et les disques locaux sont indiqués dessous. Sans Ceph, la tuile montre le stockage, hors NAS.
- **VLAN** compte les VLAN et les VNets SDN, et ouvre le [rapport Réseau](reseau.md).
- **Disponibilité 30 j** est verte à l'objectif, orange dessous et rouge sous le seuil. Elle ouvre le [rapport](rapports.md#disponibilite).
- **Disques · IOPS** montre les lectures et les écritures des disques des nœuds, lues par la clé SSH. Le détail donne les IOPS, le débit et l'attente par pool ZFS ou volume.
- **Tâches** montre les dernières tâches et, sous **À venir**, les prochaines sauvegardes et maintenances. Leur nombre se règle dans les [Paramètres](parametres.md).
- **VM les plus chargées** donne les 5 premières en CPU et en RAM. Si le datacenter ne répond plus, ce sont les maxima de la période.

### Cluster {#plan-du-cluster}

- Une carte par nœud montre son état, ses étiquettes, ses stockages locaux et trois anneaux : **CPU**, **RAM** et **IO delay**. Ce dernier mesure l'attente des disques et il est plein à 10 %.
- L'étiquette « promise 112 % » signale un nœud dont les VM ont reçu plus de RAM qu'il n'en a. La bordure est alors orange. Elle est rouge pour un nœud hors ligne.
- Les nombres de VM et de LXC ouvrent l'inventaire, limité à ce type.

### Onglets {#onglets}

| Onglet | Contenu |
|---|---|
| Résumé | [Tuiles, caractéristiques, cluster](#vue-densemble-dun-datacenter). |
| Nœuds | Une carte par nœud, [**Ajouter un nœud**](#ajouter-un-noeud), les [liens corosync](#liens-corosync) et le [tableau des nœuds](#tableau-des-hotes). **Prochain nœud à traiter** met en avant le nœud à redémarrer qui porte le moins de VM, sans casser le quorum. |
| Ceph | La [page Ceph](ceph.md), si Ceph est installé. |
| SDN | Zones, VNets et sous-réseaux ([détail](#sdn)). |
| Stockage | Stockages, avec leur type, leur contenu, leur utilisation et leur état ([détail](#stockages)). |
| Pools | Pools de ressources, par exemple un par client ou par projet. Une VM ajoutée à un pool sort de l'ancien. Seul ce que vous changez est enregistré : une VM arrivée dans le pool pendant que la fenêtre était ouverte y reste. Un pool qui a des membres ne se supprime pas. |
| Mappings | Mappings **PCI** et **USB**. **Nouveau mapping** demande un matériel par nœud. Il est grisé tant que le jeton n'a pas `Mapping.Modify`. |
| HA | Gestionnaire, groupes, règles et ressources ([détail](#ha)). |
| Réplication | Jobs de réplication ZFS ([détail](#replication)). |
| Pare-feu | Politiques, règles, listes d'adresses, alias et groupes de sécurité ([détail](#pare-feu)). |
| Options | [Options du cluster](#options-du-cluster) (datacenter.cfg) en sept cartes. |
| Sauvegardes | Sauvegardes programmées, VM non couvertes et dernière sauvegarde de chaque VM ([détail](#sauvegardes)). |
| Tâches | Tâches récentes (50). |

L'adresse suit l'onglet, par exemple `?tab=nodes`, `sdn` ou `backups` : vous pouvez partager le lien. `&state=error` ne montre que les échecs, et `&job=…` met une sauvegarde programmée en vue.

### SDN {#sdn}

**Nouveau VNet** ouvre une fenêtre en trois étapes :

1. Choisissez une zone, ou **Nouvelle zone** (VLAN, Simple ou VXLAN) sur un pont présent sur tous les nœuds. Le réseau des nœuds n'est jamais modifié.
2. Donnez le nom du VNet, de 8 caractères au plus. Le nom proposé suit celui des VNets existants. **Aussi sur** crée le même VLAN dans d'autres datacenters.
3. Donnez le sous-réseau et sa passerelle, qui sont obligatoires. Une plage DHCP n'est possible que dans une zone Simple, la seule où Proxmox la sert.

- Un changement est enregistré, mais n'agit qu'après **Appliquer**. Avant cela, **Annuler les changements** remet la configuration en place (Proxmox 8.4 ou plus, armement demandé).
- Le menu **⋯** d'un VNet propose **Adresses** : les adresses réservées, celles des VM et les passerelles. Vous pouvez y réserver une adresse, et libérer seulement celles réservées à la main. Un IPAM externe (NetBox, phpIPAM) se gère dans son outil.
- Il propose aussi **Pare-feu**, pour les règles de transfert (Proxmox 8.3 ou plus).
- Une zone se limite à certains **Nœuds** : si aucun n'est coché, elle existe sur tous. Elle peut utiliser un serveur DNS déclaré dans Proxmox, et la **zone DNS** est alors obligatoire.
- **Appliquer** et **Nouveau VNet** rechargent le réseau de tous les nœuds. Ils sont refusés, avec le nom du nœud, tant qu'un nœud a des changements réseau en attente ou attend « Garder », et pendant un alignement des noms ou une maintenance.
- Un VNet où des VM ou des conteneurs sont branchés ne se supprime pas : la liste s'affiche, branchez-les d'abord ailleurs.
- **Appliquer** recompte ces VM : il est refusé, avec leur nom, si l'une d'elles perdrait son VNet (supprimé, ou absent de son nœud), ou si ses cartes sont illisibles.
- **Nouveau VNet** est refusé tant que d'autres changements SDN attendent : ils partiraient avec lui. **Annuler les changements** est refusé si la liste n'est plus celle affichée.
- Dans une zone Simple ou EVPN, un sous-réseau qui chevauche un réseau des nœuds est refusé : les nœuds portent la passerelle de ces zones et perdraient leur route.
- Sans `SDN.Audit`, le jeton ne lit pas le SDN. Sans `SDN.Allocate`, il ne peut rien y créer. L'onglet dit quel droit manque.

### Stockages {#stockages}

**Ajouter un stockage** demande d'abord le type, puis quelques champs. L'accès est ensuite vérifié sur chaque nœud. Si un nœud échoue, la fenêtre le dit et le stockage reste déclaré.

- **CephFS** et **RBD** se choisissent parmi ceux du Ceph du datacenter, adresses et clé comprises.
- **LVM**, **LVM-thin** et **ZFS** se choisissent parmi ce qui existe sur les nœuds cochés. {app} ne crée pas de volume et ne formate pas de disque.
- **SMB** : laissez l'identifiant vide pour un accès invité. Le mot de passe est transmis à Proxmox, jamais gardé par {app}.
- **Répertoire** : {app} crée le dossier là où il manque, sous `/mnt`, `/media`, `/srv`, `/data`, `/backup` ou `/var/lib/vz`. Un dossier existant est gardé et rien n'est formaté.
- **iSCSI** : décochez **Utiliser les LUN directement** pour en faire la base d'un LVM.

Un clic droit sur une ligne propose les autres gestes :

- **Modifier** change le contenu, les nœuds, l'activation et la rétention. Pour changer le serveur ou le partage, retirez le stockage puis ajoutez-le de nouveau.
- **Retirer de Proxmox** n'enlève que la déclaration : les données restent. C'est refusé tant qu'une VM y a un disque ou une ISO.
- Désactiver un stockage, ou lui enlever un contenu ou un nœud, est refusé si des VM en dépendent. La liste des VM est donnée.
- Si des sauvegardes programmées visent ce stockage, un avertissement les nomme : elles échoueront à chaque passage.
- **Purger selon la règle de rétention** montre d'abord ce qui sera supprimé, puis demande le nom du stockage. Les sauvegardes protégées et la dernière de chaque VM restent. La purge est refusée sans règle, sans rien à supprimer, ou si une VM perdait toutes ses sauvegardes. Elle l'est aussi quand un autre datacenter écrit sur ce stockage, ou peut y écrire sans être lisible.

#### PBS chiffré {#pbs-chiffre}

En ajoutant un PBS, vous pouvez chiffrer ses sauvegardes : **Générer une clé** ou **Envoyer une clé**. Le défaut est **Aucun**. Une clé maître est possible sous **Réglages avancés**.

**Une clé générée n'est montrée qu'une fois.** Téléchargez-la ou copiez-la avant de cocher « J'ai enregistré cette clé ». Les sauvegardes chiffrées portent ensuite un cadenas violet.

Si la réponse s'est perdue (connexion coupée), {app} garde la clé 30 minutes, pour vous seul (`stockage.ajout.cle`). Relancez le même ajout pour la recevoir ; elle est ensuite effacée.

### HA {#ha}

- L'onglet montre le maître, la politique d'arrêt, les règles et les ressources avec leur état.
- Une règle peut donner des **Nœuds préférés**, **Garder ensemble** des VM ou les **Séparer** (Proxmox 9, avec au moins deux VM sous HA).
- Une règle impossible est refusée avant l'enregistrement : trop de VM à séparer pour les nœuds en ligne, ou règle contraire. Le type d'une règle ne se change pas.

### Réplication {#replication}

- Chaque job montre sa cible, son calendrier, ses passages et son état, avec la raison d'un échec.
- Vous pouvez le lancer, lire son journal, le couper, ou changer son calendrier, son débit et son commentaire. La cible ne se change pas.
- **Supprimer** demande le numéro du job. La copie sur la cible s'efface au passage suivant.
- Un job se crée avec **Réplication**, sur la [fiche d'une VM](fiche-vm.md), ou depuis la Santé.

### Pare-feu {#pare-feu}

**Ce qui est refusé.** {app} refuse, avant l'envoi, un changement qui couperait un accès nécessaire, et nomme cet accès :

- son propre accès aux nœuds : interface (8006) et SSH (22). Cliquez d'abord **Ajouter les règles d'accès**, avec l'adresse de {app} donnée dans les [Paramètres](parametres.md) ;
- les échanges entre nœuds : API (8006), SSH (22), corosync (UDP 5405-5412) et Ceph (3300, 6789, 6800-7300) ;
- la migration non chiffrée (60000-60050), si elle est choisie, et les serveurs PBS (8007) en sortie.

**Retour automatique.** Avant chaque changement, chaque nœud visé garde son ancien pare-feu. {app} vérifie ensuite qu'il joint encore chaque nœud :

- S'il les joint, le changement est gardé, sans clic de votre part.
- S'il n'en joint plus un, l'ancien pare-feu revient aussitôt. Sans nouvelles de {app}, le nœud le remet seul après 60 s (`parefeu.retour.secondes`).
- Ce retour passe par la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance). Si un nœud ne l'a pas, les changements sont grisés avec la raison.

**Règles et groupes.**

- Cliquez une règle pour l'ouvrir. Les adresses et les listes sont contrôlées, et une règle déjà en place est refusée.
- Une macro se choisit dans la liste de Proxmox, sans protocole ni ports.
- Un alias, une liste ou un groupe de sécurité encore utilisé par une règle ne se supprime pas.
- Un groupe de sécurité est en lecture seule tant que le pare-feu d'un nœud ne peut pas être lu.
- Si une politique d'entrée bloque Ceph entre les nœuds, **Ajouter la règle Ceph** prépare la règle.

### Sauvegardes {#sauvegardes}

- Une sauvegarde programmée prend **Toutes** les VM sauf celles que vous excluez, des VM **Choisies**, ou **Un pool**. Une VM supprimée depuis reste listée « introuvable ».
- Sans choix de votre part, le mode et la compression sont ceux de `vzdump.conf` sur le nœud.
- Si la sauvegarde a changé depuis l'ouverture de la fenêtre, l'enregistrement est refusé : rouvrez-la.
- **Plus d'options** règle la rétention, le débit maximal, la notification et le rattrapage d'un passage manqué.
- Si Proxmox envoie déjà un mail pour ce job, **Ne plus envoyer le mail de Proxmox** évite de le recevoir en double.
- **Sans sauvegarde depuis plus de 24 h** liste les VM en retard et propose **Sauvegarder maintenant**.
- **VM non couvertes** liste les VM qu'aucune sauvegarde active ne prend. Cochez-les pour les ajouter à une sauvegarde existante.
- **Journal des sauvegardes** montre qui a changé quoi. **Ouvrir le planificateur** ouvre le [planificateur](outils.md#planificateur-de-sauvegardes).

### Seuils de RAM {#seuils-de-ram}

Dans la fenêtre **Modifier** du datacenter, dépliez les seuils de RAM pour garder ceux des Paramètres ou donner ceux du datacenter.

- La [Santé](sante.md) avertit au premier seuil et passe en critique au second.
- Une migration ou un rééquilibrage ne place jamais une VM au-delà de l'avertissement.
- Une maintenance peut monter jusqu'à 95 % (`maintenance.ram.plafond`) et elle le dit. Elle ne dépasse jamais le seuil critique.

### Options du cluster {#options-du-cluster}

Ces options de Proxmox (datacenter.cfg) valent pour tous les nœuds. Une valeur changée porte la pastille **Différent du défaut**, avec le défaut dessous.

| Carte | Réglages |
|---|---|
| Migration | Sécurisée (SSH, défaut) ou non sécurisée (en clair) ; réseau présent sur tous les nœuds en ligne ; réseau de la réplication (défaut : celui des migrations), même contrôle. |
| Débits | Mo/s par défaut, migration, déplacement de disque, restauration, clone (vide : sans limite ; 1 à 10 240). |
| HA | Arrêt d'un hôte (conditionnelle, migrer, basculer, geler) ; placement des VM HA (nombre de VM, CPU et RAM réservés, charge réelle en Proxmox 9.1+) ; rééquilibrage en continu (9.1+, ses réglages fins gardés) ; rééquilibrage au démarrage ; isolation (fencing), replié. |
| Numéros de VM | Premier (100 à 999 999 999) et dernier numéro proposés (exclu, défaut 1 000 000). |
| Étiquettes | Forme, casse, ordre, étiquettes déclarées, qui peut en créer ; couleurs gardées telles quelles. |
| Console et clavier | Visionneuse (automatique, HTML5, xterm.js, SPICE, Applet) et clavier. |
| Divers | Expéditeur des mails, préfixe MAC (premier octet pair), tâches en parallèle, notes du cluster, proxy HTTP de Proxmox (`http://hôte:port`, sans mot de passe). |

- **Modifier** montre la valeur actuelle à côté du défaut. Seules les options changées sont écrites.
- **Remettre le défaut** retire l'option de Proxmox.
- Sans le droit (DevOps, IT, Proxmox), l'onglet est en lecture seule.
- WebAuthn, U2F, la langue et le texte de consentement se règlent dans Proxmox.

### Tableau des nœuds {#tableau-des-hotes}

- Le tableau de l'onglet *Nœuds* se trie et s'exporte en CSV. **Colonnes** choisit [ce qu'il montre](taches-audit.md#page-taches), et votre choix reste dans ce navigateur.
- La colonne **Script** est orange pour un script en retard. Au survol, elle dit ce qu'il bloque.
- Dessous, la carte **Clé SSH de maintenance** dit si la clé est installée. Dépliez-la pour l'installer, la vérifier, l'essayer ou l'oublier sur les nœuds de ce datacenter. Il faut les mêmes droits que pour les Intégrations.

### Liens corosync {#liens-corosync}

Cette carte de l'onglet *Nœuds* montre le quorum, les liens du cluster et l'adresse de chaque nœud sur chaque lien. **Ajouter un lien** ouvre la [Santé](sante.md), sur le point « Un seul lien corosync ».

- **Modifier** (crayon, liens 1 à 7) change les adresses et la priorité. Le lien de plus basse priorité sert en dernier. Il faut taper le nom du cluster et armer.
- {app} teste d'abord les nouvelles adresses, puis change **un nœud à la fois** par la clé SSH. Si le quorum baisse, tous les nœuds déjà changés reviennent en arrière. Vous pouvez fermer la fenêtre : la tâche continue.
- **Retirer** (corbeille) est refusé pour le lien 0 et pour le dernier lien qui joint tous les nœuds.
- Rien n'est possible pendant une autre opération du cluster, avec un nœud éteint ou sans quorum complet.
- Le temps laissé au quorum se règle avec `maintenance.corosync.verification`. Si le quorum est perdu malgré tout, {app} n'écrit plus rien et donne la copie à reposer (`/root/wilco-corosync.conf.*`).

### Vue partielle {#vue-partielle}

Si vos droits couvrent seulement un pool ou des VM, la fiche se limite aux onglets *Résumé* et *Tâches*, réduits à vos VM.

## Fiche d'un nœud {#fiche-dun-noeud}

La fiche d'un nœud (`/datacenters/<datacenter>/nodes/<nœud>`) sert à le surveiller et à intervenir dessus. Vous trouverez ici comment lire son plan, régler son réseau et son matériel, le sauvegarder, l'ajouter au cluster ou l'en retirer.

### En-tête {#en-tete-1}

- **Maintenance**, **Mettre à jour les paquets** et **Évacuer** ouvrent l'[assistant](outils.md#maintenance-dun-noeud). **Rééquilibrer la RAM** n'apparaît que si la RAM des nœuds est déséquilibrée.
- **Actions de masse ▾** démarre, migre, redémarre ou arrête les VM que vous cochez, ou toutes celles du nœud.
- **Console** ouvre la [console matérielle](#console-materielle) si l'IPMI est enregistré. Sinon, le nœud porte la pastille **Sans IPMI**, et un bouton de l'onglet Nœuds ne garde que ces nœuds.
- Après une maintenance, un bandeau propose de **Ramener** les VM évacuées. **Ignorer** les laisse où elles sont.
- **Ceph ▾** regroupe les gestes Ceph du nœud. Il demande la « Maintenance des nœuds » sur le datacenter entier.
- Le menu **⋯** renouvelle le certificat de ce nœud. Il permet aussi de le redémarrer ou de l'éteindre, après l'avoir vidé, et de le [retirer du cluster](#retirer-un-noeud-du-cluster).

### Shell {#shell}

**Shell** ouvre un terminal root du nœud dans {app}. Il demande l'armement et le droit « Maintenance des nœuds ». L'ouverture et la fermeture sont tracées. Tant que l'[empreinte SSH](integrations.md) du nœud n'est pas cochée, il passe par Proxmox.

- **Enregistrer** garde le texte de la session dans un fichier .log. Un pager comme `less` n'y laisse que l'écran affiché : ajoutez `--no-pager`, par exemple `journalctl --no-pager -u pveproxy`.
- Le shell est refusé si le jeton n'est pas dans le realm pam. Si Proxmox affiche seulement « login: », connectez-vous à la main.

### Console matérielle {#console-materielle}

La console web de l'[IPMI](#materiel-de-lhote) (iDRAC, iLO) joint le nœud quand Proxmox ne répond plus. Elle s'ouvre dans un nouvel onglet, depuis l'en-tête, la fenêtre **IPMI** ou le bandeau « Nœud hors ligne ». Une [maintenance](outils.md#maintenance-dun-noeud) qui attend le retour du nœud la propose aussi.

### Plan du nœud {#plan-du-nud}

- Sous **Maintenant**, la barre et le chiffre du CPU et de la RAM sont la **moyenne des 5 dernières minutes**. Le pointillé marque le maximum sur 24 h, et la petite courbe les 2 dernières minutes. Ces durées se règlent dans les [Paramètres](parametres.md).
- Les E/S du disque système sont la somme de celles des VM du nœud. L'**attente E/S** a sa propre tuile.
- **Disques · IOPS** a besoin d'iostat. S'il manque, la tuile le dit : la mise à jour du [script de maintenance](#script-de-la-cle-ssh) l'installe.
- **VM les plus chargées** classe les VM selon leur maximum sur 24 h. Cliquez une courbe pour voir celles qui consomment le plus maintenant.
- **Charge** va de 1 h à 30 jours. Le seuil de la [Santé](sante.md) est en tirets.
- L'onglet **Historique** liste les maintenances, les évacuations et les retours de VM. Un clic sur la date ouvre l'opération.

### Vues détaillées {#vues-detaillees}

| Vue | Contenu |
|---|---|
| VM et CT | État, CPU, RAM, uptime, HA, tags ; démarrer, arrêter, redémarrer. |
| Stockages | Type, contenu et occupation ; dessous, les [disques](#disques), ZFS, LVM-thin et **Ceph sur ce nœud**. |
| Réseau | Ponts, ponts SDN (avec leur VLAN), bonds, VLAN, cartes, adresses et MTU ([Réseau du nœud](#reseau-du-noeud)). |
| Matériel | Barrettes de mémoire par emplacement, IOMMU, périphériques **PCI** et **USB**. **Créer un mapping** sur une ligne libre est grisé tant que le jeton n'a pas `Mapping.Modify`. |
| Pare-feu | État, options, règles du nœud et dernières lignes du journal. Les règles du nœud passent avant celles du datacenter, qui garde les politiques. La règle qui garde l'accès de {app} (8006, 22) est « protégée » : ni supprimée, ni coupée. |
| Services | Services de Proxmox d'abord ; commandes de diagnostic. |
| Mises à jour | Redémarrage requis, nouveau noyau, paquets (installé → disponible). |
| Certificats | Expiration, empreinte, **abonnement** (clé jamais affichée). |
| Failles | Failles des paquets du nœud, comme l'onglet Logiciels d'une VM, et leur [mise à jour](rapports.md#failles-hote) (pour qui voit tout le datacenter). |
| Tâches | Tâches récentes (50). |

### Réseau du nœud {#reseau-du-noeud}

Dans l'onglet **Réseau**, **Créer** ajoute un pont, un bond ou un VLAN. Le crayon et la corbeille agissent sur une ligne. En LACP, le commutateur doit être réglé aussi.

1. Faites vos changements. Ils restent en attente, et **Annuler les changements** les efface.
2. Cliquez **Appliquer**. Le bandeau compte les secondes.
3. Cliquez **Garder** si tout va bien, ou **Revenir maintenant**.

- Sans **Garder** dans les 90 s (`noeuds.reseau.retour`), le nœud remet seul l'ancienne configuration, même si {app} ne le joint plus. **Garder** est refusé si {app} ne joint plus le nœud, ou si le nœud a perdu son cluster ou le quorum.
- Si le réseau ne se recharge pas, l'ancienne configuration revient aussitôt. Si la réponse du nœud se perd, le retour automatique reste en place et l'heure est indiquée.
- **Garder** et **Revenir maintenant** attendent la fin du rechargement du réseau. **Garder** est refusé tant que le changement attend encore sur le nœud.
- **Appliquer** et **Annuler les changements** sont refusés si les changements en attente ne sont plus ceux affichés, ou pendant une opération SDN.
- Si les adresses du cluster ou les cartes d'une VM sont illisibles, la modification ou le retrait est refusé, avec ce qui manque.
- L'interface de gestion, ses ports, les cartes de son bond et l'interface de son VLAN ne se retirent jamais. Les modifier demande de confirmer que vous avez accès à la console du nœud. L'adresse de gestion ne peut pas être vidée.
- Un changement impossible est refusé avec la raison : port déjà pris, interface encore utilisée, pont où des VM sont branchées ou deuxième passerelle, par exemple.
- **Appliquer** est grisé sans clé de maintenance, avec un script trop ancien, ou si un autre nœud du datacenter attend « Garder ». Il l'est aussi tant que des VM sous HA sont actives sur le nœud, car Proxmox le redémarrerait avant le retour automatique : cliquez **Évacuer**, puis attendez environ 10 minutes. **Aligner les noms** et la correction du MTU suivent la même règle.
- Un changement laissé en attente serait appliqué par Proxmox au démarrage du nœud, sans retour automatique. {app} refuse donc de redémarrer ou d'éteindre ce nœud (maintenance, firmwares, arrêt complet, retrait du cluster, **Arrêter** par l'IPMI) tant qu'il n'est pas appliqué ou annulé, ou si le réseau du nœud est illisible.

### Disques {#disques}

- Dans **Détail des disques**, la colonne **Chiffrement** dit *SED activé*, *SED possible (Opal)*, *dm-crypt (Ceph)*, *aucun* ou *inconnu*. La raison d'un *inconnu* s'affiche au survol. Cette lecture passe par la clé SSH et elle est gardée 60 min.
- **SMART** donne le verdict du disque et ses attributs à surveiller. Aucun test n'est lancé.

### Ce qui est signalé {#ce-qui-est-signale}

| Point | Seuil |
|---|---|
| Nœud hors ligne | rouge |
| Redémarrage requis | orange |
| Disque : SMART en échec | rouge |
| Disque : durée de vie restante | 20 % (10 % : rouge) |
| Disque marqué `osd.N` absent de Ceph | orange (« OSD orphelin ») |
| Pool ZFS | DEGRADED : orange ; FAULTED, UNAVAIL : rouge |
| LVM-thin : métadonnées | 75 % (90 % : rouge) |
| Service | en échec : rouge ; arrêté mais activé : rouge (Proxmox) ou orange |
| Certificat | moins de 30 jours : orange ; 7 jours ou expiré : rouge |
| Stockage | 85 % : jaune ; 95 % : rouge |

Ces seuils sont ceux de la [Santé](sante.md). Une partie illisible affiche sa raison. Le jeton n'a besoin que de `Sys.Audit`.

### Sauvegarde du nœud {#sauvegarde-de-lhote}

- **Ce qui est gardé** : la configuration du cluster (`/var/lib/pve-cluster`), le réseau, les clés SSH, `/etc`, `/root` et les tâches cron. Rien des VM.
- **Où** : dans le PBS par défaut du datacenter, groupe `host/dc<n° du datacenter>-<nœud>`, par exemple `host/dc3-pve1`.
- **Quand** : chaque nuit à 03:10, avec 14 copies gardées ([Paramètres](parametres.md)). **Sauvegarder maintenant** ne demande pas d'armement.
- **Damier** : le vert est une copie, le rouge une nuit manquée, le gris une nuit d'avant la première copie.
- **Restaurer** pose la copie choisie **à côté**, dans `/root/restauration-jj-mm-hhmm`, jamais par-dessus l'existant. La fenêtre donne la commande `diff` pour comparer. L'armement est demandé.
- **Il faut** que la clé SSH ait été essayée sur le nœud ([Intégrations](integrations.md)), que son script soit à jour et que le jeton du PBS ait `Datastore.Backup`.
- Les copies à l'ancien nom (`host/<nom du datacenter>-<nœud>`) restent restaurables, mais ne sont plus purgées. Effacez-les dans le PBS quand elles ne servent plus.

### Ajouter un nœud {#ajouter-un-noeud}

Le nouveau nœud est lu et réglé par la [clé SSH](integrations.md#cle-ssh-de-maintenance) avant d'entrer dans le cluster. Il est comparé au **nœud modèle**, le premier nœud en ligne. Chaque changement demande l'armement en production et il est tracé.

| Étape | Ce qu'elle fait |
|---|---|
| Accès | Donnez le nom et l'adresse du nœud, celle du second lien Corosync si le cluster en a deux, et l'IPMI si vous voulez. **Vérifier** contrôle la clé SSH, le nom, la version, le nœud vide, le quorum et le réseau Corosync. Si la clé manque, la commande à coller est donnée. Comparez l'**empreinte SSH** du nœud et cochez-la pour continuer. |
| Vérifications | Les [points de santé du nœud](sante.md#hotes) sont comptés. **Corriger** montre ce qui change, puis le fait. **Tout corriger** les enchaîne après une liste, sauf les paquets, confirmés à part. Renommer les cartes redémarre le nœud. |
| Réseau | Le réseau du nœud modèle est recopié : bond, VLAN et MTU. L'adresse et la passerelle du nœud ne changent pas, son adresse IPv6 fixe non plus ; une interface à modifier dont l'IPv6 est automatique est refusée. Après **Appliquer**, le nœud revient seul à l'ancienne configuration au bout de **2 min** (`hotes.nouveau.reseau.retour`), sauf si vous cliquez **Garder**. **Passer le réseau** saute l'étape. |
| Cluster | **Rejoindre** demande le mot de passe root d'un membre, jamais gardé. Viennent ensuite les réglages [après l'entrée](#apres-l-entree). |
| Matériel | IPMI (iDRAC, iLO, Redfish) et firmwares : [Matériel de l'hôte](#materiel-de-lhote). |

- L'adresse d'un nœud d'un autre datacenter ou d'un PBS est refusée.
- Une étape quittée sans rien appliquer garde une pastille « passée », jamais la coche verte.
- Pour mesurer le débit vers le nœud modèle, {app} installe iperf3 s'il manque sur les deux nœuds.

#### Après l'entrée dans le cluster {#apres-l-entree}

- Vous pouvez créer les OSD Ceph sur les disques NVMe et SSD libres, et reprendre du modèle le site Ceph, les stockages PBS et le pare-feu.
- Vous pouvez aussi régler le NTP, les comptes Linux des utilisateurs `@pam`, l'exporteur Prometheus et le governor CPU.
- **2FA root** montre son QR code **une seule fois**. Le code de votre téléphone le confirme. C'est réservé à l'Admin infra.
- **Test HA** migre une VM en marche vers le nœud, puis la ramène.
- Chaque geste fait a son **Annuler**, dans l'ordre inverse. Celui du pare-feu est refusé si les règles copiées ont changé depuis sur le nœud.
- Si l'ajout s'arrête après l'entrée dans le cluster, **Reprendre**, sur la page de l'opération, continue sans refaire `pvecm add`.

### Configurer l'hôte {#configurer-lhote}

Cette carte montre en sept lignes ce qui est réglé sur l'hôte, avec une action par ligne.

| Ligne | Action |
|---|---|
| Clé SSH | **Ajouter** ou **Régler** : [Intégrations](integrations.md#cle-ssh-de-maintenance) (créer la clé, l'essayer) |
| Script de la clé SSH | **Mettre à jour le script** ou **Régler** : fenêtre [Script de la clé SSH](#script-de-la-cle-ssh), sur ce nœud seul |
| IPMI | **Ajouter** ou **Régler** : fenêtre **IPMI** ([dessous](#materiel-de-lhote)) |
| Firmwares | **Mettre à jour** : même fenêtre ; « après la carte » tant qu'elle n'est pas lue ; non lus en IPMI |
| Dépôts | **Régler** : dépôts actifs alignés sur ceux des autres nœuds |
| NTP | **Régler** : NTP actif, serveurs et fuseau du nœud modèle ; « illisible » sans la clé SSH |
| DNS | **Régler** : serveurs et domaine de recherche des autres nœuds |

- **À faire** : rien n'est réglé. Un dépôt enterprise sans abonnement reste dans cet état.
- **À vérifier** : c'est réglé, mais à corriger. Par exemple, la carte ne répond pas, la clé n'a jamais été essayée ou le script est à recoller.
- **En retard** : le script ou les firmwares sont anciens.
- **Configuré** : il n'y a rien à faire.

Pour les dépôts, le NTP et le DNS, **Régler** montre ce qui change et demande l'armement avant d'agir par la clé SSH.

### Matériel de l'hôte {#materiel-de-lhote}

La fenêtre **IPMI** montre l'hôte vu par sa carte de gestion, hors de Proxmox. Il faut le droit « Maintenance des nœuds ».

#### Enregistrer la carte {#enregistrer-ipmi}

- Choisissez iDRAC, iLO, Redfish ou IPMI, puis donnez l'adresse, le compte et le mot de passe. En IPMI, le port UDP est 623 par défaut. Le mot de passe est chiffré et jamais réaffiché : il faut le retaper pour changer le type, l'adresse ou le compte.
- **Tester** lit la carte sans rien enregistrer ni changer. Après un échec, vous pouvez enregistrer quand même : la ligne reste « À vérifier ».
- À la première lecture, {app} retient l'empreinte du certificat de la carte. Si le certificat change, le mot de passe n'est plus envoyé et la Santé le signale. Un Admin infra peut cliquer **Accepter le nouveau certificat**, avec armement. Changer l'adresse efface l'empreinte.
- Sur un vieux serveur sans Redfish, l'IPMI ne donne que l'alimentation. Les firmwares se mettent à jour avec l'outil du constructeur.

#### Mettre à jour les firmwares {#firmwares}

- La fenêtre compare les versions installées aux dernières du **catalogue des firmwares** des [Paramètres](parametres.md). Elle couvre le BIOS, la carte, le RAID, les disques et le réseau.
- **Mettre à jour** agit sur un nœud vide, un firmware à la fois. Le nœud redémarre ensuite si un firmware le demande.
- **Vider puis mettre à jour** sert quand des VM tournent. C'est une [maintenance du nœud](#maintenance-dun-noeud) complète, retour des VM compris. Elle est refusée si une autre maintenance est en cours sur le cluster.
- Tout demande l'armement. La mise à jour est refusée si le redémarrage faisait perdre le quorum ou si Ceph ne supporterait pas l'arrêt, et pendant une autre opération du cluster (maintenance, arrêt complet, retrait d'un nœud, autres firmwares).

#### Démarrer, arrêter, redémarrer de force {#alimentation}

- **Démarrer** allume un nœud éteint.
- **Arrêter** l'éteint proprement. Le nœud doit être vide, le cluster garder son quorum et Ceph accepter l'arrêt. C'est refusé si le quorum ne peut pas être vérifié, si {app} installe encore des paquets sur le nœud, et pendant une autre opération du cluster. Un nœud qui s'éteint compte déjà comme éteint, même si Proxmox le voit encore en ligne.
- **Redémarrer de force** coupe et relance un hôte figé : allumé selon sa carte, mais hors ligne pour Proxmox. Il faut taper son nom. C'est refusé s'il répond encore à Proxmox, s'il manque à la liste des nœuds, si des VM y tournent encore, ou pendant sa maintenance ou sa mise à jour de firmwares.
- Ces trois gestes demandent l'armement et sont tracés, refus compris.

#### Lire le matériel {#lire-le-materiel}

- **Journal de la carte** montre ses 10 derniers événements. Leur nombre se règle dans les [Paramètres](parametres.md).
- Le rapport « Charge et optimisation » et l'outil MCP `list_nodes` donnent le processeur, la mémoire et les disques. Le type et la vitesse de la RAM viennent de la carte en Redfish : sans elle, ils restent « — », et un SSD reste « SATA ou SAS ».

### Réinstaller un nœud {#reinstaller-un-noeud}

1. Réinstallez Proxmox VE avec le **même nom** et la **même adresse**.
2. Dans Intégrations, cliquez **Oublier** pour l'empreinte du nœud, recollez la commande d'installation de la clé, puis cliquez **Essayer**.
3. Sur la fiche du nœud, cliquez **Restaurer** : prenez la dernière copie, avec le **réseau** et les **clés SSH**. Elle est posée à côté.
4. Comparez avec `diff`, remettez à la main `/etc/network/interfaces`, puis rejoignez le cluster avec **Ajouter un nœud**.

### Maintenance d'un nœud {#maintenance-dun-noeud}

La maintenance se lance depuis la fiche du nœud, le tableau des nœuds, le plan du cluster, un clic droit ou *Outils › Maintenance d'un nœud*. Pendant ce temps, une roue dentée mène à l'opération. Tout est décrit dans l'[assistant](outils.md#maintenance-dun-noeud).

#### Disques locaux et snapshots {#disques-locaux-et-snapshots}

Quand un nœud est évacué :

- **Une VM sur un disque local part quand même.** Son disque est recopié sur le stockage partagé le plus libre de la cible, sinon sur un autre de ses stockages. L'aperçu le dit. Seul un périphérique du nœud (PCI, USB) la retient.
- **Une VM qui a un snapshot sur un disque local reste**, car Proxmox refuse ce départ. La pastille **Snapshots bloquants** de l'assistant permet de **les garder**, et leurs VM restent, ou de **les supprimer** juste avant les migrations, pour les VM en marche.
- Si vous choisissez de les supprimer, l'aperçu les nomme et la liste est relue au lancement. Une VM dont le snapshot est encore là ne part pas.
- Pour une seule VM, **Migrer**, sur la [fiche VM](fiche-vm.md#migrer-ajouter-un-disque-cloner), propose aussi de supprimer le snapshot.

### Retirer un nœud du cluster {#retirer-un-noeud-du-cluster}

**⋯ › Retirer du cluster** ouvre [Retirer un nœud du cluster](outils.md#retirer-un-noeud), avec le nœud déjà choisi. Il faut le droit de **maintenance des nœuds**.

- **C'est définitif** : pour revenir, le nœud doit être réinstallé. Pour une absence de quelques heures, utilisez **Maintenance**.
- {app} fait tout, que le nœud soit en ligne ou mort : HA, VM, Ceph, stockages, arrêt et `pvecm delnode`.
- C'est refusé si le quorum serait perdu ou illisible, avec le nœud seulement arrêté comme une fois retiré, si Ceph serait trop petit sans ses OSD, si une sauvegarde programmée est limitée à ce nœud, ou si une autre opération est en cours sur le datacenter.
- Si le nœud est mort et qu'une VM a une copie répliquée sur un autre nœud, le retrait attend : {app} dit où est la copie et les commandes à taper, sans rien effacer. Vérifiez d'abord que le nœud mort est éteint et ne redémarrera pas : sinon la VM tournerait deux fois.
- Pendant le retrait, toute migration de VM est refusée.

## Liens et équivalent CLI {#liens-et-equivalent-cli}

Pour vérifier un chiffre à la source, passez par l'interface Proxmox ou par la ligne de commande. Cette section dit aussi quels gestes du datacenter peuvent se programmer.

- Les liens Proxmox ouvrent l'**URL active**.
- **Équivalent CLI** donne les commandes d'un nœud : `pvesh get /nodes/<nœud>/status`, `pveversion -v`, `pvecm status`, `zpool status -x`, `ha-manager status`, `apt list --upgradable`, `pvenode cert info`, `pvesubscription get`…
- Dans Outils › Planificateur d'actions, vous pouvez programmer sur un datacenter : tester la connexion, vérifier les droits du jeton, nettoyer les jobs de sauvegarde, activer ou couper un job, envoyer le rapport, scanner les failles et détecter les services.
