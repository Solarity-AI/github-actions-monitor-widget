// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget Linux tests: run with `gjs -m linux/tests/run.js <png-output-dir>` (see linux/tests/run-docker.sh).
// The same sample org (the invented "acme") and checks as windows/src/TestModes.cs, run against the GNOME port's
// collector with a fake fetcher, plus curl parsing, the token, files, and PNG renders with the real drawing code.
import GLib from 'gi://GLib';
import Cairo from 'cairo';
import System from 'system';
import * as M from '../gnome-extension/ciwidget@solarity-ai/model.js';
import * as G from '../gnome-extension/ciwidget@solarity-ai/github.js';
import * as R from '../gnome-extension/ciwidget@solarity-ai/render.js';

let pass = 0, fail = 0;
function check(name, ok, detail = '') {
    if (ok) pass++;
    else fail++;
    print(`${ok ? 'PASS' : 'FAIL'} ${name}${ok || !detail ? '' : `  -> ${detail}`}`);
}
const eq = (want, got, name) => check(name, want === got, `want ${JSON.stringify(want)}, got ${JSON.stringify(got)}`);

// Runs a promise to its end on a GLib main loop (Gio callbacks need one).
function wait(promise) {
    const loop = new GLib.MainLoop(null, false);
    let result, error;
    promise.then(v => {
        result = v;
        loop.quit();
    }, e => {
        error = e;
        loop.quit();
    });
    loop.run();
    if (error) throw error;
    return result;
}

// ---------------------------------------------------------------- sample data (TestModes.cs)
const NOW = Date.UTC(2026, 0, 15, 12, 0, 0);
const MIN = 60000, DAY = 86400e3;
const T = ms => new Date(ms).toISOString().replace(/\.\d{3}Z$/, 'Z');
const STEPS = ['Set up job', 'Checkout', 'Install', 'Build', 'Test', 'Upload', 'Post Checkout', 'Complete job'];
const SAMPLE_CONFIG = `{ "accounts": [ { "name": "acme", "orgs": ["acme"], "runner_orgs": ["acme"] } ],
  "machines": [ { "name": "Build box", "code": "BB", "runners": ["build-box-*"] },
                { "name": "Mac mini", "code": "MM", "runners": ["mac-mini-*"] },
                { "name": "Lab PC", "code": "LP", "runners": ["lab-pc"] } ],
  "exclude_repos": ["acme/sandbox-*"], "poll_seconds": 30 }`;

const repo = (name, daysAgo, archived) => ({full_name: name, archived, disabled: false, pushed_at: T(NOW - daysAgo * DAY)});
const run = (r, id, name, branch, pr, minAgo, updated) => ({id, name, head_branch: branch, event: pr > 0 ? 'pull_request' : 'push',
    html_url: `https://github.com/${r}/actions/runs/${id}`, status: 'in_progress', created_at: T(NOW - (minAgo + 1) * MIN),
    run_started_at: T(NOW - minAgo * MIN), updated_at: updated, pull_requests: pr > 0 ? [{number: pr}] : []});
const job = (r, id, name, status, runner, minAgo, labels, steps, at) => ({name, status, runner_name: runner || '',
    html_url: `https://github.com/${r}/actions/runs/1/job/${id}`, started_at: status === 'in_progress' ? T(NOW - minAgo * MIN) : null,
    created_at: T(NOW - (minAgo + 1) * MIN), labels,
    steps: steps.map((s, i) => ({name: s, status: i + 1 < at ? 'completed' : i + 1 === at ? 'in_progress' : 'queued'}))});
const runs = (total, ...list) => ({total_count: total, workflow_runs: list});
const queued = minAgo => ({id: 9000 + minAgo, name: 'CI', status: 'queued', created_at: T(NOW - minAgo * MIN)});

// Answers API paths from a table and counts every call, like FakeFetcher.
class FakeFetcher {
    constructor() {
        this.answers = new Map();
        this.calls = [];
        this.prepareError = '';
        this.remaining = 4800;
        this.failAll = 0;
        this.garbage = false;
        this.failPath = new Map();
    }

    async prepare() {
        return this.prepareError;
    }

    async get(path) {
        this.calls.push(path);
        const f = G.newFetch();
        Object.assign(f, {remaining: this.remaining--, limit: 5000, resetUtc: NOW + 40 * MIN});
        if (this.failAll || this.failPath.has(path)) {
            f.status = this.failAll || this.failPath.get(path);
            f.error = f.status === 401 ? 'Bad credentials' : 'Server Error';
            return f;
        }
        if (this.garbage) {
            f.status = 200;
            f.error = 'unreadable answer';
            return f;
        }
        if (!this.answers.has(path)) {
            if (path.includes('/repos?') && !path.includes('&page=1')) {
                f.status = 200;
                f.body = [];
                return f;
            }
            f.status = 404;
            f.error = 'Not Found';
            return f;
        }
        f.status = 200;
        f.body = JSON.parse(JSON.stringify(this.answers.get(path)));   // through real JSON text
        return f;
    }
}

function sampleFetcher() {
    const f = new FakeFetcher(), a = f.answers;
    const web = 'acme/web-app', api = 'acme/api', mob = 'acme/mobile', docs = 'acme/docs';
    a.set('/orgs/acme/repos?type=all&sort=pushed&per_page=100&page=1', [repo(web, 0, false), repo(api, 1, false), repo(mob, 3, false),
        repo('acme/old-site', 400, true), repo('acme/sandbox-1', 2, false), repo(docs, 60, false)]);
    a.set(`/repos/${web}/actions/runs?status=in_progress&per_page=100`, runs(2, run(web, 101, 'CI', 'main', 0, 12, 'u1'),
        run(web, 102, 'E2E', 'feature/login', 4348, 41, 'u1')));
    a.set(`/repos/${web}/actions/runs/101/jobs?filter=latest&per_page=100`, {jobs: [
        job(web, 1, 'build', 'in_progress', 'build-box-1', 12, ['self-hosted', 'build-box'], STEPS, 5),
        job(web, 2, 'lint', 'in_progress', 'build-box-2', 11, ['self-hosted', 'build-box'], STEPS, 3),
        job(web, 3, 'deploy', 'queued', null, 0, ['self-hosted', 'gpu'], [], 0)]});
    a.set(`/repos/${web}/actions/runs/102/jobs?filter=latest&per_page=100`, {jobs: [
        job(web, 4, 'e2e (chrome)', 'in_progress', 'mac-mini-1', 41, ['self-hosted', 'macos'], STEPS, 6),
        job(web, 5, 'unit', 'completed', 'build-box-1', 50, ['self-hosted'], STEPS, 8)]});
    a.set(`/repos/${web}/actions/runs?status=queued&per_page=100`, runs(240, ...Array.from({length: 100}, (_, i) => queued(1 + Math.floor(i / 10)))));
    a.set(`/repos/${web}/actions/runs?status=queued&per_page=100&page=3`, runs(240, ...Array.from({length: 40}, (_, i) => queued(30 + i))));
    a.set(`/repos/${api}/actions/runs?status=in_progress&per_page=100`, runs(1, run(api, 201, 'Release', 'main', 0, 95, 'u1')));
    a.set(`/repos/${api}/actions/runs/201/jobs?filter=latest&per_page=100`, {jobs: [
        job(api, 6, 'publish', 'in_progress', 'build-box-3', 95, ['self-hosted'], STEPS, 4),
        job(api, 7, 'docker', 'in_progress', 'GitHub Actions 12', 20, ['ubuntu-latest'], STEPS, 4)]});
    a.set(`/repos/${api}/actions/runs?status=queued&per_page=100`, runs(3, queued(4), queued(6), queued(7)));
    a.set(`/repos/${mob}/actions/runs?status=in_progress&per_page=100`, runs(1, run(mob, 301, 'iOS', 'main', 0, 3, 'u1')));
    a.set(`/repos/${mob}/actions/runs/301/jobs?filter=latest&per_page=100`, {jobs: [
        job(mob, 8, 'build-ios', 'in_progress', 'mac-mini-2', 3, ['self-hosted', 'macos'], STEPS, 2)]});
    a.set(`/repos/${mob}/actions/runs?status=queued&per_page=100`, runs(0));
    a.set(`/repos/${docs}/actions/runs?status=in_progress&per_page=100`, runs(0));
    a.set(`/repos/${docs}/actions/runs?status=queued&per_page=100`, runs(0));
    a.set('/orgs/acme/actions/runners?per_page=100', {total_count: 6, runners: [
        {name: 'build-box-1', status: 'online', busy: true}, {name: 'build-box-2', status: 'online', busy: true},
        {name: 'build-box-3', status: 'online', busy: true}, {name: 'mac-mini-1', status: 'online', busy: true},
        {name: 'mac-mini-2', status: 'online', busy: true}, {name: 'lab-pc', status: 'offline', busy: false}]});
    return f;
}

function heavy(cfg) {
    const s = {...M.emptySnapshot(), takenUtc: NOW, reposWatched: 31};
    const machines = ['build-box', 'mac-mini', 'lab-pc', 'gpu-rig', 'spare'];
    for (let i = 0; i < 30; i++) {
        s.jobs.push({...M.newJob(), repo: `acme/service-${i % 7}`, workflow: 'CI', job: `test (${i})`, branch: 'main',
            url: `https://github.com/acme/x/actions/runs/${i}`, runner: i % 6 === 5 ? `GitHub Actions ${i}` : `${machines[i % 5]}-${i % 3}`,
            startedUtc: NOW - (i * 13 % 400) * MIN, stepCount: 8, stepIndex: 1 + i % 8, step: STEPS[i % 8]});
    }
    for (let i = 0; i < 12; i++)
        s.queues.push({repo: `acme/queue-${i}`, count: 50 * (i + 1), oldestUtc: NOW - (5 + i * 7) * MIN, url: `https://github.com/acme/queue-${i}/actions`});
    s.queues = M.sortQueues(s.queues);
    s.machines = M.buildMachines(s.jobs, cfg.machines, null);
    s.accounts.push({name: 'acme', error: '', remaining: 3120, limit: 5000, resetUtc: 0, callsLastHour: 0});
    return s;
}

const failed = () => ({...M.emptySnapshot(), takenUtc: NOW,
    accounts: [{name: 'acme', error: 'gh is not signed in as octo-dev', remaining: -1, limit: -1, resetUtc: 0, callsLastHour: 0}]});
// An idle fleet, read at NOW.
const quiet = cfg => ({...M.emptySnapshot(), takenUtc: NOW, reposWatched: 12, machines: M.buildMachines([], cfg.machines, null),
    accounts: [{name: 'acme', error: '', remaining: 4700, limit: 5000, resetUtc: 0, callsLastHour: 0}]});
// A read of every repo at NOW, then rounds at later times in which acme/web-app can't be read.
function oneRepoFails(cfg, ...rounds) {
    const f = sampleFetcher(), k = new G.Collector(cfg, () => f);
    let x = wait(k.round(NOW));
    f.failPath.set('/repos/acme/web-app/actions/runs?status=in_progress&per_page=100', 502);
    for (const t of rounds) x = wait(k.round(t));
    return x;
}
const find = (s, name) => s.machines.find(m => m.name === name);

// ---------------------------------------------------------------- model: names, machines, text
check('glob matches case-insensitively', M.glob('build-box-*', 'Build-Box-12'));
check('glob needs the whole name', !M.glob('build-box-*', 'build-boxer'));
check('glob without * is exact', M.glob('lab-pc', 'lab-pc') && !M.glob('lab-pc', 'lab-pc-2'));
eq(M.OTHER_NAME, M.machineFor('build-box-3', []), 'TC-286 a runner prefix alone is not a machine');
eq(M.OTHER_NAME, M.machineFor('DESKTOP-AB12CD', []), 'TC-287 an unregistered desktop stays private');
eq(M.OTHER_NAME, M.machineFor('spare', []), 'TC-303 never display a 1-word runner name');
eq(M.CLOUD_NAME, M.machineFor('GitHub Actions 7', []), "GitHub's runners go to GitHub cloud");
eq('GH', M.codeFor(M.CLOUD_NAME, []), 'GitHub cloud code');
eq('MM', M.codeFor('mac-mini', []), 'code from 2 words');
eq('SP', M.codeFor('spare', []), 'code from 1 word');
{
    const lab = [{name: 'Lab PC', code: 'LP', patterns: ['lab-pc*']},
        {name: 'Build box', code: '', patterns: ['build-box-*']}, {name: 'Big box', code: '', patterns: ['big-box-*']},
        {name: 'Ghost', code: '', patterns: ['ghost-*']}];
    const clash = ['lab-pc-1', 'build-box-1', 'big-box-1', 'ghost-1', 'GitHub Actions 3'].map(r => ({...M.newJob(), runner: r, startedUtc: NOW}));
    const cm = M.buildMachines(clash, lab, null);
    const codes = cm.map(m => `${m.name}=${m.code}`).join(',');
    check('TC-141 machine codes are unique', new Set(cm.map(m => m.code)).size === cm.length && cm.length === 5, codes);
    check('TC-141 configured and cloud codes are kept', cm.some(m => m.name === 'Lab PC' && m.code === 'LP') && cm.some(m => m.name === M.CLOUD_NAME && m.code === 'GH'), codes);
}
eq('45 s', M.elapsed(45e3), 'elapsed seconds');
eq('12 min', M.elapsed(12.7 * MIN), 'elapsed minutes');
eq('1 h 35 min', M.elapsed(95 * MIN), 'elapsed hours');
eq('2 d 3 h', M.elapsed(51 * 60 * MIN), 'elapsed days');
eq('0 s', M.elapsed(-5000), 'elapsed never negative');
eq('1 job', M.count(1, 'job', 'jobs'), 'count singular');
eq('1,234 jobs', M.count(1234, 'job', 'jobs'), 'count plural with separator');
eq('1.2k', M.short(1234), 'short count');
eq('579', M.short(579), 'short count under 1,000');
eq('12k', M.short(12345), 'short count over 10,000');
eq(0, M.queueLevel(NOW - 5 * MIN, NOW, 10, 30), 'queue 5 min is fine');
eq(1, M.queueLevel(NOW - 15 * MIN, NOW, 10, 30), 'queue 15 min warns');
eq(2, M.queueLevel(NOW - 45 * MIN, NOW, 10, 30), 'queue 45 min is critical');
eq(0, M.queueLevel(0, NOW, 10, 30), 'no queue time is fine');
eq(2, M.runLevel(7 * 3600e3), 'a 7 h job looks stuck');

// ---------------------------------------------------------------- config
const ex = M.parseConfig(M.EXAMPLE);
eq(1, ex.accounts.length, 'example has 1 account');
check('example account with no repos watches its own recent repos', ex.accounts[0].auto);
eq(1, ex.machines.length, 'example has 1 machine rule');
const clamp = M.parseConfig('{"poll_seconds": 1, "max_calls_per_hour": 99999, "queue_warn_minutes": 20, "queue_crit_minutes": 5, "machines": [{"name": "x", "code": "ABCD"}]}');
eq(10, clamp.pollSeconds, 'poll interval at least 10 s');
eq(4500, clamp.maxCallsPerHour, 'hourly cap at most 4,500');
eq(20, clamp.queueCritMinutes, 'critical wait never under the warning');
eq('ABC', clamp.machines[0].code, 'machine code cut to 3 letters');
eq(1, clamp.accounts.length, 'no accounts means the default account');
eq(120, M.parseConfig(M.withPollSeconds(SAMPLE_CONFIG, 120)).pollSeconds, 'TC-143 menu interval replaces poll_seconds');
eq(300, M.parseConfig(M.withPollSeconds('{ "orgs": [] }', 300)).pollSeconds, 'TC-144 menu interval is added when the config has none');
eq(60, M.parseConfig(M.withPollSeconds('{}', 60)).pollSeconds, 'TC-145 menu interval works on an empty config');
eq(600, M.parseConfig(M.withPollSeconds(M.EXAMPLE, 600)).pollSeconds, 'TC-146 menu interval works on the example config');
eq(M.parseConfig(SAMPLE_CONFIG).accounts.length, M.parseConfig(M.withPollSeconds(SAMPLE_CONFIG, 60)).accounts.length, 'TC-147 menu interval keeps the rest of the config');
eq(46, M.parseConfig('{"poll_seconds": 45.7}').pollSeconds, 'TC-282 a decimal poll_seconds rounds (45.7 -> 46)');
eq(45, M.parseConfig('{"poll_seconds": 44.5}').pollSeconds, 'TC-282 a half rounds away from zero (44.5 -> 45)');
eq(600, M.parseConfig('{"poll_seconds": 1e20}').pollSeconds, 'TC-282 a huge poll_seconds is clamped to 600');
eq(30, M.parseConfig('{"poll_seconds": true}').pollSeconds, 'TC-282 true is no number: the default 30 s stays');
for (const old of ['1e2', '45.5', '"45"', 'null', '-5', '"a\\"b"', 'false']) {
    const w = M.withPollSeconds(`{"poll_seconds": ${old}, "orgs": []}`, 60);
    check(`TC-283 Refresh every replaces poll_seconds ${old}`, M.parseConfig(w).pollSeconds === 60 && w.indexOf('poll_seconds') === w.lastIndexOf('poll_seconds') && w.includes('"orgs": []'), w);
}
check('TC-284 machine names sort lower-cased, code unit by code unit (B-x, B_x, Bz)', M.cmpName('B-x', 'B_x') < 0 && M.cmpName('B_x', 'Bz') < 0 && M.cmpName('lab', 'LAB') === 0);
eq('e\u0301ab', M.firstChars('e\u0301abc', 3), 'TC-285 a code keeps the accent on its letter');
eq(JSON.stringify(['e\u0301', 'a']), JSON.stringify(M.graphemes('e\u0301a', true)), 'TC-285 without Intl.Segmenter an accent stays with its letter');
eq(JSON.stringify(['\u{1F468}\u200d\u{1F4BB}', 'x']), JSON.stringify(M.graphemes('\u{1F468}\u200d\u{1F4BB}x', true)), 'TC-285 without Intl.Segmenter a joined emoji stays whole');
check('TC-148 About has a version and a link', M.VERSION.length > 0 && M.HOME_URL.startsWith('https://github.com/'));
check("TC-277 the menu's brand line says by Solarity AI and opens solarityai.com", M.BRAND_TEXT === 'by Solarity AI · solarityai.com' && M.BRAND_URL === 'https://solarityai.com');
const cfg = M.parseConfig(SAMPLE_CONFIG);
check('exclude patterns', M.excluded(cfg, 'acme/sandbox-1') && !M.excluded(cfg, 'acme/web-app'));
let threw = false;
try {
    M.parseConfig('{ not json');
} catch {
    threw = true;
}
check('a broken config file throws for Load to report', threw);
{
    const kept = M.configFromText('{ not json', cfg);
    check('a broken config keeps the last good one and says why', kept.accounts[0].name === 'acme' && kept.error.includes('still using the last good config'), kept.error);
    const g = M.parseConfig('{"accounts": [{"name": "corp", "api": "https://ghe.acme.test/api/v3/", "token_env": "CORP_TOKEN", "repos": ["corp/app"]}]}');
    check('account keys: api without the trailing /, token_env, repos turn auto off',
        g.accounts[0].api === 'https://ghe.acme.test/api/v3' && g.accounts[0].tokenEnv === 'CORP_TOKEN' && !g.accounts[0].auto, JSON.stringify(g.accounts[0]));
}

// A rename in Machines must flow through to both the visible card and the pill's spoken text.
{
    const old = M.parseConfig(JSON.stringify({accounts: [{name: 'Previous', runner_orgs: ['acme']}],
        machines: [{name: 'Previous PC', code: 'ZZ', runners: ['build-team-*']}]}));
    const fleet = {machines: [
        {name: 'Studio', former: ['Previous'], ssh: 'work-room', os: 'macOS', code: 'ST', runners: ['metal-agent']},
        {name: 'Desk', seat: 'desk-local', os: 'Windows', code: 'DK'},
    ], runnerSources: ['orgs/ACME', 'repos/acme/app', 'orgs/extra', 'repos/../unsafe', 'https://bad.example']};
    const merged = M.applyFleet(old, fleet);
    eq('Previous', merged.accounts[0].name, 'TC-301 account names stay unchanged');
    eq('acme,extra', merged.accounts[0].runnerOrgs.join(','), 'TC-301 runner sources combine without duplicates');
    eq('acme/app', merged.accounts[0].runnerRepos.join(','), 'TC-301 invalid source paths are skipped');
    eq('Studio', M.machineFor('build-team-8', merged.machines), 'TC-301 existing CI globs follow the host rename');
    eq('Studio', M.machineFor('metal-agent-1', merged.machines), 'TC-301 fleet prefixes match literally');
    eq('Studio', M.machineFor('previous-docker', merged.machines), 'TC-301 former name at a token boundary');
    eq('Desk', M.machineFor('metal-agent-1', merged.machines, 'desk-local'), 'TC-301 registration field wins over prefix');
    eq('Studio', M.machineFor('x', merged.machines, '', [{name: 'host:work-room'}]), 'TC-301 registration alias label');
    eq(M.OTHER_NAME, M.machineFor('previously', merged.machines), 'TC-303 a partial token cannot identify a host');
    eq(M.OTHER_NAME, M.machineFor('x', merged.machines, '', ['Studio', 'Desk']), 'TC-303 conflicting labels stay unknown');
    const macs = M.applyFleet(old, {machines: [...fleet.machines, {name: 'Studio 2', os: 'Darwin'}]});
    eq(M.OTHER_NAME, M.machineFor('isolated', macs.machines, '', ['self-hosted', 'macOS']), 'TC-303 2 Macs are ambiguous');
    const registrations = [
        {name: 'mobile-host', status: 'online', busy: true, labels: [{name: 'self-hosted'}, {name: 'macOS'}, {name: 'ARM64'}]},
        {name: 'phone-ci-1', status: 'online', labels: [{name: 'machine=previous'}]},
        {name: 'phone-ci-2', status: 'offline', machine: 'Previous'},
        {name: 'inactive', status: 'offline', machine: 'Desk'},
        {name: 'stray-1', status: 'online'}, {name: 'stray-2', status: 'offline'},
    ];
    const snap = {...M.emptySnapshot(), takenUtc: NOW, jobs: [
        {...M.newJob(), runner: 'mobile-host', workflow: 'CI mobile-host', job: 'test PHONE-CI-2', branch: 'Previous', step: 'stray-1', stepCount: 1},
        {...M.newJob(), status: 'queued', labels: 'self-hosted,macOS', createdUtc: NOW - 7 * MIN},
        {...M.newJob(), status: 'queued', labels: 'self-hosted,ARM64', createdUtc: NOW - 2 * MIN},
        {...M.newJob(), status: 'queued', labels: 'stray-2', createdUtc: NOW - MIN},
    ]};
    snap.machines = M.buildMachines(snap.jobs, merged.machines, registrations);
    eq('Studio,Desk,Unknown machine,Waiting for a runner', snap.machines.map(m => m.name).join(','), 'TC-302 1 row per host including idle machines and waiting jobs');
    const rows = M.cardLines(snap, merged, NOW), hosts = rows.filter(l => l.kind === 'machine');
    eq('2 of 3 online · 1 busy · 2 queued · oldest 7 min', hosts[0].detail, 'TC-302 registration counts and oldest queued job');
    eq('Needs attention', hosts[1].right, 'TC-302 0 online needs attention');
    eq('1 of 2 online · 0 busy · 0 queued · oldest 0 min', hosts[2].detail, 'TC-303 unknown registrations are counted even without a running job');
    eq('0 jobs starting · 1 queued · oldest 1 min', hosts[3].detail, 'TC-308 unassigned queued job goes to Waiting for a runner');
    check('TC-303 pill names the unknown machine group when unmatched registrations exist', M.buildCells(snap, merged, NOW).some(c => c.code === 'Unknown'));
    const output = (JSON.stringify(rows) + M.accessibleText(M.buildCells(snap, merged, NOW))).toLowerCase();
    check('TC-304 no registration or obsolete host name in rendered text',
        !['previous', ...registrations.map(r => r.name)].some(n => output.includes(n)), output);

    // TC-307..310: starting/queued runner-less jobs, GitHub-hosted labels without runner_name, and repo runner auto-discovery.
    const poolRunners = [
        {id: 1, name: 'studio-1', scope: 'acme/', status: 'online', labels: ['self-hosted', 'shared-pool']},
        {id: 2, name: 'desk-1', scope: 'acme/', status: 'online', labels: ['self-hosted', 'shared-pool']},
    ];
    const startJob = {...M.newJob(), repo: 'acme/api', status: 'in_progress', runner: '', runnerId: 0, labels: 'self-hosted,shared-pool', startedUtc: NOW - MIN};
    const m307 = M.buildMachines([startJob], merged.machines, poolRunners);
    eq(M.WAITING_NAME, startJob.machine, 'TC-307 starting job without runner goes to Waiting for a runner');
    check('TC-307 starting job without runner never creates Unknown machine', !m307.some(m => m.name === M.OTHER_NAME) && !m307.find(m => m.name === M.WAITING_NAME).attention);
    // A machine running a job is online even when no runner list could be read (0 of 0): never Needs attention.
    const onStudio = {...M.newJob(), repo: 'acme/api', status: 'in_progress', runner: 'studio-1', runnerId: 1, labels: 'self-hosted', startedUtc: NOW - 2 * MIN};
    const busyNoList = M.buildMachines([onStudio], merged.machines, []).find(m => m.jobs.length === 1);
    check('a machine running a job never needs attention, even with 0 runners read', busyNoList && busyNoList.runnersTotal === 0 && !busyNoList.attention, JSON.stringify(busyNoList && {name: busyNoList.name, attention: busyNoList.attention}));
    const offStudio = [{id: 1, name: 'studio-1', scope: 'acme/', status: 'offline', labels: ['self-hosted']}];
    const busyAllOff = M.buildMachines([onStudio], merged.machines, offStudio).find(m => m.jobs.length === 1);
    check('a machine whose listed runners are all offline still needs attention, even with a job shown running', busyAllOff && busyAllOff.runnersTotal === 1 && busyAllOff.attention, JSON.stringify(busyAllOff && {name: busyAllOff.name, total: busyAllOff.runnersTotal, attention: busyAllOff.attention}));
    const p307 = M.buildCells({...M.emptySnapshot(), takenUtc: NOW, jobs: [startJob], machines: m307}, merged, NOW);
    check('TC-307 pill shows Waiting 1 and no Unknown', p307.some(c => c.code === 'Waiting' && c.value === '1') && !p307.some(c => c.code === 'Unknown'));

    const qShared = {...M.newJob(), repo: 'acme/api', status: 'queued', runner: '', runnerId: 0, labels: 'self-hosted,shared-pool', createdUtc: NOW - 5 * MIN};
    const qConflict = {...M.newJob(), repo: 'acme/api', status: 'queued', runner: '', runnerId: 0, labels: 'Studio,Desk', createdUtc: NOW - 2 * MIN};
    const m308 = M.buildMachines([qShared, qConflict], merged.machines, poolRunners);
    eq(M.WAITING_NAME, qShared.machine, 'TC-308 queued shared-pool job goes to Waiting for a runner');
    eq(M.WAITING_NAME, qConflict.machine, 'TC-308 queued conflicting-label job goes to Waiting for a runner');
    const p308 = M.buildCells({...M.emptySnapshot(), takenUtc: NOW, jobs: [qShared, qConflict], machines: m308}, merged, NOW);
    check('TC-308 queued-only waiting jobs add neither Waiting nor Unknown to the pill', !p308.some(c => c.code === 'Waiting' || c.code === 'Unknown'));

    const cloudJobs = ['ubuntu-latest', 'ubuntu-24.04', 'windows-2025', 'macos-15', 'ubuntu-slim', 'self-hosted,ubuntu-24.04'].map(labels =>
        ({...M.newJob(), repo: 'acme/api', status: 'queued', runner: '', runnerId: 0, labels, createdUtc: NOW - MIN}));
    M.buildMachines(cloudJobs, merged.machines, poolRunners);
    check('TC-309 GitHub-hosted labels without runner_name resolve to GitHub cloud', cloudJobs.slice(0, 5).every(j => j.machine === M.CLOUD_NAME));
    eq(M.WAITING_NAME, cloudJobs[5].machine, 'TC-309 self-hosted plus ubuntu-24.04 stays self-hosted');

    const autoCfg = M.applyFleet(M.parseConfig(JSON.stringify({accounts: [{name: 'acme', orgs: ['acme'], runner_orgs: ['acme']}], machines: []})),
        {machines: [{name: 'Studio', code: 'ST', os: 'macOS', runners: ['studio-']}, {name: 'Desk', code: 'DK', os: 'Linux', runners: ['desk-']}]});
    const autoFake = new FakeFetcher();
    autoFake.answers.set('/orgs/acme/repos?type=all&sort=pushed&per_page=100&page=1', [repo('acme/mobile', 0, false), repo('acme/empty', 0, false)]);
    autoFake.answers.set('/orgs/acme/actions/runners?per_page=100', {total_count: 1, runners: [{id: 2, name: 'desk-1', os: 'Linux', status: 'online', busy: false, labels: [{name: 'self-hosted'}, {name: 'Linux'}]}]});
    autoFake.answers.set('/repos/acme/mobile/actions/runs?status=in_progress&per_page=100', runs(1, run('acme/mobile', 501, 'Mobile CI', 'main', 0, 5, 'u1')));
    autoFake.answers.set('/repos/acme/mobile/actions/runs/501/jobs?filter=latest&per_page=100', {jobs: [
        {...job('acme/mobile', 1501, 'android-test', 'in_progress', 'mobile-ci-1', 5, ['self-hosted', 'mobile-tag'], [], 0), runner_id: 25},
        job('acme/mobile', 1502, 'android-lint', 'queued', null, 2, ['self-hosted', 'mobile-tag'], [], 0),
    ]});
    autoFake.answers.set('/repos/acme/mobile/actions/runs?status=queued&per_page=100', runs(0));
    autoFake.answers.set('/repos/acme/mobile/actions/runners?per_page=100', {total_count: 1, runners: [
        {id: 25, name: 'mobile-ci-1', os: 'macOS', status: 'online', busy: true, labels: [{name: 'self-hosted'}, {name: 'macOS'}, {name: 'mobile-tag'}]},
    ]});
    autoFake.answers.set('/repos/acme/empty/actions/runs?status=in_progress&per_page=100', runs(1, run('acme/empty', 502, 'Check', 'main', 0, 1, 'u1')));
    autoFake.answers.set('/repos/acme/empty/actions/runs/502/jobs?filter=latest&per_page=100', {jobs: [
        job('acme/empty', 1503, 'wait', 'queued', null, 1, ['self-hosted', 'unregistered-tag'], [], 0),
    ]});
    autoFake.answers.set('/repos/acme/empty/actions/runs?status=queued&per_page=100', runs(0));
    autoFake.answers.set('/repos/acme/empty/actions/runners?per_page=100', {total_count: 0, runners: []});
    const autoCol = new G.Collector(autoCfg, () => autoFake);
    const autoSnap = wait(autoCol.round(NOW));
    const st310 = find(autoSnap, 'Studio');
    check('TC-310 auto-discovered repo runner matches both running and queued jobs to the only Mac',
        st310 && st310.jobs.length === 1 && st310.queued === 1 && st310.runnersOnline === 1 && !find(autoSnap, M.OTHER_NAME));
    const before310 = autoFake.calls.length;
    wait(autoCol.round(NOW + 15e3));
    const second310 = autoFake.calls.slice(before310);
    check('TC-310 discovered and empty repo runner lists respect cooldowns on the next round',
        !second310.includes('/repos/acme/mobile/actions/runners?per_page=100') && !second310.includes('/repos/acme/empty/actions/runners?per_page=100'));
}

// ---------------------------------------------------------------- collector on the invented org
{
    const shared = M.parseConfig(JSON.stringify({
        accounts: [{name: 'work', runner_repos: ['acme/a', 'acme/b']}, {name: 'lab', runner_repos: ['acme/a']}],
        machines: [{name: 'Desk'}, {name: 'Studio'}],
    }));
    const fake = new FakeFetcher();
    const registration = {name: 'shared-agent', id: 11, status: 'online', busy: true};
    fake.answers.set('/repos/acme/a/actions/runners?per_page=100', {runners: [{...registration, machine: 'Desk'}]});
    fake.answers.set('/repos/acme/b/actions/runners?per_page=100', {runners: [{...registration, machine: 'Studio'}]});
    const collector = new G.Collector(shared, () => fake);
    for (const account of collector.accounts) wait(account.readRunners(NOW));
    const snap = collector.build(NOW);
    eq('1,1', snap.machines.map(m => m.runnersTotal).join(','), 'TC-306 same id and name in 2 repos count twice, same source across accounts once');
    const jobs = ['ACME/B', 'acme/a', 'acme/c'].map(repo => ({...M.newJob(), repo, runnerId: 11, runner: registration.name}));
    M.buildMachines(jobs, shared.machines, collector.accounts[0].runners);
    eq('Studio,Desk,Unknown machine', jobs.map(j => j.machine).join(','), 'TC-306 a runner id identifies a host only within its scope');
}
{
    const fake = sampleFetcher(), id = 320;
    const queuedRun = {...run('acme/mobile', id, 'Build', 'main', 0, 12, 'u1'), status: 'queued'};
    fake.answers.set('/repos/acme/mobile/actions/runs?status=queued&per_page=100', runs(1, queuedRun));
    fake.answers.set('/repos/acme/mobile/actions/runs/320/jobs?filter=latest&per_page=100', {jobs: [
        job('acme/mobile', 41, 'unit', 'queued', '', 6, ['self-hosted', 'mobile-tag'], [], 0),
        job('acme/mobile', 42, 'deploy', 'queued', '', 3, ['self-hosted', 'mobile-tag'], [], 0),
        job('acme/mobile', 43, 'race', 'in_progress', 'other', 3, ['mobile-tag'], [], 0),
    ]});
    const list = fake.answers.get('/orgs/acme/actions/runners?per_page=100');
    list.runners[3].labels = [{name: 'self-hosted'}, {name: 'mobile-tag'}];
    const snap = wait(new G.Collector(cfg, () => fake).round(NOW));
    eq(2, find(snap, 'Mac mini').queued, 'TC-305 1 queued workflow contains 2 jobs for the same machine');
    eq(244, M.queuedCount(snap), 'TC-305 workflow totals are separate from machine job counts');
    eq(6, M.runningCount(snap), 'TC-305 an in-progress job from a racing queued workflow is not counted twice');
    check('TC-305 missing job details are explicit', snap.partialQueue && M.cardLines(snap, cfg, NOW).some(l => l.text?.includes('incomplete')));
    const denied = '/repos/acme/mobile/actions/runs/320/jobs?filter=latest&per_page=100', again = new G.Collector(cfg, () => fake);
    const all = wait(again.round(NOW)).jobs.length;
    fake.failPath.set(denied, 502);
    const failed = wait(again.round(NOW + 61e3));
    check('TC-324 a queued run whose job list fails keeps its last jobs, marked old',
        failed.partialQueue && failed.jobs.length === all && failed.jobs.filter(j => j.old && j.readUtc === NOW).length === 2, `${failed.jobs.length} of ${all}`);
    fake.failPath.set(denied, 403);
    const refused = wait(again.round(NOW + 122e3));
    check('TC-305 a denied job list keeps run totals without guesses', refused.partialQueue && M.queuedCount(refused) === M.queuedCount(failed) && refused.jobs.length === all - 2);
}
const f = sampleFetcher();
const col = new G.Collector(cfg, () => f);
const s = wait(col.round(NOW));
const calls1 = f.calls.length;
eq(4, s.reposWatched, 'archived and excluded repos are skipped');
eq(6, M.runningCount(s), '6 jobs running');
eq(7, s.jobs.length, 'plus 1 job waiting for a runner; completed jobs dropped');
eq(243, M.queuedCount(s), 'queued runs summed over repos');
eq('web-app', s.queues.length > 0 ? M.repoShort(s.queues[0].repo) : '', 'longest wait first');
eq(NOW - 69 * MIN, s.queues[0].oldestUtc, 'oldest queued run read from the last page');
check('the last queue page is fetched', f.calls.includes('/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=3'));
check('excluded repo never called', !f.calls.some(p => p.includes('sandbox')));
{
    const bb = find(s, 'Build box'), mm = find(s, 'Mac mini'), lp = find(s, 'Lab PC'), gh = find(s, M.CLOUD_NAME);
    eq(3, bb ? bb.jobs.length : -1, 'Build box runs 3 jobs');
    eq(2, mm ? mm.jobs.length : -1, 'Mac mini runs 2 jobs');
    eq('offline', lp ? lp.state : '', 'Lab PC offline from the runner list');
    eq(1, gh ? gh.jobs.length : -1, "1 job on GitHub's cloud");
    eq(M.CLOUD_NAME, s.machines[s.machines.length - 1].name, 'GitHub cloud listed last');
    eq('api', bb && bb.jobs.length > 0 ? M.repoShort(bb.jobs[0].repo) : '', 'longest-running job first');
    const e2e = s.jobs.find(j => j.job === 'e2e (chrome)');
    eq(4348, e2e ? e2e.pr : 0, 'pull request number kept');
    eq('step 6/8 Upload', e2e ? M.stepText(e2e) : '', 'running step and count');
    eq('PR 4348', e2e ? M.where(e2e) : '', 'where says the PR');
    eq(4800 - (calls1 - 1), s.accounts[0].remaining, 'API calls left from the last answer');
}
{
    const s2 = wait(col.round(NOW + 10e3));
    const second = f.calls.slice(calls1);
    check('unchanged runs: job lists not read again', !second.some(p => p.includes('/jobs?')), second.join(' '));
    check('repo list kept for 10 min', !second.some(p => p.startsWith('/orgs/acme/repos')));
    check('a cold repo is not checked every round', !second.some(p => p.includes('acme/docs')));
    eq(6, M.runningCount(s2), 'same jobs on the second round');
    f.answers.set('/repos/acme/mobile/actions/runs?status=in_progress&per_page=100', runs(1, run('acme/mobile', 301, 'iOS', 'main', 0, 3, 'u2')));
    const before = f.calls.length;
    wait(col.round(NOW + 20e3));
    check("a changed run's jobs are read again", f.calls.slice(before).includes('/repos/acme/mobile/actions/runs/301/jobs?filter=latest&per_page=100'));
}

// Budget: slowed under 1,000 left, paused under 200 until the reset.
{
    const b = new G.Budget();
    const low = {...G.newFetch(), status: 200, remaining: 900, limit: 5000, resetUtc: NOW + 30 * MIN};
    b.record(low, NOW);
    eq(1, b.level(NOW, 900), 'under 1,000 calls left slows down');
    low.remaining = 150;
    b.record(low, NOW);
    eq(2, b.level(NOW, 900), 'under 200 calls left pauses');
    eq(1, b.level(NOW + 31 * MIN, 900), 'the pause ends at the reset');
    const b2 = new G.Budget();
    for (let i = 0; i < 5; i++) b2.record({...G.newFetch(), status: 200, remaining: 4000}, NOW);
    b2.record({...G.newFetch(), status: 200, fromCache: true}, NOW);
    eq(5, b2.lastHour(NOW), 'a 304 costs no call');
    eq(1, b2.level(NOW, 5), 'the hourly cap slows down');
    eq(0, b2.lastHour(NOW + 61 * MIN), 'calls older than 1 h drop out');
}

// A paused account makes no calls; a missing token is reported.
{
    const dead = sampleFetcher();
    dead.prepareError = 'gh is not signed in as octo-dev';
    const ds = wait(new G.Collector(cfg, () => dead).round(NOW));
    eq(0, dead.calls.length, 'no token: no calls');
    eq('acme: gh is not signed in as octo-dev', M.firstError(ds), 'no token: the reason is shown');
    const poor = sampleFetcher();
    poor.remaining = 150;
    const pc = new G.Collector(cfg, () => poor);
    wait(pc.round(NOW));
    const pcalls = poor.calls.length;
    const ps = wait(pc.round(NOW + 30e3));
    eq(pcalls, poor.calls.length, 'paused: no calls until the reset');
    eq('Paused until the API limit resets', ps.note, 'paused: the card says why');
    eq(300, pc.nextDelaySec(NOW + 30e3), 'paused: 5 min between rounds');
    eq(30, col.nextDelaySec(NOW), 'normal: the configured interval');
}

// The age limit is the wait the widget chose plus 2 minutes; a planned pause is neutral, red stays for a real fault.
let pausedSnap;
{
    const from = (x, set) => {
        Object.assign(x, set);
        return new G.Collector(cfg, () => x);
    };
    const cells = (x, sec) => M.buildCells(x, cfg, NOW + sec * 1000);
    const old = (x, sec) => cells(x, sec)[0].code === 'Old CI data';
    const until = `until ${M.clock(NOW + 40 * MIN)}`;
    const p311 = pausedSnap = wait(from(sampleFetcher(), {remaining: 150}).round(NOW));
    const c311 = cells(p311, 300);
    check('TC-311 a planned pause of 300 s is not red and keeps its numbers', p311.waitSec === 300 && c311[0].level === 0 && c311[0].value === '6' && c311[c311.length - 1].value === '243', JSON.stringify(c311));
    check('TC-311 the pill says until when, neutral', c311.some(c => c.kind === 'pause' && c.code === 'Paused' && c.value === until && c.level === 0 && c.spoken === `paused ${until}`), JSON.stringify(c311));
    const l311 = M.cardLines(p311, cfg, NOW + 300e3);
    check("TC-311 the card's pause line is neutral", l311.some(l => l.kind === 'note' && l.text === `Paused ${until} to save the API limit`) && !l311.some(l => l.kind === 'problem' && l.text.includes('aused')));
    const late = from(sampleFetcher(), {remaining: 150});
    wait(late.round(NOW));
    eq(NOW + 44 * MIN, late.build(NOW + 39 * MIN).pausedUntil, 'TC-311 a reset before the next round: paused until that round');
    const s312 = wait(from(sampleFetcher(), {remaining: 900}).round(NOW));
    check('TC-312 a slowed round of 174 s is not old', s312.waitSec === 120 && !old(s312, 174) && !s312.pausedUntil && !cells(s312, 0).some(c => c.kind === 'pause'));
    const s313 = wait(from(sampleFetcher(), {}).round(NOW));
    check('TC-313 a real stop is old data 2 min after the planned wait', s313.waitSec === 30 && !old(s313, 150) && old(s313, 151) && !old(s312, 240) && old(s312, 241) && !old(p311, 420) && old(p311, 421));
    const r314 = sampleFetcher();
    const k314 = from(r314, {failAll: 401, remaining: 59});   // GitHub's anonymous budget comes with a 401
    for (const sec of [0, 300]) {
        const x = wait(k314.round(NOW + sec * 1000));
        const t = cells(x, sec)[0];
        check(`TC-314 a refused sign-in is red, not a pause (${sec} s)`, t.value === '!' && t.level === 2 && !x.pausedUntil && M.firstError(x).includes('refused the token'), M.firstError(x));
    }
    Object.assign(r314, {failAll: 0, remaining: 4000});
    eq('', M.firstError(wait(k314.round(NOW + 600e3))), 'TC-314 a new sign-in is read at the next round');
}

// The hourly cap (#346), with a made-up clock and made-up answers. Every answer takes 0.2 s; in each round the lists and
// jobs of the first `busy` repos are changed (3 calls each), and everything else is "not changed" after its first read.
class BusyGitHub {
    constructor(repos, busy) {
        Object.assign(this, {repos, busy, now: NOW, stamps: [], seen: new Set(), read: new Set()});
    }

    async prepare() {
        return '';
    }

    async get(path) {
        this.now += 200;
        const f = G.newFetch();
        Object.assign(f, {status: 200, remaining: 4800, limit: 5000, resetUtc: this.now + 40 * MIN});
        const n = Number(/\/repos\/acme\/r(\d+)\//.exec(path)?.[1] ?? 0), name = `acme/r${n}`;
        if (n) this.read.add(n);
        f.fromCache = this.seen.has(path) && !(n >= 1 && n <= this.busy);
        this.seen.add(path);
        if (!f.fromCache) this.stamps.push(this.now);
        if (path.startsWith('/orgs/')) f.body = Array.from({length: this.repos}, (_, i) => repo(`acme/r${i + 1}`, 0, false));
        else if (path.includes('/jobs?')) f.body = {total_count: 1, jobs: [job(name, n, 'build', 'in_progress', 'build-box-1', 5, ['self-hosted'], STEPS, 3)]};
        else if (path.includes('status=in_progress')) f.body = n <= this.busy ? runs(1, run(name, n, 'CI', 'main', 0, 5, `u${this.now}`)) : runs(0);
        else f.body = path.includes('/runners?') ? {total_count: 0, runners: []} : runs(0);
        return f;
    }

    // The most calls in any 60 minutes.
    peak() {
        let most = 0;
        for (let i = 0, from = 0; i < this.stamps.length; i++) {
            while (this.stamps[i] - this.stamps[from] >= 3600e3) from++;
            most = Math.max(most, i - from + 1);
        }
        return most;
    }
}

const capConfig = cap => M.parseConfig(`{"accounts": [{"name": "acme", "orgs": ["acme"]}], "machines": [{"name": "Build box", "code": "BB", "runners": ["build-box-*"]}], "max_calls_per_hour": ${cap}}`);

// Rounds as the widget runs them, for this many minutes: the waits, and whether the pill was ever red or old.
function busyRounds(gh, cap, minutes, old = null) {
    const c = capConfig(cap), collector = new G.Collector(c, () => gh, old), end = gh.now + minutes * MIN;
    const waits = [];
    let red = false, last;
    collector.clock = () => gh.now;
    while (gh.now < end) {
        last = wait(collector.round(gh.now));
        const sec = collector.nextDelaySec(gh.now);
        waits.push(sec);
        for (const at of [gh.now, gh.now + sec * 1000]) red ||= M.buildCells(last, c, at).some(x => x.value === '!' || x.code === 'Old CI data') || M.cardLines(last, c, at).some(l => l.kind === 'problem');
        gh.now += sec * 1000;
    }
    return {collector, waits, red, last};
}

for (const cap of [60, 300, 900]) {
    const gh = new BusyGitHub(20, 5), r = busyRounds(gh, cap, 240);
    check(`TC-315 a busy hour stays at or under a cap of ${cap}`, gh.peak() <= cap, `${gh.peak()} calls in 60 minutes`);
    check(`TC-315 the calls are used, not saved up, at a cap of ${cap}`, gh.peak() >= cap / 2 && r.waits.length >= 4 * cap / 30, `${gh.peak()} calls, ${r.waits.length} rounds in 4 hours`);
    check(`TC-315 the widget's own wait is never red at a cap of ${cap}`, !r.red);
}
{
    const quiet = new BusyGitHub(20, 1), r316 = busyRounds(quiet, 900, 180);
    check('TC-316 under the cap every wait is the configured 30 s', r316.waits.every(x => x === 30) && r316.last.note === '', `${Math.max(...r316.waits)} s, ${r316.last.note}`);
    const r316b = busyRounds(new BusyGitHub(20, 5), 900, 10);
    check('TC-316 a busy account starts at the configured 30 s too', r316b.waits.every(x => x === 30), r316b.waits.join(' '));
    const free = new BusyGitHub(20, 0), r317 = busyRounds(free, 60, 180);
    check('TC-317 answers that cost no call keep the configured wait at the smallest cap', r317.waits.every(x => x === 30) && free.peak() <= 60, `${Math.max(...r317.waits)} s, ${free.peak()} calls`);
    const big = new BusyGitHub(100, 0), r318 = busyRounds(big, 60, 1);
    check('TC-318 a first round bigger than the cap stops at the cap, is not red and says why', big.peak() === 60 && !r318.red && r318.last.partialQueue && r318.last.note === 'Slowed down to save the API limit', `${big.peak()} calls, ${r318.last.note}`);
    busyRounds(big, 60, 300, r318.collector);
    check('TC-318 the next rounds read the other repos, inside the cap', big.read.size === 100 && big.peak() <= 60, `${big.read.size} repos, ${big.peak()} calls`);
    const edit = new BusyGitHub(20, 5), before = busyRounds(edit, 60, 1).collector, r319 = busyRounds(edit, 60, 1, before);
    check('TC-319 a changed config keeps the count of the last hour', edit.peak() <= 60 && !r319.red, `${edit.peak()} calls`);
    const out = sampleFetcher(), k320 = new G.Collector(capConfig(60), () => out);
    wait(k320.round(NOW));
    out.failAll = 401;
    const calls320 = out.calls.length;
    for (let i = 1; i <= 20; i++) wait(k320.round(NOW + (60 + i) * MIN));
    const refused320 = out.calls.length - calls320;
    out.failAll = 0;
    check('TC-320 a refused sign-in costs 1 call a round, so the cap has room for the next sign-in', refused320 === 20 && !M.firstError(wait(k320.round(NOW + 81 * MIN))), `${refused320} calls`);
}

// A server that fails or answers garbage is an error, never "nothing running".
for (const [what, setup] of [['a 500 on every call', x => (x.failAll = 500)], ['unreadable JSON', x => (x.garbage = true)]]) {
    const bad = sampleFetcher();
    setup(bad);
    const bs = wait(new G.Collector(cfg, () => bad).round(NOW));
    const cells = M.buildCells(bs, cfg, NOW);
    check(`${what}: the account shows an error`, M.firstError(bs).startsWith('acme: could not list the repos of acme'), M.firstError(bs));
    check(`${what}: the pill shows ! and an unknown queue`, cells[0].value === '!' && cells[cells.length - 1].value === M.UNKNOWN, M.accessibleText(cells));
    check(`${what}: the card never says nothing is running`, !M.cardLines(bs, cfg, NOW).some(l => l.kind === 'nothing'));
}
{
    // A repo whose run list fails after a good round keeps the repo marked unreadable.
    const part = sampleFetcher();
    const pcol = new G.Collector(cfg, () => part);
    wait(pcol.round(NOW));
    part.failPath.set('/repos/acme/api/actions/runs?status=in_progress&per_page=100', 502);
    const ps = wait(pcol.round(NOW + 100e3));
    check('a repo that fails to read is named in the note', ps.note === '1 repo could not be read (acme)', ps.note);
    const cc = sampleFetcher();
    const ccol = new G.Collector(cfg, () => cc);
    ccol.cancel();
    wait(ccol.round(NOW));
    eq(0, cc.calls.length, 'a cancelled collector makes no calls');
}

// ---------------------------------------------------------------- tokens, curl and files
eq('github.com', G.tokenHost('https://api.github.com'), 'token host for github.com');
eq('ghe.acme.test', G.tokenHost('https://ghe.acme.test/api/v3'), 'token host for GitHub Enterprise');
eq('acme.test', G.tokenHost('https://api.acme.test'), 'token host drops api.');
{
    const argvs = [];
    const ok = argv => {
        argvs.push(argv);
        return Promise.resolve({code: 0, stdout: 'gho_test123\n'});
    };
    const t1 = wait(G.readToken({tokenEnv: '', ghUser: 'octo-dev', api: 'https://api.github.com'}, ok, () => null, () => '/usr/bin/gh'));
    eq('gho_test123', t1.token, 'token read from gh');
    eq('/usr/bin/gh auth token -h github.com -u octo-dev', argvs[0].join(' '), 'gh is asked for the right host and user');
    const t2 = wait(G.readToken({tokenEnv: '', ghUser: 'octo-dev', api: 'https://api.github.com'}, () => Promise.resolve({code: 1, stdout: ''}), () => null, () => '/usr/bin/gh'));
    eq('gh is not signed in as octo-dev', t2.why, 'gh signed out is reported');
    const t2b = wait(G.readToken({tokenEnv: '', ghUser: '', api: 'https://api.github.com'}, () => Promise.resolve({code: 1, stdout: ''}), () => null, () => '/usr/bin/gh'));
    eq('gh is not signed in: run gh auth login', t2b.why, 'TC-274 gh signed out with no gh_user names the next step');
    const t3 = wait(G.readToken({tokenEnv: '', ghUser: '', api: 'https://api.github.com'}, ok, () => null, () => null));
    check('missing gh is reported', !t3.token && t3.why.startsWith('GitHub CLI (gh) not found'), t3.why);
    const t4 = wait(G.readToken({tokenEnv: 'CORP_TOKEN', ghUser: '', api: ''}, ok, n => (n === 'CORP_TOKEN' ? ' tok-env \n' : null), () => null));
    eq('tok-env', t4.token, 'token_env is read and trimmed');
    const t5 = wait(G.readToken({tokenEnv: 'CORP_TOKEN', ghUser: '', api: ''}, ok, () => '', () => null));
    eq('environment variable CORP_TOKEN is empty', t5.why, 'an empty token_env is reported');
    const t6 = wait(G.readToken({tokenEnv: '', ghUser: '', api: ''}, () => Promise.resolve({code: 0, stdout: 'not a token\n'}), () => null, () => '/usr/bin/gh'));
    check('gh output with spaces is not taken as a token', !t6.token);
}
{
    const args = G.curlArgs('/usr/bin/curl', 'https://api.github.com/user');
    const hdr = G.headerLines('gho_secret', '"e1"');
    check('the token is never on curl\'s command line', !args.join(' ').includes('gho_secret'), args.join(' '));
    check('curl reads the headers from stdin', args.includes('@-') && hdr.includes('Authorization: Bearer gho_secret') && hdr.includes('If-None-Match: "e1"'), hdr);
    check('curl allows https only and has timeouts', args.join(' ').includes('--proto =https') && args.includes('--max-time') && !args.includes('-L'), args.join(' '));
    const p = G.parseCurlOutput('HTTP/1.1 200 Connection established\r\n\r\nHTTP/2 200\r\nETag: "abc"\r\nX-RateLimit-Remaining: 4999\r\n\r\n{"a":1}');
    check('the proxy block is skipped; header names are case-insensitive', p.status === 200 && p.headers.etag === '"abc"' && p.headers['x-ratelimit-remaining'] === '4999' && p.body === '{"a":1}', JSON.stringify(p));
    const c = G.parseCurlOutput('HTTP/1.1 100 Continue\n\nHTTP/1.1 404 Not Found\ncontent-type: application/json\n\n{"message":"Not Found"}');
    check('an interim 100 block is skipped', c.status === 404 && c.body === '{"message":"Not Found"}', JSON.stringify(c));
}
{
    const sent = [];
    let answer = '';
    const fake = (argv, stdin) => {
        sent.push({argv, stdin});
        return Promise.resolve(answer);
    };
    const cf = new G.CurlFetcher({api: 'https://api.github.com', tokenEnv: '', ghUser: ''}, fake);
    cf.curl = '/usr/bin/curl';
    cf.token = 'gho_secret';
    answer = {code: 0, stdout: 'HTTP/2 200\r\netag: W/"v1"\r\nx-ratelimit-remaining: 4990\r\nx-ratelimit-limit: 5000\r\nx-ratelimit-reset: 1768480800\r\n\r\n[{"full_name":"acme/web-app"}]', stderr: ''};
    const a = wait(cf.get('/user/repos'));
    check('curl: a 200 is read with its rate limit', G.fetchOk(a) && a.body[0].full_name === 'acme/web-app' && a.remaining === 4990 && a.limit === 5000 && a.resetUtc === 1768480800000, JSON.stringify(a));
    answer = {code: 0, stdout: 'HTTP/2 304\r\nx-ratelimit-remaining: 4990\r\n\r\n', stderr: ''};
    const b = wait(cf.get('/user/repos'));
    check('curl: the ETag is sent back', sent[1].stdin.includes('If-None-Match: W/"v1"'), sent[1].stdin);
    check('curl: a 304 answers from the cache and costs no call', G.fetchOk(b) && b.fromCache && b.body[0].full_name === 'acme/web-app', JSON.stringify(b));
    answer = {code: 0, stdout: 'HTTP/2 200\r\n\r\n{not json', stderr: ''};
    const g = wait(cf.get('/x'));
    check('curl: unreadable JSON is not ok', !G.fetchOk(g) && g.error === 'unreadable answer', JSON.stringify(g));
    cf.tokenUtc = Date.now();
    answer = {code: 0, stdout: 'HTTP/2 401\r\n\r\n{"message":"Bad credentials"}', stderr: ''};
    const u = wait(cf.get('/x'));
    check('curl: a 401 says why and makes the token be read again', u.status === 401 && u.error === 'Bad credentials' && cf.tokenUtc === 0, JSON.stringify(u));
    answer = {code: 6, stdout: '', stderr: 'curl: (6) Could not resolve host: api.github.com\n'};
    const n = wait(cf.get('/x'));
    check('curl: no network gives status 0 and the reason', n.status === 0 && n.error.includes('Could not resolve host'), JSON.stringify(n));
    check('curl: the token never goes on any command line', sent.every(x => !x.argv.join(' ').includes('gho_secret')));
    cf.cancel();
    const before = sent.length;
    const k = wait(cf.get('/x'));
    check('curl: a cancelled fetcher makes no call', sent.length === before && k.error === 'cancelled');
}
{
    const r = wait(G.runCommand(['sh', '-c', 'cat; echo oops >&2; exit 3'], 'hello', 5000));
    check('runCommand: stdin, stdout, stderr and the exit code', r.code === 3 && r.stdout === 'hello' && r.stderr.trim() === 'oops', JSON.stringify(r));
    const t0 = Date.now();
    const slow = wait(G.runCommand(['sleep', '5'], null, 300));
    check('runCommand: a command that hangs is stopped', slow.code === -1 && Date.now() - t0 < 3000, `${JSON.stringify(slow)} after ${Date.now() - t0} ms`);
    const none = wait(G.runCommand(['/nonexistent/ci-widget-x'], null, 1000));
    eq(-1, none.code, 'runCommand: a missing program gives -1');
    eq('/usr/local/bin/ci-widget-x', G.findProgram('ci-widget-x', p => p === '/usr/local/bin/ci-widget-x', () => null, () => null), 'findProgram tries the usual folders');
    {
        const brewEnv = n => (n === 'HOMEBREW_PREFIX' ? '/opt/brew/' : null);
        eq('/opt/brew/bin,/usr/local/bin,/usr/bin,/h/.local/bin', G.searchDirs(brewEnv, '/h').join(','), 'findProgram order: HOMEBREW_PREFIX/bin, /usr/local/bin, /usr/bin, ~/.local/bin');
        eq('/usr/local/bin,/usr/bin,/h/.local/bin', G.searchDirs(() => null, '/h').join(','), 'findProgram skips Homebrew without HOMEBREW_PREFIX');
        const tried = [];
        G.findProgram('gh', p => (tried.push(p), false), brewEnv, () => null);
        eq('/opt/brew/bin/gh', tried[0], 'findProgram tries HOMEBREW_PREFIX before the system folders');
        eq('/x/gh', G.findProgram('gh', () => true, brewEnv, () => '/x/gh'), 'findProgram takes the user PATH first');
    }
}
{
    const home = GLib.dir_make_tmp('ciwidget-home-XXXXXX');
    GLib.setenv('CIWIDGET_HOME', home, true);
    eq(null, G.readConfigText(), 'no config file reads as null');
    check('no config file gives the default config', G.loadConfig(null, home).accounts[0].auto);
    check('Edit config writes the example once', G.ensureConfig() === `${home}/config.json` && G.readConfigText() === M.EXAMPLE);
    check('Refresh every saves poll_seconds', G.savePollSeconds(120) && G.loadConfig(null, home).pollSeconds === 120);
    GLib.file_set_contents(`${home}/config.json`, SAMPLE_CONFIG);
    const dir = `${home}/.local/state/machines-widget`;
    GLib.mkdir_with_parents(dir, 0o755);
    GLib.file_set_contents(`${dir}/config.json`, '{"machines":[{"name":"Desk","former":["Build box"]}]}');
    const good = G.loadConfig(null, home);
    eq('Desk', M.machineFor('build-box-1', good.machines), 'TC-301 reads Machines config from its existing location');
    GLib.file_set_contents(`${dir}/config.json`, '{"machines":[{"name":"Laptop","former":["Build box"]}]}');
    const renamed = G.loadConfig(good, home);
    eq('Laptop', M.machineFor('build-box-1', renamed.machines), 'TC-301 a fleet-only rename is visible on the next poll');
    GLib.file_set_contents(`${dir}/config.json`, '{"machines":[');
    const saved = G.loadConfig(renamed, home);
    check('TC-301 incomplete fleet edit keeps the last known names', saved.error && saved.machines[0].name === 'Laptop');
    GLib.file_set_contents(`${home}/config.json`, '{ "accounts": [');
    const half = G.loadConfig(good, home);
    check('a config saved half-way keeps the last good one', half.accounts[0].name === 'acme' && half.error.startsWith('config.json:'), half.error);
    GLib.unsetenv('CIWIDGET_HOME');
    GLib.spawn_command_line_sync(`rm -rf ${GLib.shell_quote(home)}`);
    check('config folder defaults to ~/.ci-widget', G.configDir() === `${GLib.get_home_dir()}/.ci-widget`);
}

// ---------------------------------------------------------------- pill cells and card
const heavySnap = heavy(cfg);
{
    const sc = M.buildCells(s, cfg, NOW);
    eq('6', sc[0].value, 'pill title shows the running total');
    check('pill names the offline machine', sc.some(c => c.code === 'Lab PC' && c.state === 'offline' && c.value === 'Off'));
    check('TC-308 queued-only waiting job adds no Unknown cell on the pill', !sc.some(c => c.code === 'Unknown' || c.code === 'Waiting'));
    const qc = sc[sc.length - 1];
    check('queue cell: count and critical wait', qc.kind === 'queue' && qc.value === '243' && qc.level === 2, JSON.stringify(qc));
    const fc = M.buildCells(failed(), cfg, NOW);
    eq('!', fc[0].value, 'pill shows ! when no account can read');
    const fq = fc[fc.length - 1];
    check('TC-142 queue unknown when every account fails', fq.value === M.UNKNOWN && fq.spoken === 'queue unknown', JSON.stringify(fq));
    const lc = M.buildCells(M.emptySnapshot(), cfg, NOW);
    check('TC-142 queue shows … while reading', lc[0].value === M.LOADING && lc[lc.length - 1].value === M.LOADING && lc[lc.length - 1].spoken === 'queue unknown');
    const stale = M.buildCells(s, cfg, NOW + 10 * MIN);
    check('TC-142 the queue keeps its last count when the data is 10 min old', stale[stale.length - 1].value === '243' && stale[stale.length - 1].level === 2);
    check('pill has text for screen readers', M.accessibleText(sc).includes('Lab PC offline'), M.accessibleText(sc));
    const hc = M.buildCells(heavySnap, cfg, NOW);
    check('pill shows at most 8 machines', hc.filter(c => c.kind === 'machine').length <= M.MAX_PILL_MACHINES + 1);
    eq('title,queue', M.compactCells(sc).map(c => c.kind).join(','), 'a full top bar keeps only the title and the queue');
}
{
    const lines = M.cardLines(s, cfg, NOW, 2000);
    const surf = new Cairo.ImageSurface(Cairo.Format.ARGB32, 400, M.cardHeight(lines));
    const cr = new Cairo.Context(surf);
    const links = R.drawCard(cr, lines, M.PALETTES.dark);
    cr.$dispose();
    check('job rows open the job on GitHub', links.some(l => l.url.startsWith('https://github.com/acme/web-app/actions/runs/1/job/')), JSON.stringify(links.map(l => l.url)));
    check('queue rows open the queued runs', links.some(l => l.url === 'https://github.com/acme/web-app/actions?query=is%3Aqueued'));
    const first = links[0];
    eq(first.url, R.linkAt(links, first.x + 5, first.y + 5), 'a click inside a row finds its link');
    eq(null, R.linkAt(links, -5, -5), 'a click outside every row finds none');
    check('card names every busy machine', ['Build box', 'Mac mini', M.CLOUD_NAME].every(n => lines.some(l => l.kind === 'machine' && l.name === n)));
    check('card footer shows the API budget and the interval', lines[lines.length - 1].text.startsWith('API ') && lines[lines.length - 1].text.endsWith('refresh every 30 s'), lines[lines.length - 1].text);
    check('TC-308 waiting job with no known machine stays visible as Waiting for a runner without its raw labels',
        lines.some(l => l.kind === 'machine' && l.name === M.WAITING_NAME && l.detail.includes('1 queued')) && !JSON.stringify(lines).includes('self-hosted,gpu'));
    const fl = M.cardLines(failed(), cfg, NOW);
    const fsub = fl.find(l => l.kind === 'sub').text;
    check('TC-281 card sub line names the last try when no account can read', fsub.startsWith('Last try ') && !fsub.includes('watched'), fsub);
    const ksub = lines.find(l => l.kind === 'sub').text;
    check('TC-281 card sub line keeps the repo count when GitHub was read', ksub.includes(' watched · Updated '), ksub);
    check('a failed account is shown as a problem', fl.some(l => l.kind === 'problem' && l.text === 'acme: gh is not signed in as octo-dev'));
    for (const [name, snap] of [['sample', s], ['heavy', heavySnap], ['failed', failed()], ['loading', M.emptySnapshot()]]) {
        for (const cap of [400, 700, 1050]) {
            const h = M.cardHeight(M.cardLines(snap, cfg, NOW, cap));
            check(`card ${name} fits its height cap ${cap}`, h <= cap + 40, `${h} > ${cap}`);
        }
    }
    const hl = M.cardLines(heavySnap, cfg, NOW, 700);
    check('a heavy card folds the rest into +N more', hl.some(l => l.kind === 'more') && hl.some(l => l.kind === 'queueMore'));
}
{
    const lin = v => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4);
    const lum = hex => (([r, g, b]) => 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b))(M.hexToRgb(hex));
    for (const theme of ['dark', 'light']) {
        const p = M.PALETTES[theme];
        let worst = Infinity, at = '';
        for (const c of [p.text, p.sub, p.run, p.queue, p.crit, p.link]) {
            for (const bg of [p.bg1, p.bg2]) {
                const r = (Math.max(lum(c), lum(bg)) + 0.05) / (Math.min(lum(c), lum(bg)) + 0.05);
                if (r < worst) {
                    worst = r;
                    at = `${c} on ${bg}`;
                }
            }
        }
        check(`${theme} text contrast at least 4.5:1`, worst >= 4.5, `${worst.toFixed(2)}:1 for ${at}`);
    }
}

// ---------------------------------------------------------------- data that is only old (#354)
// Every cell stays as it was, the running cell alone says so, and time that passes without a read starts no warning.
// The same cases as windows/src/TestModes.cs (OldData).
{
    const HOUR = 60 * MIN, web = row => row.repo === 'acme/web-app';
    const was = M.buildCells(s, cfg, NOW), aged = M.buildCells(s, cfg, NOW + HOUR);
    check('TC-321 old data: the pill keeps the last running number under Old CI data',
        aged[0].value === '6' && aged[0].level === 0 && aged[0].code === 'Old CI data' && aged[0].spoken === '6 jobs running, old CI data', JSON.stringify(aged[0]));
    eq(JSON.stringify(was.slice(1)), JSON.stringify(aged.slice(1)), 'TC-321 old data: every other cell of the pill is as with fresh data');
    check('TC-321 the Old CI data label fits its cell', R.cellWidth(aged[0]) > R.cellWidth(was[0]), `${R.cellWidth(was[0])} -> ${R.cellWidth(aged[0])}`);

    const note = (x, at, cap = 700) => M.cardLines(x, cfg, at, cap).find(l => l.kind === 'runHead')?.right ?? 'none';
    const calm = quiet(cfg);
    eq('Old CI data · 0 jobs', note(calm, NOW + 12 * MIN), 'TC-322 old data with 0 running jobs: the notice is in the Running heading');
    eq('Old CI data · 6 jobs', note(s, NOW + 12 * MIN), 'TC-322 old data with 6 running jobs: the notice is in the Running heading');
    check('TC-322 fresh data: no notice', note(calm, NOW) === 'none' && note(s, NOW) === 'none');
    for (const [name, x] of [['quiet', calm], ['sample', s], ['heavy', heavySnap]]) {
        for (const cap of [400, 700, 1050]) {
            const h = M.cardHeight(M.cardLines(x, cfg, NOW + 12 * MIN, cap));
            check(`TC-322 the notice has its place on the ${name} card at ${cap}`, note(x, NOW + 12 * MIN, cap).startsWith('Old CI data') && h <= cap + 40, `${h} > ${cap}`);
        }
    }

    // 1 job 10 min under the "may be stuck" limit and 1 queue 1 min under the first queue limit, both read at NOW.
    const young = {...M.emptySnapshot(), takenUtc: NOW, reposWatched: 1,
        jobs: [{...M.newJob(), repo: 'acme/api', workflow: 'CI', job: 'soak', url: 'https://github.com/acme/api/actions/runs/1', runner: 'build-box-1', startedUtc: NOW - 350 * MIN}],
        queues: [{repo: 'acme/api', count: 2, url: 'https://github.com/acme/api/actions', oldestUtc: NOW + MIN - cfg.queueWarnMinutes * MIN}],
        accounts: [{name: 'acme', error: '', remaining: 4000, limit: 5000, resetUtc: 0, callsLastHour: 0}]};
    young.machines = M.buildMachines(young.jobs, cfg.machines, null);
    const levels = (x, at) => [`pill ${M.buildCells(x, cfg, at).pop().level}`,
        ...M.cardLines(x, cfg, at).filter(l => l.kind === 'job' || l.kind === 'queue').map(l => `${l.kind} ${l.level} ${l.elapsed ?? ''}`)].join(', ');
    const calmLevels = levels(young, NOW);
    check('TC-323 old data starts no warning on the queue cell, the job row or the queue row',
        levels(young, NOW + 3 * HOUR) === calmLevels && calmLevels.startsWith('pill 0'), `${calmLevels} -> ${levels(young, NOW + 3 * HOUR)}`);

    // 1 repo that can't be read: its last jobs and queue stay, marked old; every other repo is fresh.
    const at = NOW + 8 * MIN, gap = oneRepoFails(cfg, NOW + MIN, at);
    check('TC-324 1 failed repo keeps its last jobs and queue, and only that repo is old',
        M.runningCount(gap) === 6 && M.queuedCount(gap) === 243 && gap.jobs.filter(web).length === 4 && gap.jobs.every(j => j.old === web(j)) && gap.queues.every(q => q.old === web(q)),
        `${M.runningCount(gap)} running, ${M.queuedCount(gap)} queued`);
    check('TC-324 the round is stamped fresh only for the repos that were read',
        gap.takenUtc === at && [...gap.jobs, ...gap.queues].every(row => row.readUtc === (web(row) ? NOW : at)));
    const lines = M.cardLines(gap, cfg, at, 2000), jobLine = n => lines.find(l => l.kind === 'job' && l.url === gap.jobs.find(j => j.job === n)?.url);
    eq(`${M.elapsed(12 * MIN)}, ${M.elapsed(103 * MIN)}`, ['build', 'publish'].map(n => jobLine(n)?.elapsed).join(', '), 'TC-324 the failed repo\'s times stop at its last read');
    const title = M.buildCells(gap, cfg, at)[0];
    check('TC-324 1 failed repo does not mark the whole pill or card', title.value === '6' && title.code === 'CI' && note(gap, at) === 'none', JSON.stringify(title));
    const marked = lines.filter(l => l.detail?.startsWith('Old CI data · ') || l.right?.startsWith?.('Old CI data · ')).map(l => l.title || l.name);
    check('TC-324 the card marks the rows of the failed repo only', marked.length === 4 && marked.every(n => n.startsWith('web-app')), marked.join(', '));
    const late = {...young, takenUtc: NOW + 3 * HOUR, jobs: young.jobs.map(j => ({...j, old: true, readUtc: NOW})), queues: young.queues.map(q => ({...q, old: true, readUtc: NOW}))};
    late.machines = M.buildMachines(late.jobs, cfg.machines, null);
    eq(calmLevels, levels(late, NOW + 3 * HOUR), 'TC-324 a failed repo in a fresh round starts no warning');

    // No repo can be read: the snapshot keeps the time of the last good read, so it ages; 1 good read ends that.
    const f = sampleFetcher(), k = new G.Collector(cfg, () => f);
    wait(k.round(NOW));
    for (const r of ['web-app', 'api', 'mobile', 'docs']) f.failPath.set(`/repos/acme/${r}/actions/runs?status=in_progress&per_page=100`, 502);
    const none = wait(k.round(NOW + 60e3)), none2 = wait(k.round(NOW + 200e3)), nt = M.buildCells(none2, cfg, NOW + 200e3)[0];
    check('TC-325 a round that reads no repo is not stamped fresh', none.takenUtc === NOW && M.buildCells(none, cfg, NOW + 60e3)[0].code === 'CI' && none2.takenUtc === NOW &&
        nt.code === 'Old CI data' && M.runningCount(none2) === 6, `${none2.takenUtc - NOW} ms, ${JSON.stringify(nt)}`);
    f.failPath.clear();
    const again = wait(k.round(NOW + 230e3));
    check('TC-325 the next good read ends it', again.takenUtc === NOW + 230e3 && [...again.jobs, ...again.queues].every(row => row.old === false));

    // 2 accounts, 1 signed out after the first round: only its own repos are old; a repo the other one reads is fresh.
    const two = M.parseConfig('{"accounts":[{"name":"one","gh_user":"octo-a","repos":["acme/web-app","acme/api"]},{"name":"two","gh_user":"octo-b","repos":["acme/api","acme/mobile"]}]}');
    const f1 = sampleFetcher(), f2 = sampleFetcher(), k2 = new G.Collector(two, a => (a.name === 'one' ? f1 : f2));
    wait(k2.round(NOW));
    f1.prepareError = 'gh is not signed in as octo-a';
    const half = wait(k2.round(at));
    check('TC-326 1 signed-out account of 2: only the repos no one can read are old', M.runningCount(half) === 6 && [...half.jobs, ...half.queues].every(row => row.old === web(row)) &&
        M.buildCells(half, two, at)[0].value === '6', `${M.runningCount(half)} running, ${M.firstError(half)}`);
    f2.prepareError = 'gh is not signed in as octo-b';
    const nobody = M.buildCells(wait(k2.round(NOW + 20 * MIN)), two, NOW + HOUR)[0];
    check('TC-326 no account can read GitHub: the pill still shows !', nobody.value === '!' && nobody.level === 2 && nobody.code === 'CI', JSON.stringify(nobody));
}

// ---------------------------------------------------------------- render PNGs with the real drawing code
const out = ARGV[0] || GLib.get_tmp_dir();
GLib.mkdir_with_parents(out, 0o755);
const later = NOW + 12 * MIN;
const cases = {sample: [s, NOW], heavy: [heavySnap, NOW], failed: [failed(), NOW], paused: [pausedSnap, NOW], loading: [M.emptySnapshot(), NOW],
    old: [s, later], 'old-quiet': [quiet(cfg), later], 'old-repo': [oneRepoFails(cfg, NOW + MIN, later), later]};
for (const [name, [snap, at]] of Object.entries(cases)) {
    const cells = M.buildCells(snap, cfg, at);
    for (const scale of [1, 2]) {
        const sz = R.pillSize(cells, scale);
        const surf = new Cairo.ImageSurface(Cairo.Format.ARGB32, sz.w + 40 * scale, Math.ceil(40 * scale));
        const cr = new Cairo.Context(surf);
        cr.setSourceRGB(0.11, 0.11, 0.11);   // GNOME top bar
        cr.paint();
        cr.translate(20 * scale, (40 * scale - sz.h) / 2);
        cr.scale(scale, scale);
        R.drawPill(cr, cells, M.PALETTES.dark);
        cr.$dispose();
        surf.writeToPNG(`${out}/gnome-pill-${name}-${scale * 100}.png`);
    }
    if (name === 'loading') continue;
    for (const theme of ['dark', 'light']) {
        const p = M.PALETTES[theme];
        const lines = M.cardLines(snap, cfg, at, 700);
        const cs = R.cardSize(lines);
        const surf = new Cairo.ImageSurface(Cairo.Format.ARGB32, cs.w + 24, cs.h + 24);
        const cr = new Cairo.Context(surf);
        if (theme === 'dark') cr.setSourceRGB(0.14, 0.14, 0.16);
        else cr.setSourceRGB(0.96, 0.96, 0.97);
        cr.paint();
        cr.translate(12, 12);
        R.drawCard(cr, lines, p);
        cr.$dispose();
        surf.writeToPNG(`${out}/gnome-card-${theme}-${name}.png`);
    }
}
check('render: PNGs written', GLib.file_test(`${out}/gnome-pill-sample-200.png`, GLib.FileTest.EXISTS) && GLib.file_test(`${out}/gnome-card-light-heavy.png`, GLib.FileTest.EXISTS));

print(`${pass} passed, ${fail} failed`);
System.exit(fail ? 1 : 0);
