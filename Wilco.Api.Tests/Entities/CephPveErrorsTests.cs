using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Known Proxmox errors for Ceph, on real messages and their fix.</summary>
[TestFixture]
public sealed class CephPveErrorsTests
{
    private static readonly (string message, CephKnownError expected)[] Classify_ShouldRecognizeTheKnownProxmoxErrorsWithACauseAndASolutionCases =
    [
        ("monitor address '192.0.2.13' already in use", CephKnownError.MonitorAddressInUse),
        ("monitor address 192.0.2.13 already in use\n", CephKnownError.MonitorAddressInUse),
        ("ceph manager directory '/var/lib/ceph/mgr/ceph-pve-demo1' already exists", CephKnownError.ManagerDirExists),
        ("monitor directory '/var/lib/ceph/mon/ceph-pve-demo3' already exists", CephKnownError.MonitorDirExists),
        ("monitor 'pve-demo3' already exists", CephKnownError.MonitorExists),
        ("no such monitor id 'pve-demo3'", CephKnownError.NoSuchMonitor),
        ("No address from ceph public network (10.9.0.0/24) found on node 'pve-demo2'. Check your network config.", CephKnownError.NoNetworkAddress),
        ("binary not installed: '/usr/bin/ceph-mon'", CephKnownError.NotInstalled),
        ("not initialized - please run 'pveceph init' first", CephKnownError.NotInitialized),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Classify_ShouldRecognizeTheKnownProxmoxErrorsWithACauseAndASolution", Classify_ShouldRecognizeTheKnownProxmoxErrorsWithACauseAndASolution),
            ("Classify_ShouldLeaveUnknownMessagesAsTheyAre", Classify_ShouldLeaveUnknownMessagesAsTheyAre));

        void Classify_ShouldRecognizeTheKnownProxmoxErrorsWithACauseAndASolution()
        {
            var fautes = new List<string>();
            foreach (var (message, expected) in Classify_ShouldRecognizeTheKnownProxmoxErrorsWithACauseAndASolutionCases)
            {
                try { Check(message, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({message}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string message, CephKnownError expected)
            {
                var help = CephPveErrors.Classify(message);

                Assert.Multiple(() =>
                {
                    Assert.That(help?.Error, Is.EqualTo(expected));
                    Assert.That(help!.Cause, Is.Not.Empty);
                    Assert.That(help.Solution, Is.Not.Empty);
                    Assert.That(CephPveErrors.Explain(message), Does.StartWith(message.TrimEnd()).And.Contain(help.Solution));
                });
            }
        }

        void Classify_ShouldLeaveUnknownMessagesAsTheyAre()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPveErrors.Classify("rados_connect failed - Connection timed out"), Is.Null);
                Assert.That(CephPveErrors.Classify(null), Is.Null);
                Assert.That(CephPveErrors.Explain("rados_connect failed"), Is.EqualTo("rados_connect failed"));
            });
        }
    }
}
