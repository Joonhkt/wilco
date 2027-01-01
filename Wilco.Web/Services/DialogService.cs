using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Services;

/// <summary>Target of an operation: the datacenter (and its arming) is recalled in the confirmation.</summary>
/// <param name="Datacenter">Targeted datacenter.</param>
/// <param name="Scope">Targeted object, e.g. "VM 101 web-01 on pve-node-01".</param>
/// <param name="Kind">Proxmox VE datacenter or PBS server (arming goes through separate routes).</param>
/// <param name="Labo">Lab operation: arming through the lab route (open to lab profiles, on its datacenter only).</param>
/// <param name="Client">
///     Client operation (code): arming through the client route (open to "Operate the clients", on the client's datacenter only).
/// </param>
/// <param name="ArmingRequired">
///     False: the datacenter is recalled without requiring arming (client operation with simple confirmation or retyping, new client).
/// </param>
/// <param name="Detail">Line under the target, e.g. the names of the VMs of a bulk action targeted on this datacenter.</param>
/// <param name="Passkey">What the action asks to sign with the passkey (actions, objects, count) in production under "Production arming by passkey"; null: window not wired yet.</param>
/// <param name="PasskeyJob">Schedule under passkey ("plan", "maintenance"): the passkey signs the job's scope in advance, nothing is armed.</param>
public sealed record OperationTarget(
    DatacenterRef Datacenter,
    string Scope,
    EndpointKind Kind = EndpointKind.Pve,
    bool Labo = false,
    string? Client = null,
    bool ArmingRequired = true,
    string? Detail = null,
    PasskeyPlan? Passkey = null,
    string? PasskeyJob = null);

/// <summary>Confirmation request.</summary>
/// <param name="Title">Title.</param>
/// <param name="Message">Explanation of what is going to happen.</param>
/// <param name="ConfirmText">Label of the confirmation button.</param>
/// <param name="Danger">Red button (action that cuts a service or loses data).</param>
/// <param name="HeavyTargetName">If set: typing this name is required before being able to confirm (irreversible action).</param>
/// <param name="Target">If set: banner of the targeted datacenter, and offer to arm it if it is locked.</param>
/// <param name="Icon">
///     Icon of the confirmation button of a command (<see cref="Entities.Services.CommandIcons" />), the same as that of the button that
///     opened it; null when the confirmation is not a command (deletion of an account, dashboard reset to default…).
/// </param>
/// <param name="Targets">
///     If set (instead of <paramref name="Target" />): bulk action of the inventory, on one or more datacenters; each one is
///     recalled with its VMs and its arming, under the message, and the confirmation waits until they are all ready (empty list: greyed button).
/// </param>
/// <param name="Tone">Color of the action (<see cref="ActionTones" />) for the confirm button; null: red if <paramref name="Danger" />, blue otherwise.</param>
/// <param name="ShutdownChoice">
///     "Shut down": two fields under the message, the delay left to the OS (the one from Settings first) and the forced power-off at
///     the deadline; the choice is read after the confirmation (<see cref="IDialogService.Shutdown" />).
/// </param>
/// <param name="Notice">Box under the message (contacts and maintenance window of a client, as in the form of a catalog operation); null: none.</param>
public sealed record ConfirmDialogRequest(
    string Title,
    string Message,
    string ConfirmText,
    bool Danger = false,
    string? HeavyTargetName = null,
    OperationTarget? Target = null,
    string? Icon = null,
    IReadOnlyList<OperationTarget>? Targets = null,
    ActionTone? Tone = null,
    Microsoft.AspNetCore.Components.RenderFragment? Notice = null,
    bool ShutdownChoice = false);

/// <summary>Text to show in a read-only detail window.</summary>
public sealed record DetailDialogRequest(string Title, string Content);

/// <summary>
///     Opens the confirmation and detail windows (drawn by <c>DialogContainer</c>) and returns the answer to the caller. Only one
///     confirmation waits at a time: asking for another one answers "no" to the previous one.
/// </summary>
internal interface IDialogService
{
    /// <summary>A confirmation is requested: the container shows it.</summary>
    event Action<ConfirmDialogRequest>? OnConfirmRequested;

    /// <summary>A detail window is requested: the container shows it.</summary>
    event Action<DetailDialogRequest>? OnDetailRequested;

    /// <summary>True if the person confirms, false if they give up (or if another request takes its place).</summary>
    Task<bool> ConfirmAsync(ConfirmDialogRequest request);

    /// <summary>Simple confirmation: title, sentence, and if needed the label, color and icon of the button.</summary>
    Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, bool danger = false, string? icon = null);

    /// <summary>Shows a text; completes when the window is closed.</summary>
    Task ShowDetailAsync(string title, string content);

    /// <summary>
    ///     What the person typed in the last validated confirmation (<see cref="ConfirmDialogRequest.HeavyTargetName" />), without surrounding
    ///     spaces; empty otherwise. Sent as is to the API, which compares it with the expected name.
    /// </summary>
    string Typed { get; }

    /// <summary>Delay and forced power-off chosen in the last validated confirmation (<see cref="ConfirmDialogRequest.ShutdownChoice" />); null without a choice.</summary>
    ShutdownOptions? Shutdown { get; }

    /// <summary>Answer of the confirmation window, with the typed input and the shutdown choice when there are any.</summary>
    void SetConfirmResult(bool result, string? typed = null, ShutdownOptions? shutdown = null);

    /// <summary>
    ///     Answer of the window that shows <paramref name="request" />; false, and nothing answered, if another request has taken its place
    ///     since (a confirmation still arming when it was replaced never answers for the next one).
    /// </summary>
    bool Answer(ConfirmDialogRequest request, bool result, string? typed = null, ShutdownOptions? shutdown = null);

    /// <summary>The detail window has just been closed.</summary>
    void NotifyDetailClosed();
}

internal sealed class DialogService : IDialogService
{
    // One pending wait per kind of window; replacing it first settles the previous one (page left, double-click).
    private readonly Lock _Gate = new();
    private TaskCompletionSource<bool>? _Answer;
    private ConfirmDialogRequest? _Asked;
    private TaskCompletionSource<bool>? _Seen;

    public event Action<ConfirmDialogRequest>? OnConfirmRequested;
    public event Action<DetailDialogRequest>? OnDetailRequested;

    public string Typed { get; private set; } = "";

    public ShutdownOptions? Shutdown { get; private set; }

    public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, bool danger = false, string? icon = null) =>
        ConfirmAsync(new ConfirmDialogRequest(title, message, confirmText ?? Messages.Dialog_Button_Confirm, danger, Icon: icon));

    public Task<bool> ConfirmAsync(ConfirmDialogRequest request)
    {
        Task<bool> answer;
        lock (_Gate)
        {
            answer = Replace(ref _Answer, previous: false);
            _Asked = request;
        }

        OnConfirmRequested?.Invoke(request);
        return answer;
    }

    public Task ShowDetailAsync(string title, string content)
    {
        var seen = Replace(ref _Seen, previous: true);
        OnDetailRequested?.Invoke(new DetailDialogRequest(title, content));
        return seen;
    }

    public void SetConfirmResult(bool result, string? typed = null, ShutdownOptions? shutdown = null)
    {
        lock (_Gate)
        {
            (Typed, Shutdown) = result ? (typed?.Trim() ?? "", shutdown) : ("", null);
            Settle(ref _Answer, result);
        }
    }

    public bool Answer(ConfirmDialogRequest request, bool result, string? typed = null, ShutdownOptions? shutdown = null)
    {
        lock (_Gate)
        {
            if (!ReferenceEquals(request, _Asked))
                return false;
            SetConfirmResult(result, typed, shutdown);
            return true;
        }
    }

    public void NotifyDetailClosed()
    {
        lock (_Gate)
            Settle(ref _Seen, true);
    }

    /// <summary>Sets a new pending wait in place of the old one, settled with <paramref name="previous" />.</summary>
    private Task<bool> Replace(ref TaskCompletionSource<bool>? slot, bool previous)
    {
        var fresh = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_Gate)
        {
            slot?.TrySetResult(previous);
            slot = fresh;
        }

        return fresh.Task;
    }

    private static void Settle(ref TaskCompletionSource<bool>? slot, bool value)
    {
        slot?.TrySetResult(value);
        slot = null;
    }

    /// <summary>
    ///     Does the navigation leave the page (different path)? A tab or a filter written in the address (<c>?tab=</c>, <c>#ancre</c>)
    ///     keeps the page: the open window stays. Page left (browser Back): the window left open counts as cancelled.
    /// </summary>
    internal static bool LeavesPage(string from, string to) => !string.Equals(PagePath(from), PagePath(to), StringComparison.OrdinalIgnoreCase);

    private static string PagePath(string location) =>
        (Uri.TryCreate(location, UriKind.Absolute, out var uri) ? uri.AbsolutePath : location.Split('?', '#')[0]).TrimEnd('/');
}
