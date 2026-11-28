// CI Widget for Windows - alerts: a Windows notification when the queue waits too long or a run fails, with snooze.
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;

namespace CiWidget
{
    // 1 notification: its text, the page a click opens, and the keys it marks as sent.
    public sealed class AlertItem
    {
        public string Title = "", Text = "", Url = "";
        public List<string> Keys = new List<string>();
        public string Key { get { return string.Join("|", Keys.ToArray()); } }
    }

    // Shows a notification; false when Windows did not take it. The self-test uses a fake, so it never shows one.
    public interface IToast
    {
        bool Show(string title, string text, string url);
    }

    // A Windows toast through Windows PowerShell's registered app id, the same way the AI usage widgets send theirs
    // (no app registration needed). WinRT is reached by reflection: csc 4 cannot reference Windows.winmd.
    public sealed class WinToast : IToast
    {
        const string AppId = @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe";

        public bool Show(string title, string text, string url)
        {
            try
            {
                Type mgr = Type.GetType("Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType=WindowsRuntime");
                Type xmlT = Type.GetType("Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom, ContentType=WindowsRuntime");
                Type toastT = Type.GetType("Windows.UI.Notifications.ToastNotification, Windows.UI.Notifications, ContentType=WindowsRuntime");
                if (mgr == null || xmlT == null || toastT == null) { Log("alert failed: Windows notifications are not available"); return false; }
                object xml = Activator.CreateInstance(xmlT);
                xmlT.GetMethod("LoadXml", new Type[] { typeof(string) }).Invoke(xml, new object[] { Alerts.ToastXml(title, text, url) });
                object toast = Activator.CreateInstance(toastT, new object[] { xml });
                object notifier = mgr.GetMethod("CreateToastNotifier", new Type[] { typeof(string) }).Invoke(null, new object[] { AppId });
                notifier.GetType().GetMethod("Show").Invoke(notifier, new object[] { toast });
                Log("alert shown: " + title);
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = ex.InnerException ?? ex;
                Log("alert failed: " + inner.Message);
                return false;
            }
        }

        static void Log(string line)
        {
            try { Directory.CreateDirectory(Config.Dir); Program.AppendCapped(Path.Combine(Config.Dir, "alerts.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture) + line + "\r\n", 64 * 1024); } catch { }
        }
    }

    // What was sent (kept in alerts.txt beside the config, so a restart never repeats a queue alert) and the failed
    // runs still to tell (in memory: they wait while alerts are snoozed and while Windows refuses a notification).
    public sealed class AlertBook
    {
        public readonly Dictionary<string, DateTime> Sent = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        public readonly List<FinishedRun> Pending = new List<FinishedRun>();
        public const int MaxPending = 20, KeepDays = 16;

        public static string FilePath { get { return Path.Combine(Config.Dir, "alerts.txt"); } }

        public static AlertBook Load(DateTime nowUtc)
        {
            AlertBook b = new AlertBook();
            try { if (File.Exists(FilePath)) b.Parse(File.ReadAllLines(FilePath), nowUtc); } catch { }
            return b;
        }

        internal void Parse(IEnumerable<string> lines, DateTime nowUtc)
        {
            foreach (string line in lines)
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                DateTime t;
                if (!DateTime.TryParse(line.Substring(tab + 1), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) continue;
                if ((nowUtc - t).TotalDays > KeepDays) continue;   // old keys go, so the file stays small
                Sent[line.Substring(0, tab)] = t;
            }
        }

        internal string Text()
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, DateTime> k in Sent)
                sb.Append(k.Key.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ")).Append('\t').Append(k.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Append("\r\n");
            return sb.ToString();
        }

        public void Save()
        {
            try { Directory.CreateDirectory(Config.Dir); File.WriteAllText(FilePath, Text()); } catch { }
        }

        public void MarkSent(AlertItem a, DateTime nowUtc)
        {
            foreach (string k in a.Keys) Sent[k] = nowUtc;
            Pending.RemoveAll(delegate(FinishedRun r) { return Sent.ContainsKey("f:" + r.Url); });
        }
    }

    public static class Alerts
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // The toast: a click opens url; the attribution line names the widget (Windows shows PowerShell as the app).
        public static string ToastXml(string title, string text, string url)
        {
            return "<toast activationType=\"protocol\" launch=\"" + SecurityElement.Escape(url ?? "") + "\"><visual><binding template=\"ToastGeneric\"><text>" +
                SecurityElement.Escape(title ?? "") + "</text><text>" + SecurityElement.Escape(text ?? "") + "</text><text placement=\"attribution\">CI Widget</text></binding></visual></toast>";
        }

        // 1 round's new failed runs go on the list to tell (while alerts and failed-run alerts are on).
        public static void Collect(Snapshot s, Settings st, AlertBook book)
        {
            if (!st.Alerts || !st.AlertFailed) return;
            foreach (FinishedRun r in s.Finished)
            {
                if (!r.Failed || r.Url.Length == 0 || book.Sent.ContainsKey("f:" + r.Url)) continue;
                bool known = false;
                foreach (FinishedRun p in book.Pending) if (p.Url == r.Url) known = true;
                if (!known) book.Pending.Add(r);
            }
            while (book.Pending.Count > AlertBook.MaxPending) book.Pending.RemoveAt(0);
        }

        // The notifications due now. A queue alert re-arms once the oldest wait drops under the lowest threshold;
        // while snoozed nothing is due (a long queue and failed runs wait until the snooze ends).
        public static List<AlertItem> Due(Snapshot s, Config cfg, Settings st, AlertBook book, DateTime nowUtc)
        {
            List<AlertItem> due = new List<AlertItem>();
            bool fresh = s.TakenUtc != DateTime.MinValue && (nowUtc - s.TakenUtc).TotalSeconds <= Math.Max(180, cfg.PollSeconds * 4);
            bool anyOk = false; foreach (AccountHealth a in s.Accounts) if (a.Ok) anyOk = true;
            fresh = fresh && anyOk;
            double waitMin = s.QueuedCount > 0 && s.OldestQueuedUtc != DateTime.MinValue ? (nowUtc - s.OldestQueuedUtc).TotalMinutes : 0;
            if (fresh && (st.AlertQueue.Count == 0 || waitMin < st.AlertQueue[0]))
            {
                List<string> rearm = new List<string>();
                foreach (string k in book.Sent.Keys) if (k.StartsWith("q:", StringComparison.Ordinal)) rearm.Add(k);
                foreach (string k in rearm) book.Sent.Remove(k);
            }
            if (!st.Alerts || st.Snoozed(nowUtc)) return due;

            if (fresh)
            {
                List<string> crossed = new List<string>();
                int top = 0;
                foreach (int t in st.AlertQueue) if (waitMin >= t) { crossed.Add("q:" + t.ToString(Inv)); top = t; }
                if (top > 0 && !book.Sent.ContainsKey("q:" + top.ToString(Inv)))
                {
                    AlertItem a = new AlertItem();
                    a.Keys = crossed;
                    a.Title = "CI queue: a run has waited " + Model.Elapsed(TimeSpan.FromMinutes(waitMin));
                    int repos = s.Queues.Count;
                    a.Text = Model.Count(s.QueuedCount, "run", "runs") + " queued" + (repos > 1 ? " in " + Model.Count(repos, "repo", "repos") : "") + " (alert at " + Minutes(top) + ").";
                    QueueRow oldest = null;
                    foreach (QueueRow q in s.Queues) if (q.Count > 0 && q.OldestUtc != DateTime.MinValue && (oldest == null || q.OldestUtc < oldest.OldestUtc)) oldest = q;
                    a.Url = oldest != null ? oldest.Url : Program.HomeUrl;
                    due.Add(a);
                }
            }

            if (st.AlertFailed && book.Pending.Count > 0)
            {
                if (book.Pending.Count <= 3)
                    foreach (FinishedRun r in book.Pending) due.Add(FailedAlert(r));
                else
                {
                    // A burst (a broken main, a held queue after a snooze) is 1 notification, not 10.
                    AlertItem a = new AlertItem();
                    List<string> names = new List<string>();
                    foreach (FinishedRun r in book.Pending) { a.Keys.Add("f:" + r.Url); if (names.Count < 3) names.Add(r.RepoShort + " · " + r.Workflow); }
                    a.Title = book.Pending.Count.ToString(Inv) + " CI runs failed";
                    a.Text = string.Join(", ", names.ToArray()) + " and " + Model.Count(book.Pending.Count - names.Count, "more", "more") + ".";
                    a.Url = book.Pending[book.Pending.Count - 1].Url;
                    due.Add(a);
                }
            }
            return due;
        }

        public static AlertItem FailedAlert(FinishedRun r)
        {
            AlertItem a = new AlertItem();
            a.Keys.Add("f:" + r.Url);
            a.Title = "CI failed: " + r.RepoShort + " · " + r.Workflow;
            List<string> jobs = r.FailedJobs;
            string where = r.Branch.Length > 0 ? r.Branch + ": " : "";
            if (jobs.Count == 0) a.Text = (r.Branch.Length > 0 ? "On " + r.Branch + "." : "The run failed.");
            else
            {
                List<string> shown = jobs.Count > 3 ? jobs.GetRange(0, 2) : jobs;
                a.Text = where + string.Join(", ", shown.ToArray()) + (jobs.Count > shown.Count ? " and " + (jobs.Count - shown.Count).ToString(Inv) + " more" : "") + " failed.";
            }
            a.Url = r.Url;
            return a;
        }

        // "15 min", "30 min", "1 h", "2 h"
        public static string Minutes(int m)
        {
            return m < 60 ? m.ToString(Inv) + " min" : (m % 60 == 0 ? (m / 60).ToString(Inv) + " h" : Model.Elapsed(TimeSpan.FromMinutes(m)));
        }

        // The Alerts menu item: "Alerts: on (queue 30 min, 1 h; failed runs)" or "Alerts: off".
        public static string MenuHeader(Settings st)
        {
            if (!st.Alerts) return "Alerts: off";
            List<string> parts = new List<string>();
            if (st.AlertQueue.Count > 0)
            {
                List<string> at = new List<string>();
                foreach (int m in st.AlertQueue) at.Add(Minutes(m));
                parts.Add("queue " + string.Join(", ", at.ToArray()));
            }
            if (st.AlertFailed) parts.Add("failed runs");
            return parts.Count == 0 ? "Alerts: on" : "Alerts: on (" + string.Join("; ", parts.ToArray()) + ")";
        }

        // The test notification's second line, naming what the user will be told about.
        public static string TestText(Settings st)
        {
            List<string> parts = new List<string>();
            if (st.AlertQueue.Count > 0)
            {
                List<string> at = new List<string>();
                foreach (int m in st.AlertQueue) at.Add(Minutes(m));
                parts.Add("when a run has queued " + string.Join(" or ", at.ToArray()));
            }
            if (st.AlertFailed) parts.Add("when a run fails");
            return parts.Count == 0 ? "You will be told about nothing yet: pick a threshold in the Alerts menu." : "You will be told " + string.Join(" and ", parts.ToArray()) + ".";
        }

        // When a snooze ends: "1h" in 1 hour; "morning" 08:00 local tomorrow (today when it is still before 05:00);
        // anything else ends it (MinValue).
        public static DateTime SnoozeUntil(string choice, DateTime nowUtc)
        {
            if (choice == "1h") return nowUtc.AddHours(1);
            if (choice == "morning")
            {
                DateTime l = nowUtc.ToLocalTime();
                DateTime day = l.Hour < 5 ? l.Date : l.Date.AddDays(1);
                return DateTime.SpecifyKind(day.AddHours(8), DateTimeKind.Local).ToUniversalTime();
            }
            return DateTime.MinValue;
        }

        // "today 21:30", "tomorrow 08:00", "Wed 19:00" (24-hour, like the rest of the card).
        public static string FormatSnoozeEnd(DateTime untilUtc, DateTime nowUtc)
        {
            DateTime l = DateTime.SpecifyKind(untilUtc, DateTimeKind.Utc).ToLocalTime();
            DateTime today = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc).ToLocalTime().Date;
            string hm = l.ToString("HH:mm", Inv);
            if (l.Date == today) return "today " + hm;
            if (l.Date == today.AddDays(1)) return "tomorrow " + hm;
            return l.ToString("ddd HH:mm", Inv);
        }
    }
}
