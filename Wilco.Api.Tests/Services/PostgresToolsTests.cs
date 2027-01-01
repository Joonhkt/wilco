using Npgsql;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Services;

/// <summary>The PostgreSQL tools ask for the same TLS as the connection string of the API.</summary>
[TestFixture]
public sealed class PostgresToolsTests
{
    [TestCase(SslMode.Prefer, "prefer")]
    [TestCase(SslMode.Require, "require")]
    [TestCase(SslMode.VerifyCA, "verify-ca")]
    [TestCase(SslMode.VerifyFull, "verify-full")]
    public void Environment_WhenTheConnectionRequiresTls_ShouldRequireItOfTheTools(SslMode mode, string expected)
    {
        var values = PostgresTools.Environment(new NpgsqlConnectionStringBuilder { SslMode = mode, RootCertificate = "/ca.pem", Password = "p" });

        Assert.Multiple(() =>
        {
            Assert.That(values["PGSSLMODE"], Is.EqualTo(expected));
            Assert.That(values["PGSSLROOTCERT"], Is.EqualTo("/ca.pem"));
            Assert.That(values["PGPASSWORD"], Is.EqualTo("p"));
        });
    }
}
