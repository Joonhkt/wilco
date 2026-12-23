using Entities.Localization;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Language chosen by each person (<see cref="Languages" /> codes, already validated by the caller).</summary>
public interface IUserLanguageStore
{
    /// <summary>Language chosen by the person, null if they have not chosen one.</summary>
    Task<string?> GetAsync(string ownerId, CancellationToken ct);

    /// <summary>Saves the person's choice and address; null: back to the default language.</summary>
    Task SetAsync(string ownerId, string? email, string? language, CancellationToken ct);

    /// <summary>Language chosen by each of the addresses (in lowercase); an address without a choice is absent.</summary>
    Task<IReadOnlyDictionary<string, string>> ByEmailAsync(IEnumerable<string> emails, CancellationToken ct);
}

internal sealed class UserLanguageStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IUserLanguageStore
{
    public async Task<string?> GetAsync(string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.UserLanguages.AsNoTracking().Where(x => x.OwnerId == ownerId).Select(x => x.Language).FirstOrDefaultAsync(ct);
    }

    public async Task SetAsync(string ownerId, string? email, string? language, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserLanguages.FindAsync([ownerId], ct);
        if (language is null)
        {
            if (row is not null)
                db.UserLanguages.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new UserLanguageRow { OwnerId = ownerId, Language = language };
                db.UserLanguages.Add(row);
            }

            row.Language = language;
            row.Email = NormalizeEmail(email);
            row.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> ByEmailAsync(IEnumerable<string> emails, CancellationToken ct)
    {
        var wanted = emails.Select(NormalizeEmail).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
            return new Dictionary<string, string>();

        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.UserLanguages.AsNoTracking().Where(x => x.Email != null && wanted.Contains(x.Email))
            .OrderBy(x => x.UpdatedAt).Select(x => new { x.Email, x.Language }).ToListAsync(ct);
        // Same address on two accounts (local and Entra): the most recent choice wins.
        var languages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
            languages[row.Email!] = row.Language;
        return languages;
    }

    internal static string? NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
}
