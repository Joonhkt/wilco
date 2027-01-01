# Secours : accéder à Proxmox sans {app}

Cette page sert le jour où {app} est arrêté, en panne ou compromis. Un administrateur doit alors pouvoir **entrer en root sur chaque nœud Proxmox et chaque PBS**, et **couper {app}** sans lui. Préparez-la à l'avance : une partie se remplit et se teste avant la panne.

## En résumé {#en-resume}

- **[Accès](#qui-detient-quoi)** : noter où se trouve chaque mot de passe et qui le détient.
- **[Entrer](#entrer)** : ouvrir Proxmox sans {app}, même si la 2FA bloque.
- **[Couper](#couper)** : retirer à {app} ses comptes et sa clé SSH, d'abord de façon réversible.
- **[Revenir](#revenir)** : rendre ses accès à {app}, puis contrôler.
- **[Essayer](#essai)** : répéter toute la procédure sur un datacenter de test.

## Les étapes {#etapes}

Voici l'ordre à suivre en urgence. Le détail de chaque étape est plus bas.

1. Ouvrez Proxmox sans {app} : `https://<nœud>:8006`, realm **Linux PAM**, utilisateur `root`, mot de passe puis code TOTP.
2. 2FA bloquée : tapez un **code de secours** à la place du code TOTP ([si la 2FA bloque](#tfa-bloquee)).
3. Une compromission : **désactivez les comptes** de {app} sur un nœud, puis retirez sa clé SSH, **avant** d'enquêter.
4. Le danger écarté : réactivez les comptes et recollez la clé, puis contrôlez avec **Tester la connexion**.

## Bon à savoir {#bon-a-savoir}

- Rien de ce qui tourne sur Proxmox ne dépend de {app} : VM, HA, sauvegardes et Ceph continuent sans lui.
- {app} ne garde ni le mot de passe root ni les codes de secours. Gardez-les ailleurs, à deux personnes ([qui détient quoi](#qui-detient-quoi)).
- Répétez la coupure et le retour sur un datacenter de test, avec la [liste d'essai](#essai).

## Qui détient quoi {#qui-detient-quoi}

Ce tableau dit où se trouve chaque accès et qui le tient. Remplissez-le une fois, puis relisez-le à chaque départ ou arrivée dans l'équipe.

| Quoi | Où il est | Qui le détient | Vérifié le |
|---|---|---|---|
| Mot de passe `root@pam` de chaque cluster Proxmox | Enveloppe ou coffre de mots de passe **hors {app}** | Au moins deux personnes | |
| Mot de passe `root@pam` de chaque PBS (compte propre à PBS) | Idem | Idem | |
| 10 codes de secours de la 2FA de root (montrés **une seule fois** à la pose, [Santé](sante.md) › « Poser la 2FA de root ») | Papier ou coffre **hors ligne** | Au moins deux personnes | |
| Application TOTP de root (la graine) | Téléphone de la personne qui a scanné le QR code | Une seule : les codes de secours couvrent sa perte | |
| Clé SSH **personnelle** d'un administrateur, posée dans `/root/.ssh/authorized_keys`, **sans** restriction (distincte de celle de {app}) | Poste de l'administrateur | Chaque administrateur d'astreinte | |
| Accès IPMI / iDRAC / iLO de chaque nœud (adresse, compte, mot de passe) | Coffre de mots de passe hors {app} (le connecteur en garde une copie chiffrée, inutilisable sans lui) | Au moins deux personnes | |
| Code de secours du coffre de {app} (montré **une seule fois** à sa création, [État de {app}](etat-wilco.md#code-de-secours-du-coffre)) | Papier ou coffre **hors ligne** | Au moins deux personnes | |
| Chemin réseau jusqu'aux nœuds et aux IPMI (VPN, rebond, réseau de gestion) | Documentation réseau | Équipe réseau | |

Si {app} est la seule porte qui mène à une information, comme le mot de passe d'un nœud, cette information est perdue le jour où {app} tombe. Elle doit exister ailleurs.

### Si le coffre est perdu {#coffre-perdu}

Si vous perdez le volume du connecteur, vous perdez les secrets de {app} et la clé de la chaîne d'audit.

- **Avec le code de secours du coffre**, ouvrez [État de {app}](etat-wilco.md#code-de-secours-du-coffre), puis **Restaurer avec le code de secours**. Il faut armer.
- Un secret dont l'adresse a changé depuis la copie n'est pas remis : la page le nomme, saisissez-le à nouveau.
- **Sans ce code**, il faut ressaisir chaque secret : jetons, clé SSH de maintenance, cartes, intégrations. Les lignes d'audit d'avant la perte ne se vérifient plus.

## Entrer sans {app} {#entrer}

Quatre portes mènent à un nœud, de la plus simple à la plus basse. Aucune ne dépend de {app}.

1. **Interface web de Proxmox** : ouvrez `https://<nœud>:8006`, realm **Linux PAM**, utilisateur `root`. Tapez le mot de passe, puis le code TOTP ou un code de secours. Pour un PBS, ouvrez `https://<pbs>:8007`, avec le même realm et `root`.
2. **SSH** : lancez `ssh root@<nœud>` avec votre clé personnelle, ou avec le mot de passe si `sshd` l'accepte (`PermitRootLogin`). La clé de {app} ne sert pas ici : elle n'ouvre que son script.
3. **Console IPMI / iDRAC / iLO** : ouvrez l'écran virtuel du nœud et connectez-vous en `root` avec le mot de passe. Cette porte marche même si le réseau du nœud est tombé.
4. **Console physique** : branchez un clavier et un écran sur le nœud.

Depuis un nœud, `pvesh`, `pveum`, `qm`, `pct`, `ha-manager` et `ceph` font tout ce que fait {app}. Sur un PBS, utilisez `proxmox-backup-manager` et `proxmox-backup-client`.

### Si la 2FA de root bloque {#tfa-bloquee}

- **Vous avez un code de secours** : il remplace le code TOTP. Chaque code ne sert qu'une fois, barrez-le sur la feuille.
- **Vous n'avez plus ni code ni téléphone**, mais l'accès SSH ou IPMI : sur le nœud, `pveum user tfa list root@pam` donne les identifiants, et `pveum user tfa delete root@pam --id <id>` retire un facteur.
- **Trop d'essais ont bloqué le compte** : lancez `pveum user tfa unlock root@pam`.
- Une fois tous les facteurs retirés, root se connecte avec son seul mot de passe. Reposez la 2FA le jour même (Santé › « Poser la 2FA de root ») et **notez les nouveaux codes**.

### Si le cluster a perdu le quorum {#sans-quorum}

Sans quorum, `/etc/pve` est en lecture seule. On se connecte encore, mais on ne peut plus modifier `authorized_keys`, les comptes ni les jetons du cluster.

- Rétablissez d'abord le quorum, en rallumant les nœuds ([Santé](sante.md)).
- En dernier recours, lancez `pvecm expected 1` sur **un** nœud, faites la coupure, puis rallumez les autres. Revérifiez ces modifications une fois le quorum revenu.

## Ce que {app} détient chez Proxmox {#ce-que-detient}

Pour couper {app}, il faut savoir ce qu'il a posé. Les noms sont ceux de la page [Premiers pas](premiers-pas.md) et de l'[architecture](architecture.md#identites-proxmox). `{app-id}` est l'identifiant de l'installation.

| Quoi | Où | Sert à |
|---|---|---|
| Utilisateur `{app-id}@pve` et son jeton `{app-id}` | Proxmox VE (cluster entier) | Tout ce que {app} lit et écrit |
| Utilisateur `wilco-provision@pve` et son jeton `provision` | Proxmox VE | Créer les comptes du realm `wilco` |
| Utilisateurs `<personne>@wilco` (et `local~…@wilco`, `ldap~…@wilco`) et leurs jetons `!wilco`, `!auto` | Proxmox VE, realm `wilco` | Une identité Proxmox par personne |
| Utilisateur `{app-id}@pbs` et son jeton `{app-id}` | Chaque PBS | Lire et opérer le PBS |
| **Clé SSH de maintenance** (commentaire `wilco-maintenance`), ligne `restrict,pty,command="/usr/local/sbin/wilco-maint"` | `/root/.ssh/authorized_keys` de chaque nœud et PBS. Sur Proxmox VE ce fichier est **partagé par le cluster** (`/etc/pve/priv/authorized_keys`) : une seule ligne pour tous les nœuds | Lancer les seules commandes du script signé, **dont un shell root** (`shell`, avec pseudo-terminal) |
| Script `/usr/local/sbin/wilco-maint` et dossier `/etc/wilco-maint` | Chaque nœud et PBS | Les commandes permises à la clé ; l'état de la 2FA posée par {app} |

Tant que le script est là, la clé SSH vaut donc un accès root au nœud. En cas de compromission, c'est la première chose à retirer.

## Couper {app} {#couper}

La coupure a deux niveaux : **réversible** d'abord, car rien n'est perdu, puis **définitif** si la compromission est confirmée. Coupez **avant** d'enquêter, et gardez une session root ouverte pendant toute l'opération. Avant de passer au définitif (étape 3), gardez les traces (étape 4).

### 1. Désactiver les comptes (réversible)

Les comptes sont partagés par le cluster. En root, sur **un** seul nœud :

```sh
pveum user modify {app-id}@pve --enable 0
pveum user modify wilco-provision@pve --enable 0
pveum user list --output-format json | python3 -c 'import json, sys; print("\n".join(u["userid"] for u in json.load(sys.stdin) if u["userid"].endswith("@wilco")))' > /root/comptes-wilco.txt
xargs -r -n1 pveum user modify --enable 0 < /root/comptes-wilco.txt
```

Un jeton d'un utilisateur désactivé est refusé (401). {app} ne peut plus ni lire ni écrire, mais ses jetons gardent leur secret. Pour vérifier, `pveum user list | grep -E '{app-id}@pve|wilco-provision|@wilco'` montre `0` dans la colonne *Enable*.

Chaque **PBS** a son propre compte, à désactiver à part :

```sh
proxmox-backup-manager user update {app-id}@pbs --enable 0
```

### 2. Retirer la clé SSH de {app} (réversible, copie gardée) {#retirer-la-cle-ssh-de}

Le fichier des clés est partagé par le cluster : faites-le sur **un** nœud, puis sur **chaque PBS**. Le fichier de `/etc/pve` n'accepte ni `sed -i` ni `chmod`. On écrit donc une copie à côté, puis on la met en place avec `mv`.

```sh
ak=$(readlink -f /root/.ssh/authorized_keys)
cp "$ak" "$ak.avant-coupure-$(date +%Y%m%d-%H%M%S)"
grep -v -e 'command="/usr/local/sbin/wilco-maint"' "$ak" > "$ak.new" || true
mv "$ak.new" "$ak"
grep -c 'wilco-maint' "$ak"    # attendu : 0
wc -l "$ak.avant-coupure-"* "$ak"   # attendu : une ligne de moins (ou plus si l'ancienne clé était posée deux fois)
```

Vos autres clés restent intactes. Sur un hôte hors cluster, les commandes sont les mêmes : `ak` vaut alors `/root/.ssh/authorized_keys`.

Si la ligne ne peut pas être retirée partout tout de suite, bloquez aussi le script **sur chaque nœud**, car il n'est pas partagé : `chmod 000 /usr/local/sbin/wilco-maint`. Pour revenir : `chmod 755`.

### 3. Définitif (compromission confirmée)

Ne le faites qu'une fois la coupure réversible en place et les traces gardées. Un secret retiré **ne revient pas** : il faudra un nouveau jeton et le ressaisir dans {app}.

```sh
pveum user token remove {app-id}@pve {app-id}
pveum user token remove wilco-provision@pve provision
proxmox-backup-manager user delete-token {app-id}@pbs {app-id}    # sur chaque PBS
```

- **Jetons des personnes** (`<personne>@wilco`) : listez-les avec `pveum user token list <utilisateur>`, puis retirez chacun avec `pveum user token remove <utilisateur> <jeton>`. Vous pouvez aussi laisser ces utilisateurs désactivés.
- **Mots de passe** : changez ceux des IPMI que {app} connaissait. Changez aussi le mot de passe root si {app} l'a déjà reçu, par exemple dans l'assistant « Rejoindre ».

### 4. Garder les traces

Copiez ces journaux avant de nettoyer :

- **Tâches Proxmox** : `/var/log/pve/tasks/` et `pvesh get /cluster/tasks`. La colonne *Utilisateur* nomme les jetons de {app}.
- **Connexions SSH** : `journalctl -u ssh --since "<date>" | grep 'Accepted publickey'`. La clé de {app} y a la même empreinte que sur sa page *Intégrations*.
- **Journal de chaque PBS**.
- **Journal d'audit de {app}** : il est **chaîné**, donc toute ligne modifiée casse la chaîne ([Architecture](architecture.md)).

## Revenir {#revenir}

Suivez ces étapes après un simple arrêt ou une panne, ou quand la compromission est écartée.

1. **Réactivez les comptes** : `pveum user modify {app-id}@pve --enable 1`, de même pour `wilco-provision@pve`, puis `xargs -r -n1 pveum user modify --enable 1 < /root/comptes-wilco.txt`. Sur chaque PBS : `proxmox-backup-manager user update {app-id}@pbs --enable 1`.
2. **Remettez la clé SSH** : recollez la commande d'installation de {app} ([Intégrations › Clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance)). Elle ajoute la ligne si elle manque et ne touche pas aux autres.
   - Vous pouvez aussi restaurer la copie avec `cp "$ak.avant-coupure-<date>" "$ak"`, ce qui écrase les changements faits depuis.
   - Si vous aviez bloqué le script, lancez `chmod 755 /usr/local/sbin/wilco-maint`.
3. **Recréez les jetons retirés définitivement** avec les commandes de [Premiers pas](premiers-pas.md) (`pveum user token add … --privsep 0`), puis ressaisissez le secret dans *Administration › Datacenters et PBS*.
   - Après une compromission, **changez aussi la clé SSH** de {app}, avec la nouvelle commande d'installation sur chaque nœud, et la clé de chiffrement `ENCRYPTION_MASTER_KEY`.
4. **Contrôlez** : **Tester la connexion** réussit sur le datacenter et la *Santé* n'affiche ni « jeton refusé » ni « clé SSH ». Essayez une action de lecture, puis lisez le journal d'audit.

Une prod hors de la stack a son propre connecteur, qui garde ses jetons dans son coffre ([Installation](installation.md#connecteur-distant)). L'arrêter avec `docker compose stop` coupe {app} de ce côté, sans toucher à Proxmox. Les étapes 1 et 2 de « Couper » coupent du côté de Proxmox.

## Liste d'essai {#essai}

Cette liste vérifie que vous savez entrer, couper et revenir. Jouez-la **sur un datacenter de test, avec une seconde personne**, jamais en production.

- Rejouez-la au moins deux fois par an, et après chaque changement de cluster ou de personnel.
- **Gardez une session root ouverte** du début à la fin, et vérifiez la coupure depuis une deuxième.
- Notez le résultat dans le compte rendu, plus bas.

| N° | Pas | Résultat attendu | Retour arrière |
|---|---|---|---|
| 0 | Sur un nœud : `pvecm status \| grep -i quorate` ; `ls -l /root/.ssh/authorized_keys` ; `grep -c wilco-maint /etc/pve/priv/authorized_keys` | `Quorate: Yes` ; lien vers `/etc/pve/priv/authorized_keys` ; 1 ligne (ou 0 si la clé n'est pas posée) | Aucun (lecture) |
| 1 | Navigateur, `https://<nœud>:8006`, realm **Linux PAM**, `root`, mot de passe de la feuille, code TOTP du téléphone | Connexion ; le tableau de bord s'affiche | Se déconnecter |
| 2 | Même connexion avec un **code de secours** de la feuille | Connexion ; le code ne marche plus au 2ᵉ essai | Barrer le code sur la feuille ; sur le datacenter de test, refaire une 2FA et de nouveaux codes si la réserve baisse |
| 3 | `ssh -o PubkeyAuthentication=no root@<nœud>` (mot de passe) | Shell root, ou refus net de `sshd` (alors noter « pas de mot de passe SSH » : la porte 3 ou la clé personnelle suffit) | `exit` |
| 4 | `ssh -i <clé personnelle> root@<nœud>` | Shell root sans mot de passe | `exit` |
| 5 | Console IPMI / iDRAC du nœud, écran virtuel, ouverture de session `root` | Invite de login puis shell root | Fermer la session, quitter l'IPMI |
| 6 | PBS : `https://<pbs>:8007` (realm **Linux PAM**) puis `ssh root@<pbs>` | Connexion, datastores visibles | Se déconnecter |
| 7 | Arrêter {app} : `docker compose stop api web` (sur son hôte) ; refaire les pas 1, 4 et 6 | Tout marche ; les VM et la HA ne bougent pas | `docker compose start api web` |
| 8 | **Mécanisme sur un compte jetable** : `pveum user add secours-essai@pve && pveum user token add secours-essai@pve t --privsep 0` (noter le secret), `pveum aclmod / -user secours-essai@pve -role PVEAuditor`, puis `curl -sk -H "Authorization: PVEAPIToken=secours-essai@pve!t=<secret>" https://<nœud>:8006/api2/json/version` | Réponse avec la version (le jeton marche) ; après `pveum user modify secours-essai@pve --enable 0`, **401** ; après `--enable 1`, il remarche | `pveum user token remove secours-essai@pve t && pveum user delete secours-essai@pve` |
| 9 | **Coupure réversible réelle** : étape 1 de « Couper » (`{app-id}@pve`, `wilco-provision@pve`, `@wilco`, PBS), {app} relancé | Dans {app} : **Tester la connexion** échoue sur le datacenter (jeton refusé), Santé rouge ; Proxmox continue ; `pveum user list` montre `0` | Étape 1 de « Revenir » ; **Tester la connexion** réussit |
| 10 | **Retrait de la clé** : étape 2 de « Couper » sur un nœud, puis `grep -c wilco-maint /etc/pve/priv/authorized_keys` sur un **autre** nœud | `0` sur les deux (fichier partagé) ; la copie `.avant-coupure-…` existe ; vos clés sont intactes (`diff` ne montre que la ligne retirée) ; dans {app}, le test de la clé SSH est refusé ; vos pas 4 et 5 marchent toujours | Étape 2 de « Revenir » ; le test de la clé SSH de {app} repasse au vert |
| 11 | Relire la sortie du pas 10 | Le `mv` n'a donné aucune erreur `Operation not permitted` ni `Input/output error` (sinon : quorum ou méthode, voir « Si le cluster a perdu le quorum ») | Aucun |
| 12 | **Définitif** (datacenter de test seulement) : étape 3 de « Couper » pour `{app-id}@pve`, puis un nouveau jeton et ressaisie du secret dans {app} (étape 3 de « Revenir ») | Après la coupure, {app} refuse ; après le nouveau jeton, **Tester la connexion** réussit | Le nouveau jeton **est** le retour ; l'ancien secret est perdu par construction |
| 13 | Lecture seule : `pveum user tfa --help`, `pveum user tfa list root@pam`, `proxmox-backup-manager user --help` | Les sous-commandes citées par cette page existent dans votre version (sinon corriger la page) | Aucun |
| 14 | Remettre le datacenter de test comme avant : {app} démarré, comptes et clé revenus, jeton de test supprimé | Santé du datacenter de test sans nouvelle alerte ; `ls /etc/pve/priv/authorized_keys.*` : décider quelles copies garder | — |

Voici le compte rendu à copier, un par séance :

| Date | Qui | Pas faits | Écarts | Page corrigée ? |
|---|---|---|---|---|
| | | | | |

Si un pas échoue, **c'est la procédure qui est fausse**, pas l'essai. Corrigez cette page avant de vous en servir un jour de panne.
