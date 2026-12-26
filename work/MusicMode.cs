using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Telefon uygulamasındaki müzik modunun PC karşılığı. Mikrofon yerine PC'de çalan ses (WASAPI loopback) dinlenir.
// Akış: miIO ile set_music [1, pcIp, port] → ampul PC'ye TCP ile bağlanır → bu bağlantıdan kotasız set_scene gönderilir.

sealed class MusicColor
{
    public readonly string Name;
    public readonly int Hue;
    public readonly int Sat;

    public MusicColor(string name, int hue, int sat)
    {
        Name = name;
        Hue = hue;
        Sat = sat;
    }

    public static readonly MusicColor[] All =
    {
        new MusicColor("Kırmızı", 0, 100), new MusicColor("Turuncu", 25, 100), new MusicColor("Sarı", 50, 100),
        new MusicColor("Yeşil", 120, 100), new MusicColor("Turkuaz", 175, 100), new MusicColor("Mavi", 230, 100),
        new MusicColor("Mor", 275, 100), new MusicColor("Pembe", 320, 100), new MusicColor("Beyaz", 0, 0),
    };
}

enum MusicStyle { Disco, Spectrum, Flow, Pulse }

sealed class MusicFrame
{
    public float Level;
    public bool Beat;
    public int Hue;
    public int Sat;
    public int Bright;
}

/// <summary>Ses seviyesi, bant enerjileri ve vuruş — ortam gürültüsüne göre kendini ayarlar.</summary>
sealed class MusicAnalyzer
{
    private const int BeatCooldownMs = 150;
    public float Level, Bass, Mid, Treble;
    public bool Beat;
    private float peak = 0.02f;
    private float bassAverage;
    private readonly float[] bandPeak = { 1e-3f, 1e-3f, 1e-3f };
    private long lastBeat = long.MinValue / 2;

    /// <summary>Keskin tepki: zirveleri öne çıkarır, alçak sesleri bastırır.</summary>
    public float Punch { get { return Level * Level * Level; } }

    public void Feed(float rms, float bass, float mid, float treble, float sensitivity, long nowMs)
    {
        // %0 yalnızca yüksek sese, %100 fısıltıya bile tepki verir (logaritmik eşik).
        float gate = 0.02f * (float)Math.Pow(10, -2.2 * sensitivity);
        peak = Math.Max(0.01f, Math.Max(rms, peak * 0.997f));
        float raw = rms < gate ? 0f :
            Clamp01((float)(Math.Log10(rms / gate) / Math.Max(Math.Log10(peak / gate), 0.05)));
        float boosted = Clamp01(raw * (0.5f + sensitivity));
        Level = boosted > Level ? boosted : Level * 0.35f + boosted * 0.65f;

        float[] bands = { bass, mid, treble };
        for (int i = 0; i < 3; i++) bandPeak[i] = Math.Max(1e-3f, Math.Max(bands[i], bandPeak[i] * 0.995f));
        Bass = bass / bandPeak[0];
        Mid = mid / bandPeak[1];
        Treble = treble / bandPeak[2];

        float threshold = 2.1f - sensitivity * 0.9f;
        Beat = rms > gate && bass > bassAverage * threshold && bass > bandPeak[0] * 0.35f &&
            nowMs - lastBeat > BeatCooldownMs;
        if (Beat) lastBeat = nowMs;
        bassAverage = bassAverage * 0.95f + bass * 0.05f;
    }

    private static float Clamp01(float value)
    {
        return Math.Max(0f, Math.Min(1f, value));
    }
}

/// <summary>Analizden ampul rengine: stil başına farklı davranış; palet seçiliyse yalnızca o renkler.</summary>
sealed class MusicLook
{
    public int Hue, Sat = 100, Bright = 1;
    private readonly Random random;
    private float h, s = 100f, flash, phase;
    private int index;

    public MusicLook(Random random)
    {
        this.random = random;
        h = random.Next(360);
    }

    public void Step(MusicAnalyzer a, MusicStyle style, MusicColor[] palette)
    {
        flash *= 0.45f;
        bool auto = palette.Length == 0;
        float bright;
        switch (style)
        {
            case MusicStyle.Disco:
                if (a.Beat)
                {
                    flash = 1f;
                    if (auto)
                    {
                        h = (h + 60 + random.Next(150)) % 360;
                        s = 100f;
                    }
                    else Jump(palette);
                }
                else if (palette.Length == 1) Jump(palette);
                bright = 1 + 49 * a.Punch + 50 * flash;
                break;
            case MusicStyle.Spectrum:
                if (auto)
                {
                    // Bas kırmızı (0°), orta yeşil (120°), tiz mavi (240°): renk çarkında ağırlıklı ortalama.
                    float[] weights = { a.Bass * 1.3f, a.Mid, a.Treble * 1.2f };
                    float x = 0, y = 0;
                    for (int i = 0; i < 3; i++)
                    {
                        double angle = i * 120 * Math.PI / 180;
                        x += weights[i] * (float)Math.Cos(angle);
                        y += weights[i] * (float)Math.Sin(angle);
                    }
                    float target = (float)((Math.Atan2(y, x) * 180 / Math.PI + 360) % 360);
                    h = BlendHue(h, target, 0.8f);
                    s = 60 + 40 * Math.Min(1f, (float)Math.Sqrt(x * x + y * y));
                }
                else
                {
                    // Bas → paletin ilk rengi, tiz → son rengi.
                    float total = a.Bass * 1.3f + a.Mid + a.Treble * 1.2f;
                    float position = total <= 0 ? 0 : (a.Mid * 0.5f + a.Treble * 1.2f) / total;
                    float[] color = Along(palette, position * (palette.Length - 1));
                    h = BlendHue(h, color[0], 0.8f);
                    s += (color[1] - s) * 0.8f;
                }
                bright = 1 + 99 * a.Punch;
                break;
            case MusicStyle.Flow:
                float speed = 1f + 12f * a.Level + (a.Beat ? 35f : 0f);
                if (auto)
                {
                    h = (h + speed) % 360;
                    s = 100f;
                }
                else
                {
                    // Renkler arasında sesle hızlanan geçiş (360° yerine palet boyunca).
                    phase = (phase + speed / 90f) % palette.Length;
                    float[] color = Along(palette.Concat(new[] { palette[0] }).ToArray(), phase);
                    h = color[0];
                    s = color[1];
                }
                bright = 1 + 99 * a.Punch;
                break;
            default:
                if (a.Beat)
                {
                    flash = 1f;
                    if (auto) h = (h + 40) % 360;
                    else Jump(palette);
                }
                else if (palette.Length == 1) Jump(palette);
                if (auto) s = 100f;
                bright = 1 + 10 * a.Punch + 89 * flash;
                break;
        }
        Hue = (int)Math.Round(h) % 360;
        // Vuruş stilinde flaş anı beyaz; renk seçiliyse flaş da o renkte kalır.
        bool whiteFlash = style == MusicStyle.Pulse && auto && flash > 0.6f;
        Sat = whiteFlash ? 0 : Math.Max(0, Math.Min(100, (int)Math.Round(s)));
        Bright = Math.Max(1, Math.Min(100, (int)Math.Round(bright)));
    }

    /// <summary>Vuruşta paletteki başka bir renge geç.</summary>
    private void Jump(MusicColor[] palette)
    {
        if (palette.Length > 1) index = (index + 1 + random.Next(palette.Length - 1)) % palette.Length;
        var color = palette[index % palette.Length];
        h = color.Hue;
        s = color.Sat;
    }

    /// <summary>Palet üzerinde kesirli konum: iki komşu renk arasında ton ve doygunluk karışımı.</summary>
    private static float[] Along(MusicColor[] palette, float position)
    {
        int i = Math.Max(0, Math.Min(palette.Length - 1, (int)position));
        int j = Math.Min(i + 1, palette.Length - 1);
        float t = Math.Max(0f, Math.Min(1f, position - i));
        var a = palette[i];
        var b = palette[j];
        // Beyaz (doygunluk 0) ile geçişte tonu karşı renkten al, yoksa grilikten geçer.
        float hueA = a.Sat == 0 ? b.Hue : a.Hue;
        float hueB = b.Sat == 0 ? a.Hue : b.Hue;
        return new[] { BlendHue(hueA, hueB, t), a.Sat + (b.Sat - a.Sat) * t };
    }

    private static float BlendHue(float from, float to, float t)
    {
        float delta = ((to - from + 540) % 360) - 180;
        return (from + delta * t + 360) % 360;
    }
}

static class AudioMath
{
    public const int FrameSize = 1024;

    /// <summary>Frekansın FFT kutusu (kutu genişliği = örnekleme hızı / FrameSize).</summary>
    public static int Bin(double hertz, int sampleRate)
    {
        return Math.Max(1, (int)Math.Round(hertz * FrameSize / sampleRate));
    }

    /// <summary>Yerinde, ikinin kuvveti uzunlukta Cooley–Tukey FFT.</summary>
    public static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }
            j ^= bit;
            if (i < j)
            {
                Swap(re, i, j);
                Swap(im, i, j);
            }
        }
        for (int length = 2; length <= n; length <<= 1)
        {
            double angle = -2 * Math.PI / length;
            float wr = (float)Math.Cos(angle);
            float wi = (float)Math.Sin(angle);
            int half = length / 2;
            for (int start = 0; start < n; start += length)
            {
                float cr = 1f, ci = 0f;
                for (int k = 0; k < half; k++)
                {
                    int top = start + k;
                    int bottom = top + half;
                    float xr = re[bottom] * cr - im[bottom] * ci;
                    float xi = re[bottom] * ci + im[bottom] * cr;
                    re[bottom] = re[top] - xr;
                    im[bottom] = im[top] - xi;
                    re[top] += xr;
                    im[top] += xi;
                    float next = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = next;
                }
            }
        }
    }

    public static float BandAverage(float[] re, float[] im, int from, int to)
    {
        float sum = 0;
        for (int i = from; i <= to; i++) sum += (float)Math.Sqrt(re[i] * re[i] + im[i] * im[i]);
        return sum / (to - from + 1);
    }

    private static void Swap(float[] values, int a, int b)
    {
        float t = values[a];
        values[a] = values[b];
        values[b] = t;
    }
}

/// <summary>Varsayılan hoparlörde çalan sesi (WASAPI loopback, paylaşımlı mod) mono örnek olarak okur.</summary>
sealed class LoopbackCapture : IDisposable
{
    private const int StreamFlagsLoopback = 0x00020000;
    private const int BufferFlagsSilent = 0x2;
    private const long BufferDuration = 2000000; // 200 ms, 100 ns biriminde
    private const int PollMs = 5;
    // Hiç ses çalmıyorken Windows paket üretmez; analiz sönümlensin diye sessizlik eklenir.
    private const int SilenceFillMs = 40;
    private const ushort FormatPcm = 1;
    private const ushort FormatFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;
    private static readonly Guid SubtypeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypePcm = new Guid("00000001-0000-0010-8000-00aa00389b71");

    public readonly int SampleRate;
    private readonly int channels;
    private readonly bool isFloat;
    private readonly IAudioClient client;
    private readonly IAudioCaptureClient capture;
    private readonly Queue<float> pending = new Queue<float>();

    public LoopbackCapture()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        IMMDevice device;
        enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device);
        Guid clientId = typeof(IAudioClient).GUID;
        object activated;
        device.Activate(ref clientId, 23 /* CLSCTX_ALL */, IntPtr.Zero, out activated);
        client = (IAudioClient)activated;

        IntPtr format;
        client.GetMixFormat(out format);
        try
        {
            ushort tag = (ushort)Marshal.ReadInt16(format, 0);
            channels = Marshal.ReadInt16(format, 2);
            SampleRate = Marshal.ReadInt32(format, 4);
            int bits = Marshal.ReadInt16(format, 14);
            if (tag == FormatExtensible)
            {
                var subtype = (Guid)Marshal.PtrToStructure(IntPtr.Add(format, 24), typeof(Guid));
                tag = subtype == SubtypeFloat ? FormatFloat : subtype == SubtypePcm ? FormatPcm : (ushort)0;
            }
            isFloat = tag == FormatFloat && bits == 32;
            if (!isFloat && !(tag == FormatPcm && bits == 16))
                throw new IOException("Ses aygıtının biçimi desteklenmiyor (" + bits + " bit).");
            client.Initialize(0 /* paylaşımlı */, StreamFlagsLoopback, BufferDuration, 0, format, IntPtr.Zero);
        }
        finally { Marshal.FreeCoTaskMem(format); }

        Guid captureId = typeof(IAudioCaptureClient).GUID;
        object service;
        client.GetService(ref captureId, out service);
        capture = (IAudioCaptureClient)service;
        client.Start();
    }

    /// <summary>destination dolana ya da cancelled true olana kadar bekler; iptalde false döner.</summary>
    public bool Fill(float[] destination, Func<bool> cancelled)
    {
        int idleMs = 0;
        while (pending.Count < destination.Length)
        {
            if (cancelled()) return false;
            uint packet;
            capture.GetNextPacketSize(out packet);
            if (packet == 0)
            {
                Thread.Sleep(PollMs);
                idleMs += PollMs;
                if (idleMs >= SilenceFillMs)
                {
                    for (int i = SampleRate * SilenceFillMs / 1000; i > 0; i--) pending.Enqueue(0f);
                    idleMs = 0;
                }
                continue;
            }
            idleMs = 0;
            IntPtr data;
            uint frames, flags;
            ulong devicePosition, counterPosition;
            capture.GetBuffer(out data, out frames, out flags, out devicePosition, out counterPosition);
            try { Enqueue(data, (int)frames, (flags & BufferFlagsSilent) != 0); }
            finally { capture.ReleaseBuffer(frames); }
        }
        for (int i = 0; i < destination.Length; i++) destination[i] = pending.Dequeue();
        return true;
    }

    private void Enqueue(IntPtr data, int frames, bool silent)
    {
        if (silent)
        {
            for (int i = 0; i < frames; i++) pending.Enqueue(0f);
            return;
        }
        int count = frames * channels;
        var mixed = new float[count];
        if (isFloat) Marshal.Copy(data, mixed, 0, count);
        else
        {
            var raw = new short[count];
            Marshal.Copy(data, raw, 0, count);
            for (int i = 0; i < count; i++) mixed[i] = raw[i] / 32768f;
        }
        for (int frame = 0; frame < frames; frame++)
        {
            float sum = 0;
            for (int channel = 0; channel < channels; channel++) sum += mixed[frame * channels + channel];
            pending.Enqueue(sum / channels);
        }
    }

    public void Dispose()
    {
        client.Stop();
        Marshal.ReleaseComObject(capture);
        Marshal.ReleaseComObject(client);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong counterPosition);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }
}

enum StreamSource { Sound, Screen }

/// <summary>Müzik/ekran modunu ayrı iş parçacığında yürütür; bitince ampulü eski haline döndürür.</summary>
sealed class MusicEngine
{
    private const int AcceptTimeoutMs = 6000;
    private const int SendIntervalMs = 30; // ~30 Hz: akıcı, ampulü boğmuyor
    private const double BassFromHz = 43, BassToHz = 260, MidToHz = 2000, TrebleToHz = 8000;

    public volatile MusicStyle Style = MusicStyle.Disco;
    public volatile float Sensitivity = 0.6f;
    public volatile float MaxBright = 1f;
    public volatile MusicColor[] Palette = new MusicColor[0];
    public readonly ScreenSync Screen = new ScreenSync();

    /// <summary>İş parçacığından çağrılır; dinleyen UI'ye kendisi taşımalı.</summary>
    public event Action<string> StatusChanged;
    public event Action<MusicFrame> FrameReady;
    /// <summary>Hata mesajı ya da düzgün bitişte null.</summary>
    public event Action<string> Stopped;

    private volatile bool running, stopRequested;
    private volatile StreamSource source;

    public bool Running { get { return running; } }

    /// <summary>Çalışan (ya da son çalışan) modun kaynağı.</summary>
    public StreamSource Source { get { return source; } }

    public void Start(Bulb bulb, byte[] token, StreamSource from)
    {
        if (running) return;
        running = true;
        stopRequested = false;
        source = from;
        var key = (byte[])token.Clone();
        var worker = new Thread(() => Run(bulb, key)) { IsBackground = true, Name = "music" };
        worker.Start();
    }

    public void Stop()
    {
        stopRequested = true;
    }

    private void Run(Bulb bulb, byte[] token)
    {
        BulbState saved = null;
        bool musicOn = false;
        string error = null;
        try
        {
            Raise(StatusChanged, "Ampule bağlanıyor…");
            saved = bulb.GetState(token);
            if (!saved.Power) bulb.Control(token, "set_power", new object[] { "on", "sudden", 0 });
            if (source == StreamSource.Screen)
            {
                Stream(bulb, token, ScreenSync.LiveStatus, output => Screen.Pump(output, () => stopRequested,
                    frame => Raise(FrameReady, frame), text => Raise(StatusChanged, text)), ref musicOn);
            }
            else
            {
                using (var audio = new LoopbackCapture())
                    Stream(bulb, token, "PC sesi dinleniyor ♪", output => Analyze(audio, output), ref musicOn);
            }
        }
        catch (Exception ex) { error = ex is SocketException ? "Ampul yanıt vermedi." : ex.Message; }
        finally
        {
            string cleanupError = Cleanup(bulb, token, musicOn, saved);
            if (error == null) error = cleanupError;
            Array.Clear(token, 0, token.Length);
            running = false;
            Raise(Stopped, error);
        }
    }

    private void Stream(Bulb bulb, byte[] token, string liveStatus, Action<Stream> pump, ref bool musicOn)
    {
        var localIp = bulb.LocalAddressTowardBulb();
        var listener = new TcpListener(localIp, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            bulb.Control(token, "set_music", new object[] { 1, localIp.ToString(), port });
            musicOn = true;
            var accept = listener.BeginAcceptTcpClient(null, null);
            if (!accept.AsyncWaitHandle.WaitOne(AcceptTimeoutMs))
                throw new IOException("Ampul PC'ye bağlanamadı. Windows Güvenlik Duvarı'nda bu uygulamaya özel ağ izni ver.");
            using (var connection = listener.EndAcceptTcpClient(accept))
            {
                connection.NoDelay = true;
                Raise(StatusChanged, liveStatus);
                pump(connection.GetStream());
            }
        }
        finally { listener.Stop(); }
    }

    private void Analyze(LoopbackCapture audio, Stream output)
    {
        int n = AudioMath.FrameSize;
        int rate = audio.SampleRate;
        int bassFrom = AudioMath.Bin(BassFromHz, rate);
        int bassTo = AudioMath.Bin(BassToHz, rate);
        int midTo = AudioMath.Bin(MidToHz, rate);
        int trebleTo = Math.Min(n / 2 - 1, AudioMath.Bin(TrebleToHz, rate));
        var samples = new float[n];
        var re = new float[n];
        var im = new float[n];
        var window = new float[n];
        for (int i = 0; i < n; i++) window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));
        var analyzer = new MusicAnalyzer();
        var look = new MusicLook(new Random());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long lastSend = -SendIntervalMs;
        int commandId = 1;

        while (audio.Fill(samples, () => stopRequested))
        {
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                sum += samples[i] * samples[i];
                re[i] = samples[i] * window[i];
                im[i] = 0;
            }
            AudioMath.Fft(re, im);
            long now = clock.ElapsedMilliseconds;
            analyzer.Feed((float)Math.Sqrt(sum / n),
                AudioMath.BandAverage(re, im, bassFrom, bassTo),
                AudioMath.BandAverage(re, im, bassTo + 1, midTo),
                AudioMath.BandAverage(re, im, midTo + 1, trebleTo),
                Sensitivity, now);
            look.Step(analyzer, Style, Palette);
            int bright = Math.Max(1, Math.Min(100, (int)Math.Round(look.Bright * MaxBright)));
            Raise(FrameReady, new MusicFrame
            {
                Level = analyzer.Level, Beat = analyzer.Beat, Hue = look.Hue, Sat = look.Sat, Bright = bright
            });
            if (now - lastSend >= SendIntervalMs || analyzer.Beat)
            {
                SendScene(output, commandId++, look.Hue, look.Sat, bright);
                lastSend = now;
            }
        }
    }

    /// <summary>set_scene renk+parlaklığı tek komutta, geçişsiz uygular; akıcılığı sık gönderim sağlıyor.</summary>
    public static void SendScene(Stream output, int commandId, int hue, int sat, int bright)
    {
        string command = string.Format(CultureInfo.InvariantCulture,
            "{{\"id\":{0},\"method\":\"set_scene\",\"params\":[\"hsv\",{1},{2},{3}]}}\r\n",
            commandId, hue, sat, bright);
        byte[] bytes = Encoding.ASCII.GetBytes(command);
        output.Write(bytes, 0, bytes.Length);
    }

    /// <summary>Müzik modunu kapatıp önceki rengi geri yükler; ilk hatayı döndürür.</summary>
    private static string Cleanup(Bulb bulb, byte[] token, bool musicOn, BulbState saved)
    {
        try
        {
            if (musicOn) bulb.Control(token, "set_music", new object[] { 0 });
            if (saved == null) return null;
            if (!saved.Power) bulb.Control(token, "set_power", new object[] { "off", "smooth", 500 });
            else if (saved.Mode == BulbState.ModeRgb)
                bulb.Control(token, "set_scene", new object[] { "color", saved.Rgb, saved.Bright });
            else if (saved.Mode == BulbState.ModeHsv)
                bulb.Control(token, "set_scene", new object[] { "hsv", saved.Hue, saved.Sat, saved.Bright });
            else bulb.Control(token, "set_scene", new object[] { "ct", saved.Ct, saved.Bright });
            return null;
        }
        catch (Exception ex) { return "Ampul eski rengine döndürülemedi: " + ex.Message; }
    }

    private static void Raise<T>(Action<T> handler, T value)
    {
        if (handler != null) handler(value);
    }
}

/// <summary>Müzik ve ekran sekmelerinin ortak parçaları: başlat düğmesi, renkler, etiket/kaydırıcı yardımcıları.</summary>
abstract class StreamTab : Panel
{
    protected static readonly Color Muted = Color.FromArgb(138, 148, 168);
    protected static readonly Color Accent = Color.FromArgb(255, 185, 56);
    protected static readonly Color ErrorColor = Color.FromArgb(255, 138, 128);
    protected static readonly Color PreviewIdle = Color.FromArgb(42, 48, 64);
    public readonly Button StartButton;

    protected StreamTab()
    {
        StartButton = new Button { FlatStyle = FlatStyle.Flat };
        StartButton.FlatAppearance.BorderSize = 0;
        Controls.Add(StartButton);
    }

    public abstract void ShowFrame(MusicFrame frame);
    public abstract void ShowStatus(string text);
    /// <summary>error: son çalışmanın hatası (yoksa null).</summary>
    public abstract void SetRunning(bool running, string error);

    protected void StyleStartButton(bool running, string idleText)
    {
        StartButton.Text = running ? "Durdur" : idleText;
        StartButton.BackColor = running ? Color.FromArgb(90, 52, 69) : Accent;
        StartButton.ForeColor = running ? Color.White : Color.FromArgb(26, 26, 26);
    }

    protected Label AddLabel(string text, int x, int y, int width, Color color)
    {
        var label = new Label { Text = text, ForeColor = color };
        label.SetBounds(x, y, width, 20);
        Controls.Add(label);
        return label;
    }

    protected TrackBar AddSlider(int minimum, int maximum, int value, int y)
    {
        var slider = new TrackBar
        {
            Minimum = minimum, Maximum = maximum, Value = Math.Max(minimum, Math.Min(maximum, value)),
            TickStyle = TickStyle.None, AutoSize = false, SmallChange = 5, LargeChange = 10
        };
        slider.SetBounds(-7, y, 446, 28);
        Controls.Add(slider);
        return slider;
    }
}

/// <summary>Müzik sekmesi: önizleme, stil, renk paleti, parlaklık, hassasiyet, başlat/durdur.</summary>
sealed class MusicTab : StreamTab
{
    private static readonly string[] StyleNames = { "Disko", "Spektrum", "Akış", "Vuruş" };
    private static readonly Color Idle = Color.FromArgb(36, 43, 59);
    private static readonly Color Selected = Color.FromArgb(58, 69, 96);

    private readonly MusicEngine engine;
    private readonly Panel preview, levelTrack, levelFill;
    private readonly Label previewText, paletteInfo, brightLabel, sensitivityLabel, hint;
    private readonly Button[] styleButtons = new Button[StyleNames.Length];
    private readonly ColorDot autoDot;
    private readonly ColorDot[] dots = new ColorDot[MusicColor.All.Length];
    private readonly TrackBar brightSlider, sensitivitySlider;

    public MusicTab(MusicEngine engine)
    {
        this.engine = engine;
        LoadSettings();

        preview = new Panel { BackColor = Color.FromArgb(42, 48, 64) };
        preview.SetBounds(0, 0, 432, 48);
        previewText = new Label { Text = "Müzik modu kapalı", BackColor = Color.Transparent, ForeColor = Color.White };
        previewText.SetBounds(12, 4, 408, 22);
        levelTrack = new Panel { BackColor = Color.FromArgb(70, 76, 92) };
        levelTrack.SetBounds(12, 30, 408, 7);
        levelFill = new Panel { BackColor = Color.White, Width = 0, Height = 7 };
        levelTrack.Controls.Add(levelFill);
        preview.Controls.Add(previewText);
        preview.Controls.Add(levelTrack);
        Controls.Add(preview);

        for (int i = 0; i < StyleNames.Length; i++)
        {
            int style = i;
            var button = new Button { Text = StyleNames[i], FlatStyle = FlatStyle.Flat, ForeColor = Color.White };
            button.FlatAppearance.BorderSize = 0;
            button.SetBounds(i * 111, 56, 99, 30);
            button.Click += delegate { SelectStyle((MusicStyle)style); };
            styleButtons[i] = button;
            Controls.Add(button);
        }

        AddLabel("Renkler", 0, 94, 200, Color.White);
        paletteInfo = AddLabel("", 232, 94, 200, Muted);
        paletteInfo.TextAlign = ContentAlignment.TopRight;
        autoDot = new ColorDot(null);
        autoDot.SetBounds(0, 116, 30, 30);
        autoDot.Click += delegate { ClearPalette(); };
        Controls.Add(autoDot);
        for (int i = 0; i < dots.Length; i++)
        {
            var dot = new ColorDot(MusicColor.All[i]);
            dot.SetBounds(40 + i * 43, 116, 30, 30);
            dot.Click += delegate
            {
                dot.Checked = !dot.Checked;
                ApplyPalette();
            };
            dots[i] = dot;
            Controls.Add(dot);
        }

        brightLabel = AddLabel("", 0, 152, 432, Color.White);
        brightSlider = AddSlider(5, 100, (int)Math.Round(engine.MaxBright * 100), 172);
        brightSlider.ValueChanged += delegate { ApplySliders(); };
        sensitivityLabel = AddLabel("", 0, 204, 432, Color.White);
        sensitivitySlider = AddSlider(0, 100, (int)Math.Round(engine.Sensitivity * 100), 224);
        sensitivitySlider.ValueChanged += delegate { ApplySliders(); };

        StartButton.SetBounds(0, 258, 432, 36);
        hint = AddLabel("", 0, 298, 432, Muted);
        hint.Height = 34;

        foreach (var dot in dots) dot.Checked = engine.Palette.Contains(dot.Color);
        RefreshStyle();
        RefreshPaletteInfo();
        RefreshSliderLabels();
        SetRunning(false, null);
    }

    public override void ShowFrame(MusicFrame frame)
    {
        Color color = ColorMath.FromHsv(frame.Hue, frame.Sat / 100.0);
        preview.BackColor = ColorMath.Lerp(Color.FromArgb(21, 26, 38), color, 0.25 + 0.6 * frame.Bright / 100.0);
        levelFill.BackColor = frame.Beat ? Color.White : ColorMath.Lerp(color, Color.White, 0.3);
        levelFill.Width = (int)Math.Round(levelTrack.Width * Math.Max(0f, Math.Min(1f, frame.Level)));
    }

    public override void ShowStatus(string text)
    {
        previewText.Text = text;
    }

    public override void SetRunning(bool running, string error)
    {
        StyleStartButton(running, "Müzik modunu başlat");
        if (!running)
        {
            previewText.Text = "Müzik modu kapalı";
            preview.BackColor = PreviewIdle;
            levelFill.Width = 0;
        }
        hint.ForeColor = error != null ? ErrorColor : Muted;
        hint.Text = error ?? (running
            ? "Paneli kapatabilirsin; tepsiden durdurulur. Bitince ampul eski rengine döner."
            : "PC'de çalan sesi dinler, ampul ritme ve frekansa göre renk değiştirir.");
    }

    private void SelectStyle(MusicStyle style)
    {
        engine.Style = style;
        RefreshStyle();
        SaveSettings();
    }

    private void RefreshStyle()
    {
        for (int i = 0; i < styleButtons.Length; i++)
            styleButtons[i].BackColor = (int)engine.Style == i ? Selected : Idle;
    }

    private void ClearPalette()
    {
        foreach (var dot in dots) dot.Checked = false;
        ApplyPalette();
    }

    private void ApplyPalette()
    {
        engine.Palette = dots.Where(dot => dot.Checked).Select(dot => dot.Color).ToArray();
        RefreshPaletteInfo();
        SaveSettings();
    }

    private void RefreshPaletteInfo()
    {
        int count = engine.Palette.Length;
        autoDot.Checked = count == 0;
        paletteInfo.Text = count == 0 ? "Otomatik (tüm renkler)" : count == 1 ? "Tek renk: yalnızca parlaklık atar" : count + " renk arasında";
    }

    private void ApplySliders()
    {
        engine.MaxBright = brightSlider.Value / 100f;
        engine.Sensitivity = sensitivitySlider.Value / 100f;
        RefreshSliderLabels();
        SaveSettings();
    }

    private void RefreshSliderLabels()
    {
        brightLabel.Text = "En yüksek parlaklık  %" + brightSlider.Value;
        sensitivityLabel.Text = "Hassasiyet  %" + sensitivitySlider.Value;
    }

    private void LoadSettings()
    {
        MusicStyle style;
        if (Enum.TryParse(AppSettings.Get("music_style", ""), out style)) engine.Style = style;
        engine.Sensitivity = Math.Max(0f, Math.Min(1f, AppSettings.GetFloat("music_sens", engine.Sensitivity)));
        engine.MaxBright = Math.Max(0.05f, Math.Min(1f, AppSettings.GetFloat("music_bright", engine.MaxBright)));
        var indexes = AppSettings.Get("music_palette", "").Split(',');
        engine.Palette = MusicColor.All.Where((color, i) => indexes.Contains(i.ToString(CultureInfo.InvariantCulture))).ToArray();
    }

    private void SaveSettings()
    {
        AppSettings.Set("music_style", engine.Style.ToString());
        AppSettings.Set("music_sens", engine.Sensitivity.ToString(CultureInfo.InvariantCulture));
        AppSettings.Set("music_bright", engine.MaxBright.ToString(CultureInfo.InvariantCulture));
        AppSettings.Set("music_palette", string.Join(",",
            Enumerable.Range(0, dots.Length).Where(i => dots[i] != null && dots[i].Checked)));
        try { AppSettings.Save(); }
        catch (Exception ex)
        {
            hint.ForeColor = ErrorColor;
            hint.Text = "Müzik ayarları kaydedilemedi: " + ex.Message;
        }
    }
}

/// <summary>Seçilebilir yuvarlak renk; renk null ise "otomatik" gökkuşağı.</summary>
sealed class ColorDot : Control
{
    public readonly MusicColor Color;
    private bool isChecked;

    public ColorDot(MusicColor color)
    {
        Color = color;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.SupportsTransparentBackColor, true);
        BackColor = System.Drawing.Color.Transparent;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.CheckButton;
        AccessibleName = color == null ? "Otomatik renkler" : color.Name;
    }

    public bool Checked
    {
        get { return isChecked; }
        set
        {
            isChecked = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int inset = isChecked ? 1 : 4;
        var circle = new Rectangle(inset, inset, Width - 1 - inset * 2, Height - 1 - inset * 2);
        if (Color == null)
        {
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            {
                path.AddEllipse(circle);
                using (var brush = new System.Drawing.Drawing2D.PathGradientBrush(path))
                {
                    brush.CenterColor = System.Drawing.Color.White;
                    brush.SurroundColors = Enumerable.Range(0, path.PointCount)
                        .Select(i => ColorMath.FromHsv(i * 360.0 / path.PointCount, 1)).ToArray();
                    e.Graphics.FillEllipse(brush, circle);
                }
            }
        }
        else
        {
            using (var brush = new SolidBrush(ColorMath.FromHsv(Color.Hue, Color.Sat / 100.0)))
                e.Graphics.FillEllipse(brush, circle);
        }
        using (var pen = new Pen(isChecked ? System.Drawing.Color.White : System.Drawing.Color.FromArgb(70, 255, 255, 255),
            isChecked ? 3 : 1))
            e.Graphics.DrawEllipse(pen, circle);
    }
}
