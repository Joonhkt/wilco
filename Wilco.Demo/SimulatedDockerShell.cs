using Wilco.Connecteur.Ssh;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Entities.Models;
using Entities.Services;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo and tests (Wilco:SimulatedDocker): Docker hosts simulated in memory, without an SSH connection. Each address has its stacks (two realistic
///     sets depending on the address: web and tools, or guacamole and monitoring), a stack never started and a container outside any stack; the
///     outputs follow the real format (docker ps as JSON, compose ls, Compose output), actions change the state, compose.yaml and .env
///     can be edited (a compose.yaml without "services:" or with an unknown key is refused as by docker compose config), the logs of
///     running containers scroll and the terminal answers a few commands. Each VM (datacenter and VMID) has its own containers,
///     even if two VMs share an address. Account "refus": key refused; account "coupure": the connection drops during an action;
///     address "injoignable…": timeout.
/// </summary>
internal sealed class SimulatedDockerShell(TimeProvider time) : IDockerShell
{
    /// <summary>Duration of a simulated step (a starting container…).</summary>
    private static readonly TimeSpan _Step = TimeSpan.FromMilliseconds(120);

    private readonly ConcurrentDictionary<string, SimHost> _Hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _HostKeys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tests and demo: compose.yaml of a stack modified "over SSH" on the VM (datacenter and VMID), outside {app}.</summary>
    public void EditCompose(string datacenterId, int vmId, string stack, Func<string, string> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (!_Hosts.TryGetValue($"{datacenterId}/{vmId.ToString(CultureInfo.InvariantCulture)}", out var host))
            return;
        lock (host.Gate)
            if (host.Stacks.FirstOrDefault(s => s.Name == stack) is { } found)
                found.Compose = edit(found.Compose);
    }

    /// <summary>Tests: the "reinstalled" VM at this address presents another host key.</summary>
    public void ChangeHostKey(string address) => _HostKeys[address] = "SHA256:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=');

    private readonly ConcurrentDictionary<string, (TaskCompletionSource Reached, Task Release)> _Holds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tests: the next reading of this address waits for <paramref name="release" />; the returned task finishes when it is waiting.</summary>
    public Task HoldNextRead(string address, Task release)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _Holds[address] = (reached, release);
        return reached.Task;
    }

    /// <summary>Update check of the demo: one image out of three (according to its name) has a newer digest in the registry.</summary>
    private static string SimulatedUpdates(string? images) => string.Join('\n', (images ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(image =>
    {
        var seed = image.Sum(c => c);
        var local = "sha256:" + seed.ToString("x", CultureInfo.InvariantCulture).PadLeft(64, '0');
        var remote = seed % 3 == 0 ? "sha256:" + (seed + 1).ToString("x", CultureInfo.InvariantCulture).PadLeft(64, '0') : local;
        return $"{image}\t{image}@{local}\t{remote}";
    }));

    public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var hostKey = Connect(target);
        if (command.Verb == DockerVerb.Read && _Holds.TryRemove(target.Address, out var hold))
        {
            hold.Reached.TrySetResult();
            await hold.Release.WaitAsync(ct);
        }

        var host = Host(target);
        int stacks;
        lock (host.Gate)
            stacks = host.Stacks.Count(s => s.Containers.Count > 0);
        var exit = command.Verb switch
        {
            DockerVerb.Check => await Say(onLines, $"26.1.5\n{DockerOutput.StacksPrefix}{stacks.ToString(CultureInfo.InvariantCulture)}"),
            DockerVerb.Read => await Say(onLines, host.Read(command.Directory ?? "/opt/stacks", time.GetUtcNow(), command.Stats)),
            DockerVerb.CheckUpdates => await Say(onLines, SimulatedUpdates(command.Name)),
            DockerVerb.DiskUsage => await Say(onLines, "Images|1.8GB|900MB (50%)\nContainers|12.3MB|0B (0%)\nLocal Volumes|640MB|0B (0%)\nBuild Cache|420MB|420MB"),
            DockerVerb.Prune => await Say(onLines, "Total reclaimed space: 1.3GB"),
            DockerVerb.Snapshot => await Say(onLines, $"app|demo/{command.Name}:1.0|sha256:{new string('a', 63)}{host.Generation(command.Name):x}|demo/{command.Name}@sha256:{new string('b', 64)}"),
            DockerVerb.Revert => await Say(onLines, "Container recreated"),
            DockerVerb.Rights => await Say(onLines, $"user={target.User}\ngroups={target.User} docker\nsocket=ok\ncompose=ok\nbuildx=ok\ndir=rw\nregistry=no"),
            DockerVerb.Action => await ActAsync(host, command, onLines, target.User, ct),
            DockerVerb.ReadFiles => await ReadFilesAsync(host, command, onLines),
            DockerVerb.SaveFiles => await SaveFilesAsync(host, command, input, onLines),
            DockerVerb.CreateStack or DockerVerb.CopyStack => await CreateStackAsync(host, command, input, onLines),
            DockerVerb.Logs => await LogsAsync(host, command, onLines, ct),
            DockerVerb.EndTerminal => 0,
            _ => await Say(onLines, "commande inconnue", 2)
        };
        return new DockerShellResult(exit, hostKey);
    }

    public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct)
    {
        var hostKey = Connect(target);
        var host = Host(target);
        SimContainer? container;
        lock (host.Gate)
            container = host.Containers().FirstOrDefault(c => c.Name == command.Name);
        return Task.FromResult<IDockerTerminal>(new SimTerminal(hostKey, container?.Name ?? command.Name ?? "?", container?.Id ?? "000000000000"));
    }

    /// <summary>The simulated host at this address carries the web and tools stacks (otherwise guacamole and monitoring); the tests pick their VM this way.</summary>
    internal static bool SeedsWebStacks(string address) => address.Sum(c => c) % 2 == 0;

    /// <summary>Simulated host of a VM: its stacks drawn from its address, its own state (an action in the Lab does not touch Paris).</summary>
    private SimHost Host(DockerShellTarget target) =>
        _Hosts.GetOrAdd(target.HostId ?? target.Address, _ => SimHost.Seed(target.Address, time.GetUtcNow()));

    /// <summary>Key refused, host unreachable, or host key fingerprint (other than the retained one: refused, nothing is run).</summary>
    private string Connect(DockerShellTarget target)
    {
        if (target.Address.StartsWith("injoignable", StringComparison.OrdinalIgnoreCase))
            throw new NodeShellUnreachableException("Connection timed out");
        var seen = _HostKeys.GetOrAdd(target.Address,
            address => "SHA256:" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("docker-host:" + address))).TrimEnd('='));
        if (target.ExpectedHostKey is not null && target.ExpectedHostKey != seen)
            throw new NodeShellHostKeyException(seen);
        // Like sshd: the host key is seen before the account is refused (the test gives it).
        if (target.User == "refus")
            throw new NodeShellUnreachableException("Permission denied (publickey).") { HostKey = seen };
        return seen;
    }

    private static async Task<int> Say(Func<IReadOnlyList<string>, Task> onLines, string text, int exit = 0)
    {
        await onLines(text.Split('\n'));
        return exit;
    }

    private async Task<int> ActAsync(SimHost host, DockerCommand command, Func<IReadOnlyList<string>, Task> onLines, string user, CancellationToken ct)
    {
        // Connection cut in the middle of an action, like an SshConnectionException converted by the real transport.
        if (user == "coupure")
            throw new NodeShellUnreachableException("An established connection was aborted by the server.");
        List<string> lines;
        int exit;
        lock (host.Gate)
            (exit, lines) = host.Act(command, time.GetUtcNow());
        foreach (var line in lines)
        {
            await Task.Delay(_Step, time, ct);
            await onLines([line]);
        }

        return exit;
    }

    private static async Task<int> ReadFilesAsync(SimHost host, DockerCommand command, Func<IReadOnlyList<string>, Task> onLines)
    {
        SimStack? stack;
        lock (host.Gate)
            stack = host.Stacks.FirstOrDefault(s => s.Dir == command.Directory);
        if (stack is null)
            return await Say(onLines, $"sh: cd: can't cd to {command.Directory}", 3);
        var lines = new List<string> { $"file={stack.ComposeFile} {Base64(stack.Compose)}" };
        if (stack.Env is { } env)
            lines.Add($"env={Base64(env)}");
        await onLines(lines);
        return 0;
    }

    /// <summary>New simulated stack: refused if it exists or if the compose is invalid, otherwise its containers start.</summary>
    private async Task<int> CreateStackAsync(SimHost host, DockerCommand command, string? input, Func<IReadOnlyList<string>, Task> onLines)
    {
        var (compose, env) = DecodeFiles(input);
        if (SimStack.Validate(compose) is { } refusal)
            return await Say(onLines, $"validating {command.Directory}/compose.yaml: {refusal}", 4);
        SimStack stack;
        lock (host.Gate)
        {
            if (host.Stacks.Any(st => st.Name == command.Name))
                return 5;
            stack = SimStack.Create(command.Name ?? "", compose, env.Length > 0 ? env : null, time.GetUtcNow());
            // Copy: folder and files only, the stack starts at the next step.
            if (command.Verb == DockerVerb.CopyStack)
                stack.Containers.Clear();
            host.Stacks.Add(stack);
        }

        if (command.Verb == DockerVerb.CopyStack)
            return 0;

        var lines = stack.Containers.SelectMany(c => new[] { $" Container {c.Name}  Creating", $" Container {c.Name}  Started" }).ToList();
        return await Say(onLines, string.Join('\n', [$" Network {command.Name}_default  Created", .. lines]));
    }

    private static async Task<int> SaveFilesAsync(SimHost host, DockerCommand command, string? input, Func<IReadOnlyList<string>, Task> onLines)
    {
        var (compose, env) = DecodeFiles(input);
        if (SimStack.Validate(compose) is { } refusal)
            return await Say(onLines, $"validating {command.Directory}/.wilco-compose.tmp: {refusal}", 4);
        lock (host.Gate)
        {
            var stack = host.Stacks.FirstOrDefault(s => s.Dir == command.Directory);
            if (stack is null)
                return 3;
            stack.Compose = compose;
            if (env.Length > 0 || stack.Env is not null)
                stack.Env = env;
            stack.Services = SimStack.ParseServices(compose);
        }

        return 0;
    }

    private async Task<int> LogsAsync(SimHost host, DockerCommand command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        List<SimContainer> sources;
        lock (host.Gate)
            sources = command.Kind == DockerTargetKind.Stack
                ? [.. host.Containers().Where(c => c.Stack == command.Name)]
                : [.. host.Containers().Where(c => c.Name == command.Name)];
        if (sources.Count == 0)
            return await Say(onLines, $"Error response from daemon: No such container: {command.Name}", 1);
        var prefix = command.Kind == DockerTargetKind.Stack;
        string Line(SimContainer c, int n, DateTimeOffset at) =>
            (prefix ? $"{c.Name}  | " : "") + SimHost.LogLine(c, n, at);

        // History: the last lines of each, written before its stop for a stopped container.
        var now = time.GetUtcNow();
        await onLines([.. Enumerable.Range(0, 12).Select(i => sources[i % sources.Count]).Select((c, i) =>
            Line(c, i, (c.State == "running" ? now : c.Since).AddSeconds(i - 12)))]);
        // Then only the running containers (re-read at each line: if stopped in the meantime, it goes silent).
        for (var n = 12; !ct.IsCancellationRequested; n++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), time, ct);
            List<SimContainer> running;
            lock (host.Gate)
                running = [.. sources.Where(c => c.State == "running")];
            if (running.Count > 0)
                await onLines([Line(running[n % running.Count], n, time.GetUtcNow())]);
        }

        return 0;
    }

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    /// <summary>Input of a stack write: compose.yaml then .env, in base64, one line each (empty: absent).</summary>
    private static (string Compose, string Env) DecodeFiles(string? input)
    {
        var parts = (input ?? "").Split('\n');
        string Decode(int i) => i < parts.Length && parts[i].Length > 0 ? Encoding.UTF8.GetString(Convert.FromBase64String(parts[i])) : "";
        return (Decode(0), Decode(1));
    }

    /// <summary>Simulated host: stacks (folder, files, services) and container outside any stack.</summary>
    private sealed class SimHost
    {
        public Lock Gate { get; } = new();
        public List<SimStack> Stacks { get; } = [];
        public List<SimContainer> Standalone { get; } = [];

        /// <summary>Generation of a stack's images (0 as long as it has not been updated).</summary>
        public int Generation(string? stack)
        {
            lock (Gate)
                return Stacks.FirstOrDefault(s => s.Name == stack)?.Generation ?? 0;
        }

        public IEnumerable<SimContainer> Containers() => Stacks.SelectMany(s => s.Containers).Concat(Standalone);

        public static SimHost Seed(string address, DateTimeOffset now)
        {
            var host = new SimHost();
            var started = now.AddHours(-(3 + address.Length % 5));
            if (SeedsWebStacks(address))
            {
                host.Stacks.Add(SimStack.Create("web", "services:\n  nginx:\n    image: nginx:alpine\n    ports:\n      - \"8080:80\"\n    restart: unless-stopped\n" +
                                                       "  whoami:\n    image: traefik/whoami\n    ports:\n      - \"8081:80\"\n", null, started));
                host.Stacks.Add(SimStack.Create("outils", "services:\n  redis:\n    image: redis:7-alpine\n    restart: unless-stopped\n" +
                                                          "  adminer:\n    image: adminer\n    ports:\n      - \"8082:8080\"\n", "ADMINER_DESIGN=pepa-linha\n", started));
                host.Stacks[1].Containers.Single(c => c.Service == "redis").Stop(now.AddMinutes(-42), 0);
            }
            else
            {
                host.Stacks.Add(SimStack.Create("guacamole", "services:\n  guacamole:\n    image: guacamole/guacamole:1.5.5\n    ports:\n      - \"8080:8080\"\n" +
                                                             "  guacd:\n    image: guacamole/guacd:1.5.5\n  postgres:\n    image: postgres:16\n    env_file: .env\n",
                    "POSTGRES_DB=guacamole_db\nPOSTGRES_USER=guacamole\nPOSTGRES_PASSWORD=change-moi\n", started));
                host.Stacks.Add(SimStack.Create("supervision", "services:\n  uptime-kuma:\n    image: louislam/uptime-kuma:1\n    ports:\n      - \"3001:3001\"\n", null,
                    started));
            }

            // Stack of the folder never started, and a container run by hand (outside any stack).
            var sauvegarde = SimStack.Create("sauvegarde", "services:\n  restic:\n    image: restic/restic:0.17\n", "RESTIC_REPOSITORY=s3:https://s3.example.local/sauvegardes\n",
                started);
            sauvegarde.Containers.Clear();
            host.Stacks.Add(sauvegarde);
            host.Standalone.Add(new SimContainer("portainer-agent", "portainer/agent:2.21", "0.0.0.0:9001->9001/tcp, :::9001->9001/tcp", null, null, started.AddDays(-12)));
            return host;
        }

        /// <summary>docker ps as JSON, compose ls, compose files of the folder: sections of <see cref="DockerCommands.Read" /> (docker stats if requested).</summary>
        public string Read(string stacksDir, DateTimeOffset now, bool stats)
        {
            lock (Gate)
            {
                var text = new StringBuilder(DockerOutput.PsMarker).Append('\n');
                foreach (var c in Containers())
                    text.Append(c.Json(now, Stacks.FirstOrDefault(s => s.Name == c.Stack))).Append('\n');
                text.Append(DockerOutput.LsMarker).Append('\n');
                var listed = Stacks.Where(s => s.Containers.Count > 0).Select(s => new Dictionary<string, string>
                {
                    ["Name"] = s.Name, ["Status"] = s.Status(), ["ConfigFiles"] = $"{s.Dir}/{s.ComposeFile}"
                });
                text.Append(JsonSerializer.Serialize(listed)).Append('\n');
                text.Append(DockerOutput.DirsMarker).Append('\n');
                foreach (var s in Stacks.Where(s => s.Dir.StartsWith(stacksDir.TrimEnd('/') + "/", StringComparison.Ordinal)))
                    text.Append(s.Dir).Append('/').Append(s.ComposeFile).Append('\n');
                // sha256sum of the same files ("compose changed").
                text.Append(DockerOutput.SumsMarker).Append('\n');
                foreach (var s in Stacks.Where(s => s.Dir.StartsWith(stacksDir.TrimEnd('/') + "/", StringComparison.Ordinal)))
                    text.Append(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s.Compose)))).Append("  ").Append(s.Dir).Append('/')
                        .Append(s.ComposeFile).Append('\n');
                // docker images: one line per image, stable build date derived from the name.
                text.Append(DockerOutput.ImagesMarker).Append('\n');
                foreach (var image in Containers().Select(c => c.Image).Distinct(StringComparer.Ordinal))
                {
                    var colon = image.LastIndexOf(':');
                    var (repository, tag) = colon > image.LastIndexOf('/') ? (image[..colon], image[(colon + 1)..]) : (image, "latest");
                    var id = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(image)));
                    var built = new DateTimeOffset(2026, 10, 1, 8, 30, 0, TimeSpan.Zero).AddDays(-(SHA256.HashData(Encoding.UTF8.GetBytes(image))[0] % 90));
                    text.Append(JsonSerializer.Serialize(new Dictionary<string, string>
                    {
                        ["Containers"] = "N/A", ["CreatedAt"] = built.ToString("yyyy-MM-dd HH:mm:ss +0000 UTC", CultureInfo.InvariantCulture), ["ID"] = id,
                        ["Repository"] = repository, ["Tag"] = tag
                    })).Append('\n');
                }

                text.Append(DockerOutput.StatsMarker).Append('\n');
                foreach (var c in Containers().Where(c => stats && c.State == "running"))
                    text.Append(c.Stats(now)).Append('\n');
                return text.ToString().TrimEnd('\n');
            }
        }

        /// <summary>Plays a Compose or docker action: output in Compose format, state changed.</summary>
        public (int Exit, List<string> Lines) Act(DockerCommand command, DateTimeOffset now)
        {
            var lines = new List<string>();
            if (command.Kind == DockerTargetKind.Stack)
            {
                if (Stacks.FirstOrDefault(s => s.Name == command.Name) is not { } stack)
                    return (1, [$"no configuration file provided: not found"]);
                switch (command.Action)
                {
                    case DockerAction.Start:
                        stack.Ensure(now, lines, recreate: false);
                        break;
                    case DockerAction.Update:
                        lines.AddRange(stack.Services.Select(s => $" {s.Name} Pulling"));
                        lines.AddRange(stack.Services.Select(s => $" {s.Name} Pulled"));
                        // "pull" alone (Save and apply, copy): the images, nothing starts.
                        if (!command.Script.EndsWith(" pull", StringComparison.Ordinal))
                        {
                            stack.Ensure(now, lines, recreate: true);
                            stack.Generation++; // the host pulled a newer image: the digest read afterwards changes
                        }
                        break;
                    case DockerAction.Stop:
                    case DockerAction.Restart:
                    case DockerAction.Kill:
                    case DockerAction.ForceRestart:
                        var stopping = command.Action is DockerAction.Stop or DockerAction.Kill;
                        foreach (var c in stack.Containers.Where(c => c.State == "running"))
                        {
                            lines.Add($" Container {c.Name}  {(command.Action == DockerAction.Kill ? "Killing" : stopping ? "Stopping" : "Restarting")}");
                            if (stopping)
                                c.Stop(now, command.Action == DockerAction.Kill ? 137 : 0);
                            else
                                c.Start(now);
                            lines.Add($" Container {c.Name}  {(command.Action == DockerAction.Kill ? "Killed" : stopping ? "Stopped" : "Started")}");
                        }

                        break;
                    case DockerAction.Remove when stack.Containers.Count == 0 && command.Script.Contains("rm -rf", StringComparison.Ordinal):
                        Stacks.Remove(stack);
                        break;
                    case DockerAction.Remove:
                        foreach (var c in stack.Containers)
                            lines.AddRange([$" Container {c.Name}  Stopping", $" Container {c.Name}  Stopped", $" Container {c.Name}  Removing", $" Container {c.Name}  Removed"]);
                        lines.AddRange([$" Network {stack.Name}_default  Removing", $" Network {stack.Name}_default  Removed"]);
                        stack.Containers.Clear();
                        break;
                    default:
                        return (1, ["unknown command"]);
                }

                return (0, lines);
            }

            if (Containers().FirstOrDefault(c => c.Name == command.Name) is not { } container)
                return (1, [$"Error response from daemon: No such container: {command.Name}"]);
            switch (command.Action)
            {
                case DockerAction.Start:
                case DockerAction.Restart:
                case DockerAction.ForceRestart:
                    container.Start(now);
                    lines.Add(container.Name);
                    break;
                case DockerAction.Stop:
                case DockerAction.Kill:
                    container.Stop(now, command.Action == DockerAction.Kill ? 137 : 0);
                    lines.Add(container.Name);
                    break;
                case DockerAction.Update when Stacks.FirstOrDefault(s => s.Name == container.Stack) is { } stack:
                    lines.AddRange([$" {container.Service} Pulling", $" {container.Service} Pulled", $" Container {container.Name}  Recreate",
                        $" Container {container.Name}  Recreated", $" Container {container.Name}  Starting", $" Container {container.Name}  Started"]);
                    container.Start(now);
                    _ = stack;
                    break;
                case DockerAction.Update:
                    return (1, ["no configuration file provided: not found"]);
                case DockerAction.Remove:
                    lines.Add(container.Name);
                    Standalone.Remove(container);
                    foreach (var s in Stacks)
                        s.Containers.Remove(container);
                    break;
                default:
                    return (1, ["unknown command"]);
            }

            return (0, lines);
        }

        public static string LogLine(SimContainer c, int n, DateTimeOffset at)
        {
            var stamp = at.UtcDateTime.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
            return c.Image.Split(':')[0] switch
            {
                "nginx" => $"172.21.3.{2 + n % 40} - - [{at.UtcDateTime.ToString("dd/MMM/yyyy:HH:mm:ss", CultureInfo.InvariantCulture)} +0000] \"GET /{(n % 3 == 0 ? "" : "index.html")} HTTP/1.1\" 200 615 \"-\" \"Mozilla/5.0\"",
                "redis" => $"1:M {at.UtcDateTime.ToString("dd MMM yyyy HH:mm:ss.fff", CultureInfo.InvariantCulture)} * {(n % 2 == 0 ? "Background saving started" : "DB saved on disk")}",
                "postgres" => $"{stamp} UTC [{60 + n}] LOG:  checkpoint {(n % 2 == 0 ? "starting: time" : "complete: wrote 3 buffers (0.0%)")}",
                _ => $"{stamp} INFO  [{c.Service ?? c.Name}] requête {n} traitée en {5 + n % 17} ms"
            };
        }
    }

    /// <summary>Simulated stack: folder, compose.yaml, .env, services (read from compose.yaml) and containers.</summary>
    private sealed class SimStack(string name)
    {
        public string Name { get; } = name;
        public string Dir => "/opt/stacks/" + Name;
        public string ComposeFile { get; } = "compose.yaml";
        public string Compose { get; set; } = "";
        public string? Env { get; set; }
        public List<(string Name, string Image, string Ports)> Services { get; set; } = [];
        public List<SimContainer> Containers { get; } = [];

        /// <summary>Number of simulated updates: changes the image digest that "Snapshot" reads.</summary>
        public int Generation { get; set; }

        public static SimStack Create(string name, string compose, string? env, DateTimeOffset started)
        {
            var stack = new SimStack(name) { Compose = compose, Env = env, Services = ParseServices(compose) };
            stack.Containers.AddRange(stack.Services.Select(s => new SimContainer($"{name}-{s.Name}-1", s.Image, s.Ports, name, s.Name, started)));
            return stack;
        }

        public string Status()
        {
            var running = Containers.Count(c => c.State == "running");
            var exited = Containers.Count - running;
            return string.Join(", ", new[] { running > 0 ? $"running({running})" : null, exited > 0 ? $"exited({exited})" : null }.OfType<string>());
        }

        /// <summary>up -d: creates the containers of the new services, starts the stopped ones, recreates the others after a pull; removes the vanished services.</summary>
        public void Ensure(DateTimeOffset now, List<string> lines, bool recreate)
        {
            foreach (var gone in Containers.Where(c => Services.All(s => s.Name != c.Service)).ToList())
            {
                lines.AddRange([$" Container {gone.Name}  Stopping", $" Container {gone.Name}  Removed"]);
                Containers.Remove(gone);
            }

            foreach (var service in Services)
            {
                var name = $"{Name}-{service.Name}-1";
                var container = Containers.FirstOrDefault(c => c.Service == service.Name);
                if (container is null)
                {
                    container = new SimContainer(name, service.Image, service.Ports, Name, service.Name, now);
                    Containers.Add(container);
                    lines.AddRange([$" Container {name}  Creating", $" Container {name}  Created"]);
                }
                else if (recreate || container.Image != service.Image || container.Ports != service.Ports)
                {
                    container.Image = service.Image;
                    container.Ports = service.Ports;
                    lines.AddRange([$" Container {name}  Recreate", $" Container {name}  Recreated"]);
                }
                else if (container.State == "running")
                {
                    lines.Add($" Container {name}  Running");
                    continue;
                }

                lines.AddRange([$" Container {name}  Starting", $" Container {name}  Started"]);
                container.Start(now);
            }
        }

        /// <summary>Top-level keys and service keys that the simulation knows (a subset of the Compose specification).</summary>
        private static readonly HashSet<string> _RootKeys = ["services", "volumes", "networks", "configs", "secrets", "name", "version", "include"];

        private static readonly HashSet<string> _ServiceKeys =
        [
            "image", "build", "ports", "environment", "env_file", "volumes", "restart", "command", "entrypoint", "depends_on", "networks", "labels",
            "container_name", "healthcheck", "user", "working_dir", "expose", "hostname", "logging", "deploy", "profiles", "extra_hosts", "cap_add",
            "cap_drop", "devices", "dns", "privileged", "read_only", "stop_grace_period", "tmpfs", "ulimits", "network_mode", "init", "shm_size",
            "security_opt", "sysctls", "platform", "pull_policy", "mem_limit", "cpus", "tty", "stdin_open"
        ];

        /// <summary>
        ///     What docker compose config would refuse (message in the real format), null if the file passes: no "services:", unknown top-level
        ///     or service key ("x-…" allowed).
        /// </summary>
        public static string? Validate(string compose)
        {
            var hasServices = false;
            var inServices = false;
            string? service = null;
            foreach (var raw in compose.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
            {
                if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith('#'))
                    continue;
                var indent = raw.Length - raw.TrimStart().Length;
                var line = raw.Trim();
                var key = line.Split(':')[0].Trim();
                if (indent == 0)
                {
                    if (!line.Contains(':', StringComparison.Ordinal) || (!_RootKeys.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal)))
                        return $"(root) Additional property {key} is not allowed";
                    inServices = key == "services";
                    hasServices |= inServices;
                    service = null;
                }
                else if (inServices && indent == 2)
                    service = key;
                else if (inServices && indent == 4 && service is not null && !line.StartsWith('-') && line.Contains(':', StringComparison.Ordinal)
                         && !_ServiceKeys.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal))
                    return $"services.{service} Additional property {key} is not allowed";
            }

            return hasServices ? null : "(root) Additional property services is required";
        }

        /// <summary>Services of a simple compose.yaml: two-space keys under "services:", their "image:" and their ports ""host:container"".</summary>
        public static List<(string Name, string Image, string Ports)> ParseServices(string compose)
        {
            var services = new List<(string Name, string Image, List<string> Ports)>();
            var inServices = false;
            foreach (var raw in compose.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
            {
                if (raw.Length > 0 && !char.IsWhiteSpace(raw[0]))
                {
                    inServices = raw.TrimEnd() == "services:";
                    continue;
                }

                if (!inServices || raw.Trim().Length == 0 || raw.TrimStart().StartsWith('#'))
                    continue;
                var indent = raw.Length - raw.TrimStart().Length;
                var line = raw.Trim();
                if (indent == 2 && line.EndsWith(':'))
                    services.Add((line.TrimEnd(':'), "", []));
                else if (services.Count > 0 && line.StartsWith("image:", StringComparison.Ordinal))
                    services[^1] = services[^1] with { Image = line[6..].Trim().Trim('"', '\'') };
                else if (services.Count > 0 && line.StartsWith("- ", StringComparison.Ordinal) && line[2..].Trim().Trim('"', '\'') is var port
                         && port.Split(':') is [var hostPort, var containerPort] && int.TryParse(hostPort, CultureInfo.InvariantCulture, out _))
                    services[^1].Ports.Add($"0.0.0.0:{hostPort}->{containerPort}/tcp, :::{hostPort}->{containerPort}/tcp");
            }

            return [.. services.Select(s => (s.Name, s.Image.Length > 0 ? s.Image : "busybox", string.Join(", ", s.Ports)))];
        }
    }

    /// <summary>Simulated container.</summary>
    private sealed class SimContainer(string name, string image, string ports, string? stack, string? service, DateTimeOffset started)
    {
        public string Id { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name))).ToLowerInvariant();
        public string Name { get; } = name;
        public string Image { get; set; } = image;
        public string Ports { get; set; } = ports;
        public string? Stack { get; } = stack;
        public string? Service { get; } = service;
        public string State { get; private set; } = "running";
        public DateTimeOffset Since { get; private set; } = started;
        public DateTimeOffset Created { get; } = started;
        public int ExitCode { get; private set; }

        public void Start(DateTimeOffset now) => (State, Since) = ("running", now);

        public void Stop(DateTimeOffset now, int exitCode) => (State, Since, ExitCode) = ("exited", now, exitCode);

        /// <summary>Line of docker ps -a --no-trunc --format '{{json .}}', in the real format.</summary>
        public string Json(DateTimeOffset now, SimStack? stack)
        {
            var labels = stack is null
                ? ""
                : $"com.docker.compose.project={stack.Name},com.docker.compose.service={Service},com.docker.compose.project.working_dir={stack.Dir}," +
                  $"com.docker.compose.project.config_files={stack.Dir}/{stack.ComposeFile},com.docker.compose.oneoff=False";
            var ago = Ago(now - Since);
            return JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["Command"] = "\"/docker-entrypoint.sh\"", ["CreatedAt"] = Created.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss +0000 UTC", CultureInfo.InvariantCulture),
                ["ID"] = Id, ["Image"] = Image, ["Labels"] = labels, ["Names"] = Name, ["Networks"] = stack is null ? "bridge" : $"{stack.Name}_default",
                ["Ports"] = State == "running" ? Ports : "", ["RunningFor"] = ago + " ago", ["State"] = State,
                ["Status"] = State == "running" ? $"Up {ago}" : $"Exited ({ExitCode.ToString(CultureInfo.InvariantCulture)}) {ago} ago"
            });
        }

        /// <summary>Line of docker stats --no-stream --format '{{json .}}', in the real format: CPU and RAM derived from the name, CPU varies a little.</summary>
        public string Stats(DateTimeOffset now)
        {
            var seed = Name.Sum(c => c);
            var cpu = (seed % 7 * 0.17) + (now.Minute % 5 * 0.03);
            var mem = 4 + (seed % 23 * 9.5);
            return JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["BlockIO"] = "0B / 0B", ["CPUPerc"] = cpu.ToString("0.00", CultureInfo.InvariantCulture) + "%", ["Container"] = Id, ["ID"] = Id,
                ["MemPerc"] = (mem / 3926 * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%",
                ["MemUsage"] = mem.ToString("0.##", CultureInfo.InvariantCulture) + "MiB / 3.834GiB", ["Name"] = Name, ["NetIO"] = "1.2kB / 0B", ["PIDs"] = "3"
            });
        }

        private static string Ago(TimeSpan span) => span.TotalMinutes < 1 ? "Less than a second"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} minutes"
            : span.TotalDays < 1 ? $"{(int)span.TotalHours} hours"
            : $"{(int)span.TotalDays} days";
    }

    /// <summary>Simulated terminal: prompt, echo of keystrokes, a few commands (ls, cat, echo, env, hostname, ps, pwd, whoami, exit), Ctrl+C and Ctrl+D.</summary>
    private sealed class SimTerminal : IDockerTerminal
    {
        private readonly Channel<byte[]> _Output = Channel.CreateUnbounded<byte[]>();
        private readonly StringBuilder _Line = new();
        private readonly string _Name;
        private readonly string _Id;
        private byte[]? _Pending;
        private int _Offset;

        public SimTerminal(string hostKey, string name, string id)
        {
            (HostKey, _Name, _Id) = (hostKey, name, id);
            Send($"\u001b[2J\u001b[HTerminal simulé (démo) dans {name}\r\n/ # ");
        }

        public string HostKey { get; }

        public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
        {
            if (_Pending is null || _Offset >= _Pending.Length)
            {
                if (!await _Output.Reader.WaitToReadAsync(ct) || !_Output.Reader.TryRead(out _Pending))
                    return 0;
                _Offset = 0;
            }

            var count = Math.Min(buffer.Length, _Pending.Length - _Offset);
            _Pending.AsMemory(_Offset, count).CopyTo(buffer);
            _Offset += count;
            return count;
        }

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            foreach (var c in Encoding.UTF8.GetString(data.Span))
            {
                switch (c)
                {
                    case '\r' or '\n':
                        Run(_Line.ToString().Trim());
                        _Line.Clear();
                        break;
                    case '\u0003':
                        _Line.Clear();
                        Send("^C\r\n/ # ");
                        break;
                    case '\u0004' when _Line.Length == 0:
                        Run("exit");
                        break;
                    case '\u007f' when _Line.Length > 0:
                        _Line.Length--;
                        Send("\b \b");
                        break;
                    case >= ' ':
                        _Line.Append(c);
                        Send(c.ToString());
                        break;
                }
            }

            return Task.CompletedTask;
        }

        public void Resize(int columns, int rows)
        {
            // Nothing to redraw: the demo writes line by line.
        }

        public ValueTask DisposeAsync()
        {
            _Output.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }

        private void Run(string line)
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var output = words.FirstOrDefault() switch
            {
                null => "",
                "exit" or "logout" => null,
                "ls" or "dir" => "bin    dev    etc    home   lib    proc   root   run    sbin   srv    tmp    usr    var",
                "pwd" => "/",
                "cd" => "",
                "clear" => "\u001b[2J\u001b[H",
                "hostname" => _Id[..12],
                "whoami" or "id" => words[0] == "id" ? "uid=0(root) gid=0(root) groups=0(root)" : "root",
                "echo" => string.Join(' ', words.Skip(1)),
                "env" => $"HOSTNAME={_Id[..12]}\r\nPATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin\r\nTERM=xterm-256color\r\nHOME=/root",
                "cat" when words.Length > 1 && words[1] == "/etc/os-release" => "NAME=\"Alpine Linux\"\r\nVERSION_ID=3.20.3",
                "uname" => "Linux",
                "ps" => "PID   USER     TIME  COMMAND\r\n    1 root      0:01 " + _Name + "\r\n   42 root      0:00 sh",
                var other => $"sh: {other}: not found"
            };
            if (output is null)
            {
                Send("\r\n");
                _Output.Writer.TryComplete();
                return;
            }

            Send("\r\n" + (output.Length > 0 ? output + "\r\n" : "") + "/ # ");
        }

        private void Send(string text) => _Output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
    }
}
