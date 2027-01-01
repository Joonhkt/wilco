# Modèles d'application {#modeles-applications}

Un modèle permet d'installer une application dans une VM Linux sans donner de commande à celui qui la lance. Vous l'écrivez une fois : d'où vient l'application, comment elle s'installe, et ce que le lanceur peut choisir (version, port…). {app} l'installe ensuite par l'agent QEMU, toujours dans la VM et jamais sur le nœud.

## En résumé {#en-resume}

- **[Écrire un modèle](#ecrire)** : préparer une installation, et choisir qui peut la lancer et où.
- **[Protéger la ligne d'installation](#regles-de-l-auteur)** : écrire un modèle dont personne ne peut détourner les paramètres.
- **[Installer une application](#installer)** : choisir un modèle, donner ses valeurs et suivre le job.
- **[Passer par Claude](#mcp)** : lancer une installation par MCP, avec un armement.
- **[Régler les limites](#reglages)** : fixer la taille des fichiers, la durée du lien et l'usage du http.

## Écrire un modèle {#ecrire}

Cette partie s'adresse à celui qui prépare les installations. Il faut la fonction **Gérer les modèles d'application** (Admin infra par défaut). Une clé d'API ou MCP ne peut jamais écrire un modèle.

1. Ouvrez **Outils › Modèles d'application**, puis **Nouveau modèle**.
2. Donnez un nom et une clé (`application-web` : minuscules, chiffres, tirets).
3. Choisissez la **source** :
   - **Ligne de commande** est jouée dans le dossier de travail (`git clone …`, `curl … -o …`).
   - **Fichier à télécharger** demande une URL `https` et, de préférence, son SHA-256. Sans lui, la carte dit « non vérifié ». L'URL ne contient ni compte ni mot de passe : passez par un paramètre secret.
   - **Fichier sur le serveur** s'envoie une fois dans {app} (1 Gio au plus par défaut). La VM le récupère par un **lien à usage unique**, puis contrôle son SHA-256.
4. Écrivez la ligne d'**installation**. `{{fichier}}` désigne le fichier téléchargé, et `{{version}}` ou `{{port}}` un paramètre déclaré.
5. Déclarez les paramètres, 8 au plus : version, port, domaine, entier, choix, texte (avec son expression) ou secret.
6. Choisissez **Qui** peut lancer (tout le monde, des groupes, des personnes) et **Où** : les environnements du labo, ceux-ci et les datacenters de test, ou toutes les VM.

- Une source `curl … | sh` ou une URL sans SHA-256 donne la main sur la VM au site qui la sert : épinglez la version.
- Un **secret** se saisit dans l'éditeur. Il est chiffré, jamais relu, et jamais montré au lanceur. Si vous changez la source ou la commande d'installation, ressaisissez-le : l'ancien est oublié.
- Les « environnements du labo » sont les VM créées par l'espace Labo, quel que soit le nom du datacenter.
- Chaque enregistrement monte la révision du modèle et il est audité.

### Protéger la ligne d'installation {#regles-de-l-auteur}

{app} passe chaque valeur par une variable du shell en lecture seule : `{{port}}` devient `"${WILCO_P_PORT}"`. La valeur n'est donc jamais lue comme une commande. L'enregistrement refuse les écritures qui casseraient cette protection :

| Refusé à l'enregistrement | À écrire à la place |
|---|---|
| Un paramètre entre quotes ou après une barre oblique inverse | `{{x}}` seul |
| `${{x}}` | `{{x}}` seul |
| Un paramètre dans un calcul : `$(( ))`, `(( ))`, `[[ ]]`, `let`, `declare -i`, `${x:n}` ou un indice `a[ ]` | Une commande, par exemple `test {{n}} -gt 0` |

Ce que l'enregistrement ne peut pas voir reste à votre charge :

- **N'utilisez jamais un paramètre dans un calcul du shell**, même par une variable intermédiaire (`k={{x}}; echo $((k))`). Bash pourrait y lire une autre variable, par exemple un secret.
- N'utilisez pas un paramètre comme nom de variable (`printf -v {{x}}`, `read {{x}}`) : le lanceur choisirait la variable écrite.
- `eval`, `trap`, `sh -c` et `${v@P}` relisent la valeur comme du code. Évitez-les avec un paramètre.
- Un secret peut contenir `$`. Ne le placez ni dans un calcul, ni dans un nom de variable.

## Installer une application {#installer}

Vous choisissez ici un modèle et ses valeurs, sans voir ni écrire de commande. La VM doit être allumée et son agent QEMU doit répondre.

1. Ouvrez la fiche de la VM, puis **⋯** › **Installer une application**. Vous pouvez aussi passer par **Outils › Modèles d'application › Installer** et choisir la VM.
2. Choisissez le modèle et ses valeurs.
3. Cliquez **Installer**. Un job joue quatre étapes : **Contrôles**, **Source**, **Installation**, **Nettoyage**.

- La première étape en échec arrête la suite, mais le nettoyage du dossier de travail est toujours fait.
- La VM doit avoir `curl` ou `wget`, et `sha256sum`.
- La sortie de chaque étape se lit dans le job. Les secrets y sont masqués, comme dans l'audit. Un morceau de secret d'au moins 4 caractères est masqué aussi, même dans un mot ordinaire.

### Les valeurs acceptées {#valeurs}

- Une valeur contient des lettres sans accent, des chiffres, des espaces et `. _ : / @ % + = , ~ - ? & # !`. Les autres caractères sont refusés, tout comme le nom `_` seul et le texte `WILCO_P_`. Un choix qui en contient est refusé dès l'enregistrement du modèle.
- `[` et `]` ne sont acceptés qu'autour d'une adresse IPv6, comme `https://[2001:db8::1]:8443/app.tgz`.
- Un entier ne contient que des chiffres, avec un signe moins éventuel.

### Qui peut lancer {#qui-peut-lancer}

- **Qui** contient le nom exact d'un groupe de la page Droits, ou le nom de connexion d'une personne (souvent son adresse mail pour OpenID ou l'annuaire), séparés par des virgules. Un nom inconnu n'ouvre le modèle à personne.
- Sur **son environnement du labo**, une personne lance tout modèle « Environnements du labo » qui lui est ouvert, sans autre droit.
- Ailleurs, le modèle doit lui être ouvert et être permis à cet endroit. Il lui faut aussi la fonction **Installer une application** sur la VM.
- En production, l'armement est demandé.

## Par Claude (MCP) {#mcp}

Un assistant peut lister les modèles (`list_app_templates`) et en installer un (`install_app_template`). La clé doit avoir le droit **Applications (modèles)**, à cocher exprès, et chaque modèle demande un armement.

### Avec l'armement par passkey {#avec-passkey}

Si le réglage « Armement de la prod par passkey » est activé, l'installation ne passe plus par MCP. Elle est aussi refusée sur un datacenter de test. En production, elle se fait dans l'interface :

1. Cliquez **Préparer** : {app} montre chaque commande exacte, avec les secrets et le lien masqués.
2. Signez avec votre passkey ces commandes et la VM visée.
3. Cliquez **Installer** : le plan signé est joué tel quel.

- Le plan ne sert qu'une fois et ne dure pas plus que le lien de téléchargement. Préparez-le de nouveau si le modèle, la VM ou vos droits ont changé.
- Avec un secret, les lignes commencent par `: ••••;`. C'est un texte au hasard, sans effet dans la VM, qui empêche de deviner le secret à partir de la signature.

## Réglages {#reglages}

Trois [paramètres](parametres.md) fixent les limites des modèles. La durée et la sortie de chaque étape suivent les réglages de la commande dans une VM.

| Paramètre | Défaut | Effet |
|---|---|---|
| `operations.applications.fichier-max` | 1024 Mio | Taille maximale d'un fichier envoyé sur le serveur. |
| `operations.applications.http-permis` | Non | Permet une URL en http. Le SHA-256 est alors obligatoire. |
| `operations.applications.lien-duree` | 15 min | Durée du lien à usage unique. |

Pour commencer, vous pouvez écrire un modèle pour nginx (`apt-get install -y nginx`), Docker Engine (script officiel épinglé) ou Node exporter (archive GitHub avec son SHA-256).
