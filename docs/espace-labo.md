# L'espace Labo

Le labo vous donne des environnements de test prêts en quelques minutes, que vous créez vous-même, sans ticket. Chacun garde un **état propre** : vous pouvez toujours revenir au point de départ.

## Par où commencer

De la création à la remise à zéro, voici le parcours d'un environnement.

1. **Mon labo** : votre quota et vos environnements ([détail](labo.md#mon-labo)).
2. **Nouvel environnement** : quoi, une taille, un nom, une durée ([étapes](labo.md#etapes)).
3. Connectez-vous : la commande **ssh** à copier (Linux), ou **RDP** et **Mot de passe** (Windows) ([détail](labo.md#se-connecter)).
4. Avant un test risqué, un **snapshot perso** ; après, **revenez à l'état propre** ([détail](labo.md#snapshots-perso)).

## Le labo en images {#en-images}

Le menu **Labo** de la barre latérale mène à toutes les pages de l'espace.

![Le menu du labo](images/espace-labo-1.png)

**Mon labo** montre votre quota, puis une carte par environnement.

![Mon labo](images/espace-labo-2.png)

## Les mots du labo {#les-mots-du-labo}

Ces six mots reviennent partout dans l'espace et dans son aide.

| Mot | Ce que c'est |
|---|---|
| Environnement | Une ou plusieurs VM créées ensemble, à vous. |
| Template | Une VM modèle de Proxmox que le labo clone. |
| Modèle | La recette d'un environnement (quelles VM, quels templates). |
| État propre | Le point de retour de chaque VM, pris à la création (avec la RAM). |
| Snapshot perso | Un point de retour de plus (trois au plus). |
| Quota | Environnements, RAM réservée et durée permis par votre profil. |

## Bon à savoir {#bon-a-savoir}

- Les VM **s'éteignent chaque soir** à 20 h si l'option est cochée, week-end compris.
- Un environnement vit **7 jours** par défaut, et au plus la durée de votre quota (30 jours sans quota réglé).
- Vous pouvez le prolonger deux fois vous-même. Ensuite, demandez aux administrateurs.
- Le mot de passe des VM n'est visible **que par vous**, et chaque lecture est tracée.
- Le [Guide du labo](labo.md) donne tout le détail.
