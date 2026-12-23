using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Entered firewall profile (editor of Tools › Firewall profiles): null = OK, otherwise the message. Shared by front end and API.</summary>
public static class FirewallProfileValidator
{
    public const int MaxDescriptionLength = 256;
    public const int MaxRuleCommentLength = 200;
    public const int MaxVariables = 10;

    public static string? Profile(FirewallProfileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > FirewallProfileRules.MaxNameLength || request.Name.Any(char.IsControl))
            return Messages.FwProfile_NameInvalid;
        if (HiddenCharacters.NameError(request.Name) is { } hidden)
            return hidden;
        if (request.Description is { Length: > MaxDescriptionLength })
            return Messages.FwProfile_DescriptionTooLong;
        if (request.PolicyIn is { } pin && !ClusterFirewallRules.Policies.Contains(pin) || request.PolicyOut is { } pout && !ClusterFirewallRules.Policies.Contains(pout))
            return Messages.Validation_FirewallPolicy;
        if (request.Rules.Count == 0 && request.PolicyIn is null && request.PolicyOut is null)
            return Messages.FwProfile_Empty;
        if (request.Rules.Count > FirewallProfileRules.MaxRules)
            return string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_TooManyRules, FirewallProfileRules.MaxRules);
        if (request.Variables.Count > MaxVariables)
            return string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_TooManyVariables, MaxVariables);
        foreach (var variable in request.Variables)
        {
            if (Variable(variable) is { } error)
                return error;
        }

        if (request.Variables.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() != request.Variables.Count)
            return Messages.FwProfile_VariableTwice;
        var declared = request.Variables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        if (FirewallProfileRules.CitedVariables(request.Rules).FirstOrDefault(n => !declared.ContainsKey(n)) is { } unknown)
            return string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_VariableUnknown, unknown);
        for (var i = 0; i < request.Rules.Count; i++)
        {
            if (Rule(request.Rules[i], declared) is { } error)
                return string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_RuleError, i + 1, error);
        }

        return null;
    }

    /// <summary>A rule of the profile: inbound or outbound, and valid once its variables are replaced by a sample answer.</summary>
    public static string? Rule(FirewallProfileRuleDto rule, IReadOnlyDictionary<string, FirewallProfileVariableDto> variables)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(variables);
        if (rule.Type is not ("in" or "out"))
            return Messages.Validation_FirewallType;
        if (rule.Comment is { Length: > MaxRuleCommentLength })
            return Messages.Validation_FirewallComment;
        // An address variable in the ports (or the reverse) would give a rule that Proxmox refuses.
        if (Cites(rule.Dport, variables, FirewallProfileVariableKinds.Address) || Cites(rule.Source, variables, FirewallProfileVariableKinds.Ports)
            || Cites(rule.Dest, variables, FirewallProfileVariableKinds.Ports))
            return Messages.FwProfile_VariableKindMismatch;
        var sample = variables.ToDictionary(v => v.Key, v => v.Value.Kind == FirewallProfileVariableKinds.Ports ? "80" : "10.0.0.1", StringComparer.Ordinal);
        var probe = new FirewallProfileDto
        {
            Key = "x", Name = "x", Rules = [rule],
            Variables = [.. variables.Values.Select(v => v with { Required = false, Default = null })]
        };
        var (resolved, error) = FirewallProfileRules.Resolve(probe, sample);
        if (resolved is not null)
            return null;
        // The probe name ("x") must not show in the message: only the reason of the rule matters at saving.
        var prefix = string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_RuleInvalid, probe.Name, "");
        return error is not null && error.StartsWith(prefix, StringComparison.Ordinal) ? error[prefix.Length..] : error;
    }

    /// <summary>Variable: name (lowercase, digits, hyphen), label, kind, and its proposed value readable.</summary>
    public static string? Variable(FirewallProfileVariableDto variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        if (!FirewallProfileRules.VariableName().IsMatch(variable.Name ?? ""))
            return Messages.FwProfile_VariableNameInvalid;
        if (string.IsNullOrWhiteSpace(variable.Label) || variable.Label.Length > FirewallProfileRules.MaxNameLength)
            return Messages.FwProfile_VariableLabelInvalid;
        if (HiddenCharacters.NameError(variable.Label) is { } hidden)
            return hidden;
        if (variable.Kind is not (FirewallProfileVariableKinds.Ports or FirewallProfileVariableKinds.Address))
            return Messages.FwProfile_VariableKindInvalid;
        return Answer(variable, variable.Default);
    }

    /// <summary>Answer given to a variable (empty allowed: the mandatory rule is checked at application).</summary>
    public static string? Answer(FirewallProfileVariableDto variable, string? value)
    {
        ArgumentNullException.ThrowIfNull(variable);
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        return variable.Kind == FirewallProfileVariableKinds.Ports
            ? FirewallValidator.Ports(text, "tcp")
            : FirewallValidator.Address(text) ? null : Messages.Validation_FirewallSource;
    }

    private static bool Cites(string? value, IReadOnlyDictionary<string, FirewallProfileVariableDto> variables, string kind) =>
        value is not null && variables.Values.Any(v => v.Kind == kind && value.Contains($"{{{v.Name}}}", StringComparison.Ordinal));
}
