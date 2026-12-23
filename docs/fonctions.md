# Fonctions par menu

Vous cherchez où se trouve une fonction ? Cette page suit les menus de la barre latérale et renvoie, pour chaque fonction, à la page d'aide qui l'explique. Vous ne voyez dans {app} que les menus que vos [droits](droits.md) ouvrent. Le sélecteur en haut de la barre passe d'un espace à l'autre.

## En résumé {#en-resume}

- **[Espace Infrastructure](#espace-infrastructure)** : surveiller et opérer vos datacenters, vos VM et vos sauvegardes.
- **[Administration](#administration)** : régler {app}, les droits et les connexions.
- **[Espace Labo](#espace-labo)** : créer et gérer des environnements de test.
- **[Espace Clients](#espace-clients)** : suivre et dépanner les clients hébergés.
- **[Communs à tous les espaces](#communs-a-tous-les-espaces)** : gérer votre compte et trouver de l'aide.

## Espace Infrastructure

C'est l'espace le plus large. Ses menus sont présentés dans l'ordre de la barre latérale, suivis de l'administration et de la barre du haut.

![Barre latérale de l'espace Infrastructure](images/fonctions-1.png)

### Tableau de bord

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Widgets et jauges | CPU, RAM, stockage, charge par nœud, réserve N+1 | [Les widgets](dashboard.md) |
| Carte des datacenters | L'état de chaque datacenter d'un coup d'œil | [Carte](dashboard.md#carte-des-datacenters) |
| Modifier le tableau | Ajouter, déplacer ou retirer des widgets | [Modifier](dashboard.md) |
| Écran mural | Afficher le tableau en plein écran dans la salle | [Écran mural](dashboard.md#ecran-mural) |
| Pour commencer | Les premiers gestes de l'administrateur | [Pour commencer](premiers-pas.md#pour-commencer) |
| Lectures | Capacité, Direction et Support : des tableaux tout faits, selon vos droits | [Lectures](dashboard.md#lectures) |

### Santé

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Vérifications | Ce qui demande un regard, par gravité | [Santé](sante.md) |
| Seuils | Les valeurs qui déclenchent une alerte | [Ce qui est vérifié](sante.md) |
| Traiter un point | Corriger depuis l'alerte, ou l'ignorer | [Traiter un point](sante.md) |

### Datacenters

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Liste des datacenters | Une carte par datacenter, avec ses nœuds | [Datacenters](datacenters.md) |
| Fiche d'un datacenter | Nœuds, stockage, Ceph, SDN, pools, HA, réplication, mappings, sauvegardes, tâches, pare-feu, options | [Fiche d'un datacenter](datacenters.md#fiche-dun-datacenter) |
| Stockages | Ajouter, modifier, retirer un stockage, purger ses sauvegardes | [Stockages](datacenters.md#stockages) |
| Sauvegardes programmées | Créer, lancer, suivre celles du datacenter (onglet Sauvegardes) | [Fiche d'un datacenter](datacenters.md#fiche-dun-datacenter) |
| Fiche d'un nœud | État, réseau, matériel, journaux, console | [Fiche d'un nœud](datacenters.md#fiche-dun-noeud) |
| Ajouter un nœud | Fait entrer un serveur dans le cluster | [Ajouter un nœud](datacenters.md#ajouter-un-noeud) |
| Maintenance d'un nœud | Évacue, met à jour, redémarre et ramène les VM | [Maintenance](outils.md#maintenance-dun-noeud) |
| Ceph | État, capacité, OSD, pools, règles CRUSH et CephFS | [Ceph](ceph.md) |

### Inventaire

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Recherche et filtres | Retrouver une VM par nom, statut, nœud, pool, tag | [Inventaire](inventaire.md) |
| Créer une VM | Nouvelle VM, depuis une image prête ou une ISO | [Créer une VM](creer-une-vm.md) |
| Cloner | Copier une VM ou un modèle, depuis sa fiche (**…**) | [Cloner](fiche-vm.md#cloner) |
| Créer un LXC ou une pile | Les autres créations du bouton **Créer** | [Nouvelle VM](inventaire.md#nouvelle-vm) |
| Actions groupées | Démarrer, arrêter, migrer, sauvegarder plusieurs VM | [Sélection multiple](inventaire.md#selection-multiple-et-actions-groupees) |
| Fiche d'une VM | Résumé, snapshots, sauvegardes, matériel, console | [Fiche VM](fiche-vm.md) |
| Clic droit | Les actions et liens d'une ligne | [Clic droit](inventaire.md#clic-droit) |

### Docker

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Hôtes Docker | Connecte une VM qui fait tourner Docker | [Connecter un hôte](docker.md#connecter) |
| Conteneurs et piles | Liste, démarrer, arrêter, éditer une pile | [Conteneurs et piles](docker.md) |
| Journaux et terminal | Lire les logs, ouvrir un terminal dans un conteneur | [Journaux et terminal](docker.md#journaux) |

### Outils

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Nœuds | Maintenance, ajouter un nœud (accès, vérifications, réseau, cluster, matériel), réintégrer, rééquilibrer la RAM | [Outils](outils.md) ; [Ajouter un nœud](datacenters.md#ajouter-un-noeud) |
| Ceph (tuile du groupe Nœuds) | Tuile Ceph, puis l'action : configurer Ceph, redémarrer Ceph sur un nœud, réparer et vérifier (PG, cohérence), pause (noout, norebalance), OSD, pools et quotas, faire de la place, maintenance par zone | [Configurer Ceph](outils.md#configurer-ceph) ; [Faire de la place](ceph.md#faire-de-la-place) |
| VM en masse | Libérer la RAM, déplacer des disques, changer le CPU, démarrage auto, HA, système Linux, lecteur cloud-init, relancer par migration, profils de pare-feu, agent invité | [Les opérations](outils.md) |
| Planifier | Planificateurs de sauvegardes et d'actions | [Planificateur](outils.md#planificateur-de-sauvegardes) |
| Optimisations | Profil CPU des hôtes, bandeau d'abonnement | [Optimisations](outils.md#optimisations) |

### Rapports

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Capacité en cas de panne | Les VM d'un nœud en panne repartent-elles ailleurs ? | [Capacité](rapports.md#capacite-et-n1) |
| Mises à jour | Nœuds avec des paquets en attente | [Mises à jour](rapports.md#mises-a-jour) |
| Santé de Ceph | Placement groups à ajuster par pool | [Ceph](rapports.md#ceph-et-placement-groups) |
| Réseau et tunnels | Adresses, VLAN, ports ouverts, tunnels | [Réseau](reseau.md) |
| Services | Ports en écoute de chaque VM | [Services](rapports.md#services) |
| Failles | Logiciels en fin de support ou avec une faille | [Failles](rapports.md#failles) |
| Sauvegardes | VM protégées, passages, VM sans sauvegarde récente | [Sauvegardes](rapports.md#sauvegardes) |
| Installé | Un paquet cherché sur toutes les VM | [Installé](rapports.md#installe) |
| Disponibilité | Nœuds, clusters et PBS sur 30 jours, 90 jours, 12 mois | [Disponibilité](rapports.md#disponibilite) |
| Charge et optimisation | Pics, carte de chaleur, VM saturées | [Charge](rapports.md#charge) |
| Écrans muraux | Plusieurs murs, chacun avec son adresse | [Écrans muraux](rapports.md#ecrans-muraux) |

### Journaux

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Lire les journaux | Lignes des nœuds, des VM et des conteneurs | [Lire](journaux.md#lire) |
| Alertes sur motif | Prévient quand un texte revient trop souvent | [Alertes](journaux.md#alertes) |

### Sauvegardes

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Serveurs PBS | État, capacité, droits du jeton | [Proxmox Backup Server](pbs.md) |
| Datastores | Contenu, snapshots, nettoyage, vérification | [Contenu d'un datastore](pbs.md#contenu-dun-datastore) |
| Jobs | Sauvegarde, synchronisation, vérification | [Jobs](pbs.md#jobs-du-pbs) |
| Sauvegardes d'une VM | Sauvegarder, parcourir les fichiers, restaurer | [Fiche VM](fiche-vm.md#sauvegardes) |

### ISO et images

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| ISO | Envoyer, télécharger, déplacer ou copier une ISO | [Page ISO](inventaire.md) |
| Modèles cloud-init | Images prêtes pour créer une VM en quelques minutes | [Modèles](inventaire.md#modeles-cloud-init) |

### Pilotage

Pour la direction, c'est la seule page de la barre, avec l'aide et son compte.

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Usage et coûts du labo | RAM, équipes, tendance, coût mensuel | [Pilotage](pilotage.md) |
| Décision d'achat | Dans combien de semaines acheter, et quoi | [Que lire](pilotage.md) |

### Reverse proxy, Liens web, Aide

Reverse proxy se trouve en haut de la barre, après Docker. Liens web et l'aide sont en bas, au-dessus des Tâches.

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Reverse proxy | Sites de Traefik et HAProxy : nom vers IP et port ; ajouter, modifier, retirer un site | [Reverse proxy](reverse-proxy.md) |
| Liens web | Ouvrir Proxmox ou PBS, ou voir la commande équivalente | [Liens Proxmox](liens-proxmox.md) |
| Aide | Cette aide, avec sa recherche | [Navigation](navigation.md) |

### Tâches

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Mes actions | Ce que vous avez lancé, en cours et terminé | [Tâches](taches-audit.md#bandeau-des-taches) |
| Tâches Proxmox | Les tâches de tous les datacenters, en liste ou en frise | [Tâches Proxmox](taches-audit.md#taches-proxmox) |
| Conversations | Vos « Expliquer » et leurs solutions | [Conversations](taches-audit.md#conversations) |
| Page d'une opération | Étapes, journal, interrompre, reprendre, réessayer | [Opération](taches-audit.md#page-dune-operation) |
| Tâches programmées | Les opérations prévues pour plus tard | [Programmées](taches-audit.md#programmees) |
| Opérations | L'historique des opérations lancées depuis {app} (onglet par défaut) | [Opérations](taches-audit.md#jobs-historique) |

### Administration

Le bouton est en pied de barre. Il n'apparaît que si vos droits le permettent.

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Paramètres | Délais, seuils et options, sans redéployer | [Paramètres](parametres.md) |
| Intégrations | Messagerie, Teams, Odoo, connecteurs | [Intégrations](integrations.md) |
| Ajouter une prod | Relier une prod hors de la stack par son connecteur | [Une prod hors de la stack](installation.md#connecteur-distant) |
| Datacenters et PBS | Ajouter ou modifier un datacenter, un PBS, un jeton | [Premiers pas](premiers-pas.md) |
| Certificats | Échéances, import, ACME | [Certificats](securite.md#certificats) |
| État de {app} | Cœur, base, portail et connecteurs | [État de {app}](etat-wilco.md) |
| Droits | Comptes, rôles, périmètres, « voir comme » | [Droits](droits.md) |
| Droits › Personnes | Comptes, rôles et périmètres de chacun, « voir comme » | [Comptes](droits.md#comptes) |
| Droits › Rôles | Les rôles intégrés et les vôtres, avec leurs fonctions | [Rôles](droits.md#roles-integres) |
| Droits › Personnes › demandes d'accès (en haut) | Accepter ou refuser un groupe relié qui ferait une personne admin | [Demande d'accès](droits.md#demande-d-acces) |
| Droits › Objets | Groupes d'objets (VM, pools, stockages…) sur lesquels donner un droit | [Objets](droits.md#groupes-d-objets) |
| Droits › Groupes reliés | Relie un groupe Entra ID ou annuaire à un rôle | [Groupes reliés](droits.md#connexion-par-openid-ou-par-l-annuaire) |
| Droits › Clés API/MCP | Les clés actives de chacun : droits, révocation | [Clés API/MCP](droits.md#la-page) |
| Exporter / Importer | Sauvegarder ou restaurer la configuration | [Configuration](configuration.md) |
| Journal d'audit | Qui a fait quoi, et quand | [Audit](taches-audit.md) |
| Corbeille | Restaurer ce qui a été supprimé, 30 jours | [Corbeille](taches-audit.md#corbeille) |

### Barre du haut

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Rechercher | Une page, un outil, une VM (F1 ou Ctrl+K) | [Palette](navigation.md) |
| Pastilles de connexion | Le lien avec chaque datacenter et PBS | [Connexion](navigation.md#connexion-aux-infrastructures) |
| Cloche | Ce qui demande votre attention | [Cloche](navigation.md#cloche) |
| Tâches | Vos opérations en cours et terminées | [Bandeau des tâches](taches-audit.md#bandeau-des-taches) |
| Thème clair ou sombre | Change l'affichage pour vous seul | [Thèmes](themes.md) |
| Votre nom | Mon compte et déconnexion | [Mon compte](compte.md) |
| Où recevoir chaque alerte | Par famille : cloche, mail, Teams, webhook | [Mon compte](compte.md#etapes) |
| Mes destinations | Votre Teams et votre webhook pour les notifications | [Mon compte](compte.md#etapes) |

## Espace Labo

Les deux premiers menus servent à tous les utilisateurs du labo. Les autres demandent le droit d'administrer le labo ou d'accorder des prolongations.

![Barre latérale de l'espace Labo](images/fonctions-2.png)

| Menu | Ce qu'il fait | Aide |
|---|---|---|
| Mon labo | Vos environnements de test, leur état et leur durée de vie | [Mon labo](labo.md#mon-labo) |
| Nouvel environnement | Crée un environnement à partir d'un modèle | [Créer un environnement](labo.md#creer-un-environnement) |
| Tous les environnements | Ceux de toute l'équipe, pour les administrateurs | [Tous les environnements](labo-admin.md#tous-les-environnements) |
| Prolongations | Accorde ou refuse les demandes de durée | [Demandes](labo-admin.md#demandes-de-prolongation) |
| Templates et modèles | Modèles d'environnement, tailles des VM seules | [Templates et modèles](labo-admin.md#templates-et-modeles) |
| Réglages du labo | Où créer, durée de vie, quotas, garde-fous | [Réglages](labo-admin.md#reglages-du-labo) |

## Espace Clients

Ces menus vont du suivi quotidien des clients à la création de leur environnement. Certaines fonctions s'ouvrent depuis un autre menu, indiqué entre parenthèses.

![Barre latérale de l'espace Clients](images/fonctions-3.png)

| Menu | Ce qu'il fait | Aide |
|---|---|---|
| Accueil | Tous les clients et leur état | [L'accueil](clients.md#laccueil) |
| Alertes | Ce qui demande une action chez un client | [Alertes](clients.md) |
| Nouveau client | Déploie l'environnement d'un nouveau client | [Déployer](clients-admin.md#deployer-un-nouveau-client) |
| Registre | La fiche de chaque client, import en lot | [Registre](clients-admin.md#le-registre-des-clients) |
| Clients détectés (dans le Registre) | Les clients reconnus à leurs VLAN, à reprendre en un clic | [Détectés](clients-admin.md#clients-detectes) |
| Composer un environnement (dans le Registre) | Machines, applications et surveillance d'un client, en 5 étapes | [Composer](clients-admin.md#composer-un-environnement) |
| Paquets d'application (Paramètres › Clients) | Les paquets installés sur les machines d'un client | [Paquets](clients-admin.md#paquets-dapplication) |
| Catalogue | Les opérations proposées sur un client | [Catalogue](clients-admin.md#le-catalogue-des-operations) |
| Fiche d'un client (depuis l'Accueil) | Synthèse, contrôles, opérations, réseau, historique | [La fiche](clients.md#la-fiche-dun-client) |
| Partenaires (depuis le Registre) | Les partenaires et leurs clients | [Partenaires](clients.md#partenaires) |

## Communs à tous les espaces

Ces fonctions restent disponibles quel que soit l'espace ouvert.

| Fonction | Ce qu'elle fait | Aide |
|---|---|---|
| Aide | L'aide de l'espace, pages communes comprises | [Navigation](navigation.md) |
| Mon compte | Identité, mot de passe, clés SSH, passkeys, notifications par canal, clés API/MCP et leurs mandats | [Mon compte](compte.md) |
| Claude Code | Piloter le labo par une clé personnelle (MCP) | [{app} par Claude](labo-mcp.md) |
