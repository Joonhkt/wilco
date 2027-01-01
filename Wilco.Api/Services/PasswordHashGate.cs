using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Passwords checked a few at a time: a hash is slow on purpose, so many sign-ins sent together would take the whole processor. The others wait
///     for their turn.
/// </summary>
internal static class PasswordHashGate
{
    /// <summary>Checks at the same time: half of the processors.</summary>
    internal static readonly int Slots = Math.Max(1, Environment.ProcessorCount / 2);

    private static readonly SemaphoreSlim _Gate = new(Slots, Slots);

    public static Task<bool> VerifyAsync(string? password, string? hash, CancellationToken ct) =>
        RunAsync(() => LocalPasswordHasher.Verify(password, hash), ct);

    internal static async Task<T> RunAsync<T>(Func<T> compute, CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            return compute();
        }
        finally
        {
            _Gate.Release();
        }
    }
}
