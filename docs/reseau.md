# Réseau

Le rapport **Réseau** remplace les schémas tenus à la main. Il montre comment vos sites sont reliés, par quelles passerelles ils sortent, quels ports sont ouverts et où passe chaque VLAN. {app} le construit en lisant les API de Proxmox VE et de PBS toutes les 10 minutes, sans jamais rien écrire sur Proxmox ni sur un pare-feu.

![Réseau](images/page-reseau.png)

## En résumé {#en-resume}

- **[Rapport](#lire)** : voir l'état des liens entre vos sites et les points à traiter.
- **[Schéma complet](#tout-le-detail)** : retrouver une VM, une IP ou un VLAN sur le réseau.
- **[Tunnels](#tunnels)** : déclarer vos VPN IPsec et suivre leur état.
- **[Pare-feu](#acces-pare-feu) et [appareils](#appareils)** : compléter le rapport avec vos pare-feu, vos commutateurs et UniFi.
- **[Ponts](#aligner-les-noms) et [cartes](#epingler-les-cartes)** : donner les mêmes noms au réseau sur tous les nœuds.

## Lire le rapport {#lire}

Commencez ici pour savoir si tout est bien relié. Les étapes vont de la vue d'ensemble au détail d'un site.

1. Ouvrez **Rapports**, puis la tuile **Réseau et tunnels**.

2. Regardez le **schéma** : un VPN établi est en vert, en négociation en orange, coupé en rouge. Un lien direct est en brun orangé. Un clic sur un site ouvre sa section.

   ![Schéma des sites](images/reseau-1.png)

3. Lisez **Liens entre sites** : le type de lien, la latence et l'état, avec la raison d'un lien coupé.

   ![Liens entre sites](images/reseau-2.png)

4. Ouvrez la section d'un site. Les points d'attention viennent d'abord, puis la **passerelle**, les **ports** et les hôtes par réseau.

   ![Passerelle, ports et hôtes](images/reseau-3.png)

5. Plus bas, le bloc **VLAN** a une pastille par VLAN. Un clic ouvre son panneau : sous-réseau, passerelle, pont et VM.

   ![Les VLAN](images/reseau-4.png)

6. Cliquez **Relire maintenant**, l'icône en haut à droite, pour tout relire aussitôt.

## Bon à savoir {#bon-a-savoir}

- **Seulement à traiter**, coché d'office, replie les sites sans problème.
- Sans tunnel déclaré, les sites sont reliés par leurs pings. Le trait est en pointillés, et rouge sans réponse.
- Vous ne voyez que les datacenters que vous pouvez lire en entier, et les PBS si vous y avez accès.

## Tout le détail {#tout-le-detail}

Le schéma complet montre chaque réseau, chaque passerelle et chaque hôte. Il sert à localiser une machine ou à comprendre par où elle passe.

1. Dans le rapport, cliquez **Tout le détail**.

2. Choisissez un datacenter (**Tous** d'office), ou cherchez une VM, un hôte, une IP, un réseau, un VLAN, un pont ou un appareil. Le résultat est surligné sur le schéma.

3. Lisez le **schéma**. Une passerelle qui est une VM a un cadre orange. Une passerelle inconnue est en pointillés, avec **identifier**. Les options **Ports ouverts**, **VM et VLAN** et **Chemin réseau** ajoutent des couches.

   ![Le schéma complet](images/reseau-5.png)

- Une passerelle qui est une VM est un **point d'attention** : si son nœud tombe, les hôtes perdent leur sortie.
- Une passerelle inconnue, des sorties différentes ou absentes et ce qui n'a pas pu être lu sont aussi signalés.
- Sous le schéma, les tableaux **Ports ouverts** et **Hôtes** s'exportent en CSV.

## Déclarer un tunnel IPsec {#tunnels}

Déclarez vos tunnels pour que le rapport sache quels sites ils relient. {app} ne crée aucun VPN : il suit l'état de ceux qui existent.

1. Dans **Tunnels VPN IPsec**, cliquez **Déclarer un tunnel**.

   ![Les tunnels](images/reseau-7.png)

2. Remplissez le nom, les deux extrémités et les réseaux de chaque côté (CIDR, séparés par des virgules), puis **Enregistrer**.

   ![Déclarer un tunnel](images/reseau-8.png)

- Le tunnel relie les datacenters qui portent ces réseaux.
- Son **état** est lu sur les pare-feu et UniFi : *établi*, *en négociation*, *non établi*, *absent du pare-feu* ou *non lu*.
- Un tunnel trouvé sur un pare-feu mais non déclaré apparaît aussi.

## Donner l'accès à un pare-feu {#acces-pare-feu}

Pour connaître l'état réel des tunnels, {app} doit pouvoir interroger vos pare-feu. Un accès en lecture seule suffit.

1. Cliquez la pastille de la passerelle (« pfSense · 2/3 tunnels établis »), ou **accès au pare-feu** sur sa carte.

   ![Accès d'un pare-feu](images/reseau-6.png)

2. Choisissez le **Type** et l'**Accès**, remplissez l'adresse et la clé, puis **Enregistrer**. **Lire maintenant** relit aussitôt.

| Type | Accès |
|---|---|
| pfSense | API REST (paquet pfSense-pkg-RESTAPI v2 ou pfSense Plus, clé d'API) ou SSH |
| Stormshield | API, compte en lecture seule |
| strongSwan (Shorewall) | SSH |

- En **SSH**, {app} utilise la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance). Posez-la sur un compte en lecture seule, de préférence avec `restrict`.
- Limitez le sudo de ce compte à `swanctl --list-sas`, `swanctl --list-conns` et `ipsec statusall`.
- La clé d'hôte du pare-feu est retenue à la première lecture.
- Le secret est chiffré et jamais réaffiché. Il faut le retaper si l'adresse, le type ou le mode change.

## Ajouter un appareil ou un contrôleur UniFi {#appareils}

Proxmox ne connaît pas vos routeurs ni vos commutateurs. Ajoutez-les depuis la page de détail pour que le schéma les nomme.

- **Ajouter un appareil** demande un nom, une IP, un rôle (passerelle, pare-feu, routeur ou commutateur) et une description. Une passerelle qui a la même adresse prend son nom.
- **Ajouter un contrôleur UniFi** demande un nom, une adresse, un site (`default` d'office) et une clé d'API, qui est chiffrée.
- {app} lit UniFi en lecture seule. Le rapport y gagne les équipements, la passerelle, le **port UniFi** de chaque hôte et l'état des VPN site à site.

## Comment le rapport lit le réseau {#reference}

Cette section explique d'où vient chaque information. Elle vous aide quand le rapport affiche une valeur inattendue.

### Passerelles et VLAN {#passerelles-et-vlan}

- La **passerelle** est celle de la route par défaut de l'hôte. {app} la reconnaît parmi les VM et conteneurs, puis les nœuds, les PBS et les appareils ajoutés. Sinon, elle est **inconnue**.
- Un PBS est rangé dans le datacenter dont un nœud partage son réseau.
- Un **VLAN** porte le nom que vous lui donnez (crayon), sinon l'alias de son VNet SDN, sinon « VLAN n ».
- Le réseau d'un VLAN vient d'une interface de nœud. À défaut, il est déduit des adresses des VM et marqué « ≈ ».

### Ports ouverts {#ports-ouverts}

Les ports ouverts sont déduits de la configuration, pas d'un scan du réseau.

| Flux | Source |
|---|---|
| Nœuds → PBS, 8007/tcp | Stockages PBS du datacenter |
| PBS → PBS, 8007/tcp | Remotes d'un PBS |
| Nœuds ⇄ nœuds : 5405–5412/udp, 22/tcp, 60000–60050/tcp | Cluster de plusieurs nœuds |
| Source → nœuds | Règles d'entrée du pare-feu PVE du datacenter |
| Toutes → VM | Règle d'une VM qui ouvre un port sensible à tous |

- Le pare-feu PVE d'une VM ne compte que s'il est actif à trois endroits : au datacenter, dans la VM et sur sa carte réseau.
- Un **port sensible** (22, 3389 et 8006, réglable) ouvert à toutes les sources est **à vérifier**.
- Un port ouvert vers une VM où **personne n'écoute** est signalé.
- Une base de données ouverte à tout le réseau, ou un service exposé, devient un point d'attention ([Services](rapports.md#services)).

### Chemin réseau {#chemin-reseau}

- Après chaque lecture, chaque nœud joint par la clé SSH de maintenance trace son chemin vers la passerelle des autres datacenters et vers chaque PBS. Il utilise `traceroute`, `mtr` ou `tracepath`, sans rien modifier.
- « non lu » dit pourquoi : clé absente, nœud hors ligne ou script trop ancien. Dans ce dernier cas, cliquez **Mettre à jour le script** dans [Intégrations](integrations.md#cle-ssh-de-maintenance).

## Aligner les noms des ponts {#aligner-les-noms}

La Santé affiche « Réseau aux noms différents » quand un pont relie les mêmes ports, mais porte un autre nom selon le nœud. {app} peut les renommer pour vous.

1. Cliquez **Aligner les noms**. La fenêtre montre, pour chaque nœud, l'ancien nom, le nouveau et les VM touchées.

2. Changez un nom cible avec **Éditer** si besoin. Celui proposé est porté par la plupart des nœuds.

3. Armez, puis cliquez **Appliquer**.

- Les nœuds sont traités un à la fois : le pont est recréé, le réseau rechargé, puis les cartes des VM rebranchées. Une carte qui n'a pas pu l'être est listée au bilan.
- Une VM branchée sur ce pont perd le réseau quelques secondes. Si le pont porte une adresse (Ceph, stockage, migration), ce réseau est coupé un instant, et la fenêtre le signale.
- Un échec remet l'ancien pont et arrête l'opération. Le nœud le remet aussi seul s'il ne répond plus à {app} (`noeuds.reseau.retour`). Sans clé de maintenance, ou avec un script trop ancien, rien n'est donc renommé.
- **Arrêter** annule ce qui n'est pas encore appliqué. Si le pont est déjà renommé, les cartes sont quand même rebranchées.
- Certains cas sont grisés et jamais touchés : l'interface de gestion ou corosync, le pont qui porte la VM de {app}, celui d'un VLAN ou du SDN, un bond ambigu, un nom déjà pris, et un nœud avec des changements réseau en attente.
- Si les cartes d'une VM, le SDN ou les adresses du cluster sont illisibles, rien n'est renommé et la raison est donnée.

## Épingler les noms des cartes {#epingler-les-cartes}

Une carte physique qui tient la même place peut aussi porter un autre nom selon le nœud (`nic0` ici, `ens18` là). L'épinglage fixe son nom. Il se fait dans la même fenêtre, section **Cartes physiques**, et **redémarre chaque nœud**.

1. Vérifiez le nom cible proposé et la commande montrée (`pve-network-interface-pinning generate --interface ens18 --target-name nic0`). {app} préfère un `nicN` déjà utilisé, sinon le nom le plus répandu.

2. Cochez les nœuds, décochés au départ, puis cliquez **Épingler et redémarrer**. Il faut armer et avoir les droits de la maintenance.

### Ce qui se passe {#epinglage-deroulement}

- Les nœuds passent un à la fois par la [maintenance du nœud](outils.md#maintenance-dun-noeud). Chacun est vérifié, vidé, épinglé, redémarré et relu, puis ses VM reviennent.
- L'épinglage passe par la clé SSH de maintenance, avec un script à jour. Il sauvegarde d'abord `/etc/network/interfaces`, le SDN et les fichiers `.link`.
- Avant de redémarrer, {app} contrôle que le `.link` existe pour l'adresse MAC, que le nom cible est libre, que seul le nom a changé, et que l'adresse et la passerelle sont intactes.
- Si un contrôle échoue, la sauvegarde est remise, le nœud n'est pas redémarré, ses VM reviennent et l'opération s'arrête avec la raison.
- Le nœud revient avec la même IP, car son adresse est sur le pont.
- Pendant l'opération, **Appliquer** (ponts) est refusé sur ce datacenter.

### Cartes exclues {#epinglage-exclusions}

- Sont grisés : une carte qui porte elle-même une adresse (ou son VLAN `carte.N`), un pont OVS, un nom déjà pris et un nœud avec des changements en attente.
- Avant PVE 9, renommez à la main : créez un fichier `.link` par adresse MAC dans `/etc/systemd/network`, changez `/etc/network/interfaces`, puis redémarrez.

## Droits, réglages, prérequis {#droits}

Voici ce qu'il faut à {app} et à votre compte pour que le rapport soit complet.

- **Votre compte** : déclarer ou modifier un appareil, un tunnel, un VLAN, un accès ou un contrôleur demande la fonction « Datacenters et serveurs PBS ». Chaque changement est tracé, jamais un secret.
- **Le jeton Proxmox** : `PVEAuditor` sur `/` suffit. Pour lire les adresses par l'agent, il faut aussi `VM.GuestAgent.Audit` (PVE 9) ou `VM.Monitor` (PVE 8).
- **Le jeton PBS** : `Sys.Audit` sur `/system` et `Remote.Audit` sur `/remote`.
- **Le réseau** : le conteneur `api` doit joindre l'API (HTTPS) ou le SSH des pare-feu, et chaque contrôleur UniFi (443 ou 8443).
- **Les réglages** : *Relecture du rapport Réseau*, *Ports à vérifier*, *Rebonds*, *Tunnels des pare-feu* et *UniFi* ([Paramètres](parametres.md#interface)).
