using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Rules of the catalog of client operations and launches (entered parameters, reason for a destruction, new client),
///     shared by the UI and the API (which always revalidates).
/// </summary>
public static partial class ClientOperationValidator
{
    public const int MaxParameters = 20;
    public const int ValueMaxLength = 500;
    public const int ReasonMinLength = 5;
    public const int ReasonMaxLength = 500;

    /// <summary>Catalog operation: label, template, feature and confirmation allowed for the category, step, parameters.</summary>
    public static string? Upsert(ClientOperationUpsertRequest request)
    {
        if (request.Label is not { Length: >= 2 and <= 100 } label || label.Trim().Length != label.Length)
            return Messages.ClientOps_Validation_Label;
        if (request.Description is { Length: > 500 })
            return Messages.ClientOps_Validation_Description;
        if (request.TemplateId < 1 || request.ProjectId is < 1 || string.IsNullOrWhiteSpace(request.TemplateName) || request.TemplateName.Length > 200)
            return Messages.ClientOps_Validation_Template;
        if (!Enum.IsDefined(request.Category) || !Enum.IsDefined(request.Confirmation))
            return Messages.Error_Validation_Data;
        if (!ClientOperationRules.AllowedCapabilities(request.Category).Contains(request.Capability, StringComparer.Ordinal))
            return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_Capability, ClientOperationRules.CategoryLabel(request.Category));
        if (!ClientOperationRules.AllowedConfirmations(request.Category).Contains(request.Confirmation))
            return request.Category == ClientOperationCategory.Destroy ? Messages.ClientOps_Validation_DestroyConfirmation : Messages.ClientOps_Validation_DeployConfirmation;
        if (request.SortOrder is < 0 or > 999)
            return Messages.ClientOps_Validation_SortOrder;
        return Parameters(request.Parameters);
    }

    /// <summary>Parameters: 20 at most, unique Ansible variable names, labels, choices of a list, default of the right type, never for a secret.</summary>
    public static string? Parameters(IReadOnlyList<ClientOperationParameter> parameters)
    {
        if (parameters.Count > MaxParameters)
            return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterCount, MaxParameters);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parameters)
        {
            if (!NameRegex().IsMatch(p.Name ?? ""))
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterName, p.Name);
            if (!names.Add(p.Name!))
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterDuplicate, p.Name);
            if (p.Label is not { Length: >= 1 and <= 100 } || string.IsNullOrWhiteSpace(p.Label))
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterLabel, p.Name);
            if (p.Help is { Length: > 300 })
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterHelp, p.Name);
            if (!Enum.IsDefined(p.Type))
                return Messages.Error_Validation_Data;
            if (p.Type == ClientParameterType.Choice)
            {
                if (p.Choices.Count == 0 || p.Choices.Any(c => string.IsNullOrWhiteSpace(c.Value) || c.Value.Length > 200 || c.Label is not { Length: >= 1 and <= 200 })
                    || p.Choices.Select(c => c.Value).Distinct(StringComparer.Ordinal).Count() != p.Choices.Count)
                    return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterChoices, p.Label);
            }
            else if (p.Choices.Count > 0)
            {
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterChoices, p.Label);
            }

            if (string.IsNullOrEmpty(p.DefaultValue))
                continue;
            if (p.Type == ClientParameterType.Secret)
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_SecretDefault, p.Label);
            if (Value(p, p.DefaultValue) is { } error)
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_ParameterDefault, p.Label, error);
        }

        return null;
    }

    /// <summary>
    ///     Values entered at launch: each requested parameter (excluding variables provided by the application) that is required filled in,
    ///     a readable integer, a choice from the list, 500 characters at most without control characters. Unknown keys are ignored (never passed on).
    /// </summary>
    public static string? Values(IEnumerable<ClientOperationParameter> parameters, IReadOnlyDictionary<string, string?> values)
    {
        foreach (var p in ClientOperationRules.Asked(parameters))
        {
            var value = ClientOperationRules.Value(values, p.Name);
            if (value.Length == 0)
            {
                if (p.Required)
                    return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_Required, p.Label);
                continue;
            }

            if (Value(p, value) is { } error)
                return error;
        }

        return null;
    }

    /// <summary>Reason for a destruction: 5 to 500 characters.</summary>
    public static string? Reason(string? reason) =>
        reason?.Trim() is not { Length: >= ReasonMinLength and <= ReasonMaxLength }
            ? string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_Reason, ReasonMinLength, ReasonMaxLength)
            : ClientOperationRules.TemplateMarker(reason) is { } marker
                ? string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_JinjaMarker, marker)
                : null;

    /// <summary>New client of the deployment assistant: code (registry rules), company name, then the deployment parameters.</summary>
    public static string? Deploy(ClientDeployRequest request, IReadOnlyList<ClientOperationParameter> parameters) =>
        ClientValidator.Code(request.Code.Trim()) ?? ClientValidator.Name(request.Name.Trim()) ?? Values(parameters, request.Values);

    private static string? Value(ClientOperationParameter p, string value)
    {
        if (value.Length > ValueMaxLength || value.Any(char.IsControl))
            return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_Value, p.Label, ValueMaxLength);
        if (ClientOperationRules.TemplateMarker(value) is { } marker)
            return string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_JinjaMarkerField, p.Label, marker);
        return p.Type switch
        {
            ClientParameterType.Integer when !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) =>
                string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_Integer, p.Label),
            ClientParameterType.Choice when p.Choices.All(c => c.Value != value) =>
                string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_Choice, p.Label),
            _ => null
        };
    }

    // Name of an Ansible variable: letter or "_", then letters, digits, "_".
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();
}
