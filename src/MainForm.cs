using System.Diagnostics;

namespace ShuneLikhi;

/// Main window: Home + Settings rendered by WebView2 (HTML/CSS/JS in
/// ui/, the same technology as Sami's approved preview, so it matches
/// pixel-for-pixel with no WinForms painting glitches). This class owns
/// the hook, recorder, pill, tray, history and settings; WebBridge.cs
/// holds the JS <-> C# bridge.
public sealed partial class MainWindowForm : Form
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
    // WebView2 UI state (pushed to JS as JSON; see WebBridge.cs)
    private Microsoft.Web.WebView2.WinForms.WebView2? _web;
    private bool _webReady;
    private bool _inSettings;
    private string _readyText = "READY";
    private string _readyKind = "ok"; // ok | warn | busy
    private (string Text, string Kind) _keyStatus = ("", "");
    private (string Text, string Kind) _micStatus = ("", "");
    private (string Text, string Kind) _shortcutStatus = ("", "");
    private CancellationTokenSource? _liveCts;
    private int _liveLastSent;
    private DateTime _liveLastSentUtc;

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
        BackColor = Color.FromArgb(245, 243, 255);
        ForeColor = Color.FromArgb(46, 16, 101);
        
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        KeyPreview = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint, true);
        try
        {
            var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (ico != null) Icon = ico;
        }
        catch { }

        BuildWebUi();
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
            Log.Write("ShuneLikhi v2.5.1 started. Mode=" + _settings.Mode +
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
    private void ShowSettings(bool show)
    {
        _inSettings = show;
        PushState();
    }

    private void OpenMain(bool settings = false)
    {
        Show();
        WindowState = FormWindowState.Normal;
        ShowSettings(settings);
        Activate();
    }

    private async Task TestMicAsync()
    {
        if (_recording || _busy) { _micStatus = ("Finish the current dictation first.", "warn"); PushState(); return; }
        _micStatus = ("Speak for 2 seconds — listening...", "");
        PushState();
        var test = new Recorder { DeviceNumber = _settings.MicDeviceIndex };
        try
        {
            test.Start();
            await Task.Delay(2000);
            short[] samples = test.Stop();
            if (Core.IsSilent(samples))
            {
                _micStatus = ("Nothing heard. Check Windows Settings > Privacy > Microphone permission.", "bad");
            }
            else
            {
                _micStatus = ("Microphone works.", "ok");
            }
        }
        catch (Exception ex)
        {
            Log.Write("Mic test failed: " + ex.Message);
            _micStatus = ("Microphone not found. Check mic permission in Windows Settings.", "bad");
        }
        finally { test.Dispose(); PushState(); }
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
            _keyStatus = (msg, "warn");
            SetReady("CLOUD — runs on your free API key", "warn");
            PushState();
            return;
        }
        _settings.Mode = mode;
        SaveSettings();
        RefreshReady();
        PushState();
    }

    private void SaveKeys(string geminiInput, string groqInput)
    {
        // Route each box by prefix, so a key pasted in the wrong box
        // still works. An empty box keeps the already-saved key (the
        // UI never receives the full key, only a masked hint).
        foreach (string raw in new[] { geminiInput, groqInput })
        {
            string v = (raw ?? "").Trim();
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
        bool geminiOk = Core.DetectProvider(_settings.GeminiApiKey) == Provider.Gemini;
        bool groqOk = Core.DetectProvider(_settings.GroqApiKey) == Provider.Groq;
        string statusText = !_settings.HasAnyKey
            ? "The key is empty."
            : geminiOk && groqOk
                ? "Both keys saved. When the Gemini limit ends, Groq backup runs by itself."
                : geminiOk
                    ? "Saved. Press Back, open Notepad, hold Right Alt and speak Bengali."
                    : groqOk
                        ? "Groq key saved. Add a Gemini key too for more dictations per day."
                        : "That key is not recognised. Paste a Gemini or Groq (gsk_...) key.";
        _keyStatus = (statusText,
            statusText.Contains("saved") || statusText.Contains("Saved") ? "ok" : "bad");
        RefreshReady();
        UpdatePill();
        PushState();
    }

    // ---------- shortcut capture (JS sends the pressed key) ----------
    private void ApplyKeys(int banglaVk, int englishVk)
    {
        if (!HotkeyOptions.IsValidPair(banglaVk, englishVk))
        {
            _shortcutStatus = ("Bengali and English keys cannot be the same.", "bad");
            PushState();
            return;
        }
        _settings.BanglaKeyVk = banglaVk;
        _settings.EnglishKeyVk = englishVk;
        _machine.SetKeys(banglaVk, englishVk);
        SaveSettings();
        _shortcutStatus = ("Keys changed: Bengali " + HotkeyOptions.NameOf(banglaVk) +
                               ", English " + HotkeyOptions.NameOf(englishVk) + ".", "ok");
        RefreshAll();
    }


    private void SetPillVisibility(PillVisibility mode)
    {
        _settings.PillVisibility = mode;
        _pillManuallyHidden = false;
        _pillManuallyShown = false;
        SaveSettings();
        UpdatePill();
        PushState();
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
        PushState();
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
            _keyStatus = ("Add your free API key and Save first, then speak.", "warn");
            OpenMain(settings: true);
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
                "busy");
            UpdatePill(forceShow: true);
            StartLivePreview();
            Log.Write("Recording started lang=" + lang);
        }
        catch (Exception ex)
        {
            Log.Write("Mic start failed: " + ex);
            SetReady("Microphone not found", "busy");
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
        try { _pill.SetLiveText("\u2026"); } catch { } // card up at once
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
                SetReady("Listening... tap the key again to stop", "busy");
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
        SetReady("Writing...", "warn");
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
            SetReady("Done", "ok");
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
    private void SetReady(string text, string kind)
    {
        _readyText = text;
        _readyKind = kind;
        PushState();
    }

    private void SetReadyIdle() => RefreshReady();

    private void RefreshReady()
    {
        if (_recording || _busy) return;
        if (!_settings.HasAnyKey)
            SetReady("SETUP — add your API key", "warn");
        else
            SetReady("READY", "ok");
    }

    private void RefreshAll()
    {
        _tray.Text = "ShuneLikhi — " + HotkeyOptions.NameOf(_settings.BanglaKeyVk) + " — hold and speak Bengali";
        RefreshReady();
        PushState();
    }

    private void RefreshUsage() => PushState();

    private void RefreshTimes() => PushState();

    private void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            SetReady("No text yet", "warn");
            return;
        }
        try
        {
            Clipboard.SetText(text);
            SetReady("Copied", "ok");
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
