namespace Wilco.Api.Services;

/// <summary>
///     Number of the running operation (launched job): its steps, their audit entries and their followed tasks take the number of the job
///     (one launched operation = one number). Set by the job engine at the start of execution, follows the asynchronous flow of its steps.
/// </summary>
internal static class OperationScope
{
    private static readonly AsyncLocal<string?> _Current = new();

    /// <summary>Number of the job running on this flow, null outside a job.</summary>
    public static string? Current
    {
        get => _Current.Value;
        set => _Current.Value = value;
    }

    private static readonly AsyncLocal<DirectNumbers?> _Direct = new();

    /// <summary>Numbers given before their write to the actions that the current request does without a job; null outside a request.</summary>
    public static DirectNumbers? Direct
    {
        get => _Direct.Value;
        set => _Direct.Value = value;
    }

    private static readonly AsyncLocal<(string Id, string Title)?> _Job = new();

    /// <summary>
    ///     Job whose step is running on this flow (id, title), null outside a job. A followed task launched by a step is born attached to its
    ///     job: without that, its first broadcast showed it alone (one "incoming" line per migrated VM) before being attached.
    /// </summary>
    public static (string Id, string Title)? Job
    {
        get => _Job.Value;
        set => _Job.Value = value;
    }

    private static readonly AsyncLocal<bool> _Closing = new();

    /// <summary>
    ///     True while a job step that closes or gives back runs on this flow (<see cref="JobStep.Always" />, <see cref="JobStep.GivesBack" />): its
    ///     writes leave even if the API key that started the job was revoked; the cluster is never left half way.
    /// </summary>
    public static bool Closing
    {
        get => _Closing.Value;
        set => _Closing.Value = value;
    }

    private static readonly AsyncLocal<(string Id, string Title, int Size)?> _Bulk = new();

    /// <summary>
    ///     Bulk action without a job being launched on this flow (id, title, number of VMs), null otherwise. Its followed tasks are born
    ///     attached to the action (one line, one alert), like those of a job with <see cref="Job" />.
    /// </summary>
    public static (string Id, string Title, int Size)? Bulk
    {
        get => _Bulk.Value;
        set => _Bulk.Value = value;
    }
}
