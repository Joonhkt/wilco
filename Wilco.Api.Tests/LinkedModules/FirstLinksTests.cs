using System.Diagnostics;
using System.Text.Json;
using Wilco.Api.LinkedModules;
using Wilco.Api.Tunnel;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>When the folders of the modules installed with wilco are read, and what is read there.</summary>
[TestFixture]
public sealed class FirstLinksTests
{
    private string _Folder = "";

    [SetUp]
    public void SetUp() => _Folder = Directory.CreateTempSubdirectory("wilco-first-links").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Folder, recursive: true);

    [Test]
    public void Open_ShouldOpenOnceInTheLifeOfAnInstallationForOneHour()
    {
        var path = Path.Combine(_Folder, FirstLinks.MarkFile);
        var now = ModuleHouse.Start;
        Assert.That(FirstLinks.Open(path, isNew: false, now), Is.Null, "a module was already there");
        Assert.That(FirstLinks.Open(path, isNew: true, now), Is.Not.Null);

        // A restart within the hour, whatever the list says.
        var later = now.AddMinutes(59);
        var mark = FirstLinks.Open(path, isNew: false, later)!;
        mark.Used.Add("pbs");
        mark.Refused.Add("pbs");
        FirstLinks.Save(path, mark);
        Assert.That(File.ReadAllText(path), Does.EndWith("\"used\":[\"pbs\"],\"refused\":[\"pbs\"]}"));
        Assert.That(FirstLinks.Open(path, isNew: false, later)!.Used, Is.EqualTo(new[] { "pbs" }));

        // The list is empty again: another database, or every module removed.
        Assert.That(FirstLinks.Open(path, isNew: true, now + FirstLinks.OpenFor), Is.Null);
        File.WriteAllText(path, "");
        Assert.That(FirstLinks.Open(path, isNew: true, now), Is.Null, "what the restore of a backup leaves");
    }

    [Test]
    public void Read_WhenNotAPlainFileOfTheExpectedShape_ShouldRefuseIt()
    {
        const string Good = """{"request":"a","declaration":"b"}""";
        var path = Path.Combine(_Folder, FirstLinks.RequestFile);
        var other = Path.Combine(_Folder, "other");
        Assert.That(FirstLinks.Read(path), Is.Null, "nothing yet");

        File.WriteAllText(other, Good);
        File.CreateSymbolicLink(path, other);
        Assert.Throws<IOException>(() => FirstLinks.Read(path), "a link");
        File.Delete(path);
        using (var made = Process.Start("mkfifo", path))
            made.WaitForExit();
        Assert.That(() => Task.Run(() => FirstLinks.Read(path)).WaitAsync(TimeSpan.FromSeconds(10)), Throws.InstanceOf<IOException>(), "a pipe is not waited for");
        File.Delete(path);

        File.Move(other, path);
        Assert.That(FirstLinks.Read(path), Is.EqualTo(new FirstLinks.Asked("a", "b")));
        File.WriteAllText(path, """{"request":"a"}""");
        Assert.That(FirstLinks.Read(path), Is.EqualTo(new FirstLinks.Asked("a")), "a connector has no declaration");
        foreach (var bad in new[] { """{"request":"a","declaration":"b","more":1}""", """{"declaration":"b"}""", """{"request":null}""" })
        {
            File.WriteAllText(path, bad);
            Assert.Throws<JsonException>(() => FirstLinks.Read(path), bad);
        }

        File.WriteAllText(path, Good + new string(' ', 1024 * 1024));
        Assert.Throws<IOException>(() => FirstLinks.Read(path), "too long");
    }

    [TestCase(false, new[] { 7425 })]
    [TestCase(true, new[] { 7424, 7425 })]
    public void Ports_WhenTheModulesHaveTheirOwnAddress_ShouldListenForThemWhetherTheOtherIsOpenOrNot(bool isOpen, int[] expected)
    {
        var options = new OptionsTunnel { Beside = "wss://api:7425/tunnel" }.AvecReglages(isOpen, "wss://wilco.example:7424/tunnel");

        Assert.That(options.Ports, Is.EquivalentTo(expected));
        Assert.That(options.Noms(), Is.EqualTo(new[] { "wilco.example", "api", "localhost" }));
    }
}
