// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CiWidget
{
    // Only a configured host, the cloud, waiting-for-runner, or the unknown bucket can leave this resolver.
    // Registrations and jobs share the same rule. A job's registration wins over its runs-on labels.
    internal sealed class MachineIndex
    {
        readonly List<MachineRule> rules;
        readonly Dictionary<RunnerInfo, string> hosts = new Dictionary<RunnerInfo, string>();

        public MachineIndex(List<MachineRule> rules) { this.rules = rules; }

        public static bool MacOS(string os)
        {
            return Regex.IsMatch(os.Trim(), @"^(mac|macos|mac os|osx|darwin)(\b|$)", RegexOptions.IgnoreCase);
        }

        static string Combine(string current, string candidate)
        {
            return current == null || current == candidate ? candidate : Model.OtherName;
        }

        string Unique(Predicate<MachineRule> match)
        {
            string result = null;
            foreach (MachineRule r in rules) if (match(r)) result = Combine(result, r.Name);
            return result;
        }

        string Identify(string name, string host, HashSet<string> labels)
        {
            if (Model.IsCloudRunner(name)) return Model.CloudName;
            string result = Unique(r => r.MatchesHost(host));
            if (result != null) return result;
            result = Unique(r => {
                foreach (string label in labels)
                    if (r.MatchesHost(Regex.Replace(label, @"^(machine|host)[:=]", "", RegexOptions.IgnoreCase))) return true;
                return false;
            });
            if (result != null) return result;
            if (!string.IsNullOrEmpty(name))
            {
                result = Unique(r => r.MatchesPrefix(name));
                if (result != null) return result;
                result = Unique(r => r.Patterns.Exists(p => Model.Glob(p, name)));
                if (result != null) return result;
            }
            // A Mac-only registration is unambiguous in a fleet with exactly 1 Mac.
            // Linux containers can run on any host, so Linux is never a host identity.
            if (labels.Contains("self-hosted") && (labels.Contains("macOS") || labels.Contains("darwin"))) return Unique(r => r.Mac);
            if (Model.IsCloudLabels(labels)) return Model.CloudName;
            return null;
        }

        public string Register(RunnerInfo runner)
        {
            string host = Identify(runner.Name, runner.Host, runner.Labels) ?? Model.OtherName;
            hosts.Add(runner, host);
            return host;
        }

        public string Resolve(JobRow job)
        {
            string registered = null, byId = null;
            HashSet<string> labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string label in job.Labels.Split(',')) if (label.Trim().Length > 0) labels.Add(label.Trim());
            foreach (KeyValuePair<RunnerInfo, string> entry in hosts)
            {
                RunnerInfo r = entry.Key;
                if (!r.AppliesTo(job.Repo)) continue;
                if (job.RunnerId > 0 && r.Id == job.RunnerId && (job.Runner.Length == 0 ||
                    string.Equals(job.Runner, r.Name, StringComparison.OrdinalIgnoreCase))) byId = Combine(byId, entry.Value);
                if (job.Runner.Length > 0 && string.Equals(job.Runner, r.Name, StringComparison.OrdinalIgnoreCase))
                    registered = Combine(registered, entry.Value);
            }
            if (byId != null && byId != Model.OtherName) return byId;
            if (registered != null && registered != Model.OtherName) return registered;
            bool assigned = job.Runner.Length > 0 || job.RunnerId > 0;
            string host = Identify(job.Runner, job.RegisteredHost, labels);
            if (host != null && (assigned || host != Model.OtherName)) return host;
            if (assigned) return Model.OtherName;
            // A job with no runner assigned yet (queued or starting): assign to 1 host only when every matching
            // registration agrees on that host; otherwise it waits for a runner, never counted as Unknown machine.
            if (labels.Count > 0)
            {
                string target = null;
                foreach (KeyValuePair<RunnerInfo, string> entry in hosts)
                {
                    RunnerInfo r = entry.Key;
                    if (!r.AppliesTo(job.Repo)) continue;
                    if (labels.IsSubsetOf(r.Labels)) target = Combine(target, entry.Value);
                }
                if (target != null && target != Model.OtherName) return target;
            }
            return Model.WaitingName;
        }
    }
}
