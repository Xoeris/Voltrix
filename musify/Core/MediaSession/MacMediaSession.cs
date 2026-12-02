using System.Runtime.InteropServices;

namespace Musify.Core.MediaSession;

/// <summary>
/// macOS Now Playing (Control Center, the menu-bar widget, the lock screen) and the keyboard's media keys, through
/// MediaPlayer.framework's MPNowPlayingInfoCenter and MPRemoteCommandCenter. .NET has no bindings for it without
/// the macOS workload, so this talks to the Objective-C runtime directly. Must be used on the main (UI) thread.
/// </summary>
internal sealed unsafe class MacMediaSession : IMediaSession
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, IntPtr extraBytes);
    [DllImport(ObjC)] private static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(ObjC)] private static extern bool class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, string types);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendDouble(IntPtr target, IntPtr sel, double a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendBool(IntPtr target, IntPtr sel, [MarshalAs(UnmanagedType.I1)] bool a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendULong(IntPtr target, IntPtr sel, nuint a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern double SendReturnDouble(IntPtr target, IntPtr sel);

    private static IntPtr Sel(string name) => sel_registerName(name);

    // One target object receives every remote command; the selector says which command it was.
    private static MacMediaSession? _current;
    private static IntPtr _targetClass;
    private static readonly IntPtr SelPlay = Sel("musifyPlay:"), SelPause = Sel("musifyPause:"), SelToggle = Sel("musifyToggle:"), SelStop = Sel("musifyStop:"),
        SelNext = Sel("musifyNext:"), SelPrevious = Sel("musifyPrevious:"), SelSeek = Sel("musifySeek:");

    private readonly MediaCommands _commands;
    private readonly IntPtr _framework, _infoCenter, _commandCenter, _target;
    private readonly IntPtr _keyTitle, _keyArtist, _keyAlbum, _keyDuration, _keyElapsed, _keyRate;
    private readonly List<IntPtr> _registeredCommands = new();
    private MediaState _state = new(null, false, 0, 0);

    public MacMediaSession(MediaCommands commands)
    {
        _commands = commands;
        _framework = NativeLibrary.Load("/System/Library/Frameworks/MediaPlayer.framework/MediaPlayer");
        _infoCenter = Send(objc_getClass("MPNowPlayingInfoCenter"), Sel("defaultCenter"));
        _commandCenter = Send(objc_getClass("MPRemoteCommandCenter"), Sel("sharedCommandCenter"));
        if (_infoCenter == IntPtr.Zero || _commandCenter == IntPtr.Zero) throw new PlatformNotSupportedException("MediaPlayer.framework unavailable");

        _keyTitle = Key("MPMediaItemPropertyTitle");
        _keyArtist = Key("MPMediaItemPropertyArtist");
        _keyAlbum = Key("MPMediaItemPropertyAlbumTitle");
        _keyDuration = Key("MPMediaItemPropertyPlaybackDuration");
        _keyElapsed = Key("MPNowPlayingInfoPropertyElapsedPlaybackTime");
        _keyRate = Key("MPNowPlayingInfoPropertyPlaybackRate");

        _current = this;
        _target = Send(Send(TargetClass(), Sel("alloc")), Sel("init"));
        Register("playCommand", SelPlay);
        Register("pauseCommand", SelPause);
        Register("togglePlayPauseCommand", SelToggle);
        Register("stopCommand", SelStop);
        Register("nextTrackCommand", SelNext);
        Register("previousTrackCommand", SelPrevious);
        Register("changePlaybackPositionCommand", SelSeek);
    }

    // The framework exports its dictionary keys as global NSString* variables.
    private IntPtr Key(string symbol) => Marshal.ReadIntPtr(NativeLibrary.GetExport(_framework, symbol));

    private static IntPtr TargetClass()
    {
        if (_targetClass != IntPtr.Zero) return _targetClass;
        var cls = objc_allocateClassPair(objc_getClass("NSObject"), "MusifyRemoteCommandTarget", IntPtr.Zero);
        if (cls == IntPtr.Zero) return _targetClass = objc_getClass("MusifyRemoteCommandTarget"); // already registered
        var imp = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, nint>)&OnCommand;
        // "q@:@" = returns NSInteger (MPRemoteCommandHandlerStatus), takes self, _cmd and the event object.
        foreach (var sel in new[] { SelPlay, SelPause, SelToggle, SelStop, SelNext, SelPrevious, SelSeek }) class_addMethod(cls, sel, imp, "q@:@");
        objc_registerClassPair(cls);
        return _targetClass = cls;
    }

    private void Register(string commandName, IntPtr action)
    {
        var command = Send(_commandCenter, Sel(commandName));
        if (command == IntPtr.Zero) return;
        Send(command, Sel("addTarget:action:"), _target, action);
        SendBool(command, Sel("setEnabled:"), true);
        _registeredCommands.Add(command);
    }

    [UnmanagedCallersOnly]
    private static nint OnCommand(IntPtr self, IntPtr sel, IntPtr ev)
    {
        const nint Success = 0, Failed = 200;
        var session = _current;
        if (session == null) return Failed;
        try
        {
            var c = session._commands;
            if (sel == SelPlay) c.Play();
            else if (sel == SelPause) c.Pause();
            else if (sel == SelToggle) c.PlayPause();
            else if (sel == SelStop) c.Stop();
            else if (sel == SelNext) c.Next();
            else if (sel == SelPrevious) c.Previous();
            else if (sel == SelSeek) c.SeekTo((long)(SendReturnDouble(ev, Sel("positionTime")) * 1000));
            return Success;
        }
        catch { return Failed; }
    }

    public void Update(MediaState state)
    {
        _state = state;
        Publish(state.PositionMs);
    }

    public void Seeked(long positionMs) => Publish(positionMs);

    // macOS moves the seek bar itself from the elapsed time and rate, so the once-a-second tick isn't needed.
    public void Tick(long positionMs) { }

    private void Publish(long positionMs)
    {
        var s = _state;
        if (s.Track is not { } t)
        {
            Send(_infoCenter, Sel("setNowPlayingInfo:"), IntPtr.Zero);
            SendULong(_infoCenter, Sel("setPlaybackState:"), 3); // stopped
            return;
        }
        var info = Send(objc_getClass("NSMutableDictionary"), Sel("dictionary"));
        Put(info, _keyTitle, NSString(t.Title));
        Put(info, _keyArtist, NSString(t.Artist));
        Put(info, _keyAlbum, NSString(t.Album));
        if (s.DurationMs > 0) Put(info, _keyDuration, NSNumber(s.DurationMs / 1000.0));
        Put(info, _keyElapsed, NSNumber(positionMs / 1000.0));
        Put(info, _keyRate, NSNumber(s.IsPlaying ? 1.0 : 0.0));
        Send(_infoCenter, Sel("setNowPlayingInfo:"), info);
        SendULong(_infoCenter, Sel("setPlaybackState:"), s.IsPlaying ? 1u : 2u); // playing / paused
    }

    private static void Put(IntPtr dict, IntPtr key, IntPtr value)
    {
        if (key != IntPtr.Zero && value != IntPtr.Zero) Send(dict, Sel("setObject:forKey:"), value, key);
    }

    private static IntPtr NSNumber(double value) => SendDouble(objc_getClass("NSNumber"), Sel("numberWithDouble:"), value);

    private static IntPtr NSString(string? value)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(value ?? "");
        try { return Send(objc_getClass("NSString"), Sel("stringWithUTF8String:"), utf8); }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    public void Dispose()
    {
        foreach (var command in _registeredCommands) Send(command, Sel("removeTarget:"), _target);
        Send(_infoCenter, Sel("setNowPlayingInfo:"), IntPtr.Zero);
        SendULong(_infoCenter, Sel("setPlaybackState:"), 3);
        _current = null;
    }
}
