# Guide du labo

Le labo vous donne des VM jetables pour essayer, reproduire un problème ou apprendre, sans demander à personne. Elles s'éteignent le soir et se suppriment d'elles-mêmes quand vous n'en avez plus besoin. Ce guide va de la création à la suppression ; les réglages sont dans [Administration du labo](labo-admin.md).

![Guide du labo](images/page-labo.png)

## En résumé {#en-resume}

- **[Créer](#creer-un-environnement)** : obtenir une VM Linux ou Windows, ou un modèle à plusieurs VM.
- **[Se connecter](#se-connecter)** : ouvrir la VM en SSH, en RDP ou par la console.
- **[Snapshots perso](#snapshots-perso)** : tenter un essai risqué, puis revenir en arrière.
- **[Extinction du soir](#extinction-du-soir)** : garder vos VM allumées une nuit.
- **[Prolonger](#duree-de-vie-prolongations-et-demande-aux-administrateurs)** : garder un environnement plus longtemps, ou le demander.
- **[Quotas](#quotas-et-capacite)** : savoir combien d'environnements et de RAM vous avez.

## Les étapes {#etapes}

Ces étapes vous mènent de rien à une VM où vous êtes connecté, puis à son retour en arrière et à sa prolongation.

1. Cliquez **Nouvel environnement** (en haut de **Mon labo**).

   ![Nouvel environnement](images/labo-1.png)

2. Choisissez **Quoi** (un template ou un modèle), puis la **Taille** : S, M ou L.

   ![Quoi et Taille](images/labo-2.png)

3. Tapez le **Nom**, choisissez la **Durée** ; la **Note** est facultative.

   ![Nom, durée et note](images/labo-3.png)

4. Vérifiez **Mon quota**, puis cliquez **Créer**.

   ![Quota et Créer](images/labo-4.png)

5. Suivez la carte : l'environnement est prêt quand il est **en marche**.

   ![La carte de l'environnement](images/labo-5.png)

6. Ouvrez l'environnement, puis copiez la commande **ssh** (Windows : **Mot de passe** et **RDP**).

   ![Se connecter](images/labo-6.png)

7. Avant un test risqué, tapez un nom et cliquez **Prendre un snapshot** ; **Revenir** reprend l'état propre.

   ![Revenir en arrière](images/labo-7.png)

8. Besoin de temps ? Cliquez **+1 j**, **+3 j**, **+7 j** ou **+30 j** dans **Durée de vie**.

   ![Durée de vie](images/labo-8.png)

## Bon à savoir {#bon-a-savoir}

- Si votre quota est atteint, **Nouvel environnement** est grisé et dit pourquoi. Tant qu'un administrateur n'a pas réglé le labo, rien ne se crée.
- Les VM s'éteignent chaque soir à 20 h. **Pas ce soir** saute la seule extinction du jour.
- Le mot de passe Windows n'est visible que par vous.

## Mon labo

**Mon labo** est votre page d'accueil : elle montre vos environnements, ce qu'il vous reste de quota et l'heure de l'extinction du soir.

- Chaque environnement a une carte, avec son état, son expiration et la commande du moment (**Démarrer**, **Prolonger**…). Pendant une opération, la carte montre l'avancement.
- **Toutes les VM du labo** déplie aussi celles des autres, en lecture seule. La liste s'exporte en CSV.

## Créer un environnement

La fenêtre **Nouvel environnement** se remplit en quelques secondes. Voici ce que signifie chaque choix. Elle s'ouvre aussi depuis un client, par [Reproduire au labo](clients.md#reproduire-au-labo), avec la version et la note déjà remplies.

- **Quoi** propose les templates qui vous sont ouverts et les **modèles** à plusieurs VM. Un modèle trop gros pour votre quota est grisé.
- **Taille** (**S**, **M** ou **L**) ne concerne qu'une VM seule. Les vCPU et la RAM de chaque taille sont réglés dans les Paramètres.
- **Version** ne concerne que les modèles à plusieurs VM. La dernière version du premier [canal](clients.md#canaux-de-versions) est cochée d'office. **Autre version** en accepte une autre, qui commence par sa majeure (« 1.3.0 »).
- **Nom** a 2 à 31 caractères. Vos VM portent vos initiales, ce nom et un numéro (`ab-test-sso-1`), sur 15 caractères au plus. Un nom trop long est coupé, et la fenêtre vous le dit.
- **Durée** propose 1, 3, 7, 14 jours ou la durée réglée par l'administrateur (30 jours d'office), sans dépasser le maximum de votre profil.
- Si vous dépassez votre quota, **Créer** reste actif et vous dit pourquoi au clic.

### Clés SSH et mot de passe {#cles-et-mot-de-passe}

- Une VM Linux reçoit **vos clés SSH** ([Mon compte](compte.md)) et celles de l'équipe. Vous pouvez décocher les vôtres pour cet environnement. Sans aucune clé, vous ne pourrez pas vous connecter : la fenêtre affiche **Aucune clé SSH**, et la carte porte **sans clé**.
- Une VM Windows reçoit un compte administrateur et un mot de passe généré, pour vous seul.

### Pendant la création {#pendant-la-creation}

La création prend une minute pour Linux, quelques minutes pour Windows. {app} clone la VM, la configure, la démarre, puis prend son **état propre**. Si une étape échoue, **Recommencer** rouvre la fenêtre avec les mêmes choix. L'environnement en échec est supprimé quand la nouvelle création part.

## Un environnement

La fiche d'un environnement réunit tout ce que vous pouvez en faire : vous y connecter, revenir en arrière, le prolonger, l'éteindre ou le supprimer. **Détails des machines** donne le numéro, le nœud, l'IP, le CPU et la RAM. La **note** se modifie sous le nom.

### Se connecter

- **Linux** : copiez la commande `ssh debian@192.0.2.12`. Le compte est celui du template, sinon celui des Paramètres.
- **Windows** : **Mot de passe** affiche le compte et le mot de passe générés. Chaque affichage est tracé. **Ouvrir en RDP** passe par le navigateur, et le **fichier .rdp** par votre client RDP (compte `.\Administrateur`), si vous joignez le réseau du labo.
- **Adresse** : l'agent QEMU la donne une fois la VM démarrée. Sans agent dans le template, elle reste « en attente ».
- **Console** : elle ouvre la console Proxmox de la VM. Il faut la fonction « Console des VM » sur le datacenter du labo, qu'un administrateur donne à la main. Sans elle, le bouton est grisé.
- **Inventaire Ansible** : un bouton copie l'inventaire des VM Linux allumées (nom, `ansible_host`, `ansible_user`), pour rejouer un playbook.

### RDP dans le navigateur {#rdp-navigateur}

Si l'administrateur l'a activé, **RDP** ouvre la VM dans Guacamole avec votre compte Guacamole, **mot de passe déjà rempli**. La connexion n'est créée que pour vous, et chaque ouverture est tracée. Le bouton est grisé si la VM est éteinte, sans adresse ou occupée par une opération.

### L'état propre

L'état propre est pris après le premier démarrage, avec la RAM.

- **Revenir à l'état propre** y remet toutes les VM de l'environnement. Vos snapshots perso restent.
- **Faire de l'état actuel l'état propre** le remplace par ce que vous avez maintenant.
- **État propre chaque nuit** fait ce retour chaque nuit, puis éteint les VM. Au-delà d'une heure de retard ({app} arrêté, par exemple), le retour est sauté : votre travail de la journée n'est jamais effacé.

### Snapshots perso

Un snapshot perso porte sur toutes les VM de l'environnement à la fois. Vous pouvez en garder trois. **Revenir** le restaure, la corbeille le supprime.

### Extinction du soir

Les VM s'arrêtent chaque soir à 20 h, **week-end compris**.

- Pour un test de nuit, cliquez **Pas ce soir**. L'extinction reprend d'office le lendemain. Le bouton n'est proposé qu'avant l'heure d'extinction, et pas avec **État propre chaque nuit**, qui éteint les VM de toute façon.
- Pour ne plus éteindre du tout, décochez **éteint chaque soir**.

### Durée de vie, prolongations et demande aux administrateurs

- À l'expiration, les VM sont éteintes. Sans prolongation, l'environnement est **supprimé automatiquement** 7 jours plus tard. Un environnement dont la création a échoué a le même délai, compté depuis l'avis envoyé à son propriétaire.
- **Prolonger** ajoute 1, 3 ou 7 jours, ou la durée réglée (30 jours d'office). Vous avez deux prolongations en libre-service, quelle que soit leur durée. Un environnement expiré redevient utilisable.
- La durée totale, comptée depuis la création, ne dépasse jamais le maximum de votre profil. Cela vaut aussi pour un administrateur, sauf si « Labo : prolongation d'un admin sans plafond de durée » est activé.
- Au-delà, **Demander aux administrateurs** envoie votre motif. La réponse arrive par mail et dans votre cloche.
- Vous recevez un rappel 3 jours avant l'expiration, à l'expiration et la veille de la suppression, dans votre cloche et par les canaux que vous avez choisis. Les jours avant la suppression comptent à partir du message d'expiration : tant qu'il n'est pas parti, rien n'est supprimé.

### Demandes de prolongation {#demandes-de-prolongation}

Cette page du menu du labo est réservée à ceux qui ont le droit **Accorder les prolongations**. Il ne faut pas administrer le labo pour l'avoir. Chaque demande en attente a sa carte, et l'historique est dessous.

- **Accorder** prolonge l'environnement à partir de son expiration actuelle. La fenêtre montre les nouvelles dates d'expiration et de suppression.
- **Refuser** laisse la date de suppression telle quelle.
- Le demandeur reçoit votre réponse par mail, ou dans sa cloche s'il n'a pas d'adresse.
- Vous ne pouvez pas accorder votre propre demande : un autre administrateur la décide. Le réglage « Labo : accorder sa propre demande de prolongation », désactivé d'office, lève cette règle.

### Supprimer

**Supprimer**, en bas de la fiche, efface les VM et leurs disques. C'est **définitif**, et votre quota est libéré aussitôt.

## Réseau des VM

D'où vient l'adresse de vos VM ? Par défaut, du DHCP. Si le réglage **Labo : IP fixe des VM** est activé, chaque VM reçoit une IP fixe libre dans la plage « IP des VM » de Nouvelle VM. Son VLAN vient de votre rôle (**Labo : VLAN selon le profil**), sauf si un VLAN est choisi pour l'environnement.

## Quotas et capacité

Chaque profil a son quota. Voici les valeurs d'office ; celles qui font foi pour vous sont affichées sur *Mon labo*.

| Profil | Environnements | RAM | Durée maximale |
|---|---|---|---|
| Développeur | 2 | 16 Go | 30 jours |
| Support client | 1 | 8 Go | 14 jours |
| Admin infra | 3 | 32 Go | 60 jours |

- Avec plusieurs profils, vous avez la valeur la plus large.
- Même sous votre quota, une création est refusée si la RAM du cluster dépasse 85 %, celle d'un nœud 90 %, ou si le plafond du labo est atteint.

## Datacenter de production

Si le labo est sur un datacenter de production, il faut l'armer avant d'agir. Votre première action le propose : vous recopiez un code, et le datacenter est armé pour vous pendant 30 minutes. **Armé jusqu'à HH:MM** le désarme. Cet armement ne vaut que pour le labo : il n'ouvre pas les autres VM du datacenter.

## Messages fréquents

Cherchez ici le message affiché à l'écran : la colonne de droite dit quoi faire.

| Message | Que faire |
|---|---|
| « Quota d'environnements atteint (N) : supprimez-en un d'abord. » | Supprimez un environnement, ou demandez une hausse. |
| « Ce modèle demande X Go de RAM, il vous en reste Y Go. » | Supprimez un environnement, ou prenez un modèle plus petit. |
| « Le cluster passerait à X % de RAM utilisée, plafond Y % » | Réessayez plus tard. |
| « Plus aucun VLAN libre dans la plage du labo » | Supprimez un environnement, ou demandez aux administrateurs. |
| « Le template … ne vous est pas ouvert au labo » | Demandez l'accès à un administrateur. |
| « Prolongations en libre-service toutes utilisées (N) » | Demandez une prolongation aux administrateurs. |
| « Vous avez déjà un environnement « nom ». » | Choisissez un autre nom. |
| « Une opération est déjà en cours sur cet environnement. » | Attendez la fin. |
| « Adresse de la VM inconnue » | Démarrez la VM, patientez, puis réessayez. |
| « Compte Guacamole « … » introuvable » | Connectez-vous une fois à Guacamole, puis recliquez sur **RDP**. |
| « N snapshots perso au plus » | Supprimez un snapshot perso. |
| « Ces VM ne correspondent plus à l'environnement » | Supprimez l'environnement et recréez-le. |
| « Le labo n'est pas encore réglé » | Un administrateur doit le régler. |
| « Aucun réseau connu pour le VLAN N » | Le VNet est absent, sans sous-réseau IPv4, ou le SDN n'est pas appliqué : demandez aux administrateurs. |
| « Plus assez d'IP libres sur « X » (VLAN N) pour N VM » | Agrandissez la plage « IP des VM », ou supprimez un environnement. |
