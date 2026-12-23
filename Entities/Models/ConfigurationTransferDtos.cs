using Entities.Services;

namespace Entities.Models;

/// <summary>What an export would contain: the number of lines of each part (Export window).</summary>
public sealed record ConfigurationSummaryDto
{
    public IReadOnlyList<ConfigurationPartInfo> Parts { get; init; } = [];

    /// <summary>Size of the full database, in bytes.</summary>
    public long DatabaseBytes { get; init; }

    /// <summary>Datacenters and PBS servers to arm for the full database: the form carries the arming of each one.</summary>
    public IReadOnlyList<ConfigurationArmTarget> Targets { get; init; } = [];
}

/// <summary>A datacenter (or PBS server) that the full database affects.</summary>
public sealed record ConfigurationArmTarget(DatacenterRef Datacenter, EndpointKind Kind);

/// <summary>Requested export: ticked parts, secrets excluded or encrypted with the export password (never saved).</summary>
public sealed record ConfigurationExportRequest
{
    public IReadOnlyList<string> Parts { get; init; } = [];
    public ConfigurationSecrets Secrets { get; init; }
    public string? Password { get; init; }

    /// <summary>With the full database (<c>pg_dump</c>): encrypted secrets mandatory, arming required.</summary>
    public bool Database { get; init; }

    /// <summary>The export password is never shown, not even in a log: only whether it is there.</summary>
    public override string ToString() =>
        $"{nameof(ConfigurationExportRequest)} {{ Parts = {Parts.Count}, Secrets = {Secrets}, Password = {(string.IsNullOrEmpty(Password) ? "(vide)" : "***")}, Database = {Database} }}";
}

/// <summary>The exported file (base 64), its name and its parts.</summary>
public sealed record ConfigurationExportDto
{
    public required string FileName { get; init; }
    public required string ContentBase64 { get; init; }
    public ConfigurationSecrets Secrets { get; init; }
    public IReadOnlyList<ConfigurationPartInfo> Parts { get; init; } = [];
}

/// <summary>File to verify or import, export password (encrypted secrets), mode chosen per part (missing part: not imported).</summary>
public sealed record ConfigurationImportRequest
{
    public required string ContentBase64 { get; init; }
    public string? Password { get; init; }
    public IReadOnlyDictionary<string, ConfigurationImportMode> Modes { get; init; } = new Dictionary<string, ConfigurationImportMode>();

    /// <summary>Total replacement by the database of the file (arming and confirmation code required); the parts are then ignored.</summary>
    public bool Database { get; init; }

    /// <summary>The confirmation code typed again (<see cref="ConfigurationImportReportDto.ConfirmationCode" />).</summary>
    public string? ConfirmationCode { get; init; }

    /// <summary>
    ///     Token returned by the verification (<see cref="ConfigurationImportReportDto.VerificationToken" />): the import is refused if the file
    ///     or the configuration has changed since.
    /// </summary>
    public string? VerificationToken { get; init; }

    /// <summary>Neither the export password nor the file content is shown, not even in a log.</summary>
    public override string ToString() =>
        $"{nameof(ConfigurationImportRequest)} {{ Content = {ContentBase64.Length} car., Password = {(string.IsNullOrEmpty(Password) ? "(vide)" : "***")}, Modes = {Modes.Count}, Database = {Database} }}";
}

/// <summary>
///     Summary of a part: lines of the file, added / replaced / unchanged / removed / ignored, warnings; <paramref name="PublicAddressWithheld" />:
///     the file carried the application address, never imported (it is set, armed, in Settings › Security).
/// </summary>
public sealed record ConfigurationPartReportDto(string Key, int Count, ConfigurationDiff Diff, IReadOnlyList<string> Warnings, bool PublicAddressWithheld = false);

/// <summary>Verification (nothing is written) or completed import: the file, its version compared, the summary per part.</summary>
public sealed record ConfigurationImportReportDto
{
    public required string AppVersion { get; init; }
    public DateTimeOffset ExportedAt { get; init; }
    public string ExportedBy { get; init; } = "";
    public ConfigurationSecrets Secrets { get; init; }
    public ConfigurationVersionStatus Version { get; init; }
    public bool Applied { get; init; }
    public IReadOnlyList<ConfigurationPartReportDto> Parts { get; init; } = [];

    /// <summary>Size of the full database in the file; 0: no database.</summary>
    public long DatabaseBytes { get; init; }

    /// <summary>Code to type again to replace the whole database (file with a database only).</summary>
    public string? ConfirmationCode { get; init; }

    /// <summary>After a total replacement: the backup made before.</summary>
    public string? Backup { get; init; }

    /// <summary>Fingerprint of the verified file and configuration, to send back with the import.</summary>
    public string? VerificationToken { get; init; }
}

/// <summary>The demo package (demo image only) can be loaded: demo mode and empty database.</summary>
public sealed record ConfigurationDemoDto
{
    public bool Available { get; init; }
}
