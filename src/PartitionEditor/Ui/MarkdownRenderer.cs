using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PartitionEditor.Ui;

/// <summary>
/// Renders the small Markdown subset the wiki uses into a FlowDocument: headings, paragraphs, lists,
/// tables, code blocks, horizontal rules, block quotes (callouts) and inline bold/italic/code/links.
/// Links of the form (wiki:page-id) navigate inside the wiki.
/// </summary>
public static partial class MarkdownRenderer
{
    [GeneratedRegex(@"(\*\*(?<b>.+?)\*\*)|(`(?<c>[^`]+)`)|(\[(?<lt>[^\]]+)\]\((?<lu>[^)]+)\))|(\*(?<i>[^*\s][^*]*)\*)")]
    private static partial Regex InlineRegex();

    [GeneratedRegex(@"^\d+\.\s+")]
    private static partial Regex NumberedRegex();

    public static FlowDocument Render(string markdown, Action<string> navigate)
    {
        var doc = new FlowDocument
        {
            FontFamily = (FontFamily)Application.Current.FindResource("F.Ui"),
            FontSize = 14,
            LineHeight = 22,
            PagePadding = new Thickness(32, 24, 32, 40),
            ColumnWidth = double.MaxValue,
            Foreground = ColorKeyToBrush.Get("Text"),
            Background = ColorKeyToBrush.Get("Surface"),
            TextAlignment = TextAlignment.Left,
        };
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var para = new List<string>();

        void FlushPara()
        {
            if (para.Count == 0) return;
            var p = new Paragraph { Margin = new Thickness(0, 0, 0, 12) };
            AddInlines(p.Inlines, string.Join(" ", para), navigate);
            doc.Blocks.Add(p);
            para.Clear();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var t = line.Trim();
            if (t.StartsWith("```"))
            {
                FlushPara();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```"); i++) code.Add(lines[i]);
                doc.Blocks.Add(new Paragraph(new Run(string.Join("\n", code)))
                {
                    FontFamily = (FontFamily)Application.Current.FindResource("F.Mono"), FontSize = 12.5, LineHeight = 18,
                    Background = ColorKeyToBrush.Get("SurfaceAlt"), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12),
                });
                continue;
            }
            if (t.Length == 0) { FlushPara(); continue; }
            if (t.StartsWith('#'))
            {
                FlushPara();
                int level = t.TakeWhile(c => c == '#').Count();
                var h = new Paragraph
                {
                    FontSize = level switch { 1 => 26, 2 => 19, _ => 15.5 },
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, level == 1 ? 0 : 18, 0, level == 1 ? 14 : 8),
                };
                AddInlines(h.Inlines, t[level..].Trim(), navigate);
                doc.Blocks.Add(h);
                continue;
            }
            if (t == "---") { FlushPara(); doc.Blocks.Add(new BlockUIContainer(new Border { Height = 1, Background = ColorKeyToBrush.Get("Border"), Margin = new Thickness(0, 6, 0, 6) })); continue; }
            if (t.StartsWith('>'))
            {
                FlushPara();
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].Trim().StartsWith('>'); i++) quote.Add(lines[i].Trim().TrimStart('>').Trim());
                i--;
                string text = string.Join(" ", quote);
                string kind = text.StartsWith("**Warning", StringComparison.OrdinalIgnoreCase) || text.StartsWith("**Danger", StringComparison.OrdinalIgnoreCase) ? "Danger"
                            : text.StartsWith("**Caution", StringComparison.OrdinalIgnoreCase) || text.StartsWith("**Note", StringComparison.OrdinalIgnoreCase) ? "Warning" : "Accent";
                var p = new Paragraph
                {
                    Background = ColorKeyToBrush.Get(kind + "Soft"), BorderBrush = ColorKeyToBrush.Get(kind), BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12), FontSize = 13.5,
                };
                AddInlines(p.Inlines, text, navigate);
                doc.Blocks.Add(p);
                continue;
            }
            if (t.StartsWith("- ") || t.StartsWith("* ") || NumberedRegex().IsMatch(t))
            {
                FlushPara();
                bool numbered = NumberedRegex().IsMatch(t);
                var list = new List { MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(22, 0, 0, 0) };
                for (; i < lines.Length; i++)
                {
                    var lt = lines[i].Trim();
                    bool isItem = numbered ? NumberedRegex().IsMatch(lt) : lt.StartsWith("- ") || lt.StartsWith("* ");
                    if (!isItem)
                    {
                        // continuation line of the previous item (indented text)
                        if (lt.Length > 0 && lines[i].StartsWith("  ") && list.ListItems.LastListItem is { } last && last.Blocks.LastBlock is Paragraph lp)
                        { lp.Inlines.Add(new Run(" ")); AddInlines(lp.Inlines, lt, navigate); continue; }
                        break;
                    }
                    var itemText = numbered ? NumberedRegex().Replace(lt, "") : lt[2..];
                    var ip = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
                    AddInlines(ip.Inlines, itemText, navigate);
                    list.ListItems.Add(new ListItem(ip));
                }
                i--;
                doc.Blocks.Add(list);
                continue;
            }
            if (t.StartsWith('|'))
            {
                FlushPara();
                var rows = new List<string[]>();
                for (; i < lines.Length && lines[i].Trim().StartsWith('|'); i++)
                {
                    var cells = lines[i].Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                    if (cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':'))) continue;
                    rows.Add(cells);
                }
                i--;
                doc.Blocks.Add(BuildTable(rows, navigate));
                continue;
            }
            para.Add(t);
        }
        FlushPara();
        return doc;
    }

    private static Table BuildTable(List<string[]> rows, Action<string> navigate)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 14), BorderBrush = ColorKeyToBrush.Get("Border"), BorderThickness = new Thickness(1), FontSize = 13 };
        int cols = rows.Max(r => r.Length);
        for (int c = 0; c < cols; c++) table.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        for (int r = 0; r < rows.Count; r++)
        {
            var row = new TableRow();
            if (r == 0) { row.Background = ColorKeyToBrush.Get("SurfaceAlt"); row.FontWeight = FontWeights.SemiBold; }
            for (int c = 0; c < cols; c++)
            {
                var p = new Paragraph { Margin = new Thickness(0) };
                AddInlines(p.Inlines, c < rows[r].Length ? rows[r][c] : "", navigate);
                row.Cells.Add(new TableCell(p) { Padding = new Thickness(8, 5, 8, 5), BorderBrush = ColorKeyToBrush.Get("Border"), BorderThickness = new Thickness(0, 0, 1, 1) });
            }
            group.Rows.Add(row);
        }
        table.RowGroups.Add(group);
        return table;
    }

    private static void AddInlines(InlineCollection inlines, string text, Action<string> navigate)
    {
        int pos = 0;
        foreach (Match m in InlineRegex().Matches(text))
        {
            if (m.Index > pos) inlines.Add(new Run(text[pos..m.Index]));
            if (m.Groups["b"].Success)
            {
                var bold = new Bold();
                AddInlines(bold.Inlines, m.Groups["b"].Value, navigate);
                inlines.Add(bold);
            }
            else if (m.Groups["c"].Success)
                inlines.Add(new Run(m.Groups["c"].Value) { FontFamily = (FontFamily)Application.Current.FindResource("F.Mono"), FontSize = 12.5, Background = ColorKeyToBrush.Get("SurfaceAlt") });
            else if (m.Groups["lt"].Success)
            {
                string url = m.Groups["lu"].Value;
                var link = new Hyperlink(new Run(m.Groups["lt"].Value)) { Foreground = ColorKeyToBrush.Get("Accent"), Cursor = System.Windows.Input.Cursors.Hand };
                link.ToolTip = url.StartsWith("wiki:") ? "Open wiki page" : url;
                link.Click += (_, _) =>
                {
                    if (url.StartsWith("wiki:")) navigate(url[5..]);
                    else if (url.StartsWith("https://")) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }
                };
                inlines.Add(link);
            }
            else if (m.Groups["i"].Success)
                inlines.Add(new Italic(new Run(m.Groups["i"].Value)));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) inlines.Add(new Run(text[pos..]));
    }
}
