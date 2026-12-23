using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     "Ignore" request of a Health alert, shared by the window and the API (which always revalidates): known key, reason and
///     scope, comment mandatory for an accepted risk, duration among those proposed (or until further notice).
/// </summary>
public static class HealthDecisionValidator
{
    /// <summary>Maximum length of the comment.</summary>
    public const int MaxCommentLength = 500;

    /// <param name="request">Request.</param>
    /// <param name="allowedDays">Proposed durations ("sante.ignorer.*" settings).</param>
    /// <returns>The error message, null if the request is valid.</returns>
    public static string? Validate(HealthIgnoreRequest request, IReadOnlyCollection<int> allowedDays)
    {
        if (string.IsNullOrWhiteSpace(request.Key) || request.Key.Length > HealthAlertRules.MaxKeyLength)
            return Messages.HealthDecision_Validation_Key;
        if (!Enum.IsDefined(request.Reason))
            return Messages.HealthDecision_Validation_Reason;
        if (!Enum.IsDefined(request.Scope))
            return Messages.HealthDecision_Validation_Scope;
        if (request.Reason == HealthIgnoreReason.Resolved && request.Scope != HealthIgnoreScope.Alert)
            return Messages.HealthDecision_Validation_ResolvedScope;
        if (request.Comment is { Length: > MaxCommentLength })
            return Messages.HealthDecision_Validation_CommentLength;
        if (CommentRequired(request.Reason) && string.IsNullOrWhiteSpace(request.Comment))
            return Messages.HealthDecision_Validation_CommentRequired;
        if (request.Days is { } days && !allowedDays.Contains(days))
            return Messages.HealthDecision_Validation_Days;
        return null;
    }

    /// <summary>An accepted risk is justified: comment mandatory (optional for the other reasons).</summary>
    public static bool CommentRequired(HealthIgnoreReason reason) => reason == HealthIgnoreReason.AcceptedRisk;
}
