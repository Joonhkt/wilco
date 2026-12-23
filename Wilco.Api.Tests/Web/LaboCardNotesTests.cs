extern alias WilcoWeb;

using Entities.Models;
using LaboUi = WilcoWeb::Wilco.Pages.Labo.LaboUi;

namespace Wilco.Api.Tests.Web;

[TestFixture]
public sealed class LaboCardNotesTests
{
    private static LaboEnvironmentDto Env(string? sshUser) => new() { Id = "e1", Name = "n", Vms = [new LaboVmDto { VmId = 100, Name = "vm", SshUser = sshUser }] };

    [Test]
    public void HasNoKey_WhenALinuxVmHasNeitherMyKeysNorTeamKeys_ShouldBeTrue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LaboUi.HasNoKey(Env("root"), new AccueilLaboDto()), Is.True);
            Assert.That(LaboUi.HasNoKey(Env("root"), new AccueilLaboDto { TeamKeys = ["equipe"] }), Is.False);
            Assert.That(LaboUi.HasNoKey(Env("root"), new AccueilLaboDto { MyKeys = [new LaboSshKeyDto { Name = "k" }] }), Is.False);
            Assert.That(LaboUi.HasNoKey(Env(null), new AccueilLaboDto()), Is.False, "VM Windows : pas de clé SSH à poser");
        });
    }

    [Test]
    public void AdminCapNote_WhenAnAdminHasNoCap_ShouldSayItAndStaySilentOtherwise()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LaboUi.AdminCapNote(true, null), Is.Not.Empty);
            Assert.That(LaboUi.AdminCapNote(true, 90), Is.Empty);
            Assert.That(LaboUi.AdminCapNote(false, null), Is.Empty);
        });
    }

    [Test]
    public void CapReachedReason_WhenTheProfileMaximumIsReached_ShouldSayItAndOtherwiseStaySilent()
    {
        var now = DateTimeOffset.UtcNow;
        var atCap = new LaboEnvironmentDto { Id = "e1", Name = "n", CreatedAt = now.AddDays(-60), ExpiresAt = now.AddDays(1) };
        var young = new LaboEnvironmentDto { Id = "e2", Name = "n", CreatedAt = now.AddDays(-10), ExpiresAt = now.AddDays(1) };

        Assert.Multiple(() =>
        {
            Assert.That(LaboUi.CapReachedReason(atCap, 60, now), Does.Contain("60"), "plafond atteint : la raison, pas de bouton");
            Assert.That(LaboUi.CapReachedReason(young, 60, now), Is.Null);
            Assert.That(LaboUi.CapReachedReason(atCap, null, now), Is.Null, "admin sans plafond : toujours offert");
        });
    }
}
