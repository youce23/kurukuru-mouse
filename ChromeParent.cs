using System;
using System.Runtime.InteropServices;
using System.IO;
using ClipboardData = System.Runtime.InteropServices.ComTypes.IDataObject;
using System.Threading;
using System.Windows.Forms;

internal static class ChromeParent
{
    private const int ProcessIdProperty = 30002, ControlTypeProperty = 30003;
    private const int AutomationIdProperty = 30011, ValueProperty = 30045;
    private const int EditControl = 50004;
    private const string OmniboxId = "view_1012";
    private static readonly Keys[] SelectAddress = { Keys.ControlKey, Keys.L };
    private static readonly Keys[] CancelAddress = { Keys.Escape };
    private static readonly Keys[] OpenAddress = { Keys.Enter };
    private static int pending;

    internal static string ParentUrl(string address)
    {
        Uri url;
        if (string.IsNullOrWhiteSpace(address) || address.Length > 8192 ||
            !Uri.TryCreate(address, UriKind.Absolute, out url) ||
            (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(url.Host) || url.UserInfo.Length != 0) return null;

        string prefix = url.Scheme + "://";
        if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || address.IndexOf('\\') >= 0)
            return null;
        foreach (char character in address)
            if (char.IsControl(character) || char.IsWhiteSpace(character)) return null;

        // Use literal slashes from the address bar. .NET Framework can decode %2F in AbsolutePath.
        int start = address.IndexOfAny(new[] { '/', '?', '#' }, prefix.Length);
        if (start < 0 || address[start] != '/') return null;
        int end = address.IndexOfAny(new[] { '?', '#' }, start);
        if (end < 0) end = address.Length;
        string path = address.Substring(start, end - start).TrimEnd('/');
        int slash = path.LastIndexOf('/');
        return slash < 0 ? null : address.Substring(0, start + slash + 1);
    }

    internal static void Open(IntPtr window)
    {
        if (Interlocked.Exchange(ref pending, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            UiAutomation automation = null;
            UiElement previousFocus = null;
            int process = 0;
            bool selectedAddress = false, submitted = false;
            string selectedUrl = null, parent = null;
            try
            {
                process = Native.WindowProcessId(window);
                if (process == 0 || !CanSend(window)) return;
                automation = WindowsAccessibility.Create();
                string address;
                if (TryReadAddress(automation, process, out address) || !CanSend(window)) return;
                // Selecting the omnibox exposes the full URL, including the scheme hidden in its normal display.
                previousFocus = automation.GetFocusedElement();
                selectedAddress = true;
                Native.Press(SelectAddress);
                for (int attempt = 0; attempt < 15; attempt++)
                {
                    if (!CanSend(window)) return;
                    if (TryReadAddress(automation, process, out address))
                    {
                        selectedUrl = address;
                        parent = ParentUrl(address);
                        submitted = FinishNavigation(automation, window, process, address, parent);
                        return;
                    }
                    Thread.Sleep(25);
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            finally
            {
                try
                {
                    string current;
                    if (selectedAddress && !submitted && CanSend(window) &&
                        TryReadAddress(automation, process, out current) &&
                        (selectedUrl == null || current == selectedUrl || current == parent))
                    {
                        Native.Press(CancelAddress);
                        if (previousFocus != null && CanSend(window)) previousFocus.SetFocus();
                    }
                }
                catch (COMException) { }
                catch (InvalidCastException) { }
                if (previousFocus != null) Marshal.ReleaseComObject(previousFocus);
                if (automation != null) Marshal.ReleaseComObject(automation);
                Interlocked.Exchange(ref pending, 0);
            }
        });
    }

    private static bool CanSend(IntPtr window)
    {
        return Native.GetForegroundWindow() == window && !Native.ModifiersHeld();
    }

    private static bool FinishNavigation(UiAutomation automation, IntPtr window, int process,
        string originalAddress, string parent)
    {
        if (parent == null || !AddressIsFocused(automation, window, process, originalAddress)) return false;

        ChromeAddressPaste.Start(parent, originalAddress, window, process);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (!CanSend(window)) return false;
            string current;
            if (!TryReadAddress(automation, process, out current)) return false;
            if (current == parent && CanSend(window))
            {
                Native.Press(OpenAddress);
                return true;
            }
            if (current != originalAddress) return false;
            Thread.Sleep(25);
        }
        return false;
    }

    internal static bool AddressIsFocused(UiAutomation automation, IntPtr window, int process, string address)
    {
        string current;
        return CanSend(window) && TryReadAddress(automation, process, out current) &&
            current == address && CanSend(window);
    }

    private static bool IsAddressBar(UiElement element, int process)
    {
        return Equals(element.GetProperty(ProcessIdProperty), process) &&
            Equals(element.GetProperty(ControlTypeProperty), EditControl) &&
            Equals(element.GetProperty(AutomationIdProperty), OmniboxId);
    }

    private static bool TryReadAddress(UiAutomation automation, int process, out string address)
    {
        address = null;
        UiElement focused = automation.GetFocusedElement();
        if (focused == null) return false;
        try
        {
            if (!IsAddressBar(focused, process)) return false;
            address = focused.GetProperty(ValueProperty) as string;
            return true;
        }
        finally { Marshal.ReleaseComObject(focused); }
    }
}

internal static class ChromeAddressPaste
{
    private static readonly Keys[] Paste = { Keys.ControlKey, Keys.V };

    internal static void Start(string address, string originalAddress, IntPtr window, int process)
    {
        var apartment = new Thread(delegate()
        {
            UiAutomation automation = null;
            try
            {
                automation = WindowsAccessibility.Create();
                PasteFromClipboard(address, originalAddress, window, process, automation);
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            finally { if (automation != null) Marshal.ReleaseComObject(automation); }
        });
        apartment.SetApartmentState(ApartmentState.STA);
        apartment.Start();
    }

    private static void PasteFromClipboard(string address, string originalAddress, IntPtr window,
        int process, UiAutomation automation)
    {
        Application.OleRequired();
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, false, address);
        using (var preventHistory = new MemoryStream(new byte[4]))
        using (var preventSync = new MemoryStream(new byte[4]))
        using (var preventMonitor = new MemoryStream(new byte[4]))
        {
            data.SetData("CanIncludeInClipboardHistory", false, preventHistory);
            data.SetData("CanUploadToCloudClipboard", false, preventSync);
            data.SetData("ExcludeClipboardContentFromMonitor", false, preventMonitor);
            ClipboardData temporary = data;
            if (!ChromeParent.AddressIsFocused(automation, window, process, originalAddress) ||
                OleSetClipboard(temporary) != 0) return;

            try
            {
                if (OleIsCurrentClipboard(temporary) != 0 ||
                    !ChromeParent.AddressIsFocused(automation, window, process, originalAddress)) return;
                // Keep the clipboard owner responsive while Chrome requests the text.
                Native.Press(Paste);
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                while (deadline.ElapsedMilliseconds < 550)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
            }
            finally
            {
                // Clear our temporary URL only while we still own the clipboard.
                if (OleIsCurrentClipboard(temporary) == 0)
                {
                    try
                    {
                        Clipboard.Clear();
                    }
                    catch (ExternalException) { }
                }
            }
        }
    }

    [DllImport("ole32.dll")] private static extern int OleSetClipboard(ClipboardData data);
    [DllImport("ole32.dll")] private static extern int OleIsCurrentClipboard(ClipboardData data);
}

internal static class WindowsAccessibility
{
    private static readonly Guid AutomationClass = new Guid("e22ad333-b25f-460c-83d0-0581107395c9");

    internal static UiAutomation Create()
    {
        return (UiAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(AutomationClass));
    }
}

[ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface UiAutomation
{
    void CompareElements();
    void CompareRuntimeIds();
    void GetRootElement();
    UiElement ElementFromHandle(IntPtr window);
    UiElement ElementFromPoint(Native.Point point);
    UiElement GetFocusedElement();
    void GetRootElementBuildCache();
    void ElementFromHandleBuildCache();
    void ElementFromPointBuildCache();
    void GetFocusedElementBuildCache();
    void CreateTreeWalker();
    void GetControlViewWalker();
    void GetContentViewWalker();
    void GetRawViewWalker();
    void GetRawViewCondition();
    void GetControlViewCondition();
    void GetContentViewCondition();
    void CreateCacheRequest();
    void CreateTrueCondition();
    void CreateFalseCondition();
    UiCondition CreatePropertyCondition(int property, [MarshalAs(UnmanagedType.Struct)] object value);
}

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"),
    InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface UiElement
{
    void SetFocus();
    void GetRuntimeId();
    UiElement FindFirst(int scope, UiCondition condition);
    UiElementArray FindAll(int scope, UiCondition condition);
    void FindFirstBuildCache();
    void FindAllBuildCache();
    void BuildUpdatedCache();
    [return: MarshalAs(UnmanagedType.Struct)]
    object GetProperty(int property);
    void GetCurrentPropertyValueEx();
    void GetCachedPropertyValue();
    void GetCachedPropertyValueEx();
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object GetCurrentPatternAs(int patternId, ref Guid iid);
}
