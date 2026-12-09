using System.Text;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using HIDE.Editor;

namespace Voltrix.Filewave;

/// <summary>HIDE-Lite inside Filewave: HIDE's editor surface on one file, with save, undo/redo, wrap and "Open in HIDE".</summary>
public partial class MainWindow
{
    private const long HideLiteMaxBytes = 5 * 1024 * 1024;

    // Text underneath, but their default application renders them, so they are not taken over.
    private static readonly string[] NotForEditor = [".pdf", ".svg", ".html", ".htm", ".xhtml", ".mhtml", ".rtf", ".eps", ".ps"];

    private PlainEditorSurface? _editor;
    private string _editorPath = "";
    private string _editorSaved = "";
    private Encoding _editorEncoding = new UTF8Encoding(false);

    private bool IsEditorOpen => EditorLayer.IsVisible;
    private bool IsEditorDirty => _editor is not null && _editor.Text != _editorSaved;

    private static bool IsForHideLite(string path)
    {
        if (NotForEditor.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) return false;
        var file = new FileInfo(path);
        return file.Exists && file.Length <= HideLiteMaxBytes && VoltrixApps.LooksLikeText(path);
    }

    private bool TryOpenHideLite(string path)
    {
        if (!IsForHideLite(path)) return false;
        var bytes = File.ReadAllBytes(path);
        string text;
        Encoding encoding;
        try
        {
            var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            encoding = new UTF8Encoding(bom, throwOnInvalidBytes: true);
            text = encoding.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        }
        catch (DecoderFallbackException) { return false; }     // another encoding: saving here would damage it

        _editorPath = path;
        _editorEncoding = encoding;
        _editor = new PlainEditorSurface { Text = text };
        _editor.ApplyAppearance("JetBrains Mono, Cascadia Code, Consolas, monospace", 10.5f, 4, EditorWrapToggle.IsChecked == true);
        // The line endings the box reports are the file's own, so an untouched file is never "modified".
        _editorSaved = _editor.Text;
        _editor.TextChanged += UpdateEditorTitle;
        _editor.CaretMoved += (line, column) => EditorCaretText.Text = $"Ln {line + 1}, Col {column + 1}";
        EditorCaretText.Text = "Ln 1, Col 1";
        EditorHost.Child = _editor;
        EditorLayer.IsVisible = true;
        UpdateEditorTitle();
        _editor.FocusEditor();
        SetStatus($"Opened {Path.GetFileName(path)} with HIDE-Lite");
        return true;
    }

    private void UpdateEditorTitle() =>
        EditorTitleText.Text = Path.GetFileName(_editorPath) + (IsEditorDirty ? "  •" : "");

    private bool SaveEditor()
    {
        if (_editor is null) return false;
        try
        {
            var text = _editor.Text;
            File.WriteAllText(_editorPath, text, _editorEncoding);
            _editorSaved = text;
            UpdateEditorTitle();
            SetStatus($"Saved {Path.GetFileName(_editorPath)}");
            _ = LoadEntriesAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage("Could not save file", $"{Path.GetFileName(_editorPath)}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Closes the editor. With unsaved changes the first try only warns; a second one discards them.</summary>
    private void CloseEditor()
    {
        if (IsEditorDirty && !EditorDiscardHint.IsVisible)
        {
            EditorDiscardHint.IsVisible = true;
            return;
        }
        EditorDiscardHint.IsVisible = false;
        EditorLayer.IsVisible = false;
        EditorHost.Child = null;
        _editor = null;
        _editorPath = "";
        FilesList.Focus();
    }

    private void EditorKeyDown(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key == Key.Escape) { CloseEditor(); e.Handled = true; return; }
        EditorDiscardHint.IsVisible = false;
        if (ctrl && e.Key == Key.S) { SaveEditor(); e.Handled = true; }
        else if (ctrl && e.Key == Key.W) { CloseEditor(); e.Handled = true; }
    }

    private void EditorSave_Click(object? sender, RoutedEventArgs e) => SaveEditor();
    private void EditorUndo_Click(object? sender, RoutedEventArgs e) => _editor?.Undo();
    private void EditorRedo_Click(object? sender, RoutedEventArgs e) => _editor?.Redo();
    private void EditorClose_Click(object? sender, RoutedEventArgs e) => CloseEditor();

    private void EditorWrap_Click(object? sender, RoutedEventArgs e)
    {
        if (_editor is not null) _editor.TextWrapping = EditorWrapToggle.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    private void EditorOpenInHide_Click(object? sender, RoutedEventArgs e)
    {
        if (IsEditorDirty && !SaveEditor()) return;
        try
        {
            VoltrixApps.OpenInIde([_editorPath]);
            CloseEditor();
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowMessage("Could not open HIDE", ex.Message);
        }
    }
}
