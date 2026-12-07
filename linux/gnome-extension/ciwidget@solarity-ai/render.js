// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget - cairo drawing for the GNOME top-bar pill and the card, the same design as Windows (DESIGN.md).
// Works on any cairo context: St.DrawingArea in GNOME Shell, or an ImageSurface in the tests. 1 unit = 1 DIP.
import Cairo from 'cairo';
import Pango from 'gi://Pango';
import PangoCairo from 'gi://PangoCairo';
import {CARD, LOADING, UNKNOWN, hexToRgb, cardHeight, thousands} from './model.js';

export const PILL = {h: 34, pad: 6, cell: 30, title: 40, gap: 2};
const FONT = 'Inter,Cantarell,Ubuntu,Noto Sans,DejaVu Sans';
// Windows sizes in points at 96 DPI, as pixels: code 7 pt, value 10 pt, title 8 pt; card 12 / 9.5 / 9 / 8.25 pt.
const PX = {code: 9.3, value: 13.3, title: 10.7, cardTitle: 16, head: 12.7, row: 12, sub: 11};

const rgba = (c, a = 1) => (typeof c === 'string' ? [...hexToRgb(c), a] : c);
function set(cr, c, a = 1) {
    cr.setSourceRGBA(...rgba(c, a));
}

function roundRect(cr, x, y, w, h, r) {
    r = Math.min(r, w / 2, h / 2);
    cr.newSubPath();
    cr.arc(x + w - r, y + r, r, -Math.PI / 2, 0);
    cr.arc(x + w - r, y + h - r, r, 0, Math.PI / 2);
    cr.arc(x + r, y + h - r, r, Math.PI / 2, Math.PI);
    cr.arc(x + r, y + r, r, Math.PI, 1.5 * Math.PI);
    cr.closePath();
}

function vertical(y0, y1, a, b) {
    const g = new Cairo.LinearGradient(0, y0, 0, y1);
    g.addColorStopRGBA(0, ...rgba(a));
    g.addColorStopRGBA(1, ...rgba(b));
    return g;
}

let measureCtx = null;
function layoutFor(cr, s, px, weight) {
    let layout;
    if (cr) {
        layout = PangoCairo.create_layout(cr);
    } else {
        if (!measureCtx) measureCtx = PangoCairo.FontMap.get_default().create_context();
        layout = Pango.Layout.new(measureCtx);
    }
    const fd = Pango.FontDescription.from_string(FONT);
    fd.set_absolute_size(px * Pango.SCALE);
    fd.set_weight(weight);
    layout.set_font_description(fd);
    layout.set_text(s, -1);
    return layout;
}

// The width a text needs, in DIP.
export function measure(s, px, weight = Pango.Weight.NORMAL) {
    if (!s) return 0;
    return layoutFor(null, s, px, weight).get_pixel_extents()[1].width;
}

// align: 0 left, 0.5 centre, 1 right; ellipsized to w. Returns the drawn width.
function text(cr, s, px, weight, color, x, y, w, h, align = 0) {
    if (!s) return 0;
    const layout = layoutFor(cr, s, px, weight);
    layout.set_width(Math.max(1, Math.round(w * Pango.SCALE)));
    layout.set_ellipsize(Pango.EllipsizeMode.END);
    layout.set_alignment(align === 0 ? Pango.Alignment.LEFT : align === 1 ? Pango.Alignment.RIGHT : Pango.Alignment.CENTER);
    const [, logical] = layout.get_pixel_extents();
    set(cr, color);
    cr.moveTo(x, y + (h - logical.height) / 2);
    PangoCairo.show_layout(cr, layout);
    return Math.min(w, logical.width);
}

// ---------------------------------------------------------------- pill
// A cell is at least its base width and grows to fit its value ("1.2k", "999").
export function cellWidth(c) {
    const v = measure(c.value, PX.value, Pango.Weight.BOLD) + 1;
    if (c.kind === 'title') return Math.max(PILL.title, Math.ceil((v + 4) / 0.58));
    return Math.max(PILL.cell, Math.ceil(v + 6));
}

export function pillSize(cells, scale = 1) {
    const w = PILL.pad * 2 + cells.reduce((n, c) => n + cellWidth(c) + PILL.gap, 0);
    return {w: Math.ceil(w * scale), h: Math.ceil(PILL.h * scale)};
}

export function drawPill(cr, cells, p, hover = false) {
    const W = pillSize(cells).w, H = PILL.h;
    roundRect(cr, 0.5, 0.5, W - 1, H - 1, (H - 1) / 2);
    cr.setSource(vertical(0, H, p.bg1, p.bg2));
    cr.fillPreserve();
    if (hover) {
        set(cr, p.dark ? [1, 1, 1, 22 / 255] : [0, 0, 0, 14 / 255]);
        cr.fillPreserve();
    }
    set(cr, p.edge);
    cr.setLineWidth(1);
    cr.stroke();
    let x = PILL.pad;
    for (const c of cells) {
        const w = cellWidth(c);
        drawCell(cr, c, x, 4, w, H - 8, p);
        x += w + PILL.gap;
    }
}

function drawCell(cr, c, x, y, w, h, p) {
    if (c.kind === 'title') {
        const accent = c.level >= 2 ? p.crit : p.run;
        roundRect(cr, x, y, w, h, 7);
        set(cr, accent, p.titleA);
        cr.fill();
        text(cr, 'CI', PX.title, Pango.Weight.BOLD, p.sub, x + 3, y, w * 0.45, h, 0.5);
        text(cr, c.value, PX.value, Pango.Weight.BOLD, c.level >= 2 ? p.crit : p.text, x + w * 0.42, y, w * 0.58 - 2, h, 0.5);
        return;
    }
    let accent = p.text, code = p.sub, fill = false, outline = false;
    if (c.kind === 'queue') {
        const any = c.value !== '0' && c.value !== LOADING && c.value !== UNKNOWN;   // unknown is drawn faint, like 0
        accent = !any ? p.faint : c.level >= 2 ? p.crit : c.level === 1 ? p.queue : p.text;
        fill = any && c.level >= 1;
    } else if (c.state === 'busy') {
        accent = p.run;
        fill = true;
    } else if (c.state === 'idle') {
        accent = p.sub;
    } else if (c.state === 'offline') {
        accent = code = p.off;
        outline = true;
    } else {
        accent = p.faint;
    }
    roundRect(cr, x, y, w, h, 7);
    if (fill) {
        set(cr, accent, p.fillA);
        cr.fill();
    } else if (!outline) {
        set(cr, p.cellBg);
        cr.fill();
    } else {
        // Offline: a dashed outline, so the state never relies on colour alone.
        set(cr, accent, 200 / 255);
        cr.setLineWidth(1.2);
        cr.setDash([3.6, 2.4], 0);
        cr.stroke();
        cr.setDash([], 0);
    }
    text(cr, c.code, PX.code, Pango.Weight.BOLD, code, x, y + 1, w, h * 0.42, 0.5);
    text(cr, c.value, PX.value, Pango.Weight.BOLD, accent, x, y + h * 0.36, w, h * 0.64, 0.5);
}

// ---------------------------------------------------------------- card
export function cardSize(lines) {
    return {w: CARD.w, h: cardHeight(lines)};
}

function chip(cr, s, color, p, right, y) {
    const w = measure(s, PX.head, Pango.Weight.SEMIBOLD) + 14;
    roundRect(cr, right - w, y, w, 22, 11);
    set(cr, color, p.fillA);
    cr.fill();
    text(cr, s, PX.head, Pango.Weight.SEMIBOLD, color, right - w, y, w, 22, 0.5);
    return w;
}

function dot(cr, color, x, y) {
    cr.arc(x + 3.5, y + 3.5, 3.5, 0, 2 * Math.PI);
    set(cr, color);
    cr.fill();
}

// Draws the lines from model.cardLines; returns the clickable areas [{x, y, w, h, url}] in card DIP.
export function drawCard(cr, lines, p) {
    const {w: W, h: H} = cardSize(lines);
    roundRect(cr, 0.5, 0.5, W - 1, H - 1, CARD.radius);
    cr.setSource(vertical(0, H, p.bg1, p.bg2));
    cr.fillPreserve();
    set(cr, p.edge);
    cr.setLineWidth(1);
    cr.stroke();
    const x0 = CARD.pad, inner = W - 2 * CARD.pad, links = [];
    const SB = Pango.Weight.SEMIBOLD, N = Pango.Weight.NORMAL, B = Pango.Weight.BOLD;
    let y = CARD.pad;
    for (const l of lines) {
        switch (l.kind) {
        case 'header': {
            text(cr, 'CI now', PX.cardTitle, SB, p.text, x0, y, inner * 0.4, 28);
            if (!l.known) break;   // loading or no account can read: counts would look like real zeros
            const qw = chip(cr, `${thousands(l.queued)} queued`, l.queued === 0 ? p.faint : p.queue, p, x0 + inner, y + 3);
            chip(cr, `${thousands(l.running)} running`, l.running === 0 ? p.faint : p.run, p, x0 + inner - qw - 8, y + 3);
            break;
        }
        case 'sub':
            text(cr, l.text, PX.sub, N, p.sub, x0, y, inner, 18);
            break;
        case 'problem':
            roundRect(cr, x0, y + 3, inner, 24, 6);
            set(cr, p.crit, p.problemA);
            cr.fill();
            text(cr, l.text, PX.sub, N, p.dark ? p.text : p.crit, x0 + 8, y + 3, inner - 16, 24);
            break;
        case 'nothing':
            text(cr, l.text, PX.head, SB, p.sub, x0, y, inner, 40, 0.5);
            break;
        case 'machine':
            roundRect(cr, x0, y + 5, 26, 18, 5);
            set(cr, p.run, p.badgeA);
            cr.fill();
            text(cr, l.code, PX.code, B, p.run, x0, y + 5, 26, 18, 0.5);
            text(cr, l.name, PX.head, SB, p.text, x0 + 32, y, inner * 0.55, 28);
            text(cr, l.right, PX.sub, N, p.sub, x0 + inner * 0.4, y, inner * 0.6, 28, 1);
            break;
        case 'job': {
            const c = l.level >= 2 ? p.crit : l.level === 1 ? p.queue : p.run;
            dot(cr, c, x0 + 2, y + 8);
            const tx = x0 + 16, tw = inner - 16;
            const ew = measure(l.elapsed, PX.row, SB);
            text(cr, l.elapsed, PX.row, SB, l.level === 0 ? p.text : c, tx + tw - ew - 4, y + 1, ew + 4, 18, 1);
            text(cr, l.title, PX.row, SB, p.text, tx, y + 1, tw - ew - 8, 18);
            text(cr, l.detail, PX.sub, N, p.sub, tx, y + 18, tw, 15);
            roundRect(cr, tx, y + l.h - 5, tw, 2.5, 1.25);
            set(cr, p.track);
            cr.fill();
            if (l.frac !== null) {
                roundRect(cr, tx, y + l.h - 5, tw * l.frac, 2.5, 1.25);
                set(cr, c);
                cr.fill();
            }
            links.push({x: x0 - 6, y, w: inner + 12, h: l.h, url: l.url});
            break;
        }
        case 'more':
            text(cr, l.text, PX.sub, N, p.sub, l.flush ? x0 : x0 + 32, y, inner - (l.flush ? 0 : 32), 18);
            break;
        case 'rest': {
            text(cr, 'No jobs:', PX.sub, N, p.sub, x0, y, 60, 26);
            let x = x0 + 56;
            const widths = l.chips.map(c => measure(c.label, PX.code, B) + 10);
            let shown = 0;
            for (let i = 0; i < widths.length; i++) {
                const left = widths.length - i - 1;
                const reserve = left > 0 ? measure(`+${left}`, PX.code, B) + 6 : 0;
                if (x + widths[i] + reserve > x0 + inner) break;
                const c = l.chips[i], color = c.offline ? p.off : p.sub;
                roundRect(cr, x, y + 5, widths[i], 17, 5);
                if (c.offline) {
                    set(cr, color);
                    cr.setLineWidth(1);
                    cr.setDash([3, 2], 0);
                    cr.stroke();
                    cr.setDash([], 0);
                } else {
                    set(cr, p.cellBg);
                    cr.fill();
                }
                text(cr, c.label, PX.code, B, color, x, y + 5, widths[i], 17, 0.5);
                x += widths[i] + 5;
                shown++;
            }
            if (shown < l.chips.length) text(cr, `+${l.chips.length - shown}`, PX.code, B, p.sub, x, y + 5, Math.max(1, x0 + inner - x), 17);
            break;
        }
        case 'waitHead':
            text(cr, 'Waiting', PX.head, SB, p.text, x0, y, inner * 0.5, 28);
            text(cr, l.right, PX.sub, N, p.sub, x0 + inner * 0.3, y, inner * 0.7, 28, 1);
            break;
        case 'queue': {
            const c = l.level >= 2 ? p.crit : l.level === 1 ? p.queue : p.sub;
            dot(cr, c, x0 + 2, y + 8);
            text(cr, l.name, PX.row, SB, p.text, x0 + 16, y, inner * 0.55, 22);
            text(cr, l.right, PX.sub, N, c, x0 + inner * 0.55, y, inner * 0.45, 22, 1);
            links.push({x: x0 - 6, y, w: inner + 12, h: l.h, url: l.url});
            break;
        }
        case 'queueMore':
            text(cr, l.text, PX.sub, N, p.sub, x0 + 16, y, inner - 16, 18);
            break;
        case 'waitJobs':
            text(cr, l.text, PX.sub, N, p.queue, x0 + 16, y, inner - 16, 20);
            break;
        case 'foot':
            set(cr, p.sep);
            cr.setLineWidth(1);
            cr.moveTo(x0, y + 4.5);
            cr.lineTo(x0 + inner, y + 4.5);
            cr.stroke();
            text(cr, l.text, PX.sub, N, p.faint, x0, y + 6, inner, l.h - 6);
            break;
        }
        y += l.h;
    }
    return links;
}

// The link under a click at (x, y) in card DIP, or null.
export function linkAt(links, x, y) {
    const l = links.find(k => k.url && x >= k.x && x <= k.x + k.w && y >= k.y && y < k.y + k.h);
    return l ? l.url : null;
}
