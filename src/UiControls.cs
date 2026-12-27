using System.Drawing.Drawing2D;

namespace ShuneLikhi;

/// Mix C palette (lavender 50% + peach 30% + sunset 20%), approved
/// by Sami 2026-12-27. Light lavender surfaces, deep purple text,
/// peach/sunset accents. No green, no gloss.
public static class Theme
{
    public static readonly Color Bg = Color.FromArgb(245, 243, 255);       // #F5F3FF
    public static readonly Color Panel = Color.FromArgb(252, 250, 255);
    public static readonly Color PanelAlt = Color.FromArgb(237, 233, 254);
    public static readonly Color Border = Color.FromArgb(196, 181, 253);
    public static readonly Color Grid = Color.FromArgb(221, 214, 254);     // #DDD6FE
    public static readonly Color Green = Color.FromArgb(124, 58, 237);     // accent purple #7C3AED
    public static readonly Color GreenBright = Color.FromArgb(109, 40, 217);
    public static readonly Color Text = Color.FromArgb(46, 16, 101);       // #2E1065
    public static readonly Color Muted = Color.FromArgb(109, 40, 217);
    public static readonly Color Amber = Color.FromArgb(194, 65, 12);      // sunset
    public static readonly Color Red = Color.FromArgb(190, 18, 60);
    public static readonly Color Peach = Color.FromArgb(255, 199, 154);    // #FFC79A
    public static readonly Color Lavender = Color.FromArgb(167, 139, 250); // #A78BFA

    public static Font Ui(float size, bool bold = false) => AppFonts.Header(size + 1.5f);
    public static Font Accent(float size) => AppFonts.Accent(size + 3f);
    public static Font Bangla(float size) => AppFonts.Bangla(size + 3.5f);
}

/// Every button is a raised 3D button: it lifts up clearly on hover
/// (rises, shadow deepens) so it feels ready to click, and sinks
/// on press. Sami's approved interaction, 2026-12-27.
public sealed class GlassButton : Button
{
    private bool _hover, _pressed;
    public bool Primary;
    public GlassButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
    }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        int lift = _pressed ? 1 : _hover ? 7 : 4;
        var face = new Rectangle(1, 1 + (7 - lift), Width - 3, Height - 9);
        using (var shadow = PillForm.Rounded(new Rectangle(face.X, face.Y + lift, face.Width, face.Height), 12))
        using (var sb = new SolidBrush(Color.FromArgb(_hover ? 110 : 70, 46, 16, 101)))
            g.FillPath(sb, shadow);
        using var path = PillForm.Rounded(face, 12);
        Color top = Primary ? Color.FromArgb(139, 92, 246)
                  : BackColor == Theme.Green ? Color.FromArgb(139, 92, 246)
                  : Color.FromArgb(255, 255, 255);
        Color bottom = Primary || BackColor == Theme.Green
                  ? Color.FromArgb(109, 40, 217) : Color.FromArgb(237, 233, 254);
        if (_hover && !Primary && BackColor != Theme.Green) { top = Color.White; bottom = Color.FromArgb(255, 228, 199); }
        using (var brush = new LinearGradientBrush(face, top, bottom, 90f))
            g.FillPath(brush, path);
        using (var pen = new Pen(Color.FromArgb(160, 167, 139, 250), 1f))
            g.DrawPath(pen, path);
        bool dark = Primary || BackColor == Theme.Green;
        using var f = AppFonts.Header(Math.Max(11f, Font.Size + 1f));
        using var tb = new SolidBrush(Enabled ? (dark ? Color.White : Theme.Text) : Theme.Muted);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        g.DrawString(Text, f, tb, face, sf);
        if (Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(face, -4, -4));
    }
}

/// Raised 3D card: soft shadow, rounded corners, and on hover the
/// card lifts (deeper shadow + brighter edge) on its own, separate
/// from the other sections — Sami's approved per-section 3D.
public sealed class GridPanel : Panel
{
    private bool _hover;
    public GridPanel()
    {
        BackColor = Theme.Panel;
        DoubleBuffered = true;
    }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e)
    {
        if (!ClientRectangle.Contains(PointToClient(Cursor.Position)))
        { _hover = false; Invalidate(); }
        base.OnMouseLeave(e);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        int depth = _hover ? 9 : 5;
        var face = new Rectangle(1, 1, Width - 3, Height - 3 - depth);
        using (var shadow = PillForm.Rounded(new Rectangle(face.X, face.Y + depth, face.Width, face.Height), 16))
        using (var sb = new SolidBrush(Color.FromArgb(_hover ? 90 : 55, 76, 29, 149)))
            g.FillPath(sb, shadow);
        using var path = PillForm.Rounded(face, 16);
        using (var brush = new LinearGradientBrush(face,
                   Color.FromArgb(255, 255, 255), Color.FromArgb(245, 243, 255), 90f))
            g.FillPath(brush, path);
        using var pen = new Pen(_hover ? Theme.Lavender : Theme.Border, _hover ? 2f : 1f);
        g.DrawPath(pen, path);
    }
}

/// Huge LED-matrix rendering of a word: the word is rendered to a bitmap,
/// sampled on a grid, and drawn as white square blocks — like the
/// reference home screen. Falls back to plain text if sampling fails.
public sealed class MatrixWordControl : Control
{
    private string _word = "";
    private bool[,]? _cells;
    private string _cellsFor = "";
    private bool _listening;
    private double _smoothLevel;
    private readonly System.Windows.Forms.Timer _waveTimer = new() { Interval = 40 };

    /// Real mic level (0..1) while listening.
    public Func<float> LevelProvider = () => 0f;

    /// While listening, the big matrix area shows a matrix-pixel wave
    /// (square blocks following the voice) instead of the word.
    public bool Listening
    {
        get => _listening;
        set
        {
            if (_listening == value) return;
            _listening = value;
            if (value) _waveTimer.Start(); else _waveTimer.Stop();
            Invalidate();
        }
    }

    public string Word
    {
        get => _word;
        set { if (_word != value) { _word = value; _cells = null; Invalidate(); } }
    }

    public MatrixWordControl()
    {
        BackColor = Theme.Panel;
        DoubleBuffered = true;
        ResizeRedraw = true;
        _waveTimer.Tick += (_, _) => { if (_listening) Invalidate(); };
    }

    private void DrawMatrixWave(Graphics g)
    {
        _smoothLevel = MatrixWaveLogic.Smooth(_smoothLevel, LevelProvider());
        const int columns = 44, maxRows = 15;
        var heights = MatrixWaveLogic.Heights(
            _smoothLevel, Environment.TickCount / 130.0, columns, maxRows);
        float availW = Width - 96, availH = Height - 96;
        float step = Math.Min(availW / columns, availH / maxRows);
        float block = Math.Max(3f, step * 0.8f);
        float originX = (Width - columns * step) / 2f;
        float centreY = Height / 2f;
        using var green = new SolidBrush(Theme.Green);
        using var white = new SolidBrush(Theme.Amber);
        for (int i = 0; i < columns; i++)
        {
            int h = heights[i];
            float bx = originX + i * step;
            for (int r = 0; r < h; r++)
            {
                float offset = (r - (h - 1) / 2f) * step;
                bool tip = r == 0 || r == h - 1;
                g.FillRectangle(h > 3 && tip ? white : green,
                    bx, centreY + offset - block / 2f, block, block);
            }
        }
    }

    private bool[,]? BuildCells(string word)
    {
        try
        {
            using var font = new Font("Segoe UI", 180f, FontStyle.Bold, GraphicsUnit.Pixel);
            SizeF measured;
            using (var tmp = new Bitmap(10, 10))
            using (var g = Graphics.FromImage(tmp))
                measured = g.MeasureString(word, font);
            int bw = Math.Max(40, (int)Math.Ceiling(measured.Width) + 30);
            int bh = Math.Max(40, (int)Math.Ceiling(measured.Height) + 30);
            using var bmp = new Bitmap(bw, bh);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                using var brush = new SolidBrush(Color.White);
                var sf = new StringFormat
                { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(word, font, brush, new RectangleF(0, 0, bw, bh), sf);
            }
            // find ink bounds
            int minX = bw, minY = bh, maxX = -1, maxY = -1;
            for (int y = 0; y < bh; y++)
                for (int x = 0; x < bw; x++)
                    if (bmp.GetPixel(x, y).A > 110)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
            if (maxX < 0) return null;
            int inkW = maxX - minX + 1, inkH = maxY - minY + 1;
            int cols = Math.Clamp(inkW / 11, 34, 110);
            double cellSrc = (double)inkW / cols;
            int rows = Math.Max(8, (int)Math.Round(inkH / cellSrc));
            var cells = new bool[rows, cols];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    int sx = minX + (int)((c + 0.5) * cellSrc);
                    int sy = minY + (int)((r + 0.5) * (inkH / (double)rows));
                    sx = Math.Clamp(sx, 0, bw - 1);
                    sy = Math.Clamp(sy, 0, bh - 1);
                    cells[r, c] = bmp.GetPixel(sx, sy).A > 110;
                }
            return cells;
        }
        catch { return null; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
g.Clear(BackColor);
        if (_listening) { DrawMatrixWave(g); return; }
        string word = string.IsNullOrWhiteSpace(_word) ? "Speak" : _word;
        if (_cells == null || _cellsFor != word)
        {
            _cells = BuildCells(word);
            _cellsFor = word;
        }
        if (_cells == null)
        {
            using var f = Theme.Ui(64f, bold: true);
            using var b = new SolidBrush(Theme.Text);
            var sf = new StringFormat
            { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(word, f, b, ClientRectangle, sf);
            return;
        }
        int rows = _cells.GetLength(0), cols = _cells.GetLength(1);
        float availW = Width - 48, availH = Height - 48;
        float cell = Math.Min(availW / cols, availH / rows);
        float block = Math.Max(2f, cell * 0.82f);
        float originX = (Width - cols * cell) / 2f;
        float originY = (Height - rows * cell) / 2f;
        using var brush = new SolidBrush(Theme.Text);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                if (_cells[r, c])
                    g.FillRectangle(brush, originX + c * cell, originY + r * cell, block, block);
    }
}
