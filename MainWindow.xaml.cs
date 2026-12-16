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
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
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
    readonly List<(string Menu, string Name, string Keys, Action Act)> commands = new();
    Window? options;
    int section;
    CompletionWindow? completion;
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
        Editor.TextArea.Caret.PositionChanged += (_, _) => DrawStatus();
        Editor.TextArea.TextEntered += (_, e) => { if (completion == null && e.Text.Length == 1 && char.IsLetter(e.Text[0])) Complete(); };
        Search.TextChanged += (_, _) => DrawHub();
        Hub.MouseDoubleClick += (_, _) => { if (Hub.SelectedItem is string name) Open(Blank(Templates[name])); };
        History.MouseDoubleClick += (_, _) => { if (History.SelectedIndex >= 0 && docs.ContainsKey(history[History.SelectedIndex].Name)) Open(history[History.SelectedIndex].Name); };
        Problems.MouseDoubleClick += (_, _) => { if (Problems.SelectedItem is ListBoxItem { Tag: int line }) { Editor.ScrollToLine(line); Editor.TextArea.Caret.Line = line; Editor.Focus(); } };
        timer.Tick += (_, _) => Attached();
        Define();
        Build();
        DrawGame();
        DrawHub();
        WindowButtons.Children.Add(Glyph("M0,5 H10", () => WindowState = WindowState.Minimized));
        WindowButtons.Children.Add(Glyph("M0,0 H10 V10 H0 Z", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
        WindowButtons.Children.Add(Glyph("M0,0 L10,10 M10,0 L0,10", Close));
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
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 4, 0) };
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
        Editor.FontFamily = s.CodeFont == "JetBrains Mono" ? Mono : new FontFamily(s.CodeFont);
        Editor.FontSize = s.FontSize;
        Editor.Options.HighlightCurrentLine = s.Highlight;
        Editor.Options.ShowSpaces = s.Spaces;
        Editor.Options.IndentationSize = s.TabSize;
        Topmost = s.Top;
        Root.LayoutTransform = new ScaleTransform(s.Scale / 100.0, s.Scale / 100.0);
        SideCol.Width = new GridLength(s.Sidebar ? 250 : 0);
        DockRow.Height = new GridLength(s.Output ? 170 : 0);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        UnregisterHotKey(handle, 1);
        if (s.Hotkey && !RegisterHotKey(handle, 1, 3, 0x53)) Log("Ctrl+Alt+S is used by another app", true);
    }

    static readonly FontFamily Mono = new(new Uri("pack://application:,,,/"), "./Fonts/#JetBrains Mono");

    static readonly Dictionary<string, string> Templates = new()
    {
        ["Print players"] = "for _, player in game:GetService(\"Players\"):GetPlayers() do\n    print(player.Name)\nend",
        ["Part spinner"] = "local part = workspace:WaitForChild(\"Spinner\")\n\nwhile true do\n    part.CFrame *= CFrame.Angles(0, 0.05, 0)\n    task.wait()\nend",
        ["Tween door"] = "local TweenService = game:GetService(\"TweenService\")\nlocal door = workspace.Door\n\nTweenService:Create(door, TweenInfo.new(1), { Position = door.Position + Vector3.new(0, 8, 0) }):Play()",
        ["Notification"] = "game:GetService(\"StarterGui\"):SetCore(\"SendNotification\", { Title = \"Slate\", Text = \"Hello\" })",
        ["Day cycle"] = "local Lighting = game:GetService(\"Lighting\")\n\nwhile true do\n    Lighting.ClockTime += 0.01\n    task.wait()\nend",
        ["Leaderboard"] = "game:GetService(\"Players\").PlayerAdded:Connect(function(player)\n    local stats = Instance.new(\"Folder\", player)\n    stats.Name = \"leaderstats\"\n    Instance.new(\"IntValue\", stats).Name = \"Coins\"\nend)"
    };

    readonly List<CheckBox> clients = new();

    void Define()
    {
        void C(string menu, string name, string keys, Action act) => commands.Add((menu, name, keys, act));
        C("File", "New", "Ctrl+N", NewScript);
        C("File", "Open", "Ctrl+O", Import);
        C("File", "Save", "Ctrl+S", () => Save(current));
        C("File", "Save all", "Ctrl+Shift+S", () => { foreach (var name in tabs) Save(name); });
        C("File", "Export", "", Export);
        C("File", "Close tab", "Ctrl+W", () => CloseTab(current));
        C("File", "Exit", "", Close);
        C("Edit", "Find", "Ctrl+F", () => finder.Open());
        C("Edit", "Replace", "Ctrl+H", Replace);
        C("Edit", "Toggle comment", "Ctrl+OemQuestion", Comment);
        C("Edit", "Go to line", "Ctrl+G", GoTo);
        C("Edit", "Autocomplete", "Ctrl+Space", Complete);
        C("Edit", "Duplicate script", "Ctrl+D", Duplicate);
        C("Edit", "Rename script", "F2", () => Rename(current));
        C("View", "Command palette", "Ctrl+Shift+P", Palette);
        C("View", "Side panel", "Ctrl+B", () => { s.Sidebar = !s.Sidebar; Changed(); });
        C("View", "Bottom panel", "Ctrl+J", () => { s.Output = !s.Output; Changed(); });
        C("View", "Settings", "Ctrl+OemComma", ShowSettings);
        C("Run", "Attach or detach", "F4", Attach);
        C("Run", "Execute", "Ctrl+Enter", Run);
        C("Run", "Execute selection", "Ctrl+Shift+Enter", () => Execute(Editor.SelectedText));
        C("Run", "Clear editor", "", () => Editor.Document.Text = "");
        C("Run", "Clear output", "Ctrl+L", () => { logs.Clear(); DrawLog(); });
    }

    void Build()
    {
        foreach (var group in commands.GroupBy(c => c.Menu))
        {
            var menu = new MenuItem { Header = group.Key };
            foreach (var command in group)
            {
                var item = new MenuItem { Header = command.Name, InputGestureText = command.Keys.Replace("OemQuestion", "/").Replace("OemComma", ",") };
                item.Click += (_, _) => command.Act();
                menu.Items.Add(item);
            }
            Bar.Items.Add(menu);
        }
        Tool("Attach", "M2,6 H10 M7,3 L10,6 L7,9", Attach);
        Tool("Execute", "M2,1 L10,6 L2,11 Z", Run, "Light");
        Tool("Open", "M1,2 H5 L6,4 H11 V10 H1 Z", Import);
        Tool("Save", "M1,1 H9 L11,3 V11 H1 Z M3,11 V7 H9 V11", () => Save(current));
        Tool("Clear", "M2,3 H10 M3,3 L4,11 H8 L9,3 M4,1 H8", () => Editor.Document.Text = "");
        Tool("Settings", "M1,3 H11 M1,9 H11 M4,1 V5 M8,7 V11", ShowSettings);
    }

    static System.Windows.Shapes.Path Icon12(string data, string color) => new() { Data = Geometry.Parse(data), Stroke = Hex(color), StrokeThickness = 1.2, VerticalAlignment = VerticalAlignment.Center };

    void Tool(string name, string data, Action act, string style = "Flat")
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(Icon12(data, style == "Light" ? "#0B0B0B" : "#C8C8C8"));
        panel.Children.Add(new TextBlock { Text = name, Margin = new Thickness(6, 0, 0, 0) });
        var button = Btn("", act, style);
        button.Content = panel;
        Actions.Children.Add(button);
    }

    Button Glyph(string data, Action act)
    {
        var button = Btn("", act, "Flat");
        button.Content = Icon12(data, "#C8C8C8");
        button.Width = 42;
        button.Height = 30;
        button.Margin = new Thickness(0);
        return button;
    }

    void Refresh()
    {
        DrawTree();
        DrawTabs();
        DrawLog();
        DrawClients();
        DrawProblems();
        DrawStatus();
    }

    IEnumerable<string> Sorted() => docs.Keys.OrderBy(n => n);

    void DrawTabs()
    {
        Tabs.Children.Clear();
        foreach (var name in tabs)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Background = Hex(name == current ? "#141414" : "#0E0E0E") };
            var open = Btn(name + (docs[name].Dirty ? " •" : ""), () => Open(name), "Flat");
            if (name == current) open.Foreground = Brushes.White;
            row.Children.Add(open);
            var close = Btn("", () => CloseTab(name), "Flat");
            close.Content = Icon12("M0,0 L7,7 M7,0 L0,7", "#8A8A8A");
            row.Children.Add(close);
            Tabs.Children.Add(row);
        }
        Tabs.Children.Add(Btn("+", NewScript, "Flat"));
    }

    void DrawTree()
    {
        Tree.Items.Clear();
        var groups = new (string Title, Func<string, bool> Match)[] { ("Favorites", s.Favorites.Contains), ("Auto execute", s.AutoRun.Contains), ("Workspace", _ => true) };
        foreach (var (title, match) in groups)
        {
            var group = new TreeViewItem { Header = title, IsExpanded = true };
            foreach (var name in Sorted().Where(match))
            {
                var item = new TreeViewItem { Header = name, ContextMenu = new ContextMenu() };
                item.MouseDoubleClick += (_, _) => Open(name);
                void M(string header, Action act)
                {
                    var entry = new MenuItem { Header = header };
                    entry.Click += (_, _) => act();
                    item.ContextMenu.Items.Add(entry);
                }
                M("Open", () => Open(name));
                M("Rename", () => Rename(name));
                M("Delete", () => Delete(name));
                M(s.Favorites.Contains(name) ? "Remove favorite" : "Add favorite", () => Flip(s.Favorites, name));
                M(s.AutoRun.Contains(name) ? "Stop auto execute" : "Auto execute on attach", () => Flip(s.AutoRun, name));
                group.Items.Add(item);
            }
            Tree.Items.Add(group);
        }
    }

    void Flip(List<string> list, string name)
    {
        if (!list.Remove(name)) list.Add(name);
        Persist();
        DrawTree();
    }

    void DrawHub()
    {
        Hub.Items.Clear();
        foreach (var name in Templates.Keys.Where(n => n.Contains(Search.Text, StringComparison.OrdinalIgnoreCase))) Hub.Items.Add(name);
    }

    void DrawGame()
    {
        var services = new Dictionary<string, string[]> { ["Workspace"] = new[] { "Camera", "Terrain", "SpawnLocation", "Baseplate" }, ["Players"] = new[] { "LocalPlayer" }, ["Lighting"] = new[] { "Sky", "Atmosphere" }, ["ReplicatedStorage"] = new[] { "Remotes", "Modules" }, ["StarterGui"] = new[] { "HudGui" } };
        foreach (var (service, children) in services)
        {
            var group = new TreeViewItem { Header = service };
            foreach (var child in children)
            {
                var item = new TreeViewItem { Header = child };
                item.MouseDoubleClick += (_, _) => Editor.Document.Insert(Editor.CaretOffset, $"game:GetService(\"{service}\").{child}");
                group.Items.Add(item);
            }
            Game.Items.Add(group);
        }
    }

    void DrawClients()
    {
        Clients.Children.Clear();
        if (attach != 2) { clients.Clear(); Clients.Children.Add(new TextBlock { Text = "Attach to list mock clients." }); return; }
        if (clients.Count == 0)
            foreach (var name in new[] { "Client 1 (simulated)", "Client 2 (simulated)" })
                clients.Add(new CheckBox { Content = name, IsChecked = true, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var box in clients) Clients.Children.Add(box);
    }

    void DrawProblems()
    {
        Problems.Items.Clear();
        var number = 0;
        var depth = 0;
        foreach (var raw in Editor.Text.Split('\n'))
        {
            number++;
            if (Regex.Matches(raw, "(?<!\\\\)\"").Count % 2 == 1) Problem(number, "Unclosed string");
            var clean = Regex.Replace(raw, "\"[^\"]*\"|'[^']*'|--.*", "");
            depth += clean.Count(c => c is '(' or '{' or '[') - clean.Count(c => c is ')' or '}' or ']');
        }
        if (depth != 0) Problem(number, "Unbalanced brackets");
    }

    void Problem(int line, string text) => Problems.Items.Add(new ListBoxItem { Content = $"Line {line}: {text}", Tag = line, Foreground = Hex("#FF9A9A") });

    void DrawLog()
    {
        Filters.Children.Clear();
        foreach (var name in new[] { "All", "Info", "Errors" })
            Filters.Children.Add(Btn(name, () => { filter = name; DrawLog(); }, filter == name ? null : "Flat"));
        Filters.Children.Add(Btn("Copy", () => { try { Clipboard.SetText(LogText()); } catch (Exception) { Log("Clipboard is busy", true); } }, "Flat"));
        Filters.Children.Add(Btn("Save log", () => SaveText("output.txt", LogText()), "Flat"));
        LogPanel.Children.Clear();
        foreach (var log in logs.Where(l => filter == "All" || (filter == "Errors") == l.Error))
            LogPanel.Children.Add(new TextBlock { Text = Line(log.Time, log.Text), FontFamily = Mono, Foreground = Hex(log.Error ? "#FF9A9A" : "#C8C8C8"), TextWrapping = TextWrapping.Wrap });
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
        Status.Text = new[] { "Not attached", "Attaching…", "Attached (mock)" }[attach];
        Dot.Fill = Hex(new[] { "#666666", "#E8C48B", "#7FE0A0" }[attach]);
        Caret.Text = $"Ln {Editor.TextArea.Caret.Line}, Col {Editor.TextArea.Caret.Column}     Spaces {s.TabSize}     UTF-8     Lua";
    }

    void Attach()
    {
        if (attach > 0) { timer.Stop(); attach = 0; Log("Detached"); }
        else { attach = 1; timer.Interval = TimeSpan.FromSeconds(s.Delay); timer.Start(); Log("Looking for Roblox (simulated)"); }
        DrawClients();
        DrawStatus();
    }

    void Attached()
    {
        timer.Stop();
        attach = 2;
        Log("Attached to mock client");
        DrawClients();
        DrawStatus();
        foreach (var name in s.AutoRun.Where(docs.ContainsKey)) Log($"Auto executed {name} (simulated)");
    }

    void Run() => Execute(Editor.Text);

    void Execute(string code)
    {
        if (s.ClearOnRun) logs.Clear();
        if (attach != 2) { Log("Attach before executing", true); return; }
        if (string.IsNullOrWhiteSpace(code)) { Log("Nothing to execute", true); return; }
        var targets = clients.Count(b => b.IsChecked == true);
        if (targets == 0) { Log("Select a client first", true); return; }
        history.Insert(0, (DateTime.Now, current));
        History.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}   {current}");
        Log($"Executed {current} on {targets} client(s) (simulated)");
        foreach (Match match in Regex.Matches(code, "print\\(\\s*\"([^\"]*)\"")) Log("> " + match.Groups[1].Value);
    }

    void Comment()
    {
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        if (Editor.Document.GetText(line).StartsWith("--")) Editor.Document.Remove(line.Offset, 2);
        else Editor.Document.Insert(line.Offset, "--");
    }

    void GoTo()
    {
        if (!int.TryParse(Prompt("Go to line", ""), out var line)) return;
        line = Math.Clamp(line, 1, Editor.Document.LineCount);
        Editor.TextArea.Caret.Line = line;
        Editor.ScrollToLine(line);
    }

    void Complete()
    {
        var start = Editor.CaretOffset;
        while (start > 0 && char.IsLetter(Editor.Document.GetCharAt(start - 1))) start--;
        var prefix = Editor.Document.GetText(start, Editor.CaretOffset - start);
        var words = "game workspace script task wait spawn delay print warn error pairs ipairs local function return then end Instance Vector3 CFrame Color3 UDim2 TweenInfo TweenService Players Lighting ReplicatedStorage RunService GetService WaitForChild FindFirstChild Connect LocalPlayer"
            .Split(' ').Where(w => w.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && w != prefix).OrderBy(w => w).ToList();
        if (words.Count == 0) return;
        completion = new CompletionWindow(Editor.TextArea) { StartOffset = start };
        completion.CompletionList.ListBox.Background = Hex("#181818");
        completion.CompletionList.ListBox.Foreground = Brushes.White;
        foreach (var word in words) completion.CompletionList.CompletionData.Add(new Word(word));
        completion.Closed += (_, _) => completion = null;
        completion.Show();
    }

    Window Dialog(string title, object content, double width, double height) => new()
    {
        Title = title, Owner = this, Content = content, Width = width, Height = height, Background = Hex("#141414"), Foreground = Brushes.White,
        FontFamily = FontFamily, FontSize = 12, WindowStartupLocation = WindowStartupLocation.CenterOwner
    };

    void Palette()
    {
        var input = new TextBox();
        var list = new ListBox();
        var panel = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(input, Dock.Top);
        panel.Children.Add(input);
        panel.Children.Add(list);
        var window = Dialog("Command palette", panel, 420, 360);
        void Fill()
        {
            list.ItemsSource = commands.Where(c => c.Name.Contains(input.Text, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).ToList();
            list.SelectedIndex = 0;
        }
        Action? chosen = null;
        void Pick()
        {
            chosen = commands.FirstOrDefault(c => c.Name == list.SelectedItem as string).Act;
            window.Close();
        }
        input.TextChanged += (_, _) => Fill();
        list.MouseDoubleClick += (_, _) => Pick();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Pick();
            else if (e.Key == Key.Escape) window.Close();
            else if (e.Key == Key.Down) list.SelectedIndex = Math.Min(list.SelectedIndex + 1, list.Items.Count - 1);
            else if (e.Key == Key.Up) list.SelectedIndex = Math.Max(list.SelectedIndex - 1, 0);
            else return;
            e.Handled = true;
        };
        window.Loaded += (_, _) => input.Focus();
        Fill();
        window.ShowDialog();
        chosen?.Invoke();
    }

    void ShowSettings()
    {
        options = Dialog("Settings", new TabControl { TabStripPlacement = Dock.Left, Margin = new Thickness(8) }, 620, 420);
        section = 0;
        DrawSettings();
        options.ShowDialog();
        options = null;
    }

    StackPanel target = new();

    void Section(TabControl pages, string title)
    {
        target = new StackPanel { Margin = new Thickness(16, 4, 8, 4) };
        pages.Items.Add(new TabItem { Header = title, Content = new ScrollViewer { Content = target, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
    }

    void Row(string title, string detail, params Button[] buttons)
    {
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons) side.Children.Add(button);
        DockPanel.SetDock(side, Dock.Right);
        row.Children.Add(side);
        row.Children.Add(new TextBlock { Text = title, ToolTip = detail == "" ? null : detail, VerticalAlignment = VerticalAlignment.Center });
        target.Children.Add(row);
    }

    void Toggle(string title, bool value, Action<bool> set) =>
        Row(title, "", Btn(value ? "On" : "Off", () => { set(!value); Changed(); }, value ? "Light" : null));

    void Cycle<T>(string title, T value, T[] choices, Action<T> set) =>
        Row(title, "", Btn($"{value}", () => { set(choices[(Array.IndexOf(choices, value) + 1) % choices.Length]); Changed(); }));

    void Changed()
    {
        Apply();
        Refresh();
        DrawSettings();
        Persist();
    }

    void DrawSettings()
    {
        if (options?.Content is not TabControl pages) return;
        if (pages.Items.Count > 0) section = pages.SelectedIndex;
        pages.Items.Clear();
        Section(pages, "Editor");
        Cycle("Code font", s.CodeFont, new[] { "JetBrains Mono", "Consolas", "Cascadia Code" }, v => s.CodeFont = v);
        Cycle("Font size", s.FontSize, new[] { 11, 12, 13, 14, 16, 18, 20 }, v => s.FontSize = v);
        Cycle("Tab size", s.TabSize, new[] { 2, 4, 8 }, v => s.TabSize = v);
        Toggle("Line numbers", s.Lines, v => s.Lines = v);
        Toggle("Word wrap", s.Wrap, v => s.Wrap = v);
        Toggle("Highlight current line", s.Highlight, v => s.Highlight = v);
        Toggle("Show spaces", s.Spaces, v => s.Spaces = v);
        Section(pages, "Window");
        Cycle("Interface scale (%)", s.Scale, new[] { 90, 100, 115, 130 }, v => s.Scale = v);
        Toggle("Side panel", s.Sidebar, v => s.Sidebar = v);
        Toggle("Bottom panel", s.Output, v => s.Output = v);
        Toggle("Always on top", s.Top, v => s.Top = v);
        Toggle("Show or hide with Ctrl+Alt+S", s.Hotkey, v => s.Hotkey = v);
        Section(pages, "Execution");
        Toggle("Auto attach on start", s.AutoAttach, v => s.AutoAttach = v);
        Cycle("Attach delay (seconds)", s.Delay, new[] { 1, 2, 3, 5 }, v => s.Delay = v);
        Toggle("Clear output on execute", s.ClearOnRun, v => s.ClearOnRun = v);
        Toggle("Timestamps in output", s.Stamps, v => s.Stamps = v);
        Section(pages, "Files");
        Toggle("Auto save", s.AutoSave, v => s.AutoSave = v);
        Toggle("Restore tabs and drafts", s.Restore, v => s.Restore = v);
        Toggle("Confirm before discarding", s.Confirm, v => s.Confirm = v);
        Row("Scripts folder", folder, Btn("Open", () => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })));
        Row("Reset settings", "", Btn("Reset", () => { if (Ask("Reset all settings?")) { s = new Settings { Favorites = s.Favorites, AutoRun = s.AutoRun }; Changed(); } }));
        pages.SelectedIndex = section;
    }

    void Open(string name)
    {
        if (!tabs.Contains(name)) tabs.Add(name);
        current = name;
        Editor.Document = docs[name].Code;
        Refresh();
    }

    void Edited()
    {
        if (!docs.TryGetValue(current, out var doc)) return;
        if (s.AutoSave && doc.Dirty && File.Exists(PathOf(current))) Save(current);
        DrawTabs();
        DrawProblems();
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
        s.AutoRun.Remove(name);
        Drop(name);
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
        if (s.AutoRun.Remove(name)) s.AutoRun.Add(next);
        if (current == name) current = next;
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
        var window = new Window { FontFamily = FontFamily, Foreground = Brushes.White, Title = title, Owner = this, Content = panel, Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Hex("#151515") };
        var ok = Btn("OK", () => window.DialogResult = true, "Light");
        ok.IsDefault = true;
        panel.Children.Add(box);
        panel.Children.Add(ok);
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? box.Text : null;
    }

    void Keys(object sender, KeyEventArgs e)
    {
        var converter = new KeyGestureConverter();
        foreach (var command in commands)
        {
            if (command.Keys == "") continue;
            if (converter.ConvertFromString(command.Keys) is KeyGesture gesture && gesture.Matches(this, e))
            {
                command.Act();
                e.Handled = true;
                return;
            }
        }
    }
}

public sealed class Word : ICompletionData
{
    public Word(string text) => Text = text;
    public ImageSource? Image => null;
    public string Text { get; }
    public object Content => Text;
    public object Description => "Lua";
    public double Priority => 0;
    public void Complete(TextArea area, ISegment segment, EventArgs e) => area.Document.Replace(segment, Text);
}
