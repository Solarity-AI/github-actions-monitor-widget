// CI Widget for Windows - the watchdog: a per-user scheduled task runs "CIWidget.exe --watchdog" every 5 minutes and
// brings the widget back when it stopped or hung (the same rules as the AI usage widgets' watchdog.ps1).
// It changes nothing unless the widget should be running:
//   - the user chose Exit (the widget leaves an "exited-by-user" marker; the next start removes it),
//   - Start with Windows is off (no Startup shortcut), or the exe is gone  -> nothing happens.
// Otherwise it starts the widget when none runs, and replaces one whose UI heartbeat (the "heartbeat" file, rewritten
// every 20 s by the UI thread) is stale and that is either not responding or was already stale at the last check.
// Right after sleep the heartbeat is always old, so 1 stale check alone never replaces a healthy widget.
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;

namespace CiWidget
{
    public enum WatchAction { None, Start, Replace }

    internal static class Watchdog
    {
        public const string TaskName = "CI Widget watchdog";
        public const double StaleSeconds = 180;          // the UI writes its heartbeat every 20 s
        public const int HeartbeatTicks = 80;            // 80 ticks of 250 ms = 20 s

        public static string HeartbeatPath { get { return Path.Combine(Config.Dir, "heartbeat"); } }
        public static string ExitedPath { get { return Path.Combine(Config.Dir, "exited-by-user"); } }
        static string StatePath { get { return Path.Combine(Config.Dir, "watchdog-state"); } }
        static string LogPath { get { return Path.Combine(Config.Dir, "watchdog.log"); } }

        // Pure decision: what to do, and whether this check saw a stale heartbeat (kept for the next check).
        public static WatchAction Decide(bool installed, bool startupOn, bool exitedByUser, bool running, double heartbeatAgeSec,
            bool responding, bool wasStale, out bool stale)
        {
            stale = false;
            if (!installed || !startupOn || exitedByUser) return WatchAction.None;
            if (!running) return WatchAction.Start;
            stale = heartbeatAgeSec >= StaleSeconds;
            if (stale && (!responding || wasStale)) return WatchAction.Replace;
            return WatchAction.None;
        }

        // Seconds since the heartbeat file was written; MaxValue when there is none.
        public static double HeartbeatAge(string path, DateTime nowUtc)
        {
            try { return File.Exists(path) ? Math.Max(0, (nowUtc - File.GetLastWriteTimeUtc(path)).TotalSeconds) : double.MaxValue; }
            catch { return double.MaxValue; }
        }

        // From the UI thread every 20 s: proof that the widget's message loop still runs.
        public static void Beat()
        {
            try { Directory.CreateDirectory(Config.Dir); File.WriteAllText(HeartbeatPath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)); } catch { }
        }

        // Exit from the menu: the watchdog leaves the widget off until it is started again.
        public static void MarkExited(bool exited)
        {
            try
            {
                if (exited) { Directory.CreateDirectory(Config.Dir); File.WriteAllText(ExitedPath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)); }
                else if (File.Exists(ExitedPath)) File.Delete(ExitedPath);
            }
            catch { }
        }

        // 1 check, run by the scheduled task. Returns 0, or 1 when the processes could not be listed.
        public static int Run()
        {
            string exe = SelfInstall.ExePath;
            int self = Process.GetCurrentProcess().Id;
            List<Process> procs = new List<Process>();
            try
            {
                // A failed query must not read as "not running", or a second widget would start.
                foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                {
                    if (p.Id == self) continue;
                    string path = "";
                    try { path = p.MainModule.FileName; } catch { }
                    if (string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) procs.Add(p);
                }
            }
            catch (Exception ex) { Log("could not list processes (" + ex.Message + "); skipped this check"); return 1; }
            bool running = procs.Count > 0;
            if (!running)
            {
                // A widget started from another folder holds the same single-instance lock: never start a second one.
                Mutex m;
                if (Mutex.TryOpenExisting(@"Local\CIWidget.Single", out m)) { m.Dispose(); running = true; }
            }
            bool responding = true;
            foreach (Process p in procs) try { if (!p.Responding) responding = false; } catch { }
            double age = HeartbeatAge(HeartbeatPath, DateTime.UtcNow);
            bool wasStale = File.Exists(StatePath), stale;
            WatchAction act = Decide(File.Exists(exe), Startup.Enabled, File.Exists(ExitedPath), running, age, responding, wasStale, out stale);
            try
            {
                if (stale) File.WriteAllText(StatePath, "stale");
                else if (wasStale) File.Delete(StatePath);
            }
            catch { }
            if (act == WatchAction.None) return 0;
            if (act == WatchAction.Replace)
            {
                List<string> ids = new List<string>();
                foreach (Process p in procs) { ids.Add(p.Id.ToString(CultureInfo.InvariantCulture)); try { p.Kill(); p.WaitForExit(5000); } catch { } }
                Log("replaced a hung widget (pid " + string.Join(",", ids.ToArray()) + "; heartbeat " + (age == double.MaxValue ? "missing" : ((int)age).ToString(CultureInfo.InvariantCulture) + " s old") + ", responding=" + (responding ? "yes" : "no") + ")");
                try { File.Delete(StatePath); } catch { }
                Thread.Sleep(800);
            }
            else Log("widget was not running; started it");
            try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), UseShellExecute = false }); }
            catch (Exception ex) { Log("could not start the widget: " + ex.Message); }
            return 0;
        }

        static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(Config.Dir);
                Program.AppendCapped(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture) + line + "\r\n", 64 * 1024);
            }
            catch { }
        }

        // The task: every 5 minutes from 1 minute after install, as the signed-in user (no admin, no password),
        // on battery too, at most 2 minutes a run, never 2 at once, and run late after the PC was off or asleep.
        public static string TaskXml(string exe, DateTime startLocal)
        {
            string start = startLocal.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>Restarts CI Widget if it stopped or hung (not after Exit or with Start with Windows off). Removed by its uninstaller.</Description></RegistrationInfo>\r\n" +
                "  <Triggers><TimeTrigger><StartBoundary>" + start + "</StartBoundary><Enabled>true</Enabled>" +
                "<Repetition><Interval>PT5M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition></TimeTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable>" +
                "<ExecutionTimeLimit>PT2M</ExecutionTimeLimit><Enabled>true</Enabled></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>--watchdog</Arguments>" +
                "<WorkingDirectory>" + SecurityElement.Escape(home) + "</WorkingDirectory></Exec></Actions>\r\n" +
                "</Task>\r\n";
        }

        // schtasks.exe from System32 unless a test passes its own stand-in.
        static string Schtasks(string seam)
        {
            if (!string.IsNullOrEmpty(seam)) return seam;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
        }

        // Creates or replaces the task. The XML stays beside the config as watchdog-task.xml (what was registered).
        public static bool Register(string exe, string schtasksSeam)
        {
            try
            {
                Directory.CreateDirectory(Config.Dir);
                string xml = Path.Combine(Config.Dir, "watchdog-task.xml");
                File.WriteAllText(xml, TaskXml(exe, DateTime.Now.AddMinutes(1)), Encoding.Unicode);
                return RunTool(Schtasks(schtasksSeam), "/Create /F /TN \"" + TaskName + "\" /XML \"" + xml + "\"") == 0;
            }
            catch { return false; }
        }

        public static bool Unregister(string schtasksSeam)
        {
            try { return RunTool(Schtasks(schtasksSeam), "/Delete /F /TN \"" + TaskName + "\"") == 0; }
            catch { return false; }
        }

        static int RunTool(string exe, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }
    }
}
