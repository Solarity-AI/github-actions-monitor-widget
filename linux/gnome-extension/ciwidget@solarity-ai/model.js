// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget - the pure part of the GNOME port: config, the model (jobs, machines, queues), the pill cells and the
// card layout. No GNOME imports, so the tests run it under plain GJS. Mirrors windows/src/Config.cs, Model.cs and
// Render.cs (Painter.Cells and Card); times are milliseconds since 1970, 0 = unknown.

export const VERSION = '1.11.0';
export const HOME_URL = 'https://github.com/Solarity-AI/github-actions-monitor-widget';
// The menu's brand line (never on the pill) and the site it opens; the same text on Windows and macOS.
export const BRAND_TEXT = 'by Solarity AI · solarityai.com', BRAND_URL = 'https://solarityai.com';
export const CLOUD_NAME = 'GitHub cloud', CLOUD_CODE = 'GH', OTHER_NAME = 'Other';
export const LOADING = '…', UNKNOWN = '–';
export const MAX_PILL_MACHINES = 8;
export const POLL_CHOICES = [[10, '10 seconds'], [30, '30 seconds'], [60, '1 minute'], [120, '2 minutes'], [300, '5 minutes'], [600, '10 minutes']];

// DESIGN.md tokens; the top bar is always dark, the card follows the system theme.
export const PALETTES = {
    dark: {
        dark: true, bg1: '#2A2A40', bg2: '#18182A', text: '#F8FAFC', sub: '#A5ABC3', faint: '#7C829C',
        run: '#34D399', queue: '#FBBF24', crit: '#F87171', off: '#6B7280', link: '#93C5FD',
        track: [1, 1, 1, 40 / 255], sep: [1, 1, 1, 30 / 255], cellBg: [1, 1, 1, 22 / 255], edge: [0, 0, 0, 70 / 255],
        fillA: 40 / 255, titleA: 34 / 255, badgeA: 48 / 255, problemA: 40 / 255,
    },
    light: {
        dark: false, bg1: '#FFFFFF', bg2: '#EEF1F8', text: '#111827', sub: '#5B6478', faint: '#6B7280',
        run: '#047857', queue: '#92400E', crit: '#B91C1C', off: '#9CA3AF', link: '#1D4ED8',
        track: [17 / 255, 24 / 255, 39 / 255, 46 / 255], sep: [17 / 255, 24 / 255, 39 / 255, 30 / 255],
        cellBg: [17 / 255, 24 / 255, 39 / 255, 16 / 255], edge: [15 / 255, 23 / 255, 42 / 255, 34 / 255],
        fillA: 28 / 255, titleA: 24 / 255, badgeA: 30 / 255, problemA: 26 / 255,
    },
};

export function hexToRgb(h) {
    const n = parseInt(h.replace('#', ''), 16);
    return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
}

// ---------------------------------------------------------------- JSON helpers (the same loose reading as Json in Config.cs)
export const isObj = v => v !== null && typeof v === 'object' && !Array.isArray(v);
export function str(d, k) {
    const v = isObj(d) ? d[k] : undefined;
    if (v === undefined || v === null) return '';
    return typeof v === 'string' ? v : String(v);
}
export function int(d, k) {
    const v = isObj(d) ? d[k] : undefined;
    if (v === undefined || v === null || typeof v === 'boolean') return 0;
    const n = Number(v);
    return Number.isFinite(n) ? Math.round(n) : 0;
}
export function bool(d, k, dflt) {
    const v = isObj(d) ? d[k] : undefined;
    return typeof v === 'boolean' ? v : dflt;
}
export function strings(d, k) {
    const v = isObj(d) ? d[k] : undefined;
    if (Array.isArray(v)) return v.filter(x => typeof x === 'string' && x.trim().length > 0).map(x => x.trim());
    if (typeof v === 'string' && v.trim().length > 0) return [v.trim()];
    return [];
}

// ---------------------------------------------------------------- config (~/.ci-widget/config.json, CIWIDGET_HOME overrides)
export const EXAMPLE = `{
  "accounts": [
    {
      "name": "work",
      "gh_user": "",
      "orgs": [],
      "repos": [],
      "runner_orgs": []
    }
  ],
  "machines": [
    { "name": "Build box", "code": "BB", "runners": ["build-box-*"] }
  ],
  "exclude_repos": [],
  "poll_seconds": 30,
  "max_calls_per_hour": 900
}
`;

function account(name) {
    return {name, ghUser: '', tokenEnv: '', api: 'https://api.github.com', orgs: [], users: [], repos: [], runnerOrgs: [], runnerRepos: [], auto: true};
}

export function defaultConfig() {
    return {accounts: [account('GitHub')], machines: [], exclude: [], pollSeconds: 30, maxCallsPerHour: 900, queueWarnMinutes: 10, queueCritMinutes: 30, error: ''};
}

// Throws on a file that is not a JSON object, like Config.Parse.
export function parseConfig(text) {
    const root = JSON.parse(text);
    if (!isObj(root)) throw new Error('the file is not a JSON object');
    const c = defaultConfig();
    c.accounts = [];
    for (const d of Array.isArray(root.accounts) ? root.accounts : []) {
        if (!isObj(d)) continue;
        const a = account('');
        a.ghUser = str(d, 'gh_user');
        a.tokenEnv = str(d, 'token_env');
        a.name = str(d, 'name') || (a.ghUser || 'GitHub');
        const api = str(d, 'api');
        if (api) a.api = api.replace(/\/+$/, '');
        a.orgs = strings(d, 'orgs');
        a.users = strings(d, 'users');
        a.repos = strings(d, 'repos');
        a.runnerOrgs = strings(d, 'runner_orgs');
        a.runnerRepos = strings(d, 'runner_repos');
        a.auto = a.orgs.length === 0 && a.users.length === 0 && a.repos.length === 0;
        c.accounts.push(a);
    }
    if (c.accounts.length === 0) c.accounts = defaultConfig().accounts;
    for (const d of Array.isArray(root.machines) ? root.machines : []) {
        if (!isObj(d)) continue;
        const r = {name: str(d, 'name'), code: firstChars(str(d, 'code'), 3), patterns: strings(d, 'runners')};
        if (r.name) c.machines.push(r);
    }
    c.exclude = strings(root, 'exclude_repos');
    let n = int(root, 'poll_seconds');
    if (n > 0) c.pollSeconds = Math.max(10, Math.min(600, n));
    n = int(root, 'max_calls_per_hour');
    if (n > 0) c.maxCallsPerHour = Math.max(60, Math.min(4500, n));
    n = int(root, 'queue_warn_minutes');
    if (n > 0) c.queueWarnMinutes = n;
    n = int(root, 'queue_crit_minutes');
    if (n > 0) c.queueCritMinutes = n;
    c.queueCritMinutes = Math.max(c.queueCritMinutes, c.queueWarnMinutes);
    return c;
}

// A file that can't be parsed (saved half-way) keeps the last good config, with the reason in error.
export function configFromText(text, lastGood = null) {
    try {
        return parseConfig(text);
    } catch (e) {
        const c = lastGood ? {...lastGood} : defaultConfig();
        c.error = `config.json: ${e.message}${lastGood ? ' (still using the last good config)' : ''}`;
        return c;
    }
}

export function excluded(cfg, repo) {
    return cfg.exclude.some(p => glob(p, repo));
}

// Writes poll_seconds into the config text, keeping everything else as the user wrote it.
export function withPollSeconds(text, sec) {
    const val = String(sec);
    // Any JSON scalar: a menu pick replaces 1e2, 45.5, "45" or null too, never adds a second key (TC-283).
    const has = /("poll_seconds"\s*:\s*)("(?:[^"\\]|\\.)*"|[-+.0-9eE]+|true|false|null)/;
    if (has.test(text)) return text.replace(has, `$1${val}`);
    const brace = text.indexOf('{');
    if (brace < 0) return EXAMPLE.replace('"poll_seconds": 30', `"poll_seconds": ${val}`);
    const empty = text.substring(brace + 1).trimStart().startsWith('}');
    return `${text.substring(0, brace + 1)}\n  "poll_seconds": ${val}${empty ? '' : ','}${text.substring(brace + 1)}`;
}

// ---------------------------------------------------------------- machines
export function glob(pattern, text) {
    if (pattern === null || pattern === undefined || text === null || text === undefined) return false;
    const rx = `^${pattern.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.')}$`;
    return new RegExp(rx, 'i').test(text);
}

export function isCloudRunner(runner) {
    if (!runner) return false;
    const r = runner.toLowerCase();
    return r.startsWith('github actions') || r.startsWith('hosted agent');
}

// Without a rule, a runner's machine is the first word of its name (<machine>-<what>-<n>); a Windows default host
// name (DESKTOP-…, LAPTOP-…, WIN-…) keeps its whole name. The same rule as Windows' Model.DefaultMachine.
export function defaultMachine(runner) {
    if (!runner) return OTHER_NAME;
    const m = runner.replace(/[-_ ]?\d+$/, '');
    if (m.length === 0) return runner;
    const w = /^([^-_ ]+)[-_ ]/.exec(m);
    if (!w || /^(desktop|laptop|win)$/i.test(w[1])) return m;
    return w[1];
}

export function machineFor(runner, rules) {
    if (isCloudRunner(runner)) return CLOUD_NAME;
    if (!runner) return '';
    for (const r of rules)
        for (const p of r.patterns)
            if (glob(p, runner)) return r.name;
    return defaultMachine(runner);
}

export function codeFor(name, rules) {
    for (const r of rules) if (r.name === name && r.code.length > 0) return r.code.toUpperCase();
    if (name === CLOUD_NAME) return CLOUD_CODE;
    const w = name.trim().split(/[^A-Za-z0-9]+/).filter(s => s.length > 0);
    if (w.length >= 2) return (w[0][0] + w[1][0]).toUpperCase();
    if (w.length === 1) return w[0].substring(0, 2).toUpperCase();
    return '??';
}

// Machine names sort lower-cased, code unit by code unit; Windows' Model.CompareNames matches it (TC-284).
export const cmpName = (a, b) => {
    const x = a.toLowerCase(), y = b.toLowerCase();
    return x < y ? -1 : x > y ? 1 : 0;
};

// Groups running jobs by machine: configured machines first (config order), the others by job count, GitHub cloud last.
export function buildMachines(jobs, rules, runners) {
    const by = new Map(), order = [], extra = [];
    const key = n => n.toLowerCase();
    for (const r of rules) {
        if (by.has(key(r.name))) continue;
        const mv = {name: r.name, code: codeFor(r.name, rules), state: 'unknown', jobs: [], runnersOnline: 0, runnersTotal: 0, configured: true, cloud: false};
        by.set(key(r.name), mv);
        order.push(mv);
    }
    for (const j of jobs) {
        if (j.status !== 'in_progress') continue;
        j.machine = machineFor(j.runner, rules) || OTHER_NAME;
        let mv = by.get(key(j.machine));
        if (!mv) {
            mv = {name: j.machine, code: codeFor(j.machine, rules), state: 'unknown', jobs: [], runnersOnline: 0, runnersTotal: 0, configured: false, cloud: j.machine === CLOUD_NAME};
            by.set(key(j.machine), mv);
            extra.push(mv);
        }
        mv.jobs.push(j);
    }
    for (const ri of runners || []) {
        const mv = by.get(key(machineFor(ri.name, rules)));
        if (!mv) continue;
        mv.runnersTotal++;
        if (ri.status === 'online') mv.runnersOnline++;
    }
    for (const mv of by.values()) {
        if (mv.jobs.length > 0) mv.state = 'busy';
        else if (mv.runnersTotal > 0) mv.state = mv.runnersOnline > 0 ? 'idle' : 'offline';
        else mv.state = 'unknown';
        mv.jobs.sort((a, b) => a.startedUtc - b.startedUtc);
    }
    extra.sort((a, b) => {
        if (a.cloud !== b.cloud) return a.cloud ? 1 : -1;
        return b.jobs.length - a.jobs.length || cmpName(a.name, b.name);
    });
    order.push(...extra);
    uniqueCodes(order, rules);
    return order;
}

function uniqueCodes(machines, rules) {
    const used = new Set([CLOUD_CODE]), own = new Set();
    for (const r of rules) if (r.code.length > 0) {
        used.add(r.code.toUpperCase());
        own.add(r.name.toLowerCase());
    }
    const derived = [], rest = [];
    for (const mv of machines) {
        if (mv.name === CLOUD_NAME || own.has(mv.name.toLowerCase())) continue;
        (mv.configured ? derived : rest).push(mv);
    }
    rest.sort((a, b) => cmpName(a.name, b.name));
    for (const mv of [...derived, ...rest]) {
        mv.code = freeCode(mv.name, mv.code, used);
        used.add(mv.code);
    }
}

function freeCode(name, code, used) {
    if (!used.has(code)) return code;
    const letters = name.toUpperCase().replace(/[^A-Z0-9]/g, '');
    if (letters.length === 0) return code;
    const first = letters[0];
    for (let i = 1; i < letters.length; i++) if (!used.has(first + letters[i])) return first + letters[i];
    for (let d = 2; d <= 9; d++) if (!used.has(first + d)) return first + d;
    return code;
}

// ---------------------------------------------------------------- GitHub JSON -> rows
export function time(v) {
    if (typeof v !== 'string' || !v) return 0;
    const t = Date.parse(v);
    return Number.isFinite(t) ? t : 0;
}

function labelsOf(d) {
    return Array.isArray(d.labels) ? d.labels.filter(x => typeof x === 'string').join(',') : '';
}

export function newJob() {
    return {account: '', repo: '', workflow: '', job: '', branch: '', event: '', url: '', runner: '', status: 'in_progress',
        step: '', stepIndex: 0, stepCount: 0, pr: 0, startedUtc: 0, createdUtc: 0, labels: '', machine: '', updatedAt: ''};
}

export function fromRun(run, account, repo) {
    const j = newJob();
    j.account = account;
    j.repo = repo;
    j.workflow = str(run, 'name') || str(run, 'display_title');
    j.branch = str(run, 'head_branch');
    j.event = str(run, 'event');
    j.url = str(run, 'html_url');
    j.status = str(run, 'status');
    j.createdUtc = time(run.created_at);
    j.startedUtc = time(run.run_started_at);
    j.updatedAt = str(run, 'updated_at');
    if (Array.isArray(run.pull_requests) && run.pull_requests.length > 0) j.pr = int(run.pull_requests[0], 'number');
    return j;
}

// The jobs of 1 run that are not done yet, each with its runner and running step.
export function fromJobs(resp, run) {
    const list = [];
    for (const job of isObj(resp) && Array.isArray(resp.jobs) ? resp.jobs : []) {
        if (!isObj(job)) continue;
        const st = str(job, 'status');
        if (st === 'completed') continue;
        const j = newJob();
        Object.assign(j, {account: run.account, repo: run.repo, workflow: run.workflow, branch: run.branch, event: run.event, pr: run.pr});
        j.job = str(job, 'name');
        j.url = str(job, 'html_url') || run.url;
        j.status = st === 'in_progress' ? 'in_progress' : 'queued';
        j.runner = str(job, 'runner_name');
        j.startedUtc = time(job.started_at) || run.startedUtc;
        j.createdUtc = time(job.created_at) || run.createdUtc;
        j.labels = labelsOf(job);
        const steps = Array.isArray(job.steps) ? job.steps : null;
        if (steps) {
            j.stepCount = steps.length;
            let i = steps.findIndex(s => isObj(s) && str(s, 'status') === 'in_progress');
            if (i < 0) i = steps.findIndex(s => isObj(s) && str(s, 'status') !== 'completed');   // between steps
            if (i >= 0) {
                j.stepIndex = i + 1;
                j.step = str(steps[i], 'name');
            }
        }
        list.push(j);
    }
    return list;
}

// ---------------------------------------------------------------- text
export function elapsed(ms) {
    const t = Math.max(0, ms) / 1000;
    if (t < 60) return `${Math.floor(t)} s`;
    if (t < 3600) return `${Math.floor(t / 60)} min`;
    if (t < 86400) return `${Math.floor(t / 3600)} h ${Math.floor(t / 60) % 60} min`;
    return `${Math.floor(t / 86400)} d ${Math.floor(t / 3600) % 24} h`;
}

// Whole characters (TC-285), as Windows' StringInfo and Swift's Character: a letter keeps its accent, an emoji its
// joiners. GNOME 42-46's JS engine has no Intl.Segmenter: there marks, variation selectors and joiners stay attached.
export function graphemes(s, noSegmenter) {
    if (!noSegmenter && typeof Intl !== 'undefined' && typeof Intl.Segmenter === 'function')
        return Array.from(new Intl.Segmenter(undefined, {granularity: 'grapheme'}).segment(s), x => x.segment);
    const out = [];
    let join = false;
    for (const ch of s) {
        if (out.length > 0 && (join || /[\p{M}\u200d\ufe0f]/u.test(ch))) out[out.length - 1] += ch;
        else out.push(ch);
        join = ch === '\u200d';
    }
    return out;
}

export function firstChars(s, n) {
    if (!s) return '';
    const a = graphemes(s);
    return a.length <= n ? s : a.slice(0, n).join('');
}

export const thousands = n => String(n).replace(/\B(?=(\d{3})+(?!\d))/g, ',');
export const count = (n, one, many) => `${thousands(n)} ${n === 1 ? one : many}`;

export function short(n) {
    if (n < 1000) return String(n);
    if (n < 10000) return `${(n / 1000).toFixed(1)}k`;
    return `${Math.floor(n / 1000)}k`;
}

export const repoShort = r => (r.indexOf('/') >= 0 ? r.substring(r.indexOf('/') + 1) : r);
export const where = j => (j.pr > 0 ? `PR ${j.pr}` : j.branch);

export function stepText(j) {
    if (j.stepCount === 0) return '';
    const s = `step ${j.stepIndex}/${j.stepCount}`;
    return j.step ? `${s} ${j.step}` : s;
}

export function sortQueues(q) {
    return q.filter(r => r.count > 0).sort((a, b) => a.oldestUtc - b.oldestUtc || b.count - a.count);
}

// 0 fine, 1 waiting long (> warn min), 2 stuck (> crit min).
export function queueLevel(oldestUtc, now, warnMin, critMin) {
    if (!oldestUtc) return 0;
    const m = (now - oldestUtc) / 60000;
    return m > critMin ? 2 : m > warnMin ? 1 : 0;
}

// Over 1 h is long, over 6 h looks stuck (GitHub's default job limit).
export const runLevel = ms => (ms >= 6 * 3600e3 ? 2 : ms >= 3600e3 ? 1 : 0);

// ---------------------------------------------------------------- snapshot
export function emptySnapshot() {
    return {takenUtc: 0, jobs: [], queues: [], machines: [], accounts: [], reposWatched: 0, note: ''};
}
export const runningCount = s => s.jobs.filter(j => j.status === 'in_progress').length;
export const queuedCount = s => s.queues.reduce((n, q) => n + q.count, 0);
export function oldestQueued(s) {
    let o = 0;
    for (const q of s.queues) if (q.count > 0 && q.oldestUtc && (!o || q.oldestUtc < o)) o = q.oldestUtc;
    return o;
}
export function firstError(s) {
    const a = s.accounts.find(x => x.error);
    return a ? `${a.name}: ${a.error}` : '';
}

export function apiText(s) {
    let rem = -1, lim = -1;
    for (const a of s.accounts) if (a.remaining >= 0 && (rem < 0 || a.remaining < rem)) {
        rem = a.remaining;
        lim = a.limit;
    }
    return rem < 0 ? 'API: not read yet' : `API ${thousands(rem)}/${thousands(lim)} left`;
}

const two = n => String(n).padStart(2, '0');
export const clock = ms => `${two(new Date(ms).getHours())}:${two(new Date(ms).getMinutes())}`;
const ago = ms => (ms < 90000 ? '' : ` (${elapsed(ms)} ago)`);

// ---------------------------------------------------------------- pill
// The title cell "CI" with the running total, 1 cell per machine (up to 8, then "+"), and the queue cell "Q".
export function buildCells(s, cfg, now) {
    const cells = [];
    const t = {kind: 'title', code: 'CI', value: '', state: 'unknown', level: 0, spoken: ''};
    const stale = !s.takenUtc || (now - s.takenUtc) / 1000 > Math.max(180, cfg.pollSeconds * 4);
    const allFailed = s.accounts.length > 0 && !s.accounts.some(a => !a.error);
    if (!s.takenUtc && !allFailed) Object.assign(t, {value: LOADING, spoken: 'CI Widget: reading GitHub'});
    else if (allFailed || stale) Object.assign(t, {value: '!', level: 2, spoken: 'CI Widget: no fresh data'});
    else Object.assign(t, {value: short(runningCount(s)), spoken: count(runningCount(s), 'job running', 'jobs running')});
    cells.push(t);

    let shown = 0, hiddenBusy = 0;
    for (const m of s.machines) {
        if (!m.configured && m.jobs.length === 0) continue;
        if (shown >= MAX_PILL_MACHINES) {
            hiddenBusy += m.jobs.length;
            continue;
        }
        const off = m.state === 'offline';
        cells.push({kind: 'machine', code: m.code, state: m.state, level: 0, value: off ? UNKNOWN : short(m.jobs.length),
            spoken: `${m.name} ${off ? 'offline' : count(m.jobs.length, 'job', 'jobs')}`});
        shown++;
    }
    if (hiddenBusy > 0)
        cells.push({kind: 'machine', code: '+', state: 'busy', level: 0, value: short(hiddenBusy), spoken: `${count(hiddenBusy, 'job', 'jobs')} on other machines`});
    const q = {kind: 'queue', code: 'Q', value: '', state: 'unknown', level: 0, spoken: ''};
    if (t.value === LOADING || t.value === '!') {
        // No fresh data: the queue is unknown, never 0 (TC-142).
        Object.assign(q, {value: t.value === LOADING ? LOADING : UNKNOWN, spoken: 'queue unknown'});
    } else {
        const queued = queuedCount(s);
        Object.assign(q, {value: short(queued), spoken: count(queued, 'run queued', 'runs queued'),
            level: queued === 0 ? 0 : queueLevel(oldestQueued(s), now, cfg.queueWarnMinutes, cfg.queueCritMinutes)});
    }
    cells.push(q);
    return cells;
}

export const accessibleText = cells => cells.map(c => c.spoken).join(', ');

// The pill without its machine cells: what the Mac menu bar keeps when it is full.
export const compactCells = cells => cells.filter(c => c.kind !== 'machine');

// ---------------------------------------------------------------- card layout
// The card as a list of lines in DIP, drawn by render.js. Rows that don't fit under maxHeight collapse into "+N more",
// with the same budget rules as the Windows card. Lines with a url open that page on a click.
export const CARD = {w: 400, pad: 16, rowH: 40, headH: 28, gap: 10, footH: 34, radius: 12};

export function fitCount(n, room, each, extra) {
    if (n * each <= room) return n;
    return Math.max(0, Math.min(n, Math.floor((room - extra) / each)));
}

export function moreJobsText(hidden, shown, machine) {
    return `${shown > 0 ? `+${count(hidden, 'more job', 'more jobs')}` : count(hidden, 'job', 'jobs')} on ${machine}`;
}

export function cardLines(s, cfg, now, maxHeight = 700) {
    const {rowH, headH, gap, footH, pad} = CARD;
    const lines = [];
    const add = (h, kind, data = {}) => lines.push({h, kind, ...data});
    const running = runningCount(s), queued = queuedCount(s);
    const known = !!s.takenUtc && (s.accounts.length === 0 || s.accounts.some(a => !a.error));
    add(30, 'header', {known, running, queued});
    const fresh = !s.takenUtc ? 'Reading GitHub…' : `Updated ${clock(s.takenUtc)}${ago(now - s.takenUtc)}`;
    // No account can read: a repo count would look like a real 0 (as the hidden chips), so show the last try (TC-281).
    add(20, 'sub', {text: !s.takenUtc ? fresh : !known ? `Last try ${clock(s.takenUtc)}${ago(now - s.takenUtc)}`
        : `${count(s.reposWatched, 'repo', 'repos')} watched · ${fresh}`});
    const problems = [];
    if (cfg.error) problems.push(cfg.error);
    for (const a of s.accounts) if (a.error) problems.push(`${a.name}: ${a.error}`);
    if (s.note) problems.push(s.note);
    for (const p of problems) add(30, 'problem', {text: p});
    add(6, 'space');

    let busy = s.machines.filter(m => m.jobs.length > 0);
    const rest = s.machines.filter(m => m.jobs.length === 0);
    const qs = s.queues;
    const waitLabels = new Map();
    let waitingJobs = 0;
    for (const j of s.jobs) if (j.status !== 'in_progress') {
        waitingJobs++;
        const k = j.labels || 'any runner';
        waitLabels.set(k, (waitLabels.get(k) || 0) + 1);
    }
    const fixedH = lines.reduce((n, l) => n + l.h, 0);
    const queueH = qs.length === 0 && waitingJobs === 0 ? 0 : headH + Math.min(qs.length, 5) * 22 + (qs.length > 5 ? 20 : 0) + (waitingJobs > 0 ? 22 : 0) + gap;
    const restH = rest.length > 0 ? 30 : 0;
    const perMachine = headH + 24, moreMachinesH = 22;
    const room = maxHeight - 2 * pad - fixedH - queueH - restH - footH;
    let unshown = [];
    const fit = fitCount(busy.length, room, perMachine, moreMachinesH);
    if (fit < busy.length) {
        unshown = busy.slice(fit);
        busy = busy.slice(0, fit);
    }
    const avail = room - busy.length * perMachine - (unshown.length > 0 ? moreMachinesH : 0);
    let left = Math.max(0, Math.floor(avail / rowH));
    // 1 row per busy machine in order while they last, then the rest round by round.
    const quota = new Map();
    for (const mv of busy) {
        quota.set(mv, left > 0 ? 1 : 0);
        if (left > 0) left--;
    }
    for (let more = true; left > 0 && more;) {
        more = false;
        for (const mv of busy) if (left > 0 && quota.get(mv) < mv.jobs.length) {
            quota.set(mv, quota.get(mv) + 1);
            left--;
            more = true;
        }
    }

    const anyOk = s.accounts.some(a => !a.error);
    if (s.takenUtc && busy.length === 0 && unshown.length === 0 && anyOk) add(44, 'nothing', {text: 'Nothing running right now.'});
    for (const mv of busy) {
        let right = count(mv.jobs.length, 'job', 'jobs');
        if (mv.runnersTotal > 0) right += ` · ${mv.runnersOnline}/${mv.runnersTotal} runners online`;
        add(headH, 'machine', {code: mv.code, name: mv.name, right});
        const n = quota.get(mv);
        for (const j of mv.jobs.slice(0, n)) {
            const el = j.startedUtc ? now - j.startedUtc : 0;
            const parts = [];
            if (j.job && j.job !== j.workflow) parts.push(j.job);
            if (where(j)) parts.push(where(j));
            if (stepText(j)) parts.push(stepText(j));
            add(rowH, 'job', {title: `${repoShort(j.repo)} · ${j.workflow}`, elapsed: j.startedUtc ? elapsed(el) : '', level: runLevel(el),
                detail: parts.join(' · '), frac: j.stepCount > 0 && j.stepIndex > 0 ? Math.max(0.04, Math.min(1, (j.stepIndex - 0.5) / j.stepCount)) : null,
                url: j.url});
        }
        const hidden = mv.jobs.length - n;
        if (hidden > 0) add(20, 'more', {text: moreJobsText(hidden, n, mv.name)});
        add(4, 'space');
    }
    if (unshown.length > 0) {
        const jobs = unshown.reduce((n, m) => n + m.jobs.length, 0);
        add(moreMachinesH, 'more', {text: `+${count(unshown.length, 'more machine', 'more machines')} with ${count(jobs, 'job', 'jobs')}`, flush: true});
    }
    if (rest.length > 0)
        add(restH, 'rest', {chips: rest.map(m => ({label: m.code + (m.state === 'offline' ? ' offline' : m.state === 'idle' ? ' idle' : ''), offline: m.state === 'offline'}))});
    if (queueH > 0) {
        add(gap, 'space');
        const o = oldestQueued(s);
        add(headH, 'waitHead', {right: count(queued, 'run queued', 'runs queued') + (o ? ` · oldest ${elapsed(now - o)}` : '')});
        for (const q of qs.slice(0, 5))
            add(22, 'queue', {name: repoShort(q.repo), right: `${thousands(q.count)} · ${q.oldestUtc ? elapsed(now - q.oldestUtc) : ''}`,
                level: queueLevel(q.oldestUtc, now, cfg.queueWarnMinutes, cfg.queueCritMinutes), url: q.url});
        if (qs.length > 5) {
            const others = qs.slice(5).reduce((n, q) => n + q.count, 0);
            add(20, 'queueMore', {text: `+${count(qs.length - 5, 'more repo', 'more repos')} (${thousands(others)} queued)`});
        }
        if (waitingJobs > 0) {
            const parts = [...waitLabels].map(([k, v]) => (waitLabels.size === 1 ? k : `${k} (${v})`));
            add(22, 'waitJobs', {text: `${count(waitingJobs, 'job waits', 'jobs wait')} for a runner: ${parts.join(', ')}`});
        }
    }
    add(footH, 'foot', {text: `${apiText(s)} · refresh every ${pollText(cfg.pollSeconds)}`});
    return lines;
}

export function pollText(sec) {
    return sec % 60 === 0 ? `${sec / 60} min` : `${sec} s`;
}

export const cardHeight = lines => Math.ceil(lines.reduce((n, l) => n + l.h, 0) + 2 * CARD.pad);
