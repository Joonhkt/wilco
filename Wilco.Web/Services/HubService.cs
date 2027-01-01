using System.Security.Claims;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.SignalR.Client;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     SignalR connection to the API hub, the only real-time connection of a circuit: task tracking, inventory invalidation
///     and live readings (<see cref="LiveClient" />). Pages subscribe to the events; the task banner reads
///     <see cref="Tasks" />.
/// </summary>
internal sealed class HubService(
    IConfiguration configuration,
    IApiTokenProvider tokenProvider,
    IProxmoxApiClient api,
    PublicSettingsState settings,
    ILogger<HubService> logger,
    TimeProvider? time = null,
    AuthenticationStateProvider? authentication = null,
    ViewAsState? viewAs = null) : IAsyncDisposable
{
    /// <summary>Tasks kept (setting "taches.bandeau.max"), read again at each load of the tracked tasks.</summary>
    private int _MaxTasks = (int)SettingRules.DefaultInteger(TasksSettings.TrayMaxTasks);

    private readonly Lock _Lock = new();
    private readonly List<TaskDto> _Tasks = [];
    private readonly HubEchoFilter _Echoes = new();
    private readonly RunningJobsSeen _RunningJobs = new();
    private HubConnection? _Connection;
    private bool _Started;

    public HubConnectionState State => _Connection?.State ?? HubConnectionState.Disconnected;

    /// <summary>Tracked tasks, most recent first.</summary>
    public IReadOnlyList<TaskDto> Tasks
    {
        get
        {
            lock (_Lock)
                return [.. _Tasks];
        }
    }

    public event Action? StateChanged;
    public event Action<TaskDto>? TaskUpdated;
    public event Action<string>? InventoryChanged;
    public event Action? DatacentersChanged;
    public event Action<string>? ArmingChanged;

    /// <summary>Progress of a tool job (each step completed).</summary>
    public event Action<JobDto>? JobUpdated;

    /// <summary>Health: checks started, progress, end.</summary>
    public event Action<HealthStatusDto>? HealthUpdated;

    /// <summary>The connection state of an infrastructure has changed: the header badges are read again.</summary>
    public event Action? InfraStatusChanged;

    /// <summary>A line of the bell may have changed: the bell is read again right away (its timer remains the safety net).</summary>
    public event Action? NotificationsChanged;

    /// <summary>Rights have changed (role, group, account): the layout reads again those of the session.</summary>
    public event Action? RightsChanged;

    /// <summary>
    ///     Real time back after an outage (automatic reconnection, or new start after it ended): what was pushed in the meantime
    ///     is lost, the open pages are read again (page of an operation).
    /// </summary>
    public event Action? Reconnected;

    /// <summary>Live reading received (subscriptions held by <see cref="LiveClient" />).</summary>
    internal event Action<LiveSampleDto>? LiveSampleReceived;

    /// <summary>Connection ready on the server side (first start, reconnection, new start): the live subscriptions must be made again.</summary>
    internal event Func<Task>? Connected;

    /// <summary>Open connection, or null as long as it is not (first start in progress, outage).</summary>
    internal HubConnection? OpenConnection => _Connection is { State: HubConnectionState.Connected } connection ? connection : null;

    public async Task InitializeAsync()
    {
        if (_Started)
            return;
        _Started = true;

        _Connection = BuildConnection();
        if (viewAs is not null)
            viewAs.Changed += OnViewAsChanged;

        await LoadTrackedTasksAsync();
        _ = RetryStartAsync();
    }

    /// <summary>Hub connection and its subscriptions, with the current "View as" header (the options are frozen at construction).</summary>
    private HubConnection BuildConnection()
    {
        // "View as": the header of the viewed person, as on HTTP calls; the API then gives the hub that person's rights.
        var target = viewAs?.Target;
        var connection = new HubConnectionBuilder()
            .WithUrl(HubUrl(), options =>
            {
                options.AccessTokenProvider = tokenProvider.GetTokenAsync;
                ApplyViewAs(options, target);
            })
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)])
            .Build();

        connection.On<TaskDto>(HubMethods.TaskUpdated, OnTaskUpdated);
        connection.On<string>(HubMethods.InventoryChanged, id => InventoryChanged?.Invoke(id));
        connection.On(HubMethods.DatacentersChanged, () => DatacentersChanged?.Invoke());
        connection.On<string>(HubMethods.ArmingChanged, id => ArmingChanged?.Invoke(id));
        connection.On<JobDto>(HubMethods.JobUpdated, PublishJob);
        connection.On<HealthStatusDto>(HubMethods.HealthUpdated, status => HealthUpdated?.Invoke(status));
        connection.On(HubMethods.InfraStatusChanged, () => InfraStatusChanged?.Invoke());
        connection.On(HubMethods.RightsChanged, () => RightsChanged?.Invoke());
        connection.On(HubMethods.NotificationsChanged, () => NotificationsChanged?.Invoke());
        connection.On<LiveSampleDto>(HubMethods.LiveSample, sample => LiveSampleReceived?.Invoke(sample));
        // Setting changed elsewhere (other session, other person): read again right away, instead of waiting for the page to reload; a changed
        // application name redraws the sidebar and the tab title (AppIdentity.Changed).
        connection.On(HubMethods.SettingsChanged, ReloadSettingsAsync);
        connection.Reconnecting += _error => Notify();
        connection.Reconnected += async _connectionId =>
        {
            if (!ReferenceEquals(connection, _Connection))
                return;
            // Settings changed during the outage: read again too.
            await ReloadSettingsAsync();
            await LoadTrackedTasksAsync();
            await ResyncJobsAsync();
            await RaiseConnectedAsync();
            RaiseReconnected();
            // Rights changed during the outage: read again too (nothing is redrawn when they are the same).
            RightsChanged?.Invoke();
            await Notify();
        };
        connection.Closed += async _error =>
        {
            // Connection replaced (entering or leaving "View as"): the new one starts by itself.
            if (!ReferenceEquals(connection, _Connection))
                return;
            await Notify();
            // Connection lost (automatic reconnection exhausted): the ends pushed in the meantime are read again on return.
            _ = RetryStartAsync(reload: true);
        };
        return connection;
    }

    /// <summary>"View as" header of the connection: set for the viewed person, removed otherwise.</summary>
    internal static void ApplyViewAs(Microsoft.AspNetCore.Http.Connections.Client.HttpConnectionOptions options, string? target)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(target))
            options.Headers.Remove(ProxmoxApiClient.ViewAsHeader);
        else
            options.Headers[ProxmoxApiClient.ViewAsHeader] = target;
    }

    private void OnViewAsChanged() => _ = SwitchViewAsAsync();

    /// <summary>
    ///     Entering or leaving "View as": the connection is rebuilt with or without the header, so that live data and what the hub pushes
    ///     follow the rights of the viewed person; the pages make their subscriptions again on the new start (<see cref="Connected" />).
    /// </summary>
    private async Task SwitchViewAsAsync()
    {
        if (_Connection is not { } old)
            return;
        _Connection = BuildConnection();
        try
        {
            await old.DisposeAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning("Ancienne connexion SignalR mal fermée ({Message})", ex.Message);
        }

        await Notify();
        await RetryStartAsync(reload: true);
    }

    /// <summary>
    ///     Launches from this tab (counter): task, bulk action or job (the banner does not open for them,
    ///     <see cref="TaskTrayGroups.Collapsed" />).
    /// </summary>
    public int Launches { get; private set; }

    /// <summary>
    ///     Job started by this page: counted as a launch and broadcast right away, without waiting for the SignalR echo (the
    ///     same state received later is discarded).
    /// </summary>
    public void TrackJob(JobDto? job)
    {
        if (job is null)
            return;
        Launches++;
        PublishJob(job);
        StateChanged?.Invoke();
    }

    /// <summary>State of a job received, started here or read again: tracked if it is still running, broadcast to the pages unless it is an echo.</summary>
    private void PublishJob(JobDto job)
    {
        _RunningJobs.Note(job);
        if (!_Echoes.IsEcho(job))
            JobUpdated?.Invoke(job);
    }

    /// <summary>
    ///     Reconnection: the jobs seen running are read again. Their end pushed during the outage is lost, and a restarted API does not
    ///     push those it marks "stopped": without this, the page of a node stayed "Maintenance in progress".
    /// </summary>
    private async Task ResyncJobsAsync()
    {
        foreach (var id in _RunningJobs.Ids)
        {
            var response = await api.GetJobAsync(id);
            if (response.Data is { } job)
                PublishJob(job);
            else if (response.Error?.Code == ApiErrorCodes.NotFound)
                _RunningJobs.Forget(id);
        }
    }

    /// <summary>Task started by this page: visible in the banner without waiting for the SignalR echo.</summary>
    public void Track(TaskDto? task)
    {
        if (task is null)
            return;
        Launches++;
        TrackLaunched(task);
    }

    /// <summary>
    ///     Task started here: its state pushed by SignalR may have arrived before the launch response (echo discarded); the banner is still
    ///     notified of the launch, otherwise it only opened at the next change (the end of the task).
    /// </summary>
    private void TrackLaunched(TaskDto task)
    {
        if (!ApplyTask(task))
            StateChanged?.Invoke();
    }

    public void Dismiss(string upid)
    {
        lock (_Lock)
            _Tasks.RemoveAll(t => t.Upid == upid);
        StateChanged?.Invoke();
    }

    public void ClearFinished()
    {
        lock (_Lock)
            _Tasks.RemoveAll(t => t.IsFinished);
        StateChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (viewAs is not null)
            viewAs.Changed -= OnViewAsChanged;
        if (_Connection is not null)
            await _Connection.DisposeAsync();
    }

    private void OnTaskUpdated(TaskDto task) => ApplyTask(task);

    /// <summary>State of a task received or started here; false if it is discarded (echo, or "in progress" arrived after the end).</summary>
    private bool ApplyTask(TaskDto task)
    {
        lock (_Lock)
        {
            // "In progress" arrived after "ended" for the same task (launch response slower than the pushed end): ignored.
            if (TaskTrayGroups.IsStale(_Tasks.Find(t => t.Upid == task.Upid), task))
                return false;
        }

        // Same task, same state: echo (datacenter group then person who started it, or page tracking); a single toast.
        if (_Echoes.IsEcho(task))
            return false;
        lock (_Lock)
        {
            var index = _Tasks.FindIndex(t => t.Upid == task.Upid);
            if (index >= 0 && TaskTrayGroups.IsStale(_Tasks[index], task))
                return false;
            if (index >= 0)
                _Tasks[index] = task;
            else
                _Tasks.Insert(0, task);
            if (_Tasks.Count > _MaxTasks)
                _Tasks.RemoveRange(_MaxTasks, _Tasks.Count - _MaxTasks);
        }

        TaskUpdated?.Invoke(task);
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>
    ///     A start that fails is retried, except a refusal (403: "View as" not allowed, access removed): each attempt would be one more
    ///     refusal in the audit log. The connection starts again at the next "View as" change or when the page is reloaded.
    /// </summary>
    internal static bool RetriesAfter(Exception error) => error is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden };

    private async Task RetryStartAsync(bool reload = false)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (_Connection is { State: HubConnectionState.Disconnected })
        {
            try
            {
                await _Connection.StartAsync();
            }
            catch (Exception ex) when (ex is not ObjectDisposedException && !RetriesAfter(ex))
            {
                logger.LogWarning("Connexion SignalR refusée ({Message}), sans nouvel essai", ex.Message);
                await Notify();
                return;
            }
            catch (Exception ex) when (ex is not ObjectDisposedException)
            {
                logger.LogWarning("Connexion SignalR impossible ({Message}), nouvel essai dans {Delay}", ex.Message, delay);
                await Notify();
                await Task.Delay(delay);
                delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
                continue;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            // Connected: a reread that fails afterwards no longer passes for an impossible connection, and the pages resynchronize
            // anyway.
            try
            {
                await RaiseConnectedAsync();
                if (reload)
                {
                    await ReloadSettingsAsync();
                    await LoadTrackedTasksAsync();
                    await ResyncJobsAsync();
                }
            }
            catch (Exception ex) when (ex is not ObjectDisposedException)
            {
                logger.LogWarning(ex, "Reprise après la connexion SignalR incomplète");
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (reload)
                RaiseReconnected();
            await Notify();
            return;
        }
    }

    /// <summary>Each subscribed page resynchronizes, even if another one throws.</summary>
    private void RaiseReconnected()
    {
        foreach (var handler in Reconnected?.GetInvocationList().Cast<Action>() ?? [])
        {
            try
            {
                handler();
            }
            catch (Exception ex) when (ex is not ObjectDisposedException)
            {
                logger.LogWarning(ex, "Resynchronisation d'une page après reconnexion en échec");
            }
            catch (ObjectDisposedException)
            {
                // Page closed in the meantime.
            }
        }
    }

    private async Task LoadTrackedTasksAsync()
    {
        // Session without a role to follow tasks: nothing to ask (the API would refuse, and each loaded page would leave an access denied in the audit log).
        if (authentication is not null
            && !TaskTrayRules.FollowsTasks((await authentication.GetAuthenticationStateAsync()).User.FindAll(ClaimTypes.Role).Select(c => c.Value)))
            return;
        _MaxTasks = (int)Math.Max(1, await settings.GetIntegerAsync(TasksSettings.TrayMaxTasks));
        var recentMinutes = await settings.GetIntegerAsync(TasksSettings.TrayRecentMinutes);
        var response = await api.GetTrackedTasksAsync();
        if (!response.Success || response.Data is null)
            return;

        // On load: the tasks still running, and those finished recently (setting "taches.bandeau.recentes"); on
        // reconnection, the tasks already shown take their state as read again (end missed during the outage).
        var cutoff = (time ?? TimeProvider.System).GetUtcNow().AddMinutes(-recentMinutes);
        lock (_Lock)
        {
            var reloaded = TaskTrayGroups.Reload(_Tasks, response.Data, cutoff, _MaxTasks);
            _Tasks.Clear();
            _Tasks.AddRange(reloaded);
        }

        StateChanged?.Invoke();
    }

    /// <summary>Public settings read again from the API (a failed read falls back to the defaults, new attempt at the next need).</summary>
    private async Task ReloadSettingsAsync()
    {
        settings.Invalidate();
        try
        {
            await settings.GetValuesAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Paramètres publics pas relus après un changement");
        }
    }

    private async Task RaiseConnectedAsync()
    {
        if (Connected is not { } connected)
            return;
        try
        {
            await connected();
        }
        catch (Exception ex) when (ex is not ObjectDisposedException)
        {
            logger.LogDebug("Abonnements au direct pas repris ({Message})", ex.Message);
        }
    }

    private Task Notify()
    {
        StateChanged?.Invoke();
        return Task.CompletedTask;
    }

    private string HubUrl()
    {
        if (configuration["SignalR:HubUrl"] is { Length: > 0 } hubUrl)
            return hubUrl;
        var apiBase = ApiBase.Of(configuration);
        var root = apiBase.EndsWith("/api", StringComparison.OrdinalIgnoreCase) ? apiBase[..^4] : apiBase;
        return root + HubMethods.HubPath;
    }
}
