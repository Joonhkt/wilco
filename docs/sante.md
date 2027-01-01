# Santé

La Santé rassemble ce qui demande un regard, sur **tous** vos datacenters et serveurs PBS. Chaque point dit ce qui ne va pas et où, puis mène au geste qui le règle. Vous trouverez aussi ici la liste de tout ce qui est vérifié, avec chaque seuil.

![Santé](images/page-sante.png)

## En résumé {#en-resume}

- **[Traiter un point](#gestes)** : lancer le geste qui le règle, depuis son bouton.
- **[Comprendre une alerte](#expliquer)** : demander à l'IA ce qu'elle veut dire et que faire.
- **[Ignorer une alerte](#ignorer-une-alerte)** : sortir des compteurs ce que vous assumez, pour un temps ou partout.
- **[Régler les vérifications](#parametres)** : changer les seuils, l'heure et les gestes faits seuls.
- **[Voir ce qui est vérifié](#ce-qui-est-verifie)** : retrouver chaque règle, son seuil et sa solution.
- **[Trouver une piste](#traiter-un-point)** : savoir quoi faire, point par point.

## Les étapes {#etapes}

Ces étapes vont du premier coup d'œil au point réglé, ou ignoré si vous l'assumez.

1. Ouvrez **Santé**, puis lisez **À traiter d'abord** : les trois points les plus graves, la production en tête.

   ![À traiter d'abord](images/sante-2.png)

2. Plus bas, chaque datacenter et chaque PBS a son anneau, avec ses **points à voir**.

   ![Les anneaux de la Santé](images/sante-1.png)

3. Cliquez le **titre** d'un point pour son détail : le texte entier et tous les objets touchés.

   ![Détail d'un point](images/sante-3.png)

4. Cliquez le **bouton du geste** (par exemple **Relancer le service**) : une fenêtre dit la cible, demande l'armement, puis agit.

   ![Bouton du geste](images/sante-4.png)

5. Pour un point connu et assumé, cliquez **Ignorer**, puis choisissez la **raison**, la **durée** et la **portée** (cette alerte, ou ce type de vérification partout).

   ![Ignorer une alerte](images/sante-5.png)

6. Pour revérifier tout de suite, cliquez **Relancer les vérifications** : le point disparaît s'il est réglé.

   ![Relancer les vérifications](images/sante-6.png)

## Bon à savoir {#bon-a-savoir}

- Ouvrir la page ne lance rien : elle montre le dernier résultat.
- Un point sans geste direct a **Pourquoi** (ou **Expliquer** si l'IA n'est pas réglée), et une piste dans [Traiter un point](#traiter-un-point).
- Chaque vérification et son seuil sont dans [Ce qui est vérifié](#ce-qui-est-verifie).

## Quand les vérifications tournent

Les vérifications tournent seules, et vous pouvez aussi les lancer. Ce tableau dit ce qui les déclenche. Une seule tourne à la fois : une demande rejoint celle qui est en cours.

| Quand | Quoi |
|---|---|
| **Au démarrage** de l'API, **à l'ajout** d'un datacenter ou d'un PBS | Tout au démarrage (« Vérifier au démarrage »), son bloc seul à l'ajout. |
| **Toutes les 24 h**, depuis le début de la dernière vérification complète | Tout est vérifié. Avec « Heure de la vérification » (`sante.heure`, HH:MM, heure du serveur, [Paramètres](parametres.md)), une vérification part aussi chaque jour à cette heure. « Prochaine » la montre. |
| **À la demande** | **Relancer les vérifications** pour tout, le bouton rond d'un bloc pour lui seul. |
| **Après une maintenance** d'un nœud ou du cluster | Le bloc de son datacenter. |
| **Après un geste** qui change ce qui est vérifié (verrou retiré, nœud ajouté ou retiré, VM supprimée, script de la clé SSH mis à jour, certificats renouvelés, sauvegarde modifiée, pause Ceph finie, profil CPU appliqué, Évacuer, Ramener, Rééquilibrer, geste sur un OSD) | Le datacenter touché, en fond. L'échéance des 24 h ne bouge pas. |

Le haut de la page montre la fin et la durée de la dernière vérification, la prochaine échéance et l'avancement. Un clic sur l'un des **trois compteurs** filtre sur sa gravité, comme l'adresse `/health?severity=critical|warning|info`.

## Lire la page

La page a deux vues : la synthèse pour voir d'abord le plus grave, la liste pour tout parcourir. Ce que vous y voyez dépend de vos droits ([Droits](droits.md)).

- Avec un périmètre restreint, vous voyez les datacenters que vous lisez en entier, et les PBS si vous les lisez. L'adresse `/health?dc=…` ouvre un seul bloc.
- Avec un compte limité à des pools ou à des VM, vous voyez seulement les points de **vos** VM : sauvegardes, snapshots, verrou, HA, réplication, QEMU, disques hors sauvegarde et RAM gonflée. Aucun point de nœud, de stockage, de Ceph ou du cluster ne s'affiche.
- Ce même compte n'a ni « Régler », ni **Relancer les vérifications**, ni l'historique, car ils demandent le datacenter entier. « VM sur un ancien QEMU » y est toujours une information, avec un lien vers l'Inventaire.
- Un administrateur voit aussi, tant que la production s'arme avec un code, une invitation à utiliser une passkey. Ce n'est pas un point : rien n'est compté ni bloqué ([Paramètres](parametres.md)).

### Vue synthèse

- Un **anneau** répartit les points par gravité. Au centre, les **points à voir** comptent les alertes et les avertissements, comme la carte et la fiche du datacenter. « Vérification impossible » veut dire que le serveur n'a pas pu être lu.
- Un clic sur l'anneau ouvre sa liste, et le bouton rond le revérifie.
- Chaque point de **À traiter d'abord** porte son bouton (ou **Sélectionner ces VM**), **Expliquer** et **Ignorer**.
- Si vous suivez les clients, une ligne **Clients** compte les alertes et les clients en incident. **Voir les alertes** mène à Clients › Alertes.

### Vue liste

- Vous pouvez **filtrer** par gravité, famille ou bloc, et chercher un texte ou un nom de VM. Les **Ignorées** suivent les mêmes filtres.
- Le titre d'un point ouvre son **détail**, et la flèche à droite ouvre la page concernée. Chaque **pastille** ouvre la fiche d'une VM, d'un nœud ou d'une tâche.
- Le terme technique (N+1, PRA, noout, ACME, empreinte) est dans une pastille, et la commande est repliée. Un point matériel ajoute « Côté matériel : … » (câble, baie, voyant).
- **Non faites** liste ce qui n'a pas pu être vérifié, et pourquoi. Une lecture refusée n'est jamais une anomalie.
- **Dernières vérifications** garde les 50 dernières.

### Points de même type {#points-de-meme-type}

- Plusieurs points de la même vérification, de même gravité et du même bloc forment **une seule ligne**. Un clic la déplie, et chaque point garde son geste, son **Ignorer** et son lien.
- Les compteurs, les anneaux et les « points à voir » comptent toujours les points un à un.
- **Maintenance de tout le datacenter** apparaît quand une maintenance règle ces points : mises à jour en attente, redémarrage à prévoir, anciens noyaux ou place de /boot. Il ouvre l'assistant « Tout le cluster », qui passe les nœuds un par un. Il faut le droit de maintenance sur ce datacenter.

### Les gestes d'un point {#gestes}

Quand {app} sait régler un point, un bouton **au verbe du geste** ouvre la fenêtre habituelle, avec la cible et l'armement. La vérification est relancée après le geste. Le bouton est masqué si vous n'avez pas le droit, et en « voir comme ».

| Bouton | Pour |
|---|---|
| **Ajouter à une tâche de sauvegarde**, puis **Sauvegarder maintenant** (si toutes les VM sont déjà dans une tâche) | VM sans sauvegarde. Une VM ouvre sa fenêtre Sauvegarder, plusieurs ouvrent l'inventaire, VM cochées. |
| **Mettre à jour** / **Mettre à jour le script** | Script de la clé SSH trop ancien |
| **Vérifier les droits** | Jeton d'un datacenter ou d'un PBS |
| **Renouveler le certificat** | Fenêtre du nœud |
| **Mettre à jour les dépôts / l'heure / le DNS** | Configurer l'hôte du nœud |
| **Nettoyer les événements**, **Terminer la maintenance Ceph** | Page Ceph (flags `noout`, `norebalance`) |
| **Mettre à jour le nœud**, **Maintenance** | Assistant de maintenance (« Mettre à jour » ou « Redémarrer » choisi d'avance) |
| **Réactiver la tâche** | Onglet Sauvegardes |
| **Déverrouiller la VM**, **Renommer la VM** | Fiche de la VM |
| **Nettoyer le datastore**, **Purger le datastore** | Fiche du PBS (purge puis GC) |
| **Déplacer les disques** | Outil |
| **Rééquilibrer la RAM**, **Mettre à jour le profil CPU** | Outils, sur le datacenter du point |
| **Réduire la RAM** | RAM attribuée d'un nœud. Pour chaque VM en marche, la fenêtre propose le pic de RAM sur 30 jours plus une marge, au Go près (`sante.ram-reduite.marge`, `sante.ram-reduite.jours`). Sans ballon, la nouvelle RAM compte après un redémarrage, jamais choisi d'office. |
| **Plafonner les E/S**, **Retirer le plafond** | Attente d'E/S. Pour les VM qui lisent et écrivent le plus sur 1 h, la fenêtre propose un plafond à `sante.plafond-es.part` du débit moyen, sans redémarrage. Un conteneur ne se plafonne pas. |
| **Répliquer vers un autre nœud** | « VM non relogeables ». Vous choisissez un nœud cible au même stockage ZFS et la fréquence. Les VM en ZFS sont cochées et ne bougent pas. |
| **Relancer la migration** | « Tâches en échec ». La cible et le mode viennent du journal et se modifient. |
| **Allumer**, **Relancer le service** | « Serveur PBS injoignable » |
| **Imposer la 2FA au domaine** | Comptes Proxmox sans second facteur. Tous les comptes du domaine choisi devront en avoir un. Vous pouvez cocher les comptes jamais connectés pour les désactiver. Réservé aux Admin infra, avec l'armement. |
| **Ajouter le nœud au stockage** | Stockage de fleecing absent d'un nœud. Il est gardé et ajouté aux nœuds qui ne le voient pas. |

- Réduire la RAM et plafonner les E/S demandent le droit de configurer une VM. La réplication et les gestes PBS demandent la maintenance des nœuds, et une migration le droit de migrer.
- Sans geste direct, **Régler** cherche la cause, dit en une ligne pourquoi le point compte, puis propose le geste que {app} fait lui-même.
- **Migrer la VM** demande le stockage d'arrivée si un disque local est sur un stockage absent du nœud cible. Il est pris d'office s'il n'y en a qu'un.

### Sélectionner ces VM et Expliquer

**Sélectionner ces VM** ouvre l'[inventaire](inventaire.md) avec ces VM **cochées**, prêtes pour une action groupée.

![Sélection des VM depuis la page Santé](images/inventaire-selection.png)

### Expliquer avec l'IA {#expliquer}

**Expliquer** demande à l'IA (Claude) ce que veut dire l'alerte, sa cause probable et que faire. Aucune adresse IP, aucun nom et aucun secret ne sont envoyés.

- Il faut une [clé d'API](parametres.md#sante). Le bouton est aussi sous chaque journal, et **Expliquer l'échec** sur une opération.
- Sur une VM, l'IA peut proposer un geste : démarrer, éteindre, forcer l'arrêt, redémarrer ou débloquer. Le bouton **Solution : Forcer l'arrêt**, par exemple, ouvre la confirmation habituelle, avec l'armement. Il est masqué sans le droit.
- **Ça ne marche pas** demande d'autres solutions et ajoute une console de la VM, ou le shell du nœud. Les droits et l'armement sont ceux de la console.
- **Coller la commande** la tape sans Entrée : vous la relisez et la lancez vous-même. Si la VM n'a pas de terminal texte, la commande se copie.

## Gatus injoignable

Ce point apparaît quand le connecteur Gatus est réglé mais que son API ne répond pas. Il donne l'erreur et mène à [Intégrations](integrations.md). Seules les lectures sont suspendues, avec une relecture toutes les 30 s au plus (paramètre « Relecture des sondes Gatus »).

## Ignorer une alerte {#ignorer-une-alerte}

Vous pouvez écarter une alerte connue et assumée. Elle sort de tous les compteurs tant que votre décision tient, sur la Santé comme sur le dashboard et les Datacenters.

- **La raison** est *Faux positif*, *Risque accepté*, *Prévu*, *Sans objet ici* ou *Réglé*. Un risque accepté demande un **commentaire**.
- *Réglé* n'a ni durée ni portée : une vérification part aussitôt, et l'alerte revient si le problème est encore là.
- **La durée** est de 7, 30 ou 90 jours, ou *Jusqu'à nouvel ordre*. **La portée** est *cette alerte* ou, pour un administrateur, *ce type de vérification partout*.
- L'alerte **revient** à l'échéance, ou avant si elle **s'aggrave** : gravité plus haute ou, pour *cette alerte*, nouvel élément touché. Un chiffre qui change ne compte pas : « RAM à 85 % » puis « 87 % » reste la même alerte.
- Pour « RAM promise », la décision prend fin quand la RAM promise repasse sous le seuil.
- Il faut le droit *Maintenance des nœuds* sur le datacenter, ou sur « tout » pour un PBS. L'audit garde chaque décision (*HealthIgnore*, *HealthReactivate*).

### Revoir ses décisions {#revoir-ses-decisions}

- **Ignorées · n** dit qui a ignoré, quand, pourquoi et jusqu'à quand. **Réactiver** remet l'alerte dans les compteurs.
- Une règle « Jusqu'à nouvel ordre » de 14 jours ou plus montre son âge et **Revoir**. L'alerte compte alors de nouveau, pour voir si la règle est toujours justifiée.
- Un risque accepté sur la Capacité en cas de panne porte « vaut pour la Capacité en cas de panne ».
- Une alerte Ceph ignorée reste affichée sur la [page Ceph](ceph.md#statut-et-alertes) : « Alerte ignorée depuis le …, par … », avec **Voir la règle**.

## Paramètres

Ces réglages fixent les seuils et le rythme des vérifications. Ils sont dans le groupe Santé des [Paramètres](parametres.md), et un changement vaut à la prochaine vérification.

**Gestes sûrs faits seuls** (activé par défaut) laisse {app} relancer seul une réplication, un job PBS ou un nettoyage, car ces gestes sont sûrs et réversibles.

- Ils ne partent seuls qu'en Test. En Production, vous les lancez depuis la Santé.
- Chacun part une fois par point et par **Fenêtre des gestes sûrs** (24 h), avec un compte rendu (notification et journal).
- Une suppression n'est jamais faite seule.

| Paramètre | Défaut |
|---|---|
| Intervalle des vérifications automatiques | 24 h |
| Heure de la vérification (HH:MM, heure du serveur) | Vide (seulement l'intervalle) |
| Vérifier au démarrage | Activé |
| Vérifications gardées dans l'historique | 50 |
| Points « À traiter d'abord » / pastilles par point | 3 / 3 |
| Signaler les nouveaux points critiques (mail aux administrateurs, Teams) | Désactivé |
| Base du calcul N+1 | Empreinte sur l'hôte |
| Stockage rempli : avertissement / critique | 85 / 95 % |
| RAM / CPU d'un nœud | 80 / 90 % |
| RAM attribuée d'un nœud | 100 % |
| RAM non récupérable d'un nœud | 2 Go |
| Attente E/S d'un nœud (moyenne sur 1 h) | 20 % |
| Pics des nœuds (CPU, RAM, disque système) sur la période | Activé, 90 %, 24 h |
| Écart de RAM entre nœuds | 10 points |
| Âge maximal de la dernière sauvegarde | 7 jours |
| Compte sans 2FA inactif après | 90 jours |
| Certificat d'un nœud ou de l'interface : avertissement / critique | 30 / 7 jours |
| PBS bientôt plein | 14 jours |
| Tâches en échec : période regardée | 24 h |
| Délai de lecture d'un stockage de sauvegarde | 120 s |
| Réplication en retard | 24 h |
| Abonnement Proxmox : avertissement | 30 jours |
| Swap d'un nœud | 20 % |
| Écart d'horloge d'un nœud | 5 s |
| Écart d'horloge d'un nœud, seuil Ceph | 50 ms |
| Usure d'un SSD : avertissement / critique | 20 / 10 % |
| Métadonnées LVM-thin : avertissement / critique | 75 / 90 % |
| Capacité brute de Ceph : avertissement / critique | 75 / 85 % |
| Quota d'un pool Ceph : avertissement | 80 % |
| Éléments listés par point / lignes d'une alerte Ceph | 50 / 5 |
| RAM réduite : marge sur le pic | 40 % |
| RAM réduite : jours de mesures requis | 30 j |
| Plafond d'E/S : part du débit moyen | 70 % |
| Délai de réponse d'un nœud d'entrée | 10 s |
| Ignorer une alerte : durées proposées | 7 / 30 / 90 jours |

## Pour les autres écrans et l'automatisation

L'API sert le dernier résultat à vos écrans et à vos scripts. Un appelant restreint ne voit que ses blocs.

- **Lire**, sans relancer : `GET /api/health`, `/api/health/summary`, `/api/health/status` et `/api/health/history`.
- **Relancer** : `POST /api/health/refresh` pour tout, ou `POST /api/health/{datacenter ou PBS}/refresh` pour un bloc.
- **Gérer les décisions** : `GET` et `POST /api/health/decisions` (`key`, `reason`, `comment`, `days`, `scope`), puis `DELETE /api/health/decisions/{id}`.

## Ce qui est vérifié

Ces tableaux listent chaque vérification, par famille, avec son seuil et le geste qui la règle. « Rien » veut dire qu'aucun point ne s'affiche. Un point qui concerne toute l'application n'apparaît qu'une fois, avec le premier bloc.

### Datacenters et nœuds {#datacenters-et-noeuds}

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Datacenter injoignable | Aucune URL ne répond : « X injoignable depuis <heure> », à la première vérification qui l'a vu. La Santé se relance dès que la pastille de connexion passe au rouge, et dès que le datacenter répond de nouveau. Les points d'avant restent, avec « Données du <heure> », et leurs gestes sont suspendus. | Critique | Fiche du datacenter | **Allumer** teste le ping, le port 8006 et l'IPMI de chaque nœud d'entrée. Le diagnostic dit lequel est éteint, sans pveproxy ou figé, et allume les nœuds éteints par l'IPMI. |
| Nœud d'entrée injoignable | Une [URL de secours](premiers-pas.md#url-de-secours) muette en **10 s** alors que le datacenter répond. | Avertissement | Fiche du datacenter | **Mettre en pause l'URL** (l'alerte revient si le nœud reste muet), ou **Passer sur l'URL de secours** si la principale est morte |
| Une seule porte d'entrée | Le cluster a plusieurs nœuds, mais ni [URL de secours](premiers-pas.md#url-de-secours) ni CA ou empreinte épinglée, qui feraient passer {app} par un autre nœud. Si le nœud d'entrée redémarre (maintenance), {app} perd l'accès. | Information | Fiche du datacenter | Ajouter l'URL d'un autre nœud en URL de secours (l'aperçu de la maintenance le propose aussi, URL déjà remplie) |
| Quorum perdu | Le cluster n'a plus le quorum. | Critique | Fiche du datacenter | **Rallumer les nœuds** (par l'IPMI) |
| Cluster à 2 nœuds sans QDevice | Perdre un nœud ferait perdre le quorum. | Avertissement | Fiche du datacenter | **Ajouter un QDevice** |
| QDevice injoignable | Cluster à 2 nœuds dont le QDevice ne répond pas ; illisible : « Vérifications non faites ». | Avertissement | Fiche du datacenter | **Relancer le QDevice** (diagnostic) |
| Corosync : un seul lien | Cluster d'au moins **2** nœuds avec **1** seul lien corosync (`/cluster/config/nodes`). Liste illisible (droit `Sys.Audit` sur `/`) : rien. | Avertissement | Fiche du datacenter | **Ajouter le lien** |
| Corosync : lien absent d'un nœud | Un nœud n'a pas un lien que les autres déclarent (`ring1_addr`…) : pas de secours si son lien tombe. | Avertissement | Onglet Réseau du nœud | **Ajouter le lien** |
| Corosync : lien coupé sur un nœud | Un lien déclaré est `disconnected` vers un nœud en ligne (lu par la clé SSH). Le point dit le nœud et le n° du lien. Script trop ancien ou clé absente : rien. | Avertissement | Onglet Réseau du nœud | **Relancer corosync** (clé SSH, armé), sur le seul nœud dont le lien est coupé |
| Nœud hors ligne | Nœud absent ou `offline`. | Critique | [Fiche du nœud](datacenters.md) | **Allumer** (par l'IPMI). Allumé selon l'IPMI mais muet, sans VM en marche visible : **Redémarrer par l'IPMI**. Les VM du nœud tombent. |
| Certificat de l'IPMI changé | L'IPMI présente un autre certificat que celui du premier contact. La connexion est refusée avant le mot de passe, et auditée. | Critique | [Fiche du nœud](datacenters.md) | **Accepter le nouveau certificat** (admin infra, armement) |
| Carte de gestion injoignable | La lecture de l'alimentation par la carte enregistrée (iDRAC, iLO, IPMI) échoue : mot de passe changé, câble, adresse. Une carte au certificat changé a son propre point. | Avertissement | [Fiche du nœud](datacenters.md) | Matériel, puis **Tester** ; **Expliquer** seul : une carte muette ne reçoit aucun ordre |
| RAM d'un nœud | RAM utilisée **≥ 80 %** (avertissement) ou **≥ 95 %** (critique). Un datacenter peut avoir ses propres seuils (son formulaire). Aucune VM n'est placée au-delà de l'avertissement. | Avertissement, critique | [Fiche du nœud](datacenters.md) | **Migrer la VM** la plus gourmande, sinon la suivante qui a la place. Aucune n'a de place : **Libérer la RAM** (outil Libérer la RAM des hôtes, sur ce nœud). |
| RAM attribuée d'un nœud | RAM configurée des VM en marche **> 100 %** de la RAM du nœud (« RAM promise N % »). Avec un seuil réglé plus bas : « au-delà du seuil de N % ». Les plus grosses VM sont listées. | Avertissement | [Fiche du nœud](datacenters.md) | Rééquilibrer la RAM |
| RAM non récupérable d'un nœud | Le ballon de VM QEMU en marche ne peut rien rendre (désactivé, sans mémoire minimale, pilote absent), et leur **RAM récupérable estimée** (allouée − (utilisée + 512 Mo)) dépasse **2 Go** par nœud. La RAM n'est rendue que peu à peu, quand l'hôte dépasse environ 80 %. Une VM sans pilote porte le lien des pilotes VirtIO. | Information | [Fiche du nœud](datacenters.md) | Activer la RAM dynamique |
| Ballon resté gonflé | « Libérer la RAM » a gonflé le ballon d'une VM sans le rendre (API redémarrée, ou armement perdu pendant le rendu). Une VM arrêtée, supprimée ou renommée depuis est oubliée. | Avertissement | [Libérer la RAM](outils.md) | **Rendre les ballons** rend à chaque VM sa RAM attribuée, avec l'armement. Il faut le droit de lancer les outils. |
| CPU d'un nœud | CPU **≥ 90 %**. | Avertissement | [Fiche du nœud](datacenters.md) | **Migrer la VM** |
| Attente E/S d'un nœud | Attente E/S moyenne de la dernière heure **≥ 20 %** (historique `rrddata` « hour »). Illisible : « Vérifications non faites ». | Avertissement | [Fiche du nœud](datacenters.md) | **Migrer la VM** qui lit et écrit le plus. Sur un stockage partagé, migrer ne soulage pas le disque : diagnostic seul. De même si aucune VM n'est en cause, car la cause est alors sur l'hôte. |
| Swap d'un nœud | Swap utilisé à **20 % ou plus** au dernier point de l'historique `rrddata` « hour ». | Avertissement | [Fiche du nœud](datacenters.md) | **Rééquilibrer la RAM** |
| Pic d'un nœud sur la période | CPU, RAM ou disque système **≥ 90 %** au moins une fois sur **24 h**, même redescendu. | Avertissement | [Fiche du nœud](datacenters.md) | **Migrer la VM**. Aucune VM n'a de place ailleurs : **Libérer la RAM** pour la RAM, **Migrer la VM** grisé avec la raison pour le CPU. Disque système : **Libérer le disque système** réduit le journal et retire le cache apt et les paquets inutiles (clé SSH, armé). |
| Plus de place pour un nouveau noyau | Moins de **150 Mo** libres sur /boot ou sur une partition EFI suivie par proxmox-boot-tool, ou moins que la taille d'un noyau + 20 %. Critique sous la moitié de cette place. Lu chaque heure par la clé SSH de maintenance. | Avertissement, critique | [Fiche du nœud](datacenters.md) | **Purger les anciens noyaux** (armé) garde le noyau en cours, le plus récent, celui épinglé et ceux qu'un paquet installé exige. Les paquets des anciennes séries partent avec leurs noyaux. Si apt veut toucher à un autre paquet, rien n'est purgé. |
| Noyaux installés | Plus de **3** noyaux installés sur un nœud. | Information | [Fiche du nœud](datacenters.md) | **Purger les anciens noyaux** |
| ARC ZFS trop gros | Le cache ZFS (ARC) d'un nœud et son maximum permis (`c_max`) dépassent **25 %** de sa RAM, et ce maximum est plus grand que celui proposé. La proposition est le plus grand de **2 Go + 1 Go par To** de pool ZFS (plancher de Proxmox) et de **10 %** de la RAM (**16 Go** au plus). Elle reste sous le seuil, sauf si le plancher est plus haut. Lu chaque heure par la clé SSH de maintenance. Module zfs absent, taille des pools illisible ou script trop ancien : rien. | Avertissement | [Fiche du nœud](datacenters.md) | **Réduire l'ARC ZFS** (armé) pose le maximum tout de suite, puis l'ARC redescend peu à peu. La valeur se modifie, en Go entiers, entre le plancher et le maximum en vigueur, qu'elle ne relève jamais. Si ZFS l'ignore, rien n'est gardé. Sinon, elle est gardée dans `/etc/modprobe.d/zfs.conf` (copie d'avant en `.wilco-bak`), et un `zfs_arc_max` d'un autre fichier est mis en commentaire. Avec la racine sur ZFS, l'initramfs est refait : refusé pendant apt, dpkg ou un autre initramfs, bloqué si /boot ou une partition EFI n'a plus la place d'un noyau (purgez d'abord). |
| Statistiques des nœuds illisibles | Un nœud en ligne n'a **ni** CPU **ni** RAM, car le jeton n'a pas `Sys.Audit` sur `/nodes/<nœud>`. Le N+1 n'est pas calculé tant que ce point est là. | Avertissement | [Vérifier les droits](premiers-pas.md#verifier-les-droits) | **Vérifier les droits** (carte du datacenter) montre chaque nœud masqué. |
| Droit SDN.Audit manquant | Le jeton n'a pas `SDN.Audit` sur `/sdn/zones` : Proxmox rend des zones et des VNets vides, sans erreur. Avertissement si le SDN se voit sur le premier nœud en ligne, information sinon. Droits illisibles : rien. | Avertissement / Information | Onglet SDN du datacenter | Vérifier les droits |
| Changements SDN non appliqués | Zones, VNets ou sous-réseaux SDN enregistrés mais pas appliqués depuis plus de **24 h** (paramètre « SDN : changements non appliqués signalés après »). Un redémarrage de {app} recommence le délai. Lecture impossible : rien. | Avertissement | Onglet SDN du datacenter | **Appliquer le SDN** ouvre l'onglet SDN et sa fenêtre Appliquer. |
| Redémarrage requis | Noyau installé plus récent que celui en cours. | Avertissement | Onglet Mises à jour du nœud | **Maintenance** ouvre l'assistant de ce nœud, « Redémarrer » choisi d'avance : évacuer, redémarrer, retour, réintégrer. Avec des mises à jour en attente, il propose « Mettre à jour puis redémarrer ». |
| Mises à jour en attente | Au moins **10 paquets** attendent sur un nœud (seuil « Mises à jour : beaucoup de paquets » des [Paramètres](parametres.md)), ou un paquet Proxmox (`pve-manager`, `proxmox-ve`) ou un noyau attend. Nœud hors ligne ou liste illisible : rien. | Avertissement | Onglet Mises à jour du nœud | **Mettre à jour le nœud** ouvre l'assistant de maintenance, « Mettre à jour » choisi d'avance. |
| Service en échec | Sur un nœud en ligne, un service est en échec, ou arrêté alors qu'il est activé au démarrage. Il y a un point par service, le nœud en pastille. Un service désactivé, ou corosync sur un nœud isolé, n'est pas signalé. Le point est relu dans les minutes qui suivent : un service qui démarrait encore avec son nœud s'efface seul. | Critique pour un service de Proxmox (pveproxy, pve-cluster, corosync…) ; avertissement pour les autres | Onglet Services du nœud | **Relancer le service** (armé) |
| Certificat d'un nœud | Expire dans **moins de 30 jours** ; moins de 7 ou expiré : critique. | Avertissement / Critique | Fiche du nœud | Avec ACME configuré sur le nœud : **Renouveler par ACME** (armé), sans commande à taper. Sinon, importez le certificat depuis Administration › Certificats. |
| Certificat par défaut d'un nœud | Le nœud sert son certificat par défaut (`pve-ssl.pem`, ni certificat importé ni ACME) : les navigateurs affichent un avertissement. Un point par nœud. | Information | [Certificats](securite.md#certificats) (Administration) | Importer un certificat ou activer ACME, depuis la page Certificats |
| Interface en auto-signé | Le certificat HTTPS de {app} n'est signé par aucune autorité : les navigateurs affichent un avertissement. Rien derrière un reverse proxy qui porte le HTTPS. | Avertissement | [Certificats](securite.md#certificats) (Administration) | **Importer un certificat** ou **Activer ACME**, depuis la page Certificats |
| Adresse publique non réglée | La messagerie, Teams ou Odoo est réglé, mais ni l'adresse de l'application (Paramètres › Sécurité) ni `PUBLIC_URL`. Les mails, les cartes et les tickets partent sans lien ni bouton **Ouvrir**. | Avertissement | Paramètres › Sécurité | **Régler l'adresse** ouvre sa fenêtre |
| Certificat de l'interface | Le certificat que sert {app} expire dans **moins de 30 jours** (même seuil que les nœuds) ; moins de 7 ou expiré : critique. | Avertissement / Critique | [Certificats](securite.md#certificats) (Administration) | Importer un certificat ou activer ACME, depuis la page Certificats |
| API de Traefik ouverte | L'API de Traefik d'un reverse proxy déclaré répond **sans compte** à tout le réseau, tableau de bord compris. Un point par proxy, lu comme sur la page Reverse proxy (gardé 5 min). | Avertissement | [Reverse proxy](reverse-proxy.md#api-ouverte) | Retirez `api.insecure`, ou protégez l'API par un compte puis déclarez-le dans Intégrations. |
| Messagerie : boîte d'essai | Le serveur SMTP réglé est une boîte d'essai (Mailpit, MailHog) : les mails y restent, rien ne part. Le point dit laquelle et donne son adresse. | Information | Intégrations › Messagerie | **Régler la messagerie** (assistant Messagerie ; droit sur les intégrations) |
| Membres des groupes Entra ID non lus | La permission `GroupMember.Read.All` manque, et aucun membre des groupes Entra reliés n'est lu. Une personne ajoutée à un groupe n'a ses droits qu'à sa prochaine connexion, une personne retirée les garde jusque-là. | Avertissement | Permissions de l'application dans Entra ID | **Accorder dans Entra ID** |
| Application Entra partagée avec une autre installation | L'application Azure de « Connexion à Entra ID » porte les adresses de retour d'une autre adresse de {app}. Un **Relancer** d'un côté peut couper la connexion de l'autre. | Avertissement | Intégrations › Identités, connexion à Entra ID | **Régler** : ouvre la fenêtre au champ **Étiquette de l'installation** ([Intégrations](integrations.md#identites)) |
| Secret du portail client | Le secret de l'application de l'annuaire des clients expire dans moins de **30 jours** (réglage `securite.portail.annuaire.alerte-jours`) ; expiré : les clients ne peuvent plus se connecter. | Avertissement, critique si expiré | Paramètres › Sécurité › Portail client | **Renouveler le secret** là (l'ancien reste valable 24 h) |

### Nœuds et sécurité {#hotes}

Ces vérifications comparent les nœuds d'un datacenter, ce qui sert surtout à l'arrivée d'un **nouveau nœud**. L'API lit chaque nœud en ligne, en lecture seule. Une lecture refusée (droit `Sys.Audit` sur `/nodes/<nœud>`) va dans « Non faites ».

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Versions différentes | Un paquet Proxmox est moins récent que sur un autre nœud. Un paquet absent d'un nœud (Ceph) ne compte pas, et les noyaux sont laissés à « Redémarrage requis ». | Avertissement | Onglet Mises à jour du nœud | **Mettre à jour le nœud** |
| Aucun dépôt Proxmox actif | Ni entreprise, ni sans abonnement, ni test (`apt/repositories`, « standard-repos ») : plus de mises à jour. | Avertissement | Onglet Mises à jour du nœud | **Passer au dépôt sans abonnement** |
| Dépôt de test actif | Dépôt `test` de Proxmox ou de Ceph actif. | Avertissement | Onglet Mises à jour du nœud | **Passer au dépôt sans abonnement** |
| Dépôt entreprise sans abonnement | Dépôt entreprise (Proxmox ou Ceph) actif sans abonnement actif : `apt update` échoue. Abonnement illisible : rien. | Avertissement | Onglet Mises à jour du nœud | **Passer au dépôt sans abonnement** |
| Dépôts différents | Les nœuds ne suivent pas les mêmes dépôts. | Information | Fiche du datacenter | **Passer au dépôt sans abonnement** |
| Abonnement qui expire | L'abonnement expire dans **moins de 30 jours**. Le point est critique une fois l'échéance passée, sauf si l'hôte a quitté le dépôt entreprise : elle est alors ignorée. Sans abonnement ou illisible : rien. | Avertissement, puis critique | Onglet Mises à jour du nœud | **Expliquer** seul : la clé d'abonnement vient du compte Proxmox |
| Horloge décalée | L'horloge du nœud a **plus de 5 s** d'écart avec celle de {app} (à la seconde près), ou **plus de 50 ms** avec sa source de temps (lu par la clé SSH). Ceph se plaint dès 50 ms, et un certificat « pas encore valide » vient souvent d'une horloge en retard. | Avertissement | Onglet Services du nœud | Mettre à jour l'heure |
| Fuseaux horaires différents | Les nœuds n'ont pas le même fuseau : les sauvegardes programmées partent à l'heure locale. | Information | Fiche du datacenter | **Aligner les fuseaux** propose le fuseau majoritaire, ou un fuseau choisi d'office à égalité. Vous pouvez en changer dans la liste avant de valider. |
| Aucun serveur DNS | Ni `dns1`, ni `dns2`, ni `dns3` (`/nodes/<nœud>/dns`). | Avertissement | Onglet Réseau du nœud | Mettre à jour le DNS |
| DNS différents | Serveurs ou domaine de recherche différents d'un nœud à l'autre. | Information | Fiche du datacenter | Mettre à jour le DNS |
| MTU d'un pont différent | Un même pont (`vmbr1`) n'a pas le même MTU sur tous les nœuds (sans valeur : 1500). | Avertissement | Fiche du datacenter | **Aligner la MTU** |
| Port plus petit que son pont | Un port (carte, bond, VLAN) d'un pont a un MTU plus petit que lui : les trames jumbo s'y perdent. | Avertissement | Onglet Réseau du nœud | **Monter la MTU du port** |
| Réseau aux noms différents | Un pont, un bond, un VLAN ou une carte qui les porte n'a pas le même nom sur tous les nœuds, ou pas les mêmes ports que la plupart. Une carte libre n'est pas comparée. Le titre dit si l'écart vient des ponts, des cartes ou des deux. | Avertissement | Onglet Réseau du nœud | **Aligner les noms** ([ponts](reseau.md#aligner-les-noms), [cartes](reseau.md#epingler-les-cartes)) |
| Script de la clé SSH ancien | Le script de la [clé SSH](integrations.md#cle-ssh-de-maintenance) d'un nœud est plus ancien que celui de {app}, à la version lue au dernier contact. Le titre dit les fonctions bloquées. Sans clé : rien. Un point par datacenter, repris dans ses points à voir. | Avertissement | **Mettre à jour** : [fenêtre du script](datacenters.md#script-de-la-cle-ssh), les nœuds en retard cochés | Mettre à jour |
| Comptes sans 2FA | Compte Proxmox actif sans second facteur (TOTP, WebAuthn, Yubico ; les codes de secours seuls ne comptent pas) ni 2FA imposée par son domaine. Les comptes désactivés ou expirés, les domaines OpenID et le compte du jeton de {app} sont écartés. Sans `Sys.Audit` ou `User.Modify` sur `/access/groups` : « Non faites ». Famille **Sécurité**. | Avertissement | Fiche du datacenter | **Désactiver les comptes** vise ceux sans jeton et sans connexion depuis 90 jours (lu avec `Sys.Syslog`), jamais root@pam ni le compte du jeton de {app}. Si root@pam n'a pas de 2FA, **Poser la 2FA de root** passe d'abord, par la clé SSH : le code à 6 chiffres est vérifié avant toute écriture, puis 10 codes de secours s'affichent une seule fois. Refusé si root a déjà une 2FA ; ses codes de secours déjà présents restent valables. **Désactiver plutôt les comptes inactifs** saute cette étape. Tout demande l'admin infra et l'armement. Root@pam seul dans le point : **Pourquoi** seulement (**Expliquer** sans IA). |
| VM changées de pool | Une VM a changé de pool dans Proxmox, et des personnes ou des clés ne la voient plus par leur groupe d'objets. Le point couvre les **7 derniers jours** (paramètre « VM changées de pool : alerte gardée », `securite.droits.perimetre-jours`), 50 VM au plus. Famille **Sécurité**. | Avertissement | Journal d'audit | Pas de bouton : le journal dit qui. Rendez l'accès dans [Droits](droits.md). |

**Nouveau nœud** ([Ajouter un nœud](datacenters.md#ajouter-un-noeud), étape Vérifications) : les mêmes règles s'appliquent au seul nouveau nœud. Il est lu par la clé SSH avant d'entrer dans le cluster, puis comparé aux autres. **Corriger** dit ce qui change, puis le fait. « Plus tard » veut dire que le point se règle à l'étape Réseau ou Cluster.

| Point | Bon si | Corriger |
|---|---|---|
| Versions alignées | Aucun paquet Proxmox moins récent que sur un autre nœud (noyaux à part). | Mise à jour des paquets (opération). |
| Dépôts | Les mêmes dépôts standard que la plupart des nœuds. Entreprise sans abonnement : plus tard. | Dépôts du cluster activés, les autres désactivés. |
| Horloge | NTP synchronisé (chrony), écart de **5 s** au plus (paramètre de l'écart d'horloge), même fuseau. | Serveurs NTP du nœud modèle (sinon `hotes.nouveau.ntp`), fuseau, heure remise. |
| DNS | Mêmes serveurs et domaine de recherche que la plupart des nœuds. | DNS du nœud modèle, sinon ceux du réglage « Nouveau nœud : DNS par défaut » (`hotes.nouveau.dns`). |
| Cartes réseau | Chaque carte qui porte un pont ou un bond ailleurs existe sous ce nom. | Cartes renommées (adresse MAC), puis redémarrage. |
| MTU | Chaque pont aux grandes trames des autres existe avec ce MTU. | Plus tard : étape Réseau. |
| Corosync | Chaque adresse des liens des autres répond au ping (latence la plus haute affichée). | Plus tard : étape Réseau. |
| PBS | Chaque PBS des stockages du cluster répond (port 8007). | Plus tard : réseau à revoir. |
| 2FA root | root@pam a un second facteur. | Plus tard : étape Cluster. |

### Stockage, HA et VM

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Stockage rempli | **≥ 85 %**, critique à **≥ 95 %** ; un stockage partagé compté une fois. | Avertissement / Critique | Fiche du datacenter | **Libérer** (armé) liste les anciennes sauvegardes par VM et coche les plus anciennes, juste assez pour repasser sous le seuil. La plus récente d'une VM et les protégées sont toujours gardées. Le geste est refusé si une sauvegarde cochée a changé entre-temps, ou si un autre datacenter écrit, ou peut écrire, sur ce stockage. Rien à libérer (disques de VM) : outil Déplacer les disques. |
| Stockage PBS injoignable | Stockage `pbs` inactif sur un nœud en ligne (serveur, datastore ou empreinte) ; un stockage désactivé n'est pas compté. Ses nœuds listés. | Avertissement | Onglet Stockage du nœud | {app} teste le PBS : ping, port 8007 et empreinte. Empreinte changée : **Mettre à jour l'empreinte** montre l'ancienne et la nouvelle (armé). Certificat reconnu (Let's Encrypt ou équivalent) : **Retirer l'empreinte (certificat reconnu)**, car elle casserait à chaque renouvellement. PBS muet ou même empreinte : diagnostic seul. |
| Stockage partagé inactif | Un stockage marqué partagé (CIFS, NFS…) est inactif sur un nœud en ligne. Un stockage désactivé n'est pas compté. Ses nœuds sont listés. | Avertissement | Onglet Stockage du nœud | **Diagnostiquer** teste le ping et le port du serveur de ce stockage, puis dit la cause en une ligne. C'est une lecture seule. |
| Ressource HA en erreur | `error`, `fence` ou `recovery`. | Critique | Onglet HA de la VM | **Réparer le service HA** retire la ressource puis la remet avec les mêmes options, sans arrêter la VM. Une VM arrêtée mais demandée en marche démarre. Refusé si la remise arrêterait la VM ou si la version de Proxmox est illisible. Si la remise échoue, la commande `ha-manager add` à lancer est donnée. Pendant une maintenance, vous choisissez **Sortir la VM du HA et la migrer** ou **L'éteindre**. Nœud hors ligne : **Allumer** (par l'IPMI). |
| VM sortie du HA, pas remise | La VM a été sortie du HA pour une réparation ou une maintenance et n'y a pas été remise : API arrêtée, armement expiré ou refus de Proxmox. Hors remise en cours. | Critique | Onglet HA de la VM | **Remettre sous HA** (armé) reprend les mêmes options, et dit avant si la VM démarre et si le failback est actif. Refusé si la remise arrêterait la VM. Après un redémarrage de l'API, la remise est refaite toute seule. |
| Stockage temporaire resté sur ce cluster | Une restauration par un [stockage temporaire](pbs.md#sauvegarde-en-clair) a été coupée : le stockage `wilco-tmp-<n°>` est encore déclaré, avec son jeton PBS. Un stockage dont une restauration se sert encore ne compte pas. | Avertissement | Onglet Stockages du datacenter | **Retirer** (armé) relit, puis retire ce stockage seul. Aucune sauvegarde n'est touchée. Hors production, {app} le retire aussi de lui-même. |
| VM éteinte par {app}, pas redémarrée | Une opération (restauration, conversion, déplacement de disques, lecteur cloud-init, redémarrage, programmation, déménagement, suppression, retour à un snapshot, sauvegarde en mode arrêt) a arrêté la VM et ne l'a pas redémarrée : API redémarrée au milieu, ou démarrage refusé. Une VM remise en marche, ou une opération encore en cours, ne compte pas. | Avertissement | Fiche de la VM | **Démarrer** montre depuis quand elle est éteinte et pendant quelle opération, puis la démarre (armé). Après un retour à un snapshot inachevé, il avertit que les disques peuvent être à deux dates différentes. Jamais fait tout seul. |
| Placement des VM sous HA | Le cluster a au moins 2 nœuds et une VM sous HA, et son placement (`crs: ha`) est « basic » ou absent. « static » et « dynamic » ne sont pas signalés. | Information | Datacenter › Options › HA | **Régler en static** écrit `crs: ha=static` (armé). Rien n'est déplacé. |
| VM verrouillée | Un verrou Proxmox reste sans tâche en cours, après une opération interrompue. L'originale gardée d'un déménagement (« migrate ») et une VM hibernée (« suspended ») ne comptent pas. | Avertissement | Fiche de la VM | **Déverrouiller la VM** |
| VM sur un ancien QEMU | VM en marche dont le QEMU est plus ancien que celui installé sur son nœud. Avertissement si plus de la moitié des VM en marche sont touchées. Relu toutes les **60 min** au plus (paramètre « VM sur un ancien QEMU : relecture »). | Information | Outil Relancer les VM par migration à chaud | **Relancer par migration** |
| Snapshot ancien | Le plus ancien snapshot d'une VM ou d'un conteneur (hors modèles) a au moins **14 jours** (paramètre « Snapshot ancien signalé après »). Une ligne par VM, qui ouvre son onglet Snapshots. VM illisible : rien. | Avertissement | Onglet Snapshots de la VM | **Supprimer les snapshots** (armé) supprime le plus ancien de chaque VM montrée. |
| Disque hors sauvegarde | Une VM a un disque marqué `backup=0`, ou un conteneur un point de montage sur un volume sans `backup=1` (hors modèles et tag `nobackup`). Une ligne par VM, avec ses disques. Configuration illisible : rien. | Information | Fiche de la VM | **Expliquer** seul : seule une personne sait si l'exclusion est voulue |
| Jeton API qui expire | Le jeton du datacenter expire dans moins de **14 jours** (paramètre « Jeton API : signalé avant son expiration de »). Critique une fois expiré. Sans le droit `User.Modify`, la date reste inconnue, sans point. Aucune expiration : rien. | Avertissement | Fiche du datacenter | **Expliquer** seul : le nouveau jeton se crée dans Proxmox |
| Alerte des Journaux | Une alerte sur motif ([Journaux](journaux.md)) s'est déclenchée dans les **24 dernières heures**. Le point prend sa gravité (Info, Attention, Critique). Les nœuds sont relus toutes les **300 s** (paramètre « Journaux : relecture des alertes sur motif »). | Gravité de l'alerte | **Voir les lignes** | |
| Même nom | **2 VM ou plus** du datacenter portent le même nom, casse ignorée. Avec des modèles et moins de 2 VM, c'est une simple remarque. | Avertissement (remarque) | Fiche de chaque VM | **Renommer la VM** propose d'office un nom libre (le sien suivi de -2, -3…). |
| Tâches en échec | Tâches en erreur sur **24 h** (50 listées au plus), dans Proxmox ou dans l'archive des tâches. Chaque pastille montre la cause courte et la date. | Avertissement | Journal de la tâche (plusieurs : page Tâches) | **Relancer** refait la sauvegarde, le démarrage ou la réplication d'une VM (droit de l'action). Migration en échec : **Relancer la migration**. Sinon **Expliquer** : la cause est dans le journal de chaque tâche. |
| VM sans sauvegarde | VM **en marche** sans sauvegarde de **moins de 7 jours** (lecture limitée à **120 s**). Écartés : templates, labo, tag `nobackup`, VM du PBS (même nom qu'un serveur PBS déclaré) et préfixes réglés dans Paramètres › Couverture : préfixes écartés. | Avertissement | Onglet Sauvegardes | **Sauvegarder maintenant** ouvre la fenêtre Sauvegarder de la VM, ou l'inventaire avec ces VM cochées. **Ajouter à une tâche de sauvegarde** est à côté, ou sous « ⋯ ». |
| Sauvegarde en retard | Dernière sauvegarde de **plus de 48 h**, sans dépasser 7 jours. Mêmes exclusions. | Avertissement | Onglet Sauvegardes | **Lancer la sauvegarde** traite les VM en retard, sur le stockage de leur tâche. Une VM verrouillée, ou dont le dernier échec est « plein », est écartée. |
| VM à vérifier | La seule sauvegarde est sur un stockage partagé lu par plusieurs datacenters (même NAS, même PBS), sans note qui prouve sa VM : c'est « à vérifier » dans [Rapports › Sauvegardes](rapports.md). La VM n'est jamais comptée sauvegardée. | Avertissement | Onglet Sauvegardes | **Lancer la sauvegarde** (la note de la nouvelle copie prouve sa VM) |
| Sauvegarde programmée désactivée | Une sauvegarde programmée du datacenter est désactivée. | Avertissement | Onglet Sauvegardes | **Réactiver la tâche** |
| Fleecing : stockage absent d'un nœud | Une sauvegarde programmée active utilise le fleecing, mais un de ses nœuds n'a pas le stockage de fleecing, ou l'a inactif. C'est typiquement un nœud ajouté après coup. Une alerte par sauvegarde. | Avertissement | Onglet Sauvegardes | **Changer le stockage de fleecing** (un stockage de disques présent sur tous ses nœuds, local d'abord) |

### Disques et réplication

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Pool ZFS dégradé | `DEGRADED` ; tout autre état que `ONLINE` : critique. | Avertissement / Critique | Fiche du datacenter | Pool `ONLINE` aux erreurs passées : **Effacer les erreurs et vérifier** (clé SSH, armé). Pool dégradé : diagnostic seul, le choix du disque neuf est à venir. |
| Disque en échec SMART | Résultat SMART autre que `PASSED`, `OK` ou `UNKNOWN` (pas de SMART : disque virtuel, contrôleur RAID). | Critique | Fiche du datacenter | **Préparer le remplacement**. Disque d'OSD : **Sortir l'OSD** recopie ses données, et c'est refusé si la redondance ne le permet pas. Hors OSD : **Lancer un test long** (armé), dont le résultat est lu à la vérification suivante. |
| Disque usé | Vie restante **≤ 20 %** ; **≤ 10 %** : critique. | Avertissement / Critique | Fiche du datacenter | **Préparer le remplacement** : comme un disque en échec SMART |
| Métadonnées LVM-thin | **≥ 75 %**, critique à **≥ 90 %** (pleines, elles figent le pool). | Avertissement / Critique | Fiche du datacenter | **Agrandir les métadonnées** prend la place libre du groupe, 16 Go au plus (clé SSH, armé). Groupe plein : libérez d'abord de la place. |
| Réplication en échec | Job actif en échec ou en erreur. | Avertissement | Fiche de la VM | **Relancer la réplication** (fait seul en Test). Un snapshot `__replicate_` en trop : **Supprimer le snapshot de réplication** (armé) n'enlève que celui du job en échec, puis relance le job. Cible pleine, ou job en cours de retrait : écarté. |
| Réplication en retard | Pas de synchronisation réussie depuis **24 h**, hors job en cours de retrait. | Avertissement | Fiche de la VM | **Relancer la réplication** (fait seul en Test) |

### Capacité

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Perte d'un nœud non absorbée | La RAM **utilisée** des VM relogeables d'un nœud ne tient pas sur les **autres**, remplis jusqu'au seuil d'avertissement de leur RAM (**80 %**). Les VM sont placées une par une, la plus grosse d'abord. | Avertissement | [Rapport de capacité](rapports.md#capacite-et-n1) | Rééquilibrer la RAM |
| N+1 en RAM configurée | Tient en RAM utilisée, pas en RAM configurée. | Information | [Rapport de capacité](rapports.md#capacite-et-n1) | **Rapport de capacité** : c'est une information, il n'y a pas de geste à faire. |
| VM non relogeables | Disque local non répliqué, ou périphérique du nœud. | Information | Rapport de capacité | **Déplacer les disques** (outil, VM du point déjà cochées), ou **Répliquer vers un autre nœud** (disques ZFS) |
| Écart de RAM entre nœuds | Plus de **10 points** : [rééquilibrage](rapports.md#reequilibrage) proposé. | Information | Rapport de capacité | Rééquilibrer la RAM |

### Ceph

Ces vérifications portent sur chaque datacenter où Proxmox gère Ceph. Tous les points mènent à la [page Ceph](ceph.md).

- Si Ceph est illisible, ou une partie seulement (pools, arbre des OSD, flags, carte CRUSH), une ligne « Vérifications non faites » le dit. Ses points ne sont alors pas vérifiés, et rien ne passe au vert en silence.
- Un OSD arrêté (« OSD hors service », `OSD_DOWN`) ou un moniteur hors quorum (`MON_DOWN`) dit sa cause en clair : quorum pas encore là, blocage de systemd, disque absent, clé refusée ou autre. Le bouton est celui de la page Ceph, **Débloquer et relancer** ou **Relancer le moniteur** ([détail](ceph.md#osd)).

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Alerte Ceph | Chaque vérification de `ceph health detail` (5 lignes au plus), hors sourdine. | `HEALTH_WARN` : avertissement ; `HEALTH_ERR` : critique | [Page Ceph](ceph.md) | Plantage passé : **Nettoyer les événements**. Lenteur BlueStore : **Redémarrer l'OSD**, puis le sortir s'il reste lent. Moniteur arrêté : **Relancer le moniteur**. Disque d'un moniteur presque plein : **Libérer le disque du moniteur**. OSD presque plein : **Ajouter des OSD**. Sinon : **Régler**. |
| OSD hors service | Un OSD `down`, détruit ou `out`. | Critique | [Page Ceph](ceph.md) | Selon la cause lue : **Relancer l'OSD** (service bloqué), **Redémarrer l'OSD** (noout posé puis retiré), **Réintégrer l'OSD** (en marche mais sorti) ou **Sortir l'OSD** (disque absent). Sortir recopie les données, puis dit « vous pouvez retirer le disque ». C'est refusé si la redondance des pools ne le permet pas, et rien n'est jamais détruit. |
| OSD lent | La latence médiane d'un OSD (apply ou commit) atteint « Latence d'un OSD lent » ([Paramètres](parametres.md#interface) › Interface, **50 ms** par défaut). Elle porte sur les 3 derniers intervalles de relevé (30 min par défaut). C'est elle qui rougit l'OSD sur la page Ceph (« 23 / 23 ms (médiane 55 ms) »). Absent quand Ceph signale lui-même des opérations lentes. | Avertissement | [Page Ceph](ceph.md) | **Redémarrer l'OSD** (noout posé puis retiré). S'il reste lent : **Sortir l'OSD**. |
| Capacité brute | **≥ 75 %** : avertissement ; **≥ 85 %** (`nearfull`) : critique. `full` (95 %) bloque les écritures. | Avertissement / Critique | [Page Ceph](ceph.md) | **Ajouter des OSD** sur les disques libres des nœuds Ceph. Sans disque libre, libérez de la place depuis la page Ceph. |
| Pool non réparti entre sites | Avec au moins 2 sites Ceph, la règle d'un pool répliqué peut garder toutes ses copies dans un seul site. C'est le cas si elle ne prend qu'un site, si elle répartit les copies plus bas que le site et qu'un site contient au moins 2 de ces éléments, ou si un seul élément reçoit toutes les copies. Le détail dit pourquoi (« le site dc1 contient 2 rooms (a, b) »). Carte ou règle illisible : rien. | Avertissement | [Page Ceph](ceph.md#sites) | **Répartir les pools entre sites** traite tous les pools concernés, et montre le volume à déplacer. La règle est reprise, ou créée (`wilco_sites_…`). Par défaut, un pool à la fois : le suivant part quand Ceph a déplacé puis est propre, ou n'a rien déplacé après `ceph.sites.prise-regle`, et tout s'arrête sur HEALTH_ERR ou PG inactifs. Vous pouvez aussi les passer tous d'un coup. Refusé si Ceph n'est pas sain ou si un site manque de disques. |
| Quota d'un pool | Données d'un pool à **80 %** de son quota de taille (paramètre « Quota d'un pool Ceph : avertissement »). Critique quand le quota est atteint : les écritures du pool sont refusées. Lu par la clé SSH : sans elle, rien n'est vérifié. | Avertissement / Critique | [Page Ceph](ceph.md#pools-gestes) | **Augmenter le quota** (armé) ramène l'usage actuel à 60 % du quota, arrondi au Go supérieur. |
| Ceph attend avant de reconstruire (`noout`) | `noout` est posé, ce qui est normal en maintenance. Le point dit quand, et par la maintenance de quel nœud (« noout posé le … par la maintenance de X »). Retirez-le ensuite (`ceph osd unset noout`). | Information | [Page Ceph](ceph.md) | Terminer la maintenance Ceph |
| noout posé depuis longtemps | `noout` est posé depuis plus de **12 h** (paramètre « Durée maximale de noout », `sante.seuils.ceph-noout-heures`) : Ceph ne reconstruit pas un disque en panne. Le point dit depuis quand et, le cas échéant, par la maintenance de quel nœud. | Avertissement | [Page Ceph](ceph.md) | **Retirer noout** (armé) |
| Destruction des pools restée permise | Ceph garde `mon_allow_pool_delete` alors qu'aucune opération Ceph ne tourne : une destruction a été coupée par un redémarrage, et la refermer demandait d'armer la production. Lu dans la configuration de Ceph, donc vu aussi si quelqu'un l'a permise à la main. | Critique | [Page Ceph](ceph.md) | **Interdire à nouveau** (armé, par la clé SSH) |
| Autres flags | `norebalance`, `norecover`, `nobackfill`, `noscrub`, `pause`… | Avertissement | [Page Ceph](ceph.md) | Terminer la maintenance Ceph |
| Disques sans chiffrement | OSD chiffré ni par Ceph (dm-crypt) ni par son disque (SED activé). Chaque ligne dit si le disque sait chiffrer (« SED possible (Opal 2.0), plus rapide »). Un SED pas lu reste « inconnu », jamais compté « sans chiffrement » ; si aucun n'est lu, le point devient « Chiffrement de N OSD non lu ». Lu par la clé SSH, gardé **60 min**. Paramètre « Disques sans chiffrement » (`sante.chiffrement.actif`, activé). | Information | **Voir les disques** (page Ceph) | Recréer l'OSD avec **Ceph (dm-crypt)**, ou **Matériel (SED)** si son disque chiffre déjà |
| Réseau Ceph non chiffré entre sites | Ceph est réparti sur deux sites ou plus, et `ms_cluster_mode` n'est pas en « secure » seul. Le réseau est en clair, ou en « secure crc » : le chiffrement est alors préféré, pas imposé, et le point reste. Paramètre « Réseau Ceph non chiffré entre sites » (`sante.chiffrement-reseau.actif`, activé). | Information | **Chiffrer le réseau** (page Ceph) | Lancez les commandes données sur un nœud, puis redémarrez les démons un par un. |
| Statut dégradé sans détail | `HEALTH_WARN` ou `HEALTH_ERR` sans vérification lisible. | Avertissement / Critique | [Page Ceph](ceph.md) | **Régler** : geste de l'OSD arrêté, sinon de l'OSD lent |

### Proxmox Backup Server

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Serveur PBS injoignable | L'API du PBS ne répond pas (« injoignable depuis <heure> »). Le point donne la cause probable : nom introuvable, port 8007, empreinte, délai ou jeton. Les points d'avant sont gardés. | Critique | Fiche du PBS | **Allumer** par la carte de gestion du PBS, à régler une fois dans la fenêtre (type, adresse, compte, mot de passe). **Relancer le service** par la clé SSH de maintenance ; les jobs en cours reprennent à leur prochain horaire. Sans carte : **Expliquer** seul. |
| Nœud d'entrée injoignable | Une URL de secours muette en **10 s**. | Avertissement | Fiche du PBS | **Régler** |
| Datastore rempli | **≥ 85 %**, critique à **≥ 95 %**, avec la saturation estimée. | Avertissement / Critique | Fiche du PBS | **Purger le datastore** (fiche du PBS : purge puis GC enchaîné) |
| PBS bientôt plein | Saturation estimée par PBS (« plein le … ») dans **moins de 14 jours**, datastore pas encore rempli au seuil. | Avertissement | Fiche du PBS | **Purger le datastore** (fiche du PBS : purge puis GC enchaîné) |
| Garbage collection en échec | Dernier GC en erreur, ou « passé avec avertissements » (`WARNINGS: n`, orange, pas un échec). | Avertissement | Fiche du PBS | **Nettoyer le datastore** (fait seul en Test). Datastore plein : purgez d'abord. |
| Job en échec | Dernier verify, prune ou sync en erreur, ou « passé avec avertissements » (`WARNINGS: n`). | Avertissement | Fiche du PBS | **Relancer le job** (fait seul en Test, sauf une purge ou une synchro qui supprime les sauvegardes disparues). Datastore plein : purgez d'abord. |
| Droits du jeton PBS | Il manque `Datastore.Audit` ou `Sys.Audit` (`/system/status`, `/system/tasks`). | Avertissement | Fiche du PBS | Vérifier les droits |
| Certificat par défaut d'un PBS | Le PBS sert son certificat par défaut (sujet = émetteur ; `/nodes/localhost/certificates/info`). Jeton sans `Sys.Audit` : « Non faites » (droit manquant), pas d'erreur. | Information | [Certificats](securite.md#certificats) | Importer un certificat |
| Groupes au propriétaire incohérent | Propriétaire autre que l'utilisateur du stockage (50 listés). | Critique si un échec vzdump de **72 h** le confirme, avertissement sinon | Contenu du datastore | **Reprendre les sauvegardes** rend les groupes au compte du stockage. |
| Sauvegarde anormalement petite | Dernière sauvegarde d'un groupe plus petite d'au moins **50 %** que la précédente (disque vide, VM cassée, chiffrement) ; pastille « Taille anormale » dans le contenu du datastore (50 listés). | Avertissement | Contenu du datastore | **Expliquer** seul : seule une personne sait si la baisse est voulue |

### Optimisations

Ces points proposent un meilleur réglage, sans qu'il y ait de panne. Ils sont lus par la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance), sur les nœuds où elle a été essayée.

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Profil CPU | Governor différent de celui voulu (*Outils › Profil CPU des hôtes*, sinon **performance**). Nœud sans cpufreq : ignoré. La ligne dit pourquoi : script de la clé SSH en retard, aucun service de démarrage, service d'un autre profil, ou service juste mais non appliqué (nœud redémarré, ou réglé à la main). | Information | Outil *Profil CPU des hôtes* | Mettre à jour le profil CPU |
| Régions mémoire vhost | Sur un nœud qui fait tourner des VM, `max_mem_regions` est inférieur au besoin (RAM/2 + 4 par VM + 2 par CT + 50, + 30 %). La valeur conseillée est ce besoin arrondi à 64, 128, 256, 512, 1024 ou 2048. Module vhost pas chargé : aucun point. | Information | Fiche du nœud | Pas de geste : la commande est donnée dans « Expliquer », rien n'est appliqué. |

### Connecteurs, portail et audit {#wilco-lui-meme}

Ce sont les alertes de la page [État de {app}](etat-wilco.md). Elles sont vérifiées une seule fois pour toute l'application, avec le premier bloc.

| Point | Règle | Sévérité | Mène à | Solution |
|---|---|---|---|---|
| Prod sans isolement | Un datacenter en Production est servi par le connecteur de la stack du cœur (même VM). | Avertissement | État de {app} | [Sortir le connecteur](etat-wilco.md#prod-sans-isolement) dans sa propre VM |
| Connecteur muet | Tunnel d'un connecteur coupé depuis plus de **2 min** (réglable), ou jamais ouvert. | Avertissement | État de {app} | Pas de bouton. Vérifiez à la main la VM, le port 7424 et le certificat du connecteur. |
| Portail muet | Aucun échange n'a réussi avec le portail depuis plus de **5 min** (réglable), ou depuis le démarrage du cœur. Le portail garde sa dernière vue, qui vieillit. | Avertissement | État de {app} | Pas de bouton. Vérifiez à la main la VM du portail, le lien et le certificat. |
| Comptes Proxmox des clients du portail | Le datacenter a des clients actifs et au moins un geste permis au portail, mais ses identités Proxmox ne sont pas actives (tous les gestes des clients sont refusés), ou le compte `wilco-client-<code>@wilco` de clients nommés n'est pas prêt. Rien avant le premier passage. | Avertissement | Fiche du datacenter | Pas de bouton : activez les [Identités Proxmox](architecture.md#identites-proxmox) ou relancez le passage. |
| Certificat de lien | Certificat d'un connecteur ou du portail qui expire dans **14 jours** ou moins (réglable) ; échu : critique. | Avertissement, critique si échu | État de {app} | [Renouveler le certificat](etat-wilco.md#certificats-des-liens) |
| Programmations arrêtées par un départ | Une personne n'a plus d'identité Proxmox (compte parti) : ses programmations ne partent plus. Un point par ancien auteur, avec leur nombre. | Avertissement | Outils › Actions programmées | Pas de bouton ici : **Reprendre** chaque programmation dans [Actions programmées](outils.md#planificateur-dactions). Qui la reprend en devient l'auteur. |
| Chaîne d'audit rompue | Une ligne du journal d'audit a été modifiée, supprimée ou insérée. Des lignes sans empreinte (retour à une version sans chaîne d'audit) comptent aussi, tant qu'un admin n'a pas demandé la reprise (`POST api/audit/chaine/reprise`). Relue au plus souvent toutes les **10 min**. | Critique | Journal d'audit | Ouvrir le journal à la ligne indiquée |
| Clé de l'audit changée | Les lignes d'avant ne se vérifient plus avec la clé actuelle. La clé a été perdue ou remplacée au coffre, ou des lignes ont été modifiées : la vérification ne peut pas les distinguer. {app} démarre quand même. Relue au plus souvent toutes les **10 min**. | Critique | État de {app} | Voyez les ruptures listées sur la page État de {app}. |
| Ligne d'audit non écrite | La base a refusé une ligne du journal d'audit depuis le démarrage : une action n'a pas laissé de trace. | Critique | État de {app} | [Voir le journal technique](etat-wilco.md#ligne-d-audit-non-ecrite), puis demander la reprise (`POST api/audit/chaine/reprise`) |
| Code de secours du coffre | Aucun code de secours du coffre n'a été créé. Si le coffre (volume du connecteur) est perdu, ses secrets et la clé de l'audit le sont aussi. | Avertissement | État de {app} | **Créer un code de secours** sur la page État de {app}, puis gardez-le hors de {app}, à deux personnes. |
| Tâches automatiques non autorisées | Un datacenter ou un PBS vient d'être ajouté : {app} n'y fait rien seul, ni sauvegarde des nœuds la nuit, ni comptes des personnes, ni corrections sûres. C'est un choix, pas une panne. | Information | Datacenters et PBS | **Autoriser les tâches automatiques** sur sa carte, une fois. |
| Lien d'écran mural d'un compte inactif | Un lien actif a été créé par un compte Entra ID ou de configuration (droits tenus du jeton) qui n'a rien fait dans {app} depuis **30 jours** (réglable : `interface.murs.lien-createur-jours`). | Avertissement | Page du mur | Pas de bouton : révoquer le lien sur la page du mur. |
| Paquet d'application retiré | La somme SHA-256 d'un paquet a changé depuis la première vérification. Il n'est plus proposé ni installé. | Avertissement | Paramètres › Clients | Pas de bouton : « Vérifier » sur le paquet. |
| Historique des rapports non écrit | Le dernier passage d'un rapport n'a pas pu être écrit en base ([historique](rapports.md#historique)). Le point disparaît à la prochaine écriture réussie. | Avertissement | Rapports | Pas de bouton : vérifier la base de données de {app} |
| Vue du portail trop grosse | La vue d'un client ne tient pas dans un message vers le portail (**3072 Ko**, réglable). Les courbes puis les sauvegardes anciennes sont retirées (avertissement). Encore trop grosse, ou annuaire trop gros : le client ne reçoit plus sa vue (critique). | Avertissement, critique si écartée | État de {app} | Réduire les sauvegardes montrées ou monter la taille d'un message vers le portail |

## Traiter un point

Ce tableau donne une piste pour chaque point : le bouton à utiliser, ou la commande à lancer vous-même quand il n'y en a pas.

| Point | Piste |
|---|---|
| RAM d'un nœud, écart de RAM | [Rééquilibrer la RAM](outils.md#reequilibrer-la-ram). |
| Statistiques des nœuds illisibles | `pveum acl delete /nodes --users <utilisateur> --roles <rôle>`, rôle complété sur `/`, puis `pveum user token permissions <utilisateur> <jeton> --path /nodes/<nœud>`. |
| Droit SDN.Audit manquant | `pveum role modify <rôle> --append 1 --privs SDN.Audit`, puis `pveum user token permissions <utilisateur> <jeton> --path /sdn/zones`. |
| Perte d'un nœud non absorbée | Rééquilibrer, arrêter des VM, réduire une grosse VM, ou ajouter de la RAM / un nœud. |
| VM non relogeables | Disque vers un stockage partagé ([outil](outils.md#deplacer-les-disques-dun-stockage), ouvert avec les VM du point déjà cochées), ou réplication ZFS. |
| Quorum perdu | **Rallumer les nœuds** allume, par l'IPMI, chaque nœud que le cluster voit éteint (armé), sauf un nœud en maintenance. S'ils sont tous allumés, un nœud est isolé : **Relancer corosync** sur chaque nœud, un à un (clé SSH, armé). Ne lancez jamais `pvecm expected 1`. Avec la HA, un nœud qui revient seul peut s'isoler. Si le quorum est revenu entre-temps, rien n'est relancé. Chaque corosync doit être revenu avant de passer au suivant ; sinon tout s'arrête là, le nœud nommé. |
| QDevice injoignable | **Relancer le QDevice** teste d'abord le port 5403 du qnetd. S'il répond, le QDevice est relancé sur chaque nœud, un à un (clé SSH, armé). Sinon, lancez `systemctl restart corosync-qnetd` sur l'hôte tiers. |
| MTU d'un pont, port plus petit | **Aligner la MTU** reprend celle de la plupart des nœuds (à égalité, la plus grande), et **Monter la MTU du port** celle du pont (clé SSH). Les cartes, bonds et VLAN plus petits sont montés d'abord ; un port OVS plus petit est refusé, comme une interface dont l'adresse IPv6 est automatique. Un nœud à la fois : l'ancienne configuration revient seule au bout du délai de *Nouvel hôte*, sauf si le nœud répond avec la bonne MTU. Un commutateur qui refuse la MTU coupe le nœud le temps du retour. |
| Cluster à 2 nœuds sans QDevice | **Ajouter un QDevice** (armé) installe qnetd sur un PBS hors du cluster, joint par la clé SSH, et corosync-qdevice sur chaque nœud. Les clés de root des nœuds sont autorisées le temps du branchement, puis retirées. Un PBS qui est une VM de ce cluster est refusé : il s'arrêterait avec son nœud. Un PBS ne sert qu'un branchement à la fois. Un échec fait revenir en arrière, et ce qui n'a pas pu l'être est nommé. Sans un tel PBS, à la main : `pvecm qdevice setup <ip-du-qnetd>`. D'ici là, [Mettre les VM sous HA](outils.md#mettre-les-vm-sous-ha) est refusé. |
| Corosync : un seul lien | **Ajouter le lien** crée le lien 1 sur un réseau présent sur tous les nœuds, hors du lien 0, qui n'est jamais touché. L'adresse de chaque nœud est proposée et se corrige : dans ce réseau, unique et différente de celle du lien 0. Chaque adresse est testée depuis les autres nœuds, qui doivent tous être en ligne et en quorum. L'ancien `corosync.conf` est gardé dans `/root/wilco-corosync.conf.<date>`, et reposé sans quorum ni nouvelle version après 60 s. À la main : `ring1_addr` de chaque nœud dans `/etc/pve/corosync.conf` (`config_version` + 1). |
| Corosync : lien absent d'un nœud | **Ajouter le lien** prend son adresse sur le réseau du lien des autres, avec les mêmes contrôles. À la main : son `ring1_addr` dans `/etc/pve/corosync.conf` (`config_version` + 1). |
| Versions différentes | Pour plusieurs nœuds en retard, faites un seul passage **Tout le cluster** de la [maintenance](outils.md#maintenance-dun-noeud), un nœud à la fois. Pour un seul, faites sa mise à jour. |
| Dépôts | Onglet Mises à jour › dépôts : un seul dépôt Proxmox, le même sur tous les nœuds. |
| Horloge décalée | `systemctl status chrony`, puis `chronyc sources` : un serveur NTP joignable par nœud. |
| Noms du réseau | **Aligner les noms** sur le point ; les ponts exclus (gestion, corosync, VLAN, SDN) se changent à la main ; les cartes : **Épingler et redémarrer**. |
| MTU, noms du réseau | Mêmes noms et même MTU dans `/etc/network/interfaces` de chaque nœud, puis `ifreload -a`. |
| Comptes sans 2FA | Datacenter › Permissions › Two Factor dans Proxmox, ou 2FA imposée par le domaine (`tfa` du realm). |
| Profil CPU | *Outils › Profil CPU des hôtes* : « Appliquer », ou garder ce governor pour ce nœud. |
| Script de la clé SSH ancien | **Mettre à jour** sur le point ; tout premier script : recoller la commande d'installation (fiche du nœud ou Intégrations). |
| Redémarrage requis | [Maintenance d'un nœud](outils.md#maintenance-dun-noeud). |
| Service en échec | **Relancer le service** sur le point ; il ne repart pas : `journalctl -u <service> --since "-1h"` sur le nœud en dit la cause. |
| Pool ZFS dégradé, disque SMART | `zpool status -x`, puis `zpool replace`. |
| Métadonnées LVM-thin | `lvextend --poolmetadatasize +1G pve/data`. |
| Réplication en échec | `pvesr status` sur le nœud source. |
| VM sans sauvegarde, en retard | Vérifier les jobs de sauvegarde ; VM jetable : tag `nobackup`. |
| Sauvegarde programmée désactivée | Onglet Sauvegardes du datacenter : la réactiver (crayon) ou la supprimer. |
| Fleecing : stockage absent d'un nœud | `pvesm set <stockage> --nodes <nœuds>` (donné par l'alerte ; Proxmox crée le dossier), ou un autre fleecing dans la sauvegarde. Inactif : dossier ou montage du nœud. |
| VM verrouillée | Aucune tâche en cours ? `qm unlock <vmid>`. |
| Tâche en échec | La pastille ouvre son journal. |
| Certificat | `pvecm updatecerts` ou ACME, puis réépingler l'empreinte (rien avec la CA). |
| Nœud d'entrée injoignable | Nœud, `pveproxy`, réseau ou URL ; retour automatique à l'URL principale. |
| Ceph | [Page Ceph](ceph.md#messages-frequents) ; PG dans le [rapport Ceph](rapports.md#ceph-et-placement-groups). |
| GC PBS en échec, datastore plein | Prune, puis relancer le GC. |
| Droits du jeton PBS | Commandes de la fiche, puis **Revérifier les droits** ([détail](pbs.md#droits-du-jeton-et-diagnostic)). |
| Propriétaire incohérent | Écarter une collision de VMID, puis changer le propriétaire ([détail](pbs.md#proprietaire-incoherent)). |
