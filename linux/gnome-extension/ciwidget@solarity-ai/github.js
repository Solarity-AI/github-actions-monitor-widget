// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget - reading GitHub for the GNOME port: the token from gh (or an environment variable), GET requests through
// curl with an ETag cache, the API budget, and the collector that turns repos, runs and jobs into a snapshot.
// Mirrors windows/src/GitHub.cs. Everything here is asynchronous: GNOME Shell never waits on the network or on gh.
// The token goes to curl on stdin (never on its command line) and only to api.github.com (or the configured api).
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import {isObj, str, int, bool, applyFleet, configFromText, defaultConfig, withPollSeconds, EXAMPLE, excluded, fromRun, fromJobs, time, count, sortQueues, buildMachines, emptySnapshot, WAITING_NAME, OTHER_NAME} from './model.js';

// ---------------------------------------------------------------- files
export function configDir() {
    const over = GLib.getenv('CIWIDGET_HOME');
    return over ? over : GLib.build_filenamev([GLib.get_home_dir(), '.ci-widget']);
}
export const configPath = () => GLib.build_filenamev([configDir(), 'config.json']);

function readText(path) {
    const [ok, bytes] = GLib.file_get_contents(path);
    return ok ? new TextDecoder().decode(bytes) : '';
}

// The config file's text, or null when there is none (throws when it can't be read). A small local file: reading it
// is fast enough for the shell.
export function readConfigText() {
    if (!GLib.file_test(configPath(), GLib.FileTest.EXISTS)) return null;
    return readText(configPath());
}

// A file that can't be read or parsed keeps lastGood, with the reason in error (like Config.Load).
export function loadConfig(lastGood = null, home = GLib.get_home_dir()) {
    try {
        const text = readConfigText();
        const cfg = text === null ? defaultConfig() : configFromText(text, lastGood);
        const path = GLib.build_filenamev([home, '.local', 'state', 'machines-widget', 'config.json']);
        if (cfg.error || !GLib.file_test(path, GLib.FileTest.EXISTS)) return cfg;
        return applyFleet(cfg, JSON.parse(readText(path)));
    } catch (e) {
        const c = lastGood ? {...lastGood} : defaultConfig();
        c.error = `config.json: ${e.message || e}${lastGood ? ' (still using the last good config)' : ''}`;
        return c;
    }
}

// The menu's "Refresh every": saves into config.json (created from the example when missing). False = not saved.
export function savePollSeconds(sec) {
    try {
        GLib.mkdir_with_parents(configDir(), 0o755);
        const text = readConfigText();
        GLib.file_set_contents(configPath(), withPollSeconds(text === null ? EXAMPLE : text, sec));
        return true;
    } catch {
        return false;
    }
}

// "Edit config" opens config.json, written from the example the first time.
export function ensureConfig() {
    GLib.mkdir_with_parents(configDir(), 0o755);
    if (!GLib.file_test(configPath(), GLib.FileTest.EXISTS)) GLib.file_set_contents(configPath(), EXAMPLE);
    return configPath();
}

// ---------------------------------------------------------------- helpers: programs and processes
// GNOME Shell starts with a short PATH: after the user's PATH, try Homebrew's folder (when HOMEBREW_PREFIX is set),
// then the system folders and ~/.local/bin.
export function searchDirs(env = n => GLib.getenv(n), home = GLib.get_home_dir()) {
    const dirs = [];
    const brew = (env('HOMEBREW_PREFIX') || '').replace(/\/+$/, '');
    if (brew) dirs.push(`${brew}/bin`);
    dirs.push('/usr/local/bin', '/usr/bin', `${home}/.local/bin`);
    return dirs;
}

export function findProgram(name, test = p => GLib.file_test(p, GLib.FileTest.IS_EXECUTABLE), env = n => GLib.getenv(n),
    inPath = n => GLib.find_program_in_path(n)) {
    const found = inPath(name);
    if (found) return found;
    for (const d of searchDirs(env)) {
        const p = `${d}/${name}`;
        if (test(p)) return p;
    }
    return null;
}

// Runs argv with stdin text; resolves {code, stdout, stderr}, code -1 when it could not start or ran past ms.
export function runCommand(argv, stdin, ms, cancellable = null) {
    return new Promise(resolve => {
        let proc;
        try {
            proc = Gio.Subprocess.new(argv, Gio.SubprocessFlags.STDIN_PIPE | Gio.SubprocessFlags.STDOUT_PIPE | Gio.SubprocessFlags.STDERR_PIPE);
        } catch (e) {
            resolve({code: -1, stdout: '', stderr: String(e.message || e)});
            return;
        }
        let timedOut = false;
        const timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, ms, () => {
            timedOut = true;
            proc.force_exit();
            return GLib.SOURCE_REMOVE;
        });
        proc.communicate_utf8_async(stdin, cancellable, (p, res) => {
            GLib.source_remove(timer);
            try {
                const [, out, err] = p.communicate_utf8_finish(res);
                resolve({code: timedOut ? -1 : p.get_exit_status(), stdout: out || '', stderr: err || ''});
            } catch (e) {
                try {
                    p.force_exit();
                } catch {}
                resolve({code: -1, stdout: '', stderr: String(e.message || e)});
            }
        });
    });
}

// ---------------------------------------------------------------- tokens
export function tokenHost(api) {
    const m = /^https?:\/\/([^/:]+)/i.exec(api || '');
    if (!m || m[1] === 'api.github.com') return 'github.com';
    return m[1].startsWith('api.') ? m[1].substring(4) : m[1];
}

// {token} or {why}; run(argv) resolves {code, stdout} (injectable for the tests).
export const readToken = async (acct, run = argv => runCommand(argv, null, 10000), env = n => GLib.getenv(n), gh = () => findProgram('gh')) => {
    if (acct.tokenEnv) {
        const v = env(acct.tokenEnv);
        if (v && v.trim()) return {token: v.trim()};
        return {why: `environment variable ${acct.tokenEnv} is empty`};
    }
    const exe = gh();
    if (!exe) return {why: 'GitHub CLI (gh) not found: install it and run gh auth login'};
    const argv = [exe, 'auth', 'token', '-h', tokenHost(acct.api)];
    if (acct.ghUser) argv.push('-u', acct.ghUser);
    const r = await run(argv);
    const t = (r.stdout || '').trim();
    if (r.code === 0 && t.length > 0 && t.indexOf(' ') < 0) return {token: t};
    return {why: acct.ghUser ? `gh is not signed in as ${acct.ghUser}` : 'gh is not signed in: run gh auth login'};
};

// ---------------------------------------------------------------- HTTP through curl
// Headers go on stdin (-H @-), so the token never shows in the process list; curl follows no redirects.
export function curlArgs(curl, url) {
    return [curl, '-sS', '--compressed', '--proto', '=https', '--connect-timeout', '10', '--max-time', '20', '-D', '-', '-H', '@-', url];
}

export function headerLines(token, etag) {
    const h = ['Accept: application/vnd.github+json', 'X-GitHub-Api-Version: 2022-11-28', 'User-Agent: ci-widget'];
    if (token) h.push(`Authorization: Bearer ${token}`);
    if (etag) h.push(`If-None-Match: ${etag}`);
    return `${h.join('\n')}\n`;
}

// curl -D - output: the header block(s), a blank line, the body. A proxy's "200 Connection established" block and
// interim 1xx blocks come first: the last HTTP block is the answer. Header names are matched case-insensitively.
export function parseCurlOutput(text) {
    let rest = text;
    let status = 0, headers = {};
    for (;;) {
        const m = /^HTTP\/[\d.]+ (\d{3})[^\n]*\n/.exec(rest);
        if (!m) break;
        const end = rest.search(/\r?\n\r?\n/);
        const block = end >= 0 ? rest.substring(0, end) : rest;
        rest = end >= 0 ? rest.substring(end).replace(/^\r?\n\r?\n/, '') : '';
        status = parseInt(m[1], 10);
        headers = {};
        for (const line of block.split(/\r?\n/).slice(1)) {
            const i = line.indexOf(':');
            if (i > 0) headers[line.substring(0, i).trim().toLowerCase()] = line.substring(i + 1).trim();
        }
        if (!/^HTTP\//.test(rest)) break;
    }
    return {status, headers, body: rest};
}

export function newFetch() {
    return {status: 0, body: null, fromCache: false, remaining: -1, limit: -1, resetUtc: 0, error: ''};
}
export const fetchOk = f => f.status === 200 && f.body !== null && f.body !== undefined;
export const fetchWhy = f => (f.status === 0 ? (f.error || 'no answer') : `${f.status}${f.error ? ` ${f.error}` : ''}`);

function readRate(h, f) {
    const n = k => (/^\d+$/.test(h[k] || '') ? parseInt(h[k], 10) : -1);
    if (n('x-ratelimit-remaining') >= 0) f.remaining = n('x-ratelimit-remaining');
    if (n('x-ratelimit-limit') >= 0) f.limit = n('x-ratelimit-limit');
    if (n('x-ratelimit-reset') >= 0) f.resetUtc = n('x-ratelimit-reset') * 1000;
}

// 1 account's client: keeps the last body and ETag per URL, so an unchanged answer costs no rate limit.
export class CurlFetcher {
    constructor(acct, run = runCommand) {
        this.acct = acct;
        this.run = run;
        this.cache = new Map();
        this.token = null;
        this.tokenUtc = 0;
        this.cancellable = new Gio.Cancellable();
    }

    async prepare() {
        this.curl = this.curl || findProgram('curl');
        if (!this.curl) return 'curl not found: install it (for example sudo apt install curl)';
        if (this.token && Date.now() - this.tokenUtc < 30 * 60000) return '';
        const r = await readToken(this.acct, argv => this.run(argv, null, 10000, this.cancellable));
        if (!r.token) {
            this.token = null;
            return r.why;
        }
        this.token = r.token;
        this.tokenUtc = Date.now();
        return '';
    }

    async get(path) {
        const f = newFetch();
        if (this.cancellable.is_cancelled()) {
            f.error = 'cancelled';
            return f;
        }
        const url = this.acct.api + path;
        const c = this.cache.get(url);
        const r = await this.run(curlArgs(this.curl, url), headerLines(this.token, c && c.etag), 25000, this.cancellable);
        if (r.code !== 0) {
            f.error = (r.stderr || '').trim().split('\n').pop() || 'no answer';
            return f;
        }
        const resp = parseCurlOutput(r.stdout);
        f.status = resp.status;
        readRate(resp.headers, f);
        if (f.status === 304 && c) {
            f.body = c.body;
            f.fromCache = true;
            f.status = 200;
            return f;
        }
        if (f.status === 200) {
            try {
                f.body = JSON.parse(resp.body);
            } catch {
                f.error = 'unreadable answer';   // fetchOk stays false: never read as "nothing running"
                return f;
            }
            if (resp.headers.etag) this.cache.set(url, {etag: resp.headers.etag, body: f.body});
            if (this.cache.size > 4000) this.cache.clear();
        } else {
            try {
                f.error = str(JSON.parse(resp.body), 'message');
            } catch {}
            if (f.status === 401) this.tokenUtc = 0;
        }
        return f;
    }

    cancel() {
        this.cancellable.cancel();
    }
}

// ---------------------------------------------------------------- budget
// Counts the calls that cost rate limit (not 304s) over the last hour, and decides how hard to poll.
export class Budget {
    constructor() {
        this.calls = [];
        this.remaining = -1;
        this.limit = -1;
        this.resetUtc = 0;
        this.clock = null;   // the real time of each call; without it a call counts from the start of its round
    }

    record(f, now) {
        if (f.status !== 0 && !f.fromCache) this.calls.push(this.clock?.() ?? now);
        if (f.remaining >= 0) {
            this.remaining = f.remaining;
            this.limit = f.limit;
            this.resetUtc = f.resetUtc;
        }
    }

    lastHour(now) {
        while (this.calls.length > 0 && Math.abs(now - this.calls[0]) >= 3600e3) this.calls.shift();   // far ahead: the clock was set back
        return this.calls.length;
    }

    // 0 normal, 1 slowed (few calls left or over the hourly cap), 2 paused until the reset.
    level(now, maxPerHour) {
        if (this.remaining >= 0 && this.remaining < 200 && this.resetUtc > now) return 2;
        if (this.remaining >= 0 && this.remaining < 1000) return 1;
        if (this.lastHour(now) >= maxPerHour) return 1;
        return 0;
    }

    // No call is left in the hourly cap. An answer may cost a call, so none is asked for.
    spent(now, maxPerHour) {
        return this.lastHour(this.clock?.() ?? now) >= maxPerHour;
    }

    // Seconds the hourly cap asks for before a round that costs this many calls. 0 while over half of the cap is left:
    // then the calls left are spread until the oldest ones are 1 hour old. Too few left: wait until enough are that old.
    capWaitSec(now, maxPerHour, cost) {
        const used = this.lastHour(now), left = maxPerHour - used;
        if (cost <= 0 && left > 0) return 0;
        const need = Math.min(maxPerHour, Math.max(1, Math.ceil(cost)));
        const freeIn = i => (this.calls[i] + 3600e3 - now) / 1000;
        if (left < need) return Math.ceil(freeIn(need - left - 1));
        return used * 2 < maxPerHour ? 0 : Math.ceil(freeIn(0) * need / left);
    }
}

// ---------------------------------------------------------------- collector
const MAX_RUN_PAGES = 3, MAX_JOB_PAGES = 5, MAX_RUNNER_PAGES = 3, MAX_DISCOVER_PER_ROUND = 5;
const runId = run => {
    const m = /\/(\d+)$/.exec(run.url || '');
    return m ? m[1] : '0';
};

// Thrown by get when the hourly cap is spent, or after a refused token (each further call is refused too): the round stops there and keeps what it has read.
const ROUND_STOP = new Error('round stopped');
const sameLogin = (a, b) => a.api === b.api && a.ghUser === b.ghUser && a.tokenEnv === b.tokenEnv;

// 1 per account: which repos to watch, and their running and queued work.
export class AccountCollector {
    constructor(cfg, fetcher, budget = new Budget()) {
        this.cfg = cfg;
        this.http = fetcher;
        this.budget = budget;
        this.roundCost = -1;        // calls a round costs: the mean of the last ones; -1 before the first round
        this.blank = false;         // the cap was spent before anything was read
        this.repos = new Map();     // lower-case name -> state
        this.runJobs = new Map();   // run id -> {run, updatedAt, fetchedUtc, jobs}
        this.runnerDenied = new Map();
        this.discoveredRunnerRepos = new Set();
        this.repoRunnerChecked = new Map();
        this.runners = [];
        this.reposUtc = 0;
        this.runnersUtc = 0;
        this.error = '';
        this.listProblem = '';
        this.unreadable = 0;
        this.roundError = '';
        this.refused = false;   // GitHub refused the token (401) in the last round that ran
        this.jobsDenied = false;   // the last job list was refused (403, 404), not just failed
        this.locked = false;    // no token, or a refused one: this account reads no repo now
        this.tried = this.good = 0;   // repos asked and read in this round
        this.dark = false;      // no repo could be read since lastReadUtc
        this.lastReadUtc = 0;   // the last good read of any repo
        this.pageWhy = '';
    }

    async get(path, now) {
        if (this.refused || this.budget.spent(now, this.maxPerHour)) throw ROUND_STOP;
        const f = await this.http.get(path);
        this.budget.record(f, now);
        if (f.status !== 0 && !f.fromCache) this.made++;
        if (f.status === 401) this.refused = true;
        if (f.status === 401 && !this.roundError) this.roundError = `GitHub refused the token (${fetchWhy(f)})`;
        return f;
    }

    // 1 round. Resolves false when it did not run (no token, paused by the budget).
    async round(cfg, now) {
        const why = await this.http.prepare();
        if (why) {
            this.error = why;
            this.locked = true;
            return false;
        }
        this.locked = this.refused;
        const level = this.budget.level(now, cfg.maxCallsPerHour);
        this.error = '';
        // A refused token is no pause (a 401 carries the small anonymous budget): it is tried again and stays an error.
        if (level === 2 && !this.refused) return false;
        this.roundError = '';
        this.refused = false;
        this.maxPerHour = cfg.maxCallsPerHour;
        this.made = this.tried = this.good = 0;
        let whole = true;
        try {
            await this.readAll(cfg, now, level);
        } catch (e) {
            if (e !== ROUND_STOP) throw e;
            whole = false;
            if (!this.refused) this.partialQueue = true;
        }
        this.locked = this.refused;
        // Only a good read ends it. 1 failed repo among good ones is no outage, and out of calls is a pause, not a failure.
        if (this.good > 0) this.dark = false;
        else if ((this.tried > 1 || this.tried === 1 && [...this.repos.values()].every(r => r.old || !r.readUtc)) && this.budget.level(now, cfg.maxCallsPerHour) !== 2)
            this.dark = true;
        this.blank = !whole && !this.refused && ![...this.repos.values()].some(r => r.checkedUtc);
        // The first round reads everything and a stopped one only a part: neither says what the next one costs.
        if (this.roundCost < 0) this.roundCost = 0;
        else if (whole) this.roundCost = this.made && (this.roundCost ? (this.roundCost + this.made) / 2 : this.made);
        else this.roundCost = Math.max(this.roundCost, this.made);
        this.error = this.budget.level(now, cfg.maxCallsPerHour) === 2 && !this.refused ? '' : this.roundError;
        return true;
    }

    async readAll(cfg, now, level) {
        if (this.repos.size === 0 || now - this.reposUtc >= 10 * 60000) await this.listRepos(cfg, now);
        const jobRefresh = (level === 0 ? 45 : 180) * 1000, cold = (level === 0 ? 300 : 900) * 1000;
        let unreadable = 0;
        const live = new Set(), queued = [];
        this.partialQueue = false;
        // The repo read longest ago first, so a round that stops at the cap never skips the same repos again.
        for (const r of [...this.repos.values()].sort((a, b) => a.checkedUtc - b.checkedUtc)) {
            const hot = r.explicit || r.active || now - r.pushedUtc <= 7 * 86400e3;
            const since = now - r.checkedUtc;
            if (hot ? level === 0 || since >= 90e3 : since >= cold) await this.checkRepo(r, now);
            let bad = r.error.length > 0;
            for (const run of r.runs) {
                const id = runId(run);
                live.add(id);
                let rj = this.runJobs.get(id);
                if (rj && rj.run.status !== run.status) {
                    this.runJobs.delete(id);
                    rj = null;
                }
                if (!rj || rj.updatedAt !== run.updatedAt || now - rj.fetchedUtc >= jobRefresh) {
                    const jobs = await this.readJobs(r.name, id, run, now);
                    if (jobs) {
                        if (!rj) this.runJobs.set(id, rj = {});
                        Object.assign(rj, {run, jobs, updatedAt: run.updatedAt, fetchedUtc: now, readUtc: now, old: false});
                    } else if (!rj) {
                        bad = true;   // a run whose jobs were never read: say so, never show it as idle
                    } else {
                        rj.old = true;
                    }
                }
            }
            if (bad) unreadable++;
            if (r.queue.count > (r.queuedRuns || []).length) this.partialQueue = true;
            for (const run of r.queuedRuns || []) queued.push(run);
        }
        if (now - this.runnersUtc >= (level === 0 ? 60 : 300) * 1000) await this.readRunners(now);
        await this.readWaiting(queued, live, cfg, now);
        await this.discoverRepoRunners(cfg, now);
        this.unreadable = unreadable;
        for (const id of [...this.runJobs.keys()]) if (!live.has(id)) this.runJobs.delete(id);
    }

    // Read job details only after active workflows. A queued workflow can contain several
    // jobs, or none yet. Never infer job counts from the repository's queued run total.
    async readWaiting(queued, live, cfg, now) {
        for (const run of queued) {
            const id = runId(run);
            if (id === '0' || live.has(id)) continue;
            live.add(id);
            const old = this.runJobs.get(id);
            if (!old || old.run.status !== run.status || old.updatedAt !== run.updatedAt || now - old.fetchedUtc >= 60000) {
                if (this.budget.level(now, cfg.maxCallsPerHour) !== 0) {
                    this.partialQueue = true;
                    if (old && old.run.status !== run.status) this.runJobs.delete(id);
                    continue;
                }
                const details = await this.readJobs(run.repo, id, run, now);
                // A failed read keeps the last known jobs, marked old; a denied one says nothing about them any more.
                if (!details && !this.jobsDenied && old && old.run.status === run.status) this.runJobs.set(id, {...old, run, updatedAt: run.updatedAt, fetchedUtc: now, old: true});
                else this.runJobs.set(id, {run, jobs: (details || []).filter(j => j.status === 'queued'), updatedAt: run.updatedAt, fetchedUtc: now, readUtc: now, old: false});
            }
            if (!this.runJobs.get(id).jobs.length || this.runJobs.get(id).old) this.partialQueue = true;
        }
    }

    async readJobs(repo, id, run, now) {
        const path = `/repos/${repo}/actions/runs/${id}/jobs?filter=latest&per_page=100`;
        const f = await this.get(path, now);
        this.jobsDenied = f.status === 403 || f.status === 404;
        if (!fetchOk(f)) return null;
        const jobs = fromJobs(f.body, run);
        const total = int(f.body, 'total_count');
        for (let page = 2; page <= MAX_JOB_PAGES && (page - 1) * 100 < total; page++) {
            const p = await this.get(`${path}&page=${page}`, now);
            if (!fetchOk(p)) break;
            jobs.push(...fromJobs(p.body, run));
        }
        return jobs;
    }

    async listRepos(cfg, now) {
        const found = new Map(), explicitRepos = new Set(), failed = [];
        let anyOk = false;
        for (const o of this.cfg.orgs) {
            if (await this.page(`/orgs/${o}/repos?type=all&sort=pushed&per_page=100`, found, now, 0)) anyOk = true;
            else if (await this.page(`/users/${o}/repos?type=owner&sort=pushed&per_page=100`, found, now, 0)) anyOk = true;
            else failed.push(`${o} (${this.pageWhy})`);
        }
        for (const u of this.cfg.users) {
            if (await this.page(`/users/${u}/repos?type=owner&sort=pushed&per_page=100`, found, now, 0)) anyOk = true;
            else failed.push(`${u} (${this.pageWhy})`);
        }
        if (this.cfg.auto) {
            if (await this.page('/user/repos?sort=pushed&per_page=100', found, now, now - 30 * 86400e3)) anyOk = true;
            else failed.push(`your account (${this.pageWhy})`);
        }
        for (const r of this.cfg.repos) {
            explicitRepos.add(r.toLowerCase());
            if (!found.has(r.toLowerCase())) found.set(r.toLowerCase(), {name: r, pushed: now});
            anyOk = true;
        }
        const why = failed.length === 0 ? '' : `could not list the repos of ${failed.join(', ')}`;
        this.listProblem = '';
        if (!anyOk && this.repos.size > 0) {
            this.listProblem = why;          // keep the old list through a failed refresh; try again in 1 min
            this.reposUtc = now - 9 * 60000;
            return;
        }
        if (!anyOk && why) {
            if (!this.roundError) this.roundError = why;   // nothing to watch: an error, not "nothing running"
        } else if (why) {
            this.listProblem = why;
        }
        for (const k of [...this.repos.keys()]) if (!found.has(k)) this.repos.delete(k);
        for (const [k, v] of found) {
            if (excluded(cfg, v.name)) {
                this.repos.delete(k);
                continue;
            }
            let st = this.repos.get(k);
            if (!st) this.repos.set(k, st = {name: v.name, pushedUtc: 0, checkedUtc: 0, readUtc: 0, queueReadUtc: 0, old: false, queueOld: false, explicit: false, active: false, runs: [], queue: {repo: v.name, url: '', count: 0, oldestUtc: 0}, queueTotalSeen: -1, error: ''});
            st.pushedUtc = v.pushed;
            st.explicit = explicitRepos.has(k);
        }
        this.reposUtc = now;
    }

    // Up to 10 pages of a repo list; stops early once repos are older than since (the list is sorted by push).
    async page(path, found, now, since) {
        for (let page = 1; page <= 10; page++) {
            const f = await this.get(`${path}&page=${page}`, now);
            const arr = fetchOk(f) && Array.isArray(f.body) ? f.body : null;
            if (!arr) {
                if (page === 1) this.pageWhy = fetchOk(f) ? 'unexpected answer' : fetchWhy(f);
                return page > 1;
            }
            let older = false;
            for (const d of arr) {
                if (!isObj(d) || bool(d, 'archived', false) || bool(d, 'disabled', false)) continue;
                const pushed = time(d.pushed_at);
                if (since && pushed < since) {
                    older = true;
                    continue;
                }
                const name = str(d, 'full_name');
                if (name) found.set(name.toLowerCase(), {name, pushed});
            }
            if (arr.length < 100 || older) break;
        }
        return true;
    }

    async checkRepo(r, now) {
        const runsPath = `/repos/${r.name}/actions/runs?status=in_progress&per_page=100`;
        const f = await this.get(runsPath, now);
        r.checkedUtc = now;
        this.tried++;
        if (!fetchOk(f)) {
            r.error = fetchWhy(f);
            r.old = r.queueOld = true;   // the last known runs and queue stay
            return;
        }
        r.error = '';
        const runs = [];
        this.addRuns(f, runs, r.name);
        const totalRuns = int(f.body, 'total_count');
        for (let page = 2; page <= MAX_RUN_PAGES && (page - 1) * 100 < totalRuns; page++) {
            const p = await this.get(`${runsPath}&page=${page}`, now);
            if (!fetchOk(p)) {
                r.error = fetchWhy(p);
                break;
            }
            this.addRuns(p, runs, r.name);
        }
        // A later page that fails: the last whole list stays, as when the first page fails.
        r.old = r.error.length > 0 && r.readUtc > 0;
        if (!r.old) {
            r.runs = runs;
            r.readUtc = this.lastReadUtc = now;
            this.good++;
        }
        const queuePath = `/repos/${r.name}/actions/runs?status=queued&per_page=100`;
        const q = await this.get(queuePath, now);
        if (!fetchOk(q) && !r.error) r.error = fetchWhy(q);   // the old queue stays, marked unreadable
        r.queueOld = !fetchOk(q);
        if (fetchOk(q)) {
            r.queueReadUtc = now;
            const total = int(q.body, 'total_count');
            const qa = Array.isArray(q.body.workflow_runs) ? q.body.workflow_runs : [];
            r.queuedRuns = qa.slice(0, 100).filter(isObj).map(d => fromRun(d, this.cfg.name, r.name)).filter(run => runId(run) !== '0');
            let oldest = qa.length > 0 ? time((qa[qa.length - 1] || {}).created_at) : 0;
            if (total > 100) {
                // Newest first: the oldest queued run is on the last page (GitHub serves 1,000 at most).
                if (total !== r.queueTotalSeen || !r.queue.oldestUtc) {
                    const lastPage = Math.min(Math.ceil(total / 100), 10);
                    const lp = await this.get(`${queuePath}&page=${lastPage}`, now);
                    const la = fetchOk(lp) && Array.isArray(lp.body.workflow_runs) ? lp.body.workflow_runs : null;
                    if (la && la.length > 0) oldest = time((la[la.length - 1] || {}).created_at);
                } else {
                    oldest = r.queue.oldestUtc;
                }
            }
            r.queue = {repo: r.name, count: total, oldestUtc: total > 0 ? oldest : 0, url: `https://github.com/${r.name}/actions?query=is%3Aqueued`};
            r.queueTotalSeen = total;
        }
        r.active = r.runs.length > 0 || r.queue.count > 0;
    }

    addRuns(f, runs, repo) {
        for (const d of isObj(f.body) && Array.isArray(f.body.workflow_runs) ? f.body.workflow_runs : [])
            if (isObj(d)) runs.push(fromRun(d, this.cfg.name, repo));
    }

    async fetchRunnerScope(s, scope, now, list) {
        if ((this.runnerDenied.get(s) || 0) > now) return true;
        // Runner lists need admin rights: a 403 or 404 is normal, so it stays quiet and is not asked again for 1 h.
        for (let page = 1; page <= MAX_RUNNER_PAGES; page++) {
            const f = await this.get(page === 1 ? s : `${s}&page=${page}`, now);
            if (f.status === 403 || f.status === 404) {
                this.runnerDenied.set(s, now + 3600e3);
                return true;
            }
            if (!fetchOk(f)) return false;
            const arr = isObj(f.body) && Array.isArray(f.body.runners) ? f.body.runners : null;
            if (!arr) break;
            for (const d of arr) if (isObj(d)) list.push({
                id: int(d, 'id'), name: str(d, 'name'), status: str(d, 'status'), busy: bool(d, 'busy', false),
                machine: str(d, 'machine') || str(d, 'runner_machine'), labels: d.labels, os: str(d, 'os'), scope,
            });
            if (page * 100 >= int(f.body, 'total_count')) break;
        }
        return true;
    }

    async readRunners(now) {
        this.runnersUtc = now;
        const list = [];
        const repoMap = new Map();
        for (const r of [...this.cfg.runnerRepos, ...this.discoveredRunnerRepos]) repoMap.set(r.toLowerCase(), r);
        const scopes = [...this.cfg.runnerOrgs.map(o => [`/orgs/${o}/actions/runners?per_page=100`, `${o}/`]),
            ...[...repoMap.values()].map(r => [`/repos/${r}/actions/runners?per_page=100`, r])];
        let failed = false;
        for (const [s, scope] of scopes) if (!await this.fetchRunnerScope(s, scope, now, list)) failed = true;
        if (scopes.length > 0 && !failed) this.runners = list;   // a list read only in part keeps the last whole one
    }

    // Auto-discover repo-scoped runners for watched repos that have an unmatched or waiting job.
    async discoverRepoRunners(cfg, now) {
        if (this.budget.level(now, cfg.maxCallsPerHour) !== 0) return;
        const jobs = [];
        this.fill(jobs, []);
        if (!jobs.length) return;
        const probeJobs = jobs.map(j => ({...j}));
        buildMachines(probeJobs, cfg.machines, this.runners);
        const knownRepos = new Set([...this.cfg.runnerRepos, ...this.discoveredRunnerRepos].map(r => r.toLowerCase()));
        const existingKeys = new Set(this.runners.map(ri => JSON.stringify([ri.scope, ri.id, ri.name]).toLowerCase()));
        let probed = 0;
        for (const j of probeJobs) {
            if (probed >= MAX_DISCOVER_PER_ROUND || this.budget.level(now, cfg.maxCallsPerHour) !== 0) break;
            const repoKey = (j.repo || '').toLowerCase();
            if (!repoKey || knownRepos.has(repoKey)) continue;
            if (j.machine !== OTHER_NAME && j.machine !== WAITING_NAME) continue;
            const path = `/repos/${j.repo}/actions/runners?per_page=100`;
            if ((this.runnerDenied.get(path) || 0) > now || (this.repoRunnerChecked.get(repoKey) || 0) > now) continue;
            knownRepos.add(repoKey);
            probed++;
            const found = [];
            if (!await this.fetchRunnerScope(path, j.repo, now, found)) continue;
            if (found.length > 0) {
                this.discoveredRunnerRepos.add(j.repo);
                for (const ri of found) {
                    const key = JSON.stringify([ri.scope, ri.id, ri.name]).toLowerCase();
                    if (!existingKeys.has(key)) {
                        existingKeys.add(key);
                        this.runners.push(ri);
                    }
                }
            } else if (!this.runnerDenied.has(path)) {
                this.repoRunnerChecked.set(repoKey, now + 10 * 60000);
            }
        }
    }

    capWaitSec(now, maxPerHour) {
        return this.budget.capWaitSec(now, maxPerHour, this.roundCost);
    }

    // Copies of the rows, each with its repo's last good read; old when a newer try failed.
    fill(jobs, queues) {
        for (const r of this.repos.values()) {
            const add = (runs, repoRead, repoOld) => {
                for (const run of runs) {
                    const rj = this.runJobs.get(runId(run));
                    if (!rj) continue;
                    // Jobs that could not be read again count up to their own last read.
                    const readUtc = rj.old ? Math.min(rj.readUtc, repoRead) : repoRead;
                    for (const j of rj.jobs) jobs.push({...j, readUtc, old: repoOld || rj.old || this.locked});
                }
            };
            add(r.runs, r.readUtc, r.old);
            add(r.queuedRuns || [], r.queueReadUtc, r.queueOld);
            if (r.queue.count > 0) queues.push({...r.queue, readUtc: r.queueReadUtc, old: r.queueOld || this.locked});
        }
    }

    // The repos this account has read and can still read.
    get readRepos() {
        return this.locked ? [] : [...this.repos.entries()].filter(([, r]) => !r.old && r.readUtc).map(([k]) => k);
    }
}

// All accounts together: 1 round each, then 1 snapshot. make(account) gives each account its fetcher. old is the collector
// this one replaces after a config change: the calls of the last hour still count.
export class Collector {
    constructor(cfg, make, old = null) {
        this.cfg = cfg;
        this.accounts = cfg.accounts.map(a => new AccountCollector(a, make(a), old?.accounts.find(o => sameLogin(o.cfg, a))?.budget));
    }

    set clock(clock) {
        for (const a of this.accounts) a.budget.clock = clock;
    }

    async round(now) {
        for (const a of this.accounts) {
            if (this.cancelled) break;
            await a.round(this.cfg, now);
        }
        return this.build(now);
    }

    build(now) {
        const s = emptySnapshot();
        s.takenUtc = now;
        const runners = [], seenJobs = new Set(), seenQueues = new Set(), seenRunners = new Set(), seenRepos = new Set();
        let slowed = false, paused = false;
        // A repo that 1 account can still read: another account's old rows of it are left out.
        const reader = new Map();
        for (const a of this.accounts) for (const k of a.readRepos) if (!reader.has(k)) reader.set(k, a);
        for (const a of this.accounts) {
            const jobs = [], queues = [];
            a.fill(jobs, queues);
            const replaced = row => row.old && (reader.get(row.repo.toLowerCase()) ?? a) !== a;
            for (const j of jobs) if (!replaced(j) && !seenJobs.has(`${j.url}|${j.job}`)) {
                seenJobs.add(`${j.url}|${j.job}`);
                s.jobs.push(j);
            }
            for (const q of queues) if (!replaced(q) && !seenQueues.has(q.repo.toLowerCase())) {
                seenQueues.add(q.repo.toLowerCase());
                s.queues.push(q);
            }
            for (const ri of a.runners) {
                // Runner ids can repeat across repositories. Only collapse the same registration
                // seen by multiple accounts at the same source.
                const key = ri.id || ri.name ? JSON.stringify([a.cfg.api, ri.scope, ri.id, ri.name]).toLowerCase() : '';
                if (key && seenRunners.has(key)) continue;
                if (key) seenRunners.add(key);
                runners.push(ri);
            }
            for (const k of a.repos.keys()) seenRepos.add(k);
            s.accounts.push({name: a.cfg.name, error: a.error, remaining: a.budget.remaining, limit: a.budget.limit, resetUtc: a.budget.resetUtc, callsLastHour: a.budget.lastHour(now)});
            const lv = a.budget.level(now, this.cfg.maxCallsPerHour);
            if (lv === 1 || a.capWaitSec(now, this.cfg.maxCallsPerHour) > this.cfg.pollSeconds) slowed = true;
            if (lv === 2 && !a.error) {
                paused = true;
                s.pausedUntil = Math.max(s.pausedUntil, a.budget.resetUtc);
            }
            if (a.unreadable > 0 && !s.note) s.note = `${count(a.unreadable, 'repo', 'repos')} could not be read (${a.cfg.name})`;
            if (a.listProblem && !s.note) s.note = `${a.cfg.name}: ${a.listProblem}`;
            if (a.partialQueue) s.partialQueue = true;
        }
        // A round that could read no repo is no fresh round: the snapshot keeps the time of the last good read, and ages.
        const up = this.accounts.filter(a => !a.error);
        if (up.length > 0 && up.every(a => a.dark && a.lastReadUtc)) s.takenUtc = Math.max(...up.map(a => a.lastReadUtc));
        if (this.accounts.length > 0 && this.accounts.every(a => a.blank)) s.takenUtc = 0;   // still reading, not "nothing running"
        s.reposWatched = seenRepos.size;
        s.waitSec = this.nextDelaySec(now);
        // The pause ends with the first round after the reset: never before the next round.
        if (paused) s.pausedUntil = Math.max(s.pausedUntil, now + s.waitSec * 1000);
        s.plannedNote = paused || slowed;
        if (paused) s.note = 'Paused until the API limit resets';
        else if (slowed) s.note = 'Slowed down to save the API limit';
        s.queues = sortQueues(s.queues);
        s.machines = buildMachines(s.jobs, this.cfg.machines, runners, s.queues);
        return s;
    }

    // Seconds until the next round: the configured interval, longer while any account is slowed or near its hourly cap.
    nextDelaySec(now) {
        let sec = this.cfg.pollSeconds;
        for (const a of this.accounts) {
            const lv = a.budget.level(now, this.cfg.maxCallsPerHour);
            if (lv === 1) sec = Math.max(sec, 120);
            if (lv === 2) sec = Math.max(sec, 300);
            sec = Math.max(sec, a.capWaitSec(now, this.cfg.maxCallsPerHour));
        }
        return sec;
    }

    cancel() {
        this.cancelled = true;
        for (const a of this.accounts) a.http.cancel?.();
    }
}
