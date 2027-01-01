# Intégrations : notifications et connecteurs

*Administration › Intégrations* relie {app} à vos autres outils. Un Admin infra y règle les **notifications** (messagerie, Teams, Odoo), les **connecteurs de l'espace Clients** (Semaphore, Guacamole, Uptime Kuma, Gatus), la clé SSH de maintenance et la connexion par Entra ID.

**Un canal non réglé ou en panne ne bloque jamais rien** : la notification est notée au journal, et ce qui l'a déclenchée continue.

![Intégrations : notifications et connecteurs](images/page-integrations.png)

## En résumé {#en-resume}

- **[Messagerie](#regler-la-messagerie-smtp), [Teams](#regler-microsoft-teams) et [Odoo](#regler-odoo)** : envoyer les notifications par mail, dans un canal ou en ticket.
- **[Webhooks](#webhooks-sortants)** : prévenir un autre système, avec un envoi signé.
- **[Connecteurs](#connecteurs-de-lespace-clients)** : relier Semaphore, Guacamole, Uptime Kuma, Gatus et Terrakube à l'espace Clients.
- **[Clé SSH de maintenance](#cle-ssh-de-maintenance)** : laisser {app} mettre à jour et dépanner vos nœuds.
- **[Identités](#identites)** : connecter l'équipe et les clients par Entra ID ou un autre fournisseur.
- **[Tester](#tester)** : vérifier un réglage sans rien modifier dans l'outil visé.
- **[Journal](#journal-des-notifications)** : retrouver un envoi et la raison d'un échec.

## Brancher la messagerie {#etapes}

La messagerie est le premier service à brancher, car presque toutes les notifications passent par elle. Ces étapes vont jusqu'au premier mail reçu.

1. Ouvrez **Administration › Intégrations** : une tuile par service, avec son état, son interrupteur, **Assistant** et **Tester**.

   ![Tuile Messagerie](images/integrations-1.png)

2. Sur **Messagerie**, cliquez **Assistant**, puis tapez le **Serveur SMTP**, le **Chiffrement** et le **Port**.

   ![Assistant, étape Serveur](images/integrations-2.png)

3. Passez **Compte** (vide : relais sans authentification), puis tapez l'**Expéditeur** et les **Destinataires de la messagerie**.

   ![Assistant, étape Expéditeur](images/integrations-3.png)

4. Cliquez **Envoyer le message de test**, puis **Enregistrer et activer**.

   ![Assistant, étape Tester](images/integrations-4.png)

5. Ouvrez l'onglet **Journal** : chaque envoi y figure, **Envoyé** ou **Échec** avec la raison.

   ![Journal des notifications](images/integrations-5.png)

## Bon à savoir {#bon-a-savoir}

- **Teams** et **Odoo** se règlent de la même façon, par leur **Assistant**. **Tester** ne crée jamais de ticket.
- Les secrets sont chiffrés et jamais réaffichés. Un secret laissé vide garde celui enregistré.

## La page {#la-page}

La page a trois onglets : **Réglages**, **Journal** et **Connecteurs**. Elle montre aussi le résumé des notifications des 30 derniers jours.

- La couleur d'une **tuile** donne l'état du service :
  - une coche verte : il est configuré ;
  - rouge : le dernier test a échoué, ou un secret est à ressaisir ;
  - orange : le réglage est incomplet ;
  - en pointillés : le service n'a jamais été réglé, ou il est désactivé.
- **Assistant** règle un service pas à pas et vérifie chaque étape. Il existe pour la messagerie, Teams, Odoo, Semaphore, Guacamole, Uptime Kuma et l'import du registre.
- **⋯ › Régler** ouvre tous les champs dans un seul formulaire.
- Un lien ouvre directement un assistant : `/integrations?assistant=smtp` (ou `teams`, `odoo`, `semaphore`, `guacamole`, `kuma`, `registre`).

## Ce qui est envoyé, et quand {#ce-qui-est-envoye-et-quand}

Vous saurez ici quels messages {app} envoie, par quel canal, et dans quelle langue chacun les reçoit.

| Message | Canaux | Déclenché par |
|---|---|---|
| **Demande aux administrateurs** | Ticket Odoo (si besoin), mail aux **destinataires de la messagerie**, carte Teams | Prolongation du [labo](labo.md) (avec ticket) ; nouveaux points critiques de la [Santé](sante.md) (sans ticket) |
| **Message à une personne** | Mail | Rappels d'expiration du labo, réponse à une prolongation, action manuelle attendue d'une opération |
| **Annonce Teams** | Carte dans le canal | Rappels du labo, si « Rappels aussi dans Teams » |
| **Message de test** | Le canal testé | **Tester** |

- L'événement **Correctif paru pour une faille en attente** envoie un mail par VM dès que le correctif paraît. Il est dans le groupe Sécurité, et activé d'office par mail ([Failles](rapports.md#failles)).
- Le ticket Odoo est créé d'abord, pour que le mail et la carte citent son numéro.
- Les messages portent le lien **Ouvrir dans {app}** si `PUBLIC_URL` est réglée.
- Chaque canal a **12 secondes** pour répondre.

### Langue des messages {#langue-des-messages}

- Un **mail** est écrit dans la langue que le destinataire a choisie dans [Mon compte](compte.md). Sans choix, ou pour une adresse sans compte, c'est la langue par défaut ([Paramètres › Interface](parametres.md#interface)).
- Quand un message a plusieurs destinataires, un mail part par langue.
- **Teams**, les tickets **Odoo** et les **webhooks** sont partagés : ils utilisent toujours la langue par défaut.

## Régler la messagerie (SMTP) {#regler-la-messagerie-smtp}

Voici tous les champs du formulaire, puis les cas qui empêchent souvent un mail de partir ou d'arriver.

| Champ | Rôle |
|---|---|
| Serveur SMTP | Nom d'hôte ou IP, sans `smtp://` ni port. |
| Chiffrement | **STARTTLS** (587), **SSL / TLS** (465) ou **Aucun** (relais interne, 25). |
| Port | Vide : celui du chiffrement. |
| Identifiant, mot de passe | Vides : relais sans authentification. |
| Expéditeur, nom | Le « De » (`wilco@example.com`, « {app} »). |
| Destinataires de la messagerie | 20 au plus, une par ligne ou séparées par des virgules. |

- **Certificat** : le conteneur doit reconnaître le certificat du serveur. Sinon, l'envoi échoue avec « Négociation TLS impossible ».
- **Microsoft 365** : passez par un relais, sur le port 25, en STARTTLS et sans identifiant.
- **Adresse de l'application** : si elle n'est réglée ni dans [Paramètres › Sécurité](parametres.md#adresse-application) ni par `PUBLIC_URL`, les mails partent sans lien. Le formulaire, le mail de test et la **Santé** le signalent. Cliquez **Régler l'adresse** pour corriger.
- **Boîte d'essai** : avec [Mailpit](https://mailpit.axllent.org) ou MailHog, les mails restent dans la boîte et aucun ne part. La tuile et la [Santé](sante.md) le disent, et **Ouvrir la boîte** permet de les lire. Pour de vrais envois, réglez un autre serveur.
  - La boîte est cherchée sur une adresse privée. Son interface web est attendue sur le port `notifications.boite-essai.port` (8025).

## Régler Microsoft Teams {#regler-microsoft-teams}

Teams publie les messages de {app} dans un canal, grâce à un webhook que vous créez dans Teams.

1. Dans Teams, ouvrez **•••** sur le canal, puis **Workflows** › « Publier dans un canal quand une requête webhook est reçue ».
2. Copiez l'URL donnée à la fin, collez-la dans **URL du webhook**, puis cliquez **Tester**.

Cette URL est un **secret**, car elle suffit pour publier dans le canal. Elle est chiffrée et jamais réaffichée.

## Webhooks sortants {#webhooks-sortants}

**Ajouter un webhook**, sous les canaux, demande un nom, une adresse, un format (**JSON**, **Slack**, **Mattermost** ou **Déclencheur GitLab**) et un secret facultatif. Changer l'adresse demande de retaper le secret.

- Le webhook devient un choix de plus dans **Vers**, dans la Configuration des notifications. Il reçoit le même texte que le mail, avec un lien vers la page de l'objet.
- Ces webhooks sont ceux des administrateurs. Chaque personne règle les siens dans [Mon compte](compte.md).
- Pour un **Déclencheur GitLab**, mettez le jeton et la branche dans l'adresse (`?token=…&ref=main`). Le pipeline reçoit des variables `WILCO_*`.
- L'adresse et le secret sont chiffrés et jamais réaffichés. Laissés vides, ils gardent leur valeur enregistrée.
- **Envoyer un essai** utilise ce qui est tapé dans le formulaire. **Ce qui part** montre le corps JSON envoyé.
- Un envoi est retenté après une erreur 5xx ou sans réponse, jamais après un refus 4xx. Le délai, les tentatives et la pause se règlent dans les [Paramètres](parametres.md). Chaque échec est noté au journal.

### Vérifier la signature {#verifier-la-signature}

Avec un secret, chaque envoi est signé. Le récepteur s'appuie sur ces en-têtes :

| En-tête | Contenu |
|---|---|
| `X-Wilco-Signature-V1` | `v1=<hex>` : HMAC-SHA256 de « horodatage.corps », calculé avec le secret. |
| `X-Wilco-Timestamp` | Heure de l'envoi, en secondes Unix (UTC). |
| `X-Wilco-Delivery` | Identifiant de l'envoi, le même à chaque nouvelle tentative. |
| `X-Wilco-Event` | L'événement. |

- Le récepteur colle `X-Wilco-Timestamp`, un point et le corps reçu tel quel. Il en calcule le HMAC-SHA256 et le compare à `X-Wilco-Signature-V1`.
- Il doit écarter une heure trop ancienne et un identifiant déjà reçu. Comme l'heure est signée, un envoi capté ne peut pas être rejoué plus tard.
- L'ancien en-tête `X-Wilco-Signature` (`sha256=`) ne signe pas l'heure. Il part encore mais disparaîtra : passez à `X-Wilco-Signature-V1`.

```sh
# Essai à la main : signer un corps et l'envoyer comme le fait {app}
body='{"event":"backup-failed","title":"Sauvegarde en échec : cob-db1"}'
ts=$(date +%s)
sig="v1=$(printf '%s.%s' "$ts" "$body" | openssl dgst -sha256 -hmac "$SECRET" | sed 's/^.* //')"
curl -s https://recepteur.example/hook -H "Content-Type: application/json" -H "X-Wilco-Timestamp: $ts" -H "X-Wilco-Signature-V1: $sig" -d "$body"
```

```python
import hmac, hashlib, time
def signature_valide(secret: str, corps: bytes, horodatage: str, entete: str, ecart_max: int = 300) -> bool:
    if abs(time.time() - int(horodatage)) > ecart_max:
        return False
    attendu = "v1=" + hmac.new(secret.encode(), horodatage.encode() + b"." + corps, hashlib.sha256).hexdigest()
    return hmac.compare_digest(attendu, entete)
```

## Régler Odoo {#regler-odoo}

Avec Odoo, une demande faite aux administrateurs devient un ticket du helpdesk. Il faut un compte technique et sa clé d'API.

| Champ | Rôle |
|---|---|
| URL d'Odoo | `https://example.odoo.com`, sans `/web`. |
| Base de données | Nom de la base. |
| Identifiant du compte technique | Login du compte qui crée les tickets (« Utilisateur » du Helpdesk). |
| Clé d'API | **Préférences › Sécurité du compte › Nouvelle clé d'API**. |
| Modèle des tickets | `helpdesk.ticket` par défaut. |
| Équipe du helpdesk | `team_id` (facultatif). |
| Champ e-mail du demandeur | `partner_email` par défaut. |

## Connecteurs de l'espace Clients {#connecteurs-de-lespace-clients}

Ces connecteurs servent à l'[espace Clients](clients.md) et à son [administration](clients-admin.md). L'API les appelle avec un **compte de service**. Le navigateur ne joint que Guacamole, avec le compte de la personne.

- **URL** : donnez l'adresse telle que l'API la joint, préfixe compris et sans `/api`.
- **Ne pas vérifier le certificat** : à réserver au réseau interne. Il vaut mieux ajouter la CA dans le conteneur.
- **Délai** : chaque appel a 10 secondes pour répondre.
- **Erreurs** : un connecteur non réglé répond `CONNECTOR_NOT_CONFIGURED` (409). Un connecteur injoignable ou qui refuse répond `CONNECTOR_UNAVAILABLE` (502). Un message ou un log ne contient jamais de secret.

### Régler Semaphore {#regler-semaphore}

| Champ | Rôle |
|---|---|
| URL de Semaphore | `https://semaphore.example.com`. |
| Projet par défaut | Numéro du projet des clients (facultatif). |
| Adresse pour le navigateur | Lien de la fiche client, si différente. |
| Jeton d'API | Jeton du compte de service. |

Il faut Semaphore 2.10 ou plus, et un compte de service **Manager du projet des clients**.

- {app} **lit** les projets, les templates, les environnements avec leurs variables extra, les tâches et leurs journaux. Il ne lit jamais les secrets.
- {app} **écrit** dans trois cas, toujours tracés :
  - il lance ou arrête une tâche, avec les variables de l'environnement du client ;
  - il crée ou met à jour l'environnement d'un client ([détail](clients-admin.md#environnement-semaphore-dun-client)) ;
  - il supprime l'environnement d'un déploiement abandonné ([détail](clients-admin.md#reprendre-un-deploiement-en-echec)).

### Régler Guacamole {#regler-guacamole}

| Champ | Rôle |
|---|---|
| URL de Guacamole | **Avec son chemin** (`https://outils.example.com/guacamole`). |
| Adresse pour le navigateur | Celle des liens « Ouvrir », si différente. |
| Compte de service, mot de passe | Compte de la base de Guacamole, sans double authentification. |
| Source de données | Vide : celle du compte (`mysql`, `postgresql`…). |

Le compte de service **lit** les connexions des clients. Il n'**écrit** que pour le **RDP du labo** ([détail](labo-admin.md#rdp-navigateur)) : une connexion par VM, que seul son propriétaire peut lire. Ces écritures sont tracées.

| Ce que fait l'application | Droit exigé du compte de service (Guacamole 1.5) |
|---|---|
| Créer une connexion dans le groupe du labo | « Créer de nouvelles connexions » et **modifier** le groupe (le plus simple : créer le groupe `Labo` avec ce compte). |
| Mettre à jour ou supprimer la connexion | Rien de plus. |
| Donner la lecture au propriétaire | « Administrer le système », ou le droit sur chaque compte. |

**Tester** ne vérifie que la lecture. Pour vérifier l'écriture, essayez le bouton **RDP** d'une VM du labo. Les liens **Ouvrir** et **RDP** ne portent aucun jeton.

### Régler Uptime Kuma {#regler-uptime-kuma}

| Champ | Rôle |
|---|---|
| URL d'Uptime Kuma | `https://status.example.com`, sans `/status/…`. |
| Pages de statut | Identifiants des pages lues (`clients`), 10 au plus. |
| Adresse pour le navigateur | Lien de la fiche client, si différente. |

{app} lit les **pages de statut publiées**, sans compte ni clé, et n'écrit rien. Une sonde absente de ces pages n'est pas vue : publiez une page avec un **groupe par client**.

### Régler Gatus {#regler-gatus}

Gatus surveille les sondes des clients. Il tourne où vous voulez, et {app} fonctionne sans lui. Renseignez l'adresse de son API : {app} y lit les états et la disponibilité sur 30 jours.

- **Laisser {app} écrire les sondes** : donnez l'hôte Docker, déjà connecté, et le chemin du fichier `wilco.yaml`. {app} y range un groupe par client et ne touche jamais au reste de votre configuration. Cette écriture ne demande pas d'armement et elle est auditée. Sans emplacement, le YAML s'affiche pour être copié.
- **Secrets** : aucun n'est écrit dans le fichier. Le webhook Teams, le webhook et les mots de passe SSH sont des variables d'environnement `${WILCO_...}`, à poser côté Gatus. Leur liste est donnée avec le YAML.
- **Gatus injoignable** : la Santé le signale, sans rien bloquer.

#### Les types de sonde {#sondes-gatus}

Vous pouvez surveiller du HTTP(S), TCP, UDP, SCTP, ICMP, DNS, SSH, STARTTLS, TLS, gRPC ou WebSocket, l'expiration d'un domaine ou d'un certificat, et des endpoints externes.

- Tapez l'adresse sans schéma (`hote:port`). {app} ajoute celui de Gatus (`tcp://`, `sctp://`, `grpc://`, `wss://`…) et refuse un schéma d'un autre type.
- **gRPC** utilise le contrôle de santé standard (`grpc.health.v1`, condition `[BODY].status == SERVING`). Cochez « Serveur chiffré » pour `grpcs://` et, au besoin, « Ne pas vérifier le certificat ».
- L'**expiration d'un domaine** se contrôle toutes les 5 minutes au moins : c'est une limite de Gatus.

#### Migrer et mettre en pause {#migrer-et-mettre-en-pause}

- **Migrer Uptime Kuma vers Gatus**, sur la tuile Uptime Kuma, recopie ses sondes dans Gatus, rangées par client. Le client vient de l'étiquette « client » ou du groupe, et vous pouvez le modifier. Uptime Kuma n'est pas modifié, et les sondes sans équivalent y restent.
- **Mettre en pause une sonde** arrête ses vérifications et ses alertes, par exemple avant d'arrêter, de migrer ou de restaurer une VM de client. Cliquez l'icône pause de la liste, ou **Pause** dans le bloc Sondes d'une fiche de VM pour toutes ses sondes. **Reprendre** les relance.

### Régler Terrakube {#regler-terrakube}

Terrakube garde l'état OpenTofu des clients. {app} le lit, et n'y écrit que le réseau d'un client lancé par [Composer un environnement](clients-admin.md#composer-un-environnement).

1. Tapez l'**Adresse de l'API de Terrakube** (ex. `https://api-terrakube.example.com`) et le **Jeton** (Terrakube › Paramètres › Jetons).
2. Cliquez **Tester** : le nombre d'espaces de travail visibles avec ce jeton s'affiche.

{app} ne lit que les VLAN, les pools et les machines de chaque état, jamais un secret. Le jeton ne part que vers cette adresse. Le résultat se lit dans [Clients détectés](clients-admin.md#clients-detectes), et le paramètre `clients.terrakube.cache` règle la relecture.

## Clé SSH de maintenance {#cle-ssh-de-maintenance}

L'API Proxmox ne sait ni mettre à jour un nœud, ni le passer en maintenance HA. Avec cette clé, l'[assistant de maintenance](outils.md#maintenance-dun-noeud) le fait. Sans elle, il vous guide pour le faire à la main. La clé lit aussi les ports en écoute des VM.

Tout se règle dans la section **Nœuds Proxmox** :

1. Cliquez **Créer la clé**. Une seule clé sert à toute l'application.
2. Cliquez **Copier la commande**, puis collez-la **en root sur chaque nœud et chaque PBS**. Elle installe le script `/usr/local/sbin/wilco-maint` et ajoute la clé, **limitée à ce script**.
3. Cliquez **Vérifier**. {app} lit l'état de la clé et du script sur tous les nœuds en ligne et les PBS, sans rien modifier. Chaque machine a sa ligne : *clé en place*, *clé absente*, *injoignable* ou *script ancien : mettre à jour*.
4. Cochez des nœuds ou des PBS, puis cliquez **Essayer**. L'**empreinte de la clé d'hôte** est retenue, puis exigée à chaque connexion. Si un nœud a été réinstallé, cliquez **Oublier**, puis **Essayer**.
5. Comparez l'empreinte affichée avec celle que la machine donne (`ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`), puis cochez **Comparée sur …**. Cela se fait une seule fois par machine. D'ici là, {app} la lit mais n'y change rien. Une clé d'API ne peut pas cocher.

Chaque commande qui modifie quelque chose passe par le **verrou production** et est auditée.

### Ce que le script sait faire {#ordres-du-script}

**Voir la commande** montre le script entier. Si un nœud n'a pas la version demandée, l'action répond « clé SSH pas prête ».

| Usage | Ce qui le limite |
|---|---|
| Lire l'état d'un nœud, le mettre à jour, le passer en maintenance HA | |
| Retirer le verrou laissé sur une VM par une sauvegarde ou une migration plantée | Refusé tant que le nœud n'a pas été essayé. |
| [Ajouter un nœud](datacenters.md#ajouter-un-noeud) | Un retour arrière n'enlève que ce que le script a posé. |
| [Retirer un nœud](outils.md#retirer-un-noeud) du cluster | Le script agit depuis un autre nœud. |
| [Mettre à jour les paquets](fiche-vm.md#mettre-a-jour-les-paquets) d'une VM ou d'un conteneur, avec apt, dnf ou Windows Update | La mise à jour continue dans la VM, sans attendre. |
| Installer l'agent QEMU dans les VM neuves | Le stockage choisi dans les Paramètres doit accepter le contenu « snippets » (Proxmox › Datacenter › Stockage › local › Contenu). |
| Réparer Corosync, le QDevice, un pool ZFS ou la place disque depuis la [Santé](sante.md) | Seuls les snapshots `__replicate_` peuvent être supprimés. |
| Créer ou supprimer un OSD, dépanner [Ceph](ceph.md#osd), y [faire de la place](ceph.md#faire-de-la-place) | Un dossier est mis de côté, jamais supprimé. L'ancien `ceph.conf` est gardé dans `/var/lib/ceph/wilco-ceph.conf.<date>`. Un MDS ne bascule pas sans MDS de secours. |
| Installer les paquets [Ceph](ceph.md) seuls, lire l'attente des disques | Il faut une clé essayée sur le nœud. Aucun service n'est redémarré. |
| Purger les anciens noyaux | Le noyau en cours, le plus récent et celui épinglé restent. Une simulation vérifie d'abord que rien d'autre ne part. |
| Renommer une ISO, ou la copier vers un autre stockage | La copie est comparée (sha256), et l'original n'est jamais supprimé par le script. |
| Créer le dossier d'un stockage « Répertoire » | Sous /mnt, /media, /srv, /data, /backup ou /var/lib/vz seulement. Il n'est jamais supprimé. |
| Changer les fonctions d'un conteneur LXC | Liste blanche. Un montage NFS ou CIFS demande un conteneur privilégié. |
| Relancer les services d'un PBS | |
| Donner les codes de secours de root@pam | Ils ne sont rendus qu'une seule fois. |
| Ouvrir le [shell root d'un nœud](securite.md) | L'ordre est signé et l'armement revérifié. La commande d'installation est à recoller une fois par cluster. |

### Garder le script à jour {#script-a-jour}

- Le script a son propre numéro de version, distinct de celui de {app}. **Mettre à jour le script** installe celui que {app} contient, et {app} le fait d'office avant une commande qui modifie. Un script plus récent n'est jamais ramené en arrière.
- Les outils qui manquent au nœud (iostat, traceroute) s'installent ensuite en arrière-plan.
- Le tout premier script ne sait pas se mettre à jour : recollez la commande d'installation.
- La fiche d'un nœud, la Santé et le menu **Administration ▾** d'un datacenter ouvrent aussi la [fenêtre du script](datacenters.md#script-de-la-cle-ssh), pour plusieurs nœuds à la fois.

### Mise à jour automatique au démarrage {#mise-a-jour-au-demarrage}

Mettez `WILCO_SCRIPTS_AUTO=true` dans le `.env` du docker compose (`false` par défaut). Peu après chaque démarrage, {app} met alors à jour les scripts plus anciens que lui, un serveur à la fois. L'attente se règle par *Scripts des serveurs : attente au démarrage* (60 s).

- **Aucun armement n'est demandé** : la variable vaut accord de l'administrateur pour ce seul geste. Il est audité sous le compte *{app} (démarrage)*.
- Un serveur est ignoré dans ces cas :
  - il est hors ligne ou en maintenance ;
  - un job est en cours sur son datacenter ou son PBS ;
  - sa clé n'a jamais été acceptée, ou son script est à recoller.
- Le bilan arrive dans la cloche des admins et nomme les serveurs en échec. Le journal de l'API le note aussi, sur une ligne `SCRIPTS-AUTO:`.
- Un datacenter servi par un connecteur dans sa propre VM refuse ce geste.

![Le bilan dans la cloche des admins](images/integrations-6.png)

## Identités {#identites}

La carte **Identités** règle comment l'équipe et les clients se connectent. Le lien « Entra ID et fournisseurs de connexion » de [Paramètres › Sécurité › Connexion](parametres.md) y mène aussi. Les secrets sont chiffrés et jamais réaffichés.

### Connecter Entra ID {#connecter-entra-id}

1. Vérifiez que {app} a une adresse en HTTPS ([Paramètres › Sécurité › Adresse de l'application](parametres.md#adresse-application)). Sinon, la fenêtre propose **Régler l'adresse**.
2. Cliquez **Connexion à Entra ID**, puis tapez le code affiché chez Microsoft, avec un compte administrateur du locataire. {app} ne voit jamais le mot de passe.
3. Laissez {app} créer l'application, ses permissions et son secret. Les sept étapes se cochent une à une, jusqu'au **Test de connexion**.

- La page de connexion propose ensuite « Se connecter avec votre compte Entra ID ».
- En cas d'erreur, **Reprendre** repart de l'étape en erreur et garde l'application déjà créée. **Autre compte** sert si le compte n'a pas les droits.
- La pastille dit **Connecté**, **À reprendre** ou **Pas connecté**. Une fois connecté, le bouton devient **Relancer**.
- Une adresse de retour inscrite chez Microsoft et inconnue de {app} est signalée en orange. {app} ne la retire jamais seul : retirez-la chez Microsoft si elle ne sert plus.

### Plusieurs installations sur un même locataire {#plusieurs-installations}

- L'**Étiquette de l'installation** donne à chaque installation sa propre application Azure. Elle est facultative et compte 20 caractères au plus : lettres, chiffres et tirets.
- Sans étiquette, l'application est celle marquée `WilcoTeamSignIn`. Avec l'étiquette `lab`, c'est `WilcoTeamSignIn-lab`. Son nom dans Azure ne change pas.
- Pour changer d'étiquette, modifiez-la puis cliquez **Relancer**. {app} cherche ou crée la nouvelle application, et ne touche pas à l'ancienne. Un administrateur du locataire donne alors son consentement une fois, à l'étape **Permissions accordées**.

Si l'application sert déjà à une autre adresse de {app}, rien n'est écrit chez Microsoft et la fenêtre vous demande quoi faire :

- **Créer une application à part pour cette installation** est le choix recommandé. Une étiquette est proposée d'après l'adresse.
- **Partager : ajouter mon adresse** garde la même application pour les deux installations.
- **Remplacer : retirer l'adresse de l'autre installation** coupe l'autre installation : elle ne peut plus se connecter par Entra ID. La fenêtre demande de ressaisir son adresse, et le geste est audité.

La [Santé](sante.md) signale aussi une application partagée, avec **Régler**.

### Appli Teams {#appli-teams}

Pour que {app} envoie des notifications personnelles dans Teams ([Mon compte](compte.md)), installez sa petite appli, une fois par locataire :

1. Cliquez **Télécharger l'appli Teams**, à côté de **Relancer**. Le bouton apparaît quand Entra ID est connecté, et l'adresse publique en https doit être réglée.
2. Chargez le zip dans **Teams admin center › Applications › Gérer les applications › Charger une appli personnalisée**.
3. Installez-la pour les personnes concernées, par une **stratégie d'installation** (Applications › Stratégies de configuration) ou une par une.

- Si Entra ID a été connecté sans la permission `TeamsActivity.Send`, cliquez **Relancer** une fois : elle est demandée et accordée.
- Si l'appli manque à une personne, **Tester** le dit.

### Autres fournisseurs et annuaire {#autres-fournisseurs}

- **Saisir à la main** règle le même fournisseur champ par champ.
- **Fournisseurs** (Bêta) accepte Entra ID, Google, Keycloak, Authentik ou un autre, par **Ajouter un fournisseur**.
- Ajoutez l'adresse de retour `/signin/callback` chez le fournisseur. Un fournisseur réglé avec l'ancienne adresse `/connexion/retour` fonctionne toujours. Ajoutez la nouvelle chez lui, puis cliquez **Passer à l'adresse anglaise** : le test est refait.
- **Annuaire** règle et teste Active Directory (LDAP).

### Annuaire des clients {#annuaire-des-clients}

Le portail client a son propre annuaire Microsoft Entra External ID, séparé de celui de l'équipe. Tant qu'il n'existe pas, le portail n'ouvre pas de vraie connexion.

- **Connexion à Entra ID** crée l'annuaire et le règle pour le portail. **Reprendre la création** continue une création interrompue.
- La carte montre l'annuaire, l'autorité, l'identifiant de l'application et l'expiration du secret. **Renouveler le secret** en crée un nouveau.
- L'état du portail est **Connexion réelle active** ou **Connexion réelle en attente**. {app} réessaie toutes les 2 secondes, et **Relire l'état** relit tout de suite.
- Les adresses enregistrées chez Microsoft sont `/signin-oidc` et `/signout-callback-oidc` du portail.
- Les réglages sont dans [Paramètres › Sécurité › Portail client](parametres.md) (`securite.portail.annuaire.*`). L'un d'eux règle l'alerte avant la fin du secret ([Santé](sante.md)).

Chaque client a un compte local dans cet annuaire, membre du groupe `client-<nom>` que {app} tient à jour. Seul ce groupe ouvre ce client dans le portail. Ces comptes se gèrent depuis la [fiche du client](clients.md#compte-du-portail).

{app} agit avec votre propre connexion Microsoft, gardée en mémoire seulement. Votre compte doit pouvoir gérer les groupes et les utilisateurs de l'annuaire : rôles Administrateur de groupes et Administrateur d'utilisateurs, ou compte qui l'a créé.

## Reverse proxy {#reverse-proxy}

Dans la section **Reverse proxy**, **Ajouter un proxy** connecte Traefik par l'URL de son API, ou HAProxy par SSH. HAProxy utilise la clé ci-dessus, sur un compte en lecture seule. **Enregistrer** lit le proxy aussitôt, et ses sites s'affichent sur la page [Reverse proxy](reverse-proxy.md).

## Tester {#tester}

**Tester** utilise ce qui est tapé dans le formulaire, ou les réglages enregistrés. Un secret vide reprend celui enregistré.

- **Messagerie** : un mail de test part, à vous par défaut.
- **Teams** : une carte de test est publiée.
- **Odoo** : la connexion, le modèle et les champs sont vérifiés, **sans rien créer**.
- **Semaphore** : les projets, les templates et les environnements sont lus, et **rien n'est lancé**.
- **Guacamole** : les connexions et les groupes sont lus, et **rien n'est écrit**.
- **Uptime Kuma** : chaque page et ses sondes sont lues.
- **Webhook** : un message d'essai part, signé s'il a un secret.

Seul un test des réglages enregistrés compte comme **dernier test**. Changer un réglage l'efface, sauf les destinataires de la messagerie et le nom de l'expéditeur. Les réglages et les tests sont tracés, jamais le secret.

## Journal des notifications {#journal-des-notifications}

Le journal garde chaque tentative, avec sa date, son canal, son destinataire, son sujet, son statut, sa référence et son auteur. Vous pouvez le filtrer et ouvrir le détail d'une ligne. Par l'API : `GET /api/notifications` et `GET /api/notifications/summary`.

| Statut | Signification |
|---|---|
| **Envoyé** | Accepté par le serveur. |
| **Échec** | Refus ou pas de réponse ; l'erreur est gardée. |
| **Canal inactif** | Non configuré ou désactivé : rien tenté. |

## Onglet Connecteurs {#onglet-connecteurs}

Cet onglet, en **lecture seule**, permet de vérifier d'un coup d'œil ce que {app} voit dans vos outils. Il montre les templates, les environnements, leurs variables et les dernières tâches de Semaphore, les connexions et les sessions de Guacamole, et les sondes d'Uptime Kuma.

## Sécurité {#securite}

Cette section s'adresse à qui doit valider l'installation : où sont les secrets, ce que valent les accès, et ce que {app} peut joindre.

- **Secrets** : ils sont chiffrés (AES-256-GCM, `ENCRYPTION_MASTER_KEY`) et ne sortent jamais de l'API, ni dans un log. Si cette clé change, la page demande de les ressaisir.
- **RDP du labo** : le mot de passe d'une VM est gardé dans **sa connexion Guacamole**. Il n'apparaît jamais dans une réponse, un log ou l'audit.
- **Clé SSH** : elle ne lance que `wilco-maint`, mais ce script sait se remplacer. Elle vaut donc un accès root : gardez-la pour l'application seule.
- **Adresses sortantes** : chaque connexion vers un webhook, un service, un datacenter ou un PBS est revérifiée.
  - La boucle locale, un lien local et les métadonnées du nuage sont refusés (« Adresse refusée »), sans rien envoyer.
  - Le réseau privé reste permis, par exemple un datacenter en 10.x ou un conteneur voisin.
  - Un fournisseur OpenID doit être en https, sauf dans la démo.
  - L'option de démarrage `Wilco__Sortant__BouclageAutorise=true` de l'API permet la boucle locale ([Installation](installation.md)), mais jamais pour un webhook personnel.
- **Pare-feu** : le conteneur `api` doit joindre le serveur SMTP (25, 587, 465), Teams, Odoo, Semaphore, Guacamole et Uptime Kuma en HTTPS, et le port 22 des nœuds.

## Démo {#demo}

Dans la démo, rien ne part vers de vrais services. Voici ce qui les remplace et où lire ce qui a été envoyé.

- Les canaux visent de **faux services** (`fake-services`, `http://localhost:8090` : `/mail/messages`, `/teams/messages`, `/odoo/tickets`, `/webhook/messages`).
- Les connecteurs visent de faux Semaphore, Guacamole et Uptime Kuma, qui connaissent les clients du faux cluster « Metz ». Déployer ou détruire un client y crée ou supprime vraiment son pool et ses VM.
- La clé SSH est simulée (`Wilco__SimulatedNodeShell`).
