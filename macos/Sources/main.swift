// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// Entry point. With no arguments it runs the menu bar app. Test modes:
//   --self-test       model, collector and transport checks on the invented org "acme", no network
//   --render <dir>    writes PNGs of the pill and the card for the sample, heavy, failed and loading snapshots
//   --probe           1 real round against GitHub with your config; prints counts and errors, never the token
//   --version         the version, then 1 line "by Solarity AI · solarityai.com"
import AppKit

let args = CommandLine.arguments

func argValue(_ name: String) -> String? {
    guard let i = args.firstIndex(of: name), i + 1 < args.count else { return nil }
    return args[i + 1]
}

if args.contains("--version") {
    print(appVersion)
    print(brandText)
    exit(0)
}

if args.contains("--self-test") {
    let r = coreSelfTest() + gitHubSelfTest()
    print("\(r.passed) passed, \(r.failed) failed")
    exit(r.failed == 0 ? 0 : 1)
}

if args.contains("--probe") {
    let cfg = loadConfig(lastGood: nil)
    let s = Collector(cfg, { URLSessionFetcher($0) }).round(nowMs())
    let output = DisplayText(s, cfg)
    if !cfg.error.isEmpty { print(output.clean(cfg.error)) }
    print("\(count(s.reposWatched, "repo", "repos")) watched, \(count(s.runningCount, "job", "jobs")) running, \(count(s.queuedCount, "run", "runs")) queued")
    for m in s.machines { print("  \(m.code) \(m.name): \(m.state), \(count(m.jobs.count, "job", "jobs"))") }
    for a in s.accounts { print("  account \(a.name): \(a.error.isEmpty ? "ok" : output.clean(a.error)), \(a.callsLastHour) calls, \(a.remaining) left") }
    if !s.note.isEmpty { print("  note: \(output.note(s.note))") }
    exit(s.firstError.isEmpty ? 0 : 1)
}

if let dir = argValue("--render") {
    try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
    let cfg = sampleConfig()
    func write(_ rep: NSBitmapImageRep, _ name: String) {
        try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: "\(dir)/\(name).png"))
    }
    let later = testNow + 12 * 60000
    let shots: [(String, Snapshot, Double)] = [("sample", sampleSnapshot(), testNow), ("heavy", heavySnapshot(cfg), testNow), ("failed", failedSnapshot(), testNow),
        ("paused", pausedSnapshot(), testNow), ("loading", Snapshot(), testNow), ("old", sampleSnapshot(), later), ("old-quiet", quietSnapshot(cfg), later),
        ("old-repo", oneRepoFails(cfg, [testNow + 60000, later]), later)]
    for (name, snap, at) in shots {
        let cells = buildCells(snap, cfg, at)
        let size = pillSize(cells)
        let bar = NSSize(width: size.width + 24, height: 24)
        for scale: CGFloat in [1, 2] {
            write(renderImage(size: bar, scale: scale, background: RGB(0.12, 0.12, 0.13)) {
                NSGraphicsContext.current?.cgContext.translateBy(x: 12, y: 1)
                drawPill(cells, .darkTheme)
            }, "mac-pill-\(name)-\(Int(scale * 100))")
        }
        if name == "loading" { continue }
        for (theme, p) in [("dark", Palette.darkTheme), ("light", Palette.lightTheme)] {
            let lines = cardLines(snap, cfg, at, maxHeight: 700)
            write(renderImage(size: cardSize(lines), scale: 2) { _ = drawCard(lines, p) }, "mac-card-\(theme)-\(name)")
        }
    }
    print("rendered to \(dir)")
    exit(0)
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
