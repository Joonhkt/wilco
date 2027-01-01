# Docker

**Docker**, dans le menu de l'espace Infrastructure, réunit les conteneurs et les piles Compose de toutes vos VM. Vous y connectez un hôte, puis vous démarrez, mettez à jour, modifiez et dépannez ses piles sans ouvrir de session SSH.

![Docker](images/page-docker.png)

## En résumé {#en-resume}

- **[Connecter un hôte](#connecter)** : donner accès à {app}, en lecture seule ou en lecture et écriture.
- **[Voir les conteneurs et les piles](#conteneurs-et-piles)** : suivre leur état, leur CPU et leur RAM, hôte par hôte ou par pile.
- **[Agir](#actions)** : démarrer, arrêter, redémarrer ou supprimer, un par un ou en groupe.
- **[Mettre à jour](#mises-a-jour)** : trouver les images dépassées, et [revenir en arrière](#version-d-avant) au besoin.
- **[Modifier une pile](#pile)** : changer son `compose.yaml` et son `.env`, puis les appliquer.
- **[Dépanner](#journaux)** : lire les journaux en direct et ouvrir un terminal.
- **[Nettoyer](#disque)** : récupérer la place des images inutiles.

## Connecter un hôte, puis gérer ses piles {#etapes}

Ces étapes partent d'une VM où Docker est déjà installé et vont jusqu'aux journaux d'une pile.

1. Ouvrez **Docker** : les VM où Docker a été vu sont proposées sous **Hôtes Docker à connecter**.

   ![Hôtes Docker à connecter](images/docker-1.png)

2. Cliquez **Connecter**, puis vérifiez l'**adresse** (une IP de cette VM) et le **dossier des piles**. Choisissez ensuite le **niveau** : **Lecture seule** ou **Lecture et écriture**.

   ![Adresse et niveau](images/docker-2.png)

3. Dans **Déposer la clé**, choisissez **Automatique**, puis cliquez **Connecter** : {app} pose sa clé par l'agent QEMU. Sans agent QEMU, **Automatique** est grisé et un cadre rouge clair dit pourquoi : choisissez **Manuel** et collez la commande.

4. En **Manuel**, cliquez **Vérifier**, puis **Enregistrer**. L'hôte et ses piles apparaissent.

   ![Test réussi](images/docker-3.png)

5. Lisez la liste : une ligne par pile, son état (« 2 / 2 en marche »), son CPU et sa RAM. Un clic déplie ses conteneurs.

   ![Les piles](images/docker-4.png)

6. Cliquez **⋯** sur une pile : **Démarrer**, **Arrêter**, **Redémarrer**, **Mettre à jour**, **Journaux**, **Terminal**...

   ![Menu d'une pile](images/docker-5.png)

7. Cliquez le nom d'une pile pour sa page : **Résumé**, **Conteneurs**, **compose.yaml**, **.env**, **Journaux**, **Terminal**.

   ![Page d'une pile](images/docker-6.png)

8. Ouvrez l'onglet **Journaux** : toute la pile ou un conteneur, en direct, avec **Rechercher**, **Pause** et **Télécharger**.

   ![Journaux d'une pile](images/docker-7.png)

## Bon à savoir {#bon-a-savoir}

- En production, chaque action demande l'**armement** dans sa fenêtre. Chacune est une opération auditée.
- **Chercher les mises à jour** repère les piles dont l'image a changé. Cochez-les, puis cliquez **Mettre à jour**.
- Un compte limité à des pools ou à des VM ne voit que les hôtes Docker qui sont **ses** VM. Un hôte qui n'est pas une VM connue est réservé aux comptes qui voient tout le datacenter.

## Connecter un hôte {#connecter}

Cette section détaille ce que {app} pose sur la VM, ce qu'il vérifie, et quoi faire si la clé ne passe plus. Il faut la fonction **Configuration des VM**.

Les VM et les conteneurs LXC proposés sont ceux où la lecture des [services](rapports.md) a vu Docker. D'office, le compte est `wilco` et le dossier des piles `/opt/stacks` ([paramètre](parametres.md)).

- **L'adresse** doit être une **IP de cette VM**, et d'elle seule. Un nom d'hôte ou l'IP d'une autre VM est refusé, et l'erreur cite les IP possibles.
- **L'empreinte de l'hôte** est retenue à la première connexion. Une empreinte différente est ensuite refusée. Si la VM a été réinstallée, cliquez **Oublier**, puis reconnectez-la.
- **Cochez l'empreinte** après l'avoir comparée sur la VM (`ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`), une seule fois par serveur. D'ici là, {app} lit les piles mais refuse toute action.

### Déposer la clé {#deposer-la-cle}

{app} a une seule clé pour toute l'application. La pose crée le compte et le groupe `docker` s'ils manquent, ajoute la clé publique au compte, puis met ce compte dans le groupe `docker`. En **Lecture et écriture**, elle crée aussi le dossier des piles s'il manque, et le donne à ce compte s'il est à root et ne contient que des piles.

- **Automatique** fait tout en root par l'agent QEMU : la pose, le test et l'enregistrement. L'armement est demandé en production.
- **Manuel** donne la même commande, à coller en root sur la VM. {app} n'écrit rien lui-même, donc aucun armement n'est demandé. La commande ne contient aucun secret et se rejoue sans risque.
- **Automatique** est impossible dans ces cas, et la fenêtre dit lequel :
  - la VM est arrêtée, sous Windows, ou son agent ne répond pas ;
  - la clé SSH de maintenance manque sur le nœud ;
  - l'adresse n'est pas celle de la VM ;
  - Docker ou sudo manque.
- **Vérifier** montre la version de Docker, le nombre de piles et l'empreinte de l'hôte, sans rien enregistrer.

### Si la clé est refusée {#cle-refusee}

La clé peut disparaître, par exemple quand la VM est réinstallée.

- Une action armée repose alors la clé par l'agent QEMU, puis réessaie **une seule fois**. La pose est journalisée comme l'action.
- Si l'agent ne peut pas, ou si vous n'avez pas la fonction **Configuration des VM**, le refus et sa raison s'affichent.
- Une simple lecture n'écrit jamais : la page de l'hôte montre le refus et **Connecter automatiquement**.

### Lecture seule ou lecture et écriture {#niveau}

Le niveau se choisit en haut de **Connecter**. La page de l'hôte affiche ensuite **Lu** ou **Lu et écrit**.

- **Lecture et écriture** est le choix d'office. Le compte entre dans le groupe `docker`, ce qui vaut un accès root sur cet hôte.
- **Lecture seule** laisse le compte hors du groupe `docker`. Sa clé n'ouvre qu'un script de lecture. Chaque action d'écriture est grisée et refusée par l'API, terminal compris.
- **Retirer l'écriture** fait passer un hôte **Lu et écrit** en lecture seule. **Passer en lecture et écriture** fait l'inverse.
- {app} n'ajoute jamais l'écriture en silence. Elle ne s'enregistre que si un essai en écriture passe.
- Si vous changez le dossier des piles d'un hôte **Lu**, refaites **Lecture seule** dans **Connecter**. Sinon, l'hôte est en erreur.

### Ce que permet la lecture seule {#script-de-lecture}

La clé est limitée à une commande, sans terminal ni redirection : `command="sudo -n /usr/local/lib/{app}/docker-read-<étiquette> \"$SSH_ORIGINAL_COMMAND\"",restrict …`.

- La règle sudo `{app} ALL=(root) NOPASSWD: /usr/local/lib/{app}/docker-read-<étiquette>` ne permet que ce script. Elle est dans `/etc/sudoers.d/{app}-docker-<étiquette>`, et le script est dans un dossier qui appartient à root.
- Le script lit la version de Docker, les conteneurs, les piles, les images, l'espace disque, les journaux et les mises à jour disponibles. Il lit aussi les fichiers compose et `.env` du dossier des piles, avec les droits du compte et jamais ceux de root.
- Il vérifie chaque argument à chaque appel et refuse tout le reste.
- Le compte doit avoir `/bin/sh` comme shell. C'est le cas d'un compte créé par {app}.
- **Voir le script** montre exactement ce que l'agent lance et ce que vous collez.

## Espace disque et nettoyage {#disque}

La page d'un hôte montre la place que prennent les images, les conteneurs, les volumes et le cache de build : **Docker utilise X Go**.

**Nettoyer** supprime seulement les images sans étiquette et le cache de build. Les conteneurs, les images utilisées et les volumes ne sont jamais touchés. Il faut la fonction **Configuration des VM** et, en production, l'armement.

## Conteneurs et piles {#conteneurs-et-piles}

Voici comment lire la liste, la filtrer et y retrouver un conteneur. Elle a un onglet par datacenter, et le navigateur retient la dernière vue choisie.

### Les trois vues {#vues}

- **Piles**, la vue d'office, montre une ligne par pile. Un clic déplie ses conteneurs, et **Tout déplier** ou **Tout replier** agit sur toute la liste.
  - Une pile **en échec** se déplie d'elle-même, en rouge : un de ses conteneurs redémarre sans cesse, est mort ou « unhealthy ».
  - Une pile dont tous les conteneurs sont en pause est **en pause**, en orange. Une pile sans conteneur est marquée « vide » et grisée.
  - Les conteneurs seuls forment un bloc gris à part. Deux piles de même nom sur deux VM restent séparées (« web · VM »).
- **Conteneurs** montre chaque conteneur, avec son hôte sous le nom.
- **Par hôte** range les conteneurs sous leur VM, avec sa charge. Le bouton **Piles** les regroupe aussi par pile.

### Lire et chercher {#lire-et-chercher}

- Sous le nom de l'image, « installée le » donne la date de création du conteneur, et « version du » celle de l'image chez son éditeur. L'export CSV contient les deux.
- Un clic sur l'en-tête Image change le tri : par nom, de la plus ancienne à la plus récente, ou l'inverse. Ce tri n'existe pas dans la vue Piles.
- Les filtres portent sur le statut, la pile, l'hôte et l'image. La recherche globale (**Espace**) trouve aussi un conteneur par son nom, sa pile ou son image.
- Un **clic droit** sur un conteneur ouvre ses actions. Une action hors de vos fonctions est cachée, une action impossible dans son état est grisée.
- Chaque hôte est relu en fond toutes les 60 secondes ([réglable](parametres.md)). **Relire** le fait tout de suite, comme la fin d'une action.

### Les hôtes {#hotes}

- Le nom d'un hôte ouvre sa page, avec sa connexion (**Tester**, **Modifier**, **Oublier**), ses piles et ses conteneurs.
- Un hôte illisible le dit sur sa ligne, avec la raison et la dernière lecture. Ses conteneurs sont grisés.
- La tuile « hôtes » de la vue **Par hôte** passe au rouge quand un hôte est en échec.
- Les VM à connecter figurent aussi dans la vue **Par hôte**. En lecture seule, elles portent « à connecter par un administrateur ».
- Un onglet sans Docker propose les VM à connecter, ou **Nouvelle VM prête pour Docker**.

### Créer ou copier une pile {#creer-ou-copier}

- **Nouvelle pile** ouvre le formulaire de [création d'une pile](inventaire.md#nouvelle-vm). Choisissez d'abord un datacenter. Il faut les fonctions **Configuration des VM** et **Commande dans les VM**.
- **Copier vers un autre hôte**, dans le menu d'une pile, suit trois étapes : **Destination**, **Variables et volumes**, **Copier**. Les volumes sont créés **vides**, et la pile d'origine reste intacte. Il faut au moins un autre hôte Docker connecté.

## Actions {#actions}

Le menu **⋯** d'une pile ou d'un conteneur porte ces actions. Le tableau donne la commande lancée et la fonction qu'il vous faut.

| Action | Pile | Conteneur | Fonction |
|---|---|---|---|
| Démarrer, Arrêter, Redémarrer | `up -d`, `stop`, `restart` | `docker start`, `stop`, `restart` | Cycle de vie des VM |
| Forcer l'arrêt, Forcer le redémarrage | `kill`, `restart -t 0` | `docker kill`, `restart -t 0` | Cycle de vie des VM |
| Mettre à jour | `pull` puis `up -d` | idem, son service seul | Configuration des VM |
| Supprimer (nom à recopier) | `down` (fichiers gardés ; pile vide : tout son dossier est supprimé, données comprises) | `docker rm -f` | Configuration des VM |

- La fenêtre rappelle la VM et son datacenter, et demande l'**armement** en production.
- La pile de {app} elle-même ne peut qu'être redémarrée ici : arrêtez-la, mettez-la à jour ou supprimez-la depuis son serveur.
- La sortie de Compose se lit dans **Opérations**. L'action est auditée, réussie ou non.
- Forcer l'arrêt et Forcer le redémarrage se programment aussi pour chaque pile d'un hôte, dans Outils › Planificateur.

### Agir sur plusieurs conteneurs {#actions-groupees}

Cochez des conteneurs : la barre des **actions groupées** propose de les démarrer, arrêter, redémarrer, mettre à jour ou supprimer. Il y a une seule fenêtre et un seul armement, puis une opération par hôte. Un conteneur coché puis masqué par un filtre reste visé : la barre et la fenêtre le nomment.

### Chercher les mises à jour {#mises-a-jour}

**Chercher les mises à jour** compare chaque image à son registre, sans rien tirer ni redémarrer. Les piles concernées portent la pastille **MAJ**, et le filtre **MAJ disponible** ne garde qu'elles.

- Une image n'a pas de pastille si elle est fixée par son condensat (`@sha256`), construite sur l'hôte, ou si son registre ne répond pas.
- Le temps laissé au registre se règle dans les [Paramètres](parametres.md). Le résultat est gardé jusqu'au redémarrage de {app}.

### Revenir à la version d'avant {#version-d-avant}

**Revenir à la version d'avant**, sur la page d'une pile, remet les images qui tournaient avant la dernière mise à jour réussie, puis relance les services.

- Si les images en service ne peuvent pas être lues, la mise à jour ne commence pas.
- Un seul retour est gardé, et il disparaît une fois utilisé. Une mise à jour en échec ou sans nouvelle image ne l'efface pas.
- Le fichier `compose.yaml` n'est pas modifié : la prochaine mise à jour reprend la nouvelle image.
- Si l'ancienne image a été supprimée de l'hôte, par **Nettoyer** par exemple, elle est téléchargée de nouveau depuis le registre.
- Il faut la fonction **Configuration des VM** et, en production, l'armement.

## Page d'une pile {#pile}

Le nom d'une pile ouvre sa page, où vous pouvez la piloter, lire ses ressources et modifier ses fichiers.

- **Résumé** montre les conteneurs en marche, le CPU, la RAM et les **Ressources** : hôte, dossier, fichiers, images, ports, volumes et réseaux. Un clic sur un conteneur ouvre ses journaux.
- **compose.yaml** et **.env** ouvrent un éditeur.
- **Journaux** et **Terminal** sont décrits [plus bas](#journaux).

### Modifier les fichiers {#modifier-les-fichiers}

- **Enregistrer** vérifie le fichier par `docker compose config` avant de l'écrire. S'il est refusé, rien ne change et l'erreur s'affiche sous l'éditeur.
- **Enregistrer et appliquer** tire aussi les images et relance les services. Après un simple **Enregistrer**, c'est **Mettre à jour** qui applique.
- Les droits et le propriétaire des fichiers sont gardés. Si c'est impossible, rien n'est écrit et {app} le dit. Un nouveau `.env` est en 0600. La taille maximale est un [paramètre](parametres.md).
- Une pile faite de plusieurs fichiers compose (`-f a.yml -f b.yml`) n'a pas d'éditeur.
- La pastille **compose modifié** signale que le fichier de l'hôte n'est plus celui appliqué. Vous pouvez **Voir l'écart**, **Remettre l'appliqué** ou **Appliquer celui de l'hôte**.

### Les fonctions qu'il faut {#fonctions}

- Sans **Configuration des VM**, les onglets des fichiers sont absents. Sans **Console des VM**, ce sont les journaux et le terminal.
- Modifier les fichiers, copier une pile et ouvrir le terminal demandent aussi **Commande dans les VM**, qui donne root dans la VM. Sans elle, les fichiers restent en lecture seule.

## Journaux et terminal {#journaux}

Voici les deux outils pour comprendre une panne sans quitter {app}. Ils demandent la fonction **Console des VM** et se ferment à la durée maximale de la console.

- **Journaux** suit en direct une pile ou un conteneur, à partir des dernières lignes ([paramètre](parametres.md)).
  - **Rechercher dans les journaux** ne garde que les lignes qui contiennent le texte.
  - **Pause** fige l'écran sans rien perdre, et **Télécharger** enregistre les lignes reçues.
  - **Expliquer** fait lire les dernières lignes par l'IA.
- **Terminal** ouvre bash, ou sinon sh, dans un conteneur en marche. Il ne donne jamais de shell sur l'hôte. `exit` le ferme.
  - Fermer la fenêtre arrête aussi ce qui tourne dans le terminal, sauf ce que `nohup` a lancé.
  - Les conteneurs de {app} (cœur, interface, base, connecteur, portail) n'ont ni terminal ni commande ici : sur leur serveur, utilisez `docker exec`.
  - En production, il demande l'armement, dans la même fenêtre. Les journaux n'en demandent pas.
  - Il est audité comme la console d'une VM. Une saisie trop longue ([paramètre](parametres.md)) ferme la session.
