using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Health of an account restricted to pools or VMs of a datacenter ("do they have stuff in Health?"): pure core. The
///     datacenter block only keeps the items whose object is a VM in scope; never an infrastructure item (node, Ceph, storage,
///     network, token, certificate…), nor a text or counter that would betray a VM from elsewhere (no oracle).
/// </summary>
internal static partial class HealthPerimeter
{
    /// <summary>Checks whose object is a VM ("VM object"); all the others are infrastructure, never shown.</summary>
    public static readonly IReadOnlySet<string> GuestChecks = new HashSet<string>(StringComparer.Ordinal)
    {
        HealthCheckIds.VmLocked, HealthCheckIds.VmDuplicateName, HealthCheckIds.VmQemuOutdated, HealthCheckIds.SnapshotOld,
        HealthCheckIds.DiskNotBackedUp, HealthCheckIds.BackupsMissing, HealthCheckIds.BackupsLate, HealthCheckIds.BackupsToCheck, HealthCheckIds.ReplicationFailed,
        HealthCheckIds.ReplicationLate, HealthCheckIds.HaError, HealthCheckIds.HaPutBack, HealthCheckIds.RamReclaimInflated, HealthCheckIds.GuestLeftOff
    };

    /// <summary>All-or-nothing items: they name other VMs by nature (same name carried elsewhere), kept only if all are in scope.</summary>
    private static readonly IReadOnlySet<string> _Whole = new HashSet<string>(StringComparer.Ordinal) { HealthCheckIds.VmDuplicateName };

    /// <summary>Detail or precisions that name a node or a person (HA node, author of the removal, node of each VM with the same name): removed.</summary>
    private static readonly IReadOnlySet<string> _NoDetail = new HashSet<string>(StringComparer.Ordinal) { HealthCheckIds.HaError, HealthCheckIds.HaPutBack };

    /// <summary>Removed precisions: node of each VM with the same name, author of a RAM inflation (a person).</summary>
    private static readonly IReadOnlySet<string> _NoNotes = new HashSet<string>(StringComparer.Ordinal) { HealthCheckIds.VmDuplicateName, HealthCheckIds.RamReclaimInflated };

    /// <summary>
    ///     Block of a datacenter seen by a restricted account: only the "VM object" items on its VMs (<paramref name="covers" />: VM numbers of the
    ///     block), reduced to its VMs, title recounted; without "checks not done" nor requester (unless it is them). Null: block in error
    ///     (infrastructure text). <paramref name="maxItems" />: setting of the elements per item (beyond it, the title counts unlisted VMs).
    ///     <paramref name="scrub" />: the caller's mask (<see cref="GuestMask.Text" />) run over the labels, precisions and details
    ///     kept: target node of a replication, raw Proxmox error (nodes, addresses) become "another node".
    /// </summary>
    public static HealthSectionDto? Reduce(HealthSectionDto section, Func<int, bool> covers, string? email, int maxItems, Func<string, string>? scrub = null)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(covers);
        if (section.Kind != HealthSectionKind.Datacenter || section.Error is not null)
            return null;
        return section with
        {
            Findings = [.. section.Findings.Select(f => Reduce(f, section.Id, covers, maxItems, scrub)).OfType<HealthFindingDto>()],
            Skipped = [],
            SkippedTexts = null,
            RequestedBy = email is not null && string.Equals(email, section.RequestedBy, StringComparison.OrdinalIgnoreCase) ? section.RequestedBy : null
        };
    }

    /// <summary>The item reduced to the VMs in scope, or null: infrastructure, VM from elsewhere, or no VM in scope.</summary>
    public static HealthFindingDto? Reduce(HealthFindingDto finding, string datacenterId, Func<int, bool> covers, int maxItems, Func<string, string>? scrub = null)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.Check is not { } check || !GuestChecks.Contains(check))
            return null;
        bool Mine(string? link) => HealthClientRules.GuestOf(link) is { } g && string.Equals(g.DatacenterId, datacenterId, StringComparison.Ordinal) && covers(g.VmId);

        var ownLink = HealthClientRules.GuestOf(finding.Link) is not null;
        if (ownLink && !Mine(finding.Link))
            return null;
        var keep = finding.Items.Select((item, i) => (item, i)).Where(x => Mine(x.item.Link)).Select(x => x.i).ToList();
        if (_Whole.Contains(check) && keep.Count != finding.Items.Count)
            return null;
        if (keep.Count == 0 && !ownLink)
            return null;

        var reduced = keep.Count != finding.Items.Count;
        // Title recounted only if the original count is certain (whole list, a single equal number); otherwise a neutral title.
        var whole = finding.Items.Count < maxItems;
        string Title(string title, string language) =>
            !reduced ? title : (whole ? Recount(title, finding.Items.Count, keep.Count) : null) ?? Neutral(language, keep.Count);
        var noDetail = _NoDetail.Contains(check);
        var noNotes = _NoNotes.Contains(check);
        // Titles never run through the mask (the recount reads the original title); English texts masked in their language.
        string Clean(string text, string language) => scrub is null ? text : LanguageScope.Render(language, () => scrub(text));
        string? CleanOrNull(string? text, string language) => text is null ? null : Clean(text, language);
        var items = keep.Select(i => finding.Items[i])
            .Select(i => i with { Label = Clean(i.Label, Languages.French), Note = noNotes ? null : CleanOrNull(i.Note, Languages.French) }).ToList();
        return finding with
        {
            // "VMs on an old QEMU": severity drawn from the whole datacenter (ratio of the VMs from elsewhere) and link to an infrastructure tool
            // that a restricted account does not open (ToolPerimeterRules.GuestFunction): always Info, to the Inventory.
            Severity = check == HealthCheckIds.VmQemuOutdated ? HealthSeverity.Info : finding.Severity,
            Link = check == HealthCheckIds.VmQemuOutdated ? AppLinks.Inventory(datacenterId) : finding.Link,
            Title = Title(finding.Title, Languages.French),
            Detail = noDetail ? null : CleanOrNull(finding.Detail, Languages.French),
            Items = items,
            InventoryLink = reduced ? HealthService.InventoryLink(items) : finding.InventoryLink,
            Texts = finding.Texts?.ToDictionary(t => t.Key, t => t.Value with
            {
                Title = Title(t.Value.Title, t.Key),
                Detail = noDetail ? null : CleanOrNull(t.Value.Detail, t.Key),
                Items = t.Value.Items.Count == finding.Items.Count
                    ? [.. keep.Select(i => t.Value.Items[i]).Select(x => new HealthItemTexts(Clean(x.Label, t.Key), noNotes ? null : CleanOrNull(x.Note, t.Key)))]
                    : []
            }, StringComparer.Ordinal)
        };
    }

    /// <summary>The number <paramref name="before" /> of the title replaced by <paramref name="after" />; null if it does not appear exactly once.</summary>
    internal static string? Recount(string title, int before, int after)
    {
        var text = before.ToString(CultureInfo.InvariantCulture);
        var hits = Number().Matches(title).Where(m => m.Value == text).ToList();
        if (hits.Count != 1)
            return null;
        var hit = hits[0];
        return string.Concat(title.AsSpan(0, hit.Index), after.ToString(CultureInfo.InvariantCulture), title.AsSpan(hit.Index + hit.Length));
    }

    private static string Neutral(string language, int count) =>
        LanguageScope.Render(language, () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_Perimeter_Title, count));

    [GeneratedRegex(@"(?<![\d.,])\d+(?![\d.,]\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
