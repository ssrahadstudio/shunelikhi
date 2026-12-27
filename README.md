# ShuneLikhi (শুনে লিখি)

Free Bangla & English voice typing for Windows — hold a key, speak, let go,
and the text appears at your cursor in any app. Uses your own free API key,
so there is no account, no subscription, and no big model download.

![ShuneLikhi home](preview-home.png)
![ShuneLikhi settings](preview-settings.png)
![ShuneLikhi bottom bar](preview-pill.png)

## How it works

1. **Hold** `Right Alt` and speak Bangla — or **tap once** to start and tap
   again to stop.
2. **Hold** `Right Ctrl` and speak English.
3. Let go — the words are typed where your cursor is (Notepad, browser,
   Premiere Pro, anywhere).

The home screen shows your last dictation as a huge matrix word, the full
sentence below it, your hold-keys, the mode, a local daily counter, and
your earlier dictations (click the copy button on any row). While you
speak, both the home matrix area and the compact bottom bar show a
matrix-pixel wave — columns of square blocks that rise and fall with
your voice. The small dark bar sits centred just above the taskbar
(drag it anywhere; it remembers where you put it), shows
"Transcribing..." with an X to cancel while it writes, and never steals
focus from the app you are typing in. By default the bar is **hidden
while you are not dictating**: it appears when you press the key,
stays while it listens and writes, shows "লেখা বসেছে" briefly, then
hides itself again. Settings → General → Floating bar can switch it
to **Always visible** instead. Closing the window keeps
ShuneLikhi running in the tray.

**Auto-start (v2.3):** ShuneLikhi starts by itself in the tray every
time you turn on your laptop and log in — you never have to open it
by hand. It starts quietly (no window pops open) and the hold-keys
work right away. To turn this off: Settings → General → untick
**Open at login (auto-start)**; it then stays off.

## Download

- **Normal users: `ShuneLikhi-Setup.exe`** — the installer. It installs
  for your user account only (no admin needed) into
  `%LOCALAPPDATA%\Programs\ShuneLikhi`, adds Start Menu and (optional)
  Desktop shortcuts, registers a proper uninstaller in Windows
  Settings → Apps, turns on auto-start at login, and offers to
  launch ShuneLikhi at the end.
  Upgrading with a newer Setup keeps your settings, API keys and
  history (they live in `%LOCALAPPDATA%\ShuneLikhi`).
- **Portable: `ShuneLikhi.exe`** — a single self-contained file, no
  install. Same app, same settings folder.

Neither file is code-signed yet, so Windows SmartScreen may warn:
**More info → Run anyway**.

To uninstall: Windows Settings → Apps → ShuneLikhi → Uninstall
(or Start Menu → ShuneLikhi → Uninstall ShuneLikhi). The uninstaller
asks whether to keep your settings, API keys and history — keeping
them is the default.

## Setup (about 2 minutes)

1. Download `ShuneLikhi-Setup.exe`, double-click it, then
   **Next → Install → Finish** (leave "Launch ShuneLikhi now" ticked).
   SmartScreen may warn because the app is not code-signed yet:
   **More info → Run anyway**.
   (Portable users: just double-click `ShuneLikhi.exe` instead.)
2. Settings opens. Click **Get a free key** next to *Gemini API key*,
   sign in with Google at AI Studio, create a key, paste it in, press
   **Save**, then **Test key** (you should see "Key কাজ করছে").
3. Optional but recommended: also paste a free **Groq API key**
   (console.groq.com/keys) in *Groq API key (optional backup)*.
4. Open Notepad, click inside, hold `Right Alt`, say
   "আমি ভালো আছি, তুমি কেমন আছো?" and let go.

## Cloud mode, free limits, backup

ShuneLikhi runs in **Cloud mode only** — there is no offline model to
download. Your voice goes from your PC straight to the provider you chose,
with your own key. Keys are stored encrypted (Windows DPAPI) on your PC
only, and are never logged.

Approximate free tiers (December 2026, providers can change these):

| Provider | Free tier | Role in ShuneLikhi |
|---|---|---|
| Gemini (`gemini-transcribe-1`) | ~30/min, ~300/day | Primary |
| Groq Whisper Large v3 | ~10/min, ~100/day, 2 h audio/day | Optional backup |

If both keys are saved and the primary provider returns a quota error
(429), ShuneLikhi automatically retries the same recording once with the
backup and notes it in the bottom bar and history — roughly **400 free
dictations a day** in total.

The sidebar counter (`Today: 12 / ~300 Gemini · 0 / ~100 Groq`) is counted
locally by the app as an estimate; it is not Google's or Groq's official
remaining quota.

## Settings

- **Shortcut** — click a key chip and press a new key (Alt / Ctrl / Shift,
  left or right); Reset restores Right Alt / Right Ctrl.
- **Listening** — Offline | Cloud toggle (Cloud is how this app runs;
  Offline explains that no model download is needed), Gemini key, optional
  Groq backup key, microphone selection + test.
- **General** — Open at login (auto-start, on by default), floating
  bar (only while dictating /
  always visible), open log, copy last
  dictation.

History (text only, never audio) is kept locally, newest first, up to 100
entries, and can be cleared from the EARLIER panel.

## Privacy

- No ShuneLikhi server. Audio goes only to Gemini/Groq with your key.
- Keys stay on your PC, DPAPI-encrypted, masked in the UI, never logged.
- The keyboard hook only watches for your two hold-keys; it does not record
  what you type. Pressing another key while holding cancels dictation, so
  shortcuts like Ctrl+C keep working.
- Log file: `%LOCALAPPDATA%\ShuneLikhi\shunelikhi.log` (no keys, no audio).

## Build from source

Requires the .NET 8 SDK.

```powershell
dotnet publish src/ShuneLikhi.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish
dotnet run --project tests/Tests.csproj -c Release
```

The published `ShuneLikhi.exe` is a single self-contained file — end users
need no Python, terminal, or runtime install.

Build the installer (requires [NSIS](https://nsis.sourceforge.io/),
after publishing as above so `publish/ShuneLikhi.exe` exists):

```powershell
makensis installer/shunelikhi.nsi
```

That produces `ShuneLikhi-Setup.exe` next to the repo folder.

## বাংলা সংক্ষেপ

**শুনে লিখি** — key ধরে বাংলায় বলো, ছেড়ে দিলেই লেখা cursor-এ বসবে।
Right Alt = বাংলা, Right Ctrl = English। একবার tap করে বলতে থাকা যায়,
আবার tap করলে থামে। অ্যাপটা Cloud mode-এ চলে: নিজের free Gemini key
বসালেই হবে, কোনো model download লাগবে না। চাইলে Groq key-ও backup হিসেবে
বসানো যায় — Gemini-র দিনের limit শেষ হলে নিজে থেকেই Groq চলবে।
Key শুধু তোমার PC-তেই encrypted থাকে। ল্যাপটপ অন করে login করলেই
ShuneLikhi নিজে থেকে tray-তে চালু হয়ে যাবে — হাতে খুলতে হবে না।
বন্ধ করতে চাইলে Settings → General → **Open at login (auto-start)**
untick করলেই হবে।

## License

MIT — see [LICENSE](LICENSE). Made by Sami.

## What's new in v2.4.0

- **New look (Mix C):** Home and Settings use Sami's lavender + peach +
  sunset palette, raised 3D cards that lift on hover, and 3D buttons
  that rise up when you hover them and sink when pressed. UI text is
  fully English; your dictated Bangla text stays Bangla.
- **Fonts embedded:** Fjalla One (headers, numbers, buttons), Lobster
  Two (subheaders/accents) and Galada (Bangla text) are built into the
  app — nothing to install. All three are SIL Open Font License 1.1
  fonts from Google Fonts.
- **Liquid-glass popup:** the bottom bar is now transparent liquid
  glass with black text, a glass orb, Bengali/English pill, black
  sound-wave bars, Listening/Writing/Done states and a timer. It uses
  Windows acrylic blur behind the glass when available; if acrylic is
  not available it falls back to translucent white glass.
- **Live preview:** while you speak, a glass card above the popup
  shows your words as they come. It is ON by default and can be turned
  off in Settings → General → Live preview.

### Live preview and free quota — please read

Live preview sends a partial copy of your speech for transcription at
most every ~2.5 seconds while you talk, so a long dictation uses
several requests instead of one. With Gemini's free tier (~300
requests/day) that means fewer total dictations per day if you talk
for long stretches. Short dictations (under ~2 seconds) use no extra
request. If you hit the limit often, turn Live preview off in
Settings → General — dictation itself works exactly the same, the
text just appears after you let go of the key, like before. The final
transcription is always the full recording, never the preview text.

## বাংলা সারসংক্ষেপ

ShuneLikhi (শুনে লিখি) — Windows-এর জন্য ফ্রি বাংলা ও English voice
typing। Right Alt ধরে বাংলায় বলো, Right Ctrl ধরে English-এ বলো,
ছেড়ে দিলেই লেখা cursor-এ বসে যাবে। নিজের ফ্রি Gemini API key
(দিনে প্রায় ৩০০ বার) আর চাইলে Groq backup key (দিনে প্রায় ১০০ বার)
লাগবে — key শুধু তোমার PC-তেই encrypted থাকে। v2.4-এ নতুন Mix C
রং, 3D button, transparent liquid-glass popup আর live preview এসেছে।
Live preview চালু থাকলে কথা বলার সময়ই লেখা দেখা যাবে, তবে এতে
free quota একটু বেশি খরচ হয় — Settings → General থেকে বন্ধ করা যায়।

Made by Sami · SS Rahad Studio
