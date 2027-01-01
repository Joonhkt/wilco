using System.Net;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Portail;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Portail;

/// <summary>On a storage shared by several datacenters, the VM number does not prove whose backup it is: only the uuid does.</summary>
[TestFixture]
public sealed class OriginesSauvegardesTests
{
    private const string Volume = "nas:backup/vzdump-qemu-101-2026_11_03-02_14_00.vma.zst";
    private const string Uuid = "11111111-2222-4333-8444-555555555555";

    [TestCase(true, "99999999-2222-4333-8444-555555555555", true)]
    [TestCase(false, Uuid, true)]
    [TestCase(false, "99999999-2222-4333-8444-555555555555", false)]
    [TestCase(false, null, false)]
    public async Task EstSienneAsync_WhenTheStorageMayBeShared_ShouldAskForTheProof(bool seul, string? uuidArchive, bool attendu)
    {
        var (origines, contexte) = Creer(seul, uuidArchive);

        Assert.That(await origines.EstSienneAsync(contexte, Volume, CancellationToken.None), Is.EqualTo(attendu));
    }

    [TestCase(Uuid, false)]
    [TestCase("99999999-2222-4333-8444-555555555555", true)]
    public async Task NonProuveesAsync_WhenTheStorageIsShared_ShouldNameTheBackupsOfAnother(string uuidArchive, bool cachee)
    {
        var (origines, contexte) = Creer(false, uuidArchive);

        var cachees = await origines.NonProuveesAsync(contexte.Datacenter, [contexte.Guest],
            [new BackupCopyDto("dc1", 101, DateTimeOffset.UtcNow, 1L << 30, "nas", Volume)], CancellationToken.None);

        Assert.That(cachees, Is.EquivalentTo(cachee ? new[] { Volume } : []));
    }

    private static (OriginesSauvegardes Origines, GuestContext Contexte) Creer(bool seul, string? uuidArchive)
    {
        var datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
        var reglages = Substitute.For<ISettingsService>();
        reglages.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        reglages.GetInteger(PortailSettings.CreationMinutes).Returns(30);
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Noeud(uuidArchive));
        var usine = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, reglages), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), reglages, TimeProvider.System, NullLoggerFactory.Instance);
        var ecrivains = Substitute.For<IPbsWriterService>();
        ecrivains.BackupStorageSharingAsync(Arg.Any<DatacenterRecord>(), "nas", Arg.Any<CancellationToken>(), Arg.Any<bool>()).Returns(new StorageSharing(!seul, []));
        return (new OriginesSauvegardes(ecrivains, usine, reglages, TimeProvider.System, NullLogger<OriginesSauvegardes>.Instance), new GuestContext(datacenter,
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "Prod 1", VmId = 101, Name = "web-01", Node = "pve-1", Status = GuestStatuses.Running, Type = GuestType.Qemu, Pool = "alpha" }));
    }

    /// <summary>The configuration of the VM, and the one kept in the archive (null: unreadable).</summary>
    private sealed class Noeud(string? uuidArchive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var archive = request.RequestUri!.AbsolutePath.EndsWith("/vzdump/extractconfig", StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(archive && uuidArchive is null ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(archive
                    ? $"{{\"data\":\"name: web-01\\nsmbios1: uuid={uuidArchive}\\n\"}}"
                    : $"{{\"data\":{{\"name\":\"web-01\",\"smbios1\":\"uuid={Uuid}\"}}}}")
            });
        }
    }
}
