<p align="center"><a href="https://solarityai.com"><img src="docs/assets/solarity-ai-logo.png" alt="Solarity AI" height="44"></a></p>
<p align="center"><b>by <a href="https://solarityai.com">Solarity AI</a>™</b> · Always Better.</p>

# GitHub Actions Monitor Widget

**Live demo:** https://solarity-ai.github.io/github-actions-monitor-widget/

<!-- solarity-loc:start -->
![~14k lines of code](.github/badges/lines-of-code.svg)
<!-- solarity-loc:end -->

A small pill on the Windows taskbar, the GNOME top bar or the macOS menu bar that shows every GitHub Actions job running
right now across your repos, grouped by the machine it runs on, plus how many runs wait in the queue. Click it for the details
(click it again to close them); click a job to open it on GitHub.

![The pill on a dark taskbar](docs/img/pill-dark-sample-150.png)

![The details card, dark theme](docs/img/card-dark-sample-125.png)

![The GNOME top bar pill](docs/img/gnome-pill-sample-200.png)

![The GNOME card, dark theme](docs/img/gnome-card-dark-sample.png)

- Each machine has 1 row with the number online out of the total, the number busy, queued jobs and the oldest wait in minutes. A machine with 0 online needs attention. Unmatched registrations share 1 **Unknown machine** row. GitHub-hosted jobs stay under **GitHub cloud**.
- **Queue**: runs waiting for a runner, coloured by the oldest wait (amber after 10 min, red after 30 min).
- **Details card** (opens on a click, closes on the next click or a click outside): machine totals, running jobs with the current step and elapsed time, and the queue per repo.
- All 3 platforms have the pill, the card and the same config file. **Windows only** for now:
  Last 15 days, Show all, Alerts, the watchdog, Every taskbar and the Compact pill setting (macOS turns the pill compact
  by itself when the menu bar is full).
- **Last 15 days**: a chart in the details card of the median wait for a runner and run time per day, from the jobs the
  widget saw end (kept 15 days in `history.txt` in the data folder). It shows once a job has ended, and only when the
  card has room after the running jobs.
- **Show all**: every job in a list with search, machine and status filters, grouping and sorting.
- **Alerts**: a Windows notification when a run has queued too long (30 min and 1 h by default) or a run fails, with a
  snooze for 1 hour or until tomorrow morning. Right-click the pill and open **Alerts** to pick the thresholds.
- **Every taskbar**: the pill shows on a 2nd monitor's taskbar too; **Compact pill** shows only the running total and queue.
- **Every count at a glance** (Windows): every pill but the compact one shows each machine in its own cell (an idle one shows 0) and the runs completed and failed in the last 24 h ("Done 24h", "Failed 24h"), a 0 too.
- **Wide pill** (Windows): on the top widget strip with room to spare, the pill also shows full machine names and the oldest queue wait. Both 24-hour counts are kept in memory since the widget started, so they restart at 0 when it restarts.
- **Completed (24 h)** (Windows): a list in the details card of every run that finished in the last 24 hours (passed, failed or cancelled), the newest first; click a row to open the run on GitHub. Like the counts above, it is kept in memory since the widget started.
- Light and dark themes, any display scale, no admin rights. It reads GitHub with the token `gh` already holds, and only
  calls api.github.com, or the GitHub server you set; the hourly release check also reads and downloads public releases from github.com, without a token.

## Start with 1 command

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File windows\tests\run.ps1 -SkipScripts
```

On a fresh clone in Windows 11, this builds the widget with Windows' own C# compiler and runs its self-test. It does not install the widget and needs no GitHub sign-in.

[What is proven](docs/what-is-proven.md) lists each claim with the test that proves it, and what has no proof yet.

## Quick start

Install the GitHub CLI and sign in once (`gh auth login`), download this repo as a zip and unpack it, then in that folder:

| Platform | Install |
| --- | --- |
| Windows 11 | Double-click `Install CI Widget (Windows).cmd` |
| Linux (GNOME) | `sh linux/install.sh` |
| macOS | `./macos/install.sh` |

The pill starts right away (on GNOME, log out and back in once if the script asks) and starts with your computer from then on.

## Install

### Windows 11

1. Install the GitHub CLI and sign in once: `gh auth login`.
2. Download this repo as a zip and unpack it.
3. Double-click `Install CI Widget (Windows).cmd`.

It compiles the widget with the C# compiler built into Windows, runs its self-test, adds it to your Startup folder and starts
it. If the new version fails its self-test, the previous one is put back. A watchdog task ("CI Widget watchdog", every
5 min, no admin) restarts the widget if it stopped or hung, but never after you chose Exit. To remove it, run
`Uninstall CI Widget (Windows).cmd`: your config stays.

Updates: the installer adds an hourly check (the task "CI Widget release update", every hour from 1 hour after the
install; a missed check runs when the PC is back) that installs new releases from
GitHub, checked against their `SHA256SUMS.txt`; it never installs an older version. Its log is
`%LOCALAPPDATA%\Solarity\widget-updates\ci-widget\update.log`. Turn it off in PowerShell with
`powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Solarity\widget-updates\ci-widget\widget-release-update.ps1" -Unregister -Widget "CI Widget"`
(the uninstaller does this too).

`tools/package.ps1` builds the release zip `ci-widget-windows.zip` with a `SHA256SUMS.txt` beside it; compare a downloaded
zip with `(Get-FileHash ci-widget-windows.zip).Hash` before you unpack it.

### Linux (GNOME)

```bash
sh linux/install.sh
```

The script accepts GNOME Shell 42 to 49. Its checks run in Docker; a run on a real GNOME desktop is [not proven yet](docs/what-is-proven.md#not-proven-yet).

It copies the extension `ciwidget@solarity-ai` to `~/.local/share/gnome-shell/extensions` and turns it on. Log out and back
in once if the script asks you to. On GNOME 42–44 (for example Ubuntu 22.04) it converts the extension to GNOME's older
module format with `linux/legacy/convert.js`; on a GNOME newer than 49 it stops with a clear message. It needs `curl` and
`gh` (or a `token_env`), and says so when one is missing. The token goes to `curl` on its standard input, never on its
command line.

Updates: the installer turns on an hourly check (the systemd user timer `solarity-ci-widget-release-update.timer`, or a
crontab line without a systemd user session; each runs at the minute of the install, and a check missed while the PC was
off runs at the next start) that installs a newer release from GitHub by running its `linux/install.sh`; it never installs
an older version. Its log is `~/.local/state/solarity/widget-updates/ci-widget/update.log`. Turn it off with
`sh linux/uninstall.sh`, or keep the widget and run
`sh ~/.local/state/solarity/widget-updates/ci-widget/widget-release-update.sh --unregister --widget "CI Widget"`.
A copy installed before 1.16.0 gets the hourly check after you run its installer once more.

### macOS

```bash
./macos/install.sh
```

The app is built for macOS 13 or later. GitHub's macOS 15 machine builds it and runs its self-test; a run on a physical Mac is [not proven yet](docs/what-is-proven.md#not-proven-yet).

It needs the Command Line Tools (`xcode-select --install`), builds `CI Widget.app` into `~/Applications`, runs its
self-test, starts it and adds a login item (`~/Library/LaunchAgents/ai.solarity.ci-widget.plist`). When the menu bar is too
full for the whole pill (on a notched MacBook, the room right of the notch), the pill keeps only the CI total and the queue
instead of being hidden, and grows back after a screen change or within 30 min. The card always shows every machine.

Updates: the installer turns on an hourly check (the LaunchAgent `ai.solarity.ci-widget.release-update`, at the minute of
the install; a check missed during sleep runs on wake) that installs a newer release from GitHub by running its
`macos/install.sh`; it never installs an older version. Its log is
`~/Library/Application Support/Solarity/widget-updates/ci-widget/update.log`. Turn it off with `./macos/uninstall.sh`,
or keep the widget and run
`sh ~/Library/Application\ Support/Solarity/widget-updates/ci-widget/widget-release-update.sh --unregister --widget "CI Widget"`.
A copy installed before 1.16.0 gets the hourly check after you run its installer once more.

## Choose what it watches

With no config the widget watches every repo `gh`'s active account can reach that was pushed in the last 30 days. To choose, open the
pill's menu (right-click on Windows, click on GNOME and macOS) and pick **Edit config**: it opens `.ci-widget/config.json`
in your home folder (`%USERPROFILE%\.ci-widget\config.json` on Windows), created from an example the first time. All 3
platforms read the same file and keys.

```json
{
  "accounts": [
    { "name": "work", "gh_user": "my-login", "orgs": ["acme"], "repos": ["my-login/side-project"], "runner_orgs": ["acme"] }
  ],
  "machines": [
    { "name": "Build box", "code": "BB", "runners": ["build-box-*"] },
    { "name": "Mac mini", "code": "MM", "runners": ["mac-mini-*"] }
  ],
  "exclude_repos": ["acme/old-thing"],
  "poll_seconds": 30,
  "max_calls_per_hour": 900
}
```

| Key | What it does |
| --- | --- |
| `accounts[].gh_user` | the `gh` account whose token to use; empty = the active one |
| `accounts[].token_env` | or an environment variable that holds a token |
| `accounts[].orgs`, `users`, `repos` | what to watch; archived repos are skipped |
| `accounts[].runner_orgs`, `runner_repos` | where to list runners, so idle and offline machines show too (needs `admin:org` or repo admin) |
| `machines[]` | standalone machine name, optional code and runner patterns (`*` and `?`) when the Machines widget is absent |
| `exclude_repos` | repos to skip |
| `poll_seconds` | how often to look, 10–600 (default 30) |
| `max_calls_per_hour` | the most calls in any 60 minutes per account, 60–4,500 (default 900 of GitHub's 5,000); a lower cap means longer waits on a busy account |
| `queue_warn_minutes`, `queue_crit_minutes` | when the queue turns amber and red (default 10 and 30) |

The widget saves the file's changes on its own: no restart needed. It saves GitHub calls: unchanged
answers are free (ETag), quiet repos are read every 5 min, once half of `max_calls_per_hour` is used it waits longer
where the calls left need it, at the cap it asks for nothing until older calls are 1 hour old, and it
pauses under 200 calls left.

### How a machine gets its name

CI reads the Machines widget’s `~/.local/state/machines-widget/config.json` directly when present.
Its current names and codes win. Former names and host aliases still match older registrations
and existing CI patterns. Its `runnerSources` supplement the first GitHub.com account’s runner lists.

A registration’s host or host label takes priority over a fleet prefix or a configured pattern.
A self-hosted macOS label identifies the host only when the fleet has exactly 1 Mac.
A queued job can also match registrations in its repository or organization by the labels it requires.
If they span multiple machines, the job stays under **Unknown machine**.

The machine rows count individual jobs, including waiting jobs in active workflows. The repository queue
counts workflow runs. CI checks job details for up to 100 queued runs per repository, within its API budget.
The card flags a partial count when job details are incomplete. Runner identifiers stay out of the display.

## Uninstall

Each command removes the widget, its startup entry and its hourly release check; your config in `.ci-widget` stays. Run it from the repo folder.

| Platform | Command |
| --- | --- |
| Windows | Double-click `Uninstall CI Widget (Windows).cmd` |
| Linux | `sh linux/uninstall.sh` |
| macOS | `./macos/uninstall.sh` |

## Troubleshooting

| Problem | What to do |
| --- | --- |
| The pill shows `!` and the card says gh is not signed in | Run `gh auth login` and sign in as the `gh_user` in your config (or the account you want watched). |
| The pill doesn't appear on GNOME | Log out and back in once; then check `gnome-extensions info ciwidget@solarity-ai`. |
| macOS: `token_env` is empty | Apps started at login don't see your shell profile: use `gh`, or `launchctl setenv <NAME> <token>`. |
| macOS: only CI and Q show | The menu bar is full; quit another menu bar app, and the full pill comes back within 30 min. |
| Something else | [Open an issue](https://github.com/Solarity-AI/github-actions-monitor-widget/issues/new) with your OS and what the pill shows. |

## Develop and test

`sh tools/verify.sh` runs every check this machine can run; CI calls it with 1 check per job.

| Check | Command | What it checks |
| --- | --- | --- |
| Windows | `sh tools/verify.sh windows-core` | Build and the self-test |
| Windows | `sh tools/verify.sh windows` | Plus the install and uninstall tests in scratch folders |
| Linux | `sh tools/verify.sh linux` | In Docker on Debian trixie (GNOME 45+) and Ubuntu 22.04 (GNOME 42): the model, collector, curl, config, card height, contrast and render checks, the GNOME 42 module checks and the install, uninstall and release-updater checks, plus PNG renders in `linux/tests/out` |
| macOS | `sh tools/verify.sh macos-core` | In Docker: every Swift file parses, then the model, collector, budget, token, config, card and contrast checks of the Swift core; plus the `macos/build.sh`, install, uninstall and release-updater checks with fake tools |
| macOS | `sh tools/verify.sh macos` | On a Mac: builds the app, runs its `--self-test` and the build checks |
| All | `sh tools/verify.sh privacy` | No tokens or private names in tracked files |

`windows/bin/CIWidget.exe --render <folder>` and `CIWidget --render <folder>` on a Mac write PNG renders of every state;
`--probe` runs 1 live round against GitHub with your config (a network call). See [AGENTS.md](AGENTS.md) for the layout.

## Status

| Platform | Verified |
| --- | --- |
| Windows 11 | Build and self-test pass on a Windows 11 PC, and with the install tests on GitHub's Windows Server 2025 machine; no recorded run on Windows 10 |
| Linux / GNOME | Tested in Docker (GNOME 45+ and 42 module formats, install scripts, renders); not yet seen in a live GNOME session |
| macOS | The shared core is tested on Linux in Docker; GitHub's macOS 15 machine builds the app and passes its self-test ([run of 2026-12-21](https://github.com/Solarity-AI/github-actions-monitor-widget/actions/runs/50969906071/job/157352536004)); not yet seen on a physical Mac |

See [CHANGELOG.md](CHANGELOG.md) for what changed in each release.

## License

Free to download and use, personally or inside your organization, under the [Solarity AI Use License](LICENSE). Selling, redistributing or publishing modified versions needs written permission from Solarity AI LLC.

---
Made by [Solarity AI](https://solarityai.com) · Always Better.
© 2026 Solarity AI LLC. Solarity AI™ and the Solarity AI logo are trademarks of Solarity AI LLC. Free to use under the [Solarity AI Use License](LICENSE); see [TRADEMARKS.md](TRADEMARKS.md).
