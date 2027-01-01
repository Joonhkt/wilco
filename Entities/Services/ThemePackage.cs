using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Reading of a theme .zip: manifest and retained files, line-by-line check, first error.</summary>
public sealed record ThemeReading
{
    public ThemeManifest? Manifest { get; init; }

    /// <summary>Name read in theme.json, even if the theme is refused for another reason.</summary>
    public string? Name { get; init; }
    public IReadOnlyDictionary<string, ThemeFileDto> Files { get; init; } = new Dictionary<string, ThemeFileDto>();
    public string? Error { get; init; }
    public IReadOnlyList<ThemeCheckLine> Lines { get; init; } = [];
}

/// <summary>
///     .zip of a theme, untrusted input: bounded size, at most <see cref="MaxEntries" /> files, nothing other than
///     <c>theme.json</c>, images (.svg, .png, .jpg, .webp) and fonts (.woff2, .woff, .ttf, .otf), no path that goes up, bounded
///     decompression (bomb), strict JSON, known
///     tokens with checked values (<see cref="ThemeTokens" />), SVG without script, event or external link, images recognized by their header.
/// </summary>
public static partial class ThemePackage
{
    public const string ManifestName = "theme.json";
    public const int MaxEntries = 30;
    public const int MaxManifestBytes = 64 * 1024;
    public const int MaxNameLength = 40;

    /// <summary>Size of a mail logo (PNG): a light image, loaded each time the mail is opened.</summary>
    public const int MaxLogoMailBytes = 200 * 1024;

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 8, WriteIndented = true
    };

    /// <summary>Reads and checks the .zip; <paramref name="maxBytes" /> bounds the .zip and each of its files.</summary>
    public static ThemeReading Read(byte[] zip, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(zip);
        if (zip.Length == 0)
            return Fail(Messages.Theme_Error_Empty);
        if (zip.Length > maxBytes)
            return Fail(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_TooLarge, DisplayFormat.Bytes(maxBytes)));

        Dictionary<string, byte[]> entries;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read);
            var files = archive.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            if (files.Count > MaxEntries)
                return Fail(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_TooManyFiles, MaxEntries));
            entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var entry in files)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (!IsSafePath(name) || !IsAllowedFile(name))
                    return Fail(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_Entry, name));
                // The announced size may lie: reading stops beyond the bound.
                var content = ReadBounded(entry, maxBytes);
                total += content?.Length ?? maxBytes + 1;
                if (content is null || total > maxBytes * 4)
                    return Fail(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_Unpacked, DisplayFormat.Bytes(maxBytes * 4)));
                entries[name] = content;
            }
        }
        // Impossible sizes or positions (zip64): .NET answers with several other exceptions.
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or NotSupportedException or OverflowException)
        {
            return Fail(Messages.Theme_Error_NotZip);
        }

        if (!entries.TryGetValue(ManifestName, out var json))
            return Fail(Messages.Theme_Error_NoManifest);
        if (json.Length > MaxManifestBytes)
            return Fail(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_Unpacked, DisplayFormat.Bytes(MaxManifestBytes)));

        RawManifest? raw;
        try
        {
            raw = JsonSerializer.Deserialize<RawManifest>(json, _Json);
        }
        catch (JsonException)
        {
            raw = null;
        }

        if (raw is null)
            return Fail(Messages.Theme_Error_Manifest);
        return Check(raw, entries);
    }

    /// <summary>theme.json of a manifest (download of a theme, base theme).</summary>
    public static byte[] ManifestJson(ThemeManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, _Json);

    /// <summary>.zip of a theme: its theme.json and its files.</summary>
    public static byte[] Zip(ThemeManifest manifest, IReadOnlyDictionary<string, ThemeFileDto> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            Add(archive, ManifestName, ManifestJson(manifest));
            foreach (var (name, file) in files)
                Add(archive, name, file.Content);
        }

        return stream.ToArray();
    }

    private static void Add(ZipArchive archive, string name, byte[] content)
    {
        using var entry = archive.CreateEntry(name, CompressionLevel.Optimal).Open();
        entry.Write(content);
    }

    private static ThemeReading Check(RawManifest raw, Dictionary<string, byte[]> entries)
    {
        var errors = new List<string>();
        var lines = new List<ThemeCheckLine>();

        var name = raw.Name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength || name.Any(c => char.IsControl(c) || c is '{' or '}' or '<' or '>') || ThemeTokens.Slug(name).Length == 0)
            errors.Add(Messages.Theme_Error_Name);

        // Colors: one line for both modes if they are fine, one per mode otherwise.
        var light = Colors(raw.Light, Messages.Theme_Mode_Light, errors);
        var dark = Colors(raw.Dark, Messages.Theme_Mode_Dark, errors);
        if (light.State == ThemeCheckState.Ok && dark.State == ThemeCheckState.Ok)
            lines.Add(Line(Messages.Theme_Check_Colors, Messages.Theme_Check_BothModes, ThemeCheckState.Ok));
        else
        {
            lines.Add(Line(Messages.Theme_Check_LightColors, light.Value, light.State));
            lines.Add(Line(Messages.Theme_Check_DarkColors, dark.Value, dark.State));
        }

        if (raw.Radius is { } radius)
        {
            var ok = radius is >= 0 and <= ThemeTokens.MaxRadius;
            if (!ok)
                errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_Radius, ThemeTokens.MaxRadius));
            lines.Add(Line(Messages.Theme_Check_Radius, string.Format(CultureInfo.CurrentCulture, Messages.Theme_Check_Pixels, radius),
                ok ? ThemeCheckState.Ok : ThemeCheckState.Bad));
        }
        else
            lines.Add(Line(Messages.Theme_Check_Radius, Messages.Theme_Check_Optional, ThemeCheckState.None));

        // Sober style: a line only when the theme enables it.
        if (raw.Sober == true)
            lines.Add(Line(Messages.Theme_Check_Sober, Messages.Theme_Check_SoberValue, ThemeCheckState.Ok));

        var files = new Dictionary<string, ThemeFileDto>(StringComparer.Ordinal);
        string? logo = null;
        if (string.IsNullOrWhiteSpace(raw.Logo))
            lines.Add(Line(Messages.Theme_Check_Logo, Messages.Theme_Check_Optional, ThemeCheckState.None));
        else
        {
            logo = Normalize(raw.Logo);
            var error = Image(logo, entries, files);
            if (error is not null)
                errors.Add(error);
            lines.Add(Line(Messages.Theme_Check_Logo, logo, error is null ? ThemeCheckState.Ok : ThemeCheckState.Bad));
        }

        // Loading indicator: an SVG only, which the interface spins; a line only when the theme gives one.
        string? spinner = null;
        if (!string.IsNullOrWhiteSpace(raw.Spinner))
        {
            spinner = Normalize(raw.Spinner);
            var error = Path.GetExtension(spinner).Equals(".svg", StringComparison.OrdinalIgnoreCase)
                ? Image(spinner, entries, files)
                : string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_SpinnerSvg, spinner);
            if (error is not null)
                errors.Add(error);
            lines.Add(Line(Messages.Theme_Check_Spinner, spinner, error is null ? ThemeCheckState.Ok : ThemeCheckState.Bad));
        }

        // Motion of the indicator: roll, spin or still; a line only when the theme gives one.
        string? spinnerMotion = null;
        if (!string.IsNullOrWhiteSpace(raw.SpinnerMotion))
        {
            spinnerMotion = SpinnerMotions.Normalize(raw.SpinnerMotion);
            if (spinnerMotion is null)
                errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_SpinnerMotion, raw.SpinnerMotion.Trim()));
            lines.Add(Line(Messages.Theme_Check_SpinnerMotion, spinnerMotion ?? raw.SpinnerMotion.Trim(), spinnerMotion is null ? ThemeCheckState.Bad : ThemeCheckState.Ok));
        }

        // Mail logo: a light PNG only (SVG is not displayed in Gmail or Outlook); a line only when the theme gives one.
        string? logoMail = null;
        if (!string.IsNullOrWhiteSpace(raw.LogoMail))
        {
            logoMail = Normalize(raw.LogoMail);
            var error = !Path.GetExtension(logoMail).Equals(".png", StringComparison.OrdinalIgnoreCase)
                ? string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_LogoMailPng, logoMail)
                : entries.TryGetValue(logoMail, out var png) && png.Length > MaxLogoMailBytes
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_LogoMailSize, logoMail, MaxLogoMailBytes / 1024)
                    : Image(logoMail, entries, files);
            if (error is not null)
                errors.Add(error);
            lines.Add(Line(Messages.Theme_Check_LogoMail, logoMail, error is null ? ThemeCheckState.Ok : ThemeCheckState.Bad));
        }

        var backgrounds = new Dictionary<string, string>(StringComparer.Ordinal);
        var backgroundsOk = true;
        foreach (var (page, value) in raw.Backgrounds ?? new Dictionary<string, string>())
        {
            if (!ThemeTokens.BackgroundPages.Contains(page))
            {
                errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_BackgroundPage, page));
                backgroundsOk = false;
                continue;
            }

            if (string.IsNullOrWhiteSpace(value))
                continue;
            if (value.Trim() == ThemeTokens.Shapes)
            {
                backgrounds[page] = ThemeTokens.Shapes;
                continue;
            }

            var path = Normalize(value);
            if (Image(path, entries, files) is { } error)
            {
                errors.Add(error);
                backgroundsOk = false;
                continue;
            }

            backgrounds[page] = path;
        }

        var pages = ThemeTokens.BackgroundPages.Where(backgrounds.ContainsKey).Select(PageLabel).ToList();
        lines.Add(pages.Count == 0 && backgroundsOk
            ? Line(Messages.Theme_Check_Backgrounds, Messages.Theme_Check_Optional, ThemeCheckState.None)
            : Line(Messages.Theme_Check_Backgrounds, pages.Count == 0 ? "—" : string.Join(", ", pages), backgroundsOk ? ThemeCheckState.Ok : ThemeCheckState.Bad));

        var typography = Typography(raw.Typography, entries, files, errors, lines);

        if (errors.Count > 0)
            return new ThemeReading { Error = errors[0], Lines = lines, Name = errors.Contains(Messages.Theme_Error_Name) ? null : name };

        var manifest = new ThemeManifest
        {
            Name = name, Radius = raw.Radius, Sober = raw.Sober == true, TitleDot = raw.TitleDot == true,
            Light = raw.Light!.ToDictionary(t => t.Key, t => t.Value.Trim(), StringComparer.Ordinal),
            Dark = raw.Dark!.ToDictionary(t => t.Key, t => t.Value.Trim(), StringComparer.Ordinal),
            Logo = logo, Spinner = spinner, SpinnerMotion = spinnerMotion, LogoMail = logoMail, Backgrounds = backgrounds,
            Typography = typography
        };
        return new ThemeReading { Manifest = manifest, Name = name, Files = files, Lines = lines };
    }

    /// <summary>
    ///     typography block: strict family lists, fonts of the .zip recognized by their header, with a safe file name; a line
    ///     only when the theme gives one (null otherwise: the interface keeps its fonts).
    /// </summary>
    private static ThemeTypography? Typography(RawTypography? raw, Dictionary<string, byte[]> entries, Dictionary<string, ThemeFileDto> files,
        List<string> errors, List<ThemeCheckLine> lines)
    {
        if (raw is null)
            return null;
        var before = errors.Count;
        foreach (var (key, stack) in new[] { ("body", raw.Body), ("title", raw.Title), ("mono", raw.Mono) })
            if (stack is not null && !ThemeTypographyRules.IsStack(stack))
                errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_FontStack, key));

        var faces = new List<ThemeFontFace>();
        var rawFaces = raw.Fonts ?? [];
        if (rawFaces.Count > ThemeTypographyRules.MaxFaces)
            errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_FontCount, ThemeTypographyRules.MaxFaces));
        foreach (var face in rawFaces.Take(ThemeTypographyRules.MaxFaces))
        {
            var family = face.Family?.Trim() ?? "";
            var style = face.Style?.Trim() ?? "normal";
            var weight = face.Weight ?? 400;
            var range = face.UnicodeRange?.Trim();
            if (!ThemeTypographyRules.IsFamily(family) || !ThemeTypographyRules.IsWeight(weight) || !ThemeTypographyRules.IsStyle(style)
                || (range is not null && !ThemeTypographyRules.IsUnicodeRange(range)))
            {
                errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_FontFace, family));
                continue;
            }

            var file = face.File?.Trim() ?? "";
            var type = ThemeTypographyRules.IsFontFile(file) && entries.TryGetValue(file, out var content) ? ThemeTypographyRules.FontType(file, content) : null;
            if (type is null)
            {
                errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_FontFile, file));
                continue;
            }

            files[file] = new ThemeFileDto { Content = entries[file], ContentType = type };
            faces.Add(new ThemeFontFace { Family = family, File = file, Weight = weight, Style = style, UnicodeRange = range });
        }

        var typography = new ThemeTypography { Body = raw.Body?.Trim(), Title = raw.Title?.Trim(), Mono = raw.Mono?.Trim(), Fonts = faces };
        var first = typography.Body ?? typography.Title ?? typography.Mono;
        var name = first is not null && ThemeTypographyRules.IsStack(first) ? ThemeTypographyRules.FirstFamily(first) : faces.FirstOrDefault()?.Family ?? "—";
        var value = faces.Count == 0 ? name : string.Format(CultureInfo.CurrentCulture, Messages.Theme_Check_TypographyValue, name, faces.Select(f => f.File).Distinct().Count());
        lines.Add(Line(Messages.Theme_Check_Typography, value, errors.Count == before ? ThemeCheckState.Ok : ThemeCheckState.Bad));
        return typography;
    }

    /// <summary>Name of a page that can receive a background ("Dashboard").</summary>
    public static string PageLabel(string page) => page switch
    {
        "login" => Messages.Theme_Page_Login,
        "dashboard" => Messages.Theme_Page_Dashboard,
        "health" => Messages.Theme_Page_Health,
        "tools" => Messages.Theme_Page_Tools,
        "datacenters" => Messages.Theme_Page_Datacenters,
        _ => page
    };

    /// <summary>Message of a refused value, with what the token expects (color, font, shadow, weight, radius, placeholder text).</summary>
    private static string InvalidValue(string token, string mode)
    {
        var expected = token switch
        {
            _ when ThemeTokens.FontTokens.Contains(token) => Messages.Theme_Expect_Font,
            _ when ThemeTokens.ShadowTokens.Contains(token) => Messages.Theme_Expect_Shadow,
            "btn-weight" => Messages.Theme_Expect_Weight,
            "tab-radius" or "tab-bar-radius" => string.Format(CultureInfo.CurrentCulture, Messages.Theme_Expect_Radius, ThemeTokens.MaxRadius),
            "field-placeholder-style" => Messages.Theme_Expect_PlaceholderStyle,
            _ => null
        };
        return expected is null
            ? string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_ColorInvalid, token, mode)
            : string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_ValueInvalid, token, mode, expected);
    }

    private static ThemeCheckLine Colors(IReadOnlyDictionary<string, string>? tokens, string mode, List<string> errors)
    {
        tokens ??= new Dictionary<string, string>();
        var before = errors.Count;
        var missing = ThemeTokens.Required.Where(r => !tokens.ContainsKey(r)).ToList();
        foreach (var token in missing)
            errors.Add(token == "primary"
                ? string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_PrimaryMissing, mode)
                : string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_ColorMissing, token, mode));
        var unknown = tokens.Keys.Where(k => !ThemeTokens.All.Contains(k)).ToList();
        foreach (var token in unknown)
            errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_TokenUnknown, token));
        var invalid = tokens.Where(t => ThemeTokens.All.Contains(t.Key) && !ThemeTokens.IsValidValue(t.Key, t.Value)).Select(t => t.Key).ToList();
        foreach (var token in invalid)
            errors.Add(InvalidValue(token, mode));

        if (errors.Count == before)
            return Line("", Messages.Theme_Check_Complete, ThemeCheckState.Ok);
        var value = missing.Count switch
        {
            1 => string.Format(CultureInfo.CurrentCulture, Messages.Theme_Check_Missing, missing[0]),
            > 1 => string.Format(CultureInfo.CurrentCulture, Messages.Theme_Check_MissingMany, string.Join(", ", missing)),
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Theme_Check_Invalid, string.Join(", ", unknown.Concat(invalid)))
        };
        return Line("", value, ThemeCheckState.Bad);
    }

    private static string? Image(string path, Dictionary<string, byte[]> entries, Dictionary<string, ThemeFileDto> files)
    {
        if (!entries.TryGetValue(path, out var content))
            return string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_FileMissing, path);
        var type = ImageType(path, content);
        if (type is null)
            return string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_Image, path);
        if (type == "image/svg+xml" && !IsSafeSvg(content))
            return string.Format(CultureInfo.CurrentCulture, Messages.Theme_Error_SvgUnsafe, path);
        files[path] = new ThemeFileDto { Content = content, ContentType = type };
        return null;
    }

    /// <summary>Type of an image recognized by its extension and header, or null.</summary>
    public static string? ImageType(string path, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(content);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".png" when content.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) => "image/png",
            ".jpg" or ".jpeg" when content.AsSpan().StartsWith((byte[])[0xFF, 0xD8, 0xFF]) => "image/jpeg",
            ".webp" when content.Length > 12 && content.AsSpan(0, 4).SequenceEqual("RIFF"u8) && content.AsSpan(8, 4).SequenceEqual("WEBP"u8) => "image/webp",
            ".svg" when Encoding.UTF8.GetString(content).Contains("<svg", StringComparison.OrdinalIgnoreCase) => "image/svg+xml",
            _ => null
        };
    }

    /// <summary>SVG without script, event handler, foreign object, entity or external resource. Checked once the character
    /// references are decoded ("&amp;#106;avascript:"), and without whitespace or control characters, which the browser ignores in a link.</summary>
    public static bool IsSafeSvg(byte[] content)
    {
        var decoded = DecodeXmlReferences(Encoding.UTF8.GetString(content ?? []));
        return !UnsafeSvgRegex().IsMatch(decoded) && !UnsafeSvgRegex().IsMatch(BlankOrControlRegex().Replace(decoded, ""));
    }

    /// <summary>XML character references (&amp;#106; &amp;#x6A;, optional semicolon) and the five predefined entities, decoded
    /// twice for "&amp;amp;#106;"; an invalid code becomes U+FFFD.</summary>
    public static string DecodeXmlReferences(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var pass = 0; pass < 2; pass++)
            text = XmlReferenceRegex().Replace(text, match =>
            {
                var value = match.Groups["dec"].Success
                    ? int.TryParse(match.Groups["dec"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? d : -1
                    : match.Groups["hex"].Success
                        ? int.TryParse(match.Groups["hex"].ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var h) ? h : -1
                        : -2;
                if (value == -2)
                {
                    return match.Groups["name"].Value.ToLowerInvariant() switch
                    {
                        "amp" => "&", "lt" => "<", "gt" => ">", "quot" => "\"", _ => "'"
                    };
                }

                return value is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(value) : "\uFFFD";
            });
        return text;
    }

    private static bool IsSafePath(string name) =>
        name.Length is > 0 and <= 120 && !name.StartsWith('/') && !name.Contains(':', StringComparison.Ordinal)
        && name.Split('/').All(part => part.Length > 0 && part != "." && part != "..") && !name.Any(char.IsControl);

    private static bool IsAllowedFile(string name) =>
        string.Equals(name, ManifestName, StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(name).ToLowerInvariant() is ".svg" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".woff2" or ".woff" or ".ttf" or ".otf" or ".txt";

    private static string Normalize(string path) => path.Trim().Replace('\\', '/').TrimStart('.', '/');

    private static byte[]? ReadBounded(ZipArchiveEntry entry, long max)
    {
        if (entry.Length < 0)
            throw new InvalidDataException();
        if (entry.Length > max)
            return null;
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            if (output.Length + read > max)
                return null;
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    /// <summary>theme.json as read, each field optional: the check says what is missing.</summary>
    private sealed record RawManifest
    {
        public string? Name { get; init; }
        public int? Radius { get; init; }
        public bool? Sober { get; init; }
        public bool? TitleDot { get; init; }
        public Dictionary<string, string>? Light { get; init; }
        public Dictionary<string, string>? Dark { get; init; }
        public string? Logo { get; init; }
        public string? Spinner { get; init; }
        public string? SpinnerMotion { get; init; }
        public string? LogoMail { get; init; }
        public Dictionary<string, string>? Backgrounds { get; init; }
        public RawTypography? Typography { get; init; }
    }

    private sealed record RawTypography
    {
        public string? Body { get; init; }
        public string? Title { get; init; }
        public string? Mono { get; init; }
        public List<RawFontFace>? Fonts { get; init; }
    }

    private sealed record RawFontFace
    {
        public string? Family { get; init; }
        public string? File { get; init; }
        public int? Weight { get; init; }
        public string? Style { get; init; }
        public string? UnicodeRange { get; init; }
    }

    private static ThemeCheckLine Line(string label, string value, ThemeCheckState state) => new() { Label = label, Value = value, State = state };

    private static ThemeReading Fail(string error) => new() { Error = error };

    [GeneratedRegex(@"<\s*(?:[\w.-]+:)?\s*(?:script|foreignObject|iframe|embed|object)|<!ENTITY|<!DOCTYPE|\son[a-z]+\s*=|javascript:|data:text/html|(href|src)\s*=\s*[""']?\s*(https?:|//)|url\(\s*[""']?\s*(https?:|//)|@import",
        RegexOptions.IgnoreCase)]
    private static partial Regex UnsafeSvgRegex();

    [GeneratedRegex(@"&#(?:0*(?<dec>[0-9]{1,8})|[xX]0*(?<hex>[0-9a-fA-F]{1,7}));?|&(?<name>amp|lt|gt|quot|apos);", RegexOptions.IgnoreCase)]
    private static partial Regex XmlReferenceRegex();

    [GeneratedRegex(@"[\s\x00-\x1F\x7F]+")]
    private static partial Regex BlankOrControlRegex();
}
