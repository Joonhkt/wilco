namespace Wilco.FakePve;

/// <summary>
///     Failing shutdown of a VM (tests): the task ends like the Proxmox one ("VM quit/powerdown failed - got timeout"), the VM
///     is still running. One counter per VM and per action, decremented at each task that ends in failure.
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<int, int> _ShutdownFailures = [];
    private readonly Dictionary<int, int> _StopFailures = [];

    /// <summary>Tests: the next <paramref name="shutdowns" /> clean shutdowns and the next <paramref name="stops" /> forced stops of the VM fail.</summary>
    public void FailPower(int vmId, int shutdowns, int stops = 0)
    {
        lock (_Lock)
        {
            _ShutdownFailures[vmId] = shutdowns;
            _StopFailures[vmId] = stops;
        }
    }

    /// <summary>Tests: VMs whose migration task fails, as long as they are listed (the VM stays on its node, without a lock).</summary>
    internal HashSet<int> MigrationFails { get; } = [];

    /// <summary>Under lock, at the end of the task: true if this stop must fail (one fewer left to fail).</summary>
    private bool PowerFails(int vmId, string action)
    {
        var failures = action == "stop" ? _StopFailures : _ShutdownFailures;
        if (!failures.TryGetValue(vmId, out var left) || left <= 0)
            return false;
        failures[vmId] = left - 1;
        return true;
    }
}
