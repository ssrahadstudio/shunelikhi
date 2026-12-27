using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ShuneLikhi;

/// Floating liquid-glass footer popup (approved preview, v2.5.1):
/// full transparent Apple-style glass pill above the taskbar, slight
/// black tint only, black text, real Gaussian-style blur of what is
/// behind it, glass orb, Bengali/English chip, black wave bars,
/// timer, live-preview glass card above. Never steals focus
/// (WS_EX_NOACTIVATE).
///
/// Why v2.5.0 still looked like the old dark pill on Sami's laptop:
/// the layered window was fed via Bitmap.GetHbitmap, which does not
/// deliver premultiplied per-pixel alpha to UpdateLayeredWindow, so
/// the low-alpha white/black glass gradient rendered essentially
/// OPAQUE (white top, near-black bottom). The acrylic accent policy
/// also conflicted with the per-pixel-alpha layered window and
/// painted the whole rectangle. Fix: premultiplied-alpha DIB section
/// (CreateDIBSection) + backdrop capture blurred in-memory (captured
/// before showing, never saved) drawn inside the glass shape; if
/// capture fails, genuine low-alpha transparent glass. No acrylic
/// accent, no opaque fallback, ever.
public sealed class PillForm : Form
{
    public event Action? MicClicked;
    public event Action? GearClicked;
    public event Action? HideClicked;
    public event Action? CancelClicked;
    public event Action<Point>? PositionChanged;
    public Func<float> LevelProvider = () => 0f;

    private string _status = "";
    private PillMode _mode = PillMode.Ready;
    private DictLang _lang = DictLang.Bangla;
    private Point _dragOffset;
    private bool _dragging;
    private Point _hover = new(-1, -1);
    private double _smoothLevel;
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 40 };
    private readonly System.Windows.Forms.Timer _rise = new() { Interval = 15 };
    private int _riseTargetTop;
    private bool _rising;
    private Bitmap? _cached;
    private Bitmap? _backdrop;          // blurred capture of what is behind
    private Rectangle _backdropRect;    // screen rect _backdrop covers
    private bool _glassLogged;
    private byte _fadeAlpha = 255;
    private const int Pad = 14;         // shadow margin around the glass

    private const int Radius = 32;
    private string _liveText = "";
    private DateTime _listenStartedUtc;
    public bool AcrylicEnabled { get; private set; }

    /// Live-preview words shown in the glass card above the bar
    /// while listening (empty = card hidden, bar only).
    public void SetLiveText(string text)
    {
        if (_liveText == text) return;
        _liveText = text ?? "";
        ResizeForContent();
        Invalidate();
    }
    public int BarHeight => 64;
    private const int LiveMaxHeight = 74;
    public int LiveHeight => _mode == PillMode.Listening && _liveText.Length > 0 ? LiveMaxHeight : 0;
    private void ResizeForContent()
    {
        int h = BarHeight + LiveHeight + (LiveHeight > 0 ? 10 : 0) + Pad * 2;
        if (h == Height) return;
        int bottom = Bottom;
        Height = h;
        Top = bottom - h;
        ApplyRegion();
    }

    public PillForm()
    {
        Text = "ShuneLikhi";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(460 + Pad * 2, 64 + Pad * 2);
        BackColor = Color.FromArgb(245, 243, 255); // layered window paints per-pixel alpha; opaque base avoids transparent-background crash
        DoubleBuffered = true;
        PlaceDefault();
        ApplyRegion();
        _anim.Tick += (_, _) =>
        {
            if (_mode is PillMode.Listening or PillMode.Transcribing) Invalidate();
        };
        _anim.Start();
        _rise.Tick += (_, _) =>
        {
            int remaining = Top - _riseTargetTop;
            Top -= Math.Max(1, remaining / 3);   // ease-out rise from below
            _fadeAlpha = (byte)Math.Min(255, _fadeAlpha + 45);
            RenderLayered(repaint: false);
            if (Top <= _riseTargetTop)
            {
                Top = _riseTargetTop;
                _fadeAlpha = 255;
                _rising = false;
                _rise.Stop();
                RenderLayered(repaint: false);
            }
        };
        VisibleChanged += (_, _) =>
        {
            if (!Visible && _rising)
            {
                // Hidden mid-rise: put the bar back at its real spot so
                // the next appearance (and the saved position) is right.
                _rise.Stop();
                _rising = false;
                _fadeAlpha = 255;
                Top = _riseTargetTop;
            }
        };
    }

    /// Appear with a small rise from below (lightweight, ~60 ms).
    /// No-op if already visible, so rapid dictations keep it up.
    public void ShowWithRise()
    {
        if (Visible) { TopMost = true; return; }
        CaptureBackdrop();   // before visible, so the pill is not in it
        _riseTargetTop = Top;
        Top = _riseTargetTop + 14;
        _fadeAlpha = 40;
        _rising = true;
        Show();
        TopMost = true;
        _rise.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // No acrylic accent policy: it conflicts with the per-pixel
        // alpha layered window (paints the whole rectangle). Blur
        // comes from the in-memory backdrop capture instead.
        AcrylicEnabled = false;
    }

    // Per-pixel alpha rendering: the glass is genuinely transparent
    // (alpha ~70 white, slight black tint), text stays solid black.
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
        ref Point pptDst, ref Size psize, IntPtr hdcSrc, ref Point pptSrc,
        int crKey, ref BlendFunction pblend, int dwFlags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo bmi,
        uint usage, out IntPtr bits, IntPtr section, uint offset);
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size; public int Width; public int Height;
        public ushort Planes; public ushort BitCount; public uint Compression;
        public uint SizeImage; public int XPels; public int YPels;
        public uint ClrUsed; public uint ClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { public BitmapInfoHeader Header; public uint Colors; }

    /// Capture what is behind the popup (max size, bottom-centred so
    /// the live card area is included) and blur it in memory only.
    /// Never saved to disk, never logged.
    private void CaptureBackdrop()
    {
        try
        {
            int w = Math.Max(Width, 680);
            int h = BarHeight + LiveMaxHeight + 10 + Pad * 2;
            int cx = Left + Width / 2;
            var rect = new Rectangle(cx - w / 2, Bottom - h, w, h);
            using var shot = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(shot))
                g.CopyFromScreen(rect.Location, Point.Empty, rect.Size);
            // Gaussian-style blur: shrink hard, grow back smooth.
            int sw = Math.Max(8, w / 9), sh = Math.Max(8, h / 9);
            using var small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(shot, 0, 0, sw, sh);
            }
            var blurred = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(blurred))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(small, new Rectangle(0, 0, w, h),
                    new RectangleF(0.5f, 0.5f, sw - 1, sh - 1), GraphicsUnit.Pixel);
            }
            _backdrop?.Dispose();
            _backdrop = blurred;
            _backdropRect = rect;
            if (!_glassLogged)
            { Log.Write("Popup glass: backdrop-blur capture (liquid glass)"); _glassLogged = true; }
        }
        catch (Exception ex)
        {
            _backdrop?.Dispose(); _backdrop = null;
            if (!_glassLogged)
            { Log.Write("Popup glass: transparent fallback (capture failed: " + ex.GetType().Name + ")"); _glassLogged = true; }
        }
        _cached?.Dispose(); _cached = null;
    }

    private void RenderLayered(bool repaint = true)
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        if (repaint || _cached == null || _cached.Width != Width || _cached.Height != Height)
        {
            _cached?.Dispose();
            _cached = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(_cached);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            g.Clear(Color.Transparent);
            PaintGlass(g);
        }
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        var bmi = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = Width, Height = -Height, // top-down
                Planes = 1, BitCount = 32, Compression = 0, // BI_RGB
            }
        };
        IntPtr hBitmap = CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
        { DeleteDC(memDc); ReleaseDC(IntPtr.Zero, screenDc); return; }
        // Copy pixels PREMULTIPLIED by alpha — UpdateLayeredWindow
        // with AC_SRC_ALPHA requires this; GetHbitmap did not do it,
        // which is why the glass rendered opaque in v2.5.0.
        var data = _cached.LockBits(new Rectangle(0, 0, Width, Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            var row = new byte[stride];
            for (int y = 0; y < Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, Width * 4);
                for (int x = 0; x < Width; x++)
                {
                    int i = x * 4;
                    int a = row[i + 3];
                    if (a == 0) { row[i] = row[i + 1] = row[i + 2] = 0; }
                    else if (a != 255)
                    {
                        row[i]     = (byte)(row[i]     * a / 255);
                        row[i + 1] = (byte)(row[i + 1] * a / 255);
                        row[i + 2] = (byte)(row[i + 2] * a / 255);
                    }
                }
                Marshal.Copy(row, 0, bits + y * Width * 4, Width * 4);
            }
        }
        finally { _cached.UnlockBits(data); }
        IntPtr old = SelectObject(memDc, hBitmap);
        var size = new Size(Width, Height);
        var src = new Point(0, 0);
        var dst = new Point(Left, Top);
        var blend = new BlendFunction
        { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = _fadeAlpha, AlphaFormat = 1 };
        UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
        SelectObject(memDc, old);
        DeleteObject(hBitmap);
        DeleteDC(memDc);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    protected override void OnPaint(PaintEventArgs e) => RenderLayered();
    protected override void OnMove(EventArgs e) { base.OnMove(e); if (Visible) RenderLayered(repaint: false); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); ApplyRegion(); if (Visible) RenderLayered(); }


    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000  // WS_EX_NOACTIVATE
                        | 0x00000080  // WS_EX_TOOLWINDOW
                        | 0x00080000; // WS_EX_LAYERED (true glass alpha)
            return cp;
        }
    }

    private Rectangle WorkArea =>
        Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2)).WorkingArea;

    /// Bottom gap above taskbar, scaled for display DPI.
    private int ScaledBottomMargin =>
        (int)Math.Round(PillLogic.BottomMargin * DeviceDpi / 96.0);

    private void PlaceDefault()
    {
        // WorkingArea already excludes the taskbar. Anchor by the
        // window BOTTOM with a clear margin; the live card grows
        // upward from that bottom, so popup + card stay fully visible.
        var wa = Screen.PrimaryScreen!.WorkingArea;
        var (x, y) = PillLogic.DefaultPosition(wa.X, wa.Y, wa.Width, wa.Height,
            Width, Height, ScaledBottomMargin);
        Location = new Point(x, y);
    }

    /// Restore a remembered position (clamped on-screen), or stay centred.
    public void RestorePosition(int x, int y)
    {
        var wa = Screen.FromPoint(new Point(x, y)).WorkingArea;
        var (cx, cy) = PillLogic.ClampPosition(x, y, wa.X, wa.Y, wa.Width, wa.Height,
            Width, Height, ScaledBottomMargin);
        Location = new Point(cx, cy);
    }

    private void ApplyRegion()
    {
        // v2.4.2: NO window Region. Per-pixel alpha already defines
        // the rounded glass shape; the old Region clip caused hard
        // edges and light fringe rectangles around the footer.
        Region = null;
        _cached?.Dispose(); _cached = null;
    }

    public void SetState(string status, PillMode mode, DictLang lang)
    {
        _status = status;
        if (mode == PillMode.Listening && _mode != PillMode.Listening)
            _listenStartedUtc = DateTime.UtcNow;
        if (mode != PillMode.Listening) _liveText = "";
        _mode = mode;
        _lang = lang;
        ResizeForContent();
        int newWidth = Math.Max(460, PillLogic.WidthFor(mode, status) + 110) + Pad * 2;
        if (newWidth != Width)
        {
            // Keep the bar anchored by its centre + bottom edge so it
            // grows/shrinks in place instead of jumping sideways.
            int centreX = Left + Width / 2;
            int bottom = Bottom;
            Width = newWidth;
            var wa = WorkArea;
            var (x, y) = PillLogic.ClampPosition(
                centreX - Width / 2, bottom - Height,
                wa.X, wa.Y, wa.Width, wa.Height, Width,
                Height, ScaledBottomMargin);
            Location = new Point(x, y);
            ApplyRegion();
        }
        Invalidate();
    }

    // ---- hit areas (right-hand buttons depend on state) ----
    private Rectangle MicRect => new(Pad + 10, BarTop + BarHeight / 2 - 19, 38, 38);
    private bool ShowGearHide => _mode is PillMode.Ready or PillMode.Done or PillMode.Error;
    private Rectangle GearRect => new(Width - Pad - 84, BarTop + BarHeight / 2 - 17, 34, 34);
    private Rectangle HideRect => new(Width - Pad - 44, BarTop + BarHeight / 2 - 17, 34, 34);
    private Rectangle CancelRect => new(Width - Pad - 44, BarTop + BarHeight / 2 - 17, 34, 34);

    private int BarTop => Height - Pad - BarHeight;

    private void PaintGlass(Graphics g)
    {
        // Live preview glass card above the bar.
        if (LiveHeight > 0)
        {
            var card = new Rectangle(Pad, Pad - 6, Width - Pad * 2, LiveHeight);
            DrawGlassSurface(g, card, 20);
            using var tagF = AppFonts.Header(10f);
            using var tagB = new SolidBrush(Color.FromArgb(255, 63, 63, 70));
            g.DrawString("LIVE PREVIEW", tagF, tagB, card.X + 16, card.Y + 8);
            bool placeholder = _liveText == "\u2026";
            using var liveF = _lang == DictLang.Bangla && !placeholder ? AppFonts.Bangla(17f) : AppFonts.Header(15f);
            using var liveB = new SolidBrush(placeholder
                ? Color.FromArgb(255, 113, 113, 122) : Color.FromArgb(255, 17, 17, 17));
            var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(placeholder ? "Listening\u2026" : _liveText, liveF, liveB,
                new RectangleF(card.X + 16, card.Y + 28, card.Width - 32, card.Height - 32), sf);
        }
        // Main liquid-glass bar.
        DrawGlassSurface(g, new Rectangle(Pad, BarTop, Width - Pad * 2, BarHeight), Radius);

        int textX;
        switch (_mode)
        {
            case PillMode.Listening:
                DrawMicButton(g, recording: true);
                textX = DrawChip(g, Pad + 58) + 8;
                textX = DrawWaveform(g, textX) + 8;
                DrawStatusText(g, textX, Width - Pad - textX - 64, Color.FromArgb(255, 17, 17, 17));
                DrawTimer(g);
                break;

            case PillMode.Transcribing:
                textX = DrawDots(g, Pad + 16) + 10;
                DrawStatusText(g, textX, Width - Pad - textX - 48, Color.FromArgb(255, 63, 63, 70), centre: true);
                DrawIconButton(g, CancelRect, DrawCross);
                break;

            case PillMode.Done:
                DrawCheckCircle(g, MicRect);
                DrawStatusText(g, Pad + 58, Width - Pad * 2 - 58 - 92, Color.FromArgb(255, 17, 17, 17));
                DrawIconButton(g, GearRect, DrawGear);
                DrawIconButton(g, HideRect, DrawMinus);
                break;

            case PillMode.Error:
                DrawMicButton(g, recording: false);
                DrawStatusText(g, Pad + 58, Width - Pad * 2 - 58 - 92, Color.FromArgb(255, 153, 27, 27));
                DrawIconButton(g, GearRect, DrawGear);
                DrawIconButton(g, HideRect, DrawMinus);
                break;

            default: // Ready
                DrawMicButton(g, recording: false);
                DrawStatusText(g, Pad + 58, Width - Pad * 2 - 58 - 92, Color.FromArgb(255, 17, 17, 17));
                DrawIconButton(g, GearRect, DrawGear);
                DrawIconButton(g, HideRect, DrawMinus);
                break;
        }
    }

    private void DrawGlassSurface(Graphics g, Rectangle rect, int radius)
    {
        // Soft shadow in the Pad margin (liquid glass floats).
        for (int i = 5; i >= 1; i--)
        {
            using var sp = Rounded(Rectangle.Inflate(rect, i, i) with { Y = rect.Y - i + 6 }, radius + i);
            using var sb = new SolidBrush(Color.FromArgb(9, 0, 0, 0));
            g.FillPath(sb, sp);
        }
        using var path = Rounded(rect, radius);
        var state = g.Save();
        g.SetClip(path);
        if (_backdrop != null)
        {
            // Real blurred backdrop: text behind shows through, blurred.
            int sx = Left + rect.X - _backdropRect.X;
            int sy = Top + rect.Y - _backdropRect.Y;
            g.DrawImage(_backdrop, rect, new Rectangle(sx, sy, rect.Width, rect.Height),
                GraphicsUnit.Pixel);
            // Slight white lift + slight black tint at the bottom only.
            using var tint = new LinearGradientBrush(rect,
                Color.FromArgb(64, 255, 255, 255),
                Color.FromArgb(34, 10, 10, 12), 90f);
            g.FillRectangle(tint, rect);
        }
        else
        {
            // Fallback: genuine transparent glass (low alpha), never opaque.
            using var tint = new LinearGradientBrush(rect,
                Color.FromArgb(72, 255, 255, 255),
                Color.FromArgb(40, 10, 10, 12), 90f);
            g.FillRectangle(tint, rect);
        }
        g.Restore(state);
        using (var pen = new Pen(Color.FromArgb(215, 255, 255, 255), 1.2f))
            g.DrawPath(pen, path);
        using (var inner = new Pen(Color.FromArgb(60, 0, 0, 0), 1f))
        using (var innerPath = Rounded(Rectangle.Inflate(rect, -1, -1), Math.Max(4, radius - 1)))
            g.DrawPath(inner, innerPath);
    }

    private void DrawTimer(Graphics g)
    {
        double sec = Math.Max(0, (DateTime.UtcNow - _listenStartedUtc).TotalSeconds);
        string t = $"{(int)sec / 60}:{(int)sec % 60:00}";
        using var f = AppFonts.Header(12f);
        using var b = new SolidBrush(Color.FromArgb(255, 63, 63, 70));
        var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        g.DrawString(t, f, b, new RectangleF(Width - Pad - 58, BarTop, 46, BarHeight), sf);
    }

    private void DrawStatusText(Graphics g, int x, int width, Color color, bool centre = false)
    {
        using var f = AppFonts.Header(13f);
        using var b = new SolidBrush(color);
        var sf = new StringFormat
        {
            Alignment = centre ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
        };
        g.DrawString(_status, f, b, new RectangleF(x, BarTop, Math.Max(10, width), BarHeight), sf);
    }

    private int DrawChip(Graphics g, int x)
    {
        string chip = _lang == DictLang.Bangla ? "Bengali" : "English";
        int w = 72;
        var rect = new Rectangle(x, BarTop + BarHeight / 2 - 14, w, 28);
        using var path = Rounded(rect, 14);
        using (var b = new SolidBrush(Color.FromArgb(110, 255, 255, 255))) g.FillPath(b, path);
        using (var pen = new Pen(Color.FromArgb(200, 255, 255, 255), 1f)) g.DrawPath(pen, path);
        using var f = AppFonts.Header(12f);
        using var tb = new SolidBrush(Color.FromArgb(255, 17, 17, 17));
        var sf = new StringFormat
        { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(chip, f, tb, rect, sf);
        return rect.Right;
    }

    /// Black rounded wave bars rising/falling with the real mic
    /// level (smoothed), like the approved preview.
    private int DrawWaveform(Graphics g, int x)
    {
        _smoothLevel = MatrixWaveLogic.Smooth(_smoothLevel, LevelProvider());
        const int bars = 14, barW = 5, gap = 3, step = barW + gap, maxH = 34;
        int centreY = BarTop + BarHeight / 2;
        double t = Environment.TickCount / 130.0;
        using var brush = new SolidBrush(Color.FromArgb(255, 24, 24, 27));
        for (int i = 0; i < bars; i++)
        {
            double wave = 0.35 + 0.65 * Math.Abs(Math.Sin(t + i * 0.85));
            int h = Math.Max(6, (int)(maxH * Math.Clamp(_smoothLevel, 0.08, 1) * wave));
            var r = new RectangleF(x + i * step, centreY - h / 2f, barW, h);
            using var path = RoundedF(r, barW / 2f);
            g.FillPath(brush, path);
        }
        return x + bars * step;
    }

    /// Small square status dots, like the reference processing bar.
    private int DrawDots(Graphics g, int x)
    {
        for (int i = 0; i < 3; i++)
        {
            int phase = (Environment.TickCount / 240 + i) % 3;
            using var b = new SolidBrush(phase == 0 ? Color.FromArgb(255,24,24,27) : Color.FromArgb(160,120,120,130));
            g.FillRectangle(b, x + i * 11, BarTop + BarHeight / 2 - 3, 6, 6);
        }
        return x + 3 * 11;
    }

    // ---- drawn icons (no glyphs, so no tofu) ----
    private void DrawMicButton(Graphics g, bool recording)
    {
        var r = MicRect;
        using (var b = new SolidBrush(Color.FromArgb(105, 255, 255, 255)))
            g.FillEllipse(b, r);
        using (var pen2 = new Pen(Color.FromArgb(200, 255, 255, 255), 1.2f))
            g.DrawEllipse(pen2, r);
        if (recording)
        {
            // expanding pulse ring, like the preview orb
            float t = (Environment.TickCount % 1200) / 1200f;
            int grow = (int)(t * 9);
            using (var ring = new Pen(Color.FromArgb((int)(150 * (1 - t)), 24, 24, 27), 1.6f))
                g.DrawEllipse(ring, Rectangle.Inflate(r, grow, grow));
            // stop square
            using var b = new SolidBrush(Color.FromArgb(255, 24, 24, 27));
            g.FillRectangle(b, r.X + 13, r.Y + 13, 12, 12);
            return;
        }
        // microphone: capsule + cradle arc + stem + base, all shapes
        using var pen = new Pen(Color.FromArgb(255, 24, 24, 27), 2f);
        using var fill = new SolidBrush(Color.FromArgb(255, 24, 24, 27));
        var capsule = new RectangleF(r.X + 13, r.Y + 6, 8, 13);
        using (var path = RoundedF(capsule, 4f)) g.FillPath(fill, path);
        g.DrawArc(pen, r.X + 9, r.Y + 9, 16, 16, 0, 180);
        g.DrawLine(pen, r.X + 17, r.Y + 25, r.X + 17, r.Y + 29);
        g.DrawLine(pen, r.X + 12, r.Y + 29, r.X + 22, r.Y + 29);
    }

    private void DrawCheckCircle(Graphics g, Rectangle r)
    {
        using (var b = new SolidBrush(Color.FromArgb(105, 255, 255, 255))) g.FillEllipse(b, r);
        using var pen = new Pen(Color.FromArgb(255, 24, 24, 27), 2.6f)
        { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[]
        {
            new PointF(r.X + 10, r.Y + 18),
            new PointF(r.X + 15, r.Y + 23),
            new PointF(r.X + 24, r.Y + 11),
        });
    }

    private void DrawIconButton(Graphics g, Rectangle r, Action<Graphics, Rectangle> draw)
    {
        if (r.Contains(_hover))
        {
            using var path = Rounded(r, 6);
            using var b = new SolidBrush(Color.FromArgb(72, 255, 255, 255));
            g.FillPath(b, path);
            using var pen = new Pen(Color.FromArgb(180, 255, 255, 255), 1f);
            g.DrawPath(pen, path);
        }
        draw(g, r);
    }

    private static void DrawGear(Graphics g, Rectangle r)
    {
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        using var pen = new Pen(Color.FromArgb(255, 63, 63, 70), 2f)
        { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            g.DrawLine(pen,
                cx + (float)(Math.Cos(a) * 5.5), cy + (float)(Math.Sin(a) * 5.5),
                cx + (float)(Math.Cos(a) * 9), cy + (float)(Math.Sin(a) * 9));
        }
        g.DrawEllipse(pen, cx - 5.5f, cy - 5.5f, 11, 11);
        using var b = new SolidBrush(Color.FromArgb(255, 63, 63, 70));
        g.FillEllipse(b, cx - 2, cy - 2, 4, 4);
    }

    private static void DrawMinus(Graphics g, Rectangle r)
    {
        using var pen = new Pen(Color.FromArgb(255, 63, 63, 70), 2.2f)
        { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cy = r.Y + r.Height / 2f;
        g.DrawLine(pen, r.X + 11, cy, r.Right - 11, cy);
    }

    private static void DrawCross(Graphics g, Rectangle r)
    {
        using var pen = new Pen(Color.FromArgb(255, 63, 63, 70), 2f)
        { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, r.X + 12, r.Y + 12, r.Right - 12, r.Bottom - 12);
        g.DrawLine(pen, r.Right - 12, r.Y + 12, r.X + 12, r.Bottom - 12);
    }

    internal static GraphicsPath Rounded(Rectangle r, int radius) =>
        RoundedF(new RectangleF(r.X, r.Y, r.Width, r.Height), radius);

    internal static GraphicsPath RoundedF(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---- mouse: buttons, else drag ----
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (_mode == PillMode.Transcribing && CancelRect.Contains(e.Location))
        { CancelClicked?.Invoke(); return; }
        if (ShowGearHide && GearRect.Contains(e.Location))
        { GearClicked?.Invoke(); return; }
        if (ShowGearHide && HideRect.Contains(e.Location))
        { HideClicked?.Invoke(); return; }
        if (_mode != PillMode.Transcribing && MicRect.Contains(e.Location))
        { MicClicked?.Invoke(); return; }
        _dragging = true;
        _dragOffset = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            var wa = WorkArea;
            var (x, y) = PillLogic.ClampPosition(
                Location.X + e.X - _dragOffset.X,
                Location.Y + e.Y - _dragOffset.Y,
                wa.X, wa.Y, wa.Width, wa.Height, Width, Height, ScaledBottomMargin);
            Location = new Point(x, y);
            return;
        }
        bool overButton =
            (_mode == PillMode.Transcribing && CancelRect.Contains(e.Location)) ||
            (ShowGearHide && (GearRect.Contains(e.Location) || HideRect.Contains(e.Location))) ||
            (_mode != PillMode.Transcribing && MicRect.Contains(e.Location));
        Cursor = overButton ? Cursors.Hand : Cursors.SizeAll;
        bool wasOver = (_mode == PillMode.Transcribing && CancelRect.Contains(_hover)) ||
            (ShowGearHide && (GearRect.Contains(_hover) || HideRect.Contains(_hover)));
        _hover = e.Location;
        if (wasOver != (ShowGearHide && (GearRect.Contains(e.Location) || HideRect.Contains(e.Location))))
            Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        PositionChanged?.Invoke(Location);
        // Backdrop changed with the move: recapture (one hidden frame).
        Hide();
        CaptureBackdrop();
        Show();
        TopMost = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = new Point(-1, -1);
        Invalidate();
    }
}
