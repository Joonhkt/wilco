# Fake Proxmox VE: demo and tests only (docker compose --profile demo). Never in production.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY Wilco.FakePve/ Wilco.FakePve/
RUN dotnet publish Wilco.FakePve/Wilco.FakePve.csproj -c Release -r linux-x64 --no-self-contained \
    -p:UseAppHost=false -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
# Application files owned by root, read-only for app: a compromised process cannot rewrite its DLLs.
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://0.0.0.0:8006
EXPOSE 8006
USER app
ENTRYPOINT ["dotnet", "Wilco.FakePve.dll"]
