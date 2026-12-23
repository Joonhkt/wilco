using System.Net;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Safety of secrets and addresses: pure rules (secret kept for the same destination only, internal addresses refused).</summary>
[TestFixture]
public sealed class SecretAndAddressSafetyRulesTests
{
    // The kept secret of a provider only goes to the same issuer and the same client.
    [TestCase(SignInProviderKind.Entra, "11111111-1111-1111-1111-111111111111", null, "client", true)]
    [TestCase(SignInProviderKind.Entra, "22222222-2222-2222-2222-222222222222", null, "client", false)]
    [TestCase(SignInProviderKind.Entra, "11111111-1111-1111-1111-111111111111", null, "autre", false)]
    [TestCase(SignInProviderKind.Keycloak, null, "https://ailleurs.example.net/realms/x", "client", false)]
    public void SameProviderDestination_WhenTheRequestChangesTheDestination_ShouldNotKeepTheSecret(SignInProviderKind kind, string? tenant, string? issuer,
        string client, bool expected) =>
        Assert.That(SignInRules.SameProviderDestination(SignInProviderKind.Entra, "11111111-1111-1111-1111-111111111111", null, "client",
            new SignInProviderRequest { Kind = kind, Tenant = tenant, Issuer = issuer, ClientId = client, ButtonName = "x" }), Is.EqualTo(expected));

    // The kept bind password only goes to the same directory and the same account.
    [TestCase("ldaps://dc1.example.local", null, "CN=wilco", true)]
    [TestCase("ldaps://DC1.example.local:636", null, "cn=wilco", true)]
    [TestCase("ldaps://piege.example.net", null, "CN=wilco", false)]
    [TestCase("ldaps://dc1.example.local", "ldaps://piege.example.net", "CN=wilco", false)]
    [TestCase("ldaps://dc1.example.local", null, "CN=autre", false)]
    public void SameDirectoryDestination_WhenTheHostOrAccountChanges_ShouldNotKeepThePassword(string server, string? backup, string bind, bool expected) =>
        Assert.That(SignInRules.SameDirectoryDestination("ldaps://dc1.example.local", null, "CN=wilco",
            new DirectorySettingsRequest { Server = server, BackupServer = backup, BindUser = bind, BaseDn = "DC=example" }), Is.EqualTo(expected));

    // Cloud metadata refused, shared network (CGNAT) treated as private (allowed only if listed).
    [TestCase("100.100.100.200", false)]
    [TestCase("168.63.129.16", false)]
    [TestCase("fd00:ec2::254", false)]
    [TestCase("64:ff9b::7f00:1", false)]
    [TestCase("140.82.112.3", true)]
    public void IsFetchableAddress_WhenACloudMetadataService_ShouldRefuse(string address, bool expected) =>
        Assert.That(DockerRules.IsFetchableAddress(IPAddress.Parse(address)), Is.EqualTo(expected));

    [TestCase("100.64.0.1", true)]
    [TestCase("100.127.255.254", true)]
    [TestCase("100.128.0.1", false)]
    public void IsPrivateAddress_WhenInTheSharedRange_ShouldBePrivate(string address, bool expected) =>
        Assert.That(DockerRules.IsPrivateAddress(IPAddress.Parse(address)), Is.EqualTo(expected));

    // Only a body shaped like a Proxmox response is returned.
    [Test]
    public void ProxmoxBody_WhenTheBodyIsNotProxmox_ShouldGiveItsSizeOnly() =>
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxErrors.ProxmoxBody("<html>admin interne : secret=42</html>"), Does.Not.Contain("secret"));
            Assert.That(ProxmoxErrors.ProxmoxBody("[\"liste\"]"), Does.Not.Contain("liste"));
            Assert.That(ProxmoxErrors.ProxmoxBody("{\"data\":null,\"errors\":{\"vmid\":\"invalid\"}}"), Does.Contain("vmid"));
            Assert.That(ProxmoxErrors.ProxmoxBody(" "), Is.Null);
        });

    // The HAProxy file path is validated again and quoted.
    [TestCase("/etc/haproxy/haproxy.cfg", "cat -- '/etc/haproxy/haproxy.cfg'")]
    [TestCase("/x;id", null)]
    [TestCase("/x/../etc/shadow", null)]
    [TestCase("/x'$(id)", null)]
    [TestCase("relatif.cfg", null)]
    public void ReadCommand_WhenThePathComesFromAnImport_ShouldQuoteItOrRefuse(string path, string? expected) =>
        Assert.That(ReverseProxyValidator.ReadCommand(path), Is.EqualTo(expected));

    // An SVG logo with XML references ("jav&#x61;script:") is refused like a theme.
    [TestCase("<svg xmlns=\"http://www.w3.org/2000/svg\"><a href=\"jav&#x61;script:alert(1)\"><rect/></a></svg>")]
    [TestCase("<svg xmlns=\"http://www.w3.org/2000/svg\"><a href=\"java&#9;script:alert(1)\"><rect/></a></svg>")]
    public void CheckLogo_WhenTheSvgHidesAScriptLink_ShouldRefuseIt(string svg) =>
        Assert.That(BrandRules.CheckLogo(Encoding.UTF8.GetBytes(svg)).Error, Is.EqualTo(Messages.Brand_Logo_Unsafe));

    // Only routed networks (the stack's "internal" network) are trusted by default; without any, all as before.
    [Test]
    public void Routed_WhenSomeInterfacesHaveAGateway_ShouldKeepThemOnly()
    {
        var interne = (IPAddress.Parse("172.18.0.5"), 16, true);
        var portail = (IPAddress.Parse("172.20.0.3"), 16, false);

        Assert.Multiple(() =>
        {
            Assert.That(TrustedProxies.Routed([interne, portail]).Select(i => i.Address.ToString()), Is.EqualTo(new[] { "172.18.0.5" }));
            Assert.That(TrustedProxies.Routed([portail with { Item3 = false }]).Count, Is.EqualTo(1), "aucune passerelle : toutes");
        });
    }

    // The client address is only clickable in http or https.
    [TestCase("javascript://%0aalert(1)", null)]
    [TestCase("data://text/html,x", null)]
    [TestCase("bmartin.example.org", "https://bmartin.example.org")]
    [TestCase("http://interne.example", "http://interne.example")]
    public void AppUrl_WhenTheSchemeIsNotHttp_ShouldGiveNoLink(string value, string? expected) =>
        Assert.That(ClientOperatorRules.AppUrl(value), Is.EqualTo(expected));
}
