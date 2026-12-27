using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ShuneLikhi;

/// Compact floating bottom bar, styled like the reference Sami chose:
/// a small dark rectangle centred just above the taskbar, thin subtle
/// border, small status dots, plain status text, X at the right.
/// Never steals focus (WS_EX_NOACTIVATE), so the app Sami is typing
/// in keeps the cursor. All icons are drawn with vector shapes — no
/// icon-font/emoji glyphs, so nothing can render as a tofu box.
/// The window shape comes from a clipped Region, not a transparency
/// key, so there is no coloured fringe around the edge.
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
    public int LiveHeight => _mode == PillMode.Listening && _liveText.Length > 0 ? 74 : 0;
    private void ResizeForContent()
    {
        int h = BarHeight + LiveHeight + (LiveHeight > 0 ? 10 : 0);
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
        Size = new Size(460, 64);
        BackColor = Color.FromArgb(245, 245, 245);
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
            Top -= 3;
            if (Top <= _riseTargetTop)
            {
                Top = _riseTargetTop;
                _rising = false;
                _rise.Stop();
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
                Top = _riseTargetTop;
            }
        };
    }

    /// Appear with a small rise from below (lightweight, ~60 ms).
    /// No-op if already visible, so rapid dictations keep it up.
    public void ShowWithRise()
    {
        if (Visible) { TopMost = true; return; }
        _riseTargetTop = Top;
        Top = _riseTargetTop + 12;
        _rising = true;
        Show();
        TopMost = true;
        _rise.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        AcrylicEnabled = GlassBlur.TryEnableAcrylic(Handle);
        Log.Write("Popup acrylic blur: " + (AcrylicEnabled ? "on" : "fallback translucent glass"));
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

    private void RenderLayered()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        using var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            g.Clear(Color.Transparent);
            PaintGlass(g);
        }
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr old = SelectObject(memDc, hBitmap);
        var size = new Size(Width, Height);
        var src = new Point(0, 0);
        var dst = new Point(Left, Top);
        var blend = new BlendFunction
        { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
        SelectObject(memDc, old);
        DeleteObject(hBitmap);
        DeleteDC(memDc);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    protected override void OnPaint(PaintEventArgs e) => RenderLayered();
    protected override void OnMove(EventArgs e) { base.OnMove(e); if (Visible) RenderLayered(); }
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

    private void PlaceDefault()
    {
        var wa = Screen.PrimaryScreen!.WorkingArea;
        var (x, y) = PillLogic.DefaultPosition(wa.X, wa.Y, wa.Width, wa.Height, Width);
        Location = new Point(x, y);
    }

    /// Restore a remembered position (clamped on-screen), or stay centred.
    public void RestorePosition(int x, int y)
    {
        var wa = Screen.FromPoint(new Point(x, y)).WorkingArea;
        var (cx, cy) = PillLogic.ClampPosition(x, y, wa.X, wa.Y, wa.Width, wa.Height, Width);
        Location = new Point(cx, cy);
    }

    private void ApplyRegion()
    {
        using var bar = Rounded(new Rectangle(0, BarTop, Width, BarHeight), Radius);
        var region = new Region(bar);
        if (LiveHeight > 0)
        {
            using var card = Rounded(new Rectangle(6, 2, Width - 12, LiveHeight), 20);
            region.Union(card);
        }
        Region?.Dispose();
        Region = region;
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
        int newWidth = Math.Max(460, PillLogic.WidthFor(mode, status) + 110);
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
                wa.X, wa.Y, wa.Width, wa.Height, Width);
            Location = new Point(x, bottom - Height);
            ApplyRegion();
        }
        Invalidate();
    }

    // ---- hit areas (right-hand buttons depend on state) ----
    private Rectangle MicRect => new(10, BarTop + BarHeight / 2 - 19, 38, 38);
    private bool ShowGearHide => _mode is PillMode.Ready or PillMode.Done or PillMode.Error;
    private Rectangle GearRect => new(Width - 84, BarTop + BarHeight / 2 - 17, 34, 34);
    private Rectangle HideRect => new(Width - 44, BarTop + BarHeight / 2 - 17, 34, 34);
    private Rectangle CancelRect => new(Width - 44, BarTop + BarHeight / 2 - 17, 34, 34);

    private int BarTop => Height - BarHeight;

    private void PaintGlass(Graphics g)
    {
        // Live preview glass card above the bar.
        if (LiveHeight > 0)
        {
            var card = new Rectangle(6, 2, Width - 12, LiveHeight);
            DrawGlassSurface(g, card, 20);
            using var tagF = AppFonts.Header(10f);
            using var tagB = new SolidBrush(Color.FromArgb(255, 63, 63, 70));
            g.DrawString("LIVE PREVIEW", tagF, tagB, card.X + 16, card.Y + 8);
            using var liveF = _lang == DictLang.Bangla ? AppFonts.Bangla(17f) : AppFonts.Header(15f);
            using var liveB = new SolidBrush(Color.FromArgb(255, 17, 17, 17));
            var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(_liveText, liveF, liveB,
                new RectangleF(card.X + 16, card.Y + 28, card.Width - 32, card.Height - 32), sf);
        }
        // Main liquid-glass bar.
        DrawGlassSurface(g, new Rectangle(1, BarTop + 1, Width - 3, BarHeight - 3), Radius);

        int textX;
        switch (_mode)
        {
            case PillMode.Listening:
                DrawMicButton(g, recording: true);
                textX = DrawChip(g, 58) + 8;
                textX = DrawWaveform(g, textX) + 8;
                DrawStatusText(g, textX, Width - textX - 64, Color.FromArgb(255, 17, 17, 17));
                DrawTimer(g);
                break;

            case PillMode.Transcribing:
                textX = DrawDots(g, 16) + 10;
                DrawStatusText(g, textX, Width - textX - 48, Color.FromArgb(255, 63, 63, 70), centre: true);
                DrawIconButton(g, CancelRect, DrawCross);
                break;

            case PillMode.Done:
                DrawCheckCircle(g, MicRect);
                DrawStatusText(g, 58, Width - 58 - 92, Color.FromArgb(255, 17, 17, 17));
                DrawIconButton(g, GearRect, DrawGear);
                DrawIconButton(g, HideRect, DrawMinus);
                break;

            case PillMode.Error:
                DrawMicButton(g, recording: false);
                DrawStatusText(g, 58, Width - 58 - 92, Color.FromArgb(255, 153, 27, 27));
                DrawIconButton(g, GearRect, DrawGear);
                DrawIconButton(g, HideRect, DrawMinus);
                break;

            default: // Ready
                DrawMicButton(g, recording: false);
                DrawStatusText(g, 58, Width - 58 - 92, Color.FromArgb(255, 17, 17, 17));
                DrawIconButton(g, GearRect, DrawGear);
                DrawIconButton(g, HideRect, DrawMinus);
                break;
        }
    }

    private static void DrawGlassSurface(Graphics g, Rectangle rect, int radius)
    {
        using var path = Rounded(rect, radius);
        // Pure glass: mostly transparent white, slight black tint at
        // the bottom edge, bright rim light. No colour gradient.
        using (var brush = new LinearGradientBrush(rect,
                   Color.FromArgb(88, 255, 255, 255),
                   Color.FromArgb(46, 24, 24, 27), 90f))
            g.FillPath(brush, path);
        using (var pen = new Pen(Color.FromArgb(190, 255, 255, 255), 1.2f))
            g.DrawPath(pen, path);
        var shine = new Rectangle(rect.X + 14, rect.Y + 3, rect.Width - 28, Math.Max(8, rect.Height / 3));
        using var shinePath = Rounded(shine, Math.Min(radius, shine.Height / 2));
        using var shineBrush = new SolidBrush(Color.FromArgb(42, 255, 255, 255));
        g.FillPath(shineBrush, shinePath);
    }

    private void DrawTimer(Graphics g)
    {
        double sec = Math.Max(0, (DateTime.UtcNow - _listenStartedUtc).TotalSeconds);
        string t = $"{(int)sec / 60}:{(int)sec % 60:00}";
        using var f = AppFonts.Header(12f);
        using var b = new SolidBrush(Color.FromArgb(255, 63, 63, 70));
        var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        g.DrawString(t, f, b, new RectangleF(Width - 58, BarTop, 46, BarHeight), sf);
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
        using var path = Rounded(rect, 6);
        using (var b = new SolidBrush(Color.FromArgb(120, 255, 255, 255))) g.FillPath(b, path);
        using var f = AppFonts.Header(12f);
        using var tb = new SolidBrush(Color.FromArgb(255, 17, 17, 17));
        var sf = new StringFormat
        { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(chip, f, tb, rect, sf);
        return rect.Right;
    }

    /// Matrix-pixel wave: columns of small square blocks rising and
    /// falling with the real mic level (smoothed), white tips on green.
    private int DrawWaveform(Graphics g, int x)
    {
        _smoothLevel = MatrixWaveLogic.Smooth(_smoothLevel, LevelProvider());
        const int columns = 12, maxRows = 7, block = 4, gap = 2, step = block + gap;
        var heights = MatrixWaveLogic.Heights(
            _smoothLevel, Environment.TickCount / 130.0, columns, maxRows);
        int centreY = BarTop + BarHeight / 2;
        using var green = new SolidBrush(Color.FromArgb(255, 24, 24, 27));
        using var white = new SolidBrush(Color.FromArgb(255, 82, 82, 91));
        for (int i = 0; i < columns; i++)
        {
            int h = heights[i];
            int bx = x + i * step;
            // blocks stacked symmetrically around the centre line
            for (int r = 0; r < h; r++)
            {
                int offset = (r - (h - 1) / 2) * step;
                bool tip = r == 0 || r == h - 1;
                g.FillRectangle(h > 2 && tip ? white : green,
                    bx, centreY + offset - block / 2, block, block);
            }
        }
        return x + columns * step;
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
        using (var b = new SolidBrush(Color.FromArgb(110, 255, 255, 255)))
            g.FillEllipse(b, r);
        using (var pen2 = new Pen(Color.FromArgb(200, 255, 255, 255), 1.2f))
            g.DrawEllipse(pen2, r);
        if (recording)
        {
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
        using (var b = new SolidBrush(Color.FromArgb(110, 255, 255, 255))) g.FillEllipse(b, r);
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
            using var b = new SolidBrush(Color.FromArgb(110, 255, 255, 255));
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
                wa.X, wa.Y, wa.Width, wa.Height, Width);
            Location = new Point(x, y);
            return;
        }
        bool overButton =
            (_mode == PillMode.Transcribing && CancelRect.Contains(e.Location)) ||
            (ShowGearHide && (GearRect.Contains(e.Location) || HideRect.Contains(e.Location))) ||
            (_mode != PillMode.Transcribing && MicRect.Contains(e.Location));
        Cursor = overButton ? Cursors.Hand : Cursors.SizeAll;
        if (_hover != e.Location) { _hover = e.Location; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        PositionChanged?.Invoke(Location);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = new Point(-1, -1);
        Invalidate();
    }
}
