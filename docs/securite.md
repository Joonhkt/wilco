# Sécurité et garde-fous

Cette page explique comment {app} protège votre production et vos secrets. Un datacenter de **production** reste en lecture seule tant qu'on ne l'**arme** pas, chaque action passe par une seule fenêtre, et tout est tracé.

![Sécurité et garde-fous](images/page-securite.png)

## En résumé {#en-resume}

- **[Armement](#armer)** : ouvrir l'écriture sur une production, pour vous seul et pour un temps limité.
- **[Confirmations](#une-seule-fenetre-par-action)** : savoir ce qui vous est demandé avant chaque action.
- **[Console](#console-vnc)** : connaître les limites d'une session ouverte dans une VM ou sur un nœud.
- **[Secrets](#secrets)** : savoir comment les mots de passe et les jetons sont gardés.
- **[Certificats](#certificats)** : voir ce qui expire, puis importer ou renouveler.
- **[Audit](#audit)** : retrouver chaque action et chaque refus.

## Armer un datacenter de production {#armer}

L'armement se demande au moment d'agir, dans la fenêtre de l'action. Voici l'exemple de l'arrêt d'une VM.

1. Ouvrez l'action voulue (ici **Éteindre** sur une VM de production) : la fenêtre s'ouvre en **lecture seule**.

   ![Fenêtre en lecture seule](images/securite-1.png)

2. Cliquez **Armer** : le code à 4 chiffres paraît dans la fenêtre.

   ![Le code](images/securite-2.png)

3. Recopiez le code : « armé jusqu'à… » s'affiche. Cliquez le bouton de l'action (ici **Éteindre**) : elle part.

   ![Confirmer](images/securite-3.png)

4. Retrouvez l'action dans **Administration › Journal d'audit**, succès comme échec.

   ![Journal d'audit](images/securite-4.png)

Déjà armé, la fenêtre dit « armé jusqu'à 15:42 » et l'action part directement. Pour désarmer : cliquez « Armé jusqu'à… » en haut de la fiche.

## Bon à savoir {#bon-a-savoir}

- L'armement dure 30 min d'office et ne vaut que pour vous. La durée se règle dans Paramètres › Sécurité.
- Un datacenter de **test** est armé d'office.
- Une clé API/MCP n'arme jamais. Elle n'écrit en production que si une personne accorde sa demande d'armement, avec sa passkey si la production s'arme ainsi ([Claude Code](labo-mcp.md#armement)).
- Une clé d'automatisation peut aussi recevoir un **mandat**, pour agir seule sur un groupe d'objets pendant 30 jours d'office et 90 au plus. Il se donne avec un code à 4 chiffres, jamais sur une production armée par passkey, et ne couvre jamais un geste qui ouvre l'accès root ([Mon compte](compte.md#mandat)).
- Si {app} est indisponible ou compromis, suivez la page [Secours](secours.md).

## Rôles et fonctions

Chaque appel de l'API vérifie que vous avez la bonne **fonction** sur le bon **périmètre**. Une VM hors de votre périmètre répond 404, une fonction manquante 403. Ce tableau relie chaque ensemble de rôles technique à sa fonction ; pour donner des droits, utilisez la page [Droits](droits.md#catalogue-des-fonctions).

| Ensemble | Fonction | Autorise |
|---|---|---|
| `ReadInventory` | Voir l'infrastructure | Lire datacenters, inventaire, fiches, tâches, santé, rapports, Ceph |
| `PowerVm` | Cycle de vie des VM | Démarrer, arrêter, redémarrer, suspendre, démarrage auto |
| `ConsoleVm` | Console des VM | Console VNC |
| `SnapshotVm` / `DeleteSnapshotVm` | Snapshots / Supprimer des snapshots | Prendre, restaurer / supprimer |
| `BackupVm` | Sauvegardes | Sauvegarder, restaurer |
| `MigrateVm` | Migration des VM | Migrer |
| `HaVm` | Haute disponibilité | HA |
| `MoveDiskVm` | Déplacement des disques | Déplacer un disque |
| `ConfigureVm` | Configuration des VM | CPU, RAM, réseau, disques, CD, agent |
| `CreateVm` | Création et suppression de VM | « Nouvelle VM », « Cloner », « Supprimer » |
| `StopTasks` | Interrompre les tâches et les opérations | Arrêter une tâche ou une opération |
| `ApplyTools` | Outils en lot | Lancer un outil |
| `RefreshNodeUpdates` | Mises à jour des nœuds | `apt update` |
| `MaintainNodes` | Maintenance des nœuds | Assistant de maintenance, PG Ceph |
| `LaunchHelperScripts` | Maintenance des nœuds (et Création et suppression de VM) | Script Helper-Scripts (root sur le nœud) |
| `ArmDatacenter` | Armer un datacenter | Armer, désarmer |
| `ReadPbs` / `OperatePbs` | Voir / Opérer les serveurs PBS | PBS / GC, vérification |
| `ManageDatacenters` | Datacenters et serveurs PBS | Ajouter, modifier, supprimer |
| `ReadAudit` | Journal d'audit | Audit, export |
| `ManageRights` | Droits et comptes | Comptes, groupes, rôles |
| `ViewAs` | Voir comme | « Voir comme » (lecture, tracé) |
| `ManageIntegrations` / `ManageSettings` | Intégrations / Paramètres | Leurs pages |
| `UseLabo` / `ManageLabo` / `ApproveLaboExtensions` | Labo | Environnements / réglages / prolongations |
| `UseClients` / `AccessClients` / `OperateClients` | Clients | Voir / Guacamole / opérer |
| `ManageClientsRegistry` / `ManageClientsCatalog` | Registre / Catalogue | Fiches / opérations proposées |
| `RunClientOperations` / `DeployClients` / `DestroyClients` | Opérations, déploiement, destruction | — |
| `ReadPilotage` / `ManagePilotageCosts` | Pilotage / Régler les coûts | — |

## Datacenters de production : lecture seule tant qu'on ne les arme pas

Chaque datacenter et chaque PBS est déclaré **Production** ou **Test**. Voici ce que l'armement ouvre, et ce qui s'en passe.

- **En production**, vous armez pour vous seul, et c'est tracé. Un redémarrage de l'API reverrouille tout.
- **Une opération lancée armée** garde l'armement pour ses seules écritures, jusqu'à sa fin et 24 h au plus ([réglage](parametres.md)). La personne qui l'a lancée peut la relancer, réparer le service HA d'une étape ou la reprendre après un redémarrage de l'API sans se réarmer.
- Une opération arrêtée, finie ou désarmée perd cet armement. Si vous vous désarmez avant ou après un redémarrage de l'API, sa reprise redemande l'armement.
- **Sans armement**, trois gestes restent possibles, car ils n'ont pas d'effet sur la VM : la **console**, la **sauvegarde d'une VM** (hors mode stop) et la **sauvegarde d'un nœud** vers le PBS ([sa configuration](datacenters.md#sauvegarde-de-lhote)).
- Toute autre écriture vers Proxmox est refusée. La protection du datacenter est **relue à chaque écriture**.

### Armer avec un code à recopier

- Le code à 4 chiffres évite d'armer d'un clic machinal. Il est **à usage unique**, valable **2 min**, avec **3 essais**. Chaque refus est tracé, jamais le code.
- Le paramètre **Code à recopier pour armer** peut le retirer : un clic suffit alors.
- Votre armement ne fait pas écrire vos clés. L'accord donné à une clé ne vaut que pour elle ([détail](labo-mcp.md#armement)).
- Une clé n'ouvre ni console, ni terminal, ni shell (refus 403).
- Si vous armez ou désarmez dans un autre onglet, la fenêtre ouverte suit d'elle-même.

## Une seule fenêtre par action

Vous confirmez toujours à un seul endroit, et plus l'action est risquée, plus on vous en demande. Une fenêtre avec formulaire (Migrer, Ajouter un disque, Restaurer) montre en bas le **datacenter visé** et l'**armement**, et son bouton agit directement. Un geste sans formulaire ouvre une seule confirmation :

| Palier | Exemples | Ce qui est demandé |
|---|---|---|
| Simple | démarrage, snapshot, sauvegarde | Confirmer |
| Danger (rouge) | arrêt, arrêt forcé, reset, retour à un snapshot, restauration, actions groupées | Confirmer (datacenter armé) |
| Suppression | VM, environnement, datacenter | Ressaisir le nom |

## Console VNC

La console demande la fonction « Console des VM », sans armement, et chaque ouverture est tracée. Si la production s'arme par passkey, l'ouvrir se signe ([Passkeys](compte.md#passkeys)). Votre navigateur ne parle jamais directement à Proxmox.

- La session est à usage unique, pour vous seul. Elle doit s'ouvrir dans les 60 s et dure 8 h au plus.
- Vos droits sont revérifiés toutes les 5 min. Si vous les perdez, la console se ferme et dit pourquoi.

## Shell d'un nœud

Le shell donne un accès root à un nœud, donc à tout le cluster. C'est pourquoi ses conditions sont plus strictes que celles de la console.

- Il faut la fonction « Maintenance des nœuds » sur le datacenter **entier**. Un nœud membre d'un groupe d'objets ne suffit pas (refus 403 tracé).
- Il faut **armer**, dans la fenêtre même. L'ouverture et la fermeture sont tracées, et la session suit les règles de la console.
- {app} passe par la **clé SSH de maintenance**, limitée à un script signé. Sa commande d'installation se recolle une fois par cluster ([Intégrations](integrations.md#cle-ssh-de-maintenance)).
- Sans cette clé, {app} passe par le terminal de Proxmox (`termproxy`), qui exige un compte du realm `pam` avec `Sys.Console`. Un autre jeton est refusé avec la raison. Si seule l'invite « login: » s'affiche, connectez-vous à la main.

## Jeton Proxmox : le minimum utile

Le jeton de {app} n'a que les privilèges dont il se sert. Le rôle conseillé est décrit dans [Premiers pas](premiers-pas.md).

- Posez ce rôle **une seule fois, sur `/`**, et **aucun autre rôle** sur un chemin plus profond, sauf celui du labo sur `/pool/labo`.
- La mise à jour par la console Proxmox est réservée à `root@pam`. {app} ne demande jamais le mot de passe root pour la faire.

## Secrets

Voici comment {app} garde les mots de passe et les jetons, et quand il vous les redemande.

- **Jetons Proxmox** : ils sont chiffrés (AES-256-GCM, `ENCRYPTION_MASTER_KEY`) et ne partent que vers l'**adresse enregistrée**. Si vous changez l'URL ou le TLS, il faut **ressaisir le secret**.
- **Intégrations** : leurs secrets ne sont jamais réaffichés, ni écrits dans un log ou l'audit. Changer l'adresse de Loki, Prometheus ou Grafana efface leur jeton : redonnez-le pour la nouvelle adresse.
- **OpenID et annuaire** ([Paramètres](parametres.md#connexion)) : leurs secrets sont chiffrés et jamais réaffichés. Changer l'émetteur, le locataire, le client, le serveur ou le compte de lecture demande de les ressaisir. L'annuaire est toujours joint en chiffré (LDAPS ou StartTLS), et un mot de passe vide est refusé.
- **VM du labo** : leur mot de passe est chiffré et montré au seul propriétaire, avec une trace. Il est aussi écrit dans sa connexion Guacamole ([RDP](labo.md#rdp-navigateur)).
- **Comptes locaux** : les mots de passe sont hachés (PBKDF2-SHA256, 600 000 itérations). Un compte est bloqué 5 min après 5 échecs, selon *Échecs avant blocage* et *Durée du blocage* ([Paramètres](parametres.md)). L'administrateur ne connaît jamais le mot de passe utilisé : le provisoire ne donne aucun droit.
- **Se déconnecter** ferme partout les pages, consoles et terminaux ouverts de la personne. Les pages ouvertes revérifient aussi le compte, le mot de passe et les droits toutes les 60 s d'office ([Paramètres](parametres.md)).
- **Affichage dans un cadre** : aucun autre site ne peut inclure {app} (`X-Frame-Options: DENY`, `frame-ancestors 'none'`).

## HTTPS de l'interface {#https-de-l-interface}

{app} s'ouvre en HTTPS sur le port 8443, avec un certificat auto-signé créé au premier démarrage. Votre navigateur affiche donc un avertissement la première fois.

- Avant de l'accepter, comparez l'empreinte SHA-256 à celle du journal du conteneur `web`.
- Le port 8080 redirige vers le HTTPS, sauf pour l'API et le MCP, refusés en 400 : utilisez l'adresse `https://`.
- Pour servir votre propre certificat ou passer par un reverse proxy TLS, voyez [Installation › HTTPS](installation.md#https).

## Certificats {#certificats}

**Administration › Certificats** réunit tous les certificats que {app} connaît, pour voir lesquels expirent et les remplacer. La page demande la fonction **Certificats**, donnée d'office à l'admin infra.

### Lire la liste {#lire-les-certificats}

- Les certificats sont groupés par origine : {app}, les nœuds, les PBS (port 8007), les empreintes épinglées des datacenters et des IPMI, et les sites surveillés par Gatus. Les PBS, les empreintes épinglées des IPMI et les sites de Gatus sont en lecture seule.
- L'échéance est en jours : orange sous 30 jours, rouge sous 7 jours ou expiré. Ces seuils sont ceux de la Santé et se règlent dans Paramètres.
- Les trois chiffres du haut filtrent la liste. Un clic sur une ligne ouvre le détail, avec l'empreinte SHA-256 à copier.
- « Changé » signale un IPMI ou un nœud qui présente un autre certificat que celui épinglé. Pour un IPMI, un lien mène à la fiche du nœud.

### Certificat d'un nœud {#certificat-d-un-noeud}

Ces gestes demandent l'armement et sont tracés.

- **Importer un certificat** accepte un PFX, ou un PEM et sa clé. {app} contrôle aussitôt la clé et l'échéance, puis l'interface du nœud recharge. {app} ne garde jamais la clé.
- **Activer ACME** crée le compte s'il manque, puis commande le certificat. Il faut un courriel, un domaine et un défi : HTTP, avec le port 80 joignable, ou DNS, avec le plugin de Proxmox et ses variables.
- **Renouveler par ACME** lance le renouvellement et suit la tâche. Si la commande échoue, l'ancien certificat reste. Dans la Santé, **Certificat qui expire bientôt** porte ce bouton si le nœud a ACME.
- Un certificat de l'annuaire de test de Let's Encrypt porte le badge **Test**. **Activer ACME** est alors reproposé pour passer en vrai.

### Quand l'empreinte est épinglée {#empreinte-epinglee}

Si le datacenter épingle le certificat de ce nœud, un nouveau certificat doit aussi mettre à jour l'empreinte.

- **Après un import**, {app} interroge l'URL principale et réépingle seulement si le nœud présente exactement le certificat posé. Sinon, l'empreinte reste. L'attente se règle par `proxmox.certificat.attente`.
- **Après un renouvellement ACME**, rien n'est réépinglé d'office. La ligne passe à « Changé », et son détail montre l'ancienne et la nouvelle empreinte.
- **Accepter la nouvelle empreinte** demande l'armement, relit le certificat et ne réépingle que s'il est exactement celui montré.

### Certificat de {app} {#certificat-de-l-application}

Ces gestes valent en mode HTTPS « auto », sans armement, car rien n'est écrit dans Proxmox. En mode « file », le certificat se remplace dans la configuration du serveur.

- **Importer un certificat pour {app}** accepte un PFX et son mot de passe, ou un PEM et sa clé. Il est servi sans redémarrage.
- **Régénérer** crée un nouveau certificat auto-signé pour les mêmes noms, servi aussitôt. L'empreinte change, et les navigateurs redemandent de lui faire confiance.
- **Télécharger** donne le certificat public (.crt) à installer sur les postes, jamais la clé.

## TLS et URL de secours

Quand vous ajoutez un datacenter, vous choisissez comment {app} reconnaît le certificat de Proxmox. Il le vérifie **avant d'envoyer** le jeton.

| Mode | Ce qui est accepté |
|---|---|
| CA du cluster (recommandé) | Tout certificat signé par la CA collée : tous les nœuds, certificats renouvelés compris. |
| Empreinte épinglée | Ce seul certificat. |
| Vérifier | Un certificat reconnu par le conteneur, au bon nom. |

Un certificat que rien ne reconnaît est refusé. Un datacenter ou un PBS enregistré avec l'ancien mode « Ne pas vérifier » ne répond plus tant que son empreinte n'est pas acceptée : Santé › **Infrastructure** ouvre sa fiche, comparez l'empreinte, puis **Épingler et retester** et enregistrez. Le secret du jeton n'est pas redemandé.

Avec des [URL de secours](premiers-pas.md#url-de-secours), une modification n'est renvoyée ailleurs que si elle n'a pas pu partir.

## Audit

Le journal garde chaque action, réussie ou non, et chaque refus (*AccessDenied*). L'ID de corrélation relie tout ce qu'une action a déclenché ([Tâches, opérations, audit](taches-audit.md)).

Si le journal ne peut plus s'écrire (base pleine ou en panne), toute action qui modifie est refusée avant de commencer, y compris les commandes vers Proxmox, les consoles et l'affichage d'un secret. Désarmer, révoquer, se connecter et se déconnecter restent possibles.
