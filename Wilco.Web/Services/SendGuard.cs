namespace Wilco.Services;

/// <summary>
///     Guard of a button that submits: as long as the submission is running, the button is greyed (<see cref="IsRunning" />) and a
///     click is ignored; a click queued during the submission and processed right after (2nd click of a double-click when the submission lasts less than
///     100 ms) is too, by the end time of the last submission and a short rebound (<see cref="Rebound" />). Never a <c>Task.Delay</c>.
/// </summary>
internal sealed class SendGuard(TimeProvider? time = null)
{
    /// <summary>Rebound after the end of a submission: the 2nd click of a double-click arrives within this interval.</summary>
    public static readonly TimeSpan Rebound = TimeSpan.FromMilliseconds(400);

    private readonly TimeProvider _Time = time ?? TimeProvider.System;
    private long? _EndedAt;

    public bool IsRunning { get; private set; }

    /// <summary>Takes the submission: false if it is still running or has just ended (queued click), otherwise true and the button greyed.</summary>
    public bool TryEnter()
    {
        if (IsRunning || (_EndedAt is { } ended && _Time.GetElapsedTime(ended) < Rebound))
            return false;
        IsRunning = true;
        return true;
    }

    /// <summary>Gives back the submission: the button becomes active again, a click that arrived within the rebound stays ignored.</summary>
    public void Exit()
    {
        IsRunning = false;
        _EndedAt = _Time.GetTimestamp();
    }
}
