using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using static PartitionEditor.Ui.ViewKit;

namespace PartitionEditor.Ui;

public sealed record WikiPage(string Id, string Title, string Section, string Markdown);

/// <summary>Offline wiki. Pages are Markdown files embedded in the exe (Wiki/NN-id.md), so the program stays portable.</summary>
public sealed class WikiView : UserControl
{
    private readonly List<WikiPage> _pages = LoadPages();
    private readonly ListBox _list = new() { Style = Res<Style>("List.Plain"), Margin = new Thickness(0, 8, 0, 0) };
    private readonly FlowDocumentScrollViewer _viewer = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsToolBarVisible = false, Zoom = 100 };
    private readonly TextBox _search = new() { ToolTip = "Search all wiki pages. Matches titles and text." };
    private readonly Stack<string> _history = new();
    private string? _current;

    public static List<WikiPage> LoadPages()
    {
        var asm = Assembly.GetExecutingAssembly();
        var pages = new List<WikiPage>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.Contains(".Wiki.") && n.EndsWith(".md")).Order())
        {
            using var s = asm.GetManifestResourceStream(name)!;
            using var r = new StreamReader(s);
            var md = r.ReadToEnd();
            var file = name[(name.IndexOf(".Wiki.", StringComparison.Ordinal) + 6)..^3];   // "03-gpt-vs-mbr"
            var id = file.Contains('-') ? file[(file.IndexOf('-') + 1)..] : file;
            var firstLine = md.Split('\n').FirstOrDefault(l => l.StartsWith("# "))?.Trim() ?? "# " + id;
            var section = md.Split('\n').FirstOrDefault(l => l.StartsWith("<!-- section:"))?.Replace("<!-- section:", "").Replace("-->", "").Trim() ?? "Guides";
            md = string.Join("\n", md.Split('\n').Where(l => !l.StartsWith("<!--")));
            pages.Add(new WikiPage(id, firstLine[2..], section, md));
        }
        return pages.GroupBy(p => p.Section).SelectMany(g => g).ToList(); // keep sections together, in first-seen order
    }

    public WikiView()
    {
        var root = new Grid { Margin = new Thickness(24, 18, 24, 16) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        var left = new DockPanel();
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "Wiki & Guides", Style = Res<Style>("T.H1") });
        head.Children.Add(new TextBlock { Text = "How and why to partition, for every use case.", Style = Res<Style>("T.Muted"), Margin = new Thickness(0, 4, 0, 10) });
        head.Children.Add(new TextBlock { Text = "Search", Style = Res<Style>("T.Label"), Margin = new Thickness(0, 0, 0, 4) });
        head.Children.Add(_search);
        DockPanel.SetDock(head, Dock.Top);
        left.Children.Add(head);
        var back = Button("← Back", "Go to the previously viewed page.", (_, _) => { if (_history.Count > 0) Show(_history.Pop(), false); });
        DockPanel.SetDock(back, Dock.Bottom);
        left.Children.Add(back);
        left.Children.Add(_list);
        root.Children.Add(left);

        var docBorder = new Border { Style = Res<Style>("Card"), Padding = new Thickness(0), Child = _viewer, ClipToBounds = true };
        Grid.SetColumn(docBorder, 2);
        root.Children.Add(docBorder);
        Content = root;

        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: WikiPage p } && p.Id != _current) Show(p.Id, true); };
        _search.TextChanged += (_, _) => Fill();
        Fill();
        if (_pages.Count > 0) Show(_pages[0].Id, false);
    }

    private void Fill()
    {
        string q = _search.Text.Trim();
        _list.Items.Clear();
        string? section = null;
        foreach (var p in _pages)
        {
            if (q.Length > 0 && !p.Title.Contains(q, StringComparison.OrdinalIgnoreCase) && !p.Markdown.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            if (p.Section != section)
            {
                section = p.Section;
                _list.Items.Add(new ListBoxItem
                {
                    Content = new TextBlock { Text = section.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = ColorKeyToBrush.Get("TextMuted") },
                    IsEnabled = false, Margin = new Thickness(0, 10, 0, 2), Padding = new Thickness(8, 0, 0, 0),
                });
            }
            int hits = q.Length == 0 ? 0 : CountHits(p.Markdown, q);
            _list.Items.Add(new ListBoxItem
            {
                Tag = p, Padding = new Thickness(10, 6, 10, 6), Cursor = System.Windows.Input.Cursors.Hand,
                Content = new TextBlock { Text = p.Title + (hits > 0 ? $"  ({hits})" : ""), TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                IsSelected = p.Id == _current,
            });
        }
        if (_list.Items.Count == 0)
            _list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = "No pages match.", Style = Res<Style>("T.Muted") }, IsEnabled = false });
    }

    private static int CountHits(string text, string q)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(q, i, StringComparison.OrdinalIgnoreCase)) >= 0) { n++; i += q.Length; }
        return n;
    }

    public void Open(string id) => Show(id, true);

    private void Show(string id, bool pushHistory)
    {
        var page = _pages.FirstOrDefault(p => p.Id == id);
        if (page == null) return;
        if (pushHistory && _current != null && _current != id) _history.Push(_current);
        _current = id;
        _viewer.Document = MarkdownRenderer.Render(page.Markdown, target => Show(target, true));
        foreach (var item in _list.Items.OfType<ListBoxItem>()) item.IsSelected = item.Tag is WikiPage p && p.Id == id;
    }
}
