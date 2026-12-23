using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>MCP tools "Sensitive: restores and backup files": text of the files of a backup and of a delivered file.</summary>
public static partial class InfraMcpRules
{
    /// <summary>Items of a folder of a backup: "path: kind, size, date", one per line, cut at the limit; "none" if empty.</summary>
    public static string BackupFilesLines(IReadOnlyCollection<BackupFileEntry> entries, int limit) =>
        Lines(entries, BackupFileLine, limit);

    /// <summary>Results of a search, then the cap reached if it was.</summary>
    public static string BackupFilesSearch(BackupFileSearchDto found, int limit)
    {
        ArgumentNullException.ThrowIfNull(found);
        var text = BackupFilesLines(found.Results, limit);
        return found.Truncated ? text + Environment.NewLine + Messages.Mcp_SRestauration_Truncated : text;
    }

    /// <summary>File delivered into the VM: where it is written, the current one kept, read back or not, the number of the operation.</summary>
    public static string BackupFileRestored(string what, BackupFileRestoreResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var lines = new List<string> { string.Format(C, Messages.Mcp_SRestauration_Written, what, result.WrittenPath) };
        if (result.KeptPath is { Length: > 0 } kept)
            lines.Add(string.Format(C, Messages.Mcp_SRestauration_Kept, kept));
        lines.Add(result.Verified ? Messages.Mcp_SRestauration_Verified : Messages.Mcp_SRestauration_NotVerified);
        if (result.OperationNumber is { Length: > 0 } number)
            lines[0] += string.Format(C, Messages.Mcp_Op_Number, number);
        return string.Join(Environment.NewLine, lines);
    }

    private static string BackupFileLine(BackupFileEntry entry)
    {
        var facts = new List<string> { BackupFileKindText(entry.Kind) };
        if (entry.Size is { } size)
            facts.Add(DisplayFormat.Bytes(size));
        if (entry.Modified is { } modified)
            facts.Add(DisplayFormat.DateTimeMinutes(modified));
        return Words.Labeled(entry.Path, string.Join(", ", facts));
    }

    private static string BackupFileKindText(BackupFileKind kind) => kind switch
    {
        BackupFileKind.Disk => Messages.Mcp_SRestauration_Kind_Disk,
        BackupFileKind.Partition => Messages.Mcp_SRestauration_Kind_Partition,
        BackupFileKind.Directory => Messages.Mcp_SRestauration_Kind_Directory,
        BackupFileKind.File => Messages.Mcp_SRestauration_Kind_File,
        BackupFileKind.Link => Messages.Mcp_SRestauration_Kind_Link,
        _ => Messages.Mcp_SRestauration_Kind_Other
    };
}
