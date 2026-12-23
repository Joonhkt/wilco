using System.Net;
using System.Net.Http.Json;
using System.Text;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Demo package: <c>demo/wilco-demo.zip</c>, produced from the current demo data (<c>DemoSeeder</c> of Wilco.Demo, settings of
///     <c>demo/appsettings.Demo.json</c>), copied into the demo image only, loaded without arming on an empty database.
/// </summary>
[TestFixture]
public sealed class DemoPackageTests
{
    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
                dir = dir.Parent;
            return dir?.FullName ?? throw new DirectoryNotFoundException("Wilco.slnx");
        }
    }

    private static string PackagePath => Path.Combine(Root, "demo", ConfigurationDemo.FileName);

    /// <summary>The <c>Wilco:*</c> settings of the demo (<c>demo/appsettings.Demo.json</c>).</summary>
    private static Dictionary<string, string> DemoSettings() =>
        FakePve.DemoCompose.ApiSettings.Where(v => v.Key.StartsWith("Wilco__", StringComparison.Ordinal))
            .ToDictionary(v => v.Key.Replace("__", ":", StringComparison.Ordinal), v => v.Value, StringComparer.Ordinal);

    [Test]
    [Explicit("Génère demo/wilco-demo.zip : dotnet test Wilco.Api.Tests --filter Name~GenerateDemoPackage")]
    public async Task GenerateDemoPackage_WhenRunExplicitly_ShouldWriteTheDemoPackage()
    {
        await using var factory = new ApiFactory(settings: DemoSettings());
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        // Exporting the secrets requires arming each datacenter.
        var datacenters = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<DatacenterDto>>>("/api/datacenters", ApiFactory.Json);
        foreach (var datacenter in datacenters!.Data!)
            await client.ArmAsync(datacenter.Id);

        var response = await client.PostAsJsonAsync("/api/configuration/export", new ConfigurationExportRequest
        {
            Parts = ConfigurationParts.All, Secrets = ConfigurationSecrets.Encrypted, Password = ConfigurationDemo.Password
        }, ApiFactory.Json);
        response.EnsureSuccessStatusCode();
        var export = (await response.Content.ReadFromJsonAsync<ApiResponse<ConfigurationExportDto>>(ApiFactory.Json))!.Data!;
        Directory.CreateDirectory(Path.GetDirectoryName(PackagePath)!);
        await File.WriteAllBytesAsync(PackagePath, Convert.FromBase64String(export.ContentBase64));
    }

    [Test]
    public void DemoPackage_WhenShipped_ShouldOpenWithTheDemoPasswordAndHoldNoSecretInClear()
    {
        var content = File.ReadAllBytes(PackagePath);
        var package = ConfigurationPackage.Read(content, 50L * 1024 * 1024);
        var cipher = ConfigurationCipher.Derive(ConfigurationDemo.Password, Convert.FromBase64String(package.Manifest.Salt!), package.Manifest.Iterations);
        var secret = DemoSettings()["Wilco:DemoDatacenters:0:TokenSecret"];

        Assert.Multiple(() =>
        {
            Assert.That(cipher.Matches(package.Manifest.Check), Is.True);
            Assert.That(package.Manifest.DatabaseBytes, Is.Zero, "pas de base complète : parties JSON seulement");
            Assert.That(ConfigurationPackage.Rows(package.Parts[ConfigurationParts.Datacenters], "Endpoints"), Has.Count.GreaterThanOrEqualTo(3));
            Assert.That(Encoding.Latin1.GetString(content), Does.Not.Contain(secret));
        });
    }

    [Test]
    public async Task LoadDemoAsync_WhenDemoPackageAndEmptyBase_ShouldImportItWithoutArming()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:DemoPackagePath"] = PackagePath });
        using var client = factory.CreateClient();

        var before = await client.GetFromJsonAsync<ApiResponse<ConfigurationDemoDto>>("/api/configuration/demo", ApiFactory.Json);
        var load = await client.PostAsJsonAsync("/api/configuration/demo", new { }, ApiFactory.Json);
        var list = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<DatacenterDto>>>("/api/datacenters", ApiFactory.Json);
        var after = await client.GetFromJsonAsync<ApiResponse<ConfigurationDemoDto>>("/api/configuration/demo", ApiFactory.Json);
        var again = await client.PostAsJsonAsync("/api/configuration/demo", new { }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(before!.Data!.Available, Is.True);
            Assert.That(load.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(list!.Data!.Select(d => d.Name), Does.Contain("Paris DC1"));
            Assert.That(after!.Data!.Available, Is.False, "base remplie : le bouton disparaît");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task StartAsync_WhenDemoEditionAndEmptyBase_ShouldImportTheDemoPackage()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:DemoPackagePath"] = PackagePath, ["Ui:Edition"] = global::Wilco.Api.Services.AiExplainService.DemoEdition
        });
        using var client = factory.CreateClient();

        var list = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<DatacenterDto>>>("/api/datacenters", ApiFactory.Json);
        var demo = await client.GetFromJsonAsync<ApiResponse<ConfigurationDemoDto>>("/api/configuration/demo", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(list!.Data!.Select(d => d.Name), Does.Contain("Paris DC1"));
            Assert.That(demo!.Data!.Available, Is.False, "données chargées au démarrage");
        });
    }

    [Test]
    public void ApiAssembly_WhenBuiltForProduction_ShouldHoldNoDemoCode()
    {
        var api = typeof(global::Wilco.Api.Services.DemoPackageLoader).Assembly;
        var dockerfile = ReadSource(Path.Combine(Root, "Wilco.Api", "Dockerfile"));
        var production = dockerfile[..dockerfile.IndexOf("FROM build AS build-demo", StringComparison.Ordinal)]
            + dockerfile[dockerfile.IndexOf("FROM app AS final", StringComparison.Ordinal)..];
        production = string.Join('\n', production.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));

        Assert.Multiple(() =>
        {
            Assert.That(api.GetTypes().Select(t => t.Name), Has.None.EqualTo("SimulatedDockerShell"));
            Assert.That(api.GetTypes().Select(t => t.Name), Has.None.Matches(@"^.*Demo.*Seeder.*$"), "aucun générateur de démo dans l'API de production");
            Assert.That(api.GetReferencedAssemblies().Select(a => a.Name), Has.None.EqualTo("Wilco.Demo"));
            Assert.That(production, Does.Not.Contain("Wilco.Demo"), "image de production sans le code de la démo");
        });
    }

    [Test]
    public async Task DemoAsync_WhenNoDemoPackage_ShouldNotBeAvailable()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var demo = await client.GetFromJsonAsync<ApiResponse<ConfigurationDemoDto>>("/api/configuration/demo", ApiFactory.Json);

        Assert.That(demo!.Data!.Available, Is.False, "hors image de démo");
    }
}
