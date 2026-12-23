using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Settings and integrations": parameters returned one line each, settings of an integration merged
///     onto the stored ones (what is omitted is kept, secret included), export file and summary of a check. No secret comes out
///     of here: only "set / not set" can be read, and the confirmation code of an import never goes through an agent.
/// </summary>
public static partial class InfraMcpRules
{
    private static readonly JsonSerializerOptions _IntegrationJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [GeneratedRegex("^(Description|Group|IgnoredValue)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex SettingHidden();

    [GeneratedRegex("^(ConfirmationCode|TechnicalDetails|ContentBase64)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TransferHidden();

    /// <summary>Parameters, one per line (key, value, label, default, bounds, origin); <paramref name="group" /> keeps those whose group contains it.</summary>
    public static string SettingsText(IEnumerable<SettingDto> settings, string? group, int limit)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var wanted = (group ?? "").Trim();
        var shown = settings.Where(s => wanted.Length == 0 || s.Group.Contains(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return Lines(shown, SettingLine, limit);
    }

    /// <summary>A parameter on one line, without its description.</summary>
    public static string SettingLine(SettingDto setting) => Inline(setting, 0, hidden: SettingHidden());

    /// <summary>Summary of a check or of an import load: parts and differences, without the confirmation code nor the content.</summary>
    public static string TransferText(object? value, int limit) => Describe(value, limit, true, TransferHidden());

    /// <summary>Exported file: name, parts, size, then the content in base 64 on its own line (nothing else is added to it).</summary>
    public static string ExportText(ConfigurationExportDto export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return string.Join(Environment.NewLine,
            Describe(export, MaxLimit, true, TransferHidden()),
            string.Format(C, Messages.Mcp_SReglages_ExportContent, export.ContentBase64.Length),
            export.ContentBase64);
    }

    /// <summary>
    ///     Settings of an integration to save or test: the stored ones, then what is given. Omitted secret = the stored one (service),
    ///     <paramref name="forgetCredential" /> removes it; <paramref name="optionsJson" />: JSON object of the options to change (names from list_integrations).
    /// </summary>
    public static (IntegrationUpsertRequest? Request, string? Error) IntegrationRequest(IntegrationDto current, bool? enabled, string? url, int? port, string? username,
        string? secret, bool forgetCredential, string? optionsJson)
    {
        ArgumentNullException.ThrowIfNull(current);
        var options = current.Options;
        if (!string.IsNullOrWhiteSpace(optionsJson))
        {
            try
            {
                if (JsonNode.Parse(optionsJson) is not JsonObject changes)
                    return (null, Messages.Mcp_SReglages_OptionsInvalid);
                var merged = JsonSerializer.SerializeToNode(current.Options, _IntegrationJson)!.AsObject();
                var known = merged.Select(p => p.Key).ToDictionary(k => k, StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in changes.ToList())
                {
                    if (!known.TryGetValue(key, out var name))
                        return (null, string.Format(C, Messages.Mcp_SReglages_OptionUnknown, key));
                    merged[name] = value?.DeepClone();
                }

                options = merged.Deserialize<IntegrationOptions>(_IntegrationJson)!;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or NotSupportedException)
            {
                return (null, Messages.Mcp_SReglages_OptionsInvalid);
            }
        }

        return (new IntegrationUpsertRequest
        {
            Enabled = enabled ?? current.Enabled, Url = url ?? current.Url, Port = port ?? current.Port, Username = username ?? current.Username,
            Secret = string.IsNullOrEmpty(secret) ? null : secret, ClearSecret = forgetCredential && string.IsNullOrEmpty(secret), Options = options
        }, null);
    }
}
