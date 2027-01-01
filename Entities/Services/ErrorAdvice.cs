using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     What to do after an error: the message says what broke, this line says what to do, according to the error
///     code; without a known code, no line (nothing is made up). Pure core, tested.
/// </summary>
public static class ErrorAdvice
{
    /// <summary>
    ///     Like <see cref="For(string?)" />, except when the message already says whom to ask ("Demandez-la à un administrateur"): the same
    ///     instruction is not written twice.
    /// </summary>
    public static string? For(string? code, string? message) =>
        message is not null && (message.Contains("Demandez", StringComparison.Ordinal) || message.Contains("Ask an administrator", StringComparison.Ordinal))
            ? null
            : For(code);

    /// <summary>The "what to do" line of an error, or null when the message is enough.</summary>
    public static string? For(string? code) => code switch
    {
        ApiErrorCodes.ProxmoxUnreachable => T("Vérifiez que le serveur répond, puis réessayez."),
        ApiErrorCodes.TransportError => T("Vérifiez la connexion, puis réessayez."),
        ApiErrorCodes.ProxmoxAuthFailed => T("Le jeton est refusé : corrigez-le dans les réglages du datacenter."),
        ApiErrorCodes.Unauthorized => T("Reconnectez-vous, puis réessayez."),
        ApiErrorCodes.Forbidden => T("Demandez ce droit à un administrateur."),
        ApiErrorCodes.RateLimited => T("Trop de demandes : attendez quelques secondes, puis réessayez."),
        ApiErrorCodes.DatacenterLocked => T("Le datacenter est verrouillé : armez-le pour agir."),
        ApiErrorCodes.ArmingCodeRequired or ApiErrorCodes.ArmingCodeWrong or ApiErrorCodes.ArmingCodeExpired => T("Saisissez un code d'armement valide."),
        ApiErrorCodes.GuestBusy => T("La VM est occupée : attendez la fin de sa tâche, puis relancez."),
        ApiErrorCodes.DatabaseUnavailable or ApiErrorCodes.ConnectorUnavailable or ApiErrorCodes.InternalError =>
            T("Réessayez ; si cela dure, ouvrez les détails techniques pour le support."),
        ApiErrorCodes.ProxmoxError => T("Lisez les détails techniques, corrigez, puis relancez le geste."),
        ModuleErrorCodes.OutcomeUnknown => T("Ne recommencez pas : regardez d'abord sur le service ce qui a été fait."),
        _ => null
    };
}
