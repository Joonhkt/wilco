using Entities.Resources;

namespace Entities.Validation;

public static partial class ProxmoxValidator
{
    /// <summary>
    ///     Target name of an aligned bridge ("Edit" of the "Align names" window, revalidated by the API): valid bridge name, different from
    ///     the old one and absent from the node.
    /// </summary>
    public static string? AlignmentTarget(string? value, string from, IReadOnlyCollection<string> taken)
    {
        var name = value?.Trim() ?? "";
        if (!RegexPatterns.Bridge().IsMatch(name))
            return Messages.Validation_Bridge;
        return name == from || taken.Contains(name) ? Messages.Validation_BridgeTaken : null;
    }
}
