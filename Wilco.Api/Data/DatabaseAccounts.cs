using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Wilco.Api.Data;

/// <summary>
///     Separate PostgreSQL accounts: the owner (account of <c>ConnectionStrings:Wilco</c>) migrates at
///     startup and afterwards only serves to back up and restore the database; <see cref="AppRole" /> neither reads nor writes the audit;
///     <see cref="AuditRole" /> only has append and read on the audit; <see cref="PortalRole" /> only reads the <c>portail_vue_*</c> views
///     (without login as long as the push to the portal does not exist). Roles and rights: <see cref="ApplyFunction" /> function
///     (<c>SchemaInitial</c> migration, renamed by <c>OlderVersionsStop_Required</c>), run again at each startup and after a database restore.
/// </summary>
/// <remarks>
///     Passwords of <see cref="AppRole" /> and <see cref="AuditRole" />: those of the <c>.env</c> if given, otherwise derived from that of the
///     owner (<see cref="DatabaseAccountRules.Derive" />): an installation stays "one stack, one command", without a new variable.
/// </remarks>
internal sealed class DatabaseAccounts
{
    public const string AppRole = "wilco_app";
    public const string AuditRole = "wilco_audit";
    public const string PortalRole = "wilco_portail";

    /// <summary>Idempotent function that creates the missing roles and sets their rights. Its former name only stops the versions that call it.</summary>
    public const string ApplyFunction = "wilco_accounts_apply";

    /// <summary>Called at the start of the versions before 1.0.0-beta.4.</summary>
    public const string FormerApplyFunction = "wilco_comptes_appliquer";

    /// <summary>Settings of the imposed passwords (optional): <c>Wilco__Database__AppPassword</c>, <c>Wilco__Database__AuditPassword</c>.</summary>
    public const string AppPasswordKey = "Wilco:Database:AppPassword";
    public const string AuditPasswordKey = "Wilco:Database:AuditPassword";

    public DatabaseAccounts(string owner, string? appPassword = null, string? auditPassword = null)
    {
        Owner = owner;
        var ownerPassword = new NpgsqlConnectionStringBuilder(owner).Password;
        App = DatabaseAccountRules.WithAccount(owner, AppRole, Blank(appPassword) ?? DatabaseAccountRules.Derive(ownerPassword, AppRole));
        Audit = DatabaseAccountRules.WithAccount(owner, AuditRole, Blank(auditPassword) ?? DatabaseAccountRules.Derive(ownerPassword, AuditRole));
    }

    public static DatabaseAccounts FromConfiguration(IConfiguration configuration) =>
        new(configuration.GetConnectionString(WilcoDbContextOptions.ConnectionStringName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{WilcoDbContextOptions.ConnectionStringName} manquante (base PostgreSQL)"),
            configuration[AppPasswordKey], configuration[AuditPasswordKey]);

    /// <summary>Owner: migrations at startup, database backup and restore.</summary>
    public string Owner { get; }

    /// <summary>Application account (<see cref="WilcoDbContext" />): no right on the audit.</summary>
    public string App { get; }

    /// <summary>Audit account (<see cref="AuditDbContext" />): appending to and reading the audit only.</summary>
    public string Audit { get; }

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"DatabaseAccounts({AppRole}, {AuditRole})";

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>Context with the owner account (migrations), without pooling: no connection of the owner stays open.</summary>
    public WilcoDbContext CreateOwnerContext()
    {
        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        WilcoDbContextOptions.Configure(options, new NpgsqlConnectionStringBuilder(Owner) { Pooling = false }.ConnectionString);
        return new WilcoDbContext(options.Options);
    }

    /// <summary>
    ///     After the migrations (startup, database restore): roles and rights set by <see cref="ApplyFunction" />, then login opened to
    ///     <see cref="AppRole" /> and <see cref="AuditRole" /> with their password (SCRAM hash only), if not already done.
    /// </summary>
    public async Task ApplyAsync(ILogger logger, CancellationToken ct)
    {
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Owner) { Pooling = false }.ConnectionString);
        await owner.OpenAsync(ct);
        await ExecuteAsync(owner, $"SELECT {ApplyFunction}()", ct);
        await EnsureLoginAsync(owner, AppRole, App, logger, ct);
        await EnsureLoginAsync(owner, AuditRole, Audit, logger, ct);
    }

    private static async Task EnsureLoginAsync(NpgsqlConnection owner, string role, string account, ILogger logger, CancellationToken ct)
    {
        if (await CanLogInAsync(account, ct))
            return;
        var password = new NpgsqlConnectionStringBuilder(account).Password ?? "";
        // Several databases of a same server can set up the same role at the same time ("tuple concurrently updated"): one more attempt, each
        // after its own wait, unless another one has set the same password meanwhile.
        for (var attempt = 1; ; attempt++)
            try
            {
                var verifier = DatabaseAccountRules.ScramVerifier(password, RandomNumberGenerator.GetBytes(16));
                await ExecuteAsync(owner, $"ALTER ROLE {role} LOGIN PASSWORD '{verifier}'", ct);
                break;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InternalError && attempt < 10)
            {
                await Task.Delay(Random.Shared.Next(50, 50 + (100 * attempt)), ct);
                if (await CanLogInAsync(account, ct))
                    return;
                // Npgsql closes the connection on an internal error of the server.
                await owner.CloseAsync();
                await owner.OpenAsync(ct);
            }

        if (!await CanLogInAsync(account, ct))
            throw new InvalidOperationException($"Compte PostgreSQL {role} : connexion refusée après la pose de son mot de passe (pg_hba.conf ?)");
        logger.LogInformation("Compte PostgreSQL {Role} : connexion ouverte", role);
    }

    /// <summary>False if the role does not have the right to log in or if its password has changed; any other error is raised.</summary>
    private static async Task<bool> CanLogInAsync(string account, CancellationToken ct)
    {
        try
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(account) { Pooling = false }.ConnectionString);
            await connection.OpenAsync(ct);
            return true;
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.InvalidPassword or PostgresErrorCodes.InvalidAuthorizationSpecification)
        {
            return false;
        }
    }

    /// <summary>Statement made of constants (role names, SCRAM hash), never of outside input.</summary>
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Pure core of the database accounts: connection string of an account, derived password, SCRAM hash set by the owner.</summary>
internal static class DatabaseAccountRules
{
    /// <summary>SCRAM-SHA-256 iterations (PostgreSQL default).</summary>
    public const int ScramIterations = 4096;

    /// <summary>Password of an account derived from that of the owner: HMAC-SHA-256(owner, "wilco-db:rôle"), in hexadecimal.</summary>
    public static string Derive(string? ownerPassword, string role) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ownerPassword ?? ""), Encoding.UTF8.GetBytes("wilco-db:" + role)));

    /// <summary>Same server and same database as <paramref name="owner" />, under the <paramref name="role" /> account.</summary>
    public static string WithAccount(string owner, string role, string password) =>
        new NpgsqlConnectionStringBuilder(owner) { Username = role, Password = password }.ConnectionString;

    /// <summary>
    ///     SCRAM-SHA-256 hash (RFC 5802 / 7677, <c>pg_authid</c> format): the password never goes in clear text in the
    ///     <c>ALTER ROLE</c> statement (PostgreSQL log included).
    /// </summary>
    public static string ScramVerifier(string password, ReadOnlySpan<byte> salt, int iterations = ScramIterations)
    {
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        var storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return string.Create(CultureInfo.InvariantCulture,
            $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}");
    }
}
