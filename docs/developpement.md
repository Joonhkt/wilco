# Développement

Cette page s'adresse à ceux qui modifient le code de wilco. Un faux Proxmox et de faux services remplacent les vrais : vous pouvez tout essayer sans risque, et sans rien d'autre qu'un poste de travail.

## En résumé {#en-resume}

- **[Lancer en local](#lancer-en-local)** : compiler, lancer, migrer la base et tester.
- **[Règles d'architecture](#regles-darchitecture)** : écrire du code qui passe les tests de garde.
- **[Jobs](#jobs-et-sous-taches)** : enchaîner des opérations et suivre leur avancée.
- **[Documentation](#documentation)** : ajouter ou modifier une page de l'aide.
- **[Menus](#menus-et-palette) et [habillage](#habillage)** : déclarer un écran et lui donner le bon style.
- **[Faux Proxmox](#faux-proxmox-maintenance-dun-nud)** : simuler une maintenance, une lenteur ou un incident Ceph.
- **[Faux services](#faux-services-fakepve_modeservices)** : tester la messagerie, le SSO, Semaphore et les autres intégrations.

## Les étapes {#etapes}

Ces étapes mènent d'un poste vide à une application qui tourne, avec ses tests. Aucun Proxmox n'est nécessaire.

1. Installez le SDK .NET 10 et PostgreSQL (`localhost:5433`, base `wilco`, utilisateur `wilco`, `trust`).
2. Compilez : `dotnet build Wilco.slnx` (aucun warning toléré).
3. Lancez le faux Proxmox : `dotnet run --project Wilco.FakePve` (http://localhost:8006).
4. Lancez l'API : `dotnet run --project Wilco.Api --launch-profile http` (http://localhost:5078, `/swagger`).
5. Lancez l'interface : `dotnet run --project Wilco.Web --launch-profile http`, puis ouvrez http://localhost:5222 (connexion Dev, rôle DevOps).
6. Testez : `dotnet test Wilco.slnx` (une base jetable par test, supprimée à la fin).

## Bon à savoir {#bon-a-savoir}

- Ne pointez jamais l'application sur un vrai datacenter en développement : utilisez le faux Proxmox.
- L'aide lit `docs/` directement : relisez la page, sans recompiler.
- Une nouvelle table demande un fichier partiel et une migration ([Lancer en local](#lancer-en-local)).

## Projets

La solution est découpée en projets, chacun avec un rôle. Ce tableau vous dit où chercher et où ajouter votre code.

| Projet | Rôle |
|---|---|
| `Entities` | Partagé : DTO, `ApiResponse<T>`, rôles, validateurs, `Messages.resx`, cœurs purs. |
| `Wilco.Api` | API REST, SignalR, relais de console : clients Proxmox, armement, tâches, audit, PostgreSQL (EF Core). |
| `Wilco.Web` | Interface Blazor Server ([habillage](#habillage)). |
| `Wilco.FakePve` | Faux Proxmox VE (console comprise), faux PBS (`FAKEPVE_MODE=pbs`), faux services (`FAKEPVE_MODE=services`). |
| `Wilco.Demo` | Code de la démo seule : faux Docker (`SimulatedDockerShell`), générateur des données (`DemoSeeder`). Hors de l'image de production. |
| `Wilco.Api.Tests` | NUnit + NSubstitute : cœurs purs, intégration contre le faux Proxmox. |

## Lancer en local {#lancer-en-local}

Voici le détail derrière les étapes : les commandes, la base, les migrations, les tests et le paquet de la démo.

```sh
dotnet build Wilco.slnx      # 0 warning toléré
dotnet test Wilco.slnx

dotnet run --project Wilco.FakePve                       # faux Proxmox, http://localhost:8006
FAKEPVE_MODE=services dotnet run --project Wilco.FakePve # faux services, http://localhost:8090, SMTP 2525
dotnet run --project Wilco.Api --launch-profile http     # API, http://localhost:5078 (/swagger)
dotnet run --project Wilco.Web --launch-profile http         # interface, http://localhost:5222
```

- **Base** : par défaut, `Host=localhost;Port=5433;Database=wilco;Username=wilco`, en `trust`. Pour une autre, réglez `ConnectionStrings__Wilco`, et `WILCO_TEST_POSTGRES` pour les tests.
- **Outils PostgreSQL** : les tests de sauvegarde et de restauration lancent `pg_dump`, `pg_restore`, `psql` et `createdb` (paquet client de PostgreSQL, même version que la base ou plus récente). Sans eux, ils ne sont pas joués et disent lequel manque.
- **Nouvelle table** : créez un fichier partiel `Data/WilcoDbContext.<Fonctionnalité>.cs`, sur le modèle de `WilcoDbContext.Sante.cs`. Il contient le `DbSet`, la ligne `internal sealed class …Row` et son `IEntityTypeConfiguration<…Row>`.
- **Migration** : `dotnet tool restore && dotnet ef migrations add <Nom> -p Wilco.Api -o Data/Migrations`. Faites-en une par changement, et ne la modifiez jamais après déploiement.
- **Bases des tests** : une base modèle (`wilco_tpl_<pid>`) est migrée une fois par exécution, copiée par chaque fabrique, puis supprimée à la fin.
- **Tests en parallèle** : quatre classes au plus tournent à la fois (`TestRun.cs`), et une classe `[NonParallelizable]` tourne seule. Pour tout passer en séquentiel : `dotnet test Wilco.slnx -- NUnit.NumberOfTestWorkers=0`.
- **Démo** : son image (`target: demo`) ajoute `Wilco.Demo.dll` et `demo/wilco-demo.zip`, importé au premier démarrage sur une base vide. Après un changement des données de démo, refaites ce paquet : `dotnet test Wilco.Api.Tests --filter Name~GenerateDemoPackage`.

## Règles d'architecture {#regles-darchitecture}

Ces règles protègent la production et gardent le code cohérent. La plupart sont vérifiées par un test, cité quand il existe.

### Écrire vers Proxmox {#regles-proxmox}

- **Toute écriture vers Proxmox passe par `ProxmoxClient.SendAsync`**, qui porte le veto d'armement.
- Il y a trois exceptions, par `IProxmoxHttpHandlerFactory.ConnectWebSocketAsync`, avec la session d'un POST passé par le veto :
  - la console (`Hubs/ConsoleRelay`, après `vncproxy`) ;
  - le shell d'un nœud (`Hubs/NodeShellRelay`, après `termproxy` sans commande) ;
  - la mise à jour d'un nœud (`NodeUpgradeRunner`, après `termproxy` `cmd=upgrade`).
- La bascule vers l'URL de secours se fait dans `SendAsync` (cœur `EntryFailover`), sous le veto. Une modification n'est rejouée que si elle n'est pas partie. Tests : `ApiFactory.Network`.
- Les opérations sur les VM passent par `GuestOperationsService.ExecuteAsync`, qui audite les succès et les échecs et suit la tâche.
- Pour armer, appelez `POST …/arming/challenge` puis `POST …/arming`. Le composant est `ArmingCodePrompt`, la règle `Entities.Validation.ArmingCode`. Tests : `ArmingHttp` (`ArmAsync`, `ArmPbsAsync`, `ArmLaboAsync`).
- Une seule maintenance de nœud à la fois par datacenter (`MaintenancePlanner.ConcurrencyCheck`, 409).

### Réglages, secrets et périmètre {#regles-reglages}

- **Rien en dur** : un délai, un seuil ou une limite est un paramètre de `Entities/Settings/*Settings.cs`, lu par `ISettingsService` ou `PublicSettingsState`. Seules les bornes de validation et les formats restent des constantes.
- Marquez le paramètre `Public` si l'interface le lit, `RequiresRestart` s'il n'est lu qu'au démarrage. Ajoutez sa ligne dans `docs/parametres.md` (`SettingsDocsTests`).
- Le secret d'un jeton ne part que vers l'adresse enregistrée (`ProxmoxValidator.StoredSecretDestination`). La configuration d'un datacenter n'est rendue qu'à la fonction « Datacenters et PBS » (`DatacenterService.ForReader`).
- Une lecture « de tout le parc » est ramenée au périmètre de l'appelant (`HealthService.VisibleTargetsAsync`, `IInfraScope.SeesJob`).

### Interface et code {#regles-interface}

- Une modification s'ouvre dans une seule fenêtre (`OperationTargetCard`, `GuestActionRunner.Run*InFormAsync`), jamais avec une confirmation par-dessus (`OneWindowPerActionTests`).
- En « voir comme », les boutons sont grisés ou masqués (`AccessState`) et l'API refuse (`ViewAsGuard`).
- Une liste n'est jamais un `<select>`, mais un `MultiSelect` (vide : pas de filtre) ou un `SingleSelect` (`Shared/Components/Select`, `SelectOption<T>`, `SelectionRules`). Le filtre d'API prend des valeurs répétées (`FilterValues.Merge`).
- Ne mettez jamais de liste dans un `<label>` : posez un `<label for>` à côté, ou un `AriaLabel`.
- Tout nouveau calcul est un cœur pur testé. Tout nouveau point d'API Proxmox est ajouté au faux Proxmox, au format réel.
- `INotificationService` ne lève jamais. Chaque tentative va au journal (`Sent`, `Failed`, `Disabled`), bornée par `notifications.delai`. Les liens relatifs deviennent absolus avec `Notifications:PublicUrl`.

## Jobs et sous-tâches

Un job enchaîne des opérations auditées et montre leur avancée. Voici comment en lancer un, le découper en phases et y attendre une action humaine.

- **Lancer un job** : `IJobRunner.StartAsync(outil, titre, datacenter, personne, étapes, parallélisme, origine)`. Chaque `JobStep` est une opération auditée qui rend un UPID, et `origine` est la page de lancement (`JobRules.SafeOrigin`).
- **Sous-tâches** : `StartPhasesAsync(…, IReadOnlyList<JobPhase>, origine)`. Chaque phase calcule ses étapes à son démarrage (parallélisme, `Blocking`). Le cœur `JobPhases` gère l'enchaînement.
- **Pendant une étape**, `JobStepContext` donne `ReportAsync`, `AppendOutputAsync` (`GET /api/jobs/{id}/steps/{n}/output`), `Warn` et `Closing` (étape de bilan).
- **Action manuelle** : utilisez `JobManualActionRequiredException` ou `JobStep.ManualAction`. Le job reprend par `POST /api/jobs/{id}/steps/{n}/manual`.
- **Affichage** : les UPID sont rattachés au job (`ITaskTracker.AttachJobAsync`, `TaskDto.JobId`, `TaskTrayGroups`). Voyez `TaskDisplay`, `TaskTargets`, `TaskTimeline`, `JobRules.StepTask`, et `TaskLogSession` pour le journal.

## Documentation

L'aide de l'application est faite des fichiers de `docs/`. Cette section explique comment ajouter une page, écrire ses liens et tenir la version anglaise.

- **Nouvelle page** : créez `docs/<page>.md`, dont le premier `#` est le titre, puis son lien dans une section de `docs/README.md` (`DocsRepositoryTests`).
- **Sommaire** : `docs/README.md` range les pages en `## Infrastructure`, `## Labo`, `## Clients` et `## Commun`. La première page de chaque espace est son accueil, et un `### Sous-titre` groupe les suivantes (`DocsSections`).
- **Tuiles** : le texte du lien est le libellé, le texte après « — » la description, et l'icône vient de `HelpIcons` (`DocsSummaryTests`).
- **« Par où commencer »** est la liste numérotée de `docs/espace-*.md`. Le premier **gras** est le libellé, le premier lien la cible (`DocsStart`).
- **Liens** : écrivez-les comme sur GitLab (`sante.md`, `images/x.png`). `DocsAnchorsTests` les vérifie.
- **Ancres** : les ancres automatiques ne gardent que l'ASCII (« nœud » donne « nud »). Donnez à ces titres une ancre explicite : `## Fiche d'un nœud {#fiche-dun-noeud}`.
- `parametres.md` et `droits.md` sont vérifiés contre le code (`SettingsDocsTests`, `RightsDocsTests`).
- **Aide en anglais** : chaque page a sa jumelle `docs/en/<page>.md`, à modifier en même temps (`EnglishDocsRepositoryTests`). Un titre traduit garde l'ancre française (`## Health {#sante}`), et les images sont en `../images/x.png`. Sans page anglaise, l'aide montre le français (`DocsLanguage`).
- **Captures** : prenez-les sur la démo.

## Menus et palette

Une page n'existe pour l'utilisateur que si un menu y mène. Voici où la déclarer.

- **Nouvelle page** : ajoutez une entrée dans `Sidebar.razor` et dans `PaletteCatalog.Pages`, avec son ensemble de rôles. Une page d'admin d'espace prend `Manage`, qui la cache en « voir comme ».
- **Page d'administration** : ajoutez une entrée dans `AdministrationMenu.Groups` et `@layout AdministrationLayout`. Le menu, le bouton, le fil d'Ariane et la palette suivent (`AdministrationPagesRepositoryTests`).
- La barre latérale, la palette et l'aide filtrent par `UiAccess` : un lien ne mène jamais à une page refusée.
- Le fil d'Ariane est `Breadcrumb.razor` (`Prefix` pour les sous-pages). Une adresse inconnue mène à `/not-found`, une erreur à `/Error`.

## Habillage

Cette section rassemble les règles visuelles : feuilles de style, couleurs, boutons et tailles. Suivez-les pour qu'un nouvel écran ressemble aux autres.

- **Feuilles**, dans l'ordre : `theme.css` (jetons), `proxmox.css` (socle commun, puis composants de wilco, ajouts en fin, CRLF), les `*.razor.css`, puis **`skin.css`**. Cette dernière surcharge tout, connexion et page d'erreur comprises.
- **Logo** : `wwwroot/logo.svg`, et `logo-grand.svg` dès 128 px. S'il change, régénérez `favicon.png` (32 px) et `apple-touch-icon.png` (180 px).
- **Police** : celle du thème (jeton `font-sans`). Sans thème, ce sont les polices système (Segoe UI et ses replis), sans police hébergée. La base est `html { font-size: 93.75% }`, et les tailles sont en rem.
- **Couleurs** : n'employez que des jetons. `skin.css` se sert de ceux de `theme.css` (accent `#BF551C`, marine `#0E1A2B`, fond `#EDEFF2`) et en ajoute, en clair et en sombre : `--primary-*`, `--tab-active-*`, `--selected-*`, `--btn-*`, `--sidebar-active-*`, `--tile-number`. La barre latérale est marine, et le contraste est AA.
- **Sélection** : elle n'est jamais soulignée. Elle a un fond orange léger arrondi (7 px), une graisse de 600 et un texte orange (`--selected-tracking` évite le décalage). Seuls les liens du texte se soulignent au survol.

### Boutons {#boutons}

`ButtonIconsTests` (`Support/ButtonMarkup.cs`) vérifie ces règles sur tout le markup.

- Un bouton a une petite icône Bootstrap Icons devant son libellé, jamais de « + ». Seuls les liens dans le texte (`btn-link`) n'ont pas d'icône.
- Un **bouton de commande** (`btn-cmd`) garde l'icône de `Entities/Services/CommandIcons.cs`, la même partout.
- Un lien vers une autre page prend `bi-arrow-right`, ou `bi-arrow-up-right` vers Proxmox ou PBS.
- Un bouton d'icône seule prend `btn-icon` et un `title`.

| Bouton | Hauteur | Hauteur réduite |
|---|---|---|
| À texte | 40 px (`--btn-h`) | 34 px (`--btn-h-sm`) : `btn-sm`, tableaux |
| D'icône seule, et pieds de fenêtre | 34 px (`--btn-icon-h`) | 30 px (`--btn-icon-h-sm`) |

## Faux Proxmox : maintenance d'un nœud {#faux-proxmox-maintenance-dun-nud}

Le faux Proxmox simule les pannes et les maintenances au format réel. Vous trouverez ici ce qu'il sait jouer et la variable qui déclenche chaque situation.

- **Redémarrage** (`POST /nodes/{nœud}/status`, `command=reboot`, `Sys.PowerMgmt`) : les VM s'arrêtent et le nœud reste hors ligne quatre tâches. Il revient avec un uptime à zéro, le dernier noyau et les VM `onboot=1` relancées. Pendant l'arrêt, ses OSD Ceph sont absents (PG `undersized`, 595 relayés).
- **Arrêt** (`command=shutdown`) : le nœud reste hors ligne jusqu'à `FakePveState.PowerOn` (tests) ou `FAKEPVE_POWERON_SECONDS` (démo).
- **Maintenance HA** : `FakePveState.SetHaMaintenance(nœud, oui/non)`, lue par `cluster/ha/status/current`. Au départ : `HaMaintenanceNodes`.
- **Flags Ceph** : `PUT /cluster/ceph/flags/{flag}` (`Sys.Modify` sur `/`).
- **Mise à jour par la console** (`POST /nodes/{nœud}/termproxy`, `cmd=upgrade`, `Sys.Console`) : la session `/nodes/{nœud}/vncwebsocket` donne la sortie d'apt, « [Y/n] », puis « starting shell ». Les refus sont des 403 « realm != pam » ou « user != root@pam ».
- **Écart avec Proxmox** : le faux accepte cette mise à jour pour un jeton `root@pam!…` (`FAKEPVE_TOKEN_ID`), afin de tester `NodeUpgradeRunner`. L'assistant ne propose jamais ce mode avec un jeton.

| Variable | Effet |
|---|---|
| `FAKEPVE_CEPH_FLAGS` | Flags de départ : `noout` par défaut, `-` pour aucun. |
| `FAKEPVE_CEPH_RECOVERY_MINUTES` | Durée de la reprise Ceph (10). |
| `FAKEPVE_UPGRADE_PROMPT=1` | Pose une question de configuration : action manuelle. |
| `FAKEPVE_DENY` | Privilèges retirés. Sans `Sys.Audit` : 403 et nœuds sans statistiques. Sans `Pool.Audit` : `GET /pools` vide, sans erreur. Sans `VM.Config.Cloudinit` : 403 sur cloud-init. |
| `FAKEPVE_PING_LATENCY_MS`, `FAKEPVE_PING_LOSS_PERCENT`, `FAKEPVE_CLOCK_SKEW_SECONDS` | Pastilles de connexion. Tests : `FakeNetwork` d'`ApiFactory` (`Slow`, `SkewClock`, `Kill`, `Revive`, `Tamper`). |
| `FAKEPVE_LATENCY_MS` | Datacenter lent : chaque requête, lecture ou écriture, attend ce délai. |
| `FAKEPVE_CEPH_INCIDENT` | Incident Ceph de la démo, `recover` ou `worsen`, au premier `noout`. |
| `FAKEPVE_CEPH_INCIDENT_SECONDS` | Pas de cet incident (60). |

- **Datacenter lent** : au-delà du paramètre « Délai d'un datacenter avant de le dire lent », l'accueil, l'Inventaire, les rapports et le MCP le disent « lent, non lu ».
- **Incident Ceph** : `ceph/status` et l'arbre des OSD sont dégradés au format réel. Les OSD sont down ou out, avec les alertes `OSD_DOWN`, `PG_DEGRADED`, `PG_AVAILABILITY`, `OBJECT_MISPLACED` et `OBJECT_UNFOUND`.
- **Incident Ceph dans les tests** : `FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown)`, ou `TwoOsdsDown`, `HostLost`, `Recovering`, puis `SetCephIncident()` pour finir.

## Faux services (`FAKEPVE_MODE=services`) {#faux-services-fakepve_modeservices}

Dans ce mode, un seul conteneur joue tous les services auxquels wilco se branche. Le tableau donne le chemin de chacun, et la suite décrit l'annuaire et le cluster des clients.

| Chemin | Faux service |
|---|---|
| `POST /odoo/jsonrpc`, `GET /odoo/tickets` | Odoo : `common.version`, `common.login` (`FAKEPVE_ODOO_DB`, `FAKEPVE_ODOO_LOGIN`, `FAKEPVE_ODOO_KEY`), `helpdesk.ticket` (`create`, `fields_get`) ; tickets créés. |
| `POST /teams/webhook`, `GET /teams/messages` | Webhook « Workflows » : carte adaptative acceptée (202), le reste refusé (400) ; messages reçus. |
| `GET /mail/messages` | Mails reçus (SMTP `FAKEPVE_SMTP_PORT`, 2525 ; compte exigé si `FAKEPVE_SMTP_USER`). |
| `/semaphore/api/…` | Semaphore 2.10 (`FAKEPVE_SEMAPHORE_TOKEN`) : projets, templates, questionnaires, environnements (400 `inUse`), tâches ; une ligne de journal par pas (`FAKEPVE_SEMAPHORE_STEP_MS`, 700 ms). |
| `/guacamole/api/…`, `GET /guacamole/` | Guacamole 1.5 (`FAKEPVE_GUACAMOLE_USER`, `FAKEPVE_GUACAMOLE_PASSWORD`) : connexions, groupes (dont « Labo »), permissions ; page des liens `#/client/…`. Tests : `FakeGuacamoleState`. |
| `/kuma/api/status-page/…` | Page de statut `clients` d'Uptime Kuma (page inconnue : 404). |
| `/pfsense`, `/stormshield`, `/strongswan`, `/unifi` | Faux pare-feu (Stormshield : compte `wilco-ro`, strongSwan en SSH joué par `Wilco__DemoNetwork__FirewallShellUrl`) et faux contrôleur UniFi ; accès et tunnels de démo posés au premier démarrage (`Wilco__DemoNetwork__…`). |
| `/oidc/…` | Fournisseur OpenID « SSO Example » (`FAKEPVE_OIDC_CLIENT_ID`, `FAKEPVE_OIDC_SECRET`, `FAKEPVE_OIDC_ISSUER`, `FAKEPVE_OIDC_BROWSER_URL`, `FAKEPVE_OIDC_SIGNING_KEY`) : découverte, page de choix d'un compte, code (PKCE S256), jetons RS256 avec `groups`, JWKS, userinfo, `client_credentials`. Personnes : `FakeDirectoryPerson.All`. |

Dans les tests, `FakeServicesApp.Build` les lance en mémoire. Les clients HTTP `teams`, `odoo`, `semaphore`, `guacamole` et `uptimekuma` y sont redirigés (`ApiFactory.FakeServices`), avec le SMTP sur un port libre.

### Faux annuaire {#faux-annuaire}

- C'est un OpenLDAP Alpine (`Wilco.FakePve/FakeLdap`), dans le conteneur `fake-ldap` du profil `demo-connexion`, en LDAPS et StartTLS.
- `annuaire.ldif` remplit `dc=example,dc=local` avec les mêmes personnes et groupes que le SSO (`FakeOpenIdTests` le vérifie). Le compte de lecture est `cn=wilco-lecture,ou=services,…`.
- Il crée l'autorité « Example Demo CA » et les certificats du volume `demo-certs` (annuaire, `sso.example.com:8443`, clé des jetons). L'API lui fait confiance par `SSL_CERT_FILE`.
- `SignInDemoSeeder` (`Wilco:DemoSignIn`) règle Paramètres › Sécurité et relie DevOps, Opérateurs Proxmox et Prestataires.

### Faux cluster des clients {#faux-cluster-des-clients}

- Avec `FAKEPVE_SEED=3` (conteneur `fake-pve-metz`), chaque client, de `acme` à `fjord`, a son pool : un serveur d'application, MariaDB et parfois un serveur web (tags `client;<code>;app|mariadb|web`). Des écarts sont voulus.
- Les templates sont `tpl-win2022-app` (9100) et `tpl-debian12-mariadb` (9101). Un template verrouillé ne se clone pas (`FakePveState.SetLock`).
- Tests : `ApiFactory.InitializeFakeMetzAsync()`.

### Faux Semaphore {#faux-semaphore}

Il joue les templates des clients et tient un **registre vivant** (`FakeMetzRegistry`, partagé avec Uptime Kuma). Avec une cible Proxmox, déploiement et destruction agissent sur le faux Proxmox (`FakeMetzProvisioner`), une tâche Ansible par étape. Sans cible, seul le journal est écrit.

- **Cible** : `FAKEPVE_SEMAPHORE_PVE_URL`, `FAKEPVE_SEMAPHORE_PVE_TOKEN`, `FAKEPVE_SEMAPHORE_PVE_SECRET` ; dans la démo, `DEMO_SEMAPHORE_PVE_URL`.
- *Déployer un client* appelle `POST /pools`, puis par VM `clone`, `PUT …/config` (tags, VLAN, taille) et `status/start`. Le client entre au registre et dans Uptime Kuma.
- *Détruire l'environnement* arrête chaque VM, la supprime par `DELETE` (`purge=1`), puis supprime le pool.
- Un appel refusé écrit la ligne `fatal` et le PLAY RECAP : la tâche échoue, et ce qui est fait reste fait.
- Tests : `WithFakeSemaphorePve`, `ConnectFakeSemaphore`, `ClientsOperationsIntegrationTests`, `FakeMetzProvisioningIntegrationTests`, `ClientsRepriseIntegrationTests`.

### Réponse inattendue {#reponse-inattendue}

`FakePveState.MalformBackupListings(true)` rend `{"data":{"x":1}}` pour les sauvegardes. L'API répond alors 502 « Réponse illisible ».
