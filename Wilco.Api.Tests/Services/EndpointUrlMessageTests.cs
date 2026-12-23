using System.Globalization;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Refusal of an API URL: the same message serves the datacenter (port 8006) and the PBS server (port 8007);
///     so it does not quote the port of either: a PBS page said "expected https://host:8006".
/// </summary>
[TestFixture]
public sealed class EndpointUrlMessageTests
{
    [TestCase("fr")]
    [TestCase("en")]
    public void ApiUrl_WhenRefused_ShouldNotNameThePvePort(string culture)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var primary = ProxmoxValidator.ApiUrl("http://pbs1.example.local:8007");
            var fallback = ProxmoxValidator.FallbackUrls("https://pbs1.example.local:8007", ["http://pbs2.example.local:8007"]);

            Assert.Multiple(() =>
            {
                Assert.That(primary, Is.EqualTo(Messages.Validation_ApiUrl).And.Not.Contain("8006").And.Contain("https://"));
                Assert.That(fallback, Does.Contain("pbs2.example.local:8007").And.Not.Contain("8006").And.Contain("https://"));
            });
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}
