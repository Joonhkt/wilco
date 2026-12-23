using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Target CPU of a node (Load report), shared by the UI and the API (which always revalidates).</summary>
public static class LoadCpuTargetValidator
{
    /// <summary>Refusal message, or null: a model without hidden characters, and at least as many threads as cores.</summary>
    public static string? Check(LoadCpuTargetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Model) || request.Threads < request.Cores)
            return Messages.Load_CpuTarget_Invalid;
        return HiddenCharacters.In(request.Model) ? Messages.Rapport_Refus_CaracteresCaches : null;
    }
}
