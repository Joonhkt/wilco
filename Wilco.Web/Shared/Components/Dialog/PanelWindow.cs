using Entities.Models;
using Microsoft.AspNetCore.Components;

namespace Wilco.Shared.Components.Dialog;

/// <summary>What a list window unfolds: the action, and the line it opens under (key of a disk or a card); no line: at the end of the list.</summary>
public sealed record WindowPanel(string Kind, string Line = "");

/// <summary>
///     Window made of a list whose actions all happen in it (Disks, Network): one action at a time, unfolded under its line. The form of each
///     action (<see cref="GuestPanelForm" />) is a <see cref="DetailDialog" />, shown in this window because it is <see cref="Hosted" />.
/// </summary>
public abstract class PanelWindow : ComponentBase
{
    /// <summary>Name of the cascading value that tells a <see cref="DetailDialog" /> to unfold here.</summary>
    public const string Hosted = "HostedDialog";

    private protected DetailDialog? _Dialog;
    private WindowPanel? _Asked;

    [Parameter, EditorRequired]
    public GuestDetailDto Guest { get; set; } = null!;

    [Parameter, EditorRequired]
    public DatacenterRef Datacenter { get; set; } = null!;

    /// <summary>Reason for a busy page (lock, shutdown, start or reboot in progress), null otherwise: every command is greyed out and the window says it.</summary>
    [Parameter]
    public string? Why { get; set; }

    /// <summary>VM locked by a task in progress: the forms of the actions say it.</summary>
    [Parameter]
    public bool Locked { get; set; }

    /// <summary>A disk or a card changed: the page reads the VM again.</summary>
    [Parameter]
    public EventCallback OnChanged { get; set; }

    /// <summary>The open action; none once its line has left the list.</summary>
    protected WindowPanel? Panel => _Asked is { } panel && (panel.Line.Length == 0 || HasLine(panel.Line)) ? panel : null;

    /// <summary>Number of the unfolding, key of its form: the same action asked again starts from a new form.</summary>
    protected int Unfolding { get; private set; }

    protected abstract bool HasLine(string line);

    protected bool IsOpen(string kind, string line = "") => Panel == new WindowPanel(kind, line);

    /// <summary>Button of an action: unfolds it instead of the previous one, or folds it back.</summary>
    protected void Toggle(string kind, string line = "") => Unfold(IsOpen(kind, line) ? null : new WindowPanel(kind, line));

    protected void Unfold(WindowPanel? panel)
    {
        _Asked = panel;
        Unfolding++;
    }

    protected void Fold() => Unfold(null);

    /// <summary>Opens the window on the VM as it is now, with this action already unfolded if there is one.</summary>
    public virtual async Task OpenAsync(WindowPanel? panel)
    {
        Unfold(panel);
        StateHasChanged();
        if (_Dialog is not null)
            await _Dialog.ShowAsync();
    }
}
