# L'espace Infrastructure

L'espace Infrastructure réunit tous vos datacenters Proxmox VE et vos serveurs Proxmox Backup Server au même endroit. Vous y voyez ce qui tourne et ce qui demande un regard, et vous y lancez les opérations, les outils et les rapports.

![Tableau de bord](images/dashboard.png)

## À qui il sert

Ce que vous pouvez y faire dépend de votre rôle, et parfois d'un périmètre.

| Qui | Ce qu'il peut faire |
|---|---|
| Admin infra (rôles Entra DevOps et IT, compte de configuration) | Tout, administration comprise. |
| Opérateur Proxmox (rôle Entra Proxmox) | Toutes les opérations, sans administrer les datacenters. |
| Opérateur infra | Les opérations courantes sur les VM de son périmètre. |
| Lecture infra (rôle Entra Support) | Tout voir de son périmètre, sans rien modifier. |
| Rôle personnalisé | Les fonctions cochées, sur son périmètre. |

Les pages [Droits](droits.md) et [Sécurité et garde-fous](securite.md) donnent le détail.

## Par où commencer

Suivez ces quatre étapes sur une nouvelle installation. Si {app} est déjà en place, commencez à la troisième.

1. **Installer** : [Installation](installation.md).
2. **Premiers pas** : [jeton d'API et datacenter](premiers-pas.md).
3. **Faire le tour** : [Tableau de bord](dashboard.md), [Datacenters](datacenters.md), [Santé](sante.md).
4. **Agir sur une VM** : [Inventaire](inventaire.md), puis [Créer une VM](creer-une-vm.md) ou la [fiche VM](fiche-vm.md).

La page [Fonctions par menu](fonctions.md) dit ce que permet chaque menu.

## À retenir

Ces règles valent dans tout l'espace, quelle que soit l'action.

- La **production** reste en lecture seule tant que vous ne l'**armez** pas avec un code à 4 chiffres, pour 30 min. Le **test** est armé d'office.
- Chaque action a une seule fenêtre, qui rappelle **le datacenter visé**. Une suppression demande de ressaisir le nom.
- Tout est tracé, succès comme échec ([Tâches et audit](taches-audit.md)).
- **Équivalent CLI** donne les commandes Proxmox correspondantes ([Liens Proxmox](liens-proxmox.md)).

## Les autres espaces

Le sélecteur en haut de la barre latérale passe au **Labo** et aux **Clients**. Les onglets de l'aide font de même.
