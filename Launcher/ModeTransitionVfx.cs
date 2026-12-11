using System.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace VoltDsk;

/// <summary>
/// Cinematic fullscreen Mode-System transition overlay:
///   1) Realistic GPU-accelerated Skia electric lightning strike shooting from the clicked
///      Mode-System icon on the Sidebar into the center of the screen (64-segment fractal
///      stepped leader, recursive tapering forks/twigs, blinding return-stroke flash,
///      persistent ionized channel with restrike flicker, and additive Gaussian plasma bloom).
///   2) Growing Blackhole transition from screen center:
///      - While the lightning bolt races to center (0.00s..0.15s), the compositor snapshots the outgoing mode desktop.
///      - On impact at center, the outgoing desktop texture is locked on the outside of the blackhole
///        and the live desktop switches immediately to the Next Mode (pre-cached wallpaper, zero UI stall).
///      - As the blackhole expands from screen center across the entire screen, the outgoing mode
///        is gravitationally lensed and swirled into the blackhole's outer event horizon while the NEXT mode
///        transitions and expands INSIDE the growing blackhole until it fills 100% of the screen.
/// </summary>
public sealed class ModeTransitionOverlay : Control
{
    // ---- Fractal lightning simulation constants -----------------------------------------------
    // 128-segment high-resolution Movie VFX lightning (organic sweeping arc + fine-grain crackle).
    private const int BoltSegments = 128;
    private const float BoltStep = 1.0f / 45.0f;

    private struct Rng
    {
        public uint S;
        public Rng(uint seed) => S = seed != 0 ? seed : 0x9E3779B9u;

        public uint Next()
        {
            S ^= S << 13;
            S ^= S >> 17;
            S ^= S << 5;
            return S;
        }

        public float Unit() => (Next() >> 8) * (1.0f / 16777216.0f);
        public float Range(float lo, float hi) => lo + (hi - lo) * Unit();
    }

    private enum BoltPhase { Leader, ReturnStroke, Sustain, Decay }

    private sealed class BoltStrand
    {
        public readonly List<SKPoint> BasePoints = new(BoltSegments + 1);
        public readonly List<SKPoint> Points = new(BoltSegments + 1);
        public readonly List<float> Along = new(BoltSegments + 1);
        public float Dim = 1.0f;
        public float WidthScale = 1.0f;
        public int Depth; // 0 = main channel, 1 = primary fork / arc, 2 = secondary twig
    }

    private sealed class ElectricBolt
    {
        public bool Live;
        public BoltPhase Phase = BoltPhase.Leader;
        public float PhaseTime;
        public float PhaseLen;
        public float StepAccum;
        public float StepLen = BoltStep;
        public SKPoint Start;
        public SKPoint End;
        public float Peak = 1.0f;
        public float Intensity;
        public float HeadT;
        public float Evolution;
        public int RestrikeCount;
        public readonly List<BoltStrand> Strands = new(16);
    }

    private struct Spark
    {
        public float X, Y, Vx, Vy, Life, MaxLife, Size;
        public bool IsCore;
        public bool IsEmber; // Warm incandescent contact-point ember (Movie VFX impact sparks)
    }

    // ---- Transition timeline (seconds) --------------------------------------------------------
    private const double CaptureHoldEnd = 0.032;  // 2 VSync frames to snapshot clean outgoing desktop (no bolt yet)
    private const double LeaderDuration = 0.045;  // Blink-of-an-eye lightning strike (~3 frames at 60Hz)
    private const double SwapAt = CaptureHoldEnd + LeaderDuration; // Bolt hits center -> return stroke + swap to Next Mode
    private const double InnerOpenStart = SwapAt + 0.016; // Immediately fade out black disk as Next Mode fades in
    private const double LightningEndAt = 1.00;   // Lightning strike must be 100% gone by 1.0s
    private const double TotalDuration = 1.36;    // Growing blackhole passes all 4 corners of the screen
    private const double SlicerDuration = 64.0 / 60.0; // Matches the frame timeline in Compositor/src/slicer.frag
    private const double SlicerSwapAt = 0.45;     // Pieces hang almost still here, so a swap hitch does not show
    private const double PixelScanDuration = 1.15; // Matches Compositor/src/pixel_scan.frag
    private const double PixelScanSwapAt = 0.02;   // The new mode must be live before the scan uncovers it

    private readonly Stopwatch _clock = new();
    private double _lastSeconds;
    private double _elapsed;
    private bool _running;
    private bool _workspaceLightningMode;
    private bool _swapped;
    private bool _isPrimaryController;
    private bool _playLightning;
    private bool _compositorBlackholeCapable;
    private int _style;      // 0 Black Hole, 1 Slicer, 2 Pixel Scan (the ninth IPC field)
    private bool _overlayTick;
    private DesktopModeDefinition _target = ModeSystemManager.Modes[0];
    private Color _wsOuter = Color.FromRgb(0xFF, 0xC8, 0x2E);
    private Color _wsInner = Color.FromRgb(0xFF, 0xE9, 0x8A);
    private Color _wsCore = Color.FromRgb(0xFF, 0xFD, 0xF0);
    private SKPoint _origin;
    private Action? _onSwap;
    private Action? _onComplete;

    private Rng _rng = new(0x5EED1CE7u);
    private readonly ElectricBolt _primaryBolt = new();
    private readonly ElectricBolt _echoBolt = new();
    private readonly List<ElectricBolt> _workspaceBolts = new(16);
    private readonly List<SKPoint> _workspaceTargets = new(32);
    private readonly List<Spark> _sparks = new(128);
    private const double WorkspaceLightningDuration = 1.25;   // the strike, then current running around each window
    private double _wsDuration = WorkspaceLightningDuration;
    private bool _wsWaveSync;
    private bool _wsWaveOutward = true;
    private const double CurrentRefresh = 0.035;
    private readonly List<SKRect> _workspaceFrames = new(8);
    private readonly SKPath _currentPath = new();
    private readonly SKPath _currentArcPath = new();
    private double _currentAge;
    private readonly float[] _offsetScratch = new float[BoltSegments + 1];
    private double _impactFlash;
    private double _originFlash;
    private double _screenFlash;
    private bool _impactBurstSpawned;

    // Cached IPC paths so OnFrame never allocates path strings or hammers disk redundantly.
    private string? _modeTransitionPath;
    private string? _modeTransitionTmpPath;
    private float _lastWrittenPhase = float.NaN;

    // Reusable Skia drawing resources (zero per-frame native allocations).
    // 6-octave Movie VFX Realistic Lightning Deep Glow pyramid:
    // 92px volumetric spill -> 44px wide halo -> 20px mid bloom -> 7.5px vibrant electric rim -> 2.4px halation -> razor white core.
    private readonly SKPath _mainPath = new();
    private readonly SKPath _forkPath = new();
    private readonly SKPath _twigPath = new();
    private readonly SKPaint _deepScatterPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 92.0f),
    };
    private readonly SKPaint _hazePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 44.0f),
    };
    private readonly SKPaint _bloomPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 20.0f),
    };
    private readonly SKPaint _coronaPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 7.5f),
    };
    private readonly SKPaint _innerBloomPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.4f),
    };
    private readonly SKPaint _corePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
    };
    private readonly SKPaint _sparkOuterGlowPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 9.0f),
    };
    private readonly SKPaint _sparkGlowPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.2f),
    };
    private readonly SKPaint _sparkCorePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
    };
    private readonly SKPaint _flarePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 12.0f),
    };
    private readonly SKPaint _flareTightPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f),
    };
    private readonly SKPaint _glowFillPaint = new()
    {
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
        BlendMode = SKBlendMode.Plus,
    };
    private readonly SKPaint _pulsePaint = new()
    {
        Style = SKPaintStyle.Fill,
        IsAntialias = false,
    };

    // Blackhole shader parameters:
    // _bhPhase < 0: capture outgoing scene
    // _bhPhase >= 0: inner Next-Mode portal ratio (0.0 .. 1.0) inside _bhRadiusNorm
    private float _bhPhase;
    private float _bhRadiusNorm;
    private float _bhRingAlpha;
    private float _bhTwist;

    public bool IsTransitionRunning => _running && !_workspaceLightningMode;

    /// <summary>When &gt;= 0, scopes the compositor GPU blackhole shader (`mode-transition-{index}`) strictly to this display.</summary>
    public int TargetDisplayIndex { get; set; } = -1;

    public ModeTransitionOverlay()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        CacheIpcPaths();
    }

    private void CacheIpcPaths()
    {
        var dir = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (!string.IsNullOrWhiteSpace(dir))
        {
            var file = TargetDisplayIndex >= 0 ? $"mode-transition-{TargetDisplayIndex}" : "mode-transition";
            _modeTransitionPath = Path.Combine(dir, file);
            _modeTransitionTmpPath = _modeTransitionPath + ".tmp";
        }
    }

    public void StartWorkspaceLightning(Point iconOrigin, IReadOnlyList<Rect> targets, Color accentColor,
        double? durationOverride = null, bool syncWithWave = false, bool waveOutward = true, Point? strikeTargetOverride = null)
    {
        if (IsTransitionRunning || (targets.Count == 0 && strikeTargetOverride is null)) return;

        _workspaceLightningMode = true;
        _wsDuration = durationOverride ?? WorkspaceLightningDuration;
        _wsWaveSync = syncWithWave;
        _wsWaveOutward = waveOutward;
        _isPrimaryController = false;
        _playLightning = true;
        _origin = new SKPoint((float)iconOrigin.X, (float)iconOrigin.Y);
        _onSwap = null;
        _onComplete = null;
        _swapped = true;
        _elapsed = 0;
        _lastSeconds = 0;
        _impactFlash = 0;
        _originFlash = 1.0;
        _screenFlash = 0;
        _impactBurstSpawned = false;
        _sparks.Clear();
        _workspaceBolts.Clear();
        _workspaceTargets.Clear();
        _primaryBolt.Live = false;
        _echoBolt.Live = false;

        _wsOuter = accentColor;
        _wsInner = Color.FromRgb(
            (byte)Math.Min(255, accentColor.R + 70),
            (byte)Math.Min(255, accentColor.G + 70),
            (byte)Math.Min(255, accentColor.B + 70));
        _wsCore = Color.FromRgb(
            (byte)Math.Min(255, accentColor.R + 175),
            (byte)Math.Min(255, accentColor.G + 175),
            (byte)Math.Min(255, accentColor.B + 175));

        var seed = (uint)(Environment.TickCount64 ^ (targets.Count * 0x45D9F3Bu) ^ 0x5EED1CE7u);
        _rng = new Rng(seed == 0 ? 0x5EED1CE7u : seed);

        _workspaceFrames.Clear();
        _currentPath.Rewind();
        _currentArcPath.Rewind();
        _currentAge = CurrentRefresh;
        SKPoint? closestCorner = null;
        var bestDistSq = float.MaxValue;
        foreach (var r in targets.Take(8))
        {
            var frame = new SKRect((float)r.X, (float)r.Y, (float)r.Right, (float)r.Bottom);
            _workspaceFrames.Add(frame);
            foreach (var corner in new[] { new SKPoint(frame.Left, frame.Top), new SKPoint(frame.Right, frame.Top),
                                           new SKPoint(frame.Right, frame.Bottom), new SKPoint(frame.Left, frame.Bottom) })
            {
                var dx = corner.X - _origin.X;
                var dy = corner.Y - _origin.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    closestCorner = corner;
                }
            }
        }
        // Single strike from the icon to the explicit target override (e.g. right edge for Zenith) or closest window corner.
        var strikeTarget = strikeTargetOverride is { } explicitPt
            ? new SKPoint((float)explicitPt.X, (float)explicitPt.Y)
            : closestCorner;
        if (strikeTarget is { } strikePoint)
        {
            _workspaceTargets.Add(strikePoint);
            var bolt = new ElectricBolt();
            StartBolt(bolt, _origin, strikePoint, leaderLen: (float)LeaderDuration, peak: _wsWaveSync ? 1.15f : 0.92f);
            _workspaceBolts.Add(bolt);
        }
        SpawnSparks(_origin, _wsWaveSync ? 10 : 8, speedScale: _wsWaveSync ? 280f : 220f, outward: true);

        _running = true;
        IsVisible = true;
        IsHitTestVisible = false;
        _clock.Restart();
        InvalidateVisual();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    public void Start(
        DesktopModeDefinition target,
        Point? iconOrigin,
        bool isPrimaryController,
        Action? onSwap,
        Action? onComplete,
        Size? fallbackViewport = null)
    {
        _workspaceLightningMode = false;
        _workspaceBolts.Clear();
        _workspaceTargets.Clear();
        _target = target;
        _isPrimaryController = isPrimaryController;
        _playLightning = iconOrigin.HasValue;
        var topBounds = TopLevel.GetTopLevel(this)?.Bounds ?? default;
        var viewW = Bounds.Width > 1 ? Bounds.Width
            : topBounds.Width > 1 ? topBounds.Width
            : (fallbackViewport is { Width: > 1 } fbW ? fbW.Width : 1920.0);
        var viewH = Bounds.Height > 1 ? Bounds.Height
            : topBounds.Height > 1 ? topBounds.Height
            : (fallbackViewport is { Height: > 1 } fbH ? fbH.Height : 1080.0);
        _origin = iconOrigin.HasValue
            ? new SKPoint((float)iconOrigin.Value.X, (float)iconOrigin.Value.Y)
            : new SKPoint(30f, (float)(viewH * 0.5));
        _onSwap = onSwap;
        _onComplete = onComplete;
        _swapped = false;
        _elapsed = 0;
        _lastSeconds = 0;
        _impactFlash = 0;
        _originFlash = _playLightning ? 1.0 : 0.0;
        _screenFlash = 0;
        _impactBurstSpawned = false;
        _bhPhase = -1f;
        _bhRadiusNorm = 0.002f;
        _bhRingAlpha = 0f;
        _bhTwist = 0f;
        _lastWrittenPhase = float.NaN;
        _sparks.Clear();
        if (_modeTransitionPath is null) CacheIpcPaths();
        _compositorBlackholeCapable = DetectCompositorBlackholeCapability();
        _style = SelectedStyle();
        if (_style != 0) _playLightning = false;
        if (_style == 1 && isPrimaryController) PlaySlicerSound();

        var seed = (uint)(Environment.TickCount64 ^ (target.Index * 0x45D9F3Bu) ^ 0x5EED1CE7u);
        _rng = new Rng(seed == 0 ? 0x5EED1CE7u : seed);

        var center = new SKPoint((float)(viewW * 0.5), (float)(viewH * 0.5));
        if (_playLightning)
        {
            StartBolt(_primaryBolt, _origin, center, leaderLen: (float)LeaderDuration, peak: 1.0f);
            StartBolt(_echoBolt, _origin, center, leaderLen: (float)(LeaderDuration * 1.12), peak: 0.58f);
            SpawnSparks(_origin, 18, speedScale: 260f, outward: true);
        }
        else
        {
            _primaryBolt.Live = false;
            _echoBolt.Live = false;
        }

        _running = true;
        IsVisible = true;
        IsHitTestVisible = true;
        _clock.Restart();

        // Immediately publish initial capture frame (-1.0 phase) so compositor snapshots the outgoing mode desktop
        if (_isPrimaryController)
            WriteCompositorBlackhole(-1.0f, 0.002f, 0.0f, _target.Color, 0.0f, 0.0f);

        InvalidateVisual();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    public void Cancel()
    {
        if (!_running) return;
        _running = false;
        if (_isPrimaryController && !_workspaceLightningMode) ClearCompositorBlackhole();
        _workspaceLightningMode = false;
        _workspaceBolts.Clear();
        _workspaceTargets.Clear();
        IsVisible = false;
        IsHitTestVisible = false;
        _sparks.Clear();
        InvalidateVisual();
    }

    private void OnFrame(TimeSpan timestamp)
    {
        if (!_running) return;

        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _lastSeconds, 0.0, 0.05);
        _lastSeconds = now;
        _elapsed = now;

        if (_workspaceLightningMode)
        {
            if (_elapsed >= _wsDuration)
            {
                _running = false;
                _workspaceLightningMode = false;
                _workspaceBolts.Clear();
                _workspaceTargets.Clear();
                _sparks.Clear();
                IsVisible = false;
                IsHitTestVisible = false;
                InvalidateVisual();
                return;
            }
            for (var i = 0; i < _workspaceBolts.Count; i++)
            {
                var b = _workspaceBolts[i];
                AdvanceBolt(b, (float)dt);
                if (b.Live && b.Phase == BoltPhase.Leader && _sparks.Count < 80 && _rng.Unit() < 0.45f)
                {
                    var tip = SampleMainPoint(b, b.HeadT);
                    SpawnSparks(tip, 1, speedScale: 160f, outward: true);
                }
            }
            _originFlash *= Math.Exp(-dt * 6.5);
            if (_elapsed >= LeaderDuration - 0.008 && !_impactBurstSpawned)
            {
                _impactBurstSpawned = true;
                _impactFlash = 1.0;
                _screenFlash = 0.7;
                var perTarget = Math.Max(8, 36 / Math.Max(1, _workspaceTargets.Count));
                for (var i = 0; i < _workspaceTargets.Count; i++)
                    SpawnSparks(_workspaceTargets[i], perTarget, speedScale: 460f, outward: true);
            }
            _impactFlash *= Math.Exp(-dt * 7.5);
            _screenFlash *= Math.Exp(-dt * 13.5);
            _currentAge += dt;
            if ((_impactBurstSpawned || _wsWaveSync) && _currentAge >= CurrentRefresh)
            {
                _currentAge = 0;
                BuildWindowCurrent();
                var at = _workspaceTargets[(int)(_rng.Next() % (uint)_workspaceTargets.Count)];
                if (_sparks.Count < 80) SpawnSparks(at, 2, speedScale: 150f, outward: true);
            }
            AdvanceSparks((float)dt);
            InvalidateVisual();
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
            return;
        }

        var width = Math.Max(1.0, Bounds.Width);
        var height = Math.Max(1.0, Bounds.Height);
        var center = new SKPoint((float)(width * 0.5), (float)(height * 0.5));

        if (_primaryBolt.Live) _primaryBolt.End = center;
        if (_echoBolt.Live) _echoBolt.End = center;

        if (_style != 0)
        {
            OnOverlayFrame();
            return;
        }

        // 1. Advance fractal lightning bolts (starts right after clean outgoing desktop capture, strictly gone by 1.0s)
        if (_playLightning && _elapsed >= CaptureHoldEnd && _elapsed < LightningEndAt)
        {
            if (_elapsed >= LightningEndAt)
            {
                _primaryBolt.Live = false;
                _primaryBolt.Strands.Clear();
                _echoBolt.Live = false;
                _echoBolt.Strands.Clear();
            }
            else
            {
                AdvanceBolt(_primaryBolt, (float)dt);
                AdvanceBolt(_echoBolt, (float)dt);
            }

            // Shed a few ionized sparks from the advancing stepped leader tip.
            if (_primaryBolt.Live && _primaryBolt.Phase == BoltPhase.Leader && _sparks.Count < 70 && _rng.Unit() < 0.65f)
            {
                var tip = SampleMainPoint(_primaryBolt, _primaryBolt.HeadT);
                SpawnSparks(tip, 2, speedScale: 170f, outward: true);
            }

            _originFlash *= Math.Exp(-dt * 5.8);
            if (_elapsed >= SwapAt - 0.010 && !_impactBurstSpawned)
            {
                _impactBurstSpawned = true;
                _impactFlash = 1.0;
                _screenFlash = 1.0;
                SpawnSparks(center, 42, speedScale: 560f, outward: true);
            }
            _impactFlash *= Math.Exp(-dt * 6.8);
            _screenFlash *= Math.Exp(-dt * 12.5);
        }

        // 2. Advance exponential-decay sparks
        if (_elapsed >= CaptureHoldEnd)
            AdvanceSparks((float)dt);

        // 3. Advance Single Continuous Growing Blackhole (Next Mode transitions INSIDE the growing blackhole!)
        if (_elapsed < CaptureHoldEnd)
        {
            _bhPhase = -1.0f;
            _bhRadiusNorm = 0.0f;
            _bhTwist = 0.0f;
            _bhRingAlpha = 0.0f;
        }
        else if (_elapsed < SwapAt)
        {
            _bhPhase = -0.25f;
            _bhRadiusNorm = 0.0f;
            _bhTwist = 0.0f;
            _bhRingAlpha = 0.0f;
        }
        else if (_elapsed < TotalDuration)
        {
            if (!_swapped)
            {
                _swapped = true;
                if (_isPrimaryController)
                {
                    WriteCompositorBlackhole(0.0f, 0.026f, 0.8f, _target.Color, 1.0f, (float)_elapsed);
                    try { _onSwap?.Invoke(); } catch { }
                }
            }

            var uGrow = Math.Clamp((_elapsed - SwapAt) / (TotalDuration - SwapAt), 0.0, 1.0);
            // One smooth ease (same 0 -> 1.42 range as before): the old two-piece curve changed speed about 4.5x at uGrow = 0.25, which showed as a jump.
            var easedGrow = 1.42 * uGrow * uGrow * (3.0 - 2.0 * uGrow);
            _bhRadiusNorm = (float)(0.024 + easedGrow);
            // Settle: the swirl and the ring ease to exactly 0 over the last 45% (smoothstep), so the effect ends flat instead of snapping from a tilt to the normal screen.
            var settleT = Math.Clamp((uGrow - 0.55) / 0.45, 0.0, 1.0);
            var settle = 1.0 - settleT * settleT * (3.0 - 2.0 * settleT);
            _bhTwist = (float)((1.85 * Math.Sin(Math.Min(1.0, uGrow * 1.15) * Math.PI * 0.85) + 0.45 * (1.0 - uGrow)) * settle);

            if (_elapsed < InnerOpenStart)
            {
                _bhPhase = 0.0f;
            }
            else
            {
                var fadeSpan = 0.22;
                var uInner = Math.Clamp((_elapsed - InnerOpenStart) / fadeSpan, 0.0, 1.0);
                var innerEase = 1.0 - Math.Pow(1.0 - uInner, 2.2);
                _bhPhase = (float)Math.Clamp(innerEase, 0.0, 1.0);
            }

            var fadeOut = settle;
            _bhRingAlpha = (float)Math.Clamp(fadeOut, 0.0, 1.0);

            if (uGrow < 0.82 && _sparks.Count < 80 && _rng.Unit() < 0.50f)
            {
                var halfDiag = Math.Sqrt(width * width + height * height) * 0.5;
                var r = Math.Max(14.0, _bhRadiusNorm * halfDiag * _rng.Range(0.96f, 1.15f));
                var ang = _rng.Unit() * MathF.PI * 2f;
                var sx = (float)(center.X + Math.Cos(ang) * r);
                var sy = (float)(center.Y + Math.Sin(ang) * r);
                var tangent = ang + MathF.PI * 0.58f;
                var spd = _rng.Range(150f, 360f);
                _sparks.Add(new Spark
                {
                    X = sx,
                    Y = sy,
                    Vx = MathF.Cos(tangent) * spd,
                    Vy = MathF.Sin(tangent) * spd,
                    Life = 0f,
                    MaxLife = _rng.Range(0.20f, 0.40f),
                    Size = _rng.Range(1.6f, 3.2f),
                    IsCore = _rng.Unit() < 0.45f,
                });
            }
        }
        else
        {
            _running = false;
            if (_isPrimaryController) ClearCompositorBlackhole();
            IsVisible = false;
            IsHitTestVisible = false;
            _sparks.Clear();
            InvalidateVisual();
            try { _onComplete?.Invoke(); } catch { }
            return;
        }

        // Only write compositor IPC when the blackhole shader is actually active (>= 0) or phase changed.
        if (_isPrimaryController && (_bhPhase >= 0f || _bhPhase != _lastWrittenPhase))
            WriteCompositorBlackhole(_bhPhase, _bhRadiusNorm, _bhTwist, _target.Color, _bhRingAlpha, (float)_elapsed);

        InvalidateVisual();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    /// <summary>Slicer and Pixel Scan are drawn entirely by the compositor; this only drives their clock and swaps the mode.</summary>
    private void OnOverlayFrame()
    {
        var t = _elapsed - CaptureHoldEnd;
        var (duration, swapAt) = _style == 2 ? (PixelScanDuration, PixelScanSwapAt) : (SlicerDuration, SlicerSwapAt);
        if (t >= duration)
        {
            _running = false;
            if (_isPrimaryController) ClearCompositorBlackhole();
            IsVisible = false;
            IsHitTestVisible = false;
            InvalidateVisual();
            try { _onComplete?.Invoke(); } catch { }
            return;
        }

        if (_isPrimaryController)
        {
            WriteCompositorBlackhole(t < 0 ? -1f : 0f, 0f, 0f, _target.Color, 0f, (float)Math.Max(0, t));
            if (!_swapped && t >= swapAt)
            {
                _swapped = true;
                try { _onSwap?.Invoke(); } catch { }
            }
        }

        _overlayTick = !_overlayTick;
        InvalidateVisual();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    // ---- Realistic fractal lightning simulation -----------------------------------------------

    private void StartBolt(ElectricBolt b, SKPoint start, SKPoint end, float leaderLen, float peak)
    {
        b.Live = true;
        b.Start = start;
        b.End = end;
        b.Phase = BoltPhase.Leader;
        b.PhaseTime = 0f;
        b.PhaseLen = leaderLen;
        b.StepAccum = 0f;
        b.StepLen = BoltStep;
        b.Peak = peak;
        b.Intensity = peak * 0.92f;
        b.HeadT = 0.18f;
        b.Evolution = _rng.Range(0f, MathF.PI * 2f);
        b.RestrikeCount = 0;
        BuildChannel(b, withBranches: true);
    }

    private void Displace(float[] offsets, int lo, int hi, float amp)
    {
        if (hi - lo < 2) return;
        var mid = (lo + hi) >> 1;
        offsets[mid] = (offsets[lo] + offsets[hi]) * 0.5f + _rng.Range(-amp, amp);
        Displace(offsets, lo, mid, amp * 0.56f);
        Displace(offsets, mid, hi, amp * 0.56f);
    }

    private BoltStrand MakeMainChannel(ElectricBolt b)
    {
        var dx = b.End.X - b.Start.X;
        var dy = b.End.Y - b.Start.Y;
        var dist = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
        var nx = -dy / dist;
        var ny = dx / dist;

        // Organic Movie VFX macro trajectory: sweeping S-curve / natural arc bow + dense fine-grain fractal crackle.
        var bowSign = _rng.Unit() < 0.5f ? -1.0f : 1.0f;
        var bowAmp = Math.Clamp(dist * _rng.Range(0.11f, 0.21f), 28f, 175f) * bowSign;
        var sAmp = Math.Clamp(dist * _rng.Range(-0.08f, 0.08f), -75f, 75f);
        var band = Math.Clamp(dist * 0.11f, 22f, 96f);

        _offsetScratch[0] = 0f;
        _offsetScratch[BoltSegments] = 0f;
        Displace(_offsetScratch, 0, BoltSegments, band * 0.44f);

        // Dense, crisp high-frequency micro-crackle kinks (characteristic of After Effects / movie VFX plasma arcs).
        var kinkScale = Math.Clamp(dist / 360f, 0.85f, 2.75f);
        var sign = 1.0f;
        for (var i = 1; i < BoltSegments; i++)
        {
            if (_rng.Unit() < 0.70f) sign = -sign;
            var mag = _rng.Unit() < 0.12f
                ? _rng.Range(2.2f, 3.8f) * kinkScale
                : _rng.Range(0.25f, 1.25f) * kinkScale;
            _offsetScratch[i] += sign * mag;
        }

        var strand = new BoltStrand { Depth = 0, Dim = 1.0f, WidthScale = 1.0f };
        for (var i = 0; i <= BoltSegments; i++)
        {
            var t = i / (float)BoltSegments;
            var endpointLock = MathF.Sin(MathF.Min(1f, t * 6f) * MathF.PI * 0.5f)
                             * MathF.Sin(MathF.Min(1f, (1f - t) * 6f) * MathF.PI * 0.5f);
            var macroCurve = bowAmp * MathF.Sin(t * MathF.PI) + sAmp * MathF.Sin(t * MathF.PI * 2f);
            var off = (macroCurve + _offsetScratch[i]) * endpointLock;
            var pt = new SKPoint(b.Start.X + dx * t + nx * off, b.Start.Y + dy * t + ny * off);
            strand.BasePoints.Add(pt);
            strand.Points.Add(pt);
            strand.Along.Add(t);
        }
        return strand;
    }

    private void BuildChannel(ElectricBolt b, bool withBranches)
    {
        b.Strands.Clear();
        var main = MakeMainChannel(b);
        b.Strands.Add(main);

        if (!withBranches) return;

        var dx = b.End.X - b.Start.X;
        var dy = b.End.Y - b.Start.Y;
        var dist = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
        var ux = dx / dist;
        var uy = dy / dist;
        var nx = -uy;
        var ny = ux;
        var segStep = dist / BoltSegments;

        // 1. Tightly-wrapped secondary ionized plasma filaments hugging the main arc (skipped for Zenith to keep large thunderbolts lag-free).
        var filamentCount = _wsWaveSync ? 0 : (_rng.Unit() < 0.55f ? 2 : 1);
        for (var f = 0; f < filamentCount; f++)
        {
            var len = 22 + (int)(_rng.Unit() * 44.0f);
            var a = 8 + (int)(_rng.Unit() * Math.Max(1, BoltSegments - len - 12));
            var side = (f & 1) == 0 ? (_rng.Unit() < 0.5f ? -1.0f : 1.0f) : -1.0f;
            var gap = _rng.Range(5f, 15f);
            var arc = new BoltStrand { Depth = 1, Dim = _rng.Range(0.42f, 0.70f), WidthScale = 0.42f };
            for (var i = 0; i <= len; i++)
            {
                var u = i / (float)len;
                var bow = MathF.Sin(u * MathF.PI);
                var jitter = _rng.Range(-4.2f, 4.2f) * bow;
                var basePt = main.BasePoints[a + i];
                var off = side * gap * bow + jitter;
                var pt = new SKPoint(basePt.X + nx * off, basePt.Y + ny * off);
                arc.BasePoints.Add(pt);
                arc.Points.Add(pt);
                arc.Along.Add(main.Along[a + i]);
            }
            b.Strands.Add(arc);
        }

        // 2. Delicate, wispy hair-like corona tendrils curling closely off bends (kept minimal on Zenith to prevent frame drops).
        var tendrilCount = _wsWaveSync ? 2 : (3 + (int)(_rng.Unit() * 3.0f));
        for (var k = 0; k < tendrilCount; k++)
        {
            var a = 10 + (int)(_rng.Unit() * (BoltSegments - 24));
            var len = 8 + (int)(_rng.Unit() * 11.0f);
            var side = (k & 1) == 0 ? 1.0f : -1.0f;
            if (_rng.Unit() < 0.25f) side = -side;

            // Follow local tangent of the curved main channel + shallow acute divergence (~14°..34°).
            var pPrev = main.BasePoints[Math.Max(0, a - 2)];
            var pNext = main.BasePoints[Math.Min(BoltSegments, a + 2)];
            var ldx = pNext.X - pPrev.X;
            var ldy = pNext.Y - pPrev.Y;
            var localAngle = MathF.Sqrt(ldx * ldx + ldy * ldy) > 0.5f ? MathF.Atan2(ldy, ldx) : MathF.Atan2(uy, ux);
            var baseAngle = localAngle + side * _rng.Range(0.24f, 0.60f);
            var fx = MathF.Cos(baseAngle);
            var fy = MathF.Sin(baseAngle);
            var fnx = -fy;
            var fny = fx;
            var step = segStep * _rng.Range(1.15f, 1.75f);

            var fork = new BoltStrand { Depth = 2, Dim = _rng.Range(0.36f, 0.64f), WidthScale = 0.30f };
            var pt = main.BasePoints[a];
            var t = main.Along[a];
            fork.BasePoints.Add(pt);
            fork.Points.Add(pt);
            fork.Along.Add(t);

            for (var i = 1; i <= len; i++)
            {
                var kink = _rng.Range(-6.5f, 6.5f);
                var decayStep = step * (1.0f - i / (float)(len + 4) * 0.36f);
                pt = new SKPoint(pt.X + fx * decayStep + fnx * kink, pt.Y + fy * decayStep + fny * kink);
                t = MathF.Min(1.0f, t + (decayStep / dist) * 0.85f);
                fork.BasePoints.Add(pt);
                fork.Points.Add(pt);
                fork.Along.Add(t);

                // Occasional hair-thin sub-wisp off longer tendrils.
                if (i == len / 2 && len >= 12 && _rng.Unit() < 0.45f)
                {
                    var subSide = _rng.Unit() < 0.5f ? -1.0f : 1.0f;
                    var subAngle = baseAngle + subSide * _rng.Range(0.25f, 0.55f);
                    var sfx = MathF.Cos(subAngle);
                    var sfy = MathF.Sin(subAngle);
                    var sfnx = -sfy;
                    var sfny = sfx;
                    var twigLen = 4 + (int)(_rng.Unit() * 5.0f);
                    var twig = new BoltStrand { Depth = 2, Dim = fork.Dim * _rng.Range(0.45f, 0.70f), WidthScale = 0.22f };
                    var tpt = pt;
                    var tt = t;
                    twig.BasePoints.Add(tpt);
                    twig.Points.Add(tpt);
                    twig.Along.Add(tt);
                    for (var j = 1; j <= twigLen; j++)
                    {
                        var tkink = _rng.Range(-4.5f, 4.5f);
                        var tstep = step * 0.72f;
                        tpt = new SKPoint(tpt.X + sfx * tstep + sfnx * tkink, tpt.Y + sfy * tstep + sfny * tkink);
                        tt = MathF.Min(1.0f, tt + (tstep / dist) * 0.7f);
                        twig.BasePoints.Add(tpt);
                        twig.Points.Add(tpt);
                        twig.Along.Add(tt);
                    }
                    b.Strands.Add(twig);
                }
            }
            b.Strands.Add(fork);
        }
    }

    /// <summary>Applies flowing plasma turbulence evolution + micro-crackle along the ionized channel.</summary>
    private void JitterChannel(ElectricBolt b, float amplitude)
    {
        b.Evolution += 0.65f;
        var dx = b.End.X - b.Start.X;
        var dy = b.End.Y - b.Start.Y;
        var dist = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
        var nx = -dy / dist;
        var ny = dx / dist;

        for (var sIdx = 0; sIdx < b.Strands.Count; sIdx++)
        {
            var st = b.Strands[sIdx];
            var count = st.BasePoints.Count;
            for (var i = 0; i < count; i++)
            {
                if (sIdx == 0 && (i == 0 || i == count - 1))
                {
                    st.Points[i] = st.BasePoints[i];
                    continue;
                }
                if (sIdx > 0 && i == 0)
                {
                    st.Points[i] = st.BasePoints[i];
                    continue;
                }
                var bp = st.BasePoints[i];
                var along = st.Along[i];
                var env = MathF.Sin(MathF.Min(1f, along * 6f) * MathF.PI * 0.5f)
                        * MathF.Sin(MathF.Min(1f, (1f - along) * 6f) * MathF.PI * 0.5f);
                var wave = (MathF.Sin(along * 15f + b.Evolution) * 1.45f
                          + MathF.Sin(along * 31f - b.Evolution * 1.65f) * 0.75f) * amplitude * env;
                st.Points[i] = new SKPoint(
                    bp.X + nx * wave + _rng.Range(-amplitude, amplitude),
                    bp.Y + ny * wave + _rng.Range(-amplitude, amplitude));
            }
        }
    }

    private static SKPoint SampleMainPoint(ElectricBolt b, float headT)
    {
        if (b.Strands.Count == 0 || b.Strands[0].Points.Count == 0) return b.End;
        var pts = b.Strands[0].Points;
        var idx = Math.Clamp((int)(headT * (pts.Count - 1)), 0, pts.Count - 1);
        return pts[idx];
    }

    private void StepBolt(ElectricBolt b)
    {
        var u = b.PhaseLen > 0f ? Math.Clamp(b.PhaseTime / b.PhaseLen, 0f, 1f) : 1.0f;
        switch (b.Phase)
        {
            case BoltPhase.Leader:
                // Blink-of-an-eye snapping stepped-leader propagation.
                b.HeadT = Math.Clamp(0.18f + 0.82f * MathF.Pow(u, 0.55f), 0f, 1f);
                b.Intensity = b.Peak * (0.85f + 0.25f * _rng.Unit());
                JitterChannel(b, 2.2f);
                break;

            case BoltPhase.ReturnStroke:
                // Blinding full-channel return stroke right on impact.
                b.HeadT = 1.0f;
                b.Intensity = b.Peak * 1.45f;
                JitterChannel(b, 1.4f);
                break;

            case BoltPhase.Sustain:
                // Realistic restrike flicker along the SAME ionized channel (dip -> sharp surge).
                b.HeadT = 1.0f;
                b.RestrikeCount++;
                var restrike = (b.RestrikeCount % 3) == 1;
                b.Intensity = restrike
                    ? b.Peak * _rng.Range(0.95f, 1.25f)
                    : b.Peak * _rng.Range(0.28f, 0.58f);
                JitterChannel(b, restrike ? 3.2f : 1.8f);
                break;

            case BoltPhase.Decay:
                // Smooth 0.5s ionized plasma fade-out.
                b.HeadT = 1.0f;
                b.Intensity = b.Peak * MathF.Pow(1.0f - u, 1.5f);
                JitterChannel(b, 1.0f * (1.0f - u));
                break;
        }
    }

    private void AdvanceBolt(ElectricBolt b, float dt)
    {
        if (!b.Live) return;

        b.PhaseTime += dt;
        if (b.PhaseTime >= b.PhaseLen)
        {
            b.PhaseTime = 0f;
            if (b.Phase == BoltPhase.Leader)
            {
                b.Phase = BoltPhase.ReturnStroke;
                b.PhaseLen = 0.042f;
                b.HeadT = 1.0f;
                b.Intensity = b.Peak * 1.45f;
                b.StepAccum = 0f;
                return;
            }
            else if (b.Phase == BoltPhase.ReturnStroke)
            {
                // 0.042s return stroke + 0.708s sustain = 0.75s delay before fade-out starts.
                b.Phase = BoltPhase.Sustain;
                b.PhaseLen = 0.20f;   // short sustain: the bolt must be gone well before the 1.38 s transition ends
                b.StepAccum = b.StepLen;
            }
            else if (b.Phase == BoltPhase.Sustain)
            {
                // 0.50s smooth fade-out.
                b.Phase = BoltPhase.Decay;
                b.PhaseLen = 0.28f;
            }
            else
            {
                b.Live = false;
                b.Strands.Clear();
                return;
            }
        }

        if (b.Phase == BoltPhase.Leader)
        {
            // Smooth per-frame leader head advance so the strike snaps across in a blink of an eye.
            var u = b.PhaseLen > 0f ? Math.Clamp(b.PhaseTime / b.PhaseLen, 0f, 1f) : 1f;
            b.HeadT = Math.Clamp(0.18f + 0.82f * MathF.Pow(u, 0.55f), 0f, 1f);
        }
        else if (b.Phase == BoltPhase.Decay)
        {
            // Smooth per-frame opacity fade during the 0.5s fade-out.
            var u = b.PhaseLen > 0f ? Math.Clamp(b.PhaseTime / b.PhaseLen, 0f, 1f) : 1f;
            b.Intensity = b.Peak * MathF.Pow(1.0f - u, 1.5f);
        }

        b.StepAccum += dt;
        if (b.StepAccum >= b.StepLen)
        {
            b.StepAccum = 0f;
            StepBolt(b);
        }
    }

    /// <summary>A fresh jagged current around every struck window/screen edge: multi-octave wandering plasma filament,
    /// secondary braided arcs, and multi-segment forked distortion branches (leaping inward from screen edges for Zenith).</summary>
    private void BuildWindowCurrent()
    {
        _currentPath.Rewind();
        _currentArcPath.Rewind();
        var branchSign = _wsWaveSync ? -1f : 1f; // Zenith's perimeter sits on the screen edge: leap inward so branches stay visible
        foreach (var f in _workspaceFrames)
        {
            var corners = new[] { new SKPoint(f.Left, f.Top), new SKPoint(f.Right, f.Top), new SKPoint(f.Right, f.Bottom), new SKPoint(f.Left, f.Bottom) };
            for (var side = 0; side < 4; side++)
            {
                SKPoint a = corners[side], b = corners[(side + 1) % 4];
                float dx = b.X - a.X, dy = b.Y - a.Y, length = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
                float ux = dx / length, uy = dy / length;
                float outX = dy / length, outY = -dx / length;   // points away from the rectangle (clockwise)
                float brX = outX * branchSign, brY = outY * branchSign;
                var steps = Math.Max(4, (int)(length / 13f));
                var phase1 = _rng.Range(0f, MathF.PI * 2f);
                var phase2 = _rng.Range(0f, MathF.PI * 2f);
                var amp1 = _wsWaveSync ? _rng.Range(5f, 11f) : _rng.Range(2.5f, 5.5f);
                var amp2 = _wsWaveSync ? _rng.Range(2.5f, 6f) : _rng.Range(1.5f, 3.5f);
                var drift = 0f;

                if (side == 0) _currentPath.MoveTo(a);
                var braidActive = false;
                var braidRemain = 0;
                var braidSide = 1f;

                for (var i = 1; i <= steps; i++)
                {
                    var t = i / (float)steps;
                    var endLock = MathF.Sin(MathF.Min(1f, t * 8f) * MathF.PI * 0.5f)
                                * MathF.Sin(MathF.Min(1f, (1f - t) * 8f) * MathF.PI * 0.5f);
                    var wave = amp1 * MathF.Sin(t * MathF.PI * 5f + phase1) + amp2 * MathF.Sin(t * MathF.PI * 13f + phase2);
                    drift = drift * 0.65f + _rng.Range(-4.5f, 4.5f);
                    var kink = _rng.Unit() < 0.16f ? _rng.Range(-11f, 11f) : _rng.Range(-3.2f, 3.2f);
                    var offset = i == steps ? 0f : (wave + drift + kink) * endLock;
                    // For screen-edge Zenith current, keep offset biased inward so the filament never clips off-screen.
                    if (_wsWaveSync && i < steps) offset = MathF.Abs(offset) * branchSign + _rng.Range(-2f, 2f);
                    var point = new SKPoint(a.X + dx * t + outX * offset, a.Y + dy * t + outY * offset);
                    _currentPath.LineTo(point);

                    // Occasional braided secondary ionized filament hugging a stretch of the main edge current
                    if (!braidActive && i < steps - 4 && _rng.Unit() < 0.06f)
                    {
                        braidActive = true;
                        braidRemain = 5 + (int)(_rng.Unit() * 10f);
                        braidSide = _wsWaveSync ? branchSign : (_rng.Unit() < 0.5f ? -1f : 1f);
                        _currentArcPath.MoveTo(point);
                    }
                    else if (braidActive)
                    {
                        var gap = braidSide * _rng.Range(4f, 13f);
                        _currentArcPath.LineTo(point.X + outX * gap, point.Y + outY * gap);
                        if (--braidRemain <= 0 || i == steps)
                        {
                            _currentArcPath.LineTo(point);
                            braidActive = false;
                        }
                    }
                }
            }
        }
    }

    private void SpawnSparks(SKPoint origin, int count, float speedScale, bool outward)
    {
        for (var i = 0; i < count; i++)
        {
            var angle = _rng.Unit() * MathF.PI * 2f;
            var speed = _rng.Range(0.32f, 1.18f) * speedScale;
            _sparks.Add(new Spark
            {
                X = origin.X,
                Y = origin.Y,
                Vx = MathF.Cos(angle) * speed * (outward ? 1f : -1f),
                Vy = MathF.Sin(angle) * speed * (outward ? 1f : -1f),
                Life = 0f,
                MaxLife = _rng.Range(0.16f, 0.44f),
                Size = _rng.Range(1.4f, 3.4f),
                IsCore = _rng.Unit() < 0.48f,
                IsEmber = outward && _rng.Unit() < 0.42f,
            });
        }
    }

    private void AdvanceSparks(float dt)
    {
        var drag = MathF.Exp(-dt * 4.5f);
        for (var i = _sparks.Count - 1; i >= 0; i--)
        {
            var s = _sparks[i];
            s.Life += dt;
            if (s.Life >= s.MaxLife)
            {
                _sparks.RemoveAt(i);
                continue;
            }
            s.X += s.Vx * dt;
            s.Y += s.Vy * dt;
            s.Vx *= drag;
            s.Vy *= drag;
            _sparks[i] = s;
        }
    }

    // ---- Zero-allocation GPU-accelerated Skia rendering ---------------------------------------

    public override void Render(DrawingContext ctx)
    {
        if (!_running) return;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        if (_style != 0 && !_workspaceLightningMode)
        {
            // An invisible pixel that changes every frame keeps the compositor repainting.
            ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(_overlayTick ? (byte)1 : (byte)2, 0, 0, 0)), new Rect(0, 0, 1, 1));
            return;
        }

        // Fallback Avalonia Blackhole ring (only when compositor GPU shader isn't available)
        if (!_workspaceLightningMode && !_compositorBlackholeCapable && _elapsed >= SwapAt)
        {
            var center = new Point(w * 0.5, h * 0.5);
            var halfDiag = Math.Sqrt(w * w + h * h) * 0.5;
            DrawFallbackBlackhole(ctx, w, h, center, halfDiag);
        }

        // Single zero-allocation Skia custom draw operation for bolts, plasma bloom, flashes, and sparks.
        ctx.Custom(new LightningDrawOp(this, new Rect(0, 0, w, h)));
    }

    private sealed class LightningDrawOp : ICustomDrawOperation
    {
        private readonly ModeTransitionOverlay _owner;
        public Rect Bounds { get; }

        public LightningDrawOp(ModeTransitionOverlay owner, Rect bounds)
        {
            _owner = owner;
            Bounds = bounds;
        }

        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => false;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;
            using var lease = leaseFeature.Lease();
            _owner.RenderSkia(lease.SkCanvas, (float)Bounds.Width, (float)Bounds.Height);
        }
    }

    private static SKColor ToSkColor(Color c, float alpha) =>
        new(c.R, c.G, c.B, (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255));

    private void DrawStrikeAmbientGlow(
        SKCanvas canvas, float w, float h,
        SKPoint strikeMid, SKPoint strikeTarget,
        Color outerC, Color innerC, Color coreC,
        float boltIntensity, float impactFlash, float strength = 1.0f)
    {
        var energy = MathF.Max(boltIntensity * 0.85f, impactFlash);
        if (energy <= 0.015f) return;

        var diag = MathF.Sqrt(w * w + h * h);

        // 1. Subtle full-screen atmospheric sky wash synced to the bolt's real-time flicker & return stroke.
        var washAlpha = Math.Clamp((boltIntensity * 0.12f + impactFlash * 0.20f) * strength, 0f, 0.34f);
        if (washAlpha > 0.005f)
        {
            using var washPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = false,
                BlendMode = SKBlendMode.Screen,
                Color = ToSkColor(outerC, washAlpha),
            };
            canvas.DrawRect(0, 0, w, h, washPaint);
        }

        // 2. Wide radial atmospheric scatter centered along the bolt path.
        var midAlpha = Math.Clamp((boltIntensity * 0.32f + impactFlash * 0.24f) * strength, 0f, 0.55f);
        if (midAlpha > 0.01f)
            DrawSkiaRadialGlow(canvas, strikeMid, diag * 0.62f, outerC, innerC, midAlpha);

        // 3. Broad illumination spill radiating from the strike point.
        var impactAlpha = Math.Clamp((boltIntensity * 0.16f + impactFlash * 0.32f) * strength, 0f, 0.52f);
        if (impactAlpha > 0.01f)
            DrawSkiaRadialGlow(canvas, strikeTarget, diag * 0.38f, innerC, coreC, impactAlpha);
    }

    private void RenderSkia(SKCanvas canvas, float w, float h)
    {
        if (_workspaceLightningMode)
        {
            var wsMaxBoltIntensity = 0f;
            for (var i = 0; i < _workspaceBolts.Count; i++)
            {
                var b = _workspaceBolts[i];
                if (b.Live && b.Intensity > wsMaxBoltIntensity)
                    wsMaxBoltIntensity = b.Intensity;
            }
            var strikeTargetPt = _workspaceTargets.Count > 0 ? _workspaceTargets[0] : new SKPoint(w * 0.5f, h * 0.5f);
            var strikeMidPt = new SKPoint((_origin.X + strikeTargetPt.X) * 0.5f, (_origin.Y + strikeTargetPt.Y) * 0.5f);
            DrawStrikeAmbientGlow(canvas, w, h, strikeMidPt, strikeTargetPt, _wsOuter, _wsInner, _wsCore,
                Math.Clamp(wsMaxBoltIntensity, 0f, 1.35f), (float)_impactFlash,
                strength: _wsWaveSync ? 1.25f : 0.85f);

            if (_originFlash > 0.02)
                DrawSkiaRadialGlow(canvas, _origin, (float)(64 + 54 * _originFlash), _wsOuter, _wsCore, (float)(_originFlash * 0.90));

            if (_impactFlash > 0.02)
            {
                var flash = (float)_impactFlash;
                for (var i = 0; i < _workspaceTargets.Count; i++)
                {
                    var tgt = _workspaceTargets[i];
                    // Pinpoint white-hot strike contact sphere + expansive atmospheric spill (Movie VFX impact).
                    DrawSkiaRadialGlow(canvas, tgt, 60f + 80f * flash, _wsOuter, _wsCore, flash * 0.80f);
                    DrawSkiaRadialGlow(canvas, tgt, 26f + 22f * flash, _wsInner, Colors.White, Math.Min(1f, flash * 1.15f));
                    DrawAnamorphicFlare(canvas, tgt, 50f + 80f * flash, _wsOuter, _wsInner, flash);
                }
            }

            // Batch all workspace bolts into 3 paths and render with full 6-octave Movie VFX Deep Glow.
            _mainPath.Rewind();
            _forkPath.Rewind();
            _twigPath.Rewind();
            var maxIntensity = 0f;
            for (var i = 0; i < _workspaceBolts.Count; i++)
            {
                var b = _workspaceBolts[i];
                if (!b.Live || b.Strands.Count == 0 || b.Intensity <= 0.01f) continue;
                if (b.Intensity > maxIntensity) maxIntensity = b.Intensity;
                for (var sIdx = 0; sIdx < b.Strands.Count; sIdx++)
                {
                    var st = b.Strands[sIdx];
                    if (st.Points.Count < 2 || st.Along[0] > b.HeadT) continue;
                    var targetPath = st.Depth == 0 ? _mainPath : (st.Depth == 1 ? _forkPath : _twigPath);
                    AppendRevealedPath(targetPath, st, b.HeadT);
                }
                if (b.Phase == BoltPhase.Leader && b.Peak >= 0.7f)
                {
                    var tip = SampleMainPoint(b, b.HeadT);
                    DrawSkiaRadialGlow(canvas, tip, _wsWaveSync ? 96f : 46f, _wsOuter, _wsCore, 0.96f);
                }
            }
            if (maxIntensity > 0.01f)
            {
                var sizeBoost = _wsWaveSync ? 2.35f : 1.0f;
                var intensity = Math.Clamp(maxIntensity, 0f, 1.35f);
                DrawBoltBucket(canvas, _twigPath, 0.34f * sizeBoost, intensity * 0.58f, _wsOuter, _wsInner);
                DrawBoltBucket(canvas, _forkPath, 0.58f * sizeBoost, intensity * 0.80f, _wsOuter, _wsInner);
                DrawBoltBucket(canvas, _mainPath, 0.96f * sizeBoost, intensity, _wsOuter, _wsInner);
            }

            if (_impactBurstSpawned || _wsWaveSync)
            {
                float fade;
                if (_wsWaveSync)
                {
                    // Visibility envelope so screen-edge current transitions in lockstep with the distortion wave.
                    var u = Math.Clamp(_elapsed / _wsDuration, 0.0, 1.0);
                    var p = _wsWaveOutward ? u : 1.0 - u;
                    fade = (float)Math.Clamp(Math.Sin(Math.PI * Math.Pow(p, 0.7)) * 1.2, 0.0, 1.0);
                }
                else
                {
                    // Full strength after the strike, flickering, gone by the end.
                    fade = (float)Math.Clamp((_wsDuration - _elapsed) / 0.45, 0.0, 1.0);
                }
                var flicker = 0.85f + 0.3f * (float)Math.Abs(Math.Sin(_elapsed * 61.0));
                DrawBoltBucket(canvas, _currentArcPath, 0.28f, 0.75f * fade * flicker, _wsOuter, _wsInner);
                DrawBoltBucket(canvas, _currentPath, 0.46f, fade * flicker, _wsOuter, _wsInner);
            }

            if (_sparks.Count > 0)
                DrawSkiaSparks(canvas);
            return;
        }

        var center = new SKPoint(w * 0.5f, h * 0.5f);

        // Keep Wayland surface damaged every VSync frame while the compositor GPU blackhole shader runs.
        var pulseAlpha = (byte)(1 + ((int)(_elapsed * 120) & 1));
        _pulsePaint.Color = new SKColor(0, 0, 0, pulseAlpha);
        canvas.DrawRect(0, 0, 1, 1, _pulsePaint);

        if (_playLightning && _elapsed >= CaptureHoldEnd && _elapsed < LightningEndAt)
        {
            // Atmospheric ambient illumination across the screen synced to the strike & return stroke.
            var modeBoltIntensity = MathF.Max(
                _primaryBolt.Live ? _primaryBolt.Intensity : 0f,
                _echoBolt.Live ? _echoBolt.Intensity * 0.7f : 0f);
            var modeMid = new SKPoint((_origin.X + center.X) * 0.5f, (_origin.Y + center.Y) * 0.5f);
            DrawStrikeAmbientGlow(canvas, w, h, modeMid, center,
                _target.ElectricOuter, _target.ElectricInner, _target.ElectricCore,
                Math.Clamp(modeBoltIntensity, 0f, 1.35f), MathF.Max((float)_impactFlash, (float)_screenFlash),
                strength: 1.10f);

            if (_originFlash > 0.02)
                DrawSkiaRadialGlow(canvas, _origin, (float)(56 + 44 * _originFlash), _target.ElectricOuter, _target.ElectricCore, (float)(_originFlash * 0.85));

            if (_impactFlash > 0.02)
            {
                var flash = (float)_impactFlash;
                // Pinpoint white-hot strike contact sphere + expansive atmospheric spill (Movie VFX impact).
                DrawSkiaRadialGlow(canvas, center, 210f + 275f * flash, _target.ElectricOuter, _target.ElectricCore, flash * 0.96f);
                DrawSkiaRadialGlow(canvas, center, 34f + 28f * flash, _target.ElectricInner, Colors.White, Math.Min(1f, flash * 1.18f));
                DrawAnamorphicFlare(canvas, center, 165f + 280f * flash, _target.ElectricOuter, _target.ElectricInner, flash);
            }

            if (_echoBolt.Live) DrawSkiaBolt(canvas, _echoBolt, widthMultiplier: 0.72f);
            if (_primaryBolt.Live) DrawSkiaBolt(canvas, _primaryBolt, widthMultiplier: 1.0f);

            // Bright white-hot ionized tip glow at the advancing stepped leader head.
            if (_primaryBolt.Live && _primaryBolt.Phase == BoltPhase.Leader)
            {
                var tip = SampleMainPoint(_primaryBolt, _primaryBolt.HeadT);
                DrawSkiaRadialGlow(canvas, tip, 46f, _target.ElectricOuter, _target.ElectricCore, 0.95f);
            }
        }

        if (_elapsed >= CaptureHoldEnd && _sparks.Count > 0)
            DrawSkiaSparks(canvas);
    }

    private void DrawSkiaBolt(SKCanvas canvas, ElectricBolt bolt, float widthMultiplier)
        => DrawSkiaBolt(canvas, bolt, widthMultiplier, _target.ElectricOuter, _target.ElectricInner);

    private void DrawSkiaBolt(SKCanvas canvas, ElectricBolt bolt, float widthMultiplier, Color outerC, Color innerC)
    {
        if (bolt.Strands.Count == 0 || bolt.Intensity <= 0.01f) return;

        _mainPath.Rewind();
        _forkPath.Rewind();
        _twigPath.Rewind();

        for (var sIdx = 0; sIdx < bolt.Strands.Count; sIdx++)
        {
            var st = bolt.Strands[sIdx];
            if (st.Points.Count < 2 || st.Along[0] > bolt.HeadT) continue;
            var targetPath = st.Depth == 0 ? _mainPath : (st.Depth == 1 ? _forkPath : _twigPath);
            AppendRevealedPath(targetPath, st, bolt.HeadT);
        }

        var intensity = Math.Clamp(bolt.Intensity, 0f, 1.35f);

        // Draw each depth bucket with 4 additive plasma layers (wide bloom -> tight corona -> crisp arc -> white-hot core).
        DrawBoltBucket(canvas, _twigPath, 0.34f * widthMultiplier, intensity * 0.55f, outerC, innerC);
        DrawBoltBucket(canvas, _forkPath, 0.56f * widthMultiplier, intensity * 0.78f, outerC, innerC);
        DrawBoltBucket(canvas, _mainPath, 1.00f * widthMultiplier, intensity, outerC, innerC);
    }

    private static Color SaturateDeepOuter(Color c)
    {
        // Slightly deepen/enrich outer atmospheric scatter (movie VFX Deep Glow chromatic falloff).
        var max = Math.Max(c.R, Math.Max(c.G, c.B));
        if (max == 0) return c;
        byte Boost(byte v) => (byte)Math.Clamp((int)MathF.Round(v * (v >= max * 0.85f ? 1.0f : 0.72f)), 0, 255);
        return Color.FromRgb(Boost(c.R), Boost(c.G), Boost(c.B));
    }

    private static Color MixColor(Color a, Color b, float t) =>
        Color.FromRgb(
            (byte)Math.Clamp((int)MathF.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.B + (b.B - a.B) * t), 0, 255));

    private void DrawBoltBucket(SKCanvas canvas, SKPath path, float scale, float intensity, Color outerC, Color innerC)
    {
        if (path.IsEmpty || intensity <= 0.01f) return;

        var deepOuter = SaturateDeepOuter(outerC);
        var midC = MixColor(outerC, innerC, 0.45f);

        // 6-octave Movie VFX Realistic Lightning Deep Glow (volumetric spill -> vibrant electric rim -> razor white core):
        // Octave 0: Deep atmospheric volumetric spill (92px blur) — bathes surrounding scene in soft light wrap
        if (scale >= 0.48f)
        {
            _deepScatterPaint.StrokeWidth = 38.0f * scale;
            _deepScatterPaint.Color = ToSkColor(deepOuter, Math.Min(1f, intensity * 0.24f));
            canvas.DrawPath(path, _deepScatterPaint);
        }

        // Octave 1: Wide optical halo (44px blur)
        if (scale >= 0.36f)
        {
            _hazePaint.StrokeWidth = 21.0f * scale;
            _hazePaint.Color = ToSkColor(outerC, Math.Min(1f, intensity * 0.38f));
            canvas.DrawPath(path, _hazePaint);
        }

        // Octave 2: Mid plasma bloom (20px blur) — smooth bridge eliminating any halo banding
        _bloomPaint.StrokeWidth = 10.5f * scale;
        _bloomPaint.Color = ToSkColor(midC, Math.Min(1f, intensity * 0.56f));
        canvas.DrawPath(path, _bloomPaint);

        // Octave 3: Vibrant saturated electric rim (7.5px blur)
        _coronaPaint.StrokeWidth = 4.8f * scale;
        _coronaPaint.Color = ToSkColor(innerC, Math.Min(1f, intensity * 0.86f));
        canvas.DrawPath(path, _coronaPaint);

        // Octave 4: Tight incandescent halation (2.4px blur)
        _innerBloomPaint.StrokeWidth = 2.4f * scale;
        _innerBloomPaint.Color = new SKColor(
            (byte)Math.Min(255, innerC.R + 125),
            (byte)Math.Min(255, innerC.G + 125),
            (byte)Math.Min(255, innerC.B + 125),
            (byte)Math.Clamp((int)MathF.Round(Math.Min(1f, intensity * 0.98f) * 255f), 0, 255));
        canvas.DrawPath(path, _innerBloomPaint);

        // Core: Razor-sharp pure white-hot plasma filament
        _corePaint.StrokeWidth = MathF.Max(0.75f, 1.52f * scale);
        _corePaint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp((int)MathF.Round(Math.Min(1f, intensity) * 255f), 0, 255));
        canvas.DrawPath(path, _corePaint);
    }

    private void DrawAnamorphicFlare(SKCanvas canvas, SKPoint center, float halfWidth, Color outerC, Color innerC, float intensity)
    {
        if (halfWidth <= 4f || intensity <= 0.02f) return;
        var p0 = new SKPoint(center.X - halfWidth, center.Y);
        var p1 = new SKPoint(center.X + halfWidth, center.Y);

        // Wide anamorphic optical streak fading cleanly to 0 at both ends
        using (var wideShader = SKShader.CreateLinearGradient(
            p0, p1,
            [
                ToSkColor(outerC, 0f),
                ToSkColor(outerC, intensity * 0.24f),
                ToSkColor(innerC, intensity * 0.62f),
                ToSkColor(outerC, intensity * 0.24f),
                ToSkColor(outerC, 0f),
            ],
            [0.0f, 0.25f, 0.5f, 0.75f, 1.0f],
            SKShaderTileMode.Clamp))
        {
            _flarePaint.Shader = wideShader;
            _flarePaint.StrokeWidth = 10.0f + 12.0f * intensity;
            canvas.DrawLine(p0, p1, _flarePaint);
            _flarePaint.Shader = null;
        }

        // Tight incandescent core streak
        var coreHalf = halfWidth * 0.62f;
        var c0 = new SKPoint(center.X - coreHalf, center.Y);
        var c1 = new SKPoint(center.X + coreHalf, center.Y);
        using (var coreShader = SKShader.CreateLinearGradient(
            c0, c1,
            [
                new SKColor(255, 255, 255, 0),
                ToSkColor(innerC, intensity * 0.75f),
                new SKColor(255, 255, 255, (byte)Math.Clamp((int)(intensity * 235f), 0, 255)),
                ToSkColor(innerC, intensity * 0.75f),
                new SKColor(255, 255, 255, 0),
            ],
            [0.0f, 0.28f, 0.5f, 0.72f, 1.0f],
            SKShaderTileMode.Clamp))
        {
            _flareTightPaint.Shader = coreShader;
            _flareTightPaint.StrokeWidth = 2.0f + 2.2f * intensity;
            canvas.DrawLine(c0, c1, _flareTightPaint);
            _flareTightPaint.Shader = null;
        }
    }

    private static void AppendRevealedPath(SKPath path, BoltStrand strand, float headT)
    {
        path.MoveTo(strand.Points[0]);
        for (var i = 1; i < strand.Points.Count; i++)
        {
            if (strand.Along[i] > headT)
            {
                var prevT = strand.Along[i - 1];
                var currT = strand.Along[i];
                if (currT > prevT)
                {
                    var frac = (headT - prevT) / (currT - prevT);
                    var p0 = strand.Points[i - 1];
                    var p1 = strand.Points[i];
                    path.LineTo(p0.X + (p1.X - p0.X) * frac, p0.Y + (p1.Y - p0.Y) * frac);
                }
                break;
            }
            path.LineTo(strand.Points[i]);
        }
    }

    private void DrawSkiaSparks(SKCanvas canvas)
    {
        var glowC = _workspaceLightningMode ? _wsOuter : _target.ElectricOuter;
        var innerC = _workspaceLightningMode ? _wsInner : _target.ElectricInner;
        var emberOuter = Color.FromRgb(0xFF, 0x9E, 0x2C);
        var emberInner = Color.FromRgb(0xFF, 0xF0, 0xB8);
        for (var i = 0; i < _sparks.Count; i++)
        {
            var s = _sparks[i];
            var u = Math.Clamp(s.Life / MathF.Max(0.001f, s.MaxLife), 0f, 1f);
            var alpha = MathF.Pow(1.0f - u, 1.45f);
            var tx = s.X - s.Vx * 0.022f;
            var ty = s.Y - s.Vy * 0.022f;
            var spOuter = s.IsEmber ? emberOuter : glowC;
            var spInner = s.IsEmber ? emberInner : innerC;

            // Soft outer plasma scatter
            _sparkOuterGlowPaint.StrokeWidth = s.Size * 3.4f;
            _sparkOuterGlowPaint.Color = ToSkColor(spOuter, alpha * 0.28f);
            canvas.DrawLine(tx, ty, s.X, s.Y, _sparkOuterGlowPaint);

            // Hot mid spark halo
            _sparkGlowPaint.StrokeWidth = s.Size * 1.9f;
            _sparkGlowPaint.Color = ToSkColor(spInner, alpha * 0.68f);
            canvas.DrawLine(tx, ty, s.X, s.Y, _sparkGlowPaint);

            // Crisp incandescent filament
            _sparkCorePaint.StrokeWidth = MathF.Max(0.9f, s.Size * 0.72f);
            _sparkCorePaint.Color = s.IsCore
                ? new SKColor(255, 255, 255, (byte)Math.Clamp((int)(alpha * 255f), 0, 255))
                : ToSkColor(spInner, alpha * 0.96f);
            canvas.DrawLine(tx, ty, s.X, s.Y, _sparkCorePaint);
        }
    }

    private void DrawSkiaRadialGlow(SKCanvas canvas, SKPoint center, float radius, Color outer, Color core, float opacity)
    {
        if (radius <= 1f || opacity <= 0.01f) return;
        var op = Math.Clamp(opacity, 0f, 1f);
        var deepOuter = SaturateDeepOuter(outer);
        var mid = MixColor(outer, core, 0.5f);
        // 8-stop inverse-square optical halation curve (eliminates hard radial edge, matches movie VFX Deep Glow).
        using var shader = SKShader.CreateRadialGradient(
            center,
            radius,
            [
                new SKColor(255, 255, 255, (byte)Math.Clamp((int)(255f * op), 0, 255)),
                ToSkColor(core, 0.88f * op),
                ToSkColor(mid, 0.56f * op),
                ToSkColor(outer, 0.30f * op),
                ToSkColor(deepOuter, 0.14f * op),
                ToSkColor(deepOuter, 0.055f * op),
                ToSkColor(deepOuter, 0.016f * op),
                ToSkColor(deepOuter, 0.0f),
            ],
            [0.0f, 0.07f, 0.16f, 0.28f, 0.44f, 0.64f, 0.84f, 1.0f],
            SKShaderTileMode.Clamp);
        _glowFillPaint.Shader = shader;
        canvas.DrawCircle(center, radius, _glowFillPaint);
        _glowFillPaint.Shader = null;
    }

    private void DrawFallbackBlackhole(DrawingContext ctx, double w, double h, Point center, double halfDiag)
    {
        var outerR = Math.Max(4.0, _bhRadiusNorm * halfDiag);
        var mode2Fade = Math.Clamp(_bhPhase, 0f, 1f);
        var diskAlpha = Math.Pow(1.0 - mode2Fade, 1.6);
        var innerR = Math.Max(0.0, outerR * (0.28 + 0.72 * mode2Fade));
        var outerC = _target.ElectricOuter;
        var innerC = _target.ElectricInner;
        var coreC = _target.ElectricCore;

        var screenRect = new RectangleGeometry(new Rect(0, 0, w, h));
        var hole = new EllipseGeometry(new Rect(center.X - outerR, center.Y - outerR, outerR * 2, outerR * 2));
        var combined = new CombinedGeometry(GeometryCombineMode.Exclude, screenRect, hole);
        ctx.DrawGeometry(Brushes.Black, null, combined);

        if (diskAlpha > 0.01 && outerR > 2)
        {
            ctx.DrawEllipse(new SolidColorBrush(Colors.Black, diskAlpha), null, center, outerR, outerR);
        }

        if (_bhRingAlpha > 0.01f && outerR > 4)
        {
            if (diskAlpha > 0.02)
            {
                var ringThick = Math.Max(8.0, outerR - innerR);
                var midR = (outerR + innerR) * 0.5;
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(Colors.Black, 0.92 * diskAlpha), ringThick), center, midR, midR);
            }
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(outerC, _bhRingAlpha * 0.45), 24), center, outerR, outerR);
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(innerC, _bhRingAlpha * 0.88), 9), center, outerR, outerR);
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(coreC, _bhRingAlpha), 3), center, outerR, outerR);
            if (innerR > 4 && diskAlpha > 0.02)
            {
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(innerC, _bhRingAlpha * 0.65 * diskAlpha), 6), center, innerR, innerR);
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(coreC, _bhRingAlpha * 0.85 * diskAlpha), 2), center, innerR, innerR);
            }
        }
    }

    // ---- Compositor GPU blackhole IPC ---------------------------------------------------------

    private static bool DetectCompositorBlackholeCapability() => DetectCompositorCapability("mode-blackhole");

    private static string? _slicerSoundPath;

    /// <summary>Plays the Slicer effect sound through PipeWire without holding up the animation.</summary>
    private static void PlaySlicerSound() => Task.Run(() =>
    {
        try
        {
            if (_slicerSoundPath is null || !File.Exists(_slicerSoundPath))
            {
                var dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? Path.GetTempPath();
                var path = Path.Combine(dir, "voltrix-slicer.wav");
                using (var source = Avalonia.Platform.AssetLoader.Open(new Uri("avares://VoltDsk/Assets/sounds/slicer.wav")))
                using (var target = File.Create(path))
                    source.CopyTo(target);
                _slicerSoundPath = path;
            }
            var play = new ProcessStartInfo("pw-play") { UseShellExecute = false };
            play.ArgumentList.Add(_slicerSoundPath);
            using var process = Process.Start(play);
        }
        catch (Exception ex) { Console.Error.WriteLine($"Slicer sound failed: {ex.Message}"); }
    });

    /// <summary>`vlt set mode-transition`; Black Hole unless the file names a style this compositor can draw.</summary>
    private static int SelectedStyle()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "mode-transition.json");
            if (!File.Exists(path)) return 0;
            var text = File.ReadAllText(path);
            if (text.Contains("\"slicer\"", StringComparison.Ordinal) && DetectCompositorCapability("mode-slicer")) return 1;
            if (text.Contains("\"pixelscan\"", StringComparison.Ordinal) && DetectCompositorCapability("mode-pixelscan")) return 2;
        }
        catch { }
        return 0;
    }

    private static bool DetectCompositorCapability(string name)
    {
        var dir = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            var capPath = Path.Combine(dir, "capabilities");
            return File.Exists(capPath) && File.ReadAllText(capPath).Contains(name, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private void WriteCompositorBlackhole(float phase, float radiusNorm, float twist, Color tint, float ringAlpha, float time)
    {
        CacheIpcPaths();
        if (_modeTransitionPath is null || _modeTransitionTmpPath is null) return;
        try
        {
            var payload = string.Format(
                CultureInfo.InvariantCulture,
                "{0:F3} {1:F4} {2:F3} {3:F3} {4:F3} {5:F3} {6:F3} {7:F3} {8}",
                phase, radiusNorm, twist,
                tint.R / 255f, tint.G / 255f, tint.B / 255f,
                ringAlpha, time, _style);
            File.WriteAllText(_modeTransitionTmpPath, payload);
            File.Move(_modeTransitionTmpPath, _modeTransitionPath, overwrite: true);
            _lastWrittenPhase = phase;
        }
        catch { }
    }

    private void ClearCompositorBlackhole()
    {
        _lastWrittenPhase = float.NaN;
        if (_modeTransitionPath is null) return;
        try
        {
            if (File.Exists(_modeTransitionPath)) File.Delete(_modeTransitionPath);
        }
        catch { }
    }
}
