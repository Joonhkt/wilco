# Ceph

La page **Ceph** montre la santé du stockage d'un datacenter et permet d'y faire les gestes courants, sans passer par un shell. Ouvrez-la quand une alerte Ceph apparaît, avant de changer un disque, ou pour créer un pool. Les gestes demandent l'armement et sont tous tracés.

![Ceph](images/page-ceph.png)

## En résumé {#en-resume}

- **[Statut et alertes](#statut-et-alertes)** : savoir si Ceph va bien et comprendre [chaque message](#messages-frequents).
- **[OSD](#osd)** : redémarrer, sortir, recréer ou retirer un OSD, et [ajouter des disques](#ajouter-des-disques).
- **[Pools et CephFS](#pools-gestes)** : corriger les PG, poser un quota, [créer un pool](#nouveau-pool) et choisir sa [règle CRUSH](#regles-crush).
- **[Place](#faire-de-la-place)** : trouver ce qui remplit Ceph et le nettoyer.
- **[Sites](#sites)** : répartir les copies pour survivre à la perte d'un site.
- **[Maintenance](#maintenance-ceph)** : mettre Ceph en pause pendant une intervention, ou [redémarrer Ceph sur un nœud](#redemarrer-ceph).

## Ouvrir la page {#ouvrir-la-page}

Chaque datacenter a sa propre page Ceph, dans un onglet de sa fiche.

1. Ouvrez **Datacenters**, cliquez le datacenter, puis l'onglet **Ceph**.

- Vous pouvez aussi l'ouvrir depuis la tuile **Santé de Ceph** des **Rapports**, le widget **Ceph** du [Dashboard](dashboard.md), la [Santé](sante.md#ceph) ou le [socle Ceph](datacenters.md#socle-ceph).
- Avec **Ctrl+K**, tapez le nom du datacenter puis « Ceph ».

## Datacenters concernés {#datacenters-concernes}

La page n'existe que pour les datacenters où **Proxmox gère Ceph** (`pveceph`). Un Ceph externe n'apparaît pas. Pour installer Ceph, voyez [Configurer Ceph](outils.md#configurer-ceph).

Ceph est lu sur le premier nœud en ligne qui l'a. Si une partie ne se lit pas, la page affiche « Lecture partielle ».

## Lire la page {#lire}

La page se lit de haut en bas : l'état général, les alertes, les performances, puis le détail dans les onglets.

1. Regardez le haut de page : la **pastille** du statut, la version (jaune si les nœuds diffèrent), l'**anneau** de capacité brute, puis **OSD up et in**, **moniteurs dans le quorum** et **PG sains**.

   ![Statut et chiffres clés](images/ceph-1.png)

2. Lisez **Alertes** : une carte par vérification de `ceph health detail`. **Que faire ?** mène aux [messages fréquents](#messages-frequents).

   ![Alertes](images/ceph-2.png)

3. Sous **Performances**, suivez le débit, les IOPS et le temps d'accès moyen des OSD. Un clic sur une courbe ouvre le détail.

4. Parcourez les onglets : **OSD**, **Pools**, **Règles CRUSH**, **Vérifications** (seulement quand Ceph signale quelque chose), **Moniteurs et managers**, **Placement groups**, **Capacité**, **Flags**, **Journal**.

   ![Les onglets](images/ceph-3.png)

## Bon à savoir {#bon-a-savoir}

- À l'ouverture, la page montre aussitôt la dernière lecture, puis la relit en fond. **Relire Ceph** relit tout.
- Après une action sur un OSD, la page se relit seule jusqu'à ce que Ceph soit sain, pendant 15 minutes au plus.
- Une seule opération Ceph est possible à la fois par datacenter. Une autre est refusée, avec le nom de celle en cours.
- Les gestes demandent le droit « Maintenance des nœuds ».

## Statut et alertes {#statut-et-alertes}

Vous apprendrez ici ce que veut dire chaque couleur, et ce que vous pouvez faire directement depuis une alerte.

| Statut | Sens |
|---|---|
| **Sain** (vert) | Tout va bien. |
| **À surveiller** (orange) | Simple avertissement de Ceph (`HEALTH_WARN`). |
| **Dégradé** (rouge) | Des groupes de données ne sont pas sains, ou un OSD ou un moniteur est hors service. |
| **En erreur** (rouge) | Ceph est en erreur (`HEALTH_ERR`). |

- L'anneau de capacité brute passe à l'orange à 75 % et au rouge à 85 %, les seuils de la [Santé](sante.md#ceph). Un repère marque 80 %.
- Chaque alerte donne son code au survol et le message anglais de Ceph sous **détail**.
- Un OSD lent est nommé avec son nœud et sa latence. Vérifiez son disque (SMART), et sortez l'OSD si la lenteur reste.
- Une alerte **en sourdine** (`ceph health mute`) est grisée et n'est comptée nulle part. Si une règle de la [Santé](sante.md#ignorer-une-alerte) ignore une alerte, **Voir la règle** l'ouvre.

### Versions de Ceph mêlées {#versions-melees}

Quand un nœud a une version plus ancienne que les autres, un bandeau le nomme et propose **Aligner** (Admin Ceph).

- {app} installe les paquets Ceph du nœud par la clé SSH, puis redémarre ses démons [un par un](#redemarrer-ceph).
- L'opération est refusée avant tout paquet si Ceph n'est pas sain, si un moniteur est hors quorum ou si Ceph ne peut pas dire que ses démons peuvent s'arrêter.
- Le `noout` posé par **Aligner** est retiré à la fin. Celui posé par quelqu'un d'autre reste.
- L'alignement se programme aussi dans Outils › Planificateur d'actions, cible Cluster. Les nœuds en retard sont alors traités l'un après l'autre.

## Agir sur un OSD {#osd}

Un OSD est le service qui gère un disque de Ceph. *up* veut dire qu'il tourne, *in* qu'il porte des données. Cette section couvre les gestes sur un OSD, son dépannage, l'ajout de disques et le chiffrement du réseau.

1. Ouvrez l'onglet **OSD**.

   ![La liste des OSD](images/ceph-4.png)

2. Cliquez l'icône de la ligne : **Redémarrer**, **Arrêter** (ou **Démarrer** si l'OSD est arrêté), **Sortir** (ou **Remettre** s'il est sorti), **Recréer**, **Retirer**.

3. Dans la fenêtre, lisez l'état de Ceph : **Prêt**, ou **Pas prêt** avec toutes les raisons (bouton grisé).

   ![Recréer un OSD](images/ceph-6.png)

4. Armez le datacenter, puis lancez. Pour **Retirer**, retapez le nom de l'OSD.

Un OSD *down* mais encore *in* veut dire une copie en moins. Ceph le sort seul au bout de 10 minutes, sauf si `noout` est posé. Une latence bien plus haute que les autres (50 ms et plus, en rouge) trahit souvent un disque qui fatigue.

### Ce que fait chaque geste {#gestes-osd}

- **Redémarrer** et **Démarrer** lèvent le blocage de systemd et attendent le retour de l'OSD. Redémarrer pose `noout` pendant ce temps. Il est refusé si Ceph juge l'arrêt risqué, sauf pour un OSD déjà hors service.
- **Arrêter** ne met pas le rééquilibrage en pause : après quelques minutes, Ceph sort l'OSD et recopie ses données. Pour une courte intervention, préférez la maintenance du nœud.
- **Sortir** laisse l'OSD en marche, mais Ceph recopie ses données sur les autres. **Remettre** le rend au cluster.
- **Recréer** vide l'OSD, le supprime et le recrée sur le même disque, qui est **effacé**.
- **Retirer** vide l'OSD puis le supprime. Son disque est **effacé** et rien n'est recréé.

### Quand un geste est refusé {#refus-osd}

- **Sortir** est refusé si un pool garderait moins de copies ou d'OSD en marche que son `min_size`, si les autres OSD dépasseraient `nearfull`, ou si les pools ne se lisent pas. Les OSD déjà hors service comptent.
- **Recréer** et **Retirer** sont refusés si Ceph n'est pas sain, si `nobackfill`, `norecover` ou `norebalance` est posé, ou si les autres OSD dépasseraient `nearfull` (85 %). Un OSD seul hors service peut quand même être traité.
- **Recréer** est aussi refusé si le disque porte plusieurs OSD, ou une DB ou un WAL à part.
- Proxmox réserve la suppression et la création d'un OSD à root@pam. {app} passe donc par la [clé SSH](integrations.md) du nœud. Sans elle, vous lancez vous-même deux commandes à copier, et {app} constate le résultat.

### OSD arrêté ou moniteur hors quorum {#osd-arrete}

{app} lit la cause sur le nœud et l'affiche en clair : quorum pas encore là, trop de redémarrages, disque absent ou clé refusée, par exemple.

- **Débloquer et relancer** (OSD) ou **Relancer le moniteur** attend le quorum, lève le blocage de systemd et relance le démon. L'opération suit ensuite la reconstruction jusqu'à `HEALTH_OK`.
- Le script de la [clé SSH](integrations.md#cle-ssh-de-maintenance) du nœud doit être à jour. Sinon, la réponse est « clé SSH pas prête ».

### Configuration de Ceph pas cohérente {#config-incoherente}

Avant de configurer Ceph, d'ajouter des disques ou de redémarrer, recréer, retirer ou débloquer un OSD, {app} compare la monmap, `ceph.conf`, les dossiers `/var/lib/ceph` et les services de chaque nœud.

S'il trouve un écart, le geste attend et chaque écart propose sa réparation. Un `ceph.conf` réécrit garde l'ancien dans `/var/lib/ceph/wilco-ceph.conf.<date>`. **Partir quand même, sous ma responsabilité** lance le geste malgré l'écart, et l'audit le note.

### Ajouter des disques {#ajouter-des-disques}

1. Dans l'onglet **OSD**, cliquez **Ajouter des disques**.

   ![Ajouter des disques](images/ceph-8.png)

2. Cochez les disques libres de chaque nœud (ils seront **effacés**), vérifiez la classe (détectée d'office) et le chiffrement.

3. Armez, puis lancez. Chaque disque reçoit un OSD, un à la fois, et tout s'arrête au premier échec.

- Le bouton est grisé, avec la raison, sans disque libre, si Ceph n'est pas sain ou s'il est en maintenance.
- **Disque DB** et **Disque WAL** sont facultatifs. Ils placent la base et le journal des OSD sur un disque rapide, qui a le même nom sur chaque nœud (`/dev/nvme0n1`). Ce ne peut pas être un disque coché.
- Un **OSD orphelin** est un disque marqué `osd.N` que le cluster ne connaît plus. Dans l'onglet Stockages du nœud, **Effacer** le rend réutilisable, après avoir tapé le nom du disque. C'est refusé si l'OSD est encore dans le cluster.

### Chiffrer les disques {#chiffrement-disques}

- Le chiffrement d'un nouvel OSD est **Matériel (SED)**, **Ceph (dm-crypt)** ou **Aucun**.
- **Matériel (SED)** demande que chaque disque coché ait son SED activé. Il n'est jamais choisi d'office, et vous devez confirmer que chaque disque se verrouille à la coupure.
- La colonne **Chiffrement** de la liste des OSD dit *SED activé*, *SED possible (Opal)*, *dm-crypt (Ceph)*, *aucun* ou *inconnu*.

### Réseau chiffré {#reseau-chiffre}

L'en-tête dit si le réseau Ceph est chiffré, en partie chiffré, non chiffré, ou si le chiffrement est préféré sans être imposé. Un clic ouvre **Chiffrer le réseau Ceph**.

- Proxmox ne sait pas écrire ce réglage. La fenêtre donne donc les commandes à lancer en root sur un nœud (`ceph config set global … "secure crc"`).
- {app} ne redémarre aucun démon : chacun prend le réglage à son prochain redémarrage. La fenêtre donne ensuite les commandes qui imposent « secure » seul.
- Le chiffrement coûte un peu de CPU.

## Redémarrer Ceph sur un nœud {#redemarrer-ceph}

Ce geste redémarre les démons Ceph d'un nœud un par un, sans redémarrer le nœud ni toucher aux VM. Il se trouve dans Outils › Ceph et demande la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance).

1. Choisissez le nœud. Pour chaque famille de démons, la fenêtre dit si Ceph accepte l'arrêt, le refuse, ou si l'arrêt sûr n'a pas pu être vérifié.
2. Lisez l'ordre : moniteur, manager, OSD par numéro, puis MDS. C'est l'ordre d'une mise à jour de Ceph.
3. Armez, puis cliquez **Redémarrer Ceph**. `noout` est posé pendant l'opération.

- Avant chaque démon, {app} demande à Ceph s'il peut s'arrêter. Un « non » est redemandé jusqu'au délai `ceph.osd.retour`, puis l'opération s'arrête. Une réponse illisible vaut « non ». Ceph n'a pas cette question pour le manager.
- Chaque démon doit être revenu, avec des PG sains, avant le suivant. Une étape en échec arrête la suite.
- Un MDS actif passe d'abord la main à un secours. Sans secours, il n'est pas redémarré, car CephFS s'arrêterait.
- C'est refusé si Ceph n'est pas sain, si un moniteur est hors quorum, si le nœud n'a aucun démon, sans clé, ou pendant une maintenance ou une autre opération Ceph.
- C'est refusé aussi tant que `noup` ou `nodown` est posé, car un démon redémarré ne reviendrait pas. La règle vaut pour **Aligner** et la maintenance d'un nœud qui redémarre. Pour l'ajout d'OSD, ce sont `noup` et `noin`.
- Le `noout` posé par l'opération est retiré à la fin, même après un échec, ou au démarrage si {app} a redémarré entre-temps. Si Ceph ne se lit pas ou si la production n'est pas armée, il reste, et la Santé propose **Retirer noout**.

## Faire de la place {#faire-de-la-place}

Utilisez cette fenêtre quand des OSD, un pool ou le disque d'un moniteur sont trop pleins. Elle montre d'abord ce qui prend la place, puis propose des gestes. Ouvrez-la avec **Nettoyer** sur une alerte de place de la [Santé](sante.md), la tuile d'Outils › Ceph ou **Ceph ▾** sur la fiche d'un nœud.

1. Lisez le **Diagnostic**, qui ne modifie rien. **Qui prend la place** détaille chaque pool au clic : images, corbeille RBD, quota et vieux snapshots. Pour les moniteurs, vous voyez leur disque et la taille de leur base.
2. Cliquez **Voir les gestes** et cochez ceux que vous voulez. Rien n'est coché d'office, et chaque ligne dit son risque.
3. Armez le datacenter, puis cliquez **Nettoyer**. À la fin, Ceph est relu et la fenêtre dit ce qui reste.

- **Vider la corbeille RBD** d'un pool est **définitif**. Les images encore protégées par leur délai restent.
- **Rééquilibrer** active le balancer de Ceph (mode `upmap`), avec des E/S pendant le déplacement. Il faut un Ceph sain et des clients `luminous` ou plus récents.
- **Compacter la base du moniteur** et **Nettoyer les vieux journaux** (journal système et cache apt) agissent sur le nœud du moniteur.
- Les **vieux snapshots** sont seulement listés. Supprimez-les depuis la fiche de chaque VM.
- Un geste qui n'est plus utile au moment de lancer est refusé.
- {app} ne remonte jamais le seuil `nearfull` : cela repousserait l'alerte, pas la panne.

## Répartir sur plusieurs sites {#sites}

Répartissez les copies entre vos sites pour que la perte de l'un d'eux n'emporte pas toutes les copies d'une donnée. Les sites et les zones servent aussi à la maintenance [zone par zone](outils.md#zone-par-zone).

1. Dans l'onglet **OSD**, cliquez **Sites** (grisé si Ceph n'est pas sain).

   ![Les sites](images/ceph-7.png)

2. Donnez le site de chaque nœud (lettres, chiffres, `-`, `_`, `.` ; 64 au plus). Ses disques le suivent. Une **zone** (salle, baie) est facultative.

3. Choisissez le nombre de copies selon le nombre de sites, cliquez **Schéma** pour voir la construction, puis lancez.

### Choisir le nombre de copies {#copies-par-site}

| Choix | Si un site est perdu | Coût |
|---|---|---|
| Deux sites, **3 copies : 2 + 1** | Si c'est le site qui a 2 copies, les écritures s'arrêtent. Rien n'est perdu. | Même espace. |
| Deux sites, **4 copies : 2 par site** | Tout continue. | 33 % d'espace en plus, et 2 nœuds par site au moins. |
| Trois sites ou plus, une copie par site (3 au plus) | Les écritures continuent. | Selon le nombre de copies. |

Si tous les nœuds ont une zone, les 2 copies d'un même site vont dans 2 zones.

### Ce que fait l'opération {#operation-sites}

- {app} range les nœuds dans leur site, crée la règle (`wilco_sites_1`, `wilco_sites_2` ou `wilco_sites_2z`) et l'applique à chaque pool répliqué. La recopie peut durer des heures.
- Un pool limité à une classe de disques garde sa classe (règle `…_ssd`).
- Le minimum de copies pour écrire n'est jamais monté au nombre de copies. Avec 2 copies sur 3 sites ou plus, il reste à 1 : la perte d'un site ne fige pas les écritures.
- Si vous revenez à un seul site ou à aucun, les pools reprennent d'abord une règle par nœud, puis les nœuds bougent.
- C'est refusé si Ceph n'est pas sain, si `norebalance`, `nobackfill` ou `norecover` est posé, ou sans clé SSH.
- Ensuite, l'onglet OSD est groupé par site et par zone. Chaque pool porte la pastille **N sites** ou **un seul site possible**.

### Une carte ou une règle faite à la main {#sites-a-la-main}

- {app} lit aussi votre carte CRUSH. Le site est le niveau `datacenter`, sinon le premier niveau sous la racine. La zone est le niveau `room`, sinon le niveau suivant.
- Votre règle répartit bien si elle ne peut pas mettre deux copies dans un même site. Sinon, la [Santé](sante.md#ceph) le signale et **Régler** répartit les pools concernés.
- **Régler** traite un pool à la fois par défaut. Le suivant part quand Ceph est de nouveau propre, ou s'il n'a rien déplacé après `ceph.sites.prise-regle`. Tout s'arrête sur `HEALTH_ERR` ou des PG inactifs.

## Pools : autoscaler, quota, vérification {#pools-gestes}

L'onglet **Pools** sert à garder un nombre de PG adapté, à limiter la taille d'un pool et à en vérifier les données.

1. Ouvrez l'onglet **Pools**.

   ![Les pools](images/ceph-9.png)

2. Corrigez les PG d'un pool en orange (« 32 → 64 », [règle](rapports.md#ceph-et-placement-groups)) avec **Appliquer**. Une forte hausse se fait par paliers, indiqués dessous.

3. Réglez l'**Autoscaler** du pool (**Activé**, **Avertir seulement**, **Désactivé**), son **Quota**, ou cliquez **Vérifier**.

- **Quota** prend une taille en Go, et 0 le retire. Il compte les données avant réplication. Il passe à l'orange à 80 % par défaut, puis au rouge à 100 % : Ceph refuse alors les écritures. Il demande la clé SSH.
- **Vérifier** relit toutes les copies du pool (deep scrub).

## Créer un pool ou un CephFS {#nouveau-pool}

Un pool reçoit des disques de VM ou des objets, un CephFS reçoit des fichiers. Cette section va de la création à la suppression.

1. Dans l'onglet **Pools**, cliquez **Nouveau pool** (ou **Nouveau CephFS**).

2. Remplissez la fenêtre : nom, usage (**RBD**, **CephFS**, **RGW**), copies (3 d'office, au plus le nombre de nœuds avec des OSD) et **Ajouter aux stockages de Proxmox** (RBD). Un choix impossible est refusé dès la frappe.

   ![Nouveau pool Ceph](images/ceph-11.png)

3. Armez, puis lancez.

### Réglages avancés d'un pool {#reglages-pool}

- Vous pouvez changer le minimum de copies pour écrire (2), l'autoscaler, la règle CRUSH, les PG au départ (128) et la taille cible.
- Le minimum ne peut pas dépasser le nombre de copies. La règle CRUSH doit pouvoir placer toutes les copies : elle compte une copie par nœud, salle ou site qui a des OSD en service.

### Nouveau CephFS {#nouveau-cephfs}

- Le nom est `cephfs` d'office. {app} crée les pools `nom_data` et `nom_metadata` et, si vous le demandez, le stockage.
- Il faut un serveur de métadonnées (MDS) libre. S'il n'y en a pas, {app} en crée un par nœud coché, deux d'office.
- Si le CephFS échoue, les serveurs créés restent, sans danger. Relancez : la création reprend au CephFS.

### Modifier ou détruire {#modifier-pool}

- **Modifier le pool** (crayon) change les copies, le minimum pour écrire, le ratio cible, l'autoscaler et la règle. Le nom ne change pas. La fenêtre alerte si les copies baissent et dit le volume qui se déplace.
- Le minimum pour écrire ne peut pas être monté au nombre de copies dès 2 copies : la moindre panne figerait les écritures.
- Une nouvelle règle est refusée tant que Ceph n'est pas sain, si elle n'est pas du type du pool ou si elle ne peut pas placer toutes les copies.
- **Détruire** (corbeille) demande le nom. C'est refusé pour un pool interne, un pool d'un CephFS, un pool qui porte des disques de VM et un CephFS encore déclaré comme stockage. C'est aussi refusé si un autre datacenter s'en sert, ou si ses stockages sont illisibles.
- Pour un pool vide, vous pouvez **Supprimer aussi le stockage associé**. Proxmox exige que la destruction soit autorisée : {app} l'autorise par la clé SSH le temps du geste. Si un redémarrage coupe le geste, la [Santé](sante.md) dit que la destruction est restée permise et propose **Interdire à nouveau**.

## Règles CRUSH {#regles-crush}

Une règle CRUSH dit où Ceph range les copies d'un pool : une copie par nœud, par salle ou par site, sous une racine, sur tous les disques ou une seule classe (ssd, hdd). Vous verrez ici comment en créer une et la donner à un pool.

1. Ouvrez l'onglet **Règles CRUSH**. Chaque ligne dit une règle en clair et les pools qui s'en servent. Une règle à plusieurs étapes se lit dans Ceph. La liste s'exporte en CSV.

   ![L'onglet Règles CRUSH](images/ceph-12.png)

2. Cliquez **Créer une règle** : donnez le nom, la racine, le niveau (une copie par) et les disques. Armez, puis lancez.

   ![Nouvelle règle CRUSH](images/ceph-13.png)

3. Choisissez ensuite la règle dans **Nouveau pool** ou **Modifier le pool**. Seules celles du type du pool sont proposées. Changer la règle d'un pool déplace ses données.

- **Modifier** (crayon) vaut pour une règle répliquée simple, sauf celle par défaut de Ceph (`replicated_rule`) et celles des sites. {app} crée la nouvelle règle, y passe les pools un par un, puis retire l'ancienne.
- Modifier demande un Ceph sain si des pools bougent. C'est refusé si la règle ne peut pas placer toutes les copies d'un pool.
- Une étape en échec arrête tout sans toucher au reste. **C'est réglé, réessayer** reprend là. Si la modification a été interrompue, refaites **Modifier** avec les mêmes choix.
- **Supprimer** (corbeille) est refusé pour la règle par défaut et tant qu'un pool s'en sert.
- Une règle d'erasure coding se crée dans Ceph, pas ici.
- Ces gestes passent par la clé SSH de maintenance, car Ceph les réserve à root.

## Maintenance Ceph et flags {#maintenance-ceph}

Avant une intervention à la main, comme arrêter un nœud ou changer un disque, mettez Ceph en maintenance pour qu'il ne déplace pas les données. Cette section explique aussi les flags que Ceph pose alors.

1. En tête de la page, cliquez **Maintenance Ceph**.

   ![Mettre Ceph en maintenance](images/ceph-5.png)

2. Armez le datacenter, puis confirmez : `noout` (un disque arrêté reste dans le cluster) et `norebalance` (pas de rééquilibrage) sont posés.

3. Une fois l'intervention finie, cliquez **Terminer la maintenance** dans le bandeau **Ceph en maintenance** : les flags posés sont retirés.

- Si `noout` était déjà posé avant la maintenance, {app} vous demande de le garder ou de le retirer. Sans réponse en 60 s (`ceph.pause.noout-question.attente`), il est **gardé** et l'audit le note. Fermer la fenêtre n'envoie rien.
- La maintenance est refusée pendant une autre opération Ceph.
- La [maintenance d'un nœud](outils.md#maintenance-dun-noeud) et l'[arrêt complet du cluster](datacenters.md#operations-du-cluster) posent et retirent leurs flags seuls.

### Flags {#flags}

L'onglet **Flags** dit « Aucun flag posé » quand tout est normal. **Retirer** enlève un flag, **Poser le flag** en ajoute un, un à la fois. Chaque geste demande l'armement.

![L'onglet Flags](images/ceph-10.png)

- `noout` se pose en maintenance et se retire juste après.
- `norebalance`, `norecover` et `nobackfill` suspendent la remise en ordre des données.
- `noscrub` et `nodeep-scrub` suspendent les vérifications.
- `pause` fige toutes les E/S.

## Effacer les événements passés {#effacer-evenements}

Après une intervention, Ceph garde des alertes qui ne disent plus rien. Ce geste les range, sans rien supprimer et sans toucher aux alertes en cours.

1. Dans **Alertes**, cliquez **Effacer les événements passés** : la fenêtre liste les alertes ; **Voir les commandes** montre les commandes exactes.

2. Armez, puis lancez.

- Les plantages passés (`RECENT_CRASH`) sont archivés, seulement ceux affichés.
- Un disque lent, un réseau lent ou des lectures à refaire (`BLUESTORE_SLOW_OP_ALERT`, `OSD_SLOW_PING_TIME_BACK/FRONT`, `BLUESTORE_SPURIOUS_READ_ERRORS`) sont mis en sourdine 24 h, durée réglable. L'alerte revient si le problème recommence.
- Ne sont jamais effacés : une lenteur en cours (`SLOW_OPS`), un OSD down ou out, des PG dégradés, inactifs ou incomplets, un disque plein et `HEALTH_ERR`.

## Placement groups {#placement-groups}

Ceph découpe chaque pool en placement groups (PG). Cet onglet montre leur état, l'avancement d'une reconstruction et les E/S des clients. Le tableau vous dit quels états sont urgents.

| État | Signification |
|---|---|
| `active+clean` (et `+scrubbing`, `+snaptrim`) | Normal. |
| `degraded`, `undersized` | Moins de copies que prévu. |
| `recovering`, `recovery_wait` | Reconstruction, ou en attente. |
| `remapped`, `backfilling`, `backfill_wait` | Données déplacées. |
| `peering` | Normal s'il ne dure pas. |
| `inactive`, `incomplete`, `stale`, `down` | Inaccessibles : E/S des VM bloquées. Urgent. |

Sous le tableau, la page liste les PG que Ceph nomme dans ses alertes :

- Un PG **endommagé** (`PG_DAMAGED`) propose **Réparer** (`ceph pg repair <id>`).
- Un PG **pas vérifié à temps** (`PG_NOT_DEEP_SCRUBBED`) propose **Vérifier**. C'est refusé si `noscrub` ou `nodeep-scrub` est posé.
- Les deux demandent l'armement et une clé SSH à jour sur un nœud en ligne.

## Capacité brute {#capacite-brute}

La capacité brute compte toutes les copies : avec 3 copies, un octet de données en prend trois. Voici les seuils de Ceph et leur effet. Ils valent **par OSD** :

| Seuil | Par défaut | Effet |
|---|---|---|
| `nearfull` | 85 % | Avertissement (`OSD_NEARFULL`). |
| `backfillfull` | 90 % | Plus de reconstruction vers cet OSD. |
| `full` | 95 % | Écritures bloquées. |

- L'OSD le plus rempli atteint ces seuils avant la moyenne. `ceph osd dump | grep ratio` les affiche.
- **Disponible max** est la place encore libre pour vos données, avant réplication (`MAX AVAIL` de `ceph df`).

## Moniteurs et managers {#moniteurs-managers}

Ces services ne portent pas de données, mais Ceph en dépend. Une **majorité** de moniteurs dans le quorum est indispensable, par exemple 2 sur 3. Sans manager, il n'y a plus de métriques ni d'autoscaler.

## Santé {#sante}

Vous n'avez pas besoin de surveiller cette page en continu. La [Santé](sante.md#ceph) reprend ses alertes, les OSD hors service, la capacité et les flags, et chaque point mène ici.

## Équivalent CLI {#equivalent-cli}

Ces commandes, à lancer sur un nœud, donnent les mêmes informations que la page. Elles servent à vérifier ou à apprendre. Vous les retrouvez en bas de la page et sous **Équivalent CLI**.

| Commande | Ce qu'elle montre |
|---|---|
| `ceph -s` | Statut complet. |
| `ceph health detail` | Vérifications actives. |
| `ceph df detail` | Capacité brute et par pool. |
| `ceph osd df tree` | OSD par nœud. |
| `ceph osd perf` | Latences des OSD. |
| `ceph osd pool ls detail` | Pools : `size`, `pg_num`, règle CRUSH. |
| `ceph osd pool autoscale-status` | Cibles de l'autoscaler. |
| `ceph osd crush rule dump` | Règles CRUSH : bucket de départ et classe de périphérique. |
| `ceph quorum_status -f json-pretty` | Moniteurs et quorum. |
| `ceph mgr stat` | Manager actif et managers en attente. |
| `ceph pg stat` | Répartition des PG par état. |
| `ceph osd dump \| grep flags` | Flags posés. |
| `ceph osd ok-to-stop <n°>` | Ceph dit si ces OSD peuvent s'arrêter sans rendre de données inaccessibles. |
| `ceph mon ok-to-stop <nom>` | Ceph dit si ce moniteur peut s'arrêter sans perdre le quorum. |
| `ceph mds fail <nom>` | Le MDS actif passe la main à un MDS de secours. |
| `pvesh get /nodes/<nœud>/ceph/status` | La même lecture par l'API Proxmox, comme le fait cette page. |

## Messages fréquents {#messages-frequents}

Cherchez ici le code affiché au survol d'une alerte. Chaque message est expliqué, avec ce que propose {app} et les commandes à lancer sur le nœud si vous préférez agir à la main.

### OSD_DOWN

**Des OSD sont arrêtés.** `OSD_HOST_DOWN` concerne tout un nœud. {app} donne la cause et propose **Débloquer et relancer** ([détail](#osd-arrete)).

- À la main, regardez `systemctl status ceph-osd@<id>`, `journalctl -u ceph-osd@<id> -n 100` et `smartctl -a /dev/<disque>`, puis lancez `systemctl start ceph-osd@<id>`.
- Si le disque est mort, lancez `ceph osd out <id>`, laissez Ceph reconstruire, puis remplacez le disque.

### OSD_NEARFULL, OSD_BACKFILLFULL, OSD_FULL

**Des OSD dépassent 85, 90 ou 95 %.** À `full`, les écritures sont bloquées. [Faites de la place](#faire-de-la-place) : supprimez des snapshots et des disques inutiles, videz la corbeille (`rbd trash ls <pool>`). Vous pouvez aussi ajouter des OSD, rééquilibrer (`ceph balancer status`) ou revoir les PG ([rapport Ceph](rapports.md#ceph-et-placement-groups)).

### PG_DEGRADED

**Des copies manquent** et Ceph les reconstruit seul. Si rien n'avance, vérifiez les flags `norecover` et `nobackfill`, et les OSD arrêtés.

### PG_AVAILABILITY

**Des PG sont inactifs** : les VM n'ont plus d'E/S. C'est urgent. Relancez les OSD, puis regardez `ceph pg <pgid> query`.

### PG_DAMAGED, OSD_SCRUB_ERRORS

**Des copies ne sont pas identiques.** Regardez `rados list-inconsistent-obj <pgid> --format=json-pretty` et vérifiez le disque. Cliquez ensuite **Réparer** dans l'onglet Placement groups (`ceph pg repair <pgid>`).

### POOL_TOO_FEW_PGS, POOL_TOO_MANY_PGS

**Le nombre de PG d'un pool (`pg_num`) est loin de la cible.** Consultez le [rapport Ceph](rapports.md#ceph-et-placement-groups), ou activez l'**Autoscaler** du pool dans l'onglet Pools (`ceph osd pool set <pool> pg_autoscale_mode on`).

### Écarts de configuration {#ecarts-de-configuration}

- **`monitor address '…' already in use`** : retirez de `ceph.conf` la section et l'adresse en trop.
- **`ceph manager directory … already exists`** : l'étape est faite si le manager tourne. Sinon, relancez-le.
- **Moniteur dans la monmap mais arrêté** : cliquez **Retirer de la monmap puis recréer**. Le quorum est vérifié avant.

### OSDMAP_FLAGS

**Des flags sont posés.** C'est normal en maintenance. Retirez-les ensuite avec le bouton de l'alerte, ou `ceph osd unset <flag>`.

### MON_DOWN

**Un moniteur est hors quorum.** {app} donne la cause et propose **Relancer le moniteur** ([détail](#osd-arrete)). À la main, regardez `systemctl status ceph-mon@<nom>`, le réseau et la place dans `/var/lib/ceph/mon`.

### MON_CLOCK_SKEW

**Les horloges sont décalées** de plus de 0,05 s. Regardez `chronyc tracking` et `chronyc sources`.

### MON_DISK_LOW

**Le disque d'un moniteur est presque plein** : moins de 30 % libre, critique sous 5 %. Il faut libérer la partition système.

- Dans la [Santé](sante.md), **Libérer le disque du moniteur** réduit le journal, vide le cache apt, retire les paquets inutiles et compacte la base du moniteur. Seuls les nœuds cités sont traités, et rien d'autre n'est effacé.
- Ceph est ensuite relu pendant 60 s par défaut. « Encore sous le seuil » s'affiche si le moniteur reste bas après ce délai.

### MGR_DOWN

**Aucun manager n'est actif.** Lancez `systemctl start ceph-mgr@<nom>`, ou créez-en un dans Proxmox (*Ceph › Monitor*).

### SLOW_OPS

**Des requêtes prennent plus de 30 s**, à cause d'un disque ou du réseau. Comparez les latences des OSD, puis regardez `ceph daemon osd.<id> dump_ops_in_flight`.

### RECENT_CRASH

**Un démon a planté.** Regardez `ceph crash ls` et `ceph crash info <id>`. Une fois la cause comprise, [effacez l'événement](#effacer-evenements) ou lancez `ceph crash archive <id>`.

### PG_NOT_SCRUBBED, PG_NOT_DEEP_SCRUBBED

**Des vérifications sont en retard** : le cluster est chargé, ou `noscrub` est resté posé. **Vérifier**, dans l'onglet Placement groups ou sur le pool, lance un deep scrub.

### POOL_NO_REDUNDANCY

**Un pool n'a qu'une seule copie.** **Passer à 3 copies**, dans la [Santé](sante.md), le fait dans l'ordre sûr : 3 copies avec un minimum de 1, attente des copies, puis minimum de 2. À la main :

```sh
ceph osd pool set <pool> size 3
ceph osd pool set <pool> min_size 1
# une fois Ceph de nouveau en HEALTH_OK
ceph osd pool set <pool> min_size 2
```

Un minimum de 2 posé trop tôt bloque les VM du pool jusqu'à la fin de la copie. {app} refuse s'il n'y a pas 3 nœuds avec un OSD en service, ou pas assez de place.

## Droits nécessaires {#droits}

Vos droits dans {app} et ceux du jeton Proxmox comptent tous les deux.

- Pour lire la page, il faut « Voir l'infrastructure » sur tout ou sur le datacenter entier ([Droits](droits.md)). Le jeton a besoin de `Sys.Audit` sur `/` ([Premiers pas](premiers-pas.md)).
- Pour agir, il faut « Maintenance des nœuds ». Redémarrer ou recréer un OSD demande aussi `Sys.Modify` sur `/` pour le jeton.
