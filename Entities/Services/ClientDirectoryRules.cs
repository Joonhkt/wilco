using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Row of the step list in the "Create the client directory" dialog, in display order.</summary>
public enum ClientDirectoryRow
{
    Directory,
    Application,
    Email,
    Groups,
    Secret,
    Portal,
}

/// <summary>What the dialog shows: form, Microsoft code, live steps, all done.</summary>
public enum ClientDirectoryView
{
    Form,
    Code,
    Steps,
    Done,
}

/// <summary>A row: status (AFaire, EnCours, Faite, Erreur), reason, and "Another account" rather than "Resume".</summary>
public sealed record ClientDirectoryRowState(ClientDirectoryRow Row, string Status, string? Reason, bool Rights);

/// <summary>
///     Pure rules of the "Client directory" card and dialog (Settings › Security › Client portal): grouping
///     of the engine's 9 steps into 6 rows, view shown, sign-in to redo, form checks and names suggested when the name is taken.
/// </summary>
public static partial class ClientDirectoryRules
{
    public const string ToDo = "AFaire";
    public const string Running = "EnCours";
    public const string Done = "Faite";
    public const string Failed = "Erreur";

    /// <summary>Choices for the secret's lifetime, in days (6, 12 and 24 months).</summary>
    public static readonly IReadOnlyList<int> SecretDays = [180, 365, 730];

    // Engine steps grouped under each displayed row (sign-ins are shown by the header, not by a row).
    private static readonly (ClientDirectoryRow Row, string[] Steps)[] _Groups =
    [
        (ClientDirectoryRow.Directory, ["Locataire"]), (ClientDirectoryRow.Application, ["Application", "Principal"]),
        (ClientDirectoryRow.Email, ["Courriel", "Parcours"]), (ClientDirectoryRow.Groups, ["Groupes"]), (ClientDirectoryRow.Secret, ["Secret"]),
    ];

    /// <summary>
    ///     The 6 rows: an error wins, then "done" if all its steps are done, "in progress" if one of them is or if it is the
    ///     first one not done while things are running. "Portal notified": done when the directory is ready and the link to the portal is open.
    /// </summary>
    public static IReadOnlyList<ClientDirectoryRowState> Rows(ClientDirectoryStateDto state, bool running)
    {
        ArgumentNullException.ThrowIfNull(state);
        var rows = new List<ClientDirectoryRowState>();
        var current = false;
        foreach (var (row, names) in _Groups)
        {
            var steps = state.Steps.Where(s => names.Contains(s.Step, StringComparer.Ordinal)).ToList();
            var error = steps.FirstOrDefault(s => s.Status == Failed);
            var status = error is not null ? Failed
                : steps.Count > 0 && steps.All(s => s.Status == Done) ? Done
                : steps.Any(s => s.Status == Running) || (running && !current) ? Running
                : ToDo;
            current |= status != Done;
            rows.Add(new ClientDirectoryRowState(row, status, error?.Reason, error?.Rights == true));
        }

        var portal = state.Ready && state.PortalConnected ? Done : state.Ready ? Running : ToDo;
        rows.Add(new ClientDirectoryRowState(ClientDirectoryRow.Portal, portal, null, false));
        return rows;
    }

    /// <summary>Nothing created yet: the card says "Not created" and the dialog opens on the form.</summary>
    public static bool NeverStarted(ClientDirectoryStateDto state) =>
        state.TenantId is null && state.Steps.All(s => s.Step == "Connexion" || s.Status == ToDo) && !state.NameTaken;

    /// <summary>Nothing left to wait for: secret renewed (renewal), or directory ready and portal connected (creation); the polling stops.</summary>
    public static bool PollingDone(ClientDirectoryStateDto state, bool renewing, bool rotated) =>
        renewing ? rotated : state.Ready && state.PortalConnected;

    /// <summary>Next step possible without a new sign-in by the operator (Azure or tenant token in memory).</summary>
    public static bool NeedsSignIn(ClientDirectoryStateDto state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Ready)
            return false;
        var tenantDone = state.Steps.Any(s => s.Step == "Locataire" && s.Status == Done);
        return tenantDone ? !state.SignedInTenant : !state.SignedIn;
    }

    /// <summary>View of the dialog: code pending, all done, name taken (back to the form), steps once launched.</summary>
    public static ClientDirectoryView View(ClientDirectoryStateDto state, bool started)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.SignIn is not null)
            return ClientDirectoryView.Code;
        if (state.Ready)
            return ClientDirectoryView.Done;
        if (state.NameTaken)
            return ClientDirectoryView.Form;
        return started || !NeverStarted(state) ? ClientDirectoryView.Steps : ClientDirectoryView.Form;
    }

    /// <summary>Sign-in refused by the operator at Microsoft (consent denied): nothing was created.</summary>
    public static bool ConsentRefused(string? signInError) =>
        signInError is not null && (signInError.Contains("access_denied", StringComparison.OrdinalIgnoreCase)
                                    || signInError.Contains("authorization_declined", StringComparison.OrdinalIgnoreCase)
                                    || signInError.Contains("declined", StringComparison.OrdinalIgnoreCase));

    /// <summary>Name of the directory: lowercase letters and digits, 1 to 26 (tenant name at Microsoft).</summary>
    public static bool NameValid(string? name) => name is not null && TenantName().IsMatch(name);

    /// <summary>Public address of the portal: a DNS host name with at least one dot (no "https://" and no path).</summary>
    public static bool HostValid(string? host) =>
        !string.IsNullOrWhiteSpace(host) && Uri.CheckHostName(host) == UriHostNameType.Dns && host.Contains('.', StringComparison.Ordinal);

    /// <summary>Host entered with or without "https://" and a trailing slash: the name alone.</summary>
    public static string HostOf(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            text = text[8..];
        else if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            text = text[7..];
        return text.TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>Pays : deux lettres.</summary>
    public static bool CountryValid(string? country) => country is { Length: 2 } && country.All(char.IsAsciiLetter);

    /// <summary>
    ///     Three names suggested when the name is taken, valid (lowercase letters and digits, 26 at most) and different from the refused name:
    ///     with the country, with "portail" in front, then with a digit.
    /// </summary>
    public static IReadOnlyList<string> Suggestions(string name, string country)
    {
        var root = new string((name ?? "").ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        if (root.Length == 0)
            root = "clients";
        string Fit(string prefix, string suffix) => prefix + root[..Math.Min(root.Length, 26 - prefix.Length - suffix.Length)] + suffix;
        var pays = CountryValid(country) ? country.ToLowerInvariant() : "eu";
        return new[] { Fit("", pays), Fit("portail", ""), Fit("", "2") }.Where(n => n != name && NameValid(n)).Distinct(StringComparer.Ordinal).Take(3).ToList();
    }

    /// <summary>Whole months left before expiry ("in 12 months"), 0 if less than a month.</summary>
    public static int MonthsLeft(DateTimeOffset end, DateTimeOffset now)
    {
        var months = ((end.Year - now.Year) * 12) + end.Month - now.Month;
        if (end.Day < now.Day)
            months--;
        return Math.Max(0, months);
    }

    /// <summary>The 4 addresses registered at Microsoft (in English): sign-in, callback, sign-out, sign-out callback.</summary>
    public static IReadOnlyList<(string Label, string Url)> Addresses(string host) =>
    [
        ("Connexion", $"https://{host}/signin"), ("Retour de connexion", $"https://{host}/signin-oidc"),
        ("Déconnexion", $"https://{host}/signout"), ("Retour de déconnexion", $"https://{host}/signout-callback-oidc"),
    ];

    [GeneratedRegex("^[a-z0-9]{1,26}$")]
    private static partial Regex TenantName();
}
