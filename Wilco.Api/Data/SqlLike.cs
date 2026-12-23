namespace Wilco.Api.Data;

/// <summary>ILIKE patterns ("\" escaping): a typed text is searched as is, "%" and "_" included.</summary>
internal static class SqlLike
{
    /// <summary>Escape character to pass to <c>EF.Functions.ILike</c>.</summary>
    public const string Escape = "\\";

    /// <summary>"contains" pattern: <c>%texte%</c>, text trimmed and escaped.</summary>
    public static string Contains(string value) => "%" + EscapeText(value.Trim()) + "%";

    /// <summary>"starts with" pattern: <c>texte%</c>, text trimmed and escaped.</summary>
    public static string StartsWith(string value) => EscapeText(value.Trim()) + "%";

    private static string EscapeText(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
