using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.Connecteur.Bmc;

/// <summary>Keys of an IPMI 2.0 session (RAKP-HMAC-SHA1): SIK, then K1 (integrity, HMAC-SHA1-96) and K2 (encryption, AES-CBC-128).</summary>
internal sealed record IpmiSessionKeys(byte[] Sik, byte[] K1, byte[] K2)
{
    /// <summary>AES-128 key: the first 16 bytes of K2.</summary>
    public byte[] AesKey => K2[..16];

    /// <summary>Never the keys, even in a log.</summary>
    public override string ToString() => $"{nameof(IpmiSessionKeys)} {{ *** }}";
}

/// <summary>RMCP+ (IPMI 2.0) packet read: payload type, session, sequence number, payload in clear.</summary>
internal sealed record IpmiPacket(byte PayloadType, uint SessionId, uint Sequence, byte[] Payload);

/// <summary>Response to an IPMI message: network function, request number, command, completion code, data.</summary>
internal sealed record IpmiResponse(byte NetFn, byte Sequence, byte Command, byte Completion, byte[] Data);

/// <summary>"Open Session" response: status, sessions (console, card), granted privilege, retained algorithms.</summary>
internal sealed record IpmiOpenSessionReply(byte Tag, byte Status, byte Privilege, uint ConsoleSessionId, uint BmcSessionId, byte Authentication, byte Integrity,
    byte Confidentiality);

/// <summary>RAKP message 2: status, console session, random number and GUID of the card, authentication code.</summary>
internal sealed record IpmiRakp2(byte Tag, byte Status, uint ConsoleSessionId, byte[] BmcRandom, byte[] BmcGuid, byte[] AuthCode);

/// <summary>RAKP message 4: status, console session, integrity check value (12 bytes).</summary>
internal sealed record IpmiRakp4(byte Tag, byte Status, uint ConsoleSessionId, byte[] IntegrityCheck);

/// <summary>
///     IPMI 2.0 over the network (RMCP+, "lanplus"), tested pure core: RMCP and session headers, IPMI messages and their checksums,
///     session opening (Open Session, RAKP 1 to 4 with RAKP-HMAC-SHA1), session keys (SIK, K1, K2), HMAC-SHA1-96 integrity and
///     AES-CBC-128 encryption (cipher suite 3, the most widespread, old servers included). The client
///     (<c>IpmiClient</c>) only does the UDP exchange.
/// </summary>
[SuppressMessage("Security", "CA5350", Justification = "HMAC-SHA1 est imposé par l'IPMI 2.0 (suite de chiffrement 3), celle des vieux serveurs.")]
internal static class IpmiPackets
{
    /// <summary>Address of the card (BMC) and remote software ("remote console software ID").</summary>
    public const byte BmcAddress = 0x20;

    public const byte ConsoleAddress = 0x81;

    /// <summary>Types de charge RMCP+.</summary>
    public const byte PayloadIpmi = 0x00;

    public const byte PayloadOpenSessionRequest = 0x10;
    public const byte PayloadOpenSessionResponse = 0x11;
    public const byte PayloadRakp1 = 0x12;
    public const byte PayloadRakp2 = 0x13;
    public const byte PayloadRakp3 = 0x14;
    public const byte PayloadRakp4 = 0x15;

    /// <summary>Network functions (requests; the response is the next one) and commands used.</summary>
    public const byte NetFnChassis = 0x00;

    public const byte NetFnApp = 0x06;

    /// <summary>Storage (SEL): Get SEL Info, Get SEL Entry (card event log, read-only).</summary>
    public const byte NetFnStorage = 0x0A;
    public const byte CmdGetSelInfo = 0x40;
    public const byte CmdGetSelEntry = 0x43;

    /// <summary>Last record of the SEL ("next record ID" after the last one).</summary>
    public const ushort SelLastRecord = 0xFFFF;
    public const byte CmdGetChassisStatus = 0x01;
    public const byte CmdChassisControl = 0x02;
    public const byte CmdGetChannelAuthCapabilities = 0x38;
    public const byte CmdSetSessionPrivilege = 0x3B;
    public const byte CmdCloseSession = 0x3C;

    /// <summary>Chassis Control: power on, clean shutdown (ACPI, like a short press on the button).</summary>
    public const byte ChassisPowerUp = 0x01;

    public const byte ChassisSoftShutdown = 0x05;

    /// <summary>Chassis Control "power cycle": power off then on again (frozen node).</summary>
    public const byte ChassisPowerCycle = 0x02;

    /// <summary>Privileges: operator (power), administrator.</summary>
    public const byte PrivilegeOperator = 0x03;

    public const byte PrivilegeAdministrator = 0x04;

    /// <summary>RAKP 1: lookup of the account by its name only (like ipmitool), bit added to the requested privilege.</summary>
    public const byte NameOnlyLookup = 0x10;

    /// <summary>Algorithms of suite 3: RAKP-HMAC-SHA1, HMAC-SHA1-96, AES-CBC-128.</summary>
    public const byte AuthHmacSha1 = 0x01;

    public const byte IntegrityHmacSha196 = 0x01;
    public const byte ConfidentialityAesCbc128 = 0x01;

    private const byte AuthTypeRmcpPlus = 0x06;
    private const byte Encrypted = 0x80;
    private const byte Authenticated = 0x40;
    private const int AuthCodeLength = 12;
    private const int KeyLength = 20;
    private static readonly byte[] _Rmcp = [0x06, 0x00, 0xFF, 0x07];

    // --- Messages IPMI ---

    /// <summary>IPMI checksum: two's complement of the sum of the bytes.</summary>
    public static byte Checksum(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        foreach (var b in bytes)
            sum += b;
        return (byte)-sum;
    }

    /// <summary>IPMI request (LAN format): card, network function, checksum, console, request number (6 bits), command, data, checksum.</summary>
    public static byte[] Request(byte netFn, byte command, byte sequence, ReadOnlySpan<byte> data)
    {
        var message = new byte[7 + data.Length];
        message[0] = BmcAddress;
        message[1] = (byte)(netFn << 2);
        message[2] = Checksum(message.AsSpan(0, 2));
        message[3] = ConsoleAddress;
        message[4] = (byte)((sequence & 0x3F) << 2);
        message[5] = command;
        data.CopyTo(message.AsSpan(6));
        message[^1] = Checksum(message.AsSpan(3, message.Length - 4));
        return message;
    }

    /// <summary>IPMI response read (checksums verified); null: message too short or wrong checksum.</summary>
    public static IpmiResponse? Response(ReadOnlySpan<byte> message)
    {
        if (message.Length < 8 || Checksum(message[..2]) != message[2] || Checksum(message[3..^1]) != message[^1])
            return null;
        return new IpmiResponse((byte)(message[1] >> 2), (byte)(message[4] >> 2), message[5], message[6], message[7..^1].ToArray());
    }

    // --- Paquets ---

    /// <summary>IPMI 1.5 packet outside a session (Get Channel Authentication Capabilities): RMCP, type "none", session 0, length, message.</summary>
    public static byte[] V15(ReadOnlySpan<byte> message)
    {
        var packet = new byte[_Rmcp.Length + 10 + message.Length];
        _Rmcp.CopyTo(packet, 0);
        packet[_Rmcp.Length + 9] = (byte)message.Length;
        message.CopyTo(packet.AsSpan(_Rmcp.Length + 10));
        return packet;
    }

    /// <summary>Message of an IPMI 1.5 packet outside a session; null: something else.</summary>
    public static byte[]? V15Message(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < _Rmcp.Length + 10 || !packet[..4].SequenceEqual(_Rmcp) || packet[4] != 0x00)
            return null;
        var length = packet[_Rmcp.Length + 9];
        return packet.Length < _Rmcp.Length + 10 + length ? null : packet.Slice(_Rmcp.Length + 10, length).ToArray();
    }

    /// <summary>
    ///     RMCP+ packet: session header (type, card session, sequence), payload encrypted (AES-CBC-128, vector <paramref name="iv" />)
    ///     and signed (HMAC-SHA1-96 with K1) when <paramref name="keys" /> is given; in clear otherwise (session opening).
    /// </summary>
    public static byte[] RmcpPlus(byte payloadType, uint sessionId, uint sequence, ReadOnlySpan<byte> payload, IpmiSessionKeys? keys = null,
        ReadOnlySpan<byte> iv = default)
    {
        var body = keys is null ? payload.ToArray() : Encrypt(payload, keys.AesKey, iv);
        var type = keys is null ? payloadType : (byte)(payloadType | Encrypted | Authenticated);
        using var stream = new MemoryStream();
        stream.Write(_Rmcp);
        var session = new byte[12 + body.Length];
        session[0] = AuthTypeRmcpPlus;
        session[1] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(session.AsSpan(2), sessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(session.AsSpan(6), sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(session.AsSpan(10), (ushort)body.Length);
        body.CopyTo(session, 12);
        if (keys is null)
        {
            stream.Write(session);
            return stream.ToArray();
        }

        // Integrity padding: from the session header to "Next Header" included, a multiple of 4 bytes.
        var pad = (4 - (session.Length + 2) % 4) % 4;
        var signed = new byte[session.Length + pad + 2];
        session.CopyTo(signed, 0);
        signed.AsSpan(session.Length, pad).Fill(0xFF);
        signed[^2] = (byte)pad;
        signed[^1] = 0x07;
        stream.Write(signed);
        stream.Write(HMACSHA1.HashData(keys.K1, signed).AsSpan(0, AuthCodeLength));
        return stream.ToArray();
    }

    /// <summary>
    ///     RMCP+ packet read: signature verified and payload decrypted with <paramref name="keys" /> (encrypted and signed packet required as
    ///     soon as they are given); null: unreadable packet, unsigned or wrong signature.
    /// </summary>
    public static IpmiPacket? Read(ReadOnlySpan<byte> packet, IpmiSessionKeys? keys = null)
    {
        if (packet.Length < 16 || !packet[..4].SequenceEqual(_Rmcp) || packet[4] != AuthTypeRmcpPlus)
            return null;
        var session = packet[4..];
        var type = session[1];
        var length = BinaryPrimitives.ReadUInt16LittleEndian(session[10..]);
        if (session.Length < 12 + length)
            return null;
        var body = session.Slice(12, length);
        var secured = (type & (Encrypted | Authenticated)) == (Encrypted | Authenticated);
        if (keys is not null)
        {
            if (!secured)
                return null;
            var pad = (4 - (12 + length + 2) % 4) % 4;
            var signedLength = 12 + length + pad + 2;
            if (session.Length < signedLength + AuthCodeLength)
                return null;
            var expected = HMACSHA1.HashData(keys.K1, session[..signedLength]).AsSpan(0, AuthCodeLength);
            if (!CryptographicOperations.FixedTimeEquals(expected, session.Slice(signedLength, AuthCodeLength)))
                return null;
            var plain = Decrypt(body, keys.AesKey);
            if (plain is null)
                return null;
            return new IpmiPacket((byte)(type & 0x3F), BinaryPrimitives.ReadUInt32LittleEndian(session[2..]), BinaryPrimitives.ReadUInt32LittleEndian(session[6..]),
                plain);
        }

        return (type & Encrypted) != 0
            ? null
            : new IpmiPacket((byte)(type & 0x3F), BinaryPrimitives.ReadUInt32LittleEndian(session[2..]), BinaryPrimitives.ReadUInt32LittleEndian(session[6..]),
                body.ToArray());
    }

    /// <summary>AES-CBC-128: vector first, then the data followed by the IPMI padding (1, 2, 3… then its length), without AES padding.</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> data, byte[] key, ReadOnlySpan<byte> iv)
    {
        if (iv.Length != 16)
            throw new ArgumentException("IV de 16 octets attendu.", nameof(iv));
        var pad = (16 - (data.Length + 1) % 16) % 16;
        var plain = new byte[data.Length + pad + 1];
        data.CopyTo(plain);
        for (var i = 0; i < pad; i++)
            plain[data.Length + i] = (byte)(i + 1);
        plain[^1] = (byte)pad;
        using var aes = Aes.Create();
        aes.Key = key;
        var cipher = aes.EncryptCbc(plain, iv, PaddingMode.None);
        return [.. iv, .. cipher];
    }

    /// <summary>Decrypted data (IPMI padding removed); null: wrong length or padding.</summary>
    public static byte[]? Decrypt(ReadOnlySpan<byte> body, byte[] key)
    {
        if (body.Length < 32 || body.Length % 16 != 0)
            return null;
        using var aes = Aes.Create();
        aes.Key = key;
        var plain = aes.DecryptCbc(body[16..], body[..16], PaddingMode.None);
        var pad = plain[^1];
        return pad >= plain.Length ? null : plain[..^(pad + 1)];
    }

    // --- Ouverture de session ---

    /// <summary>Open Session Request: tag, requested privilege, console session, proposals of suite 3.</summary>
    public static byte[] OpenSessionRequest(byte tag, byte privilege, uint consoleSessionId)
    {
        var payload = new byte[32];
        payload[0] = tag;
        payload[1] = privilege;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), consoleSessionId);
        Algorithm(payload.AsSpan(8), 0x00, AuthHmacSha1);
        Algorithm(payload.AsSpan(16), 0x01, IntegrityHmacSha196);
        Algorithm(payload.AsSpan(24), 0x02, ConfidentialityAesCbc128);
        return payload;
    }

    private static void Algorithm(Span<byte> target, byte kind, byte algorithm)
    {
        target[0] = kind;
        target[3] = 0x08;
        target[4] = algorithm;
    }

    public static IpmiOpenSessionReply? OpenSessionReply(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8)
            return null;
        if (payload[1] != 0)
            return new IpmiOpenSessionReply(payload[0], payload[1], 0, BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]), 0, 0, 0, 0);
        return payload.Length < 36
            ? null
            : new IpmiOpenSessionReply(payload[0], payload[1], payload[2], BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]),
                BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]), payload[16], payload[24], payload[32]);
    }

    /// <summary>RAKP 1: card session, console random number, requested role (lookup by name), account.</summary>
    public static byte[] Rakp1(byte tag, uint bmcSessionId, ReadOnlySpan<byte> consoleRandom, byte role, string username)
    {
        var name = Encoding.UTF8.GetBytes(username);
        var payload = new byte[28 + name.Length];
        payload[0] = tag;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), bmcSessionId);
        consoleRandom.CopyTo(payload.AsSpan(8));
        payload[24] = role;
        payload[27] = (byte)name.Length;
        name.CopyTo(payload, 28);
        return payload;
    }

    public static IpmiRakp2? Rakp2(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8)
            return null;
        if (payload[1] != 0)
            return new IpmiRakp2(payload[0], payload[1], BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]), [], [], []);
        return payload.Length < 40 + KeyLength
            ? null
            : new IpmiRakp2(payload[0], payload[1], BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]), payload[8..24].ToArray(), payload[24..40].ToArray(),
                payload[40..].ToArray());
    }

    /// <summary>RAKP 3: status 0, card session, console authentication code.</summary>
    public static byte[] Rakp3(byte tag, uint bmcSessionId, ReadOnlySpan<byte> authCode)
    {
        var payload = new byte[8 + authCode.Length];
        payload[0] = tag;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), bmcSessionId);
        authCode.CopyTo(payload.AsSpan(8));
        return payload;
    }

    public static IpmiRakp4? Rakp4(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8)
            return null;
        return payload[1] != 0 || payload.Length >= 8 + AuthCodeLength
            ? new IpmiRakp4(payload[0], payload[1], BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]),
                payload[1] != 0 ? [] : payload.Slice(8, AuthCodeLength).ToArray())
            : null;
    }

    /// <summary>Account key (K_UID): the password, 20 bytes at most, padded with zeros.</summary>
    public static byte[] UserKey(string password)
    {
        var key = new byte[KeyLength];
        var bytes = Encoding.UTF8.GetBytes(password);
        bytes.AsSpan(0, Math.Min(bytes.Length, KeyLength)).CopyTo(key);
        return key;
    }

    /// <summary>Code expected in RAKP 2: HMAC_KUID(SIDm, SIDc, Rm, Rc, GUIDc, ROLEm, ULENGTHm, UNAMEm).</summary>
    public static byte[] Rakp2AuthCode(byte[] userKey, uint consoleSessionId, uint bmcSessionId, ReadOnlySpan<byte> consoleRandom, ReadOnlySpan<byte> bmcRandom,
        ReadOnlySpan<byte> bmcGuid, byte role, string username)
    {
        var name = Encoding.UTF8.GetBytes(username);
        var data = new byte[4 + 4 + 16 + 16 + 16 + 2 + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, consoleSessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), bmcSessionId);
        consoleRandom.CopyTo(data.AsSpan(8));
        bmcRandom.CopyTo(data.AsSpan(24));
        bmcGuid.CopyTo(data.AsSpan(40));
        data[56] = role;
        data[57] = (byte)name.Length;
        name.CopyTo(data, 58);
        return HMACSHA1.HashData(userKey, data);
    }

    /// <summary>RAKP 3 code: HMAC_KUID(Rc, SIDm, ROLEm, ULENGTHm, UNAMEm).</summary>
    public static byte[] Rakp3AuthCode(byte[] userKey, ReadOnlySpan<byte> bmcRandom, uint consoleSessionId, byte role, string username)
    {
        var name = Encoding.UTF8.GetBytes(username);
        var data = new byte[16 + 4 + 2 + name.Length];
        bmcRandom.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), consoleSessionId);
        data[20] = role;
        data[21] = (byte)name.Length;
        name.CopyTo(data, 22);
        return HMACSHA1.HashData(userKey, data);
    }

    /// <summary>Session keys: SIK = HMAC_KUID(Rm, Rc, ROLEm, ULENGTHm, UNAMEm) (without card key K_G), K1 and K2 derived from the SIK.</summary>
    public static IpmiSessionKeys Keys(byte[] userKey, ReadOnlySpan<byte> consoleRandom, ReadOnlySpan<byte> bmcRandom, byte role, string username)
    {
        var name = Encoding.UTF8.GetBytes(username);
        var data = new byte[16 + 16 + 2 + name.Length];
        consoleRandom.CopyTo(data);
        bmcRandom.CopyTo(data.AsSpan(16));
        data[32] = role;
        data[33] = (byte)name.Length;
        name.CopyTo(data, 34);
        var sik = HMACSHA1.HashData(userKey, data);
        return new IpmiSessionKeys(sik, HMACSHA1.HashData(sik, Enumerable.Repeat((byte)0x01, KeyLength).ToArray()),
            HMACSHA1.HashData(sik, Enumerable.Repeat((byte)0x02, KeyLength).ToArray()));
    }

    /// <summary>Integrity check value expected in RAKP 4: HMAC_SIK(Rm, SIDc, GUIDc), first 12 bytes.</summary>
    public static byte[] Rakp4Check(IpmiSessionKeys keys, ReadOnlySpan<byte> consoleRandom, uint bmcSessionId, ReadOnlySpan<byte> bmcGuid)
    {
        var data = new byte[16 + 4 + 16];
        consoleRandom.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), bmcSessionId);
        bmcGuid.CopyTo(data.AsSpan(20));
        return HMACSHA1.HashData(keys.Sik, data)[..AuthCodeLength];
    }

    /// <summary>RMCP+ status of a session opening refusal that comes from the requested privilege (invalid or unauthorized role).</summary>
    public static bool RoleRefused(byte status) => status is 0x09 or 0x0A or 0x0B;

    /// <summary>RMCP+ status of an unknown account or a refused authentication code.</summary>
    public static bool AccountRefused(byte status) => status is 0x0D or 0x0F;
}
