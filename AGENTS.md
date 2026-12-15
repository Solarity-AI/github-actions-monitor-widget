# GitHub Actions Monitor Widget, by Solarity AI
Built and maintained by Solarity AI LLC (https://solarityai.com). © 2026 Solarity AI LLC. Free to use under the Solarity AI Use License (LICENSE).

# Rules for AI agents

Verify: `sh tools/verify.sh` (every check this machine can run; CI calls it with 1 check per job).

CI Widget: a small pill that shows every running and queued GitHub Actions job across your repos, grouped by the
machine it runs on, with a card of the details: on the Windows taskbar (`windows/`, plus a "Show all" list, alerts, the
watchdog and the 15-day chart), the GNOME top bar (`linux/`) and the macOS menu bar (`macos/`). All 3 read the same
`config.json` and make the same GitHub calls. Built from source on the user's machine; no admin rights. Its only network calls go to api.github.com, with the token `gh` already holds; the hourly release check
(`windows/widget-release-update.ps1` on Windows, `widget-release-update.sh` on Linux and macOS) also reads and downloads
public releases from github.com, without a token.

## Commands

- `sh tools/verify.sh windows-core`: build with `windows/build.ps1`, then the self-test: the fast loop for `windows/src`.
- `sh tools/verify.sh windows`: the same, then `windows/tests/scripts-test.ps1` (scratch folders only, never the real
  Startup folder or config). Run it for a change to the installers or `windows/*.cmd`/`*.ps1`.
- `sh tools/verify.sh privacy`: `tools/privacy-check.sh`, no tokens, user folders or private names in tracked files.
- `sh tools/verify.sh linux`: `linux/tests/run-docker.sh`, the GNOME tests in Docker (Debian trixie and Ubuntu 22.04, the
  whole repo mounted at `/repo`), then `linux/tests/install-test.sh` there (it also runs `tools/widget-release-update-test.sh`);
  renders in `linux/tests/out`. `sh tools/verify.sh macos-core`: `macos/tests/run-docker.sh` (parses every Swift file, then the
  core's self-test in swift:6.0) and `macos/tests/build-test.sh`. `sh tools/verify.sh macos`: build and `--self-test` on a Mac.
- Timing on Windows: `privacy` ~1 s; `windows-core` 20-45 s (build ~7 s, self-test ~12 s, longer on a busy PC);
  `windows` 66-84 s on a CI runner and up to ~6 min on a busy PC. Give `windows` and the no-argument run a 10 min
  timeout or run them in the background: a 2 min command timeout stops them half way.
- Output: each check prints only its failing lines, its `<n> passed, <n> failed` count and `PASS <check>` or
  `FAIL <check>`, and the last line `verify: PASS privacy, PASS windows, ...` lists every result; the exit code is
  non-zero on any failure. The full self-test report is the file the output names.
- With no argument, checks this machine can't run print `SKIP` (no Docker, not a Mac, not Windows). A check named on the
  command line fails instead (`FAIL linux` without Docker), so CI never passes a check it could not run.
- After a build: `windows/bin/CIWidget.exe --selftest <report.txt>`, `--render <dir>` (PNG renders of every state) and
  `--probe <out.json>` (1 live round against GitHub with the real config: a network call, run it only when asked). Always
  pass the file or folder: without it the exe starts the real widget.

## Layout

- `windows/src/GitHub.cs`: the API client (ETag cache, rate-limit budget); `Model.cs` turns runs and jobs into machines;
  `Config.cs` reads `%USERPROFILE%\.ci-widget\config.json` (`CIWIDGET_HOME` overrides the folder).
- `windows/src/Render.cs` draws the pill and the card; `AllView.cs` is the Show all window; `App.cs` the widget and modes;
  `Install.cs` the install and uninstall steps; `TestModes.cs` the self-test, the fake data and `--render`.
- `windows/src/Alerts.cs`: queue and failed-run notifications (toast through PowerShell's app id, `alerts.txt` remembers
  what was sent); `Watchdog.cs`: the "CI Widget watchdog" scheduled task (`--watchdog`) and its restart rules.
- `windows/src/History.cs`: `history.txt` (finished jobs' wait and run time, 15 days, saved every 5 min and on Exit) and
  the daily medians for the card's "Last 15 days" chart.
- `windows/src/Native.cs`: Win32 calls and `LayeredForm` (the per-pixel-alpha window under the pill and the card);
  `ZOrder.cs`: which windows cover the pill, full-screen detection and dragging; `DarkMenu.cs`: the dark right-click
  menu; `WidgetStrip.cs`: the shared top strip (see Rules).
- `site/`: the GitHub Pages site (static HTML); its images are `--render` output (`site/images/`), never hand-made.
- `tools/package.ps1 [-Version x.y.z]`: the release zip, `SHA256SUMS.txt` and release notes in `dist/` (git-ignored).
- Root `Install CI Widget (Windows).cmd` and `Uninstall CI Widget (Windows).cmd`: tested by `windows/tests/scripts-test.ps1`.
  The installer exits 0 only on success and then runs `windows/widget-release-update.ps1 -Register` (the task "CI Widget
  release update", every hour from 1 hour after the install, installs a newer release); the uninstaller runs `-Unregister`. The updater is the same file
  in every Solarity widget repo (do not change it here alone; `.claude/settings.json` denies edits to it and to
  `WidgetStrip.cs`); `windows/tests/widget-release-update-test.ps1` tests it.
- `widget-release-update.sh` (repo root): the hourly release check on Linux (systemd user timer, else a crontab line) and
  macOS (LaunchAgent). `linux/install.sh` and `macos/install.sh` run `--register` as their last step (a failure only
  warns); the uninstallers run `--unregister`, through the copy in its state folder when the repo copy is gone. It is the
  same file in every Solarity widget repo (do not change it here alone); `tools/widget-release-update-test.sh` tests it
  (no network, no schedule change), run by `linux/tests/install-test.sh` and `macos/tests/build-test.sh` (TC-205).
  Installer tests set `SOLARITY_WIDGET_UPDATE_NO_TASK=1` and `SOLARITY_WIDGET_UPDATE_HOME=<temp>`.
- `linux/gnome-extension/ciwidget@solarity-ai/`: `model.js` (config, machines, pill cells, card lines; a port of Config.cs
  and Model.cs), `github.js` (curl with the token on stdin, ETag cache, budget, collector), `render.js` (cairo),
  `extension.js`. `linux/legacy/convert.js` makes the GNOME 42-44 copy; `linux/tests/run.js` mirrors TestModes.cs.
- `macos/Sources/`: `Core.swift` (Foundation only: the same model, collector and self-test), `GitHub.swift` (URLSession,
  gh, config file), `App.swift` (AppKit pill, card and menu), `main.swift` (`--self-test`, `--render`, `--probe`).
- A change to the model, the GitHub calls or the config keys goes into all 3: `windows/src`, `model.js`/`github.js` and
  `Core.swift`, with the matching tests.

## Tests and changelog

- Self-test checks live in `windows/src/TestModes.cs` (`c.That(ok, "TC-<n> what")`, `c.Eq(want, got, "TC-<n> what")`); give a
  new check the next TC number after the highest one in the whole repo (`git grep -ohE 'TC-[0-9]+' | sort -t- -k2 -n | tail -1`):
  `scripts-test.ps1`, `linux/tests/run.js`, `Core.swift` and `macos/tests/build-test.sh` use the same numbers, and the
  same check on all 3 platforms keeps 1 number. Installer and script checks live in `windows/tests/scripts-test.ps1`,
  `linux/tests/install-test.sh` and `macos/tests/build-test.sh` (the release check: TC-205 to TC-208 on all 3).
- Releases: the `release` project skill (`.claude/skills/release/SKILL.md`).
- Every user-visible change adds a line under `## Unreleased` in `CHANGELOG.md` (plain words, 1 line per change).

## Rules

- `windows/src/WidgetStrip.cs` is the shared top strip, the same file in every Solarity taskbar widget repo: change all copies
  together, or not at all.
- Read `DESIGN.md` before any visual change, and check the renders after it.
- C# 5 only (the in-box csc v4): no `$""`, no `?.`, no `nameof`.
- Line endings come from `.gitattributes`: `.cs`, `.ps1` and `.cmd` are CRLF; `.sh`, `.js` and `.swift` are LF. Keep them.
- Never put real machine, runner, org or repo names in the repo: examples use the invented org `acme`.
- Tokens are read at run time from `gh` or an environment variable, never stored, logged or sent anywhere but api.github.com.
- Do not run the root installers, `linux/install.sh` or `macos/install.sh`: they install into the user's session. Their
  tests (`linux/tests/install-test.sh`, `macos/tests/build-test.sh`) use fake tools and a temporary home.
- Never run `CIWidget.exe --install`, `--uninstall` or `--watchdog` outside a test: they change the Startup folder and
  Task Scheduler. Tests pass `--startup <scratch>` and `--schtasks <stub>`; a scratch run without `--schtasks` never
  registers a task. Never show a real notification in a test: alerts go through `IToast`. `.claude/settings.json` denies
  these commands, the bare exe and the install and uninstall scripts.
- No keyboard shortcuts and no new dependencies.
- Data pages: a page whose list or table can grow past about 20 items ships with every data operation that fits its data: search, filters, sorting, grouping, paging or "show more", a count ("12 of 340"), bulk actions and filter state kept in the address; check this whenever such a page is built or changed.

## Shipping

- 1 issue per piece of work, then a branch `feat/<issue>-<slug>` or `fix/<issue>-<slug>`.
- Commit subjects `feat: … (#<issue>)` or `fix: … (#<issue>)`; the pull request body says `Fixes #<issue>`.
- Squash merge once CI is green.

## Work tracking

Every piece of this repo's work is a GitHub issue in this repo, and every issue lives in exactly 1 of its 2 projects; no other repo's work goes there.

- **[GitHub� Actions� Monitor� Widget · Product](https://github.com/orgs/Solarity-AI/projects/136)**: Epic → Feature → User Story → Task or Bug. **[GitHub� Actions� Monitor� Widget · Testing](https://github.com/orgs/Solarity-AI/projects/137)**: Test Plan → Test Suite → Test Case, and Test Plan → Test Run → Test Execution. Each project's README explains its fields and views.
- Type is the org issue type, and every title starts with it ("Bug - Login fails"; a job on Chariot adds it within 15 min). Priority, Severity, Effort, Start date and Target date are org issue fields; Status, Area, Worked by, Hours and Week are project fields.
- Code: `node ~/.local/bin/ai-ship.mjs` files the issue, branch and PR. Work outside the repo for this product (servers, cloud, configs) is still filed here as an issue and closed with what was done.
- Set Priority (Urgent, High, Medium, Low, Later) and a parent on every new issue; an issue with neither lands in the 📥 Inbox view.
