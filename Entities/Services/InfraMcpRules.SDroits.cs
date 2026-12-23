using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Permissions, directory and login permissions, read only": the objects of an object group typed as text for
///     "What it changes", "kind:identifier" ("Vm:dc1/101", "Group:…"). The replies are rendered by <see cref="Describe" />.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Longest accepted object identifier (that of the scope: "dc/zone/vnet", "pbs/datastore/namespace").</summary>
    public const int ObjectIdMax = 300;

    /// <summary>
    ///     Objects of a group typed as "kind:identifier" (kind: <see cref="ObjectMemberType" />, case-insensitive); an
    ///     unreadable entry (without ":", unknown or numeric kind, empty or too long identifier) is returned in <paramref name="problem" />.
    /// </summary>
    public static IReadOnlyList<ObjectGroupMemberDto> ParseObjectMembers(IEnumerable<string>? entries, out string? problem)
    {
        problem = null;
        var members = new List<ObjectGroupMemberDto>();
        foreach (var entry in entries ?? [])
        {
            var cut = entry.IndexOf(':', StringComparison.Ordinal);
            var kind = cut > 0 ? entry[..cut].Trim() : "";
            var id = cut > 0 ? entry[(cut + 1)..].Trim() : "";
            if (kind.Length == 0 || char.IsDigit(kind[0]) || !Enum.TryParse<ObjectMemberType>(kind, true, out var type) || !Enum.IsDefined(type)
                || id.Length == 0 || id.Length > ObjectIdMax)
            {
                problem = string.Format(C, Messages.Mcp_SDroits_BadMember, entry);
                return [];
            }

            members.Add(new ObjectGroupMemberDto { Type = type, Id = id });
        }

        return members;
    }
}
