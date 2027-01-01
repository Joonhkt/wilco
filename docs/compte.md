# Mon compte : langue, identité, mot de passe, droits

**Mon compte** (`/account`) rassemble tout ce qui vous est personnel dans {app}. Vous y trouverez vos préférences d'affichage, vos notifications, vos clés SSH, vos clés d'API et la façon de protéger votre connexion.

![Mon compte : langue, identité, mot de passe, droits](images/page-compte.png)

## En résumé {#en-resume}

- **[Identité](#identite)** : voir vos rôles et vos droits, changer votre nom affiché et vérifier votre adresse mail.
- **[Préférences](#preferences)** : choisir votre langue, votre thème et la taille de l'affichage.
- **[Notifications](#notifications)** : décider où chaque alerte vous arrive.
- **[Clés SSH](#cles-ssh)** : enregistrer celles qui seront posées dans vos nouvelles VM.
- **[Clés API/MCP](#cles-api)** : connecter un script ou un assistant, avec des droits limités.
- **[Mot de passe](#changer-son-mot-de-passe) et [passkeys](#passkeys)** : protéger votre connexion et l'armement des productions.

## Les étapes {#etapes}

Ces étapes font le tour des réglages utiles à votre arrivée. Aucune n'est obligatoire, et vous pouvez y revenir quand vous voulez.

1. Cliquez votre nom, en haut à droite, puis **Paramètres du compte**.

   ![Le menu du compte](images/navigation-5.png)

2. Dans **Mes clés SSH**, collez votre clé publique, puis cliquez **Ajouter**. Elle sera cochée d'office dans Nouvelle VM.

   ![Mes clés SSH](images/compte-6.png)

3. Dans **Passkeys**, cliquez **Ajouter**, donnez un nom, puis suivez le navigateur ([détail](#passkeys)).

4. Dans **Où recevoir chaque alerte**, choisissez la cloche, le mail, Teams ou un webhook pour chaque famille d'alertes.

   ![Notifications](images/compte-5.png)

5. Dans **Apparence**, cliquez un thème, puis réglez la **Taille d'affichage**.

   ![Apparence](images/compte-3.png)

6. Dans **Préférences**, choisissez votre **Langue**. La page change aussitôt.

   ![Langue](images/compte-2.png)

7. Dans **Clés API/MCP**, donnez un nom, une date d'expiration et des droits, puis cliquez **Créer**. Copiez la clé : elle ne s'affiche qu'une fois.

   ![Clés API/MCP](images/compte-7.png)

## Bon à savoir {#bon-a-savoir}

- Ces choix ne valent que pour vous, et vous suivent sur tous vos appareils.
- Le mot de passe se change ici pour un compte local ([règles](#changer-son-mot-de-passe)).
- Une clé n'a jamais plus de droits que vous ([appeler l'API avec une clé](#appeler-l-api)).
- Une clé d'automatisation peut agir seule en production si vous lui donnez un [mandat](#mandat).

## La page {#la-page}

Cette section décrit chaque bloc de la page : ce qu'il règle et ce qu'il change pour vous.

### Identité et connexion {#identite}

- L'en-tête montre votre nom, votre identifiant et la nature du compte : local, Entra ID, configuration du serveur ou mode Dev.
- **Mes droits** donne vos rôles, puis une tuile par fonction avec son périmètre. Pour un droit de plus, demandez à un administrateur : il s'applique sans reconnexion ([Droits](droits.md)).
- Avec un compte local, vous pouvez changer votre **nom affiché**. Seul un administrateur peut changer l'identifiant.
- L'**adresse mail** d'un compte local doit être vérifiée. **Envoyer un code** vous envoie un code valable 15 minutes, pour 5 essais. Tant que l'adresse n'est pas vérifiée, un bandeau le rappelle sans rien bloquer. Quand elle change, l'ancienne adresse reçoit un mail.

### Apparence et préférences {#preferences}

- La **langue** s'applique aussi aux mails que vous recevez. Sans choix de votre part, c'est celle des [Paramètres](parametres.md#interface). Les noms de VM, de nœuds et de datacenters ne sont pas traduits.
- Cliquer un **thème** l'aperçoit, **Appliquer ce thème** l'enregistre ([Thèmes](themes.md)).
- La **taille d'affichage** va de 90 à 120 %. Les consoles, les terminaux et l'écran mural gardent la leur.
- La **barre des actions groupées** se place en haut ou en bas de la page.
- **Snapshot avant une mise à jour des paquets** fixe l'état de départ de la case dans la fenêtre de mise à jour. Si vous changez la case au moment de lancer, votre choix est retenu.
- **Opérations masquées de « En cours »** liste les opérations que vous ne voulez plus voir défiler. Elles restent dans la page Tâches, et un échec s'affiche toujours ([détail](taches-audit.md#masquer)).

### Clés SSH {#cles-ssh}

- Vos clés publiques sont cochées d'office dans [Nouvelle VM](inventaire.md#nouvelle-vm), Cloner et le [Labo](labo.md), à côté de celles de l'équipe.
- Une clé RSA de moins de 2 048 bits est refusée, de même qu'une clé privée collée par erreur.

### Notifications {#notifications}

- La grille a une ligne par famille d'alertes et une colonne par canal. Chaque changement s'enregistre tout de suite.
- Une famille grisée n'est pas ouverte par vos droits. Une colonne grisée « à régler » attend sa destination.
- La marque **profil** signale une valeur qui vient de votre rôle, **à moi** une valeur que vous avez changée. **Revenir aux valeurs de mon profil** efface vos choix ([valeurs par défaut](droits.md#notifications-par-defaut)).
- **Mes destinations** règle où partent les messages, et **Tester** envoie un essai :
  - **Mail** utilise l'adresse vérifiée de votre compte.
  - **Teams** vous retrouve dans Entra ID par votre adresse. Il faut la permission `TeamsActivity.Send` et l'application Teams de {app} installée pour vous.
  - **Webhook** accepte les formats JSON, Slack et Mattermost, sur une adresse publique en `https://`. Un hôte interne doit figurer dans les [hôtes internes permis](parametres.md#notifications). L'adresse est chiffrée : pour la modifier, il faut la retaper.

## Clés API/MCP {#cles-api}

Une clé sert à appeler l'API ou à connecter un assistant comme Claude Code ([{app} par Claude](labo-mcp.md)). Elle agit en votre nom. Vous verrez ici comment choisir ses droits, la gérer et la laisser écrire en production.

### Choisir ses droits {#droits-d-une-cle}

- **Lecture de tout** est le choix d'office. **Écriture de tout** couvre ce que vous pouvez modifier. **Avancé** règle chaque domaine, puis chaque outil.
- **Commandes dans une VM ou un CT** se choisit seulement dans **Avancé**. « Écriture de tout » ne le comprend jamais.
- **Où** limite la clé à certains de vos groupes d'objets. Une clé ainsi limitée n'accède ni à PBS, ni aux clients, ni à l'audit, ni aux réglages, ni aux droits.
- Si vous perdez un droit, vos clés le perdent aussi. Avec un compte Entra ID, une clé garde les droits que vous aviez à sa création : donnez-lui une durée courte.
- Un compte de secours ou de la configuration du serveur ne peut pas avoir de clé.

### Gérer ses clés {#gerer-ses-cles}

- La liste montre la création, la dernière utilisation, l'expiration et les appels des dernières 24 heures.
- **Droits** change les droits d'une clé, **Renouveler** lui donne un nouveau secret et **Révoquer** la coupe. Après un renouvellement, l'ancien secret est refusé aussitôt. Une opération lancée par une clé **révoquée** s'arrête à sa prochaine écriture, mais remet en état ce qu'elle avait changé (`noout`, maintenance HA). Une clé renouvelée ou expirée laisse finir l'opération déjà lancée.

### Écrire en production {#armement-d-une-cle}

- Une clé ne peut pas armer un datacenter : elle demande l'armement, et une personne l'accorde ou le refuse.
- La demande n'est visible que par les personnes dont l'armement couvre toutes les VM concernées. Sans réponse en 10 minutes, elle tombe.
- L'accord vaut pour cette clé et ces gestes seulement, 15 minutes par défaut.
- Dans Teams, la carte porte **Autoriser** et **Refuser**. Le bouton ouvre la page de la demande, où vous confirmez, avec votre passkey si l'armement de la prod par passkey est activé : elle doit donc être joignable depuis votre téléphone.
- Par le serveur MCP, l'outil fait la demande lui-même et rend le lien à cliquer ([Armement](labo-mcp.md#armement)). Par l'API, utilisez `POST /api/datacenters/{id}/arming-requests`, puis lisez la réponse avec `GET …/arming-requests/{n°}`.

## Appeler l'API avec une clé {#appeler-l-api}

Cette section s'adresse à ceux qui écrivent un script : d'où la clé est acceptée, ce qu'elle ne peut pas ouvrir, et un exemple d'appel.

- **Adresses permises** limite la clé à des adresses IP ou à des réseaux (`10.0.0.0/8, 192.168.1.20`). Laissez vide pour l'accepter de partout.
- Une clé n'ouvre jamais de console, de terminal Docker ni de shell de nœud. Elle ne change ni votre compte, ni votre adresse mail, ni votre mot de passe, ni vos destinations de notification.
- L'API ne croit l'en-tête `X-Forwarded-For` que s'il vient de l'interface, sur le réseau interne de la stack. Si vous publiez l'API, mettez la seule adresse de l'interface dans « Proxys de confiance de l'API » (`securite.proxys-de-confiance`, redémarrage requis).

```sh
# Lire ses clés (jamais leur secret) ; WILCO_TOKEN = wlc_…
curl -s http://<serveur>:5078/api/me/tokens -H "Authorization: Bearer $WILCO_TOKEN"
# Réponse : { "success": true, "data": { … } } ; 401 si la clé est inconnue, expirée, révoquée ou hors des adresses permises
```

## Le mandat d'une clé {#mandat}

Un mandat permet à une clé d'agir **seule** en production, sans redemander d'accord. Vous verrez ici comment le donner, ce qui le limite et ce qui y met fin.

1. Cliquez **Donner un mandat**, puis choisissez les **gestes**, le **groupe d'objets** et la **durée** (30 jours d'office).
2. Vérifiez le résumé, puis tapez le **code à 4 chiffres** reçu par mail et dans votre cloche. Il vaut pour ce mandat exact, une seule fois.

- Les gestes qui ouvrent l'accès root (commande, script, fichiers Docker, application, cloud-init, mot de passe, fichier restauré) ne se confient jamais à un mandat, même ancien : une personne les accorde à chaque fois.
- Une production armée par [passkey](#passkeys) n'accepte aucun mandat, et un mandat déjà donné n'y arme plus rien.
- Un mandat ne dépasse jamais les droits de la clé, ni les vôtres. Une clé ne peut pas se donner de mandat.
- Il tombe si la clé est révoquée, renouvelée ou réduite, si vous perdez un des droits concernés, ou si le groupe disparaît. La raison s'affiche en rouge.
- **Retirer** y met fin tout de suite, sans code, et coupe le geste ou le job déjà ouvert par ce mandat. Un rappel arrive 3 jours avant la fin, et **Renouveler** rouvre la fenêtre déjà remplie.
- Si votre armement ne couvre pas le groupe, une personne qui le couvre peut donner le mandat depuis la page de la demande d'armement.
- Chaque usage est tracé. **Derniers usages** les liste, avec un lien vers l'audit.

## Comptes concernés {#comptes-concernes}

Tous les comptes ne se gèrent pas au même endroit. Ce tableau vous dit où changer votre nom ou votre mot de passe.

| Compte | Où le gérer |
|---|---|
| Compte local (page Droits) | Ici : nom, adresse mail et mot de passe. |
| Microsoft Entra ID | Dans votre compte Microsoft. |
| Administrateur de la configuration (`LOCAL_ADMIN_USER`) | Dans le `.env` du serveur ([Installation](installation.md)). |
| Mode Dev (démo) | Rien à gérer : l'utilisateur est fixe, sans mot de passe. |

## Première connexion {#premiere-connexion}

Voici ce qui se passe quand un administrateur vient de créer votre compte local. L'administrateur vous donne un **mot de passe provisoire**. À la première connexion, {app} vous demande de choisir le vôtre avant d'ouvrir toute autre page. Personne d'autre ne le connaît : ce qui est tracé à votre nom vient bien de vous.

## Changer son mot de passe {#changer-son-mot-de-passe}

Un compte local change son mot de passe ici, quand il le souhaite. Dans la section **Mot de passe**, tapez l'actuel, puis le nouveau deux fois. Les règles se cochent pendant la saisie :

| Règle | Détail |
|---|---|
| Longueur | 12 à 200 caractères. |
| Variété | 3 types parmi minuscules, majuscules, chiffres et symboles. L'espace compte comme un symbole. |
| Identifiant | Le mot de passe ne le contient pas. |
| Nouveauté | Il est différent de l'actuel. |

Une phrase de passe convient bien, par exemple `Bleu horizon 2026 !`. Après 5 erreurs sur le mot de passe actuel, la page se bloque 5 minutes ([Paramètres](parametres.md)).

## Passkeys {#passkeys}

Une passkey (Touch ID, Windows Hello, clé de sécurité) remplace le code à 4 chiffres pour armer une production, si le réglage **Armement de la prod par passkey** est activé. Le test et le labo ne changent pas. Cette section explique ce que vous signez et comment gérer vos passkeys.

- **Ce que vous signez** : le datacenter, les gestes permis, leur nombre et la durée (30 minutes). Rien d'autre n'est permis. Un geste critique, comme supprimer une VM, se signe à part et ne sert qu'une fois.
- **Au moment d'agir** : la fenêtre dit ce qui va être signé. **Signer avec ma passkey** arme, puis le bouton de l'action agit. Une signature couvre 100 objets au plus.
- **Consoles et fichiers en production** : ouvrir l'écran ou le terminal d'une VM, ou télécharger les fichiers d'une sauvegarde, se signe aussi. La signature vaut pour cette VM ou ces fichiers, 60 minutes ([réglable](parametres.md)), et n'arme rien. **Consoles et fichiers en prod : passkey** le désactive.
- **Clé API/MCP qui écrit** : signez sa portée à sa création, une fois par production. Supprimer une VM ou retirer un nœud n'en fait jamais partie.
- **Demande d'une clé API/MCP** : en production, **Autoriser** se signe aussi avec votre passkey. La signature vaut pour cette demande seulement.
- **Nouvelle passkey** : elle attend qu'un administrateur la contresigne avec la sienne. La toute première passkey d'administrateur sert tout de suite.
- **Sortir un datacenter ou un PBS de la production** : avec l'armement par passkey, l'enregistrement de sa fiche se signe pour ce changement seulement. Une autre signature n'y suffit pas, et une clé API ou un import de configuration ne peut pas le faire.
- **Désactiver l'armement par passkey** : un administrateur signe avec sa passkey, pour cette fois seulement. Sans aucune passkey d'administrateur active, ajoutez-en une ici d'abord. Une clé API ou un import de configuration ne peut pas le désactiver.
- **Passkey perdue** : ajoutez-en une autre, qu'un administrateur contresigne. S'il n'y a plus aucune passkey d'administrateur utilisable, ou si {app} change d'adresse, renommez `passkeys.json` dans le dossier de données du serveur (`/app/data`) : la prochaine passkey d'administrateur sert tout de suite, et chacun rajoute la sienne.
- **Retirer une passkey** : cliquez la corbeille. La dernière passkey active ne peut pas être retirée. Tant que l'armement par passkey est activé, retirer celle d'un autre administrateur (par l'API) se signe avec la vôtre.
- **Adresse** : une passkey est liée à l'adresse HTTPS de {app}. Une adresse IP ne convient pas.

Dans la démo, la passkey est simulée.

## « Voir comme » {#voir-comme}

Un administrateur qui « voit comme » vous ouvre cette page en lecture seule. Tous les boutons d'action sont grisés.
