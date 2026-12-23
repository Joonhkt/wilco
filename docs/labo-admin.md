# Administration du labo

Le labo laisse vos utilisateurs créer leurs propres VM, dans des limites que vous fixez une fois. Cette page explique comment le mettre en route, ce que change chaque réglage et ce que {app} fait ensuite tout seul. L'usage quotidien est dans le [guide du labo](labo.md).

![Administration du labo](images/page-labo-admin.png)

## En résumé {#en-resume}

- **[Réglages du labo](#reglages-du-labo)** : choisir où créer, combien de temps et avec quels garde-fous.
- **[Quotas par rôle](#quotas-par-role)** : limiter les environnements, la RAM et la durée.
- **[Templates et modèles](#templates-et-modeles)** : décider qui voit quel template et composer des modèles à plusieurs VM.
- **[Demandes de prolongation](#demandes-de-prolongation)** : les accorder ou les refuser.
- **[Tous les environnements](#tous-les-environnements)** : suivre ceux de tout le monde et agir dessus.
- **[Dans Proxmox](#ce-qui-est-fait-dans-proxmox)** : connaître les commandes lancées et les droits du jeton.

## Les étapes {#etapes}

Huit étapes suffisent pour ouvrir le labo. Les valeurs d'office conviennent dans la plupart des cas : seuls le datacenter et l'accès aux templates sont à choisir.

1. Ouvrez **Labo › Réglages du labo**, puis réglez la **vie d'un environnement** : durée, rappel, prolongations (les valeurs d'office conviennent).

   ![Vie d'un environnement](images/labo-admin-2.png)

2. Réglez les **garde-fous** : plafonds de RAM du cluster, d'un nœud et du labo.

   ![Garde-fous](images/labo-admin-3.png)

3. Dans **Emplacement**, choisissez le **Datacenter** du labo (un datacenter de test est conseillé).

   ![Emplacement](images/labo-admin-1.png)

4. Cliquez **Enregistrer les réglages** (en haut de la page).

   ![Enregistrer les réglages](images/labo-admin-4.png)

5. Au bas de la page, ajustez les **quotas par rôle** : environnements, RAM, durée.

   ![Quotas par rôle](images/labo-admin-6.png)

6. Ouvrez **Templates et modèles**, puis cliquez **Donner l'accès**.

   ![Donner l'accès](images/labo-admin-5.png)

7. Dans **Qui voit quoi**, cliquez une case : elle donne ou retire l'accès d'un template.

   ![Qui voit quoi](images/labo-admin-7.png)

8. Ouvrez **Prolongations** : cliquez **Accorder** ou **Refuser** sur chaque demande.

## Bon à savoir {#bon-a-savoir}

- Tant qu'aucun datacenter n'est choisi, le labo n'est pas réglé et rien ne se crée.
- Le datacenter reste figé tant qu'il existe des environnements.
- Sans quota réglé pour un rôle, le quota par défaut des [Paramètres](parametres.md#labo) s'applique.

## Réglages du labo

La page *Labo › Réglages du labo* décide où vivent les environnements, combien de temps et dans quelles limites. **Enregistrer les réglages** enregistre tout, sauf les quotas par rôle.

### Où créer les environnements

| Réglage | Effet |
|---|---|
| Datacenter | Le cluster du labo (un datacenter de **test** est conseillé). Figé tant qu'il reste des environnements. |
| Groupe des VM (pool) | Pool Proxmox des VM du labo (`labo`), créé s'il manque. |
| Réseau (pont) | Pont des clones ; vide : celui du template. |
| Clones | **Rapides** (clones liés) ou **Complètes** (indépendantes). |
| Compte des clones | Compte posé par cloudbase-init (`Administrateur`), mot de passe généré par VM. |

Dans **Options**, **VLAN commun** met toutes les VM du labo sur un même VLAN. Il est facultatif.

### Vie d'un environnement : durée de vie et prolongations

| Réglage | Défaut | Effet |
|---|---|---|
| Durée de vie | 30 jours | Proposée à la création, plafonnée par le profil. |
| Rappel avant expiration (J-n) | 3 jours | Date en orange et mail (0 : pas de rappel avant). |
| Délai avant suppression | 7 jours | Entre l'expiration (VM éteintes) et la suppression. |
| Durée d'une prolongation | 30 jours | Ajoutée à partir de l'expiration. |
| Prolongations en libre-service | 2 | Au-delà, demande aux administrateurs. |
| Rappels aussi dans Teams | Non | Chaque rappel part aussi dans Teams. |

### Une journée

Chaque nuit à 2 h, les environnements qui l'ont demandé reviennent à l'état propre, puis leurs VM sont éteintes. L'**extinction du soir** est à 20 h, week-end compris.

### Garde-fous de capacité

{app} vérifie ces plafonds avant chaque création. Un refus nomme le plafond en cause et il est tracé. Les barres montrent la RAM réelle, en orange à 85 % du plafond. Glissez le rond d'une barre pour déplacer son plafond.

| Réglage | Défaut | Effet |
|---|---|---|
| RAM utilisée max du cluster | 85 % | Refus au-delà. |
| RAM utilisée max d'un nœud | 90 % | Aucune VM du labo sur un nœud qui passerait au-dessus. |
| RAM totale max du labo | 0 (aucun) | Somme de la RAM réservée par les environnements. |

Si le template est sur un **stockage partagé**, la VM va sur le nœud qui garde le plus de marge. Sinon, elle reste sur le nœud du template.

### État propre

**Snapshots avec RAM** (**Options**, activé d'office) fait reprendre une VM Windows déjà démarrée après un retour. Ces snapshots prennent plus de place.

### Isolation réseau : un VLAN par environnement

**VLAN par env.** (**Options**) donne à chaque environnement le **plus petit VLAN libre** de la plage. Le pont doit porter cette plage (VLAN aware ou trunk), et chaque VLAN doit être **routé et servi en DHCP**.

### RDP dans le navigateur (Guacamole) {#rdp-navigateur}

**RDP navigateur** (**Options**) permet à chacun d'ouvrir **ses** VM dans Guacamole, identifiants déjà remplis ([guide](labo.md#rdp-navigateur)).

- Il faut le [connecteur Guacamole](integrations.md#regler-guacamole) et un **groupe de connexions** réservé (`Labo`). {app} n'écrit nulle part ailleurs dans Guacamole.
- La connexion n'est donnée qu'au **compte Guacamole du propriétaire**, qui doit déjà exister. Avec le SSO, activez la création automatique des comptes. Le paramètre « Compte Guacamole d'une personne » dit s'il se reconnaît à l'adresse e-mail ou à l'identifiant.
- Un administrateur ne peut pas ouvrir les VM des autres. Chaque ouverture est tracée.

### Quotas par rôle

Chaque rôle qui donne « Utiliser le labo » a sa tuile : de 0 à 20 environnements, de 0 à 512 Go de RAM et de 1 à 365 jours.

- Sans quota réglé, c'est le **quota par défaut** des [Paramètres](parametres.md#labo) : 2 environnements, 16 Go et 30 jours. Un quota réglé l'emporte, **même à 0**.
- Avec plusieurs profils, la valeur la plus large compte.

| Rôle | Environnements | RAM | Durée maximale |
|---|---|---|---|
| Admin infra | 3 | 32 Go | 60 jours |
| Développeur | 2 | 16 Go | 30 jours |
| Support client | 1 | 8 Go | 14 jours |

## Templates et modèles

Personne ne peut rien créer sans accès à un template. La page *Labo › Templates et modèles* (`/lab/templates`) donne ces accès et assemble plusieurs VM en un modèle d'environnement.

- **Qui voit quoi** a une ligne par template et une colonne par destinataire (**Tout le monde**, groupes, personnes). Un clic sur une case donne l'accès ou le retire. L'accès est vérifié à nouveau à chaque création.
- **À vérifier** compte les templates sans cloudbase-init, sans accès donné ou absents du datacenter.
- **…** retire un template du labo, sans toucher à la VM.
- Les templates cloud-init d'[ISO et images › Modèles](inventaire.md#modeles-cloud-init) sont proposés d'office, avec la pastille **modèle**. Ils ne se retirent pas d'ici.

### Modèles d'environnement

- Un modèle a un nom, une description et 1 à 6 VM, chacune avec son template et son rôle. Vous pouvez le réserver à certains **rôles** ; sans choix, tous l'ont.
- Il n'est proposé qu'à ceux qui voient **tous** ses templates. S'il dépasse leur quota de RAM, il est grisé.
- Supprimer un modèle ne touche pas aux environnements déjà créés.

### VM seules : tailles et Linux

- Une VM seule prend la taille **S**, **M** ou **L**, réglée dans les Paramètres (`labo.taille.*`). Un modèle garde les tailles de ses templates.
- Une VM Linux (type d'OS `l26`) reçoit le compte cloud-init des Paramètres et les clés SSH de l'équipe et de la personne.
- Partez d'un [modèle cloud-init](inventaire.md#modeles-cloud-init) **avec l'agent QEMU**. AlmaLinux et Rocky l'ont déjà ; pour Debian et Ubuntu, installez-le dans le template. Sans lui, {app} ne connaît ni l'adresse de la VM, ni la fin de son premier démarrage.

## Demandes de prolongation

Un utilisateur qui a épuisé ses prolongations, ou atteint la durée maximale de son profil, vous envoie une demande. Elle arrive dans *Labo › Prolongations* (`/lab/requests`). La fonction **Accorder les prolongations** suffit pour ouvrir cette page.

- Chaque carte montre le demandeur, le motif, le ticket Odoo et l'effet d'un accord sur les dates.
- **Accorder** accepte une réponse facultative, **Refuser** exige un motif. Le demandeur reçoit votre réponse, et le geste est tracé.

## Tous les environnements

La page *Labo › Tous les environnements* (`/lab/all`) sert à voir qui utilise quoi, et à faire de la place. Elle montre la RAM du cluster et du labo, puis une ligne par environnement avec son propriétaire et son échéance.

- **Éteindre** ou **Démarrer** apparaît au survol, les autres actions sont dans le menu **⋯**. Chacune est tracée.
- **Prolonger** est grisé, avec la raison, quand la durée maximale du profil est atteinte.
- Un administrateur ne lit pas les mots de passe et n'ouvre pas les VM des autres.

## Le planificateur

Le planificateur fait seul l'extinction, les rappels et les suppressions. Il passe chaque minute, à l'heure locale du serveur :

| Quand | Ce qui est fait |
|---|---|
| Chaque soir, à l'extinction | Arrêt propre des VM qui l'ont demandé. |
| Chaque nuit, au retour | Retour à l'état propre, puis extinction. |
| À l'expiration | VM arrêtées, environnement « expiré ». |
| Au bout du délai | Environnement expiré non prolongé supprimé ; un environnement « en échec » l'est aussi, au même délai après sa date d'expiration. |
| Rappels | Avant l'expiration, à l'expiration, la veille de la suppression ; aussi dans Teams si réglé. |

- Un environnement occupé est repris à la passe suivante.
- Au démarrage de l'API, un environnement resté « en création » ou « en suppression » passe « en échec ». Rien n'est détruit à l'aveugle.

## Ce qui est fait dans Proxmox

Ce tableau donne la commande Proxmox équivalente à chaque geste du labo, pour vérifier ou refaire à la main.

| Action | Proxmox |
|---|---|
| Enregistrer les réglages | `pvesh create /pools --poolid labo` si le pool manque |
| Créer | Par VM : `qm clone` (VMID réservé), `qm set` (cloud-init : compte, mot de passe, clés SSH pour Linux ; taille ; VLAN ; tags `labo;owner-…`), `qm start`, attente de l'agent, `qm snapshot <vmid> etat-propre --vmstate 1` |
| Revenir à l'état propre | `qm rollback <vmid> etat-propre` |
| Garder l'état actuel | `qm delsnapshot`, puis `qm snapshot <vmid> etat-propre` |
| Snapshots perso | `qm snapshot <vmid> perso-<nom>` / `qm rollback` / `qm delsnapshot` |
| Supprimer | `qm stop`, puis `qm destroy <vmid> --purge --destroy-unreferenced-disks` |

- Avant d'arrêter, de restaurer ou de supprimer, {app} vérifie le VMID **et** le nom. Une VM reprise à la main n'est donc jamais touchée.
- Le jeton doit avoir `VM.Clone`, `VM.Allocate`, `VM.Config.Cloudinit`, `Pool.Allocate` et `Pool.Audit` sur le pool (rôle `WilcoLabo`, [Premiers pas](premiers-pas.md)).

## Ce qui est fait dans Guacamole

Si le RDP dans le navigateur est activé, {app} gère aussi les connexions Guacamole des VM du labo.

| Action | Guacamole |
|---|---|
| Première ouverture d'une VM | Une connexion RDP dans le groupe du labo, et `READ` au propriétaire. |
| Ouverture suivante | Rien, ou mise à jour de l'adresse. |
| Suppression de l'environnement | La connexion est retirée (en échec : « à supprimer à la main »). |

{app} ne touche jamais une connexion qui n'est plus la sienne. Le mot de passe n'est écrit que dans la connexion Guacamole.

## Délais techniques

Si une création échoue parce que votre stockage ou votre réseau est lent, vous pouvez allonger les attentes dans le groupe **Labo** des [Paramètres](parametres.md). Vous y trouverez l'attente de l'agent, la stabilisation, les essais de VMID, la lecture de l'IP, le planificateur, le nombre de snapshots perso et le nouvel essai d'un rappel.
