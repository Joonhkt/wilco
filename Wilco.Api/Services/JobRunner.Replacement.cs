using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Jobs and replacement of the whole database: one never happens during the other.</summary>
internal sealed partial class JobRunner
{
    private readonly Lock _ReplacementLock = new();
    private bool _Replacing;

    public IDisposable EnterDatabaseReplacement()
    {
        lock (_ReplacementLock)
        {
            RefuseDuringReplacement();
            // A report being read again holds nothing: neither writes on Proxmox nor steps to undo.
            var busy = _Jobs.Values.Where(j => (!j.Snapshot.IsFinished && j.Snapshot.Tool != ToolIds.ReportRead) || Volatile.Read(ref j.Retrying) != 0)
                .Select(j => j.Snapshot.Title).ToList();
            if (busy.Count > 0)
                throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_DatabaseJobsRunning, ObjectList.Block(busy)));
            _Replacing = true;
        }

        return new Replacement(this);
    }

    public async Task DatabaseReplacedAsync(CancellationToken ct)
    {
        foreach (var finished in _Jobs.Values.Where(j => j.Snapshot.IsFinished).ToList())
            _Jobs.TryRemove(finished.Snapshot.Id, out _);
        // No job started since the replacement began: each one left "running" comes from the file.
        await RecoverAsync(time.GetUtcNow().AddMinutes(1), ct);
    }

    private void RefuseDuringReplacement()
    {
        if (Volatile.Read(ref _Replacing))
            throw ApiException.Conflict(Messages.Configuration_DatabaseBeingReplaced);
    }

    /// <summary>Job put in memory, unless the database is being replaced.</summary>
    private void Hold(RunningJob job)
    {
        lock (_ReplacementLock)
        {
            RefuseDuringReplacement();
            _Jobs[job.Snapshot.Id] = job;
        }
    }

    private sealed class Replacement(JobRunner runner) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref runner._Replacing, false);
    }
}
