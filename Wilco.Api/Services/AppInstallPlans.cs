using System.Collections.Concurrent;
using System.Security.Cryptography;
using Entities.Resources;

namespace Wilco.Api.Services;

/// <summary>A rendered step: its name, the exact line run in the VM, the same line to show (secrets and link masked).</summary>
internal sealed record AppInstallScript(string Name, string Script, string Shown, bool Cleanup = false, bool Download = false);

/// <summary>Rendered installation: recorded version, job title, audit header, link hash, values to mask, steps.</summary>
internal sealed record AppInstallPrepared(
    string Version,
    string Title,
    string Head,
    string? LinkHash,
    IReadOnlyList<string> Hidden,
    IReadOnlyList<AppInstallScript> Scripts)
{
    /// <summary>Never the lines or the masked values in a log.</summary>
    public override string ToString() => $"AppInstallPrepared {{ Version = {Version}, Steps = {Scripts.Count} }}";
}

/// <summary>
///     Plan of an installation under passkey: bound to its person, its datacenter, its VM, its template and its revision, until its end (at most the
///     lifetime of the single-use link). Kept in memory only (the link token is never written, only its hash is at launch).
/// </summary>
internal sealed record AppInstallPlan(
    string Id,
    string UserId,
    string DatacenterId,
    int VmId,
    long TemplateId,
    int Revision,
    DateTimeOffset ExpiresAt,
    AppInstallPrepared Prepared)
{
    public override string ToString() => $"AppInstallPlan {{ Id = {Id}, VmId = {VmId}, TemplateId = {TemplateId}, Revision = {Revision} }}";
}

/// <summary>Current plans, in the API's memory: only one per person and VM (the last prepared), single use, purged past their end.</summary>
internal sealed class AppInstallPlans(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, AppInstallPlan> _Plans = new(StringComparer.Ordinal);

    /// <summary>Identifier of a plan: 128 random bits.</summary>
    public static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public void Add(AppInstallPlan plan)
    {
        var now = time.GetUtcNow();
        foreach (var (id, old) in _Plans)
            if (old.ExpiresAt <= now || (old.UserId == plan.UserId && old.DatacenterId == plan.DatacenterId && old.VmId == plan.VmId))
                _Plans.TryRemove(id, out _);
        _Plans[plan.Id] = plan;
    }

    /// <summary>Removes and returns the plan (single use: refused or played, it is no longer usable); null if unknown.</summary>
    public AppInstallPlan? Take(string? id) => id is not null && _Plans.TryRemove(id, out var plan) ? plan : null;

    /// <summary>
    ///     Refusal of a plan at launch (pure core): absent or expired, or prepared for another person, another datacenter, another VM, another
    ///     template or another revision of the template; null if it can be played as is.
    /// </summary>
    public static string? Refusal(AppInstallPlan? plan, string userId, string datacenterId, int vmId, long templateId, int revision, DateTimeOffset now)
    {
        if (plan is null || now >= plan.ExpiresAt)
            return Messages.AppInstall_PlanMissing;
        return plan.UserId == userId && plan.DatacenterId == datacenterId && plan.VmId == vmId && plan.TemplateId == templateId && plan.Revision == revision
            ? null
            : Messages.AppInstall_PlanChanged;
    }
}
