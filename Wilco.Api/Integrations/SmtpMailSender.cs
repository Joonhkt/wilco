using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Integrations;

/// <summary>Sending mail through the configured SMTP server.</summary>
public interface IMailSender
{
    /// <summary>Hands the mail to the server; <see cref="IntegrationException" /> (readable message, no secret) on failure.</summary>
    Task SendAsync(IntegrationSettings smtp, OutgoingMail mail, CancellationToken ct);
}

/// <summary>
///     Minimal SMTP client (RFC 5321): unencrypted, STARTTLS or TLS from the connection (SMTPS, which System.Net.Mail cannot
///     do), AUTH PLAIN or LOGIN, certificate verified by the system authorities. The timeout is that of the cancellation token.
/// </summary>
internal sealed class SmtpMailSender(TimeProvider time, ILogger<SmtpMailSender> logger) : IMailSender
{
    /// <summary>Time left to the server to answer QUIT, once the message is accepted.</summary>
    private static readonly TimeSpan _Goodbye = TimeSpan.FromSeconds(2);

    public async Task SendAsync(IntegrationSettings smtp, OutgoingMail mail, CancellationToken ct)
    {
        var host = smtp.Url;
        var port = smtp.SmtpPort;
        var endpoint = string.Create(CultureInfo.InvariantCulture, $"{host}:{port}");
        var from = smtp.Options.FromAddress ?? throw new IntegrationException(Messages.Validation_Integration_From);
        // Sender and recipients go out as is in MAIL FROM and RCPT TO: a line break there would be one more command.
        if (!SmtpProtocol.IsSafeAddress(from) || !mail.To.All(SmtpProtocol.IsSafeAddress))
            throw new IntegrationException(Messages.Validation_Integration_Email);
        var fromName = SenderName(smtp.Options.FromName);
        var message = MimeMessageBuilder.Build(from, fromName, mail, time.GetLocalNow(), MessageId(from), "=_wilco_" + Guid.NewGuid().ToString("N"));

        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, ct);
        }
        catch (SocketException ex)
        {
            throw new IntegrationException(F(Messages.Error_Integration_SmtpUnreachable, endpoint, ex.Message),
                ex.ToString(), ex);
        }

        Stream stream = tcp.GetStream();
        try
        {
            if (smtp.Options.Security == SmtpSecurity.Ssl)
                stream = await TlsAsync(stream, host, ct);

            var conversation = new SmtpConversation(stream);
            Expect(await conversation.ReadReplyAsync(ct), Messages.Smtp_What_Connection, 220);
            var extensions = await HelloAsync(conversation, ct);

            if (smtp.Options.Security == SmtpSecurity.StartTls)
            {
                if (!extensions.ContainsKey("STARTTLS"))
                    throw new IntegrationException(F(Messages.Error_Integration_SmtpNoStartTls, endpoint));
                await CommandAsync(conversation, "STARTTLS", "STARTTLS", ct, 220);
                // Nothing must follow the response before the TLS handshake (otherwise: plaintext command injection).
                if (conversation.HasBufferedData)
                    throw new IntegrationException(F(Messages.Error_Integration_SmtpRefused, "STARTTLS", Messages.Smtp_Unexpected_BeforeTls));
                stream = await TlsAsync(stream, host, ct);
                conversation = new SmtpConversation(stream);
                extensions = await HelloAsync(conversation, ct);
            }

            if (!string.IsNullOrEmpty(smtp.Username))
                await AuthenticateAsync(conversation, extensions, smtp.Username, smtp.Secret ?? "", endpoint, ct);

            await CommandAsync(conversation, $"MAIL FROM:<{from}>", F(Messages.Smtp_What_Sender, from), ct, 250);
            var refused = new List<string>();
            IntegrationException? refusal = null;
            foreach (var recipient in mail.To)
            {
                try
                {
                    await CommandAsync(conversation, $"RCPT TO:<{recipient}>", F(Messages.Smtp_What_Recipient, recipient), ct, 250, 251);
                }
                catch (IntegrationException ex)
                {
                    // One address refused does not deprive the others of the message.
                    refused.Add(recipient);
                    refusal ??= ex;
                }
            }

            if (refusal is not null && refused.Count == mail.To.Count)
                throw refusal;
            if (refusal is not null)
                logger.LogWarning("Mail « {Subject} » : destinataire(s) refusé(s) par {Server} : {Recipients} ({Reason})", mail.Subject, endpoint,
                    string.Join(", ", refused), refusal.Message);
            await CommandAsync(conversation, "DATA", "DATA", ct, 354);
            await conversation.WriteRawAsync(SmtpProtocol.DataBlock(message), ct);
            Expect(await conversation.ReadReplyAsync(ct), Messages.Smtp_What_Message, 250);
            logger.LogInformation("Mail « {Subject} » remis à {Server} pour {Count} destinataire(s)", mail.Subject, endpoint, mail.To.Count - refused.Count);

            try
            {
                using var goodbye = CancellationTokenSource.CreateLinkedTokenSource(ct);
                goodbye.CancelAfter(_Goodbye);
                await conversation.WriteLineAsync("QUIT", goodbye.Token);
                await conversation.ReadReplyAsync(goodbye.Token);
            }
            catch (Exception ex) when (ex is IOException or FormatException or SocketException or OperationCanceledException)
            {
                // The message is already accepted: a QUIT without a response changes nothing.
            }
        }
        catch (AuthenticationException ex)
        {
            throw new IntegrationException(F(Messages.Error_Integration_SmtpTls, endpoint), ex.ToString(), ex);
        }
        catch (FormatException ex)
        {
            throw new IntegrationException(F(Messages.Error_Integration_SmtpRefused, Messages.Smtp_What_Conversation, ex.Message),
                ex.ToString(), ex);
        }
        catch (Exception ex) when (ex is IOException or SocketException && !ct.IsCancellationRequested)
        {
            throw new IntegrationException(F(Messages.Error_Integration_SmtpClosed, endpoint), ex.ToString(), ex);
        }
        finally
        {
            await stream.DisposeAsync();
        }
    }

    private static async Task<IReadOnlyDictionary<string, string>> HelloAsync(SmtpConversation conversation, CancellationToken ct)
    {
        await conversation.WriteLineAsync("EHLO " + LocalName(), ct);
        var reply = await conversation.ReadReplyAsync(ct);
        if (reply.Code == 250)
            return SmtpProtocol.Extensions(reply);

        // Old server without ESMTP: HELO, with no extension (neither STARTTLS nor AUTH).
        await CommandAsync(conversation, "HELO " + LocalName(), "HELO", ct, 250);
        return new Dictionary<string, string>();
    }

    private static async Task AuthenticateAsync(SmtpConversation conversation, IReadOnlyDictionary<string, string> extensions, string username,
        string password, string endpoint, CancellationToken ct)
    {
        var mechanisms = SmtpProtocol.AuthMechanisms(extensions);
        // The authentication commands carry the secret: never repeated in an error message or a log.
        if (mechanisms.Contains("PLAIN"))
        {
            await conversation.WriteLineAsync("AUTH PLAIN " + SmtpProtocol.AuthPlain(username, password), ct);
            AuthReply(await conversation.ReadReplyAsync(ct), 235);
        }
        else if (mechanisms.Contains("LOGIN"))
        {
            await conversation.WriteLineAsync("AUTH LOGIN", ct);
            AuthReply(await conversation.ReadReplyAsync(ct), 334);
            await conversation.WriteLineAsync(SmtpProtocol.Base64(username), ct);
            AuthReply(await conversation.ReadReplyAsync(ct), 334);
            await conversation.WriteLineAsync(SmtpProtocol.Base64(password), ct);
            AuthReply(await conversation.ReadReplyAsync(ct), 235);
        }
        else
            throw new IntegrationException(F(Messages.Error_Integration_SmtpNoAuth, endpoint));
    }

    private static void AuthReply(SmtpReply reply, int expected)
    {
        if (reply.Code != expected)
            throw new IntegrationException(F(Messages.Error_Integration_SmtpAuthFailed, reply), reply.ToString());
    }

    private static async Task<SmtpReply> CommandAsync(SmtpConversation conversation, string command, string what, CancellationToken ct,
        params int[] expected)
    {
        await conversation.WriteLineAsync(command, ct);
        return Expect(await conversation.ReadReplyAsync(ct), what, expected);
    }

    private static SmtpReply Expect(SmtpReply reply, string what, params int[] expected) =>
        expected.Contains(reply.Code)
            ? reply
            : throw new IntegrationException(F(Messages.Error_Integration_SmtpRefused, what, reply), reply.ToString());

    private static async Task<SslStream> TlsAsync(Stream inner, string host, CancellationToken ct)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct);
            return ssl;
        }
        catch
        {
            await ssl.DisposeAsync();
            throw;
        }
    }

    /// <summary>Name announced by EHLO: that of the machine (a container name is a valid DNS label).</summary>
    private static string LocalName()
    {
        var name = Dns.GetHostName();
        return Uri.CheckHostName(name) == UriHostNameType.Dns ? name : Entities.Constants.Product.Id;
    }

    private static string MessageId(string from) =>
        $"{Guid.NewGuid():N}@{(from.Contains('@', StringComparison.Ordinal) ? from[(from.IndexOf('@', StringComparison.Ordinal) + 1)..] : Entities.Constants.Product.Id)}";

    /// <summary>
    ///     Sender name: the configured one, otherwise (empty, or left at the default name like the old demo) that of the application,
    ///     which follows a rename.
    /// </summary>
    internal static string SenderName(string? configured) =>
        string.IsNullOrWhiteSpace(configured) || configured.Trim() == AppIdentity.DefaultName ? AppIdentity.Name : configured;
}

/// <summary>Reading responses and writing commands on an SMTP connection (plaintext or TLS).</summary>
internal sealed class SmtpConversation(Stream stream)
{
    private const int MaxLineLength = 4096;
    private const int MaxReplyLines = 100;

    private readonly byte[] _Buffer = new byte[4096];
    private int _Start;
    private int _End;

    /// <summary>Bytes were received beyond the last response read.</summary>
    public bool HasBufferedData => _Start < _End;

    public async Task<SmtpReply> ReadReplyAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        while (true)
        {
            var line = await ReadLineAsync(ct);
            lines.Add(line);
            if (SmtpProtocol.IsLastLine(line))
                return SmtpProtocol.Parse(lines);
            if (lines.Count >= MaxReplyLines)
                throw new FormatException(Messages.Smtp_Reply_TooLong);
        }
    }

    public async Task WriteLineAsync(string line, CancellationToken ct) => await WriteRawAsync(line + "\r\n", ct);

    public async Task WriteRawAsync(string data, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(data), ct);
        await stream.FlushAsync(ct);
    }

    private async Task<string> ReadLineAsync(CancellationToken ct)
    {
        var line = new StringBuilder();
        while (true)
        {
            if (_Start == _End)
            {
                _Start = 0;
                _End = await stream.ReadAsync(_Buffer, ct);
                if (_End == 0)
                    throw new IOException("Connexion fermée par le serveur");
            }

            var b = _Buffer[_Start++];
            if (b == '\n')
                return line.ToString().TrimEnd('\r');
            line.Append((char)b);
            if (line.Length > MaxLineLength)
                throw new FormatException(Messages.Smtp_Reply_LineTooLong);
        }
    }

}
