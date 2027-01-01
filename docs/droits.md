# Droits : comptes, rôles, périmètres et « voir comme »

La page **Administration › Droits** décide de ce que chaque personne voit et fait dans {app}. Vous y donnez un **rôle** à une personne ou à un groupe, sur un **périmètre**. Il faut la fonction **Droits et comptes** pour y faire un changement.

![Page Droits](images/droits-1.png)

## En résumé {#en-resume}

- **[Donner des droits](#donner-des-droits)** : choisir une personne, un rôle et l'endroit où il s'applique.
- **[Voir comme](#voir-comme)** : vérifier ce qu'une personne voit vraiment.
- **[Rôles](#roles)** : utiliser les rôles intégrés ou composer les vôtres, à partir du [catalogue des fonctions](#catalogue-des-fonctions).
- **[Groupes d'objets](#groupes-d-objets)** : réunir les VM, pools, stockages et réseaux sur lesquels donner un droit.
- **[Comptes](#comptes)** : créer, réinitialiser, désactiver ou supprimer un compte local.
- **[Admins](#retrait-admin)** : donner ou retirer un rôle d'admin, avec l'accord d'un autre admin.
- **[Groupes reliés](#connexion-par-openid-ou-par-l-annuaire)** : donner un rôle à un groupe Entra ID ou de l'annuaire.

## Donner des droits à quelqu'un {#donner-des-droits}

Un assistant vous guide, de la personne au résumé de ce qu'elle obtiendra.

1. Ouvrez **Administration › Droits** et cliquez la personne dans la liste.

   ![La personne choisie](images/droits-2.png)

2. Cliquez **Donner des droits**.

   ![Donner des droits](images/droits-3.png)

3. **Pour quoi faire ?** Cliquez le rôle : chaque carte dit ce qu'il permet.

   ![Le rôle](images/droits-4.png)

4. **Où ?** Cliquez **Choisir les groupes** et cochez un ou plusieurs groupes d'objets (par exemple « Datacenter Paris DC1 »).

   ![Où](images/droits-5.png)

5. Lisez le **Résumé** (ce que la personne aura), puis cliquez **Donner**.

   ![Résumé](images/droits-6.png)

Le droit vaut sous 5 min, sans reconnexion. Une personne qui n'a aucun rôle est rangée dans **Sans droit**. Un rôle sur **Tout** se donne depuis la ligne **Choisir le rôle** de la fiche.

## Créer un rôle {#creer-un-role}

Quand aucun rôle intégré ne convient, composez le vôtre, à partir de zéro ou d'un rôle proche.

1. Ouvrez l'onglet **Rôles**, puis cliquez **Nouveau rôle** (ou **Dupliquer** un rôle proche).

   ![Rôles](images/droits-7.png)

2. Tapez un **Nom** unique et une description.
3. Réglez chaque domaine avec son curseur : **Aucun**, **Voir**, **Agir** ou **Tout**.

   ![L'éditeur de rôle](images/droits-8.png)

4. Affinez avec l'interrupteur d'une fonction (le **i** donne sa description), puis enregistrez.

Un rôle ne se supprime que s'il n'est plus donné. Les rôles intégrés se modifient, sans se supprimer.

## Voir comme quelqu'un {#voir-comme}

Pour vérifier un droit que vous venez de donner, affichez l'application telle que la personne la voit.

1. Ouvrez la fiche de la personne, puis cliquez **Voir comme**.

   ![Voir comme](images/droits-9.png)

2. Parcourez l'application : menus, boutons et pages suivent ses droits, en lecture seule.

   ![Le bandeau](images/droits-10.png)

3. Cliquez **Quitter « voir comme »** dans le bandeau.

## Bon à savoir {#bon-a-savoir}

- **Bloqué** l'emporte toujours : la personne n'a aucun droit, quels que soient ses autres rôles et groupes.
- Un droit se donne sur **Tout** ou sur des **groupes d'objets** (VM, pools, stockages, réseaux, ISO), jamais directement sur un nœud.
- Avec **Droits et comptes**, vous ne donnez, retirez ou changez qu'un rôle dont vous avez vous-même chaque fonction, sur ce périmètre ou un plus large. Les autres rôles sont grisés, avec la raison au survol.
- Seul Admin infra n'a pas ce plafond, et lui seul peut importer des droits, ou exporter les secrets ou la base.
- Un rôle d'admin ne se donne ou ne se retire qu'avec un autre admin ([détail](#retrait-admin)).
- Tout changement est tracé dans le [journal d'audit](taches-audit.md).

## Le modèle en une phrase

Un droit est un **rôle** (un ensemble de **fonctions**) donné à une **personne** ou à un **groupe**, sur un **périmètre**. Les droits d'un groupe s'ajoutent à ceux de ses membres, sauf **Bloqué**, qui l'emporte toujours.

## La page

Voici ce que montre chaque partie de la page Droits, et le sens de ses symboles.

- Les onglets sont **Personnes**, **Groupes reliés**, **Objets**, **Rôles** et **Clés API/MCP**.
- **À gauche**, cherchez une personne ou un groupe par nom, identifiant ou rôle. Le cadenas vous désigne, la clé signale un mot de passe provisoire, la croix un identifiant réservé et le cercle barré un compte désactivé.
- **À droite**, la fiche montre l'identité, la dernière connexion et les **Affectations** : le rôle, le périmètre et qui l'a donné. Celles qui viennent d'un groupe sont en gris. Le menu **…** permet de réinitialiser, modifier, désactiver ou supprimer le compte.
- **Sans droit**, en tête de liste, réunit les comptes locaux sans rôle et les personnes entrées par OpenID ou l'annuaire sans groupe relié ([détail](#connexion-par-openid-ou-par-l-annuaire)).
- **Clés API/MCP** liste les clés actives par personne. **Droits** les change dans la limite des droits de la personne, et un groupe d'objets ne peut que se resserrer. **Révoquer** coupe la clé aussitôt.
- `/rights?account=<id>` ouvre la page sur une personne.

## Rôles

Un rôle dit ce qu'une personne peut faire. {app} en fournit huit, que vous pouvez compléter par les vôtres.

### Rôles intégrés {#roles-integres}

| Rôle | Identifiant | Ce qu'il permet |
|---|---|---|
| Admin infra | `AdminInfra` | Toutes les fonctions sur tout ; sur un datacenter, celles qui s'y donnent, sur lui seul. Verrouillé. |
| Lecture infra | `LectureInfra` | Voir l'infrastructure sans rien modifier. Idéal pour l'astreinte ou la supervision. |
| Opérateur infra | `OperateurInfra` | Lecture, plus les opérations courantes sur les VM. Ni suppression, ni datacenters, ni droits. |
| Opérateur client | `OperateurClient` | Clients : voir, accès aux VM, support, mises à jour, déploiement, destruction, registre, catalogue. |
| Support client | `SupportClient` | Clients : voir, accès aux VM (Guacamole et console), redémarrer une VM, relancer un service ; environnements de labo. |
| Développeur | `Developpeur` | Environnements de labo (compilation, combos client / serveur / Entra ID). |
| Direction | `Direction` | Tableau de bord de pilotage (usage, capacité, coûts), en lecture seule. |
| Bloqué | `Bloque` | Aucun droit, quels que soient ses autres rôles et groupes : l'emporte toujours. Verrouillé. |

**Développeur** n'a pas la console de ses VM du labo d'office : un administrateur donne **Console des VM** sur le datacenter du labo ([labo](labo.md#se-connecter)). Sans elle, on entre par SSH, avec la clé de Mon compte, ou par RDP.

**Admin infra** est verrouillé et a toutes les fonctions, même futures.

- Il se donne sur « tout » ou sur un datacenter. Sur un datacenter, il n'ouvre que les fonctions qui s'y donnent, sur lui seul.
- Les fonctions réservées à « tout » restent alors fermées : Droits et comptes, Paramètres, Certificats, Datacenters, Audit, PBS, Labo…
- Seul un Admin infra sur « tout » compte comme admin pour les confirmations et pour la protection du dernier admin.

**Bloqué** est verrouillé aussi, et se donne sur « tout » seulement.

- Donné à une personne ou à l'un de ses groupes, il annule tous ses droits, clés comprises. Elle voit « en attente de droits » ou un refus, jamais de données.
- Pour la débloquer, retirez le rôle ou sortez la personne du groupe.
- Pour réinitialiser son mot de passe, la sortir d'un groupe bloqué, ou supprimer ou relier ailleurs ce groupe, il faut avoir soi-même tous les droits qu'elle aurait sans Bloqué.

Les autres rôles intégrés se modifient, sans se supprimer. Un badge *modifié* le signale, et **Revenir aux fonctions d'origine** annule vos changements. **Opérateur client** et **Développeur** peuvent être renommés par le [fichier de préréglages](installation.md#prereglages).

### Rôles personnalisés

Cliquez **Nouveau rôle** ou **Dupliquer**. Il faut un nom unique, une description et au moins une fonction ([Créer un rôle](#creer-un-role)).

### Notifications par défaut {#notifications-par-defaut}

Sous l'éditeur d'un rôle existant, une grille choisit les canaux de chaque famille d'alertes : **Cloche**, **Mail**, **Teams**, **Webhook**. C'est la même que dans [Mon compte](compte.md).

- Ces valeurs servent aux personnes qui n'ont rien choisi. Le choix de la personne passe toujours avant, et avec plusieurs rôles, la valeur la plus ouverte compte.
- Une famille grisée n'est pas ouverte par le rôle. Une alerte n'arrive jamais à une personne qui ne voit pas l'objet concerné.
- Teams et Webhook ne partent que vers une personne qui a réglé sa destination.

### L'éditeur de rôle

Les fonctions sont groupées par domaine, avec un compteur (« 4 / 9 ») et un curseur :

- **Aucun** ne donne aucune fonction du domaine.
- **Voir** donne les fonctions de lecture.
- **Agir** ajoute les gestes courants (✎), armement compris.
- **Tout** ajoute les gestes sans retour, marqués d'un cadenas rouge.

Un cran qui n'ajoute rien n'est pas proposé. Si vous touchez une fonction à la main, le curseur passe sur **Personnalisé**. Une fonction peut en **impliquer** d'autres : leur interrupteur est allumé et grisé. Un changement vaut aussitôt pour toutes les personnes qui ont ce rôle.

- **Régler les coûts** sans **Paramètres** ouvre la page Paramètres réduite au groupe Pilotage.
- **Accorder les prolongations** seule ouvre la page *Demandes de prolongation*.
- La personne qui a lancé une opération peut toujours l'**interrompre**.

## Catalogue des fonctions

Chaque action de l'application demande une fonction. Le signe ✎ marque celles qui modifient : en production, il faut aussi armer.

| Groupe | Fonction | Ce qu'elle permet | Périmètres | Donne aussi |
|---|---|---|---|---|
| Infrastructure | **Voir l'infrastructure** | Datacenters, tableau de bord, inventaire, fiches VM, tâches, santé, rapports, palette Ctrl+K. Sur un pool ou une VM : ces VM seulement. | tout, datacenter, pool, VM | — |
| Infrastructure | **Cycle de vie des VM** ✎ | Démarrer, arrêter, couper, redémarrer, suspendre, reprendre ; démarrage auto. Actions groupées comprises. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Console des VM** ✎ | Ouvrir la console VNC d'une VM dans la page (opération tracée, sans armement). Aussi les journaux des conteneurs Docker. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Commande dans les VM** ✎ | Lancer une commande dans une VM ou un conteneur, par l'agent QEMU ou la clé SSH (armé, tracé). Tout ce qui vaut root dans la VM la demande aussi : mot de passe d'un compte de la VM, compte, mot de passe, clés SSH et user-data libre du cloud-init, piles Docker (créer, copier, modifier, appliquer, changer leur dossier), terminal d'un conteneur, « Lancer » une lecture proposée par l'IA. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Snapshots** ✎ | Prendre un snapshot, revenir à un snapshot (confirmation avec armement ; nom des VM demandé seulement pour « Revenir au dernier » en groupe). | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Supprimer des snapshots** ✎ | Supprimer un snapshot (irréversible : confirmation avec armement). | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Sauvegardes** ✎ | Lancer une sauvegarde (vzdump) d'une VM, seule ou en groupe, et restaurer une de ses sauvegardes sur elle (VM arrêtée, écrasée). | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Migration des VM** ✎ | Migrer une VM vers un autre nœud (RAM de la cible contrôlée, réserve comprise), seule ou en groupe. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Haute disponibilité** ✎ | Ajouter une VM à la HA, changer son état demandé, l'en retirer ; sortir plusieurs VM de la HA depuis l'inventaire, VM par VM. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Déplacement des disques** ✎ | Déplacer un disque d'une VM vers un autre stockage. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Installer une application** ✎ | Lancer un modèle d'application ouvert à la personne dans une VM (armé, tracé), sans voir ni écrire de commande. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Configuration des VM** ✎ | Modifier CPU, RAM et cartes réseau ; ajouter ou agrandir un disque ; lecteur CD, agent QEMU. Ce qui ouvre la VM (mot de passe, compte et clés du cloud-init, user-data libre) demande **Commande dans les VM**. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Création et suppression de VM** ✎ | Créer une VM depuis une ISO (VNet et IP choisis), cloner une VM, ou supprimer une VM arrêtée (et ses sauvegardes PBS). | tout, datacenter | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Interrompre les tâches et les opérations** ✎ | Arrêter une tâche Proxmox en cours, ou une opération d'outil sur un datacenter entier. | tout, datacenter, pool, VM | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Outils en lot** ✎ | Outils sur les VM d'un datacenter : démarrage auto, HA, type d'OS, disques, évacuation, retour, cloud-init. | tout, datacenter | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Mises à jour des nœuds** ✎ | Relire les dépôts d'un nœud (apt update) depuis le rapport des mises à jour. Sur tout ou sur un datacenter entier. | tout, datacenter | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Maintenance des nœuds** ✎ | Assistant de maintenance d'un nœud (évacuation, mise à jour, redémarrage, retour des VM) ; ignorer une alerte de la Santé. Donne aussi le shell root des hôtes, Ceph, SDN, pare-feu et options du cluster, ajout de stockage, ajout et retrait de nœud, scripts sur les hôtes. | tout, datacenter | Voir l'infrastructure, Armer un datacenter |
| Infrastructure | **Armer un datacenter** | Armer pour soi un datacenter de production. Donné avec toute fonction qui modifie Proxmox, même périmètre. | tout, datacenter, pool, VM | Voir l'infrastructure |
| Infrastructure | **Voir les serveurs PBS** | Serveurs PBS : datastores, sauvegardes, tâches. Un serveur PBS mis dans un groupe d'objets ouvre toutes ses sauvegardes, comme un datacenter ouvre toutes ses VM. Le journal d'une tâche d'un PBS se lit avec cette seule fonction. | tout | — |
| Infrastructure | **Opérer les serveurs PBS** ✎ | Lancer un garbage collection ou une vérification de datastore ; armer un serveur PBS de production. Aussi : arrêter, redémarrer et mettre à jour le serveur, supprimer, protéger, purger et changer le propriétaire des sauvegardes, script SSH. Interrompre une tâche en cours d'un serveur PBS (« Interrompre les tâches » n'y suffit pas). | tout | Voir les serveurs PBS |
| Labo | **Utiliser le labo** ✎ | Créer ses environnements de test dans le quota du rôle, les démarrer, les arrêter, revenir à l'état propre, ses snapshots, ses identifiants. | tout, labo | — |
| Labo | **Administrer le labo** ✎ | Réglages du labo, templates, modèles, quotas par rôle, environnements de tous. | tout | Utiliser le labo, Accorder les prolongations |
| Labo | **Accorder les prolongations** ✎ | Accorder ou refuser les demandes de prolongation des environnements de labo. | tout | Utiliser le labo |
| Clients | **Voir les clients** | Espace Clients : fiches des clients du périmètre, leurs VM et leur état. | tout, datacenter, client, VM | — |
| Clients | **Accès aux VM** | Ouvrir les connexions Guacamole et la console des VM des clients du périmètre. | tout, datacenter, client, VM | Voir les clients |
| Clients | **Opérer les clients** ✎ | Redémarrer une VM d'un client, relancer un service ; gestes du niveau 1. | tout, datacenter, client, VM | Voir les clients |
| Clients | **Mettre à jour les clients** ✎ | Lancer les mises à jour des serveurs d'un client ; sur sa fiche, les gestes du niveau 2 : tout redémarrer, tout arrêter ou tout démarrer. | tout, datacenter, client, VM | Voir les clients |
| Clients | **Déployer un client** ✎ | Créer l'environnement d'un nouveau client. | tout, datacenter, client, VM | Voir les clients |
| Clients | **Détruire un client** ✎ | Détruire l'environnement d'un client (irréversible). | tout, datacenter, client, VM | Voir les clients |
| Clients | **Registre des clients** ✎ | Registre : importer les pools, créer, compléter, désactiver les fiches. | tout | Voir les clients |
| Clients | **Catalogue des opérations** ✎ | Définir les opérations proposées sur les clients (modèle lancé, fonction demandée, confirmation). | tout | Voir les clients |
| Administration | **Datacenters et serveurs PBS** ✎ | Ajouter, modifier, supprimer et tester les datacenters et les serveurs PBS (jetons, URL de secours, certificats). | tout | Voir l'infrastructure, Voir les serveurs PBS |
| Administration | **Certificats** ✎ | Voir tous les certificats, en importer, activer ACME sur un nœud, régénérer celui de l'interface (armé, tracé). | tout | Voir l'infrastructure, Armer un datacenter |
| Administration | **Journal d'audit** | Consulter et exporter le journal d'audit. Sur un datacenter : ses entrées seulement ; celles sans datacenter restent à « tout ». Sur tout : admin en lecture, lit aussi `/metrics` (clé de collecte de Prometheus). | tout, datacenter | — |
| Administration | **Droits et comptes** ✎ | Comptes locaux, groupes, rôles et affectations ; ce que voit chaque personne. | tout | — |
| Administration | **Voir comme** | Afficher l'application telle qu'une autre personne la voit, en lecture seule (début et fin tracés dans l'audit). | tout | — |
| Administration | **Intégrations** ✎ | Messagerie, Teams, Odoo et connecteurs : réglages, tests, journal des notifications. | tout | — |
| Administration | **Paramètres** ✎ | Délais, seuils, limites et options de l'application (page Paramètres) ; fournisseurs OpenID et annuaire de connexion. Les comptes de secours restent à l'Admin infra. | tout | — |
| Administration | **Gérer les modèles d'application** ✎ | Créer, modifier, supprimer les modèles d'application et leurs fichiers : leurs lignes tournent en root dans les VM. | tout | Voir l'infrastructure |
| Administration | **Exporter / importer la configuration** ✎ | Exporter la configuration de l'application et la réimporter (page Paramètres). Exporter les secrets ou la base, ou importer les droits, demande aussi **Droits et comptes** ; secrets, base, droits, datacenters et intégrations demandent l'armement de chaque datacenter. | tout | — |
| Pilotage | **Pilotage** | Tableau de bord de la direction : usage du labo par équipe, capacité, coûts, projection d'achat. | tout | — |
| Pilotage | **Régler les coûts** ✎ | Paramètres du pilotage : coûts RAM et stockage, nœud type, hypothèses d'achat, instantanés. | tout | Pilotage |

## Périmètres

Le périmètre dit où un rôle s'applique. Il va de toute l'installation à une seule VM.

| Périmètre | Effet |
|---|---|
| Tout | Tout ce que le rôle couvre. |
| Un datacenter | Ce datacenter en entier : nœuds, stockages, santé, rapports, Ceph, outils, VM, clients. |
| Un pool | Les VM de ce pool Proxmox. |
| Une VM | Cette VM seulement. |
| Un client | Ce client ([registre](clients-admin.md)). |
| Le labo | Les environnements de labo, dans les quotas du rôle. |

- Un datacenter couvre ses pools et ses VM. Le **nœud** ne compte pas : une VM migrée garde ses droits.
- Une fonction ne vaut que sur les périmètres indiqués dans le catalogue.
- Un droit se donne sur **Tout**, des **groupes d'objets**, un client ou le labo. Un datacenter, un pool ou une VM se donne par un groupe d'objets : l'API et l'import de la configuration refusent un droit direct.

## Objets et groupes d'objets {#groupes-d-objets}

Un groupe d'objets rassemble ce qu'il faut pour faire tourner quelque chose : VM, pool, stockage, réseau, ISO, modèle et d'autres groupes. L'onglet **Objets** les gère.

- **Groupes d'objets** montre chaque groupe, son contenu et **à qui il est donné**. Chaque datacenter a son groupe **d'office** (« Datacenter Paris »), que l'on ne peut pas modifier.
- **Tous les objets** liste tout ce que {app} connaît par l'inventaire. Cherchez par nom et filtrez par type.
- **Dans l'éditeur**, un groupe peut en contenir d'autres, mais jamais lui-même. **Ce que ça change** s'affiche avant d'enregistrer.
- **Où est-il utilisé ?** donne les groupes qui contiennent l'objet, puis les personnes, groupes et clés qui tiennent ces groupes. Un droit sur **Tout**, le datacenter ou le pool n'y figure pas.
- Un objet supprimé dans Proxmox reste listé « introuvable » : retirez-le du groupe.
- **VM ou pool supprimé** : ce qui était donné dessus est **suspendu** et dit « suspendu ». La VM suivante du même numéro, ou le pool suivant du même nom, n'en reçoit rien. Redonnez le droit s'il s'agit bien de la même VM, par exemple après une restauration.
- Un groupe donné à quelqu'un ou à une clé ne peut pas être supprimé. Le refus dit à qui.
- **Un modèle** placé dans un groupe d'objets se voit et se clone. Il ne peut être ni supprimé ni réglé.

### Assistant « Donner des droits » {#assistant-droits}

**Assistant** ou **Donner des droits** ouvre une seule fenêtre : **Qui ?**, **Pour quoi faire ?**, **Où ?** et **Résumé**. Pour « Où ? », vous avez deux choix :

- **Un groupe d'objets existant** : cochez un ou plusieurs groupes.
- **Partir d'un pool de VM** : l'assistant lit les VM du pool et propose ce qu'il leur faut. Le pool, et les stockages et réseaux de même nom, sont cochés. Ceux qu'utilisent ses VM, et leurs ISO, sont proposés décochés. **Garder comme groupe d'objets** nomme le groupe créé.

Le **résumé** dit ce que la personne aura, et ce qu'elle ne verra pas.

### À quoi a droit une personne {#a-quoi-a-droit}

La fiche d'une personne ou d'un groupe montre **À quoi a droit …** : par datacenter, ce qu'elle voit et ce qu'elle fait. Sous chaque ligne, **pourquoi** nomme le rôle, les groupes d'objets et le groupe de personnes qui l'apportent. **Jamais** dit ce qui reste fermé.

### Les fenêtres de création avec des groupes d'objets {#fenetres-de-creation}

Une personne qui a des groupes d'objets, sans le datacenter entier, ne se voit proposer que **ses** pools, stockages, réseaux et ISO. C'est le cas dans **Nouvelle VM**, **Cloner**, **Ajouter un disque**, **Ajouter une carte réseau**, **Insérer un CD**, **Déplacer des disques** et **Restaurer**. L'API refuse tout le reste (403) et nomme la ressource.

- **Une VM naît dans un de ses pools** : sans pool, pas de création. Un LXC ou une pile Docker demande le datacenter entier.
- **Le nœud** se choisit parmi ceux de ses groupes. Si elle n'en a aucun, **Nouvelle VM** prend le plus libre, et **Cloner** liste les nœuds qui voient un de ses stockages.
- **Un clone** arrive dans un de ses pools, sur ses réseaux. Il est refusé si une carte du modèle est hors de ses réseaux.
- **Le clone lié** et le clone « sur le stockage de la source » demandent tous les stockages du datacenter.
- **Les pilotes VirtIO** ne sont montés que s'ils sont dans ses groupes.
- Quand une liste est vide, une ligne dit ce qui manque.

### Santé, Docker, Reverse proxy et Outils d'un compte limité {#perimetre-vm}

Avec des pools ou des VM, sans le datacenter entier, une personne ne voit que ce qui touche **ses** VM. L'API refuse tout le reste (404).

- La [Santé](sante.md) montre les points de ses VM, [Docker](docker.md) les hôtes qui sont ses VM, et le [Reverse proxy](reverse-proxy.md) les sites qui mènent à ses VM.
- Dans [Outils](outils.md), « Configuration des VM » ouvre **Aligner le démarrage automatique**, **Corriger le système des VM Linux** et **Corriger le lecteur cloud-init**. Redémarrer les VM demande aussi « Cycle de vie des VM ».
- « Déplacement des disques » ouvre **Déplacer les disques**, vers un stockage de ses groupes.
- Les outils des nœuds et du cluster demandent le datacenter entier.

### Un nœud dans ses groupes {#noeud-membre}

Un nœud membre d'un groupe ouvre sa page et ses gestes, mais pas ce qui vaut pour tout le cluster. Deux gestes sont à part :

- **Shell** demande le **datacenter entier**, car root sur un nœud est root sur tout le cluster. Sinon, le bouton n'apparaît pas et l'API refuse (403 tracé).
- **Appliquer** le réseau du nœud demande le datacenter entier, ou « Démarrer / arrêter » sur **toutes** les VM du nœud. Sinon, le bouton est grisé avec la raison « d'autres VM tournent sur ce nœud ».

### Ce que voit une personne au périmètre restreint

- **Sur un datacenter**, elle voit ce datacenter seulement. Les autres répondent 404.
- **Sur un pool ou une VM**, elle voit ses VM, sans les nœuds, les stockages ni Ceph. La Santé, les rapports et les outils se réduisent à ses VM ([détail](#perimetre-vm)).
- **Les PBS** demandent « Voir les serveurs PBS » sur tout.
- **Ses propres tâches** restent toujours visibles.
- **Chaque opération** vérifie la fonction sur la VM visée : 404 hors du périmètre, 403 sans la fonction. Chaque refus est tracé. **Armer** demande une fonction qui modifie sur ce périmètre.
- **Actions programmées** : elle ne voit que les programmations de ses VM, et en crée avec les actions qu'elle y tient ([détail](outils.md#planificateur-dactions)).
- **Espace Clients** : elle ne voit que les clients de son périmètre ([détail](clients-admin.md#droits-par-client)).

## Rôles, Entra ID et comptes de configuration {#roles-entra-id-et-comptes-de-configuration}

Certains droits ne viennent pas de cette page, mais d'un rôle Entra ID ou de la configuration du serveur.

- Les rôles Entra **DevOps** et **IT**, et le compte `LOCAL_ADMIN_USER`, valent **Admin infra**.
- Le rôle Entra **Proxmox** donne toutes les fonctions de l'infrastructure, et **Support** vaut **Lecture infra**.

## Exemples

Voici quatre besoins fréquents, avec le rôle et le périmètre qui leur conviennent.

- **Astreinte** : donnez **Lecture infra** sur « Metz ».
- **Opérateur d'un pool client** : donnez **Opérateur infra** sur « pool acme (Metz) ».
- **Supervision** : donnez **Voir l'infrastructure** et **Voir les serveurs PBS** sur tout.
- **Robot de sauvegardes** : donnez **Sauvegardes** seulement, sur un datacenter.

## Quotas du labo

Le rôle d'une personne fixe aussi ce qu'elle peut créer dans le labo. Les quotas se règlent dans *Labo › Réglages du labo* ([détail](labo-admin.md#quotas-par-role)). Un rôle sans quota réglé suit le quota par défaut : 2 environnements, 16 Go et 30 jours ([Paramètres](parametres.md#labo)).

## Comptes {#comptes}

Cette section couvre la vie d'un compte local, de sa création à sa suppression, et les protections propres aux comptes d'admin.

- **Nouvelle personne** crée un compte local avec un **mot de passe provisoire**, affiché **une seule fois**. Transmettez-le par un canal sûr. La personne n'a aucun droit tant qu'elle ne l'a pas remplacé ([Mon compte](compte.md)).
- **Mêmes rôles que** lui donne les rôles directs d'une personne existante. Un rôle d'admin attend un autre admin.
- **Réinitialiser** donne un nouveau mot de passe provisoire et retire aussitôt les droits, jusqu'à son remplacement. Pour un admin, voyez [plus bas](#mot-de-passe-admin).
- **Désactiver** empêche la connexion et ferme la session sous 5 min. Les droits sont gardés.
- **Supprimer** retire le compte. L'audit garde ses actions.
- **Identifiants réservés** : un compte ne peut pas porter l'identifiant d'un compte de configuration (`Authentication:ReservedLogins`, `admin` par défaut). Le badge *identifiant réservé* signale un compte à renommer.
- **Votre propre compte** ne peut être ni désactivé, ni supprimé, ni réinitialisé par vous. Vous ne pouvez pas non plus vous bloquer, retirer votre dernier droit d'administration, ni bloquer le dernier admin.
- **Une programmation importée** appartient à la personne qui l'importe et tourne avec ses droits du moment.

### Retirer un rôle d'admin {#retrait-admin}

Un rôle d'admin est Admin infra, ou tout rôle qui donne « Droits et comptes » sur « tout ». **Retirer** crée une **demande**, et rien ne change tant qu'un **autre** admin ne l'a pas confirmée, même en session de secours. Un autre rôle se retire tout de suite.

- Les autres admins reçoivent un mail avec un **lien personnel**, à usage unique. Sans messagerie réglée, tout se fait dans la page.
- La demande s'affiche en haut de **Personnes**, avec **Confirmer** (le rôle est retiré) et **Refuser** (il reste).
- Le demandeur ne peut ni confirmer ni refuser, mais il peut **Annuler la demande**.
- Sans réponse sous 24 h, la demande expire et le rôle reste. Le demandeur en est prévenu dans sa cloche. Ce délai est *Validité d'une demande de retrait d'admin* dans les [Paramètres](parametres.md).
- Supprimer un compte ou un groupe refuse d'office ses demandes en attente.

**La même demande** part pour tout geste qui ôterait l'admin à quelqu'un :

- supprimer, désactiver ou bloquer son compte ;
- le sortir d'un groupe admin, supprimer ou délier ce groupe, ou changer le groupe d'annuaire relié ;
- ôter « Droits et comptes » à un rôle.

Le message dit qui perdrait l'admin. Si la personne reste admin par une autre source, le geste se fait tout de suite.

### Donner un rôle d'admin {#donner-admin}

Donner l'admin attend aussi la confirmation d'un autre admin. C'est le cas quand vous donnez un rôle d'admin, ajoutez une personne à un groupe admin, reliez un groupe d'annuaire, ajoutez « Droits et comptes » à un rôle, réactivez un compte admin, retirez *Bloqué* à un admin ou créez un compte déjà admin.

La demande s'affiche en haut de **Personnes** avec « Reçoit l'admin : … ». Deux cas se font tout de suite, et sont tracés :

- Aucun autre admin ne peut confirmer, par exemple au premier lancement.
- Vous êtes en session de secours. Un mail prévient alors les admins.

Quand une personne devient admin, par n'importe quel chemin, les admins reçoivent la notification **Nouvel administrateur** dans leur cloche, et par mail et Teams d'office ([Paramètres › Notifications](parametres.md#notifications)). Elle part aussi pour un rôle qui donne « Droits et comptes » sur un seul périmètre. Elle ne part qu'une fois par rôle reçu.

### Demande d'accès admin {#demande-d-acces}

Une personne venue par OpenID ou l'annuaire peut arriver dans un groupe relié qui la ferait admin. Ce groupe est alors retenu, les autres s'appliquent, et une **demande d'accès** part aux autres admins. S'il n'y a aucun autre admin, l'accès passe tout de suite.

- La demande se traite dans la **cloche** de chaque admin, en haut de **Personnes** ou sur la **fiche de la personne**. Elle part aussi par mail et Teams d'office. Elle reste dans la cloche même si la famille Admin est coupée.
- **Accepter** demande de recopier un **code à 4 chiffres**, à usage unique. Sa validité et ses essais sont ceux de l'armement (`securite.armement.code-validite`, `securite.armement.code-essais`). Si « Code à recopier pour armer » est désactivé, un clic suffit.
- **Refuser** se fait d'un clic. La demande ne revient pas tant que la personne reste dans le groupe.
- La personne ne voit pas la demande et ne peut pas l'accepter elle-même.
- La demande **n'expire pas**. Seul le lien du mail expire, après `securite.droits.retrait-admin` heures (24 par défaut) : ouvrez alors la demande dans la cloche ou dans Droits.

### Mot de passe d'un admin {#mot-de-passe-admin}

Le mot de passe provisoire d'un admin n'est **jamais affiché** à celui qui le réinitialise : il pourrait sinon se connecter à sa place.

- Si l'adresse de l'admin est **vérifiée** et la messagerie réglée, le mot de passe lui part par mail.
- Sinon, une **demande** part à un autre admin. Celui qui confirme reçoit le mot de passe **une seule fois** et le remet à la personne par un canal sûr.
- Une adresse changée par quelqu'un d'autre n'est plus vérifiée : rien n'y part tant que la personne ne l'a pas vérifiée ([Mon compte](compte.md)).

## Groupes

Un groupe réunit des personnes. Un groupe **Entra ID** s'y rattache par son identifiant d'objet ou, plus simplement, par l'onglet **Groupes reliés**, où il se cherche par son nom. La liste dit d'où vient chaque groupe (**local**, Entra ID ou **Annuaire**) et compte ses membres.

## Connexion par OpenID ou par l'annuaire {#connexion-par-openid-ou-par-l-annuaire}

Les méthodes se règlent dans [Paramètres › Sécurité](parametres.md#connexion). Les comptes locaux restent toujours possibles.

### Arrivée et départ d'une personne {#arrivee-et-depart}

- **À sa première connexion**, la personne apparaît dans **Personnes** avec ses groupes. Sans droit, elle voit « en attente de droits », et l'application s'ouvre dès qu'un droit lui est donné. Les admins reçoivent la notification **Nouvelle personne sans droit** ([Paramètres › Notifications](parametres.md#notifications)).
- **Si son compte est désactivé dans l'annuaire**, elle perd ses droits et sa session, et ses clés API/MCP sont révoquées. **Si l'annuaire ne la trouve plus**, ses clés sont seulement suspendues : elles remarchent dès qu'il la retrouve. La vérification a lieu au plus toutes les 15 min. Si l'annuaire est injoignable, rien ne change.
- **Si vous désactivez ou supprimez l'annuaire ou le fournisseur OpenID**, les personnes venues par lui perdent leur session et leurs droits à la requête suivante, et leurs clés API/MCP sont révoquées. C'est refusé si plus aucun admin ne pourrait se connecter : créez d'abord un compte local admin ou un [compte de secours](parametres.md#connexion).
- **L'adresse de l'annuaire** est refusée à l'enregistrement si elle désigne la machine de {app} elle-même ou son réseau local de lien.
- **Si un compte local porte le même nom**, même désactivé, la connexion par l'annuaire est refusée : le mot de passe d'un compte local n'est jamais envoyé à l'annuaire. `DOMAINE\nom` et `nom@domaine` comptent comme `nom`.
- **Tester un compte** montre les groupes d'une personne, puis chaque rôle, son périmètre et le groupe qui le donne, même avant sa première connexion. Avec Entra ID, il faut que la permission Graph soit accordée.

### Relier un groupe {#relier-un-groupe}

- **Relier un groupe** cherche le groupe par son nom, dans Entra ID ou Active Directory. Pour Keycloak et les autres, tapez le nom tel qu'il arrive dans le jeton.
- Donnez-lui un **rôle** et un **périmètre** : tout, le labo, un groupe d'objets ou un client. **Bloqué** ne se donne que sur « tout », et Admin infra sur « tout » ou un groupe d'objets, dont celui d'un datacenter.
- **Ce que ça change** liste, avant d'enregistrer, les personnes déjà venues et ce qu'elles obtiennent ou perdent.
- Avec plusieurs groupes, les droits s'additionnent, sauf **Bloqué**, qui retire tout.
- **Pour un portail client**, choisissez d'abord l'annuaire : **Équipe (Entra interne)** ou **Clients (annuaire à part)** ([portail](integrations.md#identites)). Le second ne reçoit que **Portail : consultation** (voir) ou **Portail : exploitation** (démarrer, restaurer), sur un **Client** ou un **Partenaire**. Relier un groupe au portail d'un client demande les fonctions Clients de ce client.

### Suivre les membres {#membres-d-un-groupe-relie}

- La colonne **Personnes** compte les membres dans Entra et ceux qui sont déjà venus. **Voir les membres** les liste avec leur dernière venue et leurs rôles, avec des filtres et un export CSV.
- Les membres sont relus toutes les 15 min d'office. Une personne déjà venue gagne ou perd ses droits sans se reconnecter.
- **Rafraîchir** les relit tout de suite chez Microsoft, sans attendre, et dit qui arrive, qui part et qui attend un autre admin.
- Cette lecture demande la permission `GroupMember.Read.All`. Sans elle, rien n'est relu, la [Santé](sante.md) le signale, et la page propose **Accorder dans Entra ID**.
- Les programmations suivent la même règle : sans cette permission, elles gardent les groupes de la dernière connexion de leur auteur, même s'il a quitté un groupe depuis.

## Ce que voit une personne, « voir comme »

**Voir comme** affiche l'application telle que la personne la voit, en **lecture seule**. Le début et la fin sont tracés.

- Menus, boutons, pages et totaux suivent ses droits, jamais au-delà des vôtres. Ce qui dépasse vos droits répond comme s'il n'existait pas.
- Le bandeau déplie les **gestes permis** à cette personne.
- Recharger la page (F5) ou taper une adresse arrête « voir comme ».
- La fonction **Voir comme** seule, sur tout, ouvre la page Droits en lecture, avec la liste des comptes.

Quand les droits d'une personne changent, ses pages ouvertes se refont avec le message « Vos droits ont changé ». L'audit garde chaque changement de compte, de rôle ou d'affectation, jamais un mot de passe.
