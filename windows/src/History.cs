// CI Widget for Windows - job history: how long finished jobs waited for a runner and ran, kept 15 days for the
// card's "Last 15 days" chart. C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CiWidget
{
    // 1 finished job: its GitHub id, when it ended, how long it waited for a runner and how long it ran.
    public struct HistRow
    {
        public long Id;
        public DateTime CompletedUtc;
        public int WaitSec, RunSec;
    }

    // 1 local day of the chart: how many jobs ended that day and their median wait and run time; Jobs 0 = no data.
    public sealed class TrendDay
    {
        public DateTime Day;   // local date, time 00:00
        public int Jobs;
        public int WaitMedSec, RunMedSec;
    }

    // The history file history.txt beside the config: 1 tab-separated line per job (id, end time, wait s, run s).
    // Like the AI usage widgets' history.json: 15 days kept, saved at most every 5 min and on Exit, written to a
    // temporary file first, and an unreadable file kept aside as history.txt.corrupt.
    public sealed class JobHistory
    {
        public const int KeepDays = 15, MaxRows = 20000, SaveEverySec = 300;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public readonly List<HistRow> Rows = new List<HistRow>();
        readonly HashSet<long> ids = new HashSet<long>();
        public bool Dirty;
        public DateTime SavedUtc = DateTime.MinValue;

        public static string DefaultPath { get { return Path.Combine(Config.Dir, "history.txt"); } }

        // A job counts once a runner took it and it ended: skipped jobs and jobs cancelled before a runner took them have
        // no wait or run time (GitHub still fills started_at for some of them, so the runner name decides). A job read again (a re-run, the same run seen twice) is counted once, by its id.
        public bool Add(FinishedJob j)
        {
            if (j == null || j.Id == 0 || ids.Contains(j.Id)) return false;
            if (j.Conclusion == "skipped" || j.Runner.Length == 0 || j.StartedUtc == DateTime.MinValue || j.CompletedUtc == DateTime.MinValue) return false;
            if (j.CompletedUtc < j.StartedUtc) return false;
            HistRow r = new HistRow();
            r.Id = j.Id; r.CompletedUtc = j.CompletedUtc;
            r.WaitSec = j.CreatedUtc == DateTime.MinValue || j.StartedUtc < j.CreatedUtc ? 0 : Sec(j.StartedUtc - j.CreatedUtc);
            r.RunSec = Sec(j.CompletedUtc - j.StartedUtc);
            Rows.Add(r); ids.Add(r.Id); Dirty = true;
            return true;
        }

        // Every job of every run that ended this round; true when 1 or more were new.
        public bool Add(Snapshot s)
        {
            bool added = false;
            if (s == null) return false;
            foreach (FinishedRun fr in s.Finished) foreach (FinishedJob j in fr.Jobs) if (Add(j)) added = true;
            return added;
        }

        static int Sec(TimeSpan t) { double v = t.TotalSeconds; return v <= 0 ? 0 : v >= int.MaxValue ? int.MaxValue : (int)v; }

        // Rows older than 15 days, dated after now (a clock that jumped back) or not readable are left out, and only
        // the newest 20,000 are kept. Returns how many lines could not be read.
        internal int Parse(IEnumerable<string> lines, DateTime nowUtc)
        {
            int bad = 0;
            Rows.Clear(); ids.Clear();
            foreach (string line in lines)
            {
                if (line.Length == 0) continue;
                string[] f = line.Split('\t');
                HistRow r = new HistRow();
                DateTime t;
                if (f.Length < 4 || !long.TryParse(f[0], NumberStyles.Integer, Inv, out r.Id) ||
                    !DateTime.TryParse(f[1], Inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t) ||
                    !int.TryParse(f[2], NumberStyles.Integer, Inv, out r.WaitSec) || !int.TryParse(f[3], NumberStyles.Integer, Inv, out r.RunSec) ||
                    r.WaitSec < 0 || r.RunSec < 0) { bad++; continue; }
                r.CompletedUtc = t;
                if (!Keep(r, nowUtc) || ids.Contains(r.Id)) continue;
                Rows.Add(r); ids.Add(r.Id);
            }
            Trim();
            return bad;
        }

        static bool Keep(HistRow r, DateTime nowUtc)
        {
            return r.CompletedUtc <= nowUtc.AddMinutes(5) && (nowUtc - r.CompletedUtc).TotalDays <= KeepDays;
        }

        void Trim()
        {
            if (Rows.Count <= MaxRows) return;
            Rows.Sort(delegate(HistRow a, HistRow b) { return a.CompletedUtc.CompareTo(b.CompletedUtc); });
            Rows.RemoveRange(0, Rows.Count - MaxRows);
            ids.Clear(); foreach (HistRow r in Rows) ids.Add(r.Id);
        }

        // The file's text, without the rows that are too old by now.
        internal string Text(DateTime nowUtc)
        {
            Rows.RemoveAll(delegate(HistRow r) { return !Keep(r, nowUtc); });
            Trim();
            ids.Clear(); foreach (HistRow r in Rows) ids.Add(r.Id);
            StringBuilder sb = new StringBuilder();
            foreach (HistRow r in Rows)
                sb.Append(r.Id.ToString(Inv)).Append('\t').Append(r.CompletedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", Inv)).Append('\t')
                  .Append(r.WaitSec.ToString(Inv)).Append('\t').Append(r.RunSec.ToString(Inv)).Append("\r\n");
            return sb.ToString();
        }

        public static JobHistory Load(string path, DateTime nowUtc)
        {
            JobHistory h = new JobHistory();
            h.SavedUtc = nowUtc;
            try
            {
                if (!File.Exists(path)) return h;
                string[] lines = File.ReadAllLines(path);
                int bad = h.Parse(lines, nowUtc);
                if (bad > 0 && h.Rows.Count == 0) KeepAside(path);   // nothing readable: keep it for a look, start a new one
            }
            catch { KeepAside(path); h.Rows.Clear(); h.ids.Clear(); }
            return h;
        }

        static void KeepAside(string path)
        {
            try { File.Copy(path, path + ".corrupt", true); } catch { }
        }

        // Writes a temporary file, then swaps it in, so a crash mid-write never leaves half a file.
        public bool Save(string path, DateTime nowUtc)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, Text(nowUtc), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                Dirty = false; SavedUtc = nowUtc;
                return true;
            }
            catch { return false; }
        }

        // Saves when something changed and the last save is 5 min old (or force, on Exit).
        public bool SaveIfDue(string path, DateTime nowUtc, bool force)
        {
            if (!Dirty) return false;
            if (!force && (nowUtc - SavedUtc).TotalSeconds < SaveEverySec) return false;
            return Save(path, nowUtc);
        }

        // The last 15 local days, oldest first, today last. utcOffset turns an end time into its local day.
        public List<TrendDay> Days(DateTime nowUtc, TimeSpan utcOffset)
        {
            DateTime today = (nowUtc + utcOffset).Date;
            Dictionary<DateTime, List<int>> waits = new Dictionary<DateTime, List<int>>(), runs = new Dictionary<DateTime, List<int>>();
            foreach (HistRow r in Rows)
            {
                DateTime d = (r.CompletedUtc + utcOffset).Date;
                if (d > today || (today - d).TotalDays >= KeepDays) continue;
                List<int> w; if (!waits.TryGetValue(d, out w)) { w = new List<int>(); waits[d] = w; runs[d] = new List<int>(); }
                w.Add(r.WaitSec); runs[d].Add(r.RunSec);
            }
            List<TrendDay> days = new List<TrendDay>();
            for (int i = KeepDays - 1; i >= 0; i--)
            {
                TrendDay td = new TrendDay(); td.Day = today.AddDays(-i);
                List<int> w;
                if (waits.TryGetValue(td.Day, out w)) { td.Jobs = w.Count; td.WaitMedSec = Median(w); td.RunMedSec = Median(runs[td.Day]); }
                days.Add(td);
            }
            return days;
        }

        public static int Median(List<int> v)
        {
            if (v == null || v.Count == 0) return 0;
            List<int> s = new List<int>(v); s.Sort();
            int n = s.Count;
            return n % 2 == 1 ? s[n / 2] : (int)(((long)s[n / 2 - 1] + s[n / 2]) / 2);
        }
    }
}
