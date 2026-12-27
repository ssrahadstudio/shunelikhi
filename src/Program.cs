namespace ShuneLikhi;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, "ShuneLikhi_SingleInstance", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("ShuneLikhi আগেই চলছে। নিচে ডানদিকে tray icon দেখো, " +
                            "অথবা Right Alt ধরে বাংলায় বলো।",
                "ShuneLikhi", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) =>
        {
            Log.Write("UI error: " + e.Exception);
            MessageBox.Show("একটা সমস্যা হয়েছে। ShuneLikhi আবার চালু করো।\n" +
                            "বিস্তারিত: %LOCALAPPDATA%\\ShuneLikhi\\shunelikhi.log",
                "ShuneLikhi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Write("Fatal: " + e.ExceptionObject);
        try
        {
            AppPaths.Ensure();
            var settings = SettingsStore.Load();
            // Auto-start is ON by default (v2.3). Sync the HKCU Run
            // entry to the setting on every launch, so it self-heals
            // if the exe moved or the entry was lost. "/tray" makes
            // the login start quiet: tray icon + hotkeys, no window.
            StartupManager.Set(settings.StartWithWindows);
            bool startHidden = args.Any(a => a is "/tray" or "--tray");
            Application.Run(new MainWindowForm(settings, startHidden));
        }
        catch (Exception ex)
        {
            Log.Write("Startup failed: " + ex);
            MessageBox.Show("ShuneLikhi চালু হতে পারেনি।\n" + ex.Message,
                "ShuneLikhi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
