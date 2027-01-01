using Wilco.E2E.Tests.Armement;

namespace Wilco.E2E.Tests;

/// <summary>
///     Before all the tests: production arming by passkey turned off on the local stack, signed by a simulated passkey. The tests that arm through
///     the API type a code; those of the passkey turn it back on themselves. Stack absent: nothing to do, each test skips itself.
/// </summary>
[SetUpFixture]
public sealed class LocalStackSetUp
{
    [OneTimeSetUp]
    public async Task TurnPasskeyArmingOffAsync()
    {
        using var api = new ArmementApi();
        try
        {
            await api.SetPasskeyArmingAsync(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            await TestContext.Progress.WriteLineAsync($"Armement par passkey laissé tel quel : {ex.Message}");
        }
    }
}
