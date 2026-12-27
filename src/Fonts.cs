using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ShuneLikhi;

/// Sami's three sidebar fonts, embedded in the exe (OFL licensed,
/// see README) so the app looks right without installing anything:
/// Fjalla One (English headers/numbers/buttons/labels),
/// Lobster Two (English subheaders/accents), Galada (Bangla text).
public static class AppFonts
{
    private static readonly PrivateFontCollection Collection = Load();
    private static readonly FontFamily? Fjalla = Find("Fjalla One");
    private static readonly FontFamily? Lobster = Find("Lobster Two");
    private static readonly FontFamily? GaladaFam = Find("Galada");

    private static PrivateFontCollection Load()
    {
        var col = new PrivateFontCollection();
        var asm = Assembly.GetExecutingAssembly();
        foreach (string name in asm.GetManifestResourceNames())
        {
            if (!name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var stream = asm.GetManifestResourceStream(name);
                if (stream == null) continue;
                byte[] data = new byte[stream.Length];
                stream.ReadExactly(data);
                IntPtr ptr = Marshal.AllocCoTaskMem(data.Length);
                Marshal.Copy(data, 0, ptr, data.Length);
                col.AddMemoryFont(ptr, data.Length);
                // Intentionally not freed: GDI+ needs the memory for
                // the lifetime of the process (three small fonts).
            }
            catch { /* fall back to system fonts below */ }
        }
        return col;
    }

    private static FontFamily? Find(string name) =>
        Collection.Families.FirstOrDefault(f =>
            string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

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
