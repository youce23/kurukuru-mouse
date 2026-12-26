using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class Settings
{
    private static readonly Dictionary<string, GestureAction> Defaults =
        new Dictionary<string, GestureAction>(StringComparer.OrdinalIgnoreCase)
    {
        { "L", GestureAction.Back },
        { "R", GestureAction.Forward },
        { "UD", GestureAction.Refresh },
        { "D", GestureAction.CloseTab },
        { "U", GestureAction.ParentFolder },
        { AppGestures.LeftThenRight, GestureAction.NewTab },
        { AppGestures.RightThenLeft, GestureAction.NewTab },
        { AppGestures.RightWheelUp, GestureAction.PreviousTab },
        { AppGestures.RightWheelDown, GestureAction.NextTab }
    };

    internal readonly Preferences Preferences;

    internal Settings(Preferences preferences) { Preferences = preferences; }

    internal bool Enabled { get { return Preferences.Enabled; } }
    internal bool CloseTaskButton { get { return Preferences.CloseTaskButton; } }
    internal bool DrawTrail { get { return Preferences.DrawTrail; } }
    internal int Distance { get { return Preferences.Distance; } }
    internal uint Timeout { get { return Preferences.Timeout; } }
    internal int TrailWidth { get { return Preferences.TrailWidth; } }
    internal System.Drawing.Color ValidTrailColor { get { return Preferences.ValidTrailColor; } }
    internal System.Drawing.Color InvalidTrailColor { get { return Preferences.InvalidTrailColor; } }
    internal static IEnumerable<string> DefaultGestures { get { return Defaults.Keys; } }

    internal static GestureCommand DefaultCommand(string gesture, GestureApp app)
    {
        if (app == GestureApp.Chrome && gesture == "U")
            return AppGestures.Find(GestureAction.ParentUrlPath, app);
        GestureAction action;
        return Defaults.TryGetValue(gesture, out action) ? AppGestures.Find(action, app) : null;
    }

    internal GestureCommand Command(string gesture, GestureApp app)
    {
        GestureAction action;
        var overrides = Preferences.OverridesFor(app);
        return overrides != null && overrides.TryGetValue(gesture, out action)
            ? AppGestures.Find(action, app) : DefaultCommand(gesture, app);
    }
}

internal sealed class Stroke
{
    internal string Directions { get; private set; }
    private Native.Point anchor;
    private readonly uint startedAt;

    internal Stroke(Native.Point origin, uint time)
    {
        anchor = origin;
        startedAt = time;
        Directions = "";
    }

    internal bool CanTrack(uint time, uint timeout)
    {
        return Directions.Length != 0 || Elapsed(time) <= timeout;
    }

    internal uint Elapsed(uint time)
    {
        return unchecked(time - startedAt);
    }

    internal bool OutsideDragArea(Native.Point point, Size area)
    {
        return Math.Abs(point.X - anchor.X) >= Math.Max(1, area.Width / 2) ||
            Math.Abs(point.Y - anchor.Y) >= Math.Max(1, area.Height / 2);
    }

    internal bool Move(Native.Point point, int threshold)
    {
        int dx = point.X - anchor.X;
        int dy = point.Y - anchor.Y;
        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < threshold) return false;
        anchor = point;
        char direction = Math.Abs(dx) >= Math.Abs(dy)
            ? (dx < 0 ? 'L' : 'R')
            : (dy < 0 ? 'U' : 'D');
        if (Directions.Length == 0 || Directions[Directions.Length - 1] != direction)
        {
            if (Directions.Length < 32) Directions += direction;
        }
        return true;
    }
}

internal static class Branding
{
    internal static Icon ApplicationIcon()
    {
        return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    }

    internal static Icon TrayIcon()
    {
        const string themeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        bool lightTaskbar = Equals(Registry.GetValue(themeKey, "SystemUsesLightTheme", 0), 1);
        string resource = lightTaskbar ? "Assets.TrayDark.ico" : "Assets.TrayLight.ico";
        using (Stream stream = typeof(Branding).Assembly.GetManifestResourceStream(resource))
        {
            return new Icon(stream, SystemInformation.SmallIconSize);
        }
    }
}

internal sealed class Tray : ApplicationContext
{
    private const int Move = 0x0200, LeftDown = 0x0201, LeftUp = 0x0202;
    private const int RightDown = 0x0204, RightUp = 0x0205, Wheel = 0x020A;
    private const int MiddleDown = 0x0207, MiddleUp = 0x0208;
    private readonly string path;
    private readonly Control dispatcher = new Control();
    private readonly GestureTrail trail = new GestureTrail();
    private readonly System.Windows.Forms.Timer rightDragTimer = new System.Windows.Forms.Timer();
    private readonly Size dragArea = SystemInformation.DragSize;
    private readonly NotifyIcon icon;
    private readonly Icon trayArtwork;
    private readonly ToolStripMenuItem pause;
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly Native.HookProc callback;
    private readonly IntPtr hook;
    private readonly RegisteredWaitHandle settingsWait;
    private PreferencesDialog settingsDialog;
    private Settings settings;
    private Settings activeSettings;
    private Stroke stroke;
    private IntPtr target;
    private IntPtr pressedTaskbar;
    private Native.Point middleOrigin;
    private GestureApp targetApp;
    private bool desktop, swallowLeft, usedChord, leftWasHeld, rightDragActive;
    private bool rightDragQueued;
    private bool waitForChord;
    private IntPtr desktopForeground;
    private int wheelRemainder;

    internal Tray(string path, Settings settings, EventWaitHandle showSettings)
    {
        this.path = path;
        this.settings = settings;
        dispatcher.CreateControl();
        rightDragTimer.Tick += (sender, args) => BeginRightDrag(unchecked((uint)Environment.TickCount));
        callback = OnMouse;
        hook = Native.Install(callback);
        pause = new ToolStripMenuItem("一時停止") { Checked = !settings.Enabled };
        pause.Click += (sender, args) =>
        {
            pause.Checked = !pause.Checked;
            if (pause.Checked) trail.End();
        };
        menu.Items.Add("設定…", null, (sender, args) => OpenPreferences());
        menu.Items.Add(pause);
        menu.Items.Add("設定を再読み込み", null, (sender, args) => Reload());
        menu.Items.Add("終了", null, (sender, args) => ExitThread());
        trayArtwork = Branding.TrayIcon();
        icon = new NotifyIcon
        {
            Icon = trayArtwork,
            Text = "くるくるマウス",
            ContextMenuStrip = menu,
            Visible = true
        };
        icon.MouseDoubleClick += (sender, args) =>
        {
            if (args.Button == MouseButtons.Left) OpenPreferences();
        };
        settingsWait = ThreadPool.RegisterWaitForSingleObject(showSettings, (state, timedOut) =>
        {
            try { dispatcher.BeginInvoke((MethodInvoker)OpenPreferences); }
            catch (InvalidOperationException) { }
        }, null, Timeout.Infinite, false);
    }

    internal static Settings LoadSettings(string path)
    {
        return new Settings(Preferences.Load(path));
    }

    private void OpenPreferences()
    {
        if (settingsDialog != null)
        {
            settingsDialog.Activate();
            return;
        }
        using (var dialog = new PreferencesDialog(settings))
        {
            settingsDialog = dialog;
            trail.End();
            try
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                Preferences preferences = dialog.ReadPreferences();
                preferences.Save(path);
                settings = new Settings(preferences);
            }
            catch (IOException error) { ShowError(error.Message); }
            catch (UnauthorizedAccessException error) { ShowError(error.Message); }
            finally { settingsDialog = null; }
        }
    }

    private void Reload()
    {
        try
        {
            settings = LoadSettings(path);
            pause.Checked = !settings.Enabled;
            trail.End();
        }
        catch (IOException error) { ShowError(error.Message); }
        catch (UnauthorizedAccessException error) { ShowError(error.Message); }
    }

    internal static void ShowError(string message)
    {
        MessageBox.Show(message, "くるくるマウス", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    protected override void ExitThreadCore()
    {
        Native.UnhookWindowsHookEx(hook);
        rightDragTimer.Dispose();
        if (rightDragActive) Native.SendRightButton(false);
        settingsWait.Unregister(null);
        trail.Dispose();
        icon.Visible = false;
        icon.Dispose();
        trayArtwork.Dispose();
        menu.Dispose();
        dispatcher.Dispose();
        base.ExitThreadCore();
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code == 0)
        {
            var mouse = (Native.MouseData)Marshal.PtrToStructure(data, typeof(Native.MouseData));
            if ((mouse.Flags & 1) == 0 && Handle(message.ToInt32(), mouse)) return new IntPtr(1);
        }
        return Native.CallNextHookEx(hook, code, message, data);
    }

    private bool Handle(int message, Native.MouseData mouse)
    {
        if (message == MiddleDown && settings.CloseTaskButton && !pause.Checked &&
            settingsDialog == null && stroke == null && !Native.ModifiersHeld())
        {
            IntPtr bar = Native.RootAt(mouse.Location);
            string windowClass = Native.ClassName(bar);
            if (windowClass == "Shell_TrayWnd" || windowClass == "Shell_SecondaryTrayWnd")
            {
                pressedTaskbar = bar;
                middleOrigin = mouse.Location;
                return true;
            }
        }
        if (message == MiddleUp && pressedTaskbar != IntPtr.Zero)
        {
            IntPtr bar = pressedTaskbar;
            pressedTaskbar = IntPtr.Zero;
            if (Taskbar.AtSamePosition(middleOrigin, mouse.Location) &&
                Native.RootAt(mouse.Location) == bar)
            {
                if (!pause.Checked && settings.CloseTaskButton) Taskbar.QueueClick(bar, mouse.Location);
                else dispatcher.BeginInvoke((MethodInvoker)Native.ClickMiddle);
            }
            return true;
        }
        if (message == LeftUp && swallowLeft)
        {
            swallowLeft = false;
            return true;
        }
        if (message == RightUp && rightDragActive)
        {
            rightDragActive = false;
            return false;
        }
        if (message == RightDown)
        {
            if (pause.Checked || settingsDialog != null || Native.ModifiersHeld()) return false;
            IntPtr window = Native.RootAt(mouse.Location);
            if (window == IntPtr.Zero) return false;
            IntPtr foreground = Native.GetForegroundWindow();
            desktop = Native.IsDesktop(window);
            if (desktop)
            {
                if (!settings.Preferences.HasDesktopActions) return false;
                desktopForeground = foreground;
                targetApp = GestureApp.OtherBrowser;
            }
            else if (window != foreground || !Native.Supports(window, out targetApp))
            {
                return false;
            }
            leftWasHeld = Native.KeyHeld(Keys.LButton);
            if (leftWasHeld && !HasBinding(settings, AppGestures.LeftThenRight)) return false;
            target = window;
            activeSettings = settings;
            stroke = new Stroke(mouse.Location, mouse.Time);
            bool wheelAvailable = !desktop &&
                (HasBinding(activeSettings, AppGestures.RightWheelUp) ||
                HasBinding(activeSettings, AppGestures.RightWheelDown));
            waitForChord = !leftWasHeld &&
                (wheelAvailable || HasBinding(activeSettings, AppGestures.RightThenLeft));
            if (!leftWasHeld)
            {
                trail.Begin(mouse.Location, desktop ? foreground : target, activeSettings);
                // Keep button and wheel chords available until the pointer starts a drag.
                if (!waitForChord)
                {
                    rightDragTimer.Interval = (int)activeSettings.Timeout + 1;
                    rightDragTimer.Start();
                }
            }
            usedChord = false;
            wheelRemainder = 0;
            return true;
        }
        if (stroke == null) return false;
        bool canTrack = usedChord || leftWasHeld || stroke.CanTrack(mouse.Time, activeSettings.Timeout);
        if (message == Move && !usedChord && !leftWasHeld)
        {
            if (!canTrack)
            {
                if (!waitForChord || stroke.OutsideDragArea(mouse.Location, dragArea)) QueueRightDrag();
                return false;
            }
            stroke.Move(mouse.Location, activeSettings.Distance);
            if (stroke.Directions.Length != 0) rightDragTimer.Stop();
            if (activeSettings.DrawTrail)
                trail.Add(mouse.Location, stroke.Directions.Length > 0,
                    HasBinding(activeSettings, stroke.Directions));
        }
        if (message == RightUp)
        {
            rightDragTimer.Stop();
            trail.End();
            if (!usedChord)
            {
                string gesture = leftWasHeld ? AppGestures.LeftThenRight : stroke.Directions;
                if (gesture.Length == 0 || HasBinding(activeSettings, gesture))
                    QueueInput(mouse.Location, gesture);
            }
            stroke = null;
            return true;
        }
        if (leftWasHeld || stroke.Directions.Length != 0 || rightDragQueued) return false;
        if (message == Wheel && !desktop) return HandleWheel(mouse);
        if (message == LeftDown && IsTarget(target, mouse.Location, desktop, desktopForeground) &&
            !Native.ModifiersHeld() && HasBinding(activeSettings, AppGestures.RightThenLeft))
        {
            usedChord = true;
            rightDragTimer.Stop();
            trail.End();
            swallowLeft = true;
            QueueInput(mouse.Location, AppGestures.RightThenLeft);
            return true;
        }
        return false;
    }

    private bool HandleWheel(Native.MouseData mouse)
    {
        int delta = unchecked((short)(mouse.ButtonData >> 16));
        if (delta == 0) return false;
        string gesture = delta > 0 ? AppGestures.RightWheelUp : AppGestures.RightWheelDown;
        if (!HasBinding(activeSettings, gesture) || !IsTarget(target, mouse.Location, false, IntPtr.Zero) ||
            Native.ModifiersHeld()) return false;
        usedChord = true;
        rightDragTimer.Stop();
        trail.End();
        if (Math.Sign(wheelRemainder) != Math.Sign(delta)) wheelRemainder = 0;
        wheelRemainder += delta;
        while (Math.Abs(wheelRemainder) >= 120)
        {
            QueueInput(mouse.Location, gesture);
            wheelRemainder -= Math.Sign(wheelRemainder) * 120;
        }
        return true;
    }

    private void QueueRightDrag()
    {
        if (rightDragQueued) return;
        rightDragQueued = true;
        Stroke pendingStroke = stroke;
        dispatcher.BeginInvoke((MethodInvoker)delegate
        {
            rightDragQueued = false;
            if (stroke == pendingStroke) BeginRightDrag(unchecked((uint)Environment.TickCount));
        });
    }

    private void BeginRightDrag(uint time)
    {
        rightDragTimer.Stop();
        if (stroke == null || usedChord || leftWasHeld || stroke.Directions.Length != 0) return;

        uint elapsed = stroke.Elapsed(time);
        if (elapsed <= activeSettings.Timeout)
        {
            rightDragTimer.Interval = (int)(activeSettings.Timeout - elapsed + 1);
            rightDragTimer.Start();
            return;
        }

        Native.Point cursor;
        if (!Native.GetCursorPos(out cursor) || !IsTarget(target, cursor, desktop, desktopForeground)) return;
        Stroke pendingStroke = stroke;
        rightDragActive = true;
        stroke = null;
        if (!Native.SendRightButton(true))
        {
            if (rightDragActive)
            {
                rightDragActive = false;
                stroke = pendingStroke;
            }
            return;
        }
        trail.End();
    }

    private bool HasBinding(Settings config, string gesture)
    {
        return desktop ? config.Preferences.ActionFor(gesture) != DesktopAction.None :
            config.Command(gesture, targetApp) != null;
    }

    private static bool IsTarget(IntPtr window, Native.Point point, bool onDesktop, IntPtr previousForeground)
    {
        if (Native.RootAt(point) != window) return false;
        IntPtr foreground = Native.GetForegroundWindow();
        return onDesktop
            ? foreground == previousForeground || Native.IsDesktop(foreground)
            : foreground == window;
    }

    private void QueueInput(Native.Point point, string gesture)
    {
        IntPtr window = target;
        bool onDesktop = desktop;
        IntPtr previousForeground = desktopForeground;
        DesktopAction action = onDesktop ? activeSettings.Preferences.ActionFor(gesture) : DesktopAction.None;
        GestureApp app = targetApp;
        GestureCommand command = onDesktop ? null : activeSettings.Command(gesture, app);
        dispatcher.BeginInvoke((MethodInvoker)delegate
        {
            Native.Point cursor;
            if (!IsTarget(window, point, onDesktop, previousForeground) || !Native.GetCursorPos(out cursor) ||
                Native.RootAt(cursor) != window) return;
            if (gesture.Length == 0)
            {
                Native.ClickRight();
            }
            else if (!pause.Checked && settingsDialog == null && !Native.ModifiersHeld())
            {
                if (command != null)
                {
                    if (command.Action == GestureAction.ParentUrlPath) ChromeParent.Open(window);
                    else if (command.Action == GestureAction.NewTab && app == GestureApp.Explorer)
                        TabActions.DuplicateExplorerTab(window);
                    else if (command.Action == GestureAction.CloseTabsLeft || command.Action == GestureAction.CloseTabsRight)
                        TabActions.Close(window, app, command.Action == GestureAction.CloseTabsRight);
                    else Native.Press(command.Keys);
                }
                if (action != DesktopAction.None)
                {
                    try { DesktopActions.Run(action); }
                    catch (Win32Exception error) { ShowError(error.Message); }
                    catch (System.Reflection.TargetInvocationException error)
                    {
                        ShowError(error.InnerException == null ? error.Message : error.InnerException.Message);
                    }
                    catch (COMException error) { ShowError(error.Message); }
                }
            }
        });
    }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseData
    {
        internal Point Location;
        internal uint ButtonData, Flags, Time;
        internal UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X, Y;
        internal uint ButtonData, Flags, Time;
        internal UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput
    {
        internal ushort VirtualKey, ScanCode;
        internal uint Flags, Time;
        internal UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal MouseInput Mouse;
        [FieldOffset(0)] internal KeyInput Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputData Data;
    }

    internal delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int kind, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string module);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flag);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int maximum);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(IntPtr token, int type, out int value, int size, out int needed);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] input, int size);

    [DllImport("user32.dll")]
    internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    internal static IntPtr Install(HookProc callback)
    {
        IntPtr handle = SetWindowsHookExW(14, callback, GetModuleHandle(null), 0);
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        return handle;
    }

    internal static IntPtr RootAt(Point point)
    {
        return GetAncestor(WindowFromPoint(point), 2);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string windowClass, string title);

    internal static bool IsDesktop(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        IntPtr shell = GetShellWindow();
        if (window == shell) return true;
        string windowClass = ClassName(window);
        if (shell == IntPtr.Zero || (windowClass != "Progman" && windowClass != "WorkerW")) return false;
        uint shellProcess, windowProcess;
        GetWindowThreadProcessId(shell, out shellProcess);
        GetWindowThreadProcessId(window, out windowProcess);
        return shellProcess != 0 && shellProcess == windowProcess &&
            FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;
    }

    internal static bool KeyHeld(Keys key) { return GetAsyncKeyState((int)key) < 0; }

    internal static bool ModifiersHeld()
    {
        return KeyHeld(Keys.ShiftKey) || KeyHeld(Keys.ControlKey) || KeyHeld(Keys.Menu) ||
            KeyHeld(Keys.LWin) || KeyHeld(Keys.RWin) || GetSystemMetrics(23) != 0;
    }

    internal static string ClassName(IntPtr window)
    {
        var name = new StringBuilder(64);
        if (window != IntPtr.Zero) GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    internal static bool Supports(IntPtr window, out GestureApp app)
    {
        app = GestureApp.OtherBrowser;
        string windowClass = ClassName(window);
        bool explorer = windowClass == "CabinetWClass";
        bool chromium = windowClass.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
        if (!explorer && !chromium && windowClass != "MozillaWindowClass") return false;
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        if (pid == 0) return false;
        switch (StandardProcessName(pid))
        {
            case "explorer.exe":
                app = GestureApp.Explorer;
                return explorer;
            case "chrome.exe":
                app = GestureApp.Chrome;
                return chromium;
            case "msedge.exe": return chromium;
            case "firefox.exe": return windowClass == "MozillaWindowClass";
            default: return false;
        }
    }

    private static string StandardProcessName(uint pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            IntPtr token;
            if (!OpenProcessToken(process, 8, out token)) return null;
            try
            {
                int elevated, required;
                if (!GetTokenInformation(token, 20, out elevated, sizeof(int), out required) || elevated != 0)
                    return null;
            }
            finally { CloseHandle(token); }
            var path = new StringBuilder(1024);
            int size = path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref size)
                ? Path.GetFileName(path.ToString()).ToLowerInvariant()
                : null;
        }
        finally { CloseHandle(process); }
    }

    internal static bool MatchesApplication(IntPtr window, string appId, string executable)
    {
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        IntPtr process = pid == 0 ? IntPtr.Zero : OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            var name = new StringBuilder(1024);
            int length = name.Capacity;
            if (appId.IndexOf('!') >= 0 && GetApplicationUserModelId(process, ref length, name) == 0 &&
                string.Equals(appId, name.ToString(), StringComparison.OrdinalIgnoreCase)) return true;
            if (executable == null) return false;
            name.Clear();
            length = name.Capacity;
            return QueryFullProcessImageName(process, 0, name, ref length) &&
                string.Equals(executable, name.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(process); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);

    internal static void ClickRight() { ClickMouse(0x0008, 0x0010); }

    internal static bool SendRightButton(bool down)
    {
        var events = new Input[1];
        events[0].Data.Mouse.Flags = down ? 0x0008U : 0x0010U;
        return SendInput(1, events, Marshal.SizeOf(typeof(Input))) == 1;
    }

    internal static void ClickMiddle() { ClickMouse(0x0020, 0x0040); }

    private static void ClickMouse(uint down, uint up)
    {
        var events = new Input[2];
        events[0].Data.Mouse.Flags = down;
        events[1].Data.Mouse.Flags = up;
        SendInput((uint)events.Length, events, Marshal.SizeOf(typeof(Input)));
    }

    internal static int WindowProcessId(IntPtr window)
    {
        uint process;
        GetWindowThreadProcessId(window, out process);
        return (int)process;
    }

    internal static void Press(Keys[] keys)
    {
        var events = new Input[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            uint extended = keys[i] == Keys.Left || keys[i] == Keys.Right || keys[i] == Keys.Up ? 1U : 0U;
            int reverse = events.Length - i - 1;
            events[i].Type = events[reverse].Type = 1;
            events[i].Data.Key.VirtualKey = events[reverse].Data.Key.VirtualKey = (ushort)keys[i];
            events[i].Data.Key.Flags = extended;
            events[reverse].Data.Key.Flags = extended | 2;
        }
        SendInput((uint)events.Length, events, Marshal.SizeOf(typeof(Input)));
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool openSettings = args.Length == 1 && args[0] == "--settings";
        if (args.Length != 0 && !openSettings)
        {
            Tray.ShowError("設定画面を開くには --settings を指定してください。");
            return 1;
        }
        string config = Preferences.PortablePath();

        bool first;
        using (var showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\WheelGestures.ShowSettings"))
        using (var mutex = new Mutex(true, @"Local\WheelGestures", out first))
        {
            if (!first)
            {
                showSettings.Set();
                return 0;
            }
            try
            {
                using (Process current = Process.GetCurrentProcess())
                {
                    foreach (Process original in Process.GetProcessesByName("Kazaguru"))
                    {
                        using (original)
                        {
                            if (original.SessionId == current.SessionId)
                            {
                                Tray.ShowError("かざぐるマウスを終了してから、くるくるマウスを起動してください。");
                                return 1;
                            }
                        }
                    }
                }
                Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); // Per-monitor v2
                Application.EnableVisualStyles();
                var tray = new Tray(config, Tray.LoadSettings(config), showSettings);
                if (openSettings) showSettings.Set();
                Application.Run(tray);
                return 0;
            }
            catch (IOException error) { Tray.ShowError(error.Message); }
            catch (UnauthorizedAccessException error) { Tray.ShowError(error.Message); }
            catch (Win32Exception error) { Tray.ShowError(error.Message); }
            return 1;
        }
    }
}
