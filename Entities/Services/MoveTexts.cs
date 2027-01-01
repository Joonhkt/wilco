using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Sentences of the check before a move (<see cref="MoveCheck" />), in the language of the person: what is in the way, and what to do.</summary>
public static class MoveTexts
{
    public static string Sentence(MoveReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        string V(string name) => reason.Values.GetValueOrDefault(name) ?? "";
        string Size(string name) => DisplayFormat.Bytes(long.TryParse(V(name), CultureInfo.InvariantCulture, out var bytes) ? bytes : 0);
        string When(string name) => long.TryParse(V(name), CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? DisplayFormat.DateTimeMinutes(DateTimeOffset.FromUnixTimeSeconds(seconds))
            : Messages.Move_NoCopy;
        return reason.Code switch
        {
            MoveCodes.RightMissing => Format(Messages.Move_RightMissing, V("rights")),
            MoveCodes.RightsUnread => Format(Messages.Move_RightsUnread, V("error")),
            MoveCodes.NoRoom => Format(reason.Blocks ? Messages.Move_NoRoom : Messages.Move_RoomShort, V("storage"), V("host"), Size("free"), Size("needed")),
            MoveCodes.OtherKind => Format(Messages.Move_OtherKind, V("from"), V("storage")),
            MoveCodes.StorageMissing => Format(Messages.Move_StorageMissing, V("host"), V("storage")),
            MoveCodes.ManagedStorage => Format(Messages.Move_ManagedStorage, V("storage"), V("host")),
            MoveCodes.CopyRunning => Format(Messages.Move_CopyRunning, V("host")),
            MoveCodes.CopyEnding => Format(Messages.Move_CopyEnding, V("host")),
            MoveCodes.CopyElsewhere => Format(Messages.Move_CopyElsewhere, V("host")),
            MoveCodes.CopiesUnread => Format(reason.Blocks ? Messages.Move_CopiesUnread : Messages.Move_CopiesUnknown, V("error")),
            MoveCodes.CopyThere => Format(Messages.Move_CopyThere, V("host"), When("last"), V("source")),
            MoveCodes.CopyFirst => Format(Messages.Move_CopyFirst, V("host"), V("source")),
            MoveCodes.CopyFailed => Format(Messages.Move_CopyFailed, V("host"), V("error"), When("last"), V("source")),
            MoveCodes.CopyLeft => Format(Messages.Move_CopyLeft, V("host")),
            MoveCodes.CopyByHand => Format(Messages.Move_CopyByHand, V("host"), V("age"), V("command"), V("source")),
            MoveCodes.CopyDoubtful => Format(Messages.Move_CopyDoubtful, V("host"), V("source")),
            _ => reason.Code
        };
    }

    /// <summary>The same reason, its hosts as the person may read them; one is hidden: the answer of the hypervisor, which may name it, is left out.</summary>
    public static MoveReason WithHosts(MoveReason reason, Func<string, string> shown)
    {
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(shown);
        var values = new Dictionary<string, string>(reason.Values, StringComparer.Ordinal);
        var hidden = false;
        foreach (var name in new[] { "host", "source" })
        {
            if (!values.TryGetValue(name, out var hosts))
                continue;
            values[name] = string.Join(", ", hosts.Split(", ").Select(shown).Distinct(StringComparer.Ordinal));
            hidden |= values[name] != hosts;
        }

        if (!hidden)
            return reason;
        if (values.ContainsKey("error"))
            values["error"] = "…";
        return reason with { Values = values };
    }

    /// <summary>Refusal of a move: what is in the way, one sentence per reason; nothing was changed.</summary>
    public static string Refusal(string guest, string host, MoveCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return Format(Messages.Error_Move_Refused, guest, host, string.Join(' ', check.Reasons.Where(r => r.Blocks).Select(Sentence)));
    }

    private static string Format(string text, params object[] values) => string.Format(CultureInfo.CurrentCulture, text, values);
}
