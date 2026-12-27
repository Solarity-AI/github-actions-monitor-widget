// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for Windows - the data model: jobs, machines, queues, and the pure functions that build them.
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CiWidget
{
    public enum MachineState { Busy, Idle, Offline, Unknown }

    // 1 job that runs, or waits inside a run that already started.
    public sealed class JobRow
    {
        public string Account = "", Repo = "", Workflow = "", Job = "", Branch = "", Event = "", Url = "", Runner = "";
        public string Status = "in_progress";      // in_progress or queued
        public string Step = "";                    // the step that runs now, "" when unknown
        public int StepIndex, StepCount;            // 1-based index of the running step, of all steps
        public int Pr;                              // pull request number, 0 when none
        public DateTime StartedUtc = DateTime.MinValue, CreatedUtc = DateTime.MinValue;
        public string Labels = "";                  // runs-on labels, comma separated
        public string RegisteredHost = "";
        public long RunnerId;
        public string Machine = "";                 // filled by Model.BuildMachines
        public string UpdatedAt = "";               // the run's updated_at: a change means its jobs changed
        public DateTime ReadUtc = DateTime.MinValue;   // the last good read of its repo; MinValue: the snapshot's TakenUtc
        public bool Old;                            // the last read of its repo failed: these are its last known jobs

        internal JobRow Copy() { return (JobRow)MemberwiseClone(); }
        public bool Running { get { return Status == "in_progress"; } }
        public string RepoShort { get { int i = Repo.IndexOf('/'); return i >= 0 ? Repo.Substring(i + 1) : Repo; } }
    }

    // A job of a run that finished: when it was queued, started and ended, and how it ended.
    public sealed class FinishedJob
    {
        public long Id;   // GitHub's job id: the history counts a job once
        public string Name = "", Conclusion = "", Runner = "", Labels = "";
        public DateTime CreatedUtc = DateTime.MinValue, StartedUtc = DateTime.MinValue, CompletedUtc = DateTime.MinValue;
        public bool Failed { get { return Conclusion == "failure" || Conclusion == "timed_out"; } }
    }

    // A run the widget saw running and then saw end (read once, from its jobs, when it left the running list).
    public sealed class FinishedRun
    {
        public long Id;
        public string Account = "", Repo = "", Workflow = "", Branch = "", Url = "";
        public string Conclusion = "";   // failure (a job failed or timed out), cancelled or success
        public DateTime CompletedUtc = DateTime.MinValue;
        public List<FinishedJob> Jobs = new List<FinishedJob>();
        public bool Failed { get { return Conclusion == "failure"; } }
        public string RepoShort { get { int i = Repo.IndexOf('/'); return i >= 0 ? Repo.Substring(i + 1) : Repo; } }
        public List<string> FailedJobs { get { List<string> l = new List<string>(); foreach (FinishedJob j in Jobs) if (j.Failed) l.Add(j.Name); return l; } }
    }

    // Queued runs of 1 repo: a count and the oldest wait, never a row per run.
    public sealed class QueueRow
    {
        public string Repo = "", Url = "";
        public int Count;
        public DateTime OldestUtc = DateTime.MinValue;
        public DateTime ReadUtc = DateTime.MinValue;   // as JobRow.ReadUtc and Old, for the repo's queue
        public bool Old;

        internal QueueRow Copy() { return (QueueRow)MemberwiseClone(); }
        public string RepoShort { get { int i = Repo.IndexOf('/'); return i >= 0 ? Repo.Substring(i + 1) : Repo; } }
    }

    public sealed class RunnerInfo
    {
        public string Name = "", Status = "";       // online or offline
        public bool Busy;
        public long Id;
        public string Host = "", Scope = "";
        public HashSet<string> Labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Runner ids are local to a repository or organization, never unique across the whole account.
        public string Key { get { return Scope + "|" + (Id > 0 ? "id:" + Id : "name:" + Name); } }
        public bool AppliesTo(string repo)
        {
            return Scope.Length == 0 || (Scope.EndsWith("/", StringComparison.Ordinal)
                ? repo.StartsWith(Scope, StringComparison.OrdinalIgnoreCase)
                : string.Equals(repo, Scope, StringComparison.OrdinalIgnoreCase));
        }
    }

    public sealed class MachineView
    {
        public string Name = "", Code = "";
        public MachineState State = MachineState.Unknown;
        public List<JobRow> Jobs = new List<JobRow>();
        public int RunnersOnline, RunnersTotal, RunnersBusy, Queued;
        public DateTime OldestUtc = DateTime.MinValue, OldestReadUtc = DateTime.MinValue;   // the longest wait and when it was read
        // No online runner. When no runner list could be read (0 of 0), a running job proves its runner is online.
        public bool NeedsAttention { get { return !Cloud && !Waiting && RunnersOnline == 0 && (RunnersTotal > 0 || Jobs.Count == 0); } }

        public string Availability
        {
            get { return Cloud ? Model.Count(Jobs.Count, "job running", "jobs running")
                               : Waiting ? Model.Count(Jobs.Count, "job starting", "jobs starting")
                               : RunnersOnline + " of " + RunnersTotal + " online"; }
        }
        public string QueueText(DateTime now)
        {
            DateTime end = OldestReadUtc != DateTime.MinValue && OldestReadUtc < now ? OldestReadUtc : now;
            string age = Queued > 0 && OldestUtc == DateTime.MinValue ? "unknown"
                : (OldestUtc == DateTime.MinValue ? 0 : Math.Max(0, (int)(end - OldestUtc).TotalMinutes)) + " min";
            return Queued + " queued · oldest " + age;
        }
        public string Summary(DateTime now)
        {
            return Availability + (Cloud || Waiting ? "" : " · " + RunnersBusy + " busy") + " · " + QueueText(now)
                + (NeedsAttention ? " · Needs attention" : "");
        }
        public bool Configured;                     // listed in the config (shown even with nothing running)
        public bool Cloud;                          // GitHub-hosted runners
        public bool Waiting;                        // jobs with no runner assigned yet
    }

    public sealed class AccountHealth
    {
        public string Name = "", Error = "";
        public int Remaining = -1, Limit = -1, CallsLastHour;
        public DateTime ResetUtc = DateTime.MinValue;
        public bool Ok { get { return Error.Length == 0; } }
    }

    public sealed class Snapshot
    {
        public DateTime TakenUtc = DateTime.MinValue;   // MinValue = nothing read yet
        public List<JobRow> Jobs = new List<JobRow>();
        public List<QueueRow> Queues = new List<QueueRow>();
        public List<MachineView> Machines = new List<MachineView>();
        public List<AccountHealth> Accounts = new List<AccountHealth>();
        public List<FinishedRun> Finished = new List<FinishedRun>();   // runs that ended since the last round
        // Runs GitHub lists as completed in the last 24 hours (run id → when it ended), read every RecentEveryMin minutes,
        // so "Done 24h" and "Failed 24h" cover the whole 24 h, not only what this widget saw end since it started.
        public Dictionary<long, DateTime> RecentDone = new Dictionary<long, DateTime>(), RecentFailed = new Dictionary<long, DateTime>();
        public int ReposWatched;
        public bool PartialQueue;
        public string Note = "";                       // a line for the card, e.g. "Slowed down: 800 API calls left"
        public bool PlannedNote;                       // the note is the widget's own pace (slowed, paused), not a fault
        public int WaitSec;                            // the wait chosen after this round; 0 = none: poll_seconds
        public DateTime PausedUntilUtc = DateTime.MinValue;   // the planned pause's end; MinValue = not paused

        // Old data: no new round for 2 minutes after the wait the widget chose, or nothing read yet.
        public bool Stale(Config cfg, DateTime now)
        {
            return TakenUtc == DateTime.MinValue || (now - TakenUtc).TotalSeconds > (WaitSec > 0 ? WaitSec : cfg.PollSeconds) + 120;
        }

        // Data that is only old: an account can still read GitHub. Every cell stays as it was; the running cell says so (#354).
        public bool OnlyOld(Config cfg, DateTime now)
        {
            if (TakenUtc == DateTime.MinValue || !Stale(cfg, now)) return false;
            foreach (AccountHealth a in Accounts) if (a.Ok) return true;
            return Accounts.Count == 0;
        }

        // Where a wait or a run time ends: at the last good read, never now, so old data can't grow into a warning.
        public DateTime AsOf(DateTime readUtc, DateTime now)
        {
            DateTime t = readUtc != DateTime.MinValue ? readUtc : TakenUtc;
            return t != DateTime.MinValue && t < now ? t : now;
        }

        public TimeSpan RunTime(JobRow j, DateTime now) { return Span(j.StartedUtc, AsOf(j.ReadUtc, now)); }
        public TimeSpan Wait(QueueRow q, DateTime now) { return q == null ? TimeSpan.Zero : Span(q.OldestUtc, AsOf(q.ReadUtc, now)); }

        static TimeSpan Span(DateTime from, DateTime to) { return from == DateTime.MinValue || to < from ? TimeSpan.Zero : to - from; }

        // The queue with the longest wait, null when no wait is known; readOnly: only repos whose last read worked.
        public QueueRow LongestQueue(DateTime now, bool readOnly)
        {
            QueueRow top = null;
            foreach (QueueRow q in Queues)
                if (q.Count > 0 && q.OldestUtc != DateTime.MinValue && !(readOnly && q.Old) && (top == null || Wait(q, now) > Wait(top, now))) top = q;
            return top;
        }

        // "until 14:32" (local time) during a planned pause, else "".
        public string PausedText { get { return PausedUntilUtc == DateTime.MinValue ? "" : "until " + PausedUntilUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture); } }

        public int RunningCount { get { int n = 0; foreach (JobRow j in Jobs) if (j.Running) n++; return n; } }
        public int QueuedCount { get { int n = 0; foreach (QueueRow q in Queues) n += q.Count; return n; } }
        public string FirstError
        {
            get { foreach (AccountHealth a in Accounts) if (!a.Ok) return a.Name + ": " + a.Error; return ""; }
        }
    }

    public sealed class MachineRule
    {
        public string Name = "", Code = "";
        public List<string> Patterns = new List<string>(), Prefixes = new List<string>(), Aliases = new List<string>();
        public List<string> Former = new List<string>();
        public bool Mac;

        public bool MatchesHost(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string host = value.Trim();
            if (Same(host)) return true;
            return Same(Regex.Replace(host, @"\s+(PC|Mac|desktop|laptop|host)$", "", RegexOptions.IgnoreCase));
        }

        bool Same(string value)
        {
            return string.Equals(Name, value, StringComparison.OrdinalIgnoreCase) ||
                   Aliases.Exists(delegate(string a) { return string.Equals(a, value, StringComparison.OrdinalIgnoreCase); });
        }

        public bool MatchesPrefix(string name)
        {
            // The fleet file uses literal prefixes. A host id alone must end at a token boundary.
            foreach (string p in Prefixes) if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            if (HostPrefix(name, Name)) return true;
            foreach (string a in Aliases) if (HostPrefix(name, a)) return true;
            return false;
        }

        static bool HostPrefix(string name, string host)
        {
            return host.Length > 0 && name.StartsWith(host, StringComparison.OrdinalIgnoreCase)
                && (name.Length == host.Length || "-_ .".IndexOf(name[host.Length]) >= 0);
        }
    }

    public static class Model
    {
        public const string CloudName = "GitHub cloud", CloudCode = "GH", WaitingName = "Waiting for a runner", WaitingCode = "WT", OtherName = "Unknown machine";
        static readonly Regex CloudLabelRx = new Regex(@"^(ubuntu|windows|macos)-(latest|slim|\d)[\w.-]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // "build-pc-*" style patterns: * = any run of characters, ? = 1 character, case-insensitive, whole name.
        public static bool Glob(string pattern, string text)
        {
            if (pattern == null || text == null) return false;
            string rx = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(text, rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        // GitHub's own runners are named "GitHub Actions 12" (or "Hosted Agent" on older images).
        public static bool IsCloudRunner(string runner)
        {
            if (string.IsNullOrEmpty(runner)) return false;
            return runner.StartsWith("GitHub Actions", StringComparison.OrdinalIgnoreCase) || runner.StartsWith("Hosted Agent", StringComparison.OrdinalIgnoreCase);
        }

        // Standard GitHub-hosted labels identify a cloud job even before GitHub assigns a runner_name.
        // Any self-hosted label cancels cloud matching, because self-hosted runners may also carry OS labels.
        public static bool IsCloudLabels(ICollection<string> labels)
        {
            if (labels == null || labels.Count == 0) return false;
            bool hosted = false;
            foreach (string raw in labels)
            {
                string s = (raw ?? "").Trim();
                if (string.Equals(s, "self-hosted", StringComparison.OrdinalIgnoreCase)) return false;
                if (CloudLabelRx.IsMatch(s)) hosted = true;
            }
            return hosted;
        }

        // A 2-letter code for the pill: the rule's own, else the first 2 letters (or initials of 2 words).
        public static string CodeFor(string name, List<MachineRule> rules)
        {
            foreach (MachineRule r in rules) if (r.Name == name && r.Code.Length > 0) return r.Code.ToUpperInvariant();
            if (name == CloudName) return CloudCode;
            if (name == WaitingName) return WaitingCode;
            string[] words = Regex.Split(name.Trim(), "[^A-Za-z0-9]+");
            List<string> w = new List<string>();
            foreach (string s in words) if (s.Length > 0) w.Add(s);
            if (w.Count >= 2) return (w[0].Substring(0, 1) + w[1].Substring(0, 1)).ToUpperInvariant();
            if (w.Count == 1) return (w[0].Length >= 2 ? w[0].Substring(0, 2) : w[0]).ToUpperInvariant();
            return "??";
        }

        // Groups running jobs by machine and decides each machine's state. Configured machines always appear (in config
        // order); the others follow by job count. Runner lists, when readable, tell idle from offline.
        public static List<MachineView> BuildMachines(List<JobRow> jobs, List<MachineRule> rules, List<RunnerInfo> runners)
        {
            Dictionary<string, MachineView> by = new Dictionary<string, MachineView>(StringComparer.OrdinalIgnoreCase);
            List<MachineView> order = new List<MachineView>();
            foreach (MachineRule r in rules)
            {
                if (by.ContainsKey(r.Name)) continue;
                MachineView mv = new MachineView(); mv.Name = r.Name; mv.Code = CodeFor(r.Name, rules); mv.Configured = true;
                by[r.Name] = mv; order.Add(mv);
            }
            List<MachineView> extra = new List<MachineView>();
            Func<string, MachineView> row = delegate(string name)
            {
                MachineView m;
                if (!by.TryGetValue(name, out m))
                {
                    m = new MachineView { Name = name, Code = CodeFor(name, rules), Cloud = name == CloudName, Waiting = name == WaitingName };
                    by.Add(name, m); extra.Add(m);
                }
                return m;
            };
            MachineIndex index = new MachineIndex(rules);
            if (runners != null)
                foreach (RunnerInfo ri in runners)
                {
                    MachineView m = row(index.Register(ri));
                    m.RunnersTotal++;
                    if (ri.Status == "online") m.RunnersOnline++;
                    if (ri.Busy) m.RunnersBusy++;
                }
            foreach (JobRow j in jobs)
            {
                j.Machine = index.Resolve(j);
                MachineView mv = row(j.Machine);
                if (j.Running) mv.Jobs.Add(j);
                else
                {
                    mv.Queued++;
                    if (j.CreatedUtc != DateTime.MinValue && (mv.OldestUtc == DateTime.MinValue || Longer(j.CreatedUtc, j.ReadUtc, mv.OldestUtc, mv.OldestReadUtc)))
                    { mv.OldestUtc = j.CreatedUtc; mv.OldestReadUtc = j.ReadUtc; }
                }
            }
            foreach (MachineView mv in by.Values)
            {
                if (mv.RunnersTotal > 0 && mv.RunnersOnline == 0) mv.State = MachineState.Offline;
                else if (mv.Jobs.Count > 0 || mv.RunnersBusy > 0) mv.State = MachineState.Busy;
                else mv.State = mv.RunnersOnline > 0 ? MachineState.Idle : MachineState.Unknown;
                mv.Jobs.Sort(delegate(JobRow a, JobRow b) { return a.StartedUtc.CompareTo(b.StartedUtc); });   // longest-running first
            }
            extra.Sort(delegate(MachineView a, MachineView b)
            {
                if (a.Cloud != b.Cloud) return a.Cloud ? 1 : -1;   // GitHub cloud last
                if (a.Waiting != b.Waiting) return a.Waiting ? 1 : -1;   // Waiting right before GitHub cloud
                int c = b.Jobs.Count.CompareTo(a.Jobs.Count);
                return c != 0 ? c : CompareNames(a.Name, b.Name);
            });
            order.AddRange(extra);
            UniqueCodes(order, rules);
            return order;
        }

        // The first wait is longer than the second, each up to its own read (no read time known: the one that began first).
        static bool Longer(DateTime from, DateTime read, DateTime from2, DateTime read2)
        {
            return read == DateTime.MinValue || read2 == DateTime.MinValue ? from < from2 : read - from > read2 - from2;
        }

        // Machine names in the same order as the GNOME and macOS ports (TC-284): lower-cased, then compared code unit by
        // code unit. OrdinalIgnoreCase upper-cases instead, which puts "_" after the letters, not before them.
        public static int CompareNames(string a, string b)
        {
            return string.CompareOrdinal((a ?? "").ToLowerInvariant(), (b ?? "").ToLowerInvariant());
        }

        // Every cell gets its own code (TC-141). Codes set in the config and GitHub cloud's are kept; a derived code that is
        // taken becomes the name's first letter with a later one ("lab-pc" -> "LA"), else with a digit. Configured machines
        // pick first, then the rest by name, so a code does not change while the same machines are busy.
        static void UniqueCodes(List<MachineView> machines, List<MachineRule> rules)
        {
            HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            used.Add(CloudCode);
            foreach (MachineRule r in rules)
                if (r.Code.Length > 0) { used.Add(r.Code.ToUpperInvariant()); own.Add(r.Name); }
            List<MachineView> derived = new List<MachineView>(), rest = new List<MachineView>();
            foreach (MachineView mv in machines)
            {
                if (mv.Name == CloudName || own.Contains(mv.Name)) continue;
                (mv.Configured ? derived : rest).Add(mv);
            }
            rest.Sort(delegate(MachineView a, MachineView b) { return CompareNames(a.Name, b.Name); });
            derived.AddRange(rest);
            foreach (MachineView mv in derived)
            {
                mv.Code = FreeCode(mv.Name, mv.Code, used);
                used.Add(mv.Code);
            }
        }

        static string FreeCode(string name, string code, HashSet<string> used)
        {
            if (!used.Contains(code)) return code;
            string letters = Regex.Replace(name.ToUpperInvariant(), "[^A-Z0-9]", "");
            if (letters.Length == 0) return code;
            string first = letters.Substring(0, 1);
            for (int i = 1; i < letters.Length; i++) if (!used.Contains(first + letters[i])) return first + letters[i];
            for (int d = 2; d <= 9; d++) if (!used.Contains(first + d.ToString(CultureInfo.InvariantCulture))) return first + d.ToString(CultureInfo.InvariantCulture);
            return code;
        }

        // ---------------------------------------------------------------- GitHub JSON -> rows
        public static DateTime Time(object v)
        {
            string s = v as string;
            DateTime t;
            if (s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) return t;
            return DateTime.MinValue;
        }

        // The run's own conclusion as failure, cancelled or success-like; a run without one keeps what its jobs say.
        public static string RunConclusion(string run, string fromJobs)
        {
            if (run == "failure" || run == "timed_out" || run == "startup_failure") return "failure";
            if (run == "cancelled") return "cancelled";
            return string.IsNullOrEmpty(run) ? fromJobs : run;
        }

        // A finished run from its /jobs answer; null while any job is not completed yet (a re-run, a late job).
        public static FinishedRun FromFinishedJobs(Dictionary<string, object> resp, JobRow run, long id)
        {
            object[] jobs = Json.Get(resp, "jobs") as object[];
            if (jobs == null || jobs.Length == 0) return null;
            FinishedRun f = new FinishedRun();
            f.Id = id; f.Account = run.Account; f.Repo = run.Repo; f.Workflow = run.Workflow; f.Branch = run.Branch; f.Url = run.Url;
            bool failed = false, cancelled = false;
            foreach (object o in jobs)
            {
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null) continue;
                if (Json.Str(d, "status") != "completed") return null;
                FinishedJob j = new FinishedJob();
                j.Id = Json.Long(d, "id");
                j.Name = Json.Str(d, "name"); j.Conclusion = Json.Str(d, "conclusion"); j.Runner = Json.Str(d, "runner_name");
                j.CreatedUtc = Time(Json.Get(d, "created_at")); j.StartedUtc = Time(Json.Get(d, "started_at")); j.CompletedUtc = Time(Json.Get(d, "completed_at"));
                object[] labels = Json.Get(d, "labels") as object[];
                if (labels != null) { List<string> l = new List<string>(); foreach (object x in labels) if (x is string) l.Add((string)x); j.Labels = string.Join(",", l.ToArray()); }
                if (j.Failed) failed = true;
                if (j.Conclusion == "cancelled") cancelled = true;
                if (j.CompletedUtc > f.CompletedUtc) f.CompletedUtc = j.CompletedUtc;
                f.Jobs.Add(j);
            }
            f.Conclusion = failed ? "failure" : cancelled ? "cancelled" : "success";
            return f;
        }

        // 1 run from /actions/runs into its base row (the job fields come later).
        public static JobRow FromRun(Dictionary<string, object> run, string account, string repo)
        {
            JobRow j = new JobRow();
            j.Account = account; j.Repo = repo;
            j.Workflow = Json.Str(run, "name");
            if (j.Workflow.Length == 0) j.Workflow = Json.Str(run, "display_title");
            j.Branch = Json.Str(run, "head_branch");
            j.Event = Json.Str(run, "event");
            j.Url = Json.Str(run, "html_url");
            j.Status = Json.Str(run, "status");
            j.CreatedUtc = Time(Json.Get(run, "created_at"));
            j.StartedUtc = Time(Json.Get(run, "run_started_at"));
            j.UpdatedAt = Json.Str(run, "updated_at");
            object[] prs = Json.Get(run, "pull_requests") as object[];
            if (prs != null && prs.Length > 0) j.Pr = Json.Int(prs[0] as Dictionary<string, object>, "number");
            return j;
        }

        // The jobs of 1 run that are not done yet, each a row with its runner and running step.
        public static List<JobRow> FromJobs(Dictionary<string, object> resp, JobRow run)
        {
            List<JobRow> list = new List<JobRow>();
            object[] jobs = Json.Get(resp, "jobs") as object[];
            if (jobs == null) return list;
            foreach (object o in jobs)
            {
                Dictionary<string, object> job = o as Dictionary<string, object>;
                if (job == null) continue;
                string st = Json.Str(job, "status");
                if (st == "completed") continue;
                JobRow j = new JobRow();
                j.Account = run.Account; j.Repo = run.Repo; j.Workflow = run.Workflow; j.Branch = run.Branch; j.Event = run.Event; j.Pr = run.Pr;
                j.Job = Json.Str(job, "name");
                j.Url = Json.Str(job, "html_url"); if (j.Url.Length == 0) j.Url = run.Url;
                j.Status = st == "in_progress" ? "in_progress" : "queued";
                j.Runner = Json.Str(job, "runner_name");
                j.RunnerId = Json.Long(job, "runner_id");
                j.RegisteredHost = Json.Str(job, "machine");
                if (j.RegisteredHost.Length == 0) j.RegisteredHost = Json.Str(job, "runner_machine");
                j.StartedUtc = Time(Json.Get(job, "started_at"));
                if (j.StartedUtc == DateTime.MinValue) j.StartedUtc = run.StartedUtc;
                j.CreatedUtc = Time(Json.Get(job, "created_at")); if (j.CreatedUtc == DateTime.MinValue) j.CreatedUtc = run.CreatedUtc;
                object[] labels = Json.Get(job, "labels") as object[];
                if (labels != null) { List<string> l = new List<string>(); foreach (object x in labels) if (x is string) l.Add((string)x); j.Labels = string.Join(",", l.ToArray()); }
                object[] steps = Json.Get(job, "steps") as object[];
                if (steps != null)
                {
                    j.StepCount = steps.Length;
                    for (int i = 0; i < steps.Length; i++)
                    {
                        Dictionary<string, object> s = steps[i] as Dictionary<string, object>;
                        if (s != null && Json.Str(s, "status") == "in_progress") { j.StepIndex = i + 1; j.Step = Json.Str(s, "name"); break; }
                    }
                    if (j.StepIndex == 0)   // between steps: the next one not yet done
                        for (int i = 0; i < steps.Length; i++)
                        {
                            Dictionary<string, object> s = steps[i] as Dictionary<string, object>;
                            if (s != null && Json.Str(s, "status") != "completed") { j.StepIndex = i + 1; j.Step = Json.Str(s, "name"); break; }
                        }
                }
                list.Add(j);
            }
            return list;
        }

        // ---------------------------------------------------------------- text
        public static string Elapsed(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t.TotalSeconds < 60) return ((int)t.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s";
            if (t.TotalMinutes < 60) return ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min";
            if (t.TotalHours < 24) return ((int)t.TotalHours).ToString(CultureInfo.InvariantCulture) + " h " + t.Minutes.ToString(CultureInfo.InvariantCulture) + " min";
            return ((int)t.TotalDays).ToString(CultureInfo.InvariantCulture) + " d " + t.Hours.ToString(CultureInfo.InvariantCulture) + " h";
        }

        // The first n characters as the reader sees them (text elements), never half an emoji or an accent alone.
        public static string FirstChars(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringInfo si = new StringInfo(s);
            return si.LengthInTextElements <= n ? s : si.SubstringByTextElements(0, n);
        }

        // The 1-3 word cause of a failed read, for the pill beside its "!": what the owner does next differs
        // (sign in again, wait for the limit, check the network), so the pill says which.
        public static string ErrorCause(string error)
        {
            string e = (error ?? "").ToLowerInvariant();
            if (e.Length == 0) return "";
            if (e.Contains("401") || e.Contains("bad credentials") || e.Contains("token") || e.Contains("sign")) return "signed out";
            if (e.Contains("rate limit") || e.Contains("429") || e.Contains("403")) return "rate limit";
            if (e.Contains("nameresolution") || e.Contains("connectfailure") || e.Contains("timeout") || e.Contains("timed out")
                || e.Contains("no answer") || e.Contains("unreachable") || e.Contains("offline")) return "offline";
            return "error";
        }

        public static string Count(int n, string one, string many)
        {
            return n.ToString("N0", CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many);
        }

        // "main", "PR 4348" or "" for the second line of a job.
        public static string Where(JobRow j)
        {
            if (j.Pr > 0) return "PR " + j.Pr.ToString(CultureInfo.InvariantCulture);
            return j.Branch;
        }

        public static string StepText(JobRow j)
        {
            if (j.StepCount == 0) return "";
            string s = "step " + j.StepIndex.ToString(CultureInfo.InvariantCulture) + "/" + j.StepCount.ToString(CultureInfo.InvariantCulture);
            return j.Step.Length > 0 ? s + " " + j.Step : s;
        }

        // Sums and sorts queues: the longest wait first, empty queues dropped.
        public static List<QueueRow> SortQueues(List<QueueRow> q)
        {
            List<QueueRow> list = new List<QueueRow>();
            foreach (QueueRow r in q) if (r.Count > 0) list.Add(r);
            list.Sort(delegate(QueueRow a, QueueRow b)
            {
                int c = a.OldestUtc.CompareTo(b.OldestUtc);
                return c != 0 ? c : b.Count.CompareTo(a.Count);
            });
            return list;
        }

        // Queue colour level: 0 fine, 1 waiting long (> warn min), 2 stuck (> crit min).
        public static int QueueLevel(DateTime oldestUtc, DateTime nowUtc, int warnMin, int critMin)
        {
            return oldestUtc == DateTime.MinValue ? 0 : QueueLevel(nowUtc - oldestUtc, warnMin, critMin);
        }

        public static int QueueLevel(TimeSpan wait, int warnMin, int critMin)
        {
            return wait.TotalMinutes > critMin ? 2 : wait.TotalMinutes > warnMin ? 1 : 0;
        }
    }
}
