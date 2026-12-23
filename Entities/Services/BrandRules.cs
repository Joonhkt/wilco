using System.Text;
using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the branding ("Branding" section of Settings, first launch): accepted logo (PNG or SVG without script, 1 MB at most)
///     and support link (full web address, or nothing).
/// </summary>
public static partial class BrandRules
{
    /// <summary>Maximum size of the logo (1 MB): a format rule, like the length of the name, not a setting.</summary>
    public const int LogoMaxBytes = 1024 * 1024;

    public const string PngType = "image/png";
    public const string SvgType = "image/svg+xml";

    /// <summary>Maximum length of the support link.</summary>
    public const int SupportUrlMaxLength = 200;

    private static readonly byte[] _PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    ///     Type of the logo (PNG recognized by its signature, SVG by its tag), or the error to show: empty, too large, other format, or SVG that
    ///     could act (script, event handler, external link, XML entity).
    /// </summary>
    public static (string? ContentType, string? Error) CheckLogo(ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty || content.Length > LogoMaxBytes)
            return (null, Messages.Brand_Logo_Refused);
        if (content.StartsWith(_PngSignature))
            return (PngType, null);

        var text = Encoding.UTF8.GetString(content).TrimStart('﻿').TrimStart();
        if (!text.StartsWith('<') || !SvgTagRegex().IsMatch(text))
            return (null, Messages.Brand_Logo_Refused);
        // XML references decoded ("jav&#x61;script:") as for themes.
        return UnsafeSvgRegex().IsMatch(text) || !ThemePackage.IsSafeSvg(content.ToArray()) ? (null, Messages.Brand_Logo_Unsafe) : (SvgType, null);
    }

    /// <summary>Support link: empty (no link), or a full http(s) address, without spaces, of at most <see cref="SupportUrlMaxLength" /> characters.</summary>
    public static string? SupportUrlError(string? value)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0)
            return null;
        return text.Length <= SupportUrlMaxLength && !text.Any(char.IsWhiteSpace)
                                                  && Uri.TryCreate(text, UriKind.Absolute, out var uri)
                                                  && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? null
            : Messages.Brand_SupportUrl_Invalid;
    }

    /// <summary>What the sign-in page shows of the link ("support.example.com"), or null without a link.</summary>
    public static string? SupportUrlLabel(string? value) =>
        SupportUrlError(value) is null && Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
            ? uri.Host + (uri.AbsolutePath is "/" or "" ? "" : uri.AbsolutePath.TrimEnd('/'))
            : null;

    [GeneratedRegex(@"<svg[\s>]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SvgTagRegex();

    // Script, handlers (onload=…), javascript:, embedded HTML content, external links and XML entities (XXE): refused.
    [GeneratedRegex(@"<\s*script|\son[a-z]+\s*=|javascript:|<\s*(foreignObject|iframe|embed|object)\b|<!ENTITY|href\s*=\s*[""']?\s*(https?:|//|data:)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnsafeSvgRegex();
}
