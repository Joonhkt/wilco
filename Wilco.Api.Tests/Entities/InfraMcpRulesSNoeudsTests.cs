using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Sensitive actions on nodes and VM secrets through MCP: hardware of a mapping and cloud-init network cards read from
///     the tool (badly written: refused), omitted values kept; a password never returned, secrets masked, lists cut at the limit.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class InfraMcpRulesSNoeudsTests
{
    private const string Secret = "Mcp-secret-7c1";

    [Test]
    public void ToolArguments_WhenWrittenByAnAgent_ShouldParseOrRefuseAndKeepWhatIsOmitted()
    {
        var current = new CloudInitDto
        {
            User = "debian", PasswordSet = true, Dns = "10.0.0.53", SearchDomain = "lan", Upgrade = true,
            Keys = [new CloudInitKeyDto("ops", "ed25519", "SHA256:x", "ssh-ed25519 AAAA ops")],
            Nics = [new CloudInitNicDto { Key = "net0", Bridge = "vmbr0", Mode = CloudInitAddressMode.Dhcp }, new CloudInitNicDto { Key = "net1", Bridge = "vnet20" }]
        };
        var (kept, _) = InfraMcpRules.CloudInitUpdate(current, null, null, null, null, null, null, null, true, false, null, null);
        var (changed, _) = InfraMcpRules.CloudInitUpdate(current, "root", "", [], ["net1=172.23.20.40/24@172.23.20.1"], null, null, false, false, true, null, null);

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.MappingEntries(["pve1=0000:01:00.0", "pve2=0000:02:00.0=10de:1eb8=14"]).Entries,
                Is.EqualTo(new[]
                {
                    new HardwareMappingEntryDto { Node = "pve1", Path = "0000:01:00.0" },
                    new HardwareMappingEntryDto { Node = "pve2", Path = "0000:02:00.0", VendorDevice = "10de:1eb8", IommuGroup = 14 }
                }));
            Assert.That(InfraMcpRules.MappingEntries(["pve1"]).Error, Does.Contain("« pve1 »"), "sans chemin");
            Assert.That(InfraMcpRules.MappingEntries(["pve1=0000:01:00.0=10de:1eb8=x"]).Error, Is.Not.Null, "groupe IOMMU non numérique");
            Assert.That(kept!.Password, Is.Null, "mot de passe omis : inchangé");
            Assert.That(kept.Keys, Is.EqualTo(new[] { "ssh-ed25519 AAAA ops" }));
            Assert.That((kept.User, kept.Dns, kept.SearchDomain, kept.Upgrade, kept.Nics.Count), Is.EqualTo(("debian", "10.0.0.53", "lan", true, 2)));
            Assert.That((changed!.User, changed.Password, changed.Keys.Count, changed.Upgrade, changed.Reboot), Is.EqualTo(("root", "", 0, false, true)),
                "vide : mot de passe et clés retirés");
            Assert.That(changed.Nics[1], Is.EqualTo(new CloudInitNicRequest
            {
                Key = "net1", Mode = CloudInitAddressMode.Static, Address = "172.23.20.40/24", Gateway = "172.23.20.1"
            }));
            Assert.That(changed.Nics[0].Mode, Is.EqualTo(CloudInitAddressMode.Dhcp), "carte omise : gardée");
            Assert.That(InfraMcpRules.CloudInitUpdate(current, null, null, null, ["net9=dhcp"], null, null, null, true, false, null, null).Error,
                Does.Contain("net9"), "carte absente de la VM");
            Assert.That(InfraMcpRules.CloudInitUpdate(current, null, null, null, ["net0=10.0.0.5"], null, null, null, true, false, null, null).Error,
                Is.Not.Null, "adresse sans préfixe");
        });
    }

    [Test]
    public void SecretsVmAnswers_WhenSecretsOrLongLists_ShouldNeverShowASecretAndCutAtTheLimit()
    {
        var cloudInit = new CloudInitDto { User = "root", PasswordSet = true };
        var dump = new CloudInitDumpDto($"#cloud-config\nuser: root\npassword: {Secret}\nchpasswd:\n  expire: False\n", "version: 1\n",
            $"{{\"admin_pass\": \"{Secret}\"}}");
        var lines = Enumerable.Range(1, 3).Select(i => new LogLineDto
        {
            At = DateTimeOffset.UnixEpoch, SourceId = "pve1", Level = LogLineLevel.Error, Message = $"login failed password={Secret} #{i}"
        }).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.CloudInit("VM 101 web", cloudInit), Does.Contain("mot de passe : défini").And.Not.Contain(Secret));
            Assert.That(InfraMcpRules.CloudInitDump(dump), Does.Not.Contain(Secret).And.Contain("user: root").And.Contain("version: 1"));
            Assert.That(InfraMcpRules.LogLines(lines, 2), Does.Not.Contain(Secret).And.Contain("#2").And.Not.Contain("#3").And.Contain("1 de plus"),
                "secrets masqués, coupé à la limite");
            Assert.That(InfraMcpRules.CloudInitTeamKeys([], 10), Is.EqualTo("Aucun résultat."));
        });
    }
}
