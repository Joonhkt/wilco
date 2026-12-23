# Key of the PostgreSQL apt repository (PGDG), verified by its fingerprint before any use: another key (or several) stops the build.
# Separate stage: gpg does not stay in the image. Fingerprint published on https://www.postgresql.org/download/linux/debian/.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS pgdg-cle
ARG PGDG_EMPREINTE=B97B0AFCAA1A47F044F244A07FCC7D46ACCC4CF8
RUN apt-get update && \
    apt-get install -y --no-install-recommends curl ca-certificates gpg && \
    curl -fsS --proto '=https' -o /pgdg.asc https://www.postgresql.org/media/keys/ACCC4CF8.asc && \
    export GNUPGHOME="$(mktemp -d)" && \
    lu="$(gpg --show-keys --with-colons /pgdg.asc)" && \
    cles="$(printf '%s\n' "$lu" | awk -F: '$1 == "pub" { n++ } END { print n + 0 }')" && \
    empreinte="$(printf '%s\n' "$lu" | awk -F: '$1 == "fpr" { print $10; exit }')" && \
    if [ "$cles" != 1 ] || [ "$empreinte" != "$PGDG_EMPREINTE" ]; then \
      echo "PostgreSQL apt key refused: $cles key(s), fingerprint $empreinte instead of $PGDG_EMPREINTE" >&2; exit 1; \
    fi

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base

LABEL org.opencontainers.image.title="wilco API" \
      org.opencontainers.image.description="Proxmox VE multi-datacenter management API (inventory, VM operations, audit)" \
      org.opencontainers.image.licenses="AGPL-3.0-only"

WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DEBIAN_FRONTEND=noninteractive

# PostgreSQL 18 client (pg_dump, pg_restore, psql), of the server's version: full database of Export / Import; key verified
# by the pgdg-cle stage.
COPY --from=pgdg-cle /pgdg.asc /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc
RUN apt-get update && \
    apt-get install -y --no-install-recommends locales tzdata curl ca-certificates && \
    . /etc/os-release && \
    echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt ${VERSION_CODENAME}-pgdg main" \
      > /etc/apt/sources.list.d/pgdg.list && \
    apt-get update && apt-get install -y --no-install-recommends postgresql-client-18 && \
    sed -i 's/# fr_FR.UTF-8/fr_FR.UTF-8/' /etc/locale.gen && locale-gen && \
    apt-get clean && rm -rf /var/lib/apt/lists/* && \
    # Data folder of the API (themes…): volume mounted on /app/data, writable by app.
    # Connector vault: volume mounted on /app/connecteur, for app only (a new volume takes over these rights).
    mkdir -p /app/data /app/connecteur && chown app:app /app/data /app/connecteur && chmod 700 /app/connecteur && \
    # Certificates of the core ↔ portal link (all-in-one install): two volumes for app only, the first one never mounted in the portal.
    mkdir -p /pki/coeur /pki/portail && chown -R app:app /pki && chmod 700 /pki/coeur && \
    # cles volume (cles service, "cles" command): for app only; a new volume takes over these rights.
    mkdir -p /cles && chown app:app /cles && chmod 700 /cles

ENV TZ=Europe/Paris \
    LANG=fr_FR.UTF-8 \
    LANGUAGE=fr_FR:fr \
    LC_ALL=fr_FR.UTF-8 \
    Wilco__DataDirectory=/app/data

# Fixed values of the stack (docker-compose.yml no longer carries any): database (password read in /cles), built-in connector vault,
# core → portal link (certificates issued by the core in /pki).
ENV ASPNETCORE_ENVIRONMENT=Production \
    ConnectionStrings__Wilco="Host=postgres;Database=wilco;Username=wilco" \
    Wilco__VaultDirectory=/app/connecteur \
    Portail__Adresse=wss://portail:7424/sync \
    Portail__Certificat=/pki/coeur/coeur.crt \
    Portail__Cle=/pki/coeur/coeur.key \
    Portail__Pki__DossierCoeur=/pki/coeur \
    Portail__Pki__DossierPortail=/pki/portail

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD curl -fsS --max-time 5 http://localhost:8080/health/live || exit 1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY Entities/Entities.csproj Entities/
COPY Wilco.Contrats/Wilco.Contrats.csproj Wilco.Contrats/
COPY Wilco.Connecteur/Wilco.Connecteur.csproj Wilco.Connecteur/
COPY Wilco.Api/Wilco.Api.csproj Wilco.Api/
RUN dotnet restore Wilco.Api/Wilco.Api.csproj -r linux-x64 -p:PublishReadyToRun=true
COPY Entities/ Entities/
COPY Wilco.Contrats/ Wilco.Contrats/
COPY Wilco.Connecteur/ Wilco.Connecteur/
COPY Wilco.Api/ Wilco.Api/
COPY themes/*.zip themes/
RUN dotnet publish Wilco.Api/Wilco.Api.csproj -c $BUILD_CONFIGURATION -r linux-x64 --no-self-contained \
    --no-restore -p:PublishReadyToRun=true -p:UseAppHost=false -o /app/publish

FROM base AS app
WORKDIR /app
# Application files owned by root, read-only for app: a compromised process cannot rewrite its DLLs.
COPY --from=build /app/publish .
USER app
VOLUME ["/app/data", "/app/connecteur", "/pki/coeur", "/pki/portail"]
ENTRYPOINT ["dotnet", "Wilco.Api.dll"]

# Demo code (Wilco.Demo: fake Docker, data generator), compiled apart: never in the production image.
FROM build AS build-demo
COPY Wilco.Demo/Wilco.Demo.csproj Wilco.Demo/
RUN dotnet restore Wilco.Demo/Wilco.Demo.csproj -r linux-x64
COPY Wilco.Demo/ Wilco.Demo/
RUN dotnet build Wilco.Demo/Wilco.Demo.csproj -c Release -r linux-x64 --no-self-contained --no-restore -o /app/demo-build

# Demo image only ("--target demo", WILCO_EDITION=-demo, deploy/build-images.sh <version> demo): the demo package,
# imported at the first startup on an empty database (and by "Load the demo data"), the demo settings (Dev mode, fake
# datacenters, fake services: "Demo" environment = appsettings.Demo.json) and Wilco.Demo.dll, loaded by the API if present.
FROM app AS demo
ENV ASPNETCORE_ENVIRONMENT=Demo
COPY demo/wilco-demo.zip /app/demo/wilco-demo.zip
COPY demo/appsettings.Demo.json /app/appsettings.Demo.json
COPY --from=build-demo /app/demo-build/Wilco.Demo.dll /app/

# Default image (production, trial): without the demo package; last stage, hence built without a "target".
FROM app AS final
