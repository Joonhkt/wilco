using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Fake IPMI boards (old servers without Redfish): UDP port (FAKEPVE_IPMI_PORT, 6623 by default in the container; -1: off, the value
///     of the tests unless requested; 0: free port), password expected from any account (FAKEPVE_IPMI_PASSWORD).
/// </summary>
public sealed record FakeIpmiOptions
{
    public int Port { get; init; } = -1;
    public string BindAddress { get; init; } = "0.0.0.0";
    public string Password { get; init; } = "demo-ipmi";

    public static FakeIpmiOptions FromEnvironment() => new()
    {
        Port = int.TryParse(Env("FAKEPVE_IPMI_PORT"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : 6623,
        Password = Env("FAKEPVE_IPMI_PASSWORD") ?? "demo-ipmi"
    };

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}

/// <summary>A fake IPMI board: power state and commands received ("power up", "soft"), under its lock.</summary>
public sealed class FakeIpmiBmc(string key)
{
    public Lock Lock { get; } = new();
    public string Key { get; } = key;
    public bool PoweredOn { get; set; } = true;

    /// <summary>Chassis Control commands received, for the tests.</summary>
    public List<string> Actions { get; } = [];
}

/// <summary>Fake IPMI boards, one per account (the account says which server is targeted: "metz-pve-01"), created on the first call.</summary>
public sealed class FakeIpmiState
{
    private readonly Dictionary<string, FakeIpmiBmc> _Bmcs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _Lock = new();

    public FakeIpmiBmc Get(string key)
    {
        lock (_Lock)
        {
            if (!_Bmcs.TryGetValue(key, out var bmc))
                _Bmcs[key] = bmc = new FakeIpmiBmc(key);
            return bmc;
        }
    }
}

/// <summary>
///     Fake IPMI 2.0 on the network (RMCP+, UDP), in the real format, written separately from the application client (so as not to share its errors) and
///     reached by ipmitool ("ipmitool -I lanplus -C 3 -H … -p 6623 -U … -P … chassis power status"): Get Channel Authentication
///     Capabilities (IPMI 1.5 outside a session), Open Session and RAKP 1 to 4 (suite 3: RAKP-HMAC-SHA1, HMAC-SHA1-96, AES-CBC-128; any other
///     proposal is refused, status 0x11), then in the session: Get Device ID, Set Session Privilege Level, Close Session, Get Chassis
///     Status, Chassis Control (power up, power down, soft; operator at least). Wrong password: the console sees it at RAKP 2, the
///     board refuses RAKP 3 (status 0x0F).
/// </summary>
[SuppressMessage("Security", "CA5350", Justification = "HMAC-SHA1 est imposé par l'IPMI 2.0 (suite de chiffrement 3), celle des vieux serveurs.")]
public sealed class FakeIpmiServer(FakeServicesOptions options, FakeIpmiState state, ILogger<FakeIpmiServer> logger) : BackgroundService
{
    private static readonly byte[] _Rmcp = [0x06, 0x00, 0xFF, 0x07];
    private static readonly byte[] _Guid = Convert.FromHexString("44454C4C3200104A8059C4C04F563432");

    private readonly Dictionary<uint, Session> _Sessions = [];
    private UdpClient? _Socket;

    /// <summary>Effective listening port (0 if the server is not started).</summary>
    public int Port { get; private set; }

    private sealed class Session
    {
        public uint ConsoleId { get; init; }
        public uint BmcId { get; init; }
        public byte MaxPrivilege { get; set; }
        public byte Privilege { get; set; } = 0x02;
        public byte[] ConsoleRandom { get; set; } = [];
        public byte[] BmcRandom { get; set; } = [];
        public byte Role { get; set; }
        public string User { get; set; } = "";
        public byte[]? K1 { get; set; }
        public byte[]? K2 { get; set; }
        public uint Sequence { get; set; }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Ipmi.Port < 0)
            return Task.CompletedTask;
        _Socket = new UdpClient(new IPEndPoint(IPAddress.Parse(options.Ipmi.BindAddress), options.Ipmi.Port));
        Port = ((IPEndPoint)_Socket.Client.LocalEndPoint!).Port;
        logger.LogWarning("Fausses cartes IPMI en écoute sur le port UDP {Port}", Port);
        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _Socket?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_Socket is null)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await _Socket.ReceiveAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                logger.LogDebug("IPMI : réception en échec ({Message})", ex.Message);
                continue;
            }

            byte[]? reply;
            try
            {
                reply = Handle(received.Buffer);
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or CryptographicException)
            {
                logger.LogDebug("IPMI : paquet illisible ({Message})", ex.Message);
                reply = null;
            }

            if (reply is not null)
            {
                try
                {
                    await _Socket.SendAsync(reply, received.RemoteEndPoint, stoppingToken);
                }
                catch (SocketException ex)
                {
                    // Client gone before the response (ICMP port unreachable): the fake BMC keeps listening.
                    logger.LogDebug("IPMI : réponse non remise ({Message})", ex.Message);
                }
            }
        }
    }

    private byte[]? Handle(byte[] packet)
    {
        if (packet.Length < 14 || !packet.AsSpan(0, 4).SequenceEqual(_Rmcp))
            return null;
        if (packet[4] == 0x00)
            return HandleV15(packet);
        if (packet[4] != 0x06 || packet.Length < 16)
            return null;
        var type = packet[5];
        var sessionId = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(6));
        var length = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(14));
        var payload = packet.AsSpan(16, length).ToArray();
        lock (_Sessions)
        {
            return (type & 0x3F) switch
            {
                0x10 => OpenSession(payload),
                0x12 => Rakp1(payload),
                0x14 => Rakp3(payload),
                0x00 when (type & 0xC0) == 0xC0 && _Sessions.TryGetValue(sessionId, out var session) && session.K1 is not null => Secured(packet, session, length),
                _ => null
            };
        }
    }

    // --- Hors session (IPMI 1.5) ---

    private static byte[]? HandleV15(byte[] packet)
    {
        var length = packet[13];
        if (packet.Length < 14 + length || length < 7)
            return null;
        var message = packet.AsSpan(14, length).ToArray();
        if (message[1] >> 2 != 0x06 || message[5] != 0x38)
            return null;
        // Get Channel Authentication Capabilities: channel 1, IPMI 2.0 (bit 7), 2.0 connections accepted.
        var response = Response(message, 0x00, [0x01, 0x80, 0x04, 0x02, 0x00, 0x00, 0x00, 0x00]);
        var reply = new byte[14 + response.Length];
        _Rmcp.CopyTo(reply, 0);
        reply[13] = (byte)response.Length;
        response.CopyTo(reply, 14);
        return reply;
    }

    // --- Ouverture de session ---

    private byte[] OpenSession(byte[] payload)
    {
        var tag = payload[0];
        var consoleId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4));
        var suite3 = payload.Length >= 32 && payload[12] == 0x01 && payload[20] == 0x01 && payload[28] == 0x01;
        if (!suite3)
            return Plain(0x11, [tag, 0x11, 0, 0, .. Le(consoleId)]);
        var session = new Session
        {
            ConsoleId = consoleId, BmcId = (uint)RandomNumberGenerator.GetInt32(0x100, int.MaxValue), MaxPrivilege = payload[1] == 0 ? (byte)0x04 : payload[1]
        };
        _Sessions[session.BmcId] = session;
        return Plain(0x11,
        [
            tag, 0x00, session.MaxPrivilege, 0, .. Le(consoleId), .. Le(session.BmcId),
            0x00, 0, 0, 0x08, 0x01, 0, 0, 0, 0x01, 0, 0, 0x08, 0x01, 0, 0, 0, 0x02, 0, 0, 0x08, 0x01, 0, 0, 0
        ]);
    }

    private byte[]? Rakp1(byte[] payload)
    {
        var tag = payload[0];
        if (!_Sessions.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4)), out var session))
            return null;
        var nameLength = payload[27];
        session.ConsoleRandom = payload[8..24];
        session.Role = payload[24];
        session.User = Encoding.UTF8.GetString(payload, 28, nameLength);
        if (session.User.Length == 0)
            return Plain(0x13, [tag, 0x0D, 0, 0, .. Le(session.ConsoleId)]);
        if ((session.Role & 0x0F) is 0 or > 0x04)
            return Plain(0x13, [tag, 0x09, 0, 0, .. Le(session.ConsoleId)]);
        session.MaxPrivilege = (byte)(session.Role & 0x0F);
        session.BmcRandom = RandomNumberGenerator.GetBytes(16);
        var name = Encoding.UTF8.GetBytes(session.User);
        var code = Hmac(Key(),
        [
            .. Le(session.ConsoleId), .. Le(session.BmcId), .. session.ConsoleRandom, .. session.BmcRandom, .. _Guid, session.Role, (byte)name.Length, .. name
        ]);
        return Plain(0x13, [tag, 0x00, 0, 0, .. Le(session.ConsoleId), .. session.BmcRandom, .. _Guid, .. code]);
    }

    private byte[]? Rakp3(byte[] payload)
    {
        var tag = payload[0];
        if (!_Sessions.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4)), out var session) || session.BmcRandom.Length == 0)
            return null;
        var name = Encoding.UTF8.GetBytes(session.User);
        var expected = Hmac(Key(), [.. session.BmcRandom, .. Le(session.ConsoleId), session.Role, (byte)name.Length, .. name]);
        if (payload[1] != 0 || payload.Length < 28 || !CryptographicOperations.FixedTimeEquals(expected, payload.AsSpan(8, 20)))
        {
            _Sessions.Remove(session.BmcId);
            return Plain(0x15, [tag, 0x0F, 0, 0, .. Le(session.ConsoleId)]);
        }

        var sik = Hmac(Key(), [.. session.ConsoleRandom, .. session.BmcRandom, session.Role, (byte)name.Length, .. name]);
        session.K1 = Hmac(sik, Enumerable.Repeat((byte)0x01, 20).ToArray());
        session.K2 = Hmac(sik, Enumerable.Repeat((byte)0x02, 20).ToArray());
        var check = Hmac(sik, [.. session.ConsoleRandom, .. Le(session.BmcId), .. _Guid])[..12];
        return Plain(0x15, [tag, 0x00, 0, 0, .. Le(session.ConsoleId), .. check]);
    }

    /// <summary>Account key: the expected password, padded with zeros up to 20 bytes.</summary>
    private byte[] Key()
    {
        var key = new byte[20];
        var bytes = Encoding.UTF8.GetBytes(options.Ipmi.Password);
        bytes.AsSpan(0, Math.Min(20, bytes.Length)).CopyTo(key);
        return key;
    }

    // --- Inside the session ---

    private byte[]? Secured(byte[] packet, Session session, int length)
    {
        var pad = (4 - (12 + length + 2) % 4) % 4;
        var signed = 12 + length + pad + 2;
        if (packet.Length < 4 + signed + 12)
            return null;
        var code = Hmac(session.K1!, packet.AsSpan(4, signed).ToArray())[..12];
        if (!CryptographicOperations.FixedTimeEquals(code, packet.AsSpan(4 + signed, 12)))
            return null;
        using var aes = Aes.Create();
        aes.Key = session.K2![..16];
        var body = packet.AsSpan(16, length);
        var plain = aes.DecryptCbc(body[16..], body[..16], PaddingMode.None);
        var message = plain[..^(plain[^1] + 1)];
        var netFn = message[1] >> 2;
        var command = message[5];
        var data = message[6..^1];
        byte[] response = (netFn, command) switch
        {
            // Get Device ID: IPMI 2.0, manufacturer "Fake" (0x00A2B3).
            (0x06, 0x01) => Response(message, 0x00, [0x20, 0x81, 0x02, 0x10, 0x02, 0x9F, 0xB3, 0xA2, 0x00, 0x01, 0x00]),
            (0x06, 0x3B) => SetPrivilege(message, session, data),
            (0x06, 0x3C) => Close(message, session),
            (0x00, 0x01) => ChassisStatus(message, session),
            (0x00, 0x02) => ChassisControl(message, session, data),
            (0x0A, 0x40) => SelInfo(message),
            (0x0A, 0x43) => SelEntry(message, data),
            _ => Response(message, 0xC1, [])
        };
        return Secure(session, response);
    }

    /// <summary>
    ///     Sample event log (SEL), in the real format (IPMI 2.0, 31): mains power cut, restart, high temperature, corrected
    ///     memory; ids 1 to 4, timestamped from now.
    /// </summary>
    private static readonly (int AgoMinutes, byte SensorType, byte Sensor, byte EventType, byte Offset)[] _Sel =
    [
        (3 * 24 * 60, 0x09, 0x01, 0x6F, 4), (3 * 24 * 60 - 2, 0x1D, 0x02, 0x6F, 0), (24 * 60, 0x01, 0x30, 0x01, 7), (120, 0x0C, 0x08, 0x6F, 0)
    ];

    /// <summary>Get SEL Info: version 0x51, number of entries, free space, timestamps, operations (Get SEL Allocation).</summary>
    private static byte[] SelInfo(byte[] message) =>
        Response(message, 0x00, [0x51, (byte)_Sel.Length, 0x00, 0x00, 0x10, 0, 0, 0, 0, 0, 0, 0, 0, 0x02]);

    /// <summary>Get SEL Entry: id 0000h = the first, FFFFh = the last; response: next id (FFFFh after the last), then 16 bytes.</summary>
    private static byte[] SelEntry(byte[] message, byte[] data)
    {
        if (data.Length < 6)
            return Response(message, 0xC7, []);
        var id = data[2] | data[3] << 8;
        var index = id switch { 0x0000 => 0, 0xFFFF => _Sel.Length - 1, _ => id - 1 };
        if (index < 0 || index >= _Sel.Length)
            return Response(message, 0xCB, []);
        var (ago, sensorType, sensor, eventType, offset) = _Sel[index];
        var stamp = (uint)DateTimeOffset.UtcNow.AddMinutes(-ago).ToUnixTimeSeconds();
        var next = index == _Sel.Length - 1 ? 0xFFFF : index + 2;
        var recordId = index + 1;
        return Response(message, 0x00,
        [
            (byte)next, (byte)(next >> 8), (byte)recordId, (byte)(recordId >> 8), 0x02, (byte)stamp, (byte)(stamp >> 8), (byte)(stamp >> 16), (byte)(stamp >> 24),
            0x20, 0x00, 0x04, sensorType, sensor, eventType, offset, 0xFF, 0xFF
        ]);
    }

    private static byte[] SetPrivilege(byte[] message, Session session, byte[] data)
    {
        var wanted = data.Length > 0 && (data[0] & 0x0F) != 0 ? (byte)(data[0] & 0x0F) : session.Privilege;
        if (wanted > session.MaxPrivilege || wanted > 0x04)
            return Response(message, 0x81, []);
        session.Privilege = wanted;
        return Response(message, 0x00, [wanted]);
    }

    private byte[] Close(byte[] message, Session session)
    {
        _Sessions.Remove(session.BmcId);
        return Response(message, 0x00, []);
    }

    private byte[] ChassisStatus(byte[] message, Session session)
    {
        var bmc = state.Get(session.User);
        lock (bmc.Lock)
            return Response(message, 0x00, [(byte)(bmc.PoweredOn ? 0x01 : 0x00), 0x00, 0x00, 0x00]);
    }

    private byte[] ChassisControl(byte[] message, Session session, byte[] data)
    {
        // Power: operator at least (like a real board).
        if (session.Privilege < 0x03)
            return Response(message, 0xD4, []);
        if (data.Length < 1)
            return Response(message, 0xC7, []);
        var bmc = state.Get(session.User);
        lock (bmc.Lock)
        {
            switch (data[0] & 0x0F)
            {
                case 0x00:
                    bmc.PoweredOn = false;
                    bmc.Actions.Add("power down");
                    break;
                case 0x01:
                    bmc.PoweredOn = true;
                    bmc.Actions.Add("power up");
                    break;
                case 0x05:
                    bmc.PoweredOn = false;
                    bmc.Actions.Add("soft");
                    break;
                case 0x02 or 0x03:
                    bmc.Actions.Add(data[0] == 0x02 ? "power cycle" : "hard reset");
                    break;
                default:
                    return Response(message, 0xCC, []);
            }
        }

        return Response(message, 0x00, []);
    }

    // --- Paquets ---

    /// <summary>Response to the received message: addresses swapped, next network function, same request number and command, code, data.</summary>
    private static byte[] Response(byte[] request, byte completion, byte[] data)
    {
        var response = new byte[8 + data.Length];
        response[0] = request[3];
        response[1] = (byte)((((request[1] >> 2) + 1) << 2) | (request[4] & 0x03));
        response[2] = Checksum(response.AsSpan(0, 2));
        response[3] = request[0];
        response[4] = (byte)((request[4] & 0xFC) | (request[1] & 0x03));
        response[5] = request[5];
        response[6] = completion;
        data.CopyTo(response, 7);
        response[^1] = Checksum(response.AsSpan(3, response.Length - 4));
        return response;
    }

    private static byte Checksum(ReadOnlySpan<byte> bytes)
    {
        var sum = 0;
        foreach (var b in bytes)
            sum += b;
        return (byte)(0x100 - (sum & 0xFF));
    }

    private static byte[] Plain(byte type, byte[] payload) =>
        [.. _Rmcp, 0x06, type, 0, 0, 0, 0, 0, 0, 0, 0, (byte)(payload.Length & 0xFF), (byte)(payload.Length >> 8), .. payload];

    private static byte[] Secure(Session session, byte[] message)
    {
        var padLength = (16 - (message.Length + 1) % 16) % 16;
        var plain = new byte[message.Length + padLength + 1];
        message.CopyTo(plain, 0);
        for (var i = 0; i < padLength; i++)
            plain[message.Length + i] = (byte)(i + 1);
        plain[^1] = (byte)padLength;
        var iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = session.K2![..16];
        byte[] body = [.. iv, .. aes.EncryptCbc(plain, iv, PaddingMode.None)];
        byte[] header = [0x06, 0xC0, .. Le(session.ConsoleId), .. Le(++session.Sequence), (byte)(body.Length & 0xFF), (byte)(body.Length >> 8), .. body];
        var pad = (4 - (header.Length + 2) % 4) % 4;
        byte[] signed = [.. header, .. Enumerable.Repeat((byte)0xFF, pad), (byte)pad, 0x07];
        return [.. _Rmcp, .. signed, .. Hmac(session.K1!, signed)[..12]];
    }

    /// <summary>HMAC-SHA1: imposed by cipher suite 3 of IPMI 2.0 (RAKP-HMAC-SHA1, HMAC-SHA1-96).</summary>
    private static byte[] Hmac(byte[] key, byte[] data) => HMACSHA1.HashData(key, data);

    private static byte[] Le(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }
}
