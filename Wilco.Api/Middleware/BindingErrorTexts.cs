using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Entities.Resources;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Wilco.Api.Middleware;

/// <summary>
///     Binding errors of a request body (missing field, empty body, unknown enumeration value, unreadable JSON) rendered as short
///     French sentences that name the field, never the framework's text nor the JSON reader's one (pure core, without HttpContext).
/// </summary>
internal static partial class BindingErrorTexts
{
    /// <summary>Error key of an unreadable JSON body in the response.</summary>
    internal const string BodyKey = "$";

    /// <summary>Errors per field; <paramref name="bodyType" />: type of the [FromBody] parameter (used to list the values of an enumeration).</summary>
    internal static Dictionary<string, string[]> Describe(ModelStateDictionary state, Type? bodyType)
    {
        var failed = state.Where(e => e.Value?.Errors.Count > 0).ToList();
        // Missing or "null" body: MVC adds an error without a key ("A non-empty request body is required.") and one on the parameter.
        if (failed.Any(e => e.Key.Length == 0))
            return new() { [BodyKey] = [Messages.Error_Validation_BodyEmpty] };

        // Unreadable JSON or badly typed field: the errors of the parameter itself ("request est obligatoire") are only its echo.
        if (failed.Any(e => e.Key.StartsWith(BodyKey, StringComparison.Ordinal)))
            failed = [.. failed.Where(e => e.Key.StartsWith(BodyKey, StringComparison.Ordinal))];

        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (key, entry) in failed)
        {
            // Missing required property: System.Text.Json refuses before model validation ("missing required properties including: 'Node'").
            if (MissingProperties(entry!) is { Count: > 0 } missing)
            {
                var prefix = key.Length > BodyKey.Length + 1 ? key[(BodyKey.Length + 1)..] + "." : "";
                foreach (var name in missing)
                    result[prefix + name] = [string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldRequired, Label(bodyType, prefix + name))];
                continue;
            }

            if (key == BodyKey)
            {
                result[BodyKey] = [Messages.Error_Validation_Body];
                continue;
            }

            if (key.StartsWith("$.", StringComparison.Ordinal))
            {
                var path = key[2..];
                result[path] = [FieldText(path, bodyType)];
                continue;
            }

            var field = Label(bodyType, key);
            // Unreadable address (?from=x) or path value: the framework's English text becomes "valeur invalide" naming the field.
            result[key] = [.. entry!.Errors.Select(e => IsRequiredMessage(e.ErrorMessage, field)
                ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldRequired, field)
                : FrameworkInvalidValue().IsMatch(e.ErrorMessage)
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldInvalid, field)
                    : AnnotationText(e.ErrorMessage, field))];
        }

        return result;
    }

    /// <summary>English messages of the DataAnnotations bounds (range, length) rendered in French; any other text stays as is.</summary>
    private static string AnnotationText(string message, string field)
    {
        if (AnnotationRange().Match(message) is { Success: true } range)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldRange, field, range.Groups[1].Value, range.Groups[2].Value);
        if (AnnotationMax().Match(message) is { Success: true } max)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldTooLong, field, max.Groups[1].Value);
        if (AnnotationMin().Match(message) is { Success: true } min)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldTooShort, field, min.Groups[1].Value);
        if (AnnotationAllowed().IsMatch(message))
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldInvalid, field);
        return message;
    }

    [GeneratedRegex(@"^The .+ field does not equal any of the values specified in AllowedValuesAttribute\.$", RegexOptions.Singleline)]
    private static partial Regex AnnotationAllowed();

    [GeneratedRegex(@"^The field .+ must be between (.+) and (.+)\.$", RegexOptions.Singleline)]
    private static partial Regex AnnotationRange();

    [GeneratedRegex(@"^The field .+ must be (?:a string or array type|a string) with (?:a minimum length of '?\d+'? and )?a maximum length of '?(\d+)'?\.$", RegexOptions.Singleline)]
    private static partial Regex AnnotationMax();

    [GeneratedRegex(@"^The field .+ must be (?:a string or array type|a string) with a minimum length of '?(\d+)'?(?: and a maximum length of '?\d+'?)?\.$", RegexOptions.Singleline)]
    private static partial Regex AnnotationMin();

    /// <summary>Names of the missing required properties that the JSON reader quotes (in the exception or its message), empty otherwise.</summary>
    private static List<string> MissingProperties(ModelStateEntry entry)
    {
        var names = new List<string>();
        foreach (var error in entry.Errors)
        {
            var texts = new List<string> { error.ErrorMessage };
            for (var ex = error.Exception; ex is not null; ex = ex.InnerException)
                texts.Add(ex.Message);
            foreach (var text in texts)
            {
                if (MissingPropertiesText().Match(text) is not { Success: true } found)
                    continue;
                names.AddRange(QuotedName().Matches(found.Groups[1].Value).Select(m => m.Groups[1].Value));
                return names;
            }
        }

        return names;
    }

    [GeneratedRegex(@"missing required (?:properties|constructor parameters?) including: (.+?)\.?$", RegexOptions.Singleline)]
    private static partial Regex MissingPropertiesText();

    [GeneratedRegex("'([^']+)'")]
    private static partial Regex QuotedName();

    /// <summary>English messages of the MVC binder for a malformed address value ("The value 'x' is not valid for From.", "The value 'x' is invalid.").</summary>
    [GeneratedRegex(@"^(?:The value '.*' (?:is not valid|is invalid)|The supplied value is invalid)(?: for .+)?\.$", RegexOptions.Singleline)]
    private static partial Regex FrameworkInvalidValue();

    /// <summary>Badly typed value of a field: unknown enumeration (allowed values listed) or invalid value.</summary>
    private static string FieldText(string path, Type? bodyType)
    {
        var field = Label(bodyType, path);
        var type = PropertyType(bodyType, path);
        type = type is null ? null : Nullable.GetUnderlyingType(type) ?? type;
        return type is { IsEnum: true }
            ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_EnumValue, field, AllowedValues(type))
            : string.Format(CultureInfo.CurrentCulture, Messages.Error_Validation_FieldInvalid, field);
    }

    /// <summary>
    ///     Values that the API really accepts: the names if the enumeration carries a text converter (<see cref="JsonConverterAttribute" />),
    ///     otherwise the numbers only ("0 (Delete)": the number to send, its name in parentheses).
    /// </summary>
    internal static string AllowedValues(Type type) =>
        type.GetCustomAttribute<JsonConverterAttribute>() is not null
            ? string.Join(", ", Enum.GetNames(type))
            : string.Join(", ", Enum.GetValues(type).Cast<object>().Select(v => $"{Convert.ToInt64(v, CultureInfo.InvariantCulture)} ({v})"));

    /// <summary>
    ///     Field name shown to the user: its <see cref="DisplayAttribute" /> (label from the resource file) when the body type
    ///     carries it, otherwise the property name.
    /// </summary>
    private static string Label(Type? bodyType, string path) =>
        Property(bodyType, path)?.GetCustomAttribute<DisplayAttribute>()?.GetName() is { Length: > 0 } label ? label : Last(path);

    /// <summary>"a.b[0].c" → type of property c (list: type of its elements), null if the path does not resolve.</summary>
    private static Type? PropertyType(Type? root, string path) => Element(Property(root, path)?.PropertyType);

    /// <summary>"a.b[0].c" → property c, null if the path does not resolve.</summary>
    private static PropertyInfo? Property(Type? root, string path)
    {
        var type = root;
        PropertyInfo? property = null;
        foreach (var raw in path.Split('.'))
        {
            var name = raw.Split('[')[0];
            type = Element(type);
            property = type?.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (property is null)
                return null;
            type = property.PropertyType;
        }

        return property;
    }

    private static Type? Element(Type? t) =>
        t is null || t == typeof(string) ? t
        : t.IsArray ? t.GetElementType()
        : t.IsGenericType && t.GetGenericArguments() is [var only] && typeof(System.Collections.IEnumerable).IsAssignableFrom(t) ? only
        : t;

    /// <summary>True if the message is the one DataAnnotations produces for "required" (compared to its own generation, no hard-coded text).</summary>
    private static bool IsRequiredMessage(string message, string field) =>
        string.Equals(message, new RequiredAttribute().FormatErrorMessage(field), StringComparison.Ordinal);

    private static string Last(string key)
    {
        var name = key[(key.LastIndexOf('.') + 1)..];
        var bracket = name.IndexOf('[', StringComparison.Ordinal);
        return bracket > 0 ? name[..bracket] : name;
    }
}
