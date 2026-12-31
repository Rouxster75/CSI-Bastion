// CSI BastionBrowser - look and feel: light and dark themes (following Windows by default), Chrome-style tab strip,
// round toolbar buttons with coloured icons, the rounded address bar ("omnibox"), themed menus and dialogs.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace BastionBrowser
{
    public sealed class Palette
    {
        public bool Dark;
        public Color Frame, Toolbar, TabHover, TabText, TabTextInactive, Omnibox, OmniboxHover, OmniboxFocus;
        public Color Text, Muted, Icon, IconDisabled, Hover, Pressed, Separator, Accent, Page, Dialog, DialogAlt, Input, Border;
        public Color MenuBg, MenuHover, StatusBar, Good, Warn, Bad;
        // Icon colours
        public Color Blue, Green, Red, Orange, Gold, Purple, Teal;
    }

    public static class Theme
    {
        // Colours modelled on Chrome's current light and dark themes, with Google-style accent colours for the icons.
        public static readonly Palette Light = new Palette
        {
            Dark = false,
            Frame = C(0xDF, 0xE3, 0xEA), Toolbar = C(0xFF, 0xFF, 0xFF), TabHover = C(0xEC, 0xEF, 0xF4),
            TabText = C(0x1F, 0x1F, 0x1F), TabTextInactive = C(0x44, 0x47, 0x4E),
            Omnibox = C(0xEE, 0xF1, 0xF6), OmniboxHover = C(0xE3, 0xE7, 0xEE), OmniboxFocus = C(0xFF, 0xFF, 0xFF),
            Text = C(0x1F, 0x1F, 0x1F), Muted = C(0x5F, 0x63, 0x68), Icon = C(0x47, 0x4A, 0x50), IconDisabled = C(0xB4, 0xB8, 0xBE),
            Hover = C(0xE6, 0xE9, 0xEE), Pressed = C(0xD6, 0xDA, 0xE1), Separator = C(0xD5, 0xD9, 0xE0), Accent = C(0x1A, 0x73, 0xE8),
            Page = C(0xFF, 0xFF, 0xFF), Dialog = C(0xFF, 0xFF, 0xFF), DialogAlt = C(0xF6, 0xF8, 0xFB), Input = C(0xFF, 0xFF, 0xFF), Border = C(0xC4, 0xC7, 0xCC),
            MenuBg = C(0xFF, 0xFF, 0xFF), MenuHover = C(0xE8, 0xF0, 0xFE), StatusBar = C(0xF6, 0xF8, 0xFB),
            Good = C(0x18, 0x80, 0x38), Warn = C(0xB0, 0x60, 0x00), Bad = C(0xC5, 0x22, 0x1F),
            Blue = C(0x1A, 0x73, 0xE8), Green = C(0x18, 0x80, 0x38), Red = C(0xD9, 0x30, 0x25), Orange = C(0xE3, 0x74, 0x00),
            Gold = C(0xF2, 0x9D, 0x00), Purple = C(0x93, 0x34, 0xE6), Teal = C(0x00, 0x7B, 0x83),
        };

        public static readonly Palette DarkPalette = new Palette
        {
            Dark = true,
            Frame = C(0x1B, 0x1C, 0x1E), Toolbar = C(0x35, 0x36, 0x3A), TabHover = C(0x2A, 0x2B, 0x2E),
            TabText = C(0xE8, 0xEA, 0xED), TabTextInactive = C(0xBD, 0xC1, 0xC6),
            Omnibox = C(0x20, 0x21, 0x24), OmniboxHover = C(0x29, 0x2A, 0x2D), OmniboxFocus = C(0x20, 0x21, 0x24),
            Text = C(0xE8, 0xEA, 0xED), Muted = C(0x9A, 0xA0, 0xA6), Icon = C(0xC4, 0xC7, 0xC5), IconDisabled = C(0x6A, 0x6D, 0x72),
            Hover = C(0x47, 0x49, 0x4E), Pressed = C(0x56, 0x58, 0x5E), Separator = C(0x4A, 0x4C, 0x50), Accent = C(0x8A, 0xB4, 0xF8),
            Page = C(0x20, 0x21, 0x24), Dialog = C(0x29, 0x2A, 0x2D), DialogAlt = C(0x22, 0x23, 0x26), Input = C(0x20, 0x21, 0x24), Border = C(0x5F, 0x63, 0x68),
            MenuBg = C(0x29, 0x2A, 0x2D), MenuHover = C(0x3C, 0x40, 0x43), StatusBar = C(0x24, 0x25, 0x28),
            Good = C(0x81, 0xC9, 0x95), Warn = C(0xFD, 0xD6, 0x63), Bad = C(0xF2, 0x8B, 0x82),
            Blue = C(0x8A, 0xB4, 0xF8), Green = C(0x81, 0xC9, 0x95), Red = C(0xF2, 0x8B, 0x82), Orange = C(0xFC, 0xAD, 0x70),
            Gold = C(0xFD, 0xD6, 0x63), Purple = C(0xC5, 0x8A, 0xF9), Teal = C(0x78, 0xD9, 0xEC),
        };

        static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        // ---------------------------------------------------------------- screen scaling (per-monitor DPI)
        // 1.0 at 100 % Windows scaling, 1.5 at 150 %... for the screen the control is on.
        public static float S(Control c) { return (c != null ? c.DeviceDpi : 96) / 96f; }
        public static int Px(Control c, float v) { return (int)Math.Round(v * S(c)); }
        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        // A font of the given point size for the screen the control is on (pixel-based, so it never doubles up).
        public static Font PxFont(Control c, string family, float pt, FontStyle style = FontStyle.Regular)
        {
            float px = pt * 96f / 72f * S(c);
            string key = family + "|" + px.ToString("0.00") + "|" + (int)style;
            Font f;
            if (!fonts.TryGetValue(key, out f)) { f = new Font(family, px, style, GraphicsUnit.Pixel); fonts[key] = f; }
            return f;
        }

        public static Palette P = Light;
        public static string Mode = "system";          // system | light | dark
        public static event Action Changed;
        public static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

        static bool FontExists(string name) { using (var f = new Font(name, 10)) return f.Name == name; }

        public static bool WindowsUsesDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        public static string Label(string mode) { return mode == "light" ? "Light" : mode == "dark" ? "Dark" : "Same as Windows"; }

        public static void Set(string mode)
        {
            Mode = mode == "light" || mode == "dark" ? mode : "system";
            Refresh();
        }

        // Re-reads the Windows setting (for "system") and tells every window to repaint if the palette changed.
        public static void Refresh()
        {
            var want = Mode == "dark" || (Mode == "system" && WindowsUsesDark()) ? DarkPalette : Light;
            P = want;
            var h = Changed; if (h != null) h();
        }

        // What web pages see as prefers-color-scheme.
        public static CoreWebView2PreferredColorScheme WebScheme
        {
            get { return Mode == "dark" ? CoreWebView2PreferredColorScheme.Dark : Mode == "light" ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Auto; }
        }

        // ---------------------------------------------------------------- title bar (Windows 10 20H1+ / Windows 11)
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void TitleBar(Form f, bool matchFrame)
        {
            if (f == null || !f.IsHandleCreated) return;
            try
            {
                int dark = P.Dark ? 1 : 0;
                if (DwmSetWindowAttribute(f.Handle, 20, ref dark, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref dark, 4);
                // Windows 11: caption in the tab-strip colour, so the title bar and tabs read as one surface (like Chrome).
                int cap = ColorRef(matchFrame ? P.Frame : P.Dialog), txt = ColorRef(P.Text);
                DwmSetWindowAttribute(f.Handle, 35, ref cap, 4);
                DwmSetWindowAttribute(f.Handle, 36, ref txt, 4);
            }
            catch { }   // older Windows: the standard title bar stays
        }

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        // ---------------------------------------------------------------- semantic colours
        // Maps fixed colours used across the app (SeaGreen, Firebrick, DimGray...) to this theme's readable equivalent.
        public static Color Map(Color c)
        {
            int argb = c.ToArgb();
            Func<Color, bool> eq = x => x.ToArgb() == argb;
            if (eq(Color.SeaGreen) || eq(Color.Green) || eq(Light.Good) || eq(DarkPalette.Good)) return P.Good;
            if (eq(Color.Firebrick) || eq(Color.Red) || eq(Color.DarkRed) || eq(Light.Bad) || eq(DarkPalette.Bad)) return P.Bad;
            if (eq(Color.DarkOrange) || eq(Color.Orange) || eq(Light.Warn) || eq(DarkPalette.Warn)) return P.Warn;
            if (eq(Color.DimGray) || eq(Color.Gray) || eq(Color.SlateGray) || eq(Light.Muted) || eq(DarkPalette.Muted)) return P.Muted;
            if (eq(Color.MediumPurple) || eq(Light.Purple) || eq(DarkPalette.Purple)) return P.Purple;
            if (eq(Color.FromArgb(37, 87, 214)) || eq(Light.Accent) || eq(DarkPalette.Accent)) return P.Accent;
            if (eq(SystemColors.ControlText) || eq(Color.Black) || eq(Light.Text) || eq(DarkPalette.Text)) return P.Text;
            return c;
        }

        // ---------------------------------------------------------------- dialogs and other windows
        static readonly ConditionalWeakTable<Control, object> hooked = new ConditionalWeakTable<Control, object>();

        // Themes a whole window now and whenever the theme changes. Containers tagged "alt" get the secondary surface.
        public static void Style(Form f)
        {
            Action apply = () => { ApplyTo(f); TitleBar(f, false); f.Invalidate(true); };
            f.HandleCreated += delegate { TitleBar(f, false); };
            Action onChange = () => { if (f.IsHandleCreated && !f.IsDisposed) f.BeginInvoke(apply); };
            Changed += onChange;
            f.FormClosed += delegate { Changed -= onChange; };
            ApplyTo(f);
        }

        public static void ApplyTo(Control c)
        {
            if (c is ChromeButton) { c.BackColor = c.Parent != null ? c.Parent.BackColor : P.Dialog; c.Invalidate(); return; }
            bool alt = (c.Tag as string) == "alt";
            if (c is Form || c is Panel || c is GroupBox || c is FlowLayoutPanel || c is TableLayoutPanel || c is UserControl)
            {
                c.BackColor = alt ? P.DialogAlt : (c.Parent != null && (c.Parent.Tag as string) == "alt" ? P.DialogAlt : P.Dialog);
                c.ForeColor = P.Text;
                var sc = c as ScrollableControl;
                if (sc != null && sc.AutoScroll && !(c is Form)) NativeTheme(c, "DarkMode_Explorer", "Explorer");   // dark scroll bars
            }
            else if (c is LinkLabel)
            {
                var l = (LinkLabel)c; l.LinkColor = P.Accent; l.ActiveLinkColor = P.Accent; l.VisitedLinkColor = P.Accent; l.BackColor = Color.Transparent;
            }
            else if (c is Label) { c.ForeColor = Map(c.ForeColor); c.BackColor = Color.Transparent; HookForeColor(c); }
            else if (c is CheckBox || c is RadioButton)
            {
                c.ForeColor = P.Text; c.BackColor = Color.Transparent;
                // The standard Windows box keeps the tick clearly visible in both themes.
            }
            else if (c is TextBox) { c.BackColor = P.Input; c.ForeColor = P.Text; ((TextBox)c).BorderStyle = BorderStyle.FixedSingle; }
            else if (c is ComboBox)
            {
                // Windows' own dark drop-down style (as in File Explorer), instead of a white arrow box.
                var cb = (ComboBox)c; cb.FlatStyle = FlatStyle.Standard; cb.BackColor = P.Input; cb.ForeColor = P.Text;
                NativeTheme(c, "DarkMode_CFD", "CFD");
            }
            else if (c is Button)
            {
                var b = (Button)c; b.FlatStyle = FlatStyle.Flat; b.UseVisualStyleBackColor = false;
                bool primary = (b.Tag as string) == "primary";
                b.BackColor = primary ? P.Accent : (P.Dark ? C(0x3C, 0x40, 0x43) : C(0xF1, 0xF3, 0xF4));
                b.ForeColor = primary ? (P.Dark ? C(0x20, 0x21, 0x24) : Color.White) : P.Text;
                b.FlatAppearance.BorderColor = primary ? P.Accent : P.Border;
                b.FlatAppearance.MouseOverBackColor = primary ? ControlPaint.Light(P.Accent, 0.2f) : P.Hover;
                b.FlatAppearance.MouseDownBackColor = primary ? ControlPaint.Dark(P.Accent, 0.05f) : P.Pressed;
            }
            else if (c is ToolStrip) { ((ToolStrip)c).Renderer = Renderer; c.BackColor = P.StatusBar; }
            foreach (Control k in c.Controls) ApplyTo(k);
        }

        // Runs f with windows created as "system-DPI aware": used for dialogs laid out in code. Windows then scales the
        // whole dialog as one picture on a screen with other scaling, so it can never end up half-scaled or cut off.
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        public static T SystemDpi<T>(Func<T> f)
        {
            IntPtr previous = IntPtr.Zero;
            try { previous = SetThreadDpiAwarenessContext(new IntPtr(-2)); } catch { }   // DPI_AWARENESS_CONTEXT_SYSTEM_AWARE
            try { return f(); }
            finally { if (previous != IntPtr.Zero) try { SetThreadDpiAwarenessContext(previous); } catch { } }
        }

        // Native Windows control themes: dark variants exist for drop-downs and scroll bars on Windows 10 1809+ / 11.
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
        static readonly ConditionalWeakTable<Control, object> nativeHooked = new ConditionalWeakTable<Control, object>();

        static void NativeTheme(Control c, string dark, string light)
        {
            Action set = () => { try { SetWindowTheme(c.Handle, P.Dark ? dark : light, null); c.Invalidate(); } catch { } };
            object o;
            if (!nativeHooked.TryGetValue(c, out o)) { nativeHooked.Add(c, true); c.HandleCreated += delegate { set(); }; }
            if (c.IsHandleCreated) set();
        }

        // Labels that change colour later (test results, warnings) keep a readable colour in the current theme.
        static void HookForeColor(Control c)
        {
            object o;
            if (hooked.TryGetValue(c, out o)) return;
            hooked.Add(c, true);
            bool busy = false;
            c.ForeColorChanged += delegate { if (busy) return; busy = true; try { c.ForeColor = Map(c.ForeColor); } finally { busy = false; } };
        }

        // ---------------------------------------------------------------- menus and status bar
        public static readonly ToolStripRenderer Renderer = new ThemeRenderer();

        sealed class ThemeColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return P.MenuBg; } }
            public override Color MenuBorder { get { return P.Separator; } }
            public override Color MenuItemBorder { get { return P.MenuHover; } }
            public override Color MenuItemSelected { get { return P.MenuHover; } }
            public override Color MenuItemSelectedGradientBegin { get { return P.MenuHover; } }
            public override Color MenuItemSelectedGradientEnd { get { return P.MenuHover; } }
            public override Color MenuItemPressedGradientBegin { get { return P.MenuHover; } }
            public override Color MenuItemPressedGradientMiddle { get { return P.MenuHover; } }
            public override Color MenuItemPressedGradientEnd { get { return P.MenuHover; } }
            public override Color ImageMarginGradientBegin { get { return P.MenuBg; } }
            public override Color ImageMarginGradientMiddle { get { return P.MenuBg; } }
            public override Color ImageMarginGradientEnd { get { return P.MenuBg; } }
            public override Color SeparatorDark { get { return P.Separator; } }
            public override Color SeparatorLight { get { return P.MenuBg; } }
            public override Color StatusStripGradientBegin { get { return P.StatusBar; } }
            public override Color StatusStripGradientEnd { get { return P.StatusBar; } }
            public override Color ToolStripBorder { get { return P.Separator; } }
        }

        sealed class ThemeRenderer : ToolStripProfessionalRenderer
        {
            public ThemeRenderer() : base(new ThemeColors()) { RoundedEdges = false; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown) e.TextColor = e.Item.Enabled ? P.Text : P.IconDisabled;
                else if (e.Item.ForeColor == SystemColors.ControlText) e.TextColor = P.Muted;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = P.Text; base.OnRenderArrow(e); }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is StatusStrip) { using (var p = new Pen(P.Separator)) e.Graphics.DrawLine(p, 0, 0, e.ToolStrip.Width, 0); return; }
                base.OnRenderToolStripBorder(e);
            }
        }

        // A coloured icon-font glyph as a menu image.
        public static Bitmap Glyph(string glyph, Color color, int size = 16)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            using (var f = new Font(IconFont, size * 0.8f, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                g.Clear(Color.Transparent);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var b = new SolidBrush(color))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(glyph, f, b, new RectangleF(0, 0, size, size + 1), sf);
            }
            return bmp;
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
    }

    // ==================================================================== round toolbar button with a coloured glyph
    // Still a real Button, so keyboard, screen readers and UI Automation (Invoke) work as before. Text holds the glyph.
    public class ChromeButton : Button
    {
        public Func<Color> Tint = () => Theme.P.Icon;
        public float GlyphPt = 11f;
        public Action<Graphics> PaintBackground;   // optional: draws what lies behind (e.g. the rounded address bar)
        bool hover, down;

        public ChromeButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; TabStop = false; Cursor = Cursors.Hand;
            Size = new Size(36, 36); Margin = new Padding(1, 0, 1, 0);
            Font = new Font(Theme.IconFont, 11f);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (PaintBackground != null) PaintBackground(g); else g.Clear(BackColor.A < 255 ? Theme.P.Toolbar : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Math.Min(Width, Height) - 2;
            var circle = new Rectangle((Width - d) / 2, (Height - d) / 2, d, d);
            if (Enabled && (hover || down))
                using (var b = new SolidBrush(down ? Theme.P.Pressed : Theme.P.Hover)) g.FillEllipse(b, circle);
            if (Focused && ShowFocusCues)
                using (var p = new Pen(Theme.P.Accent, 2f * Theme.S(this))) g.DrawEllipse(p, circle.X + 1, circle.Y + 1, circle.Width - 2, circle.Height - 2);
            var col = Enabled ? Tint() : Theme.P.IconDisabled;
            TextRenderer.DrawText(g, Text, Theme.PxFont(this, Theme.IconFont, GlyphPt), ClientRectangle, col, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
    }

    // ==================================================================== Chrome-style tab strip
    public class ChromeTabStrip : Control
    {
        readonly List<BrowserTab> tabs;
        public BrowserTab Selected;
        public Control NewTabButton;
        public event Action<BrowserTab> TabClicked, TabCloseClicked;
        public event Action Reordered, EmptyDoubleClick;
        int TabH { get { return Theme.Px(this, 34); } }
        int Top0 { get { return Theme.Px(this, 6); } }
        int Left0 { get { return Theme.Px(this, 8); } }
        int Radius { get { return Theme.Px(this, 8); } }
        int MaxW { get { return Theme.Px(this, 240); } }
        int MinW { get { return Theme.Px(this, 56); } }
        int P(float v) { return Theme.Px(this, v); }
        int hoverIndex = -1; bool hoverClose; int dragIndex = -1; Point dragStart; bool dragging;
        readonly Timer spin = new Timer { Interval = 40 }; float spinAngle;
        readonly ToolTip tip = new ToolTip(); int tipIndex = -2;

        public ChromeTabStrip(List<BrowserTab> tabs)
        {
            this.tabs = tabs;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            spin.Tick += delegate { spinAngle = (spinAngle + 18) % 360; if (tabs.Any(t => t.IsLoading)) Invalidate(); else spin.Stop(); };
            AccessibleName = "Tabs"; AccessibleRole = AccessibleRole.PageTabList;
        }

        int TabWidth()
        {
            int avail = Width - Left0 - (NewTabButton != null ? NewTabButton.Width + P(12) : P(12));
            if (tabs.Count == 0) return MaxW;
            return Math.Max(MinW, Math.Min(MaxW, avail / tabs.Count));
        }

        public Rectangle TabRect(int i) { int w = TabWidth(); return new Rectangle(Left0 + i * w, Top0, w, TabH); }
        Rectangle CloseRect(Rectangle r) { int d = P(20); return new Rectangle(r.Right - P(26), r.Y + (r.Height - d) / 2, d, d); }
        bool ShowClose(int i, Rectangle r) { return r.Width >= P(90) || tabs[i] == Selected; }

        // Call after tabs are added, removed or moved.
        public void RefreshTabs()
        {
            if (NewTabButton != null)
            {
                int x = tabs.Count == 0 ? Left0 : TabRect(tabs.Count - 1).Right + P(4);
                NewTabButton.Location = new Point(Math.Min(x, Width - NewTabButton.Width - P(4)), Top0 + (TabH - NewTabButton.Height) / 2);
            }
            if (tabs.Any(t => t.IsLoading) && !spin.Enabled) spin.Start();
            Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); RefreshTabs(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); RefreshTabs(); }
        public new void Invalidate() { if (tabs.Any(t => t.IsLoading) && !spin.Enabled) spin.Start(); base.Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.P; var g = e.Graphics;
            g.Clear(p.Frame);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int sel = Selected == null ? -1 : tabs.IndexOf(Selected);
            for (int i = 0; i < tabs.Count; i++)
            {
                if (i == sel) continue;
                var r = TabRect(i);
                if (i == hoverIndex)
                    using (var b = new SolidBrush(p.TabHover)) using (var path = Theme.RoundRect(new RectangleF(r.X + P(2), r.Y + P(2), r.Width - P(4), r.Height - P(6)), Radius)) g.FillPath(b, path);
                // separators between tabs, hidden next to the selected or hovered tab (as in Chrome)
                if (i + 1 < tabs.Count && i + 1 != sel && i != hoverIndex && i + 1 != hoverIndex)
                    using (var pen = new Pen(p.Separator)) g.DrawLine(pen, r.Right, r.Y + P(9), r.Right, r.Bottom - P(11));
                DrawContent(g, i, r, false);
            }
            if (sel >= 0)
            {
                var r = TabRect(sel);
                using (var path = SelectedPath(r, Radius)) using (var b = new SolidBrush(p.Toolbar)) g.FillPath(b, path);
                DrawContent(g, sel, r, true);
            }
            if (dragging && dragIndex >= 0) using (var pen = new Pen(p.Accent, 2)) { var r = TabRect(dragIndex); g.DrawLine(pen, r.X + P(8), r.Bottom - P(2), r.Right - P(8), r.Bottom - P(2)); }
        }

        // Rounded top corners, flared bottom corners that flow into the toolbar.
        static GraphicsPath SelectedPath(Rectangle r, int radius)
        {
            float rad = radius, L = r.X, R = r.Right, T = r.Y, B = r.Bottom + 1;
            var path = new GraphicsPath();
            path.AddArc(L - 2 * rad, B - 2 * rad, 2 * rad, 2 * rad, 90, -90);
            path.AddLine(L, B - rad, L, T + rad);
            path.AddArc(L, T, 2 * rad, 2 * rad, 180, 90);
            path.AddLine(L + rad, T, R - rad, T);
            path.AddArc(R - 2 * rad, T, 2 * rad, 2 * rad, 270, 90);
            path.AddLine(R, T + rad, R, B - rad);
            path.AddArc(R, B - 2 * rad, 2 * rad, 2 * rad, 180, -90);
            path.CloseFigure();
            return path;
        }

        void DrawContent(Graphics g, int i, Rectangle r, bool selected)
        {
            var p = Theme.P; var t = tabs[i];
            bool close = ShowClose(i, r);
            int isz = P(16);
            var icon = new Rectangle(r.X + P(12), r.Y + (r.Height - isz) / 2 - 1, isz, isz);
            if (r.Width < P(70) && !selected) icon.X = r.X + (r.Width - isz) / 2;
            if (t.IsLoading)
                using (var pen = new Pen(t.IsPrivate ? p.Purple : p.Accent, 2f * Theme.S(this))) g.DrawArc(pen, icon.X + 1, icon.Y + 1, isz - 2, isz - 2, spinAngle, 270);
            else if (t.Favicon != null) g.DrawImage(t.Favicon, icon);
            else TextRenderer.DrawText(g, t.IsPrivate ? "\uE727" : (t.IsInternal ? "\uEA18" : "\uE774"), Theme.PxFont(this, Theme.IconFont, 10f), icon,
                t.IsPrivate ? p.Purple : p.Blue, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (t.IsPrivate) using (var b = new SolidBrush(p.Purple)) g.FillEllipse(b, icon.Right - P(4), icon.Bottom - P(4), P(6), P(6));
            int textLeft = icon.Right + P(8), textRight = close ? r.Right - P(30) : r.Right - P(10);
            if (textRight - textLeft > P(12))
                TextRenderer.DrawText(g, t.Title ?? "", Theme.PxFont(this, "Segoe UI", 9.5f), new Rectangle(textLeft, r.Y, textRight - textLeft, r.Height - 2), selected ? p.TabText : p.TabTextInactive,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (close)
            {
                var cr = CloseRect(r);
                if (i == hoverIndex && hoverClose) using (var b = new SolidBrush(p.Hover)) g.FillEllipse(b, cr);
                TextRenderer.DrawText(g, "\uE711", Theme.PxFont(this, Theme.IconFont, 7.5f), cr, p.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        int HitTab(Point pt) { for (int i = 0; i < tabs.Count; i++) if (TabRect(i).Contains(pt)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragIndex >= 0 && e.Button == MouseButtons.Left)
            {
                if (!dragging && Math.Abs(e.X - dragStart.X) > P(6)) dragging = true;
                if (dragging)
                {
                    int target = Math.Max(0, Math.Min(tabs.Count - 1, (e.X - Left0) / Math.Max(1, TabWidth())));
                    if (target != dragIndex)
                    {
                        var t = tabs[dragIndex]; tabs.RemoveAt(dragIndex); tabs.Insert(target, t); dragIndex = target;
                        if (Reordered != null) Reordered();
                        RefreshTabs();
                    }
                    return;
                }
            }
            int h = HitTab(e.Location);
            bool hc = h >= 0 && ShowClose(h, TabRect(h)) && CloseRect(TabRect(h)).Contains(e.Location);
            if (h != hoverIndex || hc != hoverClose) { hoverIndex = h; hoverClose = hc; Invalidate(); }
            if (h != tipIndex) { tipIndex = h; tip.SetToolTip(this, h >= 0 ? tabs[h].Title : ""); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverIndex = -1; hoverClose = false; tipIndex = -2; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = HitTab(e.Location);
            if (i < 0) return;
            var r = TabRect(i);
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && ShowClose(i, r) && CloseRect(r).Contains(e.Location)))
            { if (TabCloseClicked != null) TabCloseClicked(tabs[i]); return; }
            if (e.Button == MouseButtons.Left)
            {
                dragIndex = i; dragStart = e.Location; dragging = false;
                if (TabClicked != null) TabClicked(tabs[i]);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragIndex = -1; if (dragging) { dragging = false; Invalidate(); } }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (HitTab(e.Location) < 0 && e.Button == MouseButtons.Left && EmptyDoubleClick != null) EmptyDoubleClick();
        }

        protected override void Dispose(bool disposing) { if (disposing) { spin.Dispose(); tip.Dispose(); } base.Dispose(disposing); }

        // Screen readers see each tab as a page tab that can be selected.
        protected override AccessibleObject CreateAccessibilityInstance() { return new StripAccessible(this); }

        sealed class StripAccessible : ControlAccessibleObject
        {
            readonly ChromeTabStrip s;
            public StripAccessible(ChromeTabStrip s) : base(s) { this.s = s; }
            public override AccessibleRole Role { get { return AccessibleRole.PageTabList; } }
            public override int GetChildCount() { return s.tabs.Count + (s.NewTabButton != null ? 1 : 0); }
            public override AccessibleObject GetChild(int index)
            {
                if (index >= 0 && index < s.tabs.Count) return new TabAccessible(s, index, this);
                if (index == s.tabs.Count && s.NewTabButton != null) return s.NewTabButton.AccessibilityObject;
                return null;
            }
        }

        sealed class TabAccessible : AccessibleObject
        {
            readonly ChromeTabStrip s; readonly int i; readonly AccessibleObject parent;
            public TabAccessible(ChromeTabStrip s, int i, AccessibleObject parent) { this.s = s; this.i = i; this.parent = parent; }
            BrowserTab T { get { return i < s.tabs.Count ? s.tabs[i] : null; } }
            public override string Name { get { return T == null ? "" : (T.IsPrivate ? "Private: " : "") + T.Title; } }
            public override AccessibleRole Role { get { return AccessibleRole.PageTab; } }
            public override AccessibleObject Parent { get { return parent; } }
            public override AccessibleStates State { get { return AccessibleStates.Selectable | AccessibleStates.Focusable | (T != null && T == s.Selected ? AccessibleStates.Selected : AccessibleStates.None); } }
            public override Rectangle Bounds { get { return s.RectangleToScreen(s.TabRect(i)); } }
            public override string DefaultAction { get { return "Select"; } }
            public override void DoDefaultAction() { if (T != null && s.TabClicked != null) s.TabClicked(T); }
        }
    }

    // ==================================================================== rounded address bar (omnibox)
    // Holds the site-security chip, the text box and the bookmark star inside one pill, like Chrome's address bar.
    public class Omnibox : Panel
    {
        public readonly Control Chip; public readonly TextBox Box; public readonly Control Star;
        bool hover;

        public Omnibox(Control chip, TextBox box, Control star)
        {
            Chip = chip; Box = box; Star = star;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 36;
            box.BorderStyle = BorderStyle.None; box.Dock = DockStyle.None;
            Controls.Add(chip); Controls.Add(box); Controls.Add(star);
            box.GotFocus += delegate { Restyle(); }; box.LostFocus += delegate { Restyle(); };
            EventHandler enter = delegate { hover = true; Restyle(); };
            EventHandler leave = delegate { hover = ClientRectangle.Contains(PointToClient(Cursor.Position)); Restyle(); };
            foreach (Control c in new[] { (Control)this, chip, box, star }) { c.MouseEnter += enter; c.MouseLeave += leave; }
            MouseDown += delegate { box.Focus(); };
            Cursor = Cursors.IBeam;
        }

        public Color Fill { get { return Box.Focused ? Theme.P.OmniboxFocus : hover ? Theme.P.OmniboxHover : Theme.P.Omnibox; } }

        public void Restyle()
        {
            Box.BackColor = Fill; Box.ForeColor = Theme.P.Text;
            Chip.Invalidate(); Star.BackColor = Fill; Star.Invalidate();
            var cb = Star as ChromeButton; if (cb != null) cb.PaintBackground = g => PaintSurfaceFor(Star, g);
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Box.Font = Theme.PxFont(this, "Segoe UI", 11f); PerformLayout(); Invalidate(); }

        // Oval layout: the security chip is an oval centred in the left rounded end (the same gap all round), the star a
        // circle centred in the right rounded end, and the text sits between them, vertically centred.
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int h = Height, r = h / 2;
            Chip.Location = new Point((h - Chip.Height) / 2, (h - Chip.Height) / 2);
            Star.Location = new Point(Width - r - Star.Width / 2, (h - Star.Height) / 2);
            int left = Chip.Right + Theme.Px(this, 10), right = Star.Left - Theme.Px(this, 6);
            Box.SetBounds(left, (h - Box.PreferredHeight) / 2 + 1, Math.Max(20, right - left), Box.PreferredHeight);
        }

        // The chip and the star are drawn on top of this surface: they call this first, so the oval (and its focus
        // ring) shows around them instead of a square patch over the rounded ends.
        public void PaintSurfaceFor(Control child, Graphics g)
        {
            var state = g.Save();
            g.TranslateTransform(-child.Left, -child.Top);
            DrawSurface(g);
            g.Restore(state);
        }

        protected override void OnPaint(PaintEventArgs e) { DrawSurface(e.Graphics); }

        void DrawSurface(Graphics g)
        {
            var p = Theme.P;
            g.Clear(p.Toolbar);   // the toolbar colour shows around the rounded ends
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, Height / 2f))
            {
                using (var b = new SolidBrush(Fill)) g.FillPath(b, path);
                if (Box.Focused)
                {
                    float w = 2f * Theme.S(this), o = w / 2 + 0.5f;
                    using (var ring = Theme.RoundRect(new RectangleF(o, o, Width - 2 * o - 1, Height - 2 * o - 1), (Height - 2 * o) / 2f))
                    using (var pen = new Pen(p.Accent, w)) g.DrawPath(pen, ring);
                }
                else if (p.Dark == false && Fill == p.OmniboxFocus) using (var pen = new Pen(p.Separator)) g.DrawPath(pen, path);
            }
        }
    }
}
