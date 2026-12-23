using Entities.Services;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

internal sealed partial class DockerService
{
    public async Task WriteHostFileAsync(string datacenterId, int vmId, string path, string content, CancellationToken ct)
    {
        var (_, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var input = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content)) + "\n";
        var run = await ExecuteAsync(row, vm, DockerCommands.WriteFile(path), input, null, ct);
        if (run.Error is not null)
            throw ApiException.InvalidState(run.Error);
    }
}
