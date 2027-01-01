using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: storage, Ceph, PBS": the text of an object returned by the API, one line per fact
///     "Key: value", one line per item of a list, never JSON. A single core reads the properties of the DTO that the screen receives
///     (those that are secrets or hidden from the JSON never come out of it); the choices of a move typed as text are read here.
/// </summary>
public static partial class InfraMcpRules
{
    private const int DescribeDepth = 3;
    private const int InlineItems = 12;

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex WordBreak();

    [GeneratedRegex("secret|password|passphrase|privatekey|apikey", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();

    /// <summary>Text of an object or of a list that was read: facts of the object, then each list as "- …" lines cut at the limit.</summary>
    public static string Describe(object? value, int limit, bool secretFlags = false, Regex? hidden = null)
    {
        if (value is null)
            return Messages.Mcp_List_Empty;
        if (value is IEnumerable and not string)
        {
            var items = ((IEnumerable)value).Cast<object?>().ToList();
            return Lines(items, item => Inline(item, 0, secretFlags, hidden), limit);
        }

        if (IsScalar(value))
            return ScalarText(value, null);
        var lines = new List<string>();
        foreach (var property in Readable(value.GetType(), secretFlags, hidden))
        {
            var label = DescribeLabel(property.Name);
            var item = property.GetValue(value);
            if (item is null or string { Length: 0 })
                continue;
            if (item is IEnumerable and not string)
            {
                var list = ((IEnumerable)item).Cast<object?>().ToList();
                if (list.Count == 0)
                    continue;
                lines.Add(Words.Labeled($"{label} ({list.Count})", "").TrimEnd());
                lines.Add(Lines(list, one => "- " + Inline(one, 1, secretFlags, hidden), limit));
            }
            else
                lines.Add(Words.Labeled(label, IsScalar(item) ? ScalarText(item, property.Name) : Inline(item, 1, secretFlags, hidden)));
        }

        return lines.Count == 0 ? Messages.Mcp_List_Empty : string.Join(Environment.NewLine, lines);
    }

    /// <summary>An object on one line: "Key: value · Key: value" (empty values are left out, sub-objects in parentheses).</summary>
    public static string Inline(object? value, int depth, bool secretFlags = false, Regex? hidden = null)
    {
        switch (value)
        {
            case null:
                return Dash;
            case var scalar when IsScalar(scalar):
                return ScalarText(scalar, null);
            case IEnumerable and not string when depth >= DescribeDepth:
                return Dash;
            case IEnumerable and not string:
                var all = ((IEnumerable)value).Cast<object?>().ToList();
                return string.Join(", ", all.Take(InlineItems).Select(x => Inline(x, depth + 1, secretFlags, hidden)))
                       + (all.Count > InlineItems ? $" +{all.Count - InlineItems}" : "");
        }

        if (depth >= DescribeDepth)
            return Dash;
        var parts = new List<string>();
        foreach (var property in Readable(value.GetType(), secretFlags, hidden))
        {
            var item = property.GetValue(value);
            if (item is null || item is string { Length: 0 } || IsEmpty(item))
                continue;
            var text = IsScalar(item) ? ScalarText(item, property.Name) : Inline(item, depth + 1, secretFlags, hidden);
            parts.Add(depth == 0 || IsScalar(item) ? Words.Labeled(DescribeLabel(property.Name), text) : $"{DescribeLabel(property.Name)} ({text})");
        }

        return parts.Count == 0 ? Dash : string.Join(" · ", parts);
    }

    private static bool IsEmpty(object item) => item is IEnumerable e && e is not string && !e.Cast<object?>().Any();

    private static bool IsScalar(object value) =>
        // DateOnly: "01/11/2026" in the caller's language, never field by field.
        value is string or bool or DateTimeOffset or DateTime or DateOnly or TimeOnly or TimeSpan or Guid or LocalText or MoveCheck || value.GetType().IsPrimitive || value.GetType().IsEnum || value is decimal;

    private static string ScalarText(object value, string? name) =>
        value switch
        {
            string code when name is not null && CodeLabel(name, code) is { } label => label,
            bool b => LectYesNo(b),
            // Yes, yes but, no: with its reasons in plain sentences, never their codes.
            MoveCheck { Reasons.Count: > 0 } check => Words.Labeled(ValueText(check.Verdict), string.Join(' ', check.Reasons.Select(MoveTexts.Sentence))),
            MoveCheck check => ValueText(check.Verdict),
            Enum e => ValueText(e),
            DateTimeOffset at => DisplayFormat.DateTime(at),
            DateTime at => DisplayFormat.DateTime(new DateTimeOffset(at)),
            long bytes when name is { } n && LectIsBytes(n) => DisplayFormat.Bytes(bytes),
            double d when name is { } n && LectIsRatio(n, d) => LectPercent(d),
            double d => LectNumber(d),
            float f => LectNumber(f),
            decimal m => LectNumber((double)m),
            IFormattable f => f.ToString(null, CultureInfo.CurrentCulture),
            _ => value.ToString() ?? ""
        };

    /// <summary>
    ///     Returned properties: never those hidden from the JSON nor those whose name says it is a secret; with <paramref name="secretFlags" /> (reads
    ///     of the settings), a "set / not set" flag or a deadline (boolean, number, date, enumeration) of a secret is read, never its value.
    /// </summary>
    private static IEnumerable<PropertyInfo> Readable(Type type, bool secretFlags = false, Regex? hidden = null) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<JsonIgnoreAttribute>() is null
                        && (hidden is null || !hidden.IsMatch(p.Name))
                        && (!SecretName().IsMatch(p.Name) || secretFlags && IsSecretFlag(p.PropertyType)));

    private static bool IsSecretFlag(Type type)
    {
        var plain = Nullable.GetUnderlyingType(type) ?? type;
        return plain == typeof(bool) || plain == typeof(int) || plain == typeof(DateOnly) || plain == typeof(DateTimeOffset) || plain.IsEnum;
    }

    /// <summary>
    ///     Label of a read property (and not "Cpu usage", "Is empty" in English): "Mcp_Prop_&lt;Nom&gt;" from Messages.resx,
    ///     in the language of the call; a property without a label keeps its name split into words.
    /// </summary>
    private static string DescribeLabel(string name)
    {
        return PropertyLabel(name) ?? Humanized(name);
    }

    private static string Humanized(string name)
    {
        var text = WordBreak().Replace(name, " ").ToLowerInvariant();
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>
    ///     Value of a read enumeration (and not the raw "NoRule", "Up"): "Mcp_Val_&lt;Type&gt;_&lt;Valeur&gt;" from Messages.resx, in the
    ///     language of the call; a value without a label keeps its name split into words ("No rule"). A combination of flags is read value by value.
    /// </summary>
    private static string ValueText(Enum value) =>
        string.Join(", ", value.ToString().Split(", ").Select(name => ValueLabel(value.GetType(), name) ?? Humanized(name)));

    /// <summary>
    ///     Text code of a property ("month", "MAX", "no-history", "running"): "Mcp_Code_&lt;Propriété&gt;_&lt;code&gt;"
    ///     from Messages.resx (hyphen changed to "_"), in the language of the call; null for free text or a code without a label.
    /// </summary>
    public static string? CodeLabel(string property, string code) =>
        code.Length is 0 or > 32 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? null
            : Messages.ResourceManager.GetString($"Mcp_Code_{property}_{code.Replace('-', '_')}", CultureInfo.CurrentUICulture) is { Length: > 0 } label ? label : null;

    /// <summary>The Messages.resx label of a read enumeration value; null if there is none.</summary>
    public static string? ValueLabel(Type enumType, string name) =>
        Messages.ResourceManager.GetString($"Mcp_Val_{enumType.Name}_{name}", CultureInfo.CurrentUICulture) is { Length: > 0 } label ? label : null;

    /// <summary>The Messages.resx label of a read property; null if there is none.</summary>
    public static string? PropertyLabel(string name) =>
        Messages.ResourceManager.GetString("Mcp_Prop_" + name, CultureInfo.CurrentUICulture) is { Length: > 0 } label ? label
        // Two properties that differ only by case ("IoWaitPeak", "IowaitPeak") share a label: resources ignore the case of names.
        : Messages.ResourceManager.GetResourceSet(CultureInfo.CurrentUICulture, true, true)?.GetString("Mcp_Prop_" + name, true) is { Length: > 0 } any ? any : null;

    /// <summary>
    ///     Network cards of a move typed as text "VM number, card key, destination network, address" (one per line of the table;
    ///     missing address = suggest one); an unreadable line is returned in <paramref name="problem" />.
    /// </summary>
    public static IReadOnlyList<RelocationNicChoice> ParseRelocationNics(IEnumerable<string>? entries, out string? problem)
    {
        problem = null;
        var choices = new List<RelocationNicChoice>();
        foreach (var entry in entries ?? [])
        {
            var parts = entry.Split(['/', ' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length is < 3 or > 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            {
                problem = string.Format(C, Messages.Mcp_Lect_RelocationNicFormat, entry);
                return [];
            }

            choices.Add(new RelocationNicChoice { VmId = vmId, Key = parts[1], Network = parts[2], Ip = parts.Length == 4 ? parts[3] : null, Propose = parts.Length == 3 });
        }

        return choices;
    }

    /// <summary>Destination numbers of the VMs typed as "source number:destination number" ("auto": the first free one); an
    /// unreadable line is returned in <paramref name="problem" />.</summary>
    public static IReadOnlyList<RelocationVmIdChoice> ParseRelocationVmIds(IEnumerable<string>? entries, out string? problem)
    {
        problem = null;
        var choices = new List<RelocationVmIdChoice>();
        foreach (var entry in entries ?? [])
        {
            var parts = entry.Split(':', StringSplitOptions.TrimEntries);
            var auto = parts.Length == 2 && string.Equals(parts[1], "auto", StringComparison.OrdinalIgnoreCase);
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                || (!auto && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                problem = string.Format(C, Messages.Mcp_Lect_RelocationVmIdFormat, entry);
                return [];
            }

            choices.Add(new RelocationVmIdChoice { VmId = vmId, Propose = auto, TargetVmId = auto ? null : int.Parse(parts[1], CultureInfo.InvariantCulture) });
        }

        return choices;
    }
}
