// CSI BastionBrowser - encrypted tunnel support: managed-device guard and tunnel health monitor.
// The tunnel itself is Chromium's native HTTPS proxy (TLS 1.3 to a server you control, e.g. Caddy + forwardproxy).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32;

namespace BastionBrowser
{
    // Work devices are managed by an organisation whose IT policy normally forbids personal tunnels/VPNs.
    // CSI BastionBrowser refuses to run its tunnel on them, by design.
    public static class ManagedDevice
    {
        static string reason; static bool checkedOnce;

        public static string Reason
        {
            get
            {
                if (checkedOnce) return reason;
                checkedOnce = true;
                try
                {
                    if (!string.Equals(Environment.UserDomainName, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                        reason = "this PC is joined to the '" + Environment.UserDomainName + "' work domain";
                    else
                    {
                        using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CloudDomainJoin\JoinInfo"))
                            if (k != null && k.SubKeyCount > 0) reason = "this PC is joined to a work organisation (Microsoft Entra ID)";
                    }
                    if (reason == null)
                        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments"))
                            if (k != null && k.GetSubKeyNames().Any(n => { using (var s = k.OpenSubKey(n)) return s != null && s.GetValue("UPN") != null; }))
                                reason = "this PC is enrolled in an organisation's device management";
                }
                catch (Exception ex) { Log.Warn("Managed-device check failed: " + ex.Message); }
                if (reason != null) Log.Info("Managed device detected: " + reason + " - encrypted tunnel disabled.");
                return reason;
            }
        }
    }

    // NordVPN as a tunnel provider. NordVPN's browser extensions use encrypted HTTPS proxies (HTTP CONNECT inside TLS) on
    // port 89 at *.proxy.nordvpn.com - the same protocol as CSI BastionBrowser's own tunnel. CSI BastionBrowser only looks up the
    // recommended servers in NordVPN's public server list; you sign in with your NordVPN *service credentials*
    // (Nord Account > NordVPN > Advanced settings > Set up NordVPN manually), never your email login.
    // Unofficial: not endorsed by Nord Security, and it can stop working if NordVPN changes its service.
    public static class NordVpn
    {
        public const int ProxyPort = 89;
        public const int MaxServers = 5;
        const string Api = "https://api.nordvpn.com/v1/servers";

        // Country picker (ISO codes; NordVPN's numeric country ids are looked up at run time).
        public static readonly string[][] Countries =
        {
            new[] { "Automatic (best available)", "" },
            new[] { "Australia", "AU" }, new[] { "Austria", "AT" }, new[] { "Belgium", "BE" }, new[] { "Brazil", "BR" },
            new[] { "Canada", "CA" }, new[] { "Denmark", "DK" }, new[] { "Finland", "FI" }, new[] { "France", "FR" },
            new[] { "Germany", "DE" }, new[] { "Ireland", "IE" }, new[] { "Italy", "IT" }, new[] { "Japan", "JP" },
            new[] { "Netherlands", "NL" }, new[] { "New Zealand", "NZ" }, new[] { "Norway", "NO" }, new[] { "Poland", "PL" },
            new[] { "Singapore", "SG" }, new[] { "South Africa", "ZA" }, new[] { "Spain", "ES" }, new[] { "Sweden", "SE" },
            new[] { "Switzerland", "CH" }, new[] { "United Kingdom", "GB" }, new[] { "United States", "US" },
        };

        public static bool IsValidProxyHost(string h)
        {
            return h != null && System.Text.RegularExpressions.Regex.IsMatch(h, @"^[a-z0-9][a-z0-9\-]{0,62}\.proxy\.nordvpn\.com$");
        }

        // ---------------------------------------------------------------- server list with error classification
        // Last failure of the server-list lookup, and when the next automatic attempt is allowed (back-off).
        public static NordFailure LastFailure;
        public static DateTime NextAttempt = DateTime.MinValue;
        public static DateTime LastSuccess = DateTime.MinValue;
        static int failures;
        static readonly object gate = new object();

        // Server-list address. CSI_BASTIONBROWSER_NORD_API can point at a local test service (http://127.0.0.1 or localhost only)
        // so error handling can be tested without contacting NordVPN.
        public static string ApiBase
        {
            get
            {
                string o = Environment.GetEnvironmentVariable("CSI_BASTIONBROWSER_NORD_API");
                if (Settings.DebugPort > 0 && !string.IsNullOrEmpty(o) && System.Text.RegularExpressions.Regex.IsMatch(o, @"^http://(127\.0\.0\.1|localhost)(:\d+)?(/|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    return o.TrimEnd('/');
                return "https://api.nordvpn.com/v1/servers";
            }
        }
        public static bool UsingTestApi { get { return !ApiBase.StartsWith("https://api.nordvpn.com"); } }

        // A network change (new Wi-Fi, VPN, cable) may lift a block, so the next check can try again at once.
        public static void ResetBackoff() { lock (gate) { NextAttempt = DateTime.MinValue; failures = 0; } }

        // Makes sure the settings hold a usable list of NordVPN proxy servers. Keeps the cached list if a refresh fails.
        // force = refresh even if the cache is fresh; manual = the user asked (ignores the back-off).
        // Returns null when servers are available, otherwise what went wrong and what to do.
        public static NordFailure EnsureServers(Settings s, bool force, bool manual)
        {
            if (!s.IsNord) return null;
            bool cacheOk = s.NordServers.Count > 0 && s.NordServersCountry == s.NordCountry;
            bool fresh = cacheOk && (DateTime.Now - s.NordServersFetched).TotalHours < 24;
            if (fresh && !force) return null;
            lock (gate)
            {
                // Backing off: don't hammer a network that blocks NordVPN, and don't add a delay to every check.
                if (!manual && DateTime.Now < NextAttempt) return cacheOk ? null : LastFailure;
            }
            List<string> list;
            var f = TryFetch(s.NordCountry, out list);
            lock (gate)
            {
                if (f == null)
                {
                    s.NordServers = list; s.NordServersCountry = s.NordCountry; s.NordServersFetched = DateTime.Now;
                    Settings.NordIndex = 0;
                    s.Save();
                    LastFailure = null; failures = 0; NextAttempt = DateTime.MinValue; LastSuccess = DateTime.Now;
                    Log.Info("NordVPN servers (" + (s.NordCountry.Length > 0 ? s.NordCountry : "automatic") + "): " + string.Join(", ", list));
                    return null;
                }
                failures++;
                var wait = RetryDelay(f.Kind, failures);
                NextAttempt = DateTime.Now + wait;
                LastFailure = f;
                Log.Warn("NordVPN server list: " + f.Kind + " - " + f.Title + " [" + f.Technical + "] - next automatic try in " + Minutes(wait) +
                         (cacheOk ? " - using the saved list" : ""));
                return cacheOk ? null : f;
            }
        }

        // One lookup, never throws: returns null and the servers, or a classified failure.
        public static NordFailure TryFetch(string countryCode, out List<string> list)
        {
            list = null;
            try
            {
                list = FetchServers(countryCode);
                if (list.Count == 0) return Classify("none", 0, null, null, "no HTTPS proxy servers" + (string.IsNullOrEmpty(countryCode) ? "" : " for " + countryCode), countryCode);
                return null;
            }
            catch (NordApiException ex) { return Classify(ex.Status, ex.Http, ex.Server, ex.ContentType, ex.Message, countryCode); }
            catch (Exception ex) { return Classify("error", 0, null, null, ex.Message, countryCode); }
        }

        // Recommended (lowest-load) servers that offer the HTTPS proxy, best first.
        public static List<string> FetchServers(string countryCode)
        {
            string filter = "filters[servers_technologies][identifier]=proxy_ssl&filters[servers_groups][identifier]=legacy_standard";
            if (!string.IsNullOrEmpty(countryCode)) filter += "&filters[country_id]=" + CountryId(countryCode);
            var hosts = ProxyHosts(Get(ApiBase + "/recommendations?" + filter + "&limit=10"));
            if (hosts.Count == 0) hosts = ProxyHosts(Get(ApiBase + "?" + filter + "&limit=300"));   // fallback: full list, sorted by load
            return hosts.Take(MaxServers).ToList();
        }

        static int CountryId(string code)
        {
            var countries = Get(ApiBase + "/countries") as object[];
            if (countries == null) throw new NordApiException("format", 200, null, "application/json", "the country list has an unexpected format");
            foreach (var c in countries)
                if (string.Equals(Json.Str(c, "code"), code, StringComparison.OrdinalIgnoreCase))
                {
                    int id;
                    if (int.TryParse(Json.Str(c, "id"), out id)) return id;
                }
            throw new NordApiException("none", 200, null, "application/json", "NordVPN lists no servers for country '" + code + "'");
        }

        // Reads each server's proxy_ssl technology and its proxy_hostname metadata.
        public static List<string> ProxyHosts(object payload)
        {
            var servers = payload as object[];
            if (servers == null) throw new NordApiException("format", 200, null, "application/json", "the server list has an unexpected format");
            var found = new List<Tuple<int, string>>();
            foreach (var srv in servers)
            {
                string status = Json.Str(srv, "status");
                if (status != null && !status.Equals("online", StringComparison.OrdinalIgnoreCase)) continue;
                int load; if (!int.TryParse(Json.Str(srv, "load") ?? "", out load)) load = 100;
                var techs = Json.Get(srv, "technologies") as object[];
                if (techs == null) continue;
                foreach (var t in techs)
                {
                    if (Json.Str(t, "identifier") != "proxy_ssl") continue;
                    string ts = Json.Str(t, "pivot", "status");
                    if (ts != null && !ts.Equals("online", StringComparison.OrdinalIgnoreCase)) continue;
                    var meta = Json.Get(t, "metadata") as object[];
                    if (meta == null) continue;
                    foreach (var m in meta)
                    {
                        string host = (Json.Str(m, "value") ?? "").Trim().ToLowerInvariant();
                        if (Json.Str(m, "name") == "proxy_hostname" && IsValidProxyHost(host)) found.Add(Tuple.Create(load, host));
                    }
                }
            }
            return found.OrderBy(x => x.Item1).Select(x => x.Item2).Distinct().ToList();
        }

        // HTTP GET of a JSON document. Every failure becomes a NordApiException carrying the evidence needed to classify it.
        static object Get(string url)
        {
            System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)12288 | System.Net.SecurityProtocolType.Tls12;
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.Accept = "application/json";
            req.UserAgent = "CSI-BastionBrowser";
            req.Timeout = 15000; req.ReadWriteTimeout = 15000;
            req.AllowAutoRedirect = false;   // a redirect here is almost always a network filter's block page
            req.AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate;
            System.Net.HttpWebResponse resp = null;
            try
            {
                try { resp = (System.Net.HttpWebResponse)req.GetResponse(); }
                catch (System.Net.WebException wex)
                {
                    var r = wex.Response as System.Net.HttpWebResponse;
                    if (r == null) throw new NordApiException(wex.Status.ToString(), 0, null, null, wex.Message);
                    using (r) throw new NordApiException("http", (int)r.StatusCode, r.Headers["Server"], r.ContentType, wex.Message);
                }
                int code = (int)resp.StatusCode;
                if (code >= 300) throw new NordApiException("http", code, resp.Headers["Server"], resp.ContentType, "HTTP " + code + (resp.Headers["Location"] != null ? " to " + resp.Headers["Location"] : ""));
                string ctype = resp.ContentType ?? "";
                string text;
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) text = rd.ReadToEnd();
                if (ctype.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0 || text.TrimStart().StartsWith("<"))
                    throw new NordApiException("html", code, resp.Headers["Server"], ctype, "a web page came back instead of the server list");
                try { return Json.Serializer().DeserializeObject(text); }
                catch (Exception jex) { throw new NordApiException("format", code, resp.Headers["Server"], ctype, "unreadable server list: " + jex.Message); }
            }
            finally { if (resp != null) resp.Close(); }
        }

        // ---------------------------------------------------------------- determination: what went wrong, and what to do
        // Pure function (no network) so every case can be tested.
        public static NordFailure Classify(string status, int http, string server, string contentType, string message, string country)
        {
            var f = new NordFailure { HttpStatus = http, Server = server, When = DateTime.Now };
            f.Technical = (status ?? "") + (http > 0 ? " HTTP " + http : "") + (string.IsNullOrEmpty(server) ? "" : " server=" + server) +
                          (string.IsNullOrEmpty(contentType) ? "" : " type=" + contentType) + (string.IsNullOrEmpty(message) ? "" : " - " + message);
            if (status == "http" && (http == 403 || http == 451) || status == "html" || (status == "http" && http >= 300 && http < 400))
            {
                f.Kind = "blocked";
                f.Title = "This network blocks NordVPN";
                f.Advice = "The network refused the request" + (http > 0 ? " (HTTP " + http + ")" : "") + " before it reached NordVPN. Work and school networks often block VPN services on purpose. " +
                           "Use the tunnel on another network, or turn it off to browse here.";
            }
            else if (status == "http" && http == 407)
            { f.Kind = "proxy"; f.Title = "A proxy on this network needs a sign-in"; f.Advice = "This network sends traffic through its own proxy, which refused the request. The NordVPN tunnel can't be used here."; }
            else if (status == "http" && http == 429)
            { f.Kind = "rate-limited"; f.Title = "NordVPN asked us to slow down"; f.Advice = "Too many requests in a short time. CSI BastionBrowser will try again automatically."; }
            else if (status == "http" && http >= 500)
            { f.Kind = "nord-down"; f.Title = "NordVPN's server list is temporarily unavailable"; f.Advice = "NordVPN's service had a problem (HTTP " + http + "). CSI BastionBrowser will try again automatically."; }
            else if (status == "http")
            { f.Kind = "rejected"; f.Title = "NordVPN refused the request"; f.Advice = "The server list returned HTTP " + http + ". If this continues, NordVPN may have changed its service."; }
            else if (status == "NameResolutionFailure")
            { f.Kind = "dns"; f.Title = "Can't find NordVPN's servers"; f.Advice = "The name api.nordvpn.com couldn't be looked up. You may be offline, or this network's DNS blocks NordVPN."; }
            else if (status == "TrustFailure" || status == "SecureChannelFailure")
            { f.Kind = "intercepted"; f.Title = "The secure connection to NordVPN failed"; f.Advice = "The certificate wasn't trusted or the encryption couldn't be set up. This network may be intercepting encrypted traffic, so the tunnel won't be used here."; }
            else if (status == "ConnectFailure" || status == "Timeout" || status == "ConnectionClosed" || status == "ReceiveFailure" || status == "SendFailure" || status == "KeepAliveFailure")
            { f.Kind = "unreachable"; f.Title = "Can't reach NordVPN"; f.Advice = "The connection failed (" + status + "). You may be offline, or this network blocks NordVPN. CSI BastionBrowser will try again automatically."; }
            else if (status == "format")
            { f.Kind = "format"; f.Title = "NordVPN's server list has changed"; f.Advice = "The list couldn't be read. NordVPN may have changed its service; an update of CSI BastionBrowser may be needed."; }
            else if (status == "none")
            { f.Kind = "none"; f.Title = "No NordVPN servers available" + (string.IsNullOrEmpty(country) ? "" : " in " + CountryName(country)); f.Advice = "NordVPN lists no HTTPS proxy servers there right now. Choose another country or Automatic in Settings."; }
            else
            { f.Kind = "error"; f.Title = "NordVPN's server list couldn't be loaded"; f.Advice = "Unexpected error: " + message; }
            return f;
        }

        // How long to wait before the next automatic attempt. Blocks are not lifted by retrying, so they wait longest.
        public static TimeSpan RetryDelay(string kind, int attempt)
        {
            int n = Math.Max(1, attempt);
            switch (kind)
            {
                case "blocked": case "proxy": case "intercepted": return TimeSpan.FromMinutes(60);
                case "format": return TimeSpan.FromHours(24);
                case "none": return TimeSpan.FromHours(6);
                case "rate-limited": return TimeSpan.FromMinutes(15);
                default: return TimeSpan.FromMinutes(Math.Min(30, new[] { 2, 5, 15, 30 }[Math.Min(n, 4) - 1]));  // transient: 2, 5, 15, 30 min
            }
        }

        public static string Minutes(TimeSpan t) { return t.TotalMinutes >= 120 ? Math.Round(t.TotalHours) + " h" : Math.Max(1, (int)Math.Round(t.TotalMinutes)) + " min"; }

        public static string CountryName(string code)
        {
            var c = Countries.FirstOrDefault(x => x[1] == code);
            return c != null ? c[0] : code;
        }

        // Catches the most common sign-in mistake before anything is sent: using the NordVPN email login.
        // Returns null if the credentials look like NordVPN service credentials.
        public static string CheckCredentials(string user, string password)
        {
            user = (user ?? "").Trim();
            if (user.Length == 0 || string.IsNullOrEmpty(password)) return "Enter your NordVPN service user name and password.";
            if (user.Contains("@")) return "That looks like your email address. NordVPN's tunnel needs your service credentials (Nord Account > NordVPN > Advanced settings > Set up NordVPN manually), not your email login.";
            if (user.Any(char.IsWhiteSpace)) return "The service user name can't contain spaces - check it was copied correctly.";
            if (password.Trim().Length != password.Length) return "The service password starts or ends with a space - check it was copied correctly.";
            return null;
        }
    }

    // What went wrong with the NordVPN server list, in plain English, plus the technical evidence for the diagnostics.
    public class NordFailure
    {
        public string Kind;        // blocked, proxy, intercepted, dns, unreachable, rate-limited, nord-down, rejected, format, none, error
        public string Title;
        public string Advice;
        public string Technical;
        public int HttpStatus;
        public string Server;
        public DateTime When;
        // Failures where waiting won't help on this network: the user should be told and offered a way out.
        public bool NetworkRefuses { get { return Kind == "blocked" || Kind == "proxy" || Kind == "intercepted"; } }
        public override string ToString() { return Title + ". " + Advice; }
    }

    public class NordApiException : Exception
    {
        public readonly string Status, Server, ContentType; public readonly int Http;
        public NordApiException(string status, int http, string server, string contentType, string message) : base(message)
        { Status = status; Http = http; Server = server; ContentType = contentType; }
    }
    // Step-by-step diagnosis of the tunnel, from what is already known (no network traffic), ending in a verdict and an action.
    public class TunnelReport
    {
        public string Verdict = "", Action = "", Level = "ok";   // ok, warn, bad
        public List<string[]> Steps = new List<string[]>();       // { step, ok|warn|bad|info, detail }
        public void Add(string step, string level, string detail) { Steps.Add(new[] { step, level, detail }); }
        public IEnumerable<string> Lines() { yield return "Tunnel diagnosis: " + Verdict + (Action.Length > 0 ? " -> " + Action : ""); foreach (var s in Steps) yield return "  [" + s[1] + "] " + s[0] + ": " + s[2]; }
    }

    public static class TunnelDiagnosis
    {
        public static TunnelReport Run(Settings s)
        {
            var r = new TunnelReport();
            string guard = s.GuardReason();
            if (!s.TunnelEnabled) { r.Verdict = "The encrypted tunnel is off"; r.Add("Configuration", "info", "turned off in Settings > Encrypted tunnel"); return r; }

            // 1. configuration
            r.Add("Configuration", "ok", (s.IsNord ? "NordVPN, " + (s.NordCountry.Length > 0 ? NordVpn.CountryName(s.NordCountry) : "automatic country") : "own server " + (s.TunnelHost ?? "(invalid address)")) +
                  ", kill switch " + (s.TunnelKillSwitch ? "on" : "off"));
            if (guard != null)
            {
                r.Add("Work-device guard", "warn", "on - " + guard);
                r.Verdict = "The tunnel is switched off on this PC by the work-device guard"; r.Level = "warn";
                r.Action = "This is intended on work devices. Use the tunnel on a personal PC.";
                return r;
            }
            r.Add("Work-device guard", ManagedDevice.Reason != null ? "warn" : "ok", (s.WorkDeviceGuard ? "on" : "off") + (ManagedDevice.Reason != null ? " - this is a work device (" + ManagedDevice.Reason + "); personal VPNs are usually not allowed here" : " - personal PC"));

            // 2. credentials (format check only - nothing is sent)
            string pw = s.GetTunnelPassword();
            string cred = s.IsNord ? NordVpn.CheckCredentials(s.TunnelUser, pw) : (s.TunnelUser.Length == 0 || pw.Length == 0 ? "user name or password missing" : null);
            r.Add("Credentials", cred == null ? "ok" : "bad", cred ?? ("user '" + s.TunnelUser + "', password saved (encrypted)"));

            // 3. server list (NordVPN)
            NordFailure nf = null;
            if (s.IsNord)
            {
                bool cacheOk = s.NordServers.Count > 0 && s.NordServersCountry == s.NordCountry;
                nf = NordVpn.LastFailure;
                if (cacheOk)
                    r.Add("NordVPN server list", nf == null ? "ok" : "warn", s.NordServers.Count + " server(s), fetched " + Ago(s.NordServersFetched) +
                          (nf != null ? " - latest refresh failed: " + nf.Title : "") + " - in use: " + s.TunnelHost);
                else
                    r.Add("NordVPN server list", "bad", nf != null ? nf.Title + " [" + nf.Technical + "]" : "not loaded yet");
                if (nf != null && NordVpn.NextAttempt > DateTime.Now) r.Add("Next automatic try", "info", "in " + NordVpn.Minutes(NordVpn.NextAttempt - DateTime.Now) + " (sooner if the network changes, or press Test connection in Settings)");
                if (NordVpn.UsingTestApi) r.Add("Server-list source", "warn", "local test service " + NordVpn.ApiBase + " (CSI_BASTIONBROWSER_NORD_API)");
            }

            // 4. connection check
            var st = TunnelMonitor.Last;
            if (st != null) r.Add("Connection check", st.Ok ? "ok" : "bad", TunnelMonitor.Describe(st) + " - " + st.Detail + " (" + Ago(st.Checked) + ")");
            else r.Add("Connection check", "info", "not run yet");

            // 5. routing
            string route = Settings.TunnelOverride;
            r.Add("Routing", route == null ? "ok" : route == "block" ? "bad" : "warn",
                  route == "block" ? "browsing paused by the kill switch - nothing leaves outside the tunnel"
                : route == "direct" ? "temporarily direct (kill switch off) - traffic is NOT inside the tunnel"
                : "all browsing goes through " + (s.TunnelLabel ?? "the tunnel"));

            // verdict: the first real problem decides it
            if (cred != null) { r.Verdict = "The sign-in details need fixing"; r.Action = cred; r.Level = "bad"; }
            else if (s.IsNord && s.TunnelHost == null && nf != null) { r.Verdict = nf.Title; r.Action = nf.Advice + (nf.NetworkRefuses ? " To browse here now: Settings > Encrypted tunnel > untick 'Use my encrypted tunnel'." : ""); r.Level = "bad"; }
            else if (st != null && st.State == "auth-failed") { r.Verdict = "The tunnel server rejected the sign-in"; r.Action = s.IsNord ? "Re-enter your NordVPN service credentials (not your email login). They change if you regenerate them in Nord Account." : "Check the user name and password from your server setup."; r.Level = "bad"; }
            else if (st != null && st.State == "intercepted") { r.Verdict = "This network intercepts encrypted traffic"; r.Action = "The password was not sent. Use the tunnel on another network."; r.Level = "bad"; }
            else if (st != null && st.State == "cert-invalid") { r.Verdict = "The tunnel server's certificate is not valid"; r.Action = s.IsNord ? "NordVPN's server presented an invalid certificate - try another country, or check the PC's date and time." : "Check that your server's certificate renews (Caddy logs)."; r.Level = "bad"; }
            else if (st != null && st.State == "unreachable") { r.Verdict = "The tunnel server can't be reached"; r.Action = s.IsNord ? "NordVPN servers on port 89 didn't answer - this network may block them, or you may be offline." : "Check the server is running and port " + s.TunnelPort + " is open."; r.Level = "bad"; }
            else if (st != null && st.Ok && route == null) { r.Verdict = "The tunnel is working"; r.Level = "ok"; }
            else { r.Verdict = "The tunnel is being checked"; r.Level = "warn"; }
            return r;
        }

        static string Ago(DateTime t)
        {
            if (t == DateTime.MinValue) return "never";
            var d = DateTime.Now - t;
            return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? (int)d.TotalMinutes + " min ago" : d.TotalDays < 1 ? (int)d.TotalHours + " h ago" : (int)d.TotalDays + " days ago";
        }
    }
    public class TunnelStatus
    {
        public string State = "unknown";   // connected, auth-failed, unreachable, intercepted, cert-invalid, misconfigured
        public string Detail = "";
        public int LatencyMs;
        public string Issuer;
        public DateTime CertExpires;
        public DateTime Checked = DateTime.Now;
        public bool Ok { get { return State == "connected"; } }
        // Safe to hand the password to the server only if its certificate is genuine and not intercepted.
        public bool Trusted { get { return State == "connected" || State == "auth-failed" || State == "unreachable"; } }
    }

    public static class TunnelMonitor
    {
        public static TunnelStatus Last;

        // Caddy obtains certificates from Let's Encrypt or ZeroSSL automatically; other mainstream public CAs are also accepted.
        static readonly string[] PublicCAs = { "Let's Encrypt", "ZeroSSL", "Google Trust Services", "DigiCert", "Sectigo", "GlobalSign",
            "Amazon", "Buypass", "SSL.com", "Entrust", "GoDaddy", "Microsoft Corporation", "Cloudflare" };

        // Full end-to-end check: TCP, TLS with certificate validation, interception check, then an authenticated CONNECT.
        public static TunnelStatus Probe(string host, int port, string user, string password)
        {
            var st = new TunnelStatus();
            if (string.IsNullOrEmpty(host)) { st.State = "misconfigured"; st.Detail = Settings.Current != null && Settings.Current.IsNord ? "no NordVPN server available yet (server list not loaded)" : "no tunnel server set"; return Last = st; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using (var tcp = new TcpClient())
                {
                    var c = tcp.BeginConnect(host, port, null, null);
                    if (!c.AsyncWaitHandle.WaitOne(8000)) { st.State = "unreachable"; st.Detail = "no answer from " + host + ":" + port + " within 8 s"; return Last = st; }
                    tcp.EndConnect(c);
                    tcp.ReceiveTimeout = tcp.SendTimeout = 10000;
                    X509Certificate2 cert = null; SslPolicyErrors errors = SslPolicyErrors.None;
                    using (var ssl = new SslStream(tcp.GetStream(), false, (s, cer, ch, e) => { cert = new X509Certificate2(cer); errors = e; return true; }))
                    {
                        ssl.AuthenticateAsClient(host, null, (SslProtocols)12288 | SslProtocols.Tls12, true);
                        st.LatencyMs = (int)sw.ElapsedMilliseconds;
                        st.Issuer = cert.Issuer;
                        st.CertExpires = cert.NotAfter;
                        if (errors != SslPolicyErrors.None) { st.State = "cert-invalid"; st.Detail = "the server's certificate is not valid (" + errors + ")"; return Last = st; }
                        // Genuine public certificates are either from a well-known CA or carry Certificate Transparency proofs
                        // (SCTs). TLS-inspection products issue certificates that have neither.
                        if (!PublicCAs.Any(ca => cert.Issuer.IndexOf(ca, StringComparison.OrdinalIgnoreCase) >= 0) && !HasCtProof(cert))
                        {
                            st.State = "intercepted";
                            st.Detail = "the certificate came from '" + cert.GetNameInfo(X509NameType.SimpleName, true) + "', not a public authority - this network is intercepting the connection";
                            return Last = st;
                        }
                        string auth = Convert.ToBase64String(Encoding.UTF8.GetBytes((user ?? "") + ":" + (password ?? "")));
                        byte[] req = Encoding.ASCII.GetBytes("CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: Basic " + auth +
                                                             "\r\nUser-Agent: CSI-BastionBrowser\r\n\r\n");
                        ssl.Write(req); ssl.Flush();
                        string line = ReadStatusLine(ssl);
                        if (line.Contains(" 200")) { st.State = "connected"; st.Detail = "TLS tunnel working, " + st.LatencyMs + " ms"; }
                        else if (line.Contains(" 407")) { st.State = "auth-failed"; st.Detail = host.EndsWith(".proxy.nordvpn.com") ? "NordVPN rejected the sign-in - use your service credentials (Nord Account > NordVPN > Advanced settings), not your email login" : "the server rejected the user name or password"; }
                        else { st.State = "auth-failed"; st.Detail = "the server didn't accept the tunnel request (" + (line.Length > 0 ? line : "no response") + "). Check the user name, password and that forward_proxy is enabled."; }
                        int days = (int)(cert.NotAfter - DateTime.Now).TotalDays;
                        if (st.Ok && days < 14) st.Detail += " - warning: server certificate expires in " + days + " days, automatic renewal may be failing";
                    }
                }
            }
            catch (Exception ex)
            {
                st.State = "unreachable";
                st.Detail = "couldn't reach " + host + ":" + port + " (" + (ex.InnerException != null ? ex.InnerException.Message : ex.Message) + ")" +
                            (host.EndsWith(".proxy.nordvpn.com") ? " - this network may block NordVPN" : "");
            }
            st.Checked = DateTime.Now;
            return Last = st;
        }

        // Embedded Signed Certificate Timestamp list (RFC 6962), present in publicly logged certificates.
        static bool HasCtProof(X509Certificate2 cert)
        {
            try { return cert.Extensions.Cast<X509Extension>().Any(x => x.Oid != null && x.Oid.Value == "1.3.6.1.4.1.11129.2.4.2"); }
            catch { return false; }
        }

        static string ReadStatusLine(Stream s)
        {
            var sb = new StringBuilder();
            var buf = new byte[1];
            while (sb.Length < 4096)
            {
                int n = s.Read(buf, 0, 1);
                if (n <= 0) break;
                char ch = (char)buf[0];
                if (ch == '\n') break;
                if (ch != '\r') sb.Append(ch);
            }
            return sb.ToString();
        }

        public static string Describe(TunnelStatus st)
        {
            if (st == null) return "checking...";
            switch (st.State)
            {
                case "connected": return "connected (" + st.LatencyMs + " ms)";
                case "auth-failed": return "sign-in failed";
                case "unreachable": return "server unreachable";
                case "intercepted": return "blocked: network is intercepting it";
                case "cert-invalid": return "blocked: invalid server certificate";
                case "misconfigured": return "no server";
                default: return st.State;
            }
        }
    }
}
