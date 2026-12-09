using XIME.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Musify.Core;

namespace Musify.Views;

public class LyricLineRenderItem
{
    public LyricLine Line { get; set; } = null!;
    public string[] Tokens { get; set; } = Array.Empty<string>();
    public long[] Starts { get; set; } = Array.Empty<long>();
    public long[] Durs { get; set; } = Array.Empty<long>();
    public double[] Widths { get; set; } = Array.Empty<double>();
    public double[] XOffsets { get; set; } = Array.Empty<double>();
    public int[] Rows { get; set; } = Array.Empty<int>();
    public Geometry?[] Glyphs { get; set; } = Array.Empty<Geometry?>();
    public FormattedText?[] WordSungTexts { get; set; } = Array.Empty<FormattedText?>();
    public FormattedText?[] WordFutureTexts { get; set; } = Array.Empty<FormattedText?>();
    public FormattedText?[] WordGlowTexts { get; set; } = Array.Empty<FormattedText?>();
    public FormattedText[] RowTexts { get; set; } = Array.Empty<FormattedText>();
    /// <summary>The same rows pre-drawn at the dim alpha, so inactive lines need no opacity layer per frame.</summary>
    public FormattedText[] RowTextsDim { get; set; } = Array.Empty<FormattedText>();
    public double[] RowXOffsets { get; set; } = Array.Empty<double>();
    public int LastInactiveAlphaByte { get; set; } = -1;
    public int TotalRows { get; set; } = 1;

    public long GapStart { get; set; } = -1;
    public long GapEnd { get; set; } = -1;
    public bool HasWordSync { get; set; }

    public double MeasuredHeight { get; set; }
    public double YPosition { get; set; }
}

public class LyricsView : Control
{
    private const double InterludeHeaderHeight = 56.0;
    private const double PaddingHorizontal = 32.0;
    private const double PaddingVertical = 14.0;
    private const double DefaultFontSize = 26.0;

    private static readonly Typeface MediumTypeface = new("Mont, Segoe UI, Inter, sans-serif", FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Color ColorFuture = Color.FromArgb(102, 255, 255, 255);
    private static readonly Color ColorSung = Colors.White;
    private static readonly IBrush FutureBrush = new SolidColorBrush(ColorFuture);
    private static readonly IBrush GlowTextBrush = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)); // faint soft white glow, blurred when drawn around the word being sung, as on Android
    private static readonly IBrush[] WhiteAlphaBrushes = BuildWhiteAlphaBrushes();
    private static readonly IBrush[] SweepBrushes = BuildSweepBrushes();

    private static readonly IImmutableEffect GlowBlur = new BlurEffect { Radius = 5 }.ToImmutable();

    private static IBrush[] BuildWhiteAlphaBrushes()
    {
        var arr = new IBrush[256];
        for (int i = 0; i < 256; i++)
            arr[i] = new SolidColorBrush(Color.FromArgb((byte)i, 255, 255, 255));
        return arr;
    }

    private static IBrush[] BuildSweepBrushes()
    {
        const int steps = 64;
        const double soft = 0.35;
        var arr = new IBrush[steps];
        for (int i = 0; i < steps; i++)
        {
            double p = (i + 0.5) / steps;
            double a = Clamp01(p * (1.0 + soft) - soft);
            double b = Clamp01(p * (1.0 + soft));
            arr[i] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(ColorSung, 0.0),
                    new GradientStop(ColorSung, a),
                    new GradientStop(ColorFuture, b),
                    new GradientStop(ColorFuture, 1.0)
                }
            };
        }
        return arr;
    }

    private static int AlphaByte(double alpha) =>
        Math.Clamp((int)(alpha * 255.0 + 0.5), 0, 255);

    private static IBrush WhiteAlpha(double alpha) =>
        WhiteAlphaBrushes[AlphaByte(alpha)];

    public static readonly StyledProperty<LyricsData?> LyricsProperty =
        AvaloniaProperty.Register<LyricsView, LyricsData?>(nameof(Lyrics));

    public static readonly StyledProperty<bool> IsPlayingProperty =
        AvaloniaProperty.Register<LyricsView, bool>(nameof(IsPlaying), true);

    public bool IsPlaying
    {
        get => GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public static readonly StyledProperty<long> CurrentTimeProperty =
        AvaloniaProperty.Register<LyricsView, long>(nameof(CurrentTime));

    public LyricsData? Lyrics
    {
        get => GetValue(LyricsProperty);
        set => SetValue(LyricsProperty, value);
    }

    public long CurrentTime
    {
        get => GetValue(CurrentTimeProperty);
        set => SetValue(CurrentTimeProperty, value);
    }

    static LyricsView()
    {
        AffectsMeasure<LyricsView>(LyricsProperty);
        // CurrentTime is not AffectsRender: the animation timer repaints only when something visibly changes.
        AffectsRender<LyricsView>(LyricsProperty);
    }

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private double _layoutWidth = -1;
    private bool _layoutDirty = true;

    private LyricsData? _lyrics;
    private long _currentTime = -1;

    public event Action<long>? SeekRequested;

    private readonly List<LyricLineRenderItem> _renderItems = new();
    private int _activeLineIndex = -1;
    private double _scrollY = 0;
    private double _targetScrollY = 0;
    private long _manualScrollUntil;
    private Point? _pointer;
    private int _hoverLine = -1;
    private int _hoverWord = -1;
    private bool _pressed;
    private static readonly IBrush HoverBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
    private static readonly IBrush WordHoverBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
    private static readonly IBrush PressedBrush = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255));

    private long _baseTime = -1;
    private long _baseStamp = 0;
    private long _pendingSeekTime = -1;
    private long _seekSuppressUntil = 0;
    private bool _attached;
    private bool _frameLoopActive;
    private long _lastFrameStamp;
    private long _lastAnimatedTime = -1;

    public LyricsView()
    {
        ClipToBounds = true;
    }

    private void StartFrameLoop()
    {
        if (_frameLoopActive || !_attached || !IsVisible) return;
        _frameLoopActive = true;
        _lastFrameStamp = Stopwatch.GetTimestamp();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame);
    }

    private void StopFrameLoop()
    {
        _frameLoopActive = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _lyrics = Lyrics;
        _currentTime = CurrentTime;
        RebuildRenderItems();
        if (Bounds.Width > 0) LayoutLines(Bounds.Width);
        UpdateActiveAndScroll();
        if (IsVisible) StartFrameLoop();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        StopFrameLoop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == LyricsProperty)
        {
            _lyrics = change.GetNewValue<LyricsData?>();
            RebuildRenderItems();
            if (Bounds.Width > 0) LayoutLines(Bounds.Width);
            UpdateActiveAndScroll();
            InvalidateMeasure();
            InvalidateVisual();
        }
        else if (change.Property == CurrentTimeProperty)
        {
            long newTime = change.GetNewValue<long>();
            long now = Stopwatch.GetTimestamp();
            if (_pendingSeekTime >= 0)
            {
                if (now < _seekSuppressUntil)
                {
                    // Discard old playback position reports that arrive right after seeking
                    if (Math.Abs(newTime - _pendingSeekTime) > 600) return;
                }
                _pendingSeekTime = -1;
            }

            // If time jumped significantly (manual seek on seekbar or externally), snap immediately
            bool isJump = _currentTime >= 0 && Math.Abs(newTime - _currentTime) > 1000;
            // The player reports the position coarsely and unevenly; snapping to each report made the word sweep jerk back and forth.
            long predicted = Now();
            _currentTime = newTime;
            // Follow the player closely: a report more than 150 ms away from the prediction snaps to it, a smaller one
            // is blended in half way, so the lyrics never drift ahead of the sound and then wait for it.
            _baseTime = !isJump && predicted >= 0 && Math.Abs(newTime - predicted) < 150
                ? predicted + (newTime - predicted) / 2
                : newTime;
            _baseStamp = now;
            UpdateActiveAndScroll(isJump);
            if (!_frameLoopActive && _attached && IsVisible && IsEffectivelyVisible) StartFrameLoop();
            if (isJump) InvalidateVisual();
        }
        else if (change.Property == IsPlayingProperty)
        {
            // Resuming: start counting from now, not from the last report before the pause.
            _baseStamp = Stopwatch.GetTimestamp();
            if (change.GetNewValue<bool>() && !_frameLoopActive && _attached && IsVisible && IsEffectivelyVisible) StartFrameLoop();
        }
        else if (change.Property == BoundsProperty)
        {
            var bounds = change.GetNewValue<Rect>();
            if (bounds.Width > 0)
            {
                LayoutLines(bounds.Width);
                UpdateActiveAndScroll();
                InvalidateVisual();
            }
        }
        else if (change.Property == IsVisibleProperty)
        {
            bool visible = change.GetNewValue<bool>();
            if (visible)
            {
                _lyrics = Lyrics;
                _currentTime = CurrentTime;
                RebuildRenderItems();
                if (Bounds.Width > 0) LayoutLines(Bounds.Width);
                UpdateActiveAndScroll();
                StartFrameLoop();
                InvalidateVisual();
            }
            else
            {
                StopFrameLoop();
            }
        }
    }

    private long Now()
    {
        if (_baseTime < 0) return -1;
        // Paused or stalled playback must not keep running the lyrics on: stand still when paused, and never
        // extrapolate further than a little past one position report.
        if (!IsPlaying) return _baseTime;
        double elapsedMs = (Stopwatch.GetTimestamp() - _baseStamp) * 1000.0 / Stopwatch.Frequency;
        return _baseTime + (long)Math.Min(elapsedMs, 350.0);
    }

    private void OnAnimationFrame(TimeSpan timestamp)
    {
        if (!_frameLoopActive || !_attached || !IsVisible)
        {
            _frameLoopActive = false;
            return;
        }

        long nowStamp = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((nowStamp - _lastFrameStamp) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _lastFrameStamp = nowStamp;

        if (IsEffectivelyVisible)
        {
            if (_manualScrollUntil != 0 && nowStamp >= _manualScrollUntil)
            {
                _manualScrollUntil = 0;
                _activeLineIndex = -1;
                UpdateActiveAndScroll();
            }
            long time = Now();
            bool timeChanged = time != _lastAnimatedTime;
            _lastAnimatedTime = time;
            int prevActive = _activeLineIndex;
            if (timeChanged) UpdateActiveAndScroll();
            // Repaint only when something visibly moves: a line change, the scroll, or a word sweep / interlude animation.
            // Plain line-synced lyrics between line changes cost nothing instead of a redraw per screen refresh.
            bool repaint = prevActive != _activeLineIndex || (timeChanged && NeedsTimeAnimation(time));

            // Smooth frame-rate-independent scroll interpolation
            if (Math.Abs(_targetScrollY - _scrollY) > 0.35)
            {
                double factor = 1.0 - Math.Exp(-dt * 8.0);
                _scrollY += (_targetScrollY - _scrollY) * factor;
                RefreshHover();
                repaint = true;
            }
            else if (_scrollY != _targetScrollY)
            {
                _scrollY = _targetScrollY;
                repaint = true;
            }

            // Avalonia 12.1.2's Wayland backend stalls ~90-111 ms whenever a RequestAnimationFrame
            // callback produces no visual invalidation (it misses the wl_surface.frame callback and
            // falls back to a ~100 ms polling timer). Always invalidate while visible and active.
            if (!repaint)
            {
                // Nothing moves (paused): look again shortly instead of redrawing at every screen refresh.
                Avalonia.Threading.DispatcherTimer.RunOnce(
                    () => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame), TimeSpan.FromMilliseconds(30));
                return;
            }
            InvalidateVisual();
        }
        else
        {
            _frameLoopActive = false;
            return;
        }

        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame);
    }

    private bool NeedsTimeAnimation(long t)
    {
        if (t < 0 || _renderItems.Count == 0) return false;
        int i = _activeLineIndex;
        if (i >= 0 && i < _renderItems.Count)
        {
            var item = _renderItems[i];
            if (item.GapStart >= 0 && t >= item.GapStart - 300 && t < item.GapEnd + 400) return true;
            if (item.HasWordSync && item.Starts.Length > 0)
            {
                int last = item.Starts.Length - 1;
                long end = item.Starts[last] + Math.Max(60L, item.Durs[last]) + 500;
                if (t >= item.Starts[0] - 50 && t <= end) return true;
            }
        }
        // Upcoming interlude intro animation on the next line.
        int n = i + 1;
        if (n >= 0 && n < _renderItems.Count)
        {
            var next = _renderItems[n];
            if (next.GapStart >= 0 && t >= next.GapStart - 300 && t < next.GapEnd + 400) return true;
        }
        return false;
    }

    private void RebuildRenderItems()
    {
        _renderItems.Clear();
        _activeLineIndex = -1;
        _scrollY = 0;
        _targetScrollY = 0;
        _manualScrollUntil = 0;
        _hoverLine = _hoverWord = -1;
        _pressed = false;
        Cursor = null;

        if (_lyrics == null || _lyrics.Lines.Count == 0) return;

        for (int i = 0; i < _lyrics.Lines.Count; i++)
        {
            var line = _lyrics.Lines[i];
            var item = new LyricLineRenderItem { Line = line };

            // Interlude gap calculation
            long prevEnd = i == 0 ? 0 : LineEnd(_lyrics.Lines[i - 1]);
            if (line.Time - prevEnd >= 5000 && line.Time > 0)
            {
                item.GapStart = prevEnd;
                item.GapEnd = line.Time;
            }

            bool hasWordSync = false;
            foreach (var w in line.Words)
            {
                if (w.StartTime != -1 && w.StartTime != line.Time) { hasWordSync = true; break; }
            }
            item.HasWordSync = hasWordSync;

            var tokens = new List<string>();
            var starts = new List<long>();
            var durs = new List<long>();

            if (hasWordSync && line.Words.Count > 0)
            {
                foreach (var w in line.Words)
                {
                    if (string.IsNullOrEmpty(w.Text)) continue;
                    tokens.Add(w.Text);
                    starts.Add(w.StartTime);
                    durs.Add(w.Duration);
                }
            }
            else
            {
                string text = line.Text ?? "";
                var matches = System.Text.RegularExpressions.Regex.Matches(text, @"\S+\s*");
                foreach (System.Text.RegularExpressions.Match m in matches)
                {
                    if (!string.IsNullOrEmpty(m.Value))
                    {
                        tokens.Add(m.Value);
                        starts.Add(line.Time);
                        durs.Add(Math.Max(50L, line.Duration));
                    }
                }
            }

            if (tokens.Count == 0 && !string.IsNullOrEmpty(line.Text))
            {
                tokens.Add(line.Text);
                starts.Add(line.Time);
                durs.Add(Math.Max(50L, line.Duration));
            }

            item.Tokens = tokens.ToArray();
            item.Starts = starts.ToArray();
            item.Durs = durs.ToArray();
            _renderItems.Add(item);
        }

        _layoutDirty = true;
        double initialW = Bounds.Width > 0 ? Bounds.Width : 450;
        LayoutLines(initialW);
    }

    private static long LineEnd(LyricLine l)
    {
        if (l.Words.Count == 0) return l.Time + Math.Clamp(l.Duration, 0, 2500);
        var w = l.Words[l.Words.Count - 1];
        long s = w.StartTime < 0 ? l.Time : w.StartTime;
        return s + Math.Clamp(w.Duration, 0, 2500);
    }

    private void LayoutLines(double width)
    {
        // Text shaping is expensive: only re-layout when the width or the lyrics change, not on every measure/arrange pass.
        if (!_layoutDirty && Math.Abs(width - _layoutWidth) < 0.5) return;
        _layoutDirty = false;
        _layoutWidth = width;
        double availWidth = Math.Max(100.0, width - PaddingHorizontal * 2);
        double currentY = 0;

        var ftSpaceA = new FormattedText("A B", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MediumTypeface, DefaultFontSize, Brushes.White);
        var ftSpaceB = new FormattedText("AB", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MediumTypeface, DefaultFontSize, Brushes.White);
        double spaceWidth = Math.Max(7.0, ftSpaceA.Width - ftSpaceB.Width);

        foreach (var item in _renderItems)
        {
            item.YPosition = currentY;
            int n = item.Tokens.Length;
            bool buildGlyphs = item.WordSungTexts.Length != n;
            if (buildGlyphs)
            {
                // Shape each word once and cache FormattedText instances so Skia uses its glyph atlas cache (SkStrikeCache).
                item.Glyphs = new Geometry?[n];
                item.WordSungTexts = new FormattedText?[n];
                item.WordFutureTexts = new FormattedText?[n];
                item.WordGlowTexts = new FormattedText?[n];
                item.Widths = new double[n];
                for (int i = 0; i < n; i++)
                {
                    string trimmedTok = item.Tokens[i].TrimEnd();
                    if (trimmedTok.Length == 0)
                    {
                        item.Widths[i] = 0;
                        continue;
                    }
                    var ftSung = new FormattedText(
                        trimmedTok,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        MediumTypeface,
                        DefaultFontSize,
                        Brushes.White);
                    item.WordSungTexts[i] = ftSung;
                    item.Widths[i] = ftSung.Width;
                    if (item.HasWordSync)
                    {
                        item.WordFutureTexts[i] = new FormattedText(
                            trimmedTok,
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            MediumTypeface,
                            DefaultFontSize,
                            FutureBrush);
                        item.WordGlowTexts[i] = new FormattedText(
                            trimmedTok,
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            MediumTypeface,
                            DefaultFontSize,
                            GlowTextBrush);
                    // Skip BuildGeometry: rendering uses Skia's hardware glyph atlas via FormattedText + PushClip.
                    }
                }
            }
            item.XOffsets = new double[n];
            item.Rows = new int[n];

            double[] fullWidths = new double[n];
            for (int i = 0; i < n; i++)
            {
                string token = item.Tokens[i];
                string trimmed = token.TrimEnd();

                int trailingSpaces = token.Length - trimmed.Length;
                if (trailingSpaces > 0)
                {
                    fullWidths[i] = item.Widths[i] + trailingSpaces * spaceWidth;
                }
                else if (i < n - 1 && !token.EndsWith('-'))
                {
                    fullWidths[i] = item.Widths[i] + spaceWidth;
                }
                else
                {
                    fullWidths[i] = item.Widths[i];
                }
            }

            int row = 0;
            double curX = 0;
            int idx = 0;

            while (idx < n)
            {
                int endIdx = idx;
                double unitWidth = 0;
                while (true)
                {
                    unitWidth += fullWidths[endIdx];
                    if (char.IsWhiteSpace(item.Tokens[endIdx][^1]) || !item.Tokens[endIdx].EndsWith('-') || endIdx == n - 1) break;
                    endIdx++;
                }

                double unitFit = unitWidth - (fullWidths[endIdx] - item.Widths[endIdx]);
                if (curX > 0 && curX + unitFit > availWidth)
                {
                    row++;
                    curX = 0;
                }

                for (int k = idx; k <= endIdx; k++)
                {
                    item.Rows[k] = row;
                    item.XOffsets[k] = curX;
                    curX += fullWidths[k];
                }
                idx = endIdx + 1;
            }

            item.TotalRows = row + 1;
            double rowHeight = DefaultFontSize * 1.35;
            double[] rowWidths = new double[item.TotalRows];
            for (int k = 0; k < n; k++)
            {
                rowWidths[item.Rows[k]] = item.XOffsets[k] + item.Widths[k];
            }

            for (int k = 0; k < n; k++)
            {
                item.XOffsets[k] += PaddingHorizontal + Math.Max(0.0, (availWidth - rowWidths[item.Rows[k]]) / 2.0);
            }

            // Build a single FormattedText per visual row for fast inactive/line-synced rendering (1 DrawText call per row).
            item.RowTexts = new FormattedText[item.TotalRows];
            item.RowTextsDim = new FormattedText[item.TotalRows];
            item.RowXOffsets = new double[item.TotalRows];
            item.LastInactiveAlphaByte = -1;
            for (int r = 0; r < item.TotalRows; r++)
            {
                var sb = new System.Text.StringBuilder();
                double rowX = -1;
                for (int k = 0; k < n; k++)
                {
                    if (item.Rows[k] != r) continue;
                    if (rowX < 0) rowX = item.XOffsets[k];
                    string tok = item.Tokens[k];
                    string trim = tok.TrimEnd();
                    sb.Append(trim);
                    int spaces = tok.Length - trim.Length;
                    if (spaces > 0) sb.Append(' ', spaces);
                    else if (k < n - 1 && item.Rows[k + 1] == r && !tok.EndsWith('-')) sb.Append(' ');
                }
                string rowStr = sb.ToString().TrimEnd();
                item.RowTexts[r] = new FormattedText(
                    rowStr.Length > 0 ? rowStr : " ",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    MediumTypeface,
                    DefaultFontSize,
                    Brushes.White);
                item.RowTextsDim[r] = new FormattedText(
                    rowStr.Length > 0 ? rowStr : " ",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    MediumTypeface,
                    DefaultFontSize,
                    WhiteAlpha(0.5));
                item.RowXOffsets[r] = rowX >= 0 ? rowX : PaddingHorizontal + Math.Max(0.0, (availWidth - item.RowTexts[r].Width) / 2.0);
            }

            double header = item.GapStart >= 0 ? InterludeHeaderHeight : 0;
            item.MeasuredHeight = item.TotalRows * rowHeight + PaddingVertical * 2 + header;
            currentY += item.MeasuredHeight;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width) || availableSize.Width <= 0
            ? (Bounds.Width > 0 ? Bounds.Width : 450)
            : availableSize.Width;

        LayoutLines(w);

        double totalHeight = 0;
        if (_renderItems.Count > 0)
        {
            var last = _renderItems[^1];
            totalHeight = last.YPosition + last.MeasuredHeight;
        }

        double h = double.IsInfinity(availableSize.Height) || double.IsNaN(availableSize.Height) || availableSize.Height <= 0
            ? Math.Max(totalHeight, 350)
            : availableSize.Height;

        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (finalSize.Width > 0)
        {
            LayoutLines(finalSize.Width);
            UpdateActiveAndScroll();
        }
        return base.ArrangeOverride(finalSize);
    }

    private void UpdateActiveAndScroll(bool immediateSnap = false)
    {
        if (_lyrics == null || _renderItems.Count == 0) return;
        long t = Now();
        int active = _lyrics.GetLineIndexForTime(t);

        // Check for upcoming interlude to center it
        for (int i = 0; i < _renderItems.Count; i++)
        {
            var item = _renderItems[i];
            if (item.GapStart >= 0 && t >= item.GapStart && t < item.GapEnd)
            {
                active = i;
                break;
            }
        }

        if (active != _activeLineIndex || immediateSnap)
        {
            _activeLineIndex = active;
            if (_manualScrollUntil == 0 && _activeLineIndex >= 0 && _activeLineIndex < _renderItems.Count)
            {
                var targetItem = _renderItems[_activeLineIndex];
                double targetCenter = targetItem.YPosition + targetItem.MeasuredHeight / 2.0;
                double viewCenter = Bounds.Height / 2.0;
                _targetScrollY = Math.Max(0, targetCenter - viewCenter);
                if (immediateSnap)
                {
                    _scrollY = _targetScrollY;
                }
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        // Keep whitespace between words and lines available for scrolling and seeking.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        long t = Now();
        double viewHeight = Bounds.Height;
        double rowHeight = DefaultFontSize * 1.35;

        if (_renderItems.Count == 0)
        {
            var ft = new FormattedText(
                "No lyrics available",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                MediumTypeface,
                18.0,
                WhiteAlphaBrushes[90]);
            double cx = Math.Max(0, (Bounds.Width - ft.Width) / 2.0);
            double cy = Math.Max(0, (Bounds.Height - ft.Height) / 2.0);
            context.DrawText(ft, new Point(cx, cy));
            return;
        }

        using (context.PushTransform(Matrix.CreateTranslation(0, -_scrollY)))
        {
            for (int i = 0; i < _renderItems.Count; i++)
            {
                var item = _renderItems[i];
                double top = item.YPosition;
                if (top + item.MeasuredHeight < _scrollY - 100 || top > _scrollY + viewHeight + 100)
                {
                    continue; // Cull offscreen lines
                }

                bool isActive = i == _activeLineIndex;
                bool hasDots = item.GapStart >= 0;

                // Draw interlude jumping dots if applicable
                if (hasDots)
                {
                    DrawInterludeDots(context, item, t);
                }

                double lineTop = top + (hasDots ? InterludeHeaderHeight : 0);
                if (i == _hoverLine)
                {
                    var lineRect = new Rect(8, lineTop + 3, Math.Max(0, Bounds.Width - 16),
                        item.MeasuredHeight - (hasDots ? InterludeHeaderHeight : 0) - 6);
                    context.DrawRectangle(_pressed && _hoverWord < 0 ? PressedBrush : HoverBrush, null, lineRect, 10, 10);
                }

                if (!isActive || t < 0)
                {
                    // Draw inactive lines per visual row via Skia's glyph cache without mutating FormattedText (avoids HarfBuzz re-shaping).
                    double alpha = i == _hoverLine ? 0.92 : 0.5;
                    if (i == _hoverLine && _hoverWord >= 0 && _hoverWord < item.Tokens.Length)
                    {
                        double hx = item.XOffsets[_hoverWord];
                        double hRowTop = lineTop + PaddingVertical + item.Rows[_hoverWord] * rowHeight;
                        context.DrawRectangle(_pressed ? PressedBrush : WordHoverBrush, null,
                            new Rect(hx - 4, hRowTop - 2, item.Widths[_hoverWord] + 8, rowHeight + 4), 7, 7);
                    }
                    if (i == _hoverLine)
                    {
                        using (context.PushOpacity(alpha))
                        {
                            for (int r = 0; r < item.RowTexts.Length; r++)
                            {
                                double rowTop = lineTop + PaddingVertical + r * rowHeight;
                                double baseline = rowTop + (rowHeight - DefaultFontSize) / 2.0;
                                context.DrawText(item.RowTexts[r], new Point(item.RowXOffsets[r], baseline));
                            }
                        }
                    }
                    else
                    {
                        // Pre-dimmed text: no per-line opacity layer (a saveLayer per visible line every frame made scrolling lag).
                        for (int r = 0; r < item.RowTextsDim.Length; r++)
                        {
                            double rowTop = lineTop + PaddingVertical + r * rowHeight;
                            double baseline = rowTop + (rowHeight - DefaultFontSize) / 2.0;
                            context.DrawText(item.RowTextsDim[r], new Point(item.RowXOffsets[r], baseline));
                        }
                    }
                    continue;
                }

                if (!item.HasWordSync)
                {
                    // Line-synced active line: draw each visual row with a single scale transform via Skia's glyph cache.
                    double lineScale = 1.0;
                    double lineLiftY = 0.0;
                    double lineCx = Bounds.Width / 2.0;
                    double lineCy = lineTop + PaddingVertical + (item.TotalRows * rowHeight) / 2.0;
                    var lineTransform = Matrix.CreateTranslation(-lineCx, -lineCy) *
                                        Matrix.CreateScale(lineScale, lineScale) *
                                        Matrix.CreateTranslation(lineCx, lineCy + lineLiftY);
                    using (context.PushTransform(lineTransform))
                    {
                        for (int r = 0; r < item.RowTexts.Length; r++)
                        {
                            double rowTop = lineTop + PaddingVertical + r * rowHeight;
                            double baseline = rowTop + (rowHeight - DefaultFontSize) / 2.0;
                            context.DrawText(item.RowTexts[r], new Point(item.RowXOffsets[r], baseline));
                        }
                    }
                    continue;
                }

                // Active word-synced line: per-word zoom and sweep
                for (int k = 0; k < item.Tokens.Length; k++)
                {
                    double rowTop = lineTop + PaddingVertical + item.Rows[k] * rowHeight;
                    double baseline = rowTop + (rowHeight - DefaultFontSize) / 2.0;
                    double x = item.XOffsets[k];
                    if (i == _hoverLine && k == _hoverWord)
                        context.DrawRectangle(_pressed ? PressedBrush : WordHoverBrush, null,
                            new Rect(x - 4, rowTop - 2, item.Widths[k] + 8, rowHeight + 4), 7, 7);

                    long dur = Math.Max(60L, item.Durs[k]);
                    double p = Clamp01((t - item.Starts[k]) / (double)dur);
                    double rise = EaseOut(Clamp01((t - item.Starts[k]) / (double)Math.Max(120L, Math.Min(dur, 450L))));
                    double fall = Smooth((t - (item.Starts[k] + dur)) / 450.0);
                    double bump = rise * (1.0 - fall);

                    if (p <= 0.0 && bump <= 0.001)
                    {
                        if (item.WordFutureTexts[k] is { } futureFt)
                            context.DrawText(futureFt, new Point(x, baseline));
                        continue;
                    }
                    if (p >= 1.0 && bump <= 0.001)
                    {
                        if (item.WordSungTexts[k] is { } sungFt)
                            context.DrawText(sungFt, new Point(x, baseline));
                        continue;
                    }

                    double scale = 1.0 + 0.035 * bump;
                    double liftY = -4.0 * bump;
                    double slideX = -2.0 * bump;
                    double glow = Smooth((t - item.Starts[k]) / Math.Min(90.0, dur * 0.3)) * (1.0 - fall);

                    double cx = x + item.Widths[k] / 2.0;
                    double cy = rowTop + rowHeight / 2.0;

                    var transform = Matrix.CreateTranslation(-cx, -cy) *
                                    Matrix.CreateScale(scale, scale) *
                                    Matrix.CreateTranslation(cx + slideX, cy + liftY);

                    using (context.PushTransform(transform))
                    {
                        if (glow > 0.08 && item.WordGlowTexts[k] is { } glowFt)
                        {
                            // Smooth halo: the word drawn in soft white through a real gaussian blur (the Android text shadow),
                            // faded in and out with the word's timing.
                            using (context.PushOpacity(Math.Min(1.0, glow)))
                            using (context.PushEffect(GlowBlur, new Rect(x - 16, rowTop - 16, item.Widths[k] + 32, rowHeight + 32)))
                                context.DrawText(glowFt, new Point(x, baseline));
                        }

                        if (p <= 0.0)
                        {
                            if (item.WordFutureTexts[k] is { } futureFt)
                                context.DrawText(futureFt, new Point(x, baseline));
                        }
                        else if (p >= 1.0)
                        {
                            if (item.WordSungTexts[k] is { } sungFt)
                                context.DrawText(sungFt, new Point(x, baseline));
                        }
                        else
                        {
                            // White fills the word from left to right with a feathered edge that fades into the dim text.
                            if (item.WordFutureTexts[k] is { } futureFt)
                                context.DrawText(futureFt, new Point(x, baseline));
                            if (item.WordSungTexts[k] is { } sungFt)
                            {
                                const double feather = 0.4;
                                double edge = p * (1.0 + feather);
                                var mask = new LinearGradientBrush
                                {
                                    StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                                    EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                                    GradientStops =
                                    {
                                        new GradientStop(Colors.White, 0),
                                        new GradientStop(Colors.White, Math.Clamp(edge - feather, 0.0, 1.0)),
                                        new GradientStop(Colors.Transparent, Math.Clamp(edge, 0.0, 1.0)),
                                        new GradientStop(Colors.Transparent, 1),
                                    },
                                };
                                using (context.PushOpacityMask(mask, new Rect(x - 2, rowTop - 8, item.Widths[k] + 4, rowHeight + 16)))
                                    context.DrawText(sungFt, new Point(x, baseline));
                            }
                        }
                    }
                }
            }
        }
    }

    private static void DrawWord(DrawingContext context, Geometry? glyph, IBrush brush, double x, double y)
    {
        if (glyph == null) return;
        using (context.PushTransform(Matrix.CreateTranslation(x, y)))
            context.DrawGeometry(brush, null, glyph);
    }

    public void SetAnimating(bool active)
    {
        if (active) StartFrameLoop();
        else StopFrameLoop();
    }

    private void DrawInterludeDots(DrawingContext context, LyricLineRenderItem item, long t)
    {
        double span = Math.Max(1.0, item.GapEnd - item.GapStart);
        double p = t < 0 ? 0 : Clamp01((t - item.GapStart) / span);
        double enter = t < 0 ? 0 : Smooth((t - (item.GapStart - 300)) / 300.0);
        double exit = t < 0 ? 0 : Smooth((t - (item.GapEnd - 350)) / 350.0);
        double presence = enter * (1.0 - exit);

        double cx = Bounds.Width / 2.0;
        double cy = item.YPosition + InterludeHeaderHeight / 2.0;
        double spacing = 20.0;
        double r0 = 4.5;

        for (int k = 0; k < 3; k++)
        {
            double segStart = k / 3.0;
            double segEnd = (k + 1) / 3.0;
            double segProgress = Clamp01((p - segStart) / (segEnd - segStart));

            double jumpFrac = Clamp01(segProgress / 0.65);
            double jumpCurve = Math.Sin(Math.PI * jumpFrac);

            double jumpY = 8.5 * jumpCurve * presence;
            double exitY = 18.0 * exit;
            double y = cy - jumpY - exitY;
            double x = cx + (k - 1) * spacing;

            double fillProgress = Smooth(Clamp01(segProgress / 0.5));
            double baseAlpha = 0.32 + 0.15 * enter;
            double alpha = (baseAlpha + (1.0 - baseAlpha) * fillProgress) * (1.0 - exit);

            double baseScale = 0.75 + 0.25 * fillProgress;
            double jumpScale = 0.18 * jumpCurve;
            double r = r0 * (baseScale + jumpScale) * (1.0 + 0.25 * exit);

            // Halo glow
            double haloStrength = fillProgress * presence * (1.0 - exit);
            if (haloStrength > 0.02)
            {
                context.DrawEllipse(WhiteAlphaBrushes[Math.Clamp((int)(45 * haloStrength), 0, 255)], null, new Point(x, y), r * 2.3, r * 2.3);
                context.DrawEllipse(WhiteAlphaBrushes[Math.Clamp((int)(80 * haloStrength), 0, 255)], null, new Point(x, y), r * 1.5, r * 1.5);
            }

            context.DrawEllipse(WhiteAlpha(Clamp01(alpha)), null, new Point(x, y), r, r);
        }
    }

    private (int Line, int Word) HitLyric(Point point)
    {
        double y = point.Y + _scrollY;
        for (int i = 0; i < _renderItems.Count; i++)
        {
            var item = _renderItems[i];
            if (y < item.YPosition || y >= item.YPosition + item.MeasuredHeight) continue;
            if (item.GapStart >= 0 && y < item.YPosition + InterludeHeaderHeight) return (i, -2);
            if (item.Line.Time < 0) return (-1, -1);
            double top = item.YPosition + (item.GapStart >= 0 ? InterludeHeaderHeight : 0) + PaddingVertical;
            double height = DefaultFontSize * 1.35;
            if (item.HasWordSync)
                for (int k = 0; k < item.Tokens.Length; k++)
                    if (item.Starts[k] >= 0 && y >= top + item.Rows[k] * height - 2 &&
                        y < top + (item.Rows[k] + 1) * height + 2 &&
                        point.X >= item.XOffsets[k] - 4 && point.X < item.XOffsets[k] + item.Widths[k] + 4)
                        return (i, k);
            return (i, -1);
        }
        return (-1, -1);
    }

    private void RefreshHover()
    {
        var hit = _pointer is Point point ? HitLyric(point) : (-1, -1);
        if (_hoverLine == hit.Item1 && _hoverWord == hit.Item2) return;
        (_hoverLine, _hoverWord) = hit;
        Cursor = _hoverLine >= 0 ? HandCursor : null;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        RefreshHover();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        _pressed = false;
        RefreshHover();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_renderItems.Count == 0 || e.Delta.Y == 0) return;
        var last = _renderItems[^1];
        double maximum = Math.Max(0, last.YPosition + last.MeasuredHeight - Bounds.Height / 2);
        _manualScrollUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 5;
        _targetScrollY = Math.Clamp(_targetScrollY - e.Delta.Y * 65, 0, maximum);
        _pointer = e.GetPosition(this);
        RefreshHover();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pointer = e.GetPosition(this);
        RefreshHover();
        if (_hoverLine < 0) return;
        _pressed = true;
        var item = _renderItems[_hoverLine];
        long time = _hoverWord == -2 ? item.GapStart : _hoverWord >= 0 ? item.Starts[_hoverWord] : item.Line.Time;
        _manualScrollUntil = 0;
        _activeLineIndex = -1;
        _pendingSeekTime = time;
        _seekSuppressUntil = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.75);
        _currentTime = time;
        _baseTime = time;
        _baseStamp = Stopwatch.GetTimestamp();
        SeekRequested?.Invoke(time);
        UpdateActiveAndScroll(true);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _pressed = false;
        InvalidateVisual();
    }
    private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);
    private static double EaseOut(double x) { double inv = 1.0 - x; return 1.0 - inv * inv * inv; }
    private static double Smooth(double x) { x = Clamp01(x); return x * x * (3.0 - 2.0 * x); }
}




