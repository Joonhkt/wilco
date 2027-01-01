# Fiche VM et console

La fiche réunit tout ce qui concerne une VM ou un conteneur : son état, ses ressources, ses sauvegardes, ses logiciels et sa console. C'est d'ici que vous l'éteignez, la modifiez, la mettez à jour, la déplacez ou la restaurez. Chaque geste a sa section, dans l'ordre où vous en aurez le plus souvent besoin.

![Fiche VM et console](images/page-fiche-vm.png)

## En résumé {#en-resume}

- **[Alimentation](#alimentation)** : démarrer, éteindre ou redémarrer la VM.
- **[Snapshots](#snapshots) et [sauvegardes](#sauvegardes)** : garder un état de la VM, puis y revenir ou la restaurer.
- **[Ressources](#ressources)** : changer le processeur, la mémoire, les disques et le réseau.
- **[Migrer et cloner](#migrer-ajouter-un-disque-cloner), [déménager](#demenager)** : changer de nœud ou de datacenter, ou copier la VM.
- **[Logiciels](#logiciels) et [mises à jour](#mettre-a-jour-les-paquets)** : voir les failles et installer les correctifs.
- **[Console](#console-vnc-integree) et [commandes](#lancer-une-commande)** : agir dans la VM depuis votre navigateur.
- **[Déblocage](#vm-verrouillee) et [suppression](#supprimer)** : libérer une VM verrouillée, ou l'effacer sans se tromper de machine.

## Ouvrir la fiche et lire l'en-tête {#en-tete}

L'en-tête reste visible dans tous les onglets. Il vous dit de quelle machine il s'agit, dans quel état elle est, et ce que vous pouvez lui faire.

1. Ouvrez **Inventaire**, puis cliquez le nom de la VM.

2. Lisez l'en-tête : le nom (son **crayon** le renomme), l'**état**, le numéro, le datacenter, le [nœud](datacenters.md#fiche-dun-noeud), le système et les tags. Une VM de client porte aussi **Client : … ›**.

   ![L'en-tête de la fiche](images/fiche-vm-1.png)

3. Utilisez les boutons : **Démarrer** (**Reprendre** pour une VM en pause), **Éteindre**, **Redémarrer**, **Sauvegarder**, **Snapshot** et **Migrer**. Le survol d'un bouton grisé dit pourquoi il l'est.

4. Ouvrez le menu **…** pour les autres actions : **Cloner**, **Déménager**, **Lancer une commande**, **Protéger**, **Supprimer** et d'autres encore.

## Bon à savoir {#bon-a-savoir}

- Les actions possibles dépendent de vos **fonctions sur cette VM** ([Droits](droits.md)).
- En production, il faut d'abord armer : **Lecture seule** ouvre la saisie du code, et **Armé** désarme d'un clic. Sur un datacenter de **test**, **Démarrer** et **Démarrage auto** partent en un clic.
- Chaque action s'ouvre dans une seule fenêtre. Elle montre en bas le datacenter visé, l'armement et, pour une suppression, le nom à retaper.
- Le crayon de la ligne des infos change les **tags** et le **pool**. Si le nouveau pool change le client de la VM, la fenêtre le dit.
- **+ Ajouter une note** écrit dans la description Proxmox de la VM.
- **Programmer une action**, dans le menu **…**, ouvre le [planificateur d'actions](outils.md#planificateur-dactions) déjà rempli avec cette VM.
- Une VM partie de son nœud pendant une maintenance porte la pastille **Évacuée de pve2 le 30/10**. **Ramener** la renvoie sur son nœud d'origine.

## Éteindre, démarrer, redémarrer {#alimentation}

Vous pouvez demander un arrêt propre au système de la VM, ou couper de force s'il ne répond plus.

1. Cliquez **Éteindre** (la flèche ▾ propose **Forcer l'arrêt**) ou **Redémarrer** (▾ **Réinitialiser**).

2. Réglez le **Délai d'arrêt**, de 10 secondes à 1 heure. La valeur proposée vient des [Paramètres](parametres.md). Si besoin, cochez **Couper de force si l'OS ne s'éteint pas dans le délai**.

   ![Éteindre une VM](images/fiche-vm-4.png)

3. Armez le datacenter, puis cliquez le bouton d'action.

- Pendant un arrêt, un démarrage ou un redémarrage, même lancé dans Proxmox, seul **Forcer l'arrêt** reste possible. L'opération en cours s'affiche à côté de l'état.
- Une VM **en veille prolongée** ne peut pas être modifiée. **Démarrer** la reprend.

## Prendre un snapshot {#snapshots}

Un snapshot garde l'état de la VM à un instant donné, pour y revenir après un essai ou une mise à jour. Il ne remplace pas une [sauvegarde](#sauvegardes).

1. Cliquez **Snapshot** dans l'en-tête, ou ouvrez l'onglet **Snapshots**.

2. Tapez le **Nom** et une **Description**, cochez **Inclure la RAM** au besoin et choisissez **Supprimer après** (Jamais d'office). Cliquez **Créer**.

   ![L'onglet Snapshots](images/fiche-vm-5.png)

3. Pour revenir en arrière, cliquez **Revenir au snapshot**. {app} propose de prendre d'abord un snapshot de l'état actuel (« avant-retour-JJMM-HHMM »). Gardez la case cochée : si le retour était une erreur, vous pourrez l'annuler.

- La flèche ▾ du bouton **Snapshot** permet de supprimer le dernier snapshot, d'y revenir, ou d'y revenir puis de le supprimer. Il faut retaper le nom de la VM.
- La colonne **Par** nomme la personne qui a pris le snapshot dans {app}. Elle affiche « — » s'il a été pris ailleurs.
- Un modèle ne prend pas de snapshot.

## Lire le résumé {#resume}

L'onglet **Résumé** montre comment la VM se porte : son activité, ses adresses, son espace réel et ses options principales. C'est aussi là que se règlent l'agent QEMU, cloud-init et la haute disponibilité.

1. Ouvrez l'onglet **Résumé**. Les tuiles du haut suivent l'activité en direct, et un clic ouvre le [détail](navigation.md#en-direct) par interface et par disque. Rien n'est enregistré.

   ![Onglets et tuiles](images/fiche-vm-2.png)

2. Plus bas, lisez les **Adresses IP** (**SSH** copie la commande de connexion), l'**Espace réel** de chaque volume, puis l'état de l'**Agent QEMU**, du **Démarrage auto**, de la **HA** et de la **Réplication**.

3. Dans **Activité**, choisissez une période de 1 heure à 1 an. **Page dédiée** ouvre une mesure en grand. **Toutes les tâches** ouvre la page Tâches sur cette VM.

Pour **CPU et RAM**, la barre et le grand chiffre donnent la moyenne des 5 dernières minutes. Ils passent à l'orange à 70 % et au rouge à 90 %. Le trait pointillé marque le maximum sur 24 heures.

### Agent QEMU et mot de passe {#agent-qemu}

- **Agent QEMU** s'active par un interrupteur. Sur une VM en marche, l'option ne prend effet qu'au redémarrage, et {app} vous propose de le faire tout de suite. « activé, ne répond pas » veut dire que l'agent est absent ou arrêté dans la VM.
- **Mot de passe** change celui d'un compte de la VM par l'agent, sans console. La VM doit être en marche et l'agent répondre. Le mot de passe n'est gardé nulle part. Avec PVE 9, le jeton doit avoir `VM.GuestAgent.Unrestricted`.
- **Dernières erreurs**, dans l'en-tête, montre les 50 dernières erreurs du journal de la VM, sans rien modifier. Les mots de passe et les jetons y sont masqués, et la lecture est auditée. Si SELinux la bloque, lancez `setsebool -P virt_qemu_ga_run_unconfined on` dans la VM.

### Cloud-init {#cloud-init}

- Le crayon change l'utilisateur, les clés SSH, le DNS et l'adresse de chaque carte. **Prendre une IP libre** propose la première libre du VNet, avec sa passerelle.
- Quand l'état est **en attente**, **Régénérer** applique vos changements. **Voir la configuration générée** montre le résultat.
- **User-data libre** accepte un `#cloud-config` de 64 Ko au plus. Il **remplace** le compte, le mot de passe et les clés réglés dans Proxmox. **Retirer** l'enlève.
- Ce fichier s'écrit dans `snippets/wilco-<n°>-user.yaml`, sur un stockage qui accepte déjà les snippets. Pour l'autoriser, cochez **Snippets** dans le Contenu du stockage, côté Proxmox.

### Démarrage auto, HA et réplication {#ha-et-demarrage}

- Le crayon de **Démarrage auto** règle l'ordre, la pause et le délai d'arrêt. Sous HA, cet ordre est ignoré.
- **HA** règle l'état, le groupe, le nombre de relances sur place, puis de déplacements vers un autre nœud (de 0 à 10, 1 d'office pour chacun).
- **Répliquer vers un autre nœud** crée une réplication pour cette VM. Les réplications se règlent ensuite dans l'onglet **Réplication** du [datacenter](datacenters.md).

## Changer les ressources {#ressources}

Le cadre **Ressources** sert à ajuster le processeur, la mémoire, les disques et le réseau d'une VM. Certains changements s'appliquent à chaud, d'autres attendent un redémarrage : la fenêtre vous le dit pour chaque champ.

1. Dans **Ressources**, cliquez le **crayon** de la tuile à modifier : **CPU et RAM**, **Disques** ou **Réseau**. Sa fenêtre réunit tout ce qui s'y change. Les boutons de la tuile (**Ajouter**, **Éjecter**, **Débrancher**…) ouvrent la même fenêtre, directement sur leur action.

   ![Les ressources](images/fiche-vm-3.png)

2. Changez la valeur, et lisez si elle vaut **à chaud** ou **au prochain redémarrage**. Les sockets et les cœurs d'une VM en marche attendent toujours le redémarrage.

3. Armez, puis validez.

- **Changements en attente** : l'en-tête de Ressources les compte en orange. Un clic les liste, et **Garder l'actuel** en annule un. Seul le **Redémarrer** de {app} les applique. Un redémarrage lancé dans la VM, ou **Réinitialiser**, ne le fait pas.
- **Type de CPU** (fenêtre **CPU et RAM**) : le nouveau type est pris au prochain arrêt suivi d'un démarrage. Sous Windows, seul « host » laisse la possibilité d'activer la VBS.
- **RAM dynamique** (même fenêtre) : cochez-la, et **Avancé** s'ouvre sur sa **mémoire minimale** et son **poids RAM**. La VM rend de la RAM quand l'hôte dépasse environ 80 %, sans descendre sous le minimum que vous fixez. **Récupérer maintenant** le fait tout de suite, et demande au jeton `VM.Monitor` (PVE 8) ou `Sys.Modify` (PVE 9). Windows a besoin des pilotes VirtIO.
- **Avancé** (même fenêtre) montre aussi la **limite de CPU** (en cœurs, 0 : sans limite) et le **poids CPU** (100 : normal). Ces réglages s'appliquent à chaud, aux VM comme aux conteneurs. Plié, il dit ce qui diffère des valeurs habituelles.
- **Poids RAM** : entre les VM d'un même hôte, celle qui a le plus grand poids garde le plus de RAM. 1000 est la valeur normale, et 0 empêche l'hôte de reprendre de la RAM tout seul.
- La RAM d'une VM ne peut pas descendre sous le minimum de sa RAM dynamique.
- Dans **Disques** et **Réseau**, chaque action se déplie sous la ligne du disque ou de la carte, dans la même fenêtre. Un disque ajouté devient une ligne de plus.
- Un disque s'agrandit dans la fenêtre **Disques** : tapez les Go à ajouter. Il ne se réduit pas.
- **Insérer un CD** (fenêtre **Disques**) monte une ISO. **Éjecter** la retire. Si le lecteur est occupé, vous pouvez remplacer le CD ou ajouter un 2e lecteur. **Démarrer dessus au prochain démarrage** place le lecteur en tête de l'ordre de démarrage.
- **Débrancher** (fenêtre **Réseau**) coupe une carte réseau sans la retirer, et **Rebrancher** la rétablit. {app} vous avertit si une machine en marche a la même IP.

## Migrer, ajouter un disque, cloner {#migrer-ajouter-un-disque-cloner}

Cette section couvre les changements plus profonds : déplacer la VM vers un autre nœud, en faire une copie, ou modifier son matériel.

### Migrer vers un autre nœud {#migrer}

1. Cliquez **Migrer**.

2. Choisissez le nœud cible dans le plan. Il montre la RAM après migration, réserve comprise, et les refus de Proxmox. Une VM sous HA migre par la HA.

   ![Migrer une VM](images/fiche-vm-7.png)

3. Cochez **Migrer les disques également** si besoin (**Un pour tous** ou **Un par disque**), armez, puis lancez.

- Si un stockage local de la VM n'existe pas sur la cible, vous devez choisir où ses disques arrivent.
- Une VM sous HA ne peut pas changer de stockage en migrant : Proxmox ignore ce choix. Les nœuds sans son stockage sont refusés, et {app} refuse avant de toucher aux snapshots. Retirez-la de la HA, migrez-la, puis remettez-la.
- **Migrer quand même (au-delà de 80 %)** dépasse la réserve de RAM, pour cette migration seulement.
- Une VM en CPU **host** devrait migrer à froid vers un processeur d'un autre modèle. La fenêtre signale ces cibles : elles restent possibles, mais déconseillées.
- Un snapshot sur un disque local bloque la migration avec disques. Pour un conteneur, seulement sur un stockage qui ne sait pas envoyer ses snapshots (LVM-thin par exemple). **Supprimer le snapshot, puis migrer** lève le blocage, si vous avez le droit de supprimer des snapshots.
- VM répliquée : la fenêtre dit, pour chaque cible, si la copie est déjà là et de quand elle date, si la réplication échoue, ou si elle va ailleurs. Allumée, une VM répliquée ne part que vers le nœud qui a sa copie, et ses snapshots la suivent. Éteinte, elle peut aller ailleurs, mais tout est recopié et la réplication peut s'arrêter ensuite.
- Un modèle migre arrêté. Proxmox refuse de migrer un modèle à disque local qui a des clones liés.

### Cloner {#cloner}

1. Ouvrez le menu **…**, puis cliquez **Cloner**.

2. Vérifiez le **Nom**, le **N°**, le **Nœud** et le **Stockage**. Préférez Ceph ou un stockage partagé à un NAS. Un clone **lié** part d'un modèle.

   ![Cloner une VM](images/fiche-vm-8.png)

3. Si la VM a une IP fixe par cloud-init, tapez l'**IP du clone**, différente de celle de la source. **Prendre .N** propose la première libre dans la plage des IP des VM ([réglable](parametres.md)). Armez, puis lancez.

**Démarrer après le clonage** est coché d'office quand le clone reçoit sa propre IP.

### Ajouter un disque {#ajouter-un-disque}

1. Dans **Ressources**, cliquez **Ajouter** sur la tuile **Disques**.

2. Tapez la **taille** et choisissez le **stockage**. **Avancé** règle le cache write back, discard et IO thread, comme pour une [nouvelle VM](inventaire.md#nouvelle-vm-ressources).

   ![Ajouter un disque](images/fiche-vm-13.png)

3. Armez, puis validez.

### Autres gestes sur les disques {#disques}

Tout se trouve dans la fenêtre **Disques**, ouverte par son crayon ou par les boutons de la tuile.

- **Options** règle le cache d'un disque, discard, SSD et **Inclure dans les sauvegardes**. Un disque exclu porte « hors sauvegarde ».
- **Détacher seulement** retire le disque de la VM et garde le volume, que **Rattacher** remet. **Détacher et supprimer** l'efface, après avoir retapé le nom. **Supprimer**, sur un volume inutilisé, fait de même.
- **Déplacer les disques** les envoie vers un autre stockage du nœud. Les anciens volumes ne sont supprimés que si vous cochez la case. Si la VM a des snapshots, vous choisissez de les supprimer (nom de la VM à retaper), ou de les garder avec la source.
- **Démarrage** règle l'ordre de démarrage : glissez les disques, les CD et les cartes réseau. Un élément décoché n'est plus essayé. La même fenêtre ajoute un lecteur cloud-init à une VM qui n'en a pas.
- Si la configuration de la VM a changé depuis l'ouverture de la fenêtre, rien n'est écrit et {app} demande de relire la VM.

### Autres gestes sur le matériel {#materiel}

Tout se trouve dans la fenêtre **Réseau**, ouverte par son crayon ou par les boutons de la tuile.

- **Ajouter une carte réseau** demande le réseau, un VLAN facultatif, le modèle (virtio d'office) et le pare-feu. L'ajout se fait à chaud avec virtio.
- **Modifier** une carte change aussi son adresse MAC, son débit plafonné et son MTU. **Retirer** demande une confirmation.
- **PCI/USB** donne à la VM un périphérique du nœud, parmi les mappings du datacenter. Il est pris au prochain démarrage. La VM ne peut alors plus migrer à chaud, et ce geste est refusé sous HA.

### Conteneurs {#conteneurs}

- **Options** règle le swap, le DNS, le domaine, l'IPv6, la console et les fonctions (nesting, keyctl, fuse, NFS). Celles que Proxmox réserve à root demandent aussi la fonction « Maintenance des nœuds » et passent par la clé SSH de maintenance.
- **Ajouter un point de montage** crée un volume neuf, inclus d'office dans les sauvegardes. Un chemin système ou déjà monté est refusé.
- **Convertir** rend un conteneur privilégié non privilégié, ou l'inverse. {app} le sauvegarde, le restaure sous un nouveau numéro, le vérifie, puis échange les noms.
- Après une conversion, l'original reste arrêté sous le nom « nom-ancien ». Supprimez-le après vérification, et ne démarrez jamais les deux : ils ont les mêmes MAC et IP.
- La conversion est refusée si le conteneur est protégé, sous HA, s'il a des snapshots ou un montage hors sauvegarde.
- Si l'original est démarré pendant la conversion, les noms ne sont pas échangés : ce qui y a été écrit manquerait au nouveau. Si la conversion échoue, l'original est remis en marche.

## Les onglets {#onglets}

Le reste de la fiche est rangé par onglets. Ce tableau dit ce que contient chacun, puis les sections qui suivent détaillent **Services**, **Pare-feu** et **Logiciels**.

| Onglet | Contenu |
|---|---|
| Résumé | [Ci-dessus](#resume). |
| **Services** (seulement si la VM a des services) | Les services lus dans la VM : **Ouvrir** un site, un fichier RDP ou une commande SSH à copier, et leurs [liens](rapports.md#liens). **Détecter** relit cette VM. |
| **Logiciels** | Les logiciels et leurs failles ([détail](#logiciels)). |
| **Console** | La console, dans la page ([ci-dessous](#console-vnc-integree)). |
| Snapshots | [Créer, revenir, supprimer](#snapshots). |
| Sauvegarde | Les sauvegardes de la VM, vues aussi du PBS ([détail](#sauvegardes)). |
| **Pare-feu** | Les règles et le journal ([ci-dessous](#pare-feu)). |
| Tâches | Les tâches Proxmox de la VM, même d'avant une migration, avec leur journal. En tête, **Sa vie** retrace la VM depuis sa création, avec un export CSV. |

### Services {#services}

Les services sont lus par l'agent QEMU, ou par le nœud pour un conteneur, sans trafic vers la VM. Il faut que la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance) soit posée. Si la lecture est impossible, la raison s'affiche.

![L'onglet Services](images/fiche-vm-16.png)

### Pare-feu {#pare-feu}

Cet onglet active ou désactive le pare-feu Proxmox de la VM, ajoute des règles et applique des [profils](outils.md#profils-de-pare-feu).

![L'onglet Pare-feu](images/fiche-vm-17.png)

- « Sans effet » s'affiche quand le pare-feu du datacenter est désactivé : les règles de la VM ne servent alors à rien.
- Une règle qui ouvre SSH à toute adresse est signalée « SSH ouvert à tous ».
- **Options du pare-feu** règle le comportement par défaut en entrée et en sortie, les filtres MAC et IP, et les journaux.
- Sur la VM qui porte {app}, un changement après lequel plus personne ne pourrait ouvrir {app} est refusé (port de l'adresse publique, 8443 ou 8080). Ajoutez d'abord une règle entrante ACCEPT pour ce port.

### Logiciels {#logiciels}

{app} lit les logiciels de la VM toutes les 24 heures et les compare aux bases de failles. La pastille de l'onglet compte ceux qui sont à risque.

![L'onglet Logiciels](images/fiche-vm-15.png)

- **Résumé** donne la version du système, sa fin de support, le noyau et les mises à jour en attente. **Relire** refait la lecture tout de suite.
- **Failles détectées** les classe par gravité, ou par **Risque réel** comme le [rapport Failles](rapports.md#failles). Un clic dit que faire, et **Résoudre** ouvre la mise à jour des paquets concernés.
- Une faille sans correctif peut être mise en sourdine, avec une raison et une date de revue. Elle ne compte plus, et **Réactiver** la remet.
- **Ce qui tourne** donne, pour chaque logiciel, sa version exacte, la version exposée, son support ([endoflife.date](https://endoflife.date)) et ses failles ([OSV](https://osv.dev)).
- **Installé** liste tous les paquets, ou les programmes sous Windows. Ceux qui ont une faille sont en tête.
- Sous Windows, les failles viennent des KB manquantes (MSRC), et **Mises à jour en attente** liste celles que propose Windows Update.
- Sont pris en charge Debian, Ubuntu, AlmaLinux, Rocky, Red Hat (7 à 10), openSUSE Leap et Alpine. Une ligne sans faille dit pourquoi au survol : **aucune** faille connue, ou recherche pas encore faite. Si les paquets ne sont pas lus, voyez [Dépannage](depannage.md).

## Mettre à jour les paquets {#mettre-a-jour-les-paquets}

{app} lance apt, dnf ou Windows Update dans la VM, sans que vous ayez à vous y connecter. Il passe par l'agent QEMU (`pct exec` pour un conteneur) et par la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance).

1. Ouvrez le menu **…**, puis **Mettre à jour les paquets**. Pour plusieurs VM, cochez-les dans l'inventaire ou dans le [rapport Failles](rapports.md#failles).

2. Choisissez **Quoi** : **Tout mettre à jour** (d'office), **Sécurité seulement**, ou un seul paquet depuis le détail d'une faille.

   ![Mettre à jour les paquets](images/fiche-vm-12.png)

3. Gardez **Snapshot avant la mise à jour** coché (votre choix d'office est dans [Mon compte](compte.md#preferences)), et réglez **Supprimer automatiquement après**. Cochez **Redémarrer à la fin si nécessaire** si vous le voulez : la case est décochée d'office.

4. Armez, puis lancez. L'opération se suit dans le bandeau, avec la **Sortie** en direct.

### Snapshot et redémarrage {#maj-snapshot}

- Le snapshot s'appelle « avant-maj-JJMM-HHMMSS ». Avec **Après MAJ**, il n'est supprimé que si l'agent QEMU répond après la mise à jour et le redémarrage. Sinon il est gardé. Il l'est aussi si la mise à jour a été interrompue.
- Si un disque est sur un stockage sans snapshot, la case est grisée. En masse, ces VM sont mises à jour **sans snapshot**, et la fenêtre les nomme.
- La page de l'opération permet d'annuler la suppression automatique, de supprimer les snapshots et de relancer les VM en échec ([Tâches](taches-audit.md#page-dune-operation)).
- La pastille **redémarrage nécessaire ›** reste jusqu'au redémarrage. Les logiciels sont relus à la fin.
- Avec plusieurs VM, une VM en échec n'arrête pas les autres.

### VM Windows {#maj-windows}

- **Mettre à jour Windows** liste les KB à installer. Les pilotes et les mises à niveau sont écartés d'office, et **Programmes aussi (winget)** est décoché.
- Si vous cochez le redémarrage, la VM redémarre chaque fois que Windows le demande. Le suivi est limité à 20 minutes d'attente de l'agent, 3 redémarrages et 3 heures en tout ([réglable](parametres.md)).
- Si l'agent ne revient pas à temps, vérifiez la **Console**, puis cliquez **Reprendre le suivi**.

### Systèmes en fin de support et appliances {#maj-cas-particuliers}

- **Debian** et **Ubuntu** hors support passent sur leurs dépôts d'archives (archive.debian.org, old-releases.ubuntu.com), puis la mise à jour est relancée. CentOS 7 et 8, AlmaLinux et Rocky passent sur leur vault. La version du système ne change jamais.
- **RHEL** n'a pas de dépôt public : la mise à jour échoue avec « OS en fin de support ». C'est aussi le cas de Windows Server 2012 R2 et plus ancien, si rien ne s'installe.
- **pfSense, OPNsense et TrueNAS SCALE** se mettent à jour en entier, dans la même version majeure. Ils ne redémarrent jamais seuls. TrueNAS CORE est refusé.

Le bouton est grisé, avec sa raison, si la VM est arrêtée, si c'est un modèle, si l'agent ou la clé SSH manque, si SELinux bloque l'agent, ou si une stratégie désactive Windows Update. Un assistant relié par MCP peut lancer la mise à jour avec l'outil `update_guest_packages`.

## Monter de version {#monter-de-version}

Vous pouvez passer une VM **Debian** à la version suivante, de 11 à 12 ou de 12 à 13. Le bouton **Monter de version** du menu **⋯** n'existe pas pour les autres systèmes.

1. Lisez les **contrôles**, faits sans rien écrire dans la VM. Elle doit être [à jour](#mettre-a-jour-les-paquets), avec 2 Go libres sur `/`, 100 Mo sur `/boot` et un snapshot possible. Les paquets retenus et les dépôts sont aussi contrôlés. Un contrôle qui bloque dit quoi faire.

2. Acceptez ou refusez chaque **dépôt tiers** (Docker, PostgreSQL). Ils sont coupés pendant la montée, jamais effacés. Un fichier qui mêle Debian et un dépôt tiers bloque : séparez-les d'abord.

3. Tapez le nom de la VM, armez, puis lancez. Le **snapshot** (`avant-trixie-…`) est obligatoire et gardé : c'est le seul retour en arrière.

- {app} garde vos fichiers de configuration modifiés et sauvegarde les sources dans `/var/backups`. Il redémarre la VM, puis relit sa version et ses services.
- Le premier échec arrête tout et dit la suite à donner.
- Depuis l'Inventaire, les VM cochées d'un même datacenter passent une à la fois, jusqu'au premier échec.

## Lancer une commande {#lancer-une-commande}

Pour une vérification ou une correction rapide, vous pouvez lancer une commande dans une VM en marche sans ouvrir de console. Il faut la fonction « Commande dans les VM » ([Droits](droits.md)).

1. Ouvrez le menu **⋯**, puis **Lancer une commande**. Tapez la **Commande** : elle est lancée par `sh`, ou par PowerShell sous Windows.

2. Armez, ou signez avec votre **passkey**, puis lancez. La signature vaut pour cette commande exacte et cette VM.

- La commande est limitée à 4 096 octets et à 60 secondes, et sa sortie à 64 Ko (`operations.commande-vm.*`). Au-delà, elle est interrompue ou sa sortie tronquée.
- Fermer la fenêtre n'arrête pas la commande.
- L'audit garde la commande et son code de sortie, jamais la sortie.

## Windows Defender {#windows-defender}

Sur une VM Windows, vous pouvez voir et couper la protection en temps réel, par exemple le temps d'une installation. Ouvrez le menu **⋯**, puis **Windows Defender** : un seul bouton propose **Désactiver** ou **Réactiver**.

- Le geste demande l'armement, et il est audité. La VM doit être en marche, avec l'agent QEMU et la clé SSH de maintenance.
- Si Windows refuse la coupure, désactivez la protection contre les falsifications dans Sécurité Windows, puis réessayez.

## Déménager vers un autre datacenter {#demenager}

**Déménager** envoie une ou plusieurs VM vers un autre datacenter, avec leurs adresses MAC. Pour changer seulement de nœud, utilisez [Migrer](#migrer).

1. Ouvrez le menu **…**, puis **Déménager**. Pour plusieurs VM, cochez-les dans l'inventaire.

2. Choisissez **Vers**, le datacenter d'arrivée. La fenêtre dit par quel [chemin](#demenager-chemins) la VM passera.

   ![Déménager une VM](images/fiche-vm-14.png)

3. Choisissez le **Nœud** et le **Stockage** d'arrivée, puis le **Réseau** et le **N°**. Un autre réseau demande une **nouvelle IP**. Avec plusieurs VM, choisissez aussi combien partent **à la fois**.

4. Armez les deux datacenters avec un seul code, sur la ligne « départ → arrivée », puis lancez.

### Les deux chemins {#demenager-chemins}

- **Lien direct, à chaud** : la VM continue de tourner. Un conteneur, lui, est arrêté le temps de la copie. Il utilise `remote_migrate`, et le jeton doit avoir `Sys.Incoming` sur `/` et `VM.Allocate` sur `/vms`.
- **Par le PBS commun** : la VM est arrêtée, sauvegardée, restaurée à l'arrivée, puis démarrée. Les deux datacenters doivent utiliser le même serveur, le même datastore et le même namespace.
- Une VM ou un conteneur qui a un snapshot, en marche ou arrêté, ne passe pas par le lien direct : supprimez d'abord ses snapshots.
- Certaines options ne sont recréées par Proxmox que pour `root@pam`, jamais avec un jeton d'API. {app} les nomme et refuse le départ : retirez-les, ou déplacez la machine à la main en root.
  - Lien direct, VM : `args`, `hookscript`, `affinity`, `hugepages`, port série ou parallèle de l'hôte, disque donné par son chemin (`/dev/…`).
  - Lien direct, conteneur : `hookscript`, `devN`, `features` autres que `nesting`.
  - Les deux chemins, conteneur : lignes `lxc.*` et dossiers de l'hôte.
- Lien direct, VM : Proxmox copie les valeurs en cours. Les changements qui attendent un redémarrage ne suivent pas ; la fenêtre les nomme. Redémarrez la VM avant pour les garder.
- Si aucun des deux n'est possible, le datacenter est grisé avec sa raison. Un nœud sans KVM est refusé pour une VM.

### Numéro, adresse et originale {#demenager-suite}

- Le numéro proposé vient de l'IP d'arrivée (10.0.120.10 donne 120010), sinon c'est le même. S'il est pris, {app} propose le premier libre.
- Cloud-init pose la nouvelle IP, avec un redémarrage d'environ 1 minute. Sans cloud-init, la fin de l'opération dit quoi changer dans la VM.
- Nouvelle ou gardée, l'adresse doit être libre à l'arrivée. Elle est relue avant la copie, puis avant le démarrage.
- En cas d'erreur, vous choisissez de **Reprendre**, ou de laisser la VM au départ. Par le PBS, reprendre refait la sauvegarde. Une copie arrivée malgré une coupure du suivi n'est pas envoyée deux fois.
- Si toute la copie est arrivée mais que la fin échoue (réseau, démarrage), l'originale est gardée : vous pouvez **revenir au départ** ou la supprimer. Démarrer l'originale est refusé tant que la copie tourne, même si {app} a été coupé pendant la copie. Une copie inachevée est dite telle : supprimez-la, l'originale est la seule entière. La supprimer est refusé si elle a tourné depuis.
- Une VM ne déménage qu'une fois à la fois. Par le PBS, un disque hors sauvegarde bloque le départ, et la copie n'est démarrée que si tous les disques sont là.
- **L'originale reste arrêtée** au départ, même si son nœud redémarre, et n'est jamais supprimée toute seule. Un rappel arrive après 7 jours (réglable) : vous la supprimez, ou vous la gardez 7 jours de plus.
- Supprimer l'originale ou revenir au départ demande que les deux VM soient bien la même : même identifiant, même adresse MAC.
- **Revenir au départ** se fait depuis la fenêtre du déménagement, ou plus tard depuis la page de sa tâche : la page de l'originale y mène, par **Supprimer ou ramener**. La copie s'arrête, l'originale redémarre et reprend son démarrage avec le nœud.
- Pensez à ajouter la VM à une sauvegarde programmée de l'arrivée : la page de l'opération le propose.

## Sauvegardes {#sauvegardes}

Vous pouvez sauvegarder la VM tout de suite, vérifier qu'une sauvegarde programmée la prend, et la restaurer. Les sauvegardes d'un NAS et d'un PBS sont dans le même onglet.

1. Cliquez **Sauvegarder**. Le stockage proposé est celui de la [sauvegarde par défaut](premiers-pas.md#sauvegarde-par-defaut) du datacenter, sinon le seul PBS du nœud. Choisissez le mode, et tapez une note si besoin.

   ![Nouvelle sauvegarde](images/fiche-vm-9.png)

2. Cliquez **Sauvegarder**. L'armement n'est demandé qu'en mode stop, ou pour **Sauvegarder et purger** : ce bouton prend sa place quand le stockage contient déjà son maximum de sauvegardes de la VM. Les plus anciennes sont alors effacées, selon la rétention du stockage.

3. Ouvrez l'onglet **Sauvegardes**. Il montre la **sauvegarde programmée** qui prend la VM, puis toutes ses sauvegardes.

- Une VM qui n'est dans aucune sauvegarde programmée porte **Hors sauvegarde programmée ›** en orange. **Ajouter à « … »** l'ajoute à l'une d'elles.
- La ligne est grise, sans alarme, quand aucune sauvegarde n'est attendue : modèle, serveur PBS, VM de test ou arrêtée, tag `nobackup` ou `labo`.
- « impossible de vérifier » veut dire qu'il manque au jeton le droit `Sys.Audit` sur `/`.
- La colonne **État** dit si le PBS a vérifié la sauvegarde : **vérifiée**, **vérif. échouée** ou **non vérifiée**.
- Le menu **⋯** d'une sauvegarde sur NAS permet de la protéger, de l'annoter ou de la supprimer (nom de la VM à retaper). Une sauvegarde protégée ne peut pas être supprimée.

### Restaurer {#restaurer}

1. Dans l'onglet **Sauvegardes**, cliquez **Restaurer** sur la sauvegarde. La fenêtre montre son contenu. Un disque marqué **hors sauvegarde** n'y est pas.

2. Choisissez les options, puis restaurez. **La VM est remplacée, sans retour**, et arrêtée d'abord si elle tourne. Si Proxmox refuse la restauration, elle est redémarrée.

3. Pour garder la VM, choisissez plutôt **Restaurer vers une nouvelle VM**. Il faut la fonction « Création et suppression de VM ».

- **Démarrer pendant la copie des disques** remet la VM en marche tout de suite, depuis une sauvegarde PBS. **Limite de débit**, en Mo/s, ménage le réseau.
- Une sauvegarde dont le stockage est aussi déclaré par un autre datacenter, ou par un datacenter illisible, ne peut pas écraser la VM, car elle peut venir de l'autre. Restaurez-la vers une nouvelle VM.
- Restaurer en écrasant supprime aussi les **snapshots** de la VM : la fenêtre les nomme avant.
- Un conteneur n'est pas écrasé si l'un de ses volumes manque dans la sauvegarde (point de montage sans l'option **Sauvegarde**, volume inutilisé) : Proxmox l'effacerait. {app} nomme ces volumes. Restaurez vers un nouveau conteneur.
- Sur un tel stockage, supprimer, protéger, annoter ou parcourir une sauvegarde demande qu'elle porte le même identifiant (UUID) que la VM. Une personne limitée à certaines VM n'y voit aucune sauvegarde.
- Pour une copie, **Carte réseau débranchée** est cochée d'office tant que l'originale existe, pour éviter deux machines à la même adresse.
- Pendant la restauration, une carte montre l'avancement, puis la raison en cas d'échec.

### Récupérer des fichiers {#parcourir-les-fichiers}

- **Parcourir les fichiers**, sur une sauvegarde PBS, ouvre son arbre avec une recherche. **Télécharger en .zip** prend ce que vous avez coché, 99 éléments au plus par signature si la production s'arme par [passkey](compte.md#passkeys).
- **Restaurer dans la VM** remet un fichier de 60 Ko au plus, à côté de l'original ou à sa place. À sa place, l'actuel est gardé en `.avant`, puis `.avant-2` et ainsi de suite. Les autres limites sont dans les [Paramètres](parametres.md#sauvegardes-et-pbs).
- **Vues du PBS** montre le groupe de la VM sur chaque PBS. Si le propriétaire diffère, la [commande de correction](pbs.md#proprietaire-incoherent) est donnée.

## Console VNC intégrée {#console-vnc-integree}

La console donne l'écran et le clavier de la VM dans votre navigateur, même si son réseau est coupé. Elle choisit seule le bon mode : VNC pour une VM, terminal pour un conteneur ou une VM dont l'écran est le port série (`vga: serial0`).

1. Ouvrez l'onglet **Console**. La VM doit être démarrée, et il n'y a pas besoin d'armer. Si la production s'arme par [passkey](compte.md#passkeys), signez l'ouverture.

2. Choisissez **VNC** ou **Terminal** pour forcer un mode. Le terminal d'une VM demande un port série `serial0`.

3. Utilisez la barre : **Ctrl+Alt+Suppr**, **Coller** (tape dans la VM le dernier texte copié, sans Entrée), **Capture**, **Touches** (Ctrl+Alt+F1 à F6), **Plein écran** et **Déconnecter**.

- **Coller** tape pour le clavier de la VM : son option `keyboard`, sinon celle du datacenter, sinon `en-us`. L'infobulle du bouton dit lequel. Si la VM utilise un autre clavier, réglez cette option. Claviers pris en charge : `fr`, `fr-be`, `fr-ch`, `de`, `en-us`, `en-gb`.
- Si un caractère n'a pas de touche sûre sur ce clavier (`É` en `fr`), rien n'est collé et le message le nomme.
- Sous Linux, gardez la variante standard du clavier : avec une variante sans touches mortes (`nodeadkeys`), `^` et `` ` `` arrivent suivis d'un espace.
- « Le clavier n'a pas pu être lu » : réglez l'option `keyboard` de la VM, ou donnez `Sys.Audit` sur `/` au jeton.
- Si le navigateur affiche son propre bouton « Coller », cliquez dessus. S'il refuse de donner le texte, faites Ctrl+V.
- Si un mode ne s'ouvre pas en 8 secondes ([réglable](parametres.md)), l'autre prend le relais.
- Chaque session est tracée. Elle se ferme après 8 heures, ou si vous perdez le droit.
- Le jeton doit avoir `VM.Console`. Si {app} est derrière un reverse proxy, celui-ci doit laisser passer les WebSockets.

## VM verrouillée {#vm-verrouillee}

Proxmox verrouille une VM pendant une sauvegarde, une migration ou une restauration. Un **bandeau bleu** montre alors la tâche et son avancement, et les commandes sont grisées. La console et les journaux restent ouverts.

- **Arrêter la sauvegarde** demande la fonction « Interrompre les tâches et les opérations » et l'armement. Si la sauvegarde prend plusieurs VM, elle s'arrête pour toutes.
- Si vous lancez une action sur une VM occupée, {app} propose de l'ajouter à la suite. Elle attend en jaune, avec une heure estimée, puis part seule.
- Une seule action peut attendre par VM. Elle est abandonnée après 4 heures (`operations.verrou.attente-max`).

### Verrou resté {#verrou-reste}

Une sauvegarde ou une migration plantée laisse parfois son verrou, sans tâche en cours. La pastille **Verrou resté ›** montre la tâche qui l'a posé et ses erreurs.

- **Débloquer la VM** retire le verrou par la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance). Il faut la fonction « Configuration des VM » et l'armement.
- Le déblocage est refusé si une tâche tient encore la VM.
- Verrou « rollback » : le retour à un snapshot n'est pas allé au bout, et les disques peuvent être à deux dates différentes. Débloquez la VM, puis refaites un retour **avant de la démarrer**. Tant que ce n'est pas fait, l'étiquette **Retour inachevé ›** reste en haut de la fiche et **Démarrer** le rappelle.

## Supprimer une VM {#supprimer}

Une suppression efface la VM et ses disques, **sans retour**. Vous verrez ici les choix de la fenêtre, puis les protections qui évitent de supprimer la mauvaise machine.

1. Ouvrez le menu **…**, puis cliquez **Supprimer**.

2. Retapez le nom de la VM (pour plusieurs, « supprimer 6 VM »). Une VM en marche est d'abord éteinte. **Forcer l'arrêt tout de suite** saute l'arrêt propre, au risque de couper le système en plein travail.

3. Cochez ses sauvegardes si elles doivent disparaître avec elle, armez, puis confirmez.

- Une VM **protégée** ne peut être ni supprimée, ni écrasée par une restauration. Le menu **⋯** la protège, ou retire la protection.
- Une sauvegarde n'est pas supprimée avec la VM si un autre datacenter écrit, ou peut écrire, sur le même stockage (NAS ou PBS). La fenêtre le dit.
- Une VM en cours de déménagement vers un autre datacenter ne peut pas être supprimée.
- La VM est aussi retirée des sauvegardes programmées qui la prennent. La fenêtre les nomme.
- **Convertir en template** est également sans retour. La VM doit être arrêtée, et il faut retaper son nom.

### Vérification de la machine {#verification-de-la-machine}

Un numéro de VM peut être réutilisé. Juste avant de détruire ou d'écraser, {app} vérifie donc que le numéro porte toujours la machine que vous avez confirmée.

- Il compare la date de création, l'uuid SMBIOS, le vmgenid et les adresses MAC. Si l'un d'eux a changé, ou si la machine a été supprimée, recréée ou restaurée entre-temps, le geste est refusé.
- Une machine sans aucun de ces repères est signalée dans la fenêtre. C'est le cas d'un conteneur sans carte réseau, ou d'une VM d'un ancien Proxmox. Le geste doit alors partir dans les 120 secondes, attente comprise (`operations.identite.sans-repere`). Passé ce délai, confirmez à nouveau depuis sa fiche.
- La même vérification précède les actions groupées et celles en plusieurs étapes. Une VM recréée sous le même numéro est laissée de côté. Seul un démarrage groupé n'est pas soumis au délai.

### Après la suppression {#apres-la-suppression}

La fiche d'une VM supprimée reste consultable. Elle dit qui l'a supprimée et quand, et ce qui reste d'elle : ses sauvegardes, une sauvegarde programmée ou une ressource HA à **Nettoyer**. **Restaurer la dernière sauvegarde** la fait revenir depuis un PBS.
