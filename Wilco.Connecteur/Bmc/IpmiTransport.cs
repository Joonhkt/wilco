using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Coffre;
using static Entities.Localization.Text;

namespace Wilco.Connecteur.Bmc;

/// <summary>IPMI card unreachable, account refused, unreadable response or refused command: readable message, without secret.</summary>
public sealed class IpmiException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
///     IPMI card to reach (seen from the connector): node (messages), host and UDP port, account, and the reference of its password in the vault
///     (or the value entered for a test), read by the transport only.
/// </summary>
public sealed record IpmiCible(string Node, string Host, int Port, string Username, MotDePasseCarte Password)
{
    /// <summary>Never the password, not even in a log.</summary>
    public override string ToString() => $"{nameof(IpmiCible)} {{ Node = {Node}, Host = {Host}:{Port}, Username = {Username}, Password = *** }}";
}

/// <summary>
///     IPMI 2.0 transport of the connector (no request to a BMC outside <c>Wilco.Connecteur</c>): RMCP+
///     "lanplus" over UDP, without external tool; one session per call (Get Channel Authentication Capabilities, Open Session, RAKP 1 to 4,
///     cipher suite 3), administrator privilege or, if refused, operator, then the command and the closing of the session. Timeout per
///     exchange and attempts of a read according to the Settings; a command is never sent again. Reads are public; the commands
///     (power on, shutdown, power cut) only come from <see cref="Zone.ConnecteurLocal" />, after the veto of a signed order. Protocol:
///     <see cref="IpmiPackets" />.
/// </summary>
public sealed class IpmiTransport
{
    private readonly IConnecteurSettings _Settings;
    private readonly ILogger _Logger;

    private readonly ICoffreSecrets? _Coffre;

    public IpmiTransport(IConnecteurSettings settings, ILogger logger, ICoffreSecrets? coffre = null)
    {
        _Settings = settings;
        _Logger = logger;
        _Coffre = coffre;
    }

    /// <summary>Card password, read from the vault; absent: refusal without contacting the card.</summary>
    private string MotDePasse(IpmiCible target) =>
        target.Password.Resoudre(_Coffre) ?? throw new IpmiException(F(Messages.Hardware_NoPasswordInVault, target.Node));

    public async Task<HostPowerState> PowerAsync(IpmiCible target, CancellationToken ct)
    {
        await using var session = await OpenAsync(target, ct);
        var reply = await session.CommandAsync(IpmiPackets.NetFnChassis, IpmiPackets.CmdGetChassisStatus, [], Attempts, ct);
        if (reply.Data.Length < 1)
            throw new IpmiException(F(Messages.Hardware_Ipmi_Unreadable, target.Node, "Get Chassis Status"));
        return NodeHardwareRules.IpmiPowerOf(reply.Data[0]);
    }

    internal async Task ControlAsync(IpmiCible target, bool powerUp, CancellationToken ct)
    {
        await using var session = await OpenAsync(target, ct);
        await session.CommandAsync(IpmiPackets.NetFnChassis, IpmiPackets.CmdChassisControl,
            [powerUp ? IpmiPackets.ChassisPowerUp : IpmiPackets.ChassisSoftShutdown], 1, ct);
    }

    internal async Task CycleAsync(IpmiCible target, CancellationToken ct)
    {
        await using var session = await OpenAsync(target, ct);
        await session.CommandAsync(IpmiPackets.NetFnChassis, IpmiPackets.CmdChassisControl, [IpmiPackets.ChassisPowerCycle], 1, ct);
    }

    public async Task<IReadOnlyList<HardwareEventDto>> EventsAsync(IpmiCible target, int count, CancellationToken ct)
    {
        await using var session = await OpenAsync(target, ct);
        var info = await session.CommandAsync(IpmiPackets.NetFnStorage, IpmiPackets.CmdGetSelInfo, [], Attempts, ct);
        if (info.Data.Length < 3)
            throw new IpmiException(F(Messages.Hardware_Ipmi_Unreadable, target.Node, "Get SEL Info"));
        // The SEL is read from first to last (no backwards reading): the last count kept; bounded by the announced number of entries.
        var total = info.Data[1] | info.Data[2] << 8;
        var last = new Queue<HardwareEventDto>();
        ushort id = 0x0000;
        for (var read = 0; read < total && id != IpmiPackets.SelLastRecord; read++)
        {
            // Reservation 0000h (full read, offset 0), record, offset 0, 0xFF: the whole record.
            var reply = await session.CommandAsync(IpmiPackets.NetFnStorage, IpmiPackets.CmdGetSelEntry, [0x00, 0x00, (byte)id, (byte)(id >> 8), 0x00, 0xFF],
                Attempts, ct);
            if (reply.Data.Length < 18)
                throw new IpmiException(F(Messages.Hardware_Ipmi_Unreadable, target.Node, "Get SEL Entry"));
            id = (ushort)(reply.Data[0] | reply.Data[1] << 8);
            if (HardwareEventRules.IpmiRecord(reply.Data.AsSpan(2, 16)) is not { } entry)
                continue;
            last.Enqueue(entry);
            if (last.Count > count)
                last.Dequeue();
        }

        return [.. last.Reverse()];
    }

    private int Attempts => (int)Math.Max(1, _Settings.GetInteger(MaterielSettings.ReadAttempts));

    private TimeSpan CallTimeout => TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(MaterielSettings.CallSeconds)));

    /// <summary>Session opened at the highest granted privilege (administrator, otherwise operator); closed at the end.</summary>
    private async Task<IpmiSession> OpenAsync(IpmiCible target, CancellationToken ct)
    {
        var where = $"{target.Host}:{target.Port}";
        var password = MotDePasse(target);
        IPAddress address;
        try
        {
            address = IPAddress.TryParse(target.Host, out var ip) ? ip : (await Dns.GetHostAddressesAsync(target.Host, ct)).First();
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
        {
            throw new IpmiException(F(Messages.Hardware_Ipmi_Unreachable, target.Node, where, ex.Message), ex);
        }

        var socket = new UdpClient(address.AddressFamily);
        var session = new IpmiSession(socket, new IPEndPoint(address, target.Port), target, password, where, CallTimeout, _Logger);
        try
        {
            await session.EstablishAsync(Attempts, ct);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>An RMCP+ session on its own UDP socket.</summary>
    private sealed class IpmiSession(UdpClient socket, IPEndPoint endpoint, IpmiCible target, string password, string where, TimeSpan timeout, ILogger logger) : IAsyncDisposable
    {
        private readonly uint _ConsoleSessionId = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
        private uint _BmcSessionId;
        private IpmiSessionKeys? _Keys;
        private uint _Sequence;
        private byte _Request;

        public async Task EstablishAsync(int attempts, CancellationToken ct)
        {
            // Presence and IPMI 2.0 (bit 7 of the authentication types): Get Channel Authentication Capabilities, outside a session.
            var capabilities = await ExchangeAsync(IpmiPackets.V15(IpmiPackets.Request(IpmiPackets.NetFnApp, IpmiPackets.CmdGetChannelAuthCapabilities, 0, [0x8E,
                    IpmiPackets.PrivilegeAdministrator])),
                reply => IpmiPackets.V15Message(reply) is { } message && IpmiPackets.Response(message) is { Command: IpmiPackets.CmdGetChannelAuthCapabilities } r ? r : null,
                attempts, ct);
            if (capabilities.Completion != 0 || capabilities.Data.Length < 2 || (capabilities.Data[1] & 0x80) == 0)
                throw new IpmiException(F(Messages.Hardware_Ipmi_NoV2, target.Node, where));

            byte[] privileges = [IpmiPackets.PrivilegeAdministrator, IpmiPackets.PrivilegeOperator];
            for (var i = 0;; i++)
            {
                var privilege = privileges[i];
                var status = await HandshakeAsync(privilege, attempts, ct);
                if (status == 0)
                    break;
                if (IpmiPackets.RoleRefused(status) && i + 1 < privileges.Length)
                    continue;
                throw new IpmiException(IpmiPackets.AccountRefused(status) || IpmiPackets.RoleRefused(status)
                    ? F(Messages.Hardware_Ipmi_Unauthorized, target.Node, where)
                    : F(Messages.Hardware_Ipmi_Refused, target.Node, where, $"0x{status:X2}"));
            }
        }

        /// <summary>Open Session then RAKP 1 to 4 at the given privilege; returns 0 if the session is open, otherwise the RMCP+ status of the
        /// refusal.</summary>
        private async Task<byte> HandshakeAsync(byte privilege, int attempts, CancellationToken ct)
        {
            var open = await ExchangeAsync(IpmiPackets.RmcpPlus(IpmiPackets.PayloadOpenSessionRequest, 0, 0, IpmiPackets.OpenSessionRequest(0, privilege, _ConsoleSessionId)),
                reply => IpmiPackets.Read(reply) is { PayloadType: IpmiPackets.PayloadOpenSessionResponse } packet
                         && IpmiPackets.OpenSessionReply(packet.Payload) is { } r && r.ConsoleSessionId == _ConsoleSessionId
                    ? r
                    : null, attempts, ct);
            if (open.Status != 0)
                return open.Status;
            if (open.Authentication != IpmiPackets.AuthHmacSha1 || open.Integrity != IpmiPackets.IntegrityHmacSha196 || open.Confidentiality != IpmiPackets.ConfidentialityAesCbc128)
                throw new IpmiException(F(Messages.Hardware_Ipmi_Refused, target.Node, where, "suite 3"));

            var role = (byte)(privilege | IpmiPackets.NameOnlyLookup);
            var random = RandomNumberGenerator.GetBytes(16);
            var rakp2 = await ExchangeAsync(
                IpmiPackets.RmcpPlus(IpmiPackets.PayloadRakp1, 0, 0, IpmiPackets.Rakp1(0, open.BmcSessionId, random, role, target.Username)),
                reply => IpmiPackets.Read(reply) is { PayloadType: IpmiPackets.PayloadRakp2 } packet && IpmiPackets.Rakp2(packet.Payload) is { } r
                                                                                                    && r.ConsoleSessionId == _ConsoleSessionId
                    ? r
                    : null, attempts, ct);
            if (rakp2.Status != 0)
                return rakp2.Status;

            // Password verified by the console: the card signs with its own, a difference means a refused password.
            var userKey = IpmiPackets.UserKey(password);
            var expected = IpmiPackets.Rakp2AuthCode(userKey, _ConsoleSessionId, open.BmcSessionId, random, rakp2.BmcRandom, rakp2.BmcGuid, role, target.Username);
            if (!CryptographicOperations.FixedTimeEquals(expected, rakp2.AuthCode.AsSpan(0, Math.Min(rakp2.AuthCode.Length, expected.Length))) || rakp2.AuthCode.Length < expected.Length)
                throw new IpmiException(F(Messages.Hardware_Ipmi_Unauthorized, target.Node, where));

            var keys = IpmiPackets.Keys(userKey, random, rakp2.BmcRandom, role, target.Username);
            var rakp4 = await ExchangeAsync(
                IpmiPackets.RmcpPlus(IpmiPackets.PayloadRakp3, 0, 0,
                    IpmiPackets.Rakp3(0, open.BmcSessionId, IpmiPackets.Rakp3AuthCode(userKey, rakp2.BmcRandom, _ConsoleSessionId, role, target.Username))),
                reply => IpmiPackets.Read(reply) is { PayloadType: IpmiPackets.PayloadRakp4 } packet && IpmiPackets.Rakp4(packet.Payload) is { } r
                                                                                                    && r.ConsoleSessionId == _ConsoleSessionId
                    ? r
                    : null, attempts, ct);
            if (rakp4.Status != 0)
                return rakp4.Status;
            if (!CryptographicOperations.FixedTimeEquals(rakp4.IntegrityCheck, IpmiPackets.Rakp4Check(keys, random, open.BmcSessionId, rakp2.BmcGuid)))
                throw new IpmiException(F(Messages.Hardware_Ipmi_Unreadable, target.Node, "RAKP 4"));

            (_BmcSessionId, _Keys) = (open.BmcSessionId, keys);
            // The session starts at the "user" privilege: the negotiated one is requested (at least operator for power).
            await CommandAsync(IpmiPackets.NetFnApp, IpmiPackets.CmdSetSessionPrivilege, [privilege], attempts, ct);
            return 0;
        }

        /// <summary>Command within the session (encrypted and signed); non-zero completion code: refusal from the card.</summary>
        public async Task<IpmiResponse> CommandAsync(byte netFn, byte command, byte[] data, int attempts, CancellationToken ct)
        {
            var keys = _Keys ?? throw new InvalidOperationException("Session IPMI non ouverte.");
            var request = (byte)(++_Request & 0x3F);
            var packet = IpmiPackets.RmcpPlus(IpmiPackets.PayloadIpmi, _BmcSessionId, ++_Sequence, IpmiPackets.Request(netFn, command, request, data), keys,
                RandomNumberGenerator.GetBytes(16));
            var reply = await ExchangeAsync(packet,
                bytes => IpmiPackets.Read(bytes, keys) is { PayloadType: IpmiPackets.PayloadIpmi } p && p.SessionId == _ConsoleSessionId
                                                                                                    && IpmiPackets.Response(p.Payload) is { } r && r.Command == command
                                                                                                    && r.Sequence == request
                    ? r
                    : null, attempts, ct);
            return reply.Completion == 0 ? reply : throw new IpmiException(F(Messages.Hardware_Ipmi_Command, target.Node, $"0x{reply.Completion:X2}"));
        }

        /// <summary>Sends the packet and waits for a recognized response (the others are ignored), <paramref name="attempts" /> times at most.</summary>
        private async Task<T> ExchangeAsync<T>(byte[] packet, Func<byte[], T?> accept, int attempts, CancellationToken ct) where T : class
        {
            for (var attempt = 1;; attempt++)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(timeout);
                try
                {
                    await socket.SendAsync(packet, endpoint, deadline.Token);
                    while (true)
                    {
                        var received = await socket.ReceiveAsync(deadline.Token);
                        if (accept(received.Buffer) is { } answer)
                            return answer;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    if (attempt >= attempts)
                        throw new IpmiException(F(Messages.Hardware_Ipmi_Timeout, target.Node, (int)timeout.TotalSeconds, where));
                    logger.LogDebug("IPMI {Where} ({Node}) : essai {Attempt} sans réponse", where, target.Node, attempt);
                }
                catch (SocketException ex)
                {
                    throw new IpmiException(F(Messages.Hardware_Ipmi_Unreachable, target.Node, where, ex.Message), ex);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_Keys is not null)
                {
                    // Polite closing, without waiting long: the card closes an inactive session on its own.
                    using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    var id = new byte[4];
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(id, _BmcSessionId);
                    await CommandAsync(IpmiPackets.NetFnApp, IpmiPackets.CmdCloseSession, id, 1, quick.Token);
                }
            }
            catch (Exception ex) when (ex is IpmiException or OperationCanceledException or SocketException)
            {
                logger.LogDebug("IPMI {Where} ({Node}) : session non fermée ({Message})", where, target.Node, ex.Message);
            }
            finally
            {
                socket.Dispose();
            }
        }
    }
}
