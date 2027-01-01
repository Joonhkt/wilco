# Thèmes

Un thème habille toute l'interface : couleurs du clair et du sombre, arrondi, fonds des pages, logo et polices. Chacun choisit le sien dans Mon compte. Un administrateur fixe celui de la page de connexion et des mails, et peut ajouter un thème aux couleurs de votre organisation.

## En résumé {#en-resume}

- **[Choisir son thème](#choisir-son-theme)** : changer les couleurs pour vous seul, en clair ou en sombre.
- **[Gérer les thèmes](#theme-par-defaut-et-themes-ajoutes)** : fixer celui par défaut, en ajouter, en remplacer ou en supprimer.
- **[Créer un thème](#le-zip-d-un-theme)** : préparer un .zip avec vos couleurs, votre logo et vos polices.

## Les étapes {#etapes}

Les deux premières étapes sont pour tout le monde. Les deux suivantes demandent d'être administrateur.

1. Ouvrez **Mon compte**, bloc **Apparence** : cliquez un thème pour voir son aperçu, clair et sombre.

   ![Choisir son thème](images/themes-1.png)

2. Pour passer du clair au sombre, cliquez l'interrupteur soleil et lune, en haut à droite.

   ![Clair ou sombre](images/themes-2.png)

3. Administrateur : ouvrez *Administration › Paramètres › Interface*, puis choisissez le **Thème par défaut** de la page de connexion et des mails.

   ![Thème par défaut](images/themes-3.png)

4. Pour un nouveau thème, cliquez **Parcourir**, choisissez son **.zip** : la fenêtre en montre l'aperçu, puis cliquez **Ajouter**.

   ![Ajouter un thème](images/themes-4.png)

## Bon à savoir {#bon-a-savoir}

- Votre choix est pour vous seul, sur tous vos appareils. Un thème ajouté est proposé à tous.
- **wilco** est le thème de base : barre latérale marine, accent orange, angles droits et style sobre.
- Supprimer un thème renvoie ceux qui l'avaient choisi au thème par défaut.

## Choisir son thème {#choisir-son-theme}

Le choix se fait dans [Mon compte](compte.md) › **Apparence**, et la page change sans se recharger. Tant que vous n'avez rien choisi, vous voyez le **thème par défaut**.

L'interrupteur en haut de la page passe du clair au sombre et garde le thème choisi ([Navigation](navigation.md#theme)).

## Thème par défaut et thèmes ajoutés {#theme-par-defaut-et-themes-ajoutes}

Les administrateurs gèrent les thèmes de toute l'installation dans [Paramètres](parametres.md#interface) › Interface › **Apparence**.

- **Thème par défaut** s'applique à la page de connexion, aux mails (en couleurs claires) et à ceux qui n'ont pas choisi le leur.
- Chaque thème a sa ligne, avec son aperçu, son origine et les personnes qui l'ont choisi. **Télécharger** donne son .zip.
- **Remplacer** met à jour un thème ajouté, et ceux qui l'ont choisi le gardent.
- **Supprimer** retire un thème ajouté. Le thème par défaut ne peut pas être supprimé.
- **Ajouter un thème** contrôle le .zip avant tout ajout. La fenêtre montre ce qu'il contient, ou la première erreur.
- Un .zip pèse 5 Mo au plus par défaut ([Paramètres](parametres.md#securite) › Sécurité).
- Les .zip livrés avec {app}, dans son dossier `themes/`, sont repris à chaque démarrage et mis à jour quand ils changent.
- Chaque ajout, remplacement ou suppression est inscrit au [journal d'audit](taches-audit.md).

## Le .zip d'un thème {#le-zip-d-un-theme}

Cette section s'adresse à celui qui crée un thème : ce que le .zip contient, chaque champ de son `theme.json`, et ce qui le fait refuser. Partez de `wilco.zip`, ou du .zip d'un thème existant (**Télécharger**). Le guide complet, écrit pour une IA, est `themes/GUIDE-IA.md`.

Le .zip contient un `theme.json` à la racine, des images et des polices. Rien d'autre n'est permis : un script, une page ou une feuille CSS le fait refuser.

```json
{
  "name": "Acme",
  "radius": 8,
  "light": { "primary": "#2F6FED", "bg-primary": "#F4F6FA", "bg-card": "#FFFFFF", "text-primary": "#1B2330", "sidebar-bg": "#262A33" },
  "dark": { "primary": "#5B8DEF", "bg-primary": "#101318", "bg-card": "#181C23", "text-primary": "#F2F4F8", "sidebar-bg": "#0B0D11" },
  "logo": "logo.svg",
  "backgrounds": { "login": "shapes", "dashboard": "shapes" }
}
```

### Les champs {#champs}

Seuls `name`, `light` et `dark` sont obligatoires.

| Champ | Ce qu'il règle |
|---|---|
| `name` | Nom du thème, 40 caractères au plus, sans `{ } < >`. Il donne un identifiant unique (« Acme Corp » → `acme-corp`). `wilco` est réservé. |
| `light`, `dark` | Couleurs de chaque mode, par [jetons](#jetons). |
| `radius` | Un seul arrondi pour toute l'interface, de 0 à 24 px. |
| `sober` | `true` pour le style sobre : traits fins, sans ombre. |
| `logo` | Petit logo de la barre latérale et de la connexion : `.svg`, `.png`, `.jpg` ou `.webp`. |
| `logoMail` | Logo des mails : un **PNG** de 200 Ko au plus. |
| `spinner` | Indicateur de chargement : un `.svg`, à la place de l'horizon artificiel de {app}. |
| `spinnerMotion` | Mouvement de l'indicateur : `roll` (il balance, puis se stabilise ; d'office), `spin` (il tourne) ou `still` (immobile). |
| `backgrounds` | Fond des pages `login`, `dashboard`, `health`, `tools` et `datacenters` : `shapes` (formes rondes) ou une image du .zip. Une page absente garde un bandeau uni. La connexion garde son dessin, sauf avec une image. |
| `typography`, `fonts` | [Polices](#polices) du thème. |

Le réglage « Apparence : mouvement de l'indicateur de chargement » passe devant `spinnerMotion`, sauf s'il est sur « Suivre le thème ». Un système en mouvement réduit garde toujours l'indicateur immobile.

### Les jetons {#jetons}

Un jeton est une couleur ou un style de l'interface. Un jeton absent garde la valeur de l'interface, mais un jeton inconnu fait refuser le .zip.

- **Obligatoires dans chaque mode** : `primary` (couleur principale), `bg-primary`, `bg-card`, `text-primary` et `sidebar-bg`.
- **Couleurs** : écrivez-les en `#hex`, `rgb()`, `rgba()` ou `transparent`. Les ombres (`shadow-sm`, `shadow-md`, `shadow-lg`, `shadow-card`, `shadow-dialog`) acceptent aussi `none`.
- **Style**, dans `light` :
  - `btn-weight` règle la graisse des boutons, de 400 à 700 ;
  - `tab-radius` et `tab-bar-radius` règlent l'arrondi des onglets, de 0 à 24px ;
  - `field-placeholder-style` vaut normal ou italic.
- **Horizon** : `spinner-sky`, `spinner-ground` et `spinner-marker` colorent le ciel, le sol et le repère. Sans eux, {app} les tire des couleurs du thème.

`field-bg`, `btn-icon-bg`, `pill-active-bg`, `font-num` et les autres jetons sont dans `themes/GUIDE-IA.md`.

### Les polices {#polices}

Sans `typography`, l'interface garde ses polices.

- `typography` choisit les familles : `body` pour le texte, `title` pour les titres et `mono` pour la chasse fixe. Écrivez une liste, comme `'Exemple Sans', system-ui, sans-serif`. Sans `title`, les titres suivent le texte.
- Un jeton `font-sans` ou `font-mono` de `light` ou `dark` passe devant.
- `fonts` déclare chaque police du .zip, une ligne par graisse et par style : `{ "family": "Exemple Sans", "file": "fonts/exemple-400.woff2", "weight": 400, "style": "normal", "unicodeRange": "U+0000-00FF" }`.
  - `weight` va de 100 à 900 par centaine, `style` vaut `normal` ou `italic`, et `unicodeRange` est facultatif.
  - Les fichiers sont en `.woff2` (conseillé), `.woff`, `.ttf` ou `.otf`. Leur nom n'a que des lettres, des chiffres et `. _ - /`.
- Vous pouvez joindre la licence des polices dans un `.txt`. Il reste dans le .zip et n'est jamais servi.
- **Portail client** : il reprend les polices du thème par défaut, dans la limite de 24 polices, 512 Ko chacune et 2 Mo en tout. Une police refusée est remplacée par celle de secours.
- **Mails** : ils gardent les polices du système.

### Ce qui fait refuser un .zip {#controles}

- Le .zip ou un de ses fichiers est trop lourd, ou il contient plus de 30 fichiers.
- Un chemin remonte dans les dossiers.
- Une image ou une police n'est pas du type annoncé : {app} lit son entête.
- Une famille déclarée dans `fonts` contient un guillemet ou une ponctuation CSS.
- Un SVG contient un script, un événement, un objet étranger ou un lien externe, même un lien `javascript:` écrit en entités XML (`&#106;…`).
