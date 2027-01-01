# Third-party components

This file lists the third-party components used by wilco, with their version and licence, and points out what to watch
when distributing it as open source. wilco itself is under the AGPL-3.0 licence (see `LICENSE`).

Sources: `dotnet list Wilco.slnx package --include-transitive` (all projects of the solution, resolved versions); licence of each
package read in its `.nuspec` (`<license type="expression">` tag); headers and `LICENSE*` / `README*` files of
`Wilco.Web/wwwroot/lib/`; `FROM` and `apt-get install` / `apk add` of the Dockerfiles; `dotnet-tools.json` and `global.json`.

## Shipped NuGet packages

Shipped projects: `Entities`, `Wilco.Api`, `Wilco.Web`, `Wilco.Portail`, `Wilco.Connecteur`, `Wilco.Connecteur.Host`, `Wilco.Contrats`,
`Wilco.Demo`, `Wilco.FakePve` (demo).

### Direct (22)

| Package | Version | Licence | Authors (nuspec) |
|---|---|---|---|
| Anthropic | 12.60.0 | MIT | Anthropic |
| EFCore.NamingConventions | 10.0.1 | Apache-2.0 | Shay Rojansky |
| Fido2 | 4.3.3 | MIT | Fido2 |
| Markdig | 1.8.0 | BSD-2-Clause | Alexandre Mutel |
| Microsoft.AspNetCore.App.Internal.Assets | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.Authentication.JwtBearer | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.Authentication.OpenIdConnect | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.SignalR.Client | 10.0.16 | MIT | Microsoft |
| Microsoft.Data.Sqlite | 10.0.16 | MIT | Microsoft |
| Microsoft.EntityFrameworkCore | 10.0.16 | MIT | Microsoft |
| Microsoft.EntityFrameworkCore.Design | 10.0.16 | MIT | Microsoft |
| Microsoft.EntityFrameworkCore.Relational | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.IdentityModel.JsonWebTokens | 8.26.0 | MIT | Microsoft |
| ModelContextProtocol.AspNetCore | 2.4.1 | Apache-2.0 | ModelContextProtocol |
| Novell.Directory.Ldap.NETStandard | 4.1.0 | MIT | Novell,dsbenghe |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL | Shay Rojansky,Austin Drenski,Yoh Deadfall |
| Serilog.AspNetCore | 10.0.0 | Apache-2.0 | Microsoft,Serilog Contributors |
| Serilog.Enrichers.Environment | 3.0.1 | Apache-2.0 | Serilog Contributors |
| SSH.NET | 2026.0.1 | MIT | Renci |
| Swashbuckle.AspNetCore | 10.3.1 | MIT | domaindrivendev |
| YamlDotNet | 18.1.2 | MIT | Antoine Aubry |

### Transitive (60)

| Package | Version | Licence | Authors (nuspec) |
|---|---|---|---|
| BouncyCastle.Cryptography | 2.7.0 | MIT | Legion of the Bouncy Castle Inc. |
| Fido2.Models | 4.3.3 | MIT | Fido2.Models |
| Humanizer.Core | 2.14.1 | MIT | Mehdi Khalili, Claire Novotny |
| libsodium | 1.0.20.1 | ISC | Frank Denis |
| Microsoft.AspNetCore.Http.Connections.Client | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.SignalR.Client.Core | 10.0.16 | MIT | Microsoft |
| Microsoft.Bcl.AsyncInterfaces | 10.0.15 | MIT | Microsoft |
| Microsoft.Bcl.Cryptography | 10.0.16 | MIT | Microsoft |
| Microsoft.Bcl.Memory | 9.0.14 | MIT | Microsoft |
| Microsoft.Build.Framework | 18.0.2 | MIT | Microsoft |
| Microsoft.CodeAnalysis.Analyzers | 3.11.0 | MIT | Microsoft |
| Microsoft.CodeAnalysis.Common | 5.0.0 | MIT | Microsoft |
| Microsoft.CodeAnalysis.CSharp | 5.0.0 | MIT | Microsoft |
| Microsoft.CodeAnalysis.CSharp.Workspaces | 5.0.0 | MIT | Microsoft |
| Microsoft.CodeAnalysis.Workspaces.Common | 5.0.0 | MIT | Microsoft |
| Microsoft.CodeAnalysis.Workspaces.MSBuild | 5.0.0 | MIT | Microsoft |
| Microsoft.Data.Sqlite.Core | 10.0.16 | MIT | Microsoft |
| Microsoft.EntityFrameworkCore.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.EntityFrameworkCore.Analyzers | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.AI.Abstractions | 10.11.0 | MIT | Microsoft |
| Microsoft.Extensions.ApiDescription.Server | 10.0.0 | MIT | Microsoft |
| Microsoft.Extensions.DependencyModel | 10.0.0 | MIT | Microsoft |
| Microsoft.Extensions.DependencyModel | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Primitives | 10.0.16 | MIT | Microsoft |
| Microsoft.IdentityModel.Abstractions | 8.26.0 | MIT | Microsoft |
| Microsoft.IdentityModel.Logging | 8.26.0 | MIT | Microsoft |
| Microsoft.IdentityModel.Protocols | 8.26.0 | MIT | Microsoft |
| Microsoft.IdentityModel.Protocols.OpenIdConnect | 8.26.0 | MIT | Microsoft |
| Microsoft.IdentityModel.Tokens | 8.26.0 | MIT | Microsoft |
| Microsoft.OpenApi | 2.7.5 | MIT | Microsoft |
| Microsoft.VisualStudio.SolutionPersistence | 1.0.52 | MIT | Microsoft |
| ModelContextProtocol | 2.4.1 | Apache-2.0 | ModelContextProtocol |
| ModelContextProtocol.Core | 2.4.1 | Apache-2.0 | ModelContextProtocol |
| Mono.TextTemplating | 3.0.0 | MIT | Mikayla Hutchinson |
| Newtonsoft.Json | 13.0.4 | MIT | James Newton-King |
| Npgsql | 10.0.4 | PostgreSQL | Shay Rojansky,Nikita Kazmin,Brar Piening,Nino Floris, … |
| NSec.Cryptography | 25.4.0 | MIT | Klaus Hartke |
| Serilog | 4.3.0 | Apache-2.0 | Serilog Contributors |
| Serilog.Extensions.Hosting | 10.0.0 | Apache-2.0 | Microsoft,Serilog Contributors |
| Serilog.Extensions.Logging | 10.0.0 | Apache-2.0 | Microsoft,Serilog Contributors |
| Serilog.Formatting.Compact | 3.0.0 | Apache-2.0 | Serilog Contributors |
| Serilog.Settings.Configuration | 10.0.0 | Apache-2.0 | Serilog Contributors |
| Serilog.Sinks.Console | 6.1.1 | Apache-2.0 | Serilog Contributors |
| Serilog.Sinks.Debug | 3.0.0 | Apache-2.0 | Serilog Contributors |
| Serilog.Sinks.File | 7.0.0 | Apache-2.0 | Serilog Contributors |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.14 | Apache-2.0 | Eric Sink |
| SQLitePCLRaw.core | 2.1.14 | Apache-2.0 | Eric Sink |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.14 | Apache-2.0 | Eric Sink |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.14 | Apache-2.0 | Eric Sink |
| Swashbuckle.AspNetCore.Swagger | 10.3.1 | MIT | domaindrivendev |
| Swashbuckle.AspNetCore.SwaggerGen | 10.3.1 | MIT | domaindrivendev |
| Swashbuckle.AspNetCore.SwaggerUI | 10.3.1 | MIT | domaindrivendev |
| System.CodeDom | 6.0.0 | MIT | Microsoft |
| System.Composition | 9.0.0 | MIT | Microsoft |
| System.Composition.AttributedModel | 9.0.0 | MIT | Microsoft |
| System.Composition.Convention | 9.0.0 | MIT | Microsoft |
| System.Composition.Hosting | 9.0.0 | MIT | Microsoft |
| System.Composition.Runtime | 9.0.0 | MIT | Microsoft |
| System.Composition.TypedParts | 9.0.0 | MIT | Microsoft |
| System.IdentityModel.Tokens.Jwt | 8.26.0 | MIT | Microsoft |

`Microsoft.Extensions.DependencyModel` resolves to several versions depending on the project (each one listed).

## Test NuGet packages (not shipped)

Projects: `Wilco.Api.Tests`, `Wilco.Portail.Tests`, `Wilco.Contrats.Tests`, `Wilco.E2E.Tests`.

### Direct (8)

| Package | Version | Licence | Authors (nuspec) |
|---|---|---|---|
| coverlet.collector | 10.1.1 | MIT | tonerdo |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.16 | MIT | Microsoft |
| Microsoft.NET.Test.Sdk | 18.13.0 | MIT | Microsoft |
| Microsoft.Playwright | 1.66.1 | MIT | Microsoft |
| NSubstitute | 6.2.0 | BSD-3-Clause | Anthony Egerton,David Tchepak,Alexandr Nikitin, … |
| NUnit | 5.0.0 | MIT | Charlie Poole, Rob Prouse, Terje Sandstrom and contributors |
| NUnit.Analyzers | 4.16.0 | MIT | NUnit |
| NUnit3TestAdapter | 6.4.0 | MIT | Charlie Poole, Terje Sandstrom |

### Transitive (51)

| Package | Version | Licence | Authors (nuspec) |
|---|---|---|---|
| Castle.Core | 5.1.1 | Apache-2.0 | Castle Project Contributors |
| Microsoft.ApplicationInsights | 2.23.0 | MIT | Microsoft |
| Microsoft.AspNetCore.Connections.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.Http.Connections.Common | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.SignalR.Common | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.SignalR.Protocols.Json | 10.0.16 | MIT | Microsoft |
| Microsoft.AspNetCore.TestHost | 10.0.16 | MIT | Microsoft |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | MIT | Microsoft |
| Microsoft.CodeCoverage | 18.13.0 | MIT | Microsoft |
| Microsoft.Extensions.Caching.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Caching.Memory | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration.Binder | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration.CommandLine | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration.EnvironmentVariables | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration.FileExtensions | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration.Json | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Configuration.UserSecrets | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.DependencyModel | 10.0.16 / 8.0.2 | MIT | Microsoft |
| Microsoft.Extensions.Diagnostics | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Diagnostics.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Features | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.FileProviders.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.FileProviders.Physical | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.FileSystemGlobbing | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Hosting | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Hosting.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Http | 9.0.0 | MIT | Microsoft |
| Microsoft.Extensions.Logging | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Logging.Abstractions | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Logging.Configuration | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Logging.Console | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Logging.Debug | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Logging.EventLog | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Logging.EventSource | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.ObjectPool | 8.0.11 | MIT | Microsoft |
| Microsoft.Extensions.Options | 10.0.16 | MIT | Microsoft |
| Microsoft.Extensions.Options.ConfigurationExtensions | 10.0.16 | MIT | Microsoft |
| Microsoft.Testing.Extensions.Telemetry | 2.5.3 | MIT | Microsoft |
| Microsoft.Testing.Extensions.TrxReport.Abstractions | 2.5.3 | MIT | Microsoft |
| Microsoft.Testing.Extensions.VSTestBridge | 2.5.3 | MIT | Microsoft |
| Microsoft.Testing.Platform | 2.5.3 | MIT | Microsoft |
| Microsoft.Testing.Platform.MSBuild | 2.5.3 | MIT | Microsoft |
| Microsoft.TestPlatform.AdapterUtilities | 18.12.0 | MIT | Microsoft |
| Microsoft.TestPlatform.ObjectModel | 18.13.0 | MIT | Microsoft |
| Microsoft.TestPlatform.TestHost | 18.13.0 | MIT | Microsoft |
| System.ComponentModel.Annotations | 5.0.0 | MIT | Microsoft |
| System.Diagnostics.EventLog | 10.0.16 | MIT | Microsoft |
| System.Formats.Cbor | 10.0.16 | MIT | Microsoft |

### Pinned but not pulled

`Directory.Packages.props` also pins `System.Security.Cryptography.Pkcs` 10.0.16 and `System.Security.Cryptography.Xml` 10.0.16
(MIT, Microsoft) against known flaws in older versions; no project pulls them today.

## .NET tools

| Tool | Version | Licence | Location |
|---|---|---|---|
| SDK .NET | 10.0.401 (`rollForward: latestFeature`) | MIT | `global.json` |
| dotnet-ef | 10.0.16 | MIT | `dotnet-tools.json` (local tool, not shipped) |

## Docker base images

| Image | Used by | Licence |
|---|---|---|
| `mcr.microsoft.com/dotnet/aspnet:10.0` | running `Wilco.Api`, `Wilco.Web`, `Wilco.Portail`, `Wilco.Connecteur.Host`, `Wilco.FakePve` | .NET: MIT; Debian 13 system: licences of each package (including GPL and LGPL) |
| `mcr.microsoft.com/dotnet/sdk:10.0` | build only (`build` stages, not shipped) | same |
| `debian:trixie-slim` | LXC template of the connector (`deploy/connecteur/lxc/Dockerfile`) | licences of each Debian package (including GPL and LGPL) |
| `alpine:3.25` | demo LDAP directory (`Wilco.FakePve/FakeLdap/Dockerfile`) | licences of each Alpine package |
| `postgres:18.7-alpine3.25` | database (`docker-compose.yml`) | PostgreSQL License; Alpine system: licences of each package |

### System packages added to the images

| Package | Image | Licence |
|---|---|---|
| `postgresql-client-18` (apt.postgresql.org repository, PGDG key) | `Wilco.Api` | PostgreSQL License |
| `locales` (glibc) | `Wilco.Api`, `Wilco.Web` | LGPL-2.1-or-later |
| `tzdata` | `Wilco.Api`, `Wilco.Web`, LXC template | public domain |
| `curl` | `Wilco.Api`, `Wilco.Web` | curl (permissive, type MIT) |
| `ca-certificates` | `Wilco.Api`, LXC template, demo LDAP | MPL-2.0 (certificates), GPL-2.0-or-later (scripts) |
| `gpg` | `Wilco.Api`, `pgdg-cle` stage only (not shipped) | GPL-3.0-or-later |
| `systemd-sysv` | LXC template | LGPL-2.1-or-later |
| `ifupdown` | LXC template | GPL-2.0-or-later |
| `isc-dhcp-client` | LXC template | MPL-2.0 |
| `iproute2` | LXC template | GPL-2.0 |
| `libicu76` | LXC template | Unicode-3.0 (ICU) |
| `libssl3t64` (OpenSSL 3) | LXC template | Apache-2.0 |
| `zlib1g` | LXC template | Zlib |
| `openldap`, `openldap-back-mdb`, `openldap-clients` | demo LDAP | OpenLDAP Public License 2.8 |
| `openssl` | demo LDAP | Apache-2.0 |

The exact text of each licence is in the image (`/usr/share/doc/<package>/copyright` on Debian).

## Bundled JavaScript and CSS libraries

Files copied unmodified into `Wilco.Web/wwwroot/lib/`, with their licence (`LICENSE.txt`, `LICENSE`) and a `README.txt` giving
their origin.

| Component | Version | Licence | Location |
|---|---|---|---|
| Bootstrap Icons (stylesheet and icon font) | 1.13.1 | MIT (The Bootstrap Authors) | `lib/bootstrap-icons/` |
| xterm.js (`@xterm/xterm`) | 5.5.0 | MIT (The xterm.js authors, SourceLair, Christopher Jeffrey) | `lib/xterm/xterm.js`, `lib/xterm/xterm.css` |
| xterm addon-fit (`@xterm/addon-fit`) | 0.10.0 | MIT | `lib/xterm/addon-fit.js` |
| noVNC (`@novnc/novnc`, `core/` and `vendor/` folders) | 1.7.0 | MPL-2.0 (The noVNC authors) | `lib/novnc/core/` |
| noVNC: `core/base64.js` | 1.7.0 | MPL-2.0 (repris de Mozilla) | `lib/novnc/core/base64.js` |
| noVNC: `core/crypto/des.js` | 1.7.0 | original permissive licence (Widget Workshop, AT&T Laboratories Cambridge): free to copy and use, copyright notice to be kept; “Various BSD style licenses” according to the noVNC `LICENSE.txt` | `lib/novnc/core/crypto/des.js` |
| noVNC: `core/input/keysymdef.js` | 1.7.0 | generated from the X11 `keysymdef.h`; MPL-2.0 by default according to noVNC | `lib/novnc/core/input/` |
| pako (ES6 copy shipped by noVNC, based on pako 1.0.3) | 1.0.3 | MIT (Vitaly Puzrin) | `lib/novnc/vendor/pako/` |

Bundled by a NuGet package: Swagger UI, in `Swashbuckle.AspNetCore.SwaggerUI` (Apache-2.0).

## Loaded from a CDN

Nothing: every file of the interface is served by wilco.

## Fonts

No text font is bundled or downloaded: the interface declares system fonts (`'Segoe UI'`, `system-ui`,
`-apple-system`, `Roboto`, `'Helvetica Neue'`, `Arial`; `'Cascadia Code'`, `'Cascadia Mono'`, `Consolas`, `ui-monospace` for
code), used if present on the computer and never distributed. The only font served by wilco is the Bootstrap Icons one
(above). An imported theme can name other fonts, without providing them.

## Icons and images

- Interface icons: Bootstrap Icons (above).
- Application logos and icons (`Wilco.Web/wwwroot/logo.svg`, `logo-grand.svg`, `favicon.png`, `apple-touch-icon.png`), diagrams and
  screenshots in `docs/images/`: made for the project, no third-party component.

## Third-party data

| Data | Location | Origin and terms |
|---|---|---|
| Microsoft security bulletins (CVRF format) | `Wilco.FakePve/Msrc/cvrf-2026-Oct.json`, `updates.json` | format of the public Microsoft Security Response Center API, CVE and KB numbers kept; made-up texts written for the demo |
| Debian Security Tracker sample | `Wilco.Api.Tests/Entities/Data/debian-tracker-exemple.json` | extract of the Debian project public data, for the tests |
| Grafana dashboards | `Wilco.Api/Modules/Grafana/Dashboards/*.json` | written for the project, not a third-party component |

## Compatibility with open source distribution

No incompatible licence in the shipped code and packages: MIT, BSD-2-Clause, BSD-3-Clause, Apache-2.0, ISC, PostgreSQL License
(permissive) and MPL-2.0. No AGPL, SSPL, BUSL or commercial licence.

- **MPL-2.0 (noVNC)**: copyleft limited to the files of the component. They are shipped unmodified, each with its header pointing
  to the licence text; any change to these files would have to be published under MPL-2.0. The wilco code is not affected.
  The noVNC `LICENSE.txt` mentions licence texts (`docs/LICENSE.*`) that are not copied into `lib/novnc/`; they are
  available at the addresses given in that file.
- **`core/crypto/des.js` (noVNC)**: old permissive licence, without a standard name; it only asks to keep the copyright
  notice, which the copy does.
- **Apache-2.0** (Serilog, ModelContextProtocol, EFCore.NamingConventions, SQLitePCLRaw, Swagger UI…): keep the licence notices
  and the `NOTICE` files when redistributing.
- **ISC (libsodium, pulled by NSec.Cryptography)**: permissive, keep the copyright notice.
- **Docker images**: the system packages (GPL, LGPL, MPL-2.0…) are separate programs, gathered in the image without linking to the
  wilco code; they do not change the licence of the code. Publishing the images only requires complying with these licences for the
  packages themselves (sources available from Debian and Alpine).
