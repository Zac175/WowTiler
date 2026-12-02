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
        public const int SW_RESTORE = 9;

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
    // The small pictures on the buttons. The drawings are Fluent UI System Icons
    // (c) Microsoft Corporation, MIT licence (github.com/microsoft/fluentui-system-icons),
    // each one a filled outline on a 20-unit square, written here as moves (M), lines (L),
    // curves (C) and closes (Z) so nothing but System.Drawing is needed to draw them in any
    // colour at any size. This block is written by tools/appicons/mkicons.py: change it there.
    static class Icons
    {
        static readonly string[] Data = {
            "tick", "M 7.03 13.9 L 3.56 10 C 3.47 9.9 3.36 9.83 3.23 9.79 C 3.11 9.75 2.98 9.74 2.85 9.77 C 2.72 9.79 2.6 9.85 2.5 9.94 C 2.4 10.03 2.33 10.14 2.29 10.27 C 2.25 10.39 2.24 10.52 2.27 10.65 C 2.29 10.78 2.35 10.9 2.44 11 L 6.44 15.5 C 6.73 15.82 7.23 15.84 7.53 15.53 L 18.03 5.03 C 18.12 4.94 18.18 4.82 18.21 4.7 C 18.24 4.57 18.24 4.44 18.2 4.32 C 18.17 4.19 18.1 4.08 18.01 3.99 C 17.92 3.9 17.81 3.83 17.68 3.8 C 17.56 3.76 17.43 3.76 17.3 3.79 C 17.18 3.82 17.06 3.88 16.97 3.97 Z",
            "up", "M 4.15 12.35 C 4.09 12.29 4.05 12.21 4.02 12.13 C 4 12.04 4 11.96 4.02 11.87 C 4.05 11.79 4.09 11.71 4.15 11.65 L 9.6 6.16 C 9.65 6.11 9.71 6.07 9.78 6.04 C 9.85 6.01 9.92 6 9.99 6 C 10.06 6 10.13 6.01 10.2 6.04 C 10.27 6.07 10.33 6.11 10.38 6.16 L 15.85 11.65 C 15.9 11.71 15.94 11.79 15.96 11.87 C 15.97 11.95 15.97 12.04 15.95 12.12 C 15.92 12.2 15.88 12.27 15.82 12.33 C 15.76 12.39 15.69 12.43 15.61 12.45 C 15.53 12.48 15.44 12.48 15.36 12.46 C 15.28 12.44 15.2 12.4 15.14 12.35 L 10 7.2 L 4.85 12.36 C 4.79 12.42 4.71 12.46 4.63 12.49 C 4.54 12.51 4.46 12.51 4.37 12.49 C 4.29 12.46 4.21 12.42 4.15 12.36",
            "down", "M 15.85 7.65 C 16.05 7.85 16.05 8.15 15.85 8.35 L 10.39 13.84 C 10.34 13.89 10.28 13.93 10.21 13.96 C 10.14 13.99 10.07 14 10 14 C 9.93 14 9.86 13.99 9.79 13.96 C 9.72 13.93 9.66 13.89 9.61 13.84 L 4.15 8.35 C 4.08 8.3 4.03 8.24 4 8.16 C 3.96 8.09 3.95 8.01 3.95 7.92 C 3.95 7.84 3.98 7.76 4.02 7.69 C 4.06 7.62 4.12 7.56 4.19 7.52 C 4.26 7.48 4.34 7.45 4.42 7.45 C 4.51 7.45 4.59 7.46 4.66 7.5 C 4.74 7.53 4.8 7.58 4.85 7.65 L 10 12.8 L 15.15 7.64 C 15.35 7.44 15.65 7.44 15.85 7.64",
            "left", "M 12.35 15.85 C 12.29 15.91 12.21 15.95 12.13 15.98 C 12.04 16 11.96 16 11.87 15.98 C 11.79 15.95 11.71 15.91 11.65 15.85 L 6.16 10.4 C 6.11 10.35 6.07 10.29 6.04 10.22 C 6.01 10.15 6 10.08 6 10.01 C 6 9.94 6.01 9.87 6.04 9.8 C 6.07 9.73 6.11 9.67 6.16 9.62 L 11.65 4.16 C 11.7 4.09 11.76 4.04 11.84 4.01 C 11.91 3.97 11.99 3.96 12.08 3.96 C 12.16 3.96 12.24 3.99 12.31 4.03 C 12.38 4.07 12.44 4.13 12.48 4.2 C 12.52 4.27 12.55 4.35 12.55 4.43 C 12.55 4.52 12.54 4.6 12.5 4.67 C 12.47 4.75 12.42 4.81 12.35 4.86 L 7.2 10 L 12.36 15.15 C 12.56 15.35 12.56 15.65 12.36 15.85",
            "right", "M 7.65 4.15 C 7.85 3.95 8.15 3.95 8.35 4.15 L 13.84 9.61 C 14.05 9.83 14.05 10.18 13.84 10.39 L 8.35 15.86 C 8.29 15.91 8.21 15.95 8.13 15.97 C 8.05 15.98 7.96 15.98 7.88 15.96 C 7.8 15.93 7.73 15.89 7.67 15.83 C 7.61 15.77 7.57 15.7 7.55 15.62 C 7.52 15.54 7.52 15.45 7.54 15.37 C 7.56 15.29 7.6 15.21 7.65 15.15 L 12.8 10 L 7.65 4.85 C 7.59 4.79 7.55 4.71 7.52 4.63 C 7.5 4.54 7.5 4.46 7.52 4.37 C 7.55 4.29 7.59 4.21 7.65 4.15",
            "edit", "M 17.18 2.93 C 16.91 2.64 16.58 2.41 16.22 2.25 C 15.85 2.09 15.46 2.01 15.06 2 C 14.67 1.99 14.27 2.07 13.9 2.22 C 13.54 2.37 13.2 2.59 12.92 2.87 L 3.55 12.25 C 3.22 12.58 3 12.98 2.89 13.45 L 2.01 17.39 C 1.99 17.47 1.99 17.56 2.02 17.64 C 2.04 17.72 2.08 17.8 2.14 17.86 C 2.2 17.92 2.28 17.96 2.36 17.98 C 2.44 18.01 2.53 18.01 2.61 17.99 L 6.54 17.12 C 7 17.02 7.44 16.78 7.77 16.44 L 17.13 7.08 C 17.49 6.72 17.76 6.27 17.89 5.77 C 18.03 5.28 18.04 4.75 17.91 4.26 C 17.79 3.76 17.53 3.3 17.18 2.93 M 13.63 3.58 C 13.88 3.33 14.18 3.16 14.52 3.07 C 14.85 2.98 15.21 2.98 15.54 3.07 C 15.88 3.16 16.18 3.33 16.43 3.58 C 16.68 3.83 16.85 4.13 16.94 4.47 C 17.03 4.8 17.03 5.16 16.94 5.49 C 16.85 5.83 16.68 6.13 16.43 6.38 L 15.75 7.04 L 12.95 4.25 Z M 12.25 4.96 L 15.05 7.76 L 7.06 15.73 C 6.85 15.94 6.61 16.07 6.32 16.14 L 3.16 16.84 L 3.86 13.66 C 3.93 13.39 4.06 13.15 4.26 12.96 Z",
            "delete", "M 8.5 4 L 11.5 4 C 11.5 3.74 11.43 3.48 11.3 3.25 C 11.17 3.02 10.98 2.83 10.75 2.7 C 10.52 2.57 10.26 2.5 10 2.5 C 9.74 2.5 9.48 2.57 9.25 2.7 C 9.02 2.83 8.83 3.02 8.7 3.25 C 8.57 3.48 8.5 3.74 8.5 4 M 7.5 4 C 7.5 3.56 7.62 3.13 7.83 2.75 C 8.05 2.37 8.37 2.05 8.75 1.83 C 9.13 1.62 9.56 1.5 10 1.5 C 10.44 1.5 10.87 1.62 11.25 1.83 C 11.63 2.05 11.95 2.37 12.17 2.75 C 12.38 3.13 12.5 3.56 12.5 4 L 17.5 4 C 17.59 4 17.67 4.02 17.75 4.07 C 17.83 4.11 17.89 4.17 17.93 4.25 C 17.98 4.33 18 4.41 18 4.5 C 18 4.59 17.98 4.67 17.93 4.75 C 17.89 4.83 17.83 4.89 17.75 4.93 C 17.67 4.98 17.59 5 17.5 5 L 16.45 5 L 15.25 15.34 C 15.19 15.82 15.02 16.29 14.75 16.69 C 14.47 17.1 14.1 17.42 13.67 17.65 C 13.24 17.88 12.76 18 12.27 18 L 7.73 18 C 7.24 18 6.76 17.88 6.33 17.65 C 5.9 17.42 5.53 17.1 5.25 16.69 C 4.98 16.29 4.81 15.82 4.75 15.34 L 3.55 5 L 2.5 5 C 2.41 5 2.33 4.98 2.25 4.93 C 2.17 4.89 2.11 4.83 2.07 4.75 C 2.02 4.67 2 4.59 2 4.5 C 2 4.41 2.02 4.33 2.07 4.25 C 2.11 4.17 2.17 4.11 2.25 4.07 C 2.33 4.02 2.41 4 2.5 4 Z M 5.74 15.23 C 5.78 15.55 5.89 15.86 6.08 16.13 C 6.26 16.4 6.51 16.62 6.8 16.77 C 7.08 16.92 7.4 17 7.73 17 L 12.27 17 C 12.6 17 12.92 16.92 13.2 16.77 C 13.49 16.62 13.74 16.4 13.92 16.13 C 14.11 15.86 14.22 15.55 14.26 15.23 L 15.44 5 L 4.56 5 Z M 8.5 7.5 C 8.78 7.5 9 7.72 9 8 L 9 14 C 9 14.09 8.98 14.17 8.93 14.25 C 8.89 14.33 8.83 14.39 8.75 14.43 C 8.67 14.48 8.59 14.5 8.5 14.5 C 8.41 14.5 8.33 14.48 8.25 14.43 C 8.17 14.39 8.11 14.33 8.07 14.25 C 8.02 14.17 8 14.09 8 14 L 8 8 C 8 7.72 8.22 7.5 8.5 7.5 M 12 8 C 12 7.91 11.98 7.83 11.93 7.75 C 11.89 7.67 11.83 7.61 11.75 7.57 C 11.67 7.52 11.59 7.5 11.5 7.5 C 11.41 7.5 11.33 7.52 11.25 7.57 C 11.17 7.61 11.11 7.67 11.07 7.75 C 11.02 7.83 11 7.91 11 8 L 11 14 C 11 14.09 11.02 14.17 11.07 14.25 C 11.11 14.33 11.17 14.39 11.25 14.43 C 11.33 14.48 11.41 14.5 11.5 14.5 C 11.59 14.5 11.67 14.48 11.75 14.43 C 11.83 14.39 11.89 14.33 11.93 14.25 C 11.98 14.17 12 14.09 12 14 Z",
            "add", "M 10 2.5 C 10.28 2.5 10.5 2.72 10.5 3 L 10.5 9.5 L 17 9.5 C 17.09 9.5 17.17 9.52 17.25 9.57 C 17.33 9.61 17.39 9.67 17.43 9.75 C 17.48 9.83 17.5 9.91 17.5 10 C 17.5 10.09 17.48 10.17 17.43 10.25 C 17.39 10.33 17.33 10.39 17.25 10.43 C 17.17 10.48 17.09 10.5 17 10.5 L 10.5 10.5 L 10.5 17 C 10.5 17.09 10.48 17.17 10.43 17.25 C 10.39 17.33 10.33 17.39 10.25 17.43 C 10.17 17.48 10.09 17.5 10 17.5 C 9.91 17.5 9.83 17.48 9.75 17.43 C 9.67 17.39 9.61 17.33 9.57 17.25 C 9.52 17.17 9.5 17.09 9.5 17 L 9.5 10.5 L 3 10.5 C 2.91 10.5 2.83 10.48 2.75 10.43 C 2.67 10.39 2.61 10.33 2.57 10.25 C 2.52 10.17 2.5 10.09 2.5 10 C 2.5 9.91 2.52 9.83 2.57 9.75 C 2.61 9.67 2.67 9.61 2.75 9.57 C 2.83 9.52 2.91 9.5 3 9.5 L 9.5 9.5 L 9.5 3 C 9.5 2.72 9.72 2.5 10 2.5",
            "refresh", "M 4 10 C 4 9.03 4.24 8.08 4.69 7.22 C 5.13 6.36 5.79 5.62 6.58 5.07 C 7.38 4.52 8.3 4.17 9.26 4.05 C 10.22 3.93 11.2 4.04 12.1 4.38 C 13.01 4.72 13.82 5.28 14.47 6 L 12.5 6 C 12.41 6 12.33 6.02 12.25 6.07 C 12.17 6.11 12.11 6.17 12.07 6.25 C 12.02 6.33 12 6.41 12 6.5 C 12 6.59 12.02 6.67 12.07 6.75 C 12.11 6.83 12.17 6.89 12.25 6.93 C 12.33 6.98 12.41 7 12.5 7 L 15.5 7 C 15.59 7 15.67 6.98 15.75 6.93 C 15.83 6.89 15.89 6.83 15.93 6.75 C 15.98 6.67 16 6.59 16 6.5 L 16 3.5 C 16 3.41 15.98 3.33 15.93 3.25 C 15.89 3.17 15.83 3.11 15.75 3.07 C 15.67 3.02 15.59 3 15.5 3 C 15.41 3 15.33 3.02 15.25 3.07 C 15.17 3.11 15.11 3.17 15.07 3.25 C 15.02 3.33 15 3.41 15 3.5 L 15 5.1 C 14.17 4.25 13.13 3.63 11.99 3.29 C 10.85 2.95 9.64 2.91 8.47 3.17 C 7.31 3.43 6.23 3.98 5.34 4.77 C 4.46 5.57 3.78 6.57 3.39 7.7 C 3 8.82 2.9 10.03 3.1 11.2 C 3.31 12.37 3.81 13.48 4.56 14.4 C 5.31 15.33 6.28 16.05 7.39 16.49 C 8.49 16.94 9.69 17.09 10.87 16.95 C 12.05 16.8 13.18 16.35 14.14 15.65 C 15.1 14.94 15.86 14 16.36 12.92 C 16.86 11.84 17.07 10.65 16.98 9.46 C 16.97 9.38 16.95 9.31 16.91 9.25 C 16.88 9.18 16.82 9.13 16.76 9.08 C 16.7 9.04 16.63 9.01 16.55 9 C 16.48 8.99 16.4 9 16.33 9.02 C 16.26 9.04 16.19 9.08 16.14 9.13 C 16.08 9.19 16.04 9.25 16.01 9.32 C 15.98 9.39 15.97 9.46 15.98 9.54 L 16 10 C 16 11.05 15.72 12.09 15.2 13 C 14.67 13.91 13.91 14.67 13 15.2 C 12.09 15.72 11.05 16 10 16 C 8.95 16 7.91 15.72 7 15.2 C 6.09 14.67 5.33 13.91 4.8 13 C 4.28 12.09 4 11.05 4 10",
            "update", "M 11.41 3.64 C 11.46 3.59 11.49 3.54 11.52 3.48 C 11.54 3.42 11.56 3.35 11.56 3.29 C 11.56 3.22 11.54 3.15 11.52 3.09 C 11.49 3.03 11.46 2.98 11.41 2.93 L 9.3 0.8 C 9.24 0.75 9.16 0.72 9.08 0.71 C 9 0.69 8.92 0.7 8.85 0.72 C 8.77 0.75 8.7 0.79 8.65 0.85 C 8.59 0.9 8.55 0.97 8.52 1.05 C 8.5 1.12 8.49 1.2 8.51 1.28 C 8.52 1.36 8.55 1.44 8.6 1.5 L 9.6 2.5 C 8.37 2.57 7.18 2.93 6.13 3.57 C 5.08 4.2 4.2 5.09 3.57 6.14 C 2.94 7.2 2.57 8.39 2.51 9.62 C 2.45 10.85 2.7 12.07 3.22 13.19 C 3.75 14.3 4.53 15.26 5.52 16 C 5.59 16.05 5.67 16.09 5.76 16.1 C 5.85 16.11 5.94 16.09 6.02 16.06 C 6.1 16.03 6.17 15.97 6.22 15.9 C 6.27 15.83 6.31 15.75 6.32 15.66 C 6.33 15.57 6.31 15.48 6.28 15.4 C 6.25 15.32 6.19 15.25 6.12 15.2 C 5.24 14.54 4.55 13.67 4.09 12.67 C 3.64 11.67 3.45 10.58 3.54 9.48 C 3.63 8.39 3.99 7.34 4.59 6.42 C 5.19 5.51 6.02 4.76 6.99 4.25 C 7.96 3.74 9.04 3.48 10.14 3.5 L 8.59 5.04 C 8.54 5.1 8.51 5.18 8.5 5.26 C 8.48 5.34 8.49 5.42 8.51 5.49 C 8.54 5.57 8.58 5.64 8.64 5.69 C 8.69 5.75 8.76 5.79 8.84 5.82 C 8.91 5.84 8.99 5.85 9.07 5.83 C 9.15 5.82 9.23 5.79 9.29 5.74 Z M 8.6 16.36 C 8.55 16.41 8.52 16.46 8.49 16.52 C 8.47 16.58 8.45 16.65 8.45 16.71 C 8.45 16.78 8.47 16.85 8.49 16.91 C 8.52 16.97 8.55 17.02 8.6 17.07 L 10.72 19.19 C 10.78 19.24 10.86 19.27 10.94 19.28 C 11.02 19.3 11.1 19.29 11.17 19.27 C 11.25 19.24 11.32 19.2 11.37 19.14 C 11.43 19.09 11.47 19.02 11.5 18.94 C 11.52 18.87 11.53 18.79 11.51 18.71 C 11.5 18.63 11.47 18.55 11.42 18.49 L 10.42 17.49 C 11.65 17.42 12.84 17.05 13.89 16.42 C 14.94 15.78 15.82 14.9 16.45 13.84 C 17.08 12.78 17.44 11.59 17.5 10.36 C 17.56 9.14 17.31 7.91 16.79 6.8 C 16.26 5.69 15.47 4.72 14.49 3.99 C 14.43 3.94 14.36 3.9 14.28 3.88 C 14.2 3.85 14.12 3.85 14.04 3.87 C 13.97 3.89 13.89 3.92 13.83 3.97 C 13.77 4.03 13.72 4.09 13.69 4.17 C 13.66 4.24 13.65 4.32 13.65 4.4 C 13.66 4.48 13.69 4.56 13.73 4.63 C 13.77 4.69 13.83 4.75 13.9 4.79 C 14.15 4.98 14.38 5.18 14.6 5.4 C 15.33 6.13 15.88 7.03 16.2 8.01 C 16.51 9 16.59 10.05 16.42 11.07 C 16.25 12.09 15.84 13.06 15.22 13.89 C 14.6 14.72 13.79 15.39 12.86 15.84 C 11.93 16.3 10.91 16.52 9.87 16.5 L 11.42 14.95 C 11.49 14.9 11.54 14.84 11.57 14.76 C 11.61 14.69 11.62 14.61 11.62 14.52 C 11.62 14.44 11.59 14.36 11.55 14.29 C 11.51 14.22 11.45 14.16 11.38 14.12 C 11.31 14.08 11.23 14.05 11.15 14.05 C 11.06 14.05 10.98 14.06 10.91 14.1 C 10.83 14.13 10.77 14.18 10.72 14.25 Z",
            "reset", "M 5.85 2.65 C 6.05 2.85 6.05 3.15 5.85 3.35 L 4.21 5 L 11 5 C 12.05 5 13.09 5.28 14 5.8 C 14.91 6.33 15.67 7.09 16.2 8 C 16.72 8.91 17 9.95 17 11 C 17 12.05 16.72 13.09 16.2 14 C 15.67 14.91 14.91 15.67 14 16.2 C 13.09 16.72 12.05 17 11 17 C 9.95 17 8.91 16.72 8 16.2 C 7.09 15.67 6.33 14.91 5.8 14 C 5.28 13.09 5 12.05 5 11 C 5 10.91 5.02 10.83 5.07 10.75 C 5.11 10.67 5.17 10.61 5.25 10.57 C 5.33 10.52 5.41 10.5 5.5 10.5 C 5.59 10.5 5.67 10.52 5.75 10.57 C 5.83 10.61 5.89 10.67 5.93 10.75 C 5.98 10.83 6 10.91 6 11 C 6 11.88 6.23 12.74 6.67 13.5 C 7.11 14.26 7.74 14.89 8.5 15.33 C 9.26 15.77 10.12 16 11 16 C 11.88 16 12.74 15.77 13.5 15.33 C 14.26 14.89 14.89 14.26 15.33 13.5 C 15.77 12.74 16 11.88 16 11 C 16 10.12 15.77 9.26 15.33 8.5 C 14.89 7.74 14.26 7.11 13.5 6.67 C 12.74 6.23 11.88 6 11 6 L 4.2 6 L 5.85 7.65 C 5.92 7.7 5.97 7.76 6 7.84 C 6.04 7.91 6.05 7.99 6.05 8.08 C 6.05 8.16 6.02 8.24 5.98 8.31 C 5.94 8.38 5.88 8.44 5.81 8.48 C 5.74 8.52 5.66 8.55 5.58 8.55 C 5.49 8.55 5.41 8.54 5.34 8.5 C 5.26 8.47 5.2 8.42 5.15 8.35 L 2.65 5.85 C 2.59 5.79 2.55 5.71 2.52 5.63 C 2.5 5.54 2.5 5.46 2.52 5.37 C 2.55 5.29 2.59 5.21 2.65 5.15 L 5.15 2.65 C 5.35 2.45 5.65 2.45 5.85 2.65",
            "settings", "M 1.91 7.38 C 2.28 6.24 2.89 5.19 3.7 4.3 C 3.74 4.25 3.8 4.21 3.86 4.19 C 3.92 4.16 3.98 4.14 4.05 4.14 C 4.11 4.14 4.18 4.15 4.24 4.17 L 6.16 4.85 C 6.3 4.9 6.44 4.92 6.59 4.9 C 6.73 4.89 6.87 4.85 7 4.77 C 7.12 4.7 7.23 4.6 7.31 4.49 C 7.4 4.37 7.45 4.23 7.48 4.09 L 7.84 2.09 C 7.85 2.02 7.88 1.96 7.91 1.91 C 7.95 1.85 8 1.8 8.06 1.76 C 8.11 1.73 8.17 1.7 8.24 1.69 C 9.41 1.45 10.62 1.45 11.79 1.69 C 12 1.74 12.13 1.88 12.17 2.09 L 12.54 4.09 C 12.57 4.23 12.62 4.37 12.71 4.49 C 12.79 4.6 12.9 4.7 13.02 4.77 C 13.15 4.85 13.29 4.89 13.43 4.9 C 13.58 4.92 13.72 4.9 13.86 4.85 L 15.78 4.17 C 15.84 4.15 15.91 4.14 15.97 4.14 C 16.04 4.14 16.1 4.16 16.16 4.19 C 16.22 4.21 16.28 4.25 16.32 4.3 C 17.12 5.19 17.73 6.24 18.1 7.38 C 18.15 7.59 18.1 7.77 17.95 7.92 L 16.39 9.24 C 16.28 9.33 16.19 9.45 16.13 9.58 C 16.07 9.71 16.04 9.86 16.04 10 C 16.04 10.14 16.07 10.29 16.13 10.42 C 16.19 10.55 16.28 10.67 16.39 10.76 L 17.95 12.08 C 18 12.12 18.04 12.18 18.07 12.23 C 18.1 12.29 18.12 12.36 18.12 12.42 C 18.13 12.49 18.12 12.56 18.1 12.62 C 17.73 13.76 17.12 14.81 16.32 15.7 C 16.28 15.75 16.22 15.79 16.16 15.81 C 16.1 15.84 16.04 15.86 15.97 15.86 C 15.91 15.86 15.84 15.85 15.78 15.83 L 13.86 15.15 C 13.72 15.1 13.58 15.08 13.43 15.1 C 13.29 15.11 13.15 15.15 13.02 15.23 C 12.9 15.3 12.79 15.4 12.71 15.51 C 12.62 15.63 12.57 15.77 12.54 15.91 L 12.17 17.91 C 12.16 17.97 12.13 18.04 12.1 18.09 C 12.07 18.15 12.02 18.19 11.97 18.23 C 11.91 18.27 11.85 18.3 11.79 18.31 C 10.62 18.56 9.4 18.56 8.23 18.31 C 8.17 18.3 8.1 18.27 8.05 18.23 C 7.99 18.2 7.95 18.15 7.91 18.09 C 7.88 18.04 7.85 17.98 7.84 17.91 L 7.48 15.91 C 7.45 15.77 7.4 15.63 7.31 15.51 C 7.23 15.4 7.12 15.3 7 15.23 C 6.87 15.15 6.73 15.11 6.59 15.1 C 6.44 15.08 6.3 15.1 6.16 15.15 L 4.24 15.83 C 4.18 15.85 4.11 15.86 4.05 15.86 C 3.98 15.86 3.92 15.84 3.86 15.81 C 3.8 15.79 3.74 15.75 3.7 15.7 C 2.9 14.81 2.29 13.76 1.92 12.62 C 1.9 12.56 1.89 12.49 1.9 12.42 C 1.9 12.36 1.92 12.29 1.95 12.23 C 1.98 12.18 2.02 12.12 2.07 12.08 L 3.63 10.76 C 3.74 10.67 3.83 10.55 3.89 10.42 C 3.95 10.29 3.98 10.14 3.98 10 C 3.98 9.86 3.95 9.71 3.89 9.58 C 3.83 9.45 3.74 9.33 3.63 9.24 L 2.06 7.92 C 2.01 7.88 1.97 7.82 1.94 7.77 C 1.91 7.71 1.89 7.64 1.89 7.58 C 1.88 7.51 1.89 7.44 1.91 7.38 M 2.97 7.38 L 4.27 8.48 C 4.49 8.67 4.67 8.9 4.79 9.16 C 4.91 9.43 4.97 9.71 4.97 10 C 4.97 10.29 4.91 10.57 4.79 10.84 C 4.67 11.1 4.49 11.33 4.27 11.52 L 2.97 12.62 C 3.27 13.41 3.69 14.13 4.22 14.78 L 5.82 14.2 C 6.09 14.1 6.38 14.07 6.67 14.1 C 6.96 14.12 7.24 14.21 7.49 14.36 C 7.74 14.5 7.95 14.7 8.12 14.94 C 8.29 15.18 8.4 15.45 8.45 15.73 L 8.75 17.4 C 9.58 17.53 10.42 17.53 11.25 17.4 L 11.55 15.73 C 11.6 15.44 11.71 15.17 11.88 14.94 C 12.05 14.7 12.26 14.5 12.52 14.35 C 12.77 14.21 13.05 14.12 13.34 14.09 C 13.63 14.07 13.92 14.1 14.19 14.2 L 15.79 14.78 C 16.31 14.13 16.73 13.4 17.03 12.62 L 15.73 11.52 C 15.51 11.33 15.33 11.1 15.21 10.84 C 15.09 10.57 15.03 10.29 15.03 10 C 15.03 9.71 15.09 9.43 15.21 9.16 C 15.33 8.9 15.51 8.67 15.73 8.48 L 17.03 7.38 C 16.73 6.6 16.31 5.87 15.78 5.22 L 14.18 5.8 C 13.91 5.9 13.62 5.93 13.33 5.9 C 13.04 5.88 12.76 5.79 12.51 5.64 C 12.26 5.5 12.05 5.3 11.88 5.06 C 11.71 4.82 11.6 4.55 11.55 4.27 L 11.25 2.6 C 10.42 2.47 9.58 2.47 8.75 2.6 L 8.45 4.27 C 8.4 4.56 8.29 4.83 8.12 5.06 C 7.95 5.3 7.74 5.5 7.48 5.65 C 7.23 5.79 6.95 5.88 6.66 5.91 C 6.37 5.93 6.08 5.9 5.81 5.8 L 4.21 5.22 C 3.69 5.87 3.27 6.6 2.97 7.38 M 7.5 10 C 7.5 9.56 7.62 9.13 7.83 8.75 C 8.05 8.37 8.37 8.05 8.75 7.83 C 9.13 7.62 9.56 7.5 10 7.5 C 10.44 7.5 10.87 7.62 11.25 7.83 C 11.63 8.05 11.95 8.37 12.17 8.75 C 12.38 9.13 12.5 9.56 12.5 10 C 12.5 10.44 12.38 10.87 12.17 11.25 C 11.95 11.63 11.63 11.95 11.25 12.17 C 10.87 12.38 10.44 12.5 10 12.5 C 9.56 12.5 9.13 12.38 8.75 12.17 C 8.37 11.95 8.05 11.63 7.83 11.25 C 7.62 10.87 7.5 10.44 7.5 10 M 8.5 10 C 8.5 10.26 8.57 10.52 8.7 10.75 C 8.83 10.98 9.02 11.17 9.25 11.3 C 9.48 11.43 9.74 11.5 10 11.5 C 10.26 11.5 10.52 11.43 10.75 11.3 C 10.98 11.17 11.17 10.98 11.3 10.75 C 11.43 10.52 11.5 10.26 11.5 10 C 11.5 9.74 11.43 9.48 11.3 9.25 C 11.17 9.02 10.98 8.83 10.75 8.7 C 10.52 8.57 10.26 8.5 10 8.5 C 9.74 8.5 9.48 8.57 9.25 8.7 C 9.02 8.83 8.83 9.02 8.7 9.25 C 8.57 9.48 8.5 9.74 8.5 10",
            "look", "M 10 2 C 11.21 2 12.4 2.27 13.49 2.8 C 14.58 3.32 15.53 4.09 16.28 5.03 C 17.03 5.98 17.56 7.08 17.82 8.26 C 18.08 9.44 18.07 10.67 17.79 11.84 C 17.52 13.02 16.97 14.11 16.21 15.05 C 15.45 15.99 14.48 16.74 13.39 17.25 C 12.3 17.75 11.06 17.69 10.09 17.19 C 9.75 17.03 9.45 16.8 9.2 16.52 C 8.94 16.24 8.75 15.92 8.62 15.56 C 8.49 15.21 8.43 14.84 8.45 14.46 C 8.48 14.01 8.52 13.59 8.59 13.22 C 8.66 12.83 8.7 12.49 8.73 12.2 C 8.75 11.91 8.72 11.66 8.65 11.47 C 8.59 11.27 8.44 11.08 8.2 10.9 C 8.09 10.8 7.95 10.72 7.81 10.68 C 7.66 10.64 7.51 10.63 7.36 10.66 C 7.07 10.72 6.73 10.85 6.34 11.05 C 5.61 11.41 4.57 11.99 3.37 11.38 C 2.27 10.82 1.94 9.51 2.15 8.46 C 2.39 7.25 2.9 6.12 3.64 5.14 C 4.39 4.16 5.35 3.37 6.46 2.83 C 7.56 2.28 8.77 2 10 2 M 10 3 C 8.92 3 7.86 3.25 6.9 3.73 C 5.93 4.2 5.09 4.9 4.44 5.75 C 3.78 6.61 3.34 7.6 3.13 8.66 C 2.98 9.44 3.26 10.2 3.82 10.49 C 4.5 10.84 5.07 10.56 5.9 10.15 C 6.28 9.97 6.73 9.75 7.21 9.67 C 7.73 9.6 8.27 9.7 8.8 10.1 C 9.19 10.39 9.45 10.73 9.59 11.12 C 9.73 11.5 9.75 11.89 9.73 12.26 C 9.71 12.63 9.63 13.01 9.58 13.38 C 9.51 13.75 9.47 14.12 9.45 14.5 C 9.42 15.3 9.87 15.94 10.55 16.3 C 11.25 16.66 12.17 16.72 12.96 16.34 C 13.92 15.89 14.76 15.23 15.42 14.42 C 16.09 13.6 16.56 12.64 16.81 11.61 C 17.05 10.58 17.06 9.51 16.83 8.48 C 16.6 7.45 16.14 6.49 15.48 5.66 C 14.83 4.83 14 4.16 13.05 3.7 C 12.1 3.24 11.06 3 10 3 M 12.5 13 C 12.68 13 12.85 13.05 13 13.13 C 13.15 13.22 13.28 13.35 13.37 13.5 C 13.45 13.65 13.5 13.82 13.5 14 C 13.5 14.18 13.45 14.35 13.37 14.5 C 13.28 14.65 13.15 14.78 13 14.87 C 12.85 14.95 12.68 15 12.5 15 C 12.32 15 12.15 14.95 12 14.87 C 11.85 14.78 11.72 14.65 11.63 14.5 C 11.55 14.35 11.5 14.18 11.5 14 C 11.5 13.82 11.55 13.65 11.63 13.5 C 11.72 13.35 11.85 13.22 12 13.13 C 12.15 13.05 12.32 13 12.5 13 M 14.5 10.5 C 14.68 10.5 14.85 10.55 15 10.63 C 15.15 10.72 15.28 10.85 15.37 11 C 15.45 11.15 15.5 11.32 15.5 11.5 C 15.5 11.68 15.45 11.85 15.37 12 C 15.28 12.15 15.15 12.28 15 12.37 C 14.85 12.45 14.68 12.5 14.5 12.5 C 14.32 12.5 14.15 12.45 14 12.37 C 13.85 12.28 13.72 12.15 13.63 12 C 13.55 11.85 13.5 11.68 13.5 11.5 C 13.5 11.32 13.55 11.15 13.63 11 C 13.72 10.85 13.85 10.72 14 10.63 C 14.15 10.55 14.32 10.5 14.5 10.5 M 14.5 7.5 C 14.68 7.5 14.85 7.55 15 7.63 C 15.15 7.72 15.28 7.85 15.37 8 C 15.45 8.15 15.5 8.32 15.5 8.5 C 15.5 8.68 15.45 8.85 15.37 9 C 15.28 9.15 15.15 9.28 15 9.37 C 14.85 9.45 14.68 9.5 14.5 9.5 C 14.32 9.5 14.15 9.45 14 9.37 C 13.85 9.28 13.72 9.15 13.63 9 C 13.55 8.85 13.5 8.68 13.5 8.5 C 13.5 8.32 13.55 8.15 13.63 8 C 13.72 7.85 13.85 7.72 14 7.63 C 14.15 7.55 14.32 7.5 14.5 7.5 M 12.5 5 C 12.68 5 12.85 5.05 13 5.13 C 13.15 5.22 13.28 5.35 13.37 5.5 C 13.45 5.65 13.5 5.82 13.5 6 C 13.5 6.18 13.45 6.35 13.37 6.5 C 13.28 6.65 13.15 6.78 13 6.87 C 12.85 6.95 12.68 7 12.5 7 C 12.32 7 12.15 6.95 12 6.87 C 11.85 6.78 11.72 6.65 11.63 6.5 C 11.55 6.35 11.5 6.18 11.5 6 C 11.5 5.82 11.55 5.65 11.63 5.5 C 11.72 5.35 11.85 5.22 12 5.13 C 12.15 5.05 12.32 5 12.5 5 M 9.5 4.5 C 9.68 4.5 9.85 4.55 10 4.63 C 10.15 4.72 10.28 4.85 10.37 5 C 10.45 5.15 10.5 5.32 10.5 5.5 C 10.5 5.68 10.45 5.85 10.37 6 C 10.28 6.15 10.15 6.28 10 6.37 C 9.85 6.45 9.68 6.5 9.5 6.5 C 9.32 6.5 9.15 6.45 9 6.37 C 8.85 6.28 8.72 6.15 8.63 6 C 8.55 5.85 8.5 5.68 8.5 5.5 C 8.5 5.32 8.55 5.15 8.63 5 C 8.72 4.85 8.85 4.72 9 4.63 C 9.15 4.55 9.32 4.5 9.5 4.5",
            "grid", "M 7.5 11 C 8.33 11 9 11.67 9 12.5 L 9 16.5 C 9 17.33 8.33 18 7.5 18 L 3.5 18 C 3.24 18 2.98 17.93 2.75 17.8 C 2.52 17.67 2.33 17.48 2.2 17.25 C 2.07 17.02 2 16.76 2 16.5 L 2 12.5 C 2 11.67 2.67 11 3.5 11 Z M 16.5 11 C 17.33 11 18 11.67 18 12.5 L 18 16.5 C 18 17.33 17.33 18 16.5 18 L 12.5 18 C 12.24 18 11.98 17.93 11.75 17.8 C 11.52 17.67 11.33 17.48 11.2 17.25 C 11.07 17.02 11 16.76 11 16.5 L 11 12.5 C 11 11.67 11.67 11 12.5 11 Z M 7.5 12 L 3.5 12 C 3.41 12 3.33 12.02 3.25 12.07 C 3.17 12.11 3.11 12.17 3.07 12.25 C 3.02 12.33 3 12.41 3 12.5 L 3 16.5 C 3 16.78 3.22 17 3.5 17 L 7.5 17 C 7.59 17 7.67 16.98 7.75 16.93 C 7.83 16.89 7.89 16.83 7.93 16.75 C 7.98 16.67 8 16.59 8 16.5 L 8 12.5 C 8 12.41 7.98 12.33 7.93 12.25 C 7.89 12.17 7.83 12.11 7.75 12.07 C 7.67 12.02 7.59 12 7.5 12 M 16.5 12 L 12.5 12 C 12.41 12 12.33 12.02 12.25 12.07 C 12.17 12.11 12.11 12.17 12.07 12.25 C 12.02 12.33 12 12.41 12 12.5 L 12 16.5 C 12 16.78 12.22 17 12.5 17 L 16.5 17 C 16.59 17 16.67 16.98 16.75 16.93 C 16.83 16.89 16.89 16.83 16.93 16.75 C 16.98 16.67 17 16.59 17 16.5 L 17 12.5 C 17 12.41 16.98 12.33 16.93 12.25 C 16.89 12.17 16.83 12.11 16.75 12.07 C 16.67 12.02 16.59 12 16.5 12 M 7.5 2 C 8.33 2 9 2.67 9 3.5 L 9 7.5 C 9 8.33 8.33 9 7.5 9 L 3.5 9 C 3.24 9 2.98 8.93 2.75 8.8 C 2.52 8.67 2.33 8.48 2.2 8.25 C 2.07 8.02 2 7.76 2 7.5 L 2 3.5 C 2 2.67 2.67 2 3.5 2 Z M 16.5 2 C 17.33 2 18 2.67 18 3.5 L 18 7.5 C 18 8.33 17.33 9 16.5 9 L 12.5 9 C 12.24 9 11.98 8.93 11.75 8.8 C 11.52 8.67 11.33 8.48 11.2 8.25 C 11.07 8.02 11 7.76 11 7.5 L 11 3.5 C 11 2.67 11.67 2 12.5 2 Z M 7.5 3 L 3.5 3 C 3.41 3 3.33 3.02 3.25 3.07 C 3.17 3.11 3.11 3.17 3.07 3.25 C 3.02 3.33 3 3.41 3 3.5 L 3 7.5 C 3 7.78 3.22 8 3.5 8 L 7.5 8 C 7.59 8 7.67 7.98 7.75 7.93 C 7.83 7.89 7.89 7.83 7.93 7.75 C 7.98 7.67 8 7.59 8 7.5 L 8 3.5 C 8 3.41 7.98 3.33 7.93 3.25 C 7.89 3.17 7.83 3.11 7.75 3.07 C 7.67 3.02 7.59 3 7.5 3 M 16.5 3 L 12.5 3 C 12.41 3 12.33 3.02 12.25 3.07 C 12.17 3.11 12.11 3.17 12.07 3.25 C 12.02 3.33 12 3.41 12 3.5 L 12 7.5 C 12 7.78 12.22 8 12.5 8 L 16.5 8 C 16.59 8 16.67 7.98 16.75 7.93 C 16.83 7.89 16.89 7.83 16.93 7.75 C 16.98 7.67 17 7.59 17 7.5 L 17 3.5 C 17 3.41 16.98 3.33 16.93 3.25 C 16.89 3.17 16.83 3.11 16.75 3.07 C 16.67 3.02 16.59 3 16.5 3",
            "wrench", "M 9 6.5 C 9 5.75 9.19 5.01 9.55 4.35 C 9.91 3.69 10.43 3.13 11.06 2.72 C 11.69 2.31 12.41 2.07 13.16 2.01 C 13.91 1.96 14.66 2.09 15.35 2.4 C 15.42 2.43 15.49 2.48 15.53 2.55 C 15.58 2.61 15.62 2.68 15.63 2.76 C 15.65 2.84 15.64 2.92 15.62 3 C 15.6 3.07 15.56 3.14 15.5 3.2 L 13.2 5.5 L 14.5 6.8 L 16.8 4.5 C 16.86 4.44 16.93 4.4 17 4.38 C 17.08 4.36 17.16 4.35 17.24 4.37 C 17.32 4.38 17.39 4.42 17.45 4.47 C 17.52 4.51 17.57 4.58 17.6 4.65 C 17.91 5.34 18.04 6.09 17.99 6.84 C 17.93 7.59 17.69 8.31 17.28 8.94 C 16.87 9.57 16.31 10.09 15.65 10.45 C 14.99 10.81 14.25 11 13.5 11 C 13.13 10.99 12.76 10.95 12.4 10.86 L 6.03 17.31 C 5.74 17.59 5.38 17.79 4.98 17.88 C 4.59 17.98 4.18 17.98 3.79 17.87 C 3.4 17.77 3.04 17.57 2.76 17.28 C 2.47 17 2.26 16.65 2.14 16.26 C 2.03 15.87 2.02 15.46 2.11 15.07 C 2.2 14.67 2.39 14.31 2.66 14.01 L 9.08 7.36 C 9.03 7.08 9 6.79 9 6.5 M 13.5 3 C 12.96 3 12.44 3.12 11.95 3.36 C 11.47 3.59 11.05 3.94 10.72 4.36 C 10.4 4.78 10.17 5.28 10.06 5.8 C 9.96 6.33 9.97 6.87 10.11 7.39 C 10.13 7.47 10.13 7.56 10.11 7.64 C 10.09 7.72 10.05 7.8 9.99 7.86 L 3.38 14.7 C 3.23 14.87 3.12 15.08 3.08 15.31 C 3.03 15.53 3.04 15.76 3.1 15.98 C 3.17 16.2 3.29 16.4 3.45 16.57 C 3.62 16.73 3.82 16.84 4.04 16.9 C 4.26 16.97 4.5 16.97 4.72 16.92 C 4.94 16.86 5.15 16.75 5.32 16.6 L 11.89 9.94 C 11.93 9.9 11.98 9.86 12.04 9.84 C 12.1 9.81 12.16 9.8 12.22 9.8 C 12.28 9.79 12.34 9.8 12.4 9.82 C 12.87 9.98 13.36 10.03 13.85 9.98 C 14.34 9.93 14.82 9.78 15.24 9.54 C 15.67 9.29 16.04 8.96 16.33 8.56 C 16.62 8.17 16.83 7.71 16.93 7.23 C 17.03 6.75 17.03 6.25 16.93 5.77 L 14.85 7.84 C 14.79 7.9 14.71 7.94 14.63 7.97 C 14.54 7.99 14.46 7.99 14.37 7.97 C 14.29 7.94 14.21 7.9 14.15 7.84 L 12.15 5.84 C 12.09 5.78 12.05 5.7 12.02 5.62 C 12 5.53 12 5.45 12.02 5.36 C 12.05 5.28 12.09 5.2 12.15 5.14 L 14.22 3.06 C 13.98 3.02 13.74 3 13.5 3",
            "shield", "M 9.72 2.08 C 9.77 2.04 9.84 2.02 9.9 2 C 9.97 1.99 10.03 1.99 10.1 2 C 10.16 2.02 10.23 2.04 10.28 2.08 C 12.21 3.37 14.31 4.18 16.58 4.51 C 16.66 4.52 16.73 4.55 16.79 4.6 C 16.86 4.65 16.91 4.71 16.94 4.77 C 16.98 4.84 17 4.92 17 5 L 17 9.5 C 17 13.4 14.7 16.23 10.18 17.97 C 10.12 17.99 10.06 18 10 18 C 9.94 18 9.88 17.99 9.82 17.97 C 5.31 16.23 3 13.39 3 9.5 L 3 5 C 3 4.92 3.02 4.84 3.05 4.77 C 3.09 4.7 3.14 4.64 3.21 4.59 C 3.27 4.54 3.35 4.51 3.43 4.5 C 5.69 4.18 7.84 3.35 9.73 2.08 M 9.6 3.35 C 7.88 4.39 5.98 5.09 4 5.43 L 4 9.5 C 4 12.9 5.97 15.36 10 16.96 C 14.03 15.36 16 12.89 16 9.5 L 16 5.43 C 14.02 5.09 12.12 4.39 10.4 3.35 L 10 3.1 Z",
            "camera", "M 10 6 C 9.3 6 8.61 6.18 8 6.54 C 7.39 6.89 6.89 7.39 6.54 8 C 6.18 8.61 6 9.3 6 10 C 6 10.7 6.18 11.39 6.54 12 C 6.89 12.61 7.39 13.11 8 13.46 C 8.61 13.82 9.3 14 10 14 C 10.7 14 11.39 13.82 12 13.46 C 12.61 13.11 13.11 12.61 13.46 12 C 13.82 11.39 14 10.7 14 10 C 14 9.3 13.82 8.61 13.46 8 C 13.11 7.39 12.61 6.89 12 6.54 C 11.39 6.18 10.7 6 10 6 M 7 10 C 7 9.47 7.14 8.96 7.4 8.5 C 7.67 8.04 8.04 7.67 8.5 7.4 C 8.96 7.14 9.47 7 10 7 C 10.53 7 11.04 7.14 11.5 7.4 C 11.96 7.67 12.33 8.04 12.6 8.5 C 12.86 8.96 13 9.47 13 10 C 13 10.53 12.86 11.04 12.6 11.5 C 12.33 11.96 11.96 12.33 11.5 12.6 C 11.04 12.86 10.53 13 10 13 C 9.47 13 8.96 12.86 8.5 12.6 C 8.04 12.33 7.67 11.96 7.4 11.5 C 7.14 11.04 7 10.53 7 10 M 8.12 2 C 7.94 2 7.75 2.03 7.58 2.1 C 7.41 2.17 7.25 2.27 7.11 2.39 C 6.98 2.52 6.86 2.66 6.78 2.83 L 6.2 4 L 4.5 4 C 4.06 4 3.63 4.12 3.25 4.33 C 2.87 4.55 2.55 4.87 2.33 5.25 C 2.12 5.63 2 6.06 2 6.5 L 2 14.5 C 2 14.94 2.12 15.37 2.33 15.75 C 2.55 16.13 2.87 16.45 3.25 16.67 C 3.63 16.88 4.06 17 4.5 17 L 15.5 17 C 15.94 17 16.37 16.88 16.75 16.67 C 17.13 16.45 17.45 16.13 17.67 15.75 C 17.88 15.37 18 14.94 18 14.5 L 18 6.5 C 18 6.06 17.88 5.63 17.67 5.25 C 17.45 4.87 17.13 4.55 16.75 4.33 C 16.37 4.12 15.94 4 15.5 4 L 13.81 4 L 13.23 2.83 C 13.15 2.66 13.03 2.52 12.9 2.39 C 12.76 2.27 12.6 2.17 12.43 2.1 C 12.26 2.03 12.07 2 11.89 2 Z M 7.68 3.28 C 7.71 3.23 7.74 3.18 7.79 3.13 C 7.83 3.09 7.89 3.06 7.94 3.04 C 8 3.01 8.06 3 8.12 3 L 11.89 3 C 12.09 3 12.24 3.09 12.34 3.28 L 13.06 4.72 C 13.09 4.78 13.12 4.83 13.17 4.87 C 13.22 4.91 13.27 4.94 13.33 4.97 C 13.39 4.99 13.45 5 13.51 5 L 15.51 5 C 16.33 5 17.01 5.67 17.01 6.5 L 17.01 14.5 C 17.01 15.33 16.33 16 15.51 16 L 4.51 16 C 4.31 16 4.12 15.96 3.93 15.89 C 3.75 15.81 3.58 15.7 3.44 15.56 C 3.3 15.42 3.19 15.26 3.12 15.08 C 3.04 14.89 3 14.7 3 14.5 L 3 6.5 C 3 5.67 3.67 5 4.5 5 L 6.5 5 C 6.56 5 6.62 4.99 6.68 4.96 C 6.73 4.94 6.79 4.91 6.83 4.87 C 6.88 4.82 6.91 4.77 6.94 4.72 Z",
            "keyboard", "M 5 12.5 C 5 12.22 5.22 12 5.5 12 L 14.5 12 C 14.59 12 14.67 12.02 14.75 12.07 C 14.83 12.11 14.89 12.17 14.93 12.25 C 14.98 12.33 15 12.41 15 12.5 C 15 12.59 14.98 12.67 14.93 12.75 C 14.89 12.83 14.83 12.89 14.75 12.93 C 14.67 12.98 14.59 13 14.5 13 L 5.5 13 C 5.41 13 5.33 12.98 5.25 12.93 C 5.17 12.89 5.11 12.83 5.07 12.75 C 5.02 12.67 5 12.59 5 12.5 M 11.5 8 C 11.63 8 11.76 7.97 11.88 7.9 C 11.99 7.83 12.08 7.74 12.15 7.62 C 12.22 7.51 12.25 7.38 12.25 7.25 C 12.25 7.12 12.22 6.99 12.15 6.88 C 12.08 6.76 11.99 6.67 11.88 6.6 C 11.76 6.53 11.63 6.5 11.5 6.5 C 11.37 6.5 11.24 6.53 11.12 6.6 C 11.01 6.67 10.92 6.76 10.85 6.88 C 10.78 6.99 10.75 7.12 10.75 7.25 C 10.75 7.38 10.78 7.51 10.85 7.62 C 10.92 7.74 11.01 7.83 11.12 7.9 C 11.24 7.97 11.37 8 11.5 8 M 15.25 7.25 C 15.25 7.38 15.22 7.51 15.15 7.62 C 15.08 7.74 14.99 7.83 14.88 7.9 C 14.76 7.97 14.63 8 14.5 8 C 14.37 8 14.24 7.97 14.12 7.9 C 14.01 7.83 13.92 7.74 13.85 7.62 C 13.78 7.51 13.75 7.38 13.75 7.25 C 13.75 7.12 13.78 6.99 13.85 6.88 C 13.92 6.76 14.01 6.67 14.12 6.6 C 14.24 6.53 14.37 6.5 14.5 6.5 C 14.63 6.5 14.76 6.53 14.88 6.6 C 14.99 6.67 15.08 6.76 15.15 6.88 C 15.22 6.99 15.25 7.12 15.25 7.25 M 5.5 8 C 5.63 8 5.76 7.97 5.88 7.9 C 5.99 7.83 6.08 7.74 6.15 7.62 C 6.22 7.51 6.25 7.38 6.25 7.25 C 6.25 7.12 6.22 6.99 6.15 6.88 C 6.08 6.76 5.99 6.67 5.88 6.6 C 5.76 6.53 5.63 6.5 5.5 6.5 C 5.37 6.5 5.24 6.53 5.12 6.6 C 5.01 6.67 4.92 6.76 4.85 6.88 C 4.78 6.99 4.75 7.12 4.75 7.25 C 4.75 7.38 4.78 7.51 4.85 7.62 C 4.92 7.74 5.01 7.83 5.12 7.9 C 5.24 7.97 5.37 8 5.5 8 M 7.75 9.75 C 7.75 9.88 7.72 10.01 7.65 10.12 C 7.58 10.24 7.49 10.33 7.38 10.4 C 7.26 10.47 7.13 10.5 7 10.5 C 6.87 10.5 6.74 10.47 6.62 10.4 C 6.51 10.33 6.42 10.24 6.35 10.12 C 6.28 10.01 6.25 9.88 6.25 9.75 C 6.25 9.62 6.28 9.49 6.35 9.38 C 6.42 9.26 6.51 9.17 6.62 9.1 C 6.74 9.03 6.87 9 7 9 C 7.13 9 7.26 9.03 7.38 9.1 C 7.49 9.17 7.58 9.26 7.65 9.38 C 7.72 9.49 7.75 9.62 7.75 9.75 M 10 10.5 C 10.13 10.5 10.26 10.47 10.38 10.4 C 10.49 10.33 10.58 10.24 10.65 10.12 C 10.72 10.01 10.75 9.88 10.75 9.75 C 10.75 9.62 10.72 9.49 10.65 9.38 C 10.58 9.26 10.49 9.17 10.38 9.1 C 10.26 9.03 10.13 9 10 9 C 9.87 9 9.74 9.03 9.62 9.1 C 9.51 9.17 9.42 9.26 9.35 9.38 C 9.28 9.49 9.25 9.62 9.25 9.75 C 9.25 9.88 9.28 10.01 9.35 10.12 C 9.42 10.24 9.51 10.33 9.62 10.4 C 9.74 10.47 9.87 10.5 10 10.5 M 13.76 9.75 C 13.76 9.88 13.73 10.01 13.66 10.12 C 13.59 10.24 13.5 10.33 13.38 10.4 C 13.27 10.47 13.14 10.5 13.01 10.5 C 12.88 10.5 12.75 10.47 12.63 10.4 C 12.52 10.33 12.43 10.24 12.36 10.12 C 12.29 10.01 12.26 9.88 12.26 9.75 C 12.26 9.62 12.29 9.49 12.36 9.38 C 12.43 9.26 12.52 9.17 12.63 9.1 C 12.75 9.03 12.88 9 13.01 9 C 13.14 9 13.27 9.03 13.38 9.1 C 13.5 9.17 13.59 9.26 13.66 9.38 C 13.73 9.49 13.76 9.62 13.76 9.75 M 8.5 8 C 8.63 8 8.76 7.97 8.88 7.9 C 8.99 7.83 9.08 7.74 9.15 7.62 C 9.22 7.51 9.25 7.38 9.25 7.25 C 9.25 7.12 9.22 6.99 9.15 6.88 C 9.08 6.76 8.99 6.67 8.88 6.6 C 8.76 6.53 8.63 6.5 8.5 6.5 C 8.37 6.5 8.24 6.53 8.12 6.6 C 8.01 6.67 7.92 6.76 7.85 6.88 C 7.78 6.99 7.75 7.12 7.75 7.25 C 7.75 7.38 7.78 7.51 7.85 7.62 C 7.92 7.74 8.01 7.83 8.12 7.9 C 8.24 7.97 8.37 8 8.5 8 M 2 5.5 C 2 4.67 2.67 4 3.5 4 L 16.5 4 C 17.33 4 18 4.67 18 5.5 L 18 13.5 C 18 14.33 17.33 15 16.5 15 L 3.5 15 C 3.24 15 2.98 14.93 2.75 14.8 C 2.52 14.67 2.33 14.48 2.2 14.25 C 2.07 14.02 2 13.76 2 13.5 Z M 3.5 5 C 3.41 5 3.33 5.02 3.25 5.07 C 3.17 5.11 3.11 5.17 3.07 5.25 C 3.02 5.33 3 5.41 3 5.5 L 3 13.5 C 3 13.78 3.22 14 3.5 14 L 16.5 14 C 16.59 14 16.67 13.98 16.75 13.93 C 16.83 13.89 16.89 13.83 16.93 13.75 C 16.98 13.67 17 13.59 17 13.5 L 17 5.5 C 17 5.41 16.98 5.33 16.93 5.25 C 16.89 5.17 16.83 5.11 16.75 5.07 C 16.67 5.02 16.59 5 16.5 5 Z",
            "star", "M 9.1 2.9 C 9.17 2.77 9.26 2.65 9.38 2.55 C 9.49 2.46 9.63 2.39 9.78 2.36 C 9.92 2.33 10.08 2.33 10.22 2.36 C 10.37 2.39 10.51 2.46 10.62 2.55 C 10.74 2.65 10.83 2.77 10.9 2.9 L 12.83 6.81 L 17.14 7.44 C 17.29 7.46 17.43 7.52 17.55 7.6 C 17.67 7.68 17.78 7.79 17.85 7.92 C 17.93 8.04 17.98 8.19 17.99 8.33 C 18.01 8.48 17.99 8.63 17.94 8.77 C 17.89 8.91 17.81 9.04 17.7 9.14 L 14.58 12.19 L 15.31 16.49 C 15.33 16.64 15.33 16.79 15.28 16.93 C 15.24 17.07 15.17 17.2 15.07 17.32 C 14.98 17.43 14.85 17.51 14.72 17.57 C 14.58 17.63 14.43 17.66 14.29 17.65 C 14.14 17.65 13.99 17.61 13.86 17.54 L 10 15.51 L 6.14 17.54 C 6.01 17.61 5.86 17.65 5.71 17.65 C 5.57 17.66 5.42 17.63 5.28 17.57 C 5.15 17.51 5.02 17.43 4.93 17.32 C 4.83 17.2 4.76 17.07 4.72 16.93 C 4.67 16.79 4.67 16.64 4.69 16.49 L 5.43 12.19 L 2.3 9.14 C 2.19 9.04 2.11 8.91 2.06 8.77 C 2.01 8.63 1.99 8.48 2.01 8.33 C 2.02 8.19 2.07 8.04 2.15 7.92 C 2.22 7.79 2.33 7.68 2.45 7.6 C 2.57 7.52 2.71 7.46 2.86 7.44 L 7.17 6.81 Z M 10 3.34 L 8.07 7.25 C 8 7.4 7.89 7.52 7.76 7.62 C 7.63 7.71 7.48 7.78 7.32 7.8 L 3 8.43 L 6.12 11.47 C 6.24 11.58 6.33 11.72 6.38 11.88 C 6.43 12.03 6.45 12.2 6.42 12.36 L 5.67 16.66 L 9.54 14.63 C 9.68 14.55 9.84 14.52 10 14.52 C 10.17 14.52 10.33 14.55 10.47 14.63 L 14.33 16.66 L 13.59 12.36 C 13.56 12.2 13.57 12.03 13.62 11.88 C 13.67 11.72 13.76 11.58 13.88 11.47 L 17 8.43 L 12.68 7.8 C 12.52 7.78 12.37 7.71 12.24 7.62 C 12.11 7.52 12 7.4 11.93 7.25 Z",
            "star_on", "M 9.1 2.9 C 9.17 2.77 9.26 2.65 9.38 2.55 C 9.49 2.46 9.63 2.39 9.78 2.36 C 9.92 2.33 10.08 2.33 10.22 2.36 C 10.37 2.39 10.51 2.46 10.62 2.55 C 10.74 2.65 10.83 2.77 10.9 2.9 L 12.83 6.81 L 17.14 7.44 C 17.29 7.46 17.43 7.52 17.55 7.6 C 17.67 7.68 17.78 7.79 17.85 7.92 C 17.93 8.04 17.98 8.19 17.99 8.33 C 18.01 8.48 17.99 8.63 17.94 8.77 C 17.89 8.91 17.81 9.04 17.7 9.14 L 14.58 12.19 L 15.31 16.49 C 15.33 16.64 15.33 16.79 15.28 16.93 C 15.24 17.07 15.17 17.2 15.07 17.32 C 14.98 17.43 14.85 17.51 14.72 17.57 C 14.58 17.63 14.43 17.66 14.29 17.65 C 14.14 17.65 13.99 17.61 13.86 17.54 L 10 15.51 L 6.14 17.54 C 6.01 17.61 5.86 17.65 5.71 17.65 C 5.57 17.66 5.42 17.63 5.28 17.57 C 5.15 17.51 5.02 17.43 4.93 17.32 C 4.83 17.2 4.76 17.07 4.72 16.93 C 4.67 16.79 4.67 16.64 4.69 16.49 L 5.43 12.19 L 2.3 9.14 C 2.19 9.04 2.11 8.91 2.06 8.77 C 2.01 8.63 1.99 8.48 2.01 8.33 C 2.02 8.19 2.07 8.04 2.15 7.92 C 2.22 7.79 2.33 7.68 2.45 7.6 C 2.57 7.52 2.71 7.46 2.86 7.44 L 7.17 6.81 Z",
            "windows", "M 4.5 2 C 4.06 2 3.63 2.12 3.25 2.33 C 2.87 2.55 2.55 2.87 2.33 3.25 C 2.12 3.63 2 4.06 2 4.5 L 2 12.5 C 2 12.94 2.12 13.37 2.33 13.75 C 2.55 14.13 2.87 14.45 3.25 14.67 C 3.63 14.88 4.06 15 4.5 15 L 12.5 15 C 12.94 15 13.37 14.88 13.75 14.67 C 14.13 14.45 14.45 14.13 14.67 13.75 C 14.88 13.37 15 12.94 15 12.5 L 15 4.5 C 15 4.06 14.88 3.63 14.67 3.25 C 14.45 2.87 14.13 2.55 13.75 2.33 C 13.37 2.12 12.94 2 12.5 2 Z M 3 12.5 L 3 6 L 14 6 L 14 12.5 C 14 13.33 13.33 14 12.5 14 L 4.5 14 C 4.24 14 3.98 13.93 3.75 13.8 C 3.52 13.67 3.33 13.48 3.2 13.25 C 3.07 13.02 3 12.76 3 12.5 M 3 5 L 3 4.5 C 3 3.67 3.67 3 4.5 3 L 12.5 3 C 13.33 3 14 3.67 14 4.5 L 14 5 Z M 7.5 18 C 7.12 18 6.74 17.91 6.4 17.74 C 6.05 17.58 5.75 17.33 5.52 17.03 C 5.29 16.73 5.13 16.37 5.05 16 L 6.09 16 C 6.29 16.58 6.85 17 7.5 17 L 14 17 C 14.53 17 15.04 16.86 15.5 16.6 C 15.96 16.33 16.33 15.96 16.6 15.5 C 16.86 15.04 17 14.53 17 14 L 17 7.5 C 17 6.85 16.58 6.3 16 6.09 L 16 5.05 C 16.37 5.13 16.73 5.29 17.03 5.52 C 17.33 5.75 17.58 6.05 17.74 6.4 C 17.91 6.74 18 7.12 18 7.5 L 18 14 C 18 14.7 17.82 15.39 17.46 16 C 17.11 16.61 16.61 17.11 16 17.46 C 15.39 17.82 14.7 18 14 18 Z",
            "power", "M 10.5 2.5 C 10.5 2.41 10.48 2.33 10.43 2.25 C 10.39 2.17 10.33 2.11 10.25 2.07 C 10.17 2.02 10.09 2 10 2 C 9.91 2 9.83 2.02 9.75 2.07 C 9.67 2.11 9.61 2.17 9.57 2.25 C 9.52 2.33 9.5 2.41 9.5 2.5 L 9.5 8.5 C 9.5 8.59 9.52 8.67 9.57 8.75 C 9.61 8.83 9.67 8.89 9.75 8.93 C 9.83 8.98 9.91 9 10 9 C 10.09 9 10.17 8.98 10.25 8.93 C 10.33 8.89 10.39 8.83 10.43 8.75 C 10.48 8.67 10.5 8.59 10.5 8.5 Z M 13.74 4 C 13.67 3.96 13.6 3.94 13.53 3.93 C 13.45 3.93 13.38 3.94 13.31 3.97 C 13.24 4 13.17 4.04 13.12 4.09 C 13.07 4.15 13.03 4.22 13.01 4.29 C 12.99 4.36 12.98 4.44 12.99 4.51 C 13.01 4.59 13.03 4.66 13.08 4.72 C 13.12 4.78 13.17 4.83 13.24 4.87 C 14.14 5.39 14.9 6.11 15.46 6.98 C 16.02 7.86 16.37 8.85 16.47 9.88 C 16.56 10.91 16.42 11.95 16.03 12.92 C 15.65 13.88 15.04 14.73 14.25 15.41 C 13.47 16.09 12.54 16.57 11.53 16.82 C 10.52 17.06 9.47 17.06 8.46 16.82 C 7.45 16.57 6.52 16.09 5.74 15.41 C 4.95 14.73 4.34 13.88 3.96 12.92 C 3.57 11.95 3.43 10.91 3.52 9.88 C 3.62 8.85 3.97 7.86 4.53 6.98 C 5.09 6.11 5.85 5.39 6.75 4.87 C 6.82 4.83 6.87 4.78 6.91 4.72 C 6.96 4.66 6.98 4.59 7 4.51 C 7.01 4.44 7 4.36 6.98 4.29 C 6.96 4.22 6.92 4.15 6.87 4.09 C 6.82 4.04 6.75 4 6.68 3.97 C 6.61 3.94 6.54 3.93 6.46 3.93 C 6.39 3.94 6.32 3.96 6.25 4 C 5.21 4.6 4.34 5.43 3.69 6.44 C 3.04 7.45 2.65 8.59 2.53 9.78 C 2.42 10.97 2.59 12.17 3.04 13.28 C 3.48 14.39 4.18 15.38 5.09 16.16 C 5.99 16.95 7.07 17.5 8.23 17.78 C 9.39 18.07 10.61 18.07 11.77 17.78 C 12.93 17.5 14.01 16.95 14.91 16.16 C 15.82 15.38 16.52 14.39 16.96 13.28 C 17.41 12.17 17.58 10.97 17.47 9.78 C 17.35 8.59 16.96 7.45 16.31 6.44 C 15.66 5.43 14.79 4.6 13.75 4",
            "eye_off", "M 2.85 2.15 C 2.8 2.08 2.74 2.03 2.66 2 C 2.59 1.96 2.51 1.95 2.42 1.95 C 2.34 1.95 2.26 1.98 2.19 2.02 C 2.12 2.06 2.06 2.12 2.02 2.19 C 1.98 2.26 1.95 2.34 1.95 2.42 C 1.95 2.51 1.96 2.59 2 2.66 C 2.03 2.74 2.08 2.8 2.15 2.85 L 5.65 6.35 C 4.79 6.93 4.05 7.68 3.47 8.54 C 2.89 9.41 2.49 10.38 2.28 11.4 C 2.26 11.49 2.27 11.58 2.3 11.66 C 2.32 11.74 2.37 11.82 2.44 11.87 C 2.5 11.93 2.58 11.97 2.67 11.99 C 2.76 12.01 2.85 12 2.93 11.97 C 3.01 11.95 3.09 11.9 3.14 11.83 C 3.2 11.77 3.24 11.69 3.26 11.6 C 3.44 10.68 3.81 9.8 4.35 9.02 C 4.88 8.24 5.56 7.58 6.36 7.07 L 7.96 8.66 C 7.49 9 7.11 9.45 6.85 9.97 C 6.6 10.49 6.48 11.07 6.5 11.65 C 6.53 12.23 6.7 12.79 6.99 13.29 C 7.29 13.79 7.71 14.21 8.2 14.51 C 8.7 14.81 9.27 14.97 9.85 15 C 10.43 15.03 11 14.91 11.53 14.65 C 12.05 14.4 12.5 14.02 12.84 13.55 L 17.14 17.85 C 17.2 17.9 17.28 17.94 17.36 17.96 C 17.44 17.98 17.53 17.98 17.61 17.95 C 17.69 17.93 17.76 17.89 17.82 17.83 C 17.88 17.77 17.92 17.7 17.95 17.62 C 17.97 17.54 17.97 17.45 17.96 17.37 C 17.94 17.29 17.9 17.21 17.85 17.15 Z M 12.12 12.83 C 11.89 13.19 11.57 13.49 11.19 13.69 C 10.82 13.9 10.39 14 9.96 13.99 C 9.54 13.98 9.12 13.87 8.75 13.65 C 8.38 13.43 8.07 13.12 7.85 12.75 C 7.63 12.38 7.52 11.96 7.51 11.54 C 7.5 11.11 7.6 10.68 7.81 10.31 C 8.01 9.93 8.31 9.61 8.67 9.38 Z M 10.12 8 L 13.5 11.38 C 13.48 10.79 13.31 10.22 13.01 9.71 C 12.71 9.21 12.29 8.79 11.79 8.49 C 11.28 8.19 10.71 8.02 10.12 8 M 10 6 C 9.43 6 8.87 6.07 8.33 6.21 L 7.53 5.41 C 8.33 5.14 9.16 5.01 10 5 C 13.7 5 16.94 7.67 17.72 11.4 C 17.74 11.49 17.73 11.58 17.7 11.66 C 17.68 11.74 17.63 11.82 17.56 11.87 C 17.5 11.93 17.42 11.97 17.33 11.99 C 17.24 12.01 17.15 12 17.07 11.97 C 16.99 11.95 16.91 11.9 16.86 11.83 C 16.8 11.77 16.76 11.69 16.74 11.6 C 16.53 10.56 16.09 9.59 15.44 8.75 C 14.8 7.91 13.98 7.23 13.04 6.75 C 12.09 6.27 11.06 6.02 10 6",
            "close", "M 4.09 4.22 L 4.15 4.15 C 4.2 4.1 4.27 4.06 4.34 4.03 C 4.42 4.01 4.49 4 4.57 4.01 C 4.64 4.02 4.72 4.05 4.78 4.09 L 4.85 4.15 L 10 9.29 L 15.15 4.15 C 15.2 4.1 15.27 4.06 15.34 4.03 C 15.42 4.01 15.49 4 15.57 4.01 C 15.64 4.02 15.72 4.05 15.78 4.09 L 15.85 4.15 C 16.03 4.32 16.05 4.59 15.91 4.78 L 15.85 4.85 L 10.71 10 L 15.85 15.15 C 16.03 15.32 16.05 15.59 15.91 15.78 L 15.85 15.85 C 15.8 15.9 15.73 15.94 15.66 15.97 C 15.58 15.99 15.51 16 15.43 15.99 C 15.36 15.98 15.28 15.95 15.22 15.91 L 15.15 15.85 L 10 10.71 L 4.85 15.85 C 4.8 15.9 4.73 15.94 4.66 15.97 C 4.58 15.99 4.51 16 4.43 15.99 C 4.36 15.98 4.28 15.95 4.22 15.91 L 4.15 15.85 C 4.1 15.8 4.06 15.73 4.03 15.66 C 4.01 15.58 4 15.51 4.01 15.43 C 4.02 15.36 4.05 15.28 4.09 15.22 L 4.15 15.15 L 9.29 10 L 4.15 4.85 C 4.1 4.8 4.06 4.73 4.03 4.66 C 4.01 4.58 4 4.51 4.01 4.43 C 4.02 4.36 4.05 4.28 4.09 4.22 L 4.15 4.15 Z",
            "window", "M 6 3 C 5.47 3 4.96 3.14 4.5 3.4 C 4.04 3.67 3.67 4.04 3.4 4.5 C 3.14 4.96 3 5.47 3 6 L 3 14 C 3 14.53 3.14 15.04 3.4 15.5 C 3.67 15.96 4.04 16.33 4.5 16.6 C 4.96 16.86 5.47 17 6 17 L 14 17 C 14.53 17 15.04 16.86 15.5 16.6 C 15.96 16.33 16.33 15.96 16.6 15.5 C 16.86 15.04 17 14.53 17 14 L 17 6 C 17 5.47 16.86 4.96 16.6 4.5 C 16.33 4.04 15.96 3.67 15.5 3.4 C 15.04 3.14 14.53 3 14 3 Z M 4 6 C 4 4.9 4.9 4 6 4 L 14 4 C 14.35 4 14.7 4.09 15 4.27 C 15.3 4.44 15.56 4.7 15.73 5 C 15.91 5.3 16 5.65 16 6 Z M 4 7 L 16 7 L 16 14 C 16 14.35 15.91 14.7 15.73 15 C 15.56 15.3 15.3 15.56 15 15.73 C 14.7 15.91 14.35 16 14 16 L 6 16 C 5.65 16 5.3 15.91 5 15.73 C 4.7 15.56 4.44 15.3 4.27 15 C 4.09 14.7 4 14.35 4 14 Z",
            "ok", "M 10 2 C 11.4 2 12.78 2.37 14 3.07 C 15.22 3.77 16.23 4.78 16.93 6 C 17.63 7.22 18 8.6 18 10 C 18 11.4 17.63 12.78 16.93 14 C 16.23 15.22 15.22 16.23 14 16.93 C 12.78 17.63 11.4 18 10 18 C 8.6 18 7.22 17.63 6 16.93 C 4.78 16.23 3.77 15.22 3.07 14 C 2.37 12.78 2 11.4 2 10 C 2 8.6 2.37 7.22 3.07 6 C 3.77 4.78 4.78 3.77 6 3.07 C 7.22 2.37 8.6 2 10 2 M 10 3 C 8.77 3 7.56 3.32 6.5 3.94 C 5.44 4.55 4.55 5.44 3.94 6.5 C 3.32 7.56 3 8.77 3 10 C 3 11.23 3.32 12.44 3.94 13.5 C 4.55 14.56 5.44 15.45 6.5 16.06 C 7.56 16.68 8.77 17 10 17 C 11.23 17 12.44 16.68 13.5 16.06 C 14.56 15.45 15.45 14.56 16.06 13.5 C 16.68 12.44 17 11.23 17 10 C 17 8.77 16.68 7.56 16.06 6.5 C 15.45 5.44 14.56 4.55 13.5 3.94 C 12.44 3.32 11.23 3 10 3 M 13.36 7.65 C 13.53 7.82 13.56 8.09 13.42 8.28 L 13.36 8.35 L 9.36 12.35 C 9.31 12.41 9.24 12.45 9.17 12.48 C 9.09 12.5 9.01 12.51 8.94 12.5 C 8.86 12.49 8.78 12.46 8.72 12.42 L 8.65 12.36 L 6.65 10.36 C 6.59 10.3 6.55 10.23 6.53 10.15 C 6.5 10.07 6.5 9.99 6.51 9.91 C 6.53 9.83 6.57 9.75 6.62 9.69 C 6.67 9.63 6.74 9.58 6.81 9.55 C 6.89 9.51 6.97 9.5 7.05 9.51 C 7.13 9.52 7.21 9.54 7.28 9.59 L 7.35 9.65 L 9 11.3 L 12.65 7.65 C 12.85 7.45 13.16 7.45 13.35 7.65",
            "warn", "M 7.37 3.56 C 7.58 3.18 7.86 2.86 8.21 2.6 C 8.55 2.34 8.94 2.16 9.36 2.07 C 9.78 1.98 10.22 1.98 10.64 2.07 C 11.06 2.16 11.45 2.34 11.79 2.6 C 12.14 2.86 12.42 3.18 12.63 3.56 L 18.13 13.56 C 18.38 14.02 18.51 14.53 18.5 15.05 C 18.49 15.57 18.34 16.08 18.08 16.53 C 17.81 16.98 17.44 17.35 16.98 17.61 C 16.53 17.86 16.02 18 15.5 18 L 4.5 18 C 3.98 18 3.47 17.86 3.02 17.61 C 2.56 17.35 2.19 16.98 1.92 16.53 C 1.66 16.08 1.51 15.57 1.5 15.05 C 1.49 14.53 1.62 14.02 1.87 13.56 Z M 11.75 4.04 C 11.61 3.79 11.42 3.57 11.19 3.4 C 10.96 3.23 10.7 3.11 10.42 3.05 C 10.14 2.99 9.86 2.99 9.58 3.05 C 9.3 3.11 9.04 3.23 8.81 3.4 C 8.58 3.57 8.39 3.79 8.25 4.04 L 2.75 14.04 C 2.58 14.34 2.5 14.69 2.5 15.03 C 2.51 15.38 2.61 15.72 2.78 16.02 C 2.96 16.32 3.21 16.56 3.51 16.74 C 3.81 16.91 4.15 17 4.5 17 L 15.5 17 C 15.85 17 16.19 16.91 16.49 16.74 C 16.79 16.56 17.04 16.32 17.22 16.02 C 17.39 15.72 17.49 15.38 17.5 15.03 C 17.5 14.69 17.42 14.34 17.25 14.04 Z M 10 12.75 C 10.13 12.75 10.26 12.78 10.38 12.85 C 10.49 12.92 10.58 13.01 10.65 13.12 C 10.72 13.24 10.75 13.37 10.75 13.5 C 10.75 13.63 10.72 13.76 10.65 13.88 C 10.58 13.99 10.49 14.08 10.38 14.15 C 10.26 14.22 10.13 14.25 10 14.25 C 9.87 14.25 9.74 14.22 9.62 14.15 C 9.51 14.08 9.42 13.99 9.35 13.88 C 9.28 13.76 9.25 13.63 9.25 13.5 C 9.25 13.37 9.28 13.24 9.35 13.12 C 9.42 13.01 9.51 12.92 9.62 12.85 C 9.74 12.78 9.87 12.75 10 12.75 M 10 6.5 C 10.28 6.5 10.5 6.72 10.5 7 L 10.5 11 C 10.5 11.09 10.48 11.17 10.43 11.25 C 10.39 11.33 10.33 11.39 10.25 11.43 C 10.17 11.48 10.09 11.5 10 11.5 C 9.91 11.5 9.83 11.48 9.75 11.43 C 9.67 11.39 9.61 11.33 9.57 11.25 C 9.52 11.17 9.5 11.09 9.5 11 L 9.5 7 C 9.5 6.72 9.72 6.5 10 6.5"
        };

        static Dictionary<string, System.Drawing.Drawing2D.GraphicsPath> made;

        static System.Drawing.Drawing2D.GraphicsPath PathOf(string name)
        {
            if (made == null) made = new Dictionary<string, System.Drawing.Drawing2D.GraphicsPath>();
            System.Drawing.Drawing2D.GraphicsPath p;
            if (made.TryGetValue(name, out p)) return p;
            for (int i = 0; i + 1 < Data.Length; i += 2)
            {
                if (Data[i] != name) continue;
                p = new System.Drawing.Drawing2D.GraphicsPath(System.Drawing.Drawing2D.FillMode.Winding);
                string[] t = Data[i + 1].Split(' ');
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
                break;
            }
            made[name] = p;
            return p;
        }

        static float N(string s) { return float.Parse(s, System.Globalization.CultureInfo.InvariantCulture); }

        public static bool Has(string name) { return name != null && PathOf(name) != null; }

        // Draw one, centred in the box and as large as the box allows. False when there is no such picture.
        public static bool Draw(Graphics g, string name, Rectangle box, Color c)
        {
            System.Drawing.Drawing2D.GraphicsPath p = name == null ? null : PathOf(name);
            if (p == null) return false;
            float side = Math.Min(box.Width, box.Height), k = side / 20f;
            System.Drawing.Drawing2D.GraphicsState before = g.Save();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.TranslateTransform(box.X + (box.Width - side) / 2f, box.Y + (box.Height - side) / 2f);
            g.ScaleTransform(k, k);
            using (var b = new SolidBrush(c)) g.FillPath(b, p);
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

        // A picture beside the words: a name from Icons, or null for none.
        public string Icon { get { return icon; } set { icon = value; Invalidate(); } }

        int Pic { get { return Pal.S(16); } }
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
            Icons.Draw(e.Graphics, icon, new Rectangle(picX, (Height - Pic) / 2, Pic, Pic), ink);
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
                int pic = Pal.S(16);
                Icons.Draw(e.Graphics, tag.Substring(5), new Rectangle(Pal.S(6), (e.Item.Height - pic) / 2, pic, pic), e.Item.Enabled ? Pal.Fg : Pal.Muted);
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
        public class Tile { public Rectangle Px; public string Label = ""; public IntPtr Hwnd; public bool IsMain; public bool Empty; }

        public List<Rectangle> Monitors = new List<Rectangle>();
        public Rectangle Canvas;
        public List<Tile> Tiles = new List<Tile>();
        public bool EditMode;
        public int MainCount = 1;
        public double Aspect = 16.0 / 9.0;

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
                string txt = (t.IsMain ? (MainCount > 1 ? "MAIN " + (i + 1) : "MAIN") + "\n" : (i + 1) + "\n") + t.Label;
                TextRenderer.DrawText(g, txt, Font, tr, tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.WordBreak);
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
                int side = Pal.S(16), gap = Pal.S(5), words = TextRenderer.MeasureText(e.Graphics, name, Font, new Size(int.MaxValue, int.MaxValue), flat).Width;
                int x = r.X + Math.Max(2, (r.Width - side - gap - words) / 2);
                Icons.Draw(e.Graphics, pic, new Rectangle(x, r.Y + (r.Height - side) / 2 + 1, side, side), sel ? accent : muted);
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
        CheckBox startupBox, startMinBox, swapFocusBox;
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

        Drop sideBox, altPrefBox, aspectBox, monitorBox, methodBox;
        Button autoButton;
        string autoChoice = "";                  // what the automatic layout picked last time (for the status bar)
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

        public const string Version = "1.8";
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
                ClientSize = new Size(880, 760);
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
            var behavior = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Top, WrapContents = false };
            behavior.Controls.Add(autoBox); behavior.Controls.Add(focusBox); behavior.Controls.Add(topBox); behavior.Controls.Add(raidMinBox);
            behavior.Controls.Add(swapFocusBox); behavior.Controls.Add(startupBox); behavior.Controls.Add(startMinBox);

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

            clientHeader = new Label { Text = "Clients", Font = new Font("Segoe UI Semibold", 10.5F), AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0), ForeColor = Fg };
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
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            clientTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
            Pal.Scrollbars(clientTable);

            preview = new LayoutPreview { Dock = DockStyle.Top, Height = S(230), Margin = new Padding(0), Font = new Font("Segoe UI", 8F) };
            preview.SwapRequested += delegate(int a, int b) { SwapSlots(a, b); };
            preview.MainRequested += delegate(int a) { if (a < order.Count) MakeMain(order[a]); };
            preview.DeleteRequested += delegate(int a) { DeleteCustomSlot(a); };
            preview.SlotMainToggled += delegate(int a) { ToggleMainSlot(a); };
            preview.SlotsChanged += delegate { CustomSlotsEdited(); };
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
            SetEditUi(false);

            card.Controls.Add(clientTable); card.Controls.Add(editRow); card.Controls.Add(previewHint); card.Controls.Add(preview); card.Controls.Add(tools); card.Controls.Add(clientHeader);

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
                if (i < order.Count) { t.Hwnd = order[i]; t.Label = known[order[i]].Label; t.IsMain = i < MainCount; }
                else t.Empty = true;
                tiles.Add(t);
            }
            preview.Tiles = tiles;
            preview.Invalidate();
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

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RememberGoodBounds();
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
                var status = new Label { Text = st, AutoSize = false, Width = S(130), Height = S(26), TextAlign = ContentAlignment.MiddleLeft, ForeColor = sc, Margin = new Padding(0, S(4), S(4), S(4)) };
                Pal.Tip(status, "PID " + w.Pid + (w.ExeDir.Length > 0 ? "\n" + w.ExeDir : ""));
                clientTable.Controls.Add(status, 2, r);

                var btn = Flat(isMain ? "Main" : "Make main", isMain ? Card : Field, isMain ? Accent : Fg, null, isMain ? "star_on" : "star");
                btn.Tag = w.Hwnd; btn.Enabled = !isMain; btn.Margin = new Padding(0, S(3), 0, S(3)); btn.AutoSize = false; btn.Size = new Size(S(104), S(28));
                if (isMain) btn.OffInk = Accent;       // (the main's own button cannot be pressed; it still wears the main colour)
                btn.Click += delegate(object sndr, EventArgs e) { MakeMain((IntPtr)((Button)sndr).Tag); };
                clientTable.Controls.Add(btn, 3, r);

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
            cfg.Aspect = AspectKeys[Math.Max(0, aspectBox.SelectedIndex)];
            cfg.Monitor = Math.Max(0, monitorBox.SelectedIndex);
            cfg.Gap = (int)gapBox.Value;
            cfg.Mains = (int)mainsBox.Value;
            cfg.AutoApply = autoBox.Checked;
            cfg.Borderless = borderBox.Checked;
            cfg.FocusOnSwap = focusBox.Checked;
            cfg.AlwaysOnTop = topBox.Checked;
            cfg.CoverTaskbar = taskbarBox.Checked;
            cfg.ResizeMethod = Math.Max(0, methodBox.SelectedIndex);
            cfg.RaidMinimizeAlts = raidMinBox.Checked;
            cfg.StartMinimized = startMinBox.Checked;
            cfg.SwapOnFocus = swapFocusBox.Checked;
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
                var l = aspect > 0 ? PackCells(mainArea, m, aspect, g, 0, 0) : PackFree(mainArea, m, g);
                l.AddRange(aspect > 0 ? PackCells(altArea, n - m, aspect, g, 0, 0) : PackFree(altArea, n - m, g));
                autoChoice = "alts on monitor " + (cfg.AltMonitor + 1);
                return l;
            }
            string choice;
            List<Rectangle> slots = AutoLayout(n, Area(), cfg.Mains, aspect, cfg.Gap, cfg.MainSide, cfg.AltPref, out choice);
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
            var rects = new List<Rectangle>();
            if (k <= 0 || region.Width <= 0 || region.Height <= 0) return rects;
            int cols, rows, cw, ch;
            if (aspect <= 0)
            {
                cols = (int)Math.Ceiling(Math.Sqrt(k));
                rows = (int)Math.Ceiling(k / (double)cols);
                cw = (region.Width - gap * (cols - 1)) / cols;
                ch = (region.Height - gap * (rows - 1)) / rows;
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

        // Lay out `m` mains and `k` alts, all at `aspect`. Candidates:
        //   (a) two bands: mains on top (or left), alts flush against them in the rest;
        //   (b) a mains grid with empty cells, alts packed into the hole.
        // Every mains grid x alts grid at every main size is tried; the arrangement leaving
        // the least empty screen wins. Alts are never larger than mains and never smaller than
        // `minRatio` of a main's width; `lambda` adds a cost for alts under half a main, which
        // is how "balanced" trades a little empty space for bigger alts.
        static List<Rectangle> SolveBands(Rectangle area, int m, int k, double aspect, int gap, bool top, double minRatio, double lambda)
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
            var rects = new List<Rectangle>();
            if (k <= 0 || region.Width <= 0 || region.Height <= 0) return rects;
            int cols = 1; double bestDiff = double.MaxValue;
            for (int c = 1; c <= k; c++)
            {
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
        internal static List<Rectangle> AutoLayout(int n, Rectangle area, int mains, double aspect, int gap, string side, string altPref, out string chosen)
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
                if (k == 0) { chosen = "grid"; return PackFree(area, m, gap); }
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
                List<Rectangle> free = PackFree(big, m, gap);
                free.AddRange(PackFree(small, k, gap));
                if (fs == "right") MirrorX(free, area);
                if (fs == "bottom") MirrorY(free, area);
                chosen = DescribeLayout(false, fs, m);
                return free;
            }

            if (k == 0) { chosen = m == 1 ? "single window" : "grid"; return PackCells(area, m, aspect, gap, 0, 0); }

            // Automatic: on a tie, one main sits on the left; several mains sit side by side on top.
            string[] sides = side != "auto" ? new[] { side } : m == 1 ? new[] { "left", "top" } : new[] { "top", "left" };
            List<Rectangle> best = null; double bestScore = double.MaxValue; string bestSide = "left";
            foreach (string s in sides)
            {
                bool top = s == "top" || s == "bottom";
                for (int kind = 0; kind < 2; kind++)
                {
                    if (kind == 1 && m != 1) continue;                         // the L only makes sense around one main
                    List<Rectangle> r = kind == 0 ? SolveBands(area, m, k, aspect, gap, top, minRatio, lambda)
                                                  : LShape(area, k, aspect, gap);
                    if (r == null || r.Count < n) continue;
                    double score = LayoutScore(r, m, n, area, minRatio, lambda);
                    if (score < bestScore - 1) { bestScore = score; best = r; bestSide = s; chosen = DescribeLayout(kind == 1, s, m); }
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
                if (!alive.Contains(h)) known.Remove(h);

            order.RemoveAll(delegate(IntPtr h) { return !alive.Contains(h); });
            foreach (WowWindow w in found)
                if (!order.Contains(w.Hwnd) && !known[w.Hwnd].Ignored) order.Add(w.Hwnd);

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
                if (Native.IsIconic(w.Hwnd) || Native.IsZoomed(w.Hwnd)) Native.ShowWindow(w.Hwnd, Native.SW_RESTORE);
                if (w.SetBorderless(cfg.Borderless)) Native.CommitFrame(w.Hwnd);
                Rectangle target = rects[i];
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
                if (Native.IsWindow(order[i]) && Native.IsIconic(order[i])) Native.ShowWindow(order[i], Native.SW_RESTORE);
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
            for (int s = 0; s < MainCount && s < order.Count; s++)
            {
                int tick = known.ContainsKey(order[s]) ? known[order[s]].PromoteTick : 0;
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
            }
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
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (fgHook != IntPtr.Zero) { Native.UnhookWinEvent(fgHook); fgHook = IntPtr.Zero; }
            pollTimer.Stop();
            // Give borders back so clients aren't left frameless after we exit
            // (not when restarting into an update: the new copy takes over in a second).
            foreach (WowWindow w in known.Values)
            {
                if (updating || !w.HasOrigStyle || !Native.IsWindow(w.Hwnd)) continue;
                w.SetBorderless(false);
                Native.SetWindowPos(w.Hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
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
