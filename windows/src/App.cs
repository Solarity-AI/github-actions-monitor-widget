// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// CI Widget for Windows - the taskbar window, click card, menu and the program entry point.
// C# 5 only: compiled by the in-box .NET Framework compiler (csc.exe v4.x).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CiWidget
{
    internal sealed class WidgetForm : LayeredForm
    {
        readonly Settings settings = Settings.Load();
        readonly LayeredForm card = new LayeredForm();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
        // While the card is pinned: a 50 ms check for a click outside the pills and the card, which closes it.
        readonly System.Windows.Forms.Timer outside = new System.Windows.Forms.Timer();
        bool outsideWasDown;
        DateTime menuClosed = DateTime.MinValue;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly List<CardLink> links = new List<CardLink>();
        Thread worker;
        volatile bool stopping, reloadConfig;
        volatile Snapshot last = new Snapshot();
        volatile Config cfg = Config.Load();
        bool dark = true, hover, pinned, hiddenForShell = true, mouseDown, dragging, inStrip, managed;
        float scale = 1f;
        string drawnKey;
        int ticks, dragStartX, dragOrigX, trayLeft;
        Native.RECT tb, mon, work;
        Point pos;
        Point cardOrigin;
        ContextMenuStrip menu;
        AllViewForm allView;
        readonly uint myPid = (uint)Process.GetCurrentProcess().Id;
        Native.WinEventProc onForeground;   // kept in a field so the GC never frees the callback
        IntPtr fgHook;
        // "Show on every taskbar": 1 more pill per other monitor's taskbar; the card opens at the pill it came from.
        readonly List<ExtraPill> extras = new List<ExtraPill>();
        ExtraPill anchor;                    // the pill the card belongs to; null = the main pill
        ExtraPill hotExtra;                  // the other-taskbar pill under the pointer
        // Alerts: what was sent (alerts.txt), and when a notification Windows refused may be tried again.
        readonly AlertBook book = AlertBook.Load(DateTime.UtcNow);
        readonly Dictionary<string, DateTime> alertRetry = new Dictionary<string, DateTime>();
        readonly IToast toaster = new WinToast();
        // Job history (history.txt) for the card's "Last 15 days" chart; the days are worked out once per round.
        readonly JobHistory history = JobHistory.Load(JobHistory.DefaultPath, DateTime.UtcNow);
        List<TrendDay> trend;
        // history.txt's facts for a quiet pill (the last job's age, jobs in 24 h), worked out with the trend.
        PillExtras pillExtras = new PillExtras();
        // The card's "Recent failures": the last failed runs seen since the widget started (kept in memory only).
        List<FinishedRun> failures = new List<FinishedRun>();
        // The wide pill: failed runs by id with when they ended (24 h kept), the strip's room for this pill (px, -1 = not
        // on a managed strip) and whether the wide pill is showing.
        readonly Dictionary<long, DateTime> failedAt = new Dictionary<long, DateTime>();
        // The card's "Completed (24 h)" (every run that ended in the last 24 h, newest first, at most Painter.MaxCompleted)
        // and the wide pill's "Done 24 h" count (every such run by id, not capped); the count also takes GitHub's own list of
        // runs completed in the last 24 h (Snapshot.RecentDone), so a restart does not reset it.
        List<FinishedRun> completed = new List<FinishedRun>();
        readonly Dictionary<long, DateTime> doneAt = new Dictionary<long, DateTime>();
        int stripRoom = -1;
        bool wide, wideDone;
        // The fill pill (strip version 4): the strip window, whether its host lays this pill out at its left edge, the
        // width it leaves the pill (px, -1 = unknown; the pill is drawn at its own width up to it), the content step drawn
        // last (Painter.FillCells) and whether the main pill shows the fill content now.
        IntPtr stripWnd;
        bool filling, fillShown;
        int fillRoom = -1, fillStep = -1;

        public WidgetForm()
        {
            dark = ReadDark();
            card.Text = "CI Widget details";
            card.MouseUp += CardMouseUp;
            card.MouseMove += CardMouseMove;
            MouseDown += PillMouseDown; MouseMove += PillMouseMove; MouseUp += PillMouseUp;
            tick.Interval = 250; tick.Tick += OnTick;
            outside.Interval = 50; outside.Tick += OutsideTick;
            DateTime nowU = DateTime.UtcNow;
            trend = history.Days(nowU, TimeZoneInfo.Local.GetUtcOffset(nowU));
            pillExtras = PillExtras.From(history, nowU);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            card.CreateControl();
            IntPtr force = card.Handle;
            worker = new Thread(CollectLoop); worker.IsBackground = true; worker.Name = "CI collector"; worker.Start();
            onForeground = delegate { try { if (!stopping) BeginInvoke(new Action(KeepAboveTaskbar)); } catch { } };
            try { fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, onForeground, 0, 0, Native.WINEVENT_OUTOFCONTEXT); } catch { }
            tick.Start();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
        }

        // The collector runs off the UI thread; the card is drawn from its last snapshot, never on the hover path.
        void CollectLoop()
        {
            DateTime cfgStamp = ConfigStamp(Config.FilePath), fleetStamp = ConfigStamp(Config.FleetPath);
            Collector col = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)new GitHubFetcher(a); });
            col.Clock = () => DateTime.UtcNow;
            while (!stopping)
            {
                DateTime stamp = ConfigStamp(Config.FilePath), fleet = ConfigStamp(Config.FleetPath);
                if (reloadConfig || stamp != cfgStamp || fleet != fleetStamp)
                {
                    reloadConfig = false;
                    Config next = Config.Load(cfg);
                    // A failed read keeps the last good config and is tried again next round (a locked file frees up).
                    fleetStamp = fleet;
                    cfgStamp = next.Error.Length > 0 ? DateTime.MaxValue : stamp;
                    if (next != cfg)
                    {
                        cfg = next;
                        col = new Collector(cfg, delegate(AccountConfig a) { return (IFetcher)new GitHubFetcher(a); }, col);
                        col.Clock = () => DateTime.UtcNow;
                    }
                }
                try { last = col.Round(DateTime.UtcNow); }
                catch (Exception ex) { Program.Log(ex); }
                Program.LogLine(Path.Combine(Config.Dir, "calls.log"), col.CallsLine, 64 * 1024);
                Snapshot round = last;
                try { if (IsHandleCreated && !stopping) BeginInvoke(new Action(delegate { AfterRound(round); })); } catch { }
                wake.WaitOne(col.NextDelaySec(DateTime.UtcNow) * 1000);
            }
        }

        static DateTime ConfigStamp(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; } catch { return DateTime.MinValue; }
        }

        static bool ReadDark()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                    return !(v is int && (int)v == 1);
                }
            }
            catch { return true; }
        }

        // The main pill's cells: the wide pill while the widget strip has room for it (Painter.UseWide), else the usual one.
        // On a version 4 strip: the richest content that fits the room the host leaves, at its own width (Painter.FillCells).
        List<PillCell> CurrentCells() { return Painter.MarkReading(CurrentCellsRaw(), refreshing); }

        List<PillCell> CurrentCellsRaw()
        {
            DateTime now = DateTime.UtcNow;
            fillShown = false;
            if (filling && !settings.Compact && fillRoom > 0)
            {
                wide = false;
                List<PillCell> f = Painter.FillCells(last, cfg, now, Failed24h(now), Done24h(now), fillRoom, scale, ref fillStep, pillExtras);
                fillShown = true;
                return f;
            }
            fillStep = -1;
            if (filling || !managed || settings.Compact || stripRoom <= 0) { wide = false; wideDone = false; return NormalCells(); }
            // The wide pill while it fits the strip's room (Painter.UseWide), else the usual one; both always show Done 24h and
            // Failed 24h (owner 2026-12-11).
            bool wasWide = wide;
            List<PillCell> w = Painter.Cells(last, cfg, now, false, true, Failed24h(now), Done24h(now), Painter.MaxWideName, pillExtras);
            wide = Painter.UseWide(Painter.PillSize(w, scale).Width, stripRoom, wasWide, scale);
            wideDone = wide;
            return wide ? w : NormalCells();
        }

        // The main pill's size: its own width, as the HW pill (never stretched to the strip's room).
        Size MainSize(List<PillCell> cells) { return Painter.PillSize(cells, scale); }

        // The usual pill: the other taskbars' pills always use it.
        List<PillCell> NormalCells()
        {
            DateTime now = DateTime.UtcNow;
            return Painter.MarkReading(Painter.Cells(last, cfg, now, settings.Compact, false, Failed24h(now), Done24h(now), Painter.MaxWideName, pillExtras), refreshing);
        }

        // Set by Refresh now until the next round lands: the pill's title shows "…" so the click visibly did something.
        volatile bool refreshing;

        // Failed runs in the last 24 hours (seen ending, or in GitHub's run lists), for the pill's "Failed 24 h" cell.
        int Failed24h(DateTime now) { return Painter.Count24h(failedAt, now); }

        // Runs that finished in the last 24 hours, any result (seen ending, or in GitHub's run lists), for the "Done 24 h" cell.
        int Done24h(DateTime now) { return Painter.Count24h(doneAt, now); }

        // The room the strip leaves for this pill: its width less every other joined pill (Painter.StripRoom).
        int StripRoomNow(Native.RECT strip)
        {
            List<int> others = new List<int>();
            IntPtr me = Handle;
            Native.EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                Native.RECT r;
                if (h != me && Native.GetPropW(h, "SolarityPill") != IntPtr.Zero && Native.IsWindowVisible(h) && Native.GetWindowRect(h, out r) && r.Width > 0)
                    others.Add(r.Width);
                return true;
            };
            Native.EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return Painter.StripRoom(strip.Width, others, SolarityWidgets.Strip.Gap(strip.Height), scale);
        }

        void AfterRound(Snapshot round)
        {
            if (stopping) return;
            refreshing = false;
            DateTime nowU = DateTime.UtcNow;
            history.Add(round);
            history.SaveIfDue(JobHistory.DefaultPath, nowU, false);
            trend = history.Days(nowU, TimeZoneInfo.Local.GetUtcOffset(nowU));
            pillExtras = PillExtras.From(history, nowU);
            failures = Painter.AddFailures(failures, round.Finished, Painter.MaxFailures);
            completed = Painter.AddCompleted(completed, round.Finished, Painter.MaxCompleted, nowU);
            Painter.NoteRound(doneAt, failedAt, round, nowU);
            Alerts.Collect(round, settings, book);
            RunAlerts();
            Redraw();
        }

        // Shows the notifications that are due. One Windows refuses is tried again after 15 minutes.
        void RunAlerts()
        {
            DateTime now = DateTime.UtcNow;
            int before = book.Sent.Count;
            bool changed = false;
            foreach (AlertItem a in Alerts.Due(last, cfg, settings, book, now))
            {
                DateTime retry;
                if (alertRetry.TryGetValue(a.Key, out retry) && retry > now) continue;
                if (toaster.Show(a.Title, a.Text, a.Url)) { book.MarkSent(a, now); alertRetry.Remove(a.Key); changed = true; }
                else alertRetry[a.Key] = now.AddMinutes(15);
            }
            if (changed || book.Sent.Count != before) book.Save();
        }

        void Redraw()
        {
            if (stopping) return;
            List<PillCell> cells = CurrentCells();
            string spoken = Painter.AccessibleText(cells);
            if (spoken != AccessibleName) { AccessibleName = spoken; Text = "CI Widget: " + spoken; }
            if (!hiddenForShell)
            {
                string key = Painter.PillKey(cells, Palette.For(dark), scale, hover || dragging);
                Size sz = MainSize(cells);
                if (managed && !dragging) { SyncPlaced(); pos = Kept(sz); }   // the strip's host may have moved the pill
                if (key != drawnKey || Placed.X != pos.X || Placed.Y != pos.Y || Placed.Width != sz.Width)
                {
                    using (Bitmap b = Painter.Pill(cells, Palette.For(dark), scale, hover || dragging)) Present(b, pos.X, pos.Y);
                    drawnKey = key;
                }
                if (!Native.IsWindowVisible(Handle)) ShowQuiet();
            }
            DrawExtras(wide || fillShown ? NormalCells() : cells);
            if (card.Shown2) ShowCard();
            if (allView != null && !allView.IsDisposed && allView.Visible) allView.SetData(last);
        }

        // ------------------------------------------------ placement
        void OnTick(object sender, EventArgs e)
        {
            ticks++;
            SyncPlaced();
            if (ticks % Watchdog.HeartbeatTicks == 1) Watchdog.Beat();   // the watchdog reads it to tell a hung widget
            if (ticks % 40 == 0) RunAlerts();                             // a snooze that ends lets held alerts out
            if (ticks % 4 == 0) Housekeep(); else { KeepAboveTaskbar(); FollowFillRoom(); }
            if (ticks % 40 == 0 && card.Shown2) ShowCard();   // elapsed times move on between refreshes
            HoverLogic();
        }

        // The host may change the fill pill's room on any of its 200 ms passes (another pill grew or left): follow it on
        // every tick, so the pill never overlaps the others for long.
        void FollowFillRoom()
        {
            if (!filling || hiddenForShell || dragging) return;
            int r = SolarityWidgets.Strip.FillRoom(stripWnd);
            if (r != fillRoom) { fillRoom = r; Redraw(); }
        }

        void Housekeep()
        {
            if (ticks % 8 == 0) { bool d = ReadDark(); if (d != dark) { dark = d; Redraw(); } }
            IntPtr tray = Native.FindWindowW("Shell_TrayWnd", null);
            IntPtr strip = SolarityWidgets.Strip.Ensure();
            Native.RECT sr = new Native.RECT();
            inStrip = strip != IntPtr.Zero && Native.GetWindowRect(strip, out sr) && sr.Width > 0 && sr.Height > 0;
            if (inStrip) tb = sr;
            // A version 2 strip host places every pill: then this widget only draws, and never moves its pill itself.
            managed = inStrip && SolarityWidgets.Strip.Managed(strip);
            stripWnd = managed ? strip : IntPtr.Zero;
            filling = managed && SolarityWidgets.Strip.Fills(strip);
            fillRoom = filling ? SolarityWidgets.Strip.FillRoom(strip) : -1;
            if (managed) { SolarityWidgets.Strip.Join(Handle, "ci"); trayLeft = tb.Right; }   // trayLeft: the drag's right limit
            else SolarityWidgets.Strip.Leave(Handle);
            bool hide = !inStrip && (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out tb));
            if (!hide)
            {
                Native.MONITORINFO mi = Native.Monitor(inStrip ? strip : tray); mon = mi.rcMonitor; work = mi.rcWork;
                float s;
                if (inStrip) s = tb.Height / (float)SolarityWidgets.Strip.HeightDip;
                else { uint dpi = 0; try { dpi = Native.GetDpiForWindow(tray); } catch { } s = dpi > 0 ? dpi / 96f : 1f; }
                if (Math.Abs(s - scale) > 0.01f) scale = s;
                stripRoom = managed ? StripRoomNow(tb) : -1;
                hide = (!inStrip && TaskbarAutoHidden()) || ForegroundIsFullscreen(tray);
                if (!hide && !mouseDown) pos = managed ? Kept(MainSize(CurrentCells())) : Target(tray, MainSize(CurrentCells()));
            }
            if (hide != hiddenForShell)
            {
                hiddenForShell = hide;
                if (hide) { HideQuiet(); card.HideQuiet(); pinned = false; drawnKey = null; }
            }
            if (!hide)
            {
                Size sz = MainSize(CurrentCells());
                if (!Native.IsWindowVisible(Handle) || Placed.X != pos.X || Placed.Y != pos.Y || Placed.Width != sz.Width || Placed.Height != sz.Height) Redraw();
                else Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            SyncExtras();
        }

        // 1 pill per other taskbar while "Show on every taskbar" is on; a bar that went away takes its pill with it.
        void SyncExtras()
        {
            List<IntPtr> want = settings.AllTaskbars ? Native.FindAllByClass("Shell_SecondaryTrayWnd") : new List<IntPtr>();
            for (int i = extras.Count - 1; i >= 0; i--)
            {
                ExtraPill e = extras[i];
                if (want.Contains(e.Bar) && Native.IsWindow(e.Bar)) continue;
                if (anchor == e) { card.HideQuiet(); pinned = false; anchor = null; }
                if (hotExtra == e) hotExtra = null;
                e.HideQuiet(); e.Dispose(); extras.RemoveAt(i);
            }
            foreach (IntPtr b in want)
            {
                bool have = false;
                foreach (ExtraPill e in extras) if (e.Bar == b) have = true;
                if (have) continue;
                ExtraPill p = new ExtraPill(b);
                p.MouseUp += ExtraMouseUp;
                p.CreateControl(); IntPtr force = p.Handle;
                extras.Add(p);
            }
            List<PillCell> cells = NormalCells();
            foreach (ExtraPill e in extras)
            {
                Native.RECT r;
                bool hide = !Native.GetWindowRect(e.Bar, out r) || r.Width <= 0 || r.Height <= 0;
                if (!hide)
                {
                    e.BarRect = r;
                    Native.MONITORINFO mi = Native.Monitor(e.Bar); e.Mon = mi.rcMonitor; e.Work = mi.rcWork;
                    uint dpi = 0; try { dpi = Native.GetDpiForWindow(e.Bar); } catch { }
                    e.Dpi = dpi > 0 ? dpi / 96f : 1f;
                    // An auto-hidden bar slides off its monitor; a full-screen app there covers it.
                    hide = r.Top < e.Mon.Top - 1 || r.Bottom > e.Mon.Bottom + 1 || r.Left < e.Mon.Left - 1 || r.Right > e.Mon.Right + 1 || FullscreenOn(e.Mon, e.Bar);
                }
                if (hide != e.Hidden)
                {
                    e.Hidden = hide;
                    if (hide) { e.HideQuiet(); e.Key = null; if (anchor == e) { card.HideQuiet(); pinned = false; } }
                }
            }
            DrawExtras(cells);
        }

        void DrawExtras(List<PillCell> cells)
        {
            Palette pal = Palette.For(dark);
            foreach (ExtraPill e in extras)
            {
                if (e.Hidden || e.BarRect.Width <= 0) continue;
                bool hot = e == hotExtra;
                Size sz = Painter.PillSize(cells, e.Dpi);
                Point at = ZOrder.SecondaryPoint(e.BarRect, sz, e.Dpi);
                string key = Painter.PillKey(cells, pal, e.Dpi, hot);
                if (key != e.Key || e.Placed.X != at.X || e.Placed.Y != at.Y || e.Placed.Width != sz.Width)
                {
                    using (Bitmap b = Painter.Pill(cells, pal, e.Dpi, hot)) e.Present(b, at.X, at.Y);
                    e.Key = key;
                    e.AccessibleName = AccessibleName; e.Text = Text;
                }
                if (!Native.IsWindowVisible(e.Handle)) e.ShowQuiet();
                else if (ticks % 4 == 0) Native.SetWindowPos(e.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
        }

        void ExtraMouseUp(object sender, MouseEventArgs e)
        {
            ExtraPill p = sender as ExtraPill;
            if (e.Button == MouseButtons.Right) { ShowMenu(); return; }
            if (e.Button != MouseButtons.Left || p == null) return;
            pinned = Painter.ClickOpensCard(card.Shown2, anchor == p);
            anchor = p;
            if (pinned) ShowCard(); else card.HideQuiet();
        }

        void KeepAboveTaskbar()
        {
            if (stopping || hiddenForShell || !Shown2) return;
            Native.RECT me;
            if (!Native.GetWindowRect(Handle, out me)) return;
            if (ZOrder.ShellCovers(ZOrder.Above(Handle), me))
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        bool TaskbarAutoHidden()
        {
            Native.APPBARDATA ab = new Native.APPBARDATA(); ab.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            long state = Native.SHAppBarMessage(4, ref ab).ToInt64();
            if ((state & 1) == 0) return false;
            return tb.Top < mon.Top - 1 || tb.Bottom > mon.Bottom + 1 || tb.Left < mon.Left - 1 || tb.Right > mon.Right + 1;
        }

        bool ForegroundIsFullscreen(IntPtr tray) { return FullscreenOn(mon, tray); }

        bool FullscreenOn(Native.RECT mon, IntPtr tray)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == tray || fg == Handle || fg == card.Handle) return false;
            foreach (ExtraPill e in extras) if (fg == e.Handle) return false;
            if (allView != null && !allView.IsDisposed && fg == allView.Handle) return false;
            if (ZOrder.IsShellClass(Native.ClassOf(fg))) return false;
            Native.RECT r;
            if (!Native.GetWindowRect(fg, out r)) return false;
            Native.MONITORINFO fm = Native.Monitor(fg);
            if (fm.rcMonitor.Left != mon.Left || fm.rcMonitor.Top != mon.Top) return false;
            if (!ZOrder.IsFullscreen(r, mon, Native.IsZoomed(fg))) return false;
            uint pid; Native.GetWindowThreadProcessId(fg, out pid);
            return !ZOrder.IsShellProcess(ProcessName(pid));
        }

        static string ProcessName(uint pid)
        {
            try { using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return ""; }
        }

        // Managed: where the pill draws a bitmap of size sz, its right edge where the strip's host put it.
        Point Kept(Size sz)
        {
            int x, y;
            SolarityWidgets.Strip.Keep(Handle, sz.Width, sz.Height, out x, out y);
            return new Point(x, y);
        }

        // Managed: the host moves the pill, so hover, the card and the next draw read its live rect.
        void SyncPlaced()
        {
            if (!managed || dragging || !IsHandleCreated) return;
            Native.RECT r;
            if (Native.GetWindowRect(Handle, out r) && r.Width > 0 && r.Height > 0) Placed = new Rectangle(r.Left, r.Top, r.Width, r.Height);
        }

        Point Target(IntPtr tray, Size sz)
        {
            int w = sz.Width, h = sz.Height, gap = (int)Math.Round(6 * scale);
            if (tb.Height > tb.Width) return new Point(work.Right - w - gap * 2, work.Bottom - h - gap * 2);
            if (inStrip) trayLeft = tb.Right;
            else
            {
                IntPtr notify = Native.FindWindowExW(tray, IntPtr.Zero, "TrayNotifyWnd", null);
                Native.RECT nr;
                trayLeft = notify != IntPtr.Zero && Native.GetWindowRect(notify, out nr) && nr.Left > tb.Left ? nr.Left : tb.Right - (int)(300 * scale);
            }
            return ZOrder.PillPoint(tb, trayLeft, sz, scale, settings.OffsetFromRight, Obstacles(tray));
        }

        List<Native.RECT> Obstacles(IntPtr tray)
        {
            List<Native.RECT> list = new List<Native.RECT>();
            uint explorerPid; Native.GetWindowThreadProcessId(tray, out explorerPid);
            Native.EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (pid == myPid || pid == explorerPid) return true;
                if ((Native.GetWindowLongW(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) == 0) return true;
                int cloaked; if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r) || r.Width <= 0 || r.Height <= 0) return true;
                if (r.Width > 700 * scale || r.Height > tb.Height + 2) return true;
                if (r.Top < tb.Top - 2 || r.Bottom > tb.Bottom + 2 || r.Right <= tb.Left || r.Left >= tb.Right) return true;
                list.Add(r);
                return true;
            };
            Native.EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return list;
        }

        // ------------------------------------------------ hover card, pinning, dragging, links
        void HoverLogic()
        {
            // The pills on other taskbars still answer while the main one is hidden (a full-screen app on its monitor).
            if (mouseDown) return;
            Point c = Cursor.Position;
            bool inPill = !hiddenForShell && Shown2 && Placed.Contains(c);
            bool inCard = card.Shown2 && card.Placed.Contains(c);
            ExtraPill inExtra = null;
            foreach (ExtraPill e in extras) if (e.Shown2 && !e.Hidden && e.Placed.Contains(c)) inExtra = e;
            bool hot = inPill || inExtra != null;
            // Each pill lights up only under the pointer: hover is the main pill's, hotExtra another taskbar's.
            // Hover only lights the pill: the card opens and closes on a click (PillMouseUp), never on hover.
            if (inPill != hover || inExtra != hotExtra) { hover = inPill; hotExtra = inExtra; Redraw(); }
        }

        void ShowCard()
        {
            if (anchor != null && (anchor.Hidden || !anchor.Shown2)) anchor = null;
            if (hiddenForShell && anchor == null) return;
            Snapshot s = last;
            DateTime now = DateTime.UtcNow;
            string spoken = Painter.CardAccessibleText(s, cfg, now);
            if (spoken != card.AccessibleName) { card.AccessibleName = spoken; card.Text = "CI Widget details: " + spoken; }
            // The card opens at the pill it belongs to: the main one, or the one on another monitor's taskbar.
            Rectangle at = anchor != null ? anchor.Placed : Placed;
            Native.RECT abar = anchor != null ? anchor.BarRect : tb, amon = anchor != null ? anchor.Mon : mon, awork = anchor != null ? anchor.Work : work;
            float sc = anchor != null ? anchor.Dpi : scale;
            string notice = settings.Alerts && settings.Snoozed(now) ? "Alerts snoozed until " + Alerts.FormatSnoozeEnd(settings.SnoozeUntilUtc, now) : "";
            // All of the pill's monitor's work area, wide and tall (the taskbar and the pill stay visible); worked out on every
            // draw, so a monitor or DPI change takes effect the next time the card opens.
            int bodyW = Painter.CardBodyWidth(amon.Right - amon.Left, awork.Right - awork.Left, sc);
            int bodyH = Painter.CardBodyHeight(amon.Bottom - amon.Top, awork.Bottom - awork.Top, sc);
            using (Bitmap b = Painter.Card(s, cfg, Palette.For(dark), sc, pinned, now, 0, links, notice, trend, failures, completed, bodyW, null, bodyH))
            {
                int m = (int)Math.Round(Painter.CardMargin * sc), gap = 0;   // the body lands exactly on the work area
                int x = at.X + at.Width / 2 - b.Width / 2;
                x = Math.Max(awork.Left - m + gap, Math.Min(awork.Right - b.Width + m - gap, x));
                int y = abar.Height > abar.Width ? at.Y - b.Height + m - gap : ZOrder.CardY(abar, amon, b.Height, m, gap);
                // Keep the card on screen: inside the work area, its top edge first.
                y = Math.Max(awork.Top - m + gap, Math.Min(awork.Bottom - b.Height + m - gap, y));
                card.Present(b, x, y);
                cardOrigin = new Point(x, y);
            }
            if (!card.Shown2) card.ShowQuiet();
            if (pinned) { if (!outside.Enabled) { outsideWasDown = true; outside.Start(); } } else outside.Stop();
        }

        void OutsideTick(object sender, EventArgs e)
        {
            if (!pinned || !card.Shown2) { outside.Stop(); return; }
            // Bit 15: held now; bit 0: pressed since the last check (catches a click shorter than the 50 ms tick).
            short st = Native.GetAsyncKeyState(0x01);
            bool held = (st & 0x8000) != 0, down = held || (st & 1) != 0;
            if (down && !outsideWasDown)
            {
                List<Rectangle> inside = new List<Rectangle>();
                if (!hiddenForShell) inside.Add(Placed);
                foreach (ExtraPill p in extras) if (!p.Hidden && p.Shown2) inside.Add(p.Placed);
                inside.Add(card.Placed);
                bool menuBusy = (menu != null && menu.Visible) || (DateTime.UtcNow - menuClosed).TotalMilliseconds < 400;
                if (Painter.ClickClosesCard(Cursor.Position, inside, menuBusy)) { card.HideQuiet(); pinned = false; outside.Stop(); }
            }
            outsideWasDown = held;
        }

        CardLink LinkAt(Point screen)
        {
            PointF p = new PointF(screen.X - cardOrigin.X, screen.Y - cardOrigin.Y);
            foreach (CardLink l in links) if (l.Rect.Contains(p)) return l;
            return null;
        }

        void CardMouseMove(object sender, MouseEventArgs e)
        {
            Cursor want = LinkAt(Cursor.Position) != null ? Cursors.Hand : Cursors.Default;
            if (card.Cursor != want) card.Cursor = want;
        }

        void PillMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            mouseDown = true; dragging = false;
            dragStartX = Cursor.Position.X; dragOrigX = Placed.X;
        }

        void PillMouseMove(object sender, MouseEventArgs e)
        {
            if (!mouseDown) return;
            int dx = Cursor.Position.X - dragStartX;
            if (filling) return;   // the fill pill has 1 place, the strip's left edge: it is never dragged
            if (!dragging && ZOrder.DragStarts(dx, scale, tb.Height > tb.Width))
            {
                dragging = true; card.HideQuiet(); pinned = false;
                if (managed) SolarityWidgets.Strip.Dragging(Handle, true);   // the host leaves it alone and keeps its slot
            }
            if (!dragging || tb.Height > tb.Width) return;
            int gap = (int)Math.Round(6 * scale);
            int x = Math.Max(tb.Left + gap, Math.Min(trayLeft - gap - Placed.Width, dragOrigX + dx));
            pos = new Point(x, Placed.Y);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, Placed.Y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Placed = new Rectangle(x, Placed.Y, Placed.Width, Placed.Height);
        }

        void PillMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { ShowMenu(); return; }
            if (e.Button != MouseButtons.Left || !mouseDown) return;
            mouseDown = false;
            if (dragging)
            {
                dragging = false;
                // Managed: the drop point sets the pills' order (saved by the strip), not a position.
                if (managed) { SolarityWidgets.Strip.Dropped(Handle); Redraw(); return; }
                settings.OffsetFromRight = (int)Math.Round((tb.Right - Placed.X) / scale);
                settings.Save();
                Redraw();
                return;
            }
            // 1 click opens the card, the next click on the same pill closes it; a click on another pill moves it there.
            pinned = Painter.ClickOpensCard(card.Shown2, anchor == null);
            anchor = null;
            if (pinned) ShowCard(); else card.HideQuiet();
        }

        void CardMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { ShowMenu(); return; }
            if (e.Button != MouseButtons.Left) return;
            CardLink l = LinkAt(Cursor.Position);
            if (l != null)
            {
                if (l.Target == "action:showall") ShowAll();
                else if (l.Target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) try { Process.Start(l.Target); } catch { }
                return;
            }
            // A click on the card itself keeps it open; the pill or a click outside closes it.
        }

        void ShowAll()
        {
            if (allView == null || allView.IsDisposed) allView = new AllViewForm(settings);
            allView.SetData(last);
            allView.Show();
            if (allView.WindowState == FormWindowState.Minimized) allView.WindowState = FormWindowState.Normal;
            allView.Activate();
            card.HideQuiet(); pinned = false;
        }

        // ------------------------------------------------ menu
        ToolStripMenuItem Item(string text, bool check, EventHandler click)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text, null, click);
            it.Checked = check;
            if (dark) it.ForeColor = Color.White;
            return it;
        }

        // The right-click menu, empty, in the theme's colours. Shared with --render (menu-*.png).
        internal static ContextMenuStrip NewMenu(bool dark)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.ShowImageMargin = true;
            if (dark) { m.Renderer = new DarkMenuRenderer(); m.BackColor = Palette.Hex("#1E1E2E"); m.ForeColor = Color.White; }
            return m;
        }

        // The menu's last block: About, the brand line (it opens solarityai.com) and Exit. Shared with --render.
        internal static ToolStripItem[] AboutItems(bool dark, EventHandler exit)
        {
            ToolStripMenuItem about = new ToolStripMenuItem("About (version " + Program.Version + ")", null, delegate { try { Process.Start(Program.HomeUrl); } catch { } });
            ToolStripMenuItem brand = new ToolStripMenuItem(Program.BrandText, null, delegate { try { Process.Start(Program.BrandUrl); } catch { } });
            ToolStripMenuItem quit = new ToolStripMenuItem("Exit", null, exit);
            if (dark) { about.ForeColor = Color.White; brand.ForeColor = Color.White; quit.ForeColor = Color.White; }
            return new ToolStripItem[] { about, brand, quit };
        }

        ToolStripMenuItem Sub(string text, params ToolStripItem[] items)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text);
            if (dark) { it.ForeColor = Color.White; it.DropDown.BackColor = Palette.Hex("#1E1E2E"); }
            it.DropDownItems.AddRange(items);
            return it;
        }

        // Saved into config.json as poll_seconds; the collector reloads the file at once.
        void SetPoll(int sec)
        {
            if (!Config.SavePollSeconds(sec)) { Tell("Could not save the refresh interval to " + Config.FilePath + ". Check that you can write to that folder."); return; }
            reloadConfig = true; wake.Set();
        }

        // Runs the repo's own uninstaller (Uninstall CI Widget (Windows).cmd); it stops and removes the widget, config stays.
        void Uninstall()
        {
            string cmd = Program.FindUninstaller();
            if (cmd == null) { Tell("The uninstaller was not found. Run \"Uninstall CI Widget (Windows).cmd\" from the folder you installed from."); return; }
            if (MessageBox.Show("Remove CI Widget from this PC?\n\nThis stops it, removes it from Windows startup and deletes the program folder. Your config in " + Config.Dir + " is kept.", "CI Widget", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Process.Start(new ProcessStartInfo("cmd.exe", "/c \"\"" + cmd + "\"\"") { WorkingDirectory = Path.GetTempPath() }); }
            catch (Exception ex) { Tell("The uninstaller could not be started (" + ex.Message + "). Run it yourself: double-click \"" + cmd + "\"."); }
        }

        void ShowMenu()
        {
            if (menu != null) menu.Dispose();
            menu = NewMenu(dark);
            menu.Closed += delegate { menuClosed = DateTime.UtcNow; };
            ToolStripMenuItem head = Item("CI Widget", false, null); head.Enabled = false;
            menu.Items.Add(head);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("Refresh now", false, delegate { refreshing = true; Redraw(); wake.Set(); }));
            menu.Items.Add(Item("Show all jobs", false, delegate { ShowAll(); }));
            menu.Items.Add(new ToolStripSeparator());
            AddAlertMenus();
            int poll = cfg.PollSeconds;
            menu.Items.Add(Sub("Refresh every",
                Item("10 seconds", poll == 10, delegate { SetPoll(10); }),
                Item("30 seconds", poll == 30, delegate { SetPoll(30); }),
                Item("1 minute", poll == 60, delegate { SetPoll(60); }),
                Item("2 minutes", poll == 120, delegate { SetPoll(120); }),
                Item("5 minutes", poll == 300, delegate { SetPoll(300); }),
                Item("10 minutes", poll == 600, delegate { SetPoll(600); })));
            menu.Items.Add(Item("Compact pill", settings.Compact, delegate { settings.Compact = !settings.Compact; settings.Save(); drawnKey = null; Housekeep(); Redraw(); }));
            menu.Items.Add(Item("Show on every taskbar", settings.AllTaskbars, delegate { settings.AllTaskbars = !settings.AllTaskbars; settings.Save(); SyncExtras(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("Edit config", false, delegate { EditConfig(); }));
            menu.Items.Add(Item("Open data folder", false, delegate { try { Directory.CreateDirectory(Config.Dir); Process.Start("explorer.exe", "\"" + Config.Dir + "\""); } catch { } }));
            bool auto = Startup.Enabled;
            menu.Items.Add(Item("Start with Windows", auto, delegate { Startup.Toggle(!auto, null, Tell); }));
            menu.Items.Add(Item("Reset position", false, delegate { settings.OffsetFromRight = -1; settings.Save(); Housekeep(); Redraw(); }));
            menu.Items.Add(Item("Uninstall...", false, delegate { Uninstall(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.AddRange(AboutItems(dark, delegate { Quit(); }));
            if (dark) foreach (ToolStripItem it in menu.Items) if (it is ToolStripSeparator) it.ForeColor = Palette.Hex("#3A3A55");
            menu.Show(Cursor.Position);
        }

        // "Snooze alerts" and "Alerts: on (...)", worded like the AI usage widgets' menus.
        void AddAlertMenus()
        {
            DateTime now = DateTime.UtcNow;
            bool snoozed = settings.Snoozed(now);
            List<ToolStripItem> sn = new List<ToolStripItem>();
            sn.Add(Item("For 1 hour", false, delegate { Snooze("1h"); }));
            sn.Add(Item("Until tomorrow morning", false, delegate { Snooze("morning"); }));
            if (snoozed) { sn.Add(new ToolStripSeparator()); sn.Add(Item("Resume alerts now", false, delegate { Snooze("off"); })); }
            ToolStripMenuItem snooze = Sub(snoozed ? "Snoozed until " + Alerts.FormatSnoozeEnd(settings.SnoozeUntilUtc, now) : "Snooze alerts", sn.ToArray());
            snooze.Enabled = settings.Alerts;
            menu.Items.Add(snooze);
            List<ToolStripItem> al = new List<ToolStripItem>();
            al.Add(Item("Show alerts", settings.Alerts, delegate { settings.Alerts = !settings.Alerts; settings.Save(); }));
            al.Add(new ToolStripSeparator());
            foreach (int m in Settings.QueueChoices)
            {
                int mm = m;
                al.Add(Item("When a run has queued " + Alerts.Minutes(m), settings.AlertQueue.Contains(m), delegate { ToggleQueueAlert(mm); }));
            }
            al.Add(Item("When a run fails", settings.AlertFailed, delegate { settings.AlertFailed = !settings.AlertFailed; settings.Save(); }));
            al.Add(new ToolStripSeparator());
            al.Add(Item("Send a test alert", false, delegate
            {
                if (!toaster.Show("CI Widget alerts work", Alerts.TestText(settings), Program.HomeUrl))
                    Tell("Windows did not accept the notification. Check that notifications are on for Windows PowerShell (Settings > System > Notifications).");
            }));
            menu.Items.Add(Sub(Alerts.MenuHeader(settings), al.ToArray()));
        }

        void Snooze(string choice)
        {
            settings.SnoozeUntilUtc = Alerts.SnoozeUntil(choice, DateTime.UtcNow);
            settings.Save();
            if (card.Shown2) ShowCard();
            RunAlerts();
        }

        void ToggleQueueAlert(int minutes)
        {
            if (settings.AlertQueue.Contains(minutes)) settings.AlertQueue.Remove(minutes); else settings.AlertQueue.Add(minutes);
            settings.AlertQueue.Sort();
            settings.Save();
        }

        static void Tell(string text)
        {
            try { MessageBox.Show(text, "CI Widget", MessageBoxButtons.OK, MessageBoxIcon.Warning); } catch { }
        }

        // Opens config.json in the user's editor, creating it from the example first.
        void EditConfig()
        {
            try
            {
                Directory.CreateDirectory(Config.Dir);
                if (!File.Exists(Config.FilePath)) Config.WriteAtomic(Config.FilePath, Config.Example);
                try { Process.Start(Config.FilePath); }
                catch { Process.Start("notepad.exe", "\"" + Config.FilePath + "\""); }
            }
            catch (Exception ex) { Program.Log(ex); }
            reloadConfig = true;
        }

        void Quit()
        {
            stopping = true; wake.Set(); tick.Stop();
            if (fgHook != IntPtr.Zero) { Native.UnhookWinEvent(fgHook); fgHook = IntPtr.Zero; }
            try { if (worker != null) worker.Join(2000); } catch { }
            card.HideQuiet(); HideQuiet();
            foreach (ExtraPill e in extras) e.HideQuiet();
            history.SaveIfDue(JobHistory.DefaultPath, DateTime.UtcNow, true);
            Watchdog.MarkExited(true);   // the watchdog leaves a widget the user closed alone
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            stopping = true; wake.Set();
            history.SaveIfDue(JobHistory.DefaultPath, DateTime.UtcNow, true);   // Windows signing out or shutting down
            base.OnFormClosing(e);
        }
    }

    // The pill on another monitor's taskbar: the same cells as the main pill; a click opens the card there.
    internal sealed class ExtraPill : LayeredForm
    {
        public readonly IntPtr Bar;
        public Native.RECT BarRect, Mon, Work;
        public float Dpi = 1f;
        public bool Hidden;
        public string Key;
        public ExtraPill(IntPtr bar) { Bar = bar; }
        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
        }
    }

    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            try
            {
                if (args.Length >= 2 && args[0] == "--render") return TestModes.Render(args[1], args.Length >= 4 && args[2] == "--work" ? args[3] : "");
                if (args.Length >= 2 && args[0] == "--probe") return TestModes.Probe(args[1]);
                if (args.Length >= 2 && args[0] == "--selftest") return TestModes.SelfTest(args[1]);
                if (args.Length >= 1 && args[0] == "--install") return SelfInstall.Install(InstallArgs.Parse(args, 1));
                if (args.Length >= 1 && args[0] == "--uninstall") return SelfInstall.Uninstall(InstallArgs.Parse(args, 1));
                if (args.Length >= 1 && args[0] == "--watchdog") return Watchdog.Run();
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "ciwidget-error.txt"), ex.ToString()); } catch { }
                return 2;
            }

            bool created;
            using (Mutex single = new Mutex(true, @"Local\CIWidget.Single", out created))
            {
                if (!created) return 0;
                Watchdog.MarkExited(false);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log(e.Exception); };
                try { Application.Run(new WidgetForm()); }
                finally { try { SolarityWidgets.Strip.Close(); } catch { } }
            }
            return 0;
        }

        public const string Version = "1.17.0";   // the top release in CHANGELOG.md (checked by windows/tests/scripts-test.ps1)
        public const string HomeUrl = "https://github.com/Solarity-AI/github-actions-monitor-widget";
        // The right-click menu's brand line (never on the pill), and the site it opens. Same text on GNOME and macOS.
        public const string BrandText = "by Solarity AI · solarityai.com";
        public const string BrandUrl = "https://solarityai.com";

        // The repo's uninstaller: the copy the installer put beside the installed exe (run from a temp copy, because it
        // deletes that folder), or the one at the repo root when running from windows\bin. null = not found.
        public static string FindUninstaller()
        {
            const string name = "Uninstall CI Widget (Windows).cmd";
            try
            {
                string dir = Path.GetDirectoryName(SelfInstall.ExePath);
                DirectoryInfo here = new DirectoryInfo(dir), up = here.Parent;
                if (up != null && up.Parent != null && string.Equals(here.Name, "bin", StringComparison.OrdinalIgnoreCase) && string.Equals(up.Name, "windows", StringComparison.OrdinalIgnoreCase))
                {
                    string root = Path.Combine(up.Parent.FullName, name);
                    if (File.Exists(root)) return root;
                }
                string beside = Path.Combine(dir, name);
                if (!File.Exists(beside)) return null;
                string tmp = Path.Combine(Path.GetTempPath(), "ciwidget-uninstall-" + Guid.NewGuid().ToString("N") + ".cmd");
                File.Copy(beside, tmp, true);
                return tmp;
            }
            catch { return null; }
        }

        public const long LogCap = 256 * 1024;

        public static void Log(Exception ex)
        {
            LogLine(Path.Combine(Config.Dir, "error.log"), ex.ToString(), LogCap);
        }

        // 1 time-stamped line in a log file (error.log, alerts.log, watchdog.log), the file kept under cap bytes.
        public static void LogLine(string path, string line, long cap)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                AppendCapped(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture) + line + "\r\n", cap);
            }
            catch { }
        }

        public static void AppendCapped(string path, string text, long cap)
        {
            FileInfo fi = new FileInfo(path);
            if (fi.Exists && fi.Length + Encoding.UTF8.GetByteCount(text) > cap)
            {
                string old = File.ReadAllText(path);
                int keep = (int)Math.Min(old.Length, cap / 2);
                string tail = old.Substring(old.Length - keep);
                int nl = tail.IndexOf('\n');
                File.WriteAllText(path, nl >= 0 ? tail.Substring(nl + 1) : "");
            }
            File.AppendAllText(path, text);
        }
    }
}
