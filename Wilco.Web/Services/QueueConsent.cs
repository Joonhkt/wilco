namespace Wilco.Services;

/// <summary>
///     "Add after" accepted: during the scope opened by <see cref="Grant" />, the calls to the API carry the
///     <see cref="Entities.Constants.ApiHeaders.QueueIfBusy" /> header (set by <see cref="ApiAuthorizationMessageHandler" />); the value follows
///     the asynchronous call, never the other requests of the circuit.
/// </summary>
internal static class QueueConsent
{
    private static readonly AsyncLocal<bool> _Granted = new();

    public static bool Granted => _Granted.Value;

    public static IDisposable Grant()
    {
        _Granted.Value = true;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => _Granted.Value = false;
    }
}
