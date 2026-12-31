// CSI BastionBrowser - one browser tab: a hardened Chromium (WebView2) instance with its own policies.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace BastionBrowser
{
    // TLS facts for the page, read straight from the engine (Chrome DevTools Protocol securityDetails).
    public class SecurityInfo
    {
        public string Url, Protocol, KeyExchangeGroup, Cipher, Subject, Issuer, CtCompliance;
        public bool Ech;
        public DateTime ValidTo;
        public bool IsHttps { get { return Protocol != null; } }
        public bool PostQuantum { get { return KeyExchangeGroup != null && KeyExchangeGroup.IndexOf("MLKEM", StringComparison.OrdinalIgnoreCase) >= 0; } }

        static readonly string[] Interceptors = { "zscaler", "netskope", "fortinet", "fortigate", "palo alto", "blue coat", "bluecoat",
            "symantec web", "cisco umbrella", "mcafee web gateway", "forcepoint", "sophos", "check point", "checkpoint", "kaspersky",
            "avast", "avg ", "eset", "bitdefender", "websense", "barracuda", "untangle", "smoothwall", "lightspeed" };

        public string InterceptedBy
        {
            get
            {
                if (Issuer == null) return null;
                var i = Issuer.ToLowerInvariant();
                foreach (var n in Interceptors) if (i.Contains(n)) return Issuer;
                // Every publicly-trusted certificate must be logged in Certificate Transparency. Certificates minted on the fly
                // by an inspecting proxy chain to a locally-installed root and are never CT-compliant.
                Uri u;
                bool publicHost = Uri.TryCreate(Url, UriKind.Absolute, out u) && !UrlHelper.IsHttpsExempt(u);
                if (publicHost && !string.IsNullOrEmpty(CtCompliance) && CtCompliance != "compliant") return Issuer + " (not in public Certificate Transparency logs)";
                return null;
            }
        }

        // Plain-English level used by the padlock badge.
        public string Level
        {
            get
            {
                if (!IsHttps) return "insecure";
                if (InterceptedBy != null) return "inspected";
                if (PostQuantum && Protocol == "TLS 1.3") return "quantum";
                return "secure";
            }
        }
    }

    public class BrowserTab : IDisposable
    {
        static int nextId;
        public readonly int Id = ++nextId;
        public readonly Panel Host;
        public readonly bool IsPrivate;
        public CoreWebView2Controller Controller;
        public CoreWebView2 Core;
        public bool NoHistory;   // hidden test tabs never add to your history
        public string Title = "New tab";
        public string DisplayUrl = "";
        public Image Favicon;
        public SecurityInfo Security;
        public bool IsLoading;
        public bool LastLoadFailedNetwork;
        public string PendingUrl;                  // used for recovery if the engine dies before the page loads

        // Internal-page (bastion://) state. The token prevents web pages from sending commands to the browser.
        public static readonly string MessageToken = Guid.NewGuid().ToString("N");
        bool pendingInternal;
        // Built-in pages are shown with NavigateToString (a data: URI). Remember which data: URIs are ours, so that Back/Forward
        // to one of them is still recognised as a built-in page (address bar, title, and its buttons keep working).
        readonly Dictionary<string, string[]> internalPages = new Dictionary<string, string[]>();
        public bool IsInternal;

        readonly Dictionary<string, SecurityInfo> docSecurity = new Dictionary<string, SecurityInfo>();
        readonly HashSet<ulong> suppressedNavs = new HashSet<ulong>();
        readonly Dictionary<ulong, string> navUris = new Dictionary<ulong, string>();
        readonly HashSet<string> insecureAllowed;   // hosts the user explicitly allowed over HTTP (per tab group)
        string upgradeHttpsUrl, upgradeOriginalUrl; ulong upgradeNavId;
        string typedHost, typedText; int typoStage;
        int retryCount, unresponsiveCount, rendererCrashes, navGeneration;
        ulong currentNavId;   // the navigation the user is waiting for; older ones that finish late are ignored
        string certBlocked, certBlockedUrl;
        DateTime lastRendererCrash = DateTime.MinValue;

        public event Action<BrowserTab> StateChanged;
        public event Action<BrowserTab, string> InternalMessage;
        public event Action<BrowserTab, string> StatusText;
        public event Action<BrowserTab> CloseRequested;
        public event Action<BrowserTab, CoreWebView2ProcessFailedEventArgs> EngineFailed;
        public event Action<BrowserTab, string> DnsFailure;               // host the browser could not resolve
        public event Action<BrowserTab, CoreWebView2NewWindowRequestedEventArgs> NewWindow;
        public event Action<BrowserTab, bool, CoreWebView2WebErrorStatus, string> PageSettled; // ok, status, uri of the navigation

        public BrowserTab(Control parent, bool isPrivate, HashSet<string> insecureAllowed)
        {
            IsPrivate = isPrivate;
            this.insecureAllowed = insecureAllowed;
            Host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.P.Page, Visible = false };
            parent.Controls.Add(Host);
            Host.Resize += delegate { if (Controller != null) Controller.Bounds = Host.ClientRectangle; };
            Host.VisibleChanged += delegate { if (Controller != null) Controller.IsVisible = Host.Visible; };
        }

        public async Task InitAsync(CoreWebView2Environment env)
        {
            var opts = env.CreateCoreWebView2ControllerOptions();
            opts.ProfileName = IsPrivate ? "Private" : "Default";
            opts.IsInPrivateModeEnabled = IsPrivate;
            Controller = await env.CreateCoreWebView2ControllerAsync(Host.Handle, opts);
            Controller.Bounds = Host.ClientRectangle;
            Controller.IsVisible = Host.Visible;
            Core = Controller.CoreWebView2;
            ApplyHardening();
            ApplyTheme();
            Wire();
            // The ad-blocking extension is ready before the first page loads, so nothing slips through.
            // (A Tor window runs without extensions: fewer things that make it stand out, nothing installed in its profile.)
            if (!MainForm.TorMode) await AdBlock.EnsureAsync(Core, opts.ProfileName + (IsPrivate ? "/inprivate" : ""));
        }

        // Light/dark: what pages see as prefers-color-scheme, and the background shown before a page paints.
        public void ApplyTheme()
        {
            Host.BackColor = Theme.P.Page;
            if (Controller == null || Core == null) return;
            try
            {
                Controller.DefaultBackgroundColor = Theme.P.Page;
                Core.Profile.PreferredColorScheme = Theme.WebScheme;
            }
            catch (Exception ex) { Log.Warn("Theme could not be applied to the page: " + ex.Message); }
        }

        void ApplyHardening()
        {
            var st = Core.Settings;
            st.AreHostObjectsAllowed = false;             // no native objects exposed to web content
            st.IsWebMessageEnabled = true;                 // only used by internal pages, verified with a token
            st.IsStatusBarEnabled = false;                 // we draw our own status bar
            st.IsPasswordAutosaveEnabled = Settings.Current.SavePasswords && !IsPrivate;
            st.IsGeneralAutofillEnabled = !IsPrivate;
            // Microsoft Defender SmartScreen phishing/malware checks - not in a Tor window, where they would tell Microsoft
            // which addresses are visited (tracker and certificate protection still apply there).
            st.IsReputationCheckingRequired = !MainForm.TorMode;
            st.AreDevToolsEnabled = true;
            st.AreBrowserAcceleratorKeysEnabled = true;   // Ctrl+F, Ctrl+P, zoom, etc. behave like a normal browser
            var profile = Core.Profile;
            profile.PreferredTrackingPreventionLevel = Settings.Current.StrictTrackingPrevention
                ? CoreWebView2TrackingPreventionLevel.Strict : CoreWebView2TrackingPreventionLevel.Balanced;
            if (Settings.Current.BlockTrackers)
                Core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            if (Settings.Current.BlockWebRtcLeaks)
            {
                // Belt and braces with the engine flag: force WebRTC to use relays only, so no local/public IP is ever exposed.
                var unused = Core.AddScriptToExecuteOnDocumentCreatedAsync(
                    "(function(){var O=window.RTCPeerConnection;if(!O)return;var P=function(c,x){c=Object.assign({},c||{});c.iceTransportPolicy='relay';return new O(c,x)};" +
                    "P.prototype=O.prototype;Object.setPrototypeOf(P,O);try{Object.defineProperty(window,'RTCPeerConnection',{value:P,writable:false,configurable:false});" +
                    "Object.defineProperty(window,'webkitRTCPeerConnection',{value:P,writable:false,configurable:false});}catch(e){}})();");
            }
        }

        void Wire()
        {
            Core.NavigationStarting += OnNavigationStarting;
            Core.NavigationCompleted += OnNavigationCompleted;
            Core.SourceChanged += delegate { if (!IsInternal) DisplayUrl = Core.Source; Raise(); };
            Core.HistoryChanged += delegate { Raise(); };
            Core.DocumentTitleChanged += delegate
            {
                if (!IsInternal) Title = string.IsNullOrWhiteSpace(Core.DocumentTitle) ? DisplayUrl : Core.DocumentTitle;
                Raise();
            };
            Core.FaviconChanged += async delegate
            {
                try
                {
                    if (string.IsNullOrEmpty(Core.FaviconUri)) { Favicon = null; Raise(); return; }
                    var stream = await Core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                    Favicon = stream == null ? null : new Bitmap(Image.FromStream(stream), 16, 16);
                    Raise();
                }
                catch { Favicon = null; }
            };
            Core.StatusBarTextChanged += delegate { if (StatusText != null) StatusText(this, Core.StatusBarText); };
            Core.WindowCloseRequested += delegate { if (CloseRequested != null) CloseRequested(this); };
            Core.NewWindowRequested += (s, e) => { if (NewWindow != null) NewWindow(this, e); };
            Core.ProcessFailed += OnProcessFailed;
            Core.ServerCertificateErrorDetected += (s, e) =>
            {
                // Stricter than Chrome: invalid certificates can never be clicked through.
                e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
                certBlocked = e.ErrorStatus.ToString();
                certBlockedUrl = e.RequestUri;
                Log.Warn("Blocked invalid certificate (" + e.ErrorStatus + ") for " + e.RequestUri);
            };
            Core.WebResourceRequested += OnWebResourceRequested;
            Core.WebMessageReceived += (s, e) =>
            {
                string msg;
                try { msg = e.TryGetWebMessageAsString(); } catch { return; }
                if (!IsInternal || msg == null || !msg.StartsWith(MessageToken + "|")) return; // ignore anything not from our pages
                if (InternalMessage != null) InternalMessage(this, msg.Substring(MessageToken.Length + 1));
            };
            Core.BasicAuthenticationRequested += OnAuthRequested;
            Core.DownloadStarting += (s, e) => Log.Info("Download started: " + e.DownloadOperation.Uri + " -> " + e.ResultFilePath);
            Core.PermissionRequested += (s, e) => Log.Info("Site asked for permission " + e.PermissionKind + ": " + e.Uri);
            WireTlsInspector();
        }

        // ------------------------------------------------------------------ TLS inspection via DevTools Protocol
        async void WireTlsInspector()
        {
            try
            {
                var receiver = Core.GetDevToolsProtocolEventReceiver("Network.responseReceived");
                receiver.DevToolsProtocolEventReceived += (s, e) =>
                {
                    string json = e.ParameterObjectAsJson;
                    if (json == null || json.IndexOf("\"type\":\"Document\"", StringComparison.Ordinal) < 0) return; // cheap filter
                    try
                    {
                        var root = Json.Serializer().DeserializeObject(json);
                        string url = Json.Str(root, "response", "url");
                        var sd = Json.Get(root, "response", "securityDetails");
                        var info = new SecurityInfo { Url = url };
                        if (sd != null)
                        {
                            info.Protocol = Json.Str(sd, "protocol");
                            info.KeyExchangeGroup = Json.Str(sd, "keyExchangeGroup");
                            info.Cipher = Json.Str(sd, "cipher");
                            info.Subject = Json.Str(sd, "subjectName");
                            info.Issuer = Json.Str(sd, "issuer");
                            info.CtCompliance = Json.Str(sd, "certificateTransparencyCompliance");
                            info.Ech = string.Equals(Json.Str(sd, "encryptedClientHello"), "True", StringComparison.OrdinalIgnoreCase);
                            var vt = Json.Get(sd, "validTo");
                            if (vt != null) info.ValidTo = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Convert.ToDouble(vt)).ToLocalTime();
                        }
                        if (url != null)
                        {
                            if (docSecurity.Count > 40) docSecurity.Clear();
                            docSecurity[url] = info;
                        }
                    }
                    catch (Exception ex) { Log.Warn("TLS inspector parse error: " + ex.Message); }
                };
                await Core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            }
            catch (Exception ex) { Log.Warn("TLS inspector unavailable: " + ex.Message); }
        }

        // ------------------------------------------------------------------ Tunnel sign-in
        // WebView2 reports the proxy server's own address for proxy challenges, so the tunnel password is only ever given to
        // the configured tunnel server - never to a website that asks for a login - and only while its certificate is trusted.
        int tunnelAuthAttempts; DateTime tunnelAuthWindow = DateTime.MinValue;
        public static event Action TunnelAuthRejected;

        void OnAuthRequested(object sender, CoreWebView2BasicAuthenticationRequestedEventArgs e)
        {
            var s = Settings.Current;
            if (!s.TunnelActive || Settings.TunnelOverride != null) return;     // websites: the normal sign-in dialog appears
            string raw = e.Uri ?? "";
            Uri u;
            if (!Uri.TryCreate(raw.Contains("://") ? raw : "https://" + raw, UriKind.Absolute, out u)) return;
            if (!string.Equals(u.Host, s.TunnelHost, StringComparison.OrdinalIgnoreCase) || (u.Port != s.TunnelPort && !(u.IsDefaultPort && s.TunnelPort == 443))) return;
            if (TunnelMonitor.Last != null && !TunnelMonitor.Last.Trusted)
            {
                e.Cancel = true;
                Log.Warn("Tunnel password withheld: server certificate not trusted (" + TunnelMonitor.Last.State + ").");
                return;
            }
            if ((DateTime.Now - tunnelAuthWindow).TotalSeconds > 30) { tunnelAuthWindow = DateTime.Now; tunnelAuthAttempts = 0; }
            if (++tunnelAuthAttempts > 2)
            {
                e.Cancel = true;   // stop a wrong password from looping forever
                Log.Warn("Tunnel server rejected the saved credentials.");
                if (TunnelAuthRejected != null) TunnelAuthRejected();
                return;
            }
            e.Response.UserName = s.TunnelUser;
            e.Response.Password = s.GetTunnelPassword();
        }

        // ------------------------------------------------------------------ Tracker blocking
        void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (e.ResourceContext == CoreWebView2WebResourceContext.Document) return; // never block the page the user asked for
            Uri u;
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out u)) return;
            if (Blocklist.IsBlocked(u.Host))
            {
                e.Response = Core.Environment.CreateWebResourceResponse(null, 403, "Blocked by CSI BastionBrowser", "");
                System.Threading.Interlocked.Increment(ref Blocklist.BlockedCount);
                BlockedOnPage++;
            }
        }
        public int BlockedOnPage;

        // ------------------------------------------------------------------ Navigation policy
        public void Navigate(string url, bool userTyped = false, string typed = null)
        {
            if (Core == null) { PendingUrl = url; return; }
            if (userTyped)
            {
                Uri u;
                typedHost = Uri.TryCreate(url, UriKind.Absolute, out u) ? u.Host : null;
                typedText = typed;
                typoStage = 0;
            }
            retryCount = 0;
            PendingUrl = url;
            currentNavId = 0;   // whatever was loading is now replaced: its late "aborted" result must not be acted on
            try { Core.Navigate(url); }
            catch (ArgumentException) { Log.Warn("Invalid URL rejected: " + url); ShowFriendlyError(url, "That address isn't valid."); }
        }

        // Back / Forward / Reload through the tab, so the load they replace is marked as superseded.
        public void GoBack() { if (Core != null && Core.CanGoBack) { currentNavId = 0; retryCount = 0; Core.GoBack(); } }
        public void GoForward() { if (Core != null && Core.CanGoForward) { currentNavId = 0; retryCount = 0; Core.GoForward(); } }
        public void Reload() { if (Core != null) { currentNavId = 0; Core.Reload(); } }
        public void Stop() { if (Core != null) { currentNavId = 0; IsLoading = false; Core.Stop(); Raise(); } }   // stopped on purpose: not a failure to retry

        public string InternalRoute;   // what to reopen after a restart (e.g. bastion://newtab)
        public string RestoreUrl
        {
            get
            {
                if (IsInternal || pendingInternal) return string.IsNullOrEmpty(InternalRoute) ? "bastion://newtab" : InternalRoute;
                return PendingUrl ?? DisplayUrl;
            }
        }

        public void ShowInternal(string displayUrl, string title, string html, string route = null)
        {
            InternalRoute = route ?? displayUrl;
            pendingInternal = true;
            DisplayUrl = displayUrl;
            Title = title;
            PendingUrl = displayUrl;
            currentNavId = 0;
            Core.NavigateToString(html);
            Raise();
        }

        void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            currentNavId = e.NavigationId;
            bool isData = e.Uri != null && e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
            string[] known;
            if (pendingInternal && isData)
            {
                // The page ShowInternal asked for. Only a data: navigation can be it: anything else that starts in
                // between (a retry, a redirect, a typed address) must not take over the built-in page's privileges.
                pendingInternal = false; IsInternal = true;
                if (internalPages.Count > 40) internalPages.Clear();
                internalPages[e.Uri] = new[] { DisplayUrl, Title, InternalRoute };
            }
            else if (isData && internalPages.TryGetValue(e.Uri, out known))
            {
                IsInternal = true;   // Back/Forward to one of our pages
                DisplayUrl = known[0]; Title = known[1]; InternalRoute = known[2];
            }
            else
            {
                IsInternal = false;
                if (!isData) pendingInternal = false;   // a newer navigation replaced the pending built-in page
            }
            IsLoading = true;
            BlockedOnPage = 0;
            if (!e.IsRedirected) { certBlocked = null; navGeneration++; }
            if (navUris.Count > 50) navUris.Clear();
            navUris[e.NavigationId] = e.Uri;
            Uri u;
            if (!IsInternal && Settings.Current.HttpsOnly && Uri.TryCreate(e.Uri, UriKind.Absolute, out u) && u.Scheme == "http"
                && !UrlHelper.IsHttpsExempt(u) && !insecureAllowed.Contains(u.Host))
            {
                // HTTPS-Only: silently upgrade, show a warning only if the site has no HTTPS at all.
                e.Cancel = true;
                suppressedNavs.Add(e.NavigationId);
                var b = new UriBuilder(u) { Scheme = "https", Port = u.IsDefaultPort ? -1 : u.Port };
                upgradeOriginalUrl = e.Uri;
                upgradeHttpsUrl = b.Uri.AbsoluteUri;
                Log.Info("HTTPS-Only upgrade: " + e.Uri);
                var target = upgradeHttpsUrl;
                Host.BeginInvoke((Action)(() => Core.Navigate(target)));
                return;
            }
            if (upgradeHttpsUrl != null && e.Uri == upgradeHttpsUrl) upgradeNavId = e.NavigationId;
            if (!IsInternal) DisplayUrl = e.Uri;
            Raise();
        }

        void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (suppressedNavs.Remove(e.NavigationId)) return;
            string navUri; navUris.TryGetValue(e.NavigationId, out navUri); navUris.Remove(e.NavigationId);
            if (e.NavigationId != currentNavId)
            {
                // A newer navigation replaced this one (e.g. Go pressed on the start page). Its "aborted" result is not a
                // connection problem: retrying it would reload the old page over the one the user just asked for.
                if (!e.IsSuccess) Log.Info("Superseded navigation ignored (" + e.WebErrorStatus + "): " + (navUri ?? "?"));
                return;
            }
            IsLoading = false;
            bool wasUpgrade = upgradeNavId != 0 && e.NavigationId == upgradeNavId;
            if (wasUpgrade) upgradeNavId = 0;

            if (e.IsSuccess)
            {
                LastLoadFailedNetwork = false;
                retryCount = 0;
                PendingUrl = null;
                if (IsInternal) Security = null;
                else
                {
                    SecurityInfo info;
                    string src = Core.Source;
                    if (docSecurity.TryGetValue(src, out info)) { Security = info; LogTls(info); }
                    else if (src.StartsWith("https:"))
                    {
                        Security = null; // TLS details can arrive a moment after the page; look again shortly
                        var t = new Timer { Interval = 600 };
                        t.Tick += delegate
                        {
                            t.Stop(); t.Dispose();
                            SecurityInfo late;
                            if (Core != null && Core.Source == src && docSecurity.TryGetValue(src, out late)) { Security = late; LogTls(late); Raise(); }
                        };
                        t.Start();
                    }
                    else Security = new SecurityInfo { Url = src };
                    if (!IsPrivate && !NoHistory) Store.AddHistory(Core.Source, Core.DocumentTitle);
                }
                if (wasUpgrade) upgradeHttpsUrl = upgradeOriginalUrl = null;
            }
            else
            {
                var st = e.WebErrorStatus;
                Log.Warn("Navigation failed (" + st + "): " + (navUri ?? Core.Source) + (IsInternal ? " [built-in page]" : ""));
                if (certBlocked != null)
                {
                    // Never retried: the site's identity could not be verified.
                    string reason = certBlocked, url = certBlockedUrl;
                    certBlocked = null;
                    ShowInternal(url, "Connection blocked", Pages.CertificateBlocked(url, reason));
                    if (PageSettled != null) PageSettled(this, false, st, navUri);
                    Raise();
                    return;
                }
                if (wasUpgrade && st != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    ShowHttpsUnavailable(upgradeOriginalUrl);
                }
                else if (st == CoreWebView2WebErrorStatus.HostNameNotResolved)
                {
                    HandleDnsFailure();
                }
                else if (IsTransient(st) && retryCount < 3 && !IsInternal && navUri != null && (navUri.StartsWith("https:") || navUri.StartsWith("http:")))
                {
                    // Self-healing: retry with exponential backoff (1s, 2s, 4s).
                    LastLoadFailedNetwork = true;
                    int delay = 1000 << retryCount;
                    retryCount++;
                    Log.Info("Auto-retry " + retryCount + "/3 in " + delay + " ms");
                    if (StatusText != null) StatusText(this, "Connection problem - retrying automatically (" + retryCount + "/3)...");
                    var t = new Timer { Interval = delay };
                    int gen = navGeneration;
                    string again = navUri;
                    // Only retry if the user hasn't navigated somewhere else in the meantime; retry the address that failed.
                    t.Tick += delegate { t.Stop(); t.Dispose(); if (Core != null && gen == navGeneration && !IsLoading) { try { Core.Navigate(again); } catch (ArgumentException) { } } };
                    t.Start();
                }
                else if (IsTransient(st))
                {
                    LastLoadFailedNetwork = true; // MainForm reloads automatically when the network returns
                }
            }
            if (PageSettled != null) PageSettled(this, e.IsSuccess, e.WebErrorStatus, navUri);
            Raise();
        }

        static void LogTls(SecurityInfo s)
        {
            if (s == null || !s.IsHttps) return;
            Uri u; string host = Uri.TryCreate(s.Url, UriKind.Absolute, out u) ? u.Host : s.Url;
            Log.Info("TLS " + host + ": " + s.Protocol + ", " + s.KeyExchangeGroup + ", " + s.Cipher + ", issuer=" + s.Issuer + ", CT=" + s.CtCompliance + ", level=" + s.Level);
        }

        static bool IsTransient(CoreWebView2WebErrorStatus s)
        {
            return s == CoreWebView2WebErrorStatus.ConnectionAborted || s == CoreWebView2WebErrorStatus.ConnectionReset
                || s == CoreWebView2WebErrorStatus.Disconnected || s == CoreWebView2WebErrorStatus.CannotConnect
                || s == CoreWebView2WebErrorStatus.Timeout || s == CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse;
        }

        // Auto-correct for addresses that don't exist: try "www.", then fall back to a search.
        async void HandleDnsFailure()
        {
            Uri cur;
            Uri.TryCreate(PendingUrl ?? Core.Source, UriKind.Absolute, out cur);
            string host = cur != null ? cur.Host : null;
            bool osResolves = false;
            if (host != null)
            {
                try { osResolves = (await Task.Run(() => Dns.GetHostAddresses(host))).Length > 0; } catch { }
            }
            if (osResolves)
            {
                // The system can resolve it but the browser can't: secure DNS is being blocked on this network.
                if (DnsFailure != null) DnsFailure(this, host);
                return;
            }
            if (typedHost != null && host == typedHost && typoStage == 0 && !host.StartsWith("www."))
            {
                typoStage = 1;
                var b = new UriBuilder(cur) { Host = "www." + host };
                typedHost = b.Host;
                Log.Info("Auto-correct: trying " + b.Uri.AbsoluteUri);
                Core.Navigate(b.Uri.AbsoluteUri);
            }
            else if (typedHost != null && host == typedHost && typedText != null)
            {
                typedHost = null;
                Log.Info("Auto-correct: '" + typedText + "' does not exist, searching instead.");
                if (StatusText != null) StatusText(this, "That site doesn't exist - showing search results instead.");
                Core.Navigate(UrlHelper.SearchUrl(typedText));
            }
        }

        void ShowHttpsUnavailable(string httpUrl)
        {
            Uri u = new Uri(httpUrl);
            ShowInternal(httpUrl, "Not secure", Pages.HttpsUnavailable(u.Host, httpUrl));
        }

        void ShowFriendlyError(string url, string message)
        {
            ShowInternal(url, "Error", Pages.Message("Can't open this page", message));
        }

        public void AllowInsecureAndGo(string httpUrl)
        {
            insecureAllowed.Add(new Uri(httpUrl).Host);
            Log.Warn("User allowed insecure HTTP for " + new Uri(httpUrl).Host + " (this session only).");
            Core.Navigate(httpUrl);
        }

        // ------------------------------------------------------------------ Self-healing for engine failures
        void OnProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            Log.Error("Engine process failure: " + e.ProcessFailedKind + " reason=" + e.Reason + " exit=" + e.ExitCode);
            switch (e.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                    unresponsiveCount++;
                    if (unresponsiveCount >= 3) // ~15 seconds of hang
                    {
                        unresponsiveCount = 0;
                        Log.Warn("Page hung - reloading automatically.");
                        if (StatusText != null) StatusText(this, "The page stopped responding and was reloaded.");
                        try { Core.Reload(); } catch { }
                    }
                    return;
                case CoreWebView2ProcessFailedKind.RenderProcessExited:
                case CoreWebView2ProcessFailedKind.FrameRenderProcessExited:
                    if ((DateTime.Now - lastRendererCrash).TotalSeconds > 60) rendererCrashes = 0;
                    lastRendererCrash = DateTime.Now;
                    rendererCrashes++;
                    if (rendererCrashes <= 3)
                    {
                        Log.Warn("Page crashed - reloading automatically (" + rendererCrashes + "/3).");
                        if (StatusText != null) StatusText(this, "The page crashed and was restored automatically.");
                        try { Core.Reload(); } catch { }
                    }
                    else
                    {
                        ShowInternal(DisplayUrl, "Page crashed", Pages.Message("This page keeps crashing",
                            "CSI BastionBrowser restored it 3 times. It may be broken or using too much memory. Press Reload to try again."));
                    }
                    return;
            }
            if (EngineFailed != null) EngineFailed(this, e); // browser/GPU failures are handled by the window
        }

        public void ResetUnresponsive() { unresponsiveCount = 0; }

        void Raise() { if (StateChanged != null) StateChanged(this); }

        public void Dispose()
        {
            try { if (Controller != null) Controller.Close(); } catch { }
            Controller = null; Core = null;
            try { Host.Parent.Controls.Remove(Host); Host.Dispose(); } catch { }
        }
    }
}
