using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace VoxClick.Windows.UI;

/// <summary>
/// Dark-themed document viewer for structured spreadsheets (CSV/XLSX),
/// Markdown/DOCX/text documents, and PDFs returned by
/// <c>read_document_structured</c> in <c>documents.py</c>.
/// </summary>
public sealed partial class DocumentViewerWindow : Window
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

    public DocumentViewerWindow(string? title = null)
    {
        UiKit.ConfigureWindow(
            this,
            string.IsNullOrWhiteSpace(title) ? "Document Viewer" : title!,
            920,
            680,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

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
        UiKit.AddEscapeAccelerator(rootGrid, Close);
        Content = rootGrid;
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
            Title = title;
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
        _showingWebView = false;
        _webViewHost.Visibility = Visibility.Collapsed;
        _bodyScroll.Visibility = Visibility.Visible;
        _togglePdfModeButton.Visibility = Visibility.Collapsed;
        _truncatedBadge.Visibility = Visibility.Collapsed;
        _tabStrip.Children.Clear();
        _tabScroll.Visibility = Visibility.Collapsed;

        _titleText.Text = string.IsNullOrWhiteSpace(title) ? "Document" : title;
        Title = _titleText.Text;
        _metaText.Text = isMarkdown ? "Markdown" : "Plain text";
        _rawCopyText = text ?? string.Empty;

        _body.Children.Clear();
        _body.Children.Add(UiKit.Card(
            isMarkdown ? BuildMarkdownContent(text ?? string.Empty) : SelectableText(text ?? string.Empty, UiTextStyle.Mono),
            padding: 16,
            radius: 10));
    }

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
        if (rows.Length == 0)
        {
            _rawCopyText = string.Empty;
            _body.Children.Add(UiKit.Text("Empty sheet.", UiTextStyle.Secondary));
            return;
        }

        var maxCols = 0;
        var parsedRows = new List<string[]>(rows.Length);
        var copyBuilder = new StringBuilder();
        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Array) continue;
            var cells = new string[row.GetArrayLength()];
            var c = 0;
            foreach (var cell in row.EnumerateArray())
            {
                cells[c++] = cell.ValueKind == JsonValueKind.String ? (cell.GetString() ?? "") : cell.ToString();
            }
            if (cells.Length > maxCols) maxCols = cells.Length;
            parsedRows.Add(cells);
            copyBuilder.AppendLine(string.Join("\t", cells));
        }
        _rawCopyText = copyBuilder.ToString().TrimEnd();

        var tableGrid = new Grid
        {
            BorderBrush = UiKit.Brush("AppBorderStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Background = UiKit.Brush("AppSurfaceBrush"),
        };

        for (var c = 0; c < maxCols; c++)
        {
            tableGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto,
                MinWidth = 96,
            });
        }

        for (var r = 0; r < parsedRows.Count; r++)
        {
            tableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var isHeader = r == 0;
            var rowBg = isHeader
                ? UiKit.Brush("AppSurfaceRaisedBrush")
                : (r % 2 == 1 ? UiKit.Brush("AppSurfaceBrush") : UiKit.Brush("AppSurfaceSunkenBrush"));

            var rowCells = parsedRows[r];
            for (var c = 0; c < maxCols; c++)
            {
                var value = c < rowCells.Length ? rowCells[c] : "";
                var tb = SelectableText(value, isHeader ? UiTextStyle.BodyStrong : UiTextStyle.MonoSmall);
                tb.MaxWidth = 360;
                tb.TextWrapping = TextWrapping.Wrap;

                var cellBorder = new Border
                {
                    Background = rowBg,
                    BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                    BorderThickness = new Thickness(
                        c == 0 ? 0 : 1,
                        r == 0 ? 0 : 1,
                        0,
                        0),
                    Padding = new Thickness(10, 7, 10, 7),
                    Child = tb,
                };
                Grid.SetRow(cellBorder, r);
                Grid.SetColumn(cellBorder, c);
                tableGrid.Children.Add(cellBorder);
            }
        }

        _body.Children.Add(tableGrid);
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
        var label = string.IsNullOrWhiteSpace(docType) ? "Document" : docType.ToUpperInvariant();
        _metaText.Text = $"{label} · {sections.Length} section(s)";

        if (sections.Length == 0)
        {
            _rawCopyText = string.Empty;
            _body.Children.Add(UiKit.Text("Document is empty.", UiTextStyle.Secondary));
            return;
        }

        var isMarkdown = string.Equals(docType, "md", StringComparison.OrdinalIgnoreCase);
        var isCodeOrJson = string.Equals(docType, "json", StringComparison.OrdinalIgnoreCase);
        var copyBuilder = new StringBuilder();

        foreach (var sec in sections)
        {
            var heading = Str(sec, "heading");
            var text = Str(sec, "text");
            if (!string.IsNullOrWhiteSpace(heading))
            {
                copyBuilder.AppendLine(heading);
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                copyBuilder.AppendLine(text);
            }
            copyBuilder.AppendLine();

            var cardBody = new StackPanel { Spacing = 8 };
            if (!string.IsNullOrWhiteSpace(heading))
            {
                cardBody.Children.Add(UiKit.Text(heading, UiTextStyle.Section, wrap: true));
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                cardBody.Children.Add(isMarkdown
                    ? BuildMarkdownContent(text)
                    : SelectableText(text, isCodeOrJson ? UiTextStyle.Mono : UiTextStyle.Body));
            }

            _body.Children.Add(UiKit.Card(cardBody, padding: 16, radius: 10));
        }

        _rawCopyText = copyBuilder.ToString().TrimEnd();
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
