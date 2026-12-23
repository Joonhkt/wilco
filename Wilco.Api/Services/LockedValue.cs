namespace Wilco.Api.Services;

/// <summary>
///     Immutable value shared by parallel steps (maintenance request completed by the answers to the questions): each
///     change reads then replaces the value under lock, none erases another.
/// </summary>
internal sealed class LockedValue<T>(T value)
{
    private readonly Lock _Gate = new();
    private T _Value = value;

    public T Value
    {
        get
        {
            lock (_Gate)
                return _Value;
        }
    }

    /// <summary>Replaces the value with <paramref name="change" /> applied to the current value, under lock.</summary>
    public void Update(Func<T, T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_Gate)
            _Value = change(_Value);
    }
}
