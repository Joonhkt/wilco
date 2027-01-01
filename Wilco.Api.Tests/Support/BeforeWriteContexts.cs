using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Support;

/// <summary>Contexts where "somebody else" acts once, between the reading of a row and its first UPDATE or INSERT on this table.</summary>
internal sealed class BeforeWriteContexts : IDbContextFactory<WilcoDbContext>
{
    private readonly DbContextOptions<WilcoDbContext> _Options;

    private BeforeWriteContexts(DbContextOptions<WilcoDbContext> options) => _Options = options;

    /// <summary>The write was seen, and somebody else acted before it: to assert, a test without it proves nothing.</summary>
    public bool Acted { get; private set; }

    public static async Task<BeforeWriteContexts> CreateAsync(IDbContextFactory<WilcoDbContext> contexts, string table, Func<Task> act)
    {
        await using var db = await contexts.CreateDbContextAsync();
        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        WilcoDbContextOptions.Configure(options, db.Database.GetConnectionString()!);
        BeforeWriteContexts? created = null;
        options.AddInterceptors(new Interceptor(table, () =>
        {
            created!.Acted = true;
            return act();
        }));
        return created = new BeforeWriteContexts(options.Options);
    }

    public WilcoDbContext CreateDbContext() => new(_Options);

    private sealed class Interceptor(string table, Func<Task> act) : DbCommandInterceptor
    {
        private int _Done;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await ActAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await ActAsync(command);
            return result;
        }

        private async Task ActAsync(DbCommand command)
        {
            if ((command.CommandText.Contains($"UPDATE {table} ", StringComparison.Ordinal) || command.CommandText.Contains($"INSERT INTO {table} ", StringComparison.Ordinal))
                && Interlocked.Exchange(ref _Done, 1) == 0)
                await act();
        }
    }
}
