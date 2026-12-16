using System.Collections.Generic;
using ICSharpCode.AvalonEdit.Document;

namespace Slate;

public sealed class Settings
{
    public bool Lines { get; set; } = true;
    public bool Wrap { get; set; }
    public bool Highlight { get; set; } = true;
    public bool Spaces { get; set; }
    public bool Output { get; set; } = true;
    public bool Sidebar { get; set; } = true;
    public bool Top { get; set; }
    public bool AutoAttach { get; set; }
    public bool AutoSave { get; set; }
    public bool Confirm { get; set; } = true;
    public bool ClearOnRun { get; set; }
    public bool Stamps { get; set; } = true;
    public bool Restore { get; set; } = true;
    public bool Hotkey { get; set; } = true;
    public int FontSize { get; set; } = 13;
    public int TabSize { get; set; } = 4;
    public int Scale { get; set; } = 100;
    public int Delay { get; set; } = 1;
    public string CodeFont { get; set; } = "JetBrains Mono";
    public List<string> AutoRun { get; set; } = new();
    public string Current { get; set; } = "";
    public List<string> Tabs { get; set; } = new();
    public List<string> Favorites { get; set; } = new();
    public Dictionary<string, string> Drafts { get; set; } = new();
}

public sealed class Doc
{
    public TextDocument Code { get; }
    public string Saved { get; set; }
    public bool Dirty => Code.Text != Saved;

    public Doc(string text, string saved)
    {
        Code = new TextDocument(text);
        Saved = saved;
    }
}
