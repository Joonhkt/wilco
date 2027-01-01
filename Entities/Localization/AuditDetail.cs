using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Resources;

namespace Entities.Localization;

/// <summary>
///     Detail of an audit log entry in neutral form (pure core, tested): parts, each one a key of
///     <c>Messages</c> and its values ("Settings_Audit_Reset", "30 min", "45 min"), or a text taken as is (Proxmox message,
///     name). Written once to the database, it is read in the person's language. An older row, without parts, keeps its text as is.
/// </summary>
public sealed class AuditDetail
{
    private static readonly JsonSerializerOptions _Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private AuditDetail(IReadOnlyList<AuditDetailPart> parts) => Parts = parts;

    public IReadOnlyList<AuditDetailPart> Parts { get; }

    /// <summary>No part: nothing to write.</summary>
    public bool IsEmpty => Parts.Count == 0;

    /// <summary>
    ///     A Messages text (<c>nameof(Messages.Xxx)</c>) and its values, written in the invariant culture (numbers without a language-specific
    ///     separator): the template cannot ask for a format ("{0:N0}"), the values are already text. A value that is itself an
    ///     <see cref="AuditDetail" /> (reason taken from Messages) is rendered in the requested language.
    /// </summary>
    public static AuditDetail Of(string key, params object?[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new AuditDetail([new AuditDetailPart(key, [.. args.Select(Value)], null, null)]);
    }

    /// <summary>A text taken as is in all languages (Proxmox message, name, separator).</summary>
    public static AuditDetail Verbatim(string? text) =>
        string.IsNullOrEmpty(text) ? new AuditDetail([]) : new AuditDetail([new AuditDetailPart(null, null, text, null)]);

    /// <summary>
    ///     A catalog word (unit of a setting: "jours"), in French, translated as on screen (<see cref="Text.T(string)" />,
    ///     <c>Ui/en</c>); as is if it has no translation.
    /// </summary>
    public static AuditDetail Ui(string? french) =>
        string.IsNullOrEmpty(french) ? new AuditDetail([]) : new AuditDetail([new AuditDetailPart(null, null, null, french)]);

    public static implicit operator AuditDetail(string? text) => Verbatim(text);

    /// <summary>Both details one after the other (add the separator yourself: <c>detail + "; " + message</c>); a missing detail counts as empty.</summary>
    public static AuditDetail operator +(AuditDetail? left, AuditDetail? right) => new([.. left?.Parts ?? [], .. right?.Parts ?? []]);

    /// <summary>
    ///     A failure: the detail of the action, then the reason (message from Proxmox or from an exception: taken as is), separated like a
    ///     list of reasons ("a ; raison" in French, "a; raison" in English); the reason alone if there is no detail.
    /// </summary>
    public static AuditDetail Failure(AuditDetail? details, string? reason) =>
        details is { IsEmpty: false } ? details + Of(nameof(Messages.Words_Semicolon)) + Verbatim(reason) : Verbatim(reason);

    /// <summary>The details separated by <paramref name="separator" /> (list of reasons: <c>Of(nameof(Messages.Words_Semicolon))</c>).</summary>
    public static AuditDetail Join(AuditDetail separator, IEnumerable<AuditDetail> items)
    {
        ArgumentNullException.ThrowIfNull(separator);
        ArgumentNullException.ThrowIfNull(items);
        var all = new List<AuditDetailPart>();
        foreach (var item in items)
        {
            if (all.Count > 0)
                all.AddRange(separator.Parts);
            all.AddRange(item.Parts);
        }

        return new AuditDetail(all);
    }

    public static AuditDetail Add(AuditDetail? left, AuditDetail? right) => left + right;

    /// <summary>At least one part to translate (Messages key, catalog word): otherwise the written text is enough, no neutral form to keep.</summary>
    public bool IsTranslatable => Parts.Any(p => p.Key is not null || p.Ui is not null);

    /// <summary>
    ///     The detail without the given characters at the start of its first part taken as is (";" of a detail that has nothing left before it);
    ///     no part: null.
    /// </summary>
    public AuditDetail? TrimStart(params char[] trimChars)
    {
        if (Parts.Count > 0 && Parts[0] is { Key: null, Ui: null, Text: { } first })
        {
            var rest = first.TrimStart(trimChars);
            var parts = rest.Length == 0 ? Parts.Skip(1) : Parts.Skip(1).Prepend(Parts[0] with { Text = rest });
            return new AuditDetail([.. parts]) is { IsEmpty: false } trimmed ? trimmed : null;
        }

        return IsEmpty ? null : this;
    }

    /// <summary>The detail in French (text kept for search, and for a text composed the old way).</summary>
    public override string ToString() => Render(Languages.French);

    /// <summary>The detail written in the given language ("fr", "en"), or in the current one if no language is given.</summary>
    public string Render(string? language = null) => string.Concat(Parts.Select(p => p.Render(language)));

    /// <summary>Form kept in the database (compact JSON); null if there is no part.</summary>
    public string? ToJson() => IsEmpty ? null : JsonSerializer.Serialize(Parts, _Json);

    /// <summary>Reads the form kept in the database; null if it is empty or unreadable (the row then keeps its text).</summary>
    public static AuditDetail? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var parts = JsonSerializer.Deserialize<List<AuditDetailPart>>(json, _Json);
            return parts is { Count: > 0 } && parts.All(p => p is not null && (p.Key is not null || p.Text is not null || p.Ui is not null)) ? new AuditDetail(parts) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     The detail to show: the one from the parts in the current language when the row has some, otherwise the written text (older row, or
    ///     unreadable parts).
    /// </summary>
    public static string? Display(string? stored, string? json) =>
        FromJson(json) is { } detail && !detail.HasUnknownKey() ? detail.Render() : stored;

    /// <summary>A key missing from Messages (older or newer version): the written text is better than a bare key.</summary>
    public bool HasUnknownKey() => Parts.Any(p => p.Key is not null && Format(p.Key, Languages.FrenchCulture) is null);

    /// <summary>Template of a Messages key in the culture, null if unknown.</summary>
    internal static string? Format(string key, CultureInfo culture) =>
        Messages.ResourceManager.GetString(key, culture);

    /// <summary>Value of a template: the text as is, or the nested detail rendered in the language.</summary>
    internal static string ArgText(JsonElement arg, string? language) => arg.ValueKind switch
    {
        JsonValueKind.String when Moment(arg.GetString()) is { } at => Entities.Services.DisplayFormat.DateMinutes(at),
        JsonValueKind.String => arg.GetString() ?? "",
        JsonValueKind.Array => string.Concat((arg.Deserialize<List<AuditDetailPart>>(_Json) ?? []).Select(p => p.Render(language))),
        _ => arg.ToString()
    };

    /// <summary>A moment written in full ("O" format, in UTC): read in the time of this server, like every other time shown; null for any other text.</summary>
    private static DateTimeOffset? Moment(string? text) =>
        DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    /// <summary>The catalog word in the given language, or in the current one if no language is given.</summary>
    internal static string Translate(string french, string? language) =>
        language is null ? Entities.Localization.Text.T(french) : LanguageScope.Render(language, () => Entities.Localization.Text.T(french));

    private static JsonElement Value(object? value) => JsonSerializer.SerializeToElement<object?>(value switch
    {
        null => "",
        string text => text,
        AuditDetail nested => nested.Parts,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    }, _Json);
}

/// <summary>A part of an <see cref="AuditDetail" />: a Messages key and its values, or a text as is.</summary>
public sealed partial record AuditDetailPart(
    [property: JsonPropertyName("k")] string? Key,
    [property: JsonPropertyName("a")] IReadOnlyList<JsonElement>? Args,
    [property: JsonPropertyName("t")] string? Text,
    [property: JsonPropertyName("u")] string? Ui)
{
    public string Render(string? language)
    {
        if (Key is null)
            return Ui is null ? Text ?? "" : AuditDetail.Translate(Ui, language);
        var culture = language is null ? CultureInfo.CurrentUICulture : Languages.CultureOf(language);
        var format = AuditDetail.Format(Key, culture);
        if (format is null)
            return Key;
        try
        {
            var values = (Args ?? []).Select(a => AuditDetail.ArgText(a, language)).ToArray();
            // Refusal of a signed run or of an access key: rows written with the bare code are read in words too.
            if (Key is nameof(Messages.AuditText_Passkey_RunRefused) or nameof(Messages.AuditText_Passkey_TokenRefused))
                values = [.. values.Select(v => PasskeyRefusalTexts.Key(v) is { } reason ? AuditDetail.Format(reason, culture) ?? v : v)];
            return string.Format(culture, SpaceAfterColon(format, values), values.Cast<object?>().ToArray());
        }
        catch (FormatException)
        {
            return format;
        }
    }

    /// <summary>
    ///     List texts are written "… :{n}" (the value brings its own space or line break, <c>ObjectList.Block</c>): a row
    ///     written earlier, whose value is "a, b" without a leading space, keeps its space after ":" when displayed (never rewritten in the database).
    /// </summary>
    private static string SpaceAfterColon(string format, IReadOnlyList<string> values) =>
        ColonBeforeValue().Replace(format, m =>
            int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) is var n && n < values.Count && values[n].Length > 0 && !char.IsWhiteSpace(values[n][0])
                ? ": {" + m.Groups["n"].Value + "}"
                : m.Value);

    [System.Text.RegularExpressions.GeneratedRegex(@":\{(?<n>\d+)\}")]
    private static partial System.Text.RegularExpressions.Regex ColonBeforeValue();
}
