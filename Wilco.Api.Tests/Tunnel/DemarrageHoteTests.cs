using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Host;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Real startups with the certificate files of a VM: the internal CA is written without its private key.</summary>
[TestFixture]
public sealed class DemarrageHoteTests
{
    private string _Dossier = null!;

    [SetUp]
    public void SetUp() => _Dossier = Directory.CreateTempSubdirectory("wilco-demarrage-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Dossier, true);

    [Test]
    public async Task Main_WhenStartedWithTheFilesOfTheEnrolment_ShouldReachTheTunnel()
    {
        await EnrolerAsync();
        var configuration = Path.Combine(_Dossier, "connecteur.json");
        var section = JsonDocument.Parse(await File.ReadAllTextAsync(configuration)).RootElement.GetProperty(OptionsHote.Section);
        var depart = new ProcessStartInfo(Environment.ProcessPath is { } hote && Path.GetFileNameWithoutExtension(hote) == "dotnet" ? hote : "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _Dossier
        };
        depart.ArgumentList.Add(Path.Combine(TestContext.CurrentContext.TestDirectory, "Wilco.Connecteur.Host.dll"));
        foreach (var option in section.EnumerateObject())
            depart.ArgumentList.Add($"--{OptionsHote.Section}:{option.Name}={option.Value.GetString()}");
        depart.ArgumentList.Add($"--{OptionsHote.Section}:{nameof(OptionsHote.Coffre)}={Path.Combine(_Dossier, "etat")}");

        using var processus = Process.Start(depart)!;
        var sortie = new StringBuilder();
        var essai = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Noter(string? ligne)
        {
            lock (sortie)
                sortie.AppendLine(ligne);
            if (ligne?.Contains("Nouvel essai du tunnel", StringComparison.Ordinal) == true)
                essai.TrySetResult();
        }

        processus.OutputDataReceived += (_, e) => Noter(e.Data);
        processus.ErrorDataReceived += (_, e) => Noter(e.Data);
        processus.BeginOutputReadLine();
        processus.BeginErrorReadLine();
        try
        {
            await Task.WhenAny(essai.Task, processus.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(60)));

            lock (sortie)
                Assert.That(essai.Task.IsCompleted, Is.True, sortie.ToString());
        }
        finally
        {
            if (!processus.HasExited)
                processus.Kill(true);
            await processus.WaitForExitAsync();
        }
    }

    [Test]
    public async Task AjouterEcouteurTunnel_WhenTheCertificatesAreFiles_ShouldListen()
    {
        using var ac = CertificatsDeTest.Ac();
        using var coeur = CertificatsDeTest.Emettre(ac, "urn:wilco:coeur");
        var port = PortLibre();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["urls"] = $"http://localhost:{PortLibre()}", ["ConnectionStrings:Wilco"] = "", ["Tunnel:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Tunnel:Certificat"] = Ecrire("coeur.pem", coeur.ExportCertificatePem()), ["Tunnel:Ac"] = Ecrire("ac.pem", ac.ExportCertificatePem()),
            ["Tunnel:Cle"] = Ecrire("coeur.cle", coeur.GetECDsaPrivateKey()!.ExportPkcs8PrivateKeyPem())
        });
        builder.AjouterEcouteurTunnel();
        await using var app = builder.Build();

        await app.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);

        Assert.That(client.Connected, Is.True);
        await app.StopAsync();
    }

    [Test]
    public async Task AjouterEcouteurTunnel_WhenOnlyTheModulesBesideAreExpected_ShouldListenForThemAlone()
    {
        var (productions, beside) = (PortLibre(), PortLibre());
        using var ac = AcInterne.Creer(DateTimeOffset.UtcNow);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["urls"] = $"http://localhost:{PortLibre()}", ["ConnectionStrings:Wilco"] = "",
            ["Tunnel:Port"] = productions.ToString(System.Globalization.CultureInfo.InvariantCulture), ["Wilco:FirstLinksTunnel"] = $"wss://api:{beside}/tunnel",
            ["Wilco:ModulesOpen"] = "true"
        });
        builder.AjouterEcouteurTunnel();
        builder.Services.AddSingleton(ac);
        await using var app = builder.Build();

        await app.StartAsync();
        using var module = new TcpClient();
        await module.ConnectAsync(IPAddress.Loopback, beside);
        using var production = new TcpClient();

        Assert.That(module.Connected, Is.True);
        await Assert.ThrowsAsync<SocketException>(async () => await production.ConnectAsync(IPAddress.Loopback, productions), "closed until somebody opens it");
        await app.StopAsync();
    }

    /// <summary>Real enrolment of a VM against a simulated core; the tunnel address points to a closed port.</summary>
    private async Task EnrolerAsync()
    {
        using var ac = AcInterne.Creer(DateTimeOffset.UtcNow);
        var service = new ServiceEnrolement(ac, Path.Combine(_Dossier, "connecteurs.json"), TimeProvider.System, NullLogger<ServiceEnrolement>.Instance);
        var (enrolement, jeton) = service.Creer("Prod 3", ["dc1"], "admin@x")!.Value;
        using var cleCoeur = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string? certificat = null;
        using var relais = new Relais((chemin, corps) =>
        {
            if (!chemin.EndsWith("demande", StringComparison.Ordinal))
                return new
                {
                    etat = "pret", certificat, tunnel = $"wss://127.0.0.1:{PortLibre()}/tunnel", kidCoeur = "k1",
                    cleCoeur = Convert.ToBase64String(cleCoeur.ExportSubjectPublicKeyInfo())
                };
            Assert.That(service.Demander(jeton, corps.GetProperty("demande").GetString()!), Is.Not.Null);
            certificat = service.Lier(enrolement.Id, "admin@x")!.Certificat;
            return new { retrait = "r", ac = ac.Certificat.ExportCertificatePem() };
        });
        using var erreurs = new StringWriter();

        var code = await Enroleur.ExecuterAsync(["--coeur", "https://wilco.exemple", "--jeton", jeton, "--empreinte-ac", ac.Empreinte, "--dossier", _Dossier],
            TextWriter.Null, erreurs, CancellationToken.None, relais, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        Assert.That(code, Is.Zero, erreurs.ToString());
    }

    private string Ecrire(string nom, string texte)
    {
        var chemin = Path.Combine(_Dossier, nom);
        File.WriteAllText(chemin, texte);
        return chemin;
    }

    private static int PortLibre()
    {
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        return ((IPEndPoint)ecoute.LocalEndpoint).Port;
    }

    private sealed class Relais(Func<string, JsonElement, object> reponse) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var corps = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = reponse(request.RequestUri!.AbsolutePath, corps.RootElement) }), Encoding.UTF8, "application/json")
            };
        }
    }
}
