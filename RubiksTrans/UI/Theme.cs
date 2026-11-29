using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace RubiksTrans;

/// <summary>Shared colors, fonts and drawing helpers for the dark RubiksTrans look.</summary>
internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(14, 16, 20);
    public static readonly Color Surface = Color.FromArgb(23, 26, 32);
    public static readonly Color SurfaceAlt = Color.FromArgb(30, 34, 42);
    public static readonly Color SurfaceHover = Color.FromArgb(40, 45, 56);
    public static readonly Color Viewport = Color.FromArgb(17, 19, 24);
    public static readonly Color Border = Color.FromArgb(42, 47, 58);
    public static readonly Color Text = Color.FromArgb(232, 235, 241);
    public static readonly Color TextMuted = Color.FromArgb(146, 154, 171);
    public static readonly Color TextSubtle = Color.FromArgb(96, 104, 120);
    public static readonly Color Accent = Color.FromArgb(104, 134, 255);
    public static readonly Color AccentHover = Color.FromArgb(128, 154, 255);
    public static readonly Color AccentPressed = Color.FromArgb(84, 112, 232);
    public static readonly Color Success = Color.FromArgb(70, 204, 136);

    public static readonly Font Body = CreateFont(9.75f, FontStyle.Regular, "Segoe UI");
    public static readonly Font BodySemibold = CreateFont(9.75f, FontStyle.Regular, "Segoe UI Semibold");
    public static readonly Font Small = CreateFont(8.75f, FontStyle.Regular, "Segoe UI");
    public static readonly Font Caption = CreateFont(7.75f, FontStyle.Regular, "Segoe UI Semibold");
    public static readonly Font Title = CreateFont(14.5f, FontStyle.Regular, "Segoe UI Semibold");
    public static readonly Font Mono = CreateFont(9.75f, FontStyle.Regular, "Cascadia Mono", "Consolas");
    public static readonly Font MonoBold = CreateFont(9.75f, FontStyle.Bold, "Cascadia Mono", "Consolas");

    private static Font CreateFont(float size, FontStyle style, params string[] families)
    {
        foreach (var family in families.Append("Segoe UI"))
        {
            var font = new Font(family, size, style, GraphicsUnit.Point);
            if (string.Equals(font.Name, family, StringComparison.OrdinalIgnoreCase))
            {
                return font;
            }

            font.Dispose();
        }

        return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Point);
    }

    public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color WithAlpha(Color color, int alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    public static Color Blend(Color from, Color to, float amount) => Color.FromArgb(
        (int)(from.R + (to.R - from.R) * amount),
        (int)(from.G + (to.G - from.G) * amount),
        (int)(from.B + (to.B - from.B) * amount));

    /// <summary>The first opaque background behind a control, used to paint around rounded corners.</summary>
    public static Color ParentBack(Control control)
    {
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.BackColor.A == 255)
            {
                return parent.BackColor;
            }
        }

        return Background;
    }

    public static bool IsLight(Color color) => color.R * 0.299 + color.G * 0.587 + color.B * 0.114 > 160;

    public static void UseDarkTitleBar(Form form)
    {
        void Apply()
        {
            try
            {
                var enabled = 1;
                DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
                var caption = Background.R | (Background.G << 8) | (Background.B << 16);
                DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        if (form.IsHandleCreated) Apply();
        form.HandleCreated += (_, _) => Apply();
    }

    /// <summary>Opts the process into dark common controls (scroll bars, menus) on Windows 10 1903+.</summary>
    public static void EnableDarkMode()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return;
        try
        {
            SetPreferredAppMode(2); // ForceDark
            FlushMenuThemes();
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    public static void UseDarkScrollBars(Control control)
    {
        void Apply()
        {
            try
            {
                SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        if (control.IsHandleCreated) Apply();
        control.HandleCreated += (_, _) => Apply();
    }

    /// <summary>Applies the dark palette to standard WinForms controls, such as those in the scan dialog.</summary>
    public static void ApplyTo(Control root)
    {
        switch (root)
        {
            case FlatButton:
                break;
            case Button button:
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = SurfaceAlt;
                button.ForeColor = Text;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.MouseOverBackColor = SurfaceHover;
                button.FlatAppearance.MouseDownBackColor = Border;
                button.Cursor = Cursors.Hand;
                break;
            case ComboBox combo:
                combo.FlatStyle = FlatStyle.Flat;
                combo.BackColor = SurfaceAlt;
                combo.ForeColor = Text;
                break;
            case CheckBox check:
                check.ForeColor = Text;
                break;
            case Label label:
                label.ForeColor = Text;
                break;
            case TextBoxBase textBox:
                textBox.BackColor = SurfaceAlt;
                textBox.ForeColor = Text;
                break;
            case Form form:
                form.BackColor = Background;
                form.ForeColor = Text;
                form.Font = Body;
                UseDarkTitleBar(form);
                break;
            case Panel panel:
                panel.BackColor = Background;
                break;
        }

        foreach (Control child in root.Controls)
        {
            ApplyTo(child);
        }
    }

    public static ToolStripRenderer CreateMenuRenderer() => new ToolStripProfessionalRenderer(new DarkMenuColors()) { RoundedEdges = false };

    private sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => SurfaceAlt;
        public override Color ImageMarginGradientBegin => SurfaceAlt;
        public override Color ImageMarginGradientMiddle => SurfaceAlt;
        public override Color ImageMarginGradientEnd => SurfaceAlt;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Accent;
        public override Color MenuItemSelected => SurfaceHover;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
    }

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);
}
