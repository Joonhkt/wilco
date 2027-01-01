namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     What each signed action may send, read by <see cref="JugeGestes" />. An action that is not here, or a call that is not under its action, is
///     refused. The text is the same as in the Rust connector (gesture_table.rs), so that the two can be compared line by line.
/// </summary>
/// <remarks>
///     One action per line, a line that starts with a space continues the previous one; rules are separated by <c>;</c>.
///     <list type="bullet">
///         <item><c>g11</c>: 1111 and 1211, a VM and a container; <c>@name</c>: the rules of a group.</item>
///         <item>
///             <c>POST path</c>: <c>guest</c> is <c>nodes/{node}/{qemu or lxc}/{number}</c>, <c>wall</c> the firewall of the cluster, a node, a VNet or a
///             guest, <c>*</c> any text, <c>a|b</c> a choice; <c>pbs</c> before the method: on a PBS; <c>volume:a|b</c>: a volume of this content.
///         </item>
    ///         <item>
    ///             <c>{a b# delete:c}</c>: only these fields (<c>b#</c>: b and a number) and these keys in <c>delete</c>; <c>-a</c>: any field but this one;
    ///             <c>a=x|y</c>: the field is there with one of these values, <c>#</c> is a number and <c>*</c> any text up to the next comma, or
    ///             everything when it is alone; inside braces, its value if the field is there.
    ///         </item>
    ///         <item>
    ///             <c>ssh</c>: commands of the maintenance key, <c>ssh+85</c>: only if the function 85 of the same object is signed too; <c>vm</c>: actions inside a
    ///             VM; <c>board</c>: actions on a board, <c>redfish:</c> and the reset type of the machine or the action.
    ///         </item>
    ///         <item><c>question</c>: nothing leaves, the core only asks if the datacenter is armed.</item>
    ///         <item>
    ///             <c>named</c>: the guest is among the signed targets; <c>own</c>: only on a guest created under the same operation number; <c>single</c>: one
    ///             order for each operation; <c>clean</c>: the command that cleans a VM before it becomes a template
    ///             (<see cref="CatalogueVm.Nettoyage" />), once, on a guest created under the same operation number or named by the signature.
    ///         </item>
    ///         <item>
    ///             <c>~</c>, <c>ssh!</c>, <c>!</c>, <c>once</c>, <c>step</c>, <c>each</c>, <c>replaces</c>, <c>counted</c>, <c>free</c>: how the Rust connector counts
    ///             the objects of an action; this one counts the guests only (<see cref="RegistrePortees" />).
    ///         </item>
///     </list>
/// </remarks>
internal static class TableGestes
{
    internal const string Texte = """
        @start: POST guest/status/start; vm vm.demarrer
        @power: POST guest/status/start|shutdown|reboot|stop|reset|suspend|resume
        @off: POST guest/status/shutdown|stop
        @backup: POST nodes/*/vzdump {vmid storage mode notes-template protected compress remove=0} vmid=#
        @snapshot: POST guest/snapshot; DELETE guest/snapshot/*
        @disk: POST guest/move_disk|move_volume; DELETE guest/snapshot/* step
        @again: POST cluster/ha/resources; DELETE cluster/ha/resources/* step; ssh ha-enable ha-disable
        @move: POST guest/migrate; POST cluster/ha/resources/*/migrate; DELETE nodes/*/tasks/* step; @again; @disk
        @packages: @snapshot; ssh pkg-update; POST guest/agent/ping free; POST guest/status/reboot
        @cd: PUT guest/config {ide#=none,media=cdrom|*:iso/*,media=cdrom sata#=none,media=cdrom|*:iso/*,media=cdrom
         scsi#=none,media=cdrom|*:iso/*,media=cdrom boot}
        @noout: PUT cluster/ceph/flags/noout
        @network: POST nodes/*/network; PUT nodes/*/network; PUT nodes/*/network/*
        @maintenance: @move; @power; @cd; @noout; ssh ceph-mds-fail upgrade upgrade-only nag-remove kernel-purge repo-back nic-pin nic-pin-undo;
         POST nodes/*/status command=reboot|shutdown; POST nodes/*/apt/update; PUT cluster/options {ha};
         PUT cluster/backup/* {enabled} enabled=0|1; board bmc.ipmi.demarrer redfish:On redfish:SimpleUpdate
         redfish:GracefulRestart redfish:ForceRestart redfish:PowerCycle redfish:ExportServerScreenShot
        @build: PUT guest/config {agent balloon bios boot cicustom cipassword ciupgrade ciuser cores cpu cpulimit cpuunits description
         efidisk# features hostname ide# ipconfig# machine memory mp# name nameserver net# numa onboot ostype protection rng# sata# scsi#
         scsihw searchdomain serial# sockets sshkeys startup swap tablet tags tpmstate# vcpus vga virtio# delete:cicustom delete:ciuser
         delete:cipassword delete:description delete:ide# delete:ipconfig# delete:nameserver delete:searchdomain delete:sshkeys
         delete:tags delete:vcpus}; POST guest/config {scsi# virtio# sata# ide#}; PUT guest/resize; PUT guest/cloudinit; @start; ssh snippet-agent snippet-user;
         POST nodes/*/storage/*/download-url; POST nodes/*/aplinfo
        @firewall: POST wall/rules; PUT wall/rules/*; PUT wall/options; POST cluster/firewall/groups|ipset|aliases;
         POST cluster/firewall/groups|ipset/*; PUT cluster/firewall/groups/*/*; PUT cluster/firewall/aliases/*; PUT guest/config {net#};
         ssh fw-guard fw-keep fw-revert
        @create: POST nodes/*/qemu|lxc -force -archive -restore -args -hookscript; POST guest/clone; @build own
        @template: @create; POST guest/template own; @off own; POST guest/status/reboot own; PUT guest/sendkey key=ret own;
         POST nodes/*/storage/*/upload; DELETE nodes/*/storage/*/content/* volume:iso|import; PUT storage/* {content}
        @in-place: PUT nodes/*/qemu/*/config named {ide#=*:cloudinit serial0=socket vga=serial0 ciuser sshkeys tags description};
         POST nodes/*/qemu/*/status/start named; POST nodes/*/qemu/*/status/shutdown named single; POST nodes/*/qemu/*/template named

        g11: @start
        g12: POST guest/status/shutdown; vm vm.arreter
        g13: POST guest/status/reboot; vm vm.redemarrer
        g14: POST guest/status/stop
        g15: POST guest/status/reset
        g16: POST guest/status/suspend
        g17: POST guest/status/resume
        ~g18: PUT guest/config {onboot startup delete:startup}
        g19: vm vm.redemarrer-service
        ~g20: POST guest/remote_migrate -delete; @backup; POST nodes/*/qemu|lxc -force -args -hookscript; PUT guest/config {net# ipconfig# onboot};
         @start; @off; POST guest/status/reboot; ssh unlock
        ~g21: @move
        ~g22: @disk; @start; @off
        ~g23: @again; PUT cluster/ha/resources/*
        g24: PUT cluster/ha/resources/*; POST cluster/ha/resources; DELETE cluster/ha/resources/*
        g25: DELETE cluster/ha/resources/*
        ~g26: @move
        g31: POST nodes/*/vzdump {vmid storage mode notes-template protected compress remove=0|1} vmid=# counted
        ~g32: POST nodes/*/qemu|lxc force=1 replaces -args -hookscript; POST nodes/*/qemu|lxc -force -args -hookscript counted; @start;
         @off; POST storage storage=wilco-tmp-* type=pbs; DELETE storage/wilco-tmp-* step; ssh unlock;
         vm vm.restaurer vm.ecrire-fichier vm.lire-fichier
        g37: DELETE nodes/*/storage/*/content/* volume:backup
        ~g39: PUT guest/config {protection}
        g40: PUT guest/config {hostpci# usb#}
        ~g41: POST guest/snapshot
        ~g42: POST guest/snapshot; POST guest/snapshot/*/rollback; DELETE guest/snapshot/* step
        ~g43: DELETE guest/snapshot/*; ssh! replicate-snap-del
        g44: PUT guest/config {swap nameserver searchdomain cmode features net0 delete:swap delete:nameserver delete:searchdomain
         delete:cmode delete:features}; ssh ct-features
        g45: PUT guest/config {mp#}
        g46: @off; @backup; POST nodes/*/lxc -force -args -hookscript; PUT guest/config {hostname onboot};
         POST nodes/*/lxc/*/status/start named
        ~g47: @snapshot; ssh dist-upgrade; POST guest/agent/ping free; POST guest/status/reboot
        g50: PUT guest/config {revert}
        g51: PUT guest/config {cores sockets cpu cpulimit cpuunits memory balloon shares name hostname net# delete:cpulimit}; PUT guest/resize
        ~g52: PUT guest/config {agent}
        ~1153: PUT guest/config {ostype}; POST guest/status/reboot named
        ~1253: PUT guest/config {ostype}
        g54: PUT guest/config {ciuser cipassword sshkeys ciupgrade ipconfig# nameserver searchdomain cicustom delete:cipassword
         delete:sshkeys delete:ipconfig# delete:nameserver delete:searchdomain delete:cicustom}; PUT guest/cloudinit;
         POST guest/status/reboot; ssh snippet-user snippet-user-remove
        ~g56: @off; @start; PUT guest/config {delete:ide#}; PUT guest/config {scsi#=*:cloudinit}; PUT guest/config {ide#=*:cloudinit}
        g57: ssh unlock; PUT guest/config {onboot=0}
        g58: PUT guest/config {description delete:description}
        g59: PUT guest/config {cpu}
        g60: PUT guest/config {tags delete:tags}
        g61: PUT pools/* {vms allow-move delete:1}; PUT pools {poolid vms delete:1}
        g62: PUT guest/resize
        g63: PUT guest/config {scsi# virtio# sata# ide#}; POST guest/config {scsi# virtio# sata# ide#}
        ~g64: @cd
        g65: PUT guest/config {balloon}
        g66: vm vm.ballon
        g67: POST nodes/*/replication/*/schedule_now
        g68 g70 g79: PUT guest/config {net# ipconfig#}
        ~g71: @create
        ~g72: POST guest/clone; @build own
        ~g73: DELETE guest named; @off; DELETE nodes/*/storage/*/content/* named volume:backup; ssh unlock; PUT guest/config {onboot=0}
        g74: POST guest/template
        g75: POST guest/agent/set-user-password
        g77 g78: ssh defender-set
        g80: PUT guest/config each {delete:unused#}; PUT guest/config {delete:scsi# delete:virtio# delete:sata# delete:ide# delete:mp#}
        ~g81: @packages
        g82: POST cluster/replication
        1183: PUT guest/config {delete:net# delete:ipconfig#}
        g84 g93 g95: PUT guest/config {scsi# virtio# sata# ide#}
        ~g85: PUT guest/config {cpu cores sockets cpulimit cpuunits vcpus delete:vcpus}; @start; @off; POST guest/status/reboot
        ~g86: ssh guest-run; PUT guest/config {balloon}; vm vm.ballon
        g87 g88: PUT cluster/replication/*
        g89: DELETE cluster/replication/*
        g90 2390: ssh run-readonly
        g91: POST guest/vncproxy|termproxy
        g92 1654 1655 1657 1788: ssh guest-run
        g94: PUT guest/config {boot delete:scsi# delete:virtio# delete:sata# delete:ide#}
        g96: PUT guest/config {boot}
        ~g97: @power; @packages; @backup; POST cluster/ha/resources {sid state max_restart max_relocate} state=started;
         PUT cluster/ha/resources/* {state} state=ignored|disabled; DELETE cluster/ha/resources/* step; PUT guest/config {memory balloon}
        g98: PUT guest/config {ide#=*:cloudinit sata#=*:cloudinit}
        g99 2199 2399: DELETE nodes/*/tasks/*
        1283: PUT guest/config {delete:net#}; ssh helper-lxc
        ~1471: @template; @in-place; clean
        ~1473: DELETE guest named
        ~1479: @template; DELETE guest named

        ~2131: POST nodes/*/vzdump -script -dumpdir -tmpdir
        2133: POST cluster/backup -script -dumpdir -tmpdir; PUT cluster/backup/* -script -dumpdir -tmpdir; DELETE cluster/backup/*; POST storage
        2175: PUT storage/* {fingerprint delete:fingerprint}
        2177 2178: POST cluster/notifications/endpoints/sendmail name=wilco; PUT cluster/notifications/endpoints/sendmail/wilco;
         POST cluster/notifications/matchers name=wilco; PUT cluster/notifications/matchers/wilco;
         POST cluster/notifications/targets/wilco/test; DELETE cluster/notifications/matchers/wilco step;
         DELETE cluster/notifications/endpoints/sendmail/wilco step
        ~2185: @move; @power; @cd; @backup; POST guest/snapshot; POST guest/snapshot/*/rollback; PUT guest/config {protection};
         PUT guest/config {net#}; POST nodes/*/apt/update; board bmc.ipmi.demarrer redfish:On; ssh governor ceph-crash-archive
         ceph-events-clear; PUT cluster/backup/* {enabled} enabled=0|1; PUT cluster/backup/* {schedule storage enabled mode compress vmid
         exclude all node prune-backups notes-template comment fleecing bwlimit repeat-missed notification-mode delete:mode delete:compress
         delete:vmid delete:pool delete:exclude delete:all delete:node delete:prune-backups delete:notes-template delete:comment
         delete:fleecing delete:bwlimit delete:repeat-missed delete:notification-mode} schedule=* storage=*;
         pbs POST admin/datastore/*/verify|gc;
         pbs POST admin/prune/*/run; pbs POST nodes/*/status command=reboot|shutdown
        ~2197: @move; @power; PUT cluster/ceph/flags; POST cluster/ha/status/arm-ha|disarm-ha; POST nodes/*/status command=shutdown;
         board bmc.ipmi.demarrer redfish:On
        2224: POST cluster/ha/status/disarm-ha
        2225: POST cluster/ha/status/arm-ha
        2226: POST cluster/ha/rules|groups; PUT cluster/ha/rules|groups/*; DELETE cluster/ha/rules|groups/*; PUT cluster/ha/resources/*
        2227: PUT cluster/options {ha}
        2251: PUT cluster/options
        2252: ssh tfa-root tfa-root-remove tfa-recovery
        2253: ssh corosync-link-write
        ~2254: ssh corosync-restart
        ~2255: ssh qdevice-install qdevice-setup qdevice-uninstall qnetd-install qnetd-remove
        ~2256: ssh qdevice-restart
        2257: PUT access/domains/* {tfa}
        2258 2259: ssh corosync-link-edit
        2261: POST cluster/mapping/*
        2271: POST pools; PUT pools/* {vms storage comment}
        2273: DELETE pools/*
        2275: PUT pools/* {vms storage comment allow-move delete:1}
        2278: PUT access/users/* {enable=0}

        2311: board bmc.ipmi.demarrer redfish:On
        2312: POST nodes/*/status command=shutdown; board bmc.ipmi.arreter redfish:GracefulShutdown
        2313: POST nodes/*/status command=reboot
        2315: board bmc.ipmi.couper redfish:PowerCycle redfish:ForceRestart
        ~2321: @move
        2328: ssh ha-enable ha-disable
        2331: ssh host-backup
        2332: ssh host-restore
        1392 1397 1542 1551 1571 1572 1637 2351 2354 3155: question
        ~2347: @maintenance; ssh pve-upgrade
        2350: ssh net-apply net-keep net-revert
        ~2352: ssh ntp repos dns nic-names accounts accounts-remove exporter exporter-remove snippet-agent governor; POST nodes/*/apt/update;
         board redfish:SimpleUpdate redfish:GracefulRestart redfish:ForceRestart redfish:PowerCycle
        2355: POST cluster/acme/account; POST cluster/acme/plugins; PUT cluster/acme/plugins/*; PUT nodes/*/config;
         POST nodes/*/certificates/acme/certificate
        2356: ssh net-apply net-keep net-revert
        ~2357: @network; DELETE nodes/*/network step; DELETE nodes/*/network/* step; PUT guest/config {net#}; ssh net-guard net-keep net-revert
        ~2359: @maintenance
        2360: ssh sys-clean kernel-purge ceph-mon-compact
        2361: POST nodes/*/services/*/restart
        2362: @network; DELETE nodes/*/network/*
        2363: PUT nodes/*/network; DELETE nodes/*/network; ssh net-guard net-keep net-revert
        2364: ssh zfs-arc-max
        2369: ssh zpool-offline zpool-clear zpool-replace
        2371: ssh join
        ~2373: @move; PUT cluster/ha/resources/* {delete:group}; PUT cluster/ha/rules|groups/*; DELETE cluster/ha/rules|groups/* step;
         ssh conf-move conf-drop osd-purge delnode node-forget; POST nodes/*/ceph/osd/*/out; POST nodes/*/ceph/stop; DELETE nodes/*/ceph/mon|mgr|mds/* step; DELETE storage/* step;
         PUT storage/* {nodes}; DELETE cluster/replication/* step;
         POST nodes/*/status command=shutdown
        2381: ssh upgrade
        2382: POST nodes/*/apt/update
        ~2383: ssh self-update; ssh+85 nag-remove
        ~2388: ssh self-update
        ~2384: ssh governor
        ~2385: ssh nag-remove
        ~2386: ssh updatecerts; POST nodes/*/certificates/custom; POST nodes/*/certificates/acme/certificate;
         PUT nodes/*/certificates/acme/certificate
        ~2387 2397: @maintenance
        2391: board redfish:ExportServerScreenShot
        2392: ssh shell; POST nodes/*/termproxy -cmd
        2393: ssh iperf iperf-server
        2395: ssh smart-test

        3111: board bmc.ipmi.demarrer redfish:On
        3112: pbs POST nodes/*/status command=shutdown
        3113: pbs POST nodes/*/status command=reboot
        ~3132: POST nodes/*/qemu|lxc -force -args -hookscript counted; PUT guest/config {protection} own; PUT guest/config {net#} own;
         @start own; @off own; POST guest/agent/ping free own; DELETE guest own
        3133: pbs POST config/sync|verify|prune; pbs PUT config/sync|verify|prune/*; pbs DELETE config/sync|verify|prune/*
        3134: pbs POST admin/datastore/*/verify; pbs POST admin/verify/*/run
        3135: pbs POST admin/datastore/*/prune once; pbs POST admin/prune/*/run
        3136: pbs POST admin/datastore/*/gc
        3137: pbs DELETE admin/datastore/*/snapshots
        3138: pbs DELETE admin/datastore/*/groups
        3139: pbs PUT admin/datastore/*/protected
        3151: pbs PUT admin/datastore/*/notes
        3152: pbs POST admin/datastore/*/change-owner
        3154: ssh pbs-service-restart
        3156: pbs POST config/remote; pbs DELETE config/remote/*
        3157: pbs POST admin/datastore/*/namespace
        3158: pbs POST nodes/*/disks/directory; pbs POST config/datastore; pbs PUT config/datastore/* {gc-schedule}
        3159: pbs POST access/users; pbs POST access/users/*/token/*; pbs DELETE access/users/*/token/*; pbs PUT access/acl;
         pbs POST config/remote; pbs POST config/sync
        3181: ssh upgrade
        3183: ssh self-update; ssh+85 nag-remove
        3188: ssh self-update
        3184: ssh governor
        3185: ssh nag-remove
        3189: pbs POST admin/sync/*/run
        ~3197: pbs POST admin/datastore/*/verify|change-owner; pbs POST admin/datastore/*/prune once; pbs PUT admin/datastore/*/protected;
         pbs DELETE admin/datastore/*/snapshots|groups; pbs POST admin/prune/*/run; pbs POST admin/datastore/*/gc
        3199: pbs DELETE nodes/*/tasks/*

        ~3213: POST nodes/*/ceph/restart; @noout; ssh ceph-mds-fail
        3251: PUT cluster/ceph/flags; PUT cluster/ceph/flags/*
        3252 3254 3275: PUT nodes/*/ceph/pool/*; ssh ceph-pool-quota
        ~3253: ssh crush-site crush-rule crush-rule-prune; PUT nodes/*/ceph/pool/*; PUT cluster/ceph/flags/norebalance
        3255: ssh ceph-deep-scrub
        3256: ssh ceph-pg-repair
        3257: POST nodes/*/ceph/pool
        3258: POST nodes/*/ceph/mds/*
        3259: POST nodes/*/ceph/mds/*; POST nodes/*/ceph/fs/*
        ~3261: POST nodes/*/ceph/osd/*/in|out; POST nodes/*/ceph/start|stop|restart; @noout; ssh osd-create ceph-reset ceph-unblock;
         ssh! osd-destroy; DELETE nodes/*/disks/lvm/*; PUT nodes/*/ceph/pool/*;
         PUT cluster/ceph/flags/norebalance
        ~3271: POST nodes/*/ceph/init; POST nodes/*/ceph/mon|mgr/*; POST nodes/*/ceph/pool; POST nodes/*/termproxy cmd=ceph_install;
         ssh osd-create ceph-dir-clean ceph-conf-write ceph-unblock; DELETE nodes/*/disks/lvm/*; DELETE nodes/*/ceph/mon/*
        3273: ssh ceph-pool-delete; DELETE nodes/*/ceph/pool/*
        3274: POST nodes/*/ceph/stop|start service=mds.*; DELETE nodes/*/ceph/fs/*; ssh ceph-pool-delete
        3276: ssh crush-rule-new
        ~3277: ssh crush-rule-new crush-rule-rename crush-rule-rm; PUT nodes/*/ceph/pool/*
        3278: ssh! crush-rule-rm
        ~3281: ssh ceph-upgrade ceph-mds-fail; @noout; POST nodes/*/ceph/restart
        3291: ssh ceph-crash-archive ceph-mute
        3292: ssh ceph-events-clear
        ~3293: ssh ceph-trash-purge ceph-balancer-upmap ceph-mon-compact sys-clean

        3334: ssh zpool-scrub
        3335 3337: DELETE nodes/*/storage/*/content/* volume:backup
        3336: ssh zpool-clear
        3339: PUT nodes/*/storage/*/content/* volume:backup
        3351: ssh dir-create
        ~3371: ssh dir-create; POST storage; PUT storage/* {nodes}; DELETE storage/*
        3373: DELETE storage/*
        3375: PUT storage/*
        3377 3378: PUT storage/* {disable content nodes prune-backups delete:disable delete:nodes}
        3362: ssh lvthin-meta
        ~3422: ssh iso-move; POST nodes/*/storage/*/download-url {content filename url checksum checksum-algorithm} content=iso checksum=*
         checksum-algorithm=sha256; @cd; DELETE nodes/*/storage/*/content/* step volume:iso
        3465: POST nodes/*/storage/*/upload; POST nodes/*/storage/*/download-url {content filename url checksum checksum-algorithm} content=iso
        3466: DELETE nodes/*/storage/*/content/* volume:iso|vztmpl|import
        3467: POST nodes/*/storage/*/download-url; POST nodes/*/aplinfo
        3472: ssh iso-move; POST nodes/*/storage/*/download-url
        3475: ssh iso-rename

        ~4151: POST cluster/sdn/zones|vnets; PUT cluster/sdn/zones|vnets/*; DELETE cluster/sdn/zones|vnets/*; PUT cluster/sdn;
         POST cluster/sdn/rollback; POST cluster/sdn/vnets/*/subnets|ips; PUT cluster/sdn/vnets/*/subnets|ips/*;
         PUT cluster/sdn/vnets/*/ips; DELETE cluster/sdn/vnets/*/subnets/*; DELETE cluster/sdn/vnets/*/ips
        4251: @firewall; DELETE wall/rules/* each; DELETE cluster/firewall/groups|ipset/*!; DELETE cluster/firewall/groups|ipset/*!/*;
         DELETE cluster/firewall/aliases/*
        ~4252 4253: @firewall; DELETE guest/firewall/rules/* step; DELETE cluster/firewall/rules/* step;
         DELETE nodes/*/firewall/rules/* step

        5151: @start; @off; POST guest/status/reboot
        ~5156: @snapshot
        5312: POST guest/status/shutdown
        ~5341: @snapshot; @start; @off
        ~5342: @snapshot; POST guest/snapshot/*/rollback; @start; @off
        ~5343: DELETE guest/snapshot/*
        5351: POST pools; @build
        ~5371: POST pools; @create; @snapshot own; @off own; POST guest/agent/ping free own
        ~5373: DELETE guest named; @off
        9452: POST pools {poolid comment}
        """;
}
