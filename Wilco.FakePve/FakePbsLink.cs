using System.Globalization;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>
///     Link between the "pbs" storage of a fake PVE and the fake PBS (FAKEPVE_PBS_URL), like the real one: its content is read from the fake
///     PBS (snapshots of
///     the cluster namespace in the "backups" datastore), its backups are written there (demo route …/fake-backup), every second and
///     before each read; token <see cref="FakePbsState.BackupTokenId" />. Fake PBS unreachable: the fake PVE's own list, and the
///     backups made go at the next pass.
/// </summary>
public sealed class FakePbsLink(FakePveState state, IHttpClientFactory http) : BackgroundService
{
    /// <summary>Named HTTP client to the fake PBS (the tests plug it into their in-memory server).</summary>
    public const string ClientName = "fakepve-pbs";

    private readonly SemaphoreSlim _Gate = new(1, 1);

    private string Store => $"{state.Options.PbsUrl!.TrimEnd('/')}/api2/json/admin/datastore/{FakePveState.PbsDatastore}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await FlushAsync(stoppingToken);
    }

    /// <summary>GET …/storage/{storage}/content: the backups of the linked "pbs" storage read from the fake PBS, otherwise the content of the fake PVE.</summary>
    internal async Task<object> StorageContentAsync(string node, string storage, string? content, int? vmId, CancellationToken ct)
    {
        if (!state.ReadsLinkedPbs(node, storage, content))
            return state.StorageContentData(node, storage, content, vmId);
        await FlushAsync(ct);
        return state.StorageContentData(node, storage, content, vmId, await SnapshotsAsync(storage, ct));
    }

    /// <summary>Writes the backups made to the fake PBS; a PBS refusal (4xx) drops them, an outage keeps them for the next pass.</summary>
    internal async Task FlushAsync(CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            var pending = state.TakePbsOutbox();
            for (var i = 0; i < pending.Count; i++)
            {
                if (!await PushAsync(pending[i], ct))
                {
                    state.ReturnPbsOutbox(pending[i..]);
                    return;
                }
            }
        }
        finally
        {
            _Gate.Release();
        }
    }

    private async Task<bool> PushAsync(FakeBackup backup, CancellationToken ct)
    {
        // volid "pbs:backup/vm/100/2026-10-23T02:00:00Z".
        var parts = backup.VolId.Split('/');
        using var request = Request(HttpMethod.Post, $"{Store}/fake-backup");
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ns"] = state.PbsNamespace, ["backup-type"] = parts.Length > 1 ? parts[1] : "vm", ["backup-id"] = backup.VmId.ToString(CultureInfo.InvariantCulture),
            ["backup-time"] = backup.CTime.ToString(CultureInfo.InvariantCulture), ["size"] = backup.Size.ToString(CultureInfo.InvariantCulture),
            ["notes"] = backup.Notes ?? "", ["protected"] = backup.Protected ? "1" : "0"
        });
        try
        {
            using var response = await http.CreateClient(ClientName).SendAsync(request, ct);
            return (int)response.StatusCode < 500;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>VM and container backups of the cluster namespace on the fake PBS; null if it does not answer (fallback to the fake PVE's list).</summary>
    private async Task<List<FakeBackup>?> SnapshotsAsync(string storage, CancellationToken ct)
    {
        try
        {
            using var request = Request(HttpMethod.Get, $"{Store}/snapshots?ns={Uri.EscapeDataString(state.PbsNamespace)}");
            using var response = await http.CreateClient(ClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return null;
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return [.. document.RootElement.GetProperty("data").EnumerateArray().Select(s => FromSnapshot(storage, s)).OfType<FakeBackup>()];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>PBS snapshot → backup volume of the storage, in Proxmox format (volid, ctime, format pbs-vm / pbs-ct); null outside VMs and containers.</summary>
    internal static FakeBackup? FromSnapshot(string storage, JsonElement snapshot)
    {
        var type = snapshot.GetProperty("backup-type").GetString();
        if (type is not ("vm" or "ct")
            || !int.TryParse(snapshot.GetProperty("backup-id").GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return null;
        var time = snapshot.GetProperty("backup-time").GetInt64();
        var at = DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var verification = snapshot.TryGetProperty("verification", out var v) && v.ValueKind == JsonValueKind.Object && v.TryGetProperty("state", out var s)
            ? s.GetString()
            : null;
        return new FakeBackup($"{storage}:backup/{type}/{vmId}/{at}", storage, vmId, time, snapshot.GetProperty("size").GetInt64(), $"pbs-{type}",
            snapshot.TryGetProperty("comment", out var comment) ? comment.GetString() : null,
            snapshot.TryGetProperty("protected", out var p) && p.ValueKind == JsonValueKind.True, verification);
    }

    private HttpRequestMessage Request(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("Authorization", $"PBSAPIToken={FakePbsState.BackupTokenId}:{state.Options.TokenSecret}");
        return request;
    }

    public override void Dispose()
    {
        _Gate.Dispose();
        base.Dispose();
    }
}
