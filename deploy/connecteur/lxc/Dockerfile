# LXC template of the wilco connector (Debian 13, systemd): built by Docker, without root or debootstrap, then exported as .tar.zst
# by build.sh. Build context: the repository root. UNprivileged container: no special /dev, no kernel module.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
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
# Self-contained binary (no .NET runtime to install in the container).
# Published version (build.sh) compiled into the assembly: it is the one the connector announces.
ARG VERSION=dev
RUN case "$VERSION" in [0-9]*) version="-p:Version=$VERSION" ;; *) version="" ;; esac \
    && dotnet publish Wilco.Connecteur.Host/Wilco.Connecteur.Host.csproj -c Release -r linux-x64 --self-contained \
    -p:PublishSingleFile=true --no-restore $version -o /out

FROM debian:trixie-slim
ARG VERSION=dev
LABEL org.opencontainers.image.title="wilco connector (LXC template)" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.licenses="AGPL-3.0-only"
# systemd as the container init; ifupdown and DHCP client for the network that Proxmox writes in /etc/network/interfaces;
# ICU, OpenSSL and zlib for the .NET binary.
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        systemd-sysv ca-certificates ifupdown isc-dhcp-client iproute2 libicu76 libssl3t64 zlib1g tzdata \
    && apt-get clean && rm -rf /var/lib/apt/lists/* /var/log/apt/* /var/log/dpkg.log \
    && groupadd --system --gid 1654 wilco \
    && useradd --system --uid 1654 --gid wilco --home-dir /nonexistent --no-create-home --shell /usr/sbin/nologin wilco \
    && install -d -o wilco -g wilco -m 750 /etc/wilco-connecteur \
    && ln -sf /usr/share/zoneinfo/Europe/Paris /etc/localtime && echo Europe/Paris > /etc/timezone \
    && : > /etc/machine-id
COPY --from=build --chown=root:root --chmod=755 /out/ /opt/wilco-connecteur/
COPY --chown=root:root --chmod=755 deploy/connecteur/lxc/wilco-connecteur /usr/local/bin/wilco-connecteur
COPY --chown=root:root --chmod=644 deploy/connecteur/lxc/wilco-connecteur.service /etc/systemd/system/wilco-connecteur.service
# "pct exec" only looks in /sbin, /bin, /usr/sbin and /usr/bin: the command must be there too. The network belongs to ifupdown: waiting for
# systemd-networkd, enabled by the Debian presets at the first start, would hold the service back for two minutes.
RUN printf '%s\n' "${VERSION}" > /opt/wilco-connecteur/VERSION \
    && ln -s /usr/local/bin/wilco-connecteur /usr/bin/wilco-connecteur \
    && systemctl mask systemd-networkd.service systemd-networkd.socket systemd-networkd-wait-online.service \
    && systemctl enable wilco-connecteur.service
CMD ["/sbin/init"]
