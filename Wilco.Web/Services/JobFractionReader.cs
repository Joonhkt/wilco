using Entities.Interfaces;
using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Progress read from a running maintenance (operation page, My tasks): the Proxmox log of each running VM migration,
///     the apt log of an update, Ceph (JobStepProgress.Fraction, like the row bars), and an overall progress that never goes
///     backwards (JobProgress.Monotone). One reader per component; <see cref="ReadAsync" /> at the pace of the task banner.
/// </summary>
public sealed class JobFractionReader(IProxmoxApiClient api)
{
    private readonly Dictionary<(string Job, string Upid), TaskProgress> _Progress = [];
    // Key (operation, step): a single reader serves all the running maintenances of the task banner.
    private readonly Dictionary<(string Job, int Step), IReadOnlyList<string>> _Apt = [];
    private readonly Dictionary<string, double> _Peaks = new(StringComparer.Ordinal);
    private bool _Reading;

    /// <summary>Reads again the logs of the job's running steps; true if something was read (the component redraws).</summary>
    public async Task<bool> ReadAsync(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (_Reading)
            return false;
        var running = job.Steps.Where(s => s.State == JobState.Running).ToList();
        var tasks = running.Select(s => JobRules.StepProgressTask(job, s)).OfType<TaskDto>().Where(t => TaskProgressParser.Reports(t.Type)).Take(20).ToList();
        var apt = running.Where(s => s.HasOutput && s.Recovery is null).ToList();
        foreach (var key in _Progress.Keys.Where(k => k.Job == job.Id && tasks.All(t => t.Upid != k.Upid)).ToList())
            _Progress.Remove(key);
        // Apt output of a finished step (or of the finished operation): no longer read, forgotten.
        foreach (var key in _Apt.Keys.Where(k => k.Job == job.Id && apt.All(s => s.Index != k.Step)).ToList())
            _Apt.Remove(key);
        if (tasks.Count == 0 && apt.Count == 0)
            return false;
        _Reading = true;
        try
        {
            foreach (var task in tasks)
            {
                if ((await api.GetTaskLogAsync(task.DatacenterId, task.Upid)).Data is { } log && TaskProgressParser.Read(log, DateTimeOffset.UtcNow - task.StartedAt) is { } read)
                    _Progress[(job.Id, task.Upid)] = read;
            }

            foreach (var step in apt)
            {
                if ((await api.GetJobStepOutputAsync(job.Id, step.Index)).Data is { } output)
                    _Apt[(job.Id, step.Index)] = output.Lines;
            }
        }
        catch (HttpRequestException)
        {
            // Log unreadable for now: the progress will resume at the next read (the bar does not go backwards).
        }
        finally
        {
            _Reading = false;
        }

        return true;
    }

    /// <summary>Fraction read from a running step: Ceph, apt log, or log of its Proxmox task; null: unknown.</summary>
    public double? FractionOf(JobDto job, JobStepDto step) =>
        JobStepProgress.Fraction(step, JobRules.StepProgressTask(job, step) is { } task ? _Progress.GetValueOrDefault((job.Id, task.Upid))?.Fraction : null, _Apt.GetValueOrDefault((job.Id, step.Index)));

    /// <summary>Overall progress from 0 to 1, never going backwards from one read to the next.</summary>
    public double Overall(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var value = JobProgress.Monotone(JobProgress.Overall(job, s => FractionOf(job, s)), _Peaks.GetValueOrDefault(job.Id), job.IsFinished);
        _Peaks[job.Id] = value;
        return value;
    }

    /// <summary>Whole percentage, never going backwards; 99 at most as long as the operation is not finished.</summary>
    public int Percent(JobDto job) => (int)Math.Round(Overall(job) * 100, MidpointRounding.AwayFromZero);
}
