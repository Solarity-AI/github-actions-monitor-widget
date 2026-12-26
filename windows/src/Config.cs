// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for Windows - JSON helpers, the config file (what to watch) and the saved settings (how to show it).
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace CiWidget
{
    public static class Json
    {
        public static object Parse(string text)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            js.RecursionLimit = 64;
            return js.DeserializeObject(text);
        }

        public static string Write(object o)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            return js.Serialize(o);
        }

        public static object Get(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v : null;
        }

        public static string Str(Dictionary<string, object> d, string k)
        {
            object v = Get(d, k);
            if (v == null) return "";
            if (v is string) return (string)v;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static int Int(Dictionary<string, object> d, string k)
        {
            object v = Get(d, k);
            // Read like the GNOME and macOS ports (TC-282): true is 0, a decimal or a numeric string rounds half away from
            // zero, and a value too big for an int is clamped instead of read as 0.
            if (v == null || v is bool) return 0;
            double n;
            string s = v as string;
            if (s != null)
            {
                s = s.Trim();
                if (s.Length == 0 || !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return 0;
            }
            else
            {
                try { n = Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return 0; }
            }
            if (double.IsNaN(n) || double.IsInfinity(n)) return 0;
            n = Math.Round(Math.Max(-1e15, Math.Min(1e15, n)), MidpointRounding.AwayFromZero);
            return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, n));
        }

        public static long Long(Dictionary<string, object> d, string k)
        {
            object v = Get(d, k);
            if (v == null) return 0;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        public static bool Bool(Dictionary<string, object> d, string k, bool dflt)
        {
            object v = Get(d, k);
            return v is bool ? (bool)v : dflt;
        }

        public static List<string> Strings(Dictionary<string, object> d, string k)
        {
            List<string> l = new List<string>();
            object[] a = Get(d, k) as object[];
            if (a != null) foreach (object o in a) if (o is string && ((string)o).Trim().Length > 0) l.Add(((string)o).Trim());
            string one = Get(d, k) as string;
            if (one != null && one.Trim().Length > 0) l.Add(one.Trim());
            return l;
        }
    }

    // 1 GitHub identity and what to watch with it. The token is read at run time, never stored.
    public sealed class AccountConfig
    {
        public string Name = "";        // shown in the card
        public string GhUser = "";      // gh account whose token to use ("" = gh's active account)
        public string TokenEnv = "";    // or an environment variable that holds a token
        public string Api = "https://api.github.com";
        public List<string> Orgs = new List<string>();        // every non-archived repo of these orgs
        public List<string> Users = new List<string>();       // every non-archived repo these users own
        public List<string> Repos = new List<string>();       // single repos, "owner/name"
        public List<string> RunnerOrgs = new List<string>();  // org runner lists (needs admin:org) to tell idle from offline
        public List<string> RunnerRepos = new List<string>(); // repo runner lists (needs repo admin)
        public bool Auto;               // no orgs, users or repos: the token's own repos pushed in the last 30 days

        public bool SameLogin(AccountConfig o) { return Api == o.Api && GhUser == o.GhUser && TokenEnv == o.TokenEnv; }

        public bool Same(AccountConfig o)
        {
            return SameLogin(o) && Name == o.Name && Auto == o.Auto && Orgs.SequenceEqual(o.Orgs) && Users.SequenceEqual(o.Users)
                && Repos.SequenceEqual(o.Repos) && RunnerOrgs.SequenceEqual(o.RunnerOrgs) && RunnerRepos.SequenceEqual(o.RunnerRepos);
        }
    }

    public sealed class Config
    {
        public List<AccountConfig> Accounts = new List<AccountConfig>();
        public List<MachineRule> Machines = new List<MachineRule>();
        public List<string> Exclude = new List<string>();      // repo patterns to skip, "owner/name" globs
        public int PollSeconds = 30;
        public int MaxCallsPerHour = 900;                      // per account, out of GitHub's 5,000
        public int QueueWarnMinutes = 10, QueueCritMinutes = 30;
        public string Error = "";                              // why the file could not be read ("" = fine)

        public static string Dir
        {
            get
            {
                string over = Environment.GetEnvironmentVariable("CIWIDGET_HOME");
                if (!string.IsNullOrEmpty(over)) return over;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ci-widget");
            }
        }
        public static string FilePath { get { return Path.Combine(Dir, "config.json"); } }

        public const string Example =
"{\r\n" +
"  \"accounts\": [\r\n" +
"    {\r\n" +
"      \"name\": \"work\",\r\n" +
"      \"gh_user\": \"\",\r\n" +
"      \"orgs\": [],\r\n" +
"      \"repos\": [],\r\n" +
"      \"runner_orgs\": []\r\n" +
"    }\r\n" +
"  ],\r\n" +
"  \"machines\": [\r\n" +
"    { \"name\": \"Build box\", \"code\": \"BB\", \"runners\": [\"build-box-*\"] }\r\n" +
"  ],\r\n" +
"  \"exclude_repos\": [],\r\n" +
"  \"poll_seconds\": 30,\r\n" +
"  \"max_calls_per_hour\": 900\r\n" +
"}\r\n";

        // The default without a file: gh's active account, its repos pushed in the last 30 days.
        public static Config Default()
        {
            Config c = new Config();
            AccountConfig a = new AccountConfig(); a.Name = "GitHub"; a.Auto = true;
            c.Accounts.Add(a);
            return c;
        }

        public static Config Load() { return Load(null); }

        // Reads config.json. A file that can't be read or parsed (saved half-way, locked by the editor) keeps lastGood,
        // with the reason in Error, so the widget never falls back to the default account in the middle of an edit.
        public static Config Load(Config lastGood)
        {
            try
            {
                Config c = File.Exists(FilePath) ? Parse(File.ReadAllText(FilePath, Encoding.UTF8)) : Default();
                if (File.Exists(FleetPath)) c.ApplyFleet(File.ReadAllText(FleetPath, Encoding.UTF8));
                return c;
            }
            catch (Exception ex) { return Failed(lastGood, ex); }
        }

        // The Machines widget owns this file. Read it in place on each reload, never copy names into CI's config.
        public static string FleetPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                      ".local", "state", "machines-widget", "config.json"); }
        }

        public void ApplyFleet(string text)
        {
            Dictionary<string, object> root = Json.Parse(text) as Dictionary<string, object>;
            object[] machines = Json.Get(root, "machines") as object[];
            if (machines == null || machines.Length == 0) throw new FormatException("Invalid Machines widget configuration");
            List<MachineRule> fleet = new List<MachineRule>();
            foreach (object o in machines)
            {
                Dictionary<string, object> d = o as Dictionary<string, object>;
                MachineRule m = new MachineRule();
                m.Name = Json.Str(d, "name").Trim();
                if (m.Name.Length == 0) throw new FormatException("Missing fleet machine name");
                m.Code = Model.FirstChars(Json.Str(d, "code").Trim(), 3);
                m.Former = Json.Strings(d, "former");
                m.Aliases.AddRange(m.Former);
                foreach (string key in new string[] { "ssh", "seat" })
                {
                    string alias = Json.Str(d, key).Trim();
                    if (alias.Length > 0) m.Aliases.Add(alias);
                }
                m.Prefixes = Json.Strings(d, "runners");
                m.Mac = MachineIndex.MacOS(Json.Str(d, "os"));
                fleet.Add(m);
            }
            // Old rules supply only routing hints, never a second display name or an obsolete pill code.
            foreach (MachineRule old in Machines)
            {
                MachineRule host = fleet.Find(delegate(MachineRule r) { return r.MatchesHost(old.Name); });
                if (host != null) host.Patterns.AddRange(old.Patterns);
            }
            Machines = fleet;

            AccountConfig account = Accounts.Find(delegate(AccountConfig a) {
                return string.Equals(a.Api, "https://api.github.com", StringComparison.OrdinalIgnoreCase);
            });
            if (account == null) return;
            foreach (string path in Json.Strings(root, "runnerSources"))
            {
                if (!Regex.IsMatch(path, @"^(orgs/[\w-]+|repos/[\w-]+/[\w.-]+)$") || path.EndsWith("/.") || path.EndsWith("/..")) continue;
                bool org = path.StartsWith("orgs/", StringComparison.Ordinal);
                string scope = path.Substring(path.IndexOf('/') + 1);
                List<string> list = org ? account.RunnerOrgs : account.RunnerRepos;
                if (!list.Exists(delegate(string x) { return string.Equals(x, scope, StringComparison.OrdinalIgnoreCase); })) list.Add(scope);
            }
        }

        public static Config FromText(string text, Config lastGood)
        {
            try { return Parse(text); }
            catch (Exception ex) { return Failed(lastGood, ex); }
        }

        static Config Failed(Config lastGood, Exception ex)
        {
            Config c = lastGood ?? Default();
            c.Error = "config.json: " + ex.Message + (lastGood != null ? " (still using the last good config)" : "");
            return c;
        }

        public static Config Parse(string text)
        {
            Config c = new Config();
            Dictionary<string, object> root = Json.Parse(text) as Dictionary<string, object>;
            if (root == null) throw new FormatException("the file is not a JSON object");
            object[] accounts = Json.Get(root, "accounts") as object[];
            if (accounts != null)
                foreach (object o in accounts)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    AccountConfig a = new AccountConfig();
                    a.GhUser = Json.Str(d, "gh_user");
                    a.TokenEnv = Json.Str(d, "token_env");
                    a.Name = Json.Str(d, "name");
                    if (a.Name.Length == 0) a.Name = a.GhUser.Length > 0 ? a.GhUser : "GitHub";
                    string api = Json.Str(d, "api"); if (api.Length > 0) a.Api = api.TrimEnd('/');
                    a.Orgs = Json.Strings(d, "orgs");
                    a.Users = Json.Strings(d, "users");
                    a.Repos = Json.Strings(d, "repos");
                    a.RunnerOrgs = Json.Strings(d, "runner_orgs");
                    a.RunnerRepos = Json.Strings(d, "runner_repos");
                    a.Auto = a.Orgs.Count == 0 && a.Users.Count == 0 && a.Repos.Count == 0;
                    c.Accounts.Add(a);
                }
            if (c.Accounts.Count == 0) c.Accounts = Default().Accounts;
            object[] machines = Json.Get(root, "machines") as object[];
            if (machines != null)
                foreach (object o in machines)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    MachineRule r = new MachineRule();
                    r.Name = Json.Str(d, "name");
                    r.Code = Json.Str(d, "code");
                    r.Code = Model.FirstChars(r.Code, 3);   // whole characters: an emoji is 2 UTF-16 units
                    r.Patterns = Json.Strings(d, "runners");
                    if (r.Name.Length > 0) c.Machines.Add(r);
                }
            c.Exclude = Json.Strings(root, "exclude_repos");
            int n = Json.Int(root, "poll_seconds"); if (n > 0) c.PollSeconds = Math.Max(10, Math.Min(600, n));
            n = Json.Int(root, "max_calls_per_hour"); if (n > 0) c.MaxCallsPerHour = Math.Max(60, Math.Min(4500, n));
            n = Json.Int(root, "queue_warn_minutes"); if (n > 0) c.QueueWarnMinutes = n;
            n = Json.Int(root, "queue_crit_minutes"); if (n > 0) c.QueueCritMinutes = n;
            c.QueueCritMinutes = Math.Max(c.QueueCritMinutes, c.QueueWarnMinutes);   // critical never under the warning
            return c;
        }

        public bool Excluded(string repo)
        {
            foreach (string p in Exclude) if (Model.Glob(p, repo)) return true;
            return false;
        }

        // Writes poll_seconds into the config text, keeping everything else as the user wrote it.
        public static string WithPollSeconds(string text, int sec)
        {
            string val = sec.ToString(CultureInfo.InvariantCulture);
            // Any JSON scalar: a menu pick replaces 1e2, 45.5, "45" or null too, never adds a second key (TC-283).
            Regex has = new Regex("(\"poll_seconds\"\\s*:\\s*)(\"(?:[^\"\\\\]|\\\\.)*\"|[-+.0-9eE]+|true|false|null)");
            if (has.IsMatch(text)) return has.Replace(text, "${1}" + val, 1);
            int brace = text.IndexOf('{');
            if (brace < 0) return Example.Replace("\"poll_seconds\": 30", "\"poll_seconds\": " + val);
            bool empty = text.Substring(brace + 1).TrimStart().StartsWith("}");
            return text.Substring(0, brace + 1) + "\r\n  \"poll_seconds\": " + val + (empty ? "" : ",") + text.Substring(brace + 1);
        }

        // The menu's "Refresh every": saves into config.json (created from the example when missing). False = not saved.
        public static bool SavePollSeconds(int sec)
        {
            try
            {
                string text = File.Exists(FilePath) ? File.ReadAllText(FilePath, Encoding.UTF8) : Example;
                WriteAtomic(FilePath, WithPollSeconds(text, sec));
                return true;
            }
            catch { return false; }
        }

        // Writes a temporary file beside path, then swaps it in, so a crash or a reader mid-write never sees half a file.
        public static void WriteAtomic(string path, string text)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        // Writes the example next to the widget the first time, so "Edit config" opens something to fill in.
        public static void EnsureExample()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string ex = Path.Combine(Dir, "config.example.json");
                if (!File.Exists(ex)) File.WriteAllText(ex, Example, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    // How the widget looks and where it sits: settings.ini beside the config.
    public sealed class Settings
    {
        public int OffsetFromRight = -1;   // DIP from the bar's right edge; -1 = automatic
        public string ViewSearch = "", ViewMachine = "", ViewStatus = "", ViewGroup = "machine";
        public string ViewSort = "elapsed";
        public bool Compact;                        // the pill shows only the running and queued totals
        public bool AllTaskbars = true;             // a pill on every taskbar (a 2nd monitor's too), not only the main one
        public bool Alerts = true;                  // Windows notifications for a long queue and failed runs
        public List<int> AlertQueue = new List<int>(new int[] { 30, 60 });   // queue wait thresholds, minutes
        public bool AlertFailed = true;
        public DateTime SnoozeUntilUtc = DateTime.MinValue;   // alerts wait until then; MinValue = not snoozed

        public static readonly int[] QueueChoices = { 15, 30, 60, 120 };

        static string FilePath { get { return Path.Combine(Config.Dir, "settings.ini"); } }

        public static Settings Load()
        {
            try { if (File.Exists(FilePath)) return Parse(File.ReadAllLines(FilePath)); } catch { }
            return new Settings();
        }

        internal static Settings Parse(IEnumerable<string> lines)
        {
            Settings s = new Settings();
            foreach (string line in lines)
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                int n;
                if (k == "offset" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) s.OffsetFromRight = n;
                else if (k == "view.search") s.ViewSearch = v;
                else if (k == "view.machine") s.ViewMachine = v;
                else if (k == "view.status") s.ViewStatus = v;
                else if (k == "view.group" && (v == "machine" || v == "repo" || v == "none")) s.ViewGroup = v;
                else if (k == "view.sort") s.ViewSort = v;
                else if (k == "compact") s.Compact = v == "1";
                else if (k == "all_taskbars") s.AllTaskbars = v != "0";
                else if (k == "alerts") s.Alerts = v != "0";
                else if (k == "alert_failed") s.AlertFailed = v != "0";
                else if (k == "alert_queue")
                {
                    // Only the menu's choices count: a hand-edited value never makes an alert nobody can turn off.
                    List<int> at = new List<int>();
                    foreach (string part in v.Split(','))
                        if (int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && Array.IndexOf(QueueChoices, n) >= 0 && !at.Contains(n)) at.Add(n);
                    at.Sort();
                    s.AlertQueue = at;
                }
                else if (k == "snooze_until")
                {
                    DateTime u;
                    // A snooze never lasts past the longest choice (tomorrow morning): a later time is damage and is dropped.
                    if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out u) && u <= DateTime.UtcNow.AddDays(2)) s.SnoozeUntilUtc = u;
                }
            }
            return s;
        }

        public bool Snoozed(DateTime nowUtc) { return SnoozeUntilUtc > nowUtc; }

        public void Save()
        {
            try
            {
                Config.WriteAtomic(FilePath, Text());
            }
            catch { }
        }

        internal string Text()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("offset=").Append(OffsetFromRight.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("view.search=").Append(OneLine(ViewSearch)).Append("\r\n");
            sb.Append("view.machine=").Append(OneLine(ViewMachine)).Append("\r\n");
            sb.Append("view.status=").Append(OneLine(ViewStatus)).Append("\r\n");
            sb.Append("view.group=").Append(ViewGroup).Append("\r\n");
            sb.Append("view.sort=").Append(OneLine(ViewSort)).Append("\r\n");
            sb.Append("compact=").Append(Compact ? "1" : "0").Append("\r\n");
            sb.Append("all_taskbars=").Append(AllTaskbars ? "1" : "0").Append("\r\n");
            sb.Append("alerts=").Append(Alerts ? "1" : "0").Append("\r\n");
            List<string> at = new List<string>();
            foreach (int m in AlertQueue) at.Add(m.ToString(CultureInfo.InvariantCulture));
            sb.Append("alert_queue=").Append(string.Join(",", at.ToArray())).Append("\r\n");
            sb.Append("alert_failed=").Append(AlertFailed ? "1" : "0").Append("\r\n");
            sb.Append("snooze_until=").Append(SnoozeUntilUtc == DateTime.MinValue ? "" : SnoozeUntilUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Append("\r\n");
            return sb.ToString();
        }

        static string OneLine(string s) { return (s ?? "").Replace("\r", " ").Replace("\n", " "); }
    }
}
