// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for macOS - the menu bar pill (the same design as Windows and GNOME, sized for the 22 pt menu bar),
// the card shown as the first item of the menu, and the menu. The GitHub rounds run on a background queue.
import AppKit

// MARK: - Drawing

extension RGB {
    var ns: NSColor { NSColor(srgbRed: r, green: g, blue: b, alpha: a) }
}

enum Pill {
    static let h: CGFloat = 22, pad: CGFloat = 3, cell: CGFloat = 26, title: CGFloat = 34, gap: CGFloat = 2
    static let code: CGFloat = 7.5, value: CGFloat = 10.5, titleCode: CGFloat = 8.5
}

private enum Font {
    static let cardTitle: CGFloat = 15, head: CGFloat = 12, row: CGFloat = 11.5, sub: CGFloat = 10.5, code: CGFloat = 9
}

private func font(_ size: CGFloat, _ weight: NSFont.Weight) -> NSFont { NSFont.monospacedDigitSystemFont(ofSize: size, weight: weight) }

private func measure(_ s: String, _ size: CGFloat, _ weight: NSFont.Weight) -> CGFloat {
    s.isEmpty ? 0 : ceil(NSAttributedString(string: s, attributes: [.font: font(size, weight)]).size().width)
}

/// Draws text centred vertically in the rect; align 0 left, 0.5 centre, 1 right; cut with … to the width. Flipped coordinates.
private func text(_ s: String, _ size: CGFloat, _ weight: NSFont.Weight, _ color: RGB, _ rect: NSRect, align: CGFloat = 0) {
    if s.isEmpty || rect.width < 1 { return }
    let f = font(size, weight)
    let para = NSMutableParagraphStyle()
    para.lineBreakMode = .byTruncatingTail
    para.alignment = align == 0 ? .left : align == 1 ? .right : .center
    let attrs: [NSAttributedString.Key: Any] = [.font: f, .foregroundColor: color.ns, .paragraphStyle: para]
    let h = ceil(f.ascender - f.descender)
    NSAttributedString(string: s, attributes: attrs).draw(with: NSRect(x: rect.minX, y: rect.midY - h / 2, width: rect.width, height: h),
                                                         options: [.usesLineFragmentOrigin, .truncatesLastVisibleLine])
}

private func rounded(_ r: NSRect, _ radius: CGFloat) -> NSBezierPath {
    let rr = min(radius, r.width / 2, r.height / 2)
    return NSBezierPath(roundedRect: r, xRadius: rr, yRadius: rr)
}

private func fill(_ path: NSBezierPath, _ c: RGB, alpha: Double? = nil) {
    (alpha.map { c.with(alpha: $0) } ?? c).ns.setFill()
    path.fill()
}

/// The card and pill background: bg1 at the top to bg2 at the bottom (DESIGN.md), in flipped coordinates.
private func background(_ path: NSBezierPath, _ p: Palette) {
    NSGradient(starting: p.bg1.ns, ending: p.bg2.ns)?.draw(in: path, angle: 90)
}

/// A cell is at least its base width and grows to fit its value ("1.2k", "999").
func cellWidth(_ c: Cell) -> CGFloat {
    let v = measure(c.value, Pill.value, .bold) + 1
    if c.kind == "title" && c.code == "CI" { return max(Pill.title, ceil((v + 4) / 0.58)) }
    if c.kind == "title" { return max(Pill.cell, ceil(max(v, measure(c.code, Pill.code, .bold) + 1) + 8)) }   // "Old CI data"
    return max(Pill.cell, ceil(v + 6))
}

func pillSize(_ cells: [Cell]) -> NSSize {
    NSSize(width: Pill.pad * 2 + cells.reduce(0) { $0 + cellWidth($1) + Pill.gap }, height: Pill.h)
}

func drawPill(_ cells: [Cell], _ p: Palette) {
    let size = pillSize(cells)
    let shape = rounded(NSRect(x: 0.5, y: 0.5, width: size.width - 1, height: size.height - 1), (size.height - 1) / 2)
    background(shape, p)
    p.edge.ns.setStroke()
    shape.lineWidth = 1
    shape.stroke()
    var x = Pill.pad
    for c in cells {
        let w = cellWidth(c)
        drawCell(c, NSRect(x: x, y: 2, width: w, height: Pill.h - 4), p)
        x += w + Pill.gap
    }
}

private func drawCell(_ c: Cell, _ r: NSRect, _ p: Palette) {
    if c.kind == "title" {
        fill(rounded(r, 7), c.level >= 2 ? p.crit : p.run, alpha: p.titleA)
        if c.code != "CI" {   // "Old CI data" needs the cell's width: its label over the number, as on the other cells
            text(c.code, Pill.code, .bold, p.sub, NSRect(x: r.minX, y: r.minY + 0.5, width: r.width, height: r.height * 0.42), align: 0.5)
            text(c.value, Pill.value, .bold, p.text, NSRect(x: r.minX, y: r.minY + r.height * 0.36, width: r.width, height: r.height * 0.64), align: 0.5)
            return
        }
        text("CI", Pill.titleCode, .bold, p.sub, NSRect(x: r.minX + 2, y: r.minY, width: r.width * 0.45, height: r.height), align: 0.5)
        text(c.value, Pill.value, .bold, c.level >= 2 ? p.crit : p.text, NSRect(x: r.minX + r.width * 0.42, y: r.minY, width: r.width * 0.58 - 2, height: r.height), align: 0.5)
        return
    }
    var accent = p.text, code = p.sub, filled = false, outline = false
    if c.kind == "queue" {
        let any = c.value != "0" && c.value != loadingText && c.value != unknownText   // unknown is drawn faint, like 0
        accent = !any ? p.faint : c.level >= 2 ? p.crit : c.level == 1 ? p.queue : p.text
        filled = any && c.level >= 1
    } else if c.state == "busy" {
        accent = p.run; filled = true
    } else if c.state == "idle" {
        accent = p.sub
    } else if c.state == "offline" {
        accent = p.off; code = p.off; outline = true
    } else {
        accent = p.faint
    }
    let shape = rounded(r.insetBy(dx: outline ? 0.6 : 0, dy: outline ? 0.6 : 0), 7)
    if filled { fill(shape, accent, alpha: p.fillA) }
    else if !outline { fill(shape, p.cellBg) }
    else {
        // Offline: a dashed outline, so the state never relies on colour alone.
        accent.with(alpha: 200 / 255).ns.setStroke()
        shape.lineWidth = 1.2
        shape.setLineDash([3.6, 2.4], count: 2, phase: 0)
        shape.stroke()
    }
    text(c.code, Pill.code, .bold, code, NSRect(x: r.minX, y: r.minY + 0.5, width: r.width, height: r.height * 0.42), align: 0.5)
    text(c.value, Pill.value, .bold, accent, NSRect(x: r.minX, y: r.minY + r.height * 0.36, width: r.width, height: r.height * 0.64), align: 0.5)
}

private func chip(_ s: String, _ color: RGB, _ p: Palette, right: CGFloat, y: CGFloat) -> CGFloat {
    let w = measure(s, Font.head, .semibold) + 14
    let r = NSRect(x: right - w, y: y, width: w, height: 22)
    fill(rounded(r, 11), color, alpha: p.fillA)
    text(s, Font.head, .semibold, color, r, align: 0.5)
    return w
}

private func dot(_ color: RGB, _ x: CGFloat, _ y: CGFloat) {
    fill(NSBezierPath(ovalIn: NSRect(x: x, y: y, width: 7, height: 7)), color)
}

struct CardLink { var rect: NSRect, url: String }

func cardSize(_ lines: [CardLine]) -> NSSize { NSSize(width: CGFloat(CardMetrics.w), height: CGFloat(cardHeight(lines))) }

/// Draws the lines from cardLines (Core.swift); returns the clickable areas.
@discardableResult
func drawCard(_ lines: [CardLine], _ p: Palette) -> [CardLink] {
    let size = cardSize(lines), M = CardMetrics.self
    let shape = rounded(NSRect(x: 0.5, y: 0.5, width: size.width - 1, height: size.height - 1), CGFloat(M.radius))
    background(shape, p)
    p.edge.ns.setStroke()
    shape.lineWidth = 1
    shape.stroke()
    let x0 = CGFloat(M.pad), inner: CGFloat = size.width - 2 * x0
    var y: CGFloat = x0
    var links: [CardLink] = []
    for l in lines {
        let h = CGFloat(l.h)
        switch l.kind {
        case "header":
            text("CI now", Font.cardTitle, .semibold, p.text, NSRect(x: x0, y: y, width: inner * 0.4, height: 28))
            if l.known {   // loading or no account can read: counts would look like real zeros
                let qw = chip("\(thousands(l.queued)) queued", l.queued == 0 ? p.faint : p.queue, p, right: x0 + inner, y: y + 3)
                _ = chip("\(thousands(l.running)) running", l.running == 0 ? p.faint : p.run, p, right: x0 + inner - qw - 8, y: y + 3)
            }
        case "sub":
            text(l.text, Font.sub, .regular, p.sub, NSRect(x: x0, y: y, width: inner, height: 18))
        case "problem":
            let r = NSRect(x: x0, y: y + 3, width: inner, height: 24)
            fill(rounded(r, 6), p.crit, alpha: p.problemA)
            text(l.text, Font.sub, .regular, p.dark ? p.text : p.crit, r.insetBy(dx: 8, dy: 0))
        case "note":
            let r = NSRect(x: x0, y: y + 3, width: inner, height: 24)
            fill(rounded(r, 6), p.cellBg)
            text(l.text, Font.sub, .regular, p.text, r.insetBy(dx: 8, dy: 0))
        case "nothing":
            text(l.text, Font.head, .semibold, p.sub, NSRect(x: x0, y: y, width: inner, height: 40), align: 0.5)
        case "machine":
            let badge = NSRect(x: x0, y: y + 5, width: 26, height: 18)
            let accent = l.level == 2 ? p.crit : p.run
            fill(rounded(badge, 5), accent, alpha: p.badgeA)
            text(l.code, Font.code, .bold, accent, badge, align: 0.5)
            let right = min(inner * 0.6, max(measure(l.right, Font.sub, .regular), measure(l.detail, Font.sub, .regular)) + 4)
            let left = inner - right - 40
            text(l.name, Font.head, .semibold, p.text, NSRect(x: x0 + 32, y: y, width: left, height: 26))
            text(l.text, Font.sub, .semibold, l.level == 2 ? p.crit : p.sub, NSRect(x: x0 + 32, y: y + 22, width: left, height: 18))
            text(l.right, Font.sub, .regular, p.text, NSRect(x: x0 + inner - right, y: y, width: right, height: 26), align: 1)
            text(l.detail, Font.sub, .regular, p.sub, NSRect(x: x0 + inner - right, y: y + 22, width: right, height: 18), align: 1)
        case "job":
            let c = l.level >= 2 ? p.crit : l.level == 1 ? p.queue : p.run
            dot(c, x0 + 2, y + 8)
            let tx = x0 + 16, tw = inner - 16
            let ew = measure(l.elapsedText, Font.row, .semibold)
            text(l.elapsedText, Font.row, .semibold, l.level == 0 ? p.text : c, NSRect(x: tx + tw - ew - 4, y: y + 1, width: ew + 4, height: 18), align: 1)
            text(l.title, Font.row, .semibold, p.text, NSRect(x: tx, y: y + 1, width: tw - ew - 8, height: 18))
            text(l.detail, Font.sub, .regular, p.sub, NSRect(x: tx, y: y + 18, width: tw, height: 15))
            fill(rounded(NSRect(x: tx, y: y + h - 5, width: tw, height: 2.5), 1.25), p.track)
            if let frac = l.frac { fill(rounded(NSRect(x: tx, y: y + h - 5, width: tw * CGFloat(frac), height: 2.5), 1.25), c) }
            links.append(CardLink(rect: NSRect(x: x0 - 6, y: y, width: inner + 12, height: h), url: l.url))
        case "more":
            let ox: CGFloat = l.flush ? 0 : 32
            text(l.text, Font.sub, .regular, p.sub, NSRect(x: x0 + ox, y: y, width: inner - ox, height: 18))
        case "runHead":
            text("Running", Font.head, .semibold, p.text, NSRect(x: x0, y: y, width: inner * 0.5, height: 28))
            text(l.right, Font.sub, .regular, p.queue, NSRect(x: x0 + inner * 0.3, y: y, width: inner * 0.7, height: 28), align: 1)
        case "waitHead":
            text("Waiting", Font.head, .semibold, p.text, NSRect(x: x0, y: y, width: inner * 0.5, height: 28))
            text(l.right, Font.sub, .regular, p.sub, NSRect(x: x0 + inner * 0.3, y: y, width: inner * 0.7, height: 28), align: 1)
        case "queue":
            let c = l.level >= 2 ? p.crit : l.level == 1 ? p.queue : p.sub
            dot(c, x0 + 2, y + 8)
            let split: CGFloat = inner * (l.old ? 0.4 : 0.55)   // "Old CI data" needs more room on the right
            text(l.name, Font.row, .semibold, p.text, NSRect(x: x0 + 16, y: y, width: split - 20, height: 22))
            text(l.right, Font.sub, .regular, c, NSRect(x: x0 + split, y: y, width: inner - split, height: 22), align: 1)
            links.append(CardLink(rect: NSRect(x: x0 - 6, y: y, width: inner + 12, height: h), url: l.url))
        case "queueMore":
            text(l.text, Font.sub, .regular, p.sub, NSRect(x: x0 + 16, y: y, width: inner - 16, height: 18))
        case "foot":
            let line = NSBezierPath()
            line.move(to: NSPoint(x: x0, y: y + 4.5))
            line.line(to: NSPoint(x: x0 + inner, y: y + 4.5))
            line.lineWidth = 1
            p.sep.ns.setStroke()
            line.stroke()
            text(l.text, Font.sub, .regular, p.faint, NSRect(x: x0, y: y + 6, width: inner, height: h - 6))
        default:
            break
        }
        y += h
    }
    return links
}

/// Renders into a bitmap at the given scale (points -> pixels). Used for the status item and the test renders.
func renderImage(size: NSSize, scale: CGFloat, background: RGB? = nil, _ draw: () -> Void) -> NSBitmapImageRep {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(ceil(size.width * scale)), pixelsHigh: Int(ceil(size.height * scale)),
                               bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    // rep.size is set only after drawing: set before, AppKit would already scale points to pixels and the
    // scaleBy below would apply twice on Retina.
    NSGraphicsContext.saveGraphicsState()
    let ctx = NSGraphicsContext(bitmapImageRep: rep)!
    NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx.cgContext, flipped: true)
    ctx.cgContext.translateBy(x: 0, y: size.height * scale)
    ctx.cgContext.scaleBy(x: scale, y: -scale)
    if let background { background.ns.setFill(); NSRect(origin: .zero, size: size).fill() }
    draw()
    NSGraphicsContext.restoreGraphicsState()
    rep.size = size
    return rep
}

/// Opens only GitHub pages over https.
func openLink(_ url: String) {
    guard let u = URL(string: url), u.scheme == "https" else { return }
    NSWorkspace.shared.open(u)
}

// MARK: - The card in the menu

final class CardView: NSView {
    var lines: [CardLine] = []
    var palette = Palette.darkTheme
    private var links: [CardLink] = []
    override var isFlipped: Bool { true }
    override func draw(_ dirtyRect: NSRect) { links = drawCard(lines, palette) }

    override func mouseUp(with event: NSEvent) {
        let pt = convert(event.locationInWindow, from: nil)
        guard let l = links.first(where: { !$0.url.isEmpty && $0.rect.contains(pt) }) else { return }
        enclosingMenuItem?.menu?.cancelTracking()
        openLink(l.url)
    }
}

// MARK: - App

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    var item: NSStatusItem!
    let card = CardView(frame: NSRect(x: 0, y: 0, width: CGFloat(CardMetrics.w), height: 200))
    var cfg = Config()
    var snap = Snapshot()
    var fit = CompactFit()
    private var repaint: Timer?
    private var fitWork: DispatchWorkItem?
    private var lastFullRetry = Date()

    // The worker queue owns these: the collector, the config text it was built from, and the round number.
    private let worker = DispatchQueue(label: "ai.solarity.ci-widget.rounds")
    private var collector: Collector?
    private var configText = ""
    private var machineText: String?
    private var lastGood: Config?
    private var generation = 0

    func applicationDidFinishLaunching(_ n: Notification) {
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.autosaveName = "CIWidget"
        item.button?.imagePosition = .imageOnly
        item.button?.toolTip = "CI Widget"
        let menu = NSMenu()
        menu.delegate = self
        item.menu = menu
        render()
        worker.async { [weak self] in self?.round() }
        // Repaint every 30 s even between rounds, so ages and the "Old CI data" label stay true (common modes: also while the menu is open).
        let t = Timer(timeInterval: 30, repeats: true) { [weak self] _ in self?.tick() }
        t.tolerance = 3
        RunLoop.main.add(t, forMode: .common)
        repaint = t
        DistributedNotificationCenter.default().addObserver(self, selector: #selector(themeChanged), name: Notification.Name("AppleInterfaceThemeChangedNotification"), object: nil)
        NotificationCenter.default.addObserver(forName: NSWindow.didChangeOcclusionStateNotification, object: nil, queue: .main) { [weak self] n in
            guard let self, (n.object as? NSWindow) === self.item.button?.window else { return }
            self.scheduleFit()
        }
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            self?.retryFullPill()
        }
        scheduleFit()
    }

    @objc func themeChanged() { render() }

    // MARK: Rounds (worker queue)

    /// 1 round: reads config.json (a changed file makes a new collector), asks GitHub, then shows the snapshot.
    private func round() {
        generation += 1
        let text = (try? String(contentsOf: configFile(), encoding: .utf8)) ?? ""
        let fleet = fleetText()
        if collector == nil || text != configText || fleet != machineText {
            let c = loadConfig(lastGood: lastGood, fleet: fleet)
            machineText = fleet
            if c.error.isEmpty { lastGood = c }
            collector = Collector(c, { URLSessionFetcher($0) }, replacing: collector)
            collector?.setClock(nowMs)
            configText = (try? String(contentsOf: configFile(), encoding: .utf8)) ?? text
        }
        guard let col = collector else { return }
        let s = col.round(nowMs())
        let c = col.cfg
        let delay = col.nextDelaySec(nowMs())
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.cfg = c
            self.snap = s
            self.render()
            if self.card.window?.isVisible == true { self.updateCard() }
        }
        let gen = generation
        worker.asyncAfter(deadline: .now() + .seconds(delay)) { [weak self] in
            guard let self, self.generation == gen else { return }   // a Refresh now ran in between
            self.round()
        }
    }

    @objc func refreshNow() { worker.async { [weak self] in self?.round() } }

    // MARK: Fitting the menu bar

    /// Checks after the menu bar settles, so a transient state (a full-screen app, a screen change) is ignored.
    func scheduleFit(after delay: TimeInterval = 1.5) {
        fitWork?.cancel()
        let w = DispatchWorkItem { [weak self] in self?.checkFit() }
        fitWork = w
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: w)
    }

    /// macOS hides a status item that does not fit (left of the notch, or a crowded bar): keep the title and the queue then.
    func checkFit() {
        // The item is also occluded while the menu bar itself is hidden: nothing to fix then.
        guard NSMenu.menuBarVisible(), let w = item.button?.window else { return }
        if fit.update(visible: w.occlusionState.contains(.visible)) { render() }
    }

    /// The screen changed, or every 30 minutes while compact: try the full pill again; it turns compact again if macOS hides it.
    func retryFullPill() {
        lastFullRetry = Date()
        if fit.reset() {
            render()
            scheduleFit()
        }
    }

    func tick() {
        render()
        if card.window?.isVisible == true { updateCard() }
        if fit.compact && Date().timeIntervalSince(lastFullRetry) > 1800 { retryFullPill() }
    }

    var isDark: Bool { NSApp.effectiveAppearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua }

    func render() {
        let all = buildCells(snap, cfg, nowMs())
        let cells = fit.compact ? compactCells(all) : all
        let size = pillSize(cells)
        let scale = item.button?.window?.backingScaleFactor ?? 2
        let rep = renderImage(size: size, scale: scale) { drawPill(cells, .darkTheme) }
        let img = NSImage(size: size)
        img.addRepresentation(rep)
        item.button?.image = img
        item.button?.setAccessibilityLabel(accessibleText(all))
    }

    func updateCard() {
        let screenH = Double(item.button?.window?.screen?.visibleFrame.height ?? NSScreen.main?.visibleFrame.height ?? 800)
        card.palette = isDark ? .darkTheme : .lightTheme
        card.lines = cardLines(snap, cfg, nowMs(), maxHeight: max(400, screenH - 60))
        card.setFrameSize(cardSize(card.lines))
        card.needsDisplay = true
    }

    // MARK: Menu

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        updateCard()
        let cardItem = NSMenuItem()
        cardItem.view = card
        menu.addItem(cardItem)
        menu.addItem(.separator())
        menu.addItem(action("Refresh now", #selector(refreshNow)))
        let every = NSMenuItem(title: "Refresh every", action: nil, keyEquivalent: "")
        let sub = NSMenu()
        for (sec, label) in pollChoices {
            let it = action(label, #selector(pickPoll(_:)))
            it.tag = sec
            it.state = sec == cfg.pollSeconds ? .on : .off
            sub.addItem(it)
        }
        every.submenu = sub
        menu.addItem(every)
        menu.addItem(action("Edit config", #selector(editConfig)))
        menu.addItem(action("Open data folder", #selector(openFolder)))
        menu.addItem(action("About (version \(appVersion))", #selector(about)))
        menu.addItem(action(brandText, #selector(openBrand)))
        menu.addItem(.separator())
        menu.addItem(action("Quit CI Widget", #selector(quit)))
    }

    func action(_ title: String, _ sel: Selector) -> NSMenuItem {
        let it = NSMenuItem(title: title, action: sel, keyEquivalent: "")
        it.target = self
        return it
    }

    /// Writes poll_seconds into config.json; the next round sees the changed file and starts over with it.
    @objc func pickPoll(_ it: NSMenuItem) {
        let sec = it.tag
        worker.async { [weak self] in
            if savePollSeconds(sec) { self?.round() }
        }
    }

    @objc func editConfig() {
        _ = loadConfig(lastGood: nil)   // writes the example config when there is none
        NSWorkspace.shared.open(configFile())
    }

    @objc func openFolder() {
        try? FileManager.default.createDirectory(at: dataFolder(), withIntermediateDirectories: true)
        NSWorkspace.shared.open(dataFolder())
    }

    @objc func about() { openLink(homeURL) }
    @objc func openBrand() { openLink(brandURL) }
    @objc func quit() { NSApp.terminate(nil) }
}
