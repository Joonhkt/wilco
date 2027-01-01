using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Arming of a job (in the middle of a maintenance, arming is not asked again to finish the operation):
///     when the person who started a job answers it or resumes it without being armed themselves. Shared rule: the API
///     applies it again, the interface uses it so as not to offer arming.
/// </summary>
public static class JobArmingRules
{
    /// <summary>
    ///     Deadline of the authorization of a job resumed after an API restart: the end of the one it held, at most its original launch plus the
    ///     maximum duration; already passed if it held none anymore (its person disarmed meanwhile).
    /// </summary>
    public static DateTimeOffset ResumeDeadline(JobDto stored, TimeSpan max)
    {
        var longest = stored.StartedAt + max;
        var held = stored.ArmedUntil ?? DateTimeOffset.MinValue;
        return held < longest ? held : longest;
    }

    /// <summary>
    ///     Resume without arming: job interrupted by an API restart (not stopped by someone, nor failed), resumed from
    ///     the interface (not by a token) by the person who started it, before the deadline (<see cref="ResumeDeadline" />).
    /// </summary>
    public static bool ResumeKeepsArming(JobDto stored, string? userId, bool viaToken, DateTimeOffset now, TimeSpan max) =>
        stored.State == JobState.Interrupted && !viaToken && IsRequester(stored, userId) && now < ResumeDeadline(stored, max);

    /// <summary>Answer without arming (question, "Retry", "Continue"): running job, authorization not expired, its person answering.</summary>
    public static bool AnswersWithoutArming(JobDto job, string? userId, DateTimeOffset now) =>
        !job.IsFinished && job.ArmedUntil > now && IsRequester(job, userId);

    private static bool IsRequester(JobDto job, string? userId) =>
        userId is { Length: > 0 } && string.Equals(job.RequestedById, userId, StringComparison.Ordinal);
}
