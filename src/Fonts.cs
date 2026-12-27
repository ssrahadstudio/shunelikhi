using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ShuneLikhi;

/// Sami's three sidebar fonts, embedded in the exe (OFL licensed,
/// see README) so the app looks right without installing anything:
/// Fjalla One (English headers/numbers/buttons/labels),
/// Lobster Two (English subheaders/accents), Galada (Bangla text).
///
/// v2.4.1: the v2.4.0 build loaded these with
/// PrivateFontCollection.AddMemoryFont, which silently failed on
/// Sami's laptop (UI fell back to Segoe UI). Now the embedded TTFs
/// are extracted once to %LOCALAPPDATA%\ShuneLikhi\fonts and loaded
/// with AddFontFile + AddFontMemResourceEx, and every step is
/// written to the log so a fallback is visible, never silent.
public static class AppFonts
{
    private static readonly PrivateFontCollection Collection = Load();
    private static readonly FontFamily? Fjalla = Find("Fjalla One");
    private static readonly FontFamily? Lobster = Find("Lobster Two");
    private static readonly FontFamily? GaladaFam = Find("Galada");

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr AddFontMemResourceEx(
        IntPtr pbFont, uint cbFont, IntPtr pdv, out uint pcFonts);

    private static PrivateFontCollection Load()
    {
        var col = new PrivateFontCollection();
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string[] resources = asm.GetManifestResourceNames()
                .Where(n => n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Log.Write("Fonts: embedded resources = [" +
                      string.Join(", ", resources) + "]");
            string dir = Path.Combine(AppPaths.Dir, "fonts");
            Directory.CreateDirectory(dir);
            foreach (string name in resources)
            {
                try
                {
                    using var stream = asm.GetManifestResourceStream(name);
                    if (stream == null)
                    {
                        Log.Write("Fonts: resource stream null for " + name);
                        continue;
                    }
                    byte[] data = new byte[stream.Length];
                    stream.ReadExactly(data);
                    // Resource names look like
                    // "ShuneLikhi.fonts.FjallaOne.ttf".
                    string file = name.Split('.') is { Length: >= 2 } parts
                        ? parts[^2] + ".ttf" : "font.ttf";
                    string path = Path.Combine(dir, file);
                    if (!File.Exists(path) ||
                        new FileInfo(path).Length != data.Length)
                        File.WriteAllBytes(path, data);
                    col.AddFontFile(path);
                    // Also register with GDI so plain GDI text paths
                    // (labels, buttons) resolve the family too.
                    IntPtr ptr = Marshal.AllocCoTaskMem(data.Length);
                    Marshal.Copy(data, 0, ptr, data.Length);
                    AddFontMemResourceEx(ptr, (uint)data.Length,
                        IntPtr.Zero, out uint added);
                    Log.Write($"Fonts: loaded {file} ({data.Length} bytes, " +
                              $"GDI registered={added})");
                    // Memory intentionally not freed: GDI+ needs it
                    // for the lifetime of the process.
                }
                catch (Exception ex)
                {
                    Log.Write("Fonts: FAILED " + name + " — " + ex.Message);
                }
            }
            Log.Write("Fonts: families available = [" +
                      string.Join(", ", col.Families.Select(f => f.Name)) + "]");
        }
        catch (Exception ex)
        {
            Log.Write("Fonts: load failed entirely — " + ex.Message);
        }
        return col;
    }

    private static FontFamily? Find(string name)
    {
        var fam = Collection.Families.FirstOrDefault(f =>
            string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        if (fam == null)
            Log.Write("Fonts: WARNING family '" + name +
                      "' not found — falling back to Segoe UI");
        return fam;
    }

    public static Font Header(float size) =>
        Fjalla != null ? new Font(Fjalla, size, FontStyle.Regular)
                       : new Font("Segoe UI", size, FontStyle.Bold);

    public static Font Accent(float size) =>
        Lobster != null ? new Font(Lobster, size, FontStyle.Regular)
                        : new Font("Segoe UI", size, FontStyle.Italic);

    public static Font Bangla(float size) =>
        GaladaFam != null ? new Font(GaladaFam, size, FontStyle.Regular)
                          : new Font("Segoe UI", size, FontStyle.Regular);
}
