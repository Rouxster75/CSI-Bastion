// CSI BastionBrowser - built-in pages (bastion://...). Plain-English, friendly, no external resources.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace BastionBrowser
{
    public static partial class Pages
    {
        static string H(string s) { return WebUtility.HtmlEncode(s ?? ""); }
        static string Js(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", " ").Replace("<", "\\x3c"); }

        const string Css = @"
:root{color-scheme:light dark;--bg:#f8f9fb;--card:#fff;--ink:#1f1f1f;--mute:#5f6368;--ok:#188038;--warn:#b06000;--bad:#c5221f;--accent:#1a73e8;--on-accent:#fff}
@media (prefers-color-scheme:dark){:root{--bg:#202124;--card:#292a2d;--ink:#e8eaed;--mute:#9aa0a6;--ok:#81c995;--warn:#fdd663;--bad:#f28b82;--accent:#8ab4f8;--on-accent:#202124}}
*{box-sizing:border-box}body{margin:0;font:15px/1.5 'Segoe UI',system-ui,sans-serif;background:var(--bg);color:var(--ink)}
.wrap{max-width:920px;margin:0 auto;padding:32px 24px}
h1{font-size:26px;margin:0 0 6px}h2{font-size:17px;margin:0 0 12px}
.card{background:var(--card);border-radius:14px;padding:20px 22px;margin:16px 0;box-shadow:0 1px 3px rgba(0,0,0,.08)}
.mute{color:var(--mute)}.ok{color:var(--ok)}.warn{color:var(--warn)}.bad{color:var(--bad)}
button,.btn{font:inherit;border:0;border-radius:10px;padding:9px 16px;background:var(--accent);color:var(--on-accent);cursor:pointer;margin:4px 6px 4px 0}
button.ghost{background:transparent;color:var(--accent);border:1px solid var(--accent)}
table{width:100%;border-collapse:collapse}td{padding:7px 4px;border-bottom:1px solid rgba(127,127,127,.18);vertical-align:top}
td:first-child{color:var(--mute);width:34%}
.pill{display:inline-block;padding:2px 10px;border-radius:99px;font-size:13px;font-weight:600}
.pill.ok{background:rgba(15,138,95,.12)}.pill.warn{background:rgba(184,110,0,.14)}.pill.bad{background:rgba(198,40,40,.12)}
a{color:var(--accent)}code{font:13px Consolas,monospace}
pre{white-space:pre-wrap;font:12px/1.45 Consolas,monospace;max-height:320px;overflow:auto;background:rgba(127,127,127,.08);padding:12px;border-radius:10px}";

        static string Script()
        {
            return "<script>function send(c){window.chrome.webview.postMessage('" + BrowserTab.MessageToken + "|'+c);}</script>";
        }

        static string Page(string title, string body)
        {
            return "<!DOCTYPE html><html><head><meta charset='utf-8'><title>" + H(title) + "</title><style>" + Css +
                   "</style>" + Script() + "</head><body><div class='wrap'>" + body + "</div></body></html>";
        }

        // ------------------------------------------------------------------ What's new (renders CHANGELOG.md: "## version", "### heading", "- item")
        public static string WhatsNew(string version, string changelog)
        {
            var sb = new StringBuilder();
            sb.Append("<h1>What's new in CSI BastionBrowser</h1><p class='mute'>You're running version " + H(version) +
                      ". Versions are MAJOR.MINOR.PATCH: a major update brings big new features, a minor update adds improvements, a patch fixes problems.</p>");
            bool inCard = false, inList = false; int shown = 0;
            foreach (var raw in (changelog ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.StartsWith("## "))
                {
                    if (shown >= 4) break;                         // the latest few releases are enough here
                    if (inList) { sb.Append("</ul>"); inList = false; }
                    if (inCard) sb.Append("</div>");
                    sb.Append("<div class='card'><h2>" + H(line.Substring(3)) + "</h2>"); inCard = true; shown++;
                }
                else if (!inCard) continue;                        // skip the file's title and intro
                else if (line.StartsWith("### ")) { if (inList) { sb.Append("</ul>"); inList = false; } sb.Append("<p><b>" + H(line.Substring(4)) + "</b></p>"); }
                else if (line.StartsWith("- ")) { if (!inList) { sb.Append("<ul>"); inList = true; } sb.Append("<li>" + H(line.Substring(2)).Replace("**", "") + "</li>"); }
                else if (line.Trim().Length > 0) { if (inList) { sb.Append("</ul>"); inList = false; } sb.Append("<p>" + H(line) + "</p>"); }
            }
            if (inList) sb.Append("</ul>");
            if (inCard) sb.Append("</div>");
            sb.Append("<p><button onclick=\"send('home')\">Start browsing</button><button class='ghost' onclick=\"send('open:diagnostics')\">Run a security check-up</button></p>");
            return Page("What's new", sb.ToString());
        }

        // ------------------------------------------------------------------ Collapsible "Your protection" panel
        // Native <details>/<summary>: keyboard (Tab, Enter, Space) and screen readers work without extra code, and the
        // collapsed line still shows the overall status. Real problems open it automatically, so they're never hidden.
        // The open/closed choice is remembered, but only when the user toggles it (not when it opens itself).
        static string ProtectionPanel(string rowsHtml, bool userWantsOpen)
        {
            int bad = Count(rowsHtml, "pill bad"), warn = Count(rowsHtml, "pill warn");
            string level = bad > 0 ? "bad" : warn > 0 ? "warn" : "ok";
            string state = bad > 0 ? "Needs attention: " + bad + " problem" + (bad > 1 ? "s" : "")
                         : warn > 0 ? "Protected \u00B7 " + warn + " note" + (warn > 1 ? "s" : "")
                         : "Protected \u00B7 all on";
            bool open = userWantsOpen || bad > 0;
            return "<style>" +
                   "details.prot{padding:0}details.prot>summary{list-style:none;display:flex;align-items:center;gap:12px;padding:14px 22px;cursor:pointer;border-radius:14px;user-select:none}" +
                   "details.prot>summary::-webkit-details-marker{display:none}details.prot>summary:hover{background:rgba(127,127,127,.07)}" +
                   "details.prot>summary:focus-visible{outline:3px solid var(--accent);outline-offset:2px}" +
                   "details.prot .dot{width:12px;height:12px;border-radius:50%;flex:none}.dot.ok{background:var(--ok)}.dot.warn{background:var(--warn)}.dot.bad{background:var(--bad)}" +
                   "details.prot .ttl{font-weight:600}details.prot .hint{margin-left:auto;color:var(--mute);font-size:13px}" +
                   "details.prot .chev{transition:transform .15s;color:var(--mute)}details.prot[open] .chev{transform:rotate(180deg)}" +
                   "details.prot>.body{padding:0 22px 16px}@media (prefers-reduced-motion:reduce){details.prot .chev{transition:none}}" +
                   "</style>" +
                   "<details class='card prot' id='prot'" + (open ? " open" : "") + ">" +
                   "<summary title='Show or hide protection details'><span class='dot " + level + "' aria-hidden='true'></span>" +
                   "<span class='ttl'>Your protection</span><span class='" + level + "'>" + H(state) + "</span>" +
                   "<span class='hint' aria-hidden='true'><span class='more'>Details</span></span><span class='chev' aria-hidden='true'>&#9662;</span></summary>" +
                   "<div class='body'>" + rowsHtml + "</div></details>" +
                   "<script>(function(){var d=document.getElementById('prot'),s=d.querySelector('summary'),u=false,m=d.querySelector('.more');" +
                   "function t(){m.textContent=d.open?'Hide':'Details';}t();" +
                   "s.addEventListener('click',function(){u=true;});" +
                   "d.addEventListener('toggle',function(){t();if(u){u=false;send('pref:protection:'+(d.open?'open':'closed'));}});})();</script>";
        }

        // The shield from the program icon: filled shield with a white check mark.
        public static string ShieldSvg(string color, int size)
        {
            return "<svg width='" + size + "' height='" + size + "' viewBox='0 0 64 64' role='img' aria-label='Shield'>" +
                   "<path d='M32 4 L56 13 V30 C56 45 45.5 55.5 32 60 C18.5 55.5 8 45 8 30 V13 Z' fill='" + color + "'/>" +
                   "<path d='M32 4 L56 13 V30 C56 45 45.5 55.5 32 60 Z' fill='#000' opacity='.12'/>" +
                   "<path d='M21 32 L29 40 L44 24' fill='none' stroke='#fff' stroke-width='5.5' stroke-linecap='round' stroke-linejoin='round'/></svg>";
        }
        // The CSI BastionBrowser emblem (assets\logo-256.png, embedded by build.ps1); the drawn shield if it is missing.
        // It sizes itself to the window: about 14 % of the smaller window side, at least 80 and at most 168 CSS pixels
        // (the 256-pixel image stays sharp on high-DPI screens).
        public static string Logo(int size, string fallbackColor)
        {
            if (string.IsNullOrEmpty(LogoPngBase64)) return ShieldSvg(fallbackColor, size);
            return "<img id='logo' src='data:image/png;base64," + LogoPngBase64 + "' alt='CSI BastionBrowser' " +
                   "style='display:inline-block;width:clamp(80px,14vmin,168px);height:auto;aspect-ratio:1/1;border-radius:50%;box-shadow:0 1px 4px rgba(0,0,0,.12)'>";
        }
        static int Count(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }

        // ------------------------------------------------------------------ New tab
        public static string NewTab(bool isPrivate, bool firstRun)
        {
            var s = Settings.Current;
            var sb = new StringBuilder();
            sb.Append("<div style='text-align:center;margin-top:9vh'>");
            sb.Append("<div aria-hidden='true'>" + Logo(96, isPrivate ? "#7b5cd6" : "#2557d6") + "</div>");
            sb.Append("<h1>" + (isPrivate ? "Private tab" : "CSI BastionBrowser") + "</h1>");
            sb.Append("<p class='mute'>" + (isPrivate
                ? "Nothing from this tab is saved: no history, cookies or form data once you close it."
                : "Search privately with " + H(s.SearchEngine) + " or type an address.") + "</p>");
            sb.Append("<form onsubmit=\"send('go:'+document.getElementById('q').value);return false\" style='margin:26px auto;max-width:620px;display:flex;gap:8px'>");
            sb.Append("<input id='q' autofocus autocomplete='off' placeholder='Search or type a web address' style='flex:1;font:inherit;font-size:17px;padding:13px 18px;border-radius:12px;border:1px solid rgba(127,127,127,.35);background:var(--card);color:var(--ink)'>");
            sb.Append("<button>Go</button></form></div>");
            if (firstRun)
            {
                sb.Append("<div class='card'><h2>Welcome! You're protected automatically</h2><p>No setup needed. CSI BastionBrowser is already:</p><ul>" +
                          "<li>Encrypting every connection (HTTPS-Only), using quantum-resistant key exchange where the website supports it</li>" +
                          "<li>Hiding which sites you visit from your network, by encrypting DNS lookups</li>" +
                          "<li>Blocking trackers, ads that follow you, and crypto-miners</li>" +
                          "<li>Refusing websites with invalid or forged certificates</li>" +
                          "<li>Fixing itself if a page or the engine crashes</li></ul>" +
                          "<p class='mute'>Click the shield next to the address bar any time to see how a site is protected.</p></div>");
            }
            var outer = sb; sb = new StringBuilder();   // rows are built first, then wrapped in a collapsible panel
            sb.Append("<table>");
            sb.Append(Row("Encrypted connections", s.HttpsOnly ? Pill("ok", "HTTPS-Only on") : Pill("warn", "Off")));
            string dns;
            if (s.GuardReason() != null) dns = Pill("warn", "Managed by your organisation") + " <span class='mute'>work-device guard on - uses its DNS</span>";
            else if (s.TunnelActive || s.Proxy.Length > 0) dns = Pill("ok", "Inside your tunnel");
            else if (s.DohMode == "off" || !LocalProxy.Running) dns = Pill("warn", "Off");
            else if (DohResolver.BreakerOpen) dns = Pill("warn", "Blocked by this network") + " <span class='mute'>using normal DNS, retrying every 5 min</span>";
            else dns = Pill("ok", (DohResolver.Mode == "secure" ? "Strict" : "On") + " &middot; " + H(s.DohProvider));
            sb.Append(Row("Private DNS", dns));
            sb.Append(Row("Tracker blocking", s.BlockTrackers ? Pill("ok", "On") + " <span class='mute'>" + Blocklist.BlockedCount.ToString("N0") + " blocked this session</span>" : Pill("warn", "Off")));
            sb.Append(Row("Ad blocking", isPrivate && s.AdvancedAdBlocking ? Pill("ok", "Blocklist + tracking prevention") + " <span class='mute'>uBlock Origin Lite runs in normal tabs only - private tabs keep nothing on disk</span>"
                : !s.AdvancedAdBlocking ? Pill("warn", "Basic only") + " <span class='mute'>advanced ad blocking is off in settings</span>"
                : AdBlock.Status.StartsWith("active") ? Pill("ok", "uBlock Origin Lite") + " <span class='mute'>EasyList, EasyPrivacy, malware lists</span>"
                : Pill("warn", "Basic only") + " <span class='mute'>" + H(AdBlock.Status) + "</span>"));
            string route;
            if (s.TunnelEnabled && s.GuardReason() != null) route = Pill("warn", "Tunnel off") + " <span class='mute'>work-device guard - " + H(s.GuardReason()) + "</span>";
            else if (s.TunnelActive)
            {
                var ts = TunnelMonitor.Last;
                route = Settings.TunnelOverride == "block" ? Pill("bad", "Tunnel down - browsing paused (kill switch)")
                      : Settings.TunnelOverride == "direct" ? Pill("warn", "Tunnel down - temporarily direct")
                      : ts != null && ts.Ok ? Pill("ok", "Encrypted tunnel to " + H(s.TunnelLabel)) + " <span class='mute'>" + ts.LatencyMs + " ms</span>"
                      : Pill("warn", "Tunnel " + H(TunnelMonitor.Describe(ts)));
            }
            else route = s.Proxy.Length > 0 ? Pill("ok", "Through " + H(s.Proxy)) : "<span class='mute'>Direct (normal)</span>";
            sb.Append(Row("Routing", route));
            sb.Append("</table><p><button class='ghost' onclick=\"send('open:diagnostics')\">Run a security check-up</button>" +
                      "<button class='ghost' onclick=\"send('open:settings')\">Settings</button></p>");
            outer.Append(ProtectionPanel(sb.ToString(), s.NewTabProtectionOpen));
            sb = outer;
            if (Store.Bookmarks.Count > 0)
            {
                sb.Append("<div class='card'><h2>Bookmarks</h2>");
                foreach (var b in Store.Bookmarks.Take(24))
                    sb.Append("<a class='btn ghost' style='display:inline-block;text-decoration:none;background:transparent;color:var(--accent);border:1px solid rgba(127,127,127,.3)' href='" + H(b.Url) + "'>" + H(Trim(b.Title, 28)) + "</a>");
                sb.Append("</div>");
            }
            return Page(isPrivate ? "Private tab" : "New tab", sb.ToString());
        }

        // ------------------------------------------------------------------ Private window with Tor
        static string OnionSvg(int size)
        {
            return "<svg width='" + size + "' height='" + size + "' viewBox='0 0 64 64' role='img' aria-label='Tor'>" +
                   "<circle cx='32' cy='36' r='24' fill='#7b5cd6'/><circle cx='32' cy='36' r='17' fill='none' stroke='#fff' stroke-width='3' opacity='.85'/>" +
                   "<circle cx='32' cy='36' r='10' fill='none' stroke='#fff' stroke-width='3' opacity='.85'/><circle cx='32' cy='36' r='4' fill='#fff'/>" +
                   "<path d='M32 12 C30 7 34 4 38 3' fill='none' stroke='#7b5cd6' stroke-width='3.5' stroke-linecap='round'/></svg>";
        }

        // progress 0-100 while connecting; error = why Tor isn't connected (with a Retry button), or null.
        public static string TorNewTab(int progress, string status, string source, string error)
        {
            var sb = new StringBuilder();
            bool ready = error == null && progress >= 100;
            sb.Append("<div style='text-align:center;margin-top:8vh'><div aria-hidden='true'>" + OnionSvg(64) + "</div>");
            sb.Append("<h1>Private window with Tor</h1>");
            sb.Append("<p class='mute'>Every page in this window goes through the Tor network, so websites and your network can't see your IP address. " +
                      "Nothing is saved: the window's cookies, cache and history are deleted when you close it.</p>");
            if (error != null)
                sb.Append("<div class='card' style='text-align:left'><h2 class='bad'>Tor isn't connected</h2><p>" + H(error) + "</p>" +
                          "<p class='mute'>Nothing is sent outside Tor in the meantime: pages simply won't load.</p>" +
                          "<p><button onclick=\"send('tor:retry')\">Retry</button></p></div>");
            else if (!ready)
                sb.Append("<div class='card' style='text-align:left'><h2>Connecting to Tor... " + Math.Max(0, progress) + "%</h2>" +
                          "<div style='height:8px;border-radius:4px;background:rgba(127,127,127,.2);overflow:hidden'><div style='height:8px;width:" + Math.Max(3, Math.Min(100, progress)) + "%;background:#7b5cd6'></div></div>" +
                          "<p class='mute'>" + H(status) + "</p><p class='mute'>The first connection can take up to a minute.</p></div>");
            sb.Append("<form onsubmit=\"send('go:'+document.getElementById('q').value);return false\" style='margin:26px auto;max-width:620px;display:flex;gap:8px'>");
            sb.Append("<input id='q' " + (ready ? "autofocus " : "") + "autocomplete='off' placeholder='Search or type a web address' style='flex:1;font:inherit;font-size:17px;padding:13px 18px;border-radius:12px;border:1px solid rgba(127,127,127,.35);background:var(--card);color:var(--ink)'>");
            sb.Append("<button" + (ready ? "" : " disabled title='Waiting for Tor'") + ">Go</button></form></div>");
            sb.Append("<div class='card'><table>");
            sb.Append(Row("Tor", ready ? Pill("ok", "Connected") : error != null ? Pill("bad", "Not connected") : Pill("warn", "Connecting " + progress + "%")));
            sb.Append(Row("Site names (DNS)", Pill("ok", "Looked up by Tor") + " <span class='mute'>never by this PC or your network</span>"));
            sb.Append(Row("If Tor stops", Pill("ok", "Pages stop") + " <span class='mute'>no direct connection, ever</span>"));
            sb.Append(Row("Saved", Pill("ok", "Nothing") + " <span class='mute'>deleted when this window closes</span>"));
            if (!string.IsNullOrEmpty(source)) sb.Append(Row("Tor used", "<span class='mute'>" + H(source) + "</span>"));
            sb.Append("</table><p><button class='ghost' onclick=\"send('tor:circuit')\">New Tor circuit</button>" +
                      "<button class='ghost' onclick=\"send('open:diagnostics')\">Connection details</button></p>" +
                      "<p class='mute' style='font-size:13px'>Good to know: this is far more private than a normal window, but it isn't Tor Browser - " +
                      "Chromium-based browsers are easier to fingerprint. For the strongest anonymity use Tor Browser. Sites may ask for extra checks (captchas) " +
                      "because many people share Tor's exit addresses. Don't sign in to accounts you want to keep separate from what you do here.</p></div>");
            return Page("Tor tab", sb.ToString());
        }

        public static string TorStatus(Dictionary<string, string> rows)
        {
            var sb = new StringBuilder("<h1>Tor connection</h1><p class='mute'>How this private window with Tor is connected. No test traffic is sent to check this.</p><div class='card'><table>");
            foreach (var kv in rows) sb.Append(Row(H(kv.Key), H(kv.Value)));
            sb.Append("</table><p><button onclick=\"send('tor:circuit')\">New Tor circuit</button><button class='ghost' onclick=\"send('tor:retry')\">Reconnect Tor</button>" +
                      "<button class='ghost' onclick=\"send('home')\">Back to the Tor tab</button></p></div>");
            return Page("Tor connection", sb.ToString());
        }

        // ------------------------------------------------------------------ Warnings
        public static string HttpsUnavailable(string host, string httpUrl)
        {
            return Page("Not secure", "<div class='card' style='margin-top:10vh'><div style='font-size:40px'>&#9888;&#65039;</div>" +
                "<h1>" + H(host) + " doesn't support secure connections</h1>" +
                "<p>CSI BastionBrowser tried to open this site securely, but it only works over an unencrypted connection. " +
                "Anyone on your network could see or change what you send and receive.</p>" +
                "<p><b>Don't enter passwords, payment details or personal information on this site.</b></p>" +
                "<p><button onclick=\"send('back')\">Go back (recommended)</button>" +
                "<button class='ghost' onclick=\"send('insecure:" + Js(httpUrl) + "')\">Continue anyway</button></p></div>");
        }

        public static string CertificateBlocked(string url, string reason)
        {
            Uri u; string host = Uri.TryCreate(url, UriKind.Absolute, out u) ? u.Host : url;
            string why = reason.Contains("Expired") || reason.Contains("DateInvalid") ? "Its security certificate has expired or isn't valid yet."
                : reason.Contains("CommonName") ? "Its certificate belongs to a different website."
                : reason.Contains("Authority") ? "Its certificate isn't issued by a trusted authority (it may be self-signed or forged)."
                : reason.Contains("Revoked") ? "Its certificate has been revoked by the issuer."
                : "Its security certificate couldn't be verified.";
            return Page("Connection blocked", "<div class='card' style='margin-top:10vh'><div style='font-size:40px'>&#128721;</div>" +
                "<h1>CSI BastionBrowser blocked " + H(host) + "</h1><p>" + H(why) + "</p>" +
                "<p>Someone could be pretending to be this site to steal your information, so CSI BastionBrowser won't connect. " +
                "This protection can't be switched off.</p><p class='mute'>Technical detail: " + H(reason) + "</p>" +
                "<p><button onclick=\"send('back')\">Go back</button></p></div>");
        }

        public static string Message(string title, string message)
        {
            return Page(title, "<div class='card' style='margin-top:10vh'><h1>" + H(title) + "</h1><p>" + H(message) +
                "</p><p><button onclick=\"send('home')\">Go to start page</button></p></div>");
        }

        // ------------------------------------------------------------------ History
        public static string History(string filter)
        {
            var sb = new StringBuilder("<h1>History</h1><p class='mute'>Private tabs are never recorded.</p>" +
                "<p><input id='f' value='" + H(filter) + "' placeholder='Search history' onkeydown=\"if(event.key=='Enter')send('history:'+this.value)\" " +
                "style='font:inherit;padding:8px 12px;border-radius:10px;border:1px solid rgba(127,127,127,.35);width:60%;background:var(--card);color:var(--ink)'> " +
                "<button class='ghost' onclick=\"if(confirm('Delete all browsing history?'))send('clearhistory')\">Clear history</button></p><div class='card'><table>");
            var items = Store.History.AsEnumerable().Reverse();
            if (!string.IsNullOrEmpty(filter))
                items = items.Where(h => (h.Url ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                                      || (h.Title ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            int n = 0;
            foreach (var h in items.Take(400))
            {
                n++;
                sb.Append("<tr><td>" + h.When.ToString("ddd d MMM, HH:mm") + "</td><td><a href='" + H(h.Url) + "'>" +
                          H(Trim(string.IsNullOrEmpty(h.Title) ? h.Url : h.Title, 90)) + "</a><br><span class='mute' style='font-size:12px'>" + H(Trim(h.Url, 110)) + "</span></td></tr>");
            }
            if (n == 0) sb.Append("<tr><td colspan='2' class='mute'>Nothing here yet.</td></tr>");
            sb.Append("</table></div>");
            return Page("History", sb.ToString());
        }

        // ------------------------------------------------------------------ Diagnostics / security check-up
        public class Check { public string Name, Status, Detail; }

        public static string Diagnostics(Dictionary<string, string> engine, List<string[]> processes, SecurityInfo current,
                                         List<Check> selfTest, bool selfTestRunning, List<string> healing, TunnelReport tunnel = null)
        {
            var sb = new StringBuilder();
            sb.Append("<h1>Security check-up &amp; diagnostics</h1><p class='mute'>Everything CSI BastionBrowser knows about its own health. " +
                      "Problems it finds are fixed automatically where possible and listed under Self-healing.</p>");
            sb.Append("<p><button onclick=\"send('diag:selftest')\"" + (selfTestRunning ? " disabled" : "") + ">" +
                      (selfTestRunning ? "Checking... (about 30 seconds)" : "Run full security check") + "</button>" +
                      "<button class='ghost' onclick=\"send('diag:refresh')\">Refresh</button>" +
                      "<button class='ghost' onclick=\"send('diag:copy')\">Copy report</button>" +
                      "<button class='ghost' onclick=\"send('diag:logs')\">Open log folder</button>" +
                      "<button class='ghost' onclick=\"send('diag:taskmgr')\">Engine task manager</button>" +
                      "<button class='ghost' onclick=\"send('diag:blocklist')\">Update blocklist</button>" +
                      "<button class='ghost' onclick=\"if(confirm('Delete cache, cookies and site data?'))send('diag:clear')\">Clear browsing data</button>" +
                      "<button class='ghost' onclick=\"if(confirm('Reset all settings to the secure defaults?'))send('diag:reset')\">Reset settings</button></p>");

            if (selfTest != null && selfTest.Count > 0)
            {
                int fails = selfTest.Count(c => c.Status == "FAIL"), warns = selfTest.Count(c => c.Status == "WARN");
                sb.Append("<div class='card'><h2>Security check results " +
                          (fails > 0 ? Pill("bad", fails + " problem(s)") : warns > 0 ? Pill("warn", warns + " warning(s)") : Pill("ok", "All passed")) + "</h2><table>");
                foreach (var c in selfTest)
                    sb.Append(Row(H(c.Name), Pill(c.Status == "PASS" ? "ok" : c.Status == "WARN" ? "warn" : "bad", c.Status) + " " + H(c.Detail)));
                sb.Append("</table></div>");
            }

            if (current != null && current.IsHttps)
            {
                sb.Append("<div class='card'><h2>Connection to " + H(SafeHost(current.Url)) + "</h2><table>");
                sb.Append(Row("Protocol", H(current.Protocol)));
                sb.Append(Row("Key exchange", H(current.KeyExchangeGroup) + (current.PostQuantum ? " " + Pill("ok", "quantum-resistant") : "")));
                sb.Append(Row("Cipher", H(current.Cipher)));
                sb.Append(Row("Certificate issued to", H(current.Subject)));
                sb.Append(Row("Issued by", H(current.Issuer) + (current.InterceptedBy != null ? " " + Pill("warn", "inspected by a security product") : "")));
                sb.Append(Row("Valid until", current.ValidTo == DateTime.MinValue ? "" : current.ValidTo.ToString("d MMM yyyy")));
                sb.Append(Row("Certificate Transparency", H(current.CtCompliance)));
                sb.Append(Row("Encrypted Client Hello", current.Ech ? Pill("ok", "yes") : "<span class='mute'>not offered by site</span>"));
                sb.Append("</table></div>");
            }

            if (tunnel != null && tunnel.Steps.Count > 0)
            {
                sb.Append("<div class='card'><h2>Encrypted tunnel " + Pill(tunnel.Level, H(tunnel.Verdict)) + "</h2>");
                if (tunnel.Action.Length > 0) sb.Append("<p><b>What to do:</b> " + H(tunnel.Action) + "</p>");
                sb.Append("<table>");
                foreach (var st in tunnel.Steps)
                    sb.Append(Row(H(st[0]), (st[1] == "info" ? "" : Pill(st[1], st[1] == "ok" ? "OK" : st[1] == "warn" ? "Note" : "Problem") + " ") + H(st[2])));
                sb.Append("</table><p><button class='ghost' onclick=\"send('open:settings')\">Tunnel settings</button></p></div>");
            }

            sb.Append("<div class='card'><h2>Engine</h2><table>");
            foreach (var kv in engine) sb.Append(Row(H(kv.Key), "<code>" + H(kv.Value) + "</code>"));
            sb.Append("</table></div>");

            sb.Append("<div class='card'><h2>Engine processes</h2><table><tr><td>Kind</td><td>PID &middot; memory</td></tr>");
            foreach (var p in processes) sb.Append(Row(H(p[0]), H(p[1])));
            sb.Append("</table></div>");

            sb.Append("<div class='card'><h2>Self-healing activity</h2>");
            if (healing.Count == 0) sb.Append("<p class='ok'>Nothing needed fixing this session.</p>");
            else { sb.Append("<ul>"); foreach (var h in healing) sb.Append("<li>" + H(h) + "</li>"); sb.Append("</ul>"); }
            sb.Append("</div>");

            sb.Append("<div class='card'><h2>Recent log</h2><pre>" + H(string.Join("\n", Log.RecentLines().AsEnumerable().Reverse().Take(80))) + "</pre></div>");
            return Page("Diagnostics", sb.ToString());
        }

        static string SafeHost(string url) { Uri u; return Uri.TryCreate(url, UriKind.Absolute, out u) ? u.Host : url; }
        static string Row(string k, string v) { return "<tr><td>" + k + "</td><td>" + v + "</td></tr>"; }
        static string Pill(string cls, string text) { return "<span class='pill " + cls + "'><span class='" + cls + "'>" + text + "</span></span>"; }
        static string Trim(string s, int n) { s = s ?? ""; return s.Length <= n ? s : s.Substring(0, n - 1) + "\u2026"; }
    }
}
