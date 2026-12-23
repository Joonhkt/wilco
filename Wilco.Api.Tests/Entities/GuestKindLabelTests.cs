using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestKindLabelTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Of_WhenGuestType_ShouldGiveShortLabel (GuestType.Lxc, "LXC")""", () => Of_WhenGuestType_ShouldGiveShortLabel(GuestType.Lxc, "LXC")),
            ("""Of_WhenGuestType_ShouldGiveShortLabel (GuestType.Qemu, "VM")""", () => Of_WhenGuestType_ShouldGiveShortLabel(GuestType.Qemu, "VM")),
            ("""Of_WhenContainerFlag_ShouldGiveShortLabel (true, "LXC")""", () => Of_WhenContainerFlag_ShouldGiveShortLabel(true, "LXC")),
            ("""Of_WhenContainerFlag_ShouldGiveShortLabel (false, "VM")""", () => Of_WhenContainerFlag_ShouldGiveShortLabel(false, "VM")));

        void Of_WhenGuestType_ShouldGiveShortLabel(GuestType type, string expected) =>
            Assert.That(GuestKindLabel.Of(type), Is.EqualTo(expected));

        void Of_WhenContainerFlag_ShouldGiveShortLabel(bool isContainer, string expected) =>
            Assert.That(GuestKindLabel.Of(isContainer), Is.EqualTo(expected));
    }
}
