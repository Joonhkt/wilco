# Tâches, opérations, audit et exports

Tout ce que {app} lance laisse une trace que vous pouvez suivre et retrouver. Cette page vous aide à voir ce qui tourne, à comprendre pourquoi une opération attend ou a échoué, et à savoir qui a fait quoi. Elle explique aussi comment restaurer un objet supprimé et exporter une liste.

![Tâches, opérations, audit et exports](images/page-taches-audit.png)

## En résumé {#en-resume}

- **[Bandeau des tâches](#bandeau-des-taches)** : suivre en direct ce que vous venez de lancer.
- **[Page d'une opération](#page-dune-operation)** : lire les étapes, le journal et les erreurs d'une opération.
- **[Actions manuelles](#sous-taches-et-actions-manuelles)** : débloquer une opération qui attend quelqu'un.
- **[Page Tâches](#page-taches)** : retrouver une opération ou une tâche Proxmox, même ancienne.
- **[Journal d'audit](#journal-daudit)** : savoir qui a fait quoi, et quand.
- **[Corbeille](#corbeille)** : restaurer un mur, un profil, une programmation, un thème ou une sonde.
- **[Export CSV](#export-csv-des-tableaux)** : ouvrir un tableau dans Excel.

## Les étapes {#etapes}

Ces étapes vont du bilan des tâches jusqu'à l'export du journal d'audit. Chacune peut aussi servir seule.

1. Ouvrez **Tâches**. En haut, le bilan compte les tâches **En cours**, **Action attendue**, **Erreurs**, **Avertissements** et **OK**.

   ![Le bilan des tâches](images/taches-audit-1.png)

2. Dans l'onglet **Tâches Proxmox**, tapez un nom ou un n° pour chercher, ou filtrez par état.

   ![Chercher une tâche](images/taches-audit-2.png)

3. Cliquez l'icône de journal d'une ligne pour lire le journal Proxmox. **Copier le journal** le garde pour un ticket.

   ![Journal d'une tâche](images/taches-audit-3.png)

4. Dans l'onglet **Mes actions**, retrouvez vos gestes, chacun avec son n°. Cliquez le n° pour ouvrir l'opération.

   ![Mes actions](images/taches-audit-4.png)

5. La page de l'opération résume la cible, qui l'a lancée, la durée et les étapes.

   ![Page d'une opération](images/taches-audit-5.png)

6. Pour savoir qui a fait quoi, ouvrez *Administration › Journal d'audit* et tapez un n°, un nom ou une VM.

   ![Chercher dans l'audit](images/taches-audit-6.png)

7. Cliquez **⤓** pour exporter la liste affichée en CSV.

   ![Exporter en CSV](images/taches-audit-7.png)

## Bon à savoir {#bon-a-savoir}

- Le n° d'une opération (`26B-34`) se copie d'un clic et se retrouve partout : tâches, audit, tickets ([lire un n°](numeros.md)).
- Les gestes refusés sont aussi dans l'audit.

## Bandeau des tâches {#bandeau-des-taches}

Le bandeau, en bas à droite, montre en temps réel les opérations lancées depuis {app}. Vous pouvez continuer à travailler : il vous prévient quand l'une d'elles finit.

- Replié, il tient en une pastille (« 2 en cours · 1 échec »), rouge en cas d'échec. Elle disparaît quand tout est fini.
- Il s'ouvre un instant quand une opération arrive, puis quand elle finit : en vert si elle a réussi, en jaune pour une alerte, en rouge pour un échec. Un échec reste affiché jusqu'à votre clic.
- **Masquer** replie la ligne. **Ignorer** la retire pour de bon.
- Cliquez une ligne pour ouvrir la tâche, son n° pour ouvrir l'opération, ou un lien (datacenter, nœud, VM) pour aller à sa fiche. Au-delà de 3 VM (`taches.chemin.cibles`), « et N autres » mène à l'opération.
- Une opération qui attend quelqu'un s'affiche en tête (« Action attendue »). Les tâches des autres comptes sont repliées sous les vôtres.
- Ouvert à la main, il se replie seul après 5 secondes (`taches.bandeau.repli`).

L'icône **Tâches**, dans l'en-tête, donne la même chose en liste : vos tâches en cours, puis celles terminées. Une action sur plusieurs VM y tient en une ligne.

### Masquer une opération en cours {#masquer}

Une opération longue, comme une vérification PBS, peut encombrer les listes **en cours**. L'icône **œil barré** de sa ligne propose deux choix :

- **Masquer cette opération** la retire de ces listes tant qu'elle tourne.
- **Masquer toujours** retire toutes celles du même genre, pour vous seul et sur tous vos appareils.

Les **vérifications PBS sont masquées d'office**. Vous retrouvez les genres masqués dans **Mon compte**, bloc **Opérations masquées de « En cours »**, avec **Afficher** pour y revenir. L'opération reste dans la page **Tâches**, et un échec ou une alerte se voit toujours. Une opération qui attend quelqu'un ne se masque pas.

## Page d'une opération {#page-dune-operation}

Cette page raconte une opération du début à la fin. Elle s'ouvre depuis le bandeau, l'historique, l'audit, l'onglet Tâches d'une VM, ou par son n° (`/operations/26A-42`).

- L'en-tête donne l'état, l'avancement, la durée, le demandeur et les liens vers les objets concernés. **Dernière fois** rappelle l'issue et la durée du passage précédent sur la même cible.
- Les sous-tâches sont en arbre, avec leur état, leur cible, leur durée et leur sortie. L'icône **Journal** d'une ligne ouvre son journal, en direct tant qu'elle tourne.
- **Copier le détail** le garde pour un ticket. L'**ID de corrélation**, en bas, retrouve toute la chaîne dans l'audit.
- Une migration montre son avancement, son débit et le temps restant. Une restauration les montre aussi disque par disque.
- Après une mise à jour des paquets, la carte **Suppression automatique du snapshot** dit quand il sera supprimé, ou pourquoi il est gardé. **Annuler la suppression automatique** le garde.
- Après la création d'une série de VM, vous pouvez les ajouter à une sauvegarde programmée.

### Interrompre, réessayer, reprendre {#interrompre-reessayer-reprendre}

- **Interrompre** arrête l'opération avant l'étape suivante. Il faut la fonction « Interrompre les tâches et les opérations », ou être la personne qui l'a lancée.
- Une tâche Proxmox arrêtée avant sa fin met son étape en échec : la suite qui en dépend ne part pas, et un original n'est jamais supprimé.
- **Réessayer** relance une action d'alimentation en échec sur la même VM : démarrer, arrêter, redémarrer, réinitialiser, suspendre ou reprendre. C'est une nouvelle opération, avec son armement.
- Le bouton est grisé, avec la raison, si la VM n'existe plus, si son état ne le permet pas, ou si vous n'avez pas « Cycle de vie des VM » sur elle. Éteindre et les actions sur plusieurs VM ne se relancent pas d'ici.
- **Reprendre** relance une maintenance arrêtée avant la fin, ou finie en « Échecs partiels ». Elle garde son n° et ses sous-tâches abouties, et repart de la première qui ne l'est pas. Votre nom s'ajoute à celui du demandeur.

## Sous-tâches et actions manuelles {#sous-taches-et-actions-manuelles}

Certaines opérations s'arrêtent pour attendre une décision, un geste de votre part ou le retour d'un nœud. Vous verrez ici ce que veut dire chaque attente et comment la débloquer.

- **Sous-tâche bloquante en échec** : la suite est suspendue. Réglez la cause, puis **C'est réglé, réessayer** relance les étapes en échec. Un administrateur peut aussi **Continuer quand même**, ce qui est tracé. Sinon, interrompez l'opération.
- **Précondition en échec** (nœud pas vide, par exemple) : la suite n'est pas lancée.
- **Action manuelle** : l'opération donne une consigne et la commande à copier. Une fois le geste fait, cliquez **C'est fait** ou **Passer**. Il faut « Maintenance des nœuds » ou être le demandeur, avec le datacenter armé. Une action que {app} peut constater se valide seule.
- **Étape à la main** (maintenance) : l'opération attend **Lancer l'étape**.
- **Attente surveillée** : l'opération montre ce qui manque, la tendance et l'échéance ([Outils](outils.md#garde-quorum-ceph)). Si un verrou oublié tient une VM, **Retirer le verrou** fait repartir l'étape.
- **Nœud qui ne répond plus** : l'étape attend son retour en jaune, au plus « Opération en attente : durée maximale » ([Paramètres](parametres.md)), puis reprend avec la vraie issue de la tâche.
- **Relancer la tâche** relance seule une étape perdue avec son nœud, une fois l'opération finie ou suspendue. Il faut « Interrompre les tâches et les opérations » ou être le lanceur, avec le datacenter armé.

Le demandeur est prévenu par mail et son armement est prolongé. Après 24 heures d'attente, l'opération est interrompue.

## Page Tâches {#page-taches}

La page **Tâches** garde l'historique complet, en quatre onglets : **Opérations {app}** (ouvert par défaut), **Tâches Proxmox**, **Mes actions** et **Conversations**. Dans les deux premiers, **Colonnes** choisit ce que le tableau montre, et votre choix est gardé dans ce navigateur.

### Opérations : l'historique {#jobs-historique}

Cet onglet liste les outils et les actions du labo lancés depuis {app}. Il est réservé aux profils qui voient l'infrastructure.

- Cherchez par titre, par n° (`26A-42`) ou par nom de VM. Le champ **N° (26A-42) ou titre**, suivi d'Entrée, ouvre directement l'opération.
- Filtrez par outil, état, datacenter, demandeur ou période, puis exportez en CSV.
- Les relectures des rapports sont masquées, sauf celles en échec. Cochez **Relectures** pour les voir. Le **Scan des failles** est toujours visible.
- Le titre et les étapes s'affichent dans votre langue, même si l'opération a été lancée dans une autre.
- Les opérations sont gardées 90 jours par défaut ([Paramètres](parametres.md#taches-et-operations)).

| État | Signification |
|---|---|
| En cours | Des étapes tournent. |
| Action attendue | Une personne doit agir. |
| OK | Tout a abouti. |
| Échecs partiels | Une partie a échoué. |
| Avec avertissements | Rien n'a échoué, mais il y a au moins un avertissement. Le motif est en tête de la page de l'opération. |
| Erreur | Rien n'a abouti. |
| Interrompu | L'opération a été arrêtée à la demande. |
| Interrompu par un redémarrage | L'API a redémarré : vérifiez le journal. Une maintenance se **reprend** depuis sa page. |

### Programmées {#programmees}

Les maintenances et les évacuations [programmées](outils.md#programmer) se modifient et s'annulent dans le [planificateur d'actions](outils.md#planificateur-dactions). Une ligne en tête de **Opérations {app}** y mène. À l'heure dite, elles deviennent des opérations comme les autres, et ne peuvent plus être modifiées ni annulées. Si le lancement est refusé, la raison s'affiche en rouge.

### Tâches Proxmox {#taches-proxmox}

![Tâches](images/taches.png)

Cet onglet montre les tâches de tous les datacenters, y compris celles lancées hors de {app}. Il est relu toutes les 20 secondes.

- La **Liste** se filtre par ses chiffres clés et par ses [filtres](navigation.md#listes-deroulantes-et-filtres), et s'exporte en CSV. La **Frise** montre une ligne par nœud sur 1, 6 ou 24 heures.
- Un clic sur une ligne ouvre la fiche de l'opération et le journal Proxmox côte à côte. Le journal montre 5 000 lignes au plus.
- **Expliquer** (IA) éclaire une tâche finie. Sur une VM, l'IA peut proposer une solution à appliquer, avec confirmation et armement ([détail](sante.md)).
- **Interrompre** arrête une tâche en cours, après confirmation, avec la fonction « Interrompre les tâches et les opérations ».
- **Suivre** (icône œil) ajoute à votre bandeau une tâche lancée hors de {app}. Rien n'est écrit dans Proxmox.
- La durée passe en orange quand une tâche en cours est **plus longue que d'habitude** : 150 % de la durée médiane des mêmes tâches, réglable, s'il y en a au moins 3 à comparer.
- {app} garde les tâches terminées sans limite par défaut ([réglages](parametres.md#taches-et-operations)). **Voir les plus anciennes** charge la suite. Proxmox efface ses vieux journaux : la tâche reste alors listée, sans son journal.
- Pour une VM sous HA, le journal montre la demande, puis la vraie migration. « En attente du gestionnaire HA » s'affiche tant qu'elle n'a pas démarré.

### Mes actions {#mes-actions}

Vos opérations lancées depuis {app}, avec une ligne par n°. Vos opérations sur les clients y sont aussi. Cherchez par nom de VM ou par n° (`compta2`, `26A-42`), puis cliquez pour ouvrir.

### Conversations {#conversations}

Vous retrouvez ici vos « Expliquer » avec l'IA et vos « Ça ne marche pas ». Une ligne rouvre la question, les solutions proposées et la console de la cible ([Santé](sante.md)). Vous seul les voyez. Elles s'effacent après le délai réglé, ou avec **Supprimer** et **Tout supprimer**.

## Journal d'audit {#journal-daudit}

Ouvrez-le quand vous cherchez l'auteur d'un changement. Le journal (*Administration › Journal d'audit*, `/audit`) garde chaque action, **réussie ou non** : qui, quoi, où, quand et avec quel résultat. Il couvre aussi les armements (jamais le code), les consoles, les accès refusés, les [clients](clients-admin.md#ce-qui-est-trace), le [labo](labo-admin.md#ce-qui-est-fait-dans-guacamole) et les [alertes ignorées](sante.md#ignorer-une-alerte).

![Journal d'audit](images/audit.png)

- Cherchez un nom, une VM, une opération (`26A-42`) ou une tâche (`UPID:`).
- Filtrez par utilisateur, période, module, action, type, datacenter (même supprimé), **Rôle** donné ou retiré, ou **Origine** (écran, clé API/MCP, MCP, système). **Échecs seulement** et **Masquer les connexions** réduisent encore la liste.
- Un clic sur la **corrélation** montre toute la chaîne d'une action. Un script peut fournir la sienne avec l'en-tête `X-Correlation-ID`.
- L'**œil** déplie le détail d'une ligne : adresse IP, UPID, erreur et journal de la tâche. Une opération mène à sa page.
- **Regroupées** réunit en une ligne les entrées d'une même lecture de la page Journaux. **Par heure** montre une ligne par entrée.
- `/audit?target=<clé>` montre l'historique d'un seul réglage.
- Le détail se lit dans votre langue, sauf pour les entrées anciennes. La recherche, elle, porte sur le texte français.

Par l'API, utilisez `GET /api/audit`, `GET /api/jobs/history` et `GET /api/audit/datacenters`. Un filtre peut se répéter (`modules=…&modules=…`).

## Corbeille {#corbeille}

Un mur, un profil de pare-feu, une programmation, un thème ou une sonde supprimé part dans la corbeille (**Administration › Journal › Corbeille**). Vous avez 30 jours par défaut pour le restaurer (paramètre « Corbeille : durée »), puis il s'efface tout seul.

- **Restaurer** remet l'objet tel quel. Si son nom a été repris entre-temps, il revient sous « nom (restauré) », ou `nom-restaure` pour un mur.
- Une programmation revient **désactivée**, et l'activer la fait tourner avec vos droits. Une sonde revient **en pause**. Les liens d'affichage d'un mur restent révoqués. Un thème ne retrouve pas les comptes qui l'avaient choisi.
- La restauration est impossible si le datacenter de la programmation ou le client de la sonde n'existe plus, ou si un thème de même identifiant existe déjà.
- **Effacer** un élément ou **Vider la corbeille** est définitif. Il faut retaper le nom. Vider n'efface que ce que la liste montrait : un objet supprimé entre-temps reste.
- Chacun ne voit que ce qu'il a le droit de supprimer : murs et thèmes avec « Paramètres », profils de pare-feu avec « Maintenance des nœuds » partout, programmations avec « Maintenance des nœuds » sur leur datacenter, sondes avec « Intégrations ».
- L'icône de corbeille en tête des pages concernées ouvre la corbeille filtrée sur leur type.

**Tout le reste se supprime pour de bon** : clés API/MCP, clés SSH, passkeys, comptes, groupes, rôles, droits, tout ce qui porte un secret (datacenters, PBS, connecteurs, webhooks) et les objets Proxmox (VM, stockages, règles).

## Bouton Copier {#bouton-copier}

Un bouton **Copier** accompagne les journaux, les commandes, les erreurs et les détails que vous pourriez vouloir coller dans un ticket. Il affiche **Copié**. En HTTP, le navigateur peut refuser : {app} vous demande alors de sélectionner le texte.

## Export CSV des tableaux {#export-csv-des-tableaux}

Chaque tableau a un bouton **CSV**, qui exporte les lignes **filtrées, dans l'ordre affiché**. Le fichier s'ouvre directement dans Excel en français, et son nom porte la date et l'heure.

- En français, le séparateur est `;`. En anglais, c'est la virgule, avec un point décimal. Le fichier est en UTF-8 avec BOM.
- Les cellules qui commencent par `=`, `+`, `-` ou `@` sont neutralisées, pour qu'Excel ne les exécute pas.
- L'export du journal d'audit s'arrête au nombre du paramètre « Journal d'audit : entrées exportées au plus » (10 000). Au-delà, seules les plus récentes partent, et le fichier le dit en première ligne. Chaque export est lui-même tracé.
