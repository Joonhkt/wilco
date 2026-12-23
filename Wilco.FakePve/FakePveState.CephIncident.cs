namespace Wilco.FakePve;

/// <summary>
///     Simulated degraded Ceph state, reflected by GET /nodes/{node}/ceph/status in the real format (osdmap, pgmap, health) and by the OSD tree:
///     OSDs out of service or out of the cluster (taken in order, on the first nodes), degraded or inactive PGs, degraded, misplaced or unfound
///     objects, and the alerts Ceph then raises (OSD_DOWN, PG_DEGRADED, PG_AVAILABILITY, OBJECT_MISPLACED, OBJECT_UNFOUND).
/// </summary>
public sealed record FakeCephIncident
{
    public int OsdsDown { get; init; }
    public int OsdsOut { get; init; }

    /// <summary>PGs "active+undersized+degraded".</summary>
    public int PgsDegraded { get; init; }

    /// <summary>PGs "undersized+degraded+peered" (inactive: neither read nor write).</summary>
    public int PgsInactive { get; init; }

    public long DegradedObjects { get; init; }
    public long MisplacedObjects { get; init; }
    public long UnfoundObjects { get; init; }

    /// <summary>Duration of this step of a multi-step incident; null: until the next change.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>An OSD of another node goes down: a few degraded PGs (noout set: nothing is rebuilt until it comes back).</summary>
    public static FakeCephIncident OneOsdDown { get; } = new() { OsdsDown = 1, PgsDegraded = 13, DegradedObjects = 96_812 };

    /// <summary>A second OSD goes down: more degraded PGs and objects.</summary>
    public static FakeCephIncident TwoOsdsDown { get; } = new() { OsdsDown = 2, PgsDegraded = 27, DegradedObjects = 201_406 };

    /// <summary>A whole storage host lost: inactive PGs and unfound objects.</summary>
    public static FakeCephIncident HostLost { get; } = new()
    {
        OsdsDown = 4, PgsDegraded = 51, PgsInactive = 3, DegradedObjects = 387_248, UnfoundObjects = 12
    };

    /// <summary>The OSD is back, Ceph catches up on the missed writes: a few PGs recovering.</summary>
    public static FakeCephIncident Recovering { get; } = new() { PgsDegraded = 3, DegradedObjects = 1_873 };

    /// <summary>
    ///     Demo scenario (<see cref="FakePveOptions.CephIncident" /> option): "recover" (an OSD goes down, comes back, Ceph recovers) or
    ///     "worsen" (one, two, then four OSDs out of service, no return); empty for another name.
    /// </summary>
    public static IReadOnlyList<FakeCephIncident> Scenario(string? name, TimeSpan step) => name?.Trim().ToLowerInvariant() switch
    {
        "recover" => [OneOsdDown with { Duration = step }, Recovering with { Duration = step }],
        "worsen" => [OneOsdDown with { Duration = step }, TwoOsdsDown with { Duration = step }, HostLost],
        _ => []
    };
}

public sealed partial class FakePveState
{
    /// <summary>Steps of the current Ceph incident, each until its deadline (null: endless); empty: Ceph without an incident.</summary>
    private readonly List<(FakeCephIncident Incident, DateTimeOffset? Until)> _CephIncident = [];

    private bool _CephIncidentStarted;

    /// <summary>
    ///     Ceph incident (tests, demo): the steps follow one another according to their duration; a step without a duration holds until the next call.
    ///     Without a step: Ceph goes back to its incident-free state.
    /// </summary>
    public void SetCephIncident(params FakeCephIncident[] stages)
    {
        lock (_Lock)
        {
            _CephIncident.Clear();
            Schedule(stages);
        }
    }

    /// <summary>Current step of the incident (called under lock), null: none.</summary>
    private FakeCephIncident? CephIncident()
    {
        var now = DateTimeOffset.UtcNow;
        _CephIncident.RemoveAll(s => s.Until is { } until && until <= now);
        return _CephIncident.Count > 0 ? _CephIncident[0].Incident : null;
    }

    /// <summary>Scripted incident of the demo, started once, the first time noout is set (called under lock).</summary>
    private void StartScenarioIncident()
    {
        if (_CephIncidentStarted || FakeCephIncident.Scenario(Options.CephIncident, Options.CephIncidentStep) is not { Count: > 0 } stages)
            return;
        _CephIncidentStarted = true;
        Schedule(stages);
    }

    /// <summary>Steps laid end to end starting now (called under lock).</summary>
    private void Schedule(IEnumerable<FakeCephIncident> stages)
    {
        var start = DateTimeOffset.UtcNow;
        foreach (var stage in stages)
        {
            DateTimeOffset? until = stage.Duration is { } duration ? start + duration : null;
            _CephIncident.Add((stage, until));
            if (until is null)
                break;
            start = until.Value;
        }
    }
}
