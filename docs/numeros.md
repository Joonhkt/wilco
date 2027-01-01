# Numéro des opérations

Chaque opération de {app} a un numéro lisible, par exemple **11131.26A-42** : une VM redémarrée sur le datacenter 1, la 42ᵉ opération d'octobre 2026. Donnez-le au support, ou cherchez-le vous-même, pour ouvrir cette opération sans parcourir les listes. Vous verrez ici où lire ce numéro et comment le comprendre, puis la liste de tous les codes.

## En résumé {#en-resume}

- **[Retrouver une opération](#support-retrouver-une-operation)** : l'ouvrir à partir de sa forme courte.
- **[Où le trouver](#ou-le-trouver)** : lire et copier un numéro dans les tâches, la fiche VM et l'audit.
- **[Lire un numéro](#lire-un-numero)** : comprendre chacune de ses parties.
- **[Objets](#objets)** et **[familles de fonctions](#familles-de-fonctions)** : décoder les quatre premiers chiffres.
- **[Machines](#machines)** et **[infrastructure](#infrastructure)** : chercher un code qui commence par 1 ou 2.
- **[Stockage, sauvegarde et réseau](#stockage-sauvegarde-et-reseau)** : chercher un code qui commence par 3 ou 4.
- **[Clients et labo](#clients-et-labo)** et **[{app}](#wilco)** : chercher un code qui commence par 5 ou 9.

## Support : retrouver une opération

Quand une personne signale un problème, sa forme courte suffit pour ouvrir l'opération et lire ce qui s'est passé.

1. Demandez la forme courte, lue dans **Mes tâches** ou le bandeau des tâches (« 26B-46 »).
2. Ouvrez **Tâches** et tapez-la dans la recherche : l'opération sort, seule.

   ![Recherche d'un numéro dans Tâches](images/numeros-1.png)

3. Cliquez la ligne : objet, fonction, durée, issue d'un échec et **Journal**. Le numéro complet est en tête.

   ![Détail d'une opération](images/numeros-2.png)

## Où le trouver

Le numéro suit l'opération partout où elle s'affiche. Les listes montrent sa forme courte, comme « 26A-42 ».

- **Mes tâches** la montre au bout de la ligne, après le message (« Redémarrage de compta2 »).
- Le **bandeau des tâches** et la page **Tâches** la montrent en tête de ligne. Le n° complet s'affiche au survol et se copie d'un clic. Un clic sur une tâche numérotée ouvre le détail de l'opération.
- La **fiche VM** la montre devant chaque **Dernière tâche**. Dans le menu de la fiche, **Opérations** liste les dernières opérations de la VM, avec la fonction « Journal d'audit ». Un clic ouvre le détail, et **Tout voir** ouvre Tâches sur cette seule VM.
- Le **journal d'une tâche** et le **détail d'un job** portent le n° en tête, avec **Copier le n°**.
- Le **journal d'audit** a une colonne **N°**. Toutes les entrées d'une opération, du lancement à la fin, portent le même.
- Un **datacenter** et un **serveur PBS** affichent leur propre numéro, « N° 1 », devant leur nom et sur leur fiche.

### Chercher un numéro {#chercher-un-numero}

- La recherche de Tâches, des jobs et du journal accepte `26A-42`, `26a 42`, `26A42` ou le n° complet. Elle ne montre que cette opération.
- Dans **Jobs {app}**, un n° sans job renvoie vers sa tâche Proxmox. Un job groupé se trouve aussi par le nom d'une de ses VM.

### Ce qui garde le même numéro ou le même code {#meme-numero}

- Un job (outil, action groupée, maintenance, enchaînement d'un client, geste du labo) a un seul n°. Ses étapes, leurs tâches, leurs entrées d'audit et sa fin le reprennent.
- Un geste fait par Claude ([{app} par Claude](labo-mcp.md)) porte le code du même geste à l'écran, par exemple `1111` pour démarrer. Sa demande d'armement, son accord, son refus et son échéance vont de `2151` à `2154`.
- Le bouton **Solution**, sous **Expliquer**, garde le code du geste appliqué, par exemple `1157` pour débloquer.
- Une opération sur un PBS porte le n° du PBS à la place de celui du datacenter. Le geste garde son code : redémarrer donne `3113` pour un PBS et `2313` pour un nœud.

## Lire un numéro

Le numéro se lit de gauche à droite : l'objet, le geste, le datacenter, puis le mois et le rang de l'opération. Le tableau détaille l'exemple **11131.26A-42**.

| Partie | Exemple | Sens |
|---|---|---|
| Objet | `11` | ce sur quoi porte l'opération (2 chiffres, table ci-dessous) |
| Fonction | `13` | la famille (1 chiffre) puis le geste (1 chiffre) |
| Datacenter | `1` | son numéro, donné à l'ajout et jamais réutilisé ; `0` hors datacenter (comptes, réglages) |
| `.` | | |
| Année et mois | `26A` | 2 chiffres pour l'année, le mois en hexadécimal (1 à 9, puis A, B, C) |
| `-` n° | `42` | n° de l'opération dans le mois, pour tout {app}, à partir de 1 |

- À l'oral, **26A-42** suffit à retrouver l'opération. Le début la décrit.
- Le numéro est donné au lancement et ne change plus. La date, l'heure et le nœud sont dans le détail de l'opération.
- Le datacenter et le n° prennent autant de chiffres qu'il faut : le numéro n'a pas de largeur fixe.
- Un code n'est jamais réutilisé. On en ajoute seulement.

## Objets

Les deux premiers chiffres disent sur quoi porte l'opération. Dans chaque famille, les objets vont du plus grand au plus petit.

| Famille | Objets |
|---|---|
| 1 Machines | `11` VM · `12` LXC · `13` conteneur Docker · `14` modèle · `15` pile Docker · `16` hôte Docker · `17` modèle d'application |
| 2 Infrastructure | `21` datacenter · `22` cluster · `23` nœud |
| 3 Stockage et sauvegarde | `31` PBS · `32` Ceph · `33` stockage · `34` ISO et images |
| 4 Réseau | `41` SDN · `42` pare-feu · `43` switch · `44` autre élément actif (routeur, borne) |
| 5 Clients et labo | `51` client · `52` catalogue des clients · `53` environnement de labo · `54` modèle du labo · `55` partenaire |
| 9 {app} | `91` compte · `92` groupe et droits · `93` rôle · `94` réglage · `95` intégration · `96` santé · `97` services des VM · `98` faille · `99` sonde |

## Familles de fonctions

Les deux chiffres suivants disent ce qui a été fait : d'abord la famille, puis le geste. Un même geste garde le même chiffre sur tous les objets.

| Famille | Gestes |
|---|---|
| 1 Alimentation | 1 démarrer · 2 éteindre · 3 redémarrer · 4 arrêter (forcé) · 5 réinitialiser · 6 suspendre · 7 reprendre · 8 démarrage auto · 9 redémarrer un service |
| 2 Déplacement et HA | 0 déménager · 1 migrer · 2 déplacer un disque · 3 mettre sous HA · 4 modifier la HA · 5 retirer de la HA · 6 règle HA · 7 politique HA · 8 maintenance HA · 9 retour ignoré |
| 3 Sauvegarde | 1 sauvegarder · 2 restaurer · 3 job de sauvegarde · 4 vérifier · 5 purger · 6 nettoyer · 7 supprimer une sauvegarde · 8 supprimer un groupe · 9 protéger |
| 4 Snapshot | 1 créer · 2 revenir · 3 supprimer |
| 5 Configuration | gestes propres à chaque objet (tables ci-dessous) |
| 6 Disques et médias | 1 OSD · 2 agrandir un disque · 3 ajouter un disque · 4 lecteur CD · 5 envoyer une ISO · 6 supprimer une ISO · 7 télécharger une image cloud · 8 brancher ou débrancher une carte réseau |
| 7 Cycle de vie | 1 créer, ajouter · 2 cloner · 3 supprimer, retirer · 4 convertir en modèle · 5 modifier · 6 importer · 7 activer · 8 désactiver · 9 rafraîchir |
| 8 Maintenance | 1 mettre à jour · 2 rafraîchir les paquets · 3 script SSH · 4 governor CPU · 5 bandeau d'abonnement · 6 certificat · 7 programmer une maintenance · 8 déployer · 9 synchroniser |
| 9 Accès et outils | 0 commande de lecture proposée par l'IA · 1 console · 2 shell, terminal · 3 tester · 4 armer · 5 désarmer · 6 accès refusé · 7 lancer un outil · 8 interrompre un job · 9 arrêter une tâche |

## Toutes les fonctions

Voici tous les codes, rangés par famille d'objets. Lisez le code après le numéro de l'objet : `13` sur une VM (`11`) donne `1113`. Une ligne marquée « — » est une lecture, sans n°.

### Machines

Ce tableau couvre les VM, les conteneurs LXC, Docker et les modèles.

| Code | Fonction | Objets |
|---|---|---|
| 11 · 12 · 13 · 14 | démarrer · éteindre · redémarrer · arrêter (forcé) | VM, LXC, conteneur et pile Docker |
| 19 | redémarrer un service connu dans la VM, parmi ceux du réglage « Services redémarrables dans une VM » (`systemctl restart`, ou `Restart-Service` sous Windows) ; aussi demandé depuis le portail client | VM |
| 12 | éteindre avec son délai d'arrêt et sa coupure forcée à l'échéance (fenêtre d'Éteindre, `timeout` et `forceStop` de `status/shutdown`) : même code, délai et coupure au détail ; en masse sous 97 | VM, LXC |
| 13 · 14 | forcer le redémarrage (sans délai d'arrêt) · forcer l'arrêt (kill), aussi par le planificateur | conteneur et pile Docker |
| 15 | réinitialiser | VM |
| 16 · 17 | suspendre · reprendre | VM, LXC |
| 18 | démarrage auto ; ordre de démarrage (ordre, pause, délai d'arrêt) sous le même code | VM, LXC |
| 20 | déménager vers un autre datacenter (lien direct ou PBS commun, un job ; « Garder 7 jours de plus » de l'originale sous le même code) ; supprimer l'originale : 73, revenir : 12 puis 11 | VM, LXC |
| 21 · 22 | migrer · déplacer un disque | VM, LXC |
| 26 | relancer par migration à chaud (Outils › VM en masse) les VM sur un ancien QEMU, ou toutes les VM sur Ceph après un changement de clés. Un job, une étape par VM : chaque migration garde 21, chaque disque déplacé puis remis garde 22 | VM |
| 23 · 24 · 25 | mettre sous HA · modifier · retirer, y compris la ressource HA restée d'une VM supprimée (« Nettoyer »). « Réparer le service HA » retire puis remet un service en erreur, sans arrêter la VM, sous 24. « Sortir la VM du HA et la migrer », dans une maintenance, écrit 25, 21 puis 23 | VM, LXC |
| 24 | modifier la HA : relances sur place et déplacements (`max_restart`, `max_relocate`, fenêtre Haute disponibilité) : même code | VM, LXC |
| 31 · 32 · 37 | sauvegarder · restaurer · supprimer une sauvegarde hors PBS (avec la VM). On restaure une VM sur elle-même, vers une nouvelle VM depuis PBS › Contenu, ou depuis une sauvegarde NAS de la fiche, sans toucher l'originale. Le démarrage, la limite de débit, le stockage PBS temporaire et le retrait d'une VM restée à moitié gardent le même n°. Le portail client peut aussi demander une restauration, à côté ou sur place (réglage « Gestes permis aux clients ») | VM, LXC |
| 30 | télécharger des fichiers d'une sauvegarde PBS (fiche › Sauvegardes › Parcourir les fichiers : un fichier tel quel, un dossier ou une sélection en .zip ; rien n'est écrit, sans armement) | VM, LXC |
| 32 | restaurer un fichier d'une sauvegarde PBS dans la VM par l'agent invité (60 Ko au plus). « À côté », il est posé en .restauré ; « à la place », l'actuel est gardé en .avant (.avant-2 si elle existe). Le fichier est ensuite relu et comparé | VM |
| 39 | protection Proxmox posée ou retirée (fiche › … › Protéger, barre groupée de l'Inventaire : un job, une étape par VM, sous le même n°) | VM, LXC |
| 37 | sauvegarde NAS supprimée depuis la fiche (menu ⋯ de la ligne : nom de la VM retapé, refusée si protégée) ; le contenu d'une sauvegarde lu avant restauration est une lecture, sans n° | VM, LXC |
| 41 · 42 · 43 | snapshot : créer · revenir · supprimer. Créer en masse (barre groupée, outil MCP `create_snapshots`) et supprimer ceux qu'une mise à jour des paquets a gardés (page de son job) font chacun un job, avec une étape par VM, sous 41 et sous 43. Revenir au dernier snapshot et le supprimer (menu ▾ de Snapshot) fait un job, sous 42 puis 43 | VM, LXC |
| 50 | garder l'actuel : un changement de config en attente annulé (fenêtre Redémarrer de la fiche, revert de la clé) | VM, LXC |
| 51 | configuration (ressources, réseau, options ; RAM réduite depuis la Santé, « Réduire la RAM ») | VM, LXC ; fichiers d'une pile Docker |
| 51 | « Enregistrer et appliquer » : fichiers vérifiés et enregistrés, images tirées, services relancés, un job ; « Remettre l'appliqué » et « Appliquer celui de l'hôte » sous le même code | pile Docker |
| 52 · 53 | agent QEMU (fiche VM ; en masse : Outils › Agent invité, « Activer l'agent ») · type d'OS | VM |
| 40 | périphérique PCI ou USB passé à une VM par un mapping (fiche VM › Matériel) : refusé sous HA, appliqué au prochain démarrage ; échec compris | VM |
| 54 · 55 · 56 | cloud-init · clé cloud-init · passage à cloud-init ; user-data libre (fichier `wilco-<n°>-user.yaml` écrit ou retiré par la clé SSH, `cicustom: user=`) sous 54 | VM |
| 76 | clé SSH personnelle ajoutée ou retirée (Mon compte › Mes clés SSH) | VM |
| 57 | débloquer (verrou resté) | VM, LXC |
| 58 | note (description Proxmox écrite depuis la fiche ; modifiée ou retirée sous le même code) | VM, LXC |
| 59 | type de CPU (« Changer » de la fiche : le meilleur commun aux nœuds) | VM |
| 85 | CPU de plusieurs VM (Outils › VM en masse › Changer le CPU) : type, sockets et cœurs, limite et poids. Un job, une étape par VM, à chaud si possible ou au prochain redémarrage. Un redémarrage immédiat (par la HA pour une VM sous HA) écrit un 13 sous le même n° | VM |
| 86 | RAM reprise (Outils › VM en masse › Libérer la RAM des hôtes) : le cache est vidé dans la VM Linux, puis le ballon est gonflé jusqu'à la RAM utilisée plus la marge, et rendu. Un job, une étape par VM, chaque VM auditée. Le ballon gardé s'inscrit sous 66, la commande dans la VM sous 92 | VM |
| 65 · 66 | RAM dynamique (ballon) : mémoire minimale réglée (`balloon`, fiche ou Santé « Activer la RAM dynamique ») · ballon forcé tout de suite (« Récupérer maintenant », commande `balloon` du moniteur QEMU) | VM |
| 60 · 61 | tags de la VM (crayon de la fiche, `tags` de la configuration) · pool de la VM (ajouté au nouveau pool, retiré de l'ancien) | VM, LXC |
| 62 | agrandir un disque | VM, LXC |
| 68 | brancher ou débrancher une carte réseau (fiche › Ressources › Réseau, « Rebrancher » / « Débrancher » : `link_down` de netN, le reste de la ligne gardé) | VM, LXC |
| 63 · 64 | ajouter un disque · lecteur CD | VM |
| 84 | plafond d'E/S d'un disque (Santé › attente d'E/S, « Plafonner les E/S » : `mbps_rd`, `mbps_wr`, `iops_rd`, `iops_wr` de la ligne du disque, à chaud, posés ou retirés) | VM |
| 80 | retirer un disque (fiche › Ressources › Disques, « Supprimer le disque », nom retapé) : il est détaché puis supprimé en un geste. Vaut aussi pour un volume inutilisé | VM, LXC |
| 79 · 83 | modifier une carte réseau (fiche › Ressources › Réseau, crayon) : réseau, VLAN, pare-feu, modèle, adresse MAC, débit et MTU, le reste de la ligne gardé · retirer une carte réseau, avec le `ipconfigN` de la VM | VM, LXC |
| 44 · 45 · 46 | options d'un conteneur (fiche CT › carte Options) : swap, DNS, domaine de recherche, IPv6, console et fonctions nesting, keyctl, fuse et NFS. Celles que Proxmox réserve à root passent par la clé SSH de maintenance et demandent en plus la fonction « Maintenance des nœuds » · point de montage ajouté, sur un volume neuf, jamais un dossier de l'hôte · conversion privilégié ↔ non privilégié : un job sauvegarde, restaure sous un nouveau n°, vérifie, puis bascule les noms | LXC |
| 93 · 94 · 95 | modifier un disque (fiche › Ressources › Disques, crayon) : cache, rejet, SSD, sauvegarde, IOThread et mode d'E/S, le reste de la ligne gardé · détacher un disque, dont le volume reste « inutilisé » (avec « et supprimer » : 80) · rattacher un volume inutilisé, ses options gardées | VM |
| 96 · 98 | ordre de démarrage (fiche › Ressources › Démarrage) des disques, lecteurs et cartes cochés · lecteur cloud-init ajouté, créé vide (4 Mio) | VM |
| 70 | ajouter une carte réseau (fiche › Ressources › Réseau : `netN` au premier numéro libre, pont ou VNet, VLAN, modèle, pare-feu ; à chaud ; outil MCP `add_guest_network` : même code, son propre geste d'armement) | VM, LXC |
| 75 | mot de passe d'un compte de la VM changé par l'agent QEMU (carte Agent QEMU › Mot de passe, `agent/set-user-password` ; le compte seul à l'audit) | VM |
| 71 · 72 · 74 | créer · cloner · convertir en modèle | VM, LXC, modèle ; créer : pile Docker aussi |
| 72 | copier vers un autre hôte : dossier, fichiers, volumes créés vides, images, démarrage, un job ; la pile d'origine n'est pas touchée | pile Docker |
| 71 | nouvelle VM depuis une image prête (clone d'un modèle cloud-init), une ISO ou un template maison. Le système choisi fixe le type d'OS, le disque, la carte et l'agent. Les pilotes VirtIO, montés d'office pour Windows, sont téléchargés d'abord s'ils manquent. Le code reste le même dans tous les cas | VM |
| 71 | nouvelle VM en série (« Nombre » de Nouvelle VM) : un job, une sous-tâche non bloquante par VM, un seul n° pour toutes | VM |
| 83 | créer par un script Helper-Scripts (geste « script SSH » ; job et commande « helper-lxc » de la clé SSH, version du script notée ; catalogue relu en fond : sans n°) | LXC |
| 71 · 79 · 73 | modèle cloud-init (ISO et images › Modèles) : créer · rafraîchir sous le même n° (d'un clic ou seul) · supprimer les anciens expirés | modèle |
| 71 | modèle prêt à l'emploi : depuis une image cloud officielle (somme vérifiée), une VM (copie d'abord) ou une ISO Windows Server (installation sans surveillance) ; un job, une étape par geste, sous le même code | modèle |
| 73 | modèle prêt à l'emploi : « Défaire », supprimer la copie faite par l'assistant (marquée, nom retapé, arrêtée d'abord) | VM |
| 73 | supprimer | VM, LXC, modèle, conteneur et pile Docker |
| 81 | mettre à jour | conteneur et pile Docker |
| 42 | revenir à la version d'avant : les images notées avant la dernière « Mettre à jour » sont épinglées par une surcharge temporaire du compose, puis les services sont relancés. Le compose.yaml n'est pas modifié. Un seul retour est gardé. Un job, avec armement et audit | pile Docker |
| — | chercher les mises à jour des images : empreintes locales et du registre comparées, rien n'est tiré ni redémarré ; lecture, sans n° | pile Docker |
| 81 | mettre à jour les paquets (apt ou dnf par l'agent QEMU, `pct exec` pour un conteneur, Windows Update pour une VM Windows ; snapshot avant et redémarrage à la fin sous le même n°) ; en masse : 97 | VM, LXC |
| 77 · 78 | Windows Defender d'une VM Windows : réactiver · désactiver la protection en temps réel (clé SSH → agent QEMU) ; la lecture de l'état est sans n° | VM |
| 71 · 75 · 73 | connecter · modifier · retirer | hôte Docker |
| 52 | poser la clé de {app} avec le mot de passe du compte : **retiré** (gardé pour l'audit, jamais réutilisé) | hôte Docker |
| 54 | poser la clé de {app} par l'agent invité (chemin par défaut de « Connecter ») : l'agent QEMU lance la commande en root dans la VM, vérifie Docker et sudo, et crée le compte s'il manque. Il faut le droit de connecter un hôte Docker et l'armement | hôte Docker |
| 55 · 57 | « Connecter » en lecture seule · « Retirer l'écriture », par l'agent invité ou à la main. Le compte est hors du groupe docker (57 l'en retire) et sa clé ne lance que le script de lecture de {app} : tout geste d'écriture est ensuite refusé. Il faut le droit de connecter un hôte Docker et l'armement | hôte Docker |
| 93 | tester la connexion enregistrée | hôte Docker |
| 37 | nettoyer : images sans étiquette et cache de build supprimés, jamais les volumes ni les images utilisées ; un job, armement, audit ; l'espace lu (`docker system df`) est une lecture, sans n° | hôte Docker |
| 91 | journaux en direct | conteneur et pile Docker |
| 91 | console | VM, LXC |
| 90 | « Lancer » une commande de lecture proposée par l'IA dans la VM ou le conteneur (Expliquer) : liste blanche revérifiée sur le nœud, armée, sortie gardée avec la conversation ; refusée hors liste blanche (audité) | VM, LXC |
| 92 | terminal | conteneur Docker |
| 92 | lancer une commande libre dans la VM ou le conteneur (fenêtre « Lancer une commande » de la fiche, outil MCP `run_guest_command`), une VM par commande. Elle est armée, et le droit « commandes » du jeton doit être coché exprès. Si « Armement de la prod par passkey » est activé, la commande exacte et la VM sont signées par passkey sur tout datacenter, et MCP est refusé. Le détail garde la commande, le code de sortie, la durée et le nombre de lignes, jamais la sortie. Les refus avant lancement sont audités | VM, LXC |
| 92 | « Dernières erreurs » (fiche › Résumé) : une commande de lecture fixe choisie d'après le système (`journalctl -p err`, ou `Get-WinEvent` sous Windows), même chemin, même armement et même audit que la commande libre ; rien n'est saisi | VM, LXC |
| 71 · 75 · 73 | modèle d'application (Outils › Modèles d'application, fonction « Gérer les modèles d'application », jamais par une clé d'API ni MCP) : créer · modifier · supprimer. Le détail garde l'ancien et le nouveau texte, l'empreinte du fichier et la révision, jamais un secret | modèle d'application |
| 88 | installer une application dans une VM depuis un modèle (fiche VM, Outils › Modèles d'application, outil MCP `install_app_template`), armé sur le datacenter de la VM. Le job enchaîne Contrôles, Source, Installation et Nettoyage par l'agent QEMU. Le détail garde le modèle, la révision, les paramètres (secrets masqués), l'empreinte, le code et la durée de chaque étape. La VM récupère un fichier envoyé par un lien à usage unique. Les refus avant lancement sont audités | VM (son datacenter dans le n°) |
| 97 | job groupé (une action sur plusieurs VM ou conteneurs, un seul n° pour toutes) | VM, conteneur Docker |
| 99 | arrêter une tâche (l'objet de la tâche : VM, LXC, nœud ou PBS) | VM, LXC |
| 21 · 43 | migrer après suppression des snapshots qui bloquent : un job, les snapshots supprimés sous 43 puis la migration sous 21 ; aucun nouveau code | VM, LXC |
| 67 | réplication relancée tout de suite (Santé « Relancer la réplication », `schedule_now` ; le snapshot `__replicate_` en trop de la cible supprimé sous 43) | VM, LXC |
| 82 | réplication ZFS créée pour une VM (Santé › VM non relogeables, « Répliquer vers un autre nœud », `cluster/replication`) ; une ligne par VM | VM, LXC |
| 82 | réplication créée depuis la fiche d'une VM (Résumé › « Répliquer ») : même fenêtre et même code que la Santé | VM, LXC |
| 87 · 88 · 89 | réplication (fiche du datacenter › Réplication) : modifier (calendrier, débit, commentaire) · couper ou remettre · supprimer (copie de la cible effacée au passage suivant) ; « Lancer maintenant » : 67 ; journal en lecture seule, sans n° | VM, LXC |
| 69 | disque orphelin supprimé (Santé « Libérer », restes d'une VM supprimée, cochés à la main) | VM, LXC |
| 47 | monter de version une VM Debian (fiche › « Monter de version » : 11 → 12, 12 → 13), avec contrôles, snapshot obligatoire, redémarrage et contrôle après. Les dépôts tiers sont coupés, puis proposés. En masse depuis l'Inventaire : 97, une VM à la fois. Revenir au snapshot : 42 | VM |

### Infrastructure

Ce tableau couvre les datacenters, les clusters et les nœuds. Il signale aussi les gestes d'un nœud qui valent pour un PBS (`31`).

| Code | Fonction | Objets |
|---|---|---|
| 71 · 75 · 73 | ajouter · modifier (couleur comprise) · retirer | 21, 31 (PBS) |
| 93 · 94 · 95 · 96 | tester la connexion · armer · désarmer · accès refusé | 21, 31 |
| 92 | paramètre refusé d'un geste MCP (nom recopié faux, paramètre inconnu, valeur hors liste) : VM et raison au détail | 21 |
| 93 | vérifier les droits du jeton : lecture seule, sans armement, sous le code du test de connexion ; le verdict (fonctions, chemins masqués) au détail | 21 |
| 76 | jeton du datacenter créé par {app} avec un compte root (assistant « Nouveau datacenter ») : utilisateur, rôle, droits et jeton. Le geste échoue si le jeton existe déjà, si l'utilisateur n'a pas la marque de {app}, si un rôle de ce nom a d'autres privilèges ou si le compte est refusé. Le mot de passe et le secret ne sont jamais au détail | 21 |
| 81 · 82 · 83 · 84 · 85 · 86 | planificateur d'actions : créer · modifier · supprimer · mettre en pause · exécuter (un job, une étape par VM ; refus à l'heure dite sous 85) · reprendre | 21 |
| 71 · 75 · 73 | « Ajouter une prod » : jeton d'enrôlement émis · prod liée par le code de liaison, puis une passkey ou l'armement (certificat émis) · enrôlement annulé ou connecteur sorti (certificat révoqué, tunnel fermé). Le jeton et les clés ne sont jamais au détail | 21 |
| 75 | clé de signature du cœur renouvelée (« Changer la clé du cœur », État de {app}), signée par une passkey d'admin, sinon armée. La nouvelle clé est annoncée aux connecteurs, et l'ancienne reste acceptée pendant le recouvrement réglé. Les refus sont audités sous le même code. La clé privée n'est jamais au détail | 21 |
| 81 | connecteur d'une prod mis à jour dans sa prochaine fenêtre (État de {app}) : demande armée sur chacun de ses datacenters, auditée même refusée ; image signée hors du cœur, version et fenêtre jugées par la VM ; jamais une clé | 21 |
| 51 · 52 · 53 · 54 | armement demandé par une clé API/MCP · accordé · refusé · demande expirée (les quatre sous le n° de la demande) | 21 |
| 51 · 52 · 53 · 54 | armement demandé par un outil MCP : mêmes codes, valables pour cet outil seul. Gestes en plus : déménager 20, restaurer 32, sauvegarde programmée 33, ressources 51, disque 63, carte réseau 70, créer 71, cloner 72, supprimer 73. La demande nomme sa cible pour épingler les cartes d'un nœud (2359), redémarrer un conteneur Docker (13), activer ACME (2355) et un geste de Santé (2380), qui garde son propre code | 21 |
| 31 | lancer une sauvegarde programmée tout de suite (menu ⋯ de la ligne, « Run now » de Proxmox : un `vzdump` par nœud avec ses réglages et ses VM) ; succès et échec | 21 |
| 33 | job de sauvegarde (planificateur compris : activer, désactiver, stockage, horaire ; « Nettoyer » d'une VM supprimée qu'il cite) | 21 |
| 33 | job de sauvegarde depuis la fiche d'une VM : « Ajouter à » (la VM ajoutée, le reste inchangé), « Activer » une désactivée | 21 |
| 33 | job de sauvegarde, réglages avancés : rétention par heures, débit, rattrapage d'un passage manqué, mode de notification ; « Ne plus envoyer le mail de Proxmox » (`mailto` retiré) ; même code, aucun nouveau | 21 |
| 97 · 98 | lancer un outil · interrompre un job | 21 |
| 57 · 58 | couper les notifications du datacenter (fiche, 1 h, 4 h ou jusqu'à 8 h ; fin au détail) · les rétablir | 21 |
| 77 · 78 | alertes de Proxmox (Paramètres › Notifications) : cible et règle « tout » de {app} posées (sendmail, relais de l’hôte), mail d'essai au détail · retirées ; jamais un secret de {app} | 21 |
| 61 · 62 · 63 · 64 | identité Proxmox d'une personne (realm `wilco`) : utilisateur ou jeton créé · groupe changé · jeton ou utilisateur supprimé · provisionnement refusé (groupe suspect, personne douteuse). {app} la crée quand des droits sont donnés à un groupe. Le secret du jeton n'est jamais au détail | 21 |
| 65 | écritures avec le jeton du datacenter : identités Proxmox non actives sur ce datacenter, une ligne par datacenter au premier envoi | 21 |
| 66 · 67 · 68 | identités Proxmox, bloc de la fiche datacenter : arrêter seulement (comptes gardés) · arrêter et supprimer (comptes et jetons, nom du datacenter retapé) · jeton de création posé (refus compris, jamais le secret) ; armés | 21 |
| 69 | identités Proxmox, bloc de la fiche datacenter : passage demandé (« Relancer le passage »), sur ce datacenter seulement | 21 |
| 55 | référence de capacité (Rapports › Charge, « Enregistrer comme référence » : agrégats seulement, l'ancienne passe à l'historique ; « Retirer ») | 21 |
| 97 | lancer un job groupé (groupes de sauvegardes) | 31 |
| 26 · 27 · 51 | règle HA · politique HA · options du cluster, une fenêtre par groupe de l'onglet Options : migration, débits, HA, numéros de VM, étiquettes, console et clavier, divers. « Remettre le défaut » garde le même code | 22 |
| 51 | options du cluster : placement des VM HA (`crs` basic, static, dynamic), rééquilibrage en continu, réseau de la réplication, proxy HTTP ; placement « static » posé depuis la Santé (« Régler en static ») : même code | 22 |
| 71 · 75 · 73 | pool de ressources (fiche du datacenter › Pools) : créer · modifier (commentaire, stockages ; VM ajoutées ou retirées sous le 61 de chaque VM) · supprimer (pool vide seulement) | 22 |
| 26 | règle HA « garder ensemble » ou « séparer » (PVE 9, `resource-affinity`), commentaire, couper ou remettre une règle : même code que les autres règles HA | 22 |
| 12 · 13 | éteindre · redémarrer | 23 |
| 11 | démarrer un nœud éteint par son IPMI (iDRAC, iLO, Redfish ; refus compris) | 23 |
| 12 | arrêter proprement un nœud par son IPMI (Redfish GracefulShutdown, IPMI soft ; nœud vide ; refus compris) | 23 |
| 91 | écran d'un nœud capturé par son IPMI (iDRAC) pendant l'arrêt et le retour d'une maintenance (une entrée par étape ; refus compris) | 23 |
| 54 | certificat de l'IPMI d'un nœud : autre certificat présenté, connexion refusée avant le mot de passe (audité avec les deux empreintes) ; « Accepter le nouveau certificat » (Santé, admin infra, armement) | 23 |
| 94 | tester l'IPMI d'un nœud (fenêtre « IPMI ») : lue sans rien enregistrer ni changer ; échec compris | 23 |
| 51 · 52 | IPMI d'un nœud (enregistrer, modifier, retirer ; mot de passe jamais noté) · firmwares mis à jour par lui (job, un firmware à la fois ; le redémarrage qui les applique : 13) | 23 |
| 53 | CPU cible d'un nœud (Rapports › Charge, détail d'un hôte : modèle, cœurs, threads ; enregistrer, modifier, retirer ; données {app}, rien n'est écrit sur Proxmox) | 23 |
| 52 | « Vider puis mettre à jour » : la maintenance du nœud (vider, firmwares, redémarrer, ramener les VM) sous le n° de la maintenance, un seul job | 23 |
| 28 · 29 | maintenance HA · retour ignoré | 23 |
| 81 · 82 · 83 · 84 · 85 · 86 · 87 | mettre à jour · paquets · script SSH · governor · bandeau · certificat · programmer une maintenance (« Déprogrammer » garde ce code, avec sa ligne d'audit « Maintenance déprogrammée »). « Mettre à jour seulement », sur place, sans vider ni redémarrer, est sous 81, pour tout comme pour un seul paquet. Dans une maintenance, « Retirer le CD puis migrer » écrit 64 puis 21. « VM sans place au plan » est une question du job, sans code à elle : une VM migrée écrit 21, une VM éteinte garde le code de celles que la maintenance éteint | 23 (81, 83, 85 : 31 aussi) |
| 58 | reprendre une maintenance arrêtée, ou un ajout de nœud arrêté après l'entrée au cluster (l'entrée garde le n° du job repris) | 23 |
| 83 · 85 | fenêtre « Script SSH » (fiche d'un nœud, Santé, points à voir, menu Cluster) : script mis à jour, bandeau retiré, sur les nœuds cochés ; un job par datacenter ou PBS (pas de nouveau code) | 23 (31 aussi) |
| 88 | script SSH mis à jour au démarrage de {app} (`WILCO_SCRIPTS_AUTO=true` du docker compose), sous le compte « {app} (démarrage) », un serveur à la fois. Il n'y a pas d'armement : l'accord du compose vaut pour ce seul geste. L'audit garde une ligne par serveur et une ligne de bilan, qui va aussi dans la cloche des admins | 23 (31 aussi) |
| 97 | lancer une maintenance tout de suite (« lancer un outil » ; programmée : 87) ; « Zone par zone » : même code | 23 |
| 47 | monter de version un nœud (Proxmox VE 8 → 9, maintenance du nœud › « Monter en 9 »), un nœud à la fois, avec « Valider » obligatoire avant. Les dépôts et le dist-upgrade passent par la clé SSH. Les dépôts tiers sont rendus si vous l'acceptez. La lecture de pve8to9 est sans n° | 23 |
| 71 · 73 | ajouter · retirer un nœud | 23 |
| 52 | préparer un nouveau nœud par la clé SSH (« Ajouter un nœud ») : horloge et NTP, dépôts, DNS, noms des cartes, comptes, exporteur Prometheus, et leurs retraits | 23 |
| 52 | dépôts, NTP ou DNS d'un nœud en place réglés par la clé SSH (fiche, « Configurer l'hôte ») : même geste, même code ; échec compris | 23 |
| 52 | dépôts d'un cluster réglés depuis la Santé (« Passer au dépôt sans abonnement ») : un job, un nœud à la fois, `apt update` relu. Le job s'arrête au premier nœud en échec et revient en arrière | 23 |
| 56 | réseau d'un nouveau nœud (bond, VLAN, jumbo) : appliqué avec retour automatique, gardé ou revenu, sous le même code | 23 |
| 57 | aligner les noms du réseau des nœuds (Santé, « Aligner les noms ») : un job, un nœud à la fois ; pont recréé au nom majoritaire, cartes des VM rebranchées, appliqué et relu ; échec, annulation et refus compris | 23 |
| 59 | épingler les noms des cartes physiques puis redémarrer (« Aligner les noms ») : un job, un nœud à la fois, avec sa maintenance (vider, redémarrer, ramener), puis le nom relu. L'outil MCP `pin_network_cards` garde ce code, avec sa propre demande d'armement, qui nomme le nœud et les cartes | 23 |
| 93 | débit iperf3 entre un nouveau nœud et le nœud modèle | 23 |
| 21 | test HA d'un nouveau nœud : une VM migrée vers lui, puis revenue (job ; les migrations gardent leur code de VM) | 23 |
| 52 | 2FA de root : TOTP posé ou retiré, codes de secours créés (« Ajouter un nœud » ; Santé « Poser la 2FA de root » ; jamais le secret ni les codes) | 22 |
| 75 | modifier (lien de console) | 23 |
| 92 | shell (ouverture, puis fermeture sous le même n°) | 23 |
| 90 | « Lancer » une commande de lecture proposée par l'IA sur le nœud (Expliquer : ceph -s, qm config…) ; terminal prêt (commande tapée sans Entrée) : sous le code du shell (`2392`) ou de la console (`1191`), la conversation au détail | 23 |
| 31 · 32 | sauvegarder la configuration du nœud vers le PBS (la nuit ou à la demande) · restaurer (copie posée à côté) | 23 |
| 30 | « Sauvegarder l'hôte » d'une maintenance : copie en échec passée par « Continuer sans sauvegarde » (choix de la personne) ; la copie elle-même garde 31 | 23 |
| 99 | arrêter une tâche (tâche d'un nœud, d'un PBS) | 23, 31 |
| 75 | URL d'entrée d'un datacenter remplacée ou retirée, URL de secours devenue l'entrée (Santé) : même geste « modifier » | 21 |
| 56 | empreinte TLS acceptée après un changement (Santé) : ancienne et nouvelle au détail, confirmation de sécurité ; « Accepter la nouvelle empreinte » (Certificats) : même code, armement, empreinte relue au geste, échec audité | 21, 31 |
| 75 | empreinte TLS réépinglée après l'import d'un certificat posé par {app} sur le nœud épinglé (Certificats) : même geste « modifier », ancienne et nouvelle au détail ; échec audité | 21, 31 |
| 53 · 54 · 55 · 56 | cluster : lien corosync ajouté (second lien, ou lien manquant d'un nœud ; retour arrière au détail) · corosync relancé sur un nœud · QDevice posé (hôte tiers choisi à chaque fois) · QDevice relancé | 22 |
| 58 · 59 | lien corosync modifié (adresses, priorité), un nœud à la fois, le quorum relu après chacun, avec retour arrière automatique · retiré, jamais le lien 0 ni le dernier joignable. Le nom du cluster est retapé et le geste armé. Un échec et son retour arrière sont au détail | 22 |
| 61 | mapping PCI ou USB du datacenter créé (Datacenter › Mappings) : droit `Mapping.Modify` du jeton exigé, armement, échec compris | 22 |
| 24 · 25 | HA désarmée avant l'arrêt complet (PVE 9.1, `disarm-ha` en « freeze », seulement si le quorum ne risque rien) · réarmée à la remise en route ou à l'oubli de l'arrêt (`arm-ha`) ; échec compris | 22 |
| 55 | QDevice ajouté depuis la Santé (« Ajouter un QDevice ») : qnetd est posé sur un PBS joint par la clé. Les clés de root des nœuds sont autorisées le temps de `pvecm qdevice setup`, puis retirées. Un job, avec retour arrière en cas d'échec | 22 |
| 78 | compte Proxmox désactivé (Santé : compte inactif ou expiré, `enable=0`) ; 2FA de root : 52 | 22 |
| 57 | 2FA imposée à un domaine Proxmox (Santé « Imposer la 2FA au domaine », `tfa=type=oath`, admin infra, nom du domaine retapé) ; refus audité | 22 |
| 15 | redémarrer à froid par l'IPMI (power cycle, Santé « Redémarrer par l'IPMI », nœud figé sans VM en marche visible ; refus compris ; fiche › IPMI › « Redémarrer de force », nom du nœud tapé) ; allumer : 11 | 23 |
| 54 | empreinte de l'IPMI acceptée (IPMI : nouvelle empreinte vue, ancienne et nouvelle au détail) | 23 |
| 55 | ACME activé sur un nœud (compte et domaine) | 23 |
| 80 | geste d'un point de Santé demandé par un outil MCP (`fix_health_point`, armement : le point, la cible et le geste nommés ; le geste appliqué garde son propre code) | 23 |
| 86 | certificat d'un nœud ou d'un PBS importé · certificat renouvelé par ACME : même geste « certificat » ; PBS sous 3186 | 23, 31 |
| 50 | MTU alignée (pont et ports du pont, Santé « Aligner la MTU ») : appliquée avec retour automatique, gardée ou revenue | 23 |
| 60 | disque système nettoyé (journal, cache apt, anciens noyaux, Santé « Libérer le disque système » ; taille gagnée au détail) ; « Purger les anciens noyaux » (Santé, maintenance avant la mise à jour, clé SSH `kernel-purge`) : même code | 23 |
| 64 | maximum de l'ARC ZFS d'un nœud posé (Santé « Réduire l'ARC ZFS »), appliqué tout de suite et gardé dans `/etc/modprobe.d/zfs.conf` (initramfs refait si la racine est sur ZFS). Armé, avec l'ancien et le nouveau maximum au détail | 23 |
| 69 | disque ZFS remplacé (hors ligne, voyant, remplacé, resilver suivi ; Santé « Remplacer le disque ») ; test SMART long : 95 ; fuseaux alignés : 52 | 23 |
| 95 | test SMART long d'un disque hors OSD (Santé « Lancer un test long », clé SSH `smart-test`, armé, jamais seul ; résultat relu au point suivant) | 23 |
| 61 | service d'un nœud Proxmox relancé (Santé « Relancer le service », `POST nodes/{n}/services/{s}/restart`) | 23 |
| 62 · 63 | réseau d'un nœud (onglet Réseau) : pont, bond ou VLAN créé, modifié ou retiré en attente · appliqué avec retour automatique (clé SSH `net-guard`), gardé, revenu, ou attente annulée ; armement, échec compris | 23 |

### Stockage, sauvegarde et réseau

Vous trouverez ici les PBS, Ceph, les stockages et les ISO, puis le SDN, le pare-feu et les équipements du réseau.

| Code | Fonction | Objets |
|---|---|---|
| 34 · 35 · 36 | vérifier · purger · nettoyer | 31 |
| 12 · 13 | éteindre · redémarrer le serveur PBS (fiche du PBS, planificateur) | 31 |
| 81 | mettre à jour les paquets du serveur PBS par la clé SSH (un job) | 31 |
| 93 | tester la connexion d'un PBS enregistré (planificateur) | 31 |
| 32 | tester la restauration de la dernière sauvegarde d'un groupe (PBS › Contenu), armé. Un job restaure une VM temporaire au nom marqué, cartes réseau débranchées, la démarre, attend l'agent, puis l'arrête et la supprime, même en échec. Chacun de ces gestes garde son code | 31 |
| 97 | job groupé sur des groupes de sauvegardes cochés (contenu ; planificateur : vérifier les groupes choisis) | 31 |
| 37 · 38 · 39 | supprimer une sauvegarde · supprimer un groupe · protéger | 31 |
| 51 · 52 | notes · propriétaire | 31 |
| 51 · 52 · 53 | flags (maintenance Ceph ; poser ou retirer un flag isolé, onglet Flags) · PG · sites | 32 |
| 54 | autoscaler d'un pool (onglet Pools, sélecteur « Activé / Avertir seulement / Désactivé ») ; quota de taille d'un pool (« Quota », 0 le retire ; clé SSH) | 32 |
| 55 | vérifier un PG ou un pool (deep scrub, bouton « Vérifier » ; clé SSH) : refusé si `noscrub` ou `nodeep-scrub` est posé | 32 |
| 56 | réparer un PG endommagé (`ceph pg repair`, bouton « Réparer » de l'onglet Placement groups ; clé SSH) | 32 |
| 57 | créer un pool (onglet Pools, « Nouveau pool ») : nom, usage (RBD, CephFS, RGW), copies, stockage de Proxmox ajouté ; réglages avancés repliés (minimum, autoscaler, règle CRUSH, PG, taille cible) ; un job, par l'API | 32 |
| 58 | créer un serveur de métadonnées (MDS) d'un CephFS (« Nouveau CephFS ») : un par nœud choisi, avant le CephFS ; par l'API | 32 |
| 75 · 73 · 74 | modifier un pool (crayon) : réplicas, minimum, ratio cible, autoscaler · détruire un pool · détruire un CephFS et ses pools (corbeille, nom retapé). La destruction n'est autorisée que le temps du geste, même s'il échoue. Elle est refusée tant qu'une VM a un disque dessus ou qu'un stockage déclare le CephFS | 32 |
| 76 · 77 · 78 | règles CRUSH (onglet Règles CRUSH) : créer une règle répliquée (racine, une copie par niveau, classe de disques) · modifier une règle répliquée simple, refaite puis renommée, les pools basculés un par un · supprimer une règle qu'aucun pool n'utilise. La règle par défaut n'est jamais touchée | 32 |
| 59 | créer un CephFS (onglet Pools, « Nouveau CephFS ») : pools « nom_data » et « nom_metadata », stockage de Proxmox ajouté ; un second CephFS est permis ; un job (MDS manquants, attente, CephFS), par l'API | 32 |
| 61 · 71 | OSD : ajouter, retirer, recréer, redémarrer, « Débloquer et relancer » un OSD arrêté, « Relancer le moniteur » hors quorum · configurer Ceph, ou réparer sa cohérence (ceph.conf, moniteur recréé, manager relancé) | 32 |
| 61 | arrêter ou démarrer un OSD (icônes de la page Ceph) : même code que redémarrer, aucun nouveau | 32 |
| 61 | sortir ou remettre un OSD (`ceph osd out` / `in`, icônes de la page Ceph) : refusé si un pool passerait sous son `min_size` ; même code, aucun nouveau | 32 |
| 93 | faire de la place (Santé « Nettoyer », Outils › Ceph, menu Ceph d'un nœud) : corbeille RBD vidée, rééquilibrage `upmap`, base d'un moniteur compactée, vieux journaux, par la clé SSH (`ceph-trash-purge`, `ceph-balancer-upmap`, `ceph-mon-compact`, `sys-clean`) ; un job, une étape par geste | 32 |
| 91 | nettoyer les alertes de Ceph (page Ceph) : les plantages récents de démons (ceph crash ls-new) listés d'abord, puis archivés par la clé SSH ; une alerte encore active n'est jamais masquée | 32 |
| 92 | effacer les événements passés de Ceph (page Ceph) : alertes passagères (disque lent, réseau lent, lectures à refaire) mises en sourdine non collante par la clé SSH ; les plantages gardent le `3291` ; une alerte de données n'est jamais masquée | 32 |
| 81 | aligner les versions de Ceph (page Ceph, bandeau « Versions de Ceph mêlées ») : paquets Ceph du nœud en retard par la clé SSH, puis moniteur, manager et OSD redémarrés un par un ; un job | 32 |
| 13 | redémarrer les démons Ceph d'un nœud, un par un (Outils › Ceph). Ceph donne son accord avant chaque arrêt, et un MDS actif passe d'abord la main à un secours. Cette bascule du MDS garde le même code avant le redémarrage d'un nœud en maintenance | 32 |
| 71 | ajouter un stockage (dont le dossier du fleecing créé avec une sauvegarde programmée ; lire les dossiers des nœuds : lecture, sans n°) | 33 |
| 71 | stockage PBS chiffré : clé générée par Proxmox (montrée une fois) ou collée, clé maître facultative ; jamais la clé à l'audit | 33 |
| 71 | stockage PBS réservé à certains nœuds ouvert à un nouveau nœud, « Annuler » sous le même code | 33 |
| 65 · 66 · 67 | envoyer une ISO · supprimer une ISO · télécharger une image cloud ou un modèle LXC | 34 |
| 75 | renommer une ISO (menu ⋯) : `mv` par la clé SSH de maintenance sur le nœud (une fois par nœud pour un stockage local) ; refusée tant que l'ISO est dans un lecteur | 34 |
| 65 | télécharger une ISO sur un autre datacenter (menu ⋯) : la même fenêtre « Depuis une URL », remplie (adresse d'origine gardée, nom, somme), même geste et même code sur le datacenter choisi | 34 |
| 22 · 72 | déplacer · copier des ISO vers un autre stockage (case à cocher ou menu ⋯) : un job, une étape par ISO, taille et somme sha256 comparées. « Déplacer » ne retire l'original (`66`) qu'après cette vérification, et l'éjecte d'abord d'un lecteur (`1164`). Une ISO présente seulement sur un autre nœud est retéléchargée depuis son adresse d'origine, sous le même code | 34 |
| 51 | modifier | 41, 42 |
| 51 | SDN : annuler les changements en attente (« Annuler les changements » de la fenêtre Appliquer, `POST /cluster/sdn/rollback`) : même code que modifier | 41 |
| 71 · 51 | zone SDN QinQ (VLAN de service, protocole) et nœuds d'une zone (`nodes`), à la création ou à la modification : mêmes codes que créer et modifier | 41 |
| 51 | pare-feu d'une VM : activer, ajouter, modifier, activer ou couper une règle, supprimer une règle | 42 |
| 51 | pare-feu d'un nouveau nœud recopié du nœud modèle (options et règles), « Annuler » sous le même code | 42 |
| 52 | profils de pare-feu appliqués (Outils › Profils de pare-feu) à des VM, des LXC, des nœuds ou des datacenters : un job par datacenter, une étape par cible. Seules les règles marquées `[wilco-profil:clé]` sont remplacées. Le geste est refusé s'il coupe l'accès de {app} (8006, 22). Enregistrer un profil met aussi ses cibles à jour | 42 |
| 53 | profil de pare-feu retiré d'une VM ou d'un LXC (fiche › Pare-feu, « Retirer de cette VM ») : seules les règles marquées de ce profil sont supprimées, jamais celles écrites à la main ni d'un autre profil ; l'application enregistrée est oubliée | 42 |
| 71 · 75 · 73 | profil de pare-feu créé (aussi « Dupliquer » et « Restaurer les modèles ») · modifié · supprimé : rien vers Proxmox, datacenter `0` ; les règles posées restent à la suppression | 42 |
| 51 | pare-feu d'un nœud (onglet Pare-feu du nœud) : options, règles et règles d'accès de {app}. Le geste est refusé s'il coupe l'accès de {app} (8006, 22), même pare-feu éteint. La lecture du journal est sans n° | 42 |
| 51 | options du pare-feu d'une VM (carte « Options du pare-feu ») : politiques, filtres MAC et IP, journal ; journal en lecture, sans n° : même code que modifier | 42 |
| 51 | groupe de sécurité du datacenter : créer, commentaire, supprimer (refusé tant qu'une règle le cite), ajouter, modifier, supprimer une règle du groupe ; refus si l'accès de {app} serait coupé : même code que modifier | 42 |
| 51 | retour automatique du pare-feu d'un datacenter, d'un nœud, d'un groupe ou de profils : minuterie posée avant la modification (`fw-guard`), puis modification gardée (`fw-keep`) ou ancien pare-feu remis (`fw-revert`). Un groupe est en lecture seule, et refusé, si le pare-feu d'un nœud est illisible | 42 |
| 51 | pare-feu d'un VNet (SDN, PVE 8.3+) : options (activé, politique et journal du transfert), règles de transfert : même code que modifier | 42 |
| 51 | adresses d'un VNet (IPAM) : réserver une adresse (première libre proposée), libérer une adresse réservée à la main : même code que modifier | 41 |
| 71 · 51 | zone SDN : IPAM, serveur DNS, DNS inverse et zone DNS, à la création ou à la modification : mêmes codes que créer et modifier | 41 |
| 71 · 75 · 73 | ajouter · modifier · retirer (rapport Réseau : appareil, tunnel, VLAN) | 44 |
| 51 · 52 · 53 | site d'un reverse proxy ajouté · modifié · retiré depuis {app} (page Reverse proxy, outils MCP) : armé sur la production, aperçu d'abord ; refusé par le proxy (routeur en erreur, `haproxy -c`, rechargement), l'ancien fichier est remis sous le même code | 44 |
| 54 | compte d'écriture d'un reverse proxy installé par l'agent invité (« Installer le compte d'écriture »), quand le serveur du proxy est une VM d'un datacenter géré. Le compte est créé s'il manque, la clé de {app} remplace l'ancienne et un essai SSH suit. Armé sur le datacenter de la VM. La commande est aussi inscrite sous la commande libre | 44 |
| 55 · 56 · 57 | « Connecter » un reverse proxy par l'agent invité en lecture seule · en lecture et écriture · retirer l'écriture. Le serveur du proxy doit être une VM d'un datacenter géré. Sur HAProxy, la lecture crée un compte limité au fichier ; Traefik se lit par son API. L'écriture ajoute le compte de 54. La retirer enlève les droits et la clé de {app}, et garde le compte. Armé sur le datacenter de la VM. La commande est aussi inscrite sous la commande libre | 44 |
| 11 | démarrer le serveur PBS par son IPMI (Santé « Allumer le PBS ») | 31 |
| 54 | service du PBS relancé (`proxmox-backup-proxy`, Santé « Redémarrer le service », verbe de la clé SSH) | 31 |
| 55 | carte de gestion d'un PBS déclarée (Santé « Allumer ») : type, adresse, compte ; mot de passe au coffre, jamais à l'audit | 31 |
| 34 · 35 · 89 | tâche PBS relancée depuis Santé : vérifier · purger · synchroniser | 31 |
| 33 | job du PBS (onglet Jobs) : synchro, purge ou vérification créé, modifié ou supprimé ; « retirer ce qui a disparu » coché : nom du job retapé ; armé ; « Lancer » garde 34 · 35 · 89 | 31 |
| 56 | remote d'un PBS ajouté (empreinte lue par {app}) ou retiré (refusé tant qu'un job de synchro s'en sert) ; jamais le secret à l'audit | 31 |
| 57 | namespace créé dans un datastore (onglet Datastores) | 31 |
| 58 | datastore créé (onglet Datastores), dans un dossier existant ou sur un disque libre formaté en ext4 ou xfs. Le disque est refusé si PBS ne le dit pas « libre », ou s'il a une partition ou un datastore. Son nom est retapé. Un job, avec un nettoyage planifié ensuite | 31 |
| 59 | synchro entre deux PBS connus de {app} (onglet Jobs, « Synchroniser vers / depuis un autre PBS »), armée et auditée sur les deux. La source reçoit le compte `wilco-sync@pbs`, un jeton propre à la cible et le rôle `DatastoreReader` sur le datastore lu. La cible reçoit le remote `wilco-<source>` et le job de synchro. Le secret n'est jamais à l'audit | 31 |
| 75 · 62 | stockage modifié (empreinte PBS mise à jour, réactivé, nœuds, Santé) · métadonnées d'un pool LVM-thin agrandies | 33 |
| 75 | stockage : snippets autorisés depuis « Préparer un modèle prêt à l'emploi » : contenu « snippets » ajouté (répertoire, NFS, CephFS), réglage du stockage des snippets rempli s'il était vide | 33 |
| 75 · 77 · 78 · 73 | stockage depuis l'onglet Stockage du datacenter : modifier (contenu, nœuds, rétention) · activer · désactiver · retirer de Proxmox (déclaration seule, données gardées) ; refusés tant qu'une VM a un disque ou une ISO dessus ; « réactivé » de Santé garde le 75 | 33 |
| 71 | ajouter un stockage SMB, répertoire ou iSCSI | 33 |
| 71 | ajouter un stockage CephFS, RBD, LVM, LVM-thin ou ZFS existant (déclaré seulement) ; lire les CephFS, pools et volumes du nœud : lecture, sans n° | 33 |
| 35 | purger un stockage selon sa règle de rétention (menu d'une ligne de l'onglet Stockage) : aperçu de Proxmox, nom retapé, un job (une étape par nœud d'un stockage local) | 33 |
| 51 | dossier d'un stockage « Répertoire » créé sur un nœud choisi (« dir-create » de la clé SSH) ; un dossier déjà présent est gardé, jamais supprimé | 33 |
| 34 · 36 · 37 | ZFS (Santé) : scrub lancé · erreurs effacées (`zpool clear`) · contenu supprimé d'un stockage (sauvegarde, jamais la dernière d'une VM ; cochée à la main) | 33 |
| 39 | note et protection d'une sauvegarde NAS (fiche de la VM, menu ⋯ de la ligne) : posées ou retirées ensemble, armé, audité | 33 |
| 51 · 52 · 53 · 91 | gestes de Ceph lancés depuis Santé, sous les mêmes codes que la page Ceph. OSD : 61. Moniteur et manager relancés : 71. PG : 52. Règle 2 sites : 53. Application de pool : 51. Plantages : 91 | 32 |

### Clients et labo

Ces codes concernent les clients, leur catalogue, les partenaires et les environnements du labo.

| Code | Fonction | Objets |
|---|---|---|
| 71 · 76 · 75 · 77 · 78 · 73 | créer · importer · modifier · activer · désactiver · supprimer | 51 |
| 51 · 52 · 53 · 54 | opération demandée (enchaînement : ses VM sous ce n°) · lancer · fin d'exécution (n° du lancement) · arrêter l'exécution | 51 |
| 88 · 89 · 93 | déployer · synchroniser Semaphore · contrôler | 51 |
| 58 · 59 | relancer le déploiement · l'abandonner | 51 |
| 79 | reprendre un client détecté : sa fiche créée depuis les VLAN de ses zones, son pool et son état OpenTofu lus, sans rien écrire dans Proxmox ni Terrakube ; datacenter armé, refus compris | 51 |
| 56 · 57 | déployer le réseau d'un client par OpenTofu : un job, plan lancé par Semaphore ou Terrakube, relu, puis appliqué. Le datacenter est armé, et le code `code-NN` (code et n° du client) ressaisi · plan refusé s'il détruit, remplace ou est illisible : rien n'est appliqué | 51 |
| 60 · 61 · 62 · 63 | paquets d'application : ajouter (somme SHA-256 comparée, fiche lue ; Admin infra) · revérifier la somme, sur demande ou avant chaque installation (différente : paquet retiré) · installer un paquet par Ansible (Semaphore) sur une machine d'un environnement composé · sondes de l'environnement créées et fiche activée | 51 |
| 74 | supprimer la fiche d'un client jamais déployé : ni VM dans son pool, ni déploiement ni sonde ; nom retapé, datacenter armé ; distinct de 73 (détruire l'environnement) | 51 |
| 52 · 73 · 88 | job qui suit une tâche Semaphore d'un client : le code de son lancement, soit lancer (`5152`), détruire (`5173`) ou déployer (`5188`) | 51 |
| 55 | ranger les machines (environnement Production, Test ou Staging, rôle) : classement dans {app} seul, sans armement ni écriture Proxmox, une ligne par enregistrement | 51 |
| 66 · 67 · 68 | compte du portail du client, dans l'annuaire des clients : créé, repris, remplacé ou rôle changé · retiré, et supprimé s'il n'est dans aucun autre groupe (le groupe est recréé) · groupe `client-<nom>` créé, renommé ou supprimé par le passage des groupes. Armés, adresse et groupe au détail | 51 |
| 71 · 75 · 73 | créer · modifier (nom, datacenter et pool de ses serveurs propres) · supprimer (seulement sans client rattaché ni groupe de l'annuaire relié, nom retapé) | 55 |
| 51 · 52 | rattacher des clients (un client chez un autre partenaire en est retiré, dit au détail) · retirer un client ; sans armement | 55 |
| 91 | console d'une VM depuis la fiche d'un client (Support), sans armement, sous le code de la console d'une VM (`1191`), le client au détail. Redémarrer ou démarrer depuis la carte de la VM écrit le code de la fiche client (51) et celui de la VM | VM |
| 71 · 75 | créer · modifier | 52 |
| 52 | changer de canal (fiche, carré Version) : la mise à jour lancée vers la dernière version d'un autre canal, n° du lancement ; pastilles et filtre par canal : lecture, sans n° | 51 |
| 71 · 73 | créer · supprimer l'environnement (son job et son entrée « environnement » ont le même n°) ; la version choisie à la création est notée sous le même n° | 53 |
| 41 · 42 · 43 | snapshot : prendre (état propre compris) · revenir (retour à l'état propre, retour la nuit) · supprimer | 53 |
| 12 · 51 · 52 · 53 · 91 | éteindre (expiration) · configurer · identifiants · prolonger · bureau à distance | 53 |
| 54 | « Pas ce soir » : saute l'extinction de ce soir, elle reprend le lendemain | 53 |
| 75 | modifier la note de l'environnement (pourquoi, ticket) | 53 |
| 51 | accès au modèle | 54 |
| — | Rapports › Failles › « Sourdines » : liste des sourdines en cours, lecture seule, sans n° ; « Réactiver » garde le 52 | 98 |
| — | Paramètres › Notifications › « En cours » : événements que le moteur voit et raison de chacun, lecture seule, sans n° | 94 |
| — | Rapports › Charge et optimisation › « Ajouter des VM » : simulation locale sur le rapport lu, lecture seule, sans n° | 94 |
| — | Fiche client › menu ⋯ › Bilan : lecture seule, sans n° (copie ou impression des contrôles déjà lus, rien n'est écrit) | 51 |

### {app} {#wilco}

Ces codes concernent {app} lui-même : comptes, droits, réglages, intégrations, Santé, services des VM, failles et sondes.

| Code | Fonction | Objets |
|---|---|---|
| 71 · 75 · 73 | créer · modifier · supprimer | 91, 92, 93 |
| 51 · 52 · 53 · 54 | mot de passe défini · réinitialisé · changé · mon compte | 91 |
| 52 | mot de passe d'un admin réinitialisé : par mail à son adresse vérifiée, sinon demandé · confirmé par un autre admin (54 · 55, comme un retrait d'admin), jamais le mot de passe | 91 |
| 55 · 56 · 57 · 58 | clé créée · révoquée · voir comme · fin de voir comme | 91 |
| 60 | droits d'une clé API/MCP modifiés, par la personne ou par un administrateur, ou ses groupes d'objets (Mon compte et Droits › Clés API/MCP). L'avant et l'après sont au détail. Un administrateur ne peut que resserrer les groupes d'objets | 91 |
| 61 · 62 · 63 · 64 | mandat d'une clé API/MCP (Mon compte › Clés API/MCP) : signé avec une passkey (sans signature, rien n'est donné, et le refus est audité) · retiré · utilisé sans redemander d'accord, sous le n° de l'opération quand il y en a un · tombé, écrit par le système (clé révoquée ou réduite, droits ou armement perdus, groupe supprimé) | 91 |
| 59 | connexion locale (réussie, refusée, bloquée ; avec l'IP) | 91 |
| 59 | connexion par un fournisseur OpenID ou par l'annuaire : même geste « connexion », la méthode dans le détail | 91 |
| 93 | tester un compte : ce qu'obtiendrait une personne avant sa 1re connexion | 91 |
| 71 · 52 · 73 | compte de secours (bris de glace, Paramètres › Sécurité) : créer · nouveau mot de passe fort · supprimer (jamais le mot de passe) ; sa connexion : 59 | 91 |
| 54 · 75 | choix des notifications : cloche, mail, Teams et webhook par famille, par la personne (Mon compte, 91) · défauts d'un profil (Droits, 93) ; avant et après au détail ; « Revenir aux valeurs de mon profil » : mêmes n° | 91, 93 |
| 54 | destination personnelle (Mon compte) : Teams relié, webhook enregistré ou retiré (format et hôte au détail, jamais l'adresse) | 91 |
| 93 | essai d'une destination personnelle (Mon compte › Mes destinations › Tester, Teams ou webhook ; le résultat au détail, jamais l'adresse) | 95 |
| 77 | adresse mail vérifiée par un code (Mon compte) : code envoyé, code refusé, adresse vérifiée, sous le même code (jamais le code) | 91 |
| — | connexion par un compte de secours : notification aux admins, au journal des notifications, sans n° | 91 |
| 71 · 52 · 53 | relier un groupe d'un fournisseur ou de l'annuaire : groupe créé, droit donné, droit retiré | 92 |
| — | groupe relié : aperçu « Ce que ça change » avant un rôle ou un périmètre changé : lecture, sans n° ; l'enregistrement : 52 · 53 | 92 |
| 52 · 53 | groupe de l'annuaire des clients relié à un client ou un partenaire avec un rôle du portail (Droits › Groupes reliés), relié ou modifié · retiré. Le groupe, le rôle et le périmètre sont au détail. L'ancien réglage « securite.portail.annuaire.acces » est repris une seule fois, sous 52. La recherche du nom est une lecture, sans n° | 92 |
| 51 · 52 · 53 | membres · droit donné · droit retiré | 92 |
| 54 · 55 · 56 · 57 | retrait d'un rôle d'admin : demandé · confirmé par un autre admin (le retrait lui-même : 53) · refusé · expiré | 92 |
| 54 · 55 · 56 · 57 | admin donné (rôle, groupe, groupe d'annuaire, rôle étendu, compte réactivé ou créé) : mêmes n° que le retrait ; le geste lui-même garde le sien | 92 |
| 58 | nouvel administrateur : une personne vient de recevoir un rôle d'admin (rôle, groupe, groupe relié, relecture des groupes Entra, connexion, rôle étendu). Le rôle, le périmètre et qui l'a donné sont au détail. Les admins sont prévenus par la notification « Nouvel administrateur » et par la cloche | 92 |
| 87 · 88 · 89 · 90 | demande d'accès : une personne venue par OpenID ou l'annuaire arrive par un groupe relié qui la ferait admin, et ce groupe est retenu · acceptée par un autre admin (le groupe est donné, puis 58) · refusée ou annulée · expirée. Le groupe et le rôle sont au détail | 92 |
| 79 | rafraîchir un groupe Entra relié : membres relus tout de suite dans Graph ; arrivés, partis, retenus (demande d'accès) et jamais venus au détail ; les changements de membres : 51 | 92 |
| 56 | demande d'un geste d'admin annulée par celui qui l'a faite, ou refusée d'office avec le compte ou le groupe supprimé : sous le n° du refus | 92 |
| 81 · 82 · 83 | groupe d'objets (Droits › Objets) : créé · modifié (objets avant et après, personnes et clés touchées au détail) · supprimé. Une suppression écrit aussi un 82 par groupe parent, sous le même n°. Un refus garde le code du geste | 92 |
| 84 | périmètre changé par Proxmox : une VM change de pool, qui la voit en plus ou en moins ; écrit par le système | 92 |
| 51 · 52 · 53 | paramètre · réglages du labo · tableau de bord par défaut | 94 |
| 75 | adresse de l'application changée (Paramètres › Sécurité, armé) : avant → après, et les adresses de retour à mettre à jour si l'hôte change ; refus sans armement audité | 94 |
| 94 | écran mural : créé, enregistré (pages, colonnes et réglages des blocs compris), renommé, dupliqué, supprimé (Rapports › Écrans muraux) | 94 |
| 32 · 37 · 36 · 35 | corbeille (Administration › Corbeille) : objet restauré, sous un autre nom si le sien est pris (ce qui s'est perdu est au détail) · effacé pour de bon · corbeille vidée · purge des éléments plus vieux que « Corbeille : durée ». Mettre un objet à la corbeille garde le code de sa suppression | 94 |
| 71 · 73 | lien d'affichage d'un écran mural (« Partager ») : créé (nom, début du jeton, fin de validité ; jamais le jeton) · révoqué | 94 |
| 71 · 52 · 51 | premier lancement (base vide) : premier compte créé, rôle Admin infra donné, nom, liens et réglages enregistrés comme un paramètre (jamais le code ni le mot de passe) | 91, 92, 94 |
| 71 · 52 · 51 | première installation (assistant) : compte local de secours créé, rôle Admin infra donné, puis marque, thème, connexion, adresse, HTTPS et connecteurs enregistrés comme des paramètres. Le code émis et les essais faux sont audités, jamais le code, le mot de passe ni un secret | 91, 92, 94 |
| 51 | logo de la marque (Paramètres › Marque) : envoyé ou retiré, enregistré comme un paramètre | 94 |
| 54 · 93 | méthode de connexion (fournisseur OpenID, annuaire : ajouter, modifier, retirer ; jamais le secret) · la tester | 94 |
| 55 | journal d'audit exporté en CSV : filtres, nombre de lignes, plafond atteint | 94 |
| 58 | chaîne d'audit reprise : lignes écrites sans empreinte après un retour à une version sans chaîne d'audit, couvertes par une marque écrite par le journal (premiers et derniers numéros de ligne) | 94 |
| 59 | reprise de la chaîne d'audit demandée par un admin (`POST api/audit/chaine/reprise`) : seule cette demande autorise la marque 58, posée à son écriture ; rien à couvrir : la demande tombe | 94 |
| 31 · 50 | code de secours du coffre (État de {app}) : créé, avec une copie chiffrée des secrets et de la clé de l'audit (l'ancien code n'ouvre plus rien) · coffre restauré avec ce code. Réservé à l'Admin infra, avec armement. Les refus sont audités, jamais le code | 94 |
| 56 · 57 | configuration exportée · importée (Administration › Exporter / Importer) : parties, mode, secrets exclus ou chiffrés (jamais le mot de passe d'export) | 94 |
| — | nouvelle personne sans droit : notification au journal des notifications, sans n° | 91 |
| — | console VNC : « Capture » de l'écran en PNG : téléchargée par le navigateur, rien n'est envoyé ni changé, sans n° | 91 |
| — | alertes « Conteneur Docker en échec » (unhealthy, redémarrage en boucle) et « Hôte Docker illisible » : notification, sans n° | 91 |
| 51 · 52 · 93 | modifier · clé SSH des nœuds · tester (essai d'un webhook sortant compris) | 95 |
| 71 · 75 · 73 | ajouter · modifier · retirer un webhook sortant ; ses envois au journal des notifications, sans n° | 95 |
| 51 · 52 | ignorer · réactiver | 96 |
| 79 | lancer la détection : la lecture de toutes les VM démarrée à la main (Rapports › Services › Lecture) ; « Détecter » une seule VM est une lecture seule, sans n° | 97 |
| 79 | lancer le scan des failles d'un datacenter (planificateur) : ses VM relues, puis les bases ; succès et échec | 98 |
| 97 | envoyer le rapport par mail tout de suite (planificateur) : aux destinataires du rapport ; succès et échec | 94 |
| 51 · 52 | mettre en sourdine une faille ou un paquet sans correctif publié (raison, date de revue) · la réactiver ; le correctif paru, la revue passée : elle revient seule, sans n° | 98 |
| — | mail d'un passage de sauvegarde (journal des notifications, sans n°) ; son modèle, proposé par l'IA ou non, s'enregistre comme un paramètre (51) | 94 |
| — | règles de Paramètres › Notifications : enregistrées comme un paramètre (51) ; envois « Dès qu'il arrive » au journal des notifications, sans n° | 94 |
| — | mail de rapport : mise en page et mots-clés enregistrés comme un paramètre (51) ; envoi programmé et essai au journal des notifications, sans n° | 94 |
| — | Paramètres › Cloud-init : images proposées : cochées, n° donné d'office ; enregistrées comme un paramètre (51) ; colonne « Dernière image » : lecture, sans n° | 94 |
| — | majeures des canaux de la version (Paramètres › Clients) : enregistrées comme un paramètre (51) | 94 |
| — | liste des canaux de la version (Paramètres › Clients) : ajouter, renommer, couleur, majeure, ordre, retirer ; enregistrée comme un paramètre (51) | 94 |
| — | Rapports › Sauvegardes : lecture seule, sans n° ; son seuil « sans sauvegarde depuis plus de », réglé sur place, s'enregistre comme un paramètre (51) | 94 |
| — | Rapports › Failles et Installé, fiche VM › Logiciels : lecture seule, sans n°. « Réessayer » et « Scanner toutes les VM et LXC » relisent sans rien changer. Leurs réglages s'enregistrent comme un paramètre (51), le script de la clé SSH comme les autres (83) | 94 |
| — | Rapports › Disponibilité : lecture seule, sans n° ; ses réglages s'enregistrent comme un paramètre (51) | 94 |
| — | Rapports › Charge et optimisation : lecture seule, sans n° (lit la RRD des nœuds et des VM, Ceph et la KSM ; rien n'est changé ; CPU cible et référence : 53 et 55) ; son seuil « RAM RRD au-dessus de l'allouée » s'enregistre comme un paramètre (51) | 94 |
| 71 · 75 · 73 | connecteur Gatus ajouté · modifié · retiré ; jamais le secret | 95 |
| 71 · 75 · 93 | annuaire des clients du portail (Entra External ID) : étapes faites ou reprises, leur statut au détail · secret de l'application renouvelé · connexion de l'opérateur par code d'appareil. Armé, jamais le secret ni un jeton au détail | 95 |
| 71 · 93 | connexion de l'équipe à Entra ID (Intégrations › Identités) : application « {app} » créée ou reprise, le statut de chaque étape au détail · connexion de l'opérateur par code d'appareil. Armé, jamais le secret ni un jeton au détail | 95 |
| 53 | `wilco.yaml` de Gatus écrit : sondes générées, fichier et empreinte au détail | 95 |
| 71 · 75 · 73 · 76 | sonde Gatus ajoutée · modifiée · retirée · importée d'Uptime Kuma ; les sondes migrées ensemble : un job, un seul n° | 99 |
| 77 · 78 | sonde Gatus mise en pause · reprise | 99 |
| 76 · 86 | certificat de {app} importé · régénéré (Paramètres › Sécurité) ; jamais la clé privée | 94 |
| 53 | geste sûr appliqué seul (Santé) : compte rendu audité ; le geste appliqué garde son propre code et son n°, `auto` au détail | 96 |
| 71 · 75 · 73 · 77 · 78 | alerte sur motif des Journaux ajoutée · modifiée · retirée · mise en pause · reprise ; ses déclenchements : cloche, Santé et journal des notifications, sans n° | 96 |
| — | Journaux (Infrastructure › Journaux) : lecture seule, sans n° (syslog des nœuds par l'API) ; une VM se lit sous le code de « Dernières erreurs » (92), un conteneur sous celui des journaux Docker (91) | 96 |
