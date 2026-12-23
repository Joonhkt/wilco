extern alias WilcoWeb;

using System.Globalization;
using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Tests.Support;
using Entities.Resources;
using WebPageRoles = WilcoWeb::Wilco.Services.PageRoles;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>Reads that expose a secret or a powerful action: reserved to their own function (run a command in a VM).</summary>
[TestFixture]
public sealed class SensitiveReadsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DumpAsync_WhenTheGeneratedCloudInitIsRead_ShouldRequireTheVmConfigFunction", DumpAsync_WhenTheGeneratedCloudInitIsRead_ShouldRequireTheVmConfigFunction),
            ("GuestCommandController_WhenACommandIsRun_ShouldRequireItsOwnFunction", GuestCommandController_WhenACommandIsRun_ShouldRequireItsOwnFunction),
            ("ConnectivityViewer_WhenOnlyTheLaboRight_ShouldGiveTheStateWithoutNamePingNorNodes", ConnectivityViewer_WhenOnlyTheLaboRight_ShouldGiveTheStateWithoutNamePingNorNodes),
            ("FunctionGuard_WhenTheTargetIsOutOfScope_ShouldAnswerExactlyLikeAMissingOne", FunctionGuard_WhenTheTargetIsOutOfScope_ShouldAnswerExactlyLikeAMissingOne),
            ("PageRoles_WhenRedirectedToTheDeniedPage_ShouldNameTheRolesOfTheRefusedPage", PageRoles_WhenRedirectedToTheDeniedPage_ShouldNameTheRolesOfTheRefusedPage),
            ("HidesLiveGuest_WhenTheNumberCarriesAVmOutOfScope_ShouldAnswerLikeANumberNeverSeen", HidesLiveGuest_WhenTheNumberCarriesAVmOutOfScope_ShouldAnswerLikeANumberNeverSeen));

        void DumpAsync_WhenTheGeneratedCloudInitIsRead_ShouldRequireTheVmConfigFunction()
        {
            var action = typeof(CloudInitController).GetMethod(nameof(CloudInitController.DumpAsync))!;

            Assert.Multiple(() =>
            {
                Assert.That(action.GetCustomAttribute<FunctionAttribute>()!.Function, Is.EqualTo(Capabilities.VmConfig));
                Assert.That(action.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(UserRoles.ConfigureVm));
            });
        }

        void GuestCommandController_WhenACommandIsRun_ShouldRequireItsOwnFunction()
        {
            Assert.Multiple(() =>
            {
                Assert.That(typeof(GuestCommandController).GetCustomAttribute<FunctionAttribute>()!.Function, Is.EqualTo(Capabilities.VmCommand));
                Assert.That(UserRoles.GuestCommand.Split(','), Does.Not.Contain(UserRoles.Of(Capabilities.VmConsole)), "la console ne donne pas la commande");
            });
        }

        // A Lab-only account sees the state of the lab's datacenter, without its name, ping or nodes; a right on this datacenter gives them back.
        void ConnectivityViewer_WhenOnlyTheLaboRight_ShouldGiveTheStateWithoutNamePingNorNodes()
        {
            var labo = Substitute.For<ILaboService>();
            labo.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new LaboSettingsDto { DatacenterId = "dc-labo" });

            ConnectivityViewer ViewerOf(params AccessGrant[] grants)
            {
                var access = Substitute.For<IAccessContext>();
                access.Current.Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = grants });
                access.Scope(Arg.Any<string>()).Returns(AccessScope.Nothing);
                access.Allows(Capabilities.LaboUse, ScopeType.Labo).Returns(grants.Any(g => g.Capability == Capabilities.LaboUse));
                return ConnectivityController.ViewerAsync(access, labo, CancellationToken.None).GetAwaiter().GetResult();
            }

            var laboOnly = ViewerOf(new AccessGrant(Capabilities.LaboUse, ScopeType.Labo, null, null));
            var infra = ViewerOf(new AccessGrant(Capabilities.LaboUse, ScopeType.Labo, null, null),
                new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc-labo", null));
            var full = new InfraStatusDto
            {
                Id = "dc-labo", Name = "Datacenter A", State = InfraState.Up, LatencyMs = 12, NodesOnline = 3, NodesTotal = 3, NodesOffline = ["pve2"],
                ClusterName = "dc-a", Version = "8.4.1", Issues = [new ConnectivityIssueDto { Text = "x" }]
            };
            var reduced = ConnectivityRules.StateOnly(full);

            Assert.Multiple(() =>
            {
                Assert.That(laboOnly.Datacenters, Does.Contain("dc-labo"));
                Assert.That(laboOnly.LaboOnly, Does.Contain("dc-labo"), "Labo seul : état seul");
                Assert.That(infra.LaboOnly, Is.Empty, "droit sur le datacenter : détail rendu");
                Assert.That(reduced, Has.Property(nameof(InfraStatusDto.StateOnly)).True.And.Property(nameof(InfraStatusDto.State)).EqualTo(InfraState.Up));
                Assert.That(reduced.Name, Is.Not.EqualTo("Datacenter A"));
                Assert.That(new object?[] { reduced.LatencyMs, reduced.ClusterName, reduced.Version }, Is.All.Null);
                Assert.That(reduced.NodesTotal + reduced.NodesOnline + reduced.NodesOffline.Count + reduced.Issues.Count, Is.Zero);
            });
        }

        // A VM or datacenter outside one's rights answers as if it did not exist: same 404, same code, same text as the inventory
        // returns for an unknown number or datacenter (nothing gives away its existence); 403 remains for what the person already sees.
        void FunctionGuard_WhenTheTargetIsOutOfScope_ShouldAnswerExactlyLikeAMissingOne()
        {
            var datacenter = TestData.Datacenter();
            var access = Substitute.For<IAccessContext>();
            access.Current.Returns(new EffectiveAccessDto
            {
                PrincipalId = "u1",
                Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "dc1/acme", null), new AccessGrant(Capabilities.VmPower, ScopeType.Pool, "dc1/acme", null)]
            });
            var inventory = Substitute.For<IInventoryService>();
            inventory.FindGuestAsync("dc1", 200, Arg.Any<CancellationToken>()).Returns(new GuestContext(datacenter,
                new GuestSummary { VmId = 200, Name = "secret", Node = "pve1", Pool = "other", DatacenterId = "dc1", DatacenterName = datacenter.Name }));
            var guard = new FunctionGuard(access, inventory, Substitute.For<IAuditService>(), Substitute.For<ICurrentUserAccessor>(),
                Substitute.For<IPbsScope>(), Substitute.For<Wilco.Api.Data.IPbsServerRepository>());
            var power = new FunctionAttribute(Capabilities.VmPower) { Check = FunctionCheck.Guest };

            ApiException Refusal(string dc, string vmId)
            {
                try
                {
                    guard.CheckAsync(power, name => name == "vmId" ? vmId : dc, "POST test", CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (ApiException ex)
                {
                    return ex;
                }

                throw new AssertionException($"{dc}/{vmId} : aucun refus");
            }

            var hiddenVm = Refusal("dc1", "200");
            var hiddenDatacenter = Refusal("dc-autre", "200");

            Assert.Multiple(() =>
            {
                Assert.That((hiddenVm.StatusCode, hiddenVm.Code), Is.EqualTo((Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound, ApiErrorCodes.NotFound)));
                Assert.That(hiddenVm.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, 200, datacenter.Name)));
                Assert.That(hiddenVm.Message, Does.Not.Contain("secret").And.Not.Contain("other"));
                Assert.That((hiddenDatacenter.StatusCode, hiddenDatacenter.Code), Is.EqualTo((Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound, ApiErrorCodes.NotFound)));
                Assert.That(hiddenDatacenter.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, "dc-autre")));
            });
        }

        // In Local mode, /no-access?ReturnUrl=/audit names the right of the refused page; an unknown or external address, nothing.
        void PageRoles_WhenRedirectedToTheDeniedPage_ShouldNameTheRolesOfTheRefusedPage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WebPageRoles.ForPath("/audit?action=x"), Is.EqualTo(UserRoles.ReadAudit));
                Assert.That(WebPageRoles.ForPath("/datacenters/labo/nodes/pve1"), Is.EqualTo(UserRoles.ReadInventory));
                Assert.That(WebPageRoles.ForPath("/nulle-part/ici"), Is.Null);
                Assert.That(WebPageRoles.ForPath("https://ailleurs.example/audit"), Is.Null);
                Assert.That(WebPageRoles.ForPath("//ailleurs.example/audit"), Is.Null);
            });
        }

        // The page of a VM outside one's rights shows the "No VM no. N" box exactly as for a nonexistent VM: for that number,
        // deletion and timeline answer as for a number never seen; a free number or a visible VM keep their history.
        void HidesLiveGuest_WhenTheNumberCarriesAVmOutOfScope_ShouldAnswerLikeANumberNeverSeen()
        {
            var datacenter = TestData.Datacenter();
            var access = Substitute.For<IAccessContext>();
            access.Current.Returns(new EffectiveAccessDto
            {
                PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "dc1/acme", null)]
            });
            var inventory = Substitute.For<IInventoryService>();
            GuestContext Live(int vmId, string pool) => new(datacenter, new GuestSummary { VmId = vmId, Name = "vm", Node = "pve1", Pool = pool, DatacenterId = "dc1", DatacenterName = datacenter.Name });
            inventory.FindGuestAsync("dc1", 200, Arg.Any<CancellationToken>()).Returns(Live(200, "other"));
            inventory.FindGuestAsync("dc1", 201, Arg.Any<CancellationToken>()).Returns(Live(201, "acme"));
            inventory.FindGuestAsync("dc1", 999, Arg.Any<CancellationToken>())
                .Returns<GuestContext>(_ => throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, 999, datacenter.Name)));
            bool Hides(int vmId) => AuditController.HidesLiveGuestAsync(inventory, access, "dc1", vmId, CancellationToken.None).GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(Hides(200), Is.True, "VM hors droits : comme un n° jamais vu");
                Assert.That(Hides(999), Is.False, "n° libre (VM supprimée) : son histoire");
                Assert.That(Hides(201), Is.False, "VM vue : son histoire");
            });
        }
    }
}
