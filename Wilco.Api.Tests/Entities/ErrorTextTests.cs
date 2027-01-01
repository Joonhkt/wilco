using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Error text of Proxmox: short, its cause kept, ordinary messages untouched. Every value here is made up.</summary>
[TestFixture]
public sealed class ErrorTextTests
{
    /// <summary>Mark of the made-up values.</summary>
    private const string Made = "Zq7Made";

    private const string Cause = "failed to handle 'config' command - storage 'nvme-b' does not exist";

    /// <summary>Configuration of a VM as Proxmox writes it, one setting per line.</summary>
    internal const string Configuration =
        $"agent: 1\nboot: order=scsi0;net0\ncicustom: user=local:snippets/web.yaml\ncipassword: $6$Zq7Salt${Made}/hash.x\nciuser: demo\ncores: 4\ncpu: host\n"
        + $"ide2: local-lvm:vm-990100-cloudinit,media=cdrom\nipconfig0: ip=192.0.2.10/24,gw=192.0.2.1\nmemory: 8192\nmeta: creation-qemu=9.0.2,ctime=1700000000\n"
        + $"name: web-demo\nnet0: virtio=BC:24:11:00:00:01,bridge=vmbr0\nnuma: 0\nostype: l26\nscsi0: local-lvm:vm-990100-disk-0,size=32G\nscsihw: virtio-scsi-single\n"
        + $"smbios1: uuid=11111111-2222-4333-8444-555555555555\nsockets: 1\nsshkeys: ssh-ed25519%20AAAA{Made}%20demo%40example.com%0A\nvmgenid: 11111111-2222-4333-8444-666666666666\n";

    /// <summary>End of a task as Proxmox tells it: the command, then the cause.</summary>
    internal static readonly string Refusal =
        "error - tunnel command '" + System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?> { ["conf"] = Configuration, ["cmd"] = "config", ["firewall-config"] = null })
                                   + "' failed - " + Cause;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Short_WhenAMoveIsRefused_ShouldStayShortWithItsCause", Short_WhenAMoveIsRefused_ShouldStayShortWithItsCause),
            ("Short_WhenTheConfigurationHasAnotherShape_ShouldKeepTheCauseOnly", Short_WhenTheConfigurationHasAnotherShape_ShouldKeepTheCauseOnly),
            ("Clean_WhenAValueIsQuoted_ShouldReplaceIt", Clean_WhenAValueIsQuoted_ShouldReplaceIt),
            ("Short_WhenTheMessageIsOrdinary_ShouldLeaveItAsIs", Short_WhenTheMessageIsOrdinary_ShouldLeaveItAsIs),
            ("Short_WhenTheTextIsLong_ShouldKeepBothEnds", Short_WhenTheTextIsLong_ShouldKeepBothEnds),
            ("Short_WhenAppliedTwice_ShouldNotChangeAnything", Short_WhenAppliedTwice_ShouldNotChangeAnything),
            ("Clean_WhenTheTextIsHuge_ShouldStayFast", Clean_WhenTheTextIsHuge_ShouldStayFast),
            ("ProxmoxError_WhenItsBodyQuotesAConfiguration_ShouldStayShort", ProxmoxError_WhenItsBodyQuotesAConfiguration_ShouldStayShort),
            ("Reasons_WhenReadAfterTheRule_ShouldStillBeRecognized", Reasons_WhenReadAfterTheRule_ShouldStillBeRecognized),
            ("Stderr_WhenACommandPrintsAConfiguration_ShouldKeepTheCause", Stderr_WhenACommandPrintsAConfiguration_ShouldKeepTheCause));

        void Short_WhenAMoveIsRefused_ShouldStayShortWithItsCause() =>
            Assert.That(ErrorText.Short(Refusal), Is.EqualTo("error - tunnel command 'config' failed - " + Cause));

        void Short_WhenTheConfigurationHasAnotherShape_ShouldKeepTheCauseOnly()
        {
            var escaped = Configuration.Replace("\n", "\\n", StringComparison.Ordinal);
            string[] texts =
            [
                $"unable to parse config:\n{Configuration}{Cause}",
                $"unable to parse config:\n{Configuration.Replace("\n", "\r\n", StringComparison.Ordinal)}{Cause}",
                // Start or end lost: Proxmox only reads the last characters of a log.
                $"{escaped[60..]}\"}}' failed - {Cause}",
                $"{Cause}: '{{\"conf\":\"{escaped}",
                $"{{\"message\":\"{Refusal.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"}}",
                $"{Cause} at line 3: {{ 'memory' => 2048, 'cores' => '2', 'cipassword' => '{Made} x', 'name' => 'web-demo', 'net0' => 'virtio,bridge=vmbr0', 'custom' => undef }}",
                $"{Cause}: {{\"memory\":\"2048\",\"cores\":2,\"cipassword\":\"{Made}\",\"name\":\"web-demo\",\"net0\":\"virtio\",\"ostype\":\"l26\"}}",
                $"command 'qm create 990100 --memory 2048 --cores 2 --name web-demo --net0 'virtio,bridge=vmbr0' --cipassword '{Made} x' --ostype l26' failed: {Cause}",
                $"POST memory=2048&cores=2&name=web-demo&cipassword={Made}&net0=virtio%2Cbridge%3Dvmbr0&ostype=l26 : {Cause}"
            ];
            Assert.Multiple(() =>
            {
                foreach (var text in texts)
                    Assert.That(ErrorText.Short(text), Does.Contain(Cause).And.Not.Contain(Made).And.Not.Contain("web-demo").And.Not.Contain("vmbr0")
                        .And.Not.Contain("demo%40"), text);
            });
        }

        void Clean_WhenAValueIsQuoted_ShouldReplaceIt()
        {
            string[] texts =
            [
                $"cipassword: {Made} two {Made}",
                $"cores: 2\ncipassword: {Made} two {Made}\nciuser: demo",
                $"\"conf\":\"cores: 2\\ncipassword: {Made} two\\nciuser: demo\"",
                $"sshkeys: ssh-ed25519%20AAAA{Made}%20demo",
                $"sshkeys=ssh-ed25519%20AAAA{Made}%20demo",
                $"ssh-public-keys: ssh-ed25519 AAAA{Made} demo",
                $"--cipassword {Made}",
                $"qm set 100 -cipassword {Made}",
                $"pct create 100 --password '{Made} {Made}' --cores 2",
                $"'password' => '{Made} {Made}',",
                $"{{\\\"password\\\":\\\"{Made} {Made}\\\"}}",
                $"password%3A%20{Made}",
                $"PVEAPIToken=demo@pve!app={Made}-secret",
                $"PBSAPIToken=demo@pbs!app:{Made}-secret",
                "apitoken 01234567-89ab-4cde-8f01-23456789abcd refused",
                $"Authorization: Bearer {Made}",
                $"PVEAuthCookie=PVE%3Ademo%40pam%3A65A1B2C3%3A%3A{Made}%3D%3D",
                $"got PVE:demo@pam:65A1B2C3::{Made}/x+y== back",
                $"PVEVNC:65A1B2C3::{Made}==",
                $"PBS:demo@pbs:65A1B2C3::{Made}==",
                $"vncticket={Made}", $"\"ticket\":\"{Made}\"", $"CSRFPreventionToken: 65A1B2C3:{Made}",
                $"mount -t cifs //192.0.2.5/share /mnt/x -o username=demo,password={Made}",
                $"https://demo:{Made}@192.0.2.5:8007/x failed",
                $"bad hash $5$salt${Made}", $"bad hash $6$rounds=5000$salt${Made}", $"bad hash $1$salt${Made}", $"bad hash $2b$12${Made}", $"bad hash $y$j9T$salt${Made}",
                $"key = AQ{Made}{new string('B', 29)}==",
                $"-----BEGIN OPENSSH PRIVATE KEY-----\n{Made}\n{Made}\n-----END OPENSSH PRIVATE KEY-----",
                $"-----BEGIN PRIVATE KEY-----\n{Made}"
            ];
            Assert.Multiple(() =>
            {
                foreach (var text in texts)
                    Assert.That(ErrorText.Clean(text), Does.Contain(AiExplainRules.SecretMask).And.Not.Contain(Made).And.Not.Contain("89abcd"), text);
                Assert.That(ErrorText.Clean($"mount failed: password={Made},vers=3.0: Permission denied"), Is.EqualTo("mount failed: password=<secret>,vers=3.0: Permission denied"));
            });
        }

        void Short_WhenTheMessageIsOrdinary_ShouldLeaveItAsIs()
        {
            string?[] texts =
            [
                null, "", "OK", "WARNINGS: 2", "job errors", "interrupted by signal", "migration aborted",
                "permission denied, password expired", "401 authentication failure", "Permission check failed (/vms/100, VM.Config.Cloudinit)",
                "Permission denied (publickey,password).", "invalid PVE ticket", "no such token 'app' for user 'demo@pve'",
                "Parameter verification failed. — password : value must be at least 5 characters long",
                "400 Parameter verification failed.\ncipassword: value does not match the regex pattern\nsshkeys: invalid format - invalid urlencoded string: x\nmemory: type check ('integer') failed - got 'x'",
                "password: property is missing and it is not optional",
                "storage migration for 'zfs_local:vm-100-disk-0' to storage 'nas' failed - cannot migrate from storage type 'zfspool' to 'nfs'",
                "command 'zfs snapshot rpool/data/vm-100-disk-0@__replicate_100-0_1700000000__' failed: exit code 1",
                "can't lock file '/var/lock/qemu-server/lock-100.conf' - got timeout",
                "Backup of VM 109 failed - backup owner check failed (bkp@pbs != root@pam)",
                "detected modified configuration - file changed by other user? Try again.",
                "unable to open file '/var/log/pve/tasks/3/UPID:pve1:00001234:00001234:6718A003:qmigrate:100:root@pam:' - No such file or directory"
            ];
            Assert.Multiple(() =>
            {
                foreach (var text in texts)
                    Assert.That(ErrorText.Short(text), Is.EqualTo(text));
            });
        }

        void Short_WhenTheTextIsLong_ShouldKeepBothEnds()
        {
            var shown = ErrorText.Short("disk is full: " + string.Concat(Enumerable.Repeat("😀 ", 3000)) + "rsync ended with code 11");

            Assert.That(shown, Has.Length.LessThanOrEqualTo(ErrorText.MaxLength).And.StartsWith("disk is full").And.EndsWith("rsync ended with code 11").And.Contain(ErrorText.Cut));
            Assert.That(() => new System.Text.UTF8Encoding(false, true).GetBytes(shown!), Throws.Nothing, "no half character: the database refuses it");
        }

        void Short_WhenAppliedTwice_ShouldNotChangeAnything()
        {
            foreach (var text in new[] { Refusal, Configuration, $"password={Made}; https://demo:{Made}@example.com", new string('x', 5000) })
                Assert.That(ErrorText.Short(ErrorText.Short(text)), Is.EqualTo(ErrorText.Short(text)));
        }

        void Clean_WhenTheTextIsHuge_ShouldStayFast()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var pattern in new[] { "memory: 1\n", "a: b\n", "memory: 1\\n", "{'memory' => ", "--memory 1 ", "memory=1&", "command '{", "PVE:", "://a:", "password", "$6$", "\n" })
                ErrorText.Clean(string.Concat(Enumerable.Repeat(pattern, 200_000 / pattern.Length)));
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)));
        }

        void ProxmoxError_WhenItsBodyQuotesAConfiguration_ShouldStayShort()
        {
            var body = System.Text.Json.JsonSerializer.Serialize(new { data = (string?)null, message = Refusal + "\n", errors = new { cipassword = "value does not match the regex pattern" } });

            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxErrorParser.Message("Internal Server Error", body), Does.Contain(Cause).And.Contain("cipassword : value does not match").And.Not.Contain(Made)
                    .And.Not.Contain("web-demo"));
                Assert.That(ProxmoxErrors.ProxmoxBody(body), Does.Contain("does not exist").And.Not.Contain(Made).And.Not.Contain("web-demo"));
            });
        }

        // The rules that read a cause in the text still find it, after the configuration is gone.
        void Reasons_WhenReadAfterTheRule_ShouldStillBeRecognized()
        {
            string After(string cause) => ErrorText.Short(Refusal.Replace(Cause, cause, StringComparison.Ordinal))!;
            Assert.Multiple(() =>
            {
                Assert.That(TaskExitRules.IsInterrupted(After("interrupted by signal")), Is.True);
                Assert.That(ProxmoxErrorParser.IsAlreadyExists(After("config file already exists")), Is.True);
                Assert.That(ProxmoxErrorParser.IsMissingTask(After("no such task")), Is.True);
                Assert.That(NodeKvmRules.IsGenericMigrationFailure(After("remote command failed with exit code 255")), Is.True);
                Assert.That(TaskDisplay.KnownCause(After("no space left on device")), Is.EqualTo(TaskDisplay.KnownCause("no space left on device")).And.Not.Null);
                Assert.That(EvacuationRetry.Certain(After("cannot migrate from storage type 'zfspool' to 'nfs'")), Is.EqualTo(EvacuationRetry.Certain("cannot migrate from storage type 'zfspool' to 'nfs'")));
                Assert.That(HaMigrationRules.FailureReason([$"2026-01-05 10:00:03 ERROR: migration aborted (duration 00:00:01): {Refusal}", "TASK ERROR: migration aborted"], "migration aborted"),
                    Is.EqualTo("error - tunnel command 'config' failed - " + Cause));
            });
        }

        void Stderr_WhenACommandPrintsAConfiguration_ShouldKeepTheCause() =>
            Assert.That(NodeSshRules.Stderr([.. Configuration.Split('\n'), Cause]), Does.EndWith(Cause).And.Not.Contain(Made).And.Not.Contain("scsihw"));
    }
}
