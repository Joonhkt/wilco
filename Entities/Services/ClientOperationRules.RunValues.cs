using Entities.Models;

namespace Entities.Services;

/// <summary>Parameters of a kept launch (<see cref="ClientRunValue" />) re-read as entered values.</summary>
public static partial class ClientOperationRules
{
    /// <summary>
    ///     Values entered for a launch, recovered from what was kept of it (<see cref="Display" />): a choice kept by its label
    ///     becomes its value again, a text or number is left as is; a secret (masked, never kept) and a parameter the operation no longer
    ///     declares are left out. Without known parameters (operation removed from the catalog), the kept values as is.
    /// </summary>
    public static IReadOnlyDictionary<string, string> RawValues(IReadOnlyList<ClientOperationParameter>? parameters, IEnumerable<ClientRunValue> values)
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (value.Value == Masked)
                continue;
            if (parameters is null)
            {
                raw[value.Name] = value.Value;
                continue;
            }

            var parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, value.Name, StringComparison.OrdinalIgnoreCase));
            if (parameter is null || parameter.Type == ClientParameterType.Secret)
                continue;
            raw[parameter.Name] = parameter.Type == ClientParameterType.Choice
                ? parameter.Choices.FirstOrDefault(c => c.Label == value.Value)?.Value ?? value.Value
                : value.Value;
        }

        return raw;
    }
}
