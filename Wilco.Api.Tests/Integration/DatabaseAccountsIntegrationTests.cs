using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Separate database accounts: <c>wilco_app</c> neither reads nor writes the audit, <c>wilco_audit</c> neither modifies nor
///     deletes, the trigger blocks the owner; a new database receives the accounts at initialization, and a restart breaks nothing.
/// </summary>
[TestFixture]
public sealed class DatabaseAccountsIntegrationTests
{
    private static readonly AppUser _User = new("user:am", "am@example.com", [], null, null);

    private static readonly string[] _AuditTables = ["audit_log", "audit_issues_taches"];

    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private DatabaseAccounts Accounts => _Factory.Services.GetRequiredService<DatabaseAccounts>();

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<string?> RefusalAsync(string connectionString, string sql)
    {
        try
        {
            await ScalarAsync(connectionString, sql);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    /// <summary>An entry and the outcome of its task, written by the application (audit account).</summary>
    private async Task LogWithOutcomeAsync()
    {
        const string upid = "UPID:pve-node-02:0000130F:00008569:6ADAB00E:qmreboot:104:wilco@pve!wilco:";
        await _Factory.Services.GetRequiredService<IAuditService>().LogAsync(_User, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "104",
            new AuditContext { EntityName = "web-104", Upid = upid });
        await _Factory.Services.GetRequiredService<IAuditRepository>()
            .CompleteTaskAsync(upid, true, "OK", 1200, DateTimeOffset.UtcNow, CancellationToken.None);
    }

    [Test]
    public async Task Contexts_WhenOpened_ShouldUseTheirOwnAccount()
    {
        await using var app = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await using var audit = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await app.Database.SqlQueryRaw<string>("SELECT current_user AS \"Value\"").SingleAsync(), Is.EqualTo(DatabaseAccounts.AppRole));
            Assert.That(await audit.Database.SqlQueryRaw<string>("SELECT current_user AS \"Value\"").SingleAsync(), Is.EqualTo(DatabaseAccounts.AuditRole));
        });
    }

    [Test]
    public async Task AppAccount_WhenReadingOrWritingTheAudit_ShouldBeRefused()
    {
        await LogWithOutcomeAsync();

        await Assert.MultipleAsync(async () =>
        {
            foreach (var table in _AuditTables.Append(WilcoDbContext.AuditLogView))
                Assert.That(await RefusalAsync(Accounts.App, $"SELECT count(*) FROM {table}"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege), table);
            Assert.That(await RefusalAsync(Accounts.App, "INSERT INTO audit_issues_taches (recorded_at, upid, success, task_status) VALUES (now(), 'x', true, 'OK')"),
                Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege));
            Assert.That(await RefusalAsync(Accounts.App, "UPDATE audit_log SET user_email = 'x'"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege));
            Assert.That(await RefusalAsync(Accounts.App, "SELECT count(*) FROM endpoints"), Is.Null);
        });
    }

    [Test]
    public async Task AuditAccount_WhenModifyingDeletingOrReadingOtherTables_ShouldBeRefused()
    {
        await LogWithOutcomeAsync();

        await Assert.MultipleAsync(async () =>
        {
            foreach (var table in _AuditTables)
            {
                Assert.That(await RefusalAsync(Accounts.Audit, $"UPDATE {table} SET hash = NULL"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege), table);
                Assert.That(await RefusalAsync(Accounts.Audit, $"DELETE FROM {table}"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege), table);
                Assert.That(await RefusalAsync(Accounts.Audit, $"TRUNCATE {table}"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege), table);
                Assert.That(await ScalarAsync(Accounts.Audit, $"SELECT count(*) FROM {table}"), Is.GreaterThan(0L), table);
            }

            Assert.That(await RefusalAsync(Accounts.Audit, "SELECT count(*) FROM endpoints"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege));
            Assert.That(await RefusalAsync(Accounts.Audit, "SELECT count(*) FROM users"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege));
        });
    }

    [Test]
    public async Task Owner_WhenModifyingDeletingOrTruncatingTheAudit_ShouldBeBlockedByTheTrigger()
    {
        await LogWithOutcomeAsync();

        await Assert.MultipleAsync(async () =>
        {
            foreach (var table in _AuditTables)
            {
                Assert.That(await RefusalAsync(Accounts.Owner, $"UPDATE {table} SET hash = NULL"), Is.EqualTo(PostgresErrorCodes.RaiseException), table);
                Assert.That(await RefusalAsync(Accounts.Owner, $"DELETE FROM {table}"), Is.EqualTo(PostgresErrorCodes.RaiseException), table);
                Assert.That(await RefusalAsync(Accounts.Owner, $"TRUNCATE {table}"), Is.EqualTo(PostgresErrorCodes.RaiseException), table);
                Assert.That(await ScalarAsync(Accounts.Owner, $"SELECT count(*) FROM {table}"), Is.GreaterThan(0L), table);
            }
        });
    }

    /// <summary>What 1.0.0-beta.3 calls at each start: it stops there, with what to do, and nobody but the owner may call it or the one that replaced it.</summary>
    [Test]
    public async Task FormerApplyFunction_WhenAnOlderVersionStarts_ShouldStopItAndSayWhatToDo()
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Accounts.Owner) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var start = new NpgsqlCommand($"SELECT {DatabaseAccounts.FormerApplyFunction}()", connection);

        var refusal = await Assert.ThrowsAsync<PostgresException>(() => start.ExecuteNonQueryAsync());

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(refusal!.MessageText, Does.Contain("1.0.0-beta.4 or later").And.Contain("restore the backup"));
            foreach (var function in new[] { DatabaseAccounts.ApplyFunction, DatabaseAccounts.FormerApplyFunction })
            {
                foreach (var role in new[] { "public", DatabaseAccounts.AppRole, DatabaseAccounts.AuditRole, DatabaseAccounts.PortalRole })
                    Assert.That(await ScalarAsync(Accounts.Owner, $"SELECT has_function_privilege('{role}', 'public.{function}()', 'EXECUTE')"), Is.False, $"{role}, {function}");
                Assert.That(await ScalarAsync(Accounts.Owner, $"SELECT proowner = current_user::regrole FROM pg_proc WHERE oid = 'public.{function}()'::regprocedure"), Is.True, function);
            }
        });
    }

    /// <summary>
    ///     Database already used by a newer version: a protection it does not know ("_Required") refuses the start and says which version to take,
    ///     nothing changed in the database; an ordinary unknown migration does not.
    /// </summary>
    [TestCase("20991231000000_Later_Required", ExpectedResult = true)]
    [TestCase("20991231000000_Later", ExpectedResult = false)]
    public async Task<bool> Initialize_WhenTheDatabaseHasAnUnknownMigration_ShouldOnlyRefuseAProtection(string migration)
    {
        var name = "wilco_t_maj_" + Guid.NewGuid().ToString("N")[..10];
        var server = new NpgsqlConnectionStringBuilder(_Factory.ConnectionString) { Pooling = false };
        var admin = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var owner = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = name }.ConnectionString;
        // Name generated above, never from external input.
        await ScalarAsync(admin, $"CREATE DATABASE {name}");
        try
        {
            var initializer = new DatabaseInitializer(new DatabaseAccounts(owner), NullLogger<DatabaseInitializer>.Instance);
            await initializer.InitializeAsync(CancellationToken.None);
            // The last known migration is missing: it must not be applied to a database that is refused.
            await ScalarAsync(owner, "DELETE FROM __ef_migrations WHERE migration_id LIKE '%SignedMandates_Required'; ALTER TABLE api_token_mandates DROP COLUMN signed");
            await ScalarAsync(owner, $"INSERT INTO __ef_migrations (migration_id, product_version) VALUES ('{migration}', '10.0.0')");
            const string known = "SELECT count(*) FROM __ef_migrations WHERE migration_id LIKE '%SignedMandates_Required'";

            Exception? refusal = null;
            try
            {
                await initializer.InitializeAsync(CancellationToken.None);
            }
            catch (InvalidOperationException e)
            {
                refusal = e;
            }

            Assert.That(await ScalarAsync(owner, known), Is.EqualTo(refusal is null ? 1L : 0L), "base refusée : inchangée");
            if (refusal is not null)
                Assert.That(refusal.Message, Does.Contain(migration).And.Contain("31/12/2099"), "la migration et sa date, pour choisir la version");
            return refusal is not null;
        }
        finally
        {
            await ApiFactory.DropLaterAsync(name);
        }
    }

    [Test]
    public async Task Initialize_WhenTheDatabaseIsNew_ShouldCreateTheAccountsAndStandARestart()
    {
        var name = "wilco_t_maj_" + Guid.NewGuid().ToString("N")[..10];
        var server = new NpgsqlConnectionStringBuilder(_Factory.ConnectionString) { Pooling = false };
        var admin = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var owner = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = name }.ConnectionString;
        // Name generated above, never from external input.
        await ScalarAsync(admin, $"CREATE DATABASE {name}");
        try
        {
            var accounts = new DatabaseAccounts(owner);
            var initializer = new DatabaseInitializer(accounts, NullLogger<DatabaseInitializer>.Instance);

            await initializer.InitializeAsync(CancellationToken.None);
            await ScalarAsync(owner, "INSERT INTO audit_log (timestamp, user_id, user_email, action, entity_type, entity_id, success, duration_ms) "
                                     + "VALUES (now(), 'user:x', 'avant@example.com', 'reboot', 'vm', '104', true, 0)");
            // Restart: nothing to redo, nothing breaks, nothing is lost.
            await initializer.InitializeAsync(CancellationToken.None);

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(await ScalarAsync(accounts.Audit, $"SELECT user_email FROM {WilcoDbContext.AuditLogView}"), Is.EqualTo("avant@example.com"));
                Assert.That(await RefusalAsync(accounts.Audit,
                        "INSERT INTO audit_log (timestamp, user_id, user_email, action, entity_type, entity_id, success, duration_ms) "
                        + "VALUES (now(), 'user:y', 'neuf@example.com', 'reboot', 'vm', '105', true, 0)"), Is.Null);
                Assert.That(await RefusalAsync(accounts.App, "SELECT count(*) FROM audit_log"), Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege));
                Assert.That(await RefusalAsync(accounts.App, "SELECT count(*) FROM endpoints"), Is.Null);
                Assert.That(await RefusalAsync(owner, "DELETE FROM audit_log"), Is.EqualTo(PostgresErrorCodes.RaiseException));
            });
        }
        finally
        {
            await ApiFactory.DropLaterAsync(name);
        }
    }
}
