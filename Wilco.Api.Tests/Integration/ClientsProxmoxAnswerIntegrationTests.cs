using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Clients area facing an unexpected Proxmox response (fake Metz cluster, fake Proxmox option): a backup listing that
///     answers 200 with a "data" of another shape no longer brings down the dashboard or the page (before: error 500). Backups are
///     said unreadable ("Partial read" box, no backup alert, last backup unknown), and the failure is not
///     cached: the next read asks Proxmox again.
/// </summary>
[TestFixture]
public sealed class ClientsProxmoxAnswerIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        var metz = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        await SendAsync<ClientImportResultDto>(HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = metz.Id });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task WilcoAndFiche_WhenBackupListingHasAnUnexpectedShape_ShouldAnswerWithAPartialReadThenReadAgain()
    {
        _Factory.FakePveState.MalformBackupListings(true);
        // The preload of the backups report may have kept a healthy read: a forced reread replaces it (the failure is not kept).
        (await _Client.PostAsync("/api/reports/backups/refresh", null)).Dispose();
        HttpResponseMessage accueilResponse, ficheResponse;
        AccueilClientsDto accueil;
        ClientDetailDto fiche;
        try
        {
            accueilResponse = await _Client.GetAsync("/api/clients/accueil");
            accueil = (await accueilResponse.Content.ReadFromJsonAsync<ApiResponse<AccueilClientsDto>>(ApiFactory.Json))!.Data!;
            ficheResponse = await _Client.GetAsync("/api/clients/boreal");
            fiche = (await ficheResponse.Content.ReadFromJsonAsync<ApiResponse<ClientDetailDto>>(ApiFactory.Json))!.Data!;
        }
        finally
        {
            _Factory.FakePveState.MalformBackupListings(false);
        }

        // Proxmox answers normally again: the failure was not kept, backups are reread immediately.
        var after = await GetAsync<ClientDetailDto>("/api/clients/boreal");
        var backupAlerts = new[] { ClientAlertKind.BackupMissing, ClientAlertKind.BackupOld };

        Assert.Multiple(() =>
        {
            Assert.That(accueilResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK), "plus d'erreur 500");
            Assert.That(accueil.Notes, Has.Some.Contains("Sauvegardes de Metz illisibles"), "encadré « Lecture partielle »");
            Assert.That(accueil.Notes, Has.Some.Contains("Réponse illisible de Proxmox « Metz »"));
            Assert.That(accueil.Clients, Has.Count.EqualTo(Wilco.FakePve.FakePveState.MetzClients.Length), "les VM restent lues");
            Assert.That(accueil.Clients.SelectMany(c => c.Alerts).Where(a => backupAlerts.Contains(a.Kind)), Is.Empty, "aucune alerte de sauvegarde");
            Assert.That(ficheResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(fiche.BackupsKnown, Is.False);
            Assert.That(fiche.Error, Does.Contain("Sauvegardes de Metz illisibles"));
            Assert.That(fiche.Vms, Is.Not.Empty);
            Assert.That(fiche.Vms.Select(v => v.LastBackup), Is.All.Null, "dernière sauvegarde inconnue");
            Assert.That(after.BackupsKnown, Is.True, "échec non gardé en cache");
            Assert.That(after.Error, Is.Null);
            Assert.That(after.Alerts.Select(a => a.Kind), Does.Contain(ClientAlertKind.BackupOld), "Boréal : sauvegarde de 9 jours");
        });
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
