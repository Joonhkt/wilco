using System.Globalization;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Components;
using Wilco.Services;

namespace Wilco.Shared.Components.Dialog;

/// <summary>
///     Form of an action on the disks or the cards of a VM, unfolded under its line in a <see cref="PanelWindow" />. Each unfolding makes a new
///     form: what it was opened on is frozen in OnInitialized, and the end of a call only ever reaches the form that sent it.
/// </summary>
public abstract class GuestPanelForm : ComponentBase, IDisposable
{
    private bool _Left;
    private protected DetailDialog? _Dialog;

    /// <summary>Refusal of the action, shown in the form and not as a toast under the window.</summary>
    private protected ErrorDetail? _ActionError;
    private protected bool _Ready;
    private protected bool _Busy;

    [Inject]
    private protected IProxmoxApiClient _Api { get; set; } = null!;

    [Inject]
    private protected GuestActionRunner _Runner { get; set; } = null!;

    [Inject]
    private protected AccessState _Access { get; set; } = null!;

    [Inject]
    private protected IToastService _Toasts { get; set; } = null!;

    [Parameter, EditorRequired]
    public GuestDetailDto Guest { get; set; } = null!;

    [Parameter, EditorRequired]
    public DatacenterRef Datacenter { get; set; } = null!;

    /// <summary>Key of the disk or card it unfolds under; empty: at the end of the list.</summary>
    [Parameter]
    public string Line { get; set; } = "";

    /// <summary>VM locked by a task in progress: the button is greyed out and says it.</summary>
    [Parameter]
    public bool Locked { get; set; }

    /// <summary>Action done, or refused because the VM changed since it was shown: the page reads it again.</summary>
    [Parameter]
    public EventCallback OnChanged { get; set; }

    /// <summary>Form closed, whatever the way: the list that hosts it folds it back.</summary>
    [Parameter]
    public EventCallback OnClosed { get; set; }

    private protected bool CanAct => _Ready && !_Busy && !Locked && !_Access.IsViewingAs;

    /// <summary>Folded while its action was running: a refusal is then told by a toast, never lost.</summary>
    private protected void Refused(ErrorDetail? error)
    {
        _ActionError = error;
        if (_Left)
            _Toasts.ShowError(error, string.Format(CultureInfo.CurrentCulture, Messages.Ui_ActionFailed, Guest.Summary.Name));
    }

    public void Dispose()
    {
        _Left = true;
        GC.SuppressFinalize(this);
    }

    /// <summary>Sends the action (a Run*InFormAsync given <see cref="Refused" />): done, the form closes; refused, it stays and says why.</summary>
    private protected async Task SendAsync<T>(Func<Task<T?>> send) where T : class
    {
        if (_Busy)
            return;
        _Busy = true;
        _ActionError = null;
        var result = await send();
        _Busy = false;
        if (result is not null && _Dialog is not null)
            await _Dialog.CloseAsync();
        if (result is not null || _ActionError?.Code == ApiErrorCodes.Conflict)
            await OnChanged.InvokeAsync();
    }
}
