using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal enum GestureApp { OtherBrowser, Chrome, Explorer }
internal enum GestureAction
{
    Disabled, Back, Forward, Refresh, CloseTab, NewTab, PreviousTab, NextTab, ParentFolder,
    Default, ParentUrlPath, CloseTabsLeft, CloseTabsRight, NewWindow
}

internal sealed class GestureCommand
{
    internal readonly GestureAction Action;
    internal readonly string Label;
    internal readonly GestureApp? OnlyApp;
    internal readonly Keys[] Keys;

    internal GestureCommand(GestureAction action, string label, GestureApp? onlyApp, params Keys[] keys)
    {
        Action = action;
        Label = label;
        OnlyApp = onlyApp;
        Keys = keys;
    }

    public override string ToString() { return Label; }
}

internal static class AppGestures
{
    internal const string LeftThenRight = "LeftThenRight";
    internal const string RightThenLeft = "RightThenLeft";
    internal const string RightWheelUp = "RightWheelUp";
    internal const string RightWheelDown = "RightWheelDown";
    private static readonly GestureCommand[] Commands =
    {
        new GestureCommand(GestureAction.Back, "戻る", null, Keys.Menu, Keys.Left),
        new GestureCommand(GestureAction.Forward, "進む", null, Keys.Menu, Keys.Right),
        new GestureCommand(GestureAction.Refresh, "更新", null, Keys.F5),
        new GestureCommand(GestureAction.CloseTab, "現在のタブを閉じる", null, Keys.ControlKey, Keys.W),
        new GestureCommand(GestureAction.NewTab, "新しいタブ", null, Keys.ControlKey, Keys.T),
        new GestureCommand(GestureAction.NewWindow, "新しいウィンドウ", GestureApp.Explorer, Keys.ControlKey, Keys.N),
        new GestureCommand(GestureAction.PreviousTab, "前のタブ", null, Keys.ControlKey, Keys.ShiftKey, Keys.Tab),
        new GestureCommand(GestureAction.NextTab, "次のタブ", null, Keys.ControlKey, Keys.Tab),
        new GestureCommand(GestureAction.ParentFolder, "親フォルダーへ移動", GestureApp.Explorer, Keys.Menu, Keys.Up),
        new GestureCommand(GestureAction.ParentUrlPath, "URL の親階層へ移動（クリップボード消去）", GestureApp.Chrome),
        new GestureCommand(GestureAction.CloseTabsLeft, "左側のタブをすべて閉じる", null),
        new GestureCommand(GestureAction.CloseTabsRight, "右側のタブをすべて閉じる", null)
    };

    internal static IEnumerable<GestureCommand> Available(GestureApp app)
    {
        foreach (GestureCommand command in Commands)
            if (!command.OnlyApp.HasValue || command.OnlyApp.Value == app) yield return command;
    }

    internal static GestureCommand Find(GestureAction action, GestureApp app)
    {
        foreach (GestureCommand command in Commands)
            if (command.Action == action && (!command.OnlyApp.HasValue || command.OnlyApp.Value == app)) return command;
        return null;
    }

    private static readonly KeyValuePair<string, string>[] ButtonGestures =
    {
        new KeyValuePair<string, string>(RightWheelUp, "右ボタン＋ホイール上"),
        new KeyValuePair<string, string>(RightWheelDown, "右ボタン＋ホイール下"),
        new KeyValuePair<string, string>(RightThenLeft, "右ボタンを押しながら左クリック"),
        new KeyValuePair<string, string>(LeftThenRight, "左ボタンを押しながら右クリック")
    };

    internal static IEnumerable<string> ButtonLabels()
    {
        foreach (var item in ButtonGestures) yield return item.Value;
    }

    internal static bool TryNormalize(string input, out string gesture)
    {
        input = input.Trim();
        foreach (var item in ButtonGestures)
        {
            if (string.Equals(input, item.Key, StringComparison.OrdinalIgnoreCase) || input == item.Value)
            {
                gesture = item.Key;
                return true;
            }
        }

        gesture = input.ToUpperInvariant();
        if (gesture.Length == 0 || gesture.Length > 32) return false;
        char previous = '\0';
        foreach (char direction in gesture)
        {
            if ("LRUD".IndexOf(direction) < 0 || direction == previous) return false;
            previous = direction;
        }
        return true;
    }

    internal static string LabelFor(string gesture)
    {
        foreach (var item in ButtonGestures)
            if (item.Key == gesture) return item.Value;
        return gesture;
    }
}

internal sealed class GestureProfileEditor : TabPage
{
    private readonly GestureApp app;
    private readonly ListView list = new ListView();
    private readonly ComboBox actions = new ComboBox();
    private readonly Button add = new Button();
    private readonly Dictionary<string, GestureAction> overrides;
    private readonly SortedSet<string> gestures = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    private bool updating;

    internal GestureProfileEditor(string name, GestureApp app, Settings settings) : base(name)
    {
        this.app = app;
        overrides = new Dictionary<string, GestureAction>(settings.Preferences.OverridesFor(app),
            StringComparer.OrdinalIgnoreCase);
        foreach (string gesture in Settings.DefaultGestures)
            if (Settings.DefaultCommand(gesture, app) != null) gestures.Add(gesture);
        gestures.UnionWith(overrides.Keys);

        Padding = new Padding(12);
        list.Dock = DockStyle.Fill;
        list.AccessibleName = name + " のジェスチャー";
        list.View = View.Details;
        list.FullRowSelect = true;
        list.HideSelection = false;
        list.MultiSelect = false;
        list.Columns.Add("ジェスチャー", 225);
        list.Columns.Add("操作", 170);
        list.Columns.Add("設定元", 110);
        list.SelectedIndexChanged += (sender, args) => SyncAction();
        list.DoubleClick += (sender, args) =>
        {
            if (!actions.Enabled) return;
            actions.Focus();
            actions.DroppedDown = true;
        };

        var controls = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 9, 0, 0),
            ColumnCount = 3
        };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.Controls.Add(new Label
        {
            Text = "選択した操作", AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 3, 8, 3)
        }, 0, 0);
        actions.AccessibleName = name + " の選択したジェスチャーの操作";
        actions.DropDownStyle = ComboBoxStyle.DropDownList;
        actions.Dock = DockStyle.Fill;
        actions.Items.Add(new GestureCommand(GestureAction.Default, "既定の割り当て", null));
        actions.Items.Add(new GestureCommand(GestureAction.Disabled, "無効", null));
        foreach (GestureCommand command in AppGestures.Available(app)) actions.Items.Add(command);
        actions.SelectionChangeCommitted += (sender, args) => ChangeAction();
        controls.Controls.Add(actions, 1, 0);

        add.Text = "追加…";
        add.AutoSize = true;
        add.Click += (sender, args) => AddGesture();
        controls.Controls.Add(add, 2, 0);
        Controls.Add(list);
        Controls.Add(controls);

        foreach (string gesture in gestures) AddRow(gesture);
        if (list.Items.Count > 0) list.Items[0].Selected = true;
        SyncAction();
    }

    internal void CopyOverridesTo(Preferences preferences)
    {
        var saved = preferences.OverridesFor(app);
        foreach (var entry in overrides) saved.Add(entry.Key, entry.Value);
    }

    private void AddRow(string gesture)
    {
        var row = new ListViewItem(AppGestures.LabelFor(gesture)) { Tag = gesture, Name = gesture };
        row.SubItems.Add("");
        row.SubItems.Add("");
        UpdateRow(row);
        list.Items.Add(row);
    }

    private void UpdateRow(ListViewItem row)
    {
        string gesture = (string)row.Tag;
        GestureAction action;
        bool custom = overrides.TryGetValue(gesture, out action);
        GestureCommand command = custom ? AppGestures.Find(action, app) : Settings.DefaultCommand(gesture, app);
        row.SubItems[1].Text = command != null ? command.Label : custom ? "無効" : "未割り当て";
        row.SubItems[2].Text = custom ? "アプリ別" : command != null ? "既定" : "";
    }

    private void SyncAction()
    {
        updating = true;
        try
        {
            actions.Enabled = list.SelectedItems.Count != 0;
            if (!actions.Enabled)
            {
                actions.SelectedIndex = -1;
                return;
            }
            GestureAction action;
            if (!overrides.TryGetValue((string)list.SelectedItems[0].Tag, out action)) action = GestureAction.Default;
            foreach (GestureCommand command in actions.Items)
                if (command.Action == action)
                {
                    actions.SelectedItem = command;
                    break;
                }
        }
        finally { updating = false; }
    }

    private void ChangeAction()
    {
        if (updating || list.SelectedItems.Count == 0) return;
        var row = list.SelectedItems[0];
        string gesture = (string)row.Tag;
        var action = ((GestureCommand)actions.SelectedItem).Action;
        if (action == GestureAction.Default) overrides.Remove(gesture);
        else overrides[gesture] = action;
        UpdateRow(row);
    }

    private void AddGesture()
    {
        using (var dialog = new AddGestureDialog())
        {
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            string gesture = dialog.Gesture;
            if (gestures.Add(gesture)) AddRow(gesture);
            var row = list.Items[gesture];
            row.Selected = true;
            row.Focused = true;
            row.EnsureVisible();
            SyncAction();
            actions.Focus();
            actions.DroppedDown = true;
        }
    }
}

internal sealed class AddGestureDialog : Form
{
    private readonly ComboBox input = new ComboBox();
    private readonly Label error = new Label();
    internal string Gesture { get; private set; }

    internal AddGestureDialog()
    {
        Text = "ジェスチャーを追加";
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(425, 166);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;

        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label
        {
            Text = "U＝上、D＝下、L＝左、R＝右。例 UD。ボタンやホイールは一覧から選びます。",
            AutoSize = true, MaximumSize = new Size(395, 0)
        });
        input.AccessibleName = "追加するジェスチャー";
        input.Dock = DockStyle.Top;
        foreach (string label in AppGestures.ButtonLabels()) input.Items.Add(label);
        panel.Controls.Add(input);
        error.AutoSize = true;
        error.ForeColor = Color.Firebrick;
        panel.Controls.Add(error);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(9),
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false
        };
        var cancel = new Button { DialogResult = DialogResult.Cancel, Text = "キャンセル", AutoSize = true };
        var next = new Button { Text = "追加", AutoSize = true };
        next.Click += (sender, args) =>
        {
            string gesture;
            if (AppGestures.TryNormalize(input.Text, out gesture))
            {
                Gesture = gesture;
                DialogResult = DialogResult.OK;
            }
            else
            {
                error.Text = "UDLR で1～32文字を入力してください。同じ方向は連続できません。";
                input.Focus();
            }
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(next);
        Controls.Add(panel);
        Controls.Add(buttons);
        AcceptButton = next;
        CancelButton = cancel;
        ActiveControl = input;
    }
}
