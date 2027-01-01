using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Portail;

/// <summary>
///     Origin of the backups offered to the portal: on a storage that another datacenter also writes to, or may write to, the number does not
///     say whose backup it is. Only those proven to be of the server (<see cref="BackupOriginRules.ProvenOwn" />) are then shown and restored.
///     For the view, a proof is read once and kept; a missing one is read again at the pace of the "securite.portail.creation" setting.
/// </summary>
internal sealed class OriginesSauvegardes(IPbsWriterService ecrivains, IProxmoxClientFactory proxmox, ISettingsService reglages, TimeProvider horloge,
    ILogger<OriginesSauvegardes> journal)
{
    /// <summary>Proofs read per view and per datacenter: the first view never waits for a whole storage, the rest stays hidden until the next ones.</summary>
    private const int LecturesParVue = 40;

    private readonly ConcurrentDictionary<(string Datacenter, int VmId, string Volume), (DateTimeOffset Lue, bool Prouvee)> _Lues = new();

    /// <summary>Volumes of these servers never shown for lack of proof.</summary>
    public async Task<IReadOnlySet<string>> NonProuveesAsync(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> serveurs, IReadOnlyList<BackupCopyDto> copies,
        CancellationToken ct)
    {
        var parNumero = serveurs.Where(g => !g.IsTemplate).DistinctBy(g => g.VmId).ToDictionary(g => g.VmId);
        var partages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stockage in copies.Where(c => c.VolId is not null && parNumero.ContainsKey(c.VmId)).Select(c => c.Storage).Distinct(StringComparer.Ordinal))
        {
            if (!await SeulAsync(datacenter, stockage, true, ct))
                partages.Add(stockage);
        }

        List<(GuestSummary Vm, string Volume)> aProuver = [.. copies.Where(c => c.VolId is not null && partages.Contains(c.Storage) && parNumero.ContainsKey(c.VmId))
            .OrderByDescending(c => c.At).Select(c => (parNumero[c.VmId], c.VolId!)).Distinct()];
        var gardees = aProuver.Select(c => (datacenter.Id, c.Vm.VmId, c.Volume)).ToHashSet();
        foreach (var cle in _Lues.Keys.Where(k => k.Datacenter == datacenter.Id && !gardees.Contains(k)))
            _Lues.TryRemove(cle, out _);

        var maintenant = horloge.GetUtcNow();
        var age = TimeSpan.FromMinutes(reglages.GetInteger(PortailSettings.CreationMinutes));
        using var porte = new SemaphoreSlim(4);
        await Task.WhenAll(aProuver
            .Where(c => !_Lues.TryGetValue((datacenter.Id, c.Vm.VmId, c.Volume), out var lue) || !lue.Prouvee && maintenant - lue.Lue >= age)
            .Take(LecturesParVue).Select(async c =>
            {
                await porte.WaitAsync(ct);
                try
                {
                    _Lues[(datacenter.Id, c.Vm.VmId, c.Volume)] = (maintenant, await PreuveAsync(new GuestContext(datacenter, c.Vm), c.Volume, ct));
                }
                finally
                {
                    porte.Release();
                }
            }));
        return aProuver.Where(c => !_Lues.TryGetValue((datacenter.Id, c.Vm.VmId, c.Volume), out var lue) || !lue.Prouvee).Select(c => c.Volume)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Read again right before a restore, nothing kept: storage written by this datacenter alone, or backup proven to be of this server.</summary>
    public async Task<bool> EstSienneAsync(GuestContext contexte, string volume, CancellationToken ct) =>
        volume.IndexOf(':', StringComparison.Ordinal) is var fin and > 0
        && (await SeulAsync(contexte.Datacenter, volume[..fin], false, ct) || await PreuveAsync(contexte, volume, ct));

    private async Task<bool> SeulAsync(DatacenterRecord datacenter, string stockage, bool recent, CancellationToken ct)
    {
        try
        {
            return (await ecrivains.BackupStorageSharingAsync(datacenter, stockage, ct, recent)).Alone;
        }
        catch (ApiException ex)
        {
            journal.LogInformation("Portail : partage du stockage {Stockage} de {Datacenter} illisible ({Message})", stockage, datacenter.Id, ex.Message);
            return false;
        }
    }

    private async Task<bool> PreuveAsync(GuestContext contexte, string volume, CancellationToken ct)
    {
        try
        {
            var archive = await proxmox.CreateReader(contexte.Datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(contexte.Guest.Node)}/vzdump/extractconfig",
                new Dictionary<string, string?> { ["volume"] = volume }, ct);
            return BackupOriginRules.ProvenOwn(archive.ValueKind == JsonValueKind.String ? archive.GetString() : null, await proxmox.RawConfigAsync(contexte, ct));
        }
        catch (ApiException ex)
        {
            journal.LogInformation("Portail : origine de {Volume} illisible ({Message})", volume, ex.Message);
            return false;
        }
    }
}
