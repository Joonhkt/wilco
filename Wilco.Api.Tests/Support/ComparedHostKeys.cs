using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Every SSH fingerprint kept in the tests is as if a person had compared it: the row that makes it wait is not written. The tests of the
///     confirmation itself do without it (<see cref="Integration.ApiFactory.AsksForHostKeys" />).
/// </summary>
internal sealed class ComparedHostKeys : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        foreach (var waiting in eventData.Context!.ChangeTracker.Entries<SettingRow>().Where(e => e.Entity.Key.Contains(".a-confirmer.", StringComparison.Ordinal)).ToList())
            waiting.State = EntityState.Detached;
        return ValueTask.FromResult(result);
    }
}
