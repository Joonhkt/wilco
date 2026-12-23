namespace Entities.Services;

/// <summary>
///     Only one reload at a time, without losing any: a request arriving during a read ("View as" changed, hub signal)
///     triggers another one, only once, at the end of the running one. For a component (a single thread at a time), no lock.
/// </summary>
public sealed class ReloadGate
{
    private bool _Running;
    private bool _Again;

    /// <summary>True: the caller reads. False: a read is running; it will reload once at its end.</summary>
    public bool TryStart()
    {
        if (_Running)
        {
            _Again = true;
            return false;
        }

        _Running = true;
        _Again = false;
        return true;
    }

    /// <summary>End of a read: true if it must reload (a request arrived during it), false if reloading is done.</summary>
    public bool Finish()
    {
        if (_Again)
        {
            _Again = false;
            return true;
        }

        _Running = false;
        return false;
    }

    /// <summary>Interrupted read (exception): the gate is reopened.</summary>
    public void Reset() => (_Running, _Again) = (false, false);
}
