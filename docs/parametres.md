# Paramètres

**Administration › Paramètres** règle les délais, les seuils, les limites et les options de {app}, sans redéployer. Ouvrez-la quand une valeur par défaut ne convient pas à votre infrastructure. Vous trouverez ici comment changer un réglage, puis la liste complète, avec le défaut, les bornes et l'effet de chacun.

![Paramètres](images/parametres-1.png)

## En résumé {#en-resume}

- **[Modifier un réglage](#modifier)** : changer une valeur, puis l'enregistrer.
- **[Lire la page](#lire-la-page)** : retrouver un réglage, voir ceux qui ont changé et ouvrir leur historique.
- **[Opérations](#operations-sur-les-vm-et-les-nuds)**, **[tâches](#taches-et-operations)** et **[connexion à Proxmox](#connexion-a-proxmox)** : fixer les limites, le suivi et les délais.
- **[Sécurité](#securite)** : régler l'armement, la [connexion](#connexion) et l'[adresse de l'application](#adresse-application).
- **[Santé](#sante)** et **[sauvegardes](#sauvegardes-et-pbs)** : choisir quand vérifier et à partir de quel seuil alerter.
- **[Notifications](#notifications)** : choisir les événements qui préviennent et composer le [mail de rapport](#mail-de-rapport).
- **[Interface](#interface)** et **[marque](#marque)** : adapter l'affichage, les thèmes, le nom et le logo.

## Modifier un réglage {#modifier}

Trois gestes suffisent, et rien ne s'applique avant l'enregistrement.

1. Ouvrez **Administration › Paramètres** et cliquez la tuile du thème (ou tapez le réglage dans **Rechercher**).
2. Changez la valeur : **−** / **+**, interrupteur, liste ou texte. Un point orange marque une valeur changée ; **revenir** rend le défaut.
3. Cliquez **Enregistrer** dans la barre des changements (**Annuler** revient aux valeurs en service).

La page puis l'API vérifient la valeur, et un refus dit pourquoi. Un réglage « **redémarrage requis** » attend un redémarrage de l'API.

## Lire la page

La page compte près de mille réglages. Voici comment retrouver le bon, savoir qui l'a changé et partager son adresse.

- Les thèmes sont rangés sous **Utilisateurs**, **Opérations** et **Design**. Une pastille compte les réglages modifiés.
- La **recherche** porte sur le libellé, l'explication, le groupe et la clé.
- **Modifiés** ne garde que les réglages changés. **Ignorés** montre les valeurs que cette version refuse : le défaut s'applique, et **Mettre** les ramène à la borne permise.
- **Historique**, sur une ligne modifiée, ouvre le [journal d'audit](taches-audit.md) du réglage, avec les valeurs avant et après.
- **Copier le lien** copie l'adresse du réglage (`/settings?p=sante.seuils.ram-noeud`). Une recherche a aussi la sienne (`/settings?q=ram`).
- Tout est enregistré en base. Aucune variable d'environnement ne change un paramètre : le serveur ne garde que l'amorçage ([Installation](installation.md)).
- Le thème **Opérations** gère aussi les **clés SSH de l'équipe**, proposées par Cloud-init, et les images cloud-init. Chaque image a son interrupteur et un n° de modèle donné d'office. Les modèles se rafraîchissent seuls, au jour et à l'heure choisis, avec un rattrapage.

## Tous les paramètres

Chaque groupe de la page a son tableau, dans le même ordre. La clé d'un réglage sert aussi à l'API `/api/settings/<clé>`.

### Marque

Ce groupe donne à l'application son nom, son logo et son lien de support (marque blanche), choisis au [premier lancement](premiers-pas.md#assistant-de-premiere-installation). Le logo est un SVG ou un PNG de 1 Mo au plus, envoyé aussitôt. Un SVG à script est refusé. **Retirer** remet le logo par défaut.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Nom et logo : nom de l'application | `identite.nom` | `wilco` | 60 caractères au plus | Nom affiché partout : titres des pages, barre latérale, connexion, mails, notifications et commentaires posés sur Proxmox. |
| Liens : lien de support | `identite.lien-support` | (vide) | 200 caractères au plus | Adresse montrée sur la page de connexion (« Besoin d'aide »). Vide : pas de lien. |

### Opérations sur les VM et les nœuds

Vous trouverez ici les limites des actions sur les VM, des actions groupées de l'inventaire et des déplacements des [outils](outils.md). La [maintenance d'un nœud](outils.md#maintenance-dun-noeud), Ceph, le SDN et le stockage y ont aussi leurs réglages.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Déplacements en parallèle (proposé par défaut) | `operations.migrations.parallele-defaut` | 2 à la fois | 1 à 50 | Migrations simultanées proposées (évacuation, maintenance, rééquilibrage). |
| Déplacements en parallèle (maximum) | `operations.migrations.parallele-max` | 10 à la fois | 1 à 50 | Plafond des déplacements simultanés d'une opération. |
| VM au plus dans une action groupée | `operations.actions-groupees.max-vm` | 50 VM | 1 à 500 | VM sélectionnables au plus pour une action groupée de l'inventaire. |
| Actions groupées en parallèle | `operations.actions-groupees.parallele` | 5 à la fois | 1 à 20 | VM traitées en même temps par une action groupée. |
| Arrêt propre d'une VM : délai | `operations.arret.delai` | 180 s | 10 à 3600 | Temps laissé à une VM pour s'éteindre proprement ; au-delà, la tâche échoue et la VM reste allumée. Même délai pour la revoir en marche après un redémarrage. |
| Lecture des adresses IP d'une VM : délai | `operations.agent.delai` | 5 s | 1 à 60 | Temps laissé à l'agent QEMU pour donner les IP d'une VM à l'ouverture de sa fiche. |
| Liste des sauvegardes d'une VM : délai par stockage | `operations.sauvegardes.delai-liste` | 120 s | 10 à 900 | Temps laissé à Proxmox pour lister un stockage de sauvegarde (onglet Sauvegardes). |
| Liste des sauvegardes d'une VM : durée gardée | `operations.sauvegardes.cache-liste` | 30 s | 0 à 600 | Durée de réutilisation de la liste des sauvegardes (et des dossiers d'une sauvegarde parcourue) lue sur Proxmox : une seule lecture sert la fiche, ses onglets et les autres personnes. Vidée après une sauvegarde, une restauration ou une suppression. 0 : relue à chaque affichage. |
| Mise sous HA : relances sur place | `operations.ha.max-restart` | 1 fois | 0 à 10 | Relances d'une VM sur son nœud avant de la déplacer (max_restart des VM mises sous HA en groupe). |
| Mise sous HA : déplacements | `operations.ha.max-relocate` | 1 fois | 0 à 10 | Déplacements d'une VM vers un autre nœud après échec des relances (max_relocate des VM mises sous HA en groupe). |
| Réparation HA : attente du gestionnaire | `operations.ha.repair-wait` | 60 s | 10 à 600 | Attente maximale, après le retrait d'un service HA en erreur, que le gestionnaire HA l'oublie avant de le remettre avec les mêmes options. |
| Opération en attente : durée maximale | `operations.verrou.attente-max` | 240 min | 5 à 1440 | Temps qu'une opération attend la libération d'une VM verrouillée, ou le retour du nœud muet de sa tâche ; au-delà, elle est abandonnée. |
| Opération en attente : relecture du verrou | `operations.verrou.relecture` | 15 s | 1 à 300 | Intervalle entre deux lectures du verrou d'une VM et de l'heure estimée de sa libération, ou d'une tâche au nœud muet. |
| Déménager : VM en même temps (maximum) | `operations.demenager.parallele-max` | 3 à la fois | 1 à 20 | Plafond proposé dans la fenêtre Déménager ; une VM à la fois d'office. |
| Déménager : rappel de l'originale | `operations.demenager.rappel` | 7 jours | 1 à 365 | Jours avant le rappel (notification et mail) de la VM d'origine gardée arrêtée ; elle n'est jamais supprimée toute seule. |
| Déménager par le PBS : débit estimé | `operations.demenager.debit-pbs` | 100 Mo/s | 1 à 10000 | Débit de la sauvegarde et de la restauration, pour annoncer la coupure d'un passage par le PBS commun. |
| Déménager : relecture des rappels | `operations.demenager.rappel-relecture` | 60 min | 5 à 1440 | Intervalle entre deux recherches des originales arrivées à leur rappel. |
| IP des VM : de | `operations.nouvelle-vm.ip-debut` | 2 | 1 à 254 | Dernier nombre de la première IP d'une VM (Nouvelle VM, Cloner, Déménager) ; en dessous, l'IP est refusée. |
| IP des VM : à | `operations.nouvelle-vm.ip-fin` | 254 | 1 à 254 | Dernier nombre de la dernière IP d'une VM (comprise) ; au-delà, l'IP est refusée. Jamais avant « IP des VM : de ». |
| Nouvelle VM : début de la plage DHCP | `operations.nouvelle-vm.dhcp-debut` | 151 | 2 à 254 | Dernier nombre de l'IP à partir duquel les adresses vont au DHCP. |
| Nouvelle VM : fin de la plage DHCP | `operations.nouvelle-vm.dhcp-fin` | 199 | 2 à 254 | Dernier nombre de l'IP laissé au DHCP (compris). Fin avant début : aucune plage. |
| Nouvelle VM : vCPU proposés | `operations.nouvelle-vm.vcpu` | 2 vCPU | 1 à 64 | vCPU proposés à la création d'une VM (modifiables). |
| Nouvelle VM : RAM proposée | `operations.nouvelle-vm.ram` | 4 Go | 1 à 512 | RAM proposée à la création d'une VM (modifiable). |
| Nouvelle VM : taille du disque proposée | `operations.nouvelle-vm.disque` | 50 Go | 8 à 4096 | Taille du disque proposée à la création d'une VM (modifiable) ; le stockage doit avoir cette place. |
| Nouvelle VM : pas du disque | `operations.nouvelle-vm.pas-disque` | 5 Go | 1 à 100 | Taille ajoutée ou retirée par les flèches + / − du disque. |
| Nouvelle VM : pas de la RAM | `operations.nouvelle-vm.pas-ram` | 1 Go | 1 à 64 | RAM ajoutée ou retirée par les flèches + / − de la RAM. |
| Cloud-init : utilisateur proposé | `operations.nouvelle-vm.cloud-init-utilisateur` | `debian` | 32 caractères au plus | Compte proposé dans la fenêtre Cloud-init quand la VM n'en a pas. |
| Cloud-init : serveurs DNS proposés | `operations.nouvelle-vm.cloud-init-dns` | (vide) | 200 caractères au plus | Serveurs DNS proposés quand la VM n'en a pas, séparés par des virgules. Vide : ceux du nœud. |
| Cloud-init : domaine de recherche proposé | `operations.nouvelle-vm.cloud-init-domaine` | (vide) | 253 caractères au plus | Domaine de recherche proposé quand la VM n'en a pas. Vide : celui du nœud. |
| Cloud-init : mise à jour des paquets proposée | `operations.nouvelle-vm.cloud-init-mise-a-jour` | Activé | — | Cochée d'office : les paquets sont mis à jour au premier démarrage. |
| Prêt à l'emploi : attente de l'IP | `operations.nouvelle-vm.attente-ip` | 180 s | 0 à 1800 | Nouvelle VM depuis un modèle prêt à l'emploi : temps laissé à l'agent QEMU pour donner l'IP de la VM démarrée (« prête : IP ») ; 0 : pas d'attente. |
| ISO : stockage | `operations.iso.stockage` | (vide) | 64 caractères au plus | Stockage où la page ISO envoie les images. Vide : celui qui en contient déjà le plus. |
| ISO : taille maximale d'un envoi | `operations.iso.taille-max` | 10 Go | 1 à 100 | Taille maximale d'une ISO envoyée depuis le poste. |
| ISO : délai d'un envoi | `operations.iso.delai-envoi` | 60 min | 5 à 600 | Temps laissé à un envoi depuis le poste jusqu'à Proxmox. |
| ISO : marge du disque système | `operations.iso.marge-systeme` | 10 % | 1 à 50 | Part du disque système du nœud laissée libre après un envoi (le fichier y passe avant le stockage). |
| ISO : délai d'un déplacement | `operations.iso.delai-deplacement` | 120 min | 5 à 1440 | Temps laissé à une ISO déplacée ou copiée vers un autre stockage (copie et vérification de la somme), par ISO. |
| ISO : marge du stockage cible | `operations.iso.marge-deplacement` | 5 % | 0 à 50 | Part du stockage cible laissée libre après un déplacement ou une copie d'ISO. |
| ISO : adresse des pilotes VirtIO | `operations.iso.pilotes-virtio` | `https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/stable-virtio/virtio-win.iso` | 500 caractères au plus | Adresse proposée par « Pilotes VirtIO » (téléchargée par Proxmox). |
| ISO : contenu des stockages gardé | `operations.iso.contenu-garde` | 30 s | 0 à 600 | La page ISO reprend la liste des fichiers de chaque stockage lue depuis moins de ce délai ; un envoi, une suppression, un renommage ou « Actualiser » la relit. 0 : relue à chaque ouverture. |
| Helper-Scripts : adresse du catalogue | `operations.helper-scripts.source` | `https://db.community-scripts.org/api/collections/script_scripts/records` | 500 caractères au plus | Catalogue des scripts de community-scripts (format PocketBase), relu chaque nuit et gardé. |
| Helper-Scripts : heure de relecture | `operations.helper-scripts.heure` | 3 h | 0 à 23 | Heure de la relecture du catalogue, chaque nuit (heure du serveur). |
| Helper-Scripts : nouvel essai | `operations.helper-scripts.nouvel-essai` | 60 min | 5 à 1440 | Délai avant de relire le catalogue après un échec (adresse injoignable, réponse illisible). |
| Helper-Scripts : pages lues au plus | `operations.helper-scripts.pages-max` | 10 pages | 1 à 50 | Pages du catalogue lues à chaque relecture (200 scripts par page). |
| Helper-Scripts : durée maximale d'un script | `operations.helper-scripts.duree-max` | 30 min | 5 à 240 | Au-delà, le script est arrêté sur le nœud et l'opération finit en échec. |
| Cloud-init : images proposées | `operations.modeles.images` | `debian-12=9201, ubuntu-2404=9202, rocky-9=9203` | 500 caractères au plus | Les images proposées à la création d'une VM. Le n° du modèle est donné d'office, le même sur chaque datacenter. |
| Cloud-init : modèles rafraîchis seuls | `operations.modeles.rafraichir` | Activé | — | Une image plus récente est téléchargée et le modèle recréé sous le même n°, au jour et à l'heure réglés. Datacenters de test seulement : en production, d'un clic avec l'armement. |
| Cloud-init : jour du rafraîchissement | `operations.modeles.jour` | Dimanche | — | Jour du rafraîchissement automatique. |
| Cloud-init : heure du rafraîchissement | `operations.modeles.heure` | 4 h | 0 à 23 | Heure du rafraîchissement automatique (heure du serveur). |
| Cloud-init : rafraîchissement manqué lancé pendant | `operations.modeles.rattrapage` | 6 h | 1 à 72 | API arrêtée à l'heure du rafraîchissement : il part à son redémarrage dans ce délai, jamais après. |
| Cloud-init : ancien modèle gardé | `operations.modeles.ancien` | 7 j | 1 à 90 | Un modèle rafraîchi est d'abord copié sous un autre n°, supprimé après ce délai. |
| Cloud-init : date des images relue toutes les | `operations.modeles.relecture` | 12 h | 1 à 168 | Date de la dernière image publiée, lue sur le site officiel. |
| Cloud-init : délai de lecture d'une date | `operations.modeles.delai-lecture` | 10 s | 2 à 60 | Temps laissé au site officiel pour donner la date de sa dernière image ; au-delà, elle reste inconnue. |
| Templates : stockage des snippets | `operations.modeles.stockage-snippets` | (vide) | 64 caractères au plus | Stockage (contenu « snippets ») où l'agent QEMU est posé pour les VM créées depuis un modèle cloud-init Linux. Vide : rien n'est posé. |
| Cloud-init : taille du user-data libre | `operations.modeles.user-data-max` | 16 Ko | 1 à 64 | Taille au plus du #cloud-config collé dans la fenêtre Cloud-init d'une VM. |
| Prêt à l'emploi : images cloud officielles | `operations.modeles.pret.sources` | `debian Debian https://cloud.debian.org/images/cloud/ {c}/latest/debian-{v}-genericcloud-amd64.qcow2 {c}/latest/SHA512SUMS debian 0 ; ubuntu Ubuntu https://cloud-images.ubuntu.com/releases/ {v}/release/ubuntu-{v}-server-cloudimg-amd64.img {v}/release/SHA256SUMS ubuntu 0 ; alma AlmaLinux https://repo.almalinux.org/almalinux/ {v}/cloud/x86_64/images/AlmaLinux-{v}-GenericCloud-latest.x86_64.qcow2 {v}/cloud/x86_64/images/CHECKSUM almalinux 1 ; rocky Rocky https://dl.rockylinux.org/pub/rocky/ {v}/images/x86_64/Rocky-{v}-GenericCloud-Base.latest.x86_64.qcow2 {v}/images/x86_64/Rocky-{v}-GenericCloud-Base.latest.x86_64.qcow2.CHECKSUM rocky 1` | 1500 caractères au plus | Une ligne par système, séparées par « ; » : id, nom, index, image, sommes, compte, agent (1 s'il est inclus), séparés par des espaces ({v} version, {c} nom de code Debian). Versions lues sur l'index, somme vérifiée par le nœud. |
| Prêt à l'emploi : versions proposées par système | `operations.modeles.pret.versions` | 2 | 1 à 5 | Nombre de versions les plus récentes proposées pour chaque système. |
| Prêt à l'emploi : attente de l'agent QEMU | `operations.modeles.pret.attente-agent` | 180 s | 30 à 900 | Temps laissé à l'agent QEMU d'une copie démarrée pour répondre, avant son nettoyage. |
| Prêt à l'emploi : installation de Windows, au plus | `operations.modeles.pret.windows-duree` | 150 min | 20 à 360 | Installation sans surveillance, outils, cloudbase-init et sysprep : au-delà, l'étape finit en échec et la VM reste à voir dans sa console. |
| Prêt à l'emploi : installation de Windows immobile | `operations.modeles.pret.windows-immobile` | 20 min | 0 à 120 | Windows qui n'écrit presque plus sur son disque pendant cette durée attend à l'écran (édition, clé, langue) : l'étape finit en échec sans attendre la durée maximale. 0 : pas de surveillance. |
| Prêt à l'emploi : écriture d'une installation de Windows active | `operations.modeles.pret.windows-immobile-mo` | 50 Mo | 1 à 10000 | En dessous de ce volume écrit sur le disque pendant la durée « installation de Windows immobile », l'installation est vue comme arrêtée. |
| Prêt à l'emploi : recherche des ISO de réponse restées | `operations.modeles.pret.purge-reponse` | 60 min | 10 à 1440 | Toutes les N minutes (et au démarrage), les ISO de réponse Windows (mot de passe administrateur) restées sur un stockage au-delà de la durée de l'installation sont supprimées (veto d'armement, audit). |
| Prêt à l'emploi : disque d'un modèle Windows | `operations.modeles.pret.windows-disque` | 60 Go | 32 à 2048 | Taille du disque d'un modèle Windows installé depuis une ISO. |
| Prêt à l'emploi : adresse de cloudbase-init | `operations.modeles.pret.cloudbase-url` | `https://cloudbase.it/downloads/CloudbaseInitSetup_Stable_x64.msi` | 500 caractères au plus | Installeur MSI téléchargé par Windows pendant l'installation ; sa signature Cloudbase Solutions est vérifiée. |
| Prêt à l'emploi : somme SHA-256 de cloudbase-init | `operations.modeles.pret.cloudbase-sha256` | (vide) | 64 caractères au plus | Somme attendue de l'installeur, vérifiée en plus de sa signature. Vide : signature seule. |
| Prêt à l'emploi : disque d'un modèle Linux | `operations.modeles.pret.linux-disque` | 20 Go | 4 à 2048 | Taille du disque d'un modèle fait depuis une image cloud : le disque de l'image est agrandi jusque-là. |
| Services : datacenters lus | `operations.services.datacenters` | `*` | 400 caractères au plus | Datacenters dont les services des VM sont lus (noms séparés par des virgules, * pour tous, vide : aucun). |
| Services : relecture | `operations.services.intervalle` | 24 h | 1 à 168 | Intervalle de la lecture de toutes les VM, en fond ; une nouvelle VM est lue dès qu'elle apparaît. |
| Paquets : mises à jour en attente | `operations.paquets.en-attente` | 24 h | 1 à 720 | Intervalle de la lecture des mises à jour en attente de chaque VM (apt list --upgradable, dnf check-update), faite avec ses logiciels. |
| Paquets : coupure acceptée pendant une mise à jour | `operations.paquets.suivi.coupure` | 15 min | 1 à 240 | Temps sans pouvoir relire la sortie d'une mise à jour (nœud ou tunnel coupé, agent QEMU qui redémarre) avant d'arrêter le suivi ; la mise à jour, elle, continue dans la VM. |
| Windows Update : attente de l'agent | `operations.paquets.windows.attente-agent` | 20 min | 1 à 120 | Après un redémarrage demandé par Windows, attente de l'agent QEMU au plus ; au-delà, le suivi s'arrête en le disant (rien n'est annulé). |
| Windows Update : redémarrages au plus | `operations.paquets.windows.redemarrages` | 3 redémarrages | 0 à 10 | Redémarrages faits au plus par une mise à jour Windows (case « Redémarrer à la fin si nécessaire » cochée), avant de laisser la suite. |
| Windows Update : durée totale | `operations.paquets.windows.duree` | 3 h | 1 à 24 | Durée au plus d'une mise à jour Windows, redémarrages compris ; au-delà, le suivi s'arrête en le disant. |
| Services : suivi hors lecture | `operations.services.avancement.repos` | 30 s | 5 à 300 | Intervalle auquel le rapport Services demande l'avancement quand aucune lecture ne tourne (2 s pendant une lecture). |
| Services : nouvel essai | `operations.services.nouvel-essai` | 60 min | 5 à 1440 | Délai avant de relire une VM restée illisible (agent absent, script du nœud à mettre à jour…). |
| Services : types personnalisés | `operations.services.types` | (vide) | 1000 caractères au plus | Types rangés en tête de Rapports › Services, chacun dans sa carte : « Nom : ports ou mots du nom », séparés par « ; » (« Supervision : 9100, 9090 »). Vide : aucun. |
| Services : nouveau ou disparu | `operations.services.nouveau` | 24 h | 1 à 720 | Durée pendant laquelle un service apparu est dit « nouveau », et un service qui n'écoute plus « disparu ». |
| Services : nœuds lus à la fois | `operations.services.simultanees` | 4 nœuds | 1 à 20 | Nœuds lus en même temps ; chacun lit ses VM l'une après l'autre. |
| Liens : délai d'oubli | `operations.liens.oubli` | 7 j | 1 à 90 | Un lien entre services non revu depuis ce délai disparaît de la vue Liens et de la fiche VM. |
| Liens : adresses nommées | `operations.liens.adresses` | (vide) | 1000 caractères au plus | Adresses hors VM montrées par leur nom dans les liens (« Guacamole=172.21.3.5, Supervision=172.21.3.8 »). |
| Liens : adresse de {app} (forcée) | `operations.liens.wilco-adresse` | (vide) | 45 caractères au plus | Adresse montrée sous « {app} » dans les liens. Vide : lue sur un nœud par la clé SSH (script à jour). |
| Liens : lecture de l'adresse de {app} | `operations.liens.wilco-lecture` | 60 min | 0 à 1440 | Intervalle de la lecture, sur un nœud joint par la clé SSH, de l'adresse d'où se connecte {app} ; 0 : jamais. |
| Liens : lecture des pare-feu | `operations.liens.pare-feu` | 15 min | 0 à 1440 | Intervalle de la lecture des connexions en cours sur les pare-feu (Stormshield, pfSense, Shorewall) ; 0 : jamais. |
| Liens : connexions lues par pare-feu | `operations.liens.pare-feu-max` | 5000 connexions | 100 à 50000 | Nombre de connexions lues au plus à chaque lecture d'un pare-feu. |
| Failles : base OSV | `operations.failles.osv` | `https://api.osv.dev` | 200 caractères au plus | Adresse de l'API de la base des failles OSV (gratuite, sans clé), lue chaque nuit pour les paquets et logiciels des VM. |
| Failles : site OSV | `operations.failles.osv-site` | `https://osv.dev` | 200 caractères au plus | Adresse du site d'OSV ouvert par le lien « OSV » d'une faille. |
| Failles : base des fins de support | `operations.failles.fin-de-support` | `https://endoflife.date` | 200 caractères au plus | Adresse d'endoflife.date (fin de support de chaque version, version conseillée). |
| Failles : base KEV | `operations.failles.kev` | `https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json` | 200 caractères au plus | Adresse de la liste KEV de la CISA (failles utilisées dans des attaques ailleurs, gratuite, sans clé), relue chaque nuit : « attaques connues » et tri « Risque réel ». |
| Failles : base EPSS | `operations.failles.epss` | `https://api.first.org/data/v1/epss` | 200 caractères au plus | Adresse de l'API EPSS de FIRST (probabilité d'exploitation de chaque CVE, gratuite, sans clé), demandée par paquets de 100 CVE chaque nuit. |
| Failles : base MSRC | `operations.failles.msrc` | `https://api.msrc.microsoft.com` | 200 caractères au plus | Adresse de l'API des mises à jour de sécurité de Microsoft (CVRF, gratuite, sans clé), lue chaque nuit pour les VM Windows : failles des KB manquantes. |
| Failles : délai d'une base | `operations.failles.delai` | 20 s | 2 à 300 | Attente d'une réponse d'OSV ou d'endoflife.date ; au-delà, la dernière lecture est gardée, datée. |
| Failles : heure de la relecture | `operations.failles.heure` | 4 h | 0 à 23 | Heure de la relecture des failles et des fins de support, chaque nuit ; une nouvelle VM est relue dans la minute. |
| Failles : critique dès | `operations.failles.critique` | 9 | 0.1 à 10 | Score CVSS à partir duquel une faille est critique. |
| Failles : entrées du journal lues pour « Mes VM » | `operations.failles.createurs-entrees` | 20000 entrées | 1000 à 200000 | Entrées du journal d'audit (créations et suppressions de VM, les plus récentes) lues au plus pour retrouver les VM créées par la personne ; au-delà, les plus anciennes n'ont plus de créateur connu. |
| Failles : haute dès | `operations.failles.haute` | 7 | 0.1 à 10 | Score CVSS à partir duquel une faille est haute. |
| Failles : moyenne dès | `operations.failles.moyenne` | 4 | 0.1 à 10 | Score CVSS à partir duquel une faille est moyenne ; en dessous, basse. |
| Failles : lignes de la liste courte | `operations.failles.liste-courte` | 50 failles | 5 à 500 | Failles montrées au plus sous les attaques connues, dans la fiche VM et le rapport Failles ; toutes dans « Plus de détail ». |
| Failles : marge de la version conseillée | `operations.failles.marge` | 6 mois | 0 à 60 | « Que faire » conseille la plus ancienne version encore suivie au moins ce nombre de mois. |
| Failles : fin de support du système proche | `operations.failles.os-fin-proche` | 90 jours | 0 à 730 | Un système ou un logiciel dont le support cesse dans ce nombre de jours porte « fin de support dans N jours » (0 : jamais), partout (Failles, fiche VM, Inventaire). |
| Failles : fins de support locales | `operations.failles.os-dates` | `pfsense 2.4 fini; pfsense 2.5 fini; pfsense 2.6 fini; pfsense 2.7 fini; truenas-core 12.0 fini; truenas-core 13.0 fini; windows-client 7 2020-01-14; windows-client 8 2016-01-12; windows-client 8.1 2023-01-10; windows-client 10 2025-10-14` | 1000 caractères au plus | Fins de support des systèmes qu'endoflife.date ne suit pas (pfSense, TrueNAS CORE, Windows 7 à 10) : « produit branche date » ou « produit branche fini », séparés par « ; ». |
| Failles : support propre des paquets | `operations.failles.support-propre` | `php, mariadb, mysql, postgresql, nodejs, dotnet` | 400 caractères au plus | Logiciels dont la fin de support compte même installés par la distribution (sinon : « suit le système »), séparés par des virgules. |
| Failles : paquets ignorés | `operations.failles.ignores` | `linux-*, kernel, kernel-*` | 400 caractères au plus | Paquets dont les failles ne sont pas lues (« linux-* » : le noyau, suivi par Mises à jour), séparés par des virgules. |
| Failles : fiches lues par passage | `operations.failles.fiches` | 3000 failles | 100 à 50000 | Fiches de failles lues au plus à chaque passage (une fois lue, une fiche est gardée) ; le reste l'est au passage suivant. |
| Failles : fiches lues à la fois | `operations.failles.simultanees` | 8 failles | 1 à 32 | Fiches de failles demandées en même temps à OSV. |
| Docker : dossier des piles | `operations.docker.dossier` | `/opt/stacks` | 250 caractères au plus | Dossier des piles Compose proposé à la connexion d'un hôte Docker. |
| Docker : délai de connexion | `operations.docker.connexion` | 10 s | 2 à 120 | Délai de connexion SSH à un hôte Docker. |
| Docker : durée d'une action | `operations.docker.action` | 15 min | 1 à 120 | Durée maximale d'une action sur une pile ou un conteneur (mise à jour comprise). |
| Docker : hôtes lus à la fois | `operations.docker.simultanes` | 6 hôtes | 1 à 20 | Hôtes Docker lus en même temps par la page Docker. |
| Docker : relecture en fond | `operations.docker.lecture-fond` | 60 s | 15 à 3600 | Intervalle de relecture des hôtes Docker en fond : les pages Docker montrent la dernière lecture sans attendre SSH. |
| Docker : lignes des journaux | `operations.docker.journaux` | 200 lignes | 10 à 5000 | Dernières lignes montrées à l'ouverture des journaux d'une pile ou d'un conteneur. |
| Docker : taille d'un fichier | `operations.docker.fichier` | 256 Ko | 16 à 4096 | Taille maximale de compose.yaml ou de .env enregistrés depuis {app}. |
| Docker et SSH : taille d'une lecture | `operations.docker.lecture-max` | 4 Mo | 1 à 64 | Taille maximale lue par commande sur un hôte Docker ou un nœud en SSH (compose.yaml, .env, liste des conteneurs) ; au-delà, la lecture est coupée. |
| Docker : essai d'une interface web | `operations.docker.web-essai` | 2 s | 1 à 30 | Délai d'essai d'un port publié (https puis http) pour savoir s'il a une interface web à ouvrir. |
| Docker : relecture des interfaces web | `operations.docker.web-relecture` | 30 min | 1 à 1440 | Durée pendant laquelle le résultat de l'essai d'un port publié est gardé avant d'être refait. |
| Docker : taille d'une saisie | `operations.docker.message` | 64 Ko | 4 à 1024 | Taille maximale d'un message du navigateur vers le terminal d'un conteneur (collage) ; au-delà, la session est fermée. |
| Docker : adresses privées permises | `operations.docker.adresses-permises` | (vide) | 1000 caractères au plus | Noms d'hôte ou réseaux (CIDR) du réseau privé où lire le compose.yaml d'une nouvelle pile, séparés par des virgules. Vide : tout le réseau privé est refusé ; Internet reste permis. |
| Docker : délai de la recherche de mises à jour | `operations.docker.maj-delai` | 20 s | 2 à 120 | Délai accordé au registre pour répondre, par image, quand on cherche les mises à jour d'un hôte Docker (rien n'est tiré ni redémarré). |
| Maintenance : intervalle des vérifications | `maintenance.attente.intervalle` | 10 s | 1 à 120 | Temps entre deux relectures de l'état attendu pendant la maintenance d'un nœud. |
| Maintenance : délai d'arrêt du nœud | `maintenance.noeud.delai-arret` | 10 min | 1 à 60 | Temps laissé au nœud pour s'arrêter après la demande ; au-delà, l'étape échoue. |
| Maintenance : délai de retour du nœud | `maintenance.noeud.delai-retour` | 20 min | 2 à 120 | Temps laissé au nœud redémarré pour revenir dans le cluster. |
| Maintenance : intervalle des essais de retour | `maintenance.retour.intervalle-essai` | 5 s | 1 à 60 | Temps entre deux essais de ping ou de connexion au nœud redémarré. |
| Maintenance : délai d'un essai de retour | `maintenance.retour.delai-essai` | 2 s | 1 à 30 | Temps laissé à un ping ou à une connexion avant de le compter sans réponse. |
| Maintenance : attente de RAM pour un retour | `maintenance.retour.attente-ram` | 5 min | 0 à 60 | VM qui ne tient pas encore sur le nœud revenu (RAM pas encore libérée) : son retour est réessayé seul pendant ce délai, puis elle reste où elle est. 0 : aucun essai. |
| Maintenance : temps entre deux essais d'un retour | `maintenance.retour.reessai-ram` | 30 s | 5 à 600 | Temps entre deux relectures de la RAM du nœud pour une VM qui n'a pas encore pu revenir. |
| Maintenance : conseil sans ping | `maintenance.retour.conseil-ping` | 8 min | 1 à 120 | Temps sans réponse au ping, depuis le début du retour, avant de conseiller de vérifier l'alimentation et les câbles réseau du nœud. |
| Maintenance : conseil sans SSH | `maintenance.retour.conseil-ssh` | 3 min | 1 à 120 | Temps sans SSH après la réponse au ping avant de proposer l'IPMI du nœud. |
| Maintenance : conseil sans Proxmox | `maintenance.retour.conseil-proxmox` | 3 min | 1 à 120 | Temps sans les services Proxmox après le retour du SSH avant de proposer le shell du nœud. |
| Maintenance : essais sans réponse qui prouvent l'arrêt | `maintenance.arret.echecs-preuve` | 2 essais | 2 à 10 | Pings ou connexions de suite sans réponse qui prouvent qu'un nœud est arrêté ; une réponse remet le compte à zéro. |
| Maintenance : lignes lues du journal d'une tâche | `maintenance.tache.lignes-journal` | 500 lignes | 50 à 5000 | Lignes du journal d'une tâche Proxmox arrêtée relues pour savoir si la cible a été nettoyée. |
| Maintenance : intervalle des captures d'écran | `maintenance.ecran.intervalle` | 15 s | 5 à 300 | Temps entre deux captures de l'écran du serveur par son IPMI (iDRAC) pendant l'arrêt et le retour d'un nœud. |
| Nouveau nœud : retour arrière du réseau | `hotes.nouveau.reseau.retour` | 120 s | 30 à 900 | Sans « Garder » dans ce délai (ou si l'accès est perdu), le nouveau nœud revient seul à son ancienne configuration réseau. |
| Nouveau nœud : serveurs NTP par défaut | `hotes.nouveau.ntp` | `pool.ntp.org` | 200 caractères au plus | Serveurs NTP posés quand ceux des autres nœuds ne se lisent pas (séparés par des virgules). |
| Nouveau nœud : DNS par défaut | `hotes.nouveau.dns` | (vide) | 200 caractères au plus | Domaine de recherche puis un à trois serveurs DNS (« domaine,serveur,serveur »), posés quand aucun nœud n'a de DNS à copier. Vide : aucun DNS proposé. |
| Maintenance : délai pour retrouver Ceph sain | `maintenance.ceph.delai` | 30 min | 1 à 240 | Temps laissé à Ceph pour revenir active+clean avant de retirer noout. |
| Liens corosync : attente du quorum après chaque nœud | `maintenance.corosync.verification` | 30 s | 10 à 300 | Après le changement d'un lien corosync sur un nœud, temps laissé au quorum pour revenir comme avant ; au-delà, retour arrière automatique. |
| Réseau des nœuds : retour automatique | `noeuds.reseau.retour` | 90 s | 30 à 900 | Après « Appliquer » sur l'onglet Réseau d'un nœud, l'ancienne configuration revient seule au bout de ce délai, sauf « Garder ». |
| Scripts des serveurs : attente au démarrage | `noeuds.scripts-auto.delai` | 60 s | 0 à 3600 | Avec WILCO_SCRIPTS_AUTO=true dans le docker compose, {app} attend ce délai après son démarrage, puis met à jour les scripts des serveurs une fois. |
| Pare-feu : retour automatique | `parefeu.retour.secondes` | 60 s | 30 à 900 | Avant chaque modification du pare-feu, le nœud garde l'ancien et le remet seul au bout de ce délai, sauf si {app} le joint encore (8006 et 22). |
| Pare-feu : attente avant la vérification | `parefeu.retour.attente` | 15 s | 12 à 120 | Après une modification du pare-feu, {app} attend ce délai (Proxmox l'applique toutes les 10 s) puis vérifie qu'il joint encore chaque nœud. |
| Chiffrement des disques : relecture | `noeuds.chiffrement.cache` | 60 min | 1 à 1440 | Le chiffrement matériel (SED) de chaque disque, lu par la clé SSH, est gardé ce temps avant d'être relu. |
| Maintenance : intervalle de la garde quorum / Ceph | `maintenance.garde.intervalle` | 30 s | 1 à 600 | Intervalle de relecture du quorum et de Ceph par la garde. |
| Maintenance : attente maximale de la garde quorum / Ceph | `maintenance.garde.attente-max` | 1800 s | 0 à 14400 | Temps laissé au cluster pour revenir à la normale, puis la garde prévient et attend. 0 : aussitôt. |
| Maintenance : aggravations avant de demander | `maintenance.garde.aggravations` | 2 fois | 1 à 20 | Aggravations (santé, OSD, PG, objets) après lesquelles la garde cesse d'attendre. |
| Maintenance : lectures de Ceph avant de demander | `maintenance.ceph.lectures` | 3 lectures | 1 à 10 | Ceph illisible est relu ce nombre de fois ; ensuite, on vous demande. |
| Maintenance : intervalle des relectures de Ceph | `maintenance.ceph.relecture` | 20 s | 1 à 300 | Temps entre deux lectures de Ceph illisible. |
| Maintenance : demander à Ceph avant d'arrêter un nœud | `maintenance.ceph.arret-sur` | Activé | — | Avant un redémarrage ou un arrêt, la garde demande à Ceph si les OSD et le moniteur du nœud peuvent s'arrêter (ok-to-stop, par la clé SSH) ; un refus fait attendre comme un PG dégradé. Sans la clé, les contrôles habituels décident seuls. |
| Maintenance : passer le MDS actif à un secours | `maintenance.ceph.mds-bascule` | Activé | — | Avant un redémarrage ou un arrêt, le MDS actif du nœud passe la main à un MDS de secours (par la clé SSH) : CephFS ne se met pas en pause. Sans secours, la maintenance le dit et continue. |
| Zone par zone : nœuds redémarrés ensemble au plus | `maintenance.zone.noeuds-max` | 4 nœuds | 2 à 16 | Tout le cluster, « Zone par zone » : une zone qui a plus de nœuds est traitée en plusieurs fois. |
| Maintenance : attente d'une migration menée par la HA | `maintenance.ha.delai` | 30 min | 1 à 240 | Temps laissé à une migration menée par la HA avant que l'étape échoue. |
| Maintenance : essais d'une migration | `maintenance.migration.essais` | 3 essais | 2 à 10 | Une migration en échec est relancée, sauf refus certain (stockage, snapshot) ; ensuite, on vous demande. |
| Maintenance : attente de la VM après une migration | `maintenance.migration.verification` | 30 s | 0 à 600 | Après chaque migration d'une VM en marche, temps laissé à la VM pour être vue en marche sur son nouveau nœud ; au-delà, l'étape l'avertit et le bilan la nomme. 0 : un seul essai. |
| Maintenance : migrations à disques locaux en parallèle (max) | `maintenance.migration.disques-locaux-parallele` | 3 migrations | 1 à 8 | Au départ, autant de migrations à disques locaux en même temps ; un de moins à chaque échec dû à la charge, jusqu'à 1. |
| Maintenance : serveurs relus ensemble au test du cluster | `maintenance.test.serveurs-paralleles` | 4 serveurs | 1 à 16 | « Tester sans rien changer » sur tout le cluster : autant de serveurs relus en même temps (lectures seules). |
| Maintenance : VM nommées par raison | `maintenance.verifications.vm-nommees` | 3 VM | 1 à 50 | Noms de VM non migrables cités par raison dans l'assistant de maintenance ; « (+N) » compte les autres. |
| Maintenance : migrer les disques locaux jusqu'à | `maintenance.disques-locaux.migrer-jusqu-a` | 100 Go | 0 à 100000 | Tous les nœuds : une VM sur disque local est migrée par défaut jusqu'à ce total de disques locaux, laissée et éteinte au-delà. |
| Maintenance : débit estimé des disques locaux | `maintenance.disques-locaux.debit` | 100 Mo/s | 1 à 10000 | Débit retenu pour estimer la durée d'une migration avec ses disques locaux, affichée dans l'assistant de maintenance. |
| Maintenance : lignes du journal d'un paquet | `maintenance.paquets.journal-lignes` | 30 lignes | 5 à 200 | Lignes au plus de la dernière entrée du journal des changements d'un paquet, montrées d'un clic dans les mises à jour. |
| Maintenance : essais pour éteindre une VM | `maintenance.arret-vm.essais` | 3 essais | 2 à 10 | Arrêts propres, le dernier forcé ; la VM tourne encore, on vous demande de l'arrêter. |
| Maintenance : RAM au plus sur les nœuds qui reçoivent | `maintenance.ram.plafond` | 95 % | 50 à 100 | RAM utilisée au plus sur un nœud qui reçoit les VM d'une maintenance ou d'une évacuation ; peut dépasser le seuil de la Santé le temps des travaux, jamais le critique du datacenter. |
| Maintenance : RAM au-delà de laquelle on vous demande | `maintenance.ram.plafond-question` | 95 % | 50 à 100 | Une VM que le plan ne place pas est tentée quand vient son tour, sur la RAM relue : un nœud qui la tient sous ce plafond la reçoit ; sinon, on vous demande (sans réponse : la HA, ou le choix de la demande). |
| Maintenance : garde-fou de RAM, jamais dépassé | `maintenance.ram.garde-fou` | 99 % | 50 à 100 | Aucune migration d'une maintenance ne part si elle mettait le nœud d'arrivée au-delà, même sur « Essayer quand même » : {app} s'arrête avant, le dit dans l'étape et l'audit, et redemande pour cette VM. |
| Maintenance : attente d'une réponse par VM | `maintenance.question.attente` | 15 min | 1 à 1440 | Attente d'une réponse à la question posée pour une VM qui ne tient pas sous le plafond ; au-delà, le choix par défaut est retenu et audité (la HA, sinon le choix de la demande), aussi pour les VM suivantes. |
| Maintenance : âge maximal d'une reprise | `maintenance.reprise.delai` | 2 h | 1 à 72 | Une maintenance interrompue ne se reprend plus au-delà de ce délai, ni quand une maintenance plus récente a touché le même nœud. |
| Maintenance : sauvegarder l'hôte avant la mise à jour | `maintenance.sauvegarde-hote.actif` | Activé | — | Étape « Sauvegarder l'hôte » avant « Mettre à jour » : copie de la configuration du nœud vers le PBS, seulement s'il y a des paquets, si la sauvegarde de l'hôte est réglée et sans copie récente. Désactivé : l'étape n'est plus proposée. |
| Maintenance : copie de l'hôte assez récente | `maintenance.sauvegarde-hote.recente` | 24 h | 1 à 168 | Une copie de l'hôte plus récente que ce délai rend l'étape « Sauvegarder l'hôte » non nécessaire. |
| Maintenance : lectures gardées entre deux aperçus | `maintenance.apercu.garde` | 60 s | 0 à 600 | Contraintes de migration des VM gardées pour recalculer l'aperçu (nœud exclu) sans tout relire ; le lancement relit toujours. |
| Maintenance : durée maximale de la mise à jour | `maintenance.mise-a-jour.delai` | 60 min | 5 à 480 | Durée maximale de la mise à jour d'un nœud, puis action manuelle. |
| Purger les anciens noyaux avant la mise à jour | `maintenance.noyaux.purger` | Activé | — | Maintenance par la clé SSH : si /boot manque de place, les anciens noyaux sont purgés juste avant apt ; l'étape ne bloque jamais. |
| Maintenance : silence de la console avant arrêt | `maintenance.console.silence` | 600 s | 30 à 3600 | Console muette pendant ce temps : session fermée, étape en action manuelle. |
| Maintenance : délai de connexion SSH à un nœud | `maintenance.ssh.connexion` | 15 s | 3 à 120 | Délai de connexion de la clé SSH de maintenance à un nœud ; au-delà, l'étape passe en action manuelle. |
| Maintenance : keepalive SSH | `maintenance.ssh.keepalive` | 30 s | 0 à 600 | Signal envoyé au nœud pendant une longue commande SSH, pour qu'un pare-feu ne coupe pas. 0 : aucun. |
| Maintenance : attente de la maintenance HA | `maintenance.ssh.ha-delai` | 10 min | 1 à 120 | Délai pour voir l'agent HA du nœud dans son nouvel état après ha-manager ; sinon, action manuelle. |
| Certificats : attente du nouveau certificat | `maintenance.certificats.delai` | 5 min | 1 à 60 | Temps laissé à un nœud pour présenter son certificat renouvelé (interface rechargée) ; au-delà, l'étape échoue. |
| Certificats : renouveler à moins de | `maintenance.certificats.jours` | 30 jours | 1 à 30 | Cluster › Renouveler les certificats : seuls ceux qui expirent dans moins de ce nombre de jours sont renouvelés (au plus 30, seuil d'ACME). |
| Maintenance : projet Semaphore | `maintenance.semaphore.projet` | 0 | 0 à 1000000 | Projet Semaphore du template de mise à jour d'un nœud (0 : non proposé). |
| Maintenance : template Semaphore « mise à jour d'un nœud » | `maintenance.semaphore.template` | 0 | 0 à 1000000 | Template lancé pour mettre à jour un nœud (0 : non réglé). Le nom du nœud passe par la variable ci-dessous. |
| Maintenance : variable Semaphore du nœud | `maintenance.semaphore.variable` | `pve_node` | 64 caractères au plus | Variable extra (extra_vars) qui porte le nom du nœud. |
| Maintenance : programmation au plus tard | `maintenance.programmation.jours` | 30 jours | 1 à 365 | Jours à l'avance au plus pour programmer une maintenance ou une évacuation. |
| Maintenance : heure proposée pour « Plus tard » | `maintenance.programmation.heure` | 1 h | 0 à 23 | Heure de nuit proposée d'office pour programmer une maintenance ou une évacuation (la prochaine à venir). |
| Maintenance : vérification des programmations | `maintenance.programmation.intervalle` | 30 s | 10 à 600 | Temps entre deux recherches des maintenances programmées dont l'heure est venue. |
| Actions programmées : vérification des programmations | `planificateur.actions.intervalle` | 30 s | 10 à 600 | Temps entre deux recherches des programmations dont l'heure est venue. |
| Actions programmées : VM menées en même temps | `planificateur.actions.paralleles` | 4 VM | 1 à 32 | VM dont la suite d'actions avance en parallèle dans un même passage ; chaque VM enchaîne ses actions l'une après l'autre. |
| Actions programmées : retard toléré | `planificateur.actions.retard` | 30 min | 1 à 1440 | Passé ce délai après l'heure prévue (API arrêtée), le passage n'est pas lancé : il est noté refusé. |
| Actions programmées : historique des passages | `planificateur.actions.historique` | 90 jours | 7 à 3650 | Durée pendant laquelle les passages (lancés ou refusés) sont gardés pour l'agenda ; les plus anciens sont supprimés. |
| Actions programmées : actions par programmation | `planificateur.actions.max-actions` | 10 actions | 1 à 30 | Nombre maximal d'actions dans la suite d'une programmation. |
| Changer le CPU : VM changées en même temps | `outils.cpu-masse.paralleles` | 2 VM | 1 à 10 | VM dont le CPU est écrit (et la VM redémarrée si demandé) en parallèle dans un même lancement de l'outil. |
| Relancer par migration : attente de Ceph | `outils.qemu.attente-ceph` | 900 s | 0 à 7200 | Temps d'attente d'un Ceph sain (pas d'erreur, aucun PG inactif) avant chaque migration ; passé ce délai, la VM n'est pas migrée. |
| Relancer par migration : disques déplacés jusqu'à | `outils.qemu.petits-disques` | 10 Go | 0 à 100 | VM non migrable à chaud : ses disques Ceph sont déplacés sur un stockage temporaire puis remis si leur total ne dépasse pas cette taille (0 : jamais). |
| Libérer la RAM : VM à la fois par nœud | `outils.ram.paralleles` | 2 VM | 1 à 8 | VM d'un même nœud dont le ballon est gonflé en même temps dans un lancement de l'outil. |
| Libérer la RAM : niveau du vidage du cache | `outils.ram.vidage` | 1 | 1 à 3 | Valeur écrite dans /proc/sys/vm/drop_caches d'une VM Linux : 1 le cache de fichiers seul, 3 aussi les métadonnées (plus lent à reconstruire). |
| Libérer la RAM : marge gardée dans la VM | `outils.ram.marge` | 10 % | 0 à 50 | Part de la RAM utilisée dans la VM ajoutée à la cible du ballon (doublée pour Windows). |
| Libérer la RAM : marge minimale | `outils.ram.marge-min` | 512 Mo | 128 à 8192 | Marge gardée au moins dans chaque VM, quelle que soit sa taille. |
| Libérer la RAM : attente du ballon | `outils.ram.attente` | 60 s | 10 à 600 | Temps laissé au ballon pour atteindre sa cible avant d'être rendu ; sans mouvement dans ce délai, la VM est en échec et son ballon rendu. |
| Libérer la RAM : seuil par VM proposé | `outils.ram.seuil-vm` | 2 Go | 0 à 64 | VM cochées d'office dans l'analyse : celles qui ont au moins ce volume récupérable (réglable dans la fenêtre). |
| Libérer la RAM : seuil du bouton du nœud | `outils.ram.seuil-noeud` | 10 Go | 1 à 1024 | La tuile RAM de la page d'un nœud porte « Libérer » au-dessus de ce volume récupérable. |
| Libérer la RAM : part du prévu pour « faite » | `outils.ram.part-faite` | 80 % | 10 à 100 | Une VM qui rend moins que cette part du volume prévu est dite partielle, avec « Réessayer ». |
| Libérer la RAM : pilote du ballon muet | `outils.ram.pilote-muet` | 60 s | 10 à 3600 | Une VM dont le pilote du ballon n'a pas envoyé ses mesures depuis ce délai est ignorée à l'analyse (pilote absent ou muet). |
| Libérer la RAM : essais de l'agent au lancement | `outils.ram.agent-essais` | 3 | 1 à 10 | Fois où l'agent QEMU d'une VM est interrogé au lancement avant de la dire « agent absent ou muet » (un agent Windows lent répond souvent au 2e essai). |
| Libérer la RAM : pause entre deux essais de l'agent | `outils.ram.agent-pause` | 3 s | 1 à 30 | Temps laissé entre deux interrogations de l'agent QEMU au lancement. |
| Libérer la RAM : attente de la mesure du nœud | `outils.ram.mesure-noeud` | 60 s | 5 à 600 | Après le lancement, la RAM utilisée du nœud est relue jusqu'à ce qu'elle bouge, au plus ce délai ; « mesure en cours » s'affiche jusque-là. |
| Libérer la RAM : données des VM gardées | `outils.ram.faits-gardes` | 60 s | 0 à 600 | Temps pendant lequel l'analyse reprend les données lues d'une VM (configuration, ballon, agent) ; passé ce délai, la dernière analyse s'affiche aussitôt puis se relit ; le lancement relit toujours. 0 : relire à chaque ouverture. |
| Libérer la RAM : relecture du récupérable d'un nœud | `outils.ram.resume-noeud` | 120 s | 0 à 900 | Le récupérable affiché sur la tuile RAM d'un nœud (une lecture par VM) est servi aussitôt, puis relu en fond passé ce délai ; 0 : relu à chaque affichage. |
| Libérer la RAM : lectures de l'analyse en parallèle | `outils.ram.lectures-paralleles` | 16 VM | 1 à 32 | VM lues en même temps par l'analyse (configuration, ballon, agent) ; plus haut, l'ouverture est plus rapide mais charge davantage le nœud. |
| Actions programmées : VM par programmation | `planificateur.actions.max-vm` | 200 VM | 1 à 500 | Nombre maximal de VM visées par une programmation. |
| Actions programmées : attente d'un nœud démarré | `planificateur.actions.demarrage-noeud` | 15 min | 1 à 120 | Après « Démarrer le nœud », temps laissé au nœud pour revenir en ligne avant l'action suivante ; au-delà, la suite s'arrête. |
| Maintenance : retard maximal d'une programmation | `maintenance.programmation.retard-max` | 30 min | 1 à 1440 | Au-delà de ce retard (API arrêtée à l'heure dite…), la programmation n'est pas lancée : « heure dépassée ». |
| Maintenance : garder une programmation faite | `maintenance.programmation.faites-jours` | 30 jours | 1 à 365 | Une maintenance programmée déjà lancée reste « Faite » dans le Planificateur d'actions pendant ce délai, puis elle est effacée. |
| Optimisations : governor CPU proposé | `optimisations.governor.defaut` | performance | — | Governor CPU proposé pour chaque nœud et attendu par la Santé (« performance » : fréquence max). |
| Ceph : dépôt d'installation | `ceph.installation.depot` | Sans abonnement (no-subscription) | — | Dépôt de « pveceph install » pour l'outil Configurer Ceph. |
| Ceph : attente du choix sur noout | `ceph.pause.noout-question.attente` | 60 s | 10 à 600 | Fin de la maintenance Ceph avec un noout posé avant elle : attente d'un choix (garder ou retirer) ; au-delà, noout est gardé et l'audit le dit. |
| Ceph : durée maximale de l'installation | `ceph.installation.delai` | 30 min | 5 à 240 | Durée maximale de l'installation de Ceph sur un nœud, puis action manuelle. |
| Ceph : moniteurs et managers proposés | `ceph.moniteurs.nombre` | 3 nœuds | 1 à 7 | Moniteurs et managers cochés d'office par Configurer Ceph (ceux en place comptent). |
| Ceph : pool créé d'office | `ceph.pool.nom` | `ceph-vm` | 64 caractères au plus | Pool et stockage créés par Configurer Ceph quand le cluster n'en a aucun. |
| Ceph : attente avant de recréer un OSD | `ceph.osd.attente` | 2 h | 1 à 48 | Délai pour que Ceph vide un OSD sorti avant sa suppression ; au-delà, il est remis dans le cluster, intact. |
| Ceph : attente du retour d'un OSD | `ceph.osd.retour` | 300 s | 5 à 3600 | Délai pour qu'un OSD redémarré ou recréé revienne (up et in), puis l'étape échoue. |
| Ceph : masquage des événements passés | `ceph.evenements.duree-masquage` | 24 h | 1 à 168 | Durée de la sourdine posée par « Effacer les événements passés » (disque lent, réseau lent) ; Ceph réaffiche l'alerte plus tôt si elle s'aggrave. |
| Ceph : délai de lecture d'un nœud | `ceph.lecture.delai-noeud` | 8 s | 1 à 120 | Au-delà, un nœud qui ne répond pas à une lecture Ceph est passé (le suivant répond) et la partie non lue est signalée ; la page Ceph sert aussitôt sa dernière vue. |
| Ceph : lignes du journal | `ceph.journal.lignes` | 50 | 5 à 500 | Nombre de lignes du journal de Ceph montrées dans le bloc « Journal » de la page Ceph, les plus récentes d'abord (messages de débogage écartés). |
| Ceph : socle de « Configurer Ceph » gardé | `ceph.configurer.cache` | 120 s | 0 à 600 | Durée pendant laquelle l'état du socle Ceph (nœuds, rôles, disques libres) lu pour la page Ceph est repris sans relire Proxmox ; un job lancé depuis le relit aussitôt. 0 : toujours relire. |
| Ceph : attente des serveurs de métadonnées | `ceph.mds.attente` | 120 s | 5 à 3600 | Délai pour que les serveurs de métadonnées créés par « Nouveau CephFS » soient prêts ; au-delà, l'étape échoue et le dit (ils restent en place). |
| Ceph : attente entre deux pools répartis | `ceph.sites.attente-pool` | 24 h | 1 à 168 | Délai pour que Ceph redevienne propre (PG active+clean) après la répartition d'un pool entre sites, avant le suivant ; au-delà, l'étape échoue et les pools suivants restent tels quels. |
| Ceph : délai de prise d'une nouvelle règle | `ceph.sites.prise-regle` | 120 s | 10 à 3600 | Après la nouvelle règle d'un pool réparti entre sites, durée avant de croire Ceph propre s'il n'a encore rien déplacé ; des PG inactifs aussi longtemps arrêtent la répartition. |
| SDN : attente de chaque nœud après Appliquer | `sdn.application.attente` | 120 s | 10 à 3600 | Délai pour que chaque nœud ait appliqué ses zones SDN, puis l'étape échoue. |
| SDN : changements non appliqués signalés après | `sdn.sante.non-applique` | 24 h | 1 à 720 | Délai après lequel des changements SDN enregistrés mais pas appliqués passent en alerte dans la Santé. |
| SDN : IP libres sous lesquelles un sous-réseau passe en orange | `sdn.sous-reseaux.libres-seuil` | 10 % | 0 à 100 | Part d'adresses libres d'un sous-réseau (onglet Sous-réseaux) sous laquelle la colonne Libres passe en orange. |
| Stockage : attente de l'accès depuis chaque nœud | `stockage.ajout.attente` | 60 s | 5 à 900 | Délai pour qu'un stockage ajouté soit actif sur chaque nœud, puis le contrôle du nœud échoue. |
| Stockage : garde d'une clé de chiffrement générée | `stockage.ajout.cle` | 30 min | 5 à 1440 | Durée pendant laquelle la personne qui a ajouté le stockage peut recevoir de nouveau la clé si la réponse s'est perdue ; ensuite la clé est effacée du coffre. |
| Stockage : validité de l'aperçu d'une purge | `stockage.purge.apercu` | 15 min | 1 à 240 | Délai pendant lequel l'aperçu d'une purge peut être lancé ; ensuite la fenêtre doit être rouverte pour relire les sauvegardes. |
| Nouvelle VM : pas des vCPU | `operations.nouvelle-vm.pas-vcpu` | 2 vCPU | 1 à 16 | vCPU ajoutés ou retirés par les flèches + / − d'une VM (1 pour un LXC). |
| Nouvelle VM : RAM en un clic | `operations.nouvelle-vm.ram-choix` | `2,4,8,16,32,64,128` | 100 caractères au plus | Tailles de RAM proposées en pastilles pour une VM, en Go, séparées par des virgules (saisie libre à côté). |
| Nouveau LXC : RAM en un clic | `operations.nouveau-lxc.ram-choix` | `1,2,4,8,16,32` | 100 caractères au plus | Tailles de RAM proposées en pastilles pour un LXC, en Go, séparées par des virgules (saisie libre par 0,5 Go à côté). |
| Création : disques en plus, au plus | `operations.nouvelle-vm.disques-en-plus` | 4 disques | 0 à 12 | Disques de données ajoutés au premier dans la fenêtre de création. |
| Création : vCPU par cœur en orange | `operations.nouvelle-vm.vcpu-par-coeur-orange` | 3 × | 1 à 20 | Rapport vCPU attribués / cœurs réels d'un nœud qui passe en orange (×3 : trois vCPU par cœur). |
| Création : vCPU par cœur, anneau plein | `operations.nouvelle-vm.vcpu-par-coeur-plein` | 4 × | 1 à 20 | Rapport vCPU attribués / cœurs réels qui remplit l'anneau d'un nœud, en rouge. |
| Type de CPU : relecture des nœuds | `operations.nouvelle-vm.type-cpu-relecture` | 60 min | 1 à 1440 | Processeurs des nœuds gardés ce temps pour choisir le type de CPU d'une VM (meilleur commun à tous les nœuds). |
| VM d'un coup, au plus | `operations.nouvelle-vm.serie-max` | 10 VM | 1 à 50 | Nouvelle VM : nombre de VM créées en une fois (noms et IP suivants, une opération) ; à 1, une seule VM. |
| Nouveau disque : cache write back | `operations.nouveau-disque.write-back` | Activé | — | Coché d'office sur chaque nouveau disque (case « Avancé ») : écritures plus rapides ; si le nœud tombe, les dernières sont perdues. |
| Maintenance : sauvegardes en pause | `maintenance.sauvegardes.pause` | Activé | — | Les sauvegardes limitées au nœud qui doivent passer bientôt sont désactivées à « Préparer », réactivées à « Contrôler » ; celles de tout le cluster sont annoncées. |
| Maintenance : sauvegardes prévues dans les | `maintenance.sauvegardes.horizon` | 12 h | 1 à 72 | Une sauvegarde est mise en pause si son prochain passage tombe dans ce délai après le début de la maintenance. |
| Maintenance : essais pour retirer noout | `maintenance.noout.essais` | 3 essais | 1 à 10 | noout refusé au retrait (Ceph occupé au retour du nœud) : autant d'essais, espacés de plus en plus, avant l'action manuelle. |
| Maintenance : attente avant un nouvel essai de noout | `maintenance.noout.reessai` | 20 s | 5 à 600 | Attente avant le 2ᵉ essai de retrait de noout, doublée à chaque essai suivant. |
| Maintenance : attente du recalage de l'horloge | `maintenance.ceph.attente-horloge` | 5 min | 0 à 30 | Après le redémarrage, l'alerte Ceph MON_CLOCK_SKEW seule est attendue sans question pendant ce délai (l'horloge se cale en 1 à 2 min), puis la question est posée. 0 : question tout de suite. |
| Maintenance : attente d'une VM Windows avant de forcer | `maintenance.arret-vm.attente-windows` | 30 min | 0 à 180 | VM Windows toujours en marche avant l'arrêt forcé : elle peut installer des mises à jour ; attente jusqu'à ce délai qu'elle s'arrête seule. 0 : pas d'attente. |
| Maintenance : attente avant un nouvel essai de mise à jour | `maintenance.mise-a-jour.reessai` | 60 s | 5 à 1800 | Attente avant le 2ᵉ essai d'une mise à jour aux dépôts injoignables, doublée à chaque essai suivant. |
| Maintenance : essais d'une mise à jour aux dépôts injoignables | `maintenance.mise-a-jour.essais` | 3 essais | 1 à 10 | Dépôts injoignables (miroir, DNS) avant toute installation : la mise à jour est relancée autant de fois, espacées de plus en plus ; un paquet cassé n'est jamais relancé. |
| Maintenance : temps entre deux essais d'une programmation | `maintenance.programmation.reessai-pas` | 5 min | 1 à 60 | Temps entre deux essais d'une maintenance programmée refusée pour une raison passagère. |
| Maintenance : essais d'une programmation refusée | `maintenance.programmation.reessai-fenetre` | 60 min | 0 à 720 | À l'heure dite, un refus passager (sauvegarde en cours, autre maintenance) n'annule pas la programmation : nouvel essai pendant ce délai, refus ensuite. 0 : aucun essai. |
| Maintenance : durée prévue d'une programmation | `maintenance.programmation.duree` | 2 h | 1 à 12 | En programmant, une sauvegarde des VM du nœud qui passe dans ce délai après l'heure choisie est signalée, avec la première heure libre. |
| Maintenance : attente d'une sauvegarde avant migration | `maintenance.migration.attente-sauvegarde` | 30 min | 1 à 240 | Sauvegarde en cours sur le nœud aux vérifications de départ, ou VM verrouillée par une sauvegarde pendant l'évacuation : la maintenance attend sa fin (même cible) jusqu'à ce délai, puis poursuit. |
| Maintenance : relecture d'un refus passager | `maintenance.apercu.relecture` | 15 s | 5 à 300 | Assistant refusé par une sauvegarde en cours ou une autre maintenance : il se relit seul à ce rythme, « Lancer » s'active dès la fin. |
| IPMI : délai d'un appel | `operations.materiel.delai` | 20 s | 2 à 120 | Au-delà, l'IPMI (iDRAC, iLO, Redfish) est dit injoignable. |
| IPMI : essais d'une lecture | `operations.materiel.essais` | 2 essais | 1 à 5 | Lectures tentées avant de dire la carte injoignable ; une action (démarrage, mise à jour) n'est jamais refaite seule. |
| Matériel des nœuds : durée de garde | `operations.materiel.cache` | 60 min | 0 à 1440 | Rapport Charge et outil list_nodes de Claude : le matériel d'un nœud (processeur, mémoire, disques, KSM) est gardé ce temps avant d'être relu. 0 : toujours relu. |
| Rapport Charge : nœuds lus en même temps | `operations.materiel.noeuds-paralleles` | 4 nœuds | 1 à 16 | Nœuds dont le matériel et le KSM sont lus en même temps pour le rapport Charge. |
| Windows Defender : attente avant de relire l'état | `operations.defender.relecture-delai` | 5 s | 1 à 60 | Si l'agent QEMU ne répond pas à temps pendant le changement de la protection en temps réel, l'état est relu après ce délai pour savoir si le changement a bien été appliqué. |
| Windows Defender : relectures de l'état | `operations.defender.relecture-essais` | 3 relectures | 0 à 10 | Nombre de relectures de l'état après un délai de l'agent QEMU pendant le changement, avant de répondre que le délai a été trop long. 0 : aucune relecture. |
| Commande dans une VM : durée maximale | `operations.commande-vm.duree-max` | 60 s | 1 à 600 | Au-delà, la commande lancée dans une VM (fenêtre « Lancer une commande », ou outil MCP run_guest_command) est interrompue et rendue avec le code 124. |
| Commande dans une VM : taille maximale de la sortie | `operations.commande-vm.sortie-max` | 65536 octets | 1024 à 1048576 | Au-delà, la sortie de la commande est tronquée (avec la mention « tronquée ») ; le journal d'audit garde la commande et son code, jamais la sortie. |
| Commande dans une VM : longueur maximale | `operations.commande-vm.longueur-max` | 4096 octets | 16 à 8192 | Une commande plus longue est refusée sans rien lancer. |
| Modèles d'application : taille maximale d'un fichier | `operations.applications.fichier-max` | 1024 Mio | 1 à 10240 | Taille maximale d'un fichier envoyé sur le serveur pour un modèle d'application ; la VM le récupère par un lien à usage unique. |
| Modèles d'application : URL en http permises | `operations.applications.http-permis` | Désactivé | — | Permet une URL de téléchargement en http (sinon https seulement) ; une URL en http demande alors toujours son SHA-256. |
| Modèles d'application : durée du lien de téléchargement | `operations.applications.lien-duree` | 15 min | 1 à 240 | Durée de validité du lien à usage unique par lequel la VM récupère le fichier d'un modèle ; passé ce délai ou après un téléchargement, il ne sert plus. |
| Dernières erreurs d'une VM : nombre de lignes | `operations.commande-vm.erreurs-lignes` | 50 lignes | 1 à 500 | Nombre d'erreurs du journal lues par le bouton « Dernières erreurs » de la fiche d'une VM (journalctl -p err, ou journaux Système et Application de Windows). |
| Journaux : période par défaut | `operations.journaux.periode` | 24 heures | 1 à 168 | Période lue à l'ouverture de la page Journaux. |
| Journaux : période au plus | `operations.journaux.periode-max` | 168 heures | 1 à 720 | Au-delà, la période demandée est ramenée à cette durée. |
| Journaux : lignes lues par source | `operations.journaux.lignes` | 500 lignes | 50 à 5000 | Dernières lignes lues sur chaque nœud, VM ou conteneur ; les plus anciennes sont laissées. |
| Journaux : relecture des alertes sur motif | `operations.journaux.alertes-intervalle` | 300 s | 60 à 3600 | Intervalle entre deux relectures des nœuds par les alertes sur motif actives. |
| Journaux : seuil proposé d'une alerte | `operations.journaux.alertes-seuil` | 5 lignes | 1 à 1000 | Nombre de lignes proposé à la création d'une alerte sur motif. |
| Journaux : fenêtre proposée d'une alerte | `operations.journaux.alertes-fenetre` | 10 minutes | 1 à 1440 | Durée proposée à la création d'une alerte sur motif : le seuil doit être atteint dans cette fenêtre. |
| Journaux : délai d'une expression régulière | `operations.journaux.regex-delai` | 100 ms | 10 à 2000 | Temps laissé à une expression régulière pour tester une ligne ; au-delà, la ligne ne correspond pas. |
| Journaux : sources lues en même temps | `operations.journaux.lectures-paralleles` | 16 sources | 1 à 32 | Nombre de nœuds, VM et conteneurs lus à la fois ; les autres attendent leur tour. |
| Journaux : analyses en même temps | `operations.journaux.analyses-paralleles` | 0 analyses | 0 à 16 | Lectures dont les lignes sont analysées à la fois (découpe, niveau, filtre, motifs), pour tout le serveur ; les autres attendent leur tour sans occuper un fil de l'API. 0 : la moitié des cœurs du serveur (au moins 1). |
| Journaux : délai de lecture d'une source | `operations.journaux.delai-source` | 20 s | 5 à 120 | Au-delà, la source est notée « trop lente » et les autres s'affichent sans l'attendre. |
| Journaux : réutilisation d'une lecture des VM | `operations.journaux.reutilisation` | 120 s | 0 à 600 | Un filtre (niveau, recherche, barre) relit dans ce délai les lignes déjà lues des nœuds, VM et conteneurs sans relancer de commande ; « Actualiser » relit tout. 0 = jamais. |
| Journaux : une ligne d'audit de lecture par source | `operations.journaux.audit-lecture` | 60 minutes | 0 à 1440 | Une même personne qui relit la même VM ou le même conteneur dans la page Journaux n'écrit qu'une ligne d'audit dans ce délai ; un échec est toujours écrit. 0 = une ligne à chaque lecture. |
| Journaux : dernière lecture montrée à l'ouverture | `operations.journaux.garde-ouverture` | 900 s | 0 à 3600 | À l'ouverture, les lignes lues dans ce délai s'affichent aussitôt avec leur heure de lecture, le temps de tout relire. 0 = jamais. |
| IPMI : certificat interne accepté | `operations.materiel.certificat-interne` | Activé | — | Les IPMI ont presque toujours un certificat autosigné. Désactivé : seul un certificat reconnu par le système est accepté. |
| Mise à jour d'un firmware : catalogue | `operations.materiel.firmwares` | (vide) | 2000 caractères au plus | Une ligne par firmware : texte cherché dans son nom, dernière version et, pour le mettre à jour, adresse http(s) de l'image, séparés par une barre verticale. |
| Mise à jour d'un firmware : intervalle de relecture | `operations.materiel.intervalle` | 10 s | 1 à 300 | Intervalle entre deux lectures de la tâche de la carte pendant une mise à jour. |
| Mise à jour d'un firmware : durée maximale | `operations.materiel.duree-max` | 60 min | 5 à 240 | Au-delà, l'étape échoue (la carte peut encore finir seule : relire le matériel). |
| Mise à jour d'un firmware : redémarrage, durée maximale | `operations.materiel.redemarrage-max` | 30 min | 5 à 120 | Attente des mises à jour appliquées au redémarrage du nœud (BIOS), au-delà de quoi l'étape échoue. |
| IPMI : entrées du journal lues | `operations.materiel.journal-entrees` | 10 entrées | 1 à 100 | Dernières entrées du journal d'événements de la carte montrées par « Journal de la carte ». |
| IPMI : lectures en parallèle | `operations.materiel.lectures-paralleles` | 4 lectures | 1 à 16 | Firmwares de l'inventaire lus en même temps sur une carte. |
| Matériel d'un nœud : lectures en parallèle | `operations.materiel.specs-lectures-paralleles` | 8 lectures | 1 à 32 | Barrettes de mémoire et disques d'un nœud lus en même temps sur son IPMI (Redfish). |
| Suppression : attente de l'arrêt propre | `operations.suppression.arret-propre` | 30 s | 5 à 600 | Temps laissé à une VM en marche pour s'éteindre proprement avant sa suppression ; au-delà, l'arrêt est forcé. |
| Machine sans repère stable : délai du geste | `operations.identite.sans-repere` | 120 s | 10 à 3600 | Une VM ou un conteneur sans repère stable (ni MAC, ni uuid, ni date de création) ne subit un geste confirmé (suppression, restauration, geste groupé) que dans ce délai après la confirmation, et seulement si rien n'a recréé ou restauré son n° entre-temps. |
| Historique des tâches d'un n° : lignes par nœud | `operations.identite.historique-lignes` | 500 lignes | 50 à 5000 | Lignes lues au plus par nœud dans l'historique des tâches d'un n° de VM, pour vérifier qu'il n'a pas été recréé depuis la confirmation ; un lot plein compte comme tronqué, donc sans preuve, et le geste est refusé. |
| Historique des tâches d'un n° : marge avant la confirmation | `operations.identite.historique-marge` | 300 s | 0 à 3600 | Marge prise avant l'heure de la confirmation pour lire l'historique des tâches (horloges de l'application et de Proxmox décalées) ; plus grande, elle est plus sûre mais lit plus de lignes. |
| Suppression : essais d'arrêt forcé | `operations.suppression.essais-arret` | 3 essais | 1 à 10 | Essais d'arrêt forcé d'une VM en marche avant d'abandonner sa suppression (verrou, tâche en échec). |
| Suppression : pause entre deux essais d'arrêt | `operations.suppression.pause-essais-arret` | 5 s | 0 à 120 | Temps laissé à Proxmox entre deux essais d'arrêt forcé d'une VM à supprimer. |
| Paquets : suppression du snapshot d'avant | `operations.paquets.snapshot.suppression` | Manuel | — | Choix d'office de « Supprimer automatiquement après » dans la fenêtre des mises à jour : à la main, tout de suite si l'agent QEMU confirme que tout va bien (0 min), après une heure, un jour ou sept jours. |
| Paquets : suppressions de snapshots regardées toutes les | `operations.paquets.snapshot.verification` | 60 s | 10 à 3600 | Intervalle de la recherche des snapshots d'avant mise à jour dont l'heure de suppression automatique est venue. |
| Montée de version : place libre sur / | `operations.paquets.montee.place` | 2048 Mo | 512 à 102400 | Place libre au moins sur la racine d'une VM Debian avant sa montée de version majeure ; en dessous, « Lancer » est grisé. |
| Montée de version : place libre sur /boot | `operations.paquets.montee.boot` | 100 Mo | 20 à 2048 | Place libre au moins sur /boot (quand c'est une partition à part) avant la montée de version : le nouveau noyau doit y tenir. |
| Montée de version : validité de « Valider » | `maintenance.montee.validite` | 30 min | 5 à 240 | Durée pendant laquelle « Valider » d'un nœud permet « Lancer » la montée de version majeure ; au-delà, « Valider » est à refaire. |
| Montée de version : attente d'apt | `maintenance.montee.duree` | 120 min | 20 à 600 | Attente au plus de la montée de version majeure d'un nœud (dist-upgrade) ; au-delà, l'étape demande une action à la main (apt n'est jamais coupé). |
| Failles : délai du traqueur Debian | `operations.failles.debian-delai` | 180 s | 10 à 900 | Attente du fichier du traqueur Debian (≈ 90 Mo) ; au-delà, la dernière lecture est gardée, datée. |
| Failles : site du traqueur Debian | `operations.failles.debian-site` | `https://security-tracker.debian.org/tracker` | 200 caractères au plus | Adresse du traqueur ouvert par le lien « Debian » d'une faille. |
| Failles : taille du traqueur Debian | `operations.failles.debian-taille` | 400 Mo | 50 à 2000 | Taille au plus du fichier du traqueur Debian ; au-delà, il n'est pas lu. |
| Failles : traqueur Debian | `operations.failles.debian` | `https://security-tracker.debian.org/tracker` | 200 caractères au plus | Adresse du traqueur de sécurité Debian (gratuit, sans clé), lu chaque nuit : failles sans correctif publié, mineures ou non concernées ; vide : pas lu. |
| Failles : hôtes internes permis | `operations.failles.hotes-internes` | `fake-services` | 200 caractères au plus | Noms d'hôtes des bases joints même sur une adresse refusée aux sorties (boucle, lien local), séparés par des virgules ; tout autre nom de ce genre est refusé. |
| Failles : revue d'une sourdine | `operations.failles.sourdine` | 90 jours | 1 à 365 | Date de revue proposée d'une faille ou d'un paquet mis en sourdine ; passé la revue, la faille revient dans le compte. |
| Failles : sourdine au plus | `operations.failles.sourdine-max` | 365 jours | 1 à 1825 | Date de revue la plus lointaine d'une mise en sourdine. |
| Ceph : attente du quorum avant un déblocage | `ceph.depannage.quorum` | 120 s | 5 à 3600 | Délai pour que les moniteurs retrouvent leur quorum avant de relancer un OSD bloqué ; au-delà, l'étape échoue et le dit. |
| Ceph : suivi de la reconstruction après un déblocage | `ceph.depannage.reconstruction` | 30 min | 1 à 720 | Durée pendant laquelle l'opération suit la reconstruction (% dégradé) jusqu'à HEALTH_OK ; au-delà, elle s'arrête et Ceph continue seul. |

### Tâches et opérations

Ce groupe fixe comment {app} suit une tâche, ce que montrent la page Tâches et le bandeau, et combien de temps l'historique est gardé ([Tâches et audit](taches-audit.md)).

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Lignes lues du journal d'une tâche | `taches.journal.lignes` | 5000 lignes | 100 à 100000 | Lignes au plus lues du journal d'une tâche (le début) ; « pvenode task log » sur le nœud donne tout. |
| Suivi des tâches lancées par l'application | `taches.suivi.intervalle` | 1500 ms | 100 à 10000 | Intervalle de relecture des tâches lancées depuis l'application. **Redémarrage requis.** |
| Suivi des tâches : attente d'une lecture | `taches.suivi.lecture-max` | 20 s | 2 à 300 | Temps laissé à un nœud pour donner l'état d'une tâche suivie ; au-delà, la lecture compte comme ratée et le tour passe aux autres tâches. |
| Tâches lancées ailleurs : relecture | `taches.direct.intervalle` | 3 s | 1 à 600 | Intervalle de relecture des tâches en cours de chaque datacenter (lancées dans Proxmox, par la HA ou une sauvegarde programmée) : une tâche apparaît dans le bandeau et la page Tâches au plus tard à l'intervalle suivant, sa fin aussi. |
| Tâches lancées ailleurs : relecture au calme | `taches.direct.intervalle.calme` | 30 s | 1 à 3600 | Intervalle de relecture quand rien n'a changé depuis plusieurs tours ; le premier changement repasse à l'intervalle normal. Personne de connecté : rien n'est relu. |
| Tâches lancées ailleurs : tours sans changement avant le calme | `taches.direct.tours.calmes` | 10 tours | 1 à 1000 | Relectures d'affilée sans tâche apparue ni finie avant de passer à l'intervalle « au calme ». |
| Tâches lancées ailleurs : statut illisible | `taches.direct.statut.essais` | 5 tours | 1 à 100 | Tours où le statut d'une tâche sortie de la liste reste illisible (nœud éteint, redémarré) avant de la terminer « issue inconnue » au bandeau. |
| Lectures en échec avant d'abandonner le suivi d'une tâche | `taches.suivi.echecs` | 200 lectures | 10 à 10000 | Lectures en échec d'affilée avant « suivi interrompu » (un nœud muet, lui, est attendu). |
| Tâches terminées gardées en mémoire | `taches.suivi.terminees` | 200 tâches | 20 à 5000 | Tâches finies de l'application gardées par l'API (bandeau, colonne « par »). |
| Migration HA : durée maximale | `taches.ha.duree-max` | 60 min | 5 à 1440 | Durée maximale du suivi d'une migration HA. |
| Migration HA : délai avant « refusée » | `taches.ha.refus` | 3 min | 1 à 60 | Sans signe de migration passé ce délai, la HA est réputée avoir refusé et l'étape échoue. |
| Migration HA : attente de la vraie migration dans le journal | `taches.ha.journal-attente` | 2 min | 1 à 60 | Le journal d'une demande de migration à la HA attend la vraie migration (« En attente du gestionnaire HA ») ; passé ce délai, un message dit que rien n'a démarré. |
| Tâches listées par la page Tâches | `taches.liste.max` | 300 tâches | 20 à 20000 | Tâches terminées chargées à la fois par la page Tâches ; « Voir les plus anciennes » charge les suivantes. Celles en cours sont toutes montrées, en tête. |
| Rafraîchissement de la page Tâches | `taches.liste.rafraichissement` | 20 s | 5 à 600 | Intervalle de relecture de l'onglet Tâches. |
| Page Tâches : attente après un changement de statut | `taches.liste.delai-changement` | 1000 ms | 100 à 10000 | Attente après le dernier changement de statut d'une tâche avant de relire la page ; plusieurs changements rapprochés ne font qu'une relecture. |
| Rafraîchissement du journal d'une tâche en cours | `taches.journal.rafraichissement` | 2 s | 1 à 60 | Intervalle de relecture du journal d'une tâche en cours à l'écran. |
| Sortie d'une mise à jour en cours : lignes montrées | `taches.sortie.lignes` | 8 lignes | 5 à 30 | Dernières lignes de la sortie d'une mise à jour (nœud, paquets d'une VM) montrées d'office ; « Tout afficher » donne le reste. |
| Bandeau des tâches : tâches gardées | `taches.bandeau.max` | 30 tâches | 5 à 200 | Tâches gardées par le bandeau d'une page ouverte, les plus récentes d'abord. |
| Bandeau des tâches : tâches finies reprises au chargement | `taches.bandeau.recentes` | 10 min | 0 à 1440 | Au chargement d'une page, le bandeau reprend les tâches finies depuis moins de ce temps. |
| Tâche en cours : « plus longue que d'habitude » à partir de | `taches.longue.pourcentage` | 150 % | 100 à 1000 | Une tâche en cours est signalée en orange quand sa durée dépasse ce pourcentage de la médiane des mêmes tâches (même type, même cible) terminées OK, d'après les tâches chargées. |
| Tâche « plus longue que d'habitude » : tâches de référence | `taches.longue.references` | 3 tâches | 1 à 50 | Nombre minimal de tâches terminées OK (même type, même cible) pour calculer la médiane ; en dessous, aucune tâche n'est signalée comme plus longue. |
| Bandeau des tâches : lignes affichées | `taches.bandeau.lignes` | 8 lignes | 1 à 50 | Lignes montrées dans le bandeau des tâches. |
| Liens d'une opération : cibles nommées | `taches.chemin.cibles` | 3 cibles | 1 à 20 | VM (ou autres cibles) nommées dans les liens d'une opération (page, bandeau, menu des tâches) ; au-delà : « et N autres ». |
| Menu Opérations : terminées montrées | `taches.operations.terminees` | 10 opérations | 1 à 50 | Opérations terminées montrées sous celles en cours, dans le menu Opérations de l'en-tête. |
| Menu Opérations : action groupée | `taches.operations.regroupement` | 10 s | 0 à 120 | Tâches de même type lancées sur un datacenter à moins de ce délai l'une de l'autre : une seule ligne (action sur plusieurs VM) ; 0 : jamais. |
| Menu Opérations : tâches lancées hors de l'application | `taches.operations.dehors` | 10 tâches | 0 à 50 | Tâches lancées hors de l'application (interface de Proxmox, HA, sauvegarde programmée) montrées sous les opérations de la personne, dans le menu Opérations de l'en-tête : celles en cours d'abord, puis les plus récentes ; 0 : aucune. |
| Bandeau des tâches : repli en pastille | `taches.bandeau.repli` | 5 s | 0 à 600 | Délai avant que le bandeau, déplié par un lancement ou une fin, se replie en pastille ; jamais après un échec ; 0 : aussitôt. |
| Inventaire relu après une tâche | `taches.inventaire.relecture` | 12 s | 0 à 120 | Seconde lecture de l'inventaire après la fin d'une tâche (Proxmox montre le nouvel état quelques secondes plus tard) ; 0 : jamais. |
| Tâches reprises au démarrage | `taches.reprise.jours` | 2 jours | 1 à 30 | Tâches de l'application encore « en cours » au démarrage, de moins de ce nombre de jours : suivies à nouveau jusqu'à leur fin. |
| Historique des tâches : durée gardée | `taches.archive.jours` | 0 jours | 0 à 36500 | Tâches Proxmox terminées gardées par l'application (page Tâches, onglet Tâches d'une VM, même supprimée) ; 0 : toutes, sans limite. |
| Historique des tâches : collecte | `taches.archive.intervalle` | 5 min | 1 à 1440 | Intervalle de lecture des tâches de chaque nœud et de chaque PBS ; la première lecture remonte aussi loin que Proxmox le permet. |
| Historique des tâches : tâches lues par appel | `taches.archive.tranche` | 500 tâches | 50 à 5000 | Tâches demandées à Proxmox par appel pendant la collecte. |
| Lectures de fond : pause minimale | `taches.lecture-fond.pause-min` | 5 s | 1 à 300 | Pause au moins laissée après une lecture de fond (inventaire, réseau, rapports, PBS, Docker, planificateur) avant la suivante, même si elle a duré plus que son intervalle. |
| Durée maximale d'une étape d'opération | `jobs.etape.duree-max` | 6 h | 1 à 48 | Au-delà, l'étape est notée en échec (la tâche Proxmox continue). Une action manuelle n'est pas concernée. |
| Lignes gardées de la sortie d'une étape | `jobs.sortie.lignes-max` | 20000 lignes | 1000 à 200000 | Dernières lignes gardées de la sortie technique d'une étape (mise à jour de nœud, tâche Semaphore). |
| Prévenir le demandeur d'une action manuelle par e-mail | `jobs.action-manuelle.notifier` | Activé | — | E-mail au demandeur quand une opération attend une action manuelle ou une décision. |
| Attente maximale d'une personne | `jobs.attente.duree-max` | 24 h | 1 à 168 | Attente maximale d'une opération sur une action manuelle, puis elle est interrompue. |
| Opérations terminées gardées en mémoire | `jobs.recents.max` | 50 opérations | 10 à 1000 | Opérations récentes gardées en mémoire ; une opération en cours n'est jamais retirée. |
| Conservation de l'historique des opérations | `jobs.historique.retention` | 90 jours | 0 à 36500 | Jours de conservation d'une opération terminée dans l'historique. 0 : tout garder. |
| Conservation des envois (e-mails, Teams, webhooks) | `historique.envois.retention` | 90 jours | 0 à 36500 | Jours de conservation d'un envoi dans l'historique des intégrations. 0 : tout garder. |
| Conservation des évacuations revenues | `historique.evacuations.retention` | 90 jours | 0 à 36500 | Jours de conservation d'une VM évacuée par une maintenance, après son retour. Une VM pas encore revenue est toujours gardée. 0 : tout garder. |
| Conservation des tests de restauration | `historique.tests-restauration.retention` | 365 jours | 0 à 36500 | Jours de conservation d'un test de restauration PBS fini et nettoyé. 0 : tout garder. |
| Conservation des demandes d'armement des clés | `historique.armement-jetons.retention` | 90 jours | 0 à 36500 | Jours de conservation d'une demande d'armement d'une clé API/MCP, après sa fin (refus, expiration, fin de l'accord). 0 : tout garder. |
| Conservation des envois du mail de rapport | `historique.mail-rapport.retention` | 365 jours | 0 à 36500 | Jours de conservation d'un envoi programmé du mail de rapport ; le dernier est toujours gardé (« Ce qui a changé »). 0 : tout garder. |
| Prévenir d'une opération coupée | `jobs.coupe.notifier` | Activé | — | E-mail au demandeur quand un redémarrage de l'application coupe son opération, comme une fin en échec. |

### Connexion à Proxmox

Si un datacenter ou un PBS répond lentement, commencez ici. Ce groupe règle les délais d'appel, les URL de secours ([Datacenters et nœuds](datacenters.md)) et les pastilles de l'en-tête ([Navigation](navigation.md#connexion-aux-infrastructures)).

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Délai d'un appel à Proxmox | `proxmox.delai.appel` | 20 s | 5 à 300 | Temps de réponse laissé à un datacenter ou un PBS pour un appel ordinaire. |
| Délai d'un datacenter avant de le dire lent | `proxmox.delai.lent` | 10 s | 1 à 300 | Lectures de plusieurs datacenters à la fois (accueil, Inventaire, rapports, MCP) : au-delà, le datacenter est dit « lent, non lu » et les autres s'affichent sans l'attendre. Une écriture n'est jamais coupée. |
| Appel à Proxmox noté lent | `proxmox.journal.appel-lent` | 5 s | 1 à 300 | Au-delà, l'appel (chemin, nœud d'entrée, durée) est écrit en avertissement dans le journal de l'API. |
| Délai du test de connexion | `proxmox.delai.test` | 15 s | 2 à 120 | Temps laissé au bouton Tester d'un datacenter ou d'un PBS. |
| Ajout d'un Proxmox : autre {app} actif | `proxmox.ajout.autre-wilco` | 24 h | 1 à 720 | Un autre {app} y a agi depuis moins de temps : l'ajout demande une confirmation. Au-delà, un avertissement. |
| Droits du jeton : délai d'une lecture | `proxmox.droits.delai` | 6 s | 2 à 60 | Temps laissé à chaque lecture de « Vérifier les droits » ; au-delà, le droit est affiché « Non vérifié » sans bloquer les autres. |
| Droits du jeton : lectures en parallèle | `proxmox.droits.lectures-paralleles` | 4 lectures | 1 à 16 | Chemins lus en même temps par « Vérifier les droits » (quelques processus seulement répondent sur un nœud Proxmox). |
| Droits du jeton : chemins profonds lus | `proxmox.droits.chemins-max` | 40 chemins | 0 à 500 | Chemins plus profonds que les nœuds et stockages (VM, zones SDN, pools) où une ACL existe, lus par « Vérifier les droits ». |
| Délai d'ouverture d'une connexion | `proxmox.connexion.delai` | 10 s | 1 à 60 | Temps laissé à un nœud pour accepter une connexion. **Redémarrage requis.** |
| Délai d'ouverture d'une connexion (avec URL de secours) | `proxmox.connexion.delai-secours` | 5 s | 1 à 60 | Avec des URL de secours : délai de connexion avant de passer au nœud suivant. **Redémarrage requis.** |
| Nœud d'entrée en panne mis à l'écart | `proxmox.secours.mise-a-l-ecart` | 30 s | 5 à 3600 | Durée pendant laquelle une URL qui refuse la connexion n'est plus essayée (sauf si toutes le sont). |
| Retour à l'URL principale | `proxmox.secours.retour-principale` | 120 s | 10 à 3600 | Intervalle auquel l'URL principale est retentée quand une URL de secours sert. |
| Inventaire d'un datacenter gardé | `proxmox.cache.ressources` | 4 s | 1 à 60 | Réutilisation de l'inventaire d'un datacenter entre pages ; toute modification le relit. |
| Attente d'un inventaire relu | `proxmox.cache.patience` | 2 s | 1 à 20 | Une page attend la relecture de l'inventaire au plus ce délai, puis affiche le précédent pendant qu'elle continue ; une modification attend toujours le frais. |
| Lecture d'avance gardée | `proxmox.avance.fenetre` | 30 s | 0 à 300 | Ce qu'une page lit d'avance pour le clic suivant (fiche d'une VM, d'un datacenter, d'un nœud) sert pendant ce délai, une seule fois ; toute modification l'oublie. 0 : rien n'est lu d'avance. |
| Lectures d'avance à la fois par datacenter | `proxmox.avance.paralleles` | 2 | 1 à 10 | Nombre de fiches lues d'avance en même temps sur un même datacenter. |
| Fiches lues d'avance par page | `proxmox.avance.elements` | 20 | 1 à 100 | Nombre maximal de VM, de datacenters ou de nœuds visibles lus d'avance pour une page. |
| Lectures d'avance à la fois par onglet | `proxmox.avance.par-onglet` | 2 | 1 à 10 | Demandes de lecture d'avance envoyées en même temps par un onglet ouvert. |
| État du cluster et de Ceph gardé | `proxmox.cache.etat-cluster` | 30 s | 1 à 600 | Durée de réutilisation de l'état du cluster, de sa version et de Ceph (dashboard, Datacenters, Ceph). |
| Réseaux SDN gardés | `proxmox.cache.reseaux-sdn` | 60 s | 1 à 600 | Durée de réutilisation des VNets SDN proposés pour la carte réseau d'une VM. |
| Vérification de la connexion (ping) | `proxmox.ping.intervalle` | 30 s | 10 à 600 | Intervalle de vérification de chaque datacenter et PBS (GET /version, puis cluster ou datastores). |
| Ping jugé lent | `proxmox.ping.latence-lente` | 1000 ms | 0 à 60000 | Au-delà de ce temps de réponse, la pastille passe en orange (« lent : 1450 ms »). 0 : latence ignorée. |
| Échecs avant « injoignable » | `proxmox.ping.echecs` | 2 vérifications | 1 à 10 | Échecs d'affilée avant la pastille rouge (un échec isolé : orange). |
| Période du ping moyen | `proxmox.ping.moyenne` | 5 min | 1 à 60 | Période du ping moyen montré au survol d'une pastille. |
| Période du ping maximum | `proxmox.ping.max-heures` | 24 h | 1 à 168 | Période du ping maximum montré au survol d'une pastille (un relevé par minute). |
| Vérifications regardées pour les pertes | `proxmox.ping.pertes-fenetre` | 10 vérifications | 2 à 100 | Dernières vérifications sur lesquelles les échecs sont comptés (10 toutes les 30 s = 5 minutes). |
| Pertes avant « intermittent » | `proxmox.ping.pertes-seuil` | 2 échecs | 0 à 100 | Échecs isolés (sur 10) qui passent une infrastructure en orange. 0 : ignorés. |
| Décalage d'horloge toléré | `proxmox.ping.horloge` | 30 s | 0 à 3600 | Écart d'horloge toléré avec l'application ; au-delà, pastille orange. 0 : non vérifié. |
| Attente du nouveau certificat d'un nœud | `proxmox.certificat.attente` | 20 s | 5 à 120 | Après l'import d'un certificat sur le nœud dont l'empreinte est épinglée : temps laissé au nœud pour le servir avant de réépingler. |

### Sécurité

Ce groupe protège l'accès et les gestes sensibles : armement ([Sécurité](securite.md)), console des VM, [droits](droits.md), [journal d'audit](taches-audit.md) et débit de l'API. La connexion et l'adresse de l'application se règlent dans deux cartes, décrites sous le tableau.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Connecteurs d'autres sites : écoute ouverte | `securite.tunnel.ouvert` | Désactivé | — | Ouvre l'écoute (port 7424) où se branchent les connecteurs installés sur d'autres sites. Fermée : seuls les Proxmox joignables d'ici sont lus. **Redémarrage requis.** |
| Connecteurs d'autres sites : adresse du tunnel | `securite.tunnel.adresse` | (vide) | 300 caractères au plus | Adresse que les connecteurs distants joignent (wss://hôte:7424/tunnel) ; déduite de l'adresse de l'application. **Redémarrage requis.** |
| Adresse de l'application | `securite.adresse-application` | (vide) | 200 caractères au plus | Adresse HTTPS où l'équipe ouvre {app} (https://wilco.example.com) : liens des mails et adresses de retour des connexions ; vide : PUBLIC_URL du serveur. |
| Durée de l'armement d'un datacenter de production | `securite.armement.duree` | 30 min | 1 à 480 | Durée d'un armement, prolongée tant qu'une opération de la personne tourne. |
| Durée maximale de l'armement d'un job | `securite.armement.job-duree-max` | 24 h | 1 à 72 | Une opération lancée armée finit sans réarmer, dans cette limite comptée depuis son lancement. |
| Code à recopier pour armer | `securite.armement.code` | Activé | — | Code à 4 chiffres à recopier pour armer la production. Désactivé : un simple clic. |
| Validité du code d'armement | `securite.armement.code-validite` | 120 s | 30 à 900 | Temps pour recopier le code ; au-delà, ou après trop d'erreurs, un nouveau code s'affiche. |
| Erreurs permises sur le code d'armement | `securite.armement.code-essais` | 3 essais | 1 à 10 | Codes faux acceptés avant qu'un nouveau code soit tiré. |
| Codes d'armement faux par clé et par jour | `securite.armement.code-essais-jour` | 10 essais | 1 à 100 | Codes faux acceptés sur 24 h pour une même clé MCP, même si un bon code est saisi entre-temps ; au-delà, seul le lien de la demande arme. |
| Mémoire des droits effectifs | `securite.droits.cache` | 30 s | 1 à 600 | Mémoire des droits calculés d'une personne (groupes venus du fournisseur). |
| Validité d'une demande de retrait d'admin | `securite.droits.retrait-admin` | 24 h | 1 à 168 | Temps laissé à un autre admin pour confirmer le retrait d'un rôle d'admin ; au-delà, la demande expire et le rôle reste. Une demande d'accès n'expire pas : seul le lien de son mail cesse de servir. |
| VM lues par l'assistant des droits | `securite.droits.assistant-vm` | 40 | 1 à 500 | Nombre de VM d'un pool dont l'assistant « Donner des droits » lit la configuration (stockages, réseaux, ISO) pour proposer ce qu'il lui faut ; au-delà, les autres sont ignorées. |
| Objets montrés par la recherche | `securite.droits.objets-recherche` | 200 | 20 à 2000 | Droits › Objets : objets montrés au plus par une recherche du sélecteur ; au-delà, préciser le nom ou la nature. |
| Objets d'un datacenter gardés | `securite.droits.objets-cache` | 60 s | 0 à 600 | Droits › Objets : objets d'un datacenter (VM, pools, stockages, nœuds, ISO, réseaux) relus au plus une fois pendant ce temps pour marquer un membre « introuvable ». |
| VM changées de pool : alerte gardée | `securite.droits.perimetre-jours` | 7 jours | 1 à 90 | Santé et cloche : jours pendant lesquels une VM passée d'un pool à un autre, qui retire l'accès à des personnes ou des clés par un groupe d'objets, reste signalée. |
| Délai d'un fournisseur de connexion | `securite.connexion.delai` | 10 s | 2 à 60 | Temps laissé à un fournisseur OpenID, à Microsoft Graph ou à l'annuaire pour répondre. |
| Essais d'une lecture Microsoft Graph | `securite.connexion.graph-essais` | 3 essais | 1 à 10 | Lectures tentées quand Microsoft Graph est limité ou occupé (429, 503), en attendant ce qu'il demande, avant d'abandonner. |
| Mémoire des groupes lus par Microsoft Graph | `securite.connexion.graph-groupes-cache` | 10 min | 1 à 60 | Plus de 200 groupes Entra ID : le jeton n'en porte pas la liste, Microsoft Graph la donne ; elle est gardée ce temps par personne avant d'être relue. |
| Mémoire des membres d'un groupe Entra ID | `securite.connexion.graph-membres-cache` | 5 min | 1 à 60 | Droits › Groupes reliés : le nombre et la liste des membres lus dans Microsoft Graph sont gardés ce temps avant d'être relus. |
| Validité d'une connexion en cours | `securite.connexion.validite` | 10 min | 1 à 60 | Temps pour revenir du fournisseur après avoir cliqué sur son bouton. |
| Relecture d'une personne de l'annuaire | `securite.connexion.relecture` | 15 min | 1 à 1440 | Une personne de l'annuaire ou d'un fournisseur est relue au plus à cet intervalle : introuvable, elle perd droits et clés API/MCP. Les membres des groupes Entra reliés sont relus aussi. |
| Validité d'un code de vérification d'adresse | `securite.compte.code-validite` | 15 min | 1 à 120 | Temps pour recopier le code reçu par mail dans Mon compte ; au-delà, en demander un nouveau. |
| Essais permis sur un code de vérification | `securite.compte.code-essais` | 5 essais | 1 à 10 | Codes faux acceptés avant qu'il faille en demander un nouveau. |
| Délai avant de renvoyer un code de vérification | `securite.compte.code-renvoi` | 30 s | 0 à 300 | Un code déjà envoyé à la même adresse n'est pas renvoyé avant ce délai (double clic, mail lent) : le code reçu reste le bon. 0 : aucun délai. |
| Connexion à Entra ID : durée du secret | `securite.connexion.entra-secret-jours` | 365 jours | 30 à 730 | Durée du secret de l'application créée par « Connexion à Entra ID », rangé chiffré dans le fournisseur ; la relancer en crée un nouveau et retire l'ancien. |
| Durée maximale d'une console | `securite.console.duree-max` | 480 min | 1 à 1440 | Une console de VM se ferme au bout de ce temps (la rouvrir suffit). Vaut pour les consoles ouvertes ensuite. |
| Revérification des droits pendant une console | `securite.console.reverification` | 300 s | 1 à 3600 | Intervalle de revérification des droits pendant une console ; un retrait la ferme. |
| Validité d'une ouverture de console | `securite.console.validite-ouverture` | 60 s | 10 à 300 | Temps laissé au navigateur pour se connecter à la console demandée (session à usage unique, personnelle). |
| Consoles et fichiers signés : durée | `securite.console.passkey-minutes` | 60 min | 1 à 480 | Une signature permet de rouvrir le même écran, le même terminal ou les mêmes fichiers pendant ce temps ; ensuite, l'écran et le terminal se ferment. |
| Shell d'un nœud : taille d'une saisie | `securite.shell.saisie` | 64 Ko | 4 à 1024 | Taille maximale d'un message du navigateur vers le shell d'un nœud (collage) ; au-delà, la session est fermée. |
| Shell d'un nœud : fermeture sans saisie | `securite.shell.inactivite` | 30 min | 1 à 1440 | Un shell ouvert par la clé de maintenance se ferme après ce temps sans aucune saisie. |
| Shell d'un nœud : sessions par personne | `securite.shell.simultanes` | 3 sessions | 1 à 20 | Shells ouverts en même temps par la clé de maintenance, par personne ; au-delà, l'ouverture est refusée. |
| Shell d'un nœud : nouvel essai sans login | `securite.shell.pty-nouvel-essai` | 60 min | 1 à 1440 | Après un pseudo-terminal refusé par un nœud (clé à recoller), le shell passe par l'invite de Proxmox pendant ce temps, puis réessaie la clé. |
| Revérification des pages ouvertes | `securite.session.reverification` | 60 s | 10 à 3600 | Compte actif et mot de passe revérifiés pendant qu'une page est ouverte (mode Local) ; un retrait la ferme. |
| Relecture des rôles d'un compte | `securite.session.relecture-roles` | 5 min | 1 à 60 | Rôles d'un compte local ou externe relus au plus tard après ce délai : un rôle donné ou retiré s'applique sans reconnexion. |
| Durée maximale d'une session | `securite.session.duree-max` | 7 jours | 1 à 365 | Comptée depuis la connexion, même si la session sert sans arrêt ; à l'échéance, il faut se reconnecter (mode Local). |
| Durée d'une session de secours | `securite.session.duree-secours` | 60 min | 5 à 1440 | Comptée depuis la connexion d'un compte de secours, même si la session sert sans arrêt ; à l'échéance, il faut se reconnecter. |
| Taille maximale d'un thème ajouté | `securite.themes.taille-max` | 5 Mo | 1 à 20 | Taille au plus du .zip d'un thème (Paramètres › Interface) et de chacun de ses fichiers : protège la mémoire de l'API. |
| Échecs avant blocage | `securite.connexion.echecs` | 5 essais | 1 à 100 | Mots de passe faux permis pour un même compte avant de bloquer sa connexion locale. |
| Échecs avant blocage d'une adresse | `securite.connexion.echecs-ip` | 20 essais | 0 à 1000 | Mots de passe faux permis depuis une même adresse, tous comptes confondus ; jamais moins que pour un compte ; 0 : pas de blocage d'adresse. |
| Durée du blocage | `securite.connexion.blocage` | 5 min | 1 à 1440 | Connexion refusée pendant ce temps après trop d'échecs, même avec le bon mot de passe. |
| Alerte avant l'expiration du secret Entra ID | `securite.connexion.secret-avertissement` | 30 jours | 1 à 365 | Jours avant la date d'expiration du secret d'un fournisseur Entra ID (saisie dans Connexion) où une pastille orange apparaît ; passée la date, elle devient rouge. |
| Délai de reprise après un nouveau mot de passe | `securite.mot-de-passe.relecture` | 120 s | 30 à 900 | Temps laissé à la page qui a changé le mot de passe pour garder sa session ; au-delà, reconnexion. |
| Journal d'audit : entrées par page (maximum) | `securite.audit.page-max` | 500 entrées | 10 à 5000 | Plafond d'une page du journal d'audit renvoyée par l'API ; « charger plus » lit la suite. |
| Journal d'audit : entrées chargées à la fois | `securite.audit.page` | 100 entrées | 10 à 5000 | Entrées lues à l'ouverture de la page Journal d'audit et à chaque « charger plus ». |
| Journal d'audit : entrées comptées au plus | `securite.audit.count-max` | 10000 entrées | 100 à 1000000 | Plafond du compte du pied de page de l'audit (« 100 / 10 000+ »). |
| Journal d'audit : tête gardée au coffre | `securite.audit.tete-coffre` | 10 lignes | 1 à 1000 | La dernière ligne écrite du journal est gardée au coffre toutes les N lignes et à l'arrêt : une fin de journal supprimée se voit. |
| Journal d'audit : ruptures de la chaîne listées | `securite.audit.ruptures-max` | 200 ruptures | 10 à 5000 | La vérification de la chaîne lit tout le journal et liste chaque rupture jusqu'à ce nombre ; au-delà, elles sont seulement comptées. |
| Journal d'audit : entrées exportées au plus | `securite.audit.export-max` | 10000 entrées | 100 à 100000 | Plafond d'un export CSV du journal (entrées les plus récentes) ; au-delà, resserrer la période ou les filtres. |
| Administration : période des entrées d'audit comptées | `securite.audit.resume-jours` | 7 jours | 1 à 90 | Période comptée par la tuile Journal d'audit de la page Administration. |
| Administration : période des alertes « À traiter » | `securite.audit.resume-heures` | 24 heures | 1 à 720 | Période des refus et notifications en échec signalés par la page Administration. |
| Administration : derniers changements affichés | `securite.audit.resume-changements` | 5 changements | 1 à 20 | Changements montrés par « Derniers changements » (page Administration). |
| Code de secours du coffre : essais avant blocage | `securite.coffre.secours-essais` | 5 essais | 1 à 20 | Codes faux acceptés avant de bloquer la restauration du coffre par le code de secours. |
| Code de secours du coffre : durée du blocage | `securite.coffre.secours-blocage` | 15 min | 1 à 1440 | Après trop de codes faux, la restauration par le code de secours est refusée pendant cette durée. |
| Code de secours du coffre : copie remise à jour | `securite.coffre.secours-copie` | 60 min | 5 à 1440 | Tant que le coffre est là, la copie chiffrée par le code de secours reprend ses secrets à cet intervalle. |
| Débit maximal : lectures | `securite.debit.lectures` | 3000 requêtes / min | 100 à 100000 | Lectures acceptées par personne et par minute (au-delà : 429). Arrête une boucle ou un script. **Redémarrage requis.** |
| Débit maximal : modifications | `securite.debit.modifications` | 300 requêtes / min | 10 à 10000 | Modifications acceptées par personne et par minute. **Redémarrage requis.** |
| Débit maximal : actions groupées | `securite.debit.actions-groupees` | 60 requêtes / min | 5 à 1000 | Actions groupées et lancements de maintenance acceptés par personne et par minute. **Redémarrage requis.** |
| Proxys de confiance de l'API | `securite.proxys-de-confiance` | (vide) | 1000 caractères au plus | Adresses IP ou réseaux (10.20.0.0/16), séparés par des virgules, dont l'API croit l'adresse transmise (X-Forwarded-For) : c'est l'adresse inscrite dans l'audit et comparée aux « adresses permises » d'une clé API/MCP. Vide : le réseau interne de la stack et la boucle locale, pas les autres adresses privées. Rempli : cette liste seule. **Redémarrage requis.** |
| Proxys de confiance de l'interface | `securite.proxys-interface` | (vide) | 1000 caractères au plus | Adresses IP ou réseaux (10.20.0.0/16), séparés par des virgules, du reverse proxy devant l'interface : seuls eux fixent l'adresse transmise (X-Forwarded-For) inscrite dans l'audit. Vide : la boucle locale seule. Vaut sans redémarrer. |
| HTTPS de l'interface | `securite.https.mode` | Certificat de {app} | — | Certificat de {app} (auto-signé, ou importé dans Administration › Certificats) ; ou un proxy TLS devant, qui reçoit le HTTPS et parle en HTTP à l'interface. Vaut sans redémarrer. |
| Noms du certificat de l'interface | `securite.https.noms` | (vide) | 1000 caractères au plus | Noms DNS et adresses IP du serveur dans le certificat auto-signé, séparés par des virgules, en plus de l'hôte de l'adresse de l'application et de localhost. Changés : un nouveau certificat est servi aussitôt. |
| Taille maximale d'une réponse d'un service externe | `securite.sorties.reponse-max` | 32 Mo | 1 à 1024 | Réponse plus grosse refusée (connecteurs, Teams, Odoo, pare-feu, UniFi, reverse proxy) : protège la mémoire de l'API. |
| Clés API/MCP personnelles | `securite.jetons.actifs` | Activé | — | Clé créée dans Mon compte, pour l'API et Claude Code. Désactivé : toute clé est refusée. |
| Durée de vie proposée d'une clé | `securite.jetons.duree` | 30 jours | 1 à 3650 | Durée de vie proposée à la création d'une clé. |
| Durée de vie maximale d'une clé | `securite.jetons.duree-max` | 90 jours | 1 à 3650 | Une clé ne vit jamais plus longtemps. |
| Durée de vie maximale d'une clé Entra ID | `securite.jetons.duree-max-entra` | 7 jours | 1 à 3650 | Rôles et groupes Entra ID sont figés à la création de la clé : elle vit moins longtemps (clés déjà créées comprises). |
| Alerte avant l'expiration d'une clé | `securite.jetons.alerte-expiration` | 3 jours | 1 à 365 | Une clé qui expire dans ce délai (ou moins) porte une pastille orange « expire dans N j » dans Mon compte et dans Droits. |
| Débit maximal de /mcp par adresse IP | `securite.jetons.debit-ip` | 300 requêtes / min | 10 à 100000 | Appels /mcp acceptés par adresse IP et par minute, avant tout contrôle de la clé (au-delà : 429). **Redémarrage requis.** |
| Regroupement des refus répétés dans l'audit | `securite.refus.regroupement` | 60 s | 1 à 3600 | Clé fausse, appel sans clé ou débit dépassé : un seul refus audité par adresse IP (débit de l'API : par personne) pendant ce temps, les suivants comptés. |
| Regroupement de « Voir comme » dans l'audit | `securite.voir-comme.regroupement` | 30 min | 1 à 1440 | Lecture comme une autre personne (clé API/MCP comprise) : une ligne d'audit par personne et par personne vue pendant ce temps. |
| Attente d'une demande d'armement d'une clé | `securite.jetons.armement-attente` | 10 min | 1 à 240 | Sans réponse dans ce délai, la demande tombe et l'agent le voit. |
| Durée d'un armement accordé à une clé | `securite.jetons.armement-duree` | 15 min | 1 à 240 | Durée maximale de l'accord, pour cette clé et ses seuls gestes ; une durée demandée plus courte est gardée. |
| Durée proposée d'un mandat de clé | `securite.jetons.mandat-duree` | 30 jours | 1 à 3650 | Durée proposée dans « Donner un mandat » (Mon compte › Clés API/MCP). |
| Durée maximale d'un mandat de clé | `securite.jetons.mandat-duree-max` | 90 jours | 1 à 3650 | Un mandat ne dure jamais plus longtemps ; il se renouvelle avec la passkey. |
| Rappel avant la fin d'un mandat | `securite.jetons.mandat-rappel` | 3 jours | 1 à 60 | La personne de la clé est prévenue une fois, ce délai avant la fin (cloche, et mail selon ses choix). |
| Taille maximale d'un fichier de configuration importé | `securite.configuration.import-max` | 50 Mo | 1 à 2048 | Au-delà, le fichier est refusé avant toute lecture ; chaque fichier du paquet est aussi borné, une fois décompressé. |
| Sauvegardes automatiques gardées avant un import de la base | `securite.configuration.sauvegardes-gardees` | 3 | 1 à 50 | Une sauvegarde de toute la base est faite avant chaque remplacement ; au-delà de ce nombre, les plus anciennes sont effacées. |
| Durée de garde des sauvegardes automatiques | `securite.configuration.sauvegardes-jours` | 30 jours | 1 à 3650 | Une sauvegarde d'avant import plus vieille est effacée, même si le nombre gardé n'est pas atteint. |
| Longueur minimale du mot de passe d'export | `securite.configuration.mot-de-passe-min` | 8 caractères | 8 à 128 | Un export aux secrets chiffrés (et la base complète) exige un mot de passe d'au moins cette longueur. |
| Durée de garde de la clé d'un fichier importé | `securite.configuration.cle-minutes` | 5 minutes | 1 à 60 | Après la saisie du mot de passe d'export, la clé dérivée reste en mémoire ce temps (vérifier, changer de mode, importer), puis elle est oubliée. |
| Erreurs listées pour un fichier de configuration refusé | `securite.configuration.erreurs-affichees` | 50 | 1 à 500 | Un fichier refusé liste ses erreurs ensemble, au plus ce nombre, puis le nombre des autres. |
| Validité d'un ordre du cœur | `securite.zone.ordre-validite` | 120 s | 5 à 120 | Temps au-delà duquel le connecteur refuse un ordre signé par le cœur. **Redémarrage requis.** |
| Décalage d'horloge toléré | `securite.zone.decalage-horloge` | 5 s | 0 à 60 | Avance permise de l'horloge du cœur sur celle du connecteur. **Redémarrage requis.** |
| Taille maximale d'un ordre | `securite.zone.charge-max` | 256 Ko | 16 à 4096 | Un ordre plus gros est refusé par le connecteur. **Redémarrage requis.** |
| Numéros d'ordre retenus | `securite.zone.numeros-max` | 100000 numéros | 1000 à 1000000 | Numéros gardés par le connecteur contre le rejeu ; au-delà, il refuse plutôt que d'oublier. **Redémarrage requis.** |
| Consoles et fichiers en prod : passkey | `securite.zone.console-passkey` | Activé | — | Ouvrir l'écran ou le terminal d'une VM de production, ou les fichiers d'une de ses sauvegardes, se signe avec une passkey. Sans effet tant que « Armement de la prod par passkey » est désactivé. |
| Poussée vers le portail | `securite.portail.poussee` | 2 s | 1 à 60 | Intervalle entre deux envois de la vue des clients au portail ; les demandes des clients remontent au même rythme. |
| Vue complète vers le portail | `securite.portail.vue-complete` | 10 min | 1 à 1440 | Même sans changement, la vue entière repart au portail au plus tard après ce délai (« Allumé depuis » reste à jour). |
| Validité d'une demande du portail | `securite.portail.validite-demande` | 10 min | 1 à 1440 | Une demande d'un client plus ancienne (lien coupé trop longtemps) est refusée plutôt qu'exécutée en retard. |
| Gestes permis aux clients | `securite.portail.gestes` | Démarrer, Arrêter, Redémarrer | — | Gestes qu'un client peut demander depuis le portail ; rien de coché : aucun. Un connecteur distant lit le sien, vide par défaut. |
| Sauvegardes montrées aux clients | `securite.portail.sauvegardes` | 5 | 1 à 20 | Nombre de sauvegardes récentes de chaque serveur que le portail montre (et que le client peut restaurer). |
| Relecture de la capacité des serveurs | `securite.portail.capacite` | 60 min | 10 à 1440 | CPU max et RAM max sur 24 h et sur 30 jours de chaque serveur montré au portail : relus au plus à ce rythme, jamais à chaque vue. |
| Relecture de la date de création des serveurs | `securite.portail.creation` | 30 min | 5 à 1440 | Le portail ne propose que les sauvegardes faites depuis la création du serveur (n° de VM repris) : date relue au plus à ce rythme, et dès que le serveur change de nom ou de pool. |
| Taille d'un message vers le portail | `securite.portail.taille-message` | 3072 Ko | 256 à 4096 | Au-delà, la vue des clients part en plusieurs messages (par clients entiers) ; un client trop gros seul perd ses courbes puis ses sauvegardes anciennes, et l'État de {app} le signale. Le portail refuse tout message de plus de 4096 Ko. |
| Attente de l'arrêt avant une restauration sur place | `securite.portail.restauration-arret` | 120 s | 10 à 900 | Une restauration sur place arrête d'abord le serveur (le geste « Arrêter » doit être permis aussi) ; s'il n'est pas arrêté après ce délai, la demande échoue et rien n'est restauré. |
| Certificats du lien du portail | `securite.portail.certificat-jours` | 365 jours | 30 à 825 | Durée des certificats du lien entre le cœur et le portail, émis par l'AC interne du cœur ; réémis seuls quand il en reste moins d'un tiers. |
| Annuaire des clients : abonnement Azure | `securite.portail.annuaire.abonnement` | (vide) | 64 caractères au plus | Identifiant de l'abonnement Azure où {app} crée l'annuaire des clients du portail. |
| Annuaire des clients : groupe de ressources | `securite.portail.annuaire.groupe` | `rg-wilco-clients` | 90 caractères au plus | Groupe de ressources de l'abonnement qui porte l'annuaire ; {app} le crée s'il manque. |
| Annuaire des clients : nom | `securite.portail.annuaire.nom` | (vide) | 26 caractères au plus | Nom du locataire créé (minuscules et chiffres) : la connexion des clients passe par <nom>.ciamlogin.com. |
| Annuaire des clients : emplacement des données | `securite.portail.annuaire.region` | Europe | — | Où Microsoft garde les comptes des clients ; ne change plus une fois l'annuaire créé. |
| Annuaire des clients : pays | `securite.portail.annuaire.pays` | (vide) | 2 caractères au plus | Pays du locataire (code à deux lettres, BE, FR…). |
| Annuaire des clients : adresse du portail | `securite.portail.annuaire.hote` | (vide) | 253 caractères au plus | Nom d'hôte public du portail client (portail.example.com) : les adresses de retour de la connexion en dépendent. |
| Annuaire des clients : durée du secret | `securite.portail.annuaire.secret-jours` | 180 jours | 30 à 730 | Durée du secret de l'application du portail, rangé au coffre ; un renouvellement en crée un nouveau et retire l'ancien. |
| Annuaire des clients : ancien secret gardé | `securite.portail.annuaire.ancien-secret` | 24 h | 1 à 168 | Après un renouvellement, l'ancien secret reste valable ce temps-là (le portail reçoit le nouveau sans coupure), puis il est retiré. |
| Annuaire des clients : alerte avant l'échéance du secret | `securite.portail.annuaire.alerte-jours` | 30 jours | 1 à 180 | La Santé prévient ce nombre de jours avant la fin du secret de l'application du portail (critique une fois expiré). |
| Annuaire des clients : application de connexion | `securite.portail.annuaire.client-connexion` | `04b07795-8ddb-461a-bbee-02f9e1bf7b46` | 36 caractères au plus | Application publique de Microsoft qui sert à la connexion de l'opérateur (code d'appareil) ; par défaut celle d'Azure CLI, rien à créer dans Azure. |
| Écrans du portail : seuil d'alerte | `securite.portail.ecrans.seuil-alerte` | 90 % | 1 à 100 | CPU, mémoire ou disque d'un serveur au-delà de ce pourcentage : le client le voit en alerte sur le portail (sauf seuil propre au serveur). |
| Écrans du portail : âge des données | `securite.portail.ecrans.donnees-anciennes` | 30 s | 1 à 86400 | Au-delà de cet âge sans nouvelle vue du cœur, le portail dit à ses clients que les données sont anciennes. |
| Portail sur un autre hôte : adresse | `securite.portail.adresse-distante` | (vide) | 300 caractères au plus | Adresse du lien du portail (wss://hôte:7424/sync) quand il n'est pas dans la même installation. Vide : le portail de l'installation. Vaut au prochain démarrage de l'API. **Redémarrage requis.** |
| Portail sur un autre hôte : empreinte du certificat | `securite.portail.empreinte-distante` | (vide) | 600 caractères au plus | Empreinte SHA-256 du certificat du portail distant (séparées par des virgules s'il en change). Vide : celle de l'installation. **Redémarrage requis.** |
| Connecteur muet après | `securite.etat.muet` | 120 s | 10 à 3600 | Un connecteur dont le tunnel est coupé depuis ce temps passe en « muet » : trait rouge, alerte de l'État et de la Santé. |
| Portail muet après | `securite.etat.portail-muet` | 5 min | 1 à 1440 | Un portail sans échange réussi avec le cœur depuis ce temps (vue non poussée ou non accusée) passe en « muet » : alerte de l'État et de la Santé. |
| Lien lent au-delà de | `securite.etat.lent` | 500 ms | 10 à 10000 | Un lien (base, portail) qui répond plus lentement passe en orange dans le schéma de l'État. |
| Certificat de lien : alerte sous | `securite.etat.certificat` | 14 jours | 1 à 90 | Le certificat d'un connecteur ou du portail qui expire dans moins de jours que cela déclenche une alerte. |
| Vérification de la chaîne d'audit | `securite.etat.chaine` | 10 min | 1 à 1440 | La chaîne d'audit est relue au plus souvent à cet intervalle (la page et la Santé en lisent le dernier résultat). |
| Rafraîchissement de la page État | `securite.etat.rafraichir` | 10 s | 2 à 300 | La page État de {app} se relit toute seule à cet intervalle. |
| Armement de la prod par passkey | `securite.zone.armement-passkey` | Désactivé | — | Armer un datacenter de production se signe avec une passkey, pour une portée précise (gestes, nombre, 30 min) ; le code à 4 chiffres reste pour le test et le labo. |
| Portée passkey d'une programmation | `securite.zone.passkey-programmation-jours` | 30 j | 1 à 365 | Durée la plus longue qu'une passkey peut signer pour une clé API/MCP, ou pour une programmation derrière un connecteur distant ; au-delà, signer à nouveau. Les autres programmations n'ont pas de fin. |
| Coupure du connecteur distant | `securite.zone.passkey-hors-ligne-minutes` | 60 min | 5 à 10080 | Après une coupure du tunnel plus longue, le connecteur distant refuse les portées passkey vues avant : elles se signent à nouveau. |
| Écritures par opération d'une clé ou d'un job | `securite.zone.passkey-ordres-par-operation` | 200 écritures | 1 à 10000 | Le connecteur distant compte lui-même les écritures de chaque opération d'une clé API/MCP ou d'un lancement de job sous passkey ; au-delà, refusées. |
| Services redémarrables dans une VM | `securite.zone.services-vm` | (vide) | 1000 caractères au plus | Services qu'un geste peut redémarrer dans une VM : clé=service Linux|service Windows, séparés par « ; » (application=monservice|MonService) ; vide : aucun. |
| Adresse de {app} pour les passkeys | `securite.zone.passkey-adresse` | (vide) | 200 caractères au plus | Adresse HTTPS exacte où {app} est ouvert (https://wilco.example.com) : les passkeys y sont liées ; une adresse IP ne convient pas. |
| Script d'installation LXC du connecteur | `securite.zone.connecteur-script-lxc` | (vide) | 300 caractères au plus | Adresse HTTPS du script qui crée le conteneur LXC du connecteur sur un nœud (onglet LXC de « Ajouter une prod ») ; vide : commande pct exec dans un conteneur déjà créé. |
| Durée d'un jeton Proxmox personnel | `securite.zone.identite-rotation` | 90 jours | 7 à 365 | Fin des jetons que {app} crée à chaque personne sur Proxmox (jeton à la main et jeton automatique) ; renouvelés avant cette date. |
| Resynchronisation des identités Proxmox | `securite.zone.identite-resynchro` | 60 minutes | 5 à 1440 | Intervalle entre deux contrôles des personnes et de leurs profils sur Proxmox (arrivées, départs, changements de profil, jetons à renouveler). |
| Contrôle des identités Proxmox à la connexion | `securite.zone.identite-connexion` | 5 minutes | 1 à 60 | Une connexion relance le contrôle des identités Proxmox si le dernier date de plus que ce délai. |
| Groupes Proxmox des rôles | `securite.zone.identite-groupes` | (vide) | 1000 caractères au plus | Groupe Proxmox d'un rôle quand il n'est pas « wilco-<rôle> » (« Rôle : wilco-groupe », séparés par « ; ») : garde les groupes déjà créés sur les clusters. Vide : wilco-<rôle> pour chaque rôle. |
| Recouvrement de la clé du cœur | `securite.zone.cle-coeur-recouvrement` | 24 h | 1 à 168 | Après un renouvellement de la clé qui signe les ordres, temps pendant lequel les connecteurs acceptent encore l'ancienne. |
| Délai avant de basculer de VNC à terminal | `securite.console.delai-bascule` | 8 s | 2 à 60 | Temps laissé à un mode de console pour montrer sa première image ou son premier octet ; au-delà, l'autre mode (VNC ou terminal) s'ouvre. |
| Alerte avant l'expiration du secret Entra ID | `securite.connexion.secret-avertissement` | 30 jours | 1 à 365 | Jours avant la date d'expiration du secret d'un fournisseur Entra ID (saisie dans Connexion) où une pastille orange apparaît ; passée la date, elle devient rouge. |

#### Connexion

Cette carte, en tête de la page **Sécurité**, gère les **comptes locaux** et les **comptes de secours**. Entra ID, les fournisseurs OpenID et l'annuaire se règlent dans [Intégrations › Identités](integrations.md#identites). Les comptes locaux, toujours possibles, se créent dans [Droits](droits.md#comptes). L'API chiffre les secrets et ne les réaffiche jamais.

##### Compte de secours {#compte-de-secours}

Ce compte local (bris de glace) permet d'entrer si OpenID ou l'annuaire tombe. Il en faut au moins un : la carte affiche **À créer** s'il manque, et le dernier ne se supprime pas.

- **Créer** tire un mot de passe fort de 24 caractères, montré **une seule fois** : gardez-le dans un coffre. **Nouveau mot de passe** le remplace, et coupe les sessions et les clés.
- Le compte est toujours **Admin infra** sur tout, jamais **Bloqué**, et absent de la page Droits. Seul un Admin infra peut en créer, en renouveler ou en supprimer un.
- Chaque connexion est tracée et prévient les admins. Un bandeau rouge la rappelle sur chaque page. La session se ferme après 1 h (« Durée d'une session de secours »).
- Le compte ne peut ni créer de clé API/MCP, ni changer son mot de passe dans Mon compte.
- Ses gestes d'admin restent permis. L'audit les marque « en session de secours » et les admins les reçoivent par mail. Seul le retrait d'un rôle d'admin attend la confirmation d'un autre admin ([Droits](droits.md#retrait-admin)).

##### OpenID Connect (Bêta) {#openid-connect}

- **Ajouter un fournisseur** ouvre un assistant pour Entra ID (guidé), Google, Keycloak, Authentik ou un autre. Pour Entra ID, il dit quoi faire dans le portail Azure. Pour les autres, il faut l'émetteur, l'identifiant du client, le secret et la revendication des groupes.
- **Terminer** attend un test réussi. L'adresse de retour est toujours `/signin/callback`.
- Au-delà de 200 groupes Entra ID, {app} lit les groupes par Microsoft Graph, avec la permission `GroupMember.Read.All`. La durée de mémoire est réglable. Si Graph refuse, la personne entre sans aucun droit venant des groupes.
- La **date d'expiration** du secret Entra ID est facultative. Une pastille orange l'annonce 30 jours avant (« Alerte avant l'expiration du secret Entra ID »), puis devient rouge. La [cloche](navigation.md#cloche) des admins prévient aussi.
- **Remplacer le secret** demande le nouveau secret et sa date, puis le teste aussitôt.
- Sur la page de connexion, chaque fournisseur a son bouton. **ou se connecter avec un compte local** déplie le formulaire, ouvert d'office si aucun fournisseur n'est réglé.

##### Active Directory (LDAP, Bêta) {#active-directory}

- **Régler** demande le serveur, un serveur de secours, le compte de lecture, la base de recherche, l'identifiant tapé et un filtre facultatif. Le serveur se joint en LDAPS (`ldaps://dc1:636`) ou en StartTLS (`ldap://dc1:389`), jamais en clair.
- **Tester** joint l'annuaire ou dit pourquoi il ne répond pas. Si le certificat est refusé, **Faire confiance à** ajoute d'un clic l'autorité qui l'a émis. **Enregistrer** attend un test réussi.

#### Adresse de l'application {#adresse-application}

C'est l'adresse où l'équipe ouvre {app}. Elle sert aux liens des mails, des cartes Teams et des tickets, et aux adresses de retour des connexions OpenID et Entra ID. Elle se règle en tête du thème, à l'entrée des Paramètres et dans **État de {app}**.

1. Cliquez **Changer** et tapez l'adresse complète en https, sans chemin. Le http n'est accepté que pour `localhost`.
2. Cliquez **Tester** : le serveur l'appelle et dit si c'est bien ce {app}.
3. Lisez ce qui change, armez, puis cliquez **Enregistrer**.

- Les liens changent tout de suite. Si l'hôte change, mettez à jour l'adresse de retour de chaque connexion chez son fournisseur.
- Si l'adresse est vide, la variable `PUBLIC_URL` du serveur la remplace. Sans l'une ni l'autre, les mails partent sans lien.
- Les **proxys de confiance** (`TRUSTED_PROXIES`) sont montrés en lecture seule.
- **Régler l'adresse**, sur chaque alerte « adresse non réglée », ouvre cette fenêtre.

### Santé

Ce groupe dit quand les vérifications tournent, ce qu'elles regardent et à partir de quel seuil elles alertent. Chaque vérification est expliquée dans [Santé](sante.md#parametres).

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Intervalle des vérifications automatiques | `sante.intervalle` | 24 h | 1 à 168 | Intervalle des vérifications automatiques de la Santé. |
| Heure de la vérification | `sante.heure` | (vide) | 5 caractères au plus | Heure d'une vérification complète chaque jour, au format HH:MM (heure du serveur de {app}). Vide : seulement à l'intervalle des vérifications automatiques. |
| Vérifier au démarrage | `sante.au-demarrage` | Activé | — | Lance les vérifications dès le démarrage de l'API, et celles d'un datacenter ou d'un PBS dès son ajout. Désactivé : le dernier résultat reste affiché. **Redémarrage requis.** |
| Vérifications gardées dans l'historique | `sante.historique` | 50 exécutions | 1 à 1000 | Exécutions de la Santé gardées en base (historique). |
| Points « À traiter d'abord » | `sante.affichage.a-traiter` | 3 points | 1 à 20 | Points repris sous « À traiter d'abord » dans la vue synthèse, les plus graves d'abord. |
| Pastilles visibles par point | `sante.affichage.pastilles` | 3 pastilles | 1 à 50 | Éléments montrés en pastilles sous un point de la vue liste ; au-delà, une pastille « +N ». |
| Signaler les nouveaux points critiques | `sante.notifications.critiques` | Désactivé | — | Mail aux destinataires de la messagerie et message Teams pour chaque nouveau point critique de la Santé. |
| Gestes sûrs faits seuls | `sante.gestes-surs` | Activé | — | Les gestes sûrs et réversibles (relancer une réplication, un job PBS, un nettoyage) ne partent seuls qu'en Test, avec un compte rendu (notification et journal) ; en Production, ils se lancent depuis Santé. Les suppressions restent toujours cochées à la main. |
| Fenêtre des gestes sûrs | `sante.gestes-surs.fenetre` | 24 h | 1 à 168 | Un geste sûr fait seul ne repart pas sur le même point avant ce délai. |
| Snapshot ancien signalé après | `sante.snapshot-ancien` | 14 jours | 1 à 365 | Âge à partir duquel le snapshot d'une VM ou d'un conteneur est signalé dans la Santé. |
| Snapshots lus en parallèle | `sante.snapshot-lectures` | 8 lectures | 1 à 32 | Nombre de VM et conteneurs dont la Santé lit les snapshots en même temps, pour « Snapshot ancien ». |
| VM sur un ancien QEMU | `sante.qemu.actif` | Activé | — | Signale dans la Santé les VM qui tournent encore sur une version de QEMU plus ancienne que celle installée sur leur nœud. |
| VM sur un ancien QEMU : relecture | `sante.qemu.cache` | 60 min | 5 à 1440 | Temps pendant lequel la version de QEMU de chaque VM lue pour la Santé est gardée (une lecture par VM en marche). |
| Configurations lues en parallèle (disques hors sauvegarde) | `sante.hors-sauvegarde-lectures` | 8 lectures | 1 à 32 | Nombre de VM et conteneurs dont la Santé lit la configuration en même temps, pour « Disque hors sauvegarde ». |
| Jeton API : signalé avant son expiration de | `sante.jeton-expiration` | 14 jours | 1 à 365 | Nombre de jours avant l'expiration du jeton API d'un datacenter à partir duquel la Santé le signale. Un jeton sans expiration n'est jamais signalé. |
| Base du calcul N+1 | `sante.n1.base` | Empreinte sur l'hôte | — | RAM prise pour le calcul N+1 : empreinte des VM sur l'hôte (RAM allouée, ce qui arrive sur la cible) ou RAM utilisée vue de l'invité. |
| Stockage rempli : avertissement | `sante.seuils.stockage-avertissement` | 85 % | 50 à 99 | Occupation d'un stockage Proxmox ou d'un datastore PBS à partir de laquelle la Santé avertit. |
| Stockage rempli : critique | `sante.seuils.stockage-critique` | 95 % | 50 à 100 | Occupation à partir de laquelle le point devient critique (au moins le seuil d'avertissement). |
| RAM d'un nœud : avertissement | `sante.seuils.ram-noeud` | 80 % | 50 à 100 | RAM utilisée d'un nœud qui fait avertir la Santé ; aucun placement durable ne la dépasse (la maintenance a son plafond). Réglable par datacenter. |
| RAM d'un nœud : critique | `sante.seuils.ram-noeud-critique` | 95 % | 50 à 100 | RAM utilisée d'un nœud critique pour la Santé (au moins l'avertissement). Réglable par datacenter. |
| RAM attribuée d'un nœud | `sante.seuils.ram-attribuee` | 100 % | 50 à 300 | RAM des VM en marche d'un nœud, rapportée à sa RAM physique, au-delà de laquelle la Santé avertit. |
| RAM dynamique : coefficient du minimum proposé | `sante.ballon.coefficient` | 125 % | 100 à 300 | Mémoire minimale proposée au ballon : RAM utilisée de la VM × ce coefficient + la marge, arrondie au Go. |
| RAM dynamique : marge | `sante.ballon.marge` | 512 Mo | 0 à 8192 | Marge ajoutée à la RAM utilisée pour la mémoire minimale proposée et pour la RAM récupérable estimée. |
| RAM non récupérable d'un nœud | `sante.ballon.seuil` | 2 Go | 1 à 1024 | RAM récupérable estimée (VM sans ballon réglé) d'un nœud, au-delà de laquelle la Santé le signale. |
| RAM dynamique : relecture après « Récupérer maintenant » | `sante.ballon.relecture` | 5 s | 1 à 60 | Temps laissé au ballon avant de relire la RAM donnée à la VM. |
| CPU d'un nœud | `sante.seuils.cpu-noeud` | 90 % | 50 à 100 | Charge CPU d'un nœud à la vérification à partir de laquelle la Santé avertit. |
| Attente E/S d'un nœud | `sante.seuils.attente-es-noeud` | 20 % | 1 à 100 | Attente E/S moyenne d'un nœud sur la dernière heure à partir de laquelle la Santé avertit. |
| Pics des nœuds sur la période | `sante.pics.actif` | Activé | — | Signale un nœud dont le CPU, la RAM ou le disque système a dépassé son seuil sur la période. |
| Disques sans chiffrement | `sante.chiffrement.actif` | Activé | — | Signale les OSD Ceph chiffrés ni par Ceph (dm-crypt) ni par le disque (SED), et dit pour chacun si le disque sait chiffrer. |
| Réseau Ceph non chiffré entre sites | `sante.chiffrement-reseau.actif` | Activé | — | Signale un Ceph réparti sur deux sites ou plus dont la réplication entre démons passe en clair (msgr2 en « crc », pas « secure »). |
| Démarrage et noyaux | `sante.boot.actif` | Activé | — | Signale un nœud sans place pour un nouveau noyau (/boot, partitions EFI) ou avec trop de noyaux installés (clé SSH de maintenance). |
| Démarrage : place libre minimale | `sante.boot.espace-min` | 150 Mo | 50 à 2000 | Place libre demandée pour un nouveau noyau sur /boot et les partitions EFI ; la taille d'un noyau + 20 % si elle est plus grande. |
| Démarrage : noyaux installés au plus | `sante.boot.noyaux-max` | 3 noyaux | 2 à 10 | Au-delà, la Santé propose « Purger les anciens noyaux » (jamais celui en cours ni le plus récent). |
| Démarrage : relecture | `sante.boot.cache` | 60 min | 1 à 1440 | Durée pendant laquelle la place de /boot et les noyaux lus sur un nœud sont gardés avant d'être relus. |
| ARC ZFS | `sante.zfs-arc.actif` | Activé | — | Signale un nœud dont le cache ZFS (ARC) prend trop de RAM et propose « Réduire l'ARC ZFS » (clé SSH de maintenance). |
| ARC ZFS : seuil d'alerte | `sante.zfs-arc.seuil` | 25 % | 5 à 90 | Alerte quand l'ARC dépasse cette part de la RAM du nœud et que son maximum permis aussi. |
| ARC ZFS : maximum proposé | `sante.zfs-arc.cible` | 10 % | 1 à 90 | Part de la RAM proposée comme maximum (installeur Proxmox 8.1 et suivants : 10 %), plafonnée ci-dessous. |
| ARC ZFS : plafond du maximum proposé | `sante.zfs-arc.plafond` | 16 Go | 1 à 4096 | Le maximum proposé ne dépasse pas cette taille (installeur Proxmox : 16 Go), sauf si le plancher est plus haut. |
| ARC ZFS : plancher de base | `sante.zfs-arc.base` | 2 Go | 1 à 256 | Proxmox conseille au moins 2 Go, plus le plancher par To de pool : jamais proposé ni accepté en dessous. |
| ARC ZFS : plancher par To de pool | `sante.zfs-arc.par-to` | 1 Go | 0 à 64 | Ajouté au plancher de base pour chaque To de pool ZFS commencé (Proxmox : 1 Go par To). |
| Régions mémoire vhost | `sante.vhost.actif` | Activé | — | Signale les nœuds dont vhost max_mem_regions est sous la valeur conseillée pour leur RAM et leur nombre de VM. |
| Pic de CPU d'un nœud | `sante.pics.cpu` | 90 % | 50 à 100 | Charge CPU qui, atteinte une fois sur la période, remonte en alerte. |
| Pic de RAM d'un nœud | `sante.pics.ram` | 90 % | 50 à 100 | RAM utilisée qui, atteinte une fois sur la période, remonte en alerte. |
| Pic du disque système d'un nœud | `sante.pics.disque` | 90 % | 50 à 100 | Occupation du disque système qui, atteinte une fois sur la période, remonte en alerte. |
| Période des pics des nœuds | `sante.pics.periode` | 24 h | 1 à 35 | Fenêtre de recherche des pics, comptée depuis la vérification (Proxmox garde 35 h à cette précision). |
| Écart de RAM entre nœuds | `sante.seuils.ecart-ram` | 10 points | 1 à 100 | Écart entre le nœud le plus et le moins chargé au-delà duquel un rééquilibrage est proposé (information). |
| Surallocation CPU : avertissement | `sante.seuils.surallocation-cpu-avertissement` | 4 × | 1 à 64 | vCPU des VM en marche par cœur physique d'un nœud à partir desquels le rapport de capacité passe à l'orange. |
| Surallocation CPU : critique | `sante.seuils.surallocation-cpu-critique` | 8 × | 1 à 64 | Surallocation CPU à partir de laquelle il passe au rouge (au moins le seuil d'avertissement). |
| Surallocation RAM : avertissement | `sante.seuils.surallocation-ram-avertissement` | 1 × | 0.5 à 8 | RAM configurée sur RAM d'un nœud qui passe le rapport de capacité en orange (1 × : tout promis). |
| Surallocation RAM : critique | `sante.seuils.surallocation-ram-critique` | 1.5 × | 0.5 à 8 | Surallocation RAM à partir de laquelle il passe au rouge (au moins le seuil d'avertissement). |
| Âge maximal de la dernière sauvegarde | `sante.seuils.sauvegarde-age` | 7 jours | 1 à 90 | Une VM en marche sans sauvegarde plus récente est signalée (hors labo et tag « nobackup »). |
| Certificat d'un nœud : avertissement | `sante.seuils.certificat-avertissement` | 30 jours | 1 à 365 | Jours avant l'expiration du certificat d'un nœud sous lesquels il est signalé, sur la page Santé et sur la fiche du nœud. |
| Certificat d'un nœud : critique | `sante.seuils.certificat-critique` | 7 jours | 0 à 365 | Jours avant l'expiration sous lesquels le point devient critique (expiré compris). |
| PBS bientôt plein | `sante.seuils.pbs-bientot-plein` | 14 jours | 1 à 365 | Jours avant la saturation estimée d'un datastore PBS sous lesquels la Santé avertit. |
| Tâches en échec : période regardée | `sante.seuils.taches-fenetre` | 24 h | 1 à 168 | Période des tâches Proxmox en erreur listées (au plus « Éléments listés par point »). |
| Délai de lecture d'un stockage de sauvegarde | `sante.delai.liste-sauvegardes` | 120 s | 10 à 900 | Temps laissé à Proxmox pour lister un stockage de sauvegarde (Santé). |
| Réplication en retard | `sante.seuils.replication-retard` | 24 h | 1 à 720 | Une réplication pvesr active sans synchronisation réussie depuis plus longtemps est signalée. |
| Journal gardé au nettoyage du disque système | `sante.disque-systeme.journal` | 200 Mo | 50 à 2000 | Taille du journal systemd gardée par « Libérer le disque système » (Santé), le reste est effacé. |
| Disque du moniteur : attente de Ceph après le nettoyage | `sante.disque-systeme.moniteur-attente` | 60 s | 0 à 240 | Temps pendant lequel « Libérer le disque du moniteur » (Santé) relit Ceph, toutes les 10 s, avant de dire qu'un moniteur reste sous le seuil ; 0 : une seule lecture. |
| RAM réduite : marge sur le pic | `sante.ram-reduite.marge` | 40 % | 0 à 300 | « Réduire la RAM » (Santé) propose le pic de RAM utilisée sur la période, plus cette marge, arrondi au Go. |
| RAM réduite : jours de mesures requis | `sante.ram-reduite.jours` | 30 j | 7 à 30 | Sans autant de jours de mesures (historique « mois » de Proxmox), « Réduire la RAM » ne propose pas de valeur. |
| Plafond d'E/S : part du débit moyen | `sante.plafond-es.part` | 70 % | 10 à 100 | « Plafonner les E/S » (Santé) propose cette part du débit moyen de la dernière heure, en lecture et en écriture. |
| Abonnement Proxmox : avertissement | `sante.seuils.abonnement` | 30 j | 1 à 365 | Nombre de jours avant l'échéance de l'abonnement d'un nœud à partir duquel la Santé avertit (critique une fois échu). |
| Swap d'un nœud | `sante.seuils.swap-noeud` | 20 % | 1 à 100 | Part du swap d'un nœud utilisée à partir de laquelle la Santé avertit (un nœud qui swappe ralentit toutes ses VM). |
| Écart d'horloge d'un nœud | `sante.seuils.horloge` | 5 s | 2 à 600 | Écart entre l'horloge d'un nœud et celle de {app} au-delà duquel la Santé avertit (mesuré à la seconde). |
| Écart d'horloge d'un nœud, seuil Ceph | `sante.seuils.horloge-ceph` | 50 ms | 1 à 1000 | Écart entre l'horloge d'un nœud et sa source de temps (chrony, lu en millisecondes) au-delà duquel la Santé avertit : Ceph se plaint dès 50 ms. |
| Usure d'un SSD : avertissement | `sante.seuils.usure-ssd-avertissement` | 20 % | 1 à 100 | Durée de vie restante d'un SSD (SMART) à partir de laquelle la Santé avertit. |
| Usure d'un SSD : critique | `sante.seuils.usure-ssd-critique` | 10 % | 0 à 100 | Durée de vie restante à partir de laquelle le point devient critique (au plus le seuil d'avertissement). |
| Métadonnées LVM-thin : avertissement | `sante.seuils.lvmthin-avertissement` | 75 % | 10 à 99 | Remplissage des métadonnées d'un pool LVM-thin à partir duquel la Santé avertit (pleines, le pool se fige). |
| Métadonnées LVM-thin : critique | `sante.seuils.lvmthin-critique` | 90 % | 10 à 100 | Remplissage à partir duquel le point devient critique (au moins le seuil d'avertissement). |
| Capacité brute de Ceph : avertissement | `sante.seuils.ceph-avertissement` | 75 % | 10 à 99 | Occupation brute de Ceph qui avertit (orange). À garder sous 85 % (nearfull). |
| Capacité brute de Ceph : critique | `sante.seuils.ceph-critique` | 85 % | 10 à 100 | Occupation brute de Ceph critique (rouge). Ceph : nearfull 85 %, backfillfull 90 %, full 95 %. |
| Quota d'un pool Ceph : avertissement | `ceph.quota.avertissement` | 80 % | 10 à 99 | Part du quota de taille d'un pool à partir de laquelle la Santé avertit et la page Ceph passe à l'orange (à 100 %, les écritures sont bloquées). |
| Éléments listés par point | `sante.limites.elements` | 50 éléments | 5 à 500 | VM, tâches, réplications ou groupes PBS listés au plus sous un point ; le titre donne toujours le total. |
| Lignes de détail d'une alerte Ceph | `sante.limites.ceph-details` | 5 lignes | 1 à 100 | Lignes de « ceph health detail » reprises sous une alerte Ceph ; la page Ceph montre le reste. |
| Durée maximale de noout | `sante.seuils.ceph-noout-heures` | 12 h | 1 à 720 | Au-delà, la Santé signale noout resté posé sur Ceph et propose de le retirer. |
| Pause d'une URL de secours | `sante.pause.noeud-entree` | 72 h | 1 à 720 | Durée de la pause d'une URL de secours qui ne répond pas : l'alerte revient si le nœud reste muet après ce délai. |
| Délai de réponse d'un nœud d'entrée | `sante.delai.noeud-entree` | 10 s | 1 à 120 | Temps de réponse laissé à chaque URL d'un datacenter ou d'un PBS. |
| Ignorer une alerte : durée courte | `sante.ignorer.duree-courte` | 7 jours | 1 à 365 | Première durée proposée par « Ignorer » de la page Santé. À l'échéance, l'alerte revient. |
| Ignorer une alerte : durée moyenne | `sante.ignorer.duree-moyenne` | 30 jours | 1 à 365 | Deuxième durée proposée par « Ignorer ». |
| Ignorer une alerte : durée longue | `sante.ignorer.duree-longue` | 90 jours | 1 à 365 | Troisième durée proposée par « Ignorer » (« jusqu'à nouvel ordre » est toujours proposé, avec confirmation). |
| Compte sans 2FA inactif après | `sante.seuils.compte-inactif` | 90 jours | 7 à 365 | Un compte sans 2FA, sans connexion dans le journal de chaque nœud depuis ce délai et sans jeton, est désactivé par « Régler » (jamais root ni le compte du jeton). |
| Journal lu par nœud (comptes inactifs) | `sante.seuils.compte-inactif-lignes` | 100000 lignes | 1000 à 1000000 | Lignes de pvedaemon lues au plus sur chaque nœud ; au-delà, l'inactivité n'est pas prouvée et rien n'est désactivé. |
| Décisions « Ignorer » listées | `sante.ignorer.historique` | 200 décisions | 10 à 5000 | Décisions « Ignorer » rendues par l'API : en cours, puis les plus récentes. |
| IA : explications | `ia.active` | Activé | — | Bouton « Expliquer » sur les alertes, si une clé d'API Claude est saisie. |
| IA : modèle | `ia.modele` | `claude-opus-5-5` | 64 caractères au plus | Modèle Claude qui explique les alertes. |
| IA : longueur maximale | `ia.longueur` | 1024 jetons | 256 à 4096 | Longueur maximale d'une explication. |
| IA : explications gardées | `ia.cache` | 24 h | 1 à 720 | Durée pendant laquelle une même alerte reçoit la même explication, sans nouvel appel. |
| IA : délai de réponse | `ia.delai` | 60 s | 10 à 300 | Temps laissé à l'IA pour répondre, puis « IA injoignable ». |
| IA : « Ça ne marche pas » | `ia.essais` | 3 | 0 à 5 | Nouvelles solutions demandées au plus pour une même explication, puis le texte à copier pour une autre IA ou le support. |
| IA : conversations gardées | `ia.conversations.jours` | 30 jours | 1 à 365 | Durée de l'historique des explications (onglet Conversations de Tâches), visible par son auteur seul. |
| Placement des VM sous HA | `sante.ha.crs-conseil` | Activé | — | Signale un cluster dont les VM sous HA sont placées en « basic », sans tenir compte de leur RAM. |

La **clé d'API Claude** se saisit dans la carte du même nom, sous ces réglages. Elle est chiffrée en base et jamais réaffichée. Si vous n'en saisissez pas, {app} lit la variable `ANTHROPIC_API_KEY` du serveur. Sans aucune clé, le bouton « Expliquer » n'apparaît pas.

### Sauvegardes et PBS

Ce groupe concerne les pages des serveurs [Proxmox Backup Server](pbs.md), les sauvegardes PBS de la fiche d'une VM, le planificateur et le mail de sauvegarde.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Couverture : préfixes écartés | `sauvegardes.couverture.prefixes-ecartes` | (vide) | 200 caractères au plus | Débuts de nom des VM dont on n'attend pas de sauvegarde (« test-, tmp- »), séparés par des virgules : ni signalées ni cochées d'office (rapport, fiches, mail, Santé). Vide : aucune. |
| Âge d'une dernière sauvegarde : avertissement | `pbs.age.avertissement` | 26 h | 1 à 2160 | Âge de la dernière sauvegarde d'un groupe PBS qui passe en orange. |
| Âge d'une dernière sauvegarde : alerte | `pbs.age.alerte` | 72 h | 1 à 8760 | Âge au-delà duquel elle passe en rouge : plusieurs sauvegardes quotidiennes ont manqué. |
| Place restante d'un datastore : avertissement | `pbs.nuits.avertissement` | 14 nuits | 1 à 365 | Sous ce nombre de nuits de sauvegarde, la ligne « Plein dans environ N jours » d'un datastore passe en orange. |
| Place restante d'un datastore : historique minimum | `pbs.historique.minimum` | 2 jours | 1 à 30 | Jours d'historique d'occupation nécessaires pour estimer en combien de jours un datastore sera plein ; en dessous, la ligne n'est pas affichée. |
| Saturation estimée d'un datastore : alerte | `pbs.saturation.alerte` | 30 jours | 1 à 365 | Un datastore que PBS voit saturé dans moins de ce nombre de jours passe en rouge. |
| Sauvegarde anormalement petite : chute de taille | `pbs.taille.chute` | 50 % | 10 à 99 | Quand la dernière sauvegarde d'un groupe est plus petite que la précédente d'au moins ce pourcentage, le groupe est marqué « Taille anormale » (disque vide, VM cassée, chiffrement) et la Santé le signale. |
| Relecture des pages PBS | `pbs.relecture` | 60 min | 5 à 1440 | Intervalle de relecture en fond des pages Proxmox Backup. |
| Tâches PBS lues | `pbs.taches.nombre` | 200 tâches | 10 à 2000 | Tâches récentes lues sur un serveur PBS. |
| Passages d'une synchro affichés | `pbs.synchro.historique` | 10 passages | 1 à 100 | Derniers passages d'un job de synchro entre PBS montrés dans son historique (durée, volume copié, issue). |
| Groupes affichés par page | `pbs.contenu.groupes-par-page` | 100 groupes | 10 à 2000 | Groupes affichés avant « Afficher plus » dans le contenu d'un datastore. |
| Tailles et vérifications dans le contenu | `pbs.contenu.snapshots` | Activé | — | Lit les snapshots (taille, dernière vérification). À couper si un gros datastore est trop lent. |
| Namespaces lus à la fois | `pbs.contenu.paralleles` | 4 namespaces | 1 à 32 | Namespaces d'un datastore lus en même temps (contenu, simulation de rétention) : plus, c'est plus vite, mais plus de charge sur le PBS. |
| Délai d'une liste de snapshots | `pbs.lecture.delai` | 120 s | 10 à 1800 | Temps laissé à PBS pour rendre une liste de snapshots (lent sur un gros datastore). |
| Contenu d'un datastore gardé | `pbs.contenu.cache` | 120 s | 0 à 3600 | Durée de réutilisation du contenu lu d'un datastore ; « Rafraîchir » relit. 0 : relu à chaque affichage. |
| Définition des stockages PBS des datacenters gardée | `pbs.stockages-pve.cache` | 300 s | 0 à 3600 | Durée de réutilisation des stockages « pbs » des datacenters et de leurs échecs vzdump récents. |
| Diagnostic des droits du jeton gardé | `pbs.droits.cache` | 300 s | 0 à 3600 | Durée de réutilisation des droits lus d'un jeton PBS ; « Revérifier les droits » relit. |
| Datastores contrôlés par le diagnostic des droits | `pbs.droits.datastores` | 10 datastores | 1 à 100 | Datastores au plus dont les droits du jeton sont lus (un GET /access/permissions chacun). |
| Journaux vzdump examinés par datacenter | `pbs.vzdump.journaux` | 10 tâches | 0 à 100 | Journaux de tâches vzdump en échec lus par datacenter pour rattacher les échecs aux groupes PBS. 0 : aucun. |
| Lignes lues par journal vzdump | `pbs.vzdump.lignes` | 20000 lignes | 100 à 200000 | Lignes lues au plus dans le journal d'une tâche vzdump en échec. |
| Ancienneté des échecs vzdump rattachés | `pbs.vzdump.fenetre` | 72 h | 1 à 720 | Période des tâches vzdump en échec examinées. |
| Tester la restauration : délai de démarrage | `pbs.test-restauration.delai` | 300 s | 30 à 1800 | Temps laissé à la VM temporaire d'un test de restauration pour démarrer et faire répondre son agent QEMU ; au-delà, le test est en échec. |
| Tester la restauration : attente de la suppression | `pbs.test-restauration.disparition` | 30 s | 5 à 600 | Temps laissé à la VM temporaire pour disparaître de Proxmox après sa suppression (relue toutes les 5 s) ; au-delà, l'étape échoue et le test reste à nettoyer. |
| Sauvegarde d'une ancienne VM : marge sur la date de création | `pbs.ancienne-vm.marge` | 60 s | 0 à 3600 | Tolérance entre la date de création d'une VM (sa configuration) et celle de ses sauvegardes : une sauvegarde plus ancienne que la création moins cette marge est celle d'une VM précédente du même n°. |
| Planificateur : historique lu | `planificateur.historique.jours` | 30 jours | 1 à 90 | Jours de tâches vzdump lus sur chaque nœud pour l'historique et les durées estimées. |
| Planificateur : tâches lues par nœud | `planificateur.taches.nombre` | 500 tâches | 10 à 5000 | Tâches vzdump lues au plus sur chaque nœud (les plus récentes). |
| Planificateur : passages de la durée estimée | `planificateur.estimation.passages` | 5 passages | 1 à 30 | Derniers passages dont la moyenne donne la durée estimée d'une sauvegarde (le tout premier, complet, écarté). |
| Planificateur : retard toléré au départ | `planificateur.tolerance` | 180 s | 10 à 3600 | Une tâche vzdump partie au plus ce délai après l'heure prévue d'une sauvegarde lui est rattachée. |
| Planificateur : journaux lus pour l'historique | `planificateur.journaux` | 40 passages | 0 à 500 | Passages les plus récents dont le journal est lu (volume écrit, raison d'un échec). 0 : aucun. |
| Planificateur : journaux lus en même temps | `planificateur.journaux.paralleles` | 4 journaux | 1 à 16 | Journaux de tâches vzdump lus en parallèle sur un datacenter. |
| Planificateur : passages prévus gardés par sauvegarde | `planificateur.passages.max` | 500 passages | 50 à 5000 | Au-delà (horaire toutes les quelques minutes), les plus récents sont gardés. |
| Planificateur : « Rafraîchir » au plus toutes les | `planificateur.relecture.min` | 30 s | 0 à 600 | Un clic sur « Rafraîchir » plus tôt reprend la dernière lecture. |
| Planificateur : lecture gardée | `planificateur.cache` | 120 s | 0 à 3600 | Durée de réutilisation des sauvegardes et des tâches lues ; « Rafraîchir » relit. |
| Planificateur : début d'une ligne de l'agenda | `planificateur.agenda.debut` | 12 h | 0 à 23 | Heure où commence chaque ligne (une nuit) : 12 = de midi à midi, une sauvegarde de 01:00 reste sur la ligne de la veille. |
| Planificateur : heure limite de fin d'une sauvegarde | `planificateur.heure-limite` | 7 h | 0 à 23 | Heure avant laquelle les sauvegardes de nuit doivent être finies. Dans l'Historique, la « Fin moyenne » d'une sauvegarde passe en orange si ses derniers passages (nombre réglé ci-dessous) ont fini après. |
| Planificateur : passages tardifs avant l'orange | `planificateur.passages-tardifs` | 3 passages | 1 à 30 | Nombre de derniers passages d'une sauvegarde qui doivent tous avoir fini après l'heure limite pour que sa « Fin moyenne » passe en orange. |
| Planificateur : bloc d'une première fois | `planificateur.agenda.inconnue` | 30 min | 5 à 600 | Largeur du bloc gris d'une sauvegarde sans passage connu. |
| Planificateur : pas du glisser | `planificateur.agenda.pas` | 15 min | 10 à 60 | Arrondi de l'heure d'un bloc glissé dans l'agenda. |
| Fleecing : place libre conseillée | `sauvegarde.fleecing.place` | 100 Go | 1 à 100000 | Sous ce seuil, un nœud est marqué « peu de place » dans le choix du dossier du fleecing d'une sauvegarde programmée. |
| Mail de sauvegarde : envoyé | `sauvegardes.mail.actif` | Activé | — | Un mail par passage d'une sauvegarde programmée (bilan en objet, lien vers la page du passage), par la messagerie. |
| Mail de sauvegarde : quand | `sauvegardes.mail.quand` | À chaque passage | — | À chaque passage, ou seulement s'il y a un avertissement, un échec ou un passage non lancé. |
| Mail de sauvegarde : destinataires | `sauvegardes.mail.destinataires` | (vide) | 1000 caractères au plus | Adresses séparées par des virgules. Vide : les destinataires de la messagerie. |
| Mail de sauvegarde : modèle HTML | `sauvegardes.mail.modele` | (vide) | 2000 caractères au plus | HTML du mail avec ses champs, par exemple {{sauvegarde}}, {{bilan}}, {{a_regarder}} et {{lien}}. Vide : le modèle par défaut. |
| Mail de sauvegarde : passages regardés toutes les | `sauvegardes.mail.intervalle` | 10 min | 1 à 240 | Intervalle de la recherche des passages terminés à envoyer. |
| Mail de sauvegarde : passages récents seulement | `sauvegardes.mail.fenetre` | 12 h | 1 à 168 | Seuls les passages finis (ou prévus) depuis ce délai sont envoyés : pas de rattrapage d'anciens passages au démarrage. |
| Mail de sauvegarde : longueur d'un modèle proposé par l'IA | `sauvegardes.mail.ia-longueur` | 6000 jetons | 1000 à 32000 | Jetons au plus de la réponse quand l'IA propose un modèle HTML (un modèle complet en demande 2000 à 4000). |
| Fichiers d'une sauvegarde : délai d'ouverture | `sauvegardes.fichiers.delai-ouverture` | 120 s | 10 à 600 | Temps laissé à Proxmox pour ouvrir une sauvegarde PBS et lire un dossier (la première ouverture démarre une petite VM de lecture, 30 s environ). |
| Fichiers d'une sauvegarde : dossiers lus par une recherche | `sauvegardes.fichiers.recherche-dossiers` | 200 | 10 à 2000 | Plafond des dossiers parcourus par une recherche dans le dossier ouvert et ses sous-dossiers ; au-delà, la recherche s'arrête et le dit. |
| Fichiers d'une sauvegarde : résultats d'une recherche | `sauvegardes.fichiers.recherche-resultats` | 100 | 10 à 1000 | Plafond des résultats montrés par une recherche dans les fichiers d'une sauvegarde. |
| Fichiers d'une sauvegarde : fermeture d'une lecture inactive | `sauvegardes.fichiers.lecture-inactive` | 10 min | 1 à 60 | Temps après lequel Proxmox referme la lecture d'une sauvegarde laissée ouverte (« Parcourir les fichiers ») ; tant qu'elle est ouverte, cette sauvegarde ne peut pas être supprimée : le refus dit dans combien de temps réessayer. |
| Sauvegarde des nœuds : chaque nuit | `hotes.sauvegarde.actif` | Activé | — | Configuration de chaque nœud joint par la clé SSH (cluster, réseau, clés SSH, /etc, /root, cron) envoyée au PBS par défaut du datacenter. |
| Sauvegarde des nœuds : heure | `hotes.sauvegarde.heure` | `03:10` | 5 caractères au plus | Heure de la sauvegarde de nuit, au format HH:MM (heure du serveur de {app}). |
| Sauvegarde des nœuds : copies gardées | `hotes.sauvegarde.copies` | 14 copies | 1 à 365 | Copies gardées par nœud dans le PBS (les plus anciennes sont purgées) ; c'est aussi le nombre de nuits du damier. |
| Sauvegarde des nœuds : durée maximale | `hotes.sauvegarde.duree-max` | 30 min | 1 à 240 | Au-delà, une sauvegarde ou une restauration d'un nœud est abandonnée et notée en échec. |

### Labo

Vous trouverez ici les délais techniques du labo, le quota d'un rôle sans quota réglé ([Quotas par rôle](labo-admin.md#quotas-par-role)) et le compte Guacamole du [RDP dans le navigateur](labo-admin.md#rdp-navigateur). Les autres règles du labo se règlent dans *Labo › Réglages du labo* ([Administration du labo](labo-admin.md)).

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Attente de l'agent QEMU au premier démarrage | `labo.creation.attente-agent` | 15 min | 0 à 120 | Attente de l'agent QEMU de chaque VM créée (premier démarrage) avant l'état propre. 0 : pas d'attente. |
| Intervalle des appels à l'agent QEMU | `labo.creation.sondage-agent` | 5 s | 1 à 60 | Temps entre deux « agent ping » pendant l'attente du premier démarrage. |
| Stabilisation avant l'état propre | `labo.creation.stabilisation` | 120 s | 0 à 1800 | Temps laissé à Windows pour finir de démarrer avant l'état propre. |
| Essais de numéro de VM au clonage | `labo.creation.essais-vmid` | 3 essais | 1 à 10 | Essais au plus si le numéro de VM proposé est pris entre-temps. |
| Délai de lecture de l'adresse IP d'une VM | `labo.adresses.delai` | 3 s | 1 à 30 | Temps laissé à l'agent QEMU pour donner l'IP d'une VM du labo. |
| Adresses IP des VM gardées | `labo.adresses.gardees` | 30 s | 0 à 300 | Temps pendant lequel l'accueil du labo et la page d'un environnement reprennent l'adresse IP lue d'une VM. 0 : relire à chaque ouverture. |
| Adresses IP lues en même temps | `labo.adresses.paralleles` | 8 VM | 1 à 32 | VM dont l'agent QEMU est interrogé en même temps pour son adresse IP. |
| Agent muet : pause avant de relire | `labo.adresses.echec` | 15 s | 0 à 300 | Temps pendant lequel l'accueil du labo et la page d'un environnement ne relisent pas l'agent QEMU d'une VM qui vient de rester muette (VM qui démarre). 0 : relire à chaque ouverture. |
| Jauges du Labo en orange | `labo.jauges.orange` | 85 % | 1 à 100 | Part du plafond (RAM du cluster, d'un nœud, du labo) à partir de laquelle une jauge du Labo passe en orange ; au-delà du plafond, elle est rouge. |
| Intervalle du planificateur du labo | `labo.planificateur.intervalle` | 60 s | 15 à 900 | Intervalle du planificateur du labo (extinctions, expirations, rappels). |
| Nouvel essai d'une suppression planifiée en échec | `labo.suppression.nouvel-essai` | 6 h | 1 à 168 | Délai avant que le planificateur retente la suppression d'un environnement échu dont la suppression a échoué. |
| Demandes de prolongation traitées affichées | `labo.demandes.historique` | 100 demandes | 10 à 1000 | Demandes traitées montrées dans l'historique des prolongations. |
| Snapshots perso par environnement | `labo.snapshots.perso-max` | 3 snapshots | 1 à 20 | Snapshots perso au plus par environnement, en plus de l'état propre. |
| Clés SSH personnelles par personne | `labo.cles.perso-max` | 20 clés | 1 à 100 | Clés SSH personnelles au plus par personne ; au-delà, l'ajout est refusé (elles partent toutes dans chaque VM Linux créée). |
| Nouvel essai d'un rappel non remis | `labo.rappels.nouvel-essai` | 60 min | 5 à 1440 | Délai avant de retenter un rappel d'expiration non remis. |
| Labo : IP fixe des VM | `labo.reseau.ip-fixe` | Désactivé | — | Chaque VM d'un environnement reçoit une IP fixe (cloud-init), prise parmi les libres de la plage « IP des VM » de Nouvelle VM, sur le VNet du VLAN de la personne. Désactivé : DHCP. |
| Labo : VLAN selon le profil | `labo.reseau.vlan-profils` | (vide) | 500 caractères au plus | VLAN des VM d'un environnement selon le rôle de la personne : « Rôle : VLAN », séparés par « ; » (« OperateurInfra : 120 ; SupportClient : 130 »). Le premier rôle de la liste que la personne a s'applique ; un VLAN par environnement l'emporte. Vide : VLAN des Réglages du labo. |
| Labo : prolongation d'un admin sans plafond de durée | `labo.prolongation.admin-sans-plafond` | Désactivé | — | Activé : un administrateur prolonge un environnement au-delà de la durée maximale du profil de son propriétaire. Désactivé : le plafond du profil vaut pour lui aussi. |
| Labo : accorder sa propre demande de prolongation | `labo.prolongation.accord-par-soi` | Désactivé | — | Activé : la personne qui a demandé une prolongation peut l'accorder elle-même (si elle a la fonction « Accorder les prolongations »). Désactivé : un autre administrateur doit la décider. |
| Quota par défaut d'un rôle sans quota réglé | `labo.quota-defaut.environnements` | 2 environnements | 0 à 20 | Environnements permis par rôle sans quota réglé (un quota réglé l'emporte). 0 : aucun. |
| Quota par défaut d'un rôle sans quota réglé : RAM | `labo.quota-defaut.ram` | 16 Go | 0 à 512 | RAM réservée au plus (toutes les VM, allumées ou non) pour un rôle du labo sans quota réglé. |
| Quota par défaut d'un rôle sans quota réglé : durée | `labo.quota-defaut.duree` | 30 jours | 1 à 365 | Durée maximale d'un environnement pour un rôle sans quota réglé. |
| Taille S : vCPU | `labo.taille.s.vcpu` | 2 vCPU | 1 à 64 | vCPU d'une VM seule de taille S. |
| Taille S : RAM | `labo.taille.s.ram` | 2 Go | 1 à 512 | RAM d'une VM seule de taille S. |
| Taille M : vCPU | `labo.taille.m.vcpu` | 2 vCPU | 1 à 64 | vCPU d'une VM seule de taille M. |
| Taille M : RAM | `labo.taille.m.ram` | 4 Go | 1 à 512 | RAM d'une VM seule de taille M. |
| Taille L : vCPU | `labo.taille.l.vcpu` | 4 vCPU | 1 à 64 | vCPU d'une VM seule de taille L. |
| Taille L : RAM | `labo.taille.l.ram` | 8 Go | 1 à 512 | RAM d'une VM seule de taille L. |
| Compte Guacamole d'une personne | `labo.guacamole.compte` | Adresse e-mail | — | Compte Guacamole qui reçoit la connexion d'une VM du labo : adresse e-mail ou identifiant (avant « @ »). |
| Serveur MCP (Claude) | `labo.mcp.actif` | Activé | — | Claude Code : labo, lecture de l'infrastructure et gestes sur les VM (point /mcp, clé personnelle). |
| Attente d'une tâche par Claude | `labo.mcp.attente` | 90 s | 0 à 600 | Attente de la fin d'une création ou d'une tâche avant de répondre à Claude ; au-delà, il suit l'état. |
| Intervalle de suivi d'une tâche par Claude | `labo.mcp.sondage` | 3 s | 1 à 60 | Temps entre deux lectures de l'état pendant cette attente. |
| VM lues par un historique de Claude | `labo.mcp.historique-max` | 300 VM | 1 à 5000 | VM et LXC lus au plus par un appel get_history (allGuests) ou get_peaks ; au-delà, le reste est compté. |
| Nœuds lus en parallèle par Claude | `labo.mcp.noeuds-lectures-paralleles` | 4 nœuds | 1 à 16 | list_nodes : nœuds dont le matériel est lu en même temps. |
| Seuil d'une VM à ses vCPU (pics) | `labo.mcp.pics-seuil` | 95 % | 50 à 100 | get_peaks : une VM compte comme à son nombre de vCPU quand elle en utilise au moins cette part. |

### Clients

Ce groupe relie {app} aux outils de vos clients : connecteurs Semaphore, Guacamole et Uptime Kuma ([Intégrations](integrations.md)). Il règle aussi [l'accueil et les fiches des clients](clients.md), le suivi des [opérations lancées](clients.md#operations) et l'[assistant de déploiement](clients-admin.md#deployer-un-nouveau-client).

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Datacenters des clients | `clients.datacenters` | (vide) | 400 caractères au plus | Datacenters des clients, séparés par des virgules ; seuls leurs pools entrent au registre. Vide : aucun. |
| Délai d'un appel à Semaphore, Guacamole ou Uptime Kuma | `clients.connecteurs.delai` | 5 s | 2 à 120 | Temps laissé à un connecteur (et au bouton Tester) ; au-delà, l'appel échoue. |
| Réutilisation du jeton Guacamole | `clients.guacamole.duree-jeton` | 30 min | 1 à 720 | Réutilisation du jeton Guacamole du compte de service, sous le délai d'inactivité de Guacamole (60 min). |
| Relecture des sondes Uptime Kuma | `clients.uptime-kuma.cache` | 30 s | 0 à 600 | Intervalle minimal entre deux lectures d'Uptime Kuma. 0 : à chaque affichage. |
| Relecture des sondes Gatus | `clients.gatus.cache` | 30 s | 0 à 600 | Intervalle minimal entre deux lectures de l'API de Gatus. 0 : à chaque affichage. |
| Relecture de Terrakube | `clients.terrakube.cache` | 300 s | 0 à 3600 | Intervalle minimal entre deux lectures des espaces de travail et des états OpenTofu dans Terrakube. 0 : à chaque affichage. |
| Source des sondes | `clients.sondes.source` | Automatique | — | Source lue pour la tuile des sondes en ligne, la fiche client et les contrôles. Automatique : Gatus s'il est réglé, sinon Uptime Kuma. |
| Rafraîchissement du journal d'une tâche Semaphore | `clients.semaphore.rafraichissement` | 2 s | 1 à 30 | Intervalle de relecture d'une tâche Semaphore en cours suivie en direct. |
| Relecture des sauvegardes et des tâches Semaphore des clients | `clients.app.cache` | 60 s | 0 à 3600 | Intervalle minimal entre deux lectures des sauvegardes et tâches Semaphore des pages clients. 0 : toujours. |
| Début du nom des templates Semaphore de mise à jour | `clients.maj.modele` | (vide) | 60 caractères au plus | Début du nom des templates de mise à jour (colonne « Dernière mise à jour »). Vide : non calculée. |
| Étiquette de la VM de l'application | `clients.etiquette-application` | `app` | 40 caractères au plus | Étiquette Proxmox qui désigne la VM de l'application d'un client, en plus de « app » et « application ». |
| Variable de la version cible des mises à jour | `clients.maj.variable-version` | `version_cible` | 60 caractères au plus | Paramètre d'une « Mise à jour » qui porte la version, reprise par la fiche après réussite. Vide : jamais. |
| Canaux de versions : Liste des canaux | `clients.versions.canaux` | (vide) | 1000 caractères au plus | Nom, couleur et majeure de chaque canal, dans l'ordre d'affichage ; une version plus ancienne va à la plus petite majeure. |
| Tâches Semaphore lues pour les clients | `clients.semaphore.taches` | 200 | 20 à 200 | Tâches Semaphore les plus récentes lues pour la dernière mise à jour et l'historique des clients. |
| Lignes de l'historique d'un client | `clients.historique.lignes` | 150 | 20 à 1000 | Lignes au plus de l'onglet Historique d'une fiche client (audit, tâches Proxmox et Semaphore). |
| Comptes automatiques | `clients.historique.automatiques` | `system, wilco, semaphore` | 400 caractères au plus | Comptes affichés « Automatique » dans l'historique d'un client, séparés par des virgules. |
| Lignes par bloc de la synthèse d'un client | `clients.fiche.lignes` | 5 | 1 à 20 | Lignes au plus de « Dernières opérations » dans la synthèse d'une fiche client. |
| Suivi des tâches lancées pour les clients | `clients.operations.suivi` | 5 s | 2 à 300 | Intervalle de relecture des tâches Semaphore des clients, même sans page ouverte. |
| Tâches montrées dans l'onglet Opérations d'un client | `clients.operations.lancements` | 20 | 5 à 200 | Tâches lancées depuis l'application listées dans l'onglet Opérations d'une fiche client, en cours d'abord. |
| Environnement Semaphore des règles de déploiement | `clients.deploiement.environnement` | (vide) | 100 caractères au plus | Environnement Semaphore des règles de l'assistant de déploiement. Lu, jamais modifié. |
| Réseau des clients : zone SDN | `clients.reseau.zone` | `clients` | 8 caractères au plus | Zone SDN de Proxmox où OpenTofu crée les VLAN des zones d'un nouveau client. |
| Réseau des clients : template Semaphore | `clients.reseau.template-semaphore` | (vide) | 100 caractères au plus | Template OpenTofu de Semaphore qui déploie le réseau d'un client ; il doit attendre la confirmation du plan avant d'appliquer. |
| Réseau des clients : organisation Terrakube | `clients.reseau.organisation-terrakube` | (vide) | 100 caractères au plus | Organisation Terrakube qui garde l'espace de travail de chaque client (« cl- » suivi de son n°). |
| Réseau des clients : modèle de job Terrakube | `clients.reseau.modele-terrakube` | (vide) | 100 caractères au plus | Modèle de job Terrakube lancé pour le réseau d'un client : plan, approbation, puis application. |
| Réseau des clients : dépôt du module OpenTofu | `clients.reseau.depot-module` | (vide) | 300 caractères au plus | Dépôt git du module « réseau d'un client », donné à l'espace de travail Terrakube créé pour un nouveau client. Vide : Terrakube ne crée pas d'espace. |
| Réseau des clients : dossier du module | `clients.reseau.dossier-module` | `/` | 200 caractères au plus | Dossier du module dans son dépôt. |
| Réseau des clients : branche du module | `clients.reseau.branche-module` | `main` | 100 caractères au plus | Branche (ou étiquette) du module, figée pour tous les clients. |
| Machines des clients : taille S | `clients.machines.taille-s` | `1/2/20` | 20 caractères au plus | Cœurs, Go de RAM et Go de disque d'une machine S de « Composer un environnement », séparés par « / ». |
| Machines des clients : taille M | `clients.machines.taille-m` | `2/4/40` | 20 caractères au plus | Cœurs, Go de RAM et Go de disque d'une machine M, séparés par « / ». |
| Machines des clients : taille L | `clients.machines.taille-l` | `4/8/80` | 20 caractères au plus | Cœurs, Go de RAM et Go de disque d'une machine L, séparés par « / ». |
| Paquets d'application : template Semaphore | `clients.paquets.template-semaphore` | (vide) | 100 caractères au plus | Playbook Ansible de Semaphore qui télécharge un paquet, vérifie sa somme et lance la commande de sa fiche sur une machine du client. |
| Paquets d'application : taille maximale | `clients.paquets.taille-max` | 500 Mo | 1 à 4096 | Taille au-delà de laquelle une archive de paquet n'est pas téléchargée. |
| Paquets d'application : template de vérification | `clients.paquets.template-verification` | (vide) | 100 caractères au plus | Playbook Ansible de Semaphore qui télécharge un paquet sans l'installer et rend sa somme SHA-256 et sa fiche (marques WILCO_PAQUET_SHA256= et WILCO_PAQUET_FICHE=). |
| Sauvegardes des clients : stockage | `clients.sauvegarde.stockage` | (vide) | 100 caractères au plus | Stockage de sauvegarde (PBS ou NAS) de la sauvegarde programmée du pool d'un client composé ; vide : « Composer » ne propose pas de sauvegarde. |
| Sauvegardes des clients : heure | `clients.sauvegarde.heure` | `02:00` | 5 caractères au plus | Heure de la sauvegarde de chaque nuit proposée par « Composer un environnement », au format HH:mm. |
| Sauvegardes des clients : jours gardés | `clients.sauvegarde.jours` | 14 jours | 1 à 365 | Nombre de jours de sauvegardes gardés (rétention quotidienne) proposé par « Composer un environnement ». |
| Ressources des clients : seuil CPU | `clients.ressources.cpu` | 90 % | 1 à 100 | Seuil proposé par « Composer un environnement » au-delà duquel le CPU d'une machine alerte. |
| Ressources des clients : seuil RAM | `clients.ressources.ram` | 90 % | 1 à 100 | Seuil proposé par « Composer un environnement » au-delà duquel la RAM d'une machine alerte. |
| Réseau des clients : zones | `clients.reseau.zones` | `Security:sec;Front:front;Back:back` | 200 caractères au plus | Les 3 zones du réseau d'un client, « nom:suffixe » séparés par « ; », dans l'ordre : la première reçoit le pare-feu, la deuxième l'application, la troisième la base. Le suffixe (6 lettres ou chiffres au plus) suivi du n° du client nomme le VNet de la zone. |
| Réseau des clients : base des VLAN | `clients.reseau.base-vlan` | 2000 | 0 à 3101 | VLAN d'une zone : base + 10 × n° du client + rang de la zone (1 à 3). |
| Réseau des clients : préfixe des plages | `clients.reseau.prefixe` | `172.16` | 7 caractères au plus | Deux premiers octets « A.B » des plages : la zone Z du client n° N a la plage A.(B + Z).N.0/24, passerelle en .1. |
| Ressources des clients : seuil disque | `clients.ressources.disque` | 85 % | 1 à 100 | Seuil proposé par « Composer un environnement » au-delà duquel le disque d'une machine alerte. |
| Règles de déploiement validées | `clients.deploiement.regles-validees` | Désactivé | — | Règles de Semaphore vérifiées : retire le bandeau « règles à valider » de l'assistant. |
| Relecture des contrôles des clients | `clients.controles.intervalle` | 30 min | 5 à 1440 | Intervalle de relecture en fond des contrôles de chaque client actif. |
| Template Semaphore de vérification du VPN | `clients.controles.template-vpn` | (vide) | 100 caractères au plus | Template qui vérifie le VPN d'un client (tunnel, ping), lancé par « Vérifier le VPN ». Vide : non vérifié. |
| Template Semaphore de lecture des règles du pare-feu | `clients.controles.template-pare-feu` | (vide) | 100 caractères au plus | Template qui affiche les règles du pare-feu (repères BEGIN / END), lancé par « Relire les règles ». Vide : non lues. |
| Template Semaphore du test de restauration | `clients.controles.template-restauration` | (vide) | 100 caractères au plus | Template du test de restauration (jamais lancé ici) : date de sa dernière réussite. Vide : non suivi. |
| Test de restauration trop ancien : orange | `clients.controles.restauration-orange` | 90 jours | 1 à 3650 | Jours depuis le dernier test de restauration réussi au-delà desquels il passe en orange. |
| Environnement Semaphore modèle | `clients.controles.environnement-modele` | (vide) | 100 caractères au plus | Environnement Semaphore modèle, comparé à chaque client (onglet Contrôles). Lu, jamais modifié. |
| Variables propres à chaque client | `clients.controles.variables-ignorees` | (vide) | 600 caractères au plus | Variables jamais comparées au modèle (« * » = joker, ex. « vpn_* »). |
| Dernière version de l'application | `clients.controles.derniere-version` | (vide) | 40 caractères au plus | Version proposée aux clients de son canal (« 1.2.0 »). Vide : la plus haute connue du canal (registre, labo, modèle). |
| Certificat qui expire : orange | `clients.controles.certificat-orange` | 30 jours | 1 à 365 | Jours avant l'expiration du certificat TLS d'un client (lu par Uptime Kuma) sous lesquels il passe en orange. |
| Certificat qui expire : rouge | `clients.controles.certificat-rouge` | 7 jours | 0 à 365 | Jours avant l'expiration sous lesquels il passe en rouge (au plus le seuil orange). |
| Disque d'une VM client : orange | `clients.controles.disque-orange` | 85 % | 1 à 100 | Occupation d'un volume d'une VM client (agent QEMU) à partir de laquelle il passe en orange. |
| Disque d'une VM client : rouge | `clients.controles.disque-rouge` | 95 % | 1 à 100 | Occupation à partir de laquelle il passe en rouge (au moins le seuil orange). |
| Étiquette Uptime Kuma du client | `clients.controles.etiquette-kuma` | `client` | 60 caractères au plus | Étiquette Uptime Kuma qui porte le code du client (« client » = « acme »). Vide : filtre seul. |
| Familles des services | `clients.controles.familles-services` | `API=api;Base=mariadb,mysql,sql,base,db;Web=web,http` | 400 caractères au plus | Famille d'un service selon le nom de sa sonde : « Famille=mot,mot ; … » (la première qui correspond). |
| Relecture de la disponibilité sur 30 jours | `clients.controles.disponibilite-30j` | 60 min | 1 à 1440 | Durée de réutilisation de la disponibilité sur 30 jours d'une sonde (badge Uptime Kuma) avant relecture. |
| Variable de l'adresse de l'application du client | `clients.controles.variable-adresse` | `app_url` | 60 caractères au plus | Variable Semaphore de l'adresse de l'application du client : certificat et DNS vérifiés. |
| Variable de la version de l'application du client | `clients.controles.variable-version` | `app_version` | 60 caractères au plus | Variable Semaphore du client qui porte la version de l'application installée : lue à l'import, tenue à jour par la fiche. |
| Variable des IP publiques du client | `clients.controles.variable-ip-publiques` | `public_ips` | 60 caractères au plus | Variable Semaphore des IP publiques du client (liste ou texte) : réseau et DNS attendus. |
| Variable des règles NAT du client | `clients.controles.variable-nat` | `nat_rules` | 60 caractères au plus | Variable Semaphore des règles NAT du client (« 203.0.113.24:443 → 10.20.30.11:443 »). |
| Variable de la liste blanche du client | `clients.controles.variable-liste-blanche` | `whitelist` | 60 caractères au plus | Variable Semaphore du client qui donne les IP ou réseaux autorisés à joindre son application. |
| Variable des pairs VPN du client | `clients.controles.variable-pairs-vpn` | `vpn_peers` | 60 caractères au plus | Variable Semaphore des pairs VPN du client (première adresse pingée). |
| Variable de la fenêtre de maintenance | `clients.controles.variable-fenetre` | `maintenance_window` | 60 caractères au plus | Variable Semaphore lue si la fiche n'a pas de fenêtre de maintenance (« mar,jeu 20:00-23:00 »). |
| Variable des contacts du client | `clients.controles.variable-contacts` | `contacts` | 60 caractères au plus | Variable Semaphore lue si la fiche n'a pas de contact (texte ou liste de textes). |
| Template Semaphore « Relancer l'application » | `clients.operateur.template-relance` | (vide) | 100 caractères au plus | Template qui relance les services de l'application d'un client (« Relancer l'application »). Vide : bouton masqué. |
| Template Semaphore « Relancer le VPN » | `clients.operateur.template-vpn` | (vide) | 100 caractères au plus | Template qui relance le VPN d'un client (bouton du carré VPN). Vide : bouton masqué. |
| Attente de chaque VM de « Tout redémarrer » | `clients.operateur.attente-vm` | 600 s | 30 à 3600 | Attente maximale de chaque VM pendant « Tout redémarrer », « Tout éteindre » ou « Tout démarrer ». |
| Variable des unités du client | `clients.operateur.variable-unites` | `units` | 60 caractères au plus | Variable Semaphore du client qui donne son nombre d'unités (carte « Le client »). Absente : « — ». |
| Jours de disponibilité par service | `clients.operateur.disponibilite-jours` | 30 jours | 7 à 90 | Jours de disponibilité des services montrés (onglet Contrôles). |
| Disponibilité d'un jour : vert | `clients.operateur.disponibilite-verte` | 99.5 % | 50 à 100 | Disponibilité d'un jour à partir de laquelle sa barre est verte. |
| Disponibilité d'un jour : orange | `clients.operateur.disponibilite-orange` | 95 % | 0 à 100 | Disponibilité à partir de laquelle la barre est orange, rouge en dessous (au plus le seuil vert). |
| Mois de disponibilité gardés | `clients.operateur.disponibilite-mois` | 12 mois | 1 à 36 | Mois gardés de la disponibilité moyenne de chaque service (onglet Contrôles, une pastille par mois). |
| Adresse de Guacamole pour la fiche client | `clients.acces.guacamole-url` | (vide) | 300 caractères au plus | Adresse de Guacamole (bouton « Guacamole » de la fiche client). Vide : bouton masqué. |
| Modèle du lien Guacamole d'une VM | `clients.acces.guacamole-lien` | `{base}/#/client/{vm}` | 300 caractères au plus | Lien Guacamole d'une VM : {base}, {vm}, {ip}, {client}. |
| Port RDP des VM des clients | `clients.acces.rdp-port` | 3389 | 1 à 65535 | Port écrit dans le fichier .rdp de la fiche client (adresse : première IP de la VM, par l'agent QEMU). |
| Nom d'utilisateur du fichier RDP | `clients.acces.rdp-utilisateur` | (vide) | 100 caractères au plus | Utilisateur du fichier .rdp (« DOMAINE\support », {client} = code). Vide : demandé à la connexion. |
| Lien du client dans le portail | `clients.acces.portail-lien` | (vide) | 300 caractères au plus | Adresse de la fiche du client dans le portail ({client} = code). Vide : bouton masqué. |

### Notifications

Ce groupe règle les mails, les cartes Teams et les tickets Odoo ([Intégrations](integrations.md)). Deux pages s'ouvrent en tête du thème : [Configuration des notifications](#configuration-des-notifications) et [Mail de rapport](#mail-de-rapport).

**Alertes de Proxmox** montre, pour chaque datacenter, où partent les alertes que Proxmox envoie lui-même : à une adresse, ou à root de l'hôte.

- L'interrupteur ouvre une fenêtre qui reprend l'adresse d'alerte de {app} et propose un mail d'essai. Il faut armer.
- {app} pose alors dans Proxmox, à son nom, une cible sendmail (le relais de l'hôte) et une règle « toutes gravités ». Il n'y écrit rien d'autre, et aucun secret. Couper l'interrupteur les retire.
- {app} garde ses propres alertes, à côté.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Messagerie : port web de la boîte d'essai | `notifications.boite-essai.port` | 8025 | 1 à 65535 | Port de l'interface web (Mailpit ou MailHog) cherchée sur le serveur SMTP, pour dire que les mails restent dans une boîte d'essai. Seule une adresse privée est sondée. |
| Messagerie : délai de la recherche d'une boîte d'essai | `notifications.boite-essai.delai` | 2 s | 1 à 30 | Temps laissé à l'interface web du serveur SMTP pour répondre ; sans réponse, ce n'est pas une boîte d'essai. |
| Messagerie : réponse de la boîte d'essai gardée | `notifications.boite-essai.memoire` | 10 min | 1 à 1440 | Une recherche de boîte d'essai sert ce temps pour le même serveur et le même port ; un changement des réglages la refait aussitôt. |
| Délai d'un envoi | `notifications.delai` | 12 s | 1 à 120 | Temps laissé à chaque canal (messagerie, Teams, Odoo) pour accepter l'envoi. |
| Journal des notifications : entrées par page (maximum) | `notifications.journal.page-max` | 500 entrées | 10 à 5000 | Plafond d'une page du journal des notifications renvoyée par l'API. |
| Journal des notifications : entrées chargées à la fois | `notifications.journal.page` | 50 entrées | 10 à 5000 | Entrées lues à l'ouverture du journal des notifications et à chaque « charger plus ». |
| Résumé de la page Intégrations : période | `notifications.resume.jours` | 30 jours | 1 à 365 | Jours glissants comptés par les chiffres de la page Intégrations. |
| Seuil par défaut : durée avant d'alerter | `notifications.seuil.duree` | 1 min | 1 à 10080 | Un événement doit durer ce temps avant d'être envoyé (nœud hors ligne, quorum, HA). Une ligne du tableau peut le remplacer. |
| Seuil par défaut : remplissage | `notifications.seuil.remplissage` | 80 % | 1 à 100 | Nœuds (CPU, RAM au pic) et stockages au-delà de ce taux : rapport de la semaine et notifications. |
| Seuil par défaut : échéance | `notifications.seuil.echeance` | 30 jours | 1 à 365 | Certificat, datastore plein, environnement du labo : prévenir ce nombre de jours avant. |
| Seuil par défaut : répétitions | `notifications.seuil.repetitions` | 5 fois | 1 à 1000 | Nombre de fois (connexions refusées en une heure) avant de prévenir. |
| Envoi immédiat : événements regardés toutes les | `notifications.moteur.intervalle` | 60 s | 15 à 3600 | Intervalle du moteur qui envoie les événements cochés « Dès qu'il arrive ». |
| Message « Rétabli » à la fin d'un événement | `notifications.retabli` | Activé | — | Quand un événement déjà envoyé prend fin, un message « Rétabli » part vers les mêmes systèmes. Un datacenter illisible n'est jamais compté comme rétabli. |
| Coupure des notifications d'un datacenter : au plus | `notifications.coupure.max-heures` | 24 h | 1 à 72 | Durée maximale de « Couper les notifications » sur la fiche d'un datacenter (1 h, 4 h, jusqu'à 8 h) ; un choix plus long s'arrête à cette durée. |
| Cloche : lignes lues gardées | `notifications.cloche.lues` | 7 jours | 1 à 90 | Jours où une ligne lue reste dans le panneau de la cloche, sous « Lues ». |
| Cloche : relue toutes les | `notifications.cloche.intervalle` | 60 s | 15 à 3600 | Intervalle de relecture de la cloche de l'en-tête ; elle est aussi relue à chaque changement de page. |
| Cloche : sources lentes relues toutes les | `notifications.cloche.sources` | 30 s | 15 à 3600 | Intervalle entre deux lectures, en arrière-plan, des sources lentes de la cloche (alertes des clients, rappels de Déménager) ; la cloche sert toujours la dernière lecture. |
| Cloche : nouvelle lecture quand une source se prépare | `notifications.cloche.attente` | 3 s | 1 à 60 | Attente avant de relire la cloche quand une de ses sources n'a pas encore fini sa première lecture (après un redémarrage de l'API). |
| Rappel si toujours en cours après | `notifications.rappel.heures` | 0 h | 0 à 720 | Un événement déjà envoyé et toujours en cours est rappelé aux mêmes systèmes après ce délai, puis à chaque délai écoulé. 0 : jamais. |
| Webhook : délai d'un essai | `notifications.webhook.delai` | 10 s | 1 à 120 | Temps laissé à un webhook sortant pour accepter un envoi, à chaque essai. |
| Webhook : nouvelles tentatives | `notifications.webhook.tentatives` | 2 fois | 0 à 10 | Essais de plus quand un webhook ne répond pas ou renvoie une erreur 5xx ; un refus (4xx) n'est pas retenté. |
| Webhook : pause entre deux essais | `notifications.webhook.pause` | 5 s | 0 à 300 | Attente avant chaque nouvelle tentative d'un webhook sortant. |
| Webhooks personnels : hôtes internes permis | `notifications.webhooks-personnels.hotes-internes` | (vide) | 1000 caractères au plus | Hôtes du réseau interne (noms exacts, séparés par des virgules) vers lesquels une personne peut faire partir ses notifications ; vide : aucun. |
| Webhooks personnels : délai pour résoudre le nom | `notifications.webhooks-personnels.dns` | 3 s | 1 à 30 | Temps laissé au DNS pour résoudre l'hôte d'un webhook personnel (à l'essai et à l'envoi) ; passé ce délai, le nom est refusé sans rien envoyer. |
| Mail de rapport : envoyé | `rapport.mail.actif` | Activé | — | Le rapport de la semaine part au jour et à l'heure réglés, par la messagerie. Mise en page : Paramètres › Notifications › Mail de rapport. |
| Mail de rapport : jour | `rapport.mail.jour` | Lundi | — | Jour de l'envoi ; le rapport couvre les 7 jours d'avant. |
| Mail de rapport : heure | `rapport.mail.heure` | 8 h | 0 à 23 | Heure de l'envoi (heure du serveur). |
| Mail de rapport : créneau manqué envoyé pendant | `rapport.mail.rattrapage` | 12 h | 1 à 72 | API arrêtée à l'heure de l'envoi : le rapport part à son redémarrage dans ce délai, jamais après. |
| Mail de rapport : essais d'envoi par semaine | `rapport.mail.essais` | 3 | 1 à 10 | Un envoi programmé en échec (serveur de mail injoignable, envoi coupé) est retenté jusqu'à ce nombre d'essais dans le même créneau. |
| Mail de rapport : pause entre deux essais | `rapport.mail.essais-pause` | 15 min | 1 à 120 | Temps laissé entre deux essais d'envoi programmé du même créneau. |
| Mail de rapport : destinataires | `rapport.mail.destinataires` | (vide) | 1000 caractères au plus | Adresses séparées par des virgules. Vide : les destinataires de la messagerie. |
| Mail de rapport : datacenters | `rapport.mail.datacenters` | (vide) | 1000 caractères au plus | Identifiants des datacenters du rapport, séparés par des virgules. Vide : tous. |
| Mail de rapport : version courte | `rapport.mail.court` | Désactivé | — | Titre, cercles, recommandation et bouton seulement. |
| Mail de rapport : chiffres relus toutes les | `rapport.mail.relecture` | 6 h | 1 à 48 | Les chiffres (historiques des nœuds, des VM et des stockages) sont relus en fond à cet intervalle, puis juste avant l'envoi. |
| Sauvegardes : VM en retard au-delà de | `rapport.mail.sans-sauvegarde` | 24 h | 1 à 720 | Suivi quotidien : une VM dont la dernière sauvegarde est plus ancienne est citée dans Rapports › Sauvegardes (réglable sur place), l'onglet Sauvegardes d'un datacenter et le mail de rapport. L'alerte « VM sans sauvegarde » (Configuration des notifications) a son propre seuil. |
| Mail de rapport : stockage plein sous | `rapport.mail.plein-sous` | 30 jours | 1 à 365 | Un stockage qui sera plein avant ce délai (pente du mois) est cité dans « À faire bientôt ». |
| Mail de rapport : lectures simultanées | `rapport.mail.lectures-simultanees` | 4 | 1 à 16 | Historiques lus à la fois sur un datacenter pendant la relecture des chiffres. |
| Mail de rapport : longueur de la recommandation de l'IA | `rapport.mail.ia-longueur` | 600 jetons | 100 à 4000 | Jetons au plus de la réponse de l'IA pour la recommandation de la semaine. |

#### Configuration des notifications {#configuration-des-notifications}

Cette page (`/settings/notifications`) dit quel événement fait une notification, vers quel système et à quel seuil. **Choisir les événements →**, sur un webhook d'Intégrations, y mène aussi.

- Les **seuils par défaut**, en haut, fixent la durée avant d'alerter, le remplissage, l'échéance et les répétitions (réglages `notifications.seuil.*`). Sur une ligne, un **Seuil** gris suit le défaut et un bleu lui est propre. Sa croix revient au défaut.
- **Santé** affiche l'alerte sur la page [Santé](sante.md). **Rapport** la cite dans le [mail de rapport](#mail-de-rapport). **Dès qu'il arrive** l'envoie tout de suite.
- **Vers** choisit les systèmes réglés dans [Intégrations](integrations.md) et les webhooks sortants.
- Un événement n'est envoyé qu'une fois, sans répétition tant qu'il dure. Sans système réglé, vos choix sont gardés et partiront dès qu'un le sera.
- **En cours** montre ce que le moteur voit, depuis quand, et pourquoi chaque événement est parti ou non, par exemple *attend son seuil : 3 min sur 5*.
- Un nœud hors ligne ou en maintenance tait ses autres notifications. Une vérification décochée dans **Santé** n'apparaît plus sur la page [Santé](sante.md).

##### Ce qui arrive dans la cloche {#evenements-de-la-cloche}

- Tout événement envoyé arrive aussi dans la cloche. Chacun peut y couper une famille dans Mon compte.
- Les constats de la famille Sauvegardes (datastore PBS bientôt plein, VM sans sauvegarde) y arrivent dès que **Santé** est coché sur leur ligne, même sans **Dès qu'il arrive** ni système.
- **Passage avec avertissements** va d'office à la cloche seule, sans mail ni Teams. Décochez **Dès qu'il arrive** sur sa ligne pour le retirer.
- **Chaque passage (bilan)** n'y va jamais, seulement par mail ou par webhook.
- **Demande de droits expirée** prévient une fois l'admin dont la demande de retrait ou de don d'admin est restée 24 h sans confirmation. Le mail et Teams sont à cocher.

Voici les événements de chaque groupe :

| Groupe | Événements |
|---|---|
| Infrastructure | Nœud hors ligne, quorum perdu, nœud au-dessus du seuil (CPU, RAM), stockage ou Ceph rempli, ressource HA en erreur, certificat qui expire, mises à jour en attente |
| Sauvegardes | Passage en échec, non lancé, avec avertissements ; **chaque passage (bilan)**, le [mail de sauvegarde](outils.md#mail-de-sauvegarde) ; datastore PBS bientôt plein, VM sans sauvegarde |
| Opérations | Tâche Proxmox en échec, maintenance finie ou suspendue, VM verrouillée trop longtemps, conteneur Docker arrêté ou en échec, hôte Docker illisible |
| Labo et clients | Environnement du labo qui expire, demande de prolongation, vérification d'un client en échec |
| Sécurité | Connexion locale refusée ou bloquée, clé API/MCP créée ou révoquée, demande d'armement, nouvelle personne sans droit, connexion par un compte de secours |

#### Mail de rapport {#mail-de-rapport}

Cette page (`/settings/report-mail`) règle le mail de la semaine : à qui il part, quand, et ce qu'il contient. Chaque objet du mail est cliquable.

- En haut, réglez l'envoi. Sans destinataire, le mail va aux destinataires de la messagerie. Sans datacenter coché, il les couvre tous.
- **Aperçu** montre le mail avec les chiffres de la dernière semaine. **Envoyer un essai** l'envoie à une adresse de votre choix.
- Glissez un objet de la gauche dans le mail, ou cliquez-le pour l'ajouter à la fin. **Deux colonnes** en met deux côte à côte.

##### Les objets du mail {#objets-du-mail}

- **Rapport de la semaine** (titre, période, datacenters, PBS et VM), **Sauvegardes**, **Utilisation par datacenter** et **Ce qui a changé** donnent les chiffres. **Cercles** montre un anneau par mot-clé.
- **Recommandation de la semaine** est écrite par l'IA d'après les chiffres, sans qu'aucun nom lui soit envoyé. Sans clé, c'est la règle la plus urgente.
- **Au-dessus du seuil** montre un carré par nœud, à son pic. **Les plus gourmandes** liste les VM, par datacenter ou sur tout le parc.
- **À voir** reprend les points de la Santé cochés **Rapport**. **À faire bientôt** annonce les stockages bientôt pleins, les paquets, les certificats et le labo.
- **Capacité** montre le CPU, la RAM et le stockage en manque ou sans tendance connue, le p95 du mois et « plein dans ~N mois », comme Rapports › Charge.
- **Texte** et **HTML libre** acceptent les mots-clés. **Ouvrir {app}** est un bouton, absent si aucune adresse publique n'est réglée.

##### Les mots-clés {#mots-cles}

- Un mot-clé est un chiffre ou un texte calculé à chaque envoi, comme `{{points_a_voir}}` ou `{{paquets}}`. Il se place dans un texte, un cercle ou le HTML.
- Des mots-clés sont fournis pour les périodes, les datacenters, les PBS, les sauvegardes, les certificats et le labo. **Nouveau mot-clé** crée le vôtre et montre sa valeur sur les derniers chiffres lus.
- Un mot-clé utilisé dans le mail ne se supprime pas.

### Interface

Ce groupe règle la fréquence de rafraîchissement, la taille des listes et les seuils d'affichage des pages, dont le [Dashboard](dashboard.md), les [datacenters et nœuds](datacenters.md) et les [listes déroulantes](navigation.md#listes-deroulantes-et-filtres).

**Thèmes** (réglage « Apparence ») :

- L'aperçu suit le thème survolé ou choisi. Rien n'est enregistré avant **Enregistrer**.
- Le thème de base « wilco » est celui d'une installation neuve, et son nom est réservé. Un thème choisi qui n'existe plus laisse la place au thème par défaut.
- **Ajouter un thème** prend un `.zip`, sur le modèle du dossier `themes/` (`wilco.zip`, `GUIDE-IA.md`). Son contenu est décrit dans [Thèmes](themes.md).
- La bulle décorative des cartes de la page Datacenters n'apparaît que si le thème garde les formes (`shapes`) pour cette page.
- Un `.zip` déposé dans le dossier des thèmes du serveur (`/app/data/themes`) est importé au démarrage de l'API ou par **Relire le dossier**. Le bilan dit ce qui est ajouté, remplacé ou refusé, et pourquoi.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Carte « Pour commencer » fermée | `interface.pour-commencer.ferme` | Désactivé | — | Cachée du tableau de bord quand elle est cochée ; décochez pour la revoir. |
| Langue par défaut | `interface.langue` | Français | — | Langue de l'interface pour qui n'a pas choisi la sienne ; chacun la change pour lui-même. |
| Espace Clients | `interface.espace-clients` | Désactivé | — | Affiche l'espace Clients (menu, recherche, aide, tuiles du tableau de bord) aux personnes qui y ont droit. Désactivé : il est masqué, rien n'est supprimé. Recharger la page après le changement. |
| Apparence : thème par défaut | `interface.theme` | `wilco` | 40 caractères au plus | Page de connexion, mails, et qui n'a pas choisi le sien ; chacun le change pour lui-même. |
| Apparence : mouvement de l'indicateur de chargement | `apparence.chargement.mouvement` | Suivre le thème | — | Mouvement de l'indicateur de chargement : Bascule (il balance de 30° au plus, de moins en moins, puis se stabilise), Tour complet (il tourne sur lui-même) ou Immobile. « Suivre le thème » laisse le thème choisi décider (Bascule sans réglage de sa part). Un système en mouvement réduit le garde toujours immobile. |
| Barre des actions groupées : en bas ou en haut | `interface.barre-groupee.position` | En bas | — | Place de la barre des actions groupées pour qui n'a pas choisi la sienne : en bas de l'écran, ou en haut par-dessus les chiffres clés de la page ; chacun la change dans Mon compte. |
| Période des maxima (« max 24 h ») | `interface.dashboard.periode-max` | 24 h | 1 à 35 | Période du maximum en pointillé sur chaque barre d'usage (« max 24 h »). Proxmox garde 35 h. |
| Rythme du direct | `interface.direct.rythme` | 1 s | 1 à 3600 | Intervalle de relecture des courbes en direct des tuiles et cartes (nœuds, VM, Ceph), tant qu'une page est ouverte : une mesure par intervalle, 1 s au plus vite, aussi long qu'on veut jusqu'à 1 h. Si une lecture dure plus longtemps, la suivante attend sa fin. Rien n'est enregistré. Remplace le réglage « Trafic par interface et IOPS d'une VM ». |
| Fenêtre par défaut | `interface.direct.fenetre` | 5 min | — | Durée des petites courbes et du détail à la première ouverture : 5, 15 ou 60 min ; chacun garde ensuite la sienne. |
| Mesures dans le rond | `interface.direct.mesures-rond` | 10 | 10 à 60 | Nombre de mesures dessinées dans le rond des tuiles CPU et RAM (fiche VM, nœud) : le rond part vide à l'ouverture de la page et se remplit au fil des mesures reçues, puis glisse. 10 au moins. |
| Moyenne du direct | `interface.direct.moyenne` | 5 min | 1 à 5 | Durée de la moyenne qui remplit la barre des tuiles CPU et RAM quand la courbe en direct est affichée (« moy. 5 min · max 24 h »). Calculée sur les relevés reçus depuis l'ouverture de la page (5 min gardées au plus). |
| Courbe du direct des tuiles | `interface.direct.courbe-tuile` | 2 min | 1 à 5 | Durée affichée par la petite courbe « Direct » des tuiles CPU et RAM (fiche VM, nœud, datacenter) : moins d'historique que la fenêtre par défaut des autres courbes. Le détail (clic) garde sa propre fenêtre. |
| Sauvegardes : croissance signalée | `interface.rapports.sauvegardes.croissance` | 10 % | 1 à 1000 | Croissance sur 30 jours d'une des plus grosses sauvegardes (Rapports › Sauvegardes) à partir de laquelle elle passe en orange. |
| Sauvegardes : taux en vert | `interface.rapports.sauvegardes.taux-vert` | 90 % | 1 à 100 | Part des VM protégées ou des passages réussis (Rapports › Sauvegardes) à partir de laquelle l'anneau est vert. |
| Sauvegardes : taux en orange | `interface.rapports.sauvegardes.taux-orange` | 70 % | 0 à 100 | Part à partir de laquelle l'anneau est orange (au plus le taux en vert) ; en dessous, il est rouge. |
| Vérification de l'inventaire | `interface.inventaire.verification` | 60 s | 15 à 600 | Intervalle de vérification en fond de la liste des VM ; la page n'est mise à jour que si elle a changé. |
| Mise à jour des chiffres de l'inventaire | `interface.inventaire.chiffres` | 10 min | 1 à 60 | Intervalle de mise à jour du CPU, de la RAM et de l'uptime affichés par l'inventaire, liste inchangée. |
| Relecture des maxima | `interface.dashboard.cache-max` | 5 min | 1 à 60 | Intervalle de lecture en fond de l'historique Proxmox pour les maxima. |
| Lectures simultanées des maxima | `interface.max.lectures-paralleles` | 4 lectures | 1 à 32 | Historiques lus en même temps par datacenter pour les maxima. |
| Relecture des changements de config en attente | `interface.inventaire.config-attente` | 5 min | 1 à 120 | Intervalle de lecture en fond des changements de config en attente des VM en marche (inventaire). La fiche relit à l'ouverture. |
| Lectures simultanées de la config en attente | `interface.inventaire.config-attente-lectures` | 4 lectures | 1 à 32 | VM lues en même temps par datacenter pour les changements de config en attente. |
| Changements montrés dans l'infobulle de la config en attente | `interface.inventaire.config-attente-infobulle` | 5 changements | 1 à 50 | Changements de config en attente listés au survol (inventaire, fiche VM) ; au-delà, « et N autres ». |
| Aide : résultats de la recherche dans le texte | `interface.aide.recherche-resultats` | 30 résultats | 5 à 200 | Résultats « dans le texte » au plus dans la recherche de l'aide (une ligne par section où figurent les mots saisis). |
| Aide : sections pour « Sur cette page » | `interface.aide.sommaire-sections` | 4 sections | 2 à 20 | Nombre de sections « ## » à partir duquel une page d'aide est « longue » et reçoit le sommaire « Sur cette page ». |
| Courbes : trou qui coupe le trait | `interface.graphiques.trou-pas` | 3 pas | 1 à 100 | Deux points d'une courbe plus éloignés que ce nombre de pas (l'écart habituel entre deux points) ne sont pas reliés : le trait est coupé au-dessus du trou. |
| Courbes : zones de survol | `interface.graphiques.zones-survol` | 240 zones | 20 à 2000 | Nombre de zones de survol au plus par courbe (la bulle de valeur) ; une courbe plus dense est survolée par zones réparties également. |
| Liens web : outils d'équipe | `interface.liens.outils` | (vide) | 1000 caractères au plus | Outils montrés en tête de la page Liens web (« Semaphore=https://semaphore.example.com, Grafana=https://grafana.example.com »). |
| Regroupement des relectures après un changement | `interface.relecture.regroupement` | 800 ms | 100 à 10000 | Délai de regroupement des relectures après un changement : une rafale, une relecture. |
| Rafraîchissement de la page Datacenters | `interface.datacenters.rafraichissement` | 30 s | 0 à 600 | Intervalle de relecture des pages Datacenters et des fiches. 0 : bouton Rafraîchir seulement. |
| Rafraîchissement du dashboard | `interface.dashboard.rafraichissement` | 30 s | 10 à 600 | Intervalle de relecture automatique des widgets du dashboard. |
| Délai de lecture du dashboard | `interface.dashboard.delai-lecture` | 8 s | 3 à 120 | Au-delà, le dashboard montre la dernière lecture avec « Données du … » au lieu d'attendre une source injoignable. |
| Relecture des widgets coûteux | `interface.dashboard.relecture-lente` | 5 min | 1 à 60 | Intervalle de relecture des widgets coûteux (Santé, Ceph, N+1, PBS, pilotage). |
| Repère de la capacité Ceph | `interface.ceph.repere` | 80 % | 50 à 99 | Repère sur la capacité brute de Ceph : jusqu'où remplir sans s'inquiéter. |
| Latence d'un OSD lent | `interface.ceph.osd-lent` | 50 ms | 1 à 10000 | Latence qui marque un OSD comme lent sur la page Ceph. |
| Fiche d'un nœud : relecture de Ceph | `interface.ceph.relecture` | 60 s | 5 à 3600 | Âge de la dernière lecture de Ceph au-delà duquel la fiche d'un nœud (onglet Disques) la relit ; la page Ceph, elle, relit dès 5 s, quel que soit ce réglage. |
| Page Ceph : relecture après une action | `interface.ceph.relecture-apres-action` | 15 s | 5 à 300 | Après une action sur un OSD, la page Ceph relit Ceph à cet intervalle tant qu'il n'est pas revenu sain. |
| Page Ceph : durée de la relecture après une action | `interface.ceph.relecture-apres-action-max` | 15 min | 1 à 120 | Au-delà, la page cesse de relire Ceph d'elle-même (« Relire Ceph » reste possible). |
| Seuil RAM du dashboard | `interface.dashboard.seuil-ram` | 80 % | 50 à 99 | Repère des barres de RAM, de la tendance et des seuils. |
| Seuil critique du dashboard | `interface.dashboard.seuil-critique` | 90 % | 50 à 100 | Second repère de « Face aux seuils ». |
| Historique minimal de la tendance | `interface.dashboard.tendance-min` | 14 jours | 3 à 180 | En dessous, la tendance ne projette rien. |
| Tendance : rythme calculé sur les N derniers jours | `interface.dashboard.tendance-jours` | 90 jours | 30 à 365 | Le rythme de la tendance RAM est la pente la plus raide entre les 30 derniers jours et ce nombre de jours (maxima de chaque jour). |
| VM aux vCPU peu utilisés | `interface.dashboard.vcpu-peu-utilises` | 10 % | 1 à 50 | CPU max 24 h sous lequel une VM est signalée « trop de vCPU ? ». |
| Tâches récentes sur la fiche d'un nœud | `interface.noeud.taches` | 50 tâches | 5 à 500 | Tâches montrées dans l'onglet Tâches de la fiche d'un nœud. |
| Fil des tâches de la fiche d'un datacenter | `interface.datacenter.fil-taches` | 5 tâches | 3 à 30 | Dernières tâches et prochaines (À venir) de la vue d'ensemble d'un datacenter, côte à côte. |
| Sauvegardes de la nuit : période regardée | `interface.datacenter.nuit-sauvegardes` | 24 h | 1 à 168 | Un échec de sauvegarde plus récent est « de la nuit » (fiche d'un datacenter et son lien vers l'inventaire). |
| VM les plus chargées de la fiche d'un datacenter | `interface.datacenter.vm-chargees` | 5 VM | 1 à 20 | VM montrées par liste (CPU, RAM) dans « VM les plus chargées » de la fiche d'un datacenter. |
| « À venir » de la fiche d'un datacenter | `interface.datacenter.a-venir` | 7 jours | 1 à 31 | Jours regardés par la carte « À venir » (sauvegardes et maintenances programmées) de la fiche d'un datacenter. |
| Tâches récentes sur la fiche d'un datacenter | `interface.datacenter.taches` | 50 tâches | 5 à 500 | Tâches montrées dans l'onglet Tâches de la fiche d'un datacenter (la page Tâches les montre toutes). |
| Tâches récentes sur la fiche d'une VM | `interface.vm.taches` | 100 tâches | 10 à 500 | Tâches Proxmox montrées dans l'onglet Tâches de la fiche d'une VM (celles d'avant une migration comprises). |
| Dernières tâches du résumé d'une VM | `interface.vm.taches-resume` | 5 tâches | 1 à 20 | Tâches listées sous « Dernières tâches » dans le résumé d'une VM ; l'onglet Tâches les montre toutes. |
| « Sa vie » d'une VM : événements lus | `interface.vm.vie` | 1000 événements | 100 à 5000 | Tâches Proxmox et opérations de {app} lues au plus pour « Sa vie » d'une VM (fiche d'une VM, VM supprimée), les plus récentes d'abord. |
| « Sa vie » d'une VM : gardée | `interface.vm.vie-cache` | 30 s | 0 à 600 | Durée pendant laquelle « Sa vie » d'une VM reste en mémoire : une page rouverte ne relit ni Proxmox ni le journal (0 : relue à chaque ouverture). |
| Opérations sur la fiche d'une VM | `interface.vm.operations` | 50 opérations | 10 à 500 | Dernières opérations numérotées montrées par « … » › Opérations de la fiche d'une VM ; « Tout voir » ouvre Tâches. |
| Jauges en orange | `interface.vm.seuil-orange` | 70 % | 1 à 100 | Occupation qui passe une jauge en orange : CPU et RAM d'une VM, anneaux et barres des pages, mail de rapport (hors seuils propres : Santé, Ceph, dashboard). |
| Jauges en rouge | `interface.vm.seuil-rouge` | 90 % | 1 à 100 | Occupation à partir de laquelle une jauge passe en rouge (au-dessus du seuil orange). |
| Dernière sauvegarde en orange sur la fiche d'une VM | `interface.vm.sauvegarde-orange` | 24 h | 1 à 8760 | Âge de la dernière sauvegarde réussie à partir duquel la pastille de l'onglet Sauvegardes passe en orange. |
| Relecture des VM supprimées de l'inventaire | `interface.inventaire.vm-supprimees` | 60 s | 0 à 3600 | Intervalle minimal entre deux recherches des VM supprimées qui ont encore une sauvegarde. 0 : toujours. |
| Seuil de « Redémarrée récemment » dans l'inventaire | `interface.inventaire.redemarree-heures` | 24 h | 1 à 720 | Une VM en marche depuis moins de ce nombre d'heures est « Redémarrée récemment » (filtre Statut de l'inventaire). |
| Délai d'affichage d'un modèle tout juste converti | `interface.inventaire.modele-delai` | 3 min | 1 à 30 | Après une conversion en modèle réussie, la VM reste affichée comme modèle pendant ce nombre de minutes si Proxmox la montre encore comme une VM. |
| VM qui reprend un n° : marge sur la date de création | `interface.inventaire.vm-reprise-marge` | 60 s | 0 à 3600 | Ce que {app} garde d'une VM (système lu, profils de pare-feu posés) avant la création de la VM actuelle du même n°, moins cette marge, est celui d'une VM supprimée : il est oublié. |
| Dernière sauvegarde en rouge sur la fiche d'une VM | `interface.vm.sauvegarde-rouge` | 48 h | 1 à 8760 | Âge de la dernière sauvegarde qui passe en rouge (aussi pour la Santé). |
| Tâches en cours d'une VM | `interface.vm.taches-en-cours` | 10 s | 2 à 300 | Intervalle de relecture des tâches en cours d'une VM, fiche ouverte. |
| SSH : utilisateur | `interface.vm.termius-utilisateur` | `root` | 64 caractères au plus | Utilisateur de la commande SSH copiée (ssh utilisateur@IP) : fiche VM, inventaire, Services. Vide : sans utilisateur. |
| Widgets au plus sur un dashboard | `interface.dashboard.max-widgets` | 30 widgets | 5 à 60 | Widgets au plus par mise en page (personnelle ou d'un rôle) : chacun ajoute des lectures. |
| Validité d'un lien d'affichage | `interface.murs.lien-jours` | 90 jours | 1 à 365 | Jours pendant lesquels le lien d'un écran mural ouvre le mur sans connexion ; un lien révoqué s'arrête aussitôt. |
| Lien d'affichage : créateur inactif | `interface.murs.lien-createur-jours` | 30 jours | 1 à 365 | Un lien créé par un compte Entra ID ou de configuration (droits tenus du jeton, inconnus de la base) est signalé dans la Santé quand ce compte n'a rien fait dans l'application depuis ce délai. |
| Lien d'affichage : vue gardée | `interface.murs.tele-cache` | 5 s | 0 à 60 | Une même vue d'écran mural est resservie ce délai aux écrans du même lien (mur inchangé) ; une révocation vaut toujours tout de suite ; 0 : recalculée à chaque affichage. |
| Durée d'une page d'un écran mural | `interface.murs.page-secondes` | 30 s | 5 à 600 | Secondes pendant lesquelles chaque page d'un écran mural reste affichée avant la suivante (un mur de plusieurs pages). |
| Durée du « Nouveau » d'un écran mural | `interface.murs.nouveau-secondes` | 60 s | 10 à 600 | Secondes pendant lesquelles une machine qui vient d'entrer en défaut reste sur fond bleu dans Machines à problème. |
| Colonnes d'une page d'un écran mural | `interface.murs.colonnes` | 3 colonnes | 2 à 4 | Colonnes d'une nouvelle page d'un écran mural, et d'un ancien mur sans colonnes, rangé en colonnes à sa première ouverture. |
| Délai pour annuler un geste | `interface.annuler.secondes` | 10 s | 3 à 60 | Secondes pendant lesquelles « Annuler » défait un geste sans confirmation (suppression d'un mur, rendu depuis la corbeille). |
| Corbeille : durée | `interface.corbeille.duree` | 30 jours | 1 à 365 | Jours pendant lesquels un objet supprimé (mur, profil de pare-feu, programmation, thème, sonde) reste dans la corbeille ; passé ce délai, il est effacé pour de bon. |
| Attente E/S signalée sur la fiche d'un nœud | `interface.noeud.attente-es` | 5 % | 1 à 100 | Repère de la courbe « Attente E/S » de la fiche d'un nœud. |
| Paquets, abonnement et certificats gardés sur la fiche d'un nœud | `interface.noeud.lectures-gardees` | 300 s | 0 à 3600 | Durée pendant laquelle la fiche d'un nœud sert sa dernière lecture, préchargée à l'ouverture du datacenter ; relue en fond ensuite. 0 : relue à chaque ouverture. |
| Réglages de l'hôte gardés sur la fiche d'un nœud | `interface.noeud.reglages-gardes` | 300 s | 0 à 3600 | Durée pendant laquelle « Configurer l'hôte » (dépôts, NTP, horloge, DNS) sert sa dernière lecture ; relue en fond ensuite. 0 : relue en fond à chaque ouverture. |
| Courbes de charge gardées d'un nœud | `interface.noeud.courbes-gardees` | 60 s | 0 à 600 | Durée pendant laquelle les courbes d'un nœud servent leur dernière lecture, préchargée à l'ouverture du datacenter. 0 : relues à chaque fois. |
| Relecture des paquets après « Rafraîchir les paquets » | `interface.rapports.relecture-apt` | 8 s | 1 à 120 | Délai avant de relire la liste après « Rafraîchir les paquets » (apt update). |
| Relecture des rapports | `interface.rapports.relecture` | 300 s | 60 à 86400 | Intervalle de relecture en fond des rapports (PRA, mises à jour, Ceph, sauvegardes, instantanés de Charge, des Failles et d'Installé). |
| Charge : vues gardées au chaud | `interface.rapports.charge.vues-gardees` | 12 intervalles | 1 à 288 | Une vue de la Charge ouverte depuis ce nombre d'intervalles de « Relecture des rapports » est relue en fond (au plus au pas de son historique) ; au-delà, elle est oubliée. |
| Mises à jour : beaucoup de paquets | `interface.rapports.mises-a-jour.beaucoup` | 10 paquets | 1 à 500 | Paquets en attente qui passent un nœud en orange ; un correctif de sécurité, en rouge. |
| Sauvegardes : plus grosses montrées | `interface.rapports.sauvegardes.plus-grosses` | 5 VM | 1 à 50 | VM de « Les plus grosses sauvegardes » (Rapports › Sauvegardes), la plus grosse d'abord. |
| Sauvegardes : relecture forcée au plus toutes les | `interface.rapports.sauvegardes.relecture-min` | 60 s | 10 à 3600 | « Relire maintenant » de Rapports › Sauvegardes relit tout au plus une fois par ce délai ; avant, la dernière lecture est servie. |
| Historique des rapports : conservation | `rapports.historique.jours` | 180 jours | 7 à 3650 | Passages des rapports gardés en base (failles par VM, couverture des sauvegardes, mises à jour, PRA, Ceph) : effacés au-delà de ce délai, une fois par jour. |
| Failles : corrigées montrées pendant | `rapports.historique.corrigees` | 30 jours | 1 à 3650 | Rapports › Failles montre les failles corrigées (disparues d'une VM relue) depuis ce nombre de jours, avec leur date. |
| Historique des rapports : passages montrés | `rapports.historique.passages` | 100 lignes | 10 à 2000 | Nombre de passages listés par « Historique » d'un rapport (les plus récents). |
| Schéma réseau : VLAN résumés au-delà de | `interface.rapports.reseau.vlan-resume` | 40 VLAN | 5 à 5000 | Au-delà de ce nombre de VLAN, un datacenter les montre en un bloc résumé (« 498 VLAN › ») sur les schémas. |
| Relecture du rapport Réseau | `interface.rapports.reseau.relecture` | 600 s | 60 à 86400 | Intervalle de relecture en fond du rapport Réseau (lu aussi au démarrage). « Relire maintenant » relit aussitôt. |
| Lectures simultanées du rapport Réseau | `interface.rapports.reseau.lectures-paralleles` | 8 VM | 1 à 32 | VM lues en même temps par datacenter pour le rapport Réseau. |
| Lettres du nom de client dans les noms de VM | `interface.rapports.reseau.prefixe-client` | 0 lettres | 0 à 10 | Lettres communes aux noms de VM d'un VLAN qui donnent le client (ex. : 3). 0 : jamais. |
| Ports à vérifier dans le rapport Réseau | `interface.rapports.reseau.ports-sensibles` | `22, 3389, 8006` | 200 caractères au plus | Ports signalés « à vérifier » quand le pare-feu PVE les ouvre à toutes les sources (séparés par des virgules). |
| Rebonds du rapport Réseau | `interface.rapports.reseau.rebonds.actifs` | Activé | — | Après chaque lecture du rapport Réseau, chaque nœud trace le chemin vers les autres sites (clé SSH). |
| Rebonds : sauts au plus | `interface.rapports.reseau.rebonds.sauts` | 15 sauts | 1 à 30 | Sauts au plus d'un traceroute (le script s'arrête à 30). |
| Rebonds : attente d'une réponse | `interface.rapports.reseau.rebonds.attente` | 2 s | 1 à 5 | Attente de chaque saut ; un saut muet est noté « * ». |
| Rebonds : cibles par nœud | `interface.rapports.reseau.rebonds.cibles` | 8 cibles | 1 à 16 | Cibles tracées par nœud (passerelles d'abord, puis PBS). |
| Rebonds : durée maximale par nœud | `interface.rapports.reseau.rebonds.duree` | 120 s | 10 à 900 | Au-delà, les rebonds d'un nœud sont gardés tels quels et la lecture passe au suivant. |
| Rebonds : nœuds lus en même temps | `interface.rapports.reseau.rebonds.paralleles` | 4 nœuds | 1 à 16 | Nœuds qui tracent leurs rebonds en même temps. |
| Tunnels des pare-feu : délai d'une lecture | `interface.rapports.reseau.pare-feu.delai` | 20 s | 5 à 120 | Durée maximale de lecture des tunnels IPsec d'un pare-feu (API ou SSH) ; au-delà, « non lu ». |
| Tunnels des pare-feu : pare-feu lus en même temps | `interface.rapports.reseau.pare-feu.paralleles` | 4 pare-feu | 1 à 16 | Pare-feu lus en même temps après chaque lecture du rapport Réseau. |
| UniFi : délai d'un appel | `interface.rapports.reseau.unifi.delai` | 20 s | 5 à 120 | Durée maximale d'un appel à un contrôleur UniFi. |
| UniFi : clients lus au plus | `interface.rapports.reseau.unifi.clients` | 2000 clients | 200 à 20000 | Clients lus au plus par contrôleur UniFi (pages de 200) pour trouver le port de chaque hôte. |
| Pare-feu : lignes du journal | `interface.pare-feu.journal.lignes` | 50 lignes | 10 à 1000 | Dernières lignes du journal du pare-feu lues pour un nœud ou une VM (onglet Pare-feu). |
| Charge : RAM RRD au-dessus de l'allouée | `interface.rapports.charge.ram-seuil` | 105 % | 100 à 1000 | Rapports › Charge et optimisation : une VM est listée à part quand le pic de RAM de la RRD dépasse cette part de la RAM allouée (la valeur n'est jamais corrigée). |
| Charge : Ceph, hôte le plus plein | `interface.rapports.charge.reco.ceph-plein` | 70 % | 30 à 95 | Rapports › Charge et optimisation › Recommandations : occupation des OSD d'un hôte à partir de laquelle Ceph est signalé, avant l'alerte « nearfull » de Ceph. |
| Charge : attente E/S d'un nœud | `interface.rapports.charge.reco.attente-es` | 30 % | 5 à 100 | Rapports › Charge et optimisation › Recommandations : pic d'attente E/S d'un nœud à partir duquel une recommandation apparaît. |
| Charge : marge de vCPU | `interface.rapports.charge.reco.vcpu-marge` | 25 % | 0 à 200 | Rapports › Charge et optimisation › Recommandations : une VM a trop de vCPU quand elle en a plus que son pic de cœurs utilisés plus cette marge. |
| Charge : latence d'un OSD | `interface.rapports.charge.reco.latence-osd` | 20 ms | 1 à 1000 | Rapports › Charge et optimisation › Recommandations : latence de commit d'un OSD à partir de laquelle une recommandation apparaît. |
| Charge : recommandations affichées | `interface.rapports.charge.reco.affichees` | 6 | 1 à 30 | Rapports › Charge et optimisation › Recommandations : nombre montré d'emblée, les autres derrière « Voir les autres ». |
| Charge : longueur de la réponse de l'IA | `interface.rapports.charge.reco.ia-jetons` | 1500 jetons | 300 à 8000 | Rapports › Charge et optimisation › Demander à l'IA : nombre de jetons au plus dans la réponse (les pistes de tous les axes). |
| Charge : remplissage visé | `interface.rapports.charge.capacite.cible` | 70 % | 30 à 95 | Rapports › Charge et capacité : remplissage à retrouver ; la quantité manquante est celle qui ramène le p95 sous cette part. |
| Charge : CPU en manque | `interface.rapports.charge.capacite.cpu` | 80 % | 30 à 100 | Rapports › Charge et capacité : threads utilisés au p95, sur les threads de l'hôte, à partir desquels le CPU manque. |
| Charge : RAM en manque | `interface.rapports.charge.capacite.ram` | 75 % | 30 à 100 | Rapports › Charge et capacité : RAM utilisée au p95, sur la RAM de l'hôte, à partir de laquelle la RAM manque. |
| Charge : stockage en manque | `interface.rapports.charge.capacite.stockage` | 80 % | 30 à 100 | Rapports › Charge et capacité : stockage occupé à partir duquel les disques manquent. |
| Charge : IOwait d'un nœud | `interface.rapports.charge.capacite.iowait` | 5 % | 1 à 100 | Rapports › Charge et capacité : attente E/S au p95 à partir de laquelle les disques d'un nœud sont lents. |
| Charge : contention CPU | `interface.rapports.charge.capacite.contention` | 10 % | 1 à 100 | Rapports › Charge et capacité : pression CPU (PSI « some ») au p95 à partir de laquelle un nœud est en contention. |
| Charge : historique d'une tendance | `interface.rapports.charge.capacite.tendance` | 14 jours | 1 à 365 | Rapports › Charge et capacité : durée de mesures en deçà de laquelle la date de remplissage n'est pas donnée (« tendance inconnue »). |
| Charge : vCPU d'un build | `interface.rapports.charge.capacite.build` | 3 vCPU | 1 à 128 | Rapports › Charge et capacité : une VM du groupe dev compte comme un build quand elle utilise plus de vCPU que ce nombre. |
| Charge : VM sous-dimensionnée, seuil | `interface.rapports.charge.capacite.sous-dim` | 80 % | 50 à 100 | Rapports › Charge et capacité : part des vCPU utilisée au-delà de laquelle une VM compte ses heures chargées. |
| Charge : VM sous-dimensionnée, durée | `interface.rapports.charge.capacite.sous-dim-heures` | 10 h | 1 à 720 | Rapports › Charge et capacité : heures chargées par mois au-delà desquelles une VM est sous-dimensionnée. |
| Charge : VM en anomalie, seuil | `interface.rapports.charge.capacite.anomalie` | 95 % | 50 à 100 | Rapports › Charge et capacité : part des vCPU utilisée qui, tenue sans interruption, signale une anomalie probable. |
| Charge : VM en anomalie, durée | `interface.rapports.charge.capacite.anomalie-heures` | 6 h | 1 à 168 | Rapports › Charge et capacité : durée d'affilée au seuil d'anomalie au-delà de laquelle la VM est signalée. |
| Charge : VM plafonnée en rafales | `interface.rapports.charge.capacite.rafales` | 98 % | 50 à 100 | Rapports › Charge et capacité : part des vCPU utilisée qui compte comme le plafond lors des rafales. |
| Charge : swap d'un hôte | `interface.rapports.charge.capacite.swap` | 0 Mio | 0 à 65536 | Rapports › Charge et capacité : swap utilisé au pic au-delà duquel un hôte est signalé. |
| Charge : VM du groupe dev | `interface.rapports.charge.capacite.groupe-dev` | (vide) | 500 caractères au plus | Rapports › Charge et capacité : motifs de nom des VM de développement, séparés par des virgules (* : n'importe quels caractères). Vide : aucune. |
| Charge : VM du groupe ci | `interface.rapports.charge.capacite.groupe-ci` | (vide) | 500 caractères au plus | Rapports › Charge et capacité : motifs de nom des VM d'intégration continue, séparés par des virgules (* : n'importe quels caractères). Vide : aucune. |
| Charge : début des heures ouvrées | `interface.rapports.charge.capacite.heures-debut` | 8 h | 0 à 23 | Rapports › Charge et capacité : heure locale où commencent les heures ouvrées. |
| Charge : fin des heures ouvrées | `interface.rapports.charge.capacite.heures-fin` | 19 h | 1 à 24 | Rapports › Charge et capacité : heure locale où finissent les heures ouvrées (exclue). |
| Charge : jours ouvrés | `interface.rapports.charge.capacite.jours-ouvres` | `1,2,3,4,5` | 20 caractères au plus | Rapports › Charge et capacité : jours des heures ouvrées, 1 pour lundi à 7 pour dimanche, séparés par des virgules. |
| Charge : alimentation, seuil | `interface.rapports.charge.capacite.alimentation` | 85 % | 10 à 100 | Rapports › Charge et capacité : part de la capacité des blocs d'alimentation que le pic de consommation ne doit pas dépasser. |
| Charge : VM en contention affichées | `interface.rapports.charge.capacite.contention-vm` | 10 | 1 à 100 | Rapports › Charge et capacité : nombre de VM les plus en contention CPU (p95 de la pression PSI) montrées dans la section Contention. |
| Charge : relevé des latences Ceph | `interface.rapports.charge.capacite.ceph-echantillon` | 10 min | 1 à 120 | Rapports › Charge et capacité : temps entre deux relevés des latences des OSD (Proxmox ne donne que l'instantané ; le p95 est calculé sur les relevés). |
| Charge : historique des latences Ceph | `interface.rapports.charge.capacite.ceph-historique` | 168 h | 1 à 720 | Rapports › Charge et capacité : durée pendant laquelle les relevés de latence des OSD sont gardés en mémoire (perdus au redémarrage de l'API). |
| Charge : références gardées | `interface.rapports.charge.capacite.references` | 5 | 1 à 50 | Rapports › Charge et capacité : références « avant / après » gardées par datacenter, l'active comprise ; les plus anciennes sont effacées. |
| Charge : durée prévue du chargement | `interface.rapports.charge.duree-prevue` | 15 s | 1 à 600 | Rapports › Charge et optimisation : durée annoncée par la barre de chargement tant que l'API n'a encore jamais construit ce rapport (ensuite, médiane des 5 dernières lectures). |
| Reverse proxy : lecture gardée | `interface.reverse-proxy.relecture` | 300 s | 30 à 86400 | Durée pendant laquelle la page Reverse proxy montre la dernière lecture des proxys avant de les relire. « Relire » relit aussitôt. |
| Reverse proxy : délai d'une lecture | `interface.reverse-proxy.delai` | 15 s | 3 à 120 | Durée maximale de la lecture d'un proxy (API de Traefik, SSH d'un HAProxy) ; au-delà, « configuration illisible ». |
| Reverse proxy : adresses jamais déclarées seules | `interface.reverse-proxy.ecartes` | (vide) | 2000 caractères au plus | Adresses que la détection ne déclare plus (séparées par des virgules) : un proxy supprimé y est ajouté. En retirer une la laisse redétecter. Pleine, les plus anciennes sont retirées. |
| Reverse proxy : essai des ports | `interface.reverse-proxy.essai-ports` | 2 s | 1 à 30 | Délai d'essai des ports 80 et 443 d'un proxy illisible (ce que {app} voit quand même). |
| Reverse proxy : groupes repliés au-delà de | `interface.reverse-proxy.groupes-replies` | 12 sites | 1 à 1000 | Vue graphique : au-delà de ce nombre de sites d'un proxy, les sites d'une même application sont repliés en une ligne et le flux défile. |
| Reverse proxy : compte d'écriture | `interface.reverse-proxy.compte-ecriture` | `wilco` | 32 caractères au plus | Compte SSH de {app} sur le serveur d'un proxy pour ajouter, modifier, retirer un site (clé de {app}, commandes par sudo). Vide : modification coupée. |
| Reverse proxy : configuration de Traefik | `interface.reverse-proxy.traefik-statique` | `/etc/traefik/traefik.yml` | 200 caractères au plus | Fichier de configuration statique de Traefik, lu pour trouver le dossier des fichiers (providers.file.directory) où {app} écrit ses sites. |
| Reverse proxy : taille d'un fichier écrit | `interface.reverse-proxy.taille-ecriture` | 1024 Ko | 16 à 65536 | Taille maximale d'un fichier écrit par le script root de {app} sur le proxy (site Traefik, haproxy.cfg) ; au-delà, refusé sans rien changer. Pris en compte au prochain « Connecter ». |
| Reverse proxy : attente d'un changement | `interface.reverse-proxy.attente-ecriture` | 20 s | 5 à 120 | Après l'écriture d'un site sur Traefik, durée d'attente de son routeur ; au-delà ou en erreur, l'ancien fichier est remis. |
| Relecture des pastilles de connexion | `interface.connexion.rafraichissement` | 60 s | 15 à 3600 | Intervalle de relecture des pastilles de l'en-tête, en plus du temps réel. |
| Recherche dans les listes déroulantes | `interface.listes.recherche` | 8 valeurs | 0 à 1000 | Valeurs au-delà desquelles une liste déroulante a une recherche. 0 : toujours. |
| Apparence : thème par défaut | `interface.theme` | `wilco` | 40 caractères au plus | Page de connexion, mails, et qui n'a pas choisi le sien ; chacun le change pour lui-même. |
| Inventaire : forme de l'indicateur CPU et RAM | `interface.inventaire.indicateur` | Barre fine | — | Forme du remplissage sous la valeur configurée (vCPU, Go de RAM) : barre fine, anneau ou demi-anneau ; le remplissage dit l'usage lu avec l'inventaire. |
| Fenêtre par défaut | `interface.direct.fenetre` | 5 min | — | Durée des petites courbes et du détail à la première ouverture : 5, 15 ou 60 min ; chacun garde ensuite la sienne. |
| Bandeau des tâches : ligne d'une opération réussie | `interface.mestaches.fin-reussie` | 5 s | 1 à 120 | Temps pendant lequel la ligne verte d'une opération réussie reste montrée dans le bandeau des tâches replié, avant qu'il se referme. |
| Bandeau des tâches : ligne d'une opération avec alerte | `interface.mestaches.fin-alerte` | 15 s | 1 à 600 | Temps pendant lequel la ligne jaune d'une opération finie avec une alerte reste montrée dans le bandeau des tâches replié ; un échec (ligne rouge) reste jusqu'au clic. |
| Disponibilité : conservation | `interface.rapports.disponibilite.conservation` | 365 jours | 30 à 3650 | Historique de disponibilité gardé ; au-delà, il est supprimé (12 mois au moins pour le rapport complet). |
| Disponibilité : objectif | `interface.rapports.disponibilite.objectif` | 99.9 % | 50 à 100 | Disponibilité à partir de laquelle un nœud, un cluster ou un PBS est en vert (Rapports › Disponibilité, tuiles des fiches) ; en dessous, orange. |
| Disponibilité : rouge sous | `interface.rapports.disponibilite.rouge` | 99 % | 0 à 100 | Disponibilité sous laquelle un nœud, un cluster ou un PBS passe en rouge (au plus l'objectif). |
| Disponibilité : sans mesure au-delà de | `interface.rapports.disponibilite.trou` | 300 s | 60 à 86400 | Délai sans vérification de la connexion au-delà duquel la période n'est pas mesurée (application arrêtée) : ni pour ni contre. |
| Bandeau d'instance | `interface.bandeau-instance` | (vide) | 120 caractères au plus | Texte montré en haut de chaque page d'une instance qui n'est pas la production (Labo, essai). Vide : pas de bandeau. |

### Observabilité

Ce groupe relie {app} à Loki, Prometheus et Grafana ([Mesures et Prometheus](metriques.md)). Trois cartes précèdent les réglages : Loki (secret et test), Prometheus (jeton de collecte) et Grafana (envoi des quatre tableaux fournis). Le secret de Loki et le jeton de Grafana vont au coffre du connecteur, jamais dans un paramètre ni dans une réponse de l'API. Changer l'adresse de Loki, de Prometheus ou de Grafana efface le secret saisi pour l'ancienne.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Loki : adresse | `operations.loki.adresse` | (vide) | 256 caractères au plus | Adresse de base de Loki (« http://loki:3100 »). Vide : les journaux des nœuds sont lus à la source. VM et conteneurs restent lus à la source. |
| Loki : locataire | `operations.loki.locataire` | (vide) | 64 caractères au plus | Valeur de l'en-tête X-Scope-OrgID, si Loki sépare ses locataires. Vide : aucun en-tête. |
| Loki : authentification | `operations.loki.authentification` | Aucune | — | Aucune, identifiant et mot de passe (Basic) ou jeton (Bearer). Le secret est rangé au coffre, jamais affiché. |
| Loki : identifiant | `operations.loki.identifiant` | (vide) | 128 caractères au plus | Identifiant de l'authentification Basic ; son mot de passe est au coffre. |
| Loki : étiquette du nœud | `operations.loki.etiquette-noeud` | `host` | 64 caractères au plus | Nom de l'étiquette Loki qui porte le nom du nœud (celui de Proxmox). Défaut « host ». |
| Loki : délai de réponse | `operations.loki.delai` | 10 s | 2 à 60 | Au-delà, la lecture bascule sur la lecture à la source pour le nœud concerné. |
| Adresse de Prometheus | `prometheus.url` | (vide) | 300 caractères au plus | Adresse de l'API de Prometheus (ex. http://prometheus:9090). Vide : les graphiques de la fiche VM et de la fiche nœud viennent de l'historique de Proxmox. |
| Délai d'une lecture de Prometheus | `prometheus.delai` | 10 s | 2 à 60 | Temps laissé à Prometheus pour répondre ; au-delà, le graphique retombe sur l'historique de Proxmox. |
| Filtre d'étiquettes | `prometheus.filtre` | (vide) | 200 caractères au plus | Étiquettes ajoutées à chaque requête, pour plusieurs clusters dans le même Prometheus (ex. cluster="{datacenter}" : {datacenter} devient l'identifiant du datacenter). Vide : aucun filtre. |
| Page de mesures /metrics | `metrics.actif` | Désactivé | — | Publie les mesures de {app} au format Prometheus, pour une clé API/MCP portant le droit « Mesures ». Coupée par défaut. |
| Mesures : durée de garde | `metrics.cache` | 120 s | 0 à 3600 | Les mesures coûteuses (marge de perte d'un nœud, sauvegardes en échec) sont relues au plus souvent à cet intervalle, quelle que soit la fréquence de Prometheus. |
| Grafana : adresse | `observabilite.grafana.adresse` | (vide) | 256 caractères au plus | Adresse de base de Grafana, en https seulement (« https://grafana.example.com ») : son jeton part à chaque appel. Vide : aucune poussée des tableaux fournis. |
| Grafana : délai de réponse | `observabilite.grafana.delai` | 15 s | 2 à 120 | Temps laissé à Grafana pour répondre à chaque appel de la poussée ou du test. |
| Durée de chaque requête au journal | `observabilite.durees.journal` | Activé | — | Une ligne par requête de l'API (route, statut, durée, appels à Proxmox et leur durée), sans nom de VM ni secret, et une synthèse par route. |
| Synthèse des durées | `observabilite.durees.synthese` | 5 min | 1 à 60 | Intervalle de la synthèse des durées par route (médiane et 95e centile) écrite au journal. |
| Lecture lente au journal | `observabilite.durees.lente` | 500 ms | 0 à 60000 | Une lecture de l'API (GET) plus longue que ce délai écrit une ligne d'avertissement (route, durée, appels à Proxmox), même sans la durée de chaque requête : la partie de page qui fait attendre. 0 : aucune. |
| Guet des pauses de l'API | `observabilite.pauses.intervalle` | 1 s | 0 à 60 | Intervalle du guet qui mesure le retard d'une minuterie de l'API (ramasse-miettes, fils occupés) ; 0 : arrêté. |
| Pause de l'API au journal | `observabilite.pauses.seuil` | 500 ms | 50 à 60000 | Un retard du guet plus long que ce délai écrit une ligne d'avertissement : pauses du ramasse-miettes, taille du tas, fils et travail en attente. |

### Pilotage (direction)

Les chiffres du [pilotage](pilotage.md) dépendent des coûts, des hypothèses et de l'historique fixés ici. La seule fonction **Régler les coûts** suffit pour les modifier.

| Paramètre | Clé | Défaut | Bornes | Effet |
|---|---|---|---|---|
| Coût mensuel d'un Go de RAM | `pilotage.cout.ram` | 2 € / Go / mois | 0 à 1000 | Coût complet d'un Go de RAM par mois (achat amorti, hébergement, énergie, maintenance). |
| Coût mensuel d'un To de stockage | `pilotage.cout.stockage` | 15 € / To / mois | 0 à 100000 | Coût complet d'un To de stockage par mois : coût de l'infrastructure. |
| RAM d'un nœud type | `pilotage.noeud-type.ram` | 512 Go | 16 à 16384 | RAM du serveur qu'on achèterait : la décision d'achat compte en nœuds de cette taille. |
| Minutes gagnées par environnement de labo | `pilotage.roi.minutes-gagnees` | 90 min | 0 à 10000 | Temps de préparation à la main d'un environnement sans le labo : base du retour sur investissement. |
| Coût horaire d'une personne | `pilotage.roi.cout-horaire` | 50 € / h | 0 à 10000 | Coût chargé d'une heure de travail, pour valoriser le temps gagné. |
| Personnes de plus (décision d'achat) | `pilotage.decision.personnes` | 5 personnes | 1 à 1000 | Personnes ajoutées dans la décision d'achat ; chaque widget peut le changer. |
| Période du rythme de croissance | `pilotage.decision.fenetre` | 30 jours | 7 à 365 | Période dont la tendance de la RAM réservée est prolongée pour dater le plafond du labo. |
| Plafond de RAM du labo | `pilotage.labo.plafond-ram` | 0 Go | 0 à 1048576 | RAM du labo sans « RAM totale max » réglée. 0 : RAM du cluster du labo, moins ses autres VM. |
| Personnes dans le top des utilisateurs | `pilotage.top.utilisateurs` | 10 personnes | 3 à 100 | Personnes listées par « Top des utilisateurs du labo » (par RAM réservée). |
| Heure de l'instantané quotidien | `pilotage.instantanes.heure` | 1 h | 0 à 23 | Heure locale de l'instantané quotidien (pris aussi au démarrage s'il manque). |
| Conservation des instantanés | `pilotage.instantanes.retention` | 730 jours | 30 à 3650 | Durée de conservation des instantanés du pilotage. |
| Historique envoyé aux widgets | `pilotage.historique.jours` | 90 jours | 90 à 366 | Jours d'instantanés envoyés aux widgets du pilotage (au moins 90). |

## Droits

Tout le monde ne voit pas les mêmes réglages. Voici ce que chaque fonction permet.

- La fonction « Paramètres » permet de lire et de modifier les réglages ([Droits](droits.md)).
- Avec la seule fonction « Régler les coûts », la page se limite au groupe *Pilotage (direction)*. L'API refuse les autres clés.
- Toute personne connectée peut lire les valeurs utiles à l'interface, comme la durée d'armement ou les seuils de couleur. Aucune n'est sensible.
