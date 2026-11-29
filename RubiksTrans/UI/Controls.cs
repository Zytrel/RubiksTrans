using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace RubiksTrans;

internal enum ButtonKind
{
    Primary,
    Secondary,
    Ghost
}

/// <summary>Rounded, flat button with primary, secondary and ghost variants.</summary>
internal sealed class FlatButton : Button
{
    private bool _hover;
    private bool _pressed;
    private ButtonKind _kind = ButtonKind.Secondary;

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.BodySemibold;
        Cursor = Cursors.Hand;
        Size = new Size(110, 34);
        Padding = new Padding(14, 0, 14, 0);
        Margin = new Padding(4);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ButtonKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            Invalidate();
        }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        return new Size(text.Width + Padding.Horizontal, Math.Max(Height, text.Height + LogicalToDeviceUnits(12)));
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }

        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        _hover = _pressed = false;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var graphics = pevent.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        Color fill, border, text;
        switch (_kind)
        {
            case ButtonKind.Primary:
                fill = !Enabled ? Theme.Blend(Theme.Accent, Theme.Surface, 0.65f)
                    : _pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
                border = Color.Empty;
                text = Enabled ? Color.White : Theme.Blend(Color.White, Theme.Surface, 0.45f);
                break;
            case ButtonKind.Ghost:
                fill = Enabled && (_hover || _pressed) ? (_pressed ? Theme.SurfaceHover : Theme.SurfaceAlt) : Color.Empty;
                border = Color.Empty;
                text = !Enabled ? Theme.TextSubtle : _hover ? Theme.Text : Theme.TextMuted;
                break;
            default:
                fill = !Enabled ? Theme.Surface : _pressed ? Theme.Border : _hover ? Theme.SurfaceHover : Theme.SurfaceAlt;
                border = Theme.Border;
                text = Enabled ? Theme.Text : Theme.TextSubtle;
                break;
        }

        var bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(bounds, LogicalToDeviceUnits(7)))
        {
            if (!fill.IsEmpty)
            {
                using var brush = new SolidBrush(fill);
                graphics.FillPath(brush, path);
            }

            if (!border.IsEmpty)
            {
                using var pen = new Pen(border);
                graphics.DrawPath(pen, path);
            }
        }

        if (Focused && ShowFocusCues)
        {
            using var focus = Theme.RoundedRect(RectangleF.Inflate(bounds, -2, -2), LogicalToDeviceUnits(5));
            using var pen = new Pen(Theme.WithAlpha(_kind == ButtonKind.Primary ? Color.White : Theme.Accent, 160), 1.5f);
            graphics.DrawPath(pen, focus);
        }

        TextRenderer.DrawText(graphics, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Rounded surface with an optional title row and header actions.</summary>
internal sealed class Card : Panel
{
    private readonly FlowLayoutPanel _actions;

    public Card(string? title)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Dock = DockStyle.Fill;
        Margin = new Padding(6);
        Padding = new Padding(16, title is null ? 14 : 10, 16, 14);
        Body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = Padding.Empty };
        _actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            Anchor = AnchorStyles.Right,
            BackColor = Theme.Surface
        };

        Controls.Add(Body);
        if (title is null)
        {
            return;
        }

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = new Padding(0, 0, 0, 8)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = Theme.BodySemibold,
            ForeColor = Theme.Text,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 7, 0, 7)
        }, 0, 0);
        header.Controls.Add(_actions, 1, 0);
        Controls.Add(header);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Panel Body { get; }

    public void AddActions(params Control[] actions)
    {
        foreach (var action in actions)
        {
            action.Margin = new Padding(6, 0, 0, 0);
            _actions.Controls.Add(action);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), LogicalToDeviceUnits(12));
        using var fill = new SolidBrush(BackColor);
        using var border = new Pen(Theme.Border);
        graphics.FillPath(fill, path);
        graphics.DrawPath(border, path);
    }
}

/// <summary>Recessed rounded area that hosts lists and text boxes inside a card.</summary>
internal sealed class Well : Panel
{
    public Well()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.SurfaceAlt;
        Dock = DockStyle.Fill;
        Padding = new Padding(10, 8, 4, 8);
        Margin = Padding.Empty;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), LogicalToDeviceUnits(8));
        using var fill = new SolidBrush(BackColor);
        graphics.FillPath(fill, path);
    }
}

/// <summary>Pill-shaped segmented selector (used for 3x3 / 4x4).</summary>
internal sealed class SegmentedControl : Control
{
    private readonly string[] _items;
    private int _selectedIndex;
    private int _hoverIndex = -1;

    public event EventHandler? SelectedIndexChanged;

    public SegmentedControl(params string[] items)
    {
        _items = items;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Font = Theme.BodySemibold;
        Cursor = Cursors.Hand;
        Size = new Size(64 * items.Length + 8, 36);
        AccessibleRole = AccessibleRole.PageTabList;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            value = Math.Clamp(value, 0, _items.Length - 1);
            if (value == _selectedIndex)
            {
                return;
            }

            _selectedIndex = value;
            AccessibleName = _items[value];
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private RectangleF SegmentBounds(int index)
    {
        var inset = LogicalToDeviceUnits(3);
        var width = (Width - 2f * inset) / _items.Length;
        return new RectangleF(inset + index * width, inset, width, Height - 2f * inset);
    }

    private int HitTest(Point location)
    {
        for (var i = 0; i < _items.Length; i++)
        {
            if (SegmentBounds(i).Contains(location)) return i;
        }

        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hit = HitTest(e.Location);
        if (hit != _hoverIndex)
        {
            _hoverIndex = hit;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverIndex = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        var hit = HitTest(e.Location);
        if (hit >= 0) SelectedIndex = hit;
        base.OnMouseDown(e);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) SelectedIndex--;
        if (e.KeyCode == Keys.Right) SelectedIndex++;
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(outer, LogicalToDeviceUnits(9)))
        using (var fill = new SolidBrush(Theme.SurfaceAlt))
        using (var border = new Pen(Focused && ShowFocusCues ? Theme.Accent : Theme.Border))
        {
            graphics.FillPath(fill, path);
            graphics.DrawPath(border, path);
        }

        for (var i = 0; i < _items.Length; i++)
        {
            var bounds = SegmentBounds(i);
            var selected = i == _selectedIndex;
            if (selected || i == _hoverIndex)
            {
                using var path = Theme.RoundedRect(bounds, LogicalToDeviceUnits(7));
                using var fill = new SolidBrush(selected ? Theme.Accent : Theme.SurfaceHover);
                graphics.FillPath(fill, path);
            }

            TextRenderer.DrawText(graphics, _items[i], Font, Rectangle.Round(bounds),
                selected ? Color.White : i == _hoverIndex ? Theme.Text : Theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }
}

/// <summary>Compact integer input with minus/plus zones, mouse wheel and keyboard support.</summary>
internal sealed class Stepper : Control
{
    private int _minimum;
    private int _maximum = 100;
    private int _value;
    private int _hoverZone;
    private string _typed = "";
    private long _typedAt;

    public event EventHandler? ValueChanged;

    public Stepper()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Font = Theme.BodySemibold;
        Size = new Size(112, 34);
        Margin = Padding.Empty;
        AccessibleRole = AccessibleRole.SpinButton;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum
    {
        get => _minimum;
        set
        {
            _minimum = value;
            Value = _value;
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum
    {
        get => _maximum;
        set
        {
            _maximum = value;
            Value = _value;
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, _minimum, Math.Max(_minimum, _maximum));
            if (value == _value)
            {
                return;
            }

            _value = value;
            AccessibleDescription = _value.ToString();
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private int ZoneWidth => Height;

    private int ZoneAt(int x) => x < ZoneWidth ? -1 : x > Width - ZoneWidth ? 1 : 0;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var zone = ZoneAt(e.X);
        if (zone != _hoverZone)
        {
            _hoverZone = zone;
            Cursor = zone == 0 ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverZone = 0;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button == MouseButtons.Left)
        {
            Value += ZoneAt(e.X);
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        Value += Math.Sign(e.Delta);
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        base.OnMouseWheel(e);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Up or Keys.Right: Value++; break;
            case Keys.Down or Keys.Left: Value--; break;
            case Keys.PageUp: Value += 5; break;
            case Keys.PageDown: Value -= 5; break;
            case Keys.Home: Value = _minimum; break;
            case Keys.End: Value = _maximum; break;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (char.IsDigit(e.KeyChar))
        {
            var now = Environment.TickCount64;
            if (now - _typedAt > 1200) _typed = "";
            _typedAt = now;
            _typed += e.KeyChar;
            if (int.TryParse(_typed, out var typed)) Value = typed;
            e.Handled = true;
        }

        base.OnKeyPress(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(outer, LogicalToDeviceUnits(7)))
        using (var fill = new SolidBrush(Theme.SurfaceAlt))
        using (var border = new Pen(Focused ? Theme.Accent : Theme.Border))
        {
            graphics.FillPath(fill, path);
            graphics.DrawPath(border, path);
        }

        var inset = LogicalToDeviceUnits(3);
        for (var zone = -1; zone <= 1; zone += 2)
        {
            var x = zone < 0 ? inset : Width - ZoneWidth + inset;
            var bounds = new RectangleF(x, inset, ZoneWidth - 2f * inset, Height - 2f * inset);
            var atLimit = zone < 0 ? _value <= _minimum : _value >= _maximum;
            if (zone == _hoverZone && Enabled && !atLimit)
            {
                using var path = Theme.RoundedRect(bounds, LogicalToDeviceUnits(5));
                using var hover = new SolidBrush(Theme.SurfaceHover);
                graphics.FillPath(hover, path);
            }

            var color = !Enabled || atLimit ? Theme.TextSubtle : Theme.TextMuted;
            using var pen = new Pen(color, LogicalToDeviceUnits(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            var cx = bounds.X + bounds.Width / 2;
            var cy = bounds.Y + bounds.Height / 2;
            var arm = LogicalToDeviceUnits(5);
            graphics.DrawLine(pen, cx - arm, cy, cx + arm, cy);
            if (zone > 0) graphics.DrawLine(pen, cx, cy - arm, cx, cy + arm);
        }

        TextRenderer.DrawText(graphics, _value.ToString(), Font,
            new Rectangle(ZoneWidth, 0, Width - 2 * ZoneWidth, Height),
            Enabled ? Theme.Text : Theme.TextSubtle,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>Round sticker color picker with a selection ring.</summary>
internal sealed class ColorSwatch : Control
{
    private bool _selected;
    private bool _hover;

    public ColorSwatch(char code, string name, Color color)
    {
        Code = code;
        SwatchColor = color;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        Size = new Size(34, 34);
        Margin = new Padding(0, 0, 4, 0);
        AccessibleName = name;
        AccessibleRole = AccessibleRole.RadioButton;
    }

    public char Code { get; }

    public Color SwatchColor { get; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter) OnClick(EventArgs.Empty);
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var size = Math.Min(Width, Height) - 1f;
        var ring = new RectangleF(1f, 1f, size - 2f, size - 2f);
        var inset = LogicalToDeviceUnits(_selected ? 5 : 4);
        var dot = RectangleF.Inflate(ring, -inset + 1, -inset + 1);

        if (_selected || _hover || (Focused && ShowFocusCues))
        {
            using var pen = new Pen(_selected ? Theme.Accent : Theme.TextSubtle, LogicalToDeviceUnits(2));
            graphics.DrawEllipse(pen, ring);
        }

        using var fill = new SolidBrush(SwatchColor);
        graphics.FillEllipse(fill, dot);
        using var edge = new Pen(Color.FromArgb(70, 0, 0, 0));
        graphics.DrawEllipse(edge, dot);
    }
}

/// <summary>Bottom status line with a ready/busy indicator dot.</summary>
internal sealed class AppStatusBar : Control
{
    private bool _busy;

    public AppStatusBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.Small;
        Height = 28;
        Margin = new Padding(8, 0, 8, 0);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Busy
    {
        get => _busy;
        set
        {
            _busy = value;
            Invalidate();
        }
    }

    protected override void OnTextChanged(EventArgs e)
    {
        Invalidate();
        base.OnTextChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var dot = LogicalToDeviceUnits(8);
        var color = _busy ? Theme.Accent : Theme.Success;
        using (var glow = new SolidBrush(Theme.WithAlpha(color, 60)))
        {
            graphics.FillEllipse(glow, 0, (Height - dot * 2) / 2f, dot * 2, dot * 2);
        }

        using (var fill = new SolidBrush(color))
        {
            graphics.FillEllipse(fill, dot / 2f, (Height - dot) / 2f, dot, dot);
        }

        TextRenderer.DrawText(graphics, Text, Font, new Rectangle(dot * 3, 0, Width - dot * 3, Height), Theme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Small painted app mark: a 3x3 face in the sticker colors.</summary>
internal sealed class LogoMark : Control
{
    private static readonly char[] Pattern = ['B', 'W', 'R', 'G', 'Y', 'W', 'O', 'R', 'B'];

    public LogoMark()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Size = new Size(36, 36);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var size = Math.Min(Width, Height);
        using (var body = Theme.RoundedRect(new RectangleF(0, 0, size - 1, size - 1), size * 0.22f))
        using (var fill = new SolidBrush(Color.FromArgb(8, 9, 12)))
        {
            graphics.FillPath(fill, body);
        }

        var gap = size * 0.07f;
        var cell = (size - gap * 4) / 3f;
        for (var i = 0; i < 9; i++)
        {
            var color = Form1.ColorChoices.First(c => c.Code == Pattern[i]).Color;
            var x = gap + (i % 3) * (cell + gap);
            var y = gap + (i / 3) * (cell + gap);
            using var path = Theme.RoundedRect(new RectangleF(x, y, cell, cell), cell * 0.25f);
            using var brush = new SolidBrush(color);
            graphics.FillPath(brush, path);
        }
    }
}

/// <summary>Arrow badge between the start and target cubes.</summary>
internal sealed class FlowArrow : Control
{
    public FlowArrow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Margin = Padding.Empty;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.ParentBack(this));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var size = Math.Min(Width - 4, LogicalToDeviceUnits(32));
        if (size <= 4) return;
        var cx = Width / 2f;
        var cy = Height / 2f;
        var circle = new RectangleF(cx - size / 2f, cy - size / 2f, size, size);
        using (var fill = new SolidBrush(Theme.SurfaceAlt))
        using (var border = new Pen(Theme.Border))
        {
            graphics.FillEllipse(fill, circle);
            graphics.DrawEllipse(border, circle);
        }

        var arm = size * 0.2f;
        using var pen = new Pen(Theme.Accent, LogicalToDeviceUnits(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        graphics.DrawLine(pen, cx - arm, cy, cx + arm, cy);
        graphics.DrawLines(pen, [new PointF(cx + arm * 0.1f, cy - arm * 0.8f), new PointF(cx + arm, cy), new PointF(cx + arm * 0.1f, cy + arm * 0.8f)]);
    }
}

/// <summary>Label that repaints without flicker when its text changes frequently.</summary>
internal sealed class BufferedLabel : Label
{
    public BufferedLabel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }
}
