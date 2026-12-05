using System.Net.Sockets;
using System.Text;
using System.Text.Json;

/// <summary>
/// Extra RGB outputs besides the ASUS light bar: OpenRGB (SDK server) and WLED (UDP DRGB).
/// Same config file as rgb_outputs.py: %LOCALAPPDATA%\AsusKeyboardFx\outputs.json (or RGB_OUTPUTS_FILE).
/// Linked into csharp-ambient and csharp-audio. Zones are stretched as a gradient over every LED.
/// </summary>
internal sealed class RgbOutputs : IDisposable
{
    private readonly List<IZoneOutput> _outputs = [];

    public bool AsusEnabled { get; private set; } = true;
    public bool HasOutputs => _outputs.Count > 0;

    public static string ConfigFile =>
        Environment.GetEnvironmentVariable("RGB_OUTPUTS_FILE")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsusKeyboardFx", "outputs.json");

    public static RgbOutputs Open()
    {
        var result = new RgbOutputs();
        if (!File.Exists(ConfigFile))
        {
            return result;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigFile));
        var root = document.RootElement;
        if (root.TryGetProperty("asus", out var asus) && asus.ValueKind == JsonValueKind.False)
        {
            result.AsusEnabled = false;
        }

        if (root.TryGetProperty("openrgb", out var openRgb) && openRgb.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True)
        {
            try
            {
                var host = openRgb.TryGetProperty("host", out var h) ? h.GetString() ?? "127.0.0.1" : "127.0.0.1";
                var port = openRgb.TryGetProperty("port", out var p) ? p.GetInt32() : 6742;
                var devices = openRgb.TryGetProperty("devices", out var d) && d.ValueKind == JsonValueKind.Array
                    ? d.EnumerateArray().Select(x => x.GetInt32()).ToList()
                    : [];
                var client = new OpenRgbClient(host, port, devices);
                Console.Error.WriteLine("OpenRGB: " + string.Join(", ", client.Devices.Select(x => $"{x.Name} ({x.Leds} LED)")));
                result._outputs.Add(client);
            }
            catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException)
            {
                Console.Error.WriteLine($"OpenRGB unavailable: {ex.Message}");
            }
        }

        if (root.TryGetProperty("wled", out var wled) && wled.ValueKind == JsonValueKind.Array)
        {
            foreach (var strip in wled.EnumerateArray())
            {
                if (strip.TryGetProperty("host", out var host) && host.GetString() is { Length: > 0 } address)
                {
                    var leds = strip.TryGetProperty("leds", out var l) ? l.GetInt32() : 30;
                    var port = strip.TryGetProperty("port", out var p) ? p.GetInt32() : 21324;
                    result._outputs.Add(new WledOutput(address, leds, port));
                }
            }
        }

        return result;
    }

    /// <summary>Colors are already intensity-scaled by the engine.</summary>
    public void Send(IReadOnlyList<(int R, int G, int B)> zones)
    {
        for (var i = _outputs.Count - 1; i >= 0; i--)
        {
            try
            {
                _outputs[i].Send(zones);
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                Console.Error.WriteLine($"Output dropped: {ex.Message}");
                _outputs[i].Dispose();
                _outputs.RemoveAt(i);
            }
        }
    }

    public static (byte R, byte G, byte B)[] Stretch(IReadOnlyList<(int R, int G, int B)> zones, int count)
    {
        var result = new (byte, byte, byte)[Math.Max(0, count)];
        for (var led = 0; led < result.Length; led++)
        {
            if (zones.Count == 1 || count == 1)
            {
                result[led] = Clamp(zones[0]);
                continue;
            }

            var position = led * (zones.Count - 1) / (double)(count - 1);
            var index = Math.Min((int)position, zones.Count - 2);
            var t = position - index;
            var a = zones[index];
            var b = zones[index + 1];
            result[led] = Clamp((
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t)));
        }

        return result;
    }

    private static (byte, byte, byte) Clamp((int R, int G, int B) c) =>
        ((byte)Math.Clamp(c.R, 0, 255), (byte)Math.Clamp(c.G, 0, 255), (byte)Math.Clamp(c.B, 0, 255));

    public void Dispose()
    {
        foreach (var output in _outputs)
        {
            output.Dispose();
        }

        _outputs.Clear();
    }
}

internal interface IZoneOutput : IDisposable
{
    void Send(IReadOnlyList<(int R, int G, int B)> zones);
}

/// <summary>Minimal OpenRGB SDK client, protocol 0 (no version negotiation).</summary>
internal sealed class OpenRgbClient : IZoneOutput
{
    private const uint RequestControllerCount = 0;
    private const uint RequestControllerData = 1;
    private const uint SetClientName = 50;
    private const uint UpdateLeds = 1050;
    private const uint SetCustomMode = 1100;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;

    public List<(uint Index, string Name, int Leds)> Devices { get; } = [];

    public OpenRgbClient(string host, int port, IReadOnlyCollection<int> wanted)
    {
        _tcp = new TcpClient { ReceiveTimeout = 2000, SendTimeout = 2000 };
        if (!_tcp.ConnectAsync(host, port).Wait(2000))
        {
            _tcp.Dispose();
            throw new IOException($"OpenRGB not reachable on {host}:{port}");
        }

        _stream = _tcp.GetStream();
        SendPacket(0, SetClientName, Encoding.ASCII.GetBytes("ASUS RGB Studio\0"));
        var count = BitConverter.ToUInt32(Request(0, RequestControllerCount));
        var indexes = wanted.Count > 0 ? wanted.Select(i => (uint)i) : Enumerable.Range(0, (int)count).Select(i => (uint)i);
        foreach (var index in indexes.Where(i => i < count))
        {
            var (name, leds) = ParseController(Request(index, RequestControllerData));
            if (leds > 0)
            {
                SendPacket(index, SetCustomMode, []);
                Devices.Add((index, name, leds));
            }
        }
    }

    public void Send(IReadOnlyList<(int R, int G, int B)> zones)
    {
        foreach (var (index, _, leds) in Devices)
        {
            var colors = RgbOutputs.Stretch(zones, leds);
            var body = new byte[4 + 2 + colors.Length * 4];
            BitConverter.TryWriteBytes(body.AsSpan(0, 4), (uint)body.Length);
            BitConverter.TryWriteBytes(body.AsSpan(4, 2), (ushort)colors.Length);
            for (var i = 0; i < colors.Length; i++)
            {
                body[6 + i * 4] = colors[i].R;
                body[7 + i * 4] = colors[i].G;
                body[8 + i * 4] = colors[i].B;
            }

            SendPacket(index, UpdateLeds, body);
        }
    }

    private void SendPacket(uint device, uint packet, byte[] data)
    {
        var header = new byte[16];
        Encoding.ASCII.GetBytes("ORGB").CopyTo(header, 0);
        BitConverter.TryWriteBytes(header.AsSpan(4), device);
        BitConverter.TryWriteBytes(header.AsSpan(8), packet);
        BitConverter.TryWriteBytes(header.AsSpan(12), (uint)data.Length);
        _stream.Write(header);
        _stream.Write(data);
    }

    private byte[] Request(uint device, uint packet)
    {
        SendPacket(device, packet, []);
        while (true)
        {
            var header = ReadExactly(16);
            if (Encoding.ASCII.GetString(header, 0, 4) != "ORGB")
            {
                throw new InvalidDataException("Unexpected OpenRGB reply.");
            }

            var reply = BitConverter.ToUInt32(header, 8);
            var data = ReadExactly((int)BitConverter.ToUInt32(header, 12));
            if (reply == packet)
            {
                return data;
            }
        }
    }

    private byte[] ReadExactly(int size)
    {
        var buffer = new byte[size];
        _stream.ReadExactly(buffer);
        return buffer;
    }

    internal static (string Name, int Leds) ParseController(byte[] data)
    {
        var offset = 8; // data size, device type

        string ReadString()
        {
            var length = BitConverter.ToUInt16(data, offset);
            var value = Encoding.UTF8.GetString(data, offset + 2, length).TrimEnd('\0');
            offset += 2 + length;
            return value;
        }

        ushort ReadU16()
        {
            var value = BitConverter.ToUInt16(data, offset);
            offset += 2;
            return value;
        }

        var name = ReadString();
        for (var i = 0; i < 4; i++)
        {
            ReadString(); // description, version, serial, location
        }

        var modeCount = ReadU16();
        offset += 4; // active mode
        for (var m = 0; m < modeCount; m++)
        {
            ReadString();
            offset += 9 * 4; // value, flags, speed min/max, colors min/max, speed, direction, color mode
            var colorCount = ReadU16();
            offset += colorCount * 4;
        }

        var zoneCount = ReadU16();
        for (var z = 0; z < zoneCount; z++)
        {
            ReadString();
            offset += 4 * 4; // type, leds min/max/count
            var matrixSize = ReadU16();
            offset += matrixSize; // matrix block
        }

        return (name, ReadU16());
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _tcp.Dispose();
    }
}

/// <summary>WLED realtime UDP (DRGB). WLED returns to its own effect 2 s after the last frame.</summary>
internal sealed class WledOutput(string host, int leds, int port) : IZoneOutput
{
    private readonly UdpClient _udp = new();
    private readonly int _leds = Math.Clamp(leds, 1, 490);

    public void Send(IReadOnlyList<(int R, int G, int B)> zones)
    {
        var colors = RgbOutputs.Stretch(zones, _leds);
        var payload = new byte[2 + colors.Length * 3];
        payload[0] = 2; // DRGB
        payload[1] = 2; // timeout in seconds
        for (var i = 0; i < colors.Length; i++)
        {
            payload[2 + i * 3] = colors[i].R;
            payload[3 + i * 3] = colors[i].G;
            payload[4 + i * 3] = colors[i].B;
        }

        _udp.Send(payload, payload.Length, host, port);
    }

    public void Dispose() => _udp.Dispose();
}
