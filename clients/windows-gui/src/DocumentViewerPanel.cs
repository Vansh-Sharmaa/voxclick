using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace VoxClick.Windows.UI;

/// <summary>
/// Reusable document viewer surface for structured spreadsheets (CSV/XLSX),
/// Markdown/DOCX/text documents, and PDFs returned by
/// <c>read_document_structured</c> in <c>documents.py</c>. Hosted both by the
/// standalone <see cref="DocumentViewerWindow"/> and by the split workspace.
/// </summary>
public sealed class DocumentViewerPanel : UserControl
{
    private readonly TextBlock _titleText;
    private readonly TextBlock _metaText;
    private readonly Border _truncatedBadge;
    private readonly StackPanel _tabStrip = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
    };
    private readonly ScrollViewer _tabScroll;
    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly ScrollViewer _bodyScroll;
    private readonly Grid _webViewHost = new() { Visibility = Visibility.Collapsed };
    private readonly Button _copyButton;
    private readonly Button _togglePdfModeButton;

    private WebView2? _pdfWebView;
    private string _rawCopyText = string.Empty;
    private string? _pdfFilePath;
    private bool _showingWebView;
    private JsonElement? _lastRoot;
    private FileSystemWatcher? _watcher;
    private string? _watchedPath;
    private CancellationTokenSource? _reloadCts;

    /// <summary>Raised when the viewed document supplies a display title.</summary>
    public event Action<string>? TitleChanged;

    public DocumentViewerPanel(string? title = null)
    {
        _titleText = UiKit.Text(
            string.IsNullOrWhiteSpace(title) ? "Document" : title!,
            UiTextStyle.Title);
        _metaText = UiKit.Text("", UiTextStyle.Meta);

        _truncatedBadge = new Border
        {
            Background = UiKit.Brush("AppSurfaceRaisedBrush"),
            BorderBrush = UiKit.Brush("AppBorderStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = UiKit.Text("Truncated", UiTextStyle.Caption),
        };

        _copyButton = UiKit.SecondaryButton("Copy text", CopyAllText, AppIconKind.Copy);
        _togglePdfModeButton = UiKit.SecondaryButton("PDF view", TogglePdfView, AppIconKind.External);
        _togglePdfModeButton.Visibility = Visibility.Collapsed;

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { _titleText, _truncatedBadge },
        };

        var heading = new StackPanel
        {
            Spacing = 2,
            Children = { titleRow, _metaText },
        };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _togglePdfModeButton, _copyButton },
        };

        var headerGrid = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(heading, 0);
        Grid.SetColumn(actions, 1);
        headerGrid.Children.Add(heading);
        headerGrid.Children.Add(actions);

        _tabScroll = new ScrollViewer
        {
            Content = _tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
        };

        _bodyScroll = new ScrollViewer
        {
            Content = _body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(20, 16, 20, 24),
        };

        var rootGrid = new Grid
        {
            Background = UiKit.Brush("AppCanvasBrush"),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };

        var headerCard = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 14, 20, 12),
            Child = headerGrid,
        };

        var tabBar = new Border
        {
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 6, 20, 6),
            Child = _tabScroll,
        };

        Grid.SetRow(headerCard, 0);
        Grid.SetRow(tabBar, 1);
        Grid.SetRow(_bodyScroll, 2);
        Grid.SetRow(_webViewHost, 2);

        rootGrid.Children.Add(headerCard);
        rootGrid.Children.Add(tabBar);
        rootGrid.Children.Add(_bodyScroll);
        rootGrid.Children.Add(_webViewHost);

        UiKit.ApplyControlResources(rootGrid);
        Content = rootGrid;
        Unloaded += (_, _) => StopWatching();
    }

    /// <summary>Loads a structured JSON payload produced by <c>read_document_structured</c>.</summary>
    public void LoadStructuredJson(string json, string? sourceFilePath = null)
    {
        using var doc = JsonDocument.Parse(json);
        LoadStructured(doc.RootElement.Clone(), sourceFilePath);
    }

    /// <summary>Loads a structured <see cref="JsonElement"/> produced by <c>read_document_structured</c>.</summary>
    public void LoadStructured(JsonElement root, string? sourceFilePath = null)
    {
        _lastRoot = root;
        _pdfFilePath = sourceFilePath;
        if (!string.IsNullOrWhiteSpace(sourceFilePath) && sourceFilePath != _watchedPath)
        {
            SetupWatcher(sourceFilePath);
        }
        _showingWebView = false;
        _webViewHost.Visibility = Visibility.Collapsed;
        _bodyScroll.Visibility = Visibility.Visible;

        var kind = Str(root, "kind");
        var docType = Str(root, "type");
        var title = Str(root, "title");
        var truncated = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("truncated", out var tr)
            && tr.ValueKind == JsonValueKind.True;

        if (!string.IsNullOrWhiteSpace(title))
        {
            _titleText.Text = title;
            TitleChanged?.Invoke(title);
        }

        _truncatedBadge.Visibility = truncated ? Visibility.Visible : Visibility.Collapsed;
        _tabStrip.Children.Clear();
        _tabScroll.Visibility = Visibility.Collapsed;
        _body.Children.Clear();
        _togglePdfModeButton.Visibility = Visibility.Collapsed;

        switch (kind)
        {
            case "spreadsheet":
                RenderSpreadsheet(root, docType);
                break;
            case "pdf":
                RenderPdf(root);
                break;
            default:
                RenderDocument(root, docType);
                break;
        }
    }

    /// <summary>Displays plain or Markdown text directly without requiring JSON wrapping.</summary>
    public void LoadText(string title, string text, bool isMarkdown = true)
    {
        _lastRoot = null;
        _pdfFilePath = null;
        StopWatching();
        _showingWebView = false;
        _webViewHost.Visibility = Visibility.Collapsed;
        _bodyScroll.Visibility = Visibility.Visible;
        _togglePdfModeButton.Visibility = Visibility.Collapsed;
        _truncatedBadge.Visibility = Visibility.Collapsed;
        _tabStrip.Children.Clear();
        _tabScroll.Visibility = Visibility.Collapsed;

        _titleText.Text = string.IsNullOrWhiteSpace(title) ? "Document" : title;
        TitleChanged?.Invoke(_titleText.Text);
        _metaText.Text = isMarkdown ? "Markdown" : "Plain text";
        _rawCopyText = text ?? string.Empty;

        _body.Children.Clear();
        _body.Children.Add(UiKit.Card(
            isMarkdown ? BuildMarkdownContent(text ?? string.Empty) : SelectableText(text ?? string.Empty, UiTextStyle.Mono),
            padding: 16,
            radius: 10));
    }

    /// <summary>Stops any live file reload watcher (used when the panel is closed or hidden).</summary>
    public void StopWatching() => StopWatcher();

    private void RenderSpreadsheet(JsonElement root, string docType)
    {
        var sheets = Array(root, "sheets");
        _metaText.Text = $"{(string.IsNullOrWhiteSpace(docType) ? "Spreadsheet" : docType.ToUpperInvariant())} · {sheets.Length} sheet(s)";

        if (sheets.Length == 0)
        {
            _rawCopyText = string.Empty;
            _body.Children.Add(UiKit.Text("No rows to display.", UiTextStyle.Secondary));
            return;
        }

        if (sheets.Length > 1)
        {
            _tabScroll.Visibility = Visibility.Visible;
            for (var i = 0; i < sheets.Length; i++)
            {
                var idx = i;
                var name = Str(sheets[i], "name");
                if (string.IsNullOrWhiteSpace(name)) name = $"Sheet {i + 1}";
                var btn = UiKit.GhostButton(name, () => ShowSheet(sheets, idx));
                _tabStrip.Children.Add(btn);
            }
        }

        ShowSheet(sheets, 0);
    }

    private void ShowSheet(JsonElement[] sheets, int index)
    {
        if (index < 0 || index >= sheets.Length) return;
        _body.Children.Clear();

        for (var i = 0; i < _tabStrip.Children.Count; i++)
        {
            if (_tabStrip.Children[i] is Button b)
            {
                b.Background = i == index
                    ? UiKit.Brush("AppSurfaceRaisedBrush")
                    : new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0));
            }
        }

        var sheet = sheets[index];
        var rows = Array(sheet, "rows");
        var richCells = Array(sheet, "cells");
        if (rows.Length == 0 && richCells.Length == 0)
        {
            _rawCopyText = string.Empty;
            _body.Children.Add(UiKit.Text("Empty sheet.", UiTextStyle.Secondary));
            return;
        }

        // Prefer the rich `cells` payload (value + style) and fall back to `rows`.
        var values = new List<string[]>();
        var styles = new List<JsonElement?[]>();
        var maxCols = 0;
        var copyBuilder = new StringBuilder();
        var rowSource = richCells.Length > 0 ? richCells : rows;
        for (var r = 0; r < rowSource.Length; r++)
        {
            var rowEl = rowSource[r];
            if (rowEl.ValueKind != JsonValueKind.Array) continue;
            var count = rowEl.GetArrayLength();
            var cells = new string[count];
            var rowStyles = new JsonElement?[count];
            var c = 0;
            foreach (var cell in rowEl.EnumerateArray())
            {
                if (richCells.Length > 0)
                {
                    cells[c] = Str(cell, "v");
                    if (cell.ValueKind == JsonValueKind.Object && cell.TryGetProperty("s", out var st) && st.ValueKind == JsonValueKind.Object)
                        rowStyles[c] = st;
                }
                else
                {
                    cells[c] = cell.ValueKind == JsonValueKind.String ? (cell.GetString() ?? "") : cell.ToString();
                }
                c++;
            }
            if (count > maxCols) maxCols = count;
            values.Add(cells);
            styles.Add(rowStyles);
            copyBuilder.AppendLine(string.Join("\t", cells));
        }
        _rawCopyText = copyBuilder.ToString().TrimEnd();

        var colWidths = Array(sheet, "column_widths");
        var frozenRows = 0;
        if (sheet.ValueKind == JsonValueKind.Object && sheet.TryGetProperty("frozen", out var fz) && fz.ValueKind == JsonValueKind.Object
            && fz.TryGetProperty("rows", out var fr) && fr.ValueKind == JsonValueKind.Number)
            frozenRows = fr.GetInt32();

        // Merged ranges: map the top-left cell to its span and skip covered cells.
        var spans = new Dictionary<(int R, int C), (int RowSpan, int ColSpan)>();
        var covered = new HashSet<(int R, int C)>();
        foreach (var m in Array(sheet, "merges"))
        {
            if (m.ValueKind != JsonValueKind.String) continue;
            var range = m.GetString() ?? "";
            var parts = range.Split(':');
            if (parts.Length != 2) continue;
            var (r1, c1) = ParseCellRef(parts[0]);
            var (r2, c2) = ParseCellRef(parts[1]);
            if (r1 < 0 || c1 < 0 || r2 < r1 || c2 < c1) continue;
            if (r1 >= values.Count) continue;
            spans[(r1, c1)] = (Math.Min(r2, values.Count - 1) - r1 + 1, c2 - c1 + 1);
            for (var rr = r1; rr <= Math.Min(r2, values.Count - 1); rr++)
                for (var cc = c1; cc <= c2; cc++)
                    if (!(rr == r1 && cc == c1)) covered.Add((rr, cc));
        }

        var tableGrid = new Grid
        {
            BorderBrush = UiKit.Brush("AppBorderStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Background = UiKit.Brush("AppSurfaceBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        for (var c = 0; c < maxCols; c++)
        {
            double width = 96;
            if (c < colWidths.Length && colWidths[c].ValueKind == JsonValueKind.Number)
            {
                width = Math.Clamp(colWidths[c].GetDouble() * 7.2 + 18, 64, 420);
            }
            tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        }

        for (var r = 0; r < values.Count; r++)
        {
            tableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var isHeader = r < Math.Max(1, frozenRows);
            var rowBg = isHeader
                ? UiKit.Brush("AppSurfaceRaisedBrush")
                : (r % 2 == 1 ? UiKit.Brush("AppSurfaceBrush") : UiKit.Brush("AppSurfaceSunkenBrush"));

            for (var c = 0; c < maxCols; c++)
            {
                if (covered.Contains((r, c))) continue;
                var value = c < values[r].Length ? values[r][c] : "";
                var style = c < styles[r].Length ? styles[r][c] : null;

                var tb = SelectableText(value, isHeader ? UiTextStyle.BodyStrong : UiTextStyle.MonoSmall);
                tb.MaxWidth = 380;
                tb.TextWrapping = TextWrapping.Wrap;

                var cellBg = rowBg;
                if (style is JsonElement st)
                {
                    var bold = Bool(st, "b");
                    var italic = Bool(st, "i");
                    var underline = Bool(st, "u");
                    if (bold) tb.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    if (italic) tb.FontStyle = global::Windows.UI.Text.FontStyle.Italic;
                    if (underline) tb.TextDecorations = global::Windows.UI.Text.TextDecorations.Underline;
                    var fg = HexBrush(Str(st, "fg"));
                    if (fg != null) tb.Foreground = fg;
                    var bg = HexBrush(Str(st, "bg"));
                    if (bg != null) cellBg = bg;
                    var al = Str(st, "al");
                    if (al == "center") tb.TextAlignment = TextAlignment.Center;
                    else if (al == "right") tb.TextAlignment = TextAlignment.Right;
                }

                var cellBorder = new Border
                {
                    Background = cellBg,
                    BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                    Padding = new Thickness(10, 7, 10, 7),
                    Child = tb,
                };

                if (spans.TryGetValue((r, c), out var span))
                {
                    Grid.SetRowSpan(cellBorder, Math.Max(1, span.RowSpan));
                    Grid.SetColumnSpan(cellBorder, Math.Max(1, span.ColSpan));
                }
                Grid.SetRow(cellBorder, r);
                Grid.SetColumn(cellBorder, c);
                tableGrid.Children.Add(cellBorder);
            }
        }

        _body.Children.Add(tableGrid);
    }

    private static (int Row, int Col) ParseCellRef(string cellRef)
    {
        if (string.IsNullOrWhiteSpace(cellRef)) return (-1, -1);
        var col = 0;
        var i = 0;
        while (i < cellRef.Length && char.IsLetter(cellRef[i]))
        {
            col = col * 26 + (char.ToUpperInvariant(cellRef[i]) - 'A' + 1);
            i++;
        }
        if (i == 0 || !int.TryParse(cellRef[i..], out var row)) return (-1, -1);
        return (row - 1, col - 1);
    }

    private static bool Bool(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static SolidColorBrush? HexBrush(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        hex = hex.Trim().TrimStart('#');
        if (hex.Length == 8) hex = hex[2..];
        if (hex.Length != 6) return null;
        try
        {
            var r = Convert.ToByte(hex[..2], 16);
            var g = Convert.ToByte(hex[2..4], 16);
            var b = Convert.ToByte(hex[4..6], 16);
            return new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, r, g, b));
        }
        catch { return null; }
    }

    private void RenderPdf(JsonElement root)
    {
        var pages = Array(root, "pages");
        _metaText.Text = $"PDF · {pages.Length} page(s)";

        if (!string.IsNullOrWhiteSpace(_pdfFilePath) && File.Exists(_pdfFilePath))
        {
            _togglePdfModeButton.Visibility = Visibility.Visible;
        }

        if (pages.Length == 0)
        {
            _rawCopyText = string.Empty;
            _body.Children.Add(UiKit.Text("No extractable text on PDF pages.", UiTextStyle.Secondary));
            return;
        }

        var copyBuilder = new StringBuilder();
        foreach (var page in pages)
        {
            var pageNum = page.ValueKind == JsonValueKind.Object && page.TryGetProperty("page", out var p) && p.ValueKind == JsonValueKind.Number
                ? p.GetInt32()
                : 0;
            var text = Str(page, "text");
            copyBuilder.AppendLine($"--- Page {pageNum} ---");
            copyBuilder.AppendLine(text);

            var cardBody = new StackPanel { Spacing = 8 };
            cardBody.Children.Add(UiKit.Text($"Page {pageNum}", UiTextStyle.Meta));
            cardBody.Children.Add(SelectableText(
                string.IsNullOrWhiteSpace(text) ? "(No text on this page)" : text,
                string.IsNullOrWhiteSpace(text) ? UiTextStyle.Secondary : UiTextStyle.Body));

            _body.Children.Add(UiKit.Card(cardBody, padding: 16, radius: 10));
        }

        _rawCopyText = copyBuilder.ToString().TrimEnd();
    }

    private void RenderDocument(JsonElement root, string docType)
    {
        var sections = Array(root, "sections");
        var blocks = Array(root, "blocks");
        var label = string.IsNullOrWhiteSpace(docType) ? "Document" : docType.ToUpperInvariant();
        _metaText.Text = $"{label} · {sections.Length} section(s)";

        var isMarkdown = string.Equals(docType, "md", StringComparison.OrdinalIgnoreCase);
        var isCodeOrJson = string.Equals(docType, "json", StringComparison.OrdinalIgnoreCase);

        var copyBuilder = new StringBuilder();
        foreach (var sec in sections)
        {
            var heading = Str(sec, "heading");
            var text = Str(sec, "text");
            if (!string.IsNullOrWhiteSpace(heading)) copyBuilder.AppendLine(heading);
            if (!string.IsNullOrWhiteSpace(text)) copyBuilder.AppendLine(text);
            copyBuilder.AppendLine();
        }
        _rawCopyText = copyBuilder.ToString().TrimEnd();

        // Markdown arrives with renderable blocks (headings, tables, lists, code).
        if (isMarkdown && blocks.Length > 0)
        {
            _body.Children.Add(UiKit.Card(BuildBlocksContent(blocks), padding: 18, radius: 10));
            return;
        }

        if (sections.Length == 0)
        {
            _rawCopyText = string.Empty;
            _body.Children.Add(UiKit.Text("Document is empty.", UiTextStyle.Secondary));
            return;
        }

        foreach (var sec in sections)
        {
            var heading = Str(sec, "heading");
            var text = Str(sec, "text");
            var cardBody = new StackPanel { Spacing = 8 };
            if (!string.IsNullOrWhiteSpace(heading))
            {
                cardBody.Children.Add(UiKit.Text(heading, UiTextStyle.Section, wrap: true));
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                cardBody.Children.Add(isCodeOrJson
                    ? SelectableText(text, UiTextStyle.Mono)
                    : SelectableText(text, UiTextStyle.Body));
            }
            _body.Children.Add(UiKit.Card(cardBody, padding: 16, radius: 10));
        }
    }

    private UIElement BuildBlocksContent(JsonElement[] blocks)
    {
        var stack = new StackPanel { Spacing = 8 };
        foreach (var block in blocks)
        {
            if (block.ValueKind != JsonValueKind.Object) continue;
            switch (Str(block, "t"))
            {
                case "h":
                    var level = block.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.Number
                        ? lv.GetInt32() : 1;
                    var style = level <= 1 ? UiTextStyle.Title : (level == 2 ? UiTextStyle.Section : UiTextStyle.CardTitle);
                    stack.Children.Add(UiKit.Text(Str(block, "text"), style, wrap: true));
                    break;
                case "code":
                    stack.Children.Add(new Border
                    {
                        Background = UiKit.Brush("AppSurfaceSunkenBrush"),
                        BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(12, 8, 12, 8),
                        Child = SelectableText(Str(block, "text"), UiTextStyle.MonoSmall),
                    });
                    break;
                case "q":
                    stack.Children.Add(new Border
                    {
                        BorderBrush = UiKit.Brush("AppAccentBrush"),
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 2, 0, 2),
                        Child = SelectableText(Str(block, "text"), UiTextStyle.Secondary),
                    });
                    break;
                case "ul":
                case "ol":
                    var ordered = Str(block, "t") == "ol";
                    var items = Array(block, "items");
                    for (var i = 0; i < items.Length; i++)
                    {
                        var item = items[i].ValueKind == JsonValueKind.String ? items[i].GetString() ?? "" : "";
                        if (string.IsNullOrWhiteSpace(item)) continue;
                        stack.Children.Add(SelectableText((ordered ? $"{i + 1}. " : "• ") + item, UiTextStyle.Body));
                    }
                    break;
                case "table":
                    stack.Children.Add(BuildTable(block));
                    break;
                default:
                    stack.Children.Add(SelectableText(Str(block, "text"), UiTextStyle.Body));
                    break;
            }
        }
        return stack;
    }

    private UIElement BuildTable(JsonElement table)
    {
        var header = Array(table, "header");
        var rows = Array(table, "rows");
        var align = Array(table, "align");
        var ncols = header.Length;
        foreach (var row in rows)
        {
            if (row.ValueKind == JsonValueKind.Array && row.GetArrayLength() > ncols) ncols = row.GetArrayLength();
        }
        if (ncols == 0) return new StackPanel();

        var all = new List<string[]>();
        var headCells = new string[ncols];
        for (var c = 0; c < ncols; c++)
            headCells[c] = c < header.Length && header[c].ValueKind == JsonValueKind.String ? header[c].GetString() ?? "" : "";
        all.Add(headCells);
        foreach (var row in rows)
        {
            var cells = new string[ncols];
            var i = 0;
            if (row.ValueKind == JsonValueKind.Array)
            {
                foreach (var cell in row.EnumerateArray())
                {
                    if (i >= ncols) break;
                    cells[i++] = cell.ValueKind == JsonValueKind.String ? cell.GetString() ?? "" : cell.ToString();
                }
            }
            all.Add(cells);
        }

        var grid = new Grid
        {
            BorderBrush = UiKit.Brush("AppBorderStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Background = UiKit.Brush("AppSurfaceBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        for (var c = 0; c < ncols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 84 });

        for (var r = 0; r < all.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < ncols; c++)
            {
                var tb = SelectableText(all[r][c], r == 0 ? UiTextStyle.BodyStrong : UiTextStyle.Body);
                tb.MaxWidth = 320;
                tb.TextWrapping = TextWrapping.Wrap;
                var a = c < align.Length && align[c].ValueKind == JsonValueKind.String ? align[c].GetString() : "left";
                if (a == "center") tb.TextAlignment = TextAlignment.Center;
                else if (a == "right") tb.TextAlignment = TextAlignment.Right;

                var border = new Border
                {
                    Background = r == 0 ? UiKit.Brush("AppSurfaceRaisedBrush") : (r % 2 == 1 ? UiKit.Brush("AppSurfaceBrush") : UiKit.Brush("AppSurfaceSunkenBrush")),
                    BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                    Padding = new Thickness(10, 6, 10, 6),
                    Child = tb,
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }
        return grid;
    }

    private UIElement BuildMarkdownContent(string markdown)
    {
        var stack = new StackPanel { Spacing = 6 };
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inCode = false;
        var codeBuffer = new StringBuilder();
        var paraBuffer = new StringBuilder();

        void FlushParagraph()
        {
            if (paraBuffer.Length == 0) return;
            stack.Children.Add(SelectableText(paraBuffer.ToString().TrimEnd(), UiTextStyle.Body));
            paraBuffer.Clear();
        }

        void FlushCode()
        {
            if (codeBuffer.Length == 0) return;
            stack.Children.Add(new Border
            {
                Background = UiKit.Brush("AppSurfaceSunkenBrush"),
                BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Child = SelectableText(codeBuffer.ToString().TrimEnd(), UiTextStyle.MonoSmall),
            });
            codeBuffer.Clear();
        }

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                if (inCode)
                {
                    FlushCode();
                    inCode = false;
                }
                else
                {
                    inCode = true;
                }
                continue;
            }

            if (inCode)
            {
                codeBuffer.AppendLine(line);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                continue;
            }

            if (trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                FlushParagraph();
                var text = trimmed.TrimStart('#').Trim();
                stack.Children.Add(SelectableText(text, UiTextStyle.CardTitle));
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                stack.Children.Add(SelectableText($"• {trimmed[2..]}", UiTextStyle.Body));
                continue;
            }

            paraBuffer.AppendLine(line);
        }

        FlushParagraph();
        FlushCode();
        return stack;
    }

    private static TextBlock SelectableText(string text, UiTextStyle style)
    {
        var tb = UiKit.Text(text, style, wrap: true);
        tb.IsTextSelectionEnabled = true;
        return tb;
    }

    private void TogglePdfView() => _ = TogglePdfViewAsync();

    private async Task TogglePdfViewAsync()
    {
        if (string.IsNullOrWhiteSpace(_pdfFilePath) || !File.Exists(_pdfFilePath)) return;

        if (_showingWebView)
        {
            _showingWebView = false;
            _webViewHost.Visibility = Visibility.Collapsed;
            _bodyScroll.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            if (_pdfWebView == null)
            {
                _pdfWebView = new WebView2();
                _webViewHost.Children.Add(_pdfWebView);
                await _pdfWebView.EnsureCoreWebView2Async();
            }

            _pdfWebView.Source = new Uri(_pdfFilePath);
            _showingWebView = true;
            _bodyScroll.Visibility = Visibility.Collapsed;
            _webViewHost.Visibility = Visibility.Visible;
        }
        catch
        {
            _showingWebView = false;
            _webViewHost.Visibility = Visibility.Collapsed;
            _bodyScroll.Visibility = Visibility.Visible;
        }
    }

    private void SetupWatcher(string path)
    {
        StopWatcher();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) return;
            _watcher = new FileSystemWatcher(dir, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += (_, _) => QueueReload();
            _watcher.Created += (_, _) => QueueReload();
            _watcher.Renamed += (_, _) => QueueReload();
            _watchedPath = path;
        }
        catch
        {
            _watcher = null;
            _watchedPath = null;
        }
    }

    private void StopWatcher()
    {
        try
        {
            _reloadCts?.Cancel();
            _reloadCts = null;
            _watcher?.Dispose();
        }
        catch { }
        _watcher = null;
        _watchedPath = null;
    }

    private void QueueReload()
    {
        _reloadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _reloadCts = cts;
        _ = ReloadAfterAsync(cts.Token);
    }

    private async Task ReloadAfterAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(300, token);
        }
        catch
        {
            return;
        }
        var path = _watchedPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var res = await BrainCli.RunAsync("document", path, "--structured", "--json");
            if (token.IsCancellationRequested || res == null || res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.Stdout)) return;
            using var doc = JsonDocument.Parse(res.Stdout);
            var root = doc.RootElement.Clone();
            DispatcherQueue.TryEnqueue(() => LoadStructured(root, path));
        }
        catch
        {
            // A failed background reload keeps the last good rendering on screen.
        }
    }

    private void CopyAllText()
    {
        if (string.IsNullOrEmpty(_rawCopyText)) return;
        var pkg = new DataPackage();
        pkg.SetText(_rawCopyText);
        Clipboard.SetContent(pkg);
    }

    private static JsonElement[] Array(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return System.Array.Empty<JsonElement>();
        }

        var rows = new JsonElement[value.GetArrayLength()];
        var i = 0;
        foreach (var row in value.EnumerateArray())
        {
            rows[i++] = row;
        }
        return rows;
    }

    private static string Str(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";
}
