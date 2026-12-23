using System.IO.Compression;
using System.Text.Json.Nodes;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Teams app for personal notifications: manifest built from the settings, complete package.</summary>
[TestFixture]
public sealed class TeamsAppManifestRulesTests
{
    private const string ClientId = "11111111-2222-3333-4444-555555555555";

    private static readonly TeamsAppManifestInput _Input = new(ClientId, "Wilco Labo", "https://wilco.example.com/", "Alertes dans Teams.");

    [Test]
    public void Manifest_WhenSettingsGiven_ShouldCarryClientIdNameAndActivityType()
    {
        var manifest = JsonNode.Parse(TeamsAppManifestRules.Manifest(_Input))!;

        Assert.Multiple(() =>
        {
            Assert.That((string?)manifest["manifestVersion"], Is.EqualTo("1.17"));
            Assert.That((string?)manifest["name"]!["short"], Is.EqualTo("Wilco Labo"));
            Assert.That((string?)manifest["developer"]!["name"], Is.EqualTo("Wilco Labo"));
            Assert.That((string?)manifest["developer"]!["websiteUrl"], Is.EqualTo("https://wilco.example.com"));
            Assert.That((string?)manifest["webApplicationInfo"]!["id"], Is.EqualTo(ClientId));
            Assert.That((string?)manifest["webApplicationInfo"]!["resource"], Is.EqualTo($"api://wilco.example.com/{ClientId}"));
            Assert.That((string?)manifest["id"], Is.EqualTo(TeamsAppManifestRules.AppId(ClientId.ToUpperInvariant()).ToString()), "stable, dérivé du client id");
            Assert.That((string?)manifest["activities"]!["activityTypes"]![0]!["type"], Is.EqualTo("wilcoAlert"));
            Assert.That((string?)manifest["activities"]!["activityTypes"]![0]!["templateText"], Is.EqualTo("{message}"));
        });
    }

    [Test]
    public void Package_WhenBuilt_ShouldHoldManifestAndBothIconsAtTheirSize()
    {
        using var zip = new ZipArchive(new MemoryStream(TeamsAppManifestRules.Package(_Input)));

        Assert.Multiple(() =>
        {
            Assert.That(zip.Entries.Select(e => e.FullName), Is.EquivalentTo(new[] { "manifest.json", "color.png", "outline.png" }));
            Assert.That(Size(zip, "color.png"), Is.EqualTo((192, 192)));
            Assert.That(Size(zip, "outline.png"), Is.EqualTo((32, 32)));
            Assert.That(TeamsAppManifestRules.FileName("Wilco Labo"), Is.EqualTo("wilcolabo-teams.zip"));
        });
    }

    private static (int W, int H) Size(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        var head = new byte[24];
        stream.ReadExactly(head);
        return ((head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19], (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23]);
    }
}
