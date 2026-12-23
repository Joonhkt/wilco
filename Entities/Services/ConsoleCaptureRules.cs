namespace Entities.Services;

/// <summary>"Capture" of the VNC console: name of the downloaded PNG, "VM-date-time".</summary>
public static class ConsoleCaptureRules
{
    /// <summary>File name: cleaned VM name (letters, digits, hyphen), then "yyyy-MM-dd-HHmmss", as .png.</summary>
    public static string FileName(string? vmName, DateTime moment)
    {
        var name = new string((vmName ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray()).Trim('-', '.');
        if (name.Length == 0)
            name = "vm";
        return $"{name}-{moment:yyyy-MM-dd-HHmmss}.png";
    }
}
