// CSI BastionBrowser - main window: tabs, toolbar, security badge, menus, health monitoring and self-healing.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace BastionBrowser
{
    public class MainForm : Form
    {
        public static readonly string Version = AppVersion.Text;   // MAJOR.MINOR.PATCH from the VERSION file
        public CoreWebView2Environment Env;
        readonly List<BrowserTab> tabs = new List<BrowserTab>();
        readonly Stack<string> closedTabs = new Stack<string>();
        readonly HashSet<string> insecureAllowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> insecureAllowedPrivate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Healing = new List<string>();
        BrowserTab current;
        readonly bool restore, safeMode;
        readonly string selfTestOut;
        bool engineBusy, sessionDirty, clearedOnExit, isFullScreen, dohHealed, gpuHealed;
        int gpuCrashes;
        readonly List<DateTime> engineRestarts = new List<DateTime>();
        FormWindowState preFsState; FormBorderStyle preFsBorder;
        List<Pages.Check> lastSelfTest; bool selfTestRunning;
        public DateTime Started = DateTime.Now;

        // UI
        Panel tabRow, toolbar, content;
        ChromeTabStrip tabStrip;
        ChromeButton backBtn, fwdBtn, reloadBtn, homeBtn, menuBtn, newTabBtn, starBtn;
        Button shieldBtn;
        Omnibox omni;
        TextBox address;
        StatusStrip status;
        ToolStripStatusLabel statusText, blockedText, healthText, tunnelText, updateText;
        ToolStripMenuItem updateMenu, rollbackMenu;
        ContextMenuStrip mainMenu;
        Timer healthTimer;
        static readonly string IconFont = Theme.IconFont;

        readonly string startUrl;

        // This process is a private window with Tor (see Tor.cs): every tab is private and goes through Tor, nothing is saved.
        public static bool TorMode;
        const string TorTitle = "Private window with Tor - CSI BastionBrowser";
        // A Tor window's home is its Tor tab (which shows the connection state), not the normal home page.
        static string HomeUrl { get { return TorMode ? "bastion://newtab" : Settings.Current.HomePage; } }

        public MainForm(bool restore, bool safeMode, string selfTestOut, string startUrl = null)
        {
            this.startUrl = startUrl;
            this.restore = restore; this.safeMode = safeMode; this.selfTestOut = selfTestOut;
            Text = TorMode ? TorTitle : "CSI BastionBrowser";
            // Layout is written for 100 % scaling; Windows Forms scales it to each screen's DPI (per-monitor, see app.manifest).
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.Manual;
            Load += delegate { PlaceWindow(); RescaleUi(); };
            DpiChanged += delegate { BeginInvoke((Action)RescaleUi); };
            FormClosing += delegate { RememberWindow(); };
            Font = new Font("Segoe UI", 9.5f);
            Theme.Set(Settings.Current != null ? Settings.Current.Theme : "system");
            BackColor = Theme.P.Frame;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (selfTestOut != null) { ShowInTaskbar = false; WindowState = FormWindowState.Minimized; }

            BuildUi();
            Theme.Changed += OnThemeChanged;
            // "Same as Windows": follow the Windows light/dark switch while running.
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnWindowsPreferenceChanged;
            HandleCreated += delegate { Theme.TitleBar(this, true); };
            FormClosed += delegate { Theme.Changed -= OnThemeChanged; Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnWindowsPreferenceChanged; };
            WireRelayEvents();
            Shown += async delegate { await StartAsync(); };
            Move += delegate { foreach (var t in tabs) if (t.Controller != null) t.Controller.NotifyParentWindowPositionChanged(); };
        }

        // Automated tests run the window off-screen and must not take the keyboard focus from the person using the PC.
        protected override bool ShowWithoutActivation { get { return Settings.DebugPort > 0 || base.ShowWithoutActivation; } }

        static bool FontExists(string name)
        {
            using (var f = new Font(name, 10)) return f.Name == name;
        }

        // ================================================================== UI construction
        void BuildUi()
        {
            // Tab strip: Chrome-style tabs on the window frame colour, "+" right after the last tab.
            tabRow = new Panel { Dock = DockStyle.Top, Height = 40, Padding = Padding.Empty };
            tabStrip = new ChromeTabStrip(tabs) { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5f) };
            tabStrip.TabClicked += t => SelectTab(t);
            tabStrip.TabCloseClicked += t => CloseTab(t);
            tabStrip.Reordered += () => { sessionDirty = true; };
            tabStrip.EmptyDoubleClick += async () => await OpenTab(HomeUrl, false);
            newTabBtn = IconButton("\uE710", "New tab (Ctrl+T)", async delegate { await OpenTab(HomeUrl, false); }, () => Theme.P.Blue);
            newTabBtn.Size = new Size(30, 30);
            tabStrip.Controls.Add(newTabBtn);
            tabStrip.NewTabButton = newTabBtn;
            tabRow.Controls.Add(tabStrip);

            // Toolbar: coloured round buttons and the rounded address bar.
            toolbar = new Panel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(6, 5, 8, 5) };
            toolbar.Paint += (s, e) => { using (var p = new Pen(Theme.P.Separator)) e.Graphics.DrawLine(p, 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1); };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = Padding.Empty, BackColor = Color.Transparent };
            backBtn = IconButton("\uE72B", "Back (Alt+Left)", delegate { if (current != null) current.GoBack(); }, () => Theme.P.Blue);
            fwdBtn = IconButton("\uE72A", "Forward (Alt+Right)", delegate { if (current != null) current.GoForward(); }, () => Theme.P.Blue);
            reloadBtn = IconButton("\uE72C", "Reload (F5)", delegate { ReloadOrStop(); }, () => reloadBtn.Text == "\uE711" ? Theme.P.Red : Theme.P.Green);
            homeBtn = IconButton("\uE80F", "Home", delegate { GoHome(); }, () => Theme.P.Orange);
            shieldBtn = new Button { FlatStyle = FlatStyle.Flat, Height = 28, Width = 150, Cursor = Cursors.Hand, TabStop = false };
            shieldBtn.FlatAppearance.BorderSize = 0;
            shieldBtn.Paint += PaintShield;
            shieldBtn.Click += delegate { ShowSiteInfo(); };
            shieldBtn.AccessibleName = "Site security";
            address = new TextBox
            {
                Font = new Font("Segoe UI", 11f), BorderStyle = BorderStyle.None,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.CustomSource
            };
            address.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; addressEditing = false; Go(address.Text); return; }
                if (e.KeyCode != Keys.Escape && !e.Control && !e.Alt && e.KeyCode != Keys.Tab) addressEditing = true;
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; addressEditing = false; UpdateChrome(true); if (current != null && current.Controller != null) current.Controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); }
            };
            address.Enter += delegate { BeginInvoke((Action)address.SelectAll); };
            address.AccessibleName = "Address and search bar";
            address.MouseUp += (s, e) => { if (address.SelectionLength == 0 && address.Tag == null) { address.SelectAll(); address.Tag = 1; } };
            address.Leave += delegate { address.Tag = null; addressEditing = false; };
            starBtn = IconButton("\uE734", "Bookmark this page (Ctrl+D)", delegate { ToggleBookmark(); }, () => starBtn.Text == "\uE735" ? Theme.P.Gold : Theme.P.Muted);
            starBtn.Size = new Size(30, 30); starBtn.GlyphPt = 10.5f;
            menuBtn = IconButton("\uE712", "Menu", delegate { mainMenu.Show(menuBtn, new Point(menuBtn.Width - mainMenu.Width, menuBtn.Height)); }, () => Theme.P.Icon);
            omni = new Omnibox(shieldBtn, address, starBtn) { Dock = DockStyle.Fill, Margin = new Padding(8, 0, 8, 0) };
            for (int i = 0; i < 6; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles[4] = new ColumnStyle(SizeType.Percent, 100);
            grid.Controls.Add(backBtn, 0, 0); grid.Controls.Add(fwdBtn, 1, 0); grid.Controls.Add(reloadBtn, 2, 0); grid.Controls.Add(homeBtn, 3, 0);
            grid.Controls.Add(omni, 4, 0); grid.Controls.Add(menuBtn, 5, 0);
            toolbar.Controls.Add(grid);

            content = new Panel { Dock = DockStyle.Fill };

            status = new StatusStrip { SizingGrip = true, Renderer = Theme.Renderer };
            statusText = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            blockedText = new ToolStripStatusLabel { ToolTipText = "Trackers blocked this session" };
            healthText = new ToolStripStatusLabel { Text = "\u25CF Starting...", ForeColor = Theme.P.Warn, IsLink = false, ToolTipText = "Click for the security check-up" };
            healthText.Click += async delegate { await OpenTab("bastion://diagnostics", false); };
            tunnelText = new ToolStripStatusLabel { Visible = false, IsLink = false };
            updateText = new ToolStripStatusLabel { Visible = false, IsLink = true, ForeColor = Color.FromArgb(37, 87, 214), ToolTipText = "Click to install the update" };
            updateText.Click += async delegate
            {
                if (stagedUpdate != null && Updater.ValidateStaged(stagedUpdate, stagedInfo.Version) == null) { StartInstallerAndClose(stagedUpdate, false); return; }
                if (Updater.Available != null) await InstallUpdateAsync(Updater.Available);
            };
            tunnelText.Click += delegate { ShowSettings(); };
            status.Items.AddRange(new ToolStripItem[] { statusText, updateText, tunnelText, blockedText, healthText });

            Controls.Add(content); Controls.Add(toolbar); Controls.Add(tabRow); Controls.Add(status);
            toolbar.SendToBack(); tabRow.SendToBack(); content.BringToFront();
            BuildMenu();
            ApplyTheme();
        }

        // Repaints the whole window in the current theme (light/dark), including the open web pages' colour scheme.
        void ApplyTheme()
        {
            var p = Theme.P;
            BackColor = p.Frame;
            tabRow.BackColor = p.Frame; tabStrip.BackColor = p.Frame; newTabBtn.BackColor = p.Frame;
            toolbar.BackColor = p.Toolbar;
            foreach (var b in new[] { backBtn, fwdBtn, reloadBtn, homeBtn, menuBtn }) b.BackColor = p.Toolbar;
            omni.Restyle();
            shieldBtn.BackColor = p.Toolbar;
            content.BackColor = p.Page;
            status.BackColor = p.StatusBar;
            statusText.ForeColor = p.Muted; blockedText.ForeColor = p.Muted;
            healthText.ForeColor = Theme.Map(healthText.ForeColor); tunnelText.ForeColor = Theme.Map(tunnelText.ForeColor);
            updateText.ForeColor = p.Accent;
            ThemeMenu(mainMenu.Items);
            foreach (var t in tabs) t.ApplyTheme();
            Theme.TitleBar(this, true);
            UpdateShieldWidth();
            Invalidate(true);
            tabStrip.RefreshTabs();
        }

        void OnThemeChanged() { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)ApplyTheme); }

        // ================================================================== screen size and scaling
        // Fonts, icons and the custom-drawn parts follow the DPI of the screen the window is on (also after moving it).
        void RescaleUi()
        {
            // Fixed sizes are set here from the screen's DPI (100 % = the numbers below), so nothing depends on
            // WinForms auto-scaling having run; this runs at start-up and every time the window changes screen.
            Func<int, int> px = v => Theme.Px(this, v);
            SuspendLayout();
            tabRow.Height = px(40);
            toolbar.Height = px(46);
            toolbar.Padding = new Padding(px(6), px(5), px(8), px(5));
            foreach (var b in new[] { backBtn, fwdBtn, reloadBtn, homeBtn, menuBtn }) { b.Size = new Size(px(36), px(36)); b.Margin = new Padding(px(1), 0, px(1), 0); }
            newTabBtn.Size = new Size(px(30), px(30));
            starBtn.Size = new Size(px(30), px(30));
            shieldBtn.Height = px(28);
            omni.Margin = new Padding(px(8), 0, px(8), 0);
            ResumeLayout(true);
            address.Font = Theme.PxFont(this, "Segoe UI", 11f);
            int icon = Theme.Px(this, 16);
            mainMenu.ImageScalingSize = new Size(icon, icon);
            ThemeMenu(mainMenu.Items);
            omni.PerformLayout();
            UpdateShieldWidth();
            tabStrip.RefreshTabs();
            Invalidate(true);
        }

        // Opens where it was last closed (if that screen is still there), otherwise sized to the current screen:
        // 80 % of the work area on large screens, nearly all of it on small ones, centred.
        void PlaceWindow()
        {
            if (Settings.DebugPort > 0)
            {
                // Automated test: real size, off-screen, never in front of the person using the PC.
                // CSI_BASTIONBROWSER_TEST_POS = "x,y" picks the screen whose DPI is tested (the nearest screen applies).
                var pos = new Point(-6000, -6000);
                var env = (Environment.GetEnvironmentVariable("CSI_BASTIONBROWSER_TEST_POS") ?? "").Split(',');
                int tx, ty; if (env.Length == 2 && int.TryParse(env[0], out tx) && int.TryParse(env[1], out ty)) pos = new Point(tx, ty);
                Bounds = new Rectangle(pos, new Size(Theme.Px(this, 1380), Theme.Px(this, 900)));
                return;
            }
            Rectangle saved; bool max;
            if (TryParseBounds(Settings.Current.WindowBounds, out saved, out max) && Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(saved) && Rectangle.Intersect(sc.WorkingArea, saved).Width >= 200 && Rectangle.Intersect(sc.WorkingArea, saved).Height >= 150))
            {
                Bounds = saved;
                if (max) WindowState = FormWindowState.Maximized;
                return;
            }
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            bool small = work.Width < Theme.Px(this, 1300) || work.Height < Theme.Px(this, 800);
            int w = small ? work.Width : (int)(work.Width * 0.8), h = small ? work.Height : (int)(work.Height * 0.85);
            w = Math.Min(w, work.Width); h = Math.Min(h, work.Height);
            Bounds = new Rectangle(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h);
            if (small) WindowState = FormWindowState.Maximized;
        }

        void RememberWindow()
        {
            if (TorMode || Settings.DebugPort > 0 || selfTestOut != null || Settings.Current == null || isFullScreen) return;
            var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (r.Width < 200 || r.Height < 150) return;
            Settings.Current.WindowBounds = r.X + "," + r.Y + "," + r.Width + "," + r.Height + "," + (WindowState == FormWindowState.Maximized ? "max" : "normal");
            try { Settings.Current.Save(); } catch { }
        }

        static bool TryParseBounds(string s, out Rectangle r, out bool max)
        {
            r = Rectangle.Empty; max = false;
            var p = (s ?? "").Split(',');
            int x, y, w, h;
            if (p.Length != 5 || !int.TryParse(p[0], out x) || !int.TryParse(p[1], out y) || !int.TryParse(p[2], out w) || !int.TryParse(p[3], out h) || w < 200 || h < 150) return false;
            r = new Rectangle(x, y, w, h); max = p[4] == "max";
            return true;
        }

        void OnWindowsPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (Theme.Mode != "system" || e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
            bool dark = Theme.WindowsUsesDark();
            if (dark != Theme.P.Dark && IsHandleCreated && !IsDisposed) BeginInvoke((Action)Theme.Refresh);
        }

        // Menu items carry "glyph|colour" in Tag: the coloured icon is redrawn for the current theme.
        void ThemeMenu(ToolStripItemCollection items)
        {
            foreach (ToolStripItem it in items)
            {
                var spec = it.Tag as string;
                if (spec != null && spec.Contains("|"))
                {
                    var parts = spec.Split('|');
                    var old = it.Image;
                    it.Image = Theme.Glyph(parts[0], MenuColor(parts[1]), Theme.Px(this, 16));
                    if (old != null) old.Dispose();
                }
                var dd = it as ToolStripDropDownItem;
                if (dd != null && dd.HasDropDownItems) ThemeMenu(dd.DropDownItems);
            }
        }

        static Color MenuColor(string name)
        {
            var p = Theme.P;
            switch (name)
            {
                case "blue": return p.Blue; case "green": return p.Green; case "red": return p.Red; case "orange": return p.Orange;
                case "gold": return p.Gold; case "purple": return p.Purple; case "teal": return p.Teal; default: return p.Icon;
            }
        }

        ChromeButton IconButton(string glyph, string tip, EventHandler click, Func<Color> tint)
        {
            var b = new ChromeButton { Text = glyph, Tint = tint };
            new ToolTip().SetToolTip(b, tip);
            // Screen readers (and UI automation) get the plain name, not the icon-font glyph.
            b.AccessibleName = tip.Split('(')[0].Trim();
            b.AccessibleRole = AccessibleRole.PushButton;
            b.Click += click;
            return b;
        }

        void BuildMenu()
        {
            mainMenu = new ContextMenuStrip { Font = new Font("Segoe UI", 10f), ShowImageMargin = true, Renderer = Theme.Renderer, Padding = new Padding(0, 4, 0, 4) };
            if (Settings.DebugPort > 0)
            {
                // Automated test only: the off-screen test window never has focus (the person keeps working), so Windows
                // would close the menu at once ("AppFocusChange"); keep it open until the test picks an item.
                mainMenu.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange) e.Cancel = true; };
            }
            Action<string, string, Action> add = (text, keys, act) =>
            {
                var it = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys };
                it.Click += delegate { BeginInvoke(act); };   // runs after the menu has closed
                mainMenu.Items.Add(it);
            };
            add("New tab", "Ctrl+T", async () => await OpenTab(HomeUrl, false));
            add("New private tab", "Ctrl+Shift+N", async () => await OpenTab("bastion://newtab", true));
            if (!TorMode) add("New private window with Tor", "Alt+Shift+N", () => OpenTorWindow());
            else add("New Tor circuit", "", () => NewTorCircuit());
            add("Reopen closed tab", "Ctrl+Shift+T", async () => await ReopenClosed());
            mainMenu.Items.Add(new ToolStripSeparator());
            add("History", "Ctrl+H", async () => await OpenTab("bastion://history", false));
            add("Downloads", "Ctrl+J", () => { if (current != null && current.Core != null) current.Core.OpenDefaultDownloadDialog(); });
            var bm = new ToolStripMenuItem("Bookmarks");
            bm.DropDownOpening += delegate
            {
                bm.DropDownItems.Clear();
                var addB = new ToolStripMenuItem("Bookmark this page") { ShortcutKeyDisplayString = "Ctrl+D" };
                addB.Click += delegate { ToggleBookmark(); };
                bm.DropDownItems.Add(addB);
                if (Store.Bookmarks.Count > 0) bm.DropDownItems.Add(new ToolStripSeparator());
                foreach (var b in Store.Bookmarks)
                {
                    var url = b.Url;
                    var it = new ToolStripMenuItem(string.IsNullOrEmpty(b.Title) ? b.Url : b.Title);
                    it.Click += delegate { if (current != null) current.Navigate(url); };
                    bm.DropDownItems.Add(it);
                }
            };
            bm.DropDownItems.Add("(loading)");
            mainMenu.Items.Add(bm);
            mainMenu.Items.Add(new ToolStripSeparator());
            add("Zoom in", "Ctrl +", () => Zoom(1.1));
            add("Zoom out", "Ctrl -", () => Zoom(1 / 1.1));
            add("Reset zoom", "Ctrl+0", () => Zoom(0));
            add("Find on page", "Ctrl+F", () => { if (current != null && current.Controller != null) { current.Controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); SendKeys.Send("^f"); } });
            add("Print", "Ctrl+P", () => { if (current != null && current.Core != null) current.Core.ShowPrintUI(); });
            add("Full screen", "F11", () => SetFullScreen(!isFullScreen));
            mainMenu.Items.Add(new ToolStripSeparator());
            add("Security check-up", "Ctrl+Shift+S", async () => await OpenTab("bastion://diagnostics", false));
            add("Settings", "", () => ShowSettings());
            add("Clear browsing data", "Ctrl+Shift+Del", () => ClearData());
            add("Developer tools", "F12", () => { if (current != null && current.Core != null) current.Core.OpenDevToolsWindow(); });
            mainMenu.Items.Add(new ToolStripSeparator());
            add("What's new", "", async () => await OpenTab("bastion://whatsnew", false));
            updateMenu = new ToolStripMenuItem("Check for updates...");
            updateMenu.Click += delegate { BeginInvoke((Action)(async () => await CheckForUpdatesInteractive())); };
            mainMenu.Items.Add(updateMenu);
            add("Install update from file...", "", () => InstallFromFile());
            rollbackMenu = new ToolStripMenuItem("Roll back to the previous version...");
            rollbackMenu.Click += delegate { BeginInvoke((Action)RollBack); };
            mainMenu.Items.Add(rollbackMenu);
            mainMenu.Opening += delegate
            {
                string bv = Updater.BackupVersion();
                rollbackMenu.Enabled = bv != null; rollbackMenu.Text = bv != null ? "Roll back to version " + bv + "..." : "Roll back (no previous version kept)";
                updateMenu.Text = Updater.Available != null ? "Install update " + Updater.Available.VersionText + "..." : "Check for updates...";
            };
            add("About CSI BastionBrowser", "", () => MessageBox.Show(this,
                "CSI BastionBrowser version " + Version + "  (major.minor.patch)\n\nEngine: Chromium (Microsoft Edge WebView2) " + (Env != null ? Env.BrowserVersionString : "") +
                "\n\nHardened defaults: HTTPS-Only, encrypted DNS, post-quantum TLS, tracker blocking, strict certificate checks, site isolation, self-healing.",
                "About CSI BastionBrowser", MessageBoxButtons.OK, MessageBoxIcon.Information));
            add("Exit", "", () => Close());

            // Light / dark / follow Windows, one click away (also in Settings).
            var look = new ToolStripMenuItem("Appearance") { Tag = "\uE790|purple" };
            foreach (var mode in new[] { "system", "light", "dark" })
            {
                var m = mode;
                var it = new ToolStripMenuItem(Theme.Label(m)) { Tag = (m == "light" ? "\uE706|orange" : m == "dark" ? "\uE708|blue" : "\uE7F4|teal") };
                it.Click += delegate { if (!TorMode) { Settings.Current.Theme = m; Settings.Current.Save(); } Theme.Set(m); };
                look.DropDownItems.Add(it);
            }
            look.DropDownOpening += delegate { foreach (ToolStripMenuItem it in look.DropDownItems) it.Checked = it.Text == Theme.Label(Theme.Mode); };
            look.DropDown.Renderer = Theme.Renderer;
            mainMenu.Items.Insert(mainMenu.Items.IndexOf(mainMenu.Items.Cast<ToolStripItem>().First(i => i.Text == "Settings")) + 1, look);

            if (TorMode)
            {
                // A Tor window keeps nothing and changes nothing: no history, settings, updates or data clean-up here
                // (those belong to the normal window; this window's data is deleted when it closes).
                var drop = new HashSet<string> { "New private tab", "Reopen closed tab", "History", "Settings", "Clear browsing data", "What's new",
                                                 "Install update from file...", updateMenu.Text, rollbackMenu.Text };
                foreach (var it in mainMenu.Items.Cast<ToolStripItem>().Where(i => drop.Contains(i.Text)).ToList()) mainMenu.Items.Remove(it);
                // No two separators in a row after the removals.
                for (int i = mainMenu.Items.Count - 1; i > 0; i--)
                    if (mainMenu.Items[i] is ToolStripSeparator && mainMenu.Items[i - 1] is ToolStripSeparator) mainMenu.Items.RemoveAt(i);
                var about = new ToolStripMenuItem("About Tor windows") { Tag = "\uE946|purple" };
                about.Click += delegate { BeginInvoke((Action)(() => MessageBox.Show(this, TorAboutText(), "Private window with Tor", MessageBoxButtons.OK, MessageBoxIcon.Information))); };
                mainMenu.Items.Insert(mainMenu.Items.IndexOf(mainMenu.Items.Cast<ToolStripItem>().First(i => i.Text == "Exit")), about);
            }

            var icons = new Dictionary<string, string>
            {
                { "New tab", "\uE710|blue" }, { "New private tab", "\uE727|purple" }, { "Reopen closed tab", "\uE7A7|blue" },
                { "New private window with Tor", "\uE774|purple" }, { "New Tor circuit", "\uE895|purple" },
                { "History", "\uE81C|teal" }, { "Downloads", "\uE896|blue" }, { "Bookmarks", "\uE734|gold" },
                { "Zoom in", "\uE8A3|icon" }, { "Zoom out", "\uE71F|icon" }, { "Find on page", "\uE721|icon" }, { "Print", "\uE749|icon" },
                { "Full screen", "\uE740|icon" }, { "Security check-up", "\uEA18|green" }, { "Settings", "\uE713|icon" },
                { "Clear browsing data", "\uE74D|red" }, { "Developer tools", "\uE943|orange" }, { "What's new", "\uE789|purple" },
                { "Install update from file...", "\uE8E5|blue" }, { "About CSI BastionBrowser", "\uE946|blue" }, { "Exit", "\uE7E8|red" },
            };
            foreach (ToolStripItem it in mainMenu.Items) { string spec; if (icons.TryGetValue(it.Text, out spec)) it.Tag = spec; }
            updateMenu.Tag = "\uE895|green"; rollbackMenu.Tag = "\uE7A7|orange";
            bm.DropDown.Renderer = Theme.Renderer;
        }

        // ================================================================== Startup & engine
        // ================================================================== Encrypted tunnel
        Timer tunnelTimer;
        int tunnelFailures;

        async Task<TunnelStatus> ProbeTunnelAsync()
        {
            var s = Settings.Current;
            string host = s.TunnelHost, user = s.TunnelUser, pass = s.GetTunnelPassword(); int port = s.TunnelPort;
            return await Task.Run(() => TunnelMonitor.Probe(host, port, user, pass));
        }

        // Decides how the engine must route traffic for this tunnel state. Returns true if that changed.
        bool DecideTunnelRoute(TunnelStatus st)
        {
            var s = Settings.Current;
            string want = null;
            if (st.State == "intercepted" || st.State == "cert-invalid" || st.State == "misconfigured") want = s.TunnelKillSwitch ? "block" : "direct"; // never send the password
            else if (!st.Ok && !s.TunnelKillSwitch && tunnelFailures >= 2) want = "direct";
            // With the kill switch on and the server merely down, the engine keeps pointing at the tunnel: nothing leaks, and it
            // recovers by itself the moment the server is back.
            if (want == Settings.TunnelOverride) return false;
            Settings.TunnelOverride = want;
            if (want == "block") Heal("Tunnel " + TunnelMonitor.Describe(st) + " - browsing is paused by the kill switch so nothing leaks outside the tunnel. " + st.Detail);
            else if (want == "direct") Heal("Tunnel " + TunnelMonitor.Describe(st) + " - temporarily browsing directly (kill switch is off). It will reconnect automatically.");
            else Heal("Encrypted tunnel restored - all traffic goes through " + s.TunnelLabel + " again.");
            return true;
        }

        void ShowTunnelStatus(TunnelStatus st)
        {
            var s = Settings.Current;
            if (s.TunnelEnabled && s.GuardReason() != null) { tunnelText.Text = "Tunnel: off (work-device guard)"; tunnelText.ForeColor = Theme.P.Muted; tunnelText.Visible = true; return; }
            tunnelText.Visible = s.TunnelActive;
            if (!s.TunnelActive || st == null) return;
            tunnelText.Text = "\uD83D\uDD12 Tunnel: " + TunnelMonitor.Describe(st) + (Settings.TunnelOverride == "block" ? " - paused" : Settings.TunnelOverride == "direct" ? " - direct" : "");
            tunnelText.ForeColor = st.Ok && Settings.TunnelOverride == null ? Theme.P.Good : Theme.P.Bad;
            tunnelText.ToolTipText = st.Detail;
        }

        async Task CheckTunnelAsync(bool restartIfChanged)
        {
            var s = Settings.Current;
            if (!s.TunnelActive) { Settings.TunnelOverride = null; ShowTunnelStatus(null); return; }
            if (s.IsNord && s.TunnelHost == null) await RefreshNordAsync(true, false);   // respects the back-off: no request while waiting
            var st = await ProbeTunnelAsync();
            // NordVPN failover: if this server is unreachable, try the next recommended one (then refresh the list once).
            if (s.IsNord && st.State == "unreachable" && s.NordServers.Count > 0)
            {
                string failed = s.TunnelHost;
                for (int i = 1; i < s.NordServers.Count && st.State == "unreachable"; i++) { Settings.NordIndex++; st = await ProbeTunnelAsync(); }
                if (st.State == "unreachable" && await RefreshNordAsync(true, false)) st = await ProbeTunnelAsync();
                if (st.Ok && s.TunnelHost != failed) Heal("NordVPN server " + failed + " stopped answering - switched to " + s.TunnelHost + ".");
            }
            tunnelFailures = st.Ok ? 0 : tunnelFailures + 1;
            Log.Info("Tunnel check (" + (s.TunnelLabel ?? "-") + "): " + st.State + " - " + st.Detail);
            bool changed = DecideTunnelRoute(st);
            if (Env != null && s.TunnelHost != routedHost && Settings.TunnelOverride == null) changed = true; // engine must use the new server
            ShowTunnelStatus(st);
            if (changed && restartIfChanged && Env != null) await RestartEngineAsync("tunnel route changed");
            OfferTunnelOffIfRefused();
        }

        // ---- NordVPN server list: one place that refreshes it, explains failures once, and offers a way out.
        string lastNordKind;
        bool tunnelOffOffered;

        // Returns true when NordVPN servers are available.
        async Task<bool> RefreshNordAsync(bool force, bool manual)
        {
            var s = Settings.Current;
            if (!s.IsNord) return true;
            var f = await Task.Run(() => NordVpn.EnsureServers(s, force, manual));
            if (f == null) { if (lastNordKind != null) Heal("NordVPN's server list is available again."); lastNordKind = null; return s.TunnelHost != null; }
            if (f.Kind != lastNordKind)   // tell the user once per kind of problem, not every minute
            {
                lastNordKind = f.Kind;
                Heal("NordVPN tunnel: " + f.Title + ". " + f.Advice + " " + (s.TunnelKillSwitch ? "Browsing is paused by the kill switch, so nothing leaks outside the tunnel." : "Browsing directly for now (kill switch is off).") +
                     " Next automatic try in " + NordVpn.Minutes(NordVpn.NextAttempt - DateTime.Now) + ".");
            }
            return false;
        }

        // When the network itself refuses NordVPN, waiting won't help: say so plainly and offer to switch the tunnel off.
        void OfferTunnelOffIfRefused()
        {
            var s = Settings.Current;
            var f = NordVpn.LastFailure;
            if (selfTestOut != null || tunnelOffOffered || !s.TunnelActive || !s.IsNord || s.TunnelHost != null || f == null || !f.NetworkRefuses) return;
            if (Settings.TunnelOverride != "block") return;   // only when browsing is actually paused
            tunnelOffOffered = true;
            BeginInvoke((Action)(async () =>
            {
                string work = ManagedDevice.Reason != null
                    ? "\n\nThis is a work device (" + ManagedDevice.Reason + "). Personal VPNs are usually not allowed on work networks. Turning on the Work-device guard in Settings keeps the tunnel off on this PC."
                    : "";
                var answer = MessageBox.Show(this, f.Title + ".\n\n" + f.Advice + work +
                    "\n\nBrowsing is paused by the kill switch, so nothing has left outside the tunnel.\n\nTurn off the encrypted tunnel now so you can browse? You can turn it back on in Settings at any time.",
                    "CSI BastionBrowser - NordVPN unavailable on this network", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
                if (answer != DialogResult.Yes) { statusText.Text = "Browsing stays paused until NordVPN is reachable. Settings > Encrypted tunnel turns it off."; return; }
                s.TunnelEnabled = false; s.Save();
                Settings.TunnelOverride = null; tunnelFailures = 0;
                Heal("Encrypted tunnel turned off at your request because this network blocks NordVPN. Browsing normally again.");
                ShowTunnelStatus(null); StartTunnelMonitor();
                await RestartEngineAsync("tunnel turned off");
            }));
        }

        void StartTunnelMonitor()
        {
            if (tunnelTimer == null)
            {
                tunnelTimer = new Timer { Interval = 60000 };
                tunnelTimer.Tick += async delegate { if (!engineBusy) await CheckTunnelAsync(true); };
                BrowserTab.TunnelAuthRejected += () => { try { BeginInvoke((Action)(() => { statusText.Text = "Your tunnel server rejected the saved user name or password - check Settings."; Log.Warn(statusText.Text); })); } catch { } };
            }
            tunnelTimer.Enabled = Settings.Current.TunnelActive;
        }

        async Task StartAsync()
        {
            if (TorMode) { await StartTorWindowAsync(); return; }
            // Check the tunnel BEFORE the engine starts, so the password is never sent over an intercepted connection.
            if (Settings.Current.TunnelActive && Settings.Current.IsNord) await RefreshNordAsync(false, false);
            if (Settings.Current.TunnelActive) await CheckTunnelAsync(false);
            else ShowTunnelStatus(null);
            StartTunnelMonitor();
            if (!await CreateEnvironmentAsync()) { Close(); return; }

            if (selfTestOut != null) { await RunSelfTestToFile(); return; }

            var session = Json.Load<SessionData>(Paths.SessionFile, null);
            bool wantRestore = (restore || Settings.Current.RestoreSession) && session != null && session.Tabs != null && session.Tabs.Count > 0;
            if (wantRestore)
            {
                if (restore) Heal("CSI BastionBrowser closed unexpectedly last time - your tabs were restored.");
                foreach (var u in session.Tabs) await OpenTab(u, false, false);
                if (tabs.Count > 0) SelectTab(tabs[Math.Max(0, Math.Min(session.Selected, tabs.Count - 1))]);
            }
            if (!string.IsNullOrEmpty(startUrl))
            {
                bool isSearch;
                var u = UrlHelper.Normalize(startUrl, out isSearch);
                if (u != null) await OpenTab(u, false);
            }
            if (tabs.Count == 0) await OpenTab(HomeUrl, false);
            if (!Settings.Current.FirstRunDone) { Settings.Current.FirstRunDone = true; Settings.Current.Save(); }
            await AnnounceUpdate();
            string installed = Updater.TakeLastResult();
            if (installed != null) { if (installed.StartsWith("The last update didn't")) Heal(installed); else statusText.Text = installed; Log.Info(installed); }
            UpdateBlocklistInBackground();
            CheckForUpdatesInBackground();

            RefreshAutocomplete();
            healthTimer = new Timer { Interval = 5000 };
            healthTimer.Tick += delegate { HealthCheck(); };
            healthTimer.Start();
            NetworkChange.NetworkAvailabilityChanged += (s, e) => { try { BeginInvoke((Action)(() => OnNetworkChanged(e.IsAvailable))); } catch { } };
            HealthCheck();
        }

        bool relayDisabled, dohNoticeShown, addressEditing;
        string routedHost;   // tunnel server the running engine was started with

        // After a major or minor update, show what's new once; a patch update only gets a status-bar note.
        async Task AnnounceUpdate()
        {
            var s = Settings.Current;
            string kind = AppVersion.UpdateKind(s.LastVersion);
            if (string.IsNullOrEmpty(s.LastVersion) && s.FirstRunDone && File.Exists(Paths.SessionFile)) kind = "major"; // upgraded from 1.x
            if (s.LastVersion == Version) return;
            s.LastVersion = Version; s.Save();
            if (kind == "major" || kind == "minor")
            {
                Log.Info("Updated to " + Version + " (" + kind + " update).");
                await OpenTab("bastion://whatsnew", false);
            }
            else if (kind == "patch") statusText.Text = "CSI BastionBrowser was updated to " + Version + " (fixes and improvements).";
        }

        // ================================================================== Private windows with Tor
        bool torConnecting;
        string torError;                 // why Tor isn't connected, or null
        int torShownProgress = -1; string torShownError = "";
        readonly List<DateTime> torRestarts = new List<DateTime>();
        // In test mode a Tor window gets its own DevTools port, next to the normal window's.
        static int TorDebugPort { get { return Settings.DebugPort > 0 ? Settings.DebugPort + 1 : 0; } }

        // Normal window: Menu > New private window with Tor (Alt+Shift+N).
        void OpenTorWindow()
        {
            if (TorMode) { var _ = OpenTab("bastion://newtab", true); return; }
            var s = Settings.Current;
            if (!s.AllowTorWindows)
            {
                if (MessageBox.Show(this, "Private windows with Tor are turned off.\n\nWhen on, they send a separate window's traffic - including the lookup of each site's name - through the Tor network, " +
                    "so websites and your network can't see your IP address. They use the Tor you install yourself (for example Tor Browser).\n\nOpen Settings to turn them on?",
                    "Private window with Tor", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) ShowSettings();
                return;
            }
            string blocked = TorService.Blocked(s);
            if (blocked != null) { MessageBox.Show(this, blocked, "Private window with Tor", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (ManagedDevice.Reason != null &&
                MessageBox.Show(this, "This looks like a work device (" + ManagedDevice.Reason + ").\n\nUsing Tor on a work device is very likely against your organisation's IT policy, " +
                    "and its security tools may flag it. Use Tor only on your own PC.\n\nOpen a private window with Tor anyway?",
                    "Private window with Tor", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--child --tor" + (safeMode ? " --safe-mode" : "")) { UseShellExecute = false });
                statusText.Text = "Opening a private window with Tor...";
                Log.Info("Opening a private window with Tor.");
            }
            catch (Exception ex) { MessageBox.Show(this, "The Tor window couldn't be opened: " + ex.Message, "Private window with Tor", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        // Another "New private window with Tor" while this one is open: a new Tor tab here instead.
        public void OpenTorTabFromOutside()
        {
            var _ = OpenTab("bastion://newtab", true);
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (Settings.DebugPort == 0) Activate();   // the person asked for it; never in automated tests
        }

        async Task StartTorWindowAsync()
        {
            tunnelText.Visible = false;      // the tunnel and the DNS relay are never used by a Tor window
            if (!await CreateEnvironmentAsync()) { Close(); return; }
            await OpenTab("bastion://newtab", true);
            RefreshAutocomplete();
            healthTimer = new Timer { Interval = 5000 };
            healthTimer.Tick += delegate { HealthCheck(); };
            healthTimer.Start();
            NetworkChange.NetworkAvailabilityChanged += (s, e) => { try { BeginInvoke((Action)(() => OnNetworkChanged(e.IsAvailable))); } catch { } };
            bool ok = await ConnectTorAsync();
            if (ok && !string.IsNullOrEmpty(startUrl))
            {
                bool isSearch;
                var u = UrlHelper.Normalize(startUrl, out isSearch);
                if (u != null && current != null) OpenUrl(current, u);
            }
        }

        // The engine of a Tor window: its own profile folder (deleted on close), locked to Tor's local SOCKS port from the
        // start. There is deliberately no fallback without the proxy.
        async Task<bool> CreateTorEnvironmentAsync()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                string args = TorService.BrowserArguments(Settings.Current, safeMode || attempt > 0, TorService.SocksPort, TorDebugPort);
                try
                {
                    var opts = new CoreWebView2EnvironmentOptions();
                    opts.AdditionalBrowserArguments = args;
                    opts.AreBrowserExtensionsEnabled = false;
                    AdBlock.Reset();
                    routedHost = null;
                    Env = await CoreWebView2Environment.CreateAsync(null, TorService.ProfileFolder, opts);
                    Env.BrowserProcessExited += (s, e) => Log.Info("Tor window engine exited (" + e.BrowserProcessExitKind + ").");
                    Log.Info("Tor window engine started: WebView2 " + Env.BrowserVersionString + " args: " + args);
                    return true;
                }
                catch (WebView2RuntimeNotFoundException)
                {
                    MessageBox.Show(this, "CSI BastionBrowser needs the Microsoft Edge WebView2 Runtime, which is missing on this PC.", "CSI BastionBrowser", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
                catch (Exception ex)
                {
                    Log.Error("Tor window engine start attempt " + (attempt + 1) + " failed: " + ex.Message);
                    TorService.CleanUp();
                }
                await Task.Delay(800);
            }
            MessageBox.Show(this, "The Tor window's engine could not start. Details are in the log folder:\n" + Paths.Logs, "Private window with Tor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        // Starts Tor (or reconnects it) and keeps the Tor tabs showing the progress. Returns true when connected.
        async Task<bool> ConnectTorAsync()
        {
            if (torConnecting) return false;
            torConnecting = true; torError = null;
            RefreshTorPages(); TorHealth();
            Action<int, string> onProgress = (p, st) =>
            {
                try { BeginInvoke((Action)(() => { statusText.Text = st; SetHealth("\u25CF Connecting to Tor " + p + "%", Color.DarkOrange); RefreshTorPages(); })); } catch { }
            };
            try
            {
                await TorService.StartAsync(Settings.Current, onProgress, System.Threading.CancellationToken.None);
                statusText.Text = "Connected through Tor. Pages in this window go through the Tor network.";
                int n = 0;
                foreach (var t in tabs.Where(t => t.LastLoadFailedNetwork && t.Core != null)) { t.LastLoadFailedNetwork = false; t.Reload(); n++; }
                if (n > 0) statusText.Text += " " + n + " tab(s) reloaded.";
                return true;
            }
            catch (Exception ex)
            {
                torError = ex.Message;
                Log.Warn("Tor window: " + ex.Message);
                statusText.Text = "Tor isn't connected - nothing is sent until it is. " + ex.Message;
                return false;
            }
            finally { torConnecting = false; RefreshTorPages(); TorHealth(); }
        }

        void RefreshTorPages()
        {
            if (torShownProgress == TorService.Progress && torShownError == (torError ?? "")) return;
            torShownProgress = TorService.Progress; torShownError = torError ?? "";
            foreach (var t in tabs.ToList())
                if (t.Core != null && t.IsInternal && t.InternalRoute == "bastion://newtab") OpenUrl(t, "bastion://newtab");
        }

        // Health of a Tor window. Self-healing: our own Tor is restarted if it stops (a few times), on the same port, so the
        // engine keeps its proxy; until then pages simply fail - nothing goes out directly.
        void TorHealth()
        {
            if (TorService.StoppedUnexpectedly && !torConnecting)
            {
                torRestarts.Add(DateTime.Now);
                torRestarts.RemoveAll(d => (DateTime.Now - d).TotalMinutes > 10);
                if (torRestarts.Count <= 3) { Heal("Tor stopped unexpectedly, so it was restarted. Nothing was sent outside Tor in the meantime."); var _ = ConnectTorAsync(); return; }
                if (torError == null) { torError = "Tor keeps stopping. Details are in the log folder (" + Paths.Logs + "). Click Retry to try again."; RefreshTorPages(); }
            }
            if (torConnecting) SetHealth("\u25CF Connecting to Tor " + TorService.Progress + "%", Color.DarkOrange);
            else if (torError != null || TorService.StoppedUnexpectedly) SetHealth("\u25CF Tor not connected - nothing is sent", Color.Firebrick);
            else SetHealth("\u25CF Tor connected", Color.MediumPurple);
            blockedText.Text = "\uD83D\uDEE1 " + Blocklist.BlockedCount.ToString("N0") + " trackers blocked";
        }

        async void NewTorCircuit()
        {
            string m = await Task.Run(() => TorService.NewCircuit());
            statusText.Text = m;
            Log.Info("Tor window: " + m);
        }

        Dictionary<string, string> TorStatusRows()
        {
            var d = new Dictionary<string, string>();
            d["Tor"] = torError != null ? "Not connected - " + torError : TorService.Progress >= 100 ? "Connected" : "Connecting " + TorService.Progress + "% - " + TorService.Status;
            d["Tor used"] = TorService.Source ?? "";
            d["Local Tor proxy"] = "SOCKS5 127.0.0.1:" + TorService.SocksPort + (TorService.OwnInstance ? " - started by CSI BastionBrowser, stops when this window closes" : TorService.UsesRunningTor ? " - the Tor already running on this PC" : "");
            int bridges = TorService.BridgeLines(Settings.Current.TorBridges).Count;
            d["Bridges"] = bridges == 0 ? "none" : bridges + " configured" + (TorService.UsesRunningTor ? " (not used: that Tor has its own settings)" : "");
            d["Site names (DNS)"] = "looked up by Tor; local lookups are switched off for this window";
            d["WebRTC and QUIC"] = "no UDP outside Tor (WebRTC limited to the proxy, QUIC off)";
            d["If Tor stops"] = "pages stop loading - there is no direct route";
            d["Saved data"] = "none - " + TorService.ProfileFolder + " is deleted when this window closes";
            d["Extensions and SmartScreen"] = "off in this window";
            d["Engine"] = "Chromium via Microsoft Edge WebView2 " + (Env != null ? Env.BrowserVersionString : "not running");
            d["Engine switches"] = CurrentArgs();
            d["CSI BastionBrowser version"] = Version + (safeMode ? " (safe mode)" : "");
            if (Settings.DebugPort > 0) d["WARNING: test mode"] = "DevTools port " + TorDebugPort + " is open on 127.0.0.1 (CSI_BASTIONBROWSER_DEBUG_PORT). Remove the variable for normal use.";
            return d;
        }

        static string TorAboutText()
        {
            return "This private window sends every connection - including the lookup of each site's name - through the Tor network, using " +
                   (TorService.Source ?? "Tor") + ".\n\n" +
                   "- Websites and your network can't see your IP address.\n- If Tor stops, pages stop: nothing is ever sent directly.\n" +
                   "- Every tab is private; cookies, cache and history are deleted when the window closes.\n- Extensions and SmartScreen are off here.\n\n" +
                   "It is far more private than a normal window, but it isn't Tor Browser: Chromium-based browsers are easier to fingerprint. For the strongest anonymity, use Tor Browser.\n\n" +
                   "Tor Project and Tor are trademarks of The Tor Project, Inc. CSI BastionBrowser isn't made or endorsed by The Tor Project.";
        }

        // ================================================================== Updates
        // Automatic updates. GitHub is checked shortly after every start and then every few hours while the browser runs.
        //   "auto": a newer release is downloaded and verified (SHA-256, package contents, version) in the background, then
        //           installed when the browser closes - or at once with "Restart to update" in the status bar.
        //   "ask":  a newer release shows a link in the status bar; nothing installs without your OK.
        const int UpdateCheckHours = 3;
        Timer updateTimer;
        string stagedUpdate;          // verified, unpacked release waiting to be installed
        UpdateInfo stagedInfo;
        bool installerStarted, updateProblemShown, autoUpdateBusy;

        void CheckForUpdatesInBackground()
        {
            if (selfTestOut != null) return;
            var first = new Timer { Interval = 20000 };   // let the start-up finish first
            first.Tick += delegate { first.Stop(); first.Dispose(); AutoUpdateTick(); };
            first.Start();
            updateTimer = new Timer { Interval = UpdateCheckHours * 3600 * 1000 };
            updateTimer.Tick += delegate { AutoUpdateTick(); };
            updateTimer.Start();
        }

        async void AutoUpdateTick()
        {
            var s = Settings.Current;
            if (autoUpdateBusy || updating || installerStarted || !s.AutoUpdateCheckOn || Updater.Source(s) == null) return;
            autoUpdateBusy = true;
            try
            {
                var info = await Task.Run(() => Updater.Check(s));
                s.LastUpdateCheck = DateTime.Now; s.Save();
                updateProblemShown = false;
                if (info == null) return;
                if (!s.AutoInstallUpdates) { if (info.VersionText != s.SkippedVersion) ShowUpdateAvailable(info); return; }
                if (stagedInfo != null && stagedInfo.Version >= info.Version && Directory.Exists(stagedUpdate)) return;   // already waiting
                if (!AutoInstallAllowed()) { ShowUpdateAvailable(info); return; }
                statusText.Text = "Downloading CSI BastionBrowser " + info.VersionText + " in the background...";
                string staged = await Task.Run(() => Updater.DownloadAndStage(s, info, null));
                stagedUpdate = staged; stagedInfo = info;
                updateText.Text = "\u2B06 Restart to update to " + info.VersionText;
                updateText.ToolTipText = "Version " + info.VersionText + " is downloaded and verified. Click to restart now (your tabs reopen), or it installs when you close CSI BastionBrowser.";
                updateText.Visible = true;
                statusText.Text = "CSI BastionBrowser " + info.VersionText + " is ready. It installs when you close the browser - or click \"Restart to update\".";
                Log.Info("Automatic update: " + info.VersionText + " staged; installs on close or restart.");
            }
            catch (Exception ex)
            {
                // Quiet: retried at the next check and shown in the Security check-up. Said once in the status bar, because
                // updates can't happen until it's fixed (for example a missing access token for a private repository).
                Log.Warn("Automatic update: " + ex.Message);
                if (!updateProblemShown) { updateProblemShown = true; statusText.Text = "Automatic updates: " + ex.Message; }
            }
            finally { autoUpdateBusy = false; }
        }

        // Automatic installation never replaces a developer build or the copy an automated test runs (unless that test
        // supplies its own local update service).
        bool AutoInstallAllowed()
        {
            if (Settings.DebugPort > 0 && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSI_BASTIONBROWSER_UPDATE_API"))) return false;
            return true;
        }

        // On closing: install a waiting update (silently, no restart) once this is the last CSI BastionBrowser window.
        void InstallStagedUpdateOnExit()
        {
            if (stagedUpdate == null || installerStarted || selfTestOut != null) return;
            try
            {
                if (Updater.ValidateStaged(stagedUpdate, stagedInfo.Version) != null) { Log.Warn("Staged update no longer valid - not installed."); return; }
                // Only windows of this installation keep its files in use (another copy elsewhere doesn't).
                int me = Process.GetCurrentProcess().Id;
                string myExe = Path.GetFullPath(Application.ExecutablePath);
                bool otherWindows = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(myExe))
                    .Any(p => { try { return p.Id != me && p.MainWindowHandle != IntPtr.Zero && string.Equals(Path.GetFullPath(p.MainModule.FileName), myExe, StringComparison.OrdinalIgnoreCase); } catch { return false; } });
                if (otherWindows) { Log.Info("Update " + stagedInfo.VersionText + " waits: another CSI BastionBrowser window is still open."); return; }
                installerStarted = true;
                Updater.LaunchInstaller(stagedUpdate, false);
                Log.Info("Installing update " + stagedInfo.VersionText + " now that CSI BastionBrowser is closing.");
            }
            catch (Exception ex) { Log.Warn("Update on exit not started: " + ex.Message); }
        }

        void ShowUpdateAvailable(UpdateInfo info)
        {
            updateText.Text = "\u2B06 Update " + info.VersionText + " available (" + info.Kind + ")";
            updateText.Visible = true;
            statusText.Text = "CSI BastionBrowser " + info.VersionText + " is available. Click the update link at the bottom right to install it.";
        }

        async Task CheckForUpdatesInteractive()
        {
            var s = Settings.Current;
            statusText.Text = "Checking for updates...";
            UpdateInfo info;
            try { info = await Task.Run(() => Updater.Check(s)); s.LastUpdateCheck = DateTime.Now; s.Save(); }
            catch (Exception ex)
            {
                statusText.Text = "Update check failed.";
                MessageBox.Show(this, ex.Message, "CSI BastionBrowser - updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (info == null) { statusText.Text = "You have the latest version."; MessageBox.Show(this, "You have the latest version of CSI BastionBrowser (" + Version + ").", "CSI BastionBrowser - updates", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (stagedUpdate != null && stagedInfo.Version >= info.Version && Updater.ValidateStaged(stagedUpdate, stagedInfo.Version) == null)
            {
                if (MessageBox.Show(this, "CSI BastionBrowser " + stagedInfo.VersionText + " is already downloaded and verified.\n\nRestart now to install it? Your tabs reopen. (Otherwise it installs when you close the browser.)",
                    "CSI BastionBrowser - update ready", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) StartInstallerAndClose(stagedUpdate, false);
                return;
            }
            ShowUpdateAvailable(info);
            await InstallUpdateAsync(info);
        }

        bool updating;
        async Task InstallUpdateAsync(UpdateInfo info)
        {
            if (updating) return;
            string notes = (info.Notes ?? "").Replace("\r", "").Trim();
            if (notes.Length > 700) notes = notes.Substring(0, 700) + "...";
            var answer = MessageBox.Show(this,
                "CSI BastionBrowser " + info.VersionText + " is available. You have " + Version + ".\nThis is a " + info.Kind + " update.\n\n" + notes +
                "\n\nInstall it now? CSI BastionBrowser will restart and reopen your tabs. The download is checked against GitHub's SHA-256 checksum, and your current version is kept so you can roll back.\n\nYes = install now    No = remind me later    Cancel = skip this version",
                "CSI BastionBrowser - update available", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information);
            if (answer == DialogResult.Cancel) { Settings.Current.SkippedVersion = info.VersionText; Settings.Current.Save(); updateText.Visible = false; statusText.Text = "Version " + info.VersionText + " skipped. Menu > Check for updates installs it at any time."; return; }
            if (answer != DialogResult.Yes) return;
            updating = true;
            try
            {
                var s = Settings.Current;
                string staged = await Task.Run(() => Updater.DownloadAndStage(s, info, msg => { try { BeginInvoke((Action)(() => statusText.Text = msg)); } catch { } }));
                StartInstallerAndClose(staged, false);
            }
            catch (Exception ex)
            {
                statusText.Text = "Update not installed.";
                Log.Warn("Update failed: " + ex.Message);
                MessageBox.Show(this, ex.Message, "CSI BastionBrowser - update not installed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { updating = false; }
        }

        // For a release zip downloaded by hand (or when GitHub can't be reached from here).
        // Manual (offline) update: browse to a release zip. The newest CSI-BastionBrowser-<version>-win-x64.zip in that folder
        // is installed, whichever one was picked, after its publisher signature and the checksum of every file are verified.
        async void InstallFromFile()
        {
            string[] picked;
            using (var dlg = new OpenFileDialog
            {
                Title = "Choose a CSI BastionBrowser release zip - the newest version in that folder is installed",
                Filter = "CSI BastionBrowser releases (*-win-x64.zip)|*-win-x64.zip|All zip files (*.zip)|*.zip",
                Multiselect = true
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                picked = dlg.FileNames;
            }
            const string title = "CSI BastionBrowser - install update from file";
            if (updating) return;
            updating = true;
            try
            {
                statusText.Text = "Checking the release files...";
                UseWaitCursor = true;
                var mu = await Task.Run(() => Updater.StageNewestRelease(picked));
                UseWaitCursor = false; statusText.Text = "";
                if (mu.Staged == null)
                {
                    var newest = Updater.ReleaseZipsNewestFirst(picked).Select(Updater.ReleaseZipVersion).FirstOrDefault(v => v != null);
                    bool upToDate = mu.Skipped.Count == 0;
                    MessageBox.Show(this, (upToDate
                            ? "You already have the newest version in that folder (you have " + Version + (newest != null ? ", the newest there is " + newest.Major + "." + newest.Minor + "." + newest.Build : "") + ")."
                            : "None of the newer releases in that folder can be installed:\n\n" + string.Join("\n\n", mu.Skipped.Take(5))),
                        title, MessageBoxButtons.OK, upToDate ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                    return;
                }
                string vt = mu.Version.Major + "." + mu.Version.Minor + "." + mu.Version.Build;
                bool pickedOther = !picked.Any(p => string.Equals(Path.GetFullPath(p), mu.Zip, StringComparison.OrdinalIgnoreCase));
                string text = "Newest release found: CSI BastionBrowser " + vt + " (you have " + Version + ")." +
                    (pickedOther ? "\nIt's in the same folder as the file you picked, so it's used instead." : "") +
                    "\nFile: " + Path.GetFileName(mu.Zip) + "\n\n" +
                    (mu.Signed
                        ? "\u2714 Verified: the publisher's signature is valid and every file matches its signed checksum."
                        : "\u26A0 This package has no publisher signature (releases before 2.2.0 aren't signed). Compare its SHA-256 with the one on the GitHub release page and install only if they match:\n" + mu.Sha256) +
                    (mu.Skipped.Count > 0 ? "\n\nNot used:\n" + string.Join("\n", mu.Skipped.Take(3)) : "") +
                    "\n\nInstall now? CSI BastionBrowser will restart and reopen your tabs. Your current version is kept so you can roll back.";
                var answer = MessageBox.Show(this, text, title, MessageBoxButtons.YesNo, mu.Signed ? MessageBoxIcon.Information : MessageBoxIcon.Warning,
                    mu.Signed ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Yes) StartInstallerAndClose(mu.Staged, false);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "CSI BastionBrowser - update not installed", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { updating = false; UseWaitCursor = false; }
        }

        void RollBack()
        {
            string bv = Updater.BackupVersion();
            if (bv == null) return;
            if (MessageBox.Show(this, "Go back to CSI BastionBrowser " + bv + "? (You have " + Version + ".) CSI BastionBrowser will restart and reopen your tabs.",
                    "CSI BastionBrowser - roll back", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            StartInstallerAndClose(Updater.BackupDir, true);
        }

        // The installer runs from the new (or backup) copy and replaces this one once we've closed cleanly.
        void StartInstallerAndClose(string source, bool rollback)
        {
            SaveSession();
            try
            {
                string exe = Path.Combine(source, "CSI-BastionBrowser.exe");
                string args = "--apply-update \"" + source + "\" \"" + Updater.AppDir + "\" --relaunch" + (rollback ? " --rollback" : "");
                Log.Info("Starting the update installer: " + args);
                Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = source });
            }
            catch (Exception ex) { MessageBox.Show(this, "The installer couldn't start: " + ex.Message, "CSI BastionBrowser", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            statusText.Text = "Installing - CSI BastionBrowser will restart in a moment...";
            Close();   // exits with code 0, so the watchdog ends too and the files can be replaced
        }

        // The tracker list refreshes itself once a week, quietly, without blocking browsing.
        async void UpdateBlocklistInBackground()
        {
            if (!Settings.Current.BlockTrackers || !Blocklist.NeedsUpdate) return;
            try { Log.Info(await Task.Run(() => Blocklist.Update())); }
            catch (Exception ex) { Log.Warn("Weekly blocklist update failed (will retry next start): " + ex.Message); }
        }

        string CurrentArgs()
        {
            if (TorMode) return TorService.BrowserArguments(Settings.Current, safeMode, TorService.SocksPort, TorDebugPort);
            return Settings.Current.BuildBrowserArguments(safeMode, LocalProxy.Running ? LocalProxy.Port : 0);
        }

        // Starts (or stops) the private DNS relay to match the settings. Returns its port, or 0 when not used.
        int EnsureRelay()
        {
            var s = Settings.Current;
            bool tunnelRoutes = s.TunnelActive && Settings.TunnelOverride != "direct"; // the tunnel server resolves names itself
            // With the work-device guard on, a managed PC uses the organisation's DNS instead of encrypted DNS.
            bool managed = s.GuardReason() != null;
            if (safeMode || relayDisabled || tunnelRoutes || managed || s.DohMode == "off" || s.Proxy.Length > 0) { LocalProxy.Stop(); return 0; }
            try
            {
                DohResolver.Configure(s);
                int port = LocalProxy.Start();
                ProbeDoh();
                return port;
            }
            catch (Exception ex) { Log.Error("Private DNS relay failed to start: " + ex.Message); Heal("Private DNS relay could not start; using normal DNS."); return 0; }
        }

        // Checks the encrypted-DNS provider answers; heals to automatic mode if the network blocks it.
        async void ProbeDoh()
        {
            try
            {
                var s = Settings.Current;
                string used = await Task.Run(() => DohResolver.UseFirstWorkingProvider(s));
                Log.Info("Encrypted DNS provider reachable: " + used + " (" + DohResolver.Template + ")");
                if (used != s.DohProvider) Heal("Your encrypted DNS provider (" + s.DohProvider + ") is blocked on this network, so CSI BastionBrowser is using " + used + " for this session.");
            }
            catch (Exception ex)
            {
                Log.Warn("Encrypted DNS provider unreachable: " + ex.Message);
                DohResolver.TripBreaker();
                if (DohResolver.Mode == "secure" || !dohNoticeShown)
                {
                    DohResolver.Mode = "automatic";   // this session only - re-checked at every start
                    if (dohNoticeShown) return;
                    dohNoticeShown = true;
                    Heal("Your encrypted DNS provider is blocked on this network (" + ex.Message + "), so CSI BastionBrowser is using normal DNS for this session and will retry every 5 minutes.");
                }
            }
        }

        void WireRelayEvents()
        {
            DohResolver.Healed += msg => { try { BeginInvoke((Action)(() => Heal(msg))); } catch { } };
            LocalProxy.RelayBroken += () =>
            {
                try
                {
                    BeginInvoke((Action)(async () =>
                    {
                        relayDisabled = true;
                        Heal("This network doesn't allow CSI BastionBrowser's private DNS relay, so the engine now connects directly. Pages will keep working.");
                        await RestartEngineAsync("relay blocked by network");
                    }));
                }
                catch { }
            };
        }

        async Task<bool> CreateEnvironmentAsync()
        {
            if (TorMode) return await CreateTorEnvironmentAsync();
            string args = Settings.Current.BuildBrowserArguments(safeMode, EnsureRelay());
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var opts = new CoreWebView2EnvironmentOptions();
                    opts.AdditionalBrowserArguments = args;
                    opts.AreBrowserExtensionsEnabled = true;   // for the bundled uBlock Origin Lite (advanced ad blocking)
                    AdBlock.Reset();
                    routedHost = Settings.Current.TunnelActive ? Settings.Current.TunnelHost : null;
                    Env = await CoreWebView2Environment.CreateAsync(null, Paths.Profile, opts);
                    Env.BrowserProcessExited += (s, e) => Log.Info("Engine process exited (" + e.BrowserProcessExitKind + ").");
                    Log.Info("Engine started: WebView2 " + Env.BrowserVersionString + " args: " + args);
                    return true;
                }
                catch (WebView2RuntimeNotFoundException)
                {
                    MessageBox.Show(this, "CSI BastionBrowser needs the Microsoft Edge WebView2 Runtime, which is missing on this PC.\n\n" +
                        "Install it (free) from:\nhttps://developer.microsoft.com/microsoft-edge/webview2/", "CSI BastionBrowser", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
                catch (Exception ex)
                {
                    Log.Error("Engine start attempt " + (attempt + 1) + " failed: " + ex.Message);
                    if (attempt == 0)
                    {
                        LocalProxy.Stop(); args = Settings.Current.BuildBrowserArguments(true, 0);
                        Heal("The engine would not start with all hardening options, so it started in safe mode (encrypted DNS and GPU off).");
                    }
                    else if (attempt == 1)
                    {
                        // Auto-correct a damaged profile: move it aside and start fresh.
                        try
                        {
                            if (Directory.Exists(Paths.Profile))
                                Directory.Move(Paths.Profile, Paths.Profile + ".damaged-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                            Heal("The browser profile was damaged and has been replaced with a fresh one (the old one was kept as a backup).");
                        }
                        catch (Exception mv) { Log.Error("Could not move damaged profile: " + mv.Message); }
                    }
                }
                await Task.Delay(800);
            }
            MessageBox.Show(this, "CSI BastionBrowser's engine could not start. Details are in the log folder:\n" + Paths.Logs, "CSI BastionBrowser", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        // Restarts the engine in-process and restores every tab. Used for crash recovery and settings changes.
        async Task RestartEngineAsync(string reason)
        {
            if (engineBusy) return;
            engineBusy = true;
            try
            {
                engineRestarts.Add(DateTime.Now);
                engineRestarts.RemoveAll(d => (DateTime.Now - d).TotalMinutes > 5);
                if (engineRestarts.Count > 4)
                {
                    Log.Error("Engine restarted too often; handing over to the watchdog for a full restart.");
                    SaveSession();
                    Environment.Exit(2);
                }
                SetHealth("\u25CF Recovering...", Color.DarkOrange);
                var snapshot = tabs.Select(t => new { Url = t.RestoreUrl, t.IsPrivate }).ToList();
                int sel = current == null ? 0 : tabs.IndexOf(current);
                var oldEnv = Env;
                var exited = new TaskCompletionSource<bool>();
                if (oldEnv != null)
                {
                    try { oldEnv.BrowserProcessExited += (s, e) => exited.TrySetResult(true); } catch { exited.TrySetResult(true); }
                }
                else exited.TrySetResult(true);
                foreach (var t in tabs.ToList()) t.Dispose();
                tabs.Clear(); tabStrip.Selected = null; tabStrip.RefreshTabs(); current = null;
                Env = null;
                await Task.WhenAny(exited.Task, Task.Delay(6000)); // let the old engine release the profile
                if (!await CreateEnvironmentAsync()) { Environment.Exit(2); }
                foreach (var s in snapshot) await OpenTab(s.Url, s.IsPrivate, false);
                if (tabs.Count == 0) await OpenTab(HomeUrl, false);
                SelectTab(tabs[Math.Max(0, Math.Min(sel, tabs.Count - 1))]);
                Log.Info("Engine restarted: " + reason);
            }
            finally { engineBusy = false; HealthCheck(); }
        }

        void OnEngineFailed(BrowserTab tab, CoreWebView2ProcessFailedEventArgs e)
        {
            switch (e.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                    Heal("The browser engine crashed - it was restarted and all tabs were restored.");
                    BeginInvoke((Action)(async () => await RestartEngineAsync("engine crash")));
                    break;
                case CoreWebView2ProcessFailedKind.GpuProcessExited:
                    gpuCrashes++;
                    if (gpuCrashes >= 3 && !Settings.Current.DisableGpu && !gpuHealed)
                    {
                        gpuHealed = true;
                        Settings.Current.DisableGpu = true; Settings.Current.Save();
                        Heal("Graphics acceleration kept crashing, so it was turned off for stability.");
                        BeginInvoke((Action)(async () => await RestartEngineAsync("GPU instability")));
                    }
                    break;
                default:
                    Log.Info("Non-fatal engine helper process restarted automatically: " + e.ProcessFailedKind);
                    break;
            }
        }

        void OnDnsFailure(BrowserTab tab, string host)
        {
            if (TorMode)
            {
                tab.ShowInternal(tab.DisplayUrl, "Can't reach site", Pages.Message("Can't reach " + host + " through Tor",
                    TorService.Progress < 100 || torError != null ? "Tor isn't connected yet. Wait until the Tor tab says Connected, then try again."
                    : "Tor couldn't find or reach this site. Check the address, or try again with a new Tor circuit (menu)."));
                return;
            }
            if (LocalProxy.Running && DohResolver.Mode == "secure" && !dohHealed)
            {
                dohHealed = true;
                DohResolver.Mode = "automatic";   // this session only
                Heal("This network blocks encrypted DNS, so CSI BastionBrowser switched to automatic mode (encrypted whenever the network allows).");
                tab.Reload();
            }
            else
            {
                tab.ShowInternal(tab.DisplayUrl, "Can't find site", Pages.Message("Can't reach " + host,
                    "Your computer can find this site but the browser can't. Your network or a proxy may be interfering. Try again shortly, or run the security check-up."));
            }
        }

        void OnNetworkChanged(bool available)
        {
            Log.Info("Network " + (available ? "available" : "lost"));
            if (!available) { SetHealth("\u25CF Offline", Color.Firebrick); return; }
            if (TorMode) { HealthCheck(); return; }   // Tor reconnects by itself; the tunnel and DNS relay aren't used here
            // A different network may allow NordVPN: retry the server list straight away instead of waiting out the back-off.
            if (Settings.Current.TunnelActive && Settings.Current.IsNord) { NordVpn.ResetBackoff(); tunnelOffOffered = false; var _ = CheckTunnelAsync(true); }
            int n = 0;
            foreach (var t in tabs.Where(t => t.LastLoadFailedNetwork && t.Core != null)) { t.LastLoadFailedNetwork = false; t.Reload(); n++; }
            if (n > 0) Heal("Network came back - " + n + " tab(s) reloaded automatically.");
            HealthCheck();
        }

        void HealthCheck()
        {
            if (engineBusy) return;
            try
            {
                if (!NetworkInterface.GetIsNetworkAvailable()) { SetHealth("\u25CF Offline", Color.Firebrick); return; }
                if (Env == null) { SetHealth("\u25CF Engine stopped", Color.Firebrick); return; }
                if (TorMode) { TorHealth(); return; }
                var procs = Env.GetProcessInfos();
                foreach (var p in procs)
                {
                    try
                    {
                        long mb = Process.GetProcessById(p.ProcessId).WorkingSet64 / (1024 * 1024);
                        if (mb > 3000) Log.Warn("High memory: " + p.Kind + " pid " + p.ProcessId + " uses " + mb + " MB");
                    }
                    catch { }
                }
                SetHealth(safeMode ? "\u25CF Protected (safe mode)" : "\u25CF Protected", safeMode ? Color.DarkOrange : Color.SeaGreen);
                if (sessionDirty) SaveSession();
                blockedText.Text = "\uD83D\uDEE1 " + Blocklist.BlockedCount.ToString("N0") + " trackers blocked";
            }
            catch (Exception ex)
            {
                Log.Warn("Health check: " + ex.Message);
                SetHealth("\u25CF Degraded", Color.DarkOrange);
            }
        }

        void SetHealth(string text, Color c) { healthText.Text = text; healthText.ForeColor = Theme.Map(c); }

        public void Heal(string message)
        {
            Healing.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + message);
            Log.Warn("SELF-HEAL: " + message);
            statusText.Text = message;
        }

        // ================================================================== Tabs
        public async Task<BrowserTab> OpenTab(string url, bool isPrivate, bool select = true, CoreWebView2NewWindowRequestedEventArgs nw = null)
        {
            if (Env == null) return null;
            if (TorMode) isPrivate = true;   // every tab of a Tor window is private
            var tab = new BrowserTab(content, isPrivate, isPrivate ? insecureAllowedPrivate : insecureAllowed);
            tabs.Add(tab);
            tabStrip.RefreshTabs();
            tab.StateChanged += t => { sessionDirty = true; if (t == current) UpdateChrome(false); tabStrip.Invalidate(); if (t.Core != null && !t.IsLoading) RefreshAutocompleteLater(); };
            tab.StatusText += (t, s) => { if (t == current) statusText.Text = s; };
            tab.CloseRequested += t => CloseTab(t);
            tab.EngineFailed += OnEngineFailed;
            tab.DnsFailure += OnDnsFailure;
            tab.InternalMessage += OnInternalMessage;
            tab.NewWindow += OnNewWindow;
            try
            {
                await tab.InitAsync(Env);
            }
            catch (Exception ex)
            {
                Log.Error("Could not create tab: " + ex.Message);
                tabs.Remove(tab); tabStrip.RefreshTabs(); tab.Dispose();
                return null;
            }
            tab.Controller.AcceleratorKeyPressed += (s, e) =>
            {
                if (e.KeyEventKind != CoreWebView2KeyEventKind.KeyDown && e.KeyEventKind != CoreWebView2KeyEventKind.SystemKeyDown) return;
                if (HandleShortcut((Keys)e.VirtualKey | ModifierKeys)) e.Handled = true;
            };
            if (nw != null) nw.NewWindow = tab.Core;
            else if (!string.IsNullOrEmpty(tab.PendingUrl)) OpenUrl(tab, tab.PendingUrl);
            else if (url != null) OpenUrl(tab, url);
            if (select) SelectTab(tab);
            return tab;
        }

        async void OnNewWindow(BrowserTab opener, CoreWebView2NewWindowRequestedEventArgs e)
        {
            var deferral = e.GetDeferral();
            try { await OpenTab(null, opener.IsPrivate, true, e); }
            catch (Exception ex) { Log.Warn("Popup handling failed: " + ex.Message); }
            finally { deferral.Complete(); }
        }

        void SelectTab(BrowserTab tab)
        {
            if (tab == null || !tabs.Contains(tab)) return;
            current = tab;
            foreach (var t in tabs) if (t != tab) t.Host.Visible = false;
            tab.Host.Visible = true;
            tabStrip.Selected = tab; tabStrip.Invalidate();
            UpdateChrome(true);
            if (string.IsNullOrEmpty(tab.DisplayUrl)) { address.Focus(); }
            else if (tab.Controller != null) tab.Controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        }

        void CloseTab(BrowserTab tab)
        {
            int idx = tabs.IndexOf(tab);
            if (idx < 0) return;
            if (!tab.IsPrivate && !string.IsNullOrEmpty(tab.RestoreUrl)) closedTabs.Push(tab.RestoreUrl);
            tabs.RemoveAt(idx);
            if (tabStrip.Selected == tab) tabStrip.Selected = null;
            tabStrip.RefreshTabs();
            tab.Dispose();
            sessionDirty = true;
            if (tabs.Count == 0) { Close(); return; }
            if (current == tab) SelectTab(tabs[Math.Min(idx, tabs.Count - 1)]);
        }

        async Task ReopenClosed()
        {
            if (closedTabs.Count > 0) await OpenTab(closedTabs.Pop(), false);
        }

        // ================================================================== Navigation
        void Go(string input)
        {
            if (current == null) return;
            bool isSearch;
            string url = UrlHelper.Normalize(input, out isSearch);
            if (url == null) return;
            OpenUrl(current, url, !isSearch, input);
            if (current.Controller != null) current.Controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        }

        public void OpenUrl(BrowserTab tab, string url, bool typed = false, string typedText = null)
        {
            if (tab.Core == null) { tab.PendingUrl = url; return; }
            if (url.StartsWith("bastion://", StringComparison.OrdinalIgnoreCase))
            {
                string page = url.Substring(10).Trim('/').ToLowerInvariant();
                if (TorMode && (page == "history" || page == "settings" || page == "whatsnew"))
                {
                    tab.ShowInternal(url, "Not in a Tor window", Pages.Message("Not available in a Tor window", "History, settings and what's new are in your normal CSI BastionBrowser window. A Tor window keeps nothing."));
                    return;
                }
                switch (page)
                {
                    case "newtab": case "":
                        if (TorMode) tab.ShowInternal("", "Tor tab", Pages.TorNewTab(TorService.Progress, TorService.Status, TorService.Source, torError), "bastion://newtab");
                        else tab.ShowInternal("", tab.IsPrivate ? "Private tab" : "New tab", Pages.NewTab(tab.IsPrivate, !Settings.Current.FirstRunDone), "bastion://newtab");
                        break;
                    case "diagnostics":
                        if (TorMode) tab.ShowInternal("bastion://diagnostics", "Tor connection", Pages.TorStatus(TorStatusRows())); else ShowDiagnostics(tab);
                        break;
                    case "history": tab.ShowInternal("bastion://history", "History", Pages.History(null)); break;
                    case "settings": tab.ShowInternal("", "New tab", Pages.NewTab(tab.IsPrivate, false), "bastion://newtab"); BeginInvoke((Action)ShowSettings); break;
                    case "whatsnew": tab.ShowInternal("bastion://whatsnew", "What's new", Pages.WhatsNew(Version, ReadChangelog())); break;
                    default: tab.ShowInternal(url, "Not found", Pages.Message("Page not found", "CSI BastionBrowser has no page called '" + page + "'.")); break;
                }
                return;
            }
            tab.Navigate(url, typed, typedText);
        }

        void GoHome() { if (current != null) OpenUrl(current, HomeUrl); }

        void ReloadOrStop()
        {
            if (current == null || current.Core == null) return;
            if (current.IsLoading) current.Stop();
            else if (current.IsInternal) OpenUrl(current, current.RestoreUrl);
            else current.Reload();
        }

        void Zoom(double factor)
        {
            if (current == null || current.Controller == null) return;
            current.Controller.ZoomFactor = factor == 0 ? 1.0 : Math.Max(0.25, Math.Min(5.0, current.Controller.ZoomFactor * factor));
            statusText.Text = "Zoom " + Math.Round(current.Controller.ZoomFactor * 100) + "%";
        }

        void OnInternalMessage(BrowserTab tab, string msg)
        {
            int c = msg.IndexOf(':');
            string cmd = c < 0 ? msg : msg.Substring(0, c), arg = c < 0 ? "" : msg.Substring(c + 1);
            switch (cmd)
            {
                case "go": if (tab == current) Go(arg); break;
                case "home": OpenUrl(tab, HomeUrl); break;
                case "back": if (tab.Core.CanGoBack) tab.GoBack(); else OpenUrl(tab, HomeUrl); break;
                case "open": if (arg == "settings") ShowSettings(); else OpenUrl(tab, "bastion://" + arg); break;
                case "tor":
                    if (!TorMode) break;
                    if (arg == "retry") { var _ = ConnectTorAsync(); }
                    else if (arg == "circuit") NewTorCircuit();
                    break;
                case "insecure": tab.AllowInsecureAndGo(arg); break;
                case "history": tab.ShowInternal("bastion://history", "History", Pages.History(arg)); break;
                case "clearhistory": Store.History.Clear(); Store.SaveAll(); RefreshAutocomplete(); tab.ShowInternal("bastion://history", "History", Pages.History(null)); break;
                case "diag": DiagCommand(tab, arg); break;
                case "pref":
                    if (arg == "protection:open" || arg == "protection:closed") { Settings.Current.NewTabProtectionOpen = arg == "protection:open"; Settings.Current.Save(); }
                    break;
            }
        }

        // ================================================================== Diagnostics
        void ShowDiagnostics(BrowserTab tab)
        {
            var engine = new Dictionary<string, string>();
            engine["CSI BastionBrowser version"] = Version + (safeMode ? " (safe mode)" : "");
            engine["Engine"] = "Chromium via Microsoft Edge WebView2 " + (Env != null ? Env.BrowserVersionString : "not running");
            engine["WebView2 SDK"] = typeof(CoreWebView2Environment).Assembly.GetName().Version.ToString();
            engine["Hardening flags"] = CurrentArgs();
            engine["Encrypted DNS"] = (LocalProxy.Running ? DohResolver.Mode : "off") + " via " + DohResolver.Template + (DohResolver.Template != Settings.Current.DohTemplate() ? " (fallback provider; " + Settings.Current.DohProvider + " is blocked here)" : "") + " - " + DohResolver.Stats();
            if (Settings.DebugPort > 0) engine["WARNING: test mode"] = "DevTools port " + Settings.DebugPort + " is open on 127.0.0.1 (CSI_BASTIONBROWSER_DEBUG_PORT). Programs on this PC can control the browser. Remove the variable for normal use.";
            if (!Updater.ApiBase.StartsWith("https://api.github.com")) engine["WARNING: test update source"] = "Updates come from the local test service " + Updater.ApiBase + " (CSI_BASTIONBROWSER_UPDATE_API). Remove the variable for normal use.";
            engine["Advanced ad blocking"] = AdBlock.Status;
            var us = Settings.Current;
            engine["Updates"] = "source " + (Updater.Source(us) ?? "not set") + (us.GetUpdateToken().Length > 0 ? " (access token saved)" : "") +
                " - " + (us.AutoInstallUpdates ? "installs automatically (checks at start and every " + UpdateCheckHours + " h)" : us.AutoUpdateCheckOn ? "asks before installing" : "automatic updates off") +
                (stagedInfo != null ? " - " + stagedInfo.VersionText + " downloaded, installs on close" : "") + " - last check " + (us.LastUpdateCheck == DateTime.MinValue ? "never" : us.LastUpdateCheck.ToString("g")) +
                (Updater.Available != null ? " - version " + Updater.Available.VersionText + " available" : "") + (Updater.LastError != null ? " - last problem: " + Updater.LastError : "") +
                " - previous version kept: " + (Updater.BackupVersion() ?? "none");
            engine["Private DNS relay"] = LocalProxy.Stats() + (relayDisabled ? " (disabled by self-healing: network blocks it)" : "");
            engine["Proxy"] = Settings.Current.Proxy.Length > 0 ? Settings.Current.Proxy : "none";
            var ts = Settings.Current;
            engine["Work-device guard"] = (ts.WorkDeviceGuard ? "on" : "off") + (ManagedDevice.Reason != null ? " - " + ManagedDevice.Reason : " - personal PC");
            engine["Encrypted tunnel"] = !ts.TunnelEnabled ? "off" : ts.GuardReason() != null ? "disabled by work-device guard - " + ts.GuardReason()
                : (ts.IsNord ? "NordVPN " + (ts.TunnelHost ?? "(no server)") : ts.TunnelHost) + ":" + ts.TunnelPort + " - " + TunnelMonitor.Describe(TunnelMonitor.Last) + (TunnelMonitor.Last != null ? " - " + TunnelMonitor.Last.Detail : "")
                  + " - kill switch " + (ts.TunnelKillSwitch ? "on" : "off") + (Settings.TunnelOverride != null ? " - route: " + Settings.TunnelOverride : "");
            engine["Blocklist"] = Blocklist.Count.ToString("N0") + " domains, " + Blocklist.BlockedCount.ToString("N0") + " requests blocked";
            engine["Profile folder"] = Paths.Profile;
            engine["Uptime"] = (DateTime.Now - Started).ToString(@"hh\:mm\:ss");
            engine["Open tabs"] = tabs.Count.ToString();
            engine["Operating system"] = Environment.OSVersion.VersionString + (Environment.Is64BitProcess ? " (64-bit)" : "");
            var procs = new List<string[]>();
            try
            {
                if (Env != null)
                    foreach (var p in Env.GetProcessInfos())
                    {
                        string mem = "";
                        try { mem = (Process.GetProcessById(p.ProcessId).WorkingSet64 / (1024 * 1024)) + " MB"; } catch { mem = "exited"; }
                        procs.Add(new[] { p.Kind.ToString(), p.ProcessId + " \u00B7 " + mem });
                    }
            }
            catch (Exception ex) { procs.Add(new[] { "error", ex.Message }); }
            var sec = tabs.Where(t => t != tab && t.Security != null && t.Security.IsHttps).Select(t => t.Security).LastOrDefault();
            if (current != null && current != tab && current.Security != null) sec = current.Security;
            tab.ShowInternal("bastion://diagnostics", "Security check-up", Pages.Diagnostics(engine, procs, sec, lastSelfTest, selfTestRunning, Healing, TunnelDiagnosis.Run(Settings.Current)));
        }

        async void DiagCommand(BrowserTab tab, string arg)
        {
            switch (arg)
            {
                case "refresh": ShowDiagnostics(tab); break;
                case "selftest":
                    if (selfTestRunning) return;
                    selfTestRunning = true; ShowDiagnostics(tab);
                    try { lastSelfTest = await SelfTest.Run(this, content); }
                    finally { selfTestRunning = false; }
                    if (tabs.Contains(tab)) ShowDiagnostics(tab);
                    break;
                case "copy":
                    var lines = new List<string> { "CSI BastionBrowser " + Version + " report " + DateTime.Now, "Engine " + (Env != null ? Env.BrowserVersionString : "-"),
                        "Flags " + CurrentArgs() };
                    if (lastSelfTest != null) lines.AddRange(lastSelfTest.Select(x => x.Status + "  " + x.Name + ": " + x.Detail));
                    lines.AddRange(TunnelDiagnosis.Run(Settings.Current).Lines());
                    lines.AddRange(Healing);
                    lines.AddRange(Log.RecentLines().Skip(Math.Max(0, Log.RecentLines().Count - 100)));
                    Clipboard.SetText(string.Join(Environment.NewLine, lines));
                    statusText.Text = "Diagnostic report copied to the clipboard.";
                    break;
                case "logs": Process.Start("explorer.exe", "\"" + Paths.Logs + "\""); break;
                case "taskmgr": if (tab.Core != null) tab.Core.OpenTaskManagerWindow(); break;
                case "blocklist":
                    statusText.Text = "Updating blocklist from GitHub (StevenBlack/hosts)...";
                    try { statusText.Text = await Task.Run(() => Blocklist.Update()); }
                    catch (Exception ex) { statusText.Text = "Blocklist update failed: " + ex.Message; Log.Warn(statusText.Text); }
                    if (tabs.Contains(tab)) ShowDiagnostics(tab);
                    break;
                case "clear": ClearData(); break;
                case "reset":
                    var keepFirst = Settings.Current.FirstRunDone;
                    Settings.Current = Settings.Defaults(); Settings.Current.FirstRunDone = keepFirst; Settings.Current.Save();
                    await RestartEngineAsync("settings reset");
                    break;
            }
        }

        // The changelog ships next to the program (CHANGELOG.md); falls back to a short note if it's missing.
        static string ReadChangelog()
        {
            try
            {
                var p = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "CHANGELOG.md");
                if (!File.Exists(p)) p = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Application.ExecutablePath)), "CHANGELOG.md");
                if (File.Exists(p)) return File.ReadAllText(p);
            }
            catch { }
            return "## " + Version + "\n\n- The full list of changes is in CHANGELOG.md.";
        }

        async Task RunSelfTestToFile()
        {
            int code = 0;
            try
            {
                var results = await SelfTest.Run(this, content);
                File.WriteAllText(selfTestOut, Json.Serializer().Serialize(new { version = Version, engine = Env.BrowserVersionString, flags = CurrentArgs(), checks = results, healing = Healing }));
                code = results.Any(r => r.Status == "FAIL") ? 1 : 0;
            }
            catch (Exception ex) { File.WriteAllText(selfTestOut, "{\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}"); code = 3; }
            Environment.ExitCode = code;
            Close();
        }

        // ================================================================== Chrome updates
        void UpdateChrome(bool forceAddress)
        {
            var t = current;
            if (t == null) return;
            if (forceAddress || !addressEditing) { address.Text = t.DisplayUrl ?? ""; addressEditing = false; }
            backBtn.Enabled = t.Core != null && t.Core.CanGoBack;
            fwdBtn.Enabled = t.Core != null && t.Core.CanGoForward;
            reloadBtn.Text = t.IsLoading ? "\uE711" : "\uE72C";
            starBtn.Text = Store.Bookmarks.Any(b => b.Url == t.DisplayUrl) ? "\uE735" : "\uE734";
            Text = TorMode ? "[Tor] " + t.Title + " - " + TorTitle : (t.IsPrivate ? "[Private] " : "") + t.Title + " - CSI BastionBrowser";
            UpdateShieldWidth();
            starBtn.Invalidate(); reloadBtn.Invalidate();
        }

        Font ChipFont { get { return Theme.PxFont(shieldBtn, "Segoe UI Semibold", 9.25f); } }
        Font ChipIconFont { get { return Theme.PxFont(shieldBtn, Theme.IconFont, 10f); } }

        // The site-security chip at the left of the address bar: coloured icon + short label on a tinted pill.
        void PaintShield(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            // The address bar's oval shows around the chip (no square patch over its rounded end).
            if (omni != null) omni.PaintSurfaceFor(shieldBtn, g); else g.Clear(Theme.P.Omnibox);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            string glyph, label; Color col;
            ShieldState(current, out glyph, out label, out col);
            // An oval: the icon sits in the left semicircle, the label in the middle, the same margin at the right end.
            float h = shieldBtn.Height - 1f;
            using (var bg = new SolidBrush(Color.FromArgb(Theme.P.Dark ? 46 : 30, col)))
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, shieldBtn.Width - 1.5f, h - 0.5f), h / 2f))
                g.FillPath(bg, path);
            int H = shieldBtn.Height, iconBox = H;   // the icon is centred in a square the height of the oval
            TextRenderer.DrawText(g, glyph, ChipIconFont, new Rectangle(Theme.Px(shieldBtn, 2), 0, iconBox, H), col, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            int textLeft = Theme.Px(shieldBtn, 2) + iconBox - Theme.Px(shieldBtn, 2);
            TextRenderer.DrawText(g, label, ChipFont, new Rectangle(textLeft, 0, shieldBtn.Width - textLeft - H / 2, H), col, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        // The chip is as wide as its label (no more "CSI BastionBrow...").
        void UpdateShieldWidth()
        {
            string glyph, label; Color col;
            ShieldState(current, out glyph, out label, out col);
            // icon square + label + half the height at the right end, so the text never touches the rounded end
            int H = shieldBtn.Height;
            int w = Math.Min(Theme.Px(shieldBtn, 220), H + H / 2 + TextRenderer.MeasureText(label, ChipFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width);
            if (shieldBtn.Width != w) { shieldBtn.Width = w; if (omni != null) omni.PerformLayout(); }
            shieldBtn.Invalidate();
        }

        static void ShieldState(BrowserTab t, out string glyph, out string label, out Color col)
        {
            var p = Theme.P;
            glyph = "\uE72E"; label = "Secure"; col = p.Good;
            if (TorMode)
            {
                // In a Tor window the chip always says Tor first; an unencrypted page is flagged (the Tor exit relay can read it).
                glyph = "\uE774"; col = p.Purple; label = "Tor";
                if (t == null || t.IsInternal || string.IsNullOrEmpty(t.DisplayUrl)) return;
                if (!t.DisplayUrl.StartsWith("https:")) { glyph = "\uE7BA"; label = "Tor \u00B7 Not secure"; col = p.Bad; }
                else if (t.Security != null && t.Security.Level == "inspected") { glyph = "\uE7BA"; label = "Tor \u00B7 Inspected"; col = p.Warn; }
                else label = "Tor \u00B7 Secure";
                return;
            }
            if (t == null || t.IsInternal || string.IsNullOrEmpty(t.DisplayUrl)) { glyph = t != null && t.IsPrivate ? "\uE727" : "\uEA18"; label = t != null && t.IsPrivate ? "Private" : "CSI BastionBrowser"; col = t != null && t.IsPrivate ? p.Purple : p.Blue; return; }
            var s = t.Security;
            if (s == null) { if (!t.DisplayUrl.StartsWith("https:")) { glyph = "\uE7BA"; label = "Not secure"; col = p.Bad; } return; }
            switch (s.Level)
            {
                case "quantum": glyph = "\uEA18"; label = "Quantum-safe"; col = p.Good; break;
                case "secure": label = "Secure"; break;
                case "inspected": glyph = "\uE7BA"; label = "Inspected"; col = p.Warn; break;
                default: glyph = "\uE7BA"; label = "Not secure"; col = p.Bad; break;
            }
        }
        static System.Drawing.Drawing2D.GraphicsPath RoundRect(Rectangle r, int rad)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            p.AddArc(r.X, r.Y, rad, rad, 180, 90); p.AddArc(r.Right - rad, r.Y, rad, rad, 270, 90);
            p.AddArc(r.Right - rad, r.Bottom - rad, rad, rad, 0, 90); p.AddArc(r.X, r.Bottom - rad, rad, rad, 90, 90);
            p.CloseFigure(); return p;
        }

        void ShowSiteInfo()
        {
            var t = current;
            if (t == null) return;
            string glyph, label; Color col;
            ShieldState(t, out glyph, out label, out col);
            string host = ""; Uri u; if (Uri.TryCreate(t.DisplayUrl, UriKind.Absolute, out u)) host = u.Host;
            string body;
            var s = t.Security;
            if (t.IsInternal || string.IsNullOrEmpty(t.DisplayUrl))
                body = "This is a built-in CSI BastionBrowser page. It never leaves your computer.";
            else if (s == null && t.DisplayUrl.StartsWith("https:"))
                body = "Your connection to " + host + " is encrypted. (Connection details are still loading.)";
            else if (s == null || !s.IsHttps)
                body = "Your connection to " + host + " is NOT encrypted.\n\nDon't enter passwords, card numbers or personal details on this site.";
            else
            {
                body = s.Level == "quantum"
                    ? "Your connection to " + host + " is private and quantum-resistant.\n\nIt uses " + s.Protocol + " with hybrid post-quantum key exchange (" + s.KeyExchangeGroup + "), so recorded traffic can't be decrypted later, even by a future quantum computer."
                    : s.Level == "inspected"
                        ? "Your connection to " + host + " is encrypted, but a security product on this network or PC decrypts and inspects it:\n" + s.InterceptedBy + "\n\nThis is common on work networks. Your organisation can see this traffic."
                        : "Your connection to " + host + " is encrypted (" + s.Protocol + ", " + s.Cipher + ").\n\nThe site doesn't offer quantum-resistant key exchange yet.";
                body += "\n\nCertificate: " + s.Subject + "\nIssued by: " + s.Issuer +
                        (s.ValidTo != DateTime.MinValue ? "\nValid until: " + s.ValidTo.ToString("d MMM yyyy") : "") +
                        (s.Ech ? "\nEncrypted Client Hello: on (hides the site name from the network)" : "");
            }
            body += "\n\nTrackers blocked on this page: " + t.BlockedOnPage;

            // Sized for the screen's DPI; fonts are in pixels for the same reason (see Theme.PxFont).
            Func<int, int> px = v => Theme.Px(this, v);
            var titleFont = Theme.PxFont(this, "Segoe UI Semibold", 13f);
            var textFont = Theme.PxFont(this, "Segoe UI", 10f);
            var panel = new Panel { Width = px(430), Padding = new Padding(px(14)), BackColor = Theme.P.MenuBg, ForeColor = Theme.P.Text };
            var title = new Label { Text = label, Font = titleFont, ForeColor = col, AutoSize = false, Width = px(400), Location = new Point(px(14), px(10)), UseMnemonic = false };
            title.Height = TextRenderer.MeasureText(label, titleFont).Height + px(4);
            var text = new Label { Text = body, Font = textFont, AutoSize = false, Location = new Point(px(14), title.Bottom + px(4)), MaximumSize = new Size(px(400), 0), Width = px(400), UseMnemonic = false };
            text.Height = TextRenderer.MeasureText(body, textFont, new Size(px(400), 0), TextFormatFlags.WordBreak).Height + px(10);
            var link = new LinkLabel { Text = "Full connection & certificate details", AutoSize = true, UseMnemonic = false, Location = new Point(px(14), text.Bottom + px(6)), Font = textFont, LinkColor = Theme.P.Accent, ActiveLinkColor = Theme.P.Accent };
            panel.Controls.AddRange(new Control[] { title, text, link });
            panel.Height = link.Bottom + px(16);
            var dd = new ToolStripDropDown { Padding = Padding.Empty, Renderer = Theme.Renderer, BackColor = Theme.P.MenuBg };
            dd.Items.Add(new ToolStripControlHost(panel) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = panel.Size });
            link.Click += async delegate { dd.Close(); await OpenTab("bastion://diagnostics", false); };
            dd.Show(shieldBtn, new Point(0, shieldBtn.Height));
        }

        // ================================================================== Keyboard
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (HandleShortcut(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        bool HandleShortcut(Keys k)
        {
            Keys key = k & Keys.KeyCode;
            bool ctrl = (k & Keys.Control) != 0, shift = (k & Keys.Shift) != 0, alt = (k & Keys.Alt) != 0;
            if (ctrl && !shift && key == Keys.T) { var _ = OpenTab(HomeUrl, false); return true; }
            if (ctrl && shift && key == Keys.N) { var _ = OpenTab("bastion://newtab", true); return true; }
            if (alt && shift && !ctrl && key == Keys.N) { if (TorMode) { var _ = OpenTab("bastion://newtab", true); } else BeginInvoke((Action)OpenTorWindow); return true; }
            if (TorMode && ((ctrl && !shift && (key == Keys.H || key == Keys.D)) || (ctrl && shift && key == Keys.Delete))) return true;   // nothing is kept in a Tor window
            if (ctrl && shift && key == Keys.T) { var _ = ReopenClosed(); return true; }
            if (ctrl && (key == Keys.W || key == Keys.F4)) { if (current != null) CloseTab(current); return true; }
            if ((ctrl && key == Keys.L) || (alt && key == Keys.D) || key == Keys.F6) { address.Focus(); address.SelectAll(); return true; }
            if (ctrl && key == Keys.Tab) { CycleTab(shift ? -1 : 1); return true; }
            if (ctrl && !shift && key >= Keys.D1 && key <= Keys.D9)
            {
                int n = key - Keys.D1;
                if (key == Keys.D9) n = tabs.Count - 1;
                if (n < tabs.Count) SelectTab(tabs[n]);
                return true;
            }
            if (ctrl && !shift && key == Keys.H) { var _ = OpenTab("bastion://history", false); return true; }
            if (ctrl && !shift && key == Keys.D) { ToggleBookmark(); return true; }
            if (ctrl && !shift && key == Keys.J) { if (current != null && current.Core != null) current.Core.OpenDefaultDownloadDialog(); return true; }
            if (ctrl && shift && key == Keys.S) { var _ = OpenTab("bastion://diagnostics", false); return true; }
            if (ctrl && shift && key == Keys.Delete) { ClearData(); return true; }
            if (key == Keys.F11) { SetFullScreen(!isFullScreen); return true; }
            if (alt && key == Keys.Home) { GoHome(); return true; }
            if (address.Focused && (key == Keys.F5 || (ctrl && key == Keys.R))) { ReloadOrStop(); return true; }
            if (address.Focused && alt && key == Keys.Left) { backBtn.PerformClick(); return true; }
            if (address.Focused && alt && key == Keys.Right) { fwdBtn.PerformClick(); return true; }
            return false;
        }

        void CycleTab(int dir)
        {
            if (tabs.Count < 2 || current == null) return;
            int i = (tabs.IndexOf(current) + dir + tabs.Count) % tabs.Count;
            SelectTab(tabs[i]);
        }

        // ================================================================== Features
        void ToggleBookmark()
        {
            if (current == null || current.IsInternal || string.IsNullOrEmpty(current.DisplayUrl)) return;
            if (TorMode) { statusText.Text = "Bookmarks can't be added in a Tor window (it keeps nothing). Your bookmarks are still listed in the menu."; return; }
            var existing = Store.Bookmarks.FirstOrDefault(b => b.Url == current.DisplayUrl);
            if (existing != null) { Store.Bookmarks.Remove(existing); statusText.Text = "Bookmark removed."; }
            else { Store.Bookmarks.Add(new Bookmark { Url = current.DisplayUrl, Title = current.Title }); statusText.Text = "Bookmarked: " + current.Title; }
            Store.SaveAll();
            UpdateChrome(false);
        }

        void SetFullScreen(bool on)
        {
            if (on == isFullScreen) return;
            isFullScreen = on;
            if (on)
            {
                preFsState = WindowState; preFsBorder = FormBorderStyle;
                tabRow.Visible = toolbar.Visible = status.Visible = false;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal; WindowState = FormWindowState.Maximized;
            }
            else
            {
                tabRow.Visible = toolbar.Visible = status.Visible = true;
                FormBorderStyle = preFsBorder; WindowState = preFsState;
            }
        }

        async void ClearData()
        {
            if (TorMode) { statusText.Text = "Nothing to clear: everything in this Tor window is deleted when you close it."; return; }
            if (MessageBox.Show(this, "Delete cookies, cache, site data and history?\n\nYou will be signed out of websites.", "Clear browsing data",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await ClearAllData();
            statusText.Text = "Browsing data cleared.";
        }

        async Task ClearAllData()
        {
            var t = tabs.FirstOrDefault(x => !x.IsPrivate && x.Core != null);
            if (t != null) { try { await t.Core.Profile.ClearBrowsingDataAsync(); } catch (Exception ex) { Log.Warn("Clear data: " + ex.Message); } }
            Store.History.Clear(); Store.SaveAll(); RefreshAutocomplete();
            Log.Info("Browsing data cleared.");
        }

        void ShowSettings()
        {
            if (TorMode) { MessageBox.Show(this, "Settings are in your normal CSI BastionBrowser window. A Tor window keeps nothing and changes nothing.", "Private window with Tor", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            // Created system-DPI aware (see Theme.SystemDpi): sharp on the main screen, correctly scaled on any other.
            using (var f = Theme.SystemDpi(() => new SettingsForm(Settings.Current)))
            {
                var answer = Theme.SystemDpi(() => f.ShowDialog(this));
                Theme.Set(answer == DialogResult.OK ? f.Result.Theme : Settings.Current.Theme);   // the dialog previews themes live
                if (answer != DialogResult.OK) return;
                bool updatesWereOff = !Settings.Current.AutoUpdateCheckOn || Updater.Source(Settings.Current) == null;
                Settings.Current = f.Result;
                Settings.Current.Save();
                if (updatesWereOff && Settings.Current.AutoUpdateCheckOn) AutoUpdateTick();   // just switched on: look now
                Blocklist.Load();
                BeginInvoke((Action)(async () =>
                {
                    Settings.TunnelOverride = null; tunnelFailures = 0;
                    var ns = Settings.Current;
                    if (ns.TunnelActive && ns.IsNord)
                    {
                        NordVpn.ResetBackoff(); lastNordKind = null; tunnelOffOffered = false;   // new settings deserve a fresh try
                        await RefreshNordAsync(false, true);                                     // new country = new server list
                    }
                    await CheckTunnelAsync(false);       // verify a new tunnel before any traffic uses it
                    StartTunnelMonitor();
                    await RestartEngineAsync("settings changed");
                }));
                statusText.Text = "Settings saved and applied.";
            }
        }

        bool autocompletePending;
        void RefreshAutocompleteLater()
        {
            if (autocompletePending) return;
            autocompletePending = true;
            var t = new Timer { Interval = 3000 };
            t.Tick += delegate { t.Stop(); t.Dispose(); autocompletePending = false; RefreshAutocomplete(); };
            t.Start();
        }

        void RefreshAutocomplete()
        {
            var col = new AutoCompleteStringCollection();
            if (TorMode) { address.AutoCompleteCustomSource = col; return; }   // your normal history isn't suggested here
            col.AddRange(Store.History.Select(h => h.Url).Concat(Store.Bookmarks.Select(b => b.Url)).Distinct().Reverse().Take(2000).ToArray());
            address.AutoCompleteCustomSource = col;
        }

        public void SaveSession()
        {
            sessionDirty = false;
            if (TorMode) return;   // a Tor window is never restored (and must not touch the normal window's session)
            try
            {
                var urls = tabs.Where(t => !t.IsPrivate).Select(t => t.RestoreUrl).Where(u => !string.IsNullOrEmpty(u)).ToList();
                if (urls.Count == 0) { if (File.Exists(Paths.SessionFile)) File.Delete(Paths.SessionFile); return; }
                var normal = tabs.Where(t => !t.IsPrivate).ToList();
                Json.Save(Paths.SessionFile, new SessionData { Tabs = urls, Selected = Math.Max(0, normal.IndexOf(current)) });
            }
            catch (Exception ex) { Log.Warn("Session save failed: " + ex.Message); }
        }

        protected override async void OnFormClosing(FormClosingEventArgs e)
        {
            if (TorMode)
            {
                // Its profile folder is deleted after the engine has gone (Program.RunTor); nothing else to save.
                if (healthTimer != null) healthTimer.Stop();
                foreach (var t in tabs.ToList()) t.Dispose();
                base.OnFormClosing(e);
                return;
            }
            if (selfTestOut == null && Settings.Current.ClearDataOnExit && !clearedOnExit && Env != null)
            {
                e.Cancel = true;
                clearedOnExit = true;
                await ClearAllData();
                Close();
                return;
            }
            if (selfTestOut == null) { SaveSession(); Store.SaveAll(); }
            if (!e.Cancel) InstallStagedUpdateOnExit();
            if (healthTimer != null) healthTimer.Stop();
            if (updateTimer != null) updateTimer.Stop();
            foreach (var t in tabs.ToList()) t.Dispose();
            base.OnFormClosing(e);
        }
    }
}
