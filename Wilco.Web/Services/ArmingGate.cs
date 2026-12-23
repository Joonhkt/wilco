using Entities.Services;

namespace Wilco.Services;

/// <summary>Target of an action window that gets armed at the time of acting (OperationTargetCard).</summary>
internal interface IArmableTarget
{
    ArmingPhase Phase { get; }

    /// <summary>Arms the target if its code was requested ("Arm" clicked); true if done or if there was nothing to arm.</summary>
    Task<bool> ArmPendingAsync();

    /// <summary>Back to read-only (window closed or reopened): the requested code is forgotten.</summary>
    void CancelArming();

    /// <summary>
    ///     The target is in the form that acts: the open window, or the page when no window is open (never a closed
    ///     window, nor a page behind a window).
    /// </summary>
    Task<bool> InActingFormAsync();
}

/// <summary>
///     Targets of a window (DetailDialog, ConfirmDialog), cascaded to its OperationTargetCard: their step decides the footer ("Close"
///     only in read-only, "Cancel" and "Confirm: action" when the code is requested), closing puts them back to read-only.
/// </summary>
public sealed class ArmingScope
{
    private readonly List<IArmableTarget> _Targets = [];

    /// <summary>A target changed step: the window redraws its footer.</summary>
    public event Action? Changed;

    /// <summary>The window opens: its targets read their arming again (nothing is read while it is closed).</summary>
    public event Action? Opened;

    /// <summary>
    ///     Closed window (DetailDialog before <c>ShowAsync</c>): its targets do not read the arming, they read it on opening. A VM page
    ///     renders dozens of closed windows: 27 reads of the datacenter per load. False by default (always open).
    /// </summary>
    public bool Closed { get; private set; }

    /// <summary>Window that starts closed (reading deferred until opening).</summary>
    public static ArmingScope StartClosed() => new() { Closed = true };

    /// <summary>Window opened: the targets read their arming.</summary>
    public void Open()
    {
        Closed = false;
        Opened?.Invoke();
    }

    /// <summary>Window closed: no more reading until the next opening.</summary>
    public void Close() => Closed = true;

    /// <summary>Footer step: <see cref="ArmingPhases.Footer" /> of the displayed targets.</summary>
    public ArmingPhase Phase => ArmingPhases.Footer(_Targets.Select(t => t.Phase));

    internal void Add(IArmableTarget target)
    {
        _Targets.Add(target);
        Changed?.Invoke();
    }

    internal void Remove(IArmableTarget target)
    {
        if (_Targets.Remove(target))
            Changed?.Invoke();
    }

    internal void Notify() => Changed?.Invoke();

    /// <summary>Arms each target whose code has been typed; false at the first refusal (wrong or expired code: said in the target).</summary>
    public Task<bool> ArmPendingAsync() => ArmingGate.ArmAllAsync(_Targets);

    /// <summary>Window closed or reopened: each target goes back to read-only.</summary>
    public void Reset()
    {
        foreach (var target in _Targets.ToList())
            target.CancelArming();
    }
}

/// <summary>
///     All the displayed targets of the circuit: before acting from a form (<see cref="GuestActionRunner" />.*InFormAsync), those whose
///     code has been typed are armed, in one action along with the action ("Confirm: save"). The API veto remains the only judge.
/// </summary>
internal sealed class ArmingGate
{
    private readonly List<IArmableTarget> _Targets = [];

    public void Add(IArmableTarget target) => _Targets.Add(target);

    public void Remove(IArmableTarget target) => _Targets.Remove(target);

    /// <summary>
    ///     Arms the targets of the acting form whose code is typed (a card left waiting on the page, that of a stack's
    ///     compose, is not armed by another window); false if one is refused (the action is then not run).
    /// </summary>
    public async Task<bool> ArmPendingAsync()
    {
        var acting = new List<IArmableTarget>();
        foreach (var target in _Targets.Where(t => t.Phase == ArmingPhase.Code).ToList())
        {
            if (await target.InActingFormAsync())
                acting.Add(target);
        }

        return await ArmAllAsync(acting);
    }

    internal static async Task<bool> ArmAllAsync(IEnumerable<IArmableTarget> targets)
    {
        foreach (var target in targets.Where(t => t.Phase == ArmingPhase.Code).ToList())
        {
            if (!await target.ArmPendingAsync())
                return false;
        }

        return true;
    }
}
