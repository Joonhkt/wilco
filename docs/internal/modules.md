# Adding a module to wilco (internal guide)

Guide for an AI or a developer: add a module and plug it into the screens. **Not a help page**: outside the table of contents of
`docs/README.md`, never served by the Help page, excluded from publishing (`Wilco.Web.csproj`). Also read `CLAUDE.md` (code rules,
architecture) and `docs/developpement.md` (architecture rules, menus, documentation).

**Two kinds of modules.** This guide is about the modules compiled in the application. The page **Administration › Modules**
(`Wilco.Web/Pages/Modules`), closed in this version, is about the others: containers near a product, linked by a token and a passkey.

## What a module is today

A module = **one declaration** + its services + its screens: the module files and its help pages, **no file from here to touch**.

- `Entities/Modules/<Name>ModuleDeclaration.cs`: `sealed` class inheriting from `ModuleDeclaration` (parameterless constructor; **no
  registration elsewhere**, `ModuleCatalog` finds it by reflection). It states what the module brings to the screens: `Pages`,
  `HealthChecks`, `AuditActions`, `ApiControllers`, `SettingGroups`, `Widgets`, `VmTabs`, `NodeTabs`, `ReportTiles`, `WallBlocks`,
  `SettingsCards`, `AdministrationPages`, `InventoryColumns`, `Functions`, `NotificationEvents`, `Order`. Its
  settings are `SettingDefinition` fields of a **nested static class** (`Settings`), discovered by `SettingsCatalog`.
  Model: `JournauxModuleDeclaration` (the smallest).
- `Wilco.Api/Modules/<Name>/<Name>Module.cs`: `<Name>Module : IWilcoModule` (`Name`, `Register(IServiceCollection)`) for the services,
  controller, Health checks (`IHealthContribution`) and MCP tools (`[McpServerToolType]`). **Discovered automatically** (`AddWilcoModules`):
  no line in `ServiceCollectionExtensions.cs` (Reports, Logs, Prometheus, Grafana keep their place there).
- `Wilco.Web/Pages/<Name>/`: `@page` page and components. A slot component carries `@attribute [ModuleSlot(ModuleSlots.…, id)]`
  (widget, VM page tab, node page tab, Reports tile, wall block, Settings card); one component can
  fill several slots.
- API calls from the interface: `GetModuleAsync<T>("/route")` and `PostModuleAsync<T>("/route", body)` of `IProxmoxApiClient`
  (route under `/api`, never an absolute address, `//` or `..`): **no method to add** to the client.
- **No page to switch it on**: a module is always compiled and registered; it is “switched off” by a setting of the catalogue
  (empty address = off, or a `….actif` boolean, false by default).
- A module that talks to an external service: named HTTP client in `Register` (`AddHttpClient(name, …)`, `OutboundHttp.Bound`,
  `AllowAutoRedirect = false`, `RemoveAllLoggers()`), timeout read from Settings, secret in the vault (model: `GrafanaTokenStore`).
  **Never Proxmox through this path**: every write to Proxmox goes through `ProxmoxClient.SendAsync` (arming veto,
  `InfraTransportGuardTests`).

## Screens: declared or by hand

| Screen | How | What the module provides |
| --- | --- | --- |
| Services (DI) | Discovered automatically (`IWilcoModule`) | `<Name>Module.Register` |
| Settings | Discovered (`SettingsCatalog` reads the static classes of `Entities/Settings` **and** those nested in a declaration); new theme: `SettingGroups` | `SettingDefinition`; line under `### <group>` of `docs/parametres.md` and `docs/en/parametres.md`; English label and description in `Ui/en/*.json` |
| Settings (integration card, secret) | `SettingsCards` (theme) + component `ModuleSlot(SettingsCard, id)` (parameters `Settings`, `OnSettingChanged`) | Card (model: `ObservabiliteCards.razor`), secret controller, `CoffreTransfert` / `SecretSettingRow` |
| API | `[ApiController]` controller in the module | `ApiResponse<T>`, `[Authorize(Roles = UserRoles.<Set>)]`, `[Function(Capabilities.<…>)]`, `[EnableRateLimiting]` |
| API/MCP keys | `ApiControllers` (controller name without “Controller” → domain); guard `ModuleCatalogTests` | one entry per controller |
| Sidebar, palette (Ctrl+K), breadcrumb, linked help | `Pages` of the declaration | `ModulePage` (address, icon, label, roles, hint, help page) |
| Health | `HealthChecks` + discovered `IHealthContribution` | `ModuleHealthCheck` (stable id, explanation, doc label); line in `docs/sante.md` (+ en) |
| Dashboard | `Widgets` + component `ModuleSlot(Widget, type)` | `ModuleWidget` |
| VM / node page | `VmTabs` / `NodeTabs` + component `ModuleSlot(VmTab / NodeTab, id)` | tab |
| Reports | `ReportTiles` (+ optional component `ModuleSlot(ReportTile, id)`) | tile |
| Audit | `AuditActions` (a single declaration: list, filter, number, icon, label) | `ModuleAuditAction`; number first in `docs/numeros.md` |
| MCP | Every `[McpServerToolType]` class is discovered (`McpToolClasses`) | `[McpMirror]` tools; line in `docs/labo-mcp.md` (+ en) |
| Administration | `AdministrationPages` (group + `ModulePage`, help required); the page carries `@layout AdministrationLayout` | menu, breadcrumb, palette, landing page |
| Walls (wall screens) | `WallBlocks` (`ModuleWallBlock` + pure computation `Content`); optional body `ModuleSlot(WallBlock, id)` (parameter `Block`) | block of the configurator, of /wall and, if `Public`, of the TV |
| Inventory (column) | `InventoryColumns`: export and sort; **displayed** column by hand (fixed widths, columns collapsed by CSS) | `ModuleInventoryColumn` (pure value) |
| Permissions | `Functions` (`ModuleFunction`, added to `FunctionCatalog` and `Capabilities.All`); derived role `UserRoles.FunctionPrefix + Id`, in a constant role set of the declaration (`[Authorize(Roles = <Name>ModuleDeclaration.<Set>)]`) | function; line in `docs/droits.md` (+ en, `RightsDocsTests`) |
| Notifications | `NotificationEvents` (`NotificationEventDef`, French texts) + `INotificationService` to send it | event |
| Texts | `Messages.resx` + `Messages.en.resx` (C#); `Entities/Resources/Ui/en/<area>.json` (markup) | translation; **a text already translated elsewhere is not declared again** |
| Fake Proxmox | `Wilco.FakePve` | every new Proxmox API endpoint, in the real format |
| Installation | `docker-compose.yml` (profiles), `ComposeMinimalTests` | nothing if the module runs in the core |

## Checklist (in order)

1. **Operation number**: in `docs/numeros.md` before the code if the module has an action.
2. **Pure core**: computations and rules in `Entities/Services/<Name>Rules.cs` + tests `Wilco.Api.Tests/Entities/<Name>RulesTests.cs`.
3. **Declaration**: `Entities/Modules/<Name>ModuleDeclaration.cs` (pages, health, audit, tokens, themes, widgets, tabs, tiles) with the
   static class `Settings`: nothing hard-coded, delay, threshold, address = setting.
4. **Module**: `Wilco.Api/Modules/<Name>/<Name>Module.cs` (`sealed` services, `CancellationToken` propagated; **an unused `ct` parameter
   is a build error**: do not declare it), controller, `IHealthContribution`, MCP tools; DTOs in `Entities/Models` (or next to
   the declaration); audit: `audit.LogAsync(user, <Action>, <type>, id, context)`.
5. **Screens**: `Wilco.Web/Pages/<Name>/` (`@attribute [Authorize(Roles = …)]`) that display immediately: loading after the first
   render (`RendererInfo.IsInteractive`, a spinner per section: `SectionLoad`); styles in `.razor.css`, colours as tokens of
   `theme.css`, `SingleSelect` / `MultiSelect`, a single window per action.
6. **Texts**: C# → `Messages.resx` + `Messages.en.resx`; markup → `@T("…")` + `Entities/Resources/Ui/en/<area>.json`.
7. **Help**: setting line in `docs/parametres.md` + `docs/en/parametres.md`; check line in `docs/sante.md` + en;
   page `docs/<page>.md` + `docs/en/<page>.md` + link in `docs/README.md` if the page has a help.
8. **Tests**: `MethodName_WhenCondition_ShouldBehavior`, NUnit + NSubstitute; `dotnet build Wilco.slnx` (0 warnings) **then**
   `dotnet test --no-build` (always build first, otherwise the tests read the old code).

## Guard tests that fail (and what to do)

| Test | Message | Fix |
| --- | --- | --- |
| `SettingsDocsTests` | line expected in `docs/parametres.md` | Paste the line given by the message under `### <group>` (FR and EN) |
| `ModuleCatalogTests` | check without a line in `docs/sante.md`; controller without a token domain; page missing from the palette | Line `| <DocLabel> | … |`; `ApiControllers`; `Pages` |
| `ModuleCatalogTests.Pages_WhenDeclaredByAModule_ShouldHaveTheirHelpPage` | module page without help | `ModulePage.Help`, `docs/<page>.md` + `docs/en/<page>.md`, link in `docs/README.md` (FR and EN) |
| `ApiTokenScopesTests` | catalogue function without a domain; controller without a domain | `ApiControllers` of the new controller (its function follows) |
| `AdministrationPagesRepositoryTests` | `[Authorize(Roles = …)]` expected, or a set different from the menu's | Same constant in the page and in `ModulePage.Roles` (`UserRoles.<X>` or `<Name>ModuleDeclaration.<X>`) |
| `ButtonIconsTests` | button without a small icon before its text | `<i class="bi bi-…" aria-hidden="true"></i>` before the text |
| `NoOtherSiteTests` | script or handler written in a page, file asked to another site | Script in `wwwroot/js`, attribute heard by `page-actions.js`, file served by wilco |
| `LanguagesTests` | label without English; `<file>.json : <text>` translated twice | `Ui/en/*.json`; remove the text already translated elsewhere |
| `HealthSolutionRulesTests` | `<id>`: an explanation | `ModuleHealthCheck.Explanation` (120 characters at most) |
| `BreadcrumbRepositoryTests`, `HelpRoutesTests` | segment without a label, route without help | `ModulePage` (`Label`, `Help`) |
| `InstantPagesMarkupTests` | `OnInitializedAsync` waits for … | Load after the first render, a spinner per section |
| `FunctionCoverageTests`, `ApiSecurityCoverageTests` | action without `[Function]`, without a role, write without rate limit | Controller attributes |
| `AuditModulesTests`, `AuditDisplayTests`, `OperationCodesTests` | audit action not in the list, without text, without number | `ModuleAuditAction`; `docs/numeros.md` |
| `McpDocsTests`, `ApiSecurityCoverageTests` | tool without a help line, without a mirror | `docs/labo-mcp.md`, `[McpMirror]` |
| `EnglishCoverageTests` | French text without translation | `Ui/en/*.json` |
| `InfraTransportGuardTests` | network call outside the allowed clients | Named HTTP client, never Proxmox |

## Pitfalls

- Always by hand: doc lines (guarded), the **displayed** Inventory column (export and sort are declared), the help page of each page.
- The guards that fail on the first try say what to do in their message (controller without a token domain, text already translated, button
  without icon); the product name hard-coded in a text is flagged by the text guard.
- A module function has its role set in the declaration (`const string ManageRoles = $"{UserRoles.DevOps},{UserRoles.IT},
  {UserRoles.FunctionPrefix}{Manage}"`), reused by the page, `ModulePage.Roles` and the controller.
- Notification event of a module: its group is a group from here (“Infra”…) or a new text, then translated in `Ui/en/*.json`.
- A `HealthCheckIds` / `ModuleHealthCheck` identifier, an audit action code and a widget `Type` are never renamed
  (“Ignore” decisions, log, layouts).
- MCP: `WithTools(IEnumerable<Type>)` of SDK 2.2 does not serve the same tools as `WithTools<T>()`: the generic chain is called by
  reflection for each discovered class; `McpDocsTests` checks that the served tools are the declared tools.
- `dotnet test --no-build` does not rebuild: a `Ui/en/*.json` file (embedded resource) fixed without `dotnet build` keeps
  the old error.
- `docs/` is published with the interface: an internal note goes in `docs/internal/` (excluded), never at the root of `docs/`.

## Walls: the TV of a display link

- A module block is computed by `ModuleWallBlock.Content` (pure core, in `Entities`), called by `WallViews.Build` on the `/wall` side (interface)
  **and** on the TV side (API, `WallLinkService`): it receives what the wall already reads, **restricted to the block's datacenters**.
- TV: block served only if `Public = true`; it receives the link's data (its datacenters), **without probes or clients**; it is rendered as a
  status card (`Level`, `StatusCount`, `Lines`), **never by the module component** (rendered with nobody signed in: no API call).
- The computation makes no network call and no database read: everything it shows comes from `WallInputs`. A computation that throws turns the
  block into “Not read”. Module removed: its blocks are no longer served (and a wall that keeps one is refused on save: remove it).
