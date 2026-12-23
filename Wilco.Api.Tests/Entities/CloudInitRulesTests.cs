using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Cloud-init of a VM: SSH keys (Proxmox format), card addresses, image state, changes in plain words, validation.</summary>
[TestFixture]
public sealed class CloudInitRulesTests
{
    /// <summary>Saving Cloud-init kept IPv4 only and erased the card's "ip6=" / "gw6=".</summary>
    [Test]
    public void IpConfig_WhenTheCardHasIpv6_ShouldKeepIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CloudInitRules.IpConfig(CloudInitAddressMode.Static, "10.0.0.5/24", "10.0.0.1", "ip=dhcp,ip6=auto"), Is.EqualTo("ip=10.0.0.5/24,gw=10.0.0.1,ip6=auto"));
            Assert.That(CloudInitRules.IpConfig(CloudInitAddressMode.None, null, null, "ip=dhcp,ip6=2001:db8::5/64,gw6=2001:db8::1"), Is.EqualTo("ip6=2001:db8::5/64,gw6=2001:db8::1"));
            Assert.That(CloudInitRules.IpConfig(CloudInitAddressMode.None, null, null, "ip=dhcp"), Is.Null);
        });
    }

    private const string InfraKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4f equipe-infra";
    private const string SupportKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAICAhIiMkJSYnKCkqKywtLi8wMTIzNDU2Nzg5Ojs8PT4/ equipe-support";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validator_ShouldAcceptAGoodRequestAndNameTheFirstMistake", Validator_ShouldAcceptAGoodRequestAndNameTheFirstMistake),
            ("MaskSecrets_WhenUserDataOrMetaDataCarriesAPassword_ShouldMaskOnlyThePassword", MaskSecrets_WhenUserDataOrMetaDataCarriesAPassword_ShouldMaskOnlyThePassword),
            ("Changes_ShouldTellAddedKeysAndAddressesButNeverThePassword", Changes_ShouldTellAddedKeysAndAddressesButNeverThePassword),
            ("WithPasted_WhenAKeyIsPastedButNotAdded_ShouldStillBePosed", WithPasted_WhenAKeyIsPastedButNotAdded_ShouldStillBePosed),
            ("PastedRefusal_WhenTheFieldHoldsSomethingElse_ShouldSayItAndOtherwiseBeNull", PastedRefusal_WhenTheFieldHoldsSomethingElse_ShouldSayItAndOtherwiseBeNull),
            ("EncodeKeys_ThenParseKeys_ShouldRoundTripLikeProxmox", EncodeKeys_ThenParseKeys_ShouldRoundTripLikeProxmox),
            ("State_ShouldSayNoDriveUpToDateOrPending", State_ShouldSayNoDriveUpToDateOrPending),
            ("Nameservers_ShouldBeSpaceSeparatedForProxmoxAndCommaSeparatedOnScreen", Nameservers_ShouldBeSpaceSeparatedForProxmoxAndCommaSeparatedOnScreen),
            ("ParseKey_ShouldGiveNameTypeAndSshKeygenFingerprint", ParseKey_ShouldGiveNameTypeAndSshKeygenFingerprint),
            ("""ParseIpConfig_ShouldReadModeAddressAndGateway ("ip=dhcp", CloudInitAddressMode.Dhcp, null, null)""", () => ParseIpConfig_ShouldReadModeAddressAndGateway("ip=dhcp", CloudInitAddressMode.Dhcp, null, null)),
            ("""ParseIpConfig_ShouldReadModeAddressAndGateway ("ip=172.21.120.40/24,gw=172.21.120.1", CloudInitAddressMode.Static, "172.21.120.40/24", "172.21.120.1")""", () => ParseIpConfig_ShouldReadModeAddressAndGateway("ip=172.21.120.40/24,gw=172.21.120.1", CloudInitAddressMode.Static, "172.21.120.40/24", "172.21.120.1")),
            ("""ParseIpConfig_ShouldReadModeAddressAndGateway ("ip=10.0.0.5/24", CloudInitAddressMode.Static, "10.0.0.5/24", null)""", () => ParseIpConfig_ShouldReadModeAddressAndGateway("ip=10.0.0.5/24", CloudInitAddressMode.Static, "10.0.0.5/24", null)),
            ("ParseIpConfig_ShouldReadModeAddressAndGateway (null, CloudInitAddressMode.None, null, null)", () => ParseIpConfig_ShouldReadModeAddressAndGateway(null, CloudInitAddressMode.None, null, null)),
            ("""ParseIpConfig_ShouldReadModeAddressAndGateway ("ip6=auto", CloudInitAddressMode.None, null, null)""", () => ParseIpConfig_ShouldReadModeAddressAndGateway("ip6=auto", CloudInitAddressMode.None, null, null)),
            ("""IpConfig_ShouldWriteProxmoxValue (CloudInitAddressMode.Dhcp, null, null, "ip=dhcp")""", () => IpConfig_ShouldWriteProxmoxValue(CloudInitAddressMode.Dhcp, null, null, "ip=dhcp")),
            ("""IpConfig_ShouldWriteProxmoxValue (CloudInitAddressMode.Static, "10.0.0.5/24", "10.0.0.1", "ip=10.0.0.5/24,gw=10.0.0.1")""", () => IpConfig_ShouldWriteProxmoxValue(CloudInitAddressMode.Static, "10.0.0.5/24", "10.0.0.1", "ip=10.0.0.5/24,gw=10.0.0.1")),
            ("""IpConfig_ShouldWriteProxmoxValue (CloudInitAddressMode.Static, "10.0.0.5/24", "", "ip=10.0.0.5/24")""", () => IpConfig_ShouldWriteProxmoxValue(CloudInitAddressMode.Static, "10.0.0.5/24", "", "ip=10.0.0.5/24")),
            ("""IpConfig_ShouldWriteProxmoxValue (CloudInitAddressMode.None, "10.0.0.5/24", null, null)""", () => IpConfig_ShouldWriteProxmoxValue(CloudInitAddressMode.None, "10.0.0.5/24", null, null)),
            ("""ParseKey_WhenNotAPublicKey_ShouldBeNull ("")""", () => ParseKey_WhenNotAPublicKey_ShouldBeNull("")),
            ("""ParseKey_WhenNotAPublicKey_ShouldBeNull ("bonjour")""", () => ParseKey_WhenNotAPublicKey_ShouldBeNull("bonjour")),
            ("""ParseKey_WhenNotAPublicKey_ShouldBeNull ("ssh-dss AAAAB3NzaC1kc3M= vieux")""", () => ParseKey_WhenNotAPublicKey_ShouldBeNull("ssh-dss AAAAB3NzaC1kc3M= vieux")),
            ("""ParseKey_WhenNotAPublicKey_ShouldBeNull ("ssh-ed25519 pas-du-base64!")""", () => ParseKey_WhenNotAPublicKey_ShouldBeNull("ssh-ed25519 pas-du-base64!")),
            ("""IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads ("ciuser", true)""", () => IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads("ciuser", true)),
            ("""IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads ("ipconfig3", true)""", () => IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads("ipconfig3", true)),
            ("""IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads ("ipconfig", false)""", () => IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads("ipconfig", false)),
            ("""IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads ("memory", false)""", () => IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads("memory", false)),
            ("""IsCidr_ShouldWantAnAddressAndItsPrefix ("172.21.120.40/24", true)""", () => IsCidr_ShouldWantAnAddressAndItsPrefix("172.21.120.40/24", true)),
            ("""IsCidr_ShouldWantAnAddressAndItsPrefix ("172.21.120.40", false)""", () => IsCidr_ShouldWantAnAddressAndItsPrefix("172.21.120.40", false)),
            ("""IsCidr_ShouldWantAnAddressAndItsPrefix ("172.21.120/24", false)""", () => IsCidr_ShouldWantAnAddressAndItsPrefix("172.21.120/24", false)),
            ("""IsCidr_ShouldWantAnAddressAndItsPrefix ("172.21.120.40/33", false)""", () => IsCidr_ShouldWantAnAddressAndItsPrefix("172.21.120.40/33", false)));

        void Validator_ShouldAcceptAGoodRequestAndNameTheFirstMistake()
        {
            var good = new CloudInitUpdateRequest
            {
                User = "debian", Keys = [InfraKey], Dns = "172.21.3.10, 172.21.3.11", SearchDomain = "example.com",
                Nics = [new CloudInitNicRequest { Key = "net0", Mode = CloudInitAddressMode.Static, Address = "172.21.120.40/24", Gateway = "172.21.120.1" }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.CloudInit(good, windows: false), Is.Null);
                Assert.That(ProxmoxValidator.CloudInit(good with { User = "1abc" }, windows: false), Is.Not.Null, "compte");
                Assert.That(ProxmoxValidator.CloudInit(good with { Keys = ["bonjour"] }, windows: false), Is.Not.Null, "clé");
                Assert.That(ProxmoxValidator.CloudInit(good with { Keys = ["bonjour"] }, windows: true), Is.Null, "Windows : pas de clé SSH");
                Assert.That(ProxmoxValidator.CloudInit(good with { Nics = [good.Nics[0] with { Address = "172.21.120.40" }] }, windows: false), Does.Contain("net0"));
                Assert.That(ProxmoxValidator.CloudInit(good with { Dns = "dns.local" }, windows: false), Is.Not.Null, "DNS");
                Assert.That(ProxmoxValidator.CloudInit(good with { SearchDomain = "mon domaine" }, windows: false), Is.Not.Null, "domaine");
            });
        }

        void MaskSecrets_WhenUserDataOrMetaDataCarriesAPassword_ShouldMaskOnlyThePassword()
        {
            const string user = "#cloud-config\nhostname: web01\nuser: debian\npassword: $5$abc$hashedvalue\nchpasswd:\n  expire: False\nusers:\n  - name: ops\n    passwd: Clair123\n";
            const string meta = "{\"uuid\": \"x\", \"admin_pass\": \"Win\\\"Pass1\", \"hostname\": \"win01\"}";

            var maskedUser = CloudInitRules.MaskSecrets(user);
            var maskedMeta = CloudInitRules.MaskSecrets(meta);

            Assert.Multiple(() =>
            {
                Assert.That(maskedUser, Does.Contain("password: **********\n").And.Contain("    passwd: **********\n"));
                Assert.That(maskedUser, Does.Not.Contain("hashedvalue").And.Not.Contain("Clair123"));
                Assert.That(maskedUser, Does.Contain("hostname: web01\nuser: debian\n").And.Contain("chpasswd:\n  expire: False\n"));
                Assert.That(maskedMeta, Is.EqualTo("{\"uuid\": \"x\", \"admin_pass\": \"**********\", \"hostname\": \"win01\"}"));
            });
        }

        void Changes_ShouldTellAddedKeysAndAddressesButNeverThePassword()
        {
            var changes = CloudInitRules.Changes(
            [
                new CloudInitPendingValue("sshkeys", CloudInitRules.EncodeKeys([InfraKey]), CloudInitRules.EncodeKeys([InfraKey, SupportKey]), false),
                new CloudInitPendingValue("ipconfig0", "ip=172.21.120.12/24,gw=172.21.120.1", "ip=172.21.120.40/24,gw=172.21.120.1", false),
                new CloudInitPendingValue("cipassword", "**********", "secret", false),
                new CloudInitPendingValue("ciuser", "debian", null, false)
            ]);

            Assert.That(changes, Is.EqualTo(new[] { "mot de passe changé", "net0 : 172.21.120.12/24 → 172.21.120.40/24", "+ clé SSH equipe-support" }));
        }

        void WithPasted_WhenAKeyIsPastedButNotAdded_ShouldStillBePosed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.WithPasted([InfraKey], $"  {SupportKey}\n"), Is.EqualTo(new[] { InfraKey, SupportKey }), "clé collée sans « Ajouter »");
                Assert.That(CloudInitRules.WithPasted([InfraKey], InfraKey), Is.EqualTo(new[] { InfraKey }), "pas de doublon");
                Assert.That(CloudInitRules.WithPasted([InfraKey], null), Is.EqualTo(new[] { InfraKey }));
                Assert.That(CloudInitRules.WithPasted([InfraKey], "pas une clé"), Is.EqualTo(new[] { InfraKey }));
            });
        }

        void PastedRefusal_WhenTheFieldHoldsSomethingElse_ShouldSayItAndOtherwiseBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.PastedRefusal("ssh-ed25519 tronquée"), Is.Not.Null, "collée à moitié : le geste attend");
                Assert.That(CloudInitRules.PastedRefusal(SupportKey), Is.Null);
                Assert.That(CloudInitRules.PastedRefusal("  "), Is.Null);
                Assert.That(CloudInitRules.PastedRefusal(null), Is.Null);
            });
        }

        void EncodeKeys_ThenParseKeys_ShouldRoundTripLikeProxmox()
        {
            var stored = CloudInitRules.EncodeKeys([InfraKey, SupportKey, InfraKey]);

            Assert.Multiple(() =>
            {
                Assert.That(stored, Does.Contain("%0A").And.Contain("%20"), "une clé par ligne, encodées comme une adresse");
                Assert.That(CloudInitRules.ParseKeys(stored).Select(k => k.Name), Is.EqualTo(new[] { "equipe-infra", "equipe-support" }), "doublon retiré");
            });
        }

        void State_ShouldSayNoDriveUpToDateOrPending() =>
            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.State(false, []), Is.EqualTo(CloudInitState.NoDrive));
                Assert.That(CloudInitRules.State(true, [new CloudInitPendingValue("ciuser", "debian", null, false)]), Is.EqualTo(CloudInitState.UpToDate));
                Assert.That(CloudInitRules.State(true, [new CloudInitPendingValue("ipconfig0", "ip=dhcp", "ip=10.0.0.5/24", false)]), Is.EqualTo(CloudInitState.Pending));
            });

        void Nameservers_ShouldBeSpaceSeparatedForProxmoxAndCommaSeparatedOnScreen() =>
            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.Nameservers("172.21.3.10, 172.21.3.11"), Is.EqualTo("172.21.3.10 172.21.3.11"));
                Assert.That(CloudInitRules.DisplayNameservers("172.21.3.10 172.21.3.11"), Is.EqualTo("172.21.3.10, 172.21.3.11"));
            });

        void ParseKey_ShouldGiveNameTypeAndSshKeygenFingerprint()
        {
            var key = CloudInitRules.ParseKey(InfraKey);

            Assert.That((key?.Name, key?.Type, key?.Fingerprint), Is.EqualTo(("equipe-infra", "ed25519", "SHA256:ZkAslGjFiUHdGf/WUL8rQvkib4PTvQatUV0OUQSncCA")));
        }

        void ParseIpConfig_ShouldReadModeAddressAndGateway(string? value, CloudInitAddressMode mode, string? address, string? gateway) =>
            Assert.That(CloudInitRules.ParseIpConfig(value), Is.EqualTo((mode, address, gateway)));

        void IpConfig_ShouldWriteProxmoxValue(CloudInitAddressMode mode, string? address, string? gateway, string? expected) =>
            Assert.That(CloudInitRules.IpConfig(mode, address, gateway), Is.EqualTo(expected));

        void ParseKey_WhenNotAPublicKey_ShouldBeNull(string line) => Assert.That(CloudInitRules.ParseKey(line), Is.Null);

        void IsCloudInitKey_ShouldOnlyKeepWhatCloudInitReads(string key, bool expected) => Assert.That(CloudInitRules.IsCloudInitKey(key), Is.EqualTo(expected));

        void IsCidr_ShouldWantAnAddressAndItsPrefix(string text, bool expected) => Assert.That(CloudInitRules.IsCidr(text), Is.EqualTo(expected));
    }
}
