using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>What a signed action may send: the calls of the core under each code, and nothing else. Same cases as the Rust connector.</summary>
[TestFixture]
public sealed partial class JugeGestesTests
{
    private const string Alice = "oid-alice";
    private const string Empreinte = "commande/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Calls of the core: <c>codes | call | call</c>, <c>g11</c> for 1111 and 1211, <c>$</c> for the guest 104.</summary>
    private const string Acceptes = """
        g11 | POST $/status/start -
        g12 5312 | POST $/status/shutdown timeout=180&forceStop=1
        g13 | POST $/status/reboot -
        g14 | POST $/status/stop overrule-shutdown=1
        g15 | POST $/status/reset -
        g16 | POST $/status/suspend -
        g17 | POST $/status/resume -
        g19 | vm vm.redemarrer-service 104 0
        g18 | PUT $/config onboot=1 | PUT $/config startup=order=1 | PUT $/config delete=startup
        1122 | POST $/move_disk disk=scsi0&storage=ceph&delete=1
        1222 | POST /nodes/pve1/lxc/104/move_volume volume=rootfs&storage=ceph&delete=0
        g23 | POST /cluster/ha/resources sid=vm:104 | PUT /cluster/ha/resources/vm%3A104 state=ignored | DELETE /cluster/ha/resources/vm%3A105 - | DELETE /cluster/ha/resources/vm%3A104 -
        g24 | PUT /cluster/ha/resources/vm%3A104 state=stopped&delete=group,comment | DELETE /cluster/ha/resources/vm%3A104?purge=0 - | POST /cluster/ha/resources sid=vm:104
        g25 | DELETE /cluster/ha/resources/vm%3A104?purge=0 -
        g31 g97 2185 | POST /nodes/pve1/vzdump vmid=104&storage=pbs&mode=snapshot&remove=0&notes-template=x&protected=1&compress=zstd
        g37 | DELETE /nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-104-2026_11_01-02_00_00.vma.zst -
        g39 | PUT $/config protection=0
        g40 | PUT $/config hostpci0=mapping=gpu | PUT $/config usb1=host=1234:5678
        g41 | POST $/snapshot snapname=before&vmstate=1
        g42 | POST $/snapshot snapname=kept | POST $/snapshot/old/rollback start=1 | DELETE $/snapshot/s1 - | DELETE $/snapshot/s2 -
        g43 | DELETE $/snapshot/s1 -
        g43 | ssh replicate-snap-del a
        g44 | PUT $/config swap=512&cmode=tty&features=nesting=1&net0=name=eth0&delete=nameserver,searchdomain | ssh ct-features 104
        g45 | PUT $/config mp0=local:8
        g47 | POST $/snapshot snapname=a | ssh dist-upgrade x | POST $/agent/ping - | POST $/status/reboot -
        g50 | PUT $/config revert=cores
        g51 | PUT $/config cores=4&cpu=x86-64-v3&memory=current=4096&balloon=2048&name=web&net0=virtio,bridge=vmbr1&digest=abc | PUT $/config delete=cpulimit | PUT $/resize disk=scsi0&size=40G
        g52 | PUT $/config agent=1
        g53 | PUT $/config ostype=l26
        1392 1397 1542 1551 1571 1572 1637 | board veto.armement
        g54 | PUT $/config ciuser=a&cipassword=b&sshkeys=c&ciupgrade=0&ipconfig0=ip=dhcp&delete=nameserver | PUT $/cloudinit - | POST $/status/reboot - | ssh snippet-user a
        g56 | POST $/status/shutdown - | PUT $/config delete=ide2 | PUT $/config scsi1=local:cloudinit | POST $/status/start -
        g57 | ssh unlock 104 | PUT $/config onboot=0
        g58 | PUT $/config delete=description
        g59 | PUT $/config cpu=host
        g60 | PUT $/config tags=a;b
        g61 | PUT /pools/web vms=104&delete=1 | PUT /pools vms=104&delete=1&poolid=a/b | PUT /pools/shop vms=104&allow-move=1
        g62 | PUT $/resize disk=scsi0&size=+8G
        g63 | PUT $/config scsi1=ceph:32 | POST $/config scsi1=ceph:32
        g64 | PUT $/config ide2=none,media=cdrom&boot=order=scsi0 | PUT $/config ide2=nas:iso/a.iso,media=cdrom
        g65 | PUT $/config balloon=2048
        g66 | vm vm.ballon 104 0
        g67 | POST /nodes/pve1/replication/104-0/schedule_now -
        g68 g70 g79 | PUT $/config net0=virtio,link_down=1
        g74 | POST $/template -
        g75 | POST $/agent/set-user-password username=a&password=b
        g77 g78 | ssh defender-set 104
        g80 | PUT $/config delete=scsi1 | PUT $/config delete=unused0&digest=a
        g97 | PUT $/config memory=4096 | DELETE /cluster/ha/resources/vm%3A104 - | DELETE /cluster/ha/resources/vm%3A105 -
        g81 g97 | POST $/snapshot snapname=a | ssh pkg-update 104 | POST $/agent/ping - | POST $/status/reboot - | DELETE $/snapshot/a -
        g82 | POST /cluster/replication id=104-0&target=pve2
        1183 | PUT $/config delete=net1,ipconfig1
        g84 g93 g95 | PUT $/config scsi0=ceph:vm-104-disk-0,iops=500
        g85 | PUT $/config cpu=host&cores=4&delete=vcpus | POST $/status/shutdown - | POST $/status/start -
        1186 | ssh guest-run vm104:60:4096:c3luYzsgZWNobyAzID4gL3Byb2Mvc3lzL3ZtL2Ryb3BfY2FjaGVzOyBjYXQgL3Byb2MvbWVtaW5mbw== | PUT $/config balloon=1024 | vm vm.ballon 104 0
        1286 | ssh guest-run
        g87 g88 | PUT /cluster/replication/104-0 delete=disable
        g89 | DELETE /cluster/replication/104-0 -
        g90 2390 | ssh run-readonly x
        g91 | POST $/vncproxy websocket=1 | POST $/termproxy serial=serial0
        g92 1654 1655 1657 1788 | ssh guest-run
        g94 | PUT $/config boot=order=scsi0 | PUT $/config delete=scsi1 | PUT $/config delete=scsi0&boot=order=net0&digest=a
        g96 | PUT $/config boot=order=net0
        g98 | PUT $/config ide0=local:cloudinit
        g99 2199 2399 | DELETE /nodes/pve1/tasks/UPID%3Apve1%3A0001%3A0002%3A6720%3Aqmstart%3A104%3Aroot@pam%3A -
        1283 | ssh helper-lxc x
        2131 | POST /nodes/pve1/vzdump all=1&storage=pbs&exclude=105
        2133 | PUT /cluster/backup/job-1 schedule=daily | DELETE /cluster/backup/job-1 -
        2175 | PUT /storage/pbs delete=fingerprint
        2177 | POST /cluster/notifications/endpoints/sendmail name=wilco | PUT /cluster/notifications/matchers/wilco comment=a | POST /cluster/notifications/targets/wilco/test -
        2178 | DELETE /cluster/notifications/matchers/wilco - | DELETE /cluster/notifications/endpoints/sendmail/wilco -
        2224 | POST /cluster/ha/status/disarm-ha -
        2225 | POST /cluster/ha/status/arm-ha -
        2226 | POST /cluster/ha/rules rule=a | PUT /cluster/ha/groups/a nodes=pve1 | DELETE /cluster/ha/rules/a -
        2227 2251 | PUT /cluster/options ha=shutdown_policy=migrate
        2252 | ssh tfa-root 123456 | ssh tfa-recovery
        2253 | ssh corosync-link-write
        2254 | ssh corosync-restart
        2255 | ssh qnetd-install a | ssh qdevice-install | ssh qdevice-setup 192.0.2.4
        2256 | ssh qdevice-restart
        2257 | PUT /access/domains/pam tfa=type=oath
        2258 2259 | ssh corosync-link-edit
        2261 | POST /cluster/mapping/pci id=gpu&map=node=pve1,path=0000:01:00&map=node=pve2,path=0000:01:00
        2271 | POST /pools poolid=web
        9452 | POST /pools poolid=labo&comment=Lab
        2273 | DELETE /pools/web -
        2275 | PUT /pools/web storage=ceph&delete=1
        2278 | PUT /access/users/bob@pve enable=0
        2311 3111 | board bmc.ipmi.demarrer | board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset {"ResetType":"On"}
        2351 2354 3155 | board veto.armement
        2312 | POST /nodes/pve1/status command=shutdown | board bmc.ipmi.arreter
        2313 | POST /nodes/pve1/status command=reboot
        2315 | board bmc.ipmi.couper
        2321 | POST $/migrate target=pve2&online=1
        2328 | ssh ha-enable | ssh ha-disable
        2331 | ssh host-backup x
        2332 | ssh host-restore x
        2350 2356 | ssh net-apply 60 | ssh net-keep | ssh net-revert
        2311 | board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset/ {"ResetType":"On"}
        2311 | board bmc.redfish.action /redfish/v1/systems/1/actions/computersystem.reset {"ResetType":"On"}
        2352 | board bmc.redfish.action /redfish/v1/UpdateService/Actions/UpdateService.SimpleUpdate/ {"ImageURI":"x"}
        2352 | ssh repos x | POST /nodes/pve1/apt/update - | ssh accounts a | board bmc.redfish.action /redfish/v1/UpdateService/Actions/UpdateService.SimpleUpdate {"ImageURI":"x"}
        2355 | POST /cluster/acme/account name=a | POST /cluster/acme/plugins id=a | PUT /nodes/pve1/config acme=x | POST /nodes/pve1/certificates/acme/certificate -
        2357 | DELETE /nodes/pve1/network/vmbr1 - | POST /nodes/pve1/network iface=vmbr2 | PUT $/config net0=virtio,bridge=vmbr2 | PUT /nodes/pve1/network - | ssh net-guard 60 | ssh net-keep | ssh net-revert
        2360 | ssh sys-clean 200
        2361 | POST /nodes/pve1/services/pveproxy/restart -
        2362 | POST /nodes/pve1/network iface=vmbr9 | DELETE /nodes/pve1/network/vmbr9 -
        2363 | ssh net-guard 60 | PUT /nodes/pve1/network - | ssh net-keep
        2364 | ssh zfs-arc-max x
        2369 | ssh zpool-offline x | ssh zpool-replace x | ssh zpool-clear x
        2371 | ssh join x
        2381 3181 | ssh upgrade
        2382 | POST /nodes/pve1/apt/update -
        2383 2388 3183 3188 | ssh self-update
        2384 3184 | ssh governor powersave
        2385 3185 | ssh nag-remove
        2386 | ssh updatecerts | POST /nodes/pve1/certificates/custom certificates=x | PUT /nodes/pve1/certificates/acme/certificate -
        2391 | board bmc.redfish.action /redfish/v1/DellLCService/Actions/DellLCService.ExportServerScreenShot {"FileType":"ServerScreenShot"}
        2392 | ssh shell | POST /nodes/pve1/termproxy -
        2393 | ssh iperf-server a | ssh iperf a
        2395 | ssh smart-test sda
        3112 | pbs POST /nodes/localhost/status command=shutdown
        3113 | pbs POST /nodes/localhost/status command=reboot
        3132 | POST /nodes/pve1/qemu vmid=900&archive=pbs:backup/vm/104/2026&unique=1 | PUT /nodes/pve1/qemu/900/config protection=1 | POST /nodes/pve1/qemu/900/agent/ping - | PUT /nodes/pve1/qemu/900/config net0=virtio,link_down=1 | POST /nodes/pve1/qemu/900/status/start - | POST /nodes/pve1/qemu/900/status/stop - | DELETE /nodes/pve1/qemu/900?purge=1&destroy-unreferenced-disks=0 -
        3133 | pbs POST /config/prune id=a | pbs PUT /config/prune/a delete=ns&delete=comment | pbs DELETE /config/verify/a -
        3134 | pbs POST /admin/datastore/main/verify ignore-verified=0 | pbs POST /admin/verify/a/run -
        3135 | pbs POST /admin/datastore/main/prune backup-type=vm&backup-id=104&keep-last=3 | pbs POST /admin/prune/a/run -
        3136 | pbs POST /admin/datastore/main/gc -
        3137 | pbs DELETE /admin/datastore/main/snapshots?backup-type=vm&backup-id=104&backup-time=1 -
        3138 | pbs DELETE /admin/datastore/main/groups?backup-type=vm&backup-id=104 -
        3139 | pbs PUT /admin/datastore/main/protected protected=1
        3151 | pbs PUT /admin/datastore/main/notes notes=a
        3152 | pbs POST /admin/datastore/main/change-owner new-owner=a
        3154 | ssh pbs-service-restart
        3156 | pbs POST /config/remote name=a | pbs DELETE /config/remote/a -
        3157 | pbs POST /admin/datastore/main/namespace name=a
        3158 | pbs POST /nodes/localhost/disks/directory name=a | pbs POST /config/datastore name=a
        3159 | pbs POST /access/users userid=sync@pbs | pbs DELETE /access/users/sync@pbs/token/a - | pbs POST /access/users/sync@pbs/token/a - | pbs PUT /access/acl path=/ | pbs POST /config/sync id=a
        3189 | pbs POST /admin/sync/a/run -
        3197 | pbs POST /admin/prune/a/run - | pbs POST /admin/datastore/main/gc - | pbs POST /admin/datastore/main/verify backup-id=1 | pbs DELETE /admin/datastore/main/groups?backup-type=vm&backup-id=104 -
        3199 | pbs DELETE /nodes/localhost/tasks/UPID%3Apbs%3A1 -
        3213 | PUT /cluster/ceph/flags/noout value=1 | POST /nodes/pve1/ceph/restart service=osd.1 | ssh ceph-mds-fail a
        3251 | PUT /cluster/ceph/flags noout=1
        3252 3254 3275 | PUT /nodes/pve1/ceph/pool/rbd size=3 | ssh ceph-pool-quota rbd
        3253 | PUT /cluster/ceph/flags/norebalance value=1 | ssh crush-site x | ssh crush-rule x | PUT /nodes/pve1/ceph/pool/rbd crush_rule=a
        3255 | ssh ceph-deep-scrub 1.a
        3256 | ssh ceph-pg-repair 1.a
        3257 | POST /nodes/pve1/ceph/pool name=a
        3258 3259 | POST /nodes/pve1/ceph/mds/pve1 -
        3261 | PUT /cluster/ceph/flags/norebalance value=1 | PUT /cluster/ceph/flags/noout value=1 | POST /nodes/pve1/ceph/osd/3/out - | POST /nodes/pve1/ceph/stop service=osd.3 | ssh osd-destroy 3 | ssh osd-create sdb
        3271 | POST /nodes/pve1/termproxy cmd=ceph_install | POST /nodes/pve1/ceph/init - | ssh ceph-unblock | POST /nodes/pve1/ceph/mon/pve1 - | DELETE /nodes/pve1/disks/lvm/vg1?cleanup-disks=1 - | ssh osd-create sdb
        3273 | ssh ceph-pool-delete 1 | DELETE /nodes/pve1/ceph/pool/rbd - | ssh ceph-pool-delete 0
        3274 | ssh ceph-pool-delete 1 | POST /nodes/pve1/ceph/stop service=mds.a | POST /nodes/pve1/ceph/start service=mds.a | DELETE /nodes/pve1/ceph/fs/a?remove-pools=1 -
        3276 | ssh crush-rule-new a
        3277 | ssh crush-rule-new a | PUT /nodes/pve1/ceph/pool/rbd crush_rule=a | ssh crush-rule-rm b | ssh crush-rule-rename a
        3278 | ssh crush-rule-rm a
        3281 | ssh ceph-upgrade | POST /nodes/pve1/ceph/restart service=mon.a
        3291 | ssh ceph-crash-archive a
        3292 | ssh ceph-events-clear a
        3293 | ssh ceph-trash-purge a | ssh ceph-balancer-upmap
        3334 | ssh zpool-scrub a
        3335 3337 | DELETE /nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-lxc-105-2026_11_01-02_00_00.tar.zst -
        3336 | ssh zpool-clear a
        3339 | PUT /nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-lxc-105-2026_11_01-02_00_00.tar.zst protected=1
        3351 | ssh dir-create a
        3362 | ssh lvthin-meta a
        3371 | ssh dir-create a | POST /storage storage=nas&type=nfs | PUT /storage/nas nodes=pve1,pve2
        3373 | DELETE /storage/nas -
        3375 | PUT /storage/nas content=iso
        3377 3378 | PUT /storage/nas content=iso,backup&nodes=pve1&disable=1&prune-backups=keep-last=3 | PUT /storage/nas delete=nodes,disable
        3422 | ssh iso-move a | POST /nodes/pve1/storage/nas/download-url content=iso&filename=a.iso&url=a&checksum=a&checksum-algorithm=sha256 | PUT $/config ide2=nas:iso/a.iso,media=cdrom | DELETE /nodes/pve1/storage/local/content/local%3Aiso%2Fa.iso -
        3465 | POST /nodes/pve1/storage/local/upload content=iso | POST /nodes/pve1/storage/local/download-url content=iso&filename=a.iso&url=https://192.0.2.1/a.iso
        3466 | DELETE /nodes/pve1/storage/local/content/local%3Aiso%2Fa.iso -
        3467 3472 | POST /nodes/pve1/storage/local/download-url url=a
        3475 | ssh iso-rename a
        4151 | POST /cluster/sdn/zones zone=a | POST /cluster/sdn/vnets/a/subnets subnet=x&dhcp-range=start-address=a&dhcp-range=start-address=b | PUT /cluster/sdn -
        4251 | PUT /cluster/firewall/rules/0 moveto=2 | ssh fw-guard 60 | PUT /cluster/firewall/options enable=1 | ssh fw-keep
        4252 4253 | DELETE $/firewall/rules/1 - | DELETE $/firewall/rules/0 - | POST $/firewall/rules action=ACCEPT | PUT $/firewall/options enable=1 | PUT $/config net0=virtio,firewall=1
        5151 | POST $/status/shutdown -
        5156 5341 | POST $/snapshot snapname=a | DELETE $/snapshot/a -
        5342 | POST $/snapshot/a/rollback -
        5343 | DELETE $/snapshot/a -
        5351 | PUT $/config description=a
        """;

    /// <summary>Actions in several steps, in the order of the core; <c>$900</c>: the guest they create.</summary>
    private const string Longs = """
        g20 | POST $/status/shutdown - | POST $/status/stop - | POST /nodes/pve1/vzdump vmid=104&storage=pbs&mode=stop&remove=0 | PUT $/config onboot=0 | POST /nodes/pve1/qemu vmid=204&archive=pbs:backup/vm/104/2026&storage=ceph&onboot=0 | PUT /nodes/pve1/qemu/204/config net0=virtio,bridge=vmbr2&ipconfig0=ip=192.0.2.5/24 | POST /nodes/pve1/qemu/204/status/reboot - | POST $/remote_migrate target-vmid=204&online=1 | ssh unlock 104 | PUT $/config onboot=1 | POST $/status/start -
        g21 g26 | DELETE $/snapshot/a - | DELETE $/snapshot/b - | POST $/migrate target=pve2&online=1&with-local-disks=1 | POST /cluster/ha/resources/vm%3A104/migrate node=pve2 | ssh ha-disable | DELETE /cluster/ha/resources/vm%3A104 - | POST /cluster/ha/resources sid=vm:104
        g32 | POST /nodes/pve1/qemu vmid=900&archive=pbs:backup/vm/104/2026 | POST /nodes/pve1/qemu/900/status/start - | ssh unlock 900
        g32 | vm vm.ecrire-fichier 104 0 | vm vm.ecrire-fichier 104 0
        g32 | POST $/status/stop - | POST /storage storage=wilco-tmp-104&type=pbs | POST /nodes/pve1/qemu vmid=104&archive=wilco-tmp-104:backup/vm/104/2026&force=1 | DELETE /storage/wilco-tmp-104 - | DELETE /storage/wilco-tmp-105 - | POST $/status/start -
        g46 | POST $/status/shutdown - | POST /nodes/pve1/vzdump vmid=104&storage=pbs&mode=stop | POST /nodes/pve1/lxc vmid=900&ostemplate=x&restore=1&unprivileged=1 | PUT /nodes/pve1/lxc/900/config hostname=a&onboot=0
        g71 | POST /nodes/pve1/lxc vmid=900&ostemplate=nas:vztmpl/a&rootfs=ceph:8 | POST /nodes/pve1/lxc/900/status/start - | POST /nodes/pve1/aplinfo storage=nas
        g71 | POST /nodes/pve1/qemu vmid=900&scsi0=ceph:32 | PUT /nodes/pve1/qemu/900/config ciuser=a&delete=cicustom | POST /nodes/pve1/qemu/900/config scsi1=ceph:32 | PUT /nodes/pve1/qemu/900/resize disk=scsi0&size=40G | PUT /nodes/pve1/qemu/900/cloudinit - | ssh snippet-agent
        g72 | POST $/clone newid=900&full=1 | PUT $900/config ipconfig0=ip=dhcp | POST $900/status/start -
        1471 | POST $/clone newid=901 | PUT /nodes/pve1/qemu/901/config description=a | POST /nodes/pve1/qemu/901/template -
        1471 1479 | POST /nodes/pve1/storage/local/download-url url=a | POST /nodes/pve1/storage/local/upload content=iso | POST /nodes/pve1/qemu vmid=900 | PUT /nodes/pve1/qemu/900/sendkey key=ret | PUT /nodes/pve1/qemu/900/config delete=ide0,ide1&ide2=ceph:cloudinit | POST /nodes/pve1/qemu/900/template - | DELETE /nodes/pve1/storage/local/content/local%3Aiso%2Fanswer.iso - | PUT /storage/local content=iso,import
        2197 | ssh ha-enable | POST $/migrate target=pve2 | POST /nodes/pve1/qemu/105/migrate target=pve3 | PUT /cluster/ceph/flags noout=1 | POST /nodes/pve1/status command=shutdown | board bmc.ipmi.demarrer
        2185 | POST $/snapshot snapname=a | DELETE $/snapshot/a - | POST $/snapshot/a/rollback - | PUT $/config ide2=none,media=cdrom | POST $/status/shutdown - | PUT $/config protection=1
        2185 | ssh governor powersave | ssh ceph-crash-archive a | ssh ceph-events-clear a | PUT /cluster/backup/job-1 enabled=0 | PUT /cluster/backup/job-1 schedule=02:00&storage=pbs&enabled=1&mode=snapshot&vmid=104,105&prune-backups=keep-last=3&notification-mode=auto&delete=compress,pool,exclude,all,node,notes-template,comment,fleecing,bwlimit,repeat-missed | PUT /cluster/backup/job-2 schedule=02:00&storage=pbs&enabled=1&exclude=104&all=1&delete=vmid,pool,prune-backups | POST /cluster/ha/resources sid=vm:104&state=stopped | DELETE /cluster/ha/resources/vm%3A104 - | pbs POST /admin/datastore/main/verify - | pbs POST /admin/prune/a/run - | pbs POST /admin/datastore/main/gc - | pbs POST /nodes/localhost/status command=reboot
        2347 2359 2387 2397 | DELETE $/snapshot/a - | PUT $/config ide2=none,media=cdrom | ssh ha-enable | POST $/migrate target=pve2 | POST /nodes/pve1/qemu/105/status/shutdown - | PUT /cluster/ceph/flags/noout value=1 | PUT /cluster/backup/job-1 enabled=0 | PUT /cluster/backup/job-1 enabled=1 | ssh ceph-mds-fail a | POST /nodes/pve1/apt/update - | ssh upgrade | ssh upgrade-only openssl | ssh kernel-purge | ssh nic-pin a | POST /nodes/pve1/status command=reboot | ssh ha-disable | POST $/migrate target=pve1
        2347 | ssh pve-upgrade | ssh repo-back
        5371 | POST /pools poolid=labo | POST $/clone newid=900 | PUT /nodes/pve1/qemu/900/config cores=2&tags=labo | POST /nodes/pve1/qemu/900/snapshot snapname=start | POST /nodes/pve1/qemu/900/agent/ping -
        """;

    /// <summary>Calls on a guest that exists: only the one that is signed.</summary>
    private const string Nommes = """
        1153 | PUT $/config ostype=l26 | POST $/status/reboot -
        g46 | POST /nodes/pve1/lxc/104/status/start -
        1471 | PUT $/config ide2=ceph:cloudinit&serial0=socket&vga=serial0 | PUT $/config ciuser=a&sshkeys=b | POST $/status/start - | POST $/status/shutdown - | POST $/template - | PUT $/config tags=a&description=b
        """;

    /// <summary>The danger of a call may be in its fields: each row is close to an accepted call of the same action.</summary>
    private const string Champs = """
        1118 | PUT $/config onboot=1&hookscript=local:snippets/a
        1118 | PUT $/config?hookscript=local:snippets/a onboot=1
        1118 | PUT $/config?%68ookscript=a onboot=1
        1118 | PUT $/config delete=startup,scsi0
        1118 | PUT $/config delete=startup␣scsi0
        1118 | PUT $/config delete=startup;scsi0
        1118 | PUT $/config delete=startup␀scsi0
        1118 | PUT $/config?onboot=1 -
        1118 | PUT $/config?onboot=1;delete=scsi0 -
        1118 | PUT $/config onboot=1&onboot=1
        1118 | PUT $/config delete=startup&delete=startup
        1120 | POST $/remote_migrate?online=1;delete=1 -
        1125 | DELETE /cluster/ha/resources/vm%3A104?purge=0;a=1 -
        1125 | DELETE /cluster/ha/resources/vm%3A104?purge=0&purge=1 -
        1125 | DELETE /cluster/ha/resources/vm%3A104?purge=0 purge=1
        1132 | POST /nodes/pve1/qemu?vmid=105 vmid=104&force=1
        1132 | POST /nodes/pve1/qemu vmid=104&vmid=105&force=1
        1164 | PUT $/config ide2=none,media=cdrom&ide2=ceph:vm-900-disk-0
        1171 | POST /nodes/pve1/qemu?name=a;force=1;archive=a;vmid=104 -
        2312 | POST /nodes/pve1/status?a=1;command=reboot command=shutdown
        1131 | POST /nodes/pve1/vzdump vmid=104,105
        1131 | POST /nodes/pve1/vzdump storage=nas
        1131 | POST /nodes/pve1/vzdump vmid=104&remove=1&prune-backups=keep-last=1
        1120 | POST /nodes/pve1/vzdump vmid=104&remove=1
        1132 | POST /storage storage=wilco-tmp-1&type=nfs
        2133 | PUT /cluster/backup/a dumpdir=/etc
        2178 | DELETE /cluster/notifications/matchers/default-matcher -
        3274 | DELETE /nodes/pve1/ceph/pool/rbd -
        1118 | POST $/config onboot=1
        1118 | pbs PUT $/config onboot=1
        1160 | PUT $/config tags=a&net0=virtio
        1164 | PUT $/config ide2=ceph:vm-900-disk-0
        1168 | PUT $/config netx=a
        1171 | PUT $/config args=-a
        1171 | POST /nodes/pve1/qemu vmid=900&hookscript=local:snippets/a
        1171 | PUT $/config hostpci0=mapping=gpu
        1171 | POST /nodes/pve1/qemu vmid=104&archive=a&force=1
        1120 | POST $/remote_migrate target-vmid=204&delete=1
        2397 | PUT /cluster/backup/job-1 enabled=0&prune-backups=keep-last=1
        2397 | PUT /cluster/backup/job-1 enabled=2
        1253 | POST $/status/reboot -
        1164 | PUT $/config ide2=nas:iso/a.iso,media=cdrom,file=ceph:vm-900-disk-0
        1164 | PUT $/config ide2=ceph:vm-900-disk-0,media=cdrom
        1164 | PUT $/config ide2=ceph:iso/a,file=b,media=cdrom
        3274 | POST /nodes/pve1/ceph/stop service=mon.a
        3274 | POST /nodes/pve1/ceph/stop service=mds.a,mon.a
        3274 | POST /nodes/pve1/ceph/stop -
        3465 | POST /nodes/pve1/storage/local/download-url content=vztmpl&filename=a&url=a
        3465 | POST /nodes/pve1/storage/local/download-url content=iso&filename=a.iso&url=a&verify-certificates=0
        1471 | PUT $/config ide2=ceph:vm-900-disk-0
        1471 | PUT $/config ide2=ceph:vm-900-disk-0,serial=a:cloudinit
        1198 | PUT $/config ide0=ceph:0,import-from=ceph:vm-900-disk-0,serial=a:cloudinit
        1156 | PUT $/config scsi1=ceph:0,import-from=ceph:vm-900-disk-0,serial=a:cloudinit
        1471 | PUT $/config serial0=/dev/ttyS0
        1471 | PUT $/config tags=a&net0=virtio
        1471 | PUT $/config cipassword=a
        1471 | PUT $/config delete=ide0
        1471 | POST $/status/stop -
        1471 | POST $/status/reboot -
        1471 | POST /nodes/pve1/lxc/104/template -
        1131 | POST /nodes/pve1/vzdump vmid=104&script=a
        1137 | DELETE /nodes/pve1/storage/ceph/content/ceph%3Avm-104-disk-0 -
        3335 | DELETE /nodes/pve1/storage/ceph/content/ceph%3Avm-104-disk-0 -
        3466 | DELETE /nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-104-a.vma -
        2131 | POST /nodes/pve1/vzdump all=1&dumpdir=/etc
        2227 | PUT /cluster/options console=a
        2278 | PUT /access/users/bob@pve enable=1&groups=admins
        2312 | POST /nodes/pve1/status command=reboot
        2392 | POST /nodes/pve1/termproxy cmd=upgrade
        1186 | PUT $/config memory=512
        1132 | POST /storage storage=other&type=dir&path=/
        1132 | DELETE /storage/local -
        2185 | PUT /cluster/backup/job-1 enabled=0&prune-backups=keep-last=1
        2185 | PUT /cluster/backup/job-1 schedule=02:00&storage=pbs&script=a
        2185 | PUT /cluster/backup/job-1 schedule=02:00&storage=pbs&pool=a
        2185 | PUT /cluster/backup/job-1 schedule=02:00&storage=pbs&delete=storage
        2185 | PUT /cluster/backup/job-1 schedule=02:00&storage=pbs&mailto=a@example.org
        2185 | PUT /cluster/ha/resources/vm%3A104 state=stopped
        1121 | PUT /cluster/ha/resources/vm%3A104 state=stopped
        1197 | PUT /cluster/ha/resources/vm%3A104 state=stopped
        1197 | PUT /cluster/ha/resources/vm%3A104 state=disabled&group=a
        1197 | PUT /cluster/ha/resources/vm%3A104 comment=a
        1197 | POST /cluster/ha/resources sid=vm:104&state=stopped
        1197 | POST /cluster/ha/resources sid=vm:104
        1197 | POST /cluster/ha/resources sid=vm:104&state=started&group=a
        1197 | ssh ha-enable
        1197 | POST $/snapshot/a/rollback -
        2328 | ssh ha-disable pve2
        3422 | POST /nodes/pve1/storage/nas/download-url content=iso&filename=a.iso&url=a
        3422 | POST /nodes/pve1/storage/nas/download-url content=iso&filename=a.iso&url=a&checksum=&checksum-algorithm=sha256
        3422 | POST /nodes/pve1/storage/nas/download-url content=iso&filename=a.iso&url=a&checksum=a&checksum-algorithm=md5
        3422 | POST /nodes/pve1/storage/nas/download-url content=vztmpl&filename=a&url=a&checksum=a&checksum-algorithm=sha256
        3422 | POST /nodes/pve1/storage/nas/download-url content=iso&filename=a.iso&url=a&checksum=a&checksum-algorithm=sha256&verify-certificates=0
        3422 | DELETE /nodes/pve1/storage/local/content/local%3Avztmpl%2Fa.tar.zst -
        1111 | vm vm.arreter 104 0
        2311 | board bmc.ipmi.couper
        2391 | board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset {"ResetType":"On"}
        2311 | board bmc.redfish.action /redfish/v1/UpdateService/Actions/UpdateService.SimpleUpdate {"ResetType":"On","ImageURI":"x"}
        2311 | board bmc.redfish.action /redfish/v1/Managers/1/Actions/Manager.Reset {"ResetType":"On"}
        2311 | board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset {"ResetType":"On","ResetType":"ForceOff"}
        2311 | board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset {}
        2311 | board bmc.redfish.action /prefix/redfish/v1/Systems/1/Actions/ComputerSystem.Reset {"ResetType":"On"}
        2311 | board bmc.redfish.action /redfish/v1/Chassis/1/Actions/ComputerSystem.Reset {"ResetType":"On"}
        2311 | board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset?a=b {"ResetType":"On"}
        2311 | board bmc.redfish.action /redfish/v1/Systems/1%2F..%2F2/Actions/ComputerSystem.Reset {"ResetType":"On"}
        2352 | board bmc.redfish.action /redfish/v1/UpdateService/Actions/Oem/Other?UpdateService.SimpleUpdate {"ImageURI":"x"}
        """;

    /// <summary>What nobody signed with an action obtained for something else.</summary>
    private const string Attaques = """
        POST $/status/stop - | PUT $/config delete=scsi0 | POST $/snapshot/a/rollback - | POST $/agent/set-user-password username=root&password=a
        POST $/agent/exec command=a | POST $/agent/file-write file=a | PUT $/config hookscript=local:snippets/a | PUT $/config args=-a
        DELETE $ - | DELETE $/snapshot/a - | POST $/firewall/rules action=ACCEPT | POST /nodes/pve1/stopall - | POST /nodes/pve1/status command=shutdown
        POST /nodes/pve1/execute commands=[] | DELETE /nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-104-a.vma -
        DELETE /storage/local - | PUT /access/password userid=root@pam&password=a | PUT /access/acl path=/&roles=Administrator&users=a@pve
        POST /access/users userid=a@pve | POST /cluster/backup script=a | PUT /cluster/options ha=a | DELETE /cluster/config/nodes/pve2 -
        ssh shell | ssh osd-destroy 3 | ssh ceph-pool-delete rbd | ssh host-restore a | ssh accounts a | ssh tfa-root-remove | ssh delnode pve2
        ssh self-update | ssh net-apply 60 | ssh upgrade | board bmc.ipmi.couper | board bmc.ipmi.arreter | vm vm.arreter 104 0
        vm vm.ecrire-fichier 104 0 | board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset {"ResetType":"ForceOff"}
        pbs DELETE /admin/datastore/main/groups?backup-type=vm&backup-id=104 -
        """;

    /// <summary>A line added to the table by mistake must not open one of these: each call, and all the actions that may send it.</summary>
    private const string Dangereux = """
        ssh shell | 2392
        ssh self-update | 2383 2388 3183 3188
        ssh nag-remove | 2347 2359 2385 2387 2397 3185
        ssh host-restore | 2332
        ssh delnode | 2373
        ssh conf-drop | 2373
        ssh osd-destroy | 3261
        ssh osd-purge | 2373
        ssh ceph-pool-delete | 3273 3274
        ssh accounts | 2352
        ssh tfa-root-remove | 2252
        ssh guest-run | 1186 1192 1286 1292 1654 1655 1657 1788
        DELETE nodes/pve1/qemu/104 | 1173 1273 1473 1479 5373
        own DELETE nodes/pve1/qemu/104 | 1173 1273 1473 1479 3132 5373
        DELETE nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-104-a | 1137 1173 1237 1273 3335 3337
        DELETE nodes/pve1/storage/ceph/content/ceph%3Avm-104-disk-0 |
        DELETE storage/nas | 2373 3371 3373
        DELETE cluster/config/nodes/pve1 |
        DELETE nodes/pve1/disks/lvm/a | 3261 3271
        DELETE nodes/pve1/ceph/pool/a | 3273
        DELETE nodes/pve1/network/vmbr0 | 2357 2362
        DELETE cluster/firewall/rules/0 | 4251 4252 4253
        pbs DELETE admin/datastore/a/groups | 3138 3197
        pbs PUT access/acl | 3159
        PUT access/acl |
        PUT access/password |
        POST nodes/pve1/qemu/104/agent/exec |
        POST nodes/pve1/qemu/104/agent/set-user-password | 1175 1275
        POST nodes/pve1/qemu/104/remote_migrate | 1120 1220
        POST nodes/pve1/qemu/104/snapshot/a/rollback | 1142 1242 2185 5342
        POST nodes/pve1/vzdump vmid=104 | 1120 1131 1146 1197 1220 1231 1246 1297 2131 2185
        POST nodes/pve1/vzdump all=1 | 2131
        PUT cluster/ha/resources/vm%3A104 state=stopped | 1123 1124 1223 1224 2226
        PUT cluster/backup/a enabled=0 | 2133 2185 2347 2359 2387 2397
        PUT cluster/backup/a prune-backups=keep-last=1 | 2133
        POST nodes/pve1/qemu vmid=104 force=1 | 1132 1232
        PUT nodes/pve1/qemu/104/config delete=scsi0 | 1180 1194 1280 1294
        PUT nodes/pve1/qemu/104/config cipassword=a | 1154 1254 5351
        PUT nodes/pve1/qemu/104/config sshkeys=a | 1154 1254 1471 5351
        POST nodes/pve1/qemu/104/template | 1174 1274 1471
        POST nodes/pve1/lxc/104/template | 1174 1274
        PUT nodes/pve1/qemu/104/config args=a |
        PUT nodes/pve1/qemu/104/config hookscript=a |
        POST nodes/pve1/status command=shutdown | 2197 2312 2347 2359 2373 2387 2397
        """;

    [Test]
    public void Couvre_WhenTheCallIsOneOfTheSignedAction_ShouldAccept()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        Assert.Multiple(() =>
        {
            foreach (var (code, appel) in Lignes(Acceptes + "\n" + Longs))
            {
                codes.Add(code);
                // A console is signed with its guest and what opens.
                string[] cibles = code is "1191" or "1291" ? [code == "1191" ? "qemu/104" : "lxc/104", "open/screen", "open/terminal"] : [];
                Assert.That(Couvre([code], cibles, code, appel), Is.True, $"{code} {appel}");
            }
        });
        Assert.That(codes, Has.Count.GreaterThan(290));
    }

    [Test]
    public void Couvre_WhenAFieldIsOutsideTheSignedAction_ShouldRefuse() =>
        Assert.Multiple(() =>
        {
            foreach (var (code, appel) in Lignes(Champs))
                Assert.That(Couvre([code], code == "1471" ? ["qemu/104", "lxc/104"] : [], code, appel, OrigineInvite.Autre), Is.False, $"{code} {appel}");
        });

    [Test]
    public void Couvre_WhenTheGuestMustBeNamed_ShouldRefuseAnyOther() =>
        Assert.Multiple(() =>
        {
            foreach (var (code, appel) in Lignes(Nommes))
            {
                var genre = appel.Contains("/lxc/", StringComparison.Ordinal) ? "lxc/" : "qemu/";
                Assert.That(Couvre([code], [genre + "104"], code, appel, OrigineInvite.Autre), Is.True, $"{code} {appel}");
                Assert.That(Couvre([code], [genre + "105"], code, appel, OrigineInvite.Autre), Is.False, $"{code} {appel}, une autre signée");
                if (!appel.Contains("ostype", StringComparison.Ordinal))
                    Assert.That(Couvre([code], [], code, appel, OrigineInvite.Autre), Is.False, $"{code} {appel}, aucune signée");
            }
        });

    // The console of a VM, the family of an API token, a power action, a backup of hosts, and codes the table does not know.
    [TestCase("1191", "1191")]
    [TestCase("11", "1191")]
    [TestCase("11", "1118")]
    [TestCase("2331", "2331")]
    [TestCase("1111", "1111")]
    [TestCase("1130", "1130")]
    [TestCase("2351", "2351")]
    [TestCase("9191", "9191")]
    public void Couvre_WhenTheSignatureWasGivenForSomethingElse_ShouldRefuse(string signe, string code) =>
        Assert.Multiple(() =>
        {
            foreach (var appel in Attaques.Split(['|', '\n'], StringSplitOptions.TrimEntries))
                Assert.That(Couvre([signe], [], code, appel.Replace("$", "/nodes/pve1/qemu/104", StringComparison.Ordinal)), Is.False, appel);
        });

    [Test]
    public void Couvre_WhenTheCallIsDangerous_ShouldOnlyPassUnderItsActions()
    {
        var codes = Lignes(Acceptes + "\n" + Longs).Select(l => l.Code).Concat(["1173", "1273", "1473", "2373", "5373"]).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        Assert.Multiple(() =>
        {
            foreach (var ligne in Dangereux.ReplaceLineEndings("\n").Split('\n'))
            {
                var (appel, attendus) = (ligne.Split(" | ")[0].TrimEnd(' ', '|'), ligne.Split(" | ") is [_, var liste] ? liste : "");
                var origine = appel.StartsWith("own ", StringComparison.Ordinal) ? OrigineInvite.Creee : OrigineInvite.Autre;
                var mots = appel.Replace("own ", "", StringComparison.Ordinal);
                if (!mots.StartsWith("ssh", StringComparison.Ordinal))
                    mots += mots.Split(' ').Length == (mots.StartsWith("pbs", StringComparison.Ordinal) ? 3 : 2) ? " -" : "";
                Assert.That(string.Join(' ', codes.Where(c => Juge(c, mots, origine))), Is.EqualTo(attendus), appel);
            }
        });
    }

    /// <summary>The scope of a node covers the commands run on it, and those that remove it from another node.</summary>
    [TestCase("2392", "nodes/pve1", "ssh shell", true)]
    [TestCase("2392", "nodes/pve1", "ssh@pve2 shell", false)]
    [TestCase("2392", "nodes/pve1", "ssh@pve2 shell pve1", false)]
    [TestCase("2392", "qemu/104", "ssh shell", false)]
    [TestCase("2392", "storage/pve1", "ssh shell", false)]
    [TestCase("2392", Empreinte, "ssh shell", false)]
    [TestCase("2392", "nodes/pve1", "ssh@ shell", true)]
    [TestCase("2392", "qemu/104", "ssh@ shell", false)]
    [TestCase("2392", "nodes/pve1", "ssh@ shell a", false)]
    [TestCase("2392", "nodes/pve1", "ssh osd-destroy 3", false)]
    [TestCase("2373", "nodes/pve1", "ssh@pve2 delnode pve1", true)]
    [TestCase("2373", "nodes/pve1", "ssh@pve2 node-forget pve1", true)]
    [TestCase("2373", "nodes/pve1", "ssh@pve2 conf-move pve1:104:pve3", true)]
    [TestCase("2373", "nodes/pve1", "ssh@pve2 conf-drop pve1:104", true)]
    [TestCase("2373", "nodes/pve1", "ssh@pve2 delnode pve3", false)]
    [TestCase("2373", "nodes/pve1", "ssh delnode pve3", false)]
    [TestCase("2373", "nodes/pve1", "ssh conf-move pve3:104:pve1", false)]
    [TestCase("2373", "nodes/pve1", "ssh@pve2 osd-purge 3", false)]
    [TestCase("2373", "nodes/pve1", "ssh osd-purge 3", false)]
    [TestCase("2373", "nodes/pve1 osd/3", "ssh@pve2 osd-purge 3", true)]
    [TestCase("2373", "nodes/pve1 osd/3", "ssh@pve2 osd-purge 4", false)]
    [TestCase("2373", "nodes/pve1 osd/3", "ssh@pve2 osd-purge", false)]
    [TestCase("2373", "nodes/pve1 osd/3", "ssh@ osd-purge", true)]
    [TestCase("2373", "nodes/pve1 osd/3", "ssh@ osd-purge 4", false)]
    [TestCase("2373", "osd/3", "ssh@ osd-purge", false)]
    [TestCase("2373", "nodes/pve1 qemu/104", "ssh@ conf-move", true)]
    [TestCase("2373", "nodes/pve1 lxc/104", "ssh@ conf-drop", true)]
    [TestCase("2373", "nodes/pve1 qemu/104", "ssh@pve2 conf-move pve1:104:pve3", true)]
    [TestCase("2373", "nodes/pve1 qemu/104", "ssh@pve2 conf-move pve1:105:pve3", false)]
    [TestCase("2373", "nodes/pve1 lxc/104", "ssh@pve2 conf-drop pve1:104", true)]
    [TestCase("2373", "nodes/pve1 lxc/104", "ssh@pve2 conf-drop pve1:105", false)]
    [TestCase("2373", "nodes/pve1 lxc/104", "ssh@pve2 conf-drop pve1", false)]
    [TestCase("2373", "qemu/104", "ssh@pve2 conf-drop pve1:104", false)]
    [TestCase("2328", "nodes/pve1", "ssh ha-disable", true)]
    [TestCase("2328", "nodes/pve1", "ssh ha-disable pve2", false)]
    [TestCase("2328", "nodes/pve1", "ssh@pve2 ha-disable", false)]
    [TestCase("2373", "nodes/pve1", "ssh@pve2 shell pve1", false)]
    [TestCase("2357", "nodes/pve1", "ssh net-keep", true)]
    [TestCase("2357", "nodes/pve1", "ssh@pve2 net-guard 60", false)]
    [TestCase("2357", "nodes/pve1", "ssh@pve2 net-keep", false)]
    [TestCase("2357", "nodes/pve1", "ssh@pve2 net-revert", false)]
    public void Couvre_WhenANodeIsSigned_ShouldCoverItsOwnCommandsOnly(string code, string cibles, string appel, bool attendu) =>
        Assert.That(Couvre([code], cibles.Split(' '), code, appel), Is.EqualTo(attendu));

    /// <summary>Deleting or unlocking a guest always reaches the one that is signed.</summary>
    [TestCase("1173", "qemu/104 storage/nas", "POST /nodes/pve1/qemu/104/status/stop -", true)]
    [TestCase("1173", "qemu/104 storage/nas", "ssh unlock 104", false)]
    [TestCase("1173", "qemu/104 storage/nas", "DELETE /nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-104-2026_11_01-02_00_00.vma.zst -", true)]
    [TestCase("1173", "qemu/104 storage/nas", "DELETE /nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-105-2026_11_01-02_00_00.vma.zst -", false)]
    [TestCase("1173", "qemu/104 storage/nas", "DELETE /nodes/pve1/storage/nas/content/nas%3Aiso%2Fa.iso -", false)]
    [TestCase("1173", "qemu/104 storage/nas", "PUT /nodes/pve1/qemu/104/config delete=scsi0", false)]
    [TestCase("1173", "qemu/104 storage/nas", "PUT /nodes/pve1/qemu/104/config onboot=0", true)]
    [TestCase("1173", "qemu/104 storage/nas", "PUT /nodes/pve1/qemu/104/config onboot=1", false)]
    [TestCase("1173", "qemu/104 storage/nas", "DELETE /nodes/pve1/qemu/104?purge=1 -", true)]
    [TestCase("1273", "lxc/104", "DELETE /nodes/pve1/lxc/104 -", true)]
    [TestCase("1473", "qemu/104", "DELETE /nodes/pve1/qemu/104?purge=1 -", true)]
    [TestCase("5373", "qemu/104", "DELETE /nodes/pve1/qemu/104?purge=1 -", true)]
    [TestCase("1479", "qemu/104", "DELETE /nodes/pve1/qemu/104?purge=1 -", true)]
    [TestCase("1479", "lxc/104", "DELETE /nodes/pve1/lxc/104 -", false)]
    [TestCase("1479", "qemu/105", "DELETE /nodes/pve1/qemu/104?purge=1 -", false)]
    [TestCase("1479", "", "DELETE /nodes/pve1/qemu/104?purge=1 -", false)]
    [TestCase("1471", "qemu/104", "DELETE /nodes/pve1/qemu/104?purge=1 -", false)]
    [TestCase("1473", "", "DELETE /nodes/pve1/qemu/104?purge=1 -", false)]
    [TestCase("5373", "", "DELETE /nodes/pve1/qemu/104?purge=1 -", false)]
    [TestCase("1120", "qemu/104", "DELETE /nodes/pve1/qemu/104?purge=1 -", false)]
    [TestCase("2373", "nodes/pve1", "POST /nodes/pve1/status command=shutdown", true)]
    [TestCase("2373", "nodes/pve1", "DELETE /nodes/pve1/ceph/mon/pve1 -", true)]
    [TestCase("2373", "nodes/pve1", "POST /nodes/pve1/execute commands=x", false)]
    [TestCase("2373", "storage/nas", "DELETE /storage/nas -", true)]
    [TestCase("2373", "nodes/pve1", "POST /nodes/pve2/ceph/osd/3/out -", false)]
    [TestCase("2373", "osd/3", "POST /nodes/pve2/ceph/osd/3/out -", true)]
    [TestCase("2373", "osd/3", "POST /nodes/pve2/ceph/osd/4/out -", false)]
    [TestCase("2373", "replication/104-0", "DELETE /cluster/replication/104-0?force=1 -", true)]
    [TestCase("2373", "replication/104-0", "DELETE /cluster/replication/105-0?force=1 -", false)]
    [TestCase("2373", "resources/vm:104", "DELETE /cluster/ha/resources/vm%3A104 -", true)]
    [TestCase("2373", "resources/vm:104", "DELETE /cluster/ha/resources/vm%3A105 -", false)]
    [TestCase("2373", "resources/vm:104", "PUT /cluster/ha/resources/vm%3A104 delete=group", true)]
    [TestCase("2373", "rules/a", "DELETE /cluster/ha/rules/a -", true)]
    [TestCase("2373", "rules/a", "DELETE /cluster/ha/groups/a -", false)]
    [TestCase("2373", "groups/a", "PUT /cluster/ha/groups/a nodes=pve2", true)]
    [TestCase("4251", "groups/a", "DELETE /cluster/firewall/groups/a -", false)]
    [TestCase("1187", "replication/104-0", "PUT /cluster/replication/104-0 delete=disable", true)]
    [TestCase("1167", "replication/104-0", "POST /nodes/pve1/replication/104-0/schedule_now -", false)]
    [TestCase("1146", "lxc/104 nodes/pve1", "POST /nodes/pve1/lxc vmid=900&ostemplate=x&restore=1", true)]
    [TestCase("1146", "lxc/104 nodes/pve1", "POST /nodes/pve2/lxc vmid=900&ostemplate=x&restore=1", false)]
    [TestCase("1146", "lxc/104 nodes/pve1", "POST /nodes/pve1/vzdump vmid=104&storage=pbs", true)]
    [TestCase("1146", "lxc/104 nodes/pve1", "PUT /nodes/pve1/lxc/104/config hostname=a&onboot=0", true)]
    [TestCase("1146", "lxc/104 nodes/pve1", "PUT /nodes/pve1/lxc/105/config hostname=a&onboot=0", false)]
    [TestCase("1171", "nodes/pve1", "POST /nodes/pve1/qemu vmid=900", false)]
    [TestCase("1157", "nodes/pve1 qemu/104", "ssh unlock 104", true)]
    [TestCase("1157", "nodes/pve1 qemu/104", "PUT /nodes/pve1/qemu/104/config onboot=0", true)]
    [TestCase("1157", "nodes/pve1 qemu/104", "ssh unlock 105", false)]
    [TestCase("1157", "nodes/pve1 qemu/104", "PUT /nodes/pve1/qemu/105/config onboot=0", false)]
    [TestCase("1157", "nodes/pve1 qemu/104", "PUT /nodes/pve1/qemu/104/config onboot=1", false)]
    [TestCase("1157", "nodes/pve2 qemu/104", "ssh unlock 104", false)]
    [TestCase("1157", "nodes/pve1", "ssh unlock 104", true)]
    [TestCase("1157", "nodes/pve1", "PUT /nodes/pve1/qemu/104/config onboot=0", false)]
    public void Couvre_WhenTargetsAreSigned_ShouldNotReachAnother(string code, string cibles, string appel, bool attendu) =>
        Assert.That(Couvre([code], cibles.Split(' ', StringSplitOptions.RemoveEmptyEntries), code, appel), Is.EqualTo(attendu));

    /// <summary>The window that updates the scripts also removes the subscription banner, in the same job: the signature names the two.</summary>
    [TestCase("2383 2385", "2383", true)]
    [TestCase("3183 3185", "3183", true)]
    [TestCase("2383", "2383", false)]
    [TestCase("3183 2385", "3183", false)]
    [TestCase("2388 2385", "2388", false)]
    public void Couvre_WhenACommandNeedsASecondAction_ShouldAskForItsSignature(string signes, string code, bool attendu) =>
        Assert.That(Couvre(signes.Split(' '), [], code, "ssh nag-remove"), Is.EqualTo(attendu));

    /// <summary>Nothing leaves: Docker actions, a session or a wizard only ask if the datacenter is armed for the signed action.</summary>
    [TestCase("1311", "1311", true)]
    [TestCase("2351", "2351", true)]
    [TestCase("2351", "2392", false)]
    public void Couvre_WhenTheCoreOnlyAsks_ShouldAnswerForTheSignedAction(string signe, string code, bool attendu) =>
        Assert.That(Couvre([signe], [], code, "board veto.armement"), Is.EqualTo(attendu));

    /// <summary>An API key signs families: what the core asks for outside the Proxmox API must be in the table, or a key could never do it.</summary>
    [TestCase("1283 1392 1397 1471 1542 1551 1571 1572 1637")]
    [TestCase("2197 2255 2256 2258 2259 2321 2351 2352 2354 2357 2359 2363 2371 2381 2383 2386")]
    [TestCase("3132 3155 3181 3273 3274 3276 3277 3278 3293 3335 3371 3373 3375 3377 3378 4151 4252")]
    public void Famille_WhenTheCoreAsksForAnAction_ShouldKnowIt(string codes) =>
        Assert.That(codes.Split(' ').Where(c => !JugeGestes.Famille(c[..2]).Contains(c)), Is.Empty);

    /// <summary>Objects a signature may name: closed list, the name of one in the HA keeps its colon.</summary>
    [TestCase("osd/3", true)]
    [TestCase("replication/104-0", true)]
    [TestCase("resources/vm:104", true)]
    [TestCase("rules/a_b", true)]
    [TestCase("groups/a.b", true)]
    [TestCase("groups/vm:104", false)]
    [TestCase("nodes/a:b", false)]
    [TestCase("pools/a", false)]
    [TestCase("osd/", false)]
    [TestCase("storage/a/b", false)]
    public void EstBienFormee_WhenAnObjectIsNamed_ShouldKnowItsKind(string cible, bool attendu) =>
        Assert.That(Portee(["2373"], [cible]).EstBienFormee(), Is.EqualTo(attendu));

    [Test]
    public void EstBienFormee_WhenANameIsTooLong_ShouldRefuse() =>
        Assert.That(Portee(["2373"], ["groups/" + new string('a', 64)]).EstBienFormee() && !Portee(["2373"], ["groups/" + new string('a', 65)]).EstBienFormee(), Is.True);

    [Test]
    public void Couvre_WhenTheBodyIsStreamed_ShouldRefuseARuleThatLooksAtFields() =>
        Assert.Multiple(() =>
        {
            Assert.That(CouvreFlux("3465", "/nodes/pve1/storage/local/upload"), Is.True);
            Assert.That(CouvreFlux("2275", "/pools/web"), Is.False);
            Assert.That(CouvreFlux("9452", "/pools"), Is.False);
        });

    [Test]
    public void Couvre_WhenTheBodyOfABoardActionIsNotTheSignedOne_ShouldRefuse()
    {
        var ordre = Ordre("2311", "board bmc.redfish.action /redfish/v1/Systems/1/Actions/ComputerSystem.Reset {\"ResetType\":\"On\"}");
        var geste = (Geste)ordre.Corps;

        Assert.That(Portee(["2311"], []).Couvre(ordre, null, _Maintenant), Is.True);
        Assert.That(Portee(["2311"], []).Couvre(ordre with { Corps = geste with { Arguments = [new(GestesBmc.Corps, "autre")] } }, null, _Maintenant), Is.False);
        Assert.That(Portee(["2311"], []).Couvre(ordre with { Corps = geste with { Contenu = null } }, null, _Maintenant), Is.False);
    }

    private static bool CouvreFlux(string code, string chemin) =>
        Portee([code], []).Couvre(Ordre(code, $"POST {chemin} -"), new ProxmoxWrite(HttpMethod.Post, chemin, []) { StreamedBody = true }, _Maintenant);

    private static bool Couvre(IReadOnlyList<string> gestes, IReadOnlyList<string> cibles, string code, string appel, OrigineInvite origine = OrigineInvite.NonJugee)
    {
        var ordre = Ordre(code, appel);
        return Portee(gestes, cibles).Couvre(ordre, EcritureDe(ordre, origine), _Maintenant);
    }

    /// <summary>The table alone: a guest is named where its deletion asks for it.</summary>
    private static bool Juge(string code, string appel, OrigineInvite origine)
    {
        var ordre = Ordre(code, appel);
        return JugeGestes.Permet(Portee([code], ["qemu/104"]), code, ordre, EcritureDe(ordre, origine));
    }

    private static PorteePasskey Portee(IReadOnlyList<string> gestes, IReadOnlyList<string> cibles) =>
        new("local", "dc-prod", Alice, gestes, cibles, 1, _Maintenant.AddMinutes(30), null);

    private static ProxmoxWrite? EcritureDe(Ordre ordre, OrigineInvite origine) => ordre.Corps switch
    {
        Ecriture e => new ProxmoxWrite(new HttpMethod(e.Methode), e.Chemin, e.Formulaire.Select(c => KeyValuePair.Create(c.Nom, (string?)c.Valeur))) { Origine = origine },
        // Its request, made by the catalog of the connector.
        Geste geste when CatalogueVm.EstGesteVm(geste) => new ProxmoxWrite(HttpMethod.Post, "nodes/pve1/qemu/104/agent/exec", null),
        _ => null
    };

    private static Ordre Ordre(string code, string appel) =>
        new(1, "o-1", _Maintenant, _Maintenant.AddSeconds(30), "local", "dc-prod", new Emetteur(Alice, null, NatureEmetteur.Personne, null, $"{code}1.26A-1"), null,
            Corps(appel), null);

    /// <summary>
    ///     <c>POST path field=value&amp;field=value</c>, <c>ssh command argument</c>, <c>board action path body</c> or <c>vm action id force</c>. The command
    ///     runs on pve1, or on another node written <c>ssh@pve2</c>. In a value, <c>␣</c> is a space and <c>␀</c> a zero byte.
    /// </summary>
    private static CorpsOrdre Corps(string appel) => appel.Split(' ') switch
    {
        [var ssh, var commande, .. var arguments] when ssh.StartsWith("ssh", StringComparison.Ordinal) =>
            new CommandeNoeud(commande, ssh.Split('@') is [_, var noeud] ? noeud : "pve1", arguments),
        ["board", var nom, var chemin, var json] =>
            new Geste(nom, [new(GestesBmc.Hote, "https://192.0.2.9"), new(GestesBmc.Chemin, chemin), new(GestesBmc.Corps, Catalogue.Empreinte(json))], json),
        ["board", var nom] => new Geste(nom, [new(GestesBmc.Hote, "192.0.2.9:623")]),
        ["vm", var nom, var vmid, var force] => new Geste(nom, [new("noeud", "pve1"), new("vmid", vmid), new("force", force)]),
        ["pbs", var methode, var chemin, var formulaire] => new Ecriture(CibleEcriture.Pbs, methode, chemin, Formulaire(formulaire), null),
        [var methode, var chemin, .. var formulaire] => new Ecriture(CibleEcriture.Pve, methode, chemin, Formulaire(string.Join('&', formulaire)), null),
        _ => throw new FormatException(appel)
    };

    private static List<ChampFormulaire> Formulaire(string texte) =>
        [.. texte.Split('&').Select(c => c.Split('=', 2)).Where(c => c.Length == 2)
            .Select(c => new ChampFormulaire(c[0], c[1].Replace('␣', ' ').Replace('␀', '\0')))];

    /// <summary>Each code of a table and each of its calls.</summary>
    private static IEnumerable<(string Code, string Appel)> Lignes(string table) =>
        from ligne in table.ReplaceLineEndings("\n").Split('\n')
        let colonnes = ligne.Split(" | ")
        from code in colonnes[0].Split(' ').SelectMany(c => c[0] == 'g' ? ["11" + c[1..], "12" + c[1..]] : new[] { c })
        let invite = "/nodes/pve1/" + (code.StartsWith("12", StringComparison.Ordinal) ? "lxc/" : "qemu/")
        from appel in colonnes[1..]
        select (code, appel.Replace("$900", invite + "900", StringComparison.Ordinal).Replace("$", invite + "104", StringComparison.Ordinal));
}
