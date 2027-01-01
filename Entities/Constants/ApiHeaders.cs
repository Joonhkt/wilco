namespace Entities.Constants;

/// <summary>wilco's own headers, shared by the front end (which sets them) and the API (which reads them).</summary>
public static class ApiHeaders
{
    /// <summary>
    ///     "Add after" accepted: on a busy VM, the operation waits in a job for the VM to be free instead of being
    ///     refused (<see cref="Models.ApiErrorCodes.GuestBusy" />); only one waiting per VM.
    /// </summary>
    public const string QueueIfBusy = "X-Wilco-Queue";

    /// <summary>What the passkey answered for the order of this request (<see cref="Models.ModuleToSignDto" />): a <see cref="Models.ModuleProofDto" />, in JSON.</summary>
    public const string ModuleProof = "X-Wilco-Module-Proof";

    /// <summary>"Add after" accepted (<paramref name="has" />: does the request carry this header?).</summary>
    public static bool QueueAccepted(Func<string, bool> has) => has(QueueIfBusy);
}
