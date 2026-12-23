# What is proven

Each claim of the README and the [website](https://solarity-ai.github.io/github-actions-monitor-widget/), with its proof. The start command of the README runs the Windows self-test, whose named checks are quoted here. [GitHub Actions](https://github.com/Solarity-AI/github-actions-monitor-widget/actions/workflows/ci.yml) runs the checks of a platform for each pull request that changes its files.

| Claim | Proof | State |
| --- | --- | --- |
| 1 command builds the widget and tests it on a fresh clone | `windows/tests/run.ps1 -SkipScripts`: exit code 0, last line "PASS windows-core (scripts-test.ps1 skipped)" | proven |
| It shows each running job once, grouped by machine, with its step and time | Self-test: "TC-46 each job counted once", "running step and count", "longest-running job first" | proven |
| A machine with no runner online needs attention, unless it runs a job | Self-test: "TC-302 offline host needs attention", "a machine running a job never needs attention, even with 0 runners read" | proven |
| GitHub's own runners show as GitHub cloud, and unknown runners share 1 row | Self-test: "GitHub's runners go to GitHub cloud", "TC-303 unmatched registrations share 1 Unknown machine row" | proven |
| The queue turns amber after 10 minutes and red after 30 | Self-test: "queue 15 min warns", "queue 45 min is critical"; the limits are `QueueWarnMinutes = 10, QueueCritMinutes = 30` in `windows/src/Config.cs` | proven |
| The card opens on a click and closes on the next click or a click outside | Self-test: "TC-210 click toggle: a click opens a closed card, closes it on the same pill, moves it to another pill", "TC-201 outside click: a click on the desktop closes a pinned card" | proven |
| **Show all** has a search, filters, groups and sorting | Self-test: "search: every word must match", "filter by machine", "filter by status", "sort by elapsed, longest first" | proven |
| The chart shows the daily median of the wait and the run time over 15 days | Self-test: "TC-175 daily medians of wait and run", "TC-173 saving prunes a row that turned 15 days old, and the rest reads back the same" | proven |
| An alert shows once and can be snoozed | Self-test: "TC-162 a 69 min wait alerts once at 1 h", "TC-162 the same wait does not alert again", "TC-166 snooze for 1 hour", "TC-166 snooze until tomorrow 08:00" | proven |
| A pill on each taskbar, a compact pill and a wide pill with full names | Self-test: "TC-169 pill on a 2nd horizontal taskbar", "TC-159 compact pill: running total and queue only", "TC-197 wide pill: every machine under its full name" | proven |
| The runs completed and failed in the last 24 hours | Self-test: "TC-293 the idle pill shows every machine, Done 24h and Failed 24h", "TC-300 GitHub's list counts timed_out and startup_failure as failed, not cancelled" | proven |
| Light and dark themes with readable text, sharp at each display scale | Self-test: "light text contrast at least 4.5:1", "pill height at 1.5x"; `windows/app.manifest` asks for `PerMonitorV2` | proven |
| No administrator rights | `windows/app.manifest` asks for `asInvoker`; self-test: "TC-167 the task runs --watchdog every 5 min as the user, never 2 at once" | proven |
| Your token goes only to api.github.com, or the GitHub server you set | `windows/src/GitHub.cs` has 1 place that sends a request, with the address `Api` of `windows/src/Config.cs`; `linux/tests/run.js`: "the token is never on curl's command line". A redirect does not pass it on: Linux and macOS follow none, and on Windows 2 local test servers on 2026-12-22 (.NET Framework 4.8.1) showed that the second one gets no `Authorization` header | proven |
| No server of ours, no telemetry, no analytics | The widget sends requests in 1 file per platform: `windows/src/GitHub.cs`, `github.js` in `linux/gnome-extension` and `macos/Sources/GitHub.swift`. The hourly check, `windows/widget-release-update.ps1` or `widget-release-update.sh`, asks GitHub for releases | proven |
| With no config it watches the repos pushed in the last 30 days | The same 3 programs ask for `/user/repos?sort=pushed` and stop at 30 days, for example `now.AddDays(-30)` in `windows/src/GitHub.cs` | proven |
| All 3 platforms have the pill, the card and the same config file | `linux/tests/run.js` repeats the checks of `windows/src/TestModes.cs` on the same sample answers, and `macos/Sources/Core.swift` reads the same file and keys | proven |
| It starts with Windows | `windows/tests/scripts-test.ps1`: "install: Startup shortcut written to the scratch folder", "install: shortcut points at the exe" | proven |
| Unchanged answers cost no call; it slows down past 900 calls in an hour and pauses under 200 calls left | Self-test: "a 304 costs no call", "a cold repo is not checked every round", "the hourly cap slows down", "under 200 calls left pauses" | proven |
| A broken config file keeps the last good one | Self-test: "TC-39 broken config keeps the last good one and says so" | proven |
| A new version that fails its self-test is replaced by the one before | `windows/tests/scripts-test.ps1`: "TC-152 installer: a failed self-test puts the previous version back and restarts it" | proven |
| The watchdog restarts a stopped or hung widget, but not after Exit | Self-test: "TC-167 not running: start it", "TC-167 stale and not responding: replace it", "TC-167 the user chose Exit: nothing" | proven |
| The hourly check never installs an older release, and on Windows only one with the right checksum | `windows/tests/widget-release-update-test.ps1`: "an older release is never installed", "a wrong checksum installs nothing"; `tools/widget-release-update-test.sh`: "an older release never installs" | proven |
| The Linux script takes GNOME Shell 42 to 49 and refuses other versions | `linux/tests/install-test.sh`: "GNOME 41 is refused", "GNOME newer than metadata is refused" | proven |
| The Mac app builds and passes its self-test | [Run of 2026-12-21](https://github.com/Solarity-AI/github-actions-monitor-widget/actions/runs/50969906071/job/157352536004) on GitHub's macOS 15 machine | proven |
| The names and numbers in the pictures are invented | `windows/bin/CIWidget.exe --render dist/demo` draws them from `Sample` in `windows/src/TestModes.cs` | proven |
| Free to use | [LICENSE](../LICENSE) | proven |

## Not proven yet

| Claim | What is missing | State |
| --- | --- | --- |
| It works on Windows 10 | A recorded run there. The README and the website no longer promise it | not proven |
| It works on a real GNOME desktop, in every version from 42 to 49 | A recorded run in each version with a screen. The checks run in Docker | not proven |
| It works on a physical Mac, from macOS 13 on | A recorded run on a Mac. GitHub's machine builds the app and runs the self-test | not proven |
| It never makes more than 900 calls in an hour | Past 900 it slows down but goes on. The website no longer says "at most" | not proven |
| How long the installation takes | A measured time, so the website no longer names 1 | not proven |
