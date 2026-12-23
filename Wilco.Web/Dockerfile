FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base

LABEL org.opencontainers.image.title="wilco" \
      org.opencontainers.image.description="Blazor interface for Proxmox VE multi-datacenter management" \
      org.opencontainers.image.licenses="AGPL-3.0-only"

WORKDIR /app
# 8443: HTTPS (Tls:Mode auto or file); 8080: redirect to HTTPS, or HTTP only behind a reverse proxy (Tls:Mode=off).
EXPOSE 8080 8443
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DEBIAN_FRONTEND=noninteractive

RUN apt-get update && \
    apt-get install -y --no-install-recommends locales tzdata curl && \
    sed -i 's/# fr_FR.UTF-8/fr_FR.UTF-8/' /etc/locale.gen && locale-gen && \
    apt-get clean && rm -rf /var/lib/apt/lists/* && \
    # Data Protection keys (session cookies): volume, to survive a restart.
    mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet && \
    # Self-signed HTTPS certificate (Tls:Mode=auto): volume, created once and reused.
    mkdir -p /data/tls && chown app:app /data/tls && chmod 700 /data/tls

ENV TZ=Europe/Paris \
    LANG=fr_FR.UTF-8 \
    LANGUAGE=fr_FR:fr \
    LC_ALL=fr_FR.UTF-8 \
    ASPNETCORE_ENVIRONMENT=Production \
    ApiBaseUrl=http://api:8080/api

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD curl -fsS --max-time 5 http://localhost:8080/health/live || exit 1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY Entities/Entities.csproj Entities/
COPY Wilco.Web/Wilco.Web.csproj Wilco.Web/
RUN dotnet restore Wilco.Web/Wilco.Web.csproj -r linux-x64 -p:PublishReadyToRun=true
COPY Entities/ Entities/
COPY Wilco.Web/ Wilco.Web/
COPY docs/ docs/
# No --no-restore: the SDK only adds the framework scripts (_framework/blazor.web.js) when it sees the .razor
# components, absent during the restore above (which only serves to fill the cache). Without them, no page is interactive.
RUN dotnet publish Wilco.Web/Wilco.Web.csproj -c $BUILD_CONFIGURATION -r linux-x64 --no-self-contained \
    -p:PublishReadyToRun=true -p:UseAppHost=false -o /app/publish

FROM base AS final
# Do not change this folder: it serves as the default discriminator for Data Protection (no SetApplicationName in the code). Changing
# it, or setting an application name, would make the session cookies and the keys of the web-keys volume unreadable.
WORKDIR /app
# Application files owned by root, read-only for app: a compromised process cannot rewrite its DLLs.
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "Wilco.Web.dll"]

# Demo image only ("--target demo", WILCO_EDITION=-demo): Dev mode (every visitor is the fictional person of the demo, never
# expose) and HTTP only on 8080; last stage below so that the default image remains "final".
FROM final AS demo
ENV Authentication__Mode=Dev \
    Authentication__AllowDevModeOutsideDevelopment=true \
    Authentication__DevUser=claire.dubois@example.com \
    Authentication__DevName="Claire Dubois" \
    Authentication__DevRoles=DevOps \
    Tls__Mode=off

FROM final AS prod
