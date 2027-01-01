# Settings {#parametres}

**Administration › Settings** sets the delays, thresholds, limits and options of {app}, without redeploying. Open it when a default value does not suit your infrastructure. Here you will find how to change a setting, then the full list, with the default, the bounds and the effect of each one.

![Settings](../images/parametres-1-en.png)

## At a glance {#en-resume}

- **[Change a setting](#modifier)**: change a value, then save it.
- **[Reading the page](#lire-la-page)**: find a setting, see the ones that changed and open their history.
- **[Operations](#operations-sur-les-vm-et-les-nuds)**, **[tasks](#taches-et-operations)** and **[connection to Proxmox](#connexion-a-proxmox)**: set the limits, the tracking and the delays.
- **[Security](#securite)**: set arming, [sign-in](#connexion) and the [application address](#adresse-application).
- **[Health](#sante)** and **[backups](#sauvegardes-et-pbs)**: choose when to check and from which threshold to alert.
- **[Notifications](#notifications)**: choose the events that alert people and compose the [report email](#mail-de-rapport).
- **[Interface](#interface)** and **[brand](#marque)**: adapt the display, the themes, the name and the logo.

## Change a setting {#modifier}

It takes three actions, and nothing applies before you save.

1. Open **Administration › Settings** and click the theme's tile (or type the setting in **Search**).
2. Change the value: **−** / **+**, switch, list or text. An orange dot marks a changed value; **reset** gives back the default.
3. Click **Save** in the changes bar (**Cancel** goes back to the values in use).

The page then the API check the value, and a refusal says why. A “**restart required**” setting waits for an API restart.

## Reading the page {#lire-la-page}

The page holds almost a thousand settings. Here is how to find the right one, see who changed it and share its address.

- The themes are grouped under **Users**, **Operations** and **Design**. A chip counts the changed settings.
- The **search** covers the label, the explanation, the group and the key.
- **Changed** keeps only the settings that were changed. **Ignored** shows the values this version refuses: the default applies, and **Set** brings them back to the allowed bound.
- **History**, on a changed row, opens the [audit log](taches-audit.md) of the setting, with the values before and after.
- **Copy the link** copies the setting's address (`/settings?p=sante.seuils.ram-noeud`). A search has its own too (`/settings?q=ram`).
- Everything is stored in the database. No environment variable changes a setting: the server only keeps the bootstrap ([Installation](installation.md)).
- The **Operations** theme also manages the **team SSH keys**, offered by Cloud-init, and the cloud-init images. Each image has its switch and a template number given automatically. The templates refresh by themselves, on the chosen day and time, with a catch-up.

## All settings {#tous-les-parametres}

Each group of the page has its table, in the same order. A setting's key is also used by the `/api/settings/<key>` API.

### Brand {#marque}

This group gives the application its name, its logo and its support link (white label), chosen at the [first launch](premiers-pas.md#assistant-de-premiere-installation). The logo is an SVG or a PNG of 1 MB at most, sent at once. An SVG with a script is refused. **Remove** puts the default logo back.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Name and logo: application name | `identite.nom` | `wilco` | 60 characters at most | Name shown everywhere: page titles, sidebar, sign-in, emails, notifications and comments left on Proxmox. |
| Links: support link | `identite.lien-support` | (empty) | 200 characters at most | Address shown on the sign-in page (“Need help”). Empty: no link. |

### Operations on VMs and nodes {#operations-sur-les-vm-et-les-nuds}

Here you will find the limits of the actions on VMs, of the inventory's bulk actions and of the moves made by the [tools](outils.md). [Node maintenance](outils.md#maintenance-dun-noeud), Ceph, the SDN and storage have their settings here too.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Parallel moves (offered by default) | `operations.migrations.parallele-defaut` | 2 at a time | 1 to 50 | Simultaneous migrations offered (evacuation, maintenance, rebalancing). |
| Parallel moves (maximum) | `operations.migrations.parallele-max` | 10 at a time | 1 to 50 | Ceiling of simultaneous moves in one operation. |
| VMs at most in a bulk action | `operations.actions-groupees.max-vm` | 50 VMs | 1 to 500 | VMs that can be selected at most for an inventory bulk action. |
| Parallel bulk actions | `operations.actions-groupees.parallele` | 5 at a time | 1 to 20 | VMs handled at the same time by a bulk action. |
| Clean VM shutdown: timeout | `operations.arret.delai` | 180 s | 10 to 3600 | Time given to a VM to shut down cleanly; beyond that, the task fails and the VM stays on. Same time to see it running again after a restart. |
| VM IP addresses read: timeout | `operations.agent.delai` | 5 s | 1 to 60 | Time given to the QEMU agent to give a VM's IPs when its page opens. |
| VM backup list: timeout per storage | `operations.sauvegardes.delai-liste` | 120 s | 10 to 900 | Time given to Proxmox to list a backup storage (Backups tab). |
| VM backup list: kept for | `operations.sauvegardes.cache-liste` | 30 s | 0 to 600 | How long the backup list (and the folders of a browsed backup) read from Proxmox is reused: one read serves the VM page, its tabs and other people. Cleared after a backup, restore or delete. 0: read on every display. |
| Putting under HA: restarts in place | `operations.ha.max-restart` | 1 time | 0 to 10 | Restarts of a VM on its node before moving it (max_restart of VMs put under HA in a group). |
| Putting under HA: moves | `operations.ha.max-relocate` | 1 time | 0 to 10 | Moves of a VM to another node after the restarts fail (max_relocate of VMs put under HA in a group). |
| HA repair: manager wait | `operations.ha.repair-wait` | 60 s | 10 to 600 | Longest wait, after removing an HA service in error, for the HA manager to forget it before adding it back with the same options. |
| Waiting operation: maximum duration | `operations.verrou.attente-max` | 240 min | 5 to 1440 | Time an operation waits for a locked VM to be released, or for the silent node of its task to come back; beyond that, it is abandoned. |
| Waiting operation: lock re-read | `operations.verrou.relecture` | 15 s | 1 to 300 | Interval between two reads of a VM's lock and its estimated release time, or of a task whose node is silent. |
| Relocate: VMs at the same time (maximum) | `operations.demenager.parallele-max` | 3 at a time | 1 to 20 | Cap offered in the Relocate window; one VM at a time by default. |
| Relocate: reminder of the original | `operations.demenager.rappel` | 7 days | 1 to 365 | Days before the reminder (notification and mail) of the original VM kept stopped; it is never deleted on its own. |
| Relocate through the PBS: estimated rate | `operations.demenager.debit-pbs` | 100 MB/s | 1 to 10000 | Backup and restore rate, to announce the downtime of a move through the shared PBS. |
| Relocate: reminder check | `operations.demenager.rappel-relecture` | 60 min | 5 to 1440 | Interval between two searches for originals due for their reminder. |
| VM IPs: from | `operations.nouvelle-vm.ip-debut` | 2 | 1 to 254 | Last number of a VM's first IP (New VM, Clone, Relocate); below it, the IP is refused. |
| VM IPs: to | `operations.nouvelle-vm.ip-fin` | 254 | 1 to 254 | Last number of a VM's last IP (included); above it, the IP is refused. Never before “VM IPs: from”. |
| New VM: start of the DHCP range | `operations.nouvelle-vm.dhcp-debut` | 151 | 2 to 254 | Last number of the IP from which addresses go to DHCP. |
| New VM: end of the DHCP range | `operations.nouvelle-vm.dhcp-fin` | 199 | 2 to 254 | Last number of the IP left to DHCP (included). End before start: no range. |
| New VM: proposed vCPUs | `operations.nouvelle-vm.vcpu` | 2 vCPUs | 1 to 64 | vCPUs offered when creating a VM (editable). |
| New VM: proposed RAM | `operations.nouvelle-vm.ram` | 4 GB | 1 to 512 | RAM offered when creating a VM (editable). |
| New VM: proposed disk size | `operations.nouvelle-vm.disque` | 50 GB | 8 to 4096 | Disk size offered when creating a VM (editable); the storage must have that room. |
| New VM: disk step | `operations.nouvelle-vm.pas-disque` | 5 GB | 1 to 100 | Size added or removed by the disk's + / − arrows. |
| New VM: RAM step | `operations.nouvelle-vm.pas-ram` | 1 GB | 1 to 64 | RAM added or removed by the RAM's + / − arrows. |
| Cloud-init: proposed user | `operations.nouvelle-vm.cloud-init-utilisateur` | `debian` | 32 characters at most | Account offered in the Cloud-init window when the VM has none. |
| Cloud-init: proposed DNS servers | `operations.nouvelle-vm.cloud-init-dns` | (empty) | 200 characters at most | DNS servers offered when the VM has none, separated by commas. Empty: the node's. |
| Cloud-init: proposed search domain | `operations.nouvelle-vm.cloud-init-domaine` | (empty) | 253 characters at most | Search domain offered when the VM has none. Empty: the node's. |
| Cloud-init: package update offered | `operations.nouvelle-vm.cloud-init-mise-a-jour` | Enabled | — | Ticked by default: packages are updated at first boot. |
| Ready to use: wait for the IP | `operations.nouvelle-vm.attente-ip` | 180 s | 0 to 1800 | New VM from a ready-to-use template: time left to the QEMU agent to give the IP of the started VM ("ready: IP"); 0: no wait. |
| ISO: storage | `operations.iso.stockage` | (empty) | 64 characters at most | Storage where the ISO page uploads images. Empty: the one that already holds the most. |
| ISO: maximum upload size | `operations.iso.taille-max` | 10 GB | 1 to 100 | Maximum size of an ISO uploaded from your computer. |
| ISO: upload timeout | `operations.iso.delai-envoi` | 60 min | 5 to 600 | Time given to an upload from your computer to Proxmox. |
| ISO: system disk margin | `operations.iso.marge-systeme` | 10 % | 1 to 50 | Share of the node's system disk left free after an upload (the file goes through it before the storage). |
| ISO: move timeout | `operations.iso.delai-deplacement` | 120 min | 5 to 1440 | Time given to an ISO moved or copied to another storage (copy and checksum check), per ISO. |
| ISO: target storage margin | `operations.iso.marge-deplacement` | 5 % | 0 to 50 | Share of the target storage left free after an ISO move or copy. |
| ISO: VirtIO drivers address | `operations.iso.pilotes-virtio` | `https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/stable-virtio/virtio-win.iso` | 500 characters at most | Address offered by “VirtIO drivers” (downloaded by Proxmox). |
| ISO: storage contents kept | `operations.iso.contenu-garde` | 30 s | 0 to 600 | The ISO page reuses the file list of each storage read less than this delay ago; an upload, a deletion, a rename or “Refresh” reads it again. 0: read on every opening. |
| Helper-Scripts: catalog address | `operations.helper-scripts.source` | `https://db.community-scripts.org/api/collections/script_scripts/records` | 500 characters at most | Catalog of community-scripts scripts (PocketBase format), read again every night and kept. |
| Helper-Scripts: re-read time | `operations.helper-scripts.heure` | 3 am | 0 to 23 | Time of the catalog read, every night (server time). |
| Helper-Scripts: retry | `operations.helper-scripts.nouvel-essai` | 60 min | 5 to 1440 | Delay before reading the catalog again after a failure (address unreachable, unreadable answer). |
| Helper-Scripts: pages read at most | `operations.helper-scripts.pages-max` | 10 pages | 1 to 50 | Catalog pages read at each read (200 scripts per page). |
| Helper-Scripts: maximum script duration | `operations.helper-scripts.duree-max` | 30 min | 5 to 240 | Beyond that, the script is stopped on the node and the operation ends in failure. |
| Cloud-init: offered images | `operations.modeles.images` | `debian-12=9201, ubuntu-2404=9202, rocky-9=9203` | 500 characters at most | The images offered when creating a VM. The template's number is given automatically, the same on each datacenter. |
| Cloud-init: templates refreshed automatically | `operations.modeles.rafraichir` | Enabled | — | A newer image is downloaded and the template recreated under the same number, on the set day and time. Test datacenters only: in production, in one click with arming. |
| Cloud-init: refresh day | `operations.modeles.jour` | Sunday | — | Day of the automatic refresh. |
| Cloud-init: refresh time | `operations.modeles.heure` | 4 am | 0 to 23 | Time of the automatic refresh (server time). |
| Cloud-init: missed refresh started within | `operations.modeles.rattrapage` | 6 h | 1 to 72 | API stopped at refresh time: it starts on its restart within this delay, never after. |
| Cloud-init: old template kept | `operations.modeles.ancien` | 7 d | 1 to 90 | A refreshed template is first copied under another number, deleted after this delay. |
| Cloud-init: image date read again every | `operations.modeles.relecture` | 12 h | 1 to 168 | Date of the latest published image, read on the official site. |
| Cloud-init: date read timeout | `operations.modeles.delai-lecture` | 10 s | 2 to 60 | Time given to the official site to give the date of its latest image; beyond that, it stays unknown. |
| Templates: snippets storage | `operations.modeles.stockage-snippets` | (empty) | 64 characters at most | Storage (“snippets” content) where the QEMU agent is put for VMs created from a Linux cloud-init template. Empty: nothing is put. |
| Cloud-init: free user-data size | `operations.modeles.user-data-max` | 16 KB | 1 to 64 | Largest #cloud-config pasted in a VM's Cloud-init window. |
| Ready to use: official cloud images | `operations.modeles.pret.sources` | `debian Debian https://cloud.debian.org/images/cloud/ {c}/latest/debian-{v}-genericcloud-amd64.qcow2 {c}/latest/SHA512SUMS debian 0 ; ubuntu Ubuntu https://cloud-images.ubuntu.com/releases/ {v}/release/ubuntu-{v}-server-cloudimg-amd64.img {v}/release/SHA256SUMS ubuntu 0 ; alma AlmaLinux https://repo.almalinux.org/almalinux/ {v}/cloud/x86_64/images/AlmaLinux-{v}-GenericCloud-latest.x86_64.qcow2 {v}/cloud/x86_64/images/CHECKSUM almalinux 1 ; rocky Rocky https://dl.rockylinux.org/pub/rocky/ {v}/images/x86_64/Rocky-{v}-GenericCloud-Base.latest.x86_64.qcow2 {v}/images/x86_64/Rocky-{v}-GenericCloud-Base.latest.x86_64.qcow2.CHECKSUM rocky 1` | 1500 characters at most | One line per system, separated by ";": id, name, index, image, checksums, account, agent (1 if included), separated by spaces ({v} version, {c} Debian code name). Versions read on the index, checksum verified by the node. |
| Ready to use: versions offered per system | `operations.modeles.pret.versions` | 2 | 1 to 5 | Number of most recent versions offered for each system. |
| Ready to use: QEMU agent wait | `operations.modeles.pret.attente-agent` | 180 s | 30 to 900 | Time given to the QEMU agent of a started copy to answer, before its cleaning. |
| Ready to use: Windows install, at most | `operations.modeles.pret.windows-duree` | 150 min | 20 to 360 | Unattended install, tools, cloudbase-init and sysprep: beyond, the step fails and the VM is to be seen in its console. |
| Ready to use: Windows install idle | `operations.modeles.pret.windows-immobile` | 20 min | 0 to 120 | Windows that barely writes to its disk for this long is waiting on screen (edition, key, language): the step fails without waiting for the maximum duration. 0: no watch. |
| Ready to use: writes of an active Windows install | `operations.modeles.pret.windows-immobile-mo` | 50 MB | 1 to 10000 | Below this volume written to disk during the "Windows install idle" duration, the install is seen as stopped. |
| Ready to use: search for leftover answer ISOs | `operations.modeles.pret.purge-reponse` | 60 min | 10 to 1440 | Every N minutes (and at startup), Windows answer ISOs (administrator password) left on a storage beyond the setup duration are deleted (arming veto, audit). |
| Ready to use: disk of a Windows template | `operations.modeles.pret.windows-disque` | 60 GB | 32 to 2048 | Disk size of a Windows template installed from an ISO. |
| Ready to use: cloudbase-init address | `operations.modeles.pret.cloudbase-url` | `https://cloudbase.it/downloads/CloudbaseInitSetup_Stable_x64.msi` | 500 characters at most | MSI installer downloaded by Windows during setup; its Cloudbase Solutions signature is verified. |
| Ready to use: cloudbase-init SHA-256 checksum | `operations.modeles.pret.cloudbase-sha256` | (empty) | 64 characters at most | Expected checksum of the installer, verified on top of its signature. Empty: signature only. |
| Ready to use: disk of a Linux template | `operations.modeles.pret.linux-disque` | 20 GB | 4 to 2048 | Disk size of a template made from a cloud image: the image disk is grown up to it. |
| Services: datacenters read | `operations.services.datacenters` | `*` | 400 characters at most | Datacenters whose VM services are read (names separated by commas, * for all, empty: none). |
| Services: re-read | `operations.services.intervalle` | 24 h | 1 to 168 | Interval of the read of all VMs, in the background; a new VM is read as soon as it appears. |
| Packages: pending updates | `operations.paquets.en-attente` | 24 h | 1 to 720 | Interval of the read of each VM's pending updates (apt list --upgradable, dnf check-update), done with its software. |
| Packages: cut accepted during an update | `operations.paquets.suivi.coupure` | 15 min | 1 to 240 | Time without being able to read the output of an update (node or tunnel cut, QEMU agent restarting) before the follow-up stops; the update itself goes on in the VM. |
| Windows Update: agent wait | `operations.paquets.windows.attente-agent` | 20 min | 1 to 120 | After a reboot asked by Windows, wait for the QEMU agent at most; beyond that, the follow-up stops and says so (nothing is undone). |
| Windows Update: reboots at most | `operations.paquets.windows.redemarrages` | 3 reboots | 0 to 10 | Reboots done at most by a Windows update (“Restart at the end if needed” ticked), before leaving the rest. |
| Windows Update: total duration | `operations.paquets.windows.duree` | 3 h | 1 to 24 | Duration at most of a Windows update, reboots included; beyond that, the follow-up stops and says so. |
| Services: follow-up when idle | `operations.services.avancement.repos` | 30 s | 5 to 300 | Interval at which the Services report asks for progress while no read is running (2 s during a read). |
| Services: retry | `operations.services.nouvel-essai` | 60 min | 5 to 1440 | Delay before reading again a VM that stayed unreadable (agent missing, node script to update…). |
| Services: custom types | `operations.services.types` | (empty) | 1000 characters at most | Types placed first in Reports › Services, each in its own card: “Name: ports or words of the name”, separated by “;” (“Monitoring: 9100, 9090”). Empty: none. |
| Services: new or gone | `operations.services.nouveau` | 24 h | 1 to 720 | Period during which a service that appeared is called “new”, and a service that no longer listens “gone”. |
| Services: nodes read at a time | `operations.services.simultanees` | 4 nodes | 1 to 20 | Nodes read at the same time; each reads its VMs one after the other. |
| Links: forget delay | `operations.liens.oubli` | 7 d | 1 to 90 | A link between services not seen again within this delay disappears from the Links view and the VM page. |
| Links: named addresses | `operations.liens.adresses` | (empty) | 1000 characters at most | Addresses outside VMs shown by their name in the links (“Guacamole=172.21.3.5, Supervision=172.21.3.8”). |
| Links: {app} address (forced) | `operations.liens.wilco-adresse` | (empty) | 45 characters at most | Address shown under “{app}” in the links. Empty: read on a node through the SSH key (script up to date). |
| Links: {app} address read | `operations.liens.wilco-lecture` | 60 min | 0 to 1440 | Interval of the read, on a node reached through the SSH key, of the address {app} connects from; 0: never. |
| Links: firewall read | `operations.liens.pare-feu` | 15 min | 0 to 1440 | Interval of the read of current connections on the firewalls (Stormshield, pfSense, Shorewall); 0: never. |
| Links: connections read per firewall | `operations.liens.pare-feu-max` | 5000 connections | 100 to 50000 | Number of connections read at most at each read of a firewall. |
| Vulnerabilities: OSV database | `operations.failles.osv` | `https://api.osv.dev` | 200 characters at most | Address of the OSV vulnerability database API (free, no key), read every night for the VMs' packages and software. |
| Vulnerabilities: OSV site | `operations.failles.osv-site` | `https://osv.dev` | 200 characters at most | Address of the OSV site opened by a vulnerability's “OSV” link. |
| Vulnerabilities: end-of-life database | `operations.failles.fin-de-support` | `https://endoflife.date` | 200 characters at most | Address of endoflife.date (end of support of each version, recommended version). |
| Vulnerabilities: KEV database | `operations.failles.kev` | `https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json` | 200 characters at most | Address of CISA's KEV list (vulnerabilities used in attacks elsewhere, free, no key), read again every night: "known attacks" and the "Real risk" sort. |
| Vulnerabilities: EPSS database | `operations.failles.epss` | `https://api.first.org/data/v1/epss` | 200 characters at most | Address of FIRST's EPSS API (exploitation probability of each CVE, free, no key), asked in batches of 100 CVEs every night. |
| Vulnerabilities: MSRC database | `operations.failles.msrc` | `https://api.msrc.microsoft.com` | 200 characters at most | Address of Microsoft's security update API (CVRF, free, no key), read every night for Windows VMs: vulnerabilities of missing KBs. |
| Vulnerabilities: database timeout | `operations.failles.delai` | 20 s | 2 to 300 | Wait for an answer from OSV or endoflife.date; beyond it, the last read is kept, dated. |
| Vulnerabilities: re-read hour | `operations.failles.heure` | 4 h | 0 to 23 | Hour of the nightly re-read of vulnerabilities and ends of support; a new VM is read within the minute. |
| Vulnerabilities: critical from | `operations.failles.critique` | 9 | 0.1 to 10 | CVSS score from which a vulnerability is critical. |
| Vulnerabilities: audit entries read for "My VMs" | `operations.failles.createurs-entrees` | 20000 entries | 1000 to 200000 | Audit log entries (VM creations and deletions, the most recent) read at most to find the VMs created by the person; beyond that, the oldest have no known creator. |
| Vulnerabilities: high from | `operations.failles.haute` | 7 | 0.1 to 10 | CVSS score from which a vulnerability is high. |
| Vulnerabilities: medium from | `operations.failles.moyenne` | 4 | 0.1 to 10 | CVSS score from which a vulnerability is medium; below, low. |
| Vulnerabilities: short list rows | `operations.failles.liste-courte` | 50 vulnerabilities | 5 to 500 | Vulnerabilities shown at most under the known attacks, in the VM page and the Vulnerabilities report; all of them in “More detail”. |
| Vulnerabilities: recommended version margin | `operations.failles.marge` | 6 months | 0 to 60 | “What to do” recommends the oldest version still supported for at least this number of months. |
| Vulnerabilities: system end of support near | `operations.failles.os-fin-proche` | 90 days | 0 to 730 | A system or software whose support ends within this many days shows “end of support in N days” (0: never), everywhere (Vulnerabilities, VM sheet, Inventory). |
| Vulnerabilities: local end-of-support dates | `operations.failles.os-dates` | `pfsense 2.4 fini; pfsense 2.5 fini; pfsense 2.6 fini; pfsense 2.7 fini; truenas-core 12.0 fini; truenas-core 13.0 fini; windows-client 7 2020-01-14; windows-client 8 2016-01-12; windows-client 8.1 2023-01-10; windows-client 10 2025-10-14` | 1000 characters at most | End-of-support dates for systems endoflife.date does not track (pfSense, TrueNAS CORE, Windows 7 to 10): “product branch date” or “product branch ended”, separated by “;”. |
| Vulnerabilities: packages with their own support | `operations.failles.support-propre` | `php, mariadb, mysql, postgresql, nodejs, dotnet` | 400 characters at most | Software whose end of support counts even when installed by the distribution (otherwise: “follows the system”), comma-separated. |
| Vulnerabilities: ignored packages | `operations.failles.ignores` | `linux-*, kernel, kernel-*` | 400 characters at most | Packages whose vulnerabilities are not read (“linux-*”: the kernel, followed by Updates), comma-separated. |
| Vulnerabilities: records read per pass | `operations.failles.fiches` | 3000 vulnerabilities | 100 to 50000 | Vulnerability records read at most per pass (once read, a record is kept); the rest are read on the next pass. |
| Vulnerabilities: records read at once | `operations.failles.simultanees` | 8 vulnerabilities | 1 to 32 | Vulnerability records requested from OSV at the same time. |
| Docker: stacks folder | `operations.docker.dossier` | `/opt/stacks` | 250 characters at most | Compose stacks folder offered when connecting a Docker host. |
| Docker: connection timeout | `operations.docker.connexion` | 10 s | 2 to 120 | SSH connection timeout to a Docker host. |
| Docker: action duration | `operations.docker.action` | 15 min | 1 to 120 | Maximum duration of an action on a stack or a container (update included). |
| Docker: hosts read at a time | `operations.docker.simultanes` | 6 hosts | 1 to 20 | Docker hosts read at the same time by the Docker page. |
| Docker: background re-read | `operations.docker.lecture-fond` | 60 s | 15 to 3600 | Interval of the background read of Docker hosts: Docker pages show the last read without waiting for SSH. |
| Docker: log lines | `operations.docker.journaux` | 200 lines | 10 to 5000 | Last lines shown when opening the logs of a stack or a container. |
| Docker: file size | `operations.docker.fichier` | 256 KB | 16 to 4096 | Maximum size of compose.yaml or .env saved from {app}. |
| Docker and SSH: read size | `operations.docker.lecture-max` | 4 MB | 1 to 64 | Maximum size read per command from a Docker host or a node over SSH (compose.yaml, .env, container list); beyond that, the read is cut. |
| Docker: web interface probe | `operations.docker.web-essai` | 2 s | 1 to 30 | Probe timeout of a published port (https then http) to know whether it has a web interface to open. |
| Docker: web interfaces re-read | `operations.docker.web-relecture` | 30 min | 1 to 1440 | Period during which the result of probing a published port is kept before being redone. |
| Docker: input size | `operations.docker.message` | 64 KB | 4 to 1024 | Maximum size of a message from the browser to a container's terminal (paste); beyond that, the session is closed. |
| Docker: allowed private addresses | `operations.docker.adresses-permises` | (empty) | 1000 characters at most | Host names or networks (CIDR) of the private network where a new stack's compose.yaml may be read, separated by commas. Empty: the whole private network is refused; the Internet stays allowed. |
| Docker: update check timeout | `operations.docker.maj-delai` | 20 s | 2 to 120 | Time the registry has to answer, per image, when checking a Docker host for updates (nothing is pulled or restarted). |
| Maintenance: checks interval | `maintenance.attente.intervalle` | 10 s | 1 to 120 | Time between two reads of the expected state during a node's maintenance. |
| Maintenance: node stop timeout | `maintenance.noeud.delai-arret` | 10 min | 1 to 60 | Time given to the node to shut down after the request; beyond that, the step fails. |
| Maintenance: node return timeout | `maintenance.noeud.delai-retour` | 20 min | 2 to 120 | Time given to the restarted node to come back into the cluster. |
| Maintenance: return tests interval | `maintenance.retour.intervalle-essai` | 5 s | 1 to 60 | Time between two ping or connection tests to the rebooted node. |
| Maintenance: return test timeout | `maintenance.retour.delai-essai` | 2 s | 1 to 30 | Time given to a ping or a connection before counting it as unanswered. |
| Maintenance: wait for RAM before a return | `maintenance.retour.attente-ram` | 5 min | 0 to 60 | VM that does not fit yet on the node back (RAM not freed yet): its return is tried again on its own during this delay, then it stays where it is. 0: no try. |
| Maintenance: time between two tries of a return | `maintenance.retour.reessai-ram` | 30 s | 5 to 600 | Time between two readings of the node RAM for a VM that could not come back yet. |
| Maintenance: hint without ping | `maintenance.retour.conseil-ping` | 8 min | 1 to 120 | Time without ping reply, from the start of the return, before advising to check the node's power and network cables. |
| Maintenance: hint without SSH | `maintenance.retour.conseil-ssh` | 3 min | 1 to 120 | Time without SSH after the ping reply before offering the node's IPMI. |
| Maintenance: hint without Proxmox | `maintenance.retour.conseil-proxmox` | 3 min | 1 to 120 | Time without the Proxmox services after SSH is back before offering the node's shell. |
| Maintenance: unanswered tests that prove the stop | `maintenance.arret.echecs-preuve` | 2 tests | 2 to 10 | Pings or connections in a row without an answer that prove a node is stopped; an answer resets the count. |
| Maintenance: lines read from a task log | `maintenance.tache.lignes-journal` | 500 lines | 50 to 5000 | Lines of a stopped Proxmox task log read back to know whether the target was cleaned up. |
| Maintenance: screenshots interval | `maintenance.ecran.intervalle` | 15 s | 5 to 300 | Time between two screenshots of the server through its IPMI (iDRAC) while a node stops and comes back. |
| New node: network rollback | `hotes.nouveau.reseau.retour` | 120 s | 30 to 900 | Without “Keep” within this time (or if access is lost), the new node goes back to its previous network configuration by itself. |
| New node: default NTP servers | `hotes.nouveau.ntp` | `pool.ntp.org` | 200 characters at most | NTP servers set when the other nodes' cannot be read (comma-separated). |
| New node: default DNS | `hotes.nouveau.dns` | (empty) | 200 characters at most | Search domain then one to three DNS servers ("domain,server,server"), set when no node has a DNS to copy. Empty: no DNS suggested. |
| Maintenance: time for Ceph to be healthy again | `maintenance.ceph.delai` | 30 min | 1 to 240 | Time given to Ceph to get back to active+clean before removing noout. |
| Corosync links: quorum wait after each node | `maintenance.corosync.verification` | 30 s | 10 to 300 | After a corosync link changes on a node, time given to quorum to come back as before; beyond it, automatic rollback. |
| Node network: automatic return | `noeuds.reseau.retour` | 90 s | 30 to 900 | After "Apply" on a node's Network tab, the previous configuration comes back by itself after this delay, unless "Keep". |
| Server scripts: wait at startup | `noeuds.scripts-auto.delai` | 60 s | 0 to 3600 | With WILCO_SCRIPTS_AUTO=true in the docker compose, {app} waits this long after it starts, then updates the servers' scripts once. |
| Firewall: automatic return | `parefeu.retour.secondes` | 60 s | 30 to 900 | Before each firewall change, the node keeps the previous one and restores it by itself after this delay, unless {app} still reaches it (8006 and 22). |
| Firewall: wait before the check | `parefeu.retour.attente` | 15 s | 12 to 120 | After a firewall change, {app} waits this delay (Proxmox applies it every 10 s) then checks it still reaches each node. |
| Disk encryption: reread | `noeuds.chiffrement.cache` | 60 min | 1 to 1440 | The hardware encryption (SED) of each disk, read through the SSH key, is kept this long before being read again. |
| Maintenance: quorum / Ceph guard interval | `maintenance.garde.intervalle` | 30 s | 1 to 600 | Interval at which the guard reads the quorum and Ceph again. |
| Maintenance: maximum wait of the quorum / Ceph guard | `maintenance.garde.attente-max` | 1800 s | 0 to 14400 | Time given to the cluster to get back to normal, then the guard notifies and waits. 0: at once. |
| Maintenance: worsenings before asking | `maintenance.garde.aggravations` | 2 times | 1 to 20 | Worsenings (health, OSDs, PGs, objects) after which the guard stops waiting. |
| Maintenance: Ceph reads before asking | `maintenance.ceph.lectures` | 3 reads | 1 to 10 | An unreadable Ceph is read again this many times; then you are asked. |
| Maintenance: interval between Ceph reads | `maintenance.ceph.relecture` | 20 s | 1 to 300 | Time between two reads of an unreadable Ceph. |
| Maintenance: ask Ceph before stopping a node | `maintenance.ceph.arret-sur` | Enabled | — | Before a reboot or a shutdown, the guard asks Ceph whether the OSDs and the monitor of the node can stop (ok-to-stop, through the SSH key); a refusal makes it wait like a degraded PG. Without the key, the usual checks decide alone. |
| Maintenance: hand the active MDS over to a standby | `maintenance.ceph.mds-bascule` | Enabled | — | Before a reboot or a shutdown, the active MDS of the node hands over to a standby MDS (through the SSH key): CephFS does not pause. Without a standby, the maintenance says so and goes on. |
| Zone by zone: nodes rebooted together at most | `maintenance.zone.noeuds-max` | 4 nodes | 2 to 16 | Whole cluster, “Zone by zone”: a zone with more nodes is handled in several passes. |
| Maintenance: wait for a migration run by HA | `maintenance.ha.delai` | 30 min | 1 to 240 | Time given to a migration led by HA before the step fails. |
| Maintenance: tries of a migration | `maintenance.migration.essais` | 3 tries | 2 to 10 | A failed migration is started again, except for a certain refusal (storage, snapshot); then you are asked. |
| Maintenance: wait for the VM after a migration | `maintenance.migration.verification` | 30 s | 0 to 600 | After each migration of a running VM, time given to the VM to be seen running on its new node; beyond it, the step warns and the summary names it. 0: a single try. |
| Maintenance: parallel migrations with local disks (max) | `maintenance.migration.disques-locaux-parallele` | 3 migrations | 1 to 8 | At first, this many migrations with local disks at once; one fewer after each failure caused by load, down to 1. |
| Maintenance: servers read together by the cluster test | `maintenance.test.serveurs-paralleles` | 4 servers | 1 to 16 | “Test without changing anything” on the whole cluster: this many servers read at the same time (reads only). |
| Maintenance: VMs named per reason | `maintenance.verifications.vm-nommees` | 3 VMs | 1 to 50 | Names of VMs that cannot migrate quoted per reason in the maintenance wizard; “(+N)” counts the others. |
| Maintenance: migrate local disks up to | `maintenance.disques-locaux.migrer-jusqu-a` | 100 GB | 0 to 100000 | All nodes: a VM on local disk is migrated by default up to this total of local disks, left in place and shut down above it. |
| Maintenance: estimated local disk throughput | `maintenance.disques-locaux.debit` | 100 MB/s | 1 to 10000 | Throughput used to estimate how long a migration with its local disks takes, shown in the maintenance wizard. |
| Maintenance: package changelog lines | `maintenance.paquets.journal-lignes` | 30 lines | 5 to 200 | Lines at most of the latest changelog entry of a package, shown on click in the updates. |
| Maintenance: tries to shut down a VM | `maintenance.arret-vm.essais` | 3 tries | 2 to 10 | Clean shutdowns, the last one forced; if the VM still runs, you are asked to stop it. |
| Maintenance: maximum RAM on receiving nodes | `maintenance.ram.plafond` | 95 % | 50 to 100 | RAM used at most on a node that receives the VMs of a maintenance or an evacuation; may exceed the Health threshold for the duration of the work, never the datacenter's critical one. |
| Maintenance: RAM above which you are asked | `maintenance.ram.plafond-question` | 95 % | 50 to 100 | A VM the plan does not place is tried when its turn comes, on the RAM read again: a node that holds it under this ceiling receives it; otherwise you are asked (no answer: the HA, or the request's choice). |
| Maintenance: RAM guard-rail, never exceeded | `maintenance.ram.garde-fou` | 99 % | 50 to 100 | No migration of a maintenance starts if it would put the receiving node above it, even on “Try anyway”: {app} stops before, says so in the step and the audit, and asks again for that VM. |
| Maintenance: wait for an answer per VM | `maintenance.question.attente` | 15 min | 1 to 1440 | Wait for an answer to the question asked for a VM that does not fit under the ceiling; after that, the default choice is taken and audited (the HA, otherwise the request's choice), for the next VMs too. |
| Maintenance: maximum age of a resume | `maintenance.reprise.delai` | 2 h | 1 to 72 | An interrupted maintenance can no longer be resumed after this delay, nor when a more recent maintenance touched the same node. |
| Maintenance: back up the host before the update | `maintenance.sauvegarde-hote.actif` | Enabled | — | “Back up the host” step before “Update”: copy of the node's configuration to the PBS, only if there are packages, if the host backup is set up and with no recent copy. Disabled: the step is no longer offered. |
| Maintenance: host copy recent enough | `maintenance.sauvegarde-hote.recente` | 24 h | 1 to 168 | A host copy more recent than this delay makes the “Back up the host” step unnecessary. |
| Maintenance: reads kept between two previews | `maintenance.apercu.garde` | 60 s | 0 to 600 | VM migration constraints kept to recompute the preview (node excluded) without reading everything again; the launch always reads again. |
| Maintenance: maximum update duration | `maintenance.mise-a-jour.delai` | 60 min | 5 to 480 | Maximum duration of a node's update, then manual action. |
| Purge old kernels before the update | `maintenance.noyaux.purger` | Enabled | — | Maintenance through the SSH key: if /boot lacks room, old kernels are purged just before apt; the step never blocks. |
| Maintenance: console silence before stopping | `maintenance.console.silence` | 600 s | 30 to 3600 | Console silent for this time: session closed, step becomes a manual action. |
| Maintenance: SSH connection timeout to a node | `maintenance.ssh.connexion` | 15 s | 3 to 120 | Connection timeout of the maintenance SSH key to a node; beyond that, the step becomes a manual action. |
| Maintenance: SSH keepalive | `maintenance.ssh.keepalive` | 30 s | 0 to 600 | Signal sent to the node during a long SSH command, so that a firewall does not cut it. 0: none. |
| Maintenance: wait for HA maintenance | `maintenance.ssh.ha-delai` | 10 min | 1 to 120 | Delay to see the node's HA agent in its new state after ha-manager; otherwise, manual action. |
| Certificates: wait for the new certificate | `maintenance.certificats.delai` | 5 min | 1 to 60 | Time given to a node to present its renewed certificate (interface reloaded); beyond that, the step fails. |
| Certificates: renew within | `maintenance.certificats.jours` | 30 days | 1 to 30 | Cluster › Renew certificates: only those expiring in less than this number of days are renewed (at most 30, ACME's threshold). |
| Maintenance: Semaphore project | `maintenance.semaphore.projet` | 0 | 0 to 1000000 | Semaphore project of the node update template (0: not offered). |
| Maintenance: Semaphore template "node update" | `maintenance.semaphore.template` | 0 | 0 to 1000000 | Template started to update a node (0: not set). The node's name goes through the variable below. |
| Maintenance: node Semaphore variable | `maintenance.semaphore.variable` | `pve_node` | 64 characters at most | Extra variable (extra_vars) that carries the node's name. |
| Maintenance: latest scheduling | `maintenance.programmation.jours` | 30 days | 1 to 365 | Days ahead at most to schedule a maintenance or an evacuation. |
| Maintenance: time offered for "Later" | `maintenance.programmation.heure` | 1 am | 0 to 23 | Night time offered by default to schedule a maintenance or an evacuation (the next one coming). |
| Maintenance: schedules check | `maintenance.programmation.intervalle` | 30 s | 10 to 600 | Time between two searches for scheduled maintenances whose time has come. |
| Scheduled actions: schedules check | `planificateur.actions.intervalle` | 30 s | 10 to 600 | Time between two searches for schedules whose time has come. |
| Scheduled actions: VMs run at the same time | `planificateur.actions.paralleles` | 4 VM | 1 to 32 | VMs whose action sequence runs in parallel in one run; each VM chains its actions one after the other. |
| Scheduled actions: tolerated delay | `planificateur.actions.retard` | 30 min | 1 to 1440 | Past this delay after the scheduled time (API stopped), the run is not started: it is recorded as refused. |
| Scheduled actions: run history | `planificateur.actions.historique` | 90 days | 7 to 3650 | How long runs (started or refused) are kept for the agenda; older ones are deleted. |
| Scheduled actions: actions per schedule | `planificateur.actions.max-actions` | 10 actions | 1 to 30 | Maximum number of actions in a schedule's sequence. |
| Change the CPU: VMs changed at the same time | `outils.cpu-masse.paralleles` | 2 VM | 1 to 10 | VMs whose CPU is written (and the VM restarted if asked) in parallel in one run of the tool. |
| Relaunch by migration: Ceph wait | `outils.qemu.attente-ceph` | 900 s | 0 to 7200 | Time spent waiting for a healthy Ceph (no error, no inactive PG) before each migration; past it, the VM is not migrated. |
| Relaunch by migration: disks moved up to | `outils.qemu.petits-disques` | 10 GB | 0 to 100 | VM that cannot be live-migrated: its Ceph disks are moved to a temporary storage and back if their total is not above this size (0: never). |
| Free host RAM: VMs at a time per node | `outils.ram.paralleles` | 2 VM | 1 to 8 | VMs of one node whose balloon is inflated at the same time in one run of the tool. |
| Free host RAM: cache drop level | `outils.ram.vidage` | 1 | 1 to 3 | Value written to /proc/sys/vm/drop_caches of a Linux VM: 1 the file cache only, 3 the metadata too (slower to rebuild). |
| Free host RAM: margin kept in the VM | `outils.ram.marge` | 10 % | 0 to 50 | Share of the RAM used in the VM added to the balloon target (doubled for Windows). |
| Free host RAM: minimum margin | `outils.ram.marge-min` | 512 Mo | 128 to 8192 | Margin kept at least in each VM, whatever its size. |
| Free host RAM: balloon wait | `outils.ram.attente` | 60 s | 10 to 600 | Time given to the balloon to reach its target before it is given back; without movement in this delay, the VM fails and its balloon is given back. |
| Free host RAM: suggested threshold per VM | `outils.ram.seuil-vm` | 2 Go | 0 to 64 | VMs ticked by default in the analysis: those with at least this reclaimable amount (adjustable in the window). |
| Free host RAM: node button threshold | `outils.ram.seuil-noeud` | 10 Go | 1 to 1024 | The RAM tile of a node page shows “Free” above this reclaimable amount. |
| Free host RAM: share of the plan for “done” | `outils.ram.part-faite` | 80 % | 10 to 100 | A VM that gives back less than this share of the planned amount is partial, with “Retry”. |
| Free host RAM: silent balloon driver | `outils.ram.pilote-muet` | 60 s | 10 to 3600 | A VM whose balloon driver has not sent its readings for this long is ignored by the analysis (driver missing or silent). |
| Free host RAM: agent tries at launch | `outils.ram.agent-essais` | 3 | 1 to 10 | Times the QEMU agent of a VM is queried at launch before it is called “agent missing or silent” (a slow Windows agent often answers on the 2nd try). |
| Free host RAM: pause between two agent tries | `outils.ram.agent-pause` | 3 s | 1 to 30 | Time left between two queries of the QEMU agent at launch. |
| Free host RAM: node measurement wait | `outils.ram.mesure-noeud` | 60 s | 5 to 600 | After the run, the used RAM of the node is read again until it moves, at most this delay; “measuring” is shown until then. |
| Free host RAM: VM data kept | `outils.ram.faits-gardes` | 60 s | 0 to 600 | Time during which the analysis reuses the data read from a VM (configuration, balloon, agent); past this delay, the last analysis is shown at once and then read again; the run always reads again. 0: read again at each opening. |
| Free host RAM: node recoverable re-read | `outils.ram.resume-noeud` | 120 s | 0 to 900 | The recoverable RAM shown on a node's RAM tile (one read per VM) is served at once, then re-read in the background past this delay; 0: read at each display. |
| Free host RAM: parallel analysis reads | `outils.ram.lectures-paralleles` | 16 VMs | 1 to 32 | VMs read at the same time by the analysis (configuration, balloon, agent); higher opens faster but loads the node more. |
| Scheduled actions: VMs per schedule | `planificateur.actions.max-vm` | 200 VMs | 1 to 500 | Maximum number of VMs targeted by a schedule. |
| Scheduled actions: wait for a started node | `planificateur.actions.demarrage-noeud` | 15 min | 1 to 120 | After "Start the node", time given to the node to come back online before the next action; beyond it, the sequence stops. |
| Maintenance: maximum delay of a schedule | `maintenance.programmation.retard-max` | 30 min | 1 to 1440 | Beyond this delay (API stopped at the set time…), the schedule is not started: “time passed”. |
| Maintenance: keep a finished schedule | `maintenance.programmation.faites-jours` | 30 days | 1 to 365 | A scheduled maintenance that has started stays “Done” in the Action planner for this long, then it is deleted. |
| Optimisations: proposed CPU governor | `optimisations.governor.defaut` | performance | — | CPU governor offered for each node and expected by Health (“performance”: max frequency). |
| Ceph: install repository | `ceph.installation.depot` | No subscription (no-subscription) | — | Repository of “pveceph install” for the Set up Ceph tool. |
| Ceph: wait for the noout choice | `ceph.pause.noout-question.attente` | 60 s | 10 to 600 | End of the Ceph maintenance with a noout set before it: wait for a choice (keep or remove); after that noout is kept and the audit says so. |
| Ceph: maximum installation time | `ceph.installation.delai` | 30 min | 5 to 240 | Maximum duration of the Ceph installation on a node, then manual action. |
| Ceph: proposed monitors and managers | `ceph.moniteurs.nombre` | 3 nodes | 1 to 7 | Monitors and managers ticked by default by Set up Ceph (those in place count). |
| Ceph: pool created by default | `ceph.pool.nom` | `ceph-vm` | 64 characters at most | Pool and storage created by Set up Ceph when the cluster has none. |
| Ceph: wait before recreating an OSD | `ceph.osd.attente` | 2 h | 1 to 48 | Delay for Ceph to empty an OSD taken out before deleting it; beyond that, it is put back into the cluster, intact. |
| Ceph: wait for an OSD to come back | `ceph.osd.retour` | 300 s | 5 to 3600 | Delay for a restarted or recreated OSD to come back (up and in), then the step fails. |
| Ceph: muting of past events | `ceph.evenements.duree-masquage` | 24 h | 1 to 168 | Duration of the mute set by “Clear past events” (slow disk, slow network); Ceph shows the alert again sooner if it gets worse. |
| Ceph: read delay of a node | `ceph.lecture.delai-noeud` | 8 s | 1 to 120 | Beyond it, a node that does not answer a Ceph read is skipped (the next one answers) and the unread part is flagged; the Ceph page serves its last view at once. |
| Ceph: log lines | `ceph.journal.lignes` | 50 | 5 to 500 | Number of Ceph log lines shown in the “Log” block of the Ceph page, newest first (debug messages left out). |
| Ceph: “Configure Ceph” base kept | `ceph.configurer.cache` | 120 s | 0 to 600 | How long the Ceph base state (nodes, roles, free disks) read for the Ceph page is reused without reading Proxmox again; a job launched from it reads it again at once. 0: always read. |
| Ceph: wait for the metadata servers | `ceph.mds.attente` | 120 s | 5 to 3600 | Time for the metadata servers created by “New CephFS” to be ready; beyond it, the step fails and says so (they stay in place). |
| Ceph: wait between two spread pools | `ceph.sites.attente-pool` | 24 h | 1 to 168 | Time for Ceph to be clean again (PGs active+clean) after a pool is spread across sites, before the next one; beyond it, the step fails and the next pools stay as they are. |
| Ceph: time for a new rule to be taken | `ceph.sites.prise-regle` | 120 s | 10 to 3600 | After a pool spread across sites gets its new rule, how long before Ceph is trusted clean if it has moved nothing yet; PGs inactive that long stop the spreading. |
| SDN: wait for each node after Apply | `sdn.application.attente` | 120 s | 10 to 3600 | Delay for each node to have applied its SDN zones, then the step fails. |
| SDN: unapplied changes reported after | `sdn.sante.non-applique` | 24 h | 1 to 720 | Delay after which SDN changes saved but not applied raise an alert in Health. |
| SDN: free IPs below which a subnet turns orange | `sdn.sous-reseaux.libres-seuil` | 10 % | 0 to 100 | Share of free addresses in a subnet (Subnets tab) below which the Free column turns orange. |
| Storage: wait for access from each node | `stockage.ajout.attente` | 60 s | 5 to 900 | Delay for an added storage to be active on each node, then the node's check fails. |
| Storage: how long a generated encryption key is kept | `stockage.ajout.cle` | 30 min | 5 to 1440 | Time during which the person who added the storage can receive the key again if the answer was lost; the key is then erased from the vault. |
| Storage: validity of a prune preview | `stockage.purge.apercu` | 15 min | 1 to 240 | How long a prune preview can be launched; after that the window must be reopened to read the backups again. |
| New VM: vCPU step | `operations.nouvelle-vm.pas-vcpu` | 2 vCPUs | 1 to 16 | vCPUs added or removed by a VM's + / − arrows (1 for an LXC). |
| New VM: one-click RAM | `operations.nouvelle-vm.ram-choix` | `2,4,8,16,32,64,128` | 100 characters at most | RAM sizes offered as chips for a VM, in GB, separated by commas (free input next to them). |
| New LXC: one-click RAM | `operations.nouveau-lxc.ram-choix` | `1,2,4,8,16,32` | 100 characters at most | RAM sizes offered as chips for an LXC, in GB, separated by commas (free input by 0.5 GB next to them). |
| Creation: extra disks, at most | `operations.nouvelle-vm.disques-en-plus` | 4 disks | 0 to 12 | Data disks added to the first one in the creation window. |
| Creation: vCPUs per core in orange | `operations.nouvelle-vm.vcpu-par-coeur-orange` | 3 × | 1 to 20 | Ratio of allocated vCPUs / real cores of a node that turns orange (×3: three vCPUs per core). |
| Creation: vCPUs per core, full ring | `operations.nouvelle-vm.vcpu-par-coeur-plein` | 4 × | 1 to 20 | Ratio of allocated vCPUs / real cores that fills a node's ring, in red. |
| CPU type: nodes read again after | `operations.nouvelle-vm.type-cpu-relecture` | 60 min | 1 to 1440 | Nodes' processors kept this long to choose a VM's CPU type (best one common to all nodes). |
| VMs at once, at most | `operations.nouvelle-vm.serie-max` | 10 VMs | 1 to 50 | New VM: number of VMs created at once (following names and IPs, one operation); at 1, a single VM. |
| New disk: write back cache | `operations.nouveau-disque.write-back` | Enabled | — | Ticked by default on each new disk (“Advanced” box): faster writes; if the node goes down, the last ones are lost. |
| Maintenance: backups paused | `maintenance.sauvegardes.pause` | Enabled | — | Backups limited to the node that are due soon are disabled at “Prepare”, enabled again at “Verify”; those of the whole cluster are announced. |
| Maintenance: backups planned within | `maintenance.sauvegardes.horizon` | 12 h | 1 to 72 | A backup is paused if its next run falls within this delay after the start of the maintenance. |
| Maintenance: tries to remove noout | `maintenance.noout.essais` | 3 essais | 1 to 10 | noout refused at removal (Ceph busy when the node comes back): this many tries, more and more spaced, before the manual action. |
| Maintenance: wait before a new noout try | `maintenance.noout.reessai` | 20 s | 5 to 600 | Wait before the 2nd try to remove noout, doubled at each following try. |
| Maintenance: wait for the clock to settle | `maintenance.ceph.attente-horloge` | 5 min | 0 to 30 | After the reboot, the Ceph alert MON_CLOCK_SKEW alone is waited for without asking during this delay (the clock settles in 1 to 2 min), then the question is asked. 0: question at once. |
| Maintenance: wait for a Windows VM before forcing | `maintenance.arret-vm.attente-windows` | 30 min | 0 to 180 | Windows VM still running before the forced stop: it may be installing updates; wait up to this delay for it to stop by itself. 0: no wait. |
| Maintenance: wait before a new update try | `maintenance.mise-a-jour.reessai` | 60 s | 5 to 1800 | Wait before the 2nd try of an update with unreachable repositories, doubled at each following try. |
| Maintenance: tries of an update with unreachable repositories | `maintenance.mise-a-jour.essais` | 3 essais | 1 to 10 | Repositories unreachable (mirror, DNS) before any install: the update is run again this many times, more and more spaced; a broken package is never run again. |
| Maintenance: time between two tries of a schedule | `maintenance.programmation.reessai-pas` | 5 min | 1 to 60 | Time between two tries of a scheduled maintenance refused for a passing reason. |
| Maintenance: tries of a refused schedule | `maintenance.programmation.reessai-fenetre` | 60 min | 0 to 720 | At the set time, a passing refusal (running backup, another maintenance) does not cancel the schedule: new tries during this delay, refusal afterwards. 0: no try. |
| Maintenance: planned length of a schedule | `maintenance.programmation.duree` | 2 h | 1 to 12 | When scheduling, a backup of the node VMs that runs within this delay after the chosen time is shown, with the first free hour. |
| Maintenance: wait for a backup before migrating | `maintenance.migration.attente-sauvegarde` | 30 min | 1 to 240 | Backup running on the node at the start checks, or VM locked by a backup during the evacuation: the maintenance waits for its end (same target) up to this delay, then goes on. |
| Maintenance: re-read of a passing refusal | `maintenance.apercu.relecture` | 15 s | 5 to 300 | Wizard refused by a running backup or another maintenance: it re-reads itself at this pace, “Run” turns on as soon as it ends. |
| IPMI: call timeout | `operations.materiel.delai` | 20 s | 2 to 120 | Beyond this, the IPMI (iDRAC, iLO, Redfish) is reported unreachable. |
| IPMI: read attempts | `operations.materiel.essais` | 2 tries | 1 to 5 | Reads attempted before reporting the card unreachable; an action (start, update) is never retried on its own. |
| Node hardware: how long it is kept | `operations.materiel.cache` | 60 min | 0 to 1440 | Load report and Claude's list_nodes tool: a node's hardware (processor, memory, disks, KSM) is kept this long before being read again. 0: always read again. |
| Load report: nodes read at once | `operations.materiel.noeuds-paralleles` | 4 nodes | 1 to 16 | Nodes whose hardware and KSM are read at the same time for the Load report. |
| Windows Defender: wait before reading the state again | `operations.defender.relecture-delai` | 5 s | 1 to 60 | If the QEMU agent does not answer in time while the real-time protection is being changed, the state is read again after this delay to know whether the change was applied. |
| Windows Defender: state re-reads | `operations.defender.relecture-essais` | 3 re-reads | 0 to 10 | Number of times the state is read again after a QEMU agent delay during the change, before answering that the delay was too long. 0: no re-read. |
| Command in a VM: maximum duration | `operations.commande-vm.duree-max` | 60 s | 1 to 600 | Beyond it, the command run in a VM (“Run a command” window, or MCP tool run_guest_command) is stopped and returned with code 124. |
| Command in a VM: maximum output size | `operations.commande-vm.sortie-max` | 65536 bytes | 1024 to 1048576 | Beyond it, the output of the command is truncated (marked “truncated”); the audit log keeps the command and its code, never the output. |
| Command in a VM: maximum length | `operations.commande-vm.longueur-max` | 4096 bytes | 16 to 8192 | A longer command is refused without running anything. |
| App templates: maximum file size | `operations.applications.fichier-max` | 1024 MiB | 1 to 10240 | Maximum size of a file uploaded to the server for an app template; the VM fetches it through a one-time link. |
| App templates: http URLs allowed | `operations.applications.http-permis` | Disabled | — | Allows an http download URL (otherwise https only); an http URL then always needs its SHA-256. |
| App templates: download link lifetime | `operations.applications.lien-duree` | 15 min | 1 to 240 | Lifetime of the one-time link through which the VM fetches the file of a template; after it, or after one download, it no longer works. |
| Last errors of a VM: number of lines | `operations.commande-vm.erreurs-lignes` | 50 lines | 1 to 500 | Number of journal errors read by the “Last errors” button on a VM sheet (journalctl -p err, or the Windows System and Application logs). |
| Logs: default period | `operations.journaux.periode` | 24 hours | 1 to 168 | Period read when the Logs page opens. |
| Logs: longest period | `operations.journaux.periode-max` | 168 hours | 1 to 720 | Beyond it, the requested period is brought back to this length. |
| Logs: lines read per source | `operations.journaux.lignes` | 500 lines | 50 to 5000 | Latest lines read on each node, VM or container; older ones are left out. |
| Logs: pattern alerts reread | `operations.journaux.alertes-intervalle` | 300 s | 60 to 3600 | Interval between two reads of the nodes by the active pattern alerts. |
| Logs: suggested alert threshold | `operations.journaux.alertes-seuil` | 5 lines | 1 to 1000 | Number of lines suggested when creating a pattern alert. |
| Logs: suggested alert window | `operations.journaux.alertes-fenetre` | 10 minutes | 1 to 1440 | Length suggested when creating a pattern alert: the threshold must be reached within this window. |
| Logs: regular expression timeout | `operations.journaux.regex-delai` | 100 ms | 10 to 2000 | Time given to a regular expression to test a line; beyond it, the line does not match. |
| Logs: sources read at once | `operations.journaux.lectures-paralleles` | 16 sources | 1 to 32 | Number of nodes, VMs and containers read at once; the others wait their turn. |
| Logs: analyses at once | `operations.journaux.analyses-paralleles` | 0 analyses | 0 to 16 | Reads whose lines are analysed at once (split, level, filter, patterns), for the whole server; the others wait their turn without holding an API thread. 0: half of the server cores (at least 1). |
| Logs: read timeout of a source | `operations.journaux.delai-source` | 20 s | 5 to 120 | Beyond it, the source is marked "too slow" and the others are shown without waiting for it. |
| Logs: reuse of a VM read | `operations.journaux.reutilisation` | 120 s | 0 to 600 | Within this delay, a filter (level, search, bar) reuses the lines already read from nodes, VMs and containers without running a command again; "Refresh" reads everything. 0 = never. |
| Logs: one read audit line per source | `operations.journaux.audit-lecture` | 60 minutes | 0 to 1440 | The same person re-reading the same VM or container in the Logs page writes only one audit line within this delay; a failure is always written. 0 = one line per read. |
| Logs: last read shown on opening | `operations.journaux.garde-ouverture` | 900 s | 0 to 3600 | On opening, the lines read within this delay are shown at once with their read time, while everything is read again. 0 = never. |
| IPMI: internal certificate accepted | `operations.materiel.certificat-interne` | Enabled | — | IPMIs almost always have a self-signed certificate. Off: only a certificate trusted by the system is accepted. |
| Firmware update: catalog | `operations.materiel.firmwares` | (empty) | 2000 characters at most | One line per firmware: text searched in its name, latest version and, to update it, http(s) address of the image, separated by a vertical bar. |
| Firmware update: polling interval | `operations.materiel.intervalle` | 10 s | 1 to 300 | Interval between two reads of the card's task during an update. |
| Firmware update: maximum duration | `operations.materiel.duree-max` | 60 min | 5 to 240 | Beyond this, the step fails (the card may still finish on its own: read the hardware again). |
| Firmware update: restart, maximum duration | `operations.materiel.redemarrage-max` | 30 min | 5 to 120 | Wait for the updates applied when the node restarts (BIOS), beyond which the step fails. |
| IPMI: log entries read | `operations.materiel.journal-entrees` | 10 entries | 1 to 100 | Latest entries of the card's event log shown by "Card log". |
| IPMI: parallel reads | `operations.materiel.lectures-paralleles` | 4 reads | 1 to 16 | Inventory firmware read at the same time on a card. |
| Node hardware: parallel reads | `operations.materiel.specs-lectures-paralleles` | 8 reads | 1 to 32 | Memory modules and disks of a node read at the same time on its IPMI (Redfish). |
| Deletion: wait for the clean shutdown | `operations.suppression.arret-propre` | 30 s | 5 to 600 | Time given to a running VM to shut down cleanly before its deletion; after that, the stop is forced. |
| Machine without a stable marker: gesture delay | `operations.identite.sans-repere` | 120 s | 10 to 3600 | A VM or container without a stable marker (no MAC, uuid or creation date) undergoes a confirmed gesture (deletion, restore, grouped gesture) only within this delay after the confirmation, and only if nothing re-created or restored its number in between. |
| Task history of a number: lines per node | `operations.identite.historique-lignes` | 500 lines | 50 to 5000 | Lines read at most per node from the task history of a VM number, to check it was not re-created since the confirmation; a full batch counts as truncated, so as no proof, and the gesture is refused. |
| Task history of a number: margin before the confirmation | `operations.identite.historique-marge` | 300 s | 0 to 3600 | Margin taken before the confirmation time when reading the task history (the application's and Proxmox's clocks may differ); larger is safer but reads more lines. |
| Deletion: forced stop attempts | `operations.suppression.essais-arret` | 3 tries | 1 to 10 | Forced stop attempts on a running VM before its deletion is dropped (lock, failed task). |
| Deletion: pause between two stop attempts | `operations.suppression.pause-essais-arret` | 5 s | 0 to 120 | Time given to Proxmox between two forced stop attempts on a VM to delete. |
| Packages: deletion of the snapshot taken before | `operations.paquets.snapshot.suppression` | Manual | — | Default choice of “Delete automatically after” in the updates window: by hand, right away if the QEMU agent confirms all is well (0 min), after an hour, a day or seven days. |
| Packages: snapshot deletions checked every | `operations.paquets.snapshot.verification` | 60 s | 10 to 3600 | Interval of the search for pre-update snapshots whose automatic deletion time has come. |
| Release upgrade: free space on / | `operations.paquets.montee.place` | 2048 MB | 512 to 102400 | Free space at least on the root of a Debian VM before its major version upgrade; below that, “Launch” is greyed. |
| Release upgrade: free space on /boot | `operations.paquets.montee.boot` | 100 MB | 20 to 2048 | Free space at least on /boot (when it is a separate partition) before the version upgrade: the new kernel must fit. |
| Release upgrade: “Confirm” lasts | `maintenance.montee.validite` | 30 min | 5 to 240 | How long a node's “Validate” allows “Launch” of the major version upgrade; beyond that, “Validate” must be redone. |
| Release upgrade: apt wait | `maintenance.montee.duree` | 120 min | 20 to 600 | Wait at most for a node's major version upgrade (dist-upgrade); beyond that, the step asks for a manual action (apt is never cut). |
| Vulnerabilities: Debian tracker timeout | `operations.failles.debian-delai` | 180 s | 10 to 900 | Wait for the Debian tracker file (≈ 90 MB); after that, the last reading is kept, dated. |
| Vulnerabilities: Debian tracker site | `operations.failles.debian-site` | `https://security-tracker.debian.org/tracker` | 200 characters at most | Address of the tracker opened by the “Debian” link of a vulnerability. |
| Vulnerabilities: Debian tracker size | `operations.failles.debian-taille` | 400 MB | 50 to 2000 | Largest size of the Debian tracker file; beyond it, it is not read. |
| Vulnerabilities: Debian tracker | `operations.failles.debian` | `https://security-tracker.debian.org/tracker` | 200 characters at most | Address of the Debian security tracker (free, no key), read every night: vulnerabilities without a published fix, minor or not concerned; empty: not read. |
| Vulnerabilities: allowed internal hosts | `operations.failles.hotes-internes` | `fake-services` | 200 characters at most | Host names of the databases joined even on an address refused to outgoing calls (loopback, link-local), separated by commas; any other such name is refused. |
| Vulnerabilities: mute review | `operations.failles.sourdine` | 90 days | 1 to 365 | Proposed review date of a muted vulnerability or package; after the review, the vulnerability counts again. |
| Vulnerabilities: longest mute | `operations.failles.sourdine-max` | 365 days | 1 to 1825 | Furthest review date of a mute. |
| Ceph: wait for quorum before an unblock | `ceph.depannage.quorum` | 120 s | 5 to 3600 | Time for the monitors to regain quorum before a blocked OSD is restarted; after that, the step fails and says so. |
| Ceph: follow the rebuild after an unblock | `ceph.depannage.reconstruction` | 30 min | 1 to 720 | How long the operation follows the rebuild (% degraded) until HEALTH_OK; after that, it stops and Ceph carries on alone. |

### Tasks and operations {#taches-et-operations}

This group sets how {app} follows a task, what the Tasks page and the task bar show, and how long the history is kept ([Tasks and audit](taches-audit.md)).

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Lines read from a task log | `taches.journal.lignes` | 5000 lines | 100 to 100000 | Lines read at most from a task's log (the beginning); “pvenode task log” on the node gives everything. |
| Tracking of tasks started by the application | `taches.suivi.intervalle` | 1500 ms | 100 to 10000 | Interval at which tasks started from the application are read again. **Restart required.** |
| Task follow-up: wait for one read | `taches.suivi.lecture-max` | 20 s | 2 to 300 | Time left to a node to give the state of a followed task; beyond it, the read counts as failed and the round moves on to the other tasks. |
| Tasks started elsewhere: re-read | `taches.direct.intervalle` | 3 s | 1 to 600 | Re-read interval of each datacenter's running tasks (started in Proxmox, by HA or by a scheduled backup): a task appears in the task bar and on the Tasks page by the next interval at the latest, and so does its end. |
| Tasks started elsewhere: calm re-read | `taches.direct.intervalle.calme` | 30 s | 1 to 3600 | Re-read interval when nothing has changed for several rounds; the first change goes back to the normal interval. Nobody connected: nothing is read. |
| Tasks started elsewhere: rounds without change before calm | `taches.direct.tours.calmes` | 10 rounds | 1 to 1000 | Consecutive re-reads with no task started or ended before switching to the calm interval. |
| Tasks started elsewhere: unreadable status | `taches.direct.statut.essais` | 5 rounds | 1 to 100 | Rounds during which the status of a task gone from the list stays unreadable (node off, rebooted) before ending it as "outcome unknown" in the banner. |
| Failed reads before dropping a task's tracking | `taches.suivi.echecs` | 200 reads | 10 to 10000 | Consecutive failed reads before “tracking stopped” (a silent node is waited for instead). |
| Finished tasks kept in memory | `taches.suivi.terminees` | 200 tasks | 20 to 5000 | The application's finished tasks kept by the API (task bar, “by” column). |
| HA migration: maximum duration | `taches.ha.duree-max` | 60 min | 5 to 1440 | Maximum duration of tracking an HA migration. |
| HA migration: delay before "refused" | `taches.ha.refus` | 3 min | 1 to 60 | Without a sign of migration after this delay, HA is deemed to have refused and the step fails. |
| HA migration: wait for the real migration in the log | `taches.ha.journal-attente` | 2 min | 1 to 60 | The log of an HA migration request waits for the real migration ("Waiting for the HA manager"); after this delay, a message says nothing started. |
| Tasks listed by the Tasks page | `taches.liste.max` | 300 tasks | 20 to 20000 | Finished tasks loaded at a time by the Tasks page; “Show older tasks” loads the next ones. Running ones are all shown, first. |
| Tasks page refresh | `taches.liste.rafraichissement` | 20 s | 5 to 600 | Interval at which the Tasks tab is read again. |
| Tasks page: wait after a status change | `taches.liste.delai-changement` | 1000 ms | 100 to 10000 | Wait after the last task status change before the page is read again; several close changes make a single read. |
| Refresh of a running task's log | `taches.journal.rafraichissement` | 2 s | 1 to 60 | Interval at which the log of a running task on screen is read again. |
| Running update output: lines shown | `taches.sortie.lignes` | 8 lines | 5 to 30 | Last lines of an update's output (node, VM packages) shown by default; "Show all" gives the rest. |
| Task banner: tasks kept | `taches.bandeau.max` | 30 tasks | 5 to 200 | Tasks kept by an open page's task bar, the most recent first. |
| Task banner: finished tasks taken back at load | `taches.bandeau.recentes` | 10 min | 0 to 1440 | When a page loads, the task bar takes up tasks finished less than this time ago. |
| Running task: "longer than usual" from | `taches.longue.pourcentage` | 150 % | 100 to 1000 | A running task is shown in orange when its duration exceeds this percentage of the median of the same tasks (same type, same target) that ended OK, among the loaded tasks. |
| "Longer than usual" task: reference tasks | `taches.longue.references` | 3 tasks | 1 to 50 | Minimum number of tasks that ended OK (same type, same target) needed to compute the median; below it, no task is flagged as longer than usual. |
| Task banner: lines shown | `taches.bandeau.lignes` | 8 rows | 1 to 50 | Rows shown in the task bar. |
| Operation links: named targets | `taches.chemin.cibles` | 3 targets | 1 to 20 | VMs (or other targets) named in an operation's links (page, task bar, task menu); beyond that: “and N others”. |
| Operations menu: finished ones shown | `taches.operations.terminees` | 10 operations | 1 to 50 | Finished operations shown under the running ones, in the header's Operations menu. |
| Operations menu: bulk action | `taches.operations.regroupement` | 10 s | 0 to 120 | Tasks of the same type started on a datacenter within this delay of each other: a single row (action on several VMs); 0: never. |
| Operations menu: tasks started outside the application | `taches.operations.dehors` | 10 tasks | 0 to 50 | Tasks started outside the application (Proxmox interface, HA, scheduled backup) shown under the person's operations, in the header's Operations menu: running ones first, then the most recent; 0: none. |
| Task banner: fold into a pill | `taches.bandeau.repli` | 5 s | 0 to 600 | Delay before the task bar, expanded by a start or an end, collapses into a chip; never after a failure; 0: at once. |
| Inventory read again after a task | `taches.inventaire.relecture` | 12 s | 0 to 120 | Second read of the inventory after a task ends (Proxmox shows the new state a few seconds later); 0: never. |
| Tasks resumed at startup | `taches.reprise.jours` | 2 days | 1 to 30 | The application's tasks still “running” at start, less than this number of days old: followed again until they end. |
| Task history: retention | `taches.archive.jours` | 0 days | 0 to 36500 | Finished Proxmox tasks kept by the application (Tasks page, Tasks tab of a VM, even deleted); 0: all, no limit. |
| Task history: collection | `taches.archive.intervalle` | 5 min | 1 to 1440 | Interval between reads of the tasks of each node and each PBS; the first read goes back as far as Proxmox allows. |
| Task history: tasks read per call | `taches.archive.tranche` | 500 tasks | 50 to 5000 | Tasks requested from Proxmox per call during collection. |
| Background reads: minimum pause | `taches.lecture-fond.pause-min` | 5 s | 1 to 300 | Pause always left after a background read (inventory, network, reports, PBS, Docker, planner) before the next one, even if it took longer than its interval. |
| Maximum duration of an operation step | `jobs.etape.duree-max` | 6 h | 1 to 48 | Beyond that, the step is marked failed (the Proxmox task carries on). A manual action is not concerned. |
| Lines kept from a step's output | `jobs.sortie.lignes-max` | 20000 lines | 1000 to 200000 | Last lines kept from a step's technical output (node update, Semaphore task). |
| Notify the requester of a manual action by email | `jobs.action-manuelle.notifier` | Enabled | — | Email to the requester when an operation waits for a manual action or a decision. |
| Maximum wait for a person | `jobs.attente.duree-max` | 24 h | 1 to 168 | Maximum wait of an operation on a manual action, then it is stopped. |
| Finished operations kept in memory | `jobs.recents.max` | 50 operations | 10 to 1000 | Recent operations kept in memory; a running operation is never removed. |
| Operation history retention | `jobs.historique.retention` | 90 days | 0 to 36500 | Days a finished operation is kept in the history. 0: keep everything. |
| Retention of sent messages (e-mails, Teams, webhooks) | `historique.envois.retention` | 90 days | 0 to 36500 | Days a sent message is kept in the integrations history. 0: keep everything. |
| Retention of returned evacuations | `historique.evacuations.retention` | 90 days | 0 to 36500 | Days a VM evacuated by a maintenance is kept after its return. A VM not back yet is always kept. 0: keep everything. |
| Retention of restore tests | `historique.tests-restauration.retention` | 365 days | 0 to 36500 | Days a finished and cleaned PBS restore test is kept. 0: keep everything. |
| Retention of key arming requests | `historique.armement-jetons.retention` | 90 days | 0 to 36500 | Days an API/MCP key arming request is kept after it ends (refusal, expiry, end of the grant). 0: keep everything. |
| Retention of report mail sends | `historique.mail-rapport.retention` | 365 days | 0 to 36500 | Days a scheduled send of the report mail is kept; the last one is always kept (“What changed”). 0: keep everything. |
| Notify of a cut-off operation | `jobs.coupe.notifier` | Enabled | — | Email to the requester when an application restart interrupts their operation, like a failed end. |

### Connection to Proxmox {#connexion-a-proxmox}

If a datacenter or a PBS answers slowly, start here. This group sets the call delays, the fallback URLs ([Datacenters and nodes](datacenters.md)) and the header badges ([Navigation](navigation.md#connexion-aux-infrastructures)).

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Proxmox call timeout | `proxmox.delai.appel` | 20 s | 5 to 300 | Response time given to a datacenter or a PBS for an ordinary call. |
| Wait for a datacenter before calling it slow | `proxmox.delai.lent` | 10 s | 1 to 300 | Reads of several datacenters at once (home, Inventory, reports, MCP): beyond it, the datacenter is shown as “slow, not read” and the others are shown without waiting for it. A write is never cut. |
| Proxmox call logged as slow | `proxmox.journal.appel-lent` | 5 s | 1 to 300 | Beyond it, the call (path, entry node, duration) is written as a warning in the API log. |
| Connection test timeout | `proxmox.delai.test` | 15 s | 2 to 120 | Time given to a datacenter's or PBS's Test button. |
| Proxmox added: another {app} active | `proxmox.ajout.autre-wilco` | 24 h | 1 to 720 | Another {app} acted there less than this long ago: adding it asks for a confirmation. Beyond that, a warning. |
| Token permissions: read timeout | `proxmox.droits.delai` | 6 s | 2 to 60 | Time given to each read of "Check rights"; beyond it, the permission shows as "Not checked" without blocking the others. |
| Token permissions: parallel reads | `proxmox.droits.lectures-paralleles` | 4 reads | 1 to 16 | Paths read at the same time by "Check rights" (a Proxmox node answers with only a few processes). |
| Token permissions: deep paths read | `proxmox.droits.chemins-max` | 40 paths | 0 to 500 | Paths deeper than nodes and storages (VMs, SDN zones, pools) with an ACL, read by "Check rights". |
| Connection opening timeout | `proxmox.connexion.delai` | 10 s | 1 to 60 | Time given to a node to accept a connection. **Restart required.** |
| Connection opening timeout (with fallback URLs) | `proxmox.connexion.delai-secours` | 5 s | 1 to 60 | With fallback URLs: connection timeout before moving to the next node. **Restart required.** |
| Failed entry node set aside | `proxmox.secours.mise-a-l-ecart` | 30 s | 5 to 3600 | Period during which a URL that refuses the connection is no longer tried (unless all of them are). |
| Back to the main URL | `proxmox.secours.retour-principale` | 120 s | 10 to 3600 | Interval at which the main URL is tried again when a fallback URL is in use. |
| Datacenter inventory kept | `proxmox.cache.ressources` | 4 s | 1 to 60 | Reuse of a datacenter's inventory between pages; any change reads it again. |
| Wait for a re-read inventory | `proxmox.cache.patience` | 2 s | 1 to 20 | A page waits at most this long for the inventory being read again, then shows the previous one while the read goes on; a change always waits for fresh data. |
| Read-ahead kept | `proxmox.avance.fenetre` | 30 s | 0 to 300 | What a page reads ahead for the next click (sheet of a VM, a datacenter, a node) serves for this long, once; any change forgets it. 0: nothing is read ahead. |
| Read-aheads at a time per datacenter | `proxmox.avance.paralleles` | 2 | 1 to 10 | Number of sheets read ahead at the same time on one datacenter. |
| Sheets read ahead per page | `proxmox.avance.elements` | 20 | 1 to 100 | Highest number of visible VMs, datacenters or nodes read ahead for a page. |
| Read-ahead requests at a time per tab | `proxmox.avance.par-onglet` | 2 | 1 to 10 | Read-ahead requests sent at the same time by an open tab. |
| Cluster and Ceph state kept | `proxmox.cache.etat-cluster` | 30 s | 1 to 600 | Reuse period of the cluster's state, its version and Ceph (dashboard, Datacenters, Ceph). |
| SDN networks kept | `proxmox.cache.reseaux-sdn` | 60 s | 1 to 600 | Reuse period of the SDN VNets offered for a VM's network card. |
| Connection check (ping) | `proxmox.ping.intervalle` | 30 s | 10 to 600 | Check interval of each datacenter and PBS (GET /version, then cluster or datastores). |
| Ping considered slow | `proxmox.ping.latence-lente` | 1000 ms | 0 to 60000 | Beyond this response time, the badge turns orange (“slow: 1450 ms”). 0: latency ignored. |
| Failures before "unreachable" | `proxmox.ping.echecs` | 2 checks | 1 to 10 | Consecutive failures before the red badge (an isolated failure: orange). |
| Average ping period | `proxmox.ping.moyenne` | 5 min | 1 to 60 | Period of the average ping shown when hovering a badge. |
| Maximum ping period | `proxmox.ping.max-heures` | 24 h | 1 to 168 | Period of the maximum ping shown when hovering a badge (one reading per minute). |
| Checks looked at for losses | `proxmox.ping.pertes-fenetre` | 10 checks | 2 to 100 | Last checks over which failures are counted (10 every 30 s = 5 minutes). |
| Losses before "intermittent" | `proxmox.ping.pertes-seuil` | 2 failures | 0 to 100 | Isolated failures (out of 10) that turn an infrastructure orange. 0: ignored. |
| Tolerated clock skew | `proxmox.ping.horloge` | 30 s | 0 to 3600 | Clock gap tolerated with the application; beyond that, orange badge. 0: not checked. |
| Wait for a node's new certificate | `proxmox.certificat.attente` | 20 s | 5 to 120 | After importing a certificate on the node whose fingerprint is pinned: time given to the node to serve it before re-pinning. |

### Security {#securite}

This group protects access and sensitive actions: arming ([Security](securite.md)), VM console, [permissions](droits.md), [audit log](taches-audit.md) and API rate. Sign-in and the application address are set in two cards, described below the table.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Other-site connectors: listener open | `securite.tunnel.ouvert` | Disabled | — | Opens the listener (port 7424) where connectors installed on other sites plug in. Closed: only the Proxmox reachable from here are read. **Restart required.** |
| Other-site connectors: tunnel address | `securite.tunnel.adresse` | (empty) | 300 characters at most | Address the remote connectors reach (wss://host:7424/tunnel); derived from the application address. **Restart required.** |
| Application address | `securite.adresse-application` | (empty) | 200 characters at most | HTTPS address where the team opens {app} (https://wilco.example.com): mail links and sign-in redirect URIs; empty: the server PUBLIC_URL. |
| Arming duration of a production datacenter | `securite.armement.duree` | 30 min | 1 to 480 | Duration of an arming, extended as long as one of the person's operations is running. |
| Maximum duration of a job's arming | `securite.armement.job-duree-max` | 24 h | 1 to 72 | An operation started while armed finishes without arming again, within this limit counted from its start. |
| Code to copy to arm | `securite.armement.code` | Enabled | — | 4-digit code to copy to arm production. Disabled: a simple click. |
| Arming code validity | `securite.armement.code-validite` | 120 s | 30 to 900 | Time to copy the code; beyond that, or after too many errors, a new code shows. |
| Mistakes allowed on the arming code | `securite.armement.code-essais` | 3 attempts | 1 to 10 | Wrong codes accepted before a new code is drawn. |
| Wrong arming codes per key and per day | `securite.armement.code-essais-jour` | 10 attempts | 1 to 100 | Wrong codes accepted over 24 h for one MCP key, even if a right code is entered in between; beyond that, only the link of the request arms. |
| Effective permissions cache | `securite.droits.cache` | 30 s | 1 to 600 | Memory of a person's computed rights (groups from the provider). |
| Admin removal request validity | `securite.droits.retrait-admin` | 24 h | 1 to 168 | Time left to another admin to confirm the removal of an admin role; after that, the request expires and the role stays. An access request does not expire: only its mail link stops working. |
| VMs read by the rights assistant | `securite.droits.assistant-vm` | 40 | 1 to 500 | Number of VMs of a pool whose configuration the « Give rights » assistant reads (storages, networks, ISOs) to suggest what it needs; the others are ignored. |
| Objects shown by the search | `securite.droits.objets-recherche` | 200 | 20 to 2000 | Rights › Objects: most objects shown by one search of the object picker; beyond that, narrow the name or the kind. |
| Objects of a datacenter kept | `securite.droits.objets-cache` | 60 s | 0 to 600 | Rights › Objects: objects of a datacenter (VMs, pools, storages, nodes, ISOs, networks) read at most once during this time to flag a member « not found ». |
| VMs moved to another pool: alert kept | `securite.droits.perimetre-jours` | 7 days | 1 to 90 | Health and bell: days during which a VM moved from one pool to another, which removes access from people or keys through an object group, stays flagged. |
| Sign-in provider timeout | `securite.connexion.delai` | 10 s | 2 to 60 | Time given to an OpenID provider, Microsoft Graph or the directory to answer. |
| Microsoft Graph read attempts | `securite.connexion.graph-essais` | 3 attempts | 1 to 10 | Reads tried when Microsoft Graph is throttled or busy (429, 503), waiting for what it asks, before giving up. |
| Memory of groups read by Microsoft Graph | `securite.connexion.graph-groupes-cache` | 10 min | 1 to 60 | Over 200 Entra ID groups: the token does not carry the list, Microsoft Graph gives it; it is kept this long per person before being read again. |
| Memory of an Entra ID group's members | `securite.connexion.graph-membres-cache` | 5 min | 1 to 60 | Rights › Linked groups: the member count and list read from Microsoft Graph are kept this long before being read again. |
| Pending sign-in validity | `securite.connexion.validite` | 10 min | 1 to 60 | Time to come back from the provider after clicking its button. |
| Directory person re-read | `securite.connexion.relecture` | 15 min | 1 to 1440 | A directory or provider person is re-read at most at this interval: not found, they lose rights and API/MCP keys. Members of linked Entra groups are re-read too. |
| Address verification code validity | `securite.compte.code-validite` | 15 min | 1 to 120 | Time to copy the code received by email into My account; after that, ask for a new one. |
| Attempts allowed on a verification code | `securite.compte.code-essais` | 5 attempts | 1 to 10 | Wrong codes accepted before a new one must be requested. |
| Delay before resending a verification code | `securite.compte.code-renvoi` | 30 s | 0 to 300 | A code already sent to the same address is not sent again before this delay (double click, slow mail): the code received stays the right one. 0: no delay. |
| Entra ID connection: secret lifetime | `securite.connexion.entra-secret-jours` | 365 days | 30 to 730 | Lifetime of the secret of the app created by « Connect to Entra ID », stored encrypted in the provider; running it again creates a new one and removes the old one. |
| Maximum console duration | `securite.console.duree-max` | 480 min | 1 to 1440 | A VM console closes after this time (opening it again is enough). Applies to consoles opened afterwards. |
| Permissions re-check during a console | `securite.console.reverification` | 300 s | 1 to 3600 | Interval at which rights are checked again during a console; a removal closes it. |
| Console opening validity | `securite.console.validite-ouverture` | 60 s | 10 to 300 | Time given to the browser to connect to the requested console (single-use, personal session). |
| Signed consoles and files: duration | `securite.console.passkey-minutes` | 60 min | 1 to 480 | One signature lets you reopen the same screen, terminal or files for this time; then the screen and the terminal close. |
| Node shell: input size | `securite.shell.saisie` | 64 KB | 4 to 1024 | Maximum size of a message from the browser to a node's shell (paste); beyond that, the session is closed. |
| Node shell: close without input | `securite.shell.inactivite` | 30 min | 1 to 1440 | A shell opened with the maintenance key closes after this time without any input. |
| Node shell: sessions per person | `securite.shell.simultanes` | 3 sessions | 1 to 20 | Shells open at the same time with the maintenance key, per person; beyond that, opening is refused. |
| Node shell: retry without sign-in | `securite.shell.pty-nouvel-essai` | 60 min | 1 to 1440 | After a node refused the pseudo-terminal (key to paste again), the shell uses the Proxmox prompt for this time, then tries the key again. |
| Re-check of open pages | `securite.session.reverification` | 60 s | 10 to 3600 | Active account and password checked again while a page is open (Local mode); a removal closes it. |
| Account roles re-read | `securite.session.relecture-roles` | 5 min | 1 to 60 | Roles of a local or external account are read again after this delay at the latest: a role given or removed applies without signing in again. |
| Maximum session length | `securite.session.duree-max` | 7 days | 1 to 365 | Counted from sign-in, even if the session is used non-stop; when it ends, sign in again (Local mode). |
| Emergency session length | `securite.session.duree-secours` | 60 min | 5 to 1440 | Counted from the sign-in of an emergency account, even if the session is used non-stop; when it ends, sign in again. |
| Largest added theme | `securite.themes.taille-max` | 5 MB | 1 to 20 | Largest .zip of a theme (Settings › Interface) and of each of its files: protects the API's memory. |
| Failures before lockout | `securite.connexion.echecs` | 5 attempts | 1 to 100 | Wrong passwords allowed for the same account before its local sign-in is blocked. |
| Failures before an address is blocked | `securite.connexion.echecs-ip` | 20 attempts | 0 to 1000 | Wrong passwords allowed from the same address, all accounts together; never fewer than for one account; 0: no address lockout. |
| Lockout duration | `securite.connexion.blocage` | 5 min | 1 to 1440 | Sign-in refused for this long after too many failures, even with the right password. |
| Warning before the Entra ID secret expires | `securite.connexion.secret-avertissement` | 30 days | 1 to 365 | Days before the expiry date of an Entra ID provider's secret (entered in Sign-in) when an orange badge appears; once the date has passed, it turns red. |
| Resume delay after a new password | `securite.mot-de-passe.relecture` | 120 s | 30 to 900 | Time given to the page that changed the password to keep its session; beyond that, sign in again. |
| Audit log: entries per page (maximum) | `securite.audit.page-max` | 500 entries | 10 to 5000 | Ceiling of an audit log page returned by the API; “load more” reads the rest. |
| Audit log: entries loaded at a time | `securite.audit.page` | 100 entries | 10 to 5000 | Entries read when opening the Audit log page and at each “load more”. |
| Audit log: entries counted at most | `securite.audit.count-max` | 10000 entries | 100 to 1000000 | Ceiling of the count in the audit's footer (“100 / 10,000+”). |
| Audit log: head kept in the vault | `securite.audit.tete-coffre` | 10 lines | 1 to 1000 | The last line written to the log is kept in the vault every N lines and at shutdown: a deleted end of the log shows. |
| Audit log: chain breaks listed | `securite.audit.ruptures-max` | 200 breaks | 10 to 5000 | The chain check reads the whole log and lists each break up to this number; beyond, they are only counted. |
| Audit log: entries exported at most | `securite.audit.export-max` | 10000 entries | 100 to 100000 | Ceiling of a CSV export of the log (most recent entries); beyond that, narrow the period or the filters. |
| Administration: period of counted audit entries | `securite.audit.resume-jours` | 7 days | 1 to 90 | Period counted by the Audit log tile of the Administration page. |
| Administration: period of "To handle" alerts | `securite.audit.resume-heures` | 24 hours | 1 to 720 | Period of the refusals and failed notifications reported by the Administration page. |
| Administration: latest changes shown | `securite.audit.resume-changements` | 5 changes | 1 to 20 | Changes shown by “Latest changes” (Administration page). |
| Vault rescue code: tries before lock-out | `securite.coffre.secours-essais` | 5 tries | 1 to 20 | Wrong codes accepted before restoring the vault with the rescue code is blocked. |
| Vault rescue code: lock-out duration | `securite.coffre.secours-blocage` | 15 min | 1 to 1440 | After too many wrong codes, restoring with the rescue code is refused for this long. |
| Vault rescue code: copy refreshed | `securite.coffre.secours-copie` | 60 min | 5 to 1440 | While the vault is there, the copy encrypted by the rescue code takes its secrets again at this interval. |
| Maximum rate: reads | `securite.debit.lectures` | 3000 requests / min | 100 to 100000 | Reads accepted per person and per minute (beyond that: 429). Stops a loop or a script. **Restart required.** |
| Maximum rate: changes | `securite.debit.modifications` | 300 requests / min | 10 to 10000 | Changes accepted per person and per minute. **Restart required.** |
| Maximum rate: bulk actions | `securite.debit.actions-groupees` | 60 requests / min | 5 to 1000 | Bulk actions and maintenance starts accepted per person and per minute. **Restart required.** |
| Trusted proxies of the API | `securite.proxys-de-confiance` | (empty) | 1000 characters at most | IP addresses or networks (10.20.0.0/16), comma-separated, whose forwarded address (X-Forwarded-For) the API believes: it is the address written in the audit and compared with an API/MCP key's "allowed addresses". Empty: the stack's internal network and the loopback, not other private addresses. Filled: this list only. **Restart required.** |
| Trusted proxies of the interface | `securite.proxys-interface` | (empty) | 1000 characters at most | IP addresses or networks (10.20.0.0/16), comma-separated, of the reverse proxy in front of the interface: only they set the forwarded address (X-Forwarded-For) written in the audit. Empty: the loopback only. Applies without a restart. |
| HTTPS of the interface | `securite.https.mode` | Certificate of {app} | — | Certificate of {app} (self-signed, or imported in Administration › Certificates); or a TLS proxy in front, which receives HTTPS and talks HTTP to the interface. Applies without a restart. |
| Names of the interface certificate | `securite.https.noms` | (empty) | 1000 characters at most | DNS names and IP addresses of the server in the self-signed certificate, comma-separated, in addition to the host of the application address and localhost. Changed: a new certificate is served at once. |
| Maximum size of an external service response | `securite.sorties.reponse-max` | 32 MB | 1 to 1024 | Larger answer refused (connectors, Teams, Odoo, firewalls, UniFi, reverse proxy): protects the API's memory. |
| Personal API/MCP keys | `securite.jetons.actifs` | Enabled | — | Key created in My account, for the API and Claude Code. Disabled: any key is refused. |
| Proposed key lifetime | `securite.jetons.duree` | 30 days | 1 to 3650 | Lifetime offered when creating a key. |
| Maximum key lifetime | `securite.jetons.duree-max` | 90 days | 1 to 3650 | A key never lives longer. |
| Maximum lifetime of an Entra ID key | `securite.jetons.duree-max-entra` | 7 days | 1 to 3650 | Entra ID roles and groups are frozen when the key is created: it lives shorter (keys already created included). |
| Warning before a key expires | `securite.jetons.alerte-expiration` | 3 days | 1 to 365 | A key that expires within this delay (or less) shows an orange "expires in N d" pill in My account and in Rights. |
| Maximum /mcp rate per IP address | `securite.jetons.debit-ip` | 300 requests / min | 10 to 100000 | /mcp calls accepted per IP address and per minute, before any key check (beyond that: 429). **Restart required.** |
| Grouping of repeated refusals in the audit | `securite.refus.regroupement` | 60 s | 1 to 3600 | Wrong key, call without a key or rate exceeded: a single refusal audited per IP address (API rate: per person) during this time, the following ones counted. |
| Grouping of “View as” in the audit | `securite.voir-comme.regroupement` | 30 min | 1 to 1440 | Reading as another person (key included): one audit line per person and per person viewed during this time. |
| Wait for a key's arming request | `securite.jetons.armement-attente` | 10 min | 1 to 240 | Without an answer within this delay, the request lapses and the agent sees it. |
| Duration of an arming granted to a key | `securite.jetons.armement-duree` | 15 min | 1 to 240 | Maximum duration of the approval, for this key and its own actions only; a shorter requested duration is kept. |
| Proposed duration of a key mandate | `securite.jetons.mandat-duree` | 30 days | 1 to 3650 | Duration proposed in “Give a mandate” (My account › API/MCP keys). |
| Maximum duration of a key mandate | `securite.jetons.mandat-duree-max` | 90 days | 1 to 3650 | A mandate never lasts longer; it is renewed with the passkey. |
| Reminder before a mandate ends | `securite.jetons.mandat-rappel` | 3 days | 1 to 60 | The key's owner is told once, this long before the end (bell, and mail per their choices). |
| Maximum size of an imported configuration file | `securite.configuration.import-max` | 50 MB | 1 to 2048 | Beyond this, the file is refused before any reading; each file of the package is also capped once decompressed. |
| Automatic backups kept before a database import | `securite.configuration.sauvegardes-gardees` | 3 | 1 to 50 | A backup of the whole database is made before each replacement; beyond this number, the oldest ones are deleted. |
| How long automatic backups are kept | `securite.configuration.sauvegardes-jours` | 30 days | 1 to 3650 | An older pre-import backup is deleted, even if the kept number is not reached. |
| Minimum length of the export password | `securite.configuration.mot-de-passe-min` | 8 characters | 8 to 128 | An export with encrypted secrets (and the full database) needs a password at least this long. |
| How long the key of an imported file is kept | `securite.configuration.cle-minutes` | 5 minutes | 1 to 60 | After the export password is typed, the derived key stays in memory this long (verify, change mode, import), then it is forgotten. |
| Errors listed for a refused configuration file | `securite.configuration.erreurs-affichees` | 50 | 1 to 500 | A refused file lists its errors together, at most this number, then the count of the others. |
| Validity of an order from the core | `securite.zone.ordre-validite` | 120 s | 5 to 120 | Time after which the connector refuses an order signed by the core. **Restart required.** |
| Tolerated clock skew | `securite.zone.decalage-horloge` | 5 s | 0 to 60 | How far ahead the core's clock may be of the connector's. **Restart required.** |
| Maximum size of an order | `securite.zone.charge-max` | 256 KB | 16 to 4096 | A larger order is refused by the connector. **Restart required.** |
| Order numbers kept | `securite.zone.numeros-max` | 100000 numbers | 1000 to 1000000 | Numbers kept by the connector against replay; beyond that, it refuses rather than forgets. **Restart required.** |
| Consoles and files in production: passkey | `securite.zone.console-passkey` | Enabled | — | Opening the screen or the terminal of a production VM, or the files of one of its backups, is signed with a passkey. No effect while "Production arming by passkey" is off. |
| Push to the portal | `securite.portail.poussee` | 2 s | 1 to 60 | Interval between two sends of the clients' view to the portal; client requests come back at the same pace. |
| Full view to the portal | `securite.portail.vue-complete` | 10 min | 1 to 1440 | Even without change, the whole view goes again to the portal at the latest after this delay ("On for" stays up to date). |
| Validity of a portal request | `securite.portail.validite-demande` | 10 min | 1 to 1440 | An older client request (link cut too long) is refused rather than run late. |
| Gestures allowed to clients | `securite.portail.gestes` | Start, Stop, Reboot | — | Gestures a client can request from the portal; nothing ticked: none. A remote connector reads its own, empty by default. |
| Backups shown to clients | `securite.portail.sauvegardes` | 5 | 1 to 20 | Number of recent backups of each server that the portal shows (and the client can restore). |
| Server capacity reread | `securite.portail.capacite` | 60 min | 10 to 1440 | CPU max and RAM max over 24 h and 30 days of each server shown on the portal: reread at most at this pace, never at each view. |
| Server creation date reread | `securite.portail.creation` | 30 min | 5 to 1440 | The portal only offers backups made since the server was created (VM number reused): date reread at most at this pace, and as soon as the server changes name or pool. |
| Size of a message to the portal | `securite.portail.taille-message` | 3072 KB | 256 to 4096 | Beyond it, the clients' view goes in several messages (whole clients); a client too big alone loses its curves then its older backups, and {app} State reports it. The portal refuses any message over 4096 KB. |
| Wait for shutdown before an in-place restore | `securite.portail.restauration-arret` | 120 s | 10 to 900 | An in-place restore first stops the server (the "Stop" gesture must be allowed too); if it is not stopped after this delay, the request fails and nothing is restored. |
| Portal link certificates | `securite.portail.certificat-jours` | 365 days | 30 to 825 | Lifetime of the certificates of the link between the core and the portal, issued by the core's internal CA; reissued on their own when less than a third is left. |
| Client directory: Azure subscription | `securite.portail.annuaire.abonnement` | (empty) | 64 characters at most | Id of the Azure subscription where {app} creates the portal's client directory. |
| Client directory: resource group | `securite.portail.annuaire.groupe` | `rg-wilco-clients` | 90 characters at most | Resource group of the subscription that holds the directory; {app} creates it if missing. |
| Client directory: name | `securite.portail.annuaire.nom` | (empty) | 26 characters at most | Name of the created tenant (lowercase and digits): clients sign in through <name>.ciamlogin.com. |
| Client directory: data location | `securite.portail.annuaire.region` | Europe | — | Where Microsoft keeps the clients' accounts; cannot change once the directory exists. |
| Client directory: country | `securite.portail.annuaire.pays` | (empty) | 2 characters at most | Tenant country (two-letter code, BE, FR…). |
| Client directory: portal address | `securite.portail.annuaire.hote` | (empty) | 253 characters at most | Public host name of the client portal (portal.example.com): the sign-in return addresses depend on it. |
| Client directory: secret lifetime | `securite.portail.annuaire.secret-jours` | 180 days | 30 to 730 | Lifetime of the portal application's secret, kept in the vault; a rotation creates a new one and removes the old one. |
| Client directory: old secret kept | `securite.portail.annuaire.ancien-secret` | 24 h | 1 to 168 | After a renewal, the old secret stays valid this long (the portal gets the new one without interruption), then it is removed. |
| Client directory: alert before the secret ends | `securite.portail.annuaire.alerte-jours` | 30 days | 1 to 180 | Health warns this many days before the portal application secret ends (critical once expired). |
| Client directory: sign-in application | `securite.portail.annuaire.client-connexion` | `04b07795-8ddb-461a-bbee-02f9e1bf7b46` | 36 characters at most | Microsoft public application used for the operator's sign-in (device code); Azure CLI's by default, nothing to create in Azure. |
| Portal screens: alert threshold | `securite.portail.ecrans.seuil-alerte` | 90 % | 1 to 100 | A server's CPU, memory or disk above this percentage: the client sees it in alert on the portal (unless the server has its own threshold). |
| Portal screens: age of the data | `securite.portail.ecrans.donnees-anciennes` | 30 s | 1 to 86400 | Past this age without a new view from the core, the portal tells its clients the data is old. |
| Portal on another host: address | `securite.portail.adresse-distante` | (empty) | 300 characters at most | Address of the portal link (wss://host:7424/sync) when it is not in the same installation. Empty: the installation's portal. Applies at the next API start. **Restart required.** |
| Portal on another host: certificate fingerprint | `securite.portail.empreinte-distante` | (empty) | 600 characters at most | SHA-256 fingerprint of the remote portal's certificate (comma-separated if it changes). Empty: the installation's. **Restart required.** |
| Connector silent after | `securite.etat.muet` | 120 s | 10 to 3600 | A connector whose tunnel has been down this long becomes "silent": red line, alert in the status page and in Health. |
| Portal silent after | `securite.etat.portail-muet` | 5 min | 1 to 1440 | A portal with no successful exchange with the core for this long (view not pushed or not acknowledged) becomes "silent": alert in the status page and in Health. |
| Slow link above | `securite.etat.lent` | 500 ms | 10 to 10000 | A link (database, portal) that answers more slowly turns orange in the status diagram. |
| Link certificate: alert below | `securite.etat.certificat` | 14 days | 1 to 90 | A connector or portal certificate that expires in fewer days than this triggers an alert. |
| Audit chain check | `securite.etat.chaine` | 10 min | 1 to 1440 | The audit chain is read again at most at this interval (the page and Health read the last result). |
| Status page refresh | `securite.etat.rafraichir` | 10 s | 2 to 300 | The {app} status page refreshes itself at this interval. |
| Production arming by passkey | `securite.zone.armement-passkey` | Off | — | Arming a production datacenter is signed with a passkey, for a precise scope (actions, count, 30 min); the 4-digit code stays for test and lab. |
| Passkey scope of a schedule | `securite.zone.passkey-programmation-jours` | 30 d | 1 to 365 | Longest period a passkey can sign for an API/MCP key, or for a schedule behind a remote connector; beyond it, sign again. The other schedules have no end. |
| Remote connector outage | `securite.zone.passkey-hors-ligne-minutes` | 60 min | 5 to 10080 | After a longer tunnel outage, the remote connector refuses the passkey scopes seen before: they must be signed again. |
| Writes per key or job operation | `securite.zone.passkey-ordres-par-operation` | 200 writes | 1 to 10000 | The remote connector counts by itself the writes of each operation of an API/MCP key or job run under passkey; beyond, refused. |
| Services that can be restarted in a VM | `securite.zone.services-vm` | (empty) | 1000 characters at most | Services a gesture can restart in a VM: key=Linux service|Windows service, separated by “;” (application=myservice|MyService); empty: none. |
| {app} address for passkeys | `securite.zone.passkey-adresse` | (empty) | 200 characters at most | Exact HTTPS address where {app} is opened (https://wilco.example.com): passkeys are bound to it; an IP address does not work. |
| Connector LXC install script | `securite.zone.connecteur-script-lxc` | (empty) | 300 characters at most | HTTPS address of the script that creates the connector LXC container on a node (LXC tab of "Add a production"); empty: pct exec command in an already created container. |
| Lifetime of a personal Proxmox token | `securite.zone.identite-rotation` | 90 days | 7 to 365 | End date of the tokens {app} creates for each person on Proxmox (manual token and automatic token); renewed before then. |
| Resynchronization of Proxmox identities | `securite.zone.identite-resynchro` | 60 minutes | 5 to 1440 | Interval between two checks of people and their profiles on Proxmox (arrivals, departures, profile changes, tokens to renew). |
| Proxmox identities check at sign-in | `securite.zone.identite-connexion` | 5 minutes | 1 to 60 | A sign-in restarts the Proxmox identities check if the last one is older than this delay. |
| Proxmox groups of the roles | `securite.zone.identite-groupes` | (empty) | 1000 characters at most | Proxmox group of a role when it is not “wilco-<role>” (“Role : wilco-group”, separated by “;”): keeps the groups already created on the clusters. Empty: wilco-<role> for each role. |
| Overlap of the core key | `securite.zone.cle-coeur-recouvrement` | 24 h | 1 to 168 | After the key that signs orders is renewed, how long connectors still accept the old one. |
| Delay before switching from VNC to terminal | `securite.console.delai-bascule` | 8 s | 2 to 60 | Time given to a console mode to show its first image or first byte; after that, the other mode (VNC or terminal) opens. |
| Warning before the Entra ID secret expires | `securite.connexion.secret-avertissement` | 30 days | 1 to 365 | Days before the expiry date of an Entra ID provider's secret (entered in Sign-in) when an orange chip appears; after the date, it turns red. |

#### Sign-in {#connexion}

This card, at the top of the **Security** page, manages the **local accounts** and the **emergency accounts**. Entra ID, OpenID providers and the directory are set up in [Integrations › Identities](integrations.md#identites). Local accounts, always possible, are created in [Permissions](droits.md#comptes). The API encrypts the secrets and never shows them again.

##### Emergency account {#compte-de-secours}

This local account (break glass) lets you in if OpenID or the directory goes down. You need at least one: the card shows **To create** if it is missing, and the last one cannot be deleted.

- **Create** generates a strong password of 24 characters, shown **only once**: keep it in a vault. **New password** replaces it, and cuts the sessions and keys.
- The account is always **Infra admin** on everything, never **Blocked**, and absent from the Permissions page. Only an infra admin can create, renew or delete one.
- Every sign-in is logged and alerts the admins. A red banner recalls it on every page. The session ends after 1 h (“Emergency session length”).
- The account can neither create an API/MCP key nor change its password in My account.
- Its admin actions stay allowed. The audit marks them “in an emergency session” and the admins receive them by mail. Only the removal of an admin role waits for another admin's confirmation ([Permissions](droits.md#retrait-admin)).

##### OpenID Connect (Beta) {#openid-connect}

- **Add a provider** opens an assistant for Entra ID (guided), Google, Keycloak, Authentik or another. For Entra ID, it says what to do in the Azure portal. For the others, you need the issuer, the client ID, the secret and the groups claim.
- **Finish** waits for a successful test. The redirect address is always `/signin/callback`.
- Beyond 200 Entra ID groups, {app} reads the groups through Microsoft Graph, with the `GroupMember.Read.All` permission. How long they are remembered is adjustable. If Graph refuses, the person signs in with no right coming from groups.
- The **expiry date** of the Entra ID secret is optional. An orange chip announces it 30 days before (“Warning before the Entra ID secret expires”), then turns red. The admins' [bell](navigation.md#cloche) warns too.
- **Replace the secret** asks for the new secret and its date, then tests it at once.
- On the sign-in page, each provider has its button. **or sign in with a local account** unfolds the form, which is open from the start if no provider is set up.

##### Active Directory (LDAP, Beta) {#active-directory}

- **Set up** asks for the server, a backup server, the read account, the search base, the typed login and an optional filter. The server is reached over LDAPS (`ldaps://dc1:636`) or StartTLS (`ldap://dc1:389`), never in clear.
- **Test** joins the directory or says why it does not answer. If the certificate is refused, **Trust** adds the authority that issued it in one click. **Save** waits for a successful test.

#### Application address {#adresse-application}

This is the address where the team opens {app}. It is used for the links in mails, Teams cards and tickets, and for the redirect URIs of OpenID and Entra ID sign-ins. You set it at the top of the theme, at the Settings entry and in **{app} state**.

1. Click **Change** and type the full https address, without a path. Plain http is only accepted for `localhost`.
2. Click **Test**: the server calls it and says whether it is this {app}.
3. Read what changes, arm, then click **Save**.

- The links change at once. If the host changes, update the redirect URI of each sign-in at its provider.
- If the address is empty, the server's `PUBLIC_URL` variable replaces it. With neither, mails go out without a link.
- The **trusted proxies** (`TRUSTED_PROXIES`) are shown read-only.
- **Set the address**, on every “address not set” alert, opens this window.

### Health {#sante}

This group says when the checks run, what they look at and from which threshold they alert. Each check is explained in [Health](sante.md#parametres).

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Automatic checks interval | `sante.intervalle` | 24 h | 1 to 168 | Interval of the automatic Health checks. |
| Check time | `sante.heure` | Empty | HH:MM | Time of a full check every day (server time of {app}); it sets the “Next” of [Health](sante.md). Empty: only at the interval of the automatic checks. |
| Check at startup | `sante.au-demarrage` | Enabled | — | Starts the checks as soon as the API starts, and those of a datacenter or PBS as soon as it is added. Disabled: the last result stays shown. **Restart required.** |
| Checks kept in the history | `sante.historique` | 50 runs | 1 to 1000 | Health runs kept in the database (history). |
| "To handle first" points | `sante.affichage.a-traiter` | 3 points | 1 to 20 | Points taken up under “Handle first” in the summary view, the most severe first. |
| Visible pills per point | `sante.affichage.pastilles` | 3 chips | 1 to 50 | Items shown as chips under a point of the list view; beyond that, a “+N” chip. |
| Report new critical points | `sante.notifications.critiques` | Disabled | — | Email to the mail recipients and Teams message for each new critical Health point. |
| Safe actions done on their own | `sante.gestes-surs` | Enabled | — | Safe, reversible actions (rerun a replication, a PBS job, a cleanup) only start by themselves in Test, with a report (notification and log); in Production, they are launched from Health. Deletions are always ticked by hand. |
| Safe actions window | `sante.gestes-surs.fenetre` | 24 h | 1 to 168 | A safe action done on its own does not start again on the same point before this delay. |
| Old snapshot reported after | `sante.snapshot-ancien` | 14 jours | 1 to 365 | Age from which the snapshot of a VM or container is reported in Health. |
| Snapshots read in parallel | `sante.snapshot-lectures` | 8 reads | 1 to 32 | Number of VMs and containers whose snapshots Health reads at the same time, for "Old snapshot". |
| VMs on an old QEMU | `sante.qemu.actif` | Enabled | — | Reports in Health the VMs still running a QEMU version older than the one installed on their node. |
| VMs on an old QEMU: re-read | `sante.qemu.cache` | 60 min | 5 to 1440 | Time during which the QEMU version of each VM read for Health is kept (one read per running VM). |
| Configurations read in parallel (disks left out of backups) | `sante.hors-sauvegarde-lectures` | 8 lectures | 1 to 32 | Number of VMs and containers whose configuration Health reads at the same time, for "Disk left out of backups". |
| API token: reported before it expires from | `sante.jeton-expiration` | 14 jours | 1 to 365 | Number of days before a datacenter's API token expires from which Health reports it. A token without expiry is never reported. |
| N+1 calculation basis | `sante.n1.base` | Host footprint | — | RAM taken for the N+1 calculation: the VMs' host footprint (allocated RAM, what lands on the target) or the used RAM seen from the guest. |
| Storage full: warning | `sante.seuils.stockage-avertissement` | 85 % | 50 to 99 | Usage of a Proxmox storage or a PBS datastore from which Health warns. |
| Storage full: critical | `sante.seuils.stockage-critique` | 95 % | 50 to 100 | Usage from which the point becomes critical (at least the warning threshold). |
| Node RAM: warning | `sante.seuils.ram-noeud` | 80 % | 50 to 100 | A node's used RAM that makes Health warn; no lasting placement goes beyond it (maintenance has its ceiling). Adjustable per datacenter. |
| Node RAM: critical | `sante.seuils.ram-noeud-critique` | 95 % | 50 to 100 | A node's used RAM that is critical for Health (at least the warning). Adjustable per datacenter. |
| Assigned RAM of a node | `sante.seuils.ram-attribuee` | 100 % | 50 to 300 | RAM of a node's running VMs, compared with its physical RAM, beyond which Health warns. |
| Dynamic RAM: proposed minimum coefficient | `sante.ballon.coefficient` | 125 % | 100 to 300 | Minimum memory proposed to the balloon: the VM's used RAM × this coefficient + the margin, rounded to the GB. |
| Dynamic RAM: margin | `sante.ballon.marge` | 512 MB | 0 to 8192 | Margin added to the used RAM for the proposed minimum memory and the estimated reclaimable RAM. |
| Non-reclaimable RAM of a node | `sante.ballon.seuil` | 2 GB | 1 to 1024 | Estimated reclaimable RAM (VMs without a set balloon) of a node, beyond which Health reports it. |
| Dynamic RAM: re-read after "Reclaim now" | `sante.ballon.relecture` | 5 s | 1 to 60 | Time given to the balloon before re-reading the RAM given to the VM. |
| Node CPU | `sante.seuils.cpu-noeud` | 90 % | 50 to 100 | A node's CPU load at check time from which Health warns. |
| Node I/O wait | `sante.seuils.attente-es-noeud` | 20 % | 1 to 100 | A node's average I/O wait over the last hour from which Health warns. |
| Node peaks over the period | `sante.pics.actif` | Enabled | — | Reports a node whose CPU, RAM or system disk exceeded its threshold over the period. |
| Disks without encryption | `sante.chiffrement.actif` | Enabled | — | Reports the Ceph OSDs encrypted neither by Ceph (dm-crypt) nor by the disk (SED), and says for each whether the disk can encrypt. |
| Ceph network not encrypted between sites | `sante.chiffrement-reseau.actif` | Enabled | — | Reports a Ceph spread over two sites or more whose replication between daemons travels in clear (msgr2 in “crc”, not “secure”). |
| Boot and kernels | `sante.boot.actif` | Enabled | — | Reports a node without room for a new kernel (/boot, EFI partitions) or with too many kernels installed (maintenance SSH key). |
| Boot: minimum free space | `sante.boot.espace-min` | 150 MB | 50 to 2000 | Free space required for a new kernel on /boot and the EFI partitions; the size of a kernel + 20 % if larger. |
| Boot: kernels installed at most | `sante.boot.noyaux-max` | 3 kernels | 2 to 10 | Beyond that, Health offers “Purge old kernels” (never the running one nor the newest). |
| Boot: re-read | `sante.boot.cache` | 60 min | 1 to 1440 | How long the /boot space and kernels read on a node are kept before being read again. |
| ZFS ARC | `sante.zfs-arc.actif` | Enabled | — | Reports a node whose ZFS cache (ARC) takes too much RAM and offers “Reduce the ZFS ARC” (maintenance SSH key). |
| ZFS ARC: alert threshold | `sante.zfs-arc.seuil` | 25 % | 5 to 90 | Alert when the ARC exceeds this share of the node's RAM and its allowed maximum does too. |
| ZFS ARC: proposed maximum | `sante.zfs-arc.cible` | 10 % | 1 to 90 | Share of the RAM proposed as the maximum (Proxmox 8.1 and later installer: 10 %), capped below. |
| ZFS ARC: cap of the proposed maximum | `sante.zfs-arc.plafond` | 16 GB | 1 to 4096 | The proposed maximum does not exceed this size (Proxmox installer: 16 GB), unless the floor is higher. |
| ZFS ARC: base floor | `sante.zfs-arc.base` | 2 GB | 1 to 256 | Proxmox advises at least 2 GB, plus the floor per TB of pool: never proposed nor accepted below. |
| ZFS ARC: floor per TB of pool | `sante.zfs-arc.par-to` | 1 GB | 0 to 64 | Added to the base floor for each started TB of ZFS pool (Proxmox: 1 GB per TB). |
| vhost memory regions | `sante.vhost.actif` | Enabled | — | Reports the nodes whose vhost max_mem_regions is below the advised value for their RAM and number of VMs. |
| Node CPU peak | `sante.pics.cpu` | 90 % | 50 to 100 | CPU load which, reached once over the period, raises an alert. |
| Node RAM peak | `sante.pics.ram` | 90 % | 50 to 100 | Used RAM which, reached once over the period, raises an alert. |
| Node system disk peak | `sante.pics.disque` | 90 % | 50 to 100 | System disk usage which, reached once over the period, raises an alert. |
| Node peaks period | `sante.pics.periode` | 24 h | 1 to 35 | Window in which peaks are searched, counted from the check (Proxmox keeps 35 h at this precision). |
| RAM gap between nodes | `sante.seuils.ecart-ram` | 10 points | 1 to 100 | Gap between the most and least loaded node beyond which a rebalancing is offered (information). |
| CPU overcommit: warning | `sante.seuils.surallocation-cpu-avertissement` | 4 × | 1 to 64 | vCPUs of running VMs per physical core of a node from which the capacity report turns orange. |
| CPU overcommit: critical | `sante.seuils.surallocation-cpu-critique` | 8 × | 1 to 64 | CPU overcommit from which it turns red (at least the warning threshold). |
| RAM overcommit: warning | `sante.seuils.surallocation-ram-avertissement` | 1 × | 0.5 to 8 | Configured RAM over a node's RAM that turns the capacity report orange (1 ×: everything promised). |
| RAM overcommit: critical | `sante.seuils.surallocation-ram-critique` | 1.5 × | 0.5 to 8 | RAM overcommit from which it turns red (at least the warning threshold). |
| Maximum age of the last backup | `sante.seuils.sauvegarde-age` | 7 days | 1 to 90 | A running VM without a more recent backup is reported (excluding lab and “nobackup” tag). |
| Node certificate: warning | `sante.seuils.certificat-avertissement` | 30 days | 1 to 365 | Days before a node's certificate expires under which it is reported, on the Health page and on the node's page. |
| Node certificate: critical | `sante.seuils.certificat-critique` | 7 days | 0 to 365 | Days before expiry under which the point becomes critical (expired included). |
| PBS almost full | `sante.seuils.pbs-bientot-plein` | 14 days | 1 to 365 | Days before a PBS datastore's estimated saturation under which Health warns. |
| Failed tasks: period looked at | `sante.seuils.taches-fenetre` | 24 h | 1 to 168 | Period of the Proxmox tasks in error listed (at most “Items listed per point”). |
| Backup storage read timeout | `sante.delai.liste-sauvegardes` | 120 s | 10 to 900 | Time given to Proxmox to list a backup storage (Health). |
| Late replication | `sante.seuils.replication-retard` | 24 h | 1 to 720 | An active pvesr replication without a successful sync for longer is reported. |
| Journal kept when cleaning the system disk | `sante.disque-systeme.journal` | 200 MB | 50 to 2000 | Size of the systemd journal kept by “Free the system disk” (Health), the rest is erased. |
| Monitor disk: wait for Ceph after the cleanup | `sante.disque-systeme.moniteur-attente` | 60 s | 0 to 240 | Time during which “Free the monitor disk” (Health) re-reads Ceph, every 10 s, before saying a monitor is still under the threshold; 0: a single read. |
| Reduced RAM: margin over the peak | `sante.ram-reduite.marge` | 40 % | 0 to 300 | “Reduce RAM” (Health) suggests the peak used RAM over the period, plus this margin, rounded up to the GB. |
| Reduced RAM: days of measures required | `sante.ram-reduite.jours` | 30 d | 7 to 30 | Without this many days of measures (Proxmox “month” history), “Reduce RAM” suggests no value. |
| I/O cap: share of the average throughput | `sante.plafond-es.part` | 70 % | 10 to 100 | “Cap I/O” (Health) suggests this share of the last hour's average throughput, for reads and writes. |
| Proxmox subscription: warning | `sante.seuils.abonnement` | 30 d | 1 to 365 | Days before a node's subscription due date from which Health warns (critical once expired). |
| Node swap | `sante.seuils.swap-noeud` | 20 % | 1 to 100 | Share of a node's swap used from which Health warns (a node that swaps slows all its VMs). |
| Node clock drift | `sante.seuils.horloge` | 5 s | 2 to 600 | Offset between a node's clock and {app}'s beyond which Health warns (measured to the second). |
| Node clock drift, Ceph threshold | `sante.seuils.horloge-ceph` | 50 ms | 1 to 1000 | Gap between a node's clock and its time source (chrony, read in milliseconds) beyond which Health warns: Ceph complains from 50 ms. |
| SSD wear: warning | `sante.seuils.usure-ssd-avertissement` | 20 % | 1 to 100 | Remaining lifetime of an SSD (SMART) from which Health warns. |
| SSD wear: critical | `sante.seuils.usure-ssd-critique` | 10 % | 0 to 100 | Remaining lifetime from which the point becomes critical (at most the warning threshold). |
| LVM-thin metadata: warning | `sante.seuils.lvmthin-avertissement` | 75 % | 10 to 99 | Fill of an LVM-thin pool's metadata from which Health warns (when full, the pool freezes). |
| LVM-thin metadata: critical | `sante.seuils.lvmthin-critique` | 90 % | 10 to 100 | Fill from which the point becomes critical (at least the warning threshold). |
| Ceph raw capacity: warning | `sante.seuils.ceph-avertissement` | 75 % | 10 to 99 | Ceph raw usage that warns (orange). To be kept under 85 % (nearfull). |
| Ceph raw capacity: critical | `sante.seuils.ceph-critique` | 85 % | 10 to 100 | Critical Ceph raw usage (red). Ceph: nearfull 85 %, backfillfull 90 %, full 95 %. |
| Ceph pool quota: warning | `ceph.quota.avertissement` | 80 % | 10 to 99 | Share of a pool size quota at which Health warns and the Ceph page turns orange (at 100%, writes are blocked). |
| Items listed per point | `sante.limites.elements` | 50 items | 5 to 500 | VMs, tasks, replications or PBS groups listed at most under a point; the title always gives the total. |
| Detail lines of a Ceph alert | `sante.limites.ceph-details` | 5 lines | 1 to 100 | Lines of “ceph health detail” taken up under a Ceph alert; the Ceph page shows the rest. |
| Maximum noout duration | `sante.seuils.ceph-noout-heures` | 12 h | 1 to 720 | Beyond it, Health reports noout left set on Ceph and offers to remove it. |
| Fallback URL pause | `sante.pause.noeud-entree` | 72 h | 1 to 720 | How long a fallback URL that does not answer is paused: the alert comes back if the node stays silent after this delay. |
| Entry node response time | `sante.delai.noeud-entree` | 10 s | 1 to 120 | Response time given to each URL of a datacenter or PBS. |
| Ignore an alert: short duration | `sante.ignorer.duree-courte` | 7 days | 1 to 365 | First duration offered by “Ignore” on the Health page. At the due date, the alert comes back. |
| Ignore an alert: medium duration | `sante.ignorer.duree-moyenne` | 30 days | 1 to 365 | Second duration offered by “Ignore”. |
| Ignore an alert: long duration | `sante.ignorer.duree-longue` | 90 days | 1 to 365 | Third duration offered by “Ignore” (“until further notice” is always offered, with confirmation). |
| Account without 2FA inactive after | `sante.seuils.compte-inactif` | 90 days | 7 to 365 | An account without 2FA, with no login in any node's log for this long and no token, is disabled by “Set up” (never root nor the token account). |
| Log read per node (inactive accounts) | `sante.seuils.compte-inactif-lignes` | 100000 lines | 1000 to 1000000 | Most pvedaemon lines read on each node; beyond, inactivity is not proven and nothing is disabled. |
| "Ignore" decisions listed | `sante.ignorer.historique` | 200 decisions | 10 to 5000 | “Ignore” decisions returned by the API: current ones, then the most recent. |
| AI: explanations | `ia.active` | Enabled | — | “Explain” button on alerts, if a Claude API key is entered. |
| AI: model | `ia.modele` | `claude-opus-5-5` | 64 characters at most | Claude model that explains the alerts. |
| AI: maximum length | `ia.longueur` | 1024 tokens | 256 to 4096 | Maximum length of an explanation. |
| AI: explanations kept | `ia.cache` | 24 h | 1 to 720 | Period during which the same alert gets the same explanation, without a new call. |
| AI: response time | `ia.delai` | 60 s | 10 to 300 | Time given to the AI to answer, then “AI unreachable”. |
| AI: “It doesn't work” | `ia.essais` | 3 | 0 to 5 | New solutions asked at most for the same explanation, then the text to copy for another AI or support. |
| AI: conversations kept | `ia.conversations.jours` | 30 days | 1 to 365 | How long the explanation history is kept (Conversations tab of Tasks), visible to its author only. |
| HA placement of the VMs | `sante.ha.crs-conseil` | Enabled | — | Flags a cluster whose VMs under HA are placed in “basic”, ignoring their RAM. |

The **Claude API key** is entered in the card of the same name, under these settings. It is encrypted in the database and never shown again. If you do not enter one, {app} reads the server's `ANTHROPIC_API_KEY` variable. Without any key, the “Explain” button does not appear.

### Backups and PBS {#sauvegardes-et-pbs}

This group covers the [Proxmox Backup Server](pbs.md) pages, the PBS backups on a VM's page, the scheduler and the backup email.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Coverage: prefixes left out | `sauvegardes.couverture.prefixes-ecartes` | (empty) | 200 characters at most | Name beginnings of the VMs no backup is expected from (“test-, tmp-”), separated by commas: neither flagged nor checked by default (report, pages, email, Health). Empty: none. |
| Age of a last backup: warning | `pbs.age.avertissement` | 26 h | 1 to 2160 | Age of a PBS group's last backup that turns orange. |
| Age of a last backup: alert | `pbs.age.alerte` | 72 h | 1 to 8760 | Age beyond which it turns red: several daily backups were missed. |
| Datastore space left: warning | `pbs.nuits.avertissement` | 14 nights | 1 to 365 | Below this number of backup nights, the "Full in about N days" line of a datastore turns orange. |
| Datastore space left: minimum history | `pbs.historique.minimum` | 2 days | 1 to 30 | Days of usage history needed to estimate in how many days a datastore will be full; below that, the line is not shown. |
| Estimated datastore saturation: alert | `pbs.saturation.alerte` | 30 days | 1 to 365 | A datastore that PBS sees saturated in less than this number of days turns red. |
| Abnormally small backup: size drop | `pbs.taille.chute` | 50 % | 10 to 99 | Latest backup of a group smaller than the previous one by at least this percentage: "Abnormal size" badge and Health check. |
| PBS pages re-read | `pbs.relecture` | 60 min | 5 to 1440 | Interval of the background read of the Proxmox Backup pages. |
| PBS tasks read | `pbs.taches.nombre` | 200 tasks | 10 to 2000 | Recent tasks read on a PBS server. |
| Sync runs shown | `pbs.synchro.historique` | 10 runs | 1 to 100 | Last runs of a sync job between PBS shown in its history (duration, size copied, result). |
| Groups shown per page | `pbs.contenu.groupes-par-page` | 100 groups | 10 to 2000 | Groups shown before “Show more” in a datastore's content. |
| Sizes and verifications in the content | `pbs.contenu.snapshots` | Enabled | — | Reads the snapshots (size, last verification). To turn off if a large datastore is too slow. |
| Namespaces read at once | `pbs.contenu.paralleles` | 4 namespaces | 1 to 32 | Namespaces of a datastore read at the same time (content, retention simulation): more is faster, but more load on the PBS. |
| Snapshot list timeout | `pbs.lecture.delai` | 120 s | 10 to 1800 | Time given to PBS to return a snapshot list (slow on a large datastore). |
| Datastore content kept | `pbs.contenu.cache` | 120 s | 0 to 3600 | Reuse period of a datastore's read content; “Refresh” reads it again. 0: read again at each display. |
| Datacenters' PBS storage definition kept | `pbs.stockages-pve.cache` | 300 s | 0 to 3600 | Reuse period of the datacenters' “pbs” storages and their recent vzdump failures. |
| Token permission check kept | `pbs.droits.cache` | 300 s | 0 to 3600 | Reuse period of a PBS token's read rights; “Check rights again” reads them again. |
| Datastores checked by the permission check | `pbs.droits.datastores` | 10 datastores | 1 to 100 | Datastores at most whose token rights are read (one GET /access/permissions each). |
| vzdump logs examined per datacenter | `pbs.vzdump.journaux` | 10 tasks | 0 to 100 | Logs of failed vzdump tasks read per datacenter to link failures to PBS groups. 0: none. |
| Lines read per vzdump log | `pbs.vzdump.lignes` | 20000 lines | 100 to 200000 | Lines read at most in the log of a failed vzdump task. |
| Age of linked vzdump failures | `pbs.vzdump.fenetre` | 72 h | 1 to 720 | Period of the failed vzdump tasks examined. |
| Test the restore: start-up delay | `pbs.test-restauration.delai` | 300 s | 30 to 1800 | Time given to the temporary VM of a restore test to start and get its QEMU agent to answer; beyond it, the test fails. |
| Test the restore: wait for the deletion | `pbs.test-restauration.disparition` | 30 s | 5 to 600 | Time given to the temporary VM to disappear from Proxmox after its deletion (read every 5 s); beyond it, the step fails and the test is left to clean up. |
| Backup of an earlier VM: margin on the creation date | `pbs.ancienne-vm.marge` | 60 s | 0 to 3600 | Tolerance between a VM's creation date and that of its backups: a backup older than the creation minus this margin belongs to an earlier VM with the same ID. |
| Planner: history read | `planificateur.historique.jours` | 30 days | 1 to 90 | Days of vzdump tasks read on each node for the history and estimated durations. |
| Planner: tasks read per node | `planificateur.taches.nombre` | 500 tasks | 10 to 5000 | vzdump tasks read at most on each node (the most recent). |
| Planner: runs for the estimated duration | `planificateur.estimation.passages` | 5 runs | 1 to 30 | Last runs whose average gives a backup's estimated duration (the very first, full one, left out). |
| Planner: tolerated start delay | `planificateur.tolerance` | 180 s | 10 to 3600 | A vzdump task started at most this delay after a backup's planned time is linked to it. |
| Planner: logs read for the history | `planificateur.journaux` | 40 runs | 0 to 500 | Most recent runs whose log is read (volume written, reason for a failure). 0: none. |
| Planner: logs read at the same time | `planificateur.journaux.paralleles` | 4 logs | 1 to 16 | vzdump task logs read in parallel on a datacenter. |
| Planner: planned runs kept per backup | `planificateur.passages.max` | 500 runs | 50 to 5000 | Beyond that (schedule every few minutes), the most recent ones are kept. |
| Planner: "Refresh" at most every | `planificateur.relecture.min` | 30 s | 0 to 600 | A click on “Refresh” sooner takes the last read. |
| Planner: read kept | `planificateur.cache` | 120 s | 0 to 3600 | Reuse period of the backups and tasks read; “Refresh” reads them again. |
| Planner: start of a schedule line | `planificateur.agenda.debut` | 12 pm | 0 to 23 | Time when each row (a night) starts: 12 = noon to noon, a 01:00 backup stays on the previous day's row. |
| Planner: deadline for a backup to finish | `planificateur.heure-limite` | 7 am | 0 to 23 | Time before which night backups must be finished. In History, a backup's “Average end” turns orange if its latest runs (number set below) finished after it. |
| Scheduler: late runs before orange | `planificateur.passages-tardifs` | 3 runs | 1 to 30 | Number of a backup's latest runs that must all have finished after the deadline for its "Average end" to turn orange. |
| Planner: first-time block | `planificateur.agenda.inconnue` | 30 min | 5 to 600 | Width of the grey block of a backup without a known run. |
| Planner: drag step | `planificateur.agenda.pas` | 15 min | 10 to 60 | Rounding of the time of a block dragged in the calendar. |
| Fleecing: recommended free space | `sauvegarde.fleecing.place` | 100 GB | 1 to 100000 | Below this threshold, a node is marked “little space” when choosing a scheduled backup's fleecing folder. |
| Backup email: sent | `sauvegardes.mail.actif` | Enabled | — | One email per run of a scheduled backup (summary in the subject, link to the run's page), through mail. |
| Backup email: when | `sauvegardes.mail.quand` | At each run | — | At each run, or only if there is a warning, a failure or a run not started. |
| Backup email: recipients | `sauvegardes.mail.destinataires` | (empty) | 1000 characters at most | Addresses separated by commas. Empty: the recipients of the email settings. |
| Backup email: HTML template | `sauvegardes.mail.modele` | (empty) | 2000 characters at most | HTML of the email with its fields, for example {{sauvegarde}}, {{bilan}}, {{a_regarder}} and {{lien}}. Empty: the default template. |
| Backup email: runs looked at every | `sauvegardes.mail.intervalle` | 10 min | 1 to 240 | Interval of the search for finished runs to send. |
| Backup email: recent runs only | `sauvegardes.mail.fenetre` | 12 h | 1 to 168 | Only runs finished (or planned) within this delay are sent: old runs are not caught up at start. |
| Backup email: length of a template proposed by AI | `sauvegardes.mail.ia-longueur` | 6000 tokens | 1000 to 32000 | Tokens at most of the answer when the AI suggests an HTML template (a full template needs 2000 to 4000). |
| Backup files: opening timeout | `sauvegardes.fichiers.delai-ouverture` | 120 s | 10 to 600 | Time given to Proxmox to open a PBS backup and read a folder (the first opening starts a small reader VM, about 30 s). |
| Backup files: folders read by a search | `sauvegardes.fichiers.recherche-dossiers` | 200 | 10 to 2000 | Cap on the folders walked by a search in the open folder and its subfolders; beyond it, the search stops and says so. |
| Backup files: search results | `sauvegardes.fichiers.recherche-resultats` | 100 | 10 to 1000 | Cap on the results shown by a search in the files of a backup. |
| Backup files: closing an idle read | `sauvegardes.fichiers.lecture-inactive` | 10 min | 1 to 60 | Time after which Proxmox closes a backup read left open (“Browse files”); while it is open, this backup cannot be deleted: the refusal says when to try again. |
| Node backup: every night | `hotes.sauvegarde.actif` | Enabled | — | Configuration of each node reached through the SSH key (cluster, network, SSH keys, /etc, /root, cron) sent to the datacenter's default PBS. |
| Node backup: time | `hotes.sauvegarde.heure` | `03:10` | 5 characters at most | Time of the night backup, in HH:MM format ({app} server time). |
| Node backup: copies kept | `hotes.sauvegarde.copies` | 14 copies | 1 to 365 | Copies kept per node in the PBS (the oldest are pruned); it is also the number of nights in the grid. |
| Node backup: maximum duration | `hotes.sauvegarde.duree-max` | 30 min | 1 to 240 | Beyond that, a node backup or restore is abandoned and marked failed. |

### Lab {#labo}

Here you will find the lab's technical delays, the quota of a role without a set quota ([Quotas per role](labo-admin.md#quotas-par-role)) and the Guacamole account of the [RDP in the browser](labo-admin.md#rdp-navigateur). The other lab rules are set in *Lab › Lab settings* ([Lab administration](labo-admin.md)).

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Wait for the QEMU agent at first boot | `labo.creation.attente-agent` | 15 min | 0 to 120 | Wait for the QEMU agent of each created VM (first boot) before the clean state. 0: no wait. |
| Interval of QEMU agent calls | `labo.creation.sondage-agent` | 5 s | 1 to 60 | Time between two “agent ping” during the wait for the first boot. |
| Settling before the clean state | `labo.creation.stabilisation` | 120 s | 0 to 1800 | Time given to Windows to finish starting before the clean state. |
| VM ID tries at cloning | `labo.creation.essais-vmid` | 3 attempts | 1 to 10 | Attempts at most if the VM number offered is taken in the meantime. |
| VM IP address read timeout | `labo.adresses.delai` | 3 s | 1 to 30 | Time given to the QEMU agent to give a lab VM's IP. |
| VM IP addresses kept | `labo.adresses.gardees` | 30 s | 0 to 300 | Time during which the lab home and an environment page reuse the IP address read from a VM. 0: read again at each opening. |
| IP addresses read at once | `labo.adresses.paralleles` | 8 VMs | 1 to 32 | VMs whose QEMU agent is asked for its IP address at the same time. |
| Silent agent: pause before reading again | `labo.adresses.echec` | 15 s | 0 to 300 | Time during which the lab home and an environment page do not read again the QEMU agent of a VM that has just stayed silent (VM starting). 0: read at each opening. |
| Lab gauges in orange | `labo.jauges.orange` | 85 % | 1 to 100 | Share of the ceiling (cluster RAM, a node's, the lab's) from which a Lab gauge turns orange; beyond the ceiling, it is red. |
| Lab scheduler interval | `labo.planificateur.intervalle` | 60 s | 15 to 900 | Interval of the lab scheduler (shutdowns, expiries, reminders). |
| Retry of a failed scheduled deletion | `labo.suppression.nouvel-essai` | 6 h | 1 to 168 | Delay before the scheduler retries the deletion of an expired environment whose deletion failed. |
| Handled extension requests shown | `labo.demandes.historique` | 100 requests | 10 to 1000 | Handled requests shown in the extension history. |
| Personal snapshots per environment | `labo.snapshots.perso-max` | 3 snapshots | 1 to 20 | Personal snapshots at most per environment, in addition to the clean state. |
| Personal SSH keys per person | `labo.cles.perso-max` | 20 keys | 1 to 100 | Personal SSH keys at most per person; beyond that, adding is refused (they all go into each Linux VM created). |
| Retry of an undelivered reminder | `labo.rappels.nouvel-essai` | 60 min | 5 to 1440 | Delay before trying again an undelivered expiry reminder. |
| Lab: fixed VM IPs | `labo.reseau.ip-fixe` | Disabled | — | Each VM of an environment gets a fixed IP (cloud-init), taken from the free ones of the “VM IPs” range of New VM, on the VNet of the person's VLAN. Disabled: DHCP. |
| Lab: VLAN by profile | `labo.reseau.vlan-profils` | (empty) | 500 characters at most | VLAN of an environment's VMs according to the person's role: “Role: VLAN”, separated by “;” (“OperateurInfra : 120 ; SupportClient : 130”). The first role of the list the person has applies; a VLAN set per environment wins. Empty: the VLAN of the Lab settings. |
| Lab: admin extension without duration cap | `labo.prolongation.admin-sans-plafond` | Disabled | — | Enabled: an administrator extends an environment beyond the maximum duration of its owner's profile. Disabled: the profile cap applies to them too. |
| Labo: grant one's own extension request | `labo.prolongation.accord-par-soi` | Disabled | — | Enabled: the person who asked for an extension can grant it themselves (if they have the "Grant extensions" function). Disabled: another administrator has to decide it. |
| Default quota of a role without a set quota | `labo.quota-defaut.environnements` | 2 environments | 0 to 20 | Environments allowed per role without a set quota (a set quota wins). 0: none. |
| Default quota of a role without a set quota: RAM | `labo.quota-defaut.ram` | 16 GB | 0 to 512 | RAM reserved at most (all VMs, running or not) for a lab role without a set quota. |
| Default quota of a role without a set quota: duration | `labo.quota-defaut.duree` | 30 days | 1 to 365 | Maximum duration of an environment for a role without a set quota. |
| Size S: vCPU | `labo.taille.s.vcpu` | 2 vCPUs | 1 to 64 | vCPUs of a single size S VM. |
| Size S: RAM | `labo.taille.s.ram` | 2 GB | 1 to 512 | RAM of a single size S VM. |
| Size M: vCPU | `labo.taille.m.vcpu` | 2 vCPUs | 1 to 64 | vCPUs of a single size M VM. |
| Size M: RAM | `labo.taille.m.ram` | 4 GB | 1 to 512 | RAM of a single size M VM. |
| Size L: vCPU | `labo.taille.l.vcpu` | 4 vCPUs | 1 to 64 | vCPUs of a single size L VM. |
| Size L: RAM | `labo.taille.l.ram` | 8 GB | 1 to 512 | RAM of a single size L VM. |
| A person's Guacamole account | `labo.guacamole.compte` | Email address | — | Guacamole account that receives a lab VM's connection: email address or username (before “@”). |
| MCP server (Claude) | `labo.mcp.actif` | Enabled | — | Claude Code: lab, reading the infrastructure and actions on VMs (/mcp endpoint, personal key). |
| Wait for a task by Claude | `labo.mcp.attente` | 90 s | 0 to 600 | Wait for the end of a creation or a task before answering Claude; beyond that, it follows the state. |
| Tracking interval of a task by Claude | `labo.mcp.sondage` | 3 s | 1 to 60 | Time between two reads of the state during this wait. |
| VMs read by a Claude history | `labo.mcp.historique-max` | 300 VM | 1 to 5000 | VMs and containers read at most by one get_history (allGuests) or get_peaks call; beyond that, the rest is counted. |
| Nodes read in parallel by Claude | `labo.mcp.noeuds-lectures-paralleles` | 4 nodes | 1 to 16 | list_nodes: nodes whose hardware is read at the same time. |
| VM at its vCPU count threshold (peaks) | `labo.mcp.pics-seuil` | 95 % | 50 to 100 | get_peaks: a VM counts as at its vCPU count when it uses at least this share of them. |

### Clients {#clients}

This group links {app} to your clients' tools: Semaphore, Guacamole and Uptime Kuma connectors ([Integrations](integrations.md)). It also sets [the clients' home and pages](clients.md), the tracking of [started operations](clients.md#operations) and the [deployment wizard](clients-admin.md#deployer-un-nouveau-client).

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Client datacenters | `clients.datacenters` | (empty) | 400 characters at most | Datacenters of the clients, separated by commas; only their pools enter the registry. Empty: none. |
| Timeout of a call to Semaphore, Guacamole or Uptime Kuma | `clients.connecteurs.delai` | 5 s | 2 to 120 | Time given to a connector (and to the Test button); beyond that, the call fails. |
| Reuse of the Guacamole token | `clients.guacamole.duree-jeton` | 30 min | 1 to 720 | Reuse of the service account's Guacamole token, under Guacamole's idle timeout (60 min). |
| Re-read of Uptime Kuma monitors | `clients.uptime-kuma.cache` | 30 s | 0 to 600 | Minimum interval between two reads of Uptime Kuma. 0: at each display. |
| Re-read of Gatus probes | `clients.gatus.cache` | 30 s | 0 to 600 | Minimum interval between two reads of the Gatus API. 0: at each display. |
| Terrakube read again | `clients.terrakube.cache` | 300 s | 0 to 3600 | Minimum interval between two reads of the workspaces and OpenTofu states in Terrakube. 0: at each display. |
| Probe source | `clients.sondes.source` | Automatic | — | Source read for the online probes tile, the client page and the checks. Automatic: Gatus if set, otherwise Uptime Kuma. |
| Refresh of a Semaphore task log | `clients.semaphore.rafraichissement` | 2 s | 1 to 30 | Interval at which a running Semaphore task followed live is read again. |
| Re-read of client backups and Semaphore tasks | `clients.app.cache` | 60 s | 0 to 3600 | Minimum interval between two reads of the backups and Semaphore tasks of the client pages. 0: always. |
| Start of the Semaphore update templates' name | `clients.maj.modele` | (empty) | 60 characters at most | Beginning of the update templates' names (“Last update” column). Empty: not computed. |
| Tag of the application VM | `clients.etiquette-application` | `app` | 40 characters at most | Proxmox tag that marks the application VM of a client, besides “app” and “application”. |
| Variable of the updates' target version | `clients.maj.variable-version` | `version_cible` | 60 characters at most | Parameter of an “Update” that carries the version, taken over by the entry after success. Empty: never. |
| Version channels: Channel list | `clients.versions.canaux` | (empty) | 1000 characters at most | Name, colour and major of each channel, in display order; an older version goes to the smallest major. |
| Semaphore tasks read for clients | `clients.semaphore.taches` | 200 | 20 to 200 | Most recent Semaphore tasks read for the last update and the clients' history. |
| Lines of a client's history | `clients.historique.lignes` | 150 | 20 to 1000 | Rows at most of a client page's History tab (audit, Proxmox and Semaphore tasks). |
| Automatic accounts | `clients.historique.automatiques` | `system, wilco, semaphore` | 400 characters at most | Accounts shown as “Automatic” in a client's history, separated by commas. |
| Lines per block of a client's summary | `clients.fiche.lignes` | 5 | 1 to 20 | Rows at most of “Latest operations” in a client page's overview. |
| Tracking of tasks started for clients | `clients.operations.suivi` | 5 s | 2 to 300 | Interval at which the clients' Semaphore tasks are read again, even without an open page. |
| Tasks shown in a client's Operations tab | `clients.operations.lancements` | 20 | 5 to 200 | Tasks started from the application listed in a client page's Operations tab, running ones first. |
| Semaphore environment of the deployment rules | `clients.deploiement.environnement` | (empty) | 100 characters at most | Semaphore environment of the deployment wizard's rules. Read, never changed. |
| Client network: SDN zone | `clients.reseau.zone` | `clients` | 8 characters at most | Proxmox SDN zone where OpenTofu creates the VLANs of the zones of a new client. |
| Client network: Semaphore template | `clients.reseau.template-semaphore` | (empty) | 100 characters at most | Semaphore OpenTofu template that deploys a client's network; it must wait for the plan confirmation before applying. |
| Client network: Terrakube organization | `clients.reseau.organisation-terrakube` | (empty) | 100 characters at most | Terrakube organization that keeps the workspace of each client ("cl-" followed by its number). |
| Client network: Terrakube job template | `clients.reseau.modele-terrakube` | (empty) | 100 characters at most | Terrakube job template launched for a client's network: plan, approval, then apply. |
| Client network: OpenTofu module repository | `clients.reseau.depot-module` | (empty) | 300 characters at most | Git repository of the "client network" module, given to the Terrakube workspace created for a new client. Empty: Terrakube creates no workspace. |
| Client network: module folder | `clients.reseau.dossier-module` | `/` | 200 characters at most | Folder of the module in its repository. |
| Client network: module branch | `clients.reseau.branche-module` | `main` | 100 characters at most | Branch (or tag) of the module, fixed for all clients. |
| Client machines: size S | `clients.machines.taille-s` | `1/2/20` | 20 characters at most | Cores, GB of RAM and GB of disk of an S machine in "Compose an environment", separated by "/". |
| Client machines: size M | `clients.machines.taille-m` | `2/4/40` | 20 characters at most | Cores, GB of RAM and GB of disk of an M machine, separated by "/". |
| Client machines: size L | `clients.machines.taille-l` | `4/8/80` | 20 characters at most | Cores, GB of RAM and GB of disk of an L machine, separated by "/". |
| Application packages: Semaphore template | `clients.paquets.template-semaphore` | (empty) | 100 characters at most | Semaphore Ansible playbook that downloads a package, checks its checksum and runs the command of its manifest on a client machine. |
| Application packages: maximum size | `clients.paquets.taille-max` | 500 MB | 1 to 4096 | Size above which a package archive is not downloaded. |
| Application packages: check template | `clients.paquets.template-verification` | (empty) | 100 characters at most | Semaphore Ansible playbook that downloads a package without installing it and returns its SHA-256 checksum and its manifest (markers WILCO_PAQUET_SHA256= and WILCO_PAQUET_FICHE=). |
| Client backups: storage | `clients.sauvegarde.stockage` | (empty) | 100 characters at most | Backup storage (PBS or NAS) of the scheduled backup of a composed client's pool; empty: "Compose" offers no backup. |
| Client backups: time | `clients.sauvegarde.heure` | `02:00` | 5 characters at most | Time of the nightly backup offered by "Compose an environment", as HH:mm. |
| Client backups: days kept | `clients.sauvegarde.jours` | 14 days | 1 to 365 | Number of days of backups kept (daily retention) offered by "Compose an environment". |
| Client resources: CPU threshold | `clients.ressources.cpu` | 90 % | 1 to 100 | Threshold offered by "Compose an environment" above which a machine's CPU alerts. |
| Client resources: RAM threshold | `clients.ressources.ram` | 90 % | 1 to 100 | Threshold offered by "Compose an environment" above which a machine's RAM alerts. |
| Client network: zones | `clients.reseau.zones` | `Security:sec;Front:front;Back:back` | 200 characters at most | The 3 zones of a client's network, "name:suffix" separated by ";", in order: the first gets the firewall, the second the application, the third the database. The suffix (6 letters or digits at most) followed by the client number names the zone's VNet. |
| Client network: VLAN base | `clients.reseau.base-vlan` | 2000 | 0 to 3101 | VLAN of a zone: base + 10 × client number + rank of the zone (1 to 3). |
| Client network: range prefix | `clients.reseau.prefixe` | `172.16` | 7 characters at most | First two octets "A.B" of the ranges: zone Z of client number N has the range A.(B + Z).N.0/24, gateway at .1. |
| Client resources: disk threshold | `clients.ressources.disque` | 85 % | 1 to 100 | Threshold offered by "Compose an environment" above which a machine's disk alerts. |
| Deployment rules validated | `clients.deploiement.regles-validees` | Disabled | — | Semaphore rules checked: removes the wizard's “Rules to approve” banner. |
| Re-read of client checks | `clients.controles.intervalle` | 30 min | 5 to 1440 | Interval of the background read of each active client's checks. |
| Semaphore VPN check template | `clients.controles.template-vpn` | (empty) | 100 characters at most | Template that checks a client's VPN (tunnel, ping), started by “Check the VPN”. Empty: not checked. |
| Semaphore firewall rules template | `clients.controles.template-pare-feu` | (empty) | 100 characters at most | Template that shows the firewall rules (BEGIN / END markers), started by “Read the rules again”. Empty: not read. |
| Semaphore restore test template | `clients.controles.template-restauration` | (empty) | 100 characters at most | Restore test template (never started here): date of its last success. Empty: not followed. |
| Restore test too old: orange | `clients.controles.restauration-orange` | 90 days | 1 to 3650 | Days since the last successful restore test beyond which it turns orange. |
| Model Semaphore environment | `clients.controles.environnement-modele` | (empty) | 100 characters at most | Semaphore model environment, compared with each client (Checks tab). Read, never changed. |
| Variables specific to each client | `clients.controles.variables-ignorees` | (empty) | 600 characters at most | Variables never compared with the template (“*” = wildcard, e.g. “vpn_*”). |
| Latest application version | `clients.controles.derniere-version` | (empty) | 40 characters at most | Version offered to the clients of its channel (“1.2.0”). Empty: the highest known in the channel (registry, lab, template). |
| Certificate expiring: orange | `clients.controles.certificat-orange` | 30 days | 1 to 365 | Days before a client's TLS certificate expires (read by Uptime Kuma) under which it turns orange. |
| Certificate expiring: red | `clients.controles.certificat-rouge` | 7 days | 0 to 365 | Days before expiry under which it turns red (at most the orange threshold). |
| Client VM disk: orange | `clients.controles.disque-orange` | 85 % | 1 to 100 | Usage of a client VM's volume (QEMU agent) from which it turns orange. |
| Client VM disk: red | `clients.controles.disque-rouge` | 95 % | 1 to 100 | Usage from which it turns red (at least the orange threshold). |
| Client's Uptime Kuma tag | `clients.controles.etiquette-kuma` | `client` | 60 characters at most | Uptime Kuma tag that carries the client's code (“client” = “acme”). Empty: filter only. |
| Service families | `clients.controles.familles-services` | `API=api;Base=mariadb,mysql,sql,base,db;Web=web,http` | 400 characters at most | Family of a service from the name of its probe: “Family=word,word; …” (the first that matches). |
| Re-read of 30-day availability | `clients.controles.disponibilite-30j` | 60 min | 1 to 1440 | Reuse period of a probe's 30-day availability (Uptime Kuma badge) before reading it again. |
| Variable of the client's application address | `clients.controles.variable-adresse` | `app_url` | 60 characters at most | Semaphore variable holding the address of the client's application: certificate and DNS are checked. |
| Variable of the client's application version | `clients.controles.variable-version` | `app_version` | 60 characters at most | Client Semaphore variable holding the installed application version: read at import, kept up to date by the page. |
| Variable of the client's public IPs | `clients.controles.variable-ip-publiques` | `public_ips` | 60 characters at most | Semaphore variable of the client's public IPs (list or text): expected network and DNS. |
| Variable of the client's NAT rules | `clients.controles.variable-nat` | `nat_rules` | 60 characters at most | Semaphore variable of the client's NAT rules (“203.0.113.24:443 → 10.20.30.11:443”). |
| Variable of the client's allow list | `clients.controles.variable-liste-blanche` | `whitelist` | 60 characters at most | Client Semaphore variable giving the IPs or networks allowed to reach its application. |
| Variable of the client's VPN peers | `clients.controles.variable-pairs-vpn` | `vpn_peers` | 60 characters at most | Semaphore variable of the client's VPN peers (first address pinged). |
| Maintenance window variable | `clients.controles.variable-fenetre` | `maintenance_window` | 60 characters at most | Semaphore variable read if the entry has no maintenance window (“mar,jeu 20:00-23:00”). |
| Variable of the client's contacts | `clients.controles.variable-contacts` | `contacts` | 60 characters at most | Semaphore variable read if the entry has no contact (text or list of texts). |
| Semaphore template "Restart the application" | `clients.operateur.template-relance` | (empty) | 100 characters at most | Template that restarts the services of a client's application (“Restart the application”). Empty: button hidden. |
| Semaphore template "Restart the VPN" | `clients.operateur.template-vpn` | (empty) | 100 characters at most | Template that restarts a client's VPN (VPN square button). Empty: button hidden. |
| Wait for each VM in "Restart all" | `clients.operateur.attente-vm` | 600 s | 30 to 3600 | Maximum wait for each VM during “Restart all”, “Shut down all” or “Start all”. |
| Variable of the client's units | `clients.operateur.variable-unites` | `units` | 60 characters at most | Client Semaphore variable giving its number of units (“The client” card). Missing: “—”. |
| Availability days per service | `clients.operateur.disponibilite-jours` | 30 days | 7 to 90 | Days of service availability shown (Checks tab). |
| Daily availability: green | `clients.operateur.disponibilite-verte` | 99.5 % | 50 to 100 | A day's availability from which its bar is green. |
| Daily availability: orange | `clients.operateur.disponibilite-orange` | 95 % | 0 to 100 | Availability from which the bar is orange, red below (at most the green threshold). |
| Months of availability kept | `clients.operateur.disponibilite-mois` | 12 months | 1 to 36 | Months kept of each service's average availability (Checks tab, one dot per month). |
| Guacamole address for the client page | `clients.acces.guacamole-url` | (empty) | 300 characters at most | Guacamole address (“Guacamole” button of the client page). Empty: button hidden. |
| Guacamole link template of a VM | `clients.acces.guacamole-lien` | `{base}/#/client/{vm}` | 300 characters at most | A VM's Guacamole link: {base}, {vm}, {ip}, {client}. |
| RDP port of client VMs | `clients.acces.rdp-port` | 3389 | 1 to 65535 | Port written into the client page's .rdp file (address: the VM's first IP, through the QEMU agent). |
| RDP file username | `clients.acces.rdp-utilisateur` | (empty) | 100 characters at most | User of the .rdp file (“DOMAIN\support”, {client} = code). Empty: asked at sign-in. |
| Client link in the portal | `clients.acces.portail-lien` | (empty) | 300 characters at most | Address of the client's page in the portal ({client} = code). Empty: button hidden. |

### Notifications

This group sets the emails, the Teams cards and the Odoo tickets ([Integrations](integrations.md)). Two pages open from the top of the theme: [Notification settings](#configuration-des-notifications) and [Report email](#mail-de-rapport).

**Proxmox alerts** shows, for each datacenter, where the alerts that Proxmox sends itself go: to an address, or to the host's root.

- The switch opens a window that takes {app}'s alert address and offers a test mail. You must arm.
- {app} then sets in Proxmox, in its own name, a sendmail target (the host's relay) and an “all severities” matcher. It writes nothing else there, and no secret. Turning the switch off removes them.
- {app} keeps its own alerts, alongside.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Mail: web port of the test mailbox | `notifications.boite-essai.port` | 8025 | 1 to 65535 | Port of the web interface (Mailpit or MailHog) looked for on the SMTP server, to say that mails stay in a test mailbox. Only a private address is probed. |
| Mail: wait when looking for a test mailbox | `notifications.boite-essai.delai` | 2 s | 1 to 30 | Time given to the SMTP server's web interface to answer; with no answer, it is not a test mailbox. |
| Mail: test mailbox answer kept | `notifications.boite-essai.memoire` | 10 min | 1 to 1440 | A test mailbox search is reused this long for the same server and port; a change of settings redoes it at once. |
| Sending timeout | `notifications.delai` | 12 s | 1 to 120 | Time given to each channel (mail, Teams, Odoo) to accept the sending. |
| Notification log: entries per page (maximum) | `notifications.journal.page-max` | 500 entries | 10 to 5000 | Ceiling of a notification log page returned by the API. |
| Notification log: entries loaded at a time | `notifications.journal.page` | 50 entries | 10 to 5000 | Entries read when opening the notification log and at each “load more”. |
| Integrations page summary: period | `notifications.resume.jours` | 30 days | 1 to 365 | Rolling days counted by the Integrations page's figures. |
| Default threshold: duration before alerting | `notifications.seuil.duree` | 1 min | 1 to 10080 | An event must last this long before being sent (node offline, quorum, HA). A row of the table can replace it. |
| Default threshold: fill | `notifications.seuil.remplissage` | 80 % | 1 to 100 | Nodes (CPU, RAM at peak) and storages beyond this rate: weekly report and notifications. |
| Default threshold: deadline | `notifications.seuil.echeance` | 30 days | 1 to 365 | Certificate, full datastore, lab environment: warn this number of days before. |
| Default threshold: repeats | `notifications.seuil.repetitions` | 5 times | 1 to 1000 | Number of times (connections refused within an hour) before warning. |
| Immediate sending: events looked at every | `notifications.moteur.intervalle` | 60 s | 15 to 3600 | Interval of the engine that sends events ticked “As soon as it happens”. |
| "Recovered" message when an event ends | `notifications.retabli` | Enabled | — | When an event that was already sent ends, a “Recovered” message goes to the same systems. An unreadable datacenter is never counted as recovered. |
| Silencing a datacenter's notifications: at most | `notifications.coupure.max-heures` | 24 h | 1 to 72 | Maximum duration of “Silence notifications” on a datacenter's page (1 h, 4 h, until 8 am); a longer choice stops at this duration. |
| Bell: read lines kept | `notifications.cloche.lues` | 7 days | 1 to 90 | Days a read line stays in the bell panel, under “Read”. |
| Bell: reread every | `notifications.cloche.intervalle` | 60 s | 15 to 3600 | Interval at which the header bell is read again; it is also read again at each page change. |
| Bell: slow sources reread every | `notifications.cloche.sources` | 30 s | 15 to 3600 | How often the slow bell sources (client alerts, Relocate reminders) are read in the background; the bell always serves the latest reading. |
| Bell: reread while a source is getting ready | `notifications.cloche.attente` | 3 s | 1 to 60 | Wait before rereading the bell when one of its sources has not finished its first reading (after an API restart). |
| Reminder if still ongoing after | `notifications.rappel.heures` | 0 h | 0 to 720 | An event already sent and still ongoing is reminded to the same systems after this delay, then after each further delay. 0: never. |
| Webhook: try timeout | `notifications.webhook.delai` | 10 s | 1 to 120 | Time given to an outgoing webhook to accept a sending, at each attempt. |
| Webhook: retries | `notifications.webhook.tentatives` | 2 times | 0 to 10 | Extra attempts when a webhook does not answer or returns a 5xx error; a refusal (4xx) is not retried. |
| Webhook: pause between two tries | `notifications.webhook.pause` | 5 s | 0 to 300 | Wait before each new attempt of an outgoing webhook. |
| Personal webhooks: allowed internal hosts | `notifications.webhooks-personnels.hotes-internes` | (empty) | 1000 characters at most | Internal network hosts (exact names, separated by commas) a person may send their notifications to; empty: none. |
| Personal webhooks: time to resolve the name | `notifications.webhooks-personnels.dns` | 3 s | 1 to 30 | Time given to DNS to resolve a personal webhook's host (on test and on send); past it, the name is refused and nothing is sent. |
| Report email: sent | `rapport.mail.actif` | Enabled | — | The weekly report goes out on the set day and time, through mail. Layout: Settings › Notifications › Report email. |
| Report email: day | `rapport.mail.jour` | Monday | — | Sending day; the report covers the 7 days before. |
| Report email: time | `rapport.mail.heure` | 8 am | 0 to 23 | Sending time (server time). |
| Report email: missed slot sent within | `rapport.mail.rattrapage` | 12 h | 1 to 72 | API stopped at sending time: the report goes out on its restart within this delay, never after. |
| Report mail: send attempts per week | `rapport.mail.essais` | 3 | 1 to 10 | A scheduled send that failed (mail server unreachable, send cut) is tried again up to this number of attempts in the same slot. |
| Report mail: pause between two attempts | `rapport.mail.essais-pause` | 15 min | 1 to 120 | Time left between two scheduled send attempts of the same slot. |
| Report email: recipients | `rapport.mail.destinataires` | (empty) | 1000 characters at most | Addresses separated by commas. Empty: the recipients of the email settings. |
| Report email: datacenters | `rapport.mail.datacenters` | (empty) | 1000 characters at most | Identifiers of the report's datacenters, separated by commas. Empty: all. |
| Report email: short version | `rapport.mail.court` | Disabled | — | Title, circles, recommendation and button only. |
| Report email: figures read again every | `rapport.mail.relecture` | 6 h | 1 to 48 | Figures (histories of nodes, VMs and storages) are read again in the background at this interval, then just before sending. |
| Backups: VM late beyond | `rapport.mail.sans-sauvegarde` | 24 h | 1 to 720 | Daily tracking: a VM whose last backup is older is mentioned in Reports › Backups (adjustable in place), a datacenter's Backups tab and the report email. The “VM without a backup” alert (Notification configuration) has its own threshold. |
| Report email: storage full within | `rapport.mail.plein-sous` | 30 days | 1 to 365 | A storage that will be full before this delay (month's slope) is mentioned in “To do soon”. |
| Report email: simultaneous reads | `rapport.mail.lectures-simultanees` | 4 | 1 to 16 | Histories read at a time on a datacenter while reading the figures again. |
| Report email: length of the AI recommendation | `rapport.mail.ia-longueur` | 600 tokens | 100 to 4000 | Tokens at most of the AI's answer for the week's recommendation. |

#### Notification settings {#configuration-des-notifications}

This page (`/settings/notifications`) says which event makes a notification, to which system and at which threshold. **Choose the events →**, on a webhook in Integrations, leads here too.

- The **default thresholds**, at the top, set the delay before alerting, the fill level, the deadline and the repetitions (`notifications.seuil.*` settings). On a row, a grey **Threshold** follows the default and a blue one is its own. Its cross goes back to the default.
- **Health** shows the alert on the [Health](sante.md) page. **Report** mentions it in the [report email](#mail-de-rapport). **As soon as it happens** sends it at once.
- **To** picks the systems set up in [Integrations](integrations.md) and the outgoing webhooks.
- An event is sent only once, with no repetition while it lasts. With no system set up, your choices are kept and will go out as soon as one is.
- **In progress** shows what the engine sees, since when, and why each event went out or not, for example *waiting for its threshold: 3 min of 5*.
- A node offline or in maintenance silences its other notifications. A check unticked in **Health** no longer shows on the [Health](sante.md) page.

##### What reaches the bell {#evenements-de-la-cloche}

- Every event sent also reaches the bell. Everyone can turn a family off there in My account.
- Findings of the Backups family (PBS datastore full soon, VM without backup) reach it as long as **Health** is ticked on their row, even without **As soon as it happens** or any system.
- **Run with warnings** goes to the bell only by default, without mail or Teams. Untick **As soon as it happens** on its row to remove it.
- **Every run (summary)** never goes there, only by mail or webhook.
- **Rights request expired** tells the admin once when their request to remove or grant an admin role was left 24 h without confirmation. Mail and Teams can be ticked.

Here are the events of each group:

| Group | Events |
|---|---|
| Infrastructure | Node offline, quorum lost, node above the threshold (CPU, RAM), storage or Ceph full, HA resource in error, certificate expiring, pending updates |
| Backups | Run failed, not started, with warnings; **every run (summary)**, the [backup email](outils.md#mail-de-sauvegarde); PBS datastore almost full, VM without a backup |
| Operations | Proxmox task failed, maintenance finished or paused, VM locked too long, Docker container stopped or failing, Docker host unreadable |
| Lab and clients | Lab environment expiring, extension request, client check failed |
| Security | Local login refused or blocked, API/MCP key created or revoked, arming request, new person without permissions, sign-in with an emergency account |

#### Report email {#mail-de-rapport}

This page (`/settings/report-mail`) sets the weekly email: who receives it, when, and what it contains. Every item in the mail is clickable.

- Set the sending at the top. With no recipient, the mail goes to the email recipients. With no datacenter ticked, it covers them all.
- **Preview** shows the mail with last week's figures. **Send a test** sends it to an address you choose.
- Drag an item from the left into the mail, or click it to add it at the end. **Two columns** puts two side by side.

##### The items of the mail {#objets-du-mail}

- **Weekly report** (title, period, datacenters, PBS and VMs), **Backups**, **Usage per datacenter** and **What changed** give the figures. **Circles** shows one ring per keyword.
- **Recommendation of the week** is written by the AI from the figures, without any name being sent to it. Without a key, it is the most urgent rule.
- **Above the threshold** shows one square per node, at its peak. **The hungriest** lists the VMs, per datacenter or over the whole estate.
- **To look at** lists the Health points ticked **Report**. **To do soon** announces the storage almost full, the packages, the certificates and the lab.
- **Capacity** shows the CPU, RAM and storage that are short or have no known trend, the p95 of the month and “full in ~N months”, as in Reports › Load.
- **Text** and **Free HTML** accept keywords. **Open {app}** is a button, absent if no public address is set.

##### Keywords {#mots-cles}

- A keyword is a figure or a text computed at each sending, such as `{{points_a_voir}}` or `{{paquets}}`. It goes in a text, a circle or the HTML.
- Keywords are provided for the periods, datacenters, PBS, backups, certificates and lab. **New keyword** creates your own and shows its value on the latest figures read.
- A keyword used in the mail cannot be deleted.

### Interface {#interface}

This group sets how often pages refresh, how long lists are and the display thresholds, including those of the [Dashboard](dashboard.md), the [datacenters and nodes](datacenters.md) and the [drop-down lists](navigation.md#listes-deroulantes-et-filtres).

**Themes** (“Appearance” setting):

- The preview follows the hovered or chosen theme. Nothing is saved before **Save**.
- The base theme “wilco” is the one of a new installation, and its name is reserved. A chosen theme that no longer exists gives way to the default theme.
- **Add a theme** takes a `.zip`, modelled on the `themes/` folder (`wilco.zip`, `GUIDE-IA.md`). Its content is described in [Themes](themes.md).
- The decorative bubble of the cards on the Datacenters page only appears if the theme keeps shapes (`shapes`) for that page.
- A `.zip` dropped in the server's themes folder (`/app/data/themes`) is imported when the API starts or with **Reread the folder**. The summary says what is added, replaced or refused, and why.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| "Getting started" card closed | `interface.pour-commencer.ferme` | Disabled | — | Hidden from the dashboard when ticked; untick to see it again. |
| Default language | `interface.langue` | French | — | Interface language for those who have not chosen theirs; everyone changes it for themselves. |
| Clients space | `interface.espace-clients` | Disabled | — | Shows the Clients space (menu, search, help, dashboard tiles) to the people allowed to use it. Disabled: it is hidden, nothing is deleted. Reload the page after the change. |
| Bulk actions bar: at the bottom or at the top | `interface.barre-groupee.position` | At the bottom | — | Position of the bulk actions bar for those who have not chosen theirs: at the bottom of the screen, or at the top over the page's key figures; everyone changes it in My account. |
| Maxima period ("max 24 h") | `interface.dashboard.periode-max` | 24 h | 1 to 35 | Period of the dotted maximum on each usage bar (“max 24 h”). Proxmox keeps 35 h. |
| Appearance: default theme | `interface.theme` | `wilco` | 40 characters at most | Sign-in page, emails, and whoever has not picked theirs; everyone changes it for themselves ([Themes](themes.md)). |
| Appearance: loading indicator motion | `apparence.chargement.mouvement` | Follow the theme | — | Motion of the loading indicator: Rock (it swings 30° at most, less each time, then settles), Full turn (it spins on itself) or Still. "Follow the theme" lets the chosen theme decide (Rock if it sets nothing). A system set to reduced motion always keeps it still. |
| Live rhythm | `interface.direct.rythme` | 1 s | 1 to 3600 | Interval between readings of the live curves of tiles and cards (nodes, VMs, Ceph) while a page is open: one measure per interval, 1 s at the fastest, as long as you like up to 1 h. If a reading takes longer, the next one waits for its end. Nothing is stored. Replaces the "Traffic per interface and IOPS of a VM" setting. |
| Default window | `interface.direct.fenetre` | 5 min | — | Length of the small curves and of the detail at first opening: 5, 15 or 60 min; each person then keeps their own. |
| Measures in the disc | `interface.direct.mesures-rond` | 10 | 10 to 60 | Number of measures drawn in the disc of the CPU and RAM tiles (VM, node pages): the disc starts empty when the page opens and fills with the measures received since, then slides. At least 10. |
| Live average | `interface.direct.moyenne` | 5 min | 1 to 5 | Span of the average that fills the bar of the CPU and RAM tiles while the live curve is shown (“avg. 5 min · max 24 h”). Computed on the readings received since the page was opened (5 min kept at most). |
| Live tile curve | `interface.direct.courbe-tuile` | 2 min | 1 to 5 | Span shown by the small “Live” curve of the CPU and RAM tiles (VM, node, datacenter pages): less history than the default window of the other curves. The detail (click) keeps its own window. |
| Backups: growth flagged | `interface.rapports.sauvegardes.croissance` | 10 % | 1 to 1000 | Growth over 30 days of one of the biggest backups (Reports › Backups) from which it turns orange. |
| Backups: rate in green | `interface.rapports.sauvegardes.taux-vert` | 90 % | 1 to 100 | Share of protected VMs or successful runs (Reports › Backups) from which the ring is green. |
| Backups: rate in orange | `interface.rapports.sauvegardes.taux-orange` | 70 % | 0 to 100 | Share from which the ring is orange (at most the green rate); below it, it is red. |
| Inventory check | `interface.inventaire.verification` | 60 s | 15 to 600 | Interval of the background check of the VM list; the page is only updated if it changed. |
| Inventory figures update | `interface.inventaire.chiffres` | 10 min | 1 to 60 | Interval at which the CPU, RAM and uptime shown by the inventory are updated, list unchanged. |
| Maxima re-read | `interface.dashboard.cache-max` | 5 min | 1 to 60 | Interval of the background read of the Proxmox history for the maxima. |
| Simultaneous maxima reads | `interface.max.lectures-paralleles` | 4 reads | 1 to 32 | Histories read at the same time per datacenter for the maxima. |
| Pending config changes read again | `interface.inventaire.config-attente` | 5 min | 1 to 120 | Interval of the background read of the pending config changes of running VMs (inventory). The VM page reads them when it opens. |
| Simultaneous reads of the pending config | `interface.inventaire.config-attente-lectures` | 4 reads | 1 to 32 | VMs read at the same time per datacenter for the pending config changes. |
| Changes shown in the pending config tooltip | `interface.inventaire.config-attente-infobulle` | 5 changes | 1 to 50 | Pending config changes listed on hover (inventory, VM page); beyond that, “and N more”. |
| Help: text search results | `interface.aide.recherche-resultats` | 30 results | 5 to 200 | Results “in the text” at most in the help search (one line per section containing the words typed). |
| Help: sections for “On this page” | `interface.aide.sommaire-sections` | 4 sections | 2 to 20 | Number of “##” sections from which a help page is “long” and gets the “On this page” outline. |
| Charts: gap that breaks the line | `interface.graphiques.trou-pas` | 3 steps | 1 to 100 | Two points of a chart further apart than this number of steps (the usual spacing between two points) are not joined: the line is broken over the gap. |
| Charts: hover zones | `interface.graphiques.zones-survol` | 240 zones | 20 to 2000 | Most hover zones per chart (the value bubble); a denser chart is hovered through evenly spread zones. |
| Web links: team tools | `interface.liens.outils` | (empty) | 1000 characters at most | Tools shown at the top of the Web links page (“Semaphore=https://semaphore.example.com, Grafana=https://grafana.example.com”). |
| Grouping of re-reads after a change | `interface.relecture.regroupement` | 800 ms | 100 to 10000 | Grouping delay of reads after a change: one burst, one read. |
| Datacenters page refresh | `interface.datacenters.rafraichissement` | 30 s | 0 to 600 | Interval at which the Datacenters pages and the pages are read again. 0: Refresh button only. |
| Dashboard refresh | `interface.dashboard.rafraichissement` | 30 s | 10 to 600 | Interval of the automatic read of the dashboard widgets. |
| Dashboard read timeout | `interface.dashboard.delai-lecture` | 8 s | 3 to 120 | Beyond this, the dashboard shows its last read marked "Data from …" instead of waiting for an unreachable source. |
| Re-read of costly widgets | `interface.dashboard.relecture-lente` | 5 min | 1 to 60 | Interval at which costly widgets (Health, Ceph, N+1, PBS, steering) are read again. |
| Ceph capacity marker | `interface.ceph.repere` | 80 % | 50 to 99 | Marker on Ceph's raw capacity: how far to fill without worrying. |
| Slow OSD latency | `interface.ceph.osd-lent` | 50 ms | 1 to 10000 | Latency that marks an OSD as slow on the Ceph page. |
| Node page: Ceph re-read | `interface.ceph.relecture` | 60 s | 5 to 3600 | Age of the last Ceph read beyond which a node's page (Disks tab) reads it again; the Ceph page itself reads again from 5 s, whatever this setting. |
| Ceph page: re-read after an action | `interface.ceph.relecture-apres-action` | 15 s | 5 to 300 | After an action on an OSD, the Ceph page reads Ceph again at this interval as long as it has not become healthy again. |
| Ceph page: re-read duration after an action | `interface.ceph.relecture-apres-action-max` | 15 min | 1 to 120 | Beyond that, the page stops reading Ceph again on its own (“Reread Ceph” remains possible). |
| Dashboard RAM threshold | `interface.dashboard.seuil-ram` | 80 % | 50 to 99 | Marker on the RAM bars, the trend and the thresholds. |
| Dashboard critical threshold | `interface.dashboard.seuil-critique` | 90 % | 50 to 100 | Second marker of “Against the thresholds”. |
| Minimum trend history | `interface.dashboard.tendance-min` | 14 days | 3 to 180 | Below that, the trend projects nothing. |
| Trend: pace computed over the last N days | `interface.dashboard.tendance-jours` | 90 days | 30 to 365 | The RAM trend pace is the steeper slope between the last 30 days and this number of days (each day's maximum). |
| VMs with barely used vCPUs | `interface.dashboard.vcpu-peu-utilises` | 10 % | 1 to 50 | 24 h max CPU under which a VM is flagged “too many vCPUs?”. |
| Recent tasks on a node page | `interface.noeud.taches` | 50 tasks | 5 to 500 | Tasks shown in a node page's Tasks tab. |
| Task feed of a datacenter page | `interface.datacenter.fil-taches` | 5 tasks | 3 to 30 | Latest and next (Coming up) tasks of a datacenter's overview, side by side. |
| Last night's backups: period looked at | `interface.datacenter.nuit-sauvegardes` | 24 h | 1 to 168 | A more recent backup failure is “from last night” (a datacenter's page and its link to the inventory). |
| Busiest VMs of a datacenter page | `interface.datacenter.vm-chargees` | 5 VMs | 1 to 20 | VMs shown per list (CPU, RAM) in “Busiest VMs” of a datacenter's page. |
| "Coming up" of a datacenter page | `interface.datacenter.a-venir` | 7 days | 1 to 31 | Days looked at by the “Coming up” card (scheduled backups and maintenances) of a datacenter's page. |
| Recent tasks on a datacenter page | `interface.datacenter.taches` | 50 tasks | 5 to 500 | Tasks shown in a datacenter page's Tasks tab (the Tasks page shows them all). |
| Recent tasks on a VM page | `interface.vm.taches` | 100 tasks | 10 to 500 | Proxmox tasks shown in a VM page's Tasks tab (those from before a migration included). |
| Latest tasks of a VM summary | `interface.vm.taches-resume` | 5 tasks | 1 to 20 | Tasks listed under “Latest tasks” in a VM's summary; the Tasks tab shows them all. |
| A VM's “Its life”: events read | `interface.vm.vie` | 1000 events | 100 to 5000 | Proxmox tasks and {app} operations read at most for a VM's “Its life” (VM sheet, deleted VM), newest first. |
| A VM's “Its life”: kept | `interface.vm.vie-cache` | 30 s | 0 to 600 | How long a VM's “Its life” stays in memory: a reopened page reads neither Proxmox nor the log again (0: read at each opening). |
| Operations on a VM page | `interface.vm.operations` | 50 operations | 10 to 500 | Latest numbered operations shown by “…” › Operations on a VM's page; “View all” opens Tasks. |
| Gauges in orange | `interface.vm.seuil-orange` | 70 % | 1 to 100 | Usage that turns a gauge orange: CPU and RAM of a VM, rings and bars of the pages, report mail (apart from gauges with their own thresholds: Health, Ceph, dashboard). |
| Gauges in red | `interface.vm.seuil-rouge` | 90 % | 1 to 100 | Usage from which a gauge turns red (above the orange threshold). |
| Last backup in orange on a VM page | `interface.vm.sauvegarde-orange` | 24 h | 1 to 8760 | Age of the last successful backup from which the Backups tab chip turns orange. |
| Re-read of deleted VMs in the inventory | `interface.inventaire.vm-supprimees` | 60 s | 0 to 3600 | Minimum interval between two searches for deleted VMs that still have a backup. 0: always. |
| Threshold of “Recently restarted” in the inventory | `interface.inventaire.redemarree-heures` | 24 h | 1 to 720 | A VM running for fewer hours than this is “Recently restarted” (inventory Status filter). |
| How long a just-converted template is shown | `interface.inventaire.modele-delai` | 3 min | 1 to 30 | After a successful conversion to a template, the VM stays shown as a template for this delay if Proxmox still shows it as a VM. |
| VM reusing a number: margin on its creation date | `interface.inventaire.vm-reprise-marge` | 60 s | 0 to 3600 | What {app} keeps about a VM (OS read, firewall profiles applied) from before the creation of the current VM with the same number, minus this margin, belongs to a deleted VM: it is forgotten. |
| Last backup in red on a VM page | `interface.vm.sauvegarde-rouge` | 48 h | 1 to 8760 | Age of the last backup that turns red (also for Health). |
| Running tasks of a VM | `interface.vm.taches-en-cours` | 10 s | 2 to 300 | Interval at which a VM's running tasks are read again, page open. |
| SSH: user | `interface.vm.termius-utilisateur` | `root` | 64 characters at most | User of the copied SSH command (ssh user@IP): VM page, inventory, Services. Empty: no user. |
| Widgets at most on a dashboard | `interface.dashboard.max-widgets` | 30 widgets | 5 to 60 | Widgets at most per layout (personal or a role's): each one adds reads. |
| Display link validity | `interface.murs.lien-jours` | 90 days | 1 to 365 | Days during which a wall screen's link opens the wall without signing in; a revoked link stops at once. |
| Display link: inactive creator | `interface.murs.lien-createur-jours` | 30 days | 1 to 365 | A link created by an Entra ID or configuration account (rights held from the token, unknown to the database) is reported in Health when this account has done nothing in the application for this delay. |
| Display link: view kept | `interface.murs.tele-cache` | 5 s | 0 to 60 | The same wall screen view is served again for this delay to the screens of the same link (wall unchanged); a revocation still applies at once; 0: computed at each display. |
| Wall screen page duration | `interface.murs.page-secondes` | 30 s | 5 to 600 | Seconds each page of a wall screen stays up before the next one (a multi-page wall). |
| Wall screen "New" duration | `interface.murs.nouveau-secondes` | 60 s | 10 to 600 | Seconds a machine that just entered a fault stays on a blue background in Problem machines. |
| Columns of a wall screen page | `interface.murs.colonnes` | 3 columns | 2 to 4 | Columns of a new wall screen page, and of an older wall without columns, arranged into columns when first opened. |
| Time to undo an action | `interface.annuler.secondes` | 10 s | 3 to 60 | Seconds during which "Cancel" reverts an action done without confirmation (deleting a wall, brought back from the bin). |
| Bin: duration | `interface.corbeille.duree` | 30 days | 1 to 365 | Days during which a deleted object (wall, firewall profile, schedule, theme, probe) stays in the bin; after that it is erased for good. |
| I/O wait flagged on a node page | `interface.noeud.attente-es` | 5 % | 1 to 100 | Marker of the “I/O wait” curve of a node's page. |
| Packages, subscription and certificates kept on a node's page | `interface.noeud.lectures-gardees` | 300 s | 0 to 3600 | How long a node's page serves its last read, preloaded when the datacenter opens; read again in the background afterwards. 0: read at every opening. |
| Host settings kept on a node's page | `interface.noeud.reglages-gardes` | 300 s | 0 to 3600 | How long « Set up the host » (repositories, NTP, clock, DNS) serves its last read; read again in the background afterwards. 0: read again in the background at every opening. |
| Node load charts kept | `interface.noeud.courbes-gardees` | 60 s | 0 to 600 | How long a node's curves serve their last read, preloaded when the datacenter opens. 0: read every time. |
| Re-read of packages after "Refresh packages" | `interface.rapports.relecture-apt` | 8 s | 1 to 120 | Delay before reading the list again after “Refresh packages” (apt update). |
| Reports re-read | `interface.rapports.relecture` | 300 s | 60 to 86400 | Interval of the background read of the reports (DR, updates, Ceph, backups, Load, Vulnerabilities and Installed snapshots). |
| Load: views kept warm | `interface.rapports.charge.vues-gardees` | 12 intervals | 1 to 288 | A Load view opened within this number of “Reports re-read” intervals is re-read in the background (at most at the step of its history); beyond that, it is forgotten. |
| Updates: many packages | `interface.rapports.mises-a-jour.beaucoup` | 10 packages | 1 to 500 | Pending packages that turn a node orange; a security fix, red. |
| Backups: largest shown | `interface.rapports.sauvegardes.plus-grosses` | 5 VMs | 1 to 50 | VMs of “The biggest backups” (Reports › Backups), the largest first. |
| Backups: forced re-read at most every | `interface.rapports.sauvegardes.relecture-min` | 60 s | 10 to 3600 | “Read now” in Reports › Backups reads everything again at most once per this delay; before that, the last read is served. |
| Report history: retention | `rapports.historique.jours` | 180 days | 7 to 3650 | Report runs kept in the database (vulnerabilities per VM, backup coverage, updates, DR, Ceph): removed beyond this delay, once a day. |
| Vulnerabilities: fixed ones shown for | `rapports.historique.corrigees` | 30 days | 1 to 3650 | Reports › Vulnerabilities shows the fixed vulnerabilities (gone from a re-read VM) over this number of days, with their date. |
| Report history: runs shown | `rapports.historique.passages` | 100 lines | 10 to 2000 | Number of runs listed by a report's “History” (the most recent). |
| Network diagram: VLANs summarised beyond | `interface.rapports.reseau.vlan-resume` | 40 VLANs | 5 to 5000 | Beyond this number of VLANs, a datacenter shows them as one summary block (“498 VLANs ›”) on the diagrams. |
| Network report re-read | `interface.rapports.reseau.relecture` | 600 s | 60 to 86400 | Interval of the background read of the Network report (also read at start). “Read now” reads again at once. |
| Simultaneous reads of the Network report | `interface.rapports.reseau.lectures-paralleles` | 8 VMs | 1 to 32 | VMs read at the same time per datacenter for the Network report. |
| Letters of the client name in VM names | `interface.rapports.reseau.prefixe-client` | 0 letters | 0 to 10 | Letters shared by a VLAN's VM names that give the client (e.g. 3). 0: never. |
| Ports to check in the Network report | `interface.rapports.reseau.ports-sensibles` | `22, 3389, 8006` | 200 characters at most | Ports flagged “to check” when the PVE firewall opens them to all sources (separated by commas). |
| Network report hops | `interface.rapports.reseau.rebonds.actifs` | Enabled | — | After each read of the Network report, each node traces the path to the other sites (SSH key). |
| Hops: at most | `interface.rapports.reseau.rebonds.sauts` | 15 hops | 1 to 30 | Hops at most of a traceroute (the script stops at 30). |
| Hops: wait for an answer | `interface.rapports.reseau.rebonds.attente` | 2 s | 1 to 5 | Wait for each hop; a silent hop is noted “*”. |
| Hops: targets per node | `interface.rapports.reseau.rebonds.cibles` | 8 targets | 1 to 16 | Targets traced per node (gateways first, then PBS). |
| Hops: maximum duration per node | `interface.rapports.reseau.rebonds.duree` | 120 s | 10 to 900 | Beyond that, a node's hops are kept as they are and the read moves on to the next one. |
| Hops: nodes read at the same time | `interface.rapports.reseau.rebonds.paralleles` | 4 nodes | 1 to 16 | Nodes that trace their hops at the same time. |
| Firewall tunnels: read timeout | `interface.rapports.reseau.pare-feu.delai` | 20 s | 5 to 120 | Maximum duration of reading a firewall's IPsec tunnels (API or SSH); beyond that, “not read”. |
| Firewall tunnels: firewalls read at the same time | `interface.rapports.reseau.pare-feu.paralleles` | 4 firewalls | 1 to 16 | Firewalls read at the same time after each read of the Network report. |
| UniFi: call timeout | `interface.rapports.reseau.unifi.delai` | 20 s | 5 to 120 | Maximum duration of a call to a UniFi controller. |
| UniFi: clients read at most | `interface.rapports.reseau.unifi.clients` | 2000 clients | 200 to 20000 | Clients read at most per UniFi controller (pages of 200) to find each host's port. |
| Firewall: log lines | `interface.pare-feu.journal.lignes` | 50 lines | 10 to 1000 | Last lines of the firewall log read for a node or a VM (Firewall tab). |
| Load: RRD RAM above allocated | `interface.rapports.charge.ram-seuil` | 105 % | 100 to 1000 | Reports › Load and optimisation: a VM is listed apart when the RRD RAM peak exceeds this share of the allocated RAM (the value is never corrected). |
| Load: fullest Ceph host | `interface.rapports.charge.reco.ceph-plein` | 70 % | 30 to 95 | Reports › Load and optimisation › Recommendations: OSD usage of a host from which Ceph is flagged, before Ceph's “nearfull” alert. |
| Load: a node's I/O wait | `interface.rapports.charge.reco.attente-es` | 30 % | 5 to 100 | Reports › Load and optimisation › Recommendations: a node's I/O wait peak from which a recommendation appears. |
| Load: vCPU margin | `interface.rapports.charge.reco.vcpu-marge` | 25 % | 0 to 200 | Reports › Load and optimisation › Recommendations: a VM has too many vCPUs when it has more than its peak of cores used plus this margin. |
| Load: an OSD's latency | `interface.rapports.charge.reco.latence-osd` | 20 ms | 1 to 1000 | Reports › Load and optimisation › Recommendations: an OSD's commit latency from which a recommendation appears. |
| Load: recommendations shown | `interface.rapports.charge.reco.affichees` | 6 | 1 to 30 | Reports › Load and optimisation › Recommendations: number shown at first, the others behind “See the others”. |
| Load: length of the AI's answer | `interface.rapports.charge.reco.ia-jetons` | 1500 tokens | 300 to 8000 | Reports › Load and optimisation › Ask the AI: at most this many tokens in the answer (the ideas for all areas). |
| Load: target fill | `interface.rapports.charge.capacite.cible` | 70 % | 30 to 95 | Reports › Load and capacity: fill to get back to; the missing quantity is what brings the p95 below this share. |
| Load: CPU short | `interface.rapports.charge.capacite.cpu` | 80 % | 30 to 100 | Reports › Load and capacity: threads used at p95, over the host's threads, from which CPU is short. |
| Load: RAM short | `interface.rapports.charge.capacite.ram` | 75 % | 30 to 100 | Reports › Load and capacity: RAM used at p95, over the host's RAM, from which RAM is short. |
| Load: storage short | `interface.rapports.charge.capacite.stockage` | 80 % | 30 to 100 | Reports › Load and capacity: storage used from which disks are short. |
| Load: node IOwait | `interface.rapports.charge.capacite.iowait` | 5 % | 1 to 100 | Reports › Load and capacity: I/O wait at p95 from which a node's disks are slow. |
| Load: CPU contention | `interface.rapports.charge.capacite.contention` | 10 % | 1 to 100 | Reports › Load and capacity: CPU pressure (PSI “some”) at p95 from which a node is contended. |
| Load: trend history | `interface.rapports.charge.capacite.tendance` | 14 days | 1 to 365 | Reports › Load and capacity: measured span below which no fill date is given (“trend unknown”). |
| Load: build vCPU | `interface.rapports.charge.capacite.build` | 3 vCPU | 1 to 128 | Reports › Load and capacity: a dev VM counts as a build when it uses more vCPU than this. |
| Load: undersized VM, threshold | `interface.rapports.charge.capacite.sous-dim` | 80 % | 50 to 100 | Reports › Load and capacity: share of vCPU used above which a VM counts its busy hours. |
| Load: undersized VM, duration | `interface.rapports.charge.capacite.sous-dim-heures` | 10 h | 1 to 720 | Reports › Load and capacity: busy hours per month above which a VM is undersized. |
| Load: VM anomaly, threshold | `interface.rapports.charge.capacite.anomalie` | 95 % | 50 to 100 | Reports › Load and capacity: share of vCPU used which, held without a break, points to a likely anomaly. |
| Load: VM anomaly, duration | `interface.rapports.charge.capacite.anomalie-heures` | 6 h | 1 to 168 | Reports › Load and capacity: unbroken time at the anomaly threshold above which the VM is flagged. |
| Load: VM capped in bursts | `interface.rapports.charge.capacite.rafales` | 98 % | 50 to 100 | Reports › Load and capacity: share of vCPU used that counts as the ceiling during bursts. |
| Load: host swap | `interface.rapports.charge.capacite.swap` | 0 MiB | 0 to 65536 | Reports › Load and capacity: peak swap used above which a host is flagged. |
| Load: dev VM group | `interface.rapports.charge.capacite.groupe-dev` | (empty) | 500 characters at most | Reports › Load and capacity: name patterns of development VMs, comma separated (* : any characters). Empty: none. |
| Load: ci VM group | `interface.rapports.charge.capacite.groupe-ci` | (empty) | 500 characters at most | Reports › Load and capacity: name patterns of continuous integration VMs, comma separated (* : any characters). Empty: none. |
| Load: business hours start | `interface.rapports.charge.capacite.heures-debut` | 8 h | 0 to 23 | Reports › Load and capacity: local hour when business hours start. |
| Load: business hours end | `interface.rapports.charge.capacite.heures-fin` | 19 h | 1 to 24 | Reports › Load and capacity: local hour when business hours end (excluded). |
| Load: business days | `interface.rapports.charge.capacite.jours-ouvres` | `1,2,3,4,5` | 20 characters at most | Reports › Load and capacity: business days, 1 for Monday to 7 for Sunday, comma separated. |
| Load: power supply threshold | `interface.rapports.charge.capacite.alimentation` | 85 % | 10 to 100 | Reports › Load and capacity: share of the power supplies' capacity that the peak draw must not exceed. |
| Load: contended VMs shown | `interface.rapports.charge.capacite.contention-vm` | 10 | 1 to 100 | Reports › Load and capacity: number of the most CPU-contended VMs (PSI pressure at p95) shown in the Contention section. |
| Load: Ceph latency sampling | `interface.rapports.charge.capacite.ceph-echantillon` | 10 min | 1 to 120 | Reports › Load and capacity: time between two samples of the OSD latencies (Proxmox only gives the instant value; p95 is computed on the samples). |
| Load: Ceph latency history | `interface.rapports.charge.capacite.ceph-historique` | 168 h | 1 to 720 | Reports › Load and capacity: how long the OSD latency samples are kept in memory (lost when the API restarts). |
| Load: baselines kept | `interface.rapports.charge.capacite.references` | 5 | 1 to 50 | Reports › Load and capacity: "before / after" baselines kept per datacenter, the active one included; the oldest are deleted. |
| Load: expected loading time | `interface.rapports.charge.duree-prevue` | 15 s | 1 to 600 | Reports › Load and optimization: time announced by the loading bar until the API has built this report once (then the median of the last 5 reads). |
| Reverse proxy: read kept | `interface.reverse-proxy.relecture` | 300 s | 30 to 86400 | Period during which the Reverse proxy page shows the proxies' last read before reading them again. “Read again” reads again at once. |
| Reverse proxy: read timeout | `interface.reverse-proxy.delai` | 15 s | 3 to 120 | Maximum duration of reading a proxy (Traefik API, an HAProxy's SSH); beyond that, “unreadable configuration”. |
| Reverse proxy: addresses never declared automatically | `interface.reverse-proxy.ecartes` | (empty) | 2000 characters at most | Addresses that detection no longer declares (separated by commas): a deleted proxy is added to it. Removing one lets it be detected again. When full, the oldest are removed. |
| Reverse proxy: port probe | `interface.reverse-proxy.essai-ports` | 2 s | 1 to 30 | Probe timeout of ports 80 and 443 of an unreadable proxy (what {app} sees anyway). |
| Reverse proxy: groups collapsed above | `interface.reverse-proxy.groupes-replies` | 12 sites | 1 to 1000 | Graphic view: above this number of sites on one proxy, the sites of the same application are collapsed into one row and the flow scrolls. |
| Reverse proxy: write account | `interface.reverse-proxy.compte-ecriture` | `wilco` | 32 characters at most | SSH account of {app} on a proxy's server to add, change, remove a site ({app} key, commands through sudo). Empty: changes off. |
| Reverse proxy: Traefik configuration | `interface.reverse-proxy.traefik-statique` | `/etc/traefik/traefik.yml` | 200 characters at most | Static configuration file of Traefik, read to find the folder of files (providers.file.directory) where {app} writes its sites. |
| Reverse proxy: size of a written file | `interface.reverse-proxy.taille-ecriture` | 1024 KB | 16 to 65536 | Maximum size of a file written by the {app} root script on the proxy (Traefik site, haproxy.cfg); beyond it, refused without changing anything. Taken into account at the next "Connect". |
| Reverse proxy: wait after a change | `interface.reverse-proxy.attente-ecriture` | 20 s | 5 to 120 | After writing a site on Traefik, wait for its router; beyond it or in error, the previous file is put back. |
| Re-read of connection pills | `interface.connexion.rafraichissement` | 60 s | 15 to 3600 | Interval at which the header's badges are read again, in addition to real time. |
| Search in drop-down lists | `interface.listes.recherche` | 8 values | 0 to 1000 | Values beyond which a drop-down list has a search. 0: always. |
| Appearance: default theme | `interface.theme` | `wilco` | 40 characters at most | Sign-in page, emails, and whoever has not chosen their own; everyone changes it for themselves. |
| Inventory: shape of the CPU and RAM indicator | `interface.inventaire.indicateur` | Thin bar | — | Shape of the fill under the configured value (vCPUs, GB of RAM): thin bar, ring or half ring; the fill tells the usage read with the inventory. |
| Default window | `interface.direct.fenetre` | 5 min | — | Span of the small curves and of the detail on first opening: 5, 15 or 60 min; everyone then keeps their own. |
| Task banner: line of a successful operation | `interface.mestaches.fin-reussie` | 5 s | 1 to 120 | How long the green row of a successful operation stays shown in the collapsed task banner, before it closes. |
| Task banner: line of an operation with a warning | `interface.mestaches.fin-alerte` | 15 s | 1 to 600 | How long the yellow row of an operation that ended with a warning stays shown in the collapsed task banner; a failure (red row) stays until clicked. |
| Availability: retention | `interface.rapports.disponibilite.conservation` | 365 days | 30 to 3650 | Availability history kept; beyond it, it is deleted (12 months at least for the full report). |
| Availability: target | `interface.rapports.disponibilite.objectif` | 99.9 % | 50 to 100 | Availability from which a node, cluster or PBS is green (Reports › Availability, page tiles); below, orange. |
| Availability: red below | `interface.rapports.disponibilite.rouge` | 99 % | 0 to 100 | Availability under which a node, cluster or PBS turns red (at most the objective). |
| Availability: unmeasured beyond | `interface.rapports.disponibilite.trou` | 300 s | 60 to 86400 | Delay without a connection check beyond which the period is not measured (application stopped): neither for nor against. |
| Instance banner | `interface.bandeau-instance` | (empty) | 120 characters at most | Text shown at the top of every page of an instance that is not production (Lab, trial). Empty: no banner. |

### Observability {#observabilite}

This group links {app} to Loki, Prometheus and Grafana ([Metrics and Prometheus](metriques.md)). Three cards come before the settings: Loki (secret and test), Prometheus (scrape token) and Grafana (push of the four provided dashboards). The Loki secret and the Grafana token go to the connector vault, never into a setting or an API response. Changing the address of Loki, Prometheus or Grafana erases the secret typed for the old one.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Loki: address | `operations.loki.adresse` | (empty) | 256 characters at most | Base address of Loki ("http://loki:3100"). Empty: node logs are read at the source. VMs and containers are always read at the source. |
| Loki: tenant | `operations.loki.locataire` | (empty) | 64 characters at most | Value of the X-Scope-OrgID header, if Loki separates its tenants. Empty: no header. |
| Loki: authentication | `operations.loki.authentification` | None | — | None, user and password (Basic) or token (Bearer). The secret is kept in the vault, never shown. |
| Loki: user | `operations.loki.identifiant` | (empty) | 128 characters at most | User of the Basic authentication; its password is in the vault. |
| Loki: node label | `operations.loki.etiquette-noeud` | `host` | 64 characters at most | Name of the Loki label that carries the node name (the Proxmox one). Default "host". |
| Loki: response delay | `operations.loki.delai` | 10 s | 2 to 60 | Beyond it, the read falls back to the source for the node concerned. |
| Prometheus address | `prometheus.url` | (empty) | 300 characters at most | Prometheus API address (e.g. http://prometheus:9090). Empty: the VM and node charts come from Proxmox history. |
| Timeout of a Prometheus read | `prometheus.delai` | 10 s | 2 to 60 | Time given to Prometheus to answer; beyond it, the chart falls back to Proxmox history. |
| Label filter | `prometheus.filtre` | (empty) | 200 characters at most | Labels added to every query, for several clusters in the same Prometheus (e.g. cluster="{datacenter}": {datacenter} becomes the datacenter id). Empty: no filter. |
| /metrics page | `metrics.actif` | Disabled | — | Publishes the {app} metrics in Prometheus format, for an API/MCP key carrying the “Metrics” right. Off by default. |
| Metrics: keep time | `metrics.cache` | 120 s | 0 to 3600 | The costly metrics (node-loss margin, failed backups) are read at most at this interval, whatever Prometheus' frequency. |
| Grafana: address | `observabilite.grafana.adresse` | (empty) | 256 characters at most | Grafana base address, https only ("https://grafana.example.com"): its token goes with every call. Empty: no push of the provided dashboards. |
| Grafana: response delay | `observabilite.grafana.delai` | 15 s | 2 to 120 | Time given to Grafana to answer each call of the push or the test. |
| Each request's duration in the log | `observabilite.durees.journal` | Enabled | — | One line per API request (route, status, duration, Proxmox calls and their duration), with no VM name nor secret, and a summary per route. |
| Duration summary | `observabilite.durees.synthese` | 5 min | 1 to 60 | Interval of the per-route duration summary (median and 95th percentile) written to the log. |
| Slow read in the log | `observabilite.durees.lente` | 500 ms | 0 to 60000 | An API read (GET) longer than this delay writes a warning line (route, duration, Proxmox calls), even without each request's duration: the part of the page that keeps you waiting. 0: none. |
| API pause watch | `observabilite.pauses.intervalle` | 1 s | 0 to 60 | Interval of the watch that measures how late an API timer wakes up (garbage collector, busy threads); 0: stopped. |
| API pause in the log | `observabilite.pauses.seuil` | 500 ms | 50 to 60000 | A watch delay longer than this writes a warning line: garbage collector pauses, heap size, threads and pending work. |

### Management {#pilotage-direction}

The figures of [steering](pilotage.md) depend on the costs, assumptions and history set here. The **Set the costs** function alone is enough to change them.

| Setting | Key | Default | Bounds | Effect |
|---|---|---|---|---|
| Monthly cost of a GB of RAM | `pilotage.cout.ram` | €2 / GB / month | 0 to 1000 | Full cost of a GB of RAM per month (depreciated purchase, hosting, energy, maintenance). |
| Monthly cost of a TB of storage | `pilotage.cout.stockage` | €15 / TB / month | 0 to 100000 | Full cost of a TB of storage per month: infrastructure cost. |
| RAM of a standard node | `pilotage.noeud-type.ram` | 512 GB | 16 to 16384 | RAM of the server you would buy: the purchase decision counts in nodes of this size. |
| Minutes saved per lab environment | `pilotage.roi.minutes-gagnees` | 90 min | 0 to 10000 | Time to prepare an environment by hand without the lab: basis of the return on investment. |
| Hourly cost of a person | `pilotage.roi.cout-horaire` | €50 / h | 0 to 10000 | Loaded cost of an hour of work, to value the time saved. |
| More people (purchase decision) | `pilotage.decision.personnes` | 5 people | 1 to 1000 | People added in the purchase decision; each widget can change it. |
| Growth pace period | `pilotage.decision.fenetre` | 30 days | 7 to 365 | Period whose reserved RAM trend is extended to date the lab's ceiling. |
| Lab RAM cap | `pilotage.labo.plafond-ram` | 0 GB | 0 to 1048576 | Lab RAM without a “Max total lab RAM” set. 0: RAM of the lab cluster, minus its other VMs. |
| People in the top users | `pilotage.top.utilisateurs` | 10 people | 3 to 100 | People listed by “Top lab users” (by reserved RAM). |
| Daily snapshot time | `pilotage.instantanes.heure` | 1 am | 0 to 23 | Local time of the daily snapshot (also taken at start if it is missing). |
| Snapshot retention | `pilotage.instantanes.retention` | 730 days | 30 to 3650 | Retention period of the steering snapshots. |
| History sent to widgets | `pilotage.historique.jours` | 90 days | 90 to 366 | Days of snapshots sent to the steering widgets (at least 90). |

## Rights {#droits}

Not everyone sees the same settings. Here is what each function allows.

- The “Settings” function lets you read and change the settings ([Permissions](droits.md)).
- With only the “Set the costs” function, the page is limited to the *Management* group. The API refuses the other keys.
- Anyone signed in can read the values useful to the interface, such as the arming duration or the colour thresholds. None of them is sensitive.
