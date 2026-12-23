using Entities.Settings;

namespace Entities.Localization;

/// <summary>
///     Application name (white label): set in Settings (<see cref="IdentitySettings.AppName" />, the only place where the default name
///     is written). A text writes it as <see cref="Token" /> ("Reports - {app}"): <see cref="Text.T(string)" /> and Messages.resx
///     replace it when read. The name is kept in memory: the API sets it when loading the settings and at each change, the web interface
///     at each reading of the public settings; never one read per text.
/// </summary>
public static class AppIdentity
{
    /// <summary>Name token in a text.</summary>
    public const string Token = "{app}";

    /// <summary>Name token as an identifier (<see cref="Slug(string)" />): help commands ("pveum user add {app-id}@pve").</summary>
    public const string SlugToken = "{app-id}";

    /// <summary>Maximum length of the name.</summary>
    public const int MaxLength = 60;

    private static readonly AsyncLocal<string?> _Override = new();

    private static string _Name = DefaultName;

    /// <summary>Default name (the one from the settings catalog).</summary>
    public static string DefaultName => IdentitySettings.AppName.Default;

    /// <summary>Current name of the application.</summary>
    public static string Name => _Override.Value ?? Volatile.Read(ref _Name);

    /// <summary>
    ///     The current name has changed (old name, new name): the web interface redraws at once whatever displays it (sidebar, tab
    ///     title), in each open tab. A subscriber unsubscribes when it ends.
    /// </summary>
    public static event Action<string, string>? Changed;

    /// <summary>New current name; an invalid name (empty, braces, control character) gives the default name.</summary>
    public static void Set(string? name)
    {
        var next = Normalize(name);
        var before = Interlocked.Exchange(ref _Name, next);
        if (!string.Equals(before, next, StringComparison.Ordinal))
            Changed?.Invoke(before, next);
    }

    /// <summary>The text, with each <see cref="Token" /> replaced by the current name.</summary>
    public static string Apply(string text) => Apply(text, Name);

    /// <summary>The text, with each <see cref="Token" /> replaced by <paramref name="name" />.</summary>
    public static string Apply(string text, string name)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('{', StringComparison.Ordinal))
            return text;
        if (text.Contains(SlugToken, StringComparison.Ordinal))
            text = text.Replace(SlugToken, Slug(name), StringComparison.Ordinal);
        return text.Contains(Token, StringComparison.Ordinal) ? text.Replace(Token, name, StringComparison.Ordinal) : text;
    }

    /// <summary>
    ///     Name as an identifier: lowercase without accents, digits, words joined by "-" ("Ops Été / Hiver" → "ops-ete-hiver");
    ///     starts with a letter (otherwise prefixed with "app-"), "app" if nothing is left. Account and token name suggested for Proxmox.
    /// </summary>
    public static string Slug(string name)
    {
        var slug = TextFold.Slug(name);
        return slug.Length == 0 ? "app" : char.IsAsciiLetter(slug[0]) ? slug : "app-" + slug;
    }

    /// <summary>Token suggested when adding a datacenter ("wilco@pve!wilco") or a PBS ("wilco@pbs!wilco"): the name as an identifier.</summary>
    public static string ProposedTokenId(bool pbs) => $"{Slug(Name)}@{(pbs ? "pbs" : "pve")}!{Slug(Name)}";

    /// <summary>
    ///     Usable name: no surrounding spaces, not empty, <see cref="MaxLength" /> characters at most, no braces (they would break
    ///     <c>string.Format</c>) and no control character (mail headers).
    /// </summary>
    public static bool IsValid(string? name) =>
        name?.Trim() is { Length: > 0 and <= MaxLength } trimmed && !trimmed.Any(c => c is '{' or '}' || char.IsControl(c));

    /// <summary>The name without surrounding spaces if it is usable, otherwise the default name.</summary>
    public static string Normalize(string? name) => IsValid(name) ? name!.Trim() : DefaultName;

    /// <summary>Another name for the current flow only, until <c>Dispose</c> (tests, preview): the other flows keep theirs.</summary>
    public static IDisposable Use(string name)
    {
        var before = _Override.Value;
        _Override.Value = Normalize(name);
        return new Restore(() => _Override.Value = before);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
