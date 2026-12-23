namespace Wilco.Services;

/// <summary>
///     Waiting state of a window that stays open while an action runs (form submission, armed action). The footer buttons
///     (ArmedSubmit) declare that they are waiting; beyond <see cref="SlowAfter" />, the window shows the large loading indicator
///     (DialogBusyOverlay), and beyond <see cref="TooLongAfter" /> a line "this is taking longer than expected"; below that, nothing changes. Cascaded by DetailDialog, ArmedDialog and ConfirmDialog.
/// </summary>
/// <remarks>
///     The delay is a named constant and not a setting: it is the threshold beyond which the eye perceives a frozen window, a setting
///     would only bring the risk of setting it to zero (flickering) or too high (frozen window).
/// </remarks>
public sealed class DialogBusyScope(TimeProvider? time = null) : IDisposable
{
    /// <summary>Wait from which the large indicator appears.</summary>
    public static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(1);

    /// <summary>Wait from which the indicator adds that the action is taking longer than expected.</summary>
    public static readonly TimeSpan TooLongAfter = TimeSpan.FromSeconds(5);

    private readonly Lock _Gate = new();
    private readonly Dictionary<object, string?> _Owners = new(ReferenceEqualityComparer.Instance);
    private readonly TimeProvider _Time = time ?? TimeProvider.System;
    private ITimer? _Timer;
    private ITimer? _TooLongTimer;
    private int _Generation;
    private bool _Slow;
    private bool _TooLong;
    private string? _Message;

    /// <summary>The wait has lasted longer than <see cref="SlowAfter" />: the large indicator is shown.</summary>
    public bool Slow
    {
        get
        {
            lock (_Gate)
                return _Slow;
        }
    }

    /// <summary>The wait has lasted longer than <see cref="TooLongAfter" />: the indicator says it is taking longer than expected.</summary>
    public bool TooLong
    {
        get
        {
            lock (_Gate)
                return _TooLong;
        }
    }

    /// <summary>Short text under the indicator (that of the first button that gives one); null: none.</summary>
    public string? Message
    {
        get
        {
            lock (_Gate)
                return _Message;
        }
    }

    /// <summary>At least one action is waiting (indicator shown or not).</summary>
    public bool Waiting
    {
        get
        {
            lock (_Gate)
                return _Owners.Count > 0;
        }
    }

    /// <summary>Slow, TooLong or Message changed: the window redraws (to be called through InvokeAsync, the timer is not on the rendering thread).</summary>
    public event Action? Changed;

    /// <summary>Declares (busy) or ends the wait of <paramref name="owner" />, with an optional short text for the indicator.</summary>
    public void Set(object owner, bool busy, string? text = null)
    {
        bool changed;
        lock (_Gate)
        {
            var before = (_Slow, _TooLong, _Message);
            if (busy)
            {
                var first = _Owners.Count == 0;
                _Owners[owner] = text;
                if (first)
                    StartTimer();
            }
            else if (_Owners.Remove(owner) && _Owners.Count == 0)
            {
                StopTimer();
                _Slow = false;
                _TooLong = false;
            }

            _Message = _Slow ? _Owners.Values.FirstOrDefault(t => !string.IsNullOrEmpty(t)) : null;
            changed = before != (_Slow, _TooLong, _Message);
        }

        if (changed)
            Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_Gate)
        {
            StopTimer();
            _Owners.Clear();
            _Slow = false;
            _TooLong = false;
            _Message = null;
        }
    }

    // Under the lock. The generation discards the timer of an already finished wait that fired while another one had started again.
    private void StartTimer()
    {
        var generation = ++_Generation;
        _Timer = _Time.CreateTimer(_ => OnDelayElapsed(generation), null, SlowAfter, Timeout.InfiniteTimeSpan);
        _TooLongTimer = _Time.CreateTimer(_ => OnTooLongElapsed(generation), null, TooLongAfter, Timeout.InfiniteTimeSpan);
    }

    private void StopTimer()
    {
        _Generation++;
        _Timer?.Dispose();
        _Timer = null;
        _TooLongTimer?.Dispose();
        _TooLongTimer = null;
    }

    private void OnDelayElapsed(int generation)
    {
        lock (_Gate)
        {
            if (generation != _Generation || _Owners.Count == 0)
                return;
            _Slow = true;
            _Message = _Owners.Values.FirstOrDefault(t => !string.IsNullOrEmpty(t));
        }

        Changed?.Invoke();
    }

    private void OnTooLongElapsed(int generation)
    {
        lock (_Gate)
        {
            if (generation != _Generation || _Owners.Count == 0)
                return;
            _Slow = true;
            _TooLong = true;
            _Message = _Owners.Values.FirstOrDefault(t => !string.IsNullOrEmpty(t));
        }

        Changed?.Invoke();
    }
}
