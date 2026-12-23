using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Sending of a verification code by a given means (My account). Email first; another means (SMS, Teams) is added by
///     one more implementation, registered alongside, without touching the rest.
/// </summary>
public interface IVerificationCodeSender
{
    VerificationChannel Channel { get; }

    /// <summary>Sends the code; null if it went out, otherwise the readable reason (mail not configured, server unreachable). Never the code in a
    /// log.</summary>
    Task<string?> SendAsync(string destination, string code, int minutes, AppUser author, CancellationToken ct);

    /// <summary>Can a code be sent (mail configured and active)? Otherwise the "address to check" banner is not shown.</summary>
    Task<bool> ReadyAsync(CancellationToken ct);
}

/// <summary>Code by email, through the configured mail service (in demo mode, the fake services); the notification log masks it.</summary>
internal sealed class MailVerificationCodeSender(INotificationService notifications, IIntegrationStore integrations) : IVerificationCodeSender
{
    public VerificationChannel Channel => VerificationChannel.Mail;

    public async Task<bool> ReadyAsync(CancellationToken ct) => (await integrations.GetAsync(IntegrationType.Smtp, ct)).IsReady;

    public async Task<string?> SendAsync(string destination, string code, int minutes, AppUser author, CancellationToken ct)
    {
        var result = await notifications.SendToUserAsync(destination,
            () => new NotificationText(Messages.Email_Mail_Subject, F(Messages.Email_Mail_Body, code, minutes)),
            null, author, hidden: code);
        return result.Status == NotificationStatus.Sent ? null : result.Error ?? Messages.Integration_Disabled_Smtp;
    }
}
