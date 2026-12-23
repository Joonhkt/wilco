using System.Net;

namespace Wilco.Api.Tests.Integration;

/// <summary>A NUL character in an audit filter (list or export) is a request refused with 400, not a 500 database failure (SQLSTATE 22021).</summary>
[TestFixture]
public sealed class AuditInvalidTextIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [TestCase("/api/audit?search=a%00b")]
    [TestCase("/api/audit?user=a%00b")]
    [TestCase("/api/audit?entityId=a%00b")]
    [TestCase("/api/audit?correlationId=a%00b")]
    [TestCase("/api/audit/export?search=a%00b")]
    [TestCase("/api/audit/export?correlationId=a%00b")]
    public async Task Get_WhenAFilterHoldsANulCharacter_ShouldAnswer400WithoutTheSql(string url)
    {
        var response = await _Client.GetAsync(url);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), raw);
            Assert.That(raw, Does.Contain("VALIDATION_ERROR").And.Not.Contain("0x00").And.Not.Contain("byte sequence"));
        });
    }

    [Test]
    public async Task Get_WhenTheFilterIsPlainText_ShouldStayOk()
    {
        var response = await _Client.GetAsync("/api/audit?search=abc");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
