using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Contacts of a client (pure core), read from the free text of its record or its Semaphore environment: one contact per line (or per
///     ";"), with the email address and phone number recognized wherever they are, the role in parentheses or after the name
///     ("Julie Martin (DSI) 06 39 98 56 78", "Paul Lenoir · astreinte · 06 39 98 54 32 · paul@example.com").
/// </summary>
public static partial class ClientContacts
{
    public static IReadOnlyList<ClientContactDto> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        return
        [
            .. text.Split(['\n', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Line).OfType<ClientContactDto>()
        ];
    }

    private static ClientContactDto? Line(string line)
    {
        var rest = line;
        var email = EmailRegex().Match(rest) is { Success: true } e ? e.Value : null;
        if (email is not null)
            rest = rest.Replace(email, " ", StringComparison.Ordinal);
        var phone = PhoneRegex().Match(rest) is { Success: true } p ? TextRules.Spaces().Replace(p.Value.Trim(), " ") : null;
        if (phone is not null)
            rest = PhoneRegex().Replace(rest, " ", 1);
        string? role = null;
        if (RoleRegex().Match(rest) is { Success: true } r)
        {
            role = r.Groups["role"].Value.Trim();
            rest = rest.Remove(r.Index, r.Length);
        }

        var parts = SeparatorRegex().Split(rest).Select(s => s.Trim(' ', ',', ':', '-', '–', '·')).Where(s => s.Length > 0).ToList();
        var name = parts.FirstOrDefault() ?? email?.Split('@')[0] ?? phone;
        if (name is null)
            return null;
        role ??= parts.Skip(1).FirstOrDefault();
        return new ClientContactDto(name, PersonInitials.Of(name), string.IsNullOrEmpty(role) ? null : role, phone, email);
    }

    /// <summary>"tel:" link of a number (digits and "+" only).</summary>
    public static string TelLink(string phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        return "tel:" + new string([.. phone.Where(c => char.IsDigit(c) || c == '+')]);
    }

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\+?\d[\d .\-]{7,}\d")]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"\((?<role>[^)]+)\)")]
    private static partial Regex RoleRegex();

    [GeneratedRegex(@"\s+[-–·,:]\s+|\s*[·,]\s*")]
    private static partial Regex SeparatorRegex();
}
