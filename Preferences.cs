using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal enum DesktopAction { None, OpenExplorer, ShutdownMenu }

internal static class DesktopActions
{
    internal static void Run(DesktopAction action)
    {
        switch (action)
        {
            case DesktopAction.OpenExplorer:
                using (Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "explorer.exe"))) { }
                break;
            case DesktopAction.ShutdownMenu:
                Type shellType = Type.GetTypeFromProgID("Shell.Application", true);
                object shell = Activator.CreateInstance(shellType);
                try { shellType.InvokeMember("ShutdownWindows", BindingFlags.InvokeMethod, null, shell, null); }
                finally { Marshal.ReleaseComObject(shell); }
                break;
        }
    }
}

internal sealed class Preferences
{
    internal DesktopAction LeftThenRight = DesktopAction.OpenExplorer;
    internal DesktopAction RightThenLeft = DesktopAction.OpenExplorer;
    internal DesktopAction Down = DesktopAction.ShutdownMenu;
    internal bool Enabled = true, DrawTrail = true, CloseTaskButton = true;
    internal const int MinimumDistance = 1, MaximumDistance = 200;
    internal int TrailWidth = 3, Distance = 10;
    internal const int MinimumTimeoutMs = 1, MaximumTimeoutMs = 60000;
    internal uint Timeout = 1000;
    internal Color ValidTrailColor = Color.Lime, InvalidTrailColor = Color.Red;

    private readonly Dictionary<string, GestureAction> chrome =
        new Dictionary<string, GestureAction>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GestureAction> explorer =
        new Dictionary<string, GestureAction>(StringComparer.OrdinalIgnoreCase);

    internal Dictionary<string, GestureAction> OverridesFor(GestureApp app)
    {
        switch (app)
        {
            case GestureApp.Chrome: return chrome;
            case GestureApp.Explorer: return explorer;
            default: return null;
        }
    }

    internal bool HasDesktopActions
    {
        get { return LeftThenRight != DesktopAction.None || RightThenLeft != DesktopAction.None || Down != DesktopAction.None; }
    }

    internal DesktopAction ActionFor(string gesture)
    {
        switch (gesture)
        {
            case AppGestures.LeftThenRight: return LeftThenRight;
            case AppGestures.RightThenLeft: return RightThenLeft;
            case "D": return Down;
            default: return DesktopAction.None;
        }
    }

    internal static string PortablePath()
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "KurukuruMouse.ini");
    }

    internal static Preferences Load(string path)
    {
        var result = new Preferences();
        if (!File.Exists(path))
        {
            string previous = Path.Combine(Path.GetDirectoryName(path), "WheelGestures.ini");
            if (File.Exists(previous)) File.Copy(previous, path);
            else
            {
                result.Save(path);
                return result;
            }
        }

        foreach (var entry in ReadEntries(path))
        {
            switch (entry.Section)
            {
                case "GENERAL": result.ReadGeneral(entry.Key, entry.Value); break;
                case "DESKTOP": result.ReadDesktop(entry.Key, entry.Value); break;
                case "CHROME": result.ReadBinding(GestureApp.Chrome, entry.Key, entry.Value); break;
                case "EXPLORER": result.ReadBinding(GestureApp.Explorer, entry.Key, entry.Value); break;
            }
        }
        return result;
    }

    private sealed class Entry
    {
        internal string Section, Key, Value;
    }

    private static IEnumerable<Entry> ReadEntries(string path)
    {
        string section = "";
        foreach (string line in File.ReadLines(path))
        {
            string text = line.Trim();
            if (text.Length == 0 || text[0] == ';' || text[0] == '#') continue;
            if (text[0] == '[' && text[text.Length - 1] == ']')
            {
                section = text.Substring(1, text.Length - 2).Trim().ToUpperInvariant();
                continue;
            }
            int equals = text.IndexOf('=');
            if (equals <= 0) continue;
            yield return new Entry { Section = section,
                Key = text.Substring(0, equals).Trim().ToUpperInvariant(),
                Value = text.Substring(equals + 1).Trim() };
        }
    }

    private void ReadGeneral(string name, string value)
    {
        switch (name)
        {
            case "ENABLED": Enabled = ReadFlag(value, Enabled); break;
            case "SHOWTRAIL": DrawTrail = ReadFlag(value, DrawTrail); break;
            case "MIDDLECLICKCLOSE": CloseTaskButton = ReadFlag(value, CloseTaskButton); break;
            case "TRAILWIDTH": TrailWidth = ReadNumber(value, TrailWidth, 1, 32); break;
            case "MOVEMENTTHRESHOLD": Distance = ReadNumber(value, Distance, MinimumDistance, MaximumDistance); break;
            case "GESTURETIMEOUTMS": Timeout = (uint)ReadNumber(value, (int)Timeout, MinimumTimeoutMs, MaximumTimeoutMs); break;
            case "VALIDTRAILCOLOR": ValidTrailColor = ReadColor(value, ValidTrailColor); break;
            case "INVALIDTRAILCOLOR": InvalidTrailColor = ReadColor(value, InvalidTrailColor); break;
        }
    }

    private void ReadDesktop(string name, string value)
    {
        DesktopAction action;
        if (!Enum.TryParse(value, true, out action) ||
            !string.Equals(Enum.GetName(typeof(DesktopAction), action), value, StringComparison.OrdinalIgnoreCase)) return;
        switch (name)
        {
            case "LEFTTHENRIGHT": LeftThenRight = action; break;
            case "RIGHTTHENLEFT": RightThenLeft = action; break;
            case "D": Down = action; break;
        }
    }

    private void ReadBinding(GestureApp app, string name, string value)
    {
        GestureAction action;
        string gesture;
        if (Enum.TryParse(value, true, out action) &&
            string.Equals(Enum.GetName(typeof(GestureAction), action), value, StringComparison.OrdinalIgnoreCase) &&
            AppGestures.TryNormalize(name, out gesture) &&
            (action == GestureAction.Disabled || AppGestures.Find(action, app) != null))
            OverridesFor(app)[gesture] = action;
    }

    private static bool ReadFlag(string value, bool fallback)
    {
        bool parsed;
        return bool.TryParse(value, out parsed) ? parsed : fallback;
    }

    private static int ReadNumber(string value, int fallback, int minimum, int maximum)
    {
        int parsed;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) &&
            parsed >= minimum && parsed <= maximum ? parsed : fallback;
    }

    private static Color ReadColor(string value, Color fallback)
    {
        int rgb;
        return value.Length == 7 && value[0] == '#' &&
            int.TryParse(value.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb)
            ? Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255) : fallback;
    }

    private static string FormatColor(Color color)
    {
        return "#" + (color.ToArgb() & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);
    }

    internal void Save(string path)
    {
        var lines = new List<string>
        {
            "; Directions: U = up, D = down, L = left, R = right.",
            "; Omitted app mappings use the built-in defaults. Use Disabled to override a default.",
            "[General]",
            "Enabled=" + Enabled,
            "ShowTrail=" + DrawTrail,
            "TrailWidth=" + TrailWidth.ToString(CultureInfo.InvariantCulture),
            "MiddleClickClose=" + CloseTaskButton,
            "MovementThreshold=" + Distance.ToString(CultureInfo.InvariantCulture),
            "GestureTimeoutMs=" + Timeout.ToString(CultureInfo.InvariantCulture),
            "ValidTrailColor=" + FormatColor(ValidTrailColor),
            "InvalidTrailColor=" + FormatColor(InvalidTrailColor),
            "",
            "[Desktop]",
            "LeftThenRight=" + LeftThenRight,
            "RightThenLeft=" + RightThenLeft,
            "D=" + Down
        };
        foreach (GestureApp app in new[] { GestureApp.Chrome, GestureApp.Explorer })
        {
            lines.Add("");
            lines.Add("[" + app + "]");
            foreach (var binding in new SortedDictionary<string, GestureAction>(OverridesFor(app), StringComparer.OrdinalIgnoreCase))
                lines.Add(binding.Key + "=" + binding.Value);
        }
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, lines);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

internal sealed class PreferencesDialog : Form
{
    private readonly ComboBox leftThenRight, rightThenLeft, down, drawTrail, closeTaskButton, trailWidth;
    private readonly GestureProfileEditor chrome, explorer;
    private readonly NumericUpDown timeout, distance;
    private readonly Preferences current;

    internal PreferencesDialog(Settings settings)
    {
        current = settings.Preferences;
        Text = "くるくるマウスの設定";
        Icon = Branding.ApplicationIcon();
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(640, 415);
        MinimumSize = new Size(565, 365);
        StartPosition = FormStartPosition.CenterScreen;

        var panels = new TabControl { Dock = DockStyle.Fill };
        var desktop = AddTab(panels, "デスクトップ");
        string[] actions = { "無効", "エクスプローラーを開く", "シャットダウンメニューを開く" };
        leftThenRight = Choice((int)settings.Preferences.LeftThenRight, actions);
        rightThenLeft = Choice((int)settings.Preferences.RightThenLeft, actions);
        down = Choice((int)settings.Preferences.Down, actions);
        AddRow(desktop, "左ボタンを押しながら右クリック", leftThenRight);
        AddRow(desktop, "右ボタンを押しながら左クリック", rightThenLeft);
        AddRow(desktop, "右ボタンを押しながら下に移動", down);

        chrome = new GestureProfileEditor("Chrome", GestureApp.Chrome, settings);
        explorer = new GestureProfileEditor("エクスプローラー", GestureApp.Explorer, settings);
        panels.TabPages.Add(chrome);
        panels.TabPages.Add(explorer);

        var general = AddTab(panels, "全般");
        drawTrail = Choice(current.DrawTrail ? 0 : 1, "表示する", "表示しない");
        AddRow(general, "ジェスチャーの軌跡", drawTrail);
        closeTaskButton = Choice(current.CloseTaskButton ? 0 : 1, "有効", "無効");
        AddRow(general, "タスクバーの中クリックで閉じる", closeTaskButton);
        var widths = new string[32];
        for (int width = 1; width <= widths.Length; width++)
            widths[width - 1] = width.ToString(CultureInfo.CurrentCulture) + " px";
        trailWidth = Choice(current.TrailWidth - 1, widths);
        AddRow(general, "軌跡の線幅", trailWidth);
        timeout = new NumericUpDown
        {
            Minimum = Preferences.MinimumTimeoutMs,
            Maximum = Preferences.MaximumTimeoutMs,
            Increment = 100,
            Value = current.Timeout,
            ThousandsSeparator = true
        };
        distance = new NumericUpDown
        {
            Minimum = Preferences.MinimumDistance,
            Maximum = Preferences.MaximumDistance,
            Value = current.Distance
        };
        AddRow(general, "ジェスチャーの最小移動距離 (px)", distance);
        AddRow(general, "ジェスチャー開始のタイムアウト (ms)", timeout);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(9),
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false
        };
        var cancel = new Button { DialogResult = DialogResult.Cancel, Text = "キャンセル", AutoSize = true };
        var save = new Button { DialogResult = DialogResult.OK, Text = "保存", AutoSize = true };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        Controls.Add(panels);
        Controls.Add(buttons);
        AcceptButton = save;
        CancelButton = cancel;
    }

    internal Preferences ReadPreferences()
    {
        var preferences = new Preferences
        {
            LeftThenRight = (DesktopAction)leftThenRight.SelectedIndex,
            RightThenLeft = (DesktopAction)rightThenLeft.SelectedIndex,
            Down = (DesktopAction)down.SelectedIndex,
            Enabled = current.Enabled,
            DrawTrail = drawTrail.SelectedIndex == 0,
            CloseTaskButton = closeTaskButton.SelectedIndex == 0,
            TrailWidth = trailWidth.SelectedIndex + 1,
            Distance = (int)distance.Value,
            Timeout = (uint)timeout.Value,
            ValidTrailColor = current.ValidTrailColor,
            InvalidTrailColor = current.InvalidTrailColor
        };
        chrome.CopyOverridesTo(preferences);
        explorer.CopyOverridesTo(preferences);
        return preferences;
    }

    private static ComboBox Choice(int index, params string[] entries)
    {
        var choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        choice.Items.AddRange(entries);
        choice.SelectedIndex = index;
        return choice;
    }

    private static TableLayoutPanel AddTab(TabControl tabs, string title)
    {
        var tab = new TabPage(title);
        var rows = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12), ColumnCount = 2
        };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tab.Controls.Add(rows);
        tabs.TabPages.Add(tab);
        return rows;
    }

    private static void AddRow(TableLayoutPanel rows, string title, Control input)
    {
        int index = rows.RowCount++;
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var label = new Label
        {
            Text = title, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 8)
        };
        input.AccessibleName = title;
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        rows.Controls.Add(label, 0, index);
        rows.Controls.Add(input, 1, index);
    }
}
