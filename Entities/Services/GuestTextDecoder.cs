using System.Text;

namespace Entities.Services;

/// <summary>
///     Text returned by a Windows VM (QEMU agent): the node script only rebuilds UTF-8 if the whole text is valid UTF-8; otherwise it
///     returns each byte as a character (Latin-1 view). A line in an OEM code page (850 in France: "É" = 0x90, non-breaking space = 0xFF)
///     therefore arrives as "U+0090hec ... suivantÿ: ". Here each line is rebuilt: UTF-8 if the bytes are, otherwise the OEM code page when
///     the line bears its mark (C1 control character, or "ÿ" before punctuation), otherwise left as is (Windows-1252 already readable).
/// </summary>
public static class GuestTextDecoder
{
    /// <summary>OEM code page of the guest when it is not known (France, Belgium).</summary>
    public const int OemCodePage = 850;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Lazy<Encoding?> Oem = new(() =>
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(OemCodePage);
        }
        catch (ArgumentException)
        {
            return null;
        }
    });

    /// <summary>Rebuilds the text of each line; an ASCII or already readable text comes back identical.</summary>
    public static string Repair(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.All(c => c < 0x80))
            return text ?? "";
        return string.Join('\n', text.Split('\n').Select(RepairLine));
    }

    private static string RepairLine(string line)
    {
        if (line.All(c => c < 0x80) || line.Any(c => c > 0xFF))
            return line;
        var bytes = Encoding.Latin1.GetBytes(line);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Not UTF-8: OEM code page if the line bears its mark.
        }

        return IsOem(line) && Oem.Value is { } oem ? oem.GetString(bytes) : line;
    }

    private static bool IsOem(string line)
    {
        if (line.Any(c => c is >= '\u0080' and <= '\u009F'))
            return true;
        for (var i = 0; i < line.Length - 1; i++)
            if (line[i] == 'ÿ' && line[i + 1] is ':' or ';' or '?' or '!')
                return true;
        return false;
    }
}
