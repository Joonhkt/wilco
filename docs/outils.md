# Outils

La page **Outils** réunit les travaux d'exploitation que vous feriez sinon à la main ou par script : entretenir un nœud, répartir la charge, agir sur beaucoup de VM à la fois, programmer des sauvegardes. Chaque outil est un assistant en trois temps, **1 Préparer**, **2 Vérifier**, **3 Lancer**. Vous trouverez ici comment les utiliser, puis une section par outil.

![Outils](images/page-outils.png)

## En résumé {#en-resume}

- **[Maintenance d'un nœud](#maintenance-dun-noeud)** : mettre à jour, redémarrer ou [évacuer](#evacuer-un-noeud) un nœud sans couper ses VM.
- **[Rééquilibrer la RAM](#reequilibrer-la-ram)** : répartir les VM entre les nœuds, ou [rendre la RAM inutilisée](#liberer-la-ram) aux hôtes.
- **[VM en masse](#changer-le-cpu)** : changer le CPU, poser des [règles de pare-feu](#profils-de-pare-feu), activer l'[agent](#agent-invite) ou [mettre sous HA](#mettre-les-vm-sous-ha) plusieurs VM d'un coup.
- **[Planificateur de sauvegardes](#planificateur-de-sauvegardes)** : voir, décaler et contrôler les sauvegardes programmées.
- **[Planificateur d'actions](#planificateur-dactions)** : programmer une suite d'actions, une fois ou à répéter.
- **[Ceph](#gestes-ceph)** : installer Ceph et lancer ses actions depuis une seule tuile.
- **[Zone dangereuse](#zone-dangereuse)** : retirer un nœud du cluster pour de bon.

## Lancer un outil {#lancer-un-outil}

Tous les outils se lancent de la même façon. L'exemple en images est celui du rééquilibrage de la RAM. Le nombre d'étapes varie un peu d'un outil à l'autre.

1. Ouvrez **Outils** dans le menu **Infra**.

   ![Les outils pour les nœuds](images/outils-1.png)

2. Cliquez la tuile de l'outil. Un triangle rouge signale les outils qui migrent, arrêtent ou déplacent.

   ![Les outils pour les VM en masse](images/outils-2.png)

3. Choisissez le **datacenter** (choisi d'office s'il est seul), puis ce que l'outil demande : nœud à vider, stockage source, etc.

   ![Les trois étapes](images/outils-3.png)

4. Réglez les **Options**, dont **En parallèle**, puis cliquez **Voir l'aperçu**.

5. Lisez l'**aperçu** : il dit ce qui sera fait VM par VM, et pourquoi certaines sont exclues. Il ne modifie rien.

   ![Aperçu du rééquilibrage](images/outils-13.png)

6. Armez le datacenter, puis cliquez **Lancer**. Une **opération** s'ouvre, suivie étape par étape.

## Bon à savoir {#bon-a-savoir}

- Les tuiles sont rangées en groupes : **Nœuds**, **VM en masse**, **Planifier**, **Optimisations** et **Zone dangereuse**.
- La tuile **Ceph** du groupe **Nœuds** réunit toutes les actions de Ceph : Configurer Ceph, Redémarrer Ceph, Réparer / cohérence, Pause, OSD, Pools et quotas, Faire de la place, Maintenance par zone ([détail](#gestes-ceph)).
- Voir l'aperçu demande la fonction « Voir l'infrastructure », lancer demande « Outils en lot » ([Droits](droits.md)).
- Un compte limité à des pools ou à des VM n'a que quatre outils, sur **ses** VM seulement : **Aligner le démarrage automatique**, **Corriger le système des VM Linux**, **Corriger le lecteur cloud-init** et **Déplacer les disques** ([Droits](droits.md#perimetre-vm)).
- **Origine**, sur la page d'une opération, rouvre l'assistant déjà rempli, sur l'aperçu.

## Les opérations {#les-operations}

Une fois lancé, un outil devient une opération que vous suivez en direct. Cette section explique comment elle se déroule et ce que veut dire son résultat.

- **Un geste de masse à la fois par cluster** : maintenance, évacuation, réintégration, rééquilibrage, arrêt complet, ajout ou retrait d'un nœud, migration groupée de l'Inventaire. Les autres sont refusés pendant ce temps, avec un lien vers l'opération en cours.
- **En parallèle** ne dépasse jamais le maximum des [Paramètres](parametres.md).
- Un échec n'arrête pas les autres étapes. L'opération finit alors en « Échecs partiels », ou en « Erreur » si rien n'a abouti.
- L'étape d'une **VM sous HA** n'est **OK** que quand la VM tourne sur la cible. Elle échoue si rien ne démarre en 3 minutes, ou au bout d'une heure.
- **Interrompre** ne lance plus aucune étape. Celles en cours vont à leur terme.
- La page de l'opération montre les [sous-tâches et les actions manuelles](taches-audit.md#sous-taches-et-actions-manuelles). L'historique est dans la page Tâches, onglet Opérations.

## Maintenance d'un nœud {#maintenance-dun-noeud}

Utilisez cet outil pour mettre à jour ou redémarrer un nœud sans couper ses VM. Il vide le nœud, le met à jour, le redémarre et ramène les VM, en **une seule opération**. Le [rapport des mises à jour](rapports.md#mises-a-jour) dit quel nœud en a besoin.

1. Cliquez **Maintenance d'un nœud** dans **Outils**, ou **Mettre à jour les paquets** sur la [fiche du nœud](datacenters.md#fiche-dun-noeud).

2. Choisissez le **datacenter**, puis le **serveur** ou **Tout le cluster**. Avec tout le cluster, les serveurs passent l'un après l'autre et le premier échec arrête la suite.

3. Choisissez l'**action** parmi les six cartes ([détail](#actions-maintenance)).

   ![Les six actions](images/outils-4.png)

4. Contrôlez la **frise** et les réglages. Une étape cochée peut passer de l'éclair (**automatique**) à la main (**à la main**) : l'opération attend alors **Lancer l'étape**.

   ![La frise de la maintenance](images/outils-5.png)

5. Répondez aux choix de **À décider** : VM qui ne peut pas partir, place insuffisante, VM éteintes.

   ![À décider](images/outils-6.png)

6. Lisez **Où vont les VM** : un bloc par cible, avec une barre de RAM avant et après. Un clic sur un nœud l'exclut du plan.

   ![Où vont les VM](images/outils-7.png)

7. Cliquez **Tester sans rien changer**, puis **Lancer** (ou **Tester puis lancer**).

   ![Vérifications et lancement](images/outils-8.png)

### Les six actions {#actions-maintenance}

| Carte | Ce qu'elle fait |
|---|---|
| **Tout** (« Mettre à jour puis redémarrer » s'il y a des paquets) | Tout le cycle : évacuer, mettre à jour, redémarrer, ramener les VM. |
| **Mettre à jour seulement** | Met à jour sur place, sans évacuer ni redémarrer. Les VM restent. Pour un seul paquet : [Failles](rapports.md#failles-hote). |
| **Redémarrer** | Évacue, redémarre et ramène les VM, sans mise à jour. |
| **Évacuer** | Vide le nœud et contrôle qu'il est vide, sans le mettre à jour. |
| **Nœud déjà vide** | Fait la maintenance sans évacuer. |
| **Récupérer** | Ramène les VM évacuées. |

Avec **Tout le cluster**, **Simulation de maintenance** vide chaque serveur puis ramène ses VM, sans mise à jour ni redémarrage. Elle sert à tester la répartition. Un serveur déjà à jour est marqué « passé ».

### Ce qui est fait, dans l'ordre {#operations-a-cocher}

Toutes les étapes sont cochées, sauf **Arrêter**. {app} coche aussi celles dont une autre dépend : le nœud est évacué avant une mise à jour ou un redémarrage (sauf avec **Mettre à jour seulement**), **Contrôler** suit **Préparer** et **Arrêter**, et **Sortir de maintenance** suit **Mettre en maintenance**.

1. **Vérifications** : elles sont refaites au lancement ([ce qui empêche de lancer](#refus-maintenance)).
2. **Préparer** : {app} pose `noout` sur Ceph et met en pause, jusqu'à **Contrôler**, les sauvegardes de ce nœud prévues dans les 12 heures (`maintenance.sauvegardes.*`). Si Ceph est illisible, vous choisissez **Réessayer**, **Continuer sans les gardes Ceph** ou **Arrêter la maintenance**.
3. **Évacuer** : toutes les VM migrables partent, HA comprises. Si la cible du plan n'a plus la place, la VM va vers le nœud le plus libre. Une migration est tentée 3 fois. **Un nœud non vide n'est jamais redémarré, ni mis à jour**, sauf avec **Mettre à jour seulement**.
4. **Mettre en maintenance** : le nœud passe en maintenance HA par la [clé SSH](integrations.md#cle-ssh-de-maintenance), ou par une action guidée. Cela n'arrive jamais tant qu'une VM sous HA y tourne encore.
5. **Mettre à jour** : par la clé SSH, **Semaphore**, la console Proxmox ou **à la main**. Un échec devient une action manuelle. Si le délai est dépassé, « C'est fait » est refusé tant qu'apt tourne. Par la clé SSH, les anciens noyaux sont purgés si /boot manque de place, jamais celui en cours, le plus récent ni celui épinglé (`maintenance.noyaux.purger`).
6. **Redémarrer** ou **Arrêter** : refusé tant que des paquets s'installent sur le nœud, même lancés à la main ou par un autre outil (vu par la clé SSH, avec un script à jour). L'opération attend que le nœud soit de retour dans le cluster. Après un arrêt, c'est à vous de le rallumer. Avec une carte iDRAC, la **Sortie** montre l'écran du serveur.
7. **Contrôler** : le nœud doit être en ligne et Ceph en `HEALTH_OK`, avec ses PG `active+clean`. {app} retire alors son `noout` et réactive les sauvegardes.
8. **Sortir de maintenance** : le nœud quitte la maintenance HA.
9. **Récupérer** : les VM évacuées reviennent, celles éteintes redémarrent, et un disque local parti ailleurs retrouve son stockage. Si la réserve de RAM refuse une VM, vous choisissez **Ramener quand même** ou **La laisser où elle est**.

### Ce qui empêche de lancer {#refus-maintenance}

- Une autre maintenance, un geste de masse, une opération Ceph ou une sauvegarde (`vzdump`) est en cours.
- Le quorum est en danger, par exemple avec 2 nœuds sans QDevice. Si le QDevice est illisible et que la réponse en dépend, c'est un avertissement.
- Ceph a un OSD hors service, des PG qui ne sont pas `active+clean`, ou il est en `HEALTH_ERR`.
- Les autres nœuds n'ont pas assez de RAM.
- Il manque au jeton `Sys.PowerMgmt` sur le nœud (redémarrage, arrêt) ou `Sys.Modify` sur `/` (`noout`).
- Un changement réseau est préparé et pas appliqué sur un nœud à redémarrer ou à éteindre, ou son réseau est illisible ([Réseau du nœud](datacenters.md#reseau-du-noeud)).

Si le blocage est passager, comme une sauvegarde, **Lancer** s'active seul dès la fin. Une maintenance programmée est réessayée pendant une durée réglable.

### Garde quorum et Ceph {#garde-quorum-ceph}

- Si le cluster ne tiendrait pas sans le nœud, l'étape **patiente** et continue seule dès que c'est bon.
- Elle cesse d'attendre après 2 aggravations, après 30 minutes, ou si le quorum ne tiendrait pas. Elle prévient alors le demandeur et les administrateurs, et la suite attend une décision.
- Avant un redémarrage ou un arrêt, elle demande aussi à Ceph, par la clé SSH, si les OSD et le moniteur du nœud peuvent s'arrêter (`maintenance.ceph.arret-sur`). Sans la clé, l'étape note « Arrêt sûr non vérifié » et les autres contrôles décident.
- Le **MDS actif** du nœud passe d'abord la main à un MDS de secours, pour que CephFS ne se mette pas en pause (`maintenance.ceph.mds-bascule`). Sans secours, l'étape le dit et la maintenance continue.

### Les choix pendant la maintenance {#choix-maintenance}

**Les VM qui posent question**

- **VM non migrables** (disque local, périphérique PCI ou USB, CD monté) : choisissez **Déplacer** ou **Éteindre** (la VM est rallumée au retour). La maintenance ne part pas sans réponse quand le nœud doit redémarrer ou s'arrêter. S'il reste allumé, vous pouvez aussi **Laisser** la VM dessus.
- **VM sur disque local** : **Migrer** est plus long mais sans coupure, et c'est le choix d'office jusqu'à 100 Go (Paramètres). Sinon, choisissez **Éteindre**. Une VM arrêtée peut demander un **stockage d'arrivée** partagé, si aucun nœud n'a le même type de stockage.
- **VM éteintes** : choisissez **Migrer** (par défaut) ou **Laisser sur le nœud**.
- **Snapshots qui bloquent** : pour chaque VM ou conteneur, l'analyse demande quoi faire : **Déplacer** (supprime les snapshots), ou **Éteindre** (snapshots gardés). Sans réponse, l'opération repose la question. Seuls ceux que la fenêtre a nommés sont supprimés. Si un autre a été pris depuis, tous sont gardés et la VM reste sur place, avec la raison.
- **VM en marche** (maintenance partielle) : choisissez **Migrer**, **Éteindre** ou **La laisser allumée**. Si une VM se bloque en cours de route, vous pouvez aussi l'ignorer : elle reste allumée et la maintenance continue.

**La RAM**

- **Place insuffisante** : au-delà de 95 % de RAM (`maintenance.ram.plafond-question`), une question est posée par VM : **Essayer quand même**, **Laisser la HA** ou **Éteindre**. Sans réponse en 15 minutes, une VM sous HA est laissée à la HA et une autre est éteinte.
- **Garde-fou 99 %** (`maintenance.ram.garde-fou`) : aucune migration ne part si elle mettait le nœud d'arrivée au-delà, même avec « Essayer quand même ». {app} redemande alors pour cette VM.

**Les arrêts de VM**

- Si une VM est encore allumée juste avant la mise à jour, choisissez **Migrer les VM (réessayer)**, **Forcer l'arrêt**, **Ne pas toucher ce nœud, passer au suivant** ou **Arrêter la maintenance**. **Forcer l'arrêt** n'arrête que la VM montrée, si elle est encore sur ce nœud.
- {app} n'éteint, ne déplace et ne rallume une VM que si son numéro désigne toujours la machine vue au lancement, même après **Reprendre**. Une autre machine sous ce numéro, même de même nom, n'est pas touchée et l'étape la nomme. Une VM seulement renommée reste la même. Un conteneur sans carte réseau est contrôlé par son nom, son type et l'historique des tâches.

**Après un échec ou un arrêt**

- Si une étape bloquante échoue, la suite est suspendue et le demandeur est prévenu. Choisissez **C'est réglé, réessayer**, **Continuer quand même** ou **Interrompre**. Un redémarrage réessayé repasse d'abord par la garde quorum et Ceph.
- **Passer** une VM ou un disque les laisse où ils sont, sans échec.
- **Reprendre**, sur la page de l'opération, relance une maintenance arrêtée avant la fin. Les sous-tâches abouties restent.
- Si vous ne reprenez pas, faites le **Nettoyage à faire à la main** (`ceph osd unset noout`, fin de la maintenance HA), ou lancez l'action **Récupérer**, qui s'en charge. {app} ne retire que le `noout` qu'il a posé, même si la maintenance a été coupée au moment de le poser. Celui de quelqu'un d'autre reste.

### Plan de migration (Tout le cluster) {#plan-migration}

Le plan montre une colonne par serveur, la RAM après chaque étape et un verdict : faisable, réserve entamée ou impossible à l'étape N.

- Un plan impossible grise **Lancer** et donne la raison. **L'éteindre pendant l'étape N** propose d'éteindre la VM qui n'a pas de place.
- Glissez une carte pour changer l'ordre. **Ordre proposé** le remet, avec le maître HA en dernier.
- **Ne pas ramener les VM entre deux serveurs** va plus vite. Elles reviennent ensuite avec **Récupérer**.
- Le **plafond de la maintenance** est de 95 % d'office (Paramètres). Il n'est jamais sous le seuil de la Santé du datacenter, ni au-delà de son seuil critique. Le calcul compte la RAM allouée des VM.
- Un nœud sans KVM n'est jamais une cible. Une VM sous HA que le plan laisse est déplacée par la HA, jamais éteinte.
- **Mises à jour** liste les paquets et leur journal des changements. Si un redémarrage est nécessaire mais pas demandé, **Planifier un redémarrage** le propose.

### Zone par zone {#zone-par-zone}

Avec **Tout le cluster**, **Zone par zone** redémarre ensemble les serveurs d'une même zone Ceph ([Répartir sur plusieurs sites](ceph.md#sites)). Il n'y a alors qu'une attente et qu'une reconstruction de Ceph par zone.

- Le bouton n'apparaît que si une zone a au moins deux serveurs à traiter, et jamais avec **Simulation de maintenance**. **Maintenance par zone** (Outils › Ceph) ouvre l'assistant avec cette option allumée si elle est possible.
- Seuls les redémarrages partent **ensemble**. Le reste se fait un serveur à la fois. Aucune VM ne va sur un serveur de sa zone, et aucune ne revient avant le retour de toute la zone.
- Avant de lancer, chaque zone affiche **ensemble** ou **nœud par nœud**, avec la raison. Si ce verdict a changé au lancement, rien n'est lancé et le plan se met à jour.
- Une zone passe **nœud par nœud** si le quorum ne tiendrait pas, si Ceph refuse l'arrêt ou ne répond pas (par la [clé SSH](integrations.md#cle-ssh-de-maintenance)), si la RAM manque pour la vider d'un coup, ou si elle porte toutes les entrées de {app}.
- Juste avant les redémarrages, une garde relit tout pour la zone entière. Si elle échoue, aucun redémarrage de la zone ne part, même avec **Continuer quand même**.
- Deux zones ne sont jamais arrêtées en même temps, et un redémarrage n'est jamais forcé. Au plus 4 serveurs redémarrent à la fois (`maintenance.zone.noeuds-max`) : une zone plus grande passe en plusieurs fois.
- L'ordre est celui des zones et ne se change pas serveur par serveur. La zone du maître HA passe en dernier.

### Programmer {#programmer}

1. Dans la fenêtre de lancement, choisissez **Plus tard**, puis le jour et l'heure (30 jours à l'avance au plus, [réglable](parametres.md)).

2. Cliquez le bouton, qui dit par exemple « Programmer le 18/10 à 01:00 ».

- L'armement donné en programmant vaut pour cette programmation, jusqu'à ce qu'elle soit lancée ou annulée. Vos droits et vos rôles sont relus à cette heure-là. Avec Entra ID, vos groupes le sont aussi, si {app} a la permission de les lire ([Droits](droits.md#membres-d-un-groupe-relie)).
- Les vérifications sont refaites à l'heure dite. Si l'une échoue, rien n'est lancé et la raison reste dans [Tâches](taches-audit.md#programmees).
- Rien n'est lancé non plus avec plus de 30 minutes de retard, si {app} était arrêté, ni si le datacenter est passé de test à production entre-temps. Il faut alors reprogrammer.
- Rien n'est lancé non plus si une autre VM a pris le numéro d'une VM choisie (à éteindre, à laisser, à déplacer quand même…). La raison la nomme.
- **Évacuer** et **Réintégrer un nœud** se programment de la même façon.

### À la main (repli) {#a-la-main}

1. Vérifiez la [santé](sante.md) et la [capacité N+1](rapports.md).
2. Lancez `ceph osd set noout`, puis `ha-manager crm-command node-maintenance enable <nœud>`.
3. Évacuez les VM hors HA avec Maintenance d'un nœud, mode **Évacuer**.
4. Lancez `apt update && apt full-upgrade`, redémarrez si c'est requis, puis attendez Ceph en `HEALTH_OK`.
5. Lancez `ha-manager crm-command node-maintenance disable <nœud>`, puis **Réintégrer un nœud**. Une fois tous les nœuds faits, lancez `ceph osd unset noout`.

### Monter en 9 {#monter-en-9}

Sur un nœud en **Proxmox VE 8**, l'assistant montre la carte **Monter en 9** sous « Lancer ». Un nœud passé en 9 ne redescend pas : gardez la console IPMI sous la main. La montée en 10 n'est pas encore proposée.

1. Lisez les **prérequis**. Rien n'est écrit à cette étape.

2. Acceptez ou refusez, un par un, les **dépôts tiers**. Ils sont coupés pendant la montée, et ceux que vous acceptez sont rendus pour trixie.

3. Cliquez **Valider**, tapez le nom du cluster, armez, puis cliquez **Lancer la montée**. La validation vaut 30 minutes, pour vous seul.

- Tous les nœuds doivent être en ligne, en **8.4** ou déjà en 9, avec **Ceph Squid** (19) partout. Aucune autre maintenance ne tourne, `pve8to9 --full` ne signale aucun échec et les dépôts sont lisibles.
- La montée est refusée s'il n'y a pas la place d'un nouveau noyau sur /boot et les partitions EFI. Une partition EFI pas à jour ou une entrée UEFI hors de l'ordre donne un avertissement.
- La montée est une maintenance, **un nœud à la fois** : les VM sont évacuées, puis ramenées une fois la version, le quorum et Ceph contrôlés. `/etc/apt` est copié avant tout changement.
- Le premier échec arrête tout, sans redémarrage. Le cluster reste en versions mêlées, ce qui fonctionne, et l'opération dit quoi faire (console IPMI, `journalctl -u wilco-major`).

## Évacuer un nœud {#evacuer-un-noeud}

Évacuer vide un nœud sans le mettre à jour, par exemple avant une intervention sur le matériel. C'est l'action **Évacuer** de la [maintenance d'un nœud](#maintenance-dun-noeud) : elle se lance ou se [programme](#programmer) dans la même fenêtre.

- Chaque VM part vers le nœud qui a le plus de RAM libre, sous le seuil de RAM de la [Santé](sante.md). Un nœud en maintenance ou aux statistiques [illisibles](sante.md#datacenters-et-noeuds) n'est jamais choisi.
- Une VM avec un périphérique PCI ou USB, ou un snapshot sur un disque local, reste sur place avec la raison ([disques locaux et snapshots](datacenters.md#disques-locaux-et-snapshots)). Les VM arrêtées partent aussi si vous cochez l'option.
- L'étape vérifie que chaque VM en marche tourne bien sur son nouveau nœud. Le bilan final nomme les VM restées, et celles déplacées sont notées pour la réintégration.
- Pour les VM sous HA, l'aperçu suit les groupes (PVE 8) et les règles d'affinité (PVE 9). La bonne façon de les déplacer reste le **mode maintenance HA**.

### Passer le nœud en maintenance HA après l'évacuation {#evacuer-maintenance-ha}

Si vous cochez cette option, {app} vide le nœud selon le plan, puis le passe en maintenance HA par une action guidée qui se valide seule. La HA ne déplace plus que ce qui reste. Une VM déjà dans la file de la HA est attendue, jamais migrée deux fois.

## Réintégrer un nœud {#reintegrer-un-noeud}

Après une évacuation, cet outil ramène les VM sur leur nœud d'origine, si la RAM le permet. C'est le même assistant que la [maintenance](#maintenance-dun-noeud), et il peut aussi se [programmer](#programmer).

Si le nœud est en maintenance HA, **Sortir le nœud de la maintenance HA** est cochée d'office et la HA ramène ses VM.

## Rééquilibrer la RAM {#reequilibrer-la-ram}

Quand un nœud est bien plus chargé que les autres, cet outil migre à chaud des VM vers les moins chargés. À chaque pas, il choisit la migration qui réduit le plus l'écart.

1. Cliquez **Rééquilibrer la RAM**, puis choisissez le datacenter. Le [rapport de capacité](rapports.md#reequilibrage) y mène aussi par **Rééquilibrer →**.

2. Dans **Options**, réglez **En parallèle**, le nombre de migrations lancées à la fois (2 par défaut, réglage « Déplacements en parallèle (proposé par défaut) »).

3. Lisez l'aperçu : la RAM **avant → après** de chaque nœud. Un clic sur un nœud l'**exclut**, au départ comme à l'arrivée. Un autre clic l'y remet.

4. Armez, puis cliquez **Lancer**.

- Le plan s'arrête à **5 points** de la moyenne, quand plus rien n'améliore l'écart, ou après **10 migrations**. S'il s'arrête loin du but, il dit pourquoi.
- Seules les VM QEMU en marche bougent. Chacune compte pour sa RAM allouée.
- La RAM prévue passe en orange puis en rouge aux seuils « RAM d'un nœud » de la [Santé](sante.md) (80 et 95 %).

## Relancer les VM par migration à chaud {#relancer-par-migration}

Certaines mises à jour ne servent à une VM qu'une fois son processus QEMU relancé. Cet outil le relance sans arrêter la VM, en la migrant à chaud vers un autre nœud. Il sert dans deux cas :

- **QEMU périmé** (par défaut) : après une mise à jour de `pve-qemu-kvm`, il prend les VM qui tournent encore sur l'ancienne version.
- **Toutes les VM sur Ceph** : après un changement des clés de Ceph, il prend chaque VM qui a un disque sur Ceph, pour qu'elle relise la nouvelle clé.

1. Cliquez **Relancer par migration** (**VM en masse**), choisissez le datacenter, puis le cas à l'étape **Options**.
2. Lisez l'aperçu : version et nœud d'arrivée de chaque VM. Armez, puis cliquez **Lancer**.

- Les VM passent une à la fois par défaut. Chacune va vers un nœud qui a le QEMU le plus récent, sans jamais dépasser la réserve de RAM, et **reste sur ce nouvel hôte**.
- Avant chaque migration, l'outil attend que Ceph soit sain, 15 minutes au plus (réglage « Relancer par migration : attente de Ceph »).
- Une VM déjà relancée est passée. Pour **Toutes les VM sur Ceph**, une relance après une opération inachevée passe aussi celles déjà faites, pendant la durée maximale d'une opération armée (24 heures par défaut).
- L'outil est refusé si Ceph est en erreur, ou pendant une maintenance, une évacuation ou un rééquilibrage. L'inverse est vrai aussi.
- Une VM qui ne migre pas à chaud (disque local, ISO locale, PCI ou USB) est marquée **à redémarrer**, et son disque local n'est jamais recopié. Une VM verrouillée est à relancer plus tard.
- Pour **Toutes les VM sur Ceph**, une telle VM évite le redémarrage si ses disques Ceph font 10 Go au plus en tout. Ils sont **déplacés sur un stockage temporaire puis remis**. Ce stockage doit être partagé, hors Ceph et présent sur tous les nœuds.
- Un disque qui ne revient pas est nommé, jamais effacé. L'aperçu suivant propose **Remettre à sa place**. Un `tpmstate` sur Ceph ne se déplace pas à chaud : il faut redémarrer la VM.

## Libérer la RAM des hôtes {#liberer-la-ram}

Une VM garde souvent de la RAM qu'elle n'utilise plus. Cet outil la rend à l'hôte, sans changer la RAM attribuée à la VM. Il est en tête de **VM en masse**, et **Libérer** apparaît sur la tuile RAM d'un nœud au-dessus de 10 Go récupérables.

1. Choisissez le datacenter et les nœuds. L'**analyse**, en lecture seule, classe les nœuds selon la RAM récupérable et coche les VM d'au moins 2 Go.

2. Armez, puis cliquez **Libérer**. L'opération traite 2 VM à la fois par nœud.

- Sous Linux, {app} vide le cache de la VM par la clé SSH du nœud, puis gonfle son ballon jusqu'à la RAM utilisée plus 10 % de marge. Sous Windows, ou avec le tag `wilco-sans-vidage`, seul le ballon est utilisé.
- Le ballon est **rendu** après 60 secondes, même en cas d'échec. La configuration de la VM ne change pas.
- **VM ignorées** donne la raison de chaque exclusion : ballooning désactivé, agent ou pilote du ballon absent ou muet, VM éteinte, modèle ou VM verrouillée.
- **Résultat** montre la RAM de chaque nœud avant et après. **Réessayer** reprend les VM partielles ou en échec.

## Changer le CPU {#changer-le-cpu}

Cet outil change le type de processeur, les cœurs ou la limite de CPU de plusieurs VM d'un datacenter d'un coup.

1. Cliquez **Changer le CPU** (VM en masse).

   ![Changer le CPU](images/outils-10.png)

2. Choisissez le **datacenter**, filtrez (**Nœud**, **Pool**, **Tag**, **Système**), puis cochez les VM.

3. Dans **Quoi changer**, réglez le **Type de CPU**, **Sockets × cœurs**, et au besoin **Limite de CPU et poids**. Chaque réglage reste sur **Ne pas changer** par défaut.

4. Choisissez **Quand l'appliquer** : **À chaud si possible, sinon au prochain redémarrage**, ou **Redémarrer maintenant**.

5. Lisez l'aperçu, armez, puis cliquez **Changer le CPU**.

- Le type et les cœurs demandent un redémarrage. La limite et le poids se règlent toujours à chaud.
- Avec le type **host**, la VM ne migre plus qu'entre des nœuds au même processeur, et la HA ne peut plus la relever sur un nœud différent. Sous Windows, tout autre type que host écarte la VBS.
- Les VM passent 2 à la fois. Le résultat dit, pour chacune, si le changement est appliqué, attend un redémarrage ou est refusé. Vous pouvez alors redémarrer celles en attente ou réessayer les échecs.

## Profils de pare-feu {#profils-de-pare-feu}

Un profil est un modèle de règles que vous posez en un geste sur une VM, un LXC, un nœud ou le datacenter. Vous verrez ici comment l'appliquer et ce qu'il change aux règles en place. La tuile est dans **VM en masse**.

1. Ouvrez un profil, ou créez-le avec **Nouveau profil**. Rien n'est écrit dans Proxmox.

2. Appliquez-le : fiche d'une VM › **Pare-feu** › **Appliquer des profils**, fiche d'un datacenter › **Pare-feu**, ou **Inventaire**, VM cochées › **Pare-feu**.

3. Lisez l'**aperçu** par cible : chaque règle est **ajoutée**, **identique**, **remplacée** ou **gardée**. Armez, puis lancez.

- Neuf **modèles livrés** couvrent les cas courants : Site web, Serveur SSH seul, Application, Bureau à distance Windows, Base de données, Ping, Serveur d'application (8080 et 8443), Sortie libre et Sortie minimale. **Restaurer les modèles** les remet.
- Un profil peut demander des **variables** au moment de l'appliquer (`{ports}`, `{source}`).
- **Seules les règles du profil sont remplacées**. Elles portent la marque `[wilco-profil:clé]` dans leur note. Les règles écrites à la main ne sont jamais touchées. **Retirer de cette VM** ne supprime que les règles de ce profil.
- Modifier un profil déjà posé met à jour toutes ses cibles, que la fenêtre liste.
- Les nouvelles règles sont posées avant le retrait des anciennes : une écriture interrompue ne laisse jamais une VM sans règles. Appliquez de nouveau le profil pour finir.
- Si quelqu'un d'autre a changé le profil depuis l'ouverture de la fenêtre, l'application et l'enregistrement sont refusés : rouvrez-la.
- Une règle qui couperait l'accès de {app} aux nœuds (8006, 22) est refusée. SSH ouvert à tous donne un avertissement. Une carte sans « Pare-feu Proxmox » est signalée, et la fenêtre propose de le cocher.
- Les profils font partie de l'export de la configuration.

## Agent invité {#agent-invite}

Sans l'agent `qemu-guest-agent`, {app} et Proxmox voient mal l'intérieur d'une VM. Cet outil liste les VM QEMU où il ne répond pas, et l'active en lot. La tuile est dans **VM en masse**.

1. Ouvrez **Agent invité**. Les VM sont en trois groupes : **Agent absent de la configuration**, **Activé mais ne répond pas**, **Arrêtée : inconnu**.

2. Cochez les VM du premier groupe, puis cliquez **Activer l'agent**.

3. Armez, puis lancez.

- L'option ne prend effet qu'**au prochain démarrage** de la VM. Arrêtez-la puis démarrez-la : un redémarrage depuis la VM ne suffit pas.
- L'agent doit ensuite être installé dans la VM. **Comment l'installer** donne la commande à copier pour chaque système présent. Sous Windows, branchez l'ISO virtio-win et lancez `virtio-win-guest-tools.exe`.
- La liste vient de la dernière lecture du [rapport Réseau](reseau.md). **Rafraîchir** la refait et **CSV** l'exporte.

## Déplacer les disques d'un stockage {#deplacer-les-disques-dun-stockage}

Cet outil sert à vider un stockage. Il déplace les disques cochés vers un autre, VM par VM, à chaud si la VM tourne. Le stockage cible doit être présent sur les nœuds concernés.

- Choisissez le datacenter, le stockage source, le stockage cible et les **Options**, puis lisez l'aperçu. Il est recalculé au lancement.
- **Supprimer le disque source après copie** est coché d'office pour libérer la place. Une VM qui a un snapshot garde sa source.

## Aligner le démarrage automatique {#aligner-le-demarrage-automatique}

Cet outil met `onboot=1` sur les VM en marche et `onboot=0` sur les VM arrêtées. Après un redémarrage du nœud, on retrouve ainsi l'état d'avant.

## Mettre les VM sous HA {#mettre-les-vm-sous-ha}

Cet outil ajoute à la HA les VM qui n'y sont pas, dans leur état actuel (`started` ou `stopped`). Celles que la HA pourra relancer ailleurs sont cochées d'office.

| VM | Dans l'aperçu |
|---|---|
| Disque sur un stockage non partagé | Exclue (« disque local sur zfs-fast »). |
| Périphérique du nœud (PCI, USB, série, disque physique) | Exclue (« PCI hostpci0 »). |
| Disque ZFS local répliqué | À cocher à la main : elle est relancée sur la cible sans les dernières écritures. |
| VM du labo (tag `labo`) | À cocher à la main. |
| ISO montée depuis un stockage local | Cochée, avec l'ISO à éjecter. |
| Template | Pas listé. |

L'outil est refusé sur un nœud seul, sur **2 nœuds sans QDevice**, ou si le QDevice est illisible. Lancez d'abord `pvecm qdevice setup <ip-du-qnetd>`.

## Corriger le type d'OS {#corriger-le-type-dos}

La tuile **Système Linux** passe en `l26` les VM Linux qui sont en `other` ou sans type. Le changement est pris en compte au prochain démarrage.

**Redémarrer les VM en marche après la correction** le fait tout de suite, mais n'est pas coché par défaut. Une VM arrêtée n'est jamais démarrée.

## Corriger le lecteur cloud-init {#corriger-le-lecteur-cloud-init}

Cet outil recrée en SCSI (q35) le lecteur cloud-init qui est en IDE. La VM est arrêtée proprement, puis redémarrée.

## Planificateur de sauvegardes {#planificateur-de-sauvegardes}

Le planificateur montre sur un agenda les sauvegardes programmées de vos datacenters. Vous y voyez celles qui se gênent, vous les décalez et vous retrouvez le résultat des passages. **Ouvrir le planificateur**, dans l'onglet Sauvegardes d'un datacenter, y mène aussi.

1. Ouvrez la tuile **Planificateur de sauvegardes**. L'onglet **Agenda** montre la semaine, avec une ligne par nuit et un bloc par passage prévu.

   ![Agenda des sauvegardes](images/outils-9.png)

2. Repérez les blocs **orange** (même destination ou même nœud au même moment) et **gris** (première fois, durée inconnue).

3. Cliquez une case vide ou un jour du mois (**Programmer ici**). La fenêtre **Nouvelle sauvegarde programmée** s'ouvre pour ce moment.

4. **Glissez un bloc** pour décaler tous ses passages, au quart d'heure près. Une fenêtre montre l'avant et l'après, puis demande l'armement.

- Modifier demande « Maintenance des nœuds » sur le datacenter. Sans ce droit, le planificateur est en lecture seule.
- **Moyenne** ou **La plus longue** règle la largeur des blocs selon la durée des passages.
- Dans l'onglet **Sauvegardes**, cochez plusieurs sauvegardes pour les activer, les désactiver ou **Changer de stockage**. Le menu **⋯** permet aussi de **Lancer maintenant**.
- L'onglet **Historique** montre les passages réels, **non lancés** et **hors planning**, avec le **Journal** de chaque nœud. Sur la page d'un passage, **Expliquer** (IA) aide à lire les erreurs.
- Un point orange sur **Fin moyenne** signale que les 3 derniers passages ont fini après l'[heure limite](parametres.md) (7 h).

### Mail de sauvegarde {#mail-de-sauvegarde}

- La [messagerie](integrations.md) envoie un mail par passage d'une sauvegarde programmée. L'objet donne le bilan (« Nocturne · Paris DC1 : 24 réussies, 3 avertissements »), et le mail liste les VM à regarder.
- Il part à chaque passage, ou seulement en cas d'avertissement, d'échec ou de passage non lancé.
- Il va aux destinataires réglés dans [Paramètres › Sauvegardes et PBS](parametres.md#sauvegardes-et-pbs), sinon à ceux de la messagerie. Une adresse qui reçoit déjà l'alerte « Passage en échec » ne le reçoit pas en double quand l'alerte dit tout.
- **Modifier le modèle** (Paramètres, « Mail de sauvegarde : modèle HTML ») ouvre le **HTML** et ses champs (`{{sauvegarde}}`, `{{bilan}}`, `{{a_regarder}}`, `{{lien}}`…), avec un aperçu sur un passage d'exemple.
- **Avec l'IA** écrit le modèle à partir de votre description. Il faut une clé d'API Claude. L'IA ne reçoit jamais de donnée de sauvegarde.

## Planificateur d'actions {#planificateur-dactions}

Une programmation enchaîne des actions sur une cible d'un datacenter, une fois ou à répéter : éteindre des VM chaque soir, par exemple. Cette section montre comment la créer, puis ce qui se passe à l'heure dite.

1. Ouvrez la tuile **Actions programmées**, puis **Nouvelle programmation**. Depuis l'**Inventaire**, cochez des VM puis **⋯** › **Programmer une action**.

2. **1 Cible** : choisissez le datacenter, puis la cible : **VM**, **Nœuds**, Cluster, **Datacenter**, serveur PBS ou hôte Docker.

3. **2 Suite d'actions** : ajoutez les actions et rangez-les. Chaque action ouvre sa fenêtre habituelle.

4. **3 Quand** : choisissez **Une fois** ou **Répéter** (chaque jour, semaine ou mois, à l'heure du serveur).

   ![Nouvelle programmation](images/outils-12.png)

5. Donnez un nom, puis cliquez **Armer et programmer**.

**La cible et les actions**

- Une programmation n'a qu'un type de cible. Les VM et les nœuds cochés restent une liste fixe. Les VM d'un nœud ou d'un datacenter sont relues à chaque passage.
- Sur des VM, vous pouvez programmer l'alimentation, une sauvegarde, un snapshot ou le retour au dernier, une mise à jour des paquets, une migration, la mise sous HA, le débranchement des cartes ou l'éjection des CD.
- Sur des nœuds, vous pouvez programmer l'alimentation, une maintenance, une évacuation, une mise à jour, le profil CPU ou la sauvegarde de leur configuration.
- Sur un datacenter, vous pouvez sauvegarder toutes les VM, scanner les failles, détecter les services, vérifier les droits du jeton ou aligner les versions de Ceph. PBS et Docker proposent les actions de leurs pages.
- **Déplacer les disques** envoie tous les disques déplaçables de chaque VM vers le stockage choisi. Les anciens volumes sont gardés.
- Un **compte limité** à des pools ou à des VM ne peut viser que ses VM, avec les actions qu'il y tient. Il ne voit que les programmations de ses VM.

**À l'heure dite**

- L'**armement** se donne une seule fois, en enregistrant. Il est revérifié à chaque passage et n'ouvre que celui-ci : ni vous ni vos autres tâches n'êtes armés. **Désarmer** ne l'arrête pas.
- Changer la cible, les actions ou l'heure redemande l'armement. Changer seulement le nom, désactiver ou supprimer ne le demande pas.
- Si l'accord ne vaut plus (programmation reprise par quelqu'un d'autre, importée ou modifiée hors de {app}), rien ne part. La programmation passe en pause et la cloche le dit : ouvrez-la et enregistrez-la avec votre accord. Elle reprend à sa prochaine heure, jamais pour une heure passée.
- Une programmation que vous avez **mise en pause** vous-même le reste quand vous l'enregistrez : **Reprendre** la relance.
- Avec l'**armement de la prod par passkey**, la signature vaut aussi pour tous les passages. Elle s'arrête si la passkey est retirée, si votre compte est désactivé ou si un droit vous est retiré.
- Derrière un **connecteur distant**, la signature a une fin : 365 jours et 100 passages au plus. La cloche prévient 7 jours ou 10 passages avant.
- Un passage est une opération, avec 4 VM à la fois par défaut (réglage « Actions programmées : VM menées en même temps »). Une action en échec n'arrête que la VM concernée.
- Une programmation ne tourne jamais deux fois en même temps. Si le passage précédent n'est pas fini, le nouveau est refusé, à l'heure dite comme à la main. Le passage de l'heure dite l'est aussi si un autre s'est terminé depuis cette heure.
- **Revenir au dernier snapshot** vise le dernier de chaque VM au lancement. Un snapshot pris pendant le passage n'est jamais choisi.
- Une VM supprimée ou remplacée depuis est ignorée. Une programmation qui n'a plus aucune VM est désactivée, jamais supprimée.
- Une programmation faite par une **clé API ou MCP** dépend de cette clé. Si elle est révoquée, ou n'ouvre plus l'action ou la cible, rien n'est lancé et son auteur est prévenu dans la cloche.

**Liste** et **Agenda** montrent les mêmes programmations, avec les maintenances et les évacuations programmées. Le menu **⋯** permet de les modifier, de les exécuter maintenant, de les mettre en pause ou de les supprimer. Les réglages sont dans Paramètres › Opérations.

## Configurer Ceph {#configurer-ceph}

Cette page installe Ceph sur les nœuds d'un datacenter et le configure, des moniteurs jusqu'au premier pool. En tête, le **contrôle de cohérence** montre chaque écart de configuration avec son bouton de réparation ([Ceph](ceph.md#config-incoherente)).

1. Ouvrez **Configurer Ceph**, puis choisissez le datacenter.

2. Cochez ce qui doit être fait sur chaque nœud : **Installer**, **Moniteur** et **Manager** (3 proposés), **Disques**, **Réseau Ceph** (facultatif), **Créer un pool et son stockage**. Chaque disque coché devient un OSD et il est **effacé**.

3. Armez, puis cliquez **Configurer Ceph**. Une opération suit chaque étape.

- Il faut le droit « Maintenance des nœuds ». Une seule opération Ceph tourne à la fois par datacenter.
- Proxmox réserve l'installation et la création d'OSD à root@pam. Avec un jeton, l'étape devient une action manuelle : copiez la commande, et l'étape se valide seule dès que Ceph est installé.
- Tout est coché d'office, donc vérifiez les disques. Ceux déjà utilisés, ou vus sur plusieurs nœuds, ne sont jamais proposés. Un **OSD orphelin** est proposé « à effacer puis OSD », mais jamais coché d'office.
- Le pool est coché d'office si le cluster n'en a aucun. Il a autant de copies que de nœuds portant des OSD, 3 au plus (`min_size` 2, ou 1 avec un seul nœud).

## Redémarrer Ceph sur un nœud {#redemarrer-ceph-noeud}

Dans Outils › Ceph, cette action redémarre un par un les démons Ceph d'un nœud. Chacun attend que Ceph accepte son arrêt, et le MDS actif passe d'abord la main à un secours ([Ceph](ceph.md#redemarrer-ceph)).

## Gestes de la page Ceph {#gestes-ceph}

La tuile **Ceph** est l'entrée commune de toutes les actions sur Ceph. Elle demande le datacenter, puis l'action, et **Continuer** ouvre la bonne fenêtre ou la bonne page. Une action que vous ne pouvez pas lancer est grisée, avec la raison.

Cinq actions ouvrent la [page Ceph](ceph.md) du datacenter, au bon endroit :

- **Réparer / cohérence** contrôle et répare la configuration de Ceph, ou un PG.
- **Pause** pose `noout` et `norebalance`, ou les retire si Ceph est déjà en pause.
- **OSD** agit sur un OSD par sa ligne, ou sur plusieurs disques d'un coup.
- **Pools et quotas** ouvre l'onglet Pools.
- **Faire de la place** ouvre la fenêtre [du même nom](ceph.md#faire-de-la-place).

Il faut « Maintenance des nœuds » sur le datacenter. La recherche (Ctrl+K) trouve aussi chaque action par son nom.

## Optimisations {#optimisations}

Ces deux réglages des nœuds passent par la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance). Ils demandent « Maintenance des nœuds » sur le datacenter et l'armement.

- **Profil CPU des hôtes** montre le governor de chaque nœud, **En place** et **Voulu**. **Appliquer** le règle sur tous les cœurs et le garde au redémarrage. Un nœud sans cpufreq n'est pas réglable.
- Le profil voulu est « performance » d'office (`optimisations.governor.defaut` dans les [Paramètres](parametres.md)). Vous pouvez en choisir un autre par nœud, et **Revenir au paramètre** rétablit le réglage commun ([Santé](sante.md#optimisations)).
- **Bandeau d'abonnement** retire le message « pas d'abonnement » de l'interface d'un nœud ou d'un PBS, après une copie de `proxmoxlib.js`. Il est retiré de nouveau après chaque mise à jour lancée depuis {app}. S'il s'affiche encore, videz le cache du navigateur.

## Zone dangereuse {#zone-dangereuse}

Cette zone, en rouge en bas de la page, réunit les gestes définitifs. Ils demandent le droit « Maintenance des nœuds ».

### Retirer un nœud du cluster {#retirer-un-noeud}

Le nœud quitte le cluster pour de bon. Pour revenir, il doit être réinstallé. Pour un arrêt de quelques heures, utilisez la [maintenance](#maintenance-dun-noeud).

1. Cliquez **Retirer un nœud du cluster** (ou **⋯ › Retirer du cluster** sur la fiche du nœud), puis choisissez le datacenter et le **nœud à retirer**.

2. Lisez ce qui sera fait, dans l'ordre, pour ce nœud.

   ![Retirer un nœud](images/outils-11.png)

3. Tapez le nom du nœud, armez, puis cliquez le bouton rouge **Retirer <nœud>**.

| Étape | Ce qui est fait |
|---|---|
| Sortir le nœud de la HA | Le nœud quitte d'abord les groupes HA et les règles d'affinité, sinon la HA y ramènerait ses VM. |
| Déplacer les VM (nœud en ligne) | Chaque VM et conteneur, templates compris, migre vers un autre nœud. Les disques locaux vont sur un stockage partagé. Le nœud doit ensuite être vide. |
| Reprendre les VM (nœud mort) | Une VM dont tous les disques sont sur un stockage partagé passe, arrêtée, sur le nœud en ligne le plus libre. |
| VM perdues (nœud mort) | Les VM sur disque local sans copie répliquée sont nommées **avant** de lancer. Elles sortent de la HA et leur configuration est supprimée. |
| Vider Ceph | Les OSD sortent, le rééquilibrage est attendu, puis ils sont arrêtés et purgés. Le moniteur, le manager et le MDS sont retirés. C'est refusé si moins de la moitié des moniteurs restait en quorum, ou si le nœud en ligne porte le seul manager ou le seul MDS en service d'un CephFS. |
| Nettoyer la config | Le nœud est retiré de `storage.cfg`, avec les stockages limités à lui seul. Ses réplications sont supprimées. |
| Éteindre (nœud en ligne) | L'arrêt est demandé, puis attendu. |
| `pvecm delnode` | Lancé depuis un autre nœud en ligne, par la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance). |
| Effacer ses traces | `/etc/pve/nodes/<nœud>`, ses clés dans `known_hosts` et son bucket CRUSH vide sont supprimés. |

- L'opération **s'arrête à la première erreur**. Tout est relu au clic, puis au début de chaque étape.
- Le retrait est refusé si le quorum serait perdu, si Ceph serait trop petit sans ses OSD, ou si Ceph ou les VM du nœud mort sont illisibles.
- Un nœud mort qui **répond encore** (ping, port 8006 ou 22, ou carte de gestion qui ne le dit pas éteint) n'est pas retiré : ses VM y tournent peut-être, et les relancer ailleurs abîmerait leurs disques. Vérifié avant de lancer, avant de reprendre les VM et avant `pvecm delnode`. Si aucune carte de gestion ne le dit éteint, le plan le signale et vous demande de confirmer que vous l'avez vérifié : un nœud coupé du réseau est aussi muet qu'un nœud éteint.
- Une VM arrivée sur le nœud en ligne pendant le retrait l'arrête avant de vider Ceph et avant d'éteindre le nœud ; elle est nommée.
- Il est aussi refusé si aucun nœud n'est joint par la clé SSH, si le nom tapé est faux, si le datacenter n'est pas armé, ou si une autre opération est en cours.
