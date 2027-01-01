using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Accounts, groups, roles and permissions that an import adds, changes or removes: named one by one, a count hides an added administrator.</summary>
internal sealed class RightsChanges
{
    private readonly List<object> _Added = [];
    private readonly List<object> _Replaced = [];
    private readonly List<object> _Removed = [];

    public void Added(object row) => _Added.Add(row);

    public void Replaced(object row) => _Replaced.Add(row);

    public void Removed(object row) => _Removed.Add(row);

    /// <summary>One warning per kind of change; names read in the database, then in the file.</summary>
    public async Task<IReadOnlyList<string>> DescribeAsync(WilcoDbContext db, CancellationToken ct)
    {
        if (_Added.Count + _Replaced.Count + _Removed.Count == 0)
            return [];
        var names = new Dictionary<(Type, string), string>();
        foreach (var row in (IEnumerable<object>)
                 [
                     .. await db.Users.AsNoTracking().ToListAsync(ct), .. await db.Groups.AsNoTracking().ToListAsync(ct), .. await db.Roles.AsNoTracking().ToListAsync(ct),
                     .. await db.ObjectGroups.AsNoTracking().ToListAsync(ct), .. _Replaced, .. _Added
                 ])
            if (row switch
                {
                    UserRow user => (user.Id, user.Login),
                    GroupRow group => (group.Id, group.Name),
                    RoleRow role => (role.Id, role.Name),
                    ObjectGroupRow objects => (objects.Id, objects.Name),
                    _ => ((string Id, string Name)?)null
                } is { } named)
                names[(row.GetType(), named.Id)] = named.Name;

        string Name<T>(string id) => names.GetValueOrDefault((typeof(T), id), id);
        string? Text(object row) => row switch
        {
            UserRow user => user.Login,
            GroupRow group => group.Name,
            RoleRow role => role.Name,
            ObjectGroupRow objects => objects.Name,
            GroupMemberRow member => $"{Name<UserRow>(member.UserId)} → {Name<GroupRow>(member.GroupId)}",
            ObjectGroupMemberRow member => $"{member.MemberId} → {Name<ObjectGroupRow>(member.GroupId)}",
            RoleAssignmentRow right => (right.PrincipalType == PrincipalType.User ? Name<UserRow>(right.PrincipalId) : Name<GroupRow>(right.PrincipalId))
                                       + $" → {Name<RoleRow>(right.Profile)}"
                                       + (right.ScopeType == ScopeType.All ? "" : $" ({right.ScopeLabel ?? right.ScopeId})"),
            // Default notifications of a role: no permission.
            _ => null
        };
        var said = new List<string>();
        foreach (var (rows, sentence) in new[]
                 {
                     (_Added, Messages.Configuration_Warning_RightsAdded), (_Replaced, Messages.Configuration_Warning_RightsReplaced),
                     (_Removed, Messages.Configuration_Warning_RightsRemoved)
                 })
            if (rows.Select(Text).OfType<string>().Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } lines)
                said.Add(string.Format(CultureInfo.CurrentCulture, sentence, ObjectList.Block(lines)));
        return said;
    }
}
