// CSI BastionBrowser - private windows with Tor (optional, off by default).
//
// Like Brave's "Private window with Tor": a separate window whose engine sends every connection - including the
// DNS lookup of each site name - through Tor's SOCKS5 proxy on 127.0.0.1. Nothing is ever sent directly: if Tor stops,
// pages fail instead of falling back (the engine has no other route). Tabs are in-private, nothing is stored, and the
// window's profile folder is deleted when it closes.
//
// Tor itself is NOT bundled with CSI BastionBrowser (so releases and automatic updates never put tor.exe on a work
// PC). It uses the Tor you install yourself: a tor.exe set in Settings, a "tor" folder next to the program (the Tor
// Expert Bundle from torproject.org), Tor Browser's copy in its default place - or a Tor that is already running.
//
// Honest limit: this is far more private than a normal window (your IP address and DNS are hidden from the sites and
// the network), but it is NOT Tor Browser: Chromium's fingerprint is not uniform across users. For the strongest
// anonymity, use Tor Browser.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BastionBrowser
{
    public class TorException : Exception { public TorException(string m) : base(m) { } }

    public static class TorService
    {
        public static int SocksPort { get; private set; }
        public static int Progress { get; private set; }
        public static string Status { get; private set; }
        public static string Source { get; private set; }      // where Tor came from (shown in the window and diagnostics)
        public static bool OwnInstance { get { return proc != null && !proc.HasExited; } }
        public static event Action Changed;

        static Process proc;
        static int controlPort;
        static string cookieFile;
        static readonly LinkedList<string> recent = new LinkedList<string>();

        public static string Folder { get { return Path.Combine(Paths.Root, "Tor"); } }
        public static string ProfileFolder { get { return Path.Combine(Paths.Root, "TorProfile"); } }

        // ---------------------------------------------------------------- finding Tor
        public static string FindTorExe(Settings s)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(s.TorPath)) candidates.Add(s.TorPath.Trim());
            candidates.Add(Path.Combine(Updater.AppDir, "tor", "tor.exe"));
            candidates.Add(Path.Combine(Updater.AppDir, "tor", "tor", "tor.exe"));
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) })
                if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, "Tor Browser", "Browser", "TorBrowser", "Tor", "tor.exe"));
            foreach (var c in candidates)
            {
                try { if (Path.GetFileName(c).Equals("tor.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(c)) return Path.GetFullPath(c); } catch { }
            }
            return null;
        }

        // A Tor that is already running on this PC: the Tor service (9050) or an open Tor Browser (9150). Localhost only.
        public static int FindRunningTor()
        {
            foreach (int port in new[] { 9050, 9150 }) if (IsSocks5(port)) return port;
            return 0;
        }

        static bool IsSocks5(int port)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(IPAddress.Loopback, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(400) || !c.Connected) return false;
                    c.EndConnect(ar);
                    var st = c.GetStream(); st.ReadTimeout = 800;
                    st.Write(new byte[] { 5, 1, 0 }, 0, 3);
                    var r = new byte[2];
                    return st.Read(r, 0, 2) == 2 && r[0] == 5 && r[1] == 0;
                }
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- starting
        static string torExe;
        public static bool UsesRunningTor { get { return torExe == null && SocksPort > 0; } }

        // Step 1, before the engine starts: decide which Tor is used and on which local port, so the engine can be locked
        // to that port from its very first request. Returns null if Tor can be used, otherwise what to do.
        public static string Prepare(Settings s)
        {
            torExe = FindTorExe(s);
            if (torExe != null)
            {
                SocksPort = FreePort(); controlPort = FreePort();
                Source = "tor.exe started by CSI BastionBrowser (" + torExe + ")";
                return null;
            }
            int running = FindRunningTor();
            if (running > 0) { SocksPort = running; Source = "Tor already running on this PC (127.0.0.1:" + running + ")"; return null; }
            SocksPort = 0;
            return "Tor isn't installed on this PC.\n\nInstall Tor Browser from torproject.org (CSI BastionBrowser finds it on its own), or put the Tor Expert Bundle in a 'tor' folder next to CSI BastionBrowser, or choose tor.exe in Settings > Private windows with Tor.\n\nCSI BastionBrowser doesn't include Tor itself.";
        }

        // Did our own Tor stop by itself (crash, killed)? The engine then can't load anything - nothing leaks.
        public static bool StoppedUnexpectedly { get { return torExe != null && proc != null && proc.HasExited; } }

        // Step 2: starts our own Tor (or checks the running one) and waits until it has built its first circuit.
        // progress gets (percent, text). Prepare must have succeeded first. Can be called again to restart Tor.
        public static async Task StartAsync(Settings s, Action<int, string> progress, CancellationToken cancel)
        {
            Progress = 0; Status = "Starting Tor..."; Raise(progress);
            if (SocksPort == 0) throw new TorException("Tor isn't set up (Prepare was not called).");
            if (torExe == null)
            {
                if (!await Task.Run(() => IsSocks5(SocksPort)))
                    throw new TorException("The Tor that was running on this PC (port " + SocksPort + ") has stopped. Start it again (for example open Tor Browser), then click Retry.");
                Progress = 100; Status = "Connected through Tor"; Raise(progress);
                Log.Info("Tor window: using " + Source);
                return;
            }
            Stop();
            string exe = torExe;
            lock (recent) recent.Clear();
            Directory.CreateDirectory(Folder);
            cookieFile = Path.Combine(Folder, "control_auth_cookie");
            string torrc = Path.Combine(Folder, "torrc");
            File.WriteAllText(torrc, BuildTorrc(s, exe, SocksPort, controlPort, cookieFile), new UTF8Encoding(false));
            Log.Info("Tor window: starting " + exe + " (SOCKS 127.0.0.1:" + SocksPort + ")");
            var psi = new ProcessStartInfo(exe, "-f \"" + torrc + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe), StandardOutputEncoding = Encoding.UTF8
            };
            var done = new TaskCompletionSource<string>();
            try { proc = Process.Start(psi); }
            catch (Exception ex) { throw new TorException("Tor couldn't be started (" + ex.Message + "). Your antivirus or IT policy may block tor.exe."); }
            proc.EnableRaisingEvents = true;
            proc.OutputDataReceived += (o, e) => OnTorLine(e.Data, progress, done);
            proc.ErrorDataReceived += (o, e) => OnTorLine(e.Data, progress, done);
            proc.Exited += (o, e) => done.TrySetResult("exited");
            proc.BeginOutputReadLine(); proc.BeginErrorReadLine();

            int seconds = Math.Max(30, Math.Min(600, s.TorStartTimeoutSeconds));
            var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(seconds), cancel));
            if (cancel.IsCancellationRequested) { Stop(); throw new OperationCanceledException(); }
            string result = finished == done.Task ? done.Task.Result : "timeout";
            if (result == "ok") { Status = "Connected through Tor"; Raise(progress); return; }
            string tail;
            lock (recent) tail = string.Join(" / ", recent.Skip(Math.Max(0, recent.Count - 3)));
            Stop();
            if (result == "timeout")
                throw new TorException("Tor couldn't connect within " + seconds + " seconds (reached " + Progress + "%). This network may block Tor - in that case add bridges in Settings > Private windows with Tor. Last message: " + tail);
            throw new TorException("Tor stopped while connecting. Last message: " + tail);
        }

        static void OnTorLine(string line, Action<int, string> progress, TaskCompletionSource<string> done)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (recent) { recent.AddLast(Regex.Replace(line, @"^\w{3} \d+ [\d:.]+ ", "")); while (recent.Count > 30) recent.RemoveFirst(); }
            Log.Info("tor: " + line);
            var m = Regex.Match(line, @"Bootstrapped (\d+)%[^:]*: (.*)");
            if (m.Success)
            {
                Progress = int.Parse(m.Groups[1].Value); Status = "Connecting to Tor " + Progress + "% - " + m.Groups[2].Value.Trim();
                Raise(progress);
                if (Progress >= 100) done.TrySetResult("ok");
            }
            else if (line.Contains("[err]")) done.TrySetResult("error");
        }

        static void Raise(Action<int, string> progress)
        {
            try { if (progress != null) progress(Progress, Status); } catch { }
            var h = Changed; if (h != null) try { h(); } catch { }
        }

        // Pure (testable): the configuration for our own Tor instance.
        public static string BuildTorrc(Settings s, string exe, int socksPort, int ctlPort, string cookie)
        {
            string torDir = Path.GetDirectoryName(exe);
            var sb = new StringBuilder();
            sb.AppendLine("# Written by CSI BastionBrowser for its private windows with Tor. Rewritten at every start.");
            sb.AppendLine("SocksPort 127.0.0.1:" + socksPort + " IsolateDestAddr");   // a separate circuit per site
            sb.AppendLine("ControlPort 127.0.0.1:" + ctlPort);
            sb.AppendLine("CookieAuthentication 1");
            sb.AppendLine("CookieAuthFile " + Quote(cookie));
            sb.AppendLine("DataDirectory " + Quote(Path.Combine(Folder, "data")));
            sb.AppendLine("ClientOnly 1");
            sb.AppendLine("AvoidDiskWrites 1");
            sb.AppendLine("Log notice stdout");
            // Tor exits by itself if CSI BastionBrowser goes away, even after a crash.
            sb.AppendLine("__OwningControllerProcess " + Process.GetCurrentProcess().Id);
            foreach (var g in new[] { new[] { "GeoIPFile", "geoip" }, new[] { "GeoIPv6File", "geoip6" } })
            {
                var f = new[] { Path.Combine(torDir, "..", "data", g[1]), Path.Combine(torDir, "data", g[1]), Path.Combine(torDir, "..", "Data", "Tor", g[1]) }
                        .Select(Path.GetFullPath).FirstOrDefault(File.Exists);
                if (f != null) sb.AppendLine(g[0] + " " + Quote(f));
            }
            var bridges = BridgeLines(s.TorBridges);
            if (bridges.Count > 0)
            {
                sb.AppendLine("UseBridges 1");
                string lyrebird = new[] { Path.Combine(torDir, "pluggable_transports", "lyrebird.exe"), Path.Combine(torDir, "PluggableTransports", "lyrebird.exe"), Path.Combine(torDir, "..", "pluggable_transports", "lyrebird.exe") }
                                  .Select(Path.GetFullPath).FirstOrDefault(File.Exists);
                string snowflake = new[] { Path.Combine(torDir, "pluggable_transports", "snowflake-client.exe"), Path.Combine(torDir, "PluggableTransports", "snowflake-client.exe") }
                                   .Select(Path.GetFullPath).FirstOrDefault(File.Exists);
                if (lyrebird != null) sb.AppendLine("ClientTransportPlugin meek_lite,obfs2,obfs3,obfs4,scramblesuit,webtunnel exec " + Quote(lyrebird));
                if (snowflake != null) sb.AppendLine("ClientTransportPlugin snowflake exec " + Quote(snowflake));
                foreach (var b in bridges) sb.AppendLine("Bridge " + b);
            }
            return sb.ToString();
        }

        // Bridge lines as given on bridges.torproject.org ("obfs4 1.2.3.4:443 FINGERPRINT cert=... iat-mode=0"), one per
        // line; an optional leading "Bridge " is removed. Lines with anything unexpected are ignored (no torrc injection).
        public static List<string> BridgeLines(string text)
        {
            var list = new List<string>();
            foreach (var raw in (text ?? "").Split('\n'))
            {
                string l = raw.Trim();
                if (l.StartsWith("Bridge ", StringComparison.OrdinalIgnoreCase)) l = l.Substring(7).Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                if (l.Length > 1500 || !Regex.IsMatch(l, @"^(?:(?:obfs4|webtunnel|snowflake|meek_lite|obfs3|scramblesuit)\s+)?[\w\.\-\[\]:]+:\d{1,5}(?:\s+[\w\-=+/.,:%@\[\]?&~]+)*$")) continue;
                list.Add(l);
                if (list.Count >= 30) break;
            }
            return list;
        }

        static string Quote(string path) { return path.IndexOf(' ') >= 0 ? "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : path; }

        static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
        }

        // ---------------------------------------------------------------- new circuit / stop
        // Asks our own Tor for new circuits ("new identity" for new connections). Returns a message for the person.
        public static string NewCircuit()
        {
            if (!OwnInstance) return "A new circuit can only be requested from a Tor that CSI BastionBrowser started itself.";
            try
            {
                string cookie = BitConverter.ToString(File.ReadAllBytes(cookieFile)).Replace("-", "");
                using (var c = new TcpClient())
                {
                    c.Connect(IPAddress.Loopback, controlPort);
                    var st = c.GetStream(); st.ReadTimeout = 5000;
                    var rd = new StreamReader(st, Encoding.ASCII); var wr = new StreamWriter(st, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                    wr.WriteLine("AUTHENTICATE " + cookie);
                    if (!(rd.ReadLine() ?? "").StartsWith("250")) return "Tor didn't accept the control request.";
                    wr.WriteLine("SIGNAL NEWNYM");
                    string r = rd.ReadLine() ?? "";
                    wr.WriteLine("QUIT");
                    if (!r.StartsWith("250")) return "Tor refused a new circuit (" + r + ").";
                }
                Log.Info("Tor window: new circuits requested.");
                return "New Tor circuits: pages you open from now on use new routes (and a different exit address).";
            }
            catch (Exception ex) { return "A new circuit couldn't be requested: " + ex.Message; }
        }

        public static void Stop()
        {
            try { if (proc != null && !proc.HasExited) { proc.Kill(); proc.WaitForExit(3000); Log.Info("Tor window: Tor stopped."); } } catch { }
            proc = null;
        }

        // Removes what a Tor window leaves behind (its engine profile). Tor's own cache of the network directory is kept,
        // so the next start is faster; it holds nothing about the sites you visited.
        public static void CleanUp()
        {
            for (int i = 0; i < 10; i++)
            {
                try { if (Directory.Exists(ProfileFolder)) Directory.Delete(ProfileFolder, true); return; }
                catch { Thread.Sleep(500); }
            }
            Log.Warn("Tor window: profile folder could not be removed yet; it is removed at the next start.");
        }

        // Engine switches for a Tor window: everything through Tor's SOCKS5 proxy, site names resolved by Tor (never
        // locally), no UDP outside the proxy (WebRTC, QUIC), no fallback route.
        public static string BrowserArguments(Settings s, bool safeMode, int socksPort, int debugPort)
        {
            var args = new List<string>
            {
                "--site-per-process", "--no-pings",
                "--proxy-server=socks5://127.0.0.1:" + socksPort,
                "--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"",
                "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
                "--disable-quic",
            };
            if (safeMode || s.DisableGpu) args.Add("--disable-gpu");
            if (debugPort > 0) args.Add("--remote-debugging-port=" + debugPort);
            return string.Join(" ", args);
        }

        // Why a Tor window may not open on this PC, or null.
        public static string Blocked(Settings s)
        {
            if (!s.AllowTorWindows) return "Private windows with Tor are turned off. Turn them on in Settings > Private windows with Tor.";
            string guard = s.GuardReason();
            if (guard != null) return "The work-device guard blocks private windows with Tor on this PC (" + guard + ").";
            return null;
        }
    }
}
