using System.Runtime.InteropServices;
using NAudio.Wave;

namespace ShuneLikhi;

public static class AppPaths
{
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShuneLikhi");
    public static string SettingsFile => Path.Combine(Dir, "settings.txt");
    public static string HistoryFile => Path.Combine(Dir, "history.json");
    public static string UsageFile => Path.Combine(Dir, "usage.txt");
    public static string LogFile => Path.Combine(Dir, "shunelikhi.log");
    public static void Ensure() => Directory.CreateDirectory(Dir);
}

public static class Log
{
    private static readonly object Gate = new();
    public static void Write(string msg)
    {
        try
        {
            lock (Gate)
            {
                AppPaths.Ensure();
                File.AppendAllText(AppPaths.LogFile,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\r\n");
            }
        }
        catch { /* logging must never crash the app */ }
    }
}

/// Settings persisted with the API key DPAPI-encrypted for this Windows user
/// (falls back to plain text with a marker if DPAPI is unavailable).
public static class SettingsStore
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectData(ref DataBlob plain, string? desc,
        IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, ref DataBlob cipher);
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob cipher, IntPtr desc,
        IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, ref DataBlob plain);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    private static string Protect(string plain)
    {
        try
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(plain);
            IntPtr buf = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, buf, bytes.Length);
                var input = new DataBlob { cbData = bytes.Length, pbData = buf };
                var output = new DataBlob();
                if (!CryptProtectData(ref input, "ShuneLikhi", IntPtr.Zero, IntPtr.Zero,
                        IntPtr.Zero, 0, ref output))
                    return "plain:" + plain;
                try
                {
                    byte[] cipher = new byte[output.cbData];
                    Marshal.Copy(output.pbData, cipher, 0, cipher.Length);
                    return "dpapi:" + Convert.ToBase64String(cipher);
                }
                finally { LocalFree(output.pbData); }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return "plain:" + plain; }
    }

    private static string Unprotect(string stored)
    {
        try
        {
            if (stored.StartsWith("plain:", StringComparison.Ordinal)) return stored[6..];
            if (!stored.StartsWith("dpapi:", StringComparison.Ordinal)) return stored;
            byte[] cipher = Convert.FromBase64String(stored[6..]);
            IntPtr buf = Marshal.AllocHGlobal(cipher.Length);
            try
            {
                Marshal.Copy(cipher, 0, buf, cipher.Length);
                var input = new DataBlob { cbData = cipher.Length, pbData = buf };
                var output = new DataBlob();
                if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        IntPtr.Zero, 0, ref output))
                    return "";
                try
                {
                    byte[] plain = new byte[output.cbData];
                    Marshal.Copy(output.pbData, plain, 0, plain.Length);
                    return System.Text.Encoding.UTF8.GetString(plain);
                }
                finally { LocalFree(output.pbData); }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return ""; }
    }

    public static Settings Load()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsFile))
                // Fresh install: auto-start is on by default, and the
                // migration flag is already set so a later uncheck in
                // Settings is never overridden.
                return new Settings { StartupDefaultApplied = true };
            var s = Settings.Parse(File.ReadAllText(AppPaths.SettingsFile));
            s.GeminiApiKey = Unprotect(s.GeminiApiKey);
            s.GroqApiKey = Unprotect(s.GroqApiKey);
            // v2.3: pre-v2.3 settings get auto-start ON exactly once;
            // persist right away so the flag (and the user's later
            // choice to turn it off) survives reboots.
            if (s.ApplyStartupDefaultMigration())
            {
                Log.Write("Startup default migration applied: auto-start ON");
                try { Save(s); }
                catch (Exception ex) { Log.Write("Migration save failed: " + ex.Message); }
            }
            return s;
        }
        catch (Exception ex)
        {
            Log.Write("Settings load failed: " + ex.Message);
            return new Settings { StartupDefaultApplied = true };
        }
    }

    public static void Save(Settings s)
    {
        AppPaths.Ensure();
        // Any file we write carries an explicit start_with_windows
        // value, so the v2.3 one-time default has been applied.
        s.StartupDefaultApplied = true;
        var copy = new Settings
        {
            GeminiApiKey = s.GeminiApiKey.Length == 0 ? "" : Protect(s.GeminiApiKey),
            GroqApiKey = s.GroqApiKey.Length == 0 ? "" : Protect(s.GroqApiKey),
            GeminiModel = s.GeminiModel,
            PasteWithTrailingSpace = s.PasteWithTrailingSpace,
            BanglaKeyVk = s.BanglaKeyVk,
            EnglishKeyVk = s.EnglishKeyVk,
            PillVisibility = s.PillVisibility,
            PillX = s.PillX,
            PillY = s.PillY,
            StartWithWindows = s.StartWithWindows,
            StartupDefaultApplied = s.StartupDefaultApplied,
            SeenTrayNote = s.SeenTrayNote,
            Mode = s.Mode,
            MicDeviceIndex = s.MicDeviceIndex,
        };
        File.WriteAllText(AppPaths.SettingsFile, copy.Serialize());
    }
}

/// Local daily usage counter on disk (counts only, no keys).
public static class UsageFileStore
{
    public static UsageCounter Load()
    {
        try
        {
            return File.Exists(AppPaths.UsageFile)
                ? UsageCounter.Parse(File.ReadAllText(AppPaths.UsageFile))
                : new UsageCounter();
        }
        catch { return new UsageCounter(); }
    }

    public static void Save(UsageCounter usage)
    {
        try
        {
            AppPaths.Ensure();
            File.WriteAllText(AppPaths.UsageFile, usage.Serialize());
        }
        catch (Exception ex) { Log.Write("Usage save failed: " + ex.Message); }
    }
}

/// Dictation history on disk (text only, never audio).
public static class HistoryFileStore
{
    public static HistoryStore Load()
    {
        try
        {
            return File.Exists(AppPaths.HistoryFile)
                ? HistoryStore.Parse(File.ReadAllText(AppPaths.HistoryFile))
                : new HistoryStore();
        }
        catch (Exception ex) { Log.Write("History load failed: " + ex.Message); return new HistoryStore(); }
    }

    public static void Save(HistoryStore history)
    {
        try
        {
            AppPaths.Ensure();
            File.WriteAllText(AppPaths.HistoryFile, history.Serialize());
        }
        catch (Exception ex) { Log.Write("History save failed: " + ex.Message); }
    }
}

/// Start-with-Windows via the per-user Run registry key (no admin needed).
/// The "/tray" argument makes it start quietly in the tray.
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ShuneLikhi";

    public static bool Set(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (key == null) return false;
            if (enabled)
                key.SetValue(ValueName, "\"" + Application.ExecutablePath + "\" /tray");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Write("StartWithWindows=" + enabled);
            return true;
        }
        catch (Exception ex) { Log.Write("Startup toggle failed: " + ex.Message); return false; }
    }
}

/// Global low-level keyboard hook feeding the HotkeyMachine.
public sealed class KeyboardHook : IDisposable
{
    public event Action<HotkeyMachine.Action>? OnAction;
    private readonly HotkeyMachine _machine;
    public KeyboardHook(HotkeyMachine machine) => _machine = machine;
    public DictLang CurrentLang => _machine.CurrentLang;

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101,
                      WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_INJECTED = 0x10;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint tid);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandle(string? name);

    private HookProc? _proc;
    private IntPtr _hook = IntPtr.Zero;
    public bool Installed => _hook != IntPtr.Zero;

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHook { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

    public void Install()
    {
        _proc = Callback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        Log.Write(_hook == IntPtr.Zero
            ? "Keyboard hook FAILED to install"
            : "Keyboard hook installed");
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<KbdLlHook>(lParam);
            int msg = (int)wParam;
            bool injected = (data.flags & LLKHF_INJECTED) != 0;
            int vk = (int)data.vkCode;
            HotkeyMachine.Action act = HotkeyMachine.Action.None;
            if (msg is WM_KEYDOWN or WM_SYSKEYDOWN) act = _machine.KeyDown(vk, injected);
            else if (msg is WM_KEYUP or WM_SYSKEYUP) act = _machine.KeyUp(vk, injected);
            if (act != HotkeyMachine.Action.None)
            {
                // Never do heavy work inside the hook callback.
                var captured = act;
                ThreadPool.QueueUserWorkItem(_ => OnAction?.Invoke(captured));
            }
            // Suppress Right Alt / Right Ctrl themselves while dictating so the
            // focused app never sees a stray Alt (menu) or Ctrl press. Other
            // keys (combos) pass through untouched.
            if (!injected && _machine.IsDictationKey(vk) && _machine.IsHolding)
                return 1;
            if (!injected && act is HotkeyMachine.Action.StartBangla
                or HotkeyMachine.Action.StartEnglish or HotkeyMachine.Action.Stop)
                return 1;
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }
}

/// Microphone recording, 16 kHz mono 16-bit, max 120 seconds.
public sealed class Recorder : IDisposable
{
    private WaveInEvent? _waveIn;
    private readonly List<short> _samples = new();
    private readonly object _gate = new();
    public volatile float Level;
    public bool IsRecording => _waveIn != null;
    /// -1 = system default microphone.
    public int DeviceNumber = -1;

    public static List<string> DeviceNames()
    {
        var names = new List<string>();
        try
        {
            for (int i = 0; i < WaveIn.DeviceCount; i++)
                names.Add(WaveIn.GetCapabilities(i).ProductName);
        }
        catch { }
        return names;
    }

    public void Start()
    {
        if (_waveIn != null) return;
        lock (_gate) _samples.Clear();
        _waveIn = new WaveInEvent
        {
            DeviceNumber = DeviceNumber >= 0 && DeviceNumber < WaveIn.DeviceCount
                ? DeviceNumber : -1,
            WaveFormat = new WaveFormat(Core.SampleRate, 16, 1),
            BufferMilliseconds = 50,
        };
        _waveIn.DataAvailable += (_, e) =>
        {
            float peak = 0;
            lock (_gate)
            {
                for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                {
                    short s = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
                    if (_samples.Count < Core.SampleRate * 120) _samples.Add(s);
                    float a = Math.Abs(s / 32768f);
                    if (a > peak) peak = a;
                }
            }
            Level = Math.Min(1f, peak * 1.8f);
        };
        try { _waveIn.StartRecording(); }
        catch { _waveIn.Dispose(); _waveIn = null; throw; }
    }

    /// Copy of the audio so far, without stopping (live preview).
    public short[] Snapshot()
    {
        lock (_gate) return _samples.ToArray();
    }

    public short[] Stop()
    {
        var w = _waveIn; _waveIn = null;
        try { w?.StopRecording(); } catch { }
        w?.Dispose();
        Level = 0;
        lock (_gate) return _samples.ToArray();
    }

    public void Dispose() { try { Stop(); } catch { } }
}

/// Typing into the focused app: clipboard paste with restore, Unicode fallback.
public static class Typer
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;
    private const ushort VK_CONTROL = 0x11, VK_V = 0x56,
        VK_MENU = 0x12, VK_LMENU = 0xA4, VK_RMENU = 0xA5,
        VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_SHIFT = 0x10;

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } },
    };

    private static INPUT Unicode(char c, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0) },
        },
    };

    private static void Send(params INPUT[] inputs) =>
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

    /// Wait until the user has physically released Alt/Ctrl/Shift so our
    /// Ctrl+V cannot turn into Alt+Ctrl+V (a menu shortcut) in the target app.
    public static async Task WaitModifiersReleasedAsync(int timeoutMs = 1500)
    {
        int waited = 0;
        while (waited < timeoutMs)
        {
            bool anyDown = false;
            foreach (int vk in new[] { (int)VK_MENU, VK_LMENU, VK_RMENU, VK_LCONTROL, VK_RCONTROL, VK_SHIFT })
                if ((GetAsyncKeyState(vk) & 0x8000) != 0) { anyDown = true; break; }
            if (!anyDown) return;
            await Task.Delay(30);
            waited += 30;
        }
        // Still held after timeout: force-release synthetically.
        Send(Key(VK_RMENU, true), Key(VK_LMENU, true), Key(VK_MENU, true),
             Key(VK_RCONTROL, true), Key(VK_LCONTROL, true), Key(VK_SHIFT, true));
        await Task.Delay(50);
    }

    /// Paste text into target window. Must be called on the UI (STA) thread
    /// for Clipboard access. Returns true if paste was sent.
    public static async Task<bool> PasteAsync(string text, IntPtr targetWindow)
    {
        // 1) Bring the original app back to front (our pill never steals
        //    focus, but the settings window or a click might have).
        if (targetWindow != IntPtr.Zero && IsWindow(targetWindow)
            && GetForegroundWindow() != targetWindow)
        {
            SetForegroundWindow(targetWindow);
            await Task.Delay(120);
        }

        // 2) Save current clipboard, set ours (retry: clipboard can be busy).
        string? previous = null;
        try { if (Clipboard.ContainsText()) previous = Clipboard.GetText(); } catch { }
        bool set = false;
        for (int i = 0; i < 6 && !set; i++)
        {
            try { Clipboard.SetText(text); set = Clipboard.GetText() == text; }
            catch { await Task.Delay(60); }
        }
        if (!set)
        {
            Log.Write("Clipboard set failed, using Unicode typing fallback");
            TypeUnicode(text);
            return true;
        }

        // 3) Ctrl+V via SendInput.
        await WaitModifiersReleasedAsync();
        Send(Key(VK_CONTROL, false), Key(VK_V, false), Key(VK_V, true), Key(VK_CONTROL, true));
        Log.Write($"Pasted {text.Length} chars via Ctrl+V");

        // 4) Give the target app time to read the clipboard, then restore.
        await Task.Delay(350);
        try
        {
            string? now = Clipboard.ContainsText() ? Clipboard.GetText() : null;
            if (TypingLogic.ShouldRestore(now, text))
            {
                if (previous != null) Clipboard.SetText(previous);
                else Clipboard.Clear();
            }
        }
        catch { /* restore is best-effort */ }
        return true;
    }

    public static void TypeUnicode(string text)
    {
        foreach (char c in text)
        {
            Send(Unicode(c, false), Unicode(c, true));
            Thread.Sleep(2);
        }
        Log.Write($"Typed {text.Length} chars via Unicode fallback");
    }
}

/// Windows acrylic / blur-behind for the liquid-glass popup.
/// Best-effort: on Windows 10/11 SetWindowCompositionAttribute with
/// ACCENT_ENABLE_ACRYLICBLURBEHIND gives real Gaussian blur behind
/// the translucent glass. If the call fails (older Windows, remote
/// desktop, performance mode) the popup simply stays translucent
/// white glass — the documented fallback.
public static class GlassBlur
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }
    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(
        IntPtr hwnd, ref WindowCompositionAttributeData data);

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;

    /// Returns true when DWM accepted acrylic blur.
    public static bool TryEnableAcrylic(IntPtr hwnd)
    {
        try
        {
            // Slight white tint, mostly transparent: AARRGGBB.
            var accent = new AccentPolicy
            {
                AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = 0x2EFFFFFF,
            };
            int size = Marshal.SizeOf<AccentPolicy>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData
                { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
                if (SetWindowCompositionAttribute(hwnd, ref data) != 0)
                { Log.Write("Popup blur: acrylic"); return true; }
                // Fallback: plain blur-behind (still Gaussian).
                accent.AccentState = ACCENT_ENABLE_BLURBEHIND;
                Marshal.StructureToPtr(accent, ptr, false);
                bool blur = SetWindowCompositionAttribute(hwnd, ref data) != 0;
                Log.Write("Popup blur: " + (blur ? "blur-behind fallback" : "none, translucent glass only"));
                return blur;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { return false; }
    }
}
