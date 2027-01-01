using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Catalogue of client operations (Infra admin and Client operator: "Operations catalog" function, on everything): each
///     operation presents a Semaphore template of the clients' project to support (label, description, category, required function, survey
///     parameters, confirmation). Nothing is written to Semaphore; each addition and each
///     change is recorded (Clients module). An operation is never deleted: disabled, it leaves the pages.
/// </summary>
public interface IClientCatalog
{
    /// <summary>All operations, by category, rank and label.</summary>
    Task<IReadOnlyList<ClientOperationDto>> GetAllAsync(CancellationToken ct);

    Task<ClientOperationDto?> FindAsync(int id, CancellationToken ct);

    /// <summary>Templates of the clients' Semaphore project (survey included), and the operations that use them.</summary>
    Task<ClientCatalogTemplatesDto> GetTemplatesAsync(CancellationToken ct);

    /// <summary>One operation proposed per template ("Propose" on the catalogue card, bulk add).</summary>
    Task<ClientCatalogProposalsDto> ProposeAsync(CancellationToken ct);

    Task<ClientOperationDto> CreateAsync(ClientOperationUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>Adds several operations (retained proposals); all are validated before the first write.</summary>
    Task<IReadOnlyList<ClientOperationDto>> ImportAsync(ClientCatalogImportRequest request, AppUser user, CancellationToken ct);

    /// <summary>Edits an operation; if the request carries the version read, a change made in the meantime is refused (409).</summary>
    Task<ClientOperationDto> UpdateAsync(int id, ClientOperationUpsertRequest request, AppUser user, CancellationToken ct);
}

internal sealed class ClientCatalogService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISemaphoreClient semaphore,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time) : IClientCatalog
{
    public async Task<IReadOnlyList<ClientOperationDto>> GetAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.ClientOperations.AsNoTracking().ToListAsync(ct);
        return
        [
            .. rows.Select(r => r.ToDto()).OrderBy(o => o.Category).ThenBy(o => o.SortOrder)
                .ThenBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase).ThenBy(o => o.Id)
        ];
    }

    public async Task<ClientOperationDto?> FindAsync(int id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.ClientOperations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct))?.ToDto();
    }

    public async Task<ClientCatalogTemplatesDto> GetTemplatesAsync(CancellationToken ct)
    {
        var (configured, project, templates, error) = await ReadTemplatesAsync(ct);
        var catalog = await GetAllAsync(ct);
        return new ClientCatalogTemplatesDto
        {
            Configured = configured, ProjectId = project, Error = error,
            Templates =
            [
                .. templates.Select(t => new ClientCatalogTemplateDto
                {
                    Template = t, OperationIds = [.. catalog.Where(o => o.ProjectId == t.ProjectId && o.TemplateId == t.Id).Select(o => o.Id)]
                })
            ]
        };
    }

    public async Task<ClientCatalogProposalsDto> ProposeAsync(CancellationToken ct)
    {
        var (configured, project, templates, error) = await ReadTemplatesAsync(ct);
        return new ClientCatalogProposalsDto
        {
            Configured = configured, ProjectId = project, Error = error,
            // Templates of the client checks (VPN, firewall rules, restore test) and of the page's restarts (application, VPN): launched from the page
            // ("Check", large buttons), not from the catalogue.
            Proposals = ClientOperationRules.Proposals(templates.Where(t => !IsCheckTemplate(t)), await GetAllAsync(ct),
                settings.GetText(ClientsSettings.UpdateTemplatePrefix))
        };
    }

    private bool IsCheckTemplate(SemaphoreTemplateDto template) =>
        new[]
        {
            ClientChecksSettings.VpnTemplate, ClientChecksSettings.FirewallTemplate, ClientChecksSettings.RestoreTemplate, ClientsOperatorSettings.RelaunchTemplate,
            ClientsOperatorSettings.VpnRelaunchTemplate
        }.Select(s => settings.GetText(s).Trim()).Any(wanted =>
            wanted.Length > 0 && (string.Equals(wanted, template.Name.Trim(), StringComparison.OrdinalIgnoreCase)
                                  || wanted == template.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public async Task<ClientOperationDto> CreateAsync(ClientOperationUpsertRequest request, AppUser user, CancellationToken ct) =>
        (await ImportAsync(new ClientCatalogImportRequest { Operations = [request] }, user, ct))[0];

    public async Task<IReadOnlyList<ClientOperationDto>> ImportAsync(ClientCatalogImportRequest request, AppUser user, CancellationToken ct)
    {
        if (request.Operations.Count == 0)
            throw ApiException.Validation(Messages.ClientOps_Error_NothingToAdd);
        var defaultProject = await semaphore.GetDefaultProjectIdAsync(ct);
        var normalized = new List<ClientOperationUpsertRequest>();
        foreach (var operation in request.Operations)
        {
            var item = Normalize(operation) with { ProjectId = operation.ProjectId ?? defaultProject };
            if (item.ProjectId is null)
                throw ApiException.Validation(Messages.Clients_Semaphore_NoProject);
            if (ClientOperationValidator.Upsert(item) is { } error)
                throw ApiException.Validation(error);
            normalized.Add(item);
        }

        // Templates checked in Semaphore (one reading per project): an operation never points to a template that does not exist.
        foreach (var group in normalized.GroupBy(o => o.ProjectId!.Value))
        {
            var templates = await semaphore.GetTemplatesAsync(group.Key, ct);
            if (group.FirstOrDefault(o => templates.All(t => t.Id != o.TemplateId)) is { } missing)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_TemplateNotFound, missing.TemplateId, group.Key));
        }

        var now = time.GetUtcNow();
        var rows = normalized.Select(o =>
        {
            var row = new ClientOperationRow { CreatedAt = now, CreatedBy = user.Email };
            Apply(row, o);
            return row;
        }).ToList();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            db.ClientOperations.AddRange(rows);
            await db.SaveChangesAsync(ct);
        }

        foreach (var row in rows)
        {
            await audit.LogAsync(user, AuditActions.ClientCatalogCreate, AuditEntityTypes.ClientCatalog,
                row.Id.ToString(CultureInfo.InvariantCulture), new AuditContext { EntityName = row.Label, Details = string.Join("; ", Describe(row)) });
        }

        return [.. rows.Select(r => r.ToDto())];
    }

    public async Task<ClientOperationDto> UpdateAsync(int id, ClientOperationUpsertRequest request, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ClientOperations.FirstOrDefaultAsync(o => o.Id == id, ct)
                  ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_NotFound, id));
        var item = Normalize(request) with { ProjectId = request.ProjectId ?? row.ProjectId };
        if (ClientOperationValidator.Upsert(item) is { } error)
            throw ApiException.Validation(error);
        if (request.Version is { } version && version != row.Version)
            throw Modified(row);
        if (item.ProjectId != row.ProjectId || item.TemplateId != row.TemplateId)
        {
            var templates = await semaphore.GetTemplatesAsync(item.ProjectId!.Value, ct);
            if (templates.All(t => t.Id != item.TemplateId))
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_TemplateNotFound, item.TemplateId, item.ProjectId));
        }

        var before = Describe(row);
        Apply(row, item);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Modified(row);
        }

        var changes = before.Zip(Describe(row)).Where(p => p.First != p.Second).Select(p => $"{p.First} → {p.Second}").ToList();
        await audit.LogAsync(user, AuditActions.ClientCatalogUpdate, AuditEntityTypes.ClientCatalog, row.Id.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = row.Label, Detail = changes.Count == 0 ? AuditDetail.Of(nameof(Messages.AuditText_Net_NoChange)) : string.Join("; ", changes) });
        return row.ToDto();
    }

    /// <summary>Templates of the default project of the Integrations; Semaphore not set up: nothing; unreadable: nothing, with the message.</summary>
    private async Task<(bool Configured, int? Project, IReadOnlyList<SemaphoreTemplateDto> Templates, string? Error)> ReadTemplatesAsync(CancellationToken ct)
    {
        if (!await semaphore.IsConfiguredAsync(ct))
            return (false, null, [], null);
        var project = await semaphore.GetDefaultProjectIdAsync(ct);
        if (project is null)
            return (true, null, [], Messages.Clients_Semaphore_NoProject);
        try
        {
            return (true, project, [.. (await semaphore.GetTemplatesAsync(project.Value, ct)).OrderBy(t => t.Id)], null);
        }
        catch (ApiException ex)
        {
            return (true, project, [], ex.Message);
        }
    }

    private static ClientOperationUpsertRequest Normalize(ClientOperationUpsertRequest request) => request with
    {
        Label = request.Label.Trim(),
        TemplateName = request.TemplateName.Trim(),
        Description = TextRules.NullIfBlank(request.Description),
        Capability = request.Capability.Trim(),
        Parameters =
        [
            .. request.Parameters.Select(p => p with
            {
                Name = p.Name.Trim(), Label = p.Label.Trim(), Help = TextRules.NullIfBlank(p.Help),
                DefaultValue = TextRules.NullIfBlank(p.DefaultValue),
                Choices = [.. p.Choices.Select(c => new ClientParameterChoice { Label = c.Label.Trim(), Value = c.Value.Trim() })]
            })
        ]
    };

    private static void Apply(ClientOperationRow row, ClientOperationUpsertRequest request)
    {
        row.ProjectId = request.ProjectId!.Value;
        row.TemplateId = request.TemplateId;
        row.TemplateName = request.TemplateName;
        row.Label = request.Label;
        row.Description = request.Description;
        row.Category = request.Category;
        row.Capability = request.Capability;
        row.Parameters = request.Parameters;
        row.Confirmation = request.Confirmation;
        row.Active = request.Active;
        row.SortOrder = request.SortOrder;
    }

    /// <summary>Operation fields for the audit ("field=value", in a fixed order: a change reads before → after).</summary>
    private static List<string> Describe(ClientOperationRow row) =>
    [
        $"libellé={row.Label}", $"template={row.TemplateName} ({row.ProjectId}/{row.TemplateId})", $"catégorie={row.Category}",
        $"fonction={row.Capability}", $"confirmation={row.Confirmation}",
        $"paramètres={string.Join(",", row.Parameters.Select(p => $"{p.Name}:{p.Type}{(p.Required ? "*" : "")}{(p.DefaultValue is null ? "" : "=" + (p.Type == ClientParameterType.Secret ? "?" : p.DefaultValue))}"))}", $"rang={row.SortOrder}", $"actif={(row.Active ? "oui" : "non")}",
        $"description={(row.Description is null ? "-" : $"{row.Description.Length} caractères #{Fingerprint(row.Description)}")}",
        $"choix={string.Join(",", row.Parameters.Select(p => $"{p.Name}:[{string.Join("|", p.Type == ClientParameterType.Secret ? [.. p.Choices.Select(_ => "?")] : p.Choices.Select(c => $"{c.Value}={c.Label}"))}]").Where(c => !c.EndsWith("[]", StringComparison.Ordinal)))}",
        $"libellés=#{Fingerprint(string.Join("\n", row.Parameters.Select(p => $"{p.Name}\t{p.Label}\t{p.Help}")))}"
    ];

    /// <summary>Short hash of a text: a content change shows in the audit without writing the text.</summary>
    private static string Fingerprint(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..8];

    private static ApiException Modified(ClientOperationRow row) =>
        ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Modified, row.Label));
}
