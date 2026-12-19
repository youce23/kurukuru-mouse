using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

internal static class TabSideCloser
{
    private const int Children = 2, Descendants = 4;
    private const int AutomationId = 30011, ControlType = 30003, Name = 30005;
    private const int IsSelected = 30079, InvokePattern = 10000;
    private const int Tab = 50018, TabItem = 50019, Button = 50000;
    private static int busy;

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
                    UiElement button = explorer
                        ? Keep(resources, items[index].FindFirst(Children, buttonCondition))
                        : FindChromeCloseButton(items[index], buttonCondition, resources);
                    if (button == null) return;
                    Guid iid = typeof(UiInvoke).GUID;
                    var close = Keep(resources, button.GetCurrentPatternAs(InvokePattern, ref iid) as UiInvoke);
                    if (close == null) return;
                    closeButtons.Add(close);
                }

                // Each button belongs to a tab captured before any close requests are sent.
                foreach (UiInvoke close in closeButtons)
                {
                    if (!IsForeground(window) || !Equals(items[active].GetProperty(IsSelected), true)) return;
                    close.Invoke();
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
