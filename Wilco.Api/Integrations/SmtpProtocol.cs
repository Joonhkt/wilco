using System.Globalization;
using System.Text;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Integrations;

/// <summary>Response of an SMTP server (RFC 5321): three-digit code and text of each line.</summary>
internal sealed record SmtpReply(int Code, IReadOnlyList<string> Lines)
{
    public string Text => string.Join(" ", Lines.Where(l => l.Length > 0));

    public override string ToString() => $"{Code} {Text}";
}

/// <summary>Pure core of the SMTP dialogue: reading responses, extensions announced by EHLO, authentication, DATA block.</summary>
internal static class SmtpProtocol
{
    /// <summary>
    ///     Address that can go out as is in MAIL FROM and RCPT TO: no line break or other control character (a second
    ///     command), no space, no angle bracket (end of the address).
    /// </summary>
    public static bool IsSafeAddress(string? address) =>
        !string.IsNullOrEmpty(address) && !address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '<' or '>');

    /// <summary>Last line of a response ("250 OK"), and not a continuation line ("250-SIZE 10240000").</summary>
    public static bool IsLastLine(string line) => line.Length < 4 || line[3] != '-';

    /// <summary>Complete response from its lines; FormatException if it is not one.</summary>
    public static SmtpReply Parse(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
            throw new FormatException(Messages.Smtp_Reply_Empty);
        var codes = new List<int>();
        foreach (var line in lines)
        {
            if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code) || code is < 200 or > 599
                || (line.Length > 3 && line[3] is not (' ' or '-')))
                throw new FormatException(F(Messages.Smtp_Reply_Unreadable, line));
            codes.Add(code);
        }

        if (codes.Distinct().Count() > 1)
            throw new FormatException(F(Messages.Smtp_Reply_Inconsistent, string.Join(" | ", lines)));
        return new SmtpReply(codes[0], lines.Select(l => l.Length > 4 ? l[4..] : "").ToList());
    }

    /// <summary>Extensions announced by EHLO (the first line is the server name): uppercase keyword → parameters.</summary>
    public static IReadOnlyDictionary<string, string> Extensions(SmtpReply ehlo)
    {
        var extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ehlo.Lines.Skip(1))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;
            // Old "AUTH=PLAIN LOGIN" syntax still sent by some servers.
            var separator = trimmed.IndexOfAny([' ', '=']);
            var keyword = (separator < 0 ? trimmed : trimmed[..separator]).ToUpperInvariant();
            var parameters = separator < 0 ? "" : trimmed[(separator + 1)..].Trim();
            extensions[keyword] = extensions.TryGetValue(keyword, out var known) && known.Length > 0 ? $"{known} {parameters}" : parameters;
        }

        return extensions;
    }

    /// <summary>Offered authentication mechanisms ("PLAIN", "LOGIN"…), in uppercase.</summary>
    public static IReadOnlySet<string> AuthMechanisms(IReadOnlyDictionary<string, string> extensions) =>
        extensions.TryGetValue("AUTH", out var parameters)
            ? parameters.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(m => m.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>AUTH PLAIN initial response (RFC 4616): base64 of "\0login\0password".</summary>
    public static string AuthPlain(string username, string password) => Base64($"\0{username}\0{password}");

    public static string Base64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    /// <summary>
    ///     Block sent after DATA: CRLF line endings, lines starting with "." doubled (RFC 5321 §4.5.2), terminated by "CRLF.CRLF".
    /// </summary>
    public static string DataBlock(string message)
    {
        var lines = MimeMessageBuilder.CanonicalLines(message).Split("\r\n");
        var builder = new StringBuilder(message.Length + 16);
        // The message ends with CRLF: the last "line" is empty and is not written.
        var count = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        for (var i = 0; i < count; i++)
        {
            if (lines[i].StartsWith('.'))
                builder.Append('.');
            builder.Append(lines[i]).Append("\r\n");
        }

        return builder.Append(".\r\n").ToString();
    }
}
