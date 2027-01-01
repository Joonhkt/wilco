using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     The root scripts of HAProxy and Traefik run by <c>sh</c> as on the host, with a fake <c>haproxy</c>, <c>systemctl</c>, master CLI and
///     <c>sudo</c>. Only their paths, their owner and their waits are changed.
/// </summary>
[TestFixture]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class ReverseProxyHostScriptTests
{
    private const string Tag = "0123456789ab";
    private const string Old = "frontend web\n    bind :80\n";

    /// <summary>How the fake HAProxy answers to its master CLI.</summary>
    public enum Master
    {
        /// <summary>From 2.7: <c>reload</c> answers "Success=0|1".</summary>
        Says,

        /// <summary>2.6: the connection closes without a word.</summary>
        Silent,

        /// <summary>No answer to <c>reload</c> in time.</summary>
        Late,

        /// <summary>No answer to anything, and a reload does nothing.</summary>
        Frozen,

        /// <summary>No master CLI.</summary>
        Absent
    }

    /// <summary>The file with a site of wilco; "taken" stands for a port already taken: <c>haproxy -c</c> accepts, the new worker does not start.</summary>
    private static string WithSite(string key) =>
        $"{Old}    # wilco begin {key}\n    acl wilco_site_{key} req.hdr(host),field(1,:) -i {key}.example.com\n    use_backend wilco_site_{key} if wilco_site_{key}\n" +
        $"    # wilco end {key}\n\n# wilco begin {key}\nbackend wilco_site_{key}\n    server s1 10.0.0.1:80 check\n# wilco end {key}\n";

    /// <summary>A host: its folder, its fake programs, its master process 100 and the list of its workers.</summary>
    private sealed class Host : IDisposable
    {
        private readonly Socket? _Master;
        private readonly List<Socket> _Held = [];

        public Host(Master master)
        {
            if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh") || !File.Exists("/usr/bin/flock") || !File.Exists("/usr/bin/perl"))
                Assert.Ignore("sh, flock ou perl absent");
            Folder = Directory.CreateTempSubdirectory("rp-hote-").FullName;
            Directory.CreateDirectory(Path.Combine(Folder, "bin"));
            File.WriteAllText(Workers, "101 ");
            File.WriteAllText(Config, Old);
            File.SetUnixFileMode(Config, (UnixFileMode)0b110_100_000);
            // A reload: a new worker, unless the file cannot be loaded or the process is stopped.
            Program("new-worker", master == Master.Frozen ? "exit 0" : $"grep -q taken {Config} || printf '%s ' $$ >> {Workers}");
            Program("haproxy", "echo 'Configuration file is valid'");
            Program("sudo", $"shift; echo \"$*\" >> {Folder}/sudo; exec \"$@\"");
            Program("systemctl", $"case $1 in show) echo 100 ;; reload) echo >> {Folder}/reloads; {Folder}/bin/new-worker ;; is-active) [ ! -e {Folder}/stopped ] ;; esac");
            if (master == Master.Absent)
                return;
            _Master = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _Master.Bind(new UnixDomainSocketEndPoint(Path.Combine(Folder, "m.sock")));
            _Master.Listen();
            _ = Task.Run(() => Listen(master));
        }

        public string Folder { get; }
        public string Config => Path.Combine(Folder, "haproxy.cfg");
        private string Workers => Path.Combine(Folder, "workers");
        public string Content => File.ReadAllText(Config);

        public void Dispose()
        {
            _Master?.Dispose();
            _Held.ForEach(s => s.Dispose());
            Directory.Delete(Folder, true);
        }

        private void Program(string name, string content)
        {
            var path = Path.Combine(Folder, "bin", name);
            File.WriteAllText(path, $"#!/bin/sh\n{content}\n");
            File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
        }

        private void Listen(Master master)
        {
            try
            {
                while (true)
                {
                    var client = _Master!.Accept();
                    using var reader = new StreamReader(new NetworkStream(client), leaveOpen: true);
                    var command = reader.ReadLine();
                    if (master == Master.Frozen || (master == Master.Late && command == "reload"))
                    {
                        _Held.Add(client);
                        continue;
                    }

                    var answer = command switch
                    {
                        "show proc" => "#<PID>  <type>  <reloads>\n100  master  0 [failed: 0]\n# workers\n101  worker  0\n",
                        "reload" => Reload(master),
                        _ => "Unknown command\n"
                    };
                    client.Send(Encoding.UTF8.GetBytes(answer));
                    client.Dispose();
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // The host is closed.
            }
        }

        private string Reload(Master master)
        {
            using (var worker = Process.Start(Path.Combine(Folder, "bin", "new-worker"))!)
                worker.WaitForExit();
            return master != Master.Says ? ""
                : Content.Contains("taken", StringComparison.Ordinal) ? "Success=0\n--\n[ALERT] cannot bind socket (Address already in use)\n"
                : "Success=1\n--\n[NOTICE] Loading success.\n";
        }

        /// <summary>A root script put on this host, its paths and its waits changed.</summary>
        public string Install(IReadOnlyList<string> lines)
        {
            var path = Path.Combine(Folder, "proxy-" + Tag);
            File.WriteAllText(path, string.Join('\n', lines.Where(l => !l.StartsWith("wguard \"", StringComparison.Ordinal)).Select(l => l
                .Replace("PATH=/usr/sbin:", $"PATH={Folder}/bin:/usr/sbin:", StringComparison.Ordinal)
                .Replace("c='/etc/haproxy/haproxy.cfg'", $"c='{Config}'", StringComparison.Ordinal)
                .Replace("d='/etc/traefik/dynamic'", $"d='{Folder}'", StringComparison.Ordinal)
                .Replace("; o=0", "; o=$(id -u)", StringComparison.Ordinal)
                .Replace("sock=/run/haproxy-master.sock", $"sock={Folder}/m.sock", StringComparison.Ordinal)
                .Replace("\"/proc/$m/task/$m/children\"", $"\"{Workers}\"", StringComparison.Ordinal)
                .Replace("sleep 2", "sleep 0.2", StringComparison.Ordinal).Replace("ask reload 15", "ask reload 1", StringComparison.Ordinal))) + "\n");
            File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
            return path;
        }

        /// <summary>The HAProxy script run as root would, after sudo.</summary>
        public (int Exit, string Output, string Error) Run(string input, params string[] args) =>
            Sh(Install(ReverseProxyAgentRules.HaproxyHelper("/etc/haproxy/haproxy.cfg")!), null, input, args);

        public (int Exit, string Output, string Error) Put(string content) => Run(content, "put", TextRules.Sha256Hex(Content), "1");
    }

    private static (int Exit, string Output, string Error) Sh(string file, string? asked, string input, params string[] args)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in args.Prepend(file))
            start.ArgumentList.Add(argument);
        start.Environment.Remove("SSH_ORIGINAL_COMMAND");
        if (asked is not null)
            start.Environment["SSH_ORIGINAL_COMMAND"] = asked;
        using var process = Process.Start(start)!;
        try
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Script that refused before it read its input.
        }

        var (output, error) = (process.StandardOutput.ReadToEnd(), process.StandardError.ReadToEnd());
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    [Test]
    public void Put_WhenTheReadAccountHasAnAcl_ShouldKeepItAfterAWriteAndAfterARollback()
    {
        using var host = new Host(Master.Says);
        if (!File.Exists("/usr/bin/setfacl") || Tool("setfacl", "-m", "u:65534:r", host.Config).Exit != 0)
            Assert.Ignore("pas d'ACL ici");
        var before = Rights();
        var done = host.Put(WithSite("app"));
        var (written, after) = (host.Content, Rights());
        host.Put(WithSite("taken"));

        Assert.Multiple(() =>
        {
            Assert.That(before, Does.Contain("user:65534:r--"));
            Assert.That((done.Exit, written), Is.EqualTo((0, WithSite("app"))), done.Error);
            Assert.That(after, Is.EqualTo(before), "après l'écriture");
            Assert.That(Rights(), Is.EqualTo(before), "après la suivante");
        });

        string Rights() => Tool("getfacl", "-cn", "-p", host.Config).Output;
        static (int Exit, string Output, string Error) Tool(string name, params string[] args) => Sh("-c", null, "", ["exec \"$@\"", "sh", name, .. args]);
    }

    [TestCase(Master.Says)]
    [TestCase(Master.Silent)]
    [TestCase(Master.Absent)]
    public void Put_WhenTheNewWorkerDoesNotStart_ShouldPutTheOldFileBack(Master master)
    {
        using var host = new Host(master);
        var refused = host.Put(WithSite("taken"));
        var kept = host.Content;
        var done = host.Put(WithSite("app"));

        Assert.Multiple(() =>
        {
            Assert.That((refused.Exit, kept), Is.EqualTo((ReverseProxyEditRules.RestoredExit, Old)), refused.Error);
            Assert.That(refused.Error.Contains("Address already in use", StringComparison.Ordinal), Is.EqualTo(master == Master.Says), "la raison, quand HAProxy la donne");
            Assert.That((done.Exit, host.Content), Is.EqualTo((0, WithSite("app"))), done.Error);
            Assert.That(File.Exists(Path.Combine(host.Folder, "reloads")), Is.EqualTo(master == Master.Absent), "rechargé par la CLI du maître quand elle est là");
        });
    }

    [TestCase(Master.Frozen)]
    [TestCase(Master.Late)]
    public void Put_WhenNothingProvesTheNewWorker_ShouldNeverSayDone(Master master)
    {
        using var host = new Host(master);
        var run = host.Put(WithSite("app"));

        Assert.That((run.Exit, host.Content), Is.EqualTo((ReverseProxyEditRules.RestoreFailedExit, Old)), run.Error);
    }

    [Test]
    public void Put_WhenTheFileIsLocked_ShouldHaveItsOwnCode()
    {
        using var host = new Host(Master.Says);
        using var held = Process.Start(new ProcessStartInfo("/usr/bin/flock") { ArgumentList = { host.Config + ReverseProxyAgentRules.LockSuffix, "sleep", "30" } })!;
        for (var i = 0; i < 100 && !File.Exists(host.Config + ReverseProxyAgentRules.LockSuffix); i++)
            Thread.Sleep(20);
        Thread.Sleep(100);
        var run = host.Put(WithSite("app"));
        held.Kill(entireProcessTree: true);

        Assert.That((run.Exit, host.Content), Is.EqualTo((11, Old)), run.Error);
    }

    [Test]
    public void Status_ShouldSayWhetherHaproxyRuns()
    {
        using var host = new Host(Master.Says);
        var running = host.Run("", "status");
        File.WriteAllText(Path.Combine(host.Folder, "stopped"), "");

        Assert.That((running.Exit, running.Output, host.Run("", "status").Exit), Is.EqualTo((0, "", 12)));
    }

    private const string Helper = "sudo -n /usr/local/lib/wilco/proxy-" + Tag;

    /// <summary>The order of a module that writes, its content on stdin.</summary>
    private static string Sent(string arguments) => $"IFS= read -r line && printf '%s' \"$line\" | base64 -d | {Helper} put {arguments}";

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Test]
    public void Gate_WhenItIsAnOrderOfWilco_ShouldDoItThroughSudo()
    {
        using var host = new Host(Master.Says);
        var script = host.Install(ReverseProxyAgentRules.HaproxyHelper("/etc/haproxy/haproxy.cfg")!);
        (int Exit, string Output, string Error) Ask(string order, string input = "") => Sh(script, order, input, "gate");

        var read = Ask(ReverseProxyEditRules.HaproxyRead("wilco", Tag).Text);
        var cat = Ask($"cat -- '{host.Config}'");
        var status = Ask(Helper + " status");
        var put = Ask(ReverseProxyEditRules.HaproxyPut("wilco", Tag, WithSite("app"), Old, 1).Text);
        var written = host.Content;
        var piped = Ask(Sent($"'{TextRules.Sha256Hex(written)}' '1'"), Base64(Old) + "\n");

        Assert.Multiple(() =>
        {
            Assert.That((read.Output, cat.Output, status.Exit), Is.EqualTo((Old, Old, 0)), read.Error + cat.Error + status.Error);
            Assert.That((put.Exit, written), Is.EqualTo((0, WithSite("app"))), put.Error);
            Assert.That((piped.Exit, host.Content), Is.EqualTo((0, Old)), piped.Error);
            Assert.That(File.ReadAllLines(Path.Combine(host.Folder, "sudo")), Has.Length.EqualTo(4), "tout par sudo, sauf la lecture d'un compte unique");
        });
    }

    [Test]
    public void Gate_WhenItIsAnythingElse_ShouldRunNothing()
    {
        using var host = new Host(Master.Says);
        var script = host.Install(ReverseProxyAgentRules.HaproxyHelper("/etc/haproxy/haproxy.cfg")!);
        var (pwned, read, hash) = (Path.Combine(host.Folder, "pwned"), Helper + " read", TextRules.Sha256Hex(Old));
        var put = Sent($"'{hash}' '1'");
        string?[] orders =
        [
            null, "", "sh", "/bin/sh -i", "id", $"touch {pwned}", "cat /etc/passwd", $"cat -- '{host.Config}' /etc/passwd", $"{read}; touch {pwned}", $"{read} && touch {pwned}",
            $"{read}\ntouch {pwned}", $"{read} touch {pwned}", read.Replace(Tag, "ffffffffffff", StringComparison.Ordinal), $"{put}; touch {pwned}",
            put.Replace("base64 -d", "sh", StringComparison.Ordinal), put.Replace("\"$line\"", $"\"$(touch {pwned})\"", StringComparison.Ordinal), Sent($"'$(touch {pwned})' '1'"),
            $"printf '%s' \"$(touch {pwned})\" | base64 -d | {Helper} put '{hash}' '1'", $"printf '%s' 'QQ==' | base64 -d; touch {pwned} | {Helper} put '{hash}' '1'",
            "internal-sftp", "/usr/lib/openssh/sftp-server", "scp -f /etc/passwd", "echo wilco-probe"
        ];

        Assert.Multiple(() =>
        {
            foreach (var order in orders)
            {
                var run = Sh(script, order, $"touch {pwned}\n", "gate");
                Assert.That((run.Exit != 0, run.Output, File.Exists(pwned), host.Content), Is.EqualTo((true, "", false, Old)), order ?? "(shell)");
            }

            Assert.That(Sh(script, "echo wilco-probe", "", "gate").Exit, Is.EqualTo(13), "ordre inconnu : son code");
        });
    }

    [Test]
    public void Gate_OnTraefik_ShouldTakeItsOrdersAndNoOther()
    {
        using var host = new Host(Master.Absent);
        var script = host.Install(ReverseProxyAgentRules.TraefikHelper("/etc/traefik/traefik.yml", "/etc/traefik/dynamic")!);
        (int Exit, string Output, string Error) Ask(string order, string input = "") => Sh(script, order, input, "gate");
        var file = Path.Combine(host.Folder, "wilco-site-app.yml");

        var piped = Ask(Sent("'app'"), Base64("http: {}\n") + "\n");
        var read = Ask(ReverseProxyEditRules.TraefikRead("wilco", Tag, "/etc/traefik/dynamic/wilco-site-app.yml").Text);
        var removed = Ask(ReverseProxyEditRules.TraefikRemove("wilco", Tag, "app").Text);
        var gone = !File.Exists(file);
        var put = Ask(ReverseProxyEditRules.TraefikPut("wilco", Tag, "app", "tcp: {}\n").Text);

        Assert.Multiple(() =>
        {
            Assert.That((piped.Exit, read.Output, removed.Exit, gone), Is.EqualTo((0, "http: {}\n", 0, true)), piped.Error + read.Error + removed.Error);
            Assert.That((put.Exit, File.Exists(file) ? File.ReadAllText(file) : null), Is.EqualTo((0, "tcp: {}\n")), put.Error);
            foreach (var order in new[] { "sh", Helper + " read '../../etc/passwd'", Helper + " read 'app' 'x'", Helper + " rm 'app'; touch /tmp/x", Helper + " status", "internal-sftp" })
                Assert.That((Ask(order).Exit != 0, File.Exists(file)), Is.EqualTo((true, true)), order);
        });
    }

    /// <summary>
    ///     The scripts are the same, byte for byte, in every program that installs or calls them on a proxy: a change here has to be made there too,
    ///     and asks everybody to run "Connect" again.
    /// </summary>
    [TestCase("fr-FR", "f9241af728ed0cc6345dcff13cb123216a60ac56654477aa58cc3f34224495f1", "3d5326af6c69c7817948471e8a6828f65e5724b3a9df3f284ab5fa8ccdb46849")]
    [TestCase("en-US", "0323a6d3b424e4bc7583dab2fc71bacdb1b4521d7b2c36c6d69ceb778c8faee2", "971f2888fcba4f7006d6cc8ca997bfb437ee551ab4c072a6004228ecde955c11")]
    public void Helpers_ShouldHaveTheExpectedFingerprint(string culture, string haproxy, string traefik)
    {
        using var scope = new CultureScope(culture);
        Assert.Multiple(() =>
        {
            Assert.That(TextRules.Sha256Hex(string.Join('\n', ReverseProxyAgentRules.HaproxyHelper("/etc/haproxy/haproxy.cfg")!)), Is.EqualTo(haproxy));
            Assert.That(TextRules.Sha256Hex(string.Join('\n', ReverseProxyAgentRules.TraefikHelper("/etc/traefik/traefik.yml", "/etc/traefik/dynamic")!)), Is.EqualTo(traefik));
        });
    }
}
