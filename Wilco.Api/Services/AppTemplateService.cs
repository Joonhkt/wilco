using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services.PublicAddress;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>File of a template served through a single-use link.</summary>
internal sealed record AppFileDownload(string Path, string FileName, long Length);

/// <summary>
///     Application templates: written by whoever has "Manage app templates" (never an API key), launched on a VM by whoever the
///     template opens to ("Who") where it allows it ("Where"): on their Lab environment without any other right, elsewhere with "Install an
///     app" on the VM. The launch is a job Checks → Source → Installation → Cleanup played by the QEMU agent (SSH key
///     "guest-run", arming checked again at each step), stopped at the first failed step, Cleanup always played.
/// </summary>
public interface IAppTemplateService
{
    Task<IReadOnlyList<AppTemplateDto>> ListAsync(CancellationToken ct);

    Task<AppTemplateDto> SaveAsync(long? id, AppTemplateSaveRequest request, AppUser user, CancellationToken ct);

    Task DeleteAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     File of a template sent by the browser. <paramref name="inputs" />: what the rights of the request were computed from, to judge them again
    ///     once the file has arrived (a transfer may last); null: nobody to judge.
    /// </summary>
    Task<AppTemplateDto> UploadAsync(long id, string? fileName, Stream content, AppUser user, AccessInputs? inputs, CancellationToken ct);

    /// <summary>Templates the caller can launch somewhere (MCP tool list_app_templates, Tools › App templates).</summary>
    Task<IReadOnlyList<AppTemplateLaunchDto>> LaunchableAsync(AppUser user, CancellationToken ct);

    /// <summary>Templates that can be launched on this VM and its last installations.</summary>
    Task<AppInstallChoicesDto> ChoicesAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Under "Production arming by passkey": prepares the installation (working folder and link drawn, each command rendered) so that
    ///     the passkey signs its exact commands; <see cref="InstallAsync" /> then plays this plan as is.
    /// </summary>
    Task<AppInstallPlanDto> PlanAsync(string datacenterId, int vmId, AppInstallRequest request, AppUser user, CancellationToken ct);

    Task<JobDto> InstallAsync(string datacenterId, int vmId, AppInstallRequest request, AppUser user, CancellationToken ct);
}

internal sealed class AppTemplateService(
    IDbContextFactory<WilcoDbContext> contexts,
    IInventoryService inventory,
    IAccessContext access,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    IJobRunner jobs,
    ISettingsService settings,
    IEncryptionService encryption,
    IPublicAddress publicAddress,
    IAuditService audit,
    IOptions<WilcoOptions> options,
    TimeProvider time,
    AppInstallPlans plans,
    IAccessResolver resolver) : IAppTemplateService
{
    /// <summary>Public path of the single-use link (served by the interface, relayed to the API).</summary>
    public const string LinkPath = "/app-files/";

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    private string Folder => Path.Combine(Path.GetFullPath(options.Value.DataDirectory), "applications");

    private string FilePath(long id) => Path.Combine(Folder, string.Create(CultureInfo.InvariantCulture, $"{id}.bin"));

    public async Task<IReadOnlyList<AppTemplateDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return [.. (await db.AppTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Select(ToDto)];
    }

    public async Task<AppTemplateDto> SaveAsync(long? id, AppTemplateSaveRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = id is { } existing
            ? await db.AppTemplates.FirstOrDefaultAsync(t => t.Id == existing, ct) ?? throw ApiException.NotFound(Messages.AppTemplate_NotFound)
            : null;
        // Save made on a stale read: refused, never a silent overwrite of another person's work.
        if (row is not null && request.ExpectedRevision is { } expected && expected != row.Revision)
            throw ApiException.InvalidState(Messages.AppTemplate_Stale);
        // File on the server: it is sent after saving; its absence is refused at launch.
        var problems = AppTemplateRules.Problems(request, true, settings.GetBoolean(AppTemplateSettings.HttpAllowed));
        if (problems.Count > 0)
            throw ApiException.Validation(string.Join(Words.Semicolon, problems));
        if (await db.AppTemplates.AnyAsync(t => t.Key == request.Key && t.Id != (id ?? 0), ct))
            throw ApiException.Conflict(F(Messages.AppTemplate_KeyTaken, request.Key));

        AuditDetail? before = row is null ? null : Describe(row);
        row ??= db.AppTemplates.Add(new AppTemplateDbRow { Key = request.Key, Name = request.Name }).Entity;
        var secrets = Secrets(row);
        // Secrets kept for what they were typed for: another source or command line, they are typed again.
        if (row.Id > 0 && !AppTemplateRules.KeepsSecrets((AppSourceKind)row.Source, row.Url, row.SourceCommand, row.InstallCommand, request))
            secrets.Clear();
        foreach (var name in secrets.Keys.Where(k => request.Parameters.All(p => p.Name != k || p.Type != AppParameterType.Secret)).ToList())
            secrets.Remove(name);
        foreach (var (name, value) in request.Secrets ?? new Dictionary<string, string>())
        {
            if (request.Parameters.Any(p => p.Name == name && p.Type == AppParameterType.Secret) && !string.IsNullOrEmpty(value))
                secrets[name] = encryption.Encrypt(value)!;
        }

        var read = row.Revision;
        var wasFile = row.Id > 0 && row.Source == (int)AppSourceKind.ServerFile;
        row.Key = request.Key;
        row.Name = request.Name.Trim();
        row.Description = (request.Description ?? "").Trim();
        row.Source = (int)request.Source;
        row.SourceCommand = request.Source == AppSourceKind.Command ? request.SourceCommand ?? "" : "";
        row.Url = request.Source == AppSourceKind.Url ? request.Url ?? "" : "";
        // A single hash per template: that of the chosen source (address: given one; file: that of the sent file; command: none).
        if (request.Source == AppSourceKind.Url)
            row.Sha256 = string.IsNullOrEmpty(request.Sha256) ? null : request.Sha256;
        else if (request.Source == AppSourceKind.Command)
            row.Sha256 = null;
        else if (!wasFile)
            row.Sha256 = row.Id > 0 && File.Exists(FilePath(row.Id)) ? await FileSha256Async(FilePath(row.Id), ct) : null;
        row.InstallCommand = request.InstallCommand;
        row.ParametersJson = JsonSerializer.Serialize(request.Parameters, _Json);
        row.SecretsJson = JsonSerializer.Serialize(secrets, _Json);
        row.Everyone = request.Everyone;
        row.GroupsJson = JsonSerializer.Serialize(request.Groups.Distinct(StringComparer.Ordinal), _Json);
        row.UsersJson = JsonSerializer.Serialize(request.Users.Distinct(StringComparer.OrdinalIgnoreCase), _Json);
        row.Where = (int)request.Where;
        row.Revision++;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Saved by somebody else since the read above: only the revision read is replaced.
            if (id is not null && await db.AppTemplates.Where(t => t.Id == row.Id && t.Revision == read)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.Revision, read + 1), ct) == 0)
                throw ApiException.InvalidState(Messages.AppTemplate_Stale);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // The same key saved at the same moment by another request.
            throw ApiException.Conflict(F(Messages.AppTemplate_KeyTaken, request.Key));
        }

        await AuditAsync(user, before is null ? AuditActions.AppTemplateCreate : AuditActions.AppTemplateUpdate, row,
            before is null ? Describe(row) : before + " → " + Describe(row));
        return ToDto(row);
    }

    public async Task DeleteAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.AppTemplates.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw ApiException.NotFound(Messages.AppTemplate_NotFound);
        db.AppTemplates.Remove(row);
        await db.AppFileLinks.Where(l => l.TemplateId == id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        if (File.Exists(FilePath(id)))
            File.Delete(FilePath(id));
        await AuditAsync(user, AuditActions.AppTemplateDelete, row, Describe(row));
    }

    public async Task<AppTemplateDto> UploadAsync(long id, string? fileName, Stream content, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrWhiteSpace(fileName))
            throw ApiException.Validation(Messages.AppTemplate_FileNameRequired);
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.AppTemplates.AnyAsync(t => t.Id == id, ct))
            throw ApiException.NotFound(Messages.AppTemplate_NotFound);
        var max = settings.GetInteger(AppTemplateSettings.FileMaxMib) * 1024L * 1024L;
        Directory.CreateDirectory(Folder);
        // A temporary file per upload, then, under the row lock, the file replaced and the row written together: two uploads at the
        // same moment leave the same one on disk and in the database (the last to arrive).
        var temp = FilePath(id) + "." + AppTemplateRules.NewWorkId() + ".part";
        long size = 0;
        string sha;
        AppTemplateDbRow row;
        AuditDetail before;
        try
        {
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    size += read;
                    if (size > max)
                        throw ApiException.Validation(F(Messages.AppTemplate_FileTooBig, settings.GetInteger(AppTemplateSettings.FileMaxMib)));
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                }

                sha = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            if (size == 0)
                throw ApiException.Validation(Messages.AppTemplate_FileEmpty);
            await EnsureStillManagerAsync(inputs, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            row = (await db.AppTemplates.FromSql($"SELECT * FROM app_templates WHERE id = {id} FOR UPDATE").ToListAsync(ct)).FirstOrDefault()
                  ?? throw ApiException.NotFound(Messages.AppTemplate_NotFound);
            before = Describe(row);
            // Secrets kept for what they were typed for: another content (or one whose hash is not known), they are typed again.
            if (row.Source == (int)AppSourceKind.ServerFile && (row.Sha256 ?? row.FileName) is not null && row.Sha256 != sha)
                row.SecretsJson = "{}";
            row.FileName = AppTemplateRules.SafeFileName(fileName);
            row.FileSize = size;
            // Template with another source (file sent before saving the source change): its hash remains its own.
            if (row.Source == (int)AppSourceKind.ServerFile)
                row.Sha256 = sha;
            row.Revision++;
            row.UpdatedAt = time.GetUtcNow();
            row.UpdatedBy = user.Email;
            await db.SaveChangesAsync(ct);
            File.Move(temp, FilePath(id), true);
            // File already replaced: a cancelled request must no longer undo the row that describes it.
            await transaction.CommitAsync(CancellationToken.None);
        }
        finally
        {
            File.Delete(temp);
        }

        await AuditAsync(user, AuditActions.AppTemplateUpdate, row, before + " → " + Describe(row));
        return ToDto(row);
    }

    /// <summary>The rights were read before a transfer that may last: judged again before anything changes.</summary>
    private async Task EnsureStillManagerAsync(AccessInputs? inputs, CancellationToken ct)
    {
        if (inputs is null || AccessRules.Allows((await resolver.ResolveAsync(inputs, ct)).Grants, Capabilities.AppTemplatesManage, ScopeType.All, null))
            return;
        throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied,
            FunctionCatalog.Find(Capabilities.AppTemplatesManage)?.Label ?? Capabilities.AppTemplatesManage, Messages.Roles_Scope_Everything));
    }

    public async Task<IReadOnlyList<AppTemplateLaunchDto>> LaunchableAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var names = await NamesOfAsync(db, user, ct);
        var manager = access.Allows(Capabilities.AppTemplatesManage);
        return [.. (await db.AppTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Where(t => manager || OpenTo(t, names)).Select(ToLaunch)];
    }

    public async Task<AppInstallChoicesDto> ChoicesAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var names = await NamesOfAsync(db, user, ct);
        var (laboVm, own) = await LaboOfAsync(db, context, user, ct);
        if (Hidden(context, own))
            throw UnknownGuest(context);
        var manager = access.Allows(Capabilities.AppTemplatesManage);
        var scoped = own || access.Scope(Capabilities.AppInstall).CoversGuest(context.Datacenter.Id, vmId, context.Guest.Pool);
        var open = scoped
            ? (await db.AppTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Where(t => manager || OpenTo(t, names)).ToList()
            : [];
        var templates = open.Where(t => AppTemplateRules.AllowsPlace((AppTemplateWhere)t.Where, laboVm, context.Datacenter.Protection)).Select(ToLaunch).ToList();
        var last = await db.AppInstalls.AsNoTracking().Where(i => scoped && i.DatacenterId == context.Datacenter.Id && i.VmId == vmId)
            .OrderByDescending(i => i.At).Take(20).ToListAsync(ct);
        return new AppInstallChoicesDto
        {
            Templates = templates,
            ElsewhereOnly = open.Count - templates.Count,
            ElsewhereLaboOnly = open.Count(t => (AppTemplateWhere)t.Where == AppTemplateWhere.Labo && !templates.Any(l => l.Key == t.Key)),
            SignedPlan = SignedPlanMode(context.Datacenter),
            PasskeyBlocked = PasskeyBlocked(context.Datacenter),
            Last = [.. last.GroupBy(i => i.TemplateKey).Select(g => g.First())
                .Select(i => new AppInstallLastDto { Template = i.TemplateKey, Version = i.Version, At = i.At, JobId = i.JobId, Success = i.Success })]
        };
    }

    public async Task<AppInstallPlanDto> PlanAsync(string datacenterId, int vmId, AppInstallRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (context, row, refuse) = await CheckAsync(datacenterId, vmId, request.Template, user, ct);
        if (!SignedPlanMode(context.Datacenter))
            throw await refuse(ApiException.Validation(Messages.AppInstall_PlanNotNeeded));
        var prepared = await PrepareAsync(context, row, request, refuse, salted: true);
        var plan = new AppInstallPlan(AppInstallPlans.NewId(), user.Id, context.Datacenter.Id, vmId, row.Id, row.Revision,
            time.GetUtcNow().AddMinutes(settings.GetInteger(AppTemplateSettings.LinkMinutes)), prepared);
        plans.Add(plan);
        var signed = PasskeyPlan.ForAppInstall(vmId, prepared.Scripts.Select(s => s.Script));
        return new AppInstallPlanDto
        {
            PlanId = plan.Id, Steps = [.. prepared.Scripts.Select(s => new AppInstallPlanStepDto { Name = s.Name, Command = s.Shown })],
            Gestures = signed.Gestures, Targets = signed.Targets, Count = signed.Count, ExpiresAt = plan.ExpiresAt
        };
    }

    public async Task<JobDto> InstallAsync(string datacenterId, int vmId, AppInstallRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (context, row, refuse) = await CheckAsync(datacenterId, vmId, request.Template, user, ct);
        var datacenter = context.Datacenter;
        AppInstallPrepared prepared;
        var signed = settings.GetBoolean(ZoneSettings.ProductionPasskey);
        if (signed)
        {
            // Under "Production arming by passkey", each step carries its exact signed command: only a plan prepared then signed on
            // screen (datacenter armed by passkey) is played, as is; elsewhere, refused before anything rather than at the first step.
            if (PasskeyBlocked(datacenter))
                throw await refuse(ApiException.Forbidden(Messages.AppInstall_PasskeyUnsupported));
            var plan = plans.Take(request.PlanId);
            if (AppInstallPlans.Refusal(plan, user.Id, datacenter.Id, vmId, row.Id, row.Revision, time.GetUtcNow()) is { } stale)
                throw await refuse(ApiException.Forbidden(stale));
            prepared = plan!.Prepared;
        }
        else
        {
            prepared = await PrepareAsync(context, row, request, refuse);
            // Arming first: refused, nothing is launched (the veto traces its refusal). Under passkey, the veto judges each exact command.
            await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.GuestRun, ct);
        }

        if (await ssh.GuestProblemAsync(context, GuestCommandRules.Since, ct) is { } blocked)
            throw await refuse(ApiException.Validation(blocked));

        var state = new InstallState();
        JobStep Step(AppInstallScript script) =>
            new(script.Name, async (step, token) =>
            {
                if (!script.Cleanup && state.Failed)
                    throw ApiException.InvalidState(Messages.AppInstall_Skipped);
                try
                {
                    // The summary is a progress message, never returned as a Proxmox task identifier.
                    await step.ReportAsync(await RunStepAsync(step, datacenter.Id, vmId, user, script.Script,
                        $"{prepared.Head} ; {script.Name} : {script.Shown}", prepared.Hidden, signed, script.Download, token));
                    if (!script.Cleanup)
                        state.Done.Add(script.Name);
                    return null;
                }
                catch when (!script.Cleanup)
                {
                    state.Failed = true;
                    throw;
                }
                finally
                {
                    if (script.Cleanup)
                        await FinishAsync(row.Key, datacenter.Id, vmId, prepared.Version, step.JobId,
                            !state.Failed && prepared.Scripts.All(s => s.Cleanup || state.Done.Contains(s.Name)), prepared.LinkHash);
                }
            }) { Guard = !script.Cleanup, Closing = script.Cleanup, Always = script.Cleanup, Guest = new GuestTarget { DatacenterId = datacenter.Id, VmId = vmId } };

        Task<JobDto> StartAsync() =>
            jobs.StartAsync(ToolIds.AppInstall, prepared.Title, datacenter, user, [.. prepared.Scripts.Select(Step)], 1, "/tools/app-templates");
        if (prepared.LinkHash is not { } linkHash)
            return await StartAsync();

        // The link first: the VM may ask for the file as soon as the job starts.
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.AppFileLinks.Add(new AppFileLinkDbRow
        {
            TokenHash = linkHash, TemplateId = row.Id, DatacenterId = datacenter.Id, VmId = vmId,
            ExpiresAt = time.GetUtcNow().AddMinutes(settings.GetInteger(AppTemplateSettings.LinkMinutes))
        });
        await db.SaveChangesAsync(ct);
        var link = db.AppFileLinks.Where(l => l.TokenHash == linkHash);
        JobDto job;
        try
        {
            job = await StartAsync();
        }
        catch
        {
            await link.ExecuteDeleteAsync(CancellationToken.None);
            throw;
        }

        await link.ExecuteUpdateAsync(s => s.SetProperty(l => l.JobId, job.Id), CancellationToken.None);
        return job;
    }

    /// <summary>Test datacenter under "Production arming by passkey": the veto requires the signature of any free command, which this datacenter does not offer.</summary>
    private bool PasskeyBlocked(DatacenterRecord datacenter) =>
        datacenter.Protection == DatacenterProtection.Test && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    /// <summary>Plan signed by passkey: "Production arming by passkey" setting and datacenter armed by passkey (excluding test).</summary>
    private bool SignedPlanMode(DatacenterRecord datacenter) =>
        datacenter.Protection != DatacenterProtection.Test && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    /// <summary>Who, where, right on the VM, running Linux VM: each refusal is audited (rendered by <c>refuse</c>), nothing is launched.</summary>
    private async Task<(GuestContext Context, AppTemplateDbRow Row, Func<ApiException, Task<ApiException>> Refuse)> CheckAsync(string datacenterId, int vmId,
        string template, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        var datacenter = context.Datacenter;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.AppTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Key == template, ct);
        var label = row?.Name ?? template;

        var (laboVm, own) = await LaboOfAsync(db, context, user, ct);
        if (Hidden(context, own))
            throw await RefuseAsync(UnknownGuest(context));
        if (row is null)
            throw await RefuseAsync(ApiException.NotFound(Messages.AppTemplate_NotFound));
        var names = await NamesOfAsync(db, user, ct);
        if (!access.Allows(Capabilities.AppTemplatesManage) && !OpenTo(row, names))
            throw await RefuseAsync(ApiException.Forbidden(F(Messages.AppInstall_NotOpen, row.Name)));
        if (!AppTemplateRules.AllowsPlace((AppTemplateWhere)row.Where, laboVm, datacenter.Protection))
            throw await RefuseAsync(ApiException.Forbidden(F(Messages.AppInstall_NotHere, row.Name, WhereLabel((AppTemplateWhere)row.Where))));
        if (!own && !access.Scope(Capabilities.AppInstall).CoversGuest(datacenter.Id, vmId, guest.Pool))
            throw await RefuseAsync(ApiException.Forbidden(F(Messages.AppInstall_NoRight, FunctionCatalog.Find(Capabilities.AppInstall)?.Label ?? Capabilities.AppInstall)));
        if (guest.Type != GuestType.Qemu || guest.IsTemplate)
            throw await RefuseAsync(ApiException.Validation(Messages.AppInstall_NotVm));
        if (!guest.IsRunning)
            throw await RefuseAsync(ApiException.Validation(F(Messages.GuestCommand_NotRunning, $"VM {guest.VmId} {guest.Name}")));
        if (OsFamilies.Of(guest.OsType) == OsFamily.Windows)
            throw await RefuseAsync(ApiException.Validation(Messages.AppInstall_Windows));
        return (context, row, RefuseAsync);

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.AppInstall, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = guest.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Failure(AuditDetail.Of(nameof(Messages.AppInstall_Audit_Refused), label), refusal.Message)
            });
            return refusal;
        }
    }

    /// <summary>
    ///     Renders the installation: values checked, work folder and link token drawn here, each exact line (Controls, Source,
    ///     Installation, Cleanup) and its displayed form (secrets and link masked); a line that is too long is refused before anything.
    /// </summary>
    private async Task<AppInstallPrepared> PrepareAsync(GuestContext context, AppTemplateDbRow row, AppInstallRequest request,
        Func<ApiException, Task<ApiException>> refuse, bool salted = false)
    {
        var parameters = Parameters(row);
        var secrets = Secrets(row).ToDictionary(p => p.Key, p => encryption.Decrypt(p.Value), StringComparer.Ordinal);
        var (values, problems) = AppTemplateRules.Resolve(parameters, request.Parameters, secrets);
        if (problems.Count > 0)
            throw await refuse(ApiException.Validation(string.Join(Words.Semicolon, problems)));
        var source = (AppSourceKind)row.Source;
        // Template saved before a stricter shape check: the line is checked again at launch.
        if (new[] { row.InstallCommand, source == AppSourceKind.Command ? row.SourceCommand : null }
                .Select(l => AppTemplateRules.Placeholders(l).Problem).FirstOrDefault(p => p is not null) is { } shape)
            throw await refuse(ApiException.Validation(shape));
        // Without its fingerprint, the VM would install the file without any check: to send again.
        if (source == AppSourceKind.ServerFile && (row.FileName is null || !AppTemplateRules.IsSha256(row.Sha256) || !File.Exists(FilePath(row.Id))))
            throw await refuse(ApiException.Validation(Messages.AppTemplate_FileMissing));
        var root = publicAddress.Url?.TrimEnd('/');
        if (source == AppSourceKind.ServerFile && string.IsNullOrEmpty(root))
            throw await refuse(ApiException.Validation(Messages.AppInstall_NoPublicAddress));
        // The VM only downloads the file over https: a public address in http would fail at the Source step.
        if (source == AppSourceKind.ServerFile && !root!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw await refuse(ApiException.Validation(Messages.AppInstall_PublicAddressHttp));

        var work = AppTemplateRules.NewWorkId();
        var hidden = secrets.Values.ToList();
        var version = AppTemplateRules.VersionOf(values, row.Revision);
        var secretNames = parameters.Where(p => p.Type == AppParameterType.Secret).Select(p => p.Name).ToList();
        var fileName = source == AppSourceKind.ServerFile
            ? AppTemplateRules.SafeFileName(row.FileName)
            : AppTemplateRules.UrlFileName(row.Url, values, secretNames);
        var withFile = new Dictionary<string, string>(values, StringComparer.Ordinal) { [AppTemplateRules.FileParameter] = fileName };
        var http = settings.GetBoolean(AppTemplateSettings.HttpAllowed);
        string? linkHash = null;
        string sourceScript;
        string sourceShown;
        switch (source)
        {
            case AppSourceKind.Url:
                var address = AppTemplateRules.RenderUrl(row.Url, values);
                sourceScript = AppTemplateRules.UrlHasSecret(row.Url, values, secretNames)
                    ? AppTemplateRules.DownloadScriptOfSecret(work, address, fileName, row.Sha256, http)
                    : AppTemplateRules.DownloadScript(work, address, fileName, row.Sha256, http);
                sourceShown = sourceScript;
                break;
            case AppSourceKind.ServerFile:
                var token = AppTemplateRules.NewLinkToken();
                linkHash = AppTemplateRules.HashToken(token);
                hidden.Add(token);
                var link = root + LinkPath + token;
                sourceScript = AppTemplateRules.DownloadScript(work, link, fileName, row.Sha256, false);
                sourceShown = sourceScript.Replace(token, AppTemplateRules.Mask, StringComparison.Ordinal);
                break;
            default:
                sourceScript = AppTemplateRules.CommandSourceScript(work, row.SourceCommand, values);
                sourceShown = sourceScript;
                break;
        }

        var install = AppTemplateRules.InstallScript(work, row.InstallCommand, withFile);
        // Plan to sign: the hash of each line comes from the API (passkey scope). Template with a secret: a salt drawn here, masked on
        // screen, at the head of the Source and Installation lines; without it, the displayed line and its hash would be enough to try secrets.
        var salt = salted && secrets.Count > 0 ? AppTemplateRules.NewSalt() : null;
        if (salt is not null)
            (sourceScript, sourceShown, install) = (AppTemplateRules.Salted(sourceScript, salt), AppTemplateRules.Salted(sourceShown, salt), AppTemplateRules.Salted(install, salt));
        var shownValues = string.Join(", ", parameters.Select(p => $"{p.Name}={(p.Type == AppParameterType.Secret ? AppTemplateRules.Mask : values.GetValueOrDefault(p.Name))}"));
        // Rendered line too long: refused before any step (never a link consumed for an installation that cannot start).
        if (new[] { sourceScript, install }.Any(script => GuestCommandRules.Problem(script, GuestCommandRules.MaxCommandBytes) is not null))
            throw await refuse(ApiException.Validation(F(Messages.AppInstall_TooLong, GuestCommandRules.MaxCommandBytes)));
        AppInstallScript Line(string name, string script, string shown, bool cleanup = false, bool download = false) =>
            new(name, script, AppTemplateRules.MaskSecrets(shown, salt is null ? hidden : [.. hidden, salt]), cleanup, download);
        return new AppInstallPrepared(version, F(Messages.AppInstall_Title, row.Name, version, context.Guest.Name),
            F(Messages.AppInstall_Audit, row.Name, row.Key, row.Revision, shownValues, row.Sha256 ?? "-"), linkHash, hidden,
        [
            Line(Messages.AppInstall_Step_Checks, AppTemplateRules.CheckScript(work), AppTemplateRules.CheckScript(work)),
            Line(Messages.AppInstall_Step_Source, sourceScript, sourceShown, download: source != AppSourceKind.Command),
            Line(Messages.AppInstall_Step_Install, install, install),
            Line(Messages.AppInstall_Step_Cleanup, AppTemplateRules.CleanupScript(work), AppTemplateRules.CleanupScript(work), cleanup: true)
        ]);
    }

    /// <summary>A step in the VM: arming checked again (outside a signed plan), the line through "guest-run", output (secrets masked) kept with the step.</summary>
    private async Task<string> RunStepAsync(JobStepContext step, string datacenterId, int vmId, AppUser user, string script, string auditDetails,
        IReadOnlyList<string> hidden, bool signed, bool download, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        // Signed plan: the veto judges the exact command against the signed scope; the pre-check without a command, which no command
        // scope covers, has no reason to exist.
        if (!signed)
            await clients.EnsureNodeCommandArmedAsync(context.Datacenter, user, NodeSshCommand.GuestRun, ct);
        var seconds = settings.GetInteger(GuestCommandSettings.MaxSeconds);
        var maxOutput = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxOutputBytes), 1, GuestCommandRules.MaxOutputBytes);
        var argument = GuestCommandRules.Argument(GuestType.Qemu, vmId, seconds, maxOutput, script)
                       ?? throw ApiException.Validation(F(Messages.AppInstall_TooLong, GuestCommandRules.MaxCommandBytes));
        var started = Stopwatch.GetTimestamp();
        var run = await ssh.RunAsync(context.Datacenter, context.Guest.Node, NodeSshCommand.GuestRun, user, static _ => Task.CompletedTask, ct, argument,
            auditDetails: auditDetails, auditGuest: new NodeSshAuditGuest(vmId, context.Guest.Name, GuestType.Qemu), auditAction: AuditActions.AppInstall);
        if (!run.Success)
            throw ApiException.InvalidState(F(Messages.GuestCommand_Failed, $"VM {vmId}", AppTemplateRules.MaskOutput(run.Error, hidden)));
        var output = GuestCommandRules.ReadOutput(run.Output, maxOutput);
        if (!output.Launched)
            throw new GuestAgentAbsentException(F(Messages.GuestCommand_NoAgent, $"VM {vmId} {context.Guest.Name}"));
        var text = AppTemplateRules.MaskOutput(output.Text, hidden);
        await step.AppendOutputAsync([.. text.Split('\n').Where(l => l.Length > 0).TakeLast(200)]);
        var duration = Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds, 1).ToString(CultureInfo.InvariantCulture);
        if (output.TimedOut)
            throw ApiException.InvalidState(F(Messages.AppInstall_TimedOut, seconds));
        if (output.ExitCode == 0)
            return F(Messages.AppInstall_StepDone, duration);
        var failed = F(Messages.AppInstall_StepFailed, output.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?", duration);
        throw ApiException.InvalidState(download && AppTemplateRules.DownloadFailure(output.ExitCode) is { } why ? failed + " " + why : failed);
    }

    /// <summary>End of the job (Cleanup): installation noted for the VM, file link made unusable.</summary>
    private async Task FinishAsync(string key, string datacenterId, int vmId, string version, string jobId, bool success, string? linkHash)
    {
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        db.AppInstalls.Add(new AppInstallDbRow
        {
            TemplateKey = key, DatacenterId = datacenterId, VmId = vmId, Version = version, At = time.GetUtcNow(), JobId = jobId, Success = success
        });
        await db.SaveChangesAsync(CancellationToken.None);
        if (linkHash is not null)
            await db.AppFileLinks.Where(l => l.TokenHash == linkHash && l.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, time.GetUtcNow()));
    }

    /// <summary>
    ///     Single-use link: well-formed token, known by its hash, not expired, never served; marked served in the same write
    ///     (two simultaneous calls: only one goes through). Null otherwise, without saying why.
    /// </summary>
    internal async Task<AppFileDownload?> OpenLinkAsync(string? token, CancellationToken ct)
    {
        if (!AppTemplateRules.IsLinkToken(token))
            return null;
        var hash = AppTemplateRules.HashToken(token!);
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var taken = await db.AppFileLinks.Where(l => l.TokenHash == hash && l.UsedAt == null && l.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, now), ct);
        if (taken != 1)
            return null;
        var link = await db.AppFileLinks.AsNoTracking().FirstAsync(l => l.TokenHash == hash, ct);
        var row = await db.AppTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == link.TemplateId, ct);
        var path = row is null ? null : FilePath(row.Id);
        return row?.FileName is null || path is null || !File.Exists(path) ? null : new AppFileDownload(path, row.FileName, new FileInfo(path).Length);
    }

    /// <summary>What "Who" may hold to mean this person: the screen takes what is typed, so a sign-in name or the name of a group, not only identifiers.</summary>
    private sealed record PersonNames(IReadOnlyList<string> Own, IReadOnlyList<string> Groups);

    /// <summary>
    ///     Only a local account is in the groups of the Permissions page, and the database keeps it without "user:". The sign-in name of an outside
    ///     person comes from their provider, which may let them choose it: that of a group, or the name or address of a local account of here, is never theirs.
    /// </summary>
    private static async Task<PersonNames> NamesOfAsync(WilcoDbContext db, AppUser user, CancellationToken ct)
    {
        if (AccountRules.LocalId(user.Id) is not { } id)
        {
            // Compared here like OpenTo does: the database does not fold case the same way.
            var here = (await db.Groups.AsNoTracking().Select(g => new { g.Id, g.Name }).ToListAsync(ct)).SelectMany(g => new[] { g.Id, g.Name }).ToList();
            foreach (var account in await db.Users.AsNoTracking().Select(u => new { u.Id, u.Login, u.Email }).ToListAsync(ct))
                here.AddRange([AccountRules.LocalPrefix + account.Id, account.Login, account.Email?.Trim() ?? ""]);
            var taken = user.Email.Length == 0 || here.Contains(user.Email, StringComparer.OrdinalIgnoreCase);
            return new PersonNames(taken ? [user.Id] : [user.Id, user.Email], []);
        }

        List<string> own = [user.Id, .. await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.Login).ToListAsync(ct)];
        var groups = await (from member in db.GroupMembers.AsNoTracking()
            join g in db.Groups.AsNoTracking() on member.GroupId equals g.Id
            where member.UserId == id
            select new { g.Id, g.Name }).ToListAsync(ct);
        return new PersonNames(own, [.. groups.SelectMany(g => new[] { g.Id, g.Name })]);
    }

    /// <summary>The person neither sees this VM nor may install on it, and it is not one of their lab: its number must look free.</summary>
    private bool Hidden(GuestContext context, bool own) =>
        !own && !access.Scope(Capabilities.AppInstall).CoversGuest(context.Datacenter.Id, context.Guest.VmId, context.Guest.Pool)
             && !access.Scope(Capabilities.Infrastructure).CoversGuest(context.Datacenter.Id, context.Guest.VmId, context.Guest.Pool);

    /// <summary>The very answer of a VM that does not exist (<see cref="IInventoryService.FindFreshGuestAsync" />).</summary>
    private static ApiException UnknownGuest(GuestContext context) =>
        ApiException.NotFound(F(Messages.Error_Guest_NotFound, context.Guest.VmId, context.Datacenter.Name));

    /// <summary>
    ///     VM of a Lab environment? And one of its own? As for the Lab, the VMID and the name: a VMID taken over by another VM
    ///     (the Lab one deleted by hand, then the number reassigned) is no longer a Lab VM.
    /// </summary>
    private static async Task<(bool Labo, bool Own)> LaboOfAsync(WilcoDbContext db, GuestContext context, AppUser user, CancellationToken ct)
    {
        if (context.Guest.IsTemplate)
            return (false, false);
        var name = context.Guest.Name;
        var owners = await (from vm in db.LaboVms.AsNoTracking()
            join env in db.LaboEnvironments.AsNoTracking() on vm.EnvironmentId equals env.Id
            where env.DatacenterId == context.Datacenter.Id && vm.VmId == context.Guest.VmId && vm.Name == name
            select env.OwnerId).ToListAsync(ct);
        return (owners.Count > 0, owners.Contains(user.Id, StringComparer.Ordinal));
    }

    private static bool OpenTo(AppTemplateDbRow row, PersonNames names) =>
        AppTemplateRules.OpenTo(row.Everyone, List(row.UsersJson), List(row.GroupsJson), names.Own, names.Groups);

    private static string WhereLabel(AppTemplateWhere where) => where switch
    {
        AppTemplateWhere.Labo => Messages.AppTemplate_Where_Labo,
        AppTemplateWhere.Test => Messages.AppTemplate_Where_Test,
        _ => Messages.AppTemplate_Where_All
    };

    private Task AuditAsync(AppUser user, string action, AppTemplateDbRow row, AuditDetail detail) =>
        audit.LogAsync(user, action, AuditEntityTypes.AppTemplate, row.Key, new AuditContext { EntityName = row.Name, Success = true, Detail = detail });

    /// <summary>Audit text of a template: lines, source, hash, parameters, who and where; never a secret.</summary>
    private static AuditDetail Describe(AppTemplateDbRow row) =>
        AuditDetail.Of(nameof(Messages.AppTemplate_Audit_Detail), row.Name, row.Key, row.Revision, (AppSourceKind)row.Source,
            row.Source == (int)AppSourceKind.Command ? row.SourceCommand : row.Source == (int)AppSourceKind.Url ? TextRules.ShownAddress(row.Url) : row.FileName, row.Sha256 ?? "-",
            row.InstallCommand, string.Join(", ", Parameters(row).Select(p => $"{p.Name}:{p.Type}")),
            row.Everyone ? "*" : string.Join(", ", List(row.GroupsJson).Concat(List(row.UsersJson))), (AppTemplateWhere)row.Where);

    /// <summary>SHA-256 of an uploaded file, read again as a stream (source switched back to "File on the server").</summary>
    private static async Task<string> FileSha256Async(string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
    }

    private static IReadOnlyList<AppTemplateParameter> Parameters(AppTemplateDbRow row) =>
        JsonSerializer.Deserialize<List<AppTemplateParameter>>(row.ParametersJson, _Json) ?? [];

    private static Dictionary<string, string> Secrets(AppTemplateDbRow row) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(row.SecretsJson, _Json) ?? new Dictionary<string, string>(StringComparer.Ordinal);

    private static IReadOnlyList<string> List(string json) => JsonSerializer.Deserialize<List<string>>(json, _Json) ?? [];

    private static AppTemplateDto ToDto(AppTemplateDbRow row) => new()
    {
        Id = row.Id, Key = row.Key, Name = row.Name, Description = row.Description, Source = (AppSourceKind)row.Source, SourceCommand = row.SourceCommand,
        Url = row.Url, Sha256 = row.Sha256, FileName = row.FileName, FileSize = row.FileSize, InstallCommand = row.InstallCommand,
        Parameters = Parameters(row), SecretsSet = [.. Secrets(row).Keys], Everyone = row.Everyone, Groups = List(row.GroupsJson), Users = List(row.UsersJson),
        Where = (AppTemplateWhere)row.Where, Revision = row.Revision, UpdatedAt = row.UpdatedAt, UpdatedBy = row.UpdatedBy
    };

    private static AppTemplateLaunchDto ToLaunch(AppTemplateDbRow row) => new()
    {
        Key = row.Key, Name = row.Name, Description = row.Description, Source = (AppSourceKind)row.Source,
        Verified = AppTemplateRules.IsVerified((AppSourceKind)row.Source, row.Sha256, row.SourceCommand),
        Parameters = [.. Parameters(row).Where(p => p.Type != AppParameterType.Secret)],
        Secrets = [.. Parameters(row).Where(p => p.Type == AppParameterType.Secret).Select(p => p.Name)],
        Where = (AppTemplateWhere)row.Where, Revision = row.Revision
    };

    /// <summary>Temporary files of the uploads cut by the previous stop of the program (<see cref="AppUploadLeftovers" />, before any request).</summary>
    internal void RemoveCutUploads()
    {
        if (!Directory.Exists(Folder))
            return;
        foreach (var part in Directory.EnumerateFiles(Folder, "*.part"))
            File.Delete(part);
    }

    private sealed class InstallState
    {
        public bool Failed { get; set; }

        /// <summary>Steps carried out: a job stopped between two of them has installed nothing.</summary>
        public HashSet<string> Done { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>At startup, removes what an upload cut by a stop left on disk; a file that cannot be removed is only logged.</summary>
internal sealed class AppUploadLeftovers(AppTemplateService templates, ILogger<AppUploadLeftovers> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            templates.RemoveCutUploads();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Envois de fichiers interrompus : fichiers temporaires non supprimés");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
