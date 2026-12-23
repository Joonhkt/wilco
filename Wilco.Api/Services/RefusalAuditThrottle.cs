using Entities.Localization;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Repeated refusals grouped in the audit (<see cref="RefusalAuditGate" />): one audit per IP address (or per person: API rate
///     outside /mcp), per kind of refusal and per "securite.refus.regroupement" window.
/// </summary>
public sealed class RefusalAuditThrottle(ISettingsService settings, TimeProvider time)
{
    /// <summary>Kind of refusal: unknown token (all grouped), call without token, rate exceeded; a known token has its own key.</summary>
    public const string UnknownToken = "jeton-inconnu";

    public const string NoToken = "sans-jeton";
    public const string RateLimited = "debit";

    /// <summary>API rate outside /mcp exceeded (<see cref="AdmitPerson" />).</summary>
    public const string ApiRateLimited = "debit-api";

    private readonly RefusalAuditGate _Gate = new();

    /// <summary>Null: refusal counted, not audited; otherwise to be audited, with the number of refusals grouped since the previous one.</summary>
    public int? Admit(HttpContext? context, string kind) => AdmitKey(context?.Connection.RemoteIpAddress?.ToString() ?? "?", kind);

    /// <summary>
    ///     Same grouping, per person: the interface calls the API for everyone from the same address, a person who exceeds the
    ///     rate does not mask the others.
    /// </summary>
    public int? AdmitPerson(string userId, string kind) => AdmitKey("personne:" + userId, kind);

    private int? AdmitKey(string who, string kind) =>
        _Gate.Admit($"{who}|{kind}", time.GetUtcNow(), TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ApiTokenSettings.RefusalGroupSeconds))));

    /// <summary>End of the audit detail: refusals grouped since the previous audited one (nothing if there are none).</summary>
    public static AuditDetail? GroupedDetail(int grouped) => grouped > 0
        ? AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_GroupedRefusals), grouped)
        : null;
}
