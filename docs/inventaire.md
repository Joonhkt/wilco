# Inventaire

L'**Inventaire** réunit les VM, les modèles, les conteneurs LXC et les conteneurs Docker de tous vos datacenters. C'est ici que vous retrouvez une machine, que vous agissez sur une ou plusieurs à la fois, et que vous en créez de nouvelles. La fin de la page est consacrée aux images ISO et aux modèles.

![Inventaire](images/page-inventaire.png)

## En résumé {#en-resume}

- **[Recherche et filtres](#rechercher-et-filtrer)** : retrouver une machine par son nom, son IP, son système ou son état.
- **[Actions groupées](#selection-multiple-et-actions-groupees)** : agir sur plusieurs VM en une seule opération.
- **[Nouvelle VM](#nouvelle-vm)** : créer une VM, un conteneur LXC ou une pile Docker.
- **[ISO](#page-iso-et-images)** : ajouter, monter, déplacer ou copier des images d'installation.
- **[Modèles](#modeles-cloud-init)** : préparer les modèles qui servent à créer des VM en une minute.
- **[Adresses lisibles](#adresses-lisibles)** : partager un lien direct vers une VM ou un nœud.

## Retrouver une VM et agir dessus {#etapes}

Ces étapes vous mènent de la recherche d'une VM à l'action, sur une seule ou sur plusieurs à la fois.

1. Ouvrez **Inventaire**, puis l'onglet d'un datacenter, ou **Tout**.

   ![Onglets de l'Inventaire](images/inventaire-1.png)

2. Tapez dans la recherche : nom, VMID, nœud, tag, pile, image, adresse IP ou MAC.

   ![Recherche](images/inventaire-2.png)

3. Affinez avec les filtres : **Statut**, **Nœud**, **Pool**, **OS**, **Tags**. Un clic coche, plusieurs valeurs se cochent.

   ![Filtre Statut](images/inventaire-3.png)

4. Cliquez le nom pour ouvrir la fiche. Clic droit : les actions, sans l'ouvrir.

   ![Clic droit sur une VM](images/inventaire-4.png)

5. Cochez plusieurs VM : la barre d'actions groupées apparaît en bas.

   ![Actions groupées](images/inventaire-5.png)

6. Pour garder la liste : l'icône **CSV** l'exporte, et l'adresse de la page retient recherche et filtres.

## Bon à savoir {#bon-a-savoir}

- **N objets filtrés**, au bout de la recherche, compte ce que les filtres cachent. Un clic les remet à zéro.
- Pour créer une VM pas à pas, voyez [Créer une VM](creer-une-vm.md). Tous les réglages du formulaire sont dans [Nouvelle VM](#nouvelle-vm).

## Vues et dispositions {#vues-et-dispositions}

Vous pouvez adapter la liste à votre façon de travailler : ce qu'elle montre, comment elle est rangée et où s'ouvre une fiche.

- Les boutons de type (**VM**, **Modèles**, **LXC**, **Docker**) se cochent et se décochent d'un clic. Un double-clic garde ce type seul.
- **Regroupement** : **Liste** montre les VM seules, et leur nœud au survol. **Par nœud** les range sous leur nœud, avec sa charge.
- **Disposition** : la fiche d'une VM s'ouvre en **Pleine page**, **Côte à côte** avec la liste, ou dans un **Panneau** par-dessus la liste. **Agrandir** la passe en pleine page, **✕** ou Échap la ferme.
- Votre navigateur retient ces choix. **Liste** et **Pleine page** sont les choix d'office.

## Chiffres clés {#chiffres-cles}

Les tuiles du haut résument l'état de votre parc et servent de raccourcis. Un clic sur une tuile filtre la liste, un second clic retire le filtre. Chaque tuile tient compte des autres filtres.

- Les **modèles** sont comptés à part : le total est la somme des VM en marche, arrêtées, en pause et des modèles.
- **sous HA** est cerclée de rouge si une ressource est en erreur ou sans quorum.
- **config en attente** compte les VM en marche dont un changement attend le prochain redémarrage. Le survol dit ce qui attend, VM par VM. Pour appliquer ces changements, cochez les VM, puis cliquez **Redémarrer**.
- **évacuées** compte les VM parties de leur nœud pendant une maintenance et pas encore ramenées. Leur ligne indique le nœud d'origine.
- Ces deux dernières tuiles n'apparaissent que s'il y a des VM concernées. Les changements en attente sont relus toutes les 5 minutes (Paramètres). Ceux de cloud-init n'y sont pas : ils se voient dans la fiche de la VM.

## Nœuds {#noeuds}

Avec le regroupement **Par nœud**, chaque nœud a son en-tête. Voici comment le lire.

- L'en-tête d'un nœud donne ses VM en marche (« 7/8 »), l'état de son agent HA (bouclier) et sa charge CPU et RAM. Un clic replie le nœud, et sa case coche toutes ses VM.
- Sur la page du nœud, le survol de la RAM la répartit entre les VM en marche, le système, le cache et Ceph.

## Rechercher et filtrer {#rechercher-et-filtrer}

Dans un grand parc, la recherche et les filtres se combinent pour n'afficher que les machines utiles. Vous verrez ici ce que chacun reconnaît, et comment partager le résultat.

### Rechercher {#rechercher}

- La recherche porte sur le nom, le VMID, le nœud, le tag, le pool, le système lu par l'agent, la pile, l'image, l'adresse IP et l'adresse MAC. Le nom d'un client trouve ses VM.
- Si vous tapez plusieurs mots, ils doivent tous s'y trouver (`docker 01`).
- Une IP se cherche entière, par un morceau (`172.21.3.`, `110.112`) ou par réseau (`172.21.3.0/24`). Une adresse MAC se cherche entière ou par son début (`aa:bb:cc` ou `aa-bb-cc`).

### Filtrer {#filtrer}

- Les [filtres](navigation.md#listes-deroulantes-et-filtres) sont **Statut**, **HA**, **Nœud**, **Pool**, **OS**, **Tags** et **VNet**. **VNet** n'apparaît que si le SDN est utilisé.
- **Statut** propose aussi des cas à surveiller :
  - **Sans agent QEMU** : l'option est désactivée sur la VM.
  - **Agent QEMU muet** : la VM est en marche, mais l'agent ne répond pas.
  - **Redémarrée récemment** : la VM tourne depuis moins de 24 heures ([seuil réglable](parametres.md#interface)).
  - **Supprimée** : la VM est supprimée, mais une sauvegarde reste. Ces VM sont affichées d'office : décochez pour les masquer.
- **OS** propose aussi **Hors support**. La colonne OS signale une version en fin de support, ou qui le sera bientôt.
- Les boutons de type ne sont pas des filtres : **N objets filtrés** ne les compte pas et ne les remet pas à zéro.

### Trier et partager {#trier-et-partager}

- Un clic sur un titre de colonne trie la liste. Pour **CPU** et **RAM**, chaque clic passe au tri suivant : alloués, utilisés, puis maximum sur 24 heures. Les VM arrêtées restent en bas.
- La recherche, le type et les filtres sont écrits dans l'adresse (`/inventory?dc=paris-dc1&status=stopped&q=compta`). Un lien copié rend donc la même liste.

## Lignes {#lignes}

Une ligne donne l'essentiel d'une machine sans ouvrir sa fiche. Cette section explique ses icônes, ses couleurs et ses colonnes.

- Un cadenas à la place du statut signale un verrou Proxmox. L'icône grise devant le nom est celle du système.
- **IP** montre l'adresse publique, sinon celle lue par l'agent. « +N » signale d'autres adresses.
- **CPU** et **RAM** montrent la valeur configurée. Le remplissage suit l'usage : bleu, orange dès 80 %, rouge dès 95 % (seuils RAM de la [Santé](sante.md)). L'usage exact est au survol, et la forme se règle dans [Paramètres](parametres.md#interface).
- **Disque** additionne tous les disques de la VM, pas seulement celui de démarrage.
- « config en attente », en orange, signale des changements qui attendent un redémarrage. Le survol les liste, et la fiche donne le détail dans **Ressources**.
- À droite se trouvent la **console**, visible au survol, et le menu **…** des actions. Un modèle ne peut être ni démarré, ni éteint, et n'a pas de console.

### VM supprimée {#vm-supprimee}

Une VM supprimée dont une sauvegarde reste est grisée, en bas de son datacenter. Un clic ouvre sa fiche, qui raconte **Sa vie**. La seule action possible est **Restaurer**, qui crée une nouvelle VM depuis la dernière sauvegarde PBS. La ligne disparaît quand il ne reste plus de sauvegarde, ou quand la VM revient.

## Clic droit {#clic-droit}

Le clic droit est le chemin le plus court vers une action, sans ouvrir la fiche. Son menu dépend de l'objet visé.

- Sur une **VM** : alimentation, console, migration, sauvegarde et déplacement des disques.
- Sur une **VM cochée parmi plusieurs**, l'action porte sur toutes les VM cochées, et le menu le dit : « Démarrer les 3 ».
- Sur un **nœud** : maintenance, redémarrage, création, VM du nœud et mises à jour.
- Sur un **stockage** : les stockages du nœud. Sur l'**onglet d'un datacenter** : création, inventaire et rapports.
- Tous ces menus proposent **Ouvrir dans Proxmox**.

Quand un datacenter est choisi, son bouton d'armement est dans l'en-tête de l'Inventaire. Il n'est pas dans **Tout**.

## Nouvelle VM {#nouvelle-vm}

**Créer** ouvre un formulaire pour une VM, un conteneur LXC ou une pile Docker. Il faut la fonction **Création et suppression de VM**. Tout y est déjà choisi, d'après vos derniers choix sur ce datacenter. Cette section explique chaque réglage, dans l'ordre du formulaire.

### Datacenter et nom {#nouvelle-vm-nom}

- Depuis **Tout**, {app} demande sur quel datacenter créer. Un datacenter injoignable, ou sur lequel vous n'avez pas le droit, est grisé avec sa raison.
- La pastille en haut de la fenêtre change de datacenter. Le nœud, le stockage et le réseau sont alors rechoisis, le reste est gardé.
- Le **Nom** proposé suit celui de la dernière VM créée ici (web-01, puis web-02).
- **Nombre** crée jusqu'à 10 VM d'un coup (réglage « VM d'un coup, au plus »). Les noms et les IP se suivent. Si vous changez un nom à la main, **Reprendre la suite** remet celui qui était proposé.

### Système {#nouvelle-vm-systeme}

- **Image prête** part d'un modèle cloud-init de l'onglet [Modèles](#modeles-cloud-init) : la VM est prête en une minute environ. C'est le choix d'office si le datacenter en a une.
- **Installer depuis une ISO** liste les ISO du nœud, la plus récente cochée. **Envoyer une ISO** en ajoute une.
- **Depuis un modèle** apparaît si vous avez vos propres modèles. Une ligne dit si le modèle est **prêt à l'emploi**, ou **à finir à la main** : sans cloud-init (cloudbase-init pour Windows), il est cloné tel quel, sans IP ni nom système.
- Un modèle incomplet est grisé avec ce qui lui manque : lecteur cloud-init, agent QEMU ou console série. Il se complète dans [ISO et images](#page-iso-et-images).

Avec une ISO, {app} devine le système d'après son nom, et un clic le change. Le matériel suit :

| Système | Disque | Carte réseau | Agent QEMU |
|---|---|---|---|
| Linux | SCSI | virtio | activé |
| Windows, pilotes VirtIO présents | SCSI | virtio | activé |
| Windows, sans les pilotes | SATA | e1000 | activé |
| BSD | SCSI | virtio | non activé |
| Solaris, Autre | SATA | e1000 | non activé |

- Pour Windows, les pilotes VirtIO sont montés d'office dans un 2e lecteur. S'ils manquent sur le nœud, **Télécharger les pilotes VirtIO** les fait télécharger avant la création, et ils restent pour les VM suivantes.

### Réseau {#nouvelle-vm-reseau}

- Le **VNet** donne le début de l'IP, et vous tapez le **dernier nombre**. Il est vérifié pendant la saisie : l'adresse ne doit être ni prise, ni dans le DHCP, ni celle de la passerelle. **Prendre .N** pose la première libre.
- Le dernier nombre va de 2 à 254 d'office ([réglable](parametres.md)). Le numéro de la VM en découle (172.21.3.2 donne 213002).
- Si un PBS garde déjà des sauvegardes d'une ancienne VM sous ce numéro, la fenêtre vous avertit sans bloquer.
- Un VNet est grisé si son réseau est inconnu, ou si le SDN n'est pas encore appliqué. **Ajouter un sous-réseau dans SDN** ou **Appliquer dans SDN** vous y mène.
- **IP automatique (DHCP)** laisse le VNet donner l'adresse. Le dernier nombre ne sert alors qu'au numéro de la VM.
- La liste propose aussi les **ponts** du nœud (vmbr0). Sans SDN, le premier pont est déjà choisi. Le **VLAN** est facultatif, et le numéro de la VM est le prochain libre.
- Sur un pont, l'adresse vient du **DHCP**. Décochez-le pour taper une adresse fixe (192.0.2.10/24) et sa passerelle. {app} refuse une adresse déjà prise.
- Sur un pont, l'adresse d'une VM installée depuis une ISO se règle dans son système. Plusieurs VM d'un coup sont en DHCP. Un script Helper-Scripts demande une adresse fixe, sans VLAN.
- Avec un modèle prêt, l'opération attend que l'agent QEMU donne l'IP, puis affiche **prête : IP**. Sans réponse dans le délai, la VM est peut-être encore en train de démarrer.

### Première configuration {#premiere-configuration}

Avec une image ou un modèle prêt, une ligne résume la première configuration, et **Modifier** l'ouvre.

- Vous y réglez l'utilisateur, les clés SSH, les DNS et la mise à jour des paquets. **Prête pour Docker** ajoute la clé Docker de {app}.
- Un texte collé qui n'est pas une clé SSH bloque la création.
- L'**agent QEMU** d'une image Linux s'installe au premier démarrage, si le réglage « Templates : stockage des snippets » est rempli ([Paramètres](parametres.md)). Le stockage doit accepter le contenu « snippets » dans Proxmox. Sinon, la fenêtre prévient et la VM est créée sans l'agent.

### Nœud et ressources {#nouvelle-vm-ressources}

- Le **Nœud** conseillé est celui qui a le plus de RAM libre. Si la VM ne tient nulle part, aucun n'est conseillé et la raison est écrite dessous.
- La RAM du nœud après création passe à l'orange, puis au rouge, aux seuils de la [Santé](sante.md) : 80 et 95 % d'office, ou ceux du datacenter.
- Si vous changez de nœud, l'image ou l'ISO choisie est gardée quand le nouveau nœud la voit.
- Le **CPU** proposé est le meilleur type commun à tous les nœuds, pour que la VM puisse migrer partout. Si un nœud est éteint ou illisible, c'est x86-64-v2-AES. **Avancé** permet d'en changer, mais **host** bloque la migration vers un nœud différent.
- **Pool** et **Tags** se changent ensuite depuis la fiche. Un tag accepte les minuscules, les chiffres et `- _ + .`.

Pour chaque disque, **Avancé** règle trois options :

- **cache write back** accélère les écritures, mais les dernières sont perdues si le nœud tombe. Son état d'office vient des Paramètres.
- **discard** libère réellement l'espace effacé. Il est coché d'office.
- **IO thread** donne au disque son propre fil d'exécution. Il est coché d'office, et grisé sur un disque SATA.

Le premier disque d'un modèle garde les options du modèle.

### Conteneur LXC {#nouveau-lxc}

- **Modèle** propose les modèles de conteneur du nœud et ceux du dépôt Proxmox, téléchargés au début de la création. **Accès root** prend un mot de passe et les clés de l'équipe.
- **Script Helper-Scripts** propose le catalogue LXC de community-scripts, relu chaque nuit. Vous choisissez un script, ajustez ses valeurs, puis cliquez **Lancer le script**.
- Le script s'exécute **en root sur le nœud**, par la clé SSH de maintenance. Il faut donc aussi la fonction **Maintenance des nœuds** sur le datacenter entier, et une clé déjà essayée sur ce nœud. Dans le menu des tâches, **Ouvrir la console** montre sa sortie en direct. Si le script ne crée pas le conteneur, la tâche finit en échec et donne sa dernière erreur.

### Pile Docker {#nouvelle-pile-docker}

- Choisissez un hôte Docker connecté ([Docker](docker.md)), puis donnez le `compose.yaml` : collé, lu à une URL, ou pris d'un modèle fourni. Le `.env` est facultatif, et son contenu est masqué.
- L'URL ne peut viser ni {app}, ni une adresse de bouclage ou de lien local. Une adresse du réseau privé doit figurer dans [Docker : adresses privées permises](parametres.md#operations-sur-les-vm-et-les-nuds).
- **Créer la pile** vérifie les fichiers, tire les images, puis lance la pile.

### Après la création {#apres-la-creation}

La création se suit dans le bandeau des tâches. Si la VM n'est dans aucune sauvegarde programmée, la [page de l'opération](taches-audit.md#page-dune-operation) propose **Ajouter à « … »**. Il faut pour cela la fonction **Maintenance des nœuds**.

## Haute disponibilité {#haute-disponibilite}

La haute disponibilité (HA) redémarre une VM sur un autre nœud quand le sien tombe. Dans la liste, un bouclier en donne l'état.

Il est vert quand la VM est démarrée, gris quand elle est arrêtée et rouge en cas d'erreur.

## Sélection multiple et actions groupées {#selection-multiple-et-actions-groupees}

Une même action peut porter sur plusieurs machines à la fois. Cochez des VM, un nœud ou toute la liste : la barre des actions groupées apparaît en bas de l'écran. Vous pouvez la placer en haut dans [Mon compte](compte.md). Le survol d'un bouton grisé en donne la raison.

![Sélection d'un nœud et migration groupée](images/inventaire-groupe.png)

### Les actions {#actions-groupees}

- **Copier** met une ligne par VM dans le presse-papiers : nom, numéro, IP, datacenter et nœud. Tous les rôles y ont accès.
- **Sauvegarder** utilise d'office le stockage habituel de chaque VM.
- **Snapshot** prend le même nom pour toutes les VM. **Avec la RAM** ne vaut que pour les VM en marche. Les modèles et les VM occupées sont laissés de côté.
- La flèche **▾** de **Snapshot** permet de supprimer le dernier snapshot de chaque VM, ou d'y revenir. Les VM cochées doivent être du même datacenter.
- **Migrer** montre le plan, avec la RAM de chaque nœud cible et la cible conseillée.

Le menu **⋯** contient le reste :

- **Mettre à jour les paquets** met à jour chaque VM. Les VM arrêtées sont laissées de côté, avec leur raison ([détail](fiche-vm.md#mettre-a-jour-les-paquets)).
- **Monter de version** passe des VM Debian à la version suivante, une à la fois, avec un snapshot obligatoire. Le premier échec arrête tout ([détail](fiche-vm.md#monter-de-version)).
- **Déménager** envoie les VM vers un autre datacenter ([détail](fiche-vm.md#demenager)). L'originale, gardée arrêtée, est estompée dans la liste.
- **Mettre sous HA** ajoute les VM à la haute disponibilité. **Sortir de la HA** les en retire, ou les y laisse en mode **ignored** ou **disabled**.
- **Protéger** empêche de supprimer une VM ou de restaurer par-dessus. **Retirer la protection** l'annule.
- **Supprimer** éteint d'abord les VM en marche. **Forcer l'arrêt tout de suite**, décoché d'office, saute l'arrêt propre.
- **Programmer une action** ouvre le [planificateur d'actions](outils.md#planificateur-dactions) avec les VM cochées.

### Ce qu'il faut savoir {#actions-groupees-regles}

- **Migrer**, **Déménager**, **Monter de version**, **Supprimer** et **Programmer une action** demandent des VM d'un seul datacenter.
- La fenêtre montre chaque datacenter visé, ses VM et son armement.
- Une action lance une seule opération par datacenter, avec une étape par VM et quelques VM à la fois. Une VM en échec ou refusée n'arrête pas les autres, sauf pour **Monter de version**.
- Dans le bandeau des tâches, le titre de l'opération ouvre sa page. Une VM en jaune attend la fin d'une autre tâche. Une VM en échec montre sa raison et son **Journal**.
- L'audit garde une trace pour chaque VM.

### Depuis le rapport Failles {#depuis-le-rapport-failles}

Depuis [Rapports › Failles](rapports.md#failles), la liste peut s'ouvrir limitée aux VM à jour qui attendent un correctif de leur distribution. Un bandeau le dit, et **Voir toutes les VM** retire cette limite.

### Depuis la page Santé {#depuis-la-page-sante}

Dans la [Santé](sante.md), **Sélectionner ces VM** ouvre l'inventaire limité à ces VM, déjà cochées. **Voir toutes les VM** retire cette limite.

![Sélection venue de la page Santé](images/inventaire-selection.png)

## Export {#export}

Pour travailler la liste dans un tableur, **CSV** exporte les lignes filtrées, dans l'ordre affiché ([exports](taches-audit.md#export-csv-des-tableaux)).

## Services {#services}

{app} lit ce qui tourne dans chaque VM : sites web, bases de données, conteneurs Docker. Vous pouvez y accéder directement depuis la liste.

- La colonne **Services** déplie les services lus dans la VM. Un site web s'ouvre, le bureau à distance donne un fichier `.rdp`, et SSH copie sa commande.
- Les services de toutes les VM sont dans les [Rapports](rapports.md#services). Leur vue **Liens** montre qui utilise quoi.

## Adresses lisibles {#adresses-lisibles}

Ces adresses se tapent à la main ou se partagent, par exemple dans un ticket, pour ouvrir directement la bonne page. Le datacenter s'écrit par son nom en minuscules sans accent, son identifiant ou son numéro.

- `/paris-dc1/vm/web1` ouvre la fiche d'une VM ou d'un LXC, par son nom ou son numéro. `?tab=…` choisit l'onglet.
- `/paris-dc1/vm/web1?shutdown` ouvre la fiche et demande la confirmation du geste. `?reboot`, `?start` et `?stop` font de même.
- `/paris-dc1/host/pve2` ouvre la fiche d'un nœud, et `/paris-dc1/vms` l'inventaire du datacenter.

Si deux VM portent le même nom, la page donne leurs numéros : utilisez-en un à la place du nom.

## Page ISO et images {#page-iso-et-images}

La page `/isos` montre les images ISO des stockages, par datacenter. Vous verrez ici comment en ajouter, les monter dans une VM, les déplacer, et comment préparer les modèles qui servent à créer des VM.

### Ajouter une ISO {#ajouter-une-iso}

- **Envoyer** prend un fichier de votre poste. L'envoi est refusé si le disque système du nœud, qui sert de transit, manque de place.
- **Télécharger** donne une adresse à Proxmox, qui télécharge lui-même. L'adresse est en https. Le http n'est accepté que sur le réseau interne.
- **Pilotes VirtIO** propose l'adresse des pilotes. Une fois le fichier présent, le menu **⋯** permet de **Remplacer par la dernière version**.
- **Télécharger sur un autre datacenter**, dans le menu **…** d'une ISO venue d'une adresse, rouvre la fenêtre déjà remplie. Il reste à choisir le datacenter.

### Utiliser et ranger les ISO {#gerer-les-iso}

- Chaque ISO dit quelles VM l'ont dans leur lecteur. Tant qu'il y en a une, l'ISO ne peut être ni renommée, ni supprimée.
- **Insérer** met l'ISO dans une VM. Le menu **…** l'éjecte d'une VM, ou de toutes avec **Éjecter partout**.
- **Tout éjecter** vide les lecteurs de toutes les VM, sans jamais toucher au lecteur cloud-init.
- Insérer et éjecter demandent la fonction **Configuration des VM**, et ne visent que les VM à votre portée.
- **Renommer** passe par la clé SSH de maintenance. Sur un stockage local, l'échec d'un nœud est signalé, avec **Réessayer**.

### Déplacer ou copier des ISO {#deplacer-des-iso}

Cochez des ISO, puis cliquez **Déplacer vers**. Choisissez **Déplacer** ou **Copier**, puis le stockage cible. Si vous prenez toutes les ISO, il faut retaper le nom du stockage.

- Chaque ISO est copiée par la clé SSH de maintenance, puis vérifiée (taille et somme sha256). **Déplacer** ne retire l'original qu'après cette vérification, et un échec garde toujours l'original.
- Une ISO présente dans le lecteur d'une VM est éjectée avant le retrait de l'original.
- Si le nom est déjà pris sur la cible, l'ISO est ignorée, jamais écrasée.
- Un nœud ne traite qu'un déplacement à la fois. Une marge de place reste libre sur la cible (Paramètres).
- Une ISO qui n'est que sur un autre nœud est retéléchargée depuis son adresse d'origine. **Déplacer** exige aussi sa somme de contrôle. Sinon l'ISO est refusée, avec la commande à lancer à la main.

### Modèles {#modeles-cloud-init}

L'onglet **Modèles** réunit les modèles cloud-init utilisés par **Nouvelle VM** et le Labo. Il a une ligne par image suivie (Paramètres › Cloud-init) et une colonne par datacenter.

- Chaque case donne le numéro du modèle et son état : **à jour**, **image du JJ/MM** quand une plus récente est publiée, **Créer** quand il n'existe pas encore, ou **n° pris** quand un autre modèle occupe ce numéro.
- Un clic sur **Créer** ou sur une case en retard crée ou rafraîchit le modèle. L'ancien est gardé 7 jours sous un autre numéro, puis supprimé.
- Les modèles se rafraîchissent seuls, d'office le dimanche à 04:00, sur les datacenters de **test** seulement. En production, il faut cliquer la case et armer.
- Un modèle qui a encore des **clones liés** n'est pas rafraîchi, car Proxmox refuse de le supprimer. Le Labo crée des clones liés par défaut.
- Un modèle qui porte le nom attendu (« tpl-debian-13 ») est rafraîchi, même s'il n'a pas été fait par {app}. Tout autre modèle posé sous ce numéro n'est jamais copié ni supprimé.
- Si le modèle a changé depuis l'affichage, l'opération est refusée avant le téléchargement.

### Préparer un modèle prêt à l'emploi {#preparer-un-modele}

Cet assistant transforme une source en modèle cloud-init, proposé en tête de **Nouvelle VM**. Il s'ouvre depuis l'onglet **Modèles**, ou depuis le menu **⋯** d'une VM. La source peut être :

- **une image cloud officielle**, téléchargée par le nœud ;
- **une VM existante**, Linux ou Windows. Elle est copiée, et l'originale continue de tourner. Si vous décochez **Travailler sur une copie**, la VM est arrêtée puis convertie **sans retour**, et il faut retaper son nom ;
- **une ISO Windows Server**, installée sans surveillance. Vous donnez l'édition et le mot de passe administrateur. La clé produit est facultative : sans elle, {app} utilise la clé KMS publique. L'ISO doit déjà être dans ISO et images.

Choisissez ensuite le nœud, le stockage et le nom, puis cliquez **Préparer le modèle**.

- Un contrôle dit ce qui bloque, avec un bouton pour le régler : autoriser les snippets sur un stockage, en choisir un autre, ou **Continuer sans l'agent**.
- Si une étape échoue, **Réessayer** reprend à cette étape.
- Pour une copie, **Défaire : supprimer la copie** l'efface, après avoir retapé son nom.

### Autres modèles {#autres-modeles}

**Autres modèles** liste les modèles du datacenter qui ne viennent pas des images suivies, avec ce qui s'en sert. Un modèle est **prêt** s'il a un lecteur cloud-init, l'agent QEMU et, pour Linux, une console série. **Compléter** ajoute ce qui manque.
