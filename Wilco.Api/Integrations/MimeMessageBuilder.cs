using System.Globalization;
using System.Text;
using Entities.Localization;

namespace Wilco.Api.Integrations;

/// <summary>Mail to send: recipients, subject, text and HTML body.</summary>
public sealed record OutgoingMail
{
    public required IReadOnlyList<string> To { get; init; }
    public required string Subject { get; init; }
    public required string Text { get; init; }
    public required string Html { get; init; }

    /// <summary>Reply address, if it is not the sender (e.g. the person behind a request to the administrators).</summary>
    public string? ReplyTo { get; init; }

    /// <summary>Images referenced by the HTML as "cid:{Id}" (rings of the report mail): the message becomes multipart/related.</summary>
    public IReadOnlyList<MailImage> Images { get; init; } = [];
}

/// <summary>Inline image of a mail (PNG).</summary>
public sealed record MailImage(string Id, byte[] Png);

/// <summary>
///     Pure core: MIME message (RFC 5322, 2045, 2047) multipart/alternative text + HTML, in UTF-8 encoded as base64 in lines of 76
///     characters. The whole message is ASCII: neither 8BITMIME nor "dot-stuffing" is needed on the server side; non-ASCII
///     headers (subject, sender name) become "B" encoded words.
/// </summary>
internal static class MimeMessageBuilder
{
    /// <summary>Length of an encoded word (RFC 2047: 75 characters at most): 45 bytes give 60 base64 characters.</summary>
    private const int EncodedWordBytes = 45;

    public static string Build(string fromAddress, string? fromName, OutgoingMail mail, DateTimeOffset date, string messageId, string boundary)
    {
        var builder = new StringBuilder();
        Header(builder, "Date", Date(date));
        Header(builder, "From", Mailbox(fromAddress, fromName));
        Header(builder, "To", string.Join(", ", mail.To.Select(SingleLine)));
        if (!string.IsNullOrWhiteSpace(mail.ReplyTo))
            Header(builder, "Reply-To", SingleLine(mail.ReplyTo));
        Header(builder, "Subject", EncodeText(SingleLine(mail.Subject)));
        Header(builder, "Message-ID", $"<{messageId}>");
        Header(builder, "MIME-Version", "1.0");
        // Automatic message (RFC 3834): no out-of-office auto-reply in return.
        Header(builder, "Auto-Submitted", "auto-generated");
        Header(builder, "X-Mailer", EncodeText(SingleLine(AppIdentity.Name)));
        if (mail.Images.Count == 0)
        {
            Header(builder, "Content-Type", $"multipart/alternative; boundary=\"{boundary}\"");
            builder.Append("\r\n");
            Alternative(builder, boundary, mail);
            return builder.ToString();
        }

        // Inline images: multipart/related { multipart/alternative { text, HTML }, image/png… }.
        var related = boundary + "_r";
        Header(builder, "Content-Type", $"multipart/related; type=\"multipart/alternative\"; boundary=\"{related}\"");
        builder.Append("\r\n");
        builder.Append("--").Append(related).Append("\r\n");
        Header(builder, "Content-Type", $"multipart/alternative; boundary=\"{boundary}\"");
        builder.Append("\r\n");
        Alternative(builder, boundary, mail);
        foreach (var image in mail.Images)
        {
            var id = SingleLine(image.Id);
            builder.Append("--").Append(related).Append("\r\n");
            Header(builder, "Content-Type", $"image/png; name=\"{id}.png\"");
            Header(builder, "Content-Transfer-Encoding", "base64");
            Header(builder, "Content-ID", $"<{id}>");
            Header(builder, "Content-Disposition", $"inline; filename=\"{id}.png\"");
            builder.Append("\r\n");
            builder.Append(Convert.ToBase64String(image.Png, Base64FormattingOptions.InsertLineBreaks)).Append("\r\n");
        }

        builder.Append("--").Append(related).Append("--\r\n");
        return builder.ToString();
    }

    private static void Alternative(StringBuilder builder, string boundary, OutgoingMail mail)
    {
        Part(builder, boundary, "text/plain", mail.Text);
        Part(builder, boundary, "text/html", mail.Html);
        builder.Append("--").Append(boundary).Append("--\r\n");
    }

    /// <summary>Date in RFC 5322 format: "Sat, 03 Oct 2026 10:12:00 +0200".</summary>
    internal static string Date(DateTimeOffset date)
    {
        var offset = date.Offset;
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        var abs = offset.Duration();
        return date.ToString("ddd, dd MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture)
               + string.Create(CultureInfo.InvariantCulture, $"{sign}{abs.Hours:00}{abs.Minutes:00}");
    }

    /// <summary>"Name" &lt;address&gt;: name in quotes if it is ASCII, encoded word otherwise.</summary>
    internal static string Mailbox(string address, string? name)
    {
        var display = string.IsNullOrWhiteSpace(name) ? null : SingleLine(name).Trim();
        if (display is null)
            return $"<{SingleLine(address)}>";
        var shown = IsPlainAscii(display)
            ? "\"" + display.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : EncodeText(display);
        return $"{shown} <{SingleLine(address)}>";
    }

    /// <summary>Header text: as is if it is printable ASCII, otherwise a folded sequence of encoded words (UTF-8, base64).</summary>
    internal static string EncodeText(string text)
    {
        if (IsPlainAscii(text) && text.Length <= 900 && !text.Contains("=?", StringComparison.Ordinal))
            return text;

        // An encoded word never splits a character (surrogate pairs included).
        var words = new List<string>();
        var chunk = new StringBuilder();
        var bytes = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var size = Encoding.UTF8.GetByteCount(element);
            if (bytes + size > EncodedWordBytes && chunk.Length > 0)
            {
                words.Add(Word(chunk.ToString()));
                chunk.Clear();
                bytes = 0;
            }

            chunk.Append(element);
            bytes += size;
        }

        if (chunk.Length > 0)
            words.Add(Word(chunk.ToString()));
        return string.Join("\r\n ", words);

        static string Word(string value) => "=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "?=";
    }

    /// <summary>Line breaks removed: a header cannot inject another one.</summary>
    internal static string SingleLine(string value) =>
        value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();

    /// <summary>Canonical line endings (CRLF) of a text body.</summary>
    internal static string CanonicalLines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static bool IsPlainAscii(string value) => value.All(c => c is >= ' ' and <= '~');

    private static void Header(StringBuilder builder, string name, string value) => builder.Append(name).Append(": ").Append(value).Append("\r\n");

    private static void Part(StringBuilder builder, string boundary, string mediaType, string content)
    {
        builder.Append("--").Append(boundary).Append("\r\n");
        Header(builder, "Content-Type", $"{mediaType}; charset=utf-8");
        Header(builder, "Content-Transfer-Encoding", "base64");
        builder.Append("\r\n");
        builder.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(CanonicalLines(content)), Base64FormattingOptions.InsertLineBreaks));
        builder.Append("\r\n");
    }
}
