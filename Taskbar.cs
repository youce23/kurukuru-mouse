using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static class Taskbar
{
    private const string ButtonClass = "Taskbar.TaskListButtonAutomationPeer";
    private const string AppIdPrefix = "Appid: ";
    private const int NameProperty = 30005, AutomationIdProperty = 30011, ClassProperty = 30012;
    private static readonly Regex SingleWindow = new Regex(
        @"(?: - |、)1\s*(?:個の実行中ウィンドウ|running window)(?!s\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Guid PropertyStoreInterface = new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
    private static readonly Guid AppModelProperties = new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3");
    private static int pending;

    internal static void QueueClick(IntPtr bar, Native.Point point)
    {
        if (Interlocked.Exchange(ref pending, 1) != 0) return;
        // Thread-pool threads are MTA. Shell accessibility can block, so keep it off the hook thread.
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (!CursorAtClick(bar, point)) return;
                IntPtr window = Resolve(point);
                if (window != IntPtr.Zero && CursorAtClick(bar, point))
                {
                    if (IsWindowVisible(window) && IsWindowEnabled(window) &&
                        PostMessage(window, 0x0112, new IntPtr(0xF060), IntPtr.Zero)) return;
                }
                if (CursorAtClick(bar, point)) Native.ClickMiddle();
            }
            finally { Interlocked.Exchange(ref pending, 0); }
        });
    }

    private static bool CursorAtClick(IntPtr bar, Native.Point point)
    {
        Native.Point cursor;
        return Native.GetCursorPos(out cursor) && AtSamePosition(point, cursor) &&
            Native.RootAt(cursor) == bar && !Native.ModifiersHeld();
    }

    internal static bool AtSamePosition(Native.Point first, Native.Point second)
    {
        return Math.Abs(first.X - second.X) <= 4 && Math.Abs(first.Y - second.Y) <= 4;
    }

    private static IntPtr Resolve(Native.Point point)
    {
        UiAutomation automation = null;
        UiElement button = null;
        try
        {
            automation = WindowsAccessibility.Create();
            button = automation.ElementFromPoint(point);
            if (button == null || !string.Equals(button.GetProperty(ClassProperty) as string, ButtonClass))
                return IntPtr.Zero;
            string id = button.GetProperty(AutomationIdProperty) as string;
            string name = button.GetProperty(NameProperty) as string;
            if (id == null || !id.StartsWith(AppIdPrefix, StringComparison.Ordinal) ||
                name == null || !SingleWindow.IsMatch(name)) return IntPtr.Zero;
            return FindUniqueWindow(id.Substring(AppIdPrefix.Length));
        }
        catch (COMException) { return IntPtr.Zero; }
        catch (InvalidCastException) { return IntPtr.Zero; }
        finally
        {
            if (button != null) Marshal.ReleaseComObject(button);
            if (automation != null) Marshal.ReleaseComObject(automation);
        }
    }

    private static IntPtr FindUniqueWindow(string appId)
    {
        string exe = ExpandExecutableId(appId);
        var matches = new List<IntPtr>();
        EnumWindows(delegate(IntPtr window, IntPtr unused)
        {
            if (IsTaskWindow(window) && Matches(window, appId, exe)) matches.Add(window);
            return matches.Count < 2;
        }, IntPtr.Zero);
        return matches.Count == 1 ? matches[0] : IntPtr.Zero;
    }

    private static bool IsTaskWindow(IntPtr window)
    {
        const int ExtendedStyle = -20;
        const long ToolWindow = 0x80, AppWindow = 0x40000, NoActivate = 0x08000000;
        if (!IsWindowVisible(window) || GetWindowTextLength(window) == 0) return false;
        long style = GetWindowLongPtr(window, ExtendedStyle).ToInt64();
        if ((style & AppWindow) == 0 &&
            ((style & (ToolWindow | NoActivate)) != 0 || GetWindow(window, 4) != IntPtr.Zero))
            return false;
        int cloaked;
        return DwmGetWindowAttribute(window, 14, out cloaked, sizeof(int)) == 0 && cloaked == 0;
    }

    private static bool Matches(IntPtr window, string appId, string exe)
    {
        string windowId = WindowAppId(window);
        if (!string.IsNullOrEmpty(windowId))
            return string.Equals(appId, windowId, StringComparison.OrdinalIgnoreCase);

        if (string.Equals(appId, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
        {
            string windowClass = Native.ClassName(window);
            if (windowClass != "CabinetWClass" && windowClass != "ExploreWClass") return false;
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        }
        return Native.MatchesApplication(window, appId, exe);
    }

    private static string ExpandExecutableId(string id)
    {
        if (!id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        if (id.Length > 39 && id[0] == '{' && id[38] == '\\')
        {
            Guid folder;
            if (!Guid.TryParse(id.Substring(0, 38), out folder)) return null;
            IntPtr path;
            if (SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out path) != 0) return null;
            try { return Path.Combine(Marshal.PtrToStringUni(path), id.Substring(39)); }
            finally { Marshal.FreeCoTaskMem(path); }
        }
        return Path.IsPathRooted(id) ? id : null;
    }

    private static string WindowAppId(IntPtr window)
    {
        Guid iid = PropertyStoreInterface;
        PropertyStore store;
        if (SHGetPropertyStoreForWindow(window, ref iid, out store) != 0) return null;
        try
        {
            var key = new PropertyKey { Format = AppModelProperties, Id = 5 };
            PropertyValue value;
            if (store.GetValue(ref key, out value) != 0) return null;
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { internal Guid Format; internal uint Id; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal IntPtr Pointer;
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface PropertyStore
    {
        void GetCount();
        void GetAt();
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
    }

    private delegate bool EnumProc(IntPtr window, IntPtr value);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr value);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid, out PropertyStore store);
    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropertyValue value);
}
