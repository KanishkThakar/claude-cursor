// pixels.cs - screenshot-based background control for claude-control, plus sessions, log and doctor.
// Copyright (c) 2026 Kanishk Thakar. MIT License - https://github.com/KanishkThakar/claude-cursor
//
// shot captures one window even when others cover it (PrintWindow). clickat, scrollat, text and key
// send window messages to that window only, so the user's pointer and keyboard are never used.
// Some apps ignore posted messages (many games, some custom canvases): check with another shot.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeControl
{
    static partial class W
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public RECT CaretRect; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int cb; public string Reserved, Desktop, Title; public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
            public short ShowWindow, cbReserved2; public IntPtr Reserved2, In, Out, Err;
        }
        [StructLayout(LayoutKind.Sequential)] public struct PROCESS_INFORMATION { public IntPtr Process, Thread; public int Pid, Tid; }
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] public static extern IntPtr ChildWindowFromPointEx(IntPtr h, POINT p, uint flags);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(int tid, ref GUITHREADINFO i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [StructLayout(LayoutKind.Sequential)] public struct LASTINPUT { public int Size, Time; }
        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUT i);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint c, uint t);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);

        // Start a program without activating its window. Returns the process id, or 0.
        public static int Launch(string cmdline)
        {
            var si = new STARTUPINFO(); si.cb = Marshal.SizeOf(typeof(STARTUPINFO)); si.Flags = 1; si.ShowWindow = 4; // SW_SHOWNOACTIVATE
            PROCESS_INFORMATION pi;
            if (!CreateProcess(null, new StringBuilder(cmdline), IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /* no console */, IntPtr.Zero, null, ref si, out pi)) return 0;
            CloseHandle(pi.Process); CloseHandle(pi.Thread);
            return pi.Pid;
        }
    }

    static partial class Program
    {
        // ---------- sessions and their cursor ----------
        static bool autoCursor;
        static string Who() { return Session.Length > 0 ? "Claude (" + Session + ")" : "Claude"; }

        // True when this session's cursor is running, starting it first if --cursor was given.
        static bool EnsureCursor(IntPtr hwnd)
        {
            if (CursorOn()) return true;
            if (!autoCursor) return false;
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "claude-ghost.exe");
            if (!File.Exists(exe)) { Console.Error.WriteLine("cursor not built: run  claude-cursor build"); autoCursor = false; return false; }
            var f = W.Frame(hwnd);
            int x = (f.L + f.R) / 2, y = (f.T + f.B) / 2;
            CursorState(x, y, Who(), false, hwnd.ToInt64());
            // UseShellExecute: the cursor outlives us and must not hold our stdout open.
            var psi = new ProcessStartInfo(exe, "\"" + Path.Combine(Dir, "state.txt") + "\" " + x + " " + y + " " + hwnd.ToInt64()) { UseShellExecute = true };
            using (var p = Process.Start(psi)) File.WriteAllText(Path.Combine(Dir, "pid"), p.Id.ToString(), Utf8);
            System.Threading.Thread.Sleep(500);
            return CursorOn();
        }

        static int Sessions()
        {
            var dirs = new List<string>(); dirs.Add(Root);
            string sd = Path.Combine(Root, "sessions");
            if (Directory.Exists(sd)) dirs.AddRange(Directory.GetDirectories(sd));
            string keep = Dir;
            foreach (string d in dirs)
            {
                Dir = d; long hv = 0;
                string f = Path.Combine(d, "refs.txt");
                if (File.Exists(f)) { var l = File.ReadAllLines(f, Utf8); if (l.Length > 0) long.TryParse(l[0], out hv); }
                string win = hv != 0 && W.IsWindow(new IntPtr(hv)) ? "\"" + Short(W.Title(new IntPtr(hv)), 50) + "\"" : "-";
                Console.WriteLine(string.Format("{0,-20} cursor:{1,-4} window:{2}", d == Root ? "(default)" : Path.GetFileName(d), CursorOn() ? "on" : "off", win));
            }
            Dir = keep;
            return 0;
        }

        // ---------- opt-in action log (never stores typed text) ----------
        static string logDetail = "";
        static readonly string[] Logged = { "click", "clickat", "type", "text", "key", "focus", "scroll", "scrollat", "open", "browser" };
        static void Log(string cmd, int code)
        {
            string f = Path.Combine(Dir, "actions.log");
            if (!File.Exists(f) || Array.IndexOf(Logged, cmd) < 0) return;
            try
            {
                if (new FileInfo(f).Length > 1000000) { var l = File.ReadAllLines(f, Utf8); File.WriteAllLines(f, new List<string>(l).GetRange(l.Length / 2, l.Length - l.Length / 2).ToArray(), Utf8); }
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + cmd + "  " + Clean(logDetail) + "  " + (code == 0 ? "ok" : "failed") + "\n", Utf8);
            }
            catch (IOException) { }
        }
        static int ShowLog(Opts o)
        {
            string f = Path.Combine(Dir, "actions.log"), a = o.Pos.Count > 0 ? o.Pos[0] : "";
            if (a == "on") { if (!File.Exists(f)) File.WriteAllText(f, "", Utf8); Console.WriteLine("logging actions to " + f); return 0; }
            if (a == "off") { File.Delete(f); Console.WriteLine("log off and deleted"); return 0; }
            if (!File.Exists(f)) return Fail("the log is off (turn it on: claude-control log on)");
            if (a == "clear") { File.WriteAllText(f, "", Utf8); Console.WriteLine("log cleared"); return 0; }
            int n = IntOpt(o, "last", 50);
            var lines = File.ReadAllLines(f, Utf8);
            for (int i = Math.Max(0, lines.Length - n); i < lines.Length; i++) Console.WriteLine(lines[i]);
            return 0;
        }

        static int IntOpt(Opts o, string k, int dflt) { int v; string s = Get(o, k); return s != null && int.TryParse(s, out v) ? v : dflt; }

        // ---------- doctor ----------
        static int Doctor()
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            Console.WriteLine("Windows:        " + Environment.OSVersion.Version);
            Console.WriteLine("cursor built:   " + (File.Exists(Path.Combine(here, "claude-ghost.exe")) ? "yes" : "no (claude-cursor build)"));
            bool onPath = false;
            foreach (string p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                try { if (p.Length > 0 && File.Exists(Path.Combine(p.Trim('"'), "claude-control.cmd"))) onPath = true; } catch (ArgumentException) { }
            Console.WriteLine("on PATH:        " + (onPath ? "yes" : "no (run install.cmd, then open a new terminal)"));
            Console.WriteLine("UI Automation:  " + (uia.GetRootElement() != null ? "ok" : "failed"));
            Console.WriteLine("windows seen:   " + TopWindows().Count);
            Console.WriteLine("Chrome:         " + (FindBrowser("chrome") ?? "not found"));
            Console.WriteLine("Edge:           " + (FindBrowser("edge") ?? "not found"));
            Console.WriteLine("extension:      not needed (claude-control browser open URL)");
            return 0;
        }

        // ---------- scroll and wait (UI Automation) ----------
        static int Scroll(Opts o)
        {
            var t = Resolve(o.Pos.Count > 0 ? o.Pos[0] : null); if (t == null) return 1;
            string dir = o.Pos.Count > 1 ? o.Pos[1] : "";
            bool into = Get(o, "into-view") != null;
            if (!into && dir != "up" && dir != "down") return Fail("scroll REF up|down, or scroll REF --into-view");
            logDetail = t.Type + " " + (into ? "into view" : dir);
            Point(t, "scrolling", false);
            if (into)
            {
                var si = Pattern<IUIAutomationScrollItemPattern>(t.El, P.PScrollItem);
                if (si == null) { Rest(t); return Fail(t.Ref + " can't be scrolled into view (no ScrollItemPattern)"); }
                si.ScrollIntoView();
            }
            else
            {
                var sp = Pattern<IUIAutomationScrollPattern>(t.El, P.PScroll);
                if (sp == null) { Rest(t); return Fail(t.Ref + " is not scrollable (no ScrollPattern); try shot + scrollat"); }
                sp.Scroll(2, dir == "down" ? 3 : 0);   // one page
            }
            Rest(t);
            Console.WriteLine("scrolled " + t.Ref);
            return 0;
        }

        static int Wait(Opts o)
        {
            string name = Get(o, "name"), type = Get(o, "type"); bool gone = Get(o, "gone") != null;
            if (name == null && type == null) return Fail("wait --app APP --name TEXT [--type T] [--gone] [--timeout S]");
            var end = DateTime.UtcNow.AddSeconds(IntOpt(o, "timeout", 10));
            while (true)
            {
                IntPtr h = FindWindow(o); bool seen = false;
                if (h != IntPtr.Zero)
                    try
                    {
                        foreach (var kv in Walk(h, 5000, false))
                            if ((name == null || kv.Key.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) &&
                                (type == null || string.Equals(kv.Key.Type, type, StringComparison.OrdinalIgnoreCase))) { seen = true; break; }
                    }
                    catch (COMException) { }   // the window changed while we were reading it
                if (seen != gone) { Console.WriteLine(gone ? "gone" : "found"); return 0; }
                if (DateTime.UtcNow > end) return Fail("timed out");
                System.Threading.Thread.Sleep(250);
            }
        }

        // ---------- screenshots ----------
        const int MaxSide = 1400;   // larger images get downscaled by vision models, which breaks coordinates
        static string ShotPath(Opts o)
        {
            string p = Get(o, "out");
            if (p == null) { string d = Path.Combine(Dir, "shots"); Directory.CreateDirectory(d); p = Path.Combine(d, "shot-" + DateTime.Now.ToString("HHmmss-fff") + ".png"); }
            return Path.GetFullPath(p);
        }

        static int Shot(Opts o)
        {
            IntPtr h = FindWindow(o);
            if (h == IntPtr.Zero) return Fail("no visible window for that target: shot --app APP [--title T] or --window HWND");
            if (W.IsIconic(h))
            {
                if (Get(o, "restore") == null) return Fail("that window is minimised, so it has no picture; add --restore to reopen it behind the other windows");
                W.ShowWindow(h, 4);                                                    // restore without activating
                W.SetWindowPos(h, new IntPtr(1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);        // to the bottom
                System.Threading.Thread.Sleep(500);
            }
            W.RECT wr; W.GetWindowRect(h, out wr); var fr = W.Frame(h);
            int w = fr.R - fr.L, ht = fr.B - fr.T;
            if (w < 1 || ht < 1) return Fail("that window has no size");
            double scale = Math.Min(1.0, (double)MaxSide / Math.Max(w, ht));
            string path = ShotPath(o);
            using (var full = new Bitmap(wr.R - wr.L, wr.B - wr.T, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(full))
                {
                    IntPtr dc = g.GetHdc(); bool ok;
                    try { ok = W.PrintWindow(h, dc, 2); } finally { g.ReleaseHdc(dc); }   // 2 = include GPU-drawn content
                    if (!ok) return Fail("Windows could not capture that window");
                }
                using (var img = new Bitmap((int)Math.Round(w * scale), (int)Math.Round(ht * scale), PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(img))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(full, new Rectangle(0, 0, img.Width, img.Height), new Rectangle(fr.L - wr.L, fr.T - wr.T, w, ht), GraphicsUnit.Pixel);
                    }
                    img.Save(path, ImageFormat.Png);
                    Console.WriteLine(path);
                    Console.WriteLine("window " + h.ToInt64() + " \"" + W.Title(h) + "\" " + img.Width + "x" + img.Height + "; use pixels of this image with clickat and scrollat");
                }
            }
            File.WriteAllText(Path.Combine(Dir, "shot"), h.ToInt64() + " " + w + " " + ht + " " + scale.ToString("R", Inv), Utf8);
            return 0;
        }
        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        // Turn a point in the last screenshot into a screen point. Refuses if the window has since changed size.
        static bool FromShot(Opts o, out IntPtr h, out int x, out int y)
        {
            h = IntPtr.Zero; x = y = 0; double px, py;
            if (o.Pos.Count < 2 || !double.TryParse(o.Pos[0], System.Globalization.NumberStyles.Float, Inv, out px) || !double.TryParse(o.Pos[1], System.Globalization.NumberStyles.Float, Inv, out py))
            { Fail("give X Y from the last screenshot"); return false; }
            string f = Path.Combine(Dir, "shot");
            if (!File.Exists(f)) { Fail("take a screenshot first: claude-control shot --app APP"); return false; }
            var p = File.ReadAllText(f).Trim().Split(' ');
            h = new IntPtr(long.Parse(p[0])); int w = int.Parse(p[1]), ht = int.Parse(p[2]); double scale = double.Parse(p[3], Inv);
            if (!W.IsWindow(h)) { Fail("that window is gone"); return false; }
            if (W.IsIconic(h)) { Fail("that window is minimised; run shot --restore"); return false; }
            var fr = W.Frame(h);
            if (fr.R - fr.L != w || fr.B - fr.T != ht) { Fail("the window changed size; take a new screenshot"); return false; }
            if (px < 0 || py < 0 || px >= w * scale || py >= ht * scale) { Fail("that point is outside the screenshot"); return false; }
            x = fr.L + (int)(px / scale); y = fr.T + (int)(py / scale);
            return true;
        }

        static IntPtr ChildAt(IntPtr h, int x, int y)
        {
            while (true)
            {
                var p = new W.POINT { X = x, Y = y }; W.ScreenToClient(h, ref p);
                IntPtr c = W.ChildWindowFromPointEx(h, p, 7);   // skip invisible, disabled, transparent
                if (c == IntPtr.Zero || c == h) return h;
                h = c;
            }
        }
        static IntPtr Pack(int lo, int hi) { return new IntPtr(unchecked((int)(((uint)(ushort)(short)hi << 16) | (ushort)(short)lo))); }
        static void Post(IntPtr h, uint m, int w, IntPtr l)
        {
            if (W.PostMessage(h, m, new IntPtr(w), l)) return;
            int e = Marshal.GetLastWin32Error();
            throw new IOException(e == 5 ? "Windows blocked it: that app runs as administrator and this doesn't" : "could not reach that window (error " + e + ")");
        }
        // Some apps bring themselves forward when used. Put the user's window back, unless the user
        // has touched the mouse or keyboard since: then the change may be theirs.
        static int touchedPid;
        static void GiveBack(IntPtr before, int began)
        {
            IntPtr now = W.GetForegroundWindow(); int pid;
            if (now == before || before == IntPtr.Zero || touchedPid == 0 || !W.IsWindow(before)) return;
            W.GetWindowThreadProcessId(now, out pid); if (pid != touchedPid) return;
            var li = new W.LASTINPUT { Size = 8 };
            if (W.GetLastInputInfo(ref li) && unchecked(li.Time - began) > 0) return;
            W.SetForegroundWindow(before); System.Threading.Thread.Sleep(50);
            if (W.GetForegroundWindow() != before) Console.WriteLine("note: the app brought its own window forward");
        }

        static int ClickAt(Opts o)
        {
            IntPtr h; int x, y; if (!FromShot(o, out h, out x, out y)) return 1;
            bool right = Get(o, "right") != null, dbl = Get(o, "double") != null;
            IntPtr child = ChildAt(h, x, y);
            logDetail = W.Proc(h) + " " + o.Pos[0] + "," + o.Pos[1];
            File.WriteAllText(Path.Combine(Dir, "input"), child.ToInt64().ToString(), Utf8);   // where text and key go
            PointAt(h, new double[] { x, y, 0, 0 }, "clicking", true);
            string how = null;
            if (!right && !dbl && Get(o, "raw") == null)
            {
                // Prefer a real UI Automation action on the smallest actionable element under the point.
                IUIAutomationElement best = null; double area = double.MaxValue; Item bi = null;
                foreach (var kv in Walk(h, 5000, false))
                {
                    var it = kv.Key;
                    if (x < it.X || y < it.Y || x >= it.X + it.Wd || y >= it.Y + it.Ht) continue;
                    if ((double)it.Wd * it.Ht >= area || B(Prop(kv.Value, P.IsOffscreen))) continue;
                    // An edit field or document needs a caret, not a pattern: let the message click handle it.
                    bool act = it.Type != "Edit" && it.Type != "Document" && (it.Pats.Contains("invoke") || it.Pats.Contains("toggle") || it.Pats.Contains("select") || it.Pats.Contains("expand"));
                    if (!act && it.Type != "Edit" && it.Type != "Document") continue;
                    area = (double)it.Wd * it.Ht; best = act ? kv.Value : null; bi = it;
                }
                if (best != null) { how = Activate(best); if (how != null) how += " " + bi.Type + " \"" + Short(bi.Name, 50) + "\""; }
            }
            if (how == null)
            {
                var p = new W.POINT { X = x, Y = y }; W.ScreenToClient(child, ref p); IntPtr l = Pack(p.X, p.Y);
                uint down = right ? 0x204u : 0x201u; int mk = right ? 2 : 1;
                Post(child, 0x200, 0, l); Post(child, down, mk, l); Post(child, down + 1, 0, l);
                if (dbl) { Post(child, down + 2, mk, l); Post(child, down + 1, 0, l); }
                bool covered = W.GetAncestor(W.WindowFromPoint(new W.POINT { X = x, Y = y }), 2) != W.GetAncestor(h, 2);
                how = covered ? "sent a click, but another window covers that spot and some apps ignore such clicks (check with shot)" : "sent a click to the window (check with shot)";
            }
            System.Threading.Thread.Sleep(120);
            RestAt(h);
            Console.WriteLine(how);
            return 0;
        }

        static int ScrollAt(Opts o)
        {
            IntPtr h; int x, y; if (!FromShot(o, out h, out x, out y)) return 1;
            string dir = o.Pos.Count > 2 ? o.Pos[2] : ""; int n = 3;
            if (dir != "up" && dir != "down") return Fail("scrollat X Y up|down [NOTCHES]");
            if (o.Pos.Count > 3) int.TryParse(o.Pos[3], out n);
            n = Math.Max(1, Math.Min(50, n)); logDetail = W.Proc(h) + " " + dir + " " + n;
            PointAt(h, new double[] { x, y, 0, 0 }, "scrolling", false);
            IntPtr child = ChildAt(h, x, y);
            for (int i = 0; i < n; i++) { Post(child, 0x20A, (dir == "up" ? 120 : -120) << 16, Pack(x, y)); System.Threading.Thread.Sleep(15); }
            RestAt(h);
            Console.WriteLine("sent " + n + " wheel steps " + dir + " (check with shot)");
            return 0;
        }

        // The control text and key go to: the app's own focused control, else the last one clicked.
        static IntPtr InputTarget(out IntPtr top)
        {
            top = IntPtr.Zero; long v; string f = Path.Combine(Dir, "input");
            if (!File.Exists(f) || !long.TryParse(File.ReadAllText(f), out v) || !W.IsWindow(new IntPtr(v))) { Fail("click the field first: shot, then clickat X Y"); return IntPtr.Zero; }
            IntPtr c = new IntPtr(v); top = W.GetAncestor(c, 2);
            int pid; var gi = new W.GUITHREADINFO(); gi.Size = Marshal.SizeOf(typeof(W.GUITHREADINFO));
            if (W.GetGUIThreadInfo(W.GetWindowThreadProcessId(c, out pid), ref gi) && gi.Focus != IntPtr.Zero && W.GetAncestor(gi.Focus, 2) == top) return gi.Focus;
            return c;
        }

        static int PostText(Opts o)
        {
            string text = string.Join(" ", o.Pos.ToArray()); if (text.Length == 0) return Fail("text TEXT");
            IntPtr top, c = InputTarget(out top); if (c == IntPtr.Zero) return 1;
            logDetail = W.Proc(top) + " " + text.Length + " chars";
            foreach (char ch in text.Replace("\r\n", "\r").Replace('\n', '\r')) { Post(c, 0x102, ch, new IntPtr(1)); System.Threading.Thread.Sleep(4); }
            Console.WriteLine("sent " + text.Length + " characters (check with shot)");
            return 0;
        }

        static readonly Dictionary<string, int> Vk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) {
            { "enter", 13 }, { "tab", 9 }, { "escape", 27 }, { "esc", 27 }, { "backspace", 8 }, { "delete", 46 }, { "space", 32 }, { "home", 36 }, { "end", 35 },
            { "pageup", 33 }, { "pagedown", 34 }, { "left", 37 }, { "up", 38 }, { "right", 39 }, { "down", 40 },
            { "f1", 112 }, { "f2", 113 }, { "f3", 114 }, { "f4", 115 }, { "f5", 116 }, { "f6", 117 }, { "f7", 118 }, { "f8", 119 }, { "f9", 120 }, { "f10", 121 }, { "f11", 122 }, { "f12", 123 } };

        static int PostKey(Opts o)
        {
            string k = o.Pos.Count > 0 ? o.Pos[0] : ""; int vk;
            if (k.Contains("+")) return Fail("key combinations can't be sent in the background (Windows reads Ctrl, Alt and Shift from the real keyboard); use the app's menu or button instead");
            if (!Vk.TryGetValue(k, out vk)) return Fail("key NAME: " + string.Join(", ", new List<string>(Vk.Keys).ToArray()));
            IntPtr top, c = InputTarget(out top); if (c == IntPtr.Zero) return 1;
            logDetail = W.Proc(top) + " " + k;
            int scan = (int)W.MapVirtualKey((uint)vk, 0), ext = vk >= 33 && vk <= 46 ? 1 << 24 : 0;
            Post(c, 0x100, vk, new IntPtr(1 | scan << 16 | ext)); Post(c, 0x101, vk, new IntPtr(unchecked((int)0xC0000001) | scan << 16 | ext));
            Console.WriteLine("sent " + k + " (check with shot)");
            return 0;
        }

        // ---------- open a program without taking focus ----------
        static string Quote(string s)
        {
            if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return s;
            return "\"" + System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(s, "(\\\\*)\"", "$1$1\\\""), "(\\\\+)$", "$1$1") + "\"";
        }
        static int Open(Opts o)
        {
            if (o.Pos.Count == 0) return Fail("open PROGRAM [ARGS]");
            logDetail = Path.GetFileName(o.Pos[0]);
            var known = new HashSet<IntPtr>(TopWindows());
            var sb = new List<string>(); foreach (string s in o.Pos) sb.Add(Quote(s));
            if (W.Launch(string.Join(" ", sb.ToArray())) == 0) return Fail("could not start " + o.Pos[0] + " (give its full path)");
            for (int i = 0; i < 40; i++)
            {
                System.Threading.Thread.Sleep(250);
                foreach (var h in TopWindows())
                    if (!known.Contains(h))
                    {
                        System.Threading.Thread.Sleep(300);
                        Console.WriteLine("opened window " + h.ToInt64() + " " + W.Proc(h) + " \"" + Short(W.Title(h), 60) + "\"");
                        W.GetWindowThreadProcessId(h, out touchedPid);
                        return 0;
                    }
            }
            Console.WriteLine("started, but no new window yet (see: claude-control windows)");
            return 0;
        }
    }
}
