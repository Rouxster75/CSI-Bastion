// Bastion Secure Browser - entry point with a watchdog that restarts the browser if it ever crashes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Bastion Secure Browser")]
[assembly: System.Reflection.AssemblyProduct("Bastion Secure Browser")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace Bastion
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Paths.Ensure();
            var a = new List<string>(args);
            string selfTest = null;
            int st = a.IndexOf("--selftest");
            if (st >= 0) selfTest = st + 1 < a.Count ? Path.GetFullPath(a[st + 1]) : Path.Combine(Paths.Root, "selftest.json");

            // A web address on the command line (e.g. "Open with Bastion") is opened in a new tab.
            string url = a.Where((x, i) => !x.StartsWith("--") && (i == 0 || a[i - 1] != "--selftest")).FirstOrDefault();
            if (!a.Contains("--child") && !a.Contains("--no-watchdog") && selfTest == null)
                return Watchdog(a, url);
            return RunBrowser(a.Contains("--restore"), a.Contains("--safe-mode"), selfTest, url);
        }

        // ---------------------------------------------------------------- Watchdog (self-healing supervisor)
        static int Watchdog(List<string> args, string url)
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "BastionSecureBrowser.Watchdog", out createdNew))
            {
                if (!createdNew)
                {
                    // Already running: open another window by starting a child directly.
                    Process.Start(Application.ExecutablePath, "--child" + Quote(url));
                    return 0;
                }
                var crashes = new List<DateTime>();
                bool restore = File.Exists(Paths.RunningMarker); // last run never shut down cleanly
                bool safe = args.Contains("--safe-mode");
                while (true)
                {
                    string childArgs = "--child" + (restore ? " --restore" : "") + (safe ? " --safe-mode" : "") + Quote(url);
                    url = null; // only open it once, not again after a crash-restart
                    Process p;
                    try { p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, childArgs) { UseShellExecute = false }); }
                    catch (Exception ex) { Log.Error("Watchdog could not start browser: " + ex.Message); return 1; }
                    p.WaitForExit();
                    int code = p.ExitCode;
                    if (code == 0) return 0;
                    Log.Error("Watchdog: browser exited with code " + code + "; restarting with session restore.");
                    crashes.Add(DateTime.Now);
                    crashes.RemoveAll(d => (DateTime.Now - d).TotalMinutes > 3);
                    restore = true;
                    if (crashes.Count >= 3 && !safe)
                    {
                        safe = true;
                        Log.Error("Watchdog: repeated crashes - switching to safe mode.");
                        MessageBox.Show("Bastion crashed several times, so it is restarting in safe mode (graphics acceleration and encrypted DNS off).\n\nYour tabs will be restored.",
                            "Bastion recovered", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else if (crashes.Count >= 6)
                    {
                        MessageBox.Show("Bastion keeps crashing. Please check the log folder:\n" + Paths.Logs, "Bastion", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return 1;
                    }
                    Thread.Sleep(700);
                }
            }
        }

        // ---------------------------------------------------------------- Browser process
        static string Quote(string url) { return string.IsNullOrEmpty(url) ? "" : " \"" + url.Replace("\"", "") + "\""; }

        static int RunBrowser(bool restore, bool safeMode, string selfTest, string url)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                // Self-healing: log UI errors and keep running instead of crashing.
                Log.Error("Recovered from UI error: " + e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Log.Error("FATAL: " + e.ExceptionObject + " - the watchdog will restart Bastion.");
            };

            Log.Prune();
            Log.Info("Bastion " + MainForm.Version + " starting" + (restore ? " (restore)" : "") + (safeMode ? " (safe mode)" : "") + (selfTest != null ? " (self-test)" : ""));
            Settings.Load();
            Blocklist.Load();
            Store.Load();
            bool hadMarker = File.Exists(Paths.RunningMarker);
            if (selfTest == null) { try { File.WriteAllText(Paths.RunningMarker, Process.GetCurrentProcess().Id.ToString()); } catch { } }

            var form = new MainForm(restore || hadMarker, safeMode, selfTest, url);
            Application.Run(form);

            if (selfTest == null) { try { File.Delete(Paths.RunningMarker); } catch { } }
            Log.Info("Bastion closed normally.");
            return Environment.ExitCode;
        }
    }
}
