using System.Globalization;
using Entities.Localization;

namespace Wilco.Api.Tests.Entities;

/// <summary>Plurals and zero across the whole application: "1 VM", "0 VM", never "1 VMs".</summary>
[TestFixture]
public sealed class CountAgreementTests
{
    private CultureInfo _Previous = CultureInfo.InvariantCulture;

    [SetUp]
    public void SetUp() => _Previous = CultureInfo.CurrentUICulture;

    [TearDown]
    public void TearDown() => CultureInfo.CurrentUICulture = _Previous;

    [TestCase("Update 1 VMs", "Update 1 VM")]
    [TestCase("Update 0 VMs", "Update 0 VMs")]
    [TestCase("Update 11 VMs", "Update 11 VMs")]
    [TestCase("Update 2 VMs", "Update 2 VMs")]
    [TestCase("1 entries on 3 nodes", "1 entry on 3 nodes")]
    [TestCase("v1.1 VMs", "v1.1 VMs")]
    public void AgreeWithCount_WhenEnglish_ShouldKeepOneSingularAndZeroPlural(string text, string expected)
    {
        CultureInfo.CurrentUICulture = new CultureInfo("en");

        Assert.That(Text.AgreeWithCount(text), Is.EqualTo(expected));
    }

    [TestCase("1 sauvegardes", "1 sauvegarde")]
    [TestCase("0 tâches en cours", "0 tâche en cours")]
    [TestCase("2 nœuds", "2 nœuds")]
    [TestCase("10 disques", "10 disques")]
    [TestCase("1,5 jetons", "1,5 jetons")]
    [TestCase("3 VM", "3 VM")]
    public void AgreeWithCount_WhenFrench_ShouldPutZeroAndOneInTheSingular(string text, string expected)
    {
        CultureInfo.CurrentUICulture = new CultureInfo("fr");

        Assert.That(Text.AgreeWithCount(text), Is.EqualTo(expected));
    }

    [Test]
    public void T_WhenEnglishAndCountIsOne_ShouldNotWritePluralVms()
    {
        CultureInfo.CurrentUICulture = new CultureInfo("en");

        Assert.That(Text.T("Mettre à jour {0} VM", 1), Is.EqualTo("Update 1 VM"));
    }

    [Test]
    public void T_WhenEnglishAndOneMonth_ShouldWriteMonthInTheSingular()
    {
        CultureInfo.CurrentUICulture = new CultureInfo("en");

        Assert.Multiple(() =>
        {
            Assert.That(Text.T("{0} mois", 1), Is.EqualTo("1 month"));
            Assert.That(Text.T("{0} mois", 3), Is.EqualTo("3 months"));
        });
    }

    [Test]
    public void T_WhenFrenchAndOneMonth_ShouldKeepMois()
    {
        CultureInfo.CurrentUICulture = new CultureInfo("fr");

        Assert.That(Text.T("{0} mois", 1), Is.EqualTo("1 mois"));
    }
}
