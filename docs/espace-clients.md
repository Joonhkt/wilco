# L'espace Clients

L'espace Clients sert à suivre et à dépanner les clients hébergés, sans passer par l'infrastructure. Il est masqué d'office : un administrateur l'affiche avec « Espace Clients » ([Paramètres](parametres.md)).

## Par où commencer

Partez de la liste de vos clients, puis ouvrez la fiche de celui qui a un souci.

1. Ouvrez **Clients** dans la barre latérale : l'**Accueil** montre les chiffres clés, puis la liste de vos clients ([détail](clients.md#laccueil)).

   ![Accueil de l'espace Clients](images/espace-clients-1.png)

2. Lisez la liste : ceux qui ont un souci sont en tête, avec leurs **Alertes** ; le filtre **Alertes** ne garde qu'eux ([détail](clients.md#laccueil)). Cliquez un client pour ouvrir sa fiche.

   ![Liste des clients](images/espace-clients-2.png)

3. Sur la fiche, le bandeau rouge dit ce qui ne va pas ; les gros boutons agissent sur le client, selon vos droits ([détail](clients.md#la-fiche-dun-client)).

   ![Fiche d'un client](images/espace-clients-3.png)

4. Ouvrez **Contrôles** : chaîne d'accès, disponibilité, volumes, sauvegardes ([détail](clients.md#controles)).

   ![Contrôles](images/espace-clients-4.png)

5. Ouvrez **Opérations** : les opérations du catalogue, suivi en direct ([détail](clients.md#operations)).

   ![Opérations](images/espace-clients-5.png)

6. Ouvrez **Historique** : qui a fait quoi, et quand ([détail](clients.md#historique)).

   ![Historique](images/espace-clients-6.png)

7. Dans le menu **⋯**, **Reproduire au labo** ouvre un environnement de test avec la version du client ([détail](clients.md#reproduire-au-labo)).

   ![Menu de la fiche](images/espace-clients-7.png)

## Bon à savoir {#bon-a-savoir}

- Un service non réglé (Semaphore, Guacamole, Uptime Kuma) ne bloque rien. La fiche le signale.
- Ouvrir une fiche n'appelle aucun service. **Vérifier tout** relance les contrôles.
- Sous les contacts de la synthèse, la ligne **Portail** donne le compte du client pour le portail ([détail](clients.md#compte-du-portail)).
- Le [Guide de l'espace Clients](clients.md) reprend tout pas à pas.

## À qui il sert

Ces rôles intégrés ouvrent l'espace, avec plus ou moins de gestes.

| Rôle | Ce qu'il fait |
|---|---|
| Support client | Ses clients : Guacamole, démarrer ou arrêter une VM, relancer un service, reproduire au labo. |
| Opérateur client | Tous ses clients, mises à jour, **déploiement**, **destruction**, **registre** et **catalogue des opérations**. |
| Admin infra | Tout. |

Chacun ne voit **que ses clients** : tous, ceux d'un datacenter, un seul client ou une VM. Cela se règle dans la page Droits ([détail](clients-admin.md#droits-par-client)).

## Les mots de l'espace Clients

Ce vocabulaire est celui des écrans et du reste de l'aide.

| Mot | Ce que c'est |
|---|---|
| Client | Une fiche du **registre**, liée à son **pool** Proxmox et à son datacenter. |
| Code | L'identifiant court (`acme`), souvent le nom du pool : droits et adresses (`/clients/acme`). |
| Registre | La liste des clients, importée de Semaphore ou des pools, ou reprise depuis les VLAN ([Clients détectés](clients-admin.md#clients-detectes)). |
| Alerte | VM arrêtée, sauvegarde absente ou ancienne, sonde Uptime Kuma en panne. |
| Dernière mise à jour | La dernière mise à jour réussie (templates Semaphore de mise à jour). |
| Armer | Production : avant un geste sur une VM, on arme le datacenter (code, tracé). |
| Opération | Un template Semaphore du catalogue, suivi en direct. |
| Niveaux 1 et 2 | Gros boutons : niveau 1 (« Opérer les clients » : relancer l'application, le VPN, tout vérifier), niveau 2 (« Mettre à jour les clients » : redémarrer, arrêter, démarrer, mettre à jour l'application du client). |
| Contrôles | VPN, services, certificat, volumes, sauvegardes, restauration, règles du pare-feu, version : lus en fond toutes les 30 min ([détail](clients.md#verifications)). |
