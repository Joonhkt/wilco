using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Data;

/// <summary>Keeps the list of the modules: a few rows, always read and written together, since their rules look at the whole list.</summary>
internal interface IModuleStore
{
    /// <summary>A row that cannot be read is an error: a module forgotten in silence would free its places.</summary>
    Task<IReadOnlyList<Module>> AllAsync(CancellationToken ct);

    /// <summary>The whole list, in place of the previous one.</summary>
    Task SaveAsync(IReadOnlyCollection<Module> modules, CancellationToken ct);
}

internal sealed class ModuleStore(IDbContextFactory<WilcoDbContext> contexts) : IModuleStore
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowOutOfOrderMetadataProperties = true,
        AllowDuplicateProperties = false
    };

    public async Task<IReadOnlyList<Module>> AllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return [.. (await db.Modules.AsNoTracking().OrderBy(m => m.Id).ToListAsync(ct)).Select(Read)];
    }

    public async Task SaveAsync(IReadOnlyCollection<Module> modules, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Modules.ExecuteDeleteAsync(ct);
        db.Modules.AddRange(modules.Select(Write));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static ModuleRow Write(Module module) => new()
    {
        Id = module.Id,
        Name = module.Name,
        Picked = module.Origin.Picked,
        Server = module.Origin.Server,
        DockerPlace = module.Origin.DockerPlace,
        Invitation = module.Invitation is { } invitation ? Text(invitation) : null,
        Product = module.Declared.Product,
        Maker = module.Declared.Maker,
        Version = module.Declared.Version,
        Places = Text(module.Declared.Places),
        Functions = Text(module.Declared.Functions),
        Accepted = Text(module.Accepted),
        Refused = Text(module.Refused),
        Floors = Text(module.Floors),
        LastContact = module.LastContact?.ToUniversalTime(),
        LastError = module.LastError
    };

    private static Module Read(ModuleRow row) => new(row.Id, row.Name, new Origin(row.Picked, row.Server, row.DockerPlace),
        row.Invitation is null ? null : Of<Invitation>(row.Invitation),
        new Declaration(row.Product, row.Maker, row.Version, Of<IReadOnlyList<Place>>(row.Places), Of<IReadOnlyList<Function>>(row.Functions)),
        Of<Acceptance>(row.Accepted), Of<IReadOnlyDictionary<string, string>>(row.Refused), Of<IReadOnlyDictionary<string, Floor>>(row.Floors), row.LastContact,
        row.LastError);

    private static string Text<T>(T value) => JsonSerializer.Serialize(value, _Json);

    private static T Of<T>(string text) => JsonSerializer.Deserialize<T>(text, _Json) ?? throw new JsonException("null");
}
