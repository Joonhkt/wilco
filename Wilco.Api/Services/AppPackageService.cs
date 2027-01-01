using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Wilco.Api.Services;

/// <summary>
///     Application packages: an admin gives the download address and the expected SHA-256 checksum; the Semaphore
///     playbook "vérifier un paquet" (<see cref="ClientsSettings.PackageCheckTemplate" />) downloads the archive, returns its checksum and its
///     <c>manifest.yaml</c> sheet (<see cref="AppPackageRules.ReadCheck" />); wilco compares, reads the sheet (questions, install command, port)
///     and runs nothing else. The core downloads nothing itself (no extra network client: architecture, frozen list).
///     The checksum is checked again on request and before each installation: a different checksum withdraws the package (no longer offered, Health
///     point) until a new matching check. Each action is traced, refusals included. No business name in the code: the displayed
///     name comes from the sheet.
/// </summary>
public interface IAppPackageService
{
    Task<IReadOnlyList<AppPackageDto>> GetAllAsync(CancellationToken ct);

    /// <summary>Downloads, checks the checksum, reads the sheet, saves; 400 (address, checksum, sheet), 409 (already saved): traced.</summary>
    Task<AppPackageDto> AddAsync(AppPackageRequest request, AppUser user, CancellationToken ct);

    /// <summary>Downloads again and compares: matching, the package returns to the catalogue; different, it is withdrawn (traced).</summary>
    Task<AppPackageDto> VerifyAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>Before an installation: the checksum checked again; different, the package is withdrawn and the installation refused (409).</summary>
    Task<AppPackageDto> EnsureIntactAsync(long id, AppUser user, CancellationToken ct);
}

internal sealed class AppPackageService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISemaphoreClient semaphore,
    ISettingsService settings,
    IAuditService audit,
    TimeProvider time,
    ILogger<AppPackageService> logger) : IAppPackageService
{
    public async Task<IReadOnlyList<AppPackageDto>> GetAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.AppPackages.AsNoTracking().OrderBy(p => p.Name).ThenByDescending(p => p.Version).ToListAsync(ct);
        return [.. rows.Select(ToDto)];
    }

    public async Task<AppPackageDto> AddAsync(AppPackageRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var url = request.Url.Trim();

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.AppPackageAdd, AuditEntityTypes.Setting, url.Length == 0 ? "?" : Shorten(url), new AuditContext
            {
                Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_AppPackage_Refused), Shorten(url), refusal.Message)
            });
            return refusal;
        }

        if (AppPackageRules.AddError(url, request.Sha256) is { } refused)
            throw await RefuseAsync(ApiException.Validation(refused));
        var expected = AppPackageRules.NormalizeSha(request.Sha256)!;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.AppPackages.AnyAsync(p => p.Url == url, ct))
                throw await RefuseAsync(ApiException.Conflict(Messages.AppPackage_Known));
        }

        AppPackageManifest manifest;
        try
        {
            var check = await DownloadAsync(url, ct);
            if (check.Sha256 != expected)
                throw ApiException.Validation(F(Messages.AppPackage_Sha_Mismatch, expected, check.Sha256));
            manifest = ReadManifest(check);
        }
        catch (ApiException ex)
        {
            throw await RefuseAsync(ex);
        }

        var now = time.GetUtcNow();
        var row = new AppPackageRow
        {
            Url = url, Sha256 = expected, Name = manifest.Name.Trim(), Version = manifest.Version.Trim(), Manifest = JsonSerializer.Serialize(manifest), CheckedAt = now,
            AddedBy = user.Email, AddedAt = now
        };
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            db.AppPackages.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                throw await RefuseAsync(ApiException.Conflict(Messages.AppPackage_Known));
            }
        }

        await audit.LogAsync(user, AuditActions.AppPackageAdd, AuditEntityTypes.Setting, Id(row), new AuditContext
        {
            EntityName = $"{row.Name} {row.Version}", Detail = AuditDetail.Of(nameof(Messages.AuditText_AppPackage_Added), row.Name, row.Version, Shorten(url), expected)
        });
        return ToDto(row);
    }

    public Task<AppPackageDto> VerifyAsync(long id, AppUser user, CancellationToken ct) => CheckAsync(id, user, ct);

    public async Task<AppPackageDto> EnsureIntactAsync(long id, AppUser user, CancellationToken ct)
    {
        var package = await CheckAsync(id, user, ct);
        return package.Withdrawn ? throw ApiException.Conflict(F(Messages.AppPackage_Withdrawn, package.Manifest.Name, package.Manifest.Version)) : package;
    }

    /// <summary>Checksum read again: matching, the package returns (if it was withdrawn); different, it is withdrawn. An impossible download changes nothing.</summary>
    private async Task<AppPackageDto> CheckAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.AppPackages.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound(Messages.AppPackage_NotFound);
        var received = (await DownloadAsync(row.Url, ct)).Sha256;
        var intact = received == row.Sha256;
        row.Withdrawn = !intact;
        row.CheckedAt = time.GetUtcNow();
        await db.SaveChangesAsync(CancellationToken.None);
        if (!intact)
            logger.LogWarning("Paquet {Name} {Version} retiré : somme {Received} au lieu de {Expected}", row.Name, row.Version, received, row.Sha256);
        await audit.LogAsync(user, AuditActions.AppPackageVerify, AuditEntityTypes.Setting, Id(row), new AuditContext
        {
            EntityName = $"{row.Name} {row.Version}", Success = intact,
            Detail = intact
                ? AuditDetail.Of(nameof(Messages.AuditText_AppPackage_Verified), row.Name, row.Version)
                : AuditDetail.Of(nameof(Messages.AuditText_AppPackage_Withdrawn), row.Name, row.Version, received)
        });
        return ToDto(row);
    }

    /// <summary>
    ///     Has the archive downloaded by the Semaphore check playbook (address and maximum size as variables), waits for the task to
    ///     end and reads its checksum and its sheet in its log. Semaphore not configured, template not found, failed task or log without
    ///     checksum: 400, nothing is changed.
    /// </summary>
    private async Task<AppPackageCheck> DownloadAsync(string url, CancellationToken ct)
    {
        // Package saved before this check: its address goes to the playbook too.
        if (AppPackageRules.UrlError(url) is { } refused)
            throw ApiException.Validation(refused);
        if (!await semaphore.IsConfiguredAsync(ct))
            throw ApiException.Validation(F(Messages.ClientNetwork_Launcher_NotConfigured, "Semaphore"));
        var name = settings.GetText(ClientsSettings.PackageCheckTemplate).Trim();
        if (name.Length == 0)
            throw ApiException.Validation(F(Messages.ClientSettings_NotSet, ClientsSettings.PackageCheckTemplate.Label));
        var (project, template) = await TemplateAsync(name, ct)
                                  ?? throw ApiException.Validation(F(Messages.ClientNetwork_Launcher_NoTemplate, name, ClientsSettings.PackageCheckTemplate.Key));
        var variables = new System.Text.Json.Nodes.JsonObject
        {
            ["package_url"] = url, ["package_max_mb"] = Math.Max(1, settings.GetInteger(ClientsSettings.PackageMaxMegabytes))
        };
        var task = await semaphore.StartTaskAsync(project, template.Id, null, variables.ToJsonString(), ct);
        while (task.Status is not (SemaphoreTaskStatus.Success or SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped or SemaphoreTaskStatus.Unknown))
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ClientsSettings.RunWatchSeconds))), time, ct);
            task = await semaphore.GetTaskAsync(project, task.Id, ct);
        }

        if (task.Status != SemaphoreTaskStatus.Success)
            throw ApiException.Validation(F(Messages.AppPackage_Download_Failed, $"Semaphore {task.Id} : {task.Message ?? task.Status.ToString()}"));
        var (output, _) = await semaphore.GetWholeOutputAsync(project, task, time, ct);
        return AppPackageRules.ReadCheck(output.Select(l => l.Output))
               ?? throw ApiException.Validation(F(Messages.AppPackage_Download_Failed, $"Semaphore {task.Id} : {AppPackageRules.ShaMarker} ?"));
    }

    private async Task<(int Project, SemaphoreTemplateDto Template)?> TemplateAsync(string name, CancellationToken ct)
    {
        foreach (var project in await semaphore.GetProjectsAsync(ct))
        {
            if ((await semaphore.GetTemplatesAsync(project.Id, ct)).FirstOrDefault(t => string.Equals(t.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) is { } template)
                return (project.Id, template);
        }

        return null;
    }

    /// <summary>Sheet rendered by the playbook (text of <c>manifest.yaml</c>), read then validated (<see cref="AppPackageRules.Validate" />).</summary>
    private static AppPackageManifest ReadManifest(AppPackageCheck check)
    {
        if (check.ManifestError is { } error)
            throw ApiException.Validation(F(Messages.AppPackage_Manifest_Unreadable, error));
        var manifest = ParseManifest(check.Manifest ?? throw ApiException.Validation(Messages.AppPackage_Manifest_Missing));
        return AppPackageRules.Validate(manifest) is { } invalid ? throw ApiException.Validation(invalid) : manifest;
    }

    /// <summary>YAML of the sheet: <c>name</c>, <c>version</c>, <c>systems</c>, <c>install</c>, <c>update</c>, <c>port</c>, <c>parameters</c>.</summary>
    internal static AppPackageManifest ParseManifest(string text)
    {
        YamlMappingNode root;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            root = stream.Documents.FirstOrDefault()?.RootNode as YamlMappingNode ?? throw ApiException.Validation(F(Messages.AppPackage_Manifest_Unreadable, "?"));
        }
        catch (Exception ex) when (ex is YamlException or InvalidOperationException)
        {
            throw ApiException.Validation(F(Messages.AppPackage_Manifest_Unreadable, ex.Message));
        }

        var systems = new List<ClientMachineSystem>();
        foreach (var key in Sequence(root, "systems").Select(Scalar))
            systems.Add(ClientMachineRules.SystemOf(key) ?? throw ApiException.Validation(F(Messages.AppPackage_Manifest_System, key)));
        var parameters = new List<AppPackageParameter>();
        foreach (var node in Sequence(root, "parameters").OfType<YamlMappingNode>())
        {
            var type = Text(node, "type")?.ToLowerInvariant() switch
            {
                null or "" or "text" => AppPackageParameterType.Text,
                "number" => AppPackageParameterType.Number,
                "secret" => AppPackageParameterType.Secret,
                var other => throw ApiException.Validation(F(Messages.AppPackage_Manifest_Field, $"type: {other}"))
            };
            parameters.Add(new AppPackageParameter { Name = Text(node, "name") ?? "", Label = Text(node, "label") ?? "", Type = type, Default = Text(node, "default") });
        }

        int? port = Text(root, "port") is { } p ? int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0 : null;
        return new AppPackageManifest
        {
            Name = Text(root, "name") ?? "", Version = Text(root, "version") ?? "", Systems = systems, Install = Text(root, "install") ?? "", Update = Text(root, "update"),
            Parameters = parameters, Port = port
        };
    }

    private static IEnumerable<YamlNode> Sequence(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) && value is YamlSequenceNode sequence ? sequence.Children : [];

    private static string? Text(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) && value is YamlScalarNode scalar ? scalar.Value : null;

    private static string Scalar(YamlNode node) => (node as YamlScalarNode)?.Value ?? "";

    internal static AppPackageDto ToDto(AppPackageRow row) => new()
    {
        Id = row.Id, Url = row.Url, Sha256 = row.Sha256, Manifest = JsonSerializer.Deserialize<AppPackageManifest>(row.Manifest) ?? new AppPackageManifest(),
        Withdrawn = row.Withdrawn, CheckedAt = row.CheckedAt, AddedBy = row.AddedBy
    };

    private static string Id(AppPackageRow row) => row.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Address without account, query or fragment (a secret slipped into the address never goes to the log).</summary>
    private static string Shorten(string url) => TextRules.Cut(TextRules.ShownAddress(url), 200);

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
