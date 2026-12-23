using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: AI, connectors, settings": whatever is read from settings and integrations returns a secret as "set / not set",
///     never its value. Variables of a Semaphore task or environment, Gatus YAML file: values that may be a secret are masked before being
///     returned.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Value returned in place of a secret.</summary>
    public const string SecretMask = ClientOperationRules.Masked;

    [GeneratedRegex("secret|passw|passphrase|privatekey|private_key|apikey|api_key|token|credential|authorization", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VariableSecretName();

    /// <summary>
    ///     Variables of a Semaphore task or environment (JSON): masked, at all levels, the value of a key that the customer catalog declares
    ///     secret (<paramref name="catalogSecrets" />, like the API) or whose name means a secret; a text that is not a JSON object is not
    ///     returned.
    /// </summary>
    public static string? MaskVariables(string? json, IReadOnlySet<string> catalogSecrets)
    {
        ArgumentNullException.ThrowIfNull(catalogSecrets);
        if (string.IsNullOrWhiteSpace(json))
            return json;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return SecretMask;
        }

        if (node is null)
            return json;
        MaskNode(node, catalogSecrets);
        return node.ToJsonString();
    }

    private static void MaskNode(JsonNode node, IReadOnlySet<string> catalogSecrets)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                    if (obj[key] is { } child && (catalogSecrets.Contains(key) || VariableSecretName().IsMatch(key)))
                        obj[key] = SecretMask;
                    else if (obj[key] is { } deeper)
                        MaskNode(deeper, catalogSecrets);
                break;
            case JsonArray array:
                foreach (var item in array.Where(i => i is not null))
                    MaskNode(item!, catalogSecrets);
                break;
        }
    }

    /// <summary>Semaphore environment without the value of its secret variables.</summary>
    public static SemaphoreEnvironmentDto Masked(SemaphoreEnvironmentDto environment, IReadOnlySet<string> catalogSecrets)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment with { ExtraVarsJson = MaskVariables(environment.ExtraVarsJson, catalogSecrets) ?? "{}" };
    }

    /// <summary>Semaphore task without the value of its secret variables.</summary>
    public static SemaphoreTaskDto Masked(SemaphoreTaskDto task, IReadOnlySet<string> catalogSecrets)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task with { ExtraVarsJson = MaskVariables(task.ExtraVarsJson, catalogSecrets) };
    }

    /// <summary>Lines of the Gatus YAML file without the values of the request headers and body (which may carry a token).</summary>
    public static IReadOnlyList<string> GatusYamlLines(string? yaml)
    {
        var lines = new List<string>();
        var inHeaders = false;
        foreach (var raw in (yaml ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            var indent = line.Length - line.TrimStart().Length;
            if (indent == 4 && line.TrimStart().StartsWith("headers:", StringComparison.Ordinal))
            {
                inHeaders = true;
                lines.Add(line);
                continue;
            }

            if (indent <= 4)
                inHeaders = false;
            if (inHeaders && indent > 4 && line.Contains(": ", StringComparison.Ordinal))
                lines.Add(line[..(line.IndexOf(": ", StringComparison.Ordinal) + 2)] + SecretMask);
            else if (indent == 4 && line.TrimStart().StartsWith("body:", StringComparison.Ordinal))
                lines.Add(line[..(line.IndexOf(':', StringComparison.Ordinal) + 2)] + SecretMask);
            else
                lines.Add(line);
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>Gatus file built from the probes: location, fingerprint, expected variables (their names), then the YAML cut at the limit.</summary>
    public static string GatusConfig(GatusConfigDto config, int limit)
    {
        ArgumentNullException.ThrowIfNull(config);
        var facts = Describe(config with { Yaml = "" }, limit);
        var yaml = GatusYamlLines(config.Yaml);
        return yaml.Count == 0 ? facts : facts + Environment.NewLine + Lines(yaml, line => line, limit);
    }

    /// <summary>Log of a Semaphore task: "time text", the last lines if the log exceeds the limit.</summary>
    public static string SemaphoreOutput(IReadOnlyList<SemaphoreOutputLine> output, int limit)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (output.Count == 0)
            return Messages.Mcp_List_Empty;
        var shown = output.Count > limit ? output.Skip(output.Count - limit).ToList() : [.. output];
        var text = string.Join(Environment.NewLine, shown.Select(l => l.Time.ToLocalTime().ToString("HH:mm:ss", C) + " " + MaskClientOutput(l.Output.TrimEnd())));
        return output.Count > limit ? string.Format(C, Messages.Mcp_List_Earlier, output.Count - limit) + Environment.NewLine + text : text;
    }
}
