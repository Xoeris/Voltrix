using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input;
using Avalonia.Platform;

namespace Voltrix.Shared;

/// <summary>
/// Keeps every Voltrix Avalonia app synchronized with the active Voltrix cursor theme
/// (<c>~/.config/voltrix/cursor-state.json</c> and <c>~/.icons/default/index.theme</c>).
///
/// Why this is needed:
/// 1. <c>Avalonia.Wayland</c> calls <c>wl_cursor_theme_load(NULL, 24, shm)</c> once at startup,
///    caches only static frame 0 (freezing animated <c>.ani</c>/<c>.gif</c> cursors), and never
///    reloads when <c>vlt set cursor</c> changes the theme.
/// 2. <c>Avalonia.X11</c> reads <c>XCURSOR_THEME</c> / <c>libXcursor</c> once per cursor handle
///    and caches those handles forever.
///
/// The <see cref="Bootstrap"/> module initializer runs before <c>Program.Main</c> so X11/Wayland
/// see the active <c>XCURSOR_THEME</c>/<c>XCURSOR_SIZE</c> immediately, then attaches live reload
/// and multi-frame cursor animation once Avalonia initializes <see cref="ICursorFactory"/>.
/// </summary>
internal static class VoltrixCursorTheme
{
    private const int DefaultCursorSize = 24;
    private static int _bootstrapped;
    private static readonly object Sync = new();
    private static FileSystemWatcher? _configWatcher;
    private static FileSystemWatcher? _iconsWatcher;
    private static Timer? _debounceTimer;
    private static Timer? _animationTimer;
    private static Action? _reloadHandler;

    // Wayland live-animation state (accessed strictly on the WaylandWorker thread).
    private static readonly Dictionary<StandardCursorType, AnimatedWaylandCursor> WaylandCursors = new();
    private static bool _hasAnimatedWaylandCursors;
    private static object? _waylandWorker;
    private static MethodInfo? _workerPostWithCommit;
    private static MethodInfo? _workerPostOob;
    private static bool _animationTickScheduled;

    private static readonly Dictionary<StandardCursorType, string[]> ExtraAliases = new()
    {
        [StandardCursorType.Arrow] = ["default", "left_ptr", "arrow"],
        [StandardCursorType.UpArrow] = ["up_arrow", "sb_up_arrow", "up-arrow", "center_ptr"],
        [StandardCursorType.DragCopy] = ["copy", "dnd-copy", "alias"],
        [StandardCursorType.DragLink] = ["alias", "dnd-link", "copy"],
        [StandardCursorType.DragMove] = ["grabbing", "dnd-move", "move", "fleur"],
        [StandardCursorType.Hand] = ["pointer", "hand2", "pointing_hand", "hand"],
        [StandardCursorType.Ibeam] = ["text", "xterm", "ibeam"],
        [StandardCursorType.Wait] = ["wait", "watch"],
        [StandardCursorType.AppStarting] = ["progress", "left_ptr_watch", "half-busy"],
        [StandardCursorType.Help] = ["help", "question_arrow", "whats_this"],
        [StandardCursorType.No] = ["not-allowed", "no-drop", "crossed_circle"],
        [StandardCursorType.Cross] = ["crosshair", "cross", "tcross"],
        [StandardCursorType.SizeAll] = ["move", "all-scroll", "fleur"],
    };

    [ModuleInitializer]
    internal static void Bootstrap()
    {
        if (!OperatingSystem.IsLinux()) return;
        if (Interlocked.Exchange(ref _bootstrapped, 1) != 0) return;

        try
        {
            ApplyEnvironmentFromConfig();
            _ = Task.Run(AttachWhenPlatformReadyAsync);
        }
        catch
        {
            // Never interfere with app startup.
        }
    }

    internal static (string? ThemeName, int Size) ReadConfiguredCursor()
    {
        string? theme = null;
        int size = DefaultCursorSize;

        try
        {
            var statePath = CursorStatePath;
            if (File.Exists(statePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(statePath));
                if (doc.RootElement.TryGetProperty("theme_name", out var themeProp) &&
                    themeProp.ValueKind == JsonValueKind.String)
                {
                    var candidate = themeProp.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(candidate)) theme = candidate;
                }
                if (doc.RootElement.TryGetProperty("size", out var sizeProp) &&
                    sizeProp.TryGetInt32(out var parsedSize) && parsedSize is >= 8 and <= 256)
                {
                    size = parsedSize;
                }
            }
        }
        catch
        {
            // Ignore transient reads while vlt.cursor replaces the file.
        }

        if (string.IsNullOrEmpty(theme))
        {
            theme = ReadInheritedTheme(Path.Combine(UserHome, ".icons", "default", "index.theme"))
                 ?? ReadInheritedTheme(Path.Combine(UserHome, ".local", "share", "icons", "default", "index.theme"));
        }

        return (theme, size);
    }

    internal static void ApplyEnvironmentFromConfig()
    {
        var (theme, size) = ReadConfiguredCursor();
        if (!string.IsNullOrEmpty(theme))
            Environment.SetEnvironmentVariable("XCURSOR_THEME", theme);
        Environment.SetEnvironmentVariable("XCURSOR_SIZE", size.ToString());
    }

    private static string UserHome =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string CursorStatePath
    {
        get
        {
            var cfg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrWhiteSpace(cfg))
                cfg = Path.Combine(UserHome, ".config");
            return Path.Combine(cfg, "voltrix", "cursor-state.json");
        }
    }

    private static string? ReadInheritedTheme(string indexThemePath)
    {
        try
        {
            if (!File.Exists(indexThemePath)) return null;
            foreach (var rawLine in File.ReadLines(indexThemePath))
            {
                var line = rawLine.Trim();
                if (!line.StartsWith("Inherits=", StringComparison.OrdinalIgnoreCase)) continue;
                var value = line["Inherits=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
                if (!string.IsNullOrEmpty(value)) return value;
            }
        }
        catch { }
        return null;
    }

    private static object? ResolvePlatformService(Type serviceType)
    {
        try
        {
            var baseAsm = typeof(ICursorFactory).Assembly;
            var locType = baseAsm.GetType("Avalonia.AvaloniaLocator");
            var curProp = locType?.GetProperty("Current", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            var resolver = curProp?.GetValue(null);
            if (resolver is null) return null;
            var getServiceMethod = resolver.GetType().GetMethod("GetService", [typeof(Type)]);
            return getServiceMethod?.Invoke(resolver, [serviceType]);
        }
        catch
        {
            return null;
        }
    }

    private static T? ResolvePlatformService<T>() where T : class =>
        ResolvePlatformService(typeof(T)) as T;

    private static async Task AttachWhenPlatformReadyAsync()
    {
        ICursorFactory? factory = null;
        for (var attempt = 0; attempt < 180; attempt++)
        {
            try
            {
                factory = ResolvePlatformService<ICursorFactory>();
                if (factory is not null) break;
            }
            catch { }
            await Task.Delay(80).ConfigureAwait(false);
        }

        if (factory is null) return;

        var typeName = factory.GetType().FullName ?? string.Empty;
        if (typeName == "Avalonia.Wayland.WaylandCursorFactory")
        {
            if (!TryAttachWayland(factory)) return;
        }
        else if (typeName == "Avalonia.X11.X11CursorFactory")
        {
            if (!TryAttachX11(factory)) return;
        }
        else
        {
            return;
        }

        StartWatchers();
        _reloadHandler?.Invoke();
    }

    private static void StartWatchers()
    {
        lock (Sync)
        {
            if (_debounceTimer is not null) return;
            _debounceTimer = new Timer(_ =>
            {
                try
                {
                    ApplyEnvironmentFromConfig();
                    _reloadHandler?.Invoke();
                }
                catch { }
            }, null, Timeout.Infinite, Timeout.Infinite);

            void TriggerReload()
            {
                try { _debounceTimer?.Change(120, Timeout.Infinite); }
                catch { }
            }

            try
            {
                var cfgDir = Path.GetDirectoryName(CursorStatePath);
                if (!string.IsNullOrEmpty(cfgDir))
                {
                    Directory.CreateDirectory(cfgDir);
                    _configWatcher = new FileSystemWatcher(cfgDir, "cursor-state.json*")
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
                    };
                    _configWatcher.Created += (_, _) => TriggerReload();
                    _configWatcher.Changed += (_, _) => TriggerReload();
                    _configWatcher.Deleted += (_, _) => TriggerReload();
                    _configWatcher.Renamed += (_, _) => TriggerReload();
                    _configWatcher.EnableRaisingEvents = true;
                }
            }
            catch { }

            try
            {
                var iconsDefaultDir = Path.Combine(UserHome, ".icons", "default");
                if (Directory.Exists(iconsDefaultDir))
                {
                    _iconsWatcher = new FileSystemWatcher(iconsDefaultDir, "index.theme*")
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
                    };
                    _iconsWatcher.Created += (_, _) => TriggerReload();
                    _iconsWatcher.Changed += (_, _) => TriggerReload();
                    _iconsWatcher.Renamed += (_, _) => TriggerReload();
                    _iconsWatcher.EnableRaisingEvents = true;
                }
            }
            catch { }
        }
    }

    // =========================================================================
    // Wayland (Avalonia.Wayland) live cursor reload + multi-frame animation
    // =========================================================================

    private sealed record WaylandCursorFrame(object Buffer, int Width, int Height, int HotX, int HotY, int DelayMs);

    private sealed class AnimatedWaylandCursor
    {
        public required object Surface { get; init; }
        public required WaylandCursorFrame[] Frames { get; init; }
        public int CurrentIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlCursorImageNative
    {
        public uint Width;
        public uint Height;
        public uint HotspotX;
        public uint HotspotY;
        public uint Delay;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlCursorNative
    {
        public uint ImageCount;
        public IntPtr Images;
        public IntPtr Name;
    }

    [DllImport("libwayland-cursor.so.0", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern IntPtr wl_cursor_theme_load(string? name, int size, IntPtr shm);

    [DllImport("libwayland-cursor.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wl_cursor_theme_destroy(IntPtr theme);

    [DllImport("libwayland-cursor.so.0", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern IntPtr wl_cursor_theme_get_cursor(IntPtr theme, string name);

    [DllImport("libwayland-cursor.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr wl_cursor_image_get_buffer(IntPtr image);

    private const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static bool TryAttachWayland(ICursorFactory factory)
    {
        try
        {
            var client = factory.GetType().GetField("_client", AnyMember)?.GetValue(factory);
            var worker = client?.GetType().GetField("_worker", AnyMember)?.GetValue(client);
            if (worker is null) return false;

            var postWithCommit = worker.GetType().GetMethod("PostWithCommit", AnyMember, null, [typeof(Action)], null);
            var postOob = worker.GetType().GetMethod("PostOob", AnyMember, null, [typeof(Action)], null);
            if (postWithCommit is null || postOob is null) return false;

            _waylandWorker = worker;
            _workerPostWithCommit = postWithCommit;
            _workerPostOob = postOob;
            _reloadHandler = () => PostWaylandReload(retryCount: 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void PostWaylandReload(int retryCount)
    {
        var worker = _waylandWorker;
        var post = _workerPostWithCommit;
        if (worker is null || post is null) return;

        try
        {
            post.Invoke(worker, [new Action(() => ReloadWaylandOnWorker(worker, retryCount))]);
        }
        catch { }
    }

    private static void ReloadWaylandOnWorker(object worker, int retryCount)
    {
        try
        {
            var globals = worker.GetType().GetField("_globals", AnyMember)?.GetValue(worker);
            if (globals is null)
            {
                if (retryCount < 25)
                    _ = Task.Delay(120).ContinueWith(_ => PostWaylandReload(retryCount + 1));
                return;
            }

            var globalsType = globals.GetType();
            var connection = globalsType.GetProperty("Connection", AnyMember)?.GetValue(globals);
            var display = connection?.GetType().GetProperty("Display", AnyMember)?.GetValue(connection);
            var shm = globalsType.GetProperty("WlShm", AnyMember)?.GetValue(globals);
            var compositor = globalsType.GetProperty("WlCompositor", AnyMember)?.GetValue(globals);
            var cursorManager = globalsType.GetProperty("CursorManager", AnyMember)?.GetValue(globals);
            var inputDispatcher = globalsType.GetProperty("InputDispatcher", AnyMember)?.GetValue(globals);
            if (display is null || shm is null || compositor is null || cursorManager is null)
            {
                if (retryCount < 25)
                    _ = Task.Delay(120).ContinueWith(_ => PostWaylandReload(retryCount + 1));
                return;
            }

            var shmHandleObj = shm.GetType().GetProperty("Handle", AnyMember)?.GetValue(shm);
            if (shmHandleObj is not IntPtr shmHandle || shmHandle == IntPtr.Zero) return;

            var (configuredTheme, configuredSize) = ReadConfiguredCursor();
            var newTheme = wl_cursor_theme_load(configuredTheme, configuredSize, shmHandle);
            if (newTheme == IntPtr.Zero && !string.IsNullOrEmpty(configuredTheme))
                newTheme = wl_cursor_theme_load(null, configuredSize, shmHandle);
            if (newTheme == IntPtr.Zero) return;

            var wcmType = cursorManager.GetType();
            var themeField = wcmType.GetField("_theme", AnyMember);
            var cursorsField = wcmType.GetField("_cursors", AnyMember);
            var cursorNamesField = wcmType.GetField("CursorNames", AnyMember);
            var cursorEntryType = wcmType.GetNestedType("CursorEntry", AnyMember);
            if (themeField is null || cursorsField is null || cursorNamesField is null || cursorEntryType is null)
            {
                wl_cursor_theme_destroy(newTheme);
                return;
            }

            if (cursorsField.GetValue(cursorManager) is not IDictionary cursorsDict ||
                cursorNamesField.GetValue(null) is not Dictionary<StandardCursorType, string[]> cursorNames)
            {
                wl_cursor_theme_destroy(newTheme);
                return;
            }

            var wlBufferType = display.GetType().Assembly.GetType("NWayland.Protocols.Wayland.WlBuffer");
            var importBufferMethod = wlBufferType?.GetMethods(AnyMember)
                .FirstOrDefault(m => m.Name == "Import" && m.GetParameters().Length == 5);
            var createSurfaceMethod = compositor.GetType().GetMethods(AnyMember)
                .FirstOrDefault(m => m.Name == "CreateSurface" && m.GetParameters().Length == 2);
            if (importBufferMethod is null || createSurfaceMethod is null)
            {
                wl_cursor_theme_destroy(newTheme);
                return;
            }

            var newEntries = new Dictionary<StandardCursorType, object?>(cursorNames.Count);
            var newAnimated = new Dictionary<StandardCursorType, AnimatedWaylandCursor>(cursorNames.Count);
            var anyAnimated = false;

            foreach (var (cursorType, baseNames) in cursorNames)
            {
                var candidates = ExtraAliases.TryGetValue(cursorType, out var extras)
                    ? baseNames.Concat(extras).Distinct(StringComparer.Ordinal).ToArray()
                    : baseNames;

                var cursorPtr = IntPtr.Zero;
                foreach (var candidate in candidates)
                {
                    cursorPtr = wl_cursor_theme_get_cursor(newTheme, candidate);
                    if (cursorPtr != IntPtr.Zero) break;
                }

                if (cursorPtr == IntPtr.Zero)
                {
                    newEntries[cursorType] = null;
                    continue;
                }

                var wlCursor = Marshal.PtrToStructure<WlCursorNative>(cursorPtr);
                var count = (int)Math.Min(wlCursor.ImageCount, 240u);
                if (count <= 0 || wlCursor.Images == IntPtr.Zero)
                {
                    newEntries[cursorType] = null;
                    continue;
                }

                var frames = new List<WaylandCursorFrame>(count);
                for (var i = 0; i < count; i++)
                {
                    var imgPtr = Marshal.ReadIntPtr(wlCursor.Images, i * IntPtr.Size);
                    if (imgPtr == IntPtr.Zero) continue;
                    var img = Marshal.PtrToStructure<WlCursorImageNative>(imgPtr);
                    var bufPtr = wl_cursor_image_get_buffer(imgPtr);
                    if (bufPtr == IntPtr.Zero) continue;
                    var wlBuffer = importBufferMethod.Invoke(null, [display, null, bufPtr, false, null]);
                    if (wlBuffer is null) continue;
                    frames.Add(new WaylandCursorFrame(
                        wlBuffer,
                        (int)Math.Max(1u, img.Width),
                        (int)Math.Max(1u, img.Height),
                        (int)img.HotspotX,
                        (int)img.HotspotY,
                        (int)img.Delay));
                }

                if (frames.Count == 0)
                {
                    newEntries[cursorType] = null;
                    continue;
                }

                var surface = createSurfaceMethod.Invoke(compositor, [null, null]);
                if (surface is null)
                {
                    newEntries[cursorType] = null;
                    continue;
                }

                var first = frames[0];
                CommitWaylandSurfaceFrame(surface, first);
                var entry = Activator.CreateInstance(cursorEntryType, surface, first.Buffer, first.HotX, first.HotY);
                newEntries[cursorType] = entry;
                var anim = new AnimatedWaylandCursor { Surface = surface, Frames = frames.ToArray(), CurrentIndex = 0 };
                newAnimated[cursorType] = anim;
                if (anim.Frames.Length > 1) anyAnimated = true;
            }

            // Collect previous resources to dispose AFTER switching pointer surfaces.
            var oldTheme = (IntPtr)(themeField.GetValue(cursorManager) ?? IntPtr.Zero);
            var oldSurfaces = new List<IDisposable>();
            var entrySurfaceProp = cursorEntryType.GetProperty("Surface", AnyMember);
            foreach (DictionaryEntry kv in cursorsDict)
            {
                if (kv.Value is null || entrySurfaceProp is null) continue;
                if (entrySurfaceProp.GetValue(kv.Value) is IDisposable surf)
                    oldSurfaces.Add(surf);
            }

            themeField.SetValue(cursorManager, newTheme);
            cursorsDict.Clear();
            foreach (var (cursorType, entry) in newEntries)
                cursorsDict[cursorType] = entry;

            WaylandCursors.Clear();
            foreach (var (cursorType, anim) in newAnimated)
                WaylandCursors[cursorType] = anim;
            _hasAnimatedWaylandCursors = anyAnimated;

            // Immediately push the new cursor surface onto every active seat pointer.
            RefreshWaylandPointerCursors(inputDispatcher);
            FlushWaylandDisplay(display);

            // Safely release previous theme & surfaces after the compositor has received the new cursor.
            if (oldTheme != IntPtr.Zero || oldSurfaces.Count > 0)
            {
                var postOob = _workerPostOob;
                _ = Task.Delay(300).ContinueWith(_ =>
                {
                    try
                    {
                        postOob?.Invoke(worker, [new Action(() =>
                        {
                            foreach (var surf in oldSurfaces)
                            {
                                try { surf.Dispose(); } catch { }
                            }
                            if (oldTheme != IntPtr.Zero)
                            {
                                try { wl_cursor_theme_destroy(oldTheme); } catch { }
                            }
                        })]);
                    }
                    catch { }
                });
            }

            EnsureWaylandAnimationTimer();
        }
        catch
        {
            // Keep Avalonia's existing cursor intact if anything unexpected occurs.
        }
    }

    private static void CommitWaylandSurfaceFrame(object surface, WaylandCursorFrame frame)
    {
        var t = surface.GetType();
        t.GetMethod("Attach", AnyMember, null, [frame.Buffer.GetType(), typeof(int), typeof(int)], null)
            ?.Invoke(surface, [frame.Buffer, 0, 0]);
        var damageBuf = t.GetMethod("DamageBuffer", AnyMember, null, [typeof(int), typeof(int), typeof(int), typeof(int)], null);
        if (damageBuf is not null)
            damageBuf.Invoke(surface, [0, 0, frame.Width, frame.Height]);
        else
            t.GetMethod("Damage", AnyMember, null, [typeof(int), typeof(int), typeof(int), typeof(int)], null)
                ?.Invoke(surface, [0, 0, frame.Width, frame.Height]);
        t.GetMethod("Commit", AnyMember, null, Type.EmptyTypes, null)?.Invoke(surface, null);
    }

    private static void FlushWaylandDisplay(object display)
    {
        try { display.GetType().GetMethod("Flush", AnyMember, null, Type.EmptyTypes, null)?.Invoke(display, null); }
        catch { }
    }

    private static void RefreshWaylandPointerCursors(object? inputDispatcher)
    {
        if (inputDispatcher is null) return;
        if (inputDispatcher.GetType().GetField("_seats", AnyMember)?.GetValue(inputDispatcher) is not IDictionary seats) return;
        foreach (DictionaryEntry seatEntry in seats)
        {
            var seat = seatEntry.Value;
            if (seat is null) continue;
            var pointerHandler = seat.GetType().GetField("_pointerHandler", AnyMember)?.GetValue(seat);
            if (pointerHandler is null) continue;
            var focusedSurface = pointerHandler.GetType().GetField("_focusedSurface", AnyMember)?.GetValue(pointerHandler);
            if (focusedSurface is null) continue;
            pointerHandler.GetType().GetMethod("UpdateCursor", AnyMember, null, Type.EmptyTypes, null)
                ?.Invoke(pointerHandler, null);
        }
    }

    private static void EnsureWaylandAnimationTimer()
    {
        lock (Sync)
        {
            if (!_hasAnimatedWaylandCursors)
            {
                _animationTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            _animationTimer ??= new Timer(_ => ScheduleWaylandAnimationTick(), null, Timeout.Infinite, Timeout.Infinite);
            if (!_animationTickScheduled)
            {
                _animationTickScheduled = true;
                _animationTimer.Change(120, Timeout.Infinite);
            }
        }
    }

    private static void ScheduleWaylandAnimationTick()
    {
        var worker = _waylandWorker;
        var post = _workerPostWithCommit;
        if (worker is null || post is null || !_hasAnimatedWaylandCursors)
        {
            lock (Sync) { _animationTickScheduled = false; }
            return;
        }
        try
        {
            post.Invoke(worker, [new Action(() => TickWaylandAnimationOnWorker(worker))]);
        }
        catch
        {
            lock (Sync) { _animationTickScheduled = false; }
        }
    }

    private static void TickWaylandAnimationOnWorker(object worker)
    {
        var nextDelayMs = 250;
        try
        {
            if (!_hasAnimatedWaylandCursors)
            {
                lock (Sync) { _animationTickScheduled = false; }
                return;
            }

            var globals = worker.GetType().GetField("_globals", AnyMember)?.GetValue(worker);
            var inputDispatcher = globals?.GetType().GetProperty("InputDispatcher", AnyMember)?.GetValue(globals);
            var cursorManager = globals?.GetType().GetProperty("CursorManager", AnyMember)?.GetValue(globals);
            var connection = globals?.GetType().GetProperty("Connection", AnyMember)?.GetValue(globals);
            var display = connection?.GetType().GetProperty("Display", AnyMember)?.GetValue(connection);
            if (inputDispatcher is null || cursorManager is null || display is null)
            {
                RescheduleAnimationTimer(300);
                return;
            }

            if (inputDispatcher.GetType().GetField("_seats", AnyMember)?.GetValue(inputDispatcher) is not IDictionary seats)
            {
                RescheduleAnimationTimer(300);
                return;
            }

            var anyCommitted = false;
            var cursorEntryType = cursorManager.GetType().GetNestedType("CursorEntry", AnyMember);
            var cursorsDict = cursorManager.GetType().GetField("_cursors", AnyMember)?.GetValue(cursorManager) as IDictionary;

            foreach (DictionaryEntry seatEntry in seats)
            {
                var seat = seatEntry.Value;
                if (seat is null) continue;
                var ph = seat.GetType().GetField("_pointerHandler", AnyMember)?.GetValue(seat);
                if (ph is null) continue;
                var focusedSurface = ph.GetType().GetField("_focusedSurface", AnyMember)?.GetValue(ph);
                if (focusedSurface is null) continue;

                var currentCursor = focusedSurface.GetType().GetProperty("CurrentCursor", AnyMember)?.GetValue(focusedSurface);
                StandardCursorType activeType;
                if (currentCursor is null)
                {
                    activeType = StandardCursorType.Arrow;
                }
                else if (currentCursor.GetType().Name == "WaylandStandardCursor")
                {
                    var ctField = currentCursor.GetType().GetFields(AnyMember)
                        .FirstOrDefault(f => f.FieldType == typeof(StandardCursorType));
                    if (ctField?.GetValue(currentCursor) is not StandardCursorType parsed) continue;
                    activeType = parsed;
                }
                else
                {
                    continue; // Custom bitmap cursor — leave untouched.
                }

                if (!WaylandCursors.TryGetValue(activeType, out var anim) || anim.Frames.Length <= 1) continue;

                var prev = anim.Frames[anim.CurrentIndex];
                anim.CurrentIndex = (anim.CurrentIndex + 1) % anim.Frames.Length;
                var next = anim.Frames[anim.CurrentIndex];

                CommitWaylandSurfaceFrame(anim.Surface, next);
                anyCommitted = true;

                if ((next.HotX != prev.HotX || next.HotY != prev.HotY) &&
                    cursorEntryType is not null && cursorsDict is not null)
                {
                    cursorsDict[activeType] = Activator.CreateInstance(cursorEntryType, anim.Surface, next.Buffer, next.HotX, next.HotY);
                    ph.GetType().GetMethod("UpdateCursor", AnyMember, null, Type.EmptyTypes, null)?.Invoke(ph, null);
                }

                var frameDelay = next.DelayMs > 0 ? next.DelayMs : 120;
                nextDelayMs = Math.Clamp(frameDelay, 33, 1000);
            }

            if (anyCommitted)
                FlushWaylandDisplay(display);
        }
        catch { }

        RescheduleAnimationTimer(nextDelayMs);
    }

    private static void RescheduleAnimationTimer(int delayMs)
    {
        lock (Sync)
        {
            if (!_hasAnimatedWaylandCursors || _animationTimer is null)
            {
                _animationTickScheduled = false;
                return;
            }
            _animationTickScheduled = true;
            _animationTimer.Change(delayMs, Timeout.Infinite);
        }
    }

    // =========================================================================
    // X11 / XWayland (Avalonia.X11) live cursor reload via libXcursor
    // =========================================================================

    [DllImport("libXcursor.so.1", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int XcursorSetTheme(IntPtr display, string? theme);

    [DllImport("libXcursor.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int XcursorSetDefaultSize(IntPtr display, int size);

    [DllImport("libX11.so.6", CallingConvention = CallingConvention.Cdecl)]
    private static extern int XDefineCursor(IntPtr display, IntPtr window, IntPtr cursor);

    [DllImport("libX11.so.6", CallingConvention = CallingConvention.Cdecl)]
    private static extern int XFlush(IntPtr display);

    private static bool TryAttachX11(ICursorFactory factory)
    {
        try
        {
            var factoryType = factory.GetType();
            var displayField = factoryType.GetField("_display", AnyMember);
            var cursorsField = factoryType.GetField("_cursors", AnyMember);
            if (displayField is null || cursorsField is null) return false;

            _reloadHandler = () => ReloadX11(factory, factoryType, displayField, cursorsField);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ReloadX11(ICursorFactory factory, Type factoryType, FieldInfo displayField, FieldInfo cursorsField)
    {
        try
        {
            if (displayField.GetValue(factory) is not IntPtr display || display == IntPtr.Zero) return;
            var (theme, size) = ReadConfiguredCursor();
            XcursorSetTheme(display, theme);
            XcursorSetDefaultSize(display, size);

            if (cursorsField.GetValue(factory) is IDictionary cursorsDict)
                cursorsDict.Clear();

            var noDropField = factoryType.GetField("<DragNoDropCursorHandle>k__BackingField", AnyMember);
            noDropField?.SetValue(factory, IntPtr.Zero);

            // Re-apply the default arrow cursor to open X11 windows so they pick up the new theme immediately.
            var getHandle = factoryType.GetMethod("GetCursorHandle", AnyMember, null, [typeof(StandardCursorType)], null);
            var arrowHandle = getHandle?.Invoke(factory, [StandardCursorType.Arrow]) is IntPtr h ? h : IntPtr.Zero;
            if (arrowHandle != IntPtr.Zero)
            {
                var x11PlatformType = factoryType.Assembly.GetType("Avalonia.X11.AvaloniaX11Platform");
                var platform = x11PlatformType is not null
                    ? ResolvePlatformService(x11PlatformType)
                    : null;
                if (platform is not null &&
                    x11PlatformType?.GetField("<Windows>k__BackingField", AnyMember)?.GetValue(platform) is IDictionary windows)
                {
                    foreach (DictionaryEntry entry in windows)
                    {
                        if (entry.Key is IntPtr xid && xid != IntPtr.Zero)
                            XDefineCursor(display, xid, arrowHandle);
                    }
                }
            }

            XFlush(display);
        }
        catch { }
    }
}
