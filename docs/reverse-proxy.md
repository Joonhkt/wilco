# Reverse proxy

La page **Reverse proxy** répond à une question simple : ce nom de site, quel serveur le sert ? {app} lit la configuration de vos proxys Traefik et HAProxy, et relie chaque site à sa VM. Un administrateur peut aussi y ajouter, modifier ou retirer des sites, mais {app} ne touche jamais un site écrit à la main.

![Reverse proxy](images/page-reverse-proxy.png)

## En résumé {#en-resume}

- **[Voir les sites](#la-page)** : suivre un site depuis son nom jusqu'à sa VM et son application.
- **[Modifier un site](#modifier-un-site)** : l'ajouter, le changer ou le retirer, avec un aperçu des lignes écrites.
- **[Connecter un proxy](#donner-lacces)** : donner à {app} la lecture seule, ou la lecture et l'écriture.
- **[Fermer l'API de Traefik](#api-ouverte)** : la protéger quand elle répond à tout le réseau.
- **[Déclarer un proxy](#declarer)** : ajouter celui que {app} n'a pas trouvé seul.

## Voir les sites d'un proxy {#la-page}

Ces étapes montrent comment lire le schéma d'un proxy, puis retrouver un site dans la liste.

1. Ouvrez **Reverse proxy**, dans le menu de l'espace Infra, sous **Docker**.

2. Repérez le cadre du proxy : nom, adresse, mot affiché (« public », « interne »), domaines servis et pastille de lecture (**lu par son API**, **lu par SSH**).

   ![Un proxy et ses sites](images/reverse-proxy-1.png)

3. Lisez chaque ligne : **site** → **IP:port** du serveur, puis l'application. Un clic ouvre le détail, avec **Ouvrir le site** et **Fiche de la VM**.

4. Un groupe d'une même application (Terrakube, Bookstack…) se replie avec **Replier** et se déplie avec **+ n sites**.

5. Pour une vue en tableau, cliquez **Liste** : recherche, filtres **Proxy**, **Application**, **Certificat**, tri par colonne et export **CSV**.

   ![La vue Liste](images/reverse-proxy-4.png)

## Bon à savoir {#bon-a-savoir}

- La dernière lecture est gardée 5 minutes. Le bouton à droite relit tout aussitôt.
- Un site servi sans TLS s'ouvre en `http://`, les autres en `https://`.
- La pastille *API ouverte sans mot de passe* vous demande de [fermer l'API de Traefik](#api-ouverte).
- Un compte limité à des pools ou à des VM ne voit que les sites qui mènent à **ses** VM, sans l'adresse, les domaines ni les ports du proxy.

## Modifier un site {#modifier-un-site}

Vous pouvez publier une VM sous un nom de site sans ouvrir la configuration du proxy. Il faut la fonction « Droits et comptes » sur tout et un proxy **Lu et écrit** ([Connecter un proxy](#donner-lacces)).

1. Cliquez **Ajouter un site** dans le cadre du proxy, ou **⋯** › **Modifier** / **Retirer** au bout d'un site.

2. Remplissez la fenêtre : nom(s) du site, serveur de destination (une VM ou un CT de l'inventaire, ou **Autre adresse**) et son port, certificat, point d'entrée (Traefik) ou frontend (HAProxy), middlewares du proxy (facultatif).

3. Cliquez **Voir l'aperçu** pour lire les lignes exactes du fichier qui changent (vert ajoutées, rouge retirées). Les mots de passe, les comptes et les clés y sont masqués.

4. Armez, puis cliquez **Ajouter le site** (**Enregistrer**, **Retirer le site**).

- Un site écrit à la main reste en lecture seule, et son menu **⋯** est grisé.
- Pour changer le site par lequel on ouvre {app}, la fenêtre demande de taper son nom.
- Si le fichier a changé depuis l'aperçu, rien n'est écrit : refaites l'aperçu.
- Chaque changement est inscrit au journal d'audit.

### Ce qui est écrit sur le proxy {#fichiers-ecrits}

- **Traefik** : chaque site a son fichier, `wilco-site-<site>.yml`, dans le dossier du fournisseur `file`. {app} attend que Traefik prenne le routeur, ou ne le serve plus après un retrait. Sinon, le nouveau fichier est retiré, ou l'ancien remis.
- **HAProxy** : les sites sont des blocs marqués `# wilco begin <site>` … `# wilco end <site>` dans `haproxy.cfg`. `haproxy -c` vérifie le fichier avant tout rechargement. {app} s'assure ensuite que HAProxy tourne avec le nouveau fichier. L'ancien est gardé dans `haproxy.cfg.wilco-prev`, et remis sinon.

### Plusieurs sites à la fois {#plusieurs-sites}

Dans la vue **Liste**, cochez des sites écrits par {app}, puis cliquez **Changer la cible** (même IP:port pour tous) ou **Retirer**. Les autres noms d'un site se cochent avec lui. Il y a une seule fenêtre et un seul armement.

- Avec **Traefik**, un site refusé est remis tel quel et les autres restent changés. La fenêtre dit lequel.
- Avec **HAProxy**, c'est tout ou rien.

### Préparer le serveur du proxy {#ecriture-acces}

**Connecter** › **Lecture et écriture** prépare tout. Cette partie explique ce qui est posé, pour qui doit le vérifier ou corriger un refus.

{app} se connecte en SSH avec sa clé, sur le compte d'écriture (`wilco` par défaut). Sa seule règle sudo permet un script root :

```
wilco ALL=(root) NOPASSWD: /usr/local/lib/wilco/proxy-<étiquette>
```

- L'**étiquette** (12 chiffres hexadécimaux) est propre à chaque instance de {app}. Sa clé, son script et son fichier `/etc/sudoers.d/wilco-proxy-<étiquette>` ne touchent jamais ceux d'une autre.
- Le script n'accepte que lire, écrire et retirer les sites de {app}. Les chemins du proxy sont écrits dedans.
- La **clé** ne donne accès qu'à ce script, sans shell ni redirection de port. Sa ligne dans `authorized_keys` commence par `restrict,command="/usr/local/lib/wilco/proxy-<étiquette> gate"`.
- **Le dossier du proxy** et ses parents doivent être à root, sans écriture pour le groupe ni les autres (`chown root:root`, `chmod 755`). C'est contrôlé à la pose et à chaque écriture.
- **Traefik** : son API doit répondre à {app}. Sa configuration statique doit être en YAML et contenir `providers.file.directory`, un dossier sous `/etc/traefik/`. Le TOML n'est pas pris en charge. Si ce dossier change, refaites **Connecter**.
- **HAProxy** : le script n'écrit que les lignes des sites de {app}, après les `use_backend` écrits à la main. Il refuse de toucher ou de déplacer les autres lignes.
- **Connexion faite par une ancienne version de {app}** : la lecture continue.
  - **HAProxy** : l'écriture attend que vous refassiez **Connecter** › **Lecture et écriture**.
  - **Traefik** : l'écriture continue. Pour limiter la clé, faites **Retirer l'écriture**, puis **Lecture et écriture**.
  - Si vous le faites à la main, remplacez le script **avant** la ligne de la clé : l'ancien script refuserait tout.

Quand le script refuse, rien n'est changé et le code dit pourquoi :

| Code | Raison |
|---|---|
| 2, 13 | Le script ne connaît pas cet ordre : refaites **Connecter**. |
| 4 | `haproxy.cfg` est un lien, n'est pas à root, ou s'ouvre en écriture au groupe ou aux autres. |
| 8 | Le fichier dépasse le réglage « Reverse proxy : taille d'un fichier écrit ». |
| 9 | Une ligne ne vient pas de {app} ou n'est pas à sa place, le nom est déjà servi par une ligne écrite à la main, ou l'adresse est interdite (boucle locale, lien local, multidiffusion). |
| 10 | La configuration a changé entre-temps : relisez-la. |
| 11 | Une autre écriture est en cours : réessayez. |
| 12 | HAProxy est arrêté : démarrez-le d'abord. |
| 48 | À la pose, le dossier du proxy n'est pas fermé comme demandé. |

**Protégez la clé de {app} comme un accès d'administration du proxy.** Le compte d'écriture peut router n'importe quel trafic, et écrire `haproxy.cfg` revient à tout pouvoir sur ce serveur. Réservez ce compte à {app}.

- Avec HAProxy, un nom servi seulement par `default_backend` peut être pris par un site de {app}.
- Avec Traefik, le script ne filtre pas le YAML d'un site.

L'ancien fichier `/etc/sudoers.d/wilco-proxy`, commun à toutes les instances, ne sert plus. Effacez-le à la main une fois chaque instance reconnectée.

## Connecter un proxy {#donner-lacces}

Vous donnez ici à {app} l'accès à un proxy, ou vous le réduisez. Le cadre de chaque proxy montre son niveau : **Lu**, **Lu et écrit**, ou **Non lu** avec la raison.

1. Cliquez **Connecter** dans le cadre du proxy (ou sur sa ligne, vue **Liste**).

2. Choisissez **Lecture seule** ou **Lecture et écriture**. L'écriture demande la fonction « Droits et comptes » sur tout.

3. Dans **Déposer la clé**, choisissez **Automatique** ou **Manuel**, puis lancez avec le bouton à côté de **Fermer**.

### Automatique ou manuel {#deposer-la-cle}

- **Automatique** joue le script en root par l'agent QEMU, avec l'armement du datacenter. Le proxy doit être une VM Linux allumée, avec `sudo`, dans un datacenter géré. Il faut aussi « Commande dans les VM » sur cette VM.
- **Manuel** donne le même script, à coller en root sur le serveur, puis **Vérifier**. {app} ne change rien lui-même, donc aucun armement n'est demandé. C'est le seul choix pour un conteneur, ou quand l'agent ne répond pas.
- Le script ne contient aucun secret et se rejoue sans risque. **Voir le script** montre exactement ce qui sera lancé.
- {app} vérifie que l'adresse est toujours celle de cette VM. Si plusieurs VM ont la même adresse, le mode automatique est refusé (« adresse ambiguë »).
- Chaque connexion est inscrite au journal d'audit, réussie ou non.
- La clé d'hôte du serveur est retenue à la première lecture, puis exigée.

### Ce que pose chaque niveau {#niveaux}

- **Lecture seule, HAProxy** : {app} lit `haproxy.cfg` en SSH par le compte `wilco-ro`, créé s'il manque. Sa clé ne permet que cette lecture. Le fichier doit être un `.cfg` sous `/etc/haproxy/`, et ce compte doit être différent du compte d'écriture. Le paquet `acl` est installé au besoin.
- **Lecture seule, Traefik** : il n'y a rien à poser, {app} lit son API.
  - Si l'API ne répond pas, ouvrez-la [à la main](#api-ouverte) : {app} ne touche jamais la configuration statique.
  - Si elle demande un compte, créez-en un en lecture dans Traefik (basicAuth), puis enregistrez-le dans [la déclaration du proxy](#declarer).
- **Lecture et écriture** : {app} ajoute le compte d'écriture, sa clé et sa règle sudo, puis essaie la lecture et l'écriture, et vérifie que chaque clé refuse tout autre ordre. Une autre instance qui utilisait une ancienne clé `wilco-maintenance` doit refaire **Connecter**.
- **Retirer l'écriture** : cette action s'affiche quand vous choisissez **Lecture seule** sur un proxy **Lu et écrit**. Elle retire la règle sudo, le script et les clés de cette instance. Le compte et ses autres clés restent.

Si la fenêtre d'un site est refusée par le compte, elle propose aussi **Installer le compte d'écriture**.

### Ce qui est lu dans HAProxy {#lecture-haproxy}

{app} lit les sections `frontend` et `listen` (`acl … hdr(host)` ou SNI, `use_backend … if`, `default_backend`) et les lignes `server ip:port`. Une condition `unless` ou un fichier de correspondances (`-f`, `map`) ne donne pas de site.

## Fermer l'API de Traefik {#api-ouverte}

Traefik lancé avec `--api.insecure=true` (ou `api: insecure: true`) ouvre son API et son tableau de bord à tout le réseau, port 8080, sans mot de passe. Ces étapes la protègent sans couper la lecture par {app}.

1. Retirez `api.insecure` de la configuration de Traefik, puis redémarrez-le.

2. Servez l'API par un routeur du fichier dynamique : service `api@internal`, point d'entrée `websecure`, middleware `basicAuth` (utilisateurs créés avec `htpasswd -nb nom motdepasse`).

3. Dans **Intégrations** › Reverse proxy, mettez l'adresse de ce routeur (`https://traefik.example.com`) et le compte de l'API.

La pastille et le point de la Santé disparaissent à la prochaine lecture.

## Déclarer un proxy {#declarer}

{app} déclare seul chaque VM où ses [services](rapports.md#services) montrent Traefik ou HAProxy. Déclarez les autres à la main.

1. Ouvrez **Administration** › **Intégrations** › **Reverse proxy**, puis **Ajouter un proxy** (ou **Modifier**).

2. Choisissez le type et remplissez-le :

| Type | Adresse | Compte |
|---|---|---|
| Traefik | URL de son API (`http://192.0.2.10:8080`) | facultatif (authentification basique), mot de passe chiffré, jamais réaffiché |
| HAProxy | hôte SSH (`192.0.2.20`), port 22 par défaut | compte en lecture seule (`wilco-ro`), fichier lu : un fichier `.cfg` sous `/etc/haproxy/` (`/etc/haproxy/haproxy.cfg`) |

3. Cliquez **Enregistrer** : le proxy est lu aussitôt et la fenêtre dit s'il est lisible.

- Chaque ajout, modification ou retrait est inscrit au journal d'audit.
- Un proxy que vous supprimez n'est jamais redéclaré seul.

## Paramètres {#parametres}

Ces réglages sont dans la page [Paramètres](parametres.md). Les valeurs d'office conviennent à la plupart des installations.

| Paramètre | Défaut | Effet |
|---|---|---|
| Reverse proxy : lecture gardée | 300 s | Dernière lecture montrée avant de relire les proxys. |
| Reverse proxy : délai d'une lecture | 15 s | Au-delà, le proxy est dit illisible. |
| Reverse proxy : essai des ports | 2 s | Essai des ports 80 et 443 d'un proxy illisible. |
| Reverse proxy : adresses jamais déclarées seules | (vide) | Adresses que la détection ignore ; un proxy supprimé y est ajouté. |
| Reverse proxy : groupes repliés au-delà de | 12 | Au-delà, les sites d'une même application se replient en une ligne. |
| Reverse proxy : compte d'écriture | `wilco` | Compte SSH qui écrit les sites ; vide : modification coupée. |
| Reverse proxy : configuration de Traefik | /etc/traefik/traefik.yml | Fichier statique lu pour trouver le dossier des fichiers : un `.yml` ou `.yaml` sous `/etc/traefik/`. |
| Reverse proxy : attente d'un changement | 20 s | Attente du routeur après écriture, ou de sa disparition après un retrait ; au-delà, l'ancien fichier est remis. |
| Reverse proxy : taille d'un fichier écrit | 1024 Ko | Au-delà, le script refuse d'écrire ; pris en compte au prochain **Connecter**. |
