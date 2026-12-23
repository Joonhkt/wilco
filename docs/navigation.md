# Navigation et raccourcis

Cette page vous aide à vous repérer dans {app} et à aller plus vite. Vous y trouverez comment le menu est rangé, comment tout rechercher au clavier, et ce que veulent dire la cloche, les pastilles et les courbes en direct que vous voyez partout.

## En résumé {#en-resume}

- **[Espaces et menu](#espaces-et-barre-laterale)** : passer de l'infrastructure au labo ou aux clients.
- **[Palette Ctrl+K](#palette-ctrl-k)** : trouver une VM, une page ou un client, et lancer une action.
- **[Raccourcis clavier](#raccourcis-clavier)** : ouvrir une page sans la souris.
- **[Filtres](#listes-deroulantes-et-filtres)** : réduire une liste à ce qui vous intéresse.
- **[Cloche](#cloche)** : voir ce qui demande votre attention.
- **[Connexion aux infrastructures](#connexion-aux-infrastructures)** : repérer un datacenter ou un PBS qui ne répond plus.
- **[En direct](#en-direct)** : lire l'activité des dernières minutes.

## Les étapes {#etapes}

En cinq étapes, faites le tour de ce qui est présent sur toutes les pages.

1. En haut de la barre latérale, choisissez l'espace (**Infra**, **Labo**, et **Clients** si un administrateur l'a affiché), puis une page du menu.

   ![Les espaces et le menu](images/navigation-1.png)

2. Tapez **F1** (ou **Ctrl+K**) puis quelques lettres : une VM, un nœud, un datacenter, une page ou une aide.

   ![La recherche](images/navigation-2.png)

3. Tapez **/** pour les commandes : **Créer**, **Nouvel environnement**, thème clair ou sombre, pages.

   ![Les commandes](images/navigation-3.png)

4. Cliquez la **cloche** pour voir les alertes, les tâches en échec et les demandes qui vous concernent.

   ![La cloche](images/navigation-4.png)

5. Cliquez votre nom pour ouvrir **Paramètres du compte**. L'interrupteur soleil et lune change le thème clair ou sombre.

   ![Le compte et le thème](images/navigation-5.png)

## Bon à savoir {#bon-a-savoir}

- Vous ne voyez que les espaces, les pages et les actions que vos droits ouvrent.
- Une adresse inconnue affiche **Page introuvable**, une page refusée **Accès refusé**. Une erreur imprévue propose **Réessayer** et donne une référence pour le support.
- En « voir comme », le menu, la palette et l'aide sont ceux de la personne vue, sans rien d'administratif.

## Espaces et barre latérale {#espaces-et-barre-laterale}

{app} est rangé en trois espaces, chacun avec son menu. Si vous en avez plusieurs, vous en changez en haut de la barre latérale.

- **Infrastructure** : **Tableau de bord**, **Santé**, **Datacenters**, **Inventaire**, **Docker** et **Reverse proxy**, puis **Outils**, **Rapports**, **Journaux**, **Sauvegardes** et **ISO et images**.
- **Labo** : *Mon labo* et *Nouvel environnement*, puis les pages des gestionnaires : **Tous les environnements**, **Demandes de prolongation**, **Templates et modèles**, **Réglages du labo** ([Labo](labo.md), [Administration du labo](labo-admin.md)).
- **Clients** : *Accueil*, *Nouveau client*, *Registre* et *Catalogue* ([Espace Clients](espace-clients.md), [Administration](clients-admin.md)).
- En bas de la barre, vous trouvez **Liens web**, **Aide**, **Tâches** et **Administration**.
- **Ceph** n'est pas dans le menu. Ouvrez-le depuis la tuile **Santé de Ceph** des **Rapports**, l'onglet **Ceph** de la [fiche du datacenter](datacenters.md#fiche-dun-datacenter) ou la palette (« Metz : Ceph ») ([Ceph](ceph.md#ouvrir-la-page)).
- Le chevron réduit la barre aux icônes. Elle l'est d'office sur un petit écran (moins de 900 px de haut ou de 1280 px de large). Votre choix est gardé par taille d'écran.
- Le **fil d'Ariane**, en haut de la page, permet de remonter (« Accueil / Datacenters / Paris / pve2 / compta2 »). Si vous venez de la fiche d'un client, **← Delta Santé** vous y ramène.

## Clic droit {#clic-droit}

Un clic droit sur une VM, un nœud, un stockage ou un datacenter ouvre ses actions et ses liens, selon vos droits ([Inventaire](inventaire.md#clic-droit)). Si vous avez coché plusieurs VM, l'action vaut pour toutes les VM cochées.

## Administration {#administration}

Le bouton **Administration**, en bas de la barre latérale, mène aux réglages de {app}. Si une seule page vous est ouverte, il l'ouvre directement. Ce tableau dit quelle fonction donne accès à chaque page.

| Groupe | Page | Adresse | Fonction ([Droits](droits.md)) |
|---|---|---|---|
| **Paramètres** | [Paramètres](parametres.md) | `/settings` | **Paramètres** (ou **Régler les coûts** : groupe Pilotage seul) |
| **Paramètres** | [Intégrations](integrations.md) | `/integrations` | **Intégrations** |
| **Infra** | **Datacenters et PBS** ([Premiers pas](premiers-pas.md#la-page-datacenters-et-pbs)) | `/infrastructure` | **Datacenters et serveurs PBS** |
| **Droits** | [Droits](droits.md) | `/rights` | **Droits et comptes** (ou **Voir comme** : lecture) |
| **Log** | Journal d'audit ([Tâches, opérations, audit](taches-audit.md)) | `/audit` | **Journal d'audit** |

### La page Administration {#la-page-administration}

- L'en-tête rappelle votre rôle et son périmètre.
- Huit tuiles mènent à Paramètres, Intégrations, Datacenters et PBS, Certificats, État de {app}, Droits, Exporter / Importer et Corbeille. **Ajouter une prod** est dessous.
- Si vous pouvez lire le journal d'audit, un bandeau résume ses 7 derniers jours et les accès refusés.

## Palette Ctrl+K {#palette-ctrl-k}

La palette est le moyen le plus rapide d'aller quelque part. **Ctrl+K** (ou **Rechercher**) trouve les pages, les réglages, l'aide, les VM, les nœuds, les datacenters, les PBS, les outils, les rapports, les environnements de labo et les clients.

![Palette de commandes](images/palette.png)

- Tapez les mots dans n'importe quel ordre, sans majuscules ni accents. Choisissez avec les flèches, puis validez avec Entrée.
- Tapez un geste et un nom (« redémarrer compta », « éteindre web ») pour lancer l'action sur la VM trouvée, avec la confirmation habituelle.
- Un client se trouve aussi par un contact (« Céline Martin → Delta Santé »), son adresse web, ses IP publiques ou un numéro de téléphone tapé sans espaces (`0199004100`).
- Un clic du milieu, ou Ctrl+clic, ouvre le résultat dans un nouvel onglet.

## Raccourcis clavier {#raccourcis-clavier}

Ces touches marchent partout, sauf quand vous écrivez dans un champ. Seules les commandes et les pages permises par vos droits sont proposées.

| Touche | Effet |
|---|---|
| **Espace**, **F1** ou **Ctrl+K** | Ouvre la recherche. Espace garde son rôle sur un bouton, un lien ou une case. |
| **/** | Ouvre les commandes : Créer (VM, LXC, Docker), Nouvel environnement, Configurer Ceph, Toutes les tâches, thème clair ou sombre, pages. Les initiales suffisent. |
| **G** puis une lettre | Ouvre une page : **A** accueil, **D** datacenters, **V** VM, **S** santé, **T** tâches, **R** rapports, **O** outils, **L** labo, **C** clients, **H** aide. |
| **?** | Liste tous les raccourcis. |

Échap referme un menu ou la palette. Il ne ferme pas une fenêtre de saisie déjà remplie : utilisez **Annuler** ou la croix.

## Listes déroulantes et filtres {#listes-deroulantes-et-filtres}

Les listes de {app} se filtrent toutes de la même façon : inventaire, tâches, audit, santé, PBS, notifications. Un clic à côté, ou **Échap**, referme le menu.

- Cochez une ou plusieurs valeurs. Plusieurs filtres se cumulent.
- Le bouton résume le filtre (« Statut : 2 sur 4 ») et reste surligné tant qu'il est appliqué. **Effacer** le retire.
- Le nombre à droite d'une valeur dit combien de lignes elle garderait.
- Au-delà de 8 valeurs, une recherche apparaît. Elle accepte aussi la valeur brute de Proxmox (`running`).
- Dans une liste à choix unique, un clic choisit et referme.

| Touche | Effet |
|---|---|
| Entrée, Espace, flèches (sur le bouton) | Ouvre le menu. |
| Flèches, Début, Fin | Passe d'une valeur à l'autre. |
| Espace ou Entrée | Coche ou choisit. |
| Échap, Tab | Referme. |

## Fenêtres, onglets et listes {#fenetres-onglets-listes}

Ces repères valent sur toutes les pages, surtout quand la place manque.

- Les onglets restent sur une seule ligne. Ceux qui ne tiennent pas passent sous **⋯**, puis les autres ne montrent plus que leur icône.
- Le bouton **CSV** d'une liste exporte ce qui est affiché, filtré et trié ([détail](taches-audit.md#export-csv-des-tableaux)).
- Dans une fenêtre, une ombre en bas ou en haut dit qu'il reste du contenu à faire défiler.

## Aide {#aide}

Chaque espace a son aide, ouverte sur un sommaire en tuiles. Les pages **Pour tous** s'ajoutent à chacune.

- Le **?** en haut à droite ouvre l'aide de l'écran où vous êtes, s'il y en a une.
- **Rechercher une page** lit aussi le texte des pages, et vous mène à la bonne section.
- Au survol d'un titre, l'icône lien copie l'adresse de la section. **Sur cette page** liste les sections d'une longue page.
- Les liens vers Proxmox et les commandes équivalentes sont dans [Liens Proxmox et équivalent CLI](liens-proxmox.md).

## Cloche des notifications {#cloche}

La **cloche**, en haut à droite, rassemble ce qui demande votre attention : alertes des clients, tâches en échec, demandes d'admin, failles critiques, nœuds injoignables. Une pastille rouge compte les nouvelles.

- Dans [Mon compte](compte.md#notifications), vous choisissez, famille par famille, ce qui arrive par la cloche, le mail, Teams ou votre webhook. **Régler mes notifications** y mène.
- Vous ne recevez que ce qui concerne vos droits : les datacenters et les clients que vous voyez, les droits ou le labo si vous les gérez.
- Une notification envoyée par mail, Teams ou webhook arrive aussi dans la cloche. Un mail qui porte un code ou un lien personnel n'y va jamais.
- Un même problème tient sur une ligne. S'il revient, sa ligne se met à jour et sonne de nouveau.
- Un clic sur une ligne ouvre sa page. **Marquer lu** la range sous **Lues**, où elle reste quelques jours (`notifications.cloche.lues`).
- Quand un nouvel admin arrive par Entra ID, sa demande d'accès s'accepte ou se refuse dans la ligne. **Accepter** demande le code à 4 chiffres.
- Les administrateurs sont aussi prévenus avant l'expiration du secret Entra ID (réglage « Alerte avant l'expiration du secret Entra ID »).
- Vous êtes prévenu quand le correctif d'une faille en attente paraît ([Failles](rapports.md#failles)).

Le panneau est relu toutes les 60 secondes (`notifications.cloche.intervalle`) et à chaque changement de page. Les opérations que vous lancez s'annoncent dans le [bandeau des tâches](taches-audit.md#bandeau-des-taches), pas ici.

## Connexion aux infrastructures {#connexion-aux-infrastructures}

En haut à droite, une pastille pour **Proxmox VE** et une pour **PBS** disent si {app} joint bien vos serveurs. Un clic liste chaque connexion, avec son état, son ping et sa version.

| Pastille | Sens |
|---|---|
| Verte, `3/3` | Tout répond. |
| Orange à badge, `3/3 Lyon` | Lyon est **dégradée**. |
| Rouge à badge, `2/3 Cobalt` | Cobalt ne répond plus (**bloquant**). |
| `… +1` | Une autre a aussi un problème. |
| Grise | Pas encore vérifié. |

- **Bloquant** : le serveur est injoignable après 2 vérifications, le jeton ou le certificat est refusé, ou la réponse est invalide.
- **Dégradé, côté cluster** : le quorum est perdu, des nœuds sont hors ligne, les versions diffèrent ou les droits du jeton sont incomplets.
- **Dégradé, côté liaison** : une réponse manque, l'[URL de secours](premiers-pas.md#url-de-secours) sert, le nœud d'entrée est muet, 2 pings sur 10 se perdent, la réponse dépasse 1000 ms ou l'horloge est décalée de plus de 30 secondes.

Le ping part toutes les 30 secondes, en lecture seule. Les seuils sont dans les [Paramètres](parametres.md). Une pastille grise et barrée veut dire que votre navigateur est déconnecté de {app}.

## En direct {#en-direct}

La pastille **En direct · 3 s** marque les tuiles et les cartes qui se mettent à jour seules, sur l'accueil, les datacenters, les nœuds et la fiche d'une VM. Rien n'est enregistré.

- Cliquez la pastille pour changer le délai : 2, 3, 5 ou 10 secondes, gardé sur ce navigateur. **Réglage du serveur** revient au délai commun.
- Cliquez une petite courbe pour ouvrir le détail : CPU, RAM, réseau et disques, ou débit, IOPS et latence pour Ceph. Vous choisissez 5, 15 ou 60 minutes, et **Pause** fige l'image.
- Si un datacenter ne répond plus, il est grisé et ses courbes s'arrêtent.

Le délai et la durée par défaut se règlent dans [Paramètres › Interface](parametres.md#interface).

## Boutons {#boutons}

Quelques signes ont le même sens partout, sur les boutons comme sur les liens.

- **→** mène à une page de {app}, **↗** ouvre un site externe comme Proxmox ou PBS.
- Un bouton grisé donne sa raison au survol.
- **Éteindre** arrête proprement une VM, **Forcer l'arrêt** la coupe.

## Thème {#theme}

L'interrupteur soleil et lune passe du clair au sombre, et votre choix est gardé. Sans choix, {app} suit votre système. Les couleurs et les formes viennent du thème choisi dans [Mon compte](compte.md), le même dans les deux modes ([Thèmes](themes.md)).
