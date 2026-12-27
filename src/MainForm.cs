using System.Diagnostics;

namespace ShuneLikhi;

/// Main window with Home + Settings views, matching the reference layout
/// Sami chose (dark grid, matrix word, right sidebar / centred settings
/// column) with ShuneLikhi branding. Owns the hook, recorder, pill,
/// tray, history and settings.
public sealed class MainWindowForm : Form
{
    private readonly Settings _settings;
    private readonly HistoryStore _history;
    private readonly UsageCounter _usage;
    private readonly HotkeyMachine _machine;
    private readonly KeyboardHook _hook;
    private readonly Recorder _recorder = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly NotifyIcon _tray = new();
    private readonly PillForm _pill = new();
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 30000 };
    private readonly bool _startHidden;

    private bool _recording;
    private bool _busy;
    private bool _toggleRecording;      // tap-to-toggle hands-free mode
    private DateTime _recordStartedUtc;
    private DictLang _lang = DictLang.Bangla;
    private IntPtr _targetWindow = IntPtr.Zero;
    private bool _quitting;
    private bool _hookInstalled;
    private bool _runtimeInitialized;
    private bool _pillManuallyHidden;   // minus pressed: hide until next dictation
    private bool _pillManuallyShown;    // tray "Show floating bar" in auto-hide mode
    private readonly System.Windows.Forms.Timer _pillTimer = new();
    private DictLang? _capturingFor;    // settings key-chip capture
    private CancellationTokenSource? _transcribeCts;
    private string? _pillHoldText;      // Done/Error message kept briefly
    private PillMode _pillHoldMode;
    private DateTime _pillHoldUntilUtc = DateTime.MinValue;

    // views / controls updated at runtime
    private Panel _homeView = null!;
    private Panel _settingsView = null!;
    private Button _topRightBtn = null!;
    private bool _inSettings;
    private Label _readyLabel = null!;
    private Label _youSaidTime = null!;
    private MatrixWordControl _matrix = null!;
    private Label _lastSentence = null!;
    private FlowLayoutPanel _historyFlow = null!;
    private Label _earlierHeader = null!;
    private Button _homeOfflineBtn = null!, _homeCloudBtn = null!;
    private Label _homeModeNote = null!;
    private Label _banglaChipHome = null!, _englishChipHome = null!;
    private Button _setOfflineBtn = null!, _setCloudBtn = null!;
    private Label _setModeNote = null!;
    private Button _groqBtn = null!, _geminiBtn = null!;
    private Label _apiKeyLabel = null!;
    private TextBox _keyBox = null!;
    private TextBox _groqKeyBox = null!;
    private Label _usageLabel = null!;
    private Label _keyStatus = null!;
    private Button _banglaChipSet = null!, _englishChipSet = null!;
    private Label _shortcutStatus = null!;
    private ComboBox _micCombo = null!;
    private Label _micStatus = null!;
    private CheckBox _loginCheck = null!;
    private CheckBox _liveCheck = null!;
    private CancellationTokenSource? _liveCts;
    private int _liveLastSent;
    private DateTime _liveLastSentUtc;
    private Button _pillAutoBtn = null!, _pillAlwaysBtn = null!;

    public MainWindowForm(Settings settings, bool startHidden = false)
    {
        _settings = settings;
        _startHidden = startHidden;
        _history = HistoryFileStore.Load();
        _usage = UsageFileStore.Load();
        _machine = new HotkeyMachine(settings.BanglaKeyVk, settings.EnglishKeyVk);
        _hook = new KeyboardHook(_machine);
        _recorder.DeviceNumber = settings.MicDeviceIndex;

        Text = "ShuneLikhi";
        Size = new Size(1280, 820);
        MinimumSize = new Size(1024, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Ui(10.5f);
        KeyPreview = true;
        try
        {
            var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (ico != null) Icon = ico;
        }
        catch { }

        BuildChrome();
        BuildHome();
        BuildSettings();
        BuildTray();
        WirePill();

        _hook.OnAction += act => { try { BeginInvoke(() => HandleHook(act)); } catch { } };
        _clock.Tick += (_, _) => RefreshTimes();
        _clock.Start();
        // Done/Error messages stay briefly, then the bar hides itself
        // (in only-while-dictating mode) or returns to Ready.
        _pillTimer.Tick += (_, _) =>
        {
            _pillTimer.Stop();
            if (_recording || _busy) return;
            _pillHoldText = null;
            _pillManuallyShown = false;
            SetReadyIdle();
            UpdatePill();
        };

        Shown += (_, _) => InitializeRuntime();
        FormClosing += (_, e) =>
        {
            if (_quitting) return;
            e.Cancel = true;
            Hide();
            if (!_settings.SeenTrayNote)
            {
                _settings.SeenTrayNote = true;
                SaveSettings();
                _tray.ShowBalloonTip(3500, "ShuneLikhi",
                    "ShuneLikhi is running in the tray — hold your key and speak. " +
                    "Right-click the tray icon and choose Quit to close it fully.",
                    ToolTipIcon.Info);
            }
        };
        FormClosed += (_, _) =>
        {
            _clock.Dispose(); _pillTimer.Dispose(); _hook.Dispose(); _recorder.Dispose();
            _tray.Dispose(); _pill.Dispose(); _http.Dispose();
        };
    }

    /// One-time runtime start: global hotkeys, first refresh, pill.
    /// Runs on Shown for a normal launch, and from SetVisibleCore for
    /// a quiet "/tray" login start (where Shown never fires because
    /// the window is never displayed).
    private void InitializeRuntime()
    {
        if (_runtimeInitialized) return;
        _runtimeInitialized = true;
        if (!_hookInstalled)
        {
            _hook.Install();
            _hookInstalled = true;
            Log.Write("ShuneLikhi v2.4 started. Mode=" + _settings.Mode +
                      " startHidden=" + _startHidden +
                      " autoStart=" + _settings.StartWithWindows +
                      " geminiKey=" + Core.Redact(_settings.GeminiApiKey) + " groqKey=" + Core.Redact(_settings.GroqApiKey) +
                      " history=" + _history.Count);
        }
        RefreshAll();
        if (!_settings.HasAnyKey && _settings.Mode != ProviderMode.Offline)
            ShowSettings(true);
        UpdatePill();
        if (_startHidden) Hide();
    }

    /// Login auto-start ("/tray") must not pop a window open — not
    /// even a brief flash. Suppress the very first show, but still
    /// create the handle and start the runtime so the tray icon is
    /// up and Right Alt / Right Ctrl dictation works immediately.
    /// Later Show() calls (tray menu, double-click) work normally
    /// because the handle already exists.
    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && value && !IsHandleCreated)
        {
            CreateHandle();
            InitializeRuntime();
            base.SetVisibleCore(false);
            return;
        }
        base.SetVisibleCore(value);
    }

    // ---------- small UI helpers ----------
    private static Label Lbl(string text, float size = 10.5f, bool bold = false,
        Color? color = null, Color? back = null)
    {
        return new Label
        {
            Text = text,
            Font = Theme.Ui(size, bold),
            ForeColor = color ?? Theme.Text,
            BackColor = back ?? Theme.Panel,
            AutoSize = false,
        };
    }

    private static GlassButton Btn(string text, int w, int h, bool primary = false)
    {
        return new GlassButton
        {
            Text = text,
            Size = new Size(w, h),
            Font = Theme.Ui(10.5f),
            BackColor = primary ? Theme.Green : Theme.PanelAlt,
            ForeColor = primary ? Color.White : Theme.Text,
            Primary = primary,
        };
    }

    private static Label SectionHeader(string text) =>
        Lbl(text, 9f, bold: true, color: Theme.Muted);

    private static void StyleSegment(Button b, bool selected)
    {
        b.BackColor = selected ? Theme.Green : Theme.Panel;
        b.ForeColor = selected ? Color.White : Theme.Text;
        if (b is GlassButton gb) gb.Primary = selected;
        b.Invalidate();
    }

    // ---------- chrome (top bar + footer) ----------
    private void BuildChrome()
    {
        var top = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = Theme.Bg };
        var logo = new Label
        {
            Text = "S", Font = Theme.Ui(15f, bold: true),
            BackColor = Theme.Green, ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(34, 34), Location = new Point(14, 12),
        };
        var name = Lbl("ShuneLikhi", 14f, bold: true, back: Theme.Bg);
        name.Location = new Point(56, 14); name.Size = new Size(220, 32);
        var sub = Lbl("Voice typing", 10f, color: Theme.Muted, back: Theme.Bg);
        sub.Font = Theme.Accent(11f);
        sub.Location = new Point(196, 19); sub.Size = new Size(120, 26);
        _topRightBtn = Btn("Settings", 96, 40);
        _topRightBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _topRightBtn.Location = new Point(Width - 120, 9);
        _topRightBtn.Click += (_, _) => ShowSettings(!_inSettings);
        top.Controls.AddRange(new Control[] { logo, name, sub, _topRightBtn });
        top.Resize += (_, _) => _topRightBtn.Location = new Point(top.Width - 110, 9);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Bg };
        var made = Lbl("Made by Sami", 9.5f, color: Theme.Muted, back: Theme.Bg);
        made.Location = new Point(14, 5); made.Size = new Size(200, 22);
        var tag = Lbl("Hold a key, speak, let go.", 9.5f, color: Theme.Muted, back: Theme.Bg);
        tag.Font = Theme.Accent(10f);
        tag.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        tag.Size = new Size(260, 22);
        tag.TextAlign = ContentAlignment.MiddleRight;
        footer.Controls.AddRange(new Control[] { made, tag });
        footer.Resize += (_, _) => tag.Location = new Point(footer.Width - 274, 5);

        Controls.Add(footer);
        Controls.Add(top);
    }

    private void ShowSettings(bool show)
    {
        _inSettings = show;
        _homeView.Visible = !show;
        _settingsView.Visible = show;
        _topRightBtn.Text = show ? "Back" : "Settings";
        _topRightBtn.Width = 96;
        if (show) RefreshSettingsUi();
    }

    private void OpenMain(bool settings = false)
    {
        Show();
        WindowState = FormWindowState.Normal;
        ShowSettings(settings);
        Activate();
    }

    // ---------- home view ----------
    private void BuildHome()
    {
        _homeView = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(14) };
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            BackColor = Theme.Bg,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 332f));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // left: YOU SAID panel
        var left = new GridPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 12, 0) };
        var leftTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Panel,
        };
        leftTable.RowStyles.Add(new RowStyle(SizeType.Absolute, 46f));
        leftTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        leftTable.RowStyles.Add(new RowStyle(SizeType.Absolute, 68f));

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
        var youSaid = SectionHeader("YOU SAID");
        youSaid.Location = new Point(18, 14); youSaid.Size = new Size(160, 24);
        _youSaidTime = Lbl("", 9.5f, color: Theme.Muted);
        _youSaidTime.Size = new Size(160, 24);
        _youSaidTime.TextAlign = ContentAlignment.MiddleRight;
        _youSaidTime.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        header.Controls.AddRange(new Control[] { youSaid, _youSaidTime });
        header.Resize += (_, _) => _youSaidTime.Location = new Point(header.Width - 178, 14);

        _matrix = new MatrixWordControl { Dock = DockStyle.Fill, LevelProvider = () => _recorder.Level };

        var bottom = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
        _lastSentence = Lbl("Nothing yet — hold Right Alt and speak Bengali.", 12f);
        _lastSentence.Dock = DockStyle.Fill;
        _lastSentence.Padding = new Padding(18, 10, 8, 8);
        _lastSentence.Font = Theme.Bangla(12f);
        var copyLast = Btn("Copy", 72, 48);
        copyLast.Dock = DockStyle.Right;
        copyLast.Margin = new Padding(8);
        copyLast.Click += (_, _) => CopyText(_history.LastText);
        bottom.Controls.Add(_lastSentence);
        bottom.Controls.Add(copyLast);

        leftTable.Controls.Add(header, 0, 0);
        leftTable.Controls.Add(_matrix, 0, 1);
        leftTable.Controls.Add(bottom, 0, 2);
        left.Controls.Add(leftTable);

        // right sidebar
        var side = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Bg,
        };
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 204f));
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 142f));
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var ready = new GridPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
        _readyLabel = Lbl("READY", 9.5f, bold: true, color: Theme.GreenBright);
        _readyLabel.Location = new Point(18, 14); _readyLabel.Size = new Size(280, 24);
        var bnLbl = Lbl("Bengali", 11.5f, bold: true);
        bnLbl.Location = new Point(18, 50); bnLbl.Size = new Size(110, 30);
        _banglaChipHome = Chip(HotkeyOptions.NameOf(_settings.BanglaKeyVk));
        _banglaChipHome.Location = new Point(150, 46);
        var enLbl = Lbl("English", 11.5f, bold: true);
        enLbl.Location = new Point(18, 92); enLbl.Size = new Size(110, 30);
        _englishChipHome = Chip(HotkeyOptions.NameOf(_settings.EnglishKeyVk));
        _englishChipHome.Location = new Point(150, 88);
        var holdNote = Lbl("Hold a key, speak, let go.", 9.5f, color: Theme.Muted);
        holdNote.Font = Theme.Accent(10f);
        holdNote.Location = new Point(18, 130); holdNote.Size = new Size(290, 24);
        _usageLabel = Lbl("", 9.5f, bold: true, color: Theme.GreenBright);
        _usageLabel.Location = new Point(18, 156); _usageLabel.Size = new Size(296, 24);
        var usageNote = Lbl("App-counted estimate, not official quota.", 8.5f, color: Theme.Muted);
        usageNote.Location = new Point(18, 180); usageNote.Size = new Size(296, 20);
        ready.Controls.AddRange(new Control[]
            { _readyLabel, bnLbl, _banglaChipHome, enLbl, _englishChipHome,
              holdNote, _usageLabel, usageNote });

        var mode = new GridPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
        var modeHead = SectionHeader("MODE");
        modeHead.Location = new Point(18, 14); modeHead.Size = new Size(80, 24);
        _homeModeNote = Lbl("", 9.5f, color: Theme.Muted);
        _homeModeNote.Location = new Point(104, 14); _homeModeNote.Size = new Size(200, 24);
        _homeModeNote.TextAlign = ContentAlignment.MiddleRight;
        _homeOfflineBtn = Btn("Offline", 142, 46);
        _homeOfflineBtn.Location = new Point(18, 52);
        _homeCloudBtn = Btn("Cloud", 142, 46);
        _homeCloudBtn.Location = new Point(160, 52);
        _homeOfflineBtn.Click += (_, _) => SetMode(ProviderMode.Offline);
        _homeCloudBtn.Click += (_, _) => SetMode(CloudModeForKey());
        var modeBangla = Lbl("", 9f, color: Theme.Amber);
        modeBangla.Name = "homeModeBangla";
        modeBangla.Location = new Point(18, 104); modeBangla.Size = new Size(290, 30);
        mode.Controls.AddRange(new Control[]
            { modeHead, _homeModeNote, _homeOfflineBtn, _homeCloudBtn, modeBangla });

        var earlier = new GridPanel { Dock = DockStyle.Fill };
        var earlierTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Panel,
        };
        earlierTable.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
        earlierTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        var earlierHead = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
        _earlierHeader = SectionHeader("EARLIER");
        _earlierHeader.Location = new Point(18, 13); _earlierHeader.Size = new Size(150, 24);
        var clearBtn = Btn("Clear", 72, 34);
        clearBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        earlierHead.Controls.AddRange(new Control[] { _earlierHeader, clearBtn });
        earlierHead.Resize += (_, _) => clearBtn.Location = new Point(earlierHead.Width - 86, 6);
        clearBtn.Click += (_, _) =>
        {
            if (_history.Count == 0) return;
            if (MessageBox.Show("Delete all earlier dictations?", "ShuneLikhi",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                _history.Clear();
                HistoryFileStore.Save(_history);
                RefreshAll();
            }
        };
        _historyFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, BackColor = Theme.Panel,
            Padding = new Padding(0),
        };
        earlierTable.Controls.Add(earlierHead, 0, 0);
        earlierTable.Controls.Add(_historyFlow, 0, 1);
        earlier.Controls.Add(earlierTable);

        side.Controls.Add(ready, 0, 0);
        side.Controls.Add(mode, 0, 1);
        side.Controls.Add(earlier, 0, 2);

        table.Controls.Add(left, 0, 0);
        table.Controls.Add(side, 1, 0);
        _homeView.Controls.Add(table);
        Controls.Add(_homeView);
        _homeView.BringToFront();
    }

    private static Label Chip(string text)
    {
        var chip = new Label
        {
            Text = text,
            Font = Theme.Ui(10.5f, bold: true),
            ForeColor = Theme.Text,
            BackColor = Theme.Panel,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(116, 36),
        };
        return chip;
    }

    // ---------- settings view ----------
    private void BuildSettings()
    {
        _settingsView = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false };
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };
        var column = new Panel { Width = 700, Height = 1280, BackColor = Theme.Bg };
        scroll.Controls.Add(column);
        void Center()
        {
            column.Location = new Point(Math.Max(16, (scroll.ClientSize.Width - column.Width) / 2), 18);
        }
        scroll.Resize += (_, _) => Center();
        Center();

        int y = 0;
        GridPanel Section(string title, int height)
        {
            var p = new GridPanel { Location = new Point(0, y), Size = new Size(700, height) };
            var h = SectionHeader(title);
            h.Location = new Point(20, 14); h.Size = new Size(300, 24);
            p.Controls.Add(h);
            column.Controls.Add(p);
            y += height + 18;
            return p;
        }
        Label RowLabel(GridPanel p, string text, int rowY, bool bold = true, float size = 11.5f)
        {
            var l = Lbl(text, size, bold: bold);
            l.Location = new Point(20, rowY); l.Size = new Size(320, 30);
            p.Controls.Add(l);
            return l;
        }
        Label RowNote(GridPanel p, string text, int rowY, Color? color = null)
        {
            var l = Lbl(text, 9.5f, color: color ?? Theme.Muted);
            l.Location = new Point(20, rowY); l.Size = new Size(640, 28);
            p.Controls.Add(l);
            return l;
        }

        // SHORTCUT
        var shortcut = Section("SHORTCUT", 196);
        RowLabel(shortcut, "Bangla", 58);
        _banglaChipSet = Btn(HotkeyOptions.NameOf(_settings.BanglaKeyVk), 130, 42);
        _banglaChipSet.Location = new Point(470, 52);
        _banglaChipSet.Click += (_, _) => BeginCapture(DictLang.Bangla);
        var bnReset = Btn("Reset", 58, 42);
        bnReset.Location = new Point(606, 52);
        bnReset.Click += (_, _) => ApplyKeys(HotkeyMachine.VK_RMENU, _settings.EnglishKeyVk);
        RowLabel(shortcut, "English", 112);
        _englishChipSet = Btn(HotkeyOptions.NameOf(_settings.EnglishKeyVk), 130, 42);
        _englishChipSet.Location = new Point(470, 106);
        _englishChipSet.Click += (_, _) => BeginCapture(DictLang.English);
        var enReset = Btn("Reset", 58, 42);
        enReset.Location = new Point(606, 106);
        enReset.Click += (_, _) => ApplyKeys(_settings.BanglaKeyVk, HotkeyMachine.VK_RCONTROL);
        RowNote(shortcut, "Hold it while you talk, or tap once to start and again to stop.", 156);
        _shortcutStatus = RowNote(shortcut, "Click a chip, then press the new key (Alt / Ctrl / Shift).", 176, Theme.Amber);
        shortcut.Controls.AddRange(new Control[] { _banglaChipSet, bnReset, _englishChipSet, enReset });

        // LISTENING
        var listening = Section("LISTENING", 656);
        RowLabel(listening, "Mode", 58);
        _setModeNote = RowNote(listening, "Uses your free API key", 86);
        _setOfflineBtn = Btn("Offline", 130, 46);
        _setOfflineBtn.Location = new Point(406, 52);
        _setCloudBtn = Btn("Cloud", 130, 46);
        _setCloudBtn.Location = new Point(536, 52);
        _setOfflineBtn.Click += (_, _) => SetMode(ProviderMode.Offline);
        _setCloudBtn.Click += (_, _) => SetMode(CloudModeForKey());

        _apiKeyLabel = RowLabel(listening, "Gemini API key", 128);
        _groqBtn = Btn("Groq", 92, 36);
        _groqBtn.Location = new Point(470, 124);
        _geminiBtn = Btn("Gemini", 92, 36);
        _geminiBtn.Location = new Point(564, 124);
        _groqBtn.Click += (_, _) => SetMode(ProviderMode.Groq);
        _geminiBtn.Click += (_, _) => SetMode(ProviderMode.Gemini);
        _keyBox = new TextBox
        {
            Text = _settings.GeminiApiKey,
            Location = new Point(20, 164), Size = new Size(470, 42),
            UseSystemPasswordChar = true,
            Font = new Font("Consolas", 11f),
            BackColor = Color.White, ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var getKeyBtn = Btn("Get a free key", 166, 42);
        getKeyBtn.Location = new Point(500, 164);
        getKeyBtn.Click += (_, _) => OpenUrl("https://aistudio.google.com/apikey");
        var showBtn = Btn("Show", 92, 40);
        showBtn.Location = new Point(20, 216);
        showBtn.Click += (_, _) =>
        {
            _keyBox.UseSystemPasswordChar = !_keyBox.UseSystemPasswordChar;
            showBtn.Text = _keyBox.UseSystemPasswordChar ? "Show" : "Hide";
        };
        var saveBtn = Btn("Save", 130, 44, primary: true);
        saveBtn.Location = new Point(122, 214);
        saveBtn.Click += (_, _) => SaveKeyFromBox();
        var testBtn = Btn("Test key", 130, 44);
        testBtn.Location = new Point(262, 214);
        testBtn.Click += async (_, _) =>
        {
            _keyStatus.Text = "Testing...";
            _keyStatus.ForeColor = Theme.Muted;
            string r = _keyBox.Text.Trim().Length > 0
                ? await Core.TestKeyAsync(_http, _keyBox.Text)
                : await Core.TestKeyAsync(_http, _groqKeyBox.Text);
            if (_keyBox.Text.Trim().Length > 0 && _groqKeyBox.Text.Trim().Length > 0)
                r += "\r\nBackup: " + await Core.TestKeyAsync(_http, _groqKeyBox.Text);
            _keyStatus.Text = r;
            _keyStatus.ForeColor = r.StartsWith("Key works") ? Theme.GreenBright : Theme.Red;
        };
        RowNote(listening, "Only needed in cloud mode. Your key stays only on this PC.", 266);
        _keyStatus = RowNote(listening, "", 290, Theme.GreenBright);
        _keyStatus.Size = new Size(640, 44);

        RowLabel(listening, "Groq API key (optional backup)", 340);
        _groqKeyBox = new TextBox
        {
            Text = _settings.GroqApiKey,
            Location = new Point(20, 368), Size = new Size(470, 42),
            UseSystemPasswordChar = true,
            Font = new Font("Consolas", 11f),
            BackColor = Color.White, ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var getGroqBtn = Btn("Get a free key", 166, 42);
        getGroqBtn.Location = new Point(500, 368);
        getGroqBtn.Click += (_, _) => OpenUrl("https://console.groq.com/keys");
        listening.Controls.AddRange(new Control[] { _groqKeyBox, getGroqBtn });

        RowLabel(listening, "Bangla model", 432);
        RowNote(listening, "Cloud mode — no model download needed", 460);
        RowLabel(listening, "English model", 498);
        RowNote(listening, "Cloud mode — no model download needed", 526);

        RowLabel(listening, "Microphone", 574);
        _micCombo = new ComboBox
        {
            Location = new Point(386, 568), Size = new Size(280, 40),
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = Theme.Ui(10.5f), BackColor = Color.White, ForeColor = Theme.Text,
            FlatStyle = FlatStyle.Flat,
        };
        _micCombo.Items.Add("System default");
        foreach (string n in Recorder.DeviceNames()) _micCombo.Items.Add(n);
        _micCombo.SelectedIndex =
            _settings.MicDeviceIndex + 1 < _micCombo.Items.Count
                ? _settings.MicDeviceIndex + 1 : 0;
        _micCombo.SelectedIndexChanged += (_, _) =>
        {
            _settings.MicDeviceIndex = _micCombo.SelectedIndex - 1;
            _recorder.DeviceNumber = _settings.MicDeviceIndex;
            SaveSettings();
            _micStatus.Text = "Microphone selected.";
            _micStatus.ForeColor = Theme.Muted;
        };
        var micTestBtn = Btn("Test microphone", 190, 42);
        micTestBtn.Location = new Point(20, 568);
        micTestBtn.Click += async (_, _) => await TestMicAsync(micTestBtn);
        _micStatus = RowNote(listening, "", 614, Theme.Muted);
        _micStatus.Location = new Point(222, 620);
        _micStatus.Size = new Size(450, 28);
        listening.Controls.AddRange(new Control[]
        {
            _setOfflineBtn, _setCloudBtn, _groqBtn, _geminiBtn, _keyBox,
            getKeyBtn, showBtn, saveBtn, testBtn, _micCombo, micTestBtn,
        });

        // GENERAL
        var general = Section("GENERAL", 292);
        RowLabel(general, "Open at login (auto-start)", 58);
        _loginCheck = new CheckBox
        {
            Location = new Point(600, 54), Size = new Size(60, 40),
            Checked = _settings.StartWithWindows,
            BackColor = Theme.Panel, ForeColor = Theme.Text,
        };
        _loginCheck.CheckedChanged += (_, _) =>
        {
            if (StartupManager.Set(_loginCheck.Checked))
            {
                _settings.StartWithWindows = _loginCheck.Checked;
                // The user's own choice from now on — the v2.3
                // one-time default must never override it.
                _settings.StartupDefaultApplied = true;
                SaveSettings();
            }
            else
            {
                _loginCheck.Checked = _settings.StartWithWindows;
                MessageBox.Show("Could not change Open at login.", "ShuneLikhi",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        RowLabel(general, "Floating bar", 112);
        var pillNote = Lbl("Appears when you press the key, hides when writing is done.",
            9f, color: Theme.Muted);
        pillNote.Location = new Point(20, 140); pillNote.Size = new Size(300, 22);
        _pillAutoBtn = Btn("Only while dictating", 196, 44);
        _pillAutoBtn.Location = new Point(336, 104);
        _pillAutoBtn.Click += (_, _) => SetPillVisibility(PillVisibility.OnlyWhileDictating);
        _pillAlwaysBtn = Btn("Always visible", 160, 44);
        _pillAlwaysBtn.Location = new Point(540, 104);
        _pillAlwaysBtn.Click += (_, _) => SetPillVisibility(PillVisibility.AlwaysVisible);
        RowLabel(general, "Live preview", 222);
        var liveNote = Lbl("Shows words above the popup. Uses extra free quota.",
            9f, color: Theme.Muted);
        liveNote.Location = new Point(20, 250); liveNote.Size = new Size(420, 22);
        _liveCheck = new CheckBox
        {
            Location = new Point(600, 218), Size = new Size(60, 40),
            Checked = _settings.LivePreview,
            BackColor = Theme.Panel, ForeColor = Theme.Text,
        };
        _liveCheck.CheckedChanged += (_, _) =>
        {
            _settings.LivePreview = _liveCheck.Checked;
            SaveSettings();
            if (!_liveCheck.Checked) StopLivePreview();
        };
        general.Controls.AddRange(new Control[] { liveNote, _liveCheck });
        var logBtn = Btn("Open log", 150, 44);
        logBtn.Location = new Point(20, 166);
        logBtn.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true }); }
            catch { MessageBox.Show("No log file yet.", "ShuneLikhi"); }
        };
        var copyBtn = Btn("Copy last dictation", 220, 44);
        copyBtn.Location = new Point(182, 166);
        copyBtn.Click += (_, _) => CopyText(_history.LastText);
        general.Controls.AddRange(new Control[]
            { _loginCheck, pillNote, _pillAutoBtn, _pillAlwaysBtn, logBtn, copyBtn });

        var steps = Lbl("1) Hold the key  2) Speak  3) Let go — the text lands at your cursor.\r\n" +
                        "Or tap once to keep talking, tap again to stop.",
            10.5f, color: Theme.Muted, back: Theme.Bg);
        steps.Location = new Point(4, y + 2);
        steps.Size = new Size(692, 56);
        column.Controls.Add(steps);

        _settingsView.Controls.Add(scroll);
        Controls.Add(_settingsView);
        _settingsView.BringToFront();
        _homeView.BringToFront();
    }

    private async Task TestMicAsync(Button btn)
    {
        if (_recording || _busy) { _micStatus.Text = "Finish the current dictation first."; return; }
        btn.Enabled = false;
        _micStatus.ForeColor = Theme.Muted;
        _micStatus.Text = "Speak for 2 seconds — listening...";
        var test = new Recorder { DeviceNumber = _settings.MicDeviceIndex };
        try
        {
            test.Start();
            await Task.Delay(2000);
            short[] samples = test.Stop();
            if (Core.IsSilent(samples))
            {
                _micStatus.Text = "Nothing heard. Check Windows Settings > Privacy > Microphone permission.";
                _micStatus.ForeColor = Theme.Red;
            }
            else
            {
                _micStatus.Text = "Microphone works.";
                _micStatus.ForeColor = Theme.GreenBright;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Mic test failed: " + ex.Message);
            _micStatus.Text = "Microphone not found. Check mic permission in Windows Settings.";
            _micStatus.ForeColor = Theme.Red;
        }
        finally { test.Dispose(); btn.Enabled = true; }
    }

    // ---------- mode / key ----------
    private ProviderMode EffectiveMode() =>
        _settings.Mode is ProviderMode.Groq or ProviderMode.Gemini
            ? _settings.Mode
            : Core.DetectProvider(_settings.ApiKey) == Provider.Groq
                ? ProviderMode.Groq : ProviderMode.Gemini;

    private ProviderMode CloudModeForKey() => EffectiveMode();

    private void SetMode(ProviderMode mode)
    {
        if (mode == ProviderMode.Offline)
        {
            // Sami's decision: Cloud only. Explain, never fake offline.
            const string msg = "This app runs in Cloud mode with your free API key — " +
                               "no model download needed.";
            _keyStatus.Text = msg;
            _keyStatus.ForeColor = Theme.Amber;
            SetReady("CLOUD — runs on your free API key", Theme.Amber);
            if (!_inSettings)
            {
                var note = _homeView.Controls.Find("homeModeBangla", true)
                    .FirstOrDefault() as Label;
                if (note != null) note.Text = "Cloud only — no model download needed.";
            }
            RefreshModeUi();
            return;
        }
        _settings.Mode = mode;
        SaveSettings();
        RefreshModeUi();
        RefreshReady();
    }

    private void SaveKeyFromBox()
    {
        // Route each box by prefix, so a key pasted in the wrong box still works.
        _settings.GeminiApiKey = "";
        _settings.GroqApiKey = "";
        foreach (string raw in new[] { _keyBox.Text, _groqKeyBox.Text })
        {
            string v = raw.Trim();
            if (v.Length == 0) continue;
            if (Core.DetectProvider(v) == Provider.Groq) _settings.GroqApiKey = v;
            else _settings.GeminiApiKey = v;
        }
        if (_settings.Mode is not (ProviderMode.Groq or ProviderMode.Gemini))
            _settings.Mode = ProviderMode.Gemini;
        SaveSettings();
        Log.Write("Settings saved. Mode=" + _settings.Mode +
                  " geminiKey=" + Core.Redact(_settings.GeminiApiKey) +
                  " groqKey=" + Core.Redact(_settings.GroqApiKey));
        _keyBox.Text = _settings.GeminiApiKey;
        _groqKeyBox.Text = _settings.GroqApiKey;
        bool geminiOk = Core.DetectProvider(_settings.GeminiApiKey) == Provider.Gemini;
        bool groqOk = Core.DetectProvider(_settings.GroqApiKey) == Provider.Groq;
        _keyStatus.Text = !_settings.HasAnyKey
            ? "The key is empty."
            : geminiOk && groqOk
                ? "Both keys saved. When the Gemini limit ends, Groq backup runs by itself."
                : geminiOk
                    ? "Saved. Press Back, open Notepad, hold Right Alt and speak Bengali."
                    : groqOk
                        ? "Groq key saved. Add a Gemini key too for more dictations per day."
                        : "That key is not recognised. Paste a Gemini or Groq (gsk_...) key.";
        _keyStatus.ForeColor = _keyStatus.Text.Contains("saved") || _keyStatus.Text.Contains("Saved")
            ? Theme.GreenBright : Theme.Red;
        RefreshModeUi();
        RefreshReady();
        UpdatePill();
    }

    private void RefreshModeUi()
    {
        var eff = EffectiveMode();
        StyleSegment(_homeCloudBtn, true);
        StyleSegment(_homeOfflineBtn, false);
        StyleSegment(_setCloudBtn, true);
        StyleSegment(_setOfflineBtn, false);
        StyleSegment(_geminiBtn, eff == ProviderMode.Gemini);
        StyleSegment(_groqBtn, eff == ProviderMode.Groq);
        _homeModeNote.Text = "Uses your free API key";
        _setModeNote.Text = "Uses your free API key";
        _apiKeyLabel.Text = "Gemini API key";
    }

    private void RefreshSettingsUi()
    {
        _keyBox.Text = _settings.GeminiApiKey;
        _groqKeyBox.Text = _settings.GroqApiKey;
        _banglaChipSet.Text = HotkeyOptions.NameOf(_settings.BanglaKeyVk);
        _englishChipSet.Text = HotkeyOptions.NameOf(_settings.EnglishKeyVk);
        _loginCheck.Checked = _settings.StartWithWindows;
        if (_liveCheck != null) _liveCheck.Checked = _settings.LivePreview;
        RefreshPillVisibilityUi();
        RefreshModeUi();
    }

    // ---------- shortcut capture ----------
    private void BeginCapture(DictLang lang)
    {
        _capturingFor = lang;
        (lang == DictLang.Bangla ? _banglaChipSet : _englishChipSet).Text = "Press a key…";
        _shortcutStatus.Text = "Press the new key now (Alt / Ctrl / Shift). Esc to cancel.";
        Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_capturingFor is DictLang lang)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape)
            {
                _capturingFor = null;
                RefreshSettingsUi();
                _shortcutStatus.Text = "Cancelled.";
                return;
            }
            int vk = e.KeyCode switch
            {
                Keys.RMenu => 0xA5, Keys.LMenu => 0xA4,
                Keys.RControlKey => 0xA3, Keys.LControlKey => 0xA2,
                Keys.RShiftKey => 0xA1, Keys.LShiftKey => 0xA0,
                _ => 0,
            };
            if (vk == 0)
            {
                _shortcutStatus.Text = "Choose only an Alt / Ctrl / Shift key.";
                return;
            }
            _capturingFor = null;
            if (lang == DictLang.Bangla) ApplyKeys(vk, _settings.EnglishKeyVk);
            else ApplyKeys(_settings.BanglaKeyVk, vk);
            return;
        }
        base.OnKeyDown(e);
    }

    private void ApplyKeys(int banglaVk, int englishVk)
    {
        if (!HotkeyOptions.IsValidPair(banglaVk, englishVk))
        {
            _shortcutStatus.Text = "Bengali and English keys cannot be the same.";
            _shortcutStatus.ForeColor = Theme.Red;
            RefreshSettingsUi();
            return;
        }
        _settings.BanglaKeyVk = banglaVk;
        _settings.EnglishKeyVk = englishVk;
        _machine.SetKeys(banglaVk, englishVk);
        SaveSettings();
        _shortcutStatus.Text = "Keys changed: Bengali " + HotkeyOptions.NameOf(banglaVk) +
                               ", English " + HotkeyOptions.NameOf(englishVk) + ".";
        _shortcutStatus.ForeColor = Theme.GreenBright;
        RefreshAll();
    }

    private void RefreshPillVisibilityUi()
    {
        StyleSegment(_pillAutoBtn,
            _settings.PillVisibility == PillVisibility.OnlyWhileDictating);
        StyleSegment(_pillAlwaysBtn,
            _settings.PillVisibility == PillVisibility.AlwaysVisible);
    }

    private void SetPillVisibility(PillVisibility mode)
    {
        _settings.PillVisibility = mode;
        _pillManuallyHidden = false;
        _pillManuallyShown = false;
        SaveSettings();
        RefreshPillVisibilityUi();
        UpdatePill();
    }

    // ---------- tray + pill ----------
    private void BuildTray()
    {
        _tray.Icon = SystemIcons.Application;
        try
        {
            var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (ico != null) _tray.Icon = ico;
        }
        catch { }
        _tray.Text = "ShuneLikhi — " + HotkeyOptions.NameOf(_settings.BanglaKeyVk) + " — hold and speak Bengali";
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open ShuneLikhi", null, (_, _) => OpenMain());
        menu.Items.Add("Settings", null, (_, _) => OpenMain(settings: true));
        menu.Items.Add("Copy last dictation", null, (_, _) => CopyText(_history.LastText));
        menu.Items.Add("Show floating bar", null, (_, _) =>
        {
            // Bring it up now without changing the saved choice; in
            // only-while-dictating mode it hides again after the next
            // dictation finishes (or when minus is pressed).
            _pillManuallyHidden = false;
            _pillManuallyShown = true;
            _pillTimer.Stop();
            UpdatePill();
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => { _quitting = true; Close(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => OpenMain();
        _tray.Visible = true;
    }

    private void WirePill()
    {
        _pill.LevelProvider = () => _recorder.Level;
        _pill.MicClicked += () =>
        {
            if (_recording) _ = StopAndTranscribeAsync();
            else StartRecording(DictLang.Bangla, Typer.GetForegroundWindow());
        };
        _pill.GearClicked += () => OpenMain(settings: true);
        _pill.HideClicked += () =>
        {
            _pillManuallyHidden = true;
            _pillManuallyShown = false;
            _pillTimer.Stop();
            _pillHoldText = null;
            _pill.Hide();
            _tray.ShowBalloonTip(2500, "ShuneLikhi",
                "Bar hidden. Press your key and it comes back.",
                ToolTipIcon.Info);
        };
        _pill.CancelClicked += () => _transcribeCts?.Cancel();
        _pill.PositionChanged += pos =>
        {
            _settings.PillX = pos.X;
            _settings.PillY = pos.Y;
            SaveSettings();
        };
        if (_settings.HasPillPosition)
            _pill.RestorePosition(_settings.PillX, _settings.PillY);
    }

    private string IdlePillText() =>
        HotkeyOptions.NameOf(_settings.BanglaKeyVk) + " — hold and speak Bengali";

    private void UpdatePill(string? status = null, bool forceShow = false,
                            PillMode? mode = null, double holdSeconds = 0)
    {
        PillMode m;
        string text;
        if (_recording || _busy)
        {
            // A new dictation always brings the bar up, even if Sami
            // hid it with minus, and cancels any pending auto-hide.
            _pillManuallyHidden = false;
            _pillTimer.Stop();
            _pillHoldText = null;
        }
        if (_recording)
        {
            m = PillMode.Listening;
            text = status ?? (_toggleRecording
                ? "Listening... tap " + HotkeyOptions.NameOf(
                    _lang == DictLang.Bangla ? _settings.BanglaKeyVk : _settings.EnglishKeyVk) + " to stop"
                : _lang == DictLang.Bangla ? "Listening... speak Bengali" : "Listening... speak English");
        }
        else if (_busy)
        {
            m = PillMode.Transcribing;
            text = status ?? "Transcribing...";
        }
        else if (status != null)
        {
            m = mode ?? PillMode.Error;
            text = status;
            if (holdSeconds > 0)
            {
                _pillManuallyHidden = false; // fresh message: show it
                _pillHoldText = text;
                _pillHoldMode = m;
                _pillHoldUntilUtc = DateTime.UtcNow.AddSeconds(holdSeconds);
                _pillTimer.Stop();
                _pillTimer.Interval = Math.Max(300, (int)(holdSeconds * 1000));
                _pillTimer.Start();
            }
        }
        else if (_pillHoldText != null && DateTime.UtcNow < _pillHoldUntilUtc)
        {
            m = _pillHoldMode;
            text = _pillHoldText;
            forceShow = true;
        }
        else
        {
            _pillHoldText = null;
            m = PillMode.Ready;
            text = IdlePillText();
        }
        _pill.SetState(text, m, _lang);
        if (_matrix != null) _matrix.Listening = _recording;
        // Default: hidden while idle, appears on the key press, hides
        // itself when the writing is finished. AlwaysVisible keeps
        // the Ready bar up. Manual tray show brings Ready up once.
        bool show = PillLogic.ShouldShow(_settings.PillVisibility, m,
                                         _pillManuallyShown, _pillManuallyHidden)
                    || (forceShow && m != PillMode.Ready && !_pillManuallyHidden);
        if (show) _pill.ShowWithRise();
        else if (_pill.Visible) _pill.Hide();
    }

    // ---------- dictation flow ----------
    private void HandleHook(HotkeyMachine.Action act)
    {
        if (_capturingFor != null) return; // settings key capture in progress
        switch (act)
        {
            case HotkeyMachine.Action.StartBangla:
                if (_toggleRecording) { _ = StopAndTranscribeAsync(); }
                else StartRecording(DictLang.Bangla, Typer.GetForegroundWindow());
                break;
            case HotkeyMachine.Action.StartEnglish:
                if (_toggleRecording) { _ = StopAndTranscribeAsync(); }
                else StartRecording(DictLang.English, Typer.GetForegroundWindow());
                break;
            case HotkeyMachine.Action.Cancel:
                if (_recording && !_toggleRecording)
                {
                    StopLivePreview();
                    _recorder.Stop();
                    _recording = false;
                    SetReadyIdle();
                    UpdatePill("Cancelled", forceShow: true,
                        PillMode.Error, holdSeconds: 1.5);
                }
                break;
            case HotkeyMachine.Action.Stop:
                if (_recording && !_toggleRecording)
                {
                    double heldMs = (DateTime.UtcNow - _recordStartedUtc).TotalMilliseconds;
                    // Peek at audio without stopping: tap + silence = toggle mode.
                    // Recorder.Stop is the only read path, so decide after stop
                    // in StopAndTranscribeAsync via held time + silence.
                    _ = StopAndTranscribeAsync(heldMs);
                }
                break;
        }
    }

    private void StartRecording(DictLang lang, IntPtr target)
    {
        if (_busy || _recording) return;
        if (!_settings.HasAnyKey)
        {
            OpenMain(settings: true);
            _keyStatus.Text = "Add your free API key and Save first, then speak.";
            _keyStatus.ForeColor = Theme.Amber;
            UpdatePill("Add your API key first", forceShow: true, PillMode.Error, holdSeconds: 4);
            return;
        }
        _lang = lang;
        _targetWindow = target;
        _recorder.DeviceNumber = _settings.MicDeviceIndex;
        try
        {
            _recorder.Start();
            _recording = true;
            _toggleRecording = false;
            _recordStartedUtc = DateTime.UtcNow;
            SetReady(lang == DictLang.Bangla ? "Listening... speak Bengali" : "Listening...",
                Theme.Red);
            UpdatePill(forceShow: true);
            StartLivePreview();
            Log.Write("Recording started lang=" + lang);
        }
        catch (Exception ex)
        {
            Log.Write("Mic start failed: " + ex);
            SetReady("Microphone not found", Theme.Red);
            UpdatePill("Microphone not found — check permission", forceShow: true, PillMode.Error, holdSeconds: 4);
        }
    }

    /// Live preview (v2.4): best-effort partial transcription while
    /// speaking, at most every ~2.5s. Failures are silently ignored;
    /// the final transcription after key release is unchanged.
    private void StartLivePreview()
    {
        StopLivePreview();
        if (!_settings.LivePreview) return;
        _liveCts = new CancellationTokenSource();
        _liveLastSent = 0;
        _liveLastSentUtc = DateTime.MinValue;
        var ct = _liveCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(600, ct); } catch { return; }
                if (!_recording || ct.IsCancellationRequested) return;
                short[] snap = _recorder.Snapshot();
                double since = (DateTime.UtcNow - _liveLastSentUtc).TotalSeconds;
                if (!LivePreviewLogic.ShouldSend(_liveLastSent, snap.Length, since, Core.SampleRate))
                    continue;
                if (Core.IsSilent(snap)) continue;
                _liveLastSent = snap.Length;
                _liveLastSentUtc = DateTime.UtcNow;
                try
                {
                    byte[] wav = Core.WavEncode(Core.TrimSilence(snap));
                    var result = await Core.TranscribeWithFallbackAsync(
                        _http, _settings, wav, _lang, onAttempt: provider =>
                        {
                            _usage.Increment(provider, DateTime.Now.ToString("yyyy-MM-dd"));
                            UsageFileStore.Save(_usage);
                        }, ct: ct);
                    if (result.Text.Length > 0 && _recording && !ct.IsCancellationRequested)
                    {
                        try { BeginInvoke(() => _pill.SetLiveText(result.Text)); } catch { }
                    }
                }
                catch { /* best-effort: preview only */ }
            }
        }, ct);
    }

    private void StopLivePreview()
    {
        try { _liveCts?.Cancel(); } catch { }
        _liveCts?.Dispose();
        _liveCts = null;
        try { _pill.SetLiveText(""); } catch { }
    }

    private async Task StopAndTranscribeAsync(double heldMs = -1)
    {
        if (!_recording) return;
        bool wasToggle = _toggleRecording;
        StopLivePreview();
        _recording = false;
        _toggleRecording = false;
        short[] samples = _recorder.Stop();
        double seconds = samples.Length / (double)Core.SampleRate;
        var (rms, peak) = Core.AudioStats(samples);
        Log.Write($"Recording stopped {seconds:F1}s rms={rms:F4} peak={peak:F3} toggle={wasToggle}");

        // Tap-to-toggle: quick tap, no speech yet -> keep recording hands-free.
        if (!wasToggle && heldMs >= 0 &&
            Core.ShouldEnterToggleMode(heldMs, Core.IsSilent(samples)))
        {
            try
            {
                _recorder.Start();
                _recording = true;
                _toggleRecording = true;
                _recordStartedUtc = DateTime.UtcNow;
                SetReady("Listening... tap the key again to stop", Theme.Red);
                UpdatePill(forceShow: true);
                StartLivePreview();
                Log.Write("Tap-to-toggle recording started lang=" + _lang);
                return;
            }
            catch (Exception ex) { Log.Write("Toggle restart failed: " + ex.Message); }
        }

        if (seconds < 0.35) { SetReadyIdle(); UpdatePill("Too short — hold the key and speak", forceShow: true, PillMode.Error, holdSeconds: 3); return; }
        if (Core.IsSilent(samples))
        {
            SetReadyIdle();
            UpdatePill("Nothing heard — speak closer to the mic", forceShow: true, PillMode.Error, holdSeconds: 4);
            return;
        }
        _busy = true;
        _transcribeCts = new CancellationTokenSource();
        SetReady("Writing...", Theme.Amber);
        UpdatePill(forceShow: true);
        try
        {
            byte[] wav = Core.WavEncode(Core.TrimSilence(samples));
            var result = await Core.TranscribeWithFallbackAsync(
                _http, _settings, wav, _lang, onAttempt: provider =>
                {
                    _usage.Increment(provider, DateTime.Now.ToString("yyyy-MM-dd"));
                    UsageFileStore.Save(_usage);
                    try { BeginInvoke(RefreshUsage); } catch { }
                }, ct: _transcribeCts.Token);
            string text = result.Text;
            string backupNote = result.UsedBackup
                ? (result.ProviderUsed == Provider.Groq ? "Groq backup" : "Gemini backup")
                : "";
            if (text.Length == 0)
            {
                SetReadyIdle();
                UpdatePill("Could not understand — please speak again", forceShow: true, PillMode.Error, holdSeconds: 4);
                return;
            }
            _history.Add(text, _lang, note: backupNote);
            HistoryFileStore.Save(_history);
            Log.Write("Transcript ok chars=" + text.Length);
            RefreshAll();
            string paste = TypingLogic.PrepareForPaste(text, _settings.PasteWithTrailingSpace);
            await Typer.PasteAsync(paste, _targetWindow);
            SetReady("Done", Theme.GreenBright);
            UpdatePill(result.UsedBackup
                ? "Text inserted (" + backupNote + " used)"
                : "Text inserted", forceShow: true, PillMode.Done, holdSeconds: 2.4);
        }
        catch (OperationCanceledException)
        {
            Log.Write("Transcribe cancelled by user");
            SetReadyIdle();
            UpdatePill("Cancelled", forceShow: true, PillMode.Error, holdSeconds: 2.5);
        }
        catch (Core.TranscribeException ex)
        {
            Log.Write("Transcribe error: " + ex.Message);
            SetReadyIdle();
            UpdatePill(ex.Message, forceShow: true, PillMode.Error, holdSeconds: 5);
        }
        catch (Exception ex)
        {
            Log.Write("Transcribe unexpected: " + ex);
            SetReadyIdle();
            UpdatePill("Something went wrong — try again", forceShow: true, PillMode.Error, holdSeconds: 4);
        }
        finally
        {
            _busy = false;
            _transcribeCts?.Dispose();
            _transcribeCts = null;
            if (!_recording) UpdatePill();
        }
    }

    // ---------- refresh ----------
    private void SetReady(string text, Color color)
    {
        _readyLabel.Text = text;
        _readyLabel.ForeColor = color;
    }

    private void SetReadyIdle() => RefreshReady();

    private void RefreshReady()
    {
        if (_recording || _busy) return;
        if (!_settings.HasAnyKey)
            SetReady("SETUP — add your API key", Theme.Amber);
        else
            SetReady("READY", Theme.GreenBright);
    }

    private void RefreshAll()
    {
        _banglaChipHome.Text = HotkeyOptions.NameOf(_settings.BanglaKeyVk);
        _englishChipHome.Text = HotkeyOptions.NameOf(_settings.EnglishKeyVk);
        _tray.Text = "ShuneLikhi — " + HotkeyOptions.NameOf(_settings.BanglaKeyVk) + " — hold and speak Bengali";
        string last = _history.LastText;
        _matrix.Word = Core.FirstWord(last);
        _lastSentence.Text = last.Length > 0
            ? last
            : "Nothing yet — hold " + HotkeyOptions.NameOf(_settings.BanglaKeyVk) + " and speak Bengali.";
        RefreshTimes();
        RefreshUsage();
        RebuildHistory();
        RefreshModeUi();
        RefreshReady();
    }

    private void RefreshUsage()
    {
        var (gemini, groq) = _usage.ForDay(DateTime.Now.ToString("yyyy-MM-dd"));
        _usageLabel.Text = $"Today: {gemini} / ~300 Gemini · {groq} / ~100 Groq";
    }

    private void RefreshTimes()
    {
        if (_history.Count > 0)
            _youSaidTime.Text = Core.RelativeTime(
                _history.Entries[0].TimestampUtc, DateTime.UtcNow);
        else
            _youSaidTime.Text = "";
        _earlierHeader.Text = _history.Count > 0 ? $"EARLIER ({_history.Count})" : "EARLIER";
    }

    private void RebuildHistory()
    {
        _historyFlow.SuspendLayout();
        foreach (Control c in _historyFlow.Controls) c.Dispose();
        _historyFlow.Controls.Clear();
        int rowW = Math.Max(240, _historyFlow.ClientSize.Width - 28);
        if (_history.Count == 0)
        {
            var empty = Lbl("Earlier dictations will appear here.", 9.5f, color: Theme.Muted);
            empty.Size = new Size(rowW, 36);
            empty.Padding = new Padding(18, 10, 0, 0);
            _historyFlow.Controls.Add(empty);
        }
        foreach (var entry in _history.Entries)
        {
            var row = new Panel
            {
                Size = new Size(rowW, 66),
                BackColor = Theme.Panel,
                Margin = new Padding(0),
            };
            var text = Lbl(entry.Text, 10.5f);
            text.Font = entry.Lang == "bn" ? Theme.Bangla(11f) : Theme.Ui(10.5f);
            text.Location = new Point(18, 8);
            text.Size = new Size(rowW - 84, 28);
            text.AutoEllipsis = true;
            var time = Lbl(Core.RelativeTime(entry.TimestampUtc, DateTime.UtcNow) +
                (entry.Note.Length > 0 ? "  ·  " + entry.Note : ""),
                9f, color: Theme.Muted);
            time.Location = new Point(18, 38);
            time.Size = new Size(rowW - 84, 22);
            var copy = Btn("Copy", 58, 44);
            copy.Location = new Point(rowW - 72, 11);
            string captured = entry.Text;
            copy.Click += (_, _) => CopyText(captured);
            row.Controls.AddRange(new Control[] { text, time, copy });
            _historyFlow.Controls.Add(row);
        }
        _historyFlow.ResumeLayout();
    }

    private void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            SetReady("No text yet", Theme.Amber);
            return;
        }
        try
        {
            Clipboard.SetText(text);
            SetReady("Copied", Theme.GreenBright);
            _ = Task.Delay(1800).ContinueWith(_ =>
            {
                try { BeginInvoke(() => { if (!_recording && !_busy) RefreshReady(); }); }
                catch { }
            });
        }
        catch { }
    }

    private void SaveSettings() => SettingsStore.Save(_settings);

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("OpenUrl failed: " + ex.Message); }
    }
}
