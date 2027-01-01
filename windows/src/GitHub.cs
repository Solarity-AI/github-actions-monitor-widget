// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for Windows - reading GitHub: tokens from gh, conditional requests (ETag), the API budget, and the collector
// that turns repos, runs and jobs into a Snapshot. Only GET requests: the widget never changes anything on GitHub.
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;

namespace CiWidget
{
    public sealed class Fetch
    {
        public int Status;               // HTTP status; 0 = no answer (network)
        public object Body;              // parsed JSON (the cached copy on a 304)
        public bool FromCache;           // a 304: GitHub does not count it against the rate limit
        public int Remaining = -1, Limit = -1;
        public DateTime ResetUtc = DateTime.MinValue;
        public string Error = "";
        public bool Ok { get { return Status == 200 && Body != null; } }   // a 200 whose JSON can't be read is a failure
        public string Why { get { return Status == 0 ? (Error.Length > 0 ? Error : "no answer") : Status.ToString(CultureInfo.InvariantCulture) + (Error.Length > 0 ? " " + Error : ""); } }
    }

    public interface IFetcher
    {
        Fetch Get(string path);          // path after the API root, e.g. "/repos/o/r/actions/runs?status=queued"
        Fetch Get(string path, bool useCache);
        void Forget(string path);        // drops cached entries for path and everything under path/ or path?
        string Prepare();                // gets a token; returns "" or why it can't
    }

    // HTTPS client for 1 account. Keeps the last body and ETag per URL, so an unchanged answer costs no rate limit.
    public sealed class GitHubFetcher : IFetcher
    {
        sealed class Cached { public string ETag; public object Body; public DateTime LastUsedUtc; }
        public static readonly TimeSpan CacheMaxAge = TimeSpan.FromHours(1);
        const int MaxCacheEntries = 4000;
        readonly AccountConfig acct;
        readonly Dictionary<string, Cached> cache = new Dictionary<string, Cached>();
        public Func<DateTime> Clock;     // the time used for cache age checks; null = DateTime.UtcNow
        string token;
        DateTime tokenUtc = DateTime.MinValue;

        public GitHubFetcher(AccountConfig a) { acct = a; }

        DateTime NowUtc() { return Clock == null ? DateTime.UtcNow : Clock(); }

        void Prune(DateTime now)
        {
            if (cache.Count == 0) return;
            List<string> stale = null;
            foreach (KeyValuePair<string, Cached> kv in cache)
            {
                DateTime last = kv.Value.LastUsedUtc;
                TimeSpan age = now >= last ? now - last : last - now;
                if (age >= CacheMaxAge)
                {
                    if (stale == null) stale = new List<string>();
                    stale.Add(kv.Key);
                }
            }
            if (stale != null) foreach (string k in stale) cache.Remove(k);
        }

        void EvictOldest()
        {
            while (cache.Count > MaxCacheEntries)
            {
                string oldest = null;
                DateTime oldestUtc = DateTime.MaxValue;
                foreach (KeyValuePair<string, Cached> kv in cache)
                    if (oldest == null || kv.Value.LastUsedUtc < oldestUtc) { oldest = kv.Key; oldestUtc = kv.Value.LastUsedUtc; }
                if (oldest == null) break;
                cache.Remove(oldest);
            }
        }

        public void Forget(string path)
        {
            if (string.IsNullOrEmpty(path) || cache.Count == 0) return;
            string full = acct.Api + path;
            bool dir = full.EndsWith("/", StringComparison.Ordinal);
            List<string> drop = null;
            foreach (string k in cache.Keys)
            {
                bool hit = dir
                    ? k.StartsWith(full, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(k, full, StringComparison.OrdinalIgnoreCase)
                      || (k.Length > full.Length && k.StartsWith(full, StringComparison.OrdinalIgnoreCase) && (k[full.Length] == '/' || k[full.Length] == '?'));
                if (hit)
                {
                    if (drop == null) drop = new List<string>();
                    drop.Add(k);
                }
            }
            if (drop != null) foreach (string k in drop) cache.Remove(k);
        }

        static GitHubFetcher()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2
        }

        public string Prepare()
        {
            if (token != null && (DateTime.UtcNow - tokenUtc).TotalMinutes < 30) return "";
            string why;
            string t = Tokens.Read(acct, out why);
            if (t == null) { token = null; return why; }
            token = t; tokenUtc = DateTime.UtcNow;
            return "";
        }

        public Fetch Get(string path) { return Get(path, true); }

        public Fetch Get(string path, bool useCache)
        {
            Fetch f = new Fetch();
            string url = acct.Api + path;
            DateTime now = NowUtc();
            Prune(now);
            Cached c = null;
            if (useCache) cache.TryGetValue(url, out c);
            else cache.Remove(url);
            HttpWebResponse resp = null;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 15000; req.ReadWriteTimeout = 15000;
                req.UserAgent = "ci-widget";
                req.Accept = "application/vnd.github+json";
                req.Headers["X-GitHub-Api-Version"] = "2022-11-28";
                if (token != null) req.Headers["Authorization"] = "Bearer " + token;
                if (c != null && c.ETag != null) req.Headers["If-None-Match"] = c.ETag;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException wex) { resp = wex.Response as HttpWebResponse; if (resp == null) { f.Error = wex.Status.ToString(); return f; } }
                f.Status = (int)resp.StatusCode;
                ReadRate(resp, f);
                if (f.Status == 304 && c != null) { c.LastUsedUtc = now; f.Body = c.Body; f.FromCache = true; f.Status = 200; return f; }
                string text;
                using (Stream s = resp.GetResponseStream())
                using (StreamReader r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd();
                if (f.Status == 200)
                {
                    try { f.Body = Json.Parse(text); }
                    catch { f.Error = "unreadable answer"; return f; }   // Ok stays false: never read as "nothing running"
                    if (useCache)
                    {
                        string etag = resp.Headers["ETag"];
                        if (etag != null) { Cached n = new Cached(); n.ETag = etag; n.Body = f.Body; n.LastUsedUtc = now; cache[url] = n; }
                        if (cache.Count > MaxCacheEntries) EvictOldest();
                    }
                }
                else
                {
                    try { Dictionary<string, object> d = Json.Parse(text) as Dictionary<string, object>; f.Error = Json.Str(d, "message"); } catch { }
                    if (f.Status == 401) tokenUtc = DateTime.MinValue;   // read it again from gh next round; keep it for this one
                }
            }
            catch (Exception ex) { f.Error = ex.Message; }
            finally { if (resp != null) resp.Close(); }
            return f;
        }

        static void ReadRate(HttpWebResponse resp, Fetch f)
        {
            int n; long l;
            if (int.TryParse(resp.Headers["X-RateLimit-Remaining"], NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) f.Remaining = n;
            if (int.TryParse(resp.Headers["X-RateLimit-Limit"], NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) f.Limit = n;
            if (long.TryParse(resp.Headers["X-RateLimit-Reset"], NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                f.ResetUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(l);
        }
    }

    // Tokens come from the GitHub CLI (gh auth token) or an environment variable, at run time, into memory only.
    public static class Tokens
    {
        public static string Read(AccountConfig a, out string why)
        {
            why = "";
            if (a.TokenEnv.Length > 0)
            {
                string v = Environment.GetEnvironmentVariable(a.TokenEnv);
                if (!string.IsNullOrEmpty(v)) return v.Trim();
                why = "environment variable " + a.TokenEnv + " is empty";
                return null;
            }
            string gh = GhPath();
            if (gh == null) { why = "GitHub CLI (gh) not found: install it and run gh auth login"; return null; }
            string host = "github.com";
            try { Uri u = new Uri(a.Api); if (u.Host != "api.github.com") host = u.Host.StartsWith("api.") ? u.Host.Substring(4) : u.Host; } catch { }
            string args = "auth token -h " + host + (a.GhUser.Length > 0 ? " -u " + a.GhUser : "");
            string output;
            int code = Run(gh, args, 10000, out output);
            string t = (output ?? "").Trim();
            if (code == 0 && t.Length > 0 && t.IndexOf(' ') < 0) return t;
            why = a.GhUser.Length > 0 ? "gh is not signed in as " + a.GhUser : "gh is not signed in: run gh auth login";
            return null;
        }

        public static string GhPath()
        {
            string[] dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
            foreach (string d in dirs)
            {
                try { string p = Path.Combine(d.Trim().Trim('"'), "gh.exe"); if (d.Trim().Length > 0 && File.Exists(p)) return p; } catch { }
            }
            string[] known = {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI\\gh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs\\GitHub CLI\\gh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop\\shims\\gh.exe") };
            foreach (string p in known) if (File.Exists(p)) return p;
            return null;
        }

        internal static int Run(string exe, string args, int ms, out string stdout)
        {
            stdout = "";
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(exe, args);
                si.UseShellExecute = false; si.CreateNoWindow = true;
                si.RedirectStandardOutput = true; si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    // Both pipes are read off this thread, so a helper that hangs is killed after ms, not waited for.
                    string err = null, outText = null;
                    Thread te = new Thread(delegate() { try { err = p.StandardError.ReadToEnd(); } catch { } });
                    Thread to = new Thread(delegate() { try { outText = p.StandardOutput.ReadToEnd(); } catch { } });
                    te.IsBackground = true; to.IsBackground = true; te.Start(); to.Start();
                    if (!p.WaitForExit(ms)) { try { p.Kill(); } catch { } return -1; }
                    to.Join(2000);
                    stdout = outText ?? "";
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }

    // Counts the calls that cost rate limit (not 304s) per account over the last hour, and decides how hard to poll.
    public sealed class Budget
    {
        readonly List<DateTime> calls = new List<DateTime>();
        public Func<DateTime> Clock;             // the real time of each call; without it a call counts from the start of its round
        public int Remaining = -1, Limit = -1;
        public DateTime ResetUtc = DateTime.MinValue;
        public int Total;                        // every counted call since the start

        public void Record(Fetch f, DateTime now)
        {
            if (f.Status != 0 && !f.FromCache) { calls.Add(Clock == null ? now : Clock()); Total++; }
            if (f.Remaining >= 0) { Remaining = f.Remaining; Limit = f.Limit; ResetUtc = f.ResetUtc; }
        }

        public int LastHour(DateTime now)
        {
            int old = 0;
            while (old < calls.Count && Math.Abs((now - calls[old]).TotalMinutes) >= 60) old++;   // far ahead: the PC's clock was set back
            calls.RemoveRange(0, old);
            return calls.Count;
        }

        // 0 = normal, 1 = slowed (few calls left or over the hourly cap), 2 = paused until the reset.
        public int Level(DateTime now, int maxPerHour)
        {
            if (Remaining >= 0 && Remaining < 200 && ResetUtc > now) return 2;
            if (Remaining >= 0 && Remaining < 1000) return 1;
            if (LastHour(now) >= maxPerHour) return 1;
            return 0;
        }

        // No call is left in the hourly cap. An answer may cost a call, so none is asked for.
        public bool Spent(DateTime now, int maxPerHour) { return LastHour(Clock == null ? now : Clock()) >= maxPerHour; }

        // Seconds the hourly cap asks for before a round that costs this many calls. 0 while over half of the cap is left:
        // then the calls left are spread until the oldest ones are 1 hour old. Too few left: wait until enough are that old.
        public int CapWaitSec(DateTime now, int maxPerHour, double cost)
        {
            int used = LastHour(now), left = maxPerHour - used;
            if (cost <= 0 && left > 0) return 0;
            int need = Math.Min(maxPerHour, Math.Max(1, (int)Math.Ceiling(cost)));
            if (left < need) return (int)Math.Ceiling(FreeInSec(need - left - 1, now));
            return used * 2 < maxPerHour ? 0 : (int)Math.Ceiling(FreeInSec(0, now) * need / left);
        }

        double FreeInSec(int call, DateTime now) { return (calls[call].AddHours(1) - now).TotalSeconds; }
    }

    sealed class RepoState
    {
        public string Name = "";
        public DateTime PushedUtc = DateTime.MinValue, CheckedUtc = DateTime.MinValue;
        public bool Explicit, Active;            // listed by name; had runs going at its last check
        public List<JobRow> Runs = new List<JobRow>();   // runs in progress (base rows)
        public QueueRow Queue = new QueueRow();
        public List<JobRow> Waiting = new List<JobRow>();
        public int QueueTotalSeen = -1;
        public string Error = "";
        // The last good read of the runs and of the queue; old: the newest try failed, so the last known ones are kept.
        public DateTime ReadUtc = DateTime.MinValue, QueueReadUtc = DateTime.MinValue;
        public bool Old, QueueOld;
    }

    sealed class RunJobs
    {
        public JobRow Run;                       // the run's base row: repo, workflow, branch, URL
        public string UpdatedAt = "";
        public DateTime FetchedUtc = DateTime.MinValue, ReadUtc = DateTime.MinValue;   // the last try, the last good read
        public bool Old;                         // the last try failed: the jobs are the last known ones
        public List<JobRow> Jobs = new List<JobRow>();
    }

    // Thrown by Get when the hourly cap is spent, or after a refused token (each further call is refused too): the round stops there and keeps what it has read.
    sealed class RoundStopException : Exception { }

    // 1 per account: which repos to watch, and their running and queued work.
    public sealed class AccountCollector
    {
        public readonly AccountConfig Cfg;
        readonly IFetcher http;
        public readonly Budget Budget;
        double roundCost = -1;                   // calls a round costs: the mean of the last ones; -1 before the first round
        int made, maxPerHour;                    // this round's calls, and the hourly cap
        public bool Blank;                       // the cap was spent before anything was read
        readonly Dictionary<string, RepoState> repos = new Dictionary<string, RepoState>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<long, RunJobs> runJobs = new Dictionary<long, RunJobs>();
        readonly Dictionary<long, RunJobs> queuedJobs = new Dictionary<long, RunJobs>();
        public bool PartialQueue;
        // Runs that left the running list, read once more to learn how they ended (alerts, history); tries left each.
        readonly List<KeyValuePair<long, JobRow>> ending = new List<KeyValuePair<long, JobRow>>();
        readonly Dictionary<long, int> endingTries = new Dictionary<long, int>();
        public readonly List<FinishedRun> Finished = new List<FinishedRun>();   // ended since the last Build
        // Runs completed in the last 24 h from GitHub's run lists (ReadRecent), handed to the next Build, then cleared.
        public readonly Dictionary<long, DateTime> RecentDone = new Dictionary<long, DateTime>(), RecentFailed = new Dictionary<long, DateTime>();
        DateTime recentUtc = DateTime.MinValue;
        public const int RecentEveryMin = 30;
        const int MaxEndingPerRound = 6, EndingTries = 3, MaxDiscoverPerRound = 5;
        readonly Dictionary<string, DateTime> runnerDenied = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> discoveredRunnerRepos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> repoRunnerChecked = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        List<RunnerInfo> runners = new List<RunnerInfo>();
        DateTime reposUtc = DateTime.MinValue, runnersUtc = DateTime.MinValue;
        public string Error = "";
        public string ListProblem = "";          // a repo list that could not be read while an older one is kept
        public int Unreadable;
        bool refused;                            // GitHub refused the token (401) in the last round that ran
        bool jobsDenied;                         // the last job list was refused (403, 404), not just failed
        bool locked;                             // no token, or a refused one: this account reads no repo now
        int tried, good;                         // repos asked and read in this round
        public bool Dark;                        // no repo could be read since LastReadUtc
        public DateTime LastReadUtc = DateTime.MinValue;   // the last good read of any repo
        string roundError = "";                  // the round's account-wide failure (a refused token, no repo list)
        const int MaxRunPages = 3, MaxJobPages = 5, MaxRunnerPages = 3;   // past 100 per page, within the API budget

        public AccountCollector(AccountConfig cfg, IFetcher fetcher, Budget budget) { Cfg = cfg; http = fetcher; Budget = budget ?? new Budget(); }

        public void SetClock(Func<DateTime> clock)
        {
            Budget.Clock = clock;
            GitHubFetcher gh = http as GitHubFetcher;
            if (gh != null) gh.Clock = clock;
        }

        // The repo list is read again at the next round: a changed config can exclude other repos.
        public void ListAgain() { reposUtc = DateTime.MinValue; }

        public int CapWaitSec(DateTime now, int maxPerHour) { return Budget.CapWaitSec(now, maxPerHour, roundCost); }

        public List<RunnerInfo> Runners { get { return runners; } }

        static string RunPath(string repo, long id) { return "/repos/" + repo + "/actions/runs/" + id.ToString(CultureInfo.InvariantCulture); }

        Fetch Get(string path, DateTime now) { return Get(path, now, true); }

        Fetch Get(string path, DateTime now, bool useCache)
        {
            if (refused || Budget.Spent(now, maxPerHour)) throw new RoundStopException();
            Fetch f = http.Get(path, useCache);
            Budget.Record(f, now);
            if (f.Status != 0 && !f.FromCache) made++;
            if (f.Status == 401) refused = true;
            if (f.Status == 401 && roundError.Length == 0) roundError = "GitHub refused the token (" + f.Why + ")";
            return f;
        }

        // 1 round. Returns false when it did not run (no token, paused by the budget).
        public bool Round(Config cfg, DateTime now)
        {
            string why = http.Prepare();
            if (why.Length > 0) { Error = why; locked = true; return false; }
            locked = refused;
            int level = Budget.Level(now, cfg.MaxCallsPerHour);
            // A refused token is no pause (a 401 carries the small anonymous budget): it is tried again and stays an error.
            if (level == 2 && !refused)
            {
                Error = "";
                return false;
            }
            Error = ""; roundError = ""; refused = false;
            maxPerHour = cfg.MaxCallsPerHour; made = 0; tried = 0; good = 0;
            bool whole = true;
            try { ReadAll(cfg, now, level); }
            catch (RoundStopException) { whole = false; if (!refused) PartialQueue = true; }
            locked = refused;
            // Only a good read ends it. 1 failed repo among good ones is no outage, and out of calls is a pause, not a failure.
            if (good > 0) Dark = false;
            else if ((tried > 1 || tried == 1 && repos.Values.All(r => r.Old || r.ReadUtc == DateTime.MinValue)) && Budget.Level(now, cfg.MaxCallsPerHour) != 2) Dark = true;
            Blank = !whole && !refused;
            foreach (RepoState r in repos.Values) if (r.CheckedUtc != DateTime.MinValue) Blank = false;
            // The first round reads everything and a stopped one only a part: neither says what the next one costs.
            if (roundCost < 0) roundCost = 0;
            else if (!whole) roundCost = Math.Max(roundCost, made);
            else roundCost = made == 0 || roundCost == 0 ? made : (roundCost + made) / 2;
            // Out of API calls: the card says it is paused until the reset; that is not a broken account.
            Error = Budget.Level(now, cfg.MaxCallsPerHour) == 2 && !refused ? "" : roundError;
            return true;
        }

        void ReadAll(Config cfg, DateTime now, int level)
        {
            if (repos.Count == 0 || (now - reposUtc).TotalMinutes >= 10) ListRepos(cfg, now);
            int jobRefreshSec = level == 0 ? 45 : 180;
            int coldSec = level == 0 ? 300 : 900;
            int unreadable = 0;
            HashSet<long> live = new HashSet<long>();
            // The repo read longest ago first, so a round that stops at the cap never skips the same repos again.
            foreach (RepoState r in repos.Values.OrderBy(x => x.CheckedUtc))
            {
                bool hot = r.Explicit || r.Active || (now - r.PushedUtc).TotalDays <= 7;
                double since = (now - r.CheckedUtc).TotalSeconds;
                bool due = hot ? (level == 0 || since >= 90) : since >= coldSec;
                if (due) CheckRepo(r, now);
                bool bad = r.Error.Length > 0;
                foreach (JobRow run in r.Runs)
                {
                    long id = RunId(run);
                    live.Add(id);
                    RunJobs rj;
                    runJobs.TryGetValue(id, out rj);
                    string upd = run.UpdatedAt;
                    if (rj == null || rj.UpdatedAt != upd || (now - rj.FetchedUtc).TotalSeconds >= jobRefreshSec)
                    {
                        List<JobRow> jobs = ReadJobs(r.Name, id, run, now);
                        if (jobs != null)
                        {
                            if (rj == null) { rj = new RunJobs(); runJobs[id] = rj; }
                            rj.Run = run;
                            rj.Jobs = jobs;
                            rj.UpdatedAt = upd; rj.FetchedUtc = now; rj.ReadUtc = now; rj.Old = false;
                        }
                        else if (rj == null) bad = true;   // a run whose jobs were never read: say so, never show it as idle
                        else rj.Old = true;
                    }
                }
                if (bad) unreadable++;
            }
            Unreadable = unreadable;
            List<long> gone = new List<long>();
            foreach (long id in runJobs.Keys) if (!live.Contains(id)) gone.Add(id);
            foreach (long id in gone)
            {
                RunJobs rj = runJobs[id];
                if (rj.Run != null && !endingTries.ContainsKey(id)) { ending.Add(new KeyValuePair<long, JobRow>(id, rj.Run)); endingTries[id] = EndingTries; }
                if (rj.Run != null) http.Forget(RunPath(rj.Run.Repo, id));
                runJobs.Remove(id);
            }
            ReadEnding(now);
            if (level == 0 && (now - recentUtc).TotalMinutes >= RecentEveryMin && RecentFits(cfg, now))
            {
                int before = made;
                ReadRecent(now);
                made = before;   // read once in 30 min: not what a usual round costs
            }
            if ((now - runnersUtc).TotalSeconds >= (level == 0 ? 60 : 300)) ReadRunners(now);
            ReadWaiting(cfg, now, live);
            DiscoverRepoRunners(cfg, now);
        }

        // A queued workflow may contain several jobs for different hosts. Do this last, within the account
        // budget. Keep the separate repo run totals intact when GitHub has no job detail yet.
        void ReadWaiting(Config cfg, DateTime now, HashSet<long> active)
        {
            PartialQueue = false;
            HashSet<long> keep = new HashSet<long>();
            foreach (RepoState r in repos.Values)
            {
                if (r.Queue.Count > r.Waiting.Count) PartialQueue = true;
                foreach (JobRow run in r.Waiting)
                {
                    long id = RunId(run);
                    if (id == 0) { PartialQueue = true; continue; }
                    if (active.Contains(id) || !keep.Add(id)) continue;
                    RunJobs cached;
                    queuedJobs.TryGetValue(id, out cached);
                    if (cached == null || cached.UpdatedAt != run.UpdatedAt || (now - cached.FetchedUtc).TotalSeconds >= 60)
                    {
                        if (Budget.Level(now, cfg.MaxCallsPerHour) != 0) { PartialQueue = true; continue; }
                        List<JobRow> details = ReadJobs(r.Name, id, run, now);
                        // A queued run can start between the 2 calls. Its active jobs come from the running list.
                        if (details != null) details.RemoveAll(j => j.Running);
                        RunJobs last = cached;
                        cached = new RunJobs { Run = run, Jobs = details, FetchedUtc = now, ReadUtc = now, UpdatedAt = run.UpdatedAt };
                        // A failed read keeps the last known jobs, marked old; a denied one says nothing about them any more.
                        if (details == null && !jobsDenied && last != null && last.Jobs != null) { cached.Jobs = last.Jobs; cached.ReadUtc = last.ReadUtc; cached.Old = true; }
                        queuedJobs[id] = cached;
                    }
                    if (cached.Jobs == null || cached.Jobs.Count == 0 || cached.Old) PartialQueue = true;
                }
            }
            foreach (long id in new List<long>(queuedJobs.Keys))
            {
                if (keep.Contains(id)) continue;
                RunJobs qj = queuedJobs[id];
                if (!active.Contains(id) && qj.Run != null) http.Forget(RunPath(qj.Run.Repo, id));
                queuedJobs.Remove(id);
            }
        }

        bool HasRecent(RepoState r, DateTime now) { return r.Explicit || r.Active || (now - r.PushedUtc).TotalHours <= 48; }

        // Near the hourly cap the calls go to what runs now: this list waits until the cap has room for all of it.
        bool RecentFits(Config cfg, DateTime now)
        {
            return CapWaitSec(now, maxPerHour) <= cfg.PollSeconds && Budget.LastHour(now) + repos.Values.Count(r => HasRecent(r, now)) <= maxPerHour;
        }

        // The last 24 hours from GitHub itself: every run completed since then in each repo pushed in the last 48 h (or
        // listed by name, or with work going), up to MaxRunPages pages each. A restart, a PC that was off or a run shorter
        // than 1 round no longer drops out of "Done 24h" (owner 2026-12-12: it must be a true rolling 24 h).
        void ReadRecent(DateTime now)
        {
            recentUtc = now;
            string since = now.AddHours(-24).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            foreach (RepoState r in repos.Values)
            {
                if (!HasRecent(r, now)) continue;
                for (int page = 1; page <= MaxRunPages; page++)
                {
                    Fetch f = Get("/repos/" + r.Name + "/actions/runs?status=completed&created=%3E%3D" + since + "&per_page=100&page=" + page.ToString(CultureInfo.InvariantCulture), now, false);
                    object[] arr = f.Ok ? Json.Get(f.Body as Dictionary<string, object>, "workflow_runs") as object[] : null;
                    if (arr == null) break;
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> run = o as Dictionary<string, object>;
                        long id = run == null ? 0 : Json.Long(run, "id");
                        DateTime end = run == null ? DateTime.MinValue : Model.Time(Json.Get(run, "updated_at"));
                        if (id <= 0 || end == DateTime.MinValue || now - end > TimeSpan.FromHours(24)) continue;
                        RecentDone[id] = end;
                        if (Model.RunConclusion(Json.Str(run, "conclusion"), "") == "failure") RecentFailed[id] = end;   // timed_out, startup_failure too
                    }
                    if (arr.Length < 100) break;
                }
            }
        }

        // How the runs that left the running list ended: the run, then its jobs (2 calls), a few runs per round, so a
        // burst never eats the budget. The run's own status and conclusion decide: a run that only paused (waiting for an
        // approval, between stages) is not finished, and a job failing under continue-on-error does not fail the run.
        // A run not finished yet is asked again next round, at most EndingTries times.
        void ReadEnding(DateTime now)
        {
            int done = 0;
            for (int i = 0; i < ending.Count && done < MaxEndingPerRound; )
            {
                long id = ending[i].Key; JobRow run = ending[i].Value;
                done++;
                string runPath = RunPath(run.Repo, id);
                Fetch rf = Get(runPath, now, false);
                Dictionary<string, object> rb = rf.Ok ? rf.Body as Dictionary<string, object> : null;
                FinishedRun fr = null;
                if (rb != null && Json.Str(rb, "status") == "completed")
                {
                    Fetch f = Get(runPath + "/jobs?filter=latest&per_page=100", now, false);
                    fr = f.Ok ? Model.FromFinishedJobs(f.Body as Dictionary<string, object>, run, id) : null;
                    if (fr != null) fr.Conclusion = Model.RunConclusion(Json.Str(rb, "conclusion"), fr.Conclusion);
                }
                if (fr != null) Finished.Add(fr);
                if (fr != null || --endingTries[id] <= 0) { ending.RemoveAt(i); endingTries.Remove(id); }
                else i++;
            }
        }

        // Every page of a run's jobs (a big matrix passes 100), or null when the first page cannot be read.
        List<JobRow> ReadJobs(string repo, long id, JobRow run, DateTime now)
        {
            string path = "/repos/" + repo + "/actions/runs/" + id.ToString(CultureInfo.InvariantCulture) + "/jobs?filter=latest&per_page=100";
            Fetch f = Get(path, now);
            jobsDenied = f.Status == 403 || f.Status == 404;
            if (!f.Ok) return null;
            Dictionary<string, object> body = f.Body as Dictionary<string, object>;
            List<JobRow> jobs = Model.FromJobs(body, run);
            int total = Json.Int(body, "total_count");
            for (int page = 2; page <= MaxJobPages && (page - 1) * 100 < total; page++)
            {
                Fetch p = Get(path + "&page=" + page.ToString(CultureInfo.InvariantCulture), now);
                if (!p.Ok) break;
                jobs.AddRange(Model.FromJobs(p.Body as Dictionary<string, object>, run));
            }
            return jobs;
        }

        static long RunId(JobRow run)
        {
            // html_url ends with /actions/runs/<id>
            string u = run.Url;
            int i = u.LastIndexOf('/');
            long id;
            return i >= 0 && long.TryParse(u.Substring(i + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) ? id : 0;
        }

        void ListRepos(Config cfg, DateTime now)
        {
            Dictionary<string, DateTime> found = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> explicitRepos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool anyOk = false;
            List<string> failed = new List<string>();
            foreach (string o in Cfg.Orgs)
            {
                if (Page("/orgs/" + o + "/repos?type=all&sort=pushed&per_page=100", found, now, DateTime.MinValue)) anyOk = true;
                else if (Page("/users/" + o + "/repos?type=owner&sort=pushed&per_page=100", found, now, DateTime.MinValue)) anyOk = true;
                else failed.Add(o + " (" + pageWhy + ")");
            }
            foreach (string u in Cfg.Users)
                if (Page("/users/" + u + "/repos?type=owner&sort=pushed&per_page=100", found, now, DateTime.MinValue)) anyOk = true;
                else failed.Add(u + " (" + pageWhy + ")");
            if (Cfg.Auto)
            {
                if (Page("/user/repos?sort=pushed&per_page=100", found, now, now.AddDays(-30))) anyOk = true;
                else failed.Add("your account (" + pageWhy + ")");
            }
            foreach (string r in Cfg.Repos) { explicitRepos.Add(r); if (!found.ContainsKey(r)) found[r] = now; anyOk = true; }
            string why = failed.Count == 0 ? "" : "could not list the repos of " + string.Join(", ", failed.ToArray());
            ListProblem = "";
            if (!anyOk && repos.Count > 0)
            {
                ListProblem = why;                       // keep the old list through a failed refresh; try again in 1 min
                reposUtc = now.AddMinutes(-9);
                return;
            }
            if (!anyOk && why.Length > 0) { if (roundError.Length == 0) roundError = why; }   // nothing to watch: an error, not "nothing running"
            else if (why.Length > 0) ListProblem = why;
            List<string> drop = new List<string>();
            foreach (string k in repos.Keys) if (!found.ContainsKey(k)) drop.Add(k);
            foreach (string k in drop) { repos.Remove(k); http.Forget("/repos/" + k + "/"); }
            foreach (KeyValuePair<string, DateTime> kv in found)
            {
                if (cfg.Excluded(kv.Key)) { repos.Remove(kv.Key); http.Forget("/repos/" + kv.Key + "/"); continue; }
                RepoState st;
                if (!repos.TryGetValue(kv.Key, out st)) { st = new RepoState(); st.Name = kv.Key; repos[kv.Key] = st; }
                st.PushedUtc = kv.Value;
                st.Explicit = explicitRepos.Contains(kv.Key);
            }
            reposUtc = now;
        }

        // Reads up to 10 pages of a repo list; stops early once repos are older than 'since' (sorted by push).
        string pageWhy = "";
        bool Page(string path, Dictionary<string, DateTime> found, DateTime now, DateTime since)
        {
            for (int page = 1; page <= 10; page++)
            {
                Fetch f = Get(path + "&page=" + page.ToString(CultureInfo.InvariantCulture), now);
                object[] arr = f.Ok ? f.Body as object[] : null;
                if (arr == null) { if (page == 1) pageWhy = f.Ok ? "unexpected answer" : f.Why; return page > 1; }
                bool older = false;
                foreach (object o in arr)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null || Json.Bool(d, "archived", false) || Json.Bool(d, "disabled", false)) continue;
                    DateTime pushed = Model.Time(Json.Get(d, "pushed_at"));
                    if (since != DateTime.MinValue && pushed < since) { older = true; continue; }
                    string name = Json.Str(d, "full_name");
                    if (name.Length > 0) found[name] = pushed;
                }
                if (arr.Length < 100 || older) break;
            }
            return true;
        }

        void CheckRepo(RepoState r, DateTime now)
        {
            string runsPath = "/repos/" + r.Name + "/actions/runs?status=in_progress&per_page=100";
            Fetch f = Get(runsPath, now);
            r.CheckedUtc = now;
            tried++;
            if (!f.Ok) { r.Error = f.Why; r.Old = true; r.QueueOld = true; return; }
            r.Error = "";
            List<JobRow> runs = new List<JobRow>();
            AddRuns(f, runs, r.Name);
            int totalRuns = Json.Int(f.Body as Dictionary<string, object>, "total_count");
            for (int page = 2; page <= MaxRunPages && (page - 1) * 100 < totalRuns; page++)
            {
                Fetch p = Get(runsPath + "&page=" + page.ToString(CultureInfo.InvariantCulture), now);
                if (!p.Ok) { r.Error = p.Why; break; }
                AddRuns(p, runs, r.Name);
            }
            // A later page that fails: the last whole list stays, as when the first page fails.
            r.Old = r.Error.Length > 0 && r.ReadUtc != DateTime.MinValue;
            if (!r.Old) { r.Runs = runs; r.ReadUtc = now; LastReadUtc = now; good++; }
            Fetch q = Get("/repos/" + r.Name + "/actions/runs?status=queued&per_page=100", now);
            if (!q.Ok && r.Error.Length == 0) r.Error = q.Why;   // the old queue stays, marked unreadable
            r.QueueOld = !q.Ok;
            if (q.Ok)
            {
                r.QueueReadUtc = now;
                Dictionary<string, object> qd = q.Body as Dictionary<string, object>;
                int total = Json.Int(qd, "total_count");
                object[] qa = Json.Get(qd, "workflow_runs") as object[];
                DateTime oldest = DateTime.MinValue;
                if (qa != null && qa.Length > 0)
                {
                    Dictionary<string, object> last = qa[qa.Length - 1] as Dictionary<string, object>;
                    oldest = Model.Time(Json.Get(last, "created_at"));
                }
                if (total > 100)
                {
                    // The list is newest first: the oldest queued run is on the last page (GitHub serves 1,000 at most).
                    if (total != r.QueueTotalSeen || r.Queue.OldestUtc == DateTime.MinValue)
                    {
                        int lastPage = Math.Min((total + 99) / 100, 10);
                        Fetch lp = Get("/repos/" + r.Name + "/actions/runs?status=queued&per_page=100&page=" + lastPage.ToString(CultureInfo.InvariantCulture), now);
                        object[] la = lp.Ok ? Json.Get(lp.Body as Dictionary<string, object>, "workflow_runs") as object[] : null;
                        if (la != null && la.Length > 0) oldest = Model.Time(Json.Get(la[la.Length - 1] as Dictionary<string, object>, "created_at"));
                    }
                    else oldest = r.Queue.OldestUtc;
                }
                r.Waiting.Clear();
                AddRuns(q, r.Waiting, r.Name);
                r.Queue = new QueueRow();
                r.Queue.Repo = r.Name; r.Queue.Count = total; r.Queue.OldestUtc = total > 0 ? oldest : DateTime.MinValue;
                r.Queue.Url = "https://github.com/" + r.Name + "/actions?query=is%3Aqueued";
                r.QueueTotalSeen = total;
            }
            r.Active = r.Runs.Count > 0 || r.Queue.Count > 0;
        }

        void AddRuns(Fetch f, List<JobRow> runs, string repo)
        {
            object[] arr = Json.Get(f.Body as Dictionary<string, object>, "workflow_runs") as object[];
            if (arr == null) return;
            foreach (object o in arr)
            {
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d != null) runs.Add(Model.FromRun(d, Cfg.Name, repo));
            }
        }

        bool FetchRunnerScope(string path, string scope, DateTime now, List<RunnerInfo> list)
        {
            DateTime until;
            if (runnerDenied.TryGetValue(path, out until) && until > now) return true;
            // Runner lists need admin rights: a 403 or 404 is normal, so it stays quiet and is not asked again for 1 h.
            for (int page = 1; page <= MaxRunnerPages; page++)
            {
                Fetch f = Get(page == 1 ? path : path + "&page=" + page.ToString(CultureInfo.InvariantCulture), now);
                if (f.Status == 403 || f.Status == 404) { runnerDenied[path] = now.AddHours(1); return true; }
                if (!f.Ok) return false;
                Dictionary<string, object> body = f.Body as Dictionary<string, object>;
                object[] arr = Json.Get(body, "runners") as object[];
                if (arr == null) break;
                foreach (object o in arr)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    RunnerInfo ri = new RunnerInfo();
                    ri.Name = Json.Str(d, "name"); ri.Status = Json.Str(d, "status"); ri.Busy = Json.Bool(d, "busy", false);
                    ri.Id = Json.Long(d, "id"); ri.Host = Json.Str(d, "machine");
                    if (ri.Host.Length == 0) ri.Host = Json.Str(d, "runner_machine");
                    ri.Scope = scope;
                    object[] labels = Json.Get(d, "labels") as object[];
                    if (labels != null)
                        foreach (object entry in labels)
                        {
                            string value = entry as string ?? Json.Str(entry as Dictionary<string, object>, "name");
                            if (value.Length > 0) ri.Labels.Add(value);
                        }
                    if (MachineIndex.MacOS(Json.Str(d, "os"))) { ri.Labels.Add("self-hosted"); ri.Labels.Add("macOS"); }
                    list.Add(ri);
                }
                if (page * 100 >= Json.Int(body, "total_count")) break;
            }
            return true;
        }

        void ReadRunners(DateTime now)
        {
            runnersUtc = now;
            List<RunnerInfo> list = new List<RunnerInfo>();
            Dictionary<string, string> scopes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string o in Cfg.RunnerOrgs) scopes["/orgs/" + o + "/actions/runners?per_page=100"] = o + "/";
            foreach (string r in Cfg.RunnerRepos) scopes["/repos/" + r + "/actions/runners?per_page=100"] = r;
            foreach (string r in discoveredRunnerRepos) scopes["/repos/" + r + "/actions/runners?per_page=100"] = r;
            bool failed = false;
            foreach (KeyValuePair<string, string> kv in scopes)
                if (!FetchRunnerScope(kv.Key, kv.Value, now, list)) failed = true;
            if (scopes.Count > 0 && !failed) runners = list;   // a list read only in part keeps the last whole one
        }

        // Auto-discover repo-scoped runners for watched repos that have an unmatched or waiting job,
        // without requiring every repo to be listed in runner_repos. Bounded per round and cooldown-guarded.
        void DiscoverRepoRunners(Config cfg, DateTime now)
        {
            if (Budget.Level(now, cfg.MaxCallsPerHour) != 0) return;
            List<JobRow> jobs = new List<JobRow>();
            Fill(jobs, new List<QueueRow>());
            if (jobs.Count == 0) return;
            MachineIndex index = new MachineIndex(cfg.Machines);
            HashSet<string> existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RunnerInfo ri in runners) { index.Register(ri); existingKeys.Add(ri.Key); }
            HashSet<string> knownRepos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string r in Cfg.RunnerRepos) knownRepos.Add(r);
            foreach (string r in discoveredRunnerRepos) knownRepos.Add(r);
            int probed = 0;
            foreach (JobRow j in jobs)
            {
                if (probed >= MaxDiscoverPerRound || Budget.Level(now, cfg.MaxCallsPerHour) != 0) break;
                if (string.IsNullOrEmpty(j.Repo) || knownRepos.Contains(j.Repo)) continue;
                string path = "/repos/" + j.Repo + "/actions/runners?per_page=100";
                DateTime until;
                if ((runnerDenied.TryGetValue(path, out until) && until > now)
                    || (repoRunnerChecked.TryGetValue(j.Repo, out until) && until > now)) continue;
                string resolved = index.Resolve(j);
                if (resolved != Model.OtherName && resolved != Model.WaitingName) continue;
                knownRepos.Add(j.Repo);
                probed++;
                List<RunnerInfo> found = new List<RunnerInfo>();
                if (!FetchRunnerScope(path, j.Repo, now, found)) continue;
                if (found.Count > 0)
                {
                    discoveredRunnerRepos.Add(j.Repo);
                    foreach (RunnerInfo ri in found)
                    {
                        if (!existingKeys.Add(ri.Key)) continue;
                        runners.Add(ri);
                        index.Register(ri);
                    }
                }
                else if (!runnerDenied.ContainsKey(path))
                {
                    repoRunnerChecked[j.Repo] = now.AddMinutes(10);
                }
            }
        }

        // The rows of this account's last round, each with its repo's last good read; old when a newer try failed.
        public void Fill(List<JobRow> jobs, List<QueueRow> queues)
        {
            foreach (RunJobs q in queuedJobs.Values)
                if (q.Jobs != null)
                    foreach (JobRow j in q.Jobs)
                    {
                        RepoState r;
                        if (repos.TryGetValue(j.Repo, out r)) jobs.Add(Stamp(j, q, r.QueueReadUtc, r.QueueOld));
                        else jobs.Add(j.Copy());
                    }
            foreach (RepoState r in repos.Values)
            {
                foreach (JobRow run in r.Runs)
                {
                    RunJobs rj;
                    if (runJobs.TryGetValue(RunId(run), out rj)) foreach (JobRow j in rj.Jobs) jobs.Add(Stamp(j, rj, r.ReadUtc, r.Old));
                }
                if (r.Queue.Count == 0) continue;
                QueueRow row = r.Queue.Copy();
                row.ReadUtc = r.QueueReadUtc; row.Old = r.QueueOld || locked;
                queues.Add(row);
            }
        }

        // A copy of a job for the snapshot. Jobs that could not be read again count up to their own last read.
        JobRow Stamp(JobRow job, RunJobs run, DateTime repoRead, bool repoOld)
        {
            JobRow j = job.Copy();
            j.Old = repoOld || run.Old || locked;
            j.ReadUtc = run.Old && run.ReadUtc < repoRead ? run.ReadUtc : repoRead;
            return j;
        }

        // The repos this account has read and can still read.
        public IEnumerable<string> ReadRepos { get { return repos.Values.Where(r => !locked && !r.Old && r.ReadUtc != DateTime.MinValue).Select(r => r.Name); } }

        public int RepoCount { get { return repos.Count; } }
        public IEnumerable<string> RepoNames { get { return repos.Keys; } }
    }

    // All accounts together: 1 round each, then 1 Snapshot.
    public sealed class Collector
    {
        public Config Cfg;
        readonly List<AccountCollector> accounts = new List<AccountCollector>();

        public Collector(Config cfg, Func<AccountConfig, IFetcher> make) : this(cfg, make, null) { }

        // old is the collector this one replaces after a config change: an unchanged account goes on with all it has read,
        // and for a changed one the calls of the last hour still count.
        public Collector(Config cfg, Func<AccountConfig, IFetcher> make, Collector old)
        {
            Cfg = cfg;
            foreach (AccountConfig a in cfg.Accounts)
            {
                AccountCollector same = old == null ? null : old.accounts.Find(o => o.Cfg.Same(a) && !accounts.Contains(o));
                AccountCollector login = old == null ? null : old.accounts.Find(o => o.Cfg.SameLogin(a));
                if (same != null) same.ListAgain();
                accounts.Add(same ?? new AccountCollector(a, make(a), login == null ? null : login.Budget));
            }
        }

        public Func<DateTime> Clock { set { foreach (AccountCollector a in accounts) a.SetClock(value); } }

        public Snapshot Round(DateTime now)
        {
            List<Budget> logins = accounts.Select(a => a.Budget).Distinct().ToList();
            int before = logins.Sum(b => b.Total);
            try { foreach (AccountCollector a in accounts) a.Round(Cfg, now); }
            finally
            {
                CallsLine = "round " + (logins.Sum(b => b.Total) - before) + ", last 60 min " + logins.Sum(b => b.LastHour(b.Clock == null ? now : b.Clock()))
                    + ", cap " + Cfg.MaxCallsPerHour + (logins.Count > 1 ? " for each of " + logins.Count + " sign-ins" : "");
            }
            return Build(now);
        }

        public string CallsLine = "";            // the last round's GitHub calls, for calls.log: counts only, no name

        public Snapshot Build(DateTime now)
        {
            Snapshot s = new Snapshot();
            s.TakenUtc = now;
            List<RunnerInfo> runners = new List<RunnerInfo>();
            bool slowed = false, paused = false;
            // 2 accounts can see the same repo or runner: each job, queue, runner and repo counts once.
            HashSet<string> seenJobs = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> seenQueues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> seenRunners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> seenRepos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // A repo that 1 account can still read: another account's old rows of it are left out.
            Dictionary<string, AccountCollector> reader = new Dictionary<string, AccountCollector>(StringComparer.OrdinalIgnoreCase);
            foreach (AccountCollector a in accounts) foreach (string rn in a.ReadRepos) if (!reader.ContainsKey(rn)) reader[rn] = a;
            foreach (AccountCollector a in accounts)
            {
                List<JobRow> jobs = new List<JobRow>(); List<QueueRow> queues = new List<QueueRow>();
                a.Fill(jobs, queues);
                Func<bool, string, bool> replaced = (old, repo) => old && reader.ContainsKey(repo) && reader[repo] != a;
                foreach (JobRow j in jobs) if (!replaced(j.Old, j.Repo) && seenJobs.Add(j.Url + "|" + j.Job)) s.Jobs.Add(j);
                foreach (QueueRow q in queues) if (!replaced(q.Old, q.Repo) && seenQueues.Add(q.Repo)) s.Queues.Add(q);
                foreach (RunnerInfo ri in a.Runners) if ((ri.Id == 0 && ri.Name.Length == 0) || seenRunners.Add(a.Cfg.Api + "|" + ri.Key)) runners.Add(ri);
                foreach (string rn in a.RepoNames) seenRepos.Add(rn);
                foreach (FinishedRun fr in a.Finished) if (seenJobs.Add("done|" + fr.Url)) s.Finished.Add(fr);
                a.Finished.Clear();
                foreach (KeyValuePair<long, DateTime> kv in a.RecentDone) s.RecentDone[kv.Key] = kv.Value;
                foreach (KeyValuePair<long, DateTime> kv in a.RecentFailed) s.RecentFailed[kv.Key] = kv.Value;
                a.RecentDone.Clear(); a.RecentFailed.Clear();
                AccountHealth h = new AccountHealth();
                h.Name = a.Cfg.Name; h.Error = a.Error;
                h.Remaining = a.Budget.Remaining; h.Limit = a.Budget.Limit; h.ResetUtc = a.Budget.ResetUtc;
                h.CallsLastHour = a.Budget.LastHour(now);
                s.Accounts.Add(h);
                int lv = a.Budget.Level(now, Cfg.MaxCallsPerHour);
                if (lv == 1 || a.CapWaitSec(now, Cfg.MaxCallsPerHour) > Cfg.PollSeconds) slowed = true;
                if (lv == 2 && a.Error.Length == 0) { paused = true; if (a.Budget.ResetUtc > s.PausedUntilUtc) s.PausedUntilUtc = a.Budget.ResetUtc; }
                if (a.PartialQueue) s.PartialQueue = true;
                if (a.Unreadable > 0 && s.Note.Length == 0) s.Note = Model.Count(a.Unreadable, "repo", "repos") + " could not be read (" + a.Cfg.Name + ")";
                if (a.ListProblem.Length > 0 && s.Note.Length == 0) s.Note = a.Cfg.Name + ": " + a.ListProblem;
            }
            // A round that could read no repo is no fresh round: the snapshot keeps the time of the last good read, and ages.
            List<AccountCollector> up = accounts.FindAll(a => a.Error.Length == 0);
            if (up.Count > 0 && up.TrueForAll(a => a.Dark && a.LastReadUtc != DateTime.MinValue)) s.TakenUtc = up.Max(a => a.LastReadUtc);
            if (accounts.Count > 0 && accounts.TrueForAll(a => a.Blank)) s.TakenUtc = DateTime.MinValue;   // still reading, not "nothing running"
            s.ReposWatched = seenRepos.Count;
            s.WaitSec = NextDelaySec(now);
            // The pause ends with the first round after the reset: never before the next round.
            if (paused && s.PausedUntilUtc < now.AddSeconds(s.WaitSec)) s.PausedUntilUtc = now.AddSeconds(s.WaitSec);
            s.PlannedNote = paused || slowed;
            if (paused) s.Note = "Paused until the API limit resets";
            else if (slowed) s.Note = "Slowed down to save the API limit";
            s.Queues = Model.SortQueues(s.Queues);
            s.Machines = Model.BuildMachines(s.Jobs, Cfg.Machines, runners);
            HideRegistrationNames(s, runners);
            return s;
        }

        // Matrix job titles, workflow names and step text can repeat a registration. Strip those
        // identifiers at the presentation boundary, leaving account names, links and cached API data alone.
        void HideRegistrationNames(Snapshot s, List<RunnerInfo> runners)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RunnerInfo r in runners) names.Add(r.Name);
            foreach (JobRow j in s.Jobs) names.Add(j.Runner);
            foreach (FinishedRun f in s.Finished) foreach (FinishedJob j in f.Jobs) names.Add(j.Runner);
            names.Remove(""); names.Remove(null);
            Dictionary<string, string> replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (MachineRule machine in Cfg.Machines)
                foreach (string former in machine.Former) replacements[former] = machine.Name;
            foreach (string name in names) replacements[name] = "host";
            if (replacements.Count == 0) return;
            List<string> words = new List<string>(replacements.Keys);
            words.Sort((a, b) => b.Length.CompareTo(a.Length));
            string pattern = @"(?<![\p{L}\d])(?:" + string.Join("|", words.ConvertAll(Regex.Escape).ToArray()) + @")(?![\p{L}\d])";
            Regex ids = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            Func<string, string> clean = value => ids.Replace(value, match => replacements[match.Value]);
            foreach (JobRow j in s.Jobs)
            {
                j.Job = clean(j.Job); j.Workflow = clean(j.Workflow); j.Branch = clean(j.Branch); j.Step = clean(j.Step);
            }
            foreach (FinishedRun f in s.Finished)
            {
                f.Workflow = clean(f.Workflow); f.Branch = clean(f.Branch);
                foreach (FinishedJob j in f.Jobs) j.Name = clean(j.Name);
            }
        }

        // Seconds until the next round: the configured interval, longer while any account is slowed or near its hourly cap.
        public int NextDelaySec(DateTime now)
        {
            int sec = Cfg.PollSeconds;
            foreach (AccountCollector a in accounts)
            {
                int lv = a.Budget.Level(now, Cfg.MaxCallsPerHour);
                if (lv == 1) sec = Math.Max(sec, 120);
                if (lv == 2) sec = Math.Max(sec, 300);
                sec = Math.Max(sec, a.CapWaitSec(now, Cfg.MaxCallsPerHour));
            }
            return sec;
        }
    }
}
