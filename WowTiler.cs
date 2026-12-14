// =============================================================================
//  WoW Window Tiler  (WowTiler.exe)
// =============================================================================
//  Finds every running World of Warcraft client window, tiles them on one
//  monitor (one big "main" slot + smaller alt slots, or an even grid), and lets
//  you swap any client into the main slot with a button or a global hotkey.
//  Clients that log in or out are picked up automatically. Every client keeps
//  a 16:9 game area (or 16:10 / 21:9 / 4:3 / free, your choice).
//
//  It only moves/resizes windows. It never sends keys or clicks to the game.
//
//  BUILD:  double-click build.bat (uses the C# compiler that ships with Windows)
//  RUN:    WowTiler.exe   -- settings are saved next to it in WowTiler.ini
//
//  WoW must be in *Windowed* mode (System > Graphics > Display Mode).
//  Exclusive Fullscreen can't be moved, and "Windowed (Fullscreen)" fights it.
// =============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace WowTiler
{
    // -------------------------------------------------------------------------
    // Win32
    // -------------------------------------------------------------------------
    static class Native
    {
        public const int GWL_STYLE = -16;
        public const long WS_CAPTION = 0x00C00000L;
        public const long WS_THICKFRAME = 0x00040000L;
        public const long WS_MINIMIZEBOX = 0x00020000L;
        public const long WS_MAXIMIZEBOX = 0x00010000L;
        public const long WS_SYSMENU = 0x00080000L;
        public const long WS_OVERLAPPEDWINDOW = 0x00CF0000L;
        public const long BORDER_BITS = WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_NOOWNERZORDER = 0x0200;
        public const int SW_RESTORE = 9, SW_MINIMIZE = 6;
        public const uint WM_CLOSE = 0x0010;

        // A live, scaled picture of another window drawn inside ours (what the taskbar's
        // previews are made of). Windows keeps it up to date by itself.
        [StructLayout(LayoutKind.Sequential)]
        public struct ThumbProps
        {
            public int Flags; public RECT Dest; public RECT Source; public byte Opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool Visible;
            [MarshalAs(UnmanagedType.Bool)] public bool ClientOnly;
        }
        public const int TNP_DEST = 0x1, TNP_OPACITY = 0x4, TNP_VISIBLE = 0x8, TNP_CLIENTONLY = 0x10;
        [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref ThumbProps props);
        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int Width, Height; }
        [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);

        public const int WM_HOTKEY = 0x0312;
        public const uint WM_SIZE = 0x0005, WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;
        public const uint SMTO_ABORTIFHUNG = 0x0002;
        public const int SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
        public const uint WM_SYSCOMMAND = 0x0112, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;
        public const int SC_SIZE = 0xF000, WMSZ_BOTTOMRIGHT = 8, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B;
        public const uint INPUT_MOUSE = 0, MOUSEEVENTF_MOVE = 0x0001;
        public const int ERROR_ACCESS_DENIED = 5;
        public static readonly IntPtr HWND_TOP = IntPtr.Zero;
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
        public static readonly uint WM_SHOWME = RegisterWindowMessage("WowTiler.ShowMe");

        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0x0000;
        public const int VK_SHIFT = 0x10;
        public const int ASFW_ANY = -1;
        public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        public const uint SWP_SHOWWINDOW = 0x0040;

        public static void BringToTop(IntPtr h)
        {
            SetWindowPos(h, HWND_TOP, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        // Set when Windows refuses to let us talk to a WoW window (UIPI: WoW is elevated, we are not).
        public static bool AccessDenied;
        public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
        public const byte VK_MENU = 0x12;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong32(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr64(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong32(IntPtr h, int idx, int val);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr64(IntPtr h, int idx, IntPtr val);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr wp, IntPtr lp, uint flags, uint timeoutMs, out IntPtr result);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public MOUSEINPUT mi; }

        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);

        static void NudgeMouse()
        {
            var inp = new INPUT[1];
            inp[0].type = INPUT_MOUSE;
            inp[0].mi.dwFlags = MOUSEEVENTF_MOVE;   // zero-length move: just generates a WM_MOUSEMOVE
            SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
        }

        // A genuine resize through Windows' own size/move loop -- exactly what a mouse
        // drag of the corner does, so the game sees the real WM_SIZING / WM_EXITSIZEMOVE
        // sequence. Moves the cursor for ~150 ms per window and puts it back.
        public static void DragResize(IntPtr h, Rectangle r)
        {
            RECT cur;
            if (!GetWindowRect(h, out cur)) { Move(h, r); return; }
            int curW = cur.Right - cur.Left, curH = cur.Bottom - cur.Top;
            Move(h, new Rectangle(r.X, r.Y, curW, curH));           // top-left corner first (position is never the problem)
            if (curW == r.Width && curH == r.Height) return;
            if ((GetStyle(h) & WS_THICKFRAME) == 0) { Move(h, r); return; }   // no sizable frame: the loop would refuse

            POINT saved; GetCursorPos(out saved);
            PostMessage(h, WM_SYSCOMMAND, new IntPtr(SC_SIZE + WMSZ_BOTTOMRIGHT), IntPtr.Zero);
            System.Threading.Thread.Sleep(80);                        // the loop starts and warps the cursor to the corner
            POINT start; GetCursorPos(out start);
            SetCursorPos(start.X + (r.Width - curW), start.Y + (r.Height - curH));
            NudgeMouse();
            System.Threading.Thread.Sleep(50);
            PostMessage(h, WM_KEYDOWN, new IntPtr(VK_RETURN), IntPtr.Zero);   // accept the new size
            PostMessage(h, WM_KEYUP, new IntPtr(VK_RETURN), IntPtr.Zero);
            System.Threading.Thread.Sleep(50);
            SetCursorPos(saved.X, saved.Y);
            Move(h, r);                                               // snap any 1-2 px drift from the frame offset
        }

        // How much bigger the outer window is than its client (game) area:
        // title bar + frame when bordered, ~0 when borderless.
        public static bool TryGetWindowRect(IntPtr h, out Rectangle r)
        {
            RECT w;
            if (!GetWindowRect(h, out w)) { r = Rectangle.Empty; return false; }
            r = new Rectangle(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
            return true;
        }

        public static void FrameSize(IntPtr h, out int frameW, out int frameH)
        {
            frameW = 0; frameH = 0;
            RECT w, c;
            if (!GetWindowRect(h, out w) || !GetClientRect(h, out c)) return;
            frameW = Math.Max(0, (w.Right - w.Left) - (c.Right - c.Left));
            frameH = Math.Max(0, (w.Bottom - w.Top) - (c.Bottom - c.Top));
        }

        // Apply a pending style change (border on/off) without moving the window,
        // so FrameSize measures the new frame.
        public static void CommitFrame(IntPtr h)
        {
            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        // The size of the picture inside a window (its client area), or false.
        public static bool TryGetClientSize(IntPtr h, out Size size)
        {
            RECT c;
            if (!GetClientRect(h, out c)) { size = Size.Empty; return false; }
            size = new Size(c.Right - c.Left, c.Bottom - c.Top);
            return true;
        }

        // One pixel smaller, then back: a real change of size, for a window whose frame changed
        // while its own size stayed (WoW only looks at its picture size again on one).
        public static void Resettle(IntPtr h)
        {
            Rectangle r;
            if (!TryGetWindowRect(h, out r) || r.Width < 3 || r.Height < 3) return;
            Move(h, new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1));
            System.Threading.Thread.Sleep(60);
            Move(h, r);
        }

        // Make Windows give us real pixels on scaled (125%/150%) displays.
        public static void EnableDpiAwareness()
        {
            try { SetProcessDpiAwareness(2); return; } catch (Exception) { }
            try { SetProcessDPIAware(); } catch (Exception) { }
        }

        public static long GetStyle(IntPtr h)
        {
            if (IntPtr.Size == 8) return GetWindowLongPtr64(h, GWL_STYLE).ToInt64();
            return unchecked((uint)GetWindowLong32(h, GWL_STYLE));
        }

        public static void SetStyle(IntPtr h, long style)
        {
            if (IntPtr.Size == 8) SetWindowLongPtr64(h, GWL_STYLE, new IntPtr(style));
            else SetWindowLong32(h, GWL_STYLE, unchecked((int)style));
        }

        static readonly Dictionary<uint, bool> processCache = new Dictionary<uint, bool>();

        // Wow.exe / WowClassic.exe / WowT.exe ... Anything we can't inspect (elevated) is allowed through.
        static bool IsWowProcess(uint pid)
        {
            bool ok;
            if (processCache.TryGetValue(pid, out ok)) return ok;
            try
            {
                string name = Process.GetProcessById((int)pid).ProcessName;
                ok = name.StartsWith("wow", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { ok = true; }
            if (processCache.Count > 500) processCache.Clear();
            processCache[pid] = ok;
            return ok;
        }

        public static List<WowWindow> FindWowWindows()
        {
            var list = new List<WowWindow>();
            var sb = new StringBuilder(256);
            EnumWindowsProc cb = delegate(IntPtr h, IntPtr lp)
            {
                if (!IsWindowVisible(h)) return true;
                sb.Length = 0; GetClassName(h, sb, 256); string cls = sb.ToString();
                sb.Length = 0; GetWindowText(h, sb, 256); string title = sb.ToString();
                if (cls != "GxWindowClass" && !title.StartsWith("World of Warcraft", StringComparison.Ordinal)) return true;
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (!IsWowProcess(pid)) return true;                             // drops browser tabs with WoW titles
                list.Add(new WowWindow { Hwnd = h, Pid = pid, Title = title });
                return true;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return list;
        }

        static bool Tell(IntPtr h, uint msg, IntPtr wp, IntPtr lp)
        {
            IntPtr result;
            IntPtr ok = SendMessageTimeout(h, msg, wp, lp, SMTO_ABORTIFHUNG, 1500, out result);
            if (ok == IntPtr.Zero && Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) AccessDenied = true;
            return ok != IntPtr.Zero;
        }

        static void SizeMsg(IntPtr h)
        {
            RECT c;
            if (!GetClientRect(h, out c)) return;
            int cw = c.Right - c.Left, ch = c.Bottom - c.Top;
            Tell(h, WM_SIZE, IntPtr.Zero, new IntPtr((ch << 16) | (cw & 0xFFFF)));
        }

        const uint PlaceFlags = SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED;

        static void Move(IntPtr h, Rectangle r)
        {
            if (!SetWindowPos(h, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, PlaceFlags)
                && Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) AccessDenied = true;
        }

        // Resize methods. WoW decides on its own when to rebuild its render target
        // after the window changes size; which event it keys on isn't documented,
        // so several ways of nudging it are offered.
        //   0 = drag messages: ENTERSIZEMOVE, resize, WM_SIZE, EXITSIZEMOVE (like a mouse drag)
        //   1 = two-step: resize to 1px short, then to the final size (for engines that debounce)
        //   2 = minimize/restore after the resize (forces a full restore cycle)
        //   3 = plain SetWindowPos only
        public static void Place(IntPtr h, Rectangle r, int method)
        {
            if (IsIconic(h) || IsZoomed(h)) ShowWindow(h, SW_RESTORE);
            switch (method)
            {
                case 1:
                    Tell(h, WM_ENTERSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
                    Move(h, new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1));
                    System.Threading.Thread.Sleep(120);
                    Move(h, r);
                    SizeMsg(h);
                    Tell(h, WM_EXITSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
                    break;
                case 2:
                    Move(h, r);
                    ShowWindow(h, SW_SHOWMINNOACTIVE);
                    ShowWindow(h, SW_SHOWNOACTIVATE);
                    Move(h, r);
                    break;
                case 3:
                    Move(h, r);
                    break;
                case 4:
                    DragResize(h, r);
                    break;
                default:
                    Tell(h, WM_ENTERSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
                    Move(h, r);
                    SizeMsg(h);
                    Tell(h, WM_EXITSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
                    break;
            }
        }

        // SetForegroundWindow may refuse a background app; tapping ALT makes
        // Windows treat us as the active input thread first.
        public static bool ForceForeground(IntPtr h)
        {
            keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
            bool ok = SetForegroundWindow(h);
            keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            return ok;
        }
    }

    class WowWindow
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Title = "";
        public string Label = "";
        public bool HasOrigStyle;
        public long OrigStyle;
        public string ExeDir = "";          // folder of WowClassic.exe (empty if unreadable)
        public int LoginIndex = 0;          // order in which this client was first seen this session
        public int PromoteTick = 0;         // when it was last promoted to a main slot (for multi-main rotation)
        public int Maximized = -1;          // gxMaximize from Config.wtf: 1 = "Windowed (Fullscreen)", 0 = Windowed, -1 = unknown
        public bool Fullscreen;             // gxWindow "0": exclusive fullscreen (older clients); can't be tiled at all
        public bool Ignored;                // user asked us to leave this client alone
        public bool Parked;                 // minimized with WowTiler's own button: left minimized until it is brought back
        public bool NeedsFix { get { return Maximized == 1 || Fullscreen; } }

        public string ConfigPath { get { return ExeDir.Length == 0 ? "" : Path.Combine(Path.Combine(ExeDir, "WTF"), "Config.wtf"); } }

        public void ReadConfig()
        {
            Maximized = -1;
            try
            {
                if (ExeDir.Length == 0) { ExeDir = Path.GetDirectoryName(Process.GetProcessById((int)Pid).MainModule.FileName); }
                string cfg = ConfigPath;
                if (!File.Exists(cfg)) return;
                foreach (string line in File.ReadAllLines(cfg))
                {
                    string t = line.Trim();
                    if (t.StartsWith("SET gxMaximize ", StringComparison.OrdinalIgnoreCase))
                        Maximized = t.IndexOf("\"1\"") >= 0 ? 1 : 0;
                    else if (t.StartsWith("SET gxWindow ", StringComparison.OrdinalIgnoreCase))
                        Fullscreen = t.IndexOf("\"0\"") >= 0;
                }
            }
            catch (Exception) { }
        }

        // Rewrites Config.wtf so the client starts in plain Windowed mode next time.
        public bool SetWindowedInConfig()
        {
            try
            {
                string cfg = ConfigPath;
                if (cfg.Length == 0 || !File.Exists(cfg)) return false;
                var lines = new List<string>(File.ReadAllLines(cfg));
                bool foundMax = false, foundWin = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    string t = lines[i].Trim();
                    if (t.StartsWith("SET gxMaximize ", StringComparison.OrdinalIgnoreCase)) { lines[i] = "SET gxMaximize \"0\""; foundMax = true; }
                    else if (t.StartsWith("SET gxWindow ", StringComparison.OrdinalIgnoreCase)) { lines[i] = "SET gxWindow \"1\""; foundWin = true; }
                }
                if (!foundMax) lines.Add("SET gxMaximize \"0\"");
                if (!foundWin) lines.Add("SET gxWindow \"1\"");
                File.Copy(cfg, cfg + ".wowtiler-backup", true);
                File.WriteAllLines(cfg, lines.ToArray());
                Maximized = 0; Fullscreen = false;
                return true;
            }
            catch (Exception) { return false; }
        }

        // Returns true when the window style actually changed.
        public bool SetBorderless(bool on)
        {
            long style = Native.GetStyle(Hwnd);
            long now;
            if (on)
            {
                if (!HasOrigStyle) { OrigStyle = style; HasOrigStyle = true; }
                now = style & ~Native.BORDER_BITS;
            }
            else
            {
                now = HasOrigStyle ? OrigStyle : (style | Native.WS_OVERLAPPEDWINDOW);
                HasOrigStyle = false;
            }
            if (now == style) return false;
            Native.SetStyle(Hwnd, now);
            return true;
        }
    }

    // -------------------------------------------------------------------------
    // Config (plain key=value file next to the exe)
    // -------------------------------------------------------------------------
    class Config
    {
        public static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WowTiler.ini");

        public string Layout = "auto";          // auto (solved for you) | custom (slots drawn in the preview)
        public string MainSide = "auto";        // where the main(s) go: auto | left | right | top | bottom
        public string AltPref = "balanced";     // alt size preference: balanced | small | large
        public string MainsArrange = "auto";    // several mains: auto (the biggest windows; side by side when both ways are the same size) | row | column
        public string Aspect = "16:9";          // 16:9 | 16:10 | 21:9 | 4:3 | free
        public int Monitor = 0;
        public int Mains = 1;                   // how many big slots
        public int Gap = 0;
        public bool CoverTaskbar = false;
        bool sideRead;                          // main_side was present in the file (so don't derive it from an old layout name)
        public int ResizeMethod = 0;            // see Native.Place
        public bool RaidMinimizeAlts = false;   // raid mode: minimize alts instead of leaving them behind the main
        public bool StartMinimized = false;     // start hidden in the tray (used by the Windows-startup shortcut)
        public bool SwapOnFocus = true;         // clicking into an alt makes it the main
        public string SwapModifier = "shift";   // shift | ctrl | alt | ctrl+shift | none
        public bool CheckUpdates = true;        // look for a newer release at startup
        public int AltMonitor = -1;             // -1 = same monitor as the main; otherwise monitor index for the alts
        public List<RectangleF> CustomSlots = new List<RectangleF>();   // "custom" layout: slots as fractions of the canvas, slot 0 = main
        public int ReserveTop = 0, ReserveBottom = 0, ReserveLeft = 0, ReserveRight = 0;   // px kept free at the edges
        public List<string> Labels = new List<string>();   // remembered client labels, in login order
        public List<int> AlwaysMain = new List<int>();     // clients (by login order, as the labels) that always start as a main
        public bool PreviewLive = true;         // the preview shows each client's own picture
        public bool ConfirmClose = true;        // ask before a client is closed from here
        public bool AutoApply = true;
        public bool Borderless = false;
        public bool FocusOnSwap = true;
        public bool AlwaysOnTop = true;
        public Dictionary<string, string> Hotkeys = new Dictionary<string, string>();
        public Dictionary<string, string> Colors = new Dictionary<string, string>();   // the user's own colours: name -> #rrggbb (see Pal)

        public static readonly string[] HotkeyNames = {
            "next", "prev", "retile", "raid", "slot1", "slot2", "slot3", "slot4", "slot5", "slot6", "slot7", "slot8", "slot9" };

        public Config()
        {
            Hotkeys["next"] = "ctrl+alt+right";
            Hotkeys["prev"] = "ctrl+alt+left";
            Hotkeys["retile"] = "ctrl+alt+home";
            Hotkeys["raid"] = "ctrl+alt+end";
            for (int i = 1; i <= 9; i++) Hotkeys["slot" + i] = "ctrl+alt+" + i;
        }

        public static Config Load()
        {
            var c = new Config();
            try
            {
                if (!File.Exists(FilePath)) return c;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();
                    int n; bool b;
                    switch (key)
                    {
                        case "layout": c.Layout = val.ToLowerInvariant(); break;
                        case "main_side": c.MainSide = val.ToLowerInvariant(); c.sideRead = true; break;
                        case "alt_pref": c.AltPref = val.ToLowerInvariant(); break;
                        case "mains_arrange": c.MainsArrange = val.ToLowerInvariant(); break;
                        case "aspect": c.Aspect = val; break;
                        case "monitor": if (int.TryParse(val, out n)) c.Monitor = n; break;
                        case "mains": if (int.TryParse(val, out n)) c.Mains = Math.Max(1, Math.Min(4, n)); break;
                        case "gap": if (int.TryParse(val, out n)) c.Gap = Math.Max(0, Math.Min(60, n)); break;
                        case "cover_taskbar": if (bool.TryParse(val, out b)) c.CoverTaskbar = b; break;
                        case "raid_minimize_alts": if (bool.TryParse(val, out b)) c.RaidMinimizeAlts = b; break;
                        case "start_minimized": if (bool.TryParse(val, out b)) c.StartMinimized = b; break;
                        case "swap_on_focus": if (bool.TryParse(val, out b)) c.SwapOnFocus = b; break;
                        case "swap_modifier": c.SwapModifier = val.ToLowerInvariant(); break;
                        case "check_updates": if (bool.TryParse(val, out b)) c.CheckUpdates = b; break;
                        case "alt_monitor": if (int.TryParse(val, out n)) c.AltMonitor = n; break;
                        case "custom_slots":
                            c.CustomSlots.Clear();
                            foreach (string part in val.Split(';'))
                            {
                                string[] f = part.Split(',');
                                float x, y, w, h;
                                if (f.Length == 4
                                    && float.TryParse(f[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                                    && float.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                                    && float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out w)
                                    && float.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out h))
                                    c.CustomSlots.Add(new RectangleF(x, y, w, h));
                            }
                            break;
                        case "reserve_top": if (int.TryParse(val, out n)) c.ReserveTop = Math.Max(0, n); break;
                        case "reserve_bottom": if (int.TryParse(val, out n)) c.ReserveBottom = Math.Max(0, n); break;
                        case "reserve_left": if (int.TryParse(val, out n)) c.ReserveLeft = Math.Max(0, n); break;
                        case "reserve_right": if (int.TryParse(val, out n)) c.ReserveRight = Math.Max(0, n); break;
                        case "labels": c.Labels = new List<string>(val.Split('|')); break;
                        case "resize_method": if (int.TryParse(val, out n)) c.ResizeMethod = Math.Max(0, Math.Min(4, n)); break;
                        case "auto_apply": if (bool.TryParse(val, out b)) c.AutoApply = b; break;
                        case "always_main":
                            c.AlwaysMain = new List<int>();
                            foreach (string part in val.Split('|')) if (int.TryParse(part, out n) && n >= 0 && !c.AlwaysMain.Contains(n)) c.AlwaysMain.Add(n);
                            break;
                        case "preview_live": if (bool.TryParse(val, out b)) c.PreviewLive = b; break;
                        case "confirm_close": if (bool.TryParse(val, out b)) c.ConfirmClose = b; break;
                        case "borderless": if (bool.TryParse(val, out b)) c.Borderless = b; break;
                        case "focus_on_swap": if (bool.TryParse(val, out b)) c.FocusOnSwap = b; break;
                        case "always_on_top": if (bool.TryParse(val, out b)) c.AlwaysOnTop = b; break;
                        default:
                            if (key.StartsWith("hotkey.")) c.Hotkeys[key.Substring(7)] = val;
                            else if (key.StartsWith("color.")) { Color col; if (Pal.TryParse(val, out col)) c.Colors[key.Substring(6)] = Pal.ToHex(col); }
                            break;
                    }
                }
            }
            catch (Exception) { }
            c.Normalize();
            return c;
        }

        // Settings files from before 1.5 named a specific layout. Everything except "custom" is
        // now the automatic layout; an old right/top/bottom choice carries over as the main position.
        void Normalize()
        {
            if (Layout != "custom")
            {
                if (!sideRead)
                {
                    if (Layout == "l_right" || Layout == "main_right") MainSide = "right";
                    else if (Layout == "main_top" || Layout == "mains_top") MainSide = "top";
                    else if (Layout == "main_bottom") MainSide = "bottom";
                    else MainSide = "auto";
                }
                Layout = "auto";
            }
            if (Array.IndexOf(new[] { "auto", "left", "right", "top", "bottom" }, MainSide) < 0) MainSide = "auto";
            if (Array.IndexOf(new[] { "balanced", "small", "large" }, AltPref) < 0) AltPref = "balanced";
            if (Array.IndexOf(new[] { "auto", "row", "column" }, MainsArrange) < 0) MainsArrange = "auto";
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# WoW Window Tiler settings. Hotkeys look like ctrl+alt+right, ctrl+shift+f5, alt+numpad1.");
                sb.AppendLine("layout=" + Layout);
                sb.AppendLine("main_side=" + MainSide);
                sb.AppendLine("alt_pref=" + AltPref);
                sb.AppendLine("mains_arrange=" + MainsArrange);
                sb.AppendLine("aspect=" + Aspect);
                sb.AppendLine("monitor=" + Monitor);
                sb.AppendLine("mains=" + Mains);
                sb.AppendLine("gap=" + Gap);
                sb.AppendLine("cover_taskbar=" + CoverTaskbar);
                sb.AppendLine("resize_method=" + ResizeMethod);
                sb.AppendLine("raid_minimize_alts=" + RaidMinimizeAlts);
                sb.AppendLine("start_minimized=" + StartMinimized);
                sb.AppendLine("swap_on_focus=" + SwapOnFocus);
                sb.AppendLine("swap_modifier=" + SwapModifier);
                sb.AppendLine("check_updates=" + CheckUpdates);
                sb.AppendLine("alt_monitor=" + AltMonitor);
                var parts = new List<string>();
                foreach (RectangleF r in CustomSlots)
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "{0:F4},{1:F4},{2:F4},{3:F4}", r.X, r.Y, r.Width, r.Height));
                sb.AppendLine("custom_slots=" + string.Join(";", parts.ToArray()));
                sb.AppendLine("reserve_top=" + ReserveTop);
                sb.AppendLine("reserve_bottom=" + ReserveBottom);
                sb.AppendLine("reserve_left=" + ReserveLeft);
                sb.AppendLine("reserve_right=" + ReserveRight);
                sb.AppendLine("labels=" + string.Join("|", Labels.ToArray()));
                sb.AppendLine("auto_apply=" + AutoApply);
                var pinned = new List<string>();
                foreach (int i in AlwaysMain) pinned.Add(i.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("always_main=" + string.Join("|", pinned.ToArray()));
                sb.AppendLine("preview_live=" + PreviewLive);
                sb.AppendLine("confirm_close=" + ConfirmClose);
                sb.AppendLine("borderless=" + Borderless);
                sb.AppendLine("focus_on_swap=" + FocusOnSwap);
                sb.AppendLine("always_on_top=" + AlwaysOnTop);
                foreach (string name in HotkeyNames)
                    if (Hotkeys.ContainsKey(name)) sb.AppendLine("hotkey." + name + "=" + Hotkeys[name]);
                foreach (string[] choice in Pal.Choices)
                    if (Colors.ContainsKey(choice[0])) sb.AppendLine("color." + choice[0] + "=" + Colors[choice[0]]);
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch (Exception) { }
        }
    }

    // -------------------------------------------------------------------------
    // Key recorder: click the box, press a combination, it becomes the binding.
    // -------------------------------------------------------------------------
    class KeyRecorder : TextBox
    {
        public event EventHandler BindingChanged;
        public string Binding = "";

        public KeyRecorder()
        {
            ReadOnly = true; Cursor = Cursors.Hand; TextAlign = HorizontalAlignment.Center; BorderStyle = BorderStyle.FixedSingle;
            Font = new Font("Consolas", 9.5F);
            GotFocus += delegate { Text = "press keys..."; };
            LostFocus += delegate { Text = Binding.Length == 0 ? "(none)" : Binding; };
        }

        public void Set(string binding) { Binding = binding ?? ""; Text = Binding.Length == 0 ? "(none)" : Binding; }

        protected override bool IsInputKey(Keys keyData) { return true; }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) { return false; }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.Handled = true; e.SuppressKeyPress = true;
            Keys k = e.KeyCode;
            if (k == Keys.ShiftKey || k == Keys.ControlKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin) return;   // wait for the real key
            if (k == Keys.Back || k == Keys.Delete) { Apply(""); return; }
            if (k == Keys.Escape) { Parent.Focus(); return; }
            string name = KeyName(k);
            if (name == null) return;
            var parts = new List<string>();
            if (e.Control) parts.Add("ctrl");
            if (e.Alt) parts.Add("alt");
            if (e.Shift) parts.Add("shift");
            parts.Add(name);
            Apply(string.Join("+", parts.ToArray()));
        }

        void Apply(string b)
        {
            Binding = b; Text = b.Length == 0 ? "(none)" : b;
            if (BindingChanged != null) BindingChanged(this, EventArgs.Empty);
            if (Parent != null) Parent.Focus();
        }

        static string KeyName(Keys k)
        {
            if (k >= Keys.A && k <= Keys.Z) return k.ToString().ToLowerInvariant();
            if (k >= Keys.D0 && k <= Keys.D9) return ((int)(k - Keys.D0)).ToString();
            if (k >= Keys.F1 && k <= Keys.F24) return "f" + (int)(k - Keys.F1 + 1);
            if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "numpad" + (int)(k - Keys.NumPad0);
            switch (k)
            {
                case Keys.Left: return "left"; case Keys.Right: return "right"; case Keys.Up: return "up"; case Keys.Down: return "down";
                case Keys.Home: return "home"; case Keys.End: return "end"; case Keys.PageUp: return "pageup"; case Keys.PageDown: return "pagedown";
                case Keys.Insert: return "insert"; case Keys.Space: return "space"; case Keys.Tab: return "tab"; case Keys.Return: return "enter";
            }
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // "Start with Windows": a shortcut in the user's Startup folder (no admin needed)
    // -------------------------------------------------------------------------
    static class Startup
    {
        static string LinkPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "WoW Window Tiler.lnk"); }
        }

        public static bool IsEnabled { get { return File.Exists(LinkPath); } }

        public static bool Enable()
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(t);
                object link = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { LinkPath });
                Type lt = link.GetType();
                lt.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { Application.ExecutablePath });
                lt.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { "--minimized" });
                lt.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(Application.ExecutablePath) });
                lt.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { Application.ExecutablePath + ",0" });
                lt.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { "WoW Window Tiler" });
                lt.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                return true;
            }
            catch (Exception) { return false; }
        }

        public static bool Disable()
        {
            try { if (File.Exists(LinkPath)) File.Delete(LinkPath); return true; }
            catch (Exception) { return false; }
        }
    }

    // -------------------------------------------------------------------------
    // Hotkey text -> (modifiers, virtual key)
    // -------------------------------------------------------------------------
    static class HotkeyParser
    {
        static readonly Dictionary<string, uint> Named = new Dictionary<string, uint> {
            {"left",0x25},{"up",0x26},{"right",0x27},{"down",0x28},{"home",0x24},{"end",0x23},
            {"pageup",0x21},{"pagedown",0x22},{"insert",0x2D},{"delete",0x2E},{"space",0x20},
            {"tab",0x09},{"enter",0x0D},{"escape",0x1B},{"backspace",0x08} };

        public static bool TryParse(string text, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (text == null) return false;
            foreach (string part in text.Split('+'))
            {
                string p = part.Trim().ToLowerInvariant();
                if (p.Length == 0) continue;
                int n;
                if (p == "ctrl" || p == "control") mods |= Native.MOD_CONTROL;
                else if (p == "alt") mods |= Native.MOD_ALT;
                else if (p == "shift") mods |= Native.MOD_SHIFT;
                else if (p == "win") mods |= Native.MOD_WIN;
                else if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vk = (uint)char.ToUpperInvariant(p[0]);
                else if (p.Length >= 2 && p[0] == 'f' && int.TryParse(p.Substring(1), out n) && n >= 1 && n <= 24) vk = (uint)(0x6F + n);
                else if (p.StartsWith("numpad") && int.TryParse(p.Substring(6), out n) && n >= 0 && n <= 9) vk = (uint)(0x60 + n);
                else if (Named.ContainsKey(p)) vk = Named[p];
                else return false;
            }
            return vk != 0;
        }
    }

    // -------------------------------------------------------------------------
    // The look: every colour the window uses, and the ones the user picked for
    // themselves on the Look tab (kept in the settings file as color.<name>=#rrggbb).
    // An untouched look is the house one: flat neutral greys, one-pixel black lines,
    // a gold title, green for the main window and the button that does the thing.
    // -------------------------------------------------------------------------
    static class Pal
    {
        public static Color Bg, Header, Card, Field, Line, Fg, Muted, Title, Main, Ready, Rust, Danger, Good;
        public static Color MainInk, ReadyInk, Hover, SlotLine;     // these follow the ones above
        public static float Scale = 1f;                             // the display's scale (1 = 100%)

        // The colours a user can change: the name in the settings file, what the Look tab calls it.
        public static readonly string[][] Choices = {
            new[] { "bg", "Background" },
            new[] { "bars", "Top and bottom bars" },
            new[] { "panels", "Panels" },
            new[] { "boxes", "Boxes and buttons" },
            new[] { "lines", "Lines" },
            new[] { "text", "Text" },
            new[] { "quiet", "Quiet text" },
            new[] { "title", "Title" },
            new[] { "main", "Main window" },
            new[] { "action", "Main button" },
            new[] { "warn", "Needs a look" },
            new[] { "bad", "Problem" },
            new[] { "good", "All good" } };

        static readonly Dictionary<string, Color> stock = new Dictionary<string, Color>();
        static Dictionary<string, Color> own = new Dictionary<string, Color>();

        static Pal() { Use(null); }

        public static void Use(Dictionary<string, string> picks)
        {
            stock.Clear();
            own = new Dictionary<string, Color>();
            if (picks != null)
                foreach (KeyValuePair<string, string> kv in picks)
                {
                    Color c;
                    if (TryParse(kv.Value, out c)) own[kv.Key] = c;
                }
            Bg = P("bg", 0x1c1c1c); Header = P("bars", 0x181818); Card = P("panels", 0x262626); Field = P("boxes", 0x2a2a2a);
            Line = P("lines", 0x000000); Fg = P("text", 0xe6e6e6); Muted = P("quiet", 0x999999); Title = P("title", 0xffd100);
            Main = P("main", 0x80cc80); Ready = P("action", 0x80cc80);
            Rust = P("warn", 0xff9933); Danger = P("bad", 0xff4d4d); Good = P("good", 0x80cc80);
            Icons.Tint = TintOf;

            // Writing on a filled colour is dark on a light one and white on a dark one.
            MainInk = Bright(Main) < 140 ? Color.White : Hex(0x1c1c1c);
            ReadyInk = Bright(Ready) < 140 ? Color.White : Hex(0x1c1c1c);
            // What sits under the pointer, and the outline of an empty slot: as ever until
            // the boxes are recoloured, then a step away from them.
            Hover = Hex(0x373737); SlotLine = Hex(0x4d4d4d);
            if (own.ContainsKey("boxes"))
            {
                Color away = Bright(Field) < 128 ? Color.White : Color.Black;
                Hover = Toward(Field, away, 0.08f); SlotLine = Toward(Field, away, 0.22f);
            }
        }

        static Color P(string key, int rgb)
        {
            Color s = Hex(rgb), o;
            stock[key] = s;
            return own.TryGetValue(key, out o) ? o : s;
        }

        public static Color Get(string key) { Color c; if (own.TryGetValue(key, out c)) return c; return stock.TryGetValue(key, out c) ? c : Color.Empty; }
        public static Color Stock(string key) { Color c; return stock.TryGetValue(key, out c) ? c : Color.Empty; }
        public static bool IsOwn(string key) { return own.ContainsKey(key); }

        public static Color Hex(int rgb) { return Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
        public static string ToHex(Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }

        // Reads "#rrggbb" or "rrggbb"; anything else is refused.
        public static bool TryParse(string s, out Color c)
        {
            c = Color.Empty;
            if (s == null) return false;
            s = s.Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length != 6) return false;
            int v;
            if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            c = Hex(v);
            return true;
        }

        public static int Bright(Color c) { return (c.R * 299 + c.G * 587 + c.B * 114) / 1000; }

        // A colour moved part of the way to another (0 = itself, 1 = the other).
        public static Color Toward(Color a, Color b, float t)
        {
            return Color.FromArgb(Byte(a.R + (b.R - a.R) * t), Byte(a.G + (b.G - a.G) * t), Byte(a.B + (b.B - a.B) * t));
        }

        static int Byte(float v) { return v < 0f ? 0 : v > 255f ? 255 : (int)Math.Round(v); }

        // A step lighter on a dark colour, darker on a light one (a button under the pointer).
        public static Color Lift(Color c, float t) { return Toward(c, Bright(c) < 128 ? Color.White : Color.Black, t); }

        public static int S(int px) { return (int)Math.Round(px * Scale); }

        // The colour a control sits on (its nearest parent that is not see-through).
        public static Color Under(Control c)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
                if (p.BackColor.A == 255) return p.BackColor;
            return Card;
        }

        public static void Fill(Graphics g, Rectangle r, Color c) { using (var b = new SolidBrush(c)) g.FillRectangle(b, r); }
        public static void Frame(Graphics g, Rectangle r, Color c) { using (var p = new Pen(c)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1); }

        // One of the small pictures (see Icons), centred in the box.
        public static void Glyph(Graphics g, string kind, Rectangle box, Color c) { Icons.Draw(g, kind, box, c); }

        // Which of the window's colours an icon's tint name means.
        public static Color TintOf(string key)
        {
            switch (key)
            {
                case "good": return Good;
                case "bad": return Danger;
                case "warn": return Rust;
                case "accent": return Title;
                case "quiet": return Muted;
                default: return Fg;
            }
        }

        // Hints that appear over a control, in the window's colours.
        static ToolTip tips;
        public static void Tip(Control c, string text)
        {
            if (tips == null)
            {
                tips = new ToolTip { OwnerDraw = true, AutoPopDelay = 20000 };
                tips.Draw += delegate(object s, DrawToolTipEventArgs e)
                {
                    Fill(e.Graphics, e.Bounds, Field);
                    Frame(e.Graphics, e.Bounds, Line);
                    TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, e.Bounds, Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                };
            }
            tips.SetToolTip(c, text);
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string ids);

        // Scroll bars to match (dark ones on a dark background).
        public static void Scrollbars(Control c)
        {
            EventHandler set = delegate
            {
                try { SetWindowTheme(c.Handle, Bright(Bg) < 128 ? "DarkMode_Explorer" : "Explorer", null); } catch (Exception) { }
            };
            if (c.IsHandleCreated) set(c, EventArgs.Empty); else c.HandleCreated += set;
        }
    }

    // <icons>
    // The small pictures on the buttons: Fluent UI System Icons, (c) Microsoft Corporation, MIT
    // licence (github.com/microsoft/fluentui-system-icons). Every icon has a SHAPE (one filled
    // outline on a 20-unit square, written as moves M, lines L, curves C and closes Z, so it can
    // be filled in any colour at any size with nothing but System.Drawing). Some also have a
    // PICTURE (Fluent's full-colour drawing, a 40 px PNG carried here as base64) or a TINT (the
    // name of one of this app's colours). Draw fills the shape in the colour given; DrawOwn
    // shows the icon in its own colours: the picture, else the shape in its tint.
    // This block is written by tools/appicons/mkicons.py: change it there.
    static class Icons
    {
        static readonly string[] Data = {
            "tick", "M 7.03 13.9 L 3.56 10 C 3.47 9.9 3.36 9.83 3.23 9.79 C 3.11 9.75 2.98 9.74 2.85 9.77 C 2.72 9.79 2.6 9.85 2.5 9.94 C 2.4 10.03 2.33 10.14 2.29 10.27 C 2.25 10.39 2.24 10.52 2.27 10.65 C 2.29 10.78 2.35 10.9 2.44 11 L 6.44 15.5 C 6.73 15.82 7.23 15.84 7.53 15.53 L 18.03 5.03 C 18.12 4.94 18.18 4.82 18.21 4.7 C 18.24 4.57 18.24 4.44 18.2 4.32 C 18.17 4.19 18.1 4.08 18.01 3.99 C 17.92 3.9 17.81 3.83 17.68 3.8 C 17.56 3.76 17.43 3.76 17.3 3.79 C 17.18 3.82 17.06 3.88 16.97 3.97 Z",
            "up", "M 5.8 13.9 C 5.65 13.9 5.5 13.87 5.37 13.8 C 5.23 13.73 5.12 13.64 5.02 13.52 C 4.93 13.41 4.86 13.27 4.83 13.12 C 4.8 12.98 4.8 12.83 4.83 12.68 C 4.86 12.53 4.93 12.4 5.02 12.28 L 8.83 7.56 C 8.97 7.38 9.15 7.24 9.35 7.15 C 9.55 7.05 9.78 7 10 7 C 10.22 7 10.45 7.05 10.65 7.15 C 10.85 7.24 11.03 7.38 11.17 7.56 L 14.98 12.28 C 15.08 12.4 15.14 12.53 15.18 12.68 C 15.21 12.83 15.21 12.98 15.18 13.13 C 15.15 13.28 15.08 13.41 14.99 13.53 C 14.89 13.65 14.77 13.75 14.64 13.81 C 14.5 13.88 14.35 13.91 14.2 13.91 Z",
            "down", "M 5.8 7 C 5.65 7 5.5 7.03 5.36 7.1 C 5.23 7.16 5.11 7.26 5.01 7.38 C 4.92 7.5 4.85 7.63 4.82 7.78 C 4.79 7.93 4.79 8.08 4.82 8.23 C 4.86 8.38 4.92 8.51 5.02 8.63 L 8.83 13.35 C 9.43 14.09 10.57 14.09 11.17 13.35 L 14.98 8.63 C 15.08 8.51 15.14 8.38 15.18 8.23 C 15.21 8.08 15.21 7.93 15.18 7.78 C 15.15 7.63 15.08 7.5 14.99 7.38 C 14.89 7.26 14.77 7.16 14.64 7.1 C 14.5 7.03 14.35 7 14.2 7 Z",
            "left", "M 13 14.2 C 13 14.35 12.97 14.5 12.9 14.64 C 12.84 14.77 12.74 14.89 12.62 14.99 C 12.5 15.08 12.37 15.15 12.22 15.18 C 12.07 15.21 11.92 15.21 11.77 15.18 C 11.62 15.14 11.49 15.08 11.37 14.98 L 6.65 11.17 C 6.47 11.03 6.33 10.85 6.24 10.65 C 6.14 10.45 6.09 10.22 6.09 10 C 6.09 9.78 6.14 9.55 6.24 9.35 C 6.33 9.15 6.47 8.97 6.65 8.83 L 11.37 5.02 C 11.49 4.92 11.62 4.86 11.77 4.82 C 11.92 4.79 12.07 4.79 12.22 4.82 C 12.37 4.85 12.5 4.92 12.62 5.01 C 12.74 5.11 12.84 5.23 12.9 5.36 C 12.97 5.5 13 5.65 13 5.8 Z",
            "right", "M 7 14.2 C 7 14.35 7.03 14.5 7.1 14.64 C 7.16 14.77 7.26 14.89 7.38 14.99 C 7.5 15.08 7.63 15.15 7.78 15.18 C 7.93 15.21 8.08 15.21 8.23 15.18 C 8.38 15.14 8.51 15.08 8.63 14.98 L 13.35 11.17 C 13.53 11.03 13.67 10.85 13.76 10.65 C 13.86 10.45 13.91 10.22 13.91 10 C 13.91 9.78 13.86 9.55 13.76 9.35 C 13.67 9.15 13.53 8.97 13.35 8.83 L 8.63 5.02 C 8.51 4.92 8.38 4.86 8.23 4.82 C 8.08 4.79 7.93 4.79 7.78 4.82 C 7.63 4.85 7.5 4.92 7.38 5.01 C 7.26 5.11 7.16 5.23 7.1 5.36 C 7.03 5.5 7 5.65 7 5.8 Z",
            "edit", "M 12.92 2.87 C 13.29 2.5 13.75 2.24 14.25 2.1 C 14.76 1.97 15.29 1.97 15.79 2.1 C 16.3 2.24 16.76 2.51 17.12 2.88 C 17.49 3.24 17.76 3.7 17.89 4.21 C 18.03 4.71 18.03 5.24 17.89 5.75 C 17.76 6.25 17.49 6.71 17.12 7.08 L 16.46 7.75 L 12.26 3.55 Z M 11.54 4.25 L 3.54 12.25 C 3.21 12.58 3 12.98 2.89 13.45 L 2.01 17.39 C 1.99 17.47 1.99 17.56 2.02 17.64 C 2.04 17.72 2.08 17.8 2.14 17.86 C 2.2 17.92 2.28 17.96 2.36 17.98 C 2.44 18.01 2.53 18.01 2.61 17.99 L 6.53 17.12 C 7.01 17.01 7.42 16.79 7.77 16.44 L 15.75 8.46 Z",
            "delete", "M 8.5 4 L 11.5 4 C 11.5 3.74 11.43 3.48 11.3 3.25 C 11.17 3.02 10.98 2.83 10.75 2.7 C 10.52 2.57 10.26 2.5 10 2.5 C 9.74 2.5 9.48 2.57 9.25 2.7 C 9.02 2.83 8.83 3.02 8.7 3.25 C 8.57 3.48 8.5 3.74 8.5 4 M 7.5 4 C 7.5 3.56 7.62 3.13 7.83 2.75 C 8.05 2.37 8.37 2.05 8.75 1.83 C 9.13 1.62 9.56 1.5 10 1.5 C 10.44 1.5 10.87 1.62 11.25 1.83 C 11.63 2.05 11.95 2.37 12.17 2.75 C 12.38 3.13 12.5 3.56 12.5 4 L 17.5 4 C 17.59 4 17.67 4.02 17.75 4.07 C 17.83 4.11 17.89 4.17 17.93 4.25 C 17.98 4.33 18 4.41 18 4.5 C 18 4.59 17.98 4.67 17.93 4.75 C 17.89 4.83 17.83 4.89 17.75 4.93 C 17.67 4.98 17.59 5 17.5 5 L 16.45 5 L 15.25 15.34 C 15.19 15.82 15.02 16.29 14.75 16.69 C 14.47 17.1 14.1 17.42 13.67 17.65 C 13.24 17.88 12.76 18 12.27 18 L 7.73 18 C 7.24 18 6.76 17.88 6.33 17.65 C 5.9 17.42 5.53 17.1 5.25 16.69 C 4.98 16.29 4.81 15.82 4.75 15.34 L 3.55 5 L 2.5 5 C 2.41 5 2.33 4.98 2.25 4.93 C 2.17 4.89 2.11 4.83 2.07 4.75 C 2.02 4.67 2 4.59 2 4.5 C 2 4.41 2.02 4.33 2.07 4.25 C 2.11 4.17 2.17 4.11 2.25 4.07 C 2.33 4.02 2.41 4 2.5 4 Z M 9 8 C 9 7.91 8.98 7.83 8.93 7.75 C 8.89 7.67 8.83 7.61 8.75 7.57 C 8.67 7.52 8.59 7.5 8.5 7.5 C 8.41 7.5 8.33 7.52 8.25 7.57 C 8.17 7.61 8.11 7.67 8.07 7.75 C 8.02 7.83 8 7.91 8 8 L 8 14 C 8 14.09 8.02 14.17 8.07 14.25 C 8.11 14.33 8.17 14.39 8.25 14.43 C 8.33 14.48 8.41 14.5 8.5 14.5 C 8.59 14.5 8.67 14.48 8.75 14.43 C 8.83 14.39 8.89 14.33 8.93 14.25 C 8.98 14.17 9 14.09 9 14 Z M 11.5 7.5 C 11.41 7.5 11.33 7.52 11.25 7.57 C 11.17 7.61 11.11 7.67 11.07 7.75 C 11.02 7.83 11 7.91 11 8 L 11 14 C 11 14.09 11.02 14.17 11.07 14.25 C 11.11 14.33 11.17 14.39 11.25 14.43 C 11.33 14.48 11.41 14.5 11.5 14.5 C 11.59 14.5 11.67 14.48 11.75 14.43 C 11.83 14.39 11.89 14.33 11.93 14.25 C 11.98 14.17 12 14.09 12 14 L 12 8 C 12 7.91 11.98 7.83 11.93 7.75 C 11.89 7.67 11.83 7.61 11.75 7.57 C 11.67 7.52 11.59 7.5 11.5 7.5",
            "add", "M 18 10 C 18 11.4 17.63 12.78 16.93 14 C 16.23 15.22 15.22 16.23 14 16.93 C 12.78 17.63 11.4 18 10 18 C 8.6 18 7.22 17.63 6 16.93 C 4.78 16.23 3.77 15.22 3.07 14 C 2.37 12.78 2 11.4 2 10 C 2 8.6 2.37 7.22 3.07 6 C 3.77 4.78 4.78 3.77 6 3.07 C 7.22 2.37 8.6 2 10 2 C 11.4 2 12.78 2.37 14 3.07 C 15.22 3.77 16.23 4.78 16.93 6 C 17.63 7.22 18 8.6 18 10 M 6 10 C 6 10.28 6.22 10.5 6.5 10.5 L 9.5 10.5 L 9.5 13.5 C 9.5 13.59 9.52 13.67 9.57 13.75 C 9.61 13.83 9.67 13.89 9.75 13.93 C 9.83 13.98 9.91 14 10 14 C 10.09 14 10.17 13.98 10.25 13.93 C 10.33 13.89 10.39 13.83 10.43 13.75 C 10.48 13.67 10.5 13.59 10.5 13.5 L 10.5 10.5 L 13.5 10.5 C 13.59 10.5 13.67 10.48 13.75 10.43 C 13.83 10.39 13.89 10.33 13.93 10.25 C 13.98 10.17 14 10.09 14 10 C 14 9.91 13.98 9.83 13.93 9.75 C 13.89 9.67 13.83 9.61 13.75 9.57 C 13.67 9.52 13.59 9.5 13.5 9.5 L 10.5 9.5 L 10.5 6.5 C 10.5 6.41 10.48 6.33 10.43 6.25 C 10.39 6.17 10.33 6.11 10.25 6.07 C 10.17 6.02 10.09 6 10 6 C 9.91 6 9.83 6.02 9.75 6.07 C 9.67 6.11 9.61 6.17 9.57 6.25 C 9.52 6.33 9.5 6.41 9.5 6.5 L 9.5 9.5 L 6.5 9.5 C 6.41 9.5 6.33 9.52 6.25 9.57 C 6.17 9.61 6.11 9.67 6.07 9.75 C 6.02 9.83 6 9.91 6 10",
            "refresh", "M 10 18 C 8.6 18 7.22 17.63 6 16.93 C 4.78 16.23 3.77 15.22 3.07 14 C 2.37 12.78 2 11.4 2 10 C 2 8.6 2.37 7.22 3.07 6 C 3.77 4.78 4.78 3.77 6 3.07 C 7.22 2.37 8.6 2 10 2 C 11.4 2 12.78 2.37 14 3.07 C 15.22 3.77 16.23 4.78 16.93 6 C 17.63 7.22 18 8.6 18 10 C 18 11.4 17.63 12.78 16.93 14 C 16.23 15.22 15.22 16.23 14 16.93 C 12.78 17.63 11.4 18 10 18 M 13.5 10 C 13.59 10 13.67 9.98 13.75 9.93 C 13.83 9.89 13.89 9.83 13.93 9.75 C 13.98 9.67 14 9.59 14 9.5 L 14 7.5 C 14 7.41 13.98 7.33 13.93 7.25 C 13.89 7.17 13.83 7.11 13.75 7.07 C 13.67 7.02 13.59 7 13.5 7 C 13.41 7 13.33 7.02 13.25 7.07 C 13.17 7.11 13.11 7.17 13.07 7.25 C 13.02 7.33 13 7.41 13 7.5 L 13 8.2 C 12.72 7.73 12.33 7.34 11.87 7.05 C 11.4 6.75 10.88 6.58 10.33 6.52 C 9.79 6.47 9.24 6.55 8.73 6.75 C 8.22 6.95 7.77 7.26 7.4 7.67 C 7.34 7.72 7.29 7.79 7.26 7.87 C 7.23 7.94 7.22 8.02 7.23 8.11 C 7.24 8.19 7.27 8.26 7.31 8.33 C 7.36 8.4 7.42 8.45 7.49 8.49 C 7.57 8.53 7.65 8.55 7.73 8.55 C 7.81 8.55 7.89 8.53 7.96 8.49 C 8.03 8.45 8.09 8.4 8.14 8.33 C 8.42 8.02 8.77 7.78 9.17 7.64 C 9.56 7.5 9.98 7.47 10.4 7.53 C 10.81 7.6 11.2 7.77 11.53 8.03 C 11.86 8.28 12.12 8.62 12.29 9 L 11.5 9 C 11.41 9 11.33 9.02 11.25 9.07 C 11.17 9.11 11.11 9.17 11.07 9.25 C 11.02 9.33 11 9.41 11 9.5 C 11 9.59 11.02 9.67 11.07 9.75 C 11.11 9.83 11.17 9.89 11.25 9.93 C 11.33 9.98 11.41 10 11.5 10 Z M 6 10.5 L 6 12.5 C 6 12.59 6.02 12.67 6.07 12.75 C 6.11 12.83 6.17 12.89 6.25 12.93 C 6.33 12.98 6.41 13 6.5 13 C 6.59 13 6.67 12.98 6.75 12.93 C 6.83 12.89 6.89 12.83 6.93 12.75 C 6.98 12.67 7 12.59 7 12.5 L 7 11.8 C 7.28 12.27 7.67 12.66 8.13 12.95 C 8.6 13.25 9.12 13.42 9.67 13.48 C 10.21 13.53 10.76 13.45 11.27 13.25 C 11.78 13.05 12.23 12.74 12.6 12.33 C 12.65 12.26 12.67 12.19 12.68 12.11 C 12.69 12.03 12.68 11.95 12.65 11.87 C 12.63 11.8 12.58 11.73 12.52 11.68 C 12.46 11.62 12.39 11.58 12.31 11.56 C 12.23 11.54 12.15 11.54 12.07 11.56 C 11.99 11.58 11.92 11.62 11.86 11.67 C 11.58 11.98 11.23 12.22 10.83 12.36 C 10.44 12.5 10.02 12.53 9.6 12.47 C 9.19 12.4 8.8 12.23 8.47 11.97 C 8.14 11.72 7.88 11.38 7.71 11 L 8.5 11 C 8.59 11 8.67 10.98 8.75 10.93 C 8.83 10.89 8.89 10.83 8.93 10.75 C 8.98 10.67 9 10.59 9 10.5 C 9 10.41 8.98 10.33 8.93 10.25 C 8.89 10.17 8.83 10.11 8.75 10.07 C 8.67 10.02 8.59 10 8.5 10 L 6.5 10 C 6.41 10 6.33 10.02 6.25 10.07 C 6.17 10.11 6.11 10.17 6.07 10.25 C 6.02 10.33 6 10.41 6 10.5",
            "update", "M 9.89 3.75 C 8.85 3.77 7.83 4.04 6.92 4.56 C 6.02 5.07 5.25 5.8 4.7 6.68 C 4.15 7.56 3.82 8.56 3.76 9.6 C 3.69 10.64 3.89 11.68 4.32 12.62 C 4.76 13.57 5.43 14.39 6.26 15.01 C 6.37 15.09 6.45 15.19 6.5 15.32 C 6.55 15.44 6.57 15.57 6.55 15.7 C 6.54 15.83 6.49 15.95 6.41 16.06 C 6.33 16.17 6.23 16.25 6.1 16.3 C 5.98 16.35 5.85 16.37 5.72 16.35 C 5.59 16.34 5.47 16.29 5.36 16.21 C 5.07 15.98 4.79 15.74 4.52 15.48 C 3.69 14.65 3.06 13.63 2.67 12.52 C 2.29 11.4 2.17 10.22 2.31 9.05 C 2.46 7.88 2.87 6.76 3.51 5.77 C 4.16 4.78 5.02 3.95 6.03 3.35 C 7.04 2.75 8.18 2.38 9.35 2.28 L 8.76 1.69 C 8.67 1.6 8.61 1.48 8.58 1.36 C 8.55 1.23 8.55 1.1 8.59 0.98 C 8.62 0.85 8.69 0.74 8.78 0.65 C 8.87 0.56 8.98 0.49 9.11 0.46 C 9.23 0.42 9.36 0.42 9.49 0.45 C 9.61 0.48 9.73 0.54 9.82 0.63 L 11.94 2.75 C 12.24 3.05 12.24 3.52 11.94 3.81 L 9.82 5.93 C 9.73 6.02 9.61 6.08 9.49 6.11 C 9.36 6.14 9.23 6.14 9.11 6.1 C 8.98 6.07 8.87 6 8.78 5.91 C 8.69 5.82 8.62 5.71 8.59 5.58 C 8.55 5.46 8.55 5.33 8.58 5.2 C 8.61 5.08 8.67 4.96 8.76 4.87 Z M 10.11 16.25 C 11.15 16.23 12.17 15.96 13.08 15.44 C 13.98 14.93 14.75 14.2 15.3 13.32 C 15.85 12.44 16.18 11.44 16.24 10.4 C 16.31 9.36 16.11 8.32 15.68 7.38 C 15.24 6.43 14.57 5.61 13.74 4.99 C 13.63 4.91 13.55 4.81 13.5 4.68 C 13.45 4.56 13.43 4.43 13.45 4.3 C 13.46 4.17 13.51 4.05 13.59 3.94 C 13.67 3.83 13.77 3.75 13.9 3.7 C 14.02 3.65 14.15 3.63 14.28 3.65 C 14.41 3.66 14.53 3.71 14.64 3.79 C 14.93 4.01 15.21 4.25 15.48 4.52 C 16.31 5.35 16.94 6.37 17.33 7.48 C 17.71 8.6 17.83 9.78 17.69 10.95 C 17.54 12.12 17.13 13.24 16.49 14.23 C 15.84 15.22 14.98 16.05 13.97 16.65 C 12.96 17.25 11.82 17.62 10.65 17.72 L 11.24 18.31 C 11.32 18.39 11.39 18.49 11.43 18.59 C 11.47 18.7 11.49 18.82 11.48 18.93 C 11.46 19.05 11.43 19.16 11.37 19.25 C 11.3 19.35 11.22 19.43 11.12 19.5 C 11.03 19.56 10.92 19.59 10.8 19.61 C 10.69 19.62 10.57 19.6 10.46 19.56 C 10.36 19.52 10.26 19.45 10.18 19.37 L 8.06 17.25 C 7.97 17.16 7.9 17.04 7.87 16.91 C 7.83 16.79 7.83 16.65 7.87 16.53 C 7.9 16.4 7.97 16.28 8.06 16.19 L 10.18 14.06 C 10.27 13.97 10.39 13.9 10.52 13.87 C 10.65 13.83 10.78 13.83 10.91 13.87 C 11.04 13.9 11.15 13.97 11.25 14.06 C 11.34 14.16 11.4 14.28 11.44 14.4 C 11.47 14.53 11.47 14.67 11.44 14.79 C 11.4 14.92 11.33 15.04 11.24 15.13 Z",
            "reset", "M 6.03 2.47 C 6.33 2.77 6.33 3.24 6.03 3.53 L 4.81 4.75 L 11 4.75 C 12.1 4.75 13.17 5.04 14.12 5.59 C 15.08 6.14 15.86 6.92 16.41 7.87 C 16.96 8.83 17.25 9.9 17.25 11 C 17.25 12.1 16.96 13.17 16.41 14.12 C 15.86 15.08 15.08 15.86 14.13 16.41 C 13.17 16.96 12.1 17.25 11 17.25 C 9.9 17.25 8.83 16.96 7.88 16.41 C 6.92 15.86 6.14 15.08 5.59 14.13 C 5.04 13.17 4.75 12.1 4.75 11 C 4.75 10.87 4.78 10.74 4.85 10.62 C 4.92 10.51 5.01 10.42 5.12 10.35 C 5.24 10.28 5.37 10.25 5.5 10.25 C 5.63 10.25 5.76 10.28 5.88 10.35 C 5.99 10.42 6.08 10.51 6.15 10.62 C 6.22 10.74 6.25 10.87 6.25 11 C 6.25 11.83 6.47 12.65 6.89 13.38 C 7.3 14.1 7.9 14.7 8.62 15.11 C 9.35 15.53 10.17 15.75 11 15.75 C 11.83 15.75 12.65 15.53 13.37 15.11 C 14.1 14.7 14.7 14.1 15.11 13.38 C 15.53 12.65 15.75 11.83 15.75 11 C 15.75 10.17 15.53 9.35 15.11 8.63 C 14.7 7.9 14.1 7.3 13.38 6.89 C 12.65 6.47 11.83 6.25 11 6.25 L 4.81 6.25 L 6.03 7.47 C 6.12 7.56 6.18 7.68 6.21 7.8 C 6.24 7.93 6.24 8.06 6.2 8.18 C 6.17 8.31 6.1 8.42 6.01 8.51 C 5.92 8.6 5.81 8.67 5.68 8.7 C 5.56 8.74 5.43 8.74 5.3 8.71 C 5.18 8.68 5.06 8.62 4.97 8.53 L 2.47 6.03 C 2.38 5.94 2.31 5.82 2.28 5.69 C 2.24 5.57 2.24 5.43 2.28 5.31 C 2.31 5.18 2.38 5.06 2.47 4.97 L 4.97 2.47 C 5.27 2.17 5.74 2.17 6.03 2.47",
            "settings", "M 1.91 7.38 C 2.28 6.24 2.89 5.19 3.7 4.3 C 3.74 4.25 3.8 4.21 3.86 4.19 C 3.92 4.16 3.98 4.14 4.05 4.14 C 4.11 4.14 4.18 4.15 4.24 4.17 L 6.16 4.85 C 6.3 4.9 6.44 4.92 6.59 4.9 C 6.73 4.89 6.87 4.85 7 4.77 C 7.12 4.7 7.23 4.6 7.31 4.49 C 7.4 4.37 7.45 4.23 7.48 4.09 L 7.84 2.09 C 7.85 2.02 7.88 1.96 7.91 1.91 C 7.95 1.85 8 1.8 8.06 1.76 C 8.11 1.73 8.17 1.7 8.24 1.69 C 9.41 1.45 10.62 1.45 11.79 1.69 C 12 1.74 12.13 1.88 12.17 2.09 L 12.54 4.09 C 12.57 4.23 12.62 4.37 12.71 4.49 C 12.79 4.6 12.9 4.7 13.02 4.77 C 13.15 4.85 13.29 4.89 13.43 4.9 C 13.58 4.92 13.72 4.9 13.86 4.85 L 15.78 4.17 C 15.84 4.15 15.91 4.14 15.97 4.14 C 16.04 4.14 16.1 4.16 16.16 4.19 C 16.22 4.21 16.28 4.25 16.32 4.3 C 17.12 5.19 17.73 6.24 18.1 7.38 C 18.15 7.59 18.1 7.77 17.95 7.92 L 16.39 9.24 C 16.28 9.33 16.19 9.45 16.13 9.58 C 16.07 9.71 16.04 9.86 16.04 10 C 16.04 10.14 16.07 10.29 16.13 10.42 C 16.19 10.55 16.28 10.67 16.39 10.76 L 17.95 12.08 C 18 12.12 18.04 12.18 18.07 12.23 C 18.1 12.29 18.12 12.36 18.12 12.42 C 18.13 12.49 18.12 12.56 18.1 12.62 C 17.73 13.76 17.12 14.81 16.32 15.7 C 16.28 15.75 16.22 15.79 16.16 15.81 C 16.1 15.84 16.04 15.86 15.97 15.86 C 15.91 15.86 15.84 15.85 15.78 15.83 L 13.86 15.15 C 13.72 15.1 13.58 15.08 13.43 15.1 C 13.29 15.11 13.15 15.15 13.02 15.23 C 12.9 15.3 12.79 15.4 12.71 15.51 C 12.62 15.63 12.57 15.77 12.54 15.91 L 12.17 17.91 C 12.16 17.97 12.13 18.04 12.1 18.09 C 12.07 18.15 12.02 18.19 11.97 18.23 C 11.91 18.27 11.85 18.3 11.79 18.31 C 10.62 18.56 9.4 18.56 8.23 18.31 C 8.17 18.3 8.1 18.27 8.05 18.23 C 7.99 18.2 7.95 18.15 7.91 18.09 C 7.88 18.04 7.85 17.98 7.84 17.91 L 7.48 15.91 C 7.45 15.77 7.4 15.63 7.31 15.51 C 7.23 15.4 7.12 15.3 7 15.23 C 6.87 15.15 6.73 15.11 6.59 15.1 C 6.44 15.08 6.3 15.1 6.16 15.15 L 4.24 15.83 C 4.18 15.85 4.11 15.86 4.05 15.86 C 3.98 15.86 3.92 15.84 3.86 15.81 C 3.8 15.79 3.74 15.75 3.7 15.7 C 2.9 14.81 2.29 13.76 1.92 12.62 C 1.9 12.56 1.89 12.49 1.9 12.42 C 1.9 12.36 1.92 12.29 1.95 12.23 C 1.98 12.18 2.02 12.12 2.07 12.08 L 3.63 10.76 C 3.74 10.67 3.83 10.55 3.89 10.42 C 3.95 10.29 3.98 10.14 3.98 10 C 3.98 9.86 3.95 9.71 3.89 9.58 C 3.83 9.45 3.74 9.33 3.63 9.24 L 2.06 7.92 C 2.01 7.88 1.97 7.82 1.94 7.77 C 1.91 7.71 1.89 7.64 1.89 7.58 C 1.88 7.51 1.89 7.44 1.91 7.38 M 8 10 C 8 10.35 8.09 10.7 8.27 11 C 8.44 11.3 8.7 11.56 9 11.73 C 9.3 11.91 9.65 12 10 12 C 10.35 12 10.7 11.91 11 11.73 C 11.3 11.56 11.56 11.3 11.73 11 C 11.91 10.7 12 10.35 12 10 C 12 9.65 11.91 9.3 11.73 9 C 11.56 8.7 11.3 8.44 11 8.27 C 10.7 8.09 10.35 8 10 8 C 9.65 8 9.3 8.09 9 8.27 C 8.7 8.44 8.44 8.7 8.27 9 C 8.09 9.3 8 9.65 8 10",
            "look", "M 10 4.5 L 10 2 L 5.5 2 C 5.41 2 5.33 2.02 5.25 2.07 C 5.17 2.11 5.11 2.17 5.07 2.25 C 5.02 2.33 5 2.41 5 2.5 L 5 9 L 15 9 L 15 2.5 C 15 2.41 14.98 2.33 14.93 2.25 C 14.89 2.17 14.83 2.11 14.75 2.07 C 14.67 2.02 14.59 2 14.5 2 L 13 2 L 13 5.5 C 13 5.59 12.98 5.67 12.93 5.75 C 12.89 5.83 12.83 5.89 12.75 5.93 C 12.67 5.98 12.59 6 12.5 6 C 12.41 6 12.33 5.98 12.25 5.93 C 12.17 5.89 12.11 5.83 12.07 5.75 C 12.02 5.67 12 5.59 12 5.5 L 12 2 L 11 2 L 11 4.5 C 11 4.59 10.98 4.67 10.93 4.75 C 10.89 4.83 10.83 4.89 10.75 4.93 C 10.67 4.98 10.59 5 10.5 5 C 10.41 5 10.33 4.98 10.25 4.93 C 10.17 4.89 10.11 4.83 10.07 4.75 C 10.02 4.67 10 4.59 10 4.5 M 15 10 L 5 10 L 5 11 C 5 12.1 5.9 13 7 13 L 8.5 13 L 8.5 16.5 C 8.5 16.76 8.57 17.02 8.7 17.25 C 8.83 17.48 9.02 17.67 9.25 17.8 C 9.48 17.93 9.74 18 10 18 C 10.26 18 10.52 17.93 10.75 17.8 C 10.98 17.67 11.17 17.48 11.3 17.25 C 11.43 17.02 11.5 16.76 11.5 16.5 L 11.5 13 L 13 13 C 13.35 13 13.7 12.91 14 12.73 C 14.3 12.56 14.56 12.3 14.73 12 C 14.91 11.7 15 11.35 15 11 Z",
            "grid", "M 7.5 11 C 8.33 11 9 11.67 9 12.5 L 9 16.5 C 9 17.33 8.33 18 7.5 18 L 3.5 18 C 3.24 18 2.98 17.93 2.75 17.8 C 2.52 17.67 2.33 17.48 2.2 17.25 C 2.07 17.02 2 16.76 2 16.5 L 2 12.5 C 2 11.67 2.67 11 3.5 11 Z M 16.5 11 C 17.33 11 18 11.67 18 12.5 L 18 16.5 C 18 17.33 17.33 18 16.5 18 L 12.5 18 C 12.24 18 11.98 17.93 11.75 17.8 C 11.52 17.67 11.33 17.48 11.2 17.25 C 11.07 17.02 11 16.76 11 16.5 L 11 12.5 C 11 11.67 11.67 11 12.5 11 Z M 7.5 2 C 8.33 2 9 2.67 9 3.5 L 9 7.5 C 9 8.33 8.33 9 7.5 9 L 3.5 9 C 3.24 9 2.98 8.93 2.75 8.8 C 2.52 8.67 2.33 8.48 2.2 8.25 C 2.07 8.02 2 7.76 2 7.5 L 2 3.5 C 2 2.67 2.67 2 3.5 2 Z M 16.5 2 C 17.33 2 18 2.67 18 3.5 L 18 7.5 C 18 8.33 17.33 9 16.5 9 L 12.5 9 C 12.24 9 11.98 8.93 11.75 8.8 C 11.52 8.67 11.33 8.48 11.2 8.25 C 11.07 8.02 11 7.76 11 7.5 L 11 3.5 C 11 2.67 11.67 2 12.5 2 Z",
            "wrench", "M 13.5 2 C 12.84 2 12.18 2.15 11.58 2.43 C 10.98 2.71 10.45 3.12 10.03 3.64 C 9.6 4.15 9.3 4.75 9.14 5.39 C 8.97 6.04 8.95 6.71 9.08 7.36 L 2.66 14.02 C 2.39 14.32 2.2 14.68 2.11 15.08 C 2.02 15.47 2.03 15.88 2.14 16.27 C 2.26 16.66 2.47 17.01 2.76 17.29 C 3.04 17.58 3.4 17.78 3.79 17.88 C 4.18 17.99 4.59 17.99 4.98 17.89 C 5.38 17.8 5.74 17.6 6.03 17.32 L 12.4 10.86 C 13.15 11.05 13.93 11.04 14.68 10.84 C 15.42 10.64 16.1 10.25 16.65 9.71 C 17.2 9.18 17.61 8.5 17.82 7.76 C 18.04 7.02 18.06 6.24 17.89 5.49 C 17.87 5.42 17.84 5.36 17.8 5.3 C 17.76 5.24 17.7 5.2 17.64 5.16 C 17.58 5.13 17.51 5.11 17.44 5.11 C 17.37 5.1 17.29 5.11 17.23 5.14 C 17.16 5.16 17.1 5.2 17.05 5.25 L 14.5 7.79 L 12.2 5.5 L 14.75 2.95 C 14.8 2.9 14.84 2.84 14.86 2.77 C 14.89 2.71 14.9 2.63 14.89 2.56 C 14.89 2.49 14.87 2.42 14.84 2.36 C 14.8 2.3 14.76 2.24 14.7 2.2 C 14.64 2.16 14.58 2.13 14.51 2.11 C 14.18 2.04 13.85 2 13.51 2",
            "shield", "M 9.72 2.08 C 9.77 2.04 9.84 2.02 9.9 2 C 9.97 1.99 10.03 1.99 10.1 2 C 10.16 2.02 10.23 2.04 10.28 2.08 C 12.21 3.37 14.31 4.18 16.58 4.51 C 16.66 4.52 16.73 4.55 16.79 4.6 C 16.86 4.65 16.91 4.71 16.94 4.77 C 16.98 4.84 17 4.92 17 5 L 17 9.5 C 17 13.4 14.7 16.23 10.18 17.97 C 10.12 17.99 10.06 18 10 18 C 9.94 18 9.88 17.99 9.82 17.97 C 5.31 16.23 3 13.39 3 9.5 L 3 5 C 3 4.92 3.02 4.84 3.05 4.77 C 3.09 4.7 3.14 4.64 3.21 4.59 C 3.27 4.54 3.35 4.51 3.43 4.5 C 5.69 4.18 7.84 3.35 9.73 2.08",
            "camera", "M 7 10 C 7 9.47 7.14 8.96 7.4 8.5 C 7.67 8.04 8.04 7.67 8.5 7.4 C 8.96 7.14 9.47 7 10 7 C 10.53 7 11.04 7.14 11.5 7.4 C 11.96 7.67 12.33 8.04 12.6 8.5 C 12.86 8.96 13 9.47 13 10 C 13 10.53 12.86 11.04 12.6 11.5 C 12.33 11.96 11.96 12.33 11.5 12.6 C 11.04 12.86 10.53 13 10 13 C 9.47 13 8.96 12.86 8.5 12.6 C 8.04 12.33 7.67 11.96 7.4 11.5 C 7.14 11.04 7 10.53 7 10 M 6.78 2.83 C 7.04 2.32 7.56 2 8.12 2 L 11.89 2 C 12.46 2 12.98 2.32 13.23 2.83 L 13.81 4 L 15.51 4 C 15.95 4 16.38 4.12 16.76 4.34 C 17.13 4.56 17.45 4.87 17.67 5.25 C 17.89 5.63 18 6.06 18 6.5 L 18 14.5 C 18 14.94 17.88 15.37 17.67 15.75 C 17.45 16.13 17.13 16.45 16.75 16.67 C 16.37 16.88 15.94 17 15.5 17 L 4.5 17 C 4.06 17 3.63 16.88 3.25 16.67 C 2.87 16.45 2.55 16.13 2.33 15.75 C 2.12 15.37 2 14.94 2 14.5 L 2 6.5 C 2 6.06 2.12 5.63 2.33 5.25 C 2.55 4.87 2.87 4.55 3.25 4.33 C 3.63 4.12 4.06 4 4.5 4 L 6.18 4 Z M 10 6 C 9.3 6 8.61 6.18 8 6.54 C 7.39 6.89 6.89 7.39 6.54 8 C 6.18 8.61 6 9.3 6 10 C 6 10.7 6.18 11.39 6.54 12 C 6.89 12.61 7.39 13.11 8 13.46 C 8.61 13.82 9.3 14 10 14 C 10.7 14 11.39 13.82 12 13.46 C 12.61 13.11 13.11 12.61 13.46 12 C 13.82 11.39 14 10.7 14 10 C 14 9.3 13.82 8.61 13.46 8 C 13.11 7.39 12.61 6.89 12 6.54 C 11.39 6.18 10.7 6 10 6",
            "keyboard", "M 3.5 4 C 2.67 4 2 4.67 2 5.5 L 2 13.5 C 2 14.33 2.67 15 3.5 15 L 16.5 15 C 17.33 15 18 14.33 18 13.5 L 18 5.5 C 18 4.67 17.33 4 16.5 4 Z M 6.25 7.25 C 6.25 7.38 6.22 7.51 6.15 7.62 C 6.08 7.74 5.99 7.83 5.88 7.9 C 5.76 7.97 5.63 8 5.5 8 C 5.37 8 5.24 7.97 5.12 7.9 C 5.01 7.83 4.92 7.74 4.85 7.62 C 4.78 7.51 4.75 7.38 4.75 7.25 C 4.75 7.12 4.78 6.99 4.85 6.88 C 4.92 6.76 5.01 6.67 5.12 6.6 C 5.24 6.53 5.37 6.5 5.5 6.5 C 5.63 6.5 5.76 6.53 5.88 6.6 C 5.99 6.67 6.08 6.76 6.15 6.88 C 6.22 6.99 6.25 7.12 6.25 7.25 M 12.25 7.25 C 12.25 7.38 12.22 7.51 12.15 7.62 C 12.08 7.74 11.99 7.83 11.88 7.9 C 11.76 7.97 11.63 8 11.5 8 C 11.37 8 11.24 7.97 11.12 7.9 C 11.01 7.83 10.92 7.74 10.85 7.62 C 10.78 7.51 10.75 7.38 10.75 7.25 C 10.75 7.12 10.78 6.99 10.85 6.88 C 10.92 6.76 11.01 6.67 11.12 6.6 C 11.24 6.53 11.37 6.5 11.5 6.5 C 11.63 6.5 11.76 6.53 11.88 6.6 C 11.99 6.67 12.08 6.76 12.15 6.88 C 12.22 6.99 12.25 7.12 12.25 7.25 M 5 12.5 C 5 12.22 5.22 12 5.5 12 L 14.5 12 C 14.59 12 14.67 12.02 14.75 12.07 C 14.83 12.11 14.89 12.17 14.93 12.25 C 14.98 12.33 15 12.41 15 12.5 C 15 12.59 14.98 12.67 14.93 12.75 C 14.89 12.83 14.83 12.89 14.75 12.93 C 14.67 12.98 14.59 13 14.5 13 L 5.5 13 C 5.41 13 5.33 12.98 5.25 12.93 C 5.17 12.89 5.11 12.83 5.07 12.75 C 5.02 12.67 5 12.59 5 12.5 M 14.5 8 C 14.37 8 14.24 7.97 14.12 7.9 C 14.01 7.83 13.92 7.74 13.85 7.62 C 13.78 7.51 13.75 7.38 13.75 7.25 C 13.75 7.12 13.78 6.99 13.85 6.88 C 13.92 6.76 14.01 6.67 14.12 6.6 C 14.24 6.53 14.37 6.5 14.5 6.5 C 14.63 6.5 14.76 6.53 14.88 6.6 C 14.99 6.67 15.08 6.76 15.15 6.88 C 15.22 6.99 15.25 7.12 15.25 7.25 C 15.25 7.38 15.22 7.51 15.15 7.62 C 15.08 7.74 14.99 7.83 14.88 7.9 C 14.76 7.97 14.63 8 14.5 8 M 7 10.5 C 6.87 10.5 6.74 10.47 6.62 10.4 C 6.51 10.33 6.42 10.24 6.35 10.12 C 6.28 10.01 6.25 9.88 6.25 9.75 C 6.25 9.62 6.28 9.49 6.35 9.38 C 6.42 9.26 6.51 9.17 6.62 9.1 C 6.74 9.03 6.87 9 7 9 C 7.13 9 7.26 9.03 7.38 9.1 C 7.49 9.17 7.58 9.26 7.65 9.38 C 7.72 9.49 7.75 9.62 7.75 9.75 C 7.75 9.88 7.72 10.01 7.65 10.12 C 7.58 10.24 7.49 10.33 7.38 10.4 C 7.26 10.47 7.13 10.5 7 10.5 M 10.75 9.75 C 10.75 9.88 10.72 10.01 10.65 10.12 C 10.58 10.24 10.49 10.33 10.38 10.4 C 10.26 10.47 10.13 10.5 10 10.5 C 9.87 10.5 9.74 10.47 9.62 10.4 C 9.51 10.33 9.42 10.24 9.35 10.12 C 9.28 10.01 9.25 9.88 9.25 9.75 C 9.25 9.62 9.28 9.49 9.35 9.38 C 9.42 9.26 9.51 9.17 9.62 9.1 C 9.74 9.03 9.87 9 10 9 C 10.13 9 10.26 9.03 10.38 9.1 C 10.49 9.17 10.58 9.26 10.65 9.38 C 10.72 9.49 10.75 9.62 10.75 9.75 M 13.01 10.5 C 12.9 10.5 12.79 10.48 12.68 10.43 C 12.58 10.38 12.49 10.31 12.42 10.22 C 12.35 10.13 12.3 10.03 12.27 9.92 C 12.25 9.81 12.25 9.7 12.27 9.59 C 12.3 9.48 12.35 9.37 12.42 9.29 C 12.49 9.2 12.57 9.13 12.68 9.08 C 12.78 9.03 12.89 9 13 9 C 13.13 9 13.26 9.03 13.38 9.1 C 13.49 9.17 13.58 9.26 13.65 9.38 C 13.72 9.49 13.75 9.62 13.75 9.75 C 13.75 9.88 13.72 10.01 13.65 10.12 C 13.58 10.24 13.49 10.33 13.38 10.4 C 13.26 10.47 13.13 10.5 13 10.5 M 9.25 7.25 C 9.25 7.38 9.22 7.51 9.15 7.62 C 9.08 7.74 8.99 7.83 8.88 7.9 C 8.76 7.97 8.63 8 8.5 8 C 8.37 8 8.24 7.97 8.12 7.9 C 8.01 7.83 7.92 7.74 7.85 7.62 C 7.78 7.51 7.75 7.38 7.75 7.25 C 7.75 7.12 7.78 6.99 7.85 6.88 C 7.92 6.76 8.01 6.67 8.12 6.6 C 8.24 6.53 8.37 6.5 8.5 6.5 C 8.63 6.5 8.76 6.53 8.88 6.6 C 8.99 6.67 9.08 6.76 9.15 6.88 C 9.22 6.99 9.25 7.12 9.25 7.25",
            "star", "M 9.1 2.9 C 9.17 2.77 9.26 2.65 9.38 2.55 C 9.49 2.46 9.63 2.39 9.78 2.36 C 9.92 2.33 10.08 2.33 10.22 2.36 C 10.37 2.39 10.51 2.46 10.62 2.55 C 10.74 2.65 10.83 2.77 10.9 2.9 L 12.83 6.81 L 17.14 7.44 C 17.29 7.46 17.43 7.52 17.55 7.6 C 17.67 7.68 17.78 7.79 17.85 7.92 C 17.93 8.04 17.98 8.19 17.99 8.33 C 18.01 8.48 17.99 8.63 17.94 8.77 C 17.89 8.91 17.81 9.04 17.7 9.14 L 14.58 12.19 L 15.31 16.49 C 15.33 16.64 15.33 16.79 15.28 16.93 C 15.24 17.07 15.17 17.2 15.07 17.32 C 14.98 17.43 14.85 17.51 14.72 17.57 C 14.58 17.63 14.43 17.66 14.29 17.65 C 14.14 17.65 13.99 17.61 13.86 17.54 L 10 15.51 L 6.14 17.54 C 6.01 17.61 5.86 17.65 5.71 17.65 C 5.57 17.66 5.42 17.63 5.28 17.57 C 5.15 17.51 5.02 17.43 4.93 17.32 C 4.83 17.2 4.76 17.07 4.72 16.93 C 4.67 16.79 4.67 16.64 4.69 16.49 L 5.43 12.19 L 2.3 9.14 C 2.19 9.04 2.11 8.91 2.06 8.77 C 2.01 8.63 1.99 8.48 2.01 8.33 C 2.02 8.19 2.07 8.04 2.15 7.92 C 2.22 7.79 2.33 7.68 2.45 7.6 C 2.57 7.52 2.71 7.46 2.86 7.44 L 7.17 6.81 Z",
            "star_on", "M 9.1 2.9 C 9.17 2.77 9.26 2.65 9.38 2.55 C 9.49 2.46 9.63 2.39 9.78 2.36 C 9.92 2.33 10.08 2.33 10.22 2.36 C 10.37 2.39 10.51 2.46 10.62 2.55 C 10.74 2.65 10.83 2.77 10.9 2.9 L 12.83 6.81 L 17.14 7.44 C 17.29 7.46 17.43 7.52 17.55 7.6 C 17.67 7.68 17.78 7.79 17.85 7.92 C 17.93 8.04 17.98 8.19 17.99 8.33 C 18.01 8.48 17.99 8.63 17.94 8.77 C 17.89 8.91 17.81 9.04 17.7 9.14 L 14.58 12.19 L 15.31 16.49 C 15.33 16.64 15.33 16.79 15.28 16.93 C 15.24 17.07 15.17 17.2 15.07 17.32 C 14.98 17.43 14.85 17.51 14.72 17.57 C 14.58 17.63 14.43 17.66 14.29 17.65 C 14.14 17.65 13.99 17.61 13.86 17.54 L 10 15.51 L 6.14 17.54 C 6.01 17.61 5.86 17.65 5.71 17.65 C 5.57 17.66 5.42 17.63 5.28 17.57 C 5.15 17.51 5.02 17.43 4.93 17.32 C 4.83 17.2 4.76 17.07 4.72 16.93 C 4.67 16.79 4.67 16.64 4.69 16.49 L 5.43 12.19 L 2.3 9.14 C 2.19 9.04 2.11 8.91 2.06 8.77 C 2.01 8.63 1.99 8.48 2.01 8.33 C 2.02 8.19 2.07 8.04 2.15 7.92 C 2.22 7.79 2.33 7.68 2.45 7.6 C 2.57 7.52 2.71 7.46 2.86 7.44 L 7.17 6.81 Z",
            "pin", "M 13.33 2.62 C 13.11 2.4 12.83 2.23 12.53 2.13 C 12.23 2.04 11.91 2.01 11.6 2.06 C 11.28 2.11 10.99 2.24 10.73 2.42 C 10.48 2.61 10.27 2.86 10.13 3.14 L 8.38 6.6 C 8.3 6.76 8.19 6.91 8.06 7.03 C 7.92 7.15 7.77 7.25 7.6 7.32 L 4 8.75 C 3.85 8.81 3.71 8.91 3.6 9.04 C 3.5 9.17 3.42 9.32 3.39 9.48 C 3.36 9.64 3.37 9.81 3.42 9.97 C 3.46 10.13 3.55 10.27 3.67 10.39 L 6.28 12.99 L 3 16.3 L 3 17 L 3.7 17 L 7 13.72 L 9.61 16.32 C 9.73 16.44 9.87 16.53 10.03 16.57 C 10.19 16.62 10.36 16.63 10.52 16.6 C 10.68 16.57 10.83 16.49 10.96 16.39 C 11.09 16.28 11.19 16.14 11.25 15.99 L 12.68 12.4 C 12.83 12.05 13.07 11.79 13.4 11.62 L 16.86 9.89 C 17.14 9.75 17.39 9.54 17.58 9.29 C 17.76 9.03 17.89 8.74 17.94 8.42 C 17.99 8.11 17.96 7.79 17.87 7.49 C 17.77 7.19 17.6 6.91 17.38 6.69 Z",
            "pin_on", "M 13.33 2.62 C 13.11 2.4 12.83 2.23 12.53 2.13 C 12.23 2.04 11.91 2.01 11.6 2.06 C 11.28 2.11 10.99 2.24 10.73 2.42 C 10.48 2.61 10.27 2.86 10.13 3.14 L 8.38 6.6 C 8.3 6.76 8.19 6.91 8.06 7.03 C 7.92 7.15 7.77 7.25 7.6 7.32 L 4 8.75 C 3.85 8.81 3.71 8.91 3.6 9.04 C 3.5 9.17 3.42 9.32 3.39 9.48 C 3.36 9.64 3.37 9.81 3.42 9.97 C 3.46 10.13 3.55 10.27 3.67 10.39 L 6.28 12.99 L 3 16.3 L 3 17 L 3.7 17 L 7 13.72 L 9.61 16.32 C 9.73 16.44 9.87 16.53 10.03 16.57 C 10.19 16.62 10.36 16.63 10.52 16.6 C 10.68 16.57 10.83 16.49 10.96 16.39 C 11.09 16.28 11.19 16.14 11.25 15.99 L 12.68 12.4 C 12.83 12.05 13.07 11.79 13.4 11.62 L 16.86 9.89 C 17.14 9.75 17.39 9.54 17.58 9.29 C 17.76 9.03 17.89 8.74 17.94 8.42 C 17.99 8.11 17.96 7.79 17.87 7.49 C 17.77 7.19 17.6 6.91 17.38 6.69 Z",
            "windows", "M 4.5 2 C 4.06 2 3.63 2.12 3.25 2.33 C 2.87 2.55 2.55 2.87 2.33 3.25 C 2.12 3.63 2 4.06 2 4.5 L 2 12.5 C 2 12.94 2.12 13.37 2.33 13.75 C 2.55 14.13 2.87 14.45 3.25 14.67 C 3.63 14.88 4.06 15 4.5 15 L 12.5 15 C 12.94 15 13.37 14.88 13.75 14.67 C 14.13 14.45 14.45 14.13 14.67 13.75 C 14.88 13.37 15 12.94 15 12.5 L 15 4.5 C 15 4.06 14.88 3.63 14.67 3.25 C 14.45 2.87 14.13 2.55 13.75 2.33 C 13.37 2.12 12.94 2 12.5 2 Z M 3 12.5 L 3 6 L 14 6 L 14 12.5 C 14 13.33 13.33 14 12.5 14 L 4.5 14 C 4.24 14 3.98 13.93 3.75 13.8 C 3.52 13.67 3.33 13.48 3.2 13.25 C 3.07 13.02 3 12.76 3 12.5 M 7.5 18 C 7.12 18 6.74 17.91 6.4 17.74 C 6.05 17.58 5.75 17.33 5.52 17.03 C 5.29 16.73 5.13 16.37 5.05 16 L 6.09 16 C 6.29 16.58 6.85 17 7.5 17 L 14 17 C 14.53 17 15.04 16.86 15.5 16.6 C 15.96 16.33 16.33 15.96 16.6 15.5 C 16.86 15.04 17 14.53 17 14 L 17 7.5 C 17 6.85 16.58 6.3 16 6.09 L 16 5.05 C 16.37 5.13 16.73 5.29 17.03 5.52 C 17.33 5.75 17.58 6.05 17.74 6.4 C 17.91 6.74 18 7.12 18 7.5 L 18 14 C 18 14.7 17.82 15.39 17.46 16 C 17.11 16.61 16.61 17.11 16 17.46 C 15.39 17.82 14.7 18 14 18 Z",
            "power", "M 10.75 2.5 C 10.75 2.37 10.72 2.24 10.65 2.12 C 10.58 2.01 10.49 1.92 10.38 1.85 C 10.26 1.78 10.13 1.75 10 1.75 C 9.87 1.75 9.74 1.78 9.62 1.85 C 9.51 1.92 9.42 2.01 9.35 2.12 C 9.28 2.24 9.25 2.37 9.25 2.5 L 9.25 8.5 C 9.25 8.63 9.28 8.76 9.35 8.88 C 9.42 8.99 9.51 9.08 9.62 9.15 C 9.74 9.22 9.87 9.25 10 9.25 C 10.13 9.25 10.26 9.22 10.38 9.15 C 10.49 9.08 10.58 8.99 10.65 8.88 C 10.72 8.76 10.75 8.63 10.75 8.5 Z M 13.75 4 C 13.65 3.94 13.54 3.91 13.43 3.9 C 13.32 3.89 13.2 3.91 13.1 3.95 C 12.99 3.99 12.9 4.05 12.82 4.13 C 12.74 4.22 12.69 4.32 12.65 4.42 C 12.62 4.53 12.61 4.65 12.62 4.76 C 12.64 4.87 12.68 4.98 12.75 5.07 C 12.81 5.16 12.89 5.24 12.99 5.3 C 13.82 5.78 14.52 6.45 15.04 7.25 C 15.56 8.06 15.88 8.97 15.97 9.93 C 16.06 10.88 15.92 11.84 15.57 12.73 C 15.21 13.62 14.65 14.41 13.93 15.03 C 13.2 15.66 12.34 16.1 11.41 16.33 C 10.48 16.56 9.51 16.56 8.58 16.33 C 7.65 16.1 6.79 15.66 6.06 15.03 C 5.34 14.41 4.78 13.62 4.42 12.73 C 4.07 11.84 3.93 10.88 4.02 9.93 C 4.11 8.97 4.43 8.06 4.95 7.25 C 5.47 6.45 6.17 5.78 7 5.3 C 7.1 5.24 7.18 5.17 7.24 5.07 C 7.31 4.98 7.35 4.87 7.37 4.76 C 7.38 4.65 7.38 4.54 7.34 4.43 C 7.31 4.32 7.25 4.22 7.18 4.14 C 7.1 4.06 7 3.99 6.9 3.95 C 6.79 3.91 6.68 3.89 6.57 3.9 C 6.46 3.91 6.35 3.94 6.25 4 C 5.21 4.6 4.34 5.43 3.69 6.44 C 3.04 7.45 2.65 8.59 2.53 9.78 C 2.42 10.97 2.59 12.17 3.04 13.28 C 3.48 14.39 4.18 15.38 5.09 16.16 C 5.99 16.95 7.07 17.5 8.23 17.78 C 9.39 18.07 10.61 18.07 11.77 17.78 C 12.93 17.5 14.01 16.95 14.91 16.16 C 15.82 15.38 16.52 14.39 16.96 13.28 C 17.41 12.17 17.58 10.97 17.47 9.78 C 17.35 8.59 16.96 7.45 16.31 6.44 C 15.66 5.43 14.79 4.6 13.75 4",
            "eye_off", "M 2.85 2.15 C 2.8 2.08 2.74 2.03 2.66 2 C 2.59 1.96 2.51 1.95 2.42 1.95 C 2.34 1.95 2.26 1.98 2.19 2.02 C 2.12 2.06 2.06 2.12 2.02 2.19 C 1.98 2.26 1.95 2.34 1.95 2.42 C 1.95 2.51 1.96 2.59 2 2.66 C 2.03 2.74 2.08 2.8 2.15 2.85 L 5.65 6.35 C 4.79 6.93 4.05 7.68 3.47 8.54 C 2.89 9.41 2.49 10.38 2.28 11.4 C 2.26 11.49 2.27 11.58 2.3 11.66 C 2.32 11.74 2.37 11.82 2.44 11.87 C 2.5 11.93 2.58 11.97 2.67 11.99 C 2.76 12.01 2.85 12 2.93 11.97 C 3.01 11.95 3.09 11.9 3.14 11.83 C 3.2 11.77 3.24 11.69 3.26 11.6 C 3.44 10.68 3.81 9.8 4.35 9.02 C 4.88 8.24 5.56 7.58 6.36 7.07 L 7.95 8.66 C 7.47 9 7.09 9.45 6.83 9.97 C 6.58 10.49 6.46 11.07 6.48 11.65 C 6.5 12.24 6.67 12.8 6.97 13.3 C 7.27 13.81 7.68 14.22 8.19 14.52 C 8.69 14.82 9.25 14.99 9.84 15.01 C 10.42 15.03 11 14.91 11.52 14.66 C 12.04 14.4 12.49 14.02 12.83 13.54 L 17.15 17.85 C 17.21 17.9 17.29 17.93 17.37 17.94 C 17.45 17.96 17.53 17.95 17.6 17.93 C 17.68 17.9 17.75 17.86 17.8 17.8 C 17.86 17.75 17.9 17.68 17.93 17.6 C 17.95 17.53 17.96 17.45 17.94 17.37 C 17.93 17.29 17.9 17.21 17.85 17.15 Z M 10.12 8 L 13.49 11.37 C 13.47 10.78 13.3 10.21 13 9.71 C 12.7 9.21 12.28 8.79 11.78 8.49 C 11.28 8.19 10.71 8.02 10.12 8 M 7.53 5.41 L 8.33 6.21 C 8.87 6.07 9.43 6 10 6 C 13.2 6 16.06 8.33 16.74 11.6 C 16.76 11.69 16.8 11.77 16.86 11.83 C 16.91 11.9 16.99 11.95 17.07 11.97 C 17.15 12 17.24 12.01 17.33 11.99 C 17.42 11.97 17.5 11.93 17.56 11.87 C 17.63 11.82 17.68 11.74 17.7 11.66 C 17.73 11.58 17.74 11.49 17.72 11.4 C 17.48 10.22 16.97 9.1 16.24 8.14 C 15.5 7.18 14.56 6.4 13.48 5.85 C 12.4 5.31 11.21 5.02 10 5 C 9.13 5 8.31 5.14 7.53 5.41",
            "eye", "M 3.26 11.6 C 3.47 10.56 3.91 9.59 4.56 8.75 C 5.2 7.91 6.02 7.23 6.96 6.75 C 7.91 6.27 8.94 6.02 10 6 C 13.2 6 16.06 8.33 16.74 11.6 C 16.76 11.69 16.8 11.77 16.86 11.83 C 16.91 11.9 16.99 11.95 17.07 11.97 C 17.15 12 17.24 12.01 17.33 11.99 C 17.42 11.97 17.5 11.93 17.56 11.87 C 17.63 11.82 17.68 11.74 17.7 11.66 C 17.73 11.58 17.74 11.49 17.72 11.4 C 17.48 10.22 16.97 9.1 16.24 8.14 C 15.5 7.18 14.56 6.4 13.48 5.85 C 12.4 5.31 11.21 5.02 10 5 C 8.79 5.02 7.6 5.31 6.52 5.85 C 5.44 6.4 4.5 7.18 3.76 8.14 C 3.03 9.1 2.52 10.22 2.28 11.4 C 2.26 11.49 2.27 11.58 2.3 11.66 C 2.32 11.74 2.37 11.82 2.44 11.87 C 2.5 11.93 2.58 11.97 2.67 11.99 C 2.76 12.01 2.85 12 2.93 11.97 C 3.01 11.95 3.09 11.9 3.14 11.83 C 3.2 11.77 3.24 11.69 3.26 11.6 M 9.99 8 C 10.6 8 11.21 8.16 11.74 8.47 C 12.27 8.78 12.71 9.22 13.02 9.75 C 13.33 10.28 13.49 10.89 13.49 11.5 C 13.49 12.11 13.33 12.72 13.02 13.25 C 12.71 13.78 12.27 14.22 11.74 14.53 C 11.21 14.84 10.6 15 9.99 15 C 9.38 15 8.77 14.84 8.24 14.53 C 7.71 14.22 7.27 13.78 6.96 13.25 C 6.65 12.72 6.49 12.11 6.49 11.5 C 6.49 10.89 6.65 10.28 6.96 9.75 C 7.27 9.22 7.71 8.78 8.24 8.47 C 8.77 8.16 9.38 8 9.99 8",
            "close", "M 3.9 4.05 L 3.97 3.97 C 4.05 3.89 4.16 3.82 4.27 3.79 C 4.39 3.75 4.51 3.74 4.62 3.76 C 4.74 3.78 4.85 3.83 4.95 3.9 L 5.03 3.97 L 10 8.94 L 14.97 3.97 C 15.05 3.89 15.16 3.82 15.27 3.79 C 15.39 3.75 15.51 3.74 15.62 3.76 C 15.74 3.78 15.85 3.83 15.95 3.9 L 16.03 3.97 C 16.3 4.24 16.33 4.65 16.1 4.95 L 16.03 5.03 L 11.06 10 L 16.03 14.97 C 16.3 15.24 16.33 15.65 16.1 15.95 L 16.03 16.03 C 15.95 16.11 15.84 16.18 15.73 16.21 C 15.61 16.25 15.49 16.26 15.38 16.24 C 15.26 16.22 15.15 16.17 15.05 16.1 L 14.97 16.03 L 10 11.06 L 5.03 16.03 C 4.95 16.11 4.84 16.18 4.73 16.21 C 4.61 16.25 4.49 16.26 4.38 16.24 C 4.26 16.22 4.15 16.17 4.05 16.1 L 3.97 16.03 C 3.89 15.95 3.82 15.84 3.79 15.73 C 3.75 15.61 3.74 15.49 3.76 15.38 C 3.78 15.26 3.83 15.15 3.9 15.05 L 3.97 14.97 L 8.94 10 L 3.97 5.03 C 3.89 4.95 3.82 4.84 3.79 4.73 C 3.75 4.61 3.74 4.49 3.76 4.38 C 3.78 4.26 3.83 4.15 3.9 4.05 L 3.97 3.97 Z",
            "window", "M 3 6 C 3 5.47 3.14 4.96 3.4 4.5 C 3.67 4.04 4.04 3.67 4.5 3.4 C 4.96 3.14 5.47 3 6 3 L 14 3 C 14.53 3 15.04 3.14 15.5 3.4 C 15.96 3.67 16.33 4.04 16.6 4.5 C 16.86 4.96 17 5.47 17 6 L 17 14 C 17 14.53 16.86 15.04 16.6 15.5 C 16.33 15.96 15.96 16.33 15.5 16.6 C 15.04 16.86 14.53 17 14 17 L 6 17 C 5.47 17 4.96 16.86 4.5 16.6 C 4.04 16.33 3.67 15.96 3.4 15.5 C 3.14 15.04 3 14.53 3 14 Z M 4 7 L 4 14 C 4 15.1 4.9 16 6 16 L 14 16 C 14.35 16 14.7 15.91 15 15.73 C 15.3 15.56 15.56 15.3 15.73 15 C 15.91 14.7 16 14.35 16 14 L 16 7 Z",
            "ok", "M 10 2 C 11.4 2 12.78 2.37 14 3.07 C 15.22 3.77 16.23 4.78 16.93 6 C 17.63 7.22 18 8.6 18 10 C 18 11.4 17.63 12.78 16.93 14 C 16.23 15.22 15.22 16.23 14 16.93 C 12.78 17.63 11.4 18 10 18 C 8.6 18 7.22 17.63 6 16.93 C 4.78 16.23 3.77 15.22 3.07 14 C 2.37 12.78 2 11.4 2 10 C 2 8.6 2.37 7.22 3.07 6 C 3.77 4.78 4.78 3.77 6 3.07 C 7.22 2.37 8.6 2 10 2 M 13.36 7.65 C 13.31 7.59 13.24 7.55 13.16 7.53 C 13.09 7.5 13.01 7.5 12.93 7.51 C 12.86 7.52 12.78 7.55 12.72 7.59 L 12.65 7.65 L 9 11.3 L 7.35 9.65 L 7.28 9.59 C 7.22 9.54 7.14 9.51 7.06 9.5 C 6.98 9.48 6.9 9.49 6.83 9.51 C 6.75 9.54 6.68 9.58 6.63 9.64 C 6.57 9.69 6.53 9.76 6.5 9.84 C 6.48 9.91 6.47 9.99 6.49 10.07 C 6.5 10.15 6.53 10.23 6.58 10.29 L 6.65 10.36 L 8.65 12.36 L 8.72 12.42 C 8.89 12.53 9.12 12.53 9.28 12.42 L 9.35 12.36 L 13.35 8.36 L 13.42 8.28 C 13.46 8.22 13.49 8.14 13.5 8.07 C 13.51 7.99 13.5 7.92 13.48 7.84 C 13.45 7.77 13.41 7.7 13.36 7.65",
            "warn", "M 7.37 3.56 C 7.58 3.18 7.86 2.86 8.21 2.6 C 8.55 2.34 8.94 2.16 9.36 2.07 C 9.78 1.98 10.22 1.98 10.64 2.07 C 11.06 2.16 11.45 2.34 11.79 2.6 C 12.14 2.86 12.42 3.18 12.63 3.56 L 18.13 13.56 C 18.38 14.02 18.51 14.53 18.5 15.05 C 18.49 15.57 18.34 16.08 18.08 16.53 C 17.81 16.98 17.44 17.35 16.98 17.61 C 16.53 17.86 16.02 18 15.5 18 L 4.5 18 C 3.98 18 3.47 17.86 3.02 17.61 C 2.56 17.35 2.19 16.98 1.92 16.53 C 1.66 16.08 1.51 15.57 1.5 15.05 C 1.49 14.53 1.62 14.02 1.87 13.56 Z M 10 12.75 C 9.87 12.75 9.74 12.78 9.62 12.85 C 9.51 12.92 9.42 13.01 9.35 13.12 C 9.28 13.24 9.25 13.37 9.25 13.5 C 9.25 13.63 9.28 13.76 9.35 13.88 C 9.42 13.99 9.51 14.08 9.62 14.15 C 9.74 14.22 9.87 14.25 10 14.25 C 10.13 14.25 10.26 14.22 10.38 14.15 C 10.49 14.08 10.58 13.99 10.65 13.88 C 10.72 13.76 10.75 13.63 10.75 13.5 C 10.75 13.37 10.72 13.24 10.65 13.12 C 10.58 13.01 10.49 12.92 10.38 12.85 C 10.26 12.78 10.13 12.75 10 12.75 M 10 6.5 C 9.91 6.5 9.83 6.52 9.75 6.57 C 9.67 6.61 9.61 6.67 9.57 6.75 C 9.52 6.83 9.5 6.91 9.5 7 L 9.5 11 C 9.5 11.09 9.52 11.17 9.57 11.25 C 9.61 11.33 9.67 11.39 9.75 11.43 C 9.83 11.48 9.91 11.5 10 11.5 C 10.09 11.5 10.17 11.48 10.25 11.43 C 10.33 11.39 10.39 11.33 10.43 11.25 C 10.48 11.17 10.5 11.09 10.5 11 L 10.5 7 C 10.5 6.91 10.48 6.83 10.43 6.75 C 10.39 6.67 10.33 6.61 10.25 6.57 C 10.17 6.52 10.09 6.5 10 6.5",
            "minimize", "M 18 10 C 18 11.4 17.63 12.78 16.93 14 C 16.23 15.22 15.22 16.23 14 16.93 C 12.78 17.63 11.4 18 10 18 C 8.6 18 7.22 17.63 6 16.93 C 4.78 16.23 3.77 15.22 3.07 14 C 2.37 12.78 2 11.4 2 10 C 2 8.6 2.37 7.22 3.07 6 C 3.77 4.78 4.78 3.77 6 3.07 C 7.22 2.37 8.6 2 10 2 C 11.4 2 12.78 2.37 14 3.07 C 15.22 3.77 16.23 4.78 16.93 6 C 17.63 7.22 18 8.6 18 10 M 6 10 C 6 10.28 6.22 10.5 6.5 10.5 L 13.5 10.5 C 13.59 10.5 13.67 10.48 13.75 10.43 C 13.83 10.39 13.89 10.33 13.93 10.25 C 13.98 10.17 14 10.09 14 10 C 14 9.91 13.98 9.83 13.93 9.75 C 13.89 9.67 13.83 9.61 13.75 9.57 C 13.67 9.52 13.59 9.5 13.5 9.5 L 6.5 9.5 C 6.41 9.5 6.33 9.52 6.25 9.57 C 6.17 9.61 6.11 9.67 6.07 9.75 C 6.02 9.83 6 9.91 6 10",
            "restore", "M 2 10 C 2 8.6 2.37 7.22 3.07 6 C 3.77 4.78 4.78 3.77 6 3.07 C 7.22 2.37 8.6 2 10 2 C 11.4 2 12.78 2.37 14 3.07 C 15.22 3.77 16.23 4.78 16.93 6 C 17.63 7.22 18 8.6 18 10 C 18 11.4 17.63 12.78 16.93 14 C 16.23 15.22 15.22 16.23 14 16.93 C 12.78 17.63 11.4 18 10 18 C 8.6 18 7.22 17.63 6 16.93 C 4.78 16.23 3.77 15.22 3.07 14 C 2.37 12.78 2 11.4 2 10 M 6.65 9.15 C 6.58 9.2 6.53 9.26 6.5 9.34 C 6.46 9.41 6.45 9.49 6.45 9.58 C 6.45 9.66 6.48 9.74 6.52 9.81 C 6.56 9.88 6.62 9.94 6.69 9.98 C 6.76 10.02 6.84 10.05 6.92 10.05 C 7.01 10.05 7.09 10.04 7.16 10 C 7.24 9.97 7.3 9.92 7.35 9.85 L 9.5 7.71 L 9.5 13.5 C 9.5 13.59 9.52 13.67 9.57 13.75 C 9.61 13.83 9.67 13.89 9.75 13.93 C 9.83 13.98 9.91 14 10 14 C 10.09 14 10.17 13.98 10.25 13.93 C 10.33 13.89 10.39 13.83 10.43 13.75 C 10.48 13.67 10.5 13.59 10.5 13.5 L 10.5 7.7 L 12.65 9.85 C 12.71 9.9 12.79 9.93 12.87 9.94 C 12.95 9.96 13.03 9.95 13.1 9.93 C 13.18 9.9 13.25 9.86 13.3 9.8 C 13.36 9.75 13.4 9.68 13.43 9.6 C 13.45 9.53 13.46 9.45 13.44 9.37 C 13.43 9.29 13.4 9.21 13.35 9.15 L 10.35 6.15 C 10.29 6.09 10.21 6.05 10.13 6.02 C 10.04 6 9.96 6 9.87 6.02 C 9.79 6.05 9.71 6.09 9.65 6.15 Z",
            "shut", "M 10 2 C 11.4 2 12.78 2.37 14 3.07 C 15.22 3.77 16.23 4.78 16.93 6 C 17.63 7.22 18 8.6 18 10 C 18 11.4 17.63 12.78 16.93 14 C 16.23 15.22 15.22 16.23 14 16.93 C 12.78 17.63 11.4 18 10 18 C 8.6 18 7.22 17.63 6 16.93 C 4.78 16.23 3.77 15.22 3.07 14 C 2.37 12.78 2 11.4 2 10 C 2 8.6 2.37 7.22 3.07 6 C 3.77 4.78 4.78 3.77 6 3.07 C 7.22 2.37 8.6 2 10 2 M 7.8 7.11 C 7.74 7.07 7.66 7.04 7.59 7.03 C 7.51 7.02 7.44 7.03 7.36 7.05 C 7.29 7.08 7.22 7.12 7.17 7.17 L 7.11 7.24 C 7.07 7.3 7.04 7.38 7.03 7.45 C 7.02 7.53 7.02 7.61 7.05 7.68 C 7.07 7.76 7.11 7.83 7.17 7.88 L 9.3 10 L 7.18 12.12 L 7.12 12.19 C 7.08 12.25 7.05 12.33 7.04 12.4 C 7.03 12.48 7.03 12.56 7.06 12.63 C 7.08 12.71 7.12 12.78 7.18 12.83 L 7.25 12.89 C 7.45 13.02 7.72 13 7.89 12.83 L 10 10.7 L 12.12 12.82 L 12.19 12.88 C 12.39 13.01 12.65 12.99 12.83 12.82 L 12.89 12.75 C 12.93 12.69 12.96 12.61 12.97 12.54 C 12.98 12.46 12.98 12.38 12.95 12.31 C 12.93 12.23 12.89 12.16 12.83 12.11 L 10.7 10 L 12.82 7.88 L 12.88 7.81 C 12.92 7.75 12.95 7.67 12.96 7.6 C 12.97 7.52 12.97 7.44 12.94 7.37 C 12.92 7.29 12.88 7.22 12.82 7.17 L 12.75 7.11 C 12.69 7.07 12.61 7.04 12.54 7.03 C 12.46 7.02 12.38 7.02 12.31 7.05 C 12.23 7.07 12.16 7.11 12.11 7.17 L 10 9.3 L 7.88 7.17 Z"
        };

        static readonly string[] Tints = {
            "up", "text",
            "down", "text",
            "left", "text",
            "right", "text",
            "delete", "bad",
            "keyboard", "accent",
            "star", "quiet",
            "pin", "quiet",
            "windows", "accent",
            "power", "bad",
            "eye_off", "quiet",
            "eye", "accent",
            "close", "text",
            "window", "accent"
        };

        static readonly string[] Pics = {
            "edit", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAEtUlEQVR42u2YTYhVZRjHf885597rOKMyM5o2RV0lIiQRQmVypGYqqFUQRYsWEbTLTbSyRSC0mogEi4QW6U5MKqQIaeFNomkkEqLE0YKUSjRtnHGcOfec9+Npce7nfFiN946LfODy3vc9nPf8+D//5z3PvXA7bsetDVnKh028MvpcmHPPh3nXHxRsTkRHBY7k33z8wC0F/P2Z072FzvTDIG+eDguOMG8JC5Ywb0FAoWTD4IWu3UMXZ98btRvutydP9YiXkkuCTdXHZaooAGHeIsJQZP0h4NHZ9wfthJt+e9fWYPnUeZeGm1wa4dIQb5pHZyrQwiPpG8deXDLAeP+uwdxGOZFO9nb5NMyg0giXhLjK6BvGTFN9dkkAzaHXhqJ7omO5VZdlxZbROTC1sQJt0xBvQoCH2g6opZf6o/v4MloxLjjDqm3HkMhmUA3pteksyCTEm1DbCqgHB4tcH/+UQCOcBWuIOv6iZ8dHgGQQ8ymZ1JT8vm2AenCwiPclJq+uY3oKTArWgElZ9eAXdPT9ADoL0kRNymJze2fvG7YUTrUIgLOQz0EaQ1qGNKbzzuOY8T7MtXtRL4hUDhqR6tHzSfcHW4dbruAcOIDJSXRmOlPQGnCWQCZYO/A6q7e8BZI0p9dEv/g4v3O+/cObhnPuK6CIBxxgQY0i0wnkyRRMYjBlUKXQfZaVGz5HwpR0Yj1BVL4eBp2b1378wKWWvuoyOF9S64uigjpFfHUEdQqFAJbNIOXpDHL2cXT9bk0v7Njc9d7wjy19F+v+wSK4El6L6gBf+dS+a30eOsiNIyRNe9h4jTJ+147c8JGRGz0rXBSccyU1WhQHWAUrWVotqAFxlTRbQROBcgeqHokciKIuMunl9YPLhj/7pqXtlu7LlFOnxTlKVdPqZc56da54gq7py+LcU7L79MmW9oO6r7+Iy5W89UXxgvq612reU8FbT82TKqhVREEdiGcssHZI3v/uYksbVt3TX1TCEi6rVvXUC6FJqUytCgxau6aIl7GA/wb3rwB1T39RXVhSq8VGpapwjfMMugG+sh54GQtSOyQH/hvcPxaJnny3Tyeufa1XJ4vY7IzDAabhvLOg1WsmK5iscKrreia0blFwNwTUn/euhOA4K3pWc+ZsB0bBSb06jdaqFSc1ODUecZn3sDIW4RcNd+OWvxzuB90oXZ1oVzdcGW9Ka+bFhjRX5666LmORcUNyePFwC3pQT73Tg89fQb1gYvTPS+qPjgheoOqtWnXWqxitFAoyFtmbh1u4WfD5J6pwmDLSlRfZ0AeJQgqaKJjKmIKmWq/kFsItDKj+YUwMtgxmBmxMcH8vsrxQgdIM1lahaglpKdzCgKY8gMn6uAwyBp8QDKxG1hUytea6peVw83pQS7uXsVymSOMIW4Z0pg5Zmev5WN1pJ5j2ws1fxZ1sI4kjbFyHqnixOpc7yhJ1x97/Iee40JEE14LH2gE3P2BaHpgPKvNi0pD2chCs0YjeeLu8+uuldv2+nutBE29vgmvyYi3dHtXDeNnWTrj5FTRxPyZpTq+NFRP/hIlHSeMRQo7KznMXWYKYC2iTGDMzgSl/iymPYsojWE7Iyyenbv9beTv+j/E3wxd/u40zFB0AAAAASUVORK5CYII=",
            "add", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAE60lEQVR42u1YX2hWZRx+fufbt2/B5pgu2sUwiJZRUYKCjOzCotT+geF2aQtCpQzFP0ynyFfDyDsRgo2IuujKDDOQDKUuCnUyU0eNZepdtNnmmqG4b9/7e7r4znfOec95j9+2Um/2wnj3veec3/uc5/f8/rwHmBtz4/4Ome2Dq39/L5f9e8FKY0ybiDxpFI2iXqMqScgoFaMkBo2RQxP1TcfPLd0wdU8AvjKws8ErZLuEslEVtSRABUixZ1jrE6rySXEq++FPr+4avysA237JVxcLZpNR7CGlgUqQHkqzQBUABaoE4EENAcTW6Y2ronvspvl4sD1f+N8Arj6Tn5fLmiNKPB8ylcIcy39RcPH7ebRYpev6Xs7f+M8AX7+4Z5EU5SgViwjxmXExVzLnZi4GFgIqhlD01pxe2zU0a4Cv9ecbM2JOqaKFlJCdGHOlzQElAJXS7GKOADVqRy4VjCw/3971VxoGL+3C+v712YyYb1TRQpSYYLCpPVsM0WaO/jrVB+fb8eXwWIY8sqS3NztjgCN4aJsqWmltYm8aMJcK3l6PaDD4DcizqB/bNiMXt/2868FJU3WFkLqy5lxaimvswNIOGBpsOfuF9RJh6knV6I1iMdsysG7HtWkxeNtku0mpo7rdFTIXYQyCpxqa8cz8hZY27ahPut23N09k6oNpubitv7MewFsujSU1h7KbQEMQCoU6knbkeUbdj8AeVTqW9H5UXxHgbZNdQYPqsrZsd8A36tAcBAoDQpN50emBxMvnCtWyoiJApbfKYsrYxiz3IBaVPofxFES1mUOEOY0EIMlVcTxV8QUSi8tvXDaalv8YXPcZRcnv0Ypip57w+ZQ8ubgyQEVT4FZIsAl9zcS1RWWoMSgIJpmKVaA4cwjtNFUECHpN6jPiYq6ntQMLaxeUbi31LKD/S2EAACfWvBO5Hv53fuQPbD5xzOGJYL+myhpUDcDB0RhcL9z0lWbCqA1m+utlsAwDBwZG1eEBWy6VGYQ3TMXDyS6lNHf2HU4YL6ec79ZsBAC8cKgn1LCG3U2y66GtZcVwZQYNhunQXCKlGEeeLDMX1ZjlCUd022VxeBqVRC64mAuSsiNZB5uU3Ut3vkzkRcYqCnlhGgzyeDpzcHQtIfhAg5WYSzQUvl2DrysCFNb8QJXJKHPpjUJsM59BpjKHtFoMqBRy47e+rwjw5Is7J0j5fHr9nr2pxaCTMYQajtRm392fDeaT55QqZxNWNHmI96YqaqwK4IzGkKGLI3+iGEsliGjOfklAGWjxtuSwd0Yt//Jj3Qegstlyr18RyinGLl8Mojv1TBKpKGoFCvZf3bJj54w66ikxe6kYsFKLI/+Vo5KOboWpmg3BCeRMQTPvz+rQtOyr/c0ihdOA1xxlztW+Bwzd4TQXnpt95kQuVxXQemn79tFZHzuXHd73NMkfSZlnazBxQgu1pZJoqaL3+WNUTKb1ytatl++0v1cJYN/a3QPIeI9Qccp1AIpWhHjydh0XfFpOVmemHq8EbloAAeDsG11j/UNTz6nB2yRGol0IYu5liub8l7pGYv3V6zdXDm3qGrsrH48Wfbq/rqZad6viXajUpn9RCBkkZAKKnuyk7vuts/Ofe/L57dGDB3O5ulsv0aCdKk+AaCTRqBShYpSQUVX8SuN9Of+B2m/PbZjd57e5MTfu9/gXU8NLJsDZEwoAAAAASUVORK5CYII=",
            "refresh", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAG9klEQVR42u1YbYxcVRl+zrl37szOfswOnXYXsttta3Hb3aUtFa1rwdBGATWQSNIVgxBJDGBUNEEiCj/4EEJBhGAw4Ff8DT+ksZQacUEqbVFXCaGmQMv2Y4CyO3S2+zEfd+55H3/cuTN3ZqedbRWMSU8yP86Z99z7nOc873Pec4Gz7Wz73zZ1phO/sIPRFjGXi5EthBqkSApUKaEQRIYiGVL9i5CnJqbiO8duUqWPBOCXtjPpwPsRRN1Mso0kRAgAoBBk8Av6ACknIOqXEe3d/+y1ndkPBeCWp+hIq3zbCO8EkaQIAPjgCEi4f5JxBWSN8N5UvOPxp0eU+18DeO0OduSM+R2JzahnCAwxVf5P0IBJ/we/vy0fk+tf+dqi6f8Y4FXb2G9p2UaRfp8JAagglDJDAWO1fR98dZyhOPpx+23wyy/elNp/xgCv/D1TNrzdIjgfNQzVM+aDsUA4mph1WQVLQgiARKsDzOQZnvem9ryLd91y7uRpA7zx74xMvuv9WYTDNZpirbbWL1G4ZKmNvoRC3FY4njOIWAoHj3t46bDB2Dt+8o4MOLi4z8ajL+fw5gcmrNGXS86STSfLcvtkACfT3q0CDvMkzA2lLHxjrY2uVoWOaHVeb4cNklidcnDpMiI97eC3YwVsXmHjY+dojFwQxT2jc+HnbdT5928F8MCCGdyyg4uLxdJBAO312hIRXLXSxjUDNpItGiKCTB7IzBkoKMy5graogqOJvk4LJDFTJFxDLIpr7D7s4vadc7XahZoulnD+a7d1TyyIwUKhdC/A9nlaI7Gxx8L1F9iIRxSyecHoeAl7jnqYzBHvzxgUvXJcr42vrnFwXrtGuwMopStZLPP8UjpsjXsA3FyPRTfwuwTIG6QMzs8634z7kxrfvNAHdyhr8OO/5PHzvxXxz/cMjmQ9FD0/jgJ0tym0R5UPCiE/LAML4mjKzzfy9U88cDDRlMGCdjeJiFNlDhW9XDdkIxlTOHLC4IejeUzMli2kzhdBYm23hfPafAUFIElivJIgrCSKzyyjRiKbADxzSoCGckUjf1u7WGNZp4aQGB33KuAqGg1tHwDc/fwcrlsfRasNKCiQgukC8OTeucpiavyTBIErmgIkuY4yXyvDPTY6o8Q708Rzb7ih0wENfTFngCf25GtOkKovcj7zPqPrmmqQht1h7QUvX53yt8uIYDInFQ1VNVrVKgmICc0Xvx/RwC0bW7AiafnxUo3zmWd3c4BEt5jy5PLKHEXY2l/x8QIr45WXBH0jZW1J7Q6Uj7fvf7YFW9bGcMfn4ohaNcdeALK7aZKIERBApVoxhEdAw9dMRPms1Gs02K4gW8MyCeKWL/J9MR5RKJZC8YGGG7R5DAp5rLIy46/M9QQFzwfR5gCtkRCDAQMSYs6wjhlBIqbQGvHfMZUz8EywA+V5QtDIsYVo8BjqtEECb0x6IImoBXS16vk+JmFGWDtfgCVxhRbb98VDWamAo1QXI+QCAIKvztOGEbz4dglTecGiuMLVqyMVrdXUe3XaDSfQNRfGcE4cyLvEH/blG8cZvroQBnfWnCDl7RpLlzA+5bPzqV4Lm1fYFR8UqWUwzJwYweWrHGxY6sv9aLaEPYfccuKE4whQnmkK0DZ8QYwphjUoIhACT+7N40jWIBEFRoYcXLrcCllJSJOmepxd1h/FV9bFkGjRmC0KHn5htpb5yjy60Zg3Wo/Hqh94e/vW4tIrf9AjRi4KV8YUwcSsIF8iPr7YQm9CY6jLRk9CIzMnKBmi4AJCQWdMoy+hceNn4rh6TRR9SRuFkuA3e3N49vVCwwpcRH711v2D2xZUbn3y8YnuCDAuRKz+zCSJdedauPvzrUjEAE+A9JSBa4icSygAsQhga2BppwVLA3Ou4ME/zmD7vkKl/K+tklCwaPcd/MnKiQVX1Bt+NvGoIr8rIQbDlfVgl8b3LoljeVLBsXVNQRA01wDprIeH/jSDvx5yKz5bf/ujcOuRnw7cflol/4bHPuiglHaRXNPodhYw8OneCL44EMGypAWtANcQniFef8/DSweKeGXchfGPsYa3PZB7Dds3px/pzZ/2pWnDY+kez1V7ANUz/95bf4sTWArQiiiUGlQrNX0VnDgHPGUNv/twf+aMr53rHzq6htC7KOxodDcJVyf1Wm1UkYeqnwzB4fQjgwdO9X7dDOA/but9LVLiCgp3h32RDfwu8EU28UWSz4urVjUDd3rfZu6iHrIO3wDgPiG7EKq0a+u7euZClbZwQoR3ppODv8ZdSj6Uj0f9W/e360L0Dop8C0SbnEprUIHmToiYJwqOfV/mwVUzH8nnt5XfeSuKDlymFUZEOEBBSigpUCkKMwQzFO4j5Okls4Xnxn5xUQln29n2f9j+Dan5NtOtmPQjAAAAAElFTkSuQmCC",
            "update", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAFcElEQVR42s2YXWxTZRjH/89pOwYGjCgRYcGWLSVRLjQaDXKDIcErgiEBkTHZ2Ea37huKUWICUYyi2VdZt3YfBQkw4MYgRgMqQU3wjhgTo3y1YyGLEQTxA3Ddef9e9LQ97SRr6ZnjvTk5p33P+b3Px/993keQ53Ad6V1LkSAIaJrWEFlTeRAWDsln8rzjoRkFt7W/QdMLKdXRdVX9VgFq+UwuuFagQGOVJIQAqfpch/ur7gvAoYqKO1CsIOMmJAkBQOp9rsG+yil3cWI4D/etAtURgUxLQgIUsjxaWrN/SgAXHA0+YdNtSwA+T/IFAZ5MhiIJMTCpsH6orGbwXr9jz3XC44eCSzTN1ssxtRhCk1sJETHdqziksAfA5AMWHe2fbdfVhwJsolIpKPNVJd0LQRI2rzjPCrDkaHjOmB77TiDF4yymCBGARjaPs6SuPADgPhR6JDamh6n4jEB6ouXeXZZk8aJjAzPHxmInhEiHgxixxi9JnExKjcmSoKoaKq8bBIBYTH8P5EoB5gF8x7Uv0G8J4OhfYx8L8HSmO0H1rg41G5CQACsypQaK1dHX6gaSeaOUAzT8H/9j5cK9gb15AToPhlogWJ4WY8SwUvrS6Ibat4ZLvTdAvo7486QFQVZHN3rTLDSmF24BcS6R5cZiyl0Dga33DCgCXzLwCYjIiG109NnLZXVnkJKUoYTl4vcYBwcAV6qqrhNYBvIcCCARBlC7FoS7F+YM6DrYWwbFeWa3is5VFzc1Xk1/gdSDPCnARery6n/BpXaeul8cNttyEH+aFlVoU/pAbkJNivNA6GcRuE1Z2TlUVttsxc6zMNxVS6W6k1IkgK649PLmpjNZWdB5KLhChG5TwENp9FtVAEQ21fcAOG9OLE3k5axdLJSVZl0D8OlwqTdiaZ2nuM9cBUFxSdaApFqalpXgflg8qMlXadIkcGYNqAGL0ybr2vdWAzr00YiYCgsqzl+2c6d9QsD5H3U9TAV7IvaEQKSi5oLVgOc9vmsZ4i9Djz5YNCFgoSYPZYgpJmukFRgkFKfdnBDw9i37CJKiG59ccsA/y2o4V3fHIjOcABz2em9MCDji8dwCcRMqBYlRFFmeJMRTGSXbD9lnMXgl5WaBTu1FqwE14VqzzoL4Opcs/iJZtisFAWushHMGPphLcLVJZ6EpOZbDXqx3mxOE5OLi/s51WR8LQu2PFfW3zb57ctgqxSi9DKn58VJDy6msASMVTRdIhs0vUUSvu6dt/oT7bLCtxkYZccTkN1d3x5pxv3e1ugXyZnzxBBUAoC3nakaN2n0kr8KQAhAzYzbbKWcgMPeucN3tzaD0JLJfoNKqlBK/fxYEx0E+EI89QICrkfqt4ZwBh73eGwI0mYpQCOAWe+zbkrB/zri4CrY1QdBOMn4oVun66fK3PUctdpaKbrPOKnBzXudiV29nK8gtAgFBw+UcjNS0rE+znKA9Je5GWIDrlIyedCiHj5Dt8XKfZrl4O9Lo25HXmSS6uWkrAD+pkmU9gRkpuNZmAO0Ji5l07YRGVNv0guuEbDdV3IlFfDIRXNa9mainuUko7xsfH3aQdQBQ3NPqAaQ9IwwS15dALs98bsT0T9Nt00sntfWxaGD3zNg/jj8SR9BEZRw/J0tS5JMdhvhx/jbIDhTquyOeN25OSusjc78SI65MWYn0vTwBy6AUYMel2m2//m/dreJAq0cpBs2dBKPvAZBnAZwmcFqm6d9kazHL228uf1u9iNqDNFXhHRFZfanB9/mUNjABINq4pQtAs9mtIAqp+FnxntZXphwQACINvk5AUpAJO+oqdF8AAkCkydcJQUt6Z0Js9w0gAEQat3UIxAPwFoDfKdiY7zv/Bar6Py09vSOQAAAAAElFTkSuQmCC",
            "reset", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAFhklEQVR42u1YfWiVVRj/Pefezc19KbpoOVsLZbkkQg1UCuqPMrBvJ9qkRJ1ZRlFJZjnbpiI1kyxIrCwNS2VOUxD0jyL/0kDNyNwSDSd+pa6a2667bu95fv1x73vve93cffcREezhwuE95/Dc3/md5/MAAzIg/61IV5M5u1hCYnl0cdnVp2VHV/uydzhTqZxsIPeRLBCREaQSwAWQpwnzHan7WmcO+rVfAWZ/yzoBxoAEiePN08xYd21oDXPUOC+R8irIPAAAGV1l9EeIOx1ZOwNwXUvp4Or+YXCnkkqIAFSieXpQACBre8cikCsEkk4qBALSBdN5hPstgqi+M6pcFno+c3PfGNzuuFQAANLDwcy2Qe1bQDwR4cldi++JfXsYjYNN3Etyb4hZz2COhHsHsKadEeUCUiGUkwRHe5mJ/Ku0gboVxEGI1EtqR70JqXakpIwUy2IReZSqj0MwLLofLvMgfzQqU5vLcv7qMcCsrWGKl6mYjcWY+puQirTroU2N83JbkrEweGPTfAOpouqNNnskVDZsQs8Bbmlj52uKMKrkHgRRFirNvNQja994Oi3T5qwhuRAefSS/vLZg+LyeAfw6RNcbE22NcRaJE6CWt84dUgsANbMulzhqV1olOlTL527Pr+1Kd8anjYsJvp+gT2X+tYW5G7rab7qapPIPqkKUgCrgjiRoFVAF1RYBrIydVFgVEFMkQFFQpOpmjIQWDK+Gcp2rl1YB2s/TPzk/0j9A6iZQQVXER1cZ498aN86AmGIRwBgBgOLubjs1nLIU5JW4HoVQXvANMDQ7+211dBmUV2KgrE0EafWYOlqRoEwEAoExpltzbHp9aJNaXQoScPU5Ot+3DfZGds9upGMVDgnHKmZty5NkTpN2NaVRgAw3dAn5bNsbt29LymBvc6YxJjKKj3PPKQyD/IYauRmogtSHfV1xb8QLTnzeizj6fcRRrOuMd964J3jjRPr6yyWGWKkkQClve/mWWv8MCoSCgBhsmXmRNnrdljzhOFr+4u6CBF2O4Ulj1Zu7C5MyKFaXq7VFoloktJW+GRRJYNAYiYMGisSgU+jpaGk9CY1GhchYkBSgqha4rk/Vu/Hxn9m+GBTUuaDE481xkF3ce3pQqBYxkGRLchtUNnhOhFS05vsDKBUCOWWMwMDDoAgMcCIopqJTPLQywhtXYfVCUhuE2rMCKY65vko+gLpkAKdsGFILoLZHjmUl39JG60UFRC74YfCsm0GgCrF88N/qN9R2PCCeJCDWHkoOkNwPVU9ac8pQSdP/8CgAytSTPlV1V1KA4VbuUNUmT1rLTUn9/bn+hpf67rFSWr1NYgUILzor7jmYnMHKwrCQmyPgIoWCga7Gqvph/YZu8W9Zqvggwpx1HeQr38WCEVaD2ho9GWg1N9WaNf0CbnpNIJgSroXqrZEMQlD1imPTVvkG2PbW6HNUuySxtLKzU6vqlvbV7gKjRm2G8hFvqUVqOarvaulxNZNSVXcA5CSPAwHEFx0tza/gw8ltPcJWeXRIIMz1IGckdIHEbrt6wlM3DUXd6Qy2t0+HsiFW+UauY15KRubx4Ds/P+QXW2DJT9MC12w9VGfEKmm1oPIXm4HSHjdNXkmrPHqH4wQOAMyL98Cx3uQYwL0Q2eekBg+hcmxrjP03D4+zwJMCzAE40tuDRF8cLmmQE1A98VyfAALAoCVHRjli9ovICKpGIr/b7Snh6c47dYFdvUAAqFeDEqyZmDRD+QrA198bf8ra9DFU+xmUjHlfNBTBxhsrUbfHSKhSXIewIKs1J/NeP+B6VfIHFx2+HwZrlTq+G4YSGRU5D9VNaswGrJ3U0OfHI1/y2uG8gOl4DJQpBMaBLPR6O4EGIX9QkZ34aPKegZfOAfm/yj9QoOign35bGQAAAABJRU5ErkJggg==",
            "settings", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAEx0lEQVR42u1YW2xUVRTd584Mbz4KQf0xQUMwmCgI5YPXhx9KxPQDEhu0iAIK0iIhIaJ2AhkClthADR8YjUBUJOrEN/IQxYYo0Q81peEhhPDhI0EJKaAd7Ny71/JjOr33Ts+9M2UkTQwnaU56V845+6yz1zp7jsjN9j9vpprB7e3tw3JIriF4L8kJBCdQaAieg+CcgCe83Mi2+vqZ1653jWQ1AeaQnA/FFhERACJCASCk1AKoFRHh0Cu/ichb17uGU02AUEwjKaoqhR4CFIMs9EKZWs0aVTEIYDJJP5g+JsUPkpw8mAHWFgMM/xUZpFA4/YaJ5FD7sbWqvF/AvQ8/OOfdIPbJga/uBuWkn3sM5mCISUdwX0P9/I7g+F173q8Xmsc9wfcrFi98acABHvz62wUAPyweH4VXhHjTMc5r+Me96iXMbpJz/ePtZczCJsAjSeWTmjQjPMUKQpeQUtPHNLl45ZKGPRUHeLD9u/HquZ0iHF1c1JZjUYyVx/3vhSClG6pTVy1/4mxFKlY330ZydEGVCKmy0KuQsKhWK8T9+XrxkRTZVhGDHx9sH59wzHkAZmCMsFqcBCataVx2JpbBhJE0ABPcaZzPFb9HMwYLrjbckFwXy2D20KExKaQule48zud6c6hcjlWIU3qQvKV59dKLVh9MGpMk2UWips/Hyvlcv+9SBvf/9/HiOF4WJ4fII14wd+6fnufOAPhL+BgR6LXfMQP4DNTZjpuqSXjdNR7MbID7w+O1VBilwvrdCGc1r1p1qazNZLMHxjElh0FOKe9z/HzZokfqbPPs2Pn2fpLzfIHYmSbQISk+tK6p6UJFNlNfP+/iiKTOAnmsuMNCIpcKBALRyFtAqZtKhdSPOdUfcinOsQUXW83U1dXlqN5yghrnc/khzomoOTyjZ8OqLQ0S9IxZlmlq+vu6igXXScC4rtXHisc09KoMKVNQ9I3z1V8YX1gkvuSLBF/ft2+E4+Z3kUzYfK7ITJ75iVFzMM+Jvs8x5IMARVUNjb6RyewYNaAAd2ez44b+1XMU5Ex7DgZUKZqODFC5oWwOQmvN8Pw3mdbW2yq66vZkP53gue5hCu8op76AqveLsuVa0j05yh2W7DE9dwGSJjDP5n8RPvgroA9sXv/8mcgAd2azY5y8c5bCsaUOH5WDcTlWwNVyAwU3Gfgu0kXHm9SSTv9hFUnedTmEqbGWeq4sk/8RXmOuxeRgY0NDF4hd4ZsDET6o1oKhPK4WvFdIwr0tLT57VpEYkW3BQbbqJLhonM+FcViqoOC1CfGErWVV/PTihadJfGm/i2PvUguOiCLVyvTRrZl0Z0U244pZQzAX3jn6+ZjtGMM4IvBwkKroMWJWVuyDq5cuOgXoU0FGFLhCcrvSmwFJ3A7gixAem4M4AsmPF8h0BdoIdoUYJRpbN68/PeCfnW2v7twoxDQC76199pl3gtjLr+yY5ClO+dZj9zkRiiGnbNrwwvHg+OfSGx+F8DGBnNi2JfPiDXk82rx1+wUobrVX2iyWUpdbMs01g/U20xmdY7298Hg1a1QVIMHO/jkYVjU9dAza2wyhP9F2rIEHJZA/DlqA4nZ/5CWGNxuRewDcKSITASQo8jOA84ZyErnLH9x8J77ZYtq/lTVCBrzIviwAAAAASUVORK5CYII=",
            "look", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAADF0lEQVR42u2YwYodRRSGvzMZ1NWIgwTRjWuDLty4EPQBor6IC3dZZK9m43LwCeYJIurSjQjZGrygb6ByA0MCJrfq/11UdXX19Sp3uN1MhCloiu7TXfX3d/46dW/DdbtuV9ti3xv14OQhxC3LhAPLAKWv50GgH05xDuKDPwHY3H8VcnDj9u8lLhPi55c+efzOPvMe7/0qKuIwqIpDYAfUc8l4EyjBkYB67gQ3VJ8rz7+977R7C1Qqgw+kenIDyXCgZ0AOXO/XBkiBUk9+78RdgmCmiRlIUHsbcFSC4GSOciW8Cbwpz7fnbBYh2DxkGompB0HPKB5MJa6nrkTLOM5LEZx6qEszrZeBkwTJhbhHDzoXch7IL0Kw85A09aSqB+PddSGZC9nBg06DVy9XZi7lwYmHJuS61d3iNe2vbAo5lSwUzy5A0GmX5wJljekmqsdonjz+8I8ST9P4/AJzTD3UyMWEXInzH2THajCzwH7wQmIkN67OVg8rQQ9p1TS+gMCBXBQPTch0O8qEHFtku/hiHpx4LCbkBpK7PQnRlahlCE5WbzRSu3aURq5RrOS0EMHvHz7g4q+3/lkfbQRkCfe9jWyyPb0ucfriCnhvXoG/rt9EfoIGUXVybR+duO0j1/hvF2/MT/D1my8UT9lE1HRGKbpBUDgN8bqQah81y1FfLiI4n1tglquIavjoty0VcWjIexG/o965/Byan2DKWhNx2gipIxSBq9oKbke8J8x6foFmhfV+maQjNXLBE0xgaUhsvTwEWM0uMGfdI+K+LXpTDWT4Vw+qRRthx+ez/2kC+OqzJx9ZugvcIuLEDUi/ULo0Ty34CPglrC/unL387SICd7UvP73wuFq3CcLds5OD5jg+VGC/ukfz1Svi4HawwKRxgQQ077U8X7XAQnCr1qkWSul5ICi2PUgEluYAOAdBxh2E7nNIPCce3EjrgNNtD1om4mh96PhHhw4ge5VkskySyYaUVfu8unKBKeteESeS3IkT6RI7xmICz85f+ybjj7P4KUsX2X60yf5R+PbX5ze/u/7Ced3+7+1vfUZMzVLjlSIAAAAASUVORK5CYII=",
            "grid", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAEZUlEQVR42u2Y3WscVRjGn5NdG1d7YRLLxqotaVOqRRR0vRDphfgHVBAEpSwruSh41yII1VCU6oUI0osm+AXr4t9Qb0opWEQvSmNoyCb1TsRu/GBTusnOzM77eDHnzJyZndkvSy9kB8LLzDKzv/m9z3nPEmB8jI97d7z06/b882vb88PcM3FfyEj1Yr251NnlLdWWWy/83FwCqQa5Vd0PuFL9TlV5LNMl6AF0CeWhdv3VqQqU4kiAJNWlK9fOUeQUiVlffJCE+AJCVxIiQfVFbkP8pZNvvHZemS8lVWm9WVWeKotDoANQV3EI1VG1Gyd6Q2YCXrp87WOhnBUKKAGIgbGrsOv6J2+/+fr7IFVp7U4V2hy0OVNtkysnZzIhMzPo018wxtLgYkat6vv+AkhVutmswmWZDgFXm3MDcwzPFXyH5WeX/65mZTITkMJiCJEwZq5nQBZLq80qXFWmhhGr2rB0JIB2pfzMZ3+mQmYCikStNTCxdvrpn/9UPAJ4qsy2hsio0tYmo/PysQ+3zg1uMJkxAyPxBWIbbascfnlkDtRfLhYUrSpZ8LtYPHb6t2mbI9/ToL1qxaraGIhY+zu5fNBGT4ULQlyBss6TVWLnCp1WbmKwFltm7Ix1ZdAyO+nu4vA/vyO2MJx49ujoajLpxDL53eaX+/8aDNAfIIOM4HzxISI43rgOOKhJWzQMojZacPa5hq/Vl2Yro2fQgrEhY6b19RsnpirKQy34ckbZcxKZi2Br9eXZCtA9CycGyaBQUo0lR5Ceg4BSXHlrpgIXtfjciyDD0dNmrf5FOtw9z6CBDPYoxdVTMxU42qRDmGog4bC2+VU2XL8MbiR3jpRtLf55EImNaCNVvPnuvgocBiZNJoOFU6v3geu5F595b/Hzra3b77TutvZQBEKCtKEEIvqahnywUHAfe+LA5UOH5+dE5OnwPhFs7BzFavM5qI7gqYdXcGTvGoTSEMHFTz86ez4LNJcFuP/xJy94nlckg/lHCqDhQIJCAEElACHhuW5up3X34IGDc7MG2tSp3BYOFTYx/9Aa9k3+YZ6zV0Reefn41Qd+/OHqleH2YuBoYAxhroQBlJABtJiq4SnYabX2hO0nYzHIYxd55aTEQxayOPLZY0Yb6GmOcXj9MgQys2qeEz1PAKI4AmDSHLQ5WOaozTE0aG+HxmD4Z7UdSehRDJq9NnxT3c7IXARHY9CCS5oKXi7d7NCAZhZmm0OXuWBBRe1NLpRkJv+TweDN0cOcJMwxiIVuewzOQCerZXhkg5E5pJijZU4vKCQM2TC9Mjl0BvVNkTlJMce4uV6r185k+Nwok8MDxh6SZY5d5npBhsZSRtFIBvubo2WOXT/VkDb3zELx/Vgmh/6xQGI7bs5azWR8wZjhrVvFjKGcms2gNoYHhHwfjhprR4mCnQ43WSi4sdHSb0fxfVDkm6EBJ8Q7LSLfAmj0MxdmiFifnn70opDr/eB0bYBc/Hr5wgfj//2Nj/Hxfz3+BQZcznUiwqNPAAAAAElFTkSuQmCC",
            "wrench", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAEG0lEQVR42u2YXWgcVRTH/2c2DRJRxLSNSVNa21Bsg1oEJdqadLOL2vqgUIrgW/2oD1ohUH0oVYL4IAQUJIi0Yl+iIhRBUyGF7A6skSIGwUpjUyutoC+mqaa2utm59/x9mNnZr0lNdYYg5L5czt7Zy4//Pfd8XGB5LI+lHZLk5lt+yO0RYhcg95BcLxCo8oKIMzR1R3pkMXs0JQHWfSa/jcD7MNhEACQgECgBUO5ScA+ApQHcPOVmVTkKxQ0I4eDDAaDiJ0f54pIc8ZbTbhctvyXQAvpwPlUwEefgcMfZrZlfFrunExsdKdbjB9aghQZQA8AK1AC0gBpMeyXdfj1wsR7xpkl3JwX3gVXHSYL+8U6nmmT7+Z7sxevdNzZAtdwrIqD6nkMSAgGVp0Sbsmd7eheE6yoUVlnPexNA4XwmcyQRQFq5l4G/MXA+kgBFUmq5oPKuu3K+ZFxQukm5G8CRRHyQFusY+pyAwayGd5YUhY0nTqyu/8+6sUJ7cZ4nYaSbBhCL2xK7JLTiqSFoAQZzlb3ZyIqTt4+Pt5W/7xzNrVFrJmjR5X8nUEObnA96nAGkI/Q90vdFDe0NitSXnaO5PqYcoeEXsLIe5e/8+cdEANeO5Ydp0VEOfMpK4AOl2t4ISAGGzQA6WQMHkJyKHXDt8dwQjDyv9cpVbnGtTW4IlZXadbU6HCvgms/yr9HiQIQSQe5leKtrbBBSpWywPvHrk9lTsQF2fJI7ACuvqEYrp3XK6bXXr3p09sUWqNuP5QegMqSBj9XEvTIsa6FrfkdlXSBFKnfPPtX3fSzFQvvHuWcB53DELQ2VKftWWbmG9Qr0z2r5yKV9/adjqWbaPnKfBvmeX50IQIIUlENFlA3KRT8jy8rA/y5D4VJk5OYmHL+wN12MpdxqG3GfIPkhCKdeuYZbW1FwRgQPzDyTPpdoyb/6qPs4hcdApKp9qS7IhnGPJIQyAwe9s8+lzyTak6w6mt9FlU9BNqFKIWgEXLiOS46VbbP7/xvcPwK2HnazAD8H0ezDBNVxqBwqGSO0OSdIPfjb/r7v4shSC4aZW97N9UIxqormhtwqERnCt+cA9v8+EA/cggre+o7bQ2WORItUKRX4VlSvAQBXxGrf3MuZbxLti28aHm9NaWqaytZF5lYI5Qoss5cP9n8Vd5fYcMRSSg0q2VrxqWpI1GUIgJC/HIudfxyKHy4SUC3vd3jtDFCVIYoWeOjqofREUq8TjZfEyI0aKKehggjquiobAkt9tDiYSQwusuSnwWTQx/plu1dbvgfleUk9zRQHM/mkH4+ciP77bTVUv5cIGh+vphEyWuJjxdeTh4sE/PPVHV+rdV6oaYC0oiA87p5/Iz225M9vKw66W8XyJUIeFoUHYFIMBubf+veJf3ksj//j+BvTxzeAtZdWOQAAAABJRU5ErkJggg==",
            "shield", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAEvklEQVR42u2YT2gdRRzHv7+Z3fcSi6RRpEV7EKQqPURKBBVRemhLpQe99OJFD4KI/w4qtYFcFHuQ+g8PYg+KIJ482INKQ60l0YPSUlSsiJSiYkVbwVJj/2Tm9/UwM7uzm5fAe02sQvYyOy95+z77+f2Z2QVWjpXj8h6yVBda9/bcJuu4WxxpnU4ef3z44H8C8Np3Lm4ULy8a5WbjCesA4wmr/AQX9Nnvd646fFkA177LDaJ+t3jeaxUQp7AKGMc4KqwHjOe+gjpxdOLKY8sL+BG7V/2Fu43XrcZjiyHHjKNYBcQT1hPGE8ZHg805rePX1nHKqE6Nzo7MfPy6XLhkwNF9HKPDFqPcapR3GcUwfDAk1agwKjA+GAuwqOdto05hlefMnM6UxJRcmJs6sHftN30Djr7Pw0KOC8OPGgKihGnAEUajKcXCBl09t54RNp0TxukX+99ac3svjmIhQON13FAAVRhKDVmNCqvx85h7CbKGb98cw9iYKyxw20IcCwJaD4gqJF2MhHjUo4a/G49gMRlsw+VjCxJa33TfgMYRBgByA8zmLVM1nGYwAd4mU1laiCdsFZEBAK1nZU8UECLeffPHJYPLDVpNZoMxq/VNJqg8/IMZTGGAAD7mYv4j2szJRgG5XmFmqO4ehTeYwWhOqPE8hS+zV1msc7ERxqrK2YBNLcpGwwPmYDQHaSR0Mms15GTDiGv3yVZ1Z9Wb30zfgIUHkJmTGF7Jc0mbYTYNc6FZm3kGWX/v0qo4QIUcROyH6aJZTuY5yB7V3Go1ptXk0/f6B/Q4J6rDIQdRVzRRhydB501c2bDWOO+Zm4Dx/Lv/InH8wxDrWBlEs7nq/JWlXmGysPdYYWxWMMYTHcXpQQBPCbFOCIDJHCCMVcveuZTmNsu5ZtibBjskSuXvA4RYvzKUjVBC8irOw0zpEWatYCzbLaVZ3aUCpSe6iqMLcixSxZ+FXQhgnaJo7EKyrVO+W6k3qfXm1bPud16reUeJjio6BArVmb4N4rwetDav4nxlwby+WBcOqwIKfTIzF/+/Q6BUoqNA6RUG5kDfBr/cs/qEdfpB4Qkzp9XeLZnKjTbMefbYvMacc9GcV3QV6HiiS3nv1f3X/9o3IAAUKi8kGJvCm+2Mi3qHnMEyC3+E1fB5gAvmOjHMw3Nu92IMiwIeemX14cJjbzvHbHP73sxBzaFCeK0juhEumYuQLz3/6fpvBwYM20H/lPX8xTj2CGsG5zV79mD1dFc4RVeJrieGorkw1+Odq89PLMlT3baHfhsTxbQoR8KqwtbKMn9bbwkUSpQa20l1TpSep4a83Dk5fcMPS/bYuf2Bk+NGZVqUVwjmryh5VZcArE8thCgJFLF6C69nul7vmJy+8bslf3C/7/6T46L8UMg1bYMSYYpsLJXRIlCGFeOnruM9EzPrjy3bm4UdO36+DsQUFBtS/ysosAxQVjUYi+asD2OpPLIKftvTh246veyvPh7cdGLo4oh50hK7rGIkwRV57qW58lQHeO6as3+++fCRW+f+1ZdHj2z/cVQ9d5XCx6zncAHAajLJM6Xyta7ze3Z+fvPZy/r6befm4yOgPGrJJwpCC/Ll4c7sG89M3TK78oZz5fi/H/8ARVXi7Y2mYkwAAAAASUVORK5CYII=",
            "camera", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAGmklEQVR42u2YW4xdVRnHf2vtaWGmLfTGtJBeYikpOKjFklgNF/FBwMiLiZfIg6++KAmN0Qga6pOGAD74iCYam/joC6VqqwUfaKEkbQO0NFaatkzpjdLbuey9vu/vw9r7nDPTY2dKjCamK5msrD3n7P3f/8v3rXXg+rg+/rcjfNwv7n6q/I4FfmWu+a6ACZxAcjF1zSUPfPfrz41s+a8BfOOnnUeTh63mGUSewQSmZh3qdf2HHv32C3O2Xeuz4rV+Qc8ouocX3EEEXEI1OCngAoX+dVf9OY/Pfxwyrhng7qp63MW6/HDVIDMIExmUT73uAuCu330/fes/JvGBzZcfE8UzlXG7Ajc3siXXgKz9OWnAe1f1pHCBuXDpfOV+2Fw/2fTijVtnDfDg5tYPnfDzxlM+ZWYKiOnrPhgwB2OIJ91xieTC5JgLuTb94Ddjz88I8ODm9kOCv6baU0kNU1OZSy5EHMKomvT2QLkyw1IgueNAMsdRPYOZK7l/8enfLnj1qh5U4OnG8HnOnnICXj+077m+17z2pBOoXCSJyoxkTnLDnfrzWV6h2qvg7jgKjn40Hc/I9Avm+qwTe56x+qFer3tga5ALVsJtGwrmLYX54/n/F06KD084h/eIE/9MKETcjRAjK0aNexZcROVl3rwwj0PtefnlcvzXzwjQFRd6k8YBcE0JaWRjJHD7lyKr76tFqNmWAktWBRavjKzZAPt3lrz+col7wA3WL+twk18i6DL3jpzjXdbVLw0mv3UWAKd6yocwOW95ZOIbkbGlATn86bSxc7LkrVMl1k7cPb/gvuVz+craMT714FxuW1vwly2XOXtCqGwT6EDZguS1zMLd0ZDAXgmQMCBvLrQ+TebxuwOjiwOTbfHs4ZLdJyu8Y3gnobax43SX7e9c5KX9F/jxQ0tZvmyENetHmDzWYteHBRtHE6ESu9rjOKqDldM9Cw/2wV0RBAUWrICVX4i4w88Olew7U0LpeGlQ1XMSqpxd77V46vwkLz6+inseGOXtPS3ePh44cOlWRCDGAsnqTjOcwTiMwcaDDbjB+rbs0xE5vPRBYt+pEnUc71gG2TVUg1RyVBl7j7T4455zoMDE50ZJckqrMBmVGSbvt0vXzAB78vr04ptvMjYekGD7sS5qG95OqGtYO6Guo64PgBUqjT/v/Qg3WLS0oEoV5qJKhrmRzHoyawiHQzw4EJQBD6oGPbY4p/HQ6RJrJUjCK0elZYCl9ZhUDfLg0RZyWLRkTmbMK2IYQQ4hBNwSIg5lcKgHNcSDjTerrogjITPWNjx5Bllmma2bZw3IjbJnJUhmFDHgwYgxIE8UcQ5iOINXdpIB5npgB0rOhQ/ADdbeGLFWDbKVUMfwjqFuneZulpnSWXvLDchh8mgn92AZkrA6GKa+zDN70K9s+P06COdPCDk8tnoUtRPWqktMK+W5naXOILPcX/v8OG5w4ngHk/d6cgPSm3YqzSbFA54TUzqJORzbB6mC+1eMce+SuTWDNcg6MF4HxjvGAxMLuf/OhXTbzhu7zsFASWkY8zrJswJ4ZYrV2847gYtnxaG/Cxk8sXEpRTez5gNye83c2A0FT351FXLYvvUkH51NueeGXAkIoceo/RuAQ1rdwMZAQ9YE/rFbjK+FlbfM5W/fu5OX95/jlXfO89aRS4jIxCcW8ODEQh7+zBIkmDzW4fXXzoEiIUZcIsZ8LCAUuYOEYnYAh3aQep83uN65xbhjY+CODZGHJxbx5bsW5ZCpv3Ewg9deOcOrO84iD8QQQRCKAneIRd795LXPksEhzNk0BnNwCvbvLDlywFn1ychNiyM3LylAcOZUyZlTJfvePM/7R9u4IMYCiIQQ80vEvL8MIaI6ILOsg5paB13TwDW7HSeEgtPvJyaPV5RVRXKjm0pcorKEIwgxy9kUZdWgFAihwLIZe5vX2dTBU3ZV5kK/NCBCiKBAiBEIFLEAAjGMECmIcQSIAwwWSAGI+QWIubsAyf3kjACT2N9jSoOp7m+JfODgkxkqQIEYCqCgiHN61wORGDLIEAtEgKLACX1wvfuxd+ZzsfSLwXbnms6cejuQ+uiIFDJTIdRMNUxGQn09yxrz52qZzZXPPBmkzPTsjAC/+cs52z2waTDNU5mrDS0NdILsnzBFzkbe7DVR1CUGoKgV0cB97ck/bFu9Y9YH918/oXWYb3LxiEkrG1Du6hXVhsWpMql/pHTHm3NvU+y9r0Byvefy7Ur23O+3rXn3+m9518f18f84/gUzknrds3g0rwAAAABJRU5ErkJggg==",
            "star_on", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAADTUlEQVR42u2YTYhbVRTHf//7hmrXggvpDB0pxcZE7cKubEJduJmNXTggKkqhuPNjYSl0kKkMtOBWBFHpXl2MSIubuvFjMQYanZBFx49BcSEiQkoRmrxzXCSTmZd5yXvpPJ1W5kB4JOfm3v/9nXPvOTzYsz37H5l/fuCQf3rgUJFzhsLEXZl+m05YQ9GaLx+8UNS8KkbcTImYJi5hAuQQl/X0L607g2DMWwNxLoglOlPn7wiCPXpqEksgiAEP4DiusuZ/aO0uwVjnMQkXPYIBHLAgLCzuKkFfnikhNfEg4v5+E085sZX1/O1T3BlBhUU8CKOXe9bf8+C7BNGbu0LQl2dKEDUxhIe+qAE5BgfGcLqhrFOt1n8i0D+bfRSzMh5exji+mXvjnnyJRe9hvqrTze93LNAdcfX+WbpTFVwVPJQxVXAdxphKENsM52aYt/kT4zq4rmOs4lET81U6UZPX6z9LeKZAv/rAU8R8gGs6hcQIUQWMM/1KHF7SGytfjD8kMR8mxZGxKGPGhRGiUuZzTRO4lH2KTX8kJw0ZRNL8w8+c88X8ni0w5hQebkxGbphYyEk4If4GxulMgZr7rYGHKh7ak5NIG5+DrKsNVtXZle9yXdSaW2/QVQ1COyGKoUUYIsE4YhqVk208qunMt42JKolOrjcwr4Ha/V1OnpM+JNbTyHlNZ75p3Fap08n1Bl2rYWpPRG7Db2GLf+MzEDuWXO5arPn1BqiGa/Kc3E5sg2wbH09uomZB82sNTM8mcsiVEr7EvTbmFEfPZZHbsKkJiuK+7Y2AMsRt8SfSwu4pvt2KVUklkkXOt3Q5Hnq/EZXzLpufoIfK6FpLdq1NHqR/QaCpPLpbyVFrk/5yof2gf1Tax03+xhRy9n8Z3QyG/bVfi61bxeTgTUo9cVndSe7aHeC+h4o7JMbDOe6/Os4JYk5g1DPvyThfmPPloEePjC74XIOwoNfqV7b843G/eGwOwhLGYyP6vwIFGvtTrpDreDinV+ufpCb32ZXLwGVfeuIZzJfwcDhZHsO9xYXYeR9Tt19Pf8TDC/x57YheSReXELrw1cfY10dwfxHXT/1w36ITXyr21dq7lQf9naPVHc9z7smqL1Rn915W7tndYv8AMd+03ekzKY4AAAAASUVORK5CYII=",
            "pin_on", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAFPElEQVR42u2YW4hVVRjH/99aa+999hmxl0INunjJS3khb+OlsClCCnqNSEqEKIJRFEKKSQ3RfBNkxnooKSofQhJCyBdhajpOI6h5oaI3fRvRAa/jnL2+9X097H1mzoyMzoxOvswHh82Bw+LHb323s4GJmIiHGzQeh64+W1kRBNtU8LoE6SahX/rS3k3nFq299dABG893LSTPXapINShUABGFBpwjDq+camq6MprzzAPXx3xIFanU4IICAqjIwgD6dUl7+6MPDbDx9PF3IJitBVQOqajBatDnPKMy+8jIIR8coKoh1R2DzCmgQyCFdU5stTL/52NT/lfAxj8r6yTozGHM1RkFJOgcAXWOBNI8KHvC2DEo52qQMiQXa5BeZ1Cf+2Pe9x3Txh1w6cnKOhWdOQJzUAWsJyRs4aqY3sDoWtV2/KnxA1Q1YOzQgMGFUWeuBktCsH2EyFu4qkHCDnFmnrTWdK74sv3pcQFcdqJjq4rOrJlD0fcwBM6wgctMYc4gZofI55BJZh6f3FfueOmz9klDz3djBVvZ2Zmy4U8k6Lb6HKtVbz2cYwNTJURiYTIgDhYmy79bD0RqQB5PuPKk/QDW3xdg46nKCgm6wYfwlgZMziFksLHiesGKiA2st3BMcN7AsYFjQsQWLhBcMLAMOCGI6vIxGWw83zVFM36XVDcIyzwVggaBKt1hTotCAAORd7kxNrCeEAcLm+VPx4RYDAwjN8sKJSqPCnD1+cpSCdgunt8gBSQANWOqw5sjBiK2sJmB84SIDSK2iHxuLmJCHExhMP9YtbhJ2YkRAy45efIRCdUOCZrmOSXIzeWGBpmTAXPEQOQLU2zgMkIcHJwnJMHmT7FwHkjEwgbAiQFEb4dEd48Y0MW3ZwlTqjrQXDVIv6mhVaoCGCZE3sBmBpE3iNggLswlweZVGwyiYBAHQhQMIiF4hO6ecvbajy2Lz45q3Wo8WTkjQRZpnSHhgSqthyQmxN7CVoGE3YC5jFAKFrEnlKSAFYuIARCuXKVs7zc7F+0ZVtTdADMjr9qMOlRkbv9eV5drtXFGbBAX5vqvlR1izs3F3uSQTCgFAyiuXHe+9cy0bM+pD5b6+1pYn+/oeIxIO4R1bn1/qxkkr4g5GmQuYYfIE0rBIfaEtDBohXpuEe8/Ny3bdS+wUW3Uy9rbp2ZCv6no7Hpz8Pm1Ok+IvENcmEuYkHiLmA1StkjYoNeEA99uW/DeuK38z7a3T7UZfpcgsyAEeEUcHGxf3teiqkESHKKMkBbmysEhzoCq0UMHts9/cywTa8Sz+O+mpu7AeBG39LoWfc5kxUTIDOJgEWf5lhJ7Qqn2DC6Q1Y1jHamjGnUzviu33DA3J19bC5gobxPWE2K2RdXWCsEi4Tz3+sif+LplwaWxAo7Y4Pr3L7Smcbl5Epcx+agg6qWbNXOuGGP9/a6AjJmQQb64n21pRIAfbe1tTeO0OS01oBSX0cDlNuKwwIm9lMOZfHzV+lwwiAKBgJ6vdi48OK6ALS3amkRpc5o0oBSnSEvltqM/rdrY9WHTBd/r17hgLjsegEw0h0vE4KrJDt/vvmnuBQegGUAOl5TbfjjwTH/CH9/8wr+Z+jVWqMcxIRIa2FICpKrZ7nEDbGnR7TU4ALDW7Nu395E7qvHYlpX/9KlfY4BrNhCcGpgA3LB86sDuxRfH0+CW/mZJ2LdrF20e7odHPl7+13WTvQylaxQUAbh9yfRuehB/yIYFJMLnAG6o4tO7wdXicMvS05cbwsLuuPfti7Y6/eDuJV0T7+YmYiImAvgPkDuevJBkM8gAAAAASUVORK5CYII=",
            "ok", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAFfUlEQVR42u1YbWxTVRh+3tu1Hf3YZHQyDYmGiBhNDIkkOHEzaBQQUSRsMcTwRwWNkCgbAQYhVYIJUTQuGCXG6B//+AEOY8YPGCTIlxmKi5KJYGTwY2DbObauXdfzvv7obXvv7elapsKfnWQ52Wn7nuc+7/O+5zkXmByT4+YOmugPF/++zuv+e9pCpVQTEd2nGCFiI8QsIqCIMCIiOKsUfTFYXXfg9Nw1YzcE4JKeTVONlLuNhF5mRkAEEAZEyD7Dtj7ITB+nx9xvff/U5oH/BWDTL2FPOqXWKsZWEZoqLBAxkJkJzACEwCwADLASAI51MQaYsT0aVx+cbQ6n/jOAi0+Gq7xutY8Fj+aZKsKcZP+s4Jzfl450Ba869WT42r8G+PTPW2dTmjqEMVtAJjM65jLh9Mw5wIIgjF6kjWdPrGjrnTDApd3hkIvUcWbMEqE8Ow7mMpsDLACYMrOOOQGErXHoXErRwz81t/1VDINR7IPV3avdLlL7mTFLkGFCcpvaZxtDYmdOzHVhE5wZx5TD3S6RfQ/s2eO+boBXML2FGfVi28S+aY65ouDt6xYN5v4HaD6qoy3XleKmHzfXjqqKCwIKZjWn01KBxkwNmhqzpDnbeopq9Fo67Z7Vs2rD1bIYTCr3dhEKCuvTlWfOwhhsBaBhDgUZsMSrIhp7sywGm7o3VifFe5UVPPqqHI85w6GxksxZ4466kzT99JpNg+MymFTuBaLgyWrLCU6KaQ6kBTfV48fnj72ADx9Z6ciAMy55Ux5aUDLFLMYiW3UqezBbejSgrGmt8Qawu/E5zAhWQ0hyhZOVhz2uQEQWOfFUOBdEMCerFRZL/9KdHLnPLVVpztMqA2hvaMZt/iD6hqNoO/atDXyRPjmnNEBGXS6tyIDIPyEKtCUsuQLJbhqqDKK9cQXqfAH0DcewrmsvIvF47gRyMod8nLrSVSxGnb2foaCPrZz5IHY/9DxucU8paCmhygDebViGWp8Pfw5Fse7QXkRGRjB+s89loDRAZs6lDxpjwCyYG7oTM6umYVd9M2rc/txmtZVBvNewDHX+APqGYnjtcAciI/HCE8WWAbtcyuiDRr++j+U3CXfvx+V4DNN9fuxqWI4ajx+hSj/eaVyKWr8PfcMxvN61P8Nc0RMFuqrvL6lBVugX0B266sz2r9hoAi3H9mLn/Gdwuz+ItxuXQkRQ6/Ph4lAMrV2diI4kTA1LIXO6Pprxi/1lMEhnRMscbFqLJRJoPdqBy/EB1Pqm4Fa/D5eGB9DS1YloIqHtlwUnijhOFJEzpTWo5IBdc9ZmDJtrGUgkseHId7g0NICL12JoPXQAMTOtdg2TPl4u/WZchW9Kppik8jBLalQEXrG4FZuVsvi9aCKJlzo7HP1R9E7b2eyt8ZhS3oF4V0kGDz6+aVCEPivP70FfnUUZg91YWOKJ4NOz4cJ7it4PplUYgqTjrCwxa6vSfAidVctnRgRJ8mJb2Yb1yJJwPwvt0Z7BSgrSZXMt4zxEvlptzAGC9y+8UugFx3XUY6S2CaOntN+zM6d7qMJM5KuYQCdT7HpjQpemeV/vnEGUOgEYM6xOWWff8wwVv83l780mc0TnK1KoP9faGpnwtXPeVzvuF5GjIlSVcy855mw3NDNtADMVWCrr98wRIeWqv7B+/fnx9jdKATy1YksPXMZMYRzXHX9s3tZYcx3QXRdMWg56XGP3lAJXFkAA+GF5W7S7d6yBFV4UwRVrv4MjvVJEc+ZDXRXB6j9i8YW9a9ui/8vLo9mf7AxWengLM14FU6D4G4U8gwIaBOMj9yjv+G3jxqEb8vrtrvZ2rzc48oQoNAvTvRCERBBiIRJGREARZvwqyviyZkqg8/Saib1+mxyT42aPfwBVK0ZUe8gSlQAAAABJRU5ErkJggg==",
            "warn", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAADpUlEQVR42u2YzWtcZRTGfycfzlcSZJAOEhFHJIKYgmTZXVC7qB/oSjdi/aCKFlpJq1AX1Y1Ci6ZCRaqideGiQksEkSL6FwiVFARXFZVqUbpoE9p05p6nizt35t47dyYTM0lE5oXhct4z953nPuc5554zMFiDtbXL+nWQfigdhKHn5MKkT+2h5SP/GYD6fuwDYC+C8CMQ87Zzef+WA9R3pWnMFiVhGHJhgBzM2W67ls+v5/yhPhB4FBfmQCBMgBNeTesO87oA6uzYrJyHURhVALkIbYFsp77Oz24hg5o3NcIpwEMG5WraaGh+SwDq29LTONMRGAUCtybY0AZJ01ooPLWpSaIfGeXv4i841XADojBbwg4TBucC/1y71/ZQ2xwGL429rIAqChkjFtamBl2YwqwGqpQLL20KgzpLSbXibybKRImhEEyUKVJDk0n/Za5fu9OeYXljGbxRfMNEOYupAwvTzJ25vxOTZXL51zc0xFooVRBzYZ2zRFhNcO73cc79Md62H0ukA/qyVNlABvW2XPk0cxEIdycIAuKlJwnS8u71tzYEoE7npnA9n65zLZCGuyMpBq49gUy8oJO5qf4DZOhdxHCcmTSTSQaTr73YQw0D7/QVoM4UZ0w8kR221jUIggaDaT+QlMOT+nx0pn8Muo5l/WgapKSOGmzJobFf51hfAOpU8TG5diQTIltjQRCEOsws2m2y2KFPco+uC6AOMyT5kaySkqWxlgatmwZbb5hAR3W4O4buDN6X320wlSoVHTX2wO1XmZlcijHVYjjSIEkmp6iMPvuvXnX6jDyFwq9yrxhGW8fcaAxCO8sft63ZOLR/3y9ZKbjLdnN9bQzm8vvlqnTW0Koay2CMDCatwtLIvjUxqFMTZdVWLhg20fnJk0z+dWWYuW/uwCXe33WRbcVa9n1ts4swsyvU61V7jcu9MVhbedPEhBqzhoK2OtZixMPm9PT5W/np4i0s/pnjq8XxLoxlXANNYCOHegqxThYmcV7tWMeCxoCU2p+9+yrbSjVuK6zwYHUp5Y8NUo1OO7qPZiL5Xr3H5Koh1he5E5JejMIRdcdROKO5N+2Pd9atCYqUv9v3DblODB/0PXE8I20AxeOmeNaxxqzsPcvBQiZb5z2SxtMG0Jy6Yp1xc4SMDm2zLcNPD35rMqrWDTdW1aC7jie1k9JQSns0hB73k+lXD377qLcy8/HoK2D7JN3TT4118f9ssg/tkB8f/J83WIP1f1s3AW+NE53E4W0ZAAAAAElFTkSuQmCC",
            "minimize", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAE2ElEQVR42u1YT4iVVRw99/2ZUZo3pj5xCGVCsokKEXIjtTGiLGoRNLMoMNqYUKssghKZEtu0KgiSkApa1cJsUUKRkGZGSSIl6lhgm6aZUef50nnvzbvntPj+3e/fvDdTGsHczcfvvvvud+75nXvu737AYlts/20zC/2jPn+4F/1LH7LksIHukliFUCUpQFMQpyCcpuXHvSsvHjKbTszeEIA68uRymuYrEHdI7IMESQAEkfBieoNJ7zexBuG9hm29cfOjRy9fF4D6ebiHNT4PcheA5aL1+uWDIuNx+JQbXwa0Z+nVi++YkdOtfw2gjj/VLztzQNT9PiMxpjxwcp7KiBn2gzrYKNttKx/5/so/Bqijw0NC+yClISOBJAwAiojiFFMOeAsI6Zj2jMjH+584cWbBAHX4sSpLpWMS14dMhS8XQA9YLAaBgEH5GnTiSA6CpHPG8r7KyE+TeRgKueB+3F625dJnEtd7k1pAhGTDlygrJgEQpPUAZ8bBhuLtBA9o3z3leQPkzOROWLsZwUvl7NIAbE7M4Cmv342DRShclO6tLWvtnFeK9c3wKqvmr5AqgdYCDZEWJtRUADoZ51uPy6Dx54NwpdQurq9sOzXRFYNWjT0SKwEzDFdsHcbkMJFklE5MR3tJpv15ZPtnC63Xu2JQXz6wrF1eMiHaHnRiymfEINrN4S4Pdjed3ZuypCgm2SwssatXjPxWm5NBWypvkbU9cc0FacrWHn2mmKHJgGF10K6RennVbOmYYlptjayA3iTMSp/NSKcLJhonZ5FMjKczzsBuTeIppVIsbYRCn/J9LIoReFv+ceY/PTN3++mPC/rhz8fw/9rYBUA7kL3bfE3dNIhCZR1IouCPKxg4sQCT0JgxXrprY7DT53KOR8JAAx0BQhpIMhUy0XcrypveBHqrKMZZR9F/JrIRl8+1P6EjOzyQGcxTXQBM77Jo9xnbBE3ZY0qCMcZj1pgQTNDvxs7skbXkFBhdMMhxSYNpTQms/w59ux1YNuTNFTDtIYkYgUKNhYYtQNNnwekxpxpKaXm8I0CS4wYaDPwsuVLWLwD1C3MyneVz7jhX03HfxHgXJwlPxi2D8UIg18+yLSdrXJ5vku2TnQGKh5TwOWUdT+FLbPbxthDfNPi0Y4qbM63D5XKhCaGXCa0w3G30NciUr8Ur7khfKd9MFhJS69Lk9NcdGVwxcqIG6YP0im2q5Mpm2macGBlM2/h8pH3/7lG0uqpmTNuMQmp0qvvy68FEHej0C4kzGoRkG6VZ7e66YO0b+WFcsvuSZ2VWnMVslDYmYkE2UYlbApZvDbz018S8Kup269pukqfi9eAcAkeyXsxjPrXhjhNXX1vQpeniRxvWGLS+A7AmcWam6r7QN1MXI6eOlBtbQDpfYHHzLS/WpxZ87bz04dAGGR6B1J99tfSPqZzbneBVQ4Jzu/PATwl289oXmufnen+hE8AVT589VVZxnchjkaYY0xTybncZ9SFpAegrNIp3dAI3v08foyhMrh18BtJeiKsj5hj3NffLQiLdoCYE7lpTb+w3o+B1+Xg0ub9ake15VeRzAPrS2sqMaxLfXdKe2bvqZdRvyOe3sbdv660U6w/C2BFSd0KqAqpCMiKnAE6J+sVIn/zRd+2LTc9iFottsf0P29/MH7HtuGIwmAAAAABJRU5ErkJggg==",
            "restore", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAFsElEQVR42u1YW2xUVRRdZ96FdqAwSjGAWsUSQIICEgRT6gdijCZ+lB+MidFYDfgKIaIQUiGYVKMgauIjRr/LB+IDCVYlgoCPGgKRkFpIgErKMIS2QOd59vLj3jv3Ne20VTAmPcl8nDvn7LvO2nuvvc8FRsfo+G+HGunGB3czWiH6AdHSSKhZFEmAKiEUgkhRJEWq44S0JnvG7GlvUvnrAvChr1gdQeFViHqGZCVJiBAAQCFI62fNAVJ6IerjcKDw+tcrx1+6JgAbWxmRsbJaCzeAqKYIABjgCIhzPsBzBVzSws2JMfH3d6xQuX8N4MrdjPdrvZPE/fAyBDqYMv8TlGDS+MGY70rH5PGfH5vY948BPrKLdcGA7KJIncGEAFQQismQxZh7boC3n9Oxjsa6EyHw0X1NiRMjBvjwl0yEUDgogulwMeRlzADjZcpwMyEEUIpdYUegUFiy//nJFwbCEBjoj6d/YzjEwheiOR2kcXIxEoK0mHDMtdhgxZ4XQVrP3fvuyKvAznkfMjxsgBe6CmtEuMh0h2nUAmm6SdM1v6lSYXKlKs5ZBO9e57JHLA6kz68Zlosbd/OGbDZ/EkCVN7aKc6cbAdw1SeHlxRXQImg5kEH7X4bsiaYnu0vYg+rL5jH96Nqa5JAYzGTym0lWiRbTLa4TG8bFjrH6qQG8siSG8VFiYoXC+vtiqL8lbDBX3Gd5oIQ9LfFQQDYNicHGVo7LBHNJISM+fSNAETshACydFsSqBVHEo8Z+klBKoScteOdQGt915gZgzm1PhNmgZCe1r7utd1AGM4Fcg4hEfDFTIobqpwbw7PwI4lHgas7MXgC9aY14FFi9MIalt4bg9IQrux2xCjKqJdxQ1sWastwGgWJi0DOvnxbE6ntiGBcF+rLE3s5skcG2U3n0ZQTVFQov3hvD0tqwwZRjv2i70ljqoIHlZQGSnGu4g+bJ7RiyXmK5tSpC9GWI7Qf7caxbigweO5fH1p8y6E0L4lGFlxZXoKE24rPn85CWueUBatY4dc5mztCxOxMKTfMiqIoQPWli26F+tJ3MF2PVAvltRwZbD/SjJy0YF1N4akEUdYmAq0b79BKs8eIJ+RlEjVtK3OofCgYRCRIX08B7h9PYd6pggqIvofZ2ZHHxisamZWNxOUecuaQ9lUjcFYlDACjaylIpqWO/nM2j5UeiJyM4dl77aq31Muv5r2dyeLK1gEv9GldzdCeKV1dLDD9AspvkzWCJ/s48/f7TOcfJ4arN1mGcXUxXT8HX1TjtFbscsru8izW7Adzs7+/K6Zgdg8pMsMH7RZt5W1f9AP1JAh7x1UxfRSmlYw4GWaKCDGrPXKd5ZChZvMfVrWjLXY4uxKNjIizGkB2D3q5mMHtmrFM+L+vikOYPWUiWUNGB+zubsWKP51hr1WAj+53NqqezNmPQtJeLVRS+L8tgW9OEXkJ95urvPP0fPBXB7u/scudtFLTDnreCmPNPjzfPzg2pm8kWdDPIjDdm6OoLneWQOHmxgORljeQVQUcyX9znr70lYzoTZHjjsFr+he8mtynyBSlmWamsVC4dq50QhIjgVEo7JMjufiyd9d7+KGw58/bMdUPSQTtbghtF8g0k55S6nRUrgUPHOi/knd1JcZ1ZxuyYdNgDeVhY9dqILk0Lt3dNKeTUIUBNKaeLViPhevlAHTSVpYudBRVcdO6tutSIr513v3l2DhHYT2G81K3OmdUi3uymt9Y6K0+K4KKurbM6B3t/oBzA39dOPRrOs5bCg4PrmPiy03f7s3WxTXJqRjlww/s208zA7ODpJwBsEXJSCR0bgDn7CwSESRFu6Kqe9QmalVyTj0d1LSeqApnoeoqsAlFZ5rZmxVyviP4gEwltSb0x4/J1+fx2+3N/RhHHsoDCChHOpCAhlASoFIUpgikK/yBkx41XMt+0fzQ/j9ExOv6H42/SGsazLATRPAAAAABJRU5ErkJggg==",
            "shut", "iVBORw0KGgoAAAANSUhEUgAAACgAAAAoCAYAAACM/rhtAAAFzUlEQVR42u1YW2xUVRRd585MG6WdttNppw8SkYAlSLCmJKYBE1Cj8MGHifUDEyMxQaLGRCtoActLECFqiCEChl8/5AMxUQjxGRUw2kgawQqUh4Vh2k47PISW3rl7+XHnTs+9c+u0VTAmPT939pk5c9ZZe++197nAxJgY/+1Q413IRYsKb1y/4zFabIKh7iUlCqioiBAKSQqTVDhBkY/LzJqDqm23eVsAXp63pKxA3VxFcDnJIgIgaYMGAdo23fYVQH0YCMnm0u8/S90SgJzZVDBQIS+KyBoFVSYOKM9TfGylABECCimQG6N/TtqhTuwd+tcA8oGnwgOFA/tIPEQQ9t720/5IDM9rDHqZddZQ9ocC6unyHw9c/ccAB+c21Ykh+4VSBwXQZiLDlAJFAOWAURCKPZ9l0G0zYwulA+DjNW2HOsYN8Or8xVHDCh0GOd1hgnQzwwwzXnfbDDpMO/OAywPASUOMedW/HOgdCYMxolsbloUCVuhTktOZiSUdXI4t2nwWLLO2ZMNAmyfvMZHe93NDQ2jMAK9P6m0WstFhgNmnOxGogxMti+nzO5/1AOZWSFnzmFx87cGmCorZqZQqFk+MaTHksn1jbjh7XUwrlQP+alqM6dPaD/WMjkFJbwRQbG8GV4DbzIiHGQE1d9KxJaOGGrOOe4fXEyTDAWVtGJWL+xuaSgguZUZDRHOjLh1Fe95B+KMdUGUlWuzRJTFGWQkiO9/FpCVP2IcgNSbF/t1weDzT2fBISV6AwQJzAckCV6yIG6RkwAemTEZ49zagvCwni41oOSLb30LB3VNQeH+9OwYl44EMSNsjLORQekFegAIupKsSCLw2CFxtXg+JdyNQW4XSXVuB8kg2xhxwwVgMZlcc/W9uzak0rmwfTqiFo4hB1lOLKWgxpW8i/Smknm2Gdf4CArVViOzeBhWNwIhGbHDlUZhnu9D7cgvSqZTnkLnZnXF7fd4s7m9cfA7AXe6KMXLNVaUliHzwNgK1NbAuXALSgmBFJcwz59H7WivSqRSgnIrjpwKu/ztfd/zbKfmyuMp1Mo+ueXXMSl1GctmrSJ/tQiBaYYM714WeFWtscFkPZMIlRx8dTxEkq3JywjthWQKlNB3TmfPRNZK2G9ICZRE0LcBihimf9R5b95TykeUcBpVCQrw65mLOrWsqXIzy9zYjVFOD9MUErHg3grEqxDZuAIqKfCsO/SqRra+JvABJJpBTSzOMkFoWClRpKaLbtyBUW4v0xQS6m1uQWNkC61IPgrFqVK9dDxUO5yTIiLUdSIxCZnBsxJqrgysrRcX7WxCqroHZFUf3K68jnUwinexHfNVqWIkehCqqULtqHYzisDfWfGo7IcJj+WXG4kHXiT0VxGEg0roSwcqYnRDNLTCTfVlGrL4+xFvfQDp+CcGKSsSef8nHI9RFGkLCgPokL8AQzK9FeHM42/y7mKH2EzDP/IHuFath9vXnMG2m+tG1aS2GEnEMdPw2nL2Ep3nN/u8QA/1fjaqbic9ZuFNEnlOOXmk6NnIX43MXGWFez17tuWv2qSPLR9XNBJWxDsBgtmtxaqaISxd9dMxl+8/n1nYKBymqddQNa+VPnycI7srtkJ3s0zYVd+dMTZqQ00nrtV2ytoDb7+s83DOmjnowFGy1yHb6ZDE1JtydtHg6Z9GY1vtIVwNy9MaAWj+uS9OF2fMnp5VxhFCTR4o133m94khuxdDWnU4rs3HOybbkuK+dZ2Y9PJuK30Ex7L4Pu+/Bvvdhv9ufsxZMihiNDZ1HTv/d/kY+gFN//bJ9yFRTKTicEVOfmKJPbGnfM6e//GIowBn5wI3t1QfWGadnfbOU5CaCsewbBc+92M0gXIch0QNiTX3n0T0KkFvy8qijbm4xgoHVFL4AhaLsLc17e3O7+YpQdt4ZCG2a8fsP127L67dT0xYV3gxee1QpPinkTAUVFTIKQoFIEkxS8bgI9kqJeWBOW5uJiTEx/ofjL6VTIqUBsCuiAAAAAElFTkSuQmCC"
        };

        // The app says which of its colours a tint name (good, bad, warn, accent, text, quiet) is.
        public static Func<string, Color> Tint;

        static Dictionary<string, System.Drawing.Drawing2D.GraphicsPath> made;
        static Dictionary<string, Bitmap> pictures;

        static string Find(string[] table, string name)
        {
            for (int i = 0; i + 1 < table.Length; i += 2) if (table[i] == name) return table[i + 1];
            return null;
        }

        static System.Drawing.Drawing2D.GraphicsPath PathOf(string name)
        {
            if (made == null) made = new Dictionary<string, System.Drawing.Drawing2D.GraphicsPath>();
            System.Drawing.Drawing2D.GraphicsPath p;
            if (made.TryGetValue(name, out p)) return p;
            string data = Find(Data, name);
            if (data != null)
            {
                p = new System.Drawing.Drawing2D.GraphicsPath(System.Drawing.Drawing2D.FillMode.Winding);
                string[] t = data.Split(' ');
                PointF at = PointF.Empty;
                for (int k = 0; k < t.Length; )
                {
                    string op = t[k++];
                    if (op == "M") { p.StartFigure(); at = new PointF(N(t[k]), N(t[k + 1])); k += 2; }
                    else if (op == "L") { var to = new PointF(N(t[k]), N(t[k + 1])); p.AddLine(at, to); at = to; k += 2; }
                    else if (op == "C")
                    {
                        var to = new PointF(N(t[k + 4]), N(t[k + 5]));
                        p.AddBezier(at, new PointF(N(t[k]), N(t[k + 1])), new PointF(N(t[k + 2]), N(t[k + 3])), to);
                        at = to; k += 6;
                    }
                    else if (op == "Z") p.CloseFigure();
                }
            }
            made[name] = p;
            return p;
        }

        static Bitmap PictureOf(string name)
        {
            if (pictures == null) pictures = new Dictionary<string, Bitmap>();
            Bitmap b;
            if (pictures.TryGetValue(name, out b)) return b;
            string data = Find(Pics, name);
            if (data != null)
            {
                try
                {
                    // (copied out of the stream it was read from, so the stream can go)
                    using (var ms = new System.IO.MemoryStream(Convert.FromBase64String(data)))
                    using (var read = new Bitmap(ms))
                    {
                        b = new Bitmap(read.Width, read.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        using (Graphics g = Graphics.FromImage(b)) g.DrawImage(read, new Rectangle(0, 0, read.Width, read.Height));
                    }
                }
                catch (Exception) { b = null; }
            }
            pictures[name] = b;
            return b;
        }

        static float N(string s) { return float.Parse(s, System.Globalization.CultureInfo.InvariantCulture); }

        public static bool Has(string name) { return name != null && PathOf(name) != null; }

        static RectangleF Square(Rectangle box)
        {
            float side = Math.Min(box.Width, box.Height);
            return new RectangleF(box.X + (box.Width - side) / 2f, box.Y + (box.Height - side) / 2f, side, side);
        }

        // The shape in one colour, centred in the box and as large as the box allows. False when there is no such icon.
        public static bool Draw(Graphics g, string name, Rectangle box, Color c)
        {
            System.Drawing.Drawing2D.GraphicsPath p = name == null ? null : PathOf(name);
            if (p == null) return false;
            RectangleF sq = Square(box);
            System.Drawing.Drawing2D.GraphicsState before = g.Save();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.TranslateTransform(sq.X, sq.Y);
            g.ScaleTransform(sq.Width / 20f, sq.Width / 20f);
            using (var b = new SolidBrush(c)) g.FillPath(b, p);
            g.Restore(before);
            return true;
        }

        // The icon in its own colours: its picture when it has one, else its shape in its tint
        // (in `ink` when it has none). strength 1 = full, less = faded (a button that is off).
        public static bool DrawOwn(Graphics g, string name, Rectangle box, Color ink, float strength)
        {
            if (!Has(name)) return false;
            strength = Math.Max(0f, Math.Min(1f, strength));
            Bitmap pic = PictureOf(name);
            if (pic == null)
            {
                string key = Find(Tints, name);
                Color c = key != null && Tint != null ? Tint(key) : ink;
                return Draw(g, name, box, Color.FromArgb((int)Math.Round(c.A * strength), c));
            }
            RectangleF sq = Square(box);
            System.Drawing.Drawing2D.GraphicsState before = g.Save();
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
            using (var ia = new System.Drawing.Imaging.ImageAttributes())
            {
                var m = new System.Drawing.Imaging.ColorMatrix();
                m.Matrix33 = strength;
                ia.SetColorMatrix(m);
                // (the edge pixels are not blended with what lies outside the picture)
                ia.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                g.DrawImage(pic, new PointF[] { new PointF(sq.Left, sq.Top), new PointF(sq.Right, sq.Top), new PointF(sq.Left, sq.Bottom) },
                    new RectangleF(0, 0, pic.Width, pic.Height), GraphicsUnit.Pixel, ia);
            }
            g.Restore(before);
            return true;
        }
    }
    // </icons>

    // A tick box in the window's colours (the standard one is a white square).
    class Tick : CheckBox
    {
        bool hover;

        public Tick()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        int Box { get { return Pal.S(16); } }

        public override Size GetPreferredSize(Size proposed)
        {
            Size t = Text.Length == 0 ? Size.Empty : TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return new Size(Box + (Text.Length == 0 ? 0 : Pal.S(8) + t.Width + 2), Math.Max(Box, t.Height) + Pal.S(4));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Pal.Fill(g, ClientRectangle, Pal.Under(this));
            int b = Box;
            var box = new Rectangle(0, (Height - b) / 2, b, b);
            Pal.Fill(g, box, Checked ? Pal.Toward(Pal.Field, Pal.Ready, 0.15f) : Pal.Field);
            Pal.Frame(g, box, (hover || (Focused && ShowFocusCues)) && Enabled ? Pal.Muted : Checked ? Pal.Toward(Pal.Ready, Pal.Bg, 0.30f) : Pal.Line);
            if (Checked) Pal.Glyph(g, "tick", box, Enabled ? Pal.Ready : Pal.Muted);
            if (Text.Length > 0)
                TextRenderer.DrawText(g, Text, Font, new Rectangle(b + Pal.S(8), 0, Width - b - Pal.S(8), Height), Enabled ? Pal.Fg : Pal.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    // A push button drawn flat: its fill, a one-pixel line, a step lighter under the pointer.
    class FlatBtn : Button
    {
        bool hover, down;
        string icon;
        public bool IconAfter;          // the picture after the words ("Next >")
        public Color OffInk = Color.Empty;   // the colour while it cannot be pressed (empty = the quiet text colour)
        public bool PlainIcon;               // the picture in the writing's colour, not its own
        public float OffStrength = 0.4f;     // how much of the picture is left while it cannot be pressed

        // A picture beside the words: a name from Icons, or null for none.
        public string Icon { get { return icon; } set { icon = value; Invalidate(); } }

        int Pic { get { return Pal.S(18); } }
        int Gap { get { return Pal.S(6); } }

        // As wide and tall as its words (and picture) need, with the padding it was given.
        public override Size GetPreferredSize(Size proposed)
        {
            Size t = Text.Length == 0 ? new Size(0, Font.Height) : TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            int w = t.Width + Padding.Horizontal + Pal.S(14), h = t.Height + Padding.Vertical + Pal.S(7);
            if (Icons.Has(icon)) w += Pic + (Text.Length == 0 ? 0 : Gap);
            return new Size(w, h);
        }

        public FlatBtn()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color bg = BackColor;
            if (Enabled && down) bg = Pal.Lift(bg, -0.06f);
            else if (Enabled && hover) bg = Pal.Lift(bg, 0.10f);
            Pal.Fill(e.Graphics, ClientRectangle, bg);
            Pal.Frame(e.Graphics, ClientRectangle, Focused && ShowFocusCues ? Pal.Muted : Pal.Line);
            Color ink = Enabled ? ForeColor : OffInk.IsEmpty ? Pal.Muted : OffInk;
            if (!Icons.Has(icon))
            {
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                return;
            }
            // the picture and the words, centred together
            const TextFormatFlags flat = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            int words = Text.Length == 0 ? 0 : TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(int.MaxValue, int.MaxValue), flat).Width;
            int gap = words == 0 ? 0 : Gap, x = Math.Max(2, (Width - Pic - gap - words) / 2);
            int picX = IconAfter ? x + words + gap : x, textX = IconAfter ? x : x + Pic + gap;
            var box = new Rectangle(picX, (Height - Pic) / 2, Pic, Pic);
            // (on a green action button the picture is one colour, the writing's; elsewhere its own)
            if (PlainIcon || BackColor.ToArgb() == Pal.Ready.ToArgb()) Icons.Draw(e.Graphics, icon, box, ink);
            else Icons.DrawOwn(e.Graphics, icon, box, ink, Enabled ? 1f : OffStrength);
            if (words > 0) TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(textX, 0, words + 2, Height), ink, flat);
        }
    }

    // A whole number with up / down arrows (the standard one can't wear the window's colours).
    class Stepper : Control
    {
        readonly TextBox box;
        readonly Timer repeat = new Timer();
        int value, hot, held;          // hot / held: 0 = nothing, 1 = the up arrow, 2 = the down arrow
        public int Minimum, Maximum = 100, Increment = 1;
        public event EventHandler ValueChanged;

        public Stepper()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            box = new TextBox { BorderStyle = BorderStyle.None, MaxLength = 5, Text = "0" };
            box.KeyPress += delegate(object s, KeyPressEventArgs e) { if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true; };
            box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Up) { Value = value + Increment; e.Handled = true; }
                else if (e.KeyCode == Keys.Down) { Value = value - Increment; e.Handled = true; }
                else if (e.KeyCode == Keys.Enter) { Commit(); e.Handled = true; e.SuppressKeyPress = true; }
            };
            box.Leave += delegate { Commit(); Invalidate(); };
            box.Enter += delegate { Invalidate(); };
            Controls.Add(box);
            repeat.Tick += delegate { repeat.Interval = 60; Step(); };
            Size = new Size(58, 24);
        }

        public int Value
        {
            get { return value; }
            set
            {
                int v = Math.Max(Minimum, Math.Min(Maximum, value));
                bool changed = v != this.value;
                this.value = v;
                if (box.Text != v.ToString()) box.Text = v.ToString();
                if (changed && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        // Take what was typed (empty or out-of-range text snaps back into range).
        void Commit()
        {
            int v;
            if (!int.TryParse(box.Text.Trim(), out v)) v = value;
            Value = v;
            box.Text = value.ToString();
        }

        int ArrowW { get { return Pal.S(17); } }
        int Part(Point p) { return p.X < Width - ArrowW ? 0 : p.Y < Height / 2 ? 1 : 2; }
        void Step() { if (held == 1) Value = value + Increment; else if (held == 2) Value = value - Increment; }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (box == null) return;
            int th = box.PreferredHeight;
            box.Bounds = new Rectangle(Pal.S(5), Math.Max(1, (Height - th) / 2), Math.Max(8, Width - ArrowW - Pal.S(8)), th);
        }

        protected override void OnMouseMove(MouseEventArgs e) { int h = Part(e.Location); if (h != hot) { hot = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = 0; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Commit();
            held = Part(e.Location);
            if (held == 0) { box.Focus(); return; }
            Step();
            repeat.Interval = 400; repeat.Start();
        }
        protected override void OnMouseUp(MouseEventArgs e) { held = 0; repeat.Stop(); base.OnMouseUp(e); }
        protected override void Dispose(bool disposing) { if (disposing) repeat.Dispose(); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            box.BackColor = Pal.Field; box.ForeColor = Enabled ? Pal.Fg : Pal.Muted;
            Pal.Fill(g, ClientRectangle, Pal.Field);
            int aw = ArrowW, half = Height / 2;
            var up = new Rectangle(Width - aw, 1, aw - 1, half - 1);
            var dn = new Rectangle(Width - aw, half, aw - 1, Height - half - 1);
            if (hot == 1) Pal.Fill(g, up, Pal.Hover);
            if (hot == 2) Pal.Fill(g, dn, Pal.Hover);
            int s = Pal.S(14);          // (the arrow's own drawing has air round it, so its square may be taller than its half)
            Pal.Glyph(g, "up", new Rectangle(up.X + (up.Width - s) / 2, up.Y + (up.Height - s) / 2, s, s), hot == 1 ? Pal.Fg : Pal.Muted);
            Pal.Glyph(g, "down", new Rectangle(dn.X + (dn.Width - s) / 2, dn.Y + (dn.Height - s) / 2, s, s), hot == 2 ? Pal.Fg : Pal.Muted);
            Pal.Frame(g, ClientRectangle, box.Focused ? Pal.Muted : Pal.Line);
        }
    }

    // The lists that drop open (the choice lists and the tray's menu), in the window's colours.
    class MenuLook : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { Pal.Fill(e.Graphics, e.AffectedBounds, Pal.Field); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { Pal.Frame(e.Graphics, new Rectangle(Point.Empty, e.ToolStrip.Size), Pal.Line); }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected && e.Item.Enabled) Pal.Fill(e.Graphics, new Rectangle(1, 0, e.Item.Width - 2, e.Item.Height), Pal.Hover);
            string tag = e.Item.Tag as string;
            if (tag != null && tag.StartsWith("icon:"))
            {
                int pic = Pal.S(18);
                Icons.DrawOwn(e.Graphics, tag.Substring(5), new Rectangle(Pal.S(5), (e.Item.Height - pic) / 2, pic, pic), e.Item.Enabled ? Pal.Fg : Pal.Muted, e.Item.Enabled ? 1f : 0.4f);
            }
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Pal.Muted : (e.Item.Tag as string) == "chosen" ? Pal.Main : Pal.Fg;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new Pen(Pal.Line)) e.Graphics.DrawLine(p, 4, y, e.Item.Width - 4, y);
        }
    }

    // One choice out of a list: a flat box that drops its list open when clicked.
    class Drop : Control
    {
        public readonly List<string> Items = new List<string>();
        int index = -1;
        bool hover;
        public event EventHandler SelectedIndexChanged;

        public Drop()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Size = new Size(160, 24);
        }

        public int SelectedIndex
        {
            get { return index; }
            set
            {
                int v = Items.Count == 0 ? -1 : Math.Max(0, Math.Min(Items.Count - 1, value));
                if (v == index) return;
                index = v;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.Space || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) { SelectedIndex = index - 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { SelectedIndex = index + 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.F4) { Open(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (CanFocus) Focus();
            Open();
        }

        void Open()
        {
            if (!Enabled || Items.Count == 0) return;
            var menu = new ContextMenuStrip { Renderer = new MenuLook(), ShowImageMargin = false, ShowCheckMargin = false, Font = Font,
                BackColor = Pal.Field, ForeColor = Pal.Fg, Padding = new Padding(0, 1, 0, 1), DropShadowEnabled = false };
            for (int i = 0; i < Items.Count; i++)
            {
                int at = i;
                var it = new ToolStripMenuItem(Items[i]) { AutoSize = false, Size = new Size(Math.Max(Width - 2, 60), Pal.S(24)),
                    Tag = i == index ? "chosen" : null, Padding = Padding.Empty, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft };
                it.Click += delegate { SelectedIndex = at; };
                menu.Items.Add(it);
            }
            menu.Closed += delegate { BeginInvoke((MethodInvoker)delegate { menu.Dispose(); }); };
            menu.Show(this, new Point(0, Height));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Pal.Fill(g, ClientRectangle, hover && Enabled ? Pal.Hover : Pal.Field);
            Pal.Frame(g, ClientRectangle, Focused && ShowFocusCues ? Pal.Muted : Pal.Line);
            int s = Pal.S(16);
            Pal.Glyph(g, "down", new Rectangle(Width - s - Pal.S(5), (Height - s) / 2, s, s), Enabled ? Pal.Muted : Pal.Toward(Pal.Muted, Pal.Field, 0.5f));
            string t = index >= 0 && index < Items.Count ? Items[index] : "";
            TextRenderer.DrawText(g, t, Font, new Rectangle(Pal.S(7), 0, Width - s - Pal.S(18), Height), Enabled ? Pal.Fg : Pal.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    // A small filled box that shows one colour and is clicked to change it.
    class Swatch : Control
    {
        bool hover;
        Color colour;
        public Swatch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Size = new Size(40, 20);
        }
        public Color Colour { get { return colour; } set { colour = value; Invalidate(); } }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Pal.Fill(e.Graphics, ClientRectangle, colour);
            Pal.Frame(e.Graphics, ClientRectangle, hover ? Pal.Muted : Pal.Line);
        }
    }

    // The square and the strip a colour is picked from: across the square is how strong
    // the colour is, down it how dark, and the strip beside it is which colour.
    class ColourField : Control
    {
        public float Hue, Sat, Val;         // hue 0..360, the other two 0..1
        public event EventHandler Changed;
        int drag;                           // 0 = nothing, 1 = the square, 2 = the strip

        public ColourField()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Cross;
        }

        int StripW { get { return Pal.S(22); } }
        Rectangle Square { get { return new Rectangle(0, 0, Width - StripW - Pal.S(10), Height); } }
        Rectangle Strip { get { return new Rectangle(Width - StripW, 0, StripW, Height); } }

        public Color Colour
        {
            get { return FromHsv(Hue, Sat, Val); }
            set { ToHsv(value, out Hue, out Sat, out Val); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle sq = Square, st = Strip;
            var inner = new Rectangle(sq.X + 1, sq.Y + 1, sq.Width - 2, sq.Height - 2);
            using (var across = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(inner.X - 1, inner.Y, inner.Width + 2, inner.Height), Color.White, FromHsv(Hue, 1f, 1f), System.Drawing.Drawing2D.LinearGradientMode.Horizontal))
                g.FillRectangle(across, inner);
            using (var down = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(inner.X, inner.Y - 1, inner.Width, inner.Height + 2), Color.FromArgb(0, 0, 0, 0), Color.Black, System.Drawing.Drawing2D.LinearGradientMode.Vertical))
                g.FillRectangle(down, inner);
            Pal.Frame(g, sq, Pal.Line);

            var sin = new Rectangle(st.X + 1, st.Y + 1, st.Width - 2, st.Height - 2);
            using (var all = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(sin.X, sin.Y - 1, sin.Width, sin.Height + 2), Color.Red, Color.Red, System.Drawing.Drawing2D.LinearGradientMode.Vertical))
            {
                var blend = new System.Drawing.Drawing2D.ColorBlend(7);
                for (int i = 0; i < 7; i++) { blend.Positions[i] = i / 6f; blend.Colors[i] = FromHsv(i * 60f % 360f, 1f, 1f); }
                all.InterpolationColors = blend;
                g.FillRectangle(all, sin);
            }
            Pal.Frame(g, st, Pal.Line);

            int hy = sin.Y + (int)Math.Round(Hue / 360f * (sin.Height - 1));
            using (var dark = new Pen(Color.Black))
            using (var lightPen = new Pen(Color.White))
            {
                g.DrawRectangle(dark, st.X - 1, hy - 2, st.Width + 1, 4);
                g.DrawRectangle(lightPen, st.X, hy - 1, st.Width - 1, 2);
                int px = inner.X + (int)Math.Round(Sat * (inner.Width - 1));
                int py = inner.Y + (int)Math.Round((1f - Val) * (inner.Height - 1));
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.DrawEllipse(dark, px - 6, py - 6, 12, 12);
                g.DrawEllipse(lightPen, px - 5, py - 5, 10, 10);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            drag = Strip.Contains(e.Location) ? 2 : Square.Contains(e.Location) ? 1 : 0;
            Capture = drag != 0;
            Take(e.Location);
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (drag != 0) Take(e.Location); }
        protected override void OnMouseUp(MouseEventArgs e) { drag = 0; Capture = false; }

        void Take(Point p)
        {
            if (drag == 1)
            {
                Rectangle sq = Square;
                Sat = Clamp01((p.X - sq.X - 1) / (float)Math.Max(1, sq.Width - 3));
                Val = 1f - Clamp01((p.Y - sq.Y - 1) / (float)Math.Max(1, sq.Height - 3));
            }
            else if (drag == 2)
            {
                Rectangle st = Strip;
                Hue = Clamp01((p.Y - st.Y - 1) / (float)Math.Max(1, st.Height - 3)) * 360f;
                if (Hue >= 360f) Hue = 359.9f;
            }
            else return;
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        static float Clamp01(float v) { return v < 0f ? 0f : v > 1f ? 1f : v; }

        public static Color FromHsv(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            float c = v * s, x = c * (1f - Math.Abs(h / 60f % 2f - 1f)), m = v - c;
            float r, g, b;
            if (h < 60f) { r = c; g = x; b = 0f; }
            else if (h < 120f) { r = x; g = c; b = 0f; }
            else if (h < 180f) { r = 0f; g = c; b = x; }
            else if (h < 240f) { r = 0f; g = x; b = c; }
            else if (h < 300f) { r = x; g = 0f; b = c; }
            else { r = c; g = 0f; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255f), (int)Math.Round((g + m) * 255f), (int)Math.Round((b + m) * 255f));
        }

        public static void ToHsv(Color col, out float h, out float s, out float v)
        {
            float r = col.R / 255f, g = col.G / 255f, b = col.B / 255f;
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max;
            s = max <= 0f ? 0f : d / max;
            if (d <= 0f) h = 0f;
            else if (max == r) h = 60f * (((g - b) / d + 6f) % 6f);
            else if (max == g) h = 60f * ((b - r) / d + 2f);
            else h = 60f * ((r - g) / d + 4f);
        }
    }

    // Pick one colour: drag in the square and the strip, or type its code.
    class ColourDialog : Form
    {
        readonly ColourField field;
        readonly Swatch fresh;
        readonly TextBox hex;
        bool typing;

        public Color Picked { get { return field.Colour; } }

        static int S(int px) { return Pal.S(px); }

        public ColourDialog(string name, Color now, Color stockColour, Font font)
        {
            Text = name;
            Font = font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            BackColor = Pal.Bg; ForeColor = Pal.Fg;

            const int pad = 16, fieldW = 252, fieldH = 180, sideW = 96;
            int sx = pad + fieldW + 14;

            field = new ColourField { Bounds = new Rectangle(S(pad), S(pad), S(fieldW), S(fieldH)), Colour = now };
            Controls.Add(field);

            Controls.Add(Lbl("New", sx, pad - 2, sideW));
            fresh = new Swatch { Bounds = new Rectangle(S(sx), S(pad + 18), S(sideW), S(34)), Colour = now, Cursor = Cursors.Default };
            Controls.Add(fresh);
            Controls.Add(Lbl("Now", sx, pad + 60, sideW));
            var was = new Swatch { Bounds = new Rectangle(S(sx), S(pad + 80), S(sideW), S(34)), Colour = now };
            was.Click += delegate { Show(now); };
            Controls.Add(was);

            Controls.Add(Lbl("Code", sx, pad + 124, sideW));
            hex = new TextBox { Bounds = new Rectangle(S(sx), S(pad + 144), S(sideW), S(24)), MaxLength = 7, Text = Pal.ToHex(now),
                BorderStyle = BorderStyle.FixedSingle, BackColor = Pal.Field, ForeColor = Pal.Fg, Font = new Font("Consolas", 9.5F) };
            hex.TextChanged += delegate
            {
                Color c;
                if (typing || !Pal.TryParse(hex.Text, out c)) return;
                typing = true; field.Colour = c; fresh.Colour = c; typing = false;
            };
            Controls.Add(hex);

            field.Changed += delegate
            {
                fresh.Colour = field.Colour;
                typing = true; hex.Text = Pal.ToHex(field.Colour); typing = false;
            };

            int by = pad + fieldH + 16, w = sx + sideW + pad;
            var back = Btn("Default", pad, by, Pal.Field, Pal.Fg);
            back.Click += delegate { Show(stockColour); };
            var cancel = Btn("Cancel", w - pad - 88 - 8 - 88, by, Pal.Field, Pal.Fg);
            cancel.DialogResult = DialogResult.Cancel;
            var use = Btn("Use", w - pad - 88, by, Pal.Ready, Pal.ReadyInk);
            use.DialogResult = DialogResult.OK;
            use.Font = new Font(font, FontStyle.Bold);
            AcceptButton = use; CancelButton = cancel;
            ClientSize = new Size(S(w), S(by + 30 + pad));
        }

        void Show(Color c)
        {
            field.Colour = c; fresh.Colour = c;
            typing = true; hex.Text = Pal.ToHex(c); typing = false;
        }

        FlatBtn Btn(string text, int x, int y, Color back, Color fore)
        {
            var b = new FlatBtn { Text = text, Bounds = new Rectangle(S(x), S(y), S(88), S(30)), BackColor = back, ForeColor = fore };
            Controls.Add(b);
            return b;
        }

        static Label Lbl(string text, int x, int y, int w)
        {
            return new Label { Text = text, ForeColor = Pal.Muted, BackColor = Color.Transparent, AutoSize = false, Bounds = new Rectangle(S(x), S(y), S(w), S(18)) };
        }
    }

    // -------------------------------------------------------------------------
    // Layout preview / editor. Shows the monitor(s) to scale with one tile per slot.
    //   normal mode: drag a client tile onto another to swap slots; double-click = make main
    //   edit mode:   drag a slot to move it, drag its corner to resize (aspect kept),
    //                snaps to monitor edges and other slots, right-click to delete
    // -------------------------------------------------------------------------
    class LayoutPreview : Control
    {
        public class Tile { public Rectangle Px; public string Label = ""; public IntPtr Hwnd; public bool IsMain; public bool Empty; public bool Minimized; }

        public List<Rectangle> Monitors = new List<Rectangle>();
        public Rectangle Canvas;
        public List<Tile> Tiles = new List<Tile>();
        public bool EditMode;
        public int MainCount = 1;
        public double Aspect = 16.0 / 9.0;
        // LIVE: each client's own picture is shown in its tile. The picture itself is not
        // drawn here: Windows draws it over this control (see MainForm.SyncThumbs), in the
        // box PictureBox() gives. So a live tile writes its name on a strip along its bottom
        // edge, under the picture, and Arranged tells the window when the boxes have moved.
        public bool Live;
        public event EventHandler Arranged;
        string arranged = "";
        public bool Dragging { get { return dragging; } }
        int Strip { get { return Font.Height + 4; } }
        // (clients Windows would not give a picture of: they are drawn as plain tiles)
        public readonly HashSet<IntPtr> NoPicture = new HashSet<IntPtr>();
        bool LiveTile(Tile t) { return Live && !EditMode && !t.Empty && t.Hwnd != IntPtr.Zero && !NoPicture.Contains(t.Hwnd); }

        // Where tile i's picture goes on this control (empty when it has no room for one).
        public Rectangle PictureBox(int i)
        {
            if (i < 0 || i >= Tiles.Count || !LiveTile(Tiles[i])) return Rectangle.Empty;
            Rectangle b = Rectangle.Round(ToCtl(Tiles[i].Px));
            b.Inflate(-2, -2);
            b.Height -= Strip;
            return b.Width >= 24 && b.Height >= 14 ? b : Rectangle.Empty;
        }

        public delegate void IndexPair(int a, int b);
        public delegate void IndexOne(int a);
        public event IndexPair SwapRequested;
        public event IndexOne MainRequested;
        public event IndexOne DeleteRequested;
        public event IndexOne SlotMainToggled;      // edit mode: double-click = this slot is a main slot / is not
        public event EventHandler SlotsChanged;

        // (the colours come from the look in use: see Pal)
        static Color Accent { get { return Pal.Main; } }
        static Color Field { get { return Pal.Hover; } }
        static Color Bg { get { return Pal.Header; } }
        static Color Line { get { return Pal.SlotLine; } }
        static Color Fg { get { return Pal.Fg; } }
        static Color Muted { get { return Pal.Muted; } }

        float scale = 1f; PointF origin;
        int dragIdx = -1, hoverIdx = -1; bool dragging, resizing; Point dragStart; Rectangle dragOrig; Point mouse;
        const int Grip = 11;

        public LayoutPreview()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Bg;
            Cursor = Cursors.Default;
        }

        void Fit()
        {
            if (Canvas.Width <= 0 || Canvas.Height <= 0) { scale = 1; origin = PointF.Empty; return; }
            float pad = 10;
            scale = Math.Min((Width - 2 * pad) / Canvas.Width, (Height - 2 * pad) / Canvas.Height);
            origin = new PointF((Width - Canvas.Width * scale) / 2 - Canvas.X * scale, (Height - Canvas.Height * scale) / 2 - Canvas.Y * scale);
        }

        RectangleF ToCtl(Rectangle r) { return new RectangleF(origin.X + r.X * scale, origin.Y + r.Y * scale, r.Width * scale, r.Height * scale); }
        int ToScreenDx(int dx) { return (int)Math.Round(dx / scale); }

        int HitTile(Point p)
        {
            for (int i = Tiles.Count - 1; i >= 0; i--) if (ToCtl(Tiles[i].Px).Contains(p)) return i;
            return -1;
        }

        bool HitHandle(int i, Point p)
        {
            RectangleF r = ToCtl(Tiles[i].Px);
            return new RectangleF(r.Right - Grip, r.Bottom - Grip, Grip, Grip).Contains(p);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Fit();
            Graphics g = e.Graphics;
            g.Clear(Bg);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            for (int m = 0; m < Monitors.Count; m++)
            {
                RectangleF r = ToCtl(Monitors[m]);
                using (var b = new SolidBrush(Pal.Card)) g.FillRectangle(b, r);
                using (var p = new Pen(Line)) g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
                TextRenderer.DrawText(g, "Monitor " + (m + 1), Font, new Point((int)r.X + 4, (int)r.Y + 2), Muted);
            }

            for (int i = 0; i < Tiles.Count; i++)
            {
                if (dragging && !EditMode && i == dragIdx) continue;
                DrawTile(g, i, ToCtl(Tiles[i].Px), false);
            }
            if (dragging && !EditMode && dragIdx >= 0)
            {
                RectangleF r = ToCtl(Tiles[dragIdx].Px);
                r.Offset(mouse.X - dragStart.X, mouse.Y - dragStart.Y);
                DrawTile(g, dragIdx, r, true);
            }

            if (Tiles.Count == 0 && Monitors.Count > 0)
                TextRenderer.DrawText(g, EditMode ? "No slots yet. Click 'Add slot'." : "Layout preview", Font, ClientRectangle, Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            // the boxes the pictures go in: tell the window when they are not where they were
            var sig = new StringBuilder();
            sig.Append(Live).Append(EditMode).Append(dragging).Append(Width).Append('x').Append(Height);
            for (int i = 0; i < Tiles.Count; i++)
                sig.Append('|').Append(Tiles[i].Hwnd.ToInt64()).Append(Tiles[i].Minimized ? 'm' : 'u').Append(PictureBox(i));
            string now = sig.ToString();
            if (now != arranged) { arranged = now; if (Arranged != null) Arranged(this, EventArgs.Empty); }
        }

        void DrawTile(Graphics g, int i, RectangleF r, bool ghost)
        {
            Tile t = Tiles[i];
            bool hot = i == hoverIdx && dragging && !EditMode && i != dragIdx;
            if (t.Empty)
            {
                using (var p = new Pen(Line) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                    g.DrawRectangle(p, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                if (EditMode)
                {
                    using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillRectangle(b, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                }
                TextRenderer.DrawText(g, EditMode ? (i < MainCount ? "main slot " : "slot ") + (i + 1) : "empty", Font, Rectangle.Round(r), i < MainCount && EditMode ? Accent : Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
            {
                Color fill = t.IsMain ? Accent : Field;
                if (ghost) fill = Color.FromArgb(150, fill);
                if (hot) fill = ControlPaint.Light(fill, 0.4f);
                using (var b = new SolidBrush(fill)) g.FillRectangle(b, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                using (var p = new Pen(hot ? Color.White : Bg)) g.DrawRectangle(p, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                Color tc = t.IsMain ? Pal.MainInk : Fg;
                var tr = Rectangle.Round(r); tr.Inflate(-4, -2);
                Rectangle pic = ghost ? Rectangle.Empty : PictureBox(i);
                if (!pic.IsEmpty)
                {
                    // live: the name on one line along the bottom, the rest is the client's picture
                    // (a dark ground under it, seen for a moment before Windows draws the picture)
                    using (var b = new SolidBrush(Bg)) g.FillRectangle(b, pic);
                    string one = (t.IsMain ? (MainCount > 1 ? "MAIN " + (i + 1) : "MAIN") : (i + 1).ToString()) + "  " + t.Label;
                    var strip = new Rectangle(pic.X, pic.Bottom, pic.Width, Strip);
                    TextRenderer.DrawText(g, one, Font, strip, tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    if (t.Minimized)
                        TextRenderer.DrawText(g, "minimized", Font, pic, Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
                else
                {
                    string txt = (t.IsMain ? (MainCount > 1 ? "MAIN " + (i + 1) : "MAIN") + "\n" : (i + 1) + "\n") + t.Label + (t.Minimized ? "\n(minimized)" : "");
                    TextRenderer.DrawText(g, txt, Font, tr, tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.WordBreak);
                }
            }
            if (EditMode)
            {
                using (var b = new SolidBrush(Accent)) g.FillRectangle(b, r.Right - Grip, r.Bottom - Grip, Grip - 2, Grip - 2);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            int i = HitTile(e.Location);
            if (e.Button == MouseButtons.Right)
            {
                if (EditMode && i >= 0 && DeleteRequested != null) DeleteRequested(i);
                return;
            }
            if (e.Button != MouseButtons.Left || i < 0) return;
            if (!EditMode && Tiles[i].Empty) return;
            dragIdx = i; dragStart = e.Location; mouse = e.Location; dragOrig = Tiles[i].Px;
            resizing = EditMode && HitHandle(i, e.Location);
            dragging = false;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            mouse = e.Location;
            if (dragIdx >= 0 && e.Button == MouseButtons.Left)
            {
                if (!dragging && (Math.Abs(e.X - dragStart.X) > 4 || Math.Abs(e.Y - dragStart.Y) > 4)) dragging = true;
                if (dragging)
                {
                    if (EditMode) EditDrag(e.Location);
                    else hoverIdx = HitTile(e.Location);
                    Invalidate();
                }
            }
            else
            {
                int i = HitTile(e.Location);
                Cursor = EditMode && i >= 0 ? (HitHandle(i, e.Location) ? Cursors.SizeNWSE : Cursors.SizeAll)
                       : (i >= 0 && !Tiles[i].Empty ? Cursors.Hand : Cursors.Default);
            }
        }

        void EditDrag(Point p)
        {
            Tile t = Tiles[dragIdx];
            int dx = ToScreenDx(p.X - dragStart.X), dy = ToScreenDx(p.Y - dragStart.Y);
            int snap = Math.Max(4, ToScreenDx(10));
            if (resizing)
            {
                int w = Math.Max(160, dragOrig.Width + dx);
                int h = Aspect > 0 ? (int)Math.Round(w / Aspect) : Math.Max(90, dragOrig.Height + dy);
                // snap right/bottom edges
                int right = SnapEdge(dragOrig.X + w, true, dragIdx, snap);
                if (right != dragOrig.X + w) { w = right - dragOrig.X; if (Aspect > 0) h = (int)Math.Round(w / Aspect); }
                if (Aspect <= 0) { int bottom = SnapEdge(dragOrig.Y + h, false, dragIdx, snap); h = bottom - dragOrig.Y; }
                t.Px = new Rectangle(dragOrig.X, dragOrig.Y, w, h);
            }
            else
            {
                int x = dragOrig.X + dx, y = dragOrig.Y + dy;
                int sx = SnapEdge(x, true, dragIdx, snap); if (sx != x) x = sx;
                else { int sr = SnapEdge(x + dragOrig.Width, true, dragIdx, snap); if (sr != x + dragOrig.Width) x = sr - dragOrig.Width; }
                int sy = SnapEdge(y, false, dragIdx, snap); if (sy != y) y = sy;
                else { int sb = SnapEdge(y + dragOrig.Height, false, dragIdx, snap); if (sb != y + dragOrig.Height) y = sb - dragOrig.Height; }
                t.Px = new Rectangle(x, y, dragOrig.Width, dragOrig.Height);
            }
        }

        // Nearest monitor edge or other-slot edge within `snap` px along one axis.
        int SnapEdge(int v, bool horizontal, int self, int snap)
        {
            int best = v, bestD = snap + 1;
            foreach (Rectangle m in Monitors)
            {
                int[] edges = horizontal ? new int[] { m.Left, m.Right } : new int[] { m.Top, m.Bottom };
                foreach (int ed in edges) { int d = Math.Abs(ed - v); if (d < bestD) { bestD = d; best = ed; } }
            }
            for (int i = 0; i < Tiles.Count; i++)
            {
                if (i == self) continue;
                Rectangle r = Tiles[i].Px;
                int[] edges = horizontal ? new int[] { r.Left, r.Right } : new int[] { r.Top, r.Bottom };
                foreach (int ed in edges) { int d = Math.Abs(ed - v); if (d < bestD) { bestD = d; best = ed; } }
            }
            return best;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Capture = false;
            if (dragIdx >= 0 && dragging)
            {
                if (EditMode) { if (SlotsChanged != null) SlotsChanged(this, EventArgs.Empty); }
                else
                {
                    int target = HitTile(e.Location);
                    if (target >= 0 && target != dragIdx && SwapRequested != null) SwapRequested(dragIdx, target);
                }
            }
            dragIdx = -1; hoverIdx = -1; dragging = false; resizing = false;
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int i = HitTile(e.Location);
            if (EditMode)
            {
                if (i >= 0 && SlotMainToggled != null) SlotMainToggled(i);
                return;
            }
            if (i >= 0 && !Tiles[i].Empty && !Tiles[i].IsMain && MainRequested != null) MainRequested(i);
        }
    }

    // -------------------------------------------------------------------------
    // Owner-drawn TabControl so the tab strip isn't a white bar in dark mode
    // -------------------------------------------------------------------------
    class DarkTabs : TabControl
    {
        public DarkTabs()
        {
            DrawMode = TabDrawMode.OwnerDrawFixed;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(84, 30);
            Appearance = TabAppearance.Normal;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color bg = Pal.Bg, card = Pal.Card, line = Pal.Line, text = Pal.Fg, muted = Pal.Muted, accent = Pal.Main;
            e.Graphics.Clear(bg);
            if (TabCount == 0) return;
            Rectangle page = GetTabRect(0); 
            int top = page.Bottom;
            using (var b = new SolidBrush(card)) e.Graphics.FillRectangle(b, new Rectangle(0, top, Width, Height - top));
            using (var p = new Pen(line)) e.Graphics.DrawRectangle(p, new Rectangle(0, top, Width - 1, Height - top - 1));
            for (int i = 0; i < TabCount; i++)
            {
                Rectangle r = GetTabRect(i);
                bool sel = i == SelectedIndex;
                using (var b = new SolidBrush(sel ? card : bg)) e.Graphics.FillRectangle(b, r);
                if (sel) using (var b = new SolidBrush(accent)) e.Graphics.FillRectangle(b, new Rectangle(r.X, r.Y, r.Width, 2));
                string name = TabPages[i].Text, pic = TabPages[i].Tag as string;
                Color ink = sel ? text : muted;
                if (!Icons.Has(pic)) { TextRenderer.DrawText(e.Graphics, name, Font, r, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); continue; }
                const TextFormatFlags flat = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                int side = Pal.S(18), gap = Pal.S(5), words = TextRenderer.MeasureText(e.Graphics, name, Font, new Size(int.MaxValue, int.MaxValue), flat).Width;
                int x = r.X + Math.Max(2, (r.Width - side - gap - words) / 2);
                Icons.DrawOwn(e.Graphics, pic, new Rectangle(x, r.Y + (r.Height - side) / 2 + 1, side, side), sel ? accent : muted, sel ? 1f : 0.8f);
                TextRenderer.DrawText(e.Graphics, name, Font, new Rectangle(x + side + gap, r.Y + 1, words + 2, r.Height), ink, flat);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Main window
    // -------------------------------------------------------------------------
    class MainForm : Form
    {
        static readonly string[] SideKeys = { "auto", "left", "right", "top", "bottom" };
        static readonly string[] SideNames = {
            "Automatic (least empty space)",
            "Left  (alts on the right)",
            "Right  (alts on the left)",
            "Top  (alts below)",
            "Bottom  (alts above)" };
        static readonly string[] ArrangeKeys = { "auto", "row", "column" };
        static readonly string[] ArrangeNames = {
            "Automatic (biggest windows)",
            "Side by side",
            "On top of each other" };
        static readonly string[] AltPrefKeys = { "balanced", "small", "large" };
        static readonly string[] AltPrefNames = {
            "Balanced (recommended)",
            "Small alts, biggest main",
            "Large alts (at least half the main)" };

        // How many of the leading slots count as "mains" (big, in the main colour, promotion targets).
        int MainCount
        {
            get { return Math.Max(1, Math.Min(cfg.Mains, Math.Max(1, order.Count))); }
        }
        static readonly string[] AspectKeys = { "16:9", "16:10", "21:9", "4:3", "free" };
        static readonly string[] AspectNames = { "16:9 (widescreen)", "16:10", "21:9 (ultrawide)", "4:3", "Free (stretch to fill the screen)" };

        Config cfg;
        Screen[] monitors;
        List<IntPtr> order = new List<IntPtr>();                      // slot 0 = main
        Dictionary<IntPtr, WowWindow> known = new Dictionary<IntPtr, WowWindow>();
        Dictionary<int, string> hotkeyActions = new Dictionary<int, string>();
        bool loading = true;
        int labelCounter = 0;
        bool raidMode = false;
        IntPtr raidMain = IntPtr.Zero;
        Button raidButton;
        NotifyIcon tray;
        CheckBox startupBox, startMinBox, swapFocusBox, confirmCloseBox, liveBox;
        Drop swapModBox, altMonitorBox;
        DarkTabs tabs;
        bool rebuilding;                         // drawing the window again in new colours (see Recolour)
        LayoutPreview preview;
        Label previewHintLabel;
        Button updateButton;
        CheckBox updateCheckBox;
        bool updating;                           // restarting into a new version: skip the border cleanup
        Size normalSize;                         // the window's designed size
        Rectangle goodBounds = Rectangle.Empty;  // last bounds seen while properly open (not minimized/stub)

        bool LooksCollapsed { get { return Width < 400 || Height < 200 || Left <= -30000 || Top <= -30000; } }

        void RememberGoodBounds()
        {
            if (Visible && WindowState == FormWindowState.Normal && !LooksCollapsed) goodBounds = Bounds;
        }

        protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); RememberGoodBounds(); }

        void RestoreProperBounds(string why)
        {
            Log.Write("Restoring window bounds (" + why + "): was " + Bounds + ", good=" + goodBounds + ", design=" + normalSize);
            if (goodBounds.Width > 400 && goodBounds.Height > 200) Bounds = goodBounds;
            else
            {
                Size = normalSize.Width > 400 ? normalSize : new Size(S(900), S(820));
                EnsureOnTilingMonitor();
            }
        }
        FlatBtn editButton, addSlotButton;
        Button captureButton;       // "Use windows as they are": the desktop's arrangement becomes the custom layout
        Stepper reserveTop, reserveBottom, reserveLeft, reserveRight;

        Stepper ReserveBox(int value)
        {
            var n = new Stepper { Minimum = 0, Maximum = 2000, Increment = 10, Width = 58, Value = value, Margin = new Padding(0, 1, 6, 1) };
            n.ValueChanged += delegate { SettingChanged(); };
            return n;
        }

        static Label Tiny(string t)
        {
            return new Label { Text = t, AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 5, 3, 0), Font = new Font("Segoe UI", 8F) };
        }
        KeyRecorder slotRecorder;
        Dictionary<string, KeyRecorder> recorders = new Dictionary<string, KeyRecorder>();
        static readonly string[] SwapModKeys = { "shift", "ctrl", "alt", "ctrl+shift", "none" };
        static readonly string[] SwapModNames = { "Shift + click", "Ctrl + click", "Alt + click", "Ctrl+Shift + click", "Plain click (any focus)" };
        Native.WinEventProc fgProc;            // kept alive for the hook
        IntPtr fgHook = IntPtr.Zero;
        IntPtr pendingSwap = IntPtr.Zero;
        DateTime lastTiled = DateTime.MinValue;
        Timer swapTimer, topmostTimer;
        bool startHidden;
        bool reallyClose;

        Drop sideBox, altPrefBox, arrangeBox, aspectBox, monitorBox, methodBox;
        Button autoButton;
        string autoChoice = "";                  // what the automatic layout picked last time (for the status bar)
        string lastTileNote = "";                // the last placement line written to the log
        Stepper gapBox, mainsBox;
        CheckBox autoBox, borderBox, focusBox, topBox, taskbarBox, raidMinBox;
        TableLayoutPanel clientTable;
        Label statusLabel;
        Timer pollTimer;

        public MainForm(bool minimized)
        {
            cfg = Config.Load();
            monitors = SortedScreens();
            startHidden = minimized || cfg.StartMinimized;
            Pal.Use(cfg.Colors);
            BuildUi();
            BuildTray();
            InstallFocusHook();
            EnsureOnTilingMonitor();
            loading = false;
            if (cfg.CheckUpdates && Updater.Configured)
            {
                var t = new Timer { Interval = 6000 };
                t.Tick += delegate { t.Stop(); t.Dispose(); CheckForUpdates(false); };
                t.Start();
                var periodic = new Timer { Interval = 6 * 60 * 60 * 1000 };
                periodic.Tick += delegate { if (cfg.CheckUpdates && pendingUpdate == null) CheckForUpdates(false); };
                periodic.Start();
            }
            TopMost = cfg.AlwaysOnTop;


            pollTimer = new Timer();
            pollTimer.Interval = 1500;
            pollTimer.Tick += delegate { Poll(); };
            pollTimer.Start();

            RefreshClients(cfg.AutoApply);
        }

        static Screen[] SortedScreens()
        {
            var list = new List<Screen>(Screen.AllScreens);
            list.Sort(delegate(Screen a, Screen b)
            {
                if (a.Primary != b.Primary) return a.Primary ? -1 : 1;
                int c = a.Bounds.X.CompareTo(b.Bounds.X);
                return c != 0 ? c : a.Bounds.Y.CompareTo(b.Bounds.Y);
            });
            return list.ToArray();
        }

        // ---------------- UI ----------------

        public const string Version = "1.10";
        // THE HOUSE LOOK (2026-11-30, Zac: "style the tiler to match more of the multilogger and
        // zui/readycheck"; 2026-12-01: "let people choose colors like how the rest of my addons and
        // stuff work"): the colours live in Pal, where the user's own picks go over the house ones.
        static Color Accent { get { return Pal.Main; } }       // the main window's slot
        static Color Bg { get { return Pal.Bg; } }             // window background
        static Color Card { get { return Pal.Card; } }         // panels
        static Color Field { get { return Pal.Field; } }       // inputs, chips, buttons
        static Color Line { get { return Pal.Line; } }
        static Color Fg { get { return Pal.Fg; } }
        static Color Muted { get { return Pal.Muted; } }
        static Color Danger { get { return Pal.Danger; } }
        static Color Good { get { return Pal.Good; } }
        static Color Header { get { return Pal.Header; } }
        static Color TitleGold { get { return Pal.Title; } }   // the window's title
        static Color Ready { get { return Pal.Ready; } }       // the main action's button
        static Color ReadyInk { get { return Pal.ReadyInk; } }
        static Color Rust { get { return Pal.Rust; } }         // "look at this"

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        // The title bar in the window's colours (Windows 11; dark or light on Windows 10).
        static void DarkTitleBar(IntPtr h)
        {
            int on = Pal.Bright(Pal.Header) < 128 ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
                int caption = ColorRef(Pal.Header), text = ColorRef(Pal.Fg), border = ColorRef(Pal.Line);
                DwmSetWindowAttribute(h, 35, ref caption, 4);
                DwmSetWindowAttribute(h, 36, ref text, 4);
                DwmSetWindowAttribute(h, 34, ref border, 4);
            }
            catch (Exception) { }
        }
        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        Label clientHeader;
        FlatBtn minAllButton, closeAllButton;
        Panel statusStrip;
        Label statusDot;
        float dpiScale = 1f;
        int S(int px) { return (int)Math.Round(px * dpiScale); }

        void BuildUi()
        {
            using (Graphics g = CreateGraphics()) dpiScale = g.DpiY / 96f;
            Pal.Scale = dpiScale;
            SuspendLayout();
            if (!rebuilding)
            {
                // (the window itself is set up once; a change of colours only builds what is in it again)
                AutoScaleDimensions = new SizeF(96F, 96F);
                AutoScaleMode = AutoScaleMode.Dpi;
                Font = new Font("Segoe UI", 9F);
                Text = "WoW Window Tiler " + Version;
                try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
                FormBorderStyle = FormBorderStyle.FixedSingle;
                MaximizeBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(960, 760);
            }
            BackColor = Bg;
            ForeColor = Fg;

            // ----- header -----
            var header = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Header };
            var title = new Label { Text = "WoW Window Tiler", ForeColor = TitleGold, Font = new Font("Segoe UI Semibold", 13F),
                AutoSize = true, Location = new Point(16, 9), BackColor = Color.Transparent };
            var sub = new Label { Text = "Tiles your clients, keeps them 16:9, one key to swap the main.  Works with Retail, Classic, WoW Forever and PTR clients.", ForeColor = Muted,
                AutoSize = true, Location = new Point(17, 32), BackColor = Color.Transparent };
            raidButton = Flat("Raid mode", Ready, ReadyInk, delegate { ToggleRaidMode(); }, "shield");
            raidButton.AutoSize = false; raidButton.Size = new Size(130, 32); raidButton.Margin = new Padding(0);
            raidButton.Font = new Font("Segoe UI Semibold", 9F);
            var headerRight = new Panel { Dock = DockStyle.Right, Width = 150, BackColor = Color.Transparent };
            raidButton.Location = new Point(4, 11);
            headerRight.Controls.Add(raidButton);
            header.Controls.Add(title); header.Controls.Add(sub); header.Controls.Add(headerRight);
            Controls.Add(header);

            // ----- status strip (bottom) -----
            statusStrip = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Header };
            statusDot = new Label { Text = "\u25CF", AutoSize = true, Location = new Point(10, 6), ForeColor = Muted, Font = new Font("Segoe UI", 10F) };
            statusLabel = new Label { AutoSize = false, Location = new Point(28, 0), Height = 30, Width = 720, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Fg, Text = "Starting...", AutoEllipsis = true };
            statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            statusStrip.Controls.Add(statusDot); statusStrip.Controls.Add(statusLabel);
            Controls.Add(statusStrip);

            // ----- body: two columns -----
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12, 10, 12, 8) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 350));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(body);
            body.BringToFront();

            // --- left: settings card with tabs ---
            tabs = new DarkTabs { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0) };
            var tabLayout = new TabPage("Layout") { BackColor = Card, ForeColor = Fg, Padding = new Padding(10), Tag = "grid" };
            var tabBehavior = new TabPage("Behavior") { BackColor = Card, ForeColor = Fg, Padding = new Padding(10), Tag = "settings" };
            var tabHotkeys = new TabPage("Hotkeys") { BackColor = Card, ForeColor = Fg, Padding = new Padding(10), Tag = "keyboard" };
            var tabLook = new TabPage("Look") { BackColor = Card, ForeColor = Fg, Padding = new Padding(10), Tag = "look" };
            tabs.TabPages.Add(tabLayout); tabs.TabPages.Add(tabBehavior); tabs.TabPages.Add(tabHotkeys); tabs.TabPages.Add(tabLook);
            body.Controls.Add(tabs, 0, 0);

            // Layout tab
            var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int row = 0;

            sideBox = Combo(SideNames, Math.Max(0, Array.IndexOf(SideKeys, cfg.MainSide)));
            AddRow(grid, ref row, "Main goes", sideBox);

            var mainsRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), WrapContents = false };
            mainsBox = new Stepper { Minimum = 1, Maximum = 4, Width = 58, Value = Math.Max(1, Math.Min(4, cfg.Mains)), Margin = new Padding(0, 2, 0, 2) };
            mainsBox.ValueChanged += delegate { SettingChanged(); };
            mainsRow.Controls.Add(mainsBox);
            mainsRow.Controls.Add(new Label { Text = "big windows", AutoSize = true, ForeColor = Muted, Margin = new Padding(6, 5, 0, 0) });
            AddRow(grid, ref row, "Mains", mainsRow);

            arrangeBox = Combo(ArrangeNames, Math.Max(0, Array.IndexOf(ArrangeKeys, cfg.MainsArrange)));
            Pal.Tip(arrangeBox, "With two or more mains: next to each other, on top of each other, or whichever gives the biggest windows (side by side when both are the same size).");
            arrangeBox.Enabled = cfg.Layout != "custom" && cfg.Mains > 1;
            AddRow(grid, ref row, "Mains sit", arrangeBox);

            altPrefBox = Combo(AltPrefNames, Math.Max(0, Array.IndexOf(AltPrefKeys, cfg.AltPref)));
            AddRow(grid, ref row, "Alt size", altPrefBox);

            aspectBox = Combo(AspectNames, Math.Max(0, Array.IndexOf(AspectKeys, cfg.Aspect)));
            AddRow(grid, ref row, "Aspect", aspectBox);

            var monNames = new List<string>();
            for (int i = 0; i < monitors.Length; i++)
                monNames.Add(string.Format("{0}: {1}x{2}{3}", i + 1, monitors[i].Bounds.Width, monitors[i].Bounds.Height, monitors[i].Primary ? "  (primary)" : ""));
            monitorBox = Combo(monNames.ToArray(), Math.Max(0, Math.Min(cfg.Monitor, monitors.Length - 1)));
            AddRow(grid, ref row, "Monitor", monitorBox);

            var altNames = new List<string>(); altNames.Add("Same monitor (use layout)");
            for (int i = 0; i < monitors.Length; i++) altNames.Add("Monitor " + (i + 1) + "  (" + monitors[i].Bounds.Width + "x" + monitors[i].Bounds.Height + ")");
            altMonitorBox = Combo(altNames.ToArray(), cfg.AltMonitor < 0 ? 0 : Math.Min(cfg.AltMonitor + 1, monitors.Length));
            AddRow(grid, ref row, "Alts on", altMonitorBox);

            var gapRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), WrapContents = false };
            gapBox = new Stepper { Minimum = 0, Maximum = 60, Width = 58, Value = cfg.Gap, Margin = new Padding(0, 2, 0, 2) };
            gapBox.ValueChanged += delegate { SettingChanged(); };
            gapRow.Controls.Add(gapBox);
            gapRow.Controls.Add(new Label { Text = "px between windows", AutoSize = true, ForeColor = Muted, Margin = new Padding(6, 5, 0, 0) });
            AddRow(grid, ref row, "Gap", gapRow);

            // Two short rows (top/bottom, left/right) so all four boxes fit the column.
            reserveTop = ReserveBox(cfg.ReserveTop); reserveBottom = ReserveBox(cfg.ReserveBottom);
            reserveLeft = ReserveBox(cfg.ReserveLeft); reserveRight = ReserveBox(cfg.ReserveRight);
            var reserve = new TableLayoutPanel { AutoSize = true, Margin = new Padding(0), ColumnCount = 4, RowCount = 2 };
            for (int ci = 0; ci < 4; ci++) reserve.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            reserve.Controls.Add(Tiny("top"), 0, 0); reserve.Controls.Add(reserveTop, 1, 0);
            reserve.Controls.Add(Tiny("bottom"), 2, 0); reserve.Controls.Add(reserveBottom, 3, 0);
            reserve.Controls.Add(Tiny("left"), 0, 1); reserve.Controls.Add(reserveLeft, 1, 1);
            reserve.Controls.Add(Tiny("right"), 2, 1); reserve.Controls.Add(reserveRight, 3, 1);
            Pal.Tip(reserve, "Pixels to keep free at each screen edge (for a stream overlay, dock, second taskbar...).");
            AddRow(grid, ref row, "Keep free", reserve);

            taskbarBox = Check("Cover the taskbar", cfg.CoverTaskbar);
            borderBox = Check("Borderless clients (no title bars)", cfg.Borderless);
            var layoutChecks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 0), WrapContents = false };
            layoutChecks.Controls.Add(taskbarBox); layoutChecks.Controls.Add(borderBox);

            var layoutHelp = Note("The layout is worked out for you: least empty space on your monitor, every window at the chosen aspect. Say where the main goes and the rest follows. Want full control? Click 'Customize layout' under the preview and drag the slots.");
            layoutHelp.Height = 76;
            tabLayout.Controls.Add(layoutHelp); tabLayout.Controls.Add(layoutChecks); tabLayout.Controls.Add(grid);
            layoutHelp.Dock = DockStyle.Bottom;

            // Behavior tab
            autoBox = Check("Auto-tile when clients open or close", cfg.AutoApply);
            focusBox = Check("Focus the client swapped to main", cfg.FocusOnSwap);
            topBox = Check("Keep this window on top", cfg.AlwaysOnTop);
            raidMinBox = Check("Raid mode minimizes the alts", cfg.RaidMinimizeAlts);
            startupBox = Check("Start with Windows", Startup.IsEnabled);
            startMinBox = Check("Start minimized to the tray", cfg.StartMinimized);
            swapFocusBox = Check("Shift+click into an alt to make it the main", cfg.SwapOnFocus);
            confirmCloseBox = Check("Ask before closing a client from here", cfg.ConfirmClose);
            var behavior = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Top, WrapContents = false };
            behavior.Controls.Add(autoBox); behavior.Controls.Add(focusBox); behavior.Controls.Add(topBox); behavior.Controls.Add(raidMinBox);
            behavior.Controls.Add(swapFocusBox); behavior.Controls.Add(confirmCloseBox); behavior.Controls.Add(startupBox); behavior.Controls.Add(startMinBox);

            var methodGrid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 10, 0, 0) };
            methodGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            methodGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int mrow = 0;
            methodBox = Combo(new string[] { "Fake a mouse drag (default)", "Two-step resize", "Minimize + restore", "Plain resize", "Real drag (moves mouse briefly)" },
                Math.Max(0, Math.Min(cfg.ResizeMethod, 4)));
            AddRow(methodGrid, ref mrow, "Resize via", methodBox);

            // Updates
            var updRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0, 12, 0, 0) };
            updateButton = Flat("Check for updates", Field, Fg, delegate { CheckForUpdates(true); }, "update");
            updRow.Controls.Add(updateButton);
            updRow.Controls.Add(new Label { Text = "version " + Version, AutoSize = true, ForeColor = Muted, Margin = new Padding(4, 6, 0, 0) });
            updateCheckBox = Check("Check for updates when the tiler starts", cfg.CheckUpdates);
            updateCheckBox.Margin = new Padding(0, 6, 0, 0);
            var updPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Top, WrapContents = false, Margin = new Padding(0) };
            updPanel.Controls.Add(updRow); updPanel.Controls.Add(updateCheckBox);

            var behaviorHelp = Note("Clients must be in plain Windowed mode (not Windowed (Fullscreen)), or they render at a fixed resolution and look blurry when enlarged. 'Fix display mode' writes that into each client's Config.wtf.");
            tabBehavior.Controls.Add(behaviorHelp); tabBehavior.Controls.Add(updPanel); tabBehavior.Controls.Add(methodGrid); tabBehavior.Controls.Add(behavior);
            behaviorHelp.Dock = DockStyle.Bottom;

            // Hotkeys tab
            var hk = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            hk.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            hk.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int hrow = 0;
            AddRow(hk, ref hrow, "Next -> main", Recorder("next"));
            AddRow(hk, ref hrow, "Prev -> main", Recorder("prev"));
            AddRow(hk, ref hrow, "Re-tile", Recorder("retile"));
            AddRow(hk, ref hrow, "Raid mode", Recorder("raid"));
            slotRecorder = new KeyRecorder { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };
            string slotPrefix = Get(cfg.Hotkeys, "slot1");
            int cut = slotPrefix.LastIndexOf('+'); if (cut > 0) slotPrefix = slotPrefix.Substring(0, cut);
            slotRecorder.Set(slotPrefix + "+1");
            slotRecorder.BindingChanged += delegate
            {
                // Whatever key they press, keep the modifiers and bind 1..9 with them.
                string b = slotRecorder.Binding;
                int c2 = b.LastIndexOf('+');
                string mods = c2 > 0 ? b.Substring(0, c2) : "";
                for (int n = 1; n <= 9; n++) cfg.Hotkeys["slot" + n] = mods.Length == 0 ? n.ToString() : mods + "+" + n;
                slotRecorder.Set(mods.Length == 0 ? "1" : mods + "+1");
                cfg.Save(); RegisterHotkeys();
            };
            AddRow(hk, ref hrow, "Slot 1-9 -> main", slotRecorder);

            swapModBox = Combo(SwapModNames, Math.Max(0, Array.IndexOf(SwapModKeys, cfg.SwapModifier)));
            AddRow(hk, ref hrow, "Click-swap key", swapModBox);

            var resetBtn = Flat("Reset to defaults", Field, Fg, delegate
            {
                var d = new Config();
                foreach (string n in Config.HotkeyNames) cfg.Hotkeys[n] = d.Hotkeys[n];
                cfg.SwapModifier = d.SwapModifier;
                foreach (KeyValuePair<string, KeyRecorder> kv in recorders) kv.Value.Set(cfg.Hotkeys[kv.Key]);
                slotRecorder.Set("ctrl+alt+1");
                swapModBox.SelectedIndex = Math.Max(0, Array.IndexOf(SwapModKeys, cfg.SwapModifier));
                cfg.Save(); RegisterHotkeys();
            }, "reset");
            resetBtn.Margin = new Padding(0, 10, 0, 0);
            var resetRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0) };
            resetRow.Controls.Add(resetBtn);
            var hkHelp = Note("Click a box and press the combination you want (Backspace clears it). Hotkeys are global and apply right away. Click-swap: hold that key and click into an alt to make it the main.");
            tabHotkeys.Controls.Add(hkHelp); tabHotkeys.Controls.Add(resetRow); tabHotkeys.Controls.Add(hk);
            hkHelp.Dock = DockStyle.Bottom;

            // Look tab: every colour of the window, each one the user's to change
            var looks = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            looks.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
            looks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bool anyOwn = false;
            for (int li = 0; li < Pal.Choices.Length; li++)
            {
                string key = Pal.Choices[li][0], name = Pal.Choices[li][1];
                bool mine = Pal.IsOwn(key);
                anyOwn |= mine;
                var sw = new Swatch { Colour = Pal.Get(key), Margin = new Padding(0, 4, 0, 4) };
                sw.Click += delegate { PickColour(key, name); };
                looks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                looks.Controls.Add(sw, 0, li);
                looks.Controls.Add(new Label { Text = name, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = mine ? Fg : Muted, Margin = new Padding(0, 6, 0, 3) }, 1, li);
            }
            var stockBtn = Flat("Back to the default colours", Field, Fg, delegate { cfg.Colors.Clear(); Recolour(); }, "reset");
            stockBtn.Enabled = anyOwn;
            stockBtn.Margin = new Padding(0, 10, 0, 0);
            var stockRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0) };
            stockRow.Controls.Add(stockBtn);
            var lookHelp = Note("Click a colour to change it. The window is drawn in it right away, and it is kept with your other settings.");
            lookHelp.Height = 44;
            tabLook.Controls.Add(lookHelp); tabLook.Controls.Add(stockRow); tabLook.Controls.Add(looks);
            lookHelp.Dock = DockStyle.Bottom;

            // --- right: clients card ---
            var card = new Panel { Dock = DockStyle.Fill, BackColor = Card, Padding = new Padding(12, 10, 12, 10), Margin = new Padding(0) };
            card.Paint += delegate(object sndr, PaintEventArgs pe)
            {
                var r = card.ClientRectangle; r.Width--; r.Height--;
                using (var pen = new Pen(Line)) pe.Graphics.DrawRectangle(pen, r);
            };
            body.Controls.Add(card, 1, 0);

            clientHeader = new Label { Text = "Clients", Font = new Font("Segoe UI Semibold", 10.5F), AutoSize = false, Dock = DockStyle.Fill, Margin = new Padding(0), ForeColor = Fg,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            // (every client at once: minimize / bring back, and close)
            var headRow = new Panel { Dock = DockStyle.Top, Height = S(30), Margin = new Padding(0) };
            var allRow = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0) };
            minAllButton = Flat("Minimize all", Field, Fg, delegate { ParkAll(); }, "minimize");
            closeAllButton = Flat("Close all", Field, Fg, delegate { CloseAllClients(); }, "shut");
            Pal.Tip(minAllButton, "Minimize every client. When they all are, this brings them back.");
            Pal.Tip(closeAllButton, "Close every client. Each game exits right away (you are asked first).");
            foreach (FlatBtn ab in new[] { minAllButton, closeAllButton }) { ab.Margin = new Padding(4, 1, 0, 1); ab.Padding = new Padding(6, 3, 6, 3); allRow.Controls.Add(ab); }
            headRow.Controls.Add(clientHeader); headRow.Controls.Add(allRow);
            var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0), Padding = new Padding(0, 6, 0, 6) };
            tools.Controls.Add(Flat("Apply layout", Ready, ReadyInk, delegate { ApplyLayout(false); }, "grid"));
            tools.Controls.Add(Flat("Prev", Field, Fg, delegate { Rotate(-1); }, "left"));
            var nextBtn = Flat("Next", Field, Fg, delegate { Rotate(1); }, "right");
            nextBtn.IconAfter = true;
            tools.Controls.Add(nextBtn);
            var refreshBtn = Flat("", Field, Fg, delegate { RefreshClients(false); }, "refresh");   // (a picture alone: the five fit one line)
            Pal.Tip(refreshBtn, "Refresh: look for clients again");
            tools.Controls.Add(refreshBtn);
            tools.Controls.Add(Flat("Fix display mode", Field, Rust, delegate { FixDisplayMode(); }, "wrench"));
            foreach (Control tb in tools.Controls) { tb.Margin = new Padding(0, 0, 4, 4); tb.Padding = new Padding(6, 3, 6, 3); }   // (all five on one line)

            clientTable = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 5, Margin = new Padding(0) };
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122));
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 212));
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
            Pal.Scrollbars(clientTable);

            preview = new LayoutPreview { Dock = DockStyle.Top, Height = S(230), Margin = new Padding(0), Font = new Font("Segoe UI", 8F) };
            preview.SwapRequested += delegate(int a, int b) { SwapSlots(a, b); };
            preview.MainRequested += delegate(int a) { if (a < order.Count) MakeMain(order[a]); };
            preview.DeleteRequested += delegate(int a) { DeleteCustomSlot(a); };
            preview.SlotMainToggled += delegate(int a) { ToggleMainSlot(a); };
            preview.SlotsChanged += delegate { CustomSlotsEdited(); };
            preview.Arranged += delegate { SyncThumbs(); };

            var previewHint = new Label { Dock = DockStyle.Top, AutoSize = false, Height = S(20), ForeColor = Muted, Font = new Font("Segoe UI", 8F),
                Text = "Drag a client onto another to swap. Double-click = make main.", TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0) };
            previewHintLabel = previewHint;

            var editRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 4) };
            editButton = Flat("Customize layout", Field, Fg, delegate { ToggleEdit(); }, "edit");
            addSlotButton = Flat("Add slot", Field, Fg, delegate { AddCustomSlot(); }, "add");
            addSlotButton.Visible = false;
            autoButton = Flat("Back to automatic", Field, Fg, delegate { BackToAutomatic(); }, "reset");
            captureButton = Flat("Use windows as they are", Field, Fg, delegate { CaptureDesktop(); }, "camera");
            Pal.Tip(captureButton, "Move and size your WoW windows on the desktop however you like (next to each other, overlapping,\n"
                + "on any monitor), then press this: that arrangement becomes the custom layout and is kept from then on.");
            Pal.Tip(editButton, "Draw the layout yourself: move and size every slot in the preview, and double-click a slot to make it a main slot.");
            editRow.Controls.Add(editButton); editRow.Controls.Add(addSlotButton); editRow.Controls.Add(captureButton); editRow.Controls.Add(autoButton);
            liveBox = new Tick { Text = "Show the clients", AutoSize = true, Checked = cfg.PreviewLive, Margin = new Padding(S(6), S(5), 0, 0) };
            Pal.Tip(liveBox, "The preview shows what each client looks like right now, so you can tell which is which.\nUntick for plain tiles.");
            liveBox.CheckedChanged += delegate { if (!loading) SetPreviewLive(liveBox.Checked); };
            editRow.Controls.Add(liveBox);
            SetEditUi(false);

            card.Controls.Add(clientTable); card.Controls.Add(editRow); card.Controls.Add(previewHint); card.Controls.Add(preview); card.Controls.Add(tools); card.Controls.Add(headRow);

            TopMost = cfg.AlwaysOnTop;
            // (built again after the window was first shown, the new pieces are still at their
            // 100% sizes: the display's scale is applied to them here, as it was the first time)
            if (rebuilding && dpiScale != 1f)
                foreach (Control c in Controls) c.Scale(new SizeF(dpiScale, dpiScale));
            ResumeLayout(false);
            PerformLayout();
            Darken(this);
            if (!rebuilding) normalSize = Size;
        }

        // ---------------- your own colours ----------------

        void PickColour(string key, string name)
        {
            Color picked;
            using (var dlg = new ColourDialog(name, Pal.Get(key), Pal.Stock(key), Font))
            {
                dlg.HandleCreated += delegate { DarkTitleBar(dlg.Handle); };
                try { dlg.Icon = Icon; } catch (Exception) { }
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                picked = dlg.Picked;
            }
            if (picked.ToArgb() == Pal.Stock(key).ToArgb()) cfg.Colors.Remove(key);      // (the Default button shows that colour)
            else cfg.Colors[key] = Pal.ToHex(picked);
            Recolour();
        }

        // Keep the colours, take them into use and build what is in the window again in them.
        // Everything the window was showing (the tab, an edit in progress, raid mode, the
        // status line) is put back as it was.
        void Recolour()
        {
            cfg.Save();
            Pal.Use(cfg.Colors);
            bool wasLoading = loading;
            loading = true; rebuilding = true;
            try
            {
                int tab = tabs.SelectedIndex;
                bool editing = preview.EditMode, canUpdate = updateButton.Enabled;
                string status = statusLabel.Text;
                var old = new List<Control>();
                foreach (Control c in Controls) old.Add(c);
                Controls.Clear();
                foreach (Control c in old) c.Dispose();
                recorders.Clear();
                BuildUi();
                tabs.SelectedIndex = tab;
                preview.EditMode = editing;
                SetEditUi(editing);
                raidButton.Text = raidMode ? "Leave raid mode" : "Raid mode";
                updateButton.Enabled = canUpdate;
                RebuildClientList();
                SetStatus(status);
                if (IsHandleCreated) DarkTitleBar(Handle);
            }
            finally { loading = wasLoading; rebuilding = false; }
        }

        void BuildTray()
        {
            tray = new NotifyIcon();
            try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { tray.Icon = SystemIcons.Application; }
            tray.Text = "WoW Window Tiler";
            tray.Visible = true;
            var menu = new ContextMenuStrip { Renderer = new MenuLook() };   // (the pictures are drawn in the image margin by MenuLook)
            menu.Items.Add("Open", null, delegate { Log.Write("Tray: Open clicked."); BeginInvoke((MethodInvoker)delegate { ShowFromTray(); }); }).Tag = "icon:window";
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Apply layout", null, delegate { ApplyLayout(false); }).Tag = "icon:grid";
            menu.Items.Add("Next to main", null, delegate { Rotate(1); }).Tag = "icon:right";
            menu.Items.Add("Previous to main", null, delegate { Rotate(-1); }).Tag = "icon:left";
            menu.Items.Add("Raid mode", null, delegate { ToggleRaidMode(); }).Tag = "icon:shield";
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { reallyClose = true; Close(); }).Tag = "icon:power";
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { Log.Write("Tray: double-click."); BeginInvoke((MethodInvoker)delegate { ShowFromTray(); }); };
        }

        // ---------------- preview & custom layout editor ----------------

        void UpdatePreview()
        {
            if (preview == null) return;
            preview.Monitors = InvolvedMonitors();
            preview.Canvas = CanvasRect();
            preview.Aspect = ParseAspect(cfg.Aspect);
            preview.MainCount = MainCount;
            preview.EditMode = preview.EditMode && cfg.Layout == "custom";
            // (while editing, the main slots are the layout's own: not limited by how many clients run)
            if (preview.EditMode) preview.MainCount = Math.Max(1, Math.Min(cfg.Mains, Math.Max(1, cfg.CustomSlots.Count)));
            var tiles = new List<LayoutPreview.Tile>();
            List<Rectangle> slots = CurrentSlots(Math.Max(order.Count, preview.EditMode ? 0 : (order.Count == 0 && cfg.Layout != "custom" ? 5 : order.Count)));
            for (int i = 0; i < slots.Count; i++)
            {
                var t = new LayoutPreview.Tile { Px = slots[i] };
                if (i < order.Count) { t.Hwnd = order[i]; t.Label = known[order[i]].Label; t.IsMain = i < MainCount; t.Minimized = Native.IsIconic(order[i]); }
                else t.Empty = true;
                tiles.Add(t);
            }
            preview.Tiles = tiles;
            preview.Live = cfg.PreviewLive && !thumbsBroken;
            preview.Invalidate();
        }

        // ---------------- the clients' own pictures in the preview ----------------
        // Windows draws a live, scaled picture of each client inside this window (the same
        // thing the taskbar's previews are), in the box the preview keeps free for it. It
        // costs this program nothing while it shows: Windows keeps it up to date.
        // Not while slots are being edited or a tile is being dragged (the picture would
        // cover the handles), not for a minimized client (Windows has no picture of one).
        readonly Dictionary<IntPtr, IntPtr> thumbs = new Dictionary<IntPtr, IntPtr>();
        bool thumbsBroken;

        void DropThumbs()
        {
            foreach (IntPtr th in thumbs.Values) { try { Native.DwmUnregisterThumbnail(th); } catch (Exception) { } }
            thumbs.Clear();
        }

        void SyncThumbs()
        {
            if (preview == null || !IsHandleCreated || thumbsBroken) return;
            var want = new Dictionary<IntPtr, Rectangle>();
            bool show = cfg.PreviewLive && preview.Live && !preview.EditMode && !preview.Dragging && Visible && WindowState != FormWindowState.Minimized;
            if (show)
            {
                Rectangle seen = RectangleToClient(preview.RectangleToScreen(preview.ClientRectangle));
                for (int i = 0; i < preview.Tiles.Count; i++)
                {
                    LayoutPreview.Tile t = preview.Tiles[i];
                    if (t.Empty || t.Hwnd == IntPtr.Zero || t.Minimized || want.ContainsKey(t.Hwnd)) continue;
                    Rectangle box = preview.PictureBox(i);
                    if (box.IsEmpty) continue;
                    Rectangle inWindow = RectangleToClient(preview.RectangleToScreen(box));
                    if (seen.Contains(inWindow)) want[t.Hwnd] = inWindow;
                }
            }
            foreach (IntPtr h in new List<IntPtr>(thumbs.Keys))
                if (!want.ContainsKey(h)) { try { Native.DwmUnregisterThumbnail(thumbs[h]); } catch (Exception) { } thumbs.Remove(h); }
            foreach (KeyValuePair<IntPtr, Rectangle> kv in want)
            {
                try
                {
                    IntPtr th;
                    if (!thumbs.TryGetValue(kv.Key, out th))
                    {
                        if (Native.DwmRegisterThumbnail(Handle, kv.Key, out th) != 0 || th == IntPtr.Zero)
                        {
                            // no picture of this one: its tile goes back to a plain one
                            if (preview.NoPicture.Add(kv.Key)) preview.Invalidate();
                            continue;
                        }
                        thumbs[kv.Key] = th;
                    }
                    // (Windows stretches the picture to the box: keep the client's own shape, centred in it)
                    Rectangle box = kv.Value;
                    Native.SIZE src;
                    if (Native.DwmQueryThumbnailSourceSize(th, out src) == 0 && src.Width > 0 && src.Height > 0)
                    {
                        double k = Math.Min(box.Width / (double)src.Width, box.Height / (double)src.Height);
                        int w = Math.Max(1, (int)Math.Round(src.Width * k)), h = Math.Max(1, (int)Math.Round(src.Height * k));
                        box = new Rectangle(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
                    }
                    var p = new Native.ThumbProps
                    {
                        Flags = Native.TNP_DEST | Native.TNP_VISIBLE | Native.TNP_OPACITY | Native.TNP_CLIENTONLY,
                        Dest = new Native.RECT { Left = box.Left, Top = box.Top, Right = box.Right, Bottom = box.Bottom },
                        Opacity = 255, Visible = true, ClientOnly = true
                    };
                    Native.DwmUpdateThumbnailProperties(th, ref p);
                }
                catch (Exception ex)
                {
                    // (a Windows without this: the preview goes back to plain tiles, once and for all)
                    Log.Write("Live preview is not available: " + ex.Message);
                    thumbsBroken = true; DropThumbs();
                    preview.Live = false; preview.Invalidate();
                    return;
                }
            }
        }

        void SetPreviewLive(bool on)
        {
            cfg.PreviewLive = on;
            cfg.Save();
            UpdatePreview();
            SyncThumbs();
        }

        // ---------------- minimize, bring back, close ----------------
        // A client minimized from here is PARKED: it keeps its slot, and "Apply layout" and the
        // swaps leave it minimized until it is brought back from here (or from the taskbar).

        void ParkClient(IntPtr hwnd, bool park)
        {
            if (!known.ContainsKey(hwnd) || !Native.IsWindow(hwnd)) return;
            known[hwnd].Parked = park;
            Native.ShowWindow(hwnd, park ? Native.SW_MINIMIZE : Native.SW_RESTORE);
            if (!park && cfg.AutoApply && !raidMode && order.Contains(hwnd)) ApplyLayout(false);
            else { RebuildClientList(); }
            SetStatus((park ? "Minimized " : "Brought back ") + known[hwnd].Label + ".");
        }

        // Minimize every client; when they all are, bring them all back.
        void ParkAll()
        {
            var all = new List<IntPtr>();
            foreach (WowWindow w in known.Values) if (Native.IsWindow(w.Hwnd)) all.Add(w.Hwnd);
            if (all.Count == 0) return;
            bool allDown = true;
            foreach (IntPtr h in all) if (!Native.IsIconic(h)) allDown = false;
            foreach (IntPtr h in all)
            {
                known[h].Parked = !allDown;
                if (allDown) Native.ShowWindow(h, Native.SW_RESTORE);
                else if (!Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_MINIMIZE);
            }
            if (allDown && cfg.AutoApply && !raidMode && order.Count > 0) ApplyLayout(false);
            else RebuildClientList();
            SetStatus(allDown ? "Brought every client back." : "Minimized every client.");
        }

        // Ask a client to close, as its own X button would. The game exits at once.
        void CloseClient(IntPtr hwnd)
        {
            if (!known.ContainsKey(hwnd)) return;
            string who = known[hwnd].Label;
            if (cfg.ConfirmClose && MessageBox.Show(this, "Close " + who + "?\n\nThe game exits right away, as if you had pressed its X.",
                    "Close client", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Native.PostMessageW(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            SetStatus("Asked " + who + " to close.");
        }

        void CloseAllClients()
        {
            var all = new List<IntPtr>();
            foreach (WowWindow w in known.Values) if (Native.IsWindow(w.Hwnd)) all.Add(w.Hwnd);
            if (all.Count == 0) return;
            if (MessageBox.Show(this, "Close " + (all.Count == 1 ? "the client" : "all " + all.Count + " clients") + "?\n\nEvery game exits right away.",
                    "Close clients", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            foreach (IntPtr h in all) Native.PostMessageW(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            SetStatus("Asked " + all.Count + " client(s) to close.");
        }

        // ---------------- always a main ----------------
        // A client can be marked "always a main". Clients are told apart the way their labels
        // are: by the order they were first seen in (the first one is "Client 1" whatever its
        // label says now). A marked client is put in a main slot when the clients are found;
        // making another one the main by hand still works, until the clients are found again.

        bool IsAlwaysMain(WowWindow w) { return w != null && cfg.AlwaysMain.Contains(w.LoginIndex); }

        // The marked clients first (in the order they were marked), the rest as they were.
        // True when that changed the order.
        bool PinMains()
        {
            var first = new List<IntPtr>();
            foreach (int idx in cfg.AlwaysMain)
                foreach (IntPtr h in order)
                    if (known.ContainsKey(h) && known[h].LoginIndex == idx && !first.Contains(h)) first.Add(h);
            if (first.Count == 0) return false;
            var next = new List<IntPtr>(first);
            foreach (IntPtr h in order) if (!first.Contains(h)) next.Add(h);
            bool changed = false;
            for (int i = 0; i < next.Count; i++) if (next[i] != order[i]) changed = true;
            order = next;
            return changed;
        }

        void SetAlwaysMain(IntPtr hwnd, bool on)
        {
            if (!known.ContainsKey(hwnd)) return;
            WowWindow w = known[hwnd];
            cfg.AlwaysMain.Remove(w.LoginIndex);
            if (on) cfg.AlwaysMain.Add(w.LoginIndex);
            cfg.Save();
            if (on && w.Ignored) { SetIgnored(hwnd, false); }
            if (on && PinMains() && cfg.AutoApply && !raidMode) ApplyLayout(false);
            else RebuildClientList();
            SetStatus(on ? w.Label + " is always a main now." : w.Label + " is no longer always a main.");
        }

        void SwapSlots(int a, int b)
        {
            if (a < 0 || b < 0 || a >= order.Count || b >= order.Count) return;
            IntPtr t = order[a]; order[a] = order[b]; order[b] = t;
            ApplyLayout(a == 0 || b == 0);
        }

        void ToggleEdit()
        {
            if (!preview.EditMode)
            {
                if (cfg.Layout != "custom")
                {
                    // Seed the custom slots from whatever the current layout would do.
                    List<Rectangle> seed = CurrentSlots(Math.Max(order.Count, 5));
                    Rectangle c = CanvasRect();
                    cfg.CustomSlots.Clear();
                    foreach (Rectangle r in seed) cfg.CustomSlots.Add(ToFrac(r, c));
                    cfg.Layout = "custom";
                    cfg.Save();
                }
                preview.EditMode = true;
                SetEditUi(true);
                SetStatus("Editing the custom layout. Clients follow as you drag.");
            }
            else
            {
                preview.EditMode = false;
                SetEditUi(false);
                cfg.Save();
                if (cfg.AutoApply && !raidMode && order.Count > 0) ApplyLayout(false);
            }
            UpdatePreview();
        }

        // Buttons, hint text and which Layout-tab controls apply, for the current mode:
        // automatic, custom, or custom-while-editing.
        void SetEditUi(bool editing)
        {
            bool custom = cfg.Layout == "custom";
            editButton.Text = editing ? "Done editing" : custom ? "Edit custom layout" : "Customize layout";
            editButton.Icon = editing ? "ok" : "edit";
            addSlotButton.Visible = editing;
            autoButton.Visible = custom;
            if (captureButton != null) captureButton.Visible = !editing;
            previewHintLabel.Text = editing
                ? "Drag = move, corner = resize, double-click = main or not, right-click = delete. Slots may overlap."
                : custom ? "Custom layout. Drag a client onto another to swap; double-click = make main."
                         : "Automatic layout. Drag a client onto another to swap; double-click = make main.";
            if (sideBox != null) sideBox.Enabled = !custom;        // the solver's options don't apply to hand-drawn slots
            if (altPrefBox != null) altPrefBox.Enabled = !custom;
            if (arrangeBox != null) arrangeBox.Enabled = !custom && cfg.Mains > 1;
        }

        void BackToAutomatic()
        {
            preview.EditMode = false;
            cfg.Layout = "auto";
            cfg.Save();
            SetEditUi(false);
            SetStatus("Back to the automatic layout.");
            if (cfg.AutoApply && !raidMode && order.Count > 0) ApplyLayout(false);
            UpdatePreview();
        }

        static RectangleF ToFrac(Rectangle r, Rectangle c)
        {
            return new RectangleF((r.X - c.X) / (float)c.Width, (r.Y - c.Y) / (float)c.Height, r.Width / (float)c.Width, r.Height / (float)c.Height);
        }

        void CustomSlotsEdited()
        {
            Rectangle c = CanvasRect();
            cfg.CustomSlots.Clear();
            foreach (LayoutPreview.Tile t in preview.Tiles) cfg.CustomSlots.Add(ToFrac(t.Px, c));
            cfg.Save();
            if (cfg.AutoApply && !raidMode && order.Count > 0) ApplyLayout(false); else UpdatePreview();
        }

        void AddCustomSlot()
        {
            if (cfg.Layout != "custom") return;
            Rectangle c = CanvasRect();
            double aspect = ParseAspect(cfg.Aspect); if (aspect <= 0) aspect = 16.0 / 9.0;
            int w = c.Width / 4, h = (int)Math.Round(w / aspect);
            int n = cfg.CustomSlots.Count;
            cfg.CustomSlots.Add(ToFrac(new Rectangle(c.X + c.Width / 2 - w / 2 + n * 20, c.Y + c.Height / 2 - h / 2 + n * 20, w, h), c));
            cfg.Save();
            UpdatePreview();
        }

        // The clients where they stand on the desktop right now become the custom layout: move
        // and size the real windows by hand (next to each other, overlapping, on any monitor),
        // then press the button. Slot i is the client in place i, so the mains stay the mains.
        // Nothing is moved by this: the windows are already where they should be.
        void CaptureDesktop()
        {
            if (raidMode) { SetStatus("Leave raid mode first, then place the windows."); return; }
            if (order.Count == 0) { SetStatus("No clients to read. Start your WoW clients first."); return; }
            Rectangle c = CanvasRect();
            if (c.Width <= 0 || c.Height <= 0) { SetStatus("Could not read the monitor's size."); return; }
            List<Rectangle> before = CurrentSlots(order.Count);     // where a minimized client would have gone
            var slots = new List<RectangleF>();
            int kept = 0;
            for (int i = 0; i < order.Count; i++)
            {
                IntPtr h = order[i];
                Rectangle r = Rectangle.Empty;
                bool read = Native.IsWindow(h) && !Native.IsIconic(h) && Native.TryGetWindowRect(h, out r) && r.Width > 0 && r.Height > 0;
                if (!read)
                {
                    // minimized or gone: it keeps the slot it had (or a quarter of the screen)
                    r = i < before.Count ? before[i] : new Rectangle(c.X, c.Y, Math.Max(100, c.Width / 4), Math.Max(60, c.Height / 4));
                    kept++;
                }
                slots.Add(ToFrac(r, c));
            }
            cfg.CustomSlots.Clear();
            cfg.CustomSlots.AddRange(slots);
            cfg.Layout = "custom";
            preview.EditMode = false;
            cfg.Save();
            SetEditUi(false);
            UpdatePreview();
            SetStatus("Saved where your " + order.Count + " client" + (order.Count == 1 ? " is" : "s are") + " now as the custom layout."
                + (kept > 0 ? " " + kept + " minimized: kept the slot " + (kept == 1 ? "it" : "they") + " had." : ""));
            Log.Write("CaptureDesktop: " + order.Count + " slots from the desktop, " + kept + " kept.");
        }

        // Edit mode, double-click on a slot: a main slot becomes an alt slot, an alt slot a main
        // slot. The main slots are the first ones of the list, so the slot moves in the list and
        // the number of mains follows; the client standing in it moves with it.
        void ToggleMainSlot(int i)
        {
            if (cfg.Layout != "custom" || i < 0 || i >= cfg.CustomSlots.Count) return;
            int mains = Math.Max(1, Math.Min(cfg.Mains, cfg.CustomSlots.Count));
            int to;
            if (i >= mains)
            {
                if (mains >= 4) { SetStatus("Four mains is the most."); return; }
                to = mains; mains++;
            }
            else
            {
                if (mains <= 1) { SetStatus("One slot is always the main. Double-click another slot to add a main."); return; }
                to = mains - 1; mains--;
            }
            RectangleF slot = cfg.CustomSlots[i];
            cfg.CustomSlots.RemoveAt(i); cfg.CustomSlots.Insert(to, slot);
            if (i < order.Count && to < order.Count) { IntPtr h = order[i]; order.RemoveAt(i); order.Insert(to, h); }
            cfg.Mains = mains;
            cfg.Save();
            // (the box's own change handler reads the settings again and redraws)
            if (mainsBox != null && (int)mainsBox.Value != mains) mainsBox.Value = mains; else UpdatePreview();
            SetStatus(mains == 1 ? "One main slot." : mains + " main slots.");
        }

        void DeleteCustomSlot(int i)
        {
            if (cfg.Layout != "custom" || i < 0 || i >= cfg.CustomSlots.Count) return;
            cfg.CustomSlots.RemoveAt(i);
            cfg.Save();
            if (cfg.AutoApply && !raidMode && order.Count > 0 && cfg.CustomSlots.Count > 0) ApplyLayout(false); else UpdatePreview();
        }

        // ---------------- updates ----------------

        Updater.Info pendingUpdate;
        bool offeringUpdate;

        // manual = the user clicked the button, so always say something; otherwise stay quiet unless there's an update.
        void CheckForUpdates(bool manual)
        {
            if (!Updater.Configured)
            {
                if (manual) MessageBox.Show(this, "This build has no update source configured.", "Updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            updateButton.Enabled = false;
            if (manual) SetStatus("Checking for updates...");
            var worker = new System.ComponentModel.BackgroundWorker();
            worker.DoWork += delegate(object sndr, System.ComponentModel.DoWorkEventArgs e) { e.Result = Updater.Check(); };
            worker.RunWorkerCompleted += delegate(object sndr, System.ComponentModel.RunWorkerCompletedEventArgs e)
            {
                updateButton.Enabled = true;
                var info = e.Result as Updater.Info;
                if (info == null || info.Error.Length > 0)
                {
                    if (manual) SetStatus("Update check failed: " + (info != null ? info.Error : "unknown error"));
                    return;
                }
                if (info.Latest <= Updater.Current)
                {
                    if (manual) SetStatus("You're on the latest version (" + Version + ").");
                    return;
                }
                pendingUpdate = info;
                SetStatus("Version " + info.Latest + " is available.");
                if (raidMode && !manual)
                {
                    // Don't interrupt a raid; the prompt comes up when raid mode ends.
                    tray.ShowBalloonTip(8000, "WoW Window Tiler " + info.Latest + " available", "You'll be asked to update when you leave raid mode.", ToolTipIcon.Info);
                    return;
                }
                if (!Visible) ShowFromTray();
                OfferUpdate(info);
            };
            worker.RunWorkerAsync();
        }

        void OnUpdateBalloonClicked(object sender, EventArgs e)
        {
            tray.BalloonTipClicked -= OnUpdateBalloonClicked;
            if (pendingUpdate != null) { ShowFromTray(); OfferUpdate(pendingUpdate); }
        }

        void OfferUpdate(Updater.Info info)
        {
            if (offeringUpdate) return;
            offeringUpdate = true;
            bool wasTop = TopMost;
            TopMost = true;
            DialogResult r;
            try
            {
                r = MessageBox.Show(this,
                    "Version " + info.Latest + " is available (you have " + Version + ").\n\nDownload and restart into it now?\nYour settings and layout are kept.",
                    "WoW Window Tiler update", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            }
            finally { TopMost = wasTop || cfg.AlwaysOnTop; offeringUpdate = false; }
            if (r != DialogResult.Yes) { pendingUpdate = null; SetStatus("Update to " + info.Latest + " skipped. Use 'Check for updates' on the Behavior tab any time."); return; }
            updateButton.Enabled = false;
            SetStatus("Downloading version " + info.Latest + "...");
            var worker = new System.ComponentModel.BackgroundWorker();
            worker.DoWork += delegate(object sndr, System.ComponentModel.DoWorkEventArgs e) { e.Result = Updater.Download(info.DownloadUrl); };
            worker.RunWorkerCompleted += delegate(object sndr, System.ComponentModel.RunWorkerCompletedEventArgs e)
            {
                updateButton.Enabled = true;
                string err = e.Result as string;
                if (!string.IsNullOrEmpty(err)) { SetStatus("Download failed: " + err); return; }
                RestartIntoUpdate();
            };
            worker.RunWorkerAsync();
        }

        // Start a fresh copy that waits for us to exit, then quit. Its Main() swaps WowTiler.new.exe in.
        void RestartIntoUpdate()
        {
            try
            {
                string argsOut = "--wait-for " + Process.GetCurrentProcess().Id + (startHidden ? " --minimized" : "");
                Process.Start(Application.ExecutablePath, argsOut);
            }
            catch (Exception ex) { SetStatus("Could not restart: " + ex.Message + "  (restart the tiler by hand to finish the update)"); return; }
            updating = true;
            reallyClose = true;
            Close();
        }

        // ---------------- swap on focus ----------------
        // Windows tells us whenever the foreground window changes. If it's one of our
        // alts and Shift is held (and we didn't just re-tile), it becomes the main.

        void InstallFocusHook()
        {
            fgProc = OnForegroundChanged;
            fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            swapTimer = new Timer { Interval = 180 };
            swapTimer.Tick += delegate
            {
                swapTimer.Stop();
                IntPtr h = pendingSwap; pendingSwap = IntPtr.Zero;
                if (h == IntPtr.Zero || Native.GetForegroundWindow() != h) return;   // they moved on; ignore
                if (order.Count > 1 && order.IndexOf(h) >= MainCount) MakeMain(h);
            };
        }

        bool SwapModifierHeld()
        {
            string m = cfg.SwapModifier ?? "shift";
            if (m == "none") return true;
            foreach (string part in m.Split('+'))
            {
                int vk = part == "shift" ? 0x10 : part == "ctrl" ? 0x11 : part == "alt" ? 0x12 : 0;
                if (vk != 0 && (Native.GetAsyncKeyState(vk) & 0x8000) == 0) return false;
            }
            return true;
        }

        void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (!cfg.SwapOnFocus || raidMode || loading) return;
            if (hwnd == IntPtr.Zero || !order.Contains(hwnd) || order.IndexOf(hwnd) < MainCount) return;
            if (!SwapModifierHeld()) return;
            if ((DateTime.Now - lastTiled).TotalMilliseconds < 800) return;         // our own re-tile shuffles focus
            pendingSwap = hwnd;
            swapTimer.Stop(); swapTimer.Start();
        }

        bool allowVisible;

        // First Show() is swallowed when starting hidden; the handle is still created so
        // hotkeys and the tray work. Nothing here recreates the window handle.
        protected override void SetVisibleCore(bool value)
        {
            if (startHidden && !allowVisible)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        // Put the window on the tiling monitor, centered, and fully inside its working area.
        // (WinForms' CenterScreen means the monitor the MOUSE is on, which may be a dark or
        // off-to-the-side screen, and that made the tray's Open look like it did nothing.)
        void EnsureOnTilingMonitor()
        {
            Screen s = monitors[Math.Max(0, Math.Min(cfg.Monitor, monitors.Length - 1))];
            Rectangle wa = s.WorkingArea;
            int x = wa.X + (wa.Width - Width) / 2, y = wa.Y + (wa.Height - Height) / 2;
            x = Math.Max(wa.X, Math.Min(x, wa.Right - Width)); y = Math.Max(wa.Y, Math.Min(y, wa.Bottom - Height));
            StartPosition = FormStartPosition.Manual;
            Location = new Point(x, y);
        }

        void ShowFromTray()
        {
            try
            {
                Log.Write(string.Format("ShowFromTray: visible={0} state={1} handle={2} bounds={3}", Visible, WindowState, IsHandleCreated, Bounds));
                allowVisible = true;
                if (!IsHandleCreated) CreateHandle();
                // If it went to the tray by being minimized, Windows may still hold the minimized
                // placement (an off-screen 199x34 stub) even though WinForms says "Normal".
                // Never trust the flag: fix the bounds before and after showing.
                if (LooksCollapsed) RestoreProperBounds("before show");
                Show();
                if (Native.IsIconic(Handle)) { Log.Write("ShowFromTray: window was iconic, restoring"); Native.ShowWindow(Handle, Native.SW_RESTORE); }
                WindowState = FormWindowState.Normal;
                if (LooksCollapsed) RestoreProperBounds("after show");
                Opacity = 1.0;
                if (goodBounds.IsEmpty) EnsureOnTilingMonitor();
                ShowFromTrayFront();
                RememberGoodBounds();
                Log.Write(string.Format("ShowFromTray done: visible={0} state={1} bounds={2}", Visible, WindowState, Bounds));
            }
            catch (Exception ex) { Log.Write("ShowFromTray failed: " + ex); }
        }

        void ShowFromTrayFront()
        {
            // Windows may deny us the foreground (we weren't the last process clicked), which
            // would leave the window behind the full-screen WoW clients. Briefly going topmost
            // puts it in front regardless; then we drop back to the user's setting.
            TopMost = true;
            BringToFront();
            Activate();
            Native.ForceForeground(Handle);
            if (topmostTimer == null)
            {
                topmostTimer = new Timer { Interval = 400 };
                topmostTimer.Tick += delegate { topmostTimer.Stop(); TopMost = cfg.AlwaysOnTop; };
            }
            topmostTimer.Stop(); topmostTimer.Start();
        }

        void HideToTray()
        {
            Hide();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (IsHandleCreated && Native.IsIconic(Handle)) { Native.ShowWindow(Handle, Native.SW_RESTORE); Hide(); }
        }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); SyncThumbs(); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RememberGoodBounds();
            SyncThumbs();
            if (WindowState == FormWindowState.Minimized && Visible) BeginInvoke((MethodInvoker)delegate { HideToTray(); });
        }

        // Apply the dark palette to any control the constructors above didn't cover.
        static void Darken(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is TextBox) { c.BackColor = Field; c.ForeColor = Fg; }
                else if (c is TrackBar) { c.BackColor = Card; }
                else if (c is CheckBox) { c.ForeColor = Fg; ((CheckBox)c).FlatStyle = FlatStyle.Standard; }
                else if (c is TableLayoutPanel || c is FlowLayoutPanel) { c.BackColor = Color.Transparent; }
                Darken(c);
            }
        }

        static string Get(Dictionary<string, string> d, string k) { return d.ContainsKey(k) ? d[k] : "?"; }

        KeyRecorder Recorder(string name)
        {
            var r = new KeyRecorder { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };
            r.Set(Get(cfg.Hotkeys, name));
            r.BindingChanged += delegate { cfg.Hotkeys[name] = r.Binding; cfg.Save(); RegisterHotkeys(); };
            recorders[name] = r;
            return r;
        }

        Drop Combo(string[] items, int selected)
        {
            var c = new Drop { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };
            c.Items.AddRange(items);
            c.SelectedIndex = Math.Min(selected, items.Length - 1);
            c.SelectedIndexChanged += delegate { SettingChanged(); };
            return c;
        }

        static void AddRow(TableLayoutPanel grid, ref int row, string label, Control ctl)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 7, 6, 3), ForeColor = Muted }, 0, row);
            if (ctl.Dock != DockStyle.Fill) ctl.Anchor = AnchorStyles.Left;
            grid.Controls.Add(ctl, 1, row);
            row++;
        }

        CheckBox Check(string text, bool value)
        {
            var c = new Tick { Text = text, AutoSize = true, Checked = value, Margin = new Padding(0, 3, 0, 3) };
            c.CheckedChanged += delegate { SettingChanged(); };
            return c;
        }

        static Label Note(string text)
        {
            return new Label { Text = text, AutoSize = false, Height = 58, ForeColor = Muted, Dock = DockStyle.Bottom, Font = new Font("Segoe UI", 8.25F) };
        }

        static Label Key(string text)
        {
            return new Label { Text = text, AutoSize = true, Font = new Font("Consolas", 9.5F), BackColor = Field,
                ForeColor = Accent, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(0, 3, 0, 3) };
        }

        static FlatBtn Flat(string text, Color back, Color fore, EventHandler onClick, string icon = null)
        {
            var b = new FlatBtn { Text = text, Icon = icon, AutoSize = true, BackColor = back, ForeColor = fore,
                Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 0, 6, 0), Cursor = Cursors.Hand };
            if (onClick != null) b.Click += onClick;
            return b;
        }

        // A small button that is a picture alone, for the client rows.
        static FlatBtn RowIcon(string icon, string tip)
        {
            var b = new FlatBtn { Text = "", Icon = icon, AutoSize = false, Size = new Size(Pal.S(30), Pal.S(28)), BackColor = Pal.Field, ForeColor = Pal.Fg,
                Margin = new Padding(0, Pal.S(3), Pal.S(4), Pal.S(3)), Cursor = Cursors.Hand };
            Pal.Tip(b, tip);
            return b;
        }

        static Label MakeLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(3, 6, 6, 3) };
        }

        static Button MakeButton(string text, EventHandler onClick)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = new Padding(4, 0, 4, 0) };
            if (onClick != null) b.Click += onClick;
            return b;
        }

        void SetStatus(string text)
        {
            statusLabel.Text = text;
            string t = text.ToLowerInvariant();
            statusDot.ForeColor = (t.Contains("blurry") || t.Contains("blocking") || t.Contains("not registered") || t.Contains("no wow clients")) ? Danger
                               : (t.StartsWith("tiled") || t.StartsWith("raid mode")) ? Good : Muted;
        }

        void RebuildClientList()
        {
            clientTable.SuspendLayout();
            var old = new List<Control>();
            foreach (Control c in clientTable.Controls) old.Add(c);
            clientTable.Controls.Clear();
            foreach (Control c in old) c.Dispose();
            clientTable.RowStyles.Clear();

            int bad = 0;
            foreach (WowWindow kw in known.Values) if (kw.NeedsFix) bad++;
            int ignoredCount = 0;
            foreach (WowWindow kw in known.Values) if (kw.Ignored) ignoredCount++;
            clientHeader.Text = known.Count == 0 ? "Clients"
                : string.Format("Clients  \u00B7  {0} running{1}{2}", known.Count,
                    ignoredCount > 0 ? "  \u00B7  " + ignoredCount + " not tiled" : "",
                    bad > 0 ? "  \u00B7  " + bad + " need display-mode fix" : "");
            clientHeader.ForeColor = bad > 0 ? Danger : Fg;
            if (minAllButton != null)
            {
                minAllButton.Enabled = known.Count > 0; closeAllButton.Enabled = known.Count > 0;
                bool everyDown = known.Count > 0;
                foreach (WowWindow kw in known.Values) if (!Native.IsIconic(kw.Hwnd)) everyDown = false;
                minAllButton.Text = everyDown ? "Bring all back" : "Minimize all";
                minAllButton.Icon = everyDown ? "restore" : "minimize";
            }

            if (known.Count == 0)
            {
                var none = new Label { Text = "No WoW clients found.\n\nLog in on one or more clients and they will appear here. Clients must be in Windowed mode.",
                    AutoSize = false, Dock = DockStyle.Fill, Height = S(90), ForeColor = Muted, TextAlign = ContentAlignment.MiddleCenter };
                clientTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                clientTable.Controls.Add(none, 0, 0); clientTable.SetColumnSpan(none, 5);
                clientTable.ResumeLayout(true);
                UpdatePreview();        // (with nothing running the preview still shows the monitor and where the slots will be)
                return;
            }

            clientTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            clientTable.Controls.Add(Hdr("SLOT"), 0, 0);
            clientTable.Controls.Add(Hdr("LABEL"), 1, 0);
            clientTable.Controls.Add(Hdr("STATUS"), 2, 0);
            clientTable.Controls.Add(Hdr(""), 3, 0);
            clientTable.Controls.Add(Hdr("TILE"), 4, 0);

            var rows = new List<WowWindow>();
            foreach (IntPtr h in order) rows.Add(known[h]);
            foreach (WowWindow kw in known.Values) if (kw.Ignored) rows.Add(kw);

            for (int i = 0; i < rows.Count; i++)
            {
                WowWindow w = rows[i];
                bool isMain = !w.Ignored && order.IndexOf(w.Hwnd) >= 0 && order.IndexOf(w.Hwnd) < MainCount;
                int slotNo = order.IndexOf(w.Hwnd) + 1;
                int r = i + 1;
                clientTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

                var slot = new Label { Text = w.Ignored ? "\u2014" : isMain ? "MAIN" : slotNo.ToString(), AutoSize = false, Width = S(52), Height = S(26),
                    TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, S(4), S(8), S(4)),
                    BackColor = isMain ? Accent : w.Ignored ? Card : Field,
                    ForeColor = isMain ? Header : w.Ignored ? Muted : Fg,
                    Font = new Font("Segoe UI Semibold", isMain ? 8.5F : 9.5F) };
                clientTable.Controls.Add(slot, 0, r);

                var box = new TextBox { Dock = DockStyle.Fill, Text = w.Label, Tag = w, Margin = new Padding(0, S(5), S(8), S(5)), BorderStyle = BorderStyle.FixedSingle,
                    BackColor = Field, ForeColor = w.Ignored ? Muted : Fg };
                box.TextChanged += delegate(object sndr, EventArgs e) { ((WowWindow)((TextBox)sndr).Tag).Label = ((TextBox)sndr).Text; SaveLabels(); };
                clientTable.Controls.Add(box, 1, r);

                string st; Color sc;
                if (w.Fullscreen) { st = "Fullscreen (exclusive)"; sc = Danger; }
                else if (w.Maximized == 1) { st = "Windowed (Fullscreen)"; sc = Danger; }
                else if (w.Maximized == 0) { st = "Windowed  \u2713"; sc = Good; }
                else { st = "PID " + w.Pid; sc = Muted; }
                if (w.Ignored) { st = "not tiled"; sc = Muted; }
                bool isDown = Native.IsIconic(w.Hwnd);
                if (isDown && !w.Ignored) { st = "minimized"; sc = Muted; }
                var status = new Label { Text = st, AutoSize = false, Width = S(116), Height = S(26), TextAlign = ContentAlignment.MiddleLeft, ForeColor = sc, Margin = new Padding(0, S(4), S(4), S(4)) };
                Pal.Tip(status, "PID " + w.Pid + (w.ExeDir.Length > 0 ? "\n" + w.ExeDir : ""));
                clientTable.Controls.Add(status, 2, r);

                // this client's buttons: always a main, make it the main, minimize / bring back, close
                var acts = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0) };
                bool pinned = IsAlwaysMain(w);
                var pin = RowIcon(pinned ? "pin_on" : "pin", pinned
                    ? "Always a main: this client is put in a main slot whenever WowTiler finds your clients. Click to stop."
                    : "Make this client always a main: it is put in a main slot whenever WowTiler finds your clients.\n(Clients are told apart by the order they were started in, like their labels.)");
                pin.Tag = w.Hwnd;
                pin.Click += delegate(object sndr, EventArgs e) { IntPtr h = (IntPtr)((Button)sndr).Tag; SetAlwaysMain(h, !(known.ContainsKey(h) && IsAlwaysMain(known[h]))); };
                acts.Controls.Add(pin);

                var btn = Flat(isMain ? "Main" : "Make main", isMain ? Card : Field, isMain ? Accent : Fg, null, isMain ? "star_on" : "star");
                btn.Tag = w.Hwnd; btn.Enabled = !isMain; btn.Margin = new Padding(0, S(3), S(4), S(3)); btn.AutoSize = false; btn.Size = new Size(S(104), S(28));
                if (isMain) { btn.OffInk = Accent; btn.OffStrength = 1f; }      // (the main's own button cannot be pressed; it still wears the main colour)
                btn.Click += delegate(object sndr, EventArgs e) { MakeMain((IntPtr)((Button)sndr).Tag); };
                acts.Controls.Add(btn);

                var min = RowIcon(isDown ? "restore" : "minimize", isDown ? "Bring this client back" : "Minimize this client (it keeps its slot)");
                min.Tag = w.Hwnd;
                min.Click += delegate(object sndr, EventArgs e) { IntPtr h = (IntPtr)((Button)sndr).Tag; ParkClient(h, !Native.IsIconic(h)); };
                acts.Controls.Add(min);

                var shut = RowIcon("shut", "Close this client (the game exits)");
                shut.Tag = w.Hwnd;
                shut.Click += delegate(object sndr, EventArgs e) { CloseClient((IntPtr)((Button)sndr).Tag); };
                acts.Controls.Add(shut);
                clientTable.Controls.Add(acts, 3, r);

                var tile = new Tick { Checked = !w.Ignored, Tag = w.Hwnd, AutoSize = true, Margin = new Padding(S(14), S(8), 0, 0) };
                Pal.Tip(tile, "Untick to leave this client where it is (it won't be moved or resized).");
                tile.CheckedChanged += delegate(object sndr, EventArgs e) { var c = (CheckBox)sndr; SetIgnored((IntPtr)c.Tag, !c.Checked); };
                clientTable.Controls.Add(tile, 4, r);
            }
            clientTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            clientTable.ResumeLayout(true);
            UpdatePreview();
        }

        static Label Hdr(string text)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = Muted, Font = new Font("Segoe UI", 7.5F, FontStyle.Bold), Margin = new Padding(0, 4, 0, 2) };
        }

        void SaveLabels()
        {
            if (loading) return;
            foreach (WowWindow w in known.Values)
            {
                while (cfg.Labels.Count <= w.LoginIndex) cfg.Labels.Add("");
                cfg.Labels[w.LoginIndex] = w.Label.Replace("|", "/");
            }
            cfg.Save();
        }

        // ---------------- settings ----------------

        void SettingChanged()
        {
            if (loading) return;
            cfg.MainSide = SideKeys[Math.Max(0, sideBox.SelectedIndex)];
            cfg.AltPref = AltPrefKeys[Math.Max(0, altPrefBox.SelectedIndex)];
            cfg.MainsArrange = ArrangeKeys[Math.Max(0, arrangeBox.SelectedIndex)];
            cfg.Aspect = AspectKeys[Math.Max(0, aspectBox.SelectedIndex)];
            cfg.Monitor = Math.Max(0, monitorBox.SelectedIndex);
            cfg.Gap = (int)gapBox.Value;
            cfg.Mains = (int)mainsBox.Value;
            arrangeBox.Enabled = cfg.Layout != "custom" && cfg.Mains > 1;      // one main has nothing to arrange
            cfg.AutoApply = autoBox.Checked;
            cfg.Borderless = borderBox.Checked;
            cfg.FocusOnSwap = focusBox.Checked;
            cfg.AlwaysOnTop = topBox.Checked;
            cfg.CoverTaskbar = taskbarBox.Checked;
            cfg.ResizeMethod = Math.Max(0, methodBox.SelectedIndex);
            cfg.RaidMinimizeAlts = raidMinBox.Checked;
            cfg.StartMinimized = startMinBox.Checked;
            cfg.SwapOnFocus = swapFocusBox.Checked;
            cfg.ConfirmClose = confirmCloseBox.Checked;
            cfg.SwapModifier = SwapModKeys[Math.Max(0, swapModBox.SelectedIndex)];
            cfg.CheckUpdates = updateCheckBox.Checked;
            cfg.AltMonitor = altMonitorBox.SelectedIndex - 1;
            cfg.ReserveTop = (int)reserveTop.Value; cfg.ReserveBottom = (int)reserveBottom.Value;
            cfg.ReserveLeft = (int)reserveLeft.Value; cfg.ReserveRight = (int)reserveRight.Value;
            if (startupBox.Checked != Startup.IsEnabled)
            {
                bool ok = startupBox.Checked ? Startup.Enable() : Startup.Disable();
                if (!ok) { SetStatus("Could not change the Windows startup shortcut."); startupBox.Checked = Startup.IsEnabled; }
                else SetStatus(startupBox.Checked ? "Will start with Windows (shortcut in your Startup folder)." : "Removed from Windows startup.");
            }
            TopMost = cfg.AlwaysOnTop;
            cfg.Save();
            if (preview != null && preview.EditMode && cfg.Layout != "custom") ToggleEdit();   // switched away from custom: leave the editor
            if (cfg.AutoApply && !raidMode) ApplyLayout(false);
            UpdatePreview();
        }

        Rectangle MonitorArea(int index)
        {
            Screen s = monitors[Math.Max(0, Math.Min(index, monitors.Length - 1))];
            Rectangle r = cfg.CoverTaskbar ? s.Bounds : s.WorkingArea;
            r = new Rectangle(r.X + cfg.ReserveLeft, r.Y + cfg.ReserveTop,
                              Math.Max(200, r.Width - cfg.ReserveLeft - cfg.ReserveRight),
                              Math.Max(200, r.Height - cfg.ReserveTop - cfg.ReserveBottom));
            return r;
        }

        Rectangle Area() { return MonitorArea(cfg.Monitor); }

        Rectangle CanvasRect()
        {
            return AltsOnOtherMonitor ? Rectangle.Union(Area(), MonitorArea(cfg.AltMonitor)) : Area();
        }

        List<Rectangle> InvolvedMonitors()
        {
            var l = new List<Rectangle>(); l.Add(Area());
            if (AltsOnOtherMonitor) l.Add(MonitorArea(cfg.AltMonitor));
            return l;
        }

        // Every slot of the current layout (including empty ones) for n clients.
        List<Rectangle> CurrentSlots(int n)
        {
            double aspect = ParseAspect(cfg.Aspect);
            if (cfg.Layout == "custom")
            {
                Rectangle c = CanvasRect();
                var l = new List<Rectangle>();
                foreach (RectangleF f in cfg.CustomSlots)
                    l.Add(new Rectangle(c.X + (int)Math.Round(f.X * c.Width), c.Y + (int)Math.Round(f.Y * c.Height),
                                        Math.Max(100, (int)Math.Round(f.Width * c.Width)), Math.Max(60, (int)Math.Round(f.Height * c.Height))));
                autoChoice = "custom layout";
                return l;
            }
            if (n <= 0) return new List<Rectangle>();
            if (AltsOnOtherMonitor)
            {
                // Mains get their whole monitor; alts share a grid on the other one.
                int g = cfg.Gap, m = Math.Max(1, Math.Min(cfg.Mains, n));
                Rectangle mainArea = Area(), altArea = MonitorArea(cfg.AltMonitor);
                mainArea = new Rectangle(mainArea.X + g, mainArea.Y + g, mainArea.Width - 2 * g, mainArea.Height - 2 * g);
                altArea = new Rectangle(altArea.X + g, altArea.Y + g, altArea.Width - 2 * g, altArea.Height - 2 * g);
                var l = MainCells(mainArea, m, aspect, g, cfg.MainsArrange);
                l.AddRange(aspect > 0 ? PackCells(altArea, n - m, aspect, g, 0, 0) : PackFree(altArea, n - m, g));
                autoChoice = "alts on monitor " + (cfg.AltMonitor + 1);
                return l;
            }
            string choice;
            List<Rectangle> slots = AutoLayout(n, Area(), cfg.Mains, aspect, cfg.Gap, cfg.MainSide, cfg.AltPref, cfg.MainsArrange, out choice);
            autoChoice = choice;
            return slots;
        }

        bool AltsOnOtherMonitor
        {
            get { return cfg.AltMonitor >= 0 && cfg.AltMonitor != cfg.Monitor && cfg.AltMonitor < monitors.Length; }
        }

        // ---------------- layout math ----------------

        // "16:9" -> 1.777..., "free" -> 0 (no constraint)
        static double ParseAspect(string text)
        {
            if (text == null) return 0;
            int colon = text.IndexOf(':');
            double a, b;
            if (colon > 0
                && double.TryParse(text.Substring(0, colon), NumberStyles.Float, CultureInfo.InvariantCulture, out a)
                && double.TryParse(text.Substring(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out b)
                && a > 0 && b > 0)
                return a / b;
            return 0;
        }

        // Largest window inside `cell` whose *client area* has the given aspect,
        // given the window's frame overhead. Centered in the cell.
        static Rectangle FitAspect(Rectangle cell, double aspect, int frameW, int frameH)
        {
            if (aspect <= 0) return cell;
            int availW = cell.Width - frameW, availH = cell.Height - frameH;
            if (availW <= 0 || availH <= 0) return cell;
            int cw = availW;
            int ch = (int)Math.Round(cw / aspect);
            if (ch > availH) { ch = availH; cw = (int)Math.Round(ch * aspect); }
            int w = cw + frameW, h = ch + frameH;
            return new Rectangle(cell.X + (cell.Width - w) / 2, cell.Y + (cell.Height - h) / 2, w, h);
        }

        // Fit a rectangle of the given aspect inside `cell`, centered. aspect <= 0 = fill.
        static Rectangle FitCell(Rectangle cell, double aspect)
        {
            if (aspect <= 0 || cell.Width <= 0 || cell.Height <= 0) return cell;
            int w = cell.Width, h = (int)Math.Round(w / aspect);
            if (h > cell.Height) { h = cell.Height; w = (int)Math.Round(h * aspect); }
            return new Rectangle(cell.X + (cell.Width - w) / 2, cell.Y + (cell.Height - h) / 2, w, h);
        }

        // Best width for k equal aspect-ratio cells packed in a regionW x regionH box,
        // trying every column count. widthLimited says whether the region's width
        // (rather than its height) is what stops the cells from being bigger.
        static double BestCellWidth(int regionW, int regionH, int k, double aspect, int gap, out int bestCols, out bool widthLimited)
        {
            bestCols = 1; widthLimited = true;
            double best = -1;
            if (k <= 0 || regionW <= 0 || regionH <= 0) return 0;
            for (int c = 1; c <= k; c++)
            {
                int r = (int)Math.Ceiling(k / (double)c);
                double byWidth = (regionW - gap * (c - 1)) / (double)c;
                double byHeight = (regionH - gap * (r - 1)) / (double)r * aspect;
                double w = Math.Min(byWidth, byHeight);
                if (w > best) { best = w; bestCols = c; widthLimited = byWidth <= byHeight; }
            }
            return Math.Max(0, best);
        }

        // Pack k aspect-ratio cells into `region` as a grid. anchorX/anchorY: -1 = start, 0 = center, 1 = end.
        static List<Rectangle> PackCells(Rectangle region, int k, double aspect, int gap, int anchorX, int anchorY)
        {
            return PackCells(region, k, aspect, gap, anchorX, anchorY, 0);
        }

        // forceCols > 0: that many columns (at most k), whatever fits best otherwise.
        static List<Rectangle> PackCells(Rectangle region, int k, double aspect, int gap, int anchorX, int anchorY, int forceCols)
        {
            var rects = new List<Rectangle>();
            if (k <= 0 || region.Width <= 0 || region.Height <= 0) return rects;
            int cols, rows, cw, ch;
            if (aspect <= 0)
            {
                cols = forceCols > 0 ? Math.Min(forceCols, k) : (int)Math.Ceiling(Math.Sqrt(k));
                rows = (int)Math.Ceiling(k / (double)cols);
                cw = (region.Width - gap * (cols - 1)) / cols;
                ch = (region.Height - gap * (rows - 1)) / rows;
            }
            else if (forceCols > 0)
            {
                cols = Math.Min(forceCols, k);
                rows = (int)Math.Ceiling(k / (double)cols);
                double w = Math.Max(0, Math.Min((region.Width - gap * (cols - 1)) / (double)cols,
                                                (region.Height - gap * (rows - 1)) / (double)rows * aspect));
                cw = (int)w; ch = (int)(w / aspect);
            }
            else
            {
                bool wl;
                double w = BestCellWidth(region.Width, region.Height, k, aspect, gap, out cols, out wl);
                rows = (int)Math.Ceiling(k / (double)cols);
                cw = (int)w; ch = (int)(w / aspect);
            }
            int totalW = cols * cw + gap * (cols - 1), totalH = rows * ch + gap * (rows - 1);
            int ox = region.X + (anchorX < 0 ? 0 : anchorX > 0 ? region.Width - totalW : (region.Width - totalW) / 2);
            int oy = region.Y + (anchorY < 0 ? 0 : anchorY > 0 ? region.Height - totalH : (region.Height - totalH) / 2);
            for (int i = 0; i < k; i++)
                rects.Add(new Rectangle(ox + (i % cols) * (cw + gap), oy + (i / cols) * (ch + gap), cw, ch));
            return rects;
        }

        // How many columns `m` mains with nothing else on the screen get. "row": all next to
        // each other; "column": all on top of each other; "auto": whichever gives the biggest
        // windows - and when two counts give the same size (two 16:9 windows on a 16:9 screen
        // are as big stacked as side by side) the one with MORE columns, so they sit next to
        // each other. (BestCellWidth keeps the fewest columns on a tie; it is the alts' grid.)
        static int MainColumns(int regionW, int regionH, int m, double aspect, int gap, string arrange)
        {
            if (m <= 1) return 1;
            if (arrange == "row") return m;
            if (arrange == "column") return 1;
            int best = 1; double bestW = -1;
            for (int c = 1; c <= m; c++)
            {
                int r = (m + c - 1) / c;
                double w = Math.Min((regionW - gap * (c - 1)) / (double)c, (regionH - gap * (r - 1)) / (double)r * aspect);
                if (w > bestW + 0.5 || Math.Abs(w - bestW) <= 0.5) { if (w > bestW) bestW = w; best = c; }
            }
            return best;
        }

        // The mains alone in `region` (no alts there), arranged as asked.
        static List<Rectangle> MainCells(Rectangle region, int m, double aspect, int gap, string arrange)
        {
            if (aspect > 0)
                return PackCells(region, m, aspect, gap, 0, 0, MainColumns(region.Width, region.Height, m, aspect, gap, arrange));
            return PackFree(region, m, gap, arrange == "row" ? m : arrange == "column" ? 1 : 0);
        }

        // May `m` mains be laid out in `cm` columns under this arrangement? (rows = ceil(m / cm))
        static bool MainColsAllowed(int cm, int m, string arrange)
        {
            if (m <= 1 || arrange == "auto" || arrange == null) return true;
            return arrange == "row" ? cm >= m : cm == 1;
        }

        // Lay out `m` mains and `k` alts, all at `aspect`. Candidates:
        //   (a) two bands: mains on top (or left), alts flush against them in the rest;
        //   (b) a mains grid with empty cells, alts packed into the hole.
        // Every mains grid x alts grid at every main size is tried; the arrangement leaving
        // the least empty screen wins. Alts are never larger than mains and never smaller than
        // `minRatio` of a main's width; `lambda` adds a cost for alts under half a main, which
        // is how "balanced" trades a little empty space for bigger alts.
        static List<Rectangle> SolveBands(Rectangle area, int m, int k, double aspect, int gap, bool top, double minRatio, double lambda, string arrange)
        {
            int W = area.Width, H = area.Height;
            double minAltAbs = Math.Min(W, H * 16.0 / 9.0) / 8.0;   // relative to a 16:9 "view", so ultrawides don't inflate it
            double bestWaste = double.MaxValue;
            int bestRows = int.MaxValue;
            List<Rectangle> best = null;
            const int steps = 160;

            // (a) bands
            for (int cm = 1; cm <= m; cm++)
            {
                if (!MainColsAllowed(cm, m, arrange)) continue;
                int rm = (m + cm - 1) / cm;
                double mwMax = Math.Min((W - gap * (cm - 1)) / (double)cm, (H - gap * (rm - 1)) / (double)rm * aspect);
                if (mwMax <= 0) continue;
                for (int t = steps; t >= steps / 4; t--)
                {
                    double mw = mwMax * t / steps, mh = mw / aspect;
                    double bandMain = top ? rm * mh + gap * (rm - 1) : cm * mw + gap * (cm - 1);
                    double restSpan = (top ? H : W) - bandMain - gap;
                    if (restSpan <= 0) continue;
                    for (int ca = 1; ca <= k; ca++)
                    {
                        int ra = (k + ca - 1) / ca;
                        double aw;
                        if (top) aw = Math.Min((W - gap * (ca - 1)) / (double)ca, (restSpan - gap * (ra - 1)) / ra * aspect);
                        else     aw = Math.Min((restSpan - gap * (ca - 1)) / (double)ca, (H - gap * (ra - 1)) / ra * aspect);
                        if (aw <= 0 || aw > mw + 0.5 || aw < minRatio * mw - 0.5 || aw < minAltAbs) continue;
                        double waste = (double)W * H - m * mw * mh - k * aw * (aw / aspect);
                        waste += ProportionCost(aw / mw, m, (double)W * H, lambda);
                        if (waste < bestWaste - 0.5 || (Math.Abs(waste - bestWaste) <= 0.5 && ra < bestRows))
                        {
                            bestWaste = waste; bestRows = ra;
                            best = BandRects(area, m, k, cm, ca, (int)mw, (int)(mw / aspect), (int)aw, (int)(aw / aspect), gap, top);
                        }
                    }
                }
            }

            // (b) grid with a hole for the alts
            for (int cm = 1; cm <= m + 1; cm++)
            {
                if (!MainColsAllowed(cm, m, arrange)) continue;
                int rm = (m + cm - 1) / cm;
                int holes = cm * rm - m;
                if (holes <= 0) continue;
                double mw = Math.Min((W - gap * (cm - 1)) / (double)cm, (H - gap * (rm - 1)) / (double)rm * aspect), mh = mw / aspect;
                double holeW = holes * mw + gap * (holes - 1), holeH = mh;
                for (int ca = 1; ca <= k; ca++)
                {
                    int ra = (k + ca - 1) / ca;
                    double aw = Math.Min((holeW - gap * (ca - 1)) / ca, (holeH - gap * (ra - 1)) / ra * aspect);
                    if (aw <= 0 || aw > mw + 0.5 || aw < minRatio * mw - 0.5 || aw < minAltAbs) continue;
                    double waste = (double)W * H - m * mw * mh - k * aw * (aw / aspect);
                    waste += ProportionCost(aw / mw, m, (double)W * H, lambda);
                    if (waste < bestWaste - 0.5 || (Math.Abs(waste - bestWaste) <= 0.5 && ra < bestRows))
                    {
                        bestWaste = waste; bestRows = ra;
                        int MW = (int)mw, MH = (int)mh, AW = (int)aw, AH = (int)(aw / aspect);
                        int gridW = cm * MW + gap * (cm - 1), gridH = rm * MH + gap * (rm - 1);
                        int gx = area.X + (W - gridW) / 2, gy = area.Y + (H - gridH) / 2;
                        var r = new List<Rectangle>();
                        for (int i = 0; i < m; i++) r.Add(new Rectangle(gx + (i % cm) * (MW + gap), gy + (i / cm) * (MH + gap), MW, MH));
                        int hx = gx + (cm - holes) * (MW + gap), hy = gy + (rm - 1) * (MH + gap);
                        int altsW = ca * AW + gap * (ca - 1), altsH = ra * AH + gap * (ra - 1);
                        int ax = hx + ((int)holeW - altsW) / 2, ay = hy;
                        for (int i = 0; i < k; i++) r.Add(new Rectangle(ax + (i % ca) * (AW + gap), ay + (i / ca) * (AH + gap), AW, AH));
                        best = r;
                    }
                }
            }

            // (an arrangement asked for that leaves the alts no room on this side: nothing - the
            // caller tries the other side, and the solver's own choice when no side has room)
            if (best == null && arrange != "auto" && arrange != null) return null;
            if (best == null) best = PackCells(area, m + k, aspect, gap, 0, 0);
            return best;
        }

        static List<Rectangle> BandRects(Rectangle area, int m, int k, int cm, int ca, int MW, int MH, int AW, int AH, int gap, bool top)
        {
            int W = area.Width, H = area.Height;
            int rm = (m + cm - 1) / cm, ra = (k + ca - 1) / ca;
            int mainsW = cm * MW + gap * (cm - 1), mainsH = rm * MH + gap * (rm - 1);
            int altsW = ca * AW + gap * (ca - 1), altsH = ra * AH + gap * (ra - 1);
            int mx, my, ax, ay;
            if (top) { mx = area.X + (W - mainsW) / 2; my = area.Y; ax = area.X + (W - altsW) / 2; ay = area.Y + mainsH + gap; }
            else     { mx = area.X; my = area.Y + (H - mainsH) / 2; ax = area.X + mainsW + gap; ay = area.Y + (H - altsH) / 2; }
            var rects = new List<Rectangle>();
            for (int i = 0; i < m; i++) rects.Add(new Rectangle(mx + (i % cm) * (MW + gap), my + (i / cm) * (MH + gap), MW, MH));
            for (int i = 0; i < k; i++) rects.Add(new Rectangle(ax + (i % ca) * (AW + gap), ay + (i / ca) * (AH + gap), AW, AH));
            return rects;
        }

        // The classic L: one big tile in the top-left corner, small tiles of the same aspect
        // down the right side and along the bottom. With nn tiles per side the main spans
        // nn-1 of them. Returns the main plus every small slot (2nn-1 of them) in fill order:
        // down the side column, then along the bottom row starting beside the column.
        static List<Rectangle> LShape(Rectangle area, int k, double aspect, int gap)
        {
            var rects = new List<Rectangle>();
            int nn = Math.Max(3, (k + 2) / 2);
            int tileH = (area.Height - gap * (nn - 1)) / nn;
            int tileW = (int)Math.Round(tileH * aspect);
            if (nn * tileW + gap * (nn - 1) > area.Width)
            {
                tileW = (area.Width - gap * (nn - 1)) / nn;
                tileH = (int)Math.Round(tileW / aspect);
            }
            if (tileW <= 0 || tileH <= 0) return rects;
            int mainW = (nn - 1) * tileW + gap * (nn - 2), mainH = (nn - 1) * tileH + gap * (nn - 2);
            int blockW = nn * tileW + gap * (nn - 1);
            int mainX = area.X + Math.Max(0, (area.Width - blockW) / 2);      // wider-than-needed screens: center the block
            int colX = mainX + mainW + gap;
            rects.Add(new Rectangle(mainX, area.Y, mainW, mainH));
            for (int i = 0; i < nn; i++) rects.Add(new Rectangle(colX, area.Y + i * (tileH + gap), tileW, tileH));
            for (int i = nn - 2; i >= 0; i--) rects.Add(new Rectangle(mainX + i * (tileW + gap), area.Y + mainH + gap, tileW, tileH));
            return rects;
        }

        // Aspect-free grid: fill `region` completely with k cells, choosing the column count
        // that keeps the cells closest to 16:9.
        static List<Rectangle> PackFree(Rectangle region, int k, int gap)
        {
            return PackFree(region, k, gap, 0);
        }

        // forceCols > 0: that many columns (at most k).
        static List<Rectangle> PackFree(Rectangle region, int k, int gap, int forceCols)
        {
            var rects = new List<Rectangle>();
            if (k <= 0 || region.Width <= 0 || region.Height <= 0) return rects;
            int cols = 1; double bestDiff = double.MaxValue;
            for (int c = 1; c <= k; c++)
            {
                if (forceCols > 0 && c != Math.Min(forceCols, k)) continue;
                int r = (k + c - 1) / c;
                double cw = (region.Width - gap * (c - 1)) / (double)c, ch = (region.Height - gap * (r - 1)) / (double)r;
                if (cw <= 0 || ch <= 0) continue;
                double diff = Math.Abs(Math.Log((cw / ch) / (16.0 / 9.0))) + (c * r - k) * 0.5;   // empty cells cost too
                if (diff < bestDiff) { bestDiff = diff; cols = c; }
            }
            int rows = (k + cols - 1) / cols;
            int w = (region.Width - gap * (cols - 1)) / cols, h = (region.Height - gap * (rows - 1)) / rows;
            for (int i = 0; i < k; i++) rects.Add(new Rectangle(region.X + (i % cols) * (w + gap), region.Y + (i / cols) * (h + gap), w, h));
            return rects;
        }

        static void MirrorX(List<Rectangle> r, Rectangle area)
        {
            for (int i = 0; i < r.Count; i++) r[i] = new Rectangle(area.Left + area.Right - r[i].Right, r[i].Y, r[i].Width, r[i].Height);
        }

        static void MirrorY(List<Rectangle> r, Rectangle area)
        {
            for (int i = 0; i < r.Count; i++) r[i] = new Rectangle(r[i].X, area.Top + area.Bottom - r[i].Bottom, r[i].Width, r[i].Height);
        }

        // Empty screen left by the first n rects, plus the same preferences the band solver uses,
        // so L-shape and band candidates can be compared on one scale. Lower is better.
        static double LayoutScore(List<Rectangle> r, int m, int n, Rectangle area, double minRatio, double lambda)
        {
            double total = (double)area.Width * area.Height, used = 0;
            for (int i = 0; i < n; i++) used += (double)r[i].Width * r[i].Height;
            double score = total - used;
            if (n > m)
            {
                double ratio = r[m].Width / (double)Math.Max(1, r[0].Width);
                if (ratio < minRatio - 0.01) return double.MaxValue;          // alts smaller than the preference allows
                score += ProportionCost(ratio, m, total, lambda);
            }
            return score;
        }

        // What an arrangement's main:alt proportions cost, in screen area, on top of its empty
        // space. `ratio` is alt width / main width.
        static double ProportionCost(double ratio, int m, double total, double lambda)
        {
            double cost = lambda * total * Math.Max(0, 0.5 - ratio);           // "balanced": alts under half a main cost a little
            if (m == 1) cost += 0.6 * total * Math.Max(0, ratio - 0.5);       // a single main must clearly be the biggest window
            else if (ratio >= 0.9) cost += 0.08 * total;                      // several mains: an even grid is fine, just not preferred
            return cost;
        }

        // Only mains on the screen: what the status line calls it. cols 0 = not worked out.
        static string MainsOnlyName(int m, string arrange, int cols)
        {
            if (m <= 1) return "single window";
            if (cols >= m || arrange == "row") return "mains side by side";
            if (cols == 1 || arrange == "column") return "mains on top of each other";
            return "grid";
        }

        static string DescribeLayout(bool lshape, string side, int m)
        {
            string mainWord = m > 1 ? "mains" : "main";
            if (lshape) return "L-shape, main " + (side == "right" ? "top-right" : side == "bottom" ? "bottom-left" : "top-left");
            switch (side)
            {
                case "right": return mainWord + " right, alts left";
                case "top": return mainWord + " top, alts below";
                case "bottom": return mainWord + " bottom, alts above";
                default: return mainWord + " left, alts right";
            }
        }

        // THE layout engine. Places n windows (the first `mains` are the big ones) in `area`,
        // every one at `aspect`, with the least empty screen it can find.
        //   side:    where the main(s) go - "left", "right", "top", "bottom", or "auto" to let
        //            the solver decide. Right/bottom are the left/top solutions mirrored.
        //   altPref: "balanced" (bigger alts unless that costs much space), "small" (pure least
        //            empty space; alts may be as small as a fifth of a main), "large" (alts at
        //            least half a main).
        // May return more than n rects: the extras are free slots the next client would take.
        //   arrange: how several mains sit - "auto", "row" (side by side) or "column" (on top of
        //            each other). See MainColumns.
        internal static List<Rectangle> AutoLayout(int n, Rectangle area, int mains, double aspect, int gap, string side, string altPref, out string chosen)
        {
            return AutoLayout(n, area, mains, aspect, gap, side, altPref, "auto", out chosen);
        }

        internal static List<Rectangle> AutoLayout(int n, Rectangle area, int mains, double aspect, int gap, string side, string altPref, string arrange, out string chosen)
        {
            chosen = "";
            if (n <= 0) return new List<Rectangle>();
            area = new Rectangle(area.X + gap, area.Y + gap, area.Width - 2 * gap, area.Height - 2 * gap);
            int m = Math.Max(1, Math.Min(mains, n)), k = n - m;
            double minRatio = altPref == "large" ? 0.5 : 0.2;
            double lambda = altPref == "balanced" ? 0.6 : 0.0;

            if (aspect <= 0)
            {
                // Free aspect: nothing to solve - split the screen and fill both parts.
                if (k == 0) { chosen = MainsOnlyName(m, arrange, 0); return MainCells(area, m, aspect, gap, arrange); }
                double frac = altPref == "small" ? 0.78 : altPref == "large" ? 0.5 : 0.66;
                string fs = side == "auto" ? (area.Width >= area.Height ? "left" : "top") : side;
                Rectangle big, small;
                if (fs == "top" || fs == "bottom")
                {
                    int bh = (int)(area.Height * frac);
                    big = new Rectangle(area.X, area.Y, area.Width, bh - gap / 2);
                    small = new Rectangle(area.X, area.Y + bh + gap / 2, area.Width, area.Height - bh - gap / 2);
                }
                else
                {
                    int bw = (int)(area.Width * frac);
                    big = new Rectangle(area.X, area.Y, bw - gap / 2, area.Height);
                    small = new Rectangle(area.X + bw + gap / 2, area.Y, area.Width - bw - gap / 2, area.Height);
                }
                List<Rectangle> free = MainCells(big, m, aspect, gap, arrange);
                free.AddRange(PackFree(small, k, gap));
                if (fs == "right") MirrorX(free, area);
                if (fs == "bottom") MirrorY(free, area);
                chosen = DescribeLayout(false, fs, m);
                return free;
            }

            if (k == 0)
            {
                chosen = MainsOnlyName(m, arrange, MainColumns(area.Width, area.Height, m, aspect, gap, arrange));
                return MainCells(area, m, aspect, gap, arrange);
            }

            // Automatic: on a tie, one main sits on the left; several mains sit side by side on top.
            string[] sides = side != "auto" ? new[] { side } : m == 1 ? new[] { "left", "top" } : new[] { "top", "left" };
            List<Rectangle> best = null; double bestScore = double.MaxValue; string bestSide = "left";
            // (the mains as asked first; when that leaves the alts no room anywhere, the solver's own choice)
            for (int attempt = 0; attempt < 2 && best == null; attempt++)
            {
                string arr = attempt == 0 ? arrange : "auto";
                if (attempt == 1 && (arrange == "auto" || arrange == null)) break;
                foreach (string s in sides)
                {
                    bool top = s == "top" || s == "bottom";
                    for (int kind = 0; kind < 2; kind++)
                    {
                        if (kind == 1 && m != 1) continue;                         // the L only makes sense around one main
                        List<Rectangle> r = kind == 0 ? SolveBands(area, m, k, aspect, gap, top, minRatio, lambda, arr)
                                                      : LShape(area, k, aspect, gap);
                        if (r == null || r.Count < n) continue;
                        double score = LayoutScore(r, m, n, area, minRatio, lambda);
                        if (score < bestScore - 1) { bestScore = score; best = r; bestSide = s; chosen = DescribeLayout(kind == 1, s, m); }
                    }
                }
            }
            if (best == null) { chosen = "grid"; return PackCells(area, n, aspect, gap, 0, 0); }
            if (bestSide == "right") MirrorX(best, area);
            if (bestSide == "bottom") MirrorY(best, area);
            return best;
        }

        // ---------------- core actions ----------------

        // Re-scan for WoW windows: keep existing slot order, append newcomers.
        void RefreshClients(bool applyNow)
        {
            List<WowWindow> found = Native.FindWowWindows();
            found.Sort(delegate(WowWindow a, WowWindow b) { return a.Pid.CompareTo(b.Pid); });

            var alive = new HashSet<IntPtr>();
            foreach (WowWindow w in found)
            {
                alive.Add(w.Hwnd);
                if (!known.ContainsKey(w.Hwnd))
                {
                    labelCounter++;
                    w.Label = (labelCounter - 1 < cfg.Labels.Count && cfg.Labels[labelCounter - 1].Trim().Length > 0)
                        ? cfg.Labels[labelCounter - 1] : "Client " + labelCounter;
                    w.LoginIndex = labelCounter - 1;
                    w.ReadConfig();
                    known[w.Hwnd] = w;
                }
            }
            foreach (IntPtr h in new List<IntPtr>(known.Keys))
                if (!alive.Contains(h)) { known.Remove(h); if (preview != null) preview.NoPicture.Remove(h); }

            order.RemoveAll(delegate(IntPtr h) { return !alive.Contains(h); });
            bool grew = false;
            foreach (WowWindow w in found)
                if (!order.Contains(w.Hwnd) && !known[w.Hwnd].Ignored) { order.Add(w.Hwnd); grew = true; }
            // (only when someone new arrived: a main picked by hand since is left alone)
            if (grew) PinMains();
            // a parked client that is up again (brought back from the taskbar) is not parked
            foreach (WowWindow w in known.Values) if (w.Parked && !Native.IsIconic(w.Hwnd)) w.Parked = false;

            RebuildClientList();
            if (applyNow && order.Count > 0) ApplyLayout(false);
            else if (order.Count == 0) SetStatus("No WoW clients found.");
            else SetStatus(order.Count + " client(s) found.");
        }

        void ApplyLayout(bool focus)
        {
            if (order.Count == 0) { SetStatus("Nothing to tile."); return; }
            if (raidMode) LeaveRaidModeState();
            List<Rectangle> rects = CurrentSlots(order.Count);
            string choice = autoChoice;
            if (rects.Count == 0) { SetStatus("The custom layout has no slots yet. Click 'Edit custom layout' and add some."); UpdatePreview(); return; }
            while (rects.Count < order.Count)        // more clients than slots: pile the extras on the last slot
            {
                Rectangle last = rects[rects.Count - 1];
                rects.Add(new Rectangle(last.X + 30, last.Y + 30, last.Width, last.Height));
            }
            // Activate the new main BEFORE resizing it: WoW appears to re-apply its stored
            // resolution on activation, which would undo a resize done just before.
            if (focus && cfg.FocusOnSwap)
            {
                IntPtr f = lastPromoted != IntPtr.Zero && order.Contains(lastPromoted) ? lastPromoted : order[0];
                Native.ForceForeground(f);
                System.Threading.Thread.Sleep(150);
            }
            var placed = new Dictionary<IntPtr, Rectangle>();
            for (int i = 0; i < order.Count; i++)
            {
                WowWindow w = known[order[i]];
                if (!Native.IsWindow(w.Hwnd)) continue;
                if (w.Parked)
                {
                    // minimized from here: it keeps its slot and stays down
                    if (Native.IsIconic(w.Hwnd)) continue;
                    w.Parked = false;
                }
                if (Native.IsIconic(w.Hwnd) || Native.IsZoomed(w.Hwnd)) Native.ShowWindow(w.Hwnd, Native.SW_RESTORE);
                bool frameChanged = w.SetBorderless(cfg.Borderless);
                if (frameChanged) Native.CommitFrame(w.Hwnd);
                Rectangle target = rects[i];
                // A title bar taken off (or put back) changes the size of the picture inside the
                // window while the window's own size may stay just as it was - a client already
                // in its slot, after WowTiler was closed and started again. WoW then goes on
                // drawing at the old picture size, stretched to fit: a little blurry, the aspect a
                // little off. A real change of size makes it look again: one pixel short first.
                if (frameChanged && target.Width > 2 && target.Height > 2)
                {
                    Native.Place(w.Hwnd, new Rectangle(target.X, target.Y, target.Width - 1, target.Height - 1), cfg.ResizeMethod);
                    System.Threading.Thread.Sleep(60);
                }
                Native.Place(w.Hwnd, target, cfg.ResizeMethod);
                placed[w.Hwnd] = target;
            }
            // Second pass: a window that crossed to a monitor with different DPI scaling gets
            // re-adjusted by Windows right after our move and can end up off target. Check
            // where everything actually landed and nudge the stragglers once more.
            System.Threading.Thread.Sleep(150);
            foreach (KeyValuePair<IntPtr, Rectangle> kv in placed)
            {
                Rectangle now;
                if (!Native.IsWindow(kv.Key) || !Native.TryGetWindowRect(kv.Key, out now)) continue;
                if (Math.Abs(now.X - kv.Value.X) > 2 || Math.Abs(now.Y - kv.Value.Y) > 2 ||
                    Math.Abs(now.Width - kv.Value.Width) > 2 || Math.Abs(now.Height - kv.Value.Height) > 2)
                    Native.Place(kv.Key, kv.Value, cfg.ResizeMethod);
            }
            WowWindow main = known[order[0]];
            lastTiled = DateTime.Now;
            Rectangle scr = Area();
            // For the log: what each window was given and what it reports back (its own size and
            // the size of the picture inside it). Written only when it differs from the last time.
            try
            {
                var note = new StringBuilder();
                note.Append("Tiled " + order.Count + " [" + choice + "] area " + scr.Width + "x" + scr.Height + " at " + scr.X + "," + scr.Y);
                foreach (IntPtr h in order)
                {
                    Rectangle want, got; Size inside;
                    if (!placed.TryGetValue(h, out want)) continue;
                    note.Append(" | " + known[h].Label + ": asked " + want.Width + "x" + want.Height + " at " + want.X + "," + want.Y);
                    if (Native.TryGetWindowRect(h, out got)) note.Append(", window " + got.Width + "x" + got.Height + " at " + got.X + "," + got.Y);
                    if (Native.TryGetClientSize(h, out inside)) note.Append(", picture " + inside.Width + "x" + inside.Height);
                }
                string line = note.ToString();
                if (line != lastTileNote) { lastTileNote = line; Log.Write(line); }
            }
            catch (Exception) { }
            string autoNote = choice.Length > 0 ? "  [" + choice + "]" : "";
            int fsCount = 0;
            foreach (IntPtr h in order) if (known[h].NeedsFix) fsCount++;
            if (fsCount > 0)
                SetStatus(fsCount + " client(s) are not in plain Windowed mode (blurry or immovable). Esc > System > Graphics > Display Mode = Windowed, or click 'Fix display mode'.");
            else if (Native.AccessDenied)
                SetStatus("Windows is blocking messages to WoW (WoW runs as administrator). Run WowTiler as administrator too.");
            else
                SetStatus(string.Format("Tiled {0} client(s).  Main: {1} at {2}x{3} ({4}% of screen width){5}",
                    order.Count, main.Label, rects[0].Width, rects[0].Height, (int)Math.Round(100.0 * rects[0].Width / scr.Width), autoNote));
            UpdatePreview();
            RebuildClientList();
        }

        // ---------------- raid mode ----------------
        // Main fills the whole monitor, borderless (looks like Windowed (Fullscreen) but
        // renders at full size). Alts keep their tiles underneath, or are minimized.

        void ToggleRaidMode()
        {
            if (raidMode) { raidMode = false; raidButton.Text = "Raid mode"; ApplyLayout(true); return; }
            if (order.Count == 0) { SetStatus("No clients to put in raid mode."); return; }
            EnterRaidMode();
        }

        void EnterRaidMode()
        {
            WowWindow main = known[order[0]];
            if (!Native.IsWindow(main.Hwnd)) return;
            raidMode = true;
            raidMain = main.Hwnd;
            raidButton.Text = "Leave raid mode";

            Screen scr = monitors[Math.Max(0, Math.Min(cfg.Monitor, monitors.Length - 1))];
            if (cfg.FocusOnSwap) { Native.ForceForeground(main.Hwnd); System.Threading.Thread.Sleep(150); }
            if (main.SetBorderless(true)) Native.CommitFrame(main.Hwnd);
            Native.Place(main.Hwnd, scr.Bounds, cfg.ResizeMethod);
            Native.BringToTop(main.Hwnd);

            for (int i = 1; i < order.Count; i++)
            {
                IntPtr h = order[i];
                if (!Native.IsWindow(h)) continue;
                if (cfg.RaidMinimizeAlts) Native.ShowWindow(h, Native.SW_SHOWMINNOACTIVE);
            }
            SetStatus("Raid mode: " + main.Label + " at " + scr.Bounds.Width + "x" + scr.Bounds.Height + ".  Press the hotkey or the button again to go back to the tiled layout.");
        }

        // Restore the border on the raid main before a normal layout runs.
        void LeaveRaidModeState()
        {
            raidMode = false;
            raidButton.Text = "Raid mode";
            if (pendingUpdate != null && pendingUpdate.Latest > Updater.Current)
            {
                var info = pendingUpdate;
                BeginInvoke((MethodInvoker)delegate { if (!Visible) ShowFromTray(); OfferUpdate(info); });
            }
            if (raidMain != IntPtr.Zero && known.ContainsKey(raidMain) && Native.IsWindow(raidMain))
            {
                WowWindow w = known[raidMain];
                if (!cfg.Borderless && w.SetBorderless(false)) Native.CommitFrame(raidMain);
            }
            for (int i = 0; i < order.Count; i++)
                if (Native.IsWindow(order[i]) && Native.IsIconic(order[i]) && !(known.ContainsKey(order[i]) && known[order[i]].Parked))
                    Native.ShowWindow(order[i], Native.SW_RESTORE);
            raidMain = IntPtr.Zero;
        }

        // WoW's "Windowed (Fullscreen)" renders at a fixed resolution and stretches it to the
        // window, so tool-resized windows come out blurry. Plain "Windowed" renders at the window
        // size. We set it in Config.wtf; the game reads that at startup.
        void FixDisplayMode()
        {
            foreach (WowWindow w in known.Values) w.ReadConfig();
            int bad = 0, fixedCount = 0, unknown = 0;
            foreach (WowWindow w in known.Values)
            {
                if (w.NeedsFix) { bad++; if (w.SetWindowedInConfig()) fixedCount++; }
                else if (w.Maximized == -1) unknown++;
            }
            string msg;
            if (bad == 0 && unknown == 0) msg = "All clients are already in Windowed mode.";
            else
            {
                msg = fixedCount + " of " + bad + " client config(s) switched to Windowed mode.";
                if (fixedCount > 0) msg += "\n\nWoW only reads this at startup: for clients that are open now, set it in-game (Esc > System > Graphics > Display Mode = Windowed, then Okay) or restart them.";
                if (unknown > 0) msg += "\n\n" + unknown + " client(s) could not be checked (config unreadable).";
            }
            MessageBox.Show(this, msg, "Fix display mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RebuildClientList();
        }

        void SetIgnored(IntPtr hwnd, bool ignored)
        {
            if (!known.ContainsKey(hwnd)) return;
            known[hwnd].Ignored = ignored;
            if (ignored) { if (raidMode && raidMain == hwnd) LeaveRaidModeState(); order.Remove(hwnd); }
            else if (!order.Contains(hwnd)) order.Add(hwnd);
            RebuildClientList();
            if (cfg.AutoApply && !raidMode && order.Count > 0) ApplyLayout(false);
        }

        int promoteTick = 0;
        IntPtr lastPromoted = IntPtr.Zero;

        // Promote a client into a main slot. With several mains, it replaces the one that was
        // promoted longest ago, so repeated promotions rotate through the mains.
        void MakeMain(IntPtr hwnd)
        {
            if (known.ContainsKey(hwnd) && known[hwnd].Ignored) SetIgnored(hwnd, false);
            int i = order.IndexOf(hwnd);
            if (i < 0 || i < MainCount) return;
            int target = 0, oldest = int.MaxValue;
            // (a client marked "always a main" keeps its slot while another main slot can be
            // taken; when every main slot is marked, the click still wins)
            for (int pass = 0; pass < 2 && oldest == int.MaxValue; pass++)
                for (int s = 0; s < MainCount && s < order.Count; s++)
                {
                    WowWindow there = known.ContainsKey(order[s]) ? known[order[s]] : null;
                    if (pass == 0 && IsAlwaysMain(there)) continue;
                    int tick = there != null ? there.PromoteTick : 0;
                    if (tick < oldest) { oldest = tick; target = s; }
                }
            IntPtr tmp = order[target]; order[target] = order[i]; order[i] = tmp;
            if (known.ContainsKey(hwnd)) known[hwnd].PromoteTick = ++promoteTick;
            lastPromoted = hwnd;
            ApplyLayout(true);
        }

        void MakeSlotMain(int slot)
        {
            if (slot >= 0 && slot < order.Count) MakeMain(order[slot]);
        }

        void Rotate(int step)
        {
            int n = order.Count;
            if (n < 2) return;
            step = ((step % n) + n) % n;
            var rotated = new List<IntPtr>();
            for (int i = 0; i < n; i++) rotated.Add(order[(i + step) % n]);
            order = rotated;
            ApplyLayout(true);
        }

        void Poll()
        {
            var current = new HashSet<IntPtr>();
            foreach (WowWindow w in Native.FindWowWindows()) current.Add(w.Hwnd);
            if (!current.SetEquals(known.Keys))
            {
                int before = order.Count;
                if (raidMode)
                {
                    bool mainGone = !current.Contains(raidMain);
                    RefreshClients(false);
                    if (mainGone) { LeaveRaidModeState(); if (cfg.AutoApply) ApplyLayout(false); }
                    else SetStatus("Raid mode (" + order.Count + " client(s) now). Leave raid mode to re-tile.");
                    return;
                }
                RefreshClients(cfg.AutoApply);
                if (cfg.AutoApply)
                    SetStatus(string.Format("{0} -> {1} client(s): re-tiled at {2:HH:mm:ss}. ", before, order.Count, DateTime.Now) + statusLabel.Text);
                return;
            }
            // the same clients: has one been minimized or brought back (here or on the taskbar)?
            if (preview != null && Visible)
                foreach (LayoutPreview.Tile t in preview.Tiles)
                    if (!t.Empty && t.Hwnd != IntPtr.Zero && t.Minimized != Native.IsIconic(t.Hwnd)) { RebuildClientList(); break; }
        }

        // ---------------- hotkeys ----------------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DarkTitleBar(Handle);
            hotkeyHwnd = Handle;
            RegisterHotkeys();
        }

        void RegisterHotkeys()
        {
            if (hotkeyHwnd == IntPtr.Zero) return;
            foreach (int oldId in hotkeyActions.Keys) Native.UnregisterHotKey(hotkeyHwnd, oldId);
            hotkeyActions.Clear();
            int id = 1;
            var failed = new List<string>();
            foreach (string name in Config.HotkeyNames)
            {
                if (!cfg.Hotkeys.ContainsKey(name) || cfg.Hotkeys[name].Trim().Length == 0) continue;
                uint mods, vk;
                if (!HotkeyParser.TryParse(cfg.Hotkeys[name], out mods, out vk)) { failed.Add(cfg.Hotkeys[name] + " (bad)"); continue; }
                if (!Native.RegisterHotKey(hotkeyHwnd, id, mods | Native.MOD_NOREPEAT, vk)) { failed.Add(cfg.Hotkeys[name] + " (in use)"); continue; }
                hotkeyActions[id] = name;
                id++;
            }
            if (statusLabel == null) return;
            if (failed.Count > 0) SetStatus("Hotkeys not registered: " + string.Join(", ", failed.ToArray()));
            else if (!loading) SetStatus("Hotkeys updated.");
        }

        IntPtr hotkeyHwnd = IntPtr.Zero;

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (hotkeyHwnd != IntPtr.Zero)
                foreach (int id in hotkeyActions.Keys) Native.UnregisterHotKey(hotkeyHwnd, id);
            hotkeyHwnd = IntPtr.Zero;
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)Native.WM_SHOWME)
            {
                Log.Write("WM_SHOWME received.");
                try { using (var ack = System.Threading.EventWaitHandle.OpenExisting("Local\\WowTiler.ShowAck")) ack.Set(); } catch (Exception) { }
                BeginInvoke((MethodInvoker)delegate { ShowFromTray(); });
                return;
            }
            if (m.Msg == Native.WM_HOTKEY)
            {
                int id = (int)(m.WParam.ToInt64() & 0xFFFF);
                string action;
                if (hotkeyActions.TryGetValue(id, out action))
                {
                    if (action == "next") Rotate(1);
                    else if (action == "prev") Rotate(-1);
                    else if (action == "retile") RefreshClients(true);
                    else if (action == "raid") ToggleRaidMode();
                    else if (action.StartsWith("slot")) MakeSlotMain(int.Parse(action.Substring(4)) - 1);
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!reallyClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                tray.ShowBalloonTip(1500, "WoW Window Tiler", "Still running in the tray. Right-click the icon to exit.", ToolTipIcon.Info);
                return;
            }
            DropThumbs();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (fgHook != IntPtr.Zero) { Native.UnhookWinEvent(fgHook); fgHook = IntPtr.Zero; }
            pollTimer.Stop();
            // Give borders back so clients aren't left frameless after we exit
            // (not when restarting into an update: the new copy takes over in a second).
            foreach (WowWindow w in known.Values)
            {
                if (updating || !w.HasOrigStyle || !Native.IsWindow(w.Hwnd)) continue;
                if (!w.SetBorderless(false)) continue;
                Native.SetWindowPos(w.Hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
                // (the picture inside just shrank by the title bar: have WoW draw at that size,
                // not stretch the old one - see ApplyLayout)
                Native.Resettle(w.Hwnd);
            }
            base.OnFormClosing(e);
        }
    }

    // -------------------------------------------------------------------------
    // Updater: asks GitHub for the latest release, downloads WowTiler.exe from it
    // as WowTiler.new.exe, then restarts (Program.Main swaps the file in).
    // -------------------------------------------------------------------------
    static class Updater
    {
        // GitHub "owner/repo" that hosts the releases. Set this before building a public release.
        public const string Repo = "Zac175/WowTiler";
        public const string AssetName = "WowTiler.exe";

        public class Info { public Version Latest; public string DownloadUrl = ""; public string Page = ""; public string Error = ""; }

        public static bool Configured { get { return Repo.IndexOf("YOURNAME", StringComparison.OrdinalIgnoreCase) < 0; } }

        static void PrepareTls()
        {
            // GitHub needs TLS 1.2; .NET Framework 4.x on Windows 10/11 supports it but 4.0-era defaults don't enable it.
            try { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072 | (System.Net.SecurityProtocolType)12288; }
            catch (Exception) { try { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072; } catch (Exception) { } }
        }

        public static Info Check()
        {
            var info = new Info();
            if (!Configured) { info.Error = "No update source configured."; return info; }
            try
            {
                PrepareTls();
                using (var wc = new System.Net.WebClient())
                {
                    wc.Headers["User-Agent"] = "WowTiler/" + MainForm.Version;
                    wc.Headers["Accept"] = "application/vnd.github+json";
                    string json = wc.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
                    var tag = System.Text.RegularExpressions.Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                    var page = System.Text.RegularExpressions.Regex.Match(json, "\"html_url\"\\s*:\\s*\"([^\"]+)\"");
                    if (!tag.Success) { info.Error = "Could not read the release info."; return info; }
                    string v = tag.Groups[1].Value.TrimStart('v', 'V');
                    if (v.IndexOf('.') < 0) v += ".0";
                    info.Latest = new Version(v);
                    info.Page = page.Success ? page.Groups[1].Value : "https://github.com/" + Repo + "/releases";
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\""))
                        if (m.Groups[1].Value.EndsWith("/" + AssetName, StringComparison.OrdinalIgnoreCase)) { info.DownloadUrl = m.Groups[1].Value; break; }
                    if (info.DownloadUrl.Length == 0) info.Error = "The latest release has no " + AssetName + " attached.";
                }
            }
            catch (Exception ex) { info.Error = ex.Message; }
            return info;
        }

        public static Version Current
        {
            get { string v = MainForm.Version; if (v.IndexOf('.') < 0) v += ".0"; return new Version(v); }
        }

        // Downloads to WowTiler.new.exe next to the running exe. Returns an error or "".
        public static string Download(string url)
        {
            try
            {
                PrepareTls();
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                string tmp = Path.Combine(dir, "WowTiler.download.tmp");
                string dest = Path.Combine(dir, "WowTiler.new.exe");
                using (var wc = new System.Net.WebClient())
                {
                    wc.Headers["User-Agent"] = "WowTiler/" + MainForm.Version;
                    wc.DownloadFile(url, tmp);
                }
                var fi = new FileInfo(tmp);
                if (fi.Length < 20000) { File.Delete(tmp); return "Downloaded file looks wrong (too small)."; }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    static class Log
    {
        static readonly object gate = new object();
        public static string PathName { get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "WowTiler.log"); } }
        public static void Write(string msg)
        {
            try
            {
                lock (gate)
                {
                    var fi = new FileInfo(PathName);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();          // keep it small
                    File.AppendAllText(PathName, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + msg + Environment.NewLine);
                }
            }
            catch (Exception) { }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.ThreadException += delegate(object s2, System.Threading.ThreadExceptionEventArgs e2) { Log.Write("UI exception: " + e2.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s2, UnhandledExceptionEventArgs e2) { Log.Write("Fatal exception: " + e2.ExceptionObject); };
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Native.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool minimized = false;
            int waitForPid = 0;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--minimized" || args[i] == "/minimized") minimized = true;
                if (args[i] == "--wait-for" && i + 1 < args.Length) int.TryParse(args[i + 1], out waitForPid);
            }

            // Restarted by the updater: let the previous copy finish exiting first.
            if (waitForPid != 0)
            {
                try { Process.GetProcessById(waitForPid).WaitForExit(15000); } catch (Exception) { }
            }

            // One copy at a time: launching the exe again just brings the running one up.
            bool created;
            using (var mutex = new System.Threading.Mutex(true, "Local\\WowTiler.SingleInstance", out created))
            {
                if (!created)
                {
                    Log.Write("Second instance started; asking the running copy to show itself.");
                    Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                    bool acked = false;
                    try
                    {
                        using (var ack = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, "Local\\WowTiler.ShowAck"))
                        {
                            Native.PostMessageW(Native.HWND_BROADCAST, Native.WM_SHOWME, IntPtr.Zero, IntPtr.Zero);
                            acked = ack.WaitOne(2500);
                        }
                    }
                    catch (Exception ex) { Log.Write("Ack wait failed: " + ex.Message); }
                    if (!acked)
                    {
                        Log.Write("Running copy did not respond within 2.5 s.");
                        MessageBox.Show("WoW Window Tiler is already running but did not respond.\n\nLook for its icon in the system tray (the ^ overflow). If it is stuck, end WowTiler.exe in Task Manager and start it again.\n\nDetails are in WowTiler.log next to the exe.",
                            "WoW Window Tiler", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    return;
                }

                // Self-update: if WowTiler.new.exe sits next to us, swap it in and relaunch.
                // (Only when we are the sole copy; otherwise the old process would keep running.)
                try
                {
                    string exe = Application.ExecutablePath;
                    string dir = Path.GetDirectoryName(exe);
                    string fresh = Path.Combine(dir, "WowTiler.new.exe");
                    if (File.Exists(fresh) && !exe.EndsWith(".new.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        string old = Path.Combine(dir, "WowTiler.old.exe");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(exe, old);
                        File.Move(fresh, exe);
                        Log.Write("Swapped in WowTiler.new.exe; relaunching.");
                        Process.Start(exe, "--wait-for " + Process.GetCurrentProcess().Id + (minimized ? " --minimized" : ""));
                        return;
                    }
                    string stale = Path.Combine(dir, "WowTiler.old.exe");
                    if (File.Exists(stale)) { try { File.Delete(stale); } catch (Exception) { } }
                }
                catch (Exception ex) { Log.Write("Self-update failed: " + ex.Message); }

                Log.Write("Started version " + MainForm.Version + (minimized ? " (minimized)" : ""));
                Native.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(minimized));
            }
        }
    }
}
