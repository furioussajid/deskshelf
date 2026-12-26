// DeskShelf: frosted-glass slide-in launcher, dock and system stats widget.
//   Launcher : push mouse to the left screen edge, Ctrl+Alt+Space, or the dock's grid button.
//              Categories = subfolders of %USERPROFILE%\AppLauncher ("_..." and "Dock" skipped).
//   Dock     : shortcuts in %USERPROFILE%\AppLauncher\Dock, order in Dock\order.txt.
//   Stats    : CPU load (Windows), CPU temp (DeskShelfSensor helper, or Core Temp when it runs), GPU load/temp (NVIDIA NVML), RAM.
// Build with build.cmd (C# 5 compiler that ships with Windows, so no newer syntax here).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using WF = System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("DeskShelf")]
[assembly: System.Reflection.AssemblyProduct("DeskShelf")]
[assembly: System.Reflection.AssemblyDescription("Launcher, dock, clock and system stats for the Windows desktop")]
[assembly: System.Reflection.AssemblyCopyright("MIT License")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace DeskShelf
{
    // ───────────────────────────── Win32 ─────────────────────────────
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [StructLayout(LayoutKind.Sequential)] public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool InsertMenu(IntPtr h, uint pos, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenu(IntPtr h, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] public static extern uint TrackPopupMenuEx(IntPtr h, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] public static extern bool LockWorkStation();
        [DllImport("powrprof.dll")] public static extern bool SetSuspendState(bool hibernate, bool force, bool wakeup);
        [DllImport("psapi.dll")] public static extern bool EmptyWorkingSet(IntPtr h);

        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        public static string ClassOf(IntPtr h) { var sb = new StringBuilder(64); GetClassName(h, sb, 64); return sb.ToString(); }
        public static bool IsShell(IntPtr h)
        {
            string c = ClassOf(h);
            return c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd";
        }
        // A non-maximized window covering its whole monitor = fullscreen game/video.
        public static bool FullscreenForeground()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero || IsShell(h) || IsZoomed(h)) return false;
            RECT r; GetWindowRect(h, out r);
            var mi = new MONITORINFO(); mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            GetMonitorInfo(MonitorFromWindow(h, 2), ref mi);
            return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
        }
        public static bool ForegroundOverlaps(RECT d, HashSet<IntPtr> own)
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero || own.Contains(h) || IsShell(h) || !IsWindowVisible(h) || IsIconic(h)) return false;
            RECT w; GetWindowRect(h, out w);
            return w.Left < d.Right && w.Right > d.Left && w.Top < d.Bottom && w.Bottom > d.Top;
        }
        // True when the user is on the desktop. Taskbar, our own windows or no window in front say nothing by themselves,
        // so then it is the desktop only if no app window is open on screen.
        // With the desktop itself in front, a window beside the dock is fine, but one under the dock's place (area) counts as an app.
        public static bool OnDesktop(HashSet<IntPtr> own, RECT area)
        {
            IntPtr f = GetForegroundWindow();
            string c = f == IntPtr.Zero ? "" : ClassOf(f);
            bool front = c == "Progman" || c == "WorkerW";
            if (!front && f != IntPtr.Zero && !own.Contains(f) && !IsShell(f) && IsWindowVisible(f) && !IsIconic(f)) return false;
            bool app = false;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h) || own.Contains(h) || IsShell(h) || GetWindowTextLength(h) == 0) return true;
                if ((GetWindowLong(h, -20) & (0x80 | 0x20 | 0x08000000)) != 0) return true; // tool, click-through or no-activate window
                int cloaked; if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                if (front) { RECT w; GetWindowRect(h, out w); if (w.Left >= area.Right || w.Right <= area.Left || w.Top >= area.Bottom || w.Bottom <= area.Top) return true; }
                app = true; return false;
            }, IntPtr.Zero);
            return !app;
        }
        // The window that holds the desktop icons: a WorkerW when a wallpaper engine (Wallpaper Engine/Lively) runs, else Progman.
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        public static IntPtr DesktopHost()
        {
            for (IntPtr w = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "WorkerW", null); w != IntPtr.Zero; w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null))
                if (FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return w;
            return FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null);
        }
        // True when the desktop window sits above w, e.g. after Win+D / Show desktop, which hides desktop widgets.
        public static bool DesktopAbove(IntPtr w)
        {
            IntPtr d = DesktopHost(); if (d == IntPtr.Zero) return false;
            for (IntPtr h = GetWindow(w, 2); h != IntPtr.Zero; h = GetWindow(h, 2)) if (h == d) return false; // GW_HWNDNEXT: desktop is below us
            return true;
        }
        // z-order slot directly above the desktop window: under every app, never hidden by the desktop itself.
        public static bool AboveDesktopSlot(IntPtr w, out IntPtr after)
        {
            after = (IntPtr)1; // HWND_BOTTOM fallback
            IntPtr d = DesktopHost(); if (d == IntPtr.Zero) return true;
            IntPtr prev = GetWindow(d, 3); // GW_HWNDPREV
            if (prev == w) return false; // already there: keep z-order
            after = prev; // IntPtr.Zero = HWND_TOP when the desktop is the top window
            return true;
        }
        // Keep a window pinned directly above the desktop window (a desktop widget): below every app,
        // but never under the desktop itself (plain HWND_BOTTOM vanished after Win+D / Show desktop).
        public static void PinToDesktop(IntPtr H)
        {
            HwndSource.FromHwnd(H).AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x46) // WM_WINDOWPOSCHANGING
                {
                    var wp = (WINDOWPOS)Marshal.PtrToStructure(l, typeof(WINDOWPOS));
                    IntPtr after;
                    if (AboveDesktopSlot(H, out after)) { wp.hwndInsertAfter = after; wp.flags &= ~SWP_NOZORDER; }
                    else wp.flags |= SWP_NOZORDER;
                    Marshal.StructureToPtr(wp, l, false);
                }
                return IntPtr.Zero;
            });
        }
        public static void ForceForeground(IntPtr hwnd)
        {
            // No AttachThreadInput: joining a busy/hung app's input queue froze our clicks.
            // A synthetic Alt tap grants this process foreground rights instead.
            if (GetForegroundWindow() == hwnd || SetForegroundWindow(hwnd)) return;
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(hwnd);
        }
        // Hide from Alt+Tab; optionally never take focus.
        public static void ToolWindow(IntPtr h, bool noActivate)
        {
            int ex = GetWindowLong(h, -20) | 0x80;
            if (noActivate) ex |= 0x08000000;
            SetWindowLong(h, -20, ex);
        }

        // Cheap running-process name list (no Process objects).
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        public static HashSet<string> RunningExeNames()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            if (snap == IntPtr.Zero || snap == (IntPtr)(-1)) return set;
            try
            {
                var e = new PROCESSENTRY32(); e.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (Process32FirstW(snap, ref e))
                    do { set.Add(System.IO.Path.GetFileNameWithoutExtension(e.szExeFile)); } while (Process32NextW(snap, ref e));
            }
            finally { CloseHandle(snap); }
            return set;
        }

        // ── taskbar-style window switching ──
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);

        // Helper processes that own the real window of some launchers.
        static readonly Dictionary<string, string[]> alias = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "steam", new[] { "steam", "steamwebhelper" } },
            { "EpicGamesLauncher", new[] { "EpicGamesLauncher", "EpicWebHelper" } },
            { "GalaxyClient", new[] { "GalaxyClient", "GalaxyClient Helper" } },
        };

        static string ExeOfPid(uint pid, Dictionary<uint, string> cache)
        {
            string n;
            if (cache.TryGetValue(pid, out n)) return n;
            n = "";
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024); int size = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref size)) n = System.IO.Path.GetFileNameWithoutExtension(sb.ToString());
                CloseHandle(h);
            }
            cache[pid] = n;
            return n;
        }

        // All visible, top-level, alt-tab-able windows with their exe name, in z-order.
        public static List<KeyValuePair<IntPtr, string>> AllWindows()
        {
            var res = new List<KeyValuePair<IntPtr, string>>();
            var cache = new Dictionary<uint, string>();
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero || GetWindowTextLength(h) == 0) return true;
                if ((GetWindowLong(h, -20) & 0x80) != 0) return true; // tool window
                int cloaked; if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                uint pid; GetWindowThreadProcessId(h, out pid);
                string n = ExeOfPid(pid, cache);
                if (string.IsNullOrEmpty(n) || (n.Equals("explorer", StringComparison.OrdinalIgnoreCase) && ClassOf(h) != "CabinetWClass")) return true;
                res.Add(new KeyValuePair<IntPtr, string>(h, n));
                return true;
            }, IntPtr.Zero);
            return res;
        }
        // Windows of one app (by exe name), in z-order.
        public static List<IntPtr> AppWindows(string exe) { return AppWindows(exe, AllWindows()); }
        public static List<IntPtr> AppWindows(string exe, List<KeyValuePair<IntPtr, string>> all)
        {
            if (string.IsNullOrEmpty(exe)) return new List<IntPtr>();
            string[] names; if (!alias.TryGetValue(exe, out names)) names = new[] { exe };
            return all.Where(w => names.Any(x => x.Equals(w.Value, StringComparison.OrdinalIgnoreCase))).Select(w => w.Key).ToList();
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
        public static string Title(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
        public static void FocusWindow(IntPtr h) { if (IsIconic(h)) ShowWindow(h, 9); ForceForeground(h); }

        // Click on a dock icon: activate / minimize / cycle. Returns false when the app has no window (caller launches it).
        public static bool SwitchTo(string exe)
        {
            var wins = AppWindows(exe);
            if (wins.Count == 0) return false;
            IntPtr fg = GetForegroundWindow();
            int idx = wins.IndexOf(fg);
            if (idx >= 0)
            {
                if (wins.Count == 1) { ShowWindow(fg, 6); return true; }   // SW_MINIMIZE
                // cycle: z-order puts the current one first, so take the bottom-most to rotate through all
                IntPtr next = wins[wins.Count - 1];
                if (IsIconic(next)) ShowWindow(next, 9);
                ForceForeground(next);
                return true;
            }
            IntPtr top = wins[0];
            if (IsIconic(top)) ShowWindow(top, 9);                        // SW_RESTORE
            ForceForeground(top);
            return true;
        }
    }

    // Frosted glass (DWM blur behind the window) + rounded window shape.
    static class Glass
    {
        [StructLayout(LayoutKind.Sequential)] struct AccentPolicy { public int AccentState, AccentFlags; public uint GradientColor; public int AnimationId; }
        [StructLayout(LayoutKind.Sequential)] struct CompData { public int Attribute; public IntPtr Data; public int Size; }
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref CompData d);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
        [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);

        public static void Blur(IntPtr h)
        {
            var ap = new AccentPolicy { AccentState = 3 }; // ACCENT_ENABLE_BLURBEHIND
            int size = Marshal.SizeOf(ap);
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(ap, p, false);
                var d = new CompData { Attribute = 19, Data = p, Size = size };
                SetWindowCompositionAttribute(h, ref d);
            }
            finally { Marshal.FreeHGlobal(p); }
        }
        // radius in px; squareLeft keeps the left corners square (for the edge drawer).
        public static void Shape(IntPtr h, int w, int hgt, int r, bool squareLeft)
        {
            IntPtr rgn = CreateRoundRectRgn(0, 0, w + 1, hgt + 1, r * 2, r * 2);
            if (squareLeft)
            {
                IntPtr sq = CreateRectRgn(0, 0, w - r, hgt);
                CombineRgn(rgn, rgn, sq, 2 /*RGN_OR*/);
                DeleteObject(sq);
            }
            SetWindowRgn(h, rgn, true); // the window now owns rgn
        }
    }

    // Smooth window-position animation. Runs on its own high-priority thread, paced by the display's
    // vsync (DwmFlush), and moves the window asynchronously so a busy UI thread can never stall a frame.
    // The window's content is never re-rendered while it moves: DWM just composites it at a new spot.
    class WinMover
    {
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        const uint SWP_ASYNC = 0x4000;
        readonly IntPtr h;
        int gen; volatile bool running;
        int curX, curY;
        public WinMover(IntPtr hwnd) { h = hwnd; Native.RECT r; Native.GetWindowRect(h, out r); curX = r.Left; curY = r.Top; }
        public static double OutQuint(double t) { return 1 - Math.Pow(1 - t, 5); }
        public static double OutExpo(double t) { return t >= 1 ? 1 : 1 - Math.Pow(2, -10 * t); }
        public static double InCubic(double t) { return t * t * t; }
        public static double OutCubic(double t) { return 1 - Math.Pow(1 - t, 3); }
        public bool Running { get { return running; } }

        void Move(int x, int y, bool async)
        {
            curX = x; curY = y;
            Native.SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | (async ? SWP_ASYNC : 0));
        }

        public void Jump(int x, int y) { Interlocked.Increment(ref gen); running = false; Move(x, y, false); }

        public void To(int x, int y, double durMs, Func<double, double> ease, Action onDone)
        {
            int my = Interlocked.Increment(ref gen);
            int x0 = curX, y0 = curY;   // continue from where the last frame actually was (no jumps on reversal)
            running = true;
            var disp = Dispatcher.CurrentDispatcher;
            var th = new Thread(() =>
            {
                DwmFlush();                                  // start on a frame boundary
                var sw = Stopwatch.StartNew();
                while (Volatile.Read(ref gen) == my)
                {
                    double t = Math.Min(1, sw.Elapsed.TotalMilliseconds / durMs), k = ease(t);
                    Move((int)Math.Round(x0 + (x - x0) * k), (int)Math.Round(y0 + (y - y0) * k), true);
                    if (t >= 1) break;
                    if (DwmFlush() != 0) Thread.Sleep(7);    // wait for the next vsync
                }
                if (Volatile.Read(ref gen) != my) return;
                disp.BeginInvoke(new Action(() =>
                {
                    if (Volatile.Read(ref gen) != my) return;
                    running = false;
                    if (onDone != null) onDone();
                }));
            }) { IsBackground = true, Priority = ThreadPriority.Highest };
            th.Start();
        }
    }

    // ───────────────────────────── Icons / menus ─────────────────────────────
    static class Icons
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon; public int iIcon; public uint attr;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string p, uint a, ref SHFILEINFO s, uint cb, uint f);
        [DllImport("shell32.dll")] static extern int SHGetImageList(int i, ref Guid riid, out IImageList ppv);
        [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IImageList
        {
            [PreserveSig] int Add(IntPtr a, IntPtr b, ref int c);
            [PreserveSig] int ReplaceIcon(int i, IntPtr h, ref int pi);
            [PreserveSig] int SetOverlayImage(int a, int b);
            [PreserveSig] int Replace(int i, IntPtr a, IntPtr b);
            [PreserveSig] int AddMasked(IntPtr a, int c, ref int pi);
            [PreserveSig] int Draw(IntPtr p);
            [PreserveSig] int Remove(int i);
            [PreserveSig] int GetIcon(int i, int flags, ref IntPtr picon);
        }
        // Icons load on a background STA thread: a shortcut whose target sits on a spun-down HDD can make
        // SHGetFileInfo block for seconds, which froze typing/tab switching when done on the UI thread.
        // Cache key includes the .lnk's write time, so folder reloads keep icons without re-extracting.
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly System.Collections.Concurrent.BlockingCollection<KeyValuePair<string, Action<ImageSource>>> queue = new System.Collections.Concurrent.BlockingCollection<KeyValuePair<string, Action<ImageSource>>>();
        static Thread worker;
        public static void Clear() { lock (cache) cache.Clear(); }
        static string Key(string path) { try { return path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch { return path; } }
        public static void Set(Image img, string path)
        {
            ImageSource r;
            lock (cache) if (cache.TryGetValue(Key(path), out r)) { img.Source = r; return; }
            if (worker == null)
            {
                worker = new Thread(() =>
                {
                    foreach (var job in queue.GetConsumingEnumerable())
                    {
                        string k = Key(job.Key); ImageSource src;
                        bool hit; lock (cache) hit = cache.TryGetValue(k, out src);
                        if (!hit) { src = Load(job.Key); lock (cache) cache[k] = src; }
                        job.Value(src);
                    }
                }) { IsBackground = true, Name = "icons" };
                worker.SetApartmentState(ApartmentState.STA); worker.Start();
            }
            var d = img.Dispatcher;
            queue.Add(new KeyValuePair<string, Action<ImageSource>>(path, src => d.BeginInvoke(new Action(() => img.Source = src))));
        }
        static ImageSource Load(string path)
        {
            ImageSource r = null;
            try
            {
                var sfi = new SHFILEINFO();
                SHGetFileInfo(path, 0, ref sfi, (uint)Marshal.SizeOf(sfi), 0x4000);
                Guid iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
                IImageList il; SHGetImageList(0x2, ref iid, out il); // 48px
                IntPtr h = IntPtr.Zero; il.GetIcon(sfi.iIcon, 0x1, ref h);
                if (h != IntPtr.Zero)
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze(); Native.DestroyIcon(h); r = bs;
                }
            }
            catch { }
            return r;
        }
    }

    static class Menus
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
        [DllImport("shell32.dll")] static extern int SHBindToParent(IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder ppv, out IntPtr ppidlLast);
        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellFolder
        {
            void ParseDisplayName(IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e, IntPtr f);
            void EnumObjects(IntPtr a, int b, IntPtr c);
            void BindToObject(IntPtr a, IntPtr b, IntPtr c, IntPtr d);
            void BindToStorage(IntPtr a, IntPtr b, IntPtr c, IntPtr d);
            [PreserveSig] int CompareIDs(IntPtr a, IntPtr b, IntPtr c);
            void CreateViewObject(IntPtr a, IntPtr b, IntPtr c);
            void GetAttributesOf(uint a, IntPtr b, IntPtr c);
            [PreserveSig] int GetUIObjectOf(IntPtr hwnd, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgf, out IntPtr ppv);
            void GetDisplayNameOf(IntPtr a, uint b, IntPtr c);
            void SetNameOf(IntPtr a, IntPtr b, IntPtr c, uint d, IntPtr e);
        }
        [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint i, uint first, uint last, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX ici);
            [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr res, IntPtr name, uint cch);
        }
        [ComImport, Guid("BCFCE0A0-EC17-11d0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu3
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint i, uint first, uint last, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX ici);
            [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr res, IntPtr name, uint cch);
            [PreserveSig] int HandleMenuMsg(uint msg, IntPtr w, IntPtr l);
            [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr w, IntPtr l, IntPtr result);
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize; public uint fMask; public IntPtr hwnd; public IntPtr lpVerb;
            [MarshalAs(UnmanagedType.LPStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPStr)] public string lpDirectory;
            public int nShow; public uint dwHotKey; public IntPtr hIcon;
            [MarshalAs(UnmanagedType.LPStr)] public string lpTitle;
            public IntPtr lpVerbW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParametersW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectoryW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpTitleW;
            public Native.POINT ptInvoke;
        }
        static IContextMenu3 active3;
        const uint FIRST = 1, LAST = 0x6FFF, EXTRA = 0x7100;
        public static bool Open;

        // Real Explorer right-click menu for a file with our items on top. Returns 1-based extra index or 0.
        public static int Shell(IntPtr hwnd, string path, string[] extra)
        {
            IntPtr pidl; uint o;
            if (SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out o) != 0) return Plain(hwnd, extra);
            IntPtr hmenu = IntPtr.Zero, pcm = IntPtr.Zero;
            Open = true;
            try
            {
                Guid iidSF = typeof(IShellFolder).GUID; IShellFolder parent; IntPtr child;
                if (SHBindToParent(pidl, ref iidSF, out parent, out child) != 0) return 0;
                Guid iidCM = typeof(IContextMenu).GUID;
                if (parent.GetUIObjectOf(hwnd, 1, new[] { child }, ref iidCM, IntPtr.Zero, out pcm) != 0) return 0;
                var cm = (IContextMenu)Marshal.GetObjectForIUnknown(pcm);
                active3 = cm as IContextMenu3;
                hmenu = Native.CreatePopupMenu();
                cm.QueryContextMenu(hmenu, 0, FIRST, LAST, 0);
                if (extra != null && extra.Length > 0)
                {
                    Native.InsertMenu(hmenu, 0, 0x400 | 0x800, UIntPtr.Zero, null);
                    for (int i = extra.Length - 1; i >= 0; i--)
                        if (extra[i] == "-") Native.InsertMenu(hmenu, 0, 0x400 | 0x800, UIntPtr.Zero, null);
                        else Native.InsertMenu(hmenu, 0, 0x400, (UIntPtr)(EXTRA + (uint)i), extra[i]);
                }
                Native.POINT pt; Native.GetCursorPos(out pt);
                Native.ForceForeground(hwnd);
                uint cmd = Native.TrackPopupMenuEx(hmenu, 0x100 | 0x2, pt.X, pt.Y, hwnd, IntPtr.Zero);
                active3 = null;
                if (cmd >= EXTRA) return (int)(cmd - EXTRA) + 1;
                if (cmd >= FIRST)
                {
                    var ci = new CMINVOKECOMMANDINFOEX();
                    ci.cbSize = Marshal.SizeOf(ci); ci.fMask = 0x4000 | 0x20000000; ci.hwnd = hwnd;
                    ci.lpVerb = (IntPtr)(cmd - FIRST); ci.lpVerbW = (IntPtr)(cmd - FIRST); ci.nShow = 1; ci.ptInvoke = pt;
                    cm.InvokeCommand(ref ci);
                }
                return 0;
            }
            catch { return 0; }
            finally
            {
                Open = false; active3 = null;
                if (hmenu != IntPtr.Zero) Native.DestroyMenu(hmenu);
                if (pcm != IntPtr.Zero) Marshal.Release(pcm);
                Marshal.FreeCoTaskMem(pidl);
            }
        }

        // Native Windows menu with plain items ("-" = separator). Returns 1-based index or 0.
        public static int Plain(IntPtr hwnd, string[] items)
        {
            IntPtr m = Native.CreatePopupMenu();
            Open = true;
            try
            {
                for (int i = 0; i < items.Length; i++)
                    if (items[i] == "-") Native.AppendMenu(m, 0x800, UIntPtr.Zero, null);
                    else Native.AppendMenu(m, 0, (UIntPtr)(EXTRA + (uint)i), items[i]);
                Native.POINT pt; Native.GetCursorPos(out pt);
                Native.ForceForeground(hwnd);
                uint cmd = Native.TrackPopupMenuEx(m, 0x100 | 0x2, pt.X, pt.Y, hwnd, IntPtr.Zero);
                return cmd >= EXTRA ? (int)(cmd - EXTRA) + 1 : 0;
            }
            finally { Open = false; Native.DestroyMenu(m); }
        }

        public static IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (active3 != null && (msg == 0x117 || msg == 0x2B || msg == 0x2C || msg == 0x120))
            {
                try { if (active3.HandleMenuMsg2((uint)msg, w, l, IntPtr.Zero) == 0) handled = true; } catch { }
            }
            return IntPtr.Zero;
        }
    }

    // ───────────────────────────── Data ─────────────────────────────
    class AppItem { public string Path, Name, Exe; }
    class Cat { public string Name, Label; public List<AppItem> Items; }

    // Reads and writes .lnk files through IShellLinkW (WScript.Shell cannot open file names outside the ANSI code page).
    static class ShellLink
    {
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int n, IntPtr fd, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
            [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetHotkey(out short k);
            void SetHotkey(short k);
            void GetShowCmd(out int c);
            void SetShowCmd(int c);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n, out int i);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r);
            void Resolve(IntPtr h, uint f);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
        }
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class CShellLink { }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint a, out uint b);

        public class Info { public string Target = "", Args = "", Desc = ""; }
        public static Info Read(string lnk)
        {
            object o = new CShellLink();
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(lnk, 0);
                var l = (IShellLinkW)o; var r = new Info(); var sb = new StringBuilder(2048);
                if (l.GetPath(sb, sb.Capacity, IntPtr.Zero, 0) == 0) r.Target = sb.ToString();
                sb.Length = 0; if (l.GetArguments(sb, sb.Capacity) == 0) r.Args = sb.ToString();
                sb.Length = 0; if (l.GetDescription(sb, sb.Capacity) == 0) r.Desc = sb.ToString();
                return r;
            }
            finally { Marshal.FinalReleaseComObject(o); }
        }
        public static void WriteExe(string lnk, string exe)
        {
            object o = new CShellLink();
            try
            {
                var l = (IShellLinkW)o; l.SetPath(exe); l.SetWorkingDirectory(System.IO.Path.GetDirectoryName(exe));
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Save(lnk, true);
            }
            finally { Marshal.FinalReleaseComObject(o); }
        }
        // Store app: the shortcut points at the app's entry in the shell's Applications folder.
        public static void WriteStoreApp(string lnk, string aumid)
        {
            IntPtr pidl; uint x;
            Marshal.ThrowExceptionForHR(SHParseDisplayName("shell:AppsFolder\\" + aumid, IntPtr.Zero, out pidl, 0, out x));
            object o = new CShellLink();
            try
            {
                var l = (IShellLinkW)o; l.SetIDList(pidl); l.SetDescription("aumid:" + aumid);
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Save(lnk, true);
            }
            finally { Marshal.FreeCoTaskMem(pidl); Marshal.FinalReleaseComObject(o); }
        }
    }

    static class Store
    {
        public static readonly string Root = System.IO.Path.Combine(Environment.GetEnvironmentVariable("DESKSHELF_ROOT") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppLauncher"); // DESKSHELF_ROOT: test copy
        public static readonly string DockDir = System.IO.Path.Combine(Root, "Dock");
        static readonly string AppDir = System.IO.Path.Combine(Root, "_app");
        static readonly string OrderFile = System.IO.Path.Combine(DockDir, "order.txt");
        static readonly string RecentFile = System.IO.Path.Combine(AppDir, "recent.txt");
        static readonly string StateFile = System.IO.Path.Combine(AppDir, "state.txt");
        static readonly string[] order = { "Games", "Launchers & Emulators", "Game Tools & Mods", "Internet & Chat", "Media & Creative", "Dev & AI", "Office & Docs", "System Tools", "Other Apps" };
        static readonly string[] labels = { "Games", "Launchers", "Mods", "Web", "Media", "Dev", "Office", "System", "Other" };
        static readonly string[] exts = { ".lnk", ".url", ".exe", ".appref-ms", ".bat", ".cmd" };

        public static List<Cat> Load()
        {
            var res = new List<Cat>();
            var dirs = Directory.GetDirectories(Root).Select(d => System.IO.Path.GetFileName(d))
                .Where(n => !n.StartsWith("_") && !n.Equals("Dock", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => { int i = Array.IndexOf(order, n); return i < 0 ? 99 : i; }).ThenBy(n => n);
            foreach (var d in dirs)
            {
                int i = Array.IndexOf(order, d);
                res.Add(new Cat { Name = d, Label = i >= 0 ? labels[i] : d, Items = Items(System.IO.Path.Combine(Root, d)) });
            }
            return res;
        }
        public static List<AppItem> Items(string dir)
        {
            if (!Directory.Exists(dir)) return new List<AppItem>();
            return Directory.GetFiles(dir)
                .Where(f => exts.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()))
                .Select(f => new AppItem { Path = f, Name = Clean(f) })
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        public static string Clean(string f)
        {
            string n = System.IO.Path.GetFileNameWithoutExtension(f);
            n = Regex.Replace(n, @" - Shortcut$", "");
            n = Regex.Replace(n, @"\.exe$", "", RegexOptions.IgnoreCase);
            return n.Replace("™", "").Replace("®", "").Trim();
        }
        public static List<AppItem> DockItems()
        {
            var items = Items(DockDir);
            var ord = File.Exists(OrderFile) ? File.ReadAllLines(OrderFile).ToList() : new List<string>();
            foreach (var it in items) it.Exe = ExeName(it.Path);
            return items.OrderBy(it => { int i = ord.FindIndex(x => x.Equals(System.IO.Path.GetFileName(it.Path), StringComparison.OrdinalIgnoreCase)); return i < 0 ? 9999 : i; }).ToList();
        }
        public static void SaveDockOrder(IEnumerable<AppItem> items)
        {
            File.WriteAllLines(OrderFile, items.Select(i => System.IO.Path.GetFileName(i.Path)).ToArray());
        }
        static string ExeName(string lnk)
        {
            try
            {
                string ext = System.IO.Path.GetExtension(lnk).ToLowerInvariant();
                if (ext == ".exe") return System.IO.Path.GetFileNameWithoutExtension(lnk);
                if (ext != ".lnk") return null;
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic s = sh.CreateShortcut(lnk);
                string target = s.TargetPath, args = s.Arguments;
                var m = Regex.Match(args ?? "", @"--processStart\s+""?([^"" ]+)\.exe", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value;
                return string.IsNullOrEmpty(target) ? null : System.IO.Path.GetFileNameWithoutExtension(target);
            }
            catch { return null; }
        }
        public static void AddToDock(string src)
        {
            Directory.CreateDirectory(DockDir);
            string ext = System.IO.Path.GetExtension(src).ToLowerInvariant();
            string name = System.IO.Path.GetFileNameWithoutExtension(src);
            string dest;
            if (ext == ".lnk" || ext == ".url" || ext == ".appref-ms") { dest = Unique(name, ext); File.Copy(src, dest); }
            else
            {
                dest = Unique(name, ".lnk");
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic s = sh.CreateShortcut(dest);
                s.TargetPath = src;
                if (File.Exists(src)) s.WorkingDirectory = System.IO.Path.GetDirectoryName(src);
                s.Save();
            }
            var cur = DockItems().Select(i => System.IO.Path.GetFileName(i.Path))
                .Where(n => !n.Equals(System.IO.Path.GetFileName(dest), StringComparison.OrdinalIgnoreCase)).ToList();
            cur.Add(System.IO.Path.GetFileName(dest));
            File.WriteAllLines(OrderFile, cur.ToArray());
        }
        static string Unique(string name, string ext)
        {
            string p = System.IO.Path.Combine(DockDir, name + ext); int n = 2;
            while (File.Exists(p)) p = System.IO.Path.Combine(DockDir, name + " (" + (n++) + ")" + ext);
            return p;
        }
        public static List<string> Recent()
        {
            try { return File.Exists(RecentFile) ? File.ReadAllLines(RecentFile).Where(File.Exists).Take(7).ToList() : new List<string>(); }
            catch { return new List<string>(); }
        }
        static void PushRecent(string path)
        {
            try
            {
                if (Directory.Exists(path)) return;
                string name = Clean(path);
                var l = Recent(); l.RemoveAll(x => Clean(x).Equals(name, StringComparison.OrdinalIgnoreCase)); l.Insert(0, path);
                File.WriteAllLines(RecentFile, l.Take(7).ToArray());
            }
            catch { }
        }
        public static string LastTab { get { try { return File.Exists(StateFile) ? File.ReadAllText(StateFile).Trim() : null; } catch { return null; } } set { try { File.WriteAllText(StateFile, value ?? ""); } catch { } } }

        // ShellExecute runs on its own STA thread: launching from a spun-down HDD blocks for seconds and must not freeze the UI.
        public static void Launch(string path)
        {
            PushRecent(path);
            var t = new Thread(() => LaunchNow(path)) { IsBackground = true, Name = "launch" };
            t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        static void LaunchNow(string path)
        {
            try
            {
                var psi = new ProcessStartInfo(path) { UseShellExecute = true };
                string dir = System.IO.Path.GetDirectoryName(path);
                if (System.IO.Path.GetExtension(path).ToLowerInvariant() == ".exe" && Directory.Exists(dir)) psi.WorkingDirectory = dir;
                Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) MessageBox.Show("Could not open:\n" + path + "\n\n" + ex.Message, "DeskShelf");
            }
            catch (Exception ex) { MessageBox.Show("Could not open:\n" + path + "\n\n" + ex.Message, "DeskShelf"); }
        }
        public static void Run(string exe, string args)
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); } catch { }
        }

        // ── Find installed apps and file each one under exactly one category ──
        // Sources: Start Menu, desktop shortcuts, Steam, Epic, Microsoft Store, uninstall list, and game folders on every fixed drive.
        // imported.txt holds the identity of everything already handled, so an app the user deletes or moves stays that way.
        public static readonly string[] StartMenuDirs =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        };
        static readonly string ImportedFile = System.IO.Path.Combine(AppDir, "imported.txt");
        static readonly string OrganizedFile = System.IO.Path.Combine(AppDir, "organized-v1.txt");
        static readonly string ScanLog = System.IO.Path.Combine(AppDir, "scan.log");
        const string GAMES = "Games", LAUNCH = "Launchers & Emulators", MODS = "Game Tools & Mods", WEB = "Internet & Chat", MEDIA = "Media & Creative", DEV = "Dev & AI", OFFICE = "Office & Docs", SYS = "System Tools", OTHER = "Other Apps";
        public static string[] Categories { get { return order; } }

        static Regex Rx(string p) { return new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }
        static readonly Regex junk = Rx(@"uninstall(?!er)|(?<!revo |geek |iobit |bulk crap )uninstaller|卸载|Ð¶ÔØ|readme|read me|\bhelp\b|\bmanuals?\b|documentation|module docs|website|web site|license|release notes|changelog|\bdebug|no uac|safe mode|\bsupport\b|\bfaqs?\b|homepage|on the web|tutorials?\b|what is new|reset settings|\bsamples?\b|format reference|localization reference|error reporter|app recovery|\bupdater\b|check for updates|(about|configure|visit) java|unload kernel|edit .*config|install additional tools|(cross|native) tools|tap virtual|(start|stop) (service|radmin server)|settings for|package manager|language preferences|free book|layout editor|skin designer|configuring your|tools for .*apps|app cert kit|application verifier|software development kit|maintenance tool|vulkan cube|window spy|convert \.ahk|overlay host|autohotkey setup|codec tweak|immersive control|sentinel tray|git release");
        static readonly Regex junkDir = Rx(@"\\(startup|configuration|tools|utilities|sdk|uninstall|documents|links|kernel stuff|administrative tools|accessories|accessibility|system tools|windows powershell|windows kits|maintenance|visual studio tools)\\");
        static readonly Regex notApp = Rx(@"\.(txt|pdf|chm|html?|url|ini|hlp|rtf|docx?|md|cfg|xml|dll|log)$");
        static readonly Regex hostExe = Rx(@"\\(cmd|powershell|pwsh|explorer|javaw?|pythonw?|wscript|cscript|mshta|rundll32|msiexec|update|wt|chrome|msedge|brave|chrome_proxy|msedge_proxy|RiotClientServices)\.exe$");
        static readonly Regex gamePath = Rx(@"\\games?( [^\\]*)?\\|\\steamapps\\common\\|\\GOG Games\\|\\XboxGames\\");

        static readonly Regex rMods = Rx(@"cheat engine|r2modman|lumafly|\bvortex\b|mod (manager|organizer|loader)|\bmods?\b|openiv|save editor|achievement watcher|gamesir|virtual controller|x360ce|ds4windows|luatools|steamidra|nbtexplorer|\btrainer\b|wemod|reshade|\bapollo\b|sunshine|moonlight|\bgopher\b|nitrox|probd");
        static readonly Regex rLaunch = Rx(@"ldplayer|ldmulti|bluestacks|\bnox\b|\bmemu\b|gameloop|emulator|rpcs3|yuzu|ryujinx|\bdolphin\b|pcsx|ppsspp|retroarch|msi app player|\blauncher\b|sklauncher|tlauncher|^steam$|epic games|gog galaxy|ubisoft connect|battle\.net|playnite|riot client|curseforge|modrinth|\bstove\b|^ea( app)?$|^xbox$|heroic|\bvodka\b|geforce now|^itch$");
        static readonly Regex rGame = Rx(@"genshin impact|valorant|blood strike|roblox|^minecraft|fortnite|league of legends|counter-strike|^dota|honkai|zenless|wuthering");
        static readonly Regex rDev = Rx(@"visual studio|vs ?code|antigravity|^cursor$|windsurf|android studio|intellij|pycharm|webstorm|\brider\b|eclipse|node\.?js|\bpython\b|^idle\b|^git\b|github|docker|postman|vulkan|cmake|\bqt\b|unity hub|godot|unreal|autohotkey|developer (command|powershell)|arduino|sublime text|ollama|chatbox|chatgpt|\bclaude\b|lm studio|\bai\b|gemini|copilot|perplexity|comfyui|\bnova\b|mysql|mongodb|dbeaver|putty|winscp|filezilla|\bIDE\b");
        static readonly Regex rWeb = Rx(@"chrome|firefox|\bedge\b|\bopera\b|\bbrave\b|browser|vivaldi|discord|telegram|whatsapp|messenger|\bsignal\b|slack|\bzoom\b|skype|\bteams\b|torrent|download|\bvpn\b|\bwarp\b|tailscale|anydesk|teamviewer|ultraviewer|\bradmin\b|rustdesk|localsend|shareit|quick share|\bfeem\b|playit|phone link|thunderbird");
        static readonly Regex rOffice = Rx(@"^(word|excel|powerpoint|access|publisher|outlook.*|onenote.*)$|sticky notes|notion|obsidian|acrobat|\bpdf\b|libreoffice|openoffice|\bwps\b|evernote|notepad|todoist");
        static readonly Regex rMedia = Rx(@"\bvlc\b|\bmedia\b|music|\bvideo|photo|\bpaint\b|\bgimp\b|\bobs\b|audio (editor|recorder)|audacity|spotify|stremio|potplayer|\bplayer\b|capcut|handbrake|wallpaper|speaktype|camo studio|iptv|adobe|premiere|after effects|illustrator|figma|canva|blender|davinci|krita|inkscape|lightroom|k-lite|kodi|plex|itunes|jellyfin");
        static readonly Regex rSys = Rx(@"monitor|bleachbit|cleaner|\bdriver|\butilit|\bmanager\b|settings|terminal|\bshell\b|backup|antivirus|defender|core temp|\b[cg]pu\b|cpu-z|gpu-z|hwinfo|rivatuner|afterburner|powertoys|rainmeter|7-zip|winrar|\bzip\b|graphics|nvidia|\bintel\b|uninstaller|\bdisk\b|crystaldisk|\bicue\b|\brgb|everything|wiztree|unlocker|cursor hider|soundswitch|control panel|recycle bin|this pc|avro|bijoy|keyboard|wellbeing|sentinel|\bvivo");

        static string Match(string s, bool gamesFirst)
        {
            if (rMods.IsMatch(s)) return MODS;
            if (rGame.IsMatch(s) && !Regex.IsMatch(s, "launcher", RegexOptions.IgnoreCase)) return GAMES;
            if (rLaunch.IsMatch(s)) return LAUNCH;
            if (gamesFirst) return GAMES;
            if (rOffice.IsMatch(s)) return OFFICE;
            if (rMedia.IsMatch(s)) return MEDIA;
            if (rWeb.IsMatch(s)) return WEB;
            if (rSys.IsMatch(s)) return SYS;
            if (rDev.IsMatch(s)) return DEV;
            return null;
        }
        // Name first, then where it is installed, then the publisher/description inside the exe. Null = no idea.
        static string Category(string name, string target)
        {
            string t = target ?? "";
            string c = Match(name, gamePath.IsMatch(t));
            if (c != null) return c;
            if (!t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || hostExe.IsMatch(t) || !File.Exists(t)) return null;
            try
            {
                string d = System.IO.Path.GetDirectoryName(t);
                if (Directory.EnumerateFiles(d).Any(f => engine.IsMatch(System.IO.Path.GetFileName(f)))) return GAMES;
                var v = FileVersionInfo.GetVersionInfo(t);
                return Match((v.FileDescription ?? "") + " \n " + (v.ProductName ?? "") + " \n " + (v.Comments ?? ""), false);
            }
            catch { return null; }
        }

        // "Play Foo (64-bit)" and "Foo" are the same app
        static string Norm(string name)
        {
            string n = Regex.Replace(name, @"\([^)]*\b(64|32)[- ]?bit[^)]*\)|\b(64|32)[- ]?bit\b|\bx64\b|\bx86\b", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"^play\s+", "", RegexOptions.IgnoreCase);
            n = new string(n.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            return n.Length > 0 ? n : name.ToLowerInvariant();
        }

        // Identity of a shortcut: s:steam id, e:epic app, a:store app, t:exe (plus arguments for hosts such as cmd or java)
        static string Ident(string path)
        {
            try
            {
                string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".url")
                {
                    var u = File.ReadAllLines(path).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
                    if (u == null) return null;
                    var m = Regex.Match(u, @"steam://rungameid/(\d+)", RegexOptions.IgnoreCase); if (m.Success) return "s:" + m.Groups[1].Value;
                    m = Regex.Match(u, @"com\.epicgames\.launcher://apps/([^?]+)", RegexOptions.IgnoreCase);
                    if (m.Success) return "e:" + Uri.UnescapeDataString(m.Groups[1].Value).Split(':').Last();
                    return "u:" + u.Substring(4);
                }
                if (ext != ".lnk") return "t:" + path.ToLowerInvariant();
                var i = Link(path);
                if (i.Desc.StartsWith("aumid:")) return "a:" + i.Desc.Substring(6);
                if (i.Target.Length == 0) return "l:" + System.IO.Path.GetFileName(path).ToLowerInvariant();
                return "t:" + i.Target.ToLowerInvariant() + (hostExe.IsMatch(i.Target) ? "|" + i.Args.ToLowerInvariant() : "");
            }
            catch { return null; }
        }

        // ── Installed sets; null = could not be read reliably, so nothing is pruned from it ──
        static HashSet<string> steamIds, epicApps, storeApps;

        class Found { public string Key, Name, Src, Cat, Target; public Action<string> Write; public string Ext; }

        static string SafeName(string s)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) s = s.Replace(c.ToString(), "");
            return Regex.Replace(s, @"\s+", " ").Trim().TrimEnd('.');
        }
        static string RegStr(Microsoft.Win32.RegistryKey k, string n) { return (k.GetValue(n) as string ?? "").Trim().Trim('"'); }

        static IEnumerable<Found> FromShortcuts()
        {
            var desk = new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) };
            foreach (var d in StartMenuDirs.Concat(desk))
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
                bool isDesk = desk.Contains(d);
                string[] files;
                try { files = Directory.GetFiles(d, "*.*", isDesk ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories); } catch { continue; }
                foreach (var f in files)
                {
                    string ext = System.IO.Path.GetExtension(f).ToLowerInvariant(), name = Clean(f);
                    if (ext != ".lnk" && ext != ".url" && ext != ".appref-ms") continue;
                    if (junk.IsMatch(name) || (!isDesk && junkDir.IsMatch(f.Substring(d.Length)))) continue;
                    string key = Ident(f), target = null;
                    if (key == null) continue;
                    // web links are not apps; Steam and Epic games come from their own install lists
                    if (ext == ".url") { if (Regex.IsMatch(key, @"^(s:|e:|u:(https?|file):)", RegexOptions.IgnoreCase)) continue; }
                    else if (ext == ".lnk")
                    {
                        target = Link(f).Target;
                        if (notApp.IsMatch(target) || Directory.Exists(target) || Dead(f)) continue;
                        if (isDesk && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    string src = f;
                    yield return new Found { Key = key, Name = Regex.Replace(name, @"^Play (?=\S)", ""), Src = isDesk ? "desktop" : "startmenu", Target = target, Ext = ext, Write = p => File.Copy(src, p) };
                }
            }
        }

        static IEnumerable<Found> FromSteam()
        {
            var res = new List<Found>(); var ids = new HashSet<string>(); bool ok = true;
            try
            {
                string root = null;
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) if (k != null) root = RegStr(k, "SteamPath").Replace('/', '\\');
                string vdf = root == null ? null : System.IO.Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (vdf == null || !File.Exists(vdf)) { steamIds = null; return res; }
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    string lib = System.IO.Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps");
                    if (!Directory.Exists(lib)) { ok = false; continue; } // drive unplugged
                    foreach (var acf in Directory.GetFiles(lib, "appmanifest_*.acf"))
                    {
                        string t = File.ReadAllText(acf, Encoding.UTF8);
                        string id = Regex.Match(t, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value, name = Regex.Match(t, "\"name\"\\s+\"([^\"]+)\"").Groups[1].Value;
                        int st; int.TryParse(Regex.Match(t, "\"StateFlags\"\\s+\"(\\d+)\"").Groups[1].Value, out st);
                        if (id == "") { ok = false; continue; }
                        ids.Add(id);
                        if (name == "" || (st & 4) == 0 || Regex.IsMatch(name, @"redistributable|^proton\b|linux runtime|soundtrack|dedicated server|\bSDK\b", RegexOptions.IgnoreCase)) continue;
                        string ico = "";
                        foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                            using (var b = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view))
                            using (var k = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Steam App " + id)) if (k != null && ico == "") ico = RegStr(k, "DisplayIcon");
                        string body = "[InternetShortcut]\r\nURL=steam://rungameid/" + id + "\r\nIconIndex=0\r\n" + (ico != "" ? "IconFile=" + ico + "\r\n" : "");
                        res.Add(new Found { Key = "s:" + id, Name = name, Src = "steam", Cat = rMedia.IsMatch(name) && id == "431960" ? MEDIA : GAMES, Ext = ".url", Write = p => File.WriteAllText(p, body, Encoding.Default) });
                    }
                }
            }
            catch { ok = false; }
            steamIds = ok && ids.Count > 0 ? ids : null;
            return res;
        }

        static readonly List<string> epicDirs = new List<string>();
        static IEnumerable<Found> FromEpic()
        {
            var res = new List<Found>(); epicApps = null; epicDirs.Clear();
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(dir)) return res;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*.item"))
                {
                    string t = File.ReadAllText(f, Encoding.UTF8);
                    Func<string, string> g = n => Regex.Unescape(Regex.Match(t, "\"" + n + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"").Groups[1].Value);
                    string app = g("AppName"), name = g("DisplayName"), loc = g("InstallLocation").Replace('/', '\\'), main = g("MainGameAppName");
                    if (app == "") continue;
                    ids.Add(app); if (loc != "") epicDirs.Add(loc);
                    if (name == "" || (main != "" && main != app) || Regex.IsMatch(t, "\"bIsIncompleteInstall\"\\s*:\\s*true")) continue;
                    string exe = System.IO.Path.Combine(loc, g("LaunchExecutable").Replace('/', '\\'));
                    string url = "com.epicgames.launcher://apps/" + Uri.EscapeDataString(g("CatalogNamespace") + ":" + g("CatalogItemId") + ":" + app) + "?action=launch&silent=true";
                    string body = "[InternetShortcut]\r\nURL=" + url + "\r\nIconIndex=0\r\nIconFile=" + exe + "\r\n";
                    res.Add(new Found { Key = "e:" + app, Name = name, Src = "epic", Cat = Regex.IsMatch(t, "\"games\"") ? GAMES : null, Ext = ".url", Write = p => File.WriteAllText(p, body, Encoding.Default) });
                }
                epicApps = ids;
            }
            catch { }
            return res;
        }

        static IEnumerable<Found> FromStore()
        {
            var res = new List<Found>(); var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic items = sh.NameSpace("shell:AppsFolder").Items();
                int n = items.Count;
                for (int i = 0; i < n; i++)
                {
                    dynamic it = items.Item(i); string id = it.Path, name = it.Name;
                    if (id == null || !id.Contains("!") || id.Contains("\\")) continue;
                    ids.Add(id);
                    // apps that ship with Windows stay in the Start menu; the ones people install on purpose come in
                    if (Regex.IsMatch(id, @"^(microsoft|windows)", RegexOptions.IgnoreCase) && !Regex.IsMatch(id, @"minecraft|GamingApp|WindowsTerminal|Copilot|Todos|Whiteboard|MicrosoftTeams", RegexOptions.IgnoreCase)) continue;
                    string aumid = id;
                    res.Add(new Found { Key = "a:" + id, Name = name, Src = "store", Cat = id.EndsWith("!Game", StringComparison.OrdinalIgnoreCase) ? GAMES : null, Ext = ".lnk", Write = p => ShellLink.WriteStoreApp(p, aumid) });
                }
                storeApps = ids.Count > 5 ? ids : null;
            }
            catch { storeApps = null; }
            return res;
        }

        static IEnumerable<Found> FromUninstallList()
        {
            foreach (var hv in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
                foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                    using (var b = Microsoft.Win32.RegistryKey.OpenBaseKey(hv, view))
                    using (var root = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (root == null) continue;
                        foreach (var sub in root.GetSubKeyNames())
                        {
                            string name, dir, ico, pub; bool hidden;
                            using (var k = root.OpenSubKey(sub))
                            {
                                if (k == null || sub.StartsWith("Steam App ")) continue;
                                name = RegStr(k, "DisplayName"); dir = RegStr(k, "InstallLocation").Replace('/', '\\').TrimEnd('\\'); pub = RegStr(k, "Publisher");
                                ico = Regex.Replace(RegStr(k, "DisplayIcon"), "\"?,\\s*-?\\d+$", "").Trim('"'); hidden = Convert.ToString(k.GetValue("SystemComponent")) == "1";
                            }
                            if (name == "" || hidden || dir.Length < 4 || junk.IsMatch(name) || dir.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            name = Regex.Replace(name, @"\s*(MULTi\d+.*|version [\d.]+.*|\bv?\d+(\.\d+)+.*|\((User|x64|x86)[^)]*\))$", "", RegexOptions.IgnoreCase).Trim(' ', '-');
                            if (name == "" || !Directory.Exists(dir)) continue; // moved or deleted games leave stale entries here
                            string exe = null;
                            if (gamePath.IsMatch(dir + "\\")) exe = GameExe(dir, name);
                            else if (ico.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && ico.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) && File.Exists(ico) && !badExe.IsMatch(System.IO.Path.GetFileName(ico))
                                && !Regex.IsMatch(pub, @"^(microsoft|intel|nvidia|realtek)", RegexOptions.IgnoreCase) && !Regex.IsMatch(name, @"redistributable|runtime|\bdriver|\bsdk\b|anti-?cheat|service", RegexOptions.IgnoreCase)) exe = ico;
                            if (exe != null) { string x = exe; yield return new Found { Key = "t:" + x.ToLowerInvariant(), Name = name, Src = "installed", Target = x, Ext = ".lnk", Write = p => ShellLink.WriteExe(p, x) }; }
                        }
                    }
        }

        // Portable and repacked games: every folder inside a "Games..." folder at the root of a fixed drive.
        static IEnumerable<Found> FromGameFolders()
        {
            foreach (var dr in DriveInfo.GetDrives())
            {
                string[] roots;
                try { if (dr.DriveType != DriveType.Fixed || !dr.IsReady) continue; roots = Directory.GetDirectories(dr.RootDirectory.FullName); } catch { continue; }
                foreach (var r in roots)
                {
                    string rn = System.IO.Path.GetFileName(r);
                    if (!Regex.IsMatch(rn, @"\bgames?\b", RegexOptions.IgnoreCase) || Regex.IsMatch(rn, @"save|backup", RegexOptions.IgnoreCase)) continue;
                    string[] subs; try { subs = Directory.GetDirectories(r); } catch { continue; }
                    foreach (var d in subs)
                    {
                        string n = System.IO.Path.GetFileName(d);
                        if (Regex.IsMatch(n, @"repack|\bcache\b", RegexOptions.IgnoreCase) || Directory.Exists(System.IO.Path.Combine(d, ".egstore"))) continue;
                        if (epicDirs.Any(e => e.TrimEnd('\\').Equals(d, StringComparison.OrdinalIgnoreCase))) continue;
                        n = Regex.Replace(n, @"\[[^\]]*\]|\([^)]*\)|[. _-]+v\d+(\.\d+)*.*$", " ");
                        if (!n.Contains(" ") || n.IndexOf('.') > 0) n = n.Replace('.', ' ').Replace('_', ' ');
                        n = Regex.Replace(n, @"\s+", " ").Trim(' ', '-');
                        if (n == "") continue;
                        if (n == n.ToLowerInvariant()) n = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n);
                        string exe = GameExe(d, n); if (exe == null) continue;
                        yield return new Found { Key = "t:" + exe.ToLowerInvariant(), Name = n, Src = "folder", Cat = GAMES, Target = exe, Ext = ".lnk", Write = p => ShellLink.WriteExe(p, exe) };
                    }
                }
            }
        }
        static readonly Regex engine = Rx(@"^(UnityPlayer\.dll|steam_api(64)?\.dll|EOSSDK-.*\.dll|bink2?w(32|64)\.dll|oo2core.*\.dll|GalaxyPeer.*|Galaxy(64)?\.dll|GameAssembly\.dll|goggame-.*|PhysX.*\.dll|fmod.*\.dll|pakchunk.*\.pak|.*-Windows(NoEditor)?\.pak)$");
        static readonly Regex badExe = Rx(@"unins|setup|install|crash|redist|vc_?red|dxweb|directx|dotnet|helper|report|server|handler|anticheat|battleye|\bbe(service)?\b|touchup|cleanup|activation|config|settings|benchmark|language|quicksfv|update|service|patch|diagnos|cef|webview|dowser|ffmpeg|7z");
        // The exe most likely to start the game, or null when the folder does not look like a game.
        static string GameExe(string root, string title)
        {
            string best = null; double top = double.MinValue; bool isGame = false; int visited = 0; string ship = null; var exes = new List<string>();
            string nt = Norm(title), initials = new string(Regex.Matches(title, @"[A-Za-z0-9]+").Cast<Match>().Select(m => char.ToLowerInvariant(m.Value[0])).ToArray());
            var q = new Queue<KeyValuePair<string, int>>(); q.Enqueue(new KeyValuePair<string, int>(root, 0));
            while (q.Count > 0 && visited++ < 400)
            {
                var cur = q.Dequeue();
                try
                {
                    foreach (var f in Directory.EnumerateFiles(cur.Key))
                    {
                        string fn = System.IO.Path.GetFileName(f);
                        if (!isGame && engine.IsMatch(fn)) isGame = true;
                        if (!fn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || badExe.IsMatch(fn)) continue;
                        string e = Norm(Regex.Replace(fn, @"(-Win64-Shipping|_dx1[12]|_vk)?\.exe$", "", RegexOptions.IgnoreCase));
                        exes.Add(f); if (Regex.IsMatch(fn, @"-Win(64|GDK)-Shipping\.exe$", RegexOptions.IgnoreCase)) { ship = f; isGame = true; }
                        double s = Math.Log(1 + new FileInfo(f).Length / 1048576.0, 2) * 6 - cur.Value * 8;
                        if (e == nt) s += 100; else if (nt.Contains(e) || e.Contains(nt)) s += 70; else if (initials.Length > 1 && e.StartsWith(initials)) s += 60;
                        if (e.Contains("launcher")) s -= 40;
                        if (s > top) { top = s; best = f; }
                    }
                    if (cur.Value < 4)
                        foreach (var d in Directory.EnumerateDirectories(cur.Key))
                            if (!Regex.IsMatch(System.IO.Path.GetFileName(d), @"redist|directx|support|uninstall|crack|backup|\bmods?\b", RegexOptions.IgnoreCase)) q.Enqueue(new KeyValuePair<string, int>(d, cur.Value + 1));
                }
                catch { }
            }
            if (ship != null)
            {
                // Unreal: Foo-Win64-Shipping.exe is the game, a small Foo.exe near the top starts it
                string stem = Regex.Replace(System.IO.Path.GetFileName(ship), @"-Win.*$", "") + ".exe";
                best = exes.FirstOrDefault(x => System.IO.Path.GetFileName(x).Equals(stem, StringComparison.OrdinalIgnoreCase)) ?? ship;
            }
            return isGame ? best : null;
        }

        static string ToRemoved(string f)
        {
            string to = System.IO.Path.Combine(RemovedDir, System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f)));
            Directory.CreateDirectory(to);
            string dest = System.IO.Path.Combine(to, System.IO.Path.GetFileName(f));
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(f, dest); return dest;
        }
        public static bool MoveTo(string path, string cat)
        {
            try
            {
                string dir = System.IO.Path.Combine(Root, cat); Directory.CreateDirectory(dir);
                string dest = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(path));
                if (File.Exists(dest)) return false;
                File.Move(path, dest);
                if (File.Exists(RecentFile)) File.WriteAllLines(RecentFile, File.ReadAllLines(RecentFile).Select(l => l.Equals(path, StringComparison.OrdinalIgnoreCase) ? dest : l).ToArray());
                return true;
            }
            catch { return false; }
        }

        // Once: take duplicates and non-apps out of the launcher and refile what the old keyword sorter put in the wrong place.
        static void Organize(Action<string> log)
        {
            if (File.Exists(OrganizedFile)) return;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var names = new HashSet<string>();
            foreach (var c in Load())
                foreach (var it in c.Items.OrderBy(i => Regex.IsMatch(System.IO.Path.GetFileName(i.Path), @"shortcut|^start |\.exe", RegexOptions.IgnoreCase) ? 1 : 0))
                {
                    try
                    {
                        string id = Ident(it.Path) ?? it.Path;
                        bool dup = ids.Contains(id) || names.Contains(Norm(it.Name));
                        if (dup || junk.IsMatch(it.Name)) { ToRemoved(it.Path); log((dup ? "duplicate  " : "not an app ") + c.Name + "\\" + it.Name); continue; }
                        ids.Add(id); names.Add(Norm(it.Name));
                        if (c.Name == GAMES) continue;
                        string want = id == "s:431960" ? MEDIA : id.StartsWith("s:") || id.StartsWith("e:") ? GAMES : Category(it.Name, id.StartsWith("t:") ? id.Substring(2).Split('|')[0] : null);
                        if (want != null && want != c.Name && MoveTo(it.Path, want)) log("moved      " + it.Name + ": " + c.Name + " -> " + want);
                    }
                    catch { }
                }
            File.WriteAllText(OrganizedFile, DateTime.Now.ToString("s"));
        }

        static void Import(Action<string> log)
        {
            var done = new HashSet<string>(File.Exists(ImportedFile) ? File.ReadAllLines(ImportedFile) : new string[0], StringComparer.OrdinalIgnoreCase);
            int before = done.Count;
            // forget apps that are gone, so a reinstall is picked up again
            Func<string, bool> gone = k =>
            {
                string v = k.Substring(2);
                if (k.StartsWith("s:")) return steamIds != null && !steamIds.Contains(v);
                if (k.StartsWith("e:")) return epicApps != null && !epicApps.Contains(v);
                if (k.StartsWith("a:")) return storeApps != null && !storeApps.Contains(v);
                if (k.StartsWith("t:")) { v = v.Split('|')[0]; try { return v.Length > 3 && v[1] == ':' && Directory.Exists(System.IO.Path.GetPathRoot(v)) && !File.Exists(v); } catch { return false; } }
                return false;
            };
            var found = new List<Found>();
            foreach (var src in new Func<IEnumerable<Found>>[] { FromSteam, FromEpic, FromShortcuts, FromStore, FromUninstallList, FromGameFolders })
                try { foreach (var f in src()) found.Add(f); } catch (Exception ex) { log("scan error " + ex.Message); }
            bool dirty = done.RemoveWhere(k => k.Length < 3 || gone(k)) > 0;

            var items = Load().SelectMany(c => c.Items).Where(i => { string id = Ident(i.Path); return id == null || !gone(id); }).ToList();
            var ids = new HashSet<string>(items.Select(i => Ident(i.Path)).Where(x => x != null), StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(items.Select(i => Norm(i.Name)));
            foreach (var f in found)
            {
                if (done.Contains(f.Key)) continue;
                string nn = Norm(Clean(f.Name + ".x"));
                if (ids.Contains(f.Key) || names.Contains(nn)) { done.Add(f.Key); dirty = true; continue; }
                try
                {
                    string cat = f.Cat ?? Category(f.Name, f.Target) ?? OTHER, dir = System.IO.Path.Combine(Root, cat);
                    Directory.CreateDirectory(dir);
                    string dest = System.IO.Path.Combine(dir, SafeName(f.Name) + f.Ext);
                    if (!File.Exists(dest)) f.Write(dest);
                    ids.Add(f.Key); names.Add(nn); done.Add(f.Key); dirty = true;
                    log("added      " + cat + "\\" + f.Name + "  (" + f.Src + ")");
                }
                catch (Exception ex) { log("failed     " + f.Name + ": " + ex.Message); }
            }
            if (dirty || done.Count != before) File.WriteAllLines(ImportedFile, done.OrderBy(x => x).ToArray());
        }

        // Cheap fingerprint (registry key names and three folder times, all on C:) that changes when something is installed or removed.
        static string Signature()
        {
            var sb = new StringBuilder();
            foreach (var hv in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
                foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                    try { using (var b = Microsoft.Win32.RegistryKey.OpenBaseKey(hv, view)) using (var k = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall")) if (k != null) sb.Append(string.Join("|", k.GetSubKeyNames())); } catch { }
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages")) if (k != null) sb.Append(string.Join("|", k.GetSubKeyNames().Select(n => n.Split('_')[0]).Distinct())); } catch { }
            foreach (var d in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests") })
                try { sb.Append(Directory.GetLastWriteTimeUtc(d).Ticks).Append('|'); } catch { }
            return sb.ToString();
        }

        // ── Drop launcher/dock shortcuts whose app was uninstalled or deleted ──
        // Dead shortcuts are moved to _app\removed (not deleted), so nothing is lost by mistake.
        static readonly string RemovedDir = System.IO.Path.Combine(AppDir, "removed");
        static readonly Dictionary<string, KeyValuePair<DateTime, ShellLink.Info>> links = new Dictionary<string, KeyValuePair<DateTime, ShellLink.Info>>(StringComparer.OrdinalIgnoreCase);
        static ShellLink.Info Link(string lnk)
        {
            DateTime t = File.GetLastWriteTimeUtc(lnk);
            KeyValuePair<DateTime, ShellLink.Info> c;
            lock (links) if (links.TryGetValue(lnk, out c) && c.Key == t) return c.Value;
            ShellLink.Info r;
            try { r = ShellLink.Read(lnk); } catch { r = new ShellLink.Info(); }
            lock (links) links[lnk] = new KeyValuePair<DateTime, ShellLink.Info>(t, r);
            return r;
        }
        static bool Dead(string f)
        {
            string id = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && !Link(f).Desc.StartsWith("aumid:") ? null : Ident(f);
            if (id != null)
            {
                if (id.StartsWith("s:")) { long n; return steamIds != null && long.TryParse(id.Substring(2), out n) && n < int.MaxValue && !steamIds.Contains(id.Substring(2)); }
                if (id.StartsWith("e:")) return epicApps != null && !epicApps.Contains(id.Substring(2));
                if (id.StartsWith("a:")) return storeApps != null && !storeApps.Contains(id.Substring(2));
                return false;
            }
            string t = Link(f).Target;
            if (string.IsNullOrEmpty(t) || t.Contains("%") || !System.IO.Path.IsPathRooted(t)) return false; // MSI-advertised, shell folders, etc.
            string root = System.IO.Path.GetPathRoot(t);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\") || !Directory.Exists(root)) return false;  // drive unplugged / network: not proof
            return !File.Exists(t) && !Directory.Exists(t);
        }
        static void PruneDead(Action<string> log)
        {
            foreach (var d in Directory.GetDirectories(Root).Where(d => !System.IO.Path.GetFileName(d).StartsWith("_")))
                foreach (var f in Directory.GetFiles(d).Where(x => x.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || x.EndsWith(".url", StringComparison.OrdinalIgnoreCase)))
                    try { if (Dead(f)) { ToRemoved(f); log("uninstalled " + System.IO.Path.GetFileName(d) + "\\" + Clean(f)); } } catch { }
        }

        static DateTime lastMaintain; static string lastSig;
        static volatile bool forceNext; static Thread keeper; static readonly AutoResetEvent wake = new AutoResetEvent(false);
        // Import new installs + drop uninstalled apps. force = scan now; otherwise only when the install fingerprint changed.
        // The work runs on one long-lived STA thread (shell COM); callers only signal it, so the UI thread never waits.
        public static void Maintain(bool force)
        {
            if (force) forceNext = true;
            if (keeper == null)
            {
                keeper = new Thread(() => { while (true) { wake.WaitOne(); bool f = forceNext; forceNext = false; Scan(f); } }) { IsBackground = true, Name = "maintain", Priority = ThreadPriority.BelowNormal };
                keeper.SetApartmentState(ApartmentState.STA); keeper.Start();
            }
            wake.Set();
        }
        public static void Scan(bool force)
        {
            try
            {
                if (!force && (DateTime.UtcNow - lastMaintain).TotalSeconds < 20) return;
                lastMaintain = DateTime.UtcNow;
                string sig = Signature();
                if (!force && sig == lastSig) return;
                lastSig = sig;
                var lines = new List<string>(); Action<string> log = lines.Add;
                Organize(log); Import(log); PruneDead(log);
                if (lines.Count > 0) File.AppendAllText(ScanLog, "== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + string.Join("\r\n", lines) + "\r\n", Encoding.UTF8);
            }
            catch (Exception ex) { try { File.AppendAllText(ScanLog, ex + "\r\n"); } catch { } }
        }
    }

    // ───────────────────────────── Sensors ─────────────────────────────
    class Sensors
    {
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)] struct MEMSTAT { public uint len, load; public ulong totalPhys, availPhys, totalPage, availPage, totalVirt, availVirt, availExt; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT m);
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint t);
        [StructLayout(LayoutKind.Sequential)] struct NvUtil { public uint gpu, mem; }
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out NvUtil u);
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)] static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint len);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr OpenFileMapping(uint access, bool inherit, string name);
        [DllImport("kernel32.dll")] static extern IntPtr MapViewOfFile(IntPtr h, uint access, uint hi, uint lo, UIntPtr size);
        [DllImport("kernel32.dll")] static extern bool UnmapViewOfFile(IntPtr p);

        // Task Manager's CPU figure is "% Processor Utility" (counts turbo speed), not plain busy time; read the same counter.
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
        [StructLayout(LayoutKind.Explicit, Size = 16)] struct PdhVal { [FieldOffset(0)] public int Status; [FieldOffset(8)] public double Value; }
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr c, uint fmt, IntPtr type, out PdhVal v);
        IntPtr pq, pc;
        public double CpuTime; // plain busy time, fallback
        long pi, pk, pu;
        IntPtr gpu; bool nvOk;
        public string CpuName = "CPU", GpuName = "GPU";
        public double CpuLoad, CpuTemp = double.NaN, GpuLoad = double.NaN, GpuTemp = double.NaN, RamUsed, RamTotal;

        public Sensors()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    string n = (string)k.GetValue("ProcessorNameString");
                    n = Regex.Replace(n, @"\((R|TM)\)|CPU|Processor|\d+th Gen|@.*$", "", RegexOptions.IgnoreCase);
                    n = Regex.Replace(n, @"Core\s+", "", RegexOptions.IgnoreCase);
                    CpuName = Regex.Replace(n, @"\s+", " ").Trim();
                }
            }
            catch { }
            try
            {
                if (nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out gpu) == 0)
                {
                    nvOk = true;
                    var sb = new StringBuilder(96);
                    if (nvmlDeviceGetName(gpu, sb, 96) == 0) GpuName = sb.ToString().Replace("NVIDIA ", "").Replace("GeForce ", "");
                }
            }
            catch { nvOk = false; }
            try { if (PdhOpenQuery(null, IntPtr.Zero, out pq) != 0 || PdhAddEnglishCounter(pq, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out pc) != 0) pq = IntPtr.Zero; else PdhCollectQueryData(pq); } catch { pq = IntPtr.Zero; }
            long i, k2, u; GetSystemTimes(out i, out k2, out u); pi = i; pk = k2; pu = u;
        }

        public void Update()
        {
            long i, k, u; GetSystemTimes(out i, out k, out u);
            long di = i - pi, tot = (k - pk) + (u - pu); pi = i; pk = k; pu = u;
            if (tot > 0) CpuTime = Math.Max(0, Math.Min(100, (tot - di) * 100.0 / tot));
            PdhVal pv; CpuLoad = pq != IntPtr.Zero && PdhCollectQueryData(pq) == 0 && PdhGetFormattedCounterValue(pc, 0x200, IntPtr.Zero, out pv) == 0 ? Math.Max(0, Math.Min(100, pv.Value)) : CpuTime;

            var m = new MEMSTAT(); m.len = (uint)Marshal.SizeOf(m);
            if (GlobalMemoryStatusEx(ref m)) { RamTotal = m.totalPhys / 1073741824.0; RamUsed = (m.totalPhys - m.availPhys) / 1073741824.0; }

            if (nvOk)
            {
                uint t; NvUtil ut;
                GpuTemp = nvmlDeviceGetTemperature(gpu, 0, out t) == 0 ? t : double.NaN;
                GpuLoad = nvmlDeviceGetUtilizationRates(gpu, out ut) == 0 ? ut.gpu : double.NaN;
            }
            CpuTemp = Helper(); if (double.IsNaN(CpuTemp)) CpuTemp = CoreTemp();
        }

        // Our own elevated helper (C:\Program Files\DeskShelf\DeskShelfSensor.exe, task "DeskShelf Sensors"): UTC ticks, then degrees C.
        static double Helper()
        {
            IntPtr h = OpenFileMapping(4, false, "Local\\DeskShelfSensor");
            if (h == IntPtr.Zero) return double.NaN;
            IntPtr v = MapViewOfFile(h, 4, 0, 0, UIntPtr.Zero);
            try
            {
                if (v == IntPtr.Zero || Math.Abs(DateTime.UtcNow.Ticks - Marshal.ReadInt64(v, 0)) > 100000000) return double.NaN; // older than 10 s
                double t = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(v, 8));
                return t > 0 && t < 130 ? t : double.NaN;
            }
            finally { if (v != IntPtr.Zero) UnmapViewOfFile(v); Native.CloseHandle(h); }
        }
        // Fallback: Core Temp shared memory (CoreTempSharedData layout), used only if Core Temp happens to run.
        static double CoreTemp()
        {
            IntPtr h = OpenFileMapping(4, false, "CoreTempMappingObject");
            if (h == IntPtr.Zero) return double.NaN;
            IntPtr v = MapViewOfFile(h, 4, 0, 0, UIntPtr.Zero);
            try
            {
                if (v == IntPtr.Zero) return double.NaN;
                int cores = Marshal.ReadInt32(v, 1536), cpus = Math.Max(1, Marshal.ReadInt32(v, 1540));
                int n = Math.Min(256, cores * cpus);
                bool fahrenheit = Marshal.ReadByte(v, 2684) != 0, delta = Marshal.ReadByte(v, 2685) != 0;
                double max = double.NaN;
                for (int c = 0; c < n; c++)
                {
                    float t = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(v, 1544 + c * 4)), 0);
                    if (delta) t = Marshal.ReadInt32(v, 1024 + (c / Math.Max(1, cores)) * 4) - t;
                    if (double.IsNaN(max) || t > max) max = t;
                }
                if (fahrenheit && !double.IsNaN(max)) max = (max - 32) / 1.8;
                return max > 0 && max < 130 ? max : double.NaN;
            }
            finally { if (v != IntPtr.Zero) UnmapViewOfFile(v); Native.CloseHandle(h); }
        }
    }

    // ───────────────────────────── Look ─────────────────────────────
    static class UI
    {
        public static readonly FontFamily Font = new FontFamily("Segoe UI");
        public static readonly FontFamily Num = new FontFamily("Bahnschrift");
        public static readonly FontFamily NumLight = new FontFamily("Bahnschrift Light");
        public static readonly FontFamily Glyph = new FontFamily("Segoe MDL2 Assets");
        // Accent + glass tint follow the wallpaper (see Palette). Mutable brushes: every element updates live.
        public static readonly LinearGradientBrush Accent = new LinearGradientBrush(Color.FromRgb(160, 220, 255), Color.FromRgb(110, 180, 255), 0);
        public static readonly SolidColorBrush Tint = new SolidColorBrush(Color.FromArgb(0x50, 0x14, 0x18, 0x20));
        public static void ApplyPalette(Color accent, Color tint)
        {
            Accent.GradientStops[0].BeginAnimation(GradientStop.ColorProperty, CA(Lighten(accent, 0.25), 800));
            Accent.GradientStops[1].BeginAnimation(GradientStop.ColorProperty, CA(accent, 800));
            Tint.BeginAnimation(SolidColorBrush.ColorProperty, CA(tint, 800));
        }
        static Color Lighten(Color c, double k) { return Color.FromRgb((byte)(c.R + (255 - c.R) * k), (byte)(c.G + (255 - c.G) * k), (byte)(c.B + (255 - c.B) * k)); }
        public static readonly Brush OnLight = B(0xFF, 0x16, 0x18, 0x1F);
        public static readonly Brush Text = B(0xF5, 255, 255, 255), Sub = B(0xB0, 255, 255, 255), Faint = B(0x70, 255, 255, 255);
        public static readonly Brush Line = B(0x1A, 255, 255, 255), Chip = B(0x12, 255, 255, 255);
        public static readonly Brush Sheen = Lin(new[] { Color.FromArgb(0x24, 255, 255, 255), Color.FromArgb(0x06, 255, 255, 255), Color.FromArgb(0x00, 255, 255, 255) }, new[] { 0, 0.45, 1.0 }, new Point(0.5, 0), new Point(0.5, 1));
        // Liquid-glass rim: bright specular top-left, fading, soft return bottom-right.
        public static readonly Brush Edge = Lin(new[] { Color.FromArgb(0x8C, 255, 255, 255), Color.FromArgb(0x1E, 255, 255, 255), Color.FromArgb(0x0A, 255, 255, 255), Color.FromArgb(0x48, 255, 255, 255) }, new[] { 0, 0.3, 0.65, 1.0 }, new Point(0, 0), new Point(1, 1));
        public static readonly Brush SoftEdge = Lin(new[] { Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), Color.FromArgb(0x26, 255, 255, 255) }, new[] { 0, 0.5, 1.0 }, new Point(0, 0), new Point(0, 1));
        public static readonly Brush Glow = RadialGlow();
        public static Brush B(byte a, byte r, byte g, byte b) { var s = new SolidColorBrush(Color.FromArgb(a, r, g, b)); s.Freeze(); return s; }
        public static Brush Grad(Color a, Color b) { var g = new LinearGradientBrush(a, b, 0); g.Freeze(); return g; }
        static Brush Lin(Color[] c, double[] o, Point s, Point e)
        {
            var g = new LinearGradientBrush { StartPoint = s, EndPoint = e };
            for (int i = 0; i < c.Length; i++) g.GradientStops.Add(new GradientStop(c[i], o[i]));
            g.Freeze(); return g;
        }
        static Brush RadialGlow()
        {
            var r = new RadialGradientBrush { Center = new Point(0.15, 0), GradientOrigin = new Point(0.15, 0), RadiusX = 0.9, RadiusY = 0.55 };
            r.GradientStops.Add(new GradientStop(Color.FromArgb(0x1E, 255, 255, 255), 0));
            r.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 1));
            r.Freeze(); return r;
        }
        // Frosted outer shell: tint + specular rim + glow layers. Put content in the returned Grid.
        public static Border Shell(double radius, out Grid content)
        {
            var b = new Border { CornerRadius = new CornerRadius(radius), Background = Tint, BorderBrush = Edge, BorderThickness = new Thickness(1.2) };
            content = new Grid();
            content.Children.Add(new Border { CornerRadius = new CornerRadius(radius), Background = Glow, IsHitTestVisible = false });
            content.Children.Add(new Border { CornerRadius = new CornerRadius(radius, radius, 0, 0), Background = Sheen, Height = 90, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });
            b.Child = content;
            return b;
        }
        // Inner glass capsule (search, chips, buttons, hover plates).
        public static Border Capsule(double radius)
        {
            return new Border { CornerRadius = new CornerRadius(radius), Background = B(0x12, 255, 255, 255), BorderBrush = SoftEdge, BorderThickness = new Thickness(1) };
        }
        public static DoubleAnimation A(double to, int ms) { return new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }; }
        public static ColorAnimation CA(Color to, int ms) { return new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }; }
        public static TextBlock T(string s, double size, Brush fg, FontFamily f, FontWeight w) { return new TextBlock { Text = s, FontSize = size, Foreground = fg, FontFamily = f, FontWeight = w }; }
        public static TextBlock G(string glyph, double size, Brush fg) { return new TextBlock { Text = glyph, FontFamily = Glyph, FontSize = size, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; }
        public static double Scale(Visual v)
        {
            var s = PresentationSource.FromVisual(v);
            return s != null && s.CompositionTarget != null ? s.CompositionTarget.TransformToDevice.M11 : 1.0;
        }
        public static Window GlassWindow(string title)
        {
            var w = new Window
            {
                Title = title, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, FontFamily = Font, UseLayoutRounding = true, SnapsToDevicePixels = true
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            return w;
        }
    }

    // ───────────────────────────── Launcher ─────────────────────────────
    class Launcher
    {
        const double W = 640, Gap = 14, Radius = 30;
        public readonly Window Win;
        public IntPtr H;
        WinMover mover;
        readonly TextBox search;
        readonly TextBlock placeholder, recentHint;
        readonly WrapPanel chips;
        readonly StackPanel recentRow;
        readonly FrameworkElement recentBox;
        readonly WrapPanel grid;
        readonly ScrollViewer sv;
        List<Cat> cats = new List<Cat>();
        string tab;
        int sel = -1;
        List<Border> tiles = new List<Border>();
        public bool IsOpen, ByHover;
        IntPtr prevFg;
        public Action<string> PinToDock;

        public Launcher()
        {
            Win = UI.GlassWindow("DeskShelf Launcher");
            Win.Topmost = true; Win.Width = W; Win.Height = SystemParameters.PrimaryScreenHeight - 2 * Gap; Win.Left = -W - 40; Win.Top = Gap;

            Grid sheen;
            var root = UI.Shell(Radius, out sheen);
            var g = new Grid { Margin = new Thickness(28, 28, 26, 22) };
            foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                g.RowDefinitions.Add(new RowDefinition { Height = h });

            // search (no clock/date header: the desktop already shows the time)
            var sb = UI.Capsule(25); sb.Height = 50; sb.Margin = new Thickness(0, 0, 0, 20);
            var sg = new Grid();
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            sg.ColumnDefinitions.Add(new ColumnDefinition());
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sg.Children.Add(UI.G("", 15, UI.Sub));
            placeholder = UI.T("Search apps", 15, UI.Faint, UI.Font, FontWeights.Normal);
            placeholder.VerticalAlignment = VerticalAlignment.Center; placeholder.IsHitTestVisible = false;
            Grid.SetColumn(placeholder, 1); sg.Children.Add(placeholder);
            search = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = UI.Text, CaretBrush = Brushes.White, FontSize = 15, FontFamily = UI.Font, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0) };
            search.TextChanged += (s, e) => { placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; RenderChips(); Render(false); };
            Grid.SetColumn(search, 1); sg.Children.Add(search);
            var keyHint = new Border { CornerRadius = new CornerRadius(10), Background = UI.Chip, Padding = new Thickness(9, 3, 9, 4), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            keyHint.Child = UI.T("Ctrl  Alt  Space", 11, UI.Faint, UI.Font, FontWeights.Normal);
            Grid.SetColumn(keyHint, 2); sg.Children.Add(keyHint);
            sb.Child = sg;
            Grid.SetRow(sb, 0); g.Children.Add(sb);

            // recent
            var rb = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
            rb.Children.Add(Label("RECENT"));
            recentRow = new StackPanel { Orientation = Orientation.Horizontal };
            rb.Children.Add(recentRow);
            recentHint = UI.T("Apps you open from here or the dock will show up here.", 12, UI.Faint, UI.Font, FontWeights.Normal);
            recentHint.Margin = new Thickness(2, 0, 0, 4);
            rb.Children.Add(recentHint);
            recentBox = rb;
            Grid.SetRow(rb, 1); g.Children.Add(rb);

            // category chips
            chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            Grid.SetRow(chips, 2); g.Children.Add(chips);

            // grid
            grid = new WrapPanel { Margin = new Thickness(-6, 0, -6, 0) };
            sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = grid, PanningMode = PanningMode.VerticalOnly };
            Grid.SetRow(sv, 3); g.Children.Add(sv);

            // footer
            var foot = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            foot.Children.Add(new Border { Height = 1, Background = UI.Line, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -16, 0, 0) });
            var who = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var av = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = UI.Accent, BorderBrush = UI.SoftEdge, BorderThickness = new Thickness(1) };
            string un = Environment.UserName;
            av.Child = UI.T(un.Substring(0, 1).ToUpper(), 15, UI.OnLight, UI.Font, FontWeights.SemiBold);
            ((TextBlock)av.Child).HorizontalAlignment = HorizontalAlignment.Center; ((TextBlock)av.Child).VerticalAlignment = VerticalAlignment.Center;
            who.Children.Add(av);
            var unT = UI.T(un, 14, UI.Text, UI.Font, FontWeights.SemiBold); unT.Margin = new Thickness(12, 0, 0, 0); unT.VerticalAlignment = VerticalAlignment.Center;
            who.Children.Add(unT);
            foot.Children.Add(who);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            // No power actions here on purpose: use the Windows Start button for sleep / restart / shut down.
            btns.Children.Add(IconBtn("", "Open launcher folder", () => { Close(false); Store.Launch(Store.Root); }));
            btns.Children.Add(IconBtn("", "Windows Settings", () => { Close(false); Store.Run("ms-settings:", null); }));
            foot.Children.Add(btns);
            Grid.SetRow(foot, 4); g.Children.Add(foot);

            sheen.Children.Add(g);
            root.Child = sheen;
            Win.Content = root;

            Win.PreviewKeyDown += OnKey;
            Win.Deactivated += (s, e) => { if (!Menus.Open) Close(false); };
            tab = Store.LastTab;
        }

        public void Init()
        {
            H = new WindowInteropHelper(Win).EnsureHandle();
            Native.ToolWindow(H, false);
            Glass.Blur(H);
            Reload();
            // Stay shown, parked off-screen: opening is then a pure move with no first-frame render hitch.
            Win.ShowActivated = false;
            Win.Show();
            Glass.Shape(H, Px(W), Px(Win.Height), Px(Radius), false);
            mover = new WinMover(H);
            mover.Jump(ParkX, TopY);
        }

        static TextBlock Label(string s)
        {
            var t = UI.T(s, 11, UI.Faint, UI.Font, FontWeights.SemiBold); t.Margin = new Thickness(2, 0, 0, 10);
            return t;
        }

        FrameworkElement IconBtn(string glyph, string tip, Action act)
        {
            var b = UI.Capsule(19); b.Width = 38; b.Height = 38; b.Margin = new Thickness(8, 0, 0, 0); b.Cursor = Cursors.Hand; b.ToolTip = tip;
            var bg = new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)); b.Background = bg;
            b.Child = UI.G(glyph, 14, UI.Sub);
            b.MouseEnter += (s, e) => bg.BeginAnimation(SolidColorBrush.ColorProperty, UI.CA(Color.FromArgb(0x2C, 255, 255, 255), 140));
            b.MouseLeave += (s, e) => bg.BeginAnimation(SolidColorBrush.ColorProperty, UI.CA(Color.FromArgb(0x12, 255, 255, 255), 200));
            b.MouseLeftButtonUp += (s, e) => act();
            return b;
        }

        public void Reload()
        {
            try { cats = Store.Load(); } catch { cats = new List<Cat>(); }
            if (tab == null || (tab != "*" && !cats.Any(c => c.Name == tab))) tab = cats.Count > 0 ? cats[0].Name : "*";
            RenderChips(); Render(false); RenderRecent();
        }

        void RenderChips()
        {
            chips.Children.Clear();
            var all = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("*", "All") };
            all.AddRange(cats.Select(c => new KeyValuePair<string, string>(c.Name, c.Label)));
            bool searching = search.Text.Trim().Length > 0;
            foreach (var kv in all)
            {
                bool on = kv.Key == tab && !searching;
                var bg = new SolidColorBrush(on ? Color.FromArgb(0xEE, 255, 255, 255) : Color.FromArgb(0x10, 255, 255, 255));
                var chip = UI.Capsule(17); chip.Padding = new Thickness(16, 7, 16, 8); chip.Margin = new Thickness(0, 0, 8, 8); chip.Cursor = Cursors.Hand; chip.Background = bg;
                chip.Child = UI.T(kv.Value, 13, on ? UI.OnLight : UI.Text, UI.Font, on ? FontWeights.SemiBold : FontWeights.Normal);
                if (!on)
                {
                    chip.MouseEnter += (s, e) => bg.BeginAnimation(SolidColorBrush.ColorProperty, UI.CA(Color.FromArgb(0x26, 255, 255, 255), 120));
                    chip.MouseLeave += (s, e) => bg.BeginAnimation(SolidColorBrush.ColorProperty, UI.CA(Color.FromArgb(0x10, 255, 255, 255), 180));
                }
                string key = kv.Key;
                chip.MouseLeftButtonUp += (s, e) => SetTab(key);
                chips.Children.Add(chip);
            }
        }

        void SetTab(string key)
        {
            tab = key; Store.LastTab = key;
            if (search.Text.Length > 0) search.Text = ""; // triggers Render
            else { RenderChips(); Render(true); }
        }

        void RenderRecent()
        {
            recentRow.Children.Clear();
            var rec = Store.Recent();
            recentBox.Visibility = search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; recentHint.Visibility = rec.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var p in rec)
            {
                var it = new AppItem { Path = p, Name = Store.Clean(p) };
                var bg = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
                var b = new Border { Width = 78, Height = 74, CornerRadius = new CornerRadius(12), Background = bg, Cursor = Cursors.Hand, ToolTip = it.Name, Margin = new Thickness(0, 0, 2, 0) };
                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var img = new Image { Width = 34, Height = 34, Margin = new Thickness(0, 0, 0, 6) }; Icons.Set(img, p);
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                sp.Children.Add(img);
                var t = UI.T(it.Name, 11, UI.Sub, UI.Font, FontWeights.Normal);
                t.TextTrimming = TextTrimming.CharacterEllipsis; t.MaxWidth = 70; t.HorizontalAlignment = HorizontalAlignment.Center;
                sp.Children.Add(t); b.Child = sp;
                b.MouseEnter += (s, e) => bg.BeginAnimation(SolidColorBrush.ColorProperty, UI.CA(Color.FromArgb(0x1C, 255, 255, 255), 120));
                b.MouseLeave += (s, e) => bg.BeginAnimation(SolidColorBrush.ColorProperty, UI.CA(Color.FromArgb(0, 255, 255, 255), 180));
                b.MouseLeftButtonUp += (s, e) => { Launch(it); };
                b.MouseRightButtonUp += (s, e) => { e.Handled = true; ItemMenu(it); };
                recentRow.Children.Add(b);
            }
        }

        static int Score(string name, string q)
        {
            string n = name.ToLowerInvariant(); q = q.ToLowerInvariant();
            if (n.StartsWith(q)) return 0;
            if (Regex.IsMatch(n, @"\b" + Regex.Escape(q))) return 1;
            if (n.Contains(q)) return 2;
            // initials / subsequence ("gta" -> Grand Theft Auto)
            int j = 0; foreach (char c in n) if (j < q.Length && c == q[j]) j++;
            return j == q.Length ? 3 : 99;
        }

        void Render(bool animate)
        {
            string q = search.Text.Trim();
            if (animate) RenderChips();
            recentBox.Visibility = q.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            IEnumerable<AppItem> items;
            if (q.Length > 0)
                items = cats.SelectMany(c => c.Items).GroupBy(i => i.Name).Select(x => x.First())
                    .Select(i => new { i, s = Score(i.Name, q) }).Where(x => x.s < 99).OrderBy(x => x.s).ThenBy(x => x.i.Name).Select(x => x.i);
            else if (tab == "*") items = cats.SelectMany(c => c.Items).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase);
            else { var cur = cats.FirstOrDefault(c => c.Name == tab); items = cur == null ? Enumerable.Empty<AppItem>() : cur.Items; }

            grid.Children.Clear(); tiles.Clear();
            foreach (var it in items) { var t = Tile(it); tiles.Add(t); grid.Children.Add(t); }
            if (tiles.Count == 0)
            {
                var none = UI.T(q.Length > 0 ? "No apps match \"" + q + "\"" : "Nothing here yet", 14, UI.Faint, UI.Font, FontWeights.Normal);
                none.Margin = new Thickness(8, 20, 0, 0); grid.Children.Add(none);
            }
            Select(q.Length > 0 && tiles.Count > 0 ? 0 : -1);
            sv.ScrollToTop();
            if (animate)
            {
                var tt = new TranslateTransform(0, 8); grid.RenderTransform = tt;
                tt.BeginAnimation(TranslateTransform.YProperty, UI.A(0, 220));
                grid.Opacity = 0; grid.BeginAnimation(UIElement.OpacityProperty, UI.A(1, 180));
            }
        }

        Border Tile(AppItem it)
        {
            var bg = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
            var b = new Border { Width = 92, Height = 108, CornerRadius = new CornerRadius(16), Background = bg, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Margin = new Thickness(2), Cursor = Cursors.Hand, Tag = it, ToolTip = it.Name };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var st = new ScaleTransform(1, 1);
            var img = new Image { Width = 46, Height = 46, Margin = new Thickness(0, 0, 0, 9), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = st }; Icons.Set(img, it.Path);
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            sp.Children.Add(img);
            var t = new TextBlock { Text = it.Name, Foreground = UI.Text, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 32, Width = 84, HorizontalAlignment = HorizontalAlignment.Center, LineHeight = 15.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
            sp.Children.Add(t); b.Child = sp;
            b.MouseEnter += (s, e) =>
            {
                // instant hover states: in software rendering every animation frame repaints the whole launcher
                bg.BeginAnimation(SolidColorBrush.ColorProperty, null); bg.Color = Color.FromArgb(0x1A, 255, 255, 255);
                b.BorderBrush = UI.SoftEdge;
                st.ScaleX = st.ScaleY = 1.08;
            };
            b.MouseLeave += (s, e) =>
            {
                if (tiles.IndexOf(b) != sel) { bg.BeginAnimation(SolidColorBrush.ColorProperty, null); bg.Color = Color.FromArgb(0, 255, 255, 255); b.BorderBrush = Brushes.Transparent; }
                st.ScaleX = st.ScaleY = 1;
            };
            b.MouseLeftButtonUp += (s, e) => Launch(it);
            b.MouseRightButtonUp += (s, e) => { e.Handled = true; ItemMenu(it); };
            return b;
        }

        void ItemMenu(AppItem it)
        {
            int r = Menus.Shell(H, it.Path, new[] { "Pin to dock", "Move to category..." });
            if (r == 1 && PinToDock != null) PinToDock(it.Path);
            if (r == 2)
            {
                int c = Menus.Plain(H, Store.Categories);
                if (c > 0 && Store.MoveTo(it.Path, Store.Categories[c - 1])) Reload();
            }
            if (IsOpen) { Native.ForceForeground(H); Win.Activate(); search.Focus(); }
        }

        void Select(int i)
        {
            if (sel >= 0 && sel < tiles.Count)
            {
                tiles[sel].BorderBrush = Brushes.Transparent;
                { var sb0 = (SolidColorBrush)tiles[sel].Background; sb0.BeginAnimation(SolidColorBrush.ColorProperty, null); sb0.Color = Color.FromArgb(0, 255, 255, 255); }
            }
            sel = i;
            if (sel >= 0 && sel < tiles.Count)
            {
                tiles[sel].BorderBrush = UI.SoftEdge;
                { var sb1 = (SolidColorBrush)tiles[sel].Background; sb1.BeginAnimation(SolidColorBrush.ColorProperty, null); sb1.Color = Color.FromArgb(0x22, 255, 255, 255); }
                tiles[sel].BringIntoView();
            }
        }

        void OnKey(object s, KeyEventArgs e)
        {
            int cols = Math.Max(1, (int)((grid.ActualWidth) / 96));
            switch (e.Key)
            {
                case Key.Escape: Close(true); e.Handled = true; break;
                case Key.Enter:
                    if (sel >= 0 && sel < tiles.Count) Launch((AppItem)tiles[sel].Tag);
                    else if (tiles.Count > 0) Launch((AppItem)tiles[0].Tag);
                    e.Handled = true; break;
                case Key.Down: Select(sel < 0 ? 0 : Math.Min(tiles.Count - 1, sel + cols)); e.Handled = true; break;
                case Key.Up: if (sel >= 0) Select(Math.Max(0, sel - cols)); e.Handled = true; break;
                case Key.Right: if (search.Text.Length == 0 || sel >= 0) { Select(Math.Min(tiles.Count - 1, sel + 1)); e.Handled = true; } break;
                case Key.Left: if (sel > 0) { Select(sel - 1); e.Handled = true; } break;
                case Key.Tab:
                    var keys = new List<string> { "*" }; keys.AddRange(cats.Select(c => c.Name));
                    int i = keys.IndexOf(tab); i = (i + ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1) + keys.Count) % keys.Count;
                    SetTab(keys[i]); e.Handled = true; break;
            }
        }

        void Launch(AppItem it)
        {
            Store.Launch(it.Path);
            Close(false);
            RenderRecent();
        }

        public void Toggle() { if (IsOpen) Close(true); else Open(false); }

        int Px(double dip) { return (int)Math.Round(dip * UI.Scale(Win)); }
        int OpenX { get { return Px(Gap); } }
        int TopY { get { return Px(Gap); } }
        int ClosedX { get { return -Px(W) - 30; } }
        // fully outside every monitor (in case a screen sits left of the main one)
        int ParkX { get { return Math.Min(ClosedX, Px(SystemParameters.VirtualScreenLeft) - Px(W) - 200); } }

        public void Open(bool hover)
        {
            if (IsOpen) return;
            IsOpen = true; ByHover = hover;
            Store.Maintain(false); // catch apps deleted/installed without a Start Menu change
            prevFg = Native.GetForegroundWindow();
            if (!mover.Running) mover.Jump(ClosedX, TopY);
            mover.To(OpenX, TopY, 380, WinMover.OutExpo, null);
            Native.ForceForeground(H); Win.Activate(); search.Focus(); Keyboard.Focus(search);
            if (search.Text.Length > 0) search.Text = "";
        }

        public void Close(bool restoreFocus)
        {
            if (!IsOpen) return;
            IsOpen = false;
            Select(-1);
            mover.To(ClosedX, TopY, 230, WinMover.InCubic, () => { if (!IsOpen) mover.Jump(ParkX, TopY); });
            if (restoreFocus && prevFg != IntPtr.Zero) Native.SetForegroundWindow(prevFg);
        }

        public double RightEdgePx { get { Native.RECT r; Native.GetWindowRect(H, out r); return r.Right; } }
    }

    // ───────────────────────────── Dock ─────────────────────────────
    class DockBar
    {
        public readonly Window Win;
        public IntPtr H;
        WinMover mover;
        readonly StackPanel row;
        readonly Border pill;
        readonly Popup tip; readonly TextBlock tipText;
        List<AppItem> items = new List<AppItem>();
        readonly List<KeyValuePair<AppItem, FrameworkElement>> dots = new List<KeyValuePair<AppItem, FrameworkElement>>();
        bool shown;
        public Action OpenLauncher, Exit;
        const double Margin = 12;

        public DockBar()
        {
            Win = UI.GlassWindow("DeskShelf Dock");
            Win.Topmost = true; Win.SizeToContent = SizeToContent.WidthAndHeight; Win.AllowDrop = true; Win.ShowActivated = false;
            Win.Left = -2000; Win.Top = -2000;

            Grid inner;
            pill = UI.Shell(26, out inner); pill.MinWidth = 140;
            row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 13, 12, 7), HorizontalAlignment = HorizontalAlignment.Center };
            inner.Children.Add(row);
            pill.Child = inner;
            Win.Content = pill;

            tipText = UI.T("", 12, UI.Text, UI.Font, FontWeights.SemiBold);
            var tipB = new Border { Background = UI.B(0xEE, 0x1E, 0x21, 0x2A), BorderBrush = UI.SoftEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 5, 12, 6), Child = tipText };
            tip = new Popup { AllowsTransparency = true, Placement = PlacementMode.Top, Child = tipB, VerticalOffset = -10, IsHitTestVisible = false, PopupAnimation = PopupAnimation.Fade };

            Win.SizeChanged += (s, e) => { Reshape(); Place(false); };
            Win.DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
            Win.Drop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null) return;
                foreach (var f in files) { try { Store.AddToDock(f); } catch (Exception ex) { MessageBox.Show(ex.Message, "DeskShelf"); } }
                Reload();
            };
            pill.MouseRightButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                var menu = new List<string> { "Open launcher", "Open dock folder", "Open launcher folder", "-" };
                for (int i = 0; i < 3; i++) menu.Add((i == pos ? "✓  " : "     ") + "Position: " + PosNames[i]);
                menu.Add("-"); menu.Add("Exit DeskShelf");
                int r = Menus.Plain(H, menu.ToArray());
                if (r == 1) OpenLauncher(); else if (r == 2) Store.Launch(Store.DockDir); else if (r == 3) Store.Launch(Store.Root);
                else if (r >= 5 && r <= 7)
                {
                    pos = r - 5;
                    try { File.WriteAllText(PosFile, pos.ToString()); } catch { }
                    Place(true);
                }
                else if (r == 9) Exit();
            };
        }

        public void Init()
        {
            Win.Show();
            H = new WindowInteropHelper(Win).Handle;
            Native.ToolWindow(H, true); // never takes focus: clicks know which window you were using
            Glass.Blur(H);
            mover = new WinMover(H);
            Reload();
        }

        void Reshape()
        {
            if (H == IntPtr.Zero) return;
            double s = UI.Scale(Win);
            Glass.Shape(H, (int)Math.Round(Win.ActualWidth * s), (int)Math.Round(Win.ActualHeight * s), (int)Math.Round(26 * s), false);
        }

        int TargetX { get { double s = UI.Scale(Win); return (int)Math.Round((SystemParameters.PrimaryScreenWidth - Win.ActualWidth) / 2 * s); } }
        // Position: 0 = Low (old, screen bottom), 1 = Touching (bottom edge meets the taskbar top), 2 = Raised (gap above taskbar).
        // Stored in _app\dock-pos.txt; missing file = Touching.
        static readonly string PosFile = System.IO.Path.Combine(Store.Root, "_app", "dock-pos.txt");
        static readonly string[] PosNames = { "Low (old)", "Touching taskbar", "Raised" };
        int pos = LoadPos();
        static int LoadPos() { try { int v = int.Parse(File.ReadAllText(PosFile).Trim()); return v >= 0 && v <= 2 ? v : 1; } catch { return 1; } }
        static int TaskbarPx()
        {
            Native.RECT r; var tb = Native.FindWindow("Shell_TrayWnd", null);
            if (tb == IntPtr.Zero || !Native.GetWindowRect(tb, out r)) return 40;
            int h = r.Bottom - r.Top; return h > 0 && h < 200 ? h : 40;
        }
        int ShownY { get { double s = UI.Scale(Win); return (int)Math.Round((SystemParameters.PrimaryScreenHeight - Win.ActualHeight - (pos == 1 ? 0 : Margin)) * s) - (pos > 0 || lifted ? TaskbarPx() : 0); } }
        // Low position shares its space with the auto-hide taskbar: when that slides in, the dock moves above it and stays there until it hides.
        bool lifted;
        static bool TaskbarUp(int screenB)
        {
            Native.RECT r; var tb = Native.FindWindow("Shell_TrayWnd", null);
            return tb != IntPtr.Zero && Native.IsWindowVisible(tb) && Native.GetWindowRect(tb, out r) && r.Top < screenB - 8 && r.Top > screenB / 2;
        }
        int HiddenY { get { double s = UI.Scale(Win); return (int)Math.Round((SystemParameters.PrimaryScreenHeight + 4) * s); } }

        void Place(bool animate)
        {
            if (mover == null) return;
            int y = shown ? ShownY : HiddenY;
            if (animate) mover.To(TargetX, y, shown ? 320 : 240, shown ? (Func<double, double>)WinMover.OutQuint : WinMover.InCubic, null);
            else if (!mover.Running) mover.Jump(TargetX, y);
        }

        public void Reload()
        {
            try { items = Store.DockItems(); } catch { items = new List<AppItem>(); }
            row.Children.Clear(); dots.Clear();
            if (items.Count == 0) row.Children.Add(new TextBlock { Text = "Drag apps here", Foreground = UI.Faint, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 6) });
            foreach (var it in items) row.Children.Add(Icon(it));
            UpdateRunning();
        }


        void Hover(FrameworkElement g, ScaleTransform st, string name)
        {
            g.MouseEnter += (s, e) =>
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, UI.A(1.16, 160)); st.BeginAnimation(ScaleTransform.ScaleYProperty, UI.A(1.16, 160));
                if (!dragging) { tipText.Text = name; tip.PlacementTarget = g; tip.IsOpen = true; }
            };
            g.MouseLeave += (s, e) =>
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, UI.A(1, 220)); st.BeginAnimation(ScaleTransform.ScaleYProperty, UI.A(1, 220));
                tip.IsOpen = false;
            };
        }

        // drag-to-reorder state
        bool dragging, pressed; Point pressAt; FrameworkElement dragEl; AppItem dragIt;

        FrameworkElement Icon(AppItem it)
        {
            var g = new StackPanel { Margin = new Thickness(5, 0, 5, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var st = new ScaleTransform(1, 1); var lift = new TranslateTransform();
            var tg = new TransformGroup(); tg.Children.Add(st); tg.Children.Add(lift);
            var img = new Image { Width = 46, Height = 46, RenderTransformOrigin = new Point(0.5, 1), RenderTransform = tg }; Icons.Set(img, it.Path);
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var dot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 4, Margin = new Thickness(0, 5, 0, 0) };
            g.Children.Add(img); g.Children.Add(dot);
            dots.Add(new KeyValuePair<AppItem, FrameworkElement>(it, dot));
            Hover(g, st, it.Name);

            g.MouseLeftButtonDown += (s, e) => { pressed = true; dragging = false; pressAt = e.GetPosition(Win); dragEl = g; dragIt = it; g.CaptureMouse(); e.Handled = true; };
            g.MouseMove += (s, e) =>
            {
                if (!pressed || dragEl != g) return;
                var p = e.GetPosition(Win);
                if (!dragging && (Math.Abs(p.X - pressAt.X) > 6 || Math.Abs(p.Y - pressAt.Y) > 6)) { dragging = true; tip.IsOpen = false; g.Opacity = 0.55; }
                if (!dragging) return;
                bool outside = p.Y < -50;
                g.Opacity = outside ? 0.2 : 0.55;
                if (outside) return;
                int cur = row.Children.IndexOf(g), target = cur;
                for (int i = 0; i < row.Children.Count; i++)
                {
                    var c = (FrameworkElement)row.Children[i];
                    var pos = c.TranslatePoint(new Point(c.ActualWidth / 2, 0), Win);
                    if (p.X < pos.X) { target = i; break; }
                    target = i;
                }
                if (target != cur) { row.Children.RemoveAt(cur); row.Children.Insert(target, g); }
            };
            g.MouseLeftButtonUp += (s, e) =>
            {
                if (!pressed || dragEl != g) return;
                pressed = false; g.ReleaseMouseCapture(); g.Opacity = 1;
                if (!dragging)
                {
                    if (Native.SwitchTo(it.Exe)) Dismiss();
                    else
                    {
                        Bounce(lift); Store.Launch(it.Path);
                        var bye = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) }; // let the bounce finish
                        bye.Tick += (a, b) => { bye.Stop(); Dismiss(); }; bye.Start();
                    }
                    return;
                }
                dragging = false;
                if (e.GetPosition(Win).Y < -50) { try { File.Delete(it.Path); } catch { } items.Remove(it); Store.SaveDockOrder(items); Reload(); return; }
                var newOrder = new List<AppItem>();
                foreach (var c in row.Children.OfType<FrameworkElement>()) { var kv = dots.FirstOrDefault(d => d.Value.Parent == c); if (kv.Key != null) newOrder.Add(kv.Key); }
                items = newOrder; Store.SaveDockOrder(items);
            };
            g.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true; tip.IsOpen = false;
                // open windows first (text only), then our items
                var wins = Native.AppWindows(it.Exe);
                var menu = wins.Select(w =>
                {
                    string n = Native.Title(w); if (n.Length > 60) n = n.Substring(0, 57) + "...";
                    return n.Replace("&", "&&") + (Native.IsIconic(w) ? "  (minimized)" : "");
                }).ToList();
                if (menu.Count > 0) menu.Add("-");
                int k = menu.Count; menu.Add("New window"); menu.Add("Remove from dock");
                int r = Menus.Shell(H, it.Path, menu.ToArray());
                if (r >= 1 && r <= wins.Count) { Native.FocusWindow(wins[r - 1]); Dismiss(); }
                else if (r == k + 1) { Bounce(lift); Store.Launch(it.Path); }
                else if (r == k + 2) { try { File.Delete(it.Path); } catch { } items.Remove(it); Store.SaveDockOrder(items); Reload(); }
            };
            return g;
        }

        static void Bounce(TranslateTransform t)
        {
            var k = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(700) };
            k.KeyFrames.Add(new EasingDoubleKeyFrame(-14, KeyTime.FromPercent(0.22), new CubicEase { EasingMode = EasingMode.EaseOut }));
            k.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.5), new CubicEase { EasingMode = EasingMode.EaseIn }));
            k.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromPercent(0.7), new CubicEase { EasingMode = EasingMode.EaseOut }));
            k.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseIn }));
            t.BeginAnimation(TranslateTransform.YProperty, k);
        }

        // One dot per open window (3 dots and a + from four up), a short bar for the window in front,
        // one faint dot for an app that runs without a window. Only runs while the dock is showing.
        public void UpdateRunning()
        {
            if (!shown || dots.Count == 0) return;
            var names = Native.RunningExeNames(); var all = Native.AllWindows(); IntPtr fg = Native.GetForegroundWindow();
            foreach (var kv in dots)
            {
                string exe = kv.Key.Exe;
                var wins = Native.AppWindows(exe, all).OrderBy(h => h.ToInt64()).ToList(); // fixed order, so dots do not swap places
                bool idle = wins.Count == 0 && exe != null && names.Contains(exe) && !exe.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                int active = wins.IndexOf(fg); if (active > 2) active = 2;
                string state = wins.Count + "/" + active + "/" + idle;
                var p = (StackPanel)kv.Value;
                if ((p.Tag as string) == state) continue;
                p.Tag = state; p.Children.Clear();
                for (int i = 0; i < (idle ? 1 : Math.Min(3, wins.Count)); i++)
                    p.Children.Add(new Border { Width = i == active ? 12 : 4, Height = 4, CornerRadius = new CornerRadius(2), Background = UI.Text, Opacity = idle ? 0.35 : 0.9, Margin = new Thickness(1.5, 0, 1.5, 0) });
                if (wins.Count > 3)
                    p.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M2.5,0 L2.5,5 M0,2.5 L5,2.5"), Stroke = UI.Text, StrokeThickness = 1.3, Width = 5, Height = 5, Margin = new Thickness(1.5, -0.5, 0, -0.5) });
            }
        }

        // When the dock shows:
        //   Desktop in front : always up (user's choice, 2026-12-26).
        //   An app in front  : a thin handle shows at the bottom centre; resting the mouse on it for ~0.25 s brings the dock up.
        //                      No clicks or drags, so nothing reaches the app. Dragging a file from Explorer onto the handle works too.
        //   Fullscreen       : only the shortcut (Ctrl+Alt+D) opens it. The shortcut works everywhere.
        // Over an app it leaves shortly after the mouse leaves it.
        int grace, handleTicks, deskTick; bool dismissed, forced, desk;
        const int GraceTicks = 10; // x 60 ms
        // Called after a dock click opened something: go away without waiting for the mouse to move off.
        void Dismiss() { dismissed = true; forced = false; grace = 0; }
        public void Toggle() { if (shown) Dismiss(); else { forced = true; grace = 60; } }

        // Handle: a click-through line, so it never blocks the app under it.
        const double HandleW = 150, HandleH = 14; // the area that reacts to the mouse
        Window hw; public IntPtr HandleH_; Border line; bool handleOn = true;
        public Window MakeHandle()
        {
            hw = UI.GlassWindow("DeskShelf Handle"); hw.Topmost = true; hw.ShowActivated = false; hw.IsHitTestVisible = false; hw.Width = HandleW; hw.Height = HandleH;
            hw.Left = (SystemParameters.PrimaryScreenWidth - HandleW) / 2; hw.Top = SystemParameters.PrimaryScreenHeight - HandleH;
            line = new Border { Width = 120, Height = 5, CornerRadius = new CornerRadius(2.5), Background = UI.B(255, 255, 255, 255), BorderBrush = UI.B(0x90, 0, 0, 0), BorderThickness = new Thickness(0.8), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4), Opacity = 0.5 };
            hw.Content = line; hw.Show();
            HandleH_ = new WindowInteropHelper(hw).Handle; Native.ToolWindow(HandleH_, true);
            Native.SetWindowLong(HandleH_, -20, Native.GetWindowLong(HandleH_, -20) | 0x20); // WS_EX_TRANSPARENT
            return hw;
        }
        void ShowHandle(bool on)
        {
            if (on == handleOn) return;
            handleOn = on; hw.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            if (on) Native.SetWindowPos(HandleH_, (IntPtr)(-1), 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        public void Tick(Native.POINT p, bool fullscreen, HashSet<IntPtr> own)
        {
            if (H == IntPtr.Zero) return;
            double s = UI.Scale(Win);
            int screenB = (int)(SystemParameters.PrimaryScreenHeight * s), left = TargetX, right = left + (int)(Win.ActualWidth * s), top = ShownY, mid = (left + right) / 2;
            bool atBottom = p.X >= left - 150 && p.X <= right + 150 && p.Y >= screenB - 2 && p.Y <= screenB;
            bool over = p.X >= left && p.X <= right && p.Y >= top - 10 && p.Y <= screenB;
            bool onHandle = Math.Abs(p.X - mid) <= HandleW / 2 * s && p.Y >= screenB - HandleH * s && p.Y <= screenB;
            if (atBottom || over || ++deskTick % 4 == 0) desk = Native.OnDesktop(own, new Native.RECT { Left = left, Right = right, Top = top, Bottom = screenB });

            bool want;
            if (shown)
            {
                if (over) { grace = GraceTicks; forced = false; } else if (desk) grace = Math.Max(grace, 3); else if (grace > 0) grace--;
                want = desk || Menus.Open || dragging || (!dismissed && grace > 0 && (forced || !fullscreen || over));
            }
            else
            {
                if (!over && !onHandle && !atBottom) dismissed = false; // after a dock click the mouse must leave first
                bool down = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                bool ok = !fullscreen && !dismissed;
                bool canHover = !down || Native.ClassOf(Native.GetForegroundWindow()) == "CabinetWClass";
                handleTicks = ok && !desk && onHandle && canHover ? handleTicks + 1 : 0;
                line.Opacity = handleTicks > 0 ? 1 : 0.5;
                want = desk || forced || handleTicks >= 4;
                if (want) { dismissed = false; if (!forced) grace = GraceTicks; }
            }
            ShowHandle(!want && !fullscreen && !desk);
            if (want && !lifted && TaskbarUp(screenB)) { lifted = true; if (shown) Place(true); }
            else if (shown && lifted && desk && !over && !atBottom && !TaskbarUp(screenB)) { lifted = false; Place(true); } // taskbar gone: settle back down
            if (want == shown) return;
            shown = want; handleTicks = 0; tip.IsOpen = false; if (!shown) { lifted = false; forced = false; }
            Place(true);
            if (shown) { Native.SetWindowPos(H, (IntPtr)(-1), 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); UpdateRunning(); }
        }
    }

    class StatsWidget
    {
        public readonly Window Win;
        public IntPtr H;
        readonly Sensors sens = new Sensors();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        Row cpu, gpu, ram;
        readonly TextBlock hint;
        const double W = 320;

        class Row
        {
            public TextBlock Value, Temp, Sub; public Border Pill, Fill; public SolidColorBrush PillBg; public Brush TempFg;
            public double Last = -1;
        }

        public StatsWidget()
        {
            Win = UI.GlassWindow("DeskShelf Stats");
            Win.Width = W; Win.SizeToContent = SizeToContent.Height; Win.ShowActivated = false; Win.Left = -2000; Win.Top = -2000;
            Grid outer;
            var card = UI.Shell(22, out outer);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var live = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            live.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = UI.B(0xFF, 0x7C, 0xE3, 0xB1), Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            live.Children.Add(UI.T("LIVE", 10, UI.Faint, UI.Font, FontWeights.SemiBold));
            DockPanel.SetDock(live, System.Windows.Controls.Dock.Right);
            head.Children.Add(live);
            head.Children.Add(UI.T("SYSTEM", 11, UI.Faint, UI.Font, FontWeights.SemiBold));
            sp.Children.Add(head);
            cpu = AddRow(sp, "CPU", sens.CpuName, true);
            gpu = AddRow(sp, "GPU", sens.GpuName, true);
            ram = AddRow(sp, "RAM", "", false);
            hint = UI.T("", 11, UI.Faint, UI.Font, FontWeights.Normal);
            hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(0, 4, 0, 0); hint.Visibility = Visibility.Collapsed;
            sp.Children.Add(hint);
            outer.Children.Add(sp);
            Win.Content = card;
            timer.Tick += (s, e) => Update();
            Win.SizeChanged += (s, e) => Reshape();
        }

        Row AddRow(Panel host, string label, string sub, bool hasTemp)
        {
            var r = new Row();
            var g = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(UI.T(label, 13, UI.Text, UI.Font, FontWeights.SemiBold));
            r.Sub = UI.T(sub, 11, UI.Faint, UI.Font, FontWeights.Normal); r.Sub.TextTrimming = TextTrimming.CharacterEllipsis;
            left.Children.Add(r.Sub);
            g.Children.Add(left);
            r.Value = UI.T("—", 24, UI.Text, UI.NumLight, FontWeights.Normal);
            r.Value.VerticalAlignment = VerticalAlignment.Center; r.Value.Margin = new Thickness(0, 0, hasTemp ? 12 : 0, 0);
            Grid.SetColumn(r.Value, 1); g.Children.Add(r.Value);
            if (hasTemp)
            {
                r.PillBg = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255));
                r.Pill = new Border { CornerRadius = new CornerRadius(10), Background = r.PillBg, Padding = new Thickness(9, 3, 9, 4), VerticalAlignment = VerticalAlignment.Center, MinWidth = 54 };
                r.Temp = UI.T("—", 13, UI.Text, UI.Num, FontWeights.SemiBold); r.Temp.HorizontalAlignment = HorizontalAlignment.Center;
                r.Pill.Child = r.Temp;
                Grid.SetColumn(r.Pill, 2); g.Children.Add(r.Pill);
            }
            host.Children.Add(g);
            var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = UI.Chip, Margin = new Thickness(0, 9, 0, 6) };
            r.Fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = UI.Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            track.Child = r.Fill;
            host.Children.Add(track);
            return r;
        }

        public void Init()
        {
            Win.Show();
            H = new WindowInteropHelper(Win).Handle;
            Native.ToolWindow(H, true);
            Glass.Blur(H);
            Native.PinToDesktop(H);
            Place();
            Update();
            timer.Start();
        }

        void Reshape()
        {
            if (H == IntPtr.Zero) return;
            double s = UI.Scale(Win);
            Glass.Shape(H, (int)Math.Round(Win.ActualWidth * s), (int)Math.Round(Win.ActualHeight * s), (int)Math.Round(22 * s), false);
            Place();
        }

        void Place()
        {
            double s = UI.Scale(Win);
            Native.SetWindowPos(H, (IntPtr)1, (int)((SystemParameters.PrimaryScreenWidth - W - 28) * s), (int)(28 * s), 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        // called from the main poll: re-surface after the desktop window was raised over us
        public void KeepVisible() { if (H != IntPtr.Zero && Native.DesktopAbove(H)) Native.SetWindowPos(H, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); }

        public void Pause(bool p) { if (p && timer.IsEnabled) timer.Stop(); else if (!p && !timer.IsEnabled) { Update(); timer.Start(); } }

        void Update()
        {
            sens.Update();
            Set(cpu, sens.CpuLoad, Math.Round(sens.CpuLoad) + "%", sens.CpuTemp);
            Set(gpu, sens.GpuLoad, double.IsNaN(sens.GpuLoad) ? "—" : sens.GpuLoad + "%", sens.GpuTemp);
            Set(ram, sens.RamUsed / Math.Max(1, sens.RamTotal) * 100, sens.RamUsed.ToString("0.0") + " / " + sens.RamTotal.ToString("0.0") + " GB", double.NaN);
            ram.Sub.Text = Math.Round(sens.RamUsed / Math.Max(1, sens.RamTotal) * 100) + "% in use";
            bool noCt = double.IsNaN(sens.CpuTemp);
            hint.Text = noCt ? "CPU temperature helper is not running (task \"DeskShelf Sensors\")." : "";
            hint.Visibility = noCt ? Visibility.Visible : Visibility.Collapsed;
        }

        void Set(Row r, double pct, string text, double temp)
        {
            if (r.Value.Text != text) r.Value.Text = text;
            if (!double.IsNaN(pct) && Math.Abs(pct - r.Last) >= 1)
            {
                r.Last = pct;
                double trackW = W - 44;
                r.Fill.BeginAnimation(FrameworkElement.WidthProperty, UI.A(Math.Max(0, Math.Min(1, pct / 100)) * trackW, 600));
            }
            if (r.Temp != null)
            {
                string tt = double.IsNaN(temp) ? "—" : Math.Round(temp) + "°";
                if (r.Temp.Text != tt)
                {
                    r.Temp.Text = tt;
                    Color c = double.IsNaN(temp) ? Color.FromRgb(255, 255, 255) : temp < 60 ? Color.FromRgb(124, 227, 177) : temp < 80 ? Color.FromRgb(255, 196, 107) : Color.FromRgb(255, 107, 107);
                    r.Temp.Foreground = new SolidColorBrush(c);
                    r.PillBg.BeginAnimation(SolidColorBrush.ColorProperty, UI.CA(Color.FromArgb(0x2E, c.R, c.G, c.B), 400));
                }
            }
        }
    }

    // ───────────────────────────── Clock ─────────────────────────────
    // Desktop clock/date. Settings live in _app\clock.txt (key=value) and are edited in ClockSettings (right-click the clock, or the tray menu).
    class ClockCfg
    {
        public static readonly string[] Styles = { "Classic", "Big Time", "Minimal", "Stacked", "Split", "Glass Card", "In Words", "Analog" };
        public static readonly string[] Fonts = { "Bahnschrift", "Segoe UI", "Century Gothic", "Georgia", "Consolas", "Impact" };
        public static readonly string[] Dates = { "26 December 2026", "December 26, 2026", "Sat, 26 Dec", "26/12/2026" };
        static readonly string[] dateFmt = { "d MMMM yyyy", "MMMM d, yyyy", "ddd, d MMM", "dd/MM/yyyy" };
        public static readonly string[] Colors = { "Wallpaper", "White", "Ice", "Mint", "Gold", "Orange", "Lavender" };
        static readonly Color[] rgb = { Color.FromRgb(120, 190, 255), Color.FromRgb(255, 255, 255), Color.FromRgb(150, 215, 255), Color.FromRgb(140, 235, 195), Color.FromRgb(255, 214, 130), Color.FromRgb(255, 170, 105), Color.FromRgb(190, 180, 255) };
        static readonly string file = System.IO.Path.Combine(Store.Root, "_app", "clock.txt");

        public string Style = "Classic", Font = "Bahnschrift", Accent = "Wallpaper";
        public int DateFormat; public double Scale = 1, Opacity = 1, X = 0.5, Y = 129; // X: centre as a share of the screen width, Y: top edge in DIPs
        public bool Visible = true, H24, Seconds, ShowDate = true, Shadow = true, Locked;

        public static ClockCfg Load()
        {
            var c = new ClockCfg();
            try
            {
                if (!File.Exists(file)) return c;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                foreach (var l in File.ReadAllLines(file))
                {
                    int i = l.IndexOf('='); if (i < 1) continue;
                    var f = typeof(ClockCfg).GetField(l.Substring(0, i)); if (f == null || f.IsStatic) continue;
                    try { f.SetValue(c, Convert.ChangeType(l.Substring(i + 1), f.FieldType, inv)); } catch { }
                }
            }
            catch { }
            if (!Styles.Contains(c.Style)) c.Style = Styles[0];
            if (c.DateFormat < 0 || c.DateFormat >= dateFmt.Length) c.DateFormat = 0;
            c.Scale = Math.Max(0.4, Math.Min(2.5, c.Scale)); c.Opacity = Math.Max(0.2, Math.Min(1, c.Opacity));
            return c;
        }
        public void Save()
        {
            try { File.WriteAllLines(file, typeof(ClockCfg).GetFields().Where(f => !f.IsStatic).Select(f => f.Name + "=" + Convert.ToString(f.GetValue(this), System.Globalization.CultureInfo.InvariantCulture)).ToArray()); } catch { }
        }
        public ClockCfg Copy() { return (ClockCfg)MemberwiseClone(); }
        public Brush AccentBrush { get { return Swatch(Accent); } }
        public static Brush Swatch(string name) { int i = Array.IndexOf(Colors, name); return i <= 0 ? (Brush)UI.Accent : UI.B(255, rgb[i].R, rgb[i].G, rgb[i].B); }

        static readonly System.Globalization.CultureInfo en = System.Globalization.CultureInfo.InvariantCulture;
        public string Hour(DateTime t) { return t.ToString(H24 ? "HH" : "%h", en); }
        public string Time(DateTime t) { return Hour(t) + ":" + t.ToString(Seconds ? "mm:ss" : "mm", en); }
        public string AmPm(DateTime t) { return H24 ? "" : t.ToString("tt", en); }
        public string Date(DateTime t) { return t.ToString(dateFmt[DateFormat], en); }
        public string Day(DateTime t) { return t.ToString("dddd", en); }
    }

    static class ClockFaces
    {
        // WPF has no letter spacing: one TextBlock per character
        static FrameworkElement Sp(string s, double size, Brush b, string font, FontWeight w, double gap)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (char c in s) { var t = Tx(c == ' ' ? "\u00A0" : c.ToString(), size, b, font, w); t.Margin = new Thickness(gap / 2, 0, gap / 2, 0); p.Children.Add(t); }
            return p;
        }
        static TextBlock Tx(string s, double size, Brush b, string font, FontWeight w)
        {
            if (font == "Bahnschrift" && w == FontWeights.Light) { font = "Bahnschrift Light"; w = FontWeights.Normal; }
            else if (font == "Bahnschrift" && w == FontWeights.SemiBold) { font = "Bahnschrift SemiBold"; w = FontWeights.Normal; }
            else if (font == "Segoe UI" && w == FontWeights.Light) { font = "Segoe UI Light"; w = FontWeights.Normal; }
            return new TextBlock { Text = s, FontSize = size, Foreground = b, FontFamily = new FontFamily(font), FontWeight = w, HorizontalAlignment = HorizontalAlignment.Center };
        }
        static T M<T>(T e, double l, double t, double r, double b) where T : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }
        static StackPanel Col(params FrameworkElement[] e) { var p = new StackPanel(); foreach (var x in e) if (x != null) p.Children.Add(x); return p; }
        static StackPanel Row(params FrameworkElement[] e) { var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }; foreach (var x in e) if (x != null) p.Children.Add(x); return p; }

        public static FrameworkElement Build(ClockCfg c, DateTime t)
        {
            Brush w = Brushes.White, a = c.AccentBrush; string f = c.Font;
            FontWeight L = FontWeights.Light, N = FontWeights.Normal, B = FontWeights.SemiBold;
            string ap = c.AmPm(t), time = c.Time(t); FrameworkElement r;
            switch (c.Style)
            {
                case "Big Time":
                {
                    var suffix = ap == "" ? null : M(Tx(ap, 26, a, f, N), 10, 0, 0, 20); if (suffix != null) suffix.VerticalAlignment = VerticalAlignment.Bottom;
                    r = Col(Row(Tx(time, 132, w, f, L), suffix), c.ShowDate ? M(Sp((c.Day(t) + "  ·  " + c.Date(t)).ToUpperInvariant(), 17, a, f, N, 5), 0, -4, 0, 0) : null);
                    break;
                }
                case "Minimal":
                    r = Row(Tx(time + (ap == "" ? "" : " " + ap), 34, w, f, L), c.ShowDate ? M(new Border { Width = 1.5, Background = a }, 16, 8, 16, 8) : null, c.ShowDate ? Mid(Tx(c.Day(t).Substring(0, 3) + ", " + c.Date(t).Replace(c.Day(t).Substring(0, 3) + ", ", ""), 19, w, f, N)) : null);
                    break;
                case "Stacked":
                    r = Row(Col(Tight(t.ToString(c.H24 ? "HH" : "hh", System.Globalization.CultureInfo.InvariantCulture), 118, w, f, B), Tight(t.ToString("mm"), 118, a, f, L)),
                        c.ShowDate ? Mid(M(Left(Col(Tx(c.Day(t).ToUpperInvariant(), 20, w, f, B), M(Tx(c.Date(t), 17, w, f, N), 0, 4, 0, 0), ap == "" && !c.Seconds ? null : M(Tx((c.Seconds ? t.ToString("ss") + "  " : "") + ap, 17, a, f, N), 0, 4, 0, 0))), 22, 0, 0, 0)) : null);
                    break;
                case "Split":
                    r = Row(Mid(Tx(time, 84, w, f, L)), M(new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = a }, 24, 14, 24, 14),
                        Mid(Left(Col(Tx(c.Day(t), 32, w, f, B), c.ShowDate ? M(Tx(c.Date(t), 19, w, f, N), 0, 2, 0, 0) : null, ap == "" ? null : M(Tx(ap, 15, a, f, B), 0, 4, 0, 0)))));
                    break;
                case "Glass Card":
                    r = new Border
                    {
                        CornerRadius = new CornerRadius(28), Background = UI.B(0x70, 0x12, 0x16, 0x1E), BorderBrush = UI.Edge, BorderThickness = new Thickness(1.2), Padding = new Thickness(44, 22, 44, 26),
                        Child = Col(Sp(c.Day(t).ToUpperInvariant(), 15, a, f, B, 5), Row(Tx(time, 78, w, f, L), ap == "" ? null : M(Tx(ap, 18, a, f, B), 8, 24, 0, 0)), c.ShowDate ? Tx(c.Date(t), 18, w, f, N) : null)
                    };
                    break;
                case "In Words":
                {
                    var ws = Words(t);
                    r = Left(Col(Tx("it's", 24, w, f, L), Tx(ws[0], 58, a, f, B), ws[1] == "" ? null : Tx(ws[1], 58, w, f, L), c.ShowDate ? M(Tx(c.Day(t) + ", " + c.Date(t).Replace(c.Day(t).Substring(0, 3) + ", ", ""), 18, w, f, N), 2, 8, 0, 0) : null));
                    break;
                }
                case "Analog":
                    r = Col(Dial(c, t, a), c.ShowDate ? M(Sp(c.Day(t).ToUpperInvariant(), 18, w, f, B, 5), 0, 16, 0, 0) : null, c.ShowDate ? M(Tx(c.Date(t), 16, w, f, N), 0, 4, 0, 0) : null);
                    break;
                default: // Classic: the Rainmeter skin (60/16/22 pt = 80/21.3/29.3 DIPs)
                    r = Col(Sp(c.Day(t).ToUpperInvariant(), 80, w, f, L, 57), c.ShowDate ? M(Sp(c.Date(t).ToUpperInvariant(), 21.3, w, f, N, 16), 0, 15, 0, 0) : null, M(Sp("\u2014 " + (time + " " + ap).Trim() + " \u2014", 29.3, a, f, N, 8), 0, 3, 0, 0));
                    break;
            }
            r.HorizontalAlignment = HorizontalAlignment.Center; r.Opacity = c.Opacity;
            // Display mode (used for the small UI text) drops glyphs above ~100 px and looks jagged at clock sizes
            TextOptions.SetTextFormattingMode(r, TextFormattingMode.Ideal); TextOptions.SetTextRenderingMode(r, TextRenderingMode.Grayscale);
            if (c.Shadow) r.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 1.5, Direction = 270, Color = Colors.Black, Opacity = 0.6 };
            return r;
        }
        static T Mid<T>(T e) where T : FrameworkElement { e.VerticalAlignment = VerticalAlignment.Center; return e; }
        static StackPanel Left(StackPanel p) { foreach (FrameworkElement e in p.Children) e.HorizontalAlignment = HorizontalAlignment.Left; return p; }
        static TextBlock Tight(string s, double size, Brush b, string f, FontWeight w) { var t = Tx(s, size, b, f, w); t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; t.LineHeight = size * 0.88; return t; }

        static readonly string[] num = { "twelve", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen" };
        static string[] Words(DateTime t)
        {
            string h = num[t.Hour % 12]; int m = t.Minute;
            if (m == 0) return new[] { h, "o'clock" };
            string mm = m < 10 ? "oh " + num[m] : m < 20 ? num[m] : new[] { "twenty", "thirty", "forty", "fifty" }[m / 10 - 2] + (m % 10 == 0 ? "" : " " + num[m % 10]);
            return new[] { h, mm };
        }
        static FrameworkElement Dial(ClockCfg c, DateTime t, Brush a)
        {
            var g = new Canvas { Width = 210, Height = 210, HorizontalAlignment = HorizontalAlignment.Center };
            g.Children.Add(new Ellipse { Width = 210, Height = 210, Stroke = UI.B(0x60, 255, 255, 255), StrokeThickness = 1.5, Fill = UI.B(0x38, 0x10, 0x14, 0x1C) });
            Action<double, double, double, double, Brush> hand = (deg, from, to, th, b) =>
                g.Children.Add(new Line { X1 = 105, Y1 = 105 - from, X2 = 105, Y2 = 105 - to, Stroke = b, StrokeThickness = th, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = new RotateTransform(deg, 105, 105) });
            for (int i = 0; i < 12; i++) hand(i * 30, i % 3 == 0 ? 84 : 89, 95, i % 3 == 0 ? 3 : 1.5, i % 3 == 0 ? Brushes.White : UI.Sub);
            hand((t.Hour % 12 + t.Minute / 60.0) * 30, -10, 52, 5.5, Brushes.White);
            hand((t.Minute + (c.Seconds ? t.Second / 60.0 : 0)) * 6, -10, 78, 3.5, Brushes.White);
            if (c.Seconds) hand(t.Second * 6, -16, 84, 1.6, a);
            var dot = new Ellipse { Width = 11, Height = 11, Fill = a }; Canvas.SetLeft(dot, 99.5); Canvas.SetTop(dot, 99.5); g.Children.Add(dot);
            return g;
        }
    }

    class ClockWidget
    {
        public readonly Window Win; public IntPtr H;
        public ClockCfg Cfg = ClockCfg.Load();
        public Action OpenSettings;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        readonly Border host = new Border();
        string shownKey; bool paused;

        public ClockWidget()
        {
            Win = UI.GlassWindow("DeskShelf Clock");
            Win.SizeToContent = SizeToContent.WidthAndHeight; Win.ShowActivated = false; Win.Left = -4000; Win.Top = 0;
            Win.Content = host;
            timer.Tick += (s, e) => Render(false);
            Win.SizeChanged += (s, e) => Place();
            bool drag = false; Native.POINT from = new Native.POINT(); double x0 = 0, y0 = 0;
            host.MouseLeftButtonDown += (s, e) => { if (Cfg.Locked) return; Native.GetCursorPos(out from); x0 = Cfg.X; y0 = Cfg.Y; drag = true; host.CaptureMouse(); };
            host.MouseMove += (s, e) =>
            {
                if (!drag) return;
                Native.POINT p; Native.GetCursorPos(out p); double k = UI.Scale(Win), sw = SystemParameters.PrimaryScreenWidth;
                double cx = x0 * sw + (p.X - from.X) / k;
                if (Math.Abs(cx - sw / 2) < 10) cx = sw / 2; // snaps to the centre line
                Cfg.X = Math.Max(0, Math.Min(1, cx / sw)); Cfg.Y = Math.Max(0, Math.Min(SystemParameters.PrimaryScreenHeight - 40, y0 + (p.Y - from.Y) / k));
                Place();
            };
            host.MouseLeftButtonUp += (s, e) => { if (!drag) return; drag = false; host.ReleaseMouseCapture(); Cfg.Save(); };
            host.LostMouseCapture += (s, e) => drag = false;
            host.MouseRightButtonUp += (s, e) =>
            {
                int r = Menus.Plain(H, new[] { "Customize clock...", Cfg.Locked ? "Unlock position" : "Lock position", "Hide clock" });
                if (r == 1) OpenSettings(); else if (r == 2) { Cfg.Locked = !Cfg.Locked; Changed(); } else if (r == 3) { Cfg.Visible = false; Changed(); }
            };
        }
        public void Init()
        {
            Win.Show(); H = new WindowInteropHelper(Win).Handle;
            Native.ToolWindow(H, true); Native.PinToDesktop(H);
            Changed();
        }
        // apply and store the current settings
        public void Changed()
        {
            Cfg.Save();
            Win.Visibility = Cfg.Visible ? Visibility.Visible : Visibility.Hidden;
            timer.IsEnabled = Cfg.Visible && !paused;
            if (Cfg.Visible) Render(true);
        }
        void Render(bool force)
        {
            var t = DateTime.Now; string key = t.ToString(Cfg.Seconds ? "yyyyMMddHHmmss" : "yyyyMMddHHmm");
            if (!force && key == shownKey) return;
            shownKey = key;
            // unlocked: an almost invisible background makes the whole clock easy to grab; locked: only the text reacts to the mouse
            host.Background = Cfg.Locked ? null : UI.B(1, 0, 0, 0); host.Cursor = Cfg.Locked ? null : Cursors.SizeAll;
            host.Padding = new Thickness(16 * Cfg.Scale); host.LayoutTransform = new ScaleTransform(Cfg.Scale, Cfg.Scale); host.Padding = new Thickness(16);
            host.Child = ClockFaces.Build(Cfg, t);
        }
        void Place()
        {
            if (H == IntPtr.Zero || Win.ActualWidth < 1) return;
            double k = UI.Scale(Win);
            Native.SetWindowPos(H, (IntPtr)1, (int)Math.Round((Cfg.X * SystemParameters.PrimaryScreenWidth - Win.ActualWidth / 2) * k), (int)Math.Round((Cfg.Y - 16 * Cfg.Scale) * k), 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        public void KeepVisible() { if (Cfg.Visible && H != IntPtr.Zero && Native.DesktopAbove(H)) Native.SetWindowPos(H, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); }
        public void Pause(bool p) { paused = p; if (p) timer.Stop(); else if (Cfg.Visible) { Render(false); timer.Start(); } }
    }

    // Live clock editor: every change shows on the desktop at once.
    class ClockSettings
    {
        readonly ClockWidget clock; Window win; StackPanel body;
        public ClockSettings(ClockWidget c) { clock = c; }

        public void Open()
        {
            if (win != null) { win.Activate(); return; }
            win = UI.GlassWindow("DeskShelf Clock Settings"); win.Width = 700; win.SizeToContent = SizeToContent.Height; win.WindowStartupLocation = WindowStartupLocation.CenterScreen; win.Topmost = true;
            var outer = new Border { CornerRadius = new CornerRadius(24), Background = UI.B(0xF2, 0x17, 0x1B, 0x23), BorderBrush = UI.SoftEdge, BorderThickness = new Thickness(1.2), Padding = new Thickness(26, 20, 26, 24) };
            body = new StackPanel(); outer.Child = body; win.Content = outer;
            win.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) win.Close(); };
            win.Closed += (s, e) => win = null;
            Fill(); win.Show(); win.Activate();
        }
        void Apply(Action a) { a(); clock.Changed(); Fill(); }

        void Fill()
        {
            var c = clock.Cfg; body.Children.Clear();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
            var x = Chip("Done", false, () => win.Close()); DockPanel.SetDock(x, System.Windows.Controls.Dock.Right); head.Children.Add(x);
            head.Children.Add(UI.T("Clock", 20, UI.Text, UI.Font, FontWeights.SemiBold));
            head.MouseLeftButtonDown += (s, e) => { try { win.DragMove(); } catch { } };
            body.Children.Add(head);

            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-5, 0, -5, 10) };
            foreach (var st in ClockCfg.Styles)
            {
                string name = st; var pc = c.Copy(); pc.Style = name; pc.Shadow = false; pc.Opacity = 1; pc.Seconds = false;
                bool on = c.Style == name;
                var card = new Border { Height = 104, Margin = new Thickness(5), CornerRadius = new CornerRadius(14), Background = UI.B(on ? (byte)0x2A : (byte)0x10, 255, 255, 255), BorderThickness = new Thickness(1.5), BorderBrush = on ? (Brush)UI.Accent : UI.Line, Cursor = Cursors.Hand };
                var g = new Grid();
                g.Children.Add(new Viewbox { Child = ClockFaces.Build(pc, DateTime.Now), Stretch = Stretch.Uniform, Margin = new Thickness(14, 10, 14, 28) });
                var lab = UI.T(name, 11, on ? UI.Text : UI.Sub, UI.Font, on ? FontWeights.SemiBold : FontWeights.Normal); lab.HorizontalAlignment = HorizontalAlignment.Center; lab.VerticalAlignment = VerticalAlignment.Bottom; lab.Margin = new Thickness(0, 0, 0, 8);
                g.Children.Add(lab); card.Child = g;
                card.MouseLeftButtonUp += (s, e) => Apply(() => c.Style = name);
                grid.Children.Add(card);
            }
            body.Children.Add(grid);

            var cols = Line("Colour");
            foreach (var n in ClockCfg.Colors)
            {
                string name = n; bool on = c.Accent == name;
                var sw = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 10, 6), Cursor = Cursors.Hand, ToolTip = name == "Wallpaper" ? "Follow the wallpaper" : name, Background = ClockCfg.Swatch(name), BorderThickness = new Thickness(on ? 3 : 0), BorderBrush = UI.B(255, 0x3A, 0x8D, 0xFF) };
                if (name == "Wallpaper") sw.Child = UI.T("A", 12, UI.OnLight, UI.Font, FontWeights.Bold);
                if (sw.Child != null) { ((TextBlock)sw.Child).HorizontalAlignment = HorizontalAlignment.Center; ((TextBlock)sw.Child).VerticalAlignment = VerticalAlignment.Center; }
                sw.MouseLeftButtonUp += (s, e) => Apply(() => c.Accent = name);
                cols.Children.Add(sw);
            }
            var fonts = Line("Font"); foreach (var n in ClockCfg.Fonts) { string name = n; var ch = Chip(name, c.Font == name, () => Apply(() => c.Font = name)); ((TextBlock)ch.Child).FontFamily = new FontFamily(name); fonts.Children.Add(ch); }
            var dates = Line("Date");
            for (int i = 0; i < ClockCfg.Dates.Length; i++) { int k = i; dates.Children.Add(Chip(ClockCfg.Dates[k], c.ShowDate && c.DateFormat == k, () => Apply(() => { c.ShowDate = true; c.DateFormat = k; }))); }
            dates.Children.Add(Chip("Hide", !c.ShowDate, () => Apply(() => c.ShowDate = false)));
            var time = Line("Time");
            time.Children.Add(Chip("12-hour", !c.H24, () => Apply(() => c.H24 = false))); time.Children.Add(Chip("24-hour", c.H24, () => Apply(() => c.H24 = true)));
            time.Children.Add(Chip("Seconds", c.Seconds, () => Apply(() => c.Seconds = !c.Seconds)));
            Slide("Size", 0.4, 2.5, c.Scale, v => { c.Scale = v; clock.Changed(); });
            Slide("Opacity", 0.2, 1, c.Opacity, v => { c.Opacity = v; clock.Changed(); });
            var more = Line("Position");
            more.Children.Add(Chip("Centre", Math.Abs(c.X - 0.5) < 0.001, () => Apply(() => c.X = 0.5))); more.Children.Add(Chip("Locked", c.Locked, () => Apply(() => c.Locked = !c.Locked)));
            more.Children.Add(Chip("Shadow", c.Shadow, () => Apply(() => c.Shadow = !c.Shadow))); more.Children.Add(Chip("Show clock", c.Visible, () => Apply(() => c.Visible = !c.Visible)));
            more.Children.Add(Chip("Reset all", false, () => Apply(() => { clock.Cfg = new ClockCfg(); })));
            var tip = UI.T("Drag the clock on the desktop to move it.", 11.5, UI.Faint, UI.Font, FontWeights.Normal); tip.Margin = new Thickness(80, 2, 0, 0); body.Children.Add(tip);
        }
        WrapPanel Line(string label)
        {
            var d = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
            var l = UI.T(label, 13, UI.Sub, UI.Font, FontWeights.Normal); l.Width = 80; l.Margin = new Thickness(0, 6, 0, 0); d.Children.Add(l);
            var w = new WrapPanel(); d.Children.Add(w); body.Children.Add(d); return w;
        }
        Border Chip(string text, bool on, Action act)
        {
            var b = new Border { CornerRadius = new CornerRadius(15), Padding = new Thickness(13, 5, 13, 6), Margin = new Thickness(0, 0, 8, 6), Cursor = Cursors.Hand, Background = UI.B(on ? (byte)0xEE : (byte)0x16, 255, 255, 255), Child = UI.T(text, 12.5, on ? UI.OnLight : UI.Text, UI.Font, FontWeights.Normal) };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); }; b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            return b;
        }
        void Slide(string label, double min, double max, double val, Action<double> set)
        {
            var w = Line(label); var sl = new Slider { Minimum = min, Maximum = max, Value = val, Width = 400, IsMoveToPointEnabled = true, Margin = new Thickness(0, 6, 12, 6) };
            var t = UI.T(Math.Round(val * 100) + "%", 13, UI.Text, UI.Font, FontWeights.Normal); t.Margin = new Thickness(0, 6, 0, 0);
            sl.ValueChanged += (s, e) => { double v = Math.Round(sl.Value, 2); t.Text = Math.Round(v * 100) + "%"; set(v); };
            w.Children.Add(sl); w.Children.Add(t);
        }
    }

    // ───────────────────────────── Wallpaper palette ─────────────────────────────
    // Reads the current wallpaper (Lively thumbnail or Windows wallpaper), picks a tint + accent from it,
    // used by the launcher, stats and clock. Only re-computes when the wallpaper actually changes.
    static class Palette
    {
        static readonly Color Ice = Color.FromRgb(120, 190, 255);
        static string lastSig;

        public static void Check()
        {
            string img = WallpaperImage();
            string sig = img == null ? "none" : img + "|" + SafeTime(img);
            if (sig == lastSig) return;
            lastSig = sig;
            Color accent = Ice, tint = Color.FromArgb(0x50, 0x14, 0x18, 0x20);
            if (img != null) Compute(img, ref accent, ref tint);
            UI.ApplyPalette(accent, tint);
        }

        static string SafeTime(string p) { try { return File.GetLastWriteTimeUtc(p).Ticks.ToString(); } catch { return "0"; } }

        static string WallpaperImage()
        {
            try
            {
                string layout = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lively Wallpaper", "WallpaperLayout.json");
                if (File.Exists(layout) && Native.RunningExeNames().Contains("Lively"))
                {
                    var m = Regex.Match(File.ReadAllText(layout), "\"LivelyInfoPath\"\\s*:\\s*\"([^\"]+)\"");
                    if (m.Success)
                    {
                        string dir = m.Groups[1].Value.Replace("\\\\", "\\");
                        string info = System.IO.Path.Combine(dir, "LivelyInfo.json");
                        if (File.Exists(info))
                        {
                            var t = Regex.Match(File.ReadAllText(info), "\"Thumbnail\"\\s*:\\s*\"([^\"]+)\"");
                            if (t.Success)
                            {
                                string p = t.Groups[1].Value.Replace("\\\\", "\\");
                                if (!System.IO.Path.IsPathRooted(p)) p = System.IO.Path.Combine(dir, p);
                                if (File.Exists(p)) return p;
                            }
                        }
                        foreach (var n in new[] { "lively_t.jpg", "lively_t.png", "lively_p.gif" })
                            if (File.Exists(System.IO.Path.Combine(dir, n))) return System.IO.Path.Combine(dir, n);
                    }
                }
            }
            catch { }
            string tw = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            return File.Exists(tw) ? tw : null;
        }

        static void Compute(string path, ref Color accent, ref Color tint)
        {
            try
            {
                var bi = new BitmapImage();
                using (var fs = File.OpenRead(path))
                {
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 64; bi.StreamSource = fs; bi.EndInit();
                }
                var cb = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
                int w = cb.PixelWidth, h = cb.PixelHeight, stride = w * 4;
                var px = new byte[stride * h]; cb.CopyPixels(px, stride, 0);
                double sr = 0, sg = 0, sb = 0, total = 0; int n = 0;
                var hueW = new double[36];
                for (int i = 0; i < px.Length; i += 4)
                {
                    double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                    sr += r; sg += g; sb += b; n++; total += 1;
                    double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
                    double sat = max == 0 ? 0 : d / max;
                    if (sat < 0.22 || max < 0.25) continue;
                    double hue = max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
                    if (hue < 0) hue += 360;
                    hueW[(int)(hue / 10) % 36] += sat * max;
                }
                double ar = sr / n, ag = sg / n, ab = sb / n;
                double lum = 0.2126 * ar + 0.7152 * ag + 0.0722 * ab;
                // tint: the wallpaper's own average colour, deepened; denser on bright wallpapers so white text stays readable
                byte alpha = (byte)(0x40 + Math.Min(0x40, lum * 0x70));
                tint = Color.FromArgb(alpha, (byte)(ar * 255 * 0.45), (byte)(ag * 255 * 0.45), (byte)(ab * 255 * 0.45));
                // accent: strongest hue as a soft pastel. Grey wallpapers -> icy blue. Never pink/magenta/red.
                int best = -1; double bestW = 0;
                for (int i = 0; i < 36; i++)
                {
                    double v = hueW[i] + 0.5 * (hueW[(i + 35) % 36] + hueW[(i + 1) % 36]);
                    if (v > bestW) { bestW = v; best = i; }
                }
                if (best >= 0 && bestW / total > 0.04)
                {
                    double hue = best * 10 + 5;
                    if (hue >= 290 || hue < 15) hue = 205;
                    accent = FromHsv(hue, 0.42, 1.0);
                }
            }
            catch { }
        }

        static Color FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
        }

    }

    // ───────────────────────────── App ─────────────────────────────
    static class Program
    {
        static System.Drawing.Icon MakeTrayIcon()
        {
            using (var bmp = new System.Drawing.Bitmap(32, 32))
            using (var gr = System.Drawing.Graphics.FromImage(bmp))
            {
                gr.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    int r = 9; path.AddArc(1, 1, r * 2, r * 2, 180, 90); path.AddArc(30 - r * 2, 1, r * 2, r * 2, 270, 90);
                    path.AddArc(30 - r * 2, 30 - r * 2, r * 2, r * 2, 0, 90); path.AddArc(1, 30 - r * 2, r * 2, r * 2, 90, 90); path.CloseFigure();
                    using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Rectangle(0, 0, 32, 32), System.Drawing.Color.FromArgb(170, 225, 255), System.Drawing.Color.FromArgb(100, 170, 255), 45f))
                        gr.FillPath(br, path);
                }
                using (var dark = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(26, 20, 30)))
                    for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) gr.FillRectangle(dark, 9 + i * 8, 9 + j * 8, 6, 6);
                return System.Drawing.Icon.FromHandle(bmp.GetHicon());
            }
        }

        [STAThread]
        static void Main()
        {
            if (Environment.GetCommandLineArgs().Contains("--scan")) { Store.Scan(true); return; }
            int sa = Array.IndexOf(Environment.GetCommandLineArgs(), "--sensors"); // test: log N seconds of the values the widget shows
            if (sa > 0)
            {
                var a = Environment.GetCommandLineArgs(); var sn = new Sensors();
                using (var o = new StreamWriter(a[sa + 2]) { AutoFlush = true })
                    for (int n = int.Parse(a[sa + 1]); n > 0; n--)
                    {
                        Thread.Sleep(1000); sn.Update();
                        o.WriteLine(DateTime.Now.ToString("HH:mm:ss") + string.Format(System.Globalization.CultureInfo.InvariantCulture, " cpu={0:0} busy={1:0} cput={2:0} gpu={3} gput={4} ram={5:0.0}/{6:0.0}", sn.CpuLoad, sn.CpuTime, sn.CpuTemp, sn.GpuLoad, sn.GpuTemp, sn.RamUsed, sn.RamTotal));
                    }
                return;
            }
            int fa = Array.IndexOf(Environment.GetCommandLineArgs(), "--faces"); // test: draw every clock style into a PNG
            if (fa > 0)
            {
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                var all = new WrapPanel { Width = 1700, Background = UI.B(255, 0x35, 0x3B, 0x45) };
                foreach (var st in ClockCfg.Styles) all.Children.Add(new Border { Padding = new Thickness(24), Child = ClockFaces.Build(new ClockCfg { Style = st, Seconds = st == "Analog" }, DateTime.Now) });
                all.Measure(new Size(1700, 4000)); all.Arrange(new Rect(all.DesiredSize)); all.UpdateLayout();
                var bmp = new RenderTargetBitmap(1700, (int)all.ActualHeight, 96, 96, PixelFormats.Pbgra32); bmp.Render(all);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); using (var fs0 = File.Create(Environment.GetCommandLineArgs()[fa + 1])) enc.Save(fs0);
                return;
            }
            bool created;
            var mutex = new Mutex(true, "DeskShelf_SingleInstance" + (Environment.GetEnvironmentVariable("DESKSHELF_ROOT") == null ? "" : "_Test"), out created);
            if (!created) return;
            Directory.CreateDirectory(Store.DockDir); Directory.CreateDirectory(System.IO.Path.Combine(Store.Root, "_app")); // _app also holds the settings
            // Software rendering: no Direct3D device per window -> lower idle RAM/GPU. Blur is done by Windows (DWM).
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata(60));

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var launcher = new Launcher();
            var dock = new DockBar();
            var stats = new StatsWidget();
            var clock = new ClockWidget(); var clockUi = new ClockSettings(clock); clock.OpenSettings = clockUi.Open;
            var handle = dock.MakeHandle();
            WF.NotifyIcon tray = null;
            bool exiting = false;
            // Alt+F4 must never close DeskShelf's windows; only tray Exit may.
            foreach (var w in new[] { launcher.Win, dock.Win, stats.Win, clock.Win, handle })
                w.Closing += (s, e) => { if (!exiting) e.Cancel = true; };
            launcher.Win.Closing += (s, e) => { if (!exiting && launcher.IsOpen) launcher.Close(true); };
            Action exit = () => { exiting = true; if (tray != null) { tray.Visible = false; tray.Dispose(); } app.Shutdown(); };
            dock.OpenLauncher = () => launcher.Open(false);
            dock.Exit = exit;
            launcher.PinToDock = p => { try { Store.AddToDock(p); dock.Reload(); } catch (Exception ex) { MessageBox.Show(ex.Message, "DeskShelf"); } };

            Store.Maintain(true);
            stats.Init();
            clock.Init();
            dock.Init();
            launcher.Init();
            var own = new HashSet<IntPtr> { launcher.H, dock.H, stats.H, clock.H, dock.HandleH_ };

            var ls = HwndSource.FromHwnd(launcher.H);
            ls.AddHook(Menus.Hook);
            ls.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x312 && w.ToInt32() == 1) { launcher.Toggle(); handled = true; }
                if (msg == 0x312 && w.ToInt32() == 2) { dock.Toggle(); handled = true; }
                return IntPtr.Zero;
            });
            HwndSource.FromHwnd(dock.H).AddHook(Menus.Hook);
            Native.RegisterHotKey(launcher.H, 1, 0x1 | 0x2 | 0x4000, 0x20); // Ctrl+Alt+Space
            Native.RegisterHotKey(launcher.H, 2, 0x1 | 0x2 | 0x4000, 0x44); // Ctrl+Alt+D: dock

            tray = new WF.NotifyIcon { Text = "DeskShelf", Visible = true, Icon = MakeTrayIcon() };
            var menu = new WF.ContextMenu();
            menu.MenuItems.Add("Open launcher", (s, e) => launcher.Open(false));
            menu.MenuItems.Add("Show dock (Ctrl+Alt+D)", (s, e) => dock.Toggle());
            menu.MenuItems.Add("Customize clock...", (s, e) => clockUi.Open());
            if (File.Exists(System.IO.Path.Combine(Store.Root, "_app", "enable-cpu-temp.cmd")) && !File.Exists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeskShelf", "DeskShelfSensor.exe")))
                menu.MenuItems.Add("Set up CPU temperature...", (s, e) => Store.Launch(System.IO.Path.Combine(Store.Root, "_app", "enable-cpu-temp.cmd")));
            menu.MenuItems.Add("Open launcher folder", (s, e) => Store.Launch(Store.Root));
            menu.MenuItems.Add("Open dock folder", (s, e) => Store.Launch(Store.DockDir));
            menu.MenuItems.Add("Reload", (s, e) => { Icons.Clear(); launcher.Reload(); dock.Reload(); });
            if (File.Exists(System.IO.Path.Combine(Store.Root, "_app", "restore-startup.ps1"))) menu.MenuItems.Add("Restore startup apps", (s, e) =>
            {
                string script = System.IO.Path.Combine(Store.Root, "_app", "restore-startup.ps1");
                try { Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"") { UseShellExecute = false, CreateNoWindow = true }); } catch { }
            });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("DeskShelf " + typeof(Store).Assembly.GetName().Version.ToString(3) + " on GitHub", (s, e) => { try { Process.Start("https://github.com/furioussajid/deskshelf"); } catch { } });
            menu.MenuItems.Add("Exit", (s, e) => exit());
            tray.ContextMenu = menu;
            tray.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left) launcher.Toggle(); };

            // reload when shortcut folders change
            var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            debounce.Tick += (s, e) => { debounce.Stop(); launcher.Reload(); dock.Reload(); }; // icon cache is keyed by file write time, no need to clear
            var fsw = new FileSystemWatcher(Store.Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            FileSystemEventHandler changed = (s, e) =>
            {
                if (e.FullPath.IndexOf("\\_app", StringComparison.OrdinalIgnoreCase) >= 0 || e.FullPath.EndsWith("order.txt", StringComparison.OrdinalIgnoreCase)) return;
                app.Dispatcher.BeginInvoke(new Action(() => { debounce.Stop(); debounce.Start(); }));
            };
            fsw.Created += changed; fsw.Deleted += changed; fsw.Changed += changed; fsw.Renamed += (s, e) => changed(s, e);
            fsw.EnableRaisingEvents = true;

            // installs/uninstalls: Start Menu shortcut appears/disappears -> import new apps, drop dead ones (the folder watcher above then reloads)
            var smTimer = new System.Threading.Timer(_ => { Store.Maintain(true); });
            var smWatchers = new List<FileSystemWatcher>();
            foreach (var d in Store.StartMenuDirs)
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
                var w = new FileSystemWatcher(d) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                FileSystemEventHandler smChanged = (s, e) => smTimer.Change(4000, Timeout.Infinite); // installers write in bursts
                w.Created += smChanged; w.Deleted += smChanged; w.Renamed += (s, e) => smChanged(s, e);
                w.EnableRaisingEvents = true; smWatchers.Add(w);
            }

            // one light 60 ms poll: left-edge trigger, hover-away close, dock auto-hide, fullscreen pause
            int dwell = 0, away = 0, tick = 0; bool fs = false;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
            timer.Tick += (s, e) =>
            {
                tick++;
                Native.POINT p; Native.GetCursorPos(out p);
                if (tick % 4 == 0) { bool nfs = Native.FullscreenForeground(); if (nfs != fs) { fs = nfs; stats.Pause(fs); clock.Pause(fs); } if (!fs) { stats.KeepVisible(); clock.KeepVisible(); } }
                if (!launcher.IsOpen)
                {
                    if (p.X <= 0 && !fs && (Native.GetAsyncKeyState(0x01) & 0x8000) == 0) { dwell += 60; if (dwell >= 120) { dwell = 0; launcher.Open(true); } }
                    else dwell = 0;
                }
                else if (launcher.ByHover && !Menus.Open)
                {
                    if (p.X > launcher.RightEdgePx + 140) { away += 60; if (away >= 420) { away = 0; launcher.Close(true); } }
                    else away = 0;
                }
                dock.Tick(p, fs, own);
                if (tick % 16 == 0) dock.UpdateRunning();
            };
            timer.Start();
            // installs that add no Start Menu shortcut (Steam, Epic, Store, repacks)
            var installs = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(60) };
            installs.Tick += (s, e) => Store.Maintain(false);
            installs.Start();
            StallWatch(app.Dispatcher);

            // follow the wallpaper: check now, again shortly after login (Lively may start later), then every 20 s
            Palette.Check();
            var pal = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) };
            pal.Tick += (s, e) => Palette.Check();
            pal.Start();

            // drop start-up allocations from the working set
            var trim = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            trim.Tick += (s, e) => { trim.Stop(); ThreadPool.QueueUserWorkItem(_ => { GC.Collect(); GC.WaitForPendingFinalizers(); Native.EmptyWorkingSet(Process.GetCurrentProcess().Handle); }); }; // off the UI thread: finalizers wait for the scan thread's COM objects (froze 11 s)
            trim.Start();

            app.Run();
            GC.KeepAlive(mutex); GC.KeepAlive(fsw); GC.KeepAlive(smWatchers); GC.KeepAlive(smTimer);
        }

        // Diagnostics: if the UI thread stops answering for 300+ ms, write its call stack to _app\stall.log
        // so intermittent launcher freezes can be traced to the code that blocked.
#pragma warning disable 618
        static void StallWatch(Dispatcher d)
        {
            var ui = Thread.CurrentThread;
            string log = System.IO.Path.Combine(Store.Root, "_app", "stall.log");
            var t = new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(250);
                    var done = new ManualResetEvent(false);
                    var sw = Stopwatch.StartNew();
                    d.BeginInvoke(DispatcherPriority.Input, new Action(() => done.Set()));
                    if (done.WaitOne(300)) continue;
                    string stack = "";
                    try { ui.Suspend(); try { stack = new StackTrace(ui, false).ToString(); } finally { ui.Resume(); } } catch (Exception ex) { stack = ex.Message; }
                    done.WaitOne(30000);
                    try { if (File.Exists(log) && new FileInfo(log).Length > 512 * 1024) File.Delete(log); File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss") + " stall " + sw.ElapsedMilliseconds + " ms\r\n" + stack + "\r\n"); } catch { }
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            t.Start();
        }
#pragma warning restore 618
    }
}
