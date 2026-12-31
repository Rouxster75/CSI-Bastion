// CSI BastionBrowser - friendly settings dialog with one-click presets.
using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace BastionBrowser
{
    public class SettingsForm : Form
    {
        public Settings Result;
        ComboBox search, dohMode, dohProvider;
        TextBox home, proxy;
        CheckBox httpsOnly, trackers, adblock, strictTp, webrtc, passwords, clearExit, gpu, restore, tunnelOn, killSwitch;
        ComboBox provider, nordCountry;
        ComboBox updateMode; TextBox updateRepo, updateToken; Label updateResult;
        Label credHint;
        TextBox tunnelServer, tunnelUser, tunnelPass;
        CheckBox guard;
        Label guardNote;
        CheckBox torOn; TextBox torPath, torBridges; Label torFound; ToolTip torFoundTip;

        void UpdateTorFound()
        {
            if (torFound == null) return;
            string exe = TorService.FindTorExe(new Settings { TorPath = torPath.Text.Trim().Trim('"') });
            torFound.ForeColor = exe != null ? Color.SeaGreen : Color.DimGray;
            torFound.Text = exe != null ? "\u2714 Found: " + exe : "No tor.exe found yet (a running Tor is also used).";
            if (torFoundTip != null) torFoundTip.SetToolTip(torFound, exe ?? "");
        }
        Control[] tunnelControls;

        // With the guard on, a managed PC can't use the tunnel: the controls are locked and the notice explains why.
        void UpdateGuard()
        {
            bool locked = guard.Checked && ManagedDevice.Reason != null;
            if (tunnelControls != null) foreach (var ctl in tunnelControls) ctl.Enabled = !locked;
            UpdateProvider();
            if (guardNote != null)
            {
                guardNote.ForeColor = locked ? Color.Firebrick : Color.DarkOrange;
                guardNote.Text = locked
                    ? "\u26D4 Work-device guard is on: " + ManagedDevice.Reason + ". The tunnel and encrypted DNS stay off on this PC."
                    : "\u26A0 This is a work device: " + ManagedDevice.Reason + ". Personal tunnels and encrypted DNS often break workplace IT policy - check your organisation's rules, or turn the work-device guard on.";
            }
        }
        bool IsNordSelected { get { return provider != null && provider.SelectedIndex == 1; } }

        // Own server needs an address; NordVPN needs a country instead, and its *service* credentials.
        void UpdateProvider()
        {
            if (provider == null || tunnelServer == null) return;
            bool locked = guard.Checked && ManagedDevice.Reason != null;
            tunnelServer.Enabled = !locked && !IsNordSelected;
            nordCountry.Enabled = !locked && IsNordSelected;
            credHint.Text = IsNordSelected
                ? "NordVPN: use your service credentials from Nord Account > NordVPN > Advanced settings > Set up NordVPN manually - NOT your email and password. Unofficial use of NordVPN's HTTPS proxy servers (port 89); not endorsed by Nord Security."
                : "The user name and password from your server setup (tools\\tunnel-server).";
        }
        Label tunnelResult;
        Settings original;
        int y;
        float k = 1f;
        int D(int v) { return (int)Math.Round(v * k); }
        Panel body;

        public SettingsForm(Settings s)
        {
            Text = "CSI BastionBrowser settings";
            Font = new Font("Segoe UI", 10f);
            // Sizing: fonts (in points) already follow the screen scaling, so every pixel position below goes through D()
            // (100 % = the numbers written here) and WinForms auto-scaling is off, so nothing is scaled twice.
            AutoScaleMode = AutoScaleMode.None;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = Math.Max(1f, g.DpiX / 96f);
            y = D(16);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(D(660), work.Width - D(40)), Math.Min(D(760), work.Height * 9 / 10));
            // Moving the dialog to a screen with other scaling keeps its layout intact instead of cutting it off.
            DpiChanged += (s2, e2) => { e2.Cancel = true; };

            body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(D(20)) };
            Controls.Add(body);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = D(56), FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(D(12)), Tag = "alt" };
            var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Width = D(100), Height = D(32), Tag = "primary" };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = D(100), Height = D(32) };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
            Controls.Add(buttons);
            AcceptButton = ok; CancelButton = cancel;

            Heading("Appearance");
            theme = Combo("Theme", new[] { CSIThemeLabel("system"), CSIThemeLabel("light"), CSIThemeLabel("dark") });
            Hint("Same as Windows follows your Windows light or dark mode setting. Web pages that support it follow too.");
            theme.SelectedIndexChanged += delegate { if (original != null) BastionBrowser.Theme.Set(ThemeValue); };   // live preview

            Heading("Quick setup");
            var presets = new FlowLayoutPanel { Location = new Point(D(20), y), Size = new Size(D(580), D(42)) };
            var max = new Button { Text = "Maximum protection", Width = D(190), Height = D(34) };
            var bal = new Button { Text = "Balanced (best compatibility)", Width = D(240), Height = D(34) };
            max.Click += delegate { Apply(KeepTunnel(Preset(true))); };
            bal.Click += delegate { Apply(KeepTunnel(Preset(false))); };
            presets.Controls.Add(max); presets.Controls.Add(bal);
            body.Controls.Add(presets); y += D(48);

            Heading("Searching");
            search = Combo("Search engine", Settings.SearchEngines.Keys.ToArray());
            home = TextField("Home page", "bastion://newtab shows the CSI BastionBrowser start page");
            restore = Check("Reopen my tabs when CSI BastionBrowser starts", "");

            Heading("Encryption & privacy");
            httpsOnly = Check("HTTPS-Only mode", "Always use encrypted connections, and warn before any unencrypted site.");
            dohMode = Combo("Private DNS (DNS-over-HTTPS)", new[] { "secure", "automatic", "off" });
            Hint("secure = always encrypted (strictest)   automatic = encrypted when the network allows   off = use the network's DNS");
            dohProvider = Combo("Private DNS provider", Settings.DohProviders.Keys.ToArray(), true);
            Hint("Or type your own DoH address, e.g. https://dns.nextdns.io/yourid");
            trackers = Check("Block trackers, malicious ads and crypto-miners", "");
            adblock = Check("Advanced ad blocking (uBlock Origin Lite)", "Blocks ads and trackers with EasyList, EasyPrivacy, uBlock filters and malware lists. Bundled with CSI BastionBrowser; no data leaves your PC.");
            strictTp = Check("Strict tracking prevention", "Blocks most cross-site tracking. A few sites may need you to sign in again.");
            webrtc = Check("Prevent WebRTC from revealing my real IP address", "");
            passwords = Check("Offer to save passwords", "Off by default. A dedicated password manager is safer.");
            clearExit = Check("Clear cookies, cache and history when I close CSI BastionBrowser", "");

            Heading("Network routing (advanced)");
            proxy = TextField("Proxy / tunnel", "Leave empty for normal use. Tor: socks5://127.0.0.1:9050   VPN or corporate proxy: http://host:port");

            Heading("Encrypted tunnel");
            Hint("Sends all browsing through one encrypted TLS tunnel - to a server you run (Caddy + forwardproxy, see tools\\tunnel-server\\README.md) or to NordVPN's HTTPS proxy servers. Your local network only sees encrypted traffic to that server.");
            string managed = ManagedDevice.Reason;
            guard = Check("Work-device guard", "When on, the tunnel and encrypted DNS are switched off on work-managed PCs (domain, Entra ID or MDM). Off by default.");
            if (managed != null)
            {
                guardNote = new Label { ForeColor = Color.DarkOrange, Location = new Point(D(24), y), MaximumSize = new Size(D(560), 0), AutoSize = true,
                    Text = "\u26A0 This is a work device: " + managed + ". Personal tunnels and encrypted DNS often break workplace IT policy - check your organisation's rules, or turn the work-device guard on." };
                body.Controls.Add(guardNote); y += guardNote.PreferredHeight + D(10);
            }
            tunnelOn = Check("Use my encrypted tunnel", "");
            provider = Combo("Tunnel provider", new[] { "My own server", "NordVPN (HTTPS proxy)" });
            tunnelServer = TextField("Tunnel server", "Your server's domain name, e.g. tunnel.example.com (port 443 unless you add :port)");
            nordCountry = Combo("NordVPN country", NordVpn.Countries.Select(c => c[0]).ToArray());
            Hint("CSI BastionBrowser picks NordVPN's recommended (least busy) servers in that country and moves to the next one if a server stops answering.");
            tunnelUser = TextField("User name", "");
            credHint = new Label { ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8.75f), Location = new Point(D(40), y - D(4)), MaximumSize = new Size(D(540), 0), Size = new Size(D(540), D(48)) };
            body.Controls.Add(credHint); y += D(50);
            tunnelPass = TextField("Password", "Stored encrypted for your Windows account only. Leave blank to keep the saved password.");
            tunnelPass.UseSystemPasswordChar = true;
            killSwitch = Check("Kill switch: stop browsing if the tunnel is down", "Recommended. Nothing is ever sent outside the tunnel, even for a moment.");
            var test = new Button { Text = "Test connection", Location = new Point(D(24), y), Width = D(150), Height = D(30) };
            tunnelResult = new Label { Location = new Point(D(184), y + D(6)), MaximumSize = new Size(D(400), 0), AutoSize = true };
            test.Click += async delegate
            {
                string pw = tunnelPass.Text.Length > 0 ? tunnelPass.Text : original.GetTunnelPassword(), user = tunnelUser.Text.Trim();
                string host; int port;
                test.Enabled = false; tunnelResult.ForeColor = Color.DimGray; tunnelResult.Text = "Testing...";
                if (IsNordSelected)
                {
                    // Check the sign-in details first: the most common mistake is the email login instead of service credentials.
                    string credProblem = NordVpn.CheckCredentials(user, pw);
                    if (credProblem != null) { test.Enabled = true; tunnelResult.ForeColor = Color.Firebrick; tunnelResult.Text = "\u2716 " + credProblem; return; }
                    tunnelResult.Text = "Step 1 of 2: finding NordVPN servers...";
                    string cc = NordVpn.Countries[Math.Max(0, nordCountry.SelectedIndex)][1];
                    System.Collections.Generic.List<string> list = null;
                    var failure = await System.Threading.Tasks.Task.Run(() => NordVpn.TryFetch(cc, out list));
                    if (failure != null)
                    {
                        Log.Warn("Test connection: NordVPN server list " + failure.Kind + " [" + failure.Technical + "]");
                        test.Enabled = true; tunnelResult.ForeColor = Color.Firebrick;
                        tunnelResult.Text = "\u2716 " + failure.Title + ". " + failure.Advice + (failure.NetworkRefuses && ManagedDevice.Reason != null ? " (This is a work device.)" : "");
                        return;
                    }
                    host = list[0]; port = NordVpn.ProxyPort;
                    tunnelResult.Text = "Step 2 of 2: testing " + host + "...";
                }
                else
                {
                    var p = Settings.ParseTunnel(tunnelServer.Text);
                    if (p.Item1 == null) { test.Enabled = true; tunnelResult.ForeColor = Color.Firebrick; tunnelResult.Text = "Enter a valid server name first."; return; }
                    host = p.Item1; port = p.Item2;
                }
                var st = await System.Threading.Tasks.Task.Run(() => TunnelMonitor.Probe(host, port, user, pw));
                test.Enabled = true;
                tunnelResult.ForeColor = st.Ok ? Color.SeaGreen : Color.Firebrick;
                tunnelResult.Text = (st.Ok ? "\u2714 Works: " : "\u2716 ") + (IsNordSelected ? host + ": " : "") + st.Detail;
            };
            body.Controls.Add(test); body.Controls.Add(tunnelResult); y += D(44);
            tunnelControls = new Control[] { tunnelOn, provider, tunnelServer, nordCountry, tunnelUser, tunnelPass, killSwitch, test };
            provider.SelectedIndexChanged += delegate { UpdateProvider(); };
            guard.CheckedChanged += delegate { UpdateGuard(); };

            Heading("Private windows with Tor");
            Hint("Opens separate private windows (Menu > New private window with Tor) that send every connection, including the DNS lookup of each site, through the Tor network. Sites and your network can't see your IP address. Uses the Tor you install yourself - CSI BastionBrowser doesn't include it. For the strongest anonymity, use Tor Browser.");
            if (managed != null)
            {
                var torNote = new Label { ForeColor = Color.Firebrick, Location = new Point(D(24), y), MaximumSize = new Size(D(560), 0), AutoSize = true,
                    Text = "\u26D4 This is a work device (" + managed + "). Tor is very likely against your organisation's IT policy - don't use it here." };
                body.Controls.Add(torNote); y += torNote.PreferredHeight + D(10);
            }
            torOn = Check("Allow private windows with Tor", "Off by default. The work-device guard, when on, blocks them on work-managed PCs.");
            torPath = TextField("tor.exe (optional)", "Leave empty to look in a 'tor' folder next to CSI BastionBrowser and in Tor Browser's usual place. A Tor that is already running (port 9050 or 9150) is used as well.");
            var browseTor = new Button { Text = "Browse...", Location = new Point(D(24), y), Width = D(110), Height = D(30) };
            // One line: a long path ends in "..." (the full path is in the tooltip), so it never runs into the next field.
            torFound = new Label { Location = new Point(D(144), y + D(6)), Size = new Size(D(440), D(22)), AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = Color.DimGray };
            torFoundTip = new ToolTip();
            browseTor.Click += delegate
            {
                using (var dlg = new OpenFileDialog { Title = "Choose tor.exe", Filter = "Tor (tor.exe)|tor.exe", CheckFileExists = true })
                    if (dlg.ShowDialog(this) == DialogResult.OK) torPath.Text = dlg.FileName;
            };
            torPath.TextChanged += delegate { UpdateTorFound(); };
            body.Controls.Add(browseTor); body.Controls.Add(torFound); y += D(42);
            body.Controls.Add(new Label { Text = "Bridges (optional)", Location = new Point(D(24), y + D(4)), AutoSize = true });
            torBridges = new TextBox { Location = new Point(D(300), y), Width = D(280), Height = D(70), Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = false };
            body.Controls.Add(torBridges); y += D(78);
            Hint("Only if your network blocks Tor: paste bridge lines from bridges.torproject.org, one per line (obfs4 needs lyrebird.exe from the Tor Expert Bundle).");

            Heading("Updates");
            updateMode = Combo("Updates", UpdateModeLabels);
            updateRepo = TextField("Update source", "The GitHub repository updates come from, as owner/name. The official one is " + Updater.DefaultRepo + "; clear the box to go back to it.");
            updateToken = TextField("Access token", "Needed only for a private repository: a fine-grained GitHub token with read-only 'Contents' access to that one repository. Stored encrypted for your Windows account. Leave blank to keep the saved token.");
            updateToken.UseSystemPasswordChar = true;
            var checkNow = new Button { Text = "Check now", Location = new Point(D(24), y), Width = D(150), Height = D(30) };
            updateResult = new Label { Location = new Point(D(184), y + D(6)), MaximumSize = new Size(D(400), 0), AutoSize = true };
            checkNow.Click += async delegate
            {
                var probe = new Settings { UpdateRepo = updateRepo.Text.Trim(), UpdateTokenProtected = original.UpdateTokenProtected };
                if (updateToken.Text.Length > 0) probe.SetUpdateToken(updateToken.Text);
                if (probe.UpdateRepo.Length > 0 && !Updater.IsValidRepo(probe.UpdateRepo)) { updateResult.ForeColor = Color.Firebrick; updateResult.Text = "Enter the repository as owner/name."; return; }
                checkNow.Enabled = false; updateResult.ForeColor = Color.DimGray; updateResult.Text = "Checking...";
                string text; bool good;
                try { var info = await System.Threading.Tasks.Task.Run(() => Updater.Check(probe)); good = true; text = info == null ? "\u2714 You have the latest version (" + AppVersion.Text + ")." : "\u2714 Version " + info.VersionText + " is available - save, then use Menu > Install update."; }
                catch (Exception ex) { good = false; text = "\u2716 " + ex.Message; }
                checkNow.Enabled = true; updateResult.ForeColor = good ? Color.SeaGreen : Color.Firebrick; updateResult.Text = text;
            };
            body.Controls.Add(checkNow); body.Controls.Add(updateResult); y += D(56);

            Heading("Stability");
            gpu = Check("Turn off graphics acceleration", "Use only if pages flicker or crash. CSI BastionBrowser turns this on by itself if needed.");

            Apply(s);
            BastionBrowser.Theme.Style(this);
        }

        static readonly string[] UpdateModeValues = { "auto", "ask", "off" };
        static readonly string[] UpdateModeLabels = { "Install automatically (recommended)", "Ask before installing", "Off (check only from the menu)" };
        // Stored empty while it is the default source, so the built-in repository keeps applying.
        string RepoValue { get { string r = updateRepo.Text.Trim(); return r.Length == 0 || string.Equals(r, Updater.Source(new Settings { UpdateRepo = "" }), StringComparison.OrdinalIgnoreCase) ? "" : r; } }
        string UpdateModeValue { get { return UpdateModeValues[Math.Max(0, updateMode.SelectedIndex)]; } }
        ComboBox theme;
        static string CSIThemeLabel(string m) { return BastionBrowser.Theme.Label(m); }
        string ThemeValue { get { return theme.SelectedIndex == 1 ? "light" : theme.SelectedIndex == 2 ? "dark" : "system"; } }

        Settings KeepTunnel(Settings p)
        {
            p.TunnelEnabled = tunnelOn.Checked; p.TunnelServer = tunnelServer.Text; p.TunnelUser = tunnelUser.Text;
            p.TunnelPasswordProtected = original.TunnelPasswordProtected; p.TunnelKillSwitch = killSwitch.Checked;
            p.WorkDeviceGuard = guard.Checked;
            p.TunnelProvider = IsNordSelected ? "nordvpn" : "own";
            p.NordCountry = NordVpn.Countries[Math.Max(0, nordCountry.SelectedIndex)][1];
            p.NordServers = original.NordServers; p.NordServersCountry = original.NordServersCountry; p.NordServersFetched = original.NordServersFetched;
            p.LastVersion = original.LastVersion; p.NewTabProtectionOpen = original.NewTabProtectionOpen; p.Theme = ThemeValue; p.WindowBounds = original.WindowBounds;
            p.UpdateRepo = RepoValue; p.UpdateTokenProtected = original.UpdateTokenProtected; p.UpdateMode = UpdateModeValue; p.AutoCheckUpdates = p.UpdateMode != "off";
            p.LastUpdateCheck = original.LastUpdateCheck; p.SkippedVersion = original.SkippedVersion;
            p.AllowTorWindows = torOn.Checked; p.TorPath = torPath.Text.Trim(); p.TorBridges = torBridges.Text; p.TorStartTimeoutSeconds = original.TorStartTimeoutSeconds;
            return p;
        }

        static Settings Preset(bool maximum)
        {
            var p = Settings.Defaults();
            p.FirstRunDone = true;
            if (!maximum) { p.DohMode = "automatic"; p.StrictTrackingPrevention = false; }
            // Presets never touch the tunnel configuration.
            else { p.ClearDataOnExit = true; }
            return p;
        }

        void Apply(Settings s)
        {
            theme.SelectedIndex = s.Theme == "light" ? 1 : s.Theme == "dark" ? 2 : 0;
            search.SelectedItem = s.SearchEngine;
            home.Text = s.HomePage;
            restore.Checked = s.RestoreSession;
            httpsOnly.Checked = s.HttpsOnly;
            dohMode.SelectedItem = s.DohMode;
            dohProvider.Text = s.DohProvider;
            trackers.Checked = s.BlockTrackers;
            adblock.Checked = s.AdvancedAdBlocking;
            updateMode.SelectedIndex = Math.Max(0, Array.IndexOf(UpdateModeValues, s.UpdateMode));
            updateRepo.Text = Updater.Source(s);   // shows the repository in use (the built-in one when none is set)
            updateToken.Text = "";
            strictTp.Checked = s.StrictTrackingPrevention;
            webrtc.Checked = s.BlockWebRtcLeaks;
            passwords.Checked = s.SavePasswords;
            clearExit.Checked = s.ClearDataOnExit;
            proxy.Text = s.Proxy;
            gpu.Checked = s.DisableGpu;
            if (original == null) original = s;
            tunnelOn.Checked = s.TunnelEnabled;
            tunnelServer.Text = s.TunnelServer;
            tunnelUser.Text = s.TunnelUser;
            tunnelPass.Text = "";
            killSwitch.Checked = s.TunnelKillSwitch;
            guard.Checked = s.WorkDeviceGuard;
            torOn.Checked = s.AllowTorWindows;
            torPath.Text = s.TorPath ?? "";
            torBridges.Text = (s.TorBridges ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            UpdateTorFound();
            provider.SelectedIndex = s.IsNord ? 1 : 0;
            int ci = Array.FindIndex(NordVpn.Countries, c => c[1] == (s.NordCountry ?? ""));
            nordCountry.SelectedIndex = ci < 0 ? 0 : ci;
            UpdateGuard();
            Result = s;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK)
            {
                var r = new Settings
                {
                    SearchEngine = (string)search.SelectedItem, HomePage = home.Text.Trim(), RestoreSession = restore.Checked,
                    HttpsOnly = httpsOnly.Checked, DohMode = (string)dohMode.SelectedItem, DohProvider = dohProvider.Text.Trim(),
                    BlockTrackers = trackers.Checked, StrictTrackingPrevention = strictTp.Checked, BlockWebRtcLeaks = webrtc.Checked,
                    SavePasswords = passwords.Checked, ClearDataOnExit = clearExit.Checked, Proxy = proxy.Text.Trim(), DisableGpu = gpu.Checked,
                    FirstRunDone = true, GpuCrashCount = original.GpuCrashCount,
                    TunnelEnabled = tunnelOn.Checked, TunnelServer = tunnelServer.Text.Trim(), TunnelUser = tunnelUser.Text.Trim(),
                    TunnelPasswordProtected = original.TunnelPasswordProtected, TunnelKillSwitch = killSwitch.Checked,
                    WorkDeviceGuard = guard.Checked,
                    TunnelProvider = IsNordSelected ? "nordvpn" : "own",
                    NordCountry = NordVpn.Countries[Math.Max(0, nordCountry.SelectedIndex)][1],
                    NordServers = original.NordServers, NordServersCountry = original.NordServersCountry, NordServersFetched = original.NordServersFetched,
                    AdvancedAdBlocking = adblock.Checked, LastVersion = original.LastVersion, NewTabProtectionOpen = original.NewTabProtectionOpen, Theme = ThemeValue, WindowBounds = original.WindowBounds,
                    UpdateRepo = RepoValue, UpdateTokenProtected = original.UpdateTokenProtected, UpdateMode = UpdateModeValue, AutoCheckUpdates = UpdateModeValue != "off",
                    LastUpdateCheck = original.LastUpdateCheck, SkippedVersion = original.SkippedVersion,
                    AllowTorWindows = torOn.Checked, TorPath = torPath.Text.Trim().Trim('"'), TorBridges = torBridges.Text.Replace("\r\n", "\n"),
                    TorStartTimeoutSeconds = original.TorStartTimeoutSeconds
                };
                if (r.TorPath.Length > 0 && !r.TorPath.EndsWith("tor.exe", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "The Tor path must point to tor.exe (or leave it empty).", "Check settings");
                    e.Cancel = true; return;
                }
                int badBridges = r.TorBridges.Split('\n').Count(l => l.Trim().Length > 0 && !l.Trim().StartsWith("#")) - TorService.BridgeLines(r.TorBridges).Count;
                if (badBridges > 0)
                {
                    MessageBox.Show(this, badBridges + " bridge line(s) aren't in the expected form (for example: obfs4 1.2.3.4:443 FINGERPRINT cert=... iat-mode=0). Fix or remove them.", "Check settings");
                    e.Cancel = true; return;
                }
                if (tunnelPass.Text.Length > 0) r.SetTunnelPassword(tunnelPass.Text);
                if (updateToken.Text.Length > 0) r.SetUpdateToken(updateToken.Text);
                if (r.UpdateRepo.Length > 0 && !Updater.IsValidRepo(r.UpdateRepo))
                {
                    MessageBox.Show(this, "Enter the update source as owner/name, for example myname/CSI-BastionBrowser.", "Check settings");
                    e.Cancel = true; return;
                }
                if (r.TunnelEnabled && !r.IsNord && Settings.ParseTunnel(r.TunnelServer).Item1 == null)
                {
                    MessageBox.Show(this, "Enter your tunnel server as a domain name, e.g. tunnel.example.com", "Check settings");
                    e.Cancel = true; return;
                }
                string nordCred = r.TunnelEnabled && r.IsNord ? NordVpn.CheckCredentials(r.TunnelUser, r.GetTunnelPassword()) : null;
                if (nordCred != null && r.TunnelUser.Length > 0 && r.GetTunnelPassword().Length > 0)
                {
                    MessageBox.Show(this, nordCred, "Check settings");
                    e.Cancel = true; return;
                }
                if (r.TunnelEnabled && (r.TunnelUser.Length == 0 || r.GetTunnelPassword().Length == 0))
                {
                    MessageBox.Show(this, r.IsNord ? "NordVPN needs your service credentials (Nord Account > NordVPN > Advanced settings > Set up NordVPN manually)." : "The tunnel needs the user name and password from your server setup.", "Check settings");
                    e.Cancel = true; return;
                }
                if (r.DohProvider.Length > 0 && !Settings.DohProviders.ContainsKey(r.DohProvider) && !r.DohProvider.StartsWith("https://"))
                {
                    MessageBox.Show(this, "The private DNS provider must be one of the list or an https:// address.", "Check settings");
                    e.Cancel = true; return;
                }
                string before = r.Proxy;
                r.Validate();
                if (before.Length > 0 && r.Proxy.Length == 0)
                {
                    MessageBox.Show(this, "The proxy address isn't valid. Use a form like socks5://127.0.0.1:9050", "Check settings");
                    e.Cancel = true; return;
                }
                Result = r;
            }
            base.OnFormClosing(e);
        }

        // ---- layout helpers
        void Heading(string t)
        {
            y += D(8);
            var h = new Label { Text = t, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 12f), ForeColor = Color.FromArgb(37, 87, 214), Location = new Point(D(20), y), AutoSize = true };
            body.Controls.Add(h);
            y += Math.Max(D(32), h.PreferredHeight + D(8));
        }
        void Hint(string t)
        {
            var l = new Label { Text = t, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8.75f), Location = new Point(D(40), y - D(4)), MaximumSize = new Size(D(540), 0), AutoSize = true };
            body.Controls.Add(l); y += l.PreferredHeight + D(4);
        }
        CheckBox Check(string t, string hint)
        {
            var c = new CheckBox { Text = t, Location = new Point(D(24), y), AutoSize = true, MaximumSize = new Size(D(570), 0) };
            body.Controls.Add(c); y += Math.Max(D(28), c.PreferredSize.Height + D(6));
            if (hint.Length > 0) Hint(hint);
            return c;
        }
        ComboBox Combo(string label, string[] items, bool editable = false)
        {
            body.Controls.Add(new Label { Text = label, Location = new Point(D(24), y + D(4)), AutoSize = true });
            var c = new ComboBox { Location = new Point(D(300), y), Width = D(280), DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList };
            c.Items.AddRange(items);
            body.Controls.Add(c); y += Math.Max(D(36), c.Height + D(8));
            return c;
        }
        TextBox TextField(string label, string hint)
        {
            body.Controls.Add(new Label { Text = label, Location = new Point(D(24), y + D(4)), AutoSize = true });
            var t = new TextBox { Location = new Point(D(300), y), Width = D(280) };
            body.Controls.Add(t); y += Math.Max(D(34), t.Height + D(8));
            if (hint.Length > 0) Hint(hint);
            return t;
        }
    }
}
