# Administration de l'espace Clients

Cette page s'adresse aux Admin infra et aux opérateurs clients. Vous y apprendrez à faire entrer un client dans {app}, qu'il existe déjà ou qu'il faille tout créer, puis à choisir les opérations que le support pourra lancer pour lui. L'usage au quotidien est dans le [guide de l'espace Clients](clients.md). Semaphore, Guacamole et Uptime Kuma se règlent dans [Intégrations](integrations.md#connecteurs-de-lespace-clients).

![Administration de l'espace Clients](images/page-clients-admin.png)

## En résumé {#en-resume}

- **[Ajouter des clients](#ajouter-des-clients)** : importer les pools Proxmox ou les environnements Semaphore existants.
- **[Clients détectés](#clients-detectes)** : reprendre un client monté à la main, reconnu à ses VLAN.
- **[Composer un environnement](#composer-un-environnement)** : créer le réseau, les machines, les applications et les sondes d'un nouveau client.
- **[Déployer un nouveau client](#deployer-un-nouveau-client)** : lancer le déploiement Semaphore, le reprendre ou l'abandonner.
- **[Catalogue](#le-catalogue-des-operations)** : faire d'un template Semaphore un bouton pour le support.
- **[Détruire](#detruire-un-client) ou [supprimer une fiche](#supprimer-la-fiche)** : retirer un client, ou une fiche créée pour rien.
- **[Droits par client](#droits-par-client)** : choisir qui voit, opère ou déploie.

## Ajouter des clients {#ajouter-des-clients}

Vos clients ont déjà leur pool dans Proxmox ? Le plus rapide est de les importer d'un coup. Les règles de l'import sont dans [Importer des clients](#importer-des-clients).

1. Ouvrez **Clients › Registre**.

   ![Registre des clients](images/clients-admin-1.png)

2. Cliquez **Importer**, choisissez **Depuis les pools**, puis le datacenter des clients.

   ![Depuis les pools](images/clients-admin-2.png)

3. Lisez l'aperçu : chaque ligne dit son **statut** ; décochez celles à écarter.

   ![Aperçu de l'import](images/clients-admin-3.png)

4. Cliquez **Importer N clients** : seules les fiches du registre sont créées.

   ![Importer N clients](images/clients-admin-4.png)

5. Confirmez dans la fenêtre. Relancer l'import ne crée rien de plus.

   ![Confirmation](images/clients-admin-5.png)

## Reprendre un client détecté {#reprendre-un-client-detecte}

Un client monté à la main n'est pas au registre, mais {app} peut le reconnaître à ses VLAN. Ces étapes créent sa fiche sans toucher à ce qui tourne.

1. Cliquez l'onglet **Clients détectés** : un client par n°, avec ses VLAN, ses machines et son **État**.

   ![Clients détectés](images/clients-admin-6.png)

2. Cliquez **Reprendre** sur un client hors registre ; armez le datacenter si la fenêtre le demande.

   ![Reprendre un client](images/clients-admin-7.png)

3. Cliquez **Reprendre** dans la fenêtre : sa fiche est créée, rien n'est écrit dans Proxmox ni dans Terrakube.
4. Ouvrez la fiche, onglet **Réseau** : ses VLAN, les écarts avec l'état OpenTofu et l'origine de chaque machine.

   ![Réseau d'un client](images/clients-admin-11.png)

## Ajouter des opérations au catalogue {#ajouter-des-operations}

Le support ne lance que les opérations du catalogue. Voici comment y ajouter vos templates Semaphore en une fois.

1. Ouvrez **Clients › Catalogue**, cliquez **Ajout groupé** sous la carte : les templates Semaphore pas encore ajoutés sont cochés.

   ![Ajout groupé](images/clients-admin-8.png)

2. Décochez ceux qui ne conviennent pas, cliquez **Ajouter N opérations**.

   ![Ajouter N opérations](images/clients-admin-9.png)

3. Chaque template devient un bouton du support, rangé dans sa catégorie (**Mise à jour**, **Maintenance**…).

   ![Catalogue](images/clients-admin-10.png)

## Bon à savoir {#bon-a-savoir}

- Un client déployé n'est **jamais supprimé** du registre. Seuls un déploiement abandonné ou une fiche jamais déployée disparaissent.
- **Ajouter une fiche** crée une fiche à la main. **Créer les N dans Semaphore** complète les environnements manquants.

## Le registre des clients

Le registre (`/clients/registry`) est la liste de vos clients et des liens de chacun avec Proxmox, Semaphore, Guacamole et Uptime Kuma. Il demande la fonction **Registre des clients** sur tout, que les Admin infra et les **Opérateurs client** ont d'office. Voici les champs d'une fiche :

| Champ | Rôle |
|---|---|
| Code | Minuscules, chiffres, « _ », « - » (40 au plus, une lettre ou un chiffre en tête) ; sert aux **droits** et aux adresses, ne change jamais. Réservés (adresses de l'espace Clients) : `wilco`, `accueil`, `registre`, `catalogue`, `nouveau`, `deployer`, `deploiement`, `operations`, `alertes`, `alerts`, `registry`, `catalog`, `partners`, `new`, `support`, `runs`, `sondes`, `detected`, `compose`. |
| Raison sociale | Le nom affiché. |
| Datacenter et pool | Pool de ses VM, sur un **datacenter des clients** ; jamais le pool du labo ; un pool, un client. |
| Environnement Semaphore | Part avec chaque opération ([plus bas](#environnement-semaphore-dun-client)). |
| Groupe Guacamole | Vide : le groupe nommé comme la raison sociale, ou les connexions qui commencent par le code. |
| Filtre Uptime Kuma | Groupe de la page de statut, ou début du nom des sondes. |
| Version de l'application | Mise à jour par une mise à jour réussie ; vide : celle lue par les contrôles, au registre. |
| Contact, notes | Visibles sur la fiche. |
| Actif | Décoché : le client quitte l'accueil et ses serveurs disparaissent du portail pour ses personnes ; fiche, droits et historique restent. |

- Un clic sur un chiffre clé filtre la liste : **Actifs**, **À compléter**, **En échec**, **Désactivé** ou **Détruit**.
- Dans la colonne **Fiche**, une pastille bleue est renseignée, une pastille en pointillés est automatique, une pastille orange manque.
- Vous pouvez aussi filtrer par [canal](clients.md#canaux-de-versions), ou voir les clients **Sans canal** et **Sans version**. La recherche porte sur le client, le code, la version et le nom du canal.
- **Créer les N dans Semaphore** crée en une confirmation les environnements manquants des fiches actives.
- **Nouveau client** déploie un environnement, alors qu'**Ajouter une fiche** ne fait qu'écrire la fiche. **Reprendre** ouvre un déploiement en échec.
- Le registre n'écrit rien d'autre que l'environnement Semaphore du client.

## Importer des clients {#importer-des-clients}

L'import crée des fiches à partir de ce qui existe déjà. Un aperçu donne le **statut** de chaque ligne avant de créer quoi que ce soit, et relancer l'import ne crée pas de doublon.

**Importer** : un aperçu donne le **statut** de chaque ligne (le pool du labo n'y figure pas) ; décochez, puis **Importer N client(s)**. Relancer ne crée rien de plus.

- **Depuis les pools** : le pool donne le code et son commentaire la raison sociale. L'environnement Semaphore est retrouvé par le même nom ou par `client_code`.
- **Depuis Semaphore** : chaque environnement client donne une fiche, d'après `client_code`, `client_name`, `pool`, `datacenter` et `app_version`. Ceux dont le nom commence par « . » sont ignorés.

| Statut | Signification |
|---|---|
| **nouveau** | Sera créé. |
| **déjà au registre** | Même code, pool ou environnement qu'une fiche. |
| **sans VM : ignoré** | Pool vide. |
| **labo : exclu** | Le pool du labo. |
| **code invalide**, **code réservé**, **pool invalide** | À créer à la main. |
| **en double** | Même code ou pool qu'une ligne précédente. |
| **datacenter inconnu** | Pas un datacenter des clients. |
| **pool absent du datacenter** | Créé quand même, à compléter. |

Pour lire les pools, le jeton Proxmox doit avoir `Pool.Audit` ([Premiers pas](premiers-pas.md)). L'import est tracé.

## Clients détectés {#clients-detectes}

**Registre › Clients détectés** liste les clients que {app} reconnaît à leurs VLAN dans les datacenters des clients, sans rien écrire. Vous verrez ici comment la reconnaissance se fait et ce que fait une reprise.

- Un client a un n° de 00 à 99 et un VLAN par zone, d'après le [plan d'adressage](#plan-dadressage-des-clients).
- Son pool est celui nommé comme un de ses VNets, `cl-` suivi de son n° ou `cl` suivi de son n°. Sinon, c'est celui de ses machines `clNN-…`.
- Son **État** est **Complet**, ou dit ce qui **manque** : un VLAN, le pool, les sauvegardes (aucune tâche ne couvre ses machines) ou les sondes (si Gatus est réglé).
- **Ouvrir** mène à sa fiche s'il est déjà au registre.
- **Reprendre** crée sa fiche avec le nom du pool comme code et son commentaire comme nom. Le datacenter doit être armé, et rien n'est déployé. La reprise est tracée, même refusée.

Si [Terrakube](integrations.md) est réglé, {app} lit l'état OpenTofu de chaque espace de travail. L'onglet **Réseau** de la fiche montre alors ses VLAN (**À jour**, **Écart**), les écarts et l'origine de chaque machine. Une machine absente de cet état est seulement signalée **Hors OpenTofu**.

### Plan d'adressage des clients {#plan-dadressage-des-clients}

Le plan donne à chaque client ses VLAN, ses VNets et ses plages à partir de son n°. Il se règle dans [Paramètres › Clients](parametres.md#clients). Pour le client n° N et la zone Z (1, 2 ou 3) :

| Quoi | Règle | Par défaut (client n° 38) |
|---|---|---|
| Zones | `nom:suffixe` séparés par `;` | Security (`sec`), Front (`front`), Back (`back`) |
| VLAN | base + 10 × N + Z | 2381, 2382, 2383 |
| VNet | suffixe et n° sur deux chiffres | `sec38`, `front38`, `back38` |
| Plage | `A.(B + Z).N.0/24`, passerelle `.1` (préfixe `A.B`) | `172.17.38.0/24`, `172.18.38.0/24`, `172.19.38.0/24` |

La 1re zone reçoit le pare-feu, la 2e l'application et le web, la 3e la base. Changer ces réglages ne touche à rien de ce qui existe, mais seuls les clients aux VLAN du nouveau plan sont ensuite reconnus.

## Composer un environnement {#composer-un-environnement}

**Registre › Composer un environnement** crée un nouveau client de bout en bout : OpenTofu monte son réseau et ses machines, Ansible installe ses applications, puis {app} pose ses sondes et ses sauvegardes. Il faut la fonction « Déployer un client ». L'assistant a cinq étapes, et rien n'est fait avant la dernière.

1. **Client** : donnez le nom, le code en minuscules et le datacenter des clients. {app} trouve seul le prochain n° libre, le réseau de chaque zone ([plan d'adressage](#plan-dadressage-des-clients)) et le pool (`cl-` suivi du n°). Une collision (n°, VNet, pool, code) bloque **Suivant**.

2. **Machines** : partez d'un des 3 modèles, puis réglez chaque machine : VM ou LXC, système, taille S, M ou L. Le nom, les zones et l'adresse se calculent.

   ![Étape Machines](images/clients-admin-12.png)

3. **Applications** : cochez les applications de chaque machine. **Ajouter un paquet** propose les [paquets d'application](#paquets-dapplication) de son système, avec leurs questions.

4. **Surveillance et sauvegardes** : choisissez les sondes, qui prévenir (Teams, mail), les sauvegardes et, avec un paquet, **Snapshot avant chaque installation** (oui d'office).

   ![Étape Surveillance et sauvegardes](images/clients-admin-13.png)

5. **Plan** : relisez ce qui sera créé, qui sera prévenu (**Prévenir**) et **Qui lance ?** (Semaphore par défaut, ou Terrakube). Armez le datacenter, ressaisissez `code-NN` (code et n° du client), puis cliquez **Déployer**.

### Les choix de l'assistant {#composer-choix}

- Les modèles sont : un pare-feu avec un serveur d'application Windows et une base, tout Linux en LXC, ou une machine Windows seule. Les systèmes sont Debian et Windows Server 2022 et plus. Windows est toujours une VM.
- Le pare-feu est sur les 3 zones, la base sur la 3e, le reste sur la 2e. Les adresses commencent à `.11` dans la plage de la zone.
- Une application grisée **bientôt** n'est pas encore installée par le déploiement. Le pare-feu est obligatoire.
- Un mot de passe demandé par un paquet est généré et gardé chiffré.
- Les sondes vérifient le ping de chaque machine, le port de chaque application, le site et son certificat. L'adresse du site est en http(s), sans espace ni « $ ».
- La sonde **ressources** prévient quand le CPU, la RAM ou le disque dépasse un seuil en %, réglé dans Paramètres › Clients. Avec 0 ou la case décochée, elle est **désactivée**. Un champ vide est refusé. Elle reste en pause tant que l'agent de mesures de la machine n'est pas posé.
- Les sauvegardes tournent chaque nuit, avec l'heure, la durée et le stockage réglés dans Paramètres › Clients. Sans stockage réglé, l'étape vous y renvoie.

### Ce que fait le déploiement {#composer-deploiement}

Le déploiement est un job. Chaque étape attend la réussite de la précédente :

1. **Plan OpenTofu** : le plan est lancé, puis relu. S'il détruit ou remplace quelque chose, il est **refusé** : rien n'est appliqué, la fiche est retirée, et **Revenir au plan** vous ramène à l'assistant.
2. **Application OpenTofu** : le plan relu est confirmé dans Semaphore, ou approuvé dans Terrakube.
3. **Installation par Ansible** : la somme de chaque paquet est revérifiée, puis le playbook l'installe. Les secrets partent en variable secrète.
4. **Sauvegarde du client** : la sauvegarde programmée du pool est créée (`wilco-<code>`, rétention quotidienne).
5. **Sondes et fiche** : les sondes Gatus sont créées, avec une alerte après 3 échecs, puis la fiche est activée.

- Avec **Snapshot avant chaque installation**, la machine reçoit d'abord un snapshot `avant-install-JJMM-HHMMSS`. Il est retiré si l'installation réussit, gardé sinon pour revenir en arrière. Si le snapshot échoue, rien n'est installé.
- La fiche est créée **inactive** au lancement, et activée à la fin.
- L'état du plan est relu dans le lanceur avant de l'approuver ou de le refuser. Décidé là-bas entre-temps, il n'est pas approuvé ici.
- L'armement est contrôlé à nouveau juste avant d'appliquer. Datacenter désarmé entre-temps : rien n'est appliqué, le plan reste en attente dans le lanceur et la fiche est gardée, inactive.
- Si le lanceur ne répond plus, {app} relit son état plusieurs fois. Quand le plan peut encore être appliqué, la fiche **reste**, inactive : vérifiez dans le lanceur avant de la supprimer.
- OpenTofu écrit dans Proxmox avec l'accès de Semaphore ou de Terrakube, pas avec celui de {app}. {app} garde le lancement et trace chaque geste.

### Préparer Semaphore ou Terrakube {#composer-preparer}

Ces réglages s'adressent à la personne qui écrit le module OpenTofu et les playbooks. L'état OpenTofu reste toujours dans Terrakube, dans l'espace de travail `cl-` suivi du n°.

- **Semaphore** : un template OpenTofu qui attend la confirmation du plan (`clients.reseau.template-semaphore`).
- **Terrakube** : l'organisation et un modèle de job avec plan, approbation et application. L'espace de travail est créé s'il manque, avec le module réglé (`clients.reseau.depot-module`, branche et dossier).
- **Paquets** : le playbook d'installation (`clients.paquets.template-semaphore`).

| Reçu par | Variables |
|---|---|
| Module OpenTofu | `client_cc`, `client_code`, `client_name`, `pool`, `sdn_zone`, `terrakube_workspace`, `target`, `vlans`, `machines` |
| `target` | Le datacenter choisi : id, nom, protection, adresse de l'API. Le provider du module doit s'y lier. |
| `vlans`, sous le suffixe de chaque zone (`sec`, `front`, `back` par défaut) | `vnet_name`, `vlan_id`, `subnet`, `gateway`, `alias` |
| `machines`, par nom | `role`, `kind` (`vm` ou `lxc`), `os`, `windows`, `cores`, `memory` en Mo, `disk` en Go, `networks` (`vlan`, `vnet`, `address`, `gateway`) |
| Playbook des paquets | `client_code`, `target_host`, `target_address`, `target_windows`, `package_url`, `package_sha256`, `package_command`, et les secrets dans `package_secrets` (la commande y renvoie par `{{ package_secrets.nom }}`) |

### Paquets d'application {#paquets-dapplication}

Un paquet est une archive zip avec sa fiche `manifest.yaml`. **Ajouter un paquet**, dans **Paramètres › Clients › Paquets d'application**, demande son adresse de téléchargement et sa somme SHA-256. Il faut les droits des Paramètres.

Le playbook Semaphore de vérification (`clients.paquets.template-verification`) télécharge l'archive et rend sa somme et sa fiche. {app} compare la somme et lit la fiche, sans rien installer. Exemple de fiche :

```yaml
name: Application de démonstration
version: 2.4.1
systems: [windows-2022, windows-2025]      # debian-12, debian-13, windows-2022, windows-2025
install: "installeur.exe install --port {port_web} --db-password {db_password} --host {machine} --silent"
update: "installeur.exe update --silent"
port: 8443                                  # sonde TCP
parameters:
  - { name: port_web, label: Port web, type: number, default: "8443" }
  - { name: db_password, label: Mot de passe de la base, type: secret }
```

- La commande n'accepte que les questions de la fiche, `{machine}` et `{address}`. Une réponse ne garde que les lettres, les chiffres et `. _ : / @ + = , -`.
- **Vérifier** télécharge à nouveau l'archive et compare la somme. Si elle est différente, ici ou avant une installation, le paquet est **retiré** : il n'est plus proposé ni installé, et la Santé le signale jusqu'à une vérification conforme.
- Le playbook de vérification reçoit `package_url` et `package_max_mb`. Il écrit dans son journal `WILCO_PAQUET_SHA256=<somme>` et `WILCO_PAQUET_FICHE=<manifest.yaml en base64>`, ou rien pour la fiche si l'archive n'en a pas.

## L'environnement Semaphore d'un client {#environnement-semaphore-dun-client}

Chaque client a un environnement Semaphore dont les variables partent avec chaque opération : `client_code`, `client_name`, `pool`, `app_version`, `vlan`, `vms` et `datacenter`. {app} le **crée** et le **tient à jour**, sans jamais toucher à ses secrets :

| Quand | Ce qui est écrit |
|---|---|
| Raison sociale ou version modifiée | `client_name`, `app_version` (Semaphore muet : avertissement, à réenregistrer). |
| **Mise à jour** réussie | Sa version (`version_cible`) devient celle de la fiche et de l'environnement. |
| **Créer l'environnement** | Un environnement nommé comme le code ; un environnement qui porte déjà le code est **rattaché** tel quel. |

## Le catalogue des opérations {#le-catalogue-des-operations}

Le catalogue (`/clients/catalog`) choisit les **templates Semaphore** qui deviennent des boutons de l'onglet **Opérations** ([guide](clients.md#operations)). Il demande la fonction **Catalogue des opérations** sur tout, et rien n'est écrit dans Semaphore. **Proposer** ajoute un template, **Ajout groupé** en ajoute plusieurs. Voici ce que vous réglez pour chacun :

| Champ | Rôle |
|---|---|
| Template Semaphore | Le playbook lancé. |
| Libellé, description | Le bouton, pour le support. |
| Catégorie | **Mise à jour**, **Maintenance**, **Déploiement**, **Destruction**. |
| Fonction exigée | **Opérer**, **Mettre à jour**, **Déployer** ou **Détruire un client**. |
| Confirmation | **Simple**, **ressaisie du code client**, ou **ressaisie et armement** (toujours pour une destruction). |
| Paramètres | Repris du questionnaire du template (20 au plus). |
| Rang, active | Ordre ; désactivée, elle quitte les fiches. Jamais supprimée. |

Le playbook reçoit toujours `client_code` et `client_name`, puis les variables de l'environnement. Un paramètre saisi dans le formulaire l'emporte sur elles.

## Déployer un nouveau client {#deployer-un-nouveau-client}

L'assistant **Nouveau client** (`/clients/new`) lance votre propre template Semaphore de déploiement, avec des VMID, des VLAN et des noms calculés d'après vos règles. Il demande **Déployer un client** sur le datacenter des clients. S'il manque un réglage, le bloc **Déploiement à configurer** dit lequel.

1. **Le nouveau client** : donnez le code (il sert au pool, à l'environnement et aux droits), la raison sociale et les paramètres.
2. Cliquez **Calculer et vérifier** : le **plan** montre le pool, le **VLAN**, les **VM**, l'environnement et la fiche, en vert si c'est libre, en rouge si c'est pris. Rien n'est créé.
3. Cliquez **Déployer** : l'environnement et la fiche sont créés, puis le déploiement est lancé et suivi. S'il réussit, **la fiche devient active**. Sinon, [relancez ou abandonnez](#reprendre-un-deploiement-en-echec).

Si des numéros du plan ont été pris entre-temps, le déploiement est refusé et le nouveau plan s'affiche : relisez-le, puis confirmez à nouveau.

Les règles sont lues dans l'environnement Semaphore « .regles », que {app} ne modifie jamais :

| Variable | Rôle |
|---|---|
| `vmid_base`, `vmid_step` | Tranche n : `vmid_base + n × vmid_step`, un VMID par rôle. |
| `roles` | Rôles des VM (`["app","db"]`). |
| `vm_name` | Motif du nom (`{code}-{role}-01`). |
| `pool` | Motif du pool (`{code}`). |
| `vlan_base` | VLAN de la tranche n : `vlan_base + n`. |
| `template_<rôle>`, `storage` | Transmis au playbook. |
| `datacenter` | Où déployer. |

{app} prend la première tranche libre et vérifie les collisions : code, pool, VMID, nom, environnement et VLAN. Une pastille vous rappelle de cocher **Règles de déploiement validées** ([Paramètres](parametres.md#clients)) tant que ce n'est pas fait.

### Reprendre un déploiement en échec {#reprendre-un-deploiement-en-echec}

Le bandeau de la fiche et l'assistant proposent deux choix :

- **Relancer le déploiement** repart avec le même environnement et les paramètres précédents. Un secret est à ressaisir.
- **Abandonner** supprime la fiche et l'environnement créé par l'assistant, après ressaisie du code. Le **code redevient libre** : les droits donnés sur ce client et ses liens de partenaire partent avec la fiche.
- L'abandon est **refusé** si le pool existe (passez par [Détruire un client](#detruire-un-client)) ou si un compte du portail est rattaché (retirez-le d'abord).

## Détruire un client {#detruire-un-client}

Détruire supprime les VM et le pool d'un client, sans retour possible. Le geste est dans le menu **⋯** de l'onglet **Opérations** de sa fiche. Il demande un motif, le code du client et le datacenter armé.

- Si la destruction réussit, la fiche est **marquée détruite**. Elle est gardée, mais ne peut plus être réactivée. L'environnement Semaphore reste tel quel.
- Si elle échoue, rien n'est marqué.
- Elle est refusée si un numéro de VM de l'environnement Semaphore est pris par une machine hors du pool du client, ou si ces numéros sont illisibles.

## Supprimer la fiche d'un client jamais déployé {#supprimer-la-fiche}

Pour une fiche créée par erreur ou un client qui n'a finalement jamais été déployé, utilisez **⋯ › Supprimer la fiche** sur sa fiche. Il faut le droit sur le registre, le nom du client à ressaisir et le datacenter armé. Le geste est audité.

- La fiche part avec ses tâches, ses liens de partenaire et les droits donnés sur ce client. Une fiche recréée sous le même code n'en hérite pas. Rien n'est touché dans Proxmox ni dans Semaphore.
- La suppression est refusée, avec le motif, dans ces cas :
  - Le client est détruit : sa fiche est gardée pour l'historique.
  - Une machine est dans son pool, ou une tâche est en cours.
  - Un déploiement a déjà été lancé. S'il a raté, utilisez **Abandonner**.
  - Des sondes ou un compte du portail sont rattachés. Retirez d'abord le compte : il ouvrirait une fiche recréée sous le même code.

## Droits par client {#droits-par-client}

Ces fonctions se donnent dans *Administration › Droits* ([Droits](droits.md)). Vous pouvez les limiter à un datacenter, à un client ou même à une VM.

| Fonction | Ce qu'elle ouvre |
|---|---|
| **Voir les clients** | Accueil, fiche, historique. |
| **Accès aux VM** | Accès Guacamole et RDP, console. |
| **Opérer les clients** | Gros boutons du niveau 1, opérations de maintenance ; armer le datacenter du client. |
| **Mettre à jour les clients** | Gros boutons du niveau 2, mises à jour du catalogue. |
| **Déployer un client** | [Assistant](#deployer-un-nouveau-client) et [reprise](#reprendre-un-deploiement-en-echec). |
| **Détruire un client** | La [destruction](#detruire-un-client). |
| **Registre des clients** | Le registre (sur tout). |
| **Catalogue des opérations** | Le [catalogue](#le-catalogue-des-operations) (sur tout). |

- Le rôle **Support client** peut voir, ouvrir les accès aux VM, opérer et utiliser le labo. Le rôle **Opérateur client** a tout le reste en plus.
- Une fonction se donne sur **tout**, **un datacenter**, **un client** ou **une VM**. Dans ce dernier cas, la personne voit le client avec cette VM seulement.

## Ce qui est tracé {#ce-qui-est-trace}

Pour retrouver qui a fait quoi, filtrez le journal d'audit sur le module **Clients**. Voici les actions qu'il contient :

| Action | Quand |
|---|---|
| *ClientImport*, *ClientCreate* | Fiche créée (import ou à la main). |
| *ClientTakeOver* | Client détecté repris, ou refusé. |
| *ClientNetworkDeploy*, *ClientNetworkPlanRefused* | Réseau d'un client lancé, appliqué, en échec ou refusé ; plan OpenTofu refusé. |
| *AppPackageAdd*, *AppPackageVerify* | Paquet d'application ajouté ou refusé ; somme revérifiée, conforme ou paquet retiré. |
| *ClientAppInstall*, *ClientProbesCreate* | Paquet installé par Ansible, ou l'échec ; sondes de l'environnement créées, fiche activée. |
| *ClientUpdate* | Fiche modifiée (avant → après), ou version reprise. |
| *ClientDeactivate*, *ClientActivate* | Client désactivé ou réactivé. |
| *ClientOperation* | Geste sur une VM depuis la fiche. |
| *ClientRun*, *ClientRunEnd*, *ClientRunStop* | Opération lancée (ou refusée), finie, arrêtée. |
| *ClientDeploy*, *ClientDeployRetry*, *ClientDeployAbandon* | Déploiement lancé, relancé, abandonné ou refusé. |
| *ClientDelete* | Fiche d'un client jamais déployé supprimée, ou refusée. |
| *ClientDestroy* | Destruction lancée (avec motif) ou refusée. |
| *ClientCheck* | Vérification lancée depuis la fiche. |
| *ClientSemaphoreSync* | Environnement Semaphore écrit, ou l'échec. |
| *ClientCatalogCreate*, *ClientCatalogUpdate* | Opération du catalogue ajoutée ou modifiée. |

Un refus d'accès est tracé en *AccessDenied*, un armement en *Arm* / *Disarm*.

## Paramètres

Les réglages de cette page sont dans le groupe **Clients** des [Paramètres](parametres.md#clients). Les autres sont dans le [guide](clients.md#parametres-utiles).

- **Datacenters** : ceux qui portent des clients.
- **Règles de déploiement** : leur environnement (`.regles`) et leur validation.
- **Versions** : la variable de la version cible (`version_cible`), les canaux et le début du nom des templates de mise à jour.
- **Affichage** : le suivi des tâches et le nombre de lignes de l'historique.
