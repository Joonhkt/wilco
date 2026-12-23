using System.Text.Json;
using Entities.Services;

namespace Entities.Settings;

/// <summary>
///     Presets of an installation (white label): JSON file placed on the server, read only once at startup, which gives the
///     values specific to an organization (name, IP ranges, prefixes…) without writing them into the code. The base project keeps its
///     neutral values; an organization receives its file.
///     Shape: <c>{ "reglages": { "clé du catalogue": "valeur" }, "roles": { "id d'un rôle intégré": "nom" } }</c>, <c>//</c> comments
///     allowed, other fields ignored. Each value goes through the Settings page check; an unknown key or a refused value is
///     discarded, never guessed. "roles" (optional) renames a non-locked built-in role (wilco: "Développeur").
/// </summary>
public static class SettingsPreset
{
    /// <summary>Maximum file size (64 KiB): a few dozen settings.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>Field that carries the settings.</summary>
    public const string SettingsField = "reglages";

    /// <summary>Optional field that renames built-in roles.</summary>
    public const string RolesField = "roles";

    private static readonly JsonDocumentOptions _Json = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 8 };

    /// <summary>A retained setting, normalized value.</summary>
    public sealed record Entry(SettingDefinition Definition, string Value);

    /// <summary>Installation name of a built-in role.</summary>
    public sealed record RoleEntry(string Id, string Name);

    /// <summary>Retained settings, discarded settings (technical reason, for the audit log), or the whole file refused.</summary>
    public sealed record Result(IReadOnlyList<Entry> Values, IReadOnlyList<string> Ignored, string? Error)
    {
        /// <summary>Renamed built-in roles.</summary>
        public IReadOnlyList<RoleEntry> Roles { get; init; } = [];
    }

    /// <summary>Reads the file: never an exception, an error says why nothing is retained.</summary>
    public static Result Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Refused("fichier vide");
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes)
            return Refused($"fichier de plus de {MaxBytes / 1024} Kio");

        try
        {
            using var document = JsonDocument.Parse(json, _Json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(SettingsField, out var settings) || settings.ValueKind != JsonValueKind.Object)
                return Refused($"objet « {SettingsField} » attendu");

            var values = new List<Entry>();
            var ignored = new List<string>();
            foreach (var property in settings.EnumerateObject())
            {
                if (SettingsCatalog.Find(property.Name) is not { } definition)
                    ignored.Add($"{property.Name} : clé inconnue du catalogue");
                else if (values.Any(v => v.Definition.Key == definition.Key))
                    ignored.Add($"{property.Name} : donnée deux fois, la première gardée");
                else if (Raw(property.Value) is not { } raw)
                    ignored.Add($"{property.Name} : texte, nombre ou booléen attendu");
                else if (SettingRules.Normalize(definition, raw) is var (normalized, error) && error is not null)
                    ignored.Add($"{property.Name} : {error}");
                else
                    values.Add(new Entry(definition, normalized!));
            }

            var roles = new List<RoleEntry>();
            if (document.RootElement.TryGetProperty(RolesField, out var names))
            {
                if (names.ValueKind != JsonValueKind.Object)
                    ignored.Add($"{RolesField} : objet attendu");
                else
                {
                    foreach (var property in names.EnumerateObject())
                    {
                        var name = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                        if (FunctionCatalog.BuiltInOrigin(property.Name) is not { Locked: false })
                            ignored.Add($"{RolesField}.{property.Name} : rôle intégré inconnu ou verrouillé");
                        else if (roles.Any(r => r.Id == property.Name))
                            ignored.Add($"{RolesField}.{property.Name} : donné deux fois, le premier gardé");
                        else if (name is not { Length: >= 2 and <= 60 } || name.Trim().Length != name.Length)
                            ignored.Add($"{RolesField}.{property.Name} : nom de 2 à 60 caractères attendu");
                        else
                            roles.Add(new RoleEntry(property.Name, name));
                    }
                }
            }

            return new Result(values, ignored, null) { Roles = roles };
        }
        catch (JsonException ex)
        {
            return Refused($"JSON illisible ({ex.Message})");
        }
    }

    private static string? Raw(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static Result Refused(string error) => new([], [], error);
}
