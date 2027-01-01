// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for Windows - command-line test modes: self-test, renders and a live probe. No console: each writes a file.
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
// Sample data is invented (acme/*, "Build box", "Mac mini"): screenshots and tests never show real repos or machines.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace CiWidget
{
    // Answers API paths from a table, so the collector runs offline. Counts every call.
    public sealed class FakeFetcher : IFetcher
    {
        public readonly Dictionary<string, object> Answers = new Dictionary<string, object>();
        public readonly List<string> Calls = new List<string>();
        public string PrepareError = "";
        public int Remaining = 4800, Limit = 5000;
        public int FailAll;                      // every call answers this HTTP status
        public bool Garbage;                     // every call answers 200 with JSON that can't be read
        public readonly Dictionary<string, int> FailPath = new Dictionary<string, int>();

        public string Prepare() { return PrepareError; }

        public Fetch Get(string path, bool useCache) { return Get(path); }

        public void Forget(string path) { }

        public Fetch Get(string path)
        {
            Calls.Add(path);
            Fetch f = new Fetch();
            f.Remaining = Remaining; f.Limit = Limit; f.ResetUtc = TestModes.Now.AddMinutes(40);
            Remaining--;
            int st = 0;
            if (FailAll != 0 || FailPath.TryGetValue(path, out st))
            {
                f.Status = FailAll != 0 ? FailAll : st;
                f.Error = f.Status == 401 ? "Bad credentials" : "Server Error";
                return f;
            }
            if (Garbage) { f.Status = 200; f.Error = "unreadable answer"; return f; }
            object body;
            if (!Answers.TryGetValue(path, out body))
            {
                // A repo list asked for page 2+ that the table doesn't have: an empty page.
                if (path.IndexOf("/repos?", StringComparison.Ordinal) >= 0 && path.IndexOf("&page=1", StringComparison.Ordinal) < 0) { f.Status = 200; f.Body = new object[0]; return f; }
                f.Status = 404; f.Error = "Not Found"; return f;
            }
            f.Status = 200;
            f.Body = Json.Parse(Json.Write(body));   // through real JSON text, the way GitHub's answers arrive
            return f;
        }
    }

    internal static class TestModes
    {
        public static readonly DateTime Now = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);

        // ------------------------------------------------------------------ sample data
        static Dictionary<string, object> D(params object[] kv)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        static string T(DateTime t) { return t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture); }

        static object Repo(string name, int pushedDaysAgo, bool archived)
        {
            return D("full_name", name, "archived", archived, "disabled", false, "pushed_at", T(Now.AddDays(-pushedDaysAgo)));
        }

        static object Run(string repo, long id, string name, string branch, int pr, int startedMinAgo, string updated)
        {
            object[] prs = pr > 0 ? new object[] { D("number", pr) } : new object[0];
            return D("id", id, "name", name, "head_branch", branch, "event", pr > 0 ? "pull_request" : "push",
                     "html_url", "https://github.com/" + repo + "/actions/runs/" + id.ToString(CultureInfo.InvariantCulture),
                     "status", "in_progress", "created_at", T(Now.AddMinutes(-startedMinAgo - 1)),
                     "run_started_at", T(Now.AddMinutes(-startedMinAgo)), "updated_at", updated, "pull_requests", prs);
        }

        static object Job(string repo, long id, string name, string status, string runner, int startedMinAgo, string[] labels, string[] steps, int runningStep)
        {
            List<object> st = new List<object>();
            for (int i = 0; i < steps.Length; i++)
                st.Add(D("name", steps[i], "status", i + 1 < runningStep ? "completed" : i + 1 == runningStep ? "in_progress" : "queued"));
            return D("name", name, "status", status, "runner_name", runner ?? "",
                     "html_url", "https://github.com/" + repo + "/actions/runs/1/job/" + id.ToString(CultureInfo.InvariantCulture),
                     "started_at", status == "in_progress" ? T(Now.AddMinutes(-startedMinAgo)) : null,
                     "created_at", T(Now.AddMinutes(-startedMinAgo - 1)), "labels", labels, "steps", st.ToArray());
        }

        static object Runs(int total, params object[] runs) { return D("total_count", total, "workflow_runs", runs); }

        static object QueuedRun(int createdMinAgo)
        {
            return D("id", 9000 + createdMinAgo, "name", "CI", "status", "queued", "created_at", T(Now.AddMinutes(-createdMinAgo)));
        }

        public const string SampleConfig =
            "{ \"accounts\": [ { \"name\": \"acme\", \"orgs\": [\"acme\"], \"runner_orgs\": [\"acme\"] } ]," +
            "  \"machines\": [ { \"name\": \"Build box\", \"code\": \"BB\", \"runners\": [\"build-box-*\"] }," +
            "                  { \"name\": \"Mac mini\", \"code\": \"MM\", \"runners\": [\"mac-mini-*\"] }," +
            "                  { \"name\": \"Lab PC\", \"code\": \"LP\", \"runners\": [\"lab-pc\"] } ]," +
            "  \"exclude_repos\": [\"acme/sandbox-*\"], \"poll_seconds\": 30 }";

        static readonly string[] Steps = { "Set up job", "Checkout", "Install", "Build", "Test", "Upload", "Post Checkout", "Complete job" };

        // An org with 5 repos (1 archived, 1 excluded): 6 running jobs on 3 machines and GitHub's cloud, 2 queues.
        public static FakeFetcher SampleFetcher()
        {
            FakeFetcher f = new FakeFetcher();
            f.Answers["/orgs/acme/repos?type=all&sort=pushed&per_page=100&page=1"] = new object[] {
                Repo("acme/web-app", 0, false), Repo("acme/api", 1, false), Repo("acme/mobile", 3, false),
                Repo("acme/old-site", 400, true), Repo("acme/sandbox-1", 2, false), Repo("acme/docs", 60, false) };
            string web = "acme/web-app", api = "acme/api", mob = "acme/mobile", docs = "acme/docs";
            f.Answers["/repos/" + web + "/actions/runs?status=in_progress&per_page=100"] = Runs(2,
                Run(web, 101, "CI", "main", 0, 12, "u1"), Run(web, 102, "E2E", "feature/login", 4348, 41, "u1"));
            f.Answers["/repos/" + web + "/actions/runs/101/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                Job(web, 1, "build", "in_progress", "build-box-1", 12, new string[] { "self-hosted", "build-box" }, Steps, 5),
                Job(web, 2, "lint", "in_progress", "build-box-2", 11, new string[] { "self-hosted", "build-box" }, Steps, 3),
                Job(web, 3, "deploy", "queued", null, 0, new string[] { "self-hosted", "gpu" }, new string[0], 0) });
            f.Answers["/repos/" + web + "/actions/runs/102/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                Job(web, 4, "e2e (chrome)", "in_progress", "mac-mini-1", 41, new string[] { "self-hosted", "macos" }, Steps, 6),
                Job(web, 5, "unit", "completed", "build-box-1", 50, new string[] { "self-hosted" }, Steps, 8) });
            object[] page1 = new object[100], page3 = new object[40];
            for (int i = 0; i < 100; i++) page1[i] = QueuedRun(1 + i / 10);
            for (int i = 0; i < 40; i++) page3[i] = QueuedRun(30 + i);
            f.Answers["/repos/" + web + "/actions/runs?status=queued&per_page=100"] = Runs(240, page1);
            f.Answers["/repos/" + web + "/actions/runs?status=queued&per_page=100&page=3"] = Runs(240, page3);
            f.Answers["/repos/" + api + "/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run(api, 201, "Release", "main", 0, 95, "u1"));
            f.Answers["/repos/" + api + "/actions/runs/201/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                Job(api, 6, "publish", "in_progress", "build-box-3", 95, new string[] { "self-hosted" }, Steps, 4),
                Job(api, 7, "docker", "in_progress", "GitHub Actions 12", 20, new string[] { "ubuntu-latest" }, Steps, 4) });
            f.Answers["/repos/" + api + "/actions/runs?status=queued&per_page=100"] = Runs(3, QueuedRun(4), QueuedRun(6), QueuedRun(7));
            f.Answers["/repos/" + mob + "/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run(mob, 301, "iOS", "main", 0, 3, "u1"));
            f.Answers["/repos/" + mob + "/actions/runs/301/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                Job(mob, 8, "build-ios", "in_progress", "mac-mini-2", 3, new string[] { "self-hosted", "macos" }, Steps, 2) });
            f.Answers["/repos/" + mob + "/actions/runs?status=queued&per_page=100"] = Runs(0);
            f.Answers["/repos/" + docs + "/actions/runs?status=in_progress&per_page=100"] = Runs(0);
            f.Answers["/repos/" + docs + "/actions/runs?status=queued&per_page=100"] = Runs(0);
            f.Answers["/orgs/acme/actions/runners?per_page=100"] = D("total_count", 6, "runners", new object[] {
                D("name", "build-box-1", "status", "online", "busy", true), D("name", "build-box-2", "status", "online", "busy", true),
                D("name", "build-box-3", "status", "online", "busy", true), D("name", "mac-mini-1", "status", "online", "busy", true),
                D("name", "mac-mini-2", "status", "online", "busy", true), D("name", "lab-pc", "status", "offline", "busy", false, "labels", new object[] { D("name", "self-hosted"), D("name", "gpu") }) });
            return f;
        }

        public static Snapshot Sample(out Config cfg)
        {
            cfg = Config.Parse(SampleConfig);
            FakeFetcher f = SampleFetcher();
            Collector c = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f; });
            return c.Round(Now);
        }

        // A heavy load: 6 machines, 30 jobs, 12 queues, to check the card's height cap and "+N more".
        static Snapshot Heavy(Config cfg)
        {
            Snapshot s = new Snapshot(); s.TakenUtc = Now; s.ReposWatched = 31;
            string[] machines = { "build-box", "mac-mini", "lab-pc", "gpu-rig", "spare" };
            for (int i = 0; i < 30; i++)
            {
                JobRow j = new JobRow();
                j.Repo = "acme/service-" + (i % 7).ToString(CultureInfo.InvariantCulture); j.Workflow = "CI"; j.Job = "test (" + i.ToString(CultureInfo.InvariantCulture) + ")";
                j.Branch = i % 3 == 0 ? "feature/item-" + i.ToString(CultureInfo.InvariantCulture) : "main"; j.Url = "https://github.com/acme/x/actions/runs/" + i.ToString(CultureInfo.InvariantCulture);
                j.Event = i % 3 == 0 ? "pull_request" : i % 3 == 1 ? "push" : "schedule"; j.Pr = i % 3 == 0 ? 4300 + i : 0;
                j.Runner = i % 6 == 5 ? "GitHub Actions " + i.ToString(CultureInfo.InvariantCulture) : machines[i % 5] + "-" + (i % 3).ToString(CultureInfo.InvariantCulture);
                j.StartedUtc = Now.AddMinutes(-(i * 13 % 400)); j.StepCount = 8; j.StepIndex = 1 + i % 8; j.Step = Steps[i % 8];
                s.Jobs.Add(j);
            }
            for (int i = 0; i < 12; i++)
            {
                QueueRow q = new QueueRow(); q.Repo = "acme/queue-" + i.ToString(CultureInfo.InvariantCulture); q.Count = 50 * (i + 1); q.OldestUtc = Now.AddMinutes(-(5 + i * 7));
                q.Url = "https://github.com/" + q.Repo + "/actions"; s.Queues.Add(q);
            }
            s.Queues = Model.SortQueues(s.Queues);
            s.Machines = Model.BuildMachines(s.Jobs, cfg.Machines, null);
            AccountHealth h = new AccountHealth(); h.Name = "acme"; h.Remaining = 3120; h.Limit = 5000; s.Accounts.Add(h);
            return s;
        }

        // history.txt's facts for the renders and the self-test: the last job finished 12 min ago, 37 jobs in 24 h.
        public static PillExtras SampleExtras()
        {
            PillExtras x = new PillExtras(); x.LastFinishedUtc = Now.AddMinutes(-12.5); x.Jobs24h = 37;
            return x;
        }

        static Snapshot Failed()
        {
            Snapshot s = new Snapshot(); s.TakenUtc = Now;
            AccountHealth h = new AccountHealth(); h.Name = "acme"; h.Error = "gh is not signed in as octo-dev"; s.Accounts.Add(h);
            return s;
        }

        // ------------------------------------------------------------------ self-test
        sealed class Checks
        {
            public int Pass, Fail;
            public readonly StringBuilder Log = new StringBuilder();
            public void That(bool ok, string what)
            {
                if (ok) Pass++; else Fail++;
                Log.Append(ok ? "PASS " : "FAIL ").Append(what).Append("\r\n");
            }
            public void Eq(object want, object got, string what)
            {
                bool ok = object.Equals(want, got);
                That(ok, what + (ok ? "" : " (want " + want + ", got " + got + ")"));
            }
        }

        public static int SelfTest(string report)
        {
            Checks c = new Checks();
            try { Run(c); }
            catch (Exception ex) { c.That(false, "unexpected exception: " + ex); }
            c.Log.Append(c.Pass.ToString(CultureInfo.InvariantCulture)).Append(" passed, ").Append(c.Fail.ToString(CultureInfo.InvariantCulture)).Append(" failed\r\n");
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(report));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(report, c.Log.ToString(), new UTF8Encoding(false));
            }
            catch { return 2; }
            return c.Fail == 0 ? 0 : 3;
        }

        static void FleetChecks(Checks c)
        {
            Config cfg = Config.Parse(Json.Write(D("accounts", new object[] { D("name", "Old desk", "repos", new string[] { "acme/app" }) },
                "machines", new object[] { D("name", "Old desk PC", "code", "OD", "runners", new string[] { "legacy-*" }) })));
            cfg.ApplyFleet(Json.Write(D("machines", new object[] {
                D("name", "Workshop", "code", "WS", "former", new string[] { "Old desk" }, "os", "macOS"),
                D("name", "Side lab", "ssh", "lab-host", "runners", new string[] { "bench-" }) },
                "runnerSources", new string[] { "repos/acme/app", "repos/acme/app", "bad/path" })));
            c.That(cfg.Machines.Count == 2 && cfg.Machines[0].Name == "Workshop" && cfg.Machines[0].Code == "WS"
                && cfg.Accounts[0].Name == "Old desk" && cfg.Accounts[0].RunnerRepos.Count == 1,
                "TC-301 fleet names and codes replace old machine names only, validated sources count once");
            MachineIndex map = new MachineIndex(cfg.Machines);
            c.Eq("Workshop", map.Register(new RunnerInfo { Name = "legacy-1" }), "TC-301 keep globs via former PC name");
            c.Eq("Side lab", map.Register(new RunnerInfo { Name = "bench-9" }), "TC-301 literal fleet prefix");
            c.Eq("Side lab", map.Register(new RunnerInfo { Name = "opaque", Host = "lab-host" }), "TC-301 registration host");
            c.Eq("Workshop", map.Register(new RunnerInfo { Name = "rotation", Labels = { "machine:Old desk" } }), "TC-301 registration label");
            string[] ids = { "phone-special-host", "mobile-ci-1", "mobile-ci-2", "bench-2", "orphan-a", "orphan-b" };
            List<object> data = new List<object>();
            for (int i = 0; i < ids.Length; i++)
                data.Add(D("id", i + 1, "name", ids[i], "status", i == 3 ? "offline" : "online", "busy", i == 2,
                    "labels", new object[] { D("name", "self-hosted"), D("name", i < 3 ? "macOS" : "Linux"), D("name", i < 3 ? "mobile" : "other") }));
            FakeFetcher f = new FakeFetcher();
            string path = "/repos/acme/app/actions/";
            f.Answers[path + "runners?per_page=100"] = D("total_count", data.Count, "runners", data.ToArray());
            f.Answers[path + "runs?status=in_progress&per_page=100"] = Runs(1, Run("acme/app", 401, "Checks", "main", 0, 4, "t"));
            f.Answers[path + "runs/401/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                Job("acme/app", 10, "test " + ids[0], "in_progress", ids[2], 4, new string[0], Steps, 2),
                Job("acme/app", 11, "test", "queued", null, 3, new string[] { "self-hosted", "mobile" }, Steps, 0) });
            f.Answers[path + "runs?status=queued&per_page=100"] = Runs(1, D("status", "queued", "created_at", T(Now.AddMinutes(-20)),
                "html_url", "https://github.com/acme/app/actions/runs/402"));
            f.Answers[path + "runs/402/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                Job("acme/app", 12, "build", "queued", null, 16, new string[] { "self-hosted", "mobile" }, Steps, 0),
                Job("acme/app", 13, "ship", "queued", null, 2, new string[] { "self-hosted", ids[5] }, Steps, 0) });
            Collector collector = new Collector(cfg, a => f);
            Snapshot snap = collector.Round(Now);
            MachineView mac = Find(snap, "Workshop"), lab = Find(snap, "Side lab"), unknown = Find(snap, Model.OtherName), waiting = Find(snap, Model.WaitingName);
            c.That(mac != null && mac.RunnersTotal == 3 && mac.RunnersOnline == 3 && mac.RunnersBusy == 1 && mac.Jobs.Count == 1,
                "TC-302 3 distinct registrations on the only Mac share 1 machine");
            c.That(lab != null && lab.NeedsAttention && lab.RunnersOnline == 0 && lab.RunnersTotal == 1, "TC-302 offline host needs attention");
            c.That(unknown != null && unknown.RunnersTotal == 2 && unknown.Queued == 0 && waiting != null && waiting.Queued == 1 && snap.Machines.Count == 4,
                "TC-303 unmatched registrations share 1 Unknown machine row; unassigned queued job waits for a runner");
            c.That(mac != null && mac.Queued == 2 && mac.QueueText(Now) == "2 queued · oldest 17 min" && snap.QueuedCount == 1,
                "TC-305 waiting jobs from active and queued runs, separate from repo run count");
            string denied = path + "runs/402/jobs?filter=latest&per_page=100";
            Collector again = new Collector(cfg, a => f);
            int all = again.Round(Now).Jobs.Count;
            f.FailPath[denied] = 502;
            Snapshot failed = again.Round(Now.AddSeconds(61));
            c.That(failed.PartialQueue && failed.QueuedCount == 1 && failed.Jobs.Count == all && failed.Jobs.FindAll(delegate(JobRow j) { return j.Old && j.ReadUtc == Now; }).Count == 2, "TC-324 a queued run whose job list fails keeps its last jobs, marked old (" + failed.Jobs.Count + " of " + all + ")");
            f.FailPath[denied] = 403;
            Snapshot refused = again.Round(Now.AddSeconds(122));
            c.That(refused.PartialQueue && refused.QueuedCount == 1 && refused.Jobs.Count == all - 2, "TC-305 a denied job list keeps run totals without guesses");
            f.FailPath.Clear();
            cfg.Accounts[0].RunnerRepos.Add("acme/extra");
            f.Answers["/repos/acme/extra/actions/runners?per_page=100"] = D("total_count", 1,
                "runners", new object[] { D("id", 1, "name", "bench-8", "status", "online") });
            Snapshot collision = new Collector(cfg, a => f).Round(Now);
            c.Eq(2, Find(collision, "Side lab").RunnersTotal, "TC-306 identical GitHub ids in 2 repos both count");
            map.Register(new RunnerInfo { Id = 1, Scope = "acme/app", Name = ids[0], Host = "Workshop" });
            map.Register(new RunnerInfo { Id = 1, Scope = "acme/extra", Name = "bench-8" });
            c.Eq("Side lab", map.Resolve(new JobRow { Repo = "acme/extra", RunnerId = 1 }), "TC-306 resolve ids within the job's repo");
            c.Eq(Model.WaitingName, map.Resolve(new JobRow { Status = "queued", Labels = "Workshop,Side lab" }),
                "TC-303 ambiguous unassigned jobs wait for a runner, never guessed");

            List<string> output = new List<string>();
            Painter.RenderedText = output;
            try
            {
                List<PillCell> cells = Painter.Cells(snap, cfg, Now, false, true, 0);
                using (Painter.Pill(cells, Palette.For(true), 1f, false)) { }
                using (Painter.Card(snap, cfg, Palette.For(true), 1f, false, Now, 0, null, "", null, null, 1536, null, 872)) { }
                output.Add(Painter.AccessibleText(cells));
                output.Add(Painter.CardAccessibleText(snap, cfg, Now));
                using (AllViewForm detail = new AllViewForm(new Settings { ViewMachine = "Old desk PC" }))
                {
                    detail.SetData(snap);
                    foreach (System.Windows.Forms.Control ctl in detail.Controls)
                    {
                        System.Windows.Forms.ListView list = ctl as System.Windows.Forms.ListView;
                        if (list != null)
                        {
                            foreach (System.Windows.Forms.ColumnHeader h in list.Columns) output.Add(h.Text);
                            foreach (System.Windows.Forms.ListViewItem item in list.Items)
                                foreach (System.Windows.Forms.ListViewItem.ListViewSubItem sub in item.SubItems) output.Add(sub.Text);
                        }
                        foreach (System.Windows.Forms.Control field in ctl.Controls)
                            foreach (System.Windows.Forms.Control child in field.Controls)
                                if (child is System.Windows.Forms.ComboBox)
                                    foreach (object item in ((System.Windows.Forms.ComboBox)child).Items) output.Add(item.ToString());
                    }
                }
            }
            finally { Painter.RenderedText = null; }
            string text = string.Join("|", output.ToArray());
            c.That(output.Contains("Workshop") && output.Contains("3 of 3 online") && output.Contains("1 busy")
                && output.Contains("2 queued · oldest 17 min") && output.Contains("Needs attention") && output.Contains("Unknown machine")
                && !text.Contains("Old desk PC") && !output.Contains("Runner"), "TC-304 real drawn labels and detail columns use fleet names and counts");
            foreach (string id in ids) c.That(text.IndexOf(id, StringComparison.OrdinalIgnoreCase) < 0, "TC-304 registration absent from rendered text: " + id);
        }

        static void RunnerMatchingChecks(Checks c)
        {
            Config cfg = Config.Parse(Json.Write(D("accounts", new object[] { D("name", "acme", "orgs", new string[] { "acme" }, "runner_orgs", new string[] { "acme" }) },
                "machines", new object[0])));
            cfg.ApplyFleet(Json.Write(D("machines", new object[] {
                D("name", "Workshop", "code", "WS", "os", "macOS", "runners", new string[] { "workshop-" }),
                D("name", "Side lab", "code", "SL", "os", "Linux", "runners", new string[] { "side-lab-" }) })));
            List<RunnerInfo> shared = new List<RunnerInfo> {
                new RunnerInfo { Id = 1, Name = "workshop-1", Scope = "acme/", Status = "online", Labels = { "self-hosted", "shared-pool" } },
                new RunnerInfo { Id = 2, Name = "side-lab-1", Scope = "acme/", Status = "online", Labels = { "self-hosted", "shared-pool" } }
            };

            // TC-307: an in_progress job with no runner assigned yet is Waiting for a runner, never Unknown machine.
            JobRow starting = new JobRow { Repo = "acme/api", Status = "in_progress", Runner = "", RunnerId = 0, Labels = "self-hosted,shared-pool", StartedUtc = Now.AddMinutes(-1) };
            List<MachineView> m307 = Model.BuildMachines(new List<JobRow> { starting }, cfg.Machines, shared);
            c.Eq(Model.WaitingName, starting.Machine, "TC-307 starting job without runner goes to Waiting for a runner");
            c.That(!m307.Exists(delegate(MachineView mv) { return mv.Name == Model.OtherName; }), "TC-307 starting job without runner never creates Unknown machine");
            MachineView w307 = m307.Find(delegate(MachineView mv) { return mv.Name == Model.WaitingName; });
            c.That(w307 != null && w307.Jobs.Count == 1 && !w307.NeedsAttention, "TC-307 Waiting for a runner holds the starting job without Needs attention");
            // A machine running a job is online even when no runner list could be read (0 of 0): never Needs attention.
            JobRow onWorkshop = new JobRow { Repo = "acme/api", Status = "in_progress", Runner = "workshop-1", RunnerId = 1, Labels = "self-hosted", StartedUtc = Now.AddMinutes(-2) };
            MachineView busyNoList = Model.BuildMachines(new List<JobRow> { onWorkshop }, cfg.Machines, null).Find(delegate(MachineView mv) { return mv.Name == "Workshop"; });
            c.That(busyNoList != null && busyNoList.Jobs.Count == 1 && busyNoList.RunnersTotal == 0 && !busyNoList.NeedsAttention
                && busyNoList.Summary(Now).IndexOf("Needs attention", StringComparison.Ordinal) < 0, "a machine running a job never needs attention, even with 0 runners read");
            MachineView idleNoList = Model.BuildMachines(new List<JobRow>(), cfg.Machines, null).Find(delegate(MachineView mv) { return mv.Name == "Workshop"; });
            c.That(idleNoList != null && idleNoList.NeedsAttention, "a listed machine with no online runner and no job still needs attention");
            List<RunnerInfo> offWorkshop = new List<RunnerInfo> { new RunnerInfo { Id = 1, Name = "workshop-1", Scope = "acme/", Status = "offline" } };
            MachineView busyAllOff = Model.BuildMachines(new List<JobRow> { onWorkshop }, cfg.Machines, offWorkshop).Find(delegate(MachineView mv) { return mv.Name == "Workshop"; });
            c.That(busyAllOff != null && busyAllOff.Jobs.Count == 1 && busyAllOff.RunnersTotal == 1 && busyAllOff.NeedsAttention, "a machine whose listed runners are all offline still needs attention, even with a job shown running");
            Snapshot s307 = new Snapshot { TakenUtc = Now, Jobs = new List<JobRow> { starting }, Machines = m307 };
            List<PillCell> p307 = Painter.Cells(s307, cfg, Now, false, true, 0);
            c.That(p307.Exists(delegate(PillCell cell) { return cell.Code == "Waiting" && cell.Value == "1"; })
                && !p307.Exists(delegate(PillCell cell) { return cell.Code == Model.OtherName; }), "TC-307 wide pill shows Waiting 1 and no Unknown machine");

            // TC-308: queued jobs with no runner yet (ambiguous, conflicting or unmatched labels) go to Waiting for a runner, never Unknown machine, and add no pill cell.
            JobRow qShared = new JobRow { Repo = "acme/api", Status = "queued", Runner = "", RunnerId = 0, Labels = "self-hosted,shared-pool", CreatedUtc = Now.AddMinutes(-5) };
            JobRow qConflict = new JobRow { Repo = "acme/api", Status = "queued", Runner = "", RunnerId = 0, Labels = "Workshop,Side lab", CreatedUtc = Now.AddMinutes(-2) };
            List<MachineView> m308 = Model.BuildMachines(new List<JobRow> { qShared, qConflict }, cfg.Machines, shared);
            c.Eq(Model.WaitingName, qShared.Machine, "TC-308 queued job on shared pool goes to Waiting for a runner");
            c.Eq(Model.WaitingName, qConflict.Machine, "TC-308 queued job with conflicting labels goes to Waiting for a runner");
            c.That(!m308.Exists(delegate(MachineView mv) { return mv.Name == Model.OtherName; }), "TC-308 queued runner-less jobs never create Unknown machine");
            Snapshot s308 = new Snapshot { TakenUtc = Now, Jobs = new List<JobRow> { qShared, qConflict }, Machines = m308 };
            List<PillCell> p308 = Painter.Cells(s308, cfg, Now, false, true, 0);
            c.That(!p308.Exists(delegate(PillCell cell) { return cell.Code == "Waiting" || cell.Code == Model.OtherName; }), "TC-308 queued-only waiting jobs add neither Waiting nor Unknown machine on the pill");

            // TC-309: GitHub-hosted labels without self-hosted classify as GitHub cloud even when runner_name is empty; self-hosted keeps self-hosted.
            List<JobRow> cloudJobs = new List<JobRow> {
                new JobRow { Repo = "acme/api", Status = "queued", Labels = "ubuntu-latest", CreatedUtc = Now.AddMinutes(-1) },
                new JobRow { Repo = "acme/api", Status = "in_progress", Labels = "ubuntu-24.04", StartedUtc = Now.AddMinutes(-1) },
                new JobRow { Repo = "acme/api", Status = "queued", Labels = "windows-2025", CreatedUtc = Now.AddMinutes(-1) },
                new JobRow { Repo = "acme/api", Status = "queued", Labels = "macos-15", CreatedUtc = Now.AddMinutes(-1) },
                new JobRow { Repo = "acme/api", Status = "queued", Labels = "ubuntu-slim", CreatedUtc = Now.AddMinutes(-1) },
                new JobRow { Repo = "acme/api", Status = "queued", Labels = "self-hosted,ubuntu-24.04", CreatedUtc = Now.AddMinutes(-1) }
            };
            Model.BuildMachines(cloudJobs, cfg.Machines, shared);
            c.That(cloudJobs[0].Machine == Model.CloudName && cloudJobs[1].Machine == Model.CloudName && cloudJobs[2].Machine == Model.CloudName
                && cloudJobs[3].Machine == Model.CloudName && cloudJobs[4].Machine == Model.CloudName,
                "TC-309 GitHub-hosted labels without runner_name resolve to GitHub cloud");
            c.Eq(Model.WaitingName, cloudJobs[5].Machine, "TC-309 self-hosted plus ubuntu-24.04 stays self-hosted (Waiting for a runner, not GitHub cloud)");

            // TC-310: repo-scoped runners on a watched repo not listed in runner_repos are auto-discovered so their jobs match the host.
            FakeFetcher f = new FakeFetcher();
            f.Answers["/orgs/acme/repos?type=all&sort=pushed&per_page=100&page=1"] = new object[] {
                Repo("acme/mobile", 0, false), Repo("acme/empty", 0, false) };
            f.Answers["/orgs/acme/actions/runners?per_page=100"] = D("total_count", 1, "runners", new object[] {
                D("id", 2, "name", "side-lab-1", "os", "Linux", "status", "online", "busy", false,
                  "labels", new object[] { D("name", "self-hosted"), D("name", "Linux") }) });
            f.Answers["/repos/acme/mobile/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run("acme/mobile", 501, "Mobile CI", "main", 0, 5, "u1"));
            f.Answers["/repos/acme/mobile/actions/runs/501/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                D("id", 1501, "name", "android-test", "status", "in_progress", "runner_id", 25, "runner_name", "mobile-ci-1",
                  "html_url", "https://github.com/acme/mobile/actions/runs/501/job/1501",
                  "started_at", T(Now.AddMinutes(-5)), "created_at", T(Now.AddMinutes(-6)),
                  "labels", new string[] { "self-hosted", "mobile-tag" }, "steps", new object[0]),
                Job("acme/mobile", 1502, "android-lint", "queued", null, 2, new string[] { "self-hosted", "mobile-tag" }, new string[0], 0) });
            f.Answers["/repos/acme/mobile/actions/runs?status=queued&per_page=100"] = Runs(0);
            f.Answers["/repos/acme/mobile/actions/runners?per_page=100"] = D("total_count", 1, "runners", new object[] {
                D("id", 25, "name", "mobile-ci-1", "os", "macOS", "status", "online", "busy", true,
                  "labels", new object[] { D("name", "self-hosted"), D("name", "macOS"), D("name", "mobile-tag") }) });
            f.Answers["/repos/acme/empty/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run("acme/empty", 502, "Check", "main", 0, 1, "u1"));
            f.Answers["/repos/acme/empty/actions/runs/502/jobs?filter=latest&per_page=100"] = D("jobs", new object[] {
                Job("acme/empty", 1503, "wait", "queued", null, 1, new string[] { "self-hosted", "unregistered-tag" }, new string[0], 0) });
            f.Answers["/repos/acme/empty/actions/runs?status=queued&per_page=100"] = Runs(0);
            f.Answers["/repos/acme/empty/actions/runners?per_page=100"] = D("total_count", 0, "runners", new object[0]);
            Collector col = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f; });
            Snapshot s310 = col.Round(Now);
            MachineView ws310 = Find(s310, "Workshop");
            c.That(ws310 != null && ws310.Jobs.Count == 1 && ws310.Queued == 1 && ws310.RunnersOnline == 1,
                "TC-310 auto-discovered repo runner matches both running and queued jobs to the only Mac");
            c.That(Find(s310, Model.OtherName) == null, "TC-310 no Unknown machine after auto-discovering repo runner");
            int callsAfterRound1 = f.Calls.Count;
            col.Round(Now.AddSeconds(15));
            List<string> round2Calls = f.Calls.GetRange(callsAfterRound1, f.Calls.Count - callsAfterRound1);
            c.That(!round2Calls.Contains("/repos/acme/mobile/actions/runners?per_page=100")
                && !round2Calls.Contains("/repos/acme/empty/actions/runners?per_page=100"),
                "TC-310 discovered and empty repo runner lists respect cooldowns on the next round");
        }

        static void Run(Checks c)
        {
            StripLayout(c);
            // Model: names, machines, text.
            c.That(Model.Glob("build-box-*", "Build-Box-12"), "glob matches case-insensitively");
            c.That(!Model.Glob("build-box-*", "build-boxer"), "glob needs the whole name");
            c.That(Model.Glob("lab-pc", "lab-pc") && !Model.Glob("lab-pc", "lab-pc-2"), "glob without * is exact");
            FleetChecks(c);
            RunnerMatchingChecks(c);
            MachineIndex empty = new MachineIndex(new List<MachineRule>());
            foreach (string id in new string[] { "build-box-3", "build-quick-12", "spare-3", "DESKTOP-AB12CD", "spare" })
                c.Eq(Model.OtherName, empty.Register(new RunnerInfo { Name = id }), "TC-286/287 no guessed host from " + id);
            c.Eq(Model.CloudName, empty.Register(new RunnerInfo { Name = "GitHub Actions 7" }), "GitHub's runners go to GitHub cloud");
            c.Eq("GH", Model.CodeFor(Model.CloudName, new List<MachineRule>()), "GitHub cloud code");
            c.Eq("MM", Model.CodeFor("mac-mini", new List<MachineRule>()), "code from 2 words");
            c.Eq("SP", Model.CodeFor("spare", new List<MachineRule>()), "code from 1 word");
            // TC-141: every machine cell has its own code; a code set in the config never changes.
            List<MachineRule> lab = new List<MachineRule>();
            MachineRule labRule = new MachineRule(); labRule.Name = "Lab PC"; labRule.Code = "LP"; labRule.Patterns.Add("lab-pc"); lab.Add(labRule);
            foreach (string codeName in new string[] { "Lab press", "Build box", "Big box", "Ghost" })
                lab.Add(new MachineRule { Name = codeName });
            lab[1].Patterns.Add("lab-pc-*"); lab[2].Patterns.Add("build-box-*"); lab[3].Patterns.Add("big-box-*");
            List<JobRow> clash = new List<JobRow>();
            foreach (string rn in new string[] { "lab-pc-1", "build-box-1", "big-box-1", "ghost-1" })
                { JobRow j = new JobRow(); j.Runner = rn; j.StartedUtc = Now; clash.Add(j); }
            JobRow cj = new JobRow(); cj.Runner = "GitHub Actions 3"; cj.StartedUtc = Now; clash.Add(cj);
            List<MachineView> cm = Model.BuildMachines(clash, lab, null);
            Dictionary<string, string> seen = new Dictionary<string, string>();
            bool unique = true;
            foreach (MachineView mv in cm) { if (seen.ContainsKey(mv.Code)) unique = false; seen[mv.Code] = mv.Name; }
            string codes = string.Join(",", cm.ConvertAll(delegate(MachineView mv) { return mv.Name + "=" + mv.Code; }).ToArray());
            c.That(unique && cm.Count == 6, "TC-141 machine codes are unique (" + codes + ")");
            c.That(cm.Exists(delegate(MachineView mv) { return mv.Name == "Lab PC" && mv.Code == "LP"; }) &&
                   cm.Exists(delegate(MachineView mv) { return mv.Name == Model.CloudName && mv.Code == Model.CloudCode; }), "TC-141 configured and cloud codes are kept (" + codes + ")");
            c.Eq("45 s", Model.Elapsed(TimeSpan.FromSeconds(45)), "elapsed seconds");
            c.Eq("12 min", Model.Elapsed(TimeSpan.FromMinutes(12.7)), "elapsed minutes");
            c.Eq("1 h 35 min", Model.Elapsed(TimeSpan.FromMinutes(95)), "elapsed hours");
            c.Eq("2 d 3 h", Model.Elapsed(TimeSpan.FromHours(51)), "elapsed days");
            c.Eq("0 s", Model.Elapsed(TimeSpan.FromSeconds(-5)), "elapsed never negative");
            c.Eq("1 job", Model.Count(1, "job", "jobs"), "count singular");
            c.Eq("1,234 jobs", Model.Count(1234, "job", "jobs"), "count plural with separator");
            c.Eq("1.2k", Painter.Short(1234), "short count");
            c.Eq("579", Painter.Short(579), "short count under 1,000");
            c.Eq("12k", Painter.Short(12345), "short count over 10,000");
            c.Eq(0, Model.QueueLevel(Now.AddMinutes(-5), Now, 10, 30), "queue 5 min is fine");
            c.Eq(1, Model.QueueLevel(Now.AddMinutes(-15), Now, 10, 30), "queue 15 min warns");
            c.Eq(2, Model.QueueLevel(Now.AddMinutes(-45), Now, 10, 30), "queue 45 min is critical");
            c.Eq(0, Model.QueueLevel(DateTime.MinValue, Now, 10, 30), "no queue time is fine");
            c.Eq(2, Painter.RunLevel(TimeSpan.FromHours(7)), "a 7 h job looks stuck");

            // Config: the example parses, values are clamped, a broken file is reported, not thrown.
            Config ex = Config.Parse(Config.Example);
            c.Eq(1, ex.Accounts.Count, "example has 1 account");
            c.That(ex.Accounts[0].Auto, "example account with no repos watches its own recent repos");
            c.Eq(1, ex.Machines.Count, "example has 1 machine rule");
            Config clamp = Config.Parse("{\"poll_seconds\": 1, \"max_calls_per_hour\": 99999, \"queue_warn_minutes\": 20, \"queue_crit_minutes\": 5, \"machines\": [{\"name\": \"x\", \"code\": \"ABCD\"}]}");
            c.Eq(10, clamp.PollSeconds, "poll interval at least 10 s");
            c.Eq(4500, clamp.MaxCallsPerHour, "hourly cap at most 4,500");
            c.Eq(20, clamp.QueueCritMinutes, "critical wait never under the warning");
            c.Eq(120, Config.Parse(Config.WithPollSeconds(SampleConfig, 120)).PollSeconds, "TC-143 menu interval replaces poll_seconds");
            c.Eq(300, Config.Parse(Config.WithPollSeconds("{ \"orgs\": [] }", 300)).PollSeconds, "TC-144 menu interval is added when the config has none");
            c.Eq(60, Config.Parse(Config.WithPollSeconds("{}", 60)).PollSeconds, "TC-145 menu interval works on an empty config");
            c.Eq(600, Config.Parse(Config.WithPollSeconds(Config.Example, 600)).PollSeconds, "TC-146 menu interval works on the example config");
            c.Eq(Config.Parse(SampleConfig).Accounts.Count, Config.Parse(Config.WithPollSeconds(SampleConfig, 60)).Accounts.Count, "TC-147 menu interval keeps the rest of the config");
            // TC-282: config numbers read like the GNOME and macOS ports (round half away from zero, clamp, true is no number).
            c.Eq(46, Config.Parse("{\"poll_seconds\": 45.7}").PollSeconds, "TC-282 a decimal poll_seconds rounds (45.7 -> 46)");
            c.Eq(45, Config.Parse("{\"poll_seconds\": 44.5}").PollSeconds, "TC-282 a half rounds away from zero (44.5 -> 45)");
            c.Eq(46, Config.Parse("{\"poll_seconds\": \" 45.7 \"}").PollSeconds, "TC-282 a numeric string reads as its number");
            c.Eq(600, Config.Parse("{\"poll_seconds\": 1e20}").PollSeconds, "TC-282 a huge poll_seconds is clamped to 600, not read as 0");
            c.Eq(30, Config.Parse("{\"poll_seconds\": true}").PollSeconds, "TC-282 true is no number: the default 30 s stays");
            c.Eq(30, Config.Parse("{\"poll_seconds\": \"fast\"}").PollSeconds, "TC-282 a word is no number: the default 30 s stays");
            // TC-283: Refresh every replaces poll_seconds whatever form it has, and never adds a second key.
            foreach (string old in new string[] { "1e2", "45.5", "\"45\"", "null", "-5", "\"a \\\" b\"", "false" })
            {
                string w = Config.WithPollSeconds("{\"poll_seconds\": " + old + ", \"orgs\": []}", 60);
                c.That(Config.Parse(w).PollSeconds == 60 && w.IndexOf("poll_seconds") == w.LastIndexOf("poll_seconds") && w.Contains("\"orgs\": []"),
                       "TC-283 Refresh every replaces poll_seconds " + old + " (" + w + ")");
            }
            // TC-284: machine names sort like GNOME and macOS: lower-cased, code unit by code unit ("-" < "_" < letters).
            c.That(Model.CompareNames("B-x", "B_x") < 0 && Model.CompareNames("B_x", "Bz") < 0 && Model.CompareNames("lab", "LAB") == 0,
                   "TC-284 machine names sort like GNOME and macOS (B-x, B_x, Bz)");
            // TC-285: a configured code keeps whole characters, an accent with its letter.
            c.Eq("éab", Model.FirstChars("éabc", 3), "TC-285 a code keeps a letter's accent");
            c.That(Program.Version.Length > 0 && Program.HomeUrl.StartsWith("https://github.com/"), "TC-148 About has a version and a link");
            c.That(Program.BrandText == "by Solarity AI · solarityai.com" && Program.BrandUrl == "https://solarityai.com", "TC-277 the menu's brand line says by Solarity AI and opens solarityai.com");
            System.Reflection.Assembly exe = typeof(Program).Assembly;
            System.Reflection.AssemblyCompanyAttribute co = (System.Reflection.AssemblyCompanyAttribute)Attribute.GetCustomAttribute(exe, typeof(System.Reflection.AssemblyCompanyAttribute));
            System.Reflection.AssemblyCopyrightAttribute cr = (System.Reflection.AssemblyCopyrightAttribute)Attribute.GetCustomAttribute(exe, typeof(System.Reflection.AssemblyCopyrightAttribute));
            System.Reflection.AssemblyProductAttribute pr = (System.Reflection.AssemblyProductAttribute)Attribute.GetCustomAttribute(exe, typeof(System.Reflection.AssemblyProductAttribute));
            System.Reflection.AssemblyFileVersionAttribute fv = (System.Reflection.AssemblyFileVersionAttribute)Attribute.GetCustomAttribute(exe, typeof(System.Reflection.AssemblyFileVersionAttribute));
            c.That(co != null && co.Company == "Solarity AI LLC" && cr != null && cr.Copyright.Contains("Solarity AI LLC") && pr != null && pr.Product == "CI Widget"
                && fv != null && fv.Version == Program.Version + ".0", "TC-278 the exe's file details name Solarity AI LLC, CI Widget and the version");
            c.Eq("ABC", clamp.Machines[0].Code, "machine code cut to 3 letters");
            c.Eq(1, clamp.Accounts.Count, "no accounts means the default account");
            Config sc = Config.Parse(SampleConfig);
            c.That(sc.Excluded("acme/sandbox-1") && !sc.Excluded("acme/web-app"), "exclude patterns");
            bool threw = false;
            try { Config.Parse("{ not json"); } catch { threw = true; }
            c.That(threw, "a broken config file throws for Load to report");
            Settings st = Settings.Parse(new string[] { "offset=120", "view.group=repo", "view.group=bogus", "view.search=api" });
            c.Eq(120, st.OffsetFromRight, "settings offset");
            c.Eq("repo", st.ViewGroup, "settings ignore an unknown group");
            c.Eq("api", st.ViewSearch, "settings search");

            // Collector on the invented org.
            Config cfg = Config.Parse(SampleConfig);
            FakeFetcher f = SampleFetcher();
            Collector col = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f; });
            Snapshot s = col.Round(Now);
            int calls1 = f.Calls.Count;
            c.Eq(4, s.ReposWatched, "archived and excluded repos are skipped");
            c.Eq(6, s.RunningCount, "6 jobs running");
            c.Eq(7, s.Jobs.Count, "plus 1 job waiting for a runner; completed jobs dropped");
            c.Eq(243, s.QueuedCount, "queued runs summed over repos");
            c.Eq("web-app", s.Queues.Count > 0 ? s.Queues[0].RepoShort : "", "longest wait first");
            c.Eq(Now.AddMinutes(-69), s.LongestQueue(Now, false).OldestUtc, "oldest queued run read from the last page");
            c.That(f.Calls.Contains("/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=3"), "the last queue page is fetched");
            c.That(!f.Calls.Exists(delegate(string p) { return p.IndexOf("sandbox", StringComparison.Ordinal) >= 0; }), "excluded repo never called");
            MachineView bb = Find(s, "Build box"), mm = Find(s, "Mac mini"), lp = Find(s, "Lab PC"), gh = Find(s, Model.CloudName);
            c.Eq(3, bb == null ? -1 : bb.Jobs.Count, "Build box runs 3 jobs");
            c.Eq(2, mm == null ? -1 : mm.Jobs.Count, "Mac mini runs 2 jobs");
            c.Eq(MachineState.Offline, lp == null ? MachineState.Unknown : lp.State, "Lab PC offline from the runner list");
            c.Eq(1, gh == null ? -1 : gh.Jobs.Count, "1 job on GitHub's cloud");
            c.Eq(Model.CloudName, s.Machines[s.Machines.Count - 1].Name, "GitHub cloud listed last");
            c.Eq("api", bb != null && bb.Jobs.Count > 0 ? bb.Jobs[0].RepoShort : "", "longest-running job first");
            JobRow e2e = s.Jobs.Find(delegate(JobRow j) { return j.Job == "e2e (chrome)"; });
            c.Eq(4348, e2e == null ? 0 : e2e.Pr, "pull request number kept");
            c.Eq("step 6/8 Upload", e2e == null ? "" : Model.StepText(e2e), "running step and count");
            c.Eq("PR 4348", e2e == null ? "" : Model.Where(e2e), "where says the PR");
            c.Eq(4800 - (calls1 - 1), s.Accounts[0].Remaining, "API calls left from the last answer");

            // The next round 10 s later: runs unchanged, so no job lists are read again, and no repo list.
            Snapshot s2 = col.Round(Now.AddSeconds(10));
            List<string> second = f.Calls.GetRange(calls1, f.Calls.Count - calls1);
            c.That(!second.Exists(delegate(string p) { return p.IndexOf("/jobs?", StringComparison.Ordinal) >= 0; }), "unchanged runs: job lists not read again");
            c.That(!second.Exists(delegate(string p) { return p.StartsWith("/orgs/acme/repos", StringComparison.Ordinal); }), "repo list kept for 10 min");
            c.That(!second.Exists(delegate(string p) { return p.IndexOf("acme/docs", StringComparison.Ordinal) >= 0; }), "a cold repo is not checked every round");
            c.Eq(6, s2.RunningCount, "same jobs on the second round");

            // A changed run is read again.
            f.Answers["/repos/acme/mobile/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run("acme/mobile", 301, "iOS", "main", 0, 3, "u2"));
            int before = f.Calls.Count;
            col.Round(Now.AddSeconds(20));
            c.That(f.Calls.GetRange(before, f.Calls.Count - before).Contains("/repos/acme/mobile/actions/runs/301/jobs?filter=latest&per_page=100"), "a changed run's jobs are read again");

            // Budget: slowed under 1,000 left, paused under 200 until the reset.
            Budget b = new Budget();
            Fetch low = new Fetch(); low.Status = 200; low.Remaining = 900; low.Limit = 5000; low.ResetUtc = Now.AddMinutes(30);
            b.Record(low, Now); c.Eq(1, b.Level(Now, 900), "under 1,000 calls left slows down");
            low.Remaining = 150; b.Record(low, Now); c.Eq(2, b.Level(Now, 900), "under 200 calls left pauses");
            c.Eq(1, b.Level(Now.AddMinutes(31), 900), "the pause ends at the reset");
            Budget b2 = new Budget();
            Fetch ok = new Fetch(); ok.Status = 200; ok.Remaining = 4000;
            for (int i = 0; i < 5; i++) b2.Record(ok, Now);
            Fetch cached = new Fetch(); cached.Status = 200; cached.FromCache = true;
            b2.Record(cached, Now);
            c.Eq(5, b2.LastHour(Now), "a 304 costs no call");
            c.Eq(1, b2.Level(Now, 5), "the hourly cap slows down");
            c.Eq(0, b2.LastHour(Now.AddMinutes(61)), "calls older than 1 h drop out");

            // A paused account makes no calls; a missing token is reported.
            FakeFetcher dead = SampleFetcher(); dead.PrepareError = "gh is not signed in as octo-dev";
            Collector dc = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)dead; });
            Snapshot ds = dc.Round(Now);
            c.Eq(0, dead.Calls.Count, "no token: no calls");
            c.Eq("acme: gh is not signed in as octo-dev", ds.FirstError, "no token: the reason is shown");
            FakeFetcher poor = SampleFetcher(); poor.Remaining = 150;
            Collector pc = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)poor; });
            pc.Round(Now);
            int pcalls = poor.Calls.Count;
            Snapshot ps = pc.Round(Now.AddSeconds(30));
            c.Eq(pcalls, poor.Calls.Count, "paused: no calls until the reset");
            c.Eq("Paused until the API limit resets", ps.Note, "paused: the card says why");
            c.Eq(300, pc.NextDelaySec(Now.AddSeconds(30)), "paused: 5 min between rounds");
            c.Eq(30, col.NextDelaySec(Now), "normal: the configured interval");

            PlannedPause(c, cfg);
            HourlyCap(c);

            // Rendering: every state draws, the card never passes its height cap, rows link to GitHub.
            Snapshot heavy = Heavy(cfg);
            foreach (bool dark in new bool[] { true, false })
            {
                Palette p = Palette.For(dark);
                foreach (Snapshot snap in new Snapshot[] { s, heavy, Failed(), new Snapshot() })
                    foreach (float scale in new float[] { 1f, 1.5f, 2f })
                    {
                        List<PillCell> cells = Painter.Cells(snap, cfg, Now);
                        using (Bitmap pill = Painter.Pill(cells, p, scale, false))
                            { c.That(pill.Height == (int)Math.Ceiling(Painter.PillH * scale), "pill height at " + scale.ToString(CultureInfo.InvariantCulture) + "x");
                              c.That(pill.HorizontalResolution == 96f, "pill drawn at 96 DPI, so text does not grow with the screen's DPI"); }
                        List<CardLink> links = new List<CardLink>();
                        int cap = (int)(700 * scale);
                        using (Bitmap card = Painter.Card(snap, cfg, p, scale, false, Now, cap, links))
                            { c.That(card.HorizontalResolution == 96f, "card drawn at 96 DPI");
                              c.That(card.Height <= cap + 40 * scale, "card fits its height cap (" + card.Height.ToString(CultureInfo.InvariantCulture) + " <= " + cap.ToString(CultureInfo.InvariantCulture) + ")"); }
                        c.That(links.Exists(delegate(CardLink l) { return l.Target == "action:showall"; }), "card has a Show all link");
                    }
                c.That(MinContrast(new Color[] { p.Text, p.SubText, p.Run, p.Queue, p.Crit, p.Link }, new Color[] { p.Bg1, p.Bg2 }) >= 4.5,
                       (dark ? "dark" : "light") + " text contrast at least 4.5:1 (" + MinContrast(new Color[] { p.Text, p.SubText, p.Run, p.Queue, p.Crit, p.Link }, new Color[] { p.Bg1, p.Bg2 }).ToString(CultureInfo.InvariantCulture) + ")");
            }
            List<PillCell> sc2 = Painter.Cells(s, cfg, Now);
            c.Eq("6", sc2[0].Value, "pill title shows the running total");
            c.That(sc2.Exists(delegate(PillCell x) { return x.Code == "LP" && x.State == MachineState.Offline && x.Value == "Off"; }), "pill shows Lab PC offline");
            PillCell qc = sc2[sc2.Count - 1];
            c.That(qc.Kind == CellKind.Queue && qc.Value == "243" && qc.Level == 2, "queue cell: count and critical wait");
            List<PillCell> fc = Painter.Cells(Failed(), cfg, Now);
            c.Eq("!", fc[0].Value, "pill shows ! when no account can read");
            // UX top 10: the "!" names its cause, so the next step is clear from the taskbar.
            c.Eq("signed out", Model.ErrorCause("401 Bad credentials"), "error cause: 401 reads signed out");
            c.Eq("rate limit", Model.ErrorCause("403 API rate limit exceeded"), "error cause: 403 limit reads rate limit");
            c.Eq("offline", Model.ErrorCause("NameResolutionFailure"), "error cause: no DNS reads offline");
            c.Eq("error", Model.ErrorCause("500 Internal Server Error"), "error cause: other errors read error");
            c.That(Painter.ErrorLine("401 Bad credentials").StartsWith("signed out · sign in again"), "failed account row names the next step");
            c.That(fc[0].Spoken.StartsWith("CI Widget: no fresh data, "), "pill title speaks its cause (" + fc[0].Spoken + ")");
            List<PillCell> fw = Painter.Cells(Failed(), cfg, Now, false, true, 0);
            c.Eq("…", Painter.MarkReading(Painter.Cells(s, cfg, Now), true)[0].Value, "Refresh now shows … on the pill until GitHub answers");
            c.Eq("6", Painter.MarkReading(Painter.Cells(s, cfg, Now), false)[0].Value, "pill keeps its total when not refreshing");
            c.That(fw[0].Wide && fw[0].Code.StartsWith("CI · ") && fc[0].Code == fw[0].Code, "wide and usual pill titles show the cause over ! (" + fw[0].Code + ")");
            // TC-142: without fresh data the queue reads as unknown, never as 0.
            PillCell fq = fc[fc.Count - 1];
            c.That(fq.Kind == CellKind.Queue && fq.Value == "–" && fq.Spoken == "queue unknown", "TC-142 queue unknown when every account fails (" + fq.Value + " / " + fq.Spoken + ")");
            List<PillCell> lc = Painter.Cells(new Snapshot(), cfg, Now);
            PillCell lq = lc[lc.Count - 1];
            c.That(lq.Kind == CellKind.Queue && lq.Value == "…" && lq.Spoken == "queue unknown", "TC-142 queue shows … while reading (" + lq.Value + " / " + lq.Spoken + ")");
            PillCell sq = Painter.Cells(s, cfg, Now.AddMinutes(10)).FindLast(delegate(PillCell x) { return x.Kind == CellKind.Queue; });
            c.That(sq.Value == "243" && sq.Level == 2, "TC-142 the queue keeps its last count when the data is 10 min old (" + sq.Value + ")");
            // TC-281: when no account can read, the card names the last try, never "0 repos watched".
            string fsub = Painter.SubLine(Failed(), false, Now);
            c.That(fsub.StartsWith("CI now · Last try ") && !fsub.Contains("watched"), "TC-281 card sub line names the last try when no account can read (" + fsub + ")");
            string ksub = Painter.SubLine(s, true, Now);
            c.That(ksub.StartsWith("CI now · ") && ksub.Contains(" watched · Updated "), "TC-281 card sub line keeps the repo count when GitHub was read (" + ksub + ")");
            List<PillCell> stale = Painter.Cells(s, cfg, Now.AddMinutes(10));
            c.That(stale[0].Value == "6" && stale[0].Code == "Old CI data" && stale[0].Level == 0, "pill keeps the last total under Old CI data when the data is 10 min old (" + CellFacts(stale[0]) + ")");
            List<CardLink> sl = new List<CardLink>();
            using (Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 2000, sl)) { }
            c.That(sl.Exists(delegate(CardLink l) { return l.Target.StartsWith("https://github.com/acme/web-app/actions/runs/1/job/", StringComparison.Ordinal); }), "job rows open the job on GitHub");
            c.That(Painter.CardAccessibleText(s, cfg, Now).IndexOf("Build box", StringComparison.Ordinal) >= 0, "card has text for screen readers");
            c.That(Painter.AccessibleText(sc2).IndexOf("Lab PC offline", StringComparison.Ordinal) >= 0, "pill has text for screen readers");

            // The view filter of the Show all window.
            List<JobRow> all = s.Jobs;
            c.Eq(3, ViewFilter.Apply(all, "", "Build box", "", "elapsed").Count, "filter by machine");
            c.Eq(1, ViewFilter.Apply(all, "", "", "queued", "elapsed").Count, "filter by status");
            c.Eq(1, ViewFilter.Apply(all, "E2E chrome", "", "", "elapsed").Count, "search: every word must match");
            c.That(ViewFilter.EmptyText(5, true).Contains("clear") && ViewFilter.EmptyText(0, false).StartsWith("No jobs") && ViewFilter.EmptyText(5, false) == "", "Show all: an empty list says why and how to clear the filters");
            c.Eq("api", ViewFilter.Apply(all, "", "", "running", "elapsed")[0].RepoShort, "sort by elapsed, longest first");
            c.Eq("api", ViewFilter.Apply(all, "", "", "", "repo")[0].RepoShort, "sort by repo");

            QaRegression(c, cfg, s);
            Wave2(c, cfg, s);
            Wave3(c, cfg, s);
            Completed24h(c, cfg, s);
            OldData(c, cfg, s);
            CacheChecks(c);
        }

        // A read of every repo at Now, then rounds at later times in which acme/web-app can't be read.
        static Snapshot OneRepoFails(Config cfg, params DateTime[] rounds)
        {
            FakeFetcher f = SampleFetcher();
            Collector k = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f; });
            Snapshot x = k.Round(Now);
            f.FailPath["/repos/acme/web-app/actions/runs?status=in_progress&per_page=100"] = 502;
            foreach (DateTime t in rounds) x = k.Round(t);
            return x;
        }

        static string CellFacts(PillCell x)
        {
            return string.Join("/", new string[] { x.Kind.ToString(), x.Code, x.Value, x.Level.ToString(CultureInfo.InvariantCulture), x.State.ToString(), x.Spoken, x.Frac.ToString("0.###", CultureInfo.InvariantCulture) });
        }

        // Data that is only old (#354): every cell stays as it was, the running cell alone says so, and time that passes
        // without a read starts no warning.
        static void OldData(Checks c, Config cfg, Snapshot s)
        {
            int vl;
            foreach (string pill in new string[] { "usual", "wide", "compact" })
            {
                List<PillCell> was = Painter.Cells(s, cfg, Now, pill == "compact", pill == "wide", 3, 27, Painter.MaxWideName, SampleExtras());
                List<PillCell> old = Painter.Cells(s, cfg, Now.AddMinutes(60), pill == "compact", pill == "wide", 3, 27, Painter.MaxWideName, SampleExtras());
                c.That(old[0].Value == was[0].Value && old[0].Value == "6" && old[0].Level == 0 && old[0].Code == "Old CI data" && old[0].Spoken == "6 jobs running, old CI data",
                       "TC-321 old data: the " + pill + " pill keeps the last running number under Old CI data (" + CellFacts(old[0]) + ")");
                string a = string.Join("|", was.GetRange(1, was.Count - 1).ConvertAll<string>(CellFacts).ToArray()), b = string.Join("|", old.GetRange(1, old.Count - 1).ConvertAll<string>(CellFacts).ToArray());
                c.That(a == b, "TC-321 old data: every other cell of the " + pill + " pill is as with fresh data (" + (a == b ? "same" : a + " -> " + b) + ")");
            }
            Snapshot young = Aging(cfg);
            string fresh = Painter.Verdict(young, cfg, Now, out vl);
            c.That(vl == 0 && Painter.Verdict(young, cfg, Now.AddHours(3), out vl) == fresh && vl == 0, "TC-323 old data starts no \"job may be stuck\" and no \"Queue backing up\" (" + fresh + " -> " + Painter.Verdict(young, cfg, Now.AddHours(3), out vl) + ")");
            PillCell yq = Painter.Cells(young, cfg, Now.AddHours(3)).FindLast(delegate(PillCell x) { return x.Kind == CellKind.Queue; });
            c.That(yq.Value == "2" && yq.Level == 0, "TC-323 old data: the queue cell starts no warning (" + CellFacts(yq) + ")");
            c.Eq(0, Alerts.Due(young, cfg, new Settings(), new AlertBook(), Now.AddHours(3)).Count, "TC-323 old data starts no alert");

            // The card's notice: in the Running heading, with rows, with 0 rows and on a short card; not while the data is fresh.
            Snapshot calm = QuietSnapshot(cfg);
            c.Eq("Old CI data · 0 jobs", RunningNote(calm, cfg, Now.AddMinutes(12)), "TC-322 old data with 0 running jobs: the notice is in the Running heading");
            c.Eq("Old CI data · 6 jobs", RunningNote(s, cfg, Now.AddMinutes(12)), "TC-322 old data with 6 running jobs: the notice is in the Running heading");
            c.That(RunningNote(calm, cfg, Now) == null && RunningNote(s, cfg, Now) == "6 jobs", "TC-322 fresh data: no notice, and no Running heading with 0 running jobs");
            foreach (Size area in new Size[] { new Size((int)Painter.NarrowCardW, 1000), new Size(1100, 620), new Size(1100, 1000), new Size(2200, 620), new Size(2200, 1000) })
                foreach (Snapshot x in new Snapshot[] { calm, s, Heavy(cfg) })
                {
                    Painter.CardInfo ci = new Painter.CardInfo();
                    using (Painter.Card(x, cfg, Palette.For(true), 1f, false, Now.AddMinutes(12), 4000, null, "", SampleTrend(), SampleFailures(), area.Width, ci, area.Height)) { }
                    c.That(ci.Running == "Old CI data · " + Model.Count(x.RunningCount, "job", "jobs") && ci.Overflow == 0, "TC-322 the notice has its place at " + area.Width + " x " + area.Height + " with " + x.RunningCount + " jobs (" + ci.Running + ", overflow " + ci.Overflow + ")");
                }

            // 1 repo that can't be read: its last jobs and queue stay, marked old; every other repo is fresh.
            Snapshot part = OneRepoFails(cfg, Now.AddMinutes(1), Now.AddMinutes(8));
            DateTime at = Now.AddMinutes(8);
            Predicate<JobRow> web = delegate(JobRow j) { return j.Repo == "acme/web-app"; };
            c.That(part.RunningCount == 6 && part.QueuedCount == 243 && part.Jobs.FindAll(web).Count == 4 && part.Jobs.TrueForAll(delegate(JobRow j) { return j.Old == web(j); }) && part.Queues.TrueForAll(delegate(QueueRow q) { return q.Old == (q.Repo == "acme/web-app"); }),
                   "TC-324 1 failed repo keeps its last jobs and queue, and only that repo is old (" + part.RunningCount + " running, " + part.QueuedCount + " queued)");
            c.That(part.Jobs.TrueForAll(delegate(JobRow j) { return j.ReadUtc == (web(j) ? Now : at); }) && part.Queues.TrueForAll(delegate(QueueRow q) { return q.ReadUtc == (q.Old ? Now : at); }) && part.TakenUtc == at,
                   "TC-324 the round is stamped fresh only for the repos that were read");
            JobRow webJob = part.Jobs.Find(delegate(JobRow j) { return j.Job == "build"; }), apiJob = part.Jobs.Find(delegate(JobRow j) { return j.Job == "publish"; });
            c.That(part.RunTime(webJob, at) == TimeSpan.FromMinutes(12) && part.RunTime(apiJob, at) == TimeSpan.FromMinutes(103), "TC-324 the failed repo's times stop at its last read (" + part.RunTime(webJob, at) + ", " + part.RunTime(apiJob, at) + ")");
            PillCell pt = Painter.Cells(part, cfg, at)[0];
            c.That(pt.Value == "6" && pt.Code == Painter.RunningTitle && RunningNote(part, cfg, at) == "6 jobs", "TC-324 1 failed repo does not mark the whole pill or card (" + CellFacts(pt) + ")");
            Snapshot late = Aging(cfg);
            late.Jobs[0].Old = true; late.Jobs[0].ReadUtc = Now; late.Queues[0].Old = true; late.Queues[0].ReadUtc = Now; late.TakenUtc = Now.AddHours(3);
            c.That(Painter.Verdict(late, cfg, Now.AddHours(3), out vl) == fresh && vl == 0 && Alerts.Due(late, cfg, new Settings(), new AlertBook(), Now.AddHours(3)).Count == 0, "TC-324 a failed repo in a fresh round starts no warning and no alert (" + Painter.Verdict(late, cfg, Now.AddHours(3), out vl) + ")");
            late.Queues[0].OldestUtc = Now.AddHours(-2);
            AlertBook sent = new AlertBook(); sent.Sent["q:30"] = Now; sent.Sent["q:60"] = Now;
            c.That(Alerts.Due(late, cfg, new Settings(), new AlertBook(), Now.AddHours(3)).Count == 0 && Alerts.Due(late, cfg, new Settings(), sent, Now.AddHours(3)).Count == 0 && sent.Sent.Count == 2, "TC-324 a failed repo with a long wait starts no alert and does not re-arm one that was sent");

            // No repo can be read: the snapshot keeps the time of the last good read, so it ages; 1 good read ends that.
            FakeFetcher f = SampleFetcher();
            Collector k = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f; });
            k.Round(Now);
            foreach (string r in new string[] { "web-app", "api", "mobile", "docs" }) f.FailPath["/repos/acme/" + r + "/actions/runs?status=in_progress&per_page=100"] = 502;
            Snapshot none = k.Round(Now.AddSeconds(60)), none2 = k.Round(Now.AddSeconds(200));
            c.That(none.TakenUtc == Now && !none.OnlyOld(cfg, Now.AddSeconds(60)) && none2.TakenUtc == Now && Painter.Cells(none2, cfg, Now.AddSeconds(200))[0].Code == "Old CI data" && none2.RunningCount == 6,
                   "TC-325 a round that reads no repo is not stamped fresh (" + none2.TakenUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ")");
            f.FailPath.Clear();
            Snapshot again = k.Round(Now.AddSeconds(230));
            c.That(again.TakenUtc == Now.AddSeconds(230) && again.Jobs.TrueForAll(delegate(JobRow j) { return !j.Old; }) && again.Queues.TrueForAll(delegate(QueueRow q) { return !q.Old; }), "TC-325 the next good read ends it");

            // 2 accounts, 1 signed out after the first round: only its own repos are old; a repo the other one reads is fresh.
            Config two = Config.Parse("{\"accounts\":[{\"name\":\"one\",\"gh_user\":\"octo-a\",\"repos\":[\"acme/web-app\",\"acme/api\"]},{\"name\":\"two\",\"gh_user\":\"octo-b\",\"repos\":[\"acme/api\",\"acme/mobile\"]}]}");
            FakeFetcher f1 = SampleFetcher(), f2 = SampleFetcher();
            Collector k2 = new Collector(two, delegate(AccountConfig a) { return (IFetcher)(a.Name == "one" ? f1 : f2); });
            k2.Round(Now);
            f1.PrepareError = "gh is not signed in as octo-a";
            Snapshot half = k2.Round(Now.AddMinutes(8));
            c.That(half.RunningCount == 6 && half.Jobs.TrueForAll(delegate(JobRow j) { return j.Old == web(j); }) && half.Queues.TrueForAll(delegate(QueueRow q) { return q.Old == (q.Repo == "acme/web-app"); }) && Painter.Cells(half, two, Now.AddMinutes(8))[0].Value == "6",
                   "TC-326 1 signed-out account of 2: only the repos no one can read are old (" + half.RunningCount + " running, " + half.FirstError + ")");
            f2.PrepareError = "gh is not signed in as octo-b";
            Snapshot nobody = k2.Round(Now.AddMinutes(20));
            PillCell nt = Painter.Cells(nobody, two, Now.AddMinutes(60))[0];
            c.That(nt.Value == "!" && nt.Level == 2 && nt.Code == "CI · signed out", "TC-326 no account can read GitHub: the pill still shows ! (" + CellFacts(nt) + ")");
        }

        sealed class LocalResp { public int Status = 200; public string ETag; public string Body = "{}"; }
        sealed class LocalHit { public string Path = "", IfNoneMatch = ""; }

        // Minimal loopback HTTP server for GitHubFetcher ETag cache checks (127.0.0.1 only, no admin, no external network).
        sealed class LocalHttp : IDisposable
        {
            readonly TcpListener listener;
            readonly Thread thread;
            readonly object sync = new object();
            readonly List<LocalHit> hits = new List<LocalHit>();
            public Func<string, string, LocalResp> Handler;
            volatile bool stopping;
            public readonly string BaseUrl;

            public LocalHttp(Func<string, string, LocalResp> handler)
            {
                Handler = handler;
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                BaseUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                thread = new Thread(ServeLoop);
                thread.IsBackground = true;
                thread.Start();
            }

            public LocalHit LastHit()
            {
                lock (sync) return hits.Count > 0 ? hits[hits.Count - 1] : new LocalHit();
            }

            void ServeLoop()
            {
                while (!stopping)
                {
                    TcpClient client = null;
                    try { client = listener.AcceptTcpClient(); }
                    catch { if (stopping) return; continue; }
                    try
                    {
                        using (client)
                        {
                            client.ReceiveTimeout = 5000;
                            client.SendTimeout = 5000;
                            NetworkStream ns = client.GetStream();
                            StreamReader sr = new StreamReader(ns, Encoding.ASCII, false, 4096, true);
                            string reqLine = sr.ReadLine();
                            if (string.IsNullOrEmpty(reqLine)) continue;
                            string[] parts = reqLine.Split(' ');
                            string path = parts.Length >= 2 ? parts[1] : "/";
                            string inm = "";
                            string line;
                            while (!string.IsNullOrEmpty(line = sr.ReadLine()))
                            {
                                int colon = line.IndexOf(':');
                                if (colon > 0 && string.Equals(line.Substring(0, colon).Trim(), "If-None-Match", StringComparison.OrdinalIgnoreCase))
                                    inm = line.Substring(colon + 1).Trim();
                            }
                            lock (sync) hits.Add(new LocalHit { Path = path, IfNoneMatch = inm });
                            LocalResp resp = Handler != null ? Handler(path, inm) : new LocalResp();
                            byte[] bodyBytes = resp.Status == 304 ? new byte[0] : Encoding.UTF8.GetBytes(resp.Body ?? "");
                            string reason = resp.Status == 304 ? "Not Modified" : resp.Status == 200 ? "OK" : "Error";
                            StringBuilder sb = new StringBuilder();
                            sb.Append("HTTP/1.1 ").Append(resp.Status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reason).Append("\r\n");
                            sb.Append("X-RateLimit-Limit: 5000\r\n");
                            sb.Append("X-RateLimit-Remaining: 4800\r\n");
                            sb.Append("X-RateLimit-Reset: 2000000000\r\n");
                            if (resp.Status != 304)
                            {
                                sb.Append("Content-Type: application/json; charset=utf-8\r\n");
                                if (!string.IsNullOrEmpty(resp.ETag)) sb.Append("ETag: ").Append(resp.ETag).Append("\r\n");
                                sb.Append("Content-Length: ").Append(bodyBytes.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                            }
                            sb.Append("Connection: close\r\n\r\n");
                            byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());
                            ns.Write(headBytes, 0, headBytes.Length);
                            if (bodyBytes.Length > 0) ns.Write(bodyBytes, 0, bodyBytes.Length);
                            ns.Flush();
                            try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                        }
                    }
                    catch { }
                }
            }

            public void Dispose()
            {
                stopping = true;
                try { listener.Stop(); } catch { }
                try { thread.Join(2000); } catch { }
            }
        }

        static Config LoopbackConfig(string baseUrl, string keyEnv)
        {
            Config cfg = new Config();
            cfg.MaxCallsPerHour = 4500;
            cfg.PollSeconds = 30;
            AccountConfig a = new AccountConfig();
            a.Name = "acme";
            a.Api = baseUrl;
            a.TokenEnv = keyEnv;
            a.Repos.Add("acme/web-app");
            cfg.Accounts.Add(a);
            MachineRule m = new MachineRule();
            m.Name = "Build box"; m.Code = "BB"; m.Patterns.Add("build-box-*");
            cfg.Machines.Add(m);
            return cfg;
        }

        // ETag cache bounds (#470): one-shot answers never stay cached, gone runs drop their pages,
        // live addresses keep 304 reuse, and idle entries leave after 1 hour.
        static void CacheChecks(Checks c)
        {
            const string keyEnv = "CIWIDGET_SELFTEST_API_KEY";
            string prevKey = Environment.GetEnvironmentVariable(keyEnv);
            Environment.SetEnvironmentVariable(keyEnv, "loopback-test-only");
            try
            {
                // TC-327a: ReadRecent asked 48 times at 48 different times, each with an ETag, leaves 0 answers in cache.
                DateTime clock = Now;
                List<string> recentPaths = new List<string>();
                Dictionary<string, string> recentEtags = new Dictionary<string, string>(StringComparer.Ordinal);
                Dictionary<string, string> emptyEtags = new Dictionary<string, string>(StringComparer.Ordinal);
                using (LocalHttp srv = new LocalHttp(delegate(string path, string inm)
                {
                    if (path.IndexOf("status=completed", StringComparison.Ordinal) >= 0)
                    {
                        string etag;
                        if (!recentEtags.TryGetValue(path, out etag))
                        {
                            etag = "\"recent-" + (recentEtags.Count + 1).ToString(CultureInfo.InvariantCulture) + "\"";
                            recentEtags[path] = etag;
                            recentPaths.Add(path);
                        }
                        if (inm == etag) return new LocalResp { Status = 304 };
                        object body = D("total_count", 1, "workflow_runs", new object[] {
                            D("id", 5000L + recentEtags.Count, "conclusion", "success", "updated_at", T(clock.AddMinutes(-5))) });
                        return new LocalResp { Status = 200, ETag = etag, Body = Json.Write(body) };
                    }
                    string ee;
                    if (!emptyEtags.TryGetValue(path, out ee)) { ee = "\"empty-" + (emptyEtags.Count + 1).ToString(CultureInfo.InvariantCulture) + "\""; emptyEtags[path] = ee; }
                    if (inm == ee) return new LocalResp { Status = 304 };
                    return new LocalResp { Status = 200, ETag = ee, Body = Json.Write(Runs(0)) };
                }))
                {
                    Config cfg = LoopbackConfig(srv.BaseUrl, keyEnv);
                    GitHubFetcher fetcher = null;
                    Collector col = new Collector(cfg, delegate(AccountConfig a) { fetcher = new GitHubFetcher(a); return (IFetcher)fetcher; });
                    col.Clock = delegate { return clock; };
                    Snapshot lastSnap = null;
                    for (int i = 0; i < 48; i++)
                    {
                        clock = Now.AddMinutes(i * 30);
                        lastSnap = col.Round(clock);
                    }
                    c.That(recentPaths.Count == 48 && lastSnap != null && lastSnap.RecentDone.Count == 1,
                        "TC-327 ReadRecent runs 48 times at 48 different times and still reads the 24 h list (" + recentPaths.Count.ToString(CultureInfo.InvariantCulture) + " reads)");
                    int recentCached = 0;
                    foreach (string p in recentPaths)
                    {
                        Fetch probe = fetcher.Get(p);
                        if (srv.LastHit().IfNoneMatch.Length > 0 || probe.FromCache) recentCached++;
                    }
                    c.Eq(0, recentCached, "TC-327 48 reads of finished runs in 24 h (with ETags) leave 0 answers in the cache");
                }

                // TC-327b: ReadEnding does not cache its answers, gone runs (running multi-page & queued) drop cached jobs,
                // and dropping run 10 does not drop sibling run 101.
                bool runsActive = true;
                clock = Now;
                using (LocalHttp srv = new LocalHttp(delegate(string path, string inm)
                {
                    string etag = null;
                    object body = Runs(0);
                    if (path == "/repos/acme/web-app/actions/runs?status=in_progress&per_page=100")
                    {
                        etag = runsActive ? "\"ip-1\"" : "\"ip-2\"";
                        body = runsActive
                            ? Runs(2, Run("acme/web-app", 10, "CI", "main", 0, 5, "u1"), Run("acme/web-app", 101, "E2E", "main", 0, 4, "u1"))
                            : Runs(1, Run("acme/web-app", 101, "E2E", "main", 0, 4, "u1"));
                    }
                    else if (path == "/repos/acme/web-app/actions/runs?status=queued&per_page=100")
                    {
                        etag = runsActive ? "\"q-1\"" : "\"q-2\"";
                        body = runsActive
                            ? Runs(1, D("id", 20L, "name", "Deploy", "status", "queued", "created_at", T(Now.AddMinutes(-3)), "updated_at", "q1",
                                "html_url", "https://github.com/acme/web-app/actions/runs/20"))
                            : Runs(0);
                    }
                    else if (path == "/repos/acme/web-app/actions/runs/10/jobs?filter=latest&per_page=100")
                    {
                        etag = runsActive ? "\"j10-p1\"" : "\"j10-done\"";
                        body = runsActive
                            ? D("total_count", 150, "jobs", new object[] { Job("acme/web-app", 1, "build", "in_progress", "build-box-1", 5, new string[] { "self-hosted" }, Steps, 2) })
                            : D("total_count", 1, "jobs", new object[] { DoneJob("build", "success", 10, 9, 1) });
                    }
                    else if (path == "/repos/acme/web-app/actions/runs/10/jobs?filter=latest&per_page=100&page=2")
                    {
                        etag = "\"j10-p2\"";
                        body = D("total_count", 150, "jobs", new object[] { Job("acme/web-app", 2, "test", "in_progress", "build-box-1", 4, new string[] { "self-hosted" }, Steps, 2) });
                    }
                    else if (path == "/repos/acme/web-app/actions/runs/101/jobs?filter=latest&per_page=100")
                    {
                        etag = "\"j101-p1\"";
                        body = D("total_count", 1, "jobs", new object[] { Job("acme/web-app", 3, "e2e", "in_progress", "build-box-1", 4, new string[] { "self-hosted" }, Steps, 2) });
                    }
                    else if (path == "/repos/acme/web-app/actions/runs/20/jobs?filter=latest&per_page=100")
                    {
                        etag = "\"j20-p1\"";
                        body = D("total_count", 1, "jobs", new object[] { Job("acme/web-app", 4, "deploy", "queued", null, 0, new string[] { "self-hosted" }, Steps, 0) });
                    }
                    else if (path == "/repos/acme/web-app/actions/runs/10")
                    {
                        etag = "\"run10-done\"";
                        body = D("id", 10L, "status", "completed", "conclusion", "success");
                    }
                    if (etag != null && inm == etag) return new LocalResp { Status = 304 };
                    return new LocalResp { Status = 200, ETag = etag, Body = Json.Write(body) };
                }))
                {
                    Config cfg = LoopbackConfig(srv.BaseUrl, keyEnv);
                    GitHubFetcher fetcher = null;
                    Collector col = new Collector(cfg, delegate(AccountConfig a) { fetcher = new GitHubFetcher(a); return (IFetcher)fetcher; });
                    col.Clock = delegate { return clock; };
                    col.Round(clock);
                    runsActive = false;
                    clock = Now.AddMinutes(2);
                    Snapshot ended = col.Round(clock);
                    c.That(ended.Finished.Count == 1 && ended.Finished[0].Id == 10, "TC-327 ReadEnding still reads the finished run and its jobs");

                    Fetch pRun10 = fetcher.Get("/repos/acme/web-app/actions/runs/10");
                    c.That(srv.LastHit().IfNoneMatch.Length == 0 && !pRun10.FromCache, "TC-327 ReadEnding does not cache the finished run answer");
                    Fetch pJobs10 = fetcher.Get("/repos/acme/web-app/actions/runs/10/jobs?filter=latest&per_page=100");
                    c.That(srv.LastHit().IfNoneMatch.Length == 0 && !pJobs10.FromCache, "TC-327 ReadEnding does not cache the finished run jobs answer");
                    Fetch pJobs10p2 = fetcher.Get("/repos/acme/web-app/actions/runs/10/jobs?filter=latest&per_page=100&page=2");
                    c.That(srv.LastHit().IfNoneMatch.Length == 0 && !pJobs10p2.FromCache, "TC-327 a run that leaves drops every cached page of its jobs");
                    Fetch pJobs20 = fetcher.Get("/repos/acme/web-app/actions/runs/20/jobs?filter=latest&per_page=100");
                    c.That(srv.LastHit().IfNoneMatch.Length == 0 && !pJobs20.FromCache, "TC-327 a queued run that leaves drops its cached jobs");
                    Fetch pJobs101 = fetcher.Get("/repos/acme/web-app/actions/runs/101/jobs?filter=latest&per_page=100");
                    c.That(srv.LastHit().IfNoneMatch == "\"j101-p1\"" && pJobs101.FromCache, "TC-327 dropping run 10 keeps still-running sibling run 101 cached");
                }

                // TC-328 & TC-329: a repeated address sends its ETag and reuses the kept body on 304;
                // an answer nobody asked for within 1 hour leaves the cache (with a made-up clock).
                clock = Now;
                using (LocalHttp srv = new LocalHttp(delegate(string path, string inm)
                {
                    if (path == "/repos/acme/web-app/actions/runs?status=in_progress&per_page=100")
                    {
                        if (inm == "\"etag-live\"") return new LocalResp { Status = 304 };
                        return new LocalResp { Status = 200, ETag = "\"etag-live\"", Body = Json.Write(D("total_count", 7, "workflow_runs", new object[0])) };
                    }
                    if (path == "/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=3")
                    {
                        if (inm == "\"etag-old\"") return new LocalResp { Status = 304 };
                        return new LocalResp { Status = 200, ETag = "\"etag-old\"", Body = Json.Write(D("total_count", 240, "workflow_runs", new object[0])) };
                    }
                    if (path == "/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=4")
                    {
                        if (inm == "\"etag-direct\"") return new LocalResp { Status = 304 };
                        return new LocalResp { Status = 200, ETag = "\"etag-direct\"", Body = Json.Write(D("total_count", 11, "workflow_runs", new object[0])) };
                    }
                    return new LocalResp { Status = 200, Body = Json.Write(Runs(0)) };
                }))
                {
                    Config cfg = LoopbackConfig(srv.BaseUrl, keyEnv);
                    GitHubFetcher fetcher = null;
                    Collector col = new Collector(cfg, delegate(AccountConfig a) { fetcher = new GitHubFetcher(a); return (IFetcher)fetcher; });
                    col.Clock = delegate { return clock; };
                    c.Eq("", fetcher.Prepare(), "TC-328 loopback fetcher prepares with its env key");

                    Fetch a1 = fetcher.Get("/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=3");
                    Fetch b1 = fetcher.Get("/repos/acme/web-app/actions/runs?status=in_progress&per_page=100");
                    c.That(a1.Ok && !a1.FromCache && b1.Ok && !b1.FromCache, "TC-328 initial reads return 200 from server");

                    clock = Now.AddMinutes(30);
                    Fetch b2 = fetcher.Get("/repos/acme/web-app/actions/runs?status=in_progress&per_page=100");
                    c.That(srv.LastHit().IfNoneMatch == "\"etag-live\"" && b2.Ok && b2.FromCache && Json.Int(b2.Body as Dictionary<string, object>, "total_count") == 7,
                        "TC-328 an address asked for again sends its ETag and reuses the kept answer after a 304");

                    clock = Now.AddMinutes(70);
                    Fetch b3 = fetcher.Get("/repos/acme/web-app/actions/runs?status=in_progress&per_page=100");
                    c.That(srv.LastHit().IfNoneMatch == "\"etag-live\"" && b3.Ok && b3.FromCache && Json.Int(b3.Body as Dictionary<string, object>, "total_count") == 7,
                        "TC-328 an address asked within 1 hour stays cached past its first hour");

                    // Move clock to +50 min (within 1 h of Now and +70 min): if a1 was not eagerly pruned at +70 min it would still hit.
                    clock = Now.AddMinutes(50);
                    Fetch a2 = fetcher.Get("/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=3");
                    c.That(srv.LastHit().IfNoneMatch.Length == 0 && a2.Ok && !a2.FromCache,
                        "TC-329 an answer nobody asked for within 1 hour leaves the cache (made-up clock)");

                    clock = Now.AddMinutes(70);
                    Fetch c1 = fetcher.Get("/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=4");
                    clock = Now.AddMinutes(131);
                    Fetch c2 = fetcher.Get("/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=4");
                    c.That(c1.Ok && srv.LastHit().IfNoneMatch.Length == 0 && c2.Ok && !c2.FromCache,
                        "TC-329 an expired entry does not send its old ETag when asked again after 1 hour");
                }
            }
            finally { Environment.SetEnvironmentVariable(keyEnv, prevKey); }
        }

        // The text beside the card's "Running" heading, null when that heading is not on the card.
        static string RunningNote(Snapshot s, Config cfg, DateTime at)
        {
            Painter.CardInfo info = new Painter.CardInfo();
            using (Painter.Card(s, cfg, Palette.For(true), 1f, false, at, 2000, null, "", null, null, (int)Painter.NarrowCardW, info)) { }
            return info.Running;
        }

        // 1 job 10 min under the "may be stuck" limit and 1 queue 1 min under the first queue limit, both read at Now.
        static Snapshot Aging(Config cfg)
        {
            Snapshot x = new Snapshot(); x.TakenUtc = Now; x.ReposWatched = 1;
            JobRow j = new JobRow(); j.Repo = "acme/api"; j.Workflow = "CI"; j.Job = "soak"; j.Url = "https://github.com/acme/api/actions/runs/1"; j.Runner = "build-box-1"; j.StartedUtc = Now.AddMinutes(-350);
            x.Jobs.Add(j);
            QueueRow q = new QueueRow(); q.Repo = "acme/api"; q.Count = 2; q.Url = "https://github.com/acme/api/actions"; q.OldestUtc = Now.AddMinutes(1 - cfg.QueueWarnMinutes);
            x.Queues.Add(q);
            x.Machines = Model.BuildMachines(x.Jobs, cfg.Machines, null);
            AccountHealth h = new AccountHealth(); h.Name = "acme"; h.Remaining = 4000; h.Limit = 5000; x.Accounts.Add(h);
            return x;
        }

        // A collector whose fake GitHub has this many calls left.
        static Collector WithLeft(Config cfg, FakeFetcher f, int remaining)
        {
            f.Remaining = remaining;
            return new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f; });
        }

        // The age limit is the wait the widget chose plus 2 minutes; a planned pause is neutral, red stays for a real fault.
        static void PlannedPause(Checks c, Config cfg)
        {
            Func<Snapshot, int, bool> old = delegate(Snapshot x, int sec) { return Painter.Cells(x, cfg, Now.AddSeconds(sec))[0].Code == "Old CI data"; };
            string until = "until " + Now.AddMinutes(40).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            int vl;
            Snapshot p311 = WithLeft(cfg, SampleFetcher(), 150).Round(Now);
            List<PillCell> c311 = Painter.Cells(p311, cfg, Now.AddSeconds(300));
            c.That(p311.WaitSec == 300 && c311[0].Level == 0 && c311[0].Value == "6" && c311[c311.Count - 1].Value == "243", "TC-311 a planned pause of 300 s is not red and keeps its numbers (" + Painter.AccessibleText(c311) + ")");
            c.That(c311.Exists(delegate(PillCell x) { return x.Kind == CellKind.Info && x.Code == "Paused" && x.Value == until && x.Spoken == "paused " + until; }), "TC-311 the pill says until when, neutral (" + Painter.AccessibleText(c311) + ")");
            List<PillCell> small = Painter.Cells(p311, cfg, Now.AddSeconds(300), true);
            c.That(small.Count == 2 && small[0].Value == "6" && small[0].Spoken.EndsWith(", paused " + until, StringComparison.Ordinal), "TC-311 the compact pill keeps 2 cells and speaks the pause (" + Painter.AccessibleText(small) + ")");
            c.That(p311.PlannedNote && RunningNote(p311, cfg, Now.AddSeconds(300)) == "6 jobs", "TC-311 the card does not call a planned pause old data");
            Collector late = WithLeft(cfg, SampleFetcher(), 150);
            late.Round(Now);
            c.That(late.Build(Now.AddMinutes(39)).PausedUntilUtc == Now.AddMinutes(44), "TC-311 a reset before the next round: paused until that round");
            Snapshot s312 = WithLeft(cfg, SampleFetcher(), 900).Round(Now);
            c.That(s312.WaitSec == 120 && !old(s312, 174) && s312.PausedText.Length == 0, "TC-312 a slowed round of 174 s is not old");
            Snapshot s313 = WithLeft(cfg, SampleFetcher(), 4800).Round(Now);
            c.That(s313.WaitSec == 30 && !old(s313, 150) && old(s313, 151) && !old(s312, 240) && old(s312, 241) && !old(p311, 420) && old(p311, 421), "TC-313 a real stop is old data 2 min after the planned wait");
            c.That(RunningNote(p311, cfg, Now.AddSeconds(421)) == "Old CI data · 6 jobs" && Painter.Verdict(p311, cfg, Now.AddSeconds(421), out vl) == Painter.Verdict(p311, cfg, Now, out vl), "TC-313 the card's Running heading says so too");
            FakeFetcher f314 = SampleFetcher(); f314.FailAll = 401;
            Collector k314 = WithLeft(cfg, f314, 59);   // GitHub's anonymous budget comes with a 401
            foreach (int sec in new int[] { 0, 300 })
            {
                Snapshot x = k314.Round(Now.AddSeconds(sec));
                PillCell t = Painter.Cells(x, cfg, Now.AddSeconds(sec))[0];
                c.That(t.Value == "!" && t.Level == 2 && x.PausedText.Length == 0 && x.FirstError.IndexOf("refused the token", StringComparison.Ordinal) >= 0, "TC-314 a refused sign-in is red, not a pause (" + sec.ToString(CultureInfo.InvariantCulture) + " s: " + x.FirstError + ")");
            }
            f314.FailAll = 0; f314.Remaining = 4000;
            c.Eq("", k314.Round(Now.AddSeconds(600)).FirstError, "TC-314 a new sign-in is read at the next round");
        }

        // Made-up answers with a made-up clock for the hourly cap (#346). Every answer takes 0.2 s; in each round the lists
        // and jobs of the first `busy` repos are changed (3 calls each), the rest is "not changed" after its first read.
        sealed class BusyGitHub : IFetcher
        {
            readonly int repos, busy;
            public DateTime Clock = Now;
            public readonly List<DateTime> Stamps = new List<DateTime>();
            readonly HashSet<string> seen = new HashSet<string>();
            public readonly HashSet<int> Read = new HashSet<int>();

            public BusyGitHub(int repoCount, int busyRepos) { repos = repoCount; busy = busyRepos; }

            public string Prepare() { return ""; }

            public Fetch Get(string path, bool useCache) { return Get(path); }

            public void Forget(string path) { }

            public Fetch Get(string path)
            {
                Clock = Clock.AddSeconds(0.2);
                Fetch f = new Fetch();
                f.Status = 200; f.Remaining = 4800; f.Limit = 5000; f.ResetUtc = Clock.AddMinutes(40);
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(path, "/repos/acme/r(\\d+)/");
                int n = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
                string name = "acme/r" + n.ToString(CultureInfo.InvariantCulture);
                if (n > 0) Read.Add(n);
                f.FromCache = !seen.Add(path) && !(n >= 1 && n <= busy);
                if (!f.FromCache) Stamps.Add(Clock);
                object body = Runs(0);
                if (path.StartsWith("/orgs/", StringComparison.Ordinal))
                {
                    object[] list = new object[repos];
                    for (int i = 0; i < repos; i++) list[i] = Repo("acme/r" + (i + 1).ToString(CultureInfo.InvariantCulture), 0, false);
                    body = list;
                }
                else if (path.Contains("/jobs?")) body = D("total_count", 1, "jobs", new object[] { Job(name, n, "build", "in_progress", "build-box-1", 5, new string[] { "self-hosted" }, new string[] { "Build", "Test" }, 1) });
                else if (path.Contains("status=in_progress") && n <= busy) body = Runs(1, Run(name, n, "CI", "main", 0, 5, "u" + Clock.Ticks.ToString(CultureInfo.InvariantCulture)));
                else if (path.Contains("/runners?")) body = D("total_count", 0, "runners", new object[0]);
                f.Body = Json.Parse(Json.Write(body));
                return f;
            }

            // The most calls in any 60 minutes.
            public int Peak()
            {
                int most = 0, from = 0;
                for (int i = 0; i < Stamps.Count; i++)
                {
                    while ((Stamps[i] - Stamps[from]).TotalMinutes >= 60) from++;
                    most = Math.Max(most, i - from + 1);
                }
                return most;
            }
        }

        sealed class BusyRun { public Collector Col; public List<int> Waits = new List<int>(); public bool Red; public Snapshot Last; }

        static Config CapConfig(int cap, string account)
        {
            return Config.Parse("{\"accounts\": [{\"name\": \"" + account + "\", \"orgs\": [\"acme\"]}], \"machines\": [{\"name\": \"Build box\", \"code\": \"BB\", \"runners\": [\"build-box-*\"]}], \"max_calls_per_hour\": " + cap.ToString(CultureInfo.InvariantCulture) + "}");
        }

        // Rounds as the widget runs them, for this many minutes: the waits, and whether the pill or the card was ever red.
        static BusyRun BusyRounds(BusyGitHub gh, Config cfg, int minutes, Collector old)
        {
            BusyRun r = new BusyRun();
            r.Col = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)gh; }, old);
            r.Col.Clock = delegate { return gh.Clock; };
            DateTime end = gh.Clock.AddMinutes(minutes);
            while (gh.Clock < end)
            {
                r.Last = r.Col.Round(gh.Clock);
                int sec = r.Col.NextDelaySec(gh.Clock);
                r.Waits.Add(sec);
                foreach (DateTime at in new DateTime[] { gh.Clock, gh.Clock.AddSeconds(sec) })
                    if (Painter.Cells(r.Last, cfg, at)[0].Value == "!" || Painter.Cells(r.Last, cfg, at)[0].Code == "Old CI data" || r.Last.FirstError.Length > 0 || (r.Last.Note.Length > 0 && !r.Last.PlannedNote)) r.Red = true;
                gh.Clock = gh.Clock.AddSeconds(sec);
            }
            return r;
        }

        static void HourlyCap(Checks c)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            Predicate<int> normal = delegate(int x) { return x == 30; };
            foreach (int cap in new int[] { 60, 300, 900 })
            {
                BusyGitHub gh = new BusyGitHub(20, 5);
                BusyRun r = BusyRounds(gh, CapConfig(cap, "acme"), 240, null);
                string at = " a cap of " + cap.ToString(inv) + " (" + gh.Peak().ToString(inv) + " calls in 60 minutes, " + r.Waits.Count.ToString(inv) + " rounds in 4 hours)";
                c.That(gh.Peak() <= cap, "TC-315 a busy hour stays at or under" + at);
                c.That(gh.Peak() >= cap / 2 && r.Waits.Count >= 4 * cap / 30, "TC-315 the calls are used, not saved up, at" + at);
                c.That(!r.Red, "TC-315 the widget's own wait is never red at" + at);
            }
            BusyRun r316 = BusyRounds(new BusyGitHub(20, 1), CapConfig(900, "acme"), 180, null);
            c.That(r316.Waits.TrueForAll(normal) && r316.Last.Note.Length == 0, "TC-316 under the cap every wait is the configured 30 s (" + r316.Last.Note + ")");
            c.That(BusyRounds(new BusyGitHub(20, 5), CapConfig(900, "acme"), 10, null).Waits.TrueForAll(normal), "TC-316 a busy account starts at the configured 30 s too");
            BusyGitHub big = new BusyGitHub(100, 0);
            BusyRun r318 = BusyRounds(big, CapConfig(60, "acme"), 1, null);
            c.That(big.Peak() == 60 && !r318.Red && r318.Last.PartialQueue && r318.Last.Note == "Slowed down to save the API limit", "TC-318 a first round bigger than the cap stops at the cap, is not red and says why (" + big.Peak().ToString(inv) + " calls, " + r318.Last.Note + ")");
            c.Eq("round 60, last 60 min 60, cap 60", r318.Col.CallsLine, "calls.log gets the read's calls, the last hour's and the cap");
            BusyRounds(big, CapConfig(60, "acme"), 600, r318.Col);
            c.That(big.Read.Count == 100 && big.Peak() <= 60, "TC-318 the next rounds read the other repos, inside the cap (" + big.Read.Count.ToString(inv) + " repos, " + big.Peak().ToString(inv) + " calls)");
            foreach (string account in new string[] { "acme", "renamed" })
            {
                BusyGitHub edit = new BusyGitHub(20, 5);
                Collector before = BusyRounds(edit, CapConfig(60, "acme"), 1, null).Col;
                BusyRun r319 = BusyRounds(edit, CapConfig(60, account), 1, before);
                c.That(edit.Peak() <= 60 && !r319.Red, "TC-319 a changed config keeps the count of the last hour (" + account + ", " + edit.Peak().ToString(inv) + " calls)");
                if (account == "acme") c.That(r319.Last.RunningCount == 5, "TC-319 an unchanged account keeps what it has read (" + r319.Last.RunningCount.ToString(inv) + " jobs)");
            }
            FakeFetcher out320 = SampleFetcher();
            Collector k320 = new Collector(CapConfig(60, "acme"), delegate(AccountConfig a) { return (IFetcher)out320; });
            k320.Round(Now);
            out320.FailAll = 401; int calls320 = out320.Calls.Count;
            for (int i = 1; i <= 20; i++) k320.Round(Now.AddMinutes(60 + i));
            int refused320 = out320.Calls.Count - calls320;
            out320.FailAll = 0;
            c.That(refused320 == 20 && k320.Round(Now.AddMinutes(81)).FirstError.Length == 0, "TC-320 a refused sign-in costs 1 call a round, so the cap has room for the next sign-in (" + refused320.ToString(inv) + " calls)");
            // The 24-hour lists cost calls every 30 min, so free answers are checked on a small account.
            BusyGitHub free = new BusyGitHub(4, 0);
            BusyRun r317 = BusyRounds(free, CapConfig(60, "acme"), 180, null);
            c.That(r317.Waits.TrueForAll(normal) && free.Peak() <= 60, "TC-317 answers that cost no call keep the configured wait at the smallest cap (" + free.Peak().ToString(inv) + " calls)");
        }

        // Completed runs of the last 24 hours: the wide pill's "Done 24h" cell and the card's "Completed (24 h)" section.
        static void Completed24h(Checks c, Config cfg, Snapshot s)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            // TC-295: the 24-hour counts: every finished run (any result) for Done, failed ones only for Failed; a run that
            // ended 25 h ago is left out and dropped, one with no end time counts as ending now.
            List<FinishedRun> ended = new List<FinishedRun>();
            int[] agesMin = { 5, 90, 23 * 60 + 59, 25 * 60 };
            string[] results = { "success", "failure", "cancelled", "success" };
            for (int i = 0; i < agesMin.Length; i++) { FinishedRun r = FailedRun("acme/api", 700 + i, "CI"); r.Conclusion = results[i]; r.CompletedUtc = Now.AddMinutes(-agesMin[i]); ended.Add(r); }
            FinishedRun noEnd = FailedRun("acme/web-app", 710, "CI"); noEnd.Conclusion = "success"; noEnd.CompletedUtc = DateTime.MinValue; ended.Add(noEnd);
            Dictionary<long, DateTime> doneAt = new Dictionary<long, DateTime>(), failedAt = new Dictionary<long, DateTime>();
            Painter.NoteFinished(doneAt, ended, Now, false);
            Painter.NoteFinished(failedAt, ended, Now, true);
            c.Eq(4, Painter.Count24h(doneAt, Now), "TC-295 Done 24h counts every result in 24 h (a 25 h old run left out, no end time = now)");
            c.That(doneAt.Count == 4 && !doneAt.ContainsKey(703), "TC-295 the 25 h old run is dropped from memory");
            c.Eq(1, Painter.Count24h(failedAt, Now), "TC-295 Failed 24h counts only the failed run");
            c.Eq(2, Painter.Count24h(doneAt, Now.AddHours(23)), "TC-295 23 h later only the runs that ended in the 24 h before are left");
            c.Eq(0, Painter.Count24h(null, Now), "TC-295 nothing seen yet: 0");

            // TC-299: Done 24h and Failed 24h are a true rolling 24 h: GitHub's list of runs completed in the last 24 h (repos
            // pushed in 48 h) fills them, so a restart starts from the real count; a run also seen ending counts once.
            FakeFetcher f299 = SampleFetcher();
            string since299 = Now.AddHours(-24).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string recent299 = "/repos/acme/web-app/actions/runs?status=completed&created=%3E%3D" + since299 + "&per_page=100&page=1";
            f299.Answers[recent299] = D("total_count", 4, "workflow_runs", new object[] {
                D("id", 101L, "conclusion", "success", "updated_at", T(Now.AddMinutes(-30))),
                D("id", 901L, "conclusion", "failure", "updated_at", T(Now.AddHours(-20))),
                D("id", 902L, "conclusion", "success", "updated_at", T(Now.AddHours(-23))),
                D("id", 903L, "conclusion", "success", "updated_at", T(Now.AddHours(-25))) });
            Config cfg299 = Config.Parse(SampleConfig);
            Collector col299 = new Collector(cfg299, delegate(AccountConfig a) { return (IFetcher)f299; });
            Snapshot s299 = col299.Round(Now);
            c.That(s299.RecentDone.Count == 3 && !s299.RecentDone.ContainsKey(903) && s299.RecentFailed.Count == 1 && s299.RecentFailed.ContainsKey(901),
                   "TC-299 the round reads GitHub's runs completed in 24 h: 3 done, 1 failed, the 25 h old one left out (" + s299.RecentDone.Count + "/" + s299.RecentFailed.Count + ")");
            c.That(!f299.Calls.Exists(delegate(string x) { return x.StartsWith("/repos/acme/docs/actions/runs?status=completed", StringComparison.Ordinal); }),
                   "TC-299 a repo not pushed in 48 h and with nothing running (acme/docs) is not asked");
            Dictionary<long, DateTime> done299 = new Dictionary<long, DateTime>();
            FinishedRun seen299 = FailedRun("acme/web-app", 101, "CI"); seen299.Conclusion = "success"; seen299.CompletedUtc = Now.AddMinutes(-30);
            Painter.NoteFinished(done299, new List<FinishedRun> { seen299 }, Now, false);
            Painter.NoteRecent(done299, s299.RecentDone);
            c.Eq(3, Painter.Count24h(done299, Now), "TC-299 a run both seen ending and listed by GitHub counts once");
            int calls299 = f299.Calls.FindAll(delegate(string x) { return x.IndexOf("status=completed", StringComparison.Ordinal) >= 0; }).Count;
            Snapshot again299 = col299.Round(Now.AddMinutes(5));
            int calls299b = f299.Calls.FindAll(delegate(string x) { return x.IndexOf("status=completed", StringComparison.Ordinal) >= 0; }).Count;
            c.That(calls299b == calls299 && again299.RecentDone.Count == 0, "TC-299 the list is read again only after " + AccountCollector.RecentEveryMin + " min, and handed over once");

            // TC-300: the pill's 24 h counts take GitHub's run lists through Painter.NoteRound, the 1 call the widget's AfterRound
            // makes, so "Failed 24h" after a restart is GitHub's count, not only the runs seen ending since then (1.16.0 dropped
            // the lists: 8 shown, 46 on GitHub). Timed-out and could-not-start runs are failures, as in RunConclusion.
            FakeFetcher f300 = SampleFetcher();
            f300.Answers[recent299] = D("total_count", 6, "workflow_runs", new object[] {
                D("id", 911L, "conclusion", "failure", "updated_at", T(Now.AddHours(-2))),
                D("id", 912L, "conclusion", "timed_out", "updated_at", T(Now.AddHours(-3))),
                D("id", 913L, "conclusion", "startup_failure", "updated_at", T(Now.AddHours(-4))),
                D("id", 914L, "conclusion", "cancelled", "updated_at", T(Now.AddHours(-5))),
                D("id", 915L, "conclusion", "success", "updated_at", T(Now.AddHours(-6))),
                D("id", 916L, "conclusion", "failure", "updated_at", T(Now.AddHours(-25))) });
            Collector col300 = new Collector(Config.Parse(SampleConfig), delegate(AccountConfig a) { return (IFetcher)f300; });
            Snapshot s300 = col300.Round(Now);
            c.That(s300.RecentFailed.Count == 3 && s300.RecentFailed.ContainsKey(912) && s300.RecentFailed.ContainsKey(913) && !s300.RecentFailed.ContainsKey(914),
                   "TC-300 GitHub's list counts timed_out and startup_failure as failed, not cancelled (" + s300.RecentFailed.Count + ")");
            Dictionary<long, DateTime> done300 = new Dictionary<long, DateTime>(), failed300 = new Dictionary<long, DateTime>();
            FinishedRun seen300 = FailedRun("acme/web-app", 911, "CI"); seen300.CompletedUtc = Now.AddHours(-2);
            s300.Finished.Add(seen300);
            Painter.NoteRound(done300, failed300, s300, Now);
            c.Eq(3, Painter.Count24h(failed300, Now), "TC-300 Failed 24h after a restart is GitHub's 24 h count, a run also seen ending once");
            c.Eq(5, Painter.Count24h(done300, Now), "TC-300 Done 24h after a restart is GitHub's 24 h count, any result");
            Snapshot only300 = new Snapshot();
            only300.RecentFailed[921] = Now.AddHours(-1); only300.RecentFailed[922] = Now.AddHours(-23);
            Dictionary<long, DateTime> failedOnly300 = new Dictionary<long, DateTime>();
            Painter.NoteRound(new Dictionary<long, DateTime>(), failedOnly300, only300, Now);
            c.Eq(2, Painter.Count24h(failedOnly300, Now), "TC-300 a round with no run seen ending still fills Failed 24h from GitHub's list");

            // TC-296: the wide pill's "Done 24h" cell: the count in the text colour (level 0, never red), before "Failed 24h"
            // and the queue; absent at 0 and on the usual pill; the spoken text says it in full. On the fill pill it goes
            // before "Failed 24h" when room is short.
            List<PillCell> w = Painter.Cells(s, cfg, Now, false, true, 3, 27, Painter.MaxWideName, null);
            PillCell d = w.Find(delegate(PillCell x) { return x.Kind == CellKind.Done; });
            int di = w.FindIndex(delegate(PillCell x) { return x.Kind == CellKind.Done; });
            int fi = w.FindIndex(delegate(PillCell x) { return x.Kind == CellKind.Failed; });
            c.That(d != null && d.Value == "27" && d.Level == 0 && d.Code == "Done 24h" && d.Spoken == "27 runs completed in the last 24 hours",
                   "TC-296 wide pill: a \"Done 24h\" cell with every run completed in 24 h (" + (d == null ? "none" : d.Code + " " + d.Value + ", " + d.Spoken) + ")");
            c.That(di >= 0 && di + 1 == fi && w[w.Count - 1].Kind == CellKind.Queue, "TC-296 order: Done 24h, Failed 24h, then the queue");
            PillCell d0 = Painter.Cells(s, cfg, Now, false, true, 3, 0, Painter.MaxWideName, null).Find(delegate(PillCell x) { return x.Kind == CellKind.Done; });
            c.That(d0 != null && d0.Value == "0", "TC-296 no run completed in 24 h: the Done cell still shows 0 (owner 2026-12-11)");
            PillCell du = Painter.Cells(s, cfg, Now, false, false, 0, 27, Painter.MaxWideName, null).Find(delegate(PillCell x) { return x.Kind == CellKind.Done; });
            PillCell fu = Painter.Cells(s, cfg, Now, false, false, 0, 27, Painter.MaxWideName, null).Find(delegate(PillCell x) { return x.Kind == CellKind.Failed; });
            c.That(du != null && du.Value == "27" && fu != null && fu.Value == "0" && fu.Level == 0
                   && Painter.Cells(s, cfg, Now, true, true, 3, 27, Painter.MaxWideName, null).Find(delegate(PillCell x) { return x.Kind == CellKind.Done; }) == null,
                   "TC-296 the usual pill shows Done 24h and Failed 24h (0 too, not red); the compact pill has neither");
            c.That(Painter.Cells(Failed(), cfg, Now, false, true, 3, 27, Painter.MaxWideName, null).Find(delegate(PillCell x) { return x.Kind == CellKind.Done; }) == null,
                   "TC-296 no fresh data: no Done cell");
            List<PillCell> quietW = Painter.Cells(QuietSnapshot(cfg), cfg, Now, false, true, 0, 5, Painter.MaxWideName, SampleExtras());
            c.That(quietW.Exists(delegate(PillCell x) { return x.Kind == CellKind.Done; }) && !quietW.Exists(delegate(PillCell x) { return x.Code == "Jobs 24h"; }),
                   "TC-296 a quiet wide pill with Done 24h gets no JOBS 24H cell beside it (" + string.Join("|", quietW.ConvertAll<string>(Painter.Label).ToArray()) + ")");
            int caps = Painter.FillNameCaps.Length;
            string lost = "";
            for (int k = 0; k < Painter.FillSteps - 1; k++)
            {
                List<PillCell> fk = Painter.FillStepCells(k, s, cfg, Now, 3, 27, null);
                if (!fk.Exists(delegate(PillCell x) { return x.Kind == CellKind.Done && x.Value == "27"; }) || !fk.Exists(delegate(PillCell x) { return x.Kind == CellKind.Failed && x.Value == "3"; }))
                    lost += " step " + k.ToString(inv);
            }
            c.That(lost.Length == 0, "TC-296 fill pill: every step but the compact one keeps Done 24h and Failed 24h with their counts" + lost);
            int st2 = -1;
            List<PillCell> roomy = Painter.FillCells(s, cfg, Now, 3, 27, 3000, 1f, ref st2, null);
            c.That(st2 == 0 && roomy.Exists(delegate(PillCell x) { return x.Kind == CellKind.Done; }), "TC-296 fill pill with room to spare shows Done 24h");
            c.Eq(Painter.FillSteps - 1, caps + 2, "TC-296 fill steps: the compact pill stays last, the usual pill before it");

            // TC-297: the card's list: every result, the newest first, each run once, a run older than 24 h left out and
            // dropped later, at most the cap; the result chip's words.
            List<FinishedRun> round1 = new List<FinishedRun>();
            for (int i = 0; i < 4; i++) { FinishedRun r = FailedRun("acme/api", 800 + i, "CI"); r.Conclusion = results[i]; r.CompletedUtc = Now.AddMinutes(-agesMin[i]); round1.Add(r); }
            List<FinishedRun> list = Painter.AddCompleted(new List<FinishedRun>(), round1, Painter.MaxCompleted, Now);
            c.Eq("800|801|802", string.Join("|", list.ConvertAll<string>(delegate(FinishedRun r) { return r.Id.ToString(inv); }).ToArray()), "TC-297 newest first, every result, the 25 h old run left out");
            FinishedRun rerun = FailedRun("acme/api", 801, "CI"); rerun.Conclusion = "success"; rerun.CompletedUtc = Now.AddMinutes(1);
            List<FinishedRun> list2 = Painter.AddCompleted(list, new List<FinishedRun>(new FinishedRun[] { rerun }), Painter.MaxCompleted, Now.AddMinutes(1));
            c.That(list2.Count == 3 && list2[0] == rerun && list2.FindAll(delegate(FinishedRun r) { return r.Id == 801; }).Count == 1, "TC-297 a run seen again shows once, as the newest");
            List<FinishedRun> later = Painter.AddCompleted(list2, null, Painter.MaxCompleted, Now.AddHours(23));
            c.Eq("801|800", string.Join("|", later.ConvertAll<string>(delegate(FinishedRun r) { return r.Id.ToString(inv); }).ToArray()), "TC-297 23 h later the run that ended 23 h 59 min before is gone");
            List<FinishedRun> many = new List<FinishedRun>();
            for (int i = 0; i < 250; i++) { FinishedRun r = FailedRun("acme/svc", 1000 + i, "CI"); r.Conclusion = "success"; r.CompletedUtc = Now.AddMinutes(-i); many.Add(r); }
            List<FinishedRun> capped = Painter.AddCompleted(null, many, Painter.MaxCompleted, Now);
            c.That(capped.Count == Painter.MaxCompleted && capped[0].Id == 1000, "TC-297 at most " + Painter.MaxCompleted.ToString(inv) + " runs kept, the newest");
            c.Eq(0, Painter.AddCompleted(null, null, 10, Now).Count, "TC-297 nothing yet: an empty list");
            List<FinishedRun> once = Painter.AddCompleted(null, new List<FinishedRun>(new FinishedRun[] { noEnd }), 10, Now);
            c.That(once.Count == 1 && Painter.AddCompleted(once, null, 10, Now.AddMinutes(1)).Count == 0, "TC-297 a run with no end time shows for its round, then leaves");
            FinishedRun skipped = FailedRun("acme/api", 900, "CI"); skipped.Conclusion = "skipped";
            FinishedRun ok = FailedRun("acme/api", 901, "CI"); ok.Conclusion = "success";
            FinishedRun bad = FailedRun("acme/api", 902, "CI");
            FinishedRun stop = FailedRun("acme/api", 903, "CI"); stop.Conclusion = "cancelled";
            c.Eq("passed|failed|cancelled|skipped", Painter.ResultText(ok) + "|" + Painter.ResultText(bad) + "|" + Painter.ResultText(stop) + "|" + Painter.ResultText(skipped),
                 "TC-297 result chips: passed, failed, cancelled; any other result in its own word, never passed");

            // TC-298: the card shows "Completed (24 h)" after Recent failures, each row linked to its run, "+N more" when
            // cut; no section for an empty list; it only takes spare room: the other sections keep their rows and nothing
            // is clipped, on the laptop and the Dell, 100% and 150%.
            List<TrendDay> tr = SampleTrend();
            List<FinishedRun> sc = SampleCompleted();
            Painter.CardInfo ci = new Painter.CardInfo();
            List<CardLink> cl = new List<CardLink>();
            using (Bitmap b = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 0, cl, "", tr, SampleFailures(), sc, Painter.CardBodyWidth(1536, 1f), ci, Painter.CardBodyHeight(960, 872, 1f))) { }
            int linked = 0;
            foreach (FinishedRun r in sc) { string u = r.Url; if (cl.Exists(delegate(CardLink l) { return l.Target == u; })) linked++; }
            c.That(ci.Completed && ci.CompletedRows > 0 && linked >= ci.CompletedRows, "TC-298 the laptop card shows Completed (24 h) with linked rows (" + ci.CompletedRows.ToString(inv) + " rows, " + linked.ToString(inv) + " links)");
            Painter.CardInfo none = new Painter.CardInfo(), nul = new Painter.CardInfo();
            using (Bitmap b = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 0, null, "", tr, SampleFailures(), new List<FinishedRun>(), 1536, none, 872)) { }
            using (Bitmap b = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 0, null, "", tr, SampleFailures(), null, 1536, nul, 872)) { }
            c.That(!none.Completed && !nul.Completed && none.CompletedRows == 0, "TC-298 no completed run: no Completed section");
            string worse = "";
            Snapshot heavy = Heavy(cfg);
            foreach (float scale in new float[] { 1f, 1.5f })
                foreach (int[] area in new int[][] { new int[] { 1536, 960, 872 }, new int[] { 2560, 1440, 1352 } })
                    foreach (Snapshot k in new Snapshot[] { heavy, s, QuietSnapshot(cfg) })
                    {
                        int ww = (int)(area[0] * scale), bw = Painter.CardBodyWidth(ww, ww, scale), bh = Painter.CardBodyHeight((int)(area[1] * scale), (int)(area[2] * scale), scale);
                        Painter.CardInfo a = new Painter.CardInfo(), b2 = new Painter.CardInfo();
                        using (Bitmap x = Painter.Card(k, cfg, Palette.For(false), scale, false, Now, 0, null, "", tr, SampleFailures(), bw, a, bh)) { }
                        using (Bitmap x = Painter.Card(k, cfg, Palette.For(false), scale, false, Now, 0, null, "", tr, SampleFailures(), sc, bw, b2, bh)) { }
                        string what = area[0].ToString(inv) + " at " + scale.ToString(inv) + (k == heavy ? " heavy" : k == s ? " sample" : " quiet");
                        if (a.JobRows != b2.JobRows || a.QueueRows != b2.QueueRows || a.FailureRows != b2.FailureRows || b2.Overflow != 0 || b2.BodyHeight != a.BodyHeight)
                            worse += " " + what + ": jobs " + a.JobRows + "/" + b2.JobRows + ", queue " + a.QueueRows + "/" + b2.QueueRows + ", failures " + a.FailureRows + "/" + b2.FailureRows + ", clipped " + b2.Overflow;
                        if (k != heavy && !b2.Completed) worse += " " + what + ": no Completed section";
                    }
            c.That(worse.Length == 0, "TC-298 Completed (24 h) takes only spare room: the other sections keep their rows, nothing clipped" + worse);
        }

        // A fleet with nothing running or queued (the quiet renders).
        static Snapshot QuietSnapshot(Config cfg)
        {
            Snapshot q = new Snapshot(); q.TakenUtc = Now; q.ReposWatched = 4; q.Machines = Model.BuildMachines(q.Jobs, cfg.Machines, null);
            AccountHealth h = new AccountHealth(); h.Name = "acme"; h.Remaining = 4980; h.Limit = 5000; q.Accounts.Add(h);
            return q;
        }

        // Invented history for the renders and tests: 15 days, a quiet weekend with no jobs, waits that grow mid-period.
        public static List<TrendDay> SampleTrend()
        {
            JobHistory h = new JobHistory();
            long id = 1;
            for (int d = 14; d >= 0; d--)
            {
                if (d == 9 || d == 8) continue;   // the weekend: nothing ran
                int jobs = 20 + (d * 7) % 13;
                for (int k = 0; k < jobs; k++)
                {
                    FinishedJob j = new FinishedJob(); j.Id = id++; j.Conclusion = "success"; j.Runner = "build-box-1";
                    j.CompletedUtc = Now.Date.AddDays(-d).AddHours(9).AddMinutes(k * 17 % 480);
                    if (j.CompletedUtc > Now) j.CompletedUtc = Now.AddMinutes(-k);
                    int wait = 40 + (d >= 3 && d <= 6 ? 420 : 60) + (k * 37) % 120;
                    int run = 240 + (k * 53) % 420 + (d % 4) * 30;
                    j.StartedUtc = j.CompletedUtc.AddSeconds(-run); j.CreatedUtc = j.StartedUtc.AddSeconds(-wait);
                    h.Add(j);
                }
            }
            return h.Days(Now, TimeSpan.Zero);
        }

        static FinishedJob Fj(long id, string conclusion, DateTime created, DateTime started, DateTime completed)
        {
            FinishedJob j = new FinishedJob(); j.Id = id; j.Name = "job " + id.ToString(CultureInfo.InvariantCulture); j.Conclusion = conclusion; j.Runner = "build-box-1";
            j.CreatedUtc = created; j.StartedUtc = started; j.CompletedUtc = completed;
            return j;
        }

        // Wave 3: the job history (history.txt) and the card's "Last 15 days" chart.
        // TC-195/TC-196: strip version 2, the host places every pill (WidgetStrip.cs).
        static void StripLayout(Checks c)
        {
            SolarityWidgets.Strip.RECT strip = new SolarityWidgets.Strip.RECT(); strip.Left = 0; strip.Top = 0; strip.Right = 3840; strip.Bottom = 90;
            c.Eq(14, SolarityWidgets.Strip.Gap(90), "TC-195 gap: 6 DIP of a 90 px strip (225%) is 14 px");
            c.Eq(6, SolarityWidgets.Strip.Gap(40), "TC-195 gap: 6 px at 100%");
            int[][] at = SolarityWidgets.Strip.Pack(strip, new int[] { 200, 300, 100 }, new int[] { 72, 72, 60 });
            c.Eq("3626,9|3312,9|3198,15", at[0][0] + "," + at[0][1] + "|" + at[1][0] + "," + at[1][1] + "|" + at[2][0] + "," + at[2][1],
                 "TC-195 pack right to left from the strip's right edge, 1 gap apart, centred vertically");
            int[][] wider = SolarityWidgets.Strip.Pack(strip, new int[] { 260, 300, 100 }, new int[] { 72, 72, 60 });
            c.That(wider[0][0] + 260 == at[0][0] + 200 && wider[1][0] == at[1][0] - 60 && wider[2][0] == at[2][0] - 60,
                   "TC-195 a wider pill keeps its right edge and moves only the pills to its left, by its growth");
            int[][] none = SolarityWidgets.Strip.Pack(strip, new int[0], new int[0]);
            c.Eq(0, none.Length, "TC-195 no pills: nothing to place");
            string[] def = SolarityWidgets.Strip.ParseOrder(null);
            c.Eq(string.Join(",", SolarityWidgets.Strip.DefaultOrder), string.Join(",", def), "TC-196 no saved Order: the default order");
            c.Eq(0, SolarityWidgets.Strip.Rank("ci", def), "TC-196 CI sits at the strip's right edge by default");
            string[] own = SolarityWidgets.Strip.ParseOrder(" QA, ci ,,qa,claude ");
            c.Eq("qa,ci,claude", string.Join(",", own), "TC-196 a saved Order: trimmed, lower case, each id once");
            c.That(SolarityWidgets.Strip.Rank("claude", own) == 2 && SolarityWidgets.Strip.Rank("fleet", own) == 3,
                   "TC-196 an id missing from the Order goes after all listed ones");
            c.Eq(4, SolarityWidgets.Strip.Version, "TC-196 strip version 4: the host lays the pills out and the CI pill fills the free space");
            // TC-202: strip version 4, the fill pill: "ci" sits 1 gap in from the strip's left edge and gets the width up to
            // 1 gap before the leftmost packed pill, for any number and size of other pills.
            SolarityWidgets.Strip.RECT s44 = new SolarityWidgets.Strip.RECT(); s44.Left = 0; s44.Top = 0; s44.Right = 1920; s44.Bottom = 44;
            c.Eq(7, SolarityWidgets.Strip.FillLeft(s44), "TC-202 fill pill: 1 gap (7 px on a 44 px strip) in from the left edge");
            c.Eq(1906, SolarityWidgets.Strip.FillWidth(s44, new int[0]), "TC-202 fill pill alone: the whole strip less 1 gap at each end");
            bool fits = true;
            int[][] sets = { new int[] { 170 }, new int[] { 260, 85 }, new int[] { 170, 260, 85, 142, 121, 126 }, new int[] { 400, 400, 400, 400 }, new int[] { 900, 900, 900 } };
            foreach (int[] ws in sets)
            {
                int[] hs = new int[ws.Length]; for (int i = 0; i < hs.Length; i++) hs[i] = 38;
                int[][] packed = SolarityWidgets.Strip.Pack(s44, ws, hs);
                int[] lefts = new int[ws.Length]; int minLeft = s44.Right; for (int i = 0; i < ws.Length; i++) { lefts[i] = packed[i][0]; minLeft = Math.Min(minLeft, lefts[i]); }
                int room = SolarityWidgets.Strip.FillWidth(s44, lefts), sum = 0; foreach (int w in ws) sum += w;
                int expect = Math.Max(0, 1920 - sum - (ws.Length + 2) * 7);
                if (room != expect || (room > 0 && SolarityWidgets.Strip.FillLeft(s44) + room + 7 != minLeft)) fits = false;
            }
            c.That(fits, "TC-202 fill pill: for 1 to 6 other pills of any width, its right edge is 1 gap before the leftmost one; never negative");
            c.That(SolarityWidgets.Strip.IsFill("ci") && SolarityWidgets.Strip.IsFill(" CI ") && !SolarityWidgets.Strip.IsFill("hw") && !SolarityWidgets.Strip.IsFill(null),
                   "TC-202 only the CI pill fills; every other pill keeps its own size on the right");
            c.Eq("claude,ci,hw,fleet", string.Join(",", SolarityWidgets.Strip.KeepFillRanks(new List<string> { "claude", "hw", "fleet" }, new string[] { "claude", "ci", "fleet", "hw" }).ToArray()),
                 "TC-202 dragging the other pills never moves CI in the saved order");
            c.That(!SolarityWidgets.Strip.Fills(IntPtr.Zero) && SolarityWidgets.Strip.FillRoom(IntPtr.Zero) == -1,
                   "TC-202 no strip (or an older host): no fill room, CI keeps its usual pill");
        }

        static void Wave3(Checks c, Config cfg, Snapshot s)
        {
            // TC-172: a finished job adds its wait (queued to started) and run (started to ended) once, by its job id.
            JobHistory h = new JobHistory();
            c.That(h.Add(Fj(1, "success", Now.AddMinutes(-30), Now.AddMinutes(-25), Now.AddMinutes(-10))), "TC-172 a finished job is added");
            c.That(h.Rows.Count == 1 && h.Rows[0].WaitSec == 300 && h.Rows[0].RunSec == 900 && h.Dirty, "TC-172 wait 5 min and run 15 min");
            c.That(!h.Add(Fj(1, "success", Now.AddMinutes(-30), Now.AddMinutes(-25), Now.AddMinutes(-10))), "TC-172 the same job id again is not added (a re-run read twice)");
            c.That(!h.Add(Fj(2, "skipped", Now.AddMinutes(-5), Now.AddMinutes(-5), Now.AddMinutes(-5))), "TC-172 a skipped job is left out");
            c.That(!h.Add(Fj(3, "cancelled", Now.AddMinutes(-5), DateTime.MinValue, Now.AddMinutes(-4))), "TC-172 a job cancelled before it started is left out");
            c.That(!h.Add(Fj(0, "success", Now.AddMinutes(-5), Now.AddMinutes(-4), Now.AddMinutes(-3))), "TC-172 a job without an id is left out");
            FinishedJob noRunner = Fj(5, "cancelled", Now.AddMinutes(-5), Now.AddMinutes(-5), Now.AddMinutes(-4)); noRunner.Runner = "";
            c.That(!h.Add(noRunner), "TC-172 a job no runner took is left out, even with a start time");
            c.That(h.Add(Fj(4, "failure", DateTime.MinValue, Now.AddMinutes(-4), Now.AddMinutes(-3))) && h.Rows[1].WaitSec == 0, "TC-172 no queued time: wait 0, run still counts");
            JobRow baseRow = new JobRow(); baseRow.Account = "acme"; baseRow.Repo = "acme/web-app"; baseRow.Workflow = "CI"; baseRow.Url = "https://github.com/acme/web-app/actions/runs/101";
            Dictionary<string, object> resp = D("jobs", new object[] {
                D("id", 9001L, "name", "build", "status", "completed", "conclusion", "success", "runner_name", "build-box-1", "created_at", T(Now.AddMinutes(-20)), "started_at", T(Now.AddMinutes(-18)), "completed_at", T(Now.AddMinutes(-8))),
                D("id", 9002L, "name", "deploy", "status", "completed", "conclusion", "skipped", "created_at", T(Now.AddMinutes(-8)), "started_at", T(Now.AddMinutes(-8)), "completed_at", T(Now.AddMinutes(-8))) });
            Snapshot round = new Snapshot(); round.Finished.Add(Model.FromFinishedJobs(resp, baseRow, 101));
            JobHistory h2 = new JobHistory();
            c.That(round.Finished[0].Jobs[0].Id == 9001 && h2.Add(round) && h2.Rows.Count == 1 && h2.Rows[0].Id == 9001 && h2.Rows[0].WaitSec == 120 && h2.Rows[0].RunSec == 600,
                   "TC-172 a round's ended runs add their started jobs, with the job id from GitHub");
            c.That(!h2.Add(round), "TC-172 the same round twice adds nothing");

            // TC-173: the file keeps 15 days; rows too old, dated after now or unreadable are dropped; a round trip keeps the rest.
            JobHistory h3 = new JobHistory();
            int bad = h3.Parse(new string[] {
                "11\t" + T(Now.AddDays(-1)) + "\t30\t600",
                "12\t" + T(Now.AddDays(-16)) + "\t30\t600",
                "13\t" + T(Now.AddHours(2)) + "\t30\t600",
                "not a row",
                "14\tyesterday\t30\t600",
                "15\t" + T(Now.AddDays(-14)) + "\t-5\t600",
                "11\t" + T(Now.AddDays(-1)) + "\t30\t600",
                "16\t" + T(Now.AddDays(-14.5)) + "\t0\t60" }, Now);
            c.That(bad == 3 && h3.Rows.Count == 2, "TC-173 parse keeps 2 of 8 lines: 1 too old, 1 in the future, 3 unreadable, 1 repeated (" + h3.Rows.Count.ToString(CultureInfo.InvariantCulture) + " kept, " + bad.ToString(CultureInfo.InvariantCulture) + " unreadable)");
            string text = h3.Text(Now.AddDays(0.6));
            JobHistory h4 = new JobHistory(); h4.Parse(text.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries), Now.AddDays(0.6));
            c.That(h4.Rows.Count == 1 && h4.Rows[0].Id == 11 && h4.Rows[0].WaitSec == 30 && h4.Rows[0].RunSec == 600 && h4.Rows[0].CompletedUtc == Now.AddDays(-1),
                   "TC-173 saving prunes a row that turned 15 days old, and the rest reads back the same");
            JobHistory big = new JobHistory();
            List<string> many = new List<string>();
            for (int i = 0; i < JobHistory.MaxRows + 50; i++) many.Add((i + 1).ToString(CultureInfo.InvariantCulture) + "\t" + T(Now.AddSeconds(-i * 30)) + "\t1\t1");
            big.Parse(many, Now);
            c.That(big.Rows.Count == JobHistory.MaxRows && !big.Rows.Exists(delegate(HistRow r) { return r.Id > JobHistory.MaxRows; }), "TC-173 at most 20,000 rows, the newest kept");

            // TC-174: the file is saved atomically, at most every 5 min unless forced; an unreadable file is kept aside.
            string dir = Path.Combine(Path.GetTempPath(), "ciw-hist-" + Guid.NewGuid().ToString("N"));
            try
            {
                string path = Path.Combine(dir, "history.txt");
                JobHistory h5 = new JobHistory(); h5.SavedUtc = Now;
                h5.Add(Fj(21, "success", Now.AddMinutes(-9), Now.AddMinutes(-8), Now.AddMinutes(-1)));
                c.That(!h5.SaveIfDue(path, Now.AddMinutes(2), false) && !File.Exists(path), "TC-174 not saved before 5 min");
                c.That(h5.SaveIfDue(path, Now.AddMinutes(6), false) && File.Exists(path) && !File.Exists(path + ".tmp") && !h5.Dirty, "TC-174 saved after 5 min, no temporary file left");
                h5.Add(Fj(22, "success", Now.AddMinutes(-9), Now.AddMinutes(-8), Now.AddMinutes(-1)));
                c.That(h5.SaveIfDue(path, Now.AddMinutes(7), true), "TC-174 Exit saves at once");
                JobHistory back = JobHistory.Load(path, Now.AddMinutes(8));
                c.That(back.Rows.Count == 2 && !back.Add(Fj(22, "success", Now, Now, Now)), "TC-174 load reads both rows back and still knows their ids");
                File.WriteAllText(path, "garbage\r\nmore garbage\r\n");
                JobHistory none = JobHistory.Load(path, Now);
                c.That(none.Rows.Count == 0 && File.Exists(path + ".corrupt"), "TC-174 an unreadable file is kept as history.txt.corrupt and a new one starts");

                // TC-273: config.json, settings.ini and alerts.txt are written the same way (a temporary file, then a swap).
                string cfgPath = Path.Combine(Path.Combine(dir, "sub"), "config.json");
                Config.WriteAtomic(cfgPath, "{ \"poll_seconds\": 30 }");
                c.That(File.ReadAllText(cfgPath) == "{ \"poll_seconds\": 30 }" && !File.Exists(cfgPath + ".tmp"), "TC-273 atomic write: a new file in a new folder, no temporary file left");
                File.WriteAllText(cfgPath + ".tmp", "half a file from a crash");
                Config.WriteAtomic(cfgPath, "{ \"poll_seconds\": 60 }");
                c.That(File.ReadAllText(cfgPath) == "{ \"poll_seconds\": 60 }" && !File.Exists(cfgPath + ".tmp"), "TC-273 atomic write: replaces the file and a leftover temporary file");
                byte[] head = File.ReadAllBytes(cfgPath);
                c.That(head.Length > 0 && head[0] == (byte)'{', "TC-273 atomic write: UTF-8 without a byte order mark");
            }
            finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }

            // TC-175: the days are local days (the offset is given, so the result is the same in every time zone).
            JobHistory h6 = new JobHistory();
            DateTime day0 = new DateTime(2026, 1, 15, 3, 0, 0, DateTimeKind.Utc);   // 03:00 UTC = 21:00 the day before at UTC-6
            h6.Add(Fj(31, "success", day0.AddMinutes(-10), day0.AddMinutes(-8), day0));
            h6.Add(Fj(32, "success", day0.AddMinutes(-20), day0.AddMinutes(-10), day0.AddMinutes(1)));
            h6.Add(Fj(33, "success", day0.AddMinutes(-40), day0.AddMinutes(-10), day0.AddMinutes(2)));
            List<TrendDay> utc = h6.Days(Now, TimeSpan.Zero), cst = h6.Days(Now, TimeSpan.FromHours(-6));
            c.That(utc.Count == 15 && utc[14].Day == new DateTime(2026, 1, 15) && utc[14].Jobs == 3 && cst[13].Jobs == 3 && cst[14].Jobs == 0,
                   "TC-175 15 days, today last; a job at 03:00 UTC counts on the day before at UTC-6");
            c.That(utc[14].WaitMedSec == 600 && utc[14].RunMedSec == 660 && JobHistory.Median(new List<int>(new int[] { 1, 9, 3, 7 })) == 5,
                   "TC-175 daily medians of wait and run (" + utc[14].WaitMedSec.ToString(CultureInfo.InvariantCulture) + " s, " + utc[14].RunMedSec.ToString(CultureInfo.InvariantCulture) + " s)");
            c.That(!Painter.HasTrend(new JobHistory().Days(Now, TimeSpan.Zero)) && !Painter.HasTrend(null), "TC-175 no jobs yet: no chart");
            c.Eq(1200, Painter.TrendTopSec(utc), "TC-175 the chart's top line rounds up to a whole step (11 min to 20 min)");
            List<string> labels = new List<string>();
            foreach (int top in new int[] { 50, 100, 200, 500, 1000, 1700, 2000, 3000, 5000, 10000, 20000, 40000, 80000, 100000 })
            {
                List<TrendDay> one = new List<TrendDay>(); TrendDay od = new TrendDay(); od.Jobs = 1; od.RunMedSec = top; one.Add(od);
                int t = Painter.TrendTopSec(one);
                bool whole = t % 2 == 0 && (t / 2 < 60 || (t / 2) % 60 == 0) && (t < 60 || t % 60 == 0);
                if (!whole || t < top) labels.Add(top.ToString(CultureInfo.InvariantCulture) + "->" + t.ToString(CultureInfo.InvariantCulture));
            }
            c.That(labels.Count == 0, "TC-175 every chart top and its half are whole labels (" + string.Join(", ", labels.ToArray()) + ")");
            c.That(Painter.AxisLabel(30) == "30 s" && Painter.AxisLabel(300) == "5 min" && Painter.AxisLabel(1800) == "30 min" && Painter.AxisLabel(7200) == "2 h" && Painter.AxisLabel(172800) == "48 h",
                   "TC-175 gridline labels: 30 s, 5 min, 30 min, 2 h, 48 h");

            // TC-176: "Last 15 days" is always shown when the history is passed in, under any load, and the card keeps its cap.
            List<TrendDay> tr = SampleTrend();
            List<CardLink> tl = new List<CardLink>();
            int plain, with;
            using (Bitmap a = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 2000, tl)) plain = a.Height;
            using (Bitmap b2 = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 2000, tl, "", tr)) with = b2.Height;
            int trendPx = (int)Painter.TrendSectionH(false, true);
            c.That(with - plain >= trendPx * Painter.CardZoom - 1 && with - plain <= (trendPx + 16) * Painter.CardZoom, "TC-176 the card adds the chart (" + plain.ToString(CultureInfo.InvariantCulture) + " -> " + with.ToString(CultureInfo.InvariantCulture) + " px)");
            Snapshot heavy = Heavy(cfg);
            foreach (float scale in new float[] { 1f, 1.5f, 2f })
            {
                int cap = (int)(700 * scale);
                Painter.CardInfo hi = new Painter.CardInfo(), hn = new Painter.CardInfo();
                int bw = (int)(Painter.NarrowCardW * scale), hTr;
                using (Bitmap a = Painter.Card(heavy, cfg, Palette.For(false), scale, false, Now, cap, tl, "", null, null, bw, hn)) { }
                using (Bitmap b2 = Painter.Card(heavy, cfg, Palette.For(false), scale, false, Now, cap, tl, "", tr, null, bw, hi)) hTr = b2.Height;
                c.That(hi.Trend && hTr <= cap + 40 * scale && hi.JobRows + hi.MachineRows < hn.JobRows + hn.MachineRows, "TC-176 heavy load at " + scale.ToString(CultureInfo.InvariantCulture) + "x: the chart stays, machine and job rows give way, the card fits its cap (" + hTr.ToString(CultureInfo.InvariantCulture) + " <= " + cap.ToString(CultureInfo.InvariantCulture) + ", rows " + (hi.JobRows + hi.MachineRows).ToString(CultureInfo.InvariantCulture) + " < " + (hn.JobRows + hn.MachineRows).ToString(CultureInfo.InvariantCulture) + ")");
            }
            c.That(tl.Exists(delegate(CardLink l) { return l.Target == "action:showall"; }), "TC-176 the card with a chart keeps its Show all link");
            Snapshot quiet = new Snapshot(); quiet.TakenUtc = Now; quiet.ReposWatched = 4; quiet.Machines = Model.BuildMachines(quiet.Jobs, cfg.Machines, null);
            AccountHealth qh = new AccountHealth(); qh.Name = "acme"; qh.Remaining = 4980; qh.Limit = 5000; quiet.Accounts.Add(qh);
            Painter.CardInfo qi = new Painter.CardInfo();
            using (Bitmap a = Painter.Card(quiet, cfg, Palette.For(true), 1f, false, Now, 300, tl, "", tr, null, 600, qi)) { }
            c.That(qi.Trend, "TC-176 nothing running and a small cap: the chart still shows");

            // TC-177: size rule. The card fills the pill monitor's work area, all of its width and height, at any DPI; 2 columns
            // from 760 DIP (the zoomed card's DIP: TwoColumnW x CardZoom pixels at 100%).
            c.Eq(1536, Painter.CardBodyWidth(1536, 1f), "TC-177 laptop 1536 DIP at 100%: all 1536 px");
            c.Eq(2304, Painter.CardBodyWidth(2304, 1.5f), "TC-177 laptop at 150% (2304 px): all 2304 px");
            c.Eq(2560, Painter.CardBodyWidth(2560, 1f), "TC-177 Dell 2560 DIP at 100%: all 2560 px");
            c.Eq(500, Painter.CardBodyWidth(500, 1f), "TC-177 a 500 px work area: all 500 px");
            c.Eq(1, Painter.CardBodyWidth(0, 1f), "TC-177 an empty work area: 1 px, never 0");
            c.That(!Painter.TwoColumns(600, 1f) && !Painter.TwoColumns(759, 1f) && !Painter.TwoColumns(1125, 1.5f), "TC-177 1 column under 760 DIP (600, 759, 750 at 150%)");
            c.That(Painter.TwoColumns(760, 1f) && Painter.TwoColumns(1536, 1f * Painter.CardZoom) && Painter.TwoColumns(2304, 1.5f * Painter.CardZoom) && Painter.TwoColumns(2560, 1f * Painter.CardZoom), "TC-177 2 columns from 760 DIP: the laptop (1536) and the Dell (2560), zoomed");
            c.Eq(872, Painter.CardBodyHeight(960, 872, 1f), "TC-177 height: a 960 px monitor's 872 px work area, all of it");
            c.Eq(1352, Painter.CardBodyHeight(1440, 1352, 1f), "TC-177 height: a 1440 px monitor's 1352 px work area, all of it");
            c.Eq(1308, Painter.CardBodyHeight(1440, 1308, 1.5f), "TC-177 height: the laptop at 150% (1308 px work area): all of it");
            c.Eq(1536, Painter.CardBodyWidth(1536, 1536, 1f), "TC-177 width: a 1536 px work area, all of it");
            List<FinishedRun> sf = SampleFailures();
            foreach (float scale in new float[] { 1f, 1.5f })
                foreach (int[] area in new int[][] { new int[] { 1536, 960, 872 }, new int[] { 2560, 1440, 1352 } })
                {
                    int ww = (int)(area[0] * scale), mh = (int)(area[1] * scale), wh = (int)(area[2] * scale);
                    int bw = Painter.CardBodyWidth(ww, ww, scale), bh = Painter.CardBodyHeight(mh, wh, scale);
                    Painter.CardInfo ci = new Painter.CardInfo();
                    List<CardLink> cl = new List<CardLink>();
                    using (Bitmap b2 = Painter.Card(heavy, cfg, Palette.For(true), scale, false, Now, 0, cl, "", tr, sf, bw, ci, bh))
                    {
                        string what = area[0].ToString(CultureInfo.InvariantCulture) + "x" + area[1].ToString(CultureInfo.InvariantCulture) + " at " + scale.ToString(CultureInfo.InvariantCulture) + "x";
                        int m2 = (int)Math.Ceiling(2 * Painter.CardMargin * scale);
                        c.That(Math.Abs(b2.Width - m2 - bw) <= 1, "TC-177 " + what + ": the card is the work area wide (" + b2.Width.ToString(CultureInfo.InvariantCulture) + " px with its margin)");
                        c.That(b2.Height - m2 == bh && ci.Overflow == 0, "TC-177 " + what + ": the card is exactly the work area tall and heavy load fits it (" + (b2.Height - m2).ToString(CultureInfo.InvariantCulture) + " = " + bh.ToString(CultureInfo.InvariantCulture) + " px, " + ci.Overflow.ToString(CultureInfo.InvariantCulture) + " px clipped)");
                        c.That(ci.TwoColumns, "TC-177 " + what + ": 2 columns");
                        c.That(ci.QueueRows >= Painter.MinListRows && ci.FailureRows >= Painter.MinListRows && ci.JobRows >= 4,
                               "TC-177 " + what + ": heavy load keeps at least 3 queue and 3 failure rows, and 4+ job rows (" + ci.JobRows.ToString(CultureInfo.InvariantCulture) + " jobs, " + ci.QueueRows.ToString(CultureInfo.InvariantCulture) + " queue, " + ci.FailureRows.ToString(CultureInfo.InvariantCulture) + " failures)");
                        bool inside = true;
                        foreach (CardLink l in cl) if (l.Rect.Left < 0 || l.Rect.Top < 0 || l.Rect.Right > b2.Width || l.Rect.Bottom > b2.Height) inside = false;
                        c.That(inside && cl.Count > 0, "TC-177 " + what + ": every link area is inside the card");
                    }
                }
            // A short card: the chart gets lower before Waiting or Recent failures go under 3 rows.
            Painter.CardInfo sh = new Painter.CardInfo(), tall = new Painter.CardInfo();
            using (Bitmap b2 = Painter.Card(heavy, cfg, Palette.For(true), 1f, false, Now, (int)(1252 * Painter.CardZoom), null, "", tr, sf, (int)(1229 * Painter.CardZoom), tall)) { }
            using (Bitmap b2 = Painter.Card(heavy, cfg, Palette.For(true), 1f, false, Now, (int)(700 * Painter.CardZoom), null, "", tr, sf, (int)(1229 * Painter.CardZoom), sh)) { }
            c.That(tall.TrendHeight == (int)Painter.TrendSectionH(true, true) && sh.TrendHeight < tall.TrendHeight && sh.QueueRows >= 3 && sh.FailureRows >= 3,
                   "TC-177 a 700 DIP card: the chart drops from " + tall.TrendHeight.ToString(CultureInfo.InvariantCulture) + " to " + sh.TrendHeight.ToString(CultureInfo.InvariantCulture) + " DIP, lists keep 3 rows (" + sh.QueueRows.ToString(CultureInfo.InvariantCulture) + ", " + sh.FailureRows.ToString(CultureInfo.InvariantCulture) + ")");

            // TC-178: job rows show the branch, the pull request and the trigger.
            JobRow tj = new JobRow(); tj.Branch = "feature/login"; tj.Pr = 4348; tj.Event = "pull_request";
            c.Eq("feature/login|PR #4348|pull request", string.Join("|", Painter.JobTags(tj).ToArray()), "TC-178 tags: branch, PR number, trigger");
            JobRow tj2 = new JobRow(); tj2.Branch = "main"; tj2.Event = "workflow_dispatch";
            c.Eq("main|manual", string.Join("|", Painter.JobTags(tj2).ToArray()), "TC-178 no pull request: branch and trigger only");
            c.That(Painter.EventText("push") == "push" && Painter.EventText("schedule") == "schedule" && Painter.EventText("merge_group") == "merge queue" && Painter.EventText("") == "",
                   "TC-178 triggers in plain words");
            JobRow e2eRow = s.Jobs.Find(delegate(JobRow x) { return x.Job == "e2e (chrome)"; });
            c.That(e2eRow != null && Painter.JobTags(e2eRow).Contains("PR #4348") && Painter.JobTags(e2eRow).Contains("pull request"), "TC-178 the sample's E2E job carries its PR and trigger from GitHub");
            c.That(Painter.RunLevelText(0) == "running" && Painter.RunLevelText(1) == "long run" && Painter.RunLevelText(2) == "stuck?", "TC-178 status pills say the state in words");

            // TC-179: Recent failures keeps the last 10 failed runs, the newest first, each once, and links each to its run.
            List<FinishedRun> round1 = new List<FinishedRun>();
            for (int i = 0; i < 12; i++) { FinishedRun r = FailedRun("acme/api", 500 + i, "CI", "build"); r.CompletedUtc = Now.AddMinutes(-60 + i); round1.Add(r); }
            FinishedRun okRun = FailedRun("acme/api", 600, "CI"); okRun.Conclusion = "success"; round1.Add(okRun);
            FinishedRun cancelled = FailedRun("acme/api", 601, "CI"); cancelled.Conclusion = "cancelled"; round1.Add(cancelled);
            List<FinishedRun> kept = Painter.AddFailures(new List<FinishedRun>(), round1, Painter.MaxFailures);
            c.Eq(10, kept.Count, "TC-179 12 failed runs in: the last 10 kept");
            c.That(kept.Count == 10 && kept[0].Id == 511 && kept[9].Id == 502, "TC-179 the newest first (" + (kept.Count > 0 ? kept[0].Id.ToString(CultureInfo.InvariantCulture) : "-") + ")");
            c.That(!kept.Exists(delegate(FinishedRun r) { return r.Id == 600 || r.Id == 601; }), "TC-179 successful and cancelled runs are left out");
            FinishedRun again = FailedRun("acme/api", 511, "CI"); again.CompletedUtc = Now;
            List<FinishedRun> kept2 = Painter.AddFailures(kept, new List<FinishedRun>(new FinishedRun[] { again }), Painter.MaxFailures);
            c.That(kept2.Count == 10 && kept2[0] == again && kept2.FindAll(delegate(FinishedRun r) { return r.Id == 511; }).Count == 1, "TC-179 a re-run failing again shows once, as the newest");
            c.Eq(0, Painter.AddFailures(null, null, 10).Count, "TC-179 nothing yet: an empty list");
            Painter.CardInfo fi = new Painter.CardInfo();
            List<CardLink> fl = new List<CardLink>();
            using (Bitmap b2 = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 1252, fl, "", tr, kept, 1280, fi)) { }
            int runLinks = 0;
            foreach (FinishedRun r in kept) { string u = r.Url; if (fl.Exists(delegate(CardLink l) { return l.Target == u; })) runLinks++; }
            c.That(fi.FailureRows == 10 && runLinks == 10, "TC-179 the Dell card shows all 10 failures, each linked to its run (" + fi.FailureRows.ToString(CultureInfo.InvariantCulture) + " rows, " + runLinks.ToString(CultureInfo.InvariantCulture) + " links)");
            Painter.CardInfo ei = new Painter.CardInfo();
            using (Bitmap b2 = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 1252, fl, "", tr, new List<FinishedRun>(), 1280, ei)) { }
            c.Eq(0, ei.FailureRows, "TC-179 no failures: the section says none, with no rows");

            // TC-180: 1 API meter per account, coloured by the collector's slow-down (1,000) and pause (200) limits.
            c.That(Painter.BudgetLevel(4000) == 0 && Painter.BudgetLevel(999) == 1 && Painter.BudgetLevel(199) == 2 && Painter.BudgetLevel(-1) == 0, "TC-180 meter levels at 4,000 / 999 / 199 calls left");
            AccountHealth ma = new AccountHealth(); ma.Name = "acme"; ma.Remaining = 3120; ma.Limit = 5000; ma.CallsLastHour = 42;
            c.Eq("3,120 of 5,000 left · 42 calls last hour", Painter.MeterText(ma), "TC-180 meter text says what each number is");
            ma.ResetUtc = Now.AddMinutes(30);
            c.That(Painter.MeterText(ma).StartsWith("3,120 of 5,000 left · resets ", StringComparison.Ordinal), "TC-180 meter text with the reset time");
            AccountHealth mb = new AccountHealth(); mb.Name = "acme-labs"; mb.Error = "rate-limited";
            c.Eq("rate-limited", Painter.MeterText(mb), "TC-180 an account that cannot read shows its error");
            Config cfg2;
            Snapshot twoAcc = Sample(out cfg2); twoAcc.Accounts.Add(mb);
            Painter.CardInfo mi = new Painter.CardInfo();
            using (Bitmap b2 = Painter.Card(twoAcc, cfg2, Palette.For(false), 1f, false, Now, 1252, null, "", tr, kept, 1280, mi)) { }
            c.Eq(2, mi.MeterRows, "TC-180 2 accounts: 2 meters");

            // TC-181: repo accents and the role colours (failed included) are stable and never pink or magenta.
            Palette pd = Palette.For(true), pl = Palette.For(false);
            c.That(pd.Accent("acme/api") == pd.Accent("acme/api") && Painter.AccentIndex("acme/api", 8) == Painter.AccentIndex("acme/api", 8), "TC-181 the same repo gets the same accent");
            c.That(Painter.AccentIndex("acme/web-app", 8) != Painter.AccentIndex("acme/api", 8) || Painter.AccentIndex("acme/mobile", 8) != Painter.AccentIndex("acme/api", 8), "TC-181 different repos get different accents");
            List<string> pink = new List<string>();
            foreach (Palette pp in new Palette[] { pd, pl })
            {
                List<Color> all = new List<Color>(pp.Accents);
                all.Add(pp.Crit); all.Add(pp.Run); all.Add(pp.Queue); all.Add(pp.Link);
                foreach (Color ac in all) if (IsPink(ac)) pink.Add(ac.Name);
            }
            c.That(pink.Count == 0 && pd.Accents.Length == 8 && pl.Accents.Length == 8, "TC-181 no pink or magenta accent or role colour (" + string.Join(", ", pink.ToArray()) + ")");
            c.That(IsPink(ColorTranslator.FromHtml("#FF8FA3")) && IsPink(ColorTranslator.FromHtml("#BE123C")) && IsPink(ColorTranslator.FromHtml("#EC4899")) && !IsPink(pd.Crit) && !IsPink(pl.Crit),
                   "TC-181 the failed colour is red, not pink (#FF8FA3, #BE123C and #EC4899 count as pink)");

            // TC-182: every card text colour keeps 4.5:1 on the card, on a panel, on its own chip tint and on an idle machine chip.
            foreach (Palette pp in new Palette[] { pd, pl })
            {
                string th = pp.Dark ? "dark" : "light";
                List<Color> surf = new List<Color>();
                foreach (Color bg in new Color[] { pp.CardBg1, pp.CardBg2 }) { surf.Add(bg); surf.Add(Over(pp.Panel, bg)); }
                Color[] texts = { pp.Text, pp.SubText, pp.Run, pp.Queue, pp.Crit, pp.Link };
                double onCard = MinContrast(texts, surf.ToArray());
                c.That(onCard >= 4.5, "TC-182 " + th + " text on the card and on panels at least 4.5:1 (" + onCard.ToString(CultureInfo.InvariantCulture) + ")");
                double onChip = double.MaxValue;
                foreach (Color tc in new Color[] { pp.SubText, pp.Run, pp.Queue, pp.Crit, pp.Link })
                {
                    Color fill = Color.FromArgb(Painter.ChipAlpha(pp.Dark), Palette.TintSource(tc));
                    List<Color> tints = new List<Color>();
                    foreach (Color sfc in surf) tints.Add(Over(fill, sfc));
                    onChip = Math.Min(onChip, MinContrast(new Color[] { Painter.ChipInk(tc, fill, pp) }, tints.ToArray()));
                }
                c.That(onChip >= 4.5, "TC-182 " + th + " chip text on its own tint at least 4.5:1 (" + onChip.ToString(CultureInfo.InvariantCulture) + ")");
                List<Color> cells = new List<Color>();
                foreach (Color sfc in surf) cells.Add(Over(pp.CellBg, sfc));
                double idle = MinContrast(new Color[] { Painter.ChipInk(pp.SubText, pp.CellBg, pp) }, cells.ToArray());
                c.That(idle >= 4.5, "TC-182 " + th + " idle and offline machine chips at least 4.5:1 (" + idle.ToString(CultureInfo.InvariantCulture) + ")");
                List<string> pinkRoles = new List<string>();
                foreach (Color rc in new Color[] { pp.CardBg1, pp.CardBg2, pp.Panel, pp.PanelEdge, pp.Off, pp.SubText }) if (IsPink(Color.FromArgb(255, rc))) pinkRoles.Add(rc.Name);
                c.That(pinkRoles.Count == 0, "TC-182 " + th + " card surfaces are never pink or magenta (" + string.Join(", ", pinkRoles.ToArray()) + ")");
                // Tints as painted: each role colour at every tint alpha the card uses (icon tiles 64 to 28, banners, chips).
                List<string> pinkTints = new List<string>();
                foreach (Color rc in new Color[] { pp.Crit, pp.Queue, pp.Run, pp.Link, pp.SubText })
                    foreach (int a in new int[] { 64, 48, 40, 30, 28, 26, 20 })
                        foreach (Color sfc in surf)
                        {
                            Color painted = Over(Color.FromArgb(a, Palette.TintSource(rc)), sfc);
                            if (IsPink(painted)) pinkTints.Add(rc.Name + "@" + a.ToString(CultureInfo.InvariantCulture) + "=" + painted.Name);
                        }
                c.That(pinkTints.Count == 0, "TC-182 " + th + " tints as painted on the card are never pink or rose (" + string.Join(", ", pinkTints.ToArray()) + ")");
                List<Color> banner = new List<Color>();
                foreach (Color sfc in surf) banner.Add(Over(Color.FromArgb(pp.Dark ? 40 : 26, Palette.TintSource(pp.Crit)), sfc));
                double bc = MinContrast(new Color[] { pp.Dark ? pp.Text : pp.Crit }, banner.ToArray());
                c.That(bc >= 4.5, "TC-182 " + th + " error banner text at least 4.5:1 (" + bc.ToString(CultureInfo.InvariantCulture) + ")");
            }

            // TC-183: no card text under 11 pt.
            bool allBig = Painter.CardPointSizes.Length > 0;
            foreach (float pt in Painter.CardPointSizes) if (pt < Painter.MinCardPt) allBig = false;
            c.That(allBig && Painter.MinCardPt >= 11f, "TC-183 every card font is at least 11 pt");

            // TC-184: the hero line says the state in words, coloured by its level.
            int vl;
            c.Eq("Queue backing up · oldest 1 h 9 min", Painter.Verdict(s, cfg, Now, out vl), "TC-184 sample: the old queue is the headline");
            c.Eq(2, vl, "TC-184 an old queue is critical");
            Painter.Verdict(Heavy(cfg), cfg, Now, out vl);
            c.Eq(2, vl, "TC-184 heavy load is critical");
            c.Eq("Can't read GitHub", Painter.Verdict(Failed(), cfg, Now, out vl), "TC-184 no account can read: says so");
            c.Eq(-1, Painter.Verdict(new Snapshot(), cfg, Now, out vl).Length > 0 ? vl : 0, "TC-184 before the first read: the loading level");
            Snapshot calm = new Snapshot(); calm.TakenUtc = Now; calm.ReposWatched = 4;
            c.Eq("All quiet · nothing running or queued", Painter.Verdict(calm, cfg, Now, out vl), "TC-184 nothing running or queued: all quiet");
            c.Eq(0, vl, "TC-184 all quiet is calm");
            Snapshot stale = new Snapshot(); stale.TakenUtc = Now.AddMinutes(-20);
            c.That(Painter.Verdict(stale, cfg, Now, out vl) == "All quiet · nothing running or queued" && vl == 0 && RunningNote(stale, cfg, Now) == "Old CI data · 0 jobs", "TC-184 old data: the verdict stays, the Running heading says it is old");

            // TC-185: the panels and hero line cost no rows: the laptop and Dell cards keep at least these rows (monitor
            // width and height, work area height, job, queue and failure rows).
            Config cfg3;
            Snapshot big3 = Sample(out cfg3);
            AccountHealth lab3 = new AccountHealth(); lab3.Name = "acme-labs"; lab3.Remaining = 640; lab3.Limit = 5000; lab3.CallsLastHour = 310; big3.Accounts.Add(lab3);
            List<FinishedRun> fails3 = SampleFailures();
            int[][] want = { new int[] { 1536, 960, 872, 6, 2, 5 }, new int[] { 2560, 1440, 1352, 6, 2, 8 } };
            foreach (int[] w in want)
            {
                Painter.CardInfo ci = new Painter.CardInfo();
                using (Bitmap b3 = Painter.Card(big3, cfg3, pd, 1f, false, Now, 0, new List<CardLink>(), "", tr, fails3, Painter.CardBodyWidth(w[0], 1f), ci, Painter.CardBodyHeight(w[1], w[2], 1f)))
                    c.That(ci.BodyHeight == Painter.CardBodyHeight(w[1], w[2], 1f) && ci.Overflow == 0 && ci.JobRows >= w[3] && ci.QueueRows >= w[4] && ci.FailureRows >= w[5],
                           "TC-185 " + w[0].ToString(CultureInfo.InvariantCulture) + " px screen: " + ci.JobRows.ToString(CultureInfo.InvariantCulture) + " job, " + ci.QueueRows.ToString(CultureInfo.InvariantCulture) + " queue, " + ci.FailureRows.ToString(CultureInfo.InvariantCulture) + " failure rows, nothing clipped");
            }
            Painter.CardInfo hv = new Painter.CardInfo();
            using (Bitmap b3 = Painter.Card(Heavy(cfg3), cfg3, pd, 1f, false, Now, 0, new List<CardLink>(), "", tr, fails3, Painter.CardBodyWidth(2560, 1f), hv, Painter.CardBodyHeight(1440, 1352, 1f)))
                c.That(hv.JobRows >= 10 && hv.QueueRows >= 12 && hv.FailureRows >= 8, "TC-185 heavy load on the Dell (1352 px card, was 1152): at least 10 job, 12 queue and 8 failure rows (" + hv.JobRows.ToString(CultureInfo.InvariantCulture) + "/" + hv.QueueRows.ToString(CultureInfo.InvariantCulture) + "/" + hv.FailureRows.ToString(CultureInfo.InvariantCulture) + ")");

            // TC-186: the full-width card. On the laptop and Dell monitors (scale 1) the visible card (the bitmap less its shadow
            // margin) is exactly the work area's width, and the sample's texts all fit: nothing is cut with "...". The
            // narrow 2-column card does cut some, which shows the cut detector works.
            int m186 = (int)Math.Ceiling(2 * Painter.CardMargin);
            foreach (int[] area in new int[][] { new int[] { 840, 960, 872 }, new int[] { 1536, 960, 872 }, new int[] { 2560, 1440, 1352 } })
            {
                bool old = area[0] == 840;
                int bw = old ? 840 : Painter.CardBodyWidth(area[0], 1f);
                string what = old ? "a narrow 2-column card (840 px)" : area[0].ToString(CultureInfo.InvariantCulture) + "x" + area[1].ToString(CultureInfo.InvariantCulture);
                Painter.Trimmed = new List<string>();
                try
                {
                    using (Bitmap b3 = Painter.Card(big3, cfg3, pd, 1f, false, Now, 0, new List<CardLink>(), "", tr, fails3, bw, null, Painter.CardBodyHeight(area[1], area[2], 1f)))
                    {
                        if (!old)
                        {
                            int wantW = area[0];
                            c.Eq(wantW, b3.Width - m186, "TC-186 " + what + ": the visible card is the work area wide (bitmap " + b3.Width.ToString(CultureInfo.InvariantCulture) + " px less its " + m186.ToString(CultureInfo.InvariantCulture) + " px shadow)");
                        }
                    }
                    string cut = string.Join(" | ", Painter.Trimmed.ToArray());
                    if (old) c.That(Painter.Trimmed.Count > 0, "TC-186 " + what + ": the cut detector sees the texts cut with ... (" + cut + ")");
                    else c.That(Painter.Trimmed.Count == 0, "TC-186 " + what + ": every text fits, none cut with ... (" + (cut.Length > 0 ? cut : "none") + ")");
                }
                finally { Painter.Trimmed = null; }
            }

            // TC-187: the full work-area card. On the laptop (1536x960 monitor, 1536x872 work area) and the Dell (2560x1440
            // monitor, 2560x1352 work area), scale 1, the visible card is exactly 1536 x 872 and 2560 x 1352 px for short
            // (quiet) and long (heavy) content alike; short content
            // grows the 15-day chart instead of leaving a blank card; no link lies outside the visible card. A tiny work
            // area clips what does not fit and drops its links.
            int m187 = (int)Math.Ceiling(2 * Painter.CardMargin);
            foreach (int[] area in new int[][] { new int[] { 1536, 960, 872, 1536, 872 }, new int[] { 2560, 1440, 1352, 2560, 1352 } })
                foreach (KeyValuePair<string, Snapshot> k in new KeyValuePair<string, Snapshot>[] {
                    new KeyValuePair<string, Snapshot>("short", quiet), new KeyValuePair<string, Snapshot>("long", Heavy(cfg3)) })
                {
                    string what = "TC-187 " + area[0].ToString(CultureInfo.InvariantCulture) + "x" + area[1].ToString(CultureInfo.InvariantCulture) + " monitor " + k.Key + " content";
                    Painter.CardInfo ci = new Painter.CardInfo();
                    List<CardLink> cl = new List<CardLink>();
                    int bw = Painter.CardBodyWidth(area[0], area[0], 1f), bh = Painter.CardBodyHeight(area[1], area[2], 1f);
                    using (Bitmap b4 = Painter.Card(k.Value, cfg3, pd, 1f, false, Now, 0, cl, "", tr, k.Key == "short" ? new List<FinishedRun>() : fails3, bw, ci, bh))
                    {
                        c.Eq(area[3] + "x" + area[4], (b4.Width - m187) + "x" + (b4.Height - m187), what + ": the visible card is exactly the work area");
                        c.Eq(0, ci.Overflow, what + ": nothing clipped");
                        bool inside = true;
                        foreach (CardLink l in cl) if (l.Rect.Left < m187 / 2 || l.Rect.Top < m187 / 2 || l.Rect.Right > m187 / 2 + bw || l.Rect.Bottom > m187 / 2 + bh) inside = false;
                        c.That(inside && cl.Count > 0, what + ": every link area is inside the visible card");
                        if (k.Key == "short")
                            c.That(ci.TrendHeight > Painter.TrendSectionH(true, true), what + ": the spare height goes to the 15-day chart (" + ci.TrendHeight.ToString(CultureInfo.InvariantCulture) + " DIP, was " + Painter.TrendSectionH(true, true).ToString(CultureInfo.InvariantCulture) + ")");
                        // TC-188: the Dell (2327 DIP zoomed) gets 3 columns, the laptop (1396) 2; with nothing running on the
                        // laptop the meters and the chart sit under Running (no tall empty Running panel).
                        c.Eq(area[0] == 2560, ci.ThreeColumns, "TC-188 " + what + ": 3 columns only from " + Painter.ThreeColumnW.ToString(CultureInfo.InvariantCulture) + " DIP");
                        c.Eq(false, ci.ChartLeft, "TC-188 " + what + ": the chart stays on the right (jobs running, or short lists)");
                    }
                }
            // TC-188: nothing running but 10 failed runs on the laptop: the meters and the chart move under Running.
            Painter.CardInfo cl188 = new Painter.CardInfo();
            using (Bitmap b6 = Painter.Card(quiet, cfg3, pd, 1f, false, Now, 0, new List<CardLink>(), "", tr, fails3, 1536, cl188, 872))
                c.That(cl188.ChartLeft && cl188.Overflow == 0, "TC-188 nothing running, " + fails3.Count.ToString(CultureInfo.InvariantCulture) + " failed runs: the chart moves under Running, nothing clipped");
            Painter.CardInfo tiny = new Painter.CardInfo();
            List<CardLink> tl2 = new List<CardLink>();
            using (Bitmap b5 = Painter.Card(Heavy(cfg3), cfg3, pd, 1f, false, Now, 0, tl2, "", tr, fails3, 600, tiny, 250))
            {
                bool inside = true;
                foreach (CardLink l in tl2) if (l.Rect.Top < 0 || l.Rect.Bottom > b5.Height - m187 / 2) inside = false;
                c.That(b5.Height - m187 == 250 && inside && tl2.Exists(delegate(CardLink l) { return l.Target == "action:showall"; }),
                       "TC-187 a 250 px tall card: exactly 250 px, links only inside it, Show all kept (" + tiny.Overflow.ToString(CultureInfo.InvariantCulture) + " px clipped)");
            }
        }

        static Color Over(Color top, Color under) { return Painter.Over(top, under); }

        // Pink or magenta: a saturated hue from violet-magenta (285) up to just short of pure red (355).
        static bool IsPink(Color c) { float hue = c.GetHue(); return c.GetSaturation() > 0.2f && hue >= 285f && hue < 355f; }

        static FinishedRun FailedRun(string repo, long id, string workflow, params string[] failedJobs)
        {
            FinishedRun r = new FinishedRun();
            r.Id = id; r.Repo = repo; r.Workflow = workflow; r.Branch = "main"; r.Conclusion = "failure"; r.CompletedUtc = Now;
            r.Url = "https://github.com/" + repo + "/actions/runs/" + id.ToString(CultureInfo.InvariantCulture);
            foreach (string j in failedJobs) { FinishedJob fj = new FinishedJob(); fj.Name = j; fj.Conclusion = "failure"; r.Jobs.Add(fj); }
            return r;
        }

        static object DoneJob(string name, string conclusion, int createdMinAgo, int startedMinAgo, int doneMinAgo)
        {
            return D("name", name, "status", "completed", "conclusion", conclusion, "runner_name", "build-box-1", "labels", new string[] { "self-hosted" },
                     "created_at", T(Now.AddMinutes(-createdMinAgo)), "started_at", T(Now.AddMinutes(-startedMinAgo)), "completed_at", T(Now.AddMinutes(-doneMinAgo)));
        }

        // Wave 2: settings, compact pill, finished runs, alerts, the watchdog, install codes, other taskbars.
        static void Wave2(Checks c, Config cfg, Snapshot s)
        {
            // TC-158: the new settings keep their values through a save and load; unknown values fall back.
            Settings a = new Settings();
            c.That(!a.Compact && a.AllTaskbars && a.Alerts && a.AlertFailed && a.AlertQueue.Count == 2 && a.AlertQueue[0] == 30 && a.AlertQueue[1] == 60,
                   "TC-158 defaults: full pill, every taskbar, alerts at 30 min and 1 h and on failed runs");
            a.Compact = true; a.AllTaskbars = false; a.AlertFailed = false; a.AlertQueue = new List<int>(new int[] { 15, 120 });
            a.SnoozeUntilUtc = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, DateTime.UtcNow.Hour, DateTime.UtcNow.Minute, 0, DateTimeKind.Utc).AddHours(1);
            Settings b = Settings.Parse(a.Text().Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries));
            c.That(b.Compact && !b.AllTaskbars && b.Alerts && !b.AlertFailed && b.AlertQueue.Count == 2 && b.AlertQueue[0] == 15 && b.AlertQueue[1] == 120 && b.SnoozeUntilUtc == a.SnoozeUntilUtc,
                   "TC-158 settings round trip (" + b.Text().Replace("\r\n", "; ") + ")");
            Settings odd = Settings.Parse(new string[] { "alert_queue=45,30,30,x,60", "snooze_until=2099-01-01T00:00:00Z", "alerts=0" });
            c.That(odd.AlertQueue.Count == 2 && odd.AlertQueue[0] == 30 && odd.AlertQueue[1] == 60 && odd.SnoozeUntilUtc == DateTime.MinValue && !odd.Alerts,
                   "TC-158 only menu thresholds count; a snooze past 2 days is dropped");

            // TC-159: the compact pill keeps the running total and the queue, without machine cells.
            List<PillCell> cc = Painter.Cells(s, cfg, Now, true);
            c.That(cc.Count == 2 && cc[0].Kind == CellKind.Title && cc[0].Value == "6" && cc[1].Kind == CellKind.Queue && cc[1].Value == "243",
                   "TC-159 compact pill: running total and queue only (" + cc.Count.ToString(CultureInfo.InvariantCulture) + " cells)");
            c.That(Painter.PillSize(cc, 1f).Width < Painter.PillSize(Painter.Cells(s, cfg, Now), 1f).Width, "TC-159 compact pill is narrower");
            List<PillCell> cf = Painter.Cells(Failed(), cfg, Now, true);
            c.That(cf.Count == 2 && cf[0].Value == "!" && cf[1].Value == "–", "TC-159 compact pill still shows ! and an unknown queue");

            // TC-197: the wide pill (a widget strip with room to spare): full machine names, a "Failed 24 h" cell, the oldest
            // wait in the queue's label; wider than the usual pill.
            List<PillCell> wc = Painter.Cells(s, cfg, Now, false, true, 3);
            List<PillCell> normalC = Painter.Cells(s, cfg, Now);
            bool names = true; int machinesW = 0, machinesN = 0;
            foreach (PillCell x in wc) if (x.Kind == CellKind.Machine) { machinesW++; if (!x.Wide || x.Code.Length <= 2) names = false; }
            foreach (PillCell x in normalC) if (x.Kind == CellKind.Machine) machinesN++;
            PillCell wf = wc.Find(delegate(PillCell x) { return x.Kind == CellKind.Failed; });
            PillCell wq = wc.FindLast(delegate(PillCell x) { return x.Kind == CellKind.Queue; });
            c.That(names && machinesW == machinesN && machinesW > 0, "TC-197 wide pill: every machine under its full name (" + machinesW.ToString(CultureInfo.InvariantCulture) + " machines)");
            c.That(wf != null && wf.Value == "3" && wf.Level == 2 && wf.Code == "Failed 24h" && wc[wc.Count - 1] == wq, "TC-197 wide pill: a red \"Failed 24 h\" cell before the queue");
            c.That(wq != null && wq.Value == "243" && wq.Code == "Queue 1h 9m" && wq.Spoken.Contains("oldest 1 h 9 min"), "TC-197 wide pill: the queue's label has its oldest wait (" + (wq == null ? "none" : wq.Code) + ")");
            c.That(Painter.PillSize(wc, 1f).Width > Painter.PillSize(normalC, 1f).Width, "TC-197 wide pill is wider than the usual pill");
            // TC-288: no failed run in 24 h still shows a "0" Failed 24h cell, not red (owner 2026-12-11: every count at a glance).
            List<PillCell> w0 = Painter.Cells(s, cfg, Now, false, true, 0);
            PillCell wf0 = w0.Find(delegate(PillCell x) { return x.Kind == CellKind.Failed; });
            c.That(wf0 != null && wf0.Value == "0" && wf0.Level == 0 && wf0.Spoken == "0 runs failed in the last 24 hours", "TC-288 wide pill: no failures shows Failed 24h 0, not red (" + (wf0 == null ? "none" : wf0.Spoken) + ")");
            c.That(Painter.Cells(s, cfg, Now, true, true, 3).Count == 2, "TC-197 the Compact pill setting wins over the wide pill");
            c.That(Painter.Cells(Failed(), cfg, Now, false, true, 3).Find(delegate(PillCell x) { return x.Kind == CellKind.Failed; }) == null,
                   "TC-197 wide pill without fresh data: no Failed cell, the queue stays unknown");

            // TC-198: the usual pill caps the machines at 8 and adds "+N"; the wide pill shows all of them.
            Snapshot ten = new Snapshot(); ten.TakenUtc = Now;
            for (int i = 0; i < 10; i++)
            {
                MachineView mv = new MachineView(); mv.Name = "build-box-" + i.ToString(CultureInfo.InvariantCulture); mv.Code = "B" + i.ToString(CultureInfo.InvariantCulture);
                mv.Configured = true; mv.State = MachineState.Busy; mv.Jobs.Add(new JobRow()); ten.Machines.Add(mv);
            }
            int tenN = 0, tenW = 0;
            foreach (PillCell x in Painter.Cells(ten, cfg, Now)) if (x.Kind == CellKind.Machine) tenN++;
            foreach (PillCell x in Painter.Cells(ten, cfg, Now, false, true, 0)) if (x.Kind == CellKind.Machine) tenW++;
            c.That(tenN == 9 && tenW == 10, "TC-198 10 machines: the usual pill shows 8 and +2, the wide pill all 10 (" + tenN.ToString(CultureInfo.InvariantCulture) + "/" + tenW.ToString(CultureInfo.InvariantCulture) + ")");
            MachineView longName = new MachineView(); longName.Name = "build-box-number-twelve"; longName.Code = "BX";
            string cut = Painter.WideName(longName);
            c.That(cut.Length == Painter.MaxWideName && cut.EndsWith("…"), "TC-198 a long machine name is cut to 14 characters with … (" + cut + ")");

            // TC-199: the strip's room for the wide pill: its width less the other pills, 1 gap per pill and at each end,
            // and 64 DIP the others may grow into (the 1920 px strip at 110% with 6 other pills: 863 px).
            c.Eq(863, Painter.StripRoom(1920, new List<int> { 170, 260, 112, 142, 121, 126 }, 7, 1.1f), "TC-199 strip room on a 1920 px strip");
            c.Eq(0, Painter.StripRoom(800, new List<int> { 500, 400 }, 7, 1f), "TC-199 a full strip leaves no room, never a negative one");

            // TC-200: the wide pill turns on with 16 DIP to spare and stays on while it fits, so it never flips at the limit.
            c.That(!Painter.UseWide(800, 810, false, 1f) && Painter.UseWide(800, 816, false, 1f), "TC-200 wide pill turns on only with 16 DIP to spare");
            c.That(Painter.UseWide(800, 810, true, 1f) && !Painter.UseWide(820, 810, true, 1f), "TC-200 wide pill stays on while it fits, goes back when it doesn't");
            c.That(!Painter.UseWide(100, 0, true, 1f) && !Painter.UseWide(100, -1, false, 1f), "TC-200 no strip room (taskbar, no strip): the usual pill");
            // TC-203: the fill pill, for 2 to 14 machines and rooms from a crowded strip to an empty 4K one: the richest
            // content that fits is used (whole names first), drawn at its own width (TC-289), never wider than the room.
            bool exact = true, richest = true, monotonic = true; string worst = "";
            foreach (int count in new int[] { 2, 5, 9, 14 })
            {
                Snapshot fs = new Snapshot(); fs.TakenUtc = Now;
                for (int i = 0; i < count; i++)
                {
                    MachineView mv = new MachineView(); mv.Name = (i % 2 == 0 ? "north-build-farm-max-" : "mac-runner-pool-") + i.ToString(CultureInfo.InvariantCulture);
                    mv.Code = "M" + i.ToString(CultureInfo.InvariantCulture); mv.Configured = true; mv.State = i % 3 == 0 ? MachineState.Idle : MachineState.Busy;
                    if (mv.State == MachineState.Busy) mv.Jobs.Add(new JobRow());
                    fs.Machines.Add(mv);
                }
                int lastStep = -1;
                foreach (int room in new int[] { 3300, 1900, 1300, 900, 640, 420, 260, 120 })
                    foreach (float sc in new float[] { 1f, 1.1f, 1.5f })
                    {
                        int step = -1;
                        List<PillCell> fc = Painter.FillCells(fs, cfg, Now, 2, room, sc, ref step);
                        int own = Painter.PillSize(fc, sc).Width;
                        using (Bitmap fb = Painter.Pill(fc, Palette.For(true), sc, false))
                        {
                            bool ok = fb.Width == own && (own <= room || step == Painter.FillSteps - 1);
                            if (!ok) { exact = false; worst = count + " machines, room " + room + " at " + sc + ": " + fb.Width + " px"; }
                        }
                        // Nothing richer than the chosen step would have fitted.
                        for (int j = 0; j < step; j++) if (Painter.PillSize(Painter.FillStepCells(j, fs, cfg, Now, 2), sc).Width <= room) richest = false;
                        if (sc == 1f) { if (lastStep >= 0 && step < lastStep) monotonic = false; lastStep = step; }
                    }
            }
            c.That(exact, "TC-289 fill pill: drawn at its own width, never stretched, never wider than its room whenever the compact pill fits" + (worst.Length > 0 ? " (" + worst + ")" : ""));
            c.That(richest, "TC-203 fill pill: the richest content that fits (whole names, then names cut to 24, 18, 14, 10, the usual pill, the compact one)");
            c.That(monotonic, "TC-203 fill pill: a smaller room never shows richer content");
            Snapshot two = new Snapshot(); two.TakenUtc = Now;
            for (int i = 0; i < 2; i++) { MachineView mv = new MachineView(); mv.Name = "north-build-farm-max"; mv.Code = "HM"; mv.Configured = true; mv.State = MachineState.Busy; mv.Jobs.Add(new JobRow()); two.Machines.Add(mv); }
            int st2 = -1; List<PillCell> big = Painter.FillCells(two, cfg, Now, 0, 1900, 1.1f, ref st2);
            c.That(st2 == 0 && big.Exists(delegate(PillCell x) { return x.Code == "north-build-farm-max"; }), "TC-203 fill pill with room to spare: whole machine names, never cut with …");
            c.That(Painter.PillSize(big, 1.1f).Width < 1900 / 3, "TC-289 fill pill with room to spare keeps its own width (" + Painter.PillSize(big, 1.1f).Width.ToString(CultureInfo.InvariantCulture) + " px of 1900)");

            // TC-204: the fill pill's content never flips back and forth when the room moves by a few px: a richer step
            // needs 16 DIP to spare, a poorer one is taken as soon as the richer stops fitting.
            int need0 = Painter.PillSize(Painter.FillStepCells(0, two, cfg, Now, 0), 1f).Width;
            int a204 = 1; Painter.FillCells(two, cfg, Now, 0, need0 + 4, 1f, ref a204);
            int b204 = 0; Painter.FillCells(two, cfg, Now, 0, need0 + 4, 1f, ref b204);
            int c204 = 1; Painter.FillCells(two, cfg, Now, 0, need0 + 16, 1f, ref c204);
            int d204 = 0; Painter.FillCells(two, cfg, Now, 0, need0 - 1, 1f, ref d204);
            c.That(a204 == 1 && b204 == 0 && c204 == 0 && d204 > 0, "TC-204 fill pill: whole names come back only with 16 DIP to spare, go at once when they no longer fit ("
                   + a204 + "/" + b204 + "/" + c204 + "/" + d204 + ")");

            // TC-290: the pill matches the System Stats (HW) pill: 34 DIP high, 8 DIP side padding, label 8.6 px and value
            // 13 px bold (6.45 pt and 9.75 pt), and a bar per cell (runner use, the queue's oldest wait against its limit).
            c.That(Painter.PillH == 34 && Painter.PillPad == 8 && Painter.PillLabelPx == 8.6f && Painter.PillValuePx == 13f,
                   "TC-290 pill type and geometry match the HW pill (34 DIP, 8 DIP padding, 8.6 px label, 13 px value)");
            List<PillCell> hw = Painter.Cells(s, cfg, Now);
            PillCell bb290 = hw.Find(delegate(PillCell x) { return x.Code == "BB"; });
            PillCell q290 = hw.FindLast(delegate(PillCell x) { return x.Kind == CellKind.Queue; });
            c.That(bb290 != null && Math.Abs(bb290.Frac - 1.0) < 0.001 && Math.Abs(hw[0].Frac - 1.0) < 0.001 && q290.Frac > 0 && q290.Frac <= 1,
                   "TC-290 bars: a busy machine's runner use, the title's, the queue's wait against its limit");
            c.That(double.IsNaN(hw.Find(delegate(PillCell x) { return x.Code == "LP"; }).Frac) && double.IsNaN(hw.Find(delegate(PillCell x) { return x.Code == "GH"; }).Frac),
                   "TC-290 no invented bar: an offline machine and GitHub's cloud (no runner count) get an empty track");
            // ...and the strip pill for the sample (3 busy machines, 1 offline, 3 failed, a queue) stays near the HW pill's size.
            int strip290 = Painter.PillSize(Painter.Cells(s, cfg, Now, false, true, 3), 1.1f).Width;
            c.That(strip290 <= 570, "TC-290 the sample's strip pill at 110% (with Done 24h, Failed 24h and the RUNNING CI title, owner 2026-12-12) is at most 570 px ("+ strip290.ToString(CultureInfo.InvariantCulture) + ")");

            // TC-292: the wide pill's long labels are short (the spoken text keeps them whole): GitHub's cloud is "GitHub",
            // the queue's wait "1h 9m", failures "Failed 24h".
            List<PillCell> w292 = Painter.Cells(s, cfg, Now, false, true, 3);
            PillCell gh292 = w292.Find(delegate(PillCell x) { return x.Spoken.StartsWith(Model.CloudName); });
            c.That(gh292 != null && gh292.Code == "GitHub", "TC-292 wide pill: GitHub's cloud reads GitHub, spoken GitHub cloud (" + (gh292 == null ? "none" : gh292.Code) + ")");
            c.Eq("9m|1h 9m|2d 3h", Painter.ShortWait(TimeSpan.FromMinutes(9.5)) + "|" + Painter.ShortWait(TimeSpan.FromMinutes(69)) + "|" + Painter.ShortWait(TimeSpan.FromHours(51)), "TC-292 short queue wait");

            // TC-291: every machine keeps its own cell, an idle one too ("0"), so none hides (owner 2026-12-11); every name
            // stays in the spoken text.
            Snapshot q291 = new Snapshot(); q291.TakenUtc = Now;
            string[] n291 = { "north-farm", "south-farm", "mac-pool", "lab-box" };
            for (int i = 0; i < n291.Length; i++)
            {
                MachineView mv = new MachineView(); mv.Name = n291[i]; mv.Code = "N" + i.ToString(CultureInfo.InvariantCulture); mv.Configured = true;
                mv.State = i == 0 ? MachineState.Busy : i == 3 ? MachineState.Offline : MachineState.Idle;
                if (i == 0) mv.Jobs.Add(new JobRow());
                q291.Machines.Add(mv);
            }
            foreach (bool wide291 in new bool[] { false, true })
            {
                List<PillCell> c291 = Painter.Cells(q291, cfg, Now, false, wide291, 0);
                List<PillCell> m291 = c291.FindAll(delegate(PillCell x) { return x.Kind == CellKind.Machine; });
                string vals = string.Join("|", m291.ConvertAll<string>(delegate(PillCell x) { return x.Value; }).ToArray());
                string said = Painter.AccessibleText(c291);
                c.That(m291.Count == 4 && vals == "1|0|0|Off" && !m291.Exists(delegate(PillCell x) { return x.Code == "Idle"; }) && said.Contains("south-farm 0 jobs") && said.Contains("lab-box offline"),
                       "TC-291 " + (wide291 ? "wide" : "usual") + " pill: a cell per machine, idle ones show 0, no shared Idle cell (" + vals + "; " + said + ")");
            }

            // TC-293: every pill but the compact one is at least the System Stats (HW) pill's width, 236 DIP (260 px at
            // 110%) plus EdgeDip for the capsule's anti-aliased ends; each cell is at least HW's 44 DIP cell and fits its
            // label and value; the cells, gaps and padding add up to the bitmap's width. A quiet pill is filled with content
            // (the cause, RUNNERS, LAST, JOBS 24H), not padding: with history its cells are drawn at their own widths, a fill
            // cell as wide as its label needs (RUNNERS 58 DIP, JOBS 24H 57) and never padded.
            Snapshot quiet293 = new Snapshot(); quiet293.TakenUtc = Now; quiet293.Machines = Model.BuildMachines(quiet293.Jobs, cfg.Machines, null);
            AccountHealth qh293 = new AccountHealth(); qh293.Name = "acme"; qh293.Remaining = 4980; qh293.Limit = 5000; quiet293.Accounts.Add(qh293);
            Snapshot runners293 = new Snapshot(); runners293.TakenUtc = Now; runners293.Machines = Model.BuildMachines(runners293.Jobs, cfg.Machines, null);
            runners293.Accounts.Add(qh293);
            foreach (MachineView mv in runners293.Machines) if (!mv.Cloud) { mv.RunnersOnline = 2; mv.RunnersTotal = 2; }
            Dictionary<string, Snapshot> k293 = new Dictionary<string, Snapshot>();
            k293["idle"] = quiet293; k293["idle with runners"] = runners293; k293["running"] = s; k293["failed"] = Failed(); k293["loading"] = new Snapshot(); k293["heavy"] = Heavy(cfg);
            string bad293 = "", narrow293 = "", padded293 = "";
            foreach (KeyValuePair<string, Snapshot> k in k293)
                foreach (PillExtras x293 in new PillExtras[] { null, SampleExtras() })
                    foreach (bool wide293 in new bool[] { false, true })
                        foreach (float sc in new float[] { 1f, 1.1f, 1.5f })
                        {
                            List<PillCell> p293 = Painter.Cells(k.Value, cfg, Now, false, wide293, wide293 ? 3 : 0, Painter.MaxWideName, x293);
                            string what = k.Key + (wide293 ? " wide" : "") + (x293 == null ? " no history" : "");
                            int w293 = Painter.PillSize(p293, sc).Width;
                            if (w293 < (int)Math.Ceiling((Painter.MinPillW + Painter.EdgeDip) * sc)) narrow293 += " " + what + " " + w293.ToString(CultureInfo.InvariantCulture) + " px at " + sc.ToString(CultureInfo.InvariantCulture);
                            float[] cw = Painter.CellWidths(p293);
                            float sum = Painter.PillPad * 2 + Painter.CellGap * (cw.Length - 1);
                            for (int i = 0; i < cw.Length; i++)
                            {
                                sum += cw[i];
                                float need = Math.Max(Painter.ValueWidth(p293[i].Value), Painter.CodeWidth(Painter.Label(p293[i]))) + Painter.CellSide * 2;
                                if (cw[i] < Painter.MinCellW || cw[i] < need) bad293 += " " + what + " cell " + Painter.Label(p293[i]);
                                if (x293 != null && k.Key != "loading" && cw[i] != Painter.CellWidth(p293[i])) padded293 += " " + what + " cell " + Painter.Label(p293[i]);
                                if (p293[i].Kind == CellKind.Info && k.Key != "loading" && (cw[i] > 58 || cw[i] > Painter.CellWidth(p293[i]))) padded293 += " " + what + " " + Painter.Label(p293[i]) + " " + cw[i].ToString("0", CultureInfo.InvariantCulture) + " DIP";
                            }
                            using (Bitmap b293 = Painter.Pill(p293, Palette.For(true), sc, false))
                                if (b293.Width != w293 || w293 != (int)Math.Ceiling(sum * sc)) bad293 += " " + what + " width " + b293.Width.ToString(CultureInfo.InvariantCulture) + "/" + w293.ToString(CultureInfo.InvariantCulture);
                        }
            c.That(narrow293.Length == 0, "TC-293 idle, running, failed, loading and heavy pills (usual and wide, with and without history) are at least 238 DIP, 262 px at 110%" + narrow293);
            c.That(bad293.Length == 0, "TC-293 every cell is at least 44 DIP and fits its label and value; cells, gaps and padding make the bitmap's width" + bad293);
            c.That(padded293.Length == 0, "TC-293 with history no cell is padded past its own width (loading aside: it lasts 1 round), and fill cells stay at 44-58 DIP" + padded293);
            List<PillCell> idle293 = Painter.Cells(quiet293, cfg, Now, false, SampleExtras());
            c.Eq("RUNNING CI|BB|MM|LP|DONE 24H|FAILED 24H|Q", string.Join("|", idle293.ConvertAll<string>(Painter.Label).ToArray()), "TC-293 the idle pill shows every machine, Done 24h and Failed 24h, so it is full without history cells");
            List<PillCell> run293 = Painter.Cells(runners293, cfg, Now, false, SampleExtras());
            c.Eq("RUNNING CI|BB|MM|LP|DONE 24H|FAILED 24H|Q", string.Join("|", run293.ConvertAll<string>(Painter.Label).ToArray()), "TC-293 runner data adds no RUNNERS cell once the pill is full");
            List<PillCell> f293 = Painter.Cells(Failed(), cfg, Now, false, SampleExtras());
            c.Eq("CI · SIGNED OUT|LAST|JOBS 24H|Q", string.Join("|", f293.ConvertAll<string>(Painter.Label).ToArray()), "TC-293 the failed pill names its cause and keeps the history cells, no RUNNERS without fresh data");
            c.Eq(Painter.RunningTitle, Painter.MarkReading(Painter.Cells(Failed(), cfg, Now, false, SampleExtras()), true)[0].Code, "TC-293 Refresh now puts the failed title back to RUNNING CI with …");
            c.Eq("RUNNING CI|CI|CI · SIGNED OUT", Painter.Label(Painter.Cells(s, cfg, Now, false, true, 3)[0]) + "|" + Painter.Label(Painter.Cells(s, cfg, Now, true, false, 0)[0]) + "|" + Painter.Label(Painter.Cells(Failed(), cfg, Now, false, true, 3)[0]),
                 "TC-293 the title says RUNNING CI on the usual and wide pills, CI on the compact one, the cause when data fails (owner 2026-12-12)");
            c.Eq(Painter.AccessibleText(Painter.Cells(s, cfg, Now)), Painter.AccessibleText(Painter.Cells(s, cfg, Now, false, SampleExtras())), "TC-293 a busy pill is full already: history adds no cell");
            c.Eq("now|12m|5h|3d", Painter.ShortAge(TimeSpan.FromSeconds(20)) + "|" + Painter.ShortAge(TimeSpan.FromMinutes(12.5)) + "|" + Painter.ShortAge(TimeSpan.FromHours(5.2)) + "|" + Painter.ShortAge(TimeSpan.FromHours(75)), "TC-293 short ages");
            JobHistory h293 = new JobHistory();
            foreach (int m in new int[] { 12, 300, 1500, 3000 }) { HistRow r = new HistRow(); r.Id = m; r.CompletedUtc = Now.AddMinutes(-m); h293.Rows.Add(r); }
            PillExtras e293 = PillExtras.From(h293, Now);
            c.That(e293.LastFinishedUtc == Now.AddMinutes(-12) && e293.Jobs24h == 2 && PillExtras.From(new JobHistory(), Now).Jobs24h == -1, "TC-293 extras from history.txt: the newest job and the jobs in 24 h; none without history");
            List<PillCell> cc293 = Painter.Cells(quiet293, cfg, Now, true, SampleExtras());
            c.That(cc293.Count == 2 && Painter.PillSize(cc293, 1f).Width < Painter.MinPillW, "TC-293 the compact pill keeps its own width and gets no fill cells (" + Painter.PillSize(cc293, 1f).Width.ToString(CultureInfo.InvariantCulture) + " DIP)");

            // TC-201: a pinned card closes on a click outside the pills and the card, never on one inside them or on a menu item.
            List<Rectangle> inside201 = new List<Rectangle> { new Rectangle(1200, 0, 260, 40), new Rectangle(300, 50, 1229, 768) };
            c.That(Painter.ClickClosesCard(new Point(100, 900), inside201, false), "TC-201 outside click: a click on the desktop closes a pinned card");
            c.That(!Painter.ClickClosesCard(new Point(1300, 20), inside201, false) && !Painter.ClickClosesCard(new Point(500, 400), inside201, false), "TC-201 outside click: a click on the pill or in the card keeps it");
            c.That(!Painter.ClickClosesCard(new Point(100, 900), inside201, true), "TC-201 outside click: a click on a menu item never closes it");
            c.That(Painter.ClickOpensCard(false, true) && !Painter.ClickOpensCard(true, true) && Painter.ClickOpensCard(true, false), "TC-210 click toggle: a click opens a closed card, closes it on the same pill, moves it to another pill");
            c.That(Painter.CloseHint.Contains("Click the pill again"), "TC-210 click toggle: the card's footer says a click closes it");

            // TC-160: a finished run read from its jobs; null while a job still runs.
            JobRow baseRow = new JobRow(); baseRow.Account = "acme"; baseRow.Repo = "acme/web-app"; baseRow.Workflow = "CI"; baseRow.Branch = "main"; baseRow.Url = "https://github.com/acme/web-app/actions/runs/101";
            Dictionary<string, object> doneResp = D("jobs", new object[] { DoneJob("build", "success", 20, 19, 5), DoneJob("lint", "failure", 20, 18, 9), DoneJob("e2e", "timed_out", 20, 15, 2) });
            FinishedRun fr = Model.FromFinishedJobs(doneResp, baseRow, 101);
            c.That(fr != null && fr.Failed && fr.FailedJobs.Count == 2 && fr.CompletedUtc == Now.AddMinutes(-2) && fr.RepoShort == "web-app" && fr.Jobs[0].StartedUtc == Now.AddMinutes(-19),
                   "TC-160 finished run: failed jobs, end time and job times");
            Dictionary<string, object> cancelResp = D("jobs", new object[] { DoneJob("build", "success", 9, 8, 5), DoneJob("lint", "cancelled", 9, 8, 4) });
            FinishedRun fc2 = Model.FromFinishedJobs(cancelResp, baseRow, 101);
            c.That(fc2 != null && fc2.Conclusion == "cancelled" && !fc2.Failed, "TC-160 a cancelled run is not a failure");
            Dictionary<string, object> lateResp = D("jobs", new object[] { DoneJob("build", "success", 9, 8, 5), D("name", "late", "status", "in_progress") });
            c.That(Model.FromFinishedJobs(lateResp, baseRow, 101) == null, "TC-160 a run with a job still going is not finished yet");

            // TC-161: a run that leaves the running list is read once more and handed on as finished, once.
            FakeFetcher ef = SampleFetcher();
            Collector ec = new Collector(cfg, delegate(AccountConfig ac) { return (IFetcher)ef; });
            Snapshot e1 = ec.Round(Now);
            ef.Answers["/repos/acme/web-app/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run("acme/web-app", 102, "E2E", "feature/login", 4348, 41, "u1"));
            ef.Answers["/repos/acme/web-app/actions/runs/101/jobs?filter=latest&per_page=100"] = doneResp;
            // First it only waits for an approval (not finished), then it completes as failed.
            ef.Answers["/repos/acme/web-app/actions/runs/101"] = D("id", 101, "status", "waiting", "conclusion", null);
            Snapshot e2 = ec.Round(Now.AddSeconds(30));
            ef.Answers["/repos/acme/web-app/actions/runs/101"] = D("id", 101, "status", "completed", "conclusion", "failure");
            Snapshot e3 = ec.Round(Now.AddSeconds(60));
            Snapshot e4 = ec.Round(Now.AddSeconds(90));
            FinishedRun got = e3.Finished.Count == 1 ? e3.Finished[0] : null;
            c.That(e1.Finished.Count == 0 && e2.Finished.Count == 0 && got != null && got.Id == 101 && got.Failed && got.Workflow == "CI" && got.Url.EndsWith("/actions/runs/101", StringComparison.Ordinal) && e4.Finished.Count == 0,
                   "TC-161 an ended run is read once it completes and reported once (" + e1.Finished.Count.ToString(CultureInfo.InvariantCulture) + "/" + e2.Finished.Count.ToString(CultureInfo.InvariantCulture) + "/" + e3.Finished.Count.ToString(CultureInfo.InvariantCulture) + "/" + e4.Finished.Count.ToString(CultureInfo.InvariantCulture) + ")");
            // A job failing under continue-on-error: the run succeeded, so it is no failure.
            FakeFetcher cf2 = SampleFetcher();
            Collector cc2 = new Collector(cfg, delegate(AccountConfig ac) { return (IFetcher)cf2; });
            cc2.Round(Now);
            cf2.Answers["/repos/acme/web-app/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run("acme/web-app", 102, "E2E", "feature/login", 4348, 41, "u1"));
            cf2.Answers["/repos/acme/web-app/actions/runs/101/jobs?filter=latest&per_page=100"] = doneResp;
            cf2.Answers["/repos/acme/web-app/actions/runs/101"] = D("id", 101, "status", "completed", "conclusion", "success");
            Snapshot coe = cc2.Round(Now.AddSeconds(30));
            c.That(coe.Finished.Count == 1 && !coe.Finished[0].Failed && coe.Finished[0].Conclusion == "success", "TC-161 the run's own conclusion wins over a job that may fail (continue-on-error)");
            c.Eq("failure", Model.RunConclusion("startup_failure", "success"), "TC-161 a run that could not start is a failure");

            // TC-162: the queue alert: once per highest threshold crossed, again only after the queue went short.
            Settings st = new Settings();
            AlertBook book = new AlertBook();
            List<AlertItem> due = Alerts.Due(s, cfg, st, book, Now);
            c.That(due.Count == 1 && due[0].Key == "q:30|q:60" && due[0].Title == "CI queue: a run has waited 1 h 9 min" && due[0].Url.IndexOf("web-app", StringComparison.Ordinal) >= 0,
                   "TC-162 a 69 min wait alerts once at 1 h (" + (due.Count > 0 ? due[0].Title + " / " + due[0].Text : "none") + ")");
            foreach (AlertItem x in due) book.MarkSent(x, Now);
            c.Eq(0, Alerts.Due(s, cfg, st, book, Now.AddSeconds(30)).Count, "TC-162 the same wait does not alert again");
            Snapshot shortQ = new Snapshot(); shortQ.TakenUtc = Now; AccountHealth sh = new AccountHealth(); sh.Name = "acme"; sh.Remaining = 4000; sh.Limit = 5000; shortQ.Accounts.Add(sh);
            Alerts.Due(shortQ, cfg, st, book, Now);
            c.Eq(1, Alerts.Due(s, cfg, st, book, Now).Count, "TC-162 after the queue went short it alerts again");
            AlertBook staleBook = new AlertBook();
            c.Eq(0, Alerts.Due(s, cfg, st, staleBook, Now.AddMinutes(10)).Count, "TC-162 old data never alerts");

            // TC-163: snoozed or off, nothing is due; held failed runs come out when the snooze ends.
            Settings sn = new Settings(); sn.SnoozeUntilUtc = Now.AddHours(1);
            AlertBook sb = new AlertBook();
            Snapshot withFail = new Snapshot(); withFail.TakenUtc = Now; withFail.Accounts.Add(sh);
            withFail.Finished.Add(FailedRun("acme/api", 501, "Release", "publish"));
            Alerts.Collect(withFail, sn, sb);
            c.That(Alerts.Due(s, cfg, sn, sb, Now).Count == 0 && sb.Pending.Count == 1, "TC-163 snoozed: nothing shown, the failed run is held");
            List<AlertItem> after = Alerts.Due(withFail, cfg, sn, sb, Now.AddHours(1).AddMinutes(1));
            c.That(after.Count == 1 && after[0].Title == "CI failed: api · Release" && after[0].Text == "main: publish failed." && after[0].Url.EndsWith("/runs/501", StringComparison.Ordinal),
                   "TC-163 the held failed run shows when the snooze ends (" + (after.Count > 0 ? after[0].Title + " / " + after[0].Text : "none") + ")");
            sb.MarkSent(after[0], Now);
            Alerts.Collect(withFail, sn, sb);
            c.That(sb.Pending.Count == 0, "TC-163 a failed run is told once");
            Settings off = new Settings(); off.Alerts = false;
            AlertBook ob = new AlertBook();
            Alerts.Collect(withFail, off, ob);
            c.That(Alerts.Due(s, cfg, off, ob, Now).Count == 0 && ob.Pending.Count == 0, "TC-163 alerts off: nothing collected or shown");
            Settings noFail = new Settings(); noFail.AlertFailed = false;
            AlertBook nb = new AlertBook();
            Alerts.Collect(withFail, noFail, nb);
            c.That(nb.Pending.Count == 0, "TC-163 failed-run alerts off: failed runs are not collected");

            // TC-164: a burst of failed runs is 1 notification; 3 or fewer are 1 each.
            AlertBook burst = new AlertBook();
            Snapshot many = new Snapshot(); many.TakenUtc = Now; many.Accounts.Add(sh);
            for (int i = 0; i < 5; i++) many.Finished.Add(FailedRun("acme/svc-" + i.ToString(CultureInfo.InvariantCulture), 600 + i, "CI", "test"));
            Settings plain = new Settings();
            Alerts.Collect(many, plain, burst);
            List<AlertItem> bd = Alerts.Due(many, cfg, plain, burst, Now);
            c.That(bd.Count == 1 && bd[0].Keys.Count == 5 && bd[0].Title == "5 CI runs failed" && bd[0].Text == "svc-0 · CI, svc-1 · CI, svc-2 · CI and 2 more.",
                   "TC-164 5 failed runs are 1 notification (" + (bd.Count > 0 ? bd[0].Title + " / " + bd[0].Text : "none") + ")");
            burst.MarkSent(bd[0], Now);
            c.Eq(0, burst.Pending.Count, "TC-164 the summary marks every run as told");
            AlertBook three = new AlertBook();
            Snapshot few = new Snapshot(); few.TakenUtc = Now; few.Accounts.Add(sh);
            for (int i = 0; i < 3; i++) few.Finished.Add(FailedRun("acme/svc-" + i.ToString(CultureInfo.InvariantCulture), 700 + i, "CI", "a", "b", "c", "d"));
            Alerts.Collect(few, plain, three);
            List<AlertItem> td = Alerts.Due(few, cfg, plain, three, Now);
            c.That(td.Count == 3 && td[0].Text == "main: a, b and 2 more failed.", "TC-164 3 failed runs are 3 notifications (" + (td.Count > 0 ? td[0].Text : "none") + ")");

            // TC-165: the book keeps 16 days of sent keys; the menu and test text read like the AI usage widgets'.
            AlertBook kept = new AlertBook();
            kept.Parse(new string[] { "q:30\t" + Now.AddDays(-1).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), "f:old\t" + Now.AddDays(-20).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), "junk" }, Now);
            c.That(kept.Sent.Count == 1 && kept.Sent.ContainsKey("q:30"), "TC-165 sent alerts are kept 16 days");
            c.Eq("Alerts: on (queue 30 min, 1 h; failed runs)", Alerts.MenuHeader(new Settings()), "TC-165 Alerts menu header");
            c.Eq("Alerts: off", Alerts.MenuHeader(off), "TC-165 Alerts menu header when off");
            c.Eq("You will be told when a run has queued 30 min or 1 h and when a run fails.", Alerts.TestText(new Settings()), "TC-165 test alert text");
            c.Eq("2 h", Alerts.Minutes(120), "TC-165 threshold wording");
            string xml = Alerts.ToastXml("a<b", "c&d", "https://github.com/acme/x?a=1&b=2");
            c.That(xml.IndexOf("a&lt;b", StringComparison.Ordinal) >= 0 && xml.IndexOf("c&amp;d", StringComparison.Ordinal) >= 0 && xml.IndexOf("a=1&amp;b=2", StringComparison.Ordinal) >= 0,
                   "TC-165 toast text and link are escaped");

            // TC-166: snooze ends: 1 hour, tomorrow 08:00, resume; the card and menu wording.
            DateTime localNoon = DateTime.SpecifyKind(DateTime.Now.Date.AddHours(12), DateTimeKind.Local);
            DateTime noonUtc = localNoon.ToUniversalTime();
            c.Eq(noonUtc.AddHours(1), Alerts.SnoozeUntil("1h", noonUtc), "TC-166 snooze for 1 hour");
            c.Eq(DateTime.MinValue, Alerts.SnoozeUntil("off", noonUtc), "TC-166 resume ends the snooze");
            DateTime morning = Alerts.SnoozeUntil("morning", noonUtc).ToLocalTime();
            c.That(morning.Hour == 8 && morning.Minute == 0 && morning.Date == localNoon.Date.AddDays(1), "TC-166 snooze until tomorrow 08:00 (" + morning.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + ")");
            DateTime early = DateTime.SpecifyKind(DateTime.Now.Date.AddHours(3), DateTimeKind.Local).ToUniversalTime();
            c.That(Alerts.SnoozeUntil("morning", early).ToLocalTime().Date == DateTime.Now.Date, "TC-166 before 05:00, morning is today");
            c.Eq("today 13:00", Alerts.FormatSnoozeEnd(noonUtc.AddHours(1), noonUtc), "TC-166 snooze end today");
            c.Eq("tomorrow 08:00", Alerts.FormatSnoozeEnd(Alerts.SnoozeUntil("morning", noonUtc), noonUtc), "TC-166 snooze end tomorrow");
            List<CardLink> nl = new List<CardLink>();
            int plainH, noticeH;
            using (Bitmap pc = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 2000, nl)) plainH = pc.Height;
            using (Bitmap nc = Painter.Card(s, cfg, Palette.For(true), 1f, false, Now, 2000, nl, "Alerts snoozed until today 13:00")) noticeH = nc.Height;
            c.That(noticeH > plainH, "TC-166 the card shows the snooze line (" + plainH.ToString(CultureInfo.InvariantCulture) + " -> " + noticeH.ToString(CultureInfo.InvariantCulture) + " px)");

            // TC-167: the watchdog's rules, the same as the AI usage widgets' watchdog.
            bool stale;
            c.Eq(WatchAction.None, Watchdog.Decide(false, true, false, false, 0, true, false, out stale), "TC-167 not installed: nothing");
            c.Eq(WatchAction.None, Watchdog.Decide(true, false, false, false, 0, true, false, out stale), "TC-167 Start with Windows off: nothing");
            c.Eq(WatchAction.None, Watchdog.Decide(true, true, true, false, 0, true, false, out stale), "TC-167 the user chose Exit: nothing");
            c.Eq(WatchAction.Start, Watchdog.Decide(true, true, false, false, 0, true, false, out stale), "TC-167 not running: start it");
            c.Eq(WatchAction.None, Watchdog.Decide(true, true, false, true, 20, true, false, out stale), "TC-167 fresh heartbeat: nothing");
            WatchAction once = Watchdog.Decide(true, true, false, true, 600, true, false, out stale);
            c.That(once == WatchAction.None && stale, "TC-167 1 stale check while responding (after sleep): wait, remember it");
            c.Eq(WatchAction.Replace, Watchdog.Decide(true, true, false, true, 600, true, true, out stale), "TC-167 stale twice: replace it");
            c.Eq(WatchAction.Replace, Watchdog.Decide(true, true, false, true, 600, false, false, out stale), "TC-167 stale and not responding: replace it");
            c.Eq(WatchAction.Replace, Watchdog.Decide(true, true, false, true, double.MaxValue, false, false, out stale), "TC-167 no heartbeat and not responding: replace it");
            string task = Watchdog.TaskXml(@"D:\Apps\A&B\CIWidget.exe", new DateTime(2026, 11, 28, 15, 0, 0));
            c.That(task.IndexOf("<Interval>PT5M</Interval>", StringComparison.Ordinal) > 0 && task.IndexOf("<Arguments>--watchdog</Arguments>", StringComparison.Ordinal) > 0 &&
                   task.IndexOf(@"<Command>D:\Apps\A&amp;B\CIWidget.exe</Command>", StringComparison.Ordinal) > 0 && task.IndexOf("<StartBoundary>2026-11-28T15:00:00</StartBoundary>", StringComparison.Ordinal) > 0 &&
                   task.IndexOf("<LogonType>InteractiveToken</LogonType>", StringComparison.Ordinal) > 0 && task.IndexOf("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>", StringComparison.Ordinal) > 0,
                   "TC-167 the task runs --watchdog every 5 min as the user, never 2 at once");
            string hb = Path.GetTempFileName();
            File.SetLastWriteTimeUtc(hb, DateTime.UtcNow.AddSeconds(-30));
            double age = Watchdog.HeartbeatAge(hb, DateTime.UtcNow);
            try { File.Delete(hb); } catch { }
            c.That(age >= 29 && age < 60 && Watchdog.HeartbeatAge(hb, DateTime.UtcNow) == double.MaxValue, "TC-167 heartbeat age, and missing reads as very old");

            // TC-168: install result codes; the installer .cmd accepts 4, 5 and 6 as installed with a warning.
            c.That(SelfInstall.ResultCode(true, true) == 0 && SelfInstall.ResultCode(false, true) == 4 && SelfInstall.ResultCode(true, false) == 5 && SelfInstall.ResultCode(false, false) == 6,
                   "TC-168 install codes: 0 ok, 4 no Startup, 5 no watchdog, 6 neither");

            // TC-169: the pill on another taskbar sits left of its clock, centred; on a vertical bar, centred across it.
            Native.RECT hbar = new Native.RECT(); hbar.Left = 1920; hbar.Top = 1040; hbar.Right = 3840; hbar.Bottom = 1080;
            Point hp = ZOrder.SecondaryPoint(hbar, new Size(120, 28), 1f);
            c.That(hp.X == 3514 && hp.Y == 1046, "TC-169 pill on a 2nd horizontal taskbar (" + hp.X.ToString(CultureInfo.InvariantCulture) + "," + hp.Y.ToString(CultureInfo.InvariantCulture) + ")");
            Point hp2 = ZOrder.SecondaryPoint(hbar, new Size(180, 42), 1.5f);
            c.That(hp2.X == 3840 - 300 - 9 - 180 && hp2.Y == 1040 - 1, "TC-169 the gap and clock room scale with DPI (" + hp2.X.ToString(CultureInfo.InvariantCulture) + "," + hp2.Y.ToString(CultureInfo.InvariantCulture) + ")");
            Native.RECT vbar = new Native.RECT(); vbar.Left = 0; vbar.Top = 0; vbar.Right = 60; vbar.Bottom = 1080;
            Point vp = ZOrder.SecondaryPoint(vbar, new Size(40, 28), 1f);
            c.That(vp.X == 10 && vp.Y == 1080 - 200 - 6 - 28, "TC-169 pill on a vertical taskbar (" + vp.X.ToString(CultureInfo.InvariantCulture) + "," + vp.Y.ToString(CultureInfo.InvariantCulture) + ")");
            // A screenshot overlay (Win+Shift+S, Print Screen) covers the monitor but is not a full-screen app: the pill stays.
            c.That(ZOrder.IsShellProcess("SnippingTool") && ZOrder.IsShellProcess("ScreenClippingHost") && ZOrder.IsShellProcess("explorer") && !ZOrder.IsShellProcess("vlc") && SolarityWidgets.Strip.IsScreenshotProcess("SnippingTool") && !SolarityWidgets.Strip.IsScreenshotProcess("vlc"),
                   "full screen: screenshot overlays and the shell never hide the pill, apps do");
        }

        // Pixels with ink after drawing s in the pill's value font into a box of the given width (left aligned, as Text() trims).
        static int InkCount(string s, float width)
        {
            using (Bitmap bmp = new Bitmap(220, 30))
            {
                bmp.SetResolution(96, 96);
                using (Graphics g = Graphics.FromImage(bmp))
                using (Font f = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Point))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    Painter.Text(g, s, f, Color.Black, new RectangleF(0, 0, width, 30), StringAlignment.Near, StringAlignment.Center);
                }
                int n = 0;
                for (int y = 0; y < bmp.Height; y++) for (int x = 0; x < bmp.Width; x++) if (bmp.GetPixel(x, y).A > 60) n++;
                return n;
            }
        }

        // Regression tests for the QA campaign's bugs, each named by its test case (TC-<case issue>).
        static void QaRegression(Checks c, Config cfg, Snapshot sample)
        {
            // TC-30: a 4-digit count is shortened in the pill's title and machine cells, never cut to "1…".
            Snapshot big = new Snapshot(); big.TakenUtc = Now;
            for (int i = 0; i < 1234; i++)
            {
                JobRow j = new JobRow(); j.Repo = "acme/web-app"; j.Workflow = "CI"; j.Job = "t" + i.ToString(CultureInfo.InvariantCulture);
                j.Url = "https://github.com/acme/web-app/actions/runs/1/job/" + i.ToString(CultureInfo.InvariantCulture);
                j.Runner = "build-box-1"; j.Status = "in_progress"; j.StartedUtc = Now.AddMinutes(-1); big.Jobs.Add(j);
            }
            big.Machines = Model.BuildMachines(big.Jobs, cfg.Machines, null);
            AccountHealth bh = new AccountHealth(); bh.Name = "acme"; bh.Remaining = 4000; bh.Limit = 5000; big.Accounts.Add(bh);
            List<PillCell> bc = Painter.Cells(big, cfg, Now);
            c.Eq("1.2k", bc[0].Value, "TC-30 pill title shortens 1,234 to 1.2k");
            c.That(bc.Exists(delegate(PillCell x) { return x.Code == "BB" && x.Value == "1.2k"; }), "TC-30 machine cell shortens 1,234 to 1.2k");
            // ...and each cell is wide enough for its value and its label, with CellSide DIP each side.
            float vw = Painter.ValueWidth("1.2k");
            c.That(Painter.CellWidth(bc[0]) >= vw + Painter.CellSide * 2, "TC-30 pill title is wide enough for 1.2k");
            c.That(bc.TrueForAll(delegate(PillCell x) { return Painter.CellWidth(x) >= Math.Max(Painter.ValueWidth(x.Value), Painter.CodeWidth(Painter.Label(x))) + Painter.CellSide * 2; }), "TC-30 cells are wide enough for their values and labels");
            c.That(Painter.CellWidth(bc[0]) >= Painter.MinCellW, "TC-30 title cell keeps at least its base width for 1.2k");
            // Drawn into the title cell, "1.2k" leaves the same ink as in a wide box: nothing was trimmed.
            float area = Painter.CellWidth(bc[0]);
            c.That(InkCount("1.2k", area) == InkCount("1.2k", 200), "TC-30 1.2k is drawn whole in the title cell (ink " + InkCount("1.2k", area).ToString(CultureInfo.InvariantCulture) + " vs " + InkCount("1.2k", 200).ToString(CultureInfo.InvariantCulture) + ")");

            // TC-35: the line under a machine whose rows are not drawn says how many jobs it has, not "+N more".
            c.Eq("+3 more jobs on Build box", Painter.MoreJobsText(3, 2, "Build box"), "TC-35 more jobs after shown rows");
            c.Eq("2 jobs on Build box", Painter.MoreJobsText(2, 0, "Build box"), "TC-35 no rows shown: no \"more\"");

            // TC-36: 30 busy machines keep the card under its height cap, the rest in a "+N more machines" line.
            Snapshot wide = new Snapshot(); wide.TakenUtc = Now;
            List<MachineRule> rigs = new List<MachineRule>();
            for (int i = 0; i < 60; i++)
            {
                int m = i / 2;
                string rig = "rig-" + (char)('a' + m / 26) + (char)('a' + m % 26);
                JobRow j = new JobRow(); j.Repo = "acme/api"; j.Workflow = "CI"; j.Job = "j" + i.ToString(CultureInfo.InvariantCulture);
                j.Url = "https://github.com/acme/api/actions/runs/2/job/" + i.ToString(CultureInfo.InvariantCulture);
                if (i % 2 == 0) rigs.Add(new MachineRule { Name = rig });
                j.Runner = rig + "-1"; j.Status = "in_progress"; j.StartedUtc = Now.AddMinutes(-i); wide.Jobs.Add(j);
            }
            wide.Machines = Model.BuildMachines(wide.Jobs, rigs, null);
            AccountHealth wh = new AccountHealth(); wh.Name = "acme"; wh.Remaining = 4000; wh.Limit = 5000; wide.Accounts.Add(wh);
            List<CardLink> wl = new List<CardLink>();
            using (System.Drawing.Bitmap card = Painter.Card(wide, cfg, Palette.For(true), 1f, false, Now, 1000, wl))
                c.That(card.Height <= 1040, "TC-36 card with 30 busy machines fits its 1,000 px cap (" + card.Height.ToString(CultureInfo.InvariantCulture) + ")");
            c.Eq(11, Painter.FitCount(30, 500, 40, 22), "TC-36 machines that fit keep room for the +N line");
            c.Eq(3, Painter.FitCount(3, 500, 40, 22), "TC-36 all machines fit: no +N line");

            // TC-37: idle chips that don't all fit end with "+N", with room kept for it.
            float[] chips29 = new float[29];
            for (int i = 0; i < chips29.Length; i++) chips29[i] = 40;
            Func<int, float> plus = delegate(int left) { return 20f; };
            c.Eq(6, Painter.ChipsFit(chips29, 0, 300, 5, plus), "TC-37 6 of 29 chips fit, room kept for +23");
            c.Eq(2, Painter.ChipsFit(new float[] { 40, 40 }, 0, 85, 5, plus), "TC-37 the last chip needs no room for +N");

            // TC-38: a redraw of Show all keeps the selected job.
            using (AllViewForm av = new AllViewForm(Settings.Parse(new string[0])))
            {
                IntPtr handle = av.Handle;
                foreach (System.Windows.Forms.Control ctl in av.Controls) handle = ctl.Handle;   // the list's window, as when shown
                av.SetData(sample);
                string url = sample.Jobs[sample.Jobs.Count - 1].Url;
                av.SelectUrl(url);
                c.Eq(url, av.SelectedUrl, "TC-38 a job can be selected");
                av.SetData(sample);
                c.Eq(url, av.SelectedUrl, "TC-38 Show all keeps the selected job across a redraw");
            }

            // TC-39: a config saved mid-edit keeps the last good config.
            Config good = Config.Parse(SampleConfig);
            Config bad = Config.FromText("{ \"machines\": [", good);
            c.That(bad.Machines.Count == 3 && bad.Accounts[0].Name == "acme" && bad.Error.IndexOf("last good config", StringComparison.Ordinal) >= 0,
                   "TC-39 broken config keeps the last good one and says so (" + bad.Error + ")");
            c.That(Config.FromText("{ not json", null).Error.Length > 0, "TC-39 broken first config is reported");

            // TC-42: a warning set alone never puts the critical wait under it.
            Config warn = Config.Parse("{\"queue_warn_minutes\": 60}");
            c.That(warn.QueueCritMinutes >= warn.QueueWarnMinutes, "TC-42 critical wait at least the warning (" + warn.QueueCritMinutes.ToString(CultureInfo.InvariantCulture) + ")");

            // TC-43: an emoji machine code is never cut inside a character.
            Config emo = Config.Parse("{\"machines\": [{\"name\": \"x\", \"code\": \"\uD83D\uDE80\uD83D\uDE80\"}]}");
            c.Eq("\uD83D\uDE80\uD83D\uDE80", emo.Machines[0].Code, "TC-43 2 emoji kept whole");
            c.Eq(6, Model.FirstChars("\uD83D\uDE80\uD83D\uDE80\uD83D\uDE80\uD83D\uDE80", 3).Length, "TC-43 3 of 4 emoji, no lone surrogate");

            // TC-46: 2 accounts that see the same org count each job, queue and repo once.
            Config two = Config.Parse(SampleConfig.Replace("{ \"name\": \"acme\", \"orgs\": [\"acme\"], \"runner_orgs\": [\"acme\"] }",
                "{ \"name\": \"one\", \"orgs\": [\"acme\"] }, { \"name\": \"two\", \"orgs\": [\"acme\"] }"));
            FakeFetcher tf = SampleFetcher();
            Snapshot ts = new Collector(two, delegate(AccountConfig a) { return (IFetcher)tf; }).Round(Now);
            c.Eq(2, two.Accounts.Count, "TC-46 config has 2 accounts");
            c.That(ts.RunningCount == 6 && ts.Jobs.Count == 7 && ts.QueuedCount == 243 && ts.ReposWatched == 4,
                   "TC-46 each job counted once (running " + ts.RunningCount.ToString(CultureInfo.InvariantCulture) + ", queued " + ts.QueuedCount.ToString(CultureInfo.InvariantCulture) + ", repos " + ts.ReposWatched.ToString(CultureInfo.InvariantCulture) + ")");

            // TC-47 to TC-50: a failing API is an error or a note, never "nothing running".
            FakeFetcher f401 = SampleFetcher(); f401.FailAll = 401;
            Snapshot s401 = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f401; }).Round(Now);
            c.That(s401.FirstError.IndexOf("refused the token", StringComparison.Ordinal) >= 0, "TC-47 a refused token is an error (" + s401.FirstError + ")");
            FakeFetcher f500 = SampleFetcher(); f500.FailAll = 500;
            Snapshot s500 = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f500; }).Round(Now);
            c.That(s500.FirstError.IndexOf("could not list the repos of acme", StringComparison.Ordinal) >= 0, "TC-48 a 500 is an error (" + s500.FirstError + ")");
            FakeFetcher fbad = SampleFetcher(); fbad.Garbage = true;
            Snapshot sbad = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)fbad; }).Round(Now);
            c.That(sbad.FirstError.IndexOf("unreadable answer", StringComparison.Ordinal) >= 0, "TC-49 unreadable JSON is an error (" + sbad.FirstError + ")");
            FakeFetcher f502 = SampleFetcher(); f502.FailPath["/repos/acme/web-app/actions/runs/101/jobs?filter=latest&per_page=100"] = 502;
            Snapshot s502 = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f502; }).Round(Now);
            c.That(s502.Note.IndexOf("1 repo could not be read", StringComparison.Ordinal) >= 0, "TC-50 a run whose jobs can't be read is noted (" + s502.Note + ")");

            // TC-51: out of API calls is a pause, never an account error.
            FakeFetcher f403 = SampleFetcher(); f403.FailAll = 403; f403.Remaining = 0;
            Snapshot s403 = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)f403; }).Round(Now);
            c.That(s403.FirstError.Length == 0 && s403.Note == "Paused until the API limit resets", "TC-51 rate limit: paused, no error (" + s403.FirstError + " / " + s403.Note + ")");

            // TC-53: a gh that hangs is stopped after the timeout, not waited for. ping runs itself, not under cmd: the
            // kill ends only the process it started, and an orphaned ping would hold this test's redirected output (TC-136).
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            string outText;
            int code = Tokens.Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "PING.EXE"), "-n 8 127.0.0.1", 1000, out outText);
            sw.Stop();
            c.That(code == -1 && sw.ElapsedMilliseconds < 5000, "TC-53 a hanging helper is stopped after 1 s (" + sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms)");

            // TC-54 and TC-55: a 150-job matrix and 130 runs are read past the first page.
            Config pages = Config.Parse("{ \"accounts\": [ { \"name\": \"acme\", \"repos\": [\"acme/big\", \"acme/many\"] } ] }");
            FakeFetcher pf = new FakeFetcher();
            string jp = "/repos/acme/big/actions/runs/501/jobs?filter=latest&per_page=100";
            pf.Answers["/repos/acme/big/actions/runs?status=in_progress&per_page=100"] = Runs(1, Run("acme/big", 501, "CI", "main", 0, 5, "u1"));
            pf.Answers["/repos/acme/big/actions/runs?status=queued&per_page=100"] = Runs(0);
            object[] jobs1 = new object[100], jobs2 = new object[50];
            for (int i = 0; i < 150; i++)
            {
                object jo = Job("acme/big", 10000 + i, "shard " + i.ToString(CultureInfo.InvariantCulture), "in_progress", "build-box-1", 5, new string[] { "self-hosted" }, Steps, 3);
                if (i < 100) jobs1[i] = jo; else jobs2[i - 100] = jo;
            }
            pf.Answers[jp] = D("total_count", 150, "jobs", jobs1);
            pf.Answers[jp + "&page=2"] = D("total_count", 150, "jobs", jobs2);
            string rp = "/repos/acme/many/actions/runs?status=in_progress&per_page=100";
            object[] runs1 = new object[100], runs2 = new object[30];
            for (int i = 0; i < 130; i++)
            {
                long id = 7000 + i;
                object ro = Run("acme/many", id, "CI", "main", 0, 5, "u1");
                if (i < 100) runs1[i] = ro; else runs2[i - 100] = ro;
                pf.Answers["/repos/acme/many/actions/runs/" + id.ToString(CultureInfo.InvariantCulture) + "/jobs?filter=latest&per_page=100"] =
                    D("total_count", 1, "jobs", new object[] { Job("acme/many", 20000 + i, "test", "in_progress", "build-box-2", 5, new string[] { "self-hosted" }, Steps, 3) });
            }
            pf.Answers[rp] = Runs(130, runs1);
            pf.Answers[rp + "&page=2"] = Runs(130, runs2);
            pf.Answers["/repos/acme/many/actions/runs?status=queued&per_page=100"] = Runs(0);
            Snapshot psn = new Collector(pages, delegate(AccountConfig a) { return (IFetcher)pf; }).Round(Now);
            c.Eq(150, psn.Jobs.FindAll(delegate(JobRow j) { return j.Repo == "acme/big" && j.Running; }).Count, "TC-54 all 150 jobs of a big matrix");
            c.Eq(130, psn.Jobs.FindAll(delegate(JobRow j) { return j.Repo == "acme/many" && j.Running; }).Count, "TC-55 all 130 runs in progress");

            // TC-60: a Startup change that fails tells the user, with the folder.
            string notDir = Path.GetTempFileName();
            string told = null;
            bool set = Startup.Toggle(true, Path.Combine(notDir, "Startup"), delegate(string m) { told = m; });
            try { File.Delete(notDir); } catch { }
            c.That(!set && told != null && told.IndexOf("Could not add CI Widget", StringComparison.Ordinal) >= 0, "TC-60 a failed Startup change is told (" + (told ?? "nothing") + ")");
        }

        static MachineView Find(Snapshot s, string name)
        {
            foreach (MachineView m in s.Machines) if (m.Name == name) return m;
            return null;
        }

        // WCAG 2 contrast: relative luminance of opaque colours, and the lowest ratio of any text colour on any background.
        static double Luminance(Color c)
        {
            double[] ch = { c.R / 255.0, c.G / 255.0, c.B / 255.0 };
            for (int i = 0; i < 3; i++) ch[i] = ch[i] <= 0.03928 ? ch[i] / 12.92 : Math.Pow((ch[i] + 0.055) / 1.055, 2.4);
            return 0.2126 * ch[0] + 0.7152 * ch[1] + 0.0722 * ch[2];
        }

        static double MinContrast(IEnumerable<Color> texts, Color[] backgrounds)
        {
            double min = double.MaxValue;
            foreach (Color t in texts)
                foreach (Color b in backgrounds)
                {
                    double x = Luminance(t), y = Luminance(b);
                    min = Math.Min(min, (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05));
                }
            return Math.Floor(min * 100) / 100;
        }

        // "1536x912" -> 1536 by 912; anything else is false.
        public static bool ParseSize(string s, out Size size)
        {
            size = Size.Empty;
            if (string.IsNullOrEmpty(s)) return false;
            string[] parts = s.ToLowerInvariant().Split('x');
            int a, b;
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out a) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out b) || a < 200 || b < 200 || a > 20000 || b > 20000) return false;
            size = new Size(a, b);
            return true;
        }

        // Invented failed runs for the renders and tests: the newest first, ages 4 min to 9 h.
        public static List<FinishedRun> SampleFailures()
        {
            string[][] rows = {
                new string[] { "acme/web-app", "E2E", "feature/login", "4" }, new string[] { "acme/api", "CI", "main", "18" },
                new string[] { "acme/mobile", "iOS", "release/2.4", "47" }, new string[] { "acme/web-app", "CI", "fix/cart-total", "95" },
                new string[] { "acme/docs", "Links", "main", "180" }, new string[] { "acme/api", "Release", "main", "320" },
                new string[] { "acme/mobile", "Android", "feature/push", "410" }, new string[] { "acme/web-app", "Lint", "chore/deps", "540" } };
            List<FinishedRun> l = new List<FinishedRun>();
            for (int i = 0; i < rows.Length; i++)
            {
                FinishedRun r = new FinishedRun();
                r.Id = 9000 + i; r.Repo = rows[i][0]; r.Workflow = rows[i][1]; r.Branch = rows[i][2]; r.Conclusion = "failure";
                r.CompletedUtc = Now.AddMinutes(-int.Parse(rows[i][3], CultureInfo.InvariantCulture));
                r.Url = "https://github.com/" + r.Repo + "/actions/runs/" + r.Id.ToString(CultureInfo.InvariantCulture);
                l.Add(r);
            }
            return l;
        }

        // Invented completed runs of the last 24 hours for the renders and tests: the failed ones above plus passed and
        // cancelled runs, 40 in all, the newest first (through Painter.AddCompleted, as the widget keeps them).
        public static List<FinishedRun> SampleCompleted()
        {
            string[] repos = { "acme/web-app", "acme/api", "acme/mobile", "acme/docs", "acme/infra" };
            string[] flows = { "CI", "E2E", "Lint", "Deploy", "Release", "iOS", "Android" };
            string[] branches = { "main", "feature/search", "fix/timeout", "release/2.4", "chore/deps" };
            List<FinishedRun> l = new List<FinishedRun>();
            for (int i = 0; i < 32; i++)
            {
                FinishedRun r = new FinishedRun();
                r.Id = 9100 + i; r.Repo = repos[i % repos.Length]; r.Workflow = flows[i % flows.Length]; r.Branch = branches[(i * 3) % branches.Length];
                r.Conclusion = i % 9 == 4 ? "cancelled" : "success";
                r.CompletedUtc = Now.AddMinutes(-(2 + i * 43));
                r.Url = "https://github.com/" + r.Repo + "/actions/runs/" + r.Id.ToString(CultureInfo.InvariantCulture);
                l.Add(r);
            }
            l.AddRange(SampleFailures());
            return Painter.AddCompleted(null, l, Painter.MaxCompleted, Now);
        }

        // ------------------------------------------------------------------ renders (README images, design review)
        public static int Render(string dir) { return Render(dir, ""); }

        public static int Render(string dir, string work)
        {
            Directory.CreateDirectory(dir);
            Config cfg;
            Snapshot sample = Sample(out cfg);
            Dictionary<string, Snapshot> kinds = new Dictionary<string, Snapshot>();
            kinds["sample"] = sample; kinds["heavy"] = Heavy(cfg); kinds["error"] = Failed(); kinds["loading"] = new Snapshot();
            Snapshot quiet = new Snapshot(); quiet.TakenUtc = Now; quiet.ReposWatched = 4; quiet.Machines = Model.BuildMachines(quiet.Jobs, cfg.Machines, null);
            AccountHealth qh = new AccountHealth(); qh.Name = "acme"; qh.Remaining = 4980; qh.Limit = 5000; quiet.Accounts.Add(qh);
            kinds["quiet"] = quiet;
            kinds["paused"] = WithLeft(cfg, SampleFetcher(), 150).Round(Now);
            // Old data, drawn 12 min after its last read: with jobs, and with nothing running; and 1 repo that fails to read.
            kinds["old"] = sample; kinds["old-quiet"] = quiet; kinds["old-repo"] = OneRepoFails(cfg, Now.AddMinutes(12));
            int n = 0;
            foreach (bool dark in new bool[] { true, false })
            {
                Palette p = Palette.For(dark);
                Color bar = dark ? Palette.Hex("#1C1C1C") : Palette.Hex("#EEEEEE");
                foreach (KeyValuePair<string, Snapshot> k in kinds)
                {
                    DateTime at = k.Key.StartsWith("old", StringComparison.Ordinal) ? Now.AddMinutes(12) : Now;
                    foreach (float sc in new float[] { 1f, 1.1f, 1.5f, 2f })
                    {
                        using (Bitmap pill = Painter.Pill(Painter.Cells(k.Value, cfg, at, false, SampleExtras()), p, sc, false))
                        using (Bitmap canvas = new Bitmap(pill.Width + (int)(48 * sc), (int)(48 * sc), PixelFormat.Format32bppArgb))
                        {
                            canvas.SetResolution(96, 96);
                            canvas.SetResolution(96, 96);
                        using (Graphics g = Graphics.FromImage(canvas))
                            {
                                g.Clear(bar);
                                g.DrawImage(pill, (int)(24 * sc), (canvas.Height - pill.Height) / 2, pill.Width, pill.Height);
                            }
                            canvas.Save(Path.Combine(dir, string.Format(CultureInfo.InvariantCulture, "pill-{0}-{1}-{2:000}.png", dark ? "dark" : "light", k.Key, sc * 100)), ImageFormat.Png);
                            n++;
                        }
                    }
                    using (Bitmap card = Painter.Card(k.Value, cfg, p, 1.25f, false, at, 900, null))
                    using (Bitmap canvas = new Bitmap(card.Width + 40, card.Height + 40, PixelFormat.Format32bppArgb))
                    {
                        canvas.SetResolution(96, 96);
                        using (Graphics g = Graphics.FromImage(canvas))
                        {
                            using (LinearGradientBrush wall = new LinearGradientBrush(new Rectangle(0, 0, canvas.Width, canvas.Height),
                                dark ? Palette.Hex("#0B1026") : Palette.Hex("#DCE6F5"), dark ? Palette.Hex("#1B2333") : Palette.Hex("#EEF2F7"), 60f))
                                g.FillRectangle(wall, 0, 0, canvas.Width, canvas.Height);
                            g.DrawImage(card, 20, 20, card.Width, card.Height);
                        }
                        canvas.Save(Path.Combine(dir, string.Format("card-{0}-{1}-125.png", dark ? "dark" : "light", k.Key)), ImageFormat.Png);
                        n++;
                    }
                }
            }
            // The card with the "Last 15 days" chart (invented history).
            List<TrendDay> trend = SampleTrend();
            foreach (bool dark in new bool[] { true, false })
            {
                Palette p = Palette.For(dark);
                using (Bitmap card = Painter.Card(sample, cfg, p, 1.25f, false, Now, 1100, null, "", trend))
                using (Bitmap canvas = new Bitmap(card.Width + 40, card.Height + 40, PixelFormat.Format32bppArgb))
                {
                    canvas.SetResolution(96, 96);
                    using (Graphics g = Graphics.FromImage(canvas))
                    {
                        using (LinearGradientBrush wall = new LinearGradientBrush(new Rectangle(0, 0, canvas.Width, canvas.Height),
                            dark ? Palette.Hex("#0B1026") : Palette.Hex("#DCE6F5"), dark ? Palette.Hex("#1B2333") : Palette.Hex("#EEF2F7"), 60f))
                            g.FillRectangle(wall, 0, 0, canvas.Width, canvas.Height);
                        g.DrawImage(card, 20, 20, card.Width, card.Height);
                    }
                    canvas.Save(Path.Combine(dir, string.Format("card-{0}-trend-125.png", dark ? "dark" : "light")), ImageFormat.Png);
                    n++;
                }
            }
            // The compact pill and a card with alerts snoozed.
            foreach (bool dark in new bool[] { true, false })
            {
                Palette p = Palette.For(dark);
                Color bar = dark ? Palette.Hex("#1C1C1C") : Palette.Hex("#EEEEEE");
                foreach (float sc in new float[] { 1f, 1.5f })
                    using (Bitmap pill = Painter.Pill(Painter.Cells(sample, cfg, Now, true), p, sc, false))
                    using (Bitmap canvas = new Bitmap(pill.Width + (int)(48 * sc), (int)(48 * sc), PixelFormat.Format32bppArgb))
                    {
                        canvas.SetResolution(96, 96);
                        using (Graphics g = Graphics.FromImage(canvas)) { g.Clear(bar); g.DrawImage(pill, (int)(24 * sc), (canvas.Height - pill.Height) / 2, pill.Width, pill.Height); }
                        canvas.Save(Path.Combine(dir, string.Format(CultureInfo.InvariantCulture, "pill-{0}-compact-{1:000}.png", dark ? "dark" : "light", sc * 100)), ImageFormat.Png);
                        n++;
                    }
                // The wide pill (a widget strip with room to spare), with 40 runs completed and 3 failed in the last 24 hours.
                foreach (float sc in new float[] { 1f, 1.1f, 1.5f })
                    using (Bitmap pill = Painter.Pill(Painter.Cells(sample, cfg, Now, false, true, 3, 40, Painter.MaxWideName, SampleExtras()), p, sc, false))
                    using (Bitmap canvas = new Bitmap(pill.Width + (int)(48 * sc), (int)(48 * sc), PixelFormat.Format32bppArgb))
                    {
                        canvas.SetResolution(96, 96);
                        using (Graphics g = Graphics.FromImage(canvas)) { g.Clear(bar); g.DrawImage(pill, (int)(24 * sc), (canvas.Height - pill.Height) / 2, pill.Width, pill.Height); }
                        canvas.Save(Path.Combine(dir, string.Format(CultureInfo.InvariantCulture, "pill-{0}-wide-{1:000}.png", dark ? "dark" : "light", sc * 100)), ImageFormat.Png);
                        n++;
                    }
                // The fill pill (strip version 4) at 4 rooms on a 1920 px strip at 110%: lots, some, short (no "Done 24h") and little to spare.
                foreach (int room in new int[] { 1300, 860, 500, 420 })
                {
                    int step = -1;
                    using (Bitmap pill = Painter.Pill(Painter.FillCells(sample, cfg, Now, 3, 40, room, 1.1f, ref step, SampleExtras()), p, 1.1f, false))
                    using (Bitmap canvas = new Bitmap(pill.Width + 52, 48, PixelFormat.Format32bppArgb))
                    {
                        canvas.SetResolution(96, 96);
                        using (Graphics g = Graphics.FromImage(canvas)) { g.Clear(bar); g.DrawImage(pill, 26, (canvas.Height - pill.Height) / 2, pill.Width, pill.Height); }
                        canvas.Save(Path.Combine(dir, string.Format(CultureInfo.InvariantCulture, "pill-{0}-fill-{1}.png", dark ? "dark" : "light", room)), ImageFormat.Png);
                        n++;
                    }
                }
                using (Bitmap card = Painter.Card(sample, cfg, p, 1.25f, false, Now, 900, null, "Alerts snoozed until tomorrow 08:00"))
                using (Bitmap canvas = new Bitmap(card.Width + 40, card.Height + 40, PixelFormat.Format32bppArgb))
                {
                    canvas.SetResolution(96, 96);
                    using (Graphics g = Graphics.FromImage(canvas))
                    {
                        using (LinearGradientBrush wall = new LinearGradientBrush(new Rectangle(0, 0, canvas.Width, canvas.Height),
                            dark ? Palette.Hex("#0B1026") : Palette.Hex("#DCE6F5"), dark ? Palette.Hex("#1B2333") : Palette.Hex("#EEF2F7"), 60f))
                            g.FillRectangle(wall, 0, 0, canvas.Width, canvas.Height);
                        g.DrawImage(card, 20, 20, card.Width, card.Height);
                    }
                    canvas.Save(Path.Combine(dir, string.Format("card-{0}-snoozed-125.png", dark ? "dark" : "light")), ImageFormat.Png);
                    n++;
                }
            }
            // The full work-area card as the widget draws it: per monitor and work area (DIP) and scale, with the chart and failures.
            // --work WxH renders only that size (monitor and work area alike); the default is the laptop (1536x960 monitor,
            // 1536x872 work area) and the Dell (2560x1440 monitor, 2560x1352 work area).
            Dictionary<string, int[]> areas = new Dictionary<string, int[]>();
            Size one;
            if (ParseSize(work, out one)) areas[work] = new int[] { one.Width, one.Height, one.Height };
            else { areas["laptop"] = new int[] { 1536, 960, 872 }; areas["dell"] = new int[] { 2560, 1440, 1352 }; }
            Snapshot big = Sample(out cfg);
            AccountHealth lab = new AccountHealth(); lab.Name = "acme-labs"; lab.Remaining = 640; lab.Limit = 5000; lab.ResetUtc = Now.AddMinutes(25); lab.CallsLastHour = 310;
            big.Accounts.Add(lab);
            Dictionary<string, Snapshot> bigKinds = new Dictionary<string, Snapshot>();
            bigKinds["sample"] = big; bigKinds["heavy"] = Heavy(cfg); bigKinds["quiet"] = quiet;
            List<FinishedRun> fails = SampleFailures(), done = SampleCompleted();
            List<string> sizes = new List<string>();
            foreach (KeyValuePair<string, int[]> area in areas)
                foreach (float sc in new float[] { 1f, 1.5f })
                    foreach (bool dark in new bool[] { true, false })
                        foreach (KeyValuePair<string, Snapshot> k in bigKinds)
                        {
                            Palette p = Palette.For(dark);
                            int ww = (int)(area.Value[0] * sc), mh = (int)(area.Value[1] * sc), wh = (int)(area.Value[2] * sc);
                            Painter.CardInfo info = new Painter.CardInfo();
                            using (Bitmap card = Painter.Card(k.Value, cfg, p, sc, false, Now, 0, new List<CardLink>(), "", trend,
                                                              k.Key == "quiet" ? new List<FinishedRun>() : fails, done, Painter.CardBodyWidth(ww, ww, sc), info, Painter.CardBodyHeight(mh, wh, sc)))
                            using (Bitmap canvas = new Bitmap(card.Width + 40, card.Height + 40, PixelFormat.Format32bppArgb))
                            {
                                canvas.SetResolution(96, 96);
                                using (Graphics g = Graphics.FromImage(canvas))
                                {
                                    using (LinearGradientBrush wall = new LinearGradientBrush(new Rectangle(0, 0, canvas.Width, canvas.Height),
                                        dark ? Palette.Hex("#0B1026") : Palette.Hex("#DCE6F5"), dark ? Palette.Hex("#1B2333") : Palette.Hex("#EEF2F7"), 60f))
                                        g.FillRectangle(wall, 0, 0, canvas.Width, canvas.Height);
                                    g.DrawImage(card, 20, 20, card.Width, card.Height);
                                }
                                string name = string.Format(CultureInfo.InvariantCulture, "card-big-{0}-{1}-{2}-{3:000}.png", dark ? "dark" : "light", k.Key, area.Key, sc * 100);
                                canvas.Save(Path.Combine(dir, name), ImageFormat.Png);
                                sizes.Add(string.Format(CultureInfo.InvariantCulture, "{0}: card {1}x{2} px, body {3}x{9} px, {4}, {5} job rows, {6} queue rows, {7} failure rows, {12} completed rows, {8} meters, chart {10} DIP, {11} px clipped",
                                    name, card.Width, card.Height, info.BodyWidth, info.TwoColumns ? "2 columns" : "1 column", info.JobRows, info.QueueRows, info.FailureRows, info.MeterRows, info.BodyHeight, info.TrendHeight, info.Overflow, info.CompletedRows));
                                n++;
                            }
                        }
            // The right-click menu's head and its last block (About, the brand line, Exit), drawn by WinForms itself.
            foreach (bool dark in new bool[] { true, false })
                using (System.Windows.Forms.ContextMenuStrip m = WidgetForm.NewMenu(dark))
                {
                    System.Windows.Forms.ToolStripMenuItem head = new System.Windows.Forms.ToolStripMenuItem("CI Widget"); head.Enabled = false;
                    if (dark) head.ForeColor = Color.White;
                    m.Items.Add(head);
                    m.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                    m.Items.AddRange(WidgetForm.AboutItems(dark, null));
                    if (dark) foreach (System.Windows.Forms.ToolStripItem it in m.Items) if (it is System.Windows.Forms.ToolStripSeparator) it.ForeColor = Palette.Hex("#3A3A55");
                    m.PerformLayout();
                    Size sz = m.GetPreferredSize(Size.Empty);
                    m.Size = sz;
                    using (Bitmap bmp = new Bitmap(sz.Width, sz.Height))
                    {
                        m.DrawToBitmap(bmp, new Rectangle(0, 0, sz.Width, sz.Height));
                        string name = string.Format("menu-{0}-about.png", dark ? "dark" : "light");
                        bmp.Save(Path.Combine(dir, name), ImageFormat.Png);
                        sizes.Add(string.Format(CultureInfo.InvariantCulture, "{0}: menu {1}x{2} px", name, sz.Width, sz.Height));
                        n++;
                    }
                }
            File.WriteAllText(Path.Combine(dir, "render.txt"), n.ToString(CultureInfo.InvariantCulture) + " images\r\n" + string.Join("\r\n", sizes.ToArray()) + "\r\n");
            return 0;
        }

        // ------------------------------------------------------------------ live probe: 1 real round, written as JSON
        public static int Probe(string outFile)
        {
            Config cfg = Config.Load();
            Collector col = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)new GitHubFetcher(a); });
            DateTime now = DateTime.UtcNow;
            Snapshot s = col.Round(now);
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["taken_utc"] = T(now);
            root["config_error"] = cfg.Error;
            root["repos_watched"] = s.ReposWatched;
            root["running"] = s.RunningCount;
            root["queued"] = s.QueuedCount;
            root["note"] = s.Note;
            List<object> acc = new List<object>();
            foreach (AccountHealth a in s.Accounts) acc.Add(D("name", a.Name, "error", a.Error, "remaining", a.Remaining, "limit", a.Limit, "calls_last_hour", a.CallsLastHour));
            root["accounts"] = acc.ToArray();
            List<object> ms = new List<object>();
            foreach (MachineView m in s.Machines)
            {
                List<object> jobs = new List<object>();
                foreach (JobRow j in m.Jobs) jobs.Add(D("repo", j.Repo, "workflow", j.Workflow, "job", j.Job, "step", Model.StepText(j), "elapsed", Model.Elapsed(now - j.StartedUtc), "url", j.Url));
                ms.Add(D("name", m.Name, "code", m.Code, "state", m.State.ToString(), "runners_online", m.RunnersOnline, "runners_total", m.RunnersTotal, "busy", m.RunnersBusy, "queued", m.Queued, "summary", m.Summary(now), "jobs", jobs.ToArray()));
            }
            root["machines"] = ms.ToArray();
            List<object> qs = new List<object>();
            foreach (QueueRow q in s.Queues) qs.Add(D("repo", q.Repo, "count", q.Count, "oldest", q.OldestUtc == DateTime.MinValue ? "" : Model.Elapsed(now - q.OldestUtc)));
            root["queues"] = qs.ToArray();
            int waiting = 0; foreach (JobRow j in s.Jobs) if (!j.Running) waiting++;
            root["jobs_waiting_for_runner"] = waiting;
            try { File.WriteAllText(outFile, Json.Write(root), new UTF8Encoding(false)); } catch { return 2; }
            return s.FirstError.Length == 0 ? 0 : 5;
        }
    }
}
