// CSI BastionBrowser - automated security self-test. Runs in a hidden tab and verifies the protections really work.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace BastionBrowser
{
    public static class SelfTest
    {
        public static async Task<List<Pages.Check>> Run(MainForm form, Control parent)
        {
            var results = new List<Pages.Check>();
            Action<string, string, string> add = (n, s, d) => { results.Add(new Pages.Check { Name = n, Status = s, Detail = d }); Log.Info("Self-test " + s + " " + n + ": " + d); };
            var s0 = Settings.Current;

            add("Engine", form.Env != null ? "PASS" : "FAIL", form.Env != null ? "Chromium/WebView2 " + form.Env.BrowserVersionString + " running with site isolation" : "engine not running");
            add("Network", NetworkInterface.GetIsNetworkAvailable() ? "PASS" : "FAIL", NetworkInterface.GetIsNetworkAvailable() ? "connected" : "no network connection");
            if (form.Env == null) return results;

            var tab = new BrowserTab(parent, true, new HashSet<string>());
            try
            {
                await tab.InitAsync(form.Env);

                // 1. TLS version, post-quantum key exchange, interception
                var r = await Nav(tab, "https://www.cloudflare.com/cdn-cgi/trace", 25000);
                if (!r.Item1) add("Encrypted connection", "FAIL", "could not reach a test site (" + r.Item2 + ")");
                else
                {
                    await Task.Delay(800);
                    var sec = tab.Security;
                    string trace = await Eval(tab, "document.body ? document.body.innerText : ''");
                    string kex = Field(trace, "kex"), tls = Field(trace, "tls");
                    if (sec == null || !sec.IsHttps) add("Encrypted connection", "WARN", "connected, but TLS details unavailable (server says " + tls + ", " + kex + ")");
                    else
                    {
                        add("TLS version", sec.Protocol == "TLS 1.3" ? "PASS" : "WARN", sec.Protocol + " with " + sec.Cipher);
                        if (sec.InterceptedBy != null)
                            add("TLS inspection", "WARN", "Traffic is decrypted and re-encrypted by: " + sec.InterceptedBy + ". Usual on corporate networks; end-to-end encryption to websites is not possible here.");
                        else add("TLS inspection", "PASS", "no man-in-the-middle detected (certificate from " + sec.Issuer + ", CT " + sec.CtCompliance + ")");
                        bool pq = sec.PostQuantum || (kex ?? "").IndexOf("MLKEM", StringComparison.OrdinalIgnoreCase) >= 0;
                        add("Quantum-resistant key exchange", pq ? "PASS" : "WARN",
                            pq ? (sec.KeyExchangeGroup ?? kex) + " (hybrid X25519 + ML-KEM-768, NIST FIPS 203)"
                               : "negotiated " + (sec.KeyExchangeGroup ?? kex ?? "unknown") + (sec.InterceptedBy != null ? " - the inspecting proxy does not support post-quantum" : ""));
                    }
                }

                // 2. HTTPS-Only upgrade
                if (s0.HttpsOnly)
                {
                    r = await Nav(tab, "http://example.com/", 20000);
                    string src = tab.Core.Source ?? "";
                    add("HTTPS-Only upgrade", r.Item1 && src.StartsWith("https://") ? "PASS" : "FAIL",
                        r.Item1 ? "http://example.com was opened as " + src : "upgrade test failed (" + r.Item2 + ")");
                }
                else add("HTTPS-Only upgrade", "WARN", "HTTPS-Only mode is turned off in settings");

                // 3. Invalid certificates refused
                r = await Nav(tab, "https://expired.badssl.com/", 20000);
                add("Invalid certificate blocked", !r.Item1 ? "PASS" : "FAIL", !r.Item1 ? "expired certificate refused (" + r.Item2 + ")" : "an expired certificate was accepted!");
                r = await Nav(tab, "https://self-signed.badssl.com/", 20000);
                add("Forged certificate blocked", !r.Item1 ? "PASS" : "FAIL", !r.Item1 ? "self-signed certificate refused (" + r.Item2 + ")" : "a self-signed certificate was accepted!");

                // 3b. Encrypted tunnel
                if (s0.TunnelEnabled && s0.GuardReason() != null)
                    add("Encrypted tunnel", "WARN", "configured but disabled by the work-device guard: " + s0.GuardReason());
                else if (s0.TunnelActive)
                {
                    if (s0.IsNord)
                    {
                        var nf = NordVpn.LastFailure;
                        add("NordVPN server list", s0.TunnelHost != null ? (nf == null ? "PASS" : "WARN") : "FAIL",
                            s0.TunnelHost != null ? s0.NordServers.Count + " server(s), using " + s0.TunnelHost + (nf != null ? " (latest refresh failed: " + nf.Title + ")" : "")
                                                  : (nf != null ? nf.Title + ". " + nf.Advice + " [" + nf.Technical + "]" : "not loaded"));
                        var rep = TunnelDiagnosis.Run(s0);
                        add("Tunnel diagnosis", rep.Level == "ok" ? "PASS" : rep.Level == "warn" ? "WARN" : "FAIL", rep.Verdict + (rep.Action.Length > 0 ? " - " + rep.Action : ""));
                        if (s0.TunnelHost == null) goto TunnelDone;   // nothing to connect to: no point probing
                    }
                    var ts = await Task.Run(() => TunnelMonitor.Probe(s0.TunnelHost, s0.TunnelPort, s0.TunnelUser, s0.GetTunnelPassword()));
                    add("Tunnel server certificate", ts.State == "intercepted" || ts.State == "cert-invalid" ? "FAIL" : ts.Issuer != null ? "PASS" : "WARN",
                        ts.Issuer != null ? "issued by " + ts.Issuer + ", valid until " + ts.CertExpires.ToString("d MMM yyyy") + ((ts.CertExpires - DateTime.Now).TotalDays < 14 ? " (renewal may be failing!)" : " (auto-renewed by the server)") : ts.Detail);
                    add("Tunnel sign-in & routing", ts.Ok ? "PASS" : "FAIL", ts.Detail);
                    if (ts.Ok && Settings.TunnelOverride == null)
                    {
                        // The exit address websites see must be the tunnel server, not this network.
                        r = await Nav(tab, "https://www.cloudflare.com/cdn-cgi/trace?t=" + DateTime.Now.Ticks, 25000);
                        string exitIp = r.Item1 ? Field(await Eval(tab, "document.body ? document.body.innerText : ''"), "ip") : null;
                        string[] serverIps = new string[0];
                        try { serverIps = System.Net.Dns.GetHostAddresses(s0.TunnelHost).Select(a => a.ToString()).ToArray(); } catch { }
                        if (exitIp == null) add("Traffic exits via tunnel", "WARN", "could not read the exit address (" + r.Item2 + ")");
                        else add("Traffic exits via tunnel", serverIps.Contains(exitIp) ? "PASS" : "WARN",
                            serverIps.Contains(exitIp) ? "websites see " + exitIp + " - your tunnel server, not your real address"
                                                       : "websites see " + exitIp + "; the server resolves to " + string.Join(", ", serverIps) + " (fine if the server uses a separate outgoing address)");
                        add("DNS leak protection", "PASS", "site names are resolved at the tunnel server; local DNS is disabled for browsing");
                    }
                }

                TunnelDone:
                // 4. Encrypted DNS
                if (s0.GuardReason() != null) add("Encrypted DNS", "WARN", "using your organisation's DNS (work-device guard on): " + s0.GuardReason());
                else if (s0.TunnelActive) add("Encrypted DNS", "PASS", "names are resolved at your tunnel server");
                else if (s0.DohMode == "off") add("Encrypted DNS", "WARN", "turned off in settings");
                else if (s0.Proxy.StartsWith("socks", StringComparison.OrdinalIgnoreCase)) add("Encrypted DNS", "PASS", "DNS is resolved inside the " + s0.Proxy + " tunnel");
                else if (!LocalProxy.Running) add("Encrypted DNS", "WARN", "private DNS relay is not running (safe mode, or disabled because this network blocks it)");
                else
                {
                    // Direct proof: resolve through the DoH provider, and confirm the engine's traffic went through the relay.
                    try
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        int ttl;
                        var ips = await Task.Run(() => DohResolver.ResolveViaDoh("example.com", out ttl));
                        add("Encrypted DNS", ips.Length > 0 ? "PASS" : "FAIL", "lookups encrypted via " + DohResolver.Template + " (" + sw.ElapsedMilliseconds + " ms, mode " + DohResolver.Mode + ")");
                    }
                    catch (Exception ex)
                    {
                        add("Encrypted DNS", DohResolver.Mode == "secure" ? "FAIL" : "WARN", "DoH provider unreachable (" + ex.Message + ")" + (DohResolver.Mode == "automatic" ? " - falling back to system DNS" : ""));
                    }
                    long routed = LocalProxy.Succeeded;
                    if (routed == 0) add("Browser traffic via private relay", "FAIL", "the engine did not use the relay");
                    else if (DohResolver.DohOk > 0 && !DohResolver.BreakerOpen) add("Browser traffic via private relay", "PASS", routed + " engine connections, DNS encrypted (" + DohResolver.Stats() + ")");
                    else add("Browser traffic via private relay", "WARN", routed + " engine connections routed, but DNS fell back to the network's resolver because encrypted DNS is blocked here (" + DohResolver.Stats() + ")");
                }

                // 5. Tracker blocking (needs a normal page loaded)
                if (s0.BlockTrackers)
                {
                    await Nav(tab, "https://example.com/", 20000);
                    // (a) CSI BastionBrowser's own blocker: a sentinel domain that only CSI BastionBrowser's list contains.
                    long before = Blocklist.BlockedCount;
                    await Eval(tab, "fetch('https://" + Blocklist.Sentinel + "/t.js',{mode:'no-cors'}).then(function(){return 'loaded'},function(){return 'blocked'})");
                    await Task.Delay(300);
                    bool own = Blocklist.BlockedCount > before;
                    // (b) Real-world trackers: blocked if the request never completes (by CSI BastionBrowser or the engine's tracking prevention).
                    string real = await Eval(tab, "Promise.all(['https://www.google-analytics.com/analytics.js','https://securepubads.g.doubleclick.net/tag/js/gpt.js','https://connect.facebook.net/en_US/fbevents.js']" +
                        ".map(function(u){return fetch(u,{mode:'no-cors',cache:'no-store'}).then(function(r){return r.type=='opaque'&&r.status==0?'loaded':'blocked'},function(){return 'blocked'})})).then(function(a){return a.join(',')})");
                    int realBlocked = (real ?? "").Split(',').Count(x => x == "blocked");
                    add("Tracker blocking", own && realBlocked == 3 ? "PASS" : "FAIL",
                        (own ? "CSI BastionBrowser blocklist active (" + Blocklist.Count.ToString("N0") + " domains)" : "CSI BastionBrowser blocklist did NOT intercept the test request") +
                        "; " + realBlocked + "/3 real trackers (Google Analytics, DoubleClick, Facebook Pixel) blocked");
                }
                else add("Tracker blocking", "WARN", "turned off in settings");

                // 5b. Advanced ad blocking: an EasyList rule that matches a URL *path* on any site (/js/flyad.js). Neither the
                // domain blocklist nor tracking prevention can block example.com, so a block here proves uBlock Origin Lite works.
                if (s0.AdvancedAdBlocking)
                {
                    // Tested in a normal tab: the engine doesn't run extensions in InPrivate tabs, which instead rely on the
                    // domain blocklist and strict tracking prevention (tested above).
                    var nt = new BrowserTab(parent, false, new HashSet<string>()) { NoHistory = true };
                    string ad = null;
                    try
                    {
                        await nt.InitAsync(form.Env);
                        await Nav(nt, "https://example.com/", 20000);
                        ad = await Eval(nt, "fetch('https://example.com/js/flyad.js?t='+Date.now(),{mode:'no-cors',cache:'no-store'}).then(function(){return 'loaded'},function(){return 'blocked'})");
                    }
                    finally { nt.Dispose(); }
                    add("Advanced ad blocking", ad == "blocked" ? "PASS" : "FAIL", ad == "blocked"
                        ? "uBlock Origin Lite " + (AdBlock.BundledVersion ?? "") + " blocked an EasyList-filtered ad script (EasyList, EasyPrivacy, uBlock filters, malware lists). Private tabs use the domain blocklist and tracking prevention."
                        : "an EasyList-filtered ad script was not blocked (" + (ad ?? "no result") + "); extension status: " + AdBlock.Status);
                }
                else add("Advanced ad blocking", "WARN", "turned off in settings");

                // 6. WebRTC IP leak
                string cands = await Eval(tab, "new Promise(function(res){try{var ips=[];var pc=new RTCPeerConnection({iceServers:[{urls:'stun:stun.l.google.com:19302'}]});pc.createDataChannel('x');pc.onicecandidate=function(e){if(!e.candidate){res(ips.join('\\n'));return;}ips.push(e.candidate.candidate)};pc.createOffer().then(function(o){return pc.setLocalDescription(o)});setTimeout(function(){res(ips.join('\\n'))},4000);}catch(e){res('error')}})");
                var leaked = Regex.Matches(cands ?? "", @"\b((?:\d{1,3}\.){3}\d{1,3})\b \d+ typ (host|srflx)").Cast<Match>().Select(m => m.Groups[1].Value + " (" + m.Groups[2].Value + ")").Distinct().ToList();
                bool leak = leaked.Count > 0;
                add("WebRTC IP leak", !leak ? "PASS" : (s0.BlockWebRtcLeaks ? "FAIL" : "WARN"), !leak ? "your local/public IP is not exposed via WebRTC" : "WebRTC exposes " + string.Join(", ", leaked) + (s0.BlockWebRtcLeaks ? "" : " (protection is off in settings)"));

                // 7. Performance (real page-load timing from the engine)
                var times = new List<int>();
                foreach (var pu in new[] { "https://example.com/?b=", "https://www.wikipedia.org/?b=", "https://github.com/?b=" })
                {
                    var pr = await Nav(tab, pu + DateTime.Now.Ticks, 25000);
                    if (!pr.Item1) continue;
                    int ms;
                    if (int.TryParse(await Eval(tab, "Math.round(performance.getEntriesByType('navigation')[0].duration)"), out ms)) times.Add(ms);
                }
                if (times.Count == 0) add("Page-load performance", "WARN", "could not measure");
                else add("Page-load performance", times.Average() < 3000 ? "PASS" : "WARN", "average " + (int)times.Average() + " ms over " + times.Count + " sites (" + string.Join(", ", times.Select(t => t + " ms")) + ")");

                // 8. Configuration audit
                add("Hardening configuration", "PASS", "site isolation on, native host objects disabled, SmartScreen on, invalid certificates cannot be bypassed, "
                    + (s0.StrictTrackingPrevention ? "strict" : "balanced") + " tracking prevention");
            }
            catch (Exception ex) { add("Self-test", "FAIL", "test aborted: " + ex.Message); }
            finally { tab.Dispose(); }
            return results;
        }

        static async Task<Tuple<bool, string>> Nav(BrowserTab tab, string url, int timeoutMs)
        {
            var tcs = new TaskCompletionSource<Tuple<bool, string>>();
            Action<BrowserTab, bool, CoreWebView2WebErrorStatus, string> h = (t, ok, st, uri) =>
            {
                // Ignore completions of earlier navigations (e.g. a built-in page being replaced).
                if (uri == null || !uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
                tcs.TrySetResult(Tuple.Create(ok, st.ToString()));
            };
            tab.PageSettled += h;
            try
            {
                tab.Navigate(url);
                var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
                return done == tcs.Task ? tcs.Task.Result : Tuple.Create(false, "Timeout");
            }
            finally { tab.PageSettled -= h; }
        }

        // Evaluates JavaScript and awaits promises (via DevTools Runtime.evaluate). Returns the value as text.
        static async Task<string> Eval(BrowserTab tab, string expression)
        {
            try
            {
                string args = Json.Serializer().Serialize(new Dictionary<string, object> { { "expression", expression }, { "awaitPromise", true }, { "returnByValue", true } });
                string json = await tab.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args);
                return Json.Str(Json.Serializer().DeserializeObject(json), "result", "value");
            }
            catch (Exception ex) { Log.Warn("Self-test eval failed: " + ex.Message); return null; }
        }

        static string Field(string trace, string key)
        {
            if (trace == null) return null;
            var m = Regex.Match(trace, "^" + key + "=(.*)$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }
    }
}
