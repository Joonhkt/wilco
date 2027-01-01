# wilco-connecteur image: VM of a production, NO inbound port; opens the tunnel to the core (7424, mTLS, fallback 443).
# Configuration and secrets in /etc/wilco-connecteur (mounted read-only): connecteur.json, certificate, key, CA, token secrets.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base

# Published on ghcr.io/<owner>/wilco-connecteur:<version> by deploy/connecteur/publish.sh (VERSION and SOURCE passed as --build-arg).
ARG VERSION=dev
ARG SOURCE=""
LABEL org.opencontainers.image.title="wilco connector" \
      org.opencontainers.image.description="wilco zone connector: runs the signed orders of the core against Proxmox" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.source="${SOURCE}" \
      org.opencontainers.image.licenses="AGPL-3.0-only"

WORKDIR /app
ENV TZ=Europe/Paris \
    DOTNET_gcServer=0

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY Entities/Entities.csproj Entities/
COPY Wilco.Contrats/Wilco.Contrats.csproj Wilco.Contrats/
COPY Wilco.Connecteur/Wilco.Connecteur.csproj Wilco.Connecteur/
COPY Wilco.Connecteur.Host/Wilco.Connecteur.Host.csproj Wilco.Connecteur.Host/
RUN dotnet restore Wilco.Connecteur.Host/Wilco.Connecteur.Host.csproj -r linux-x64
COPY Entities/ Entities/
COPY Wilco.Contrats/ Wilco.Contrats/
COPY Wilco.Connecteur/ Wilco.Connecteur/
COPY Wilco.Connecteur.Host/ Wilco.Connecteur.Host/
# Published version (publish.sh) compiled into the assembly: it is the one the connector announces and the update compares.
ARG VERSION=dev
RUN case "$VERSION" in [0-9]*) version="-p:Version=$VERSION" ;; *) version="" ;; esac \
    && dotnet publish Wilco.Connecteur.Host/Wilco.Connecteur.Host.csproj -c $BUILD_CONFIGURATION -r linux-x64 --no-self-contained \
    --no-restore -p:UseAppHost=false $version -o /app/publish

FROM base AS final
WORKDIR /app
# Files owned by root, read-only for app; no exposed port (outgoing connection only).
COPY --from=build /app/publish .
# VM vault (named volume): only writable folder, owned by app, 0700.
RUN mkdir -p /var/lib/wilco-connecteur && chown app:app /var/lib/wilco-connecteur && chmod 700 /var/lib/wilco-connecteur
# Same command as in the image of the Rust version: the compose file names the program of neither.
RUN printf '#!/bin/sh\nexec dotnet /app/Wilco.Connecteur.Host.dll "$@"\n' > /usr/bin/wilco-connecteur && chmod 755 /usr/bin/wilco-connecteur
USER app
ENTRYPOINT ["dotnet", "Wilco.Connecteur.Host.dll"]
