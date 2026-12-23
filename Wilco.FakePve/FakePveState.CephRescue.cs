namespace Wilco.FakePve;

/// <summary>Simulated failure of a Ceph service (first-level troubleshooting): what "ceph-diag" shows.</summary>
public enum FakeCephFailure
{
    /// <summary>Started before quorum ("failed to fetch mon config"), then blocked by systemd ("Start request repeated too quickly").</summary>
    BlockedBeforeQuorum,

    /// <summary>OSD disk missing: starting it again changes nothing.</summary>
    DiskMissing,

    /// <summary>OSD key refused by the monitors: restarting it changes nothing.</summary>
    KeyRefused
}

/// <summary>
///     First-level troubleshooting of a Ceph service (SSH key script): "ceph-diag" returns the systemd state and the log of the
///     service (read-only), "ceph-reset" clears the systemd block, "ceph-unblock" clears it and restarts the service. A failed
///     service (<see cref="FailCephOsd" />) stays stopped and refuses the Proxmox restart ("exit code 1") as long as its block is not
///     cleared; a monitor out of quorum (<see cref="SetCephMonitorOut" />) rejoins the quorum when it is restarted. A successful unblock
///     starts a short recovery (<see cref="FakeCephIncident.Recovering" />). The actions are kept for the tests.
/// </summary>
public sealed partial class FakePveState
{
    private sealed record FakeServiceFailure(FakeCephFailure Kind, bool StartLimit);

    private readonly Dictionary<string, FakeServiceFailure> _CephFailures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _CephMonsOut = new(StringComparer.Ordinal);
    private readonly List<string> _CephRescueLog = [];

    /// <summary>"ceph-reset" and "ceph-unblock" actions received, in order ("node/command service").</summary>
    public IReadOnlyList<string> CephRescues
    {
        get
        {
            lock (_Lock)
                return [.. _CephRescueLog];
        }
    }

    /// <summary>Duration of the recovery that follows a successful unblock (tests: short).</summary>
    public TimeSpan CephRescueRebuild { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>An OSD fails: stopped, and blocked by systemd according to <paramref name="kind" />.</summary>
    public void FailCephOsd(int osdId, FakeCephFailure kind = FakeCephFailure.BlockedBeforeQuorum)
    {
        lock (_Lock)
        {
            var def = CephOsdDefs().First(d => d.Id == osdId);
            def.Stopped = true;
            _CephFailures[$"osd.{osdId}"] = new FakeServiceFailure(kind, kind == FakeCephFailure.BlockedBeforeQuorum);
        }
    }

    /// <summary>A monitor leaves the quorum (or comes back).</summary>
    public void SetCephMonitorOut(string node, bool outOfQuorum = true)
    {
        lock (_Lock)
        {
            if (outOfQuorum)
                _CephMonsOut.Add(node);
            else
                _CephMonsOut.Remove(node);
        }
    }

    /// <summary>Monitors of the majority in quorum (called under lock).</summary>
    private bool CephQuorumHolds()
    {
        var mons = CephMonNodes();
        return mons.Count > 0 && mons.Count(m => m.Online && !_CephMonsOut.Contains(m.Name)) * 2 > mons.Count;
    }

    /// <summary>
    ///     Service start by Proxmox (POST /ceph/start|restart, called in the effect of the task, under lock): a service blocked by
    ///     systemd or with a disk or key failure fails like "systemctl" ("exit code 1").
    /// </summary>
    private void CephSystemdStart(string service, string verb)
    {
        if (!_CephFailures.TryGetValue(service, out var failure))
            return;
        if (failure.StartLimit || failure.Kind != FakeCephFailure.BlockedBeforeQuorum || !CephQuorumHolds())
            throw new FakePveException(500, $"command '/bin/systemctl {verb} ceph-{service.Replace('.', '@')}' failed: exit code 1");
        _CephFailures.Remove(service);
    }

    /// <summary>"ceph-diag", "ceph-reset" and "ceph-unblock", or null if it is none of these commands.</summary>
    internal FakeShellAnswer? CephRescueSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("ceph-", StringComparison.Ordinal))
            return null;
        var parts = command.Split(' ');
        if (parts[0] is not ("ceph-diag" or "ceph-reset" or "ceph-unblock"))
            return null;
        if (parts.Length != 2 || Shell(node).Version < 30 || !ServiceNameRegex().IsMatch(parts[1]))
            return Refused(command);
        var service = parts[1];
        lock (_Lock)
        {
            EnsureNode(node);
            var unit = $"ceph-{service.Replace('.', '@')}.service";
            switch (parts[0])
            {
                case "ceph-diag":
                    return new FakeShellAnswer(0, [$"unit={unit}", .. DiagLines(node, service, unit)]);
                case "ceph-reset":
                    _CephRescueLog.Add($"{node}/ceph-reset {service}");
                    if (_CephFailures.TryGetValue(service, out var blocked))
                        _CephFailures[service] = blocked with { StartLimit = false };
                    return new FakeShellAnswer(0, [$"reset={unit}"]);
                default:
                    _CephRescueLog.Add($"{node}/ceph-unblock {service}");
                    if (_CephFailures.TryGetValue(service, out var failure))
                    {
                        _CephFailures[service] = failure with { StartLimit = false };
                        if (failure.Kind != FakeCephFailure.BlockedBeforeQuorum || !CephQuorumHolds())
                            return new FakeShellAnswer(1, []) { Errors = [$"restart of {unit} failed: journalctl -u {unit}"] };
                        _CephFailures.Remove(service);
                    }

                    if (service.StartsWith("osd.", StringComparison.Ordinal))
                        CephOsdDefs().First(d => d.Id == int.Parse(service[4..], System.Globalization.CultureInfo.InvariantCulture)).Stopped = false;
                    else if (service.StartsWith("mon.", StringComparison.Ordinal))
                        _CephMonsOut.Remove(service[4..]);
                    CephCoherenceRestarted(service);
                    SetCephIncident(FakeCephIncident.Recovering with { Duration = CephRescueRebuild });
                    return new FakeShellAnswer(0, [$"unblock={unit}"]);
            }
        }
    }

    private IEnumerable<string> DiagLines(string node, string service, string unit)
    {
        var stamp = "Oct 24 15:02";
        if (_CephFailures.TryGetValue(service, out var failure))
        {
            yield return "ActiveState=failed";
            yield return "SubState=failed";
            yield return failure.StartLimit ? "Result=start-limit-hit" : "Result=exit-code";
            yield return "journal-begin";
            var id = service[(service.IndexOf('.', StringComparison.Ordinal) + 1)..];
            switch (failure.Kind)
            {
                case FakeCephFailure.DiskMissing:
                    yield return $"{stamp}:11 {node} ceph-osd[1511]: 2026-10-24T15:02:11.311+0200 7f1c8a3b2a40 -1 bluestore(/var/lib/ceph/osd/ceph-{id}/block) _open_bdev open got: (2) No such file or directory";
                    yield return $"{stamp}:11 {node} ceph-osd[1511]: 2026-10-24T15:02:11.311+0200 7f1c8a3b2a40 -1  ** ERROR: unable to open OSD superblock on /var/lib/ceph/osd/ceph-{id}: (2) No such file or directory";
                    yield return $"{stamp}:11 {node} systemd[1]: {unit}: Main process exited, code=exited, status=1/FAILURE";
                    break;
                case FakeCephFailure.KeyRefused:
                    yield return $"{stamp}:11 {node} ceph-osd[1511]: 2026-10-24T15:02:11.311+0200 7f1c8a3b2a40 -1 monclient(hunting): handle_auth_bad_method server allowed_methods [2] but i only support [2]";
                    yield return $"{stamp}:12 {node} ceph-osd[1511]: failed to fetch mon config (--no-mon-config to skip)";
                    yield return $"{stamp}:12 {node} systemd[1]: {unit}: Main process exited, code=exited, status=1/FAILURE";
                    break;
                default:
                    yield return $"{stamp}:12 {node} ceph-osd[1511]: 2026-10-24T15:02:12.120+0200 7f1c8a3b2a40 -1 monclient: get_monmap_and_config failed";
                    yield return $"{stamp}:12 {node} ceph-osd[1511]: failed to fetch mon config (--no-mon-config to skip)";
                    yield return $"{stamp}:12 {node} systemd[1]: {unit}: Main process exited, code=exited, status=1/FAILURE";
                    yield return $"{stamp}:12 {node} systemd[1]: {unit}: Failed with result 'exit-code'.";
                    if (failure.StartLimit)
                    {
                        yield return $"{stamp}:43 {node} systemd[1]: {unit}: Start request repeated too quickly.";
                        yield return $"{stamp}:43 {node} systemd[1]: {unit}: Failed with result 'start-limit-hit'.";
                        yield return $"{stamp}:43 {node} systemd[1]: Failed to start {unit} - Ceph object storage daemon {service}.";
                    }

                    break;
            }

            yield return "journal-end";
        }
        else if (service.StartsWith("mon.", StringComparison.Ordinal) && _CephMonsOut.Contains(service[4..]))
        {
            yield return "ActiveState=active";
            yield return "SubState=running";
            yield return "Result=success";
            yield return "journal-begin";
            yield return $"{stamp}:30 {node} ceph-mon[1203]: 2026-10-24T15:02:30.511+0200 7f9b2a1c4640  1 mon.{service[4..]}@0(probing) e3 _ms_dispatch not ready for session";
            yield return "journal-end";
        }
        else
        {
            yield return "ActiveState=active";
            yield return "SubState=running";
            yield return "Result=success";
            yield return "journal-begin";
            yield return "journal-end";
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(osd\.(0|[1-9][0-9]{0,4})|(mon|mgr|mds)\.[A-Za-z0-9][A-Za-z0-9.-]{0,62})\z")]
    private static partial System.Text.RegularExpressions.Regex ServiceNameRegex();
}
