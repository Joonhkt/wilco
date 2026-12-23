using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Name of a person on display (pure core): an automatic account (empty, or named in <c>automatic</c>) becomes "Automatic";
///     a "firstname.lastname" login, with or without domain ("sophie.laurent@example.com"), becomes "Sophie Laurent"; the rest is
///     kept as is ("jdupont", "Karim Benali").
/// </summary>
public static class PersonNames
{
    private static readonly CultureInfo _French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly char[] _Separators = [',', ';', ' '];

    /// <summary>Displayed name of <paramref name="who" />.</summary>
    /// <param name="who">Login, address or name.</param>
    /// <param name="automatic">Automatic accounts, comma separated (case insensitive).</param>
    public static string Display(string? who, string? automatic = null)
    {
        var text = (who ?? "").Trim();
        if (text.Length == 0 || IsAutomatic(text, automatic))
            return Messages.Person_Automatic;
        if (text.Contains(' ', StringComparison.Ordinal))
            return text;
        var at = text.IndexOf('@', StringComparison.Ordinal);
        var local = at > 0 ? text[..at] : text;
        var parts = local.Split('.');
        return parts.Length == 2 && parts.All(p => p.Length > 1 && p.All(c => char.IsLetter(c) || c == '-'))
            ? string.Join(' ', parts.Select(p => _French.TextInfo.ToTitleCase(p.ToLower(_French))))
            : text;
    }

    /// <summary>
    ///     Proxmox author of a task in plain words: "root@pam" becomes "Proxmox" (task scheduled or launched in Proxmox), a
    ///     "compte@pve!semaphore" token becomes "Semaphore" (the tool that launched it), a "prénom.nom@pve" account becomes "Prénom Nom".
    /// </summary>
    public static string ProxmoxUser(string? user)
    {
        var text = (user ?? "").Trim();
        if (text.Length == 0)
            return Messages.Person_Automatic;
        var bang = text.IndexOf('!', StringComparison.Ordinal);
        if (bang > 0 && bang < text.Length - 1)
            return _French.TextInfo.ToTitleCase(text[(bang + 1)..].ToLower(_French));
        return string.Equals(text, "root@pam", StringComparison.OrdinalIgnoreCase) ? Messages.Person_Proxmox : Display(text);
    }

    /// <summary>Is the account automatic (in the list, ignoring case and domain)?</summary>
    public static bool IsAutomatic(string who, string? automatic)
    {
        if (string.IsNullOrWhiteSpace(automatic))
            return false;
        var at = who.IndexOf('@', StringComparison.Ordinal);
        var local = at > 0 ? who[..at] : who;
        return automatic.Split(_Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(a => string.Equals(a, who, StringComparison.OrdinalIgnoreCase) || string.Equals(a, local, StringComparison.OrdinalIgnoreCase));
    }
}
