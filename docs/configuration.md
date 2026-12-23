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
- **Remplacer** retire aussi ce qui n'est pas dans le fichier. Votre compte est toujours gardé, de même qu'un datacenter que **Supprimer** refuse, comme celui du labo. La vérification nomme les lignes liées qu'un retrait effacerait.
- Un réglage importé porte le nom de la personne qui importe et la date de l'import.

### Droits nécessaires {#import-droits}

- Importer les droits demande la fonction **Droits et comptes**.
- Importer les droits, les datacenters ou les intégrations demande l'armement de chaque datacenter.
- L'export et l'import sont notés au journal d'audit.

### Pourquoi un import est refusé {#import-refus}

- Le fichier n'a pas été vérifié, ou quelque chose a changé depuis : le fichier, la configuration, les parties cochées ou leur mode. Il faut alors vérifier de nouveau.
- Le fichier vient d'une version plus récente de {app}. Une version égale ou plus ancienne est acceptée.
- Le fichier dépasse la taille maximale (`securite.configuration.import-max`, [Paramètres](parametres.md)).
- Une ligne est invalide : rôle à fonction inconnue, chemin HAProxy invalide, réglage inconnu ou hors limites, datacenter en http (hors démo), ligne illisible. Tout le fichier est refusé, et la vérification liste les erreurs ensemble (`securite.configuration.erreurs-affichees`).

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

## Démo

Pour essayer {app} sans Proxmox, l'image de démo importe le paquet `wilco-demo.zip` à son premier démarrage, si la base est vide. Sur une base sans datacenter, le bouton vert **Charger les données de démo** de la page fait la même chose, en fusion et sans armement.
