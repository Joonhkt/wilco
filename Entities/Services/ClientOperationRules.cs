using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the client operation catalog: operations suggested from the Semaphore templates (category, function,
///     confirmation, parameters taken from the survey), operations shown on a client page, variables passed to the task (those provided
///     by the application, then the parameters entered), masked display of secrets.
/// </summary>
public static partial class ClientOperationRules
{
    /// <summary>Markers that Ansible reads as a Jinja template in an extra variable ("{{ 7*7 }}" would render 49): never passed on.</summary>
    private static readonly string[] _TemplateMarkers = ["{{", "{%", "{#"];

    /// <summary>First Jinja template marker found in the text, otherwise null.</summary>
    public static string? TemplateMarker(string? text) =>
        string.IsNullOrEmpty(text) ? null : _TemplateMarkers.FirstOrDefault(m => text.Contains(m, StringComparison.Ordinal));

    /// <summary>Variable of the client code (always passed).</summary>
    public const string CodeVariable = ClientRules.CodeVariable;

    /// <summary>Variable of the company name (always passed).</summary>
    public const string NameVariable = "client_name";

    /// <summary>Variable filled with the code retyped in the confirmation (if the operation declares it).</summary>
    public const string ConfirmationVariable = "confirmation";

    /// <summary>Variable filled with the reason for a destruction (if the operation declares it).</summary>
    public const string ReasonVariable = "motif";

    /// <summary>Value displayed instead of a secret parameter.</summary>
    public const string Masked = "••••••";

    /// <summary>Variables provided by the application: never asked of the operator.</summary>
    public static IReadOnlySet<string> ProvidedVariables { get; } =
        new HashSet<string>([CodeVariable, NameVariable, ConfirmationVariable, ReasonVariable], StringComparer.OrdinalIgnoreCase);

    /// <summary>Categories of the operations launched from a client's page (deployment has its wizard, destruction its own area).</summary>
    public static IReadOnlyList<ClientOperationCategory> FicheCategories { get; } =
        [ClientOperationCategory.Update, ClientOperationCategory.Maintenance];

    // =========================================================================================== Labels

    public static string CategoryLabel(ClientOperationCategory category) => category switch
    {
        ClientOperationCategory.Update => Messages.ClientOps_Category_Update,
        ClientOperationCategory.Deploy => Messages.ClientOps_Category_Deploy,
        ClientOperationCategory.Destroy => Messages.ClientOps_Category_Destroy,
        _ => Messages.ClientOps_Category_Maintenance
    };

    public static string ConfirmationLabel(ClientOperationConfirmation confirmation) => confirmation switch
    {
        ClientOperationConfirmation.Simple => Messages.ClientOps_Confirmation_Simple,
        ClientOperationConfirmation.Retype => Messages.ClientOps_Confirmation_Retype,
        _ => Messages.ClientOps_Confirmation_RetypeArmed
    };

    public static string ParameterTypeLabel(ClientParameterType type) => type switch
    {
        ClientParameterType.Integer => Messages.ClientOps_ParameterType_Integer,
        ClientParameterType.Choice => Messages.ClientOps_ParameterType_Choice,
        ClientParameterType.Secret => Messages.ClientOps_ParameterType_Secret,
        _ => Messages.ClientOps_ParameterType_Text
    };

    /// <summary>Functions that an operation of this category can require.</summary>
    public static IReadOnlyList<string> AllowedCapabilities(ClientOperationCategory category) => category switch
    {
        ClientOperationCategory.Deploy => [Capabilities.ClientsDeploy],
        ClientOperationCategory.Destroy => [Capabilities.ClientsDestroy],
        _ => [Capabilities.ClientsOperate, Capabilities.ClientsUpdate]
    };

    /// <summary>
    ///     Confirmations allowed for a category: destruction requires retyping and arming, deployment (new client) no arming.
    /// </summary>
    public static IReadOnlyList<ClientOperationConfirmation> AllowedConfirmations(ClientOperationCategory category) => category switch
    {
        ClientOperationCategory.Destroy => [ClientOperationConfirmation.RetypeArmed],
        ClientOperationCategory.Deploy => [ClientOperationConfirmation.Simple, ClientOperationConfirmation.Retype],
        _ => [ClientOperationConfirmation.Simple, ClientOperationConfirmation.Retype, ClientOperationConfirmation.RetypeArmed]
    };

    public static bool RequiresRetype(ClientOperationConfirmation confirmation) => confirmation != ClientOperationConfirmation.Simple;

    public static bool RequiresArming(ClientOperationConfirmation confirmation) => confirmation == ClientOperationConfirmation.RetypeArmed;

    /// <summary>
    ///     Does stopping a launched task require arming: yes for a destruction or a deployment (stopped midway, they leave the client
    ///     half done); no for a check, a restart or an operation of the catalog.
    /// </summary>
    public static bool StopRequiresArming(ClientRunKind kind) => kind is ClientRunKind.Destroy or ClientRunKind.Deploy;

    // =========================================================================================== Propositions

    /// <summary>Parameters of an operation taken from the template's survey (name, label, type, required, default, help, choices).</summary>
    public static IReadOnlyList<ClientOperationParameter> FromSurvey(IEnumerable<SemaphoreSurveyVar> survey) =>
    [
        .. survey.Where(v => !string.IsNullOrWhiteSpace(v.Name)).DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Select(v =>
        {
            var type = v.Type.Trim().ToLowerInvariant() switch
            {
                "int" or "integer" => ClientParameterType.Integer,
                "enum" => ClientParameterType.Choice,
                "secret" => ClientParameterType.Secret,
                _ => ClientParameterType.Text
            };
            var choices = type == ClientParameterType.Choice
                ? v.Values.Where(c => !string.IsNullOrWhiteSpace(c.Value))
                    .Select(c => new ClientParameterChoice { Label = string.IsNullOrWhiteSpace(c.Name) ? c.Value : c.Name.Trim(), Value = c.Value.Trim() })
                    .DistinctBy(c => c.Value, StringComparer.Ordinal).ToList()
                : [];
            var fallback = type == ClientParameterType.Choice && choices.Count == 0 ? ClientParameterType.Text : type;
            // A default that does not fit the type (text in an integer, value not in the list) is left out; a secret never has one.
            var value = v.DefaultValue?.Trim() is { Length: > 0 } text ? text : null;
            if (fallback == ClientParameterType.Secret
                || (fallback == ClientParameterType.Integer && !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                || (fallback == ClientParameterType.Choice && choices.All(c => c.Value != value)))
                value = null;
            return new ClientOperationParameter
            {
                Name = v.Name.Trim(), Label = string.IsNullOrWhiteSpace(v.Title) ? v.Name.Trim() : Trim(v.Title.Trim(), 100),
                Type = fallback, Required = v.Required, DefaultValue = value,
                Help = string.IsNullOrWhiteSpace(v.Description) ? null : Trim(v.Description.Trim(), 300),
                Choices = fallback == ClientParameterType.Choice ? choices : []
            };
        })
    ];

    /// <summary>
    ///     Category of a template, from its name and playbook (ignoring case and accents): destruction, deployment,
    ///     update (name starting with <paramref name="updatePrefix" />, or "update", "mise à jour"), otherwise maintenance.
    /// </summary>
    public static ClientOperationCategory Classify(string name, string? playbook, string? updatePrefix)
    {
        var text = Fold(name + " " + playbook);
        bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.Ordinal));
        if (Has("destroy", "detrui", "destruction"))
            return ClientOperationCategory.Destroy;
        if (Has("deploy", "deploi"))
            return ClientOperationCategory.Deploy;
        var prefix = string.IsNullOrWhiteSpace(updatePrefix) ? null : Fold(updatePrefix.Trim());
        if ((prefix is not null && Fold(name.Trim()).StartsWith(prefix, StringComparison.Ordinal)) || Has("update", "upgrade", "mise a jour"))
            return ClientOperationCategory.Update;
        return ClientOperationCategory.Maintenance;
    }

    /// <summary>Function required by default for a category.</summary>
    public static string DefaultCapability(ClientOperationCategory category) => category switch
    {
        ClientOperationCategory.Update => Capabilities.ClientsUpdate,
        ClientOperationCategory.Deploy => Capabilities.ClientsDeploy,
        ClientOperationCategory.Destroy => Capabilities.ClientsDestroy,
        _ => Capabilities.ClientsOperate
    };

    /// <summary>
    ///     Default confirmation: retyping the code to act (maintenance, deployment), retyping and arming for an update and a
    ///     destruction (production deeply affected).
    /// </summary>
    public static ClientOperationConfirmation DefaultConfirmation(ClientOperationCategory category) => category switch
    {
        ClientOperationCategory.Update or ClientOperationCategory.Destroy => ClientOperationConfirmation.RetypeArmed,
        _ => ClientOperationConfirmation.Retype
    };

    /// <summary>Operation suggested for a template: label, category, function, confirmation, parameters.</summary>
    public static ClientOperationUpsertRequest Propose(SemaphoreTemplateDto template, string? updatePrefix, int sortOrder = 100)
    {
        var category = Classify(template.Name, template.Playbook, updatePrefix);
        return new ClientOperationUpsertRequest
        {
            ProjectId = template.ProjectId > 0 ? template.ProjectId : null, TemplateId = template.Id, TemplateName = Trim(template.Name.Trim(), 200),
            Label = Trim(template.Name.Trim(), 100),
            Description = string.IsNullOrWhiteSpace(template.Description) ? null : Trim(template.Description.Trim(), 500),
            Category = category, Capability = DefaultCapability(category), Parameters = FromSurvey(template.SurveyVars),
            Confirmation = DefaultConfirmation(category), Active = true, SortOrder = sortOrder
        };
    }

    /// <summary>
    ///     Catalog suggestions ("Suggest" on the map, bulk add): one operation per template, in template order; those whose
    ///     template already has an operation in the catalog are marked as known (unticked by default).
    /// </summary>
    public static IReadOnlyList<ClientCatalogProposalDto> Proposals(IEnumerable<SemaphoreTemplateDto> templates, IEnumerable<ClientOperationDto> catalog,
        string? updatePrefix)
    {
        var known = catalog.Select(o => (o.ProjectId, o.TemplateId)).ToHashSet();
        return
        [
            .. templates.OrderBy(t => t.Id).Select((t, i) => new ClientCatalogProposalDto
            {
                Operation = Propose(t, updatePrefix, 100 + i), Known = known.Contains((t.ProjectId, t.Id))
            })
        ];
    }

    /// <summary>
    ///     Choices of a list entered in the catalog: "value=label" separated by ";" (or line breaks); a value alone also serves
    ///     as the label. Empty ones are ignored.
    /// </summary>
    public static IReadOnlyList<ClientParameterChoice> ParseChoices(string? text) =>
    [
        .. (text ?? "").Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(item =>
        {
            var parts = item.Split('=', 2, StringSplitOptions.TrimEntries);
            return new ClientParameterChoice { Value = parts[0], Label = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : parts[0] };
        }).Where(c => c.Value.Length > 0)
    ];

    /// <summary>Choices of a list as they are entered ("yes=Yes ; no=No"), a value alone if the label is the same.</summary>
    public static string FormatChoices(IEnumerable<ClientParameterChoice> choices) =>
        string.Join(" ; ", choices.Select(c => c.Label == c.Value ? c.Value : $"{c.Value}={c.Label}"));

    // =========================================================================================== Client page and launch

    /// <summary>Is the parameter provided by the application (code, company name, retyped code, reason) rather than entered?</summary>
    public static bool IsProvided(string name) => ProvidedVariables.Contains(name.Trim());

    /// <summary>Parameters asked of the operator (excluding variables provided by the application).</summary>
    public static IReadOnlyList<ClientOperationParameter> Asked(IEnumerable<ClientOperationParameter> parameters) =>
        [.. parameters.Where(p => !IsProvided(p.Name))];

    /// <summary>Initial values of the form: the default of each requested parameter, otherwise empty.</summary>
    public static Dictionary<string, string?> Defaults(IEnumerable<ClientOperationParameter> parameters) =>
        Asked(parameters).ToDictionary(p => p.Name, p => (string?)(p.DefaultValue ?? ""), StringComparer.Ordinal);

    /// <summary>
    ///     Operations launched from a client page that the <paramref name="allows" /> function permits: active, belonging to the page (update,
    ///     maintenance), sorted by category, then by rank and label.
    /// </summary>
    public static IReadOnlyList<ClientOperationDto> ForFiche(IEnumerable<ClientOperationDto> catalog, Func<string, bool> allows) =>
    [
        .. catalog.Where(o => o.Active && FicheCategories.Contains(o.Category) && allows(o.Capability))
            .OrderBy(o => FicheCategories.ToList().IndexOf(o.Category)).ThenBy(o => o.SortOrder).ThenBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase)
    ];

    /// <summary>Active operation of a category (deployment, destruction): the first by rank, then by number.</summary>
    public static ClientOperationDto? First(IEnumerable<ClientOperationDto> catalog, ClientOperationCategory category) =>
        catalog.Where(o => o.Active && o.Category == category).OrderBy(o => o.SortOrder).ThenBy(o => o.Id).FirstOrDefault();

    /// <summary>
    ///     Extra variables of the task (JSON object): always <c>client_code</c> and <c>client_name</c>, the retyped code (<c>confirmation</c>)
    ///     and the reason (<c>motif</c>) if the operation declares them, then the requested parameters (an integer as a number, the rest as text;
    ///     an empty optional parameter is not passed). Only declared parameters go through: an unknown key in the request is ignored.
    /// </summary>
    public static string Variables(IEnumerable<ClientOperationParameter> parameters, string code, string name, IReadOnlyDictionary<string, string?> values,
        string? confirmCode = null, string? reason = null)
    {
        var list = parameters.ToList();
        // Last barrier (entered values are refused at validation): a company name or a value kept from before is not sent.
        if (new[] { code, name, confirmCode, reason }.Concat(values.Values).Select(TemplateMarker).FirstOrDefault(m => m is not null) is { } marker)
            throw new ArgumentException(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_JinjaMarker, marker), nameof(values));
        var json = new JsonObject { [CodeVariable] = code, [NameVariable] = name };
        bool Declares(string variable) => list.Any(p => string.Equals(p.Name.Trim(), variable, StringComparison.OrdinalIgnoreCase));
        if (Declares(ConfirmationVariable) && !string.IsNullOrWhiteSpace(confirmCode))
            json[ConfirmationVariable] = confirmCode.Trim();
        if (Declares(ReasonVariable) && !string.IsNullOrWhiteSpace(reason))
            json[ReasonVariable] = reason.Trim();
        foreach (var parameter in Asked(list))
        {
            var value = Value(values, parameter.Name);
            if (value.Length == 0)
                continue;
            json[parameter.Name] = parameter.Type == ClientParameterType.Integer && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                ? JsonValue.Create(number)
                : JsonValue.Create(value);
        }

        return json.ToJsonString();
    }

    /// <summary>
    ///     Variables of a launch split for Semaphore: secret parameters leave the extra variables
    ///     ("environment" field of the task, returned in plain text by the Semaphore API) for the "secret" field, which Semaphore keeps encrypted,
    ///     tied to the task, and never returns. Secrets: null if there are none.
    /// </summary>
    public static (string Variables, string? Secrets) SplitSecrets(IEnumerable<ClientOperationParameter> parameters, string variablesJson)
    {
        var names = SecretNames(parameters);
        if (names.Count == 0 || JsonNode.Parse(variablesJson) is not JsonObject json)
            return (variablesJson, null);
        var secrets = new JsonObject();
        foreach (var key in json.Select(p => p.Key).Where(names.Contains).ToList())
        {
            var value = json[key];
            json.Remove(key);
            secrets[key] = value;
        }

        return (json.ToJsonString(), secrets.Count == 0 ? null : secrets.ToJsonString());
    }

    /// <summary>Names (case-insensitive) of the secret parameters.</summary>
    public static IReadOnlySet<string> SecretNames(IEnumerable<ClientOperationParameter> parameters) =>
        parameters.Where(p => p.Type == ClientParameterType.Secret).Select(p => p.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Extra variables of a task re-read from Semaphore (Integrations › Semaphore): the value of a key the catalog declares secret
    ///     is masked at every level (old tasks, whose secret was still sent in "environment"); text returned as is if nothing is masked, all
    ///     of it masked if it is not readable JSON.
    /// </summary>
    public static string? MaskSecrets(string? variablesJson, IReadOnlySet<string> secretNames)
    {
        ArgumentNullException.ThrowIfNull(secretNames);
        if (string.IsNullOrWhiteSpace(variablesJson) || secretNames.Count == 0)
            return variablesJson;
        try
        {
            // Read element by element: a name written twice in the same object keeps both values, each one masked.
            using var document = JsonDocument.Parse(variablesJson);
            using var stream = new MemoryStream();
            var masked = false;
            using (var writer = new Utf8JsonWriter(stream))
                Copy(document.RootElement, writer);
            return masked ? Encoding.UTF8.GetString(stream.ToArray()) : variablesJson;

            void Copy(JsonElement element, Utf8JsonWriter writer)
            {
                switch (element.ValueKind)
                {
                    case JsonValueKind.Object:
                        writer.WriteStartObject();
                        foreach (var property in element.EnumerateObject())
                        {
                            writer.WritePropertyName(property.Name);
                            if (secretNames.Contains(property.Name))
                            {
                                writer.WriteStringValue(Masked);
                                masked = true;
                            }
                            else
                                Copy(property.Value, writer);
                        }

                        writer.WriteEndObject();
                        break;
                    case JsonValueKind.Array:
                        writer.WriteStartArray();
                        foreach (var item in element.EnumerateArray())
                            Copy(item, writer);
                        writer.WriteEndArray();
                        break;
                    default:
                        element.WriteTo(writer);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Masked;
        }
    }

    /// <summary>Parameters of a launch as they are kept and displayed: those requested and filled in, with secrets masked.</summary>
    public static IReadOnlyList<ClientRunValue> Display(IEnumerable<ClientOperationParameter> parameters, IReadOnlyDictionary<string, string?> values) =>
    [
        .. Asked(parameters).Select(p => (Parameter: p, Value: Value(values, p.Name))).Where(x => x.Value.Length > 0).Select(x => new ClientRunValue(x.Parameter.Name,
            x.Parameter.Label, x.Parameter.Type == ClientParameterType.Secret ? Masked
            : x.Parameter.Type == ClientParameterType.Choice ? x.Parameter.Choices.FirstOrDefault(c => c.Value == x.Value)?.Label ?? x.Value
            : x.Value))
    ];

    /// <summary>Parameters of a launch in one line for the audit ("Service = web ; …"), secrets masked.</summary>
    public static string DisplayLine(IReadOnlyList<ClientRunValue> values) =>
        values.Count == 0 ? "" : string.Join(Words.Semicolon, values.Select(v => $"{v.Label} = {v.Value}"));

    /// <summary>Value entered for a parameter (case-insensitive key), without surrounding spaces; empty if absent.</summary>
    public static string Value(IReadOnlyDictionary<string, string?> values, string name)
    {
        if (values.TryGetValue(name, out var exact))
            return exact?.Trim() ?? "";
        return values.FirstOrDefault(v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";
    }

    // =========================================================================================== Outils

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd();

    /// <summary>Lowercase without accents (template classification).</summary>
    internal static string Fold(string text) => TextFold.Fold(text);
}
