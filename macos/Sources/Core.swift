// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for macOS - the shared core: config, JSON, the model (jobs, machines, queues), the collector that reads
// GitHub through a Fetcher, the pill cells, the card lines and the self-test. Mirrors windows/src/Config.cs, Model.cs,
// GitHub.cs and the GNOME port's model.js / github.js. Foundation only, so it also builds and tests on Linux
// (swift:6.0 Docker). Times are milliseconds since 1970; 0 = unknown.
import Foundation

let appVersion = "1.17.0"
let homeURL = "https://github.com/Solarity-AI/github-actions-monitor-widget"
// The menu's brand line (never on the pill) and the site it opens; the same text on Windows and GNOME.
let brandText = "by Solarity AI \u{00B7} solarityai.com", brandURL = "https://solarityai.com"
let cloudName = "GitHub cloud", cloudCode = "GH", waitingName = "Waiting for a runner", waitingCode = "WT", otherName = "Unknown machine"
let loadingText = "\u{2026}", unknownText = "\u{2013}"
let maxPillMachines = 8
let pollChoices: [(Int, String)] = [(10, "10 seconds"), (30, "30 seconds"), (60, "1 minute"), (120, "2 minutes"), (300, "5 minutes"), (600, "10 minutes")]

func nowMs() -> Double { Date().timeIntervalSince1970 * 1000 }

// MARK: - Colours (DESIGN.md tokens; the menu bar pill is always dark, the card follows the system theme)

struct RGB: Equatable {
    var r: Double, g: Double, b: Double, a: Double = 1

    init(_ r: Double, _ g: Double, _ b: Double, _ a: Double = 1) {
        self.r = r; self.g = g; self.b = b; self.a = a
    }

    init(hex: String, alpha: Double = 1) {
        let s = hex.hasPrefix("#") ? String(hex.dropFirst()) : hex
        let v = UInt32(s, radix: 16) ?? 0
        self.init(Double((v >> 16) & 0xFF) / 255, Double((v >> 8) & 0xFF) / 255, Double(v & 0xFF) / 255, alpha)
    }

    func with(alpha: Double) -> RGB { RGB(r, g, b, alpha) }
}

struct Palette {
    let dark: Bool
    let bg1, bg2, text, sub, faint, run, queue, crit, off, link, track, sep, cellBg, edge: RGB
    let fillA, titleA, badgeA, problemA: Double

    static let darkTheme = Palette(
        dark: true, bg1: RGB(hex: "2A2A40"), bg2: RGB(hex: "18182A"), text: RGB(hex: "F8FAFC"), sub: RGB(hex: "A5ABC3"), faint: RGB(hex: "7C829C"),
        run: RGB(hex: "34D399"), queue: RGB(hex: "FBBF24"), crit: RGB(hex: "F87171"), off: RGB(hex: "6B7280"), link: RGB(hex: "93C5FD"),
        track: RGB(1, 1, 1, 40 / 255), sep: RGB(1, 1, 1, 30 / 255), cellBg: RGB(1, 1, 1, 22 / 255), edge: RGB(0, 0, 0, 70 / 255),
        fillA: 40 / 255, titleA: 34 / 255, badgeA: 48 / 255, problemA: 40 / 255)
    static let lightTheme = Palette(
        dark: false, bg1: RGB(hex: "FFFFFF"), bg2: RGB(hex: "EEF1F8"), text: RGB(hex: "111827"), sub: RGB(hex: "5B6478"), faint: RGB(hex: "6B7280"),
        run: RGB(hex: "047857"), queue: RGB(hex: "92400E"), crit: RGB(hex: "B91C1C"), off: RGB(hex: "9CA3AF"), link: RGB(hex: "1D4ED8"),
        track: RGB(17 / 255, 24 / 255, 39 / 255, 46 / 255), sep: RGB(17 / 255, 24 / 255, 39 / 255, 30 / 255),
        cellBg: RGB(17 / 255, 24 / 255, 39 / 255, 16 / 255), edge: RGB(15 / 255, 23 / 255, 42 / 255, 34 / 255),
        fillA: 28 / 255, titleA: 24 / 255, badgeA: 30 / 255, problemA: 26 / 255)
}

// MARK: - JSON (the same loose reading as Json in Config.cs)

enum JSON: Decodable, Equatable {
    case null, bool(Bool), number(Double), string(String), array([JSON]), object([String: JSON])

    init(from decoder: Decoder) throws {
        let c = try decoder.singleValueContainer()
        if c.decodeNil() { self = .null }
        else if let b = try? c.decode(Bool.self) { self = .bool(b) }
        else if let n = try? c.decode(Double.self) { self = .number(n) }
        else if let s = try? c.decode(String.self) { self = .string(s) }
        else if let a = try? c.decode([JSON].self) { self = .array(a) }
        else { self = .object(try c.decode([String: JSON].self)) }
    }

    static func parse(_ data: Data) -> JSON? { try? JSONDecoder().decode(JSON.self, from: data) }
    static func parse(_ text: String) -> JSON? { parse(Data(text.utf8)) }

    subscript(_ k: String) -> JSON? {
        if case .object(let o) = self { return o[k] }
        return nil
    }

    var array: [JSON]? {
        if case .array(let a) = self { return a }
        return nil
    }

    var isObject: Bool {
        if case .object = self { return true }
        return false
    }

    func str(_ k: String) -> String {
        switch self[k] {
        case .string(let s)?: return s
        case .number(let n)?: return n == n.rounded() && abs(n) < 1e15 ? String(Int64(n)) : String(n)
        case .bool(let b)?: return b ? "true" : "false"
        default: return ""
        }
    }

    func int(_ k: String) -> Int {
        var d: Double?
        switch self[k] {
        case .number(let n)?: d = n
        case .string(let s)?: d = s.trimmingCharacters(in: .whitespaces).isEmpty ? 0 : Double(s.trimmingCharacters(in: .whitespaces))
        default: d = nil
        }
        guard let v = d, v.isFinite else { return 0 }
        return Int(max(-1e15, min(1e15, v)).rounded())
    }

    func bool(_ k: String, _ dflt: Bool) -> Bool {
        if case .bool(let b)? = self[k] { return b }
        return dflt
    }

    func strings(_ k: String) -> [String] {
        switch self[k] {
        case .array(let a)?:
            return a.compactMap { v -> String? in
                if case .string(let s) = v, !s.trimmingCharacters(in: .whitespaces).isEmpty { return s.trimmingCharacters(in: .whitespaces) }
                return nil
            }
        case .string(let s)? where !s.trimmingCharacters(in: .whitespaces).isEmpty: return [s.trimmingCharacters(in: .whitespaces)]
        default: return []
        }
    }
}

// MARK: - Config (~/.ci-widget/config.json, the same file and keys as Windows; CIWIDGET_HOME overrides the folder)

struct AccountConfig: Equatable {
    var name = "GitHub", ghUser = "", tokenEnv = "", api = "https://api.github.com"
    var orgs: [String] = [], users: [String] = [], repos: [String] = [], runnerOrgs: [String] = [], runnerRepos: [String] = []
    var auto = true
}

struct MachineRule: Equatable {
    var name: String, code: String, patterns: [String]
    var aliases: [String] = [], prefixes: [String] = [], former: [String] = []
    var os = ""

    var identifiers: [String] { ([name] + aliases + former).map { $0.lowercased() } }

    func matches(_ host: String) -> Bool {
        let key = host.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        let base = key.replacingOccurrences(of: #"\s+(pc|mac|desktop|laptop|host)$"#, with: "", options: .regularExpression)
        return identifiers.contains { key == $0 || base == $0 }
    }

    func hasPrefix(_ registration: String) -> Bool {
        if prefixes.contains(where: { registration.hasPrefix($0.lowercased()) }) { return true }
        return identifiers.contains { alias in
            guard registration.hasPrefix(alias) else { return false }
            return registration.dropFirst(alias.count).first.map { "-_ .".contains($0) } ?? true
        }
    }
}

struct ConfigError: Error, CustomStringConvertible {
    let description: String
}

struct Config {
    var accounts: [AccountConfig] = [AccountConfig()]
    var machines: [MachineRule] = []
    var exclude: [String] = []
    var pollSeconds = 30, maxCallsPerHour = 900, queueWarnMinutes = 10, queueCritMinutes = 30
    var error = ""

    static let example = """
    {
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

    """

    /// Throws on a file that is not a JSON object, like Config.Parse.
    static func parse(_ text: String, fleet: String? = nil) throws -> Config {
        guard let root = JSON.parse(text) else { throw ConfigError(description: "the file is not valid JSON") }
        guard root.isObject else { throw ConfigError(description: "the file is not a JSON object") }
        var c = Config()
        c.accounts = []
        for d in root["accounts"]?.array ?? [] where d.isObject {
            var a = AccountConfig()
            a.ghUser = d.str("gh_user")
            a.tokenEnv = d.str("token_env")
            a.name = d.str("name").isEmpty ? (a.ghUser.isEmpty ? "GitHub" : a.ghUser) : d.str("name")
            let api = d.str("api")
            if !api.isEmpty { a.api = api.replacingOccurrences(of: "/+$", with: "", options: .regularExpression) }
            a.orgs = d.strings("orgs"); a.users = d.strings("users"); a.repos = d.strings("repos")
            a.runnerOrgs = d.strings("runner_orgs"); a.runnerRepos = d.strings("runner_repos")
            a.auto = a.orgs.isEmpty && a.users.isEmpty && a.repos.isEmpty
            c.accounts.append(a)
        }
        if c.accounts.isEmpty { c.accounts = [AccountConfig()] }
        for d in root["machines"]?.array ?? [] where d.isObject {
            let r = MachineRule(name: d.str("name"), code: String(d.str("code").prefix(3)), patterns: d.strings("runners"))
            if !r.name.isEmpty { c.machines.append(r) }
        }
        if let fleet {
            // The Machines widget owns display names. Retain only CI patterns for a known host.
            guard let source = JSON.parse(fleet), let entries = source["machines"]?.array, !entries.isEmpty else {
                throw ConfigError(description: "could not read the Machines widget list")
            }
            let legacy = c.machines
            c.machines = try entries.map { d in
                let name = d.str("name").trimmingCharacters(in: .whitespacesAndNewlines)
                guard !name.isEmpty else { throw ConfigError(description: "missing machine name") }
                let code = String(d.str("code").trimmingCharacters(in: .whitespaces).prefix(3))
                var r = MachineRule(name: name, code: code, patterns: [], aliases: d.strings("ssh") + d.strings("seat"),
                                    prefixes: d.strings("runners"), former: d.strings("former"), os: d.str("os"))
                r.patterns = legacy.filter { r.matches($0.name) }.flatMap { $0.patterns }
                return r
            }
            if let i = c.accounts.firstIndex(where: { $0.api.lowercased() == "https://api.github.com" }) {
                for path in source.strings("runnerSources") {
                    let parts = path.components(separatedBy: "/")
                    guard parts.dropFirst().allSatisfy({ $0 != "." && $0 != ".." && $0.range(of: "^[A-Za-z0-9_.-]+$", options: .regularExpression) != nil }) else { continue }
                    let scope = parts.dropFirst().joined(separator: "/")
                    if parts.count == 2 && parts[0] == "orgs" && !c.accounts[i].runnerOrgs.contains(where: { $0.lowercased() == scope.lowercased() }) {
                        c.accounts[i].runnerOrgs.append(scope)
                    } else if parts.count == 3 && parts[0] == "repos" && !c.accounts[i].runnerRepos.contains(where: { $0.lowercased() == scope.lowercased() }) {
                        c.accounts[i].runnerRepos.append(scope)
                    }
                }
            }
        }
        c.exclude = root.strings("exclude_repos")
        var n = root.int("poll_seconds")
        if n > 0 { c.pollSeconds = max(10, min(600, n)) }
        n = root.int("max_calls_per_hour")
        if n > 0 { c.maxCallsPerHour = max(60, min(4500, n)) }
        n = root.int("queue_warn_minutes")
        if n > 0 { c.queueWarnMinutes = n }
        n = root.int("queue_crit_minutes")
        if n > 0 { c.queueCritMinutes = n }
        c.queueCritMinutes = max(c.queueCritMinutes, c.queueWarnMinutes)
        return c
    }

    /// A file that can't be parsed (saved half-way) keeps the last good config, with the reason in error.
    static func fromText(_ text: String, lastGood: Config?, fleet: String? = nil) -> Config {
        do {
            return try parse(text, fleet: fleet)
        } catch {
            var c = lastGood ?? Config()
            c.error = "config.json: \(error)\(lastGood != nil ? " (still using the last good config)" : "")"
            return c
        }
    }

    func excluded(_ repo: String) -> Bool { exclude.contains { glob($0, repo) } }

    /// Writes poll_seconds into the config text, keeping everything else as the user wrote it.
    static func withPollSeconds(_ text: String, _ sec: Int) -> String {
        if let rx = try? NSRegularExpression(pattern: "(\"poll_seconds\"\\s*:\\s*)(\"(?:[^\"\\\\]|\\\\.)*\"|[-+.0-9eE]+|true|false|null)"),
           let m = rx.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)) {
            return rx.replacementString(for: m, in: text, offset: 0, template: "$1\(sec)").isEmpty ? text
                : (text as NSString).replacingCharacters(in: m.range, with: rx.replacementString(for: m, in: text, offset: 0, template: "$1\(sec)"))
        }
        guard let brace = text.firstIndex(of: "{") else { return example.replacingOccurrences(of: "\"poll_seconds\": 30", with: "\"poll_seconds\": \(sec)") }
        let after = text[text.index(after: brace)...]
        let empty = after.drop(while: { $0.isWhitespace }).hasPrefix("}")
        return String(text[...brace]) + "\n  \"poll_seconds\": \(sec)" + (empty ? "" : ",") + after
    }
}

// MARK: - Machines

func glob(_ pattern: String, _ text: String) -> Bool {
    let esc = NSRegularExpression.escapedPattern(for: pattern).replacingOccurrences(of: "\\*", with: ".*").replacingOccurrences(of: "\\?", with: ".")
    guard let rx = try? NSRegularExpression(pattern: "^" + esc + "$", options: [.caseInsensitive]) else { return false }
    return rx.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)) != nil
}

func isCloudRunner(_ runner: String) -> Bool {
    let r = runner.lowercased()
    return r.hasPrefix("github actions") || r.hasPrefix("hosted agent")
}

private let cloudLabelRx = try? NSRegularExpression(pattern: "^(ubuntu|windows|macos)-(latest|slim|\\d)[\\w.-]*$", options: [.caseInsensitive])
private let macOSRx = try? NSRegularExpression(pattern: "^(mac|macos|mac os|osx|darwin)(\\b|$)", options: [.caseInsensitive])

func isMacOS(_ s: String) -> Bool {
    let t = s.trimmingCharacters(in: .whitespaces)
    guard !t.isEmpty, let rx = macOSRx else { return false }
    return rx.firstMatch(in: t, range: NSRange(t.startIndex..., in: t)) != nil
}

func isCloudLabels(_ labels: [String]) -> Bool {
    let tags = labels.map { $0.trimmingCharacters(in: .whitespaces).lowercased() }.filter { !$0.isEmpty }
    if tags.isEmpty || tags.contains("self-hosted") { return false }
    guard let rx = cloudLabelRx else { return false }
    return tags.contains { t in rx.firstMatch(in: t, range: NSRange(t.startIndex..., in: t)) != nil }
}

// Only a known host may supply a display name. Conflicting signals of equal strength stay unassigned.
func machineFor(_ runner: String, _ rules: [MachineRule], host: String = "", labels: [String] = [], os: String = "") -> String {
    if isCloudRunner(runner) { return cloudName }
    func unique(_ predicate: (MachineRule) -> Bool) -> String? {
        let matches = rules.filter(predicate)
        return matches.count > 1 ? otherName : matches.first?.name
    }
    if !host.isEmpty, let name = unique({ $0.matches(host) }) { return name }
    let keys = labels.map { $0.lowercased().replacingOccurrences(of: "^(machine|host)[:=]", with: "", options: .regularExpression) }
    if let name = unique({ rule in keys.contains { rule.matches($0) } }) { return name }
    if !runner.isEmpty {
        let id = runner.lowercased()
        if let name = unique({ $0.hasPrefix(id) }) { return name }
        if let name = unique({ $0.patterns.contains { glob($0, runner) } }) { return name }
    }
    if isMacOS(os) || (keys.contains("self-hosted") && (keys.contains("macos") || keys.contains("darwin"))),
       let name = unique({ isMacOS($0.os) }) { return name }
    if isCloudLabels(labels) { return cloudName }
    return otherName
}

private func asciiWords(_ s: String) -> [String] {
    s.split(whereSeparator: { !($0.isASCII && ($0.isLetter || $0.isNumber)) }).map(String.init)
}

func codeFor(_ name: String, _ rules: [MachineRule]) -> String {
    for r in rules where r.name == name && !r.code.isEmpty { return r.code.uppercased() }
    if name == cloudName { return cloudCode }
    if name == waitingName { return waitingCode }
    let w = asciiWords(name.trimmingCharacters(in: .whitespaces))
    if w.count >= 2 { return (String(w[0].prefix(1)) + String(w[1].prefix(1))).uppercased() }
    if w.count == 1 { return String(w[0].prefix(2)).uppercased() }
    return "??"
}

struct JobRow {
    var account = "", repo = "", workflow = "", job = "", branch = "", event = "", url = "", runner = "", status = "in_progress"
    var step = "", stepIndex = 0, stepCount = 0, pr = 0
    var startedUtc: Double = 0, createdUtc: Double = 0
    var labels = "", machine = "", runnerID = "", runID = "", updatedAt = ""
    var readUtc: Double = 0, old = false   // the last good read of its repo (0: the snapshot's), and a newer try that failed
}

struct QueueRow {
    var repo = "", url = "", count = 0
    var oldestUtc: Double = 0
    var readUtc: Double = 0, old = false
}

struct RunnerInfo {
    var name = "", status = "", busy = false
    var id = "", machine = "", labels: [String] = [], scope = "", os = ""

    // GitHub can reuse an id in another repository. Accounts viewing the same registration share a key.
    var registrationKey: String {
        scope.lowercased() + "|" + (id.isEmpty || id == "0" ? "name:" + name.lowercased() : "id:" + id)
    }

    func applies(to repo: String) -> Bool {
        let key = scope.lowercased()
        return key.isEmpty || (key.hasSuffix("/") ? repo.hasPrefix(key) : repo == key)
    }
}

struct MachineView {
    var name: String, code: String, state = "unknown"
    var jobs: [JobRow] = []
    var runnersOnline = 0, runnersTotal = 0, runnersBusy = 0, queued = 0
    var oldestUtc: Double = 0, oldestReadUtc: Double = 0
    var configured: Bool, cloud: Bool, waiting: Bool = false
    // No online runner. When no runner list could be read (0 of 0), a running job proves its runner is online.
    var needsAttention: Bool { !cloud && !waiting && runnersOnline == 0 && (runnersTotal > 0 || jobs.isEmpty) }

    var availability: String {
        cloud ? count(jobs.count, "job", "jobs")
            : waiting ? count(jobs.count, "job starting", "jobs starting")
            : "\(runnersOnline) of \(runnersTotal) online · \(runnersBusy) busy"
    }

    func queueText(_ now: Double) -> String {
        let end = oldestReadUtc > 0 ? min(oldestReadUtc, now) : now
        let age = oldestUtc > 0 ? "\(max(0, Int((end - oldestUtc) / 60000))) min" : (queued == 0 ? "0 min" : "unknown")
        return "\(queued) queued · oldest \(age)"
    }
}

// Lower-cased, code unit by code unit; Windows' Model.CompareNames and GNOME match it (TC-284).
func cmpName(_ a: String, _ b: String) -> Bool { a.lowercased() < b.lowercased() }

/// The first wait is longer than the second, each up to its own read (no read time known: the one that began first).
private func longer(_ from: Double, _ read: Double, than from2: Double, _ read2: Double) -> Bool {
    read > 0 && read2 > 0 ? read - from > read2 - from2 : from < from2
}

/// Group registrations first. A job can name its runner, or require labels unique to a host before assignment.
func buildMachines(_ jobs: [JobRow], _ rules: [MachineRule], _ runners: [RunnerInfo]?) -> [MachineView] {
    var views: [MachineView] = [], index: [String: Int] = [:]
    func row(_ name: String, configured: Bool = false) -> Int {
        if let i = index[name.lowercased()] { return i }
        index[name.lowercased()] = views.count
        views.append(MachineView(name: name, code: codeFor(name, rules), configured: configured, cloud: name == cloudName, waiting: name == waitingName))
        return views.count - 1
    }
    for r in rules { _ = row(r.name, configured: true) }
    var targets: [(runner: RunnerInfo, name: String, labels: Set<String>)] = []
    for ri in runners ?? [] {
        let name = machineFor(ri.name, rules, host: ri.machine, labels: ri.labels, os: ri.os)
        let i = row(name)
        targets.append((ri, name, Set(ri.labels.map { $0.lowercased() })))
        views[i].runnersTotal += 1
        if ri.status == "online" { views[i].runnersOnline += 1 }
        if ri.busy { views[i].runnersBusy += 1 }
    }
    for var j in jobs {
        let labels = j.labels.lowercased().split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }
        let repo = j.repo.lowercased()
        let eligible = targets.filter { $0.runner.applies(to: repo) }
        let named = eligible.filter { j.runner.isEmpty || $0.runner.name.lowercased() == j.runner.lowercased() }
        func unique(_ hosts: [String]) -> String? {
            guard let host = hosts.first, host != otherName, hosts.allSatisfy({ $0 == host }) else { return nil }
            return host
        }
        let hasRunnerID = !j.runnerID.isEmpty && j.runnerID != "0"
        let hasRunner = !j.runner.isEmpty || hasRunnerID
        let byID = !hasRunnerID ? nil : unique(named.filter { $0.runner.id == j.runnerID }.map { $0.name })
        let byName = j.runner.isEmpty ? nil : unique(named.map { $0.name })
        j.machine = byID ?? byName ?? machineFor(j.runner, rules, host: j.machine, labels: labels)
        if j.machine == otherName && !hasRunner {
            let byLabels = labels.isEmpty ? nil : unique(eligible.filter { $0.labels.isSuperset(of: labels) }.map { $0.name })
            j.machine = byLabels ?? waitingName
        }
        let i = row(j.machine)
        if j.status == "in_progress" {
            views[i].jobs.append(j)
        } else {
            views[i].queued += 1
            if j.createdUtc > 0 && (views[i].oldestUtc == 0 || longer(j.createdUtc, j.readUtc, than: views[i].oldestUtc, views[i].oldestReadUtc)) {
                views[i].oldestUtc = j.createdUtc
                views[i].oldestReadUtc = j.readUtc
            }
        }
    }
    for i in views.indices {
        if views[i].runnersTotal > 0 && views[i].runnersOnline == 0 { views[i].state = "offline" }
        else if !views[i].jobs.isEmpty || views[i].runnersBusy > 0 { views[i].state = "busy" }
        else if views[i].runnersOnline > 0 { views[i].state = "idle" }
        views[i].jobs.sort { $0.startedUtc < $1.startedUtc }
    }
    var order = views.filter { !$0.cloud && !$0.waiting } + views.filter { $0.waiting } + views.filter { $0.cloud }
    uniqueCodes(&order, rules)
    return order
}

private func uniqueCodes(_ machines: inout [MachineView], _ rules: [MachineRule]) {
    var used: Set<String> = [cloudCode], own: Set<String> = []
    for r in rules where !r.code.isEmpty {
        used.insert(r.code.uppercased())
        own.insert(r.name.lowercased())
    }
    var derived: [Int] = [], rest: [Int] = []
    for (i, mv) in machines.enumerated() where mv.name != cloudName && !own.contains(mv.name.lowercased()) {
        if mv.configured { derived.append(i) } else { rest.append(i) }
    }
    rest.sort { cmpName(machines[$0].name, machines[$1].name) }
    for i in derived + rest {
        machines[i].code = freeCode(machines[i].name, machines[i].code, used)
        used.insert(machines[i].code)
    }
}

private func freeCode(_ name: String, _ code: String, _ used: Set<String>) -> String {
    if !used.contains(code) { return code }
    let letters = Array(name.uppercased().filter { $0.isASCII && ($0.isLetter || $0.isNumber) })
    guard let first = letters.first else { return code }
    for i in 1..<max(1, letters.count) where !used.contains("\(first)\(letters[i])") { return "\(first)\(letters[i])" }
    for d in 2...9 where !used.contains("\(first)\(d)") { return "\(first)\(d)" }
    return code
}

// MARK: - GitHub JSON -> rows

private let isoPlain: ISO8601DateFormatter = {
    let f = ISO8601DateFormatter()
    f.formatOptions = [.withInternetDateTime]
    return f
}()
private let isoFrac: ISO8601DateFormatter = {
    let f = ISO8601DateFormatter()
    f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
    return f
}()

func time(_ v: JSON?) -> Double {
    guard case .string(let s)? = v, !s.isEmpty, let d = isoPlain.date(from: s) ?? isoFrac.date(from: s) else { return 0 }
    return d.timeIntervalSince1970 * 1000
}

func isoText(_ ms: Double) -> String { isoPlain.string(from: Date(timeIntervalSince1970: ms / 1000)) }

func fromRun(_ run: JSON, account: String, repo: String) -> JobRow {
    var j = JobRow()
    j.account = account
    j.repo = repo
    j.runID = run.str("id")
    j.workflow = run.str("name").isEmpty ? run.str("display_title") : run.str("name")
    j.branch = run.str("head_branch")
    j.event = run.str("event")
    j.url = run.str("html_url")
    j.status = run.str("status")
    j.createdUtc = time(run["created_at"])
    j.startedUtc = time(run["run_started_at"])
    j.updatedAt = run.str("updated_at")
    if let prs = run["pull_requests"]?.array, let first = prs.first { j.pr = first.int("number") }
    return j
}

/// The jobs of 1 run that are not done yet, each with its runner and running step.
func fromJobs(_ resp: JSON?, run: JobRow) -> [JobRow] {
    var list: [JobRow] = []
    for job in resp?["jobs"]?.array ?? [] where job.isObject {
        let st = job.str("status")
        if st == "completed" { continue }
        var j = JobRow()
        j.account = run.account; j.repo = run.repo; j.workflow = run.workflow; j.branch = run.branch; j.event = run.event; j.pr = run.pr
        j.job = job.str("name")
        j.url = job.str("html_url").isEmpty ? run.url : job.str("html_url")
        j.status = st == "in_progress" ? "in_progress" : "queued"
        j.runner = job.str("runner_name")
        j.runnerID = job.str("runner_id")
        j.machine = job.str("machine").isEmpty ? job.str("runner_machine") : job.str("machine")
        let started = time(job["started_at"]), created = time(job["created_at"])
        j.startedUtc = started != 0 ? started : run.startedUtc
        j.createdUtc = created != 0 ? created : run.createdUtc
        j.labels = (job["labels"]?.array ?? []).compactMap { v -> String? in if case .string(let s) = v { return s }; return nil }.joined(separator: ",")
        if let steps = job["steps"]?.array {
            j.stepCount = steps.count
            var i = steps.firstIndex { $0.isObject && $0.str("status") == "in_progress" }
            if i == nil { i = steps.firstIndex { $0.isObject && $0.str("status") != "completed" } }   // between steps
            if let i {
                j.stepIndex = i + 1
                j.step = steps[i].str("name")
            }
        }
        list.append(j)
    }
    return list
}

// MARK: - Text

func elapsed(_ ms: Double) -> String {
    let t = max(0, ms) / 1000
    if t < 60 { return "\(Int(t)) s" }
    if t < 3600 { return "\(Int(t / 60)) min" }
    if t < 86400 { return "\(Int(t / 3600)) h \(Int(t / 60) % 60) min" }
    return "\(Int(t / 86400)) d \(Int(t / 3600) % 24) h"
}

func thousands(_ n: Int) -> String {
    let s = String(abs(n))
    var out = ""
    for (i, ch) in s.enumerated() {
        if i > 0 && (s.count - i) % 3 == 0 { out.append(",") }
        out.append(ch)
    }
    return (n < 0 ? "-" : "") + out
}

func count(_ n: Int, _ one: String, _ many: String) -> String { "\(thousands(n)) \(n == 1 ? one : many)" }

func short(_ n: Int) -> String {
    if n < 1000 { return String(n) }
    if n < 10000 { return String(format: "%.1fk", Double(n) / 1000) }
    return "\(n / 1000)k"
}

func repoShort(_ r: String) -> String {
    guard let i = r.firstIndex(of: "/") else { return r }
    return String(r[r.index(after: i)...])
}

func whereText(_ j: JobRow) -> String { j.pr > 0 ? "PR \(j.pr)" : j.branch }

func stepText(_ j: JobRow) -> String {
    if j.stepCount == 0 { return "" }
    let s = "step \(j.stepIndex)/\(j.stepCount)"
    return j.step.isEmpty ? s : "\(s) \(j.step)"
}

func sortQueues(_ q: [QueueRow]) -> [QueueRow] {
    q.filter { $0.count > 0 }.sorted { a, b in a.oldestUtc != b.oldestUtc ? a.oldestUtc < b.oldestUtc : a.count > b.count }
}

/// 0 fine, 1 waiting long (> warn min), 2 stuck (> crit min).
func queueLevel(_ oldestUtc: Double, _ now: Double, _ warnMin: Int, _ critMin: Int) -> Int {
    if oldestUtc == 0 { return 0 }
    let m = (now - oldestUtc) / 60000
    return m > Double(critMin) ? 2 : m > Double(warnMin) ? 1 : 0
}

/// Over 1 h is long, over 6 h looks stuck (GitHub's default job limit).
func runLevel(_ ms: Double) -> Int { ms >= 6 * 3600e3 ? 2 : ms >= 3600e3 ? 1 : 0 }

func pollText(_ sec: Int) -> String { sec % 60 == 0 ? "\(sec / 60) min" : "\(sec) s" }

func clock(_ ms: Double) -> String {
    let c = Calendar.current.dateComponents([.hour, .minute], from: Date(timeIntervalSince1970: ms / 1000))
    return String(format: "%02d:%02d", c.hour ?? 0, c.minute ?? 0)
}

// MARK: - Snapshot

struct AccountHealth {
    var name = "", error = ""
    var remaining = -1, limit = -1
    var resetUtc: Double = 0
    var callsLastHour = 0
}

struct Snapshot {
    var takenUtc: Double = 0
    var jobs: [JobRow] = [], queues: [QueueRow] = [], machines: [MachineView] = [], accounts: [AccountHealth] = []
    var reposWatched = 0
    var note = ""
    var plannedNote = false       // the note is the widget's own pace (slowed, paused), not a fault
    var waitSec = 0               // the wait chosen after this round; 0 = none: poll_seconds
    var pausedUntil: Double = 0   // the planned pause's end; 0 = not paused
    var runnerNames: [String] = []
    var partialQueue = false

    /// Old data: no new round for 2 minutes after the wait the widget chose, or nothing read yet.
    func isStale(_ cfg: Config, _ now: Double) -> Bool {
        takenUtc == 0 || (now - takenUtc) / 1000 > Double((waitSec > 0 ? waitSec : cfg.pollSeconds) + 120)
    }

    var canRead: Bool { accounts.isEmpty || accounts.contains { $0.error.isEmpty } }

    /// Data that is only old: an account can still read GitHub. Every cell stays as it was; the running cell says so (#354).
    func onlyOld(_ cfg: Config, _ now: Double) -> Bool { takenUtc != 0 && canRead && isStale(cfg, now) }

    /// Where a wait or a run time ends: at the last good read, never now, so old data can't grow into a warning. A row's
    /// readUtc is the last good read of its repo, else the snapshot's.
    func asOf(_ readUtc: Double, _ now: Double) -> Double { min(readUtc > 0 ? readUtc : takenUtc > 0 ? takenUtc : now, now) }
    func runTime(_ j: JobRow, _ now: Double) -> Double { j.startedUtc > 0 ? max(0, asOf(j.readUtc, now) - j.startedUtc) : 0 }
    func queueWait(_ q: QueueRow, _ now: Double) -> Double { q.oldestUtc > 0 ? max(0, asOf(q.readUtc, now) - q.oldestUtc) : 0 }

    var runningCount: Int { jobs.filter { $0.status == "in_progress" }.count }
    var queuedCount: Int { queues.reduce(0) { $0 + $1.count } }
    /// The queue with the longest wait, nil when no wait is known.
    func longestQueue(_ now: Double) -> QueueRow? {
        var top: QueueRow?
        for q in queues where q.count > 0 && q.oldestUtc != 0 {
            if let t = top, queueWait(q, now) <= queueWait(t, now) { continue }
            top = q
        }
        return top
    }
    var firstError: String {
        guard let a = accounts.first(where: { !$0.error.isEmpty }) else { return "" }
        return "\(a.name): \(a.error)"
    }
    var apiText: String {
        var rem = -1, lim = -1
        for a in accounts where a.remaining >= 0 && (rem < 0 || a.remaining < rem) { rem = a.remaining; lim = a.limit }
        return rem < 0 ? "API: not read yet" : "API \(thousands(rem))/\(thousands(lim)) left"
    }
}

// The card and probe can contain free text from GitHub. Clean display copies only,
// keeping links, registration keys and the account names in diagnostics intact.
struct DisplayText {
    private let runners: [String]
    private let aliases: [(NSRegularExpression, String)]
    private let accounts: [String]

    init(_ s: Snapshot, _ cfg: Config) {
        runners = Set(s.runnerNames + s.jobs.map { $0.runner }).filter { !$0.isEmpty }.sorted { $0.count > $1.count }
        accounts = s.accounts.map { $0.name }
        aliases = cfg.machines.compactMap { rule in
            let names = (rule.former + rule.aliases).filter { !$0.isEmpty && $0.lowercased() != rule.name.lowercased() }
            guard !names.isEmpty else { return nil }
            let alternatives = names.map { NSRegularExpression.escapedPattern(for: $0) }.joined(separator: "|")
            let pattern = #"(?<![a-z0-9])(?:"# + alternatives + #")(?:\s+(?:pc|mac|desktop|laptop|host))?(?![a-z0-9])"#
            guard let expression = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) else { return nil }
            return (expression, NSRegularExpression.escapedTemplate(for: rule.name))
        }
    }

    func clean(_ value: String) -> String {
        var result = runners.reduce(value) { text, name in text.replacingOccurrences(of: name, with: "machine", options: .caseInsensitive) }
        for (expression, name) in aliases {
            result = expression.stringByReplacingMatches(in: result, range: NSRange(result.startIndex..., in: result), withTemplate: name)
        }
        return result
    }

    func note(_ value: String) -> String {
        for account in accounts {
            let prefix = "\(account): ", suffix = " (\(account))"
            if value.hasPrefix(prefix) { return prefix + clean(String(value.dropFirst(prefix.count))) }
            if value.hasSuffix(suffix) { return clean(String(value.dropLast(suffix.count))) + suffix }
        }
        return clean(value)
    }
}

// MARK: - Pill cells

let oldTitle = "Old CI data"

struct Cell: Equatable {
    var kind: String, code: String, value = "", state = "unknown", level = 0, spoken = ""
}

/// The title cell "CI" with the running total, 1 cell per machine (up to 8, then "+"), and the queue cell "Q".
func buildCells(_ s: Snapshot, _ cfg: Config, _ now: Double) -> [Cell] {
    var cells: [Cell] = []
    var t = Cell(kind: "title", code: "CI")
    let old = s.onlyOld(cfg, now), allFailed = !s.canRead
    if s.takenUtc == 0 && !allFailed { t.value = loadingText; t.spoken = "CI Widget: reading GitHub" }
    else if allFailed { t.value = "!"; t.level = 2; t.spoken = "CI Widget: no fresh data" }
    else { t.value = short(s.runningCount); t.spoken = count(s.runningCount, "job running", "jobs running") }
    if old { t.code = oldTitle; t.spoken += ", old CI data" }
    cells.append(t)
    // A planned pause: the last numbers stay, and a neutral cell says until when.
    if t.level == 0 && t.value != loadingText && s.pausedUntil != 0 && !(old && now >= s.pausedUntil) {
        let until = "until \(clock(s.pausedUntil))"
        cells.append(Cell(kind: "pause", code: "Paused", value: until, state: "idle", level: 0, spoken: "paused \(until)"))
    }

    var shown = 0, hiddenBusy = 0
    for m in s.machines {
        if !m.configured && m.jobs.isEmpty && m.runnersTotal == 0 { continue }
        if shown >= maxPillMachines { hiddenBusy += m.jobs.count; continue }
        let off = m.state == "offline"
        let state = off ? "offline" : count(m.jobs.count, "job", "jobs")
        let attention = m.needsAttention ? ", needs attention" : ""
        cells.append(Cell(kind: "machine", code: m.code, value: off ? unknownText : short(m.jobs.count), state: m.state, level: 0,
                          spoken: "\(m.name) \(state)\(attention), \(m.availability), \(m.queueText(s.asOf(0, now)))"))
        shown += 1
    }
    if hiddenBusy > 0 {
        cells.append(Cell(kind: "machine", code: "+", value: short(hiddenBusy), state: "busy", level: 0, spoken: "\(count(hiddenBusy, "job", "jobs")) on other machines"))
    }
    var q = Cell(kind: "queue", code: "Q")
    if t.value == loadingText || t.value == "!" {
        // No fresh data: the queue is unknown, never 0 (TC-142).
        q.value = t.value == loadingText ? loadingText : unknownText
        q.spoken = "queue unknown"
    } else {
        let queued = s.queuedCount
        q.value = short(queued)
        q.spoken = count(queued, "run queued", "runs queued")
        if let longest = s.longestQueue(now) {
            q.level = queueLevel(longest.oldestUtc, s.asOf(longest.readUtc, now), cfg.queueWarnMinutes, cfg.queueCritMinutes)
        }
    }
    cells.append(q)
    return cells
}

func accessibleText(_ cells: [Cell]) -> String { cells.map { $0.spoken }.joined(separator: ", ") }

/// The pill without its machine cells: what the menu bar keeps when it is full.
func compactCells(_ cells: [Cell]) -> [Cell] { cells.filter { $0.kind == "title" || $0.kind == "queue" } }

/// Full pill or compact pill. macOS hides a status item that does not fit the menu bar (left of the notch, or crowded):
/// a hidden pill turns compact; a screen change or a periodic retry tries the full pill again.
struct CompactFit {
    var compact = false

    /// Returns true when the state changed.
    mutating func update(visible: Bool) -> Bool {
        if visible || compact { return false }
        compact = true
        return true
    }

    mutating func reset() -> Bool {
        defer { compact = false }
        return compact
    }
}

// MARK: - Card lines

/// 1 line of the card, in points. Lines with a url open that page on a click.
struct CardLine {
    var h: Double, kind: String
    var text = "", known = false, running = 0, queued = 0
    var code = "", name = "", right = "", title = "", elapsedText = "", detail = ""
    var level = 0
    var frac: Double? = nil
    var url = "", flush = false, old = false
}

enum CardMetrics {
    static let w = 400.0, pad = 16.0, rowH = 40.0, machineH = 46.0, headH = 28.0, gap = 10.0, footH = 34.0, radius = 12.0
}

func fitCount(_ n: Int, _ room: Double, _ each: Double, _ extra: Double) -> Int {
    if Double(n) * each <= room { return n }
    return max(0, min(n, Int(((room - extra) / each).rounded(.down))))
}

func moreJobsText(_ hidden: Int, _ shown: Int, _ machine: String) -> String {
    "\(shown > 0 ? "+\(count(hidden, "more job", "more jobs"))" : count(hidden, "job", "jobs")) on \(machine)"
}

private func ago(_ ms: Double) -> String { ms < 90000 ? "" : " (\(elapsed(ms)) ago)" }

/// The card as lines, with the same height budget as the Windows card: what doesn't fit under maxHeight folds into "+N more".
func cardLines(_ s: Snapshot, _ cfg: Config, _ now: Double, maxHeight: Double = 700) -> [CardLine] {
    let M = CardMetrics.self
    var lines: [CardLine] = []
    let running = s.runningCount, queued = s.queuedCount
    let known = s.takenUtc != 0 && s.canRead
    lines.append(CardLine(h: 30, kind: "header", known: known, running: running, queued: queued))
    let fresh = s.takenUtc == 0 ? "Reading GitHub\u{2026}" : "Updated \(clock(s.takenUtc))\(ago(now - s.takenUtc))"
    // No account can read: a repo count would look like a real 0 (as the hidden chips), so show the last try (TC-281).
    lines.append(CardLine(h: 20, kind: "sub", text: s.takenUtc == 0 ? fresh
        : !known ? "Last try \(clock(s.takenUtc))\(ago(now - s.takenUtc))"
        : "\(count(s.reposWatched, "repo", "repos")) watched \u{00B7} \(fresh)"))
    let output = DisplayText(s, cfg)
    var problems: [String] = []
    if !cfg.error.isEmpty { problems.append(output.clean(cfg.error)) }
    for a in s.accounts where !a.error.isEmpty { problems.append("\(a.name): \(output.clean(a.error))") }
    if !s.note.isEmpty && !s.plannedNote { problems.append(output.note(s.note)) }
    for p in problems { lines.append(CardLine(h: 30, kind: "problem", text: p)) }
    // Left out by the widget's own pace: neutral, like the note below; else GitHub gave no details.
    if s.partialQueue { lines.append(CardLine(h: 30, kind: s.plannedNote ? "note" : "problem", text: "Some queued jobs have no machine details yet.")) }
    // The widget's own pace (slowed, paused) is no fault: a neutral line.
    if s.plannedNote { lines.append(CardLine(h: 30, kind: "note", text: s.pausedUntil != 0 ? "Paused until \(clock(s.pausedUntil)) to save the API limit" : s.note)) }
    lines.append(CardLine(h: 6, kind: "space"))
    // The heading is on the card only to say that the data is old, with 0 running jobs too.
    if s.onlyOld(cfg, now) { lines.append(CardLine(h: M.headH, kind: "runHead", right: "\(oldTitle) \u{00B7} \(count(running, "job", "jobs"))")) }

    // Reserve 1 summary row per machine before splitting the spare height among job and repo details.
    let qs = s.queues
    let fixedH = lines.reduce(0) { $0 + $1.h }
    let moreMachinesH = 22.0
    var room = maxHeight - 2 * M.pad - fixedH - M.footH - (qs.isEmpty ? 0 : M.headH + M.gap)
    let fit = fitCount(s.machines.count, room, M.machineH, moreMachinesH)
    let visible = Array(s.machines.prefix(fit)), unshown = s.machines.dropFirst(fit)
    room -= Double(fit) * M.machineH + (unshown.isEmpty ? 0 : moreMachinesH)
    let repoRows = min(5, fitCount(qs.count, room, 22, 20))
    let showMoreRepos = repoRows < qs.count && room >= Double(repoRows) * 22 + 20
    room -= Double(repoRows) * 22 + (showMoreRepos ? 20 : 0)
    let moreJobsH = Double(visible.filter { !$0.jobs.isEmpty }.count) * 20
    let showMoreJobs = room >= moreJobsH
    if showMoreJobs { room -= moreJobsH }
    var left = max(0, Int((room / M.rowH).rounded(.down)))
    var quota = [Int](repeating: 0, count: visible.count)
    var more = true
    while left > 0 && more {
        more = false
        for i in visible.indices where left > 0 && quota[i] < visible[i].jobs.count {
            quota[i] += 1
            left -= 1
            more = true
        }
    }

    let anyOk = s.accounts.contains { $0.error.isEmpty }
    if s.takenUtc != 0 && s.machines.isEmpty && anyOk && room >= 44 { lines.append(CardLine(h: 44, kind: "nothing", text: "Nothing running right now.")) }
    for (i, mv) in visible.enumerated() {
        let state = mv.needsAttention ? "Needs attention" : mv.waiting ? "\(mv.jobs.count) starting" : "\(mv.jobs.count) running"
        lines.append(CardLine(h: M.machineH, kind: "machine", text: state, code: mv.code, name: mv.name, right: mv.availability,
                              detail: mv.queueText(s.asOf(0, now)), level: mv.needsAttention ? 2 : 0))
        for j in mv.jobs.prefix(quota[i]) {
            let el = s.runTime(j, now)
            var parts: [String] = j.old ? [oldTitle] : []
            if !j.job.isEmpty && j.job != j.workflow { parts.append(j.job) }
            if !whereText(j).isEmpty { parts.append(whereText(j)) }
            if !stepText(j).isEmpty { parts.append(stepText(j)) }
            let frac: Double? = j.stepCount > 0 && j.stepIndex > 0 ? max(0.04, min(1, (Double(j.stepIndex) - 0.5) / Double(j.stepCount))) : nil
            lines.append(CardLine(h: M.rowH, kind: "job", title: output.clean("\(repoShort(j.repo)) \u{00B7} \(j.workflow)"), elapsedText: j.startedUtc != 0 ? elapsed(el) : "",
                                  detail: output.clean(parts.joined(separator: " \u{00B7} ")), level: runLevel(el), frac: frac, url: j.url))
        }
        let hidden = mv.jobs.count - quota[i]
        if hidden > 0 && showMoreJobs { lines.append(CardLine(h: 20, kind: "more", text: moreJobsText(hidden, quota[i], mv.name))) }
    }
    if !unshown.isEmpty {
        let jobs = unshown.reduce(0) { $0 + $1.jobs.count }
        lines.append(CardLine(h: moreMachinesH, kind: "more", text: "+\(count(unshown.count, "more machine", "more machines")) with \(count(jobs, "job", "jobs"))", flush: true))
    }
    if !qs.isEmpty {
        lines.append(CardLine(h: M.gap, kind: "space"))
        let oldest = s.longestQueue(now).map { " \u{00B7} oldest \(elapsed(s.queueWait($0, now)))" } ?? ""
        lines.append(CardLine(h: M.headH, kind: "waitHead", right: count(queued, "run queued", "runs queued") + oldest))
        for q in qs.prefix(repoRows) {
            let mark = q.old ? "\(oldTitle) \u{00B7} " : "", wait = q.oldestUtc != 0 ? elapsed(s.queueWait(q, now)) : ""
            lines.append(CardLine(h: 22, kind: "queue", name: output.clean(repoShort(q.repo)), right: "\(mark)\(thousands(q.count)) \u{00B7} \(wait)",
                                  level: queueLevel(q.oldestUtc, s.asOf(q.readUtc, now), cfg.queueWarnMinutes, cfg.queueCritMinutes), url: q.url, old: q.old))
        }
        if showMoreRepos {
            let others = qs.dropFirst(repoRows).reduce(0) { $0 + $1.count }
            lines.append(CardLine(h: 20, kind: "queueMore", text: "+\(count(qs.count - repoRows, "more repo", "more repos")) (\(thousands(others)) queued)"))
        }
    }
    lines.append(CardLine(h: M.footH, kind: "foot", text: "\(s.apiText) \u{00B7} refresh every \(pollText(cfg.pollSeconds))"))
    return lines
}

func cardHeight(_ lines: [CardLine]) -> Double { (lines.reduce(0) { $0 + $1.h } + 2 * CardMetrics.pad).rounded(.up) }

// MARK: - Fetching (the transport lives in GitHub.swift; the tests use a fake)

struct Fetch {
    var status = 0
    var body: JSON? = nil
    var fromCache = false
    var remaining = -1, limit = -1
    var resetUtc: Double = 0
    var error = ""

    var ok: Bool { status == 200 && body != nil }
    var why: String { status == 0 ? (error.isEmpty ? "no answer" : error) : "\(status)\(error.isEmpty ? "" : " \(error)")" }
}

/// 1 account's GitHub client. prepare() reads the token ("" = ready, else why not); get() is 1 GET on the API.
/// Both block: the app calls them on a background queue.
protocol Fetcher: AnyObject {
    func prepare() -> String
    func get(_ path: String) -> Fetch
    func cancel()
}

/// The gh host for an API address: github.com, or the GitHub Enterprise host.
func tokenHost(_ api: String) -> String {
    guard let u = URL(string: api), let host = u.host, !host.isEmpty, host != "api.github.com" else { return "github.com" }
    return host.hasPrefix("api.") ? String(host.dropFirst(4)) : host
}

/// The token from token_env, else from `gh auth token`. run(exe, args) gives (exit code, stdout); injectable for the tests.
func readToken(_ a: AccountConfig, env: (String) -> String?, gh: () -> String?, run: (String, [String]) -> (code: Int32, out: String)) -> (token: String?, why: String) {
    if !a.tokenEnv.isEmpty {
        let v = (env(a.tokenEnv) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        return v.isEmpty ? (nil, "environment variable \(a.tokenEnv) is empty") : (v, "")
    }
    guard let exe = gh() else { return (nil, "GitHub CLI (gh) not found: install it and run gh auth login") }
    var args = ["auth", "token", "-h", tokenHost(a.api)]
    if !a.ghUser.isEmpty { args += ["-u", a.ghUser] }
    let r = run(exe, args)
    let t = r.out.trimmingCharacters(in: .whitespacesAndNewlines)
    if r.code == 0 && !t.isEmpty && !t.contains(" ") { return (t, "") }
    return (nil, a.ghUser.isEmpty ? "gh is not signed in: run gh auth login" : "gh is not signed in as \(a.ghUser)")
}

// MARK: - Budget

/// Counts the calls that cost rate limit (not 304s) over the last hour, and decides how hard to poll.
final class Budget {
    var calls: [Double] = []
    var remaining = -1, limit = -1
    var resetUtc: Double = 0
    var clock: (() -> Double)?   // the real time of each call; without it a call counts from the start of its round

    func record(_ f: Fetch, _ now: Double) {
        if f.status != 0 && !f.fromCache { calls.append(clock?() ?? now) }
        if f.remaining >= 0 { remaining = f.remaining; limit = f.limit; resetUtc = f.resetUtc }
    }

    func lastHour(_ now: Double) -> Int {
        calls.removeAll { abs(now - $0) >= 3600e3 }   // far ahead: the clock was set back
        return calls.count
    }

    /// 0 normal, 1 slowed (few calls left or over the hourly cap), 2 paused until the reset.
    func level(_ now: Double, _ maxPerHour: Int) -> Int {
        if remaining >= 0 && remaining < 200 && resetUtc > now { return 2 }
        if remaining >= 0 && remaining < 1000 { return 1 }
        if lastHour(now) >= maxPerHour { return 1 }
        return 0
    }

    /// No call is left in the hourly cap. An answer may cost a call, so none is asked for.
    func spent(_ now: Double, _ maxPerHour: Int) -> Bool { lastHour(clock?() ?? now) >= maxPerHour }

    /// Seconds the hourly cap asks for before a round that costs this many calls. 0 while over half of the cap is left:
    /// then the calls left are spread until the oldest ones are 1 hour old. Too few left: wait until enough are that old.
    func capWaitSec(_ now: Double, _ maxPerHour: Int, _ cost: Double) -> Int {
        let used = lastHour(now), left = maxPerHour - used
        if cost <= 0 && left > 0 { return 0 }
        let need = min(maxPerHour, max(1, Int(cost.rounded(.up))))
        let freeIn = { (i: Int) in (self.calls[i] + 3600e3 - now) / 1000 }
        if left < need { return Int(freeIn(need - left - 1).rounded(.up)) }
        return used * 2 < maxPerHour ? 0 : Int((freeIn(0) * Double(need) / Double(left)).rounded(.up))
    }
}

// MARK: - Collector

private let maxRunPages = 3, maxJobPages = 5, maxRunnerPages = 3, maxDiscoverPerRound = 5

private func runId(_ run: JobRow) -> String {
    if let id = UInt64(run.runID), id > 0 { return String(id) }
    guard let r = run.url.range(of: "/[0-9]+$", options: .regularExpression) else { return "0" }
    return String(run.url[r].dropFirst())
}

private final class RepoState {
    let name: String
    var pushedUtc: Double = 0, checkedUtc: Double = 0
    var readUtc: Double = 0, queueReadUtc: Double = 0   // the last good read of the runs and of the queue
    var old = false, queueOld = false                   // the last try to read them failed
    var explicit = false, active = false
    var runs: [JobRow] = [], queuedRuns: [JobRow] = []
    var queue: QueueRow
    var queueTotalSeen = -1
    var error = ""

    init(_ name: String) {
        self.name = name
        queue = QueueRow(repo: name)
    }
}

private struct RunJobs {
    var updatedAt = "", fetchedUtc: Double = 0
    var readUtc: Double = 0, old = false   // the last good read, and a newer try that failed
    var jobs: [JobRow] = []
}

/// Thrown by get when the hourly cap is spent, or after a refused token (each further call is refused too): the round stops there and keeps what it has read.
private struct RoundStop: Error {}

/// 1 per account: which repos to watch, and their running and queued work.
final class AccountCollector {
    let cfg: AccountConfig
    let http: Fetcher
    let budget: Budget
    private var roundCost = -1.0            // calls a round costs: the mean of the last ones; -1 before the first round
    private var made = 0, maxPerHour = 0    // this round's calls, and the hourly cap
    private(set) var blank = false          // the cap was spent before anything was read
    private var repos: [String: RepoState] = [:]
    private var repoOrder: [String] = []
    private var runJobs: [String: RunJobs] = [:]
    private var queuedJobs: [String: RunJobs] = [:]
    private var runnerDenied: [String: Double] = [:]
    private var discoveredRunnerRepos: [String] = []
    private var repoRunnerChecked: [String: Double] = [:]
    var runners: [RunnerInfo] = []
    private var reposUtc: Double = 0, runnersUtc: Double = 0
    var error = "", listProblem = ""
    var unreadable = 0
    var partialQueue = false
    private var roundError = "", pageWhy = ""
    private var refused = false   // GitHub refused the token (401) in the last round that ran
    private var jobsDenied = false   // the last job list was refused (403, 404), not just failed
    private var locked = false    // no token, or a refused one: this account reads no repo now
    private var tried = 0, good = 0             // repos asked and read in this round
    private(set) var dark = false               // no repo could be read since lastReadUtc
    private(set) var lastReadUtc: Double = 0    // the last good read of any repo

    init(_ cfg: AccountConfig, _ http: Fetcher, _ budget: Budget? = nil) {
        self.cfg = cfg
        self.http = http
        self.budget = budget ?? Budget()
    }

    /// The repo list is read again at the next round: a changed config can exclude other repos.
    func listAgain() { reposUtc = 0 }

    func capWaitSec(_ now: Double, _ maxPerHour: Int) -> Int { budget.capWaitSec(now, maxPerHour, roundCost) }

    var repoKeys: [String] { repoOrder }

    private func get(_ path: String, _ now: Double) throws -> Fetch {
        if refused || budget.spent(now, maxPerHour) { throw RoundStop() }
        let f = http.get(path)
        budget.record(f, now)
        if f.status != 0 && !f.fromCache { made += 1 }
        if f.status == 401 { refused = true }
        if f.status == 401 && roundError.isEmpty { roundError = "GitHub refused the token (\(f.why))" }
        return f
    }

    /// 1 round. False when it did not run (no token, paused by the budget).
    @discardableResult
    func round(_ all: Config, _ now: Double) -> Bool {
        let why = http.prepare()
        if !why.isEmpty { error = why; locked = true; return false }
        locked = refused
        let level = budget.level(now, all.maxCallsPerHour)
        error = ""
        // A refused token is no pause (a 401 carries the small anonymous budget): it is tried again and stays an error.
        if level == 2 && !refused { return false }
        roundError = ""
        refused = false
        maxPerHour = all.maxCallsPerHour
        made = 0; tried = 0; good = 0
        var whole = true
        do { try readAll(all, now, level) } catch { whole = false; if !refused { partialQueue = true } }   // only RoundStop is thrown
        locked = refused
        // Only a good read ends it. 1 failed repo among good ones is no outage, and out of calls is a pause, not a failure.
        let nothingRead = tried > 1 || (tried == 1 && repos.values.allSatisfy { $0.old || $0.readUtc == 0 })
        if good > 0 { dark = false }
        else if nothingRead && budget.level(now, all.maxCallsPerHour) != 2 { dark = true }
        blank = !whole && !refused && !repos.values.contains { $0.checkedUtc != 0 }
        // The first round reads everything and a stopped one only a part: neither says what the next one costs.
        if roundCost < 0 { roundCost = 0 }
        else if !whole { roundCost = max(roundCost, Double(made)) }
        else { roundCost = made == 0 || roundCost == 0 ? Double(made) : (roundCost + Double(made)) / 2 }
        error = budget.level(now, all.maxCallsPerHour) == 2 && !refused ? "" : roundError
        return true
    }

    private func readAll(_ all: Config, _ now: Double, _ level: Int) throws {
        if repos.isEmpty || now - reposUtc >= 10 * 60000 { try listRepos(all, now) }
        let jobRefresh = Double(level == 0 ? 45 : 180) * 1000, cold = Double(level == 0 ? 300 : 900) * 1000
        var bad = 0
        var live: Set<String> = []
        // The repo read longest ago first, so a round that stops at the cap never skips the same repos again.
        let order: [(at: Int, r: RepoState)] = repoOrder.enumerated().compactMap { i, key in repos[key].map { (i, $0) } }
        let olderFirst = { (a: (at: Int, r: RepoState), b: (at: Int, r: RepoState)) -> Bool in
            a.r.checkedUtc == b.r.checkedUtc ? a.at < b.at : a.r.checkedUtc < b.r.checkedUtc
        }
        for (_, r) in order.sorted(by: olderFirst) {
            let hot = r.explicit || r.active || now - r.pushedUtc <= 7 * 86400e3
            let since = now - r.checkedUtc
            if hot ? (level == 0 || since >= 90e3) : since >= cold { try checkRepo(r, now) }
            var repoBad = !r.error.isEmpty
            for run in r.runs {
                let id = runId(run)
                live.insert(id)
                let rj = runJobs[id]
                if rj == nil || rj!.updatedAt != run.updatedAt || now - rj!.fetchedUtc >= jobRefresh {
                    if let jobs = try readJobs(r.name, id, run, now) {
                        runJobs[id] = RunJobs(updatedAt: run.updatedAt, fetchedUtc: now, readUtc: now, jobs: jobs)
                    } else if rj == nil {
                        repoBad = true   // a run whose jobs were never read: say so, never show it as idle
                    } else {
                        runJobs[id]!.old = true
                    }
                }
            }
            if repoBad { bad += 1 }
        }
        if now - runnersUtc >= Double(level == 0 ? 60 : 300) * 1000 { try readRunners(now) }
        try readWaiting(all, now, live)
        try discoverRepoRunners(all, now)
        unreadable = bad
        for id in Array(runJobs.keys) where !live.contains(id) { runJobs[id] = nil }
    }

    // A queued workflow can contain multiple jobs, or none yet. Keep repo totals independent
    // of these bounded details and don't let a cached queue result hide a newly active run.
    private func readWaiting(_ all: Config, _ now: Double, _ active: Set<String>) throws {
        partialQueue = false
        var keep: Set<String> = []
        for key in repoOrder {
            guard let r = repos[key] else { continue }
            if r.queue.count > r.queuedRuns.count { partialQueue = true }
            for run in r.queuedRuns {
                let id = runId(run)
                guard id != "0", !active.contains(id), keep.insert(id).inserted else { continue }
                let entry = queuedJobs[id]
                if entry == nil || entry!.updatedAt != run.updatedAt || now - entry!.fetchedUtc >= 60000 {
                    guard budget.level(now, all.maxCallsPerHour) == 0 else { partialQueue = true; continue }
                    let jobs = try readJobs(r.name, id, run, now, queueLimit: all.maxCallsPerHour)
                    if jobs == nil && !jobsDenied && entry != nil {
                        // A failed read keeps the last known jobs, marked old; a denied one says nothing about them any more.
                        queuedJobs[id]!.updatedAt = run.updatedAt; queuedJobs[id]!.fetchedUtc = now; queuedJobs[id]!.old = true
                    } else {
                        queuedJobs[id] = RunJobs(updatedAt: run.updatedAt, fetchedUtc: now, readUtc: now, jobs: (jobs ?? []).filter { $0.status == "queued" })
                    }
                }
                if let e = queuedJobs[id], e.jobs.isEmpty || e.old { partialQueue = true }
            }
        }
        queuedJobs = queuedJobs.filter { keep.contains($0.key) }
    }

    private func readJobs(_ repo: String, _ id: String, _ run: JobRow, _ now: Double, queueLimit: Int? = nil) throws -> [JobRow]? {
        let path = "/repos/\(repo)/actions/runs/\(id)/jobs?filter=latest&per_page=100"
        let f = try get(path, now)
        jobsDenied = f.status == 403 || f.status == 404
        guard f.ok else { return nil }
        var jobs = fromJobs(f.body, run: run)
        let total = f.body?.int("total_count") ?? 0
        var page = 2
        while page <= maxJobPages && (page - 1) * 100 < total {
            if let limit = queueLimit, budget.level(now, limit) != 0 { break }
            let p = try get("\(path)&page=\(page)", now)
            if !p.ok { break }
            jobs += fromJobs(p.body, run: run)
            page += 1
        }
        return jobs
    }

    private func listRepos(_ all: Config, _ now: Double) throws {
        var found: [(key: String, name: String, pushed: Double)] = []
        var foundIndex: [String: Int] = [:]
        func add(_ name: String, _ pushed: Double) {
            let k = name.lowercased()
            if let i = foundIndex[k] { found[i] = (k, name, pushed) } else { foundIndex[k] = found.count; found.append((k, name, pushed)) }
        }
        var explicitRepos: Set<String> = [], failed: [String] = []
        var anyOk = false
        for o in cfg.orgs {
            if try page("/orgs/\(o)/repos?type=all&sort=pushed&per_page=100", add, now, 0) { anyOk = true }
            else if try page("/users/\(o)/repos?type=owner&sort=pushed&per_page=100", add, now, 0) { anyOk = true }
            else { failed.append("\(o) (\(pageWhy))") }
        }
        for u in cfg.users {
            if try page("/users/\(u)/repos?type=owner&sort=pushed&per_page=100", add, now, 0) { anyOk = true }
            else { failed.append("\(u) (\(pageWhy))") }
        }
        if cfg.auto {
            if try page("/user/repos?sort=pushed&per_page=100", add, now, now - 30 * 86400e3) { anyOk = true }
            else { failed.append("your account (\(pageWhy))") }
        }
        for r in cfg.repos {
            explicitRepos.insert(r.lowercased())
            if foundIndex[r.lowercased()] == nil { add(r, now) }
            anyOk = true
        }
        let why = failed.isEmpty ? "" : "could not list the repos of \(failed.joined(separator: ", "))"
        listProblem = ""
        if !anyOk && !repos.isEmpty {
            listProblem = why            // keep the old list through a failed refresh; try again in 1 min
            reposUtc = now - 9 * 60000
            return
        }
        if !anyOk && !why.isEmpty {
            if roundError.isEmpty { roundError = why }   // nothing to watch: an error, not "nothing running"
        } else if !why.isEmpty {
            listProblem = why
        }
        let keep = Set(found.map { $0.key })
        for k in Array(repos.keys) where !keep.contains(k) { repos[k] = nil }
        repoOrder = []
        for v in found {
            if all.excluded(v.name) { repos[v.key] = nil; continue }
            let st = repos[v.key] ?? RepoState(v.name)
            repos[v.key] = st
            st.pushedUtc = v.pushed
            st.explicit = explicitRepos.contains(v.key)
            repoOrder.append(v.key)
        }
        reposUtc = now
    }

    /// Up to 10 pages of a repo list; stops early once repos are older than since (the list is sorted by push).
    private func page(_ path: String, _ add: (String, Double) -> Void, _ now: Double, _ since: Double) throws -> Bool {
        for page in 1...10 {
            let f = try get("\(path)&page=\(page)", now)
            guard f.ok, let arr = f.body?.array else {
                if page == 1 { pageWhy = f.ok ? "unexpected answer" : f.why }
                return page > 1
            }
            var older = false
            for d in arr where d.isObject && !d.bool("archived", false) && !d.bool("disabled", false) {
                let pushed = time(d["pushed_at"])
                if since != 0 && pushed < since { older = true; continue }
                let name = d.str("full_name")
                if !name.isEmpty { add(name, pushed) }
            }
            if arr.count < 100 || older { break }
        }
        return true
    }

    private func checkRepo(_ r: RepoState, _ now: Double) throws {
        let runsPath = "/repos/\(r.name)/actions/runs?status=in_progress&per_page=100"
        let f = try get(runsPath, now)
        r.checkedUtc = now
        tried += 1
        guard f.ok else { r.error = f.why; r.old = true; r.queueOld = true; return }   // the last known runs and queue stay
        r.error = ""
        var runs = addRuns(f, r.name)
        let totalRuns = f.body?.int("total_count") ?? 0
        var page = 2
        while page <= maxRunPages && (page - 1) * 100 < totalRuns {
            let p = try get("\(runsPath)&page=\(page)", now)
            if !p.ok { r.error = p.why; break }
            runs += addRuns(p, r.name)
            page += 1
        }
        // A later page that fails: the last whole list stays, as when the first page fails.
        r.old = !r.error.isEmpty && r.readUtc > 0
        if !r.old { r.runs = runs; r.readUtc = now; lastReadUtc = now; good += 1 }
        let queuePath = "/repos/\(r.name)/actions/runs?status=queued&per_page=100"
        let q = try get(queuePath, now)
        if !q.ok && r.error.isEmpty { r.error = q.why }   // the old queue stays, marked unreadable
        r.queueOld = !q.ok
        if q.ok {
            r.queueReadUtc = now
            let total = q.body?.int("total_count") ?? 0
            let qa = q.body?["workflow_runs"]?.array ?? []
            r.queuedRuns = Array(addRuns(q, r.name).prefix(100))
            var oldest = qa.last.map { time($0["created_at"]) } ?? 0
            if total > 100 {
                // Newest first: the oldest queued run is on the last page (GitHub serves 1,000 at most).
                if total != r.queueTotalSeen || r.queue.oldestUtc == 0 {
                    let lastPage = min(Int((Double(total) / 100).rounded(.up)), 10)
                    let lp = try get("\(queuePath)&page=\(lastPage)", now)
                    if lp.ok, let la = lp.body?["workflow_runs"]?.array, let last = la.last { oldest = time(last["created_at"]) }
                } else {
                    oldest = r.queue.oldestUtc
                }
            }
            r.queue = QueueRow(repo: r.name, url: "https://github.com/\(r.name)/actions?query=is%3Aqueued", count: total, oldestUtc: total > 0 ? oldest : 0)
            r.queueTotalSeen = total
        }
        r.active = !r.runs.isEmpty || r.queue.count > 0
    }

    private func addRuns(_ f: Fetch, _ repo: String) -> [JobRow] {
        (f.body?["workflow_runs"]?.array ?? []).filter { $0.isObject }.map { fromRun($0, account: cfg.name, repo: repo) }
    }

    private func fetchRunnerScope(_ s: String, _ scope: String, _ now: Double, into list: inout [RunnerInfo]) throws -> Bool {
        if (runnerDenied[s] ?? 0) > now { return true }
        // Runner lists need admin rights: a 403 or 404 is normal, so it stays quiet and is not asked again for 1 h.
        for page in 1...maxRunnerPages {
            let f = try get(page == 1 ? s : "\(s)&page=\(page)", now)
            if f.status == 403 || f.status == 404 { runnerDenied[s] = now + 3600e3; return true }
            if !f.ok { return false }
            guard let arr = f.body?["runners"]?.array else { break }
            for d in arr where d.isObject {
                let labels = d.strings("labels") + (d["labels"]?.array ?? []).filter { $0.isObject }.map { $0.str("name") }
                let host = d.str("machine").isEmpty ? d.str("runner_machine") : d.str("machine")
                list.append(RunnerInfo(name: d.str("name"), status: d.str("status"), busy: d.bool("busy", false),
                                       id: d.str("id"), machine: host, labels: labels, scope: scope, os: d.str("os")))
            }
            if page * 100 >= (f.body?.int("total_count") ?? 0) { break }
        }
        return true
    }

    private func readRunners(_ now: Double) throws {
        runnersUtc = now
        var list: [RunnerInfo] = []
        var repoSeen: Set<String> = []
        var repoList: [String] = []
        for r in cfg.runnerRepos + discoveredRunnerRepos where repoSeen.insert(r.lowercased()).inserted { repoList.append(r) }
        let scopes = cfg.runnerOrgs.map { ("/orgs/\($0)/actions/runners?per_page=100", $0 + "/") }
                   + repoList.map { ("/repos/\($0)/actions/runners?per_page=100", $0) }
        var failed = false
        for (s, scope) in scopes where try !fetchRunnerScope(s, scope, now, into: &list) { failed = true }
        if !scopes.isEmpty && !failed { runners = list }   // a list read only in part keeps the last whole one
    }

    /// Auto-discover repo-scoped runners for watched repos that have an unmatched or waiting job.
    private func discoverRepoRunners(_ all: Config, _ now: Double) throws {
        if budget.level(now, all.maxCallsPerHour) != 0 { return }
        var jobs: [JobRow] = [], queues: [QueueRow] = []
        fill(&jobs, &queues)
        if jobs.isEmpty { return }
        let views = buildMachines(jobs, all.machines, runners)
        var unresolvedRepos: [String] = []
        var seenUnresolved: Set<String> = []
        for mv in views where mv.name == otherName || mv.name == waitingName {
            for j in mv.jobs where !j.repo.isEmpty && seenUnresolved.insert(j.repo.lowercased()).inserted { unresolvedRepos.append(j.repo) }
        }
        // Also check queued jobs that did not land on a configured machine or GitHub cloud.
        for j in jobs where j.status != "in_progress" && !j.repo.isEmpty && !seenUnresolved.contains(j.repo.lowercased()) {
            let one = buildMachines([j], all.machines, runners)
            if one.contains(where: { ($0.name == otherName || $0.name == waitingName) && $0.queued > 0 }) {
                seenUnresolved.insert(j.repo.lowercased())
                unresolvedRepos.append(j.repo)
            }
        }
        var knownRepos = Set((cfg.runnerRepos + discoveredRunnerRepos).map { $0.lowercased() })
        var existingKeys = Set(runners.map { $0.registrationKey })
        var probed = 0
        for repo in unresolvedRepos {
            if probed >= maxDiscoverPerRound || budget.level(now, all.maxCallsPerHour) != 0 { break }
            let key = repo.lowercased()
            if knownRepos.contains(key) { continue }
            let path = "/repos/\(repo)/actions/runners?per_page=100"
            if (runnerDenied[path] ?? 0) > now || (repoRunnerChecked[key] ?? 0) > now { continue }
            knownRepos.insert(key)
            probed += 1
            var found: [RunnerInfo] = []
            if try !fetchRunnerScope(path, repo, now, into: &found) { continue }
            if !found.isEmpty {
                discoveredRunnerRepos.append(repo)
                for ri in found where existingKeys.insert(ri.registrationKey).inserted { runners.append(ri) }
            } else if runnerDenied[path] == nil {
                repoRunnerChecked[key] = now + 10 * 60000
            }
        }
    }

    /// Copies of the rows, each with its repo's last good read; old when a newer try failed.
    func fill(_ jobs: inout [JobRow], _ queues: inout [QueueRow]) {
        func add(_ entry: RunJobs, _ repoRead: Double, _ repoOld: Bool) {
            for var j in entry.jobs {
                // Jobs that could not be read again count up to their own last read.
                j.readUtc = entry.old ? min(entry.readUtc, repoRead) : repoRead
                j.old = repoOld || entry.old || locked
                jobs.append(j)
            }
        }
        for key in repoOrder {
            guard let r = repos[key] else { continue }
            for run in r.runs { if let rj = runJobs[runId(run)] { add(rj, r.readUtc, r.old) } }
            for run in r.queuedRuns { if let rj = queuedJobs[runId(run)] { add(rj, r.queueReadUtc, r.queueOld) } }
            if r.queue.count > 0 {
                var q = r.queue
                q.readUtc = r.queueReadUtc
                q.old = r.queueOld || locked
                queues.append(q)
            }
        }
    }

    /// The repos this account has read and can still read.
    var readRepos: [String] { locked ? [] : repos.filter { !$0.value.old && $0.value.readUtc > 0 }.map { $0.key } }
}

/// All accounts together: 1 round each, then 1 snapshot. make(account) gives each account its fetcher.
final class Collector {
    var cfg: Config
    let accounts: [AccountCollector]
    private(set) var cancelled = false

    /// old is the collector this one replaces after a config change: an unchanged account goes on with all it has read,
    /// and for a changed one the calls of the last hour still count.
    init(_ cfg: Config, _ make: (AccountConfig) -> Fetcher, replacing old: Collector? = nil) {
        self.cfg = cfg
        var kept: [AccountCollector] = []
        for a in cfg.accounts {
            if let same = old?.accounts.first(where: { o in o.cfg == a && !kept.contains { $0 === o } }) {
                same.listAgain()
                kept.append(same)
            } else {
                let login = old?.accounts.first { $0.cfg.api == a.api && $0.cfg.ghUser == a.ghUser && $0.cfg.tokenEnv == a.tokenEnv }
                kept.append(AccountCollector(a, make(a), login?.budget))
            }
        }
        accounts = kept
        for o in old?.accounts ?? [] where !kept.contains(where: { $0 === o }) { o.http.cancel() }
    }

    func setClock(_ clock: @escaping () -> Double) {
        for a in accounts { a.budget.clock = clock }
    }

    func round(_ now: Double) -> Snapshot {
        for a in accounts {
            if cancelled { break }
            a.round(cfg, now)
        }
        return build(now)
    }

    func build(_ now: Double) -> Snapshot {
        var s = Snapshot()
        s.takenUtc = now
        var runners: [RunnerInfo] = []
        var seenJobs: Set<String> = [], seenQueues: Set<String> = [], seenRunners: Set<String> = [], seenRepos: Set<String> = []
        var slowed = false, paused = false
        // A repo that 1 account can still read: another account's old rows of it are left out.
        var reader: [String: Int] = [:]
        for (i, a) in accounts.enumerated() { for k in a.readRepos where reader[k] == nil { reader[k] = i } }
        for (i, a) in accounts.enumerated() {
            func replaced(_ repo: String, _ old: Bool) -> Bool { old && (reader[repo.lowercased()] ?? i) != i }
            var jobs: [JobRow] = [], queues: [QueueRow] = []
            a.fill(&jobs, &queues)
            if a.partialQueue { s.partialQueue = true }
            for j in jobs where !replaced(j.repo, j.old) && seenJobs.insert("\(j.url)|\(j.job)").inserted { s.jobs.append(j) }
            for q in queues where !replaced(q.repo, q.old) && seenQueues.insert(q.repo.lowercased()).inserted { s.queues.append(q) }
            for ri in a.runners where seenRunners.insert(ri.registrationKey).inserted { runners.append(ri) }
            for k in a.repoKeys { seenRepos.insert(k) }
            s.accounts.append(AccountHealth(name: a.cfg.name, error: a.error, remaining: a.budget.remaining, limit: a.budget.limit,
                                            resetUtc: a.budget.resetUtc, callsLastHour: a.budget.lastHour(now)))
            let lv = a.budget.level(now, cfg.maxCallsPerHour)
            if lv == 1 || a.capWaitSec(now, cfg.maxCallsPerHour) > cfg.pollSeconds { slowed = true }
            if lv == 2 && a.error.isEmpty { paused = true; s.pausedUntil = max(s.pausedUntil, a.budget.resetUtc) }
            if a.unreadable > 0 && s.note.isEmpty { s.note = "\(count(a.unreadable, "repo", "repos")) could not be read (\(a.cfg.name))" }
            if !a.listProblem.isEmpty && s.note.isEmpty { s.note = "\(a.cfg.name): \(a.listProblem)" }
        }
        // A round that could read no repo is no fresh round: the snapshot keeps the time of the last good read, and ages.
        let up = accounts.filter { $0.error.isEmpty }
        if !up.isEmpty && up.allSatisfy({ $0.dark && $0.lastReadUtc > 0 }) { s.takenUtc = up.map { $0.lastReadUtc }.max()! }
        if !accounts.isEmpty && accounts.allSatisfy({ $0.blank }) { s.takenUtc = 0 }   // still reading, not "nothing running"
        s.reposWatched = seenRepos.count
        s.waitSec = nextDelaySec(now)
        // The pause ends with the first round after the reset: never before the next round.
        if paused { s.pausedUntil = max(s.pausedUntil, now + Double(s.waitSec) * 1000) }
        s.plannedNote = paused || slowed
        if paused { s.note = "Paused until the API limit resets" }
        else if slowed { s.note = "Slowed down to save the API limit" }
        s.queues = sortQueues(s.queues)
        s.runnerNames = runners.map { $0.name }
        s.machines = buildMachines(s.jobs, cfg.machines, runners)
        return s
    }

    /// Seconds until the next round: the configured interval, longer while any account is slowed or near its hourly cap.
    func nextDelaySec(_ now: Double) -> Int {
        var sec = cfg.pollSeconds
        for a in accounts {
            let lv = a.budget.level(now, cfg.maxCallsPerHour)
            if lv == 1 { sec = max(sec, 120) }
            if lv == 2 { sec = max(sec, 300) }
            sec = max(sec, a.capWaitSec(now, cfg.maxCallsPerHour))
        }
        return sec
    }

    func cancel() {
        cancelled = true
        for a in accounts { a.http.cancel() }
    }
}

// MARK: - Sample data (the invented org "acme", the same as windows/src/TestModes.cs)

let testNow: Double = 1_768_478_400_000   // 2026-01-15T12:00:00Z
let sampleConfigText = """
{ "accounts": [ { "name": "acme", "orgs": ["acme"], "runner_orgs": ["acme"] } ],
  "machines": [ { "name": "Build box", "code": "BB", "runners": ["build-box-*"] },
                { "name": "Mac mini", "code": "MM", "runners": ["mac-mini-*"] },
                { "name": "Lab PC", "code": "LP", "runners": ["lab-pc"] } ],
  "exclude_repos": ["acme/sandbox-*"], "poll_seconds": 30 }
"""
private let sampleSteps = ["Set up job", "Checkout", "Install", "Build", "Test", "Upload", "Post Checkout", "Complete job"]

/// Answers API paths from a table and counts every call, like FakeFetcher in TestModes.cs.
/// The sample at the start of a planned pause (under 200 API calls left), for the renders.
func pausedSnapshot() -> Snapshot {
    let f = sampleFetcher(); f.remaining = 150
    return Collector(sampleConfig(), { _ in f }).round(testNow)
}

final class FakeFetcher: Fetcher {
    var answers: [String: String] = [:]   // path -> JSON text
    var calls: [String] = []
    var prepareError = ""
    var remaining = 4800
    var failAll = 0
    var garbage = false
    var failPath: [String: Int] = [:]

    func prepare() -> String { prepareError }
    func cancel() {}

    func get(_ path: String) -> Fetch {
        calls.append(path)
        var f = Fetch()
        f.remaining = remaining; f.limit = 5000; f.resetUtc = testNow + 40 * 60000
        remaining -= 1
        if failAll != 0 || failPath[path] != nil {
            f.status = failAll != 0 ? failAll : failPath[path]!
            f.error = f.status == 401 ? "Bad credentials" : "Server Error"
            return f
        }
        if garbage { f.status = 200; f.error = "unreadable answer"; return f }
        guard let text = answers[path] else {
            if path.contains("/repos?") && !path.contains("&page=1") { f.status = 200; f.body = .array([]); return f }
            f.status = 404; f.error = "Not Found"; return f
        }
        f.status = 200
        f.body = JSON.parse(text)   // through real JSON text, the way GitHub's answers arrive
        return f
    }
}

private func q(_ s: String) -> String { "\"\(s)\"" }
private func iso(_ minAgo: Double) -> String { q(isoText(testNow - minAgo * 60000)) }

private func repoJSON(_ name: String, _ daysAgo: Double, _ archived: Bool) -> String {
    "{\"full_name\": \(q(name)), \"archived\": \(archived), \"disabled\": false, \"pushed_at\": \(iso(daysAgo * 1440))}"
}

func runJSON(_ repo: String, _ id: Int, _ name: String, _ branch: String, _ pr: Int, _ minAgo: Double, _ updated: String) -> String {
    "{\"id\": \(id), \"name\": \(q(name)), \"head_branch\": \(q(branch)), \"event\": \(q(pr > 0 ? "pull_request" : "push")), "
        + "\"html_url\": \(q("https://github.com/\(repo)/actions/runs/\(id)")), \"status\": \"in_progress\", \"created_at\": \(iso(minAgo + 1)), "
        + "\"run_started_at\": \(iso(minAgo)), \"updated_at\": \(q(updated)), \"pull_requests\": [\(pr > 0 ? "{\"number\": \(pr)}" : "")]}"
}

private func jobJSON(_ repo: String, _ id: Int, _ name: String, _ status: String, _ runner: String, _ minAgo: Double, _ labels: [String], _ steps: [String], _ at: Int) -> String {
    let st = steps.enumerated().map { i, s in "{\"name\": \(q(s)), \"status\": \(q(i + 1 < at ? "completed" : i + 1 == at ? "in_progress" : "queued"))}" }
    return "{\"name\": \(q(name)), \"status\": \(q(status)), \"runner_name\": \(q(runner)), \"html_url\": \(q("https://github.com/\(repo)/actions/runs/1/job/\(id)")), "
        + "\"started_at\": \(status == "in_progress" ? iso(minAgo) : "null"), \"created_at\": \(iso(minAgo + 1)), "
        + "\"labels\": [\(labels.map(q).joined(separator: ", "))], \"steps\": [\(st.joined(separator: ", "))]}"
}

func runsJSON(_ total: Int, _ runs: [String]) -> String { "{\"total_count\": \(total), \"workflow_runs\": [\(runs.joined(separator: ", "))]}" }
private func queuedJSON(_ minAgo: Int) -> String { "{\"id\": \(9000 + minAgo), \"name\": \"CI\", \"status\": \"queued\", \"created_at\": \(iso(Double(minAgo)))}" }

/// An org with 6 repos (1 archived, 1 excluded): 6 running jobs on 3 machines and GitHub's cloud, 2 queues.
func sampleFetcher() -> FakeFetcher {
    let f = FakeFetcher()
    let web = "acme/web-app", api = "acme/api", mob = "acme/mobile", docs = "acme/docs"
    f.answers["/orgs/acme/repos?type=all&sort=pushed&per_page=100&page=1"] = "[" + [repoJSON(web, 0, false), repoJSON(api, 1, false), repoJSON(mob, 3, false),
        repoJSON("acme/old-site", 400, true), repoJSON("acme/sandbox-1", 2, false), repoJSON(docs, 60, false)].joined(separator: ", ") + "]"
    f.answers["/repos/\(web)/actions/runs?status=in_progress&per_page=100"] = runsJSON(2, [runJSON(web, 101, "CI", "main", 0, 12, "u1"),
        runJSON(web, 102, "E2E", "feature/login", 4348, 41, "u1")])
    f.answers["/repos/\(web)/actions/runs/101/jobs?filter=latest&per_page=100"] = "{\"jobs\": [" + [
        jobJSON(web, 1, "build", "in_progress", "build-box-1", 12, ["self-hosted", "build-box"], sampleSteps, 5),
        jobJSON(web, 2, "lint", "in_progress", "build-box-2", 11, ["self-hosted", "build-box"], sampleSteps, 3),
        jobJSON(web, 3, "deploy", "queued", "", 0, ["self-hosted", "gpu"], [], 0)].joined(separator: ", ") + "]}"
    f.answers["/repos/\(web)/actions/runs/102/jobs?filter=latest&per_page=100"] = "{\"jobs\": [" + [
        jobJSON(web, 4, "e2e (chrome)", "in_progress", "mac-mini-1", 41, ["self-hosted", "macos"], sampleSteps, 6),
        jobJSON(web, 5, "unit", "completed", "build-box-1", 50, ["self-hosted"], sampleSteps, 8)].joined(separator: ", ") + "]}"
    f.answers["/repos/\(web)/actions/runs?status=queued&per_page=100"] = runsJSON(240, (0..<100).map { queuedJSON(1 + $0 / 10) })
    f.answers["/repos/\(web)/actions/runs?status=queued&per_page=100&page=3"] = runsJSON(240, (0..<40).map { queuedJSON(30 + $0) })
    f.answers["/repos/\(api)/actions/runs?status=in_progress&per_page=100"] = runsJSON(1, [runJSON(api, 201, "Release", "main", 0, 95, "u1")])
    f.answers["/repos/\(api)/actions/runs/201/jobs?filter=latest&per_page=100"] = "{\"jobs\": [" + [
        jobJSON(api, 6, "publish", "in_progress", "build-box-3", 95, ["self-hosted"], sampleSteps, 4),
        jobJSON(api, 7, "docker", "in_progress", "GitHub Actions 12", 20, ["ubuntu-latest"], sampleSteps, 4)].joined(separator: ", ") + "]}"
    f.answers["/repos/\(api)/actions/runs?status=queued&per_page=100"] = runsJSON(3, [queuedJSON(4), queuedJSON(6), queuedJSON(7)])
    f.answers["/repos/\(mob)/actions/runs?status=in_progress&per_page=100"] = runsJSON(1, [runJSON(mob, 301, "iOS", "main", 0, 3, "u1")])
    f.answers["/repos/\(mob)/actions/runs/301/jobs?filter=latest&per_page=100"] = "{\"jobs\": ["
        + jobJSON(mob, 8, "build-ios", "in_progress", "mac-mini-2", 3, ["self-hosted", "macos"], sampleSteps, 2) + "]}"
    f.answers["/repos/\(mob)/actions/runs?status=queued&per_page=100"] = runsJSON(0, [])
    f.answers["/repos/\(docs)/actions/runs?status=in_progress&per_page=100"] = runsJSON(0, [])
    f.answers["/repos/\(docs)/actions/runs?status=queued&per_page=100"] = runsJSON(0, [])
    let runner = { (n: String, s: String, b: Bool) in "{\"name\": \(q(n)), \"status\": \(q(s)), \"busy\": \(b)}" }
    f.answers["/orgs/acme/actions/runners?per_page=100"] = "{\"total_count\": 6, \"runners\": [" + [runner("build-box-1", "online", true),
        runner("build-box-2", "online", true), runner("build-box-3", "online", true), runner("mac-mini-1", "online", true),
        runner("mac-mini-2", "online", true), runner("lab-pc", "offline", false)].joined(separator: ", ") + "]}"
    return f
}

func sampleConfig() -> Config { (try? Config.parse(sampleConfigText)) ?? Config() }

func sampleSnapshot() -> Snapshot {
    let f = sampleFetcher()
    return Collector(sampleConfig(), { _ in f }).round(testNow)
}

/// A heavy load: 6 machines, 30 jobs, 12 queues, to check the card's height cap and "+N more".
func heavySnapshot(_ cfg: Config) -> Snapshot {
    var s = Snapshot()
    s.takenUtc = testNow
    s.reposWatched = 31
    let machines = ["build-box", "mac-mini", "lab-pc", "gpu-rig", "spare"]
    for i in 0..<30 {
        var j = JobRow()
        j.repo = "acme/service-\(i % 7)"; j.workflow = "CI"; j.job = "test (\(i))"; j.branch = "main"
        j.url = "https://github.com/acme/x/actions/runs/\(i)"
        j.runner = i % 6 == 5 ? "GitHub Actions \(i)" : "\(machines[i % 5])-\(i % 3)"
        j.startedUtc = testNow - Double(i * 13 % 400) * 60000
        j.stepCount = 8; j.stepIndex = 1 + i % 8; j.step = sampleSteps[i % 8]
        s.jobs.append(j)
    }
    for i in 0..<12 {
        s.queues.append(QueueRow(repo: "acme/queue-\(i)", url: "https://github.com/acme/queue-\(i)/actions", count: 50 * (i + 1), oldestUtc: testNow - Double(5 + i * 7) * 60000))
    }
    s.queues = sortQueues(s.queues)
    s.machines = buildMachines(s.jobs, cfg.machines, nil)
    s.accounts.append(AccountHealth(name: "acme", remaining: 3120, limit: 5000))
    return s
}

func failedSnapshot() -> Snapshot {
    var s = Snapshot()
    s.takenUtc = testNow
    s.accounts.append(AccountHealth(name: "acme", error: "gh is not signed in as octo-dev"))
    return s
}

/// An idle fleet, read at testNow.
func quietSnapshot(_ cfg: Config) -> Snapshot {
    var s = Snapshot()
    s.takenUtc = testNow
    s.reposWatched = 12
    s.machines = buildMachines([], cfg.machines, nil)
    s.accounts.append(AccountHealth(name: "acme", remaining: 4700, limit: 5000))
    return s
}

/// A read of every repo at testNow, then rounds at later times in which acme/web-app can't be read.
func oneRepoFails(_ cfg: Config, _ rounds: [Double]) -> Snapshot {
    let f = sampleFetcher()
    let k = Collector(cfg, { _ in f })
    var x = k.round(testNow)
    f.failPath["/repos/acme/web-app/actions/runs?status=in_progress&per_page=100"] = 502
    for t in rounds { x = k.round(t) }
    return x
}

// MARK: - Self-test (runs on macOS with --self-test and on Linux through tests/main.swift)

/// Made-up answers with a made-up clock for the hourly cap (#346). Every answer takes 0.2 s; in each round the lists and
/// jobs of the first `busy` repos are changed (3 calls each), and everything else is "not changed" after its first read.
private final class BusyGitHub: Fetcher {
    let repos: Int, busy: Int
    var now = testNow, stamps: [Double] = [], seen: Set<String> = [], read: Set<Int> = []

    init(_ repos: Int, _ busy: Int) { self.repos = repos; self.busy = busy }

    func prepare() -> String { "" }
    func cancel() {}

    func get(_ path: String) -> Fetch {
        now += 200
        var f = Fetch()
        f.status = 200; f.remaining = 4800; f.limit = 5000; f.resetUtc = now + 40 * 60000
        let part = path.hasPrefix("/repos/acme/r") ? path.dropFirst("/repos/acme/r".count).prefix { $0 != "/" } : ""
        let n = Int(part) ?? 0, name = "acme/r\(n)"
        if n > 0 { read.insert(n) }
        f.fromCache = !seen.insert(path).inserted && !(n >= 1 && n <= busy)
        if !f.fromCache { stamps.append(now) }
        var text = "{\"total_count\": 0, \"workflow_runs\": []}"
        if path.hasPrefix("/orgs/") { text = "[" + (1...repos).map { repoJSON("acme/r\($0)", 0, false) }.joined(separator: ",") + "]" }
        else if path.contains("/jobs?") { text = "{\"total_count\": 1, \"jobs\": [\(jobJSON(name, n, "build", "in_progress", "build-box-1", 5, ["self-hosted"], ["Build", "Test"], 1))]}" }
        else if path.contains("status=in_progress") && n <= busy { text = runsJSON(1, [runJSON(name, n, "CI", "main", 0, 5, "u\(Int(now))")]) }
        else if path.contains("/runners?") { text = "{\"total_count\": 0, \"runners\": []}" }
        f.body = JSON.parse(text)
        return f
    }

    /// The most calls in any 60 minutes.
    var peak: Int {
        var most = 0, from = 0
        for (i, at) in stamps.enumerated() {
            while at - stamps[from] >= 3600e3 { from += 1 }
            most = max(most, i - from + 1)
        }
        return most
    }
}

/// Rounds as the widget runs them, for this many minutes: the waits, and whether the pill or the card was ever red.
private func busyRounds(_ gh: BusyGitHub, _ cap: Int, _ minutes: Double, account: String = "acme", _ old: Collector? = nil) -> (col: Collector, waits: [Int], red: Bool, last: Snapshot) {
    let cfg = try! Config.parse("{\"accounts\": [{\"name\": \"\(account)\", \"orgs\": [\"acme\"]}], \"machines\": [{\"name\": \"Build box\", \"code\": \"BB\", \"runners\": [\"build-box-*\"]}], \"max_calls_per_hour\": \(cap)}")
    let col = Collector(cfg, { _ in gh }, replacing: old)
    col.setClock { gh.now }
    let end = gh.now + minutes * 60000
    var waits: [Int] = [], red = false, last = Snapshot()
    while gh.now < end {
        last = col.round(gh.now)
        let sec = col.nextDelaySec(gh.now)
        waits.append(sec)
        for at in [gh.now, gh.now + Double(sec) * 1000]
        where buildCells(last, cfg, at).contains(where: { $0.value == "!" || $0.code == "Old CI data" }) || cardLines(last, cfg, at).contains(where: { $0.kind == "problem" }) { red = true }
        gh.now += Double(sec) * 1000
    }
    return (col, waits, red, last)
}

private func hourlyCapChecks(_ check: (String, Bool, String) -> Void) {
    for cap in [60, 300, 900] {
        let gh = BusyGitHub(20, 5), r = busyRounds(gh, cap, 240)
        check("TC-315 a busy hour stays at or under a cap of \(cap)", gh.peak <= cap, "\(gh.peak) calls in 60 minutes")
        check("TC-315 the calls are used, not saved up, at a cap of \(cap)", gh.peak >= cap / 2 && r.waits.count >= 4 * cap / 30, "\(gh.peak) calls, \(r.waits.count) rounds in 4 hours")
        check("TC-315 the widget's own wait is never red at a cap of \(cap)", !r.red, "")
    }
    let r316 = busyRounds(BusyGitHub(20, 1), 900, 180)
    check("TC-316 under the cap every wait is the configured 30 s", r316.waits.allSatisfy { $0 == 30 } && r316.last.note.isEmpty, "\(r316.waits.max() ?? 0) s, \(r316.last.note)")
    check("TC-316 a busy account starts at the configured 30 s too", busyRounds(BusyGitHub(20, 5), 900, 10).waits.allSatisfy { $0 == 30 }, "")
    let free = BusyGitHub(20, 0), r317 = busyRounds(free, 60, 180)
    check("TC-317 answers that cost no call keep the configured wait at the smallest cap", r317.waits.allSatisfy { $0 == 30 } && free.peak <= 60, "\(r317.waits.max() ?? 0) s, \(free.peak) calls")
    let big = BusyGitHub(100, 0), r318 = busyRounds(big, 60, 1)
    check("TC-318 a first round bigger than the cap stops at the cap, is not red and says why",
          big.peak == 60 && !r318.red && r318.last.partialQueue && r318.last.note == "Slowed down to save the API limit", "\(big.peak) calls, \(r318.last.note)")
    _ = busyRounds(big, 60, 300, r318.col)
    check("TC-318 the next rounds read the other repos, inside the cap", big.read.count == 100 && big.peak <= 60, "\(big.read.count) repos, \(big.peak) calls")
    for account in ["acme", "renamed"] {
        let edit = BusyGitHub(20, 5), before = busyRounds(edit, 60, 1).col, r319 = busyRounds(edit, 60, 1, account: account, before)
        check("TC-319 a changed config keeps the count of the last hour (\(account))", edit.peak <= 60 && !r319.red, "\(edit.peak) calls")
        if account == "acme" { check("TC-319 an unchanged account keeps what it has read", r319.last.runningCount == 5, "\(r319.last.runningCount) jobs") }
    }
    let out = sampleFetcher()
    let k320 = Collector(try! Config.parse("{\"accounts\": [{\"name\": \"acme\", \"orgs\": [\"acme\"]}], \"max_calls_per_hour\": 60}"), { _ in out })
    _ = k320.round(testNow)
    out.failAll = 401
    let calls320 = out.calls.count
    for i in 1...20 { _ = k320.round(testNow + Double(60 + i) * 60000) }
    let refused320 = out.calls.count - calls320
    out.failAll = 0
    check("TC-320 a refused sign-in costs 1 call a round, so the cap has room for the next sign-in",
          refused320 == 20 && k320.round(testNow + 81 * 60000).firstError.isEmpty, "\(refused320) calls")
}

func coreSelfTest() -> (passed: Int, failed: Int) {
    var passed = 0, failed = 0
    func check(_ name: String, _ ok: Bool, _ detail: @autoclosure () -> String = "") {
        if ok { passed += 1; print("PASS \(name)") } else { failed += 1; let d = detail(); print("FAIL \(name)\(d.isEmpty ? "" : "  -> \(d)")") }
    }
    func eq<T: Equatable>(_ want: T, _ got: T, _ name: String) { check(name, want == got, "want \(want), got \(got)") }
    let MIN = 60000.0

    // Model: names, machines, text.
    check("glob matches case-insensitively", glob("build-box-*", "Build-Box-12"))
    check("glob needs the whole name", !glob("build-box-*", "build-boxer"))
    check("glob without * is exact", glob("lab-pc", "lab-pc") && !glob("lab-pc", "lab-pc-2"))
    check("glob treats regex characters as text", glob("acme/web.app", "acme/web.app") && !glob("acme/web.app", "acme/webxapp"))
    eq(otherName, machineFor("build-box-3", []), "TC-286 never invent a host from the first word")
    eq(otherName, machineFor("DESKTOP-AB12CD", []), "TC-287 never display an unrecognised runner as a host")
    eq(cloudName, machineFor("GitHub Actions 7", []), "GitHub's runners go to GitHub cloud")
    eq("GH", codeFor(cloudName, []), "GitHub cloud code")
    eq("MM", codeFor("mac-mini", []), "code from 2 words")
    eq("SP", codeFor("spare", []), "code from 1 word")
    do {
        let lab = [MachineRule(name: "Lab PC", code: "LP", patterns: ["lab-pc"]),
                   MachineRule(name: "Build box", code: "", patterns: ["build-box-*"]),
                   MachineRule(name: "Big box", code: "", patterns: ["big-box-*"]),
                   MachineRule(name: "Ghost", code: "", patterns: ["ghost-*"])]
        let clash = ["lab-pc-1", "build-box-1", "big-box-1", "ghost-1", "GitHub Actions 3"].map { r -> JobRow in var j = JobRow(); j.runner = r; j.startedUtc = testNow; return j }
        let cm = buildMachines(clash, lab, nil)
        let codes = cm.map { "\($0.name)=\($0.code)" }.joined(separator: ",")
        check("TC-141 machine codes are unique", Set(cm.map { $0.code }).count == cm.count && cm.count == 6, codes)
        check("TC-141 configured and cloud codes are kept", cm.contains { $0.name == "Lab PC" && $0.code == "LP" } && cm.contains { $0.name == cloudName && $0.code == "GH" }, codes)
    }
    do {
        let ci = """
        {"accounts":[{"name":"Amber","repos":["acme/test"],"runner_orgs":["acme"]}],
         "machines":[{"name":"Amber PC","code":"AM","runners":["legacy-*"]}]}
        """
        let fleet = """
        {"machines":[{"name":"Studio","code":"ST","os":"macOS","former":["Amber"],"ssh":"lab","runners":["build-"]},
                     {"name":"Office","code":"OF","os":"Windows"}],
         "runnerSources":["orgs/Acme","repos/acme/test","repos/../invalid","orgs/no?x=1"]}
        """
        let config = Config.fromText(ci, lastGood: nil, fleet: fleet)
        let rules = config.machines
        eq(["Studio", "Office"], rules.map { $0.name }, "TC-301 fleet names replace old machine names")
        eq("Amber", config.accounts[0].name, "TC-301 a matching account name stays untouched")
        eq(["acme/test"], config.accounts[0].runnerRepos, "TC-301 only valid fleet runner sources")
        eq(["acme"], config.accounts[0].runnerOrgs, "TC-301 runner sources deduplicated")
        eq("Studio", machineFor("legacy-2", rules), "TC-301 old CI patterns still find the current name")
        eq("Studio", machineFor("build-4", rules), "TC-301 fleet runner prefixes")
        eq("Studio", machineFor("AMBER-1", rules), "TC-301 match former host token")
        eq("Studio", machineFor("custom", rules, labels: ["lab"]), "TC-301 label matches host alias")
        eq("Studio", machineFor("custom", rules, host: "Amber"), "TC-301 registration machine field")
        eq(otherName, machineFor("custom", rules, labels: ["Office", "Studio"]), "TC-301 conflicting labels cannot choose a host")
        let twoMacs = rules + [MachineRule(name: "Lab", code: "LB", patterns: [], os: "Darwin")]
        eq(otherName, machineFor("custom", twoMacs, labels: ["self-hosted", "macOS"]), "TC-301 2 Macs cannot be told apart by OS")
        eq("Studio", machineFor("", rules, labels: ["machine:lab"]), "TC-301 host-qualified label")
        eq(otherName, machineFor("labour", rules), "TC-301 a host token must end on a boundary")
        let shared = [RunnerInfo(name: "duplicate", status: "online", id: "11", machine: "Office", labels: ["gpu"], scope: "acme/other"),
                      RunnerInfo(name: "duplicate", status: "online", id: "12", machine: "Studio", labels: ["gpu"], scope: "acme/test")]
        var targeted = JobRow()
        targeted.runnerID = "11"; targeted.runner = "duplicate"; targeted.repo = "acme/other"
        var queued = JobRow()
        queued.status = "queued"; queued.labels = "gpu"; queued.repo = "acme/test"
        let assigned = buildMachines([targeted, queued], rules, shared)
        check("TC-301 match runner ids and scope eligible jobs to their repo", assigned.count == 2 && assigned[0].queued == 1 && assigned[1].jobs.count == 1)
        let one = RunnerInfo(name: "unit-a", status: "online", id: "42", machine: "Office", scope: "acme/one")
        let two = RunnerInfo(name: "unit-b", status: "online", id: "42", machine: "Studio", scope: "acme/two")
        let org = RunnerInfo(name: "unit-c", status: "online", id: "42", machine: "Office", scope: "acme/")
        var both = config
        both.accounts.append(AccountConfig())
        let repeatIDs = Collector(both, { _ in FakeFetcher() })
        repeatIDs.accounts[0].runners = [one, two, org]
        repeatIDs.accounts[1].runners = [two, one]
        let totals = repeatIDs.build(testNow).machines.map { $0.runnersTotal }
        eq([1, 2], totals, "TC-306 duplicate runner ids in separate repos and orgs survive, same scope across accounts counts once")
        var first = JobRow()
        first.repo = "ACME/one"; first.runnerID = "42"
        var second = first
        second.repo = "acme/two"; second.runner = "unit-b"
        let scoped = buildMachines([first, second], rules, [one, two, org])
        check("TC-306 only eligible ids with compatible names select a host", scoped[0].jobs.first?.repo == "acme/two" && scoped[1].jobs.first?.repo == "ACME/one")
        first.repo = "other/repo"; first.runner = "unit-b"
        second.runnerID = "99"
        let names = buildMachines([first, second], rules, [one, two, org])
        check("TC-306 name fallback is scoped", names[0].jobs.count == 1 && names.last?.name == otherName && names.last?.jobs.first?.repo == "other/repo")
        second.runnerID = "42"; second.runner = ""
        eq(otherName, buildMachines([second], rules, [two, org]).last?.name, "TC-306 an ambiguous id cannot bind a job")
        let http = FakeFetcher()
        let path = "/repos/acme/test/actions/runs"
        http.answers["/orgs/acme/actions/runners?per_page=100"] = """
        {"runners":[{"id":1,"name":"sample-host","status":"online","busy":true,"labels":[{"name":"self-hosted"},{"name":"macOS"}]},
                    {"id":2,"name":"pool-ci-1","status":"online","labels":[{"name":"self-hosted"},{"name":"lab"},{"name":"gpu"}]},
                    {"id":3,"name":"pool-ci-2","status":"offline","machine":"Amber"},
                    {"id":4,"name":"spare-x","status":"offline"},{"id":5,"name":"spare-y","status":"online"}]}
        """
        http.answers["/repos/acme/test/actions/runners?per_page=100"] = #"{"runners":[]}"#
        http.answers["\(path)?status=in_progress&per_page=100"] = runsJSON(1, [runJSON("acme/test", 1, "Build sample-host on Amber PC", "pool-ci-2", 0, 10, "s1")])
        http.answers["\(path)/1/jobs?filter=latest&per_page=100"] = "{\"jobs\":[" + [
            jobJSON("acme/test", 101, "Compile on pool-ci-1", "in_progress", "sample-host", 10, [], ["Check spare-y"], 1),
            jobJSON("acme/test", 102, "Test", "queued", "", 14, ["self-hosted","gpu"], [], 0),
            jobJSON("acme/test", 103, "Bundle", "queued", "", 2, ["spare-x"], [], 0)
        ].joined(separator: ",") + "]}"
        let run = runJSON("acme/test", 2, "Deploy", "main", 0, 3, "s2").replacingOccurrences(of: "in_progress", with: "queued")
        http.answers["\(path)?status=queued&per_page=100"] = runsJSON(1, [run])
        http.answers["\(path)/2/jobs?filter=latest&per_page=100"] = "{\"jobs\":[" + [
            jobJSON("acme/test", 104, "Deploy", "queued", "", 8, ["Amber"], [], 0),
            jobJSON("acme/test", 105, "Sign", "queued", "", 29, ["self-hosted","macOS"], [], 0)
        ].joined(separator: ",") + "]}"
        let collector = Collector(config, { _ in http })
        let snap = collector.round(testNow)
        let rows = cardLines(snap, config, testNow)
        eq(["Studio","Office",otherName,waitingName], rows.filter { $0.kind == "machine" }.map { $0.name }, "TC-302 1 row per host, including idle hosts and waiting jobs")
        check("TC-302 registration counts and oldest job wait", rows.contains { $0.name == "Studio" && $0.right == "2 of 3 online · 1 busy" && $0.detail == "3 queued · oldest 30 min" })
        check("TC-302 no online registrations need attention", rows.contains { $0.name == "Office" && $0.text == "Needs attention" && $0.level == 2 })
        check("TC-303 unmatched registrations are counted together", rows.contains { $0.name == otherName && $0.right == "1 of 2 online · 0 busy" && $0.detail == "0 queued · oldest 0 min" })
        check("TC-308 unassigned queued job goes to Waiting for a runner", rows.contains { $0.name == waitingName && $0.right == "0 jobs starting" && $0.detail == "1 queued · oldest 3 min" })
        let output = rows.map { [$0.text,$0.code,$0.name,$0.right,$0.title,$0.detail].joined(separator: " ") }.joined(separator: " ") + accessibleText(buildCells(snap, config, testNow))
        check("TC-304 no runner, label or old machine names in card or pill",
              !["Amber","sample-host","pool-ci-1","pool-ci-2","spare-x","spare-y"].contains { output.contains($0) }, output)
        var diagnostic = snap
        diagnostic.accounts[0].error = "Check pool-ci-2 on Amber PC"
        diagnostic.note = "Waiting on lab host"
        let messages = cardLines(diagnostic, config, testNow).filter { $0.kind == "problem" }.map { $0.text }.joined(separator: " ")
        check("TC-304 diagnostics hide runner and former host names but keep account names",
              messages.hasPrefix("Amber: ") && !messages.contains("pool-ci-2") && !messages.contains("Amber PC") && !messages.contains("lab host"), messages)
        check("TC-305 queued runs and individual jobs counted separately", snap.queuedCount == 1 && snap.jobs.count == 5 && snap.runningCount == 1)
        _ = collector.round(testNow + 10000)
        eq(1, http.calls.filter { $0.contains("/runs/2/jobs?") }.count, "TC-305 unchanged queued jobs use the cache")
        http.failPath["\(path)/2/jobs?filter=latest&per_page=100"] = 403
        let partial = collector.round(testNow + 61000)
        check("TC-305 a denied job list keeps run totals without guesses", partial.partialQueue && partial.queuedCount == 1 && partial.jobs.count == 3)
        http.failPath = [:]
        let kept305 = Collector(config, { _ in http })
        _ = kept305.round(testNow)
        http.failPath["\(path)/2/jobs?filter=latest&per_page=100"] = 502
        let failed = kept305.round(testNow + 61000)
        check("TC-324 a queued run whose job list fails keeps its last jobs, marked old",
              failed.partialQueue && failed.queuedCount == 1 && failed.jobs.count == 5 && failed.jobs.filter { $0.old && $0.readUtc == testNow }.count == 2, "\(failed.jobs.count) jobs")
        http.remaining = 800
        http.calls.removeAll()
        let limited = Collector(config, { _ in http }).round(testNow)
        check("TC-305 skip queued detail when the budget is low", limited.partialQueue && !http.calls.contains { $0.contains("/runs/2/jobs?") })

        // TC-307..310: starting/queued runner-less jobs, GitHub-hosted labels without runner_name, and repo runner auto-discovery.
        let poolRunners = [
            RunnerInfo(name: "studio-1", status: "online", id: "1", labels: ["self-hosted", "shared-pool"], scope: "acme/"),
            RunnerInfo(name: "office-1", status: "online", id: "2", labels: ["self-hosted", "shared-pool"], scope: "acme/")
        ]
        var startJob = JobRow()
        startJob.repo = "acme/api"; startJob.status = "in_progress"; startJob.labels = "self-hosted,shared-pool"; startJob.startedUtc = testNow - MIN
        let m307 = buildMachines([startJob], rules, poolRunners)
        check("TC-307 starting job without runner goes to Waiting for a runner, never Unknown machine",
              !m307.contains { $0.name == otherName } && m307.contains { $0.name == waitingName && $0.jobs.count == 1 && !$0.needsAttention })
        // A machine running a job is online even when no runner list could be read (0 of 0): never Needs attention.
        var onStudio = JobRow()
        onStudio.repo = "acme/api"; onStudio.status = "in_progress"; onStudio.runner = "studio-1"; onStudio.labels = "self-hosted"; onStudio.startedUtc = testNow - 2 * MIN
        let busyNoList = buildMachines([onStudio], rules, nil).first { $0.jobs.count == 1 }
        check("a machine running a job never needs attention, even with 0 runners read",
              busyNoList != nil && busyNoList!.runnersTotal == 0 && !busyNoList!.needsAttention)
        let offStudio = [RunnerInfo(name: "studio-1", status: "offline", id: "1", labels: ["self-hosted"], scope: "acme/")]
        let busyAllOff = buildMachines([onStudio], rules, offStudio).first { $0.jobs.count == 1 }
        check("a machine whose listed runners are all offline still needs attention, even with a job shown running",
              busyAllOff != nil && busyAllOff!.runnersTotal == 1 && busyAllOff!.needsAttention)
        var s307 = Snapshot(); s307.takenUtc = testNow; s307.jobs = [startJob]; s307.machines = m307
        let p307 = buildCells(s307, config, testNow)
        check("TC-307 pill shows WT 1 and no Unknown", p307.contains { $0.code == waitingCode && $0.value == "1" } && !p307.contains { $0.code == "UM" })

        var qShared = JobRow(); qShared.repo = "acme/api"; qShared.status = "queued"; qShared.labels = "self-hosted,shared-pool"; qShared.createdUtc = testNow - 5 * MIN
        var qConflict = JobRow(); qConflict.repo = "acme/api"; qConflict.status = "queued"; qConflict.labels = "Studio,Office"; qConflict.createdUtc = testNow - 2 * MIN
        let m308 = buildMachines([qShared, qConflict], rules, poolRunners)
        check("TC-308 queued runner-less jobs go to Waiting for a runner, never Unknown machine",
              !m308.contains { $0.name == otherName } && m308.contains { $0.name == waitingName && $0.queued == 2 })
        var s308 = Snapshot(); s308.takenUtc = testNow; s308.jobs = [qShared, qConflict]; s308.machines = m308
        let p308 = buildCells(s308, config, testNow)
        check("TC-308 queued-only waiting jobs add no WT or UM cell on the pill", !p308.contains { $0.code == waitingCode || $0.code == "UM" })

        let hosted = ["ubuntu-latest", "ubuntu-24.04", "windows-2025", "macos-15", "ubuntu-slim"]
        let cloudRows = hosted.map { l -> JobRow in var j = JobRow(); j.repo = "acme/api"; j.status = "queued"; j.labels = l; j.createdUtc = testNow - MIN; return j }
        var shUbuntu = JobRow(); shUbuntu.repo = "acme/api"; shUbuntu.status = "queued"; shUbuntu.labels = "self-hosted,ubuntu-24.04"; shUbuntu.createdUtc = testNow - MIN
        let m309 = buildMachines(cloudRows + [shUbuntu], rules, poolRunners)
        check("TC-309 GitHub-hosted labels without runner_name resolve to GitHub cloud and self-hosted stays self-hosted",
              m309.contains { $0.name == cloudName && $0.queued == 5 } && m309.contains { $0.name == waitingName && $0.queued == 1 } && !m309.contains { $0.name == otherName })

        let autoCfg = Config.fromText(#"{"accounts":[{"name":"acme","orgs":["acme"],"runner_orgs":["acme"]}],"machines":[]}"#, lastGood: nil,
                                      fleet: #"{"machines":[{"name":"Studio","code":"ST","os":"macOS","runners":["studio-"]},{"name":"Office","code":"OF","os":"Linux","runners":["office-"]}]}"#)
        let autoHTTP = FakeFetcher()
        autoHTTP.answers["/orgs/acme/repos?type=all&sort=pushed&per_page=100&page=1"] = "[\(repoJSON("acme/mobile", 0, false)),\(repoJSON("acme/empty", 0, false))]"
        autoHTTP.answers["/orgs/acme/actions/runners?per_page=100"] = #"{"total_count":1,"runners":[{"id":2,"name":"office-1","os":"Linux","status":"online","busy":false,"labels":[{"name":"self-hosted"},{"name":"Linux"}]}]}"#
        autoHTTP.answers["/repos/acme/mobile/actions/runs?status=in_progress&per_page=100"] = runsJSON(1, [runJSON("acme/mobile", 501, "Mobile CI", "main", 0, 5, "u1")])
        autoHTTP.answers["/repos/acme/mobile/actions/runs/501/jobs?filter=latest&per_page=100"] = "{\"jobs\":["
            + jobJSON("acme/mobile", 1501, "android-test", "in_progress", "mobile-ci-1", 5, ["self-hosted", "mobile-tag"], [], 0).replacingOccurrences(of: "\"runner_name\":", with: "\"runner_id\": 25, \"runner_name\":") + ","
            + jobJSON("acme/mobile", 1502, "android-lint", "queued", "", 2, ["self-hosted", "mobile-tag"], [], 0) + "]}"
        autoHTTP.answers["/repos/acme/mobile/actions/runs?status=queued&per_page=100"] = runsJSON(0, [])
        autoHTTP.answers["/repos/acme/mobile/actions/runners?per_page=100"] = #"{"total_count":1,"runners":[{"id":25,"name":"mobile-ci-1","os":"macOS","status":"online","busy":true,"labels":[{"name":"self-hosted"},{"name":"macOS"},{"name":"mobile-tag"}]}]}"#
        autoHTTP.answers["/repos/acme/empty/actions/runs?status=in_progress&per_page=100"] = runsJSON(1, [runJSON("acme/empty", 502, "Check", "main", 0, 1, "u1")])
        autoHTTP.answers["/repos/acme/empty/actions/runs/502/jobs?filter=latest&per_page=100"] = "{\"jobs\":[" + jobJSON("acme/empty", 1503, "wait", "queued", "", 1, ["self-hosted", "unregistered-tag"], [], 0) + "]}"
        autoHTTP.answers["/repos/acme/empty/actions/runs?status=queued&per_page=100"] = runsJSON(0, [])
        autoHTTP.answers["/repos/acme/empty/actions/runners?per_page=100"] = #"{"total_count":0,"runners":[]}"#
        let autoCol = Collector(autoCfg, { _ in autoHTTP })
        let autoSnap = autoCol.round(testNow)
        check("TC-310 auto-discovered repo runner matches both running and queued jobs to the only Mac",
              autoSnap.machines.contains { $0.name == "Studio" && $0.jobs.count == 1 && $0.queued == 1 && $0.runnersOnline == 1 }
              && !autoSnap.machines.contains { $0.name == otherName })
        let before310 = autoHTTP.calls.count
        _ = autoCol.round(testNow + 15e3)
        let second310 = Array(autoHTTP.calls[before310...])
        check("TC-310 discovered and empty repo runner lists respect cooldowns on the next round",
              !second310.contains("/repos/acme/mobile/actions/runners?per_page=100") && !second310.contains("/repos/acme/empty/actions/runners?per_page=100"))
    }
    eq("45 s", elapsed(45e3), "elapsed seconds")
    eq("12 min", elapsed(12.7 * MIN), "elapsed minutes")
    eq("1 h 35 min", elapsed(95 * MIN), "elapsed hours")
    eq("2 d 3 h", elapsed(51 * 60 * MIN), "elapsed days")
    eq("0 s", elapsed(-5000), "elapsed never negative")
    eq("1 job", count(1, "job", "jobs"), "count singular")
    eq("1,234 jobs", count(1234, "job", "jobs"), "count plural with separator")
    eq("1.2k", short(1234), "short count")
    eq("579", short(579), "short count under 1,000")
    eq("12k", short(12345), "short count over 10,000")
    eq(0, queueLevel(testNow - 5 * MIN, testNow, 10, 30), "queue 5 min is fine")
    eq(1, queueLevel(testNow - 15 * MIN, testNow, 10, 30), "queue 15 min warns")
    eq(2, queueLevel(testNow - 45 * MIN, testNow, 10, 30), "queue 45 min is critical")
    eq(0, queueLevel(0, testNow, 10, 30), "no queue time is fine")
    eq(2, runLevel(7 * 3600e3), "a 7 h job looks stuck")
    eq(testNow, time(.string("2026-01-15T12:00:00Z")), "GitHub times are read")
    eq(testNow + 500, time(.string("2026-01-15T12:00:00.500Z")), "times with fractions are read")

    // Config: the example parses, values are clamped, a broken file is reported.
    let ex = try? Config.parse(Config.example)
    eq(1, ex?.accounts.count ?? 0, "example has 1 account")
    check("example account with no repos watches its own recent repos", ex?.accounts.first?.auto == true)
    eq(1, ex?.machines.count ?? 0, "example has 1 machine rule")
    let clamp = try? Config.parse("{\"poll_seconds\": 1, \"max_calls_per_hour\": 99999, \"queue_warn_minutes\": 20, \"queue_crit_minutes\": 5, \"machines\": [{\"name\": \"x\", \"code\": \"ABCD\"}]}")
    eq(10, clamp?.pollSeconds ?? 0, "poll interval at least 10 s")
    eq(4500, clamp?.maxCallsPerHour ?? 0, "hourly cap at most 4,500")
    eq(20, clamp?.queueCritMinutes ?? 0, "critical wait never under the warning")
    eq("ABC", clamp?.machines.first?.code ?? "", "machine code cut to 3 letters")
    eq(1, clamp?.accounts.count ?? 0, "no accounts means the default account")
    let poll = { (t: String) in (try? Config.parse(t))?.pollSeconds ?? -1 }
    eq(120, poll(Config.withPollSeconds(sampleConfigText, 120)), "TC-143 menu interval replaces poll_seconds")
    eq(300, poll(Config.withPollSeconds("{ \"orgs\": [] }", 300)), "TC-144 menu interval is added when the config has none")
    eq(60, poll(Config.withPollSeconds("{}", 60)), "TC-145 menu interval works on an empty config")
    eq(600, poll(Config.withPollSeconds(Config.example, 600)), "TC-146 menu interval works on the example config")
    eq(1, (try? Config.parse(Config.withPollSeconds(sampleConfigText, 60)))?.accounts.count ?? 0, "TC-147 menu interval keeps the rest of the config")
    eq(46, poll("{\"poll_seconds\": 45.7}"), "TC-282 a decimal poll_seconds rounds (45.7 -> 46)")
    eq(45, poll("{\"poll_seconds\": 44.5}"), "TC-282 a half rounds away from zero (44.5 -> 45)")
    eq(600, poll("{\"poll_seconds\": 1e20}"), "TC-282 a huge poll_seconds is clamped to 600")
    eq(30, poll("{\"poll_seconds\": true}"), "TC-282 true is no number: the default 30 s stays")
    for old in ["1e2", "45.5", "\"45\"", "null", "-5", "\"a\\\"b\"", "false"] {
        let w = Config.withPollSeconds("{\"poll_seconds\": \(old), \"orgs\": []}", 60)
        check("TC-283 Refresh every replaces poll_seconds \(old)", poll(w) == 60 && w.components(separatedBy: "poll_seconds").count == 2 && w.contains("\"orgs\": []"), w)
    }
    check("TC-284 machine names sort lower-cased, code unit by code unit (B-x, B_x, Bz)", cmpName("B-x", "B_x") && cmpName("B_x", "Bz") && !cmpName("lab", "LAB") && !cmpName("LAB", "lab"))
    eq("e\u{301}ab", (try? Config.parse("{\"machines\": [{\"name\": \"x\", \"code\": \"e\u{301}abc\"}]}"))?.machines.first?.code ?? "", "TC-285 a code keeps the accent on its letter")
    check("TC-148 About has a version and a link", !appVersion.isEmpty && homeURL.hasPrefix("https://github.com/"))
    check("TC-277 the menu's brand line says by Solarity AI and opens solarityai.com", brandText == "by Solarity AI \u{00B7} solarityai.com" && brandURL == "https://solarityai.com")
    let cfg = sampleConfig()
    check("exclude patterns", cfg.excluded("acme/sandbox-1") && !cfg.excluded("acme/web-app"))
    check("a broken config file throws for Load to report", (try? Config.parse("{ not json")) == nil)
    check("a config that is not an object throws", (try? Config.parse("[1, 2]")) == nil)
    let kept = Config.fromText("{ not json", lastGood: cfg)
    check("a broken config keeps the last good one and says why", kept.accounts.first?.name == "acme" && kept.error.contains("still using the last good config"), kept.error)
    if let g = try? Config.parse("{\"accounts\": [{\"name\": \"corp\", \"api\": \"https://ghe.acme.test/api/v3/\", \"token_env\": \"CORP_TOKEN\", \"repos\": [\"corp/app\"]}]}") {
        check("account keys: api without the trailing /, token_env, repos turn auto off",
              g.accounts[0].api == "https://ghe.acme.test/api/v3" && g.accounts[0].tokenEnv == "CORP_TOKEN" && !g.accounts[0].auto, "\(g.accounts[0])")
    } else { check("account keys parse", false) }

    // Collector on the invented org.
    let f = sampleFetcher()
    let col = Collector(cfg, { _ in f })
    let s = col.round(testNow)
    let calls1 = f.calls.count
    eq(4, s.reposWatched, "archived and excluded repos are skipped")
    eq(6, s.runningCount, "6 jobs running")
    eq(7, s.jobs.count, "plus 1 job waiting for a runner; completed jobs dropped")
    eq(243, s.queuedCount, "queued runs summed over repos")
    eq("web-app", s.queues.first.map { repoShort($0.repo) } ?? "", "longest wait first")
    eq(testNow - 69 * MIN, s.longestQueue(testNow)?.oldestUtc ?? 0, "oldest queued run read from the last page")
    check("the last queue page is fetched", f.calls.contains("/repos/acme/web-app/actions/runs?status=queued&per_page=100&page=3"))
    check("excluded repo never called", !f.calls.contains { $0.contains("sandbox") })
    let find = { (n: String) in s.machines.first { $0.name == n } }
    eq(3, find("Build box")?.jobs.count ?? -1, "Build box runs 3 jobs")
    eq(2, find("Mac mini")?.jobs.count ?? -1, "Mac mini runs 2 jobs")
    eq("offline", find("Lab PC")?.state ?? "", "Lab PC offline from the runner list")
    eq(1, find(cloudName)?.jobs.count ?? -1, "1 job on GitHub's cloud")
    eq(cloudName, s.machines.last?.name ?? "", "GitHub cloud listed last")
    eq("api", find("Build box")?.jobs.first.map { repoShort($0.repo) } ?? "", "longest-running job first")
    let e2e = s.jobs.first { $0.job == "e2e (chrome)" }
    eq(4348, e2e?.pr ?? 0, "pull request number kept")
    eq("step 6/8 Upload", e2e.map(stepText) ?? "", "running step and count")
    eq("PR 4348", e2e.map(whereText) ?? "", "where says the PR")
    eq(4800 - (calls1 - 1), s.accounts.first?.remaining ?? 0, "API calls left from the last answer")

    // The next round 10 s later: runs unchanged, so no job lists are read again, and no repo list.
    let s2 = col.round(testNow + 10e3)
    let second = Array(f.calls[calls1...])
    check("unchanged runs: job lists not read again", !second.contains { $0.contains("/jobs?") }, second.joined(separator: " "))
    check("repo list kept for 10 min", !second.contains { $0.hasPrefix("/orgs/acme/repos") })
    check("a cold repo is not checked every round", !second.contains { $0.contains("acme/docs") })
    eq(6, s2.runningCount, "same jobs on the second round")
    f.answers["/repos/acme/mobile/actions/runs?status=in_progress&per_page=100"] = runsJSON(1, [runJSON("acme/mobile", 301, "iOS", "main", 0, 3, "u2")])
    let before = f.calls.count
    _ = col.round(testNow + 20e3)
    check("a changed run's jobs are read again", f.calls[before...].contains("/repos/acme/mobile/actions/runs/301/jobs?filter=latest&per_page=100"))

    // Budget: slowed under 1,000 left, paused under 200 until the reset.
    let b = Budget()
    var low = Fetch(); low.status = 200; low.remaining = 900; low.limit = 5000; low.resetUtc = testNow + 30 * MIN
    b.record(low, testNow); eq(1, b.level(testNow, 900), "under 1,000 calls left slows down")
    low.remaining = 150; b.record(low, testNow); eq(2, b.level(testNow, 900), "under 200 calls left pauses")
    eq(1, b.level(testNow + 31 * MIN, 900), "the pause ends at the reset")
    let b2 = Budget()
    var ok = Fetch(); ok.status = 200; ok.remaining = 4000
    for _ in 0..<5 { b2.record(ok, testNow) }
    var cached = Fetch(); cached.status = 200; cached.fromCache = true
    b2.record(cached, testNow)
    eq(5, b2.lastHour(testNow), "a 304 costs no call")
    eq(1, b2.level(testNow, 5), "the hourly cap slows down")
    eq(0, b2.lastHour(testNow + 61 * MIN), "calls older than 1 h drop out")

    // A paused account makes no calls; a missing token is reported.
    let dead = sampleFetcher(); dead.prepareError = "gh is not signed in as octo-dev"
    let ds = Collector(cfg, { _ in dead }).round(testNow)
    eq(0, dead.calls.count, "no token: no calls")
    eq("acme: gh is not signed in as octo-dev", ds.firstError, "no token: the reason is shown")
    let poor = sampleFetcher(); poor.remaining = 150
    let pc = Collector(cfg, { _ in poor })
    _ = pc.round(testNow)
    let pcalls = poor.calls.count
    let ps = pc.round(testNow + 30e3)
    eq(pcalls, poor.calls.count, "paused: no calls until the reset")
    eq("Paused until the API limit resets", ps.note, "paused: the card says why")
    eq(300, pc.nextDelaySec(testNow + 30e3), "paused: 5 min between rounds")
    eq(30, col.nextDelaySec(testNow), "normal: the configured interval")

    // The age limit is the wait the widget chose plus 2 minutes; a planned pause is neutral, red stays for a real fault.
    let until = "until \(clock(testNow + 40 * MIN))"
    let isOld = { (x: Snapshot, sec: Double) in buildCells(x, cfg, testNow + sec * 1000).first?.code == "Old CI data" }
    let rich = sampleFetcher(); rich.remaining = 150
    let p311 = Collector(cfg, { _ in rich }).round(testNow)
    let c311 = buildCells(p311, cfg, testNow + 300e3)
    check("TC-311 a planned pause of 300 s is not red and keeps its numbers", p311.waitSec == 300 && c311.first?.level == 0 && c311.first?.value == "6" && c311.last?.value == "243", "\(c311)")
    check("TC-311 the pill says until when, neutral", c311.contains { $0.kind == "pause" && $0.code == "Paused" && $0.value == until && $0.level == 0 && $0.spoken == "paused \(until)" }, "\(c311)")
    let l311 = cardLines(p311, cfg, testNow + 300e3)
    check("TC-311 the card's pause line is neutral", l311.contains { $0.kind == "note" && $0.text == "Paused \(until) to save the API limit" } && !l311.contains { $0.kind == "problem" && $0.text.contains("aused") })
    let late = Collector(cfg, { _ in let x = sampleFetcher(); x.remaining = 150; return x })
    _ = late.round(testNow)
    eq(testNow + 44 * MIN, late.build(testNow + 39 * MIN).pausedUntil, "TC-311 a reset before the next round: paused until that round")
    let slow = sampleFetcher(); slow.remaining = 900
    let s312 = Collector(cfg, { _ in slow }).round(testNow)
    check("TC-312 a slowed round of 174 s is not old", s312.waitSec == 120 && !isOld(s312, 174) && s312.pausedUntil == 0 && !buildCells(s312, cfg, testNow).contains { $0.kind == "pause" })
    check("TC-313 a real stop is old data 2 min after the planned wait", s.waitSec == 30 && !isOld(s, 150) && isOld(s, 151) && !isOld(s312, 240) && isOld(s312, 241) && !isOld(p311, 420) && isOld(p311, 421))
    let r314 = sampleFetcher(); r314.failAll = 401; r314.remaining = 59   // GitHub's anonymous budget comes with a 401
    let k314 = Collector(cfg, { _ in r314 })
    for sec in [0.0, 300] {
        let x = k314.round(testNow + sec * 1000)
        let cells = buildCells(x, cfg, testNow + sec * 1000)
        check("TC-314 a refused sign-in is red, not a pause (\(Int(sec)) s)", cells.first?.value == "!" && cells.first?.level == 2 && x.pausedUntil == 0 && x.firstError.contains("refused the token"), x.firstError)
    }
    r314.failAll = 0; r314.remaining = 4000
    check("TC-314 a new sign-in is read at the next round", k314.round(testNow + 600e3).firstError.isEmpty)

    hourlyCapChecks { name, ok, detail in check(name, ok, detail) }

    // A server that fails or answers garbage is an error, never "nothing running".
    for (what, setup) in [("a 500 on every call", { (x: FakeFetcher) in x.failAll = 500 }), ("unreadable JSON", { (x: FakeFetcher) in x.garbage = true })] {
        let bad = sampleFetcher(); setup(bad)
        let bs = Collector(cfg, { _ in bad }).round(testNow)
        let cells = buildCells(bs, cfg, testNow)
        check("\(what): the account shows an error", bs.firstError.hasPrefix("acme: could not list the repos of acme"), bs.firstError)
        check("\(what): the pill shows ! and an unknown queue", cells.first?.value == "!" && cells.last?.value == unknownText, accessibleText(cells))
        check("\(what): the card never says nothing is running", !cardLines(bs, cfg, testNow).contains { $0.kind == "nothing" })
    }
    let part = sampleFetcher()
    let pcol = Collector(cfg, { _ in part })
    _ = pcol.round(testNow)
    part.failPath["/repos/acme/api/actions/runs?status=in_progress&per_page=100"] = 502
    let pps = pcol.round(testNow + 100e3)
    eq("1 repo could not be read (acme)", pps.note, "a repo that fails to read is named in the note")
    let cc = sampleFetcher()
    let ccol = Collector(cfg, { _ in cc })
    ccol.cancel()
    _ = ccol.round(testNow)
    eq(0, cc.calls.count, "a cancelled collector makes no calls")

    // Tokens: token_env first, else gh for the account's host and user.
    eq("github.com", tokenHost("https://api.github.com"), "token host for github.com")
    eq("ghe.acme.test", tokenHost("https://ghe.acme.test/api/v3"), "token host for GitHub Enterprise")
    eq("acme.test", tokenHost("https://api.acme.test"), "token host drops api.")
    var ranArgs: [String] = []
    var acct = AccountConfig(); acct.ghUser = "octo-dev"
    let t1 = readToken(acct, env: { _ in nil }, gh: { "/opt/homebrew/bin/gh" }, run: { _, a in ranArgs = a; return (0, "gho_test123\n") })
    eq("gho_test123", t1.token ?? "", "token read from gh")
    eq("auth token -h github.com -u octo-dev", ranArgs.joined(separator: " "), "gh is asked for the right host and user")
    eq("gh is not signed in as octo-dev", readToken(acct, env: { _ in nil }, gh: { "/usr/bin/gh" }, run: { _, _ in (1, "") }).why, "gh signed out is reported")
    eq("gh is not signed in: run gh auth login", readToken(AccountConfig(), env: { _ in nil }, gh: { "/usr/bin/gh" }, run: { _, _ in (1, "") }).why, "TC-274 gh signed out with no gh_user names the next step")
    check("missing gh is reported", readToken(AccountConfig(), env: { _ in nil }, gh: { nil }, run: { _, _ in (0, "x") }).why.hasPrefix("GitHub CLI (gh) not found"))
    var envAcct = AccountConfig(); envAcct.tokenEnv = "CORP_TOKEN"
    eq("tok-env", readToken(envAcct, env: { $0 == "CORP_TOKEN" ? " tok-env \n" : nil }, gh: { nil }, run: { _, _ in (0, "") }).token ?? "", "token_env is read and trimmed")
    eq("environment variable CORP_TOKEN is empty", readToken(envAcct, env: { _ in "" }, gh: { nil }, run: { _, _ in (0, "") }).why, "an empty token_env is reported")
    check("gh output with spaces is not taken as a token", readToken(AccountConfig(), env: { _ in nil }, gh: { "/usr/bin/gh" }, run: { _, _ in (0, "not a token\n") }).token == nil)

    // Pill cells.
    let sc = buildCells(s, cfg, testNow)
    eq("6", sc.first?.value ?? "", "pill title shows the running total")
    check("pill shows Lab PC offline", sc.contains { $0.code == "LP" && $0.state == "offline" && $0.value == unknownText })
    let qc = sc.last!
    check("queue cell: count and critical wait", qc.kind == "queue" && qc.value == "243" && qc.level == 2, "\(qc)")
    let fc = buildCells(failedSnapshot(), cfg, testNow)
    eq("!", fc.first?.value ?? "", "pill shows ! when no account can read")
    check("TC-142 queue unknown when every account fails", fc.last?.value == unknownText && fc.last?.spoken == "queue unknown")
    let lc = buildCells(Snapshot(), cfg, testNow)
    check("TC-142 queue shows … while reading", lc.first?.value == loadingText && lc.last?.value == loadingText && lc.last?.spoken == "queue unknown")
    let fsub = cardLines(failedSnapshot(), cfg, testNow).first { $0.kind == "sub" }?.text ?? ""
    check("TC-281 card sub line names the last try when no account can read", fsub.hasPrefix("Last try ") && !fsub.contains("watched"), fsub)
    let ksub = cardLines(s, cfg, testNow).first { $0.kind == "sub" }?.text ?? ""
    check("TC-281 card sub line keeps the repo count when GitHub was read", ksub.contains(" watched · Updated "), ksub)
    let stale = buildCells(s, cfg, testNow + 10 * MIN)
    check("TC-142 the queue keeps its last count when the data is 10 min old", stale.last?.value == "243" && stale.last?.level == 2)
    check("pill has text for screen readers", accessibleText(sc).contains("Lab PC offline"), accessibleText(sc))
    let heavy = heavySnapshot(cfg)
    check("pill shows at most 8 machines", buildCells(heavy, cfg, testNow).filter { $0.kind == "machine" }.count <= maxPillMachines + 1)
    eq("title,queue", compactCells(sc).map { $0.kind }.joined(separator: ","), "a full menu bar keeps only the title and the queue")
    var fit = CompactFit()
    check("fit: a visible pill stays full", !fit.update(visible: true) && !fit.compact)
    check("fit: a hidden pill turns compact once", fit.update(visible: false) && fit.compact && !fit.update(visible: false))
    check("fit: a retry tries the full pill again", fit.reset() && !fit.compact && !fit.reset())

    // Card lines.
    let lines = cardLines(s, cfg, testNow, maxHeight: 2000)
    check("job rows open the job on GitHub", lines.contains { $0.kind == "job" && $0.url.hasPrefix("https://github.com/acme/web-app/actions/runs/1/job/") })
    check("queue rows open the queued runs", lines.contains { $0.kind == "queue" && $0.url == "https://github.com/acme/web-app/actions?query=is%3Aqueued" })
    check("card names every busy machine", ["Build box", "Mac mini", cloudName].allSatisfy { n in lines.contains { $0.kind == "machine" && $0.name == n } })
    let foot = lines.last?.text ?? ""
    check("card footer shows the API budget and the interval", foot.hasPrefix("API ") && foot.hasSuffix("refresh every 30 s"), foot)
    check("TC-308 untargeted queued job counted as Waiting for a runner without exposing labels", lines.contains { $0.name == waitingName && $0.detail == "1 queued · oldest 1 min" })
    check("a failed account is shown as a problem", cardLines(failedSnapshot(), cfg, testNow).contains { $0.kind == "problem" && $0.text == "acme: gh is not signed in as octo-dev" })
    for (name, snap) in [("sample", s), ("heavy", heavy), ("failed", failedSnapshot()), ("loading", Snapshot())] {
        for cap in [400.0, 700, 1050] {
            let h = cardHeight(cardLines(snap, cfg, testNow, maxHeight: cap))
            check("card \(name) fits its height cap \(Int(cap))", h <= cap + 40, "\(h) > \(cap)")
        }
    }
    let hl = cardLines(heavy, cfg, testNow, maxHeight: 700)
    check("a heavy card folds the rest into +N more", hl.contains { $0.kind == "more" } && hl.contains { $0.kind == "queueMore" })

    // Data that is only old (#354): every cell stays as it was, the running cell alone says so, and time that passes
    // without a read starts no warning. The same cases as windows/src/TestModes.cs (OldData).
    let hour = 60 * MIN
    let was = buildCells(s, cfg, testNow), aged = buildCells(s, cfg, testNow + hour)
    check("TC-321 old data: the pill keeps the last running number under Old CI data",
          aged[0].value == "6" && aged[0].level == 0 && aged[0].code == "Old CI data" && aged[0].spoken == "6 jobs running, old CI data", "\(aged[0])")
    check("TC-321 old data: every other cell of the pill is as with fresh data", Array(aged.dropFirst()) == Array(was.dropFirst()), "\(aged.dropFirst())")
    func note(_ x: Snapshot, _ at: Double, _ cap: Double = 700) -> String {
        cardLines(x, cfg, at, maxHeight: cap).first { $0.kind == "runHead" }?.right ?? "none"
    }
    let calm = quietSnapshot(cfg)
    eq("Old CI data · 0 jobs", note(calm, testNow + 12 * MIN), "TC-322 old data with 0 running jobs: the notice is in the Running heading")
    eq("Old CI data · 6 jobs", note(s, testNow + 12 * MIN), "TC-322 old data with 6 running jobs: the notice is in the Running heading")
    check("TC-322 fresh data: no notice", note(calm, testNow) == "none" && note(s, testNow) == "none")
    for (name, x) in [("quiet", calm), ("sample", s), ("heavy", heavy)] {
        for cap in [400.0, 700, 1050] {
            let h = cardHeight(cardLines(x, cfg, testNow + 12 * MIN, maxHeight: cap))
            check("TC-322 the notice has its place on the \(name) card at \(Int(cap))", note(x, testNow + 12 * MIN, cap).hasPrefix("Old CI data") && h <= cap + 40, "\(h) > \(cap)")
        }
    }
    // 1 job 10 min under the "may be stuck" limit and 1 queue 1 min under the first queue limit, both read at testNow.
    var young = Snapshot()
    young.takenUtc = testNow; young.reposWatched = 1
    var soak = JobRow()
    soak.repo = "acme/api"; soak.workflow = "CI"; soak.job = "soak"; soak.url = "https://github.com/acme/api/actions/runs/1"
    soak.runner = "build-box-1"; soak.startedUtc = testNow - 350 * MIN
    young.jobs = [soak]
    young.queues = [QueueRow(repo: "acme/api", url: "https://github.com/acme/api/actions", count: 2, oldestUtc: testNow + MIN - Double(cfg.queueWarnMinutes) * MIN)]
    young.machines = buildMachines(young.jobs, cfg.machines, nil)
    young.accounts = [AccountHealth(name: "acme", remaining: 4000, limit: 5000)]
    func levels(_ x: Snapshot, _ at: Double) -> String {
        let rows = cardLines(x, cfg, at).filter { $0.kind == "job" || $0.kind == "queue" }.map { "\($0.kind) \($0.level) \($0.elapsedText)" }
        return (["pill \(buildCells(x, cfg, at).last?.level ?? -1)"] + rows).joined(separator: ", ")
    }
    let calmLevels = levels(young, testNow)
    check("TC-323 old data starts no warning on the queue cell, the job row or the queue row", levels(young, testNow + 3 * hour) == calmLevels && calmLevels.hasPrefix("pill 0"),
          "\(calmLevels) -> \(levels(young, testNow + 3 * hour))")

    // 1 repo that can't be read: its last jobs and queue stay, marked old; every other repo is fresh.
    let at = testNow + 8 * MIN
    let gap = oneRepoFails(cfg, [testNow + MIN, at])
    func web(_ repo: String) -> Bool { repo == "acme/web-app" }
    check("TC-324 1 failed repo keeps its last jobs and queue, and only that repo is old",
          gap.runningCount == 6 && gap.queuedCount == 243 && gap.jobs.filter { web($0.repo) }.count == 4 && gap.jobs.allSatisfy { $0.old == web($0.repo) } && gap.queues.allSatisfy { $0.old == web($0.repo) },
          "\(gap.runningCount) running, \(gap.queuedCount) queued")
    check("TC-324 the round is stamped fresh only for the repos that were read",
          gap.takenUtc == at && gap.jobs.allSatisfy { $0.readUtc == (web($0.repo) ? testNow : at) } && gap.queues.allSatisfy { $0.readUtc == (web($0.repo) ? testNow : at) })
    let runTimes = ["build", "publish"].map { name in gap.jobs.first { $0.job == name }.map { gap.runTime($0, at) / MIN } ?? -1 }
    check("TC-324 the failed repo's times stop at its last read", runTimes == [12, 103], "\(runTimes)")
    let gapTitle = buildCells(gap, cfg, at)[0], gapLines = cardLines(gap, cfg, at, maxHeight: 2000)
    check("TC-324 1 failed repo does not mark the whole pill or card", gapTitle.value == "6" && gapTitle.code == "CI" && note(gap, at) == "none", "\(gapTitle)")
    let marked = gapLines.filter { $0.detail.hasPrefix("Old CI data · ") || $0.right.hasPrefix("Old CI data · ") }.map { $0.kind == "job" ? $0.title : $0.name }
    check("TC-324 the card marks the rows of the failed repo only", marked.count == 4 && marked.allSatisfy { $0.hasPrefix("web-app") }, marked.joined(separator: ", "))
    var worn = young
    worn.takenUtc = testNow + 3 * hour
    worn.jobs[0].old = true; worn.jobs[0].readUtc = testNow
    worn.queues[0].old = true; worn.queues[0].readUtc = testNow
    worn.machines = buildMachines(worn.jobs, cfg.machines, nil)
    check("TC-324 a failed repo in a fresh round starts no warning", levels(worn, testNow + 3 * hour) == calmLevels, levels(worn, testNow + 3 * hour))

    // No repo can be read: the snapshot keeps the time of the last good read, so it ages; 1 good read ends that.
    let out = sampleFetcher()
    let ocol = Collector(cfg, { _ in out })
    _ = ocol.round(testNow)
    for r in ["web-app", "api", "mobile", "docs"] { out.failPath["/repos/acme/\(r)/actions/runs?status=in_progress&per_page=100"] = 502 }
    let none = ocol.round(testNow + 60e3), none2 = ocol.round(testNow + 200e3)
    let noneTitle = buildCells(none2, cfg, testNow + 200e3)[0]
    check("TC-325 a round that reads no repo is not stamped fresh", none.takenUtc == testNow && !none.onlyOld(cfg, testNow + 60e3) && none2.takenUtc == testNow
          && noneTitle.code == "Old CI data" && none2.runningCount == 6, "\(none2.takenUtc - testNow) ms, \(noneTitle)")
    out.failPath = [:]
    let again = ocol.round(testNow + 230e3)
    check("TC-325 the next good read ends it", again.takenUtc == testNow + 230e3 && again.jobs.allSatisfy { !$0.old } && again.queues.allSatisfy { !$0.old })

    // 2 accounts, 1 signed out after the first round: only its own repos are old; a repo the other one reads is fresh.
    let two = try! Config.parse(#"{"accounts":[{"name":"one","gh_user":"octo-a","repos":["acme/web-app","acme/api"]},{"name":"two","gh_user":"octo-b","repos":["acme/api","acme/mobile"]}]}"#)
    let f1 = sampleFetcher(), f2 = sampleFetcher()
    let tcol = Collector(two, { $0.name == "one" ? f1 : f2 })
    _ = tcol.round(testNow)
    f1.prepareError = "gh is not signed in as octo-a"
    let half = tcol.round(at)
    check("TC-326 1 signed-out account of 2: only the repos no one can read are old", half.runningCount == 6 && half.jobs.allSatisfy { $0.old == web($0.repo) }
          && half.queues.allSatisfy { $0.old == web($0.repo) } && buildCells(half, two, at)[0].value == "6", "\(half.runningCount) running, \(half.firstError)")
    f2.prepareError = "gh is not signed in as octo-b"
    let nobody = buildCells(tcol.round(testNow + 20 * MIN), two, testNow + hour)[0]
    check("TC-326 no account can read GitHub: the pill still shows !", nobody.value == "!" && nobody.level == 2 && nobody.code == "CI", "\(nobody)")

    // Contrast: every text colour reaches 4.5:1 on both card backgrounds.
    func lum(_ c: RGB) -> Double {
        func lin(_ v: Double) -> Double { v <= 0.04045 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4) }
        return 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b)
    }
    for (theme, p) in [("dark", Palette.darkTheme), ("light", Palette.lightTheme)] {
        var worst = Double.infinity
        for c in [p.text, p.sub, p.run, p.queue, p.crit, p.link] {
            for bg in [p.bg1, p.bg2] { worst = min(worst, (max(lum(c), lum(bg)) + 0.05) / (min(lum(c), lum(bg)) + 0.05)) }
        }
        check("\(theme) text contrast at least 4.5:1", worst >= 4.5, String(format: "%.2f:1", worst))
    }
    return (passed, failed)
}
