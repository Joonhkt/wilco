# CLAUDE.md — wilco

## Build / test

```sh
dotnet build Wilco.slnx   # 0 warnings, 0 errors (TreatWarningsAsErrors)
dotnet test Wilco.slnx    # NUnit + NSubstitute (Moq forbidden)
```

Integration tests: PostgreSQL (default `localhost:5433`, user `wilco`, `trust`; otherwise
`WILCO_TEST_POSTGRES`). Schema: EF Core (`Data/WilcoDbContext.cs`), one migration per
change (`dotnet tool restore && dotnet ef migrations add <Name> -p Wilco.Api --context WilcoDbContext -o Data/Migrations`), never modified after deployment.

Demo: `deploy/build-images.sh <version> demo` then `docker compose -p wilco-demo --env-file .env.demo --profile demo up -d` (fake Proxmox, Dev auth). A single `docker-compose.yml` (profiles `demo`, `demo-connexion`, `connecteur`; volumes without `name:`), guard `ComposeMinimalTests`.

Neutral repository: no trace of any organisation (brand, domains, clients, people, internal addresses), guard `NeutralRepositoryTests`.

## For each version

1. `Directory.Build.props`: version number raised before coding.
2. `RELEASE-NOTES.md`: the version's section in three parts `#### Features`, `#### Changes`, `#### Bug fixes`, one `#####` heading per place (Health, Docker, VM page…), one line per item.
3. No interface without an approved mockup.
4. Targeted tests on what changed during the work; full suite before a production release.
5. Display rules: action colours (`ActionTones`), never any underline or edge stripe, no “…” in labels, % scale from 0 to 100 %. Selection lists: always `SingleSelect` / `MultiSelect`, never a native `<select>`; a list that filters allows several choices (`MultiSelect`), a list that picks a single value stays `SingleSelect`. Card grids: `.tile-grid` (card, 22rem) or `.tile-grid-s` (small tile, 16rem) from `proxmox.css`, all the same size.

## Code rules

- C# 14, file-scoped namespaces, `sealed` classes, private fields `_PascalCase`, `[GeneratedRegex]`, `CancellationToken` propagated.
- Controllers: primary constructor, `[Authorize(Roles = UserRoles.<Set>)]` (sets named by action, never a hard-coded list), `[EnableRateLimiting]` (`strict` for mutations, `bulk` for bulk actions), **always `ApiResponse<T>`**.
- Any delay, threshold, limit or adjustable option = a setting of the `Entities/Settings/*Settings.cs` catalogue read through `ISettingsService` (Settings page), never a hard-coded constant; new table = partial file `Data/WilcoDbContext.<Feature>.cs`.
- **Operation numbers**: every new function gets its code (object, family, action) in `docs/numeros.md` before being coded; a code is never reused or changed, codes are only added.
- Two-layer validation: `Entities.Validation.ProxmoxValidator` (shared front + API), the API always validates again.
- Text readable by a user and written in C# → `Entities/Resources/Messages.resx` (class generated at build). The `.razor` markup is exempt; logs and technical details stay hard-coded.
- CSS: `theme.css` variables only (light + dark), no UI framework (Bootstrap Icons only). Every colour (hex, rgb/rgba, shadows, gradients) is a `theme.css` token, in all stylesheets. Style specific to a screen: its `.razor.css` sheet next to the component; `proxmox.css` keeps only what is shared.
- Tests: `MethodName_WhenCondition_ShouldBehavior`. Any new parsing / computation → a pure core + tests.
- Values specific to an organisation (schedules, networks, names): in its settings file (`SETTINGS_PRESET`) and its theme, never in the code.

## Architecture to respect

- **Every write to Proxmox goes through `ProxmoxClient.SendAsync`** (arming veto of `ProxmoxClientFactory.CreateWriter`). Never move the veto up into a service or call Proxmox with another `HttpClient`: this is what makes the lock exhaustive. Only exception: the console WebSocket (`IProxmoxHttpHandlerFactory.ConnectWebSocketAsync`, relay `Hubs/ConsoleRelay`), opened only with a single-use session from a `vncproxy` that went through the veto. Same rule for the terminal of a node update (`NodeUpgradeRunner`), opened after a `termproxy` that went through the veto. The host shell (relay `Hubs/NodeShellRelay`) goes through the maintenance key (`restrict,pty`, signed script, signed `shell` order, arming checked again), otherwise through a `termproxy` that went through the veto.
- Without arming: only the allow list `Proxmox/ArmingExemptions` (vncproxy, termproxy of a guest with no field except `serial0-3`, vzdump of a VM outside stop mode, host-backup of the SSH key), read by the veto, audited, roles checked; a node shell requires arming.
- VM operations go through `GuestOperationsService.ExecuteAsync`: audit (success **and** failure), task tracking, invalidation.
- On the front end, every change goes through `GuestActionRunner` (confirmation naming the targeted datacenter + arming, toast, task banner). **A single window per action**: a form in a window carries the target and the arming (`OperationTargetCard`) and acts through `Run*InFormAsync`, never a confirmation on top (`OneWindowPerActionTests`).
- Multi-datacenter: always resolve the VM through `IInventoryService.FindGuestAsync(datacenterId, vmId)` (the node changes after migration).
- A token secret never leaves the API (`DatacenterDto.HasTokenSecret`), nor appears in a log (`ToString()` overridden).
- New module (`Wilco.Api/Modules`, `IWilcoModule`): follow `docs/internal/modules.md` (screens, guards, pitfalls).
- `Wilco.FakePve` serves the demo and the tests: add to it any new Proxmox API endpoint used, in the real format (`{ data }` response, 500 errors with HTTP reason, booleans 0/1).

## Documentation

- `docs/*.md` (Help page: one help per space, table of contents = sections `## Infrastructure`, `## Labo`, `## Clients` and `## Commun` of `docs/README.md`, in link order): every visible feature is described there; `docs/sante.md` lists every `HealthService` check with its threshold: keep it up to date with the code.
- English help in `docs/en/`: every modified page is modified there too, headings translated with the French anchor (`{#anchor}`); `EnglishDocsRepositoryTests` checks it.
- Screenshots: `docs/images/`, taken on the demo (fake Proxmox), never on a real datacenter.

## Behaviour

- Always ask before opening a browser for visual tests, and before any action that modifies data.
- Never point the application at a real datacenter during development without explicit approval: use the fake Proxmox.

## Frugality

- Understand what you touch, yes; reread everything, no: each page and feature is isolated (component, service, pure core, tests, doc); read those the request concerns and what they call directly.
- Any filtered test output keeps the name and message of each failing test, never only the summary line.
- **Watchword: SIMPLE**: do not add too much, more visual than wordy, few well-chosen elements, each detail one click away rather than shown by default.
- Write short: release notes in one sentence per item, “Area: what changes”, ~50 to 75 characters.
