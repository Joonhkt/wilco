using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Cause of a failed HA start, read from the log of the last start task.</summary>
public enum HaStartCause
{
    /// <summary>No known cause in the log.</summary>
    Unknown,

    /// <summary>Storage or volume unavailable.</summary>
    Storage,

    /// <summary>Not enough memory on the node.</summary>
    Memory,

    /// <summary>Node or cluster quorum at fault.</summary>
    Node
}

/// <summary>Reading of the log of a start task (qmstart, vzstart) to say why HA could not start the VM.</summary>
public static class HaStartCauseRules
{
    /// <summary>Start task types of a VM or a container.</summary>
    public static bool IsStartTask(string? type) => type is "qmstart" or "vzstart";

    /// <summary>Classifies the log: the first recognized pattern wins, in the order storage, memory, node.</summary>
    public static HaStartCause Classify(IEnumerable<string>? lines)
    {
        var text = string.Join('\n', lines ?? []).ToLowerInvariant();
        if (text.Contains("storage", StringComparison.Ordinal) && (text.Contains("not online", StringComparison.Ordinal) || text.Contains("activate", StringComparison.Ordinal)
                || text.Contains("not available", StringComparison.Ordinal) || text.Contains("does not exist", StringComparison.Ordinal))
            || text.Contains("no such logical volume", StringComparison.Ordinal) || text.Contains("unable to open file", StringComparison.Ordinal))
            return HaStartCause.Storage;
        if (text.Contains("not enough memory", StringComparison.Ordinal) || text.Contains("cannot allocate memory", StringComparison.Ordinal)
            || text.Contains("out of memory", StringComparison.Ordinal) || text.Contains("not enough free memory", StringComparison.Ordinal))
            return HaStartCause.Memory;
        if (text.Contains("no quorum", StringComparison.Ordinal) || text.Contains("cluster not ready", StringComparison.Ordinal)
            || text.Contains("node is offline", StringComparison.Ordinal) || text.Contains("not online", StringComparison.Ordinal))
            return HaStartCause.Node;
        return HaStartCause.Unknown;
    }

    /// <summary>Sentence of the cause for the screen; empty if the cause is unknown.</summary>
    public static string Sentence(HaStartCause cause) => cause switch
    {
        HaStartCause.Storage => Messages.Sante_Fix_Ha_StartStorage,
        HaStartCause.Memory => Messages.Sante_Fix_Ha_StartMemory,
        HaStartCause.Node => Messages.Sante_Fix_Ha_StartNode,
        _ => ""
    };

    /// <summary>Last useful line of the log when no pattern is recognized (the raw error is better than silence).</summary>
    public static string LastLine(IEnumerable<string>? lines) =>
        (lines ?? []).Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && l != "TASK OK")?.Replace("TASK ERROR: ", "", StringComparison.Ordinal) ?? "";

    /// <summary>Full cause to add to the diagnosis: recognized pattern, otherwise last line of the log; empty without a log.</summary>
    public static string Reason(IReadOnlyList<string> lines)
    {
        var sentence = Sentence(Classify(lines));
        if (sentence.Length > 0)
            return sentence;
        var last = ErrorText.Short(LastLine(lines));
        return last.Length == 0 ? "" : string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ha_StartOther, last);
    }
}
