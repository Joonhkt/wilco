# Architecture de {app}

Cette page présente les pièces de {app} et la façon dont elles se parlent. Lisez-la avant de choisir où installer chaque pièce, ou pour comprendre pourquoi une écriture est refusée. Le principe tient en une phrase : **le cœur décide, le connecteur revérifie et exécute**. Derrière un connecteur distant, avec l'[armement par passkey](#passkeys-archi), un cœur piraté ne peut donc pas écrire n'importe quoi sur Proxmox.

## En résumé {#en-resume}

- **[Tout dans une stack](#tout-en-un)** : voir l'installation de départ.
- **[Des prods à part](#separee)** : isoler une production avec son propre connecteur.
- **[Connecteurs](#connecteurs)** : comprendre ces proxys placés devant Proxmox, local ou distants.
- **[Ordres signés](#ordres-signes), [armement](#armement) et [passkeys](#passkeys-archi)** : savoir ce qui protège une écriture.
- **[Identités Proxmox](#identites-proxmox) et [PBS](#identites-pbs)** : préparer un compte par personne et suivre son état.
- **[Glossaire](#glossaire)** : retrouver le sens d'un terme.

## Par défaut : tout dans une stack {#tout-en-un}

C'est l'installation de départ, celle qui convient tant que la stack peut joindre tous vos Proxmox.

![Tout dans une stack](images/architecture-tout-en-un.svg)

Une seule stack Docker Compose contient le cœur, la base, le connecteur local et, si vous le voulez, le portail. Il n'y a rien d'autre à installer ([Installation](installation.md)).

## Un cœur, des prods à part {#separee}

Choisissez ce montage pour isoler vos productions du réseau où tourne le cœur.

![Un cœur, deux connecteurs, un portail en DMZ](images/architecture-separee.svg)

Chaque prod a son connecteur, dans sa propre VM ou son propre conteneur LXC. Le cœur n'a aucune route vers les prods. Le portail client est en DMZ.

## Les pièces {#pieces}

Chaque pièce a un rôle précis et des limites. Vous trouverez ici ce qu'elle fait, ce qu'elle sait et ce qu'elle refuse, puis le détail des comptes que {app} crée sur Proxmox et PBS.

### Cœur {#coeur}

Il porte l'interface, la base et les droits. Il décide ce qui est permis et signe chaque ordre. Il ne tient aucun secret de Proxmox.

### Connecteurs {#connecteurs}

Les connecteurs ne font pas partie du cœur : ce sont des proxys placés devant Proxmox. Tous suivent le même chemin : l'ordre est signé par le cœur, vérifié par le connecteur, puis journalisé.

### Connecteur interne {#connecteur-interne}

Aussi appelé connecteur local, il est livré avec la stack de {app}. Il sert les datacenters que la stack peut joindre.

### Connecteur externe {#connecteur-externe}

Aussi appelé connecteur distant, il tourne dans sa propre VM ou son propre LXC, et il peut y en avoir plusieurs. Il n'a aucun port entrant : il ouvre lui-même le tunnel vers le cœur.

Il s'installe de trois façons : une **stack Compose** sur une VM Debian avec Docker, un **modèle LXC** non privilégié, ou un **script d'installation** lancé en root sur un nœud Proxmox. Le détail est dans [Une prod hors de la stack](installation.md#connecteur-distant) et [Premiers pas](premiers-pas.md#connecteur-d-une-prod).

### Portail client {#portail-client}

- Il vit en DMZ et ne connaît ni Proxmox ni le cœur : le cœur lui pousse la vue des clients, à sens unique ([Portail](installation.md#portail)).
- Un client y voit ses serveurs et fait quelques gestes d'une liste fermée, que le cœur revérifie.
- Chaque geste part avec le [compte Proxmox du client](#comptes-des-clients), limité à son pool. Sans ce compte prêt, le geste est refusé et la Santé nomme les clients concernés.

### Tunnel 7424 {#tunnel}

C'est la liaison entre un connecteur externe et le cœur : un WebSocket chiffré, avec un certificat de chaque côté (mTLS) et la seule AC interne. Le port 7424 reste fermé tant qu'aucune prod ne l'utilise. Si le tunnel se coupe, un ordre en vol n'est jamais rejoué.

### Coffre {#coffre}

Les jetons Proxmox, la clé SSH et les accès BMC sont gardés chiffrés dans le connecteur, jamais dans la base du cœur. Pour un connecteur externe, on les saisit sur sa VM. Le coffre du connecteur local est le volume `connecteur-data` : [sauvegardez-le](installation.md#donnees-et-sauvegarde).

### Ordres signés {#ordres-signes}

- Chaque écriture part du cœur sous forme d'un ordre signé. Il sert une seule fois, vaut quelques minutes et s'adresse à un seul connecteur.
- Le connecteur refuse un ordre faux, rejoué, expiré ou mal adressé. Pour une prod armée par passkey, l'ordre en porte aussi la preuve.
- La clé qui signe les ordres se change depuis [État de {app}](etat-wilco.md#changer-la-cle-du-coeur), avec une passkey d'administrateur.

### Armement {#armement}

Une prod est en lecture seule tant qu'on ne l'arme pas. L'armement dure 30 minutes par défaut et ne couvre que la personne qui l'a donné ([Sécurité](securite.md)). Le connecteur le revérifie à chaque écriture.

### Passkeys {#passkeys-archi}

Une passkey signe la portée de l'armement : le datacenter, les gestes permis, leur nombre et la durée. Elle prouve qu'une personne est là et borne les dégâts ([Mon compte](compte.md#passkeys)). Le code à 4 chiffres reste pour le labo et les tests.

- **Prod servie par un connecteur distant** : c'est le connecteur qui juge la preuve, avec **ses** clés de confiance. L'administrateur de la prod les pose sur la VM, dans le fichier `passkeys.json`, à côté du certificat.
- **Ce que ce connecteur vérifie** : la passkey, le connecteur et le datacenter visés, la fin de la portée, les gestes et les cibles. Il compte lui-même les écritures (`portees-comptees.json`), et un redémarrage ne remet pas ce compte à zéro. Un cœur compromis ne peut donc pas lever le plafond.
- **Adresse de signature** : réglez `OriginePasskeys` sur la VM, avec l'adresse de {app} où les passkeys sont signées. Sans elle, toute écriture non dispensée est refusée.
- **Révocation** : désarmer révoque l'armement en cours. Retirer une passkey, désactiver la personne ou lui retirer un droit révoque toutes ses portées, y compris sur le connecteur distant.
- **Tunnel coupé** : le connecteur garde les révocations (`portees-revoquees.json`). Après une coupure plus longue que « Coupure du connecteur distant » ([Paramètres](parametres.md), 60 min), il refuse toutes les portées vues avant. Il faut les signer à nouveau.
- **Jobs programmés et clés API/MCP** : la portée se signe à la programmation, puis elle est revérifiée et comptée à chaque lancement. Pour une programmation que le cœur juge lui-même, elle n'a ni date de fin ni nombre de lancements ; pour une clé ou un connecteur distant, elle en a. Retirer la passkey, un droit ou le compte arrête les jobs signés par cette personne ; désarmer ne les arrête pas. Chaque opération est limitée à 200 écritures (« Écritures par opération d'une clé ou d'un job »).

### Audit chaîné {#audit-chaine}

Chaque ligne du journal porte l'empreinte de la précédente. Une ligne modifiée, supprimée ou ajoutée casse la chaîne, et la Santé le dit ([État de {app}](etat-wilco.md)).

### Identités Proxmox {#identites-proxmox}

Chaque personne a son compte Proxmox (realm `wilco`) et son jeton : une écriture faite par Marie est au nom de Marie dans le journal de Proxmox. Les actions automatiques passent par le jeton `!auto`. Les délais se règlent dans les [Paramètres](parametres.md).

#### Préparer le cluster {#identites-preparation}

La préparation se fait une fois par cluster, en root. Les commandes complètes sont dans la fiche du datacenter › Identités Proxmox › « Voir la préparation », et **Copier** prend tout le bloc. Elles créent :

- le realm `wilco`, fermé (OpenID `https://wilco-ferme.invalid`) : personne ne s'y connecte à l'interface de Proxmox ;
- un groupe `wilco-<profil>` par profil, plus `wilco-systeme`, `wilco-labo` et `wilco-modeles`. Chacun a son rôle de même nom sur `/`, ou sur son seul pool pour le labo, jamais avec `Permissions.Modify` ni `Sys.Modify` ;
- le compte `wilco-provision@pve`, qui crée les autres comptes. Il a `Realm.AllocateUser` sur `/access/realm/wilco`, `User.Modify` sur chaque groupe `wilco-*`, et `WilcoProvScope` (`Permissions.Modify` seul) sur `/pool`, `/vms`, `/storage`, `/sdn` et `/nodes`, jamais sur `/` ;
- son jeton `provision`, puis le contrôle `pveum acl list | grep wilco`.

Proxmox ne montre le secret du jeton qu'une fois : collez-le tout de suite dans {app} (**Coller le jeton de création**). Pour un connecteur distant, la fenêtre donne la commande `wilco-connecteur jeton-provisionnement <datacenter>`, à lancer sur sa VM. Sans ce jeton au coffre, les identités restent désactivées.

{app} n'utilise ce jeton que pour créer les comptes et poser des rôles `wilco-*` à des comptes `@wilco`. Le connecteur refuse toute autre écriture d'ACL.

#### Suivre l'état {#identites-etat}

Le bloc **Identités Proxmox** est dans le Résumé de la fiche du datacenter. Il faut être Admin infra, avec la fonction « Droits et comptes ».

| État | Sens |
|---|---|
| **Désactivées** | Les écritures partent avec le jeton partagé. |
| **Premier passage** | Les comptes sont en cours de création. |
| **Actives** | Chaque personne écrit avec son compte. |
| **Bloquées** | Un groupe `wilco-*` contient un compte d'une autre realm ou un droit refusé. Tant qu'il est douteux, aucun compte ni droit n'est donné ; les départs et les retraits passent. |
| **Lecture impossible** | Le dernier passage a échoué. |
| **Arrêtées** | Il n'y a plus de passage, et les écritures partent avec le jeton partagé. |

- Le bloc donne le prochain passage, **Relancer le passage**, **Vérifier les droits du jeton** et un tableau par personne (CSV).
- Une personne sans compte prêt, nouvelle ou qui vient de recevoir un droit, voit son écriture refusée. Elle n'est jamais faite avec le jeton partagé.
- Sa connexion ou ce refus lance un passage, au plus un par délai réglé. Elle réessaie une minute plus tard.
- Si l'adresse du serveur change, {app} efface le jeton de création et les jetons des personnes, qui ne partent jamais vers la nouvelle. Les écritures sont refusées en attendant : désactivez les identités, puis collez un nouveau jeton de création.

#### Désactiver les identités {#identites-desactiver}

- **Arrêter seulement** garde les comptes, mais ne les renouvelle plus : leurs jetons valent jusqu'à leur fin. Les écritures repartent avec le jeton partagé, au nom de personne. Le jeton de création est effacé.
- **Arrêter et supprimer** supprime les jetons et les comptes. C'est **irréversible**. Pour revenir, refaites « Voir la préparation » avec un nouveau jeton de création : les comptes sont recréés avec les mêmes noms et des jetons neufs.

#### Portée des droits {#identites-portee}

- **Datacenter entier** : un droit sur « tout », sur un datacenter ou sur un groupe d'objets qui le contient en entier place la personne dans le groupe de son profil.
- **Portée plus fine** : la personne va dans le groupe `wilco-portee`, qui n'a aucune ACL. Elle reçoit le rôle de son profil sur ses seuls objets.
- **Priorité** : un droit sur le datacenter entier l'emporte sur les droits fins, et **Bloqué** l'emporte sur tout.
- Chaque passage recalcule ces ACL : un objet sorti de la portée perd la sienne.
- Une ACL que {app} ne pose pas sur un compte `@wilco` (autre rôle, `/`, `Permissions.Modify`) bloque aussi ce qui donne un droit.

| Objet | Chemin de l'ACL |
|---|---|
| Pool, client | `/pool/<pool>` |
| VM, modèle, hôte Docker | `/vms/<n°>` |
| Stockage, ISO | `/storage/<stockage>` |
| Réseau | `/sdn/zones/<zone>[/<vnet>]` |
| Nœud | `/nodes/<nœud>` |
| Labo | Son pool, avec le rôle du labo du profil |

**Stockages et réseaux** : un profil qui y écrit reçoit le rôle réduit `wilco-ressources`, qui permet d'utiliser et non d'administrer.

- Ce rôle a `Datastore.AllocateSpace`, `Datastore.Audit`, `SDN.Use` et `SDN.Audit`. Un profil qui ne fait que lire garde son rôle.
- N'ajoutez pas d'autre privilège à ce rôle : le connecteur refuserait de le poser. S'il manque sur le cluster, le passage signale « rôle absent » et ne pose rien sur les stockages et les réseaux.

#### Comptes des clients du portail {#comptes-des-clients}

- Chaque client actif a un compte `wilco-client-<code>@wilco`, sans groupe, avec un seul jeton au coffre. Il est renouvelé comme ceux des personnes. Si aucun geste n'est permis au portail, aucun compte n'est créé.
- Ce compte a le rôle `wilco-portail` sur le seul `/pool/<pool du client>`. Un serveur qui entre dans le pool ou en sort suit tout seul.
- Le rôle n'a que les privilèges des gestes permis (réglage « Gestes permis aux clients ») :
  - `VM.PowerMgmt` pour démarrer, arrêter et redémarrer ;
  - `VM.GuestAgent.Unrestricted` (PVE 8 : `VM.Monitor`) pour redémarrer un service ;
  - `VM.Backup` et `VM.Allocate` pour restaurer.
- Il n'a jamais `Datastore.*`, `Sys.*`, `SDN.*` ni `Permissions.Modify`. Un droit de plus sur ce compte, ou un droit ailleurs que sur un pool, bloque le passage.
- Quand un client est retiré, son compte et son jeton sont supprimés.

#### Identités PBS {#identites-pbs}

Le modèle est le même sur chaque serveur PBS : un compte par personne, sans mot de passe, nommé `wilco~<nom Proxmox>@pbs`, avec les jetons `wilco` et `auto`. Les ordres système passent par `wilco-systeme@pbs`. Les clients du portail n'ont pas de compte PBS : leurs restaurations passent par Proxmox.

PBS n'a ni groupes ni rôles personnalisés. Chaque compte et chacun de ses jetons reçoit donc ses ACL, avec les seuls rôles intégrés. Seule la fonction « Opérer les serveurs PBS » écrit, et la lecture garde le jeton du serveur.

| Droit dans {app} | ACL posée sur PBS |
|---|---|
| « Opérer les serveurs PBS » sur « tout » ou sur le serveur (groupe d'objets) | `Admin` sur `/` |
| Datastore membre d'un groupe d'objets | `DatastoreAdmin` sur `/datastore/<store>` |
| Namespace membre | `DatastoreAdmin` sur `/datastore/<store>/<ns>` |
| Datacenter entier, son stockage « pbs » écrit dans un namespace | `DatastoreAdmin` sur ce namespace |
| Datacenter entier, son stockage écrit à la racine | `DatastoreAdmin` sur `/datastore/<store>`, sans propagation |
| Lecture seule, Bloqué | aucun compte |

- **PBS est moins fin que {app}** : `Admin` couvre tout le serveur (redémarrage, disques, comptes de synchro). À la racine d'un datastore, `DatastoreAdmin` permet aussi son nettoyage. {app} garde la règle fine et refuse le reste.
- **Préparation** : une fois par serveur, en root, dans la fiche du serveur PBS › Identités PBS › « Voir la préparation ». Elle crée le compte `wilco-provision@pbs`, son jeton `provision` et le rôle `Admin` sur `/access`.
- **Compromis** : PBS ne donne `Permissions.Modify` que par `Admin`, donc ce jeton peut poser n'importe quelle ACL. {app} le garde au coffre et ne s'en sert que pour les comptes `wilco~…` et `wilco-systeme`, avec les rôles `DatastoreAdmin` (sur un datastore) et `Admin` (sur `/`). Il ne pose jamais de mot de passe.
- **Actives** : une écriture sans compte prêt est refusée (« Pas d'identité PBS prête »), jamais refaite avec le jeton du serveur.
- **Désactivées** : les écritures partent avec le jeton du serveur.

## Glossaire {#glossaire}

Ces termes reviennent dans toute l'aide et dans l'interface. Le tableau donne le sens de chacun en une ligne.

| Terme | Sens |
|---|---|
| Cœur | L'application : interface, base, droits. Décide et signe. |
| Connecteur | Le proxy placé devant Proxmox, PBS, SSH et BMC, hors du cœur. Vérifie puis exécute. |
| Connecteur interne | Le connecteur local, livré avec la stack de {app}. |
| Connecteur externe | Un connecteur distant, dans sa VM ou son LXC, sans port entrant. Il peut y en avoir plusieurs. |
| Portail client | Page des clients en DMZ, alimentée par le cœur, sens unique. |
| DMZ | Réseau tampon entre Internet et l'intérieur. |
| Tunnel 7424 | Liaison chiffrée (mTLS) ouverte par le connecteur vers le cœur. |
| mTLS | TLS où chaque côté prouve son identité par un certificat. |
| Coffre | Stockage chiffré des secrets, dans le connecteur. |
| Ordre signé | Écriture signée par le cœur, à usage unique et à durée courte. |
| PDP | Point de décision : le cœur, qui décide. |
| PEP | Point d'application : le connecteur, qui revérifie et exécute. |
| Armement | Droit d'écrire sur une prod, 30 minutes, pour une personne. |
| Portée | Ce que l'armement permet : datacenter, gestes, nombre, durée. |
| Passkey | Clé de sécurité (Touch ID, Windows Hello…) qui signe la portée. |
| Audit chaîné | Journal dont chaque ligne contient l'empreinte de la précédente. |
| Identité Proxmox | Compte et jeton Proxmox propres à chaque personne. |
| Geste | Action nommée d'une liste fermée, sans commande libre. |
