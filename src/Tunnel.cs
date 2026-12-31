// CSI Bastion - encrypted tunnel support: managed-device guard and tunnel health monitor.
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

namespace Bastion
{
    // Work devices are managed by an organisation whose IT policy normally forbids personal tunnels/VPNs.
    // CSI Bastion refuses to run its tunnel on them, by design.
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
    // port 89 at *.proxy.nordvpn.com - the same protocol as CSI Bastion's own tunnel. CSI Bastion only looks up the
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

        // Makes sure the settings hold a fresh list of NordVPN proxy servers. Keeps the cached list if the lookup fails.
        // Returns an error message, or null when the list is usable.
        public static string EnsureServers(Settings s, bool force)
        {
            if (!s.IsNord) return null;
            bool fresh = s.NordServers.Count > 0 && s.NordServersCountry == s.NordCountry && (DateTime.Now - s.NordServersFetched).TotalHours < 24;
            if (fresh && !force) return null;
            try
            {
                var list = FetchServers(s.NordCountry);
                if (list.Count == 0) throw new InvalidDataException("NordVPN returned no HTTPS proxy servers" + (s.NordCountry.Length > 0 ? " for " + s.NordCountry : ""));
                s.NordServers = list; s.NordServersCountry = s.NordCountry; s.NordServersFetched = DateTime.Now;
                Settings.NordIndex = 0;
                s.Save();
                Log.Info("NordVPN servers (" + (s.NordCountry.Length > 0 ? s.NordCountry : "automatic") + "): " + string.Join(", ", list));
                return null;
            }
            catch (Exception ex)
            {
                string msg = "couldn't get NordVPN's server list (" + ex.Message + ")";
                Log.Warn(msg + (s.NordServers.Count > 0 ? " - using the saved list" : ""));
                return s.NordServers.Count > 0 && s.NordServersCountry == s.NordCountry ? null : msg;
            }
        }

        // Recommended (lowest-load) servers that offer the HTTPS proxy, best first.
        public static List<string> FetchServers(string countryCode)
        {
            string filter = "filters[servers_technologies][identifier]=proxy_ssl&filters[servers_groups][identifier]=legacy_standard";
            if (!string.IsNullOrEmpty(countryCode)) filter += "&filters[country_id]=" + CountryId(countryCode);
            var hosts = ProxyHosts(Get(Api + "/recommendations?" + filter + "&limit=10"));
            if (hosts.Count == 0) hosts = ProxyHosts(Get(Api + "?" + filter + "&limit=300"));   // fallback: full list, sorted by load
            return hosts.Take(MaxServers).ToList();
        }

        static int CountryId(string code)
        {
            var countries = Get(Api + "/countries") as object[];
            if (countries != null)
                foreach (var c in countries)
                    if (string.Equals(Json.Str(c, "code"), code, StringComparison.OrdinalIgnoreCase))
                        return Convert.ToInt32(Json.Get(c, "id"));
            throw new InvalidDataException("NordVPN has no servers listed for country '" + code + "'");
        }

        // Reads each server's proxy_ssl technology and its proxy_hostname metadata.
        public static List<string> ProxyHosts(object payload)
        {
            var found = new List<Tuple<int, string>>();
            var servers = payload as object[];
            if (servers == null) return new List<string>();
            foreach (var srv in servers)
            {
                string status = Json.Str(srv, "status");
                if (status != null && !status.Equals("online", StringComparison.OrdinalIgnoreCase)) continue;
                int load; int.TryParse(Json.Str(srv, "load") ?? "100", out load);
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

        static object Get(string url)
        {
            System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)12288 | System.Net.SecurityProtocolType.Tls12;
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.Accept = "application/json";
            req.UserAgent = "CSI-Bastion";
            req.Timeout = 15000; req.ReadWriteTimeout = 15000;
            req.AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate;
            using (var resp = req.GetResponse())
            using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return Json.Serializer().DeserializeObject(r.ReadToEnd());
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
                                                             "\r\nUser-Agent: Bastion\r\n\r\n");
                        ssl.Write(req); ssl.Flush();
                        string line = ReadStatusLine(ssl);
                        if (line.Contains(" 200")) { st.State = "connected"; st.Detail = "TLS tunnel working, " + st.LatencyMs + " ms"; }
                        else if (line.Contains(" 407")) { st.State = "auth-failed"; st.Detail = "the server rejected the user name or password"; }
                        else { st.State = "auth-failed"; st.Detail = "the server didn't accept the tunnel request (" + (line.Length > 0 ? line : "no response") + "). Check the user name, password and that forward_proxy is enabled."; }
                        int days = (int)(cert.NotAfter - DateTime.Now).TotalDays;
                        if (st.Ok && days < 14) st.Detail += " - warning: server certificate expires in " + days + " days, automatic renewal may be failing";
                    }
                }
            }
            catch (Exception ex)
            {
                st.State = "unreachable";
                st.Detail = "couldn't reach " + host + ":" + port + " (" + (ex.InnerException != null ? ex.InnerException.Message : ex.Message) + ")";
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
