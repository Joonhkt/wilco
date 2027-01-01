# Guide de l'espace Clients

L'espace Clients réunit, pour chaque client, l'état de ses VM, de son VPN, de son certificat et de ses sauvegardes, avec les gestes pour le dépanner. Ce guide s'adresse au support, aux consultants et aux opérateurs clients. Pour ajouter ou déployer un client, voyez [Administration de l'espace Clients](clients-admin.md).

![Guide de l'espace Clients](images/page-clients.png)

## En résumé {#en-resume}

- **[Dépanner](#depanner-un-client)** : partir d'une alerte et relancer ce qui est en panne.
- **[Synthèse](#synthese)** : voir d'un coup d'œil le VPN, le certificat, la sauvegarde, la version et les VM d'un client.
- **[Contrôles](#controles) et [Sondes](#sondes)** : trouver où ça bloque et depuis quand.
- **[Opérations](#operations)** : lancer une relance, une maintenance ou une mise à jour, et la suivre en direct.
- **[Portail](#donner-un-acces-au-portail)** : donner au client son propre accès.
- **[Partenaires](#partenaires) et [canaux de versions](#canaux-de-versions)** : classer les clients et choisir quelles versions ils reçoivent.

## Dépanner un client {#depanner-un-client}

Un client appelle ou une alerte tombe : voici le chemin le plus court, du signalement à la relance.

1. Ouvrez **Alertes** dans la barre latérale : la plus vieille est en tête ; **Ouvrir** mène à la fiche.

   ![Page Alertes](images/clients-1.png)

2. Lisez le bandeau rouge de la fiche : le problème et depuis quand, avec la phrase **À dire au client** quand l'alerte en a une.

   ![Bandeau et gros boutons](images/clients-2.png)

3. Cliquez le gros bouton qui convient, par exemple **Relancer l'application**, puis **Relancer** dans la fenêtre.

   ![Relancer l'application](images/clients-3.png)

4. Ouvrez l'application ou la machine du client avec les accès rapides : **RDP** et l'adresse de son application.

   ![Accès rapides](images/clients-4.png)

5. Lisez la **Synthèse** : VPN, certificat, sauvegarde, version, failles, puis les cartes de ses VM.

   ![Synthèse](images/clients-5.png)

6. Pour lancer une opération (relance, maintenance), ouvrez **Opérations**, cliquez sa tuile, remplissez le formulaire, puis **Lancer**.

## Donner un accès au portail {#donner-un-acces-au-portail}

Le client se connecte au portail avec un compte à lui, que vous créez depuis sa fiche. Les règles de ce compte sont dans [Compte du portail](#compte-du-portail).

1. Ouvrez la fiche du client, **Synthèse** : la ligne **Portail** est sous les contacts (elle demande l'[annuaire des clients](integrations.md#identites)).
2. Cliquez **Créer le compte** (le crayon pour le changer) : tapez l'adresse et choisissez le rôle, **Portail : consultation** ou **Portail : exploitation**.
3. Cliquez **Enregistrer** : le client reçoit un code à cette adresse à chaque connexion, sans mot de passe.
4. Pour couper l'accès, cliquez **Retirer le compte** et confirmez : ses sessions sont coupées tout de suite.

## Bon à savoir {#bon-a-savoir}

- Tant qu'une opération tourne, le client est verrouillé : le bandeau bleu le dit.
- Sans la fonction **Opérer les clients**, les gros boutons et les opérations de la fiche sont masqués ou grisés.
- Chaque geste est tracé au nom du client.

## L'accueil

L'accueil (`/clients`) liste les **clients actifs de votre périmètre**, ceux qui ont un souci en tête. C'est la page à garder ouverte pour savoir qui a besoin de vous.

En haut, trois chiffres clés : **Alertes**, **VPN coupés** et **Certificats à renouveler**. **Autres chiffres** montre le reste. Dessous, vous cherchez un client par son nom, son code, sa version ou son canal, et le tableau s'exporte en CSV.

| Colonne | Ce qu'elle dit |
|---|---|
| Client | Raison sociale et code ; *partiel* si votre périmètre ne couvre que certaines VM. Un clic ouvre la fiche. |
| VM | En marche / du pool : vert si tout tourne, orange sinon ; *illisible* si le datacenter ne répond pas. |
| Alertes | Rouge (**VM arrêtée**, **Sonde en panne**, **Pool absent**) ou orange (**Sans sauvegarde**, **Sauvegarde ancienne**) ; *RAS* sinon. |
| Dernière mise à jour | Dernière tâche Semaphore **réussie** dont le template commence par le début réglé (« Mettre à jour » dans la démo). |
| Sondes | La pire sonde Uptime Kuma et le nombre en ligne. |
| VPN | État à la dernière [vérification](#verifications) : *établi*, *ping perdu*, *tunnel absent*, *vérif. en échec*, *jamais vérifié*. |
| Certificat | Jours avant expiration : orange sous 30, rouge sous 7, puis *expiré*. |
| Version | Version de l'application de la fiche, sinon celle lue par les contrôles, avec la pastille de son [canal](#canaux-de-versions). |

Si une lecture échoue, **Lecture partielle** s'affiche et le reste de la page reste à jour.

### Les alertes

| Alerte | Règle |
|---|---|
| VM arrêtée | Une VM du pool n'est pas en marche (sauf HA arrêtée voulue). |
| Sans sauvegarde | Une VM en marche n'a aucune sauvegarde (PBS compris). |
| Sauvegarde ancienne | Dernière sauvegarde au-delà du seuil de la Santé (7 jours). |
| Sonde en panne | Une sonde Uptime Kuma du client est *En panne*. |
| Disque plein | Un volume d'une VM est presque plein (orange dès 85 %, rouge dès 95 %, seuils des contrôles) : « Disque de delta-web-01 plein à 96 % ». « Ouvrir » mène aux Contrôles. |
| Système en fin de support | Le système d'une VM n'est plus mis à jour (fin de support passée ; « bientôt » ne compte pas), lu comme sur la page Failles. Le bandeau de la fiche porte la phrase **À dire au client**. |
| Pool absent | Le pool du client n'existe plus dans son datacenter (supprimé, renommé) : ses VM sont inconnues. |

- Aucune sauvegarde n'est attendue d'une VM arrêtée, du labo ou taguée `nobackup`.
- Depuis la cloche, l'anneau du tableau de bord ou la Santé, l'accueil s'ouvre filtré sur un état (`?state=ok|surveiller|incident`). La croix de la pastille enlève ce filtre.

### Page Alertes

Le menu **Alertes** réunit les alertes de tous vos clients, avec leur nombre dans une pastille. Les premières sont celles que voient les utilisateurs (sonde en panne, VPN coupé), puis viennent les plus vieilles.

- Les pastilles filtrent par type : **Sauvegardes**, **Vérifications** (sonde, VPN, certificat) et **Arrêtées**.
- **Ouvrir** mène à la fiche du client, sur l'onglet concerné.
- Pendant la **fenêtre de maintenance** d'un client, ses alertes sont grisées « Maintenance prévue ». Elles n'envoient pas de notification et n'ont pas de phrase **À dire au client**. Une alerte encore là à la fin de la fenêtre redevient normale et notifie.

## La fiche d'un client

La fiche (`/clients/<code>`) s'ouvre sur la [synthèse](#synthese) : ce qui ne va pas, avec le bon geste. Cette section décrit la fiche de haut en bas, puis onglet par onglet.

### En-tête

- L'en-tête donne le nom, le code, le datacenter et la version de l'application, avec la pastille de son [canal](#canaux-de-versions).
- **Semaphore ↗** et **Uptime Kuma ↗** ouvrent ces outils. L'état d'armement s'arme ou se désarme d'un clic.
- Le menu **⋯** porte **Rafraîchir**, la fiche du registre, **Reproduire au labo** et **Bilan**.
- **Copier l'état** copie quelques lignes à coller dans un ticket : l'état des VM, du VPN, du certificat et de la sauvegarde, la version, la dernière opération et l'heure de lecture.
- **Bilan** ouvre une page à envoyer au client ou à imprimer : disponibilité sur 30 jours, sauvegardes, version, opérations du mois et ce qui cloche. **Copier** en fait le texte d'un mail. Rien n'est écrit, et aucun armement n'est demandé.

### Bandeaux

- **Rouge** : les problèmes et depuis quand (« delta-web-01 arrêtée depuis 2 h »), avec un lien vers les contrôles. Sous chacun, **À dire au client** donne une phrase prête, sans détail technique, que vous copiez d'un clic.
- **Bleu** : une opération tourne, et **Voir la tâche** la suit. Le client est **verrouillé** jusqu'à la fin, mais les accès restent utilisables.
- **Gris** : une tâche lancée n'est plus suivie, car le connecteur Semaphore est coupé. Elle ne verrouille plus le client. Son résultat est relu quand Semaphore est réglé.

### Gros boutons

Ces boutons de la **Synthèse** agissent sur le **client entier**. La cible, l'armement et la confirmation sont dans la même fenêtre, et chaque geste est tracé. Le **niveau 1** demande la fonction « Opérer les clients », le **niveau 2** « Mettre à jour les clients ».

| Bouton | Niveau et fonction | Ce qu'il fait |
|---|---|---|
| **Relancer l'application** | « Opérer les clients » | Relance web, API et planificateur sans redémarrer les VM. |
| **Vérifier tout** | « Opérer les clients » | Vérifie le VPN et relit les règles du pare-feu ([Vérifications](#verifications)). |
| Relancer le VPN (carré VPN) | « Opérer les clients » | Relance le tunnel sur le pare-feu. |
| **Tout redémarrer** ▾ **Tout éteindre**, **Forcer l'arrêt** | « Mettre à jour les clients » | Redémarre la base, puis l'application. Le ▾ porte **Tout éteindre** (arrête l'application puis la base) et **Forcer l'arrêt** (coupe les VM) ; **Tout démarrer** si une VM est arrêtée. |
| **Mettre à jour l'application** | « Mettre à jour les clients » | *Mise à jour* du catalogue vers la dernière version de son canal ([Canaux](#canaux-de-versions)). |

- **Tout redémarrer**, **Tout éteindre** et **Forcer l'arrêt** coupent le client. Il faut donc ressaisir son code en plus de l'armement, comme pour **Détruire**.
- Les VM sont traitées une par une, 10 minutes au plus chacune, et l'enchaînement s'arrête au premier échec. Chaque VM est relue juste avant : si elle a quitté le pool du client ou si une autre machine a pris son n°, l'enchaînement s'arrête avant elle.
- À la fin d'une relance, un message donne son résultat et l'état relu juste après (« Web toujours en panne, relu à 00:02 »).
- Un bouton est masqué si son template manque, si la fiche n'a pas d'environnement Semaphore ou si vous n'avez pas la fonction.

### Accès rapides {#acces-rapides}

**Guacamole** et **RDP** ouvrent une VM du client, que vous choisissez avec ▾. Ils demandent la fonction **Accès aux VM**, et le fichier `.rdp` ne contient pas de mot de passe. **Portail** et l'adresse de l'application ouvrent ce que voit le client. Un accès s'affiche seulement s'il est réglé (Paramètres › Clients).

### Onglets et états de la fiche

La fiche a les onglets *Synthèse*, *Contrôles*, *Réseau*, *Sondes*, *Opérations* et *Historique*. Une pastille signale un client *désactivé*, *détruit*, en *vue partielle* ou en *déploiement en cours*. Après un *déploiement en échec*, choisissez **Relancer le déploiement** ou **Abandonner** ([détail](clients-admin.md#reprendre-un-deploiement-en-echec)).

### Synthèse {#synthese}

| Bloc | Ce qu'il montre |
|---|---|
| **Le client** | Unités de l'application, machines, CPU, mémoire, stockage, fenêtre de maintenance, contacts et notes du registre. Les notes sont rappelées dans les confirmations. |
| Carré **VPN** | Établi, ping perdu ou coupé, IP distante ; bouton de relance (niveau 1). |
| Carré **Certificat** | Jours avant expiration, ou domaine qui ne pointe pas vers le client. |
| Carré **Sauvegarde de l'application** | Âge de la plus ancienne des dernières sauvegardes. |
| Carré **Failles** | VM du client en risque critique, visées par des attaques connues (liste KEV) ou en fin de support. Un clic déplie les VM concernées. Le lien vers le rapport Failles demande l'accès à Infrastructure. |
| Carré **Version** | Version, canal et dernière version du canal. **Changer de canal** (niveau 2) passe à la dernière version d'un canal plus récent. |
| Cartes des VM | Rôle, état, CPU, RAM (maximum des 24 h en pointillé) et volume le plus plein. **Redémarrer** (ou **Démarrer**) et **Console** demandent « Opérer les clients » et « Accès aux VM ». La console s'ouvre sans armement et est tracée ; son menu Alimentation ne propose que **Redémarrer**. |
| **Dernières opérations** | Les 5 dernières lignes d'audit du client. |

Un geste sur une VM hors du pool du client est toujours refusé, et le refus est tracé.

#### Compte du portail {#compte-du-portail}

La ligne **Portail**, sous les contacts, montre le compte du client : son adresse, son groupe `client-<nom>` et son rôle. Elle s'affiche si vous gérez les droits et si l'[annuaire des clients](integrations.md#identites) est créé.

- Un client a un seul compte. Il se connecte par un code reçu à son adresse, sans mot de passe.
- Une adresse déjà utilisée par un autre client est refusée.
- Changer l'adresse remplace le compte. L'ancien perd l'accès tout de suite, sessions ouvertes comprises.
- **Retirer le compte** coupe ses sessions. Le compte est supprimé de l'annuaire s'il n'est dans aucun autre groupe.
- Ces gestes demandent d'être armé sur une production et connecté à l'annuaire des clients (**Reprendre la création** ou **Renouveler le secret** dans Intégrations › Identités). Chacun est tracé.
- {app} crée le groupe `client-<nom>` de chaque client et le renomme avec lui. Tous les groupes sont remis à jour quand un opérateur relance l'annuaire ou renouvelle son secret.

### Contrôles {#controles}

Cet onglet est le diagnostic du client. Il est rempli par la [lecture de fond](#la-lecture-de-fond), toutes les 30 minutes.

#### Chaîne d'accès

Le schéma suit le chemin des utilisateurs : DNS, HTTPS, pare-feu, VM, et le VPN du site du client s'il en a un. Un maillon coupé est rouge, un maillon non contrôlé est gris. **Vérifier le VPN** (niveau 1) le vérifie à nouveau.

#### Disponibilité par jour

Chaque service a une barre par jour sur 30 jours : verte dès 99,5 %, orange dès 95 %, rouge en dessous. Une pastille par mois donne la moyenne des 12 derniers mois (durée réglable). Un mois sans relevé reste vide.

#### Volumes des VM

Les volumes vus par l'agent QEMU passent en orange dès 85 % et en rouge dès 95 %. Les lecteurs CD et les volumes sans lettre sont écartés.

#### Sauvegardes et test de restauration

- La dernière sauvegarde d'une VM passe en orange au-delà de 7 jours, et en rouge s'il n'y en a pas.
- **Dernier test de restauration** donne la dernière réussite du template « Essai de restauration », en orange au-delà de 90 jours. {app} ne lance jamais ce test.

#### Règles du pare-feu {#regles-du-pare-feu}

Les règles du pare-feu sont comparées au modèle : **ajoutée** (vert), **modifiée** ou **absente** (orange). **Relire les règles** (niveau 1) les lit à nouveau.

#### Configuration et version {#configuration-et-version}

Les variables Semaphore du client sont comparées à l'environnement modèle (`.reference`) : **absente**, **différente** ou **en plus**. Une version plus ancienne que la dernière de son [canal](#canaux-de-versions) est en orange, et **Mettre à jour l'application** la propose.

### Réseau {#reseau}

L'onglet liste les **IP publiques**, le **NAT**, la **liste blanche**, les **pairs VPN** et les **IP des VM**. Chaque valeur se copie. Les quatre premières viennent des variables `public_ips`, `nat_rules`, `whitelist` et `vpn_peers`.

### Sondes {#sondes}

Cet onglet montre les sondes du client dans Gatus, leur état et leur disponibilité sur 30 jours. Il faut le droit de lire les sondes.

- **Ajouter une sonde** demande un type (site web, port, ping, DNS, certificat, SSH, gRPC, SCTP et autres types de Gatus), un nom, une adresse et la réponse attendue. Vous réglez aussi l'intervalle entre deux contrôles et le nombre d'échecs avant l'alerte.
- Les alertes (Teams, mail, webhook) se règlent une fois par client. Les adresses secrètes restent dans Gatus, en variables.
- {app} écrit `wilco.yaml` après chaque changement si son emplacement est réglé dans l'intégration. Sinon, l'onglet montre le YAML à copier.
- Si le suivi n'est pas réglé, un bandeau le dit et un administrateur y trouve **Régler le suivi**. Si Gatus est injoignable, les sondes restent listées sans état, et vous pouvez toujours en ajouter.

### Historique

L'onglet réunit l'audit du client, les tâches Proxmox de ses VM (qui a arrêté une VM, et quand) et ses tâches Semaphore, 150 lignes au plus.

- **Source** filtre la liste, **Copier** la prépare pour un ticket.
- Une vérification du VPN est **À surveiller** si une partie du ping est perdue, et en **Échec** s'il est perdu en entier.
- Si Proxmox a redonné le n° d'une ancienne VM, seul l'audit d'après la création de la VM actuelle est montré. Si cette date est inconnue, tout reste affiché.

### Opérations {#operations}

Les opérations du support sont des **templates Semaphore** choisis dans le [catalogue](clients-admin.md#le-catalogue-des-operations). L'onglet demande **Opérer les clients**, **Mettre à jour les clients** ou **Détruire un client**. En vue partielle, aucune opération n'est proposée. Le formulaire d'une opération (`*` = obligatoire) porte aussi sa confirmation :

| Confirmation (catalogue) | Ce qui est demandé |
|---|---|
| Simple | Rien de plus. |
| Ressaisie du code client | Recopier le code (`acme`). |
| Ressaisie du code client et armement | Le code, et le datacenter armé. |

- La tâche part avec l'environnement Semaphore du client, `client_code`, `client_name` et vos paramètres. {app} ne garde jamais un secret : il part dans le champ secret de la tâche, que Semaphore chiffre et ne réaffiche pas.
- Une tâche finie se résume en une ligne (« Ansible : 12 hôtes OK, 1 en échec »), et un clic déplie son journal. **Expliquer** (IA) dit ce que montre le journal et que faire.
- Une tuile grisée n'est pas disponible pour ce client (environnement Semaphore absent) ou pour votre rôle.

### Suivre une tâche lancée {#suivre-une-tache-lancee}

**Tâches** montre les 20 dernières, celles en cours d'abord. Un clic ouvre le **suivi en direct** du journal Ansible, relu toutes les 2 secondes.

Si Semaphore ne répond pas au lancement, la tâche tourne peut-être : {app} la recherche dans Semaphore, et le client reste verrouillé en attendant. Introuvable après dix minutes, elle passe en « inconnu » : vérifiez dans Semaphore avant de relancer.

**Arrêter** arrête la tâche dans Semaphore, et c'est tracé. Déjà finie là-bas, elle n'est pas touchée : sa vraie fin est notée. Arrêter une destruction ou un déploiement laisse le client à moitié fait : le datacenter doit alors être armé.

### Détruire l'environnement d'un client {#detruire-lenvironnement-dun-client}

**Détruire** est dans le menu **⋯**, en bas de l'onglet Opérations, avec la fonction **Détruire un client**. Le geste supprime les VM et le pool : il est **irréversible**. Il demande un motif, le code du client et le datacenter armé. La fiche reste, **marquée détruite** ([détail](clients-admin.md#detruire-un-client)).

## Partenaires {#partenaires}

Un **partenaire** regroupe des clients, et parfois ses propres serveurs. Vous verrez ici comment le créer et lui rattacher des clients. C'est un classement dans {app}, audité, qui ne touche pas Proxmox. Il demande la fonction du registre des clients ([Droits](droits.md)) et s'ouvre par la pastille **Partenaires** du registre.

- **Ajouter un partenaire** demande un nom et un code, fixé à la création. Le datacenter et le pool de ses serveurs propres sont facultatifs, mais vont ensemble.
- **Rattacher un client** ouvre une liste à cocher. Un client n'a qu'un partenaire : la fenêtre prévient si le rattacher le retire d'un autre.
- **Retirer** un client lui fait quitter le portail des personnes du groupe lié au partenaire, et la fenêtre dit ce qu'elles perdent. Le client reste au registre et ses serveurs ne changent pas.
- **Ranger les machines**, dans la Synthèse d'un client, donne à chaque machine son **environnement** (Production, Test, Staging) et son **rôle**. Aucun armement n'est demandé.
- Le partenaire, l'environnement et le rôle des serveurs sont envoyés au portail, qui s'en sert pour la vue du partenaire.

## Canaux de versions {#canaux-de-versions}

Un canal regroupe les versions d'une même majeure, par exemple **Stable** (1) en gris et **Bêta** (2) en orange. Sa pastille suit le client partout : accueil, registre, fiche et [labo](labo.md#creer-un-environnement). Cette section dit comment régler les canaux et comment un client en change.

- Les canaux se règlent dans Paramètres › Clients › **Canaux de versions** : nom, couleur, majeure et ordre.
- Une version plus ancienne que tous les canaux prend celui de la plus petite majeure. Au-dessus du dernier canal, il n'y a pas de pastille.
- Si vous retirez un canal, ses clients restent, **sans canal**. Le filtre **Sans canal · N** du registre les retrouve.
- Une mise à jour ne propose que la dernière version du canal du client. C'est « Dernière version de l'application » si elle est de ce canal, sinon la plus haute version connue (registre, labo, modèle).
- **Changer de canal**, dans le carré **Version** de la fiche, ne va que vers une majeure plus haute : un retour en arrière est refusé. La mise à jour s'ouvre alors sur la dernière version du nouveau canal.

## Vérifications {#verifications}

Les contrôles d'un client viennent de deux sources : une lecture régulière en fond, et les vérifications que vous lancez. Cette section dit aussi ce qu'il faut préparer dans Semaphore et Uptime Kuma pour qu'elles marchent.

### La lecture de fond {#la-lecture-de-fond}

Toutes les 30 minutes, {app} relit chaque client actif : VPN, règles du pare-feu, restauration, services, certificats, DNS, volumes, variables et sauvegardes. Ouvrir une page n'appelle donc aucun connecteur. Si une source est illisible, le contrôle est *inconnu*, en gris, avec la raison.

### « Vérifier tout »

**Vérifier tout** relit le VPN et les règles du pare-feu. **Vérifier le VPN** et **Relire les règles** n'en lancent qu'un. L'armement dépend du datacenter, et chaque vérification est tracée. Si le template est introuvable, le bouton est grisé.

### Templates Semaphore attendus {#templates-semaphore-attendus}

{app} cherche ces templates dans le projet du client, par leur nom (sans tenir compte de la casse) ou leur numéro. Une tâche est celle d'un client si elle a son environnement ou son `client_code`.

| Template | Lancé par | Ce que son journal doit montrer |
|---|---|---|
| « Contrôler le tunnel VPN » | Vérifier le VPN, Vérifier tout | `swanctl --list-sas` (`ESTABLISHED`), puis `ping` de l'IP distante. |
| « Lire les règles du pare-feu » | Relire les règles, Vérifier tout | Modèle entre `BEGIN / END firewall-model`, règles entre `BEGIN / END firewall-rules`. |
| « Essai de restauration » | Une planification dans Semaphore | Seule la date de la dernière réussite compte. |
| « Relancer l'application » | Relancer l'application | Relance des services, sans redémarrage. |
| « Relancer le tunnel VPN » | Bouton du carré VPN | Relance du tunnel. |

### Variables d'environnement attendues

L'environnement Semaphore du client porte déjà `client_code`, `client_name`, `pool`, `app_version`, `vlan` et `vms` ([Administration](clients-admin.md#environnement-semaphore-dun-client)). Ces variables le complètent :

| Variable | Contenu | Sert à |
|---|---|---|
| `app_url` | Adresse de son application, ou son domaine. | Accès rapide, certificat, DNS. |
| `units` | Unités de l'application. | Carte « Le client ». |
| `public_ips` | Liste, ou texte séparé par des virgules. | Réseau, DNS attendu. |
| `nat_rules` | « public → privé », ou objets `public` / `private` / `comment`. | Réseau. |
| `whitelist` | IP ou réseaux (texte, ou objets `ip` / `comment`). | Réseau. |
| `vpn_peers` | Objets `peer` / `networks` / `comment`. | Réseau, VPN. |
| `maintenance_window` | « mar,jeu 20:00-23:00 », si la fiche n'en a pas. | Carte, confirmations. |
| `contacts` | Texte ou liste, si la fiche n'en a pas. | Carte, confirmations. |

L'environnement **modèle** (`.reference`) porte les réglages communs et la dernière version. {app} le lit et ne le modifie jamais.

### Uptime Kuma

- Les services d'un client sont les sondes du filtre de sa fiche, ou celles dont l'**étiquette** `client` est égale à son code. Une sonde « acme-lyon-… » revient au client `acme-lyon`, pas à `acme`. Leur famille se déduit de leur nom.
- Sur la page de statut, activez **Afficher les étiquettes** et **Afficher l'expiration des certificats**.
- La disponibilité vient du badge de chaque sonde, relu au plus toutes les heures.

## Reproduire au labo

Pour chercher un problème sans toucher au client, **Reproduire au labo** ouvre *Nouvel environnement* avec sa version. La note est déjà remplie : « Reproduction pour ACME Industrie (version 1.3.0) » ([Guide du labo](labo.md#creer-un-environnement)).

## Ce que vous voyez

L'espace Clients s'adapte à vos droits. Ce tableau dit ce qu'il montre selon votre périmètre, et la suite ce que permet chaque fonction.

| Votre périmètre | Ce que montre l'espace Clients |
|---|---|
| Tout | Tous les clients actifs. |
| Un datacenter | Ses clients. |
| Un client | Ce client seulement (les autres : « Client introuvable »). |
| Une VM | Son client, avec cette VM seulement (*partiel*), sans opération du catalogue. |

Les fonctions sont **Voir les clients**, **Accès aux VM**, **Opérer les clients** (niveau 1), **Mettre à jour les clients** (niveau 2) et **Détruire un client**. **Déployer un client** ouvre l'[assistant](clients-admin.md#deployer-un-nouveau-client). Voyez [Droits](droits.md) et [droits par client](clients-admin.md#droits-par-client).

## Paramètres utiles {#parametres-utiles}

Un administrateur règle ces valeurs dans le groupe **Clients** des [Paramètres](parametres.md#clients). Elles expliquent les seuils et les délais cités plus haut.

| Pour | Paramètres |
|---|---|
| La lecture de fond | Relecture des contrôles (30 min), de la disponibilité (60 min). |
| Les templates | VPN, règles du pare-feu, test de restauration, « Relancer l'application », « Relancer le VPN ». |
| Les seuils | Certificat (30 et 7 jours), disque d'une VM (85 et 95 %), test de restauration (90 jours), disponibilité (99,5 et 95 %). |
| Semaphore | Environnement modèle, variables propres à chaque client, dernière version, variables du client. |
| Uptime Kuma | Étiquette du client (`client`), familles des services. |
| Les accès rapides | Guacamole, lien d'une VM, port et utilisateur RDP, lien du portail (vides : bouton masqué). |
| Les gros boutons | Attente de chaque VM (600 s), lignes par bloc de la synthèse (5). |

## Messages fréquents

Cherchez ici le message affiché à l'écran : la colonne de droite dit quoi faire.

| Message | Que faire |
|---|---|
| « Datacenter verrouillé » | Armez-le en bas de la fenêtre (code à recopier). |
| « Opération en cours sur … » | Attendez la fin (bandeau bleu). |
| « La VM … n'appartient pas au client … » | Rechargez la fiche. |
| « Vous n'avez pas la fonction « Opérer les clients » sur … » | Demandez-la à un administrateur (page Droits). |
| « <datacenter> ne répond pas : VM et sauvegardes inconnues » | Réessayez, ou prévenez l'infrastructure. |
| « … ne porte pas de clients (paramètre « Datacenters des clients »…) » | Prévenez un administrateur. |
| « Client introuvable » | Hors de votre périmètre, ou code faux. |
| « La fiche de … n'a pas d'environnement Semaphore » | À choisir dans la fiche du registre. |
| « Ressaisissez le code du client (« acme ») pour confirmer. » | Recopiez le code en bas de la fenêtre. |
| « Les opérations portent sur le client entier » | Demandez la fonction sur le client entier. |
| « L'environnement de … a été détruit » | Fiche gardée pour l'historique. |
| « Pool « … » présent sur … : utilisez « Détruire un client » » | Détruisez le client avec **Détruire un client**. |
| « L'environnement Semaphore « … » (n° …) n'existe plus » | Abandonnez, puis recommencez avec l'assistant. |
| « La fiche est enregistrée, mais l'environnement Semaphore « … » n'a pas été mis à jour » | Réenregistrez quand Semaphore répond. |
| Une tâche *En échec* | Lisez son journal Ansible ; **Copier** pour le ticket. |
| « Template introuvable : réglez « … » » | Corrigez le paramètre ou créez le template ([Templates](#templates-semaphore-attendus)). |
| « Jamais vérifié » | Lancez **Vérifier tout**. |
| « Journal de la tâche n° … sans repères BEGIN / END … » | Ajoutez les repères au playbook des règles du pare-feu. |
| « Environnement modèle « … » introuvable » | Créez-le, ou réglez son nom. |
| *Première lecture des contrôles en cours…* | La fiche se complète d'elle-même. |

## FAQ support

Les questions qui reviennent le plus au support, avec l'endroit où trouver la réponse.

| Question | Réponse |
|---|---|
| Le client appelle : que lui dire ? | La phrase **À dire au client** du bandeau rouge de sa fiche. **Copier** la met dans le presse-papiers pour le ticket ou le mail. |
| Une VM du client est arrêtée : depuis quand, par qui ? | Le bandeau le dit (« arrêtée depuis 2 h ») ; l'onglet **Historique** nomme qui l'a arrêtée. |
| Quels clients ont un souci en ce moment ? | Menu **Alertes** de l'espace Clients : la plus vieille d'abord (VPN, sondes, sauvegardes, VM arrêtées). |
| Une opération a échoué : pourquoi ? | Onglet **Opérations** : le résumé Ansible dit combien d'hôtes ont échoué ; **Expliquer** lit le journal. |
| Une VM de la Santé : à quel client ? | La pastille du client à côté du point ; un clic ouvre sa fiche. |
| Le support veut un tableau de bord à lui | Tableau de bord, crayon, **Mise en page « Support »**, puis **Enregistrer**. |
| Une fiche du registre est incomplète | Registre, filtre **À compléter** ; **Créer les N dans Semaphore** crée d'un coup les environnements manquants. |
