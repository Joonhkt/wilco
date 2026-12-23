# Tableau de bord

Le tableau de bord est la page d'accueil de {app} (`/`). Il réunit des **widgets** que chacun choisit et range à sa façon, pour voir d'un coup d'œil l'état de l'infrastructure, des clients et du labo. Vous trouverez ici comment composer le vôtre et ce que montre chaque widget.

![Tableau de bord](images/page-dashboard.png)

## En résumé {#en-resume}

- **[Arranger](#etapes)** : ajouter, déplacer et retirer des widgets.
- **[Lectures](#lectures)** : ouvrir une vue toute prête sur la capacité, la direction ou le support.
- **[Les widgets](#les-widgets)** : choisir parmi la liste complète.
- **[Écran mural](#ecran-mural)** : afficher l'état de l'infrastructure en grand sur un mur.
- **[Imprimer](#imprimer)** : garder une copie datée, ou coller l'état dans un ticket.

## Arranger son tableau de bord {#etapes}

Ces étapes composent votre propre mise en page. Elle n'est visible que par vous.

1. Ouvrez **Tableau de bord**, puis choisissez une lecture : **Ma mise en page**, **Capacité**, **Direction** ou **Support**.

   ![Lectures et crayon](images/dashboard-1.png)

2. Cliquez le **crayon** pour ouvrir le mode édition. Rien n'est gardé avant **Enregistrer**.

   ![Mode édition](images/dashboard-2.png)

3. Cliquez **Ajouter un widget**, cherchez-le par son nom, puis cliquez sa carte.

   ![Catalogue des widgets](images/dashboard-3.png)

4. Réglez chaque widget : **←** et **→** pour le déplacer, **S**, **M**, **L**, **↔** pour sa largeur, la croix pour le retirer.

   ![Commandes d'un widget](images/dashboard-4.png)

5. Cliquez **Enregistrer**, ou **Annuler** pour tout laisser comme avant.

   ![Enregistrer](images/dashboard-5.png)

## Bon à savoir {#bon-a-savoir}

- Passez la souris (ou Tab) sur un élément d'un graphique pour voir sa valeur, son total et son seuil.
- Un clic sur CPU, RAM ou Stockage, dans l'en-tête, mène aux [datacenters](datacenters.md).
- Si un widget suit un datacenter, un onglet par datacenter apparaît. Un point rouge signale celui qui est injoignable.

## Ce que chacun voit {#ce-que-chacun-voit}

Tout le monde n'a pas le même accueil. {app} prend la première mise en page qui existe, dans cet ordre :

1. **La vôtre**, si vous en avez enregistré une.
2. **Celle de votre rôle**. Si vous avez plusieurs rôles, le plus large l'emporte.
3. **Celle livrée** avec {app} : la carte des datacenters, **À traiter** et **En cours** pour l'infrastructure, le [pilotage](pilotage.md) pour la direction.

Un widget hors de vos droits n'est jamais affiché. Les chiffres de l'en-tête couvrent tous les datacenters lus, et celui qui manque est nommé à côté (« sans Lyon (injoignable) »).

## Lectures {#lectures}

Une lecture est une mise en page toute faite, pour répondre à une question sans rien composer. Les pastilles sous l'en-tête proposent celles que vos droits ouvrent.

| Lecture | Contenu |
|---|---|
| **Capacité** | Tendance de la RAM, où va la RAM, face aux seuils, vCPU peu utilisés. |
| **Direction** | Le [pilotage](pilotage.md) : décision d'achat, retour sur investissement, coûts, labo. |
| **Support** | État des clients, clients à traiter, incidents, disponibilité, certificats, opérations, en cours. |

**⋯ › Reprendre dans ma mise en page** en fait votre brouillon, à modifier puis à enregistrer. Une lecture a aussi son lien direct, par exemple `/?reading=capacity`.

## En-tête {#en-tete}

L'en-tête donne le CPU, la RAM et le stockage de tous les datacenters. À droite, **Rafraîchir** relit tout, le crayon ouvre l'édition, et le menu **⋯** propose **Imprimer**, **Copier l'état**, **Écran mural** et **Équivalent CLI**.

## Modifier le dashboard {#modifier-le-dashboard}

Voici tout ce que permet le mode édition, ouvert par le **crayon**. Un tableau de bord contient 30 widgets au plus. Sur un téléphone, ils s'empilent.

| Action | Comment |
|---|---|
| Ajouter | **Ajouter un widget** ouvre le catalogue, limité à vos droits. **Rechercher un widget** cherche dans les noms et les descriptions. |
| Partir d'une mise en page prête | Ouvrez une [lecture](#lectures), puis **⋯ › Reprendre dans ma mise en page**. |
| Retirer | La croix du widget. |
| Déplacer | Glisser, ou **←** / **→**. |
| Redimensionner | **S**, **M**, **L**, **↔**. |
| Régler | Les curseurs règlent le datacenter (suivre l'onglet, tous, ou un), la période, le nombre de lignes, etc. |
| Revenir au défaut | Votre mise en page est oubliée, et vous retrouvez celle de votre rôle. |

### Mises en page par défaut des rôles {#mises-en-page-par-defaut-des-roles}

Un Admin infra peut préparer l'accueil des autres. En édition, il choisit le rôle dans **Mise en page :** (Admin infra, Opérateur Proxmox, Support, Direction), compose la page, puis clique **Enregistrer pour le rôle**. Ce changement est tracé.

## Les widgets {#les-widgets}

Ce tableau liste tous les widgets du catalogue. Ceux qui demandent une explication sont détaillés juste après.

| Widget | Contenu |
|---|---|
| Carte des datacenters | Datacenters, nœuds, RAM, Ceph, PBS ([ci-dessous](#carte-des-datacenters)). |
| À traiter | Les cinq points les plus graves de la [Santé](sante.md). Un compteur ouvre la Santé filtrée sur sa gravité. |
| En cours | Opérations en cours ou en attente, puis les échecs récents. L'icône œil barré **masque** une ligne ou son genre ([détail](taches-audit.md#masquer)). |
| Jauges | CPU, RAM, stockage, VM en marche, nœuds en ligne. |
| Charge par nœud | Barres CPU et RAM ([ci-dessous](#charge-par-noeud)). |
| VM par état, par datacenter, par nœud | Un clic ouvre l'inventaire filtré. |
| Ceph | Statut et capacité brute, vers la page [Ceph](ceph.md). |
| Opérations récentes | Dernières opérations, vers leur journal. |
| Capacité N+1 | La perte d'un nœud est-elle absorbée ? ([rapport](rapports.md)). |
| Sauvegardes PBS | Occupation des datastores, jobs en échec. |
| Labo, coûts, décision d'achat, retour sur investissement | La vue de la direction : [Pilotage](pilotage.md). |
| Chiffres clés | VM en marche, nœuds en ligne, points à traiter, échecs en 24 h. |
| Jauges en demi-cercle | CPU, RAM, stockage (maximum 24 h en trait), VM par état. |
| Datacenters en jauges | Par datacenter : RAM, CPU, Ceph ou stockage, N+1, RAM de chaque nœud. |
| RAM par datacenter, par nœud | Camembert ; barres utilisée, réservée N+1, libre ([ci-dessous](#reserve-n1)). |
| Tâches de la semaine | Réussies et en échec, jour par jour. |
| Sauvegardes PBS en anneaux | Occupation de chaque datastore, jobs en échec. |
| Tendance de la RAM | Courbe, projection et jours avant le seuil ([ci-dessous](#tendance-de-la-ram)). |
| Où va la RAM | Totale, réserve N+1, utilisée, libre. |
| Face aux seuils | RAM, Ceph et PBS face au seuil RAM (80 %) et au seuil critique (90 %). Le trait bleu est le maximum sur 24 h. |
| vCPU donnés et CPU utilisé | Un point par VM. Celles d'au moins 2 vCPU restées sous 10 % sur 24 h sont signalées. |
| CPU des nœuds sur 24 h | Une courbe par nœud. |
| Remplissage Ceph | Demi-camembert aux seuils de la [Santé](sante.md), statut, OSD, place libre. |
| RAM par heure | Le plus haut de chaque heure, par nœud. Orange au-delà du seuil RAM. |
| Qui prend la RAM | Les VM en marche qui ont le plus de RAM, le reste en gris. Un clic ouvre la fiche. |
| Nœuds en anneaux | RAM de chaque nœud, ses VM, son CPU sur 24 h ; pic de RAM signalé. |
| État des clients | Sans souci, à surveiller (alerte, contrôle orange) ou en incident (sonde ou VM en panne, contrôle rouge). Un clic sur la légende ouvre les clients dans cet état. |
| Opérations sur 14 jours | Opérations lancées sur les clients : mises à jour, autres. |
| Disponibilité | Les clients les moins disponibles, jour par jour (le pire de leurs services), et ce qui cloche. |
| Certificats | Un carré par client, orange ou rouge s'il expire bientôt. Le survol donne le client et son état. |
| Clients à traiter | Les clients en incident ou à surveiller, le pire d'abord (nombre de lignes réglable). Un clic ouvre la fiche, **Tous** ouvre l'accueil des clients. |
| Incidents | Le pire jour de tous les clients, en calendrier (jours gardés : [Paramètres](parametres.md)). Le survol nomme les clients en cause. |

### Carte des datacenters {#carte-des-datacenters}

- L'en-tête d'une carte montre l'état du datacenter, un cadenas (production) ou un flacon (test), et un **bouclier N+1**.
- Chaque nœud a sa tuile : un anneau pour la RAM et la courbe du CPU des 5 dernières minutes, en direct. Son bord est orange au-dessus de 80 % de RAM, rouge si le nœud est hors ligne.
- Si un datacenter ne répond plus, sa carte le dit et ses courbes s'arrêtent à l'heure de la panne. Elles reprennent seules à son retour.
- Sous les cartes, un bandeau par PBS montre ses datastores et ses jobs en échec. Un pointillé le relie aux datacenters qui y sauvegardent.

### Jauges {#jauges}

Les jauges passent en orange à 70 % et en rouge à 90 %. Le CPU est pondéré par les cœurs. Le stockage compte Ceph en capacité utile et les disques locaux des nœuds, mais pas les NAS, NFS, CIFS et PBS.

Le réglage **Forme** propose deux présentations :

- **Cinq anneaux** (par défaut) : CPU, RAM, stockage, VM actives et nœuds en ligne.
- **Un chiffre, un graphique, un tableau** : la ressource la plus chargée en grand, le CPU et la RAM sur 24 heures, puis les cinq chiffres en tableau. Le stockage n'a pas d'historique.

### Charge par nœud {#charge-par-noeud}

Chaque nœud a une ligne, sous une ligne **Total** découpée par nœud. Le plein montre la charge actuelle, le pointillé le maximum sur 24 heures et le trait vertical le seuil de 80 %. Le pourcentage s'affiche au survol. Un nœud sans statistiques est **hachuré** ([Santé](sante.md#datacenters-et-noeuds)).

![Charge par nœud](images/dashboard-datacenter.png)

### Tendance de la RAM {#tendance-de-la-ram}

Ce widget estime dans combien de jours la RAM atteindra son seuil (« 94 jours avant 80 % »). Il additionne l'historique Proxmox de chaque nœud, sur un mois ou un an.

- Il calcule la pente des maxima de chaque jour sur les 30 et sur les 90 derniers jours (réglable), puis retient la plus raide.
- Sous la valeur, il dit quel rythme il a pris. L'infobulle donne les deux pentes.
- Il affiche **stable** si la RAM n'augmente pas.

### Réserve N+1 {#reserve-n1}

C'est la RAM qu'un nœud devrait reprendre si le plus gros des autres tombait. La RAM utilisée par les VM de ce gros nœud est partagée entre les nœuds restants, dans la limite de leur RAM libre.

## Écran mural {#ecran-mural}

L'écran mural (`/wall`) est une vue sombre en plein écran, lisible de loin, pour un écran de bureau ou de salle. Il se rafraîchit au rythme du tableau de bord.

- Il montre chaque datacenter en grand, avec sa RAM, son CPU, son stockage et un point par nœud.
- Il affiche aussi les points à traiter (les trois premiers critiques sont nommés), les VM en marche, les clients en incident et ce qui tourne.
- La croix revient au tableau de bord. Pour composer d'autres murs, ouvrez [Rapports › Écrans muraux](rapports.md#ecrans-muraux).

## Imprimer {#imprimer}

Le menu **⋯** offre deux façons de partager l'état du moment.

- **Imprimer** ouvre une vue propre et datée, que votre navigateur peut enregistrer au format PDF.
- **Copier l'état** copie une phrase datée à coller dans un ticket : « 14:32 : 3 datacenters sur 3 répondent, 0 critique, 1 alerte, 2 échecs en 24 h ».

## Rafraîchissement {#rafraichissement}

Le tableau de bord se tient à jour seul, toutes les 30 secondes et à la fin de chaque tâche. Les widgets coûteux (santé, Ceph, N+1, PBS, pilotage, tendance) ne sont relus que toutes les 5 minutes, ou quand vous cliquez **Rafraîchir**.

Si une lecture dépasse le **Délai de lecture du dashboard** (8 secondes par défaut, Paramètres › Interface), le widget garde ses derniers chiffres et un bandeau donne leur heure (« Données du … »). La cause est un datacenter ou un PBS injoignable, ou lent. La [pastille de connexion](navigation.md#connexion-aux-infrastructures) dit lequel.
