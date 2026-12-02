using System.Text;

namespace Voltrix.Terminal;

[Flags]
internal enum CellAttr : ushort
{
    None = 0, Bold = 1, Dim = 2, Italic = 4, Underline = 8, Blink = 16, Inverse = 32,
    Hidden = 64, Strike = 128, Wide = 256, WideTail = 512
}

/// <summary>One screen cell. Colors are 0 for "theme default" or 0xFFrrggbb.</summary>
internal struct Cell
{
    public int Ch;
    public uint Fg;
    public uint Bg;
    public CellAttr Attr;
}

/// <summary>A VT100/xterm compatible screen: parser, grid, scrollback, alternate screen and modes.</summary>
internal sealed class TerminalEmulator
{
    private enum State { Ground, Escape, EscapeIntermediate, Csi, Osc, StringIgnore, Charset }

    public readonly object Sync = new();
    public const int MaxScrollback = 10000;

    private Cell[][] _screen;
    private Cell[][] _mainScreen;
    private Cell[][]? _altScreen;
    private readonly List<Cell[]> _scrollback = [];
    private bool[] _tabs;

    private State _state = State.Ground;
    private readonly StringBuilder _oscBuffer = new();
    private readonly List<int[]> _csiParams = [];
    private readonly List<int> _csiCurrent = [];
    private int _csiNumber = -1;
    private char _csiPrefix;
    private char _csiIntermediate;
    private bool _escInOsc;
    private char _charsetTarget;

    private int _utf8Remaining, _utf8Code;

    private uint _fg, _bg;
    private CellAttr _attr;
    private int _savedX, _savedY;
    private uint _savedFg, _savedBg;
    private CellAttr _savedAttr;
    private bool _savedWrap;
    private int _scrollTop, _scrollBottom;
    private bool _g0Graphics, _g1Graphics, _shiftOut;
    private int _lastChar;

    public int Cols { get; private set; }
    public int Rows { get; private set; }
    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public bool PendingWrap { get; private set; }
    public bool CursorVisible { get; private set; } = true;
    public bool AutoWrap { get; private set; } = true;
    public bool AppCursorKeys { get; private set; }
    public bool AppKeypad { get; private set; }
    public bool BracketedPaste { get; private set; }
    public bool AlternateScreen { get; private set; }
    public bool OriginMode { get; private set; }
    public bool InsertMode { get; private set; }
    public bool ReverseVideo { get; private set; }
    public bool FocusReporting { get; private set; }
    public int MouseMode { get; private set; }      // 0 off, 9/1000 press, 1002 drag, 1003 any
    public bool MouseSgr { get; private set; }
    public string Title { get; private set; } = "";
    public int ScrollbackCount => _scrollback.Count;
    public long Revision { get; private set; }

    public event Action<string>? TitleChanged;
    public event Action? Bell;
    public event Action<byte[]>? Reply;

    public TerminalEmulator(int cols, int rows)
    {
        Cols = Math.Max(1, cols);
        Rows = Math.Max(1, rows);
        _screen = NewScreen(Cols, Rows);
        _mainScreen = _screen;
        _tabs = NewTabs(Cols);
        _scrollTop = 0;
        _scrollBottom = Rows - 1;
    }

    private static Cell[][] NewScreen(int cols, int rows)
    {
        var screen = new Cell[rows][];
        for (var i = 0; i < rows; i++) screen[i] = BlankLine(cols, 0);
        return screen;
    }

    private static Cell[] BlankLine(int cols, uint bg)
    {
        var line = new Cell[cols];
        for (var i = 0; i < cols; i++) line[i] = new Cell { Ch = ' ', Bg = bg };
        return line;
    }

    private static bool[] NewTabs(int cols)
    {
        var tabs = new bool[cols];
        for (var i = 8; i < cols; i += 8) tabs[i] = true;
        return tabs;
    }

    /// <summary>Row <paramref name="viewRow"/> of the viewport when scrolled back by <paramref name="offset"/> lines.</summary>
    public Cell[] GetViewLine(int viewRow, int offset)
    {
        var index = _scrollback.Count - offset + viewRow;
        if (index < 0) return BlankLine(Cols, 0);
        if (index < _scrollback.Count) return _scrollback[index];
        var row = index - _scrollback.Count;
        return row < Rows ? _screen[row] : BlankLine(Cols, 0);
    }

    /// <summary>Absolute line (scrollback first, then the live screen).</summary>
    public Cell[] GetAbsoluteLine(int absolute)
    {
        if (absolute < 0) return BlankLine(Cols, 0);
        if (absolute < _scrollback.Count) return _scrollback[absolute];
        var row = absolute - _scrollback.Count;
        return row < Rows ? _screen[row] : BlankLine(Cols, 0);
    }

    public int AbsoluteLineCount => _scrollback.Count + Rows;

    // ---------------------------------------------------------------- feeding

    public void Feed(byte[] data, int count)
    {
        lock (Sync)
        {
            for (var i = 0; i < count; i++) Process(data[i]);
            Revision++;
        }
    }

    private void Process(byte b)
    {
        switch (_state)
        {
            case State.Ground: Ground(b); break;
            case State.Escape: EscapeByte(b); break;
            case State.EscapeIntermediate: _state = State.Ground; if (b == '8') FillScreen('E'); break;
            case State.Charset:
                var graphics = b == '0';
                if (_charsetTarget == '(') _g0Graphics = graphics; else _g1Graphics = graphics;
                _state = State.Ground;
                break;
            case State.Csi: CsiByte(b); break;
            case State.Osc: OscByte(b); break;
            case State.StringIgnore:
                if (b == 0x07) _state = State.Ground;
                else if (b == 0x1B) _escInOsc = true;
                else if (_escInOsc) { _escInOsc = false; if (b == '\\') _state = State.Ground; }
                break;
        }
    }

    private void Ground(byte b)
    {
        if (_utf8Remaining > 0)
        {
            if ((b & 0xC0) == 0x80)
            {
                _utf8Code = (_utf8Code << 6) | (b & 0x3F);
                if (--_utf8Remaining == 0) Put(_utf8Code);
                return;
            }
            _utf8Remaining = 0;
            Put(0xFFFD);
        }
        if (b >= 0x80)
        {
            if ((b & 0xE0) == 0xC0) { _utf8Remaining = 1; _utf8Code = b & 0x1F; }
            else if ((b & 0xF0) == 0xE0) { _utf8Remaining = 2; _utf8Code = b & 0x0F; }
            else if ((b & 0xF8) == 0xF0) { _utf8Remaining = 3; _utf8Code = b & 0x07; }
            else Put(0xFFFD);
            return;
        }
        switch (b)
        {
            case 0x1B: _state = State.Escape; break;
            case 0x07: Bell?.Invoke(); break;
            case 0x08: if (CursorX > 0) CursorX--; PendingWrap = false; break;
            case 0x09: Tab(); break;
            case 0x0A: case 0x0B: case 0x0C: LineFeed(); break;
            case 0x0D: CursorX = 0; PendingWrap = false; break;
            case 0x0E: _shiftOut = true; break;
            case 0x0F: _shiftOut = false; break;
            case < 0x20: case 0x7F: break;
            default: Put(b); break;
        }
    }

    private void EscapeByte(byte b)
    {
        _state = State.Ground;
        switch ((char)b)
        {
            case '[': ResetCsi(); _state = State.Csi; break;
            case ']': _oscBuffer.Clear(); _escInOsc = false; _state = State.Osc; break;
            case 'P': case 'X': case '^': case '_': _escInOsc = false; _state = State.StringIgnore; break;
            case '(': case ')': case '*': case '+': _charsetTarget = (char)b; _state = State.Charset; break;
            case '#': _state = State.EscapeIntermediate; break;
            case '7': SaveCursor(); break;
            case '8': RestoreCursor(); break;
            case 'D': LineFeed(); break;
            case 'E': CursorX = 0; LineFeed(); break;
            case 'M': ReverseIndex(); break;
            case 'H': if (CursorX < Cols) _tabs[CursorX] = true; break;
            case 'c': FullReset(); break;
            case '=': AppKeypad = true; break;
            case '>': AppKeypad = false; break;
            case '\\': break;
            case (char)0x1B: _state = State.Escape; break;
        }
    }

    private void ResetCsi()
    {
        _csiParams.Clear();
        _csiCurrent.Clear();
        _csiNumber = -1;
        _csiPrefix = '\0';
        _csiIntermediate = '\0';
    }

    private void FlushCsiParam()
    {
        _csiCurrent.Add(_csiNumber);
        _csiNumber = -1;
    }

    private void FlushCsiGroup()
    {
        FlushCsiParam();
        _csiParams.Add(_csiCurrent.ToArray());
        _csiCurrent.Clear();
    }

    private void CsiByte(byte b)
    {
        if (b >= '0' && b <= '9') { _csiNumber = (_csiNumber < 0 ? 0 : _csiNumber) * 10 + (b - '0'); if (_csiNumber > 1_000_000) _csiNumber = 1_000_000; return; }
        if (b == ';') { FlushCsiGroup(); return; }
        if (b == ':') { FlushCsiParam(); return; }
        if (b >= '<' && b <= '?') { _csiPrefix = (char)b; return; }
        if (b >= 0x20 && b <= 0x2F) { _csiIntermediate = (char)b; return; }
        if (b == 0x1B) { _state = State.Escape; return; }
        if (b == 0x18 || b == 0x1A) { _state = State.Ground; return; }
        if (b < 0x20) { Ground(b); return; }
        if (b >= 0x40 && b <= 0x7E)
        {
            if (_csiNumber >= 0 || _csiCurrent.Count > 0 || _csiParams.Count > 0) FlushCsiGroup();
            _state = State.Ground;
            DispatchCsi((char)b);
        }
        else _state = State.Ground;
    }

    private int P(int index, int fallback)
    {
        if (index >= _csiParams.Count) return fallback;
        var value = _csiParams[index][0];
        return value <= 0 ? fallback : value;
    }

    private int P0(int index)
    {
        if (index >= _csiParams.Count) return 0;
        return Math.Max(0, _csiParams[index][0]);
    }

    private void DispatchCsi(char final)
    {
        if (_csiIntermediate == '!' && final == 'p') { SoftReset(); return; }
        if (_csiPrefix == '?' || _csiPrefix == '>' || _csiPrefix == '=')
        {
            if (_csiPrefix == '?' && (final == 'h' || final == 'l')) { foreach (var group in _csiParams) SetPrivateMode(group[0], final == 'h'); }
            else if (_csiPrefix == '>' && final == 'c') Respond("\u001b[>0;276;0c");
            return;
        }
        switch (final)
        {
            case 'A': MoveCursor(CursorX, CursorY - P(0, 1), true); break;
            case 'B': case 'e': MoveCursor(CursorX, CursorY + P(0, 1), true); break;
            case 'C': case 'a': MoveCursor(CursorX + P(0, 1), CursorY, true); break;
            case 'D': MoveCursor(CursorX - P(0, 1), CursorY, true); break;
            case 'E': MoveCursor(0, CursorY + P(0, 1), true); break;
            case 'F': MoveCursor(0, CursorY - P(0, 1), true); break;
            case 'G': case '`': MoveCursor(P(0, 1) - 1, CursorY, true); break;
            case 'H': case 'f': GoTo(P(1, 1) - 1, P(0, 1) - 1); break;
            case 'd': GoTo(CursorX, P(0, 1) - 1, columnAbsolute: false); break;
            case 'I': for (var n = P(0, 1); n > 0; n--) Tab(); break;
            case 'Z': for (var n = P(0, 1); n > 0; n--) BackTab(); break;
            case 'J': EraseDisplay(P0(0)); break;
            case 'K': EraseLine(P0(0)); break;
            case 'L': InsertLines(P(0, 1)); break;
            case 'M': DeleteLines(P(0, 1)); break;
            case '@': InsertChars(P(0, 1)); break;
            case 'P': DeleteChars(P(0, 1)); break;
            case 'X': EraseChars(P(0, 1)); break;
            case 'S': for (var n = P(0, 1); n > 0; n--) ScrollUp(_scrollTop, _scrollBottom, false); break;
            case 'T': for (var n = P(0, 1); n > 0; n--) ScrollDown(_scrollTop, _scrollBottom); break;
            case 'b': for (var n = P(0, 1); n > 0 && _lastChar != 0; n--) Put(_lastChar); break;
            case 'm': Sgr(); break;
            case 'r':
                var top = P(0, 1) - 1;
                var bottom = P(1, Rows) - 1;
                if (top < bottom && bottom < Rows) { _scrollTop = top; _scrollBottom = bottom; GoTo(0, 0); }
                else if (top == 0 && bottom >= Rows - 1) { _scrollTop = 0; _scrollBottom = Rows - 1; GoTo(0, 0); }
                break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            case 'g': if (P0(0) == 3) Array.Clear(_tabs); else if (P0(0) == 0 && CursorX < Cols) _tabs[CursorX] = false; break;
            case 'h': case 'l': foreach (var group in _csiParams) { if (group[0] == 4) InsertMode = final == 'h'; } break;
            case 'n':
                if (P0(0) == 5) Respond("\u001b[0n");
                else if (P0(0) == 6) Respond($"\u001b[{(OriginMode ? CursorY - _scrollTop : CursorY) + 1};{CursorX + 1}R");
                break;
            case 'c': if (P0(0) == 0) Respond("\u001b[?62;1;6;22c"); break;
            case 't': if (P0(0) == 18) Respond($"\u001b[8;{Rows};{Cols}t"); break;
            case 'q': break;
        }
    }

    private void SetPrivateMode(int mode, bool on)
    {
        switch (mode)
        {
            case 1: AppCursorKeys = on; break;
            case 5: ReverseVideo = on; break;
            case 6: OriginMode = on; GoTo(0, 0); break;
            case 7: AutoWrap = on; break;
            case 12: break;
            case 25: CursorVisible = on; break;
            case 9: case 1000: case 1002: case 1003: MouseMode = on ? mode : 0; break;
            case 1004: FocusReporting = on; break;
            case 1006: MouseSgr = on; break;
            case 47: case 1047: SwitchScreen(on, false); break;
            case 1048: if (on) SaveCursor(); else RestoreCursor(); break;
            case 1049: SwitchScreen(on, true); break;
            case 2004: BracketedPaste = on; break;
        }
    }

    private void SwitchScreen(bool alternate, bool saveCursor)
    {
        if (alternate == AlternateScreen) return;
        if (alternate)
        {
            if (saveCursor) { SaveCursor(); }
            _mainScreen = _screen;
            _altScreen = NewScreen(Cols, Rows);
            _screen = _altScreen;
            AlternateScreen = true;
            if (saveCursor) { CursorX = 0; CursorY = 0; PendingWrap = false; }
        }
        else
        {
            _screen = _mainScreen;
            _altScreen = null;
            AlternateScreen = false;
            if (saveCursor) { RestoreCursor(); }
        }
    }

    private void OscByte(byte b)
    {
        if (b == 0x07) { FinishOsc(); return; }
        if (b == 0x1B) { _escInOsc = true; return; }
        if (_escInOsc)
        {
            _escInOsc = false;
            if (b == '\\') { FinishOsc(); return; }
        }
        if (_oscBuffer.Length < 4096) _oscBuffer.Append((char)b);
    }

    private void FinishOsc()
    {
        _state = State.Ground;
        var raw = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(_oscBuffer.ToString()));
        var separator = raw.IndexOf(';');
        if (separator < 0) return;
        var code = raw[..separator];
        var text = raw[(separator + 1)..];
        if (code is "0" or "2")
        {
            Title = text;
            TitleChanged?.Invoke(text);
        }
    }

    private void Respond(string text) => Reply?.Invoke(Encoding.UTF8.GetBytes(text));

    // ---------------------------------------------------------------- SGR

    private void Sgr()
    {
        if (_csiParams.Count == 0) { ResetPen(); return; }
        for (var i = 0; i < _csiParams.Count; i++)
        {
            var group = _csiParams[i];
            var code = Math.Max(0, group[0]);
            switch (code)
            {
                case 0: ResetPen(); break;
                case 1: _attr |= CellAttr.Bold; break;
                case 2: _attr |= CellAttr.Dim; break;
                case 3: _attr |= CellAttr.Italic; break;
                case 4: if (group.Length > 1 && group[1] == 0) _attr &= ~CellAttr.Underline; else _attr |= CellAttr.Underline; break;
                case 5: case 6: _attr |= CellAttr.Blink; break;
                case 7: _attr |= CellAttr.Inverse; break;
                case 8: _attr |= CellAttr.Hidden; break;
                case 9: _attr |= CellAttr.Strike; break;
                case 21: _attr |= CellAttr.Underline; break;
                case 22: _attr &= ~(CellAttr.Bold | CellAttr.Dim); break;
                case 23: _attr &= ~CellAttr.Italic; break;
                case 24: _attr &= ~CellAttr.Underline; break;
                case 25: _attr &= ~CellAttr.Blink; break;
                case 27: _attr &= ~CellAttr.Inverse; break;
                case 28: _attr &= ~CellAttr.Hidden; break;
                case 29: _attr &= ~CellAttr.Strike; break;
                case >= 30 and <= 37: _fg = TerminalTheme.Indexed(code - 30); break;
                case 39: _fg = 0; break;
                case >= 40 and <= 47: _bg = TerminalTheme.Indexed(code - 40); break;
                case 49: _bg = 0; break;
                case >= 90 and <= 97: _fg = TerminalTheme.Indexed(code - 90 + 8); break;
                case >= 100 and <= 107: _bg = TerminalTheme.Indexed(code - 100 + 8); break;
                case 38 or 48:
                    var color = ExtendedColor(group, ref i);
                    if (color is { } value) { if (code == 38) _fg = value; else _bg = value; }
                    break;
            }
        }
    }

    private uint? ExtendedColor(int[] group, ref int index)
    {
        if (group.Length > 1)
        {
            // Colon form: 38:5:n or 38:2:[cs]:r:g:b
            if (group[1] == 5 && group.Length > 2) return TerminalTheme.Indexed(Math.Clamp(group[2], 0, 255));
            if (group[1] == 2 && group.Length >= 5)
            {
                var offset = group.Length >= 6 ? 3 : 2;
                return TerminalTheme.Rgb(group[offset], group[offset + 1], group[offset + 2]);
            }
            return null;
        }
        // Semicolon form consumes following groups.
        var position = index;
        int Next() { position++; return position < _csiParams.Count ? Math.Max(0, _csiParams[position][0]) : 0; }
        var mode = Next();
        uint? result = null;
        if (mode == 5) result = TerminalTheme.Indexed(Math.Clamp(Next(), 0, 255));
        else if (mode == 2) { var r = Next(); var g = Next(); var b = Next(); result = TerminalTheme.Rgb(r, g, b); }
        index = position;
        return result;
    }

    private void ResetPen() { _fg = 0; _bg = 0; _attr = CellAttr.None; }

    // ---------------------------------------------------------------- printing

    private static readonly char[] Graphics = "◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·".ToCharArray();

    private void Put(int codePoint)
    {
        if ((_shiftOut ? _g1Graphics : _g0Graphics) && codePoint >= 0x60 && codePoint <= 0x7E)
            codePoint = Graphics[codePoint - 0x60];
        var width = CharWidth(codePoint);
        if (width == 0)
        {
            // Combining mark: append to the previous cell is not supported by the cell model; drop it.
            return;
        }
        if (PendingWrap && AutoWrap) { CursorX = 0; PendingWrap = false; LineFeed(); }
        if (width == 2 && CursorX == Cols - 1)
        {
            if (AutoWrap) { _screen[CursorY][CursorX] = new Cell { Ch = ' ', Bg = _bg }; CursorX = 0; LineFeed(); }
            else return;
        }
        var line = _screen[CursorY];
        if (InsertMode)
        {
            for (var x = Cols - 1; x >= CursorX + width; x--) line[x] = line[x - width];
        }
        line[CursorX] = new Cell { Ch = codePoint, Fg = _fg, Bg = _bg, Attr = _attr | (width == 2 ? CellAttr.Wide : 0) };
        if (width == 2 && CursorX + 1 < Cols)
            line[CursorX + 1] = new Cell { Ch = ' ', Fg = _fg, Bg = _bg, Attr = _attr | CellAttr.WideTail };
        _lastChar = codePoint;
        CursorX += width;
        if (CursorX >= Cols) { CursorX = Cols - 1; PendingWrap = true; }
    }

    public static int CharWidth(int c)
    {
        if (c < 0x300) return 1;
        if (c is >= 0x300 and <= 0x36F or >= 0x200B and <= 0x200F or >= 0xFE00 and <= 0xFE0F or 0x20E3) return 0;
        if (c is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0x303E or >= 0x3041 and <= 0x33FF or >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0x9FFF or >= 0xA000 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
            or >= 0xFE30 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6
            or >= 0x1F300 and <= 0x1F64F or >= 0x1F900 and <= 0x1F9FF or >= 0x20000 and <= 0x3FFFD) return 2;
        return 1;
    }

    // ---------------------------------------------------------------- cursor and scrolling

    private void Tab()
    {
        PendingWrap = false;
        var x = CursorX + 1;
        while (x < Cols - 1 && !_tabs[x]) x++;
        CursorX = Math.Min(x, Cols - 1);
    }

    private void BackTab()
    {
        PendingWrap = false;
        var x = CursorX - 1;
        while (x > 0 && !_tabs[x]) x--;
        CursorX = Math.Max(x, 0);
    }

    private void LineFeed()
    {
        PendingWrap = false;
        if (CursorY == _scrollBottom) ScrollUp(_scrollTop, _scrollBottom, true);
        else if (CursorY < Rows - 1) CursorY++;
    }

    private void ReverseIndex()
    {
        PendingWrap = false;
        if (CursorY == _scrollTop) ScrollDown(_scrollTop, _scrollBottom);
        else if (CursorY > 0) CursorY--;
    }

    private void MoveCursor(int x, int y, bool clampToRegion)
    {
        PendingWrap = false;
        CursorX = Math.Clamp(x, 0, Cols - 1);
        var min = 0;
        var max = Rows - 1;
        if (clampToRegion && OriginMode) { min = _scrollTop; max = _scrollBottom; }
        else if (clampToRegion && CursorY >= _scrollTop && CursorY <= _scrollBottom && y != CursorY)
        {
            // Relative vertical moves stop at the scroll region margins when starting inside it.
            if (y < CursorY) min = _scrollTop; else max = _scrollBottom;
        }
        CursorY = Math.Clamp(y, min, max);
    }

    private void GoTo(int x, int y, bool columnAbsolute = true)
    {
        PendingWrap = false;
        var offset = OriginMode ? _scrollTop : 0;
        var limit = OriginMode ? _scrollBottom : Rows - 1;
        CursorY = Math.Clamp(y + offset, offset, limit);
        if (columnAbsolute) CursorX = Math.Clamp(x, 0, Cols - 1);
    }

    private void ScrollUp(int top, int bottom, bool allowScrollback)
    {
        var keep = allowScrollback && top == 0 && !AlternateScreen;
        var removed = _screen[top];
        if (keep)
        {
            _scrollback.Add(removed);
            if (_scrollback.Count > MaxScrollback) { _scrollback.RemoveAt(0); ScrollbackTrimmed?.Invoke(); }
        }
        for (var y = top; y < bottom; y++) _screen[y] = _screen[y + 1];
        _screen[bottom] = BlankLine(Cols, _bg);
    }

    public event Action? ScrollbackTrimmed;

    private void ScrollDown(int top, int bottom)
    {
        for (var y = bottom; y > top; y--) _screen[y] = _screen[y - 1];
        _screen[top] = BlankLine(Cols, _bg);
    }

    private void InsertLines(int n)
    {
        if (CursorY < _scrollTop || CursorY > _scrollBottom) return;
        n = Math.Min(n, _scrollBottom - CursorY + 1);
        for (var i = 0; i < n; i++) ScrollDown(CursorY, _scrollBottom);
        CursorX = 0; PendingWrap = false;
    }

    private void DeleteLines(int n)
    {
        if (CursorY < _scrollTop || CursorY > _scrollBottom) return;
        n = Math.Min(n, _scrollBottom - CursorY + 1);
        for (var i = 0; i < n; i++) ScrollUp(CursorY, _scrollBottom, false);
        CursorX = 0; PendingWrap = false;
    }

    private void InsertChars(int n)
    {
        PendingWrap = false;
        var line = _screen[CursorY];
        n = Math.Min(n, Cols - CursorX);
        for (var x = Cols - 1; x >= CursorX + n; x--) line[x] = line[x - n];
        for (var x = CursorX; x < CursorX + n; x++) line[x] = new Cell { Ch = ' ', Bg = _bg };
    }

    private void DeleteChars(int n)
    {
        PendingWrap = false;
        var line = _screen[CursorY];
        n = Math.Min(n, Cols - CursorX);
        for (var x = CursorX; x < Cols - n; x++) line[x] = line[x + n];
        for (var x = Cols - n; x < Cols; x++) line[x] = new Cell { Ch = ' ', Bg = _bg };
    }

    private void EraseChars(int n)
    {
        var line = _screen[CursorY];
        for (var x = CursorX; x < Math.Min(Cols, CursorX + n); x++) line[x] = new Cell { Ch = ' ', Bg = _bg };
    }

    private void EraseLine(int mode)
    {
        var line = _screen[CursorY];
        var from = mode == 1 || mode == 2 ? 0 : CursorX;
        var to = mode == 0 || mode == 2 ? Cols : CursorX + 1;
        for (var x = from; x < Math.Min(to, Cols); x++) line[x] = new Cell { Ch = ' ', Bg = _bg };
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var y = CursorY + 1; y < Rows; y++) _screen[y] = BlankLine(Cols, _bg);
                break;
            case 1:
                EraseLine(1);
                for (var y = 0; y < CursorY; y++) _screen[y] = BlankLine(Cols, _bg);
                break;
            case 2:
                for (var y = 0; y < Rows; y++) _screen[y] = BlankLine(Cols, _bg);
                break;
            case 3:
                _scrollback.Clear();
                ScrollbackTrimmed?.Invoke();
                break;
        }
    }

    private void FillScreen(char c)
    {
        for (var y = 0; y < Rows; y++)
            for (var x = 0; x < Cols; x++) _screen[y][x] = new Cell { Ch = c };
    }

    private void SaveCursor()
    {
        _savedX = CursorX; _savedY = CursorY; _savedFg = _fg; _savedBg = _bg; _savedAttr = _attr; _savedWrap = PendingWrap;
    }

    private void RestoreCursor()
    {
        CursorX = Math.Clamp(_savedX, 0, Cols - 1);
        CursorY = Math.Clamp(_savedY, 0, Rows - 1);
        _fg = _savedFg; _bg = _savedBg; _attr = _savedAttr; PendingWrap = _savedWrap;
    }

    private void SoftReset()
    {
        ResetPen();
        CursorVisible = true; AutoWrap = true; OriginMode = false; InsertMode = false; AppCursorKeys = false; AppKeypad = false;
        _scrollTop = 0; _scrollBottom = Rows - 1;
        _g0Graphics = _g1Graphics = _shiftOut = false;
    }

    private void FullReset()
    {
        SoftReset();
        if (AlternateScreen) SwitchScreen(false, false);
        for (var y = 0; y < Rows; y++) _screen[y] = BlankLine(Cols, 0);
        CursorX = CursorY = 0; PendingWrap = false;
        _tabs = NewTabs(Cols);
        BracketedPaste = false; MouseMode = 0; MouseSgr = false; FocusReporting = false; ReverseVideo = false;
    }

    /// <summary>Erases the entire current terminal tab (scrollback, live screen, main screen, scroll margins and pen) and homes the cursor.</summary>
    public void ClearAll()
    {
        lock (Sync)
        {
            _scrollback.Clear();
            ResetPen();
            OriginMode = false;
            _scrollTop = 0;
            _scrollBottom = Rows - 1;
            for (var y = 0; y < Rows; y++) _screen[y] = BlankLine(Cols, 0);
            if (_mainScreen != _screen)
                for (var y = 0; y < Rows; y++) _mainScreen[y] = BlankLine(Cols, 0);
            CursorX = 0;
            CursorY = 0;
            PendingWrap = false;
            ScrollbackTrimmed?.Invoke();
            Revision++;
        }
    }

    // ---------------------------------------------------------------- resize

    public void Resize(int cols, int rows)
    {
        cols = Math.Max(1, cols);
        rows = Math.Max(1, rows);
        lock (Sync)
        {
            if (cols == Cols && rows == Rows) return;
            _screen = ResizeGrid(_screen, cols, rows, !AlternateScreen, true);
            if (AlternateScreen) _mainScreen = ResizeGrid(_mainScreen, cols, rows, true, false);
            else _mainScreen = _screen;
            for (var i = 0; i < _scrollback.Count; i++) if (_scrollback[i].Length != cols) _scrollback[i] = ResizeLine(_scrollback[i], cols);
            Cols = cols; Rows = rows;
            _tabs = NewTabs(cols);
            _scrollTop = 0; _scrollBottom = rows - 1;
            CursorX = Math.Min(CursorX, cols - 1);
            CursorY = Math.Min(CursorY, rows - 1);
            PendingWrap = false;
            Revision++;
        }
    }

    private Cell[][] ResizeGrid(Cell[][] grid, int cols, int rows, bool useScrollback, bool trackCursor)
    {
        var lines = grid.Select(line => ResizeLine(line, cols)).ToList();
        if (rows < lines.Count)
        {
            var remove = lines.Count - rows;
            // Keep the cursor visible: drop empty lines from the bottom first, then push the top into scrollback.
            var emptyBottom = 0;
            if (trackCursor)
                while (emptyBottom < remove && lines.Count - 1 - emptyBottom > CursorY && IsBlank(lines[lines.Count - 1 - emptyBottom])) emptyBottom++;
            lines.RemoveRange(lines.Count - emptyBottom, emptyBottom);
            remove -= emptyBottom;
            for (var i = 0; i < remove; i++)
            {
                if (useScrollback) _scrollback.Add(lines[0]);
                lines.RemoveAt(0);
                if (trackCursor && CursorY > 0) CursorY--;
            }
        }
        else if (rows > lines.Count)
        {
            var add = rows - lines.Count;
            while (add > 0 && useScrollback && _scrollback.Count > 0 && trackCursor)
            {
                lines.Insert(0, ResizeLine(_scrollback[^1], cols));
                _scrollback.RemoveAt(_scrollback.Count - 1);
                CursorY++;
                add--;
            }
            while (add-- > 0) lines.Add(BlankLine(cols, 0));
        }
        return lines.ToArray();
    }

    private static bool IsBlank(Cell[] line) => line.All(cell => cell.Ch == ' ' && cell.Bg == 0);

    private static Cell[] ResizeLine(Cell[] line, int cols)
    {
        if (line.Length == cols) return line;
        var result = new Cell[cols];
        for (var i = 0; i < cols; i++) result[i] = i < line.Length ? line[i] : new Cell { Ch = ' ' };
        return result;
    }

    // ---------------------------------------------------------------- selection text

    public string GetText(int startRow, int startCol, int endRow, int endCol)
    {
        lock (Sync)
        {
            if (startRow > endRow || (startRow == endRow && startCol > endCol))
                (startRow, startCol, endRow, endCol) = (endRow, endCol, startRow, startCol);
            var builder = new StringBuilder();
            for (var row = startRow; row <= endRow; row++)
            {
                var line = GetAbsoluteLine(row);
                var from = row == startRow ? startCol : 0;
                var to = row == endRow ? endCol : line.Length - 1;
                var last = Math.Min(to, line.Length - 1);
                // Trim trailing blanks on lines that are not the selection's final partial line.
                if (row != endRow || endCol >= line.Length - 1)
                    while (last >= from && line[last].Ch == ' ') last--;
                for (var x = Math.Max(0, from); x <= last; x++)
                {
                    if ((line[x].Attr & CellAttr.WideTail) != 0) continue;
                    var ch = line[x].Ch;
                    builder.Append(ch == 0 ? " " : char.ConvertFromUtf32(ch is >= 0xD800 and <= 0xDFFF ? 0xFFFD : ch));
                }
                if (row != endRow) builder.Append('\n');
            }
            return builder.ToString();
        }
    }
}
