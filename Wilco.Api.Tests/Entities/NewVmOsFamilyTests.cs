using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Choice of system when creating a VM from an ISO: OS type, disk, network card and agent of each family.</summary>
[TestFixture]
public sealed class NewVmOsFamilyTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Hardware_WhenNoFamilyIsChosen_ShouldFollowTheIsoNameAsBefore", Hardware_WhenNoFamilyIsChosen_ShouldFollowTheIsoNameAsBefore),
            ("Hardware_WhenBsd_ShouldUseOtherWithVirtioAndNoAgent", Hardware_WhenBsd_ShouldUseOtherWithVirtioAndNoAgent),
            ("Hardware_WhenSolarisOrOther_ShouldUseSataAndE1000WithoutAgent", Hardware_WhenSolarisOrOther_ShouldUseSataAndE1000WithoutAgent),
            ("Hardware_WhenWindowsIsChosenOnAnIsoNamedLikeLinux_ShouldGiveWindows", Hardware_WhenWindowsIsChosenOnAnIsoNamedLikeLinux_ShouldGiveWindows),
            ("Hardware_WhenLinuxIsChosenOnAWindowsNamedIso_ShouldGiveLinux", Hardware_WhenLinuxIsChosenOnAWindowsNamedIso_ShouldGiveLinux),
            ("CreateValues_WhenFamilyHasNoAgent_ShouldNotTurnTheAgentOn", CreateValues_WhenFamilyHasNoAgent_ShouldNotTurnTheAgentOn),
            ("FamilyRefusal_WhenTheValueIsUnknown_ShouldRefuse", FamilyRefusal_WhenTheValueIsUnknown_ShouldRefuse));

        static Dictionary<string, string?> Values(NewVmHardware hardware) =>
            NewVmRules.CreateValues(300, "bsd-01", 2, 4, "ceph-vm", 20, "local:iso/x.iso", "vnet20", hardware, DiskOptions.Default(true));

        void Hardware_WhenNoFamilyIsChosen_ShouldFollowTheIsoNameAsBefore()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.Hardware("debian.iso", null), Is.EqualTo(new NewVmHardware("l26", "scsi0", "virtio", null)));
                Assert.That(NewVmRules.Hardware("fr_windows_server_2022.iso", null), Is.EqualTo(new NewVmHardware("win11", "sata0", "e1000", null)));
                Assert.That(NewVmRules.FamilyOf("freebsd-14.iso"), Is.EqualTo(NewVmOsFamily.Linux), "le nom seul ne dit jamais BSD");
            });
        }

        void Hardware_WhenBsd_ShouldUseOtherWithVirtioAndNoAgent() =>
            Assert.That(NewVmRules.Hardware("FreeBSD-14.1-amd64-disc1.iso", null, NewVmOsFamily.Bsd), Is.EqualTo(new NewVmHardware("other", "scsi0", "virtio", null, Agent: false)));

        void Hardware_WhenSolarisOrOther_ShouldUseSataAndE1000WithoutAgent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.Hardware("sol-11.iso", null, NewVmOsFamily.Solaris), Is.EqualTo(new NewVmHardware("solaris", "sata0", "e1000", null, Agent: false)));
                Assert.That(NewVmRules.Hardware("haiku.iso", null, NewVmOsFamily.Other), Is.EqualTo(new NewVmHardware("other", "sata0", "e1000", null, Agent: false)));
            });
        }

        void Hardware_WhenWindowsIsChosenOnAnIsoNamedLikeLinux_ShouldGiveWindows() =>
            Assert.That(NewVmRules.Hardware("custom.iso", "local:iso/virtio-win.iso", NewVmOsFamily.Windows), Is.EqualTo(new NewVmHardware("win11", "scsi0", "virtio", "local:iso/virtio-win.iso")));

        void Hardware_WhenLinuxIsChosenOnAWindowsNamedIso_ShouldGiveLinux() =>
            Assert.That(NewVmRules.Hardware("windows-tools.iso", null, NewVmOsFamily.Linux), Is.EqualTo(new NewVmHardware("l26", "scsi0", "virtio", null)));

        void CreateValues_WhenFamilyHasNoAgent_ShouldNotTurnTheAgentOn()
        {
            var bsd = Values(NewVmRules.Hardware("a.iso", null, NewVmOsFamily.Bsd));
            var linux = Values(NewVmRules.Hardware("a.iso", null, NewVmOsFamily.Linux));
            Assert.Multiple(() =>
            {
                Assert.That(bsd["agent"], Is.EqualTo("0"));
                Assert.That(bsd["ostype"], Is.EqualTo("other"));
                Assert.That(bsd["boot"], Is.EqualTo("order=scsi0;ide2"));
                Assert.That(linux["agent"], Is.EqualTo("1"));
            });
        }

        void FamilyRefusal_WhenTheValueIsUnknown_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.FamilyRefusal(null), Is.Null);
                Assert.That(NewVmRules.FamilyRefusal(NewVmOsFamily.Solaris), Is.Null);
                Assert.That(NewVmRules.FamilyRefusal((NewVmOsFamily)42), Is.EqualTo(Messages.NewVm_Error_OsFamily));
            });
        }
    }
}
