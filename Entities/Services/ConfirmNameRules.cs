using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Name retyped to confirm a heavy action (a single rule: screen, API, Claude Code): surrounding spaces ignored, any case;
///     for a VM, its number also works. Arming still protects production. EVERY comparison of a retyped name goes through here:
///     the button of <c>ConfirmDialog</c> and of <c>OperationTargetCard</c>, the pure rules (deletion, SDN, node, partner…) and each
///     API check; a separate check would enable a button that the API refuses.
/// </summary>
public static class ConfirmNameRules
{
    /// <summary>Is the retyped name the expected one (any case)?</summary>
    public static bool Matches(string? typed, string name) =>
        !string.IsNullOrWhiteSpace(typed) && string.Equals(typed.Trim(), name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Is the retyped name that of the VM (any case) or its number?</summary>
    public static bool MatchesGuest(string? typed, string name, int vmId) =>
        Matches(typed, name) || (!string.IsNullOrWhiteSpace(typed) && typed.Trim() == vmId.ToString(CultureInfo.InvariantCulture));
}
