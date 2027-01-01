using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>What remains to be fixed on a row of the series: its name, its IP (refused, or not yet checked).</summary>
public sealed record NewVmSeriesProblem(int Index, string Name, bool NameBad, bool IpBad);

/// <summary>
///     New VM in series (pure core, tested): "Count" next to the name; following names by the rule of
///     <see cref="GuestNameRules.Next" /> (web-01 → web-02), following IPs of the VNet (the last number + 1, each one checked by the API as
///     today), the no. of each VM derived from its IP. Each row can be edited; an error is stated on the row with the next free one; the
///     greyed button says how many VMs to fix. The API rechecks everything (<see cref="Refusal" />).
/// </summary>
public static partial class NewVmSeriesRules
{
    /// <summary>
    ///     Proposed list of <paramref name="count" /> VMs: the first as entered, then the following free names (excluding
    ///     <paramref name="used" /> and those of the series) and the following last numbers (without an entered IP: none).
    /// </summary>
    public static IReadOnlyList<NewVmSeriesItem> Propose(string? name, int? octet, int count, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        // Several VMs: the first carries its number too ("web" → "web-01"), the following ones derive from it.
        var first = Math.Max(1, count) > 1 ? GuestNameRules.Numbered(name) : (name ?? "").Trim();
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items = new List<NewVmSeriesItem>();
        for (var i = 0; i < Math.Max(1, count); i++)
        {
            var next = i == 0 ? first : GuestNameRules.Next(items[^1].Name, taken);
            // Name with no possible successor (empty): the row stays empty, to be entered.
            if (i > 0 && string.Equals(next, items[^1].Name, StringComparison.OrdinalIgnoreCase))
                next = "";
            taken.Add(next);
            items.Add(new NewVmSeriesItem(next, octet is { } o ? o + i : 0));
        }

        return items;
    }

    /// <summary>
    ///     Changes the number of VMs while keeping the rows already there (including hand-edited ones): extra rows follow the last one,
    ///     surplus ones are removed from the end.
    /// </summary>
    public static IReadOnlyList<NewVmSeriesItem> Resize(IReadOnlyList<NewVmSeriesItem> items, int count, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(used);
        if (items.Count == 0)
            return [];
        if (count <= items.Count)
            return [.. items.Take(Math.Max(1, count))];
        var taken = used.Concat(items.Select(i => i.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = items.ToList();
        while (list.Count < count)
        {
            var last = list[^1];
            var name = last.Name.Length == 0 ? "" : GuestNameRules.Next(last.Name, taken);
            taken.Add(name);
            list.Add(new NewVmSeriesItem(name, last.Octet > 0 ? NextOctet(list) : 0));
        }

        return list;
    }

    /// <summary>Name of the first VM typed again: the rows whose name was only proposed follow it, those typed by hand stay.</summary>
    public static IReadOnlyList<NewVmSeriesItem> Rename(IReadOnlyList<NewVmSeriesItem> items, string name, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return [];
        var names = used.ToList();
        var (before, after) = (Propose(items[0].Name, null, items.Count, names), Propose(name, null, items.Count, names));
        return [.. items.Select((item, i) => i == 0 ? item with { Name = name } : item.Name == before[i].Name ? item with { Name = after[i].Name } : item)];
    }

    /// <summary>Does row <paramref name="index" /> differ from the proposal ("changed")?</summary>
    public static bool Edited(IReadOnlyList<NewVmSeriesItem> items, IReadOnlyList<NewVmSeriesItem> proposed, int index)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(proposed);
        return index < items.Count && index < proposed.Count
               && (!string.Equals(items[index].Name.Trim(), proposed[index].Name, StringComparison.Ordinal) || items[index].Octet != proposed[index].Octet);
    }

    /// <summary>
    ///     Name refused on its row: Proxmox naming rule, already taken on the datacenter (""x" already exists"), or repeated in the series;
    ///     null if it is fine.
    /// </summary>
    public static string? NameRefusal(IReadOnlyList<NewVmSeriesItem> items, int index, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(used);
        var name = items[index].Name.Trim();
        if (name.Length == 0)
            return Messages.NewVmSeries_NameMissing;
        if (ProxmoxValidator.GuestName(name) is { } invalid)
            return invalid;
        if (used.Contains(name, StringComparer.OrdinalIgnoreCase))
            return string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_NameTaken, name);
        return items.Take(index).Any(i => string.Equals(i.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))
            ? Messages.NewVmSeries_NameRepeated
            : null;
    }

    /// <summary>Free name to offer in one click for the refused row: the next one, excluding taken names and the other rows.</summary>
    public static string NameSuggestion(IReadOnlyList<NewVmSeriesItem> items, int index, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(used);
        var others = items.Where((_, i) => i != index).Select(i => i.Name.Trim());
        var name = items[index].Name.Trim();
        // Empty or non-compliant name: the successor of the previous row.
        var from = name.Length > 0 && ProxmoxValidator.GuestName(name) is null ? name : index > 0 ? items[index - 1].Name.Trim() : "";
        return GuestNameRules.Next(from, used.Concat(others).Append(from));
    }

    /// <summary>IP repeated in the series (a row higher up has the same last number): the reason, otherwise null.</summary>
    public static string? OctetRepeated(IReadOnlyList<NewVmSeriesItem> items, int index)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items[index].Octet > 0 && items.Take(index).Any(i => i.Octet == items[index].Octet) ? Messages.NewVmSeries_IpRepeated : null;
    }

    /// <summary>
    ///     Last numbers to offer in one click to the rows <paramref name="rows" /> (IP to be entered or refused): starting from
    ///     <paramref name="start" /> (the first free one of the VNet, as for a single VM) and after the highest of the series, the free sequence
    ///     (.52, .53, .54), each row its own; neither in the series, nor already refused, within the range. A row without a free number is not in it.
    /// </summary>
    public static IReadOnlyDictionary<int, int> OctetSuggestions(IReadOnlyList<NewVmSeriesItem> items, IEnumerable<int> rows, VmIpRange range,
        IEnumerable<int> refused, int? start)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(refused);
        var skip = items.Select(i => i.Octet).Concat(refused).ToHashSet();
        var next = Math.Max(range.From, Math.Max(start ?? 0, items.Select(i => i.Octet).DefaultIfEmpty(0).Max() + 1));
        var suggestions = new Dictionary<int, int>();
        foreach (var row in rows.Order())
        {
            while (next <= range.To && skip.Contains(next))
                next++;
            if (next > range.To)
                break;
            suggestions[row] = next;
            skip.Add(next);
        }

        return suggestions;
    }

    /// <summary>
    ///     What greys out "Create the N VMs", written next to the button: "2 VMs to fix: IP of web-02, name of VM 3"; null if nothing
    ///     blocks.
    /// </summary>
    public static string? Blocker(IReadOnlyList<NewVmSeriesProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (problems.Count == 0)
            return null;
        var parts = problems.Select(p =>
        {
            var who = p.NameBad ? string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Vm, p.Index + 1) : p.Name;
            return p switch
            {
                { NameBad: true, IpBad: true } => string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Fix_Both, who),
                { NameBad: true } => string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Fix_Name, who),
                _ => string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Fix_Ip, who)
            };
        });
        return string.Format(CultureInfo.CurrentCulture, problems.Count == 1 ? Messages.NewVmSeries_Block_One : Messages.NewVmSeries_Block_Many,
            problems.Count, ObjectList.Block(parts));
    }

    /// <summary>
    ///     Recheck by the API: from 2 VMs to the cap <paramref name="max" />, each name according to the Proxmox rule, no repeated name or last
    ///     number (none on a bridge, <paramref name="onBridge" />); the reason, otherwise null.
    /// </summary>
    public static string? Refusal(IReadOnlyList<NewVmSeriesItem> items, int max, bool onBridge = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count < 2 || items.Count > max)
            return string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Refusal_Count, Math.Max(2, max));
        foreach (var item in items)
        {
            if (ProxmoxValidator.GuestName(item.Name?.Trim()) is { } invalid)
                return invalid;
        }

        if (items.GroupBy(i => i.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } name)
            return string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Refusal_NameRepeated, name.Key);
        return !onBridge && items.GroupBy(i => i.Octet).FirstOrDefault(g => g.Count() > 1) is { } octet
            ? string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Refusal_IpRepeated, octet.Key)
            : null;
    }

    /// <summary>Job title: "Créer 3 VM : web-01 à web-03".</summary>
    public static string Title(IReadOnlyList<NewVmSeriesItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return string.Format(CultureInfo.CurrentCulture, Messages.NewVmSeries_Job_Title, items.Count, items[0].Name.Trim(), items[^1].Name.Trim());
    }

    /// <summary>
    ///     Origin of the creation job: the page of the future VM ("Open the VM" of the final toast); in series, that of the first, followed
    ///     by the numbers of all of them in subtask order ("?serie=120041,120042"), read back at the end for "Add the N to" a backup.
    /// </summary>
    public static string Origin(string datacenterId, IReadOnlyList<int> vmIds)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        var path = $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmIds[0].ToString(CultureInfo.InvariantCulture)}";
        return vmIds.Count < 2 ? path : path + "?serie=" + string.Join(',', vmIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>
    ///     Finished series: its datacenter and the numbers of the VMs created (succeeded subtask), in order; null for another job, an unfinished series
    ///     or one with no VM created.
    /// </summary>
    public static (string DatacenterId, IReadOnlyList<int> VmIds)? Created(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job is not { Tool: ToolIds.NewVm, IsFinished: true } || SeriesOrigin().Match(job.Origin ?? "") is not { Success: true } match)
            return null;
        var ids = match.Groups["ids"].Value.Split(',').Select(id => int.Parse(id, NumberStyles.None, CultureInfo.InvariantCulture)).ToList();
        var created = ids.Where((_, i) => job.Phases.FirstOrDefault(p => p.Index == i) is { } phase
                                          && JobPhases.PhaseState(phase, JobPhases.StepsOf(job, i)) is JobState.Ok or JobState.Warning).ToList();
        return created.Count == 0 ? null : (Uri.UnescapeDataString(match.Groups["dc"].Value), created);
    }

    [GeneratedRegex(@"^/datacenters/(?<dc>[^/?#]+)/vms/\d{1,9}\?serie=(?<ids>\d{1,9}(,\d{1,9}){1,49})\z", RegexOptions.CultureInvariant)]
    private static partial Regex SeriesOrigin();

    /// <summary>Last number following the highest of the list.</summary>
    private static int NextOctet(IReadOnlyList<NewVmSeriesItem> items)
    {
        var used = items.Select(i => i.Octet).ToHashSet();
        var octet = items[^1].Octet + 1;
        while (used.Contains(octet))
            octet++;
        return octet;
    }
}
