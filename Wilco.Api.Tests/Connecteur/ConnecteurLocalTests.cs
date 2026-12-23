using Wilco.Connecteur;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Reads and delays of orders received through the tunnel.</summary>
[TestFixture]
public sealed class ConnecteurLocalTests
{
    [Test]
    public void LireAsync_WhenAccessQueryFieldOutsideList_ShouldRefuse() =>
        Assert.That(ConnecteurLocal.LectureAutorisee(new Lecture("access/users", [new ChampFormulaire("enabled", "1")])), Is.False);

    [Test]
    public void LireAsync_WhenAccessQueryFieldInList_ShouldAccept() =>
        Assert.That(ConnecteurLocal.LectureAutorisee(new Lecture("access/permissions", [new ChampFormulaire("path", "/vms/100")])), Is.True);

    [Test]
    public void LireAsync_WhenPlainReadWithQuery_ShouldAccept() =>
        Assert.That(ConnecteurLocal.LectureAutorisee(new Lecture("cluster/resources", [new ChampFormulaire("type", "vm")])), Is.True);

    [Test]
    public void LireAsync_WhenDelaiOverAnHour_ShouldClampToAnHour() =>
        Assert.That(ConnecteurLocal.Delai(int.MaxValue, 30), Is.EqualTo(TimeSpan.FromHours(1)));

    [TestCase(null, 30L, 30)]
    [TestCase(0, 30L, 1)]
    [TestCase(-5, 30L, 1)]
    [TestCase(120, 30L, 120)]
    [TestCase(null, 99999L, 3600)]
    public void Delai_WhenComputed_ShouldStayBetweenOneSecondAndAnHour(int? demande, long reglage, int attendu) =>
        Assert.That(ConnecteurLocal.Delai(demande, reglage), Is.EqualTo(TimeSpan.FromSeconds(attendu)));

    [TestCase(true, true)]
    [TestCase(false, false)]
    public void Options_WhenRemoteOrInApp_ShouldWidenStartupGuardOnlyForRemote(bool distant, bool attendu) =>
        Assert.That(ConnecteurLocal.Options(Substitute.For<IConnecteurSettings>(), distant).GardeDemarrageAvecDecalage, Is.EqualTo(attendu));

    [Test]
    public void Delai_WhenAnUploadAsksMoreThanAnHour_ShouldHonourItUpToTheIsoSettingMaximum() =>
        Assert.Multiple(() =>
        {
            Assert.That(ConnecteurLocal.Delai(7200, 30, envoi: true), Is.EqualTo(TimeSpan.FromHours(2)));
            Assert.That(ConnecteurLocal.Delai(int.MaxValue, 30, envoi: true), Is.EqualTo(TimeSpan.FromMinutes(600)));
            Assert.That(ConnecteurLocal.Delai(7200, 30), Is.EqualTo(TimeSpan.FromHours(1)), "les autres écritures restent bornées à 1 h");
        });

    [TestCase("dc1|200", "dc1|100", true)]
    [TestCase("dc1|100", "dc1|200", false)]
    [TestCase("dc1|100", "dc1|100", false)]
    [TestCase("dc2|200", "dc1|100", false)]
    [TestCase("dc1|x", "dc1|100", false)]
    public void PlusRecente_WhenAnOlderRecordComesAfterANewerOne_ShouldKeepTheNewerConnection(string connue, string donnee, bool attendu) =>
        Assert.That(ConnecteurLocal.PlusRecente(connue, donnee), Is.EqualTo(attendu));
}
