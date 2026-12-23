using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Tracked image and number of its template (the same on every datacenter).</summary>
public sealed record CloudModelEntry(CloudImage Image, int VmId);

/// <summary>
///     What is under a template's number on a datacenter: a template or not, its mark (image and date), its creation date, its name
///     (a template without a mark is a wilco template only under the name wilco gives it).
/// </summary>
public sealed record CloudModelFound(bool IsTemplate, string? MarkImage, DateOnly? MarkDate, DateOnly? Created, string? Name = null);

/// <summary>
///     Cloud-init templates (pure core): tracked images read from Settings, mark written in the template's description (image and
///     image date), state of a cell, old template kept then deleted, schedule of the automatic refresh.
/// </summary>
public static partial class CloudModelRules
{
    /// <summary>
    ///     Tracked images ("debian-12=9201, ubuntu-2404=9202"): known image and valid number only, each one only once (the first
    ///     entry wins); the rest is ignored.
    /// </summary>
    public static IReadOnlyList<CloudModelEntry> ParseCatalog(string? text)
    {
        var entries = new List<CloudModelEntry>();
        foreach (var part in (text ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Split('=', 2, StringSplitOptions.TrimEntries) is not [var id, var number]
                || CloudImages.Find(id.ToLowerInvariant()) is not { } image
                || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                || vmId is < NewVmRules.MinVmId or > NewVmRules.MaxVmId
                || entries.Any(e => e.Image.Id == image.Id || e.VmId == vmId))
                continue;
            entries.Add(new CloudModelEntry(image, vmId));
        }

        return entries;
    }

    /// <summary>Text of the catalog ("debian-12=9201, ubuntu-2404=9202"): what Settings › Cloud-init templates: offered images saves.</summary>
    public static string WriteCatalog(IEnumerable<CloudModelEntry> entries) =>
        string.Join(", ", entries.Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Image.Id}={e.VmId}")));

    /// <summary>
    ///     Image ticked or unticked in Settings (no number to enter any more): when ticked, it automatically gets the number after the
    ///     highest one already given (<paramref name="firstVmId" /> if there is none), at the end of the list; when unticked, it leaves the list, the
    ///     others keep their number. Unknown image, or already in the requested state: the (re-read) catalog does not change.
    /// </summary>
    public static string ToggleCatalog(string? text, string imageId, bool on, int firstVmId)
    {
        var entries = ParseCatalog(text).ToList();
        var present = entries.FindIndex(e => e.Image.Id == imageId);
        if (on && present < 0 && CloudImages.Find(imageId) is { } image)
        {
            var next = entries.Count == 0 ? firstVmId : entries.Max(e => e.VmId) + 1;
            if (next is >= NewVmRules.MinVmId and <= NewVmRules.MaxVmId)
                entries.Add(new CloudModelEntry(image, next));
        }
        else if (!on && present >= 0)
            entries.RemoveAt(present);
        return WriteCatalog(entries);
    }

    /// <summary>Mark of a template (line of its description): "wilco-modele=debian-12;image=2026-10-14".</summary>
    public static string Mark(string imageId, DateOnly imageDate) =>
        string.Create(CultureInfo.InvariantCulture, $"wilco-modele={imageId};image={imageDate:yyyy-MM-dd}");

    /// <summary>Image and date of a template from its description; null without a mark.</summary>
    public static (string Image, DateOnly Date)? ReadMark(string? description) =>
        description is not null && MarkRegex().Match(description) is { Success: true } m
                               && DateOnly.TryParseExact(m.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (m.Groups["image"].Value, date)
            : null;

    /// <summary>
    ///     Template that a refresh may replace: its wilco mark for this image; without a mark (template from before the mark, description
    ///     rewritten through "Notes"), only if it has exactly the name wilco gives the template (<see cref="ModelName" />): a template
    ///     with another name placed under the number (a client's golden image…) is never copied nor destroyed. Never the mark of another image. The
    ///     machine itself is proven by the identity gate (markers taken at launch) and the template flag.
    /// </summary>
    public static bool Replaceable(string? description, string? name, CloudImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return ReadMark(description) is { } mark ? mark.Image == image.Id : string.Equals(name, ModelName(image), StringComparison.Ordinal);
    }

    /// <summary>Mark of the old template that is kept: "wilco-ancien=debian-12;n=9201;remplace=2026-10-20".</summary>
    public static string OldMark(string imageId, int vmId, DateOnly replaced) =>
        string.Create(CultureInfo.InvariantCulture, $"wilco-ancien={imageId};n={vmId};remplace={replaced:yyyy-MM-dd}");

    /// <summary>Replacement date of an old template that is kept; null if the description is not one.</summary>
    public static DateOnly? ReadOldMark(string? description) => ReadOld(description)?.Replaced;

    /// <summary>
    ///     Copy that wilco made when replacing one of its templates, and that can therefore be deleted after the delay: "old template" mark and
    ///     name given by wilco to this copy ("tpl-debian-12-ancien-1020", from the image and the day of the mark). Another name (copy of a renamed
    ///     template, or of a foreign template): never destroyed automatically.
    /// </summary>
    public static DateOnly? OwnOldModel(string? description, string? name) =>
        ReadOld(description) is { } old && CloudImages.Find(old.Image) is { } image && name == OldModelName(image, old.Replaced) ? old.Replaced : null;

    /// <summary>
    ///     Name of the copy wilco keeps when replacing one of its templates: derived from the image ("tpl-debian-12-ancien-1020"), never from the
    ///     current name of the template (a marked template renamed by an admin keeps a copy that <see cref="OwnOldModel" /> recognizes and cleans up).
    /// </summary>
    public static string OldModelName(CloudImage image, DateOnly replaced)
    {
        ArgumentNullException.ThrowIfNull(image);
        return OldName(ModelName(image), replaced);
    }

    private static (string Image, DateOnly Replaced)? ReadOld(string? description) =>
        description is not null && OldMarkRegex().Match(description) is { Success: true } m
                               && DateOnly.TryParseExact(m.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (m.Groups["image"].Value, date)
            : null;

    /// <summary>Old template to delete: replaced at least <paramref name="keepDays" /> days ago.</summary>
    public static bool Expired(DateOnly replaced, DateOnly today, int keepDays) => today.DayNumber - replaced.DayNumber >= Math.Max(1, keepDays);

    /// <summary>Name of the old template that is kept: "tpl-debian-12-ancien-1020" (63 characters at most, like a VM name).</summary>
    public static string OldName(string name, DateOnly replaced)
    {
        var suffix = string.Create(CultureInfo.InvariantCulture, $"-ancien-{replaced:MMdd}");
        return (name.Length + suffix.Length > 63 ? name[..(63 - suffix.Length)] : name) + suffix;
    }

    /// <summary>Name of a new template: "tpl-debian-12".</summary>
    public static string ModelName(CloudImage image) => $"tpl-{image.Id}";

    /// <summary>
    ///     State of a cell: nothing under the number → absent; a VM, or the template of another image → number taken; otherwise up to date, unless
    ///     the latest published image is more recent than that of the template (its mark, failing that its creation date).
    /// </summary>
    public static (CloudModelState State, DateOnly? ImageDate) State(CloudModelEntry entry, CloudModelFound? found, DateOnly? published)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (found is null)
            return (CloudModelState.Absent, null);
        // Template without a mark and with a name other than the expected one: not a wilco template, number taken (shown, never replaced).
        if (!found.IsTemplate || (found.MarkImage is { } other && other != entry.Image.Id)
                              || (found.MarkImage is null && found.Name != ModelName(entry.Image)))
            return (CloudModelState.Taken, null);
        var date = found.MarkImage is null ? found.Created : found.MarkDate;
        return (published is { } p && date is { } d && p > d ? CloudModelState.Stale : CloudModelState.UpToDate, date);
    }

    /// <summary>Version of an image: its date in the format of the imported file ("20261018", like <see cref="CloudImages.ImportFileName" />).</summary>
    public static string Version(DateOnly imageDate) => imageDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>
    ///     Latest image of each tracked image on the nodes ("Latest image" column in Settings): the most recent date of the templates
    ///     (up to date, outdated or with linked clones; neither absent nor number taken), its version, and how many of the datacenters read have it.
    /// </summary>
    /// <param name="catalog">Tracked images.</param>
    /// <param name="datacenters">Cells of each datacenter read.</param>
    public static IReadOnlyList<CloudImageLatestDto> Latest(IReadOnlyList<CloudModelEntry> catalog, IReadOnlyList<IReadOnlyList<CloudModelCellDto>> datacenters)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(datacenters);
        return
        [
            .. catalog.Select(entry =>
            {
                var dates = datacenters.Select(cells => cells.FirstOrDefault(c => c.ImageId == entry.Image.Id && c.State is not (CloudModelState.Absent or CloudModelState.Taken))
                        ?.ImageDate)
                    .OfType<DateOnly>().ToList();
                var latest = dates.Count == 0 ? (DateOnly?)null : dates.Max();
                return new CloudImageLatestDto
                {
                    Id = entry.Image.Id, Date = latest, Version = latest is { } d ? Version(d) : null, Datacenters = dates.Count(d => d == latest),
                    Total = datacenters.Count
                };
            })
        ];
    }

    /// <summary>The automatic refresh only touches an outdated template of a test datacenter (without arming, nothing else).</summary>
    public static bool AutoRefreshes(CloudModelState state, DatacenterProtection protection) =>
        state == CloudModelState.Stale && protection == DatacenterProtection.Test;

    /// <summary>Next slot (local time): the configured day and time, today if they have not passed, otherwise within the week.</summary>
    public static DateTime NextSlot(DateTime nowLocal, DayOfWeek day, int hour)
    {
        var ahead = ((int)day - (int)nowLocal.DayOfWeek + 7) % 7;
        var slot = nowLocal.Date.AddDays(ahead).AddHours(Math.Clamp(hour, 0, 23));
        return slot <= nowLocal ? slot.AddDays(7) : slot;
    }

    /// <summary>
    ///     Slot due (local time): the last configured day and time that passed, if that was less than <paramref name="window" /> ago (an old
    ///     slot is not caught up); null otherwise.
    /// </summary>
    public static DateTime? DueSlot(DateTime nowLocal, DayOfWeek day, int hour, TimeSpan window)
    {
        var slot = NextSlot(nowLocal, day, hour).AddDays(-7);
        return nowLocal - slot <= window ? slot : null;
    }

    /// <summary>Day read from the setting ("0" Sunday … "6" Saturday), Sunday if unreadable.</summary>
    public static DayOfWeek Day(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var day) && day is >= 0 and <= 6 ? (DayOfWeek)day : DayOfWeek.Sunday;

    /// <summary>
    ///     Is a VM a linked clone of this template? One of its disks relies on the template's base disk ("ceph-vm:base-9001-disk-0/vm-123-disk-0",
    ///     "local:9001/base-9001-disk-0.qcow2/123/vm-123-disk-0.qcow2"): Proxmox then refuses to delete the template.
    /// </summary>
    public static bool IsLinkedCloneOf(int templateVmId, IReadOnlyDictionary<string, string> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var id = templateVmId.ToString(CultureInfo.InvariantCulture);
        return config.Where(p => DiskKeyRegex().IsMatch(p.Key))
            .SelectMany(p => BaseDiskRegex().Matches(p.Value))
            .Any(m => m.Groups["id"].Value == id);
    }

    /// <summary>A template that is not an old template kept by the refresh ("tpl-debian-12-ancien-1410").</summary>
    public static bool IsOldModel(string name) => name.Contains("-ancien-", StringComparison.Ordinal);

    [GeneratedRegex(@"^(scsi|virtio|sata|ide|efidisk|tpmstate|unused)\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex DiskKeyRegex();

    [GeneratedRegex(@"base-(?<id>\d+)-disk-\d+(\.[a-z0-9]+)?/", RegexOptions.CultureInvariant)]
    private static partial Regex BaseDiskRegex();

    [GeneratedRegex(@"wilco-modele=(?<image>[a-z0-9-]+);image=(?<date>\d{4}-\d{2}-\d{2})")]
    private static partial Regex MarkRegex();

    [GeneratedRegex(@"wilco-ancien=(?<image>[a-z0-9-]+);n=\d+;remplace=(?<date>\d{4}-\d{2}-\d{2})")]
    private static partial Regex OldMarkRegex();
}
