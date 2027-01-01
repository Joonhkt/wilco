using System.Collections.Concurrent;
using System.Globalization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Connectors;

namespace Wilco.Api.Services;

/// <summary>
///     Semaphore readings of the client checks, shared by the background reading and the launches: templates and environments of the
///     project (kept one minute), last tasks of a template (one minute, forgotten when a new one is launched), log of a finished
///     task (kept once whole).
/// </summary>
internal sealed class ClientCheckTasks(ISemaphoreClient semaphore, ISettingsService settings, TimeProvider time)
{
    private const int MaxOutputs = 500;
    private static readonly TimeSpan _Ttl = TimeSpan.FromMinutes(1);

    private readonly AsyncTtlCache<IReadOnlyList<SemaphoreTemplateDto>> _Templates = new(time);
    private readonly AsyncTtlCache<IReadOnlyList<SemaphoreEnvironmentDto>> _Environments = new(time);
    private readonly AsyncTtlCache<IReadOnlyList<SemaphoreTaskDto>> _Tasks = new(time);
    private readonly ConcurrentDictionary<(int Project, int Task), IReadOnlyList<string>> _Outputs = new();

    /// <summary>Semaphore project of the client: that of their page, otherwise the default project of the Integrations.</summary>
    public async Task<int?> ProjectAsync(ClientDto client, CancellationToken ct) => client.SemaphoreProjectId ?? await semaphore.GetDefaultProjectIdAsync(ct);

    /// <summary>Template designated by a parameter: its number, or its name (case-insensitive); null if absent or not set.</summary>
    public async Task<SemaphoreTemplateDto?> TemplateAsync(int project, SettingDefinition setting, CancellationToken ct)
    {
        var wanted = settings.GetText(setting).Trim();
        if (wanted.Length == 0)
            return null;
        var templates = await _Templates.GetOrAddAsync(Key(project), _Ttl, token => semaphore.GetTemplatesAsync(project, token), ct);
        return ConnectorReadiness.FindTemplate(templates, wanted);
    }

    public Task<IReadOnlyList<SemaphoreEnvironmentDto>> EnvironmentsAsync(int project, CancellationToken ct) =>
        _Environments.GetOrAddAsync(Key(project), _Ttl, token => semaphore.GetEnvironmentsAsync(project, token), ct);

    /// <summary>
    ///     Last finished task of the template for this client (launched with their environment or code), and a more recent task still
    ///     running if there is one.
    /// </summary>
    public async Task<(SemaphoreTaskDto? Finished, SemaphoreTaskDto? Running)> LastAsync(int project, int templateId, ClientDto client, CancellationToken ct)
    {
        var mine = await ForClientAsync(project, templateId, client, ct);
        var finished = mine.FirstOrDefault(t => t.IsFinished);
        var running = mine.FirstOrDefault(t => !t.IsFinished && (finished is null || t.Id > finished.Id));
        return (finished, running);
    }

    /// <summary>Last tasks of the template launched for this client (with their environment or code), most recent first.</summary>
    public async Task<IReadOnlyList<SemaphoreTaskDto>> ForClientAsync(int project, int templateId, ClientDto client, CancellationToken ct)
    {
        var limit = (int)Math.Clamp(settings.GetInteger(ClientsSettings.SemaphoreTasks), 1, 200);
        var tasks = await _Tasks.GetOrAddAsync($"{Key(project)}/{Key(templateId)}", _Ttl, token => semaphore.GetTasksAsync(project, templateId, limit, token), ct);
        return [.. tasks.Where(t => ClientRules.BelongsTo(t, client)).OrderByDescending(ClientRules.At).ThenByDescending(t => t.Id)];
    }

    /// <summary>Log of a task, as lines; kept once the task is finished and its log whole.</summary>
    public async Task<IReadOnlyList<string>> OutputAsync(int project, SemaphoreTaskDto task, CancellationToken ct)
    {
        if (_Outputs.TryGetValue((project, task.Id), out var known))
            return known;
        var (read, whole) = task.IsFinished ? await semaphore.GetWholeOutputAsync(project, task, time, ct) : (await semaphore.GetTaskOutputAsync(project, task.Id, ct), false);
        var lines = read.Select(l => l.Output).ToList();
        if (whole)
        {
            if (_Outputs.Count >= MaxOutputs)
                _Outputs.Clear();
            _Outputs[(project, task.Id)] = lines;
        }

        return lines;
    }

    /// <summary>A task has just been launched: the task list of its template will be read again.</summary>
    public void Forget(int project, int templateId) => _Tasks.Invalidate($"{Key(project)}/{Key(templateId)}");

    private static string Key(int id) => id.ToString(CultureInfo.InvariantCulture);
}
