using Wilco.Api.Tunnel;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Command of the "Add a production" wizard: one line to copy onto the VM, without any core secret.</summary>
[TestFixture]
public sealed class CommandeEnrolementTests
{
    [Test]
    public void Construire_WhenGivenImageTokenAndFingerprint_ShouldPinTheAuthorityAndMountTheVmFolder()
    {
        var commande = CommandeEnrolement.Construire("reg.example/wilco-connecteur:1.0.0", "https://wilco.example:8443", "JETON", "AA:BB");

        Assert.That(commande, Is.EqualTo("docker run --rm -v /etc/wilco-connecteur:/etc/wilco-connecteur reg.example/wilco-connecteur:1.0.0 enroler --coeur https://wilco.example:8443 --jeton JETON --empreinte-ac AA:BB"));
    }

    [TestCase(1, 0, 3, "wilco-connecteur:1.0.3")]
    [TestCase(1, 2, 0, "wilco-connecteur:1.2.0")]
    public void ImageParDefaut_WhenGivenAVersion_ShouldTagTheImageWithIt(int majeur, int mineur, int build, string attendu) =>
        Assert.That(CommandeEnrolement.ImageParDefaut(new Version(majeur, mineur, build, 0)), Is.EqualTo(attendu));

    [Test]
    public void ImageParDefaut_WhenVersionIsUnknown_ShouldFallBackToLatest() =>
        Assert.That(CommandeEnrolement.ImageParDefaut(null), Is.EqualTo("wilco-connecteur:latest"));

    private const string Coeur = "https://wilco.example:8443";
    private const string Jeton = "JETON-secret_1";
    private const string Empreinte = "AA:BB";

    [Test]
    public void ConstruireLxc_WhenScriptUrlIsSet_ShouldRunTheHelperOnTheNodeWithTheThreeArguments()
    {
        var commande = CommandeEnrolement.ConstruireLxc("https://github.com/o/wilco/releases/download/v1.0.0/wilco-connecteur-lxc.sh", Coeur, Jeton, Empreinte);

        Assert.That(commande, Is.EqualTo("bash -c \"$(curl -fsSL https://github.com/o/wilco/releases/download/v1.0.0/wilco-connecteur-lxc.sh)\" -- "
                                         + "--coeur https://wilco.example:8443 --jeton JETON-secret_1 --empreinte-ac AA:BB"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void ConstruireLxc_WhenScriptUrlIsEmpty_ShouldFallBackToPctExecInACreatedContainer(string? script) =>
        Assert.That(CommandeEnrolement.ConstruireLxc(script, Coeur, Jeton, Empreinte),
            Is.EqualTo("pct exec <CTID> -- wilco-connecteur enroler --coeur https://wilco.example:8443 --jeton JETON-secret_1 --empreinte-ac AA:BB"));

    [TestCase("http://example.com/script.sh")]
    [TestCase("https://example.com/s.sh;reboot")]
    [TestCase("https://example.com/$(id).sh")]
    [TestCase("https://example.com/s.sh\" && rm -rf / #")]
    [TestCase("https://user:secret@example.com/s.sh")]
    [TestCase("https://example.com/it's.sh")]
    [TestCase("ftp://example.com/s.sh")]
    public void ConstruireLxc_WhenScriptUrlIsNotPlainHttps_ShouldIgnoreItAndUsePctExec(string script) =>
        Assert.That(CommandeEnrolement.ConstruireLxc(script, Coeur, Jeton, Empreinte), Does.StartWith("pct exec <CTID> -- wilco-connecteur enroler "));

    [Test]
    public void ConstruireLxc_WhenBuilt_ShouldCarryOnlyCoreTokenAndFingerprint()
    {
        var avecScript = CommandeEnrolement.ConstruireLxc("https://example.com/wilco-connecteur-lxc.sh", Coeur, Jeton, Empreinte);
        var sansScript = CommandeEnrolement.ConstruireLxc("", Coeur, Jeton, Empreinte);

        foreach (var commande in new[] { avecScript, sansScript, CommandeEnrolement.Construire("img", Coeur, Jeton, Empreinte) })
        {
            var options = commande.Split(' ').Where(m => m.StartsWith("--", StringComparison.Ordinal) && m.Length > 2 && m != "--rm").ToList();
            Assert.That(options, Is.EqualTo(new[] { "--coeur", "--jeton", "--empreinte-ac" }), commande);
            Assert.That(commande, Does.Contain(Coeur).And.Contain(Jeton).And.Contain(Empreinte));
        }
    }

    [Test]
    public void ConstruireLxc_WhenScriptUrlHasQueryParameters_ShouldQuoteItForTheShell() =>
        Assert.That(CommandeEnrolement.ConstruireLxc("https://example.com/s.sh?a=1&b=2", Coeur, Jeton, Empreinte),
            Does.StartWith("bash -c \"$(curl -fsSL 'https://example.com/s.sh?a=1&b=2')\" -- --coeur "));
}
