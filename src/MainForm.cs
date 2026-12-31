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
        TabControl tabStrip;
        Button backBtn, fwdBtn, reloadBtn, homeBtn, menuBtn, newTabBtn, starBtn, shieldBtn;
        TextBox address;
        StatusStrip status;
        ToolStripStatusLabel statusText, blockedText, healthText, tunnelText, updateText;
        ToolStripMenuItem updateMenu, rollbackMenu;
        ContextMenuStrip mainMenu;
        Timer healthTimer;
        static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

        readonly string startUrl;

        public MainForm(bool restore, bool safeMode, string selfTestOut, string startUrl = null)
        {
            this.startUrl = startUrl;
            this.restore = restore; this.safeMode = safeMode; this.selfTestOut = selfTestOut;
            Text = "CSI BastionBrowser";
            Width = 1380; Height = 900;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.FromArgb(222, 226, 233);
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (selfTestOut != null) { ShowInTaskbar = false; WindowState = FormWindowState.Minimized; }
            else if (Settings.DebugPort > 0) { StartPosition = FormStartPosition.Manual; Location = new Point(-6000, -6000); }   // automated test: real size, off-screen
            BuildUi();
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
            tabRow = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = BackColor, Padding = new Padding(6, 4, 0, 0) };
            tabStrip = new TabControl
            {
                Dock = DockStyle.Fill, DrawMode = TabDrawMode.OwnerDrawFixed, SizeMode = TabSizeMode.Fixed,
                ItemSize = new Size(220, 30), Padding = new Point(10, 3)
            };
            tabStrip.DrawItem += DrawTab;
            tabStrip.MouseDown += TabMouseDown;
            tabStrip.SelectedIndexChanged += delegate
            {
                if (tabStrip.SelectedTab != null) SelectTab((BrowserTab)tabStrip.SelectedTab.Tag);
            };
            newTabBtn = IconButton("\uE710", "New tab (Ctrl+T)", async delegate { await OpenTab(Settings.Current.HomePage, false); });
            newTabBtn.Dock = DockStyle.Right;
            tabRow.Controls.Add(tabStrip);
            tabRow.Controls.Add(newTabBtn);

            toolbar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.White, Padding = new Padding(6, 6, 6, 6) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 9, RowCount = 1, Margin = Padding.Empty };
            backBtn = IconButton("\uE72B", "Back (Alt+Left)", delegate { if (current != null) current.GoBack(); });
            fwdBtn = IconButton("\uE72A", "Forward (Alt+Right)", delegate { if (current != null) current.GoForward(); });
            reloadBtn = IconButton("\uE72C", "Reload (F5)", delegate { ReloadOrStop(); });
            homeBtn = IconButton("\uE80F", "Home", delegate { GoHome(); });
            shieldBtn = new Button { FlatStyle = FlatStyle.Flat, Height = 32, Width = 150, Margin = new Padding(4, 0, 4, 0), Cursor = Cursors.Hand, TabStop = false };
            shieldBtn.FlatAppearance.BorderSize = 0;
            shieldBtn.Paint += PaintShield;
            shieldBtn.Click += delegate { ShowSiteInfo(); };
            shieldBtn.AccessibleName = "Site security";
            address = new TextBox
            {
                Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11.5f), BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(2, 2, 4, 0), AutoCompleteMode = AutoCompleteMode.SuggestAppend,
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
            starBtn = IconButton("\uE734", "Bookmark this page (Ctrl+D)", delegate { ToggleBookmark(); });
            menuBtn = IconButton("\uE712", "Menu", delegate { mainMenu.Show(menuBtn, new Point(menuBtn.Width - mainMenu.Width, menuBtn.Height)); });
            for (int i = 0; i < 9; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles[5] = new ColumnStyle(SizeType.Percent, 100);
            grid.Controls.Add(backBtn, 0, 0); grid.Controls.Add(fwdBtn, 1, 0); grid.Controls.Add(reloadBtn, 2, 0); grid.Controls.Add(homeBtn, 3, 0);
            grid.Controls.Add(shieldBtn, 4, 0); grid.Controls.Add(address, 5, 0); grid.Controls.Add(starBtn, 6, 0); grid.Controls.Add(menuBtn, 7, 0);
            toolbar.Controls.Add(grid);

            content = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };

            status = new StatusStrip { SizingGrip = true, BackColor = Color.FromArgb(246, 248, 251) };
            statusText = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            blockedText = new ToolStripStatusLabel { ToolTipText = "Trackers blocked this session" };
            healthText = new ToolStripStatusLabel { Text = "\u25CF Starting...", ForeColor = Color.DarkOrange, IsLink = false, ToolTipText = "Click for the security check-up" };
            healthText.Click += async delegate { await OpenTab("bastion://diagnostics", false); };
            tunnelText = new ToolStripStatusLabel { Visible = false, IsLink = false };
            updateText = new ToolStripStatusLabel { Visible = false, IsLink = true, ForeColor = Color.FromArgb(37, 87, 214), ToolTipText = "Click to install the update" };
            updateText.Click += async delegate { if (Updater.Available != null) await InstallUpdateAsync(Updater.Available); };
            tunnelText.Click += delegate { ShowSettings(); };
            status.Items.AddRange(new ToolStripItem[] { statusText, tunnelText, blockedText, healthText });

            Controls.Add(content); Controls.Add(toolbar); Controls.Add(tabRow); Controls.Add(status);
            toolbar.SendToBack(); tabRow.SendToBack(); content.BringToFront();
            BuildMenu();
        }

        Button IconButton(string glyph, string tip, EventHandler click)
        {
            var b = new Button
            {
                Text = glyph, Font = new Font(IconFont, 11f), Width = 38, Height = 32, FlatStyle = FlatStyle.Flat,
                Margin = new Padding(1, 0, 1, 0), Cursor = Cursors.Hand, TabStop = false, BackColor = Color.Transparent
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 236, 243);
            new ToolTip().SetToolTip(b, tip);
            // Screen readers (and UI automation) get the plain name, not the icon-font glyph.
            b.AccessibleName = tip.Split('(')[0].Trim();
            b.AccessibleRole = AccessibleRole.PushButton;
            b.Click += click;
            return b;
        }

        void BuildMenu()
        {
            mainMenu = new ContextMenuStrip { Font = new Font("Segoe UI", 10f), ShowImageMargin = false };
            Action<string, string, Action> add = (text, keys, act) =>
            {
                var it = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys };
                it.Click += delegate { act(); };
                mainMenu.Items.Add(it);
            };
            add("New tab", "Ctrl+T", async () => await OpenTab(Settings.Current.HomePage, false));
            add("New private tab", "Ctrl+Shift+N", async () => await OpenTab("bastion://newtab", true));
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
            updateMenu.Click += async delegate { await CheckForUpdatesInteractive(); };
            mainMenu.Items.Add(updateMenu);
            add("Install update from file...", "", () => InstallFromFile());
            rollbackMenu = new ToolStripMenuItem("Roll back to the previous version...");
            rollbackMenu.Click += delegate { RollBack(); };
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
            if (s.TunnelEnabled && s.GuardReason() != null) { tunnelText.Text = "Tunnel: off (work-device guard)"; tunnelText.ForeColor = Color.DimGray; tunnelText.Visible = true; return; }
            tunnelText.Visible = s.TunnelActive;
            if (!s.TunnelActive || st == null) return;
            tunnelText.Text = "\uD83D\uDD12 Tunnel: " + TunnelMonitor.Describe(st) + (Settings.TunnelOverride == "block" ? " - paused" : Settings.TunnelOverride == "direct" ? " - direct" : "");
            tunnelText.ForeColor = st.Ok && Settings.TunnelOverride == null ? Color.SeaGreen : Color.Firebrick;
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
            if (tabs.Count == 0) await OpenTab(Settings.Current.HomePage, false);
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

        // ================================================================== Updates
        // Daily, quiet check. A newer version shows a link in the status bar; nothing installs without your OK.
        async void CheckForUpdatesInBackground()
        {
            var s = Settings.Current;
            if (selfTestOut != null || !s.AutoUpdateCheckOn || Updater.Source(s) == null) return;
            if ((DateTime.Now - s.LastUpdateCheck).TotalHours < 24) return;
            try
            {
                var info = await Task.Run(() => Updater.Check(s));
                s.LastUpdateCheck = DateTime.Now; s.Save();
                if (info != null && info.VersionText != s.SkippedVersion) ShowUpdateAvailable(info);
            }
            catch (Exception ex) { Log.Warn("Automatic update check: " + ex.Message); }   // quiet: retried tomorrow, shown in diagnostics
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
        void InstallFromFile()
        {
            using (var dlg = new OpenFileDialog { Title = "Choose a CSI BastionBrowser release zip", Filter = "CSI BastionBrowser release (*.zip)|*.zip" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string hash = Updater.Sha256(dlg.FileName);
                    string staged = Updater.Stage(dlg.FileName, null);
                    var v = Updater.StagedVersion(staged);
                    var answer = MessageBox.Show(this, "This package contains CSI BastionBrowser " + v.Major + "." + v.Minor + "." + v.Build + " (you have " + Version + ").\n\nSHA-256 of the file:\n" + hash +
                        "\n\nCompare it with the checksum shown for the download on the GitHub release page. Install only if they match.\n\nInstall now? CSI BastionBrowser will restart and reopen your tabs.",
                        "CSI BastionBrowser - install update from file", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                    if (answer == DialogResult.Yes) StartInstallerAndClose(staged, false);
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "CSI BastionBrowser - update not installed", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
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

        string CurrentArgs() { return Settings.Current.BuildBrowserArguments(safeMode, LocalProxy.Running ? LocalProxy.Port : 0); }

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
                tabs.Clear(); tabStrip.TabPages.Clear(); current = null;
                Env = null;
                await Task.WhenAny(exited.Task, Task.Delay(6000)); // let the old engine release the profile
                if (!await CreateEnvironmentAsync()) { Environment.Exit(2); }
                foreach (var s in snapshot) await OpenTab(s.Url, s.IsPrivate, false);
                if (tabs.Count == 0) await OpenTab(Settings.Current.HomePage, false);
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

        void SetHealth(string text, Color c) { healthText.Text = text; healthText.ForeColor = c; }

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
            var tab = new BrowserTab(content, isPrivate, isPrivate ? insecureAllowedPrivate : insecureAllowed);
            var page = new TabPage("New tab") { Tag = tab };
            tabs.Add(tab);
            tabStrip.TabPages.Add(page);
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
                tabs.Remove(tab); tabStrip.TabPages.Remove(page); tab.Dispose();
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
            var page = tabStrip.TabPages.Cast<TabPage>().FirstOrDefault(p => p.Tag == tab);
            if (page != null && tabStrip.SelectedTab != page) tabStrip.SelectedTab = page;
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
            var page = tabStrip.TabPages.Cast<TabPage>().FirstOrDefault(p => p.Tag == tab);
            if (page != null) tabStrip.TabPages.Remove(page);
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
                switch (page)
                {
                    case "newtab": case "": tab.ShowInternal("", tab.IsPrivate ? "Private tab" : "New tab", Pages.NewTab(tab.IsPrivate, !Settings.Current.FirstRunDone), "bastion://newtab"); break;
                    case "diagnostics": ShowDiagnostics(tab); break;
                    case "history": tab.ShowInternal("bastion://history", "History", Pages.History(null)); break;
                    case "settings": tab.ShowInternal("", "New tab", Pages.NewTab(tab.IsPrivate, false), "bastion://newtab"); BeginInvoke((Action)ShowSettings); break;
                    case "whatsnew": tab.ShowInternal("bastion://whatsnew", "What's new", Pages.WhatsNew(Version, ReadChangelog())); break;
                    default: tab.ShowInternal(url, "Not found", Pages.Message("Page not found", "CSI BastionBrowser has no page called '" + page + "'.")); break;
                }
                return;
            }
            tab.Navigate(url, typed, typedText);
        }

        void GoHome() { if (current != null) OpenUrl(current, Settings.Current.HomePage); }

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
                case "home": OpenUrl(tab, Settings.Current.HomePage); break;
                case "back": if (tab.Core.CanGoBack) tab.GoBack(); else OpenUrl(tab, Settings.Current.HomePage); break;
                case "open": if (arg == "settings") ShowSettings(); else OpenUrl(tab, "bastion://" + arg); break;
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
                " - automatic check " + (us.AutoUpdateCheckOn ? "on" : "off") + " - last check " + (us.LastUpdateCheck == DateTime.MinValue ? "never" : us.LastUpdateCheck.ToString("g")) +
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
            Text = (t.IsPrivate ? "[Private] " : "") + t.Title + " - CSI BastionBrowser";
            shieldBtn.Invalidate();
        }

        void PaintShield(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(shieldBtn.BackColor == Color.Transparent ? Color.White : shieldBtn.BackColor);
            string glyph, label; Color col;
            ShieldState(current, out glyph, out label, out col);
            using (var bg = new SolidBrush(Color.FromArgb(28, col)))
            using (var path = RoundRect(new Rectangle(0, 2, shieldBtn.Width - 1, shieldBtn.Height - 5), 12))
                g.FillPath(bg, path);
            TextRenderer.DrawText(g, glyph, new Font(IconFont, 10.5f), new Rectangle(6, 0, 24, shieldBtn.Height), col, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, label, new Font("Segoe UI Semibold", 9.5f), new Rectangle(30, 0, shieldBtn.Width - 32, shieldBtn.Height), col, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        static void ShieldState(BrowserTab t, out string glyph, out string label, out Color col)
        {
            glyph = "\uE72E"; label = "Secure"; col = Color.SeaGreen;
            if (t == null || t.IsInternal || string.IsNullOrEmpty(t.DisplayUrl)) { glyph = "\uE83D"; label = t != null && t.IsPrivate ? "Private" : "CSI BastionBrowser"; col = t != null && t.IsPrivate ? Color.MediumPurple : Color.SlateGray; return; }
            var s = t.Security;
            if (s == null) { if (!t.DisplayUrl.StartsWith("https:")) { glyph = "\uE7BA"; label = "Not secure"; col = Color.Firebrick; } return; }
            switch (s.Level)
            {
                case "quantum": glyph = "\uE83D"; label = "Quantum-safe"; col = Color.SeaGreen; break;
                case "secure": label = "Secure"; break;
                case "inspected": glyph = "\uE7BA"; label = "Inspected"; col = Color.DarkOrange; break;
                default: glyph = "\uE7BA"; label = "Not secure"; col = Color.Firebrick; break;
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

            var panel = new Panel { Width = 430, Padding = new Padding(14), BackColor = Color.White };
            var title = new Label { Text = label, Font = new Font("Segoe UI Semibold", 13f), ForeColor = col, AutoSize = false, Width = 400, Height = 30, Location = new Point(14, 10) };
            var text = new Label { Text = body, Font = new Font("Segoe UI", 10f), AutoSize = false, Location = new Point(14, 44), MaximumSize = new Size(400, 0), Width = 400 };
            text.Height = TextRenderer.MeasureText(body, text.Font, new Size(400, 0), TextFormatFlags.WordBreak).Height + 10;
            var link = new LinkLabel { Text = "Full connection & certificate details", AutoSize = true, Location = new Point(14, text.Bottom + 6), Font = new Font("Segoe UI", 10f) };
            panel.Controls.AddRange(new Control[] { title, text, link });
            panel.Height = link.Bottom + 16;
            var dd = new ToolStripDropDown { Padding = Padding.Empty };
            dd.Items.Add(new ToolStripControlHost(panel) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = panel.Size });
            link.Click += async delegate { dd.Close(); await OpenTab("bastion://diagnostics", false); };
            dd.Show(shieldBtn, new Point(0, shieldBtn.Height));
        }

        // ================================================================== Tab strip drawing
        void DrawTab(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= tabStrip.TabPages.Count) return;
            var tab = tabStrip.TabPages[e.Index].Tag as BrowserTab;
            var r = tabStrip.GetTabRect(e.Index);
            bool sel = e.Index == tabStrip.SelectedIndex;
            var bg = sel ? Color.White : (tab != null && tab.IsPrivate ? Color.FromArgb(226, 218, 245) : Color.FromArgb(222, 226, 233));
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, r);
            if (tab == null) return;
            if (tab.IsPrivate) using (var p = new SolidBrush(Color.MediumPurple)) e.Graphics.FillRectangle(p, r.X, r.Bottom - 3, r.Width, 3);
            var iconRect = new Rectangle(r.X + 8, r.Y + (r.Height - 16) / 2, 16, 16);
            if (tab.IsLoading) TextRenderer.DrawText(e.Graphics, "\uE895", new Font(IconFont, 9f), iconRect, Color.SteelBlue, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            else if (tab.Favicon != null) e.Graphics.DrawImage(tab.Favicon, iconRect);
            else TextRenderer.DrawText(e.Graphics, tab.IsPrivate ? "\uE727" : "\uE774", new Font(IconFont, 9f), iconRect, Color.SlateGray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, tab.Title, Font, new Rectangle(r.X + 30, r.Y, r.Width - 58, r.Height), Color.FromArgb(29, 36, 51),
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, "\uE711", new Font(IconFont, 7.5f), CloseRect(r), Color.DimGray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        static Rectangle CloseRect(Rectangle r) { return new Rectangle(r.Right - 24, r.Y + (r.Height - 18) / 2, 18, 18); }

        void TabMouseDown(object sender, MouseEventArgs e)
        {
            for (int i = 0; i < tabStrip.TabPages.Count; i++)
            {
                var r = tabStrip.GetTabRect(i);
                if (!r.Contains(e.Location)) continue;
                var tab = (BrowserTab)tabStrip.TabPages[i].Tag;
                if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && CloseRect(r).Contains(e.Location))) CloseTab(tab);
                return;
            }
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
            if (ctrl && !shift && key == Keys.T) { var _ = OpenTab(Settings.Current.HomePage, false); return true; }
            if (ctrl && shift && key == Keys.N) { var _ = OpenTab("bastion://newtab", true); return true; }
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
            using (var f = new SettingsForm(Settings.Current))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Settings.Current = f.Result;
                Settings.Current.Save();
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
            col.AddRange(Store.History.Select(h => h.Url).Concat(Store.Bookmarks.Select(b => b.Url)).Distinct().Reverse().Take(2000).ToArray());
            address.AutoCompleteCustomSource = col;
        }

        public void SaveSession()
        {
            sessionDirty = false;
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
            if (selfTestOut == null && Settings.Current.ClearDataOnExit && !clearedOnExit && Env != null)
            {
                e.Cancel = true;
                clearedOnExit = true;
                await ClearAllData();
                Close();
                return;
            }
            if (selfTestOut == null) { SaveSession(); Store.SaveAll(); }
            if (healthTimer != null) healthTimer.Stop();
            foreach (var t in tabs.ToList()) t.Dispose();
            base.OnFormClosing(e);
        }
    }
}
