# Troubleshooting {#depannage}

This page helps you get past an error message or a strange behaviour. A large table gives the likely cause and the fix for each symptom. Three failures that take longer to fix have their own section.

## At a glance {#en-resume}

- **[Find a message](#symptomes)**: go from the symptom to the cause, then to the fix.
- **[NFS in a container](#nfs-conteneur)**: mount a share, even for an unprivileged container.
- **[Mellanox card](#vlan-mellanox)**: restore the network cut by a VLAN bridge.
- **[Upgrade to 9](#demarrage-apres-montee)**: boot a server that loops before GRUB.
- **[Logs](#journaux)**: read what {app}'s containers say.

## Steps {#etapes}

Follow them in order: most messages have their row in the table.

1. Read the whole message, and click **Technical details** if there are any.
2. Look for its start in the table below (**Ctrl+F**), **Symptom** column.
3. Apply the **What to do** column.
4. No luck: click **Copy the details** and attach them to the ticket, with the {app} version.

## Good to know {#bon-a-savoir}

- A [Health](sante.md) point already carries its action: try it first.
- An action always leaves its line in the [audit log](taches-audit.md), whether it succeeded, failed or was refused.

## Messages and symptoms {#symptomes}

The table roughly follows {app}'s pages: connection to Proxmox, services and packages, maintenance, arming, console, then slowness. The “…” stand for a name or a number.

| Symptom | Likely cause | What to do |
|---|---|---|
| “TLS certificate rejected” on test | Self-signed certificate not pinned. | Compare the fingerprint, then **Pin and test again** ([First steps](premiers-pas.md#epingler-lempreinte-tls)). |
| “TLS certificate rejected” on a datacenter that used to work | Certificate renewed. | Pin it again; better: the [cluster CA](premiers-pas.md#epingler-la-ca-du-cluster). |
| “TLS certificate of “…” rejected: not signed by the pinned CA, or expired” | Wrong CA, expired certificate, or interception. | Copy `/etc/pve/pve-root-ca.pem` of this cluster again. |
| “The main URL does not answer: the application goes through a fallback URL” | A fallback URL took over. | Nothing urgent: automatic return. |
| “0 cores”, empty bars, evacuation refused | A role left on `/nodes` hides `Sys.Audit`. | Remove the ACL on `/nodes` ([First steps](premiers-pas.md#noeuds-sans-statistiques)). |
| “Permission check failed” | Missing privilege. | Complete the role (*API tokens*). |
| PBS page at zero while the server backs up | PBS token without read rights. | Commands on the PBS page, then **Check the rights again** ([details](pbs.md#droits-du-jeton-et-diagnostic)). |
| “backup owner check failed” | Group owner differs from the storage user. | Change the owner ([details](pbs.md#proprietaire-incoherent)). |
| “Token of … without Sys.Modify on / (apt update)” | Old role. | Complete the role on `/`; the list refreshes every night in the meantime. |
| Client import empty, “No pool read” | Token without `Pool.Audit`. | Add it to the role on `/`, then reopen **Import**. |
| Services: “Agent: execution blocked in the VM” | The QEMU agent refuses `guest-exec` (by default on Red Hat, AlmaLinux, Rocky). | New VM created from a cloud-init template with the agent snippet (Alma, Rocky, RHEL): nothing to do. Existing VM: **Copy the command** (Services, Services report, Vulnerabilities report) and paste it in the VM, as administrator. |
| Software: “Packages not read: SELinux prevents the QEMU agent from running rpm” | On Red Hat, AlmaLinux and Rocky, SELinux confines the agent's commands (`virt_qemu_ga_t`) and denies them rpm and its database. | In the VM, run `semanage permissive -a virt_qemu_ga_t` (package `policycoreutils-python-utils`), then **Read again**. The agent is then no longer confined, but its denials are still logged. |
| Software: “Installed KBs not read (SSH key script older than version N)” | Windows VM read by an older script: neither build nor KBs. | **Update the script** (Integrations › Maintenance SSH key), then **Read again**. |
| Software: “System not supported by the MSRC database” | A Windows that MSRC does not name as {app} does (Windows Server “version 23H2”, Windows 8.1). | Nothing to do: its Windows vulnerabilities are not checked. |
| Vulnerabilities report: “Windows vulnerability database unreachable” | MSRC does not answer, or a month (about 25 MB) exceeds the timeout. | Allow outbound `api.msrc.microsoft.com`, or raise “Vulnerabilities: database timeout”; then **Retry**. |
| Services: “maintenance script in version N, … required” | Old SSH key script. | **Update the script** (Integrations › Maintenance SSH key). |
| Services: “QEMU agent missing” | Agent not installed, stopped, or disabled. | Install `qemu-guest-agent`, enable the agent (VM page), restart the VM. |
| Packages: “The QEMU agent's answer to the command could not be read” (code 125) | The agent is stopped, refuses `guest-exec` (Alma, Rocky), or qm refuses the command: its message follows. With “got timeout”, the SSH key script is in version 25, whose accents kill the QEMU agent of Debian 13. | With “got timeout”: **Update the script** (version 26 and later). Otherwise, `systemctl status qemu-guest-agent` in the VM. On Alma and Rocky, allow `guest-exec` (“execution blocked” row above). In other cases, read qm's message. |
| Packages: “The command did not finish within the QEMU agent's timeout” (code 124) | Overloaded VM, or stuck agent. | Try again; otherwise `systemctl restart qemu-guest-agent` in the VM. |
| Packages: “Refused in the VM or by the node” (code 3) | VM migrated meanwhile, Windows VM (apt and dnf only), or update already started. The message says which, for example “Update already started in the VM”, “Update log missing in the VM” or “Neither apt nor dnf in the VM”. | VM migrated: start again from its page. Update already started: wait for it to finish. Windows: **Update Windows**. |
| Packages: “old script” | The node's SSH key script is too old to read the packages. | Update of a VM: nothing to do, it first installs the up-to-date script. Otherwise, **Update** on the “Old SSH key script” point of [Health](sante.md). |
| Packages: “The VM's QEMU agent does not answer” (before starting) | Agent stopped or disabled: nothing was started. | `systemctl status qemu-guest-agent` in the VM, then start again. |
| ISO: “System disk of … too full” | The file goes through the node's system disk before the storage. | Free space on the node, or **Download** by address (no transit). |
| Maintenance: “Action expected” | No API endpoint, missing privilege, or unexpected question. | **View the operation**, follow the instruction, **Done**. |
| Maintenance: shutdown refused (“Entry point”) | Only entry point of the cluster. | Add fallback URLs, or Restart. |
| Maintenance finished, node off | “Shut down”: it does not come back on its own. | Power it on, then **Bring back**. |
| Maintenance paused after “Evacuate” | A VM is still running on the node. | Move or stop it, then **Fixed, try again**; or stop. |
| Step: “Node … not responding: outcome unknown” | Node silent beyond the maximum wait, or task not found. | Check in Proxmox, then **Retry the task** if needed. |
| Update console “unavailable” | Reserved to `root@pam`, never to a token. | SSH key, Semaphore or by hand. |
| “HA did not start the migration to …” | Target outside the HA group, in maintenance, or “ignored”. | `ha-manager status`. |
| “Console closed: maximum duration of 8 h reached.” | Safeguard. | Open it again ([Settings](parametres.md#securite)). |
| “Datacenter “…” is read-only: arm it before any change.” | Production not armed (or arming expired). | Arm (4-digit code). |
| “Wrong arming code” / “has expired” | Mistyped, 2 min passed or 3 errors. | Copy the new code. |
| A page reacts to no click | Blazor script not loaded. | Ctrl+F5; behind a proxy, let `/_framework/` and WebSockets through. |
| “noVNC requires a secure context” (browser console) | {app} served over HTTP. | [TLS reverse proxy](installation.md#reverse-proxy-tls). |
| The console stays on “Connecting…” | WebSocket blocked, `VM.Console` missing, VM stopped. | Check the proxy (`Upgrade`), the token, the VM. |
| “Too many failures: sign-in blocked” | 5 wrong passwords for this account. | Wait 5 min. |
| “Too many failures from your address” | 20 wrong passwords from the same address, all accounts together (NAT, proxy). | Wait 5 min; behind a shared address, raise “Failures before an address is blocked” (0: per account only). |
| “Unreadable answer from Proxmox “…”” | Unexpected answer (version, proxy). | `docker compose logs api`; report it with the version. |
| Datacenter “unreachable” | Network, DNS or port 8006 closed from `api`. | `docker compose exec api curl -k https://<node>:8006/api2/json/version` (401 = the network goes through). |
| Datacenter “slow, not read” (home, Inventory, reports, MCP) | No answer within the [set wait](parametres.md#connexion-a-proxmox) (10 s); the other datacenters are shown without waiting for it. | Reload later: the read goes on in the background. If this Proxmox is always slow, raise “Wait for a datacenter before calling it slow”. |
| The API restarts in a loop, its log says “another … core uses this database” | Another {app} runs on the same database: two at a time is refused. | Stop the other one (`docker compose down` in its folder); this one then starts by itself. An older {app}, without this check, is not stopped if it starts afterwards. |
| Health: “Checks not done” | Missing right or API endpoint. | Read the reason shown. |

## NFS in a container {#nfs-conteneur}

A container mounts an NFS share only if it is **privileged** and the **NFS** feature is ticked. An unprivileged container goes through the node.

### Privileged container {#nfs-privilegie}

1. On the container page, open **Options** › **Features**, tick **NFS** and save (datacenter armed). Proxmox reserves this feature for `root`: {app} writes it through the node's [maintenance SSH key](integrations.md#cle-ssh-de-maintenance). A running container takes it at its next start (**Restart**).
2. On the NFS server, open `/etc/exports`. The `no_root_squash` option prevents the container's `root` from being mapped to an anonymous user:
   ```
   /share/backups *(sec=sys,rw,anonuid=0,anongid=0,no_root_squash,no_subtree_check)
   ```
   The first word is the shared folder, `*` says for whom, and the rest sets the access. Reload the file with `exportfs -ra`.
3. In the container, add this line to `/etc/fstab`:
   ```
   nfs-server:/share/backups /mnt/backups nfs vers=3,nouser,atime,auto,retrans=2,rw,dev,exec 0 0
   ```
4. Mount everything:
   ```sh
   mount -a
   ```

### Unprivileged container {#nfs-non-privilegie}

The **NFS** box is greyed out. Mount the share on the node, then hand it to the container with a folder mount point. Write it on the node (`pct set 101 -mp0 /mnt/share,mp=/mnt/share`), because {app} only adds new volumes ([VM page](fiche-vm.md#onglets)).

The container's users are shifted by **100000**: its `root` is user 100000 on the node. To give it the rights, run on the node:

```sh
chown -R 100000:100000 /mnt/share
```

### Going from privileged to unprivileged {#nfs-convertir}

Use **Convert** (container page › Options, [VM page](fiche-vm.md#onglets)). Before that, in the running container, remove postfix's random number devices if there are any:

```sh
rm -f /var/spool/postfix/dev/{urandom,random}
```

## Network down with a VLAN bridge on a Mellanox card {#vlan-mellanox}

After making a bridge “VLAN aware”, all traffic of the physical card stops. `dmesg` repeats this message:

```
mlx5_core 0000:01:00.1: mlx5e_vport_context_update_vlans: netdev vlans list size (4080) > (512) max vport list size, some vlans will be dropped
```

**The cause**: the `mlx5` driver of Mellanox ConnectX cards cannot offload 4,094 VLANs to the card. It misbehaves if the port is not in promiscuous mode. A bond already puts its ports in that mode, so the failure mostly hits a single port under a bridge.

**The fix** goes in `/etc/network/interfaces`, on the physical port (the name is an example):

```
auto enp1s0f1np1
iface enp1s0f1np1 inet manual
        post-up ip link set dev $IFACE promisc on
        pre-up ethtool -K $IFACE rx-vlan-filter off
```

1. Edit the file on the node, in its shell.
2. Apply with `ifreload -a`, or restart the node through the [maintenance](outils.md#maintenance-dun-noeud).
3. Check: `ethtool -k enp1s0f1np1 | grep rx-vlan-filter` says `off`, and `dmesg` no longer shows a “vlans list size” line.

The kernel then filters the VLANs instead of the card, which costs a little more CPU. Source: [apalrd.net, “Mellanox tip”](https://www.apalrd.net/posts/2023/tip_mellanox/).

## Server that no longer boots after the upgrade to 9 {#demarrage-apres-montee}

This failure hits a server with two disks, an EFI partition (ESP) on each and a RAID for the rest. Only one ESP is kept up to date. After the upgrade, the firmware boots from the other, whose loader is outdated, and the server loops before GRUB.

### Before the upgrade {#avant-la-montee}

- The **Upgrade to 9** card ([Tools](outils.md#monter-en-9)) shows a **Boot** line, with the room left in `/boot` and the state of the ESPs. Fix what it reports before launching.
- The “No room left for a new kernel” point of [Health](sante.md#datacenters-et-noeuds) watches the room on every node. The state of the ESPs is only read on the card.

### Repairing the boot {#reparer-le-demarrage}

Boot from a rescue system, on a USB key or shipped with the server. The disk names are examples to adapt.

1. Assemble the RAIDs and check them:
   ```sh
   mdadm --assemble --scan
   cat /proc/mdstat
   blkid | grep -E '/dev/md'
   ```
2. Mount the root and `/boot` (`/mnt/etc/fstab` says which RAID is `/`):
   ```sh
   mount /dev/md1 /mnt
   grep -v '^#' /mnt/etc/fstab
   mkdir -p /mnt/boot /mnt/boot/efi /mnt/boot/efi2
   mount /dev/md0 /mnt/boot
   ```
3. Mount **both** ESPs:
   ```sh
   mount /dev/nvme0n1p1 /mnt/boot/efi
   mount /dev/nvme1n1p1 /mnt/boot/efi2
   ```
4. Prepare the chroot:
   ```sh
   mount -t proc /proc /mnt/proc
   mount --rbind /sys /mnt/sys
   mount --rbind /dev /mnt/dev
   mount --rbind /run /mnt/run
   chroot /mnt /bin/bash
   ```
5. Reinstall GRUB and the initramfs, inside the chroot:
   ```sh
   apt update
   apt install --reinstall grub-efi-amd64 mdadm efibootmgr
   mdadm --detail --scan > /etc/mdadm/mdadm.conf
   update-initramfs -u -k all
   update-grub
   ```
6. Install GRUB on the first ESP:
   ```sh
   grub-install --target=x86_64-efi --efi-directory=/boot/efi --bootloader-id=debian --recheck
   ```
7. Copy `EFI/` to the second one:
   ```sh
   mkdir -p /boot/efi2/EFI
   rsync -aH --delete /boot/efi/EFI/ /boot/efi2/EFI/
   ```
8. Create one boot entry per disk:
   ```sh
   efibootmgr -c -d /dev/nvme0n1 -p 1 -L "Debian nvme0" -l '\EFI\debian\grubx64.efi'
   efibootmgr -c -d /dev/nvme1n1 -p 1 -L "Debian nvme1" -l '\EFI\debian\grubx64.efi'
   efibootmgr -v
   ```
9. Put the fallback loader in place, which the firmware looks for if it ignores its entries:
   ```sh
   mkdir -p /boot/efi/EFI/BOOT /boot/efi2/EFI/BOOT
   cp -a /boot/efi/EFI/debian/grubx64.efi /boot/efi/EFI/BOOT/BOOTX64.EFI
   cp -a /boot/efi2/EFI/debian/grubx64.efi /boot/efi2/EFI/BOOT/BOOTX64.EFI
   ```
10. Set the order, with the identifiers only (example):
    ```sh
    efibootmgr -o 0001,0002,0000
    ```
11. Leave and restart:
    ```sh
    exit
    umount -R /mnt
    reboot
    ```

### If a step fails {#reparer-le-demarrage-echec}

- **Secure Boot** must be off.
- If `/boot/efi` is missing in the mounted root, create it with `mkdir -p /boot/efi`.
- If `grub-install` says `/sys/firmware/efi` is absent, the chroot does not see the UEFI. Keep the copy of `EFI/` and create the entries with `efibootmgr`, as in step 8.
- If the server still loops, turn **Fast Boot** off in the BIOS and pick “Debian nvme1” in the boot menu.

## Logs {#journaux}

When the message shown is not enough, read {app}'s logs on the machine that runs it:

```sh
docker compose logs -f api   # Proxmox calls, audit, console
docker compose logs -f web   # sign-ins, interface
```

An error's “Technical details” give a correlation identifier, to look for in these logs. **Copy the details** gathers everything the ticket needs ([Copy button](taches-audit.md#bouton-copier)).
