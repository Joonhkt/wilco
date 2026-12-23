# Liens Proxmox et équivalent CLI

Certaines choses se font mieux dans Proxmox lui-même, ou se vérifient en ligne de commande. Cette page vous montre comment passer de {app} à l'interface Proxmox de l'objet que vous regardez, et comment obtenir la commande équivalente à une action.

![Liens Proxmox et équivalent CLI](images/page-liens-proxmox.png)

## Les étapes {#etapes}

Ces étapes utilisent la page **Liens web**, qui réunit l'interface de chaque datacenter, nœud, PBS et datastore.

1. Ouvrez **Liens web** (bas du menu, au-dessus de l'**Aide**) : une carte par datacenter et par PBS.

   ![Une carte par datacenter](images/liens-proxmox-1.png)

2. Cliquez le bouton orange (**Proxmox VE**) : l'interface Proxmox du datacenter s'ouvre dans un nouvel onglet.

   ![Ouvrir Proxmox](images/liens-proxmox-2.png)

3. Cliquez l'adresse d'un nœud pour l'ouvrir directement.

   ![Un nœud par son adresse](images/liens-proxmox-3.png)

4. Si vous avez beaucoup de cartes, tapez un nom de datacenter, de nœud ou de datastore, ou choisissez un type.

   ![Chercher un lien](images/liens-proxmox-4.png)

5. Après un ajout de nœud ou de datastore, cliquez le bouton **↻** (**Régénérer les liens**) de la carte pour relire les liens.

   ![Régénérer les liens](images/liens-proxmox-5.png)

## Bon à savoir {#bon-a-savoir}

- Les liens s'ouvrent avec votre compte Proxmox habituel.
- Si une URL de secours sert, tous les liens ouvrent l'URL qui répond.

## Liens vers les interfaces Proxmox {#liens-vers-les-interfaces-proxmox}

La page **Liens web** n'est pas le seul chemin vers Proxmox. Vous verrez ici les raccourcis, quand les liens sont mis à jour et qui peut les voir.

- Dans une fiche de VM, de nœud ou de stockage et dans l'inventaire, l'icône de lien ouvre l'objet dans Proxmox.
- Avec **Ctrl+K**, tapez le nom d'un datacenter ou d'un nœud, puis « interface Proxmox ».
- Les mêmes cartes sont en bas de la page [Outils](outils.md).
- Les liens sont lus quand le datacenter ou le PBS est ajouté, puis gardés. S'il ne répond pas à ce moment, la carte affiche « Nœuds pas encore lus », et les liens arrivent dès qu'il répond.
- **Régénérer les liens** demande la fonction « Datacenters et serveurs PBS ». Le pied de la carte donne la date de la dernière génération.
- Pour voir l'adresse d'un datacenter, il faut pouvoir le lire **en entier**. Le jeton, la CA ou l'empreinte et les URL de secours restent réservés à la fonction « Datacenters et serveurs PBS ».

![Liens web](images/liens.png)

## Fiche datacenter {#fiche-datacenter}

La fiche d'un datacenter réunit son cluster, ses tâches, ses stockages et sa HA, avec un lien vers l'interface **Proxmox**. Ouvrez-la depuis **Datacenters**, l'inventaire, le dashboard ou la palette. Elle est décrite dans [Datacenters et nœuds](datacenters.md).

![Fiche datacenter](images/datacenter.png)

## Équivalent CLI {#equivalent-cli}

Le bouton **Équivalent CLI** montre les commandes Proxmox qui font la même chose que la page (`pvesh`, `qm`, `pct`, `ha-manager`, `proxmox-backup-manager`…). Il sert à vérifier sur un nœud, ou à apprendre.

- Vous le trouvez dans les fiches des VM, des datacenters et des PBS, et dans les tâches.
- Dans le dashboard, il est dans le menu **⋯**. Dans l'inventaire, c'est l'icône de terminal au bout de la barre de filtres.
