# Pilotage (direction)

Le pilotage aide la direction à suivre le labo sans entrer dans la technique. Il répond à trois questions : qui l'utilise et combien il coûte, quand acheter du matériel et combien, et ce que le labo rapporte. Les chiffres sont agrégés, en lecture seule, sur le [Tableau de bord](dashboard.md) du profil **Direction**.

## En résumé {#en-resume}

- **[Usage du labo](#que-lire)** : voir quelles équipes l'utilisent et s'il reste de la place.
- **[Coûts](#comment-les-chiffres-sont-calcules)** : comprendre ce que coûtent le labo et chaque datacenter.
- **[Décision d'achat](#etapes)** : savoir quand le plafond sera atteint et ce qu'il faudra acheter.
- **[Hypothèses](#hypotheses-a-regler)** : régler les prix et les durées qui servent aux calculs.

## Lire le pilotage {#etapes}

Suivez ces étapes pour lire les trois réponses dans l'ordre, puis préparer une version pour un comité.

1. Ouvrez **Tableau de bord**, puis la lecture **Direction**.

   ![La lecture Direction](images/pilotage-1.png)

2. **Coût mensuel** : le labo, et l'infrastructure datacenter par datacenter.

   ![Coût mensuel](images/pilotage-2.png)

3. **Décision d'achat** : dans combien de temps le plafond est atteint, et ce qu'il faudrait acheter.

   ![Décision d'achat](images/pilotage-3.png)

4. **Retour sur investissement** : le temps gagné par le labo, sa valeur, et combien de fois il couvre son coût.

   ![Retour sur investissement](images/pilotage-4.png)

5. Pour un comité, ouvrez le menu **⋯** › **Imprimer**, puis choisissez « Enregistrer au format PDF ». La version imprimée est mise en page pour cela.

6. Si les chiffres vous semblent faux, réglez les hypothèses dans **Administration › Paramètres › Pilotage**.

   ![Paramètres, Pilotage](images/pilotage-5.png)

## Bon à savoir {#bon-a-savoir}

- Un Admin infra peut ajouter ces widgets à son propre tableau de bord.
- Aucune date d'achat ne s'affiche avant deux jours de mesures.

## Que lire {#que-lire}

Chaque widget répond à une question. Ce tableau vous aide à trouver le bon.

| Widget | La question | Ce qu'il montre |
|---|---|---|
| **RAM du labo** | Reste-t-il de la place ? | Réservée, plafond, reste (orange à 70 %, rouge à 90 %). |
| **Labo par équipe** | Qui l'utilise ? | Par équipe : personnes, environnements, RAM, coût. |
| **Tendance du labo** | L'usage augmente-t-il ? | 30 ou 90 jours : RAM, environnements, personnes, créations. |
| **Top des utilisateurs du labo** | Qui réserve le plus ? | Les 10 premiers, avec équipe et coût. |
| **Coût mensuel** | Combien ? | Labo (et équipes les plus chères), infrastructure par datacenter. |
| **Décision d'achat** | Quand acheter ? | « Plafond atteint dans ~N semaines » ; « pour 5 personnes de plus : Y nœud(s) de 512 Go ». |
| **Retour sur investissement** | Que rapporte le labo ? | Temps gagné sur 30 jours, sa valeur, combien de fois il couvre le coût. |

## Comment les chiffres sont calculés {#comment-les-chiffres-sont-calcules}

Vous devrez peut-être expliquer un montant. Voici ce qui entre dans chaque calcul.

- **Équipe** : c'est le premier **groupe** de la personne ([Droits](droits.md)), sinon son profil, sinon « Sans équipe ».
- **RAM réservée** : c'est celle de chaque environnement, allumé ou non.
- **Plafond** : il vient des [réglages du labo](labo-admin.md), sinon du paramètre. Sans les deux, c'est la RAM du cluster du labo moins ses autres VM.
- **Coût du labo** : RAM réservée × coût d'un Go.
- **Coût de l'infrastructure** : RAM × coût d'un Go + stockage × coût d'un To, à l'euro près. Tous les nœuds comptent, même hors ligne. Le total additionne les datacenters affichés.
- **Décision d'achat** : le rythme est celui de la RAM réservée sur 30 jours. Le reste divisé par ce rythme donne la date. Le besoin est traduit en **nœuds type**, arrondi au supérieur.
- **Retour sur investissement** : environnements créés × minutes gagnées ÷ 60 × coût horaire.

## Historique {#historique}

Les tendances s'appuient sur un **instantané** pris chaque nuit à 1 h et gardé 2 ans. L'historique commence à la mise en service : ce qui précède n'est pas reconstitué.

## Hypothèses à régler {#hypotheses-a-regler}

Les montants valent ce que valent ces hypothèses : remplacez les valeurs par défaut par les vôtres. Elles sont dans le groupe **Pilotage (direction)** des [Paramètres](parametres.md), ouvert aux Admins infra et à la fonction **Régler les coûts**. Chaque changement est tracé.

| Paramètre | Défaut |
|---|---|
| Coût mensuel d'un Go de RAM / d'un To de stockage | 2 € / 15 € |
| RAM d'un nœud type | 512 Go |
| Minutes gagnées par environnement / coût horaire | 90 min / 50 € |
| Personnes de plus (décision d'achat) | 5 |
| Période du rythme de croissance | 30 jours |
| Plafond de RAM du labo | 0 (RAM du cluster du labo) |
| Top des utilisateurs | 10 |
| Instantané : heure, conservation | 1 h, 730 jours |

## Limites {#limites}

Ces chiffres sont des **estimations**, aussi justes que les hypothèses. Gardez deux choses en tête :

- La RAM est celle qui est **réservée**, pas celle qui est consommée.
- Le coût de l'infrastructure porte sur sa capacité, pas sur son usage.

## Droits {#droits}

Pour ouvrir ces chiffres à quelqu'un, donnez-lui le profil **Direction** : il donne accès à ce tableau de bord, à l'aide et à son compte, rien d'autre.
