using Wilco.Connecteur.Bmc;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     IPMI 2.0 on the network (RMCP+, suite 3), pure core: messages and checksums, out-of-session packets, session opening (fields
///     in place, RAKP codes on the bytes of the standard), keys, encryption and signature (round trip, altered packet refused). The complete
///     run against the fake IPMI (also reached by ipmitool) is in NodeHardwareIntegrationTests.
/// </summary>
[TestFixture]
[SuppressMessage("Security", "CA5350", Justification = "HMAC-SHA1 est imposé par l'IPMI 2.0 (suite 3) : les valeurs attendues sont recalculées ici.")]
public sealed class IpmiPacketsTests
{
    private static readonly byte[] _Iv = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();

    private static byte[] Hmac(byte[] key, byte[] data) => HMACSHA1.HashData(key, data);

    private static IpmiSessionKeys Keys() =>
        IpmiPackets.Keys(IpmiPackets.UserKey("calvin"), new byte[16], Enumerable.Repeat((byte)7, 16).ToArray(), 0x14, "root");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AuthCodes_ShouldSignTheFieldsOfTheStandardInItsOrder", AuthCodes_ShouldSignTheFieldsOfTheStandardInItsOrder),
            ("RmcpPlus_WhenSigned_ShouldBeReadBackAndRefusedOnceAltered", RmcpPlus_WhenSigned_ShouldBeReadBackAndRefusedOnceAltered),
            ("Response_WhenChecksumsHold_ShouldGiveCompletionAndData", Response_WhenChecksumsHold_ShouldGiveCompletionAndData),
            ("Replies_WhenRefused_ShouldGiveTheirStatus", Replies_WhenRefused_ShouldGiveTheirStatus),
            ("OpenSessionRequest_WhenBuilt_ShouldProposeCipherSuite3", OpenSessionRequest_WhenBuilt_ShouldProposeCipherSuite3),
            ("Rakp1_WhenBuilt_ShouldCarryRandomRoleAndName", Rakp1_WhenBuilt_ShouldCarryRandomRoleAndName),
            ("Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad (0)", () => Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad(0)),
            ("Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad (10)", () => Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad(10)),
            ("Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad (15)", () => Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad(15)),
            ("Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad (16)", () => Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad(16)),
            ("Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad (31)", () => Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad(31)),
            ("V15_WhenWrapped_ShouldGiveBackTheMessage", V15_WhenWrapped_ShouldGiveBackTheMessage),
            ("Request_WhenBuilt_ShouldCarryAddressesSequenceAndValidChecksums", Request_WhenBuilt_ShouldCarryAddressesSequenceAndValidChecksums));

        void AuthCodes_ShouldSignTheFieldsOfTheStandardInItsOrder()
        {
            var key = IpmiPackets.UserKey("calvin");
            var rm = Enumerable.Repeat((byte)1, 16).ToArray();
            var rc = Enumerable.Repeat((byte)2, 16).ToArray();
            var guid = Enumerable.Repeat((byte)3, 16).ToArray();
            byte[] sidm = [0x11, 0x22, 0x33, 0x44];
            byte[] sidc = [0x55, 0x66, 0x77, 0x08];
            byte[] name = [.. "root"u8];

            Assert.Multiple(() =>
            {
                Assert.That(key, Is.EqualTo(Encoding.UTF8.GetBytes("calvin").Concat(new byte[14])), "mot de passe complété de zéros jusqu'à 20 octets");
                Assert.That(IpmiPackets.Rakp2AuthCode(key, 0x44332211, 0x08776655, rm, rc, guid, 0x14, "root"),
                    Is.EqualTo(Hmac(key, [.. sidm, .. sidc, .. rm, .. rc, .. guid, 0x14, 4, .. name])));
                Assert.That(IpmiPackets.Rakp3AuthCode(key, rc, 0x44332211, 0x14, "root"), Is.EqualTo(Hmac(key, [.. rc, .. sidm, 0x14, 4, .. name])));
                var keys = IpmiPackets.Keys(key, rm, rc, 0x14, "root");
                var sik = Hmac(key, [.. rm, .. rc, 0x14, 4, .. name]);
                Assert.That(keys.Sik, Is.EqualTo(sik));
                Assert.That(keys.K1, Is.EqualTo(Hmac(sik, Enumerable.Repeat((byte)1, 20).ToArray())));
                Assert.That(keys.K2, Is.EqualTo(Hmac(sik, Enumerable.Repeat((byte)2, 20).ToArray())));
                Assert.That(IpmiPackets.Rakp4Check(keys, rm, 0x08776655, guid), Is.EqualTo(Hmac(sik, [.. rm, .. sidc, .. guid])[..12]));
                Assert.That(keys.ToString(), Does.Not.Contain(Convert.ToHexString(keys.Sik)));
            });
        }

        void RmcpPlus_WhenSigned_ShouldBeReadBackAndRefusedOnceAltered()
        {
            var keys = Keys();
            var message = IpmiPackets.Request(IpmiPackets.NetFnChassis, IpmiPackets.CmdGetChassisStatus, 1, []);
            var packet = IpmiPackets.RmcpPlus(IpmiPackets.PayloadIpmi, 0x0BADCAFE, 7, message, keys, _Iv);
            var altered = packet.ToArray();
            altered[20] ^= 0x40;

            var read = IpmiPackets.Read(packet, keys);
            Assert.Multiple(() =>
            {
                Assert.That(packet[5], Is.EqualTo(0xC0), "chiffré et signé");
                Assert.That((packet.Length - 4 - 12) % 4, Is.Zero, "bourrage d'intégrité : un multiple de 4 octets");
                Assert.That(read, Is.Not.Null);
                Assert.That((read!.PayloadType, read.SessionId, read.Sequence), Is.EqualTo(((byte)0x00, 0x0BADCAFEu, 7u)));
                Assert.That(read.Payload, Is.EqualTo(message));
                Assert.That(IpmiPackets.Read(altered, keys), Is.Null, "signature fausse");
                Assert.That(IpmiPackets.Read(IpmiPackets.RmcpPlus(IpmiPackets.PayloadIpmi, 1, 1, message), keys), Is.Null, "en clair alors qu'une session est ouverte");
                Assert.That(IpmiPackets.Read(packet, IpmiPackets.Keys(IpmiPackets.UserKey("autre"), new byte[16], new byte[16], 0x14, "root")), Is.Null, "autre clé");
            });
        }

        void Response_WhenChecksumsHold_ShouldGiveCompletionAndData()
        {
            // Card's response to Get Chassis Status (no. 3): powered on.
            byte[] message = [0x81, 0x04, 0x00, 0x20, 0x0C, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00];
            message[2] = IpmiPackets.Checksum(message.AsSpan(0, 2));
            message[^1] = 0;
            var withSum = message.Take(message.Length - 1).Append(IpmiPackets.Checksum(message.AsSpan(3, message.Length - 4))).ToArray();
            var broken = withSum.ToArray();
            broken[7] ^= 0x01;

            var response = IpmiPackets.Response(withSum);
            Assert.Multiple(() =>
            {
                Assert.That(response, Is.Not.Null);
                Assert.That((response!.NetFn, response.Sequence, response.Command, response.Completion), Is.EqualTo(((byte)0x01, (byte)3, (byte)0x01, (byte)0x00)));
                Assert.That(response.Data, Is.EqualTo(new byte[] { 0x01, 0x00, 0x00 }));
                Assert.That(IpmiPackets.Response(broken), Is.Null, "somme fausse");
            });
        }

        void Replies_WhenRefused_ShouldGiveTheirStatus()
        {
            byte[] refused = [0, 0x0D, 0, 0, 0x01, 0x00, 0x00, 0x00];

            Assert.Multiple(() =>
            {
                Assert.That(IpmiPackets.OpenSessionReply(refused)!.Status, Is.EqualTo(0x0D));
                Assert.That(IpmiPackets.Rakp2(refused)!.Status, Is.EqualTo(0x0D));
                Assert.That(IpmiPackets.Rakp4(refused)!.Status, Is.EqualTo(0x0D));
                Assert.That(IpmiPackets.AccountRefused(0x0D), Is.True);
                Assert.That(IpmiPackets.RoleRefused(0x09), Is.True);
                Assert.That(IpmiPackets.Rakp2([0, 0, 0, 0, 1, 0, 0, 0, 9]), Is.Null, "réponse tronquée");
            });
        }

        void OpenSessionRequest_WhenBuilt_ShouldProposeCipherSuite3()
        {
            var payload = IpmiPackets.OpenSessionRequest(9, IpmiPackets.PrivilegeAdministrator, 0xA1B2C3D4);

            Assert.Multiple(() =>
            {
                Assert.That(payload, Has.Length.EqualTo(32));
                Assert.That((payload[0], payload[1]), Is.EqualTo(((byte)9, (byte)0x04)));
                Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4)), Is.EqualTo(0xA1B2C3D4));
                Assert.That(new[] { payload[8], payload[16], payload[24] }, Is.EqualTo(new byte[] { 0x00, 0x01, 0x02 }), "authentification, intégrité, confidentialité");
                Assert.That(new[] { payload[12], payload[20], payload[28] }, Is.EqualTo(new byte[] { 0x01, 0x01, 0x01 }), "RAKP-HMAC-SHA1, HMAC-SHA1-96, AES-CBC-128");
            });
        }

        void Rakp1_WhenBuilt_ShouldCarryRandomRoleAndName()
        {
            var random = Enumerable.Range(0, 16).Select(i => (byte)(0xA0 + i)).ToArray();
            var payload = IpmiPackets.Rakp1(1, 0x01020304, random, 0x14, "ADMIN");

            Assert.Multiple(() =>
            {
                Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4)), Is.EqualTo(0x01020304u));
                Assert.That(payload[8..24], Is.EqualTo(random));
                Assert.That((payload[24], payload[27]), Is.EqualTo(((byte)0x14, (byte)5)));
                Assert.That(Encoding.ASCII.GetString(payload, 28, 5), Is.EqualTo("ADMIN"));
            });
        }

        void Encrypt_WhenDecrypted_ShouldGiveBackTheDataWithoutItsPad(int length)
        {
            var data = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
            var key = Keys().AesKey;

            var body = IpmiPackets.Encrypt(data, key, _Iv);

            Assert.Multiple(() =>
            {
                Assert.That(body.Length % 16, Is.Zero);
                Assert.That(body[..16], Is.EqualTo(_Iv), "vecteur en tête");
                Assert.That(IpmiPackets.Decrypt(body, key), Is.EqualTo(data));
            });
        }

        void V15_WhenWrapped_ShouldGiveBackTheMessage()
        {
            var message = IpmiPackets.Request(IpmiPackets.NetFnApp, IpmiPackets.CmdGetChannelAuthCapabilities, 0, [0x8E, 0x04]);
            var packet = IpmiPackets.V15(message);

            Assert.Multiple(() =>
            {
                Assert.That(packet.Take(5), Is.EqualTo(new byte[] { 0x06, 0x00, 0xFF, 0x07, 0x00 }), "RMCP, type d'authentification « aucun »");
                Assert.That(IpmiPackets.V15Message(packet), Is.EqualTo(message));
                Assert.That(IpmiPackets.V15Message(IpmiPackets.RmcpPlus(IpmiPackets.PayloadIpmi, 0, 0, message)), Is.Null, "pas un paquet 1.5");
            });
        }

        void Request_WhenBuilt_ShouldCarryAddressesSequenceAndValidChecksums()
        {
            var message = IpmiPackets.Request(IpmiPackets.NetFnChassis, IpmiPackets.CmdChassisControl, 5, [IpmiPackets.ChassisSoftShutdown]);

            Assert.Multiple(() =>
            {
                Assert.That(message, Is.EqualTo(new byte[] { 0x20, 0x00, 0xE0, 0x81, 0x14, 0x02, 0x05, 0x64 }));
                Assert.That(message.Take(3).Sum(b => b) % 256, Is.Zero, "première somme");
                Assert.That(message.Skip(3).Sum(b => b) % 256, Is.Zero, "seconde somme");
            });
        }
    }
}
