using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Schedules that wait to be saved again: one audit line by wilco itself, which rings in the author's bell, or in that of the administrators once
/// the author is gone.</summary>
internal sealed class ScheduleNotices(IAuditService audit, IDatacenterRepository datacenters, IPasskeyJobScopeStore people, IAccessResolver resolver)
{
    /// <summary><c>updated</c>: wilco was updated and cannot tell whether they were wanted; otherwise, not approved as it is.</summary>
    public async Task WaitingAsync(string userId, string userEmail, IReadOnlyList<(string Name, string DatacenterId)> schedules, bool updated, CancellationToken ct)
    {
        if (schedules.Count == 0)
            return;
        var gone = await people.PersonGoneAsync(userId, ct) || await resolver.GoneAsync(userId, ct);
        var text = gone ? nameof(Messages.ActionPlanner_Audit_AuthorGone)
            : updated ? nameof(Messages.ActionPlanner_Audit_ToSaveUpdated)
            : nameof(Messages.ActionPlanner_Audit_ToSave);
        var ids = schedules.Select(s => s.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        var names = string.Join(", ", schedules.Select(s => s.Name));
        await audit.LogAsync(new AppUser(userId, userEmail, [], null, null) { Automated = true, AuditOrigin = AuditOrigins.System }, AuditActions.ActionSchedulePause,
            AuditEntityTypes.Datacenter, ids[0], new AuditContext
            {
                // Several datacenters: none is named rather than a wrong one.
                EntityName = TextRules.Cut(names, 200), Datacenter = ids.Count == 1 ? await datacenters.GetAsync(ids[0], ct) : null,
                Detail = AuditDetail.Of(text, ObjectList.Block(schedules.Select(s => s.Name)))
            });
    }
}
