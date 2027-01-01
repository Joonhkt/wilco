# État de {app}

**Administration › État de {app}** montre, sur un schéma, les pièces de {app} et les liens entre elles. Les administrateurs de l'infrastructure y voient d'un coup d'œil ce qui est coupé, lent ou proche de son échéance. La page se lit seulement, à quelques gestes de sécurité près.

![État de {app}](images/page-etat-wilco.png)

## En résumé {#en-resume}

- **[Le schéma](#lire-le-schema)** : voir l'état, la version et le ping de chaque pièce.
- **[Les connecteurs](#mettre-a-jour-un-connecteur)** : demander leur mise à jour dans la prochaine fenêtre.
- **[La clé du cœur](#changer-la-cle-du-coeur)** : changer la clé qui signe les ordres.
- **[Le code de secours](#code-de-secours-du-coffre)** : pouvoir restaurer le coffre s'il est perdu.
- **[Les alertes](#alertes)** : comprendre chacune et savoir quoi vérifier.
- **[Les routes lentes](#routes-les-plus-lentes)** : repérer les appels de l'API qui traînent.

## Les étapes {#etapes}

Ces étapes font le tour de la page, de haut en bas.

1. Ouvrez **Administration › État de {app}** : l'adresse de l'application et les alertes sont en haut.

   ![Adresse et alertes](images/etat-wilco-1.png)

2. Lisez le schéma : le **Cœur** au centre, la **Base**, les **Admins**, puis les connecteurs. Les traits disent l'état du lien.

   ![Schéma des pièces](images/etat-wilco-2.png)

3. Cliquez une pièce : son panneau montre l'état, la version, le temps de fonctionnement, le ping et l'échéance du certificat.
4. Pour changer la clé qui signe les ordres, cliquez **Changer la clé** dans le panneau du cœur.

   ![Changer la clé du cœur](images/etat-wilco-3.png)

5. Descendez : **Routes les plus lentes** montre les 10 appels de l'API les plus lents depuis le démarrage.

   ![Routes les plus lentes](images/etat-wilco-4.png)

## Bon à savoir {#bon-a-savoir}

- La page se relit toute seule. **Réessayer** relit seulement l'état.
- Vous pouvez y agir sur quatre choses : l'adresse, la mise à jour d'un connecteur, la clé du cœur et le code de secours du coffre.

## Lire le schéma

Chaque pièce a sa place sur le schéma, et la couleur du trait dit si son lien va bien.

- Le **Cœur** est au centre, la **Base** (PostgreSQL) à droite et les **Admins** à gauche, avec leur nombre de sessions. Leurs navigateurs arrivent en HTTPS (443).
- Les **connecteurs** sont en bas. Ce sont des proxys placés devant Proxmox, ils ne font pas partie du cœur. Le **connecteur local** est livré avec la stack de {app}. Les connecteurs distants ouvrent eux-mêmes la connexion vers le cœur (7424, mTLS).
- Le **Portail** est au-dessus, dans la DMZ, s'il est configuré. Le cœur lui pousse la vue des clients (7424, mTLS), et le portail n'ouvre rien vers l'intérieur.
- Un trait plein de la **couleur du thème** est normal, un trait **orange** est lent (au-delà du seuil réglé), un trait **rouge pointillé** avec une croix est coupé. Les points avancent dans le sens de la connexion.

L'**adresse** de l'application est en haut de la page, ou « non réglée ». Si vous réglez les paramètres, un bouton mène à [Paramètres › Sécurité](parametres.md) pour la changer.

### Mettre à jour un connecteur distant {#mettre-a-jour-un-connecteur}

- Son panneau montre sa **Fenêtre** de maintenance (« aucune » sinon), la **Mise à jour** demandée et le résultat de la **Dernière mise à jour**.
- **Mettre à jour dans la prochaine fenêtre** apparaît quand le connecteur n'a pas la version du cœur et qu'aucune demande n'attend. La confirmation demande l'armement de chaque datacenter du connecteur.
- Le connecteur ne prend qu'une image signée, jamais une version plus ancienne. S'il reste muet après la bascule, il revient à la version d'avant ([installation](installation.md#connecteur-maj)).

### Changer la clé du cœur {#changer-la-cle-du-coeur}

La clé du cœur signe les ordres envoyés aux connecteurs. Il faut pouvoir régler les paramètres pour la changer.

- La fenêtre montre la clé en cours et les connecteurs qui reçoivent la nouvelle : tout de suite s'ils sont connectés, à leur connexion sinon. Sans prod liée, seul le cœur change de clé.
- L'ancienne clé reste acceptée 24 h par défaut (`securite.zone.cle-coeur-recouvrement`, de 1 à 168 h). Les ordres en cours finissent donc sans coupure.
- **Signer avec ma passkey** fait le changement avec une passkey d'administrateur, sans armement.
- Si les passkeys sont éteintes sur ce serveur, le bouton devient **Changer la clé** et demande l'armement d'un datacenter.
- Si les passkeys sont allumées, l'armement ne les remplace pas. Il faut alors l'adresse de {app} dans Paramètres › Sécurité et une passkey active dans Mon compte › Passkeys, sinon le bouton reste grisé.

### Code de secours du coffre {#code-de-secours-du-coffre}

Le coffre (volume du connecteur) garde les secrets de {app} et la clé qui signe la chaîne d'audit. S'il est perdu, seul un code de secours permet de les retrouver. Tant qu'aucun code n'existe, la [Santé](sante.md) le signale.

- **Créer un code de secours** est réservé aux admins infra et demande l'armement de la production. Une copie chiffrée des secrets et de la clé est gardée dans la base de {app}. Elle se remet à jour toute seule tant que le coffre est là (*Code de secours du coffre : copie remise à jour*, [Paramètres](parametres.md)).
- Le code (25 caractères, 5 groupes) n'est montré **qu'une fois**, et {app} ne le garde nulle part. Gardez-le hors de {app}, à deux personnes ([Secours](secours.md#qui-detient-quoi)).
- Un nouveau code remplace l'ancien, qui n'ouvre plus rien. Un secret que le coffre a perdu reste dans la copie. Si le coffre ne peut plus ouvrir l'ancienne copie, le nouveau code est refusé et les secrets absents sont nommés : restaurez avec l'ancien code, ou cochez que vous acceptez de les perdre.
- **Restaurer avec le code de secours** remet au coffre les secrets qui y manquent et la clé de la chaîne d'audit. Un secret ressaisi depuis la perte est gardé.
- La copie retient l'adresse à laquelle chaque secret servait. Si elle a changé depuis, ce secret est laissé de côté et nommé : saisissez-le à nouveau.
- Le jeton de création des identités n'est pas dans la copie : saisissez-le à nouveau après une restauration ([Architecture](architecture.md)).
- Après la restauration, l'alerte **Clé de l'audit changée ou lignes modifiées** tombe pour les lignes d'avant la perte. Celles écrites entre la perte et la restauration restent signées par une autre clé.
- Après 5 codes faux (*essais avant blocage*), la restauration est bloquée 15 min (*durée du blocage*). La création et la restauration sont auditées, jamais le code.

## Alertes

Les alertes du haut de la page sont aussi des points de la [Santé](sante.md#wilco-lui-meme). Voici ce que chacune veut dire, et ce qu'il faut vérifier.

### Prod sans isolement {#prod-sans-isolement}

Un datacenter en **Production** est servi par le connecteur livré avec la stack, dans la même VM que le cœur. Une faille du cœur atteint alors les accès de la production.

Pour l'isoler, lancez l'image `wilco-connecteur` dans sa propre VM, dans la zone de la production. Elle ouvre le tunnel vers le cœur, sans aucun port entrant.

### Connecteur muet

Le tunnel d'un connecteur est coupé depuis plus de 2 min (seuil par défaut) : aucune écriture ne part vers ses datacenters. Vérifiez la VM du connecteur, le port 7424 et son certificat, puis cliquez **Réessayer**.

### Portail muet

Aucun échange avec le portail n'a réussi depuis plus de 5 min (seuil par défaut). Les clients voient toujours la dernière vue reçue, qui vieillit. Vérifiez la VM du portail, le lien et son certificat, puis cliquez **Réessayer**.

### Certificats des liens {#certificats-des-liens}

Le certificat d'un connecteur ou du portail expire dans moins de 14 jours (seuil réglable). Le lien se fermera à l'échéance : renouvelez avant la date le certificat du connecteur (même enrôlement) ou celui du portail.

### Chaîne d'audit rompue {#chaine-d-audit-rompue}

Chaque ligne du journal d'audit porte l'empreinte de la précédente. Une ligne modifiée, supprimée ou ajoutée hors du journal casse donc la chaîne. La vérification lit tout le journal, au plus souvent toutes les 10 minutes.

- La page liste chaque rupture avec sa table, sa ligne, sa date et sa nature. Elle en montre 200 au plus (*Journal d'audit : ruptures de la chaîne listées*, [Paramètres](parametres.md)). Ouvrez le [journal d'audit](taches-audit.md) à ces endroits.
- **Clé de l'audit changée ou lignes modifiées** est une alerte à part, pour des lignes signées avant toute ligne vérifiée par la clé actuelle. La clé a été perdue ou remplacée au coffre, ou des lignes ont été modifiées : les deux causes ne se distinguent pas. {app} démarre quand même.
- Un retour à une version sans chaîne d'audit laisse des lignes sans empreinte. La rupture reste jusqu'à ce qu'un admin demande la reprise par `POST api/audit/chaine/reprise`, ce qui est audité.
- Des lignes effacées à la fin du journal comptent aussi, même si d'autres lignes ont été écrites depuis. La rupture reste jusqu'à la même demande de reprise.
- Remplacer [toute la base](configuration.md#base-complete) depuis {app} n'est pas une rupture : la chaîne repart de la dernière ligne du fichier.

### Ligne d'audit non écrite {#ligne-d-audit-non-ecrite}

La base a refusé une ligne du journal d'audit : une action a été faite sans laisser de trace. L'alerte donne la date de la dernière. Voyez le journal technique (base, comptes de la base), puis demandez la reprise par `POST api/audit/chaine/reprise`. Un redémarrage efface aussi l'alerte.

## Routes les plus lentes

Ce tableau sous le schéma aide à trouver ce qui ralentit {app}. Il donne les 10 routes de l'API les plus lentes depuis le démarrage, avec le nombre de mesures, la médiane (p50) et le p95.

- Une route apparaît à partir de 5 mesures. Les connexions qui durent toute la session (hub) n'y sont pas.
- Vous voyez le modèle de la route, jamais l'adresse réelle ni un nom de VM.

## Réglages

Les seuils des alertes et le rythme de la page se règlent dans [Paramètres](parametres.md) › Sécurité : « Connecteur muet après », « Portail muet après », « Lien lent au-delà de », « Certificat de lien : alerte sous », « Vérification de la chaîne d'audit » et « Rafraîchissement de la page État ».
