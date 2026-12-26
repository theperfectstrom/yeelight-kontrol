using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Ekran modu: ana ekran küçültülerek okunur, baskın renk ve genel parlaklık ampule müzik modunun
// set_music TCP akışından gönderilir (normal komutların dakikalık kotası burada yok).

sealed class ScreenLook
{
    public readonly float Hue;   // 0..360
    public readonly float Sat;   // 0..1
    public readonly float Level; // 0..1, ekranın ortalama aydınlığı

    public ScreenLook(float hue, float sat, float level)
    {
        Hue = hue;
        Sat = sat;
        Level = level;
    }
}

static class ScreenMath
{
    private const int HueBins = 36;
    // Bundan karanlık pikseller renk oylamasına girmez (siyah bantlar, gölgeler).
    private const int DarkLimit = 24;
    // Bundan az doygun pikseller gri sayılır; yazı/arayüz rengi ampulü boyamasın.
    private const float GrayLimit = 0.2f;
    // Renkli alan aydınlık alanın bu kadarına ulaşınca tam doygunluk; az renkte ampul beyaza yaklaşır.
    private const float FullColorShare = 0.35f;
    // Ekran renkleri ampulde soluk durur; doygunluğu biraz artırıyoruz.
    private const float SatBoost = 1.25f;

    /// <summary>BGRA pikseller → baskın ton (komşu ton kutularıyla), doygunluk ve ortalama aydınlık.</summary>
    public static ScreenLook Analyze(byte[] bgra)
    {
        int count = bgra.Length / 4;
        var weight = new float[HueBins];
        var x = new float[HueBins];
        var y = new float[HueBins];
        var satSum = new float[HueBins];
        double valueSum = 0;
        double litWeight = 0;
        for (int i = 0; i < count; i++)
        {
            int b = bgra[i * 4];
            int g = bgra[i * 4 + 1];
            int r = bgra[i * 4 + 2];
            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            valueSum += max;
            if (max < DarkLimit) continue;
            float value = max / 255f;
            litWeight += value;
            float sat = (max - min) / (float)max;
            if (sat < GrayLimit) continue;
            float hue = HueOf(r, g, b, max, min);
            int bin = (int)(hue * HueBins / 360) % HueBins;
            float w = sat * value;
            double angle = hue * Math.PI / 180;
            weight[bin] += w;
            x[bin] += w * (float)Math.Cos(angle);
            y[bin] += w * (float)Math.Sin(angle);
            satSum[bin] += w * sat;
        }
        float level = count == 0 ? 0f : (float)(valueSum / (count * 255.0));

        int best = 0;
        float bestWeight = 0;
        for (int bin = 0; bin < HueBins; bin++)
        {
            float around = weight[Wrap(bin - 1)] + weight[bin] + weight[Wrap(bin + 1)];
            if (around > bestWeight)
            {
                best = bin;
                bestWeight = around;
            }
        }
        if (bestWeight <= 0) return new ScreenLook(0, 0, level);

        float sumX = 0, sumY = 0, sumSat = 0;
        for (int offset = -1; offset <= 1; offset++)
        {
            int bin = Wrap(best + offset);
            sumX += x[bin];
            sumY += y[bin];
            sumSat += satSum[bin];
        }
        float dominantHue = (float)((Math.Atan2(sumY, sumX) * 180 / Math.PI + 360) % 360);
        float share = (float)(bestWeight / litWeight);
        float saturation = Math.Min(1f, sumSat / bestWeight * SatBoost) * Math.Min(1f, share / FullColorShare);
        return new ScreenLook(dominantHue, saturation, level);
    }

    /// <summary>Ortalama aydınlık → ampul parlaklığı (1..100). Karekök: koyu sahnelerde ampul fazla sönmesin.</summary>
    public static int ToBright(float level, float maxBright)
    {
        double bright = 100 * maxBright * Math.Sqrt(Math.Max(0f, Math.Min(1f, level)));
        return Math.Max(1, Math.Min(100, (int)Math.Round(bright)));
    }

    public static float BlendHue(float from, float to, float t)
    {
        float delta = ((to - from + 540) % 360) - 180;
        return (from + delta * t + 360) % 360;
    }

    private static float HueOf(int r, int g, int b, int max, int min)
    {
        float delta = max - min;
        float hue;
        if (max == r) hue = (g - b) / delta;
        else if (max == g) hue = 2 + (b - r) / delta;
        else hue = 4 + (r - g) / delta;
        return (hue * 60 + 360) % 360;
    }

    private static int Wrap(int bin)
    {
        return (bin + HueBins) % HueBins;
    }
}

/// <summary>Ani sahne değişimlerinde ampul titremesin diye ekran rengini kare kare yumuşatır.</summary>
sealed class ScreenSmoother
{
    private const float WhiteSat = 0.02f;
    private bool started;
    private float hue, sat, level;

    public int Hue { get { return (int)Math.Round(hue) % 360; } }
    public int Sat { get { return (int)Math.Round(sat * 100); } }
    public float Level { get { return level; } }

    /// <param name="t">0..1: her karede hedefe ne kadar yaklaşılacağı.</param>
    public void Step(ScreenLook target, float t)
    {
        if (!started)
        {
            hue = target.Hue;
            sat = target.Sat;
            level = target.Level;
            started = true;
            return;
        }
        // Beyazdan renge geçerken ton gri üzerinden dolaşmasın: neredeyse beyazken ton doğrudan atlar.
        if (sat < WhiteSat) hue = target.Hue;
        else if (target.Sat > 0) hue = ScreenMath.BlendHue(hue, target.Hue, t);
        sat += (target.Sat - sat) * t;
        level += (target.Level - level) * t;
    }
}

/// <summary>Ana ekranı GDI HALFTONE ile küçük bir bitmap'e ortalayarak kopyalar (tam çözünürlükten ucuz).</summary>
sealed class ScreenCapture : IDisposable
{
    private const int Halftone = 4;
    private const int SrcCopy = 0x00CC0020;
    private readonly int width, height;
    private readonly Bitmap bitmap;
    private readonly byte[] pixels;

    public ScreenCapture(int width, int height)
    {
        this.width = width;
        this.height = height;
        bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        pixels = new byte[width * height * 4];
    }

    /// <summary>BGRA pikseller; ekran okunamıyorsa (kilit ekranı, UAC) null.</summary>
    public byte[] Grab(Rectangle area)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        try
        {
            using (var graphics = Graphics.FromImage(bitmap))
            {
                IntPtr dc = graphics.GetHdc();
                try
                {
                    SetStretchBltMode(dc, Halftone);
                    SetBrushOrgEx(dc, 0, 0, IntPtr.Zero);
                    if (!StretchBlt(dc, 0, 0, width, height, screenDc, area.X, area.Y, area.Width, area.Height, SrcCopy))
                        return null;
                }
                finally { graphics.ReleaseHdc(dc); }
            }
        }
        finally { ReleaseDC(IntPtr.Zero, screenDc); }

        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int row = 0; row < height; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, pixels, row * width * 4, width * 4);
        }
        finally { bitmap.UnlockBits(data); }
        return pixels;
    }

    public void Dispose()
    {
        bitmap.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr dc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, int operation);
}

/// <summary>Ekran modunun ayarları ve akış döngüsü; MusicEngine'in iş parçacığında çalışır.</summary>
sealed class ScreenSync
{
    public const string LiveStatus = "Ekran izleniyor ▣";
    private const int SampleWidth = 64;
    private const int SampleHeight = 36;
    private const int FrameMs = 66; // ~15 Hz: göz için akıcı, ekran okuması işlemciyi yormuyor
    // Renk değişmese de ara ara gönderim: ampul akış bağlantısını boşta sanmasın.
    private const int KeepAliveMs = 1000;
    private const int ChangeStep = 2;

    public volatile float MaxBright = 1f;
    public volatile float Speed = 0.4f;

    public void Pump(Stream output, Func<bool> cancelled, Action<MusicFrame> frameReady, Action<string> statusChanged)
    {
        using (var capture = new ScreenCapture(SampleWidth, SampleHeight))
        {
            var smoother = new ScreenSmoother();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long lastSend = -KeepAliveMs;
            int commandId = 1;
            int sentHue = -1, sentSat = -1, sentBright = -1;
            bool blocked = false;
            while (!cancelled())
            {
                long started = clock.ElapsedMilliseconds;
                byte[] pixels = capture.Grab(Screen.PrimaryScreen.Bounds);
                if (pixels == null)
                {
                    if (!blocked) statusChanged("Ekran okunamıyor (kilit ekranı ya da yönetici penceresi açık)");
                    blocked = true;
                }
                else
                {
                    if (blocked) statusChanged(LiveStatus);
                    blocked = false;
                    smoother.Step(ScreenMath.Analyze(pixels), Speed);
                    int hue = smoother.Hue;
                    int sat = smoother.Sat;
                    int bright = ScreenMath.ToBright(smoother.Level, MaxBright);
                    frameReady(new MusicFrame { Level = smoother.Level, Hue = hue, Sat = sat, Bright = bright });
                    bool changed = HueDistance(hue, sentHue) >= ChangeStep || Math.Abs(sat - sentSat) >= ChangeStep ||
                        Math.Abs(bright - sentBright) >= ChangeStep;
                    long now = clock.ElapsedMilliseconds;
                    if (changed || now - lastSend >= KeepAliveMs)
                    {
                        MusicEngine.SendScene(output, commandId++, hue, sat, bright);
                        sentHue = hue;
                        sentSat = sat;
                        sentBright = bright;
                        lastSend = now;
                    }
                }
                int wait = FrameMs - (int)(clock.ElapsedMilliseconds - started);
                if (wait > 0) Thread.Sleep(wait);
            }
        }
    }

    private static int HueDistance(int a, int b)
    {
        int delta = Math.Abs(a - b) % 360;
        return Math.Min(delta, 360 - delta);
    }
}

/// <summary>Ekran sekmesi: önizleme, en yüksek parlaklık, tepki hızı, başlat/durdur.</summary>
sealed class ScreenTab : StreamTab
{
    private const string IdleText = "Ekran modu kapalı";
    private readonly ScreenSync sync;
    private readonly Panel preview, levelTrack, levelFill;
    private readonly Label previewText, brightLabel, speedLabel, hint;
    private readonly TrackBar brightSlider, speedSlider;

    public ScreenTab(ScreenSync sync)
    {
        this.sync = sync;
        LoadSettings();

        preview = new Panel { BackColor = PreviewIdle };
        preview.SetBounds(0, 0, 432, 48);
        previewText = new Label { Text = IdleText, BackColor = Color.Transparent, ForeColor = Color.White };
        previewText.SetBounds(12, 4, 408, 22);
        levelTrack = new Panel { BackColor = Color.FromArgb(70, 76, 92) };
        levelTrack.SetBounds(12, 30, 408, 7);
        levelFill = new Panel { BackColor = Color.White, Width = 0, Height = 7 };
        levelTrack.Controls.Add(levelFill);
        preview.Controls.Add(previewText);
        preview.Controls.Add(levelTrack);
        Controls.Add(preview);

        brightLabel = AddLabel("", 0, 62, 432, Color.White);
        brightSlider = AddSlider(5, 100, (int)Math.Round(sync.MaxBright * 100), 82);
        brightSlider.ValueChanged += delegate { ApplySliders(); };
        speedLabel = AddLabel("", 0, 116, 432, Color.White);
        speedSlider = AddSlider(10, 100, (int)Math.Round(sync.Speed * 100), 136);
        speedSlider.ValueChanged += delegate { ApplySliders(); };

        StartButton.SetBounds(0, 178, 432, 36);
        hint = AddLabel("", 0, 220, 432, Muted);
        hint.Height = 60;

        RefreshSliderLabels();
        SetRunning(false, null);
    }

    public override void ShowFrame(MusicFrame frame)
    {
        Color color = ColorMath.FromHsv(frame.Hue, frame.Sat / 100.0);
        preview.BackColor = ColorMath.Lerp(Color.FromArgb(21, 26, 38), color, 0.25 + 0.6 * frame.Bright / 100.0);
        levelFill.BackColor = ColorMath.Lerp(color, Color.White, 0.3);
        levelFill.Width = (int)Math.Round(levelTrack.Width * Math.Max(0f, Math.Min(1f, frame.Level)));
    }

    public override void ShowStatus(string text)
    {
        previewText.Text = text;
    }

    public override void SetRunning(bool running, string error)
    {
        StyleStartButton(running, "Ekran modunu başlat");
        if (!running)
        {
            previewText.Text = IdleText;
            preview.BackColor = PreviewIdle;
            levelFill.Width = 0;
        }
        hint.ForeColor = error != null ? ErrorColor : Muted;
        hint.Text = error ?? (running
            ? "Paneli kapatabilirsin; tepsiden durdurulur. Bitince ampul eski rengine döner."
            : "Ana ekranın baskın rengini ampule taşır. Korumalı videolarda (Netflix vb.) ekran siyah okunur.");
    }

    private void ApplySliders()
    {
        sync.MaxBright = brightSlider.Value / 100f;
        sync.Speed = speedSlider.Value / 100f;
        RefreshSliderLabels();
        SaveSettings();
    }

    private void RefreshSliderLabels()
    {
        brightLabel.Text = "En yüksek parlaklık  %" + brightSlider.Value;
        speedLabel.Text = "Tepki hızı  %" + speedSlider.Value + (speedSlider.Value < 30 ? "  (yumuşak)" : "");
    }

    private void LoadSettings()
    {
        sync.MaxBright = Math.Max(0.05f, Math.Min(1f, AppSettings.GetFloat("screen_bright", sync.MaxBright)));
        sync.Speed = Math.Max(0.1f, Math.Min(1f, AppSettings.GetFloat("screen_speed", sync.Speed)));
    }

    private void SaveSettings()
    {
        AppSettings.Set("screen_bright", sync.MaxBright.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AppSettings.Set("screen_speed", sync.Speed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try { AppSettings.Save(); }
        catch (Exception ex)
        {
            hint.ForeColor = ErrorColor;
            hint.Text = "Ekran ayarları kaydedilemedi: " + ex.Message;
        }
    }
}
