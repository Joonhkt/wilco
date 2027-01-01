using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Clients;

/// <summary>Page of a client: state, reads, restarts and actions; the markup and its two fragments stay in ClientDetail.razor.</summary>
public sealed partial class ClientDetail
{
    /// <summary>"Explain" of a stopped VM of the banner: the alert, VM name and client code masked, known actions offered.</summary>
    private AiExplainRequest ClientExplain(ClientBannerLine line) =>
        AiSolutionRules.ForClientVm(line.Label, _Detail?.Alerts.FirstOrDefault(a => a.VmId == line.VmId)?.Subject, _Detail?.Client.Code ?? "");

    /// <summary>Default tab (address without "tab"): the summary.</summary>
    private const string SynthesisTab = "synthese";

    private string? _ShownCode;
    private ClientDetailDto? _Detail;
    private int _LoadSequence;
    private ErrorDetail? _Error;

    /// <summary>Client checks read in the background by the API; reread every few seconds as long as a read or a check is running.</summary>
    private ClientChecksDto? _Checks;

    private bool _Checking;
    private readonly CtsSlot _ChecksPolling = new();
    private bool _ChecksPollingOn;

    // Restart launched from here ("Restart the application", "Restart the VPN"): when it ends, its result and the checks reread.
    private (ClientActionKind Action, ClientRunDto Run)? _Relaunch;
    private readonly CtsSlot _Leaving = new();
    private static readonly TimeSpan _ChecksPollInterval = TimeSpan.FromSeconds(3);
    private const int ChecksMaxPolls = 100;
    private bool _Loading;
    private bool _Busy;
    private bool _CanUseLabo;
    private DropdownMenu? _More;
    private bool _StopOpen;
    private AccessMenu _AccessMenu;
    private ClientOperationDialog? _UpdateDialog;
    private TaskLogDialog? _LogDialog;
    private ClientBilanDialog? _BilanDialog;

    private async Task ShowBilanAsync()
    {
        if (_BilanDialog is not null)
            await _BilanDialog.ShowAsync();
    }

    /// <summary>Lock reread at the pace of the task log as long as an operation lasts; its end rereads the page.</summary>
    private Timer? _LockTimer;

    /// <summary>Tasks launched from this page: their end rereads the page (VM state).</summary>
    private readonly HashSet<string> _Launched = new(StringComparer.Ordinal);
    private readonly CtsSlot _LockDebounce = new();
    private bool _Disposed;

    private enum AccessMenu
    {
        None,
        Guacamole,
        Rdp
    }

    [Parameter]
    public string Code { get; set; } = "";

    [SupplyParameterFromQuery(Name = "tab")]
    public string? Tab { get; set; }

    /// <summary>
    ///     Tabs: the summary, the checks and the network (whole client), the operations (catalogue, launched tasks,
    ///     destruction) for whoever can operate, update or destroy the client, and the history.
    /// </summary>
    private IEnumerable<(string Key, string Label, string Icon)> Tabs(ClientDetailDto detail)
    {
        yield return (SynthesisTab, T("Synthèse"), "bi-grid");
        if (!detail.Partial)
        {
            yield return ("controles", T("Contrôles"), "bi-shield-check");
            yield return ("network", T("Réseau"), "bi-building");
            // Probe reading: integrations or seeing clients; writing remains reserved to integrations (ProbesPanel).
            if (_CanProbes)
                yield return ("sondes", T("Sondes"), "bi-activity");
        }

        if (detail.CanOperate || detail.CanRunOperations || detail.CanDestroy)
            yield return ("operations", T("Opérations"), "bi-play");
        yield return ("history", T("Historique"), "bi-clock-history");
    }

    private string CurrentTab(ClientDetailDto detail) => Tabs(detail).Any(t => t.Key == Tab) ? Tab! : SynthesisTab;

    private bool HasActions(ClientDetailDto d) =>
        d.CanRelaunchApp || (d.CanLevel2 && d.Vms.Count > 0) || (d.CanLevel2 && d.UpdateOperation is not null) || _Checks is { CanCheck: true };

    private string ActionTitle(bool locked, string help) =>
        _Access.IsViewingAs ? T("Lecture seule (voir comme)") : locked ? T("Client verrouillé par l'opération en cours") : help;

    /// <summary>Main VM of the quick access: that of the application (Application role), otherwise the first.</summary>
    private static ClientVmDto? MainVm(IReadOnlyList<ClientVmDto> vms) => vms.FirstOrDefault(v => v.Role == ClientRules.ApplicationRole) ?? (vms.Count > 0 ? vms[0] : null);

    internal static string VmIcon(ClientVmDto vm) => vm.Role switch
    {
        ClientOperatorRules.DatabaseRole or ClientOperatorRules.PostgresRole => "bi-database",
        ClientRules.WebRole => "bi-globe2",
        _ => "bi-pc-display"
    };

    private static string VersionLine(ClientVersionDto? version) => version switch
    {
        { UpdateAvailable: true, Installed: { } installed, Latest: { } latest } => $"{installed} → {latest}",
        { Installed: { } installed } => installed,
        _ => T("version inconnue")
    };

    private void ToggleAccess(AccessMenu menu) => _AccessMenu = _AccessMenu == menu ? AccessMenu.None : menu;

    [CascadingParameter]
    private Task<AuthenticationState>? AuthState { get; set; }

    private bool _CanProbes;

    protected override async Task OnParametersSetAsync()
    {
        var authUser = AuthState is null ? null : (await AuthState).User;
        _CanProbes = authUser is not null && UserRoles.AnyOf(authUser, UserRoles.ReadProbes);
        // /clients/sondes (guessed address): the probes are in a client's page; back to the client list rather than "not found".
        if (string.Equals(Code, "sondes", StringComparison.OrdinalIgnoreCase))
        {
            _Navigation.NavigateTo("/clients", replace: true);
            return;
        }

        // Code typed in uppercase (/clients/ACME): codes are lowercase, the address is corrected rather than "not found".
        var relative = _Navigation.ToBaseRelativePath(_Navigation.Uri);
        var suffixAt = relative.IndexOfAny(['?', '#']);
        if (ClientRules.LowercaseCodeTarget(Code, suffixAt < 0 ? "" : relative[suffixAt..]) is { } lowercase)
        {
            _Navigation.NavigateTo(lowercase, replace: true);
            return;
        }

        await _Access.EnsureLoadedAsync();
        _CanUseLabo = _Access.Has(Capabilities.LaboUse);
        // Prerender (F5, typed address): the page and the spinner of each part right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        // Switching from one page to another (palette, link of an alert: the page is reused): nothing of the old client remains displayed
        // (its checks, its last restart), even when the new one cannot be read.
        if (_ShownCode is not null && _ShownCode != Code)
        {
            (_Detail, _Checks, _Relaunch, _StopOpen, _AccessMenu) = (null, null, null, false, AccessMenu.None);
            _More?.Close();
            _Launched.Clear();
            _ChecksPolling.Cancel();
            _ChecksPollingOn = false;
        }

        _ShownCode = Code;
        if (_Detail?.Client.Code != Code)
            await LoadAsync();
    }

    protected override void OnInitialized() => _Hub.TaskUpdated += OnTaskUpdated;

    private async Task LoadAsync()
    {
        _Loading = true;
        StateHasChanged();
        // Two crossed rereads: only the last one requested is displayed (an older answer does not overwrite the more recent one).
        var read = ++_LoadSequence;
        var response = await _Api.GetClientAsync(Code);
        if (read != _LoadSequence)
            return;
        _Loading = false;
        _Error = response.Error;
        var hadLock = _Detail?.Lock is not null;
        _Detail = response.Data ?? (_Error is null ? _Detail : null);
        if (_Detail is not null)
            _Ui.SetClientName(_Detail.Client.Code, _Detail.Client.Name);
        StateHasChanged();
        UpdateLockTimer();
        // The end of the restart may have been seen elsewhere (Operations tab): the page reread without a lock says so, the result is announced
        // here.
        if (hadLock && _Detail is { Lock: null } && _Relaunch is { } finished)
        {
            _Relaunch = null;
            _ = InvokeAsync(() => FollowRelaunchAsync(finished.Action, finished.Run));
        }

        if (_Detail is { Partial: false })
            await LoadChecksAsync();
    }

    /// <summary>Client checks (in-memory read on the API side); not read yet or check in progress: reread in the background.</summary>
    private async Task LoadChecksAsync()
    {
        var code = Code;
        var response = await _Api.GetClientChecksAsync(code);
        // Another page displayed during the read: its checks do not get mixed with those of the new one.
        if (code != Code)
            return;
        if (response.Data is not null)
            _Checks = response.Data;
        StateHasChanged();
        if (_Checks is { Pending: true } or { Running: true })
            StartChecksPolling();
    }

    private void StartChecksPolling()
    {
        if (_ChecksPollingOn)
            return;
        _ChecksPollingOn = true;
        var polling = _ChecksPolling.Renew();
        var code = Code;
        _ = InvokeAsync(async () =>
        {
            try
            {
                for (var i = 0; i < ChecksMaxPolls; i++)
                {
                    await Task.Delay(_ChecksPollInterval, polling);
                    var response = await _Api.GetClientChecksAsync(code, polling);
                    if (code != Code)
                        break;
                    if (response.Data is not null)
                        _Checks = response.Data;
                    StateHasChanged();
                    if (_Checks is not ({ Pending: true } or { Running: true }))
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                // Page left.
            }
            finally
            {
                _ChecksPollingOn = false;
            }
        });
    }

    // =========================================================================================== Client lock

    /// <summary>Operation in progress: the lock is reread at the pace of the task log; nothing in progress any more, the page is reread.</summary>
    private void UpdateLockTimer()
    {
        if (_Detail?.Lock is null)
        {
            _LockTimer?.Dispose();
            _LockTimer = null;
            return;
        }

        if (_LockTimer is not null)
            return;
        _ = InvokeAsync(async () =>
        {
            var period = TimeSpan.FromSeconds(Math.Max(1, await _Settings.GetIntegerAsync(TasksSettings.LogRefreshSeconds)));
            // Page left while reading the setting: no more timer (it ran endlessly).
            if (_Disposed || _Detail?.Lock is null)
                return;
            _LockTimer ??= new Timer(_ => _ = _Disposed ? Task.CompletedTask : InvokeAsync(RefreshLockAsync), null, period, period);
        });
    }

    private async Task RefreshLockAsync()
    {
        if (_Detail is null)
            return;
        var code = Code;
        var response = await _Api.GetClientLockAsync(code);
        // Another page displayed during the read: its lock is not that of the new client.
        if (code != Code)
            return;
        // The page read during the wait (reread after "Place", an action) stays: only the lock changes, never an older page put back over it
        // ("has no environment" banner that came back after saving).
        if (!response.Success || response.Data is null || _Detail is not { } detail)
            return;
        var wasLocked = detail.Lock is not null;
        _Detail = detail with { Lock = response.Data.Lock, Unfollowed = response.Data.Unfollowed ?? [] };
        if (wasLocked && response.Data.Lock is null)
        {
            await LoadAsync();
            if (_Relaunch is { } relaunch)
            {
                _Relaunch = null;
                _ = InvokeAsync(() => FollowRelaunchAsync(relaunch.Action, relaunch.Run));
            }
        }
        else
        {
            UpdateLockTimer();
            StateHasChanged();
        }
    }

    /// <summary>
    ///     End of a restart launched from here: its state reread, then the expected checks (the API rereads them at the end of the restart, one
    ///     minute at most), and a toast that says the result ("Restart of the application services succeeded: Web still down, reread at
    ///     00:02").
    /// </summary>
    private async Task FollowRelaunchAsync(ClientActionKind action, ClientRunDto launched)
    {
        try
        {
            var run = (await _Api.GetClientRunAsync(Code, launched.Id, _Leaving.Token)).Data?.Run ?? launched;
            if (!run.IsFinished)
                return;
            ClientChecksDto? checks = null;
            for (var i = 0; run.Status == SemaphoreTaskStatus.Success && i < 20; i++)
            {
                if ((await _Api.GetClientChecksAsync(Code, _Leaving.Token)).Data is { ReadAt: { } read } fresh && read >= (run.EndedAt ?? run.StartedAt))
                {
                    checks = _Checks = fresh;
                    break;
                }

                await Task.Delay(_ChecksPollInterval, _Leaving.Token);
            }

            var outcome = ClientOperatorRules.RelaunchOutcome(action, run, checks,
                checks?.ReadAt?.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture));
            if (!outcome.Success)
                _Toasts.ShowError(outcome.Message);
            else if (outcome.StillDown)
                _Toasts.ShowWarning(outcome.Message);
            else
                _Toasts.ShowSuccess(outcome.Message);
            StateHasChanged();
        }
        catch (OperationCanceledException)
        {
            // Page left.
        }
    }

    /// <summary>"View the task": the log of the Proxmox task, otherwise the Operations tab (Semaphore task followed live).</summary>
    private async Task ShowLockTaskAsync()
    {
        if (_Detail is { Lock: { Upid: { } upid } running } detail && _LogDialog is not null)
        {
            await _LogDialog.ShowAsync(new TaskDto
            {
                Upid = upid, DatacenterId = running.DatacenterId ?? detail.Datacenter.Id, DatacenterName = detail.Datacenter.Name, Node = "",
                Type = "", Description = running.Title, StartedAt = running.StartedAt, State = TaskState.Running
            });
        }
        else
            SelectTab("operations");
    }

    // =========================================================================================== Gros boutons

    /// <summary>
    ///     Big button: confirmation with the client's datacenter (arming offered), contacts and maintenance window recalled; cutting off the
    ///     whole client (restart, shut down, force stop) also requires the client code. Then the lock is reread (blue banner).
    /// </summary>
    private async Task RunActionAsync(ClientActionKind action)
    {
        _StopOpen = false;
        if (_Detail is not { } d)
            return;
        var name = d.Client.Name;
        var (title, message, confirm, danger) = action switch
        {
            ClientActionKind.RelaunchApp => (T("Relancer l'application"), T("Relance les services de l'application {0} (web, API, planificateur) par le template Semaphore réglé, sans redémarrer les VM : les utilisateurs perdent la connexion quelques instants.", DisplayFormat.Of(name)), T("Relancer@@service"), false),
            ClientActionKind.RelaunchVpn => (T("Relancer le VPN"), T("Relance le tunnel VPN {0} sur le pare-feu (template Semaphore) : les échanges avec le site du client sont coupés le temps de la relance.", DisplayFormat.Of(name)), T("Relancer@@service"), false),
            ClientActionKind.RestartAll => (T("Tout redémarrer"), T("Redémarre proprement les VM {0}, l'une après l'autre : la base d'abord, puis l'application. Les utilisateurs perdent la connexion pendant le redémarrage.", DisplayFormat.Of(name)), T("Redémarrer"), true),
            ClientActionKind.ShutdownAll => (T("Tout éteindre"), T("Éteint les VM {0}, l'une après l'autre : l'application d'abord, la base en dernier. L'application est indisponible jusqu'au prochain démarrage.", DisplayFormat.Of(name)), T("Éteindre"), true),
            ClientActionKind.StopAll => (T("Forcer l'arrêt"), T("Coupe les VM {0} immédiatement, comme débrancher le courant (application d'abord, base en dernier) : les données non écrites sont perdues.", DisplayFormat.Of(name)), T("Forcer l'arrêt"), true),
            _ => (T("Tout démarrer"), T("Démarre les VM arrêtées {0} : la base d'abord, puis l'application.", DisplayFormat.Of(name)), T("Démarrer"), false)
        };
        var icon = action switch
        {
            ClientActionKind.StartAll => CommandIcons.Start,
            ClientActionKind.ShutdownAll => CommandIcons.Shutdown,
            ClientActionKind.StopAll => CommandIcons.Stop,
            ClientActionKind.RestartAll => CommandIcons.Reboot,
            _ => CommandIcons.Relaunch
        };
        var retype = ClientOperationRules.RequiresRetype(ClientOperatorRules.Confirmation(action));
        _Busy = true;
        var result = await _Runner.RunClientAsync(
            new ConfirmDialogRequest($"{title} — {name}", message, confirm, Danger: danger,
                Target: new OperationTarget(d.Datacenter, $"{name} ({d.Client.Code})", Client: d.Client.Code,
                    Passkey: PasskeyPlan.ForClientAction(action, d.Vms)), Icon: icon,
                HeavyTargetName: retype ? d.Client.Code : null, Notice: MaintenanceNotice()),
            () => _Api.RunClientActionAsync(d.Client.Code, action, retype ? d.Client.Code : null), title);
        _Busy = false;
        if (result?.Run is { } run && !ClientOperatorRules.IsSequence(action))
            _Relaunch = (action, run);
        if (result is not null)
            await RefreshLockAsync();
    }

    /// <summary>
    ///     "Delete the page": only a client never deployed; name to type again and datacenter armed in the same window, the API
    ///     rechecks (pool machines, deployment, probes) and refuses with the reason.
    /// </summary>
    private async Task DeleteSheetAsync()
    {
        if (_Detail is not { } d)
            return;
        var name = d.Client.Name;
        _Busy = true;
        var result = await _Runner.RunClientAsync(
            new ConfirmDialogRequest(T("Supprimer la fiche {0}", DisplayFormat.Of(name)),
                T("La fiche disparaît du registre avec ses tâches, ses liens de partenaire et les droits donnés sur ce client (le journal d'audit en garde la trace). Rien n'est touché dans Proxmox ni dans Semaphore. Refusé si le client a été déployé ou si son pool contient une machine."),
                T("Supprimer"), Danger: true, HeavyTargetName: name,
                Target: new OperationTarget(d.Datacenter, $"{name} ({d.Client.Code})", Client: d.Client.Code,
                    Passkey: PasskeyPlan.ForAudit(AuditActions.ClientDelete)), Icon: CommandIcons.Delete),
            () => _Api.DeleteClientSheetAsync(d.Client.Code, name), T("Suppression de la fiche {0}", DisplayFormat.Of(name)),
            T("Fiche {0} supprimée.", DisplayFormat.Of(name)), retryable: false);
        _Busy = false;
        // Another client opened during the deletion: the person stays there (a page already without its client goes back to the list).
        if (result is null || _Disposed || (_Detail is { } shown && shown.Client.Code != d.Client.Code))
            return;
        _Navigation.NavigateTo(AppLinks.ClientsRegistry);
    }

    /// <summary>
    ///     Update: the offered version is the latest of the client's channel (<paramref name="version" />: that of another channel, "Change
    ///     channel"); a list of versions only keeps those of this channel.
    /// </summary>
    private async Task OpenUpdateAsync(ClientOperationDto update, string? version = null)
    {
        if (_UpdateDialog is null)
            return;
        var latest = version ?? _Checks?.Version.Latest;
        var parameter = update.Parameters.FirstOrDefault(p => AppChannels.IsVersionParameter(p.Name));
        var channels = await _Settings.GetAppChannelsAsync();
        if (latest is not null && parameter is { Choices.Count: > 0 })
        {
            var kept = parameter with { Choices = channels.Keep(parameter.Choices, channels.Of(latest)) };
            update = update with { Parameters = [.. update.Parameters.Select(p => ReferenceEquals(p, parameter) ? kept : p)] };
        }

        // "Change channel": the jump is said at the top of the window ("Public → Beta").
        var installed = _Checks?.Version.Installed;
        var notice = version is not null && channels.Of(version) is { } to && channels.Of(installed) != to
            ? T("Changement de canal : {0} → {1} ({2} → {3}).", AppChannels.Label(channels.Of(installed)) ?? T("sans canal"), AppChannels.Label(to)!, installed ?? "—", version)
            : null;
        await _UpdateDialog.ShowAsync(update, latest is not null && parameter is not null ? new Dictionary<string, string?> { [parameter.Name] = latest } : null, notice);
    }

    /// <summary>"Change channel" (Summary): the update to the latest version of the other channel, in its usual window.</summary>
    private async Task ChangeChannelAsync(string version)
    {
        if (_Detail is { UpdateOperation: { } update })
            await OpenUpdateAsync(update, version);
    }

    private Task OnUpdateLaunchedAsync(ClientRunDto run) => RefreshLockAsync();

    /// <summary>.rdp file of a VM, downloaded by the browser (nothing secret in it).</summary>
    private async Task DownloadRdpAsync(ClientVmDto vm)
    {
        var response = await _Api.GetClientRdpFileAsync(Code, vm.VmId);
        if (!response.Success || response.Data is not { } file)
        {
            _Toasts.ShowError(response.Error, T("Fichier RDP de {0}", vm.Name));
            return;
        }

        await _Js.InvokeVoidAsync("downloadFileFromBytes", file.FileName, "application/x-rdp", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(file.Content)));
    }

    /// <summary>
    ///     "Check all" (and, from the Checks tab, "Check the VPN", "Read the rules again"): confirmation with the client's datacenter (arming
    ///     offered), contacts and maintenance window recalled, then launch of the Semaphore templates; the checks are reread until the tasks
    ///     end.
    /// </summary>
    private async Task CheckAsync(ClientCheckScope scope)
    {
        if (_Detail is not { } d)
            return;
        var (title, what) = scope switch
        {
            ClientCheckScope.Vpn => (T("Vérifier le VPN"), T("le template Semaphore de vérification du VPN (état du tunnel, ping de l'IP distante)")),
            ClientCheckScope.Firewall => (T("Relire les règles du pare-feu"), T("le template Semaphore de lecture des règles du pare-feu")),
            _ => (T("Vérifier tout@@contrôle"), T("les templates Semaphore de vérification du VPN et de lecture des règles du pare-feu"))
        };
        var message = T("Lance sur le pare-feu {0}, avec l'environnement Semaphore {1}, puis relit tous les contrôles. Rien n'est modifié chez le client.", what, DisplayFormat.Of(d.Client.Name));
        _Checking = true;
        var result = await _Runner.RunClientAsync(
            new ConfirmDialogRequest($"{title} — {d.Client.Name}", message, T("Lancer"),
                Target: new OperationTarget(d.Datacenter, T("{0} ({1}) · pare-feu", d.Client.Name, d.Client.Code), Client: d.Client.Code,
                    Passkey: PasskeyPlan.ForAudit(AuditActions.ClientCheck)), Icon: CommandIcons.Start,
                Notice: MaintenanceNotice()),
            () => _Api.CheckClientAsync(d.Client.Code, scope), title);
        _Checking = false;
        if (result is not null)
        {
            _Checks = result;
            if (result.Running)
                StartChecksPolling();
        }
    }

    private void SelectTab(string key) =>
        _Navigation.NavigateTo(AppLinks.Client(Code, key == SynthesisTab ? null : key), replace: true);

    /// <summary>
    ///     Restart (or start, VM stopped) from the card of a VM (Support): the same window
    ///     (<see cref="ClientVmPower" />), followed in the task banner.
    /// </summary>
    private async Task PowerVmAsync(ClientVmDto vm, PowerAction action)
    {
        if (_Detail is not { } d)
            return;
        _Busy = true;
        var result = await ClientVmPower.RunAsync(_Runner, _Api, d, vm, action, MaintenanceNotice());
        _Busy = false;
        if (result?.Upid is { } upid)
            _Launched.Add(upid);
        await LoadAsync();
    }

    /// <summary>
    ///     Console of a client's VM in a separate window (Support), like that of the inventory; without arming, recorded with the client.
    ///     Window blocked by the browser: the page opens here.
    /// </summary>
    private async Task OpenConsoleAsync(ClientVmDto vm)
    {
        if (_Detail is not { } d)
            return;
        var url = AppLinks.ClientConsole(d.Client.Code, vm.VmId);
        if (!await _Js.InvokeAsync<bool>("consoleWindow.open", url, $"console-{d.Client.Code}-{vm.VmId.ToString(CultureInfo.InvariantCulture)}"))
            _Navigation.NavigateTo(url);
    }

    /// <summary>Deployment abandoned from the page: it no longer exists, the wizard resumes with the freed code.</summary>
    private void OnDeployAbandoned(ClientDeployAbandonResultDto result) =>
        _Navigation.NavigateTo(_Access.Has(Capabilities.ClientsDeploy) ? $"{AppLinks.ClientsDeploy}?code={Uri.EscapeDataString(result.Code)}" : AppLinks.Clients);

    /// <summary>Task of a client's VM starting or finishing: the lock is reread; a task launched from here that finishes rereads the page.</summary>
    private void OnTaskUpdated(TaskDto task)
    {
        if (_Detail is not { } detail || task.DatacenterId != detail.Datacenter.Id
                                      || !detail.Vms.Any(v => v.VmId.ToString(CultureInfo.InvariantCulture) == task.TargetId))
            return;
        // All on the render thread (the set of launched tasks is also filled by the page actions); a burst of updates, a single lock reread.
        _ = InvokeAsync(() =>
        {
            if (task.IsFinished && _Launched.Remove(task.Upid))
                return LoadAsync();
            var token = _LockDebounce.Renew();
            _ = _Settings.DebounceAsync(token).ContinueWith(t =>
            {
                if (!t.IsCanceled && !_Disposed)
                    _ = InvokeAsync(RefreshLockAsync);
            }, TaskScheduler.Default);
            return Task.CompletedTask;
        });
    }

    public void Dispose()
    {
        _Disposed = true;
        _Hub.TaskUpdated -= OnTaskUpdated;
        _LockDebounce.Dispose();
        _ChecksPolling.Dispose();
        // Slot freed: a restart follow-up still in flight rereads an already cancelled token, without throwing (Cancel alone gave it a new one).
        _Leaving.Dispose();
        _LockTimer?.Dispose();
    }
}
