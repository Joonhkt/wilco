using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Data;

/// <summary>Separate database accounts: connection strings, derived passwords, SCRAM hash.</summary>
[TestFixture]
public sealed class DatabaseAccountRulesTests
{
    private const string Owner = "Host=postgres;Port=5432;Database=wilco;Username=wilco;Password=secret-du-proprietaire";

    [Test]
    public void Derive_WhenCalledTwice_ShouldGiveTheSamePassword()
    {
        var first = DatabaseAccountRules.Derive("abc", DatabaseAccounts.AppRole);

        Assert.That(DatabaseAccountRules.Derive("abc", DatabaseAccounts.AppRole), Is.EqualTo(first));
    }

    [Test]
    public void Derive_WhenRoleOrOwnerPasswordDiffers_ShouldGiveAnotherPassword()
    {
        var app = DatabaseAccountRules.Derive("abc", DatabaseAccounts.AppRole);

        Assert.Multiple(() =>
        {
            Assert.That(DatabaseAccountRules.Derive("abc", DatabaseAccounts.AuditRole), Is.Not.EqualTo(app));
            Assert.That(DatabaseAccountRules.Derive("abd", DatabaseAccounts.AppRole), Is.Not.EqualTo(app));
            Assert.That(app, Does.Not.Contain("abc"));
            Assert.That(app, Does.Match("^[0-9a-f]{64}$"));
        });
    }

    [Test]
    public void Constructor_WhenNoPasswordIsGiven_ShouldKeepServerAndDatabaseUnderEachAccount()
    {
        var accounts = new DatabaseAccounts(Owner);
        var app = new NpgsqlConnectionStringBuilder(accounts.App);
        var audit = new NpgsqlConnectionStringBuilder(accounts.Audit);

        Assert.Multiple(() =>
        {
            Assert.That(accounts.Owner, Is.EqualTo(Owner));
            Assert.That((app.Host, app.Database, app.Username), Is.EqualTo(("postgres", "wilco", DatabaseAccounts.AppRole)));
            Assert.That((audit.Host, audit.Database, audit.Username), Is.EqualTo(("postgres", "wilco", DatabaseAccounts.AuditRole)));
            Assert.That(app.Password, Is.EqualTo(DatabaseAccountRules.Derive("secret-du-proprietaire", DatabaseAccounts.AppRole)));
            Assert.That(audit.Password, Is.EqualTo(DatabaseAccountRules.Derive("secret-du-proprietaire", DatabaseAccounts.AuditRole)));
        });
    }

    [Test]
    public void Constructor_WhenPasswordsAreGiven_ShouldUseThem()
    {
        var accounts = new DatabaseAccounts(Owner, "mdp-app", "mdp-audit");

        Assert.Multiple(() =>
        {
            Assert.That(new NpgsqlConnectionStringBuilder(accounts.App).Password, Is.EqualTo("mdp-app"));
            Assert.That(new NpgsqlConnectionStringBuilder(accounts.Audit).Password, Is.EqualTo("mdp-audit"));
        });
    }

    [Test]
    public void Constructor_WhenGivenPasswordsAreBlank_ShouldDeriveThem()
    {
        var accounts = new DatabaseAccounts(Owner, " ", "");

        Assert.That(new NpgsqlConnectionStringBuilder(accounts.App).Password,
            Is.EqualTo(DatabaseAccountRules.Derive("secret-du-proprietaire", DatabaseAccounts.AppRole)));
    }

    [Test]
    public void ToString_WhenCalled_ShouldNeverShowAPassword()
    {
        var accounts = new DatabaseAccounts(Owner, "mdp-app", "mdp-audit");

        Assert.That(accounts.ToString(), Does.Not.Contain("mdp").And.Not.Contain("secret").And.Not.Contain("Password"));
    }

    /// <summary>RFC 7677 vector ("user" / "pencil"): the server signature computed with the key of the hash is the expected one.</summary>
    [Test]
    public void ScramVerifier_WhenGivenTheRfc7677Vector_ShouldGiveTheExpectedServerKey()
    {
        var salt = Convert.FromBase64String("W22ZaJ0SNY7soEsUEjb6gQ==");
        const string authMessage = "n=user,r=rOprNGfwEbeRWgbNEkqO,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096,"
                                   + "c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0";

        var verifier = DatabaseAccountRules.ScramVerifier("pencil", salt);
        var serverKey = Convert.FromBase64String(verifier.Split('$')[2].Split(':')[1]);
        var signature = Convert.ToBase64String(HMACSHA256.HashData(serverKey, Encoding.UTF8.GetBytes(authMessage)));

        Assert.Multiple(() =>
        {
            Assert.That(verifier, Does.StartWith("SCRAM-SHA-256$4096:W22ZaJ0SNY7soEsUEjb6gQ==$"));
            Assert.That(verifier, Does.Not.Contain("pencil"));
            Assert.That(signature, Is.EqualTo("6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4="));
        });
    }
}
