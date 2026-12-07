// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget - GNOME Shell 45+ top-bar pill: GitHub Actions jobs running per machine and the queue, with a card on click.
// Reads ~/.ci-widget/config.json (the same file and keys as Windows); the token comes from gh at run time.
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import GObject from 'gi://GObject';
import St from 'gi://St';
import Clutter from 'gi://Clutter';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import * as PanelMenu from 'resource:///org/gnome/shell/ui/panelMenu.js';
import * as PopupMenu from 'resource:///org/gnome/shell/ui/popupMenu.js';
import {PALETTES, VERSION, HOME_URL, BRAND_TEXT, BRAND_URL, POLL_CHOICES, emptySnapshot, buildCells, accessibleText, cardLines} from './model.js';
import {PILL, pillSize, drawPill, cardSize, drawCard, linkAt} from './render.js';
import {Collector, CurlFetcher, configDir, readConfigText, loadConfig, savePollSeconds, ensureConfig} from './github.js';

function openUri(uri) {
    try {
        Gio.AppInfo.launch_default_for_uri(uri, null);
    } catch (e) {
        console.error(`CI Widget: could not open ${uri}: ${e}`);
    }
}

const CiIndicator = GObject.registerClass(
class CiIndicator extends PanelMenu.Button {
    _init() {
        super._init(0.5, 'CI Widget');
        this._snap = emptySnapshot();
        this._hover = false;
        this._busy = false;
        this._links = [];
        this._loadConfig();

        this._pill = new St.DrawingArea({y_align: Clutter.ActorAlign.CENTER, style_class: 'ciwidget-pill'});
        this._pill.connect('repaint', area => this._paintPill(area));
        this.add_child(this._pill);
        this.connect('notify::hover', () => {
            this._hover = this.hover;
            this._pill.queue_repaint();
        });

        const cardItem = new PopupMenu.PopupBaseMenuItem({reactive: false, can_focus: false, style_class: 'ciwidget-card-item'});
        this._card = new St.DrawingArea({reactive: true});
        this._card.connect('repaint', area => this._paintCard(area));
        this._card.connect('button-release-event', (area, event) => this._clickCard(area, event));
        cardItem.add_child(this._card);
        this.menu.addMenuItem(cardItem);
        this.menu.addMenuItem(new PopupMenu.PopupSeparatorMenuItem());
        this.menu.addAction('Refresh now', () => this._tick());
        this._addPollChoice();
        this.menu.addAction('Edit config', () => {
            try {
                openUri(GLib.filename_to_uri(ensureConfig(), null));
            } catch (e) {
                console.error(`CI Widget: ${e}`);
            }
        });
        this.menu.addAction('Open data folder', () => {
            GLib.mkdir_with_parents(configDir(), 0o755);
            openUri(GLib.filename_to_uri(configDir(), null));
        });
        this.menu.addAction(`About (version ${VERSION})`, () => openUri(HOME_URL));
        this.menu.addAction(BRAND_TEXT, () => openUri(BRAND_URL));
        this.menu.connect('open-state-changed', (_m, open) => {
            if (open) this._refresh();
        });

        this._themeCtx = St.ThemeContext.get_for_stage(global.stage);
        this._scaleId = this._themeCtx.connect('notify::scale-factor', () => this._refresh());
        this._iface = new Gio.Settings({schema_id: 'org.gnome.desktop.interface'});
        this._ifaceId = this._iface.connect('changed::color-scheme', () => this._card.queue_repaint());
        // The pill turns to "!" when the data gets old, so it is redrawn now and then even without a new round.
        this._repaint = GLib.timeout_add_seconds(GLib.PRIORITY_LOW, 30, () => {
            this._refresh();
            return GLib.SOURCE_CONTINUE;
        });
        this._refresh();
        this._schedule(1);
    }

    _addPollChoice() {
        const sub = new PopupMenu.PopupSubMenuMenuItem('Refresh every');
        this._pollItems = POLL_CHOICES.map(([sec, label]) => {
            const it = new PopupMenu.PopupMenuItem(label);
            it.connect('activate', () => {
                if (!savePollSeconds(sec)) console.error('CI Widget: could not save poll_seconds');
                this._cfgText = undefined;
                this._loadConfig();
                this._tick();
            });
            sub.menu.addMenuItem(it);
            return [sec, it];
        });
        this._markPoll();
        this.menu.addMenuItem(sub);
    }

    _markPoll() {
        for (const [sec, it] of this._pollItems || [])
            it.setOrnament(sec === this._cfg.pollSeconds ? PopupMenu.Ornament.CHECK : PopupMenu.Ornament.NONE);
    }

    // Reads config.json when it changed; a new set of accounts gets a new collector (and new tokens).
    _loadConfig() {
        let text = null;
        try {
            text = readConfigText();
        } catch {}
        if (this._collector && text === this._cfgText) return;
        this._cfgText = text;
        this._cfg = loadConfig(this._cfg || null);
        const key = JSON.stringify(this._cfg.accounts);
        if (!this._collector || key !== this._accountsKey) {
            this._collector?.cancel();
            this._collector = new Collector(this._cfg, a => new CurlFetcher(a));
            this._accountsKey = key;
        } else {
            this._collector.cfg = this._cfg;
        }
        this._markPoll();
    }

    _schedule(sec) {
        if (this._timer) GLib.source_remove(this._timer);
        this._timer = GLib.timeout_add_seconds(GLib.PRIORITY_LOW, Math.max(1, sec), () => {
            this._timer = 0;
            this._tick();
            return GLib.SOURCE_REMOVE;
        });
    }

    // 1 round at a time: a round still running when the next is due is never doubled.
    async _tick() {
        if (this._busy || this._dead) return;
        this._busy = true;
        let next = 30;
        try {
            this._loadConfig();
            const collector = this._collector;
            const snap = await collector.round(Date.now());
            if (this._dead) return;
            if (collector === this._collector) this._snap = snap;
            next = this._collector.nextDelaySec(Date.now());
        } catch (e) {
            console.error(`CI Widget: ${e}`);
        } finally {
            this._busy = false;
        }
        if (this._dead) return;
        this._refresh();
        this._schedule(next);
    }

    get _sf() {
        return this._themeCtx.scale_factor || 1;
    }

    _pillScale() {
        const panelH = Main.panel.height / this._sf;
        return Math.min(1, Math.max(0.6, (panelH - 6) / PILL.h)) * this._sf;
    }

    _setSize(actor, w, h) {
        if (actor.width !== w || actor.height !== h) actor.set_size(w, h);
    }

    _refresh() {
        if (this._dead) return;
        const now = Date.now();
        this._cells = buildCells(this._snap, this._cfg, now);
        const mon = Main.layoutManager.primaryMonitor;
        const maxH = mon ? mon.height / this._sf * 0.8 - 200 : 700;
        this._lines = cardLines(this._snap, this._cfg, now, Math.max(400, maxH));
        const ps = pillSize(this._cells, this._pillScale());
        this._setSize(this._pill, ps.w, ps.h);
        const cs = cardSize(this._lines);
        this._setSize(this._card, Math.ceil(cs.w * this._sf), Math.ceil(cs.h * this._sf));
        this.accessible_name = accessibleText(this._cells);
        this._pill.queue_repaint();
        if (this.menu.isOpen) this._card.queue_repaint();
    }

    _paintPill(area) {
        const cr = area.get_context();
        const sc = this._pillScale();
        cr.scale(sc, sc);
        drawPill(cr, this._cells, PALETTES.dark, this._hover);
        cr.$dispose();
    }

    _paintCard(area) {
        const cr = area.get_context();
        cr.scale(this._sf, this._sf);
        const light = this._iface.get_string('color-scheme') === 'prefer-light';
        this._links = drawCard(cr, this._lines, light ? PALETTES.light : PALETTES.dark);
        cr.$dispose();
    }

    // A click on a job or queue row opens it on GitHub.
    _clickCard(area, event) {
        const [sx, sy] = event.get_coords();
        const [ok, ax, ay] = area.transform_stage_point(sx, sy);
        const url = ok ? linkAt(this._links, ax / this._sf, ay / this._sf) : null;
        if (!url || !/^https:\/\//.test(url)) return Clutter.EVENT_PROPAGATE;
        this.menu.close();
        openUri(url);
        return Clutter.EVENT_STOP;
    }

    destroy() {
        this._dead = true;
        if (this._timer) GLib.source_remove(this._timer);
        if (this._repaint) GLib.source_remove(this._repaint);
        this._timer = this._repaint = 0;
        this._collector?.cancel();
        if (this._scaleId) this._themeCtx.disconnect(this._scaleId);
        if (this._ifaceId) this._iface.disconnect(this._ifaceId);
        super.destroy();
    }
});

export default class CiWidgetExtension extends Extension {
    enable() {
        this._indicator = new CiIndicator();
        Main.panel.addToStatusArea(this.uuid, this._indicator, 0, 'right');
    }

    disable() {
        this._indicator?.destroy();
        this._indicator = null;
    }
}
