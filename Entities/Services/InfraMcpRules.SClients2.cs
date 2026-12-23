using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>MCP tools "Sensitive: partners", pure core: "Organize the machines" of a client as an agent gives it.</summary>
public static partial class InfraMcpRules
{
    /// <summary>
    ///     Organized machines, one per entry "VMID=environment/role" ("101=Production/Database", "102=Test/-", "103=-/-" to remove the
    ///     classification); null and the reason otherwise.
    /// </summary>
    public static IReadOnlyList<ServerClassItem>? ServerClasses(IEnumerable<string>? entries, out string? problem)
    {
        problem = null;
        var items = new List<ServerClassItem>();
        var number = 0;
        foreach (var entry in entries ?? [])
        {
            number++;
            var head = (entry ?? "").Split('=', 2, StringSplitOptions.TrimEntries);
            var parts = head.Length == 2 ? head[1].Split('/', StringSplitOptions.TrimEntries) : [];
            if (parts.Length != 2 || !int.TryParse(head[0], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                || !TryClass<ServerEnvironment>(parts[0], out var environment) || !TryClass<ServerRole>(parts[1], out var role))
            {
                problem = string.Format(C, Messages.Mcp_SClients_BadEntry, number, "101=Production/Database");
                return null;
            }

            items.Add(new ServerClassItem { VmId = vmId, Environment = environment, Role = role });
        }

        return items;
    }

    /// <summary>Value of a classification: "-" for none, otherwise the name of a known value (case ignored, never a number).</summary>
    private static bool TryClass<T>(string text, out T? value) where T : struct, Enum
    {
        value = null;
        if (text == "-")
            return true;
        if (text.Length == 0 || char.IsDigit(text[0]) || !Enum.TryParse<T>(text, true, out var parsed) || !Enum.IsDefined(parsed))
            return false;
        value = parsed;
        return true;
    }
}
