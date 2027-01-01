# Rapports

Les rapports répondent aux questions qu'on se pose sur l'infrastructure : tient-elle la perte d'un nœud, qu'est-ce qui est à mettre à jour, qu'est-ce qui n'est pas sauvegardé ? Il y en a onze, en lecture seule. Cette page dit, pour chacun, ce qu'il montre, comment le lire et ce qu'il ne compte pas. Pour agir : [Outils](outils.md).

![Rapports](images/page-rapports.png)

## En résumé {#en-resume}

- **[Capacité en cas de panne](#capacite-et-n1)** : simuler la perte d'un nœud et voir quelles VM repartent.
- **[Mises à jour](#mises-a-jour) et [Failles](#failles)** : repérer ce qui est à corriger, puis lancer la mise à jour.
- **[Sauvegardes](#sauvegardes)** : trouver les VM en retard ou sans sauvegarde.
- **[Services](#services), [Liens](#liens) et [Installé](#installe)** : savoir ce qui tourne sur chaque VM et qui l'utilise.
- **[Disponibilité](#disponibilite), [Ceph](#ceph-et-placement-groups) et [Réseau](#reseau-et-tunnels)** : suivre les nœuds, le stockage et les VPN.
- **[Charge et optimisation](#charge)** : prévoir s'il faut plus de RAM, de CPU ou de disque.
- **[Écrans muraux](#ecrans-muraux)** : afficher l'état de l'infrastructure sur une télé.

## Ouvrir un rapport {#ouvrir}

Tous les rapports s'ouvrent et se filtrent de la même façon.

1. Ouvrez **Rapports** dans le menu **Infra**.

   ![Les tuiles des rapports](images/rapports-1.png)

2. Cliquez la tuile du rapport. **Seulement à traiter** (coché d'office) replie ce qui va bien, **Tout replier** replie tout. L'icône ⓘ donne les commandes équivalentes.

3. **Relire maintenant** (icône en haut à droite) relit tout aussitôt.

## Bon à savoir {#bon-a-savoir}

- Les rapports sont lus en fond, au démarrage puis toutes les 5 minutes : ils s'ouvrent sans attente. Seuls les datacenters lus en entier sont montrés.
- Si un datacenter ou un PBS est injoignable, le bandeau « **Données du** <heure> : X injoignable » prévient que le rapport montre la dernière lecture.
- Dans PRA, Services et Réseau, un clic sur un chiffre clé mène à sa partie de la page ou à sa liste.
- Une carte **Journal d'audit** s'ajoute si vous avez le droit de lire le journal.

### Avec un compte limité {#compte-limite}

Un compte limité à des pools ou à des VM ([Droits](droits.md#perimetre-vm)) ne voit que ses VM dans Services, Sauvegardes, Failles, Installé et Charge. Capacité, Mises à jour, Ceph, Réseau et Disponibilité ne lui sont pas proposés. Il n'a ni le zip des données brutes, ni le filtre de nœud.

### Historique {#historique}

- **Historique** (icône horloge) liste les passages des rapports Failles, Sauvegardes, Mises à jour, PRA et Ceph, par datacenter. Un clic montre les chiffres et les lignes d'un passage.
- Vous y suivez chaque faille de chaque VM (première vue, dernière vue, corrigée le) et la couverture des sauvegardes jour par jour.
- Les passages sont gardés **180 jours** (Paramètres › Interface). Si une écriture échoue, la [Santé](sante.md) le signale.

## Capacité en cas de panne {#capacite-et-n1}

Ce rapport simule la perte d'un nœud et dit si ses VM repartent ailleurs. Chaque datacenter reçoit un verdict : **Tout repart**, **Partielle**, **Risques connus**, **Quorum incertain** (quorum illisible : rien n'est affirmé), **Quorum fragile** (un nœud de plus le ferait perdre) ou **Quorum perdu**.

1. Ouvrez la tuile **Capacité en cas de panne** : un bloc par datacenter, que son titre replie.

2. Cliquez un nœud : sa perte est simulée. Lisez sa RAM **à reloger**, celle **reçue** par les autres (« 61 % → 84 % ») sous le **seuil** en pointillé, et où repart chaque VM (**HA**, ou **à relancer à la main**).

   ![Simuler la perte d'un nœud](images/rapports-2.png)

3. Lisez **Resteraient arrêtées**, avec la raison. **Ignorer** accepte une VM comme **risque connu** (même décision que la [Santé](sante.md)).

### Comment le calcul est fait {#capacite-calcul}

- La RAM **utilisée** des VM du nœud perdu doit tenir dans la RAM libre des autres, sans dépasser le seuil de RAM de la [Santé](sante.md). Les VM sont placées une par une, la plus grosse d'abord.
- Le réglage « Base du calcul N+1 » compte l'empreinte des VM sur l'hôte (par défaut) ou leur RAM utilisée.
- Une VM liée à un disque local ou à un périphérique du nœud ne repart pas, sauf en ZFS répliqué. Si le quorum est perdu, rien ne repart.
- **Cœurs réservés** passe en orange à 4 vCPU par cœur et en rouge à 8. **RAM réservée** (configurée / physique) passe en orange à 100 % et en rouge à 150 %.

### Rééquilibrage {#reequilibrage}

Au-delà de 10 points d'écart, **Rééquilibrer →** ouvre [Rééquilibrer la RAM](outils.md#reequilibrer-la-ram) sur ce cluster.

## Mises à jour {#mises-a-jour}

Vous verrez ici quels nœuds ont besoin d'une mise à jour ou d'un redémarrage, et comment les lancer depuis le rapport.

1. Ouvrez la tuile **Mises à jour**. Les compteurs (un clic filtre) : **à jour**, **à mettre à jour**, **urgentes ou nombreuses**, **en attente de redémarrage**.

2. Repérez un nœud à traiter : sa version (« 9.0.10 → 9.0.11 »), ses paquets (vert, orange au-delà du seuil, rouge pour un correctif de sécurité) et ses pastilles **Noyau en attente**, **Ceph**, **Sécurité urgente**.

   ![Les mises à jour des nœuds](images/rapports-3.png)

3. Cliquez **Mettre à jour** ou **Redémarrer** ([assistant](outils.md#maintenance-dun-noeud), ou **Tout le cluster**), **Rafraîchir la liste** (`apt update`, n'installe rien) ou **Voir les paquets**.

- Un nœud hors ligne ou illisible n'est compté dans aucun compteur : son bloc indique « 1 non lu ». Les PBS ont leur propre bloc.

## Ceph et placement groups {#ceph-et-placement-groups}

La tuile ouvre la [page Ceph](ceph.md) du datacenter, ou la liste si plusieurs en ont un. Cette section explique le nombre de placement groups conseillé pour chaque pool (« 32 → 128 PG »). **Appliquer** le change : il faut la fonction « Maintenance des nœuds » et un datacenter armé.

- **PG recommandés** = OSD de la règle CRUSH × 100 × part des données / réplicas, arrondi à la puissance de 2 la plus proche, avec **16 au minimum**.
- Seuls comptent les OSD de la règle CRUSH du pool : un pool SSD ne compte que les SSD. La part des données est l'occupation du pool, et tient compte de `target_size_ratio` ou de `target_size_bytes`.
- Un écart est signalé à partir d'un facteur 2. Réduire n'est pas urgent.
- Pour une forte hausse (× 4 et plus) sur un pool plein, avancez **par paliers** et hors production : doublez, puis attendez `HEALTH_OK`.

## Services {#services}

Ce rapport dit quel service tourne sur quelle VM, sur quel port, et qui l'utilise. {app} lit chaque VM en marche par son nœud (agent QEMU, ou `pct exec` pour un conteneur), toutes les 24 heures.

1. Ouvrez la tuile **Services** : choisissez **Par catégorie** ou **Par VM**, un datacenter (onglets à côté du titre, avec le nombre de services), ou tapez une recherche (service, VM, port, adresse, version).

   ![Services par catégorie](images/rapports-4.png)

2. Lisez les tuiles : **couverture** (VM lues), **à vérifier** (base ouverte à tout le réseau), **exposés** (adresse publique), **nouveaux** et disparus (période : **1 j**, **1 s**, **1 m** ou **Tous**).

3. Cliquez un port : le web s'ouvre, le bureau à distance se télécharge (fichier RDP), SSH se **copie** (`ssh utilisateur@IP`).

### Lire la liste {#services-liste}

- **Cartes / Liste** change la présentation. En liste, les services restent groupés par VM, même quand vous triez.
- La pastille **Faille haute** (ou critique, moyenne, basse, **Fin de support**) donne la pire faille du service. Un clic ouvre la fenêtre qui met à jour ce logiciel sur la VM. S'il n'y a rien à mettre à jour d'ici (pas encore de correctif, logiciel hors des paquets, droit manquant), il ouvre son détail dans l'onglet **Logiciels** de la VM.
- **Gravité des failles**, en haut, affiche ou non la gravité : sans elle, la pastille dit seulement **Faille**. {app} retient le choix.
- **Supervisé** indique qu'une sonde Uptime Kuma vise la VM. La sonde est reconnue par l'IP de la VM, ou par son nom exact dans le nom de la sonde ou dans son adresse.
- Le filtre **Client** (`?client=acme`) ne garde que les VM du pool du client.
- Le rapport [Réseau](reseau.md) croise ces services avec les ports ouverts du pare-feu.

### Une VM n'est pas lue {#services-non-lues}

- **Non lues** donne la raison. La vue **Lecture** dit, VM par VM, ce qu'il reste à faire.
- Red Hat, Alma et Rocky bloquent la lecture d'office. Une VM neuve créée depuis un modèle cloud-init avec le snippet de l'agent est débloquée toute seule. Pour une autre, **Copier la commande** donne la commande à coller dans la VM en administrateur.
- **Lancer la détection** relit toutes les VM tout de suite, **Détecter** une seule. ↻ **Rafraîchir l'affichage** relit seulement l'écran.

### Liens {#liens}

Qui utilise quoi : les connexions vues dans les VM, les dépendances Docker Compose et les connexions des pare-feu. Un lien qui n'est plus vu est oublié après 7 jours.

1. Ouvrez la tuile **Services**, puis la vue **Liens** (`/reports/services?view=links`).

   ![La vue Liens](images/rapports-11.png)

2. Lisez les **sources lues** (VM, Docker, chaque pare-feu ; « à autoriser » si son compte ne peut pas lire les connexions), puis le **schéma** de l'entrée aux données : un clic sur une boîte ne garde que ses liens, un double clic ouvre sa fiche.

3. **Tous les liens** (de, vers, service, vu par, dernière fois) et **Par VM** donnent le détail. L'onglet Services de la fiche VM en montre un petit schéma.

- Les noms sont lus dans la VM : titre de la page web, bases, conteneurs Docker. Les conteneurs demandent le script de la clé SSH. Les redirections 301 et 302 sont suivies.
- Un pare-feu se lit avec un compte en lecture seule :
  - **Stormshield** : le niveau `log_read`.
  - **pfSense** : le privilège `api-v2-firewall-states-get`.
  - **Shorewall** : le paquet `conntrack`, en root ou par `sudo -n` avec la règle `wilco ALL=(root) NOPASSWD: /usr/sbin/conntrack -L -p tcp --state ESTABLISHED`.
- Une VM Red Hat, Alma ou Rocky demande que `guest-exec` soit permis ([Une VM n'est pas lue](#services-non-lues)), puis `setsebool -P virt_qemu_ga_run_unconfined on`.
- L'adresse de {app} est lue sur un nœud. Si elle n'est pas trouvée, donnez-la dans Paramètres › « Liens : adresse de {app} (forcée) ». Pour nommer une autre adresse qui n'est pas celle d'une VM, utilisez Paramètres › « Liens : adresses nommées ».

## Disponibilité {#disponibilite}

Depuis combien de temps vos nœuds, vos clusters et vos PBS répondent-ils sans coupure ? La mesure se fait à chaque vérification de la connexion.

1. Ouvrez la tuile **Disponibilité**. Trois **tuiles** filtrent : à l'objectif, sous l'objectif, sous le seuil rouge.

2. Lisez le tableau : disponibilité sur **30 j**, **90 j** et **12 mois**, puis le nombre et la durée cumulée des **coupures** sur 30 jours. Le détail est au survol d'une case.

   ![La disponibilité](images/rapports-7.png)

- Une maintenance lancée par {app} est exclue du calcul. Une période sans mesure, par exemple quand l'application est arrêtée, ne compte ni pour ni contre.
- L'objectif, le seuil rouge, le délai sans mesure et la conservation se règlent dans [Paramètres › Interface](parametres.md#interface).
- La tuile **Disponibilité 30 j** des fiches d'un [datacenter](datacenters.md), d'un [nœud](datacenters.md#fiche-dun-noeud) et d'un [PBS](pbs.md) mène ici.

## Écrans muraux {#ecrans-muraux}

Un écran mural affiche l'état de l'infrastructure sur une télé, lisible de loin et sans geste possible. Vous verrez ici comment en composer un et le partager. Il faut voir l'inventaire pour les lire, et le droit de régler les tableaux de bord pour les créer, les changer ou les partager ([Droits](droits.md)). Chaque changement est audité.

1. Ouvrez la tuile **Écrans muraux** : la liste des murs, chacun avec son adresse.

   ![La liste des murs](images/rapports-8.png)

2. Cliquez **Nouveau mur**, donnez un nom (« Télé du local technique »), puis **Créer** : le configurateur s'ouvre. **Ouvrir l'écran** l'affiche dans un nouvel onglet.

3. Réglez les **pages** (un onglet par page, qui tournent sur la télé toutes les 30 s), **2, 3 ou 4 colonnes** par page, puis **Ajouter un bloc** : la galerie a une recherche, des catégories et un aperçu par bloc.

4. Réglez un bloc avec son **engrenage** : **Quoi** (datacenters, nœuds, client, pools, étiquettes), **Comment** (mesure, tri, nombre de lignes, taille S, M ou L), **Alerte et rafraîchissement**. **Enregistrer** garde le tout.

### Composer un mur {#composer-un-mur}

- Le mur **Principal** garde l'adresse `/wall` et ne se supprime pas. Chaque autre mur s'ouvre sur `/wall/` suivi de son nom.
- **Aperçu** montre l'écran de la télé en 16/9, avec les changements non enregistrés.
- Un bloc se glisse par sa barre. Au clavier, les **flèches** changent son rang et sa colonne, et **Entrée** ouvre ses réglages.
- Un bloc peut se limiter à des nœuds, des étiquettes, des pools ou des clients. Sans portée choisie, il prend tout.
- Un ancien mur sans colonnes est rangé en colonnes à sa première ouverture. La télé garde l'ancienne grille jusqu'au prochain **Enregistrer**.

### Qui voit quel mur {#qui-voit-quel-mur}

- Un compte qui voit tout l'inventaire voit tous les murs. Un compte limité ne voit que le mur **Principal** et ceux qu'il a créés : l'adresse des autres répond « introuvable ».
- L'auteur d'un mur créé avant la 1.0 est repris du journal d'audit. Sans trace, seuls les comptes qui voient tout le voient.
- Un nom déjà pris est refusé, sans dire par quel mur. La copie faite par un compte limité reçoit un nom au hasard (`<nom>-copie-3fa91c`).
- Les alertes de la Santé envoyées par mail ou dans un canal, ou montrées sur la télé d'un lien, ne nomment aucun mur.

### Partager {#partager-un-mur}

1. Dans le configurateur, cliquez **Partager** : la fenêtre montre le **lien d'affichage** et son **QR code**, une seule fois, avec **Copier le lien**. Un **nom** aide à le reconnaître (« Télé salle serveurs »).

2. Ouvrez le lien sur la télé : il affiche le mur sans connexion, à l'adresse `/tv#<jeton>`.

- Le lien ne permet que d'afficher ce mur, sans menu, bouton ni geste. Il ne donne accès à rien d'autre, et un bloc n'y montre jamais plus que ce que le lien permet.
- Il est valable 90 jours d'office, réglable de 1 à 365 (`interface.murs.lien-jours`).
- Les datacenters d'un mur partagé sont **figés à la création du lien**.
- **Liens actifs de ce mur** donne le nom de chaque lien, le début de son jeton et ses dates de création et d'expiration. **Révoquer** (un second clic confirme) arrête le lien à la relecture suivante de la télé.
- Le jeton n'est jamais gardé en clair. La création et la révocation sont auditées, sans le jeton.

## Sauvegardes {#sauvegardes}

Ce rapport répond à une question simple : quelles VM ne sont pas protégées ? Il réunit les sauvegardes de tous les datacenters lus en entier, et précise plus bas quelles VM il compte.

1. Ouvrez la tuile **Sauvegardes** : les tuiles donnent les VM protégées, les passages réussis sur 7 jours, le datastore le plus plein et le volume écrit.

2. Lisez **Passages de la semaine** (une ligne par sauvegarde programmée, une case par jour ; un clic ouvre la page du passage) et **Couverture** : protégées, en retard, dans aucune sauvegarde programmée.

   ![Les sauvegardes](images/rapports-5.png)

3. Plus bas : **Volume écrit par jour**, **Datastores PBS** (remplissage, « plein dans N j »), **VM sans sauvegarde depuis plus de 24 h** (**Sauvegarder maintenant** ouvre la fenêtre de la VM) et **Les plus grosses sauvegardes**.

### Quelles VM sont comptées {#sauvegardes-comptees}

- Une VM est **protégée** si sa dernière sauvegarde est plus récente que le seuil. Une copie PBS dont la vérification a échoué ne compte pas.
- Quand deux datacenters lisent le même stockage, la note de l'archive dit à quel datacenter elle appartient. L'archive ne compte pas pour l'autre.
- Si la note ne tranche pas, la VM est **à vérifier**, en orange : « sauvegarde d'un stockage partagé sans propriétaire ». Elle n'est ni protégée ni en retard. Tant qu'il en reste une, la page ne dit jamais « Toutes les VM ont une sauvegarde ». Le mail et l'accueil des Rapports la signalent aussi.
- Les modèles, les VM d'un PBS, les VM arrêtées, de test ou taguées hors sauvegarde ne sont pas comptés.
- Les VM étiquetées « labo » sortent des taux. La tuile « et N du Labo, à part » les compte.
- Si les sauvegardes programmées d'un datacenter sont illisibles, il est indiqué comme non lu.
- Le filtre **Client** (`?client=acme`) marche comme dans Services.

## Failles {#failles}

Ce rapport liste les logiciels des VM en fin de support ou avec une faille connue, et dit quoi faire. Les VM en marche sont lues avec leurs services, toutes les 24 heures. Les failles et les fins de support sont relues chaque nuit.

1. Ouvrez la tuile **Failles** : une **tuile** du haut (attaques connues, critiques…) filtre la liste ; un second clic la remet entière.

   ![Le rapport Failles](images/rapports-6.png)

2. Choisissez **Par logiciel** (d'office) ou **Par VM**, un datacenter (onglets à côté du titre, avec le nombre de machines à faille), la liste **OS** (plusieurs possibles) ou une recherche (VM, logiciel, CVE). Les hôtes sont aussi lus : **Tout**, **VM** ou **Hôtes** les filtre d'un clic.

3. Triez par **Gravité** (d'office) ou **Risque réel** : d'abord les failles aux **attaques connues** (liste KEV de la CISA), puis les logiciels **exposés**, puis le reste, par probabilité d'exploitation (EPSS).

4. Cliquez une ligne : le détail s'ouvre dessous (attaques connues avec **Résoudre**, liste courte des CVE, **corrigé en**, liens OSV, NVD, avis de la distribution, puis **Que faire** avec la commande à copier).

5. Corrigez : **Mettre à jour** sur une ligne, ou cochez des lignes (par logiciel) ou des VM (par VM) puis **Mettre à jour les paquets** : [la fenêtre](fiche-vm.md#mettre-a-jour-les-paquets), VM par VM, snapshot avant. Un hôte a sa propre fenêtre ([ci-dessous](#failles-hote)), et les VM passent d'abord.

### Mettre à jour un hôte {#failles-hote}

Depuis ce rapport, ou depuis l'onglet **Failles** d'un nœud, **Mettre à jour** ouvre la fenêtre de l'hôte.

1. Choisissez **Seulement** le paquet de la faille (avec ceux de la même source), ou **Tout mettre à jour**.
2. Si un paquet demande un redémarrage (noyau, microcode), la fenêtre le nomme et conseille **Passer par la maintenance**, qui met les VM à l'abri avant. **Mettre à jour quand même** reste possible.
3. Armez le datacenter, puis lancez. Les VM restent sur l'hôte et rien ne redémarre ; un redémarrage nécessaire est dit à la fin.

- Avec plusieurs hôtes, chacun a sa ligne, et vous les lancez un à la fois : le suivant attend que le précédent ait réussi.
- Si la mise à jour d'un seul paquet devait en supprimer un autre, rien n'est installé et l'opération le dit.
- **Seulement** est grisé si le [script de la clé SSH](datacenters.md#script-de-la-cle-ssh) de l'hôte est ancien : rien n'est alors choisi d'avance. Mettez le script à jour, ou choisissez **Tout mettre à jour**.
- Il faut le droit « Maintenance des nœuds » sur le datacenter.

### Lire le rapport {#failles-lire}

- La **gravité** suit le score CVSS v3 de la pire faille : critique dès 9, haute dès 7, moyenne dès 4, sinon basse. Ces seuils se règlent. Dans la colonne **Exploitation**, l'EPSS passe en orange dès 10 %.
- Les paquets du système (openssl, sudo…) n'apparaissent ici que pour une faille critique ou haute. Le reste est dans [Installé](#installe), et le noyau dans [Mises à jour](#mises-a-jour).
- Pour Windows, les failles viennent des KB manquantes (MSRC). **Que faire** liste les KB, avec **Installer KB**.
- La section **Corrigées** garde les failles des 30 derniers jours, durée réglable.
- **Mes VM** ne garde que les VM que vous avez créées, et le filtre **Client** celles d'un client. **CSV** exporte la vue.
- **Scanner toutes les VM et LXC** relit tout de suite les logiciels des machines en marche, sans rien modifier. L'opération est suivie dans **Tâches**.

### Failles sans correctif {#failles-sans-correctif}

- Le détail sépare **Corrigeables maintenant** et **Sans correctif publié**, d'après le traqueur de sécurité Debian, lu chaque nuit.
- Une VM où tout ce qui se corrige est installé porte **À jour, en attente**. Un bandeau en haut du rapport compte ces machines.
- **Mettre en sourdine** retire une faille ou un paquet de tous les comptes. La raison est obligatoire. À la date de revue (90 jours d'office, 365 au plus), la faille revient dans les comptes. **Sourdines · N** les liste et **Réactiver** les remet.
- Quand le correctif paraît, la faille repasse dans **Corrigeables maintenant** avec « Correctif paru le … ». Une notification et une ligne de la cloche vous préviennent.

### Ce qui n'est pas vérifié {#failles-limites}

- **VM lues** : un clic donne les VM non lues et la raison.
- **Paquets non vérifiés** signale un système absent de la base (Oracle Linux, CentOS, Fedora, SUSE Enterprise…) ou des paquets illisibles (SELinux, erreur rpm).
- En dehors du système, les logiciels reconnus sont nginx, Apache, IIS, Caddy, Traefik, HAProxy, lighttpd, PHP, Node.js, Java, Python, .NET, PostgreSQL, MariaDB, MySQL, MongoDB, SQL Server, Redis et WordPress.
- Les sources (OSV, [endoflife.date](https://endoflife.date), MSRC, KEV, EPSS) sont gratuites et sans clé. Si l'une est injoignable, la dernière lecture reste affichée avec sa date et la raison. Adresses, délai et seuils : Paramètres › Failles.
- Ce rapport ne crée pas d'alerte Santé. Seule la parution d'un correctif attendu envoie une notification.

## Installé {#installe}

Pour savoir où un logiciel est installé et en quelle version, sans vous connecter aux VM. Le rapport a une ligne par logiciel, avec sa faille éventuelle et ce qui est en retard.

1. Ouvrez la tuile **Installé** : les chiffres clés sont des filtres (tous les logiciels, les VM lues, **à mettre à jour**, **avec faille**).

   ![Les logiciels installés](images/rapports-9.png)

2. Filtrez par **Datacenter**, **Système** et **État**, ou cherchez un logiciel (`/reports/installed?q=openssl`) : une ligne par version, ses failles, ses systèmes et ses VM.

- Sous Windows, ce sont les programmes du registre.
- Pour les paquets d'une seule VM, ouvrez sa fiche, onglet [Logiciels](fiche-vm.md#logiciels).

## Réseau et tunnels {#reseau-et-tunnels}

Ce rapport dessine vos sites et les liens entre eux : VPN établi, direct, en négociation ou coupé. Chaque site a sa section, avec sa passerelle, ses ports, ses rebonds, ses hôtes, ses **VLAN** et leurs VM. **Tout le détail** déplie le reste. La marche à suivre complète est dans [Réseau](reseau.md).

## Charge et optimisation {#charge}

Faut-il plus de RAM, de CPU ou de disque ? Ce rapport répond avec des **faits** tirés de la RRD de Proxmox, un datacenter à la fois, sans jamais additionner deux datacenters. Rien n'est lu à l'ouverture : c'est vous qui lancez la lecture.

1. Ouvrez la tuile **Charge et optimisation**, choisissez le datacenter (le dernier choix est présélectionné).

2. Réglez le **nœud**, la **période** (heure, jour, semaine, mois, année) et la **valeur** (**Maximum** d'office, ou Moyenne), puis **Lancer** (une adresse avec `?dc=` se lance d'elle-même).

3. Lisez le verdict du cluster et les quatre tuiles : **CPU**, **RAM**, **Stockage**, **IOwait**, chacune avec le p95 de la période, un verdict court (« Manque de RAM », « Assez de CPU »), la projection (« plein dans ~4 mois ») et l'écart avec la période précédente.

   ![La capacité du cluster](images/rapports-10.png)

4. Suivez les **éléments limitants** (du plus grave au moins grave : constat, mesure, seuil, action proposée, quand), la **santé des nœuds** (un voyant par ressource) et les **hôtes** (un clic déplie les courbes).

### Simuler et exporter {#charge-simuler}

- **Si un nœud tombe** retire le plus gros nœud et dit si la charge tient sur les autres, sinon ce qui manque.
- **Ajouter des VM** montre le remplissage projeté. C'est un calcul local : rien n'est écrit.
- **Rafraîchir** relit le matériel des nœuds, gardé 1 heure.
- **Données brutes (zip)** télécharge les CSV (`inventaire.csv`, `vm-metrics.csv`, `node-metrics.csv`, `ceph.csv`, `source.txt`), sans jeton ni secret. Chaque tableau a aussi son bouton **CSV**.
- **Discuter avec l'IA** ouvre une conversation avec les chiffres affichés.

### Lire les tableaux {#charge-tableaux}

- **VM saturées** liste les VM à 95 % ou plus de leurs vCPU. La **carte de chaleur** couvre 7 jours × 24 heures.
- Le badge **RRD > allouée** montre les VM dont la RAM lue dans la RRD dépasse la RAM allouée de plus que le seuil (105 %).
- Les barrettes de RAM des hôtes sont lues par l'IPMI, sinon par la clé SSH de maintenance.
- Les chiffres de **Ceph** sont ceux de l'heure de la lecture, pas de la période.

### Capacité : les sections {#charge-capacite-sections}

Sous le haut de page de chaque datacenter, des sections se déplient. L'infobulle d'un chiffre donne sa source, sa période, son pas et sa valeur.

- **Répartition du CPU** compare les cœurs utilisés par les VM dev, ci et autre aux cœurs et aux threads des hôtes. Chaque hôte montre ses 5 VM les plus gourmandes.
- **Contention** donne la pression CPU (PSI) par nœud, et **Disques** l'IOwait par nœud.
- **Builds simultanés** et **VM saturées** comptent des heures : par nombre de builds en même temps, et à saturation.
- **RAM** compare la RAM allouée à la RAM physique qui resterait si un nœud tombe.
- **Alimentation** reste « pas encore lue » tant que l'IPMI et la référence ne sont pas lus.

### Prévoir un nouveau CPU {#charge-cpu-cible}

- Dans le détail d'un hôte, un administrateur saisit le CPU commandé (modèle, cœurs, threads). La page ajoute la charge et la marge avec ce CPU, et dit si le cluster tient sans son plus gros nœud.
- **Enregistrer comme référence** garde les chiffres de capacité, puis **Avant / après** montre les écarts. Une seule référence est active, et 5 sont gardées d'office (« Charge : références gardées »).
- Ces données restent dans {app} : rien n'est écrit sur Proxmox.

### Recommandations {#charge-recommandations}

**Recommandations** propose des gestes calculés d'après ce rapport, **sans IA**. Chaque carte donne un constat chiffré, le geste proposé et un bouton vers la section ou l'outil concerné. Les 6 plus importantes sont visibles, et une recommandation déjà réglée passe en **Fait**.

- Pour Ceph : un hôte trop plein, 3 copies sur 3 hôtes à OSD alors qu'un nœud n'en a pas, des pools sur des OSD de classes mélangées, un OSD lent.
- Pour les nœuds et les VM : l'attente E/S d'un nœud, l'écart de RAM entre nœuds, les VM avec plus de vCPU que les cœurs utilisés au pic.
- Les seuils se règlent dans Paramètres › Interface (« Charge : … »).

### Demander à l'IA {#charge-ia}

- **Demander à l'IA** envoie un **résumé chiffré** du rapport et les axes cochés. L'envoi ne contient ni mot de passe, ni clé, ni nom de jeton, ni adresse. Les noms de datacenters, de nœuds, de VM et de pools sont remplacés par des alias, puis rétablis dans la réponse.
- La réponse s'affiche par axe, avec **Copier** et **Ça ne s'applique pas**. L'IA propose, rien n'est appliqué.
- Si le bouton est grisé, il dit pourquoi : l'IA n'est pas configurée (**Régler l'IA**), rien n'est encore lu, ou les chiffres de capacité manquent.
