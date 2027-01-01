using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Wilco.Api.Data;

/// <summary>Common setup of the context (API, EF tools, tests): Npgsql and snake_case names.</summary>
internal static class WilcoDbContextOptions
{
    /// <summary>ConnectionStrings:Wilco. PostgreSQL database and user "wilco".</summary>
    public const string ConnectionStringName = "Wilco";

    // Migration history table: data identifier already applied in the database, never to be renamed.
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations"))
            .UseSnakeCaseNamingConvention();

    /// <summary>On a connection already open (its owner closes it): replacement of the whole database in one transaction.</summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, DbConnection connection) =>
        options.UseNpgsql(connection, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations"))
            .UseSnakeCaseNamingConvention();
}

/// <summary>Context of the <c>dotnet ef</c> tools (migrations): no connection is opened to generate a migration.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<WilcoDbContext>
{
    public WilcoDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        WilcoDbContextOptions.Configure(options, $"Host=localhost;Port=5433;Database={Entities.Constants.Product.Id};Username={Entities.Constants.Product.Id}");
        return new WilcoDbContext(options.Options);
    }
}
