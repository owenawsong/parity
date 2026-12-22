using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Keep the controls native for narrator, arrow keys, Enter and tab navigation.
// Only their paint changes. Setup must run before the WebView runtime exists.
internal static class SetupAppearance
{
    internal static bool Contrast { get { return SystemInformation.HighContrast; } }
    internal static Color Canvas { get { return Contrast ? SystemColors.Window : Color.FromArgb(13, 14, 16); } }
    internal static Color Ink { get { return Contrast ? SystemColors.WindowText : Color.FromArgb(243, 244, 247); } }
    internal static Color Secondary { get { return Contrast ? SystemColors.WindowText : Color.FromArgb(178, 181, 189); } }
    internal static Color Accent { get { return Contrast ? SystemColors.Highlight : Color.FromArgb(102, 179, 255); } }
    internal static Color Note { get { return Contrast ? SystemColors.WindowText : Color.FromArgb(254, 197, 112); } }

    internal static void Surface(Graphics g, Size size, int radius, Color fill, Color edge, int stroke)
    {
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(size.Width, size.Height) - stroke * 2));
        float a = stroke / 2f;
        using (var path = new GraphicsPath())
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(edge, stroke))
        {
            path.AddArc(a, a, d, d, 180, 90);
            path.AddArc(size.Width - d - a, a, d, d, 270, 90);
            path.AddArc(size.Width - d - a, size.Height - d - a, d, d, 0, 90);
            path.AddArc(a, size.Height - d - a, d, d, 90, 90);
            path.CloseFigure();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }
    }
}

internal sealed class SetupOption : RadioButton
{
    private bool hover;
    private string detail = "";
    private readonly Font titleFont;
    private readonly Func<int, int> px;
    private const TextFormatFlags Format = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix |
        TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

    internal SetupOption(Func<int, int> scale)
    {
        px = scale;
        titleFont = new Font("Segoe UI Semibold", 11);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        AutoSize = false;
        BackColor = SetupAppearance.Canvas;
        ForeColor = SetupAppearance.Ink;
        Cursor = Cursors.Hand;
    }

    internal void Describe(string description)
    {
        detail = description;
        AccessibleName = Text;
        AccessibleDescription = description;
        int width = Math.Max(px(120), Width - px(62));
        Height = px(29) + TextHeight(Text, titleFont, width) + px(4) + TextHeight(detail, Font, width);
        Invalidate();
    }

    private static int TextHeight(string text, Font font, int width)
    {
        return TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), Format).Height;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        bool contrast = SetupAppearance.Contrast;
        bool highlight = Checked && Enabled;
        Color fill = contrast ? SystemColors.Window : highlight ? Color.FromArgb(24, 35, 47) :
            hover && Enabled ? Color.FromArgb(36, 37, 40) : Color.FromArgb(25, 26, 29);
        Color edge = highlight ? SetupAppearance.Accent : contrast ? SystemColors.WindowText :
            hover && Enabled ? Color.FromArgb(97, 99, 104) : Color.FromArgb(51, 52, 56);
        Color ink = Enabled ? SetupAppearance.Ink : SetupAppearance.Secondary;
        Graphics g = e.Graphics;
        SetupAppearance.Surface(g, ClientSize, px(13), fill, edge, px(1));
        int x = px(45), y = px(14), w = Width - px(62);
        int h = TextHeight(Text, titleFont, w);
        int r = px(16);
        var dot = new Rectangle(px(16), y + (h - r) / 2, r, r);
        using (var pen = new Pen(highlight ? SetupAppearance.Accent : SetupAppearance.Secondary, px(1)))
            g.DrawEllipse(pen, dot);
        if (highlight)
        {
            dot.Inflate(-px(3), -px(3));
            using (var brush = new SolidBrush(SetupAppearance.Accent)) g.FillEllipse(brush, dot);
        }
        TextRenderer.DrawText(g, Text, titleFont, new Rectangle(x, y, w, h), ink, Format);
        y += h + px(4);
        TextRenderer.DrawText(g, detail, Font, new Rectangle(x, y, w, Height - y), SetupAppearance.Secondary, Format);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -px(5), -px(5)), ink, fill);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) titleFont.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class SetupAction : Button
{
    private readonly Func<int, int> px;
    private bool hover;
    internal SetupAction(Func<int, int> scale)
    {
        px = scale;
        Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat;
        BackColor = SetupAppearance.Canvas;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Color surface = SetupAppearance.Contrast ? SystemColors.Highlight : !Enabled ? Color.FromArgb(52, 54, 57) :
            Capture ? Color.FromArgb(76, 152, 229) : hover ? Color.FromArgb(132, 195, 255) : SetupAppearance.Accent;
        Color text = SetupAppearance.Contrast ? SystemColors.HighlightText : Enabled ? Color.FromArgb(7, 20, 37) : SetupAppearance.Secondary;
        SetupAppearance.Surface(e.Graphics, ClientSize, px(9), surface, surface, px(1));
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -px(4), -px(4)), text, surface);
    }
}
