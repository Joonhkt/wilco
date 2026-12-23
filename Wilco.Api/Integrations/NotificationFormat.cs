using System.Text;
using Entities.Services;

namespace Wilco.Api.Integrations;

/// <summary>Detail line of a notification ("Demandeur : Julie Martin").</summary>
public sealed record NotificationFact(string Label, string Value);

/// <summary>
///     Pure core: content of the notifications from plain text (text and HTML mail, ticket description) and absolute link to
///     the object. The HTML of the mails carries its styles inline, colors included: mail clients ignore the application's style sheets and
///     CSS variables.
/// </summary>
internal static class NotificationFormat
{
    /// <summary>
    ///     Absolute link to the object: an http(s) URL as is, an application path ("/lab/…") resolved against its public
    ///     address, otherwise null (no link in the message).
    /// </summary>
    public static string? AbsoluteLink(string? publicUrl, string? link) => AbsoluteLinkRules.Absolute(publicUrl, link);

    /// <summary>Text body: the text, the details, the link, then the footer (after the signature separator "-- ").</summary>
    public static string Text(string body, IReadOnlyList<NotificationFact> facts, string? link, string linkLabel, string footer)
    {
        var builder = new StringBuilder(body.Trim());
        if (facts.Count > 0)
        {
            builder.Append("\n\n");
            foreach (var fact in facts)
                builder.Append(fact.Label).Append(" : ").Append(fact.Value).Append('\n');
        }
        else
            builder.Append('\n');

        if (link is not null)
            builder.Append('\n').Append(linkLabel).Append(" : ").Append(link).Append('\n');
        return builder.Append("\n-- \n").Append(footer).Append('\n').ToString();
    }

    /// <summary>HTML body: title, escaped text (paragraphs and line breaks kept), details, button to the object, footer.</summary>
    public static string Html(string title, string body, IReadOnlyList<NotificationFact> facts, string? link, string linkLabel, string footer)
    {
        var builder = new StringBuilder();
        builder.Append("<!DOCTYPE html><html lang=\"").Append(Entities.Localization.ResourceTexts.Current).Append("\"><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title></head>")
            .Append("<body style=\"margin:0;padding:24px;background:").Append(MailPalette.Current.Page)
            .Append(";font-family:'Segoe UI',Arial,sans-serif;color:#1f2933;\">")
            .Append("<div style=\"max-width:640px;margin:0 auto;background:#ffffff;border:1px solid #dfe3e8;border-radius:8px;padding:24px;\">")
            .Append("<h1 style=\"margin:0 0 16px;font-size:18px;\">").Append(E(title)).Append("</h1>")
            .Append(Paragraphs(body, "margin:0 0 12px;font-size:14px;line-height:1.5;"));
        if (facts.Count > 0)
        {
            builder.Append("<table style=\"margin:8px 0 16px;border-collapse:collapse;font-size:14px;\">");
            foreach (var fact in facts)
                builder.Append("<tr><td style=\"padding:2px 12px 2px 0;color:#52606d;\">").Append(E(fact.Label)).Append("</td><td style=\"padding:2px 0;\">")
                    .Append(E(fact.Value)).Append("</td></tr>");
            builder.Append("</table>");
        }

        if (link is not null)
            builder.Append("<p style=\"margin:16px 0;\"><a href=\"").Append(E(link))
                .Append("\" style=\"display:inline-block;padding:8px 16px;border-radius:6px;background:").Append(MailPalette.Current.Accent)
                .Append(";color:#ffffff;text-decoration:none;\">")
                .Append(E(linkLabel)).Append("</a></p>");
        return builder.Append("<p style=\"margin:24px 0 0;font-size:12px;color:#7b8794;\">").Append(E(footer)).Append("</p></div></body></html>").ToString();
    }

    /// <summary>HTML description of an Odoo ticket (Html field of the helpdesk): text, details, link to the object.</summary>
    public static string TicketHtml(string body, IReadOnlyList<NotificationFact> facts, string? link, string linkLabel)
    {
        var builder = new StringBuilder(Paragraphs(body, null));
        if (facts.Count > 0)
        {
            builder.Append("<ul>");
            foreach (var fact in facts)
                builder.Append("<li><strong>").Append(E(fact.Label)).Append("</strong> : ").Append(E(fact.Value)).Append("</li>");
            builder.Append("</ul>");
        }

        if (link is not null)
            builder.Append("<p><a href=\"").Append(E(link)).Append("\">").Append(E(linkLabel)).Append("</a></p>");
        return builder.ToString();
    }

    /// <summary>Single-line text (title, subject): line breaks replaced with spaces.</summary>
    public static string SingleLine(string value) => string.Join(' ', value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string Paragraphs(string body, string? style)
    {
        var builder = new StringBuilder();
        var normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        foreach (var paragraph in normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            builder.Append(style is null ? "<p>" : $"<p style=\"{style}\">");
            builder.Append(string.Join("<br>", paragraph.Split('\n').Select(line => E(line.TrimEnd()))));
            builder.Append("</p>");
        }

        return builder.ToString();
    }

    /// <summary>HTML escaping of the special characters only: accented letters stay as they are (UTF-8 document).</summary>
    internal static string E(string value)
    {
        var builder = new StringBuilder(value.Length + 16);
        foreach (var c in value)
        {
            switch (c)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                case '"':
                    builder.Append("&quot;");
                    break;
                case '\'':
                    builder.Append("&#39;");
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        return builder.ToString();
    }
}
