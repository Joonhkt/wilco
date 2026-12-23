using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: VMs and CTs": short text of what the read actions of a VM, the bulk actions and Docker return.
///     One line per object, "key: value", read from the fields of the API DTO (already free of secrets); a field whose
///     name says it is a secret is never written, and neither are the values of an environment file.
/// </summary>
public static partial class InfraMcpRules
{
    private const int LectTextCap = 160;
    private const int LectInlineCap = 20;
    private const int LectDepthCap = 2;

    [GeneratedRegex("password|secret|passphrase|private.?key|api.?key|token", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LectSecretName();

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex LectWordBreak();

    private static readonly string[] _LectLabelNames = ["Name", "VmName", "Id", "VolId", "Key", "Node", "Storage", "Title", "Stack", "Host", "Label"];

    /// <summary>
    ///     Proxmox tasks returned by a generic read: the UPID shown (the one of the Tasks page, node and account masked for a member)
    ///     in place of the raw UPID, which remains the key to read the log in the API.
    /// </summary>
    public static IReadOnlyList<TaskDto> ShownUpids(IEnumerable<TaskDto> tasks) =>
        [.. tasks.Select(t => t with { Upid = t.UpidText ?? t.Upid, UpidText = null })];

    /// <summary>An object or a list of objects of a DTO, one line per object; the lists of an object follow, indented, cut at the limit.</summary>
    public static string LectGeneric(object? value, int limit)
    {
        if (value is null)
            return Messages.Mcp_List_Empty;
        if (value is not string && value is IEnumerable sequence && !LectIsScalar(value.GetType()))
            return Lines([.. sequence.Cast<object?>().Where(i => i is not null)], item => LectLine(item!, 0, true), limit);

        var lines = new List<string> { LectLine(value, 0, false) };
        foreach (var property in LectProperties(value).Where(p => LectIsObjectList(p.GetValue(value))))
        {
            var items = ((IEnumerable)property.GetValue(value)!).Cast<object?>().Where(i => i is not null).ToList();
            lines.Add(Words.Labeled(LectKey(property.Name), items.Count));
            lines.AddRange(items.Take(limit).Select(i => "  " + LectLine(i!, 1, true)));
            if (items.Count > limit)
                lines.Add("  " + string.Format(C, Messages.Mcp_List_More, items.Count - limit));
        }

        return string.Join(Environment.NewLine, lines.Where(l => l.Length > 0));
    }

    private static string LectLine(object item, int depth, bool inlineLists)
    {
        if (LectIsScalar(item.GetType()))
            return LectScalar(item, null) ?? Dash;
        var props = LectProperties(item).ToList();
        var label = LectLabel(item, props);
        var labelNames = LectLabelNames(item);
        var facts = new List<string?>();
        foreach (var property in props)
        {
            if (labelNames.Contains(property.Name))
                continue;
            var fact = LectProperty(property, property.GetValue(item), depth, inlineLists);
            if (fact is not null)
                facts.Add(fact);
        }

        return label.Length == 0 ? LectFacts([.. facts]) : Words.Labeled(label, LectFacts([.. facts]));
    }

    private static string? LectProperty(PropertyInfo property, object? value, int depth, bool inlineLists)
    {
        switch (value)
        {
            case null:
                return null;
            case bool flag:
                return flag ? LectKey(property.Name) : null;
        }

        if (LectSecretName().IsMatch(property.Name))
            return value is string { Length: 0 } ? null : LectKey(property.Name) + " : ***";

        if (LectIsScalar(value.GetType()))
            return LectFact(LectKey(property.Name), LectScalar(value, property));
        if (value is IEnumerable sequence)
        {
            var items = sequence.Cast<object?>().Where(i => i is not null).ToList();
            if (items.Count == 0)
                return null;
            if (items.All(i => LectIsScalar(i!.GetType())))
                return LectFact(LectKey(property.Name), LectInline(items.Select(i => LectScalar(i!, null) ?? Dash)));
            if (!inlineLists || depth >= LectDepthCap)
                return depth >= LectDepthCap ? LectFact(LectKey(property.Name), items.Count) : null;
            return LectFact(LectKey(property.Name), LectInline(items.Select(i => LectLine(i!, depth + 1, true))));
        }

        return depth >= LectDepthCap ? null : LectFact(LectKey(property.Name), "(" + LectLine(value, depth + 1, true) + ")");
    }

    private static string LectInline(IEnumerable<string> items)
    {
        var all = items.ToList();
        var text = string.Join(", ", all.Take(LectInlineCap));
        return all.Count > LectInlineCap ? text + string.Format(C, " +{0}", all.Count - LectInlineCap) : text;
    }

    private static IEnumerable<PropertyInfo> LectProperties(object item) =>
        item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead);

    private static HashSet<string> LectLabelNames(object item)
    {
        var names = LectProperties(item).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (names.Contains("VmId"))
            used.Add("VmId");
        if (_LectLabelNames.FirstOrDefault(names.Contains) is { } label)
            used.Add(label);
        return used;
    }

    private static string LectLabel(object item, IReadOnlyList<PropertyInfo> props)
    {
        var parts = new List<string>();
        foreach (var name in LectLabelNames(item).OrderBy(n => n == "VmId" ? 0 : 1))
        {
            var value = props.First(p => p.Name == name).GetValue(item);
            if (value is not null && LectScalar(value, props.First(p => p.Name == name)) is { Length: > 0 } text)
                parts.Add(text);
        }

        return string.Join(" ", parts);
    }

    private static bool LectIsObjectList(object? value) =>
        value is IEnumerable and not string && !LectIsScalar(value.GetType())
        && ((IEnumerable)value).Cast<object?>().FirstOrDefault(i => i is not null) is { } first && !LectIsScalar(first.GetType());

    private static bool LectIsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTimeOffset) || type == typeof(DateTime)
               || type == typeof(TimeSpan) || type == typeof(Guid) || type == typeof(DateOnly) || type == typeof(TimeOnly);
    }

    private static string? LectScalar(object value, PropertyInfo? property)
    {
        switch (value)
        {
            case string code when property is not null && CodeLabel(property.Name, code) is { } label:
                return label;
            // An enumeration by its label ("Blocking", "Free"), never its English name.
            case Enum e:
                return ValueText(e);
            case string text:
                var flat = Regex.Replace(text.Trim(), @"\s+", " ");
                return flat.Length > LectTextCap ? flat[..LectTextCap] + "..." : flat;
            case DateTimeOffset at:
                return LectAt(at);
            case DateTime date:
                return LectAt(new DateTimeOffset(date));
            case DateOnly day:
                return day.ToString("d", CultureInfo.CurrentCulture);
            case TimeOnly time:
                return time.ToString("t", CultureInfo.CurrentCulture);
            case double or float or decimal when property is not null && LectIsRatio(property.Name, Convert.ToDouble(value, CultureInfo.InvariantCulture)):
                return LectPercent(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            case double or float or decimal:
                return LectNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            case long bytes when property is not null && LectIsBytes(property.Name):
                return DisplayFormat.Bytes(bytes);
            case bool flag:
                return LectYesNo(flag);
            default:
                return Convert.ToString(value, CultureInfo.CurrentCulture);
        }
    }

    private static bool LectIsBytes(string name) =>
        name.EndsWith("Bytes", StringComparison.Ordinal) || name is "MemUsed" or "MemTotal" or "MemMax" or "Mem" or "MaxMem" or "Disk" or "MaxDisk" or "Size" or "Used"
            or "Total" or "Free" or "DiskUsed" or "DiskTotal" or "SwapUsed" or "SwapTotal" or "KsmShared" or "Images" or "Containers" or "Volumes" or "BuildCache";

    /// <summary>Share from 0 to 1 named "…Usage" or "…Ratio" (never "Cpu usage: 0.14"): read as a percentage.</summary>
    private static bool LectIsRatio(string name, double value) =>
        (name.EndsWith("Usage", StringComparison.Ordinal) || name.EndsWith("Ratio", StringComparison.Ordinal)) && value is >= 0 and <= 1;

    private static string LectPercent(double ratio) => (ratio * 100).ToString("0.#", C) + " %";

    private static string LectKey(string property) => PropertyLabel(property) ?? LectWordBreak().Replace(property, " ").ToLowerInvariant();

    /// <summary>Files of a Docker stack: the whole compose file (the first lines), from the environment file only the names.</summary>
    public static string DockerStackFiles(DockerStackFilesDto files, int limit)
    {
        ArgumentNullException.ThrowIfNull(files);
        var lines = new List<string> { Words.Labeled(files.Stack, files.ComposeFile) };
        lines.AddRange(LectBlock("compose", files.Compose, limit));
        var names = files.Env.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.StartsWith('#') && l.Contains('=', StringComparison.Ordinal)).Select(l => l[..l.IndexOf('=', StringComparison.Ordinal)].Trim()).ToList();
        if (names.Count > 0)
            lines.Add(Words.Labeled("env", string.Join(", ", names) + " (" + Messages.Mcp_LectVm_EnvMasked + ")"));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Compose file applied last, with the date and the person.</summary>
    public static string DockerApplied(DockerAppliedDto applied, int limit)
    {
        ArgumentNullException.ThrowIfNull(applied);
        var lines = new List<string> { LectFacts(LectFact(Messages.Mcp_Lect_At, applied.AppliedAt is { } at ? LectAt(at) : null), LectFact(Messages.Mcp_LectVm_By, applied.AppliedBy)) };
        lines.AddRange(LectBlock("compose", applied.Compose, limit));
        return string.Join(Environment.NewLine, lines.Where(l => l.Length > 0));
    }

    private static IEnumerable<string> LectBlock(string title, string text, int limit)
    {
        var all = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (all.Count == 1 && all[0].Length == 0)
            return [Words.Labeled(title, Dash)];
        var shown = all.Take(limit).Select(l => "  " + l).ToList();
        if (all.Count > limit)
            shown.Add("  " + string.Format(C, Messages.Mcp_List_More, all.Count - limit));
        return new[] { Words.Labeled(title, all.Count) }.Concat(shown);
    }
}
