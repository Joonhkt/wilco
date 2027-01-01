using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;

namespace Wilco.Api.Services;

internal sealed partial class DockerService
{
    public async Task WriteHostFileAsync(string datacenterId, int vmId, string path, string content, AppUser user, CancellationToken ct)
    {
        var (_, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        if (await modules.ToChangeAsync(user, row, RecordUse.Change, ct) is { } module)
        {
            await module.WriteFileAsync(path, content, ct);
            return;
        }

        var input = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content)) + "\n";
        var run = await ExecuteAsync(row, vm, DockerCommands.WriteFile(path), input, null, ct, asker: user);
        if (run.Error is not null)
            throw ApiException.InvalidState(run.Error);
    }
}
