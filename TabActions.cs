using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class TabActions
{
    private const int Children = 2, Descendants = 4;
    private const int AutomationId = 30011, ControlType = 30003, Name = 30005;
    private const int IsSelected = 30079, InvokePattern = 10000, SelectionItemPattern = 10010;
    private const int Tab = 50018, TabItem = 50019, Button = 50000;
    private static readonly Keys[] NewTab = { Keys.ControlKey, Keys.T };
    private static int busy;
    private static int duplicating;

    internal static void DuplicateExplorerTab(IntPtr window)
    {
        if (Interlocked.Exchange(ref duplicating, 1) != 0) return;
        var worker = new Thread(delegate()
        {
            object shell = null, windows = null;
            try
            {
                if (!IsForeground(window)) return;
                var existing = new HashSet<IntPtr>();
                IntPtr original = Native.FindWindowEx(window, IntPtr.Zero, "ShellTabWindowClass", null);
                for (IntPtr tab = original; tab != IntPtr.Zero;
                    tab = Native.FindWindowEx(window, tab, "ShellTabWindowClass", null)) existing.Add(tab);

                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
                windows = ((dynamic)shell).Windows();
                object browser = FindExplorerBrowser(windows, window, original);
                string location = null;
                if (browser != null)
                {
                    try { location = ((dynamic)browser).LocationURL as string; }
                    finally { Marshal.ReleaseComObject(browser); }
                }

                if (!IsForeground(window) ||
                    Native.FindWindowEx(window, IntPtr.Zero, "ShellTabWindowClass", null) != original) return;
                Native.Press(NewTab);
                Uri folder;
                if (!Uri.TryCreate(location, UriKind.Absolute, out folder) || !folder.IsFile) return;

                for (int attempt = 0; attempt < 40 && IsForeground(window); attempt++)
                {
                    IntPtr current = Native.FindWindowEx(window, IntPtr.Zero, "ShellTabWindowClass", null);
                    if (current != IntPtr.Zero && !existing.Contains(current))
                    {
                        browser = FindExplorerBrowser(windows, window, current);
                        if (browser != null)
                        {
                            try
                            {
                                if (IsForeground(window) &&
                                    Native.FindWindowEx(window, IntPtr.Zero, "ShellTabWindowClass", null) == current)
                                    ((dynamic)browser).Navigate2(folder.AbsoluteUri);
                            }
                            finally { Marshal.ReleaseComObject(browser); }
                            return;
                        }
                    }
                    Thread.Sleep(25);
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            finally
            {
                if (windows != null) Marshal.ReleaseComObject(windows);
                if (shell != null) Marshal.ReleaseComObject(shell);
                Interlocked.Exchange(ref duplicating, 0);
            }
        });
        worker.IsBackground = true;
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private static object FindExplorerBrowser(object windows, IntPtr window, IntPtr tab)
    {
        if (tab == IntPtr.Zero) return null;
        dynamic collection = windows;
        int count = collection.Count;
        for (int i = 0; i < count; i++)
        {
            object entry = collection.Item(i);
            if (entry == null) continue;
            bool matched = false;
            try
            {
                if (((dynamic)entry).HWND != window.ToInt64()) continue;
                var provider = entry as BrowserServiceProvider;
                if (provider == null) continue;
                Guid service = typeof(BrowserWindow).GUID;
                Guid iid = typeof(BrowserWindow).GUID;
                BrowserWindow browser;
                if (provider.QueryService(ref service, ref iid, out browser) < 0 || browser == null) continue;
                try
                {
                    IntPtr handle;
                    matched = browser.GetWindow(out handle) >= 0 && handle == tab;
                    if (matched) return entry;
                }
                finally { Marshal.ReleaseComObject(browser); }
            }
            finally { if (!matched) Marshal.ReleaseComObject(entry); }
        }
        return null;
    }

    internal static void Close(IntPtr window, GestureApp app, bool right)
    {
        if (app != GestureApp.Chrome && app != GestureApp.Explorer) return;
        if (Interlocked.Exchange(ref busy, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            var resources = new List<object>();
            try
            {
                if (!IsForeground(window)) return;
                var automation = Keep(resources, WindowsAccessibility.Create());
                var root = Keep(resources, automation.ElementFromHandle(window));
                if (root == null) return;

                string containerId = app == GestureApp.Chrome ? "view_21" : "TabListView";
                var container = Keep(resources, root.FindFirst(Descendants,
                    Keep(resources, automation.CreatePropertyCondition(AutomationId, containerId))));
                if (container == null) return;
                var strip = app == GestureApp.Explorer ? container : Keep(resources, container.FindFirst(Children,
                    Keep(resources, automation.CreatePropertyCondition(ControlType, Tab))));
                if (strip == null) return;

                var tabCondition = Keep(resources, automation.CreatePropertyCondition(ControlType, TabItem));
                int scope = app == GestureApp.Chrome ? Descendants : Children;
                var tabs = Keep(resources, strip.FindAll(scope, tabCondition));
                if (tabs == null || tabs.Length < 2) return;

                var items = new UiElement[tabs.Length];
                int active = -1;
                for (int index = 0; index < items.Length; index++)
                {
                    items[index] = Keep(resources, tabs.GetElement(index));
                    if (app == GestureApp.Chrome && !Equals(items[index].GetProperty(AutomationId), "view_20"))
                        return;
                    if (!Equals(items[index].GetProperty(IsSelected), true)) continue;
                    if (active >= 0) return;
                    active = index;
                }
                if (active < 0) return;

                int first = right ? active + 1 : 0, end = right ? items.Length : active;
                var closeButtons = new List<UiInvoke>();
                bool explorer = app == GestureApp.Explorer;
                var buttonCondition = Keep(resources, explorer
                    ? automation.CreatePropertyCondition(AutomationId, "CloseButton")
                    : automation.CreatePropertyCondition(ControlType, Button));
                for (int index = first; index < end; index++)
                {
                    var close = FindClose(items[index], explorer, buttonCondition, resources);
                    if (explorer && close == null) return;
                    closeButtons.Add(close);
                }

                // Each button belongs to a tab captured before any close requests are sent.
                for (int offset = 0; offset < closeButtons.Count; offset++)
                {
                    if (!IsForeground(window) || !Equals(items[active].GetProperty(IsSelected), true)) return;
                    var close = closeButtons[offset];
                    if (close != null) close.Invoke();
                    else CloseHiddenChromeTab(window, items[active], items[first + offset], buttonCondition, resources);
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            finally
            {
                for (int index = resources.Count - 1; index >= 0; index--)
                    Marshal.ReleaseComObject(resources[index]);
                Interlocked.Exchange(ref busy, 0);
            }
        });
    }

    private static UiInvoke FindClose(UiElement tab, bool explorer, UiCondition condition, List<object> resources)
    {
        var button = explorer ? Keep(resources, tab.FindFirst(Children, condition))
            : FindChromeCloseButton(tab, condition, resources);
        Guid iid = typeof(UiInvoke).GUID;
        return button == null ? null : Keep(resources, button.GetCurrentPatternAs(InvokePattern, ref iid) as UiInvoke);
    }

    private static void CloseHiddenChromeTab(IntPtr window, UiElement original, UiElement target,
        UiCondition condition, List<object> resources)
    {
        Guid iid = typeof(UiSelect).GUID;
        var restore = Keep(resources, original.GetCurrentPatternAs(SelectionItemPattern, ref iid) as UiSelect);
        var select = Keep(resources, target.GetCurrentPatternAs(SelectionItemPattern, ref iid) as UiSelect);
        if (restore == null || select == null || !IsForeground(window) ||
            !Equals(original.GetProperty(IsSelected), true)) return;

        // Chrome hides the close button on narrow inactive tabs.
        select.Select();
        try
        {
            for (int attempt = 0; attempt < 8 && IsForeground(window); attempt++)
            {
                if (Equals(target.GetProperty(IsSelected), true))
                {
                    var close = FindClose(target, false, condition, resources);
                    if (close != null)
                    {
                        if (IsForeground(window) && Equals(target.GetProperty(IsSelected), true)) close.Invoke();
                        return;
                    }
                }
                Thread.Sleep(20);
            }
        }
        finally
        {
            if (IsForeground(window) && !Equals(original.GetProperty(IsSelected), true)) restore.Select();
        }
    }

    private static UiElement FindChromeCloseButton(UiElement tab, UiCondition condition, List<object> resources)
    {
        var buttons = Keep(resources, tab.FindAll(Children, condition));
        UiElement close = null;
        int count = buttons == null ? 0 : buttons.Length;
        for (int index = 0; index < count; index++)
        {
            var button = Keep(resources, buttons.GetElement(index));
            var label = button.GetProperty(Name) as string;
            if (label != "閉じる" && label != "Close") continue;
            if (close != null) return null;
            close = button;
        }
        return close;
    }

    private static bool IsForeground(IntPtr window)
    {
        return Native.GetForegroundWindow() == window && !Native.ModifiersHeld();
    }

    private static T Keep<T>(List<object> resources, T value) where T : class
    {
        if (value != null) resources.Add(value);
        return value;
    }
}

[ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface UiCondition { }

[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface UiElementArray
{
    int Length { get; }
    UiElement GetElement(int index);
}

[ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface UiInvoke { void Invoke(); }

[ComImport, Guid("a8efa66a-0fda-421a-9194-38021f3578ea"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface UiSelect { void Select(); }

[ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface BrowserServiceProvider
{
    [PreserveSig]
    int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out BrowserWindow browser);
}

[ComImport, Guid("000214e2-0000-0000-c000-000000000046"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface BrowserWindow
{
    [PreserveSig]
    int GetWindow(out IntPtr window);
}
