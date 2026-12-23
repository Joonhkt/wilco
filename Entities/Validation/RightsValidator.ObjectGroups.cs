using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Object groups: rules shared by the UI and the API (which revalidates, then checks the groups and datacenters cited).</summary>
public static partial class RightsValidator
{
    /// <summary>Objects of a group at most: beyond that, a group of groups.</summary>
    public const int ObjectGroupMaxMembers = 2000;

    /// <summary>
    ///     Name (2 to 60 characters, without surrounding spaces), description (500 at most), {<see cref="ObjectGroupMaxMembers" />} objects
    ///     at most, each of a known kind, with an identifier ("dc/…" for an object of a datacenter) and a label of 200 characters at most.
    /// </summary>
    public static string? ObjectGroup(ObjectGroupUpsertRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Name is not { Length: >= 2 and <= 60 } || request.Name.Trim().Length != request.Name.Length)
            return Messages.ObjectGroups_Validation_Name;
        if (HiddenCharacters.NameError(request.Name) is { } hidden)
            return hidden;
        if (request.Description.Length > 500)
            return Messages.Validation_Description;
        if (request.Members.Count > ObjectGroupMaxMembers)
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.ObjectGroups_Validation_TooMany, ObjectGroupMaxMembers);
        return request.Members.Any(m => !ValidMember(m)) ? Messages.ObjectGroups_Validation_Member : null;
    }

    private static bool ValidMember(ObjectGroupMemberDto member) =>
        Enum.IsDefined(member.Type) && !string.IsNullOrWhiteSpace(member.Id) && member.Id.Length <= 200 && member.Id.Trim().Length == member.Id.Length
        && member.Label is not { Length: > 200 }
        && !member.Id.EndsWith("/" + ObjectGroupRules.Wildcard, StringComparison.Ordinal)
        && (!ObjectGroupRules.InDatacenter(member.Type) || member.Id.IndexOf('/', StringComparison.Ordinal) is > 0 and var slash && slash < member.Id.Length - 1);
}
