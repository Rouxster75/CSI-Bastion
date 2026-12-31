// CSI BastionBrowser - advanced ad blocking with the bundled uBlock Origin Lite extension (MV3, GPL-3.0).
// uBO Lite blocks with Chromium's declarativeNetRequest engine using EasyList, EasyPrivacy, uBlock filters, Peter Lowe's
// list and malware lists. It works alongside CSI BastionBrowser's own domain blocklist and the engine's tracking prevention.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace BastionBrowser
{
    public static class AdBlock
    {
        public static string Folder { get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "extensions", "ubol"); } }
        public static bool Available { get { return File.Exists(Path.Combine(Folder, "manifest.json")); } }
        public static string BundledVersion
        {
            get { try { var m = Path.Combine(Folder, ".csi-version"); return File.Exists(m) ? File.ReadAllText(m).Trim() : null; } catch { return null; } }
        }
        public static string Status = "not loaded yet";
        static readonly Dictionary<string, Task> profiles = new Dictionary<string, Task>();

        // A new engine starts with no profiles prepared.
        public static void Reset() { lock (profiles) profiles.Clear(); }

        // Installs, updates, enables or removes the extension in a tab's profile to match the settings (once per profile).
        public static Task EnsureAsync(CoreWebView2 core, string profileKey)
        {
            Task t;
            lock (profiles)
            {
                if (!profiles.TryGetValue(profileKey, out t)) { t = Apply(core, profileKey); profiles[profileKey] = t; }
            }
            return t;
        }

        static bool IsOurs(CoreWebView2BrowserExtension x)
        {
            return (x.Name ?? "").IndexOf("uBlock", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static async Task Apply(CoreWebView2 core, string profileKey)
        {
            try
            {
                var profile = core.Profile;
                var installed = await profile.GetBrowserExtensionsAsync();
                var ours = installed.Where(IsOurs).ToList();
                if (!Settings.Current.AdvancedAdBlocking)
                {
                    foreach (var x in ours) await x.RemoveAsync();
                    Status = "off in settings";
                    return;
                }
                if (!Available) { Status = "not installed (extensions\\ubol is missing next to CSI-BastionBrowser.exe)"; Log.Warn("Advanced ad blocking: " + Status); return; }
                // Adding from the bundled folder every start also picks up a newer bundled version after an update.
                CoreWebView2BrowserExtension ext;
                try { ext = await profile.AddBrowserExtensionAsync(Folder); }
                catch (Exception addEx)
                {
                    ext = ours.FirstOrDefault();
                    if (ext == null) throw;
                    Log.Info("Advanced ad blocking: re-using the installed extension (" + addEx.Message + ")");
                }
                if (!ext.IsEnabled) await ext.EnableAsync(true);
                Status = "active - uBlock Origin Lite " + (BundledVersion ?? "") + " (EasyList, EasyPrivacy, uBlock filters, malware lists)";
                Log.Info("Advanced ad blocking active in profile '" + profileKey + "': " + ext.Name + " " + ext.Id);
            }
            catch (Exception ex)
            {
                Status = "could not load: " + ex.Message;
                Log.Warn("Advanced ad blocking (" + profileKey + "): " + Status);
            }
        }
    }
}
