using System.Text.Json;
using Microsoft.UI.Xaml;

namespace VoxClick.Windows.UI;

/// <summary>
/// Dark-themed document viewer for structured spreadsheets (CSV/XLSX),
/// Markdown/DOCX/text documents, and PDFs returned by
/// <c>read_document_structured</c> in <c>documents.py</c>. Thin window wrapper
/// around <see cref="DocumentViewerPanel"/>.
/// </summary>
public sealed partial class DocumentViewerWindow : Window
{
    private readonly DocumentViewerPanel _panel;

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

        _panel = new DocumentViewerPanel(title);
        _panel.TitleChanged += t => Title = t;
        UiKit.AddEscapeAccelerator(_panel, Close);
        Content = _panel;
        Closed += (_, _) => _panel.StopWatching();
    }

    /// <summary>Loads a structured JSON payload produced by <c>read_document_structured</c>.</summary>
    public void LoadStructuredJson(string json, string? sourceFilePath = null)
        => _panel.LoadStructuredJson(json, sourceFilePath);

    /// <summary>Loads a structured <see cref="JsonElement"/> produced by <c>read_document_structured</c>.</summary>
    public void LoadStructured(JsonElement root, string? sourceFilePath = null)
        => _panel.LoadStructured(root, sourceFilePath);

    /// <summary>Displays plain or Markdown text directly without requiring JSON wrapping.</summary>
    public void LoadText(string title, string text, bool isMarkdown = true)
        => _panel.LoadText(title, text, isMarkdown);
}
