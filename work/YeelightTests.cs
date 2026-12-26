using System;
using System.Collections;
using System.Drawing;
using System.Linq;

/// <summary>Saf mantık testleri. Derle.cmd ana kaynaklarla birlikte -main:YeelightTests ile derleyip çalıştırır.</summary>
static class YeelightTests
{
    private static int failures;

    static int Main()
    {
        Run("BulbState.Parse", ParsesState);
        Run("BulbState.Parse eksik yanıt", RejectsShortState);
        Run("ColorMath.FromHsv", ConvertsHsv);
        Run("ColorMath.FromCt", ConvertsCt);
        Run("ColorWheel.PickAt", PicksWheel);
        Run("TimerMath.MinutesUntilClock", ComputesClockMinutes);
        Run("SettingsDialog.ParseToken", ParsesToken);
        Run("AudioMath.Bin", MatchesPhoneBands);
        Run("AudioMath.Fft", FindsSinePeak);
        Run("MusicAnalyzer sessizlik", SilenceStaysDark);
        Run("MusicLook tek renk", SingleColorPaletteHoldsHue);
        Run("Scenes", ScenesAreWellFormed);
        Run("ScreenMath düz renk", ReadsSolidScreen);
        Run("ScreenMath siyah", BlackScreenIsDim);
        Run("ScreenMath karanlık bant", DarkAreaKeepsColor);
        Run("ScreenMath az renk", MostlyGrayIsPale);
        Run("ScreenMath ton sarması", RedAroundZero);
        Run("ScreenSmoother", SmoothsAcrossZero);
        Console.WriteLine(failures == 0 ? "Tüm testler geçti." : failures + " test başarısız.");
        return failures == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine("  ok   " + name);
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("  HATA " + name + ": " + ex.Message);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void ParsesState()
    {
        var state = BulbState.Parse(new ArrayList { "on", "75", "2700", "16711680", "1", "120", "80", "15" });
        Check(state.Power, "güç açık olmalı");
        Check(state.Bright == 75 && state.Ct == 2700 && state.Rgb == 0xFF0000, "sayılar okunmalı");
        Check(state.Mode == BulbState.ModeRgb && state.Hue == 120 && state.Sat == 80 && state.DelayOff == 15, "mod/ton/süre");
        Check(state.DisplayColor().ToArgb() == Color.FromArgb(255, 0, 0).ToArgb(), "RGB modunda renk rgb'den gelmeli");

        var fallback = BulbState.Parse(new ArrayList { "off", "", "x", "", "", "", "", "" });
        Check(!fallback.Power && fallback.Bright == 50 && fallback.Ct == 4000, "boş değerler varsayılana düşmeli");
    }

    private static void RejectsShortState()
    {
        bool threw = false;
        try { BulbState.Parse(new ArrayList { "on" }); }
        catch (System.IO.IOException) { threw = true; }
        Check(threw, "eksik yanıt hata vermeli");
    }

    private static void ConvertsHsv()
    {
        Check(ColorMath.FromHsv(0, 1).ToArgb() == Color.FromArgb(255, 0, 0).ToArgb(), "0° kırmızı");
        Check(ColorMath.FromHsv(120, 1).ToArgb() == Color.FromArgb(0, 255, 0).ToArgb(), "120° yeşil");
        Check(ColorMath.FromHsv(240, 1).ToArgb() == Color.FromArgb(0, 0, 255).ToArgb(), "240° mavi");
        Check(ColorMath.FromHsv(300, 0).ToArgb() == Color.FromArgb(255, 255, 255).ToArgb(), "doygunluk 0 beyaz");
        Check(ColorMath.FromHsv(-60, 1).ToArgb() == ColorMath.FromHsv(300, 1).ToArgb(), "negatif ton sarmalı");
    }

    private static void ConvertsCt()
    {
        Check(ColorMath.FromCt(ColorMath.MinCt).ToArgb() == Color.FromArgb(0xFF, 0x8A, 0x2A).ToArgb(), "en sıcak");
        Check(ColorMath.FromCt(ColorMath.MaxCt).ToArgb() == Color.FromArgb(0xDC, 0xE8, 0xFF).ToArgb(), "en soğuk");
        Check(ColorMath.IsLight(ColorMath.FromCt(4000)), "nötr beyaz açık renk sayılmalı");
    }

    private static void PicksWheel()
    {
        int[] right = ColorWheel.PickAt(200, 100, 200);
        Check(right[0] == 0 && right[1] == 100, "sağ kenar: 0°, %100");
        int[] below = ColorWheel.PickAt(100, 150, 200);
        Check(below[0] == 90 && below[1] == 50, "aşağı (ekranda y artar): 90°, %50");
        int[] outside = ColorWheel.PickAt(-50, 50, 100);
        Check(outside[0] == 180 && outside[1] == 100, "dışarısı %100'e kırpılmalı");
    }

    private static void ComputesClockMinutes()
    {
        var now = new DateTime(2026, 12, 15, 22, 10, 30);
        Check(TimerMath.MinutesUntilClock(now, 23, 0) == 50, "aynı gün, yukarı yuvarlanır");
        Check(TimerMath.MinutesUntilClock(now, 7, 0) == 530, "geçmiş saat ertesi güne");
        Check(TimerMath.MinutesUntilClock(now, 22, 10) == 1440, "şimdiki dakika ertesi güne");
    }

    private static void ParsesToken()
    {
        byte[] token = SettingsDialog.ParseToken("00112233445566778899AABBCCDDEEFF");
        Check(token != null && token.Length == 16 && token[0] == 0x00 && token[15] == 0xFF, "geçerli token");
        Check(SettingsDialog.ParseToken("0011") == null, "kısa token reddedilmeli");
        Check(SettingsDialog.ParseToken("zz112233445566778899aabbccddeeff") == null, "onaltılık olmayan reddedilmeli");
    }

    private static void MatchesPhoneBands()
    {
        // Telefon 44,1 kHz'te 1..6 / 7..46 / 47..186 kutularını kullanıyor.
        Check(AudioMath.Bin(43, 44100) == 1 && AudioMath.Bin(260, 44100) == 6, "bas");
        Check(AudioMath.Bin(2000, 44100) == 46 && AudioMath.Bin(8000, 44100) == 186, "orta/tiz");
        Check(AudioMath.Bin(260, 48000) == 6 && AudioMath.Bin(8000, 48000) == 171, "48 kHz");
    }

    private static void FindsSinePeak()
    {
        int n = AudioMath.FrameSize;
        var re = new float[n];
        var im = new float[n];
        for (int i = 0; i < n; i++) re[i] = (float)Math.Sin(2 * Math.PI * 37 * i / n);
        AudioMath.Fft(re, im);
        int peak = Enumerable.Range(1, n / 2 - 1).OrderByDescending(i => re[i] * re[i] + im[i] * im[i]).First();
        Check(peak == 37, "tepe 37. kutuda olmalı, bulunan " + peak);
    }

    private static void SilenceStaysDark()
    {
        var analyzer = new MusicAnalyzer();
        for (int i = 0; i < 50; i++) analyzer.Feed(0f, 0f, 0f, 0f, 0.6f, i * 23);
        Check(analyzer.Level == 0f && !analyzer.Beat, "sessizlikte seviye 0, vuruş yok");
        var look = new MusicLook(new Random(1));
        look.Step(analyzer, MusicStyle.Spectrum, new MusicColor[0]);
        Check(look.Bright == 1, "sessizlikte parlaklık en düşük");
    }

    private static void SingleColorPaletteHoldsHue()
    {
        var analyzer = new MusicAnalyzer();
        var look = new MusicLook(new Random(2));
        var blue = new[] { MusicColor.All[5] };
        foreach (MusicStyle style in Enum.GetValues(typeof(MusicStyle)))
        {
            for (int i = 0; i < 20; i++)
            {
                analyzer.Feed(i % 4 == 0 ? 0.3f : 0.05f, i % 4 == 0 ? 5f : 0.5f, 0.5f, 0.5f, 0.6f, i * 200);
                look.Step(analyzer, style, blue);
            }
            Check(look.Hue == blue[0].Hue && look.Sat == 100, style + ": tek renk sabit kalmalı, bulunan " + look.Hue);
            Check(look.Bright >= 1 && look.Bright <= 100, style + ": parlaklık 1..100");
        }
    }

    private static void ScenesAreWellFormed()
    {
        Check(Scenes.All.Length == 10, "telefondaki 10 sahne");
        foreach (var scene in Scenes.All)
        {
            string kind = (string)scene.Params[0];
            Check(kind == "ct" || kind == "color" || kind == "cf", scene.Name + ": tür");
            if (kind != "cf") continue;
            int parts = ((string)scene.Params[3]).Split(',').Length;
            Check(parts % 4 == 0, scene.Name + ": akış adımları 4'lü olmalı");
        }
    }

    /// <summary>(adet, 0xRRGGBB) çiftlerinden BGRA ekran örneği.</summary>
    private static byte[] Screen(params int[] countAndColor)
    {
        var pixels = new System.Collections.Generic.List<byte>();
        for (int i = 0; i < countAndColor.Length; i += 2)
        {
            int rgb = countAndColor[i + 1];
            for (int n = 0; n < countAndColor[i]; n++)
                pixels.AddRange(new[] { (byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16), (byte)255 });
        }
        return pixels.ToArray();
    }

    private static bool Near(float actual, float expected, float tolerance)
    {
        return Math.Abs(actual - expected) <= tolerance;
    }

    private static void ReadsSolidScreen()
    {
        var red = ScreenMath.Analyze(Screen(100, 0xFF0000));
        Check(Near(red.Hue, 0, 1) && Near(red.Sat, 1, 0.01f) && Near(red.Level, 1, 0.01f), "kırmızı ekran: " + red.Hue);
        var blue = ScreenMath.Analyze(Screen(100, 0x0000FF));
        Check(Near(blue.Hue, 240, 1), "mavi ekran 240°: " + blue.Hue);
        Check(ScreenMath.ToBright(1f, 1f) == 100 && ScreenMath.ToBright(1f, 0.5f) == 50, "parlaklık sınırı");
    }

    private static void BlackScreenIsDim()
    {
        var black = ScreenMath.Analyze(Screen(100, 0x000000));
        Check(black.Sat == 0 && black.Level == 0, "siyah: renksiz, karanlık");
        Check(ScreenMath.ToBright(black.Level, 1f) == 1, "siyahta en düşük parlaklık");
    }

    private static void DarkAreaKeepsColor()
    {
        // Film şeritleri gibi siyah alanlar doygunluğu sulandırmamalı, yalnızca parlaklığı düşürmeli.
        var look = ScreenMath.Analyze(Screen(50, 0x0000FF, 50, 0x000000));
        Check(Near(look.Hue, 240, 1) && Near(look.Sat, 1, 0.01f), "mavi korunmalı: " + look.Sat);
        Check(Near(look.Level, 0.5f, 0.01f), "aydınlık yarıya inmeli: " + look.Level);
    }

    private static void MostlyGrayIsPale()
    {
        // Beyaz belge üstünde küçük mavi simge: ampul beyaza yakın kalmalı.
        var look = ScreenMath.Analyze(Screen(95, 0xE0E0E0, 5, 0x2050FF));
        Check(look.Sat < 0.3f, "az renkte doygunluk düşük olmalı: " + look.Sat);
        Check(Near(look.Hue, 226, 3), "ton yine de simgenin rengi: " + look.Hue);
    }

    private static void RedAroundZero()
    {
        // 350° ve 10° kırmızılar birlikte 0° vermeli, 180° (turkuaz) değil.
        var look = ScreenMath.Analyze(Screen(50, 0xFF002A, 50, 0xFF2A00));
        Check(look.Hue < 3 || look.Hue > 357, "kırmızı sarmalı: " + look.Hue);
    }

    private static void SmoothsAcrossZero()
    {
        var smoother = new ScreenSmoother();
        smoother.Step(new ScreenLook(350, 1, 1), 0.5f);
        smoother.Step(new ScreenLook(10, 1, 0), 0.5f);
        Check(smoother.Hue == 0, "350° → 10° yarı yolda 0°: " + smoother.Hue);
        Check(Near(smoother.Level, 0.5f, 0.01f), "aydınlık yarı yolda");
        smoother.Step(new ScreenLook(0, 0, 0), 0.5f);
        Check(smoother.Hue == 0 && smoother.Sat == 50, "beyaza giderken ton sabit, doygunluk azalır");
    }
}
