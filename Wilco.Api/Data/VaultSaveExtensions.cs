using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>A row and its secret saved together, the row in the database and the secret in the vault.</summary>
internal static class VaultSaveExtensions
{
    /// <summary>
    ///     The vault is written once the database has accepted the row, before the commit: a refused row never leaves its new secret beside the
    ///     previous address, a vault that does not write saves nothing. <paramref name="vault" /> null: only the row.
    /// </summary>
    public static async Task SaveWithVaultAsync(this DbContext db, Action? vault, CancellationToken ct)
    {
        if (vault is null)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        ct.ThrowIfCancellationRequested();
        vault();
        await transaction.CommitAsync(CancellationToken.None);
    }
}
