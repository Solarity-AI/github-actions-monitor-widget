// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for macOS - the real transport: the token from gh (or an environment variable) and 1 HTTPS GET per call
// with an ETag cache, like GitHubFetcher in windows/src/GitHub.cs. The token stays in memory, is never logged and is
// sent only to the account's API address over https (api.github.com unless the config names a GitHub Enterprise api).
import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

/// Finds a program in PATH and the usual Homebrew and user folders (apps started by launchd get a short PATH).
func findProgram(_ name: String, path: String? = ProcessInfo.processInfo.environment["PATH"], home: String = NSHomeDirectory()) -> String? {
    var dirs = (path ?? "").split(separator: ":").map(String.init)
    dirs += ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "\(home)/.local/bin"]
    for d in dirs where !d.isEmpty {
        let p = (d as NSString).appendingPathComponent(name)
        if FileManager.default.isExecutableFile(atPath: p) { return p }
    }
    return nil
}

/// Runs a program and gives its exit code and stdout; -1 when it can't start or runs past the timeout.
func runProgram(_ exe: String, _ args: [String], timeout: Double = 10) -> (code: Int32, out: String) {
    let p = Process()
    p.executableURL = URL(fileURLWithPath: exe)
    p.arguments = args
    let out = Pipe()
    p.standardOutput = out
    p.standardError = FileHandle.nullDevice
    p.standardInput = FileHandle.nullDevice
    let done = DispatchSemaphore(value: 0)
    p.terminationHandler = { _ in done.signal() }
    do { try p.run() } catch { return (-1, "") }
    let data = Box(Data())
    let read = DispatchSemaphore(value: 0)
    DispatchQueue.global().async {
        data.value = out.fileHandleForReading.readDataToEndOfFile()
        read.signal()
    }
    if done.wait(timeout: .now() + timeout) == .timedOut {
        p.terminate()
        _ = done.wait(timeout: .now() + 2)
        return (-1, "")
    }
    _ = read.wait(timeout: .now() + 2)
    return (p.terminationStatus, String(decoding: data.value, as: UTF8.self))
}

/// A value a callback on another queue fills in; read only after its semaphore signals.
final class Box<T>: @unchecked Sendable {
    var value: T
    init(_ v: T) { value = v }
}

/// Reads the rate-limit headers into a Fetch.
func readRate(_ headers: [AnyHashable: Any], into f: inout Fetch) {
    func header(_ name: String) -> String? {
        for (k, v) in headers { if let ks = k as? String, ks.caseInsensitiveCompare(name) == .orderedSame { return v as? String } }
        return nil
    }
    if let v = header("X-RateLimit-Remaining"), let n = Int(v) { f.remaining = n }
    if let v = header("X-RateLimit-Limit"), let n = Int(v) { f.limit = n }
    if let v = header("X-RateLimit-Reset"), let n = Double(v) { f.resetUtc = n * 1000 }
}

/// Refuses every redirect, so the Authorization header never follows GitHub to another host.
private final class NoRedirects: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

/// 1 account's GitHub client. Blocking: call it from a background queue.
final class URLSessionFetcher: Fetcher {
    let acct: AccountConfig
    private var token: String?
    private var tokenUtc: Double = 0
    private var cache: [String: (etag: String, body: JSON)] = [:]
    private let session: URLSession
    private let lock = NSLock()
    private var task: URLSessionDataTask?
    private var cancelled = false

    init(_ acct: AccountConfig) {
        self.acct = acct
        let c = URLSessionConfiguration.ephemeral
        c.urlCache = nil
        c.requestCachePolicy = .reloadIgnoringLocalCacheData
        c.httpCookieStorage = nil
        c.timeoutIntervalForRequest = 15
        c.timeoutIntervalForResource = 20
        session = URLSession(configuration: c, delegate: NoRedirects(), delegateQueue: nil)
    }

    func prepare() -> String {
        if token != nil && nowMs() - tokenUtc < 30 * 60000 { return "" }
        let r = readToken(acct, env: { ProcessInfo.processInfo.environment[$0] }, gh: { findProgram("gh") }, run: { runProgram($0, $1) })
        guard let t = r.token else { token = nil; return r.why }
        token = t
        tokenUtc = nowMs()
        return ""
    }

    func get(_ path: String) -> Fetch {
        var f = Fetch()
        let urlText = acct.api + path
        guard let url = URL(string: urlText), url.scheme == "https" else { f.error = "the api address must start with https://"; return f }
        var req = URLRequest(url: url)
        req.httpMethod = "GET"
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        req.setValue("2022-11-28", forHTTPHeaderField: "X-GitHub-Api-Version")
        req.setValue("ci-widget", forHTTPHeaderField: "User-Agent")
        if let t = token { req.setValue("Bearer \(t)", forHTTPHeaderField: "Authorization") }
        let cached = cache[urlText]
        if let c = cached { req.setValue(c.etag, forHTTPHeaderField: "If-None-Match") }

        let done = DispatchSemaphore(value: 0)
        let answer = Box<(Data?, URLResponse?, Error?)>((nil, nil, nil))
        let t = session.dataTask(with: req) { d, r, e in
            answer.value = (d, r, e)
            done.signal()
        }
        lock.lock()
        if cancelled { lock.unlock(); f.error = "cancelled"; return f }
        task = t
        lock.unlock()
        t.resume()
        done.wait()
        lock.lock(); task = nil; lock.unlock()
        let (data, response, failure) = answer.value

        guard let http = response as? HTTPURLResponse else {
            f.error = failure.map { ($0 as NSError).localizedDescription } ?? "no answer"
            return f
        }
        f.status = http.statusCode
        readRate(http.allHeaderFields, into: &f)
        if f.status == 304, let c = cached {
            f.body = c.body; f.fromCache = true; f.status = 200
            return f
        }
        if f.status == 200 {
            guard let d = data, let body = JSON.parse(d) else { f.error = "unreadable answer"; return f }   // ok stays false
            f.body = body
            if let etag = http.value(forHTTPHeaderField: "ETag") { cache[urlText] = (etag, body) }
            if cache.count > 4000 { cache.removeAll() }   // repos come and go: never grow without end
        } else {
            if let d = data, let j = JSON.parse(d) { f.error = j.str("message") }
            if f.status == 401 { tokenUtc = 0 }   // read it again from gh next round
        }
        return f
    }

    func cancel() {
        lock.lock()
        cancelled = true
        let t = task
        lock.unlock()
        t?.cancel()
    }
}

// MARK: - Config file

func dataFolder() -> URL {
    if let h = ProcessInfo.processInfo.environment["CIWIDGET_HOME"], !h.isEmpty { return URL(fileURLWithPath: h) }
    return URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent(".ci-widget")
}

func configFile() -> URL { dataFolder().appendingPathComponent("config.json") }

func fleetText() -> String? {
    let file = URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent(".local/state/machines-widget/config.json")
    guard FileManager.default.fileExists(atPath: file.path) else { return nil }
    return (try? String(contentsOf: file, encoding: .utf8)) ?? ""
}

/// Reads config.json, writing the example first when there is none.
func loadConfig(lastGood: Config?, fleet: String? = fleetText()) -> Config {
    let file = configFile()
    if !FileManager.default.fileExists(atPath: file.path) {
        try? FileManager.default.createDirectory(at: dataFolder(), withIntermediateDirectories: true)
        try? Config.example.write(to: file, atomically: true, encoding: .utf8)
    }
    guard let text = try? String(contentsOf: file, encoding: .utf8) else {
        var c = lastGood ?? Config()
        c.error = "config.json could not be read"
        return c
    }
    return Config.fromText(text, lastGood: lastGood, fleet: fleet)
}

/// Saves poll_seconds from the menu into config.json, keeping the rest of the file.
func savePollSeconds(_ sec: Int) -> Bool {
    let file = configFile()
    let text = (try? String(contentsOf: file, encoding: .utf8)) ?? Config.example
    return (try? Config.withPollSeconds(text, sec).write(to: file, atomically: true, encoding: .utf8)) != nil
}

// MARK: - Self-test of this file (no network)

func gitHubSelfTest() -> (passed: Int, failed: Int) {
    var passed = 0, failed = 0
    func check(_ name: String, _ ok: Bool, _ detail: String = "") {
        if ok { passed += 1; print("PASS \(name)") } else { failed += 1; print("FAIL \(name)\(detail.isEmpty ? "" : "  -> \(detail)")") }
    }
    let tmp = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("ciwidget-test-\(ProcessInfo.processInfo.processIdentifier)")
    try? FileManager.default.createDirectory(at: tmp, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: tmp) }

    let gh = tmp.appendingPathComponent("gh")
    try? "#!/bin/sh\necho \"tok-$*\"\n".write(to: gh, atomically: true, encoding: .utf8)
    try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: gh.path)
    check("gh is found in PATH", findProgram("gh", path: "/nonexistent:\(tmp.path)", home: "/nonexistent") == gh.path)
    check("a missing program is not found", findProgram("no-such-program-ci", path: tmp.path, home: "/nonexistent") == nil)
    let r = runProgram(gh.path, ["auth", "token"])
    check("runProgram gives the exit code and output", r.code == 0 && r.out == "tok-auth token\n", "\(r)")
    let slow = tmp.appendingPathComponent("slow")
    try? "#!/bin/sh\nsleep 5\n".write(to: slow, atomically: true, encoding: .utf8)
    try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: slow.path)
    let started = Date()
    check("runProgram stops a program past its timeout", runProgram(slow.path, [], timeout: 0.5).code == -1 && Date().timeIntervalSince(started) < 4)
    check("runProgram reports a program that can't start", runProgram(tmp.appendingPathComponent("none").path, []).code == -1)

    var f = Fetch()
    readRate(["x-ratelimit-remaining": "4321", "X-RateLimit-Limit": "5000", "X-RateLimit-Reset": "1768480800"], into: &f)
    check("rate-limit headers are read in any case", f.remaining == 4321 && f.limit == 5000 && f.resetUtc == 1_768_480_800_000, "\(f)")

    var plain = AccountConfig(); plain.api = "http://api.acme.test"
    let pf = URLSessionFetcher(plain).get("/user")
    check("a non-https api is refused before any call", pf.status == 0 && pf.error.contains("https"), pf.error)
    let cf = URLSessionFetcher(AccountConfig())
    cf.cancel()
    let cr = cf.get("/rate_limit")
    check("a cancelled fetcher makes no call", cr.status == 0 && cr.error == "cancelled", cr.error)
    return (passed, failed)
}

func + (a: (passed: Int, failed: Int), b: (passed: Int, failed: Int)) -> (passed: Int, failed: Int) { (a.passed + b.passed, a.failed + b.failed) }
