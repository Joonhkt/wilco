# {app} — documentation

{app} réunit trois espaces, chacun avec son aide :

- **Infrastructure** sert à piloter les **datacenters Proxmox VE** et les **serveurs Proxmox Backup Server** depuis un seul endroit.
- **Labo** donne des environnements de test en libre-service.
- **Clients** sert à suivre et à dépanner les clients.

L'aide se lit dans l'application, par le menu **Aide** limité à vos espaces, et dans `docs/`. Les captures viennent de la démo (« Paris DC1 » en production, « Lyon Lab » en test, « Metz » pour les clients, « PBS Paris ») : leurs noms et leurs chiffres sont fictifs.

![Tableau de bord](images/dashboard.png)

Chaque section ci-dessous est une aide, dont la première page est l'accueil. Les pages de « Commun » s'ajoutent à chacune ([ajouter une page](developpement.md#documentation)).

## Infrastructure

Pour l'équipe infrastructure : administrateurs, opérateurs Proxmox, lecture seule.

- [L'espace Infrastructure](espace-infrastructure.md) — à qui il sert, par où commencer.

### Mettre en place

- [Installation](installation.md) — conteneurs, configuration, connexion, mises à jour.
- [Premiers pas](premiers-pas.md) — jetons d'API, ajout d'un datacenter ou d'un PBS.
- [Sécurité et garde-fous](securite.md) — rôles, armement, une fenêtre par action, audit.
- [Droits](droits.md) — rôles, fonctions, périmètres et « voir comme ».
- [Paramètres](parametres.md) — délais, seuils et options réglables.
- [Intégrations](integrations.md) — messagerie, Teams, Odoo et connecteurs de l'espace Clients.

### Utiliser

- [Tableau de bord](dashboard.md) — widgets à arranger, charge par nœud, pastilles de connexion.
- [Datacenters et nœuds](datacenters.md) — les nœuds de chaque datacenter et la fiche d'un nœud.
- [Pilotage](pilotage.md) — pour la direction : usage du labo, coûts, décision d'achat.
- [Santé](sante.md) — ce qui est vérifié, les seuils, que faire.
- [Inventaire](inventaire.md) — recherche, filtres, actions groupées.
- [Créer une VM](creer-une-vm.md) — pas à pas, en 7 étapes illustrées.
- [Docker](docker.md) — conteneurs et piles des VM : connexion, actions, édition, journaux, terminal.
- [Journaux](journaux.md) — nœuds, VM et conteneurs : recherche, Top 5, alertes sur motif.
- [Fiche VM et console](fiche-vm.md) — tout sur une VM, console comprise.
- [Outils](outils.md) — évacuer, réintégrer, rééquilibrer, déplacer des disques.
- [Modèles d'application](modeles-applications.md) — installer une application dans une VM depuis un modèle, par l'écran ou MCP.
- [Rapports](rapports.md) — capacité de PRA, mises à jour, Ceph, réseau.
- [Réseau](reseau.md) — sites, liens, VLAN, ports ouverts, tunnels, pare-feu, UniFi.
- [Reverse proxy](reverse-proxy.md) — sites de Traefik et HAProxy : nom → IP:port, accès à donner.
- [Ceph](ceph.md) — état, capacité, OSD, et que faire selon le message.
- [Proxmox Backup Server](pbs.md) — datastores, contenu, droits du jeton, jobs.
- [Tâches, opérations, audit et exports](taches-audit.md) — suivi des tâches, opérations, journal d'audit, export CSV.
- [Liens Proxmox et équivalent CLI](liens-proxmox.md) — ouvrir Proxmox ou la commande équivalente.

### En cas de souci

- [Dépannage](depannage.md) — messages d'erreur fréquents et leurs causes.
- [Secours](secours.md) — entrer en root sans {app}, couper {app}, revenir, liste d'essai.

## Labo

Pour les développeurs, le support et les consultants : des environnements de test prêts en quelques minutes.

- [L'espace Labo](espace-labo.md) — à qui il sert, par où commencer, les mots du labo.
- [Guide du labo](labo.md) — créer, utiliser et prolonger un environnement.
- [{app} par Claude (MCP)](labo-mcp.md) — Claude Code lit l'infrastructure, crée vos VM de test et fait les gestes courants (clé personnelle).
- [Outils de Claude par zone](mcp-outils.md) — les outils MCP de chaque zone, avec leur effet.
- [Outils du serveur MCP](mcp-changelog.md) — la liste des outils, zone par zone, et ce que rend chacun.

### Pour les administrateurs

- [Administration du labo](labo-admin.md) — réglages, garde-fous, modèles, quotas, demandes.

### Faire évoluer l'application

- [Développement](developpement.md) — architecture, faux Proxmox, tests, conventions.

## Clients

Pour le support, les consultants et les opérateurs clients.

- [L'espace Clients](espace-clients.md) — à qui il sert, par où commencer, les mots de l'espace.
- [Guide de l'espace Clients](clients.md) — accueil, fiche client, contrôles, opérations.

### Pour les administrateurs

- [Administration de l'espace Clients](clients-admin.md) — registre, catalogue des opérations, déploiement, destruction.

## Commun

Utile à tous, ajouté à chaque aide.

- [Fonctions par menu](fonctions.md) — chaque menu de la barre latérale, ses fonctions et leur page d'aide.
- [Navigation et raccourcis](navigation.md) — espaces, barre latérale, palette Ctrl+K, thème, Corbeille.
- [Mon compte](compte.md) — identité, mot de passe, droits.
- [Thèmes](themes.md) — choisir son thème, thème par défaut, ajouter un thème en .zip.
- [Numéro des opérations](numeros.md) — lire un n° comme 11131.26A-42, objets et fonctions.
- [Exporter et importer la configuration](configuration.md) — parties, secrets chiffrés ou exclus, vérification avant import.
- [État de {app}](etat-wilco.md) — schéma de flux : cœur, base, portail, connecteurs, alertes.
- [Architecture de {app}](architecture.md) — les pièces, deux schémas, glossaire (PDP, PEP, tunnel, coffre, passkeys).
- [Mesures et Prometheus](metriques.md) — historique fin des graphiques, page /metrics, exporteur et mesures.
