using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class PendingConfigParserTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Changes_WhenRealPendingResponseOfAVmThatNeverLeavesTheList_ShouldKeepOnlyWhatARestartApplies", Changes_WhenRealPendingResponseOfAVmThatNeverLeavesTheList_ShouldKeepOnlyWhatARestartApplies),
            ("Parse_WhenRealPendingResponse_ShouldReadValuesPendingAndDeletes", Parse_WhenRealPendingResponse_ShouldReadValuesPendingAndDeletes),
            ("Changes_WhenAKeyThatStillExistsIsDeletedOrReallyChanges_ShouldStillCount", Changes_WhenAKeyThatStillExistsIsDeletedOrReallyChanges_ShouldStillCount),
            ("Parse_WhenNotAnArray_ShouldBeEmpty", Parse_WhenNotAnArray_ShouldBeEmpty));

        void Changes_WhenRealPendingResponseOfAVmThatNeverLeavesTheList_ShouldKeepOnlyWhatARestartApplies()
        {
            // Proxmox VE 8 answer for a running VM cloned from a cloud-init template: everything is "pending" with nothing to reboot.
            // Cloud-init (ciuser, cipassword, ipconfig0, cicustom, sshkeys) only applies by regenerating its drive; net0 is written differently
            // (options in another order, MAC address in lowercase); "tags" and "description" are removed although they no longer exist;
            // "memory" is the only real change.
            var data = JsonDocument.Parse("""
                [
                  { "key": "name", "value": "web-01" },
                  { "key": "memory", "value": "4096", "pending": "8192" },
                  { "key": "cores", "value": 2, "pending": 2 },
                  { "key": "net0", "value": "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,tag=20,firewall=1", "pending": "virtio=bc:24:11:aa:bb:cc,firewall=1,bridge=vmbr0,tag=20" },
                  { "key": "scsi0", "value": "ceph-vm:vm-101-disk-0,discard=on,size=32G", "pending": "ceph-vm:vm-101-disk-0,size=32G,discard=on" },
                  { "key": "ciuser", "value": "ubuntu", "pending": "deploy" },
                  { "key": "cipassword", "value": "**********", "pending": "**********" },
                  { "key": "ipconfig0", "value": "ip=dhcp", "pending": "ip=10.30.0.21/24,gw=10.30.0.1" },
                  { "key": "cicustom", "pending": "user=local:snippets/user.yaml" },
                  { "key": "sshkeys", "value": "ssh-ed25519%20AAAA", "delete": 1 },
                  { "key": "tags", "delete": 1 },
                  { "key": "description", "pending": "" }
                ]
                """).RootElement;

            var changes = PendingConfigRules.Changes(PendingConfigParser.Parse(data), running: true);

            Assert.That(changes.Select(c => c.Key), Is.EqualTo(new[] { "memory" }));
        }

        void Parse_WhenRealPendingResponse_ShouldReadValuesPendingAndDeletes()
        {
            // Proxmox VE 8 answer: numbers or text depending on the key, delete at 1 (or 2: forced), added key without value.
            var data = JsonDocument.Parse("""
                [
                  { "key": "cores", "value": 2 },
                  { "key": "memory", "value": "8192", "pending": "16384" },
                  { "key": "net1", "value": "virtio=BC:24:11:03:00:02,bridge=vmbr1,tag=20", "delete": 1 },
                  { "key": "scsi1", "pending": "ceph-vm:vm-5001-disk-1,size=20G" },
                  { "key": "ide2", "value": "none,media=cdrom", "delete": 0 },
                  { "value": "sans clé" }
                ]
                """).RootElement;

            var items = PendingConfigParser.Parse(data);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Key), Is.EqualTo(new[] { "cores", "memory", "net1", "scsi1", "ide2" }));
                Assert.That(items[0], Is.EqualTo(new PendingConfigItem("cores", "2", null, false)));
                Assert.That(items[1].Pending, Is.EqualTo("16384"));
                Assert.That(items[2].Delete, Is.True);
                Assert.That(items[3].Value, Is.Null);
                Assert.That(items[4].Delete, Is.False);
            });
        }

        void Changes_WhenAKeyThatStillExistsIsDeletedOrReallyChanges_ShouldStillCount()
        {
            var data = JsonDocument.Parse("""
                [
                  { "key": "net1", "value": "virtio=BC:24:11:03:00:02,bridge=vmbr1,tag=20", "delete": 1 },
                  { "key": "net0", "value": "virtio=BC:24:11:03:00:01,bridge=vmbr0", "pending": "virtio=BC:24:11:03:00:01,bridge=vmbr0,tag=30" },
                  { "key": "scsi1", "pending": "ceph-vm:vm-5001-disk-1,size=20G" },
                  { "key": "agent", "value": "1", "pending": "0" }
                ]
                """).RootElement;

            var changes = PendingConfigRules.Changes(PendingConfigParser.Parse(data), running: true);

            Assert.That(changes.Select(c => c.Key), Is.EquivalentTo(new[] { "net0", "net1", "scsi1", "agent" }));
        }

        void Parse_WhenNotAnArray_ShouldBeEmpty() =>
            Assert.That(PendingConfigParser.Parse(JsonDocument.Parse("{}").RootElement), Is.Empty);
    }
}
