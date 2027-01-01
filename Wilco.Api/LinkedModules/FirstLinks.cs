using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.Options;
using Microsoft.Win32.SafeHandles;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     First link of the three modules that are installed with wilco, by files, in a folder that only the core and that module mount. Once in the life of an
///     installation, for one hour.
/// </summary>
internal sealed class FirstLinks(
    ModuleService modules,
    ModuleLinks links,
    FirstConnectorLink connector,
    FirstLinksRefused refused,
    IOptions<WilcoOptions> options,
    TimeProvider time,
    ILogger<FirstLinks> logger) : BackgroundService
{
    internal const string RequestFile = "request.json";
    internal const string AnswerFile = "link.json";

    /// <summary>In the data folder: neither the removal of a module nor another database takes it away.</summary>
    internal const string MarkFile = "first-links.json";

    internal static readonly TimeSpan OpenFor = TimeSpan.FromHours(1);
    private static readonly TimeSpan _Between = TimeSpan.FromSeconds(3);
    private const int _LongestRequest = 1024 * 1024;
    private const string _By = Product.Id;
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerOptions.Strict) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // Folder of each module, and its name in the list.
    internal static readonly IReadOnlyList<(string Name, string Shown)> Names = [("docker", "Docker"), (FirstConnectorLink.Name, "Proxmox"), ("pbs", "PBS")];

    /// <param name="Opened">Start of the hour.</param>
    /// <param name="Used">Written before the request is judged.</param>
    /// <param name="Refused">Of these, the ones that got no link.</param>
    internal sealed record Mark(DateTimeOffset Opened, SortedSet<string> Used, SortedSet<string> Refused);

    /// <summary>The body of the enrolment route, without its token.</summary>
    /// <param name="Request">Certificate request.</param>
    /// <param name="Declaration">None from the Proxmox module, which is a connector.</param>
    internal sealed record Asked(string Request, string? Declaration = null);

    private sealed record Link(string State, string? Certificate, string? Ca, string? Tunnel, string? CoreKeyId, string? CoreKey);

    private string MarkPath => Path.Combine(Path.GetFullPath(options.Value.DataDirectory), MarkFile);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.ModulesOpen || options.Value.FirstLinks is not { Length: > 0 } folder)
            return;
        await Task.Yield();
        try
        {
            var certificates = Path.Combine(Path.GetFullPath(options.Value.DataDirectory), EcouteurTunnel.ModulesFile);
            var isNew = (await links.Hub.AllAsync(stoppingToken)).Count == 0 && !FichierDonnees.Existe(certificates);
            refused.Show(Kept(MarkPath));
            if (Open(MarkPath, isNew, time.GetUtcNow()) is { } mark)
            {
                while (time.GetUtcNow() < mark.Opened + OpenFor)
                {
                    await TurnAsync(folder, mark, stoppingToken);
                    await Task.Delay(_Between, time, stoppingToken);
                }
            }

            foreach (var (name, _) in Names)
                Empty(Path.Combine(folder, name));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // wilco stops: the mark says what remains of the hour.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "First links of the modules stopped: link them from the Modules page");
        }
    }

    /// <summary>One look at the three folders. What a module left in its own stops its link, never that of the others.</summary>
    internal async Task TurnAsync(string folder, Mark mark, CancellationToken ct)
    {
        foreach (var (name, shown) in Names)
        {
            var mine = Path.Combine(folder, name);
            if (mark.Used.Contains(name))
            {
                if (await refused.IsConnectedAsync(name, ct))
                    Empty(mine);
                continue;
            }

            Asked? asked = null;
            Exception? failure = null;
            try
            {
                asked = Read(Path.Combine(mine, RequestFile));
                if (asked is null)
                    continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                failure = ex;
            }

            // Right or wrong, and whoever asks again. To link by hand until it is linked, even if wilco stops on the way.
            mark.Used.Add(name);
            mark.Refused.Add(name);
            Save(MarkPath, mark);
            var answer = Path.Combine(mine, AnswerFile);
            if (asked is not null)
                failure = await FailureOfAsync(() => name == FirstConnectorLink.Name
                    ? connector.LinkAsync(shown, asked, _By, content => WriteAtomic(answer, content))
                    : LinkAsync(name, shown, asked, answer, ct));
            if (failure is null)
            {
                mark.Refused.Remove(name);
                Save(MarkPath, mark);
            }
            else
            {
                logger.LogError(failure, "First link of the module {Name} refused", name);
                Refuse(name, answer);
            }

            refused.Show(mark);
            await modules.LogAsync(AppUser.System, AuditActions.Create, name, shown,
                AuditDetail.Of(failure is null ? nameof(Messages.AuditText_Module_FirstLink) : nameof(Messages.AuditText_Module_FirstLinkRefused), shown), failure is null);
        }
    }

    private static async Task<Exception?> FailureOfAsync(Func<Task> link)
    {
        try
        {
            await link();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex;
        }
    }

    /// <summary>Null: closed. A mark that is empty or cannot be read closes too.</summary>
    internal static Mark? Open(string path, bool isNew, DateTimeOffset now)
    {
        var mark = Kept(path);
        if (mark is null && isNew && !FichierDonnees.Existe(path))
        {
            mark = new Mark(now, [], []);
            Save(path, mark);
        }

        return mark is not null && now < mark.Opened + OpenFor ? mark : null;
    }

    private static Mark? Kept(string path)
    {
        try
        {
            return FichierDonnees.Existe(path) ? JsonSerializer.Deserialize<Mark>(File.ReadAllBytes(path), _Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static void Save(string path, Mark mark) => WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(mark, _Json));

    /// <summary>Null: nothing yet. What a module wrote is never trusted: neither a link, a pipe nor a folder is followed or waited for.</summary>
    internal static Asked? Read(string path)
    {
        // O_CLOEXEC, O_NONBLOCK and O_NOFOLLOW, whose number changes with the processor.
        var noFollow = RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x8000 : 0x20000;
        using var handle = new SafeFileHandle(OpenFile(Encoding.UTF8.GetBytes(path + '\0'), 0x80000 | 0x800 | noFollow), ownsHandle: true);
        if (handle.IsInvalid)
        {
            const int NoSuchFile = 2;
            var error = Marshal.GetLastPInvokeError();
            return error == NoSuchFile ? null : throw new IOException($"Not opened (error {error}).");
        }

        using var file = new FileStream(handle, FileAccess.Read, bufferSize: 0);
        if (!file.CanSeek || file.Length > _LongestRequest)
            throw new IOException("Not a plain file of 1 MiB at most.");
        var text = new byte[_LongestRequest + 1];
        var length = file.ReadAtLeast(text, text.Length, throwOnEndOfStream: false);
        return length > _LongestRequest ? throw new IOException("Longer than 1 MiB.") : JsonSerializer.Deserialize<Asked>(text.AsSpan(0, length), _Json);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int OpenFile(byte[] path, int flags);

    /// <summary>The usual enrolment, without a person: the folder says who asks. What is a danger or opens root is left out, so it waits for one.</summary>
    private async Task LinkAsync(string name, string shown, Asked asked, string answer, CancellationToken ct)
    {
        var (enrolment, token) = await links.InviteAsync(shown, new Origin(name, "", null), null, _By, ct);
        var id = enrolment.Id;
        try
        {
            var requested = await links.RequestAsync(token, asked.Request, asked.Declaration, ct) ?? throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting);
            var module = (await links.Hub.FindAsync(id, ct)).Module;
            var functions = module.Declared.Functions.Where(f => module.FloorOf(f) is { Root: false, Kind: not Kind.Danger })
                .ToDictionary(f => f.Name, f => new Yes(f.Version, module.FloorOf(f).Kind, false, Digests.OfFunction(f)), StringComparer.Ordinal);
            // No test place: each one is a production.
            id = await links.LinkAsync(id, links.Enrolments.Trouver(id)?.Code, new Acceptance(module.Invitation?.Request, functions, []), _By, ct);
            var given = modules.PickedUp(await links.PickUpAsync(requested.Answer.Retrait, new Dictionary<string, bool>(), ct), options.Value.FirstLinksTunnel);
            WriteAtomic(answer, JsonSerializer.SerializeToUtf8Bytes(
                new Link(given.State, given.Certificate, given.Ca, given.Tunnel, given.CoreKeyId, given.CoreKey), _Json));
        }
        catch
        {
            // Its certificate never left: nobody would ever call with it.
            await ForgetAsync(id);
            throw;
        }
    }

    private void Refuse(string name, string answer)
    {
        try
        {
            WriteAtomic(answer, name == FirstConnectorLink.Name
                ? FirstConnectorLink.Refused()
                : JsonSerializer.SerializeToUtf8Bytes(new Link("refused", null, null, null, null, null), _Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "First link of the module {Name}: answer not written", name);
        }
    }

    // Its name stays free for a link from the page.
    private async Task ForgetAsync(string id)
    {
        try
        {
            await links.RemoveAsync(id);
        }
        catch (ModuleRefusedException)
        {
            // Already gone.
        }
    }

    // Readable by the module, which is another account. The temporary file is always a new one: a link left at its place is removed, never followed.
    private static void WriteAtomic(string path, byte[] content)
    {
        var temporary = path + ".tmp";
        File.Delete(temporary);
        var creation = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows())
            creation.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        using (var file = new FileStream(temporary, creation))
            file.Write(content);
        File.Move(temporary, path, overwrite: true);
    }

    private void Empty(string folder)
    {
        foreach (var name in (string[])[RequestFile, AnswerFile, AnswerFile + ".tmp"])
        {
            try
            {
                File.Delete(Path.Combine(folder, name));
            }
            catch (DirectoryNotFoundException)
            {
                // This module is not installed.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("{File} not removed: {Why}", Path.Combine(folder, name), ex.Message);
            }
        }
    }
}
