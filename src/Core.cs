// CSI BastionBrowser - core services: settings, logging, blocklist, URL handling, session.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BastionBrowser
{
    public static class Paths
    {
        // Data folder (settings, profile, logs). CSI_BASTIONBROWSER_DATA overrides it for portable or side-by-side test runs.
        // The default folder name (BastionBrowser) is unchanged since 1.0, so existing settings always carry over.
        // (CSI_BASTION_DATA, the name used by versions 1.1 - 2.0, is still accepted.)
        public static readonly string Root = DataOverride() ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BastionBrowser");
        static string DataOverride()
        {
            foreach (var name in new[] { "CSI_BASTIONBROWSER_DATA", "CSI_BASTION_DATA" })
            {
                var v = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrEmpty(v)) return Path.GetFullPath(v);
            }
            return null;
        }
        public static string Profile { get { return Path.Combine(Root, "Profile"); } }
        public static string Logs { get { return Path.Combine(Root, "Logs"); } }
        public static string SettingsFile { get { return Path.Combine(Root, "settings.json"); } }
        public static string SessionFile { get { return Path.Combine(Root, "session.json"); } }
        public static string HistoryFile { get { return Path.Combine(Root, "history.json"); } }
        public static string BookmarksFile { get { return Path.Combine(Root, "bookmarks.json"); } }
        public static string BlocklistFile { get { return Path.Combine(Root, "blocklist.txt"); } }
        public static string RunningMarker { get { return Path.Combine(Root, "running.lock"); } }

        public static void Ensure()
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Logs);
        }
    }

    // ------------------------------------------------------------------ Version (MAJOR.MINOR.PATCH, set by build.ps1 from the VERSION file)
    public static class AppVersion
    {
        public static readonly Version Value = typeof(AppVersion).Assembly.GetName().Version;
        public static string Text { get { return Value.Major + "." + Value.Minor + "." + Value.Build; } }

        // "major", "minor", "patch" or null (same version / downgrade / unknown) compared with an earlier version.
        public static string UpdateKind(string previous)
        {
            Version p;
            if (string.IsNullOrEmpty(previous) || !Version.TryParse(previous, out p)) return null;
            if (Value.Major != p.Major) return Value.Major > p.Major ? "major" : null;
            if (Value.Minor != p.Minor) return Value.Minor > p.Minor ? "minor" : null;
            return Value.Build > p.Build ? "patch" : null;
        }
    }

    // ------------------------------------------------------------------ JSON helpers
    public static class Json
    {
        public static JavaScriptSerializer Serializer()
        {
            var s = new JavaScriptSerializer();
            s.MaxJsonLength = int.MaxValue;
            return s;
        }

        public static T Load<T>(string path, T fallback) where T : class
        {
            try
            {
                if (!File.Exists(path)) return fallback;
                var obj = Serializer().Deserialize<T>(File.ReadAllText(path, Encoding.UTF8));
                return obj ?? fallback;
            }
            catch (Exception ex)
            {
                // Auto-correct: a corrupt file is quarantined and defaults are used.
                Log.Warn("Corrupt file '" + Path.GetFileName(path) + "' was quarantined and reset: " + ex.Message);
                try { File.Move(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss")); } catch { }
                return fallback;
            }
        }

        public static void Save(string path, object value)
        {
            // Atomic write: write temp file then replace, so a crash never leaves a half-written file.
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Serializer().Serialize(value), Encoding.UTF8);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        public static object Get(object node, params string[] keys)
        {
            foreach (var k in keys)
            {
                var d = node as Dictionary<string, object>;
                if (d == null || !d.TryGetValue(k, out node)) return null;
            }
            return node;
        }

        public static string Str(object node, params string[] keys)
        {
            var v = Get(node, keys);
            return v == null ? null : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    // ------------------------------------------------------------------ Settings
    public class Settings
    {
        public string SearchEngine { get; set; }        // DuckDuckGo, Brave, Startpage, Google, Bing
        public string HomePage { get; set; }
        public string DohMode { get; set; }              // secure, automatic, off
        public string DohProvider { get; set; }          // Cloudflare, Quad9, Google, Mullvad or a custom https URL
        public bool HttpsOnly { get; set; }
        public bool BlockTrackers { get; set; }
        public bool StrictTrackingPrevention { get; set; }
        public bool BlockWebRtcLeaks { get; set; }
        public bool SavePasswords { get; set; }
        public bool ClearDataOnExit { get; set; }
        public bool DisableGpu { get; set; }
        public string Proxy { get; set; }                // e.g. socks5://127.0.0.1:9050 (Tor) - empty = system default
        public bool RestoreSession { get; set; }
        public bool FirstRunDone { get; set; }
        public int GpuCrashCount { get; set; }

        // ---- Encrypted tunnel (HTTPS proxy over TLS to a server you control, e.g. Caddy + forwardproxy / NaiveProxy)
        public bool TunnelEnabled { get; set; }
        public string TunnelServer { get; set; }          // host or host:port (default port 443)
        public string TunnelUser { get; set; }
        public string TunnelPasswordProtected { get; set; } // DPAPI-encrypted (current Windows user only), base64
        public bool TunnelKillSwitch { get; set; }        // block browsing if the tunnel is down (never leak direct)
        // Work-device guard (default OFF): when on, the tunnel and encrypted DNS are disabled on work-managed PCs.
        public bool WorkDeviceGuard { get; set; }
        // Tunnel provider: "own" = your own server (TunnelServer), "nordvpn" = NordVPN's HTTPS proxy servers (port 89).
        public string TunnelProvider { get; set; }
        public string NordCountry { get; set; }            // ISO country code, "" = automatic (NordVPN picks the best)
        public List<string> NordServers { get; set; }      // cached *.proxy.nordvpn.com servers, best first
        public string NordServersCountry { get; set; }     // country the cache was fetched for
        public DateTime NordServersFetched { get; set; }
        // Advanced ad blocking with the bundled uBlock Origin Lite extension (EasyList, EasyPrivacy, uBlock filters...).
        public bool AdvancedAdBlocking { get; set; }
        // New-tab "Your protection" panel: false = collapsed to one status line (default), true = expanded.
        public bool NewTabProtectionOpen { get; set; }
        // Appearance: "system" (follow Windows light/dark, default), "light" or "dark".
        public string Theme { get; set; }
        // Last window position and size: "x,y,width,height,max|normal" (screen pixels).
        public string WindowBounds { get; set; }
        // Updates: GitHub repository "owner/name" (empty = update-source.txt next to the program), optional read-only
        // access token for a private repository (DPAPI-encrypted), automatic daily check (null = on, for older settings).
        public string UpdateRepo { get; set; }
        public string UpdateTokenProtected { get; set; }
        public bool? AutoCheckUpdates { get; set; }
        public DateTime LastUpdateCheck { get; set; }
        public string SkippedVersion { get; set; }
        // "auto" = check GitHub at every start and every few hours, download + verify in the background and install when the
        // browser closes (or on "Restart to update"); "ask" = check and ask before installing; "off" = only Menu > Check for updates.
        public string UpdateMode { get; set; }
        public bool AutoUpdateCheckOn { get { return UpdateMode != "off"; } }
        public bool AutoInstallUpdates { get { return UpdateMode == "auto"; } }

        static readonly byte[] UpdateEntropy = Encoding.UTF8.GetBytes("Bastion.Update.v1");
        public string GetUpdateToken()
        {
            if (string.IsNullOrEmpty(UpdateTokenProtected)) return "";
            try { return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(UpdateTokenProtected), UpdateEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
            catch (Exception ex) { Log.Warn("Update token could not be decrypted (different Windows user?): " + ex.Message); return ""; }
        }
        public void SetUpdateToken(string token)
        {
            UpdateTokenProtected = string.IsNullOrEmpty(token) ? "" : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
                Encoding.UTF8.GetBytes(token.Trim()), UpdateEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
        }
        // Last version that ran, to show "What's new" after a major or minor update.
        public string LastVersion { get; set; }
        // Private windows with Tor (default OFF): the Tor you installed yourself (TorPath, empty = look in the usual places),
        // optional bridge lines for networks that block Tor, and how long to wait for Tor to connect.
        public bool AllowTorWindows { get; set; }
        public string TorPath { get; set; }
        public string TorBridges { get; set; }
        public int TorStartTimeoutSeconds { get; set; }

        public bool IsNord { get { return TunnelProvider == "nordvpn"; } }
        // Runtime only: which cached NordVPN server is in use (moves on when one is unreachable).
        public static int NordIndex;

        // Why protections are held back on this PC, or null. Only applies when the guard is switched on.
        public string GuardReason() { return WorkDeviceGuard ? ManagedDevice.Reason : null; }

        public string GetTunnelPassword()
        {
            if (string.IsNullOrEmpty(TunnelPasswordProtected)) return "";
            try
            {
                var raw = System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(TunnelPasswordProtected),
                    Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(raw);
            }
            catch (Exception ex) { Log.Warn("Tunnel password could not be decrypted (different Windows user?): " + ex.Message); return ""; }
        }

        public void SetTunnelPassword(string password)
        {
            TunnelPasswordProtected = string.IsNullOrEmpty(password) ? "" : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
                Encoding.UTF8.GetBytes(password), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
        }

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Bastion.Tunnel.v1");

        public string TunnelHost
        {
            get
            {
                if (!IsNord) return ParseTunnel(TunnelServer).Item1;
                var list = NordServers;
                return list == null || list.Count == 0 ? null : list[((NordIndex % list.Count) + list.Count) % list.Count];
            }
        }
        public int TunnelPort { get { return IsNord ? NordVpn.ProxyPort : ParseTunnel(TunnelServer).Item2; } }
        // Tunnel runs if configured, unless the work-device guard is on and this is a managed PC.
        // A NordVPN tunnel counts as active even before a server is known, so the kill switch holds instead of leaking.
        public bool TunnelActive { get { return TunnelEnabled && (IsNord || TunnelHost != null) && GuardReason() == null; } }
        public string TunnelLabel { get { return IsNord ? "NordVPN" + (TunnelHost != null ? " (" + TunnelHost + ")" : "") : TunnelHost; } }
        // Runtime only (never saved): null = normal, "block" = kill switch engaged, "direct" = temporary direct fallback.
        public static string TunnelOverride;

        // Accepts "host", "host:port", "https://host[:port]" or "https://user:pass@host" (credentials are stripped).
        public static Tuple<string, int> ParseTunnel(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return Tuple.Create<string, int>(null, 443);
            s = s.Trim();
            if (!s.Contains("://")) s = "https://" + s;
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u) || u.Scheme != "https" || u.Host.Length == 0) return Tuple.Create<string, int>(null, 443);
            return Tuple.Create(u.Host.ToLowerInvariant(), u.IsDefaultPort ? 443 : u.Port);
        }

        public static Settings Defaults()
        {
            return new Settings
            {
                SearchEngine = "DuckDuckGo",
                HomePage = "bastion://newtab",
                DohMode = "secure",
                DohProvider = "Cloudflare",
                HttpsOnly = true,
                BlockTrackers = true,
                StrictTrackingPrevention = true,
                BlockWebRtcLeaks = true,
                SavePasswords = false,
                ClearDataOnExit = false,
                DisableGpu = false,
                Proxy = "",
                RestoreSession = true,
                TunnelEnabled = false,
                TunnelServer = "",
                TunnelUser = "",
                TunnelPasswordProtected = "",
                TunnelKillSwitch = true,
                WorkDeviceGuard = false,
                TunnelProvider = "own",
                NordCountry = "",
                NordServers = new List<string>(),
                NordServersCountry = "",
                AdvancedAdBlocking = true,
                Theme = "system",
                LastVersion = "",
                UpdateRepo = "",
                UpdateTokenProtected = "",
                AutoCheckUpdates = true,
                UpdateMode = "auto",
                SkippedVersion = "",
                AllowTorWindows = false,
                TorPath = "",
                TorBridges = "",
                TorStartTimeoutSeconds = 120,
            };
        }

        public static Settings Current;

        public static Settings Load()
        {
            var s = Json.Load<Settings>(Paths.SettingsFile, null) ?? Defaults();
            // Settings saved by 1.x have no LastVersion: switch on features that are on by default since 2.0.
            if (string.IsNullOrEmpty(s.LastVersion)) s.AdvancedAdBlocking = true;
            s.Validate();
            Current = s;
            return s;
        }

        // Auto-correct impossible or missing values rather than failing.
        public void Validate()
        {
            var d = Defaults();
            if (!SearchEngines.ContainsKey(SearchEngine ?? "")) SearchEngine = d.SearchEngine;
            if (string.IsNullOrWhiteSpace(HomePage)) HomePage = d.HomePage;
            if (DohMode != "secure" && DohMode != "automatic" && DohMode != "off") DohMode = d.DohMode;
            if (string.IsNullOrWhiteSpace(DohProvider)) DohProvider = d.DohProvider;
            if (TunnelServer == null) TunnelServer = "";
            if (TunnelUser == null) TunnelUser = "";
            if (TunnelPasswordProtected == null) TunnelPasswordProtected = "";
            if (TunnelProvider != "own" && TunnelProvider != "nordvpn") TunnelProvider = "own";
            if (NordCountry == null || !Regex.IsMatch(NordCountry, "^([A-Za-z]{2})?$")) NordCountry = "";
            NordCountry = NordCountry.ToUpperInvariant();
            if (NordServersCountry == null) NordServersCountry = "";
            NordServers = (NordServers ?? new List<string>()).Where(NordVpn.IsValidProxyHost).Distinct().Take(NordVpn.MaxServers).ToList();
            if (Theme != "light" && Theme != "dark") Theme = "system";
            if (LastVersion == null) LastVersion = "";
            if (UpdateRepo == null || (UpdateRepo.Length > 0 && !Updater.IsValidRepo(UpdateRepo))) UpdateRepo = "";
            UpdateRepo = UpdateRepo.Trim();
            if (UpdateTokenProtected == null) UpdateTokenProtected = "";
            if (SkippedVersion == null) SkippedVersion = "";
            // Older settings: an unticked "check automatically" box means off; everything else installs automatically.
            if (UpdateMode != "auto" && UpdateMode != "ask" && UpdateMode != "off") UpdateMode = AutoCheckUpdates == false ? "off" : "auto";
            AutoCheckUpdates = UpdateMode != "off";
            TorPath = (TorPath ?? "").Trim().Trim('"');
            if (TorPath.Length > 0 && !TorPath.EndsWith("tor.exe", StringComparison.OrdinalIgnoreCase)) { Log.Warn("Tor path must point to tor.exe; ignored."); TorPath = ""; }
            if (TorBridges == null) TorBridges = "";
            if (TorStartTimeoutSeconds < 30 || TorStartTimeoutSeconds > 600) TorStartTimeoutSeconds = 120;
            if (TunnelEnabled && !IsNord && TunnelHost == null) { Log.Warn("Tunnel server address is invalid; tunnel disabled."); TunnelEnabled = false; }
            if (Proxy == null) Proxy = "";
            Proxy = Proxy.Trim();
            if (Proxy.Length > 0 && !Regex.IsMatch(Proxy, @"^(socks5|socks4|http|https)://[\w\.\-]+:\d+$", RegexOptions.IgnoreCase))
            {
                Log.Warn("Invalid proxy '" + Proxy + "' ignored (expected e.g. socks5://127.0.0.1:9050).");
                Proxy = "";
            }
        }

        public void Save()
        {
            try { Json.Save(Paths.SettingsFile, this); }
            catch (Exception ex) { Log.Error("Could not save settings: " + ex.Message); }
        }

        // DevTools port for automated tests (1024-65535), or 0. Never set in normal use; diagnostics warn while it's on.
        public static int DebugPort
        {
            get
            {
                int p;
                return int.TryParse(Environment.GetEnvironmentVariable("CSI_BASTIONBROWSER_DEBUG_PORT"), out p) && p >= 1024 && p <= 65535 ? p : 0;
            }
        }
        public static readonly Dictionary<string, string> SearchEngines = new Dictionary<string, string>
        {
            { "DuckDuckGo", "https://duckduckgo.com/?q=" },
            { "Brave", "https://search.brave.com/search?q=" },
            { "Startpage", "https://www.startpage.com/do/search?q=" },
            { "Google", "https://www.google.com/search?q=" },
            { "Bing", "https://www.bing.com/search?q=" },
        };

        public static readonly Dictionary<string, string> DohProviders = new Dictionary<string, string>
        {
            { "Cloudflare", "https://chrome.cloudflare-dns.com/dns-query" },
            { "Quad9", "https://dns.quad9.net/dns-query" },
            { "Google", "https://dns.google/dns-query" },
            { "Mullvad", "https://dns.mullvad.net/dns-query" },
        };

        public string DohTemplate()
        {
            string t;
            if (DohProviders.TryGetValue(DohProvider, out t)) return t;
            return DohProvider.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? DohProvider : DohProviders["Cloudflare"];
        }

        // Engine-level hardening switches passed to the Chromium engine.
        // Note: WebView2 ignores Chromium's DoH field-trial switches (verified by smoke test), so encrypted DNS is
        // provided by CSI BastionBrowser's own private DNS relay (Net.cs) on relayPort.
        public string BuildBrowserArguments(bool safeMode, int relayPort)
        {
            var args = new List<string>();
            args.Add("--site-per-process");          // every site in its own sandboxed process (Spectre defence)
            args.Add("--no-pings");                  // no hyperlink-auditing beacons
            if (BlockWebRtcLeaks) args.Add("--force-webrtc-ip-handling-policy=disable_non_proxied_udp");
            if (TunnelActive && (TunnelOverride == "block" || TunnelHost == null))
            {
                // Kill switch: the tunnel is unsafe, down or has no server yet, so all traffic goes to a dead end instead of leaking out directly.
                args.Add("--proxy-server=https://127.0.0.1:9");
                args.Add("--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE localhost , EXCLUDE 127.0.0.1\"");
            }
            else if (TunnelActive && TunnelOverride != "direct")
            {
                // Everything goes inside one TLS connection to your server; site names are resolved there, never locally.
                // Chromium never falls back to a direct connection when a fixed proxy fails, which is the kill switch.
                args.Add("--proxy-server=https://" + TunnelHost + ":" + TunnelPort);
                args.Add("--proxy-bypass-list=\"<-loopback>\"");
                args.Add("--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE " + TunnelHost + " , EXCLUDE localhost , EXCLUDE 127.0.0.1\"");
            }
            else
            {
                string proxy = Proxy.Length > 0 ? Proxy : (relayPort > 0 ? "socks5://127.0.0.1:" + relayPort : null);
                if (proxy != null)
                {
                    args.Add("--proxy-server=" + proxy);
                    if (proxy.StartsWith("socks", StringComparison.OrdinalIgnoreCase))
                        args.Add("--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\""); // no DNS leaks outside the tunnel
                }
            }
            if (safeMode || DisableGpu) args.Add("--disable-gpu");
            // Automated testing only: CSI_BASTIONBROWSER_DEBUG_PORT opens the DevTools port on 127.0.0.1 so a test can drive the pages.
            int dbg = DebugPort;
            if (dbg > 0) args.Add("--remote-debugging-port=" + dbg);
            return string.Join(" ", args);
        }
    }

    // ------------------------------------------------------------------ Logging
    public static class Log
    {
        static readonly object Gate = new object();
        static readonly LinkedList<string> Recent = new LinkedList<string>();

        public static void Info(string m) { Write("INFO ", m); }
        public static void Warn(string m) { Write("WARN ", m); }
        public static void Error(string m) { Write("ERROR", m); }

        static void Write(string level, string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + level + " " + message;
            lock (Gate)
            {
                Recent.AddLast(line);
                while (Recent.Count > 300) Recent.RemoveFirst();
                try
                {
                    Directory.CreateDirectory(Paths.Logs);
                    File.AppendAllText(Path.Combine(Paths.Logs, "csi-bastionbrowser-" + DateTime.Now.ToString("yyyyMMdd") + ".log"),
                                       line + Environment.NewLine, Encoding.UTF8);
                }
                catch { /* logging must never crash the browser */ }
            }
        }

        public static List<string> RecentLines()
        {
            lock (Gate) return Recent.ToList();
        }

        public static void Prune()
        {
            try
            {
                foreach (var f in new DirectoryInfo(Paths.Logs).GetFiles("*.log"))
                    if (f.LastWriteTime < DateTime.Now.AddDays(-14)) f.Delete();
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ Tracker / malware blocklist
    public static class Blocklist
    {
        static HashSet<string> domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static long BlockedCount;

        static readonly string[] BuiltIn =
        {
            "doubleclick.net","googlesyndication.com","googleadservices.com","google-analytics.com","analytics.google.com",
            "adservice.google.com","app-measurement.com","scorecardresearch.com","quantserve.com","adnxs.com","criteo.com",
            "criteo.net","taboola.com","outbrain.com","rubiconproject.com","pubmatic.com","openx.net","casalemedia.com",
            "advertising.com","adsrvr.org","moatads.com","hotjar.com","mouseflow.com","fullstory.com","crazyegg.com",
            "mixpanel.com","amplitude.com","segment.io","branch.io","adjust.com","appsflyer.com","kochava.com","chartbeat.com",
            "newrelic.com","nr-data.net","bat.bing.com","ads.linkedin.com","connect.facebook.net","pixel.facebook.com",
            "an.facebook.com","ads-twitter.com","analytics.twitter.com","static.ads-twitter.com","ads.yahoo.com","yieldmo.com",
            "smartadserver.com","teads.tv","sharethrough.com","bidswitch.net","3lift.com","indexww.com","demdex.net",
            "omtrdc.net","everesttech.net","krxd.net","bluekai.com","exelator.com","agkn.com","tapad.com","rlcdn.com",
            "mathtag.com","adform.net","serving-sys.com","zedo.com","popads.net","propellerads.com","exoclick.com",
            "coinhive.com","coin-hive.com","cryptoloot.pro","2giga.link","webminepool.com"
        };

        public const string Sentinel = "blocktest.bastionbrowser-selftest.invalid"; // used by the self-test to prove the blocker works
        public static int Count { get { return domains.Count; } }

        public static void Load()
        {
            var set = new HashSet<string>(BuiltIn, StringComparer.OrdinalIgnoreCase);
            set.Add(Sentinel);
            try
            {
                if (File.Exists(Paths.BlocklistFile))
                    foreach (var raw in File.ReadLines(Paths.BlocklistFile))
                    {
                        var d = ParseLine(raw);
                        if (d != null) set.Add(d);
                    }
            }
            catch (Exception ex) { Log.Warn("Blocklist file unreadable, using built-in list: " + ex.Message); }
            domains = set;
            Log.Info("Blocklist loaded: " + set.Count + " domains.");
        }

        // Accepts hosts-file lines ("0.0.0.0 ads.example.com") and plain domain lines.
        static string ParseLine(string raw)
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) return null;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var d = parts[parts.Length - 1].ToLowerInvariant();
            if (d == "localhost" || d == "0.0.0.0" || d == "broadcasthost" || d.EndsWith(".localdomain") || !d.Contains(".")) return null;
            return d;
        }

        public static bool IsBlocked(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            var set = domains;
            string h = host;
            while (true)
            {
                if (set.Contains(h)) return true;
                int dot = h.IndexOf('.');
                if (dot < 0 || dot == h.Length - 1) return false;
                h = h.Substring(dot + 1);
                if (h.IndexOf('.') < 0) return false; // never block a bare TLD
            }
        }

        // The list refreshes itself in the background once a week.
        public static bool NeedsUpdate
        {
            get { try { return !File.Exists(Paths.BlocklistFile) || File.GetLastWriteTime(Paths.BlocklistFile) < DateTime.Now.AddDays(-7); } catch { return false; } }
        }

        // Downloads the community-maintained StevenBlack hosts list (GitHub, ads + malware) and adds the whole-domain
        // rules of EasyPrivacy (tracking). If EasyPrivacy can't be fetched, the hosts list alone is used.
        public static string Update()
        {
            const string hostsUrl = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";
            const string easyPrivacyUrl = "https://easylist.to/easylist/easyprivacy.txt";
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)12288 | SecurityProtocolType.Tls12; // TLS 1.3 | 1.2
            using (var wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "CSI-BastionBrowser");
                string text = wc.DownloadString(hostsUrl);
                int n = text.Split('\n').Count(l => ParseLine(l) != null);
                if (n < 1000) throw new InvalidDataException("Downloaded list looks wrong (" + n + " entries); kept the old list.");
                string note = "";
                try
                {
                    wc.Headers["User-Agent"] = "CSI-BastionBrowser";
                    var extra = EasyListDomains(wc.DownloadString(easyPrivacyUrl));
                    if (extra.Count > 100) { text += "\n# EasyPrivacy (whole-domain rules)\n" + string.Join("\n", extra) + "\n"; note = " (StevenBlack hosts + " + extra.Count.ToString("N0") + " EasyPrivacy domains)"; }
                }
                catch (Exception ex) { Log.Warn("EasyPrivacy download failed, using the hosts list only: " + ex.Message); note = " (EasyPrivacy unavailable: hosts list only)"; }
                File.WriteAllText(Paths.BlocklistFile, text, Encoding.UTF8);
                Load();
                return "Blocklist updated: " + Count.ToString("N0") + " domains" + note + ".";
            }
        }

        // Extracts rules that block a whole domain ("||tracker.example^" or "||tracker.example^$third-party") from an
        // Adblock Plus filter list. Rules with paths, other options or exceptions need a full filter engine and are skipped.
        public static List<string> EasyListDomains(string list)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in list.Split('\n'))
            {
                var m = Regex.Match(raw.Trim(), @"^\|\|([a-z0-9][a-z0-9\-\.]*\.[a-z]{2,})\^(\$third-party)?$", RegexOptions.IgnoreCase);
                if (m.Success) result.Add(m.Groups[1].Value.ToLowerInvariant());
            }
            return result.OrderBy(x => x).ToList();
        }
    }

    // ------------------------------------------------------------------ Address bar intelligence
    public static class UrlHelper
    {
        static readonly Dictionary<string, string> TldTypos = new Dictionary<string, string>
        {
            { ".con", ".com" }, { ".cmo", ".com" }, { ".ocm", ".com" }, { ".comm", ".com" }, { ".vom", ".com" },
            { ".ogr", ".org" }, { ".orgg", ".org" }, { ".nte", ".net" }, { ".nett", ".net" }, { ".co,uk", ".co.uk" },
        };

        public static string Normalize(string input, out bool isSearch)
        {
            isSearch = false;
            string s = (input ?? "").Trim();
            if (s.Length == 0) return null;
            if (s.StartsWith("bastion://", StringComparison.OrdinalIgnoreCase)) return s.ToLowerInvariant();
            if (s.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return s;

            // Fix common scheme typos
            s = Regex.Replace(s, @"^(htp|htttp|hhttp|htps|htttps|httpss)(://|:/|//|:)", m =>
                m.Groups[1].Value.Contains("s") ? "https://" : "http://", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^(https?)(//|:/(?!/))", "$1://", RegexOptions.IgnoreCase);

            if (Regex.IsMatch(s, @"^[a-z][a-z0-9+\-.]*://", RegexOptions.IgnoreCase) || s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return s;

            if (!s.Contains(" "))
            {
                string candidate = s;
                if (!candidate.Contains(".") && candidate.Contains(",")) candidate = candidate.Replace(',', '.');
                foreach (var kv in TldTypos)
                {
                    var m = Regex.Match(candidate, Regex.Escape(kv.Key) + @"(?=$|/|:)", RegexOptions.IgnoreCase);
                    if (m.Success) { candidate = candidate.Substring(0, m.Index) + kv.Value + candidate.Substring(m.Index + m.Length); break; }
                }
                string host = candidate.Split('/', '?', '#')[0];
                string hostNoPort = host.Split(':')[0];
                if (hostNoPort.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IsPrivateIp(hostNoPort))
                    return "http://" + candidate;
                if (Regex.IsMatch(hostNoPort, @"^\d{1,3}(\.\d{1,3}){3}$"))
                    return "https://" + candidate;
                if (Regex.IsMatch(hostNoPort, @"^([\p{L}\p{N}\-]+\.)+(\p{L}{2,63}|xn--[a-z0-9\-]+)$", RegexOptions.IgnoreCase))
                    return "https://" + candidate;
            }
            isSearch = true;
            return SearchUrl(s);
        }

        public static string SearchUrl(string q)
        {
            return Settings.SearchEngines[Settings.Current.SearchEngine] + Uri.EscapeDataString(q);
        }

        public static bool IsPrivateIp(string host)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip)) return false;
            if (IPAddress.IsLoopback(ip)) return true;
            var b = ip.GetAddressBytes();
            if (b.Length != 4) return false;
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }

        // Hosts that legitimately use plain HTTP (local machine, LAN, single-label intranet names).
        public static bool IsHttpsExempt(Uri u)
        {
            string h = u.Host;
            return h == "localhost" || IsPrivateIp(h) || !h.Contains(".") || h.EndsWith(".local") || h.EndsWith(".internal")
                   || h.EndsWith(".localhost") || h.EndsWith(".lan") || h.EndsWith(".home.arpa");
        }
    }

    // ------------------------------------------------------------------ History, bookmarks, session
    public class HistoryEntry { public string Url { get; set; } public string Title { get; set; } public DateTime When { get; set; } }
    public class Bookmark { public string Url { get; set; } public string Title { get; set; } }
    public class SessionData { public List<string> Tabs { get; set; } public int Selected { get; set; } }

    public static class Store
    {
        public static List<HistoryEntry> History = new List<HistoryEntry>();
        public static List<Bookmark> Bookmarks = new List<Bookmark>();

        public static void Load()
        {
            History = Json.Load<List<HistoryEntry>>(Paths.HistoryFile, null) ?? new List<HistoryEntry>();
            Bookmarks = Json.Load<List<Bookmark>>(Paths.BookmarksFile, null) ?? new List<Bookmark>();
        }

        public static void AddHistory(string url, string title)
        {
            if (string.IsNullOrEmpty(url) || url.StartsWith("bastion://") || url.StartsWith("about:") || url.StartsWith("data:")) return;
            if (History.Count > 0 && History[History.Count - 1].Url == url) { History[History.Count - 1].Title = title; return; }
            History.Add(new HistoryEntry { Url = url, Title = title, When = DateTime.Now });
            if (History.Count > 5000) History.RemoveRange(0, History.Count - 5000);
        }

        public static void SaveAll()
        {
            try { Json.Save(Paths.HistoryFile, History); Json.Save(Paths.BookmarksFile, Bookmarks); }
            catch (Exception ex) { Log.Warn("Could not save history/bookmarks: " + ex.Message); }
        }
    }
}
