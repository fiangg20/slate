using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Search;
using Microsoft.Win32;

namespace Slate;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);

    const string Syntax = """
        <SyntaxDefinition name="Lua" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="K" foreground="#8FA8FF"/>
          <Color name="S" foreground="#E8C48B"/>
          <Color name="C" foreground="#777777"/>
          <RuleSet>
            <Span color="C" begin="--"/>
            <Span color="S" begin="&quot;" end="&quot;"><RuleSet><Span begin="\\" end="."/></RuleSet></Span>
            <Span color="S" begin="'" end="'"><RuleSet><Span begin="\\" end="."/></RuleSet></Span>
            <Keywords color="K">
              <Word>and</Word><Word>break</Word><Word>continue</Word><Word>do</Word><Word>else</Word><Word>elseif</Word><Word>end</Word><Word>false</Word><Word>for</Word><Word>function</Word><Word>if</Word><Word>in</Word><Word>local</Word><Word>nil</Word><Word>not</Word><Word>or</Word><Word>repeat</Word><Word>return</Word><Word>then</Word><Word>true</Word><Word>until</Word><Word>while</Word>
            </Keywords>
          </RuleSet>
        </SyntaxDefinition>
        """;

    readonly string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Slate");
    readonly string folder;
    readonly Dictionary<string, Doc> docs = new();
    readonly List<string> tabs = new();
    readonly List<(DateTime Time, string Text, bool Error)> logs = new();
    readonly List<(DateTime Time, string Name)> history = new();
    readonly DispatcherTimer timer = new();
    readonly SearchPanel finder;
    Settings s = new();
    string current = "";
    string view = "Editor";
    string filter = "All";
    int attach;

    public MainWindow()
    {
        InitializeComponent();
        folder = Path.Combine(home, "scripts");
        Load();
        using (var reader = XmlReader.Create(new StringReader(Syntax)))
            Editor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        finder = SearchPanel.Install(Editor);
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.TextArea.TextView.CurrentLineBackground = Hex("#1C1C1C");
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        Editor.TextChanged += (_, _) => Edited();
        Search.TextChanged += (_, _) => DrawPage();
        AttachBtn.Click += (_, _) => Attach();
        timer.Tick += (_, _) => { timer.Stop(); attach = 2; Log("Attached to mock client"); DrawStatus(); };
        WindowButtons.Children.Add(Btn("—", () => WindowState = WindowState.Minimized, "Flat"));
        WindowButtons.Children.Add(Btn("□", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, "Flat"));
        WindowButtons.Children.Add(Btn("×", Close, "Flat"));
        foreach (var (text, act) in new (string, Action)[] { ("Execute", Run), ("Save", () => Save(current)), ("Export", Export), ("Open", Import), ("Rename", () => Rename(current)), ("Duplicate", Duplicate), ("Find", () => finder.Open()), ("Replace", Replace), ("Clear", () => Editor.Document.Text = "") })
            Actions.Children.Add(Btn(text, act, text == "Execute" ? "Light" : null));
        StateChanged += (_, _) => Root.Margin = new Thickness(WindowState == WindowState.Maximized ? 7 : 0);
        PreviewKeyDown += Keys;
        PreviewDragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        PreviewDrop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) { foreach (var file in files) Add(file); e.Handled = true; } };
        Closing += Quit;
        Log("Slate is ready");
        Apply();
        Open(current);
        if (s.AutoAttach) Attach();
    }

    static Brush Hex(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;

    Button Btn(string text, Action act, string? style = null)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) };
        if (style != null) button.Style = (Style)FindResource(style);
        button.Click += (_, _) => act();
        return button;
    }

    string PathOf(string name) => Path.Combine(folder, name);

    void Load()
    {
        Directory.CreateDirectory(home);
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(home, "settings.json"))) ?? new(); }
        catch (Exception) { s = new(); }
        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(PathOf("welcome.lua"), "local Players = game:GetService(\"Players\")\nlocal player = Players.LocalPlayer\n\nprint(\"Hello from Slate\")");
            File.WriteAllText(PathOf("part-spinner.lua"), "local part = workspace:WaitForChild(\"Spinner\")\n\nwhile true do\n    part.CFrame *= CFrame.Angles(0, 0.05, 0)\n    task.wait()\nend");
            File.WriteAllText(PathOf("day-cycle.lua"), "local Lighting = game:GetService(\"Lighting\")\n\nwhile true do\n    Lighting.ClockTime += 0.01\n    task.wait()\nend");
        }
        foreach (var file in Directory.GetFiles(folder, "*.lua"))
        {
            var text = File.ReadAllText(file);
            docs[Path.GetFileName(file)] = new Doc(text, text);
        }
        if (s.Restore)
        {
            foreach (var (name, text) in s.Drafts)
                docs[name] = new Doc(text, docs.TryGetValue(name, out var old) ? old.Saved : "");
            tabs.AddRange(s.Tabs.Where(docs.ContainsKey));
        }
        if (tabs.Count == 0) tabs.Add(docs.Keys.FirstOrDefault() ?? Blank());
        current = tabs.Contains(s.Current) ? s.Current : tabs[0];
    }

    void Persist()
    {
        s.Tabs = tabs.ToList();
        s.Current = current;
        s.Drafts = s.Restore ? docs.Where(d => d.Value.Dirty || !File.Exists(PathOf(d.Key))).ToDictionary(d => d.Key, d => d.Value.Code.Text) : new();
        File.WriteAllText(Path.Combine(home, "settings.json"), JsonSerializer.Serialize(s));
    }

    void Quit(object? sender, CancelEventArgs e)
    {
        if (!s.Restore && docs.Values.Any(d => d.Dirty) && !Ask("Quit and lose unsaved changes?")) { e.Cancel = true; return; }
        Persist();
        UnregisterHotKey(new WindowInteropHelper(this).Handle, 1);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(Hook);
        Apply();
    }

    IntPtr Hook(IntPtr window, int message, IntPtr wide, IntPtr low, ref bool handled)
    {
        if (message != 0x0312) return IntPtr.Zero;
        if (WindowState == WindowState.Minimized) { WindowState = WindowState.Normal; Activate(); }
        else WindowState = WindowState.Minimized;
        handled = true;
        return IntPtr.Zero;
    }

    void Apply()
    {
        Editor.ShowLineNumbers = s.Lines;
        Editor.WordWrap = s.Wrap;
        Editor.FontFamily = new FontFamily(s.Font);
        Editor.FontSize = s.FontSize;
        Editor.Options.HighlightCurrentLine = s.Highlight;
        Editor.Options.ShowSpaces = s.Spaces;
        Editor.Options.IndentationSize = s.TabSize;
        Topmost = s.Top;
        Root.LayoutTransform = new ScaleTransform(s.Scale / 100.0, s.Scale / 100.0);
        SideCol.Width = new GridLength(s.Sidebar ? 212 : 0);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        UnregisterHotKey(handle, 1);
        if (s.Hotkey && !RegisterHotKey(handle, 1, 3, 0x53)) Log("Ctrl+Alt+S is used by another app", true);
    }

    void Refresh()
    {
        Nav.Children.Clear();
        foreach (var name in new[] { "Editor", "Script hub", "Console", "History", "Settings" })
        {
            var item = Btn(name, () => { view = name; Refresh(); }, view == name ? null : "Flat");
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            Nav.Children.Add(item);
        }
        Scripts.Children.Clear();
        foreach (var name in Sorted())
        {
            var item = Btn(name, () => Open(name), name == current ? null : "Flat");
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            Scripts.Children.Add(item);
        }
        var editing = view == "Editor";
        var console = view == "Console";
        Editor.Visibility = Actions.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        Page.Visibility = editing || console ? Visibility.Collapsed : Visibility.Visible;
        Search.Visibility = view == "Script hub" ? Visibility.Visible : Visibility.Collapsed;
        var output = console || (editing && s.Output);
        OutputBox.Visibility = output ? Visibility.Visible : Visibility.Collapsed;
        BodyRow.Height = console ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        OutRow.Height = console ? new GridLength(1, GridUnitType.Star) : new GridLength(output ? 160 : 0);
        DrawTabs();
        DrawPage();
        DrawLog();
        DrawStatus();
    }

    IEnumerable<string> Sorted() => docs.Keys.OrderByDescending(s.Favorites.Contains).ThenBy(n => n);

    void DrawTabs()
    {
        Tabs.Children.Clear();
        foreach (var name in tabs)
        {
            Tabs.Children.Add(Btn(name + (docs[name].Dirty ? " •" : ""), () => Open(name), name == current ? null : "Flat"));
            Tabs.Children.Add(Btn("×", () => CloseTab(name), "Flat"));
        }
        Tabs.Children.Add(Btn("+", NewScript, "Flat"));
    }

    void Row(string title, string detail, params Button[] buttons)
    {
        var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons) side.Children.Add(button);
        DockPanel.SetDock(side, Dock.Right);
        row.Children.Add(side);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title });
        if (detail != "") text.Children.Add(new TextBlock { Text = detail, Foreground = Hex("#9A9A9A"), FontSize = 11 });
        row.Children.Add(text);
        Items.Children.Add(row);
    }

    void Toggle(string title, bool value, Action<bool> set) =>
        Row(title, "", Btn(value ? "On" : "Off", () => { set(!value); Changed(); }, value ? "Light" : null));

    void Cycle<T>(string title, T value, T[] options, Action<T> set) =>
        Row(title, "", Btn($"{value}", () => { set(options[(Array.IndexOf(options, value) + 1) % options.Length]); Changed(); }));

    void Changed()
    {
        Apply();
        Refresh();
        Persist();
    }

    void DrawPage()
    {
        Items.Children.Clear();
        if (view == "Script hub")
        {
            foreach (var name in Sorted().Where(n => n.Contains(Search.Text, StringComparison.OrdinalIgnoreCase)))
                Row(name, $"{docs[name].Code.LineCount} lines", Btn("Open", () => Open(name), "Light"), Btn(s.Favorites.Contains(name) ? "★" : "☆", () => Star(name)), Btn("Rename", () => Rename(name)), Btn("Delete", () => Delete(name)));
        }
        else if (view == "History")
        {
            if (history.Count == 0) Row("Nothing executed yet", "");
            foreach (var (time, name) in history)
                Row(name, time.ToString("HH:mm:ss"), Btn("Open", () => { if (docs.ContainsKey(name)) Open(name); }));
        }
        else if (view == "Settings")
        {
            Toggle("Line numbers", s.Lines, v => s.Lines = v);
            Toggle("Word wrap", s.Wrap, v => s.Wrap = v);
            Toggle("Highlight current line", s.Highlight, v => s.Highlight = v);
            Toggle("Show spaces", s.Spaces, v => s.Spaces = v);
            Cycle("Editor font", s.Font, new[] { "Consolas", "Cascadia Code", "Courier New", "Lucida Console" }, v => s.Font = v);
            Cycle("Font size", s.FontSize, new[] { 11, 12, 13, 14, 16, 18, 20 }, v => s.FontSize = v);
            Cycle("Tab size", s.TabSize, new[] { 2, 4, 8 }, v => s.TabSize = v);
            Cycle("Interface scale (%)", s.Scale, new[] { 90, 100, 115, 130 }, v => s.Scale = v);
            Toggle("Sidebar (Ctrl+B)", s.Sidebar, v => s.Sidebar = v);
            Toggle("Output panel", s.Output, v => s.Output = v);
            Toggle("Timestamps in output", s.Stamps, v => s.Stamps = v);
            Toggle("Clear output on execute", s.ClearOnRun, v => s.ClearOnRun = v);
            Toggle("Auto save", s.AutoSave, v => s.AutoSave = v);
            Toggle("Restore tabs and drafts", s.Restore, v => s.Restore = v);
            Toggle("Confirm before discarding", s.Confirm, v => s.Confirm = v);
            Toggle("Auto attach on start", s.AutoAttach, v => s.AutoAttach = v);
            Cycle("Attach delay (seconds)", s.Delay, new[] { 1, 2, 3, 5 }, v => s.Delay = v);
            Toggle("Always on top", s.Top, v => s.Top = v);
            Toggle("Show or hide with Ctrl+Alt+S", s.Hotkey, v => s.Hotkey = v);
            Row("Scripts folder", folder, Btn("Open", () => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })));
            Row("Reset settings", "", Btn("Reset", () => { if (Ask("Reset all settings?")) { s = new Settings { Favorites = s.Favorites }; Changed(); } }));
        }
    }

    void DrawLog()
    {
        Filters.Children.Clear();
        foreach (var name in new[] { "All", "Info", "Errors" })
            Filters.Children.Add(Btn(name, () => { filter = name; DrawLog(); }, filter == name ? null : "Flat"));
        Filters.Children.Add(Btn("Copy", () => { try { Clipboard.SetText(LogText()); } catch (Exception) { Log("Clipboard is busy", true); } }, "Flat"));
        Filters.Children.Add(Btn("Save log", () => SaveText("output.txt", LogText()), "Flat"));
        Filters.Children.Add(Btn("Clear output", () => { logs.Clear(); DrawLog(); }, "Flat"));
        LogPanel.Children.Clear();
        foreach (var log in logs.Where(l => filter == "All" || (filter == "Errors") == l.Error))
            LogPanel.Children.Add(new TextBlock { Text = Line(log.Time, log.Text), FontFamily = new FontFamily("Consolas"), Foreground = Hex(log.Error ? "#FF9A9A" : "#C8C8C8"), TextWrapping = TextWrapping.Wrap });
        LogScroll.ScrollToEnd();
    }

    string Line(DateTime time, string text) => s.Stamps ? $"{time:HH:mm:ss}  {text}" : text;

    string LogText() => string.Join(Environment.NewLine, logs.Select(l => Line(l.Time, l.Text)));

    void Log(string text, bool error = false)
    {
        logs.Add((DateTime.Now, text, error));
        if (logs.Count > 300) logs.RemoveAt(0);
        DrawLog();
    }

    void DrawStatus()
    {
        Status.Text = new[] { "Not attached", "Attaching…", "Attached" }[attach];
        AttachBtn.Content = new[] { "Attach", "Cancel", "Detach" }[attach];
        Dot.Fill = Hex(new[] { "#666666", "#E8C48B", "#7FE0A0" }[attach]);
    }

    void Attach()
    {
        if (attach > 0) { timer.Stop(); attach = 0; Log("Detached"); }
        else { attach = 1; timer.Interval = TimeSpan.FromSeconds(s.Delay); timer.Start(); Log("Looking for Roblox (simulated)"); }
        DrawStatus();
    }

    void Run()
    {
        if (s.ClearOnRun) logs.Clear();
        if (attach != 2) { Log("Attach before executing", true); return; }
        var code = Editor.Text;
        if (string.IsNullOrWhiteSpace(code)) { Log("Nothing to execute", true); return; }
        history.Insert(0, (DateTime.Now, current));
        Log($"Executed {current} (simulated)");
        foreach (Match match in Regex.Matches(code, "print\\(\\s*\"([^\"]*)\"")) Log("> " + match.Groups[1].Value);
    }

    void Open(string name)
    {
        if (!tabs.Contains(name)) tabs.Add(name);
        current = name;
        view = "Editor";
        Editor.Document = docs[name].Code;
        Refresh();
    }

    void Edited()
    {
        if (!docs.TryGetValue(current, out var doc)) return;
        if (s.AutoSave && doc.Dirty && File.Exists(PathOf(current))) Save(current);
        DrawTabs();
    }

    string Unique(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var result = stem + ".lua";
        for (var i = 2; docs.ContainsKey(result) || File.Exists(PathOf(result)); i++) result = $"{stem}-{i}.lua";
        return result;
    }

    string Blank(string text = "")
    {
        var name = Unique("untitled");
        docs[name] = new Doc(text, "");
        return name;
    }

    void NewScript() => Open(Blank());

    void Duplicate() => Open(Blank(Editor.Text));

    void Save(string name)
    {
        var doc = docs[name];
        File.WriteAllText(PathOf(name), doc.Code.Text);
        doc.Saved = doc.Code.Text;
        DrawTabs();
    }

    void Add(string file)
    {
        try
        {
            var name = Unique(Path.GetFileName(file));
            docs[name] = new Doc(File.ReadAllText(file), "");
            Save(name);
            Open(name);
        }
        catch (Exception error) { Log(error.Message, true); }
    }

    void Import()
    {
        var dialog = new OpenFileDialog { Filter = "Scripts|*.lua;*.luau;*.txt|All files|*.*", Multiselect = true };
        if (dialog.ShowDialog() == true)
            foreach (var file in dialog.FileNames) Add(file);
    }

    void SaveText(string name, string text)
    {
        var dialog = new SaveFileDialog { FileName = name };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, text); }
        catch (Exception error) { Log(error.Message, true); }
    }

    void Export() => SaveText(current, Editor.Text);

    void CloseTab(string name)
    {
        var doc = docs[name];
        if (doc.Dirty && s.Confirm && !Ask($"Discard changes to {name}?")) return;
        if (!File.Exists(PathOf(name))) docs.Remove(name);
        else doc.Code.Text = doc.Saved;
        Drop(name);
    }

    void Drop(string name)
    {
        tabs.Remove(name);
        if (tabs.Count == 0) tabs.Add(Blank());
        Open(current == name || !tabs.Contains(current) ? tabs[^1] : current);
    }

    void Delete(string name)
    {
        if (!Ask($"Delete {name}?")) return;
        File.Delete(PathOf(name));
        docs.Remove(name);
        s.Favorites.Remove(name);
        Drop(name);
        view = "Script hub";
        Refresh();
    }

    void Rename(string name)
    {
        var input = Prompt("New name", name);
        if (input == null) return;
        var clean = string.Concat(input.Split(Path.GetInvalidFileNameChars())).Trim();
        if (clean == "" || Path.GetFileNameWithoutExtension(clean) + ".lua" == name) return;
        var next = Unique(clean);
        if (File.Exists(PathOf(name))) File.Move(PathOf(name), PathOf(next));
        docs[next] = docs[name];
        docs.Remove(name);
        var index = tabs.IndexOf(name);
        if (index >= 0) tabs[index] = next;
        if (s.Favorites.Remove(name)) s.Favorites.Add(next);
        if (current == name) current = next;
        Refresh();
    }

    void Star(string name)
    {
        if (!s.Favorites.Remove(name)) s.Favorites.Add(name);
        Persist();
        Refresh();
    }

    void Replace()
    {
        var find = Prompt("Find", Editor.SelectedText);
        if (string.IsNullOrEmpty(find)) return;
        var with = Prompt("Replace with", "");
        if (with != null) Editor.Document.Text = Editor.Text.Replace(find, with);
    }

    bool Ask(string question) => MessageBox.Show(this, question, "Slate", MessageBoxButton.YesNo) == MessageBoxResult.Yes;

    string? Prompt(string title, string value)
    {
        var box = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 10) };
        var panel = new StackPanel { Margin = new Thickness(16) };
        var window = new Window { Title = title, Owner = this, Content = panel, Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Hex("#151515") };
        var ok = Btn("OK", () => window.DialogResult = true, "Light");
        ok.IsDefault = true;
        panel.Children.Add(box);
        panel.Children.Add(ok);
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? box.Text : null;
    }

    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2) { Rename(current); e.Handled = true; return; }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        Action? act = e.Key switch
        {
            Key.Enter => Run,
            Key.S => () => Save(current),
            Key.N => NewScript,
            Key.O => Import,
            Key.W => () => CloseTab(current),
            Key.B => () => { s.Sidebar = !s.Sidebar; Changed(); },
            _ => null
        };
        if (act == null) return;
        act();
        e.Handled = true;
    }
}
