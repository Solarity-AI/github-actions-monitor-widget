# CI Widget design

## Brief

- **Who:** a developer or small team that runs GitHub Actions on their own machines (self-hosted runners) and on GitHub's.
- **When:** while working, at a glance, many times a day; and when a pull request "is taking forever".
- **Decision it helps make:** is my CI moving, which machine is busy or stuck, and is the queue growing?
- **Next action:** open the job on GitHub, or go fix the machine whose queue is waiting.
- **Evidence they need:** running jobs per machine with how long each has run and its current step; queued work per repo
  with its oldest wait; whether the data is fresh and the API budget is fine.

Hardest screen: the details card with a dense load (5 machines, 20+ running jobs, a queue of hundreds).
Then: the pill, the "Show all" window, the error states (signed out, rate-limited, offline).

## Direction: "Solarity widget family"

The pill and card follow the existing Solarity taskbar widgets (HW Widget, Machines Widget, AI usage widgets): a dark
or light capsule on the taskbar or the shared widget strip, a card that opens on a click (never on hover) and closes on the next click. A brand that exists keeps its
look; this widget changes the composition only:

- The pill is a **row of machine cells** with the System Stats (HW) pill's size and type: a label in capitals (the
  2-letter code, or the full name on the top strip) over a running-job count and a thin bar, then 1 queue cell. Busy cells
  glow in the run colour; offline cells are a hollow outline with a dimmed code, so state never relies on colour alone.
  Each machine keeps its own cell on the full pill. The card and spoken text use the current fleet names. The bar is the HW pill's: a machine's busy share of its online runners,
  the title's share of all online runners, the queue's oldest wait against its critical limit. Every cell's bar has HW's track colour on the same baseline; where
  there is no measure (GitHub's cloud, offline, no runner data) it is the plain track, never an invented fill.
- **Pill geometry** (the HW pill's, `Render.cs` there): 34 DIP high, 8 DIP side padding, label 8.6 px and value 13 px bold
  in Segoe UI Variable Display (Segoe UI where it is missing), drawn in pixels and anti-aliased as HW draws them, label
  centre at 8.4 DIP, value centre at 19.1, a 2.6-DIP bar at 27, 4 DIP in from each side of its cell. Each cell is as wide
  as its label or value needs, 6 DIP each side (at least HW's 44-DIP cell), 2 DIP between cells, on a radius-7 tile from 3 to 31 DIP.
  Every pill but the Compact one is at least HW's width, 236 DIP (260 px at 110%) plus 2 DIP for the capsule's anti-aliased
  ends, filled with content, not padding: a pill under it first names why data is missing in its title ("CI · signed out"),
  then gets info cells before the queue, until it is full: RUNNERS (online/total, fresh data only, its bar the online
  share), LAST (the newest finished job's age, "12m") and JOBS 24H (jobs finished in the last 24 h, from history.txt);
  each is as wide as its label needs (44-58 DIP). A busy pill is full already and gets none. Only a pill still short (no
  history, no runner data, or loading) has its narrowest cells grown to 1 shared width.
- **Card size (Windows)**: the whole work area of the monitor it opens on, all of its width and height (1536 × 872 px
  on a 1536 × 960 monitor, 2560 × 1352 on 2560 × 1440), so the taskbar and the pill stay visible for the click that
  closes it; the same size for short and long content; recomputed for the monitor and DPI it opens on,
  and kept on screen. Its text, rows and spacing are drawn 1.1× larger than the DPI alone asks for (CardZoom), so the
  full-screen card stays easy to read while still showing more rows than the old 80% card. Spare height goes to the Last 15 days chart;
  what is still left sits at the bottom of a column, and the footer stays at the card's bottom edge.
  From 760 DIP wide (the 14" laptop included) it has **2 columns**: running jobs per machine on the left; Waiting, Recent failures, Completed (24 h), API budget and
  Last 15 days on the right. From 1800 DIP (the 2560 monitor) it has **3 columns** on Windows: Running | Waiting (and
  Recent failures under it when both fit whole) | Recent failures, API budget and Last 15 days, so no row runs 1,000+ DIP from its name to its value. In 2 columns with
  nothing running and 6+ rows in Waiting and Recent failures, the API budget and the chart sit under Running instead.
  Narrower, the same sections stack in 1 column. GNOME and macOS keep their own card sizes.
- The card starts with **1 row per machine** for availability, busy count, queued jobs, and oldest wait in minutes. Zero online is marked “Needs attention”. Unknown registrations stay in 1 row. The pill, card and Show all omit runner identifiers. Each running job takes 2 lines with its elapsed time on the
  right and a thin step-progress bar under it, so the eye scans down the right edge for long runs. Line 1 has the repo's
  accent dot and a status pill (running, long run, stuck?) — a stuck row also gets a faint wash in the Failed colour, and a long or
  stuck row's elapsed time is 13 pt; line 2 ends with chips for the branch, PR number and trigger
  event (push, pull request, schedule, manual). Line 2's text comes first: when it would be cut with "…", the last chips
  give way (the first chip stays).
- The separate queue lists the **run count and oldest wait per repo**. The machine rows count waiting jobs, including those in active runs.
- **Recent failures**: the last 10 failed runs since the widget started (repo · workflow · branch, how long ago), the
  newest first; each row opens its run on GitHub.
- **Completed (24 h)** (Windows): every run that finished in the last 24 hours since the widget started (at most 200 kept,
  in memory), the newest first, each once, in the failure row's style with a result chip in place of the X: passed (Running
  colour), failed (Failed colour), cancelled or any other result (sub text); each row opens its run on GitHub; the heading
  says "40 runs · 28 passed". It is the last list and takes only spare room: under Recent failures when 3 rows fit there,
  else in the column with the most room (Running's, under its idle chips); as many rows as fit, then "+N more completed
  runs". No completed run, or no room for its heading: no section.
- **API budget**: 1 meter line per account, Run colour, Queue colour under 1,000 calls left (the widget slows down),
  Failed colour under 200 (it pauses).
- **Height sharing**: Waiting and Recent failures keep at least 3 rows each when they have data (Completed (24 h) never
  takes their rows or the chart's minimum: it gets what is left); on a short card the chart
  gets lower (214, 176, then 140 DIP) before they go under 3. Job rows come first in 1 column. A section with no
  room for rows keeps its heading with the verdict ("243 runs queued in 2 repos · oldest 1 h 9 min").
- **Planned pause** (under 200 calls left): the pill keeps its last numbers and gets a neutral cell after the title, PAUSED
  over "until 14:32"; the compact pill only speaks it. The card says "Paused until 14:32 to save the API limit" on a neutral
  line, as it does for "Slowed down". The Failed colour and "!" are for a real fault: no account can read GitHub (signed
  out, a refused sign-in).
- **Old data** (no new round 2 minutes after the wait the widget chose, while an account can still read GitHub): every
  cell keeps its last value and colour; only the title cell changes, its label to "Old CI data" over the last running
  number. The card says "Old CI data · 6 jobs" in the Queue colour in the Running heading, which is there with 0 jobs too.
  Waits and run times stop at the last read, so old data starts no warning and no alert. When only 1 repo can't be read,
  its own rows start with "Old CI data" and everything else stays as it is.
- **Compact pill**: only the title cell (running total) and the queue cell; the same tokens, no machine cells.
- **Wide pill** (Windows, top strip): when the strip has room for it (its width less the other pills and 64 DIP they may grow into, with 16 DIP more to turn on), each machine cell shows the full name (14 characters at most; GitHub's cloud is "GitHub") instead of the code, every machine is shown. On every pill but the compact one (owner 2026-12-11: every count at a glance) each machine has its own cell, an idle one showing 0 in the Idle colour (no shared "Idle" cell), and a "Done 24h" cell (runs completed in the last 24 h since the widget started, any result, green; 0 drawn faint; spoken "40 runs completed in the last 24 hours") and a "Failed 24h" cell (runs failed in the last 24 h since the widget started, red; 0 drawn faint) sit before the queue (a quiet pill with Done 24h gets no JOBS 24H cell beside it), and the queue label carries the oldest wait, short ("Queue 1h 9m"); the spoken text keeps the long forms ("GitHub cloud", "oldest 1 h 9 min"). Other taskbars and the Compact pill setting keep their pills.
- **Fill pill** (Windows, top strip version 4): the CI pill sits 1 gap in from the strip's left edge; the room the other pills leave (the strip's host publishes it; `Strip.FillRoom`) caps its width. It shows the richest content that fits (`Painter.FillCells`): the wide pill with whole machine names, then names cut to 24, 18, 14 and 10 characters, then the usual pill (every step but the compact one keeps Done 24h and Failed 24h), then the compact one; a richer step needs 16 DIP to spare. It is drawn at its own width, never stretched to the room (owner, 2026-12-10: every Solarity pill about the HW pill's size). It is never dragged. Under an older strip host the wide pill above applies.
- **Other taskbars**: the same pill on every other monitor's taskbar, 200 DIP left of its right edge (room for the clock),
  drawn at that monitor's DPI; clicking it opens the card on that monitor. It hides with that bar (auto-hide,
  full-screen app) and is never dragged.
- **Alerts** are Windows notifications, worded like the AI usage widgets' ("CI queue: a run has waited 1 h 9 min",
  "CI failed: api · Release"). While snoozed, the card's header has 1 sub-text line "Alerts snoozed until tomorrow 08:00".
- **Last 15 days** (the card, above the footer): 1 chart of the daily median run time (Run colour, a solid line over a
  soft area) and wait for a runner (Queue colour, a solid line), the AI usage widgets' chart style: dotted gridlines at
  25/50/75%, a minutes scale on the left, a day with no jobs breaks the lines, a legend with the latest day's values and
  the job count in the header. Always shown: at least 214 DIP in 2 columns, 176 DIP in 1 column, lower on short cards,
  taller when its column has room to spare.

Runner-up: a timeline (Gantt) card with a bar per job. It lost because 20+ jobs at taskbar-card size give bars too thin to
read, and the start time matters less than "how long so far" and "which step".

## Tokens

Colours are roles in `windows/src/Render.cs` (`Palette`); components never use raw hex outside it.

| Role | Dark | Light |
| --- | --- | --- |
| Background (pill) | #2A2A40 → #18182A | #FFFFFF → #EEF1F8 |
| Card background | #2A2A40 → #18182A | #F6F8FC → #E8ECF4 |
| Panel (a block on the card) / its edge | white 4% / white 7% | #FFFFFF / #0F172A 9% |
| Text / sub text | #F8FAFC / #A5ABC3 | #111827 / #5B6478 |
| Running (busy), and the pill's Done 24h cell | #34D399 | #047857 |
| Queued (waiting; the pill's Queue cell whenever a run waits), and a job running over 1 h | #FBBF24 | #92400E |
| Failed or stuck (> 2× the job's limit, errors) | #F87171 | #B91C1C |
| Offline / unknown | #6B7280 outline | #9CA3AF outline |
| Idle (a machine with no jobs, on the pill) | #C4B5FD | #6D28D9 |
| Link (open on GitHub) | #93C5FD | #1D4ED8 |
| Repo accent dots (8, picked by a hash of the repo name) | #60A5FA #2DD4BF #A3E635 #FB923C #818CF8 #22D3EE #FACC15 #94A3B8 | #2563EB #0D9488 #4D7C0F #C2410C #4F46E5 #0891B2 #A16207 #475569 |

- Hero line: the card opens with 1 verdict in words ("Queue backing up · oldest 1 h 9 min", "CI is moving · 6 jobs on
  3 machines", "All quiet · nothing running or queued", "Can't read GitHub") beside a 32-DIP icon tile in its level's
  colour, with the running and queued chips on the right and "CI now · N repos watched · Updated HH:mm" under it.
- Panels: Machines, Running, Waiting, Recent failures, Completed (24 h), the API meters and Last 15 days sit in their own rounded panel
  (radius 10) that bleeds 12 DIP into the padding, so content width does not change; no divider line between columns.
- Section headers carry a 24-DIP icon tile in their role colour (Segoe Fluent Icons, MDL2 fallback, the old 4-DIP bar
  when neither is installed): Running (Running, play), Waiting (Queued, clock), Recent failures (Failed, warning),
  Completed (24 h) (Running, check),
  Last 15 days (Link, chart); the title is in the text colour. Never pink or magenta in accents.
- Failure rows carry a filled X glyph in the Failed colour instead of a "failed" chip. Progress and API bars are 1 hue,
  lighter at the start; the chart fills both series, rings the latest day's points and draws a dotted "today" guide.
- Chip text keeps 4.5:1 on its own tint over the card and a panel: it moves toward the text colour when the role colour
  alone would not (self-test TC-182).
- Type: pill label 8.6 px bold in capitals, count 13 px bold (Windows, the HW pill's); card hero 17 pt (never cut: past its room it drops its "· detail", then steps down to 12 pt) Segoe UI Variable Display Semibold, section heads
  12 pt Segoe UI Variable Text Semibold (Segoe UI Semibold where Variable is missing), rows 11 pt Segoe UI Semibold,
  sub text and chips 11 pt, elapsed times 11 pt Segoe UI Bold (tabular digits). No card text under 11 pt (TC-183).
- Spacing: 4-DIP grid; card padding 24 at the sides and 16 at top and bottom, row gap 6, section gap 12, column gap 40.
- Radius tiers: pill = full capsule, card 12, panels 10, cells 7, progress bar 2.
- Elevation: the card has a soft shadow (the family's); nothing else casts one.
- Motion: none; the card opens at once on a click (drawn ahead from the last snapshot); hover only lights the pill.

## Do and don't

- Do say what each number is ("12 running", "579 queued · oldest 8 min"), with units.
- Do show the data's age when it is older than 2 refreshes, and say why (signed out, rate-limited, offline).
- Don't add keyboard shortcuts.
- Don't use purple-to-blue gradients, emoji icons or "supercharge"-style copy.
- Don't put real repo, runner or machine names in screenshots: renders use the invented sample data.

## Taste

- Owner: machines must be very easy to tell apart (1 block each); the card opens and closes on a
  click only (owner, 2026-12-06), in under 1 s, so it is drawn ahead from the last snapshot; no keyboard shortcuts.
