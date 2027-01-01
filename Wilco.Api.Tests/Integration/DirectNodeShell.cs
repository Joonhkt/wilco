using System.Text.Json;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Simulated node whose commands chosen by <paramref name="direct" /> go to the fake Proxmox without the generic write nodes/…/fake-ssh,
///     which no passkey signature covers: only the judgment of the command itself remains, as on a real node.
/// </summary>
internal sealed class DirectNodeShell(IProxmoxClientFactory clients, Func<ApiFactory> factory, Func<NodeShellTarget, string, bool> direct) : INodeShell
{
    private readonly SimulatedNodeShell _Inner = new(clients);

    public async Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        if (!direct(target, command))
            return await _Inner.ExecuteAsync(target, command, onLines, ct);
        using var fake = factory().CreateFakePveClient();
        using var response = await fake.PostAsync($"api2/json/nodes/{target.Node}/fake-ssh", new FormUrlEncodedContent([new("command", command)]), ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var data = json.RootElement.GetProperty("data");
        JsonElement? Field(string name) =>
            data.EnumerateObject().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();
        string[] Lines(string name) => Field(name) is { ValueKind: JsonValueKind.Array } lines ? [.. lines.EnumerateArray().Select(l => l.GetString() ?? "")] : [];
        var (output, errors) = (Lines("output"), Lines("errors"));
        if (output.Length > 0)
            await onLines(output);
        if (errors.Length > 0)
            await onLines(errors);
        return new NodeShellResult(Field("exit")?.GetInt32() ?? 1, target.ExpectedHostKey ?? "", string.Join('\n', errors));
    }
}
