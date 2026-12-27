using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ShuneLikhi;

public enum DictLang { Bangla, English }
public enum Provider { Unknown, Groq, Gemini }
/// Which cloud the user picked in the main window. Auto = follow the key.
public enum ProviderMode { Auto, Groq, Gemini, Offline }

/// Visual state of the compact floating bottom bar.
public enum PillMode { Ready, Listening, Transcribing, Done, Error }

/// When the floating bottom bar is on screen. Sami's choice:
/// only while dictating (default) — it appears on the key press
/// and hides itself again when the writing is finished.
public enum PillVisibility { OnlyWhileDictating, AlwaysVisible }

/// Pure layout/state logic for the floating bar, kept in Core so the
/// test suite can verify it without a Windows GUI.
public static class PillLogic
{
    // Full window height incl. shadow pad: bar only / with live card.
    // (Was a stale 52 from the old pill, which placed the real 92-176px
    // window partly inside the taskbar — only its head was visible.)
    public const int Height = 92;
    public const int HeightWithLive = 176;
    /// Comfortable gap between popup bottom and taskbar top (at 96 DPI;
    /// callers scale by DPI). Rise animation starts 14px below target,
    /// so it still never dips into the taskbar.
    public const int BottomMargin = 28;

    public static PillMode ModeFor(bool recording, bool busy) =>
        recording ? PillMode.Listening
        : busy ? PillMode.Transcribing
        : PillMode.Ready;

    /// Compact widths: the bar shrinks for short states and only grows
    /// (to a cap) for long error text.
    public static int WidthFor(PillMode mode, string? text)
    {
        int len = (text ?? "").Length;
        return mode switch
        {
            PillMode.Ready => 340,
            PillMode.Listening => 360,
            PillMode.Transcribing => 300,
            PillMode.Done => Math.Clamp(210 + len * 4, 250, 380),
            _ => Math.Clamp(270 + len * 4, 300, 430),
        };
    }

    /// Default spot: centred horizontally, clearly above the taskbar.
    /// work* is the screen WorkingArea (already excludes the taskbar);
    /// pillHeight is the FULL window height incl. live card + pad, so
    /// the whole popup + card sit above the taskbar with margin.
    public static (int X, int Y) DefaultPosition(
        int workX, int workY, int workWidth, int workHeight, int pillWidth,
        int pillHeight = HeightWithLive, int bottomMargin = BottomMargin) =>
        (workX + Math.Max(0, (workWidth - pillWidth) / 2),
         workY + Math.Max(0, workHeight - pillHeight - bottomMargin));

    /// Should the bar be on screen right now?
    /// Listening/Transcribing always show (a new dictation overrides
    /// a manual hide). Done/Error show until their brief hold ends,
    /// unless Sami pressed minus to dismiss them. Ready (idle) only
    /// shows in AlwaysVisible mode, or when brought up manually
    /// from the tray — in OnlyWhileDictating mode idle means hidden.
    public static bool ShouldShow(PillVisibility setting, PillMode mode,
                                  bool manuallyShown, bool manuallyHidden) =>
        mode switch
        {
            PillMode.Listening or PillMode.Transcribing => true,
            PillMode.Done or PillMode.Error => !manuallyHidden,
            _ => !manuallyHidden &&
                 (setting == PillVisibility.AlwaysVisible || manuallyShown),
        };

    /// Keep a remembered/dragged position inside the working area.
    public static (int X, int Y) ClampPosition(
        int x, int y, int workX, int workY, int workWidth, int workHeight, int pillWidth,
        int pillHeight = HeightWithLive, int bottomMargin = BottomMargin) =>
        (Math.Clamp(x, workX, Math.Max(workX, workX + workWidth - pillWidth)),
         Math.Clamp(y, workY,
             Math.Max(workY, workY + workHeight - pillHeight - bottomMargin)));
}

public sealed class Settings
{
    public string GeminiApiKey = "";
    public string GroqApiKey = "";

    /// Primary key (Gemini first, Groq fallback) — kept for convenience.
    /// Setting it routes the key to the right field by its prefix.
    public string ApiKey
    {
        get => GeminiApiKey.Trim().Length > 0 ? GeminiApiKey : GroqApiKey;
        set
        {
            string v = (value ?? "").Trim();
            if (Core.DetectProvider(v) == Provider.Groq) GroqApiKey = v;
            else GeminiApiKey = v;
        }
    }

    public string KeyFor(Provider provider) => provider switch
    {
        Provider.Gemini => GeminiApiKey.Trim(),
        Provider.Groq => GroqApiKey.Trim(),
        _ => "",
    };

    public bool HasAnyKey =>
        GeminiApiKey.Trim().Length > 0 || GroqApiKey.Trim().Length > 0;
    public string GeminiModel = "gemini-transcribe-1";
    public bool PasteWithTrailingSpace = true;
    public int BanglaKeyVk = HotkeyMachine.VK_RMENU;    // Right Alt
    public int EnglishKeyVk = HotkeyMachine.VK_RCONTROL; // Right Ctrl
    public PillVisibility PillVisibility = PillVisibility.OnlyWhileDictating;

    /// Legacy view of the bar setting (older versions stored a plain
    /// show/hide flag). AlwaysVisible is the old "show" behaviour.
    public bool ShowPill
    {
        get => PillVisibility == PillVisibility.AlwaysVisible;
        set => PillVisibility = value
            ? PillVisibility.AlwaysVisible
            : PillVisibility.OnlyWhileDictating;
    }
    /// Auto-start on Windows login. ON by default (v2.3): Sami should
    /// never have to open the app by hand after turning the laptop on.
    public bool StartWithWindows = true;
    /// One-time migration marker (v2.3). Settings files written before
    /// v2.3 have no startup_default_applied line; on first load they get
    /// StartWithWindows=true and this flag set, exactly once. After
    /// that the user's own choice in Settings is respected forever —
    /// unchecking "Open at login" stays off across reboots.
    public bool StartupDefaultApplied;
    public bool SeenTrayNote;
    /// Live preview above the popup while speaking (v2.4, ON by
    /// default per Sami's final approval). Sends a partial chunk at
    /// most every ~2.5s, so it uses extra free quota — easy to turn
    /// off in Settings -> General.
    public bool LivePreview = true;
    public ProviderMode Mode = ProviderMode.Auto;
    public int MicDeviceIndex = -1; // -1 = system default
    public int PillX = int.MinValue; // remembered bar position (unset = default)
    public int PillY = int.MinValue;
    public bool HasPillPosition => PillX != int.MinValue && PillY != int.MinValue;

    public string Serialize() =>
        "gemini_api_key=" + GeminiApiKey.Trim() + "\n" +
        "groq_api_key=" + GroqApiKey.Trim() + "\n" +
        "gemini_model=" + GeminiModel.Trim() + "\n" +
        "trailing_space=" + (PasteWithTrailingSpace ? "1" : "0") + "\n" +
        "bangla_key=" + BanglaKeyVk + "\n" +
        "english_key=" + EnglishKeyVk + "\n" +
        "show_pill=" + (ShowPill ? "1" : "0") + "\n" +
        "pill_visibility=" + (PillVisibility == PillVisibility.AlwaysVisible
            ? "always" : "auto") + "\n" +
        "start_with_windows=" + (StartWithWindows ? "1" : "0") + "\n" +
        "startup_default_applied=" + (StartupDefaultApplied ? "1" : "0") + "\n" +
        "seen_tray_note=" + (SeenTrayNote ? "1" : "0") + "\n" +
        "live_preview=" + (LivePreview ? "1" : "0") + "\n" +
        "mode=" + Mode.ToString().ToLowerInvariant() + "\n" +
        "mic_device=" + MicDeviceIndex + "\n" +
        (HasPillPosition ? "pill_x=" + PillX + "\npill_y=" + PillY + "\n" : "");

    public static Settings Parse(string text)
    {
        var s = new Settings();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string k = line[..eq].Trim(), v = line[(eq + 1)..].Trim();
            switch (k)
            {
                case "api_key": s.ApiKey = v; break; // legacy v1 single key
                case "gemini_api_key": s.GeminiApiKey = v; break;
                case "groq_api_key": s.GroqApiKey = v; break;
                case "gemini_model": if (v.Length > 0) s.GeminiModel = v; break;
                case "trailing_space": s.PasteWithTrailingSpace = v != "0"; break;
                case "bangla_key":
                    if (int.TryParse(v, out int bk) && HotkeyOptions.IsValid(bk)) s.BanglaKeyVk = bk;
                    break;
                case "english_key":
                    if (int.TryParse(v, out int ek) && HotkeyOptions.IsValid(ek)) s.EnglishKeyVk = ek;
                    break;
                case "show_pill": break; // legacy; pill_visibility decides now
                case "pill_visibility":
                    s.PillVisibility = v.ToLowerInvariant() == "always"
                        ? PillVisibility.AlwaysVisible
                        : PillVisibility.OnlyWhileDictating;
                    break;
                case "start_with_windows": s.StartWithWindows = v == "1"; break;
                case "startup_default_applied": s.StartupDefaultApplied = v == "1"; break;
                case "seen_tray_note": s.SeenTrayNote = v == "1"; break;
                case "live_preview": s.LivePreview = v != "0"; break;
                case "mic_device":
                    if (int.TryParse(v, out int mic) && mic >= -1 && mic < 64) s.MicDeviceIndex = mic;
                    break;
                case "pill_x":
                    if (int.TryParse(v, out int px) && px is > -10000 and < 20000) s.PillX = px;
                    break;
                case "pill_y":
                    if (int.TryParse(v, out int py) && py is > -10000 and < 20000) s.PillY = py;
                    break;
                case "mode":
                    s.Mode = v.ToLowerInvariant() switch
                    {
                        "groq" => ProviderMode.Groq,
                        "gemini" => ProviderMode.Gemini,
                        "offline" => ProviderMode.Offline,
                        _ => ProviderMode.Auto,
                    };
                    break;
            }
        }
        // The two hold-keys must never be the same physical key.
        if (s.BanglaKeyVk == s.EnglishKeyVk)
        {
            s.BanglaKeyVk = HotkeyMachine.VK_RMENU;
            s.EnglishKeyVk = HotkeyMachine.VK_RCONTROL;
        }
        return s;
    }

    /// v2.3 one-time migration: a settings file from before v2.3 (no
    /// startup_default_applied flag) gets auto-start switched ON once,
    /// whatever start_with_windows said (0 or missing). Returns true
    /// when the migration ran, so the caller can persist the flag.
    /// Once the flag is set this never touches the setting again, so
    /// turning "Open at login" off in Settings stays off.
    public bool ApplyStartupDefaultMigration()
    {
        if (StartupDefaultApplied) return false;
        StartWithWindows = true;
        StartupDefaultApplied = true;
        return true;
    }
}

/// The sensible hold-key choices offered in Settings.
public static class HotkeyOptions
{
    public sealed record Option(int Vk, string Name, string BanglaName);

    public static readonly Option[] All =
    {
        new(0xA5, "Right Alt", "ডান Alt"),
        new(0xA4, "Left Alt", "বাম Alt"),
        new(0xA3, "Right Ctrl", "ডান Ctrl"),
        new(0xA2, "Left Ctrl", "বাম Ctrl"),
        new(0xA1, "Right Shift", "ডান Shift"),
        new(0xA0, "Left Shift", "বাম Shift"),
    };

    public static bool IsValid(int vk) => All.Any(o => o.Vk == vk);
    public static string NameOf(int vk) =>
        All.FirstOrDefault(o => o.Vk == vk)?.Name ?? "Right Alt";
    public static string BanglaNameOf(int vk) =>
        All.FirstOrDefault(o => o.Vk == vk)?.BanglaName ?? "ডান Alt";
    public static bool IsValidPair(int banglaVk, int englishVk) =>
        IsValid(banglaVk) && IsValid(englishVk) && banglaVk != englishVk;
}

/// One past dictation. Text only — audio is never stored.
public sealed class DictationEntry
{
    public string Text { get; set; } = "";
    public string Lang { get; set; } = "bn"; // "bn" | "en"
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Note { get; set; } = ""; // e.g. "Groq backup"
}

/// History list logic (newest first), pure and testable. Persistence
/// (file read/write) lives in the Windows layer.
public sealed class HistoryStore
{
    public const int MaxEntries = 100;
    private readonly List<DictationEntry> _entries = new();
    public IReadOnlyList<DictationEntry> Entries => _entries;
    public int Count => _entries.Count;
    public string LastText => _entries.Count > 0 ? _entries[0].Text : "";

    public bool Add(string? text, DictLang lang, DateTime? whenUtc = null, string note = "")
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return false;
        _entries.Insert(0, new DictationEntry
        {
            Text = t,
            Lang = lang == DictLang.Bangla ? "bn" : "en",
            TimestampUtc = whenUtc ?? DateTime.UtcNow,
            Note = note,
        });
        if (_entries.Count > MaxEntries)
            _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
        return true;
    }

    public string? TextAt(int index) =>
        index >= 0 && index < _entries.Count ? _entries[index].Text : null;

    public void Clear() => _entries.Clear();

    public string Serialize() => JsonSerializer.Serialize(_entries);

    public static HistoryStore Parse(string? json)
    {
        var store = new HistoryStore();
        if (string.IsNullOrWhiteSpace(json)) return store;
        try
        {
            var list = JsonSerializer.Deserialize<List<DictationEntry>>(json);
            if (list != null)
                foreach (var e in list.Take(MaxEntries))
                    if (!string.IsNullOrWhiteSpace(e.Text)) store._entries.Add(e);
        }
        catch { /* corrupt history must never break startup */ }
        return store;
    }
}

/// Local daily request counter (app-counted estimate, NOT the provider's
/// official remaining quota). Resets when the local date changes.
public sealed class UsageCounter
{
    public string Date = ""; // yyyy-MM-dd local
    public int GeminiCount;
    public int GroqCount;

    public void Increment(Provider provider, string today)
    {
        if (Date != today) { Date = today; GeminiCount = 0; GroqCount = 0; }
        if (provider == Provider.Gemini) GeminiCount++;
        else if (provider == Provider.Groq) GroqCount++;
    }

    public (int gemini, int groq) ForDay(string today) =>
        Date == today ? (GeminiCount, GroqCount) : (0, 0);

    public string Serialize() => $"date={Date}\ngemini={GeminiCount}\ngroq={GroqCount}\n";

    public static UsageCounter Parse(string? text)
    {
        var u = new UsageCounter();
        if (string.IsNullOrWhiteSpace(text)) return u;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string k = line[..eq], v = line[(eq + 1)..];
            switch (k)
            {
                case "date": u.Date = v; break;
                case "gemini": int.TryParse(v, out u.GeminiCount); break;
                case "groq": int.TryParse(v, out u.GroqCount); break;
            }
        }
        return u;
    }
}

public static class Core
{
    public const int SampleRate = 16000;
    public const string GroqModel = "whisper-large-v3";
    public const string GroqUrl = "https://api.groq.com/openai/v1/audio/transcriptions";
    public const string GeminiBase = "https://generativelanguage.googleapis.com/v1beta/models/";

    public static Provider DetectProvider(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Provider.Unknown;
        key = key.Trim();
        if (key.StartsWith("gsk_", StringComparison.Ordinal)) return Provider.Groq;
        if (key.StartsWith("AIza", StringComparison.Ordinal) ||
            key.StartsWith("AQ.", StringComparison.Ordinal)) return Provider.Gemini;
        return Provider.Unknown;
    }

    /// Decide which cloud to call. The key prefix is authoritative; if the
    /// user picked a mode that does not match their key, explain in Bangla
    /// instead of silently calling the wrong service.
    /// Primary provider: Gemini by default (best free tier), Groq when the
    /// user picked it. If the primary key is missing but the other key is
    /// saved, use that one (auto-detect bonus).
    public static (Provider provider, string? errorBangla) ResolveProvider(Settings settings)
    {
        if (settings.Mode == ProviderMode.Offline)
            return (Provider.Unknown,
                "This app runs in Cloud mode — add your free API key, no model download needed.");
        var primary = settings.Mode == ProviderMode.Groq ? Provider.Groq : Provider.Gemini;
        var other = primary == Provider.Gemini ? Provider.Groq : Provider.Gemini;
        if (settings.KeyFor(primary).Length > 0)
        {
            if (DetectProvider(settings.KeyFor(primary)) != primary)
                return (Provider.Unknown, primary == Provider.Gemini
                    ? "That Gemini key is not recognised. Paste a key from Google AI Studio."
                    : "That Groq key is not recognised. Paste a key starting with gsk_.");
            return (primary, null);
        }
        if (settings.KeyFor(other).Length > 0 &&
            DetectProvider(settings.KeyFor(other)) == other)
            return (other, null);
        return (Provider.Unknown, primary == Provider.Gemini
            ? "Add your Gemini API key first (free from Google AI Studio)."
            : "Add your Groq API key first (free, starts with gsk_).");
    }

    public static Provider BackupOf(Provider p) =>
        p == Provider.Gemini ? Provider.Groq : Provider.Gemini;

    public static string ModeExplanation(ProviderMode mode) => mode switch
    {
        ProviderMode.Gemini =>
            "Cloud Gemini (main): free key from Google AI Studio — about 300 dictations a day.",
        ProviderMode.Groq =>
            "Cloud Groq (backup): free key from console.groq.com (gsk_...) — about 100 a day. Runs automatically when the Gemini limit ends.",
        ProviderMode.Offline =>
            "Offline model is not installed — Cloud mode is what works in this version.",
        _ => "Paste a key and ShuneLikhi recognises Groq or Gemini by itself.",
    };

    /// "just now" / "10 min. ago" / "2 hr. ago" / "3 days ago".
    public static string RelativeTime(DateTime whenUtc, DateTime nowUtc)
    {
        double sec = (nowUtc - whenUtc).TotalSeconds;
        if (sec < 45) return "just now";
        if (sec < 3600) return $"{Math.Max(1, (int)(sec / 60))} min. ago";
        if (sec < 86400) return $"{Math.Max(1, (int)(sec / 3600))} hr. ago";
        int days = Math.Max(1, (int)(sec / 86400));
        return days == 1 ? "1 day ago" : $"{days} days ago";
    }

    /// First word of a dictation, shown huge in matrix blocks on Home.
    public static string FirstWord(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string t = text.Trim();
        int sp = t.IndexOf(' ');
        return sp > 0 ? t[..sp] : t;
    }

    /// Tap-to-toggle: a very quick tap with no speech starts hands-free
    /// recording; tapping the same key again stops it. A quick tap WITH
    /// speech is a short dictation and transcribes normally.
    public static bool ShouldEnterToggleMode(double heldMs, bool isSilent) =>
        heldMs < 320 && isSilent;

    public static string Redact(string? key)
    {
        if (string.IsNullOrEmpty(key)) return "(none)";
        return key.Length <= 6 ? "***" : key[..4] + "***" + key[^2..];
    }

    // ---------- audio ----------
    public static byte[] WavEncode(short[] samples, int sampleRate = SampleRate)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        int dataBytes = samples.Length * 2;
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);                 // fmt chunk size
        bw.Write((short)1);           // PCM
        bw.Write((short)1);           // mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);     // byte rate
        bw.Write((short)2);           // block align
        bw.Write((short)16);          // bits
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        foreach (short s in samples) bw.Write(s);
        bw.Flush();
        return ms.ToArray();
    }

    public static (double rms, double peak) AudioStats(short[] samples)
    {
        if (samples.Length == 0) return (0, 0);
        double sum = 0; int peak = 0;
        foreach (short s in samples)
        {
            double v = s / 32768.0;
            sum += v * v;
            int a = Math.Abs((int)s);
            if (a > peak) peak = a;
        }
        return (Math.Sqrt(sum / samples.Length), peak / 32768.0);
    }

    public static bool IsSilent(short[] samples)
    {
        var (rms, peak) = AudioStats(samples);
        return peak < 0.01 || rms < 0.0015;
    }

    /// Trim leading/trailing silence, keep 120 ms padding each side.
    public static short[] TrimSilence(short[] samples, int sampleRate = SampleRate)
    {
        const int threshold = 400; // ~ -38 dBFS
        int first = -1, last = -1;
        for (int i = 0; i < samples.Length; i++)
            if (Math.Abs((int)samples[i]) > threshold) { first = i; break; }
        if (first < 0) return samples;
        for (int i = samples.Length - 1; i >= 0; i--)
            if (Math.Abs((int)samples[i]) > threshold) { last = i; break; }
        int pad = sampleRate * 120 / 1000;
        int from = Math.Max(0, first - pad);
        int to = Math.Min(samples.Length - 1, last + pad);
        var outp = new short[to - from + 1];
        Array.Copy(samples, from, outp, 0, outp.Length);
        return outp;
    }

    // ---------- transcript ----------
    public static string CleanTranscript(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string t = raw.Trim();
        foreach (var junk in new[] { "[inaudible]", "(inaudible)", "[silence]", "[music]", "[অস্পষ্ট]" })
            t = t.Replace(junk, "", StringComparison.OrdinalIgnoreCase);
        // collapse all whitespace runs (incl. newlines) to single spaces
        var sb = new StringBuilder();
        bool lastSpace = true;
        foreach (char c in t)
        {
            if (char.IsWhiteSpace(c)) { if (!lastSpace) { sb.Append(' '); lastSpace = true; } }
            else { sb.Append(c); lastSpace = false; }
        }
        t = sb.ToString().Trim();
        if (t.Length >= 2 && ((t[0] == '"' && t[^1] == '"') || (t[0] == '“' && t[^1] == '”')))
            t = t[1..^1].Trim();
        return t;
    }

    // ---------- request building ----------
    public static string LangCode(DictLang lang) => lang == DictLang.Bangla ? "bn" : "en";

    public static byte[] BuildGroqMultipart(byte[] wav, DictLang lang, string boundary)
    {
        using var ms = new MemoryStream();
        void W(string s) { var b = Encoding.UTF8.GetBytes(s); ms.Write(b, 0, b.Length); }
        void Field(string name, string value) =>
            W($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n");
        W($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"voice.wav\"\r\nContent-Type: audio/wav\r\n\r\n");
        ms.Write(wav, 0, wav.Length);
        W("\r\n");
        Field("model", GroqModel);
        Field("language", LangCode(lang));
        Field("response_format", "json");
        Field("temperature", "0");
        Field("prompt", lang == DictLang.Bangla
            ? "বাংলা ভাষায় কথা বলা হচ্ছে। বাংলা হরফে লিখুন।"
            : "English speech. Write in English.");
        W($"--{boundary}--\r\n");
        return ms.ToArray();
    }

    public static string JsonEscape(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    public static string BuildGeminiJson(byte[] wav, DictLang lang)
    {
        string instruction = lang == DictLang.Bangla
            ? "Transcribe this audio exactly. The speaker speaks Bangla (Bengali). Output ONLY the transcript in Bangla script (বাংলা হরফ), with normal punctuation. Do not translate, do not add explanations, do not add quotes."
            : "Transcribe this audio exactly in English. Output ONLY the transcript with normal punctuation. Do not add explanations or quotes.";
        string b64 = Convert.ToBase64String(wav);
        return "{\"contents\":[{\"parts\":[" +
               "{\"text\":\"" + JsonEscape(instruction) + "\"}," +
               "{\"inlineData\":{\"mimeType\":\"audio/wav\",\"data\":\"" + b64 + "\"}}" +
               "]}],\"generationConfig\":{\"temperature\":0}}";
    }

    // ---------- response parsing ----------
    public static string ParseGroq(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString() ?? "" : "";
    }

    public static string ParseGemini(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0) return "";
        var first = cands[0];
        if (!first.TryGetProperty("content", out var content)) return "";
        if (!content.TryGetProperty("parts", out var parts)) return "";
        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                sb.Append(t.GetString());
            else if (part.TryGetProperty("audioTranscription", out var at) &&
                     at.TryGetProperty("text", out var att) && att.ValueKind == JsonValueKind.String)
                sb.Append(att.GetString());
        }
        return sb.ToString();
    }

    public static string MapHttpError(int status, Provider provider)
    {
        string who = provider == Provider.Groq ? "Groq" : "Gemini";
        return status switch
        {
            400 => "The audio could not be sent. Please speak again.",
            401 or 403 => "The API key is wrong or not working. Check it in Settings.",
            404 => who + " model not found. Check the model name in Settings.",
            413 => "That was too long. Please speak in shorter parts.",
            429 => "Today's free limit is finished, or requests are too fast. Try again in a little while.",
            >= 500 => who + " server problem. Try again in a little while.",
            _ => "Something went wrong (code " + status + "). Please try again.",
        };
    }

    public sealed class TranscribeException(string message, Exception? inner = null)
        : Exception(message, inner)
    {
        public int StatusCode { get; init; }
    }

    public sealed record TranscribeResult(string Text, Provider ProviderUsed, bool UsedBackup);

    /// Full online transcription with automatic backup: if the primary
    /// provider returns 429 (quota) and the other key is saved, the same
    /// recording is retried once with the backup provider.
    /// onAttempt fires before every provider request (daily counter).
    /// baseUrlOverride is only for tests (mock server).
    public static async Task<TranscribeResult> TranscribeWithFallbackAsync(
        HttpClient http, Settings settings, byte[] wav, DictLang lang,
        Action<Provider>? onAttempt = null,
        string? baseUrlOverride = null, CancellationToken ct = default)
    {
        var (primary, resolveError) = ResolveProvider(settings);
        if (resolveError != null)
            throw new TranscribeException(resolveError);
        try
        {
            onAttempt?.Invoke(primary);
            string text = await TranscribeOnceAsync(http, settings, primary, wav, lang,
                baseUrlOverride, ct);
            return new TranscribeResult(text, primary, false);
        }
        catch (TranscribeException ex) when (ex.StatusCode == 429)
        {
            var backup = BackupOf(primary);
            string backupKey = settings.KeyFor(backup);
            if (backupKey.Length == 0 || DetectProvider(backupKey) != backup)
                throw;
            onAttempt?.Invoke(backup);
            string text = await TranscribeOnceAsync(http, settings, backup, wav, lang,
                baseUrlOverride, ct);
            return new TranscribeResult(text, backup, true);
        }
    }

    public static async Task<string> TranscribeAsync(
        HttpClient http, Settings settings, byte[] wav, DictLang lang,
        string? baseUrlOverride = null, CancellationToken ct = default) =>
        (await TranscribeWithFallbackAsync(http, settings, wav, lang, null,
            baseUrlOverride, ct)).Text;

    private static async Task<string> TranscribeOnceAsync(
        HttpClient http, Settings settings, Provider provider, byte[] wav,
        DictLang lang, string? baseUrlOverride, CancellationToken ct)
    {
        string key = settings.KeyFor(provider);
        try
        {
            if (provider == Provider.Groq)
            {
                string boundary = "----ShuneLikhi" + Guid.NewGuid().ToString("N");
                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrlOverride ?? GroqUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                var body = BuildGroqMultipart(wav, lang, boundary);
                req.Content = new ByteArrayContent(body);
                req.Content.Headers.ContentType =
                    MediaTypeHeaderValue.Parse("multipart/form-data; boundary=" + boundary);
                using var resp = await http.SendAsync(req, ct);
                string json = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                    throw new TranscribeException(MapHttpError((int)resp.StatusCode, provider))
                    { StatusCode = (int)resp.StatusCode };
                return CleanTranscript(ParseGroq(json));
            }
            else
            {
                // Gemini: try configured model, fall back once on 404.
                var models = new List<string> { settings.GeminiModel.Trim() };
                if (models[0] != "gemini-3.5-transcribe") models.Add("gemini-3.5-transcribe");
                string payload = BuildGeminiJson(wav, lang);
                for (int i = 0; i < models.Count; i++)
                {
                    string url = baseUrlOverride ??
                        GeminiBase + Uri.EscapeDataString(models[i]) + ":generateContent";
                    using var req = new HttpRequestMessage(HttpMethod.Post, url);
                    req.Headers.Add("x-goog-api-key", key);
                    req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                    using var resp = await http.SendAsync(req, ct);
                    string json = await resp.Content.ReadAsStringAsync(ct);
                    if (resp.StatusCode == HttpStatusCode.NotFound && i + 1 < models.Count)
                        continue;
                    if (!resp.IsSuccessStatusCode)
                        throw new TranscribeException(MapHttpError((int)resp.StatusCode, provider))
                        { StatusCode = (int)resp.StatusCode };
                    return CleanTranscript(ParseGemini(json));
                }
                throw new TranscribeException(MapHttpError(404, provider)) { StatusCode = 404 };
            }
        }
        catch (TranscribeException) { throw; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TranscribeException("Internet is slow or off. Check the connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            throw new TranscribeException("No internet connection. Check it and try again.", ex);
        }
    }

    /// Cheap key check: list models. Returns Bangla status text.
    public static async Task<string> TestKeyAsync(HttpClient http, string key, string? baseUrlOverride = null)
    {
        key = key.Trim();
        var provider = DetectProvider(key);
        if (key.Length == 0) return "Add a key first.";
        if (provider == Provider.Unknown) return "That key is not recognised. Paste a Groq (gsk_...) or Gemini key.";
        try
        {
            string url = baseUrlOverride ?? (provider == Provider.Groq
                ? "https://api.groq.com/openai/v1/models"
                : "https://generativelanguage.googleapis.com/v1beta/models");
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (provider == Provider.Groq)
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            else
                req.Headers.Add("x-goog-api-key", key);
            using var resp = await http.SendAsync(req);
            if (resp.IsSuccessStatusCode)
                return "Key works (" + (provider == Provider.Groq ? "Groq" : "Gemini") + "). Now test in Notepad.";
            return MapHttpError((int)resp.StatusCode, provider);
        }
        catch (HttpRequestException) { return "No internet connection."; }
        catch (TaskCanceledException) { return "Internet is slow. Try again."; }
    }
}

/// Hold-to-talk state machine. Default Right Alt = Bangla, Right Ctrl =
/// English; both keys are changeable in Settings. Pressing any other key
/// while holding cancels (so Right-Ctrl+C copy still works).
public sealed class HotkeyMachine
{
    public const int VK_RCONTROL = 0xA3;
    public const int VK_RMENU = 0xA5; // Right Alt

    public enum Action { None, StartBangla, StartEnglish, Stop, Cancel }

    public int BanglaVk { get; private set; } = VK_RMENU;
    public int EnglishVk { get; private set; } = VK_RCONTROL;

    public HotkeyMachine() { }
    public HotkeyMachine(int banglaVk, int englishVk) => SetKeys(banglaVk, englishVk);

    /// Returns false (and keeps the old keys) for an invalid/same pair.
    public bool SetKeys(int banglaVk, int englishVk)
    {
        if (!HotkeyOptions.IsValidPair(banglaVk, englishVk)) return false;
        BanglaVk = banglaVk;
        EnglishVk = englishVk;
        Reset();
        return true;
    }

    public bool IsDictationKey(int vk) => vk == BanglaVk || vk == EnglishVk;

    private int _heldVk;          // 0 = idle
    private bool _cancelled;      // combo pressed; ignore until release
    public bool IsHolding => _heldVk != 0 && !_cancelled;
    public DictLang CurrentLang { get; private set; } = DictLang.Bangla;

    public Action KeyDown(int vk, bool injected)
    {
        if (injected) return Action.None;               // our own synthetic keys
        if (_heldVk == 0)
        {
            if (vk == BanglaVk) { _heldVk = vk; _cancelled = false; CurrentLang = DictLang.Bangla; return Action.StartBangla; }
            if (vk == EnglishVk) { _heldVk = vk; _cancelled = false; CurrentLang = DictLang.English; return Action.StartEnglish; }
            return Action.None;
        }
        if (vk == _heldVk) return Action.None;          // key repeat
        if (!_cancelled) { _cancelled = true; return Action.Cancel; }
        return Action.None;
    }

    public Action KeyUp(int vk, bool injected)
    {
        if (injected) return Action.None;
        if (_heldVk != 0 && vk == _heldVk)
        {
            bool wasCancelled = _cancelled;
            _heldVk = 0; _cancelled = false;
            return wasCancelled ? Action.None : Action.Stop;
        }
        return Action.None;
    }

    public void Reset() { _heldVk = 0; _cancelled = false; }
}

public static class TypingLogic
{
    /// Restore old clipboard only if it still holds exactly our text.
    public static bool ShouldRestore(string? currentClipboard, string ourText) =>
        currentClipboard != null && currentClipboard == ourText;

    public static string PrepareForPaste(string transcript, bool trailingSpace) =>
        trailingSpace && transcript.Length > 0 && !transcript.EndsWith(' ')
            ? transcript + " " : transcript;
}

/// Live-preview chunking rules (v2.4): send a partial transcription
/// at most every 2.5 seconds, only after at least ~1.2s of speech
/// and only when the audio actually grew since the last chunk.
/// Pure and unit-tested; the caller treats failures as best-effort.
public static class LivePreviewLogic
{
    public const double MinIntervalSeconds = 2.5;
    public const double MinSpeechSeconds = 1.2;
    public static bool ShouldSend(int lastSentSamples, int currentSamples,
                                  double secondsSinceLastSend, int sampleRate)
    {
        if (sampleRate <= 0) return false;
        if (currentSamples < sampleRate * MinSpeechSeconds) return false;
        if (currentSamples <= lastSentSamples) return false;
        if (lastSentSamples > 0 && secondsSinceLastSend < MinIntervalSeconds) return false;
        return true;
    }
}

/// Matrix-pixel listening wave: columns of square blocks whose height
/// follows the real microphone level. Pure mapping, unit-tested.
public static class MatrixWaveLogic
{
    /// Smooth a raw level towards the previous value (fast attack,
    /// slower release) so the blocks do not jitter.
    public static double Smooth(double previous, double raw)
    {
        double target = Math.Clamp(raw, 0, 1);
        double rate = target > previous ? 0.55 : 0.18;
        return previous + (target - previous) * rate;
    }

    /// Block height (1..maxRows) for each column. Centre columns rise
    /// highest; a travelling sine gives the vibration feel. Silence
    /// still shows a single row of blocks so the bar never looks dead.
    public static int[] Heights(double level, double phase, int columns, int maxRows)
    {
        level = Math.Clamp(level, 0, 1);
        var heights = new int[Math.Max(1, columns)];
        double centre = (columns - 1) / 2.0;
        for (int i = 0; i < heights.Length; i++)
        {
            double dist = centre <= 0 ? 0 : Math.Abs(i - centre) / centre; // 0 centre, 1 edge
            double envelope = 1.0 - 0.45 * dist;
            double wave = 0.90 + 0.10 * Math.Sin(phase + i * 0.85);
            double h = 1 + Math.Pow(level, 0.8) * (maxRows - 1) * envelope * wave;
            heights[i] = Math.Clamp((int)Math.Round(h), 1, Math.Max(1, maxRows));
        }
        return heights;
    }
}
