# Dépannage

Cette page aide à sortir d'un message d'erreur ou d'un comportement étrange. Un grand tableau donne, pour chaque symptôme, la cause probable et le geste. Trois pannes plus longues à régler ont leur propre section.

## En résumé {#en-resume}

- **[Trouver un message](#symptomes)** : passer du symptôme à la cause, puis au geste.
- **[NFS dans un conteneur](#nfs-conteneur)** : monter un partage, même pour un conteneur non privilégié.
- **[Carte Mellanox](#vlan-mellanox)** : rétablir le réseau coupé par un pont VLAN.
- **[Montée en 9](#demarrage-apres-montee)** : faire redémarrer un serveur qui boucle avant GRUB.
- **[Journaux](#journaux)** : lire ce que disent les conteneurs de {app}.

## Les étapes {#etapes}

Suivez-les dans l'ordre : la plupart des messages ont leur ligne dans le tableau.

1. Lisez le message en entier, et cliquez **Détails techniques** s'il y en a.
2. Cherchez son début dans le tableau ci-dessous (**Ctrl+F**), colonne **Symptôme**.
3. Appliquez la colonne **Que faire**.
4. Sans résultat : cliquez **Copier les détails** et joignez-les au ticket, avec la version de {app}.

## Bon à savoir {#bon-a-savoir}

- Un point de la [Santé](sante.md) porte déjà son geste : essayez-le d'abord.
- Une action laisse toujours sa ligne dans le [journal d'audit](taches-audit.md), qu'elle soit réussie, ratée ou refusée.

## Messages et symptômes {#symptomes}

Le tableau suit à peu près les pages de {app} : connexion à Proxmox, services et paquets, maintenance, armement, console, puis lenteurs. Les « … » remplacent un nom ou un numéro.

| Symptôme | Cause probable | Que faire |
|---|---|---|
| « Certificat TLS refusé » au test | Certificat auto-signé pas épinglé. | Comparer l'empreinte, puis **Épingler et retester** ([Premiers pas](premiers-pas.md#epingler-lempreinte-tls)). |
| « Certificat TLS refusé » sur un datacenter qui marchait | Certificat renouvelé. | Réépingler ; mieux : la [CA du cluster](premiers-pas.md#epingler-la-ca-du-cluster). |
| « Certificat TLS de « … » refusé : non signé par la CA épinglée, ou expiré » | Mauvaise CA, certificat expiré, ou interception. | Recopier `/etc/pve/pve-root-ca.pem` de ce cluster. |
| « L'URL principale ne répond pas : l'application passe par une URL de secours » | Une URL de secours a pris le relais. | Rien d'urgent : retour automatique. |
| « 0 cœurs », barres vides, évacuation refusée | Un rôle resté sur `/nodes` masque `Sys.Audit`. | Retirer l'ACL de `/nodes` ([Premiers pas](premiers-pas.md#noeuds-sans-statistiques)). |
| « Permission check failed » | Privilège manquant. | Compléter le rôle (*Jetons d'API*). |
| Page PBS à zéro alors que le serveur sauvegarde | Jeton PBS sans droits de lecture. | Commandes de la fiche du PBS, puis **Revérifier les droits** ([détail](pbs.md#droits-du-jeton-et-diagnostic)). |
| « backup owner check failed » | Propriétaire du groupe différent de l'utilisateur du stockage. | Changer le propriétaire ([détail](pbs.md#proprietaire-incoherent)). |
| « Jeton de … sans Sys.Modify sur / (apt update) » | Rôle ancien. | Compléter le rôle sur `/` ; la liste se rafraîchit chaque nuit en attendant. |
| Import des clients vide, « Aucun pool lu » | Jeton sans `Pool.Audit`. | L'ajouter au rôle sur `/`, puis rouvrir **Importer**. |
| Services : « Agent : exécution bloquée dans la VM » | L'agent QEMU refuse `guest-exec` (d'office sur Red Hat, AlmaLinux, Rocky). | VM neuve créée depuis un modèle cloud-init avec le snippet de l'agent (Alma, Rocky, RHEL) : rien à faire. VM déjà là : **Copier la commande** (Services, rapport Services, rapport Vulnérabilités) et la coller dans la VM, en administrateur. |
| Logiciels : « Paquets non lus : SELinux empêche l'agent QEMU de lancer rpm » | Sous Red Hat, AlmaLinux et Rocky, SELinux confine les commandes de l'agent (`virt_qemu_ga_t`) et leur refuse rpm et sa base. | Dans la VM, lancer `semanage permissive -a virt_qemu_ga_t` (paquet `policycoreutils-python-utils`), puis **Relire**. L'agent n'est alors plus confiné, mais ses refus restent journalisés. |
| Logiciels : « KB installées non lues (script de la clé SSH antérieur à la version N) » | VM Windows lue par un script plus ancien : ni build ni KB. | **Mettre à jour le script** (Intégrations › Clé SSH de maintenance), puis **Relire**. |
| Logiciels : « Système non pris en charge par la base MSRC » | Windows que MSRC ne nomme pas comme {app} (Windows Server « version 23H2 », Windows 8.1). | Rien à faire : ses failles Windows ne sont pas vérifiées. |
| Rapport Failles : « Base des failles Windows injoignable » | MSRC ne répond pas, ou un mois (25 Mo environ) dépasse le délai. | Ouvrir `api.msrc.microsoft.com` en sortie, ou monter « Failles : délai d'une base » ; puis **Réessayer**. |
| Services : « script de maintenance en version N, … requise » | Script de la clé SSH ancien. | **Mettre à jour le script** (Intégrations › Clé SSH de maintenance). |
| Services : « Agent QEMU absent » | Agent non installé, arrêté, ou désactivé. | Installer `qemu-guest-agent`, activer l'agent (fiche VM), redémarrer la VM. |
| Paquets : « La réponse de l'agent QEMU à la commande n'a pas pu être lue » (code 125) | L'agent est arrêté, refuse `guest-exec` (Alma, Rocky), ou qm refuse la commande : son message suit. Avec « got timeout », le script de la clé SSH est en version 25, dont les accents tuent l'agent QEMU de Debian 13. | Avec « got timeout » : **Mettre à jour le script** (version 26 et plus). Sinon, `systemctl status qemu-guest-agent` dans la VM. Sous Alma et Rocky, permettre `guest-exec` (ligne « exécution bloquée » ci-dessus). Dans les autres cas, lire le message de qm. |
| Paquets : « La commande n'a pas fini dans le délai de l'agent QEMU » (code 124) | VM surchargée, ou agent bloqué. | Réessayer ; sinon `systemctl restart qemu-guest-agent` dans la VM. |
| Paquets : « Refusé dans la VM ou par le nœud » (code 3) | VM migrée entre-temps, VM Windows (apt et dnf seulement), ou mise à jour déjà lancée. Le message dit laquelle, par exemple « Mise à jour déjà lancée dans la VM », « Journal de la mise à jour absent dans la VM » ou « Ni apt ni dnf dans la VM ». | VM migrée : relancer depuis sa fiche. Mise à jour déjà lancée : attendre sa fin. Windows : **Mettre à jour Windows**. |
| Paquets : « script ancien » | Le script de la clé SSH du nœud est trop ancien pour lire les paquets. | Mise à jour d'une VM : rien à faire, elle pose d'abord le script à jour. Sinon, **Mettre à jour** sur le point « Script de la clé SSH ancien » de la [Santé](sante.md). |
| Paquets : « L'agent QEMU de la VM ne répond pas » (avant le lancement) | Agent arrêté ou désactivé : rien n'a été lancé. | `systemctl status qemu-guest-agent` dans la VM, puis relancer. |
| ISO : « Disque système de … trop plein » | Le fichier passe par le disque système du nœud avant le stockage. | Libérer de la place sur le nœud, ou **Télécharger** par adresse (sans transit). |
| Maintenance : « Action attendue » | Pas de point d'API, privilège manquant, ou question imprévue. | **Voir l'opération**, suivre la consigne, **C'est fait**. |
| Maintenance : arrêt refusé (« Point d'entrée ») | Seul point d'entrée du cluster. | Ajouter des URL de secours, ou Redémarrer. |
| Maintenance terminée nœud arrêté | « Arrêter » : il ne revient pas seul. | Le rallumer, puis **Récupérer**. |
| Maintenance suspendue après « Évacuer » | Une VM tourne encore sur le nœud. | La déplacer ou l'arrêter, puis **C'est réglé, réessayer** ; ou interrompre. |
| Étape : « Nœud … sans réponse : issue inconnue » | Nœud muet au-delà de l'attente maximale, ou tâche introuvable. | Vérifier dans Proxmox, puis **Relancer la tâche** au besoin. |
| Console de mise à jour « indisponible » | Réservée à `root@pam`, jamais à un jeton. | Clé SSH, Semaphore ou à la main. |
| « La HA n'a pas lancé la migration vers … » | Cible hors du groupe HA, en maintenance, ou « ignored ». | `ha-manager status`. |
| « Console fermée : durée maximale de 8 h atteinte. » | Garde-fou. | Rouvrir ([Paramètres](parametres.md#securite)). |
| « Datacenter « … » en lecture seule : armez-le avant toute modification. » | Production non armée (ou armement expiré). | Armer (code à 4 chiffres). |
| « Code d'armement incorrect » / « a expiré » | Mal recopié, 2 min passées ou 3 erreurs. | Recopier le nouveau code. |
| Une page ne réagit à aucun clic | Script Blazor non chargé. | Ctrl+F5 ; derrière un proxy, laisser passer `/_framework/` et les WebSockets. |
| « noVNC requires a secure context » (console du navigateur) | {app} servi en HTTP. | [Reverse proxy TLS](installation.md#reverse-proxy-tls). |
| La console reste sur « Connexion… » | WebSocket bloqué, `VM.Console` manquant, VM arrêtée. | Vérifier le proxy (`Upgrade`), le jeton, la VM. |
| « Trop d'échecs : connexion bloquée » | 5 mots de passe erronés pour ce compte. | Attendre 5 min. |
| « Trop d'échecs depuis votre adresse » | 20 mots de passe erronés depuis la même adresse, tous comptes confondus (NAT, proxy). | Attendre 5 min ; derrière une adresse partagée, monter « Échecs avant blocage d'une adresse » (0 : par compte seul). |
| « Réponse illisible de Proxmox « … » » | Réponse inattendue (version, proxy). | `docker compose logs api` ; à signaler avec la version. |
| Datacenter « injoignable » | Réseau, DNS ou port 8006 fermé depuis `api`. | `docker compose exec api curl -k https://<nœud>:8006/api2/json/version` (401 = le réseau passe). |
| Datacenter « lent, non lu » (accueil, Inventaire, rapports, MCP) | Pas de réponse dans le [délai réglé](parametres.md#connexion-a-proxmox) (10 s) ; les autres datacenters s'affichent sans l'attendre. | Recharger plus tard : la lecture continue en fond. Si ce Proxmox est toujours lent, monter « Délai d'un datacenter avant de le dire lent ». |
| L'API redémarre en boucle, son journal dit « Un autre cœur utilise cette base » | Un autre {app} tourne sur la même base : deux à la fois est refusé. | Arrêter l'autre (`docker compose down` dans son dossier) ; celui-ci démarre alors seul. Un {app} plus ancien, sans ce contrôle, n'est pas arrêté s'il démarre après. |
| Santé : « Vérifications non faites » | Droit ou point d'API manquant. | Lire la raison affichée. |

## NFS dans un conteneur {#nfs-conteneur}

Un conteneur ne monte un partage NFS que s'il est **privilégié** et que la fonction **NFS** est cochée. Un conteneur non privilégié passe par le nœud.

### Conteneur privilégié {#nfs-privilegie}

1. Dans la fiche du conteneur, ouvrez **Options** › **Fonctions**, cochez **NFS** et enregistrez (datacenter armé). Proxmox réserve cette fonction à `root` : {app} l'écrit par la [clé SSH de maintenance](integrations.md#cle-ssh-de-maintenance) du nœud. Un conteneur en marche la prend à son prochain démarrage (**Redémarrer**).
2. Sur le serveur NFS, ouvrez `/etc/exports`. L'option `no_root_squash` évite que `root` du conteneur soit ramené à un utilisateur anonyme :
   ```
   /partage/sauvegardes *(sec=sys,rw,anonuid=0,anongid=0,no_root_squash,no_subtree_check)
   ```
   Le premier mot est le dossier partagé, `*` dit pour qui, et le reste règle l'accès. Relisez le fichier avec `exportfs -ra`.
3. Dans le conteneur, ajoutez cette ligne à `/etc/fstab` :
   ```
   serveur-nfs:/partage/sauvegardes /mnt/sauvegardes nfs vers=3,nouser,atime,auto,retrans=2,rw,dev,exec 0 0
   ```
4. Montez le tout :
   ```sh
   mount -a
   ```

### Conteneur non privilégié {#nfs-non-privilegie}

La case **NFS** est grisée. Montez le partage sur le nœud, puis donnez-le au conteneur par un point de montage de dossier. Écrivez-le sur le nœud (`pct set 101 -mp0 /mnt/partage,mp=/mnt/partage`), car {app} n'ajoute que des volumes neufs ([fiche VM](fiche-vm.md#onglets)).

Les utilisateurs du conteneur sont décalés de **100000** : son `root` est l'utilisateur 100000 du nœud. Pour lui donner les droits, lancez sur le nœud :

```sh
chown -R 100000:100000 /mnt/partage
```

### Passer de privilégié à non privilégié {#nfs-convertir}

Utilisez **Convertir** (fiche du conteneur › Options, [fiche VM](fiche-vm.md#onglets)). Avant, dans le conteneur en marche, retirez les générateurs de nombres aléatoires de postfix s'il y en a :

```sh
rm -f /var/spool/postfix/dev/{urandom,random}
```

## Réseau coupé avec un pont VLAN sur une carte Mellanox {#vlan-mellanox}

Après avoir rendu un pont « compatible VLAN », tout le trafic de la carte physique s'arrête. `dmesg` répète ce message :

```
mlx5_core 0000:01:00.1: mlx5e_vport_context_update_vlans: netdev vlans list size (4080) > (512) max vport list size, some vlans will be dropped
```

**La cause** : le pilote `mlx5` des cartes Mellanox ConnectX ne sait pas décharger 4 094 VLAN dans la carte. Il se comporte mal si le port n'est pas en mode « promiscuous ». Un bond met déjà ses ports dans ce mode, donc la panne touche surtout un port seul sous un pont.

**La correction** se fait dans `/etc/network/interfaces`, sur le port physique (le nom est un exemple) :

```
auto enp1s0f1np1
iface enp1s0f1np1 inet manual
        post-up ip link set dev $IFACE promisc on
        pre-up ethtool -K $IFACE rx-vlan-filter off
```

1. Modifiez le fichier sur le nœud, dans son shell.
2. Appliquez avec `ifreload -a`, ou redémarrez le nœud par la [maintenance](outils.md#maintenance-dun-noeud).
3. Vérifiez : `ethtool -k enp1s0f1np1 | grep rx-vlan-filter` dit `off`, et `dmesg` n'affiche plus de ligne « vlans list size ».

Le noyau filtre alors les VLAN à la place de la carte, ce qui coûte un peu plus de processeur. Source : [apalrd.net, « Mellanox tip »](https://www.apalrd.net/posts/2023/tip_mellanox/).

## Serveur qui ne démarre plus après la montée en 9 {#demarrage-apres-montee}

Cette panne touche un serveur à deux disques, avec une partition EFI (ESP) sur chacun et un RAID pour le reste. Une seule ESP est tenue à jour. Après la montée de version, le firmware démarre sur l'autre, dont le chargeur est périmé, et le serveur boucle avant GRUB.

### Avant la montée {#avant-la-montee}

- La carte **Monter en 9** ([Outils](outils.md#monter-en-9)) montre une ligne **Démarrage**, avec la place de `/boot` et l'état des ESP. Corrigez ce qu'elle signale avant de lancer.
- Le point « Plus de place pour un nouveau noyau » de la [Santé](sante.md#datacenters-et-noeuds) surveille la place sur tous les nœuds. L'état des ESP ne se lit que sur la carte.

### Réparer le démarrage {#reparer-le-demarrage}

Démarrez sur un système de secours, par clé USB ou fourni avec le serveur. Les noms de disques sont des exemples à adapter.

1. Assembler les RAID et les vérifier :
   ```sh
   mdadm --assemble --scan
   cat /proc/mdstat
   blkid | grep -E '/dev/md'
   ```
2. Monter la racine et `/boot` (`/mnt/etc/fstab` dit quel RAID est `/`) :
   ```sh
   mount /dev/md1 /mnt
   grep -v '^#' /mnt/etc/fstab
   mkdir -p /mnt/boot /mnt/boot/efi /mnt/boot/efi2
   mount /dev/md0 /mnt/boot
   ```
3. Monter **les deux** ESP :
   ```sh
   mount /dev/nvme0n1p1 /mnt/boot/efi
   mount /dev/nvme1n1p1 /mnt/boot/efi2
   ```
4. Préparer le chroot :
   ```sh
   mount -t proc /proc /mnt/proc
   mount --rbind /sys /mnt/sys
   mount --rbind /dev /mnt/dev
   mount --rbind /run /mnt/run
   chroot /mnt /bin/bash
   ```
5. Réinstaller GRUB et l'initramfs, dans le chroot :
   ```sh
   apt update
   apt install --reinstall grub-efi-amd64 mdadm efibootmgr
   mdadm --detail --scan > /etc/mdadm/mdadm.conf
   update-initramfs -u -k all
   update-grub
   ```
6. Installer GRUB sur la première ESP :
   ```sh
   grub-install --target=x86_64-efi --efi-directory=/boot/efi --bootloader-id=debian --recheck
   ```
7. Copier `EFI/` sur la seconde :
   ```sh
   mkdir -p /boot/efi2/EFI
   rsync -aH --delete /boot/efi/EFI/ /boot/efi2/EFI/
   ```
8. Créer une entrée de démarrage par disque :
   ```sh
   efibootmgr -c -d /dev/nvme0n1 -p 1 -L "Debian nvme0" -l '\EFI\debian\grubx64.efi'
   efibootmgr -c -d /dev/nvme1n1 -p 1 -L "Debian nvme1" -l '\EFI\debian\grubx64.efi'
   efibootmgr -v
   ```
9. Poser le chargeur de repli, que le firmware cherche s'il ignore ses entrées :
   ```sh
   mkdir -p /boot/efi/EFI/BOOT /boot/efi2/EFI/BOOT
   cp -a /boot/efi/EFI/debian/grubx64.efi /boot/efi/EFI/BOOT/BOOTX64.EFI
   cp -a /boot/efi2/EFI/debian/grubx64.efi /boot/efi2/EFI/BOOT/BOOTX64.EFI
   ```
10. Régler l'ordre, avec les seuls identifiants (exemple) :
    ```sh
    efibootmgr -o 0001,0002,0000
    ```
11. Sortir et redémarrer :
    ```sh
    exit
    umount -R /mnt
    reboot
    ```

### Si une étape échoue {#reparer-le-demarrage-echec}

- **Secure Boot** doit être désactivé.
- Si `/boot/efi` manque dans la racine montée, créez-le avec `mkdir -p /boot/efi`.
- Si `grub-install` dit que `/sys/firmware/efi` est absent, le chroot ne voit pas l'UEFI. Gardez la copie de `EFI/` et créez les entrées avec `efibootmgr`, comme à l'étape 8.
- Si le serveur boucle encore, désactivez **Fast Boot** dans le BIOS et choisissez « Debian nvme1 » dans le menu de démarrage.

## Journaux {#journaux}

Quand le message affiché ne suffit pas, lisez les journaux de {app} sur la machine qui le fait tourner :

```sh
docker compose logs -f api   # appels Proxmox, audit, console
docker compose logs -f web   # connexions, interface
```

Les « Détails techniques » d'une erreur donnent un identifiant de corrélation, à chercher dans ces journaux. **Copier les détails** réunit tout ce qu'il faut au ticket ([bouton Copier](taches-audit.md#bouton-copier)).
