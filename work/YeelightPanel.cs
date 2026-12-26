using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool background = args.Contains("--tray");
        bool created;
        using (var instance = new Mutex(true, @"Local\YeelightColor5Panel", out created))
        {
            if (!created)
            {
                if (!background) MessageBox.Show("Panel zaten çalışıyor. Bildirim alanındaki ampul simgesini aç.", "Yeelight Color5");
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var panel = new ControlPanel(background)) Application.Run(panel);
        }
    }

}

static class LocalBulbDiscovery
{
    private static readonly byte[] TargetMac = { 0x44, 0x23, 0x7C, 0xB2, 0xEC, 0x93 };

    [DllImport("iphlpapi.dll")]
    private static extern uint GetIpNetTable(IntPtr table, ref int size, bool order);

    [DllImport("iphlpapi.dll")]
    private static extern uint SendARP(uint destination, uint source, [Out] byte[] mac, ref uint length);

    [StructLayout(LayoutKind.Sequential)]
    private struct Neighbor
    {
        public uint InterfaceIndex;
        public uint MacLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] Mac;
        public uint Address;
        public uint Type;
    }

    private sealed class Subnet
    {
        public uint Address, Mask;
    }

    public static IPAddress Find(IPAddress excluded = null)
    {
        var subnets = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                adapter.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork &&
                address.IPv4Mask != null)
            .Select(address => new Subnet { Address = ToNumber(address.Address), Mask = ToNumber(address.IPv4Mask) })
            .Where(subnet => subnet.Mask != 0 && subnet.Mask < 0xfffffffe)
            .ToArray();

        uint excludedAddress = excluded == null ? 0 : ToNumber(excluded);
        foreach (var address in KnownNeighbors().Where(address => address != excludedAddress))
        {
            var subnet = subnets.FirstOrDefault(network => (network.Address & network.Mask) == (address & network.Mask));
            if (subnet != null && MatchesMac(address, subnet.Address)) return ToAddress(address);
        }

        var broadcastResults = subnets.AsParallel().Select(subnet => FindWithBroadcast(subnet, excludedAddress))
            .Where(address => address != null).ToArray();
        if (broadcastResults.Length > 0) return broadcastResults[0];

        var found = new System.Collections.Concurrent.ConcurrentQueue<IPAddress>();
        var candidates = subnets.SelectMany(ScanTargets).Where(entry => entry.Value != excludedAddress);
        Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = 48 },
            (entry, loop) =>
            {
                if (!MatchesMac(entry.Value, entry.Key)) return;
                found.Enqueue(ToAddress(entry.Value));
                loop.Stop();
            });
        IPAddress result;
        if (found.TryDequeue(out result)) return result;
        throw new IOException("Ampul yerel ağda bulunamadı. PC ve ampul aynı ağda olmalı.");
    }

    private static IPAddress FindWithBroadcast(Subnet subnet, uint excluded)
    {
        try
        {
            using (var socket = new UdpClient(new IPEndPoint(ToAddress(subnet.Address), 0)))
            {
                socket.EnableBroadcast = true;
                var broadcast = new IPEndPoint(ToAddress(subnet.Address | ~subnet.Mask), 54321);
                var hello = Bulb.MakeHello();
                socket.Send(hello, hello.Length, broadcast);
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                var peer = new IPEndPoint(IPAddress.Any, 0);
                while (deadline.ElapsedMilliseconds < 550)
                {
                    socket.Client.ReceiveTimeout = (int)Math.Max(1, 550 - deadline.ElapsedMilliseconds);
                    byte[] reply = socket.Receive(ref peer);
                    uint address = ToNumber(peer.Address);
                    if (address != excluded && peer.Port == 54321 && reply.Length == 32 && Bulb.ValidHeader(reply) &&
                        (address & subnet.Mask) == (subnet.Address & subnet.Mask) &&
                        MatchesMac(address, subnet.Address))
                        return peer.Address;
                }
            }
        }
        catch (SocketException) { }
        return null;
    }

    private static IEnumerable<KeyValuePair<uint, uint>> ScanTargets(Subnet subnet)
    {
        // Larger networks are handled by directed miIO discovery and the Windows neighbor table.
        uint mask = subnet.Mask < 0xfffff000 ? 0xffffff00 : subnet.Mask;
        uint first = subnet.Address & mask;
        uint last = first | ~mask;
        for (uint address = first + 1; address < last; address++)
            if (address != subnet.Address)
                yield return new KeyValuePair<uint, uint>(subnet.Address, address);
    }

    private static IEnumerable<uint> KnownNeighbors()
    {
        int size = 0;
        GetIpNetTable(IntPtr.Zero, ref size, false);
        for (int attempt = 0; attempt < 2 && size >= 4; attempt++)
        {
            IntPtr table = Marshal.AllocHGlobal(size);
            try
            {
                if (GetIpNetTable(table, ref size, false) != 0) continue;
                int rowSize = Marshal.SizeOf(typeof(Neighbor));
                int count = Math.Min(Marshal.ReadInt32(table), (size - 4) / rowSize);
                for (int index = 0; index < count; index++)
                {
                    var neighbor = (Neighbor)Marshal.PtrToStructure(IntPtr.Add(table, 4 + index * rowSize), typeof(Neighbor));
                    if (neighbor.MacLength == 6 && neighbor.Mac.Take(6).SequenceEqual(TargetMac))
                        yield return ToNumber(new IPAddress(BitConverter.GetBytes(neighbor.Address)));
                }
                yield break;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
    }

    private static bool MatchesMac(uint destination, uint source)
    {
        var mac = new byte[8];
        uint length = (uint)mac.Length;
        uint destinationNative = unchecked((uint)IPAddress.HostToNetworkOrder((int)destination));
        uint sourceNative = unchecked((uint)IPAddress.HostToNetworkOrder((int)source));
        return SendARP(destinationNative, sourceNative, mac, ref length) == 0 &&
            length == 6 && mac.Take(6).SequenceEqual(TargetMac);
    }

    private static uint ToNumber(IPAddress address)
    {
        return unchecked((uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(address.GetAddressBytes(), 0)));
    }

    private static IPAddress ToAddress(uint address)
    {
        return new IPAddress(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(unchecked((int)address))));
    }
}

sealed class Bulb
{
    public IPAddress Address { get; private set; }
    /// <summary>Kullanıcının girdiği IP; önce bu denenir, yanıt yoksa ağ taranır.</summary>
    public IPAddress ManualAddress { get; set; }
    private int requestId = new Random().Next(1000, 50000);
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    // Panel ve müzik modu iş parçacığı aynı ampule yazar; bağlan/yeniden bağlan adımları karışmasın.
    private readonly object gate = new object();

    public void Connect(byte[] token)
    {
        lock (gate) ConnectLocked(token);
    }

    public void Forget()
    {
        lock (gate) Address = null;
    }

    private void ConnectLocked(byte[] token)
    {
        if (ManualAddress != null)
        {
            Address = ManualAddress;
            try
            {
                VerifyModel(token);
                return;
            }
            catch (SocketException) { Address = null; }
        }
        Address = LocalBulbDiscovery.Find();
        try
        {
            try { VerifyModel(token); }
            catch (SocketException)
            {
                Address = LocalBulbDiscovery.Find(Address);
                VerifyModel(token);
            }
        }
        catch
        {
            Address = null;
            throw;
        }
    }

    private void VerifyModel(byte[] token)
    {
        var result = Send(token, "miIO.info") as Dictionary<string, object>;
        object model;
        if (result == null || !result.TryGetValue("model", out model) ||
            !Convert.ToString(model).StartsWith("yeelink.light", StringComparison.Ordinal))
            throw new IOException("Yanıt veren cihaz bir Yeelight ampulü değil.");
    }

    public object Control(byte[] token, string method, object[] arguments)
    {
        lock (gate)
        {
            if (Address == null) ConnectLocked(token);
            try { return Send(token, method, arguments); }
            catch (SocketException)
            {
                Address = null;
                ConnectLocked(token);
                return Send(token, method, arguments);
            }
        }
    }

    public BulbState GetState(byte[] token)
    {
        return BulbState.Parse(Control(token, "get_prop", BulbState.Props) as System.Collections.IList);
    }

    /// <summary>PC'nin ampule giden arayüzdeki adresi (müzik modunda ampul bu adrese bağlanır).</summary>
    public IPAddress LocalAddressTowardBulb()
    {
        var target = Address;
        if (target == null) throw new IOException("Ampul bağlı değil.");
        using (var udp = new UdpClient())
        {
            udp.Connect(target, 54321);
            return ((IPEndPoint)udp.Client.LocalEndPoint).Address;
        }
    }

    public object Send(byte[] token, string method, params object[] arguments)
    {
        using (var udp = new UdpClient())
        using (var aes = Aes.Create())
        using (var md5 = MD5.Create())
        {
            udp.Connect(Address, 54321);
            udp.Client.ReceiveTimeout = 3000;
            var peer = new IPEndPoint(IPAddress.Any, 0);
            var hello = MakeHello();
            udp.Send(hello, hello.Length);
            byte[] reply = udp.Receive(ref peer);
            if (!ValidHeader(reply) || reply.Length != 32)
                throw new IOException("Ampulden geçerli miIO bağlantı yanıtı gelmedi.");

            int id = Interlocked.Increment(ref requestId);
            byte[] clear = Encoding.UTF8.GetBytes(json.Serialize(new { id = id, method = method, @params = arguments }));
            aes.Key = md5.ComputeHash(token);
            aes.IV = md5.ComputeHash(Join(aes.Key, token));
            byte[] cipher;
            using (var encryptor = aes.CreateEncryptor())
                cipher = encryptor.TransformFinalBlock(clear, 0, clear.Length);

            var header = new byte[16];
            header[0] = 0x21;
            header[1] = 0x31;
            byte[] length = BitConverter.GetBytes(IPAddress.HostToNetworkOrder((short)(32 + cipher.Length)));
            Buffer.BlockCopy(length, 0, header, 2, 2);
            Buffer.BlockCopy(reply, 8, header, 8, 4);
            int timestamp = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(reply, 12));
            byte[] time = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(unchecked(timestamp + 1)));
            Buffer.BlockCopy(time, 0, header, 12, 4);

            byte[] packet = Join(header, md5.ComputeHash(Join(header, token, cipher)), cipher);
            udp.Send(packet, packet.Length);
            reply = udp.Receive(ref peer);
            if (!ValidHeader(reply) || reply.Length <= 32)
                throw new IOException("Ampulden geçerli komut yanıtı gelmedi.");

            var responseHeader = new byte[16];
            var responseCipher = new byte[reply.Length - 32];
            Buffer.BlockCopy(reply, 0, responseHeader, 0, 16);
            Buffer.BlockCopy(reply, 32, responseCipher, 0, responseCipher.Length);
            byte[] expected = md5.ComputeHash(Join(responseHeader, token, responseCipher));
            int mismatch = 0;
            for (int i = 0; i < expected.Length; i++) mismatch |= expected[i] ^ reply[16 + i];
            if (mismatch != 0) throw new IOException("Token doğrulaması başarısız.");

            byte[] decoded;
            using (var decryptor = aes.CreateDecryptor())
                decoded = decryptor.TransformFinalBlock(responseCipher, 0, responseCipher.Length);
            var payload = json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(decoded).TrimEnd('\0'));
            object responseId, error, result;
            if (!payload.TryGetValue("id", out responseId) || !id.Equals(responseId))
                throw new IOException("Yanıtın komut numarası uyuşmadı.");
            if (payload.TryGetValue("error", out error))
                throw new IOException("Ampul komutu reddetti: " + json.Serialize(error));
            if (!payload.TryGetValue("result", out result))
                throw new IOException("Komut sonucu eksik.");
            return result;
        }
    }

    public static byte[] MakeHello()
    {
        var hello = new byte[32];
        for (int i = 4; i < hello.Length; i++) hello[i] = 255;
        hello[0] = 0x21;
        hello[1] = 0x31;
        hello[3] = 32;
        return hello;
    }

    public static bool ValidHeader(byte[] packet)
    {
        return packet.Length >= 32 && packet[0] == 0x21 && packet[1] == 0x31 &&
            ((packet[2] << 8) | packet[3]) == packet.Length;
    }

    private static byte[] Join(params byte[][] parts)
    {
        int length = 0;
        foreach (var part in parts) length += part.Length;
        var bytes = new byte[length];
        int offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, bytes, offset, part.Length);
            offset += part.Length;
        }
        return bytes;
    }
}

/// <summary>get_prop yanıtından okunan ampul durumu.</summary>
sealed class BulbState
{
    public const int ModeRgb = 1;
    public const int ModeCt = 2;
    public const int ModeHsv = 3;
    public static readonly object[] Props = { "power", "bright", "ct", "rgb", "color_mode", "hue", "sat", "delayoff" };

    public bool Power;
    public int Bright = 50;
    public int Ct = 4000;
    public int Rgb = 0xFFFFFF;
    public int Mode = ModeCt;
    public int Hue;
    public int Sat = 100;
    public int DelayOff;

    public static BulbState Parse(System.Collections.IList values)
    {
        if (values == null || values.Count < Props.Length)
            throw new IOException("Ampul durumu okunamadı.");
        var state = new BulbState();
        state.Power = Convert.ToString(values[0]) == "on";
        state.Bright = IntAt(values, 1, state.Bright);
        state.Ct = IntAt(values, 2, state.Ct);
        state.Rgb = IntAt(values, 3, state.Rgb);
        state.Mode = IntAt(values, 4, state.Mode);
        state.Hue = IntAt(values, 5, state.Hue);
        state.Sat = IntAt(values, 6, state.Sat);
        state.DelayOff = IntAt(values, 7, state.DelayOff);
        return state;
    }

    private static int IntAt(System.Collections.IList values, int index, int fallback)
    {
        int number;
        string text = Convert.ToString(values[index], System.Globalization.CultureInfo.InvariantCulture);
        return int.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out number) ? number : fallback;
    }

    public Color DisplayColor()
    {
        switch (Mode)
        {
            case ModeRgb: return ColorMath.FromPacked(Rgb);
            case ModeHsv: return ColorMath.FromHsv(Hue, Sat / 100.0);
            default: return ColorMath.FromCt(Ct);
        }
    }
}

static class ColorMath
{
    public const int MinCt = 1700;
    public const int MaxCt = 6500;
    private static readonly Color Warm = Color.FromArgb(0xFF, 0x8A, 0x2A);
    private static readonly Color Neutral = Color.FromArgb(0xFF, 0xE2, 0xB8);
    private static readonly Color Cool = Color.FromArgb(0xDC, 0xE8, 0xFF);

    /// <summary>Tam parlaklıkta HSV rengi (ton 0–359, doygunluk 0–1).</summary>
    public static Color FromHsv(double hue, double saturation)
    {
        double h = ((hue % 360) + 360) % 360 / 60.0;
        double s = Math.Max(0, Math.Min(1, saturation));
        int sector = (int)Math.Floor(h) % 6;
        double f = h - Math.Floor(h);
        int p = (int)Math.Round(255 * (1 - s));
        int q = (int)Math.Round(255 * (1 - s * f));
        int t = (int)Math.Round(255 * (1 - s * (1 - f)));
        switch (sector)
        {
            case 0: return Color.FromArgb(255, t, p);
            case 1: return Color.FromArgb(q, 255, p);
            case 2: return Color.FromArgb(p, 255, t);
            case 3: return Color.FromArgb(p, q, 255);
            case 4: return Color.FromArgb(t, p, 255);
            default: return Color.FromArgb(255, p, q);
        }
    }

    public static Color FromCt(int kelvin)
    {
        if (kelvin < 4000) return Lerp(Warm, Neutral, (kelvin - MinCt) / 2300.0);
        return Lerp(Neutral, Cool, (kelvin - 4000) / 2500.0);
    }

    public static Color FromPacked(int rgb)
    {
        return Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    public static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Max(0, Math.Min(1, t));
        return Color.FromArgb(
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static bool IsLight(Color color)
    {
        return color.R * 0.3 + color.G * 0.59 + color.B * 0.11 > 153;
    }
}

sealed class Scene
{
    public readonly string Name;
    public readonly string Glyph;
    public readonly object[] Params;

    public Scene(string name, string glyph, params object[] parameters)
    {
        Name = name;
        Glyph = glyph;
        Params = parameters;
    }
}

/// <summary>Telefon uygulamasındaki sahnelerle aynı (set_scene parametreleri).</summary>
static class Scenes
{
    public static readonly Scene[] All =
    {
        new Scene("Okuma", "📖", "ct", 4500, 100),
        new Scene("Rahat", "🛋", "ct", 2700, 60),
        new Scene("Gece", "🌙", "ct", 1700, 1),
        new Scene("Film", "🎬", "color", 0x2040FF, 12),
        new Scene("Romantik", "💗", "color", 0xFF3C8C, 40),
        new Scene("Gün batımı", "🌇", "color", 0xFF6A00, 70),
        new Scene("Mum", "🕯", "cf", 0, 0, "800,2,2100,50,800,2,2100,30,1200,2,2100,80,600,2,2100,40"),
        new Scene("Disko", "🎉", "cf", 0, 0, "500,1,16711680,100,500,1,65280,100,500,1,255,100,500,1,16776960,100"),
        new Scene("Nefes", "🌊", "cf", 0, 0, "2500,1,3355647,100,2500,1,3355647,5"),
        new Scene("Gün doğumu", "🌅", "cf", 3, 1, "50,1,16731392,1,360000,2,1700,10,540000,2,2700,100"),
    };
}

static class TimerMath
{
    /// <summary>Verilen saate (bugün geçtiyse yarın) kalan dakika, yukarı yuvarlanmış.</summary>
    public static int MinutesUntilClock(DateTime now, int hour, int minute)
    {
        var next = now.Date.AddHours(hour).AddMinutes(minute);
        if (next <= now) next = next.AddDays(1);
        return Math.Max(1, (int)Math.Ceiling((next - now).TotalMinutes));
    }
}

/// <summary>%LOCALAPPDATA%\YeelightColor5\ayarlar.txt: anahtar=değer satırları (token ayrı, DPAPI ile şifreli).</summary>
static class AppSettings
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YeelightColor5");
    public static readonly string TokenPath = Path.Combine(Folder, "token.bin");
    private static readonly string FilePath = Path.Combine(Folder, "ayarlar.txt");
    private static Dictionary<string, string> values;

    public static void Load()
    {
        var loaded = new Dictionary<string, string>();
        if (File.Exists(FilePath))
        {
            foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                int split = line.IndexOf('=');
                if (split > 0) loaded[line.Substring(0, split)] = line.Substring(split + 1);
            }
        }
        values = loaded;
    }

    public static string Get(string key, string fallback)
    {
        string value;
        return values != null && values.TryGetValue(key, out value) ? value : fallback;
    }

    public static float GetFloat(string key, float fallback)
    {
        float number;
        return float.TryParse(Get(key, null), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out number) ? number : fallback;
    }

    public static void Set(string key, string value)
    {
        if (values == null) values = new Dictionary<string, string>();
        if (value == null) values.Remove(key);
        else values[key] = value;
    }

    public static void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(FilePath, values.Select(pair => pair.Key + "=" + pair.Value), Encoding.UTF8);
    }
}
