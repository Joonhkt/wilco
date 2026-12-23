using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     What each person hides from the "in progress" lists (home widget, Operations menu, My tasks): a kind of operation
///     (always) or one precise operation (while it runs). One row per choice; a choice that goes back to the default is removed, and
///     the operations hidden one by one are forgotten after 14 days (they finished long ago).
/// </summary>
public interface IHiddenOperationsService
{
    /// <summary>Hidden kinds (default ones included) and hidden operations of the person.</summary>
    Task<MyHiddenOperationsDto> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Hides or shows again a kind, or an operation; refuses a request that does not name exactly one.</summary>
    Task<MyHiddenOperationsDto> SetAsync(AppUser user, MyHideOperationRequest request, CancellationToken ct);
}

internal sealed class HiddenOperationsService(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IHiddenOperationsService
{
    private const int OneKeepDays = 14;
    private const int MaxLength = 300;

    public async Task<MyHiddenOperationsDto> GetAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return Describe(await db.HiddenOperations.AsNoTracking().Where(x => x.OwnerId == user.Id).ToListAsync(ct));
    }

    public async Task<MyHiddenOperationsDto> SetAsync(AppUser user, MyHideOperationRequest request, CancellationToken ct)
    {
        // A kind or an operation made of blanks does not count: it is the other field that carries the request (and its limit).
        var kind = TextRules.NullIfBlank(request.Kind);
        var operation = TextRules.NullIfBlank(request.Operation);
        if ((kind is null) == (operation is null) || (kind ?? operation)!.Length > MaxLength)
            throw ApiException.Validation(Messages.Error_OperationHide_Invalid);

        var key = kind is { Length: > 0 } ? OperationHiding.KindKey(kind) : OperationHiding.OneKey(operation!);
        // A row only exists if the choice differs from the default: a kind hidden by default then hidden, or shown again without being hidden by
        // default, has none.
        var keep = kind is not null ? request.Hidden != OperationHiding.DefaultKinds.Contains(kind) : request.Hidden;
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.HiddenOperations.FindAsync([user.Id, key], ct);
        if (!keep)
        {
            if (row is not null)
                db.HiddenOperations.Remove(row);
        }
        else
        {
            if (row is null)
                db.HiddenOperations.Add(row = new HiddenOperationDbRow { OwnerId = user.Id, Key = key });
            row.Hidden = request.Hidden;
            row.UpdatedAt = now;
        }

        var stale = now.AddDays(-OneKeepDays);
        db.HiddenOperations.RemoveRange(await db.HiddenOperations.Where(x => x.OwnerId == user.Id && x.Key.StartsWith("one:") && x.UpdatedAt < stale).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        return Describe(await db.HiddenOperations.AsNoTracking().Where(x => x.OwnerId == user.Id).ToListAsync(ct));
    }

    private static MyHiddenOperationsDto Describe(IEnumerable<HiddenOperationDbRow> rows)
    {
        var hiding = OperationHiding.From(rows.Select(r => new HiddenOperationRow(r.Key, r.Hidden)));
        return new MyHiddenOperationsDto { Kinds = [.. hiding.Kinds.Order(StringComparer.Ordinal)], DefaultKinds = OperationHiding.DefaultKinds, Operations = [.. hiding.Operations] };
    }
}
