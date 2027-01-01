using System.Globalization;
using Entities.Localization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Labels of the number catalog (docs/numeros.md): the object ("VM") and the action ("reboot") of a code, for the detail of an
///     operation. Pure core; configuration actions (family 5), specific to each object, have no common label (null).
/// </summary>
public static class OperationCatalog
{
    private static readonly PerLanguage<Dictionary<int, string>> _Objects = new(() => Messages.OperationCatalog_Objects.Split('|')
        .Select(p => p.Split('=', 2))
        .Where(p => p.Length == 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out _))
        .ToDictionary(p => int.Parse(p[0], CultureInfo.InvariantCulture), p => p[1]));

    /// <summary>Objects whose action 97 is a bulk job (several VMs, containers or backup groups).</summary>
    private static readonly HashSet<int> _BulkObjects = [OperationObjects.Vm, OperationObjects.Lxc, OperationObjects.DockerContainer, OperationObjects.Pbs];

    /// <summary>Label of the object ("VM", "host"); null for an unknown object.</summary>
    public static string? ObjectLabel(int obj) => _Objects.Value.TryGetValue(obj, out var label) ? label : null;

    /// <summary>
    ///     Label of the family of an action without a common label: "configuration" for family 5 (1151 of a VM), the action name for a
    ///     client (5151 "requested operation"), null otherwise. The operation detail shows it when the log has nothing better (step of a
    ///     chain, single task).
    /// </summary>
    public static string? FamilyLabel(OperationCode code)
    {
        if (code.Function / 10 != 5)
            return null;
        // Client (51xx): its family 5 actions have a name (docs/numeros.md): 5151 "requested operation".
        var client = Messages.OperationCatalog_ClientFamily5.Split('|');
        return code.Object == OperationObjects.Client && code.Function % 10 is var g && g >= 1 && g <= client.Length
            ? client[g - 1]
            : Messages.OperationCatalog_Configuration;
    }

    /// <summary>Label of the action, in lowercase ("reboot", "bulk job"); null for a configuration or unknown action.</summary>
    /// <summary>
    ///     Actions specific to an object within a common family (docs/numeros.md, "All functions"): the number alone is not enough, 86 is
    ///     RAM reclaimed on a VM and the certificate on a node or a PBS.
    /// </summary>
    private static readonly Dictionary<(int Object, int Function), Func<string>> _ObjectGestures = new()
    {
        [(OperationObjects.Vm, 80)] = () => Messages.OperationCatalog_DiskRemove,
        // VM pool (docs/numeros.md, 61 of a VM or an LXC): never Ceph's family 6 ("OSD").
        [(OperationObjects.Vm, 61)] = () => Messages.OperationCatalog_GuestPool,
        [(OperationObjects.Lxc, 61)] = () => Messages.OperationCatalog_GuestPool,
        [(OperationObjects.Lxc, 80)] = () => Messages.OperationCatalog_DiskRemove,
        [(OperationObjects.Vm, 82)] = () => Messages.OperationCatalog_ZfsReplication,
        [(OperationObjects.Lxc, 82)] = () => Messages.OperationCatalog_ZfsReplication,
        [(OperationObjects.Vm, 84)] = () => Messages.OperationCatalog_DiskIoLimit,
        [(OperationObjects.Vm, 85)] = () => Messages.OperationCatalog_CpuBulk,
        [(OperationObjects.Vm, 86)] = () => Messages.OperationCatalog_RamReclaim,
        // Package update (81 of a VM or an LXC): a single name for the banner, Tasks, "Its life" and the Audit, never
        // the bare "update" of family 8.
        [(OperationObjects.Vm, 81)] = () => Messages.OperationCatalog_GuestPackages,
        [(OperationObjects.Lxc, 81)] = () => Messages.OperationCatalog_GuestPackages,
        // Action scheduler (21, 81 to 86, docs/numeros.md): not family 8 of nodes ("subscription banner").
        [(OperationObjects.Datacenter, 81)] = () => Messages.OperationCatalog_ScheduledAction,
        [(OperationObjects.Datacenter, 82)] = () => Messages.OperationCatalog_ScheduledAction,
        [(OperationObjects.Datacenter, 83)] = () => Messages.OperationCatalog_ScheduledAction,
        [(OperationObjects.Datacenter, 84)] = () => Messages.OperationCatalog_ScheduledAction,
        [(OperationObjects.Datacenter, 85)] = () => Messages.OperationCatalog_ScheduledAction,
        [(OperationObjects.Datacenter, 86)] = () => Messages.OperationCatalog_ScheduledAction,
    };

    /// <summary>
    ///     Actions specific to an object, read from the catalog ("11:94=detach a disk"): the family label would be wrong there ("arm" for
    ///     a detached disk). The <c>OperationCatalogTests</c> guard compares each code of docs/numeros.md.
    /// </summary>
    private static readonly PerLanguage<Dictionary<(int Object, int Function), string>> _OwnGestures = new(() => Messages.OperationCatalog_OwnGestures.Split('|')
        .Select(p => p.Split('=', 2))
        .Where(p => p.Length == 2)
        .Select(p => (Key: p[0].Split(':'), Label: p[1]))
        .Where(p => p.Key.Length == 2 && int.TryParse(p.Key[0], NumberStyles.None, CultureInfo.InvariantCulture, out _)
                                      && int.TryParse(p.Key[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
        .ToDictionary(p => (int.Parse(p.Key[0], CultureInfo.InvariantCulture), int.Parse(p.Key[1], CultureInfo.InvariantCulture)), p => p.Label));

    /// <summary>The action has a label specific to its object (not that of the family).</summary>
    private static bool HasOwnGesture(OperationCode code) =>
        _ObjectGestures.ContainsKey((code.Object, code.Function)) || _OwnGestures.Value.ContainsKey((code.Object, code.Function));

    public static string? FunctionLabel(OperationCode code)
    {
        if (code.Function == 97 && _BulkObjects.Contains(code.Object))
            return Messages.OperationCatalog_BulkJob;
        if (_ObjectGestures.TryGetValue((code.Object, code.Function), out var own))
            return own();
        if (_OwnGestures.Value.TryGetValue((code.Object, code.Function), out var ownLabel))
            return ownLabel;
        var family = code.Function / 10;
        var gesture = code.Function % 10;
        if (family is < 1 or > 9 || family == 5 || gesture < 1)
            return null;
        var gestures = Messages.ResourceManager.GetString("OperationCatalog_Family" + family.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture)
            ?.Split('|');
        return gestures is not null && gesture <= gestures.Length ? gestures[gesture - 1] : null;
    }

    /// <summary>Moment of the toast of a numbered operation: started (task followed), done at once, or finished (end of the task or job).</summary>
    public enum Moment
    {
        Launched,
        Done,
        Ended
    }

    /// <summary>
    ///     Toast message of a numbered operation: "Reboot of compta2 started" (the short number follows, without a period).
    ///     The action comes from the number's code, the target from <paramref name="label" /> ("Reboot — compta2", the part after the
    ///     dash); null without a readable number or action name (the usual message stays). <paramref name="target" />: the known target
    ///     (VM name of a task), instead.
    /// </summary>
    public static string? ToastMessage(string? label, string? number, Moment moment, string? target = null)
    {
        if (!OperationNumber.TryParse(number, out var parsed) || Noun(parsed.Code) is not { } noun)
            return null;
        target = string.IsNullOrWhiteSpace(target) ? Target(label) : target.Trim();
        // Action named by its verb ("Shut down": one verb per action): "Shut down compta2: started".
        if (noun.Verb)
        {
            var verbFormat = moment switch
            {
                Moment.Launched => Messages.OperationCatalog_VerbLaunched,
                Moment.Done => Messages.OperationCatalog_VerbDone,
                _ => Messages.OperationCatalog_VerbEnded
            };
            return string.Format(CultureInfo.CurrentCulture, verbFormat, target is null ? noun.Text : $"{noun.Text} {target}");
        }

        var subject = target is null ? noun.Text
            : string.Format(CultureInfo.CurrentCulture, StartsWithVowel(target) ? Messages.OperationCatalog_OfVowel : Messages.OperationCatalog_Of, noun.Text, target);
        var format = (moment, noun.Feminine) switch
        {
            (Moment.Launched, false) => Messages.OperationCatalog_LaunchedM,
            (Moment.Launched, true) => Messages.OperationCatalog_LaunchedF,
            (Moment.Done, false) => Messages.OperationCatalog_DoneM,
            (Moment.Done, true) => Messages.OperationCatalog_DoneF,
            (_, false) => Messages.OperationCatalog_EndedM,
            _ => Messages.OperationCatalog_EndedF
        };
        return string.Format(CultureInfo.CurrentCulture, format, subject);
    }

    /// <summary>Name of the action ("Restore", "Reboot"), its label otherwise ("Move a disk"); null for an unknown action.</summary>
    public static string? Name(OperationCode code) => Noun(code)?.Text ?? (FunctionLabel(code) is { } label ? Capitalized(label) : null);

    /// <summary>
    ///     Name of the action ("Reboot") and its gender, or its verb ("Shut down", marked "/v"); null for an unknown action.
    /// </summary>
    private static (string Text, bool Feminine, bool Verb)? Noun(OperationCode code)
    {
        string? entry;
        if (code.Function == 97 && _BulkObjects.Contains(code.Object))
            entry = Messages.OperationCatalog_BulkJobNoun;
        // Action specific to the object: the family name would be wrong ("Arming" of a detached disk); the usual message stays.
        else if (HasOwnGesture(code))
            return null;
        else
        {
            var family = code.Function / 10;
            var gesture = code.Function % 10;
            if (family is < 1 or > 9 || gesture < 1)
                return null;
            var nouns = Messages.ResourceManager.GetString("OperationCatalog_Nouns" + family.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture)
                ?.Split('|');
            // Configuration (family 5): a single name for all its actions.
            entry = nouns is null ? null : family == 5 ? nouns[0] : gesture <= nouns.Length ? nouns[gesture - 1] : null;
        }

        var parts = entry?.Split('/');
        return parts is [{ Length: > 0 } text, var gender] ? (text, gender == "f", gender == "v") : null;
    }

    /// <summary>Target of an action label ("Reboot — compta2" → "compta2"); null without a dash.</summary>
    public static string? Target(string? label)
    {
        var index = label?.IndexOf(" — ", StringComparison.Ordinal) ?? -1;
        var target = index < 0 ? null : label![(index + 3)..].Trim();
        return string.IsNullOrEmpty(target) ? null : target;
    }

    private static bool StartsWithVowel(string text) => "aeiouàâéèêëîïôöûüAEIOUÀÂÉÈÊËÎÏÔÖÛÜ".Contains(text[0], StringComparison.Ordinal);

    /// <summary>The label capitalized ("Reboot"), for a title or a column.</summary>
    public static string Capitalized(string label) =>
        string.IsNullOrEmpty(label) ? label : char.ToUpper(label[0], CultureInfo.CurrentCulture) + label[1..];

    /// <summary>
    ///     When: "just now", "2 min ago", "3 h ago" (same day), "yesterday 22:00", then "09/10"; day read in the time zone
    ///     <paramref name="zone" />. The exact time is given on hover.
    /// </summary>
    public static string Ago(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var elapsed = now - at;
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        if (elapsed < TimeSpan.FromMinutes(1))
            return Messages.OperationCatalog_AgoNow;
        if (elapsed < TimeSpan.FromHours(1))
            return string.Format(CultureInfo.CurrentCulture, Messages.OperationCatalog_AgoMinutes, (int)elapsed.TotalMinutes);
        if (local.Date == today)
            return string.Format(CultureInfo.CurrentCulture, Messages.OperationCatalog_AgoHours, (int)elapsed.TotalHours);
        return local.Date == today.AddDays(-1)
            ? string.Format(CultureInfo.CurrentCulture, Messages.OperationCatalog_Yesterday, local.ToString("HH:mm", CultureInfo.InvariantCulture))
            : local.ToString("dd/MM", CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     Abbreviated UPID for the screen ("pve2…qmreboot:104": node, type, target), the full one on hover; the text as is if it cannot
    ///     be read.
    /// </summary>
    public static string ShortUpid(string upid)
    {
        var parts = upid.Split(':');
        if (parts.Length < 8 || !upid.StartsWith("UPID:", StringComparison.Ordinal))
            return upid;
        // PBS: one more field before the start (like TaskOf).
        var offset = parts.Length >= 10 ? 1 : 0;
        var target = parts[6 + offset];
        return string.IsNullOrEmpty(target) ? $"{parts[1]}…{parts[5 + offset]}" : $"{parts[1]}…{parts[5 + offset]}:{target}";
    }
}
