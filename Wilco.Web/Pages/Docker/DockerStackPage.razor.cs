using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Dialog;
using Wilco.Shared.Components.Layout;
using static Entities.Localization.Text;

namespace Wilco.Pages.Docker;

/// <summary>Page of a Docker stack: reading, tabs, files, logs and terminal, actions (the markup stays in DockerStackPage.razor).</summary>
public sealed partial class DockerStackPage
{
    private DockerConsoleWindow? _Console;

    /// <summary>Containers shown in the Summary (the rest: "+ N others · See all"), images listed in the facts.</summary>
    private const int ShortMax = 5;

    /// <summary>Side-by-side list: each Docker host and its last reading, read once (nothing is read again over SSH); the search.</summary>
    private List<(DockerHostDto Host, DockerHostReadDto? Read)> _SideHosts = [];
    private bool _SideLoaded;
    private string _SideSearch = "";

    /// <summary>Activity of the host VM (rrddata "hour"), read once per host; null: not read or unreadable (the card is not displayed).</summary>
    private IReadOnlyList<RrdPoint>? _Rrd;
    private (string, int)? _RrdHost;
    private bool _Refreshing;

    /// <summary>Hosts of the side-by-side list, the open host with its most recent reading (that of the page).</summary>
    private IEnumerable<(DockerHostDto Host, DockerHostReadDto? Read)> SideHosts =>
        _SideHosts.Select(h => h.Host.DatacenterId == DatacenterId && h.Host.VmId == VmId && _Read is not null ? (h.Host, _Read) : h);

    /// <summary>"‹ Docker": the Docker page, its filters restored (DockerReturnState), as the VM page goes back to the inventory.</summary>
    private void GoBack()
    {
        _Return.RequestRestore();
        _Navigation.NavigateTo("/docker");
    }

    private Task ShowContainersAsync() => SetTabAsync(DockerRules.TabContainers);

    private Task SelectTabAsync(string key) => SetTabAsync(key == SummaryKey ? "" : key);

    private const string SummaryKey = "summary";

    private static string TabKey(string tab) => tab.Length == 0 ? SummaryKey : tab;

    private static string TabIcon(string tab) => tab switch
    {
        "" => "bi-grid",
        DockerRules.TabContainers => DockerRules.ContainerIcon,
        DockerRules.TabCompose => "bi-file-earmark-code",
        DockerRules.TabEnv => "bi-key",
        DockerRules.TabLogs => DockerRules.LogsIcon,
        _ => DockerRules.TerminalIcon
    };

    /// <summary>Page tabs (DetailTabs): those allowed, the number of containers as a pill.</summary>
    private List<SheetTab> SheetTabs(DockerStackDto stack, int containers) =>
    [
        .. Tabs(stack).Select(t => new SheetTab(TabKey(t.Tab), t.Label, TabIcon(t.Tab),
            t.Tab == DockerRules.TabContainers ? containers.ToString(CultureInfo.CurrentCulture) : null))
    ];

    /// <summary>"CLI equivalent" of the "⋯" menu: the docker compose commands wilco runs for this stack.</summary>
    private static IReadOnlyList<(string Command, string Explanation)> CliCommands(DockerStackDto stack) =>
    [
        ($"{DockerCommands.ComposeFor(stack)} ps", T("Conteneurs de la pile")),
        .. new[] { DockerAction.Start, DockerAction.Stop, DockerAction.Restart, DockerAction.Update }
            .Select(a => (DockerCommands.StackAction(stack, a).Script, DockerRules.ActionLabel(a))),
        (DockerCommands.Logs(DockerTargetKind.Stack, stack.Name, 100, stack).Script, T("Journaux en direct"))
    ];

    private static string Rate(double bytesPerSecond) => DisplayFormat.Bytes((long)bytesPerSecond) + "/s";

    /// <summary>Refresh: the stack read again over SSH, its previous images and the host activity.</summary>
    private async Task RefreshAsync()
    {
        _Refreshing = true;
        try
        {
            await ReadAsync();
            await LoadPreviousAsync();
            _RrdHost = null;
            await LoadRrdAsync();
        }
        finally
        {
            _Refreshing = false;
        }
    }

    /// <summary>Delete ("⋯" menu): the confirmation by name and the job of DockerActionRunner, like the menu of a line.</summary>
    private async Task RemoveAsync()
    {
        if (_Host is { } host && StackDto is { } stack)
            await _Docker.RunAsync(host, DockerTargetKind.Stack, Stack, DockerAction.Remove, stack.Total == 0);
    }

    /// <summary>Stacks of all hosts for the side-by-side list: their last reading, a few hosts at a time (Docker setting), once per
    /// visit.</summary>
    private async Task LoadSideAsync()
    {
        if (_SideLoaded)
            return;
        _SideLoaded = true;
        if ((await _Api.GetDockerAsync()).Data is not { } overview || overview.Hosts.Count < 1)
            return;
        using var gate = new SemaphoreSlim((int)Math.Max(1, await _Settings.GetIntegerAsync(Entities.Settings.DockerSettings.Parallel)));
        var reads = await Task.WhenAll(overview.Hosts.Select(async h =>
        {
            await gate.WaitAsync();
            try
            {
                return (h, (await _Api.ReadDockerHostAsync(h.DatacenterId, h.VmId, refresh: false)).Data);
            }
            finally
            {
                gate.Release();
            }
        }));
        _SideHosts = [.. reads];
        StateHasChanged();
    }

    /// <summary>Activity of the host VM for the Summary: one rrddata reading per host, redone by "Refresh".</summary>
    private async Task LoadRrdAsync()
    {
        if (_Host is not { } host || _RrdHost == (host.DatacenterId, host.VmId))
            return;
        _RrdHost = (host.DatacenterId, host.VmId);
        var response = await _Api.GetGuestRrdAsync(host.DatacenterId, host.VmId, "hour");
        if (_RrdHost is { } asked && asked != (host.DatacenterId, host.VmId))
            return;
        _Rrd = response.Success ? response.Data : null;
        StateHasChanged();
    }

    private Task OpenLogsAsync(string name) => _Console is { } c && _Host is { } h ? c.OpenAsync(h, DockerTargetKind.Container, name, false) : Task.CompletedTask;

    private Task OpenTerminalAsync(string name) => _Console is { } c && _Host is { } h ? c.OpenAsync(h, DockerTargetKind.Container, name, true) : Task.CompletedTask;

    private static IReadOnlyList<SelectOption<string>> TargetOptions(bool terminal, IEnumerable<DockerContainerDto> choices) =>
        [.. terminal ? [] : new[] { new SelectOption<string>("", T("Toute la pile")) }, .. choices.Select(c => new SelectOption<string>(c.Name, c.Name))];

    /// <summary>Big power buttons (first group, like the VM page); their forced variants are in "⋯".</summary>
    private static readonly IReadOnlyList<DockerAction> _MainPower = [DockerAction.Start, DockerAction.Stop, DockerAction.Restart];

    private static readonly IReadOnlyList<DockerAction> _MenuPower = [DockerAction.Kill, DockerAction.ForceRestart];

    private DockerHostDto? _Host;
    private DockerHostReadDto? _Read;
    private ErrorDetail? _Error;
    /// <summary>Stack of the address absent from the host (read, without reading error): "Page not found", like an unknown host or VM.</summary>
    private bool _StackUnknown;
    private bool IsNotFound => _StackUnknown || (_Error is { Code: ApiErrorCodes.NotFound } && _Host is null);
    private DockerStackFilesDto? _Files;

    /// <summary>Time of reading (or writing) of the files of <see cref="_Files" />: that of the compared text, not that of the stack
    /// list.</summary>
    private DateTimeOffset? _FilesReadAt;
    private ErrorDetail? _FilesError;
    private ErrorDetail? _SaveError;
    private string _Compose = "";
    private string _Env = "";
    private bool _EnvShown;
    private string _Tab = "";
    private string _Pick = "";
    private OperationTarget? _Target;
    private OperationTargetCard? _TargetCard;
    private DockerTerminalView? _View;
    private bool _Ready;
    private bool _Saving;
    private bool _Busy;
    private bool _PendingStart;
    private (string, int, string) _Loaded;
    private DatacenterDto? _Datacenter;

    [Parameter]
    public string DatacenterId { get; set; } = "";

    /// <summary>Address by name: "/docker/labo/101" leads to the same host as the technical identifier.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        DatacenterId = await _Routes.DatacenterIdAsync(DatacenterId);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    [Parameter]
    public int VmId { get; set; }

    [Parameter]
    public string Stack { get; set; } = "";

    /// <summary>Open tab ("env", "journaux", "terminal"); absent: summary.</summary>
    [SupplyParameterFromQuery(Name = "tab")]
    public string? Onglet { get; set; }

    private bool CanPower => !_Access.IsViewingAs && _Host is { } host && _Access.HoldsOnGuest(Capabilities.VmPower, host.DatacenterId, host.VmId, host.Pool);

    private bool CanConfigure => !_Access.IsViewingAs && _Host is { } host && _Access.HoldsOnGuest(Capabilities.VmConfig, host.DatacenterId, host.VmId, host.Pool);

    private bool CanConsole => _Host is { } host && _Access.HoldsOnGuest(Capabilities.VmConsole, host.DatacenterId, host.VmId, host.Pool);

    /// <summary>Terminal (docker exec) and file editing: "VM command".</summary>
    private bool CanCommand => _Host is { } host && _Access.HoldsOnGuest(Capabilities.VmCommand, host.DatacenterId, host.VmId, host.Pool);

    private DockerStackDto? StackDto => _Read?.Stacks.FirstOrDefault(s => s.Name == Stack);

    private List<DockerContainerDto> Containers => [.. (_Read?.Containers ?? []).Where(c => c.Stack == Stack).OrderBy(c => c.Name, StringComparer.Ordinal)];

    private bool Changed => _Files is not null && (_Compose != _Files.Compose || _Env != _Files.Env);

    // "Save and apply" and "compose changed".
    private DockerAppliedDto? _Applied;
    private DockerPreviousDto? _Previous;
    private bool _ShowDiff;
    private bool _Applying;

    /// <summary>"Restore the applied one" requested, not confirmed yet: the bottom bar asks the question.</summary>
    private bool _ConfirmRestore;
    private JobDto? _ApplyJob;
    private JobDto? _ApplyEnd;

    /// <summary>Apply in progress: the call, then the job until it ends.</summary>
    private bool Applying => _Applying || (_ApplyJob is not null && _ApplyEnd is null);

    private bool Busy => _Saving || Applying;

    /// <summary>Changed lines in the open tab ("1 line modified" under the editor).</summary>
    private int ChangedLines => _Files is null ? 0
        : _Tab == DockerRules.TabCompose ? DockerComposeRules.ChangedLines(_Files.Compose, _Compose) : DockerComposeRules.ChangedLines(_Files.Env, _Env);

    private IReadOnlyList<string> ApplyDoneLines =>
        [T("Vérifié par docker compose config"), T("{0} enregistré sur {1}", StackDto?.ComposeFile ?? "compose.yaml", _Host?.VmName ?? "")];

    /// <summary>"compose changed" banner: since when, by whom; both cases (SSH, saved without applying) in one sentence.</summary>
    private string DriftText => _Applied is { AppliedAt: { } at } applied
        ? applied.AppliedBy.Length > 0
            ? T("Différent de celui appliqué le {0} ({1}) : modifié par SSH, ou enregistré sans être appliqué.", DisplayFormat.DayAt(at), Sidebar.DisplayName(applied.AppliedBy))
            : T("Différent de celui lu le {0} : modifié par SSH, ou enregistré sans être appliqué.", DisplayFormat.DayAt(at))
        : T("Différent de celui appliqué : modifié par SSH, ou enregistré sans être appliqué.");

    private static string DiffCss(DiffKind kind) => kind switch { DiffKind.Removed => "dkc-del", DiffKind.Added => "dkc-add", _ => "dkc-ctx" };

    private static string DiffMark(DiffKind kind) => kind switch { DiffKind.Removed => "-", DiffKind.Added => "+", _ => " " };

    private static string Seconds(JobDto job) =>
        ((int)Math.Max(0, ((job.EndedAt ?? DateTimeOffset.UtcNow) - job.StartedAt).TotalSeconds)).ToString(CultureInfo.CurrentCulture);

    /// <summary>"Show the difference": the applied compose (kept by the API) against the host's one, read when the tab opens.</summary>
    private async Task ToggleDiffAsync()
    {
        _ConfirmRestore = false;
        if (_ShowDiff)
        {
            _ShowDiff = false;
            return;
        }

        var page = Page;
        if (_Tab != DockerRules.TabCompose)
            await SetTabAsync(DockerRules.TabCompose);
        if (page != Page)
            return;
        if (_Applied is null)
        {
            var applied = (await _Api.GetDockerAppliedAsync(DatacenterId, VmId, Stack)).Data;
            if (page != Page)
                return;
            _Applied = applied;
        }
        _ShowDiff = _Applied is { Compose.Length: > 0 } && _Files is not null;
    }

    /// <summary>
    ///     "Save and apply", "Restore the applied one", "Apply the host's one": a single window (this page, target and arming
    ///     at the bottom); a Docker refusal stays under the editor (nothing is saved or applied), otherwise the job is followed under the editor.
    /// </summary>
    private async Task ApplyAsync(string compose)
    {
        if (_Applying)
            return;

        (_Applying, _SaveError, _ApplyJob, _ApplyEnd, _ConfirmRestore) = (true, null, null, null, false);
        var env = _Env;
        var (page, label) = (Page, T("Appliquer {0}", Stack));
        var job = await _Runner.RunClientInFormAsync(
            () => _Api.ApplyDockerFilesAsync(DatacenterId, VmId, Stack, new DockerStackFilesRequest { Compose = compose, Env = env }),
            label, null, error => Refused(page, label, error));
        if (page != Page)
            return;
        _Applying = false;
        if (job is null)
            return;
        _ApplyJob = job;
        _ShowDiff = false;
        // What the API wrote: Unix line endings, one line ending at the end.
        if (_Files is { } files)
        {
            SetFiles(files with { Compose = DockerComposeRules.UnixText(compose), Env = DockerComposeRules.UnixText(env) });
        }
    }

    /// <summary>Stack shown by the page; compared after each answer: that of a stack left since never lands on this one.</summary>
    private (string, int, string) Page => (DatacenterId, VmId, Stack);

    /// <summary>Refusal of a save: under the editor of its own stack, or a toast once the page shows another one.</summary>
    private void Refused((string, int, string) page, string label, ErrorDetail? error)
    {
        if (page == Page)
            _SaveError = error ?? ErrorDetail.FromMessage("?");
        else
            _Toasts.ShowError(error, label);
    }

    private Task OnApplyFinishedAsync(JobDto job)
    {
        _ApplyEnd = job;
        _Applied = null;
        return Task.CompletedTask;
    }

    private ArmingPhase _Phase = ArmingPhase.Loading;
    private bool _Arming;

    /// <summary>Editable text: armed (or test) datacenter, outside "view as".</summary>
    // Edit compose.yaml and .env: root in the guest, "VM command" in addition; otherwise read-only.
    private bool Editable => _Phase is (ArmingPhase.None or ArmingPhase.Armed) && !_Access.IsViewingAs && CanCommand;

    /// <summary>"Confirm: edit": arms with the entered code; the text becomes editable.</summary>
    private async Task ArmAsync()
    {
        if (_TargetCard is null)
            return;
        _Arming = true;
        await _TargetCard.ArmAsync();
        _Arming = false;
    }

    private string HostUrl => DockerRules.HostUrl(DatacenterId, VmId);

    /// <summary>Allowed tabs: the files with the "Configuration" function (the .env may carry secrets), logs and terminal with "Console".</summary>
    private IEnumerable<(string Tab, string Label)> Tabs(DockerStackDto stack)
    {
        yield return ("", T("Résumé"));
        yield return (DockerRules.TabContainers, T("Conteneurs"));
        if (CanConfigure && stack.Editable)
        {
            yield return (DockerRules.TabCompose, stack.ComposeFile);
            yield return (DockerRules.TabEnv, ".env");
        }

        if (CanConsole)
        {
            yield return (DockerRules.TabLogs, T("Journaux"));
            if (CanCommand)
                yield return (DockerRules.TabTerminal, T("Terminal"));
        }
    }

    private static string Tone(DockerStackState state) => DockerRules.StackTone(state);

    protected override void OnInitialized() => _Hub.JobUpdated += OnJobUpdated;

    protected override async Task OnParametersSetAsync()
    {
        if (!RendererInfo.IsInteractive || _Loaded == (DatacenterId, VmId, Stack))
            return;
        _Loaded = (DatacenterId, VmId, Stack);
        _Tab = Onglet is DockerRules.TabContainers or DockerRules.TabCompose or DockerRules.TabEnv or DockerRules.TabLogs or DockerRules.TabTerminal ? Onglet : "";
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        // Other stack of the same host (side-by-side list): the host and its reading stay displayed, nothing flickers; another
        // host already read for the list is displayed at once, read again afterwards.
        var sameHost = _Error is null && _Host is { } shown && shown.DatacenterId == DatacenterId && shown.VmId == VmId && _Read is not null;
        // Stack A then stack B (side-by-side list) during the readings: A's late responses do not land on B's page.
        var page = (DatacenterId, VmId, Stack);
        // .env values masked again for each stack: never in clear right away on the next stack.
        (_Error, _Files, _FilesError, _SaveError, _Previous, _StackUnknown, _EnvShown, _FilesReadAt) = (null, null, null, null, null, false, false, null);
        (_Applied, _ShowDiff, _ApplyJob, _ApplyEnd, _ConfirmRestore) = (null, false, null, null, false);
        (_Saving, _Applying, _Compose, _Env) = (false, false, "", "");
        if (!sameHost)
        {
            var known = _SideHosts.FirstOrDefault(h => h.Host.DatacenterId == DatacenterId && h.Host.VmId == VmId);
            (_Host, _Read, _Datacenter) = (known.Host, known.Read is { Error: null } ? known.Read : null, null);
            var response = await _Api.GetDockerHostAsync(DatacenterId, VmId);
            if (page != (DatacenterId, VmId, Stack))
                return;
            (_Error, _Host) = (response.Error, response.Data);
        }

        if (_Host is not { } host)
            return;
        if (!sameHost)
        {
            _Ui.SetGuestName(host.DatacenterId, host.VmId, host.VmName);
            var datacenter = (await _Api.GetDatacenterAsync(host.DatacenterId)).Data;
            if (page != (DatacenterId, VmId, Stack))
                return;
            _Datacenter = datacenter;
            await ReadAsync(false);
            if (page != (DatacenterId, VmId, Stack))
                return;
        }

        // Stack absent from the last reading: read once again over SSH (it may have just been created), then "Page not found" if it is still missing.
        if (StackDto is null && _Read is { Error: null })
            await ReadAsync();
        if (page != Page)
            return;
        if (_Read is { Error: null } && StackDto is null)
        {
            _StackUnknown = true;
            return;
        }

        _Target = new OperationTarget(new DatacenterRef(host.DatacenterId, host.DatacenterName, host.Protection), $"{host.VmName} · {Stack}", Passkey: PasskeyPlan.ForTool(ToolIds.ComposeApply));
        _ = InvokeAsync(LoadSideAsync);
        await LoadPreviousAsync();
        if (page != Page)
            return;
        if (StackDto is { ComposeChanged: true } && CanConfigure)
        {
            var applied = (await _Api.GetDockerAppliedAsync(DatacenterId, VmId, Stack)).Data;
            if (page != (DatacenterId, VmId, Stack))
                return;
            _Applied = applied;
        }
        // Tab requested but not allowed (files without a known folder, no console): the first allowed one.
        if (StackDto is { } stack && Tabs(stack).All(t => t.Tab != _Tab))
            _Tab = Tabs(stack).Select(t => t.Tab).FirstOrDefault() ?? "";
        await EnterTabAsync();
    }

    /// <summary>Stack: the last background reading on opening, read again over SSH afterwards (after an action).</summary>
    private async Task ReadAsync(bool refresh = true)
    {
        var host = (DatacenterId, VmId);
        var response = await _Api.ReadDockerHostAsync(DatacenterId, VmId, refresh);
        // Page moved to another host during the reading: the old one's reading does not land there.
        if (host != (DatacenterId, VmId))
            return;
        _Read = response.Data ?? new DockerHostReadDto { DatacenterId = DatacenterId, VmId = VmId, Error = response.Error?.Message ?? "?" };
    }

    private async Task SetTabAsync(string tab)
    {
        if (_Tab == tab)
            return;
        if (_View is not null)
            await _View.StopAsync();
        _Tab = tab;
        _Navigation.NavigateTo(DockerRules.StackUrl(DatacenterId, VmId, Stack, tab), new NavigationOptions { ReplaceHistoryEntry = true });
        await EnterTabAsync();
    }

    /// <summary>Files read once; logs of the whole stack, or terminal of the first running container, opened at the next render.</summary>
    private async Task EnterTabAsync()
    {
        // No allowed tab: nothing to read (no files without "Configuration", no logs without "Console").
        if (StackDto is not { } stack || Tabs(stack).All(t => t.Tab != _Tab))
            return;
        var page = Page;
        if (_Tab == DockerRules.TabContainers)
            return;
        if (_Tab == "")
        {
            _ = InvokeAsync(LoadRrdAsync);
            // Summary: the compose feeds the volumes and networks of "Resources"; same reading and same cache (_Files) as the Compose tab.
            // An error is not kept: the card does without these lines, the Compose tab will retry.
            if (CanConfigure && _Files is null && stack.Editable
                && (await _Api.GetDockerFilesAsync(DatacenterId, VmId, Stack)).Data is { } summaryFiles && page == Page)
                SetFiles(summaryFiles);
            return;
        }

        if (_Tab is DockerRules.TabCompose or DockerRules.TabEnv)
        {
            if (CanConfigure && _Files is null && _FilesError is null && stack.Editable)
            {
                var response = await _Api.GetDockerFilesAsync(DatacenterId, VmId, Stack);
                if (page != Page)
                    return;
                _FilesError = response.Error;
                if (response.Data is { } files)
                    SetFiles(files);
            }

            return;
        }

        _Pick = _Tab == DockerRules.TabTerminal ? Containers.FirstOrDefault(c => c.IsRunning)?.Name ?? "" : "";
        _PendingStart = _Tab == DockerRules.TabLogs || _Pick.Length > 0;
    }

    private string _Revealed = "";

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var key = $"{DatacenterId}/{VmId}/{Stack}";
        if (_SideHosts.Count > 0 && key != _Revealed)
        {
            _Revealed = key;
            try
            {
                await using var module = await _Js.InvokeAsync<IJSObjectReference>("import", "./js/docker-side.js");
                await module.InvokeVoidAsync("reveal");
            }
            catch (JSException) { }
            catch (InvalidOperationException) { }
            catch (JSDisconnectedException) { }
        }
        if (!_PendingStart || _View is null || _Host is not { } host)
            return;
        _PendingStart = false;
        if (_Tab == DockerRules.TabTerminal)
            await _View.StartAsync(host, DockerTargetKind.Container, _Pick, true);
        else
            await _View.StartAsync(host, _Pick.Length == 0 ? DockerTargetKind.Stack : DockerTargetKind.Container, _Pick.Length == 0 ? Stack : _Pick, false);
    }

    private async Task OnPickAsync(string pick)
    {
        _Pick = pick;
        if (_View is not null)
            await _View.StopAsync();
        _PendingStart = _Tab == DockerRules.TabLogs || _Pick.Length > 0;
    }

    /// <summary>Images from before the last update: the "Roll back to the previous version" button only exists if there are any.</summary>
    private async Task LoadPreviousAsync()
    {
        var page = Page;
        var previous = CanConfigure ? (await _Api.GetDockerPreviousAsync(DatacenterId, VmId, Stack)).Data : null;
        if (page == Page)
            _Previous = previous;
    }

    private async Task RevertAsync(DockerPreviousDto previous)
    {
        if (_Host is not { } host)
            return;
        _Busy = true;
        try
        {
            await _Docker.RevertAsync(host, Stack, previous);
        }
        finally
        {
            _Busy = false;
        }
    }

    private async Task RunAsync(DockerAction action)
    {
        if (_Host is not { } host)
            return;
        _Busy = true;
        try
        {
            await _Docker.RunAsync(host, DockerTargetKind.Stack, Stack, action);
        }
        finally
        {
            _Busy = false;
        }
    }

    /// <summary>Files just read or written: the editor picks them up, the time of the text is noted.</summary>
    private void SetFiles(DockerStackFilesDto files)
    {
        (_Files, _Compose, _Env, _FilesReadAt) = (files, files.Compose, files.Env, DateTimeOffset.Now);
    }

    private void Reset()
    {
        if (_Files is { } files)
            (_Compose, _Env, _SaveError) = (files.Compose, files.Env, null);
    }

    /// <summary>Save: a single window (this page, target and arming at the bottom); a Compose refusal stays under the editor.</summary>
    private async Task SaveAsync()
    {
        if (_Saving)
            return;

        _Saving = true;
        _SaveError = null;
        var (page, label) = (Page, T("Enregistrer {0}", Stack));
        var saved = await _Runner.RunClientInFormAsync(
            () => _Api.SaveDockerFilesAsync(DatacenterId, VmId, Stack, new DockerStackFilesRequest { Compose = _Compose, Env = _Env }),
            label, Messages.Docker_FilesSaved, error => Refused(page, label, error));
        if (page != Page)
            return;
        _Saving = false;
        if (saved is not null)
            SetFiles(saved);
        if (_TargetCard is not null && saved is not null)
            await _TargetCard.ResetAsync();
        // Saved without being applied: the stack read again shows "compose changed".
        if (saved is not null)
        {
            await ReadAsync();
            if (page == Page && StackDto is { ComposeChanged: true })
            {
                var applied = (await _Api.GetDockerAppliedAsync(DatacenterId, VmId, Stack)).Data;
                if (page == Page)
                    _Applied = applied;
            }
        }
    }

    /// <summary>End of a Docker action on this host: the stack is read again.</summary>
    private void OnJobUpdated(JobDto job)
    {
        if (DockerViewRules.RereadsHost(job, HostUrl))
            _ = InvokeAsync(async () =>
            {
                await ReadAsync();
                await LoadPreviousAsync();
                StateHasChanged();
            });
    }

    public void Dispose() => _Hub.JobUpdated -= OnJobUpdated;
}
