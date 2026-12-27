using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ShuneLikhi;

/// WebView2 host + JS <-> C# bridge for the Home/Settings UI.
/// The page (ui/index.html + style.css + app.js, embedded resources)
/// is extracted to %LOCALAPPDATA%\ShuneLikhi\ui and served through a
/// virtual host. The bundled Fixed Version runtime next to the exe
/// (WebView2Runtime\) is preferred; otherwise the installed Evergreen
/// runtime is used. Any UI init failure is logged and shown in-window
/// — tray, hotkeys and dictation keep working regardless.
/// The full API key never goes to JS: only saved/masked status.
public sealed partial class MainWindowForm
{
    private void BuildWebUi()
    {
        try
        {
            _web = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(_web);
            _ = InitWebAsync();
        }
        catch (Exception ex)
        {
            Log.Write("WebView2 control creation failed: " + ex);
            ShowUiFallback("ShuneLikhi UI could not start.\n" +
                           "Dictation still works: hold Right Alt and speak.\n" +
                           "Details: %LOCALAPPDATA%\\ShuneLikhi\\shunelikhi.log");
        }
    }

    private void ShowUiFallback(string message)
    {
        try
        {
            var label = new Label
            {
                Dock = DockStyle.Fill,
                Text = message,
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.FromArgb(245, 243, 255),
                ForeColor = Color.FromArgb(46, 16, 101),
                Font = new Font("Segoe UI", 13f),
            };
            Controls.Add(label);
            label.BringToFront();
        }
        catch (Exception ex) { Log.Write("UI fallback failed: " + ex.Message); }
    }

    private async Task InitWebAsync()
    {
        try
        {
            string uiDir = ExtractUiFiles();
            string? runtimeDir = FindBundledRuntime();
            string userData = Path.Combine(AppPaths.Dir, "WebView2");
            Directory.CreateDirectory(userData);
            var env = await CoreWebView2Environment.CreateAsync(
                runtimeDir, userData, new CoreWebView2EnvironmentOptions());
            await _web!.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(
                "shunelikhi.local", uiDir,
                CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += (_, e) =>
            {
                try { HandleWebMessage(e.WebMessageAsJson); }
                catch (Exception ex) { Log.Write("Bridge error: " + ex.Message); }
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://shunelikhi.local/", StringComparison.Ordinal))
                {
                    e.Cancel = true;
                    Log.Write("Blocked navigation: " + e.Uri);
                }
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            _webReady = true;
            Log.Write("WebView2 UI ready. Runtime=" +
                      (runtimeDir ?? "Evergreen (installed)") +
                      " version=" + core.Environment.BrowserVersionString);
            core.Navigate("https://shunelikhi.local/index.html");
        }
        catch (Exception ex)
        {
            _webReady = false;
            Log.Write("WebView2 init failed: " + ex);
            try
            {
                BeginInvoke(() => ShowUiFallback(
                    "ShuneLikhi UI could not start (WebView2).\n" +
                    "Dictation still works: hold Right Alt and speak Bengali.\n" +
                    "Please reinstall ShuneLikhi-Setup, or check the log:\n" +
                    "%LOCALAPPDATA%\\ShuneLikhi\\shunelikhi.log"));
            }
            catch { }
        }
    }

    private static string? FindBundledRuntime()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "WebView2Runtime");
        return File.Exists(Path.Combine(dir, "msedgewebview2.exe")) ? dir : null;
    }

    private static string ExtractUiFiles()
    {
        string uiDir = Path.Combine(AppPaths.Dir, "ui");
        Directory.CreateDirectory(Path.Combine(uiDir, "fonts"));
        var asm = Assembly.GetExecutingAssembly();
        (string Resource, string Path)[] files =
        {
            ("ShuneLikhi.ui.index.html", Path.Combine(uiDir, "index.html")),
            ("ShuneLikhi.ui.style.css", Path.Combine(uiDir, "style.css")),
            ("ShuneLikhi.ui.app.js", Path.Combine(uiDir, "app.js")),
            ("ShuneLikhi.fonts.FjallaOne.ttf", Path.Combine(uiDir, "fonts", "FjallaOne.ttf")),
            ("ShuneLikhi.fonts.LobsterTwo.ttf", Path.Combine(uiDir, "fonts", "LobsterTwo.ttf")),
            ("ShuneLikhi.fonts.Galada.ttf", Path.Combine(uiDir, "fonts", "Galada.ttf")),
        };
        foreach (var (resource, path) in files)
        {
            using var stream = asm.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("Missing embedded UI resource " + resource);
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            stream.CopyTo(fs);
        }
        return uiDir;
    }

    private static string Masked(string key) =>
        key.Length >= 4 ? "••••" + key[^4..] : key.Length > 0 ? "••••" : "";

    private void PushState()
    {
        if (!_webReady || _web?.CoreWebView2 == null) return;
        try
        {
            var (gemini, groq) = _usage.ForDay(DateTime.Now.ToString("yyyy-MM-dd"));
            var devices = new List<string> { "System default" };
            try { devices.AddRange(Recorder.DeviceNames()); } catch { }
            var state = new
            {
                version = "2.5.1",
                inSettings = _inSettings,
                readyText = _readyText,
                readyKind = _readyKind,
                recording = _recording,
                busy = _busy,
                matrixWord = Core.FirstWord(_history.LastText) is { Length: > 0 } w ? w : "ShuneLikhi",
                lastText = _history.LastText,
                lastTime = _history.Count > 0
                    ? Core.RelativeTime(_history.Entries[0].TimestampUtc, DateTime.UtcNow) : "",
                banglaKey = HotkeyOptions.NameOf(_settings.BanglaKeyVk),
                englishKey = HotkeyOptions.NameOf(_settings.EnglishKeyVk),
                modeNote = "Uses your free API key",
                effectiveMode = EffectiveMode().ToString(),
                geminiUsed = gemini,
                groqUsed = groq,
                history = _history.Entries.Select(e => new
                {
                    text = e.Text,
                    lang = e.Lang,
                    time = Core.RelativeTime(e.TimestampUtc, DateTime.UtcNow),
                    note = e.Note,
                }).ToArray(),
                hasGemini = _settings.GeminiApiKey.Length > 0,
                hasGroq = _settings.GroqApiKey.Length > 0,
                geminiMasked = Masked(_settings.GeminiApiKey),
                groqMasked = Masked(_settings.GroqApiKey),
                keyStatus = new { text = _keyStatus.Text, kind = _keyStatus.Kind },
                micStatus = new { text = _micStatus.Text, kind = _micStatus.Kind },
                shortcutStatus = new { text = _shortcutStatus.Text, kind = _shortcutStatus.Kind },
                micDevices = devices.ToArray(),
                micIndex = _settings.MicDeviceIndex,
                openAtLogin = _settings.StartWithWindows,
                livePreview = _settings.LivePreview,
                pillVisibility = _settings.PillVisibility.ToString(),
            };
            string json = JsonSerializer.Serialize(state);
            if (InvokeRequired) BeginInvoke(() => PostState(json));
            else PostState(json);
        }
        catch (Exception ex) { Log.Write("PushState failed: " + ex.Message); }
    }

    private void PostState(string json)
    {
        try { _web?.CoreWebView2?.PostWebMessageAsJson(json); } catch { }
    }

    private void HandleWebMessage(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > 20000) return;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return;
        string type = GetStr(root, "type");
        switch (type)
        {
            case "ready":
                PushState();
                break;
            case "nav":
                ShowSettings(GetBool(root, "settings"));
                break;
            case "setMode":
                switch (GetStr(root, "mode"))
                {
                    case "Offline": SetMode(ProviderMode.Offline); break;
                    case "Cloud": SetMode(CloudModeForKey()); break;
                    case "Gemini": SetMode(ProviderMode.Gemini); break;
                    case "Groq": SetMode(ProviderMode.Groq); break;
                }
                PushState();
                break;
            case "saveKeys":
                SaveKeys(Clip(GetStr(root, "gemini"), 300), Clip(GetStr(root, "groq"), 300));
                break;
            case "clearKeys":
                _settings.GeminiApiKey = "";
                _settings.GroqApiKey = "";
                SaveSettings();
                _keyStatus = ("Keys removed from this PC.", "warn");
                RefreshReady();
                PushState();
                break;
            case "testKeys":
                _ = TestKeysAsync(Clip(GetStr(root, "gemini"), 300),
                                  Clip(GetStr(root, "groq"), 300));
                break;
            case "openUrl":
            {
                string url = GetStr(root, "url");
                if (url is "https://aistudio.google.com/apikey" or "https://console.groq.com/keys")
                    OpenUrl(url);
                break;
            }
            case "copyLast":
                CopyText(_history.LastText);
                break;
            case "copyHistory":
            {
                int i = GetInt(root, "index", -1);
                string? text = _history.TextAt(i);
                if (text != null) CopyText(text);
                break;
            }
            case "clearHistory":
                _history.Clear();
                HistoryFileStore.Save(_history);
                RefreshAll();
                break;
            case "captureBegin":
                _capturingFor = GetStr(root, "lang") == "en" ? DictLang.English : DictLang.Bangla;
                _shortcutStatus = ("Press the new key now (Alt / Ctrl / Shift). Esc to cancel.", "warn");
                PushState();
                break;
            case "captureCancel":
                _capturingFor = null;
                _shortcutStatus = ("Cancelled.", "");
                PushState();
                break;
            case "captureBad":
                _shortcutStatus = ("Choose only an Alt / Ctrl / Shift key.", "bad");
                PushState();
                break;
            case "captureKey":
            {
                int vk = GetInt(root, "vk", 0);
                var lang = GetStr(root, "lang") == "en" ? DictLang.English : DictLang.Bangla;
                _capturingFor = null;
                if (!HotkeyOptions.IsValid(vk))
                {
                    _shortcutStatus = ("Choose only an Alt / Ctrl / Shift key.", "bad");
                    PushState();
                    break;
                }
                if (lang == DictLang.Bangla) ApplyKeys(vk, _settings.EnglishKeyVk);
                else ApplyKeys(_settings.BanglaKeyVk, vk);
                break;
            }
            case "resetKey":
                if (GetStr(root, "lang") == "en")
                    ApplyKeys(_settings.BanglaKeyVk, HotkeyMachine.VK_RCONTROL);
                else
                    ApplyKeys(HotkeyMachine.VK_RMENU, _settings.EnglishKeyVk);
                break;
            case "micSelect":
            {
                int i = GetInt(root, "index", -1);
                int count = 0;
                try { count = Recorder.DeviceNames().Count; } catch { }
                if (i < -1 || i >= Math.Max(count, 0)) break;
                _settings.MicDeviceIndex = i;
                _recorder.DeviceNumber = i;
                SaveSettings();
                _micStatus = ("Microphone selected.", "ok");
                PushState();
                break;
            }
            case "testMic":
                _ = TestMicAsync();
                break;
            case "setLogin":
            {
                bool on = GetBool(root, "value");
                _settings.StartWithWindows = on;
                SaveSettings();
                StartupManager.Set(on);
                PushState();
                break;
            }
            case "setLive":
                _settings.LivePreview = GetBool(root, "value");
                SaveSettings();
                PushState();
                break;
            case "setPillVisibility":
                SetPillVisibility(GetStr(root, "value") == "AlwaysVisible"
                    ? PillVisibility.AlwaysVisible
                    : PillVisibility.OnlyWhileDictating);
                break;
            case "openLog":
                try
                {
                    Process.Start(new ProcessStartInfo("notepad.exe", AppPaths.LogFile)
                        { UseShellExecute = true });
                }
                catch (Exception ex) { Log.Write("Open log failed: " + ex.Message); }
                break;
        }
    }

    private async Task TestKeysAsync(string geminiInput, string groqInput)
    {
        string gemini = geminiInput.Trim().Length > 0 ? geminiInput.Trim() : _settings.GeminiApiKey;
        string groq = groqInput.Trim().Length > 0 ? groqInput.Trim() : _settings.GroqApiKey;
        if (gemini.Length == 0 && groq.Length == 0)
        {
            _keyStatus = ("Paste a key first, then Test.", "warn");
            PushState();
            return;
        }
        _keyStatus = ("Testing key...", "");
        PushState();
        try
        {
            string result = gemini.Length > 0
                ? await Core.TestKeyAsync(_http, gemini)
                : await Core.TestKeyAsync(_http, groq);
            if (gemini.Length > 0 && groq.Length > 0)
                result += "  Backup: " + await Core.TestKeyAsync(_http, groq);
            _keyStatus = (result, result.Contains("কাজ") || result.Contains("works") ? "ok" : "warn");
        }
        catch (Exception ex)
        {
            Log.Write("Test key failed: " + ex.Message);
            _keyStatus = ("Key test failed — check internet and the key.", "bad");
        }
        PushState();
    }

    private static string GetStr(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private static bool GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int GetInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var v) && v.TryGetInt32(out int i) ? i : fallback;

    private static string Clip(string s, int max) =>
        s.Length <= max ? s : s[..max];
}
