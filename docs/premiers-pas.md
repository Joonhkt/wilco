# Premiers pas

Cette page vous mène de l'installation à votre premier datacenter visible dans {app}. Il vous faut un accès root à un nœud Proxmox. Suivez les sections dans l'ordre la première fois, puis revenez-y pour chaque nouveau datacenter.

## En résumé {#en-resume}

- **[Assistant](#assistant-de-premiere-installation)** : régler la marque, la connexion et le premier compte.
- **[Jeton d'API](#creer-le-jeton-dapi-sur-proxmox-ve)** : donner à {app} un accès à Proxmox, complet ou en lecture seule.
- **[Jeton PBS](#creer-le-jeton-sur-proxmox-backup-server-facultatif)** : faire de même pour un serveur de sauvegarde.
- **[Datacenter](#ajouter-un-datacenter)** : l'ajouter, choisir sa protection et tester la connexion.
- **[Vérifier les droits](#verifier-les-droits)** : voir ce que le jeton permet, et corriger ce qui manque.
- **[Connecteur](#connecteur-d-une-prod)** : relier une prod située sur un autre site.

## L'assistant de première installation {#assistant-de-premiere-installation}

Au premier démarrage, un assistant s'ouvre dans le navigateur et règle tout, sans fichier à modifier.

1. **Le code** : lisez-le dans `docker compose logs api` (8 caractères, valable 1 h, 5 essais, une seule fois). Chaque essai faux et chaque code émis sont dans le journal d'audit.
2. **Marque** : le nom, le logo, le thème (de base, livré ou un `.zip`), la langue, et si vous en avez un, un fichier de [préréglages](installation.md#prereglages). Le vôtre s'applique après **Terminer**.
3. **Connexion** : comptes locaux seulement, **Microsoft Entra ID**, un **annuaire** (LDAP, Active Directory) ou un **autre OpenID**. **Tester** essaie le réglage avant de continuer.
4. **Premier compte** : identifiant et mot de passe du **compte local de secours** (tous les droits) : il entre même si Microsoft ou l'annuaire tombe.
5. **Adresse** : l'adresse où l'équipe ouvre {app} (proposée d'après votre navigateur) et le HTTPS : certificat de {app} (créé et renouvelé tout seul), **le vôtre** (`.pfx`, ou `.pem` avec sa clé) ou **un proxy HTTPS devant**.
6. **Connecteurs** : vos Proxmox sont **joignables d'ici** (le connecteur intégré suffit) ou **aussi sur d'autres sites** (l'écoute du tunnel s'ouvre, port 7424).
7. **Récapitulatif**, puis **Terminer** : tout est enregistré d'un coup, vous êtes connecté, l'assistant ne revient jamais.

L'assistant ne demande pas de datacenter : c'est le premier pas de la carte **Pour commencer**. Tous ces choix se changent ensuite dans **Administration › Paramètres**.

## Pour commencer {#pour-commencer}

Une fois connecté, vous trouvez sur le **Tableau de bord** une carte **Pour commencer**, qui guide les premiers gestes de l'administrateur.

- Elle propose d'ajouter un datacenter, d'inviter l'équipe, de brancher la messagerie et de sauvegarder les volumes. Chaque ligne ouvre l'écran qui convient.
- **Sauvegarder les volumes** renvoie à [Données et sauvegarde](installation.md#donnees-et-sauvegarde). Gardez le volume `cles` à part, hors ligne.
- **Fermer** cache la carte pour de bon.

## 1. Créer le jeton d'API sur Proxmox VE {#creer-le-jeton-dapi-sur-proxmox-ve}

{app} se connecte à Proxmox avec un **jeton d'API**, qui appartient à un utilisateur dédié du realm `pve`. Un seul jeton suffit pour tout le cluster. {app} peut [le créer pour vous](#ajouter-un-datacenter) ; pour le faire vous-même, lancez ces commandes en root sur **un** nœud :

```sh
pveum user add {app-id}@pve --comment "{app} jeton-auto"
pveum role add Wilco --privs "VM.Audit,VM.Console,VM.PowerMgmt,VM.Snapshot,VM.Snapshot.Rollback,VM.Backup,VM.Migrate,VM.Allocate,VM.Clone,VM.Config.Disk,VM.Config.CDROM,VM.Config.HWType,VM.Config.Options,VM.Config.CPU,VM.Config.Memory,VM.Config.Network,VM.Config.Cloudinit,VM.GuestAgent.Audit,SDN.Use,SDN.Audit,SDN.Allocate,Datastore.Audit,Datastore.AllocateSpace,Datastore.AllocateTemplate,Datastore.Allocate,Pool.Audit,Pool.Allocate,Sys.Audit,Sys.Console,Sys.Modify,Sys.PowerMgmt,Sys.Syslog,Sys.Incoming,Mapping.Audit,Mapping.Modify"
pveum aclmod / -user {app-id}@pve -role Wilco
pveum user token add {app-id}@pve {app-id} --privsep 0
```

- Le **secret** ne s'affiche qu'une fois.
- *Administration › Datacenters et PBS › Jetons d'API* écrit ces commandes **pour votre jeton**. Ce script marche aussi sur PVE 8, où il pose `VM.Monitor` au lieu de `VM.GuestAgent.Audit`.
- Si le jeton existe déjà, le script s'arrête avant de rien créer. Retirez l'ancien avec `pveum user token remove`, puis relancez.

> **Posez ce rôle une seule fois, sur `/`, et aucun autre rôle sur un chemin plus profond** (`/nodes`, `/storage`…), sauf celui du labo sur `/pool/labo`. Un rôle plus profond **remplace** celui de `/` : statistiques à 0, console refusée.

![Guide des jetons](images/jetons.png)

### Choisir l'accès {#acces-du-jeton}

- **Lecture et écriture** pose le rôle `Wilco` ci-dessus. Les écritures restent soumises à l'[armement](securite.md).
- **Lecture seule** pose `PVEAuditor`, un rôle intégré de Proxmox. {app} voit tout, mais Proxmox refuse chaque action, même armée.
- En lecture seule, les journaux des nœuds sont vides, car `PVEAuditor` ne donne pas `Sys.Syslog`. Sur PVE 8, les adresses lues par l'agent QEMU manquent aussi, faute de `VM.Monitor`.

### À quoi sert chaque privilège {#privileges-du-jeton}

| Privilège | Sert à |
|---|---|
| `VM.Audit` | Configuration, état, métriques des VM |
| `VM.Console` | Console intégrée |
| `VM.PowerMgmt` | Démarrer, arrêter, redémarrer, suspendre |
| `VM.Snapshot`, `VM.Snapshot.Rollback` | Snapshots |
| `VM.Backup` + `Datastore.AllocateSpace` | Sauvegardes |
| `VM.Migrate` | Migrations, évacuation, rééquilibrage |
| `VM.Config.Disk` + `Datastore.AllocateSpace` | Ajouter, déplacer, agrandir des disques |
| `VM.Config.CDROM` | Lecteur CD |
| `VM.Config.Cloudinit` | Cloud-init en SCSI |
| `VM.Config.Options` | onboot, type d'OS, agent |
| `VM.Config.CPU`, `VM.Config.Memory` | CPU et RAM depuis la fiche VM |
| `VM.Config.Network` + `SDN.Use` | Pont et VLAN d'une carte |
| `SDN.Audit` | Zones SDN |
| `SDN.Allocate` | Créer zones, VNets et sous-réseaux (« Nouveau VNet » de la page SDN) |
| `VM.GuestAgent.Audit` | Adresses vues par l'agent QEMU |
| `VM.GuestAgent.Unrestricted` (facultatif) | Mot de passe d'un compte dans la VM (fiche VM) ; PVE 8 : `VM.Monitor` |
| `Datastore.Audit` | Stockages et sauvegardes |
| `Datastore.AllocateTemplate` | Envoyer et télécharger des ISO |
| `Datastore.Allocate` | Supprimer une ISO (rôle existant : `pveum role modify Wilco --append 1 --privs Datastore.Allocate`) |
| `VM.Allocate`, `VM.Config.HWType` | Nouvelle VM (vérifiés avant de la lancer) |
| `VM.Clone` (facultatif) | Nouvelle VM depuis un template |
| `Pool.Audit` | Pools (sans lui, **aucune erreur** : pools vides) |
| `Pool.Allocate` | Ranger une VM dans un pool (nouvelle VM, changement de pool) |
| `Sys.Audit` | Cluster, tâches, HA, disques, Ceph, certificats, nœuds |
| `Sys.Console` | Ressources HA |
| `Sys.Modify` | `noout` de la maintenance, `apt update`, arrêt d'une tâche lancée ailleurs |
| `Sys.PowerMgmt` | Redémarrage et arrêt d'un nœud |
| `Sys.Syslog` | Journaux des nœuds (page Journaux ; rôle existant : `pveum role modify Wilco --append 1 --privs Sys.Syslog`) |

La mise à jour d'un nœud **par la console Proxmox** est réservée à `root@pam` en session, jamais à un jeton. Passez par la clé SSH, par Semaphore ou à la main. Cloner une VM demande aussi `VM.Clone` et `VM.Allocate`.

### Sur le cluster du labo {#jeton-du-labo}

Le labo demande un rôle de plus, sur ce cluster seulement :

```sh
# Labo : clones rangés dans le pool du labo (ici « labo ») ; les templates du labo doivent être dans ce pool
pveum role add WilcoLabo --privs "VM.Clone,VM.Allocate,VM.Config.Cloudinit,Pool.Allocate,Pool.Audit"
pveum aclmod /pool/labo -user {app-id}@pve -role WilcoLabo
```

### Statistiques des nœuds à 0 : un rôle est resté sur `/nodes` {#noeuds-sans-statistiques}

Les nœuds sont en ligne, mais affichent « 0 cœurs » et des barres vides, et l'évacuation est refusée pour « RAM insuffisante ». C'est qu'un rôle a été posé sur `/nodes`.

- **Vérifier les droits** ([plus bas](#verifier-les-droits)) montre chaque nœud masqué et la commande qui le libère. Les chiffres reviennent au rafraîchissement suivant.
- Un simple privilège manquant ne bloque que son opération (« Permission check failed »).

## 2. Créer le jeton sur Proxmox Backup Server (facultatif) {#creer-le-jeton-sur-proxmox-backup-server-facultatif}

Si vous avez un PBS, il lui faut son propre jeton, toujours créé à la main. Lancez ces commandes en root sur le PBS ; le guide *Jetons d'API* les écrit pour votre jeton :

```sh
proxmox-backup-manager user create {app-id}@pbs --comment "{app}"
proxmox-backup-manager user generate-token {app-id}@pbs {app-id}
proxmox-backup-manager acl update / Audit --auth-id {app-id}@pbs
proxmox-backup-manager acl update / Audit --auth-id '{app-id}@pbs!{app-id}'
# Facultatif : jobs de synchronisation (Remote.Audit, que le rôle Audit ne donne pas)
proxmox-backup-manager acl update /remote RemoteAudit --auth-id {app-id}@pbs
proxmox-backup-manager acl update /remote RemoteAudit --auth-id '{app-id}@pbs!{app-id}'
# Facultatif : garbage collection et vérifications depuis l'application
proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id {app-id}@pbs
proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id '{app-id}@pbs!{app-id}'
# Facultatif : arrêter une tâche lancée ailleurs (Sys.Modify sur /system/tasks, rôle Admin de PBS)
proxmox-backup-manager acl update /system/tasks Admin --auth-id {app-id}@pbs
proxmox-backup-manager acl update /system/tasks Admin --auth-id '{app-id}@pbs!{app-id}'
# Contrôle : droits effectifs du jeton (Datastore.Audit et Sys.Audit doivent apparaître)
proxmox-backup-manager user permissions '{app-id}@pbs!{app-id}' --path /
```

- Sur PBS, chaque rôle s'accorde **deux fois** : à l'utilisateur et au jeton.
- Ne donnez `Admin` que sur `/system/tasks`, jamais sur `/`.
- Sans ces droits, PBS renvoie des listes **vides**. {app} le détecte et donne les commandes manquantes ([diagnostic](pbs.md#droits-du-jeton-et-diagnostic)).
- En **Lecture seule**, le guide ne garde que `Audit` sur `/` et `RemoteAudit` sur `/remote`. Vous ne pouvez alors ni lancer de garbage collection ou de vérification, ni arrêter une tâche.

## 3. Ajouter le datacenter {#ajouter-un-datacenter}

Un assistant vous demande l'adresse, le jeton, le certificat et la protection, puis vous testez la connexion.

1. Ouvrez **Administration › Datacenters et PBS**, puis cliquez **Nouveau datacenter** (**Nouveau serveur PBS** pour un PBS).

   ![Nouveau datacenter](images/premiers-pas-1.png)

2. Étape **Adresse** : tapez le **Nom** et l'**URL de l'API** (`https://<ip-d-un-nœud>:8006` ; PBS : 8007), puis **Suivant**.

   ![Adresse](images/premiers-pas-2.png)

3. Étape **Jeton** : choisissez **{app} crée le jeton**. Tapez le **Compte** (`root@pam` d'office) et son **Mot de passe**, choisissez l'**Accès**, puis cliquez **Créer le jeton** ([ce que {app} crée](#jeton-cree-pour-vous)). Si vous avez déjà un jeton, choisissez **Le faire moi-même**, puis tapez son identifiant (`{app-id}@pve!{app-id}`) et son secret.

   ![Jeton](images/premiers-pas-3.png)

4. Étape **Certificat** : choisissez **CA du cluster** (recommandé) et collez le résultat de `cat /etc/pve/pve-root-ca.pem`. Pour un PBS ou un nœud isolé, choisissez **Épingler l'empreinte**.

   ![Certificat](images/premiers-pas-4.png)

5. Étape **Protection** : choisissez **Production** (lecture seule tant qu'on ne l'arme pas) ou **Test** (armé d'office), puis **Enregistrer**. Si un autre {app} semble déjà gérer ce Proxmox, l'étape le dit ; s'il y a agi depuis moins de 24 h (`proxmox.ajout.autre-wilco`), l'ajout demande une confirmation : la passkey d'un administrateur si l'armement par passkey est activé ; sinon armer un datacenter de production, ou recopier un code s'il n'y en a pas encore.

   ![Protection](images/premiers-pas-5.png)

6. Sur la carte du datacenter, cliquez **Tester la connexion** : la version et les nœuds s'affichent. Pour un PBS, ce sont les datastores et les droits du jeton.

   ![Tester la connexion](images/premiers-pas-6.png)

Le secret est chiffré et n'est jamais réaffiché. En modification, laissez-le vide pour le garder. Il faut le ressaisir si une URL ou la politique TLS change. Une URL qui mène à un autre cluster est refusée : déclarez un nouveau datacenter.

L'avertissement sur un autre {app} n'est pas une protection : un compte au nom choisi à la main n'est pas reconnu. Il ne concerne ni un changement d'adresse, ni un import de configuration.

### Quand {app} crée le jeton {#jeton-cree-pour-vous}

{app} crée l'utilisateur, le rôle, les droits et le jeton, comme le feraient les commandes, puis garde le secret.

- **Mot de passe** : il sert une seule fois. Il n'est ni enregistré, ni journalisé, ni écrit dans l'audit. Aucun outil MCP ne propose ce geste, car un mot de passe root ne passe pas par une IA.
- **Certificat auto-signé** : {app} s'arrête **avant** d'envoyer le mot de passe et montre l'empreinte. Comparez-la dans Proxmox, puis cliquez **C'est la bonne empreinte**. Elle est reprise à l'étape **Certificat**.
- **Second facteur (TOTP)** : le champ **Code à usage unique** apparaît quand Proxmox le demande.
- **Propriétaire du jeton** : ce n'est jamais `root@pam` ni le compte tapé, car le jeton aurait tous leurs droits.

Si l'un de ces éléments existe déjà et ne convient pas, {app} ne change rien et propose un autre nom :

- **Un jeton du même nom** n'est jamais remplacé (`-2`).
- **Un utilisateur** n'est repris que s'il porte la marque de {app} dans son commentaire, n'est dans aucun groupe, et n'a aucun droit ou exactement ceux de l'accès choisi (sinon `-2`). Le jeton hériterait sinon de ses droits.
- **Un rôle** (`Wilco`, `WilcoLabo`) n'est repris que s'il a exactement les privilèges de l'accès choisi (sinon `Wilco-2`).

### Vérifier les droits {#verifier-les-droits}

**Vérifier les droits** montre ce que {app} peut faire avec son jeton, sans rien écrire. Le bouton est sur la carte d'un datacenter, sous **Tester la connexion**, et en haut à droite de sa page.

![Droits du jeton](images/premiers-pas-7.png)

- **Le verdict** compte les fonctions possibles : « {app} peut faire 14 fonctions sur 19 ».
- **Les fonctions** sont rangées par famille : ✓ faisable, ✗ impossible, ⚠ possible sur une partie des nœuds ou des stockages. Un clic donne le droit qui manque, le chemin et les nœuds touchés.
- **« Non vérifié (délai) »** signale une lecture trop longue. Le délai se règle dans Paramètres.
- **Droits masqués** signale un rôle posé sur un chemin plus bas (`/nodes/<nœud>`), qui **remplace** celui de `/`. Chaque chemin dit ce qu'il a perdu, avec la commande `pveum acl delete` à copier.
- **Corriger** donne les privilèges à ajouter, les rôles à retirer et la commande de contrôle. Lancez-les dans le shell d'un nœud, puis cliquez **Revérifier**. `<rôle>` est le rôle posé, que donne `pveum acl list`.
- Si le rôle posé est un rôle intégré de Proxmox (`PVEAuditor`…), {app} propose de créer le rôle `Wilco` à côté, jamais de le modifier.
- **Tous les droits de {app}** liste chaque privilège du rôle, accordé ou non, et les commandes du rôle complet.

Le même bouton existe sur chaque hôte, pour les personnes qui gèrent les datacenters :

- **Sur un nœud**, il vérifie le jeton fonction par fonction, puis la clé SSH de maintenance. La clé n'est essayée que si le nœud est déjà joint.
- **Sur un hôte Docker**, il vérifie la connexion SSH, le groupe docker (sans sudo), les plugins `docker compose` et `buildx`, l'écriture dans le dossier des piles et la présence d'identifiants pour le registre privé.
- **Sur un PBS**, il montre les droits du jeton, avec les commandes à lancer.

### Sauvegarde par défaut

C'est le stockage **présélectionné** quand vous sauvegardez une VM ([fiche VM](fiche-vm.md#sauvegardes), [actions groupées](inventaire.md#selection-multiple-et-actions-groupees)), avec son mode et sa compression. S'il n'existe pas sur le nœud de la VM, {app} prend le seul PBS, sinon le premier stockage.

### Épingler la CA du cluster

La CA est la même sur tous les nœuds d'un cluster. Avec elle, {app} accepte **tous les nœuds**, donc les URL de secours, et les certificats **renouvelés**.

1. Sur un nœud, lancez `cat /etc/pve/pve-root-ca.pem`.
2. Collez tout le bloc (`BEGIN` … `END CERTIFICATE`) dans **CA du cluster**.
3. Cliquez **Tester la connexion** : chaque URL doit répondre.

Un certificat de nœud ou une clé privée sont refusés.

### Épingler l'empreinte TLS

L'empreinte convient à un PBS ou à un nœud sans CA. Elle ne vaut que pour **un** nœud.

1. Cliquez **Tester la connexion** sans empreinte. {app} s'arrête **avant d'envoyer le jeton** et montre celle du serveur.
2. Comparez-la avec Proxmox : `openssl x509 -in /etc/pve/local/pve-ssl.pem -noout -fingerprint -sha256`.
3. Cliquez **Épingler et retester**.

- Une empreinte qui change est refusée. Vérifiez-la avant de la remplacer.
- Avec un **certificat reconnu** (Let's Encrypt ou équivalent), l'empreinte casserait à chaque renouvellement. Le test propose alors **Passer en « Vérifier » et retester**, qui efface l'empreinte et vérifie le certificat.

### URL de secours

Sans URL de secours, le datacenter peut devenir injoignable quand son nœud d'entrée redémarre. Vous pouvez en donner jusqu'à 4, vers d'autres nœuds, en `https` et avec la CA épinglée.

- Une URL qui ne répond pas (refus, certificat, 5 s sans connexion) passe la main à la suivante. L'URL principale est retentée toutes les 2 min.
- Une modification partie sans réponse n'est jamais renvoyée ailleurs.
- La console s'ouvre sur le nœud qui sert.
- **Si vous n'en donnez pas**, {app} passe d'office par les autres nœuds du cluster, avec la CA ou l'empreinte épinglée. Avec les autorités du système, il faut des URL de secours.

## 4. Vérifier

Le datacenter apparaît maintenant dans le [Dashboard](dashboard.md), et la [Santé](sante.md) liste ce qui demande un regard.

### La page Datacenters et PBS

*Administration › Datacenters et PBS* s'affiche en **Cartes** ou en **Schéma**. Dans le schéma, un trait vert est l'URL principale, des tirets orange une URL de secours, et des pointillés rouges disent que rien ne répond.

![Infrastructure](images/infrastructure.png)

- Le menu **⋯** permet de modifier le datacenter, d'ouvrir son interface web, de voir les commandes du jeton ou de le supprimer.
- La suppression est refusée pour le datacenter du labo, et pour un datacenter qui porte des environnements ou a un job en cours.
- Une nouvelle adresse ou un nouveau jeton sont refusés s'ils mènent à un autre cluster, ou s'ils ne voient plus aucune VM : les droits, groupes et planifications sont gardés par numéro de VM. Pour un autre cluster, ajoutez un datacenter.
- **Autoriser les tâches automatiques** : sur un datacenter ou un PBS qui vient d'être ajouté, {app} ne fait rien seul (comptes des personnes, sauvegarde de nuit des nœuds, corrections sûres de la Santé, modèles et scripts) tant que vous n'avez pas cliqué ce bouton, une fois pour chacun. Ce que vous demandez ou planifiez y marche. Ceux qui existaient avant la mise à jour continuent comme avant.

## 5. Une prod avec son propre connecteur {#connecteur-d-une-prod}

Une prod installée sur un autre site se relie à {app} par un connecteur, sur sa propre VM. Le datacenter du labo n'en a pas besoin, car son connecteur est déjà dans {app}. Ouvrez d'abord le port 7424 du cœur ([Une prod hors de la stack](installation.md#connecteur-distant)), puis préparez cette VM, que vous pourrez cloner pour chaque prod :

| Élément | Valeur |
|---|---|
| Système | Debian 13 minimale, Docker Engine 24+ ; ou un conteneur LXC du modèle du connecteur |
| Taille | 1 vCPU, 512 Mo de RAM, 8 Go de disque |
| Réseau | sortie vers le cœur (7424) et vers le port 8006 des nœuds de la prod ; **aucun port entrant** |
| Heure | NTP actif : un ordre du cœur n'est accepté qu'à quelques secondes près (*Paramètres › Sécurité*) |
| Dossier | `sudo install -d -o 1654 -g 1654 -m 750 /etc/wilco-connecteur` (utilisateur `app` de l'image) |

1. Dans la page *Administration*, cliquez *Ajouter une prod*. Donnez un nom et les datacenters concernés, puis **copiez la commande** et lancez-la sur la VM.
2. Comparez le **code de 12 caractères** affiché sur la VM et à l'écran, puis liez avec votre passkey. Si un côté montre 6 chiffres, il est plus ancien : annulez et mettez-le d'abord à jour. Si la VM refuse le numéro reçu, mettez {app} à jour puis recommencez. Si la passkey est éteinte, armez les datacenters.
3. Démarrez le connecteur. Sa clé, son certificat et l'AC sont dans `/etc/wilco-connecteur`.
   - Avec la [stack du connecteur](installation.md#connecteur-compose) : `docker compose --profile connecteur up -d connecteur`.
   - Avec Docker seul : `docker run -d --name wilco-connecteur --restart unless-stopped --read-only --cap-drop ALL --security-opt no-new-privileges --tmpfs /tmp -v /etc/wilco-connecteur:/etc/wilco-connecteur:ro -v wilco-connecteur-coffre:/var/lib/wilco-connecteur <image>`.
   - En LXC, le [script](installation.md#connecteur-modele-lxc) démarre le service. Sinon : `pct exec <CTID> -- systemctl start wilco-connecteur`.
4. Vérifiez que le tunnel apparaît dans [État de {app}](etat-wilco.md).
