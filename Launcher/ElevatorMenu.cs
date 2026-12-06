using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Voltrix.Shared;

namespace VoltDsk;

/// <summary>
/// The desktop version of XIME's ElevatorMenu (XIME.UI FooterMenu + Elevator). A row of icons that does not fit is split into pages ("layers"); the
/// elevator button sits in the middle of every row, showing which way more icons lie. The mouse wheel over the row, a click on the button, or a
/// long press (500 ms) that opens the radial layer picker move between layers; the layer after the last is the first again.
/// This file holds the paging rules, the button and the picker. The Dock, MiniDock and FavDock use them from MainWindow.Elevator.cs.
/// </summary>
internal static class ElevatorPager
{
    /// <summary>One icon slot of a dock row: the 47 px icon button (44 px column plus 1.5 px padding each side) plus the 12 px between icons.</summary>
    public const double SlotWidth = 59;
    public const string IdPrefix = "__elevator__";

    /// <summary>How many slots a row of this width has (the elevator button takes one when the icons need paging).</summary>
    public static int Capacity(double rowWidth, int minimum = 3) => Math.Max(minimum, (int)Math.Floor((rowWidth + 12) / SlotWidth));

    /// <summary>Pages needed: one when everything fits (<paramref name="fit"/> icons), otherwise <paramref name="size"/> icons per page.</summary>
    public static int PageCount(int total, int fit, int size) => total <= fit ? 1 : (int)Math.Ceiling(total / (double)size);

    /// <summary>The icons of one page with the elevator always fixed in the center slot: [left half][elevator][right half]. Icons fill
    /// outwards from the elevator (1 icon sits just left of it, 2 left and right, 3 two left and one right ...) and empty slots are invisible
    /// spacers so the elevator button stays permanently centered even on a single page. <paramref name="page"/> wraps round and is corrected in place.</summary>
    public static List<T> Layout<T>(IReadOnlyList<T> all, int fit, int size, ref int page, Func<int, int, T> makeElevator, Func<T> makeSpacer)
    {
        var pages = PageCount(all.Count, fit, size);
        page = pages <= 1 ? 0 : ((page % pages) + pages) % pages;
        var slice = all.Skip(page * size).Take(size).ToList();
        var leftSlots = size / 2;
        var rightSlots = size - leftSlots;
        var left = Math.Min(leftSlots, (slice.Count + 1) / 2);
        var right = Math.Min(rightSlots, slice.Count - left);
        var row = new List<T>(size + 1);
        for (var i = 0; i < leftSlots - left; i++) row.Add(makeSpacer());
        row.AddRange(slice.Take(left));
        row.Add(makeElevator(page, pages));
        row.AddRange(slice.Skip(left).Take(right));
        for (var i = 0; i < rightSlots - right; i++) row.Add(makeSpacer());
        return row;
    }
}

/// <summary>The elevator button: an up and a down arrow, the page number below. Arrows follow XIME's rules and 300 ms slide+fade animation:
/// the first layer shows only the down arrow (up slides out to -20 px), the last only the up arrow (down slides out to +20 px),
/// and middle layers pull both arrows apart to -6 / +6 px.</summary>
internal sealed class ElevatorButton : Control
{
    public static readonly StyledProperty<int> PageProperty = AvaloniaProperty.Register<ElevatorButton, int>(nameof(Page));
    public static readonly StyledProperty<int> PagesProperty = AvaloniaProperty.Register<ElevatorButton, int>(nameof(Pages), 1);

    private sealed class ArrowAnimState
    {
        public double FromTopY, ToTopY, FromTopA, ToTopA;
        public double FromBotY, ToBotY, FromBotA, ToBotA;
        public long StartMs;
        public double DurationMs = 300.0;
        public int LastPage = -1, LastPages = -1;

        public (double TopY, double TopA, double BotY, double BotA, bool Active) Sample(long nowMs)
        {
            var t = DurationMs <= 0 ? 1.0 : Math.Clamp((nowMs - StartMs) / DurationMs, 0.0, 1.0);
            // Smooth cubic ease-out matching Android XIME's 300ms arrow glide
            var e = 1.0 - Math.Pow(1.0 - t, 3.0);
            return (
                FromTopY + (ToTopY - FromTopY) * e,
                FromTopA + (ToTopA - FromTopA) * e,
                FromBotY + (ToBotY - FromBotY) * e,
                FromBotA + (ToBotA - FromBotA) * e,
                t < 1.0
            );
        }
    }

    private static readonly Dictionary<string, ArrowAnimState> RowAnims = new(StringComparer.Ordinal);
    private static event Action<string>? ArrowTransitionStarted;
    private static readonly Typeface Face = new("Open Sans");
    private readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private bool _pressed, _held, _swiped;
    private Point _pressPos;
    private double _pressScale = 1.0;

    public int Page { get => GetValue(PageProperty); set => SetValue(PageProperty, value); }
    public int Pages { get => GetValue(PagesProperty); set => SetValue(PagesProperty, value); }

    /// <summary>+1 for the next layer, -1 for the previous one.</summary>
    public event Action<ElevatorButton, int>? Step;
    /// <summary>The 500 ms hold: the radial picker should open.</summary>
    public event Action<ElevatorButton>? HoldStarted;
    /// <summary>While the picker is open: the pointer moved (position relative to this button).</summary>
    public event Action<ElevatorButton, Point>? HoldMoved;
    /// <summary>While the picker is open: the button was released (or the pointer was lost).</summary>
    public event Action<ElevatorButton>? HoldEnded;

    private static (double TopY, double TopA, double BotY, double BotA) RestPose(int page, int pages)
    {
        if (pages <= 1) return (-6, 0.35, 6, 0.35);
        if (page <= 0) return (-20, 0, 0, 1);
        if (page >= pages - 1) return (0, 1, 20, 0);
        return (-6, 1, 6, 1);
    }

    /// <summary>Starts Android XIME's exact 300 ms arrow slide+fade transition for the given row key ("dock" | "mini" | "fav").</summary>
    public static void BeginArrowTransition(string rowKey, int oldLayer, int targetLayer, int totalLayers)
    {
        var now = Environment.TickCount64;
        if (!RowAnims.TryGetValue(rowKey, out var state))
        {
            var rest = RestPose(oldLayer, totalLayers);
            state = new ArrowAnimState
            {
                FromTopY = rest.TopY, ToTopY = rest.TopY, FromTopA = rest.TopA, ToTopA = rest.TopA,
                FromBotY = rest.BotY, ToBotY = rest.BotY, FromBotA = rest.BotA, ToBotA = rest.BotA,
                StartMs = now - 1000, LastPage = oldLayer, LastPages = totalLayers,
            };
            RowAnims[rowKey] = state;
        }

        var cur = state.Sample(now);
        var fromTopY = cur.TopY;
        var fromTopA = cur.TopA;
        var fromBotY = cur.BotY;
        var fromBotA = cur.BotA;

        double toTopY, toTopA, toBotY, toBotA;
        if (targetLayer <= 0)
        {
            toTopY = -20; toTopA = 0;
            toBotY = 0; toBotA = 1;
        }
        else if (targetLayer >= totalLayers - 1)
        {
            toTopY = 0; toTopA = 1;
            toBotY = 20; toBotA = 0;
        }
        else
        {
            toTopY = -6; toTopA = 1;
            toBotY = 6; toBotA = 1;
        }

        state.FromTopY = fromTopY; state.ToTopY = toTopY;
        state.FromTopA = fromTopA; state.ToTopA = toTopA;
        state.FromBotY = fromBotY; state.ToBotY = toBotY;
        state.FromBotA = fromBotA; state.ToBotA = toBotA;
        state.StartMs = now;
        state.DurationMs = 300.0;
        state.LastPage = targetLayer;
        state.LastPages = totalLayers;
        ArrowTransitionStarted?.Invoke(rowKey);
    }

    private string RowKey() =>
        Tag is string id && id.StartsWith(ElevatorPager.IdPrefix, StringComparison.Ordinal)
            ? id[ElevatorPager.IdPrefix.Length..]
            : "dock";

    static ElevatorButton()
    {
        AffectsRender<ElevatorButton>(PageProperty, PagesProperty);
        PagesProperty.Changed.AddClassHandler<ElevatorButton>((button, _) => button.IsHitTestVisible = button.Pages > 0);   // Pages 0 = an empty slot
    }

    public ElevatorButton()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        _hold.Tick += (_, _) =>
        {
            _hold.Stop();
            if (!_pressed) return;
            _held = true;
            HoldStarted?.Invoke(this);
        };
        _animTimer.Tick += (_, _) =>
        {
            var targetScale = _pressed ? 0.85 : 1.0;
            _pressScale += (targetScale - _pressScale) * 0.35;
            if (Math.Abs(targetScale - _pressScale) < 0.004) _pressScale = targetScale;

            var keepGoing = Math.Abs(targetScale - _pressScale) >= 0.004;
            if (RowAnims.TryGetValue(RowKey(), out var st) && st.Sample(Environment.TickCount64).Active)
                keepGoing = true;

            InvalidateVisual();
            if (!keepGoing) _animTimer.Stop();
        };
    }

    private void OnArrowTransitionStarted(string rowKey)
    {
        if (string.Equals(rowKey, RowKey(), StringComparison.Ordinal))
            _animTimer.Start();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ArrowTransitionStarted += OnArrowTransitionStarted;
        if (RowAnims.TryGetValue(RowKey(), out var st) && st.Sample(Environment.TickCount64).Active)
            _animTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ArrowTransitionStarted -= OnArrowTransitionStarted;
        _animTimer.Stop();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _held = false;
        _swiped = false;
        _pressPos = e.GetPosition(this);
        e.Pointer.Capture(this);
        _hold.Start();
        _animTimer.Start();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_held)
        {
            HoldMoved?.Invoke(this, e.GetPosition(this));
            return;
        }
        if (_pressed && !_swiped && Pages > 1)
        {
            var dy = e.GetPosition(this).Y - _pressPos.Y;
            if (Math.Abs(dy) > 20)
            {
                _hold.Stop();
                _swiped = true;
                Step?.Invoke(this, dy > 0 ? +1 : -1);
                _animTimer.Start();
            }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!_pressed) return;
        _hold.Stop();
        var wasHeld = _held;
        var wasSwiped = _swiped;
        _pressed = false;
        _held = false;
        _swiped = false;
        e.Pointer.Capture(null);
        _animTimer.Start();
        if (wasHeld) HoldEnded?.Invoke(this);
        else if (!wasSwiped && Pages > 1) Step?.Invoke(this, +1);   // a plain click goes to the next layer
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _hold.Stop();
        if (_held) HoldEnded?.Invoke(this);
        _pressed = false;
        _held = false;
        _swiped = false;
        _animTimer.Start();
    }

    public override void Render(DrawingContext context)
    {
        if (Pages <= 0) return;                                              // an empty slot of a partly filled page
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));   // so the whole button takes the pointer
        var accent = AccentTheme.Accent;
        var cx = Bounds.Width / 2;
        var cy = 18.0;   // the middle of the 36 px icon area

        double topY, topAlpha, botY, botAlpha;
        var key = RowKey();
        if (RowAnims.TryGetValue(key, out var anim) && anim.LastPages == Pages)
        {
            var s = anim.Sample(Environment.TickCount64);
            topY = s.TopY; topAlpha = s.TopA;
            botY = s.BotY; botAlpha = s.BotA;
            if (s.Active && !_animTimer.IsEnabled) _animTimer.Start();
        }
        else
        {
            var rest = RestPose(Page, Pages);
            topY = rest.TopY; topAlpha = rest.TopA;
            botY = rest.BotY; botAlpha = rest.BotA;
        }

        using (context.PushTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateScale(_pressScale, _pressScale) * Matrix.CreateTranslation(cx, cy)))
        using (context.PushClip(new Rect(0, 0, Bounds.Width, 36)))
        {
            Chevron(context, cx, cy + topY, up: true, accent, topAlpha);
            Chevron(context, cx, cy + botY, up: false, accent, botAlpha);
        }

        var label = new FormattedText($"{Page + 1}/{Pages}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 8, new SolidColorBrush(Color.Parse("#DED9EA")));
        context.DrawText(label, new Point((Bounds.Width - label.Width) / 2, 38));
    }

    private static void Chevron(DrawingContext context, double cx, double cy, bool up, Color accent, double alpha)
    {
        if (alpha <= 0) return;
        var sign = up ? 1 : -1;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(cx - 8, cy + 3.5 * sign), false);
            g.LineTo(new Point(cx, cy - 3.5 * sign));
            g.LineTo(new Point(cx + 8, cy + 3.5 * sign));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(new SolidColorBrush(accent, alpha), 2.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
    }
}

/// <summary>XIME's radial layer picker: a ring, a round anchor in the middle (release on it to cancel) and one round button per layer on a quarter
/// arc above it. Keep the finger down and drag; the nearest layer grows to 1.3x; releasing on it goes there. Drawing and selection only: the
/// button that opened it feeds it the pointer.</summary>
internal sealed class ElevatorPicker : Control
{
    public const double Extent = 280, RingSize = 220, AnchorSize = 84, ItemSize = 50, ArcRadius = 110;
    private static readonly Typeface Face = new("Open Sans");
    private readonly DispatcherTimer _animation = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private double[] _scale = [];
    private double _anchorScale = 1;
    private int _layers, _current, _selected;
    private bool _anchorSelected;

    public ElevatorPicker()
    {
        Width = Extent;
        Height = Extent;
        IsHitTestVisible = false;
        _animation.Tick += (_, _) => Animate();
    }

    /// <summary>The layer to go to when the finger is lifted now (the current one if the anchor is selected).</summary>
    public int Result => _anchorSelected ? _current : _selected;
    public bool AnchorSelected => _anchorSelected;

    public void Open(int layers, int current)
    {
        _layers = Math.Max(1, layers);
        _current = _selected = Math.Clamp(current, 0, _layers - 1);
        _anchorSelected = false;
        _anchorScale = 1;
        _scale = new double[_layers];
        for (var i = 0; i < _layers; i++) _scale[i] = i == _selected ? 1.3 : 1.0;
        _animation.Start();
        InvalidateVisual();
    }

    public void Close() => _animation.Stop();

    private Point LayerCentre(int index)
    {
        var step = _layers > 1 ? 90.0 / (_layers - 1) : 0.0;
        var radians = (index * step + 225.0) * Math.PI / 180.0;   // 225 deg = up left, 270 = straight up, 315 = up right
        return new Point(ArcRadius * Math.Cos(radians), ArcRadius * Math.Sin(radians));
    }

    /// <summary>The pointer, relative to this control's top left corner.</summary>
    public void Pointer(Point position)
    {
        var x = position.X - Extent / 2;
        var y = position.Y - Extent / 2;
        _anchorSelected = x * x + y * y < 50 * 50;
        if (_anchorSelected) return;
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var i = 0; i < _layers; i++)
        {
            var centre = LayerCentre(i);
            var distance = (x - centre.X) * (x - centre.X) + (y - centre.Y) * (y - centre.Y);
            if (distance < bestDistance) { bestDistance = distance; best = i; }
        }
        if (best >= 0 && bestDistance < 80 * 80) _selected = best;
    }

    private void Animate()
    {
        for (var i = 0; i < _scale.Length; i++)
        {
            var target = !_anchorSelected && i == _selected ? 1.3 : 1.0;
            var next = _scale[i] + (target - _scale[i]) * 0.3;
            _scale[i] = next;
        }
        var anchorTarget = _anchorSelected ? 1.3 : 1.0;
        var anchorNext = _anchorScale + (anchorTarget - _anchorScale) * 0.3;
        _anchorScale = anchorNext;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var accent = AccentTheme.Accent;
        var centre = new Point(Extent / 2, Extent / 2);
        context.DrawEllipse(null, new Pen(new SolidColorBrush(Colors.White, 0.16), 1), centre, RingSize / 2, RingSize / 2);
        for (var i = 0; i < _layers; i++)
        {
            var at = LayerCentre(i);
            var middle = new Point(centre.X + at.X, centre.Y + at.Y);
            var selected = !_anchorSelected && i == _selected;
            var radius = ItemSize / 2 * (i < _scale.Length ? _scale[i] : 1);
            var fill = selected ? new SolidColorBrush(accent, 0.95) : new SolidColorBrush(Color.Parse("#F026242E"));
            context.DrawEllipse(fill, new Pen(new SolidColorBrush(accent, selected ? 1.0 : 0.55), selected ? 2 : 1.2), middle, radius, radius);
            var text = new FormattedText((i + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 16,
                selected ? new SolidColorBrush(Color.Parse("#19181F")) : Brushes.White);
            context.DrawText(text, new Point(middle.X - text.Width / 2, middle.Y - text.Height / 2));
        }
        var anchorRadius = AnchorSize / 2 * _anchorScale;
        context.DrawEllipse(new SolidColorBrush(accent, _anchorSelected ? 0.95 : 0.80), new Pen(new SolidColorBrush(Colors.White, 0.5), 1.2), centre, anchorRadius, anchorRadius);
        var cross = new Pen(new SolidColorBrush(Color.Parse("#19181F")), 3.0, lineCap: PenLineCap.Round);
        context.DrawLine(cross, new Point(centre.X - 9, centre.Y - 9), new Point(centre.X + 9, centre.Y + 9));
        context.DrawLine(cross, new Point(centre.X + 9, centre.Y - 9), new Point(centre.X - 9, centre.Y + 9));
    }
}
