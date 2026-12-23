using System.Collections.Concurrent;

namespace Wilco.Api.Services;

/// <summary>
///     Cleanup of a datacenter's old templates: only one job at a time takes care of it, whether it comes from the scheduler or from a
///     manual "Refresh"; two jobs together would do it twice.
/// </summary>
internal sealed class CleanupClaims
{
    private readonly Lock _Lock = new();
    private readonly ConcurrentDictionary<string, string?> _Held = new();

    /// <summary>Takes the datacenter's cleanup; false if a job still running (or about to start) holds it.</summary>
    public bool TryClaim(string datacenter, Func<string, bool> jobRunning)
    {
        lock (_Lock)
        {
            if (_Held.TryGetValue(datacenter, out var jobId) && (jobId is null || jobRunning(jobId)))
                return false;
            _Held[datacenter] = null;
            return true;
        }
    }

    /// <summary>The cleaning job is launched: the claim holds as long as it runs.</summary>
    public void Attach(string datacenter, string jobId) => _Held[datacenter] = jobId;

    /// <summary>Releases the cleanup (failure before the job was launched).</summary>
    public void Release(string datacenter) => _Held.TryRemove(datacenter, out _);
}
