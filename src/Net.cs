// CSI BastionBrowser - private DNS relay.
// A local SOCKS5 proxy (127.0.0.1 only) that the engine sends connections through. Hostnames are resolved with
// DNS-over-HTTPS (RFC 8484) so the network never sees plain DNS lookups. Traffic is relayed untouched: TLS stays end-to-end.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace BastionBrowser
{
    public static class DohResolver
    {
        class Entry { public IPAddress[] Addrs; public DateTime Expires; }
        static readonly ConcurrentDictionary<string, Entry> cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static readonly IdnMapping Idn = new IdnMapping();
        public static volatile string Mode = "secure";      // secure | automatic
        public static volatile string Template = "https://chrome.cloudflare-dns.com/dns-query";
        public static long Lookups, CacheHits, Failures, Fallbacks, TotalMs, DohOk;
        public static string LastError;
        static int consecutiveFailures;
        public static event Action<string> Healed;

        static DohResolver()
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)12288 | SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 32);
        }

        public static void Configure(Settings s)
        {
            Mode = s.DohMode == "secure" ? "secure" : "automatic";
            Template = s.DohTemplate();
            cache.Clear();
        }

        // Providers to try, in order: the chosen one first, then (for a built-in choice) the other built-in providers.
        // A custom provider is never swapped for another one, as the user picked it on purpose.
        public static List<KeyValuePair<string, string>> Candidates(Settings s)
        {
            var list = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(s.DohProvider, s.DohTemplate()) };
            if (Settings.DohProviders.ContainsKey(s.DohProvider))
                foreach (var kv in Settings.DohProviders) if (kv.Key != s.DohProvider) list.Add(kv);
            return list;
        }

        // Finds the first provider that answers on this network and makes it the active one (this session only).
        // Returns its name; throws with every provider's error if none works.
        public static string UseFirstWorkingProvider(Settings s)
        {
            var errors = new List<string>();
            foreach (var c in Candidates(s))
            {
                try
                {
                    Template = c.Value;
                    int ttl;
                    ResolveViaDoh("example.com", out ttl);
                    breakerUntil = DateTime.MinValue;
                    Interlocked.Exchange(ref consecutiveFailures, 0);
                    return c.Key;
                }
                catch (Exception ex) { errors.Add(c.Key + ": " + ex.Message); }
            }
            Template = s.DohTemplate();
            throw new InvalidOperationException(string.Join("; ", errors));
        }

        static bool IsLocalName(string host)
        {
            return !host.Contains(".") || host.EndsWith(".local") || host.EndsWith(".localhost") || host.EndsWith(".internal")
                || host.EndsWith(".lan") || host.EndsWith(".home.arpa") || host == "localhost";
        }

        public static IPAddress[] Resolve(string host)
        {
            IPAddress literal;
            if (IPAddress.TryParse(host, out literal)) return new[] { literal };
            Interlocked.Increment(ref Lookups);
            Entry e;
            if (cache.TryGetValue(host, out e) && e.Expires > DateTime.UtcNow) { Interlocked.Increment(ref CacheHits); return e.Addrs; }
            if (IsLocalName(host)) return SystemResolve(host, 60);  // LAN / intranet names can't exist in public DNS

            // Circuit breaker: when the provider is known to be blocked, don't pay a timeout on every lookup.
            if (Mode == "automatic" && DateTime.UtcNow < breakerUntil) return Fallback(host);
            try
            {
                int ttl;
                var addrs = ResolveViaDoh(host, out ttl);
                breakerUntil = DateTime.MinValue;
                Interlocked.Exchange(ref consecutiveFailures, 0);
                if (addrs.Length > 0) { cache[host] = new Entry { Addrs = addrs, Expires = DateTime.UtcNow.AddSeconds(Math.Max(30, Math.Min(3600, ttl))) }; return addrs; }
                if (Mode == "automatic") return Fallback(host); // e.g. split-horizon corporate names
                return addrs;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref Failures);
                LastError = DateTime.Now.ToString("HH:mm:ss") + " " + ex.Message;
                int n = Interlocked.Increment(ref consecutiveFailures);
                if (n >= 3) TripBreaker();
                if (Mode == "secure" && n >= 3)
                {
                    // Self-heal (this session only): if the DoH server is unreachable but normal DNS works, the network blocks it.
                    try
                    {
                        if (Dns.GetHostAddresses(host).Length > 0)
                        {
                            Mode = "automatic";
                            if (Healed != null) Healed("This network blocks encrypted DNS, so CSI BastionBrowser switched to automatic mode for this session (it re-checks at every start).");
                        }
                    }
                    catch { }
                }
                if (Mode == "automatic") return Fallback(host);
                throw;
            }
        }

        static DateTime breakerUntil = DateTime.MinValue;
        public static bool BreakerOpen { get { return DateTime.UtcNow < breakerUntil; } }
        public static void TripBreaker() { breakerUntil = DateTime.UtcNow.AddMinutes(5); }

        static IPAddress[] Fallback(string host) { Interlocked.Increment(ref Fallbacks); return SystemResolve(host, 60); }

        static IPAddress[] SystemResolve(string host, int ttl)
        {
            var a = Dns.GetHostAddresses(host);
            cache[host] = new Entry { Addrs = a, Expires = DateTime.UtcNow.AddSeconds(ttl) };
            return a;
        }

        public static IPAddress[] ResolveViaDoh(string host, out int ttl)
        {
            var sw = Stopwatch.StartNew();
            string ascii = Idn.GetAscii(host.TrimEnd('.'));
            var v4 = Query(ascii, 1, out ttl);
            IPAddress[] result = v4;
            if (v4.Length == 0) { int t6; result = Query(ascii, 28, out t6); ttl = t6; }
            Interlocked.Add(ref TotalMs, sw.ElapsedMilliseconds);
            Interlocked.Increment(ref DohOk);
            return result;
        }

        static IPAddress[] Query(string name, ushort type, out int ttl)
        {
            byte[] q = BuildQuery(name, type);
            string url = Template + (Template.Contains("?") ? "&" : "?") + "dns=" + Convert.ToBase64String(q).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Accept = "application/dns-message";
            req.Timeout = 5000; req.ReadWriteTimeout = 5000;
            req.UserAgent = "CSI-BastionBrowser";
            req.KeepAlive = true;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return Parse(ms.ToArray(), type, out ttl);
            }
        }

        static byte[] BuildQuery(string name, ushort type)
        {
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 12); // id 0, RD, 1 question
            foreach (var label in name.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63) throw new ArgumentException("bad hostname");
                ms.WriteByte((byte)label.Length);
                var b = System.Text.Encoding.ASCII.GetBytes(label);
                ms.Write(b, 0, b.Length);
            }
            ms.WriteByte(0);
            ms.WriteByte((byte)(type >> 8)); ms.WriteByte((byte)type); ms.WriteByte(0); ms.WriteByte(1);
            return ms.ToArray();
        }

        static IPAddress[] Parse(byte[] m, ushort type, out int ttl)
        {
            ttl = 300;
            if (m.Length < 12) throw new InvalidDataException("short DNS response");
            int rcode = m[3] & 0x0F;
            if (rcode == 3) return new IPAddress[0];                        // NXDOMAIN
            if (rcode != 0) throw new InvalidDataException("DNS error code " + rcode);
            int qd = (m[4] << 8) | m[5], an = (m[6] << 8) | m[7];
            int pos = 12;
            for (int i = 0; i < qd; i++) { pos = SkipName(m, pos) + 4; }
            var list = new System.Collections.Generic.List<IPAddress>();
            int minTtl = int.MaxValue;
            for (int i = 0; i < an && pos < m.Length; i++)
            {
                pos = SkipName(m, pos);
                int t = (m[pos] << 8) | m[pos + 1];
                int rttl = (m[pos + 4] << 24) | (m[pos + 5] << 16) | (m[pos + 6] << 8) | m[pos + 7];
                int len = (m[pos + 8] << 8) | m[pos + 9];
                pos += 10;
                if (t == type && ((t == 1 && len == 4) || (t == 28 && len == 16)))
                {
                    var b = new byte[len]; Buffer.BlockCopy(m, pos, b, 0, len);
                    list.Add(new IPAddress(b));
                    minTtl = Math.Min(minTtl, Math.Max(0, rttl));
                }
                pos += len;
            }
            if (minTtl != int.MaxValue) ttl = minTtl;
            return list.ToArray();
        }

        static int SkipName(byte[] m, int pos)
        {
            while (true)
            {
                int len = m[pos];
                if (len == 0) return pos + 1;
                if ((len & 0xC0) == 0xC0) return pos + 2;
                pos += len + 1;
            }
        }

        public static string Stats()
        {
            long ok = Interlocked.Read(ref DohOk);
            return Lookups.ToString("N0") + " lookups (" + CacheHits.ToString("N0") + " cached), avg " + (ok > 0 ? (TotalMs / ok) : 0) +
                   " ms, " + Failures + " failures, " + Fallbacks + " fallbacks to system DNS" + (LastError != null ? " - last error: " + LastError : "");
        }
    }

    public static class LocalProxy
    {
        static TcpListener listener;
        public static int Port;
        public static long Connections, Succeeded, ConnectFailures, Active;
        public static bool Running { get { return listener != null; } }
        public static event Action RelayBroken;
        static bool brokenRaised;

        public static int Start()
        {
            if (listener != null) return Port;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(256);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Log.Info("Private DNS relay listening on 127.0.0.1:" + Port);
            var unused = AcceptLoop(listener);
            return Port;
        }

        public static void Stop()
        {
            var l = listener; listener = null; Port = 0;
            if (l != null) try { l.Stop(); } catch { }
        }

        static async Task AcceptLoop(TcpListener l)
        {
            while (listener == l)
            {
                TcpClient c = null;
                try { c = await l.AcceptTcpClientAsync(); }
                catch { if (listener != l) return; }
                if (c == null) { await Task.Delay(50); continue; }
                var unused = Task.Run(() => Handle(c));
            }
        }

        static async Task Handle(TcpClient client)
        {
            Interlocked.Increment(ref Connections);
            Interlocked.Increment(ref Active);
            TcpClient remote = null;
            string host = null;
            try
            {
                client.NoDelay = true;
                var cs = client.GetStream();
                var hdr = await ReadExact(cs, 2);
                if (hdr[0] != 5) return;
                await ReadExact(cs, hdr[1]);
                await cs.WriteAsync(new byte[] { 5, 0 }, 0, 2);               // no authentication (loopback only)
                var req = await ReadExact(cs, 4);
                if (req[1] != 1) { await Reply(cs, 7); return; }              // only CONNECT
                IPAddress[] addrs;
                if (req[3] == 1) addrs = new[] { new IPAddress(await ReadExact(cs, 4)) };
                else if (req[3] == 4) addrs = new[] { new IPAddress(await ReadExact(cs, 16)) };
                else if (req[3] == 3)
                {
                    int n = (await ReadExact(cs, 1))[0];
                    host = System.Text.Encoding.ASCII.GetString(await ReadExact(cs, n));
                    addrs = null;
                    try { addrs = await Task.Run(() => DohResolver.Resolve(host)); }
                    catch (Exception ex) { Log.Warn("Encrypted DNS lookup failed for " + host + ": " + ex.Message); }
                    if (addrs == null) { await Reply(cs, 4); return; }
                }
                else { await Reply(cs, 8); return; }
                var pb = await ReadExact(cs, 2);
                int port = (pb[0] << 8) | pb[1];
                if (addrs == null || addrs.Length == 0) { await Reply(cs, 4); return; }

                foreach (var a in addrs.OrderBy(x => x.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Take(4))
                {
                    var t = new TcpClient(a.AddressFamily) { NoDelay = true };
                    var connect = t.ConnectAsync(a, port);
                    if (await Task.WhenAny(connect, Task.Delay(10000)) == connect && !connect.IsFaulted && t.Connected) { remote = t; break; }
                    try { t.Close(); } catch { }
                }
                if (remote == null)
                {
                    long f = Interlocked.Increment(ref ConnectFailures);
                    Log.Warn("Relay could not connect to " + (host ?? addrs[0].ToString()) + ":" + port);
                    if (f >= 5 && Interlocked.Read(ref Succeeded) == 0 && !brokenRaised) { brokenRaised = true; if (RelayBroken != null) RelayBroken(); }
                    await Reply(cs, 5); return;
                }
                Interlocked.Increment(ref Succeeded);
                await Reply(cs, 0);
                var rs = remote.GetStream();
                var up = cs.CopyToAsync(rs, 65536).ContinueWith(_ => { try { remote.Client.Shutdown(SocketShutdown.Send); } catch { } });
                var down = rs.CopyToAsync(cs, 65536).ContinueWith(_ => { try { client.Client.Shutdown(SocketShutdown.Send); } catch { } });
                await Task.WhenAll(up, down);
            }
            catch { }
            finally
            {
                Interlocked.Decrement(ref Active);
                try { client.Close(); } catch { }
                if (remote != null) try { remote.Close(); } catch { }
            }
        }

        static Task Reply(NetworkStream s, byte code)
        {
            return s.WriteAsync(new byte[] { 5, code, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 10);
        }

        static async Task<byte[]> ReadExact(NetworkStream s, int n)
        {
            var b = new byte[n]; int got = 0;
            while (got < n)
            {
                int r = await s.ReadAsync(b, got, n - got);
                if (r == 0) throw new EndOfStreamException();
                got += r;
            }
            return b;
        }

        public static string Stats()
        {
            return Running ? "active on 127.0.0.1:" + Port + " - " + Connections.ToString("N0") + " connections (" + Active + " open, " + ConnectFailures + " failed)" : "not running";
        }
    }
}
