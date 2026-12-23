using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Demo mailbox: small SMTP server (RFC 5321) that accepts and keeps messages (EHLO/HELO, AUTH PLAIN/LOGIN, MAIL, RCPT, DATA, RSET,
///     NOOP, QUIT; no STARTTLS). Readable through GET /mail/messages. Port FAKEPVE_SMTP_PORT (2525), or a free port in tests
///     (<see cref="Port" /> after startup).
/// </summary>
public sealed class FakeSmtpServer(FakeServicesOptions options, FakeServicesState state, ILogger<FakeSmtpServer> logger) : BackgroundService
{
    private const int MaxMessageBytes = 10 * 1024 * 1024;

    private TcpListener? _Listener;

    /// <summary>Effective listening port (0 if the server is not started).</summary>
    public int Port { get; private set; }

    private bool RequiresAuth => !string.IsNullOrEmpty(options.SmtpUser);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.SmtpPort < 0)
            return Task.CompletedTask;
        _Listener = new TcpListener(IPAddress.Parse(options.SmtpBindAddress), options.SmtpPort);
        _Listener.Start();
        Port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
        logger.LogWarning("Faux serveur SMTP en écoute sur le port {Port}", Port);
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _Listener?.Stop();
        await base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _Listener?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_Listener is null)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _Listener.AcceptTcpClientAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                logger.LogWarning("Connexion SMTP refusée : {Message}", ex.Message);
                continue;
            }

            _ = Task.Run(() => SessionAsync(client, stoppingToken), CancellationToken.None);
        }
    }

    private async Task SessionAsync(TcpClient client, CancellationToken stoppingToken)
    {
        using var connection = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        try
        {
            var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.Latin1, false, 4096, leaveOpen: true);
            await using var writer = new StreamWriter(stream, Encoding.ASCII, 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 smtp.example.com ESMTP");

            string? from = null;
            var to = new List<string>();
            var authenticated = !RequiresAuth;
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                var space = line.IndexOf(' ', StringComparison.Ordinal);
                var verb = (space < 0 ? line : line[..space]).ToUpperInvariant();
                var argument = space < 0 ? "" : line[(space + 1)..].Trim();
                switch (verb)
                {
                    case "EHLO":
                        await writer.WriteAsync("250-smtp.example.com\r\n250-8BITMIME\r\n250-SIZE 10485760\r\n250-AUTH PLAIN LOGIN\r\n250 HELP\r\n");
                        break;
                    case "HELO":
                        await writer.WriteLineAsync("250 smtp.example.com");
                        break;
                    case "AUTH":
                        authenticated = await AuthenticateAsync(argument, reader, writer, ct) || authenticated;
                        break;
                    case "MAIL" when !authenticated:
                        await writer.WriteLineAsync("530 5.7.0 Authentication required");
                        break;
                    case "MAIL":
                        from = Address(argument, "FROM:");
                        to.Clear();
                        await writer.WriteLineAsync(from is null ? "501 5.1.7 Bad sender address syntax" : "250 2.1.0 Ok");
                        break;
                    case "RCPT" when from is null:
                        await writer.WriteLineAsync("503 5.5.1 Error: need MAIL command");
                        break;
                    case "RCPT":
                        var recipient = Address(argument, "TO:");
                        if (recipient is null)
                            await writer.WriteLineAsync("501 5.1.3 Bad recipient address syntax");
                        else
                        {
                            to.Add(recipient);
                            await writer.WriteLineAsync("250 2.1.5 Ok");
                        }

                        break;
                    case "DATA" when to.Count == 0:
                        await writer.WriteLineAsync("554 5.5.1 Error: no valid recipients");
                        break;
                    case "DATA":
                        await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                        var data = await ReadDataAsync(reader, ct);
                        if (data is null)
                        {
                            await writer.WriteLineAsync("552 5.3.4 Message size exceeds fixed limit");
                            return;
                        }

                        var id = state.AddMail(from!, [.. to], data);
                        await writer.WriteLineAsync($"250 2.0.0 Ok: queued as {id}");
                        from = null;
                        to.Clear();
                        break;
                    case "RSET":
                        from = null;
                        to.Clear();
                        await writer.WriteLineAsync("250 2.0.0 Ok");
                        break;
                    case "NOOP":
                        await writer.WriteLineAsync("250 2.0.0 Ok");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 2.0.0 Bye");
                        return;
                    case "STARTTLS":
                        await writer.WriteLineAsync("454 4.7.0 TLS not available");
                        break;
                    default:
                        await writer.WriteLineAsync("502 5.5.2 Error: command not recognized");
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Client gone or timeout: nothing to keep.
        }
    }

    /// <summary>AUTH PLAIN (with or without an initial response) or AUTH LOGIN; true if the credentials are accepted.</summary>
    private async Task<bool> AuthenticateAsync(string argument, StreamReader reader, StreamWriter writer, CancellationToken ct)
    {
        var parts = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var mechanism = parts.Length > 0 ? parts[0].ToUpperInvariant() : "";
        string? user;
        string? password;
        if (mechanism == "PLAIN")
        {
            var initial = parts.Length > 1 ? parts[1] : null;
            if (initial is null)
            {
                await writer.WriteLineAsync("334 ");
                initial = await reader.ReadLineAsync(ct);
            }

            var fields = Decode(initial)?.Split('\0');
            (user, password) = fields is { Length: 3 } ? (fields[1], fields[2]) : (null, null);
        }
        else if (mechanism == "LOGIN")
        {
            await writer.WriteLineAsync("334 VXNlcm5hbWU6");
            user = Decode(await reader.ReadLineAsync(ct));
            await writer.WriteLineAsync("334 UGFzc3dvcmQ6");
            password = Decode(await reader.ReadLineAsync(ct));
        }
        else
        {
            await writer.WriteLineAsync("504 5.5.4 Unrecognized authentication type");
            return false;
        }

        var accepted = user is not null && password is not null && (!RequiresAuth || (user == options.SmtpUser && password == options.SmtpPassword));
        await writer.WriteLineAsync(accepted ? "235 2.7.0 Authentication successful" : "535 5.7.8 Error: authentication failed");
        return accepted;
    }

    /// <summary>Lines up to "." alone, leading dots removed (RFC 5321 §4.5.2); null beyond the allowed size.</summary>
    private static async Task<string?> ReadDataAsync(StreamReader reader, CancellationToken ct)
    {
        var builder = new StringBuilder();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line == ".")
                return builder.ToString();
            builder.Append(line.StartsWith('.') ? line[1..] : line).Append("\r\n");
            if (builder.Length > MaxMessageBytes)
                return null;
        }

        throw new IOException("Connexion fermée pendant DATA");
    }

    private static string? Address(string argument, string prefix)
    {
        if (!argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var value = argument[prefix.Length..].Trim();
        var end = value.IndexOf('>', StringComparison.Ordinal);
        return value.StartsWith('<') && end > 0 ? value[1..end] : null;
    }

    private static string? Decode(string? base64)
    {
        try
        {
            return base64 is null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim()));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>Minimal reading of a received mail: subject (RFC 2047 encoded words decoded) and first text/plain part decoded.</summary>
internal static partial class FakeMailParser
{
    public static (string Subject, string? Text) Parse(string raw)
    {
        var (headers, body) = Split(raw);
        var subject = DecodeWords(Header(headers, "Subject") ?? "");
        return (subject, TextOf(headers, body));
    }

    private static string? TextOf(string headers, string body)
    {
        var contentType = Header(headers, "Content-Type") ?? "text/plain";
        if (contentType.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) && BoundaryRegex().Match(contentType) is { Success: true } match)
        {
            var boundary = "--" + match.Groups["b"].Value;
            foreach (var part in body.Split(boundary).Skip(1))
            {
                if (part.StartsWith("--", StringComparison.Ordinal))
                    break;
                var (partHeaders, partBody) = Split(part.TrimStart('\r', '\n'));
                if (TextOf(partHeaders, partBody) is { } text && (Header(partHeaders, "Content-Type") ?? "text/plain").StartsWith("text/plain", StringComparison.OrdinalIgnoreCase))
                    return text;
            }

            return null;
        }

        if (!contentType.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase))
            return null;
        var encoding = Header(headers, "Content-Transfer-Encoding")?.Trim().ToUpperInvariant();
        try
        {
            return encoding switch
            {
                "BASE64" => Encoding.UTF8.GetString(Convert.FromBase64String(string.Concat(body.Where(c => !char.IsWhiteSpace(c))))),
                "QUOTED-PRINTABLE" => DecodeQuotedPrintable(body),
                // 8bit: the session reads in Latin-1 (one byte = one character); the text is UTF-8.
                _ => body.Any(c => c > 127) ? Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(body)) : body
            };
        }
        catch (FormatException)
        {
            return body;
        }
    }

    /// <summary>Quoted-printable (RFC 2045): "=XX" is a UTF-8 byte, "=" at the end of a line joins the lines.</summary>
    internal static string DecodeQuotedPrintable(string body)
    {
        var bytes = new List<byte>(body.Length);
        var text = body.Replace("=\r\n", "", StringComparison.Ordinal).Replace("=\n", "", StringComparison.Ordinal);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '=' && i + 2 < text.Length && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            {
                bytes.Add(value);
                i += 2;
            }
            else
                bytes.AddRange(Encoding.UTF8.GetBytes(text[i].ToString()));
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    private static (string Headers, string Body) Split(string message)
    {
        var index = message.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return index < 0 ? (message, "") : (message[..index], message[(index + 4)..]);
    }

    /// <summary>Unfolded header (continuation lines start with a space).</summary>
    private static string? Header(string headers, string name)
    {
        var unfolded = headers.Replace("\r\n ", " ", StringComparison.Ordinal).Replace("\r\n\t", " ", StringComparison.Ordinal);
        foreach (var line in unfolded.Split("\r\n"))
        {
            if (line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
                return line[(name.Length + 1)..].Trim();
        }

        return null;
    }

    private static string DecodeWords(string value) =>
        // Spaces between two encoded words do not count (RFC 2047 §6.2).
        EncodedWordRegex().Replace(SpaceBetweenWordsRegex().Replace(value, "?==?"), m =>
        {
            var bytes = m.Groups["e"].Value.Equals("B", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(m.Groups["t"].Value)
                : Encoding.Latin1.GetBytes(Regex.Replace(m.Groups["t"].Value.Replace('_', ' '), "=([0-9A-Fa-f]{2})",
                    h => ((char)Convert.ToByte(h.Groups[1].Value, 16)).ToString()));
            return Encoding.GetEncoding(m.Groups["c"].Value).GetString(bytes);
        });

    [GeneratedRegex("boundary=\"?(?<b>[^\";]+)\"?", RegexOptions.IgnoreCase)]
    private static partial Regex BoundaryRegex();

    [GeneratedRegex(@"=\?(?<c>[^?]+)\?(?<e>[BbQq])\?(?<t>[^?]*)\?=")]
    private static partial Regex EncodedWordRegex();

    [GeneratedRegex(@"\?=\s+=\?")]
    private static partial Regex SpaceBetweenWordsRegex();
}
