# Exporter et importer la configuration

Un fichier `.zip` peut contenir toute la configuration de {app}. Il sert à la remettre en place après un incident, ou à préparer un autre {app} sans tout ressaisir. La page **Administration › Exporter / Importer** est réservée à l'administrateur.

![Exporter et importer la configuration](images/page-configuration.png)

## En résumé {#en-resume}

- **[Exporter](#exporter)** : choisir ce que le fichier emporte, avec ou sans les secrets.
- **[Importer](#importer)** : vérifier un fichier, puis fusionner ou remplacer partie par partie.
- **[Base complète](#base-complete)** : reprendre {app} à l'identique, audit et comptes compris.
- **[Démo](#demo)** : charger les données de démonstration.

## Exporter

Vous choisissez les parties à emporter et ce que deviennent les secrets. L'export ne modifie rien.

1. Ouvrez **Administration › Exporter / Importer** : la carte **Exporter la configuration** est à gauche.

   ![Exporter / Importer](images/configuration-1.png)

2. Cliquez **Exporter**, puis cochez les parties voulues (**Réglages**, **Datacenters et PBS**, **Droits et groupes**, **Thèmes et marque**, **Programmations**, **Profils de pare-feu**, **Intégrations et clés SSH**, **Base complète**).

   ![Parties à exporter](images/configuration-2.png)

3. Choisissez les secrets : **Exclus** (le fichier n'en contient aucun) ou **Chiffrés par un mot de passe d'export**.

   ![Secrets exclus ou chiffrés](images/configuration-3.png)

4. Cliquez **Exporter** : le fichier `wilco-config-<date>.zip` se télécharge (`manifeste.json` et un JSON par partie).

### Ce que contient chaque partie {#export-parties}

- **Droits et groupes** emporte aussi les groupes d'objets.
- **Datacenters et PBS** emporte aussi les hôtes Docker : adresse, compte, dossier des piles et clé d'hôte retenue.
- **Intégrations et clés SSH** réunit la messagerie, Teams, Odoo, les connecteurs des Clients, le reverse proxy et les clés SSH de Docker et des nœuds. Les clés SSH privées ne partent que chiffrées.

### Les secrets {#export-secrets}

- Un secret n'est jamais écrit en clair : il est chiffré (AES-GCM, clé tirée du mot de passe) ou absent.
- Avec **Exclus**, il faut reconnecter les datacenters et les intégrations après l'import. Les clés SSH déjà en place sont gardées.
- Avec **Chiffrés par un mot de passe d'export**, le mot de passe a 8 caractères au moins (réglable dans les [Paramètres](parametres.md)). Il n'est jamais enregistré : **perdu, il ne se récupère pas**.
- Ce choix demande aussi la fonction **Droits et comptes** et l'armement de chaque datacenter, dans la même fenêtre.

## Importer

L'import commence toujours par une vérification : vous voyez ce qui va changer avant de décider. Le fichier s'applique en entier, ou pas du tout.

1. Cliquez **Importer** puis **Parcourir**, et choisissez le fichier : il est vérifié partie par partie, rien n'est modifié.
2. Si les secrets sont chiffrés, tapez le mot de passe d'export, puis cliquez **Vérifier**.
3. Chaque partie dit ce qu'elle ajoute, remplace, laisse inchangé, retire ou ignore : décochez-la pour ne pas l'importer, choisissez **Fusionner** ou **Remplacer**.

   ![Vérification du fichier](images/configuration-4.png)

4. Armez chaque datacenter demandé (dans la fenêtre), puis cliquez **Importer** : les parties cochées s'appliquent en une seule fois ; si l'une échoue, rien n'est modifié.

### Fusionner ou remplacer {#import-modes}

- **Fusionner** ajoute et met à jour. Un groupe d'objets de même nom est rapproché, pas ajouté en double.
- **Remplacer** retire aussi ce qui n'est pas dans le fichier. Votre compte est toujours gardé (ses droits sont ceux du fichier), de même qu'un datacenter que **Supprimer** refuse, comme celui du labo. La vérification nomme les lignes liées qu'un retrait effacerait.
- Un datacenter ou un PBS garde son numéro. S'il est déjà pris ici par un autre, il reçoit le numéro libre suivant et la vérification le dit.
- Un droit ou une programmation du fichier ne prend jamais la place de ceux d'une autre personne ou d'une autre programmation d'ici : il est ajouté.
- Un réglage importé porte le nom de la personne qui importe et la date de l'import.
- Un hôte Docker ajouté, ou dont l'adresse ou l'empreinte change, attend que vous [cochiez son empreinte](docker.md) avant toute action.
- Une programmation ajoutée ou modifiée arrive **arrêtée**, au nom de la personne qui importe : réactivez-les une par une.
- Un compte désactivé ou retiré par le fichier perd ses jetons d'API et ses signatures de passkey, comme depuis la page **Droits**. Une personne à qui le fichier enlève un droit perd ses signatures de passkey.
- Un administrateur déjà présent garde son mot de passe et son adresse e-mail : ceux du fichier sont ignorés, et la vérification le dit.

### Droits nécessaires {#import-droits}

- Importer les droits demande la fonction **Droits et comptes**.
- Importer les droits, les datacenters ou les intégrations demande l'armement de chaque datacenter et de chaque PBS.
- L'export et l'import sont notés au journal d'audit.
- La vérification est notée aussi. Elle nomme les comptes, les groupes, les rôles et les droits que le fichier ajoute, change ou retire.
- Sans la fonction **Droits et comptes** ou sans armement, la vérification ne compare pas les secrets du fichier avec ceux d'ici, et le dit.

### Pourquoi un import est refusé {#import-refus}

- Le fichier donne ou retire l'administration alors qu'un autre administrateur existe : faites-le depuis la page [Droits](droits.md), où il confirme.
- Plus aucun administrateur ne pourrait se connecter après l'import : par exemple **Remplacer** les droits avec un fichier sans secrets. Exportez avec les secrets chiffrés, ou choisissez **Fusionner**.
- Le fichier n'a pas été vérifié, ou quelque chose a changé depuis : le fichier, la configuration, les parties cochées ou leur mode. Il faut alors vérifier de nouveau.
- Le fichier vient d'une version plus récente de {app}. Une version égale ou plus ancienne est acceptée.
- Le fichier dépasse la taille maximale (`securite.configuration.import-max`, [Paramètres](parametres.md)).
- Le fichier désactiverait l'armement de la prod par passkey, ou remplace toute la base alors qu'il est activé : désactivez-le d'abord dans Paramètres, avec votre passkey ([Mon compte](compte.md#passkeys)).
- Le fichier sortirait un datacenter ou un PBS de la production alors que l'armement par passkey est activé : changez d'abord sa protection sur sa fiche, avec votre passkey.
- Une ligne est invalide : rôle à fonction inconnue, chemin HAProxy invalide, réglage inconnu ou hors limites, datacenter en http (hors démo), ligne illisible. Tout le fichier est refusé, et la vérification liste les erreurs ensemble (`securite.configuration.erreurs-affichees`).

### Quand une adresse change {#import-adresses}

Un secret gardé ici ne part jamais vers une adresse pour laquelle il n'a pas été saisi. Si le fichier change l'adresse, le compte ou la vérification TLS d'un datacenter, d'un PBS, d'une intégration ou d'un réglage à secret (Loki, Prometheus, Grafana), le secret est effacé. La vérification le dit : saisissez-le à nouveau après l'import.

### Ce qui n'est jamais importé {#import-jamais}

- L'[adresse de l'application](parametres.md#adresse-application) n'est pas importée, car elle change les liens des mails et les adresses de retour des connexions. La partie Paramètres le dit, avec le bouton **Régler l'adresse**.
- Un groupe d'objets « repris » d'un ancien fichier n'est pas importé, ni ses objets, ni les droits donnés sur lui, car il élargirait les droits. Un objet d'une nature inconnue ici ne l'est pas non plus. La vérification et le journal d'audit les nomment : recréez-les à la main.

## Base complète

Cette option emporte toute la base PostgreSQL, avec l'audit, les tâches, les rapports et les comptes. Choisissez-la pour déménager {app} ou le reprendre à l'identique, pas pour copier quelques réglages. Dans les deux sens, chaque datacenter doit être armé.

- **Exporter** : cochez **Base complète**. Les secrets sont alors toujours **chiffrés par le mot de passe d'export**.
- **Importer** : cochez **Base complète**, puis tapez le code de confirmation affiché une fois le fichier vérifié. **Toute la base est remplacée** et tout le monde est déconnecté.
- Avant le remplacement, {app} sauvegarde la base dans le dossier des données de l'API (`pre-import-<date>.dump.enc`, chiffrée avec la clé de l'API). Si l'import échoue, elle est remise d'elle-même.
- Les 3 dernières de ces sauvegardes sont gardées 30 jours (`securite.configuration.sauvegardes-gardees`, `securite.configuration.sauvegardes-jours`).
- Un fichier d'une version plus ancienne est migré après la restauration. Un fichier plus récent est refusé avant toute écriture.
- Seules les **lignes** du fichier sont reprises, dans les tables de {app}. Ses fonctions, ses déclencheurs et ses autres objets ne sont jamais exécutés.
- Le remplacement est refusé tant qu'une tâche est en cours ou en attente : le message les nomme. Une tâche « en cours » venue du fichier est marquée interrompue.
- Rien ne part tout seul avec d'anciennes dates. Les actions programmées du fichier arrivent arrêtées, les snapshots en attente de suppression sont gardés et les maintenances programmées sont annulées. Un environnement de labo expiré garde son délai de grâce.
- Un secret du coffre dont l'adresse n'est plus la même dans le fichier est effacé : saisissez-le à nouveau.

## Démo

Pour essayer {app} sans Proxmox, l'image de démo importe le paquet `wilco-demo.zip` à son premier démarrage, si la base est vide. Sur une base sans datacenter, le bouton vert **Charger les données de démo** de la page fait la même chose, en fusion et sans armement.
