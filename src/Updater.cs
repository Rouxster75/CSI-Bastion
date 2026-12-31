// CSI BastionBrowser - updates: checks GitHub releases, downloads the release zip, verifies it (SHA-256 published by GitHub,
// package contents and version), installs it with a backup, and can roll back. Nothing is installed unverified.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace BastionBrowser
{
    public class UpdateInfo
    {
        public Version Version; public string Tag, Name, Notes, HtmlUrl, AssetUrl, AssetName, Sha256; public long Size;
        public string Kind { get { return AppVersion.UpdateKind(Version.Major + "." + Version.Minor + "." + Version.Build) ?? "patch"; } }
        public string VersionText { get { return Version.Major + "." + Version.Minor + "." + Version.Build; } }
    }

    public class UpdateException : Exception { public UpdateException(string m) : base(m) { } }

    public static class Updater
    {
        public static readonly string[] RequiredFiles = { "CSI-BastionBrowser.exe", "Microsoft.Web.WebView2.Core.dll", "WebView2Loader.dll" };
        public static string AppDir { get { return Path.GetDirectoryName(Application.ExecutablePath); } }
        public static string UpdatesDir { get { return Path.Combine(Paths.Root, "Updates"); } }
        public static string BackupDir { get { return Path.Combine(UpdatesDir, "previous"); } }
        public static string ResultFile { get { return Path.Combine(UpdatesDir, "last-update.json"); } }
        public static UpdateInfo Available;        // set by the last successful check when a newer version exists
        public static string LastError;
        public static DateTime LastChecked = DateTime.MinValue;

        // GitHub API address. CSI_BASTIONBROWSER_UPDATE_API may point at a local test service (http://127.0.0.1 or localhost only).
        public static string ApiBase
        {
            get
            {
                string o = Environment.GetEnvironmentVariable("CSI_BASTIONBROWSER_UPDATE_API");
                // Test hook, honoured only in test mode (a DevTools port is set) and only for a local stand-in server.
                if (Settings.DebugPort > 0 && !string.IsNullOrEmpty(o) && Regex.IsMatch(o, @"^http://(127\.0\.0\.1|localhost)(:\d+)?(/|$)", RegexOptions.IgnoreCase)) return o.TrimEnd('/');
                return "https://api.github.com";
            }
        }

        // The official CSI BastionBrowser repository: where updates come from unless Settings > Updates (or an
        // update-source.txt next to the program) names another one.
        public const string DefaultRepo = "Rouxster75/CSI-Bastion";

        // Where updates come from: Settings, else update-source.txt shipped next to the program, else the built-in default.
        public static string Source(Settings s)
        {
            if (IsValidRepo(s.UpdateRepo)) return s.UpdateRepo.Trim();
            try
            {
                var f = Path.Combine(AppDir, "update-source.txt");
                if (File.Exists(f)) { var v = File.ReadAllText(f).Trim(); if (IsValidRepo(v)) return v; }
            }
            catch { }
            return DefaultRepo;
        }

        public static bool IsValidRepo(string r) { return r != null && Regex.IsMatch(r.Trim(), @"^[A-Za-z0-9][A-Za-z0-9\-]{0,38}/[A-Za-z0-9._\-]{1,100}$"); }

        // ---------------------------------------------------------------- 1. check
        // Returns the newer release, or null when this version is the latest. Throws UpdateException with a plain message.
        public static UpdateInfo Check(Settings s)
        {
            string repo = Source(s);
            if (repo == null) throw new UpdateException("No update source is set. Enter your repository (owner/name) in Settings > Updates.");
            LastChecked = DateTime.Now;
            object rel;
            try { rel = Json.Serializer().DeserializeObject(Request(ApiBase + "/repos/" + repo + "/releases/latest", s.GetUpdateToken(), "application/vnd.github+json")); }
            catch (WebException ex) { throw Explain(ex, repo, s.GetUpdateToken().Length > 0); }
            var info = ParseRelease(rel);
            Available = info.Version > Current() ? info : null;
            LastError = null;
            Log.Info("Update check (" + repo + "): latest " + info.VersionText + (Available != null ? " - update available" : " - up to date"));
            return Available;
        }

        public static Version Current() { var v = AppVersion.Value; return new Version(v.Major, v.Minor, v.Build); }

        // Pure: reads a GitHub release object (testable without network).
        public static UpdateInfo ParseRelease(object rel)
        {
            string tag = Json.Str(rel, "tag_name") ?? "";
            var m = Regex.Match(tag, @"^v?(\d+)\.(\d+)\.(\d+)$");
            if (!m.Success) throw new UpdateException("The latest release has an unexpected version tag ('" + tag + "').");
            var info = new UpdateInfo
            {
                Version = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)),
                Tag = tag, Name = Json.Str(rel, "name") ?? tag, Notes = Json.Str(rel, "body") ?? "", HtmlUrl = Json.Str(rel, "html_url")
            };
            if (Json.Str(rel, "draft") == "True" || Json.Str(rel, "prerelease") == "True") throw new UpdateException("The latest release is a draft or pre-release.");
            var assets = Json.Get(rel, "assets") as object[] ?? new object[0];
            string want = "CSI-BastionBrowser-" + info.VersionText + "-win-x64.zip";
            var asset = assets.FirstOrDefault(a => string.Equals(Json.Str(a, "name"), want, StringComparison.OrdinalIgnoreCase));
            if (asset == null) throw new UpdateException("Release " + tag + " has no " + want + " download.");
            info.AssetName = Json.Str(asset, "name"); info.AssetUrl = Json.Str(asset, "url");
            long size; long.TryParse(Json.Str(asset, "size") ?? "0", out size); info.Size = size;
            var dm = Regex.Match(Json.Str(asset, "digest") ?? "", "^sha256:([0-9a-fA-F]{64})$");
            if (!dm.Success) throw new UpdateException("Release " + tag + " has no SHA-256 checksum from GitHub, so it can't be verified. It was not installed.");
            info.Sha256 = dm.Groups[1].Value.ToLowerInvariant();
            if (string.IsNullOrEmpty(info.AssetUrl) || !(info.AssetUrl.StartsWith(ApiBase + "/") || info.AssetUrl.StartsWith("https://api.github.com/")))
                throw new UpdateException("The download address of release " + tag + " is not on GitHub's API. It was not installed.");
            return info;
        }

        static UpdateException Explain(WebException ex, string repo, bool hasToken)
        {
            var r = ex.Response as HttpWebResponse;
            int code = r != null ? (int)r.StatusCode : 0;
            string msg;
            if (code == 404) msg = hasToken ? "No release was found in " + repo + ", or your access token can't read it." : repo + " wasn't found. If it's a private repository, add a read-only access token in Settings > Updates.";
            else if (code == 401 && !hasToken) msg = "GitHub asks for sign-in to read " + repo + ". Add a read-only access token in Settings > Updates.";
            else if (code == 401) msg = "GitHub didn't accept the access token (it may have expired or been deleted). Create a new read-only token and enter it in Settings > Updates.";
            else if (code == 403) msg = "GitHub refused the request (HTTP 403) - the token may lack read access to " + repo + ", GitHub's rate limit was reached, or this network blocks it.";
            else if (code >= 500) msg = "GitHub is having problems (HTTP " + code + "). Try again later.";
            else if (ex.Status == WebExceptionStatus.NameResolutionFailure || ex.Status == WebExceptionStatus.ConnectFailure || ex.Status == WebExceptionStatus.Timeout) msg = "GitHub can't be reached - check your internet connection.";
            else if (ex.Status == WebExceptionStatus.TrustFailure || ex.Status == WebExceptionStatus.SecureChannelFailure) msg = "The secure connection to GitHub failed - the network may be intercepting it.";
            else msg = "The update check failed: " + ex.Message;
            LastError = msg;
            Log.Warn("Update check failed: " + msg + " [" + ex.Status + (code > 0 ? " HTTP " + code : "") + "]");
            return new UpdateException(msg);
        }

        static string Request(string url, string token, string accept)
        {
            using (var resp = Open(url, token, accept))
            using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return rd.ReadToEnd();
        }

        static HttpWebResponse Open(string url, string token, string accept)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)12288 | SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Accept = accept; req.UserAgent = "CSI-BastionBrowser-Updater"; req.Timeout = 30000; req.ReadWriteTimeout = 60000;
            req.Headers["X-GitHub-Api-Version"] = "2022-11-28";
            // The token goes to the API host only. GitHub answers asset downloads with a redirect to a storage host, which
            // HttpWebRequest follows without the Authorization header.
            if (!string.IsNullOrEmpty(token)) req.Headers["Authorization"] = "Bearer " + token;
            return (HttpWebResponse)req.GetResponse();
        }

        // ---------------------------------------------------------------- 2. download + verify + stage
        // Downloads the release zip, checks its size and SHA-256, unpacks it and checks the contents. Returns the staged folder.
        public static string DownloadAndStage(Settings s, UpdateInfo info, Action<string> progress)
        {
            Directory.CreateDirectory(UpdatesDir);
            string zip = Path.Combine(UpdatesDir, info.AssetName + ".download");
            try { File.Delete(zip); } catch { }
            try
            {
                using (var resp = Open(info.AssetUrl, s.GetUpdateToken(), "application/octet-stream"))
                using (var src = resp.GetResponseStream())
                using (var dst = File.Create(zip))
                {
                    var buf = new byte[81920]; long got = 0; int n; var sw = Stopwatch.StartNew();
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, n); got += n;
                        if (got > 200L * 1024 * 1024) throw new UpdateException("The download is far larger than expected - stopped.");
                        if (progress != null && sw.ElapsedMilliseconds > 400) { sw.Restart(); progress("Downloading CSI BastionBrowser " + info.VersionText + "... " + (info.Size > 0 ? (got * 100 / info.Size) + "%" : (got / 1024) + " KB")); }
                    }
                }
            }
            catch (WebException ex) { try { File.Delete(zip); } catch { } throw new UpdateException("The download failed: " + ex.Message); }
            if (progress != null) progress("Verifying the download...");
            long len = new FileInfo(zip).Length;
            if (info.Size > 0 && len != info.Size) { File.Delete(zip); throw new UpdateException("The download is incomplete (" + len + " of " + info.Size + " bytes). Nothing was installed."); }
            string hash = Sha256(zip);
            if (hash != info.Sha256) { File.Delete(zip); throw new UpdateException("The download doesn't match GitHub's SHA-256 checksum, so it may have been damaged or tampered with. Nothing was installed."); }
            Log.Info("Update " + info.VersionText + " downloaded and verified (SHA-256 " + hash + ").");
            return Stage(zip, info.Version);
        }

        // Unpacks a release zip into a fresh folder and checks it is a complete CSI BastionBrowser of the expected version.
        // expected = null accepts any version newer than this one (used for "install from file").
        public static string Stage(string zipPath, Version expected)
        {
            bool signed; return Stage(zipPath, expected, out signed);
        }

        // signed = true when the package carries a valid publisher signature over the SHA-256 of every file in it.
        // A package with a signature that doesn't verify is always refused; one without a signature (made before 2.2.0)
        // is reported as unsigned so the caller can decide (GitHub downloads are covered by GitHub's own checksum).
        public static string Stage(string zipPath, Version expected, out bool signed)
        {
            string dir = StageFiles(zipPath, expected);
            string sigProblem = UpdateSigning.CheckPackage(dir, out signed);
            if (sigProblem != null) { try { Directory.Delete(dir, true); } catch { } throw new UpdateException(sigProblem + " Nothing was installed."); }
            // Every release since 2.2.0 is signed: an unsigned package claiming such a version was repackaged or changed.
            Version inside = signed ? null : StagedVersion(dir);
            if (!signed && UpdateSigning.HasKey && inside != null && inside >= new Version(2, 2, 0))
            {
                try { Directory.Delete(dir, true); } catch { }
                throw new UpdateException("The package for " + inside + " has no publisher signature, but every CSI BastionBrowser release since 2.2.0 is signed. It may have been changed after it was published. Nothing was installed.");
            }
            Log.Info("Package " + Path.GetFileName(zipPath) + (signed ? ": publisher signature and file checksums verified." : ": no publisher signature (made before 2.2.0)."));
            return dir;
        }

        static string StageFiles(string zipPath, Version expected)
        {
            string dir = Path.Combine(UpdatesDir, "staged");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            try
            {
                using (var z = ZipFile.OpenRead(zipPath))
                {
                    if (z.Entries.Count > 5000) throw new UpdateException("The package has too many files to be a CSI BastionBrowser release.");
                    string root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
                    foreach (var e in z.Entries)
                    {
                        string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new UpdateException("The package contains an unsafe file path (" + e.FullName + "). Nothing was installed.");
                        if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(target); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        e.ExtractToFile(target, true);
                    }
                }
            }
            catch (InvalidDataException) { throw new UpdateException("The file isn't a valid zip package."); }
            string problem = ValidateStaged(dir, expected);
            if (problem != null) { try { Directory.Delete(dir, true); } catch { } throw new UpdateException(problem + " Nothing was installed."); }
            return dir;
        }

        // Pure check of an unpacked package. Returns null if it's fine, otherwise what's wrong.
        public static string ValidateStaged(string dir, Version expected)
        {
            foreach (var f in RequiredFiles) if (!File.Exists(Path.Combine(dir, f))) return "The package is missing " + f + ".";
            Version v;
            try { var fv = FileVersionInfo.GetVersionInfo(Path.Combine(dir, "CSI-BastionBrowser.exe")); v = new Version(fv.FileMajorPart, fv.FileMinorPart, fv.FileBuildPart); }
            catch { return "The program in the package can't be read."; }
            if (FileVersionInfo.GetVersionInfo(Path.Combine(dir, "CSI-BastionBrowser.exe")).ProductName != "CSI BastionBrowser") return "The program in the package is not CSI BastionBrowser.";
            if (expected != null && v != expected) return "The package contains version " + v + ", not " + expected + " as announced.";
            if (expected == null && v <= Current()) return "The package contains version " + v + ", which isn't newer than this version (" + Current() + ").";
            return null;
        }

        public static Version StagedVersion(string dir)
        {
            var fv = FileVersionInfo.GetVersionInfo(Path.Combine(dir, "CSI-BastionBrowser.exe"));
            return new Version(fv.FileMajorPart, fv.FileMinorPart, fv.FileBuildPart);
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create()) using (var f = File.OpenRead(path))
                return string.Concat(sha.ComputeHash(f).Select(b => b.ToString("x2")));
        }

        // ---------------------------------------------------------------- 3. install (runs as a separate process)
        // Starts the staged program to copy itself over this installation once this process has exited.
        public static void LaunchInstaller(string staged, bool relaunch)
        {
            string exe = Path.Combine(staged, "CSI-BastionBrowser.exe");
            string args = "--apply-update \"" + staged + "\" \"" + AppDir + "\"" + (relaunch ? " --relaunch" : "");
            Log.Info("Starting the update installer: " + args);
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = staged });
        }

        public static string BackupVersion()
        {
            try { var f = Path.Combine(BackupDir, "CSI-BastionBrowser.exe"); return File.Exists(f) ? StagedVersion(BackupDir).ToString() : null; } catch { return null; }
        }

        // The installer itself: waits for the running browser to close, backs up the installed files, copies the new ones,
        // and restores the backup if anything fails. Returns the process exit code. Writes the outcome to last-update.json.
        public static int ApplyUpdate(string staged, string target, bool relaunch, bool isRollback)
        {
            string from = null, to = null, outcome;
            try
            {
                to = StagedVersion(staged).ToString();
                string targetExe = Path.Combine(target, "CSI-BastionBrowser.exe");
                from = File.Exists(targetExe) ? StagedVersion(target).ToString() : "(none)";
                Log.Info("Installer: " + (isRollback ? "rolling back" : "updating") + " " + target + " from " + from + " to " + to);
                if (!WaitUntilWritable(targetExe, TimeSpan.FromSeconds(90))) throw new UpdateException("CSI BastionBrowser is still running, so it couldn't be replaced. Close all CSI BastionBrowser windows and try again.");

                // Back up the current installation (not for a rollback, which restores the backup itself).
                string backup = BackupDir;
                if (!isRollback && File.Exists(targetExe))
                {
                    string tmp = backup + ".new";
                    if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                    CopyInstallFiles(target, tmp);
                    if (Directory.Exists(backup)) Directory.Delete(backup, true);
                    Directory.Move(tmp, backup);
                }
                try
                {
                    CopyInstallFiles(staged, target);
                    string check = ValidateStaged(target, StagedVersion(staged));
                    if (check != null && !isRollback) throw new UpdateException("Check after copying failed: " + check);
                }
                catch (Exception copyEx)
                {
                    Log.Error("Installer: copy failed (" + copyEx.Message + ") - restoring the previous version.");
                    if (!isRollback && Directory.Exists(backup)) CopyInstallFiles(backup, target);
                    throw new UpdateException("The update couldn't be installed (" + copyEx.Message + "). Your previous version " + from + " was restored.");
                }
                outcome = "ok";
                Log.Info("Installer: " + (isRollback ? "rolled back" : "updated") + " to " + to + ".");
            }
            catch (Exception ex)
            {
                outcome = ex.Message;
                Log.Error("Installer failed: " + ex.Message);
            }
            try
            {
                Directory.CreateDirectory(UpdatesDir);
                File.WriteAllText(ResultFile, Json.Serializer().Serialize(new Dictionary<string, object> {
                    { "from", from }, { "to", to }, { "ok", outcome == "ok" }, { "message", outcome }, { "rollback", isRollback }, { "when", DateTime.Now.ToString("s") } }));
            }
            catch { }
            if (relaunch)
            {
                // Start the installed program normally (watchdog + session restore), whatever happened.
                try { Process.Start(new ProcessStartInfo(Path.Combine(target, "CSI-BastionBrowser.exe"), "--restore") { UseShellExecute = false, WorkingDirectory = target }); } catch { }
            }
            return outcome == "ok" ? 0 : 1;
        }

        // The program, its libraries, the ad-blocking extension and the documents - nothing else in the folder is touched.
        static void CopyInstallFiles(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from))
            {
                string name = Path.GetFileName(f);
                if (name.EndsWith(".download", StringComparison.OrdinalIgnoreCase) || name.Equals("last-update.json", StringComparison.OrdinalIgnoreCase)) continue;
                if (!(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                      name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe.config", StringComparison.OrdinalIgnoreCase) || name.Equals("install.ps1", StringComparison.OrdinalIgnoreCase))) continue;
                CopyWithRetry(f, Path.Combine(to, name));
            }
            string ext = Path.Combine(from, "extensions");
            if (Directory.Exists(ext))
            {
                string dest = Path.Combine(to, "extensions");
                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                CopyTree(ext, dest);
            }
        }

        static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) CopyWithRetry(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
        }

        static void CopyWithRetry(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try { File.Copy(from, to, true); return; }
                catch (IOException) { if (i >= 20) throw; Thread.Sleep(500); }     // antivirus or a closing process may hold it briefly
                catch (UnauthorizedAccessException) { if (i >= 20) throw; Thread.Sleep(500); }
            }
        }

        static bool WaitUntilWritable(string file, TimeSpan max)
        {
            if (!File.Exists(file)) return true;
            var until = DateTime.Now + max;
            while (DateTime.Now < until)
            {
                try { using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return true; }
                catch (IOException) { Thread.Sleep(500); }
                catch (UnauthorizedAccessException) { Thread.Sleep(500); }
            }
            return false;
        }

        // Outcome of the last install, shown once after the restart.
        public static string TakeLastResult()
        {
            try
            {
                if (!File.Exists(ResultFile)) return null;
                var r = Json.Serializer().DeserializeObject(File.ReadAllText(ResultFile));
                File.Delete(ResultFile);
                bool ok = Json.Str(r, "ok") == "True", rb = Json.Str(r, "rollback") == "True";
                return ok ? (rb ? "Rolled back to CSI BastionBrowser " + Json.Str(r, "to") + "." : "CSI BastionBrowser was updated from " + Json.Str(r, "from") + " to " + Json.Str(r, "to") + ". The previous version is kept, so you can roll back from the menu.")
                          : "The last update didn't install: " + Json.Str(r, "message");
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- manual (offline) update from release zips
        // Every release zip is an offline update: browse to it (USB stick, network share, Downloads). The newest
        // CSI-BastionBrowser-<version>-win-x64.zip in that folder is used, whichever one was picked, so a folder that
        // collects every release always updates to the latest. Older names (BastionSecureBrowser-*, CSI-Bastion-*) are
        // versions before 2.1.0 and never newer than this one.
        static readonly Regex ReleaseZipName = new Regex(@"^CSI-BastionBrowser-(\d+)\.(\d+)\.(\d+)-win-x64\.zip$", RegexOptions.IgnoreCase);

        public static Version ReleaseZipVersion(string path)
        {
            var m = ReleaseZipName.Match(Path.GetFileName(path) ?? "");
            return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null;
        }

        // Release zips in the folders of the picked files (and the picked files themselves), newest first.
        public static List<string> ReleaseZipsNewestFirst(IEnumerable<string> picked)
        {
            var all = new List<string>();
            foreach (var p in picked)
            {
                all.Add(Path.GetFullPath(p));
                try { all.AddRange(Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(p)), "*-win-x64.zip")); } catch { }
            }
            return all.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(f => new { f, v = ReleaseZipVersion(f) })
                .OrderByDescending(x => x.v ?? new Version(0, 0, 0))
                .Select(x => x.f).ToList();
        }

        public class ManualUpdate { public string Zip, Staged, Sha256; public Version Version; public bool Signed; public List<string> Skipped = new List<string>(); }

        // Picks, verifies and stages the newest usable release among the picked files and their folders.
        // Staged is null when nothing newer than this version is there (Skipped then says why).
        public static ManualUpdate StageNewestRelease(IEnumerable<string> picked)
        {
            var result = new ManualUpdate();
            var current = Current();
            foreach (var zip in ReleaseZipsNewestFirst(picked))
            {
                var named = ReleaseZipVersion(zip);
                if (named != null && named <= current) break;   // newest first: the rest are older too
                try
                {
                    bool signed;
                    string staged = Stage(zip, named, out signed);   // named version must match the program inside
                    result.Zip = zip; result.Staged = staged; result.Version = StagedVersion(staged); result.Signed = signed; result.Sha256 = Sha256(zip);
                    return result;
                }
                catch (UpdateException ex) { result.Skipped.Add(Path.GetFileName(zip) + ": " + ex.Message); Log.Warn("Manual update: skipped " + zip + " - " + ex.Message); }
            }
            return result;
        }

        // ---------------------------------------------------------------- headless use (scripts, testing)
        // --update-now: check, download, verify and install without any window. Exit codes: 0 updated/started, 2 up to date, 1 error.
        public static int RunHeadless(bool waitForInstall)
        {
            try
            {
                var s = Settings.Load();
                var info = Check(s);
                if (info == null) { Console.WriteLine("Up to date (" + Current() + ")."); return 2; }
                Console.WriteLine("Update available: " + info.VersionText);
                string staged = DownloadAndStage(s, info, msg => Console.WriteLine(msg));
                if (!waitForInstall) { LaunchInstaller(staged, false); return 0; }
                // Run the installer and wait for it, for scripted installs.
                var p = Process.Start(new ProcessStartInfo(Path.Combine(staged, "CSI-BastionBrowser.exe"), "--apply-update \"" + staged + "\" \"" + AppDir + "\"") { UseShellExecute = false });
                Console.WriteLine("Installer started (process " + p.Id + "). This program now exits so it can be replaced.");
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("Update failed: " + ex.Message); Log.Warn("Headless update failed: " + ex.Message); return 1; }
        }
    }
}
