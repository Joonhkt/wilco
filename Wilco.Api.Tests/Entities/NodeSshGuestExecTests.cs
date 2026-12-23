using System.Diagnostics;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     SSH key script, "listen" replays a "qm guest exec" the agent did not serve in time (Lab, software of
///     vm-win1 unreadable: "guest-exec-status failed - got timeout" on a VM that is swapping).
/// </summary>
[TestFixture]
public sealed class NodeSshGuestExecTests
{
    /// <summary>The "guest_exec" function as the script defines it (from its opening to the brace with the same indentation).</summary>
    private static string Function()
    {
        var lines = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimStart().StartsWith("guest_exec() {", StringComparison.Ordinal));
        var indent = lines[start].Length - lines[start].TrimStart().Length;
        var end = Array.FindIndex(lines, start + 1, l => l.Length == indent + 1 && l.Trim() == "}");
        return string.Join('\n', lines[start..(end + 1)]);
    }

    [Test]
    public void Listen_ShouldRunEveryWindowsCommandThroughTheRetryingHelper()
    {
        var script = NodeSshRules.NodeScript();

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("guest_exec 40 \"$guest\" --timeout 30 -- netstat"));
            Assert.That(script, Does.Contain("guest_exec 40 \"$guest\" --timeout 30 -- tasklist"));
            Assert.That(script, Does.Contain("guest_exec 70 \"$guest\" --timeout 60 -- powershell"));
            Assert.That(script, Does.Not.Contain("timeout 70 qm guest exec \"$guest\" --timeout 60 -- powershell"));
            Assert.That(script, Does.Not.Contain("@WINLIMIT@"));
        });
    }

    [TestCase("VM 216 qga command 'guest-exec-status' failed - got timeout", 3, 3, 255, TestName = "Retry_WhenTheAgentTimesOutEveryTime_ShouldStopAtThreeTries")]
    [TestCase("QEMU guest agent is not running", 3, 3, 255, TestName = "Retry_WhenTheAgentIsNotRunningEveryTime_ShouldStopAtThreeTries")]
    [TestCase("VM 216 qga command 'guest-exec-status' failed - got timeout", 1, 2, 0, TestName = "Retry_WhenTheSecondTryAnswers_ShouldGiveItsOutput")]
    [TestCase("command 'qm guest exec' refused: has been disabled", 3, 1, 255, TestName = "Retry_WhenTheErrorIsAnotherOne_ShouldNotRetry")]
    public void GuestExec_ShouldReplayOnlyTheAgentTimeouts(string error, int failures, int expectedCalls, int expectedExit)
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
        {
            Assert.Ignore("pas de /bin/sh ici");
            return;
        }

        var root = Directory.CreateTempSubdirectory("wilco-guest-exec-").FullName;
        try
        {
            var count = Path.Combine(root, "count");
            var qm = Path.Combine(root, "qm");
            File.WriteAllText(qm, $"#!/bin/sh\nn=$(cat '{count}' 2>/dev/null || echo 0); n=$((n + 1)); echo $n > '{count}'\n"
                                  + $"if [ \"$n\" -le {failures} ]; then echo \"{error}\" >&2; exit 255; fi\necho '{{\"exitcode\": 0, \"exited\": 1}}'\n");
            File.SetUnixFileMode(qm, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var script = Path.Combine(root, "run.sh");
            File.WriteAllText(script, "#!/bin/sh\nset -eu\n" + Function() + "\nguest_exec 5 216 --timeout 3 -- ver || echo \"exit=$?\"\n");

            var start = new ProcessStartInfo("/bin/sh", [script]) { RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["PATH"] = root + ":" + Environment.GetEnvironmentVariable("PATH");
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();

            Assert.Multiple(() =>
            {
                Assert.That(int.Parse(File.ReadAllText(count).Trim(), System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expectedCalls));
                Assert.That(output, expectedExit == 0 ? Does.Contain("\"exited\": 1").And.Not.Contain("exit=") : Does.Contain("exit=255"));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
