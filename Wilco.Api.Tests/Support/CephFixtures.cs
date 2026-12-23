using System.Text.Json;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Ceph responses in the Proxmox format (GET /nodes/{node}/ceph/...), taken from Reef (Proxmox 8) and Squid (Proxmox 9) clusters,
///     plus a Nautilus (Proxmox 6) status for the tolerant reading of old versions.
/// </summary>
internal static class CephFixtures
{
    /// <summary>Reef 18.2: one OSD stopped, 33 degraded PGs, noout flag; full monmap and mgrmap added back by Proxmox.</summary>
    public const string ReefStatus = """
        {
          "fsid": "8c2d3f4e-1a2b-4c3d-9e8f-0a1b2c3d4e5f",
          "health": {
            "status": "HEALTH_WARN",
            "checks": {
              "OSDMAP_FLAGS": { "severity": "HEALTH_WARN", "summary": { "message": "noout flag(s) set", "count": 1 }, "detail": [], "muted": false },
              "OSD_DOWN": {
                "severity": "HEALTH_WARN", "summary": { "message": "1 osds down", "count": 1 },
                "detail": [ { "message": "osd.4 (root=default,host=pve2) is down" } ], "muted": false
              },
              "PG_DEGRADED": {
                "severity": "HEALTH_WARN",
                "summary": { "message": "Degraded data redundancy: 41503/1245090 objects degraded (3.333%), 33 pgs degraded, 33 pgs undersized", "count": 66 },
                "detail": [
                  { "message": "pg 2.1 is stuck undersized for 61s, current state active+undersized+degraded, last acting [0,8]" },
                  { "message": "pg 2.7 is stuck undersized for 61s, current state active+undersized+degraded, last acting [9,1]" }
                ],
                "muted": false
              }
            },
            "mutes": []
          },
          "election_epoch": 42,
          "quorum": [0, 1, 2],
          "quorum_names": ["pve1", "pve2", "pve3"],
          "quorum_age": 1983445,
          "monmap": {
            "epoch": 3,
            "fsid": "8c2d3f4e-1a2b-4c3d-9e8f-0a1b2c3d4e5f",
            "modified": "2024-03-11T09:20:31.123456Z",
            "created": "2023-06-02T14:01:17.654321Z",
            "min_mon_release": 18,
            "min_mon_release_name": "reef",
            "election_strategy": 1,
            "disallowed_leaders: ": "",
            "stretch_mode": false,
            "tiebreaker_mon": "",
            "removed_ranks: ": "",
            "features": { "persistent": ["kraken", "luminous", "mimic", "osdmap-prune", "nautilus", "octopus", "pacific", "elector-pinging", "quincy", "reef"], "optional": [] },
            "mons": [
              {
                "rank": 0, "name": "pve1",
                "public_addrs": { "addrvec": [ { "type": "v2", "addr": "172.21.10.11:3300", "nonce": 0 }, { "type": "v1", "addr": "172.21.10.11:6789", "nonce": 0 } ] },
                "addr": "172.21.10.11:6789/0", "public_addr": "172.21.10.11:6789/0", "priority": 0, "weight": 0, "crush_location": "{}"
              },
              {
                "rank": 1, "name": "pve2",
                "public_addrs": { "addrvec": [ { "type": "v2", "addr": "172.21.10.12:3300", "nonce": 0 }, { "type": "v1", "addr": "172.21.10.12:6789", "nonce": 0 } ] },
                "addr": "172.21.10.12:6789/0", "public_addr": "172.21.10.12:6789/0", "priority": 0, "weight": 0, "crush_location": "{}"
              },
              {
                "rank": 2, "name": "pve3",
                "public_addrs": { "addrvec": [ { "type": "v2", "addr": "172.21.10.13:3300", "nonce": 0 }, { "type": "v1", "addr": "172.21.10.13:6789", "nonce": 0 } ] },
                "addr": "172.21.10.13:6789/0", "public_addr": "172.21.10.13:6789/0", "priority": 0, "weight": 0, "crush_location": "{}"
              }
            ],
            "quorum": [0, 1, 2]
          },
          "osdmap": { "epoch": 1843, "num_osds": 9, "num_up_osds": 8, "osd_up_since": 1727950000, "num_in_osds": 8, "osd_in_since": 1700000000, "num_remapped_pgs": 0 },
          "pgmap": {
            "pgs_by_state": [ { "state_name": "active+undersized+degraded", "count": 33 }, { "state_name": "active+clean", "count": 96 } ],
            "num_pgs": 129, "num_pools": 2, "num_objects": 415030, "data_bytes": 1701456789012, "bytes_used": 5172345678901,
            "bytes_avail": 41011234567890, "bytes_total": 46183580246791, "degraded_objects": 41503, "degraded_total": 1245090, "degraded_ratio": 0.033333,
            "read_bytes_sec": 1048576, "write_bytes_sec": 4194304, "read_op_per_sec": 120, "write_op_per_sec": 340
          },
          "fsmap": { "epoch": 1, "by_rank": [], "up:standby": 0 },
          "mgrmap": {
            "epoch": 51, "flags": 0, "active_gid": 24113, "active_name": "pve1", "active_addr": "172.21.10.11:6801/1234",
            "active_change": "2024-09-30T07:12:44.123456+0000", "active_mgr_features": 4540138322906710015, "available": true,
            "standbys": [
              { "gid": 24125, "name": "pve2", "mgr_features": 4540138322906710015, "available_modules": [] },
              { "gid": 24131, "name": "pve3", "mgr_features": 4540138322906710015, "available_modules": [] }
            ],
            "modules": ["iostat", "nfs", "restful"], "available_modules": [], "services": {}
          },
          "servicemap": { "epoch": 2, "modified": "2024-09-30T07:12:44.123456+0000", "services": {} },
          "progress_events": {}
        }
        """;

    /// <summary>Squid 19.2: HEALTH_OK, a recent crash muted, backfill in progress (misplaced objects, progress event).</summary>
    public const string SquidStatus = """
        {
          "fsid": "2f6b9a1c-5d3e-4f70-8a9b-c1d2e3f4a5b6",
          "health": {
            "status": "HEALTH_OK",
            "checks": {
              "RECENT_CRASH": {
                "severity": "HEALTH_WARN", "summary": { "message": "1 daemons have recently crashed", "count": 1 },
                "detail": [ { "message": "osd.3 crashed on host pve-b at 2026-09-30T02:14:51.512342Z" } ], "muted": true
              }
            },
            "mutes": [ { "code": "RECENT_CRASH", "sticky": false, "summary": "1 daemons have recently crashed", "count": 1 } ]
          },
          "election_epoch": 18,
          "quorum": [0, 1, 2],
          "quorum_names": ["pve-a", "pve-b", "pve-c"],
          "quorum_age": 912,
          "monmap": {
            "epoch": 5, "fsid": "2f6b9a1c-5d3e-4f70-8a9b-c1d2e3f4a5b6", "min_mon_release": 19, "min_mon_release_name": "squid",
            "mons": [
              { "rank": 0, "name": "pve-a", "public_addrs": { "addrvec": [ { "type": "v2", "addr": "192.168.40.1:3300", "nonce": 0 } ] } },
              { "rank": 1, "name": "pve-b", "public_addrs": { "addrvec": [ { "type": "v2", "addr": "192.168.40.2:3300", "nonce": 0 } ] } },
              { "rank": 2, "name": "pve-c", "public_addrs": { "addrvec": [ { "type": "v2", "addr": "192.168.40.3:3300", "nonce": 0 } ] } }
            ],
            "quorum": [0, 1, 2]
          },
          "osdmap": { "epoch": 912, "num_osds": 6, "num_up_osds": 6, "osd_up_since": 1759200000, "num_in_osds": 6, "osd_in_since": 1759200000, "num_remapped_pgs": 7 },
          "pgmap": {
            "pgs_by_state": [
              { "state_name": "active+clean", "count": 121 },
              { "state_name": "active+remapped+backfilling", "count": 4 },
              { "state_name": "active+remapped+backfill_wait", "count": 3 }
            ],
            "num_pgs": 128, "num_pools": 2, "num_objects": 98213, "data_bytes": 411432083456, "bytes_used": 1236484120576,
            "bytes_avail": 10766180941824, "bytes_total": 12002665062400, "misplaced_objects": 5121, "misplaced_total": 294639,
            "misplaced_ratio": 0.0173806, "recovering_objects_per_sec": 41, "recovering_bytes_per_sec": 171966464, "recovering_keys_per_sec": 0,
            "num_objects_recovered": 812, "num_bytes_recovered": 3405774848, "num_keys_recovered": 0,
            "read_bytes_sec": 0, "write_bytes_sec": 851968, "read_op_per_sec": 0, "write_op_per_sec": 48
          },
          "mgrmap": {
            "epoch": 22, "active_name": "pve-b", "available": true,
            "standbys": [ { "gid": 54210, "name": "pve-a", "available_modules": [] } ],
            "modules": ["iostat", "nfs", "restful"]
          },
          "progress_events": {
            "1c9f6a0e-3b5d-4e2f-a817-6d4c2b9e0f31": {
              "message": "Global Recovery Event (1m)\n      [========....................] (remaining: 3m)", "progress": 0.28571429848670959, "add_to_ceph_s": true
            }
          }
        }
        """;

    /// <summary>Nautilus 14.2: OSD counters in osdmap.osdmap, no "muted" or "count", reduced MGR status.</summary>
    public const string NautilusStatus = """
        {
          "health": {
            "checks": {
              "MON_CLOCK_SKEW": { "severity": "HEALTH_WARN", "summary": { "message": "clock skew detected on mon.pve2" } },
              "PG_DAMAGED": { "severity": "HEALTH_ERR", "summary": { "message": "Possible data damage: 1 pg inconsistent" } }
            },
            "status": "HEALTH_ERR",
            "overall_status": "HEALTH_WARN"
          },
          "quorum_names": ["pve1", "pve3"],
          "monmap": {
            "epoch": 1,
            "mons": [
              { "rank": 0, "name": "pve1", "addr": "10.0.0.1:6789/0", "public_addr": "10.0.0.1:6789/0" },
              { "rank": 1, "name": "pve2", "addr": "10.0.0.2:6789/0", "public_addr": "10.0.0.2:6789/0" },
              { "rank": 2, "name": "pve3", "addr": "10.0.0.3:6789/0", "public_addr": "10.0.0.3:6789/0" }
            ]
          },
          "osdmap": { "osdmap": { "epoch": 120, "num_osds": 3, "num_up_osds": 3, "num_in_osds": 3, "full": false, "nearfull": true, "num_remapped_pgs": 0 } },
          "pgmap": { "pgs_by_state": [ { "state_name": "active+clean", "count": 64 } ], "num_pgs": 64, "data_bytes": 1000, "bytes_used": 3000, "bytes_avail": 7000, "bytes_total": 10000 },
          "mgrmap": { "available": true, "num_standbys": 2, "modules": ["iostat"], "services": {} }
        }
        """;

    /// <summary>
    ///     OSD tree (GET /nodes/{node}/ceph/osd): 3 hosts with 2 SSDs and 1 HDD; osd.4 stopped and out (without usage statistics,
    ///     like an OSD absent from pg dump); percent_used as a percentage.
    /// </summary>
    public const string OsdTree = """
        {
          "root": {
            "leaf": 0,
            "children": [
              {
                "id": -1, "name": "default", "type": "root", "leaf": 0,
                "children": [
                  {
                    "id": -3, "name": "pve1", "type": "host", "version": "18.2.4", "leaf": 0,
                    "children": [
                      { "id": 0, "name": "osd.0", "type": "osd", "host": "pve1", "leaf": 1, "status": "up", "in": 1, "device_class": "ssd", "crush_weight": 1.7466, "reweight": 1, "pgs": 65, "total_space": 1920378863616, "bytes_used": 230445463552, "percent_used": 12.0, "commit_latency_ms": 1, "apply_latency_ms": 1, "osdtype": "bluestore", "blfsdev": "/dev/sdb", "ceph_version": "ceph version 18.2.4 (2064df84afc61c7e63928121bfdd74c59453c893) reef (stable)", "ceph_version_short": "18.2.4" },
                      { "id": 1, "name": "osd.1", "type": "osd", "host": "pve1", "leaf": 1, "status": "up", "in": 1, "device_class": "ssd", "crush_weight": 1.7466, "reweight": 1, "pgs": 64, "total_space": 1920378863616, "bytes_used": 249648586752, "percent_used": 13.0, "commit_latency_ms": 2, "apply_latency_ms": 2, "osdtype": "bluestore", "ceph_version_short": "18.2.4" },
                      { "id": 2, "name": "osd.2", "type": "osd", "host": "pve1", "leaf": 1, "status": "up", "in": 1, "device_class": "hdd", "crush_weight": 3.6382, "reweight": 1, "pgs": 33, "total_space": 3999688294400, "bytes_used": 1199906488320, "percent_used": 30.0, "commit_latency_ms": 18, "apply_latency_ms": 18, "osdtype": "bluestore", "ceph_version_short": "18.2.4" }
                    ]
                  },
                  {
                    "id": -5, "name": "pve2", "type": "host", "version": "18.2.4", "leaf": 0,
                    "children": [
                      { "id": 3, "name": "osd.3", "type": "osd", "host": "pve2", "leaf": 1, "status": "up", "in": 1, "device_class": "ssd", "crush_weight": 1.7466, "reweight": 1, "pgs": 66, "total_space": 1920378863616, "bytes_used": 268851709952, "percent_used": 14.0, "commit_latency_ms": 1, "apply_latency_ms": 1, "osdtype": "bluestore", "ceph_version_short": "18.2.4" },
                      { "id": 4, "name": "osd.4", "type": "osd", "host": "pve2", "leaf": 1, "status": "down", "in": 0, "device_class": "ssd", "crush_weight": 1.7466, "reweight": 0, "pgs": 0, "osdtype": "bluestore", "ceph_version_short": "18.2.4" },
                      { "id": 5, "name": "osd.5", "type": "osd", "host": "pve2", "leaf": 1, "status": "up", "in": 1, "device_class": "hdd", "crush_weight": 3.6382, "reweight": 1, "pgs": 32, "total_space": 3999688294400, "bytes_used": 1239903371264, "percent_used": 31.0, "commit_latency_ms": 21, "apply_latency_ms": 21, "osdtype": "bluestore", "ceph_version_short": "18.2.4" }
                    ]
                  },
                  {
                    "id": -7, "name": "pve3", "type": "host", "version": "18.2.2", "leaf": 0,
                    "children": [
                      { "id": 6, "name": "osd.6", "type": "osd", "host": "pve3", "leaf": 1, "status": "up", "in": 1, "device_class": "ssd", "crush_weight": 1.7466, "reweight": 1, "pgs": 65, "total_space": 1920378863616, "bytes_used": 230445463552, "percent_used": 12.0, "commit_latency_ms": 1, "apply_latency_ms": 1, "osdtype": "bluestore", "ceph_version_short": "18.2.2" },
                      { "id": 7, "name": "osd.7", "type": "osd", "host": "pve3", "leaf": 1, "status": "up", "in": 1, "device_class": "ssd", "crush_weight": 1.7466, "reweight": 1, "pgs": 64, "total_space": 1920378863616, "bytes_used": 230445463552, "percent_used": 12.0, "commit_latency_ms": 1, "apply_latency_ms": 1, "osdtype": "bluestore", "ceph_version_short": "18.2.2" },
                      { "id": 8, "name": "osd.8", "type": "osd", "host": "pve3", "leaf": 1, "status": "up", "in": 1, "device_class": "hdd", "crush_weight": 3.6382, "reweight": 1, "pgs": 31, "total_space": 3999688294400, "bytes_used": 1159909605376, "percent_used": 29.0, "commit_latency_ms": 19, "apply_latency_ms": 19, "osdtype": "bluestore", "ceph_version_short": "18.2.2" }
                    ]
                  }
                ]
              }
            ]
          },
          "flags": "noout,norebalance,sortbitwise,recovery_deletes,purged_snapdirs,pglog_hardlimit"
        }
        """;

    /// <summary>Decompiled CRUSH map (GET /nodes/{node}/ceph/crush): rules per class, one EC rule, one pre-Luminous rule.</summary>
    public const string CrushMap = """
        # begin crush map
        tunable choose_local_tries 0
        tunable choose_local_fallback_tries 0
        tunable choose_total_tries 50
        tunable chooseleaf_descend_once 1
        tunable chooseleaf_vary_r 1
        tunable chooseleaf_stable 1
        tunable straw_calc_version 1
        tunable allowed_bucket_algs 54

        # devices
        device 0 osd.0 class ssd
        device 1 osd.1 class ssd
        device 2 osd.2 class hdd

        # types
        type 0 osd
        type 1 host
        type 11 root

        # buckets
        host pve1 {
        	id -3		# do not change unnecessarily
        	id -4 class ssd		# do not change unnecessarily
        	id -9 class hdd		# do not change unnecessarily
        	# weight 7.13910
        	alg straw2
        	hash 0	# rjenkins1
        	item osd.0 weight 1.74660
        	item osd.1 weight 1.74660
        	item osd.2 weight 3.63820
        }
        root default {
        	id -1		# do not change unnecessarily
        	id -2 class ssd		# do not change unnecessarily
        	id -10 class hdd		# do not change unnecessarily
        	# weight 21.41730
        	alg straw2
        	hash 0	# rjenkins1
        	item pve1 weight 7.13910
        }

        # rules
        rule replicated_rule {
        	id 0
        	type replicated
        	step take default
        	step chooseleaf firstn 0 type host
        	step emit
        }
        rule replicated_ssd {
        	id 1
        	type replicated
        	step take default class ssd
        	step chooseleaf firstn 0 type host
        	step emit
        }
        rule replicated_hdd {
        	id 2
        	type replicated
        	step take default class hdd
        	step chooseleaf firstn 0 type host
        	step emit
        }
        rule ec-archive {
        	id 3
        	type erasure
        	step set_chooseleaf_tries 5
        	step set_choose_tries 100
        	step take default class hdd
        	step chooseleaf indep 0 type host
        	step emit
        }
        rule old_rule {
        	ruleset 4
        	type replicated
        	min_size 1
        	max_size 10
        	step take pve1
        	step chooseleaf firstn 0 type osd
        	step emit
        }

        # end crush map
        """;

    /// <summary>GET /cluster/ceph/flags: noout and norebalance set (values 0/1, sorted by name like Proxmox).</summary>
    public const string Flags = """
        [
          { "name": "nobackfill", "description": "Backfilling of PGs is suspended.", "value": 0 },
          { "name": "nodeep-scrub", "description": "Deep Scrubbing is disabled.", "value": 0 },
          { "name": "nodown", "description": "OSD failure reports are being ignored, such that the monitors will not mark OSDs down.", "value": 0 },
          { "name": "noin", "description": "OSDs that were previously marked out will not be marked back in when they start.", "value": 0 },
          { "name": "noout", "description": "OSDs will not automatically be marked out after the configured interval.", "value": 1 },
          { "name": "norebalance", "description": "Rebalancing of PGs is suspended.", "value": 1 },
          { "name": "norecover", "description": "Recovery of PGs is suspended.", "value": 0 },
          { "name": "noscrub", "description": "Scrubbing is disabled.", "value": 0 },
          { "name": "notieragent", "description": "Cache tiering activity is suspended.", "value": 0 },
          { "name": "noup", "description": "OSDs are not allowed to start.", "value": 0 },
          { "name": "pause", "description": "Pauses read and writes.", "value": 0 }
        ]
        """;

    /// <summary>GET /nodes/{node}/ceph/pool: one pool per class, plus .mgr (Proxmox 8 format, autoscaler active).</summary>
    public const string Pools = """
        [
          { "pool": 1, "pool_name": ".mgr", "type": "replicated", "size": 3, "min_size": 2, "pg_num": 1, "pg_num_final": 1, "pg_autoscale_mode": "on",
            "crush_rule": 0, "crush_rule_name": "replicated_rule", "bytes_used": 4952064, "percent_used": 3.1e-07, "target_size_ratio": null,
            "autoscale_status": { "raw_used_rate": 3.0, "pg_num_final": 1 }, "application_metadata": { "mgr": {} } },
          { "pool": 2, "pool_name": "vm-ssd", "type": "replicated", "size": 3, "min_size": 2, "pg_num": 32, "pg_num_final": 128, "pg_autoscale_mode": "warn",
            "crush_rule": 1, "crush_rule_name": "replicated_ssd", "bytes_used": 1209462312960, "percent_used": 0.1428571, "target_size_ratio": null,
            "autoscale_status": { "raw_used_rate": 3.0, "pg_num_final": 128 }, "application_metadata": { "rbd": {} } },
          { "pool": 3, "pool_name": "bulk-hdd", "type": "replicated", "size": 3, "min_size": 2, "pg_num": 32, "pg_num_final": 128, "pg_autoscale_mode": "off",
            "crush_rule": 2, "crush_rule_name": "replicated_hdd", "bytes_used": "3599719464960", "percent_used": 0.3, "target_size_ratio": 0.0,
            "target_size": null, "application_metadata": { "rbd": {} } }
        ]
        """;

    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
