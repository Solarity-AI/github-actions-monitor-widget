// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for Windows - colours, the pill and the hover card, drawn into 32-bit bitmaps with per-pixel alpha.
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Text;

namespace CiWidget
{
    public sealed class Palette
    {
        public bool Dark;
        public Color Bg1, Bg2, Text, SubText, Faint, Track, Sep, Run, Queue, Crit, Off, Link, Shadow, Edge, CellBg, Idle;
        // The hover card only (the pill keeps Bg1/Bg2): its surface, the raised panels on it and their hairline edge.
        public Color CardBg1, CardBg2, Panel, PanelEdge;
        public Color[] Accents;   // per-repo dots: blues, greens, oranges and slate, never pink or magenta

        public static Palette For(bool dark)
        {
            Palette p = new Palette();
            p.Dark = dark;
            if (dark)
            {
                p.Bg1 = Hex("#2A2A40"); p.Bg2 = Hex("#18182A");
                p.Text = Hex("#F8FAFC"); p.SubText = Hex("#A5ABC3"); p.Faint = Hex("#7C829C");
                p.Track = Color.FromArgb(40, 255, 255, 255); p.Sep = Color.FromArgb(30, 255, 255, 255);
                p.Run = Hex("#34D399"); p.Queue = Hex("#FBBF24"); p.Idle = Hex("#C4B5FD"); p.Crit = Hex("#F87171"); p.Off = Hex("#6B7280"); p.Link = Hex("#93C5FD");
                p.Shadow = Color.Black; p.Edge = Color.FromArgb(70, 0, 0, 0); p.CellBg = Color.FromArgb(22, 255, 255, 255);
                p.Accents = Hexes("#60A5FA", "#2DD4BF", "#A3E635", "#FB923C", "#818CF8", "#22D3EE", "#FACC15", "#94A3B8");
                p.CardBg1 = p.Bg1; p.CardBg2 = p.Bg2;
                p.Panel = Color.FromArgb(10, 255, 255, 255); p.PanelEdge = Color.FromArgb(18, 255, 255, 255);
            }
            else
            {
                p.Bg1 = Hex("#FFFFFF"); p.Bg2 = Hex("#EEF1F8");
                p.Text = Hex("#111827"); p.SubText = Hex("#5B6478"); p.Faint = Hex("#6B7280");
                p.Track = Color.FromArgb(46, 17, 24, 39); p.Sep = Color.FromArgb(30, 17, 24, 39);
                p.Run = Hex("#047857"); p.Queue = Hex("#92400E"); p.Idle = Hex("#6D28D9"); p.Crit = Hex("#B91C1C"); p.Off = Hex("#6B7280"); p.Link = Hex("#1D4ED8");
                p.Shadow = Hex("#1E293B"); p.Edge = Color.FromArgb(34, 15, 23, 42); p.CellBg = Color.FromArgb(16, 17, 24, 39);
                p.Accents = Hexes("#2563EB", "#0D9488", "#4D7C0F", "#C2410C", "#4F46E5", "#0891B2", "#A16207", "#475569");
                // Light is its own mapping: a cool grey card with white panels on it, so the panels read as raised.
                p.CardBg1 = Hex("#F6F8FC"); p.CardBg2 = Hex("#E8ECF4");
                p.Panel = Hex("#FFFFFF"); p.PanelEdge = Color.FromArgb(22, 15, 23, 42);
            }
            return p;
        }

        public static Color Hex(string h)
        {
            h = h.TrimStart('#');
            return Color.FromArgb(int.Parse(h.Substring(0, 2), NumberStyles.HexNumber),
                                  int.Parse(h.Substring(2, 2), NumberStyles.HexNumber),
                                  int.Parse(h.Substring(4, 2), NumberStyles.HexNumber));
        }

        public Color Level(int level) { return level >= 2 ? Crit : level == 1 ? Queue : Text; }

        // The colour a tinted fill (chip, icon tile, banner) is made from. A thin red over the card's cool grey reads
        // rose, so the Failed tints start from a warmer red; the red text and glyph on them stay the Failed colour.
        static readonly Color CritDark = Hex("#F87171"), CritLight = Hex("#B91C1C"), CritTintDark = Hex("#F89071"), CritTintLight = Hex("#B9411C");
        public static Color TintSource(Color c)
        {
            if (c.ToArgb() == CritDark.ToArgb()) return CritTintDark;
            if (c.ToArgb() == CritLight.ToArgb()) return CritTintLight;
            return c;
        }

        static Color[] Hexes(params string[] h) { Color[] c = new Color[h.Length]; for (int i = 0; i < h.Length; i++) c[i] = Hex(h[i]); return c; }

        // A repo's accent dot: always the same colour for the same repo.
        public Color Accent(string repo) { return Accents[Painter.AccentIndex(repo, Accents.Length)]; }
    }

    // Info: a cell that fills a quiet pill to the HW pill's width with facts the widget already has (runners online,
    // the last finished job's age, jobs finished in the last 24 h); see Painter.FillToMin. Done: the wide pill's
    // "Done 24h" cell (runs that finished in the last 24 h, any result).
    public enum CellKind { Title, Machine, Queue, Failed, Info, Done }

    // What the pill may show besides the snapshot, from history.txt: the newest finished job and the jobs in 24 h.
    public sealed class PillExtras
    {
        public DateTime LastFinishedUtc = DateTime.MinValue;   // MinValue = no finished job known
        public int Jobs24h = -1;                                // -1 = no history at all

        public static PillExtras From(JobHistory h, DateTime nowUtc)
        {
            PillExtras x = new PillExtras();
            if (h == null || h.Rows.Count == 0) return x;
            x.Jobs24h = 0;
            foreach (HistRow r in h.Rows)
            {
                if (r.CompletedUtc > x.LastFinishedUtc) x.LastFinishedUtc = r.CompletedUtc;
                if (nowUtc - r.CompletedUtc <= TimeSpan.FromHours(24)) x.Jobs24h++;
            }
            return x;
        }
    }

    public sealed class PillCell
    {
        public CellKind Kind;
        public bool Wide;            // a cell of the wide pill: its label (a machine's full name) sets its width too
        public bool Compact;         // the title of a compact pill: that pill keeps its own width (no MinPillW)
        public string Code = "", Value = "";
        public MachineState State = MachineState.Unknown;
        public int Level;            // queue and title: 0 fine, 1 warn, 2 crit
        public string Spoken = "";
        // The thin bar under the value, as on the HW pill: 0..1, NaN = no measure (a faint empty track).
        public double Frac = double.NaN;
    }

    // A clickable area of the card: a job or queue URL, or "action:showall".
    public sealed class CardLink
    {
        public RectangleF Rect;
        public string Target = "";
    }

    public static class Painter
    {
        // The pill's type and geometry are the System Stats (HW) pill's (its Render.cs, DESIGN.md): label 8.6 px and value
        // 13 px bold (GraphicsUnit.Pixel, times the scale, anti-aliased as HW draws them), 34 DIP high, 8 DIP side padding,
        // a 2.6 DIP bar at y 27 in HW's track colour. A cell is as wide as its label or value needs (6 DIP each side), never
        // under MinCellW (HW's 44 DIP cell); its bar spans the cell less BarInset DIP each side. Every pill but the compact
        // one is at least MinPillW wide (HW's 5-cell pill, 236 DIP): a pill under it first gets more content (FillToMin:
        // the cause of missing data, runners online, the last job's age, jobs in 24 h), and only what is still missing then
        // goes to the narrowest cells, with EdgeDip more so the capsule's anti-aliased ends still span 236 DIP.
        public const float PillLabelPx = 8.6f, PillValuePx = 13f;
        public const float PillH = 34, PillPad = 8, MinCellW = 44, MinPillW = 236, EdgeDip = 2, CellSide = 6, BarInset = 4, CellGap = 2, CardMargin = 14, Pad = 24, PadV = 16;
        // Vertical layout in DIP (the HW pill's): label centre, value centre, bar top and height; the cell tile's top and bottom.
        const float LabelMidY = 8.4f, ValueMidY = 19.1f, BarY = 27f, BarH = 2.6f, TileTop = 3f, TileBottom = 31f;
        public const int MaxPillMachines = 8, MaxWideName = 14;
        // The wide pill leaves this much of the strip free (DIP), so the other pills can grow without running off its
        // left edge; it turns on only with WideOnMargin DIP more than it needs, so it never flips at the limit.
        public const float WideSlack = 64, WideOnMargin = 16;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------------ pill
        public static List<PillCell> Cells(Snapshot s, Config cfg, DateTime now) { return Cells(s, cfg, now, false); }

        public static List<PillCell> Cells(Snapshot s, Config cfg, DateTime now, bool compact) { return Cells(s, cfg, now, compact, false, 0); }

        // The title cell's label on every pill but the compact one: what its number counts.
        public const string RunningTitle = "Running CI";

        public static List<PillCell> Cells(Snapshot s, Config cfg, DateTime now, bool compact, PillExtras extras)
        {
            return Cells(s, cfg, now, compact, false, 0, MaxWideName, extras);
        }

        // compact: only the running total and the queue, without a cell per machine (the "Compact pill" menu item).
        // wide: the wide pill for a widget strip with room to spare: every machine (no MaxPillMachines cap) under its full
        // name, a "Failed 24 h" cell with failed24h, and the oldest wait in the queue's label.
        public static List<PillCell> Cells(Snapshot s, Config cfg, DateTime now, bool compact, bool wide, int failed24h)
        {
            return Cells(s, cfg, now, compact, wide, failed24h, MaxWideName, null);
        }

        public static List<PillCell> Cells(Snapshot s, Config cfg, DateTime now, bool compact, bool wide, int failed24h, int nameCap)
        {
            return Cells(s, cfg, now, compact, wide, failed24h, nameCap, null);
        }

        // nameCap: the wide pill's longest machine label (characters, 0 = the whole name). extras: history.txt's facts for
        // a pill under MinPillW (null = none).
        public static List<PillCell> Cells(Snapshot s, Config cfg, DateTime now, bool compact, bool wide, int failed24h, int nameCap, PillExtras extras)
        {
            return Cells(s, cfg, now, compact, wide, failed24h, 0, nameCap, extras);
        }

        // done24h: runs that finished in the last 24 hours (any result), for the wide pill's "Done 24h" cell (0 = none).
        public static List<PillCell> Cells(Snapshot s, Config cfg, DateTime now, bool compact, bool wide, int failed24h, int done24h, int nameCap, PillExtras extras)
        {
            if (compact) wide = false;
            List<PillCell> cells = new List<PillCell>();
            PillCell t = new PillCell(); t.Kind = CellKind.Title; t.Code = "CI"; t.Compact = compact;
            bool stale = s.TakenUtc == DateTime.MinValue || (now - s.TakenUtc).TotalSeconds > Math.Max(180, cfg.PollSeconds * 4);
            string cause = "";
            bool allFailed = s.Accounts.Count > 0;
            foreach (AccountHealth a in s.Accounts) if (a.Ok) allFailed = false;
            if (s.TakenUtc == DateTime.MinValue && !allFailed) { t.Value = "…"; t.Spoken = "CI Widget: reading GitHub"; }
            else if (allFailed || stale)
            {
                // The cause beside the "!" (signed out, rate limit, offline), so the next step is clear without opening the card.
                cause = allFailed ? Model.ErrorCause(s.FirstError) : "old data";
                t.Value = "!"; t.Level = 2; t.Spoken = "CI Widget: no fresh data, " + cause;
                if (wide) { t.Wide = true; t.Code = "CI · " + cause; }
            }
            else { t.Value = Short(s.RunningCount); t.Level = 0; t.Spoken = Model.Count(s.RunningCount, "job running", "jobs running"); }
            // Owner 2026-12-12: the title says what its number is ("RUNNING CI", like "DONE 24H" beside it); the compact
            // pill keeps "CI" for room, and "!" keeps "CI" or "CI · <cause>".
            if (!compact && t.Level < 2) t.Code = RunningTitle;
            cells.Add(t);

            // The title's bar: the share of online self-hosted runners that are busy (none known: no bar).
            if (t.Level == 0 && t.Value != "…") t.Frac = RunnerShare(s.Machines);

            // A cell per machine, a quiet one too ("0" in the idle colour): the owner reads every machine at a glance
            // (2026-12-11), so a machine with no jobs never hides in a shared "Idle" cell.
            int shown = 0, hiddenBusy = 0;
            foreach (MachineView m in s.Machines)
            {
                if (compact) break;
                if (!m.Configured && m.Jobs.Count == 0) continue;
                if (!wide && shown >= MaxPillMachines) { hiddenBusy += m.Jobs.Count; continue; }
                PillCell c = new PillCell(); c.Kind = CellKind.Machine; c.Code = wide ? WideName(m, nameCap) : m.Code; c.State = m.State; c.Wide = wide;
                c.Value = m.State == MachineState.Offline ? "–" : Short(m.Jobs.Count);
                c.Spoken = m.Name + " " + (m.State == MachineState.Offline ? "offline" : Model.Count(m.Jobs.Count, "job", "jobs"));
                if (m.State != MachineState.Offline && m.RunnersOnline > 0) c.Frac = Math.Min(1.0, m.Jobs.Count / (double)m.RunnersOnline);
                cells.Add(c); shown++;
            }
            if (hiddenBusy > 0)
            {
                PillCell c = new PillCell(); c.Kind = CellKind.Machine; c.Code = "+"; c.State = MachineState.Busy;
                c.Value = Short(hiddenBusy); c.Spoken = Model.Count(hiddenBusy, "job", "jobs") + " on other machines";
                cells.Add(c);
            }
            PillCell q = new PillCell(); q.Kind = CellKind.Queue; q.Code = "Q";
            int queued = s.QueuedCount;
            if (t.Value == "…" || t.Value == "!")
            {
                // No fresh data: the queue is unknown, never 0 (TC-142).
                q.Value = t.Value == "…" ? "…" : "–"; q.Level = 0; q.Spoken = "queue unknown";
                cells.Add(q);
                FillToMin(cells, s, now, extras, cause, false);
                return cells;
            }
            // "Done 24 h" (every run that finished in the last 24 hours, any result) and "Failed 24 h" on every pill but the
            // compact one, a "0" too: the owner reads both at a glance (2026-12-11).
            if (!compact)
            {
                PillCell d = new PillCell(); d.Kind = CellKind.Done; d.Wide = true; d.Code = "Done 24h";
                d.Value = Short(Math.Max(0, done24h)); d.Level = 0;
                d.Spoken = Model.Count(Math.Max(0, done24h), "run completed", "runs completed") + " in the last 24 hours";
                cells.Add(d);
                PillCell f = new PillCell(); f.Kind = CellKind.Failed; f.Wide = true; f.Code = "Failed 24h";
                f.Value = Short(Math.Max(0, failed24h)); f.Level = failed24h > 0 ? 2 : 0;
                f.Spoken = Model.Count(failed24h, "run failed", "runs failed") + " in the last 24 hours";
                cells.Add(f);
            }
            q.Value = Short(queued);
            q.Level = queued == 0 ? 0 : Math.Max(1, Model.QueueLevel(s.OldestQueuedUtc, now, cfg.QueueWarnMinutes, cfg.QueueCritMinutes));
            if (queued > 0 && Model.QueueLevel(s.OldestQueuedUtc, now, cfg.QueueWarnMinutes, cfg.QueueCritMinutes) == 0) q.Level = 0;
            q.Spoken = Model.Count(queued, "run queued", "runs queued");
            // The queue's bar: the oldest wait against the critical limit (full = an alert-worthy wait).
            if (queued > 0 && s.OldestQueuedUtc != DateTime.MinValue && cfg.QueueCritMinutes > 0)
                q.Frac = Math.Max(0, Math.Min(1.0, (now - s.OldestQueuedUtc).TotalMinutes / cfg.QueueCritMinutes));
            if (wide)
            {
                q.Wide = true;
                DateTime oldest = s.OldestQueuedUtc;
                q.Code = queued > 0 && oldest != DateTime.MinValue ? "Queue " + ShortWait(now - oldest) : "Queue";
                if (queued > 0 && oldest != DateTime.MinValue) q.Spoken += ", oldest " + Model.Elapsed(now - oldest);
            }
            cells.Add(q);
            FillToMin(cells, s, now, extras, cause, true);
            return cells;
        }

        // A pill under MinPillW (all but the compact one) gets content before any padding, in this order, until it is
        // MinPillW + EdgeDip wide: the title names why data is missing ("CI · signed out", as on the wide pill), then Info cells
        // before the Failed and queue cells: RUNNERS (online/total, fresh data only), LAST (the newest finished job's
        // age) and JOBS 24H (jobs finished in the last 24 h). A busy pill is wide enough and gets none of them.
        static void FillToMin(List<PillCell> cells, Snapshot s, DateTime now, PillExtras x, string cause, bool fresh)
        {
            if (cells.Count == 0 || cells[0].Compact || NaturalWidth(cells) >= MinPillW + EdgeDip) return;
            PillCell t = cells[0];
            if (t.Value == "!" && cause.Length > 0 && !t.Wide) { t.Wide = true; t.Code = "CI · " + cause; }
            List<PillCell> more = new List<PillCell>();
            int online = 0, total = 0;
            foreach (MachineView m in s.Machines) { online += Math.Max(0, m.RunnersOnline); total += Math.Max(0, m.RunnersTotal); }
            if (fresh && total > 0)
                more.Add(Info("Runners", online.ToString(Inv) + "/" + total.ToString(Inv), online + " of " + Model.Count(total, "runner", "runners") + " online", online / (double)total));
            if (x != null && x.LastFinishedUtc != DateTime.MinValue)
                more.Add(Info("Last", ShortAge(now - x.LastFinishedUtc), "last job finished " + Model.Elapsed(now - x.LastFinishedUtc) + " ago", double.NaN));
            // JOBS 24H says nearly what a "Done 24h" cell says: not both.
            bool done = cells.Exists(delegate(PillCell c) { return c.Kind == CellKind.Done; });
            if (x != null && x.Jobs24h >= 0 && !done)
                more.Add(Info("Jobs 24h", Short(x.Jobs24h), Model.Count(x.Jobs24h, "job", "jobs") + " finished in the last 24 hours", double.NaN));
            int at = cells.FindIndex(delegate(PillCell c) { return c.Kind == CellKind.Done || c.Kind == CellKind.Failed || c.Kind == CellKind.Queue; });
            if (at < 0) at = cells.Count;
            foreach (PillCell c in more)
            {
                if (NaturalWidth(cells) >= MinPillW + EdgeDip) break;
                cells.Insert(at++, c);
            }
        }

        static PillCell Info(string code, string value, string spoken, double frac)
        {
            PillCell c = new PillCell(); c.Kind = CellKind.Info; c.Code = code; c.Value = value; c.Spoken = spoken; c.Frac = frac;
            return c;
        }

        // An age, short: "now", "12m", "5h", "3d" (the spoken text keeps "12 min").
        public static string ShortAge(TimeSpan t)
        {
            if (t < TimeSpan.FromMinutes(1)) return "now";
            if (t.TotalMinutes < 60) return ((int)t.TotalMinutes).ToString(Inv) + "m";
            if (t.TotalHours < 48) return ((int)t.TotalHours).ToString(Inv) + "h";
            return ((int)t.TotalDays).ToString(Inv) + "d";
        }

        // The pill's width (DIP) from its cells' own widths, before any padding to MinPillW.
        public static float NaturalWidth(List<PillCell> cells)
        {
            float w = PillPad * 2;
            for (int i = 0; i < cells.Count; i++) w += CellWidth(cells[i]) + (i > 0 ? CellGap : 0);
            return w;
        }

        // The share of online self-hosted runners with a job (each machine counts at most its online runners); NaN when no
        // machine reports runners (no runner_orgs in the config).
        public static double RunnerShare(List<MachineView> machines)
        {
            int online = 0, busy = 0;
            foreach (MachineView m in machines)
            {
                if (m.RunnersOnline <= 0) continue;
                online += m.RunnersOnline; busy += Math.Min(m.Jobs.Count, m.RunnersOnline);
            }
            return online > 0 ? busy / (double)online : double.NaN;
        }

        // The oldest wait in the queue's label, short: "9m", "1h 9m", "2d 3h" (the spoken text and the card keep "1 h 9 min").
        public static string ShortWait(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t.TotalMinutes < 60) return ((int)t.TotalMinutes).ToString(Inv) + "m";
            if (t.TotalHours < 24) return ((int)t.TotalHours).ToString(Inv) + "h " + t.Minutes.ToString(Inv) + "m";
            return ((int)t.TotalDays).ToString(Inv) + "d " + t.Hours.ToString(Inv) + "h";
        }

        // A machine's label on the wide pill: its name, cut to MaxWideName characters with "…".
        // GitHub's cloud is "GitHub" there (its spoken text and the card keep "GitHub cloud").
        public static string WideName(MachineView m) { return WideName(m, MaxWideName); }

        // ... cut to cap characters (0 = never cut).
        public static string WideName(MachineView m, int cap)
        {
            if (m.Cloud || m.Name == Model.CloudName) return "GitHub";
            string n = string.IsNullOrEmpty(m.Name) ? m.Code : m.Name;
            return cap <= 0 || n.Length <= cap ? n : Model.FirstChars(n, cap - 1) + "…";
        }

        // ------------------------------------------------------------------ fill pill (strip version 4)
        // On a version 4 strip the pill sits at the strip's left edge; the room the other pills leave caps its width. The
        // richest content that fits is used, drawn at its own width (never stretched to the room). The steps, richest first:
        // the wide pill with whole machine names, then names cut to 24, 18, 14 and 10 characters, then names cut to 10
        // without the "Done 24h" cell (it goes before "Failed 24h"), then the usual pill, then the compact one. A richer
        // step than the current one needs FillMargin DIP to spare, so a room that moves by a few px (a usage pill's text
        // changing) never flips the content back and forth.
        public static readonly int[] FillNameCaps = { 0, 24, 18, 14, 10 };
        public const float FillMargin = 16;
        public static int FillSteps { get { return FillNameCaps.Length + 3; } }   // + no Done cell + the usual pill + the compact one

        public static List<PillCell> FillStepCells(int step, Snapshot s, Config cfg, DateTime now, int failed24h)
        {
            return FillStepCells(step, s, cfg, now, failed24h, 0, null);
        }

        public static List<PillCell> FillStepCells(int step, Snapshot s, Config cfg, DateTime now, int failed24h, PillExtras extras)
        {
            return FillStepCells(step, s, cfg, now, failed24h, 0, extras);
        }

        public static List<PillCell> FillStepCells(int step, Snapshot s, Config cfg, DateTime now, int failed24h, int done24h, PillExtras extras)
        {
            int caps = FillNameCaps.Length;
            if (step < caps) return Cells(s, cfg, now, false, true, failed24h, done24h, FillNameCaps[step], extras);
            if (step == caps) return Cells(s, cfg, now, false, true, failed24h, done24h, FillNameCaps[caps - 1], extras);
            return Cells(s, cfg, now, step > caps + 1, false, failed24h, done24h, MaxWideName, extras);
        }

        // The cells for a fill pill roomPx wide; step: the step drawn last (-1 = none yet), updated to the one chosen.
        public static List<PillCell> FillCells(Snapshot s, Config cfg, DateTime now, int failed24h, int roomPx, float scale, ref int step)
        {
            return FillCells(s, cfg, now, failed24h, 0, roomPx, scale, ref step, null);
        }

        public static List<PillCell> FillCells(Snapshot s, Config cfg, DateTime now, int failed24h, int roomPx, float scale, ref int step, PillExtras extras)
        {
            return FillCells(s, cfg, now, failed24h, 0, roomPx, scale, ref step, extras);
        }

        public static List<PillCell> FillCells(Snapshot s, Config cfg, DateTime now, int failed24h, int done24h, int roomPx, float scale, ref int step, PillExtras extras)
        {
            int margin = (int)Math.Round(FillMargin * scale);
            List<PillCell> cells = null;
            for (int i = 0; i < FillSteps; i++)
            {
                cells = FillStepCells(i, s, cfg, now, failed24h, done24h, extras);
                bool richer = step >= 0 && i < step;
                if (PillSize(cells, scale).Width + (richer ? margin : 0) <= roomPx) { step = i; return cells; }
            }
            step = FillSteps - 1;
            return cells;   // nothing fits: the compact pill at its own size
        }

        // The room (px) the widget strip leaves for this pill: its width less the other pills, 1 gap before, between and
        // after them, and WideSlack DIP the others may grow into.
        public static int StripRoom(int stripWidth, List<int> otherWidths, int gap, float scale)
        {
            int used = gap * (otherWidths.Count + 2);
            foreach (int w in otherWidths) used += w;
            return Math.Max(0, stripWidth - used - (int)Math.Round(WideSlack * scale));
        }

        // The card opens and closes on a click only, never on hover (owner request 2026-12-06), so its footer says how.
        public const string CloseHint = "Click the pill again or anywhere outside to close";

        // A left click on a pill: true when the card is open afterwards. It opens a closed card, moves an open card to
        // another pill, and closes the card when it is already open on this pill.
        public static bool ClickOpensCard(bool cardShown, bool sameOwner) { return !cardShown || !sameOwner; }

        // A pinned card closes on a left click anywhere but the pills and the card (as the Machines widget's does). A
        // click on a menu item lands outside them too, so none counts while the menu is open or just closed (menuBusy).
        public static bool ClickClosesCard(Point at, List<Rectangle> inside, bool menuBusy)
        {
            if (menuBusy) return false;
            foreach (Rectangle r in inside) if (r.Width > 0 && r.Contains(at)) return false;
            return true;
        }

        // Wide pill or not: on when it fits the room with WideOnMargin DIP to spare, kept on while it still fits.
        public static bool UseWide(int widePx, int roomPx, bool wasWide, float scale)
        {
            if (roomPx <= 0) return false;
            return wasWide ? widePx <= roomPx : widePx + (int)Math.Round(WideOnMargin * scale) <= roomPx;
        }

        // 1,234 -> "1.2k" so the cell keeps its width.
        // How many chips fit between x and right, each followed by gap; while more follow, room for "+N" (N left after it) is kept.
        public static int ChipsFit(float[] widths, float x, float right, float gap, Func<int, float> plusWidth)
        {
            for (int i = 0; i < widths.Length; i++)
            {
                int left = widths.Length - i - 1;
                float reserve = left > 0 ? plusWidth(left) : 0;
                if (x + widths[i] + reserve > right) return i;
                x += widths[i] + gap;
            }
            return widths.Length;
        }

        // How many of n blocks of size each fit in room; when not all fit, 1 more line of size extra is kept for the rest.
        public static int FitCount(int n, float room, float each, float extra)
        {
            if (n * each <= room) return n;
            return Math.Max(0, Math.Min(n, (int)((room - extra) / each)));
        }

        // The line under a machine's job rows: "+3 more jobs on X", or "3 jobs on X" when no row of it is drawn.
        public static string MoreJobsText(int hidden, int shown, string machine)
        {
            return (shown > 0 ? "+" + Model.Count(hidden, "more job", "more jobs") : Model.Count(hidden, "job", "jobs")) + " on " + machine;
        }

        public static string Short(int n)
        {
            if (n < 1000) return n.ToString(Inv);
            if (n < 10000) return (n / 1000.0).ToString("0.0", Inv) + "k";
            return (n / 1000).ToString(Inv) + "k";
        }

        public static string AccessibleText(List<PillCell> cells)
        {
            List<string> parts = new List<string>();
            foreach (PillCell c in cells) parts.Add(c.Spoken);
            return string.Join(", ", parts.ToArray());
        }

        public static string PillKey(List<PillCell> cells, Palette p, float scale, bool hover)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(p.Dark ? "d" : "l").Append(scale.ToString("0.00", Inv)).Append(hover ? "h" : "");
            foreach (PillCell c in cells) sb.Append('|').Append(c.Code).Append(':').Append(c.Value).Append(':').Append((int)c.State).Append(':').Append(c.Level);
            return sb.ToString();
        }

        // While Refresh now waits for GitHub, the title shows "…" (reading) instead of the old total or "!".
        public static List<PillCell> MarkReading(List<PillCell> cells, bool reading)
        {
            if (!reading || cells == null || cells.Count == 0 || cells[0].Kind != CellKind.Title) return cells;
            PillCell t = cells[0];
            t.Value = "…"; t.Level = 0; t.Spoken = "CI Widget: reading GitHub";
            t.Wide = false; t.Code = t.Compact ? "CI" : RunningTitle;
            return cells;
        }

        // A cell is as wide as its label or its value needs ("BUILD BOX", "1.2k"), CellSide DIP each side, at least
        // MinCellW; measured in the pill's fonts at 96 DPI. The label is drawn in capitals, as on the HW pill.
        public static float CellWidth(PillCell c)
        {
            float need = Math.Max(ValueWidth(c.Value), CodeWidth(Label(c)));
            return Math.Max(MinCellW, (float)Math.Ceiling(need + CellSide * 2));
        }

        // The label a cell draws: its code or name in capitals ("CI", "BB", "BUILD BOX", "QUEUE · 1 H 9 MIN").
        public static string Label(PillCell c) { return (c.Code ?? "").ToUpperInvariant(); }

        // The pill's font family: the HW pill's Segoe UI Variable Display where it is installed, else Segoe UI.
        public static string PillFont { get { return FontOr("Segoe UI Variable Display", "Segoe UI"); } }

        static readonly Dictionary<string, float> valueWidths = new Dictionary<string, float>();
        static readonly object measureLock = new object();
        static Bitmap measureBmp;

        // The width of a value drawn in the pill's value font at scale 1 (cached; the pill shows few distinct values).
        public static float ValueWidth(string value) { return Measure(value, PillValuePx, "v|"); }

        // The width of a label drawn in the pill's label font (PillLabelPx bold) at scale 1.
        public static float CodeWidth(string code) { return Measure(code, PillLabelPx, "c|"); }

        static float Measure(string text, float px, string kind)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            lock (measureLock)
            {
                float w;
                if (valueWidths.TryGetValue(kind + text, out w)) return w;
                if (measureBmp == null) { measureBmp = new Bitmap(1, 1); measureBmp.SetResolution(96, 96); }
                // Measured the way Text() draws it (same hint, same format with its padding), so it is never trimmed.
                using (Graphics g = Graphics.FromImage(measureBmp))
                using (Font f = new Font(PillFont, px, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;   // as the pill draws it (HW's hint)
                    w = (float)Math.Ceiling(g.MeasureString(text, f, 1000, sf).Width) + 1;
                }
                if (valueWidths.Count > 200) valueWidths.Clear();
                valueWidths[kind + text] = w;
                return w;
            }
        }

        // Each cell's width as drawn (DIP): its own CellWidth. Only a pill still under MinPillW + EdgeDip after FillToMin
        // (no history and no runner data, all but the compact one) has its narrowest cells grown to 1 shared width.
        public static float[] CellWidths(List<PillCell> cells)
        {
            int n = cells.Count;
            float[] w = new float[n];
            float sum = 0;
            for (int i = 0; i < n; i++) { w[i] = CellWidth(cells[i]); sum += w[i]; }
            bool compact = n > 0 && cells[0].Compact;
            float room = MinPillW + EdgeDip - PillPad * 2 - CellGap * Math.Max(0, n - 1);
            if (n == 0 || compact || sum >= room) return w;
            // Water fill: the level L where the cells under it, raised to L, make the sum exactly room.
            float[] sorted = (float[])w.Clone();
            Array.Sort(sorted);
            float above = sum, level = sorted[n - 1];
            for (int k = 1; k <= n; k++)
            {
                above -= sorted[k - 1];
                level = (room - above) / k;
                if (k == n || level <= sorted[k]) break;
            }
            for (int i = 0; i < n; i++) if (w[i] < level) w[i] = level;
            return w;
        }

        // Its own width: the side padding, the cells and CellGap DIP between them, at least MinPillW (not compact);
        // always PillH high.
        public static Size PillSize(List<PillCell> cells, float scale)
        {
            float w = PillPad * 2;
            float[] cw = CellWidths(cells);
            for (int i = 0; i < cw.Length; i++) w += cw[i] + (i > 0 ? CellGap : 0);
            return new Size((int)Math.Ceiling(w * scale), (int)Math.Ceiling(PillH * scale));
        }

        public static Bitmap Pill(List<PillCell> cells, Palette p, float scale, bool hover)
        {
            Size sz = PillSize(cells, scale);
            Bitmap b = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppPArgb);
            b.SetResolution(96, 96);   // fonts are in points: at the screen's DPI they would grow with it twice
            using (Graphics g = Graphics.FromImage(b))
            {
                Prep(g);
                RectangleF all = new RectangleF(0.5f, 0.5f, sz.Width - 1f, sz.Height - 1f);
                using (GraphicsPath path = Round(all, all.Height / 2))
                {
                    using (LinearGradientBrush br = new LinearGradientBrush(all, p.Bg1, p.Bg2, 90f)) g.FillPath(br, path);
                    if (hover) using (SolidBrush hb = new SolidBrush(Color.FromArgb(p.Dark ? 22 : 14, p.Dark ? Color.White : Color.Black))) g.FillPath(hb, path);
                    using (Pen pen = new Pen(p.Edge, 1f)) g.DrawPath(pen, path);
                }
                float x = PillPad * scale;
                string family = PillFont;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;   // HW's hint: grid fitting draws the small label smaller
                using (Font codeF = new Font(family, PillLabelPx * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font valF = new Font(family, PillValuePx * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    float[] cw = CellWidths(cells);
                    for (int i = 0; i < cells.Count; i++)
                    {
                        PillCell c = cells[i];
                        float w = cw[i] * scale;
                        DrawCell(g, c, x, w, p, scale, codeF, valF);
                        x += w + CellGap * scale;
                    }
                }
            }
            return b;
        }

        // 1 cell, as the HW pill draws it: the label in capitals over the value, a thin bar under them; on a rounded tile
        // that carries the state (busy tint, idle flat, offline a dashed outline), so state never relies on colour alone.
        static void DrawCell(Graphics g, PillCell c, float x, float w, Palette p, float scale, Font codeF, Font valF)
        {
            Color accent = p.Text, code = p.SubText, bar = p.Run;
            bool fill = false, outline = false;
            if (c.Kind == CellKind.Title)
            {
                accent = c.Level >= 2 ? p.Crit : p.Text;
                bar = p.Run;
                fill = true;
                code = c.Level >= 2 ? p.Crit : p.SubText;
            }
            else if (c.Kind == CellKind.Queue)
            {
                bool any = c.Value != "0" && c.Value != "…" && c.Value != "–";   // unknown is drawn faint, like 0
                // Owner 2026-12-11: a queue is yellow (amber), however long it waits; none or unknown is drawn faint.
                accent = any ? p.Queue : p.Faint;
                bar = p.Queue;
                fill = any;
            }
            else if (c.Kind == CellKind.Done)
            {
                bool anyDone = c.Value != "0";   // none: drawn faint, like an empty queue
                accent = anyDone ? p.Run : p.Faint;   // owner 2026-12-11: finished runs are green, Failed 24h red, the queue yellow
                bar = p.Run;
                fill = anyDone;
            }
            else if (c.Kind == CellKind.Info)
            {
                accent = p.Text;   // a fact, not a state: the text colour on the plain cell, the run colour on its bar
                bar = p.Run;
            }
            else if (c.Kind == CellKind.Failed)
            {
                accent = c.Level >= 2 ? p.Crit : p.Faint;   // none failed: drawn faint, like an empty queue
                bar = p.Crit;
                fill = c.Level >= 2;
            }
            else
            {
                switch (c.State)
                {
                    case MachineState.Busy: accent = p.Run; fill = true; break;
                    case MachineState.Idle: accent = p.Idle; break;   // owner 2026-12-11: its own colour, never green, yellow or red
                    case MachineState.Offline: accent = p.Off; code = p.Off; outline = true; break;
                    default: accent = p.Faint; break;
                }
            }
            RectangleF tile = new RectangleF(x, TileTop * scale, w, (TileBottom - TileTop) * scale);
            using (GraphicsPath cp = Round(tile, 7 * scale))
            {
                // A thin red tint over the pill's blue-grey reads pink or plum: a Failed-colour cell gets a brick tint instead.
                Color tint = c.Kind == CellKind.Title && c.Level < 2 ? Color.FromArgb(p.Dark ? 34 : 24, p.Run)
                           : accent.ToArgb() == p.Crit.ToArgb() ? (p.Dark ? Color.FromArgb(64, Palette.Hex("#EA580C")) : Color.FromArgb(30, Palette.Hex("#B45309")))
                           : Color.FromArgb(p.Dark ? 40 : 28, accent);
                if (fill) using (SolidBrush bg = new SolidBrush(tint)) g.FillPath(bg, cp);
                else if (!outline) using (SolidBrush bg = new SolidBrush(p.CellBg)) g.FillPath(bg, cp);
                if (outline) using (Pen pen = new Pen(Color.FromArgb(200, accent), Math.Max(1f, 1.2f * scale))) { pen.DashStyle = DashStyle.Dash; g.DrawPath(pen, cp); }
            }
            const float half = 8f;   // half the height of each text box, around the HW pill's label and value centres
            Text(g, Label(c), codeF, code, new RectangleF(x, (LabelMidY - half) * scale, w, half * 2 * scale), StringAlignment.Center, StringAlignment.Center);
            Text(g, c.Value, valF, accent, new RectangleF(x, (ValueMidY - half) * scale, w, half * 2 * scale), StringAlignment.Center, StringAlignment.Center);
            // The bar, BarInset DIP in from each side on the same baseline in every cell: the track always in HW's track
            // colour (an empty measure is the plain track), the fill 1 hue, lighter at its start.
            RectangleF track = new RectangleF(x + BarInset * scale, BarY * scale, Math.Max(1f, w - BarInset * 2 * scale), BarH * scale);
            using (GraphicsPath tp = Round(track, track.Height / 2))
            using (SolidBrush tb = new SolidBrush(p.Track)) g.FillPath(tb, tp);
            if (!double.IsNaN(c.Frac) && c.Frac > 0)
            {
                float fw = (float)(track.Width * Math.Min(1.0, c.Frac));
                if (fw < track.Height) fw = Math.Min(track.Width, track.Height);   // a visible dot even at 1-2%
                GradientBar(g, new RectangleF(track.X, track.Y, fw, track.Height), bar, scale);
            }
        }

        // ------------------------------------------------------------------ card
        sealed class Line
        {
            public float H;
            public int Panel;                      // lines with the same id > 0 share 1 panel
            public Action<Graphics, float> Draw;   // gets the line's top y
        }

        // What a Card call laid out, for the self-test.
        public sealed class CardInfo
        {
            public bool TwoColumns, ThreeColumns, ChartLeft, Trend;
            public int BodyWidth, JobRows, QueueRows, FailureRows, MeterRows, TrendHeight;
            // CompletedRows: rows drawn in "Completed (24 h)"; Completed: whether that section is on the card at all.
            public int CompletedRows;
            public bool Completed;
            // BodyHeight: the visible card's height in pixels (no shadow margin); Overflow: the pixels of column content
            // that did not fit a fixed-height card and were clipped (0 when everything fits).
            public int BodyHeight, Overflow;
        }

        // Size rule: the card's body fills the work area (rcWork) of the pill's monitor, all of its width and height, so the
        // taskbar and the pill stay visible for the click that closes it; 2 columns from TwoColumnW DIP. NarrowCardW is only
        // the width of the short Card overloads (tests and small renders), never a floor. CardZoom: the card's text, rows and
        // spacing are drawn this much larger than the DPI alone asks for, so the whole-screen card reads easily.
        public const float NarrowCardW = 600, TwoColumnW = 760, ThreeColumnW = 1800, ColGap = 40, CardZoom = 1.1f;
        // With nothing running, the meters and the chart move under Running only when Waiting and Recent failures hold at
        // least this many rows between them (else the right column would be the empty one).
        public const int ChartLeftRows = 6;
        public const int MaxFailures = 10, MinListRows = 3;

        // Line heights in DIP, sized for the card's fonts (title 17 pt, headings 12 pt, everything else 11 pt), on an
        // 8-DIP grid where it can be. Panels: rounded raised surfaces that bleed PanelBleed DIP into the card padding and
        // the column gap (so content keeps its width); a machine's panel ends with MachTail DIP, then MachGap to the next.
        const float TitleH = 40, SubH = 24, ProblemH = 36, SecHeadH = 32, MachHeadH = 30, JobRowH = 55, ListRowH = 28,
                    MoreH = 22, MeterH = 28, ChipsH = 32, SecGap = 12, FootH = 40, NothingH = 44,
                    PanelBleed = 12, PanelRadius = 10, MachTail = 2, MachGap = 6, IconTile = 24;

        // The smallest text size on the card, in points (the brief's floor; checked by the self-test).
        public const float MinCardPt = 11f;

        // The card's body width in pixels: all of the work area (rcWork), workPx pixels wide. monitorPx (rcMonitor) and sc
        // (the DPI factor) no longer change it; they stay for the callers.
        public static int CardBodyWidth(int monitorPx, int workPx, float sc)
        {
            return Math.Max(1, workPx);
        }

        // The same for a monitor whose work area is the whole monitor (tests and renders).
        public static int CardBodyWidth(int px, float sc) { return CardBodyWidth(px, px, sc); }

        // The card's body height in pixels (no shadow margin): the same rule as the width, on the monitor's and work area's heights.
        public static int CardBodyHeight(int monitorPx, int workPx, float sc) { return CardBodyWidth(monitorPx, workPx, sc); }
        public static int CardBodyHeight(int px, float sc) { return CardBodyWidth(px, px, sc); }

        public static bool TwoColumns(float bodyPx, float sc) { return bodyPx / sc >= TwoColumnW; }
        // 3 columns (Running | Waiting and Recent failures | API budget and the chart) from ThreeColumnW DIP, so no row on a
        // wide monitor runs 1,000+ DIP from its name to its value.
        public static bool ThreeColumns(float bodyPx, float sc) { return bodyPx / sc >= ThreeColumnW; }

        // The card's "Recent failures": this round's failed runs added to the list, the newest first, each run once
        // (by its URL), at most keep. Snapshot.Finished holds only the runs that ended since the last round.
        public static List<FinishedRun> AddFailures(List<FinishedRun> list, List<FinishedRun> finished, int keep)
        {
            List<FinishedRun> all = new List<FinishedRun>();
            if (finished != null) foreach (FinishedRun r in finished) if (r != null && r.Failed) all.Add(r);
            if (list != null) all.AddRange(list);
            // Newest first; on equal times this round's runs (added first) stay first.
            List<KeyValuePair<int, FinishedRun>> order = new List<KeyValuePair<int, FinishedRun>>();
            for (int i = 0; i < all.Count; i++) order.Add(new KeyValuePair<int, FinishedRun>(i, all[i]));
            order.Sort(delegate(KeyValuePair<int, FinishedRun> a, KeyValuePair<int, FinishedRun> b)
            {
                int c = b.Value.CompletedUtc.CompareTo(a.Value.CompletedUtc);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            List<FinishedRun> outp = new List<FinishedRun>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<int, FinishedRun> kv in order)
            {
                FinishedRun r = kv.Value;
                string k = r.Url.Length > 0 ? r.Url : r.Repo + "#" + r.Id.ToString(Inv);
                if (!seen.Add(k)) continue;
                outp.Add(r);
                if (outp.Count >= keep) break;
            }
            return outp;
        }

        // The card's "Completed (24 h)": every run that finished in the last 24 hours (any result) since the widget started,
        // this round's runs added, the newest first, each run once (the same key as AddFailures), at most keep. A run that
        // ended more than 24 h before now drops out. One with no end time (GitHub gave none) counts as ending now in the
        // round it arrives, as the pill's count does; with no time to age it by, it leaves the list the next round.
        public const int MaxCompleted = 200;

        public static List<FinishedRun> AddCompleted(List<FinishedRun> list, List<FinishedRun> finished, int keep, DateTime now)
        {
            List<FinishedRun> all = new List<FinishedRun>();
            Dictionary<FinishedRun, DateTime> ended = new Dictionary<FinishedRun, DateTime>();
            if (finished != null) foreach (FinishedRun r in finished) if (r != null && !ended.ContainsKey(r)) { all.Add(r); ended[r] = r.CompletedUtc == DateTime.MinValue ? now : r.CompletedUtc; }
            if (list != null) foreach (FinishedRun r in list) if (r != null && !ended.ContainsKey(r)) { all.Add(r); ended[r] = r.CompletedUtc; }
            List<KeyValuePair<int, FinishedRun>> order = new List<KeyValuePair<int, FinishedRun>>();
            for (int i = 0; i < all.Count; i++) if (now - ended[all[i]] <= TimeSpan.FromHours(24)) order.Add(new KeyValuePair<int, FinishedRun>(i, all[i]));
            // Newest first; on equal times this round's runs (added first) stay first.
            order.Sort(delegate(KeyValuePair<int, FinishedRun> a, KeyValuePair<int, FinishedRun> b)
            {
                int c = ended[b.Value].CompareTo(ended[a.Value]);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            List<FinishedRun> outp = new List<FinishedRun>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<int, FinishedRun> kv in order)
            {
                FinishedRun r = kv.Value;
                string k = r.Url.Length > 0 ? r.Url : r.Repo + "#" + r.Id.ToString(Inv);
                if (!seen.Add(k)) continue;
                outp.Add(r);
                if (outp.Count >= keep) break;
            }
            return outp;
        }

        // The wide pill's 24-hour counts: each finished run (failedOnly: each failed one) by its id with when it ended (now
        // when GitHub gave no end time); Count24h drops the ones older than 24 h and returns how many are left. Kept in
        // memory apart from the card's capped lists, so the count never stops at their cap; NoteRound also adds GitHub's
        // own 24 h run lists, so a restart starts from the real count.
        public static void NoteFinished(Dictionary<long, DateTime> at, List<FinishedRun> finished, DateTime now, bool failedOnly)
        {
            if (at == null || finished == null) return;
            foreach (FinishedRun r in finished)
                if (r != null && (!failedOnly || r.Failed)) at[r.Id] = r.CompletedUtc == DateTime.MinValue ? now : r.CompletedUtc;
        }

        // Runs from GitHub's run lists (run id → when it ended): the same ids as NoteFinished, so a run counts once.
        public static void NoteRecent(Dictionary<long, DateTime> at, Dictionary<long, DateTime> recent)
        {
            if (at == null || recent == null) return;
            foreach (KeyValuePair<long, DateTime> kv in recent) at[kv.Key] = kv.Value;
        }

        // Everything 1 round adds to the pill's "Done 24 h" and "Failed 24 h" counts: the runs seen ending and GitHub's lists
        // of runs completed in the last 24 h (Snapshot.RecentDone / RecentFailed). The widget's AfterRound calls only this,
        // so TC-300 covers the same path: dropping the lists made "Failed 24h" count only what was seen since a restart.
        public static void NoteRound(Dictionary<long, DateTime> doneAt, Dictionary<long, DateTime> failedAt, Snapshot round, DateTime now)
        {
            if (round == null) return;
            NoteFinished(failedAt, round.Finished, now, true);
            NoteFinished(doneAt, round.Finished, now, false);
            NoteRecent(doneAt, round.RecentDone);
            NoteRecent(failedAt, round.RecentFailed);
        }

        public static int Count24h(Dictionary<long, DateTime> at, DateTime now)
        {
            if (at == null) return 0;
            List<long> old = new List<long>();
            foreach (KeyValuePair<long, DateTime> kv in at) if (now - kv.Value > TimeSpan.FromHours(24)) old.Add(kv.Key);
            foreach (long id in old) at.Remove(id);
            return at.Count;
        }

        // A finished run's result as its chip says it, with the chip's colour: passed (success), failed, cancelled; any
        // other result GitHub gives (skipped, neutral, ...) in its own word and the sub-text colour, never "passed".
        public static string ResultText(FinishedRun r)
        {
            string c = r == null ? "" : r.Conclusion ?? "";
            if (c == "success") return "passed";
            if (c == "failure") return "failed";
            if (c == "cancelled") return "cancelled";
            return c.Length == 0 ? "ended" : c.Replace('_', ' ');
        }

        // The trigger in plain words: "push", "pull request", "manual", "schedule".
        public static string EventText(string ev)
        {
            switch (ev ?? "")
            {
                case "": return "";
                case "pull_request": case "pull_request_target": return "pull request";
                case "workflow_dispatch": return "manual";
                case "merge_group": return "merge queue";
                case "workflow_run": return "after a workflow";
                case "repository_dispatch": return "dispatch";
                default: return ev.Replace('_', ' ');
            }
        }

        // A job row's tags, in order: branch, pull request, trigger.
        public static List<string> JobTags(JobRow j)
        {
            List<string> t = new List<string>();
            if (j.Branch.Length > 0) t.Add(j.Branch);
            if (j.Pr > 0) t.Add("PR #" + j.Pr.ToString(Inv));
            string e = EventText(j.Event); if (e.Length > 0) t.Add(e);
            return t;
        }

        // A job's status pill: its words, so the state never relies on colour alone.
        public static string RunLevelText(int level) { return level >= 2 ? "stuck?" : level == 1 ? "long run" : "running"; }

        // The API meter's level, the collector's own limits: under 1,000 calls left it slows down, under 200 it pauses.
        public static int BudgetLevel(int remaining) { return remaining < 0 ? 0 : remaining < 200 ? 2 : remaining < 1000 ? 1 : 0; }

        // The text beside an account's API meter: "3,120 of 5,000 left · resets 14:40 · 42 calls last hour".
        // A failed read's row text: its cause, what to do next, then GitHub's own words (cut from the end to fit).
        public static string ErrorLine(string error)
        {
            string cause = Model.ErrorCause(error);
            string help = cause == "signed out" ? "sign in again (gh auth login), then Refresh"
                : cause == "rate limit" ? "GitHub's hourly limit: it reads again after the reset"
                : cause == "offline" ? "no connection to GitHub: it tries again by itself"
                : "";
            return cause + (help.Length > 0 ? " · " + help : "") + " · " + error;
        }

        public static string MeterText(AccountHealth a)
        {
            if (!a.Ok) return a.Error;
            if (a.Remaining < 0) return "not read yet";
            string t = a.Remaining.ToString("N0", Inv) + " of " + a.Limit.ToString("N0", Inv) + " left";
            if (a.ResetUtc != DateTime.MinValue) t += " · resets " + a.ResetUtc.ToLocalTime().ToString("HH:mm", Inv);
            if (a.CallsLastHour > 0) t += " · " + Model.Count(a.CallsLastHour, "call", "calls") + " last hour";
            return t;
        }

        // FNV-1a of the repo name: a stable index into the accent colours (string.GetHashCode may change between runs).
        public static int AccentIndex(string repo, int n)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char ch in repo ?? "") { h ^= ch; h *= 16777619; }
                return n <= 0 ? 0 : (int)(h % (uint)n);
            }
        }

        // The card's type: Segoe UI Variable (Windows 11) for the title and headings, Segoe UI Semibold where it is missing;
        // numbers that line up in a column (elapsed times) in Segoe UI Bold, whose digits are all the same width
        // (Semibold and Variable have proportional digits). Sizes in points at scale 1; none under MinCardPt.
        public static readonly float[] CardPointSizes = { 17f, 12f, 11f, 11f, 11f, 11f, 11f };

        sealed class CardFonts : IDisposable
        {
            public readonly Font Title, Head, Row, Sub, Chip, Tiny, Num, NumBig;
            public Color HeadColor;   // section titles: the text colour, the icon tile carries the section's colour
            public CardFonts(float sc)
            {
                string display = FontOr("Segoe UI Variable Display Semib", "Segoe UI Semibold");
                string text = FontOr("Segoe UI Variable Text Semibold", "Segoe UI Semibold");
                float[] pt = CardPointSizes;
                Title = new Font(display, pt[0] * sc, FontStyle.Regular, GraphicsUnit.Point);
                Head = new Font(text, pt[1] * sc, FontStyle.Regular, GraphicsUnit.Point);
                Row = new Font("Segoe UI Semibold", pt[2] * sc, FontStyle.Regular, GraphicsUnit.Point);
                Sub = new Font("Segoe UI", pt[3] * sc, FontStyle.Regular, GraphicsUnit.Point);
                Chip = new Font("Segoe UI", pt[4] * sc, FontStyle.Regular, GraphicsUnit.Point);
                Tiny = new Font("Segoe UI", pt[5] * sc, FontStyle.Regular, GraphicsUnit.Point);
                Num = new Font("Segoe UI", pt[6] * sc, FontStyle.Bold, GraphicsUnit.Point);
                NumBig = new Font("Segoe UI", 13f * sc, FontStyle.Bold, GraphicsUnit.Point);   // a long or stuck run's elapsed time
            }
            public void Dispose() { Title.Dispose(); Head.Dispose(); Row.Dispose(); Sub.Dispose(); Chip.Dispose(); Tiny.Dispose(); Num.Dispose(); NumBig.Dispose(); }
        }

        static HashSet<string> installedFonts;

        // The family when it is installed, else the fallback (GDI+ would silently draw a missing family in another font).
        public static string FontOr(string want, string fallback)
        {
            lock (measureLock)
            {
                if (installedFonts == null)
                {
                    installedFonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try { using (InstalledFontCollection fc = new InstalledFontCollection()) foreach (FontFamily ff in fc.Families) installedFonts.Add(ff.Name); }
                    catch { }
                }
                return installedFonts.Contains(want) ? want : fallback;
            }
        }

        // Section and status icons: Segoe Fluent Icons (Windows 11), else Segoe MDL2 Assets (Windows 10), else none ("").
        // Only code points that are the same picture in both fonts.
        public static string IconFont() { string f = FontOr("Segoe Fluent Icons", FontOr("Segoe MDL2 Assets", "")); return f; }
        public const char IconRun = '', IconClock = '', IconWarn = '', IconFail = '', IconGauge = '',
                          IconChart = '', IconCheck = '', IconSync = '', IconMore = '';

        // The card's headline: 1 verdict for the whole of CI, the worst thing first. level: 0 fine, 1 warn, 2 crit,
        // -1 no data yet (drawn in sub text). Loading and unreadable data never read as "all quiet".
        public static string Verdict(Snapshot s, Config cfg, DateTime now, out int level)
        {
            level = -1;
            bool anyOk = s.Accounts.Count == 0;
            foreach (AccountHealth a in s.Accounts) if (a.Ok) anyOk = true;
            if (!anyOk) { level = 2; return "Can't read GitHub"; }
            if (s.TakenUtc == DateTime.MinValue) return "Reading GitHub…";
            if ((now - s.TakenUtc).TotalSeconds > Math.Max(180, cfg.PollSeconds * 4)) { level = 2; return "No fresh data · updated " + Model.Elapsed(now - s.TakenUtc) + " ago"; }
            int stuck = 0;
            foreach (JobRow j in s.Jobs) if (j.Running && j.StartedUtc != DateTime.MinValue && RunLevel(now - j.StartedUtc) >= 2) stuck++;
            if (stuck > 0) { level = 2; return Model.Count(stuck, "job may be stuck", "jobs may be stuck"); }
            int ql = s.QueuedCount == 0 || s.OldestQueuedUtc == DateTime.MinValue ? 0 : Model.QueueLevel(s.OldestQueuedUtc, now, cfg.QueueWarnMinutes, cfg.QueueCritMinutes);
            string oldest = s.OldestQueuedUtc == DateTime.MinValue ? "" : " · oldest " + Model.Elapsed(now - s.OldestQueuedUtc);
            if (ql >= 2) { level = 2; return "Queue backing up" + oldest; }
            if (ql == 1) { level = 1; return "Queue growing" + oldest; }
            level = 0;
            if (s.RunningCount > 0)
            {
                int busy = 0; foreach (MachineView m in s.Machines) if (m.Jobs.Count > 0) busy++;
                return "CI is moving · " + Model.Count(s.RunningCount, "job", "jobs") + " on " + Model.Count(busy, "machine", "machines");
            }
            return s.QueuedCount > 0 ? "Runs queued · " + Model.Count(s.QueuedCount, "run", "runs") : "All quiet · nothing running or queued";
        }

        // Draws the card at most maxHeight pixels tall; rows that don't fit collapse into "+N more".
        public static Bitmap Card(Snapshot s, Config cfg, Palette p, float scale, bool pinned, DateTime now, int maxHeight, List<CardLink> links)
        {
            return Card(s, cfg, p, scale, pinned, now, maxHeight, links, "");
        }

        // notice: a quiet line under the header, e.g. "Alerts snoozed until today 21:30"; "" for none.
        public static Bitmap Card(Snapshot s, Config cfg, Palette p, float scale, bool pinned, DateTime now, int maxHeight, List<CardLink> links, string notice)
        {
            return Card(s, cfg, p, scale, pinned, now, maxHeight, links, notice, null);
        }

        // trend: the last 15 days from history.txt (oldest first); null = no "Last 15 days" section. At the minimum width.
        public static Bitmap Card(Snapshot s, Config cfg, Palette p, float scale, bool pinned, DateTime now, int maxHeight, List<CardLink> links, string notice, List<TrendDay> trend)
        {
            return Card(s, cfg, p, scale, pinned, now, maxHeight, links, notice, trend, null, (int)Math.Round(NarrowCardW * scale), null);
        }

        // failures: the newest failed runs (AddFailures), null = no "Recent failures" section; bodyWidth: the card's width
        // in pixels without its shadow margin (CardBodyWidth); info: filled with what was laid out, or null. As tall as its
        // content, up to maxHeight (shadow margin included).
        public static Bitmap Card(Snapshot s, Config cfg, Palette p, float scale, bool pinned, DateTime now, int maxHeight, List<CardLink> links,
                                  string notice, List<TrendDay> trend, List<FinishedRun> failures, int bodyWidth, CardInfo info)
        {
            return Card(s, cfg, p, scale, pinned, now, maxHeight, links, notice, trend, failures, bodyWidth, info, 0);
        }

        // bodyHeight: the visible card's exact height in pixels without its shadow margin (CardBodyHeight); 0 = as tall as
        // its content, up to maxHeight. A fixed-height card ignores maxHeight: the "Last 15 days" chart grows into its
        // column's spare room, what is still left sits at the bottom of the columns, and the footer stays at the bottom.
        public static Bitmap Card(Snapshot s, Config cfg, Palette p, float scale, bool pinned, DateTime now, int maxHeight, List<CardLink> links,
                                  string notice, List<TrendDay> trend, List<FinishedRun> failures, int bodyWidth, CardInfo info, int bodyHeight)
        {
            return Card(s, cfg, p, scale, pinned, now, maxHeight, links, notice, trend, failures, null, bodyWidth, info, bodyHeight);
        }

        // completed: every run that finished in the last 24 hours (AddCompleted), null or empty = no "Completed (24 h)"
        // section. It comes after Recent failures in the same column and gets only the room the other sections leave:
        // as many rows as fit, then "+N more".
        public static Bitmap Card(Snapshot s, Config cfg, Palette p, float scale, bool pinned, DateTime now, int maxHeight, List<CardLink> links,
                                  string notice, List<TrendDay> trend, List<FinishedRun> failures, List<FinishedRun> completed, int bodyWidth, CardInfo info, int bodyHeight)
        {
            float sc = scale * CardZoom, m = CardMargin * scale, pad = Pad * sc, padV = PadV * sc;   // wide sides for the panels to bleed into; the top and bottom stay 16; the shadow margin is not zoomed
            float bodyW = Math.Max(240 * sc, bodyWidth), w = bodyW + 2 * m;
            float x0 = m + pad, full = bodyW - 2 * pad;
            bool two = TwoColumns(bodyW, sc), three = two && ThreeColumns(bodyW, sc);
            int cols = three ? 3 : two ? 2 : 1;
            float colW = (full - (cols - 1) * ColGap * sc) / cols;
            float xL = x0, xR = two ? x0 + colW + ColGap * sc : x0, xM = xR;
            if (three) xR = x0 + 2 * (colW + ColGap * sc);
            CardFonts f = new CardFonts(sc);
            f.HeadColor = p.Text;
            try
            {
                List<Line> top = new List<Line>(), left = new List<Line>(), mid = new List<Line>(), right = new List<Line>(), foot = new List<Line>();
                List<CardLink> pending = new List<CardLink>();
                float gap = SecGap * sc, rowH = JobRowH * sc, listH = ListRowH * sc, moreH = MoreH * sc, headH = SecHeadH * sc;

                // Header: title, counts, freshness (full width).
                int running = s.RunningCount, queued = s.QueuedCount;
                bool known = s.TakenUtc != DateTime.MinValue;
                if (known && s.Accounts.Count > 0) { known = false; foreach (AccountHealth a in s.Accounts) if (a.Ok) known = true; }
                // The headline: an icon tile in the verdict's colour and 1 verdict line; the counts as chips on the right.
                int vlevel;
                string verdict = Verdict(s, cfg, now, out vlevel);
                AddLine(top, TitleH * sc, delegate(Graphics g, float y)
                {
                    Color vc = vlevel < 0 ? p.SubText : p.Level(vlevel == 0 ? 0 : vlevel);
                    if (vlevel == 0) vc = p.Run;
                    char glyph = vlevel < 0 ? IconSync : vlevel >= 2 ? IconWarn : vlevel == 1 ? IconClock : running > 0 ? IconRun : IconCheck;
                    RectangleF tile = new RectangleF(x0, y + 4 * sc, 32 * sc, 32 * sc);
                    IconTileDraw(g, tile, glyph, vc, sc, 13f);
                    float chipsW = 0;
                    if (known)   // loading or no account can read: counts would look like real zeros
                    {
                        string q = Model.Count(queued, "queued", "queued");
                        string r = Model.Count(running, "running", "running");
                        float qx = x0 + full;
                        SizeF qs = g.MeasureString(q, f.Head);
                        Chip(g, q, f.Head, queued == 0 ? p.SubText : p.Queue, p, new RectangleF(qx - qs.Width - 20 * sc, y + 6 * sc, qs.Width + 20 * sc, 28 * sc), sc);
                        SizeF rs = g.MeasureString(r, f.Head);
                        Chip(g, r, f.Head, running == 0 ? p.SubText : p.Run, p, new RectangleF(qx - qs.Width - rs.Width - 48 * sc, y + 6 * sc, rs.Width + 20 * sc, 28 * sc), sc);
                        chipsW = qs.Width + rs.Width + 56 * sc;
                    }
                    float tx = tile.Right + 12 * sc, vw = Math.Max(1f, x0 + full - chipsW - tx);
                    // The verdict is never cut: past its room it drops its " · detail" (the Waiting heading keeps the oldest
                    // wait), then steps down to the heading size.
                    string vt = verdict; Font vf = f.Title;
                    if (g.MeasureString(vt, vf).Width > vw && vt.IndexOf(" · ", StringComparison.Ordinal) > 0) vt = vt.Substring(0, vt.IndexOf(" · ", StringComparison.Ordinal));
                    if (g.MeasureString(vt, vf).Width > vw) vf = f.Head;
                    Text(g, vt, vf, vlevel < 0 ? p.SubText : p.Text, new RectangleF(tx, y, vw, 40 * sc), StringAlignment.Near, StringAlignment.Center);
                });
                string sub = SubLine(s, known, now);
                float subX = x0 + 44 * sc;   // under the verdict, past its icon tile
                AddLine(top, SubH * sc, delegate(Graphics g, float y) { Text(g, sub, f.Sub, p.SubText, new RectangleF(subX, y, x0 + full - subX, 24 * sc), StringAlignment.Near, StringAlignment.Center); });
                if (!string.IsNullOrEmpty(notice))
                    AddLine(top, SubH * sc, delegate(Graphics g, float y) { Text(g, notice, f.Sub, p.SubText, new RectangleF(subX, y, x0 + full - subX, 24 * sc), StringAlignment.Near, StringAlignment.Center); });

                // Problems: an account that can't read, a note from the budget, a bad config file.
                List<string> problems = new List<string>();
                if (cfg.Error.Length > 0) problems.Add(cfg.Error);
                foreach (AccountHealth a in s.Accounts) if (!a.Ok) problems.Add(a.Name + ": " + a.Error);
                if (s.Note.Length > 0) problems.Add(s.Note);
                foreach (string pr in problems)
                {
                    string txt = pr;
                    AddLine(top, ProblemH * sc, delegate(Graphics g, float y)
                    {
                        RectangleF box = new RectangleF(x0, y + 3 * sc, full, 30 * sc);
                        using (GraphicsPath bp = Round(box, 6 * sc))
                        using (SolidBrush bb = new SolidBrush(Color.FromArgb(p.Dark ? 40 : 26, Palette.TintSource(p.Crit)))) g.FillPath(bb, bp);
                        Text(g, txt, f.Sub, p.Dark ? p.Text : p.Crit, new RectangleF(box.X + 10 * sc, box.Y, box.Width - 20 * sc, box.Height), StringAlignment.Near, StringAlignment.Center);
                    });
                }
                AddLine(top, 4 * sc, null);

                // The data each section needs.
                List<MachineView> busy = new List<MachineView>(), rest = new List<MachineView>();
                foreach (MachineView mv in s.Machines) if (mv.Jobs.Count > 0) busy.Add(mv); else rest.Add(mv);
                List<QueueRow> qs2 = s.Queues;
                int waitingJobs = 0;
                Dictionary<string, int> waitLabels = new Dictionary<string, int>();
                foreach (JobRow j in s.Jobs) if (!j.Running) { waitingJobs++; string k = j.Labels.Length > 0 ? j.Labels : "any runner"; int c; waitLabels.TryGetValue(k, out c); waitLabels[k] = c + 1; }
                bool anyOk = false; foreach (AccountHealth a in s.Accounts) if (a.Ok) anyOk = true;
                bool showRunning = known, showQueue = known;
                int qCount = qs2.Count, fCount = failures == null ? 0 : failures.Count;
                bool hasTrend = HasTrend(trend);
                // 2 columns with nothing running: the API budget and the chart move under "Nothing running", so the Running
                // column is not a tall empty panel beside a full one.
                bool chartLeft = two && !three && showRunning && busy.Count == 0 && qs2.Count + (failures == null ? 0 : failures.Count) >= ChartLeftRows;

                float footH = FootH * sc, topH = Sum(top);
                bool fixedH = bodyHeight > 0;
                float avail = (fixedH ? bodyHeight : maxHeight - 2 * m) - 2 * padV - topH - footH;
                float chipsH = rest.Count > 0 ? ChipsH * sc : 0;
                // The right-hand sections (under the jobs in 1 column). Each starts with a gap, except the first in a column.
                bool queueFirst = two;
                Func<int, float> queueH = delegate(int qn)
                {
                    if (!showQueue) return 0f;
                    // With 0 rows the section is its heading alone: the verdict (count, oldest wait) is in the heading.
                    float h = (queueFirst ? 0 : gap) + headH;
                    if (qn > 0) h += qn * listH + (qn < qCount ? moreH : 0);
                    if (waitingJobs > 0 && (qn > 0 || qCount == 0)) h += listH;
                    return h;
                };
                bool failMid = false;   // 3 columns: Recent failures sits under Waiting (set in the height sharing below)
                Func<int, float> failH = delegate(int fn)
                {
                    if (failures == null) return 0f;
                    float h = ((!three || failMid) && (showQueue || !queueFirst) ? gap : 0) + headH;   // 3 columns: Recent failures may head the right column
                    if (fn > 0) h += fn * listH + (fn < fCount ? moreH : 0);
                    return h;
                };
                int meters = Math.Max(1, s.Accounts.Count);
                float meterH = gap + meters * MeterH * sc;
                // The chart has up to 3 heights; a short card takes a lower one before Waiting or Recent failures go under 3 rows.
                int trendStep = 0, trendSteps = TrendSteps(two);
                Func<float> fixedRf = delegate()
                {
                    return meterH + (trend == null ? 0 : gap + TrendSectionH(two, hasTrend, trendStep) * sc);
                };
                float fixedR = fixedRf();
                int minQ = Math.Min(MinListRows, qCount), minF = Math.Min(MinListRows, fCount);

                // Running jobs need: the section heading, each busy machine's heading and rows, the idle chips.
                float needJobs = 0;
                if (showRunning)
                {
                    needJobs = headH + chipsH + (busy.Count == 0 ? NothingH * sc : 0);
                    foreach (MachineView mv in busy) needJobs += (MachHeadH + MachTail + MachGap) * sc + mv.Jobs.Count * rowH;
                }
                // Share the height. The API meters and the 15-day chart always stay, and every section keeps its heading.
                // 2 columns: the jobs have the left column; on the right the longer of queue and failures loses a row at a
                // time. 1 column: job rows first, then queue rows, then failure rows in what is left.
                int qn2 = qCount, fn2 = fCount;
                float leftRoom;
                if (three)
                {
                    // Waiting in the middle, with Recent failures under it when both fit whole; else Recent failures heads the
                    // right column, above the meters and the chart.
                    leftRoom = avail;
                    failMid = queueH(qCount) + gap + failH(fCount) <= avail;
                    if (failMid)
                    {
                        qn2 = qCount; fn2 = fCount;
                        while (trendStep < trendSteps - 1 && fixedR > avail) { trendStep++; fixedR = fixedRf(); }
                    }
                    else
                    {
                        while (fn2 > minF && failH(fn2) + fixedR > avail) fn2--;
                        while (trendStep < trendSteps - 1 && failH(fn2) + fixedR > avail) { trendStep++; fixedR = fixedRf(); }
                        while (fn2 > 0 && failH(fn2) + fixedR > avail) fn2--;
                        while (qn2 > 0 && queueH(qn2) > avail) qn2--;
                    }
                }
                else if (chartLeft)
                {
                    while (trendStep < trendSteps - 1 && needJobs + fixedR > avail) { trendStep++; fixedR = fixedRf(); }
                    leftRoom = Math.Max(0f, avail - fixedR);
                    while (queueH(qn2) + failH(fn2) > avail && (qn2 > 0 || fn2 > 0))
                    {
                        if (qn2 > minQ || fn2 > minF) { if (qn2 > minQ && (qn2 >= fn2 || fn2 <= minF)) qn2--; else fn2--; }
                        else if (qn2 > 0 && qn2 >= fn2) qn2--; else fn2--;
                    }
                }
                else if (two)
                {
                    leftRoom = avail;
                    // Rows above 3 go first (the longer list first), then the chart gets lower, then rows under 3.
                    while (queueH(qn2) + failH(fn2) + fixedR > avail && (qn2 > 0 || fn2 > 0))
                    {
                        if (qn2 > minQ || fn2 > minF) { if (qn2 > minQ && (qn2 >= fn2 || fn2 <= minF)) qn2--; else fn2--; }
                        else if (trendStep < trendSteps - 1) { trendStep++; fixedR = fixedRf(); }
                        else if (qn2 > 0 && qn2 >= fn2) qn2--; else fn2--;
                    }
                }
                else
                {
                    // The chart gets lower while the jobs and at least 3 rows of each list don't fit.
                    while (trendStep < trendSteps - 1 && needJobs + queueH(minQ) + failH(minF) + fixedR > avail) { trendStep++; fixedR = fixedRf(); }
                    float budget = avail - fixedR;
                    leftRoom = Math.Max(0f, Math.Min(needJobs, budget - queueH(minQ) - failH(minF)));
                    float restRoom = budget - leftRoom;
                    qn2 = qCount; while (qn2 > minQ && queueH(qn2) + failH(minF) > restRoom) qn2--;
                    fn2 = fCount; while (fn2 > minF && queueH(qn2) + failH(fn2) > restRoom) fn2--;
                    while (queueH(qn2) + failH(fn2) > restRoom && (qn2 > 0 || fn2 > 0)) { if (qn2 > 0 && qn2 >= fn2) qn2--; else fn2--; }
                    leftRoom = Math.Max(leftRoom, budget - queueH(qn2) - failH(fn2));
                }

                // Running: machines and their job rows in what is left; machines that don't fit even without rows go into
                // 1 "+N more machines" line.
                List<MachineView> unshown = new List<MachineView>();
                Dictionary<MachineView, int> quota = new Dictionary<MachineView, int>();
                if (showRunning)
                {
                    float perMachine = (MachHeadH + MachTail + MachGap + MoreH) * sc;
                    float room = leftRoom - headH - chipsH;
                    // Each machine shown gets at least 1 job row; only when not even 1 fits so, headings alone.
                    int fit = FitCount(busy.Count, room, perMachine + rowH, moreH);
                    if (fit == 0) fit = FitCount(busy.Count, room, perMachine, moreH);
                    if (fit < busy.Count) { unshown = busy.GetRange(fit, busy.Count - fit); busy = busy.GetRange(0, fit); }
                    float availRows = room - busy.Count * perMachine - (unshown.Count > 0 ? moreH : 0);
                    int rowsAllowed = Math.Max(0, (int)(availRows / rowH));
                    // 1 row per busy machine in order while they last, then the rest round by round.
                    int leftRows = rowsAllowed;
                    foreach (MachineView mv in busy) { quota[mv] = leftRows > 0 ? 1 : 0; if (leftRows > 0) leftRows--; }
                    bool more = true;
                    while (leftRows > 0 && more)
                    {
                        more = false;
                        foreach (MachineView mv in busy) if (leftRows > 0 && quota[mv] < mv.Jobs.Count) { quota[mv]++; leftRows--; more = true; }
                    }
                }
                int jobRows = 0, pid = 0;   // pid: the panel the next lines belong to (0 = none)

                if (showRunning)
                {
                    int busyAll = busy.Count + unshown.Count;
                    string rt = busyAll == 0 ? "nothing running" : Model.Count(running, "job", "jobs") + " on " + Model.Count(busyAll, "machine", "machines");
                    AddLine(left, headH, delegate(Graphics g, float y) { SectionHead(g, "Running", p.Run, rt, p.SubText, f, sc, xL, y, colW, IconRun); });
                    if (busy.Count == 0 && unshown.Count == 0 && anyOk)
                        AddLine(left, NothingH * sc, delegate(Graphics g, float y)
                        {
                            Text(g, "Nothing running right now.", f.Head, p.SubText, new RectangleF(xL, y, colW, 40 * sc), StringAlignment.Center, StringAlignment.Center);
                        }, ++pid);
                }
                foreach (MachineView mv in busy)
                {
                    MachineView mm = mv;
                    int mp = ++pid;   // 1 panel per machine: the owner's "1 block each"
                    AddLine(left, MachHeadH * sc, delegate(Graphics g, float y)
                    {
                        string code = mm.Code;
                        SizeF cs = g.MeasureString(code, f.Chip);
                        RectangleF badge = new RectangleF(xL, y + 6 * sc, Math.Max(32 * sc, cs.Width + 12 * sc), 22 * sc);
                        using (GraphicsPath bp = Round(badge, 6 * sc))
                        using (SolidBrush bb = new SolidBrush(Color.FromArgb(p.Dark ? 48 : 30, p.Run))) g.FillPath(bb, bp);
                        Text(g, code, f.Chip, p.Run, badge, StringAlignment.Center, StringAlignment.Center);
                        float nx = badge.Right + 8 * sc;
                        Text(g, mm.Name, f.Head, p.Text, new RectangleF(nx, y, colW * 0.5f, MachHeadH * sc), StringAlignment.Near, StringAlignment.Center);
                        string rr = Model.Count(mm.Jobs.Count, "job", "jobs");
                        if (mm.RunnersTotal > 0) rr += " · " + mm.RunnersOnline.ToString(Inv) + "/" + mm.RunnersTotal.ToString(Inv) + " runners online";
                        Text(g, rr, f.Sub, p.SubText, new RectangleF(xL + colW * 0.4f, y, colW * 0.6f, MachHeadH * sc), StringAlignment.Far, StringAlignment.Center);
                    }, mp);
                    int n = quota[mv];
                    for (int i = 0; i < Math.Min(n, mv.Jobs.Count); i++)
                    {
                        JobRow j = mv.Jobs[i];
                        CardLink link = new CardLink(); link.Target = j.Url; pending.Add(link);
                        jobRows++;
                        AddLine(left, rowH, delegate(Graphics g, float y) { DrawJob(g, j, p, sc, xL, y, colW, rowH, now, f); link.Rect = new RectangleF(xL - 6 * sc, y, colW + 12 * sc, rowH); }, mp);
                    }
                    int hidden = mv.Jobs.Count - n;
                    if (hidden > 0)
                    {
                        CardLink link = new CardLink(); link.Target = "action:showall"; pending.Add(link);
                        AddLine(left, moreH, delegate(Graphics g, float y)
                        {
                            Text(g, MoreJobsText(hidden, n, mm.Name), f.Sub, p.Link, new RectangleF(xL + 16 * sc, y, colW - 16 * sc, 22 * sc), StringAlignment.Near, StringAlignment.Center);
                            link.Rect = new RectangleF(xL, y, colW, moreH);
                        }, mp);
                    }
                    AddLine(left, MachTail * sc, null, mp);
                    AddLine(left, MachGap * sc, null);
                }
                if (unshown.Count > 0)
                {
                    int jobsUnshown = 0; foreach (MachineView mv in unshown) jobsUnshown += mv.Jobs.Count;
                    string t = "+" + Model.Count(unshown.Count, "more machine", "more machines") + " with " + Model.Count(jobsUnshown, "job", "jobs");
                    CardLink link = new CardLink(); link.Target = "action:showall"; pending.Add(link);
                    AddLine(left, moreH, delegate(Graphics g, float y)
                    {
                        Text(g, t, f.Sub, p.Link, new RectangleF(xL, y, colW, 22 * sc), StringAlignment.Near, StringAlignment.Center);
                        link.Rect = new RectangleF(xL, y, colW, moreH);
                    });
                }

                // Machines with nothing running: 1 line of chips.
                if (showRunning && rest.Count > 0)
                {
                    AddLine(left, chipsH, delegate(Graphics g, float y)
                    {
                        float x = xL;
                        string lab = "No jobs:";
                        SizeF ls = g.MeasureString(lab, f.Sub);
                        Text(g, lab, f.Sub, p.SubText, new RectangleF(x, y, ls.Width + 4 * sc, 30 * sc), StringAlignment.Near, StringAlignment.Center);
                        x += ls.Width + 6 * sc;
                        string[] labels = new string[rest.Count];
                        float[] widths = new float[rest.Count];
                        for (int i = 0; i < rest.Count; i++)
                        {
                            MachineView mv0 = rest[i];
                            labels[i] = mv0.Code + (mv0.State == MachineState.Offline ? " offline" : mv0.State == MachineState.Idle ? " idle" : "");
                            widths[i] = g.MeasureString(labels[i], f.Chip).Width + 12 * sc;
                        }
                        Graphics gm = g;
                        int shown = ChipsFit(widths, x, xL + colW, 6 * sc, delegate(int rem) { return gm.MeasureString("+" + rem.ToString(Inv), f.Chip).Width + 6 * sc; });
                        for (int i = 0; i < shown; i++)
                        {
                            MachineView mv = rest[i];
                            RectangleF chip = new RectangleF(x, y + 5 * sc, widths[i], 22 * sc);
                            using (GraphicsPath cp = Round(chip, 6 * sc))
                            {
                                if (mv.State == MachineState.Offline) using (Pen pen = new Pen(p.Off, Math.Max(1f, sc))) { pen.DashStyle = DashStyle.Dash; g.DrawPath(pen, cp); }
                                else using (SolidBrush cb = new SolidBrush(p.CellBg)) g.FillPath(cb, cp);
                                Text(g, labels[i], f.Chip, ChipInk(p.SubText, mv.State == MachineState.Offline ? Color.Transparent : p.CellBg, p), chip, StringAlignment.Center, StringAlignment.Center);
                            }
                            x = chip.Right + 6 * sc;
                        }
                        if (shown < rest.Count)
                            Text(g, "+" + (rest.Count - shown).ToString(Inv), f.Chip, p.SubText, new RectangleF(x, y + 5 * sc, Math.Max(1f, xL + colW - x), 22 * sc), StringAlignment.Near, StringAlignment.Center);
                    });
                }

                // The right column (in 1 column: under the jobs).
                List<Line> rc = three ? mid : two ? right : left;
                float xr = three ? xM : two ? xR : xL;
                // The meters and the chart: their own column in 3 columns, under "Nothing running" when chartLeft.
                List<Line> rm = three ? right : chartLeft ? left : rc;
                float xm = three ? xR : chartLeft ? xL : xr;

                // Waiting: count and oldest wait per repo, the longest wait first.
                int queueRows = 0;
                if (showQueue)
                {
                    if (!queueFirst) AddLine(rc, gap, null);
                    DateTime o = s.OldestQueuedUtc;
                    string wr = queued == 0 && waitingJobs == 0 ? "nothing queued"
                        : Model.Count(queued, "run queued", "runs queued") + (qn2 == 0 && qCount > 0 ? " in " + Model.Count(qCount, "repo", "repos") : "") + (o != DateTime.MinValue ? " · oldest " + Model.Elapsed(now - o) : "");
                    int wp = ++pid;
                    AddLine(rc, headH, delegate(Graphics g, float y) { SectionHead(g, "Waiting", p.Queue, wr, p.SubText, f, sc, xr, y, colW, IconClock); }, wp);
                    for (int i = 0; i < Math.Min(qn2, qCount); i++)
                    {
                        QueueRow qr = qs2[i];
                        CardLink link = new CardLink(); link.Target = qr.Url; pending.Add(link);
                        queueRows++;
                        AddLine(rc, listH, delegate(Graphics g, float y)
                        {
                            int lv = Model.QueueLevel(qr.OldestUtc, now, cfg.QueueWarnMinutes, cfg.QueueCritMinutes);
                            Color c = lv >= 2 ? p.Crit : lv == 1 ? p.Queue : p.SubText;
                            using (SolidBrush d = new SolidBrush(p.Accent(qr.Repo))) g.FillEllipse(d, xr + 1 * sc, y + 10 * sc, 8 * sc, 8 * sc);
                            // The count and oldest wait are measured and kept whole; the repo name takes the rest.
                            string r = qr.Count.ToString("N0", Inv) + " queued" + (qr.OldestUtc == DateTime.MinValue ? "" : " · oldest " + Model.Elapsed(now - qr.OldestUtc));
                            float rw = Math.Min(colW - 16 * sc - 60 * sc, g.MeasureString(r, f.Sub).Width + 6 * sc);
                            Text(g, qr.RepoShort, f.Row, p.Text, new RectangleF(xr + 16 * sc, y, colW - 16 * sc - rw - 8 * sc, listH), StringAlignment.Near, StringAlignment.Center);
                            Text(g, r, f.Sub, c, new RectangleF(xr + colW - rw, y, rw, listH), StringAlignment.Far, StringAlignment.Center);
                            link.Rect = new RectangleF(xr - 6 * sc, y, colW + 12 * sc, listH);
                        }, wp);
                    }
                    if (qn2 > 0 && qn2 < qCount)
                    {
                        int others = 0; for (int i = qn2; i < qCount; i++) others += qs2[i].Count;
                        string t = "+" + Model.Count(qCount - qn2, "more repo", "more repos") + " (" + others.ToString("N0", Inv) + " queued)";
                        AddLine(rc, moreH, delegate(Graphics g, float y) { Text(g, t, f.Sub, p.SubText, new RectangleF(xr + 16 * sc, y, colW - 16 * sc, 22 * sc), StringAlignment.Near, StringAlignment.Center); }, wp);
                    }
                    if (waitingJobs > 0 && (qn2 > 0 || qCount == 0))
                    {
                        List<string> parts = new List<string>();
                        foreach (KeyValuePair<string, int> kv in waitLabels) parts.Add(waitLabels.Count == 1 ? kv.Key : kv.Key + " (" + kv.Value.ToString(Inv) + ")");
                        string t = Model.Count(waitingJobs, "job waits", "jobs wait") + " for a runner: " + string.Join(", ", parts.ToArray());
                        AddLine(rc, listH, delegate(Graphics g, float y) { Text(g, t, f.Sub, p.Queue, new RectangleF(xr + 16 * sc, y, colW - 16 * sc, listH), StringAlignment.Near, StringAlignment.Center); }, wp);
                    }
                }

                // Recent failures: the last failed runs, the newest first, each opens its run on GitHub.
                int failRows = 0;
                List<Line> fc = three && !failMid ? right : rc;
                float xf = three && !failMid ? xR : xr;
                if (failures != null)
                {
                    if (fc.Count > 0 || !queueFirst) AddLine(fc, gap, null);
                    DateTime newest = fCount > 0 ? failures[0].CompletedUtc : DateTime.MinValue;
                    string fr = fCount == 0 ? "none since start"
                        : "last " + Model.Count(fCount, "run", "runs") + (fn2 == 0 && newest != DateTime.MinValue ? " · newest " + Model.Elapsed(now - newest) + " ago" : "");
                    int fp = ++pid;
                    AddLine(fc, headH, delegate(Graphics g, float y) { SectionHead(g, "Recent failures", p.Crit, fr, p.SubText, f, sc, xf, y, colW, IconWarn); }, fp);
                    for (int i = 0; i < Math.Min(fn2, fCount); i++)
                    {
                        FinishedRun run = failures[i];
                        CardLink link = new CardLink(); link.Target = run.Url; pending.Add(link);
                        failRows++;
                        AddLine(fc, listH, delegate(Graphics g, float y) { DrawFailure(g, run, p, sc, xf, y, colW, listH, now, f); link.Rect = new RectangleF(xf - 6 * sc, y, colW + 12 * sc, listH); }, fp);
                    }
                    if (fn2 > 0 && fn2 < fCount)
                    {
                        string t = "+" + Model.Count(fCount - fn2, "more failed run", "more failed runs");
                        AddLine(fc, moreH, delegate(Graphics g, float y) { Text(g, t, f.Sub, p.SubText, new RectangleF(xf + 16 * sc, y, colW - 16 * sc, 22 * sc), StringAlignment.Near, StringAlignment.Center); }, fp);
                    }
                }

                // Completed (24 h): every run that finished in the last 24 hours, the newest first, each with its result
                // chip; each opens its run on GitHub. The last list on the card: it takes only the room a column has left
                // once every other section is placed (the meters and the chart included when they share the column), so
                // it never takes a row from them; as many rows as fit, then "+N more". It goes under Recent failures when
                // 3 rows fit there, else into the column with the most room (Running's, under its idle chips); with no
                // room for its heading anywhere, no section.
                int doneRows = 0;
                bool doneShown = false;
                int dCount = completed == null ? 0 : completed.Count;
                if (dCount > 0)
                {
                    List<List<Line>> cands = new List<List<Line>>();
                    List<float> candX = new List<float>();
                    cands.Add(fc); candX.Add(xf);
                    if (left != fc) { cands.Add(left); candX.Add(xL); }
                    if (three && mid != fc) { cands.Add(mid); candX.Add(xM); }
                    int best = -1, bestRows = -1;
                    float bestRoom = 0;
                    for (int ci2 = 0; ci2 < cands.Count; ci2++)
                    {
                        List<Line> col = cands[ci2];
                        float r0 = avail - Sum(col) - (rm == col ? fixedR : 0f) - (col.Count > 0 ? gap : 0f) - headH;
                        if (r0 < 0) continue;
                        int n0 = FitCount(dCount, r0, listH, moreH);
                        if (ci2 == 0 && n0 >= Math.Min(MinListRows, dCount)) { best = 0; bestRoom = r0; break; }
                        if (n0 > bestRows) { best = ci2; bestRows = n0; bestRoom = r0; }
                    }
                    if (best >= 0)
                    {
                        List<Line> dc = cands[best];
                        float xd = candX[best], room = bestRoom;
                        doneShown = true;
                        int dn = FitCount(dCount, room, listH, moreH);
                        if (dc.Count > 0) AddLine(dc, gap, null);
                        int passed = 0; foreach (FinishedRun r in completed) if (r.Conclusion == "success") passed++;
                        string dr = Model.Count(dCount, "run", "runs") + " · " + passed.ToString(Inv) + " passed"
                            + (dn == 0 && completed[0].CompletedUtc != DateTime.MinValue ? " · newest " + Model.Elapsed(now - completed[0].CompletedUtc) + " ago" : "");
                        int dp = ++pid;
                        AddLine(dc, headH, delegate(Graphics g, float y) { SectionHead(g, "Completed (24 h)", p.Run, dr, p.SubText, f, sc, xd, y, colW, IconCheck); }, dp);
                        for (int i = 0; i < dn; i++)
                        {
                            FinishedRun run = completed[i];
                            CardLink link = new CardLink(); link.Target = run.Url; pending.Add(link);
                            doneRows++;
                            AddLine(dc, listH, delegate(Graphics g, float y) { DrawCompleted(g, run, p, sc, xd, y, colW, listH, now, f); link.Rect = new RectangleF(xd - 6 * sc, y, colW + 12 * sc, listH); }, dp);
                        }
                        if (dn > 0 && dn < dCount)
                        {
                            string t = "+" + Model.Count(dCount - dn, "more completed run", "more completed runs");
                            AddLine(dc, moreH, delegate(Graphics g, float y) { Text(g, t, f.Sub, p.SubText, new RectangleF(xd + 16 * sc, y, colW - 16 * sc, 22 * sc), StringAlignment.Near, StringAlignment.Center); }, dp);
                        }
                    }
                }

                // API budget: 1 meter per account, coloured by the collector's own slow-down and pause limits.
                if (rm.Count > 0 || !three) AddLine(rm, gap, null);
                List<AccountHealth> accts = s.Accounts;
                int ap = ++pid;
                if (accts.Count == 0)
                    AddLine(rm, MeterH * sc, delegate(Graphics g, float y) { Text(g, "API budget: not read yet", f.Sub, p.SubText, new RectangleF(xm, y, colW, MeterH * sc), StringAlignment.Near, StringAlignment.Center); }, ap);
                foreach (AccountHealth a in accts)
                {
                    AccountHealth acc = a;
                    AddLine(rm, MeterH * sc, delegate(Graphics g, float y) { DrawMeter(g, acc, p, sc, xm, y, colW, MeterH * sc, f, accts.Count > 1); }, ap);
                }

                // Last 15 days: always shown when the history is passed in, larger in 2 columns; on a fixed-height card the
                // chart takes its column's spare room.
                float trendPx = 0;
                if (trend != null)
                {
                    AddLine(rm, gap, null);
                    List<TrendDay> td = trend;
                    float th = TrendSectionH(two, hasTrend, trendStep) * sc;
                    if (fixedH && hasTrend) th = Math.Max(th, avail - Sum(rm));
                    trendPx = th;
                    AddLine(rm, th, delegate(Graphics g, float y)
                    {
                        if (hasTrend) DrawTrend(g, td, p, sc, xm, y, colW, th - 92 * sc, f);
                        else
                        {
                            SectionHead(g, "Last 15 days", p.Link, "", p.SubText, f, sc, xm, y, colW, IconChart);
                            Text(g, "No jobs ended yet: the chart fills in as jobs finish.", f.Sub, p.SubText, new RectangleF(xm + 16 * sc, y + headH, colW - 16 * sc, listH), StringAlignment.Near, StringAlignment.Center);
                        }
                    }, ++pid);
                }

                // Footer: Show all and the pin state (full width).
                CardLink all = new CardLink(); all.Target = "action:showall"; pending.Add(all);
                AddLine(foot, footH, delegate(Graphics g, float y)
                {
                    using (Pen sp = new Pen(p.Sep, 1f)) g.DrawLine(sp, x0 - PanelBleed * sc, y + 8 * sc, x0 + full + PanelBleed * sc, y + 8 * sc);
                    string t = known ? "Show all (" + Model.Count(s.Jobs.Count, "job", "jobs") + ")" : "Show all";
                    SizeF ts = g.MeasureString(t, f.Head);
                    Text(g, t, f.Head, p.Link, new RectangleF(x0, y + 8 * sc, ts.Width + 4 * sc, footH - 8 * sc), StringAlignment.Near, StringAlignment.Center);
                    string icons = IconFont();
                    float more = 0;
                    if (icons.Length > 0)
                        using (Font gf = new Font(icons, 9f * sc, FontStyle.Regular, GraphicsUnit.Point))
                        { Text(g, IconMore.ToString(), gf, p.Link, new RectangleF(x0 + ts.Width, y + 9 * sc, 16 * sc, footH - 8 * sc), StringAlignment.Center, StringAlignment.Center); more = 16 * sc; }
                    all.Rect = new RectangleF(x0 - 4 * sc, y + 8 * sc, ts.Width + more + 12 * sc, footH - 8 * sc);
                    string pin = CloseHint;
                    Text(g, pin, f.Sub, p.SubText, new RectangleF(x0 + ts.Width + 10 * sc, y + 8 * sc, full - ts.Width - 10 * sc, footH - 8 * sc), StringAlignment.Far, StringAlignment.Center);
                });

                float bodyH = two ? Math.Max(Sum(left), Math.Max(Sum(mid), Sum(right))) : Sum(left), overflow = 0;
                // A fixed-height card: the columns get exactly the room between the header and the footer; content that
                // still does not fit is clipped there (the layout above shares the room, so this is only a tiny screen).
                if (fixedH) { overflow = Math.Max(0f, bodyH - Math.Max(0f, avail)); bodyH = Math.Max(0f, avail); }
                int hgt = fixedH ? (int)Math.Ceiling(bodyHeight + 2 * m) : (int)Math.Ceiling(topH + bodyH + footH + 2 * m + 2 * padV);
                float colTop = m + padV + topH, colBottom = colTop + bodyH;
                Bitmap b = new Bitmap((int)Math.Ceiling(w), hgt, PixelFormat.Format32bppPArgb);
                b.SetResolution(96, 96);   // scale already holds the DPI factor
                using (Graphics g = Graphics.FromImage(b))
                {
                    Prep(g);
                    RectangleF body = new RectangleF(m, m, w - 2 * m, hgt - 2 * m);
                    Shadow(g, body, 12 * scale, p, scale);
                    using (GraphicsPath bp = Round(body, 12 * sc))
                    {
                        using (LinearGradientBrush br = new LinearGradientBrush(body, p.CardBg1, p.CardBg2, 90f)) g.FillPath(br, bp);
                        using (Pen pen = new Pen(pinned ? p.Link : p.Edge, pinned ? 1.5f * sc : 1f)) g.DrawPath(pen, bp);
                    }
                    float y0 = m + padV;
                    DrawLines(g, top, y0, x0, full, p, sc);
                    if (overflow > 0) g.SetClip(new RectangleF(0, colTop, w, bodyH));
                    DrawLines(g, left, y0 + topH, xL, colW, p, sc);
                    if (three) DrawLines(g, mid, y0 + topH, xM, colW, p, sc);
                    if (two) DrawLines(g, right, y0 + topH, xR, colW, p, sc);   // the panels' gutter separates the columns
                    g.ResetClip();
                    DrawLines(g, foot, y0 + topH + bodyH, x0, full, p, sc);
                }
                // A link cut off by the clip is dropped: nothing clickable lies outside what is drawn.
                if (links != null) { links.Clear(); foreach (CardLink l in pending) if (l.Rect.Width > 0 && (l == all || overflow <= 0 || l.Rect.Bottom <= colBottom + 0.5f)) links.Add(l); }
                if (info != null)
                {
                    info.TwoColumns = two; info.ThreeColumns = three; info.ChartLeft = chartLeft; info.Trend = trend != null; info.BodyWidth = (int)Math.Round(bodyW);
                    info.JobRows = jobRows; info.QueueRows = queueRows; info.FailureRows = failRows; info.MeterRows = accts.Count;
                    info.CompletedRows = doneRows; info.Completed = doneShown;
                    info.TrendHeight = trend == null ? 0 : (int)Math.Round(trendPx / sc);
                    info.BodyHeight = (int)Math.Round(hgt - 2 * m); info.Overflow = (int)Math.Ceiling(overflow);
                }
                return b;
            }
            finally { f.Dispose(); }
        }

        static float Sum(List<Line> lines) { float t = 0; foreach (Line l in lines) t += l.H; return t; }

        // Draws a column's lines; first the panels behind them: each run of lines with the same panel id is 1 rounded,
        // slightly raised surface that bleeds PanelBleed DIP past the column on both sides.
        static void DrawLines(Graphics g, List<Line> lines, float y, float x, float wd, Palette p, float sc)
        {
            float yy = y;
            for (int i = 0; i < lines.Count; )
            {
                int id = lines[i].Panel;
                float h = 0; int k = i;
                while (k < lines.Count && lines[k].Panel == id) { h += lines[k].H; k++; }
                if (id > 0 && h > 0)
                {
                    RectangleF r = new RectangleF(x - PanelBleed * sc, yy, wd + 2 * PanelBleed * sc, h);
                    using (GraphicsPath pp = Round(r, PanelRadius * sc))
                    {
                        using (SolidBrush pb = new SolidBrush(p.Panel)) g.FillPath(pb, pp);
                        using (Pen pe = new Pen(p.PanelEdge, 1f)) g.DrawPath(pe, pp);
                    }
                }
                yy += h; i = k;
            }
            foreach (Line l in lines) { if (l.Draw != null) l.Draw(g, y); y += l.H; }
        }

        // A section heading: an icon tile in the section's colour (a 4-DIP bar without an icon font), the title in text
        // colour, and the section's verdict on the right.
        static void SectionHead(Graphics g, string title, Color c, string right, Color rc, CardFonts f, float sc, float x, float y, float wd, char icon)
        {
            float h = SecHeadH * sc, tx;
            if (IconFont().Length > 0)
            {
                RectangleF tile = new RectangleF(x, y + h / 2 - IconTile * sc / 2, IconTile * sc, IconTile * sc);
                IconTileDraw(g, tile, icon, c, sc, 10f);
                tx = tile.Right + 10 * sc;
            }
            else
            {
                RectangleF mark = new RectangleF(x, y + h / 2 - 7 * sc, 4 * sc, 14 * sc);
                using (GraphicsPath mp = Round(mark, 2 * sc)) using (SolidBrush mb = new SolidBrush(c)) g.FillPath(mb, mp);
                tx = x + 12 * sc;
            }
            SizeF ts = g.MeasureString(title, f.Head);
            float tw = Math.Min(ts.Width + 6 * sc, wd * 0.6f);
            Text(g, title, f.Head, f.HeadColor, new RectangleF(tx, y, tw, h), StringAlignment.Near, StringAlignment.Center);
            float rx = tx + tw + 8 * sc;
            Text(g, FitParts(g, right, f.Sub, x + wd - rx), f.Sub, rc, new RectangleF(rx, y, Math.Max(1f, x + wd - rx), h), StringAlignment.Far, StringAlignment.Center);
        }

        // "a · b · c" without its last parts until it fits room (the first part stays, cut with "…" if it must).
        static string FitParts(Graphics g, string t, Font f, float room)
        {
            while (g.MeasureString(t, f).Width > room && t.LastIndexOf(" · ", StringComparison.Ordinal) > 0)
                t = t.Substring(0, t.LastIndexOf(" · ", StringComparison.Ordinal));
            return t;
        }

        // A rounded tile tinted in colour c with an icon in c; without an icon font, a dot in c.
        static void IconTileDraw(Graphics g, RectangleF tile, char icon, Color c, float sc, float pt)
        {
            Color tc = Palette.TintSource(c);
            using (GraphicsPath tp = Round(tile, 6 * sc))
            using (LinearGradientBrush tb = new LinearGradientBrush(tile, Color.FromArgb(64, tc), Color.FromArgb(28, tc), 90f)) g.FillPath(tb, tp);
            string icons = IconFont();
            if (icons.Length == 0)
            {
                float r = tile.Width * 0.18f;
                using (SolidBrush d = new SolidBrush(c)) g.FillEllipse(d, tile.X + tile.Width / 2 - r, tile.Y + tile.Height / 2 - r, 2 * r, 2 * r);
                return;
            }
            using (Font gf = new Font(icons, pt * sc, FontStyle.Regular, GraphicsUnit.Point))
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            using (SolidBrush b = new SolidBrush(c))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                g.DrawString(icon.ToString(), gf, b, new RectangleF(tile.X, tile.Y + 0.5f * sc, tile.Width, tile.Height), sf);
            }
        }

        // The "Last 15 days" section's height in DIP: heading 38, chart, day labels 22, legend 24.
        // The 15-day chart section's height in DIP: step 0 is the full chart, each next step lower (for short cards).
        static readonly float[] TrendTwo = { 214f, 176f, 140f }, TrendOne = { 176f, 140f };
        public static int TrendSteps(bool two) { return (two ? TrendTwo : TrendOne).Length; }
        public static float TrendSectionH(bool two, bool hasData) { return TrendSectionH(two, hasData, 0); }
        public static float TrendSectionH(bool two, bool hasData, int step)
        {
            if (!hasData) return SecHeadH + ListRowH;
            float[] h = two ? TrendTwo : TrendOne;
            return h[Math.Max(0, Math.Min(step, h.Length - 1))];
        }

        public static bool HasTrend(List<TrendDay> trend)
        {
            if (trend == null) return false;
            foreach (TrendDay d in trend) if (d.Jobs > 0) return true;
            return false;
        }

        // The chart's top line: the larger of both medians, rounded up to a whole step, so the gridlines read as minutes.
        public static int TrendTopSec(List<TrendDay> trend)
        {
            int max = 0;
            foreach (TrendDay d in trend) if (d.Jobs > 0) max = Math.Max(max, Math.Max(d.WaitMedSec, d.RunMedSec));
            int[] steps = { 60, 120, 240, 600, 1200, 1800, 2400, 3600, 7200, 14400, 21600, 43200, 86400 };   // each half is a whole label too
            foreach (int st in steps) if (max <= st) return st;
            return ((max + 86399) / 86400) * 86400;
        }

        // A gridline label: "30 s", "5 min", "2 h" (the steps above and their halves are always whole).
        public static string AxisLabel(int sec)
        {
            if (sec < 60) return sec.ToString(Inv) + " s";
            if (sec % 3600 == 0) return (sec / 3600).ToString(Inv) + " h";
            return (sec / 60).ToString(Inv) + " min";
        }

        static void DrawTrend(Graphics g, List<TrendDay> td, Palette p, float sc, float x0, float y, float inner, float chartH, CardFonts f)
        {
            int jobs = 0; foreach (TrendDay d in td) jobs += d.Jobs;
            SectionHead(g, "Last 15 days", p.Link, Model.Count(jobs, "job", "jobs") + " ended · daily median", p.SubText, f, sc, x0, y, inner, IconChart);
            int top = TrendTopSec(td);
            float labelW = Math.Max(g.MeasureString(AxisLabel(top), f.Tiny).Width, g.MeasureString(AxisLabel(top / 2), f.Tiny).Width) + 12 * sc;
            RectangleF ch = new RectangleF(x0 + labelW, y + 44 * sc, inner - labelW - 6 * sc, chartH);
            using (Pen grid = new Pen(p.Sep, 1f))
            {
                for (int i = 1; i <= 4; i++)
                {
                    float gy = ch.Bottom - ch.Height * i / 4f;
                    grid.DashStyle = i < 4 ? DashStyle.Dot : DashStyle.Solid;
                    g.DrawLine(grid, ch.Left, gy, ch.Right, gy);
                }
                grid.DashStyle = DashStyle.Solid;
                g.DrawLine(grid, ch.Left, ch.Bottom, ch.Right, ch.Bottom);
            }
            Text(g, AxisLabel(top), f.Tiny, p.SubText, new RectangleF(x0, ch.Top - 10 * sc, labelW - 4 * sc, 20 * sc), StringAlignment.Far, StringAlignment.Center);
            Text(g, AxisLabel(top / 2), f.Tiny, p.SubText, new RectangleF(x0, ch.Top + ch.Height / 2 - 10 * sc, labelW - 4 * sc, 20 * sc), StringAlignment.Far, StringAlignment.Center);
            Text(g, "0", f.Tiny, p.SubText, new RectangleF(x0, ch.Bottom - 10 * sc, labelW - 4 * sc, 20 * sc), StringAlignment.Far, StringAlignment.Center);
            float slot = ch.Width / td.Count;
            PointF[] run = new PointF[td.Count], wait = new PointF[td.Count];
            for (int i = 0; i < td.Count; i++)
            {
                float x = ch.Left + slot * (i + 0.5f);
                run[i] = new PointF(x, ch.Bottom - ch.Height * Math.Min(1f, td[i].RunMedSec / (float)top));
                wait[i] = new PointF(x, ch.Bottom - ch.Height * Math.Min(1f, td[i].WaitMedSec / (float)top));
            }
            // Run time: a soft area under a solid line; queue wait: a solid line. Days with no jobs break both lines.
            for (int i = 0; i < td.Count; i++)
            {
                if (td[i].Jobs == 0) continue;
                int j = i; while (j + 1 < td.Count && td[j + 1].Jobs > 0) j++;
                if (j > i)
                {
                    // Both series get a soft area that fades to nothing at the baseline; the wait area is fainter.
                    for (int s2 = 0; s2 < 2; s2++)
                    {
                        PointF[] pts = s2 == 0 ? wait : run;
                        Color ac = s2 == 0 ? p.Queue : p.Run;
                        int alpha = s2 == 0 ? (p.Dark ? 46 : 34) : (p.Dark ? 96 : 72);
                        using (GraphicsPath area = new GraphicsPath())
                        {
                            area.AddLine(pts[i].X, ch.Bottom, pts[i].X, pts[i].Y);
                            for (int k = i; k < j; k++) area.AddLine(pts[k], pts[k + 1]);
                            area.AddLine(pts[j].X, pts[j].Y, pts[j].X, ch.Bottom);
                            area.CloseFigure();
                            using (LinearGradientBrush ab = new LinearGradientBrush(new RectangleF(ch.Left, ch.Top - 1, ch.Width, ch.Height + 2),
                                Color.FromArgb(alpha, ac), Color.FromArgb(0, ac), 90f)) g.FillPath(ab, area);
                        }
                    }
                    using (Pen rp = new Pen(p.Run, 2.5f * sc)) { rp.LineJoin = LineJoin.Round; for (int k = i; k < j; k++) g.DrawLine(rp, run[k], run[k + 1]); }
                    using (Pen wp = new Pen(p.Queue, 2.5f * sc)) { wp.LineJoin = LineJoin.Round; for (int k = i; k < j; k++) g.DrawLine(wp, wait[k], wait[k + 1]); }
                }
                for (int k = i; k <= j; k++)
                {
                    float r = 2.5f * sc;
                    using (SolidBrush rb = new SolidBrush(p.Run)) g.FillEllipse(rb, run[k].X - r, run[k].Y - r, 2 * r, 2 * r);
                    using (SolidBrush wb = new SolidBrush(p.Queue)) g.FillEllipse(wb, wait[k].X - r, wait[k].Y - r, 2 * r, 2 * r);
                }
                i = j;
            }
            // The current value: the latest day with jobs gets a dotted guide and larger, ringed points.
            int last = -1; for (int i = 0; i < td.Count; i++) if (td[i].Jobs > 0) last = i;
            if (last >= 0)
            {
                using (Pen guide = new Pen(Color.FromArgb(p.Dark ? 70 : 60, p.SubText), 1f)) { guide.DashStyle = DashStyle.Dot; g.DrawLine(guide, run[last].X, ch.Top, run[last].X, ch.Bottom); }
                Color ring = p.Dark ? p.CardBg2 : p.Panel;
                foreach (int s2 in new int[] { 0, 1 })
                {
                    PointF pt = s2 == 0 ? wait[last] : run[last];
                    Color mc = s2 == 0 ? p.Queue : p.Run;
                    float r = 5f * sc, rr = 7f * sc;
                    using (SolidBrush rb = new SolidBrush(Color.FromArgb(p.Dark ? 70 : 60, mc))) g.FillEllipse(rb, pt.X - rr, pt.Y - rr, 2 * rr, 2 * rr);
                    using (SolidBrush cb = new SolidBrush(ring)) g.FillEllipse(cb, pt.X - r, pt.Y - r, 2 * r, 2 * r);
                    using (SolidBrush db = new SolidBrush(mc)) g.FillEllipse(db, pt.X - r + 1.5f * sc, pt.Y - r + 1.5f * sc, 2 * r - 3 * sc, 2 * r - 3 * sc);
                }
            }
            // Day labels every 3 days, counted back from today, so the last one is "Today".
            float ly = ch.Bottom + 2 * sc, nextLeft = float.MaxValue;
            for (int i = td.Count - 1; i >= 0; i -= 3)
            {
                string t = i == td.Count - 1 ? "Today" : td[i].Day.ToString("MMM d", Inv);
                float cx = ch.Left + slot * (i + 0.5f), tw0 = g.MeasureString(t, f.Tiny).Width;
                bool last0 = i == td.Count - 1;
                float l0 = last0 ? ch.Right - tw0 : Math.Max(ch.Left, cx - tw0 / 2);
                if (l0 + tw0 + 4 * sc > nextLeft) continue;   // it would touch the label on its right: skipped
                Text(g, t, f.Tiny, p.SubText, new RectangleF(l0, ly, tw0 + 2 * sc, 20 * sc), StringAlignment.Near, StringAlignment.Center);
                nextLeft = l0;
            }
            // Legend: a coloured mark and its name, each with the latest day's median.
            TrendDay latest = null; foreach (TrendDay d in td) if (d.Jobs > 0) latest = d;
            float lx = x0, legY = ch.Bottom + 22 * sc;   // legend: the latest day's value of each series
            string[] names = { "Run time", "Wait for a runner" };
            int[] vals = { latest == null ? 0 : latest.RunMedSec, latest == null ? 0 : latest.WaitMedSec };
            Color[] cols = { p.Run, p.Queue };
            for (int i = 0; i < 2; i++)
            {
                using (GraphicsPath lm = Round(new RectangleF(lx, legY + 9.5f * sc, 14 * sc, 5 * sc), 2.5f * sc)) using (SolidBrush mb = new SolidBrush(cols[i])) g.FillPath(mb, lm);
                string t = names[i] + " " + Model.Elapsed(TimeSpan.FromSeconds(vals[i]));
                SizeF ts = g.MeasureString(t, f.Sub);
                Text(g, t, f.Sub, p.SubText, new RectangleF(lx + 18 * sc, legY, ts.Width + 4 * sc, 24 * sc), StringAlignment.Near, StringAlignment.Center);
                lx += 18 * sc + ts.Width + 14 * sc;
            }
            // The latest day's date, only when it fits whole after the legend (a narrow column has no room).
            if (latest != null && x0 + inner - lx >= g.MeasureString("today", f.Sub).Width + 4 * sc && (latest.Day == td[td.Count - 1].Day || x0 + inner - lx >= g.MeasureString("Nov 28", f.Sub).Width + 4 * sc))
                Text(g, latest.Day == td[td.Count - 1].Day ? "today" : latest.Day.ToString("MMM d", Inv), f.Sub, p.SubText, new RectangleF(lx, legY, Math.Max(1f, x0 + inner - lx), 24 * sc), StringAlignment.Far, StringAlignment.Center);
        }

        static void AddLine(List<Line> lines, float h, Action<Graphics, float> draw) { AddLine(lines, h, draw, 0); }

        static void AddLine(List<Line> lines, float h, Action<Graphics, float> draw, int panel)
        {
            Line l = new Line(); l.H = h; l.Draw = draw; l.Panel = panel; lines.Add(l);
        }

        public static string ApiText(Snapshot s)
        {
            int rem = -1, lim = -1;
            foreach (AccountHealth a in s.Accounts) if (a.Remaining >= 0 && (rem < 0 || a.Remaining < rem)) { rem = a.Remaining; lim = a.Limit; }
            if (rem < 0) return "API: not read yet";
            return "API " + rem.ToString("N0", Inv) + "/" + lim.ToString("N0", Inv) + " left";
        }

        // The card's line under the verdict. When no account can read, the repo count would look like a real 0 (as the
        // hidden chips), so it shows when the widget last tried instead (TC-281).
        public static string SubLine(Snapshot s, bool known, DateTime now)
        {
            if (s.TakenUtc == DateTime.MinValue) return "CI now";
            string at = s.TakenUtc.ToLocalTime().ToString("HH:mm", Inv) + Ago(now - s.TakenUtc);
            if (!known) return "CI now · Last try " + at;
            return "CI now · " + Model.Count(s.ReposWatched, "repo", "repos") + " watched · Updated " + at;
        }

        static string Ago(TimeSpan t)
        {
            if (t.TotalSeconds < 90) return "";
            return " (" + Model.Elapsed(t) + " ago)";
        }

        // Job colour by how long it has run: over 1 h is long, over 6 h looks stuck (GitHub's default limit).
        public static int RunLevel(TimeSpan t) { return t.TotalHours >= 6 ? 2 : t.TotalHours >= 1 ? 1 : 0; }

        // A job row, 2 lines: status pill, repo · workflow and elapsed time; then job · runner · step, with the branch,
        // pull request and trigger as tags on the right; a step-progress bar under it.
        static void DrawJob(Graphics g, JobRow j, Palette p, float sc, float x0, float y, float inner, float rowH, DateTime now, CardFonts f)
        {
            TimeSpan el = j.StartedUtc == DateTime.MinValue ? TimeSpan.Zero : now - j.StartedUtc;
            int lv = RunLevel(el);
            Color c = lv >= 2 ? p.Crit : lv == 1 ? p.Queue : p.Run;
            // A maybe-stuck run stands out from the rows around it: a faint wash in the Failed colour (a long run keeps only
            // its larger amber time, so the wash keeps its signal).
            if (lv >= 2)
            {
                RectangleF wash = new RectangleF(x0 - 6 * sc, y + 1 * sc, inner + 12 * sc, rowH - 2 * sc);
                using (GraphicsPath wp = Round(wash, 7 * sc))
                using (SolidBrush wb = new SolidBrush(Color.FromArgb(p.Dark ? 26 : 18, Palette.TintSource(p.Crit)))) g.FillPath(wb, wp);
            }
            using (SolidBrush d = new SolidBrush(p.Accent(j.Repo))) g.FillEllipse(d, x0 + 1 * sc, y + 11 * sc, 8 * sc, 8 * sc);
            float tx = x0 + 16 * sc, tw = inner - 16 * sc;
            string st = RunLevelText(lv);
            SizeF ss = g.MeasureString(st, f.Chip);
            RectangleF pill = new RectangleF(tx, y + 4 * sc, ss.Width + 12 * sc, 22 * sc);
            Chip(g, st, f.Chip, c, p, pill, sc);
            string elapsed = j.StartedUtc == DateTime.MinValue ? "" : Model.Elapsed(el);
            Font ef = lv >= 1 ? f.NumBig : f.Num;   // the time is the news on a long run
            SizeF es = g.MeasureString(elapsed, ef);
            float nx = pill.Right + 8 * sc;
            Text(g, j.RepoShort + " · " + j.Workflow, f.Row, p.Text, new RectangleF(nx, y + 3 * sc, Math.Max(1f, tx + tw - es.Width - 8 * sc - nx), 24 * sc), StringAlignment.Near, StringAlignment.Center);
            Text(g, elapsed, ef, lv == 0 ? p.Text : c, new RectangleF(tx + tw - es.Width - 4 * sc, y + 3 * sc, es.Width + 4 * sc, 24 * sc), StringAlignment.Far, StringAlignment.Center);
            List<string> parts = new List<string>();
            if (j.Job.Length > 0 && j.Job != j.Workflow) parts.Add(j.Job);
            string where = Model.Where(j); if (where.Length > 0) parts.Add(where);
            string step = Model.StepText(j); if (step.Length > 0) parts.Add(step);
            string details = string.Join(" · ", parts.ToArray());
            float detailsNeed = details.Length > 0 ? g.MeasureString(details, f.Sub).Width : 0;
            // Tags: at most 55% of the row; the trigger goes first, then the pull request; each tag at most 35%. The details
            // text comes before the tags: while it would be cut with "…", the last tag gives way (the first one stays).
            List<string> tags = JobTags(j);
            List<float> tws = new List<float>();
            foreach (string t in tags) tws.Add(Math.Min(tw * 0.35f, g.MeasureString(t, f.Chip).Width + 12 * sc));
            float tagGap = 6 * sc;
            Func<float> total = delegate { float s0 = 0; foreach (float v in tws) s0 += v + tagGap; return s0; };
            while (tags.Count > 1 && (total() > tw * 0.55f || detailsNeed > tw - total() - 4 * sc)) { tags.RemoveAt(tags.Count - 1); tws.RemoveAt(tws.Count - 1); }
            float tagX = tx + tw - total() + tagGap;
            float ty = y + 27 * sc;
            for (int i = 0; i < tags.Count; i++)
            {
                bool isEvent = i == tags.Count - 1 && EventText(j.Event).Length > 0 && tags[i] == EventText(j.Event);
                Chip(g, tags[i], f.Chip, isEvent ? p.SubText : p.Link, p, new RectangleF(tagX, ty, tws[i], 21 * sc), sc);
                tagX += tws[i] + tagGap;
            }
            float detailsW = tw - (tags.Count > 0 ? total() + 4 * sc : 0);
            Text(g, details, f.Sub, p.SubText, new RectangleF(tx, ty, Math.Max(1f, detailsW), 21 * sc), StringAlignment.Near, StringAlignment.Center);
            // Step progress: a thin bar under the row, its fill a gradient that brightens toward the current step.
            RectangleF track = new RectangleF(tx, y + rowH - 6 * sc, tw, 4f * sc);
            using (GraphicsPath tp = Round(track, 2f * sc)) using (SolidBrush tb = new SolidBrush(p.Track)) g.FillPath(tb, tp);
            if (j.StepCount > 0 && j.StepIndex > 0)
            {
                float fr = Math.Max(0.04f, Math.Min(1f, (j.StepIndex - 0.5f) / j.StepCount));
                RectangleF bar = new RectangleF(track.X, track.Y, track.Width * fr, track.Height);
                GradientBar(g, bar, c, sc);
            }
        }

        // A failed run: repo accent dot, "failed" pill, repo · workflow · branch, and how long ago it ended.
        static void DrawFailure(Graphics g, FinishedRun r, Palette p, float sc, float x0, float y, float inner, float h, DateTime now, CardFonts f)
        {
            using (SolidBrush d = new SolidBrush(p.Accent(r.Repo))) g.FillEllipse(d, x0 + 1 * sc, y + h / 2 - 4 * sc, 8 * sc, 8 * sc);
            float tx = x0 + 16 * sc, tw = inner - 16 * sc;
            RectangleF pill;
            string icons = IconFont();
            if (icons.Length > 0)
            {
                // A red circled X: the row's state by shape as well as colour, quieter than 10 "failed" pills in a row.
                pill = new RectangleF(tx, y + h / 2 - 9 * sc, 18 * sc, 18 * sc);
                using (Font gf = new Font(icons, 10.5f * sc, FontStyle.Regular, GraphicsUnit.Point))
                    Text(g, IconFail.ToString(), gf, p.Crit, new RectangleF(pill.X - 2 * sc, pill.Y, pill.Width + 4 * sc, pill.Height + 1 * sc), StringAlignment.Center, StringAlignment.Center);
            }
            else
            {
                SizeF ps = g.MeasureString("failed", f.Chip);
                pill = new RectangleF(tx, y + h / 2 - 11 * sc, ps.Width + 12 * sc, 22 * sc);
                Chip(g, "failed", f.Chip, p.Crit, p, pill, sc);
            }
            string age = r.CompletedUtc == DateTime.MinValue ? "" : Model.Elapsed(now - r.CompletedUtc) + " ago";
            SizeF asz = g.MeasureString(age, f.Sub);
            List<string> parts = new List<string>();
            parts.Add(r.RepoShort);
            if (r.Workflow.Length > 0) parts.Add(r.Workflow);
            if (r.Branch.Length > 0) parts.Add(r.Branch);
            float nx = pill.Right + 8 * sc;
            Text(g, string.Join(" · ", parts.ToArray()), f.Row, p.Text, new RectangleF(nx, y, Math.Max(1f, tx + tw - asz.Width - 8 * sc - nx), h), StringAlignment.Near, StringAlignment.Center);
            Text(g, age, f.Sub, p.SubText, new RectangleF(tx + tw - asz.Width - 4 * sc, y, asz.Width + 4 * sc, h), StringAlignment.Far, StringAlignment.Center);
        }

        // A completed run, in the failure row's style: repo accent dot, a result chip (passed in the Running colour, failed
        // in the Failed colour, cancelled or any other result in the sub-text colour), repo · workflow · branch, and how long
        // ago it ended. Every chip is as wide as the widest word, so the names line up down the list.
        static void DrawCompleted(Graphics g, FinishedRun r, Palette p, float sc, float x0, float y, float inner, float h, DateTime now, CardFonts f)
        {
            using (SolidBrush d = new SolidBrush(p.Accent(r.Repo))) g.FillEllipse(d, x0 + 1 * sc, y + h / 2 - 4 * sc, 8 * sc, 8 * sc);
            float tx = x0 + 16 * sc, tw = inner - 16 * sc;
            string word = ResultText(r);
            Color c = r.Conclusion == "success" ? p.Run : r.Failed ? p.Crit : p.SubText;
            float cw = 0;
            foreach (string wd in new string[] { "passed", "failed", "cancelled", word }) cw = Math.Max(cw, g.MeasureString(wd, f.Chip).Width);
            RectangleF chip = new RectangleF(tx, y + h / 2 - 11 * sc, cw + 12 * sc, 22 * sc);
            Chip(g, word, f.Chip, c, p, chip, sc);
            string age = r.CompletedUtc == DateTime.MinValue ? "" : Model.Elapsed(now - r.CompletedUtc) + " ago";
            SizeF asz = g.MeasureString(age, f.Sub);
            List<string> parts = new List<string>();
            parts.Add(r.RepoShort);
            if (r.Workflow.Length > 0) parts.Add(r.Workflow);
            if (r.Branch.Length > 0) parts.Add(r.Branch);
            float nx = chip.Right + 8 * sc;
            Text(g, string.Join(" · ", parts.ToArray()), f.Row, p.Text, new RectangleF(nx, y, Math.Max(1f, tx + tw - asz.Width - 8 * sc - nx), h), StringAlignment.Near, StringAlignment.Center);
            Text(g, age, f.Sub, p.SubText, new RectangleF(tx + tw - asz.Width - 4 * sc, y, asz.Width + 4 * sc, h), StringAlignment.Far, StringAlignment.Center);
        }

        // An account's API budget: its name, a meter of the calls left, and the numbers.
        static void DrawMeter(Graphics g, AccountHealth a, Palette p, float sc, float x0, float y, float inner, float h, CardFonts f, bool named)
        {
            int lv = a.Ok ? BudgetLevel(a.Remaining) : 2;
            Color c = lv >= 2 ? p.Crit : lv == 1 ? p.Queue : p.Run;
            string name = named ? "API · " + a.Name : "API budget";
            // A narrow column (under 520 DIP) gives the name more room and the bar less.
            bool narrow = inner < 520 * sc;
            float nameShare = narrow ? 0.36f : 0.3f;
            float nameW = Math.Min(inner * nameShare, g.MeasureString(name, f.Row).Width + 6 * sc);
            Text(g, name, f.Row, p.Text, new RectangleF(x0, y, nameW, h), StringAlignment.Near, StringAlignment.Center);
            if (!a.Ok)
            {
                // A failed account: no empty bar, but its cause and the next step across the row ("signed out · sign in again …").
                string et = ErrorLine(a.Error);
                float ex = x0 + nameW + 8 * sc, eroom = x0 + inner - ex;
                while (g.MeasureString(et, f.Sub).Width > eroom && et.LastIndexOf(" · ", StringComparison.Ordinal) > 0)
                    et = et.Substring(0, et.LastIndexOf(" · ", StringComparison.Ordinal));
                Text(g, et, f.Sub, p.Crit, new RectangleF(ex, y, Math.Max(1f, eroom), h), StringAlignment.Near, StringAlignment.Center);
                return;
            }
            float bx = x0 + inner * nameShare + 4 * sc, bw = inner * (narrow ? 0.18f : 0.24f);
            RectangleF track = new RectangleF(bx, y + h / 2 - 4f * sc, bw, 8 * sc);
            using (GraphicsPath tp = Round(track, 4f * sc)) using (SolidBrush tb = new SolidBrush(p.Track)) g.FillPath(tb, tp);
            if (a.Ok && a.Remaining >= 0 && a.Limit > 0)
            {
                float fr = Math.Max(0.02f, Math.Min(1f, a.Remaining / (float)a.Limit));
                RectangleF bar = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * fr), track.Height);
                GradientBar(g, bar, c, sc);
            }
            float tx = track.Right + 12 * sc;
            // The text loses its last parts (calls last hour, then the reset time) until it fits whole.
            string mt = MeterText(a);
            float room = x0 + inner - tx;
            while (g.MeasureString(mt, f.Sub).Width > room && mt.LastIndexOf(" · ", StringComparison.Ordinal) > 0)
                mt = mt.Substring(0, mt.LastIndexOf(" · ", StringComparison.Ordinal));
            Text(g, mt, f.Sub, a.Ok ? (lv == 0 ? p.SubText : c) : p.Crit, new RectangleF(tx, y, Math.Max(1f, x0 + inner - tx), h), StringAlignment.Near, StringAlignment.Center);
        }

        public static string CardAccessibleText(Snapshot s, DateTime now)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(Model.Count(s.RunningCount, "job running", "jobs running")).Append(", ").Append(Model.Count(s.QueuedCount, "run queued", "runs queued")).Append(". ");
            foreach (MachineView m in s.Machines)
            {
                if (m.Jobs.Count == 0) continue;
                sb.Append(m.Name).Append(": ");
                List<string> jobs = new List<string>();
                foreach (JobRow j in m.Jobs) jobs.Add(j.RepoShort + " " + j.Workflow + " " + Model.Elapsed(now - j.StartedUtc));
                sb.Append(string.Join("; ", jobs.ToArray())).Append(". ");
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ helpers
        static void Prep(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static void Shadow(Graphics g, RectangleF body, float rad, Palette p, float sc)
        {
            for (int i = 6; i >= 1; i--)
            {
                float grow = i * 1.6f * sc;
                RectangleF r = new RectangleF(body.X - grow, body.Y - grow + 2 * sc, body.Width + 2 * grow, body.Height + 2 * grow);
                using (GraphicsPath sp = Round(r, rad + grow))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(p.Dark ? 9 : 6, p.Shadow))) g.FillPath(sb, sp);
            }
        }

        // A chip's tint: its own colour at this alpha over the card or a panel.
        public static int ChipAlpha(bool dark) { return dark ? 30 : 20; }

        // The text colour for a chip filled with fill (alpha allowed): ink itself, or ink moved toward the
        // text colour in 10% steps until it keeps 4.6:1 on that fill over the card and over a panel (self-test).
        public static Color ChipInk(Color ink, Color fill, Palette p)
        {
            Color best = ink;
            for (int step = 0; step <= 10; step++)
            {
                float t = step / 10f;
                best = Color.FromArgb(255, (int)Math.Round(ink.R + (p.Text.R - ink.R) * t), (int)Math.Round(ink.G + (p.Text.G - ink.G) * t), (int)Math.Round(ink.B + (p.Text.B - ink.B) * t));
                double worst = double.MaxValue;
                foreach (Color bg in new Color[] { p.CardBg1, p.CardBg2 })
                {
                    worst = Math.Min(worst, ContrastRatio(best, Over(fill, bg)));
                    worst = Math.Min(worst, ContrastRatio(best, Over(fill, Over(p.Panel, bg))));
                }
                if (worst >= 4.6) break;
            }
            return best;
        }

        // A colour with alpha painted over an opaque one.
        public static Color Over(Color top, Color under)
        {
            float a = top.A / 255f;
            return Color.FromArgb(255, (int)Math.Round(top.R * a + under.R * (1 - a)), (int)Math.Round(top.G * a + under.G * (1 - a)), (int)Math.Round(top.B * a + under.B * (1 - a)));
        }

        // WCAG 2 contrast ratio of 2 opaque colours.
        public static double ContrastRatio(Color a, Color b)
        {
            double x = RelLum(a), y = RelLum(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        static double RelLum(Color c)
        {
            double[] ch = { c.R / 255.0, c.G / 255.0, c.B / 255.0 };
            for (int i = 0; i < 3; i++) ch[i] = ch[i] <= 0.03928 ? ch[i] / 12.92 : Math.Pow((ch[i] + 0.055) / 1.055, 2.4);
            return 0.2126 * ch[0] + 0.7152 * ch[1] + 0.0722 * ch[2];
        }

        static void Chip(Graphics g, string text, Font f, Color c, Palette p, RectangleF r, float sc)
        {
            Color fill = Color.FromArgb(ChipAlpha(p.Dark), Palette.TintSource(c));
            using (GraphicsPath cp = Round(r, r.Height / 2))
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, cp);
            Text(g, text, f, ChipInk(c, fill, p), r, StringAlignment.Center, StringAlignment.Center);
        }

        // A bar filled with 1 hue: lighter at its start, full colour at its end, with a soft highlight on top.
        static void GradientBar(Graphics g, RectangleF bar, Color c, float sc)
        {
            if (bar.Width < 1 || bar.Height < 1) return;
            using (GraphicsPath bp = Round(bar, bar.Height / 2))
            {
                RectangleF gr = new RectangleF(bar.X - 1, bar.Y, bar.Width + 2, bar.Height);
                using (LinearGradientBrush bb = new LinearGradientBrush(gr, Color.FromArgb(150, c), c, 0f)) g.FillPath(bb, bp);
            }
        }

        // The self-test sets this to a list to collect every text cut with "…"; null (the widget) skips the extra measuring.
        public static List<string> Trimmed;

        public static void Text(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h, StringAlignment v)
        {
            if (string.IsNullOrEmpty(s) || r.Width <= 1) return;
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            using (SolidBrush b = new SolidBrush(c))
            {
                sf.Alignment = h; sf.LineAlignment = v; sf.Trimming = StringTrimming.EllipsisCharacter;
                if (Trimmed != null)
                {
                    int chars, lines;
                    g.MeasureString(s, f, r.Size, sf, out chars, out lines);
                    if (chars < s.Length) Trimmed.Add(s);
                }
                g.DrawString(s, f, b, r, sf);
            }
        }
    }
}
