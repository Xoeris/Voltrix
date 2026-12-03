using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Voltrix.Terminal;

/// <summary>A terminal pane: pseudo-terminal, emulator and Avalonia renderer in one control.</summary>
internal sealed class TerminalView : Control
{
    private const double PaddingPx = 6;

    private readonly TerminalEmulator _emulator;
    private PtySession? _pty;
    private readonly StringBuilder _pendingInput = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(530) };
    private readonly Dictionary<uint, IBrush> _brushes = [];
    private readonly string[] _command;
    private readonly string _workingDirectory;

    private Typeface _typeface = new(new FontFamily("JetBrainsMono Nerd Font Mono, JetBrainsMono NFM, Adwaita Mono, DejaVu Sans Mono, monospace"));
    private Typeface _boldTypeface;
    private double _fontSize = 14;
    private double _cellWidth = 8, _cellHeight = 18;
    private int _cols = 80, _rows = 24;
    private long _renderedRevision = -1;
    private int _scrollOffset;
    private bool _cursorOn = true;
    private bool _exited;
    private bool _dropHint, _dropCtrl;

    private bool _selecting, _hasSelection;
    private (string Url, int Row, int Col)? _pressedLink;
    private bool _overLink;
    private int _anchorRow, _anchorCol, _focusRow, _focusCol;
    private int _clickCount;
    private DateTime _lastClick;

    public event Action<string>? TitleChanged;
    public event Action? ProcessExited;
    public event Action<double>? FontSizeChanged;
    /// <summary>A short message for the window to show (for example what a drop did).</summary>
    public event Action<string>? Notice;

    public string Title { get; private set; } = "XCU";
    public double FontSizeValue => _fontSize;
    public bool HasExited => _exited;
    public bool HasRunningCommand => !_exited && _pty is not null && !_pty.ShellIsForeground;
    public string? ForegroundCommandName => HasRunningCommand ? _pty?.ForegroundCommandName() : null;
    public string? WorkingDirectory => GetWorkingDirectory();

    public TerminalView(string[] command, string workingDirectory, double fontSize)
    {
        _command = command;
        _workingDirectory = workingDirectory;
        _fontSize = fontSize;
        _boldTypeface = new Typeface(_typeface.FontFamily, FontStyle.Normal, FontWeight.Bold);
        _emulator = new TerminalEmulator(_cols, _rows);
        _emulator.TitleChanged += title => Dispatcher.UIThread.Post(() => { Title = string.IsNullOrWhiteSpace(title) ? "XCU" : title; TitleChanged?.Invoke(Title); });
        _emulator.Reply += data => _pty?.Write(data);
        _emulator.ScrollbackTrimmed += () => { _hasSelection = false; _scrollOffset = Math.Min(_scrollOffset, _emulator.ScrollbackCount); };
        Focusable = true;
        IsTabStop = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.None);
        MeasureCell();

        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "Copy" };
        copy.Click += async (_, _) => await CopySelectionAsync();
        var paste = new MenuItem { Header = "Paste" };
        paste.Click += async (_, _) => await PasteAsync();
        var all = new MenuItem { Header = "Select all" };
        all.Click += (_, _) => SelectAll();
        var clear = new MenuItem { Header = "Clear tab" };
        clear.Click += (_, _) => ClearTab();
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        menu.Items.Add(new Separator());
        menu.Items.Add(all);
        menu.Items.Add(clear);
        ContextMenu = menu;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => { _dropHint = false; InvalidateVisual(); });
        AddHandler(DragDrop.DropEvent, OnFileDrop);

        _timer.Tick += (_, _) =>
        {
            if (_renderedRevision != _emulator.Revision) InvalidateVisual();
        };
        _blink.Tick += (_, _) => { _cursorOn = !_cursorOn; InvalidateVisual(); };
        TerminalTheme.Changed += OnThemeChanged;
    }

    private void OnThemeChanged()
    {
        _textCache.Clear();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
        _blink.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
        _blink.Stop();
    }

    public void Shutdown()
    {
        TerminalTheme.Changed -= OnThemeChanged;
        _timer.Stop();
        _blink.Stop();
        _pty?.Dispose();
        _pty = null;
    }

    // ------------------------------------------------------------------ layout

    private void MeasureCell()
    {
        var sample = new FormattedText("MMMMMMMMMM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, Brushes.White);
        _cellWidth = Math.Max(1, sample.Width / 10);
        _cellHeight = Math.Max(1, Math.Ceiling(sample.Height));
    }

    public void SetFontSize(double size)
    {
        size = Math.Clamp(size, 8, 40);
        if (Math.Abs(size - _fontSize) < 0.01) return;
        _fontSize = size;
        _textCache.Clear();
        MeasureCell();
        ApplySize(Bounds.Size);
        InvalidateVisual();
        FontSizeChanged?.Invoke(_fontSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ApplySize(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    private void ApplySize(Size size)
    {
        var cols = Math.Max(2, (int)((size.Width - PaddingPx * 2) / _cellWidth));
        var rows = Math.Max(1, (int)((size.Height - PaddingPx * 2) / _cellHeight));
        if (_pty is null && !_exited)
        {
            _cols = cols; _rows = rows;
            _emulator.Resize(cols, rows);
            try
            {
                _pty = PtySession.Start(_command, _workingDirectory, cols, rows);
                _pty.DataReceived += (buffer, count) => _emulator.Feed(buffer, count);
                _pty.Exited += () => Dispatcher.UIThread.Post(() => { _exited = true; ProcessExited?.Invoke(); });
                if (_pendingInput.Length > 0) { Send(_pendingInput.ToString()); _pendingInput.Clear(); }
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _exited = true;
                _emulator.Feed(Encoding.UTF8.GetBytes($"Could not start the shell: {ex.Message}\r\n"), Encoding.UTF8.GetByteCount($"Could not start the shell: {ex.Message}\r\n"));
            }
            return;
        }
        if (cols == _cols && rows == _rows) return;
        _cols = cols; _rows = rows;
        _emulator.Resize(cols, rows);
        _pty?.Resize(cols, rows, (int)size.Width, (int)size.Height);
        _scrollOffset = Math.Min(_scrollOffset, _emulator.ScrollbackCount);
    }

    // ------------------------------------------------------------------ rendering

    private IBrush Brush(uint packed)
    {
        if (!_brushes.TryGetValue(packed, out var brush))
        {
            brush = new SolidColorBrush(TerminalTheme.ToColor(packed));
            if (_brushes.Count > 2048) _brushes.Clear();
            _brushes[packed] = brush;
        }
        return brush;
    }

    private static uint Pack(Color color) => 0xFF000000u | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private static uint Dim(uint color)
    {
        var bg = TerminalTheme.Background;
        var r = (((color >> 16) & 0xFF) * 6 + (uint)bg.R * 4) / 10;
        var g = (((color >> 8) & 0xFF) * 6 + (uint)bg.G * 4) / 10;
        var b = ((color & 0xFF) * 6 + (uint)bg.B * 4) / 10;
        return 0xFF000000u | (r << 16) | (g << 8) | b;
    }

    public override void Render(DrawingContext context)
    {
        RenderTerminal(context);
        if (_dropHint) DrawDropHint(context);
    }

    private void RenderTerminal(DrawingContext context)
    {
        var defaultBg = Pack(TerminalTheme.Background);
        var defaultFg = Pack(TerminalTheme.Foreground);
        lock (_emulator.Sync)
        {
            _renderedRevision = _emulator.Revision;
            var reverse = _emulator.ReverseVideo;
            context.FillRectangle(Brush(reverse ? defaultFg : defaultBg), new Rect(Bounds.Size));

            var rows = Math.Min(_rows, _emulator.Rows);
            var cols = Math.Min(_cols, _emulator.Cols);
            var cursorVisible = _emulator.CursorVisible && _scrollOffset == 0;
            var baseAbsolute = _emulator.ScrollbackCount - _scrollOffset;
            var selection = NormalizedSelection();
            var runText = new StringBuilder();

            for (var row = 0; row < rows; row++)
            {
                var line = _emulator.GetViewLine(row, _scrollOffset);
                var y = PaddingPx + row * _cellHeight;
                var absolute = baseAbsolute + row;

                // Backgrounds, with runs of identical colours merged.
                var runStart = 0;
                uint runColor = 0;
                bool runHas = false;
                for (var x = 0; x <= cols; x++)
                {
                    uint color = 0;
                    var has = false;
                    if (x < cols && x < line.Length)
                    {
                        var cell = line[x];
                        ResolveColors(cell, reverse, defaultFg, defaultBg, out _, out var bg);
                        if (bg != (reverse ? defaultFg : defaultBg)) { color = bg; has = true; }
                    }
                    if (has && runHas && color == runColor) continue;
                    if (runHas)
                        context.FillRectangle(Brush(runColor), new Rect(PaddingPx + runStart * _cellWidth, y, (x - runStart) * _cellWidth, _cellHeight));
                    runStart = x; runColor = color; runHas = has;
                }

                if (selection is { } sel)
                {
                    for (var x = 0; x < cols; x++)
                        if (IsSelected(sel, absolute, x))
                            context.FillRectangle(new SolidColorBrush(TerminalTheme.Selection), new Rect(PaddingPx + x * _cellWidth, y, _cellWidth, _cellHeight));
                }

                // Text.
                for (var x = 0; x < cols && x < line.Length;)
                {
                    var cell = line[x];
                    if ((cell.Attr & CellAttr.WideTail) != 0 || cell.Ch == ' ' || cell.Ch == 0 || (cell.Attr & CellAttr.Hidden) != 0) { x++; continue; }
                    ResolveColors(cell, reverse, defaultFg, defaultBg, out var fg, out _);
                    var style = cell.Attr & (CellAttr.Bold | CellAttr.Italic | CellAttr.Underline | CellAttr.Strike | CellAttr.Dim);
                    if (cell.Ch < 0x80)
                    {
                        runText.Clear();
                        var end = x;
                        while (end < cols && end < line.Length)
                        {
                            var next = line[end];
                            if (next.Ch < 0x20 || next.Ch >= 0x80 || (next.Attr & (CellAttr.WideTail | CellAttr.Hidden)) != 0) break;
                            ResolveColors(next, reverse, defaultFg, defaultBg, out var nextFg, out _);
                            if (nextFg != fg || (next.Attr & (CellAttr.Bold | CellAttr.Italic | CellAttr.Underline | CellAttr.Strike | CellAttr.Dim)) != style) break;
                            runText.Append((char)next.Ch);
                            end++;
                        }
                        DrawText(context, runText.ToString(), x, y, fg, style, end - x);
                        x = end;
                    }
                    else
                    {
                        var width = (cell.Attr & CellAttr.Wide) != 0 ? 2 : 1;
                        DrawText(context, char.ConvertFromUtf32(cell.Ch is >= 0xD800 and <= 0xDFFF or > 0x10FFFF ? 0xFFFD : cell.Ch), x, y, fg, style, width);
                        x += width;
                    }
                }
            }

            if (cursorVisible && _emulator.CursorY < rows && (IsFocused || true))
            {
                var cx = PaddingPx + Math.Min(_emulator.CursorX, cols - 1) * _cellWidth;
                var cy = PaddingPx + _emulator.CursorY * _cellHeight;
                var cursorBrush = new SolidColorBrush(TerminalTheme.Cursor);
                if (IsFocused)
                {
                    if (_cursorOn)
                    {
                        context.FillRectangle(cursorBrush, new Rect(cx, cy, _cellWidth, _cellHeight));
                        var cell = _emulator.GetViewLine(_emulator.CursorY, 0)[Math.Min(_emulator.CursorX, cols - 1)];
                        if (cell.Ch > 0x20 && cell.Ch != 0x7F)
                            DrawText(context, char.ConvertFromUtf32(cell.Ch is >= 0xD800 and <= 0xDFFF or > 0x10FFFF ? 0xFFFD : cell.Ch), (int)((cx - PaddingPx) / _cellWidth), cy, Pack(TerminalTheme.Background), cell.Attr & CellAttr.Bold, 1);
                    }
                }
                else context.DrawRectangle(null, new Pen(cursorBrush, 1), new Rect(cx + 0.5, cy + 0.5, _cellWidth - 1, _cellHeight - 1));
            }
        }
    }

    private void DrawDropHint(DrawingContext context)
    {
        var accent = Voltrix.Shared.AccentTheme.Solid();
        context.DrawRectangle(null, new Pen(accent, 2), new Rect(2, 2, Math.Max(0, Bounds.Width - 4), Math.Max(0, Bounds.Height - 4)));
        var message = _dropCtrl ? "Release to paste the file contents  (images go to the clipboard)" : "Release to insert the path   ·   hold Ctrl to paste the contents";
        var text = new FormattedText(message, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 13,
            new SolidColorBrush(Color.Parse("#14110A")));
        var box = new Rect(12, 12, text.Width + 24, text.Height + 14);
        context.DrawRectangle(accent, null, box, 8, 8);
        context.DrawText(text, new Point(box.X + 12, box.Y + 7));
    }

    private void ResolveColors(Cell cell, bool reverse, uint defaultFg, uint defaultBg, out uint fg, out uint bg)
    {
        var dFg = reverse ? defaultBg : defaultFg;
        var dBg = reverse ? defaultFg : defaultBg;
        fg = cell.Fg == 0 ? dFg : cell.Fg;
        bg = cell.Bg == 0 ? dBg : cell.Bg;
        if ((cell.Attr & CellAttr.Inverse) != 0) (fg, bg) = (bg, fg);
        if ((cell.Attr & CellAttr.Dim) != 0) fg = Dim(fg);
    }

    // Building a FormattedText is the expensive part of a repaint. Screens are mostly unchanged between frames (a spinner
    // redraws one cell), so identical runs are laid out once and reused.
    private readonly Dictionary<(string Text, uint Fg, int Style), FormattedText> _textCache = [];
    private Typeface _italicTypeface, _boldItalicTypeface;

    private Typeface TypefaceFor(CellAttr style)
    {
        var bold = (style & CellAttr.Bold) != 0;
        if ((style & CellAttr.Italic) == 0) return bold ? _boldTypeface : _typeface;
        if (_italicTypeface == default)
        {
            _italicTypeface = new Typeface(_typeface.FontFamily, FontStyle.Italic, FontWeight.Normal);
            _boldItalicTypeface = new Typeface(_typeface.FontFamily, FontStyle.Italic, FontWeight.Bold);
        }
        return bold ? _boldItalicTypeface : _italicTypeface;
    }

    private void DrawText(DrawingContext context, string text, int column, double y, uint fg, CellAttr style, int cells)
    {
        var x = PaddingPx + column * _cellWidth;
        var brush = Brush(fg);
        var key = (text, fg, (int)(style & (CellAttr.Bold | CellAttr.Italic)));
        if (!_textCache.TryGetValue(key, out var formatted))
        {
            if (_textCache.Count > 6000) _textCache.Clear();
            formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TypefaceFor(style), _fontSize, brush);
            _textCache[key] = formatted;
        }
        context.DrawText(formatted, new Point(x, y + Math.Max(0, (_cellHeight - formatted.Height) / 2)));
        if ((style & CellAttr.Underline) != 0)
            context.DrawLine(new Pen(brush, 1), new Point(x, y + _cellHeight - 2), new Point(x + cells * _cellWidth, y + _cellHeight - 2));
        if ((style & CellAttr.Strike) != 0)
            context.DrawLine(new Pen(brush, 1), new Point(x, y + _cellHeight / 2), new Point(x + cells * _cellWidth, y + _cellHeight / 2));
    }

    // ------------------------------------------------------------------ selection

    private (int StartRow, int StartCol, int EndRow, int EndCol)? NormalizedSelection()
    {
        if (!_hasSelection) return null;
        var (r1, c1, r2, c2) = (_anchorRow, _anchorCol, _focusRow, _focusCol);
        if (r1 > r2 || (r1 == r2 && c1 > c2)) (r1, c1, r2, c2) = (r2, c2, r1, c1);
        return (r1, c1, r2, c2);
    }

    private static bool IsSelected((int StartRow, int StartCol, int EndRow, int EndCol) s, int row, int col)
    {
        if (row < s.StartRow || row > s.EndRow) return false;
        if (row == s.StartRow && col < s.StartCol) return false;
        if (row == s.EndRow && col > s.EndCol) return false;
        return true;
    }

    private (int Row, int Col) CellAt(Point point)
    {
        var col = Math.Clamp((int)((point.X - PaddingPx) / _cellWidth), 0, _cols - 1);
        var row = Math.Clamp((int)((point.Y - PaddingPx) / _cellHeight), 0, _rows - 1);
        return (_emulator.ScrollbackCount - _scrollOffset + row, col);
    }

    public void SelectAll()
    {
        _anchorRow = 0; _anchorCol = 0;
        _focusRow = _emulator.AbsoluteLineCount - 1; _focusCol = _emulator.Cols - 1;
        _hasSelection = true;
        InvalidateVisual();
    }

    /// <summary>Erases the entire current terminal tab (screen and scrollback) and redraws the prompt when at a shell prompt.</summary>
    public void ClearTab()
    {
        _emulator.ClearAll();
        _hasSelection = false;
        _scrollOffset = 0;
        _redoStack.Clear();
        InvalidateVisual();
        if (_pty is { ShellIsForeground: true }) Send("\u000c");
    }

    public string GetSelectedText()
    {
        var s = NormalizedSelection();
        return s is { } sel ? _emulator.GetText(sel.StartRow, sel.StartCol, sel.EndRow, sel.EndCol) : "";
    }

    public async Task CopySelectionAsync(bool clearAfter = false)
    {
        var text = GetSelectedText();
        if (text.Length == 0) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            try { await clipboard.FlushAsync(); } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
            Notice?.Invoke(text.Length == 1 ? "Copied 1 character" : $"Copied {text.Length} characters");
        }
        if (clearAfter) { _hasSelection = false; InvalidateVisual(); }
    }

    /// <summary>
    /// Ctrl+V: paste the clipboard text. If the clipboard holds no text (an image) and a program, not the shell prompt, is
    /// running, pass Ctrl+V on so that program can read the image itself. At a shell prompt Ctrl+V must not be sent: bash
    /// would wait for a literal key and mangle the next input.
    /// </summary>
    public async Task PasteOrForwardAsync()
    {
        string? text = null;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                text = await clipboard.TryGetTextAsync();
        }
        catch (Exception ex) { Diag.Log("clipboard text read failed: " + ex.Message); }
        if (!string.IsNullOrEmpty(text)) { PasteString(text); return; }

        // 1) An image on the clipboard: save it as a PNG and paste its path.
        var imagePath = await SaveClipboardImageAsync();
        // 2) The image could not be read (common on Wayland): paste the path of the latest screenshot file instead.
        imagePath ??= LatestScreenshot();
        Diag.Log($"paste without text: path={imagePath ?? "none"}");
        if (imagePath is not null)
        {
            PasteString(imagePath.Contains(' ') ? $"'{imagePath}'" : imagePath);
            Notice?.Invoke("Pasted image path: " + imagePath);
            return;
        }
        // 3) Nothing to paste ourselves: let a running program (not the shell prompt) look at the clipboard itself.
        if (_pty is { ShellIsForeground: false }) { Send("\u0016"); return; }
        Notice?.Invoke("The clipboard has no text to paste");
    }

    /// <summary>The newest screenshot saved by the desktop (~/Pictures/Screenshots) from the last half hour, if any.</summary>
    private static string? LatestScreenshot()
    {
        try
        {
            var pictures = Environment.GetEnvironmentVariable("XDG_PICTURES_DIR");
            if (string.IsNullOrWhiteSpace(pictures)) pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
            var directory = Path.Combine(pictures, "Screenshots");
            if (!Directory.Exists(directory)) return null;
            var newest = new DirectoryInfo(directory).EnumerateFiles("*.png").OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault();
            return newest is not null && DateTime.UtcNow - newest.LastWriteTimeUtc < TimeSpan.FromMinutes(30) ? newest.FullName : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task<string?> SaveClipboardImageAsync()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return null;
            using var bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is null) return null;
            var root = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var dir = Path.Combine(string.IsNullOrEmpty(root) ? Path.GetTempPath() : root, "xcu-clipboard");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "clipboard-*.png"))
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddHours(-12)) { try { File.Delete(old); } catch (IOException) { } }
            var path = Path.Combine(dir, $"clipboard-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            bitmap.Save(path);
            return path;
        }
        catch (Exception ex) { Diag.Log("clipboard image: " + ex.Message); return null; }
    }

    public Task PasteAsync() => PasteOrForwardAsync();

    /// <summary>Sends text the way a paste does: line breaks become Enter, wrapped in bracketed-paste markers when the program asked.</summary>
    private void PasteString(string text)
    {
        if (text.Length == 0) return;
        _redoStack.Clear();
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        if (_emulator.BracketedPaste) text = "\u001b[200~" + text + "\u001b[201~";
        Send(text);
        if (_scrollOffset != 0) ScrollTo(0);
    }

    // ------------------------------------------------------------------ input

    public void Send(string text)
    {
        if (_pty is null && !_exited) _pendingInput.Append(text);   // the shell starts on the first layout: hold early input
        else _pty?.Write(Encoding.UTF8.GetBytes(text));
    }

    // ------------------------------------------------------------------ undo / redo of the command line

    /// <summary>Text that the last undos removed from the end of the command line, newest on top.</summary>
    private readonly Stack<string> _redoStack = new();

    /// <summary>The cursor's screen row as text, without trailing blanks (prompt included).</summary>
    private string CursorRowText()
    {
        var row = _emulator.ScrollbackCount + _emulator.CursorY;
        return _emulator.GetText(row, 0, row, _emulator.Cols - 1).TrimEnd();
    }

    /// <summary>
    /// Undo: sends the shell's own undo (readline's Ctrl+_). Shells have no redo, so what the undo removed is worked out
    /// from the screen (the row before versus after); that works for the common case of editing at the end of the line.
    /// </summary>
    private async Task UndoAsync()
    {
        var before = CursorRowText();
        Send("\u001f");
        await Task.Delay(80);   // let the shell redraw the line
        var after = CursorRowText();
        if (before.Length > after.Length && before.StartsWith(after, StringComparison.Ordinal))
            _redoStack.Push(before[after.Length..]);
        else if (before != after)
            _redoStack.Clear();   // the edit was somewhere inside the line: it cannot be redone reliably
    }

    private void Redo()
    {
        if (_redoStack.Count == 0) { Notice?.Invoke("Nothing to redo"); return; }
        Send(_redoStack.Pop());
    }

    private void ScrollTo(int offset)
    {
        _scrollOffset = Math.Clamp(offset, 0, _emulator.ScrollbackCount);
        InvalidateVisual();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (_emulator.FocusReporting) Send("\u001b[I");
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (_emulator.FocusReporting) Send("\u001b[O");
        InvalidateVisual();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (string.IsNullOrEmpty(e.Text) || e.Text.Any(c => c < 0x20 || c == 0x7F)) return;
        if (_scrollOffset != 0) ScrollTo(0);
        _hasSelection = false;
        _redoStack.Clear();
        Send(e.Text);
        _cursorOn = true;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        // Ctrl+C copies when text is selected (otherwise it stays the interrupt key); Ctrl+Shift+C always copies.
        if (ctrl && !shift && !alt && e.Key == Key.C && _hasSelection)
        { _ = CopySelectionAsync(clearAfter: true); e.Handled = true; return; }
        // Ctrl+V pastes. It used to be sent to the shell as the 'insert next key literally' character, which swallowed the
        // next paste's Escape and printed ^[[200~ in front of the text.
        if (ctrl && !shift && !alt && e.Key == Key.V)
        { _ = PasteOrForwardAsync(); e.Handled = true; return; }
        if ((ctrl && shift && e.Key == Key.C) || (ctrl && !shift && e.Key == Key.Insert))
        { _ = CopySelectionAsync(); e.Handled = true; return; }
        if ((ctrl && shift && e.Key == Key.V) || (shift && !ctrl && e.Key == Key.Insert))
        { _ = PasteAsync(); e.Handled = true; return; }
        if (ctrl && shift && e.Key == Key.A) { SelectAll(); e.Handled = true; return; }
        if (ctrl && shift && e.Key == Key.K) { ClearTab(); e.Handled = true; return; }
        // Ctrl+Z undoes and Ctrl+Shift+Z redoes the command line being edited. Ctrl+Z therefore no longer suspends the
        // foreground program (the usual terminal meaning); that was a deliberate choice.
        if (ctrl && !alt && e.Key == Key.Z)
        { if (shift) Redo(); else _ = UndoAsync(); e.Handled = true; return; }
        if (shift && e.Key == Key.PageUp) { ScrollTo(_scrollOffset + _rows / 2); e.Handled = true; return; }
        if (shift && e.Key == Key.PageDown) { ScrollTo(_scrollOffset - _rows / 2); e.Handled = true; return; }
        if (shift && ctrl && e.Key == Key.Home) { ScrollTo(int.MaxValue); e.Handled = true; return; }
        if (shift && ctrl && e.Key == Key.End) { ScrollTo(0); e.Handled = true; return; }
        if (ctrl && shift && e.Key is Key.OemPlus or Key.Add) { SetFontSize(_fontSize + 1); e.Handled = true; return; }
        if (ctrl && shift && e.Key is Key.OemMinus or Key.Subtract) { SetFontSize(_fontSize - 1); e.Handled = true; return; }
        if (ctrl && shift && e.Key == Key.Back) { SetFontSize(14); e.Handled = true; return; }

        // Ctrl+Up / Ctrl+Down jump to the top / bottom of the history. Full-screen apps (Claude Code, AGY, vim) keep their
        // own history, so they get Ctrl+Home / Ctrl+End, the keys they use for first / last.
        if (ctrl && !shift && !alt && (e.Key == Key.Up || e.Key == Key.Down))
        {
            var up = e.Key == Key.Up;
            if (!_emulator.AlternateScreen && (_emulator.MouseMode == 0 || _emulator.ScrollbackCount > 0)) ScrollTo(up ? int.MaxValue : 0);
            else Send(up ? "\u001b[1;5H" : "\u001b[1;5F");
            e.Handled = true;
            return;
        }

        var sequence = EncodeKey(e.Key, ctrl, shift, alt, e.KeySymbol);
        if (sequence is null) return;
        if (_scrollOffset != 0) ScrollTo(0);
        _hasSelection = false;
        _redoStack.Clear();
        Send(sequence);
        _cursorOn = true;
        e.Handled = true;
    }

    /// <summary>
    /// Shift+Enter: start a new line without running the command. A terminal cannot send a distinct Shift+Enter, so this
    /// picks what the foreground program understands: at a bash/zsh prompt a literal line break is inserted into the
    /// command being edited (Ctrl+V Ctrl+J, quoted-insert); fish and any running program (Claude Code, editors, ssh, ...)
    /// get Esc+Enter, the Alt+Enter "insert newline" key.
    /// </summary>
    private string ShiftEnterSequence()
    {
        var shell = _command.Length > 0 ? Path.GetFileName(_command[0]) : "";
        return _pty is { ShellIsForeground: true } && shell != "fish" ? "\u0016\n" : "\u001b\r";
    }

    private string? EncodeKey(Key key, bool ctrl, bool shift, bool alt, string? symbol)
    {
        var modifier = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
        string Csi(string final, string number = "") =>
            modifier > 1 ? $"\u001b[{(number.Length > 0 ? number : "1")};{modifier}{final}" : $"\u001b[{number}{final}";
        string Cursor(char final) => modifier > 1 ? $"\u001b[1;{modifier}{final}" : _emulator.AppCursorKeys ? $"\u001bO{final}" : $"\u001b[{final}";
        string Tilde(int number) => modifier > 1 ? $"\u001b[{number};{modifier}~" : $"\u001b[{number}~";
        string Function(char final) => modifier > 1 ? $"\u001b[1;{modifier}{final}" : $"\u001bO{final}";

        switch (key)
        {
            case Key.Up: return Cursor('A');
            case Key.Down: return Cursor('B');
            case Key.Right: return Cursor('C');
            case Key.Left: return Cursor('D');
            case Key.Home: return modifier > 1 ? $"\u001b[1;{modifier}H" : _emulator.AppCursorKeys ? "\u001bOH" : "\u001b[H";
            case Key.End: return modifier > 1 ? $"\u001b[1;{modifier}F" : _emulator.AppCursorKeys ? "\u001bOF" : "\u001b[F";
            case Key.Insert: return Tilde(2);
            // Ctrl+Delete deletes the next word (ESC d is kill-word in bash, zsh and fish); full-screen apps get the xterm sequence.
            case Key.Delete: return ctrl && !shift && !alt && !_emulator.AlternateScreen ? "\u001bd" : Tilde(3);
            case Key.PageUp: return Tilde(5);
            case Key.PageDown: return Tilde(6);
            case Key.F1: return Function('P');
            case Key.F2: return Function('Q');
            case Key.F3: return Function('R');
            case Key.F4: return Function('S');
            case Key.F5: return Tilde(15);
            case Key.F6: return Tilde(17);
            case Key.F7: return Tilde(18);
            case Key.F8: return Tilde(19);
            case Key.F9: return Tilde(20);
            case Key.F10: return Tilde(21);
            case Key.F11: return Tilde(23);
            case Key.F12: return Tilde(24);
            case Key.Enter:
                if (shift && !alt && !ctrl) return ShiftEnterSequence();
                return alt ? "\u001b\r" : "\r";
            // Ctrl+Backspace deletes the previous word (ESC DEL is backward-kill-word in bash, zsh and fish). Full-screen
            // apps keep the old control-H, because ESC DEL would read as Alt+Backspace there.
            case Key.Back: return ctrl ? (_emulator.AlternateScreen ? "\b" : "\u001b\u007f") : alt ? "\u001b\u007f" : "\u007f";
            case Key.Tab: return shift ? "\u001b[Z" : alt ? "\u001b\t" : "\t";
            case Key.Escape: return "\u001b";
        }

        if (ctrl && !alt)
        {
            if (key >= Key.A && key <= Key.Z) return ((char)(key - Key.A + 1)).ToString();
            switch (key)
            {
                case Key.Space: case Key.D2: return "\0";
                case Key.OemOpenBrackets: return "\u001b";
                case Key.OemBackslash: case Key.Oem5: return "\u001c";
                case Key.OemCloseBrackets: return "\u001d";
                case Key.D6: return "\u001e";
                case Key.OemMinus: case Key.Oem2: return "\u001f";
            }
        }
        if (alt && !ctrl && !string.IsNullOrEmpty(symbol) && symbol.All(c => c >= 0x20 && c != 0x7F))
            return "\u001b" + symbol;
        if (alt && ctrl && key >= Key.A && key <= Key.Z)
            return "\u001b" + (char)(key - Key.A + 1);
        return null;
    }

    // ------------------------------------------------------------------ mouse

    private void ReportMouse(int button, Point point, bool release, bool motion = false)
    {
        var col = Math.Clamp((int)((point.X - PaddingPx) / _cellWidth), 0, _cols - 1) + 1;
        var row = Math.Clamp((int)((point.Y - PaddingPx) / _cellHeight), 0, _rows - 1) + 1;
        var code = button + (motion ? 32 : 0);
        if (_emulator.MouseSgr) Send($"\u001b[<{code};{col};{row}{(release ? 'm' : 'M')}");
        else if (col < 223 && row < 223) Send($"\u001b[M{(char)(32 + (release ? 3 : code))}{(char)(32 + col)}{(char)(32 + row)}");
    }

    private bool MouseReporting(PointerEventArgs e) => _emulator.MouseMode != 0 && !e.KeyModifiers.HasFlag(KeyModifiers.Shift);

    private string? LinkAt(int row, int col)
    {
        lock (_emulator.Sync)
            return TerminalLinks.At(i => string.Create(_emulator.Cols, _emulator.GetAbsoluteLine(i), static (chars, line) =>
            {
                for (var x = 0; x < chars.Length; x++)
                    chars[x] = x >= line.Length || line[x].Ch == 0 ? ' ' : line[x].Ch < 0xD800 ? (char)line[x].Ch : '\u2500';
            }), _emulator.AbsoluteLineCount, row, col);
    }

    private static void OpenLink(string url)
    {
        // xdg-open picks the default browser (Aurevia unless changed in Settings).
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(url);
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex) { Diag.Log($"open link failed: {ex.Message}"); }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        var position = point.Position;
        // A click on a link opens it on release. Apps that take the mouse keep plain clicks; Ctrl+click opens there.
        _pressedLink = null;
        if (point.Properties.IsLeftButtonPressed && (!MouseReporting(e) || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            var (linkRow, linkCol) = CellAt(position);
            if (LinkAt(linkRow, linkCol) is { } url) _pressedLink = (url, linkRow, linkCol);
            if (_pressedLink is not null && MouseReporting(e)) { e.Handled = true; return; }
        }
        if (MouseReporting(e))
        {
            var button = point.Properties.IsLeftButtonPressed ? 0 : point.Properties.IsMiddleButtonPressed ? 1 : 2;
            ReportMouse(button, position, false);
            e.Handled = true;
            return;
        }
        if (point.Properties.IsMiddleButtonPressed) { _ = PasteAsync(); e.Handled = true; return; }
        if (!point.Properties.IsLeftButtonPressed) return;

        var now = DateTime.UtcNow;
        _clickCount = (now - _lastClick).TotalMilliseconds < 400 ? Math.Min(3, _clickCount + 1) : 1;
        _lastClick = now;
        var (row, col) = CellAt(position);
        if (_clickCount == 2) SelectWord(row, col);
        else if (_clickCount == 3)
        {
            _anchorRow = _focusRow = row; _anchorCol = 0; _focusCol = _emulator.Cols - 1; _hasSelection = true;
        }
        else
        {
            _anchorRow = _focusRow = row; _anchorCol = _focusCol = col;
            _hasSelection = false;
            _selecting = true;
            e.Pointer.Capture(this);
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private void SelectWord(int row, int col)
    {
        Cell[] line;
        lock (_emulator.Sync) line = _emulator.GetAbsoluteLine(row);
        static bool IsWord(int c) => c > 0x20 && c != 0x7F && !"\"'`()[]{}<>|;,".Contains((char)Math.Min(c, 0xFFFF));
        var start = Math.Min(col, line.Length - 1);
        var end = start;
        if (!IsWord(line[start].Ch)) { _anchorRow = _focusRow = row; _anchorCol = _focusCol = start; _hasSelection = true; return; }
        while (start > 0 && IsWord(line[start - 1].Ch)) start--;
        while (end < line.Length - 1 && IsWord(line[end + 1].Ch)) end++;
        _anchorRow = _focusRow = row; _anchorCol = start; _focusCol = end; _hasSelection = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        var (hoverRow, hoverCol) = CellAt(position);
        var overLink = (!MouseReporting(e) || e.KeyModifiers.HasFlag(KeyModifiers.Control)) && LinkAt(hoverRow, hoverCol) is not null;
        if (overLink != _overLink) { _overLink = overLink; Cursor = new Cursor(overLink ? StandardCursorType.Hand : StandardCursorType.Ibeam); }
        if (MouseReporting(e) && (_emulator.MouseMode == 1003 || (_emulator.MouseMode == 1002 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)))
        {
            ReportMouse(e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? 0 : 35, position, false, motion: true);
            return;
        }
        if (!_selecting) return;
        var (row, col) = CellAt(position);
        if (position.Y < PaddingPx) ScrollTo(_scrollOffset + 1);
        else if (position.Y > Bounds.Height - PaddingPx) ScrollTo(_scrollOffset - 1);
        _focusRow = row; _focusCol = col;
        _hasSelection = _focusRow != _anchorRow || _focusCol != _anchorCol;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressedLink is { } link)
        {
            _pressedLink = null;
            var (row, col) = CellAt(e.GetPosition(this));
            if (e.InitialPressMouseButton == MouseButton.Left && row == link.Row && col == link.Col && !_hasSelection)
            {
                _selecting = false;
                e.Pointer.Capture(null);
                OpenLink(link.Url);
                return;
            }
        }
        if (MouseReporting(e) && !_selecting)
        {
            ReportMouse(e.InitialPressMouseButton == MouseButton.Left ? 0 : e.InitialPressMouseButton == MouseButton.Middle ? 1 : 2, e.GetPosition(this), true);
            return;
        }
        if (_selecting)
        {
            _selecting = false;
            e.Pointer.Capture(null);
        }
    }

    private double _smoothScrollCurrent;
    private double _smoothScrollTarget;
    private bool _smoothScrollAnimating;
    private long _smoothScrollLastTicks;

    private void SmoothScrollBy(double deltaLines)
    {
        if (!_smoothScrollAnimating)
        {
            _smoothScrollCurrent = _scrollOffset;
            _smoothScrollTarget = _scrollOffset;
        }
        _smoothScrollTarget = Math.Clamp(_smoothScrollTarget + deltaLines, 0, Math.Max(0, _emulator.ScrollbackCount));
        if (!_smoothScrollAnimating)
        {
            _smoothScrollAnimating = true;
            _smoothScrollLastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            InvalidateVisual();
            ScheduleSmoothScrollFrame();
        }
    }

    private void ScheduleSmoothScrollFrame()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null || !IsEffectivelyVisible)
        {
            ScrollTo((int)Math.Round(_smoothScrollTarget));
            _smoothScrollAnimating = false;
            return;
        }
        top.RequestAnimationFrame(_ =>
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double rawDt = (now - _smoothScrollLastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (rawDt < 0.002)
            {
                ScheduleSmoothScrollFrame();
                return;
            }
            double dt = Math.Min(rawDt, 0.05);
            _smoothScrollLastTicks = now;

            double k = 1.0 - Math.Exp(-10.0 * dt);
            _smoothScrollCurrent += (_smoothScrollTarget - _smoothScrollCurrent) * k;

            if (Math.Abs(_smoothScrollTarget - _smoothScrollCurrent) < 0.08)
            {
                _smoothScrollCurrent = _smoothScrollTarget;
                ScrollTo((int)Math.Round(_smoothScrollTarget));
                InvalidateVisual();
                _smoothScrollAnimating = false;
                return;
            }

            ScrollTo((int)Math.Round(_smoothScrollCurrent));
            InvalidateVisual();
            ScheduleSmoothScrollFrame();
        });
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var lines = e.Delta.Y * 3.0;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SetFontSize(_fontSize + (e.Delta.Y > 0 ? 1 : -1));
            e.Handled = true;
            return;
        }
        if (MouseReporting(e))
        {
            for (var i = 0; i < 3; i++) ReportMouse(e.Delta.Y > 0 ? 64 : 65, e.GetPosition(this), false);
        }
        else if (_emulator.AlternateScreen)
        {
            for (var i = 0; i < 3; i++) Send(e.Delta.Y > 0 ? (_emulator.AppCursorKeys ? "\u001bOA" : "\u001b[A") : (_emulator.AppCursorKeys ? "\u001bOB" : "\u001b[B"));
        }
        else SmoothScrollBy(lines);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ dropping files

    private static readonly DataFormat<string> UriListFormat = DataFormat.CreateStringPlatformFormat("text/uri-list");
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"];
    private const long MaxPasteBytes = 1024 * 1024;

    private static List<string> ReadDroppedPaths(IDataTransfer? data)
    {
        var result = new List<string>();
        if (data is null) return result;
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.Trim();
            if (path.Length > 1) path = path.TrimEnd('/');
            if ((File.Exists(path) || Directory.Exists(path)) && !result.Contains(path)) result.Add(path);
        }
        foreach (var item in data.Items)
        {
            try
            {
                if (item.TryGetRaw(UriListFormat) is string uris)
                    foreach (var line in uris.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
                        if (!line.StartsWith('#') && Uri.TryCreate(line.Trim(), UriKind.Absolute, out var uri) && uri.IsFile) Add(uri.LocalPath);
                if (item.TryGetRaw(DataFormat.File) is IStorageItem stored) Add(stored.TryGetLocalPath());
                if (result.Count == 0 && item.TryGetRaw(DataFormat.Text) is string text)
                    foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Add(line);
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) { }
        }
        return result;
    }

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        var any = ReadDroppedPaths(e.DataTransfer).Count > 0;
        if (!_dropHint)
            Diag.Log($"drag entered: files={any}, formats=[{string.Join(", ", e.DataTransfer.Formats.Select(format => format.Identifier))}], allowed={e.DragEffects}");
        e.DragEffects = any && e.DragEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (_dropHint != any || _dropCtrl != ctrl) { _dropHint = any; _dropCtrl = ctrl; InvalidateVisual(); }
        e.Handled = true;
    }

    private async void OnFileDrop(object? sender, DragEventArgs e)
    {
        var paths = ReadDroppedPaths(e.DataTransfer);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        Diag.Log($"drop: {paths.Count} path(s), ctrl={ctrl}");
        _dropHint = false;
        InvalidateVisual();
        e.Handled = true;
        if (paths.Count == 0 || _exited) return;
        e.DragEffects = DragDropEffects.Copy;
        Focus();
        try
        {
            if (ctrl) await DropContentsAsync(paths);
            else DropPaths(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            Notice?.Invoke("Could not use the dropped file: " + ex.Message);
        }
    }

    /// <summary>Quotes a path for a POSIX shell only when it needs it.</summary>
    internal static string ShellQuote(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"^[A-Za-z0-9_@%+=:,./-]+$") ? path : "'" + path.Replace("'", "'\\''") + "'";

    private void DropPaths(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        PasteString(string.Join(' ', list.Select(ShellQuote)) + " ");
        Notice?.Invoke(list.Count == 1 ? "Path inserted" : $"{list.Count} paths inserted");
    }

    private static bool LooksLikeText(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MaxPasteBytes) return false;
        var buffer = new byte[Math.Min(8192, (int)info.Length)];
        using (var stream = File.OpenRead(path)) _ = stream.Read(buffer, 0, buffer.Length);
        if (buffer.Contains((byte)0)) return false;
        var strict = new UTF8Encoding(false, true);
        // The sample may end in the middle of a multi-byte character; allow trimming up to three trailing bytes.
        for (var trim = 0; trim <= (buffer.Length == 8192 ? 3 : 0); trim++)
        {
            try { _ = strict.GetString(buffer, 0, buffer.Length - trim); return true; }
            catch (ArgumentException) { }
        }
        return false;
    }

    /// <summary>Ctrl+drop: text files paste their content, images go to the clipboard, anything else falls back to its path.</summary>
    private async Task DropContentsAsync(List<string> paths)
    {
        var text = new StringBuilder();
        var fallbackPaths = new List<string>();
        string? image = null;
        string? tooLarge = null;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) { fallbackPaths.Add(path); continue; }
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (ImageExtensions.Contains(extension)) { image = path; continue; }
            if (new FileInfo(path).Length > MaxPasteBytes) { tooLarge = Path.GetFileName(path); fallbackPaths.Add(path); continue; }
            if (LooksLikeText(path))
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(await File.ReadAllTextAsync(path));
            }
            else fallbackPaths.Add(path);
        }

        var notes = new List<string>();
        if (text.Length > 0) { PasteString(text.ToString()); notes.Add("File contents pasted"); }
        if (image is not null)
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                using var stream = File.OpenRead(image);
                using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                await clipboard.SetBitmapAsync(bitmap);
                await clipboard.FlushAsync();
                if (_pty is { ShellIsForeground: false })
                {
                    Send("\u0016");   // Ctrl+V: the running program reads the image from the clipboard
                    notes.Add("Image pasted to the running program");
                }
                else notes.Add("Image copied to the clipboard — press Ctrl+V in the program that should receive it");
            }
            else notes.Add("No clipboard is available for the image");
        }
        if (fallbackPaths.Count > 0)
        {
            DropPaths(fallbackPaths);
            notes.Add(tooLarge is not null ? $"“{tooLarge}” is over 1 MiB, so its path was inserted" : "Not a text or image file: path inserted");
        }
        if (notes.Count > 0) Notice?.Invoke(string.Join(" · ", notes));
    }

    // ------------------------------------------------------------------ misc

    private string? GetWorkingDirectory()
    {
        try
        {
            var pid = _pty?.ProcessId ?? -1;
            return pid > 0 ? new DirectoryInfo($"/proc/{pid}/cwd").LinkTarget : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
