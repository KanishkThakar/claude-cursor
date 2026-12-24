// browser.cs - claude-control browser: drive Chrome or Edge in the background, without an extension.
// Copyright (c) 2026 Kanishk Thakar. MIT License - https://github.com/KanishkThakar/claude-cursor
//
// Talks to the browser over its own DevTools protocol on 127.0.0.1. Chrome only allows this on a
// separate profile, so Claude gets its own (%LOCALAPPDATA%\claude-ghost\browsers\NAME). It never opens
// or copies the user's everyday profile; the user signs in there once and the profile remembers it.
// Each profile is its own browser, each has any number of tabs, and commands can run in parallel.
// While a profile is open, other programs running as the same Windows user could also connect to it.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Dict = System.Collections.Generic.Dictionary<string, object>;

namespace ClaudeControl
{
    class CdpException : Exception { public CdpException(string m) : base(m) { } }

    // One connection to one browser. Commands are sent one at a time.
    class Cdp : IDisposable
    {
        readonly ClientWebSocket ws = new ClientWebSocket();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 };
        int id;
        public string SessionId; public bool AcceptDialogs; public string DialogNote;

        public Cdp(string url)
        {
            try { using (var c = new CancellationTokenSource(4000)) ws.ConnectAsync(new Uri(url), c.Token).Wait(); }
            catch (AggregateException) { throw new CdpException("can't connect"); }
        }

        static object[] Arr(object v) { var a = v as ArrayList; return a != null ? a.ToArray() : (v as object[] ?? new object[0]); }
        public static object[] List(Dict d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? Arr(v) : new object[0]; }
        public static Dict Obj(Dict d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as Dict : null; }
        public static string Str(Dict d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : ""; }
        public static double Num(object v) { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); }
        // P("a", 1, "b", 2) -> { a: 1, b: 2 }
        public static Dict P(params object[] kv) { var d = new Dict(); for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; return d; }

        void Send(int n, string method, Dict p, string session)
        {
            var m = P("id", n, "method", method, "params", p ?? new Dict()); if (session != null) m["sessionId"] = session;
            var b = Encoding.UTF8.GetBytes(json.Serialize(m));
            ws.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Text, true, CancellationToken.None).Wait();
        }

        public Dict Call(string method, Dict p, int timeoutMs = 20000, bool browser = false)
        {
            int n = ++id;
            try
            {
                Send(n, method, p, browser ? null : SessionId);
                using (var cts = new CancellationTokenSource(timeoutMs))
                {
                    var buf = new byte[65536];
                    while (true)
                    {
                        var ms = new MemoryStream(); WebSocketReceiveResult r;
                        do
                        {
                            r = ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token).Result;
                            if (r.MessageType == WebSocketMessageType.Close) throw new CdpException("the browser closed");
                            ms.Write(buf, 0, r.Count);
                        } while (!r.EndOfMessage);
                        var msg = json.Deserialize<Dict>(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
                        if (msg.ContainsKey("id") && Convert.ToInt32(msg["id"]) == n)
                        {
                            var err = Obj(msg, "error"); if (err != null) throw new CdpException(Str(err, "message"));
                            return Obj(msg, "result") ?? new Dict();
                        }
                        // An alert or confirm blocks the page until answered. Cancel it unless told otherwise.
                        if (Str(msg, "method") == "Page.javascriptDialogOpening")
                        {
                            var d = Obj(msg, "params");
                            DialogNote = (AcceptDialogs ? "accepted" : "cancelled") + " a " + Str(d, "type") + " dialog: \"" + Str(d, "message") + "\"" + (AcceptDialogs ? "" : " (repeat with --accept-dialog to accept)");
                            Send(++id, "Page.handleJavaScriptDialog", P("accept", AcceptDialogs), SessionId);
                        }
                    }
                }
            }
            catch (AggregateException e)
            {
                if (e.GetBaseException() is OperationCanceledException) throw new CdpException(method + " timed out");
                throw new CdpException("lost the connection to the browser");
            }
        }

        public object Eval(string js)
        {
            var r = Call("Runtime.evaluate", P("expression", js, "returnByValue", true, "awaitPromise", true, "userGesture", true));
            return Value(r);
        }
        public object OnNode(int node, string fn, params object[] args)
        {
            var o = Obj(Call("DOM.resolveNode", P("backendNodeId", node)), "object");
            var a = new List<object>(); foreach (var x in args) a.Add(P("value", x));
            return Value(Call("Runtime.callFunctionOn", P("objectId", Str(o, "objectId"), "functionDeclaration", fn, "arguments", a, "returnByValue", true, "userGesture", true)));
        }
        static object Value(Dict r)
        {
            var ex = Obj(r, "exceptionDetails");
            if (ex != null) { string d = Str(Obj(ex, "exception"), "description"); throw new CdpException("page error: " + (d.Length > 0 ? d : Str(ex, "text"))); }
            object v; var o = Obj(r, "result"); return o != null && o.TryGetValue("value", out v) ? v : null;
        }
        public void Dispose() { ws.Dispose(); }
    }

    static partial class Program
    {
        const string BrowserHelp =
@"claude-control browser COMMAND        Chrome or Edge in the background. No extension, no Claude login.
  open [URL] [--profile P] [--browser chrome|edge|PATH] [--headless]    start (or reuse) a browser
  list | close [--profile P]                                            browsers / quit one
  new [URL] [--tab NAME] [--new-window] | tabs | closetab               tabs
  goto URL | back | reload
  snap [--all]                        numbered elements: b12 button ""Save""
  click REF|X Y [--right] [--double]  type REF TEXT [--append] [--submit]
  key NAME (Enter, Tab, Ctrl+A ...)   scroll up|down [PIXELS] | scroll REF
  read [REF] | shot [--full] [--out F] | wait TEXT [--gone] [--timeout S]
  upload REF FILE... | eval JS
Options: --tab NAME picks a tab (default: this session's last one). --profile NAME picks a browser
(default: the session name). --accept-dialog accepts alert/confirm boxes, which are cancelled otherwise.";

        static string BrowsersDir { get { return Path.Combine(Root, "browsers"); } }

        static string FindBrowser(string name)
        {
            if (name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0) return File.Exists(name) ? Path.GetFullPath(name) : null;
            string exe = name == "edge" ? "msedge.exe" : name + ".exe";
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
                using (var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                {
                    string p = k == null ? null : k.GetValue("") as string;
                    if (p != null && File.Exists(p.Trim('"'))) return p.Trim('"');
                }
            return null;
        }

        static Cdp Connect(string profile)
        {
            string f = Path.Combine(Path.Combine(BrowsersDir, profile), "DevToolsActivePort");
            if (!File.Exists(f)) return null;
            string[] l;
            try { l = File.ReadAllLines(f); } catch (IOException) { return null; }   // still being written
            int port; if (l.Length < 2 || !int.TryParse(l[0], out port)) return null;
            try { return new Cdp("ws://127.0.0.1:" + port + l[1]); } catch (CdpException) { return null; }
        }

        static Cdp OpenBrowser(string profile, Opts o, out bool started)
        {
            started = false;
            // One launcher at a time per profile, so parallel sessions share one browser instead of racing.
            using (var mx = new Mutex(false, "claude-control-browser-" + profile))
            {
                bool got; try { got = mx.WaitOne(30000); } catch (AbandonedMutexException) { got = true; }
                if (!got) throw new CdpException("another command is still starting this browser");
                try
                {
                    var c = Connect(profile); if (c != null) return c;
                    string want = Get(o, "browser"), exe = want != null ? FindBrowser(want) : FindBrowser("chrome") ?? FindBrowser("edge");
                    if (exe == null) throw new CdpException("Chrome or Edge not found; pass --browser PATH");
                    string dir = Path.Combine(BrowsersDir, profile); Directory.CreateDirectory(dir);
                    string portFile = Path.Combine(dir, "DevToolsActivePort"); File.Delete(portFile);
                    string cmd = Quote(exe) + " --remote-debugging-port=0 --remote-debugging-address=127.0.0.1 " + Quote("--user-data-dir=" + dir)
                        + " --no-first-run --no-default-browser-check --hide-crash-restore-bubble"
                        // Keep covered windows and unselected tabs running at full speed.
                        + " --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling"
                        + " --disable-features=CalculateNativeWinOcclusion" + (Get(o, "headless") != null ? " --headless=new" : "") + " about:blank";
                    if (W.Launch(cmd) == 0) throw new CdpException("could not start " + exe);
                    for (int i = 0; i < 80; i++) { Thread.Sleep(250); c = Connect(profile); if (c != null) { started = true; return c; } }
                    throw new CdpException("the browser did not answer. If a window of this profile is already open, close it and try again");
                }
                finally { mx.ReleaseMutex(); }
            }
        }

        static List<Dict> Pages(Cdp c)
        {
            var l = new List<Dict>();
            foreach (Dict t in Cdp.List(c.Call("Target.getTargets", null, 20000, true), "targetInfos"))
                if (Cdp.Str(t, "type") == "page" && !Cdp.Str(t, "url").StartsWith("devtools://")) l.Add(t);
            return l;
        }
        // Tab names are one small file each, so parallel sessions never rewrite a shared list.
        static string TabFile(string profile, string name) { return Path.Combine(Path.Combine(Path.Combine(BrowsersDir, profile), "claude-tabs"), name.ToLowerInvariant()); }
        static void NameTab(string profile, string name, string target)
        {
            string f = TabFile(profile, name); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, target, Utf8);
        }
        static void UseTab(string profile, string target) { File.WriteAllText(Path.Combine(Dir, "tab-" + profile), target, Utf8); }

        static string NewTab(Cdp c, string profile, Opts o)
        {
            string name = Get(o, "tab");
            if (name != null && !ValidName(name)) throw new CdpException("tab names use letters, digits, - and _ (max 32)");
            var p = Cdp.P("url", "about:blank", "background", true); if (Get(o, "new-window") != null) p["newWindow"] = true;
            string t = Cdp.Str(c.Call("Target.createTarget", p, 20000, true), "targetId");
            if (name != null) NameTab(profile, name, t);
            UseTab(profile, t); return t;
        }

        static string PickTab(Cdp c, string profile, Opts o)
        {
            string name = Get(o, "tab"), id = null; var pages = Pages(c);
            string f = name != null ? TabFile(profile, ValidName(name) ? name : "-") : Path.Combine(Dir, "tab-" + profile);
            if (File.Exists(f)) id = File.ReadAllText(f).Trim();
            foreach (var t in pages)
            {
                string tid = Cdp.Str(t, "targetId");
                if (tid == id || (name != null && name.Length >= 6 && tid.StartsWith(name, StringComparison.OrdinalIgnoreCase))) { if (name != null) UseTab(profile, tid); return tid; }
            }
            throw new CdpException(name != null ? "no tab named " + name + " (see: browser tabs)" : "this session has no open tab; run  browser new URL  or pass --tab NAME");
        }

        static void Attach(Cdp c, string target)
        {
            c.SessionId = Cdp.Str(c.Call("Target.attachToTarget", Cdp.P("targetId", target, "flatten", true), 20000, true), "sessionId");
            c.Call("Page.enable", null);
            // The page behaves as if focused, although neither its tab nor its window is.
            c.Call("Emulation.setFocusEmulationEnabled", Cdp.P("enabled", true));
        }

        static string Loader(Cdp c) { return Cdp.Str(Cdp.Obj(Cdp.Obj(c.Call("Page.getFrameTree", null), "frameTree"), "frame"), "loaderId"); }

        static string FixUrl(string u)
        {
            if (u.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) throw new CdpException("use eval for scripts");
            if (u.Contains("://") || u.StartsWith("about:") || u.StartsWith("data:")) return u;
            return (u.StartsWith("localhost") || u.StartsWith("127.0.0.1") ? "http://" : "https://") + u;
        }
        static void WaitLoaded(Cdp c, int seconds)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                try { if ((c.Eval("document.readyState") as string) == "complete") return; }
                catch (CdpException e) { if (!e.Message.Contains("context") && !e.Message.Contains("navigat")) throw; }   // mid-navigation
                Thread.Sleep(150);
            }
            Console.WriteLine("note: the page is still loading");
        }
        static int Goto(Cdp c, string url)
        {
            string err = Cdp.Str(c.Call("Page.navigate", Cdp.P("url", FixUrl(url)), 45000), "errorText");
            if (err.Length > 0) return Fail("could not open the page: " + err);
            WaitLoaded(c, 30);
            Console.WriteLine("at " + c.Eval("location.href") + " \"" + c.Eval("document.title") + "\"");
            return 0;
        }

        // ---------- elements ----------
        static readonly HashSet<string> Roles = new HashSet<string> { "button", "link", "textbox", "searchbox", "combobox", "checkbox", "radio", "switch", "slider",
            "spinbutton", "menuitem", "menuitemcheckbox", "menuitemradio", "tab", "option", "listbox", "treeitem", "heading", "DisclosureTriangle", "PopUpButton", "Date", "DateTime", "InputTime", "ColorWell" };
        static string BRefs(string target) { return Path.Combine(Dir, "brefs-" + target); }

        static void Frames(Dict tree, List<string> ids)
        {
            ids.Add(Cdp.Str(Cdp.Obj(tree, "frame"), "id"));
            foreach (Dict k in Cdp.List(tree, "childFrames")) Frames(k, ids);
        }

        static int Snap(Cdp c, string target, Opts o)
        {
            bool all = Get(o, "all") != null; int max = IntOpt(o, "max", 300), n = 0;
            var ids = new List<string>(); Frames(Cdp.Obj(c.Call("Page.getFrameTree", null), "frameTree"), ids);
            var refs = new StringBuilder(Loader(c) + "\n"); var outp = new StringBuilder(); int skipped = 0;
            foreach (string fid in ids)
            {
                Dict tree;
                try { tree = c.Call("Accessibility.getFullAXTree", Cdp.P("frameId", fid)); }
                catch (CdpException) { skipped++; continue; }   // a frame from another site lives in another process
                foreach (Dict node in Cdp.List(tree, "nodes"))
                {
                    if (Cdp.Str(node, "ignored") == "True" || !node.ContainsKey("backendDOMNodeId")) continue;
                    string role = Cdp.Str(Cdp.Obj(node, "role"), "value"), name = Cdp.Str(Cdp.Obj(node, "name"), "value"), val = Cdp.Str(Cdp.Obj(node, "value"), "value");
                    bool editable = false; string extra = "";
                    foreach (Dict pr in Cdp.List(node, "properties"))
                    {
                        string pn = Cdp.Str(pr, "name"), pv = Cdp.Str(Cdp.Obj(pr, "value"), "value");
                        if (pn == "editable") editable = true;
                        if ((pn == "checked" || pn == "expanded" || pn == "selected") && pv.ToLowerInvariant() != "false") extra += " " + pn;
                        if (pn == "disabled" && pv == "True") extra += " disabled";
                    }
                    if (!Roles.Contains(role) && !(all && name.Length > 0 && role != "InlineTextBox")) continue;
                    if (name.Length == 0 && !editable && role == "heading") continue;
                    if (++n > max) continue;
                    refs.Append("b" + n + "\t" + Cdp.Str(node, "backendDOMNodeId") + "\t" + role + "\t" + Clean(name) + "\n");
                    outp.AppendLine(string.Format("{0,-5} {1,-10} \"{2}\"", "b" + n, role, Short(name, 80)) + (val.Length > 0 ? " = \"" + Short(val, 40) + "\"" : "") + extra);
                }
            }
            File.WriteAllText(BRefs(target), refs.ToString(), Utf8);
            Console.WriteLine(c.Eval("location.href") + " \"" + c.Eval("document.title") + "\" - " + n + " elements" + (n > max ? " (first " + max + "; use --max)" : ""));
            Console.Write(outp);
            if (skipped > 0) Console.WriteLine("note: " + skipped + " embedded frame(s) from other sites not listed; use shot and click X Y there");
            return 0;
        }

        static int Node(Cdp c, string target, string r)
        {
            string f = BRefs(target);
            if (File.Exists(f))
            {
                var l = File.ReadAllLines(f, Utf8);
                if (l[0] != Loader(c)) throw new CdpException("the page changed since the last snap; run snap again");
                for (int i = 1; i < l.Length; i++) { var p = l[i].Split('\t'); if (p[0] == r) { logDetail += " " + p[2] + " \"" + Short(p[3], 40) + "\""; return int.Parse(p[1]); } }
            }
            throw new CdpException("unknown element " + r + "; run snap first");
        }

        // Scroll an element into view and return its centre in CSS pixels.
        static void Centre(Cdp c, int node, out double x, out double y)
        {
            object[] quads;
            try { c.Call("DOM.scrollIntoViewIfNeeded", Cdp.P("backendNodeId", node)); quads = Cdp.List(c.Call("DOM.getContentQuads", Cdp.P("backendNodeId", node)), "quads"); }
            catch (CdpException e) { throw new CdpException(e.Message.Contains("No node") || e.Message.Contains("detached") ? "that element is gone; run snap again" : "that element isn't visible"); }
            if (quads.Length == 0) throw new CdpException("that element isn't visible");
            var a = quads[0] as ArrayList; var q = a != null ? a.ToArray() : (object[])quads[0];
            x = (Cdp.Num(q[0]) + Cdp.Num(q[2]) + Cdp.Num(q[4]) + Cdp.Num(q[6])) / 4; y = (Cdp.Num(q[1]) + Cdp.Num(q[3]) + Cdp.Num(q[5]) + Cdp.Num(q[7])) / 4;
        }

        // ---------- the Claude cursor over the page ----------
        static IntPtr cursorWin;
        static int BrowserPid(Cdp c)
        {
            foreach (Dict p in Cdp.List(c.Call("SystemInfo.getProcessInfo", null, 20000, true), "processInfo")) if (Cdp.Str(p, "type") == "browser") return Convert.ToInt32(p["id"]);
            return 0;
        }
        static void PointPage(Cdp c, double x, double y, string verb, bool click)
        {
            if (!autoCursor && !CursorOn()) return;
            try
            {
                string title = c.Eval("document.title||location.href.replace(/^https?:\\/\\//,'')") as string ?? "";
                double dpr = Cdp.Num(c.Eval("devicePixelRatio"));
                if (Cdp.Str(c.Call("Browser.getVersion", null, 20000, true), "userAgent").Contains("Headless")) return;
                int pid = BrowserPid(c);
                foreach (var h in TopWindows())
                {
                    int wp; W.GetWindowThreadProcessId(h, out wp);
                    if (wp != pid || !W.Title(h).StartsWith(title, StringComparison.Ordinal)) continue;   // the tab isn't the one showing in this window
                    IntPtr page = W.FindWindowEx(h, IntPtr.Zero, "Chrome_RenderWidgetHostHWND", null); W.RECT r;
                    if (page == IntPtr.Zero || !W.GetWindowRect(page, out r)) return;
                    cursorWin = h; PointAt(h, new double[] { r.L + x * dpr, r.T + y * dpr, 0, 0 }, verb, click); return;
                }
            }
            catch (CdpException) { }   // the cursor is only an indicator: never fail the action over it
        }
        static void RestPage() { if (cursorWin != IntPtr.Zero) RestAt(cursorWin); }

        // ---------- input ----------
        static void Mouse(Cdp c, string type, double x, double y, string button, int count)
        {
            c.Call("Input.dispatchMouseEvent", Cdp.P("type", type, "x", x, "y", y, "button", button, "buttons", type == "mousePressed" ? (button == "right" ? 2 : 1) : 0, "clickCount", count));
        }

        static int BClick(Cdp c, string target, Opts o, List<string> a)
        {
            double x, y; string what;
            if (a.Count == 1)
            {
                int node = Node(c, target, a[0]); Centre(c, node, out x, out y); what = a[0];
                // Refuse to click whatever is covering the element (a cookie banner, a dialog).
                string cover = c.OnNode(node, @"function(){const e=this.nodeType===1?this:this.parentElement,r=e.getClientRects()[0];if(!r)return'';
                    let t=e.getRootNode().elementFromPoint(r.x+r.width/2,r.y+r.height/2);if(!t||e.contains(t)||t.contains(e))return'';
                    if(e.labels&&[...e.labels].some(l=>l.contains(t)))return'';
                    return t.tagName.toLowerCase()+' '+(t.innerText||'').trim().slice(0,60)}") as string;
                if (!string.IsNullOrEmpty(cover)) return Fail(a[0] + " is covered by: " + cover + ". Deal with that first, or use shot and click X Y");
            }
            else if (a.Count == 2)
            {
                string f = Path.Combine(Dir, "bshot-" + target);
                if (!File.Exists(f)) return Fail("take a screenshot first: browser shot");
                double s = double.Parse(File.ReadAllText(f), Inv);
                x = double.Parse(a[0], Inv) / s; y = double.Parse(a[1], Inv) / s; what = a[0] + "," + a[1];
            }
            else return Fail("click REF, or click X Y from the last browser shot");
            string b = Get(o, "right") != null ? "right" : "left";
            PointPage(c, x, y, "clicking", true);
            Mouse(c, "mouseMoved", x, y, "none", 0);
            Mouse(c, "mousePressed", x, y, b, 1); Mouse(c, "mouseReleased", x, y, b, 1);
            if (Get(o, "double") != null) { Mouse(c, "mousePressed", x, y, b, 2); Mouse(c, "mouseReleased", x, y, b, 2); }
            Thread.Sleep(150);
            RestPage();
            Console.WriteLine("clicked " + what);
            return 0;
        }

        static int BType(Cdp c, string target, Opts o, List<string> a)
        {
            if (a.Count < 2) return Fail("type REF TEXT [--append] [--submit]");
            int node = Node(c, target, a[0]); string text = string.Join(" ", a.GetRange(1, a.Count - 1).ToArray()); logDetail += " " + text.Length + " chars";
            double x, y; Centre(c, node, out x, out y); PointPage(c, x, y, "typing", false);
            string kind = c.OnNode(node, "function(){return this.tagName==='SELECT'?'select':this.type==='password'?'password':['date','time','month','week','datetime-local','color','range'].includes(this.type)?'set':''}") as string;
            if (kind == "select")
            {
                object ok = c.OnNode(node, @"function(t){const o=[...this.options].find(o=>o.text.trim()===t||o.value===t);if(!o)return[...this.options].map(o=>o.text.trim()).slice(0,30).join(', ');
                    this.value=o.value;this.dispatchEvent(new Event('input',{bubbles:true}));this.dispatchEvent(new Event('change',{bubbles:true}));return true}", text);
                RestPage();
                if (!(ok is bool)) return Fail("no such option. Options: " + ok);
                Console.WriteLine("selected \"" + text + "\""); return 0;
            }
            c.Call("DOM.focus", Cdp.P("backendNodeId", node));
            if (kind == "set") c.OnNode(node, "function(t){Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(this,t);this.dispatchEvent(new Event('input',{bubbles:true}));this.dispatchEvent(new Event('change',{bubbles:true}))}", text);
            else
            {
                c.OnNode(node, @"function(end){if('value' in this){try{const n=this.value.length;this.setSelectionRange(end?n:0,n)}catch(e){if(!end&&this.select)this.select()}}
                    else{const r=document.createRange();r.selectNodeContents(this);if(end)r.collapse(false);const s=getSelection();s.removeAllRanges();s.addRange(r)}}", Get(o, "append") != null);
                if (text.Length == 0) BKeyPress(c, "Delete"); else c.Call("Input.insertText", Cdp.P("text", text));
            }
            string now = c.OnNode(node, "function(){return 'value' in this?this.value:this.innerText}") as string ?? "";
            if (Get(o, "submit") != null) { BKeyPress(c, "Enter"); Thread.Sleep(300); }
            RestPage();
            if (text.Length > 0 && now.Length == 0) return Fail(a[0] + " did not accept the text");
            Console.WriteLine("typed into " + a[0] + (kind == "password" ? " (" + now.Length + " characters)" : ": \"" + Short(now, 80) + "\""));
            return 0;
        }

        static void BKeyPress(Cdp c, string combo)
        {
            int mod = 0; var parts = combo.Split('+'); string k = parts[parts.Length - 1];
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string m = parts[i].ToLowerInvariant();
                if (m == "alt") mod |= 1; else if (m == "ctrl") mod |= 2; else if (m == "shift") mod |= 8; else throw new CdpException("unknown modifier " + parts[i]);
            }
            int vk; string key, code, text = null;
            if (Vk.TryGetValue(k, out vk))
            {
                string[] names = { "Enter", "Tab", "Escape", "Backspace", "Delete", "Home", "End", "PageUp", "PageDown" };
                key = Array.Find(names, delegate(string s) { return string.Equals(s, k, StringComparison.OrdinalIgnoreCase); });
                if (key == null) key = vk == 27 ? "Escape" : vk == 32 ? " " : vk >= 37 && vk <= 40 ? "Arrow" + char.ToUpper(k[0]) + k.Substring(1).ToLowerInvariant() : k.ToUpperInvariant();
                code = vk == 32 ? "Space" : key; if (vk == 13) text = "\r"; if (vk == 32) text = " ";
            }
            else if (k.Length == 1 && char.IsLetterOrDigit(k[0]) && k[0] < 128)
            {
                char u = char.ToUpperInvariant(k[0]); vk = u; key = (mod & 8) != 0 ? u.ToString() : k; code = (char.IsDigit(u) ? "Digit" : "Key") + u; if ((mod & 3) == 0) text = key;
            }
            else throw new CdpException("unknown key " + k);
            var p = Cdp.P("type", text != null ? "keyDown" : "rawKeyDown", "key", key, "code", code, "windowsVirtualKeyCode", vk, "modifiers", mod);
            if (text != null) p["text"] = text;
            if (mod == 2 && vk == 'A') p["commands"] = new[] { "selectAll" };
            c.Call("Input.dispatchKeyEvent", p);
            p["type"] = "keyUp"; p.Remove("text"); p.Remove("commands"); c.Call("Input.dispatchKeyEvent", p);
        }

        static int BShot(Cdp c, string target, Opts o)
        {
            var m = c.Call("Page.getLayoutMetrics", null); bool full = Get(o, "full") != null;
            var v = Cdp.Obj(m, "cssVisualViewport"); var z = Cdp.Obj(m, "cssContentSize");
            double w = Cdp.Num(full ? z["width"] : v["clientWidth"]), h = Cdp.Num(full ? z["height"] : v["clientHeight"]), dpr = Cdp.Num(c.Eval("devicePixelRatio"));
            double scale = full ? 1 : Math.Min(1, MaxSide / Math.Max(w, h));   // image pixels per CSS pixel
            var clip = Cdp.P("x", full ? 0 : Cdp.Num(v["pageX"]), "y", full ? 0 : Cdp.Num(v["pageY"]), "width", w, "height", Math.Min(h, 15000), "scale", scale / dpr);
            var r = c.Call("Page.captureScreenshot", Cdp.P("format", "png", "clip", clip, "captureBeyondViewport", full), 30000);
            string path = ShotPath(o); File.WriteAllBytes(path, Convert.FromBase64String(Cdp.Str(r, "data")));
            string sf = Path.Combine(Dir, "bshot-" + target);
            if (full) File.Delete(sf); else File.WriteAllText(sf, scale.ToString("R", Inv), Utf8);
            Console.WriteLine(path);
            Console.WriteLine(full ? "full page; for click X Y take a normal shot" : "use pixels of this image with  browser click X Y");
            return 0;
        }

        // ---------- commands ----------
        static int Browser(Opts o)
        {
            string cmd = o.Pos.Count > 0 ? o.Pos[0] : "help"; var a = o.Pos.GetRange(Math.Min(1, o.Pos.Count), Math.Max(0, o.Pos.Count - 1));
            logDetail = cmd;
            if (cmd == "help") { Console.WriteLine(BrowserHelp); return 0; }
            string profile = (Get(o, "profile") ?? (Session.Length > 0 ? Session : "default")).ToLowerInvariant();
            if (!ValidName(profile)) return Fail("profile names use letters, digits, - and _ (max 32)");
            if (cmd == "list")
            {
                if (Directory.Exists(BrowsersDir))
                    foreach (string d in Directory.GetDirectories(BrowsersDir))
                        using (var b = Connect(Path.GetFileName(d))) Console.WriteLine(string.Format("{0,-20} {1}", Path.GetFileName(d), b == null ? "closed" : "open, " + Pages(b).Count + " tab(s)"));
                return 0;
            }
            bool started = false;
            using (var c = cmd == "open" || cmd == "new" ? OpenBrowser(profile, o, out started) : Connect(profile))
            {
                if (c == null) return Fail("browser \"" + profile + "\" isn't open; run  browser open URL");
                c.AcceptDialogs = Get(o, "accept-dialog") != null;
                IntPtr front = W.GetForegroundWindow();
                int code = BrowserRun(c, cmd, profile, o, a, started);
                if (cmd != "close" && (started || W.GetForegroundWindow() != front)) try { touchedPid = BrowserPid(c); } catch (CdpException) { }
                if (c.DialogNote != null) Console.WriteLine(c.DialogNote);
                return code;
            }
        }

        static int BrowserRun(Cdp c, string cmd, string profile, Opts o, List<string> a, bool started)
        {
            if (cmd == "close") { try { c.Call("Browser.close", null, 5000, true); } catch (CdpException) { } Console.WriteLine("closed browser \"" + profile + "\""); return 0; }
            if (cmd == "tabs")
            {
                var names = new Dictionary<string, string>(); string td = Path.GetDirectoryName(TabFile(profile, "x"));
                if (Directory.Exists(td)) foreach (string f in Directory.GetFiles(td)) names[File.ReadAllText(f).Trim()] = Path.GetFileName(f);
                foreach (var p in Pages(c)) { string id = Cdp.Str(p, "targetId"), n; Console.WriteLine(string.Format("{0,-12} {1} \"{2}\"", names.TryGetValue(id, out n) ? n : id.Substring(0, 8), Cdp.Str(p, "url"), Short(Cdp.Str(p, "title"), 60))); }
                return 0;
            }
            string target;
            if (cmd == "open" || cmd == "new")
            {
                target = null;
                if (started)
                {
                    // Use the blank tab a new browser starts with.
                    for (int i = 0; i < 40 && target == null; i++) { var p = Pages(c); if (p.Count > 0) target = Cdp.Str(p[0], "targetId"); else Thread.Sleep(100); }
                    string name = Get(o, "tab"); if (name != null && !ValidName(name)) return Fail("tab names use letters, digits, - and _ (max 32)");
                    if (target != null) { if (name != null) NameTab(profile, name, target); UseTab(profile, target); }
                }
                else if (cmd == "open" && Get(o, "tab") == null) try { target = PickTab(c, profile, o); } catch (CdpException) { }
                if (target == null) target = NewTab(c, profile, o);
                Console.WriteLine((started ? "started" : "using") + " browser \"" + profile + "\", tab " + (Get(o, "tab") ?? target.Substring(0, 8)));
                Attach(c, target);
                return a.Count > 0 ? Goto(c, a[0]) : 0;
            }
            target = PickTab(c, profile, o);
            if (cmd == "closetab") { c.Call("Target.closeTarget", Cdp.P("targetId", target), 20000, true); Console.WriteLine("closed tab"); return 0; }
            Attach(c, target);
            switch (cmd)
            {
                case "goto": return a.Count > 0 ? Goto(c, a[0]) : Fail("goto URL");
                case "reload": c.Call("Page.reload", null); Thread.Sleep(300); WaitLoaded(c, 30); Console.WriteLine("reloaded"); return 0;
                case "back": c.Eval("history.back()"); Thread.Sleep(500); WaitLoaded(c, 30); Console.WriteLine("at " + c.Eval("location.href")); return 0;
                case "snap": return Snap(c, target, o);
                case "click": return BClick(c, target, o, a);
                case "type": return BType(c, target, o, a);
                case "key": if (a.Count == 0) return Fail("key NAME"); logDetail += " " + a[0]; BKeyPress(c, a[0]); Console.WriteLine("pressed " + a[0]); return 0;
                case "shot": return BShot(c, target, o);
                case "read":
                    if (a.Count > 0) Console.WriteLine(c.OnNode(Node(c, target, a[0]), "function(){return this.type==='password'?'(hidden)':'value' in this&&this.tagName!=='LI'&&this.tagName!=='BUTTON'?this.value:(this.innerText||this.textContent)}"));
                    else { string t = c.Eval("document.body?document.body.innerText:''") as string ?? ""; int max = IntOpt(o, "max", 20000); Console.WriteLine(t.Length > max ? t.Substring(0, max) + "\n(cut at " + max + " characters; use --max)" : t); }
                    return 0;
                case "scroll":
                    if (a.Count > 0 && a[0].StartsWith("b")) { double x, y; Centre(c, Node(c, target, a[0]), out x, out y); Console.WriteLine("scrolled to " + a[0]); return 0; }
                    if (a.Count == 0 || (a[0] != "up" && a[0] != "down")) return Fail("scroll up|down [PIXELS], or scroll REF");
                    int px = 600; if (a.Count > 1) int.TryParse(a[1], out px);
                    double cx = Cdp.Num(c.Eval("innerWidth/2")), cy = Cdp.Num(c.Eval("innerHeight/2"));
                    PointPage(c, cx, cy, "scrolling", false);
                    c.Call("Input.dispatchMouseEvent", Cdp.P("type", "mouseWheel", "x", cx, "y", cy, "deltaX", 0, "deltaY", a[0] == "up" ? -px : px));
                    Thread.Sleep(300); RestPage(); Console.WriteLine("scrolled to y=" + c.Eval("Math.round(scrollY)")); return 0;
                case "wait":
                    if (a.Count == 0) return Fail("wait TEXT [--gone] [--timeout S]");
                    string want = new JavaScriptSerializer().Serialize(string.Join(" ", a.ToArray())); bool gone = Get(o, "gone") != null;
                    var end = DateTime.UtcNow.AddSeconds(IntOpt(o, "timeout", 10));
                    while (true)
                    {
                        bool seen = gone;
                        try { seen = c.Eval("!!document.body&&document.body.innerText.toLowerCase().includes(" + want + ".toLowerCase())") as bool? ?? false; } catch (CdpException) { }
                        if (seen != gone) { Console.WriteLine(gone ? "gone" : "found"); return 0; }
                        if (DateTime.UtcNow > end) return Fail("timed out");
                        Thread.Sleep(200);
                    }
                case "upload":
                    if (a.Count < 2) return Fail("upload REF FILE...");
                    var files = new List<string>(); foreach (string f in a.GetRange(1, a.Count - 1)) { if (!File.Exists(f)) return Fail("no such file: " + f); files.Add(Path.GetFullPath(f)); }
                    c.Call("DOM.setFileInputFiles", Cdp.P("files", files, "backendNodeId", Node(c, target, a[0]))); Console.WriteLine("attached " + files.Count + " file(s)"); return 0;
                case "eval":
                    if (a.Count == 0) return Fail("eval JS");
                    Console.WriteLine(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(c.Eval(string.Join(" ", a.ToArray())))); return 0;
                default: Console.WriteLine(BrowserHelp); return 2;
            }
        }
    }
}
