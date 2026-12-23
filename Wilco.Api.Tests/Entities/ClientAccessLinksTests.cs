using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Quick access from the client page: link templates (Guacamole, portal), Semaphore and Uptime Kuma links, .rdp file without a secret.</summary>
[TestFixture]
public sealed class ClientAccessLinksTests
{
    [Test]
    public void Guacamole_ShouldReplaceTheTokensAndEscapeTheValues()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientAccessLinks.Guacamole("https://guac.metz.example/guacamole/", "{base}/#/client/{vm}", "acme app 01", "10.0.0.5", "acme"),
                Is.EqualTo("https://guac.metz.example/guacamole/#/client/acme%20app%2001"));
            Assert.That(ClientAccessLinks.Guacamole("https://guac", "{base}/?ip={ip}&c={client}", "vm", null, "acme"), Is.EqualTo("https://guac/?ip=&c=acme"));
        });
    }

    [TestCase(null, "{base}/#/client/{vm}")]
    [TestCase("  ", "{base}/#/client/{vm}")]
    [TestCase("https://guac", "")]
    public void Guacamole_WhenAddressOrTemplateIsEmpty_ShouldGiveNoLink(string? baseUrl, string template) =>
        Assert.That(ClientAccessLinks.Guacamole(baseUrl, template, "vm", "10.0.0.5", "acme"), Is.Null);

    [Test]
    public void Center_ShouldGiveTheClientLinkOrNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientAccessLinks.Portal("https://portail.example.com/clients/{client}", "acme"), Is.EqualTo("https://portail.example.com/clients/acme"));
            Assert.That(ClientAccessLinks.Portal("", "acme"), Is.Null);
        });
    }

    [Test]
    public void SemaphoreAndUptimeKuma_ShouldPointToTheirWebPages()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientAccessLinks.Semaphore("https://semaphore.metz.example/", 3), Is.EqualTo("https://semaphore.metz.example/project/3/environment"));
            Assert.That(ClientAccessLinks.Semaphore("https://semaphore.metz.example", null), Is.Null);
            Assert.That(ClientAccessLinks.UptimeKuma("https://kuma.metz.example", ["", "clients"]), Is.EqualTo("https://kuma.metz.example/status/clients"));
            Assert.That(ClientAccessLinks.UptimeKuma("https://kuma.metz.example", []), Is.Null);
        });
    }

    [Test]
    public void RdpFile_ShouldCarryTheAddressPortAndUserButNoSecret()
    {
        var file = ClientAccessLinks.RdpFile("10.20.30.11", 3390, "Metz\\{client}-support", "acme");

        Assert.Multiple(() =>
        {
            Assert.That(file, Does.Contain("full address:s:10.20.30.11:3390\r\n"));
            Assert.That(file, Does.Contain("username:s:Metz\\acme-support\r\n"));
            Assert.That(file, Does.Contain("prompt for credentials:i:1"));
            Assert.That(file, Does.Not.Contain("password").IgnoreCase);
        });
    }

    [Test]
    public void RdpFile_WhenNoUserAndIpv6_ShouldBracketTheAddressAndAskTheUser()
    {
        var file = ClientAccessLinks.RdpFile("fd00::5", 3389, " ", "acme");

        Assert.Multiple(() =>
        {
            Assert.That(file, Does.Contain("full address:s:[fd00::5]:3389"));
            Assert.That(file, Does.Not.Contain("username"));
        });
    }

    [TestCase("acme-app-01", "acme-app-01.rdp")]
    [TestCase("acme app/01", "acme-app-01.rdp")]
    [TestCase("***", "vm.rdp")]
    public void RdpFileName_ShouldKeepASafeName(string vm, string expected) => Assert.That(ClientAccessLinks.RdpFileName(vm), Is.EqualTo(expected));

    [Test]
    public void SemaphoreTask_ShouldOpenTheTaskInTheProjectHistory()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientAccessLinks.SemaphoreTask("https://semaphore.metz.example/ ", 3, 812), Is.EqualTo("https://semaphore.metz.example/project/3/history?t=812"));
            Assert.That(ClientAccessLinks.SemaphoreTask(" ", 3, 812), Is.Null);
        });
    }
}
