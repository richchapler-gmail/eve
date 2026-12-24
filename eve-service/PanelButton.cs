using System.Drawing;
using System.Drawing.Text;
using System.Windows.Forms;

namespace maas.Service;

// The panel's one button: a word, an icon above a word, or an icon alone, which can turn while it works. It draws itself, since Windows' flat button turns near white under the
// pointer and leaves its white words unreadable.
public sealed class PanelButton : Button
{
    private readonly string _icon;
    private readonly bool _outlined;
    private bool _over;
    private bool _pressed;
    private bool? _chosen;
    private float _turned;

    // Set for a tab alone: true for the one open, whose words are white over a line; false for one that is not, whose words are
    // muted unless they have a colour of their own, as Errors does.
    public bool? Chosen
    {
        get => _chosen;
        set
        {
            if (_chosen == value)
                return;
            _chosen = value;
            Invalidate();
        }
    }

    // How far an icon alone is turned, in degrees.
    public float Turned
    {
        get => _turned;
        set
        {
            if (_turned == value)
                return;
            _turned = value;
            Invalidate();
        }
    }

    public PanelButton(string text, Action pressed, string icon = "", bool outlined = false)
    {
        Text = text;
        _icon = icon;
        _outlined = outlined;
        ForeColor = PanelStyle.Foreground;
        BackColor = PanelStyle.Background;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Click += (_, _) => pressed();
    }

    protected override void OnMouseEnter(EventArgs e) { _over = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _over = false; _pressed = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; base.OnMouseUp(e); Invalidate(); }

    // The panel hides as an action opens something, and a hidden control is never told the pointer left.
    protected override void OnVisibleChanged(EventArgs e) { _over = false; _pressed = false; base.OnVisibleChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        const TextFormatFlags Centred = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        e.Graphics.Clear(!Enabled ? BackColor : _pressed ? PanelStyle.Pressed : _over ? PanelStyle.Hover : BackColor);
        var foreground = !Enabled || (_chosen == false && ForeColor == PanelStyle.Foreground) ? PanelStyle.Muted : ForeColor;
        if (_chosen == true)
        {
            using var line = new SolidBrush(PanelStyle.Foreground);
            e.Graphics.FillRectangle(line, 0, Height - 2, Width, 2);
        }
        if (_icon.Length == 0)
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, foreground, Centred);
        else if (Text.Length == 0)
            DrawTurned(e.Graphics, foreground);
        else
        {
            int middle = Height / 2 + 4;
            TextRenderer.DrawText(e.Graphics, _icon, PanelStyle.Icons, new Rectangle(0, 6, Width, middle - 6), foreground, Centred);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, middle, Width, Height - middle - 6), foreground, Centred);
        }
        if (_outlined || (Focused && ShowFocusCues))
        {
            using var outline = new Pen(Focused && ShowFocusCues ? PanelStyle.Foreground : PanelStyle.Rule);
            e.Graphics.DrawRectangle(outline, 0, 0, Width - 1, Height - 1);
        }
    }

    // Drawn through GDI+, since TextRenderer ignores a turn.
    private void DrawTurned(Graphics graphics, Color colour)
    {
        using var brush = new SolidBrush(colour);
        using var centred = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
        graphics.TranslateTransform(Width / 2f, Height / 2f);
        graphics.RotateTransform(_turned);
        graphics.DrawString(_icon, PanelStyle.Icons, brush, 0, 0, centred);
        graphics.ResetTransform();
    }
}
