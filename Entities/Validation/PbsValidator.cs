using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Parameters of PBS reads (datastore, namespace, group): checked before composing an API path.</summary>
public static class PbsValidator
{
    /// <summary>Maximum depth of a PBS namespace.</summary>
    public const int MaxNamespaceDepth = 7;

    public static string? Datastore(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.PbsSafeId().IsMatch(value) ? Messages.Pbs_Validation_Datastore : null;

    /// <summary>Namespace: empty (root) or components separated by "/", 7 levels at most.</summary>
    public static string? Namespace(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        var parts = value.Split('/');
        return parts.Length > MaxNamespaceDepth || parts.Any(p => !RegexPatterns.PbsSafeId().IsMatch(p)) ? Messages.Pbs_Validation_Namespace : null;
    }

    public static string? BackupType(string? value) => value is "vm" or "ct" or "host" ? null : Messages.Pbs_Validation_BackupType;

    public static string? BackupId(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.PbsBackupId().IsMatch(value) ? Messages.Pbs_Validation_BackupId : null;

    /// <summary>Full group (type, identifier, namespace): first error message, or null.</summary>
    public static string? Group(string? store, string? ns, string? type, string? id) => Datastore(store) ?? Namespace(ns) ?? BackupType(type) ?? BackupId(id);

    /// <summary>Maximum length of the note of a backup.</summary>
    public const int MaxNotesLength = 1024;

    /// <summary>Note of a backup: 1,024 characters at most, without control characters other than the line break.</summary>
    public static string? Notes(string? value) =>
        value is not null && (value.Length > MaxNotesLength || value.Any(c => char.IsControl(c) && c is not '\n' and not '\r')) ? Messages.Pbs_Validation_Notes : null;

    /// <summary>Default backup of a datacenter: storage format, known values of the mode and of the compression.</summary>
    public static string? BackupDefaults(BackupDefaultsDto? value)
    {
        if (value is null)
            return null;
        if (value.Storage is not null && ProxmoxValidator.StorageId(value.Storage) is { } error)
            return error;
        if (value.Mode is { } mode && !Enum.IsDefined(mode))
            return Messages.Pbs_Validation_BackupMode;
        return value.Compression is { } compression && !Enum.IsDefined(compression) ? Messages.Pbs_Validation_BackupCompression : null;
    }
}
