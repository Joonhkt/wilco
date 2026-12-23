using System.Globalization;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Entities;

/// <summary>My SSH keys: size of an RSA key, refusal of a personal key, merge with the keys of a clone's source.</summary>
[TestFixture]
public sealed class PersonalSshKeyRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PersonalKeyRefusal_WhenPasted_ShouldRefuseShortRsaAndUnreadableLines", PersonalKeyRefusal_WhenPasted_ShouldRefuseShortRsaAndUnreadableLines),
            ("MergeKeys_WhenAKeyIsAlreadyOnTheSource_ShouldAddOnlyTheOthers", MergeKeys_WhenAKeyIsAlreadyOnTheSource_ShouldAddOnlyTheOthers),
            ("PersonalKeyRefusal_WhenTwoKeysOrOptionsArePasted_ShouldSaySo", PersonalKeyRefusal_WhenTwoKeysOrOptionsArePasted_ShouldSaySo),
            ("PersonalKeyRefusal_WhenTheNameExceedsTheStoredLength_ShouldRefuseWithTheMax", PersonalKeyRefusal_WhenTheNameExceedsTheStoredLength_ShouldRefuseWithTheMax),
            ("RsaBits_WhenAnRsaKeyIsPasted_ShouldReadItsSize (1024)", () => RsaBits_WhenAnRsaKeyIsPasted_ShouldReadItsSize(1024)),
            ("RsaBits_WhenAnRsaKeyIsPasted_ShouldReadItsSize (2048)", () => RsaBits_WhenAnRsaKeyIsPasted_ShouldReadItsSize(2048)),
            ("RsaBits_WhenAnRsaKeyIsPasted_ShouldReadItsSize (4096)", () => RsaBits_WhenAnRsaKeyIsPasted_ShouldReadItsSize(4096)));

        void PersonalKeyRefusal_WhenTwoKeysOrOptionsArePasted_ShouldSaySo()
        {
            var first = SshKeyLines.Ed25519("moi@poste");
            var second = SshKeyLines.Ed25519("moi@portable", 2);
            var blob = first.Split(' ')[1];

            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.PersonalKeyRefusal(first + "\n" + second), Is.EqualTo(Messages.SshKey_OneKeyPerAdd), "deux lignes collées");
                Assert.That(CloudInitRules.PersonalKeyRefusal(first + " " + second), Is.EqualTo(Messages.SshKey_OneKeyPerAdd), "deux clés sur une ligne");
                Assert.That(CloudInitRules.PersonalKeyRefusal("command=\"/usr/bin/backup --all, now\",no-pty " + first),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.SshKey_OptionsBefore, "command=, no-pty", "ssh-ed25519")), "options nommées, valeurs tues");
                Assert.That(CloudInitRules.PersonalKeyRefusal(first), Is.Null);
                Assert.That(CloudInitRules.ParseKey(first)!.Name, Is.EqualTo("moi@poste"), "le toast montre le nom et l'empreinte, jamais la clé");
                Assert.That(CloudInitRules.ParseKey(first)!.Name, Does.Not.Contain(blob));
            });
        }

        void PersonalKeyRefusal_WhenTheNameExceedsTheStoredLength_ShouldRefuseWithTheMax() =>
            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.PersonalKeyRefusal(SshKeyLines.Ed25519(new string('n', 128))), Is.Null, "128 caractères : accepté");
                Assert.That(CloudInitRules.PersonalKeyRefusal(SshKeyLines.Ed25519(new string('n', 129))), Does.Contain("128"), "129 caractères : refusé avec le maximum");
            });

        void PersonalKeyRefusal_WhenPasted_ShouldRefuseShortRsaAndUnreadableLines() =>
            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.PersonalKeyRefusal(SshKeyLines.Rsa(1024, "vieux")), Does.Contain("1024").Or.Contain("1 024"));
                Assert.That(CloudInitRules.PersonalKeyRefusal("pas une clé"), Is.Not.Null);
                Assert.That(CloudInitRules.PersonalKeyRefusal("ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAAAgQDF tronquée"), Is.Not.Null, "blob RSA coupé");
                Assert.That(CloudInitRules.PersonalKeyRefusal(SshKeyLines.Rsa(4096, "bureau")), Is.Null);
                Assert.That(CloudInitRules.PersonalKeyRefusal(SshKeyLines.Ed25519("portable")), Is.Null);
                Assert.That(CloudInitRules.PersonalKeyRefusal("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExemple moi@poste"), Is.Not.Null, "clé d'exemple tronquée");
                Assert.That(CloudInitRules.RsaBits(SshKeyLines.Ed25519("portable")), Is.Null);
            });

        void MergeKeys_WhenAKeyIsAlreadyOnTheSource_ShouldAddOnlyTheOthers()
        {
            var source = CloudInitRules.ParseKey(SshKeyLines.Ed25519("equipe", 7))!;
            var mine = SshKeyLines.Ed25519("portable", 9);

            var merged = CloudInitRules.MergeKeys([source], [mine, SshKeyLines.Ed25519("equipe-copie", 7), "illisible"]);

            Assert.That(merged, Is.EqualTo(new[] { source.Line, mine }));
        }

        void RsaBits_WhenAnRsaKeyIsPasted_ShouldReadItsSize(int bits) =>
            Assert.That(CloudInitRules.RsaBits(SshKeyLines.Rsa(bits, "moi@poste")), Is.EqualTo(bits));
    }
}
