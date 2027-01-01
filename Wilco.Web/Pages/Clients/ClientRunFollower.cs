using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Wilco.Services;

namespace Wilco.Pages.Clients;

/// <summary>
///     Follow-up of a task launched for a client (Operations tab): the task and its log reread as long as it runs ("Refresh of a
///     Semaphore task log" setting), then <see cref="OnFinished" /> only once when it ends. Base of the live follow-up; the page can be
///     left, the follow-up resumes on return.
/// </summary>
public abstract class ClientRunFollower : ComponentBase, IDisposable
{
    private Timer? _Timer;
    private bool _Loading;
    private bool _Notified;
    private bool _SeenRunning;
    private (string Code, long RunId) _Shown;
    private bool _Disposed;

    // A replaced read (another task displayed in the meantime, component disposed) paints nothing and notifies nobody.
    private readonly RequestSequence _Reads = new();

    [Inject]
    private IProxmoxApiClient Api { get; set; } = null!;

    [Inject]
    private PublicSettingsState Settings { get; set; } = null!;

    [Parameter, EditorRequired]
    public string Code { get; set; } = "";

    [Parameter, EditorRequired]
    public long RunId { get; set; }

    /// <summary>The task has just finished (only once): the page is reread.</summary>
    [Parameter]
    public EventCallback<ClientRunDto> OnFinished { get; set; }

    /// <summary>
    ///     Does a task already finished at the first read notify too? No for a consulted history (the page has just been read);
    ///     yes for the task that has just been launched, whose end decides what comes next.
    /// </summary>
    [Parameter]
    public bool AnnounceAlreadyFinished { get; set; } = true;

    /// <summary>Last read of the task and its log.</summary>
    protected ClientRunDetailDto? Detail { get; private set; }

    protected ErrorDetail? Error { get; private set; }

    protected IProxmoxApiClient ApiClient => Api;

    protected override async Task OnParametersSetAsync()
    {
        // The code counts too: the task of another client can carry the same number.
        if (_Shown == (Code, RunId) && Detail is not null)
            return;
        _Shown = (Code, RunId);
        Detail = null;
        _Notified = false;
        _SeenRunning = false;
        var shown = _Shown;
        await ReloadAsync();
        var seconds = await Settings.GetIntegerAsync(ConnectorsSettings.SemaphoreRefreshSeconds);
        if (shown != _Shown)
            return;
        StartTimer(TimeSpan.FromSeconds(Math.Max(1, seconds)));
    }

    protected async Task ReloadAsync()
    {
        var read = _Reads.Next();
        var (code, runId) = (Code, RunId);
        _Loading = true;
        try
        {
            var response = await Api.GetClientRunAsync(code, runId);
            if (!_Reads.IsCurrent(read) || runId != RunId || code != Code)
                return;
            Error = response.Error;
            if (response.Data is { } detail)
            {
                Detail = detail;
                if (!detail.Run.IsFinished)
                    _SeenRunning = true;
                else
                {
                    StopTimer();
                    if (!_Notified)
                    {
                        _Notified = true;
                        if (_SeenRunning || AnnounceAlreadyFinished)
                            await OnFinished.InvokeAsync(detail.Run);
                    }
                }
            }
        }
        finally
        {
            if (_Reads.IsCurrent(read))
                _Loading = false;
        }

        StateHasChanged();
    }

    private void StartTimer(TimeSpan interval)
    {
        StopTimer();
        if (_Disposed || Detail?.Run.IsFinished == true)
            return;
        // One reread at a time for the same task: a tick during a read in progress is skipped.
        _Timer = new Timer(_ => _ = _Disposed ? Task.CompletedTask : InvokeAsync(() => _Loading ? Task.CompletedTask : ReloadAsync()), null, interval, interval);
    }

    private void StopTimer()
    {
        _Timer?.Dispose();
        _Timer = null;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
            return;
        _Disposed = true;
        _Reads.Next();
        StopTimer();
    }
}
