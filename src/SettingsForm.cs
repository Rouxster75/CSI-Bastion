// CSI Bastion - friendly settings dialog with one-click presets.
using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Bastion
{
    public class SettingsForm : Form
    {
        public Settings Result;
        ComboBox search, dohMode, dohProvider;
        TextBox home, proxy;
        CheckBox httpsOnly, trackers, strictTp, webrtc, passwords, clearExit, gpu, restore, tunnelOn, killSwitch;
        TextBox tunnelServer, tunnelUser, tunnelPass;
        CheckBox guard;
        Label guardNote;
        Control[] tunnelControls;

        // With the guard on, a managed PC can't use the tunnel: the controls are locked and the notice explains why.
        void UpdateGuard()
        {
            bool locked = guard.Checked && ManagedDevice.Reason != null;
            if (tunnelControls != null) foreach (var ctl in tunnelControls) ctl.Enabled = !locked;
            if (guardNote != null)
            {
                guardNote.ForeColor = locked ? Color.Firebrick : Color.DarkOrange;
                guardNote.Text = locked
                    ? "\u26D4 Work-device guard is on: " + ManagedDevice.Reason + ". The tunnel and encrypted DNS stay off on this PC."
                    : "\u26A0 This is a work device: " + ManagedDevice.Reason + ". Personal tunnels and encrypted DNS often break workplace IT policy - check your organisation's rules, or turn the work-device guard on.";
            }
        }
        Label tunnelResult;
        Settings original;
        int y = 16;
        Panel body;

        public SettingsForm(Settings s)
        {
            Text = "CSI Bastion settings";
            Font = new Font("Segoe UI", 10f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(660, 760);
            BackColor = Color.White;

            body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(20) };
            Controls.Add(body);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12), BackColor = Color.FromArgb(246, 248, 251) };
            var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Width = 100, Height = 32 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 100, Height = 32 };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
            Controls.Add(buttons);
            AcceptButton = ok; CancelButton = cancel;

            Heading("Quick setup");
            var presets = new FlowLayoutPanel { Location = new Point(20, y), Size = new Size(580, 42) };
            var max = new Button { Text = "Maximum protection", Width = 190, Height = 34 };
            var bal = new Button { Text = "Balanced (best compatibility)", Width = 240, Height = 34 };
            max.Click += delegate { Apply(KeepTunnel(Preset(true))); };
            bal.Click += delegate { Apply(KeepTunnel(Preset(false))); };
            presets.Controls.Add(max); presets.Controls.Add(bal);
            body.Controls.Add(presets); y += 48;

            Heading("Searching");
            search = Combo("Search engine", Settings.SearchEngines.Keys.ToArray());
            home = TextField("Home page", "bastion://newtab shows the CSI Bastion start page");
            restore = Check("Reopen my tabs when CSI Bastion starts", "");

            Heading("Encryption & privacy");
            httpsOnly = Check("HTTPS-Only mode", "Always use encrypted connections, and warn before any unencrypted site.");
            dohMode = Combo("Private DNS (DNS-over-HTTPS)", new[] { "secure", "automatic", "off" });
            Hint("secure = always encrypted (strictest)   automatic = encrypted when the network allows   off = use the network's DNS");
            dohProvider = Combo("Private DNS provider", Settings.DohProviders.Keys.ToArray(), true);
            Hint("Or type your own DoH address, e.g. https://dns.nextdns.io/yourid");
            trackers = Check("Block trackers, malicious ads and crypto-miners", "");
            strictTp = Check("Strict tracking prevention", "Blocks most cross-site tracking. A few sites may need you to sign in again.");
            webrtc = Check("Prevent WebRTC from revealing my real IP address", "");
            passwords = Check("Offer to save passwords", "Off by default. A dedicated password manager is safer.");
            clearExit = Check("Clear cookies, cache and history when I close CSI Bastion", "");

            Heading("Network routing (advanced)");
            proxy = TextField("Proxy / tunnel", "Leave empty for normal use. Tor: socks5://127.0.0.1:9050   VPN or corporate proxy: http://host:port");

            Heading("Encrypted tunnel (your own server)");
            Hint("Sends all browsing through a TLS 1.3 tunnel to a server you run (Caddy + forwardproxy / NaiveProxy). Your local network only sees encrypted traffic to that server. See tools\\tunnel-server\\README.md.");
            string managed = ManagedDevice.Reason;
            guard = Check("Work-device guard", "When on, the tunnel and encrypted DNS are switched off on work-managed PCs (domain, Entra ID or MDM). Off by default.");
            if (managed != null)
            {
                guardNote = new Label { ForeColor = Color.DarkOrange, Location = new Point(24, y), MaximumSize = new Size(560, 0), AutoSize = true,
                    Text = "\u26A0 This is a work device: " + managed + ". Personal tunnels and encrypted DNS often break workplace IT policy - check your organisation's rules, or turn the work-device guard on." };
                body.Controls.Add(guardNote); y += 52;
            }
            tunnelOn = Check("Use my encrypted tunnel", "");
            tunnelServer = TextField("Tunnel server", "Your server's domain name, e.g. tunnel.example.com (port 443 unless you add :port)");
            tunnelUser = TextField("User name", "");
            tunnelPass = TextField("Password", "Stored encrypted for your Windows account only. Leave blank to keep the saved password.");
            tunnelPass.UseSystemPasswordChar = true;
            killSwitch = Check("Kill switch: stop browsing if the tunnel is down", "Recommended. Nothing is ever sent outside the tunnel, even for a moment.");
            var test = new Button { Text = "Test connection", Location = new Point(24, y), Width = 150, Height = 30 };
            tunnelResult = new Label { Location = new Point(184, y + 6), MaximumSize = new Size(400, 0), AutoSize = true };
            test.Click += async delegate
            {
                var p = Settings.ParseTunnel(tunnelServer.Text);
                if (p.Item1 == null) { tunnelResult.ForeColor = Color.Firebrick; tunnelResult.Text = "Enter a valid server name first."; return; }
                string pw = tunnelPass.Text.Length > 0 ? tunnelPass.Text : original.GetTunnelPassword(), user = tunnelUser.Text.Trim();
                test.Enabled = false; tunnelResult.ForeColor = Color.DimGray; tunnelResult.Text = "Testing...";
                var st = await System.Threading.Tasks.Task.Run(() => TunnelMonitor.Probe(p.Item1, p.Item2, user, pw));
                test.Enabled = true;
                tunnelResult.ForeColor = st.Ok ? Color.SeaGreen : Color.Firebrick;
                tunnelResult.Text = (st.Ok ? "\u2714 Works: " : "\u2716 ") + st.Detail;
            };
            body.Controls.Add(test); body.Controls.Add(tunnelResult); y += 44;
            tunnelControls = new Control[] { tunnelOn, tunnelServer, tunnelUser, tunnelPass, killSwitch, test };
            guard.CheckedChanged += delegate { UpdateGuard(); };

            Heading("Stability");
            gpu = Check("Turn off graphics acceleration", "Use only if pages flicker or crash. CSI Bastion turns this on by itself if needed.");

            Apply(s);
        }

        Settings KeepTunnel(Settings p)
        {
            p.TunnelEnabled = tunnelOn.Checked; p.TunnelServer = tunnelServer.Text; p.TunnelUser = tunnelUser.Text;
            p.TunnelPasswordProtected = original.TunnelPasswordProtected; p.TunnelKillSwitch = killSwitch.Checked;
            p.WorkDeviceGuard = guard.Checked;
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
            search.SelectedItem = s.SearchEngine;
            home.Text = s.HomePage;
            restore.Checked = s.RestoreSession;
            httpsOnly.Checked = s.HttpsOnly;
            dohMode.SelectedItem = s.DohMode;
            dohProvider.Text = s.DohProvider;
            trackers.Checked = s.BlockTrackers;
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
                    WorkDeviceGuard = guard.Checked
                };
                if (tunnelPass.Text.Length > 0) r.SetTunnelPassword(tunnelPass.Text);
                if (r.TunnelEnabled && Settings.ParseTunnel(r.TunnelServer).Item1 == null)
                {
                    MessageBox.Show(this, "Enter your tunnel server as a domain name, e.g. tunnel.example.com", "Check settings");
                    e.Cancel = true; return;
                }
                if (r.TunnelEnabled && (r.TunnelUser.Length == 0 || r.GetTunnelPassword().Length == 0))
                {
                    MessageBox.Show(this, "The tunnel needs the user name and password from your server setup.", "Check settings");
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
            y += 8;
            body.Controls.Add(new Label { Text = t, Font = new Font("Segoe UI Semibold", 12f), ForeColor = Color.FromArgb(37, 87, 214), Location = new Point(20, y), AutoSize = true });
            y += 32;
        }
        void Hint(string t)
        {
            var l = new Label { Text = t, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8.75f), Location = new Point(40, y - 4), MaximumSize = new Size(540, 0), AutoSize = true };
            body.Controls.Add(l); y += l.PreferredHeight + 4;
        }
        CheckBox Check(string t, string hint)
        {
            var c = new CheckBox { Text = t, Location = new Point(24, y), AutoSize = true };
            body.Controls.Add(c); y += 28;
            if (hint.Length > 0) Hint(hint);
            return c;
        }
        ComboBox Combo(string label, string[] items, bool editable = false)
        {
            body.Controls.Add(new Label { Text = label, Location = new Point(24, y + 4), AutoSize = true });
            var c = new ComboBox { Location = new Point(300, y), Width = 280, DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList };
            c.Items.AddRange(items);
            body.Controls.Add(c); y += 36;
            return c;
        }
        TextBox TextField(string label, string hint)
        {
            body.Controls.Add(new Label { Text = label, Location = new Point(24, y + 4), AutoSize = true });
            var t = new TextBox { Location = new Point(300, y), Width = 280 };
            body.Controls.Add(t); y += 34;
            if (hint.Length > 0) Hint(hint);
            return t;
        }
    }
}
