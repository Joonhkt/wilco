namespace Wilco.FakePve;

/// <summary>
///     Backups of the showcase demo (<see cref="FakePveOptions.Showcase" />), shared by the fake PVE (content of its "pbs" storage) and
///     the fake PBS (groups of the cluster namespace): the same snapshots at the same times on both sides. 7 daily and 4 weekly
///     per VM, each night at a time specific to the VM (from 00:05 to 02:35 UTC, seconds included); a few VMs never backed up or
///     late, for Health.
/// </summary>
internal static class FakeBackupPlan
{
    /// <summary>
    ///     Verification of a PBS snapshot, the same seen from the fake PBS and from the "pbs" storage of the fake PVE (<paramref name="index" />: 0 for
    ///     the most recent): the most recent one is not verified yet; the others are (a few failures; last snapshot of vm/104
    ///     failed).
    /// </summary>
    public static string? Verification(string backupId, int index)
    {
        if (backupId == "104")
            return index == 0 ? "failed" : "ok";
        if (index == 0)
            return null;
        return (backupId.Sum(c => c) + index) % 23 == 0 ? "failed" : "ok";
    }

    /// <summary>VMIDs of the client VMs of the Metz cluster, as FakePveState.SeedMetz creates them (pve-metz namespace of the PBS).</summary>
    public static IEnumerable<int> MetzVmIds()
    {
        for (var c = 0; c < FakePveState.MetzClients.Length; c++)
        {
            for (var r = 0; r < (c % 3 == 0 ? 3 : 2); r++)
                yield return 5000 + c * 10 + r;
        }
    }

    /// <summary>
    ///     VMs and containers that the backup job of the cluster covers (groups of the namespace on the PBS): the client VMs at Metz,
    ///     VMs 100 to 114 and containers 200 to 202 elsewhere (neither the gateway, nor the templates, nor the lab), plus at Paris the seven VMs of
    ///     the Links scenario (320 to 326, <see cref="FakePveOptions.LinksDemo" />): without them, the demo Health would list seven without backup.
    /// </summary>
    public static bool Covers(string ns, int vmid) =>
        ns == "pve-metz" ? MetzVmIds().Contains(vmid) : vmid is >= 100 and <= 114 or >= 200 and <= 202 || (ns == "pve-paris" && vmid is >= 320 and <= 326);

    /// <summary>
    ///     Lateness of the last backup, in days (0: last night's one); null: never backed up. Paris: VM 106 has been failing for
    ///     3 days (inconsistent owner of the PBS group); the old CRM stopped for 20 days; Metz: Fjord's database without backup,
    ///     Boréal 9 days late (the only running VMs of the demo without a recent backup).
    /// </summary>
    public static int? StaleDays(string ns, int vmid) => (ns, vmid) switch
    {
        ("pve-paris", 106) => 3,
        ("pve-metz", 5051) => null,
        ("pve-metz", 5010 or 5011) => 9,
        (_, 111) => 20,
        _ => 0
    };

    /// <summary>
    ///     Offset in seconds (0 to 9) of the backups of a PBS namespace, one per fake datacenter: two fake datacenters
    ///     backing up the same VM no. 101 at the same second gave the same snapshot "seen in several datacenters", which the portal
    ///     ownership rule hides; each one now has its own instants. Paris (the first namespace) does not move.
    /// </summary>
    public static int NamespaceSkew(string ns) => ns switch
    {
        "pve-paris" => 0,
        "pve-lyon" => 1,
        "pve-metz" => 2,
        _ => 3 + ns.Aggregate(0, (h, c) => ((h * 31) + c) & 0x7fff) % 7
    };

    /// <summary>Dates of the backups of a VM, from the most recent to the oldest; <paramref name="ns" />: PBS namespace (shifts by a few seconds).</summary>
    public static IReadOnlyList<DateTimeOffset> Times(int vmid, int staleDays, DateTimeOffset now, string ns = "pve-paris")
    {
        var at = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddMinutes(MinuteOfDay(vmid)).AddSeconds((vmid * 13 % 50) + NamespaceSkew(ns));
        if (at > now.AddMinutes(-20))
            at = at.AddDays(-1);
        at = at.AddDays(-staleDays);
        return [.. Enumerable.Range(0, 7).Concat([7, 14, 21, 28]).Select(d => at.AddDays(-d))];
    }

    /// <summary>Size of a backup: from 4 to 12 GiB depending on the VM, ±2% from one day to the next.</summary>
    public static long Size(int vmid, int index)
    {
        var size = (4L << 30) + vmid * 7 % 9 * (1L << 30) + vmid % 5 * (100L << 20);
        return size + size * (index * 7 % 5 - 2) / 100;
    }

    /// <summary>Time of a VM's nightly backup (minutes since midnight UTC): I/O peak of its curves.</summary>
    public static int MinuteOfDay(int vmid) => 5 + vmid * 37 % 150;
}
