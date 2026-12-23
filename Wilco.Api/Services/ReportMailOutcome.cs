using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Outcome of sending the report by email, kept in the database as a code ("sent", "failed: detail"…): the readable text is built at
///     display time, in the person's language, and not in that of the background that writes the row. Rows written before the code keep their text.
/// </summary>
internal static class ReportMailOutcome
{
    public const string Sent = "sent";
    public const string Running = "running";
    public const string FirstStart = "first-start";
    private const string FailedPrefix = "failed: ";
    private const string SkippedPrefix = "skipped: ";

    /// <summary>Values that say "sent": the code, and the French text written before the codes.</summary>
    public static readonly string[] SentValues = [Sent, "envoyé"];

    public static string Failed(string detail) => FailedPrefix + detail;

    public static string Skipped(string detail) => SkippedPrefix + detail;

    /// <summary>Failure or skipped send: another attempt for the same slot may go.</summary>
    public static bool IsRetryable(string stored) =>
        stored is not null && (stored.StartsWith(FailedPrefix, StringComparison.Ordinal) || stored.StartsWith(SkippedPrefix, StringComparison.Ordinal));

    /// <summary>
    ///     Outcome and figures of a send whose slot is reserved, whatever happens: a send that throws (even a cancellation during the API
    ///     shutdown) gives "failed" without figures, never an exception that would leave the reserved row "running".
    /// </summary>
    public static async Task<(string Outcome, string Figures)> OfAsync(Func<Task<(string Outcome, string Figures)>> send, Action<Exception> onError)
    {
        try
        {
            return await send();
        }
        catch (Exception ex)
        {
            onError(ex);
            return (Failed(ex.Message), "{}");
        }
    }

    /// <summary>Readable text in the current language; an old row (already a text) is returned as is.</summary>
    public static string Display(string stored) => stored switch
    {
        Sent => Messages.Rapport_Envoi_Envoye,
        Running => Messages.Rapport_Envoi_EnCours,
        FirstStart => Messages.Rapport_Envoi_PremierDemarrage,
        _ when stored.StartsWith(FailedPrefix, StringComparison.Ordinal) => F(Messages.Rapport_Envoi_Echec, stored[FailedPrefix.Length..]),
        _ when stored.StartsWith(SkippedPrefix, StringComparison.Ordinal) => F(Messages.Rapport_Envoi_NonEnvoye, stored[SkippedPrefix.Length..]),
        _ => stored
    };
}
