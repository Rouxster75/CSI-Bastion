// Bastion Secure Browser - encrypted tunnel support: managed-device guard and tunnel health monitor.
// The tunnel itself is Chromium's native HTTPS proxy (TLS 1.3 to a server you control, e.g. Caddy + forwardproxy).
using System;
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
    // Bastion refuses to run its tunnel on them, by design.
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
            if (string.IsNullOrEmpty(host)) { st.State = "misconfigured"; st.Detail = "no tunnel server set"; return Last = st; }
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
                        if (!PublicCAs.Any(ca => cert.Issuer.IndexOf(ca, StringComparison.OrdinalIgnoreCase) >= 0))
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
                default: return st.State;
            }
        }
    }
}
