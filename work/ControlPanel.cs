using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class ControlPanel : Form
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "YeelightColor5";
    private const int RetrySeconds = 30;
    private const int RefreshSeconds = 15;
    private const int LiveIntervalMs = 150;
    // Ampul komuttan hemen sonra eski değeri bildiriyor; durumu biraz bekleyip okuyoruz.
    private const int StateSettleMs = 350;
    // Kullanıcı kaydırıcıyla oynarken gelen durum okuması kaydırıcıyı geri zıplatmasın.
    private const int UserInputHoldMs = 1500;
    private const int ContentTop = 232;
    private const int ContentHeight = 340;
    private static readonly int[] TimerPresets = { 15, 30, 60, 120 };
    private static readonly int[] Swatches = { 0xFF0000, 0xFF7A00, 0xFFD800, 0x30FF30, 0x00E5FF, 0x2050FF, 0x9B30FF, 0xFF3CB4 };
    private static readonly string[] CtPresetNames = { "Sıcak", "Doğal", "Gün ışığı", "Soğuk" };
    private static readonly int[] CtPresetValues = { 2700, 4000, 5000, 6500 };
    private static readonly string[] TabNames = { "Beyaz", "Renk", "Sahne", "Müzik", "Ekran" };

    private static readonly Color Background = Color.FromArgb(18, 23, 33);
    private static readonly Color Card = Color.FromArgb(26, 32, 48);
    private static readonly Color Idle = Color.FromArgb(44, 52, 71);
    private static readonly Color Muted = Color.FromArgb(138, 148, 168);
    private static readonly Color Accent = Color.FromArgb(255, 185, 56);
    private static readonly Color ErrorColor = Color.FromArgb(255, 138, 128);

    private readonly Bulb bulb = new Bulb();
    private readonly MusicEngine music = new MusicEngine();
    private readonly SemaphoreSlim commandGate = new SemaphoreSlim(1, 1);
    private readonly NotifyIcon tray;
    private readonly Label stateLabel, status, brightLabel, ctLabel, timerLabel, timerHint;
    private readonly TrackBar brightness, ctSlider;
    private readonly ColorWheel wheel;
    private readonly MusicTab musicTab;
    private readonly ScreenTab screenTab;
    private readonly Button power, refreshButton, settingsButton;
    private readonly Button[] tabButtons = new Button[TabNames.Length];
    private readonly Panel[] tabPages = new Panel[TabNames.Length];
    private readonly List<Control> litControls = new List<Control>();
    private readonly List<Control> connectedControls = new List<Control>();
    private readonly Button timerCancel;
    private readonly System.Windows.Forms.Timer backgroundTimer, liveTimer;
    private readonly ToolStripMenuItem trayOn, trayOff, trayScenes, trayTimer, configure, startup, trayMusic, trayScreen;
    private byte[] token;
    private BulbState state;
    private bool exiting, applyingState, sendingLive;
    private string liveLabel;
    private object[] liveCommand;
    private DateTime lastUserInput = DateTime.MinValue;
    private DateTimeOffset retryAt, nextRefresh;

    public ControlPanel(bool startInTray)
    {
        Text = "Yeelight Color5";
        ClientSize = new Size(480, ContentTop + ContentHeight + 116);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Background;
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 10);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Information;
        if (startInTray)
        {
            Opacity = 0;
            ShowInTaskbar = false;
        }
        // Sekmeler kayıtlı müzik/ekran ayarlarını kurulurken okuyor; ayarlar onlardan önce yüklenmeli.
        string loadError = LoadSavedSettings();

        var title = AddLabel(this, "Yeelight Color5", 22, 12, 300, 36);
        title.Font = new Font("Segoe UI Semibold", 20);
        var symbols = new Font("Segoe UI Symbol", 12);
        refreshButton = AddButton(this, "⟳", 376, 16, 40, 32, Idle);
        refreshButton.Font = symbols;
        refreshButton.AccessibleName = "Yenile";
        refreshButton.Click += async delegate { await RefreshState(false); };
        settingsButton = AddButton(this, "⚙", 418, 16, 40, 32, Idle);
        settingsButton.Font = symbols;
        settingsButton.AccessibleName = "Ayarlar";
        settingsButton.Click += async delegate { await ConfigureSettings(); };
        stateLabel = AddLabel(this, "", 24, 50, 432, 22);
        stateLabel.ForeColor = Muted;
        stateLabel.AutoEllipsis = true;

        power = AddButton(this, "Aç / Kapat", 24, 80, 432, 44, Idle);
        power.Font = new Font("Segoe UI Semibold", 12);
        power.Click += async delegate { await TogglePower(); };

        brightLabel = AddLabel(this, "Parlaklık", 24, 132, 432, 22);
        brightness = AddSlider(this, 1, 100, 154);
        brightness.AccessibleName = "Parlaklık";
        brightness.ValueChanged += delegate { OnBrightnessChanged(); };
        litControls.Add(brightness);

        int tabWidth = 432 / TabNames.Length;
        for (int i = 0; i < TabNames.Length; i++)
        {
            int index = i;
            tabButtons[i] = AddButton(this, TabNames[i], 24 + i * tabWidth, 192, tabWidth, 32, Card);
            tabButtons[i].Click += delegate { ShowTab(index); };
            tabPages[i] = new Panel { BackColor = Background };
            tabPages[i].SetBounds(24, ContentTop, 432, ContentHeight);
            Controls.Add(tabPages[i]);
        }

        // Beyaz
        var white = tabPages[0];
        ctLabel = AddLabel(white, "Renk sıcaklığı", 0, 8, 432, 22);
        ctSlider = AddSlider(white, ColorMath.MinCt, ColorMath.MaxCt, 30);
        ctSlider.SmallChange = 50;
        ctSlider.LargeChange = 500;
        ctSlider.AccessibleName = "Renk sıcaklığı";
        ctSlider.ValueChanged += delegate { OnCtChanged(); };
        litControls.Add(ctSlider);
        var ctBand = new CtBand();
        ctBand.SetBounds(0, 62, 432, 8);
        white.Controls.Add(ctBand);
        for (int i = 0; i < CtPresetValues.Length; i++)
        {
            int kelvin = CtPresetValues[i];
            string name = CtPresetNames[i];
            var preset = AddButton(white, name, i * 111, 84, 99, 34, ColorMath.FromCt(kelvin));
            preset.ForeColor = Color.FromArgb(26, 26, 26);
            preset.Click += async delegate { await RunCommand(name, true, "set_ct_abx", kelvin, "smooth", 300); };
            litControls.Add(preset);
        }

        // Renk
        var colorPage = tabPages[1];
        wheel = new ColorWheel { AccessibleName = "Renk tekerleği" };
        wheel.SetBounds(0, 6, 250, 250);
        wheel.ValueChanged += delegate { OnWheelChanged(); };
        colorPage.Controls.Add(wheel);
        litControls.Add(wheel);
        for (int i = 0; i < Swatches.Length; i++)
        {
            int rgb = Swatches[i];
            var swatch = AddButton(colorPage, "", 276 + (i % 2) * 80, 12 + (i / 2) * 62, 68, 50, ColorMath.FromPacked(rgb));
            swatch.AccessibleName = "Hazır renk";
            swatch.Click += async delegate { await RunCommand("Renk", true, "set_rgb", rgb, "smooth", 300); };
            litControls.Add(swatch);
        }

        // Sahne
        var scenePage = tabPages[2];
        for (int i = 0; i < Scenes.All.Length; i++)
        {
            var scene = Scenes.All[i];
            var tile = new TileButton(scene.Glyph, scene.Name) { BackColor = Color.FromArgb(36, 43, 59), ForeColor = Color.White };
            tile.SetBounds((i % 5) * 87, 8 + (i / 5) * 84, 81, 76);
            tile.Click += async delegate { await RunCommand(scene.Name, true, "set_scene", scene.Params); };
            scenePage.Controls.Add(tile);
            connectedControls.Add(tile);
        }
        var sceneHint = AddLabel(scenePage, "Sahne ampulü de açar. Mum, Disko, Nefes ve Gün doğumu ampulün içinde akar; PC kapalı olsa da sürer.",
            0, 186, 432, 44);
        sceneHint.ForeColor = Muted;

        // Müzik
        musicTab = new MusicTab(music);
        musicTab.SetBounds(0, 6, 432, ContentHeight - 6);
        musicTab.StartButton.Click += delegate { ToggleStream(StreamSource.Sound); };
        tabPages[3].Controls.Add(musicTab);

        // Ekran
        screenTab = new ScreenTab(music.Screen);
        screenTab.SetBounds(0, 6, 432, ContentHeight - 6);
        screenTab.StartButton.Click += delegate { ToggleStream(StreamSource.Screen); };
        tabPages[4].Controls.Add(screenTab);

        music.StatusChanged += text => PostToUi(() => ActiveStreamTab.ShowStatus(text));
        music.FrameReady += frame => PostToUi(() => ActiveStreamTab.ShowFrame(frame));
        music.Stopped += error => PostToUi(() => OnMusicStopped(error));

        // Zamanlayıcı
        int timerTop = ContentTop + ContentHeight + 4;
        timerLabel = AddLabel(this, "Otomatik kapat", 24, timerTop, 432, 22);
        for (int i = 0; i < TimerPresets.Length; i++)
        {
            int minutes = TimerPresets[i];
            var preset = AddButton(this, minutes < 60 ? minutes + " dk" : minutes / 60 + " sa", 24 + i * 74, timerTop + 26, 66, 32, Idle);
            preset.Click += async delegate { await SetTimer(minutes); };
            litControls.Add(preset);
        }
        var custom = AddButton(this, "Özel…", 320, timerTop + 26, 66, 32, Idle);
        custom.Click += async delegate { await EditTimer(); };
        litControls.Add(custom);
        timerCancel = AddButton(this, "İptal", 392, timerTop + 26, 64, 32, Color.FromArgb(74, 52, 64));
        timerCancel.Click += async delegate { await SetTimer(0); };
        timerHint = AddLabel(this, "", 24, timerTop + 62, 432, 22);
        timerHint.ForeColor = Muted;
        timerHint.AutoEllipsis = true;
        status = AddLabel(this, "", 24, timerTop + 86, 432, 22);
        status.ForeColor = Color.LightSteelBlue;
        status.AutoEllipsis = true;
        if (loadError != null) status.Text = loadError;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Paneli aç", null, delegate { ShowPanel(); });
        trayOn = (ToolStripMenuItem)menu.Items.Add("Ampulü aç", null, async delegate { await SetPower(true); });
        trayOff = (ToolStripMenuItem)menu.Items.Add("Ampulü kapat", null, async delegate { await SetPower(false); });
        trayScenes = new ToolStripMenuItem("Sahne");
        foreach (var scene in Scenes.All)
        {
            var chosen = scene;
            trayScenes.DropDownItems.Add(scene.Name, null, async delegate { await RunCommand(chosen.Name, true, "set_scene", chosen.Params); });
        }
        menu.Items.Add(trayScenes);
        trayMusic = (ToolStripMenuItem)menu.Items.Add("Müzik modu", null, delegate { ToggleStream(StreamSource.Sound); });
        trayScreen = (ToolStripMenuItem)menu.Items.Add("Ekran modu", null, delegate { ToggleStream(StreamSource.Screen); });
        trayTimer = (ToolStripMenuItem)menu.Items.Add("Otomatik kapat…", null, async delegate
        {
            ShowPanel();
            await EditTimer();
        });
        configure = (ToolStripMenuItem)menu.Items.Add("Ayarlar (token / IP)…", null, async delegate
        {
            ShowPanel();
            await ConfigureSettings();
        });
        startup = (ToolStripMenuItem)menu.Items.Add("Windows ile başlat", null, delegate { ToggleStartup(); });
        menu.Opening += delegate
        {
            startup.Checked = StartsWithWindows();
            trayMusic.Checked = StreamRunning(StreamSource.Sound);
            trayScreen.Checked = StreamRunning(StreamSource.Screen);
        };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Çıkış", null, delegate
        {
            exiting = true;
            Close();
        });
        tray = new NotifyIcon { Icon = Icon, Text = "Yeelight Color5", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += delegate { ShowPanel(); };

        liveTimer = new System.Windows.Forms.Timer { Interval = LiveIntervalMs };
        liveTimer.Tick += async delegate { await SendLive(); };
        backgroundTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        backgroundTimer.Tick += async delegate { await RunBackgroundTasks(); };

        FormClosing += delegate(object sender, FormClosingEventArgs args)
        {
            if (!exiting && args.CloseReason == CloseReason.UserClosing)
            {
                args.Cancel = true;
                Hide();
            }
        };
        Resize += delegate { if (WindowState == FormWindowState.Minimized) Hide(); };
        FormClosed += delegate
        {
            music.Stop();
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            liveTimer.Dispose();
            backgroundTimer.Dispose();
        };
        Shown += async delegate
        {
            if (startInTray)
            {
                Hide();
                Opacity = 1;
                ShowInTaskbar = true;
            }
            ShowTab(0);
            UpdateControls();
            backgroundTimer.Start();
            if (token != null) await RefreshState(false);
            else if (!startInTray) await ConfigureSettings();
            else status.Text = "Bağlanmak için token gir.";
        };
        ShowTab(0);
        UpdateControls();
    }

    // ---------- Kurulum yardımcıları ----------

    private static Label AddLabel(Control parent, string text, int x, int y, int width, int height)
    {
        var label = new Label { Text = text };
        label.SetBounds(x, y, width, height);
        parent.Controls.Add(label);
        return label;
    }

    private static Button AddButton(Control parent, string text, int x, int y, int width, int height, Color background)
    {
        var button = new Button { Text = text, BackColor = background, FlatStyle = FlatStyle.Flat };
        button.FlatAppearance.BorderSize = 0;
        button.SetBounds(x, y, width, height);
        parent.Controls.Add(button);
        return button;
    }

    private static TrackBar AddSlider(Control parent, int minimum, int maximum, int y)
    {
        var slider = new TrackBar { Minimum = minimum, Maximum = maximum, TickStyle = TickStyle.None, AutoSize = false };
        slider.SetBounds(parent is Form ? 17 : -7, y, 446, 28);
        parent.Controls.Add(slider);
        return slider;
    }

    /// <summary>Ayarları ve token'ı yükler; sorun varsa kullanıcıya gösterilecek mesajı döndürür.</summary>
    private string LoadSavedSettings()
    {
        string error = null;
        try
        {
            AppSettings.Load();
            IPAddress manual;
            if (IPAddress.TryParse(AppSettings.Get("ip", ""), out manual)) bulb.ManualAddress = manual;
        }
        catch (Exception ex) { error = "Ayarlar okunamadı. " + ex.Message; }
        try
        {
            if (File.Exists(AppSettings.TokenPath))
                token = ProtectedData.Unprotect(File.ReadAllBytes(AppSettings.TokenPath), null, DataProtectionScope.CurrentUser);
        }
        catch (Exception ex) { error = "Kayıtlı token okunamadı. " + ex.Message; }
        return error;
    }

    private void ShowTab(int index)
    {
        for (int i = 0; i < tabPages.Length; i++)
        {
            tabPages[i].Visible = i == index;
            tabButtons[i].BackColor = i == index ? Idle : Card;
            tabButtons[i].ForeColor = i == index ? Color.White : Muted;
        }
    }

    private void ShowPanel()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        nextRefresh = DateTimeOffset.MinValue;
    }

    private void PostToUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(action);
    }

    // ---------- Durum ----------

    private bool Connected { get { return token != null && state != null && !music.Running; } }

    private void UpdateControls()
    {
        bool connected = Connected;
        bool lit = connected && state.Power;
        foreach (var control in litControls) control.Enabled = lit;
        foreach (var control in connectedControls) control.Enabled = connected;
        power.Enabled = refreshButton.Enabled = token != null && !music.Running;
        settingsButton.Enabled = !music.Running;
        timerCancel.Enabled = connected && state.DelayOff > 0;
        timerCancel.Visible = state != null && state.DelayOff > 0;
        musicTab.StartButton.Enabled = StreamRunning(StreamSource.Sound) || connected;
        screenTab.StartButton.Enabled = StreamRunning(StreamSource.Screen) || connected;
        trayOn.Enabled = trayOff.Enabled = trayScenes.Enabled = token != null && !music.Running;
        trayTimer.Enabled = lit;
        trayMusic.Enabled = StreamRunning(StreamSource.Sound) || connected;
        trayScreen.Enabled = StreamRunning(StreamSource.Screen) || connected;
        configure.Enabled = !music.Running;
    }

    private void ApplyState(BulbState next)
    {
        state = next;
        applyingState = true;
        try
        {
            bool adjusting = (DateTime.UtcNow - lastUserInput).TotalMilliseconds < UserInputHoldMs;
            if (!adjusting)
            {
                brightness.Value = Clamp(next.Bright, brightness.Minimum, brightness.Maximum);
                ctSlider.Value = Clamp(next.Ct, ctSlider.Minimum, ctSlider.Maximum);
                if (next.Mode == BulbState.ModeHsv) wheel.SetValue(next.Hue, next.Sat);
                else wheel.ClearValue();
            }
        }
        finally { applyingState = false; }
        RefreshStateViews();
    }

    private void RefreshStateViews()
    {
        if (state == null)
        {
            stateLabel.Text = "Bağlı değil";
            power.Text = "Bağlan";
            power.BackColor = Idle;
            power.ForeColor = Color.White;
            timerLabel.Text = "Otomatik kapat";
            UpdateControls();
            return;
        }
        string address = bulb.Address == null ? "" : "  •  " + bulb.Address;
        stateLabel.Text = (state.Power ? "Açık  •  %" + state.Bright : "Kapalı") + address;
        Color color = state.DisplayColor();
        power.Text = state.Power ? "Kapat" : "Aç";
        power.BackColor = state.Power ? color : Idle;
        power.ForeColor = state.Power && ColorMath.IsLight(color) ? Color.FromArgb(26, 26, 26) : Color.White;
        brightLabel.Text = "Parlaklık  %" + brightness.Value;
        ctLabel.Text = "Renk sıcaklığı  " + ctSlider.Value + " K";
        timerLabel.Text = state.DelayOff > 0 ? "Otomatik kapat  •  " + state.DelayOff + " dk kaldı" : "Otomatik kapat";
        timerHint.Text = TimerHint();
        string trayText = "Yeelight Color5 • " + (state.Power ? "Açık %" + state.Bright : "Kapalı");
        tray.Text = trayText.Length > 63 ? trayText.Substring(0, 63) : trayText;
        UpdateControls();
    }

    private string TimerHint()
    {
        if (!state.Power) return "Zamanlayıcı için önce ampulü aç.";
        if (state.DelayOff > 0) return "Ampulün içine kurulu; PC kapalı olsa da çalışır.";
        return "Süre ampule yazılır, dolunca ampul kendini kapatır.";
    }

    private async Task RefreshState(bool quiet)
    {
        if (token == null || music.Running) return;
        if (quiet)
        {
            if (!await commandGate.WaitAsync(0)) return;
        }
        else await commandGate.WaitAsync();
        try
        {
            bool searching = bulb.Address == null;
            if (searching) status.Text = "Ampul yerel ağda aranıyor…";
            var key = token;
            var next = await Task.Run(() => bulb.GetState(key));
            if (searching) status.Text = "Bağlandı  •  " + bulb.Address;
            ApplyState(next);
            nextRefresh = DateTimeOffset.Now.AddSeconds(RefreshSeconds);
        }
        catch (Exception ex)
        {
            state = null;
            ShowError(ex);
            retryAt = DateTimeOffset.Now.AddSeconds(RetrySeconds);
            RefreshStateViews();
        }
        finally { commandGate.Release(); }
    }

    private async Task RunBackgroundTasks()
    {
        if (token == null || music.Running) return;
        var now = DateTimeOffset.Now;
        if (state == null)
        {
            if (now >= retryAt) await RefreshState(true);
        }
        else if (Visible && now >= nextRefresh) await RefreshState(true);
    }

    // ---------- Komutlar ----------

    private async Task<bool> RunCommand(string label, bool refreshAfter, string method, params object[] arguments)
    {
        if (token == null || music.Running) return false;
        await commandGate.WaitAsync();
        bool success = false;
        try
        {
            status.Text = "Gönderiliyor…";
            var key = token;
            var result = await Task.Run(() => bulb.Control(key, method, arguments)) as System.Collections.IList;
            if (result == null || !result.Contains("ok"))
                throw new IOException("Ampulden komut onayı gelmedi.");
            status.Text = label + " uygulandı";
            success = true;
        }
        catch (Exception ex) { ShowError(ex); }
        finally { commandGate.Release(); }
        if (success && refreshAfter)
        {
            await Task.Delay(StateSettleMs);
            await RefreshState(false);
        }
        return success;
    }

    private void ShowError(Exception error)
    {
        status.Text = error is SocketException ? "Ampul yanıt vermedi. Yerel ağı ya da IP'yi kontrol et." : error.Message;
        if (!Visible) tray.ShowBalloonTip(3000, "Yeelight Color5", status.Text, ToolTipIcon.Warning);
    }

    /// <summary>Kaydırıcı ve tekerlek: yalnızca en son değer gönderilir, ampulü komut yağmuruna tutmamak için.</summary>
    private void QueueLive(string label, string method, params object[] arguments)
    {
        lastUserInput = DateTime.UtcNow;
        liveLabel = label;
        liveCommand = new object[] { method }.Concat(arguments).ToArray();
        if (!liveTimer.Enabled) liveTimer.Start();
    }

    private async Task SendLive()
    {
        if (sendingLive) return;
        if (liveCommand == null)
        {
            liveTimer.Stop();
            return;
        }
        var command = liveCommand;
        liveCommand = null;
        sendingLive = true;
        try { await RunCommand(liveLabel, false, (string)command[0], command.Skip(1).ToArray()); }
        finally { sendingLive = false; }
    }

    private void OnBrightnessChanged()
    {
        brightLabel.Text = "Parlaklık  %" + brightness.Value;
        if (applyingState || state == null) return;
        state.Bright = brightness.Value;
        QueueLive("Parlaklık %" + brightness.Value, "set_bright", brightness.Value, "smooth", LiveIntervalMs);
    }

    private void OnCtChanged()
    {
        int kelvin = (int)Math.Round(ctSlider.Value / 50.0) * 50;
        ctLabel.Text = "Renk sıcaklığı  " + kelvin + " K";
        if (applyingState || state == null) return;
        state.Ct = kelvin;
        state.Mode = BulbState.ModeCt;
        QueueLive("Renk sıcaklığı", "set_ct_abx", kelvin, "smooth", LiveIntervalMs);
    }

    private void OnWheelChanged()
    {
        if (state == null) return;
        state.Hue = wheel.Hue;
        state.Sat = wheel.Saturation;
        state.Mode = BulbState.ModeHsv;
        QueueLive("Renk", "set_hsv", wheel.Hue, wheel.Saturation, "smooth", LiveIntervalMs);
    }

    private async Task TogglePower()
    {
        if (state == null) await RefreshState(false);
        else await SetPower(!state.Power);
    }

    private Task<bool> SetPower(bool on)
    {
        return RunCommand(on ? "Aç" : "Kapat", true, "set_power", on ? "on" : "off", "smooth", 500);
    }

    private async Task SetTimer(int minutes)
    {
        bool ok = minutes > 0
            ? await RunCommand("Zamanlayıcı", true, "cron_add", 0, minutes)
            : await RunCommand("Zamanlayıcı iptali", true, "cron_del", 0);
        if (!ok || state == null) return;
        if (minutes == 0) status.Text = "Otomatik kapatma iptal edildi.";
        else if (state.DelayOff > 0) status.Text = "Ampule yazıldı: " + state.DelayOff + " dk sonra kendini kapatacak.";
        else status.Text = "Ampul zamanlayıcıyı onaylamadı.";
    }

    private async Task EditTimer()
    {
        int? current = state != null && state.DelayOff > 0 ? (int?)state.DelayOff : null;
        using (var dialog = new OffTimerDialog(current))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await SetTimer(dialog.Minutes);
        }
    }

    private StreamTab ActiveStreamTab
    {
        get { return music.Source == StreamSource.Screen ? (StreamTab)screenTab : musicTab; }
    }

    private string ActiveStreamName
    {
        get { return music.Source == StreamSource.Screen ? "Ekran modu" : "Müzik modu"; }
    }

    private bool StreamRunning(StreamSource source)
    {
        return music.Running && music.Source == source;
    }

    /// <summary>Müzik ve ekran modu aynı akışı kullanır; biri açıkken öteki başlatılamaz.</summary>
    private void ToggleStream(StreamSource source)
    {
        if (music.Running)
        {
            if (music.Source != source) return;
            music.Stop();
            ActiveStreamTab.ShowStatus("Durduruluyor…");
            return;
        }
        if (!Connected) return;
        liveTimer.Stop();
        liveCommand = null;
        music.Start(bulb, token, source);
        ActiveStreamTab.SetRunning(true, null);
        status.Text = ActiveStreamName + " açık";
        UpdateControls();
    }

    private async void OnMusicStopped(string error)
    {
        ActiveStreamTab.SetRunning(false, error);
        status.Text = error ?? ActiveStreamName + " kapandı";
        if (error != null && !Visible) tray.ShowBalloonTip(3000, "Yeelight Color5", error, ToolTipIcon.Warning);
        UpdateControls();
        await RefreshState(false);
    }

    // ---------- Ayarlar ----------

    private bool StartsWithWindows()
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(RunName) is string;
        }
        catch (Exception) { return false; }
    }

    private void ToggleStartup()
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (key.GetValue(RunName) == null)
                {
                    string command = "\"" + Application.ExecutablePath + "\" --tray";
                    if (command.Length > 260) throw new IOException("EXE yolu Windows başlangıcı için fazla uzun.");
                    key.SetValue(RunName, command, RegistryValueKind.String);
                    startup.Checked = true;
                    status.Text = "Windows ile başlatma açık";
                }
                else
                {
                    key.DeleteValue(RunName, false);
                    startup.Checked = false;
                    status.Text = "Windows ile başlatma kapalı";
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Başlangıç ayarı değiştirilemedi. " + ex.Message, Text);
        }
    }

    private async Task ConfigureSettings()
    {
        if (music.Running) return;
        byte[] candidate;
        IPAddress manual;
        backgroundTimer.Stop();
        try
        {
            using (var dialog = new SettingsDialog(token != null, bulb.ManualAddress))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    if (token == null) status.Text = "Bağlanmak için token gir.";
                    return;
                }
                candidate = dialog.Token;
                manual = dialog.ManualAddress;
            }
        }
        finally { backgroundTimer.Start(); }

        await commandGate.WaitAsync();
        try
        {
            bulb.ManualAddress = manual;
            AppSettings.Set("ip", manual == null ? null : manual.ToString());
            try { AppSettings.Save(); }
            catch (Exception ex) { status.Text = "IP kaydedilemedi. " + ex.Message; }
            bulb.Forget();
            state = null;
            RefreshStateViews();
            status.Text = "Ampul yerel ağda aranıyor…";
            var key = candidate ?? token;
            await Task.Run(() => bulb.Connect(key));
            if (candidate != null) AdoptToken(candidate);
            candidate = null;
        }
        catch (Exception ex)
        {
            ShowError(ex);
            retryAt = DateTimeOffset.Now.AddSeconds(RetrySeconds);
        }
        finally
        {
            if (candidate != null) Array.Clear(candidate, 0, candidate.Length);
            commandGate.Release();
        }
        await RefreshState(false);
    }

    private void AdoptToken(byte[] candidate)
    {
        if (token != null) Array.Clear(token, 0, token.Length);
        token = candidate;
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllBytes(AppSettings.TokenPath, ProtectedData.Protect(token, null, DataProtectionScope.CurrentUser));
            status.Text = "Bağlandı  •  " + bulb.Address;
        }
        catch (Exception ex) { status.Text = "Bağlandı  •  Token kaydedilemedi. " + ex.Message; }
    }

    private static int Clamp(int value, int minimum, int maximum)
    {
        return Math.Max(minimum, Math.Min(maximum, value));
    }
}

/// <summary>Ton (açı) ve doygunluk (merkezden uzaklık) seçen renk tekerleği; telefondakiyle aynı yerleşim.</summary>
sealed class ColorWheel : Control
{
    private Bitmap wheel;
    private bool hasValue, dragging;

    public int Hue { get; private set; }
    public int Saturation { get; private set; }
    public event EventHandler ValueChanged;

    public ColorWheel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        AccessibleRole = AccessibleRole.Graphic;
        Cursor = Cursors.Cross;
    }

    public void SetValue(int hue, int saturation)
    {
        if (dragging) return;
        Hue = hue;
        Saturation = saturation;
        hasValue = true;
        Invalidate();
    }

    public void ClearValue()
    {
        if (dragging) return;
        hasValue = false;
        Invalidate();
    }

    /// <summary>Kontrol içindeki noktadan ton (0–359) ve doygunluk (0–100).</summary>
    public static int[] PickAt(double x, double y, int diameter)
    {
        double center = diameter / 2.0;
        double angle = Math.Atan2(y - center, x - center) * 180 / Math.PI;
        if (angle < 0) angle += 360;
        double distance = Math.Min(1, Math.Sqrt((x - center) * (x - center) + (y - center) * (y - center)) / center);
        return new[] { (int)Math.Round(angle) % 360, (int)Math.Round(distance * 100) };
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (wheel != null) wheel.Dispose();
        wheel = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int diameter = Math.Min(Width, Height);
        if (diameter <= 0) return;
        if (wheel == null) wheel = BuildWheel(diameter);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (Enabled) e.Graphics.DrawImage(wheel, 0, 0);
        else
        {
            var dim = new ColorMatrix { Matrix33 = 0.3f };
            using (var attributes = new ImageAttributes())
            {
                attributes.SetColorMatrix(dim);
                e.Graphics.DrawImage(wheel, new Rectangle(0, 0, diameter, diameter), 0, 0, diameter, diameter,
                    GraphicsUnit.Pixel, attributes);
            }
        }
        if (!hasValue || !Enabled) return;
        double radians = Hue * Math.PI / 180;
        double radius = diameter / 2.0 * Saturation / 100;
        float x = (float)(diameter / 2.0 + Math.Cos(radians) * radius);
        float y = (float)(diameter / 2.0 + Math.Sin(radians) * radius);
        using (var fill = new SolidBrush(ColorMath.FromHsv(Hue, Saturation / 100.0)))
        using (var outline = new Pen(Color.White, 3))
        {
            e.Graphics.FillEllipse(fill, x - 11, y - 11, 22, 22);
            e.Graphics.DrawEllipse(outline, x - 11, y - 11, 22, 22);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        dragging = true;
        Capture = true;
        Pick(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging) Pick(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !dragging) return;
        Pick(e.Location);
        dragging = false;
        Capture = false;
    }

    private void Pick(Point point)
    {
        int[] picked = PickAt(point.X, point.Y, Math.Min(Width, Height));
        if (hasValue && picked[0] == Hue && picked[1] == Saturation) return;
        Hue = picked[0];
        Saturation = picked[1];
        hasValue = true;
        Invalidate();
        var handler = ValueChanged;
        if (handler != null) handler(this, EventArgs.Empty);
    }

    private static Bitmap BuildWheel(int diameter)
    {
        var bitmap = new Bitmap(diameter, diameter, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, diameter, diameter), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        var pixels = new int[diameter * diameter];
        double center = diameter / 2.0;
        for (int y = 0; y < diameter; y++)
        {
            for (int x = 0; x < diameter; x++)
            {
                double dx = x + 0.5 - center;
                double dy = y + 0.5 - center;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance > center) continue;
                double hue = Math.Atan2(dy, dx) * 180 / Math.PI;
                // Kenarda 1 piksellik yumuşatma.
                int alpha = (int)Math.Round(255 * Math.Min(1, center - distance));
                Color color = ColorMath.FromHsv(hue, distance / center);
                pixels[y * diameter + x] = Color.FromArgb(alpha, color).ToArgb();
            }
        }
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bitmap.UnlockBits(data);
        return bitmap;
    }
}

/// <summary>Renk sıcaklığı kaydırıcısının altındaki sıcak→soğuk şerit.</summary>
sealed class CtBand : Control
{
    public CtBand()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width <= 0) return;
        for (int x = 0; x < Width; x++)
        {
            int kelvin = ColorMath.MinCt + (ColorMath.MaxCt - ColorMath.MinCt) * x / Math.Max(1, Width - 1);
            using (var pen = new Pen(ColorMath.FromCt(kelvin)))
                e.Graphics.DrawLine(pen, x, 0, x, Height);
        }
    }
}

/// <summary>Sembol + ad gösteren sahne düğmesi (sembol Segoe UI Emoji ile çizilir).</summary>
sealed class TileButton : Button
{
    private static readonly Font GlyphFont = new Font("Segoe UI Emoji", 18);
    private readonly string glyph, caption;

    public TileButton(string glyph, string caption)
    {
        this.glyph = glyph;
        this.caption = caption;
        AccessibleName = caption;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Color text = Enabled ? ForeColor : Color.FromArgb(110, 118, 134);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, glyph, GlyphFont, new Rectangle(0, 4, Width, Height / 2 + 4), text, flags);
        TextRenderer.DrawText(e.Graphics, caption, Font, new Rectangle(0, Height / 2 + 4, Width, Height / 2 - 8), text, flags);
    }
}

sealed class SettingsDialog : Form
{
    public byte[] Token { get; private set; }
    public IPAddress ManualAddress { get; private set; }

    public SettingsDialog(bool hasToken, IPAddress currentIp)
    {
        Text = "Yeelight – Ayarlar";
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(400, 214);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        var prompt = new Label
        {
            Text = hasToken ? "Token kayıtlı. Değiştirmek için yenisini yapıştır; boş bırakırsan aynısı kalır."
                : "32 karakterlik miIO token'ını yapıştır."
        };
        prompt.SetBounds(14, 10, 372, 42);
        var input = new TextBox { UseSystemPasswordChar = true };
        input.SetBounds(14, 54, 372, 24);
        var ipPrompt = new Label { Text = "IP (isteğe bağlı; boşsa ağda otomatik bulunur)" };
        ipPrompt.SetBounds(14, 92, 372, 22);
        var ipInput = new TextBox { Text = currentIp == null ? "" : currentIp.ToString() };
        ipInput.SetBounds(14, 116, 372, 24);
        var save = new Button { Text = "Kaydet" };
        save.SetBounds(285, 168, 101, 30);
        var cancel = new Button { Text = "Vazgeç", DialogResult = DialogResult.Cancel };
        cancel.SetBounds(178, 168, 101, 30);
        save.Click += delegate
        {
            string value = input.Text.Trim();
            byte[] parsed = ParseToken(value);
            if (parsed == null && (value.Length > 0 || !hasToken))
            {
                MessageBox.Show(this, "Token 32 onaltılık karakter olmalı.", Text);
                return;
            }
            IPAddress ip = null;
            string ipText = ipInput.Text.Trim();
            if (ipText.Length > 0 && (!IPAddress.TryParse(ipText, out ip) || ip.AddressFamily != AddressFamily.InterNetwork))
            {
                MessageBox.Show(this, "IP adresi 192.168.1.20 biçiminde olmalı.", Text);
                return;
            }
            Token = parsed;
            ManualAddress = ip;
            input.Clear();
            DialogResult = DialogResult.OK;
        };
        Controls.AddRange(new Control[] { prompt, input, ipPrompt, ipInput, cancel, save });
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = input;
    }

    /// <summary>32 onaltılık karakter → 16 bayt; geçersizse null.</summary>
    public static byte[] ParseToken(string value)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[0-9a-fA-F]{32}\z")) return null;
        var token = new byte[16];
        for (int i = 0; i < token.Length; i++) token[i] = Convert.ToByte(value.Substring(i * 2, 2), 16);
        return token;
    }
}

/// <summary>Süre ya da saat seçip ampule yazılacak dakikayı döndürür (0 = zamanlayıcıyı sil).</summary>
sealed class OffTimerDialog : Form
{
    private const int MaxMinutes = 1440;
    public int Minutes { get; private set; }

    public OffTimerDialog(int? currentMinutes)
    {
        Text = "Otomatik kapatma";
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(390, 150);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;

        var durationMode = new RadioButton { Text = "Süre (dakika)", Checked = true };
        durationMode.SetBounds(17, 16, 150, 26);
        var duration = new NumericUpDown
        {
            Minimum = 1, Maximum = MaxMinutes,
            Value = Math.Min(MaxMinutes, currentMinutes ?? 30)
        };
        duration.SetBounds(200, 16, 172, 26);
        var clockMode = new RadioButton { Text = "Saat" };
        clockMode.SetBounds(17, 54, 150, 26);
        var clock = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "HH:mm",
            ShowUpDown = true,
            Value = DateTime.Now.AddMinutes(currentMinutes ?? 30),
            Enabled = false
        };
        clock.SetBounds(200, 54, 172, 26);
        durationMode.CheckedChanged += delegate
        {
            duration.Enabled = durationMode.Checked;
            clock.Enabled = !durationMode.Checked;
        };

        var stop = new Button { Text = "Zamanlayıcıyı sil", Enabled = currentMinutes.HasValue };
        stop.SetBounds(17, 103, 144, 31);
        stop.Click += delegate
        {
            Minutes = 0;
            DialogResult = DialogResult.OK;
        };
        var save = new Button { Text = "Kur" };
        save.SetBounds(276, 103, 96, 31);
        save.Click += delegate
        {
            Minutes = durationMode.Checked
                ? (int)duration.Value
                : TimerMath.MinutesUntilClock(DateTime.Now, clock.Value.Hour, clock.Value.Minute);
            DialogResult = DialogResult.OK;
        };
        Controls.AddRange(new Control[] { durationMode, duration, clockMode, clock, stop, save });
        AcceptButton = save;
        KeyPreview = true;
        KeyDown += delegate(object sender, KeyEventArgs args)
        {
            if (args.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
        };
    }
}
