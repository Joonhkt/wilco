using System.Text.Json;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Fake Proxmox: GET /cluster/acme/account/{nom} in the real format, read by "Enable ACME" to compare the directory.</summary>
[TestFixture]
public sealed class FakePveAcmeAccountTests
{
    private static FakePveState State() => new(new FakePveOptions { ClusterName = "pve-test", NodeCount = 3 });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AcmeAccount_WhenTheDefaultAccountIsRead_ShouldGiveItsProductionDirectoryInTheRealFormat", AcmeAccount_WhenTheDefaultAccountIsRead_ShouldGiveItsProductionDirectoryInTheRealFormat),
            ("AcmeAccount_WhenRegisteredOnTheStagingDirectory_ShouldGiveThatDirectoryBack", AcmeAccount_WhenRegisteredOnTheStagingDirectory_ShouldGiveThatDirectoryBack),
            ("AcmeAccount_WhenTheAccountDoesNotExist_ShouldFailLikeProxmox", AcmeAccount_WhenTheAccountDoesNotExist_ShouldFailLikeProxmox));

        void AcmeAccount_WhenTheDefaultAccountIsRead_ShouldGiveItsProductionDirectoryInTheRealFormat()
        {
            var account = JsonSerializer.SerializeToElement(State().AcmeAccount("default"));

            Assert.Multiple(() =>
            {
                Assert.That(NodeParsers.Text(account, "directory"), Is.EqualTo(CertificateRules.AcmeDirectory(staging: false)));
                Assert.That(account.GetProperty("account").ValueKind, Is.EqualTo(JsonValueKind.Object));
                Assert.That(NodeParsers.Text(account, "location"), Does.StartWith("https://"));
                Assert.That(NodeParsers.Text(account, "tos"), Does.StartWith("https://"));
            });
        }

        void AcmeAccount_WhenRegisteredOnTheStagingDirectory_ShouldGiveThatDirectoryBack()
        {
            var state = State();
            state.AddAcmeAccount(new Dictionary<string, string> { ["name"] = "test", ["contact"] = "ops@example.com", ["directory"] = CertificateRules.AcmeDirectory(staging: true) });

            Assert.That(NodeParsers.Text(JsonSerializer.SerializeToElement(state.AcmeAccount("test")), "directory"), Is.EqualTo(CertificateRules.AcmeDirectory(staging: true)));
        }

        void AcmeAccount_WhenTheAccountDoesNotExist_ShouldFailLikeProxmox()
        {
            Assert.That(() => State().AcmeAccount("missing"), Throws.TypeOf<FakePveException>().With.Message.Contains("does not exist"));
        }
    }
}
