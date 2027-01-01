# Development {#developpement}

This page is for people who change the code of wilco. A fake Proxmox and fake services replace the real ones: you can try everything without risk, with nothing more than a workstation.

## At a glance {#en-resume}

- **[Running locally](#lancer-en-local)**: build, run, migrate the database and test.
- **[Architecture rules](#regles-darchitecture)**: write code that passes the guard tests.
- **[Jobs](#jobs-et-sous-taches)**: chain operations and follow their progress.
- **[Documentation](#documentation)**: add or change a help page.
- **[Menus](#menus-et-palette) and [look and feel](#habillage)**: declare a screen and give it the right style.
- **[Fake Proxmox](#faux-proxmox-maintenance-dun-nud)**: simulate a maintenance, a slowdown or a Ceph incident.
- **[Fake services](#faux-services-fakepve_modeservices)**: test mail, SSO, Semaphore and the other integrations.

## The steps {#etapes}

These steps take you from an empty workstation to a running application, with its tests. No Proxmox is needed.

1. Install the .NET 10 SDK and PostgreSQL (`localhost:5433`, database `wilco`, user `wilco`, `trust`).
2. Build: `dotnet build Wilco.slnx` (no warning tolerated).
3. Start the fake Proxmox: `dotnet run --project Wilco.FakePve` (http://localhost:8006).
4. Start the API: `dotnet run --project Wilco.Api --launch-profile http` (http://localhost:5078, `/swagger`).
5. Start the interface: `dotnet run --project Wilco.Web --launch-profile http`, then open http://localhost:5222 (Dev sign-in, DevOps role).
6. Test: `dotnet test Wilco.slnx` (one throwaway database per test, dropped at the end).

## Good to know {#bon-a-savoir}

- Never point the application at a real datacenter during development: use the fake Proxmox.
- The help reads `docs/` directly: reload the page, no rebuild.
- A new table needs a partial file and a migration ([Running locally](#lancer-en-local)).

## Projects {#projets}

The solution is split into projects, each with its role. This table tells you where to look and where to add your code.

| Project | Role |
|---|---|
| `Entities` | Shared: DTOs, `ApiResponse<T>`, roles, validators, `Messages.resx`, pure cores. |
| `Wilco.Api` | REST API, SignalR, console relay: Proxmox clients, arming, tasks, audit, PostgreSQL (EF Core). |
| `Wilco.Web` | Blazor Server interface ([look and feel](#habillage)). |
| `Wilco.FakePve` | Fake Proxmox VE (console included), fake PBS (`FAKEPVE_MODE=pbs`), fake services (`FAKEPVE_MODE=services`). |
| `Wilco.Demo` | Demo-only code: fake Docker (`SimulatedDockerShell`), data generator (`DemoSeeder`). Not in the production image. |
| `Wilco.Api.Tests` | NUnit + NSubstitute: pure cores, integration against the fake Proxmox. |

## Running locally {#lancer-en-local}

Here are the details behind the steps: the commands, the database, the migrations, the tests and the demo package.

```sh
dotnet build Wilco.slnx      # 0 warnings tolerated
dotnet test Wilco.slnx

dotnet run --project Wilco.FakePve                       # fake Proxmox, http://localhost:8006
FAKEPVE_MODE=services dotnet run --project Wilco.FakePve # fake services, http://localhost:8090, SMTP 2525
dotnet run --project Wilco.Api --launch-profile http     # API, http://localhost:5078 (/swagger)
dotnet run --project Wilco.Web --launch-profile http         # interface, http://localhost:5222
```

- **Database**: by default, `Host=localhost;Port=5433;Database=wilco;Username=wilco`, in `trust`. For another one, set `ConnectionStrings__Wilco`, and `WILCO_TEST_POSTGRES` for the tests.
- **PostgreSQL tools**: the backup and restore tests run `pg_dump`, `pg_restore`, `psql` and `createdb` (client package of PostgreSQL, same version as the database or newer). Without them, they are not played and say which one is missing.
- **New table**: create a partial file `Data/WilcoDbContext.<Feature>.cs`, modelled on `WilcoDbContext.Sante.cs`. It holds the `DbSet`, the `internal sealed class …Row` line and its `IEntityTypeConfiguration<…Row>`.
- **Migration**: `dotnet tool restore && dotnet ef migrations add <Name> -p Wilco.Api -o Data/Migrations`. Make one per change, and never modify it after deployment.
- **Test databases**: a template database (`wilco_tpl_<pid>`) is migrated once per run, copied by each factory, then deleted at the end.
- **Parallel tests**: at most four classes run at a time (`TestRun.cs`), and a `[NonParallelizable]` class runs alone. To run everything sequentially: `dotnet test Wilco.slnx -- NUnit.NumberOfTestWorkers=0`.
- **Demo**: its image (`target: demo`) adds `Wilco.Demo.dll` and `demo/wilco-demo.zip`, imported on first start on an empty database. After a change of the demo data, rebuild this package: `dotnet test Wilco.Api.Tests --filter Name~GenerateDemoPackage`.

## Architecture rules {#regles-darchitecture}

These rules protect production and keep the code consistent. Most are checked by a test, named when there is one.

### Writing to Proxmox {#regles-proxmox}

- **Every write to Proxmox goes through `ProxmoxClient.SendAsync`**, which carries the arming veto.
- There are three exceptions, through `IProxmoxHttpHandlerFactory.ConnectWebSocketAsync`, with the session of a POST that went through the veto:
  - the console (`Hubs/ConsoleRelay`, after `vncproxy`);
  - a node's shell (`Hubs/NodeShellRelay`, after `termproxy` without a command);
  - a node's update (`NodeUpgradeRunner`, after `termproxy` `cmd=upgrade`).
- Switching to the fallback URL happens in `SendAsync` (`EntryFailover` core), under the veto. A change is only replayed if it did not go out. Tests: `ApiFactory.Network`.
- Operations on VMs go through `GuestOperationsService.ExecuteAsync`, which audits successes and failures and tracks the task.
- To arm, call `POST …/arming/challenge` then `POST …/arming`. The component is `ArmingCodePrompt`, the rule `Entities.Validation.ArmingCode`. Tests: `ArmingHttp` (`ArmAsync`, `ArmPbsAsync`, `ArmLaboAsync`).
- Only one node maintenance runs at a time per datacenter (`MaintenancePlanner.ConcurrencyCheck`, 409).

### Settings, secrets and scope {#regles-reglages}

- **Nothing hard-coded**: a delay, a threshold or a limit is a setting of `Entities/Settings/*Settings.cs`, read by `ISettingsService` or `PublicSettingsState`. Only validation bounds and formats stay constants.
- Mark the setting `Public` if the interface reads it, `RequiresRestart` if it is only read at startup. Add its line in `docs/parametres.md` (`SettingsDocsTests`).
- A token's secret only goes to the registered address (`ProxmoxValidator.StoredSecretDestination`). A datacenter's configuration is only returned to the “Datacenters and PBS” function (`DatacenterService.ForReader`).
- Reading “across the whole estate” is brought back to the caller's scope (`HealthService.VisibleTargetsAsync`, `IInfraScope.SeesJob`).

### Interface and code {#regles-interface}

- A change opens in a single window (`OperationTargetCard`, `GuestActionRunner.Run*InFormAsync`), never with a confirmation on top (`OneWindowPerActionTests`).
- In “view as”, buttons are greyed out or hidden (`AccessState`) and the API refuses (`ViewAsGuard`).
- A list is never a `<select>`, but a `MultiSelect` (empty: no filter) or a `SingleSelect` (`Shared/Components/Select`, `SelectOption<T>`, `SelectionRules`). The API filter takes repeated values (`FilterValues.Merge`).
- Never put a list inside a `<label>`: place a `<label for>` next to it, or an `AriaLabel`.
- Every new calculation is a tested pure core. Every new Proxmox API endpoint is added to the fake Proxmox, in the real format.
- `INotificationService` never throws. Each attempt goes to the log (`Sent`, `Failed`, `Disabled`), bounded by `notifications.delai`. Relative links are made absolute with `Notifications:PublicUrl`.

## Jobs and subtasks {#jobs-et-sous-taches}

A job chains audited operations and shows their progress. Here is how to start one, split it into phases and have it wait for a human action.

- **Starting a job**: `IJobRunner.StartAsync(tool, title, datacenter, person, steps, parallelism, origin)`. Each `JobStep` is an audited operation that returns a UPID, and `origin` is the launch page (`JobRules.SafeOrigin`).
- **Subtasks**: `StartPhasesAsync(…, IReadOnlyList<JobPhase>, origin)`. Each phase computes its steps when it starts (parallelism, `Blocking`). The `JobPhases` core handles the sequence.
- **During a step**, `JobStepContext` gives `ReportAsync`, `AppendOutputAsync` (`GET /api/jobs/{id}/steps/{n}/output`), `Warn` and `Closing` (summary step).
- **Manual action**: use `JobManualActionRequiredException` or `JobStep.ManualAction`. The job resumes through `POST /api/jobs/{id}/steps/{n}/manual`.
- **Display**: UPIDs are attached to the job (`ITaskTracker.AttachJobAsync`, `TaskDto.JobId`, `TaskTrayGroups`). See `TaskDisplay`, `TaskTargets`, `TaskTimeline`, `JobRules.StepTask`, and `TaskLogSession` for the log.

## Documentation

The application's help is made of the files in `docs/`. This section explains how to add a page, write its links and keep the English version.

- **New page**: create `docs/<page>.md`, whose first `#` is the title, then its link in a section of `docs/README.md` (`DocsRepositoryTests`).
- **Summary**: `docs/README.md` arranges the pages into `## Infrastructure`, `## Labo`, `## Clients` and `## Commun`. The first page of each space is its home, and a `### Subtitle` groups the following ones (`DocsSections`).
- **Tiles**: the link text is the label, the text after “—” the description, and the icon comes from `HelpIcons` (`DocsSummaryTests`).
- **“Where to start”** is the numbered list of `docs/espace-*.md`. The first **bold** is the label, the first link the target (`DocsStart`).
- **Links**: write them as on GitLab (`sante.md`, `images/x.png`). `DocsAnchorsTests` checks them.
- **Anchors**: automatic anchors keep only ASCII (“nœud” gives “nud”). Give such headings an explicit anchor: `## Fiche d'un nœud {#fiche-dun-noeud}`.
- `parametres.md` and `droits.md` are checked against the code (`SettingsDocsTests`, `RightsDocsTests`).
- **English help**: every page has its twin `docs/en/<page>.md`, to be changed at the same time (`EnglishDocsRepositoryTests`). A translated heading keeps the French anchor (`## Health {#sante}`), and images are `../images/x.png`. Without an English page, the help shows the French one (`DocsLanguage`).
- **Screenshots**: take them on the demo.

## Menus and palette {#menus-et-palette}

A page only exists for the user if a menu leads to it. Here is where to declare it.

- **New page**: add an entry in `Sidebar.razor` and in `PaletteCatalog.Pages`, with its set of roles. A space's admin page takes `Manage`, which hides it in “view as”.
- **Administration page**: add an entry in `AdministrationMenu.Groups` and `@layout AdministrationLayout`. The menu, the button, the breadcrumb and the palette follow (`AdministrationPagesRepositoryTests`).
- The sidebar, the palette and the help filter by `UiAccess`: a link never leads to a refused page.
- The breadcrumb is `Breadcrumb.razor` (`Prefix` for sub-pages). An unknown address leads to `/not-found`, an error to `/Error`.

## Look and feel {#habillage}

This section gathers the visual rules: stylesheets, colours, buttons and sizes. Follow them so that a new screen looks like the others.

- **Stylesheets**, in order: `theme.css` (tokens), `proxmox.css` (shared base, then wilco's components, additions at the end, CRLF), the `*.razor.css`, then **`skin.css`**. The last one overrides everything, sign-in and error page included.
- **Logo**: `wwwroot/logo.svg`, and `logo-grand.svg` from 128 px. If it changes, regenerate `favicon.png` (32 px) and `apple-touch-icon.png` (180 px).
- **Font**: the theme's (`font-sans` token). Without a theme, system fonts are used (Segoe UI and fallbacks), with no hosted font. The base is `html { font-size: 93.75% }`, and sizes are in rem.
- **Colours**: only use tokens. `skin.css` uses those of `theme.css` (accent `#BF551C`, navy `#0E1A2B`, background `#EDEFF2`) and adds some, in light and in dark: `--primary-*`, `--tab-active-*`, `--selected-*`, `--btn-*`, `--sidebar-active-*`, `--tile-number`. The sidebar is navy, and the contrast is AA.
- **Selection**: it is never underlined. It has a light orange rounded background (7 px), a weight of 600 and orange text (`--selected-tracking` avoids the shift). Only links within text are underlined on hover.

### Buttons {#boutons}

`ButtonIconsTests` (`Support/ButtonMarkup.cs`) checks these rules on all the markup.

- A button has a small Bootstrap Icons icon before its label, never a “+”. Only links inside text (`btn-link`) have no icon.
- A **command button** (`btn-cmd`) keeps the icon from `Entities/Services/CommandIcons.cs`, the same everywhere.
- A link to another page takes `bi-arrow-right`, or `bi-arrow-up-right` to Proxmox or PBS.
- An icon-only button takes `btn-icon` and a `title`.

| Button | Height | Small height |
|---|---|---|
| With text | 40 px (`--btn-h`) | 34 px (`--btn-h-sm`): `btn-sm`, tables |
| Icon only, and window footers | 34 px (`--btn-icon-h`) | 30 px (`--btn-icon-h-sm`) |

## Fake Proxmox: node maintenance {#faux-proxmox-maintenance-dun-nud}

The fake Proxmox simulates failures and maintenance in the real format. Here you will find what it can play and the variable that triggers each situation.

- **Restart** (`POST /nodes/{node}/status`, `command=reboot`, `Sys.PowerMgmt`): the VMs stop and the node stays offline for four tasks. It comes back with uptime at zero, the latest kernel and the `onboot=1` VMs started again. During the shutdown, its Ceph OSDs are missing (PGs `undersized`, 595 relayed).
- **Shutdown** (`command=shutdown`): the node stays offline until `FakePveState.PowerOn` (tests) or `FAKEPVE_POWERON_SECONDS` (demo).
- **HA maintenance**: `FakePveState.SetHaMaintenance(node, yes/no)`, read by `cluster/ha/status/current`. At start: `HaMaintenanceNodes`.
- **Ceph flags**: `PUT /cluster/ceph/flags/{flag}` (`Sys.Modify` on `/`).
- **Update through the console** (`POST /nodes/{node}/termproxy`, `cmd=upgrade`, `Sys.Console`): the `/nodes/{node}/vncwebsocket` session gives the apt output, “[Y/n]”, then “starting shell”. Refusals are 403 “realm != pam” or “user != root@pam”.
- **Difference with Proxmox**: the fake accepts this update for a `root@pam!…` token (`FAKEPVE_TOKEN_ID`), so as to test `NodeUpgradeRunner`. The wizard never offers this mode with a token.

| Variable | Effect |
|---|---|
| `FAKEPVE_CEPH_FLAGS` | Starting flags: `noout` by default, `-` for none. |
| `FAKEPVE_CEPH_RECOVERY_MINUTES` | Length of the Ceph recovery (10). |
| `FAKEPVE_UPGRADE_PROMPT=1` | Asks a configuration question: manual action. |
| `FAKEPVE_DENY` | Privileges withdrawn. Without `Sys.Audit`: 403 and nodes without statistics. Without `Pool.Audit`: `GET /pools` empty, without error. Without `VM.Config.Cloudinit`: 403 on cloud-init. |
| `FAKEPVE_PING_LATENCY_MS`, `FAKEPVE_PING_LOSS_PERCENT`, `FAKEPVE_CLOCK_SKEW_SECONDS` | Connection chips. Tests: `FakeNetwork` of `ApiFactory` (`Slow`, `SkewClock`, `Kill`, `Revive`, `Tamper`). |
| `FAKEPVE_LATENCY_MS` | Slow datacenter: every request, read or write, waits for this delay. |
| `FAKEPVE_CEPH_INCIDENT` | Ceph incident of the demo, `recover` or `worsen`, at the first `noout`. |
| `FAKEPVE_CEPH_INCIDENT_SECONDS` | Step of this incident (60). |

- **Slow datacenter**: beyond the “Wait for a datacenter before calling it slow” setting, the home page, the Inventory, the reports and the MCP show it as “slow, not read”.
- **Ceph incident**: `ceph/status` and the OSD tree are degraded in the real format. The OSDs are down or out, with the alerts `OSD_DOWN`, `PG_DEGRADED`, `PG_AVAILABILITY`, `OBJECT_MISPLACED` and `OBJECT_UNFOUND`.
- **Ceph incident in the tests**: `FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown)`, or `TwoOsdsDown`, `HostLost`, `Recovering`, then `SetCephIncident()` to end it.

## Fake services (`FAKEPVE_MODE=services`) {#faux-services-fakepve_modeservices}

In this mode, a single container plays all the services wilco connects to. The table gives the path of each one, and what follows describes the directory and the clients' cluster.

| Path | Fake service |
|---|---|
| `POST /odoo/jsonrpc`, `GET /odoo/tickets` | Odoo: `common.version`, `common.login` (`FAKEPVE_ODOO_DB`, `FAKEPVE_ODOO_LOGIN`, `FAKEPVE_ODOO_KEY`), `helpdesk.ticket` (`create`, `fields_get`); tickets created. |
| `POST /teams/webhook`, `GET /teams/messages` | “Workflows” webhook: adaptive card accepted (202), the rest refused (400); messages received. |
| `GET /mail/messages` | Emails received (SMTP `FAKEPVE_SMTP_PORT`, 2525; account required if `FAKEPVE_SMTP_USER`). |
| `/semaphore/api/…` | Semaphore 2.10 (`FAKEPVE_SEMAPHORE_TOKEN`): projects, templates, surveys, environments (400 `inUse`), tasks; one log line per step (`FAKEPVE_SEMAPHORE_STEP_MS`, 700 ms). |
| `/guacamole/api/…`, `GET /guacamole/` | Guacamole 1.5 (`FAKEPVE_GUACAMOLE_USER`, `FAKEPVE_GUACAMOLE_PASSWORD`): connections, groups (including “Labo”), permissions; page of `#/client/…` links. Tests: `FakeGuacamoleState`. |
| `/kuma/api/status-page/…` | Uptime Kuma's `clients` status page (unknown page: 404). |
| `/pfsense`, `/stormshield`, `/strongswan`, `/unifi` | Fake firewalls (Stormshield: `wilco-ro` account, strongSwan over SSH played by `Wilco__DemoNetwork__FirewallShellUrl`) and fake UniFi controller; demo accesses and tunnels set up at first startup (`Wilco__DemoNetwork__…`). |
| `/oidc/…` | OpenID provider “SSO Example” (`FAKEPVE_OIDC_CLIENT_ID`, `FAKEPVE_OIDC_SECRET`, `FAKEPVE_OIDC_ISSUER`, `FAKEPVE_OIDC_BROWSER_URL`, `FAKEPVE_OIDC_SIGNING_KEY`): discovery, account choice page, code (PKCE S256), RS256 tokens with `groups`, JWKS, userinfo, `client_credentials`. People: `FakeDirectoryPerson.All`. |

In the tests, `FakeServicesApp.Build` runs them in memory. The HTTP clients `teams`, `odoo`, `semaphore`, `guacamole` and `uptimekuma` are redirected to them (`ApiFactory.FakeServices`), with SMTP on a free port.

### Fake directory {#faux-annuaire}

- It is an OpenLDAP Alpine (`Wilco.FakePve/FakeLdap`), in the `fake-ldap` container of the `demo-connexion` profile, over LDAPS and StartTLS.
- `annuaire.ldif` fills `dc=example,dc=local` with the same people and groups as the SSO (`FakeOpenIdTests` checks it). The read account is `cn=wilco-lecture,ou=services,…`.
- It creates the “Example Demo CA” authority and the certificates of the `demo-certs` volume (directory, `sso.example.com:8443`, token key). The API trusts it through `SSL_CERT_FILE`.
- `SignInDemoSeeder` (`Wilco:DemoSignIn`) sets Settings › Security and links the DevOps, “Opérateurs Proxmox” and “Prestataires” groups.

### Fake clients' cluster {#faux-cluster-des-clients}

- With `FAKEPVE_SEED=3` (`fake-pve-metz` container), each client, from `acme` to `fjord`, has its pool: an application server, MariaDB and sometimes a web server (tags `client;<code>;app|mariadb|web`). Some discrepancies are deliberate.
- The templates are `tpl-win2022-app` (9100) and `tpl-debian12-mariadb` (9101). A locked template cannot be cloned (`FakePveState.SetLock`).
- Tests: `ApiFactory.InitializeFakeMetzAsync()`.

### Fake Semaphore {#faux-semaphore}

It plays the clients' templates and keeps a **live registry** (`FakeMetzRegistry`, shared with Uptime Kuma). With a Proxmox target, deployment and destruction act on the fake Proxmox (`FakeMetzProvisioner`), one Ansible task per step. Without a target, only the log is written.

- **Target**: `FAKEPVE_SEMAPHORE_PVE_URL`, `FAKEPVE_SEMAPHORE_PVE_TOKEN`, `FAKEPVE_SEMAPHORE_PVE_SECRET`; in the demo, `DEMO_SEMAPHORE_PVE_URL`.
- *Déployer un client* calls `POST /pools`, then per VM `clone`, `PUT …/config` (tags, VLAN, size) and `status/start`. The client enters the registry and Uptime Kuma.
- *Détruire l'environnement* stops each VM, deletes it with `DELETE` (`purge=1`), then deletes the pool.
- A refused call writes the `fatal` line and the PLAY RECAP: the task fails, and what is done stays done.
- Tests: `WithFakeSemaphorePve`, `ConnectFakeSemaphore`, `ClientsOperationsIntegrationTests`, `FakeMetzProvisioningIntegrationTests`, `ClientsRepriseIntegrationTests`.

### Unexpected response {#reponse-inattendue}

`FakePveState.MalformBackupListings(true)` returns `{"data":{"x":1}}` for backups. The API then answers 502 “Réponse illisible”.
