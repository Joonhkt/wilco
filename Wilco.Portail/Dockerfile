# Client portal: wilco-portail image, app user (non root), read-only file system (compose),
# only /data (SQLite) writable. No dependency on the core: only Wilco.Contrats is copied.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base

LABEL org.opencontainers.image.title="wilco portal" \
      org.opencontainers.image.licenses="AGPL-3.0-only"

WORKDIR /app
EXPOSE 7424 8443
RUN mkdir -p /data && chown app:app /data
# Fixed values of the stack (docker-compose.yml no longer carries any): SQLite database, certificates of the /sync link (portail-pki
# volume, read only), core fingerprint reloaded as soon as it changes, session folder. Support contact and thresholds: pushed by the
# core; client screens off without Portail__Ecrans__Certificat and Portail__Ecrans__Cle.
ENV Portail__Donnees=/data/portail.db \
    Portail__Sync__Certificat=/pki/portail.crt \
    Portail__Sync__Cle=/pki/portail.key \
    Portail__Sync__EmpreintesCoeurFichier=/pki/coeur.empreinte \
    Portail__Session__Dossier=/data/session \
    Portail__Identite__Mode=demo
USER app

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY Wilco.Contrats/ Wilco.Contrats/
COPY Wilco.Portail/ Wilco.Portail/
RUN dotnet publish Wilco.Portail/Wilco.Portail.csproj -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Wilco.Portail.dll"]
