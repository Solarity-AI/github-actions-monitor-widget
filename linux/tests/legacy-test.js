// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget GNOME 42-44 test: converts the extension with linux/legacy/convert.js, then loads the legacy
// modules the way GNOME Shell 42 does (imports + a stub extensionUtils). Run: gjs linux/tests/legacy-test.js
const {GLib} = imports.gi;
const Cairo = imports.cairo;
const System = imports.system;

let pass = 0, fail = 0;
function check(name, ok, detail = '') {
    if (ok) pass++;
    else fail++;
    print(`${ok ? 'PASS' : 'FAIL'} legacy: ${name}${ok || !detail ? '' : `  -> ${detail}`}`);
}

const here = GLib.path_get_dirname(GLib.canonicalize_filename(System.programPath, null));
const linux = GLib.path_get_dirname(here);
const tmp = GLib.dir_make_tmp('ciwidget-legacy-XXXXXX');
const [, , err, status] = GLib.spawn_sync(null, ['gjs', '-m', `${linux}/legacy/convert.js`,
    `${linux}/gnome-extension/ciwidget@solarity-ai`, `${tmp}/ciext`], null, GLib.SpawnFlags.SEARCH_PATH, null);
check('convert.js succeeds', status === 0, new TextDecoder().decode(err));

GLib.mkdir_with_parents(`${tmp}/misc`, 0o755);
GLib.file_set_contents(`${tmp}/misc/extensionUtils.js`,
    "var getCurrentExtension = () => ({imports: imports.ciext, metadata: {uuid: 'ciwidget@solarity-ai'}});\n");
imports.searchPath.unshift(tmp);

const read = n => new TextDecoder().decode(GLib.file_get_contents(`${tmp}/ciext/${n}`)[1]);
for (const n of ['extension.js', 'model.js', 'render.js', 'github.js']) {
    const src = read(n);
    let parsed = true;
    try {
        Reflect.parse(src);
    } catch (e) {
        parsed = `${e}`;
    }
    check(`${n} parses as a classic script`, parsed === true, parsed);
    check(`${n} has no import/export left`, !/^\s*(import|export)\b/m.test(src));
}
check('extension.js defines init()', /^function init\(\) \{\n {4}return new \w+\(\);\n\}$/m.test(read('extension.js')));
const meta = JSON.parse(read('metadata.json'));
check('metadata lists shells 42-44', JSON.stringify(meta['shell-version']) === '["42","43","44"]', JSON.stringify(meta['shell-version']));

const M = imports.ciext.model, R = imports.ciext.render, G = imports.ciext.github;
const now = Date.UTC(2026, 0, 15, 12, 0, 0);
const cfg = M.parseConfig(M.EXAMPLE);
const snap = Object.assign(M.emptySnapshot(), {takenUtc: now, accounts: [{name: 'work', error: '', remaining: 4000, limit: 5000}]});
const cells = M.buildCells(snap, cfg, now);
check('model exports work', cells.length === 2 && cells[0].value === '0' && M.accessibleText(cells).startsWith('0 jobs running'), M.accessibleText(cells));
const ps = R.pillSize(cells);
const surf = new Cairo.ImageSurface(Cairo.Format.ARGB32, Math.ceil(ps.w), Math.ceil(ps.h));
const cr = new Cairo.Context(surf);
let drawn = true;
try {
    R.drawPill(cr, cells, M.PALETTES.dark);
    R.drawCard(cr, M.cardLines(snap, cfg, now), M.PALETTES.light);
} catch (e) {
    drawn = `${e}`;
}
cr.$dispose();
check('render draws the pill and the card', drawn === true, drawn);
check('github classes are exported', typeof G.Collector === 'function' && typeof G.CurlFetcher === 'function' && typeof G.Budget === 'function');
const b = new G.Budget();
b.record(Object.assign(G.newFetch(), {status: 200, remaining: 150, limit: 5000, resetUtc: now + 60000}), now);
check('Budget works on this GJS', b.level(now, 900) === 2);
let tok = null;
G.readToken({tokenEnv: 'X', ghUser: '', api: ''}, null, () => 'tok', () => null).then(r => (tok = r.token));
const loop = new GLib.MainLoop(null, false);
GLib.timeout_add(GLib.PRIORITY_DEFAULT, 50, () => {
    loop.quit();
    return GLib.SOURCE_REMOVE;
});
loop.run();
check('async functions work after conversion', tok === 'tok', String(tok));

print(`${pass} passed, ${fail} failed`);
System.exit(fail ? 1 : 0);
