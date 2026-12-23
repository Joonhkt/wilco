using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Simulated VNC console: vncproxy delivers a ticket, vncwebsocket speaks a minimal RFB 3.8 (without authentication) and displays a
///     test pattern in the VM's colours. Enough for the demo and the end-to-end tests of the WebSocket relay.
/// </summary>
internal static class FakeVnc
{
    private const int Width = 800;
    private const int Height = 480;

    private static readonly ConcurrentDictionary<string, (int VmId, int Port, DateTimeOffset Expires)> _Tickets = new(StringComparer.Ordinal);

    /// <summary>Tickets of a guest's terminal (termproxy), single use like those of VNC.</summary>
    private static readonly ConcurrentDictionary<string, (int VmId, int Port, DateTimeOffset Expires)> _TermTickets = new(StringComparer.Ordinal);

    public static void Map(RouteGroupBuilder guest, FakePveState state)
    {
        guest.MapPost("/vncproxy", (string node, string type, int vmid) =>
        {
            var g = state.Guest(node, type, vmid);
            if (g.Status != "running")
                throw new FakePveException(500, $"VM {vmid} not running");
            var ticket = "PVEVNC:" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            var port = 5900 + vmid % 100;
            _Tickets[ticket] = (vmid, port, DateTimeOffset.UtcNow.AddSeconds(30));
            return FakePveApp.Data(new Dictionary<string, object?>
            {
                ["port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture), ["ticket"] = ticket, ["user"] = state.Caller,
                ["upid"] = $"UPID:{node}:0000AAAA:0000BBBB:00000001:{DateTimeOffset.UtcNow.ToUnixTimeSeconds():X8}:vncproxy:{vmid}:{state.Caller}:"
            });
        });

        // POST /nodes/{node}/{qemu|lxc}/{vmid}/termproxy: terminal of a guest. A VM only opens one on a serial port ("serial",
        // or the first of its configuration), like "qm terminal"; a container always. Same response as vncproxy (port, ticket, upid, user).
        guest.MapPost("/termproxy", async (HttpRequest request, string node, string type, int vmid) =>
        {
            var form = await FakePveApp.FormAsync(request);
            var g = state.Guest(node, type, vmid);
            if (g.Status != "running")
                throw new FakePveException(500, $"{(type == "lxc" ? "CT" : "VM")} {vmid} not running");
            if (type == "qemu")
            {
                var port = form.GetValueOrDefault("serial");
                var configured = port is null ? g.Config.Keys.Any(k => k is "serial0" or "serial1" or "serial2" or "serial3") : g.Config.ContainsKey(port);
                if (!configured)
                    throw new FakePveException(500, $"VM {vmid} has no serial interface{(port is null ? "" : $" '{port}'")}");
            }
            else if (form.Count > 0)
                throw FakePveException.Param(form.Keys.First(), "property is not defined in schema and the schema does not allow additional properties");

            var ticket = "PVEVNC:" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            var tcp = 5900 + vmid % 100;
            _TermTickets[ticket] = (vmid, tcp, DateTimeOffset.UtcNow.AddSeconds(30));
            return FakePveApp.Data(new Dictionary<string, object?>
            {
                ["port"] = tcp, ["ticket"] = ticket, ["user"] = state.Caller,
                ["upid"] = $"UPID:{node}:0000AAAB:0000BBBC:00000001:{DateTimeOffset.UtcNow.ToUnixTimeSeconds():X8}:vncshell:{vmid}:{state.Caller}:"
            });
        });

        guest.MapGet("/vncwebsocket", async (HttpContext context, string node, string type, int vmid, int port, string vncticket) =>
        {
            var g = state.Guest(node, type, vmid);
            if (_TermTickets.TryRemove(vncticket, out var term))
            {
                if (term.VmId != vmid || term.Port != port || term.Expires < DateTimeOffset.UtcNow)
                    throw new FakePveException(401, "invalid ticket");
                if (!context.WebSockets.IsWebSocketRequest)
                    throw new FakePveException(400, "websocket upgrade required");
                using var terminal = await context.WebSockets.AcceptWebSocketAsync(context.WebSockets.WebSocketRequestedProtocols.Contains("binary") ? "binary" : null);
                await new FakeShellTerminal(terminal, state, node, vncticket, host: g.Config.GetValueOrDefault(type == "lxc" ? "hostname" : "name", $"guest{vmid}"))
                    .RunAsync(context.RequestAborted);
                return;
            }

            if (!_Tickets.TryRemove(vncticket, out var ticket) || ticket.VmId != vmid || ticket.Port != port || ticket.Expires < DateTimeOffset.UtcNow)
                throw new FakePveException(401, "invalid ticket");
            if (!context.WebSockets.IsWebSocketRequest)
                throw new FakePveException(400, "websocket upgrade required");

            var protocol = context.WebSockets.WebSocketRequestedProtocols.Contains("binary") ? "binary" : null;
            using var socket = await context.WebSockets.AcceptWebSocketAsync(protocol);
            await new RfbSession(socket, g.Config.GetValueOrDefault("name", $"VM {vmid}"), vmid).RunAsync(context.RequestAborted);
        });
    }

    /// <summary>Reduced RFB 3.8 server: handshake, "None" security, ServerInit, full updates in Raw encoding.</summary>
    private sealed class RfbSession(WebSocket socket, string name, int vmId)
    {
        private readonly byte[] _Buffer = new byte[64 * 1024];
        private readonly Queue<byte> _Pending = new();

        // Pixel format requested by the client (SetPixelFormat); noVNC imposes 32-bit little-endian.
        private int _RedShift = 16, _GreenShift = 8, _BlueShift;
        private bool _BigEndian;

        public async Task RunAsync(CancellationToken ct)
        {
            try
            {
                await SendAsync(Encoding.ASCII.GetBytes("RFB 003.008\n"), ct);
                await ReadAsync(12, ct);
                await SendAsync([1, 1], ct); // one security type: None
                await ReadAsync(1, ct);
                await SendAsync([0, 0, 0, 0], ct); // SecurityResult : OK
                await ReadAsync(1, ct); // ClientInit
                await SendAsync(ServerInit(), ct);

                while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var type = (await ReadAsync(1, ct))[0];
                    switch (type)
                    {
                        case 0: // SetPixelFormat
                            var format = await ReadAsync(19, ct);
                            _BigEndian = format[5] != 0;
                            (_RedShift, _GreenShift, _BlueShift) = (format[13], format[14], format[15]);
                            break;
                        case 2: // SetEncodings
                            var header = await ReadAsync(3, ct);
                            await ReadAsync(BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1)) * 4, ct);
                            break;
                        case 3: // FramebufferUpdateRequest: full image on a non-incremental request
                            var request = await ReadAsync(9, ct);
                            if (request[0] == 0)
                                await SendAsync(Frame(), ct);
                            break;
                        case 4: // KeyEvent
                            await ReadAsync(7, ct);
                            break;
                        case 5: // PointerEvent
                            await ReadAsync(5, ct);
                            break;
                        case 6: // ClientCutText
                            var cut = await ReadAsync(7, ct);
                            await ReadAsync((int)BinaryPrimitives.ReadUInt32BigEndian(cut.AsSpan(3)), ct);
                            break;
                        default:
                            return;
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or EndOfStreamException)
            {
                // Client parti.
            }
        }

        private byte[] ServerInit()
        {
            var title = Encoding.UTF8.GetBytes($"{name} (faux Proxmox)");
            var init = new byte[24 + title.Length];
            BinaryPrimitives.WriteUInt16BigEndian(init, Width);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(2), Height);
            init[4] = 32;
            init[5] = 24;
            init[6] = 0;
            init[7] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(8), 255);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(10), 255);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(12), 255);
            (init[14], init[15], init[16]) = (16, 8, 0);
            BinaryPrimitives.WriteUInt32BigEndian(init.AsSpan(20), (uint)title.Length);
            title.CopyTo(init, 24);
            return init;
        }

        /// <summary>Test pattern: horizontal gradient, band in the VM's hue.</summary>
        private byte[] Frame()
        {
            var frame = new byte[16 + Width * Height * 4];
            frame[0] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), 1);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(8), Width);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(10), Height);
            var hue = vmId * 47 % 255;
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var band = y < 60;
                    var r = band ? hue : 20 + x * 40 / Width;
                    var g = band ? 255 - hue : 30 + y * 60 / Height;
                    var b = band ? 120 : 60 + x * 80 / Width;
                    var pixel = (uint)((r << _RedShift) | (g << _GreenShift) | (b << _BlueShift));
                    var span = frame.AsSpan(16 + (y * Width + x) * 4, 4);
                    if (_BigEndian)
                        BinaryPrimitives.WriteUInt32BigEndian(span, pixel);
                    else
                        BinaryPrimitives.WriteUInt32LittleEndian(span, pixel);
                }
            }

            return frame;
        }

        private Task SendAsync(byte[] data, CancellationToken ct) => socket.SendAsync(data, WebSocketMessageType.Binary, true, ct);

        /// <summary>Reads exactly <paramref name="count" /> bytes (an RFB message may span several WebSocket messages).</summary>
        private async Task<byte[]> ReadAsync(int count, CancellationToken ct)
        {
            while (_Pending.Count < count)
            {
                var result = await socket.ReceiveAsync(_Buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new EndOfStreamException();
                for (var i = 0; i < result.Count; i++)
                    _Pending.Enqueue(_Buffer[i]);
            }

            var data = new byte[count];
            for (var i = 0; i < count; i++)
                data[i] = _Pending.Dequeue();
            return data;
        }
    }
}
