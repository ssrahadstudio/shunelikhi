using System.Net;
using System.Text;
using ShuneLikhi;

int passed = 0, failed = 0;
void Check(string name, bool cond, string detail = "")
{
    if (cond) { passed++; Console.WriteLine("  PASS " + name); }
    else { failed++; Console.WriteLine("  FAIL " + name + " " + detail); }
}
void Eq(string name, object? a, object? b) =>
    Check(name, Equals(a, b), $"expected [{b}] got [{a}]");

// ---------- provider detection ----------
Eq("groq key detected", Core.DetectProvider("gsk_abc123"), Provider.Groq);
Eq("gemini AIza detected", Core.DetectProvider("AIzaSyXYZ"), Provider.Gemini);
Eq("gemini AQ. detected", Core.DetectProvider("AQ.Ab8xyz"), Provider.Gemini);
Eq("empty unknown", Core.DetectProvider(""), Provider.Unknown);
Eq("junk unknown", Core.DetectProvider("hello"), Provider.Unknown);
Check("redact hides key", !Core.Redact("gsk_xxxxxxxxxxxx").Contains("secret"));

// ---------- settings roundtrip ----------
var s0 = new Settings { ApiKey = "gsk_test", GeminiModel = "m1", PasteWithTrailingSpace = false };
var s1 = Settings.Parse(s0.Serialize());
Eq("settings key roundtrip", s1.ApiKey, "gsk_test");
Eq("settings model roundtrip", s1.GeminiModel, "m1");
Eq("settings trailing roundtrip", s1.PasteWithTrailingSpace, false);
Eq("settings defaults", Settings.Parse("").GeminiModel, "gemini-transcribe-1");
Eq("settings ignores junk", Settings.Parse("garbage\n=x\n").ApiKey, "");

// ---------- wav encode ----------
short[] tone = new short[16000];
for (int i = 0; i < tone.Length; i++)
    tone[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / 16000.0) * 12000);
byte[] wav = Core.WavEncode(tone);
Eq("wav RIFF", Encoding.ASCII.GetString(wav, 0, 4), "RIFF");
Eq("wav WAVE", Encoding.ASCII.GetString(wav, 8, 4), "WAVE");
Eq("wav size", wav.Length, 44 + 32000);
Eq("wav sample rate", BitConverter.ToInt32(wav, 24), 16000);
Eq("wav channels", (int)BitConverter.ToInt16(wav, 22), 1);
Eq("wav bits", (int)BitConverter.ToInt16(wav, 34), 16);
Eq("wav data bytes", BitConverter.ToInt32(wav, 40), 32000);

// ---------- audio stats / silence / trim ----------
Check("tone not silent", !Core.IsSilent(tone));
Check("zeros silent", Core.IsSilent(new short[16000]));
Check("empty silent", Core.IsSilent(Array.Empty<short>()));
var padded = new short[16000 * 3];
Array.Copy(tone, 0, padded, 16000, 16000);
var trimmed = Core.TrimSilence(padded);
Check("trim removes silence", trimmed.Length < padded.Length && trimmed.Length >= 16000,
      "len=" + trimmed.Length);
Eq("trim all-silent unchanged", Core.TrimSilence(new short[100]).Length, 100);

// ---------- transcript cleaning ----------
Eq("clean trims", Core.CleanTranscript("  হ্যালো  "), "হ্যালো");
Eq("clean collapses", Core.CleanTranscript("আমি\n\n  ভালো   আছি"), "আমি ভালো আছি");
Eq("clean strips quotes", Core.CleanTranscript("\"হ্যালো\""), "হ্যালো");
Eq("clean removes inaudible", Core.CleanTranscript("[inaudible] হ্যালো"), "হ্যালো");
Eq("clean empty", Core.CleanTranscript("   "), "");
Eq("clean null", Core.CleanTranscript(null), "");

// ---------- request building ----------
byte[] mp = Core.BuildGroqMultipart(wav, DictLang.Bangla, "BOUNDARY");
string mpText = Encoding.UTF8.GetString(mp);
Check("groq multipart model", mpText.Contains("whisper-large-v3"));
Check("groq multipart bn", mpText.Contains("name=\"language\"\r\n\r\nbn"));
Check("groq multipart file", mpText.Contains("filename=\"voice.wav\""));
Check("groq multipart ends", mpText.EndsWith("--BOUNDARY--\r\n"));
Check("groq multipart has wav bytes", mp.Length > wav.Length);
string mpEn = Encoding.UTF8.GetString(Core.BuildGroqMultipart(wav, DictLang.English, "B"));
Check("groq multipart en", mpEn.Contains("name=\"language\"\r\n\r\nen"));

string gj = Core.BuildGeminiJson(wav, DictLang.Bangla);
Check("gemini json inlineData", gj.Contains("\"inlineData\"") && gj.Contains("audio/wav"));
Check("gemini json bangla instruction", gj.Contains("Bangla script"));
Check("gemini json base64 present", gj.Contains(Convert.ToBase64String(wav)[..40]));
Eq("json escape", Core.JsonEscape("a\"b\\c\nd"), "a\\\"b\\\\c\\nd");

// ---------- response parsing ----------
Eq("parse groq", Core.ParseGroq("{\"text\":\"আমি ভালো আছি।\"}"), "আমি ভালো আছি।");
Eq("parse groq empty", Core.ParseGroq("{}"), "");
Eq("parse gemini", Core.ParseGemini(
    "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"হ্যালো \"},{\"text\":\"সামি\"}]}}]}"),
    "হ্যালো সামি");
Eq("parse gemini none", Core.ParseGemini("{\"candidates\":[]}"), "");

// ---------- error mapping ----------
Check("401 bangla key msg", Core.MapHttpError(401, Provider.Groq).Contains("key"));
Check("429 bangla limit msg", Core.MapHttpError(429, Provider.Gemini).Contains("limit"));
Check("500 bangla server msg", Core.MapHttpError(500, Provider.Groq).Contains("server"));

// ---------- hotkey machine ----------
var hk = new HotkeyMachine();
Eq("RAlt down starts BN", hk.KeyDown(HotkeyMachine.VK_RMENU, false), HotkeyMachine.Action.StartBangla);
Eq("RAlt repeat ignored", hk.KeyDown(HotkeyMachine.VK_RMENU, false), HotkeyMachine.Action.None);
Eq("RAlt up stops", hk.KeyUp(HotkeyMachine.VK_RMENU, false), HotkeyMachine.Action.Stop);
Eq("RCtrl down starts EN", hk.KeyDown(HotkeyMachine.VK_RCONTROL, false), HotkeyMachine.Action.StartEnglish);
Eq("combo cancels", hk.KeyDown(0x43, false), HotkeyMachine.Action.Cancel); // C
Eq("cancelled release no stop", hk.KeyUp(HotkeyMachine.VK_RCONTROL, false), HotkeyMachine.Action.None);
Eq("injected ignored", hk.KeyDown(HotkeyMachine.VK_RMENU, true), HotkeyMachine.Action.None);
Eq("other key idle", hk.KeyDown(0x41, false), HotkeyMachine.Action.None);
hk.KeyDown(HotkeyMachine.VK_RMENU, false);
Eq("lang tracked", hk.CurrentLang, DictLang.Bangla);
hk.Reset();
Eq("reset release none", hk.KeyUp(HotkeyMachine.VK_RMENU, false), HotkeyMachine.Action.None);

// ---------- typing logic ----------
Check("restore when ours", TypingLogic.ShouldRestore("হ্যালো ", "হ্যালো "));
Check("no restore when changed", !TypingLogic.ShouldRestore("অন্য কিছু", "হ্যালো "));
Check("no restore when null", !TypingLogic.ShouldRestore(null, "হ্যালো "));
Eq("trailing space added", TypingLogic.PrepareForPaste("হ্যালো", true), "হ্যালো ");
Eq("trailing space not doubled", TypingLogic.PrepareForPaste("হ্যালো ", true), "হ্যালো ");
Eq("trailing space off", TypingLogic.PrepareForPaste("হ্যালো", false), "হ্যালো");

// ---------- mock-handler integration (no network) ----------
HttpClient ClientFor(HttpMessageHandler h) => new(h) { Timeout = TimeSpan.FromSeconds(10) };

// Groq happy path
{
    var stub = new StubHandler(_ => (200, "{\"text\":\"  আমি  ভালো আছি। \"}"));
    string text = await Core.TranscribeAsync(ClientFor(stub),
        new Settings { ApiKey = "gsk_xxxx" }, wav, DictLang.Bangla);
    Eq("mock groq transcript cleaned", text, "আমি ভালো আছি।");
    Eq("mock groq auth header", stub.LastAuth, "Bearer gsk_xxxx");
    Check("mock groq url", stub.LastUrl.Contains("api.groq.com"));
    Check("mock groq body has model+bn",
        stub.LastBody.Contains("whisper-large-v3") && stub.LastBody.Contains("\r\nbn\r\n"));
}
// Groq bad key
{
    var stub = new StubHandler(_ => (401, "{\"error\":\"bad key\"}"));
    try
    {
        await Core.TranscribeAsync(ClientFor(stub), new Settings { ApiKey = "gsk_bad" }, wav, DictLang.Bangla);
        Check("mock groq 401 throws", false);
    }
    catch (Core.TranscribeException ex) { Check("mock groq 401 bangla msg", ex.Message.Contains("key")); }
}
// Groq rate limit
{
    var stub = new StubHandler(_ => (429, "{}"));
    try
    {
        await Core.TranscribeAsync(ClientFor(stub), new Settings { ApiKey = "gsk_x" }, wav, DictLang.English);
        Check("mock groq 429 throws", false);
    }
    catch (Core.TranscribeException ex) { Check("mock groq 429 bangla msg", ex.Message.Contains("limit")); }
}
// Gemini happy path
{
    var stub = new StubHandler(_ =>
        (200, "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"হ্যালো সামি।\"}]}}]}"));
    string text = await Core.TranscribeAsync(ClientFor(stub),
        new Settings { ApiKey = "AIzaXXXX" }, wav, DictLang.Bangla);
    Eq("mock gemini transcript", text, "হ্যালো সামি।");
    Eq("mock gemini key header", stub.LastAuth, "AIzaXXXX");
    Check("mock gemini url model", stub.LastUrl.Contains("gemini-transcribe-1:generateContent"));
    Check("mock gemini body inlineData", stub.LastBody.Contains("inlineData"));
}
// Gemini 404 then fallback success
{
    var stub = new StubHandler(n => n == 1
        ? (404, "{\"error\":\"model not found\"}")
        : (200, "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"fallback কাজ করেছে\"}]}}]}"));
    string text = await Core.TranscribeAsync(ClientFor(stub),
        new Settings { ApiKey = "AIzaXXXX" }, wav, DictLang.Bangla);
    Eq("mock gemini 404 fallback", text, "fallback কাজ করেছে");
    Check("mock gemini fallback url", stub.LastUrl.Contains("gemini-3.5-transcribe"));
}
// No key / unknown key
try { await Core.TranscribeAsync(ClientFor(new ThrowHandler()), new Settings(), wav, DictLang.Bangla); Check("no key throws", false); }
catch (Core.TranscribeException ex) { Check("no key bangla msg", ex.Message.Contains("API key")); }
try { await Core.TranscribeAsync(ClientFor(new ThrowHandler()), new Settings { ApiKey = "junk" }, wav, DictLang.Bangla); Check("junk key throws", false); }
catch (Core.TranscribeException ex) { Check("junk key english msg", ex.Message.Contains("not recognised")); }
// Network failure
try { await Core.TranscribeAsync(ClientFor(new ThrowHandler()), new Settings { ApiKey = "gsk_x" }, wav, DictLang.Bangla); Check("network throws", false); }
catch (Core.TranscribeException ex) { Check("network english msg", ex.Message.Contains("internet")); }
// TestKey
{
    var stub = new StubHandler(_ => (200, "{\"data\":[]}"));
    string r = await Core.TestKeyAsync(ClientFor(stub), "gsk_ok");
    Check("testkey ok", r.Contains("Key works"));
    string r2 = await Core.TestKeyAsync(ClientFor(stub), "");
    Check("testkey empty", r2.Contains("Add a key"));
    var stub401 = new StubHandler(_ => (401, "{}"));
    string r3 = await Core.TestKeyAsync(ClientFor(stub401), "gsk_bad");
    Check("testkey bad key msg", r3.Contains("key"));
}


// ---------- v2: settings / hotkeys / history / mode ----------
var sv = new Settings
{
    BanglaKeyVk = 0xA4, EnglishKeyVk = 0xA2, ShowPill = false,
    StartWithWindows = true, SeenTrayNote = true, Mode = ProviderMode.Gemini,
    MicDeviceIndex = 2, GeminiApiKey = "AIzaPrimary", GroqApiKey = "gsk_backup",
};
var sv2 = Settings.Parse(sv.Serialize());
Eq("v2 bangla key roundtrip", sv2.BanglaKeyVk, 0xA4);
Eq("v2 english key roundtrip", sv2.EnglishKeyVk, 0xA2);
Eq("v2 show pill roundtrip", sv2.ShowPill, false);
Eq("v2 startup roundtrip", sv2.StartWithWindows, true);
Eq("v2 mode roundtrip", sv2.Mode, ProviderMode.Gemini);
Eq("v2 mic roundtrip", sv2.MicDeviceIndex, 2);
Eq("v2 gemini key roundtrip", sv2.GeminiApiKey, "AIzaPrimary");
Eq("v2 groq key roundtrip", sv2.GroqApiKey, "gsk_backup");
Eq("v2 legacy key migrates to groq", Settings.Parse("api_key=gsk_old\n").GroqApiKey, "gsk_old");
Eq("v2 legacy key migrates to gemini", Settings.Parse("api_key=AIzaOld\n").GeminiApiKey, "AIzaOld");
Eq("v2 same keys reset to defaults", Settings.Parse("bangla_key=165\nenglish_key=165\n").EnglishKeyVk, 0xA3);
Eq("v2 invalid key ignored", Settings.Parse("bangla_key=999\n").BanglaKeyVk, 0xA5);
Check("hotkey pair valid", HotkeyOptions.IsValidPair(0xA4, 0xA3));
Check("hotkey pair same invalid", !HotkeyOptions.IsValidPair(0xA5, 0xA5));
Eq("hotkey name", HotkeyOptions.NameOf(0xA3), "Right Ctrl");

var hk2 = new HotkeyMachine(0xA4, 0xA1); // Left Alt BN, Right Shift EN
Eq("custom BN key starts", hk2.KeyDown(0xA4, false), HotkeyMachine.Action.StartBangla);
Eq("custom BN key stops", hk2.KeyUp(0xA4, false), HotkeyMachine.Action.Stop);
Eq("custom EN key starts", hk2.KeyDown(0xA1, false), HotkeyMachine.Action.StartEnglish);
hk2.KeyUp(0xA1, false);
Eq("old default key now idle", hk2.KeyDown(0xA5, false), HotkeyMachine.Action.None);
Check("setkeys rejects same", !hk2.SetKeys(0xA5, 0xA5));
Check("is dictation key", hk2.IsDictationKey(0xA4) && !hk2.IsDictationKey(0xA5));

// history
var hist = new HistoryStore();
Check("history empty add rejected", !hist.Add("  ", DictLang.Bangla));
hist.Add("প্রথম লেখা।", DictLang.Bangla, DateTime.UtcNow.AddMinutes(-12));
hist.Add("Second line.", DictLang.English, DateTime.UtcNow.AddMinutes(-1), "Groq backup");
Eq("history count", hist.Count, 2);
Eq("history newest first", hist.Entries[0].Text, "Second line.");
Eq("history last text", hist.LastText, "Second line.");
Eq("history note kept", hist.Entries[0].Note, "Groq backup");
Eq("history text at", hist.TextAt(1), "প্রথম লেখা।");
Eq("history text at bad index", hist.TextAt(9), null);
var hist2 = HistoryStore.Parse(hist.Serialize());
Eq("history persist count", hist2.Count, 2);
Eq("history persist text", hist2.Entries[1].Text, "প্রথম লেখা।");
Eq("history corrupt parse empty", HistoryStore.Parse("{broken").Count, 0);
var histCap = new HistoryStore();
for (int i = 0; i < 105; i++) histCap.Add("line " + i, DictLang.English);
Eq("history capped at 100", histCap.Count, 100);
Eq("history cap keeps newest", histCap.LastText, "line 104");
hist.Clear();
Eq("history clear", hist.Count, 0);

// relative time / first word / tap toggle
var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
Eq("relative just now", Core.RelativeTime(now.AddSeconds(-10), now), "just now");
Eq("relative minutes", Core.RelativeTime(now.AddMinutes(-10), now), "10 min. ago");
Eq("relative hours", Core.RelativeTime(now.AddHours(-2), now), "2 hr. ago");
Eq("relative days", Core.RelativeTime(now.AddDays(-3), now), "3 days ago");
Eq("first word bangla", Core.FirstWord("ক্যামেরার সামনে কথা"), "ক্যামেরার");
Eq("first word single", Core.FirstWord("হ্যালো"), "হ্যালো");
Eq("first word empty", Core.FirstWord(""), "");
Check("tap silent toggles", Core.ShouldEnterToggleMode(150, true));
Check("tap with speech transcribes", !Core.ShouldEnterToggleMode(150, false));
Check("hold does not toggle", !Core.ShouldEnterToggleMode(900, true));

// provider resolve / offline honesty
Eq("resolve gemini primary", Core.ResolveProvider(
    new Settings { GeminiApiKey = "AIzaX", GroqApiKey = "gsk_y" }).provider, Provider.Gemini);
Eq("resolve groq when picked", Core.ResolveProvider(
    new Settings { Mode = ProviderMode.Groq, GeminiApiKey = "AIzaX", GroqApiKey = "gsk_y" }).provider,
    Provider.Groq);
Eq("resolve falls to saved other key", Core.ResolveProvider(
    new Settings { GroqApiKey = "gsk_only" }).provider, Provider.Groq);
Check("resolve no key bangla error", Core.ResolveProvider(new Settings()).errorBangla!.Contains("Gemini"));
Check("resolve offline honest error", Core.ResolveProvider(
    new Settings { Mode = ProviderMode.Offline, GeminiApiKey = "AIzaX" }).errorBangla!.Contains("Cloud"));

// usage counter
var usage = new UsageCounter();
usage.Increment(Provider.Gemini, "2026-12-24");
usage.Increment(Provider.Gemini, "2026-12-24");
usage.Increment(Provider.Groq, "2026-12-24");
Eq("usage gemini count", usage.ForDay("2026-12-24").gemini, 2);
Eq("usage groq count", usage.ForDay("2026-12-24").groq, 1);
Eq("usage other day zero", usage.ForDay("2026-12-25").gemini, 0);
var usage2 = UsageCounter.Parse(usage.Serialize());
Eq("usage persist gemini", usage2.ForDay("2026-12-24").gemini, 2);
usage2.Increment(Provider.Gemini, "2026-12-25");
Eq("usage resets next day", usage2.ForDay("2026-12-25").gemini, 1);
Eq("usage reset clears groq", usage2.ForDay("2026-12-25").groq, 0);

// fallback: Gemini 429 -> Groq backup
{
    var attempts = new List<Provider>();
    var stub = new StubHandler(n => n == 1
        ? (429, "{\"error\":\"quota\"}")
        : (200, "{\"text\":\"backup দিয়ে লেখা হয়েছে।\"}"));
    var res = await Core.TranscribeWithFallbackAsync(ClientFor(stub),
        new Settings { GeminiApiKey = "AIzaPrimary", GroqApiKey = "gsk_backup" },
        wav, DictLang.Bangla, onAttempt: attempts.Add);
    Eq("fallback gemini429 text", res.Text, "backup দিয়ে লেখা হয়েছে।");
    Eq("fallback gemini429 provider", res.ProviderUsed, Provider.Groq);
    Check("fallback gemini429 flagged", res.UsedBackup);
    Eq("fallback attempts counted", attempts.Count, 2);
    Check("fallback second call groq auth", stub.Auths[1] == "Bearer gsk_backup");
}
// fallback: Groq 429 -> Gemini backup
{
    var stub = new StubHandler(n => n == 1
        ? (429, "{}")
        : (200, "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"gemini backup\"}]}}]}"));
    var res = await Core.TranscribeWithFallbackAsync(ClientFor(stub),
        new Settings { Mode = ProviderMode.Groq, GeminiApiKey = "AIzaPrimary", GroqApiKey = "gsk_backup" },
        wav, DictLang.English);
    Eq("fallback groq429 provider", res.ProviderUsed, Provider.Gemini);
    Check("fallback groq429 flagged", res.UsedBackup);
}
// no backup key: 429 still errors in Bangla
{
    var stub = new StubHandler(_ => (429, "{}"));
    try
    {
        await Core.TranscribeWithFallbackAsync(ClientFor(stub),
            new Settings { GeminiApiKey = "AIzaOnly" }, wav, DictLang.Bangla);
        Check("no-backup 429 throws", false);
    }
    catch (Core.TranscribeException ex)
    {
        Check("no-backup 429 bangla limit", ex.Message.Contains("limit"));
        Eq("no-backup 429 status", ex.StatusCode, 429);
    }
}
// non-429 does not fall back
{
    var stub = new StubHandler(_ => (401, "{}"));
    try
    {
        await Core.TranscribeWithFallbackAsync(ClientFor(stub),
            new Settings { GeminiApiKey = "AIzaBad", GroqApiKey = "gsk_backup" },
            wav, DictLang.Bangla);
        Check("401 no fallback throws", false);
    }
    catch (Core.TranscribeException ex) { Eq("401 status kept", ex.StatusCode, 401); }
}

// floating bar: state, compact widths, centred default, clamping
{
    Eq("pill mode ready", PillLogic.ModeFor(false, false), PillMode.Ready);
    Eq("pill mode listening", PillLogic.ModeFor(true, false), PillMode.Listening);
    Eq("pill mode transcribing", PillLogic.ModeFor(false, true), PillMode.Transcribing);
    Eq("pill full window height", PillLogic.Height, 92);
    Eq("pill height with live card", PillLogic.HeightWithLive, 176);
    Check("pill ready compact", PillLogic.WidthFor(PillMode.Ready, "Right Alt ধরে বাংলায় বলো") <= 340);
    Check("pill transcribing smallest", PillLogic.WidthFor(PillMode.Transcribing, "Transcribing...") <= 300);
    Check("pill error capped", PillLogic.WidthFor(PillMode.Error, new string('x', 200)) <= 430);
    Check("pill done grows a little", PillLogic.WidthFor(PillMode.Done, "লেখা বসেছে (Groq backup ব্যবহার হয়েছে)")
        > PillLogic.WidthFor(PillMode.Done, "লেখা বসেছে"));
    var (dx, dy) = PillLogic.DefaultPosition(0, 0, 1920, 1040, 340);
    Eq("pill default centred x", dx, (1920 - 340) / 2);
    Eq("pill default above taskbar y", dy, 1040 - PillLogic.HeightWithLive - PillLogic.BottomMargin);
    // Position math across resolutions/DPI: popup bottom must stay
    // BottomMargin (DPI-scaled) above working-area bottom (= taskbar
    // top), with live card height, and rise start (+14) still clear.
    foreach (var (ww, wh, dpi) in new[] { (1920, 1040, 96), (1366, 728, 96),
             (1536, 816, 120), (1280, 680, 144), (2560, 1400, 96) })
    {
        int margin = (int)Math.Round(PillLogic.BottomMargin * dpi / 96.0);
        var (_, py) = PillLogic.DefaultPosition(0, 0, ww, wh, 488,
            PillLogic.Height, margin);
        Eq($"pill bottom margin {ww}x{wh}@{dpi}dpi",
           wh - (py + PillLogic.Height), margin);
        int liveTop = py + PillLogic.Height - PillLogic.HeightWithLive;
        Check($"pill live card on-screen {ww}x{wh}@{dpi}dpi", liveTop >= 0);
        Check($"pill rise start clears taskbar {ww}x{wh}@{dpi}dpi",
              py + 14 + PillLogic.Height <= wh);
    }
    var (cx, cy) = PillLogic.ClampPosition(-500, 5000, 0, 0, 1920, 1040, 340);
    Eq("pill clamp left", cx, 0);
    Eq("pill clamp bottom", cy, 1040 - PillLogic.HeightWithLive - PillLogic.BottomMargin);
    var (cx2, cy2) = PillLogic.ClampPosition(5000, -500, 0, 0, 1920, 1040, 340);
    Eq("pill clamp right", cx2, 1920 - 340);
    Eq("pill clamp top", cy2, 0);
}
// remembered bar position survives settings roundtrip; unset stays unset
{
    var st = new Settings { PillX = 790, PillY = 972 };
    var back = Settings.Parse(st.Serialize());
    Check("pill position roundtrip", back.HasPillPosition && back.PillX == 790 && back.PillY == 972);
    Check("pill position unset by default", !Settings.Parse(new Settings().Serialize()).HasPillPosition);
    Check("pill position junk rejected", !Settings.Parse("pill_x=999999\npill_y=abc\n").HasPillPosition);
}
// bar visibility: only while dictating by default, hides when done
{
    var auto = PillVisibility.OnlyWhileDictating;
    var always = PillVisibility.AlwaysVisible;
    // idle: hidden in auto mode, shown in always mode
    Eq("bar idle hidden auto", PillLogic.ShouldShow(auto, PillMode.Ready, false, false), false);
    Eq("bar idle shown always", PillLogic.ShouldShow(always, PillMode.Ready, false, false), true);
    // key press: listening/transcribing always appear, even after minus
    Eq("bar listening shows auto", PillLogic.ShouldShow(auto, PillMode.Listening, false, false), true);
    Eq("bar transcribing shows auto", PillLogic.ShouldShow(auto, PillMode.Transcribing, false, false), true);
    Eq("bar listening overrides minus", PillLogic.ShouldShow(auto, PillMode.Listening, false, true), true);
    Eq("bar transcribing overrides minus", PillLogic.ShouldShow(always, PillMode.Transcribing, false, true), true);
    // done/error: brief hold shows, minus dismisses
    Eq("bar done shows briefly", PillLogic.ShouldShow(auto, PillMode.Done, false, false), true);
    Eq("bar error shows briefly", PillLogic.ShouldShow(auto, PillMode.Error, false, false), true);
    Eq("bar done dismissed by minus", PillLogic.ShouldShow(auto, PillMode.Done, false, true), false);
    Eq("bar error dismissed by minus", PillLogic.ShouldShow(always, PillMode.Error, false, true), false);
    // manual tray show brings Ready up in auto mode; minus hides it again
    Eq("bar manual show auto", PillLogic.ShouldShow(auto, PillMode.Ready, true, false), true);
    Eq("bar manual show then minus", PillLogic.ShouldShow(auto, PillMode.Ready, true, true), false);
    Eq("bar always minus hides ready", PillLogic.ShouldShow(always, PillMode.Ready, false, true), false);
    // settings: default auto, roundtrip both ways, legacy flag no longer
    // forces always-visible (Sami asked for auto-hide as the new default)
    Eq("bar visibility default auto", new Settings().PillVisibility, auto);
    Eq("bar visibility always roundtrip",
        Settings.Parse(new Settings { PillVisibility = always }.Serialize()).PillVisibility, always);
    Eq("bar visibility auto roundtrip",
        Settings.Parse(new Settings { PillVisibility = auto }.Serialize()).PillVisibility, auto);
    Eq("bar legacy show_pill=1 becomes auto",
        Settings.Parse("show_pill=1\n").PillVisibility, auto);
    Eq("bar legacy show_pill=0 becomes auto",
        Settings.Parse("show_pill=0\n").PillVisibility, auto);
    Eq("bar visibility junk becomes auto",
        Settings.Parse("pill_visibility=banana\n").PillVisibility, auto);
    Eq("bar ShowPill mirrors always",
        new Settings { PillVisibility = always }.ShowPill, true);
    Eq("bar ShowPill mirrors auto",
        new Settings { PillVisibility = auto }.ShowPill, false);
}
// cancelling a transcription request surfaces as cancellation, not a fake result
{
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    try
    {
        await Core.TranscribeWithFallbackAsync(ClientFor(new CancelHandler()),
            new Settings { GeminiApiKey = "AIzaPrimary" }, wav, DictLang.Bangla, ct: cts.Token);
        Check("cancelled transcribe throws", false);
    }
    catch (OperationCanceledException) { Check("cancelled transcribe throws", true); }
    catch (Exception) { Check("cancelled transcribe throws", false); }
}


// matrix-pixel listening wave: level -> square-block column heights
{
    var quiet = MatrixWaveLogic.Heights(0, 0, 12, 7);
    Check("wave silence one row", quiet.All(h => h == 1));
    var loud = MatrixWaveLogic.Heights(1, 0, 12, 7);
    Check("wave loud within bounds", loud.All(h => h >= 1 && h <= 7));
    Check("wave loud centre tall", loud.Max() >= 6);
    Check("wave centre above edges", loud[5] >= loud[0] && loud[6] >= loud[^1]);
    var mid = MatrixWaveLogic.Heights(0.5, 1.3, 12, 7);
    var midLouder = MatrixWaveLogic.Heights(0.9, 1.3, 12, 7);
    Check("wave louder is taller", midLouder.Sum() > mid.Sum());
    Check("wave level clamped", MatrixWaveLogic.Heights(5, 0, 12, 7).All(h => h <= 7)
        && MatrixWaveLogic.Heights(-2, 0, 12, 7).All(h => h == 1));
    Check("wave home size", MatrixWaveLogic.Heights(0.8, 2.0, 48, 15).Length == 48);
    double sm = 0;
    for (int i = 0; i < 10; i++) sm = MatrixWaveLogic.Smooth(sm, 1);
    Check("wave smooth rises", sm > 0.9 && sm <= 1);
    double smDown = MatrixWaveLogic.Smooth(1, 0);
    Check("wave smooth release slower", smDown > 0.7 && smDown < 1);
    Eq("wave smooth clamps", MatrixWaveLogic.Smooth(0, 9) <= 1, true);
}


// v2.3 auto-start: ON by default, one-time migration of old settings,
// toggle-off stays off afterwards, flag roundtrip
{
    // fresh settings: auto-start on by default
    Eq("autostart default on", new Settings().StartWithWindows, true);
    Eq("autostart default flag unset", new Settings().StartupDefaultApplied, false);

    // old settings file (v2.2) with start_with_windows=0, no flag:
    // migration turns it ON exactly once and sets the flag
    var old0 = Settings.Parse("gemini_api_key=AIzaOld\nstart_with_windows=0\n");
    Eq("autostart old file parsed off", old0.StartWithWindows, false);
    Check("autostart migration runs once", old0.ApplyStartupDefaultMigration());
    Eq("autostart migration turns on", old0.StartWithWindows, true);
    Eq("autostart migration sets flag", old0.StartupDefaultApplied, true);
    Check("autostart migration does not rerun", !old0.ApplyStartupDefaultMigration());
    Eq("autostart migration keeps keys", old0.GeminiApiKey, "AIzaOld");

    // old settings file with start_with_windows missing entirely
    var oldMissing = Settings.Parse("mode=auto\n");
    // (field default is on, but the flag is unset until migration)
    Eq("autostart missing flag unset", oldMissing.StartupDefaultApplied, false);
    Check("autostart missing migration runs", oldMissing.ApplyStartupDefaultMigration());
    Eq("autostart missing migration on", oldMissing.StartWithWindows, true);
    Eq("autostart missing migration flag", oldMissing.StartupDefaultApplied, true);

    // old settings already on: migration keeps it on, sets flag
    var old1 = Settings.Parse("start_with_windows=1\n");
    Check("autostart old-on migration runs", old1.ApplyStartupDefaultMigration());
    Eq("autostart old-on stays on", old1.StartWithWindows, true);

    // after migration, user unchecks in Settings: off must persist
    // across serialize/parse (i.e. across launches and reboots)
    var toggledOff = Settings.Parse("start_with_windows=0\n");
    toggledOff.ApplyStartupDefaultMigration();       // first v2.3 launch: ON
    toggledOff.StartWithWindows = false;             // user unchecks
    toggledOff.StartupDefaultApplied = true;         // checkbox handler
    var reloaded = Settings.Parse(toggledOff.Serialize());
    Eq("autostart toggle-off persists", reloaded.StartWithWindows, false);
    Eq("autostart toggle-off flag persists", reloaded.StartupDefaultApplied, true);
    Check("autostart toggle-off no remigration", !reloaded.ApplyStartupDefaultMigration());
    Eq("autostart toggle-off still off", reloaded.StartWithWindows, false);
    var reloaded2 = Settings.Parse(reloaded.Serialize());
    Eq("autostart toggle-off persists twice", reloaded2.StartWithWindows, false);

    // serialize/parse roundtrip of the new flag, both ways
    var flagOn = Settings.Parse(new Settings
        { StartWithWindows = false, StartupDefaultApplied = true }.Serialize());
    Eq("autostart flag roundtrip on", flagOn.StartupDefaultApplied, true);
    Eq("autostart off roundtrip with flag", flagOn.StartWithWindows, false);
    var flagOff = Settings.Parse(new Settings
        { StartWithWindows = true, StartupDefaultApplied = false }.Serialize());
    Eq("autostart flag roundtrip off", flagOff.StartupDefaultApplied, false);
    Eq("autostart on roundtrip no flag", flagOff.StartWithWindows, true);
    Check("autostart serialized flag line",
        new Settings { StartupDefaultApplied = true }.Serialize()
            .Contains("startup_default_applied=1"));
    Check("autostart serialized on line",
        new Settings().Serialize().Contains("start_with_windows=1"));
    Eq("autostart junk flag value off",
        Settings.Parse("startup_default_applied=banana\n").StartupDefaultApplied, false);
}


// v2.4 live preview: default ON, roundtrip, chunk timing rules
{
    Eq("live preview default on", new Settings().LivePreview, true);
    Eq("live preview off roundtrip",
        Settings.Parse(new Settings { LivePreview = false }.Serialize()).LivePreview, false);
    Eq("live preview on roundtrip",
        Settings.Parse(new Settings { LivePreview = true }.Serialize()).LivePreview, true);
    Eq("live preview old file defaults on",
        Settings.Parse("mode=auto\n").LivePreview, true);
    int sr = Core.SampleRate;
    Check("live no send too short", !LivePreviewLogic.ShouldSend(0, sr, 10, sr));
    Check("live first chunk sends", LivePreviewLogic.ShouldSend(0, sr * 2, 0, sr));
    Check("live throttle 2.5s", !LivePreviewLogic.ShouldSend(sr * 2, sr * 4, 1.0, sr));
    Check("live sends after interval", LivePreviewLogic.ShouldSend(sr * 2, sr * 5, 2.6, sr));
    Check("live no growth no send", !LivePreviewLogic.ShouldSend(sr * 5, sr * 5, 10, sr));
    Check("live bad rate no send", !LivePreviewLogic.ShouldSend(0, 99999, 10, 0));
    Check("english error messages", Core.MapHttpError(401, Provider.Gemini).Contains("API key")
        && Core.MapHttpError(429, Provider.Groq).Contains("limit"));
}


// ---------- v2.5 startup smoke: no transparent-background controls ----------
// v2.4.2 crashed on Sami's laptop: "Control does not support transparent
// background colors" (TableLayoutPanel/FlowLayoutPanel with
// BackColor=Transparent). The WebView2 UI must never reintroduce a
// WinForms control with a transparent background.
{
    string srcDir = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "src"));
    if (!Directory.Exists(srcDir))
        srcDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src"));
    string[] csFiles = Directory.Exists(srcDir)
        ? Directory.GetFiles(srcDir, "*.cs") : Array.Empty<string>();
    Check("smoke: source files found", csFiles.Length >= 5, srcDir);
    foreach (string f in csFiles)
    {
        string code = File.ReadAllText(f);
        Check("smoke: no transparent BackColor in " + Path.GetFileName(f),
              !code.Contains("BackColor = Color.Transparent") &&
              !code.Contains("BackColor=Color.Transparent"));
    }
    Check("smoke: UiControls.cs removed (glitchy custom painting gone)",
          !File.Exists(Path.Combine(srcDir, "UiControls.cs")));
    foreach (string ui in new[] { "index.html", "style.css", "app.js" })
        Check("smoke: ui/" + ui + " exists",
              File.Exists(Path.Combine(srcDir, "ui", ui)));
    string bridge = File.ReadAllText(Path.Combine(srcDir, "WebBridge.cs"));
    Check("smoke: bridge never sends full key to JS",
          !bridge.Contains("geminiKey = _settings") && bridge.Contains("Masked("));
    Check("smoke: UI init failure falls back gracefully",
          bridge.Contains("ShowUiFallback") && bridge.Contains("WebView2 init failed"));
    Check("smoke: bundled fixed runtime preferred",
          bridge.Contains("WebView2Runtime") && bridge.Contains("msedgewebview2.exe"));
    // v2.5.1 liquid-glass footer: premultiplied alpha DIB (GetHbitmap
    // made the glass opaque = old dark pill), backdrop-blur capture,
    // no acrylic accent on the layered window, black text.
    string pill = File.ReadAllText(Path.Combine(srcDir, "PillForm.cs"));
    Check("glass: premultiplied DIB section used",
          pill.Contains("CreateDIBSection") && pill.Contains("PREMULTIPLIED"));
    Check("glass: GetHbitmap not called",
          !pill.Contains(".GetHbitmap("));
    Check("glass: backdrop blur capture present",
          pill.Contains("CaptureBackdrop") && pill.Contains("CopyFromScreen"));
    Check("glass: no acrylic accent on layered window",
          !pill.Contains("TryEnableAcrylic(Handle)"));
    Check("glass: fallback is low-alpha, never opaque fill",
          pill.Contains("FromArgb(72, 255, 255, 255)"));
    // v2.5.2 installer upgrade fix: close app + own WebView2 children
    // by install path, wait for DLL unlock, Bangla+English retry.
    string installerDir = Path.Combine(srcDir, "..", "installer");
    string nsi = File.ReadAllText(Path.Combine(installerDir, "shunelikhi.nsi"));
    string closePs = File.ReadAllText(Path.Combine(installerDir, "close-running.ps1"));
    Check("installer: version 2.5.2", nsi.Contains("\"2.5.2\""));
    Check("installer: closes running app before writing",
          nsi.Contains("Call CloseRunningApp") && nsi.Contains("close-running.ps1"));
    Check("installer: Bangla+English retry message",
          nsi.Contains("Tray") && nsi.Contains("Retry") && nsi.Contains("MB_RETRYCANCEL"));
    Check("installer: no blind taskkill left", !nsi.Contains("taskkill"));
    Check("installer: webview2 matched by runtime path only",
          closePs.Contains("WebView2Runtime") && closePs.Contains("Test-UnderPath"));
    Check("installer: graceful close before force",
          closePs.Contains("CloseMainWindow") && closePs.Contains("Stop-Process"));
    Check("installer: waits for dll unlock",
          closePs.Contains("ffmpeg.dll") && closePs.Contains("dxcompiler.dll"));
    Check("glass: live card placeholder shows at once",
          pill.Contains("Listening\\u2026") || pill.Contains("Listening\u2026"));
}

Console.WriteLine($"\nRESULT: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class StubHandler(Func<int, (int status, string body)> responder) : HttpMessageHandler
{
    public string LastBody = "";
    public string? LastAuth;
    public List<string?> Auths = new();
    public string LastUrl = "";
    private int _count;
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage req, CancellationToken ct)
    {
        LastUrl = req.RequestUri?.ToString() ?? "";
        LastAuth = req.Headers.Authorization?.ToString()
                   ?? (req.Headers.TryGetValues("x-goog-api-key", out var v) ? string.Join(",", v) : null);
        Auths.Add(LastAuth);
        LastBody = req.Content == null ? "" : await req.Content.ReadAsStringAsync(ct);
        var (status, body) = responder(++_count);
        return new HttpResponseMessage((HttpStatusCode)status)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
sealed class ThrowHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        => throw new HttpRequestException("simulated network failure");
}

sealed class CancelHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage req, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("unreachable");
    }
}
