# Installation

{app} s'installe avec un seul fichier, `docker-compose.yml`, et une seule commande, sans rien à régler avant. Trois étapes suffisent pour démarrer ; les autres sections se lisent au besoin, du passage en production jusqu'aux mises à jour.

## En résumé {#en-resume}

- **[Installer](#installer)** : lancer le kit et ouvrir l'assistant.
- **[Démo](#demo)** : essayer {app} avec de fausses données, sans Proxmox.
- **[Production](#surcharges-facultatives)** : régler les ports, la mémoire, la connexion et le [certificat HTTPS](#https).
- **[Portail](#portail)** : ouvrir à vos clients une page où ils voient leurs serveurs.
- **[Connecteur distant](#connecteur-distant)** : servir une prod isolée, sans port entrant.
- **[Sauvegarde](#donnees-et-sauvegarde)** : savoir quoi garder pour tout retrouver.
- **[Mise à jour](#mise-a-jour-de-lapplication)** : passer à une nouvelle version.

## Installer en trois étapes {#installer}

Il vous faut un serveur avec Docker ([prérequis](#prerequis)). À la fin de ces étapes, l'interface est ouverte et l'assistant vous guide pour la suite.

1. Téléchargez `docker-compose.yml` depuis la page de la version sur GitHub : ce fichier suffit, les images se téléchargent au premier démarrage. Pour construire les images vous-même, prenez plutôt les sources et lancez `deploy/build-images.sh <version>` : les images restent sur cet hôte.
2. Lancez le kit : `docker compose up -d`. Il n'y a ni fichier `.env` ni secret à préparer : le service `cles` crée les clés dans le volume `cles`.
3. Ouvrez `https://<hôte>:8443` et lisez le code d'installation dans `docker compose logs api`, puis suivez [l'assistant](premiers-pas.md#assistant-de-premiere-installation).

Filtrez au pare-feu les ports 7424 (tunnel des connecteurs) et 8444 (écrans du portail). Ils sont publiés, mais rien n'y écoute tant qu'un réglage ne les ouvre.

## Ce que contient le kit

Le kit lance cinq conteneurs. Voici le rôle de chacun, ce qu'il expose sur le réseau et ce que le serveur doit pouvoir joindre.

| Conteneur | Rôle | Exposé |
|---|---|---|
| `web` | Interface Blazor Server (pages, console VNC) | Oui, HTTPS sur 8443 et HTTP sur 8080 (redirection) |
| `api` | Cœur : API REST + SignalR, audit, notifications. Le connecteur local, proxy devant Proxmox, est livré dans la même image | Non (7424 publié, fermé tant que le tunnel n'est pas ouvert) |
| `postgres` | PostgreSQL 18, sur un réseau interne avec la seule API | Non |
| `portail` | Portail client, dans son réseau durci : le cœur lui pousse la vue des clients | 8444 publié, écrans éteints par défaut ([Portail](#portail)) |
| `cles` | Crée une fois les clés qui manquent (mot de passe de la base, clé maître, clé de signature), puis s'arrête | Non |

```
navigateur ──► web ──HTTP / SignalR / WebSocket──► api ──HTTPS + jeton──► Proxmox VE / PBS
                                                    └──► SMTP, Teams, Odoo, Semaphore, Guacamole, Uptime Kuma, SSH des nœuds
```

Le navigateur ne parle jamais à Proxmox ni à l'API.

### Prérequis {#prerequis}

- Il faut un hôte Linux x86-64 avec Docker Engine 26 ou plus, Compose et 2 Go de disque pour les images.
- Le conteneur `api` doit joindre le port 8006 de chaque cluster, le port 8007 de chaque PBS et les [Intégrations](integrations.md).
- Il doit aussi joindre le port 22 des nœuds pour la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance).

## Essayer la démo, sans Proxmox ni Entra ID {#demo}

La démo montre toutes les pages avec de fausses données, sur votre poste ou un serveur de test. Elle ne touche à aucun système réel.

1. Téléchargez `docker-compose.yml` et `demo.env` depuis la page de la version, dans le même dossier.
2. `docker compose --env-file demo.env up -d`
3. Ouvrez `http://localhost:8088`.

Depuis les sources : `deploy/build-images.sh <version> demo`, puis `docker compose -p wilco-demo --env-file .env.demo --profile demo up -d`, et `http://localhost:8080`.

- **N'exposez jamais la démo** : son authentification `Dev` fait de tout visiteur un administrateur. Le script écrit ses réglages dans `.env.demo`, où les ports ne répondent que sur cette machine.
- **Elle ne touche jamais à une vraie installation** : elle a son nom de projet (`wilco-demo`), donc ses volumes, et n'écrit jamais dans le `.env`.
- Elle contient de faux serveurs : « Paris DC1 » (production), « Lyon Lab » (test), « Metz » (les clients) et « PBS Paris ».
- « Voir comme » montre l'application avec les yeux de personnes fictives, dont **Hélène Garnier**, de la Direction ([pilotage](pilotage.md)).
- `fake-services` joue la messagerie, Teams, Odoo, Semaphore, Guacamole et Uptime Kuma (`http://localhost:8090`).
- Les réglages de démo ne s'écrivent qu'au premier démarrage, dans une base vide. Pour repartir de zéro, lancez `docker compose -p wilco-demo --env-file .env.demo --profile demo down -v` : les volumes sont effacés.
- Pour plusieurs piles sur un hôte, donnez à chacune un nom de projet (`-p wilco-demo`) et, au besoin, ses ports : `WILCO_PORT`, `WILCO_HTTP_PORT`, `WILCO_TUNNEL_PORT`, `WILCO_PORTAIL_PORT`.

### Démo avec page de connexion

`docker compose -p wilco-demo --env-file .env.demo --profile demo --profile demo-connexion up -d` ajoute un faux Active Directory (`fake-ldap`, LDAPS) et un faux fournisseur OpenID (« SSO Example », `http://localhost:8095`).

| Compte | Par | Résultat |
|---|---|---|
| `admin` / `demo` | Compte local (administrateur de la configuration) | Tout, dont Paramètres › Sécurité |
| `bruno.petit` / `demo` | Compte local (personnes de la démo) | Admin infra |
| Hugo Blanc (`hugo.blanc`) | SSO Example ou annuaire | Admin infra (groupe DevOps) |
| Léa Roux (`lroux`) | SSO Example ou annuaire | Lecture infra (groupe Opérateurs Proxmox) |
| Inès Moreau (`ines.moreau`) | SSO Example ou annuaire | En attente de droits (groupe Support, à relier) |
| Nina Faure (`nina.faure`) | SSO Example ou annuaire | Bloquée (groupe Prestataires) |

Avec SSO Example, choisissez la personne, sans mot de passe. Avec l'annuaire, tapez l'identifiant et le mot de passe `demo`.

## Production

Pour une vraie installation, suivez les étapes [ci-dessus](#installer). Vous trouverez ici ce qui se règle autour : ports, mémoire, versions, connexion et certificat HTTPS.

Le reste (adresse publique, HTTPS, connexion, délais, seuils) se règle dans l'assistant de première installation, puis dans **Administration › Paramètres**, le plus souvent sans redémarrer.

Pour plusieurs piles sur un même hôte (production, Labo), donnez un nom de projet à chacune : `docker compose -p wilco-test up -d`. Les volumes portent ce nom (`wilco_postgres-data`), donc chaque pile a les siens.

### Surcharges facultatives

Aucune variable n'est obligatoire. Pour changer une valeur, posez-la dans l'environnement ou dans un fichier `.env` à côté du compose. N'y mettez jamais de secret.

| Variable | Rôle | Défaut |
|---|---|---|
| `WILCO_PORT` | Port HTTPS publié | 8443 |
| `WILCO_HTTP_PORT` | Port HTTP publié (redirection, ou HTTP seul derrière un proxy TLS) | 8080 |
| `WILCO_TUNNEL_PORT` | Port publié du tunnel des connecteurs distants | 7424 |
| `WILCO_PORTAIL_PORT` | Port publié des écrans du portail | 8444 |
| `WILCO_BIND` | Adresse devant ces quatre ports, avec ses deux-points (`127.0.0.1:` pour cette machine seulement) | toutes les adresses |
| `WILCO_VERSION` | Version des images | celle du fichier livré |
| `WILCO_REGISTRY` | Préfixe des images, pour un registre (vide : images locales) | vide |
| `WILCO_EDITION` | `-demo` pour les images de démo | vide |
| `WILCO_LANGUAGE` | Langue d'une nouvelle installation : `en` ou `fr`. Une installation existante garde la sienne (Paramètres), sauf sa page de connexion, qui suit cette variable dans un nouveau navigateur | `en` |
| `WILCO_CONNECTEUR_IMAGE` | Image complète du connecteur d'un site distant | celle de la version |
| `WILCO_API_IMAGE`, `WILCO_WEB_IMAGE`, `WILCO_PORTAIL_IMAGE` | Image épinglée par son identifiant local (`sha256:…`), écrite par `build-images.sh` | celle de la version |
| `WILCO_API_MEMOIRE`, `WILCO_API_PROCESSUS` | Mémoire et processus au plus de l'API | 2g, 1024 |
| `WILCO_WEB_MEMOIRE`, `WILCO_WEB_PROCESSUS` | Idem pour l'interface | 1g, 512 |
| `WILCO_PORTAIL_MEMOIRE`, `WILCO_PORTAIL_PROCESSUS` | Idem pour le portail | 512m, 256 |
| `WILCO_POSTGRES_MEMOIRE` | Mémoire au plus de la base PostgreSQL | 1g |
| `WILCO_JOURNAUX_TAILLE`, `WILCO_JOURNAUX_FICHIERS` | Journal de chaque conteneur : taille d'un fichier et nombre de fichiers gardés, le plus ancien part en premier | 10m, 5 |
| `WILCO_SCRIPTS_AUTO` | `true` : au démarrage, les scripts des nœuds et des PBS plus anciens que {app} sont mis à jour ([Clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance)) | `false` |

- **Mémoire de l'API** : le tas .NET est plafonné à 75 % de `WILCO_API_MEMOIRE`, le reste sert au code natif (SSH, TLS). Sous charge, montez `WILCO_API_MEMOIRE` (3g) plutôt que de baisser ce plafond. Une pause de plus de 500 ms s'écrit au journal (« Pause de l'API », réglages `observabilite.pauses.*`).

### Images épinglées {#images-epinglees}

- `deploy/build-images.sh <version>` écrit l'identifiant local de chaque image (`sha256:…`) dans le `.env`, créé s'il manque, et dans `image-digests-<version>.env`. La démo a ses propres fichiers (`.env.demo`, `image-digests-<version>-demo.env`). Cet identifiant l'emporte sur `WILCO_VERSION`.
- Pour revenir à une version, reprenez dans le `.env` les lignes de son relevé `image-digests-<version>.env`. L'image doit encore être sur l'hôte.

### Services sur la boucle locale {#boucle-locale}

- {app} refuse par défaut de joindre une adresse de boucle locale : datacenters, PBS, Loki, Prometheus, Grafana, OpenID, cartes et webhooks. Dans un conteneur, 127.0.0.1 est le conteneur lui-même : utilisez le nom ou l'adresse privée de vos services.
- Pour une pile de test, ou une API lancée hors Docker, donnez à l'API la variable `Wilco__Sortant__BouclageAutorise=true`. Elle n'est ni dans le docker compose ni dans Paramètres. Un avertissement s'écrit au démarrage et l'État de {app} l'affiche.
- Les adresses de lien local et de métadonnées restent toujours refusées.

### Connexion et sessions {#connexion-et-sessions}

- **Sans HTTPS, le mot de passe circule en clair** : restez sur un réseau d'administration, ou placez un reverse proxy TLS devant.
- On se connecte avec un compte local, Microsoft Entra ID ou un annuaire. Cela se règle dans [Droits](droits.md) et dans Paramètres › Sécurité.
- Une session dure 8 h et se prolonge à l'usage, jamais au-delà de 7 jours (*Durée maximale d'une session*, [Paramètres](parametres.md)). Après 5 échecs, la connexion est bloquée 5 minutes.
- Changer son mot de passe ferme ses autres sessions dans les 5 minutes et révoque ses clés API/MCP.
- **Se déconnecter**, dans le menu de votre nom, ferme aussi vos consoles et vos terminaux ouverts.

### Fichier de préréglages (marque blanche) {#prereglages}

Un fichier JSON donne les valeurs propres à une organisation : nom affiché, thème par défaut, plages d'IP, préfixes ou nom du profil Opérateur. Envoyez-le à l'étape **Marque** de [l'assistant de première installation](premiers-pas.md#assistant-de-premiere-installation), qui propose ensuite ses valeurs.

- Il est lu une seule fois et ne remplit que les réglages encore sans valeur. Une clé inconnue ou une valeur refusée est écartée.
- **`reglages`** contient des lignes `"clé du catalogue": "valeur"`. Chaque valeur passe le contrôle de la page [Paramètres](parametres.md).
- **`roles`**, facultatif, renomme un rôle intégré non verrouillé : « Développeur » devient par exemple « Développeur <marque> ». Sans lui, le rôle s'appelle **Développeur** ([Droits](droits.md#roles-integres)).

### HTTPS {#https}

L'interface est servie en HTTPS sur `WILCO_PORT` (8443), et `WILCO_HTTP_PORT` (8080) ne fait que rediriger vers elle. Ouvrez 8443 au pare-feu et gardez 8080 pour la redirection. Le réglage *HTTPS* a trois modes :

| Mode | Certificat |
|---|---|
| `auto` (défaut) | Auto-signé, créé au premier démarrage (volume `web-tls`), valable 825 jours, recréé 30 jours avant la fin ou si les noms changent. |
| `file` | Le vôtre : `.pfx`, ou `.pem` avec sa clé, et son mot de passe s'il est protégé. |
| `off` | Aucun : HTTP seul sur 8080, pour un reverse proxy TLS devant. |

- **Noms du certificat** : donnez les noms DNS et les adresses IP du serveur, séparés par des virgules. L'hôte de l'adresse publique et `localhost` s'y ajoutent.
- **Certificat auto-signé** : avant d'accepter l'avertissement du navigateur, comparez l'empreinte qu'il montre (cadenas › certificat) à celle de `docker compose logs web | grep "empreinte SHA-256"`.
- **Votre certificat** : envoyez-le dans l'assistant. Il est relu dès que le fichier change, sans redémarrer.
- **Votre certificat, à la main** : montez le dossier en lecture seule (`./certs:/certs:ro`) dans un `docker-compose.override.yml`, puis choisissez le mode `file` avec `/certs/wilco.pfx`. Le fichier doit être lisible par l'utilisateur `app` (uid 1654).
- **HSTS** n'est actif qu'en mode `file`, et derrière un proxy en mode `off`.
- **API et MCP** : utilisez toujours l'adresse `https://` (8443). En HTTP, une requête vers `/api` ou `/mcp`, ou qui porte un jeton, reçoit un refus 400. Elle n'est jamais redirigée, pour que le jeton ne passe pas en clair.
- **Entra ID** : l'URI de redirection de l'application est `https://<hôte>:8443/signin-oidc`, et l'adresse publique commence par `https://`.
- **Erreur 403 sur la console ou l'interface en direct** : un proxy inverse devant {app} ne transmet pas l'adresse du navigateur. Ajoutez cette adresse aux noms du certificat (Paramètres › Sécurité), ou à la liste `WILCO_WS_ORIGINES` (virgules, vide par défaut). L'adresse publique est toujours acceptée.

### Reverse proxy TLS

- Choisissez le mode `off`. Les en-têtes `X-Forwarded-*` sont pris en compte.
- **Laissez passer les WebSockets** : en-têtes `Upgrade` et `Connection`, avec un délai d'inactivité de quelques minutes.
- La console (noVNC) demande HTTPS et prévient s'il manque.

## Portail {#portail}

Le portail est la page où vos clients voient leurs serveurs. Cette section explique comment ouvrir ses écrans, connecter les clients et choisir ce qu'ils peuvent faire.

Le portail démarre avec le kit, une fois le cœur sain. Il n'a ni base ni accès au cœur : c'est le cœur qui ouvre le lien `/sync` (mTLS, sens unique) et lui pousse la vue des clients. Chaque côté n'accepte que l'empreinte de l'autre. La page [État de {app}](etat-wilco.md) montre le lien, son délai et la fin des certificats.

### Ouvrir les écrans {#portail-ecrans}

- Les écrans sont publiés sur `WILCO_PORTAIL_PORT` (8444), mais restent éteints tant qu'ils n'ont pas de certificat lisible. Le lien avec le cœur marche quand même.
- Pour la bêta, ce certificat se pose à la main, avec deux variables dans un `docker-compose.override.yml`. Suivez la procédure `deploy/portail-ecrans.md`.
- **Derrière un reverse proxy**, donnez ses adresses ou ses réseaux, séparés par des virgules, à la variable `WILCO_PORTAIL_PROXYS` (`Portail__ProxysDeConfiance` dans le conteneur). Sinon, la limite de 10 connexions par minute et par adresse est commune à tous.
- Le seuil d'alerte, l'âge des données dites anciennes et le lien de support de la marque se règlent dans le cœur ([Paramètres](parametres.md) › Sécurité › *Écrans du portail*). Ils valent dès la poussée suivante, sans redémarrer.

### Connexion des clients {#portail-connexion}

- Les clients s'identifient chez Microsoft, dès que l'annuaire des clients est réglé ([Intégrations › Identités](integrations.md#identites)). Sans annuaire, seul le fournisseur de démonstration ouvre le portail, s'il est autorisé.
- Enregistrez chez Microsoft les deux adresses du portail, `/signin-oidc` et `/signout-callback-oidc`, et remplissez le réglage *Annuaire des clients : adresse du portail*.
- Reliez les personnes à leurs clients dans [Droits › Groupes reliés](droits.md). Sans client relié, la personne voit la page « sans accès ». Avec un seul, il s'ouvre. Avec plusieurs, elle choisit.

### Gestes des clients {#portail-gestes}

- Chaque geste part avec le compte Proxmox du client, `wilco-client-<code>@wilco`, limité à son pool. Il faut les [identités Proxmox](architecture.md#identites-proxmox) actives sur le datacenter des clients, et rejouer « Voir la préparation » (rôle `wilco-portail`). Sinon, les gestes sont refusés et la Santé le dit.
- **Restaurer** n'est pas permis par défaut : cochez-le dans Paramètres › Sécurité › *Gestes permis aux clients*.
- **Limite actuelle** : Proxmox demande aussi `Datastore.AllocateSpace` sur les stockages de la sauvegarde et du serveur. Le compte du client n'a pas ce droit, donc une restauration par le portail est refusée tant que ce droit n'est pas décidé.
- Le client ne voit que les sauvegardes faites depuis la création du serveur, dans la limite de *Sauvegardes montrées aux clients*. Sur un stockage que plusieurs datacenters utilisent, une sauvegarde dont l'origine n'est pas prouvée reste cachée. Une seule restauration tourne à la fois par serveur.
- **À côté** (conseillé) crée une copie « <serveur>-restauration » dans le pool du client.
- **Sur place** arrête le serveur puis le remplace, **sans retour**. Le client recopie le nom pour confirmer, et le geste **Arrêter** doit être permis. {app} attend l'arrêt 120 s (*Attente de l'arrêt avant une restauration sur place*).

### Certificats et hôte du portail {#portail-certificats}

- Au premier démarrage, le cœur émet les certificats du lien avec son AC interne : le sien (volume `coeur-pki`, jamais monté dans le portail) et celui du portail (volume `portail-pki`, en lecture seule chez lui).
- Ils durent 365 jours ([Paramètres](parametres.md) › Sécurité › *Certificats du lien du portail*). Ils sont réémis seuls quand il en reste moins d'un tiers, sans redémarrer le portail.
- Pour un portail sur une autre machine, remplissez Paramètres › Sécurité › *Portail sur un autre hôte* : l'adresse `wss://…:7424/sync` et l'empreinte SHA-256 de son certificat. Le changement vaut au prochain démarrage de l'API. Vides, ces réglages gardent le portail de l'installation.

## Une prod hors de la stack {#connecteur-distant}

Le connecteur local, livré avec la stack, sert les datacenters que la stack peut joindre. Une prod à part a son propre connecteur, dans sa VM ou son conteneur LXC, et il peut y en avoir plusieurs.

Chacun ouvre lui-même le tunnel vers le cœur, sur le port **7424** (mTLS, AC interne seule), sans aucun port entrant. Vous verrez ici comment l'installer, le mettre à jour et gérer ses certificats.

1. Ouvrez le tunnel dans Paramètres › Sécurité : cochez *Connecteurs d'autres sites : écoute ouverte*, et donnez l'adresse du cœur vue des prods, `wss://<nom du cœur>:7424/tunnel`. Redémarrez ensuite {app}. Au pare-feu, n'ouvrez 7424 qu'aux VM de prod.
2. Dans *Administration*, cliquez *Ajouter une prod*. Copiez sur la VM la commande `docker run … enroler …` affichée, puis comparez le code de liaison. Pour préparer la VM, voyez [Premiers pas](premiers-pas.md#connecteur-d-une-prod).

- Le jeton de la commande sert une seule fois, pendant une heure. L'empreinte de l'AC y est épinglée.
- **Certificat auto-signé** (celui par défaut) : ajoutez `--empreinte-tls <empreinte>` à la fin de la commande. L'empreinte est donnée par `docker compose logs web | grep "empreinte SHA-256"`, sur le serveur de {app}.
- L'adresse après `--coeur` est celle de votre navigateur : remplacez-la si la VM joint {app} sous un autre nom.
- L'image est `ghcr.io/<propriétaire>/wilco-connecteur:<version>` (publique), ou celle du kit (`wilco-connecteur:<WILCO_VERSION>`, `WILCO_REGISTRY` devant). `WILCO_CONNECTEUR_IMAGE` change le nom cité par la commande.
- **Prod armée par [passkey](architecture.md#passkeys-archi)** : son administrateur pose sur la VM, à côté du certificat, le fichier `passkeys.json` (clés publiques de confiance). Il règle aussi `OriginePasskeys`, l'adresse de {app} où elles sont signées.
- **Portail des clients** : aucun geste de client n'est accepté tant que l'administrateur de la prod n'a pas écrit deux choses dans `connecteur.json`. Ce sont les pools des clients (`PoolsClients`, sur le datacenter) et les gestes permis (`securite.portail.gestes`, dans `Reglages`). Un serveur hors de ces pools est refusé.
- Le compteur des écritures signées, `portees-comptees.json`, est dans le volume de données : sauvegardez-le, ne l'effacez jamais.
- Une prod liée reste servie par son connecteur, même arrêté : aucun écran ne la rend encore au connecteur local.

Le connecteur s'installe de trois façons. *Ajouter une prod* montre la commande d'enrôlement de chacune, dans les onglets *Docker* et *LXC*.

### Stack Docker Compose {#connecteur-compose}

Sur une VM Debian avec Docker, copiez `docker-compose.yml`, le même fichier que pour le cœur. Posez à côté un `.env` avec `WILCO_VERSION`, à la version du cœur. Toutes les commandes portent `--profile connecteur`.

1. Créez les deux dossiers :
   `sudo install -d -o 1654 -g 1654 -m 750 /etc/wilco-connecteur` et `sudo install -d -o 1654 -g 1654 -m 750 /var/lib/wilco-connecteur-maj`.
2. Ajoutez le datacenter servi, **avant** la liaison, car le cœur le lui envoie dès qu'elle est faite :
   `docker compose --profile connecteur run --rm -T datacenter ajouter <id> --nom … --url https://<nœud>:8006 --jeton-id … --empreinte … < fichier-du-secret`
3. Enrôlez le connecteur avec la fin de la commande de l'onglet *Docker*, puis comparez le code :
   `docker compose --profile connecteur run --rm enroler --coeur … --jeton … --empreinte-ac …`
4. Démarrez-le : `docker compose --profile connecteur up -d connecteur`. Le conteneur est en lecture seule, sans capacité et sans port.

Les options de `datacenter ajouter` :

- `<id>` est l'identifiant du datacenter dans {app}. L'ajouter deux fois remplace l'entrée.
- Le secret du jeton est lu sur l'entrée, puis gardé en 0400 dans `/etc/wilco-connecteur/secrets`. Si un secret ou une option est illisible, rien n'est écrit.
- `--ac ac-<id>.pem` remplace `--empreinte` pour un cluster à AC épinglée. Copiez d'abord le fichier `/etc/pve/pve-root-ca.pem` sous ce nom dans `/etc/wilco-connecteur/`. Il vaut aussi pour les adresses de secours.
- `--secours <url>` ajoute une adresse de secours en `https://`. L'option peut se répéter.
- `--protection test|production` vaut `production` par défaut.
- `datacenter retirer <id>` enlève un datacenter et son secret. Redémarrez ensuite le connecteur.

### Modèle LXC {#connecteur-modele-lxc}

1. Déposez le modèle Debian 13 `wilco-connecteur-<version>-debian13-amd64.tar.zst` (sa somme est dans le fichier `.sha256`) dans les modèles d'un stockage.
2. Créez un conteneur **non privilégié** (1 vCPU, 512 Mo, 4 Go), puis démarrez-le.
3. Ajoutez le datacenter, avec les [mêmes options que la stack](#connecteur-compose) :
   `pct exec <CTID> -- wilco-connecteur datacenter ajouter <id> … < fichier-du-secret`
4. Enrôlez le connecteur : `pct exec <CTID> -- wilco-connecteur enroler --coeur … --jeton … --empreinte-ac …`
5. Démarrez le service, qui tourne sous l'utilisateur `wilco` : `pct exec <CTID> -- systemctl start wilco-connecteur`

### Script d'installation sur un nœud {#connecteur-script-lxc}

En root sur un nœud Proxmox, lancez la commande de l'onglet *LXC* : `bash -c "$(curl -fsSL <script>)" -- --coeur … --jeton … --empreinte-ac …`.

- Le script vérifie la somme SHA-256 du modèle, crée le conteneur, l'enrôle en affichant le code, puis lance le service.
- Il pose ses questions avec des valeurs par défaut. Vous pouvez aussi donner des variables (`CTID`, `STOCKAGE`, `PONT`, `IP`), toutes listées par `--aide`.
- L'adresse du script se règle dans *Paramètres › Sécurité › Script d'installation LXC du connecteur*. Si elle est vide, l'onglet *LXC* montre la commande `pct exec`.

### Clés SSH des nœuds {#connecteur-cles-hotes}

- Le connecteur a sa propre clé de maintenance : **Créer la clé** dans Intégrations n'est pas nécessaire pour les nœuds qu'il sert.
- À la première lecture d'un nœud, le connecteur retient sa clé d'hôte dans `cles-hotes.json`, dans son dossier d'état. Avant cela, il refuse toute commande qui modifie le nœud : cliquez d'abord **Essayer** dans [Intégrations](integrations.md).
- Une autre clé est ensuite refusée. Si le nœud a été réinstallé, retirez sa ligne de ce fichier, puis cliquez **Oublier** et **Essayer** dans Intégrations.

### Mise à jour du connecteur {#connecteur-maj}

Mettez le connecteur à jour avant les scripts de ses nœuds. Un connecteur plus ancien peut refuser le nouveau script : jusqu'à sa mise à jour, les commandes qui modifient un nœud sont refusées aussi.

Le cœur montre l'état et demande **Mettre à jour dans la prochaine fenêtre** ([État de {app}](etat-wilco.md)). C'est la VM du connecteur qui décide :

- elle n'accepte qu'une image dont le manifeste (version, empreinte `sha256:`) est signé par la clé épinglée à l'installation ;
- elle refuse une version plus ancienne, sauf avec un manifeste de retour signé à la main ;
- elle n'agit que dans la fenêtre de maintenance réglée sur le connecteur ;
- si la nouvelle version n'ouvre pas son tunnel dans le délai réglé (10 min par défaut), elle revient seule à l'image d'avant.

Sur une VM Docker, l'outil `wilco-connecteur-maj` passe toutes les 5 minutes. En LXC, il n'y a pas d'outil : la demande du cœur est refusée, et vous installez le nouveau modèle à la main. Le détail est dans `deploy/connecteur/README.md`.

### Certificat du connecteur {#connecteur-certificat}

- Le connecteur renouvelle seul son certificat dans ses 10 derniers jours. Il l'écrit dans `/var/lib/wilco-connecteur/tls`, car `/etc/wilco-connecteur` reste en lecture seule.
- Au démarrage, il lit d'abord ce dossier, puis à défaut la paire de l'enrôlement. Un nouvel enrôlement l'emporte s'il est plus récent.

### Clés du cœur sur le connecteur {#connecteur-cles-coeur}

- Une rotation acceptée ou une révocation s'écrit dans `/var/lib/wilco-connecteur/cles-coeur`, lu avant `/etc/wilco-connecteur`. Les révocations des deux dossiers s'ajoutent. Un nouvel enrôlement repart de la clé reçue.
- Pour révoquer la clé du cœur, lancez `wilco-connecteur revoquer-coeur` (LXC) ou `docker compose --profile connecteur run --rm connecteur revoquer-coeur` (stack). La liaison se ferme en 2 secondes environ, avec les écrans, terminaux et envois de fichiers ouverts, et reste fermée jusqu'à un nouvel enrôlement.
- Si ce trousseau est abîmé, le connecteur refuse de démarrer plutôt que de revenir à une clé plus ancienne. Restaurez-le, supprimez-le pour repartir de `/etc`, ou enrôlez à nouveau le connecteur.

## Brancher les systèmes

Une fois {app} installé, il reste à lui donner accès à vos systèmes. Cette section donne l'ordre conseillé, les comptes de service à créer et les contrôles à faire à la fin.

Branchez d'abord [Proxmox VE](premiers-pas.md), avec un jeton par cluster, puis Proxmox Backup Server (même page). Pour l'espace Clients, ajoutez Semaphore, Guacamole et Uptime Kuma ([Intégrations](integrations.md)).

- **Notez chaque secret quand il s'affiche** : Proxmox, PBS et Semaphore ne le remontrent jamais.
- Tapez les mots de passe avec `read -s` : ils restent hors de l'historique du shell.

### Compte de service Semaphore

Créez un compte dédié (Semaphore 2.10 et plus).

```sh
read -s -p "Mot de passe du compte : " SVC_PASS; echo
semaphore user add --login svc-{app-id} --name "{app}" --email svc-{app-id}@example.com --password "$SVC_PASS"
# Avec Docker : docker exec -it <conteneur-semaphore> semaphore user add (mêmes options)
```

Dans Semaphore, ajoutez ce compte au projet des clients (*projet des clients › Team › Add*) avec le rôle **Manager**. Créez ensuite son jeton d'API :

```sh
read -rsp "Mot de passe de svc-{app-id} : " SVC_PASS; echo
SEMAPHORE=https://<url-semaphore>
c=$(mktemp)
curl -s -c "$c" -H 'Content-Type: application/json' \
  -d "{\"auth\":\"svc-{app-id}\",\"password\":\"$SVC_PASS\"}" "$SEMAPHORE/api/auth/login"
curl -s -b "$c" -X POST "$SEMAPHORE/api/user/tokens"     # le champ "id" de la réponse EST le jeton
rm -f "$c"; unset SVC_PASS
```

- Le mot de passe apparaît un instant dans la liste des processus : lancez ces commandes sur une machine à vous.
- Pour contrôler, `curl -s -H "Authorization: Bearer <jeton>" "$SEMAPHORE/api/projects"` donne le numéro du projet des clients.
- Ce projet porte un environnement par client, nommé comme son pool, et `.regles`, les règles de l'assistant.
- Ses templates de mise à jour commencent par le début réglé dans Paramètres › Clients, par exemple `Mettre à jour`.

### Compte de service Guacamole

1. Dans *Paramètres › Utilisateurs › Nouvel utilisateur*, créez `svc-{app-id}` avec « Créer de nouvelles connexions » et « Administrer le système ». Pour les clients seuls, la lecture des connexions suffit.
2. Créez le groupe de connexions `Labo` **avec ce compte** : son créateur en reçoit tous les droits ([droits exigés](integrations.md)).

### Uptime Kuma

Il n'y a pas de compte à créer. Dans *Status Pages › New Status Page*, créez la page d'identifiant `clients`, avec **un groupe par client** (nommé comme son code) et ses sondes, puis *Save*. Pour contrôler : `curl -s <url-uptime-kuma>/api/status-page/clients`.

### Premiers contrôles

1. Vérifiez que chaque datacenter, PBS et connecteur est **Testé**. Relancez les vérifications de la [Santé](sante.md) : les pastilles de l'en-tête doivent être vertes.
2. Sur le cluster des clients, `pvesh get /pools` liste un pool par client. *Clients › Registre › Importer* les rapproche de l'environnement Semaphore de même nom. Complétez ensuite chaque fiche (groupe Guacamole, filtre Uptime Kuma, contact).
3. *Clients › Nouveau client › Règles* montre les règles lues dans `.regles`. Une fois vérifiées, cochez *Paramètres › « Règles de déploiement validées »*.
4. Dans *Clients › Catalogue › Ajout groupé* (ou avec **Proposer** sur un template), relisez la confirmation de chaque opération.
5. Dans *Administration › Droits*, réglez les fonctions et les périmètres de chacun, puis vérifiez-les avec « Voir comme ».
6. Dans le Labo, créez un environnement de test, ouvrez le RDP dans le navigateur, puis supprimez-le. Cela vérifie les droits Guacamole.

{app} n'écrit rien dans Proxmox, Semaphore ou Guacamole tant qu'une personne ne lance pas une action. Un datacenter en **Production** reste en lecture seule tant qu'il n'est pas armé.

## Données et sauvegarde {#donnees-et-sauvegarde}

Tout ce que {app} garde est dans des volumes Docker. Une commande sauvegarde ce qu'il faut pour tout retrouver :

```sh
deploy/backup.sh
```

{app} s'arrête pendant la copie, puis redémarre. La sauvegarde va dans `../wilco-backups/<date>`, ou dans le dossier donné à la commande. Ses fichiers **ne servent qu'ensemble** :

- `wilco.dump` : la base ;
- `connecteur-data.tgz` : le **coffre** des jetons Proxmox et des clés. Le perdre oblige à ressaisir chaque jeton ;
- `api-data.tgz` : connecteurs liés, passkeys et fichiers des modèles d'application ;
- `env` et `version` : la version de {app} et ses images épinglées ;
- `cles.tgz` (**mot de passe de la base, clé maître, clé de signature**) : déplacez-le à part, hors ligne. Sans lui, la base et le coffre sont illisibles.

Les autres volumes :

| Volume | Contenu |
|---|---|
| `postgres-data` | La base, sauvegardée ci-dessus. |
| `web-keys` | Les clés des cookies. |
| `web-tls` | Le certificat HTTPS. |
| `portail-data` | Les données du portail. |
| `coeur-pki`, `portail-pki` | Les certificats du lien avec le portail, réémis seuls s'ils manquent. |

## Mise à jour de l'application {#mise-a-jour-de-lapplication}

> **Sauvegardez d'abord.** {app} 1.0.0-beta.3 ne démarre pas sur une base passée en 1.0.0-beta.4 ou plus récente : sans la sauvegarde, aucun retour n'est possible.

Installé depuis la page de la version : téléchargez-y `wilco-backup.tar.gz` et le nouveau `docker-compose.yml`, à la place de l'ancien, puis lancez `tar xzf wilco-backup.tar.gz && bash backup.sh && docker compose up -d`. Le `.env` et les données restent. La sauvegarde va dans `wilco-backups`, à côté, et `bash restore.sh <dossier>` la remet. Depuis les sources :

1. Récupérez les sources de la nouvelle version (`git pull`).
2. Sauvegardez, construisez les nouvelles images et relancez le kit. Si une étape échoue, les suivantes ne partent pas :

```sh
deploy/backup.sh && deploy/build-images.sh <version> && WILCO_VERSION=<version> docker compose up -d
```

- Le script épingle les nouvelles images dans le `.env` ([Images épinglées](#images-epinglees)).
- La base est migrée au démarrage de l'API, et les volumes sont conservés.
- Si un client porte un code réservé (alertes, support), une page de l'application cacherait sa fiche. Le journal de l'API le nomme au démarrage : donnez-lui un nouveau code.

### Revenir à la version d'avant {#revenir-a-la-version-d-avant}

Tout ce qui a été fait depuis la sauvegarde est perdu. {app} est interrompu pendant l'opération.

```sh
deploy/restore.sh ../wilco-backups/<date>
```

- Le script vérifie toute la sauvegarde avant de changer quoi que ce soit, et refuse un fichier absent ou coupé.
- Il demande ensuite d'écrire `yes`, en anglais. Toute autre réponse arrête tout, sans rien changer.
- Il sauvegarde aussi l'état actuel, dans `before-restore-<date>`, à côté.
- À la fin, il donne les commandes pour démarrer la version d'avant, avec ses sources et ses images.
- Les clés (`cles`) ne changent pas : le retour se fait sur l'installation d'origine.

Si la version d'avant ne démarre pas, `docker compose logs api` dit pourquoi. « This database was updated… » : la sauvegarde n'a pas été remise.
