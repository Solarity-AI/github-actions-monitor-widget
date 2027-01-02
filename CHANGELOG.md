# Changelog

## Unreleased

## 1.19.0 (2027-01-01)

- Windows: memory no longer grows all day — the widget skips caching 24-hour and finished-run answers, drops a run's cached job lists once it leaves, and expires unused cache entries after 1 hour.

## 1.18.0 (2026-12-30)

- Windows: the widget writes 1 line per read to `calls.log` in its settings folder: how many GitHub calls the read cost, how many it made in the last 60 minutes and the cap. Only counts, never a name or a token.

## 1.17.0 (2026-12-29)

- All platforms: when the data is only old, the widget keeps every number and colour as it was and marks only the running cell, and the card's Running heading, with "Old CI data". Waits and run times stop at the last read, so old data starts no "job may be stuck", no "Queue backing up" and no alert. "!" stays for the case that no account can read GitHub.
- All platforms: when 1 repo can't be read, only its own jobs and queue are marked "Old CI data"; a round that could read no repo no longer counts as fresh.

## 1.16.4 (2026-12-26)

- README and website: 1 command builds the widget and runs its self-test without installing it, and a new page lists what is proven. Windows 10 is no longer promised, because no run on it is recorded.
- All platforms: a machine that is running jobs no longer shows a red "Needs attention" when no runner list could be read.
- All platforms: a planned pause to save the GitHub API limit now shows the last numbers with a neutral "Paused until HH:mm" instead of a red "old data". Red stays for a real fault: no answer 2 minutes after the planned wait, or a refused sign-in.
- All platforms: `max_calls_per_hour` now holds. The widget never uses more calls than this in 60 minutes: near the cap it waits longer between 2 reads, by the calls left and what a read costs. Under the cap it is as fast as before, and unchanged answers stay free.

## 1.16.3 (2026-12-16)

- All platforms: jobs with no runner assigned yet (queued or just starting) now count under "Waiting for a runner" instead of "Unknown machine", GitHub-hosted labels classify as "GitHub cloud" even before a runner name arrives, and repo-scoped runners on watched repositories are discovered automatically so their jobs match the right host.

## 1.16.2 (2026-12-14)

- CI now uses the Machines widget’s current names and shows availability, busy runners, queued jobs and the oldest wait per machine. Unmatched registrations share 1 Unknown machine row. Runner names stay out of the widget and its details.

## 1.16.1 (2026-12-13)

- Windows: "Done 24h" and "Failed 24h" again start from GitHub's own list of runs completed in the last 24 hours, as 1.15.0 intended; 1.16.0 lost that step, so after a restart they counted only runs seen ending since then.

- Windows: runs that timed out or could not start now count in "Failed 24h", as they already did in the card's failure list.

## 1.16.0 (2026-12-12)

- Linux and macOS: the installer now turns on an hourly release check that installs a newer release by itself, as on Windows; a copy installed before 1.16.0 gets it after its installer runs once more.

## 1.15.0 (2026-12-12)

- Windows: "Done 24h" and "Failed 24h" are now a true rolling 24 hours: the widget reads GitHub's list of runs completed in the last 24 h every 30 min, so a restart, a PC that was off or a very short run no longer drops runs from the count.

## 1.14.0 (2026-12-12)

- Windows: the pill's first cell now reads "Running CI" instead of "CI", so its number is clearly the jobs running now (the compact pill keeps "CI").

## 1.13.0 (2026-12-11)

- Windows: the widget now checks GitHub for a newer release every hour (was once a day at 00:00) and installs it; an installed widget switches to the hourly check when it installs this release.

## 1.12.0 (2026-12-11)

- Windows: every count at a glance on the pill (all but the compact one): each machine has its own cell, an idle one showing 0 (no shared "Idle" cell), and "Done 24h" and "Failed 24h" always show, a 0 too, on the usual pill as well as the wide one.

## 1.11.0 (2026-12-11)

- Windows: the pill's cells each have their own colour: Done 24h is green, the Queue is yellow whenever a run waits (it no longer turns red on a long wait), Failed 24h stays red, and the Idle cell is violet instead of grey.

## 1.10.0 (2026-12-11)

- Windows: the wide pill shows a "Done 24h" cell beside "Failed 24h" with every run that finished in the last 24 hours, and the card has a new "Completed (24 h)" list of those runs, newest first, each marked passed, failed or cancelled; click one to open it on GitHub. Both are kept since the widget started.

## 1.9.0 (2026-12-10)

- Windows: the pill is wider and easier to read: it is never narrower than the System Stats pill (236 DIP, 260 px at 110%), each cell is at least that pill's 44 DIP cell, and a quiet or signed-out pill fills that width with useful cells instead of empty space: why data is missing ("CI · signed out"), runners online, the last job's age and the jobs finished in the last 24 hours. The Compact pill setting keeps its own width.

## 1.8.0 (2026-12-10)

- Windows: the pill now has the System Stats pill's size and type (34 DIP high, 8.6 px labels in capitals, 13 px counts, 8 DIP padding) with a thin bar under each count (runner use, queue wait), and on the top strip it is drawn at its own width instead of stretching across the free space.
- Windows: machines with no jobs share 1 "Idle" cell with their count instead of a "0" cell each, the "Failed 24h" cell shows only when a run failed, and the wide pill's labels are shorter ("GitHub", "Queue 1h 9m"); the names, the long forms and the "none failed" note stay in the pill's spoken text.

## 1.7.0 (2026-12-08)

- All platforms: without a machines rule, a runner's machine is now the first word of its name, so runners named `<machine>-<kind>-<n>` show as 1 machine instead of 1 per kind; Windows default names such as `DESKTOP-AB12CD` stay whole.
- Windows: when GitHub can't be read, the pill's "!" says why (signed out, rate limit or offline), the card's failed account row says what to do next instead of drawing an empty bar, Refresh now shows "…" until GitHub answers, and an empty Show all list says why and clears its filters on double-click.
- Windows: on the 2560 monitor the card has 3 columns (Running, Waiting, then failures, API budget and the chart), so values sit next to their names; with nothing running on the laptop and long lists, the chart moves under Running.
- Windows: maybe-stuck jobs stand out with a tinted row, long and stuck jobs show a larger time, the card's verdict is larger and never cut, and the pill's codes and counts are 1 pt larger.

## 1.6.0 (2026-12-07)

- Windows: the hover card now fills the whole screen above the taskbar (was 80% × 80%), with 10% larger text and spacing, so it shows more jobs, queue and failure rows and reads more easily.
- All platforms: the right-click menu has a "by Solarity AI · solarityai.com" item that opens solarityai.com, and the Windows exe and Mac app now carry the publisher and copyright in their file details.
- Windows: config.json, settings.ini and alerts.txt are now written to a temporary file and then swapped in, so a crash or power loss mid-save never leaves half a file.
- All platforms: when gh is signed out and no gh_user is set, the card now says "gh is not signed in: run gh auth login".
- Website and README: the card and pill screenshots are fresh `--render` output, so they show the current card.
- Windows: when the uninstaller cannot be started from the menu, the message now names the file to double-click instead.
- All platforms: when no account can read GitHub, the card now says "Last try" with its time instead of "0 repos watched".
- Windows: config numbers such as poll_seconds 45.7, " 45 " or 1e20 are now read as on Linux and macOS (rounded and clamped) instead of falling back to the default.
- All platforms: "Refresh every" now replaces a poll_seconds written as text, null, true/false or 1e2 instead of adding a second key.
- Windows: machines with the same job count now sort in the same order as on Linux and macOS.
- Linux: a machine code cut to 3 characters keeps an accent or a joined emoji whole, as on Windows and macOS.

## 1.5.0 (2026-12-07)

- Windows: an update no longer fails with "it is still in use" on a busy PC: the installer keeps stopping the old widget and retries the swap for up to 30 seconds.
- Windows: the details card opens only when you click the pill and closes when you click it again (or click anywhere outside); pointing at the pill no longer opens it.

## 1.4.0 (2026-12-05)

- Windows: the installer turns on a daily release check: every day at 00:00 (or at the next sign-in or wake) the task "CI Widget release update" installs a newer GitHub release, after checking it against SHA256SUMS.txt. It never installs an older version. The uninstaller turns it off.
- Windows: the installer exits with code 0 only when the widget is installed and running, also when it ran through Task Scheduler from an app's terminal.
- Windows: on the top strip the CI pill now sits at the left edge and stretches to fill all the space the other pills leave, with whole machine names when they fit; it follows the others as they come, go or change size (the strip is now version 4).
- Windows: a pinned hover card now closes when you click anywhere outside the pills and the card, as the Machines widget's does.
- Windows: on the top strip, when there is room to spare, the pill grows into a wide pill: every machine under its full name (no 8-machine limit), a "Failed 24 h" cell and the oldest wait in the queue cell; it goes back to the usual pill when the room is gone, and other taskbars keep the usual pill.
- Windows: a red pill cell is tinted brick instead of a thin red that read pink.
- Windows: a screenshot also no longer hides the top strip, which took every pill on it away for 1–2 s (the strip is now version 3).
- Windows: taking a screenshot (Win+Shift+S or Print Screen) no longer hides the pill for 1–2 s: the Snipping Tool overlay is no longer mistaken for a full-screen app.
- Windows: the hover card is exactly 80% of the screen wide and 80% tall, measured on the whole monitor (was 80% of the work area wide and as tall as its content, up to 90%); the spare height makes the Last 15 days chart taller.
- Windows: on the top strip the strip's host now places every widget's pill in 1 fixed order, so pills no longer hop left and right or overlap when another window or pill changes; dragging a pill there changes the order.
- Windows: the hover card is 80% of the screen wide (was half, with a 600 DIP minimum), so job, failure and API lines show in full instead of being cut with "…".
- Windows: a job's details line (job, branch or PR, step) comes before its chips: the last chips give way when the line would be cut.

## 1.3.0 (2026-11-28)

- Windows: the hover card opens with a 1-line verdict, puts each machine and section in its own panel with icon tiles, and keeps every text at 11 pt or more with 4.5:1 contrast in both themes.

## 1.2.0 (2026-11-28)

- Windows: the hover card is half the screen wide (at least 600 DIP, up to 90% of the screen high) and fits the monitor it opens on.
- Windows: from 760 DIP wide (the laptop too) the card has 2 columns: running jobs per machine on the left; queue, failures, API budget and the 15-day chart on the right.
- Windows: each job shows its branch, PR number and trigger event (push, pull request, schedule, manual).
- Windows: a new Recent failures list shows the last 10 failed runs since the widget started; click one to open it on GitHub.
- Windows: the API budget is a coloured meter per account: amber when the widget slows down, red when it pauses.
- Windows: the Last 15 days chart is always shown, and larger.
- Windows: bigger text, coloured section headers, a status pill per job and a colour dot per repo.
- The failed colour is now red instead of pink on Windows, GNOME and macOS (#F87171 dark, #B91C1C light).

## 1.1.0 (2026-11-28)

GNOME and macOS versions.

- A GNOME Shell top bar version (GNOME 42–49): the same pill, card, config file and GitHub calls as Windows; install with `sh linux/install.sh`, remove with `sh linux/uninstall.sh` (your config stays).
- A macOS menu bar version (macOS 13 or later): the same pill and card; when the menu bar is full the pill keeps only the CI total and the queue. Install with `./macos/install.sh`, remove with `./macos/uninstall.sh`. Not yet run on a real Mac.
- The GNOME and macOS menus have Refresh now, Refresh every (saved as poll_seconds), Edit config, Open data folder and About. Alerts, Show all, the 15-day chart, the watchdog and every-taskbar stay Windows only for now.
- `sh tools/verify.sh` also runs the GNOME tests (`linux`) and the macOS core tests (`macos-core`) in Docker, and the Mac build (`macos`) on a Mac.

Fixes from a manual QA pass (#152).

- Installing from a terminal inside an app (like the Claude desktop app) ends in about 1 min instead of waiting 10 min and warning.
- Every machine cell has its own code: a derived code that is taken gets another letter; codes set in the config never change.
- The queue cell shows "…" while reading and "–" without fresh data, instead of 0.
- The README names the right license: the Solarity AI Use License, not MIT.
- The right-click menu has a Refresh every setting (10 seconds to 10 minutes), saved as poll_seconds in your config.
- The right-click menu has About (shows the version), Open data folder (config, settings and error log) and Uninstall.
- The repo has a Dependabot config, a bug report form, a pull request template and release notes groups.

Alerts, a watchdog, every taskbar, a compact pill and release packaging.

- Windows notifications when a run has queued 30 min or 1 h (pick 15 min, 30 min, 1 h or 2 h in the Alerts menu) and when a run fails; 4 or more failed runs at once are 1 notification.
- Snooze alerts for 1 hour or until tomorrow morning from the right-click menu; the hover card says until when, and held alerts show when the snooze ends. "Send a test alert" checks that Windows shows them.
- A watchdog task (every 5 min, as you, no admin) restarts the widget when it stopped or hung; it leaves it off after Exit or with Start with Windows off. The uninstaller removes it.
- The pill shows on every taskbar (a 2nd monitor's too), with its own hover card there; turn it off with "Show on every taskbar".
- "Compact pill" in the menu shows only the running total and the queue.
- The installer warns instead of failing when the watchdog task cannot be created, pauses the watchdog while it swaps the exe, and still puts the previous version back when the new one fails its self-test.
- Releases come as a zip with SHA256SUMS.txt, built by `tools/package.ps1`.

Trend chart and website.

- The hover card has a "Last 15 days" chart: the median wait for a runner and run time per day of the jobs the widget saw end, kept in history.txt for 15 days. It gives way to running jobs when the card is full.
- The project has a website in `site/`, with renders of the pill and the card.

## 1.0.1 (2026-11-27)

Fixes from a deep QA pass (#97).

- GitHub read failures (a refused token, a server error, a broken reply) show as an error instead of "nothing running"; a rate limit shows as a pause.
- One refused call no longer drops the token for the rest of the round; a hung `gh auth token` times out after 10 s.
- A repo seen by 2 accounts is counted once; runs, jobs and runners past the first 100 are read.
- A config saved mid-edit keeps the last good config and says so.
- Show all keeps the selected row and scroll position when it refreshes.
- The hover card keeps its height limit, and idle machines that don't fit end with "+N".
- Large counts show as "1.2k" in full; queue thresholds stay in order; machine codes never split an emoji.
- Start with Windows says when it could not change the Startup folder.
- The uninstaller finds a widget built inside its own folder.

## 1.0.0 (2026-11-27)

First release, Windows 10 and 11.

- Taskbar pill: running jobs per machine, the total, and the queue coloured by the oldest wait.
- Hover card: busy machines with each job's step and elapsed time, the queue per repo; click a row to open it on GitHub.
- Show all window: search, machine and status filters, grouping and sorting.
- Config in `%USERPROFILE%\.ci-widget\config.json`, reloaded on save; several GitHub accounts through `gh` or a token variable.
- Stays inside GitHub's rate limit: ETag cache, quiet repos read less often, a per-account call budget.
- Installer and uninstaller with no admin rights and a self-test gate.
