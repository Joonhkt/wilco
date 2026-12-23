using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core of the application channels, set as a list in Settings › Clients (setting <see cref="ClientsSettings.Channels" />:
///     "name:color:major" separated by ";", in display order). A "major.minor.patch.build" version ("1.2.0")
///     belongs to the channel of its major; older than all of them, to the channel of the lowest major; otherwise (beyond, in between,
///     unreadable, channel removed) to none: "no channel".
/// </summary>
public sealed class AppChannels
{
    /// <summary>Separator between channels in the setting.</summary>
    public const char ChannelSeparator = ';';

    /// <summary>Separator between the fields of a channel (name:color:major).</summary>
    public const char FieldSeparator = ':';

    /// <summary>Maximum length of a channel name.</summary>
    public const int NameMax = 30;

    /// <summary>Nombre maximal de canaux.</summary>
    public const int MaxChannels = 12;

    /// <summary>Allowed majors (1 to 999).</summary>
    public const long MajorMin = 1, MajorMax = 999;

    /// <summary>
    ///     Badge palette: each color is a theme token (<c>--channel-&lt;couleur&gt;-bg</c> / <c>-text</c>), readable in light
    ///     and dark; a new channel takes the first one still free.
    /// </summary>
    public static IReadOnlyList<string> Colors { get; } = ["gray", "blue", "orange", "green", "violet", "pink", "teal", "red"];

    private AppChannels(IReadOnlyList<AppChannel> all) => All = all;

    /// <summary>Channels in display order (badges, filters, Lab buttons).</summary>
    public IReadOnlyList<AppChannel> All { get; }

    /// <summary>Default channels of the catalog: none (empty list).</summary>
    public static AppChannels Default { get; } = Parse(ClientsSettings.Channels.Default);

    /// <summary>Channels from an already built list (Settings › Clients editor, tests).</summary>
    public static AppChannels FromList(IEnumerable<AppChannel> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        return new AppChannels([.. channels]);
    }

    /// <summary>
    ///     Channels read from the setting value; an unreadable entry is ignored (<see cref="CatalogError" /> refuses it on input), as is a
    ///     name or a major already taken. Empty: no channel.
    /// </summary>
    public static AppChannels Parse(string? text)
    {
        var channels = new List<AppChannel>();
        foreach (var raw in Entries(text))
        {
            if (Entry(raw) is { } channel && !channels.Exists(c => SameName(c.Name, channel.Name) || c.Major == channel.Major))
                channels.Add(channel);
        }

        return new AppChannels(channels);
    }

    /// <summary>Channels read from setting values (key → value); a missing value gives the default.</summary>
    public static AppChannels From(IReadOnlyDictionary<string, string>? values) =>
        values is not null && values.TryGetValue(ClientsSettings.Channels.Key, out var value) ? Parse(value) : Default;

    /// <summary>Setting value for a list of channels ("Stable:gray:1;Bêta:orange:2").</summary>
    public static string Format(IEnumerable<AppChannel> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        return string.Join(ChannelSeparator, channels.Select(c =>
            $"{c.Name.Trim()}{FieldSeparator}{c.Color}{FieldSeparator}{c.Major.ToString(CultureInfo.InvariantCulture)}"));
    }

    /// <summary>
    ///     First error of the list, or null: each channel has a name (at most <see cref="NameMax" /> characters, without ":" or ";", whose
    ///     address key is neither empty nor reserved), a color from the palette and a major from 1 to 999; two channels have neither the same name
    ///     (address key included) nor the same major; at most <see cref="MaxChannels" /> channels.
    /// </summary>
    public static string? CatalogError(string? text)
    {
        var entries = Entries(text).ToList();
        if (entries.Count > MaxChannels)
            return F(Messages.Clients_Channel_TooMany, MaxChannels);
        var seen = new List<AppChannel>();
        foreach (var raw in entries)
        {
            if (Entry(raw) is not { } channel)
                return F(Messages.Clients_Channel_Invalid, raw.Split(FieldSeparator)[0].Trim(), NameMax);
            if (seen.Exists(c => SameName(c.Name, channel.Name)))
                return F(Messages.Clients_Channel_SameName, channel.Name);
            if (seen.Exists(c => c.Major == channel.Major))
                return F(Messages.Clients_Channel_SameMajor, channel.Major);
            seen.Add(channel);
        }

        return null;
    }

    /// <summary>True for an allowed channel name (not empty, at most <see cref="NameMax" /> characters, without ":" or ";").</summary>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= NameMax && name.IndexOfAny([FieldSeparator, ChannelSeparator, '\n', '\r']) < 0;

    /// <summary>Editor rows, as written in the value (even unreadable ones: the error is displayed below the setting row).</summary>
    public static IReadOnlyList<AppChannelDraft> Drafts(string? text) =>
    [
        .. Entries(text).Select(raw => raw.Split(FieldSeparator, 3, StringSplitOptions.TrimEntries))
            .Select(f => new AppChannelDraft(f[0], f.Length > 1 ? f[1] : Colors[0], f.Length > 2 ? f[2] : ""))
    ];

    /// <summary>Setting value for the editor rows (a row without a name or major counts, so that the error is displayed).</summary>
    public static string Join(IEnumerable<AppChannelDraft> drafts)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        return string.Join(ChannelSeparator, drafts.Select(d => $"{d.Name.Trim()}{FieldSeparator}{d.Color}{FieldSeparator}{d.Major.Trim()}"));
    }

    /// <summary>
    ///     Channel added by "Add a channel": the major after the highest one (1 without channels), the first color not yet taken (otherwise
    ///     the first one), named after its major by <paramref name="name" />.
    /// </summary>
    public static AppChannelDraft Next(IReadOnlyList<AppChannelDraft> drafts, Func<long, string> name)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(name);
        var majors = drafts.Select(d => long.TryParse(d.Major, NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 0).ToList();
        var major = Math.Clamp((majors.Count == 0 ? 0 : majors.Max()) + 1, MajorMin, MajorMax);
        var color = Colors.FirstOrDefault(c => !drafts.Any(d => d.Color == c)) ?? Colors[0];
        return new AppChannelDraft(name(major), color, major.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Rows with the one at <paramref name="index" /> moved up (−1) or down (+1) by one step; unchanged at the edge.</summary>
    public static IReadOnlyList<AppChannelDraft> Move(IReadOnlyList<AppChannelDraft> drafts, int index, int direction)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        var target = index + Math.Sign(direction);
        if (index < 0 || index >= drafts.Count || target < 0 || target >= drafts.Count)
            return drafts;
        var list = drafts.ToList();
        (list[index], list[target]) = (list[target], list[index]);
        return list;
    }

    /// <summary>Channel of a version: the one of its major; older than all of them, the one of the lowest major; null otherwise.</summary>
    public AppChannel? Of(string? version)
    {
        if (Major(version) is not { } major || All.Count == 0)
            return null;
        return All.FirstOrDefault(c => c.Major == major)
               ?? (All.MinBy(c => c.Major) is { } oldest && major < oldest.Major ? oldest : null);
    }

    /// <summary>Major version ("1" for "1.2.0", "v2.0"); null if it cannot be read.</summary>
    public static long? Major(string? version)
    {
        var text = (version ?? "").Trim().TrimStart('v', 'V');
        var end = text.IndexOf('.', StringComparison.Ordinal);
        return long.TryParse(end < 0 ? text : text[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;
    }

    /// <summary>
    ///     True if <paramref name="target" /> has an older major than <paramref name="installed" /> ("1.2.0" for a client on
    ///     "2.2.0"): a downgrade, refused by the API. False if either one cannot be read.
    /// </summary>
    public static bool IsOlderMajor(string? installed, string? target) => Major(installed) is { } from && Major(target) is { } to && to < from;

    /// <summary>
    ///     Channels offered by "Change channel": the other channels whose latest version has a higher major than the installed one,
    ///     never a downgrade; none if the installed one cannot be read.
    /// </summary>
    public static IReadOnlyList<AppChannelVersion> Upward(ClientVersionDto version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return Major(version.Installed) is { } major
            ? [.. version.Channels.Where(c => c.Channel != version.Channel && Major(c.Version) > major)]
            : [];
    }

    /// <summary>
    ///     Latest version of each channel, in list order: <paramref name="proposed" /> ("Latest version of
    ///     wilco" setting) for its channel, otherwise the highest known version that belongs to it; a channel without a version is not included.
    /// </summary>
    public IReadOnlyList<AppChannelVersion> LatestByChannel(IEnumerable<string?> known, string? proposed = null)
    {
        ArgumentNullException.ThrowIfNull(known);
        var versions = known.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        var chosen = TextRules.NullIfBlank(proposed);
        return
        [
            .. All.Select(channel => (channel, latest: chosen is not null && Of(chosen) == channel ? chosen : ClientCheckRules.Latest(versions.Where(v => Of(v) == channel))))
                .Where(x => x.latest is not null)
                .Select(x => new AppChannelVersion(x.channel, x.latest!))
        ];
    }

    /// <summary>
    ///     Version of a client: installed, latest of its channel (<see cref="LatestFor" />), channel, and latest version of each channel for
    ///     "Change channel".
    /// </summary>
    public ClientVersionDto Version(string? installed, string? proposed, IReadOnlyCollection<string?> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        return ClientCheckRules.Version(installed, LatestFor(installed, proposed, known)) with
        {
            Channel = Of(installed),
            Channels = LatestByChannel(known.Append(installed), proposed)
        };
    }

    /// <summary>
    ///     Latest version offered to a client, within its channel: <paramref name="proposed" /> (setting or template environment) if it is in the
    ///     same channel, otherwise the highest known version of that channel (at least the installed one); without a channel: the proposed one,
    ///     otherwise the highest of all.
    /// </summary>
    public string? LatestFor(string? installed, string? proposed, IEnumerable<string?> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        if (Of(installed) is not { } channel)
            return proposed ?? ClientCheckRules.Latest(known);
        return proposed is not null && Of(proposed) == channel
            ? proposed
            : ClientCheckRules.Latest(known.Where(v => Of(v) == channel).Append(installed));
    }

    /// <summary>Key of the "No channel" filter in the registry address (a version that was read, in no channel).</summary>
    public const string NoChannelKey = "sans-canal";

    /// <summary>Key of the "No version" filter in the registry address (no version read, so no channel).</summary>
    public const string NoVersionKey = "sans-version";

    /// <summary>Key of a channel in the address ("?channel=beta"): its name in lowercase, without accents, hyphens for the rest.</summary>
    public static string Key(AppChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return TextFold.Slug(channel.Name);
    }

    /// <summary>
    ///     True if a version passes the channel filter of the address: everything without a key (or with an unknown key), otherwise the channel of
    ///     the key, <see cref="NoChannelKey" /> (a version in no channel) or <see cref="NoVersionKey" /> (no version).
    /// </summary>
    public bool Passes(string? version, string? key) => key switch
    {
        null or "" => true,
        NoVersionKey => string.IsNullOrWhiteSpace(version),
        NoChannelKey => !string.IsNullOrWhiteSpace(version) && Of(version) is null,
        _ => All.FirstOrDefault(c => Key(c) == key) is not { } channel || Of(version) == channel
    };

    /// <summary>Number of versions per channel (registry filter), in list order, zero included.</summary>
    public IReadOnlyList<(AppChannel Channel, int Count)> Count(IEnumerable<string?> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var channels = versions.Select(Of).ToList();
        return [.. All.Select(c => (c, channels.Count(x => x == c)))];
    }

    /// <summary>Choices from a version list kept for a channel (client update); without a channel: all.</summary>
    public IReadOnlyList<ClientParameterChoice> Keep(IReadOnlyList<ClientParameterChoice> choices, AppChannel? channel)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return channel is null ? choices : [.. choices.Where(c => Of(c.Value) == channel)];
    }

    /// <summary>Displayed name of the channel (translated if the dictionary knows it: "Bêta" → "Beta"); null without a channel.</summary>
    public static string? Label(AppChannel? channel) => channel is null ? null : Text.T(channel.Name);

    /// <summary>CSS class suffix of the badge (palette color, "gray" if it is not one).</summary>
    public static string Css(AppChannel? channel) => channel is not null && Colors.Contains(channel.Color, StringComparer.Ordinal) ? channel.Color : Colors[0];

    /// <summary>Parameter of an operation that carries an application version ("app_version", "version_cible").</summary>
    public static bool IsVersionParameter(string? name) => name?.Contains("version", StringComparison.OrdinalIgnoreCase) == true;

    private static IEnumerable<string> Entries(string? text) =>
        (text ?? "").Split([ChannelSeparator, '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static AppChannel? Entry(string raw)
    {
        var fields = raw.Split(FieldSeparator, StringSplitOptions.TrimEntries);
        if (fields.Length != 3 || !IsValidName(fields[0]) || !Colors.Contains(fields[1], StringComparer.Ordinal) || !HasUsableKey(fields[0]))
            return null;
        return long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var major) && major is >= MajorMin and <= MajorMax
            ? new AppChannel(fields[0], fields[1], major)
            : null;
    }

    /// <summary>Two names refer to the same channel: written the same (ignoring case), or giving the same address key (accents and punctuation ignored).</summary>
    private static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase) || TextFold.Slug(a) == TextFold.Slug(b);

    /// <summary>The address key of the name does refer to a channel: neither empty, nor one of the keys of the "No channel" and "No version" filters.</summary>
    private static bool HasUsableKey(string name) => TextFold.Slug(name) is { Length: > 0 } key && key != NoChannelKey && key != NoVersionKey;
}
