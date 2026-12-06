using System.Text;
using Tmds.DBus.Protocol;

namespace Musify.Core.MediaSession;

/// <summary>
/// MPRIS (org.mpris.MediaPlayer2) on the D-Bus session bus: GNOME's and KDE's media widgets, the lock screen,
/// playerctl and the keyboard's media keys all drive Musify through it. Uses Tmds.DBus.Protocol, which Avalonia
/// already ships for its own Linux integration. Spec: https://specifications.freedesktop.org/mpris-spec/latest/
/// </summary>
internal sealed class MprisMediaSession : IMediaSession, IPathMethodHandler
{
    private const string ObjectPath = "/org/mpris/MediaPlayer2";
    private const string RootIface = "org.mpris.MediaPlayer2";
    private const string PlayerIface = "org.mpris.MediaPlayer2.Player";
    private const string PropsIface = "org.freedesktop.DBus.Properties";
    private const string NoTrack = "/org/mpris/MediaPlayer2/TrackList/NoTrack";

    private readonly MediaCommands _commands;
    private readonly Func<long> _position;
    private readonly DBusConnection _bus;
    private volatile MediaState _state = new(null, false, 0, 0);

    public MprisMediaSession(MediaCommands commands, Func<long> position)
    {
        _commands = commands;
        _position = position;
        _bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("No D-Bus session bus."));
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            await _bus.ConnectAsync();
            _bus.AddMethodHandler(this);
            // The instance suffix keeps a second copy of Musify from failing to register.
            await _bus.RequestNameAsync($"org.mpris.MediaPlayer2.musify.instance{Environment.ProcessId}", RequestNameOptions.Default);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Musify] MPRIS unavailable: " + ex.Message); }
    }

    // ── State pushed from Musify ───────────────────────────────────────────

    public void Update(MediaState state)
    {
        var old = _state;
        _state = state;
        var changed = new Dictionary<string, VariantValue>();
        if (!ReferenceEquals(old.Track, state.Track) || old.DurationMs != state.DurationMs) changed["Metadata"] = Metadata(state);
        if (old.IsPlaying != state.IsPlaying || (old.Track == null) != (state.Track == null)) changed["PlaybackStatus"] = Status(state);
        if ((old.Track == null) != (state.Track == null))
        {
            bool has = state.Track != null;
            changed["CanPlay"] = has; changed["CanPause"] = has; changed["CanSeek"] = has;
            changed["CanGoNext"] = has; changed["CanGoPrevious"] = has;
        }
        if (changed.Count > 0) EmitPropertiesChanged(changed);
    }

    // Position is not sent through PropertiesChanged (the spec forbids it); clients interpolate and listen for Seeked.
    public void Seeked(long positionMs)
    {
        try
        {
            using var w = _bus.GetMessageWriter();
            w.WriteSignalHeader(null, ObjectPath, PlayerIface, "Seeked", "x");
            w.WriteInt64(positionMs * 1000);
            _bus.TrySendMessage(w.CreateMessage());
        }
        catch { }
    }

    private void EmitPropertiesChanged(Dictionary<string, VariantValue> changed)
    {
        try
        {
            using var w = _bus.GetMessageWriter();
            w.WriteSignalHeader(null, ObjectPath, PropsIface, "PropertiesChanged", "sa{sv}as");
            w.WriteString(PlayerIface);
            w.WriteDictionary(changed);
            w.WriteArray(System.Array.Empty<string>());
            _bus.TrySendMessage(w.CreateMessage());
        }
        catch { }
    }

    private static VariantValue Status(MediaState s) => s.Track == null ? "Stopped" : s.IsPlaying ? "Playing" : "Paused";

    private static VariantValue Metadata(MediaState s)
    {
        var d = new Dict<string, VariantValue>();
        if (s.Track is not { } t)
        {
            d.Add("mpris:trackid", new ObjectPath(NoTrack));
            return d;
        }
        d.Add("mpris:trackid", new ObjectPath("/org/musify/track/" + TrackKey(t.Path)));
        d.Add("xesam:title", t.Title ?? "");
        d.Add("xesam:artist", VariantValue.Array(new[] { t.Artist ?? "" }));
        d.Add("xesam:album", t.Album ?? "");
        d.Add("xesam:url", new Uri(Path.GetFullPath(t.Path)).AbsoluteUri);
        if (s.DurationMs > 0) d.Add("mpris:length", s.DurationMs * 1000);
        if (!string.IsNullOrEmpty(t.AlbumArt) && File.Exists(t.AlbumArt)) d.Add("mpris:artUrl", new Uri(Path.GetFullPath(t.AlbumArt)).AbsoluteUri);
        return d;
    }

    // D-Bus object paths allow only [A-Za-z0-9_].
    private static string TrackKey(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(path)));

    private Dictionary<string, VariantValue> Properties(string iface)
    {
        var s = _state;
        bool has = s.Track != null;
        if (iface == RootIface)
            return new()
            {
                ["CanQuit"] = false,
                ["CanRaise"] = false,
                ["HasTrackList"] = false,
                ["Identity"] = "Musify",
                ["DesktopEntry"] = "musify",
                ["SupportedUriSchemes"] = VariantValue.Array(new[] { "file" }),
                ["SupportedMimeTypes"] = VariantValue.Array(new[] { "audio/mpeg", "audio/flac", "audio/ogg", "audio/mp4", "audio/x-wav" }),
            };
        if (iface == PlayerIface)
            return new()
            {
                ["PlaybackStatus"] = Status(s),
                ["LoopStatus"] = "None",
                ["Rate"] = 1.0,
                ["Shuffle"] = false,
                ["Metadata"] = Metadata(s),
                ["Volume"] = 1.0,
                ["Position"] = _position() * 1000,
                ["MinimumRate"] = 1.0,
                ["MaximumRate"] = 1.0,
                ["CanGoNext"] = has,
                ["CanGoPrevious"] = has,
                ["CanPlay"] = has,
                ["CanPause"] = has,
                ["CanSeek"] = has,
                ["CanControl"] = true,
            };
        return new();
    }

    // ── Calls from the desktop ─────────────────────────────────────────────

    string IPathMethodHandler.Path => ObjectPath;
    bool IPathMethodHandler.HandlesChildPaths => false;

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        string iface = request.InterfaceAsString ?? "";
        string member = request.MemberAsString ?? "";

        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new[] { IntrospectXml }, (ReadOnlySpan<string>)System.Array.Empty<string>());
            return default;
        }

        if (iface == PropsIface)
        {
            var reader = request.GetBodyReader();
            switch (member)
            {
                case "Get":
                {
                    string target = reader.ReadString(), name = reader.ReadString();
                    if (!Properties(target).TryGetValue(name, out var value))
                    {
                        context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", $"No property {name}");
                        return default;
                    }
                    using var w = context.CreateReplyWriter("v");
                    w.WriteVariant(value);
                    context.Reply(w.CreateMessage());
                    return default;
                }
                case "GetAll":
                {
                    string target = reader.ReadString();
                    using var w = context.CreateReplyWriter("a{sv}");
                    w.WriteDictionary(Properties(target));
                    context.Reply(w.CreateMessage());
                    return default;
                }
                case "Set": // Volume, Rate, Shuffle and LoopStatus are read-only here; ignore politely.
                    ReplyEmpty(context);
                    return default;
            }
        }
        else if (iface == RootIface && member is "Raise" or "Quit")
        {
            ReplyEmpty(context);
            return default;
        }
        else if (iface == PlayerIface)
        {
            switch (member)
            {
                case "Play": _commands.Play(); break;
                case "Pause": _commands.Pause(); break;
                case "Stop": _commands.Stop(); break;
                case "PlayPause": _commands.PlayPause(); break;
                case "Next": _commands.Next(); break;
                case "Previous": _commands.Previous(); break;
                case "Seek": // offset in microseconds from the current position
                    _commands.SeekTo(Math.Max(0, _position() + request.GetBodyReader().ReadInt64() / 1000));
                    break;
                case "SetPosition": // (track id, absolute microseconds); ignored if the track changed meanwhile
                {
                    var reader = request.GetBodyReader();
                    reader.ReadObjectPathAsString();
                    _commands.SeekTo(reader.ReadInt64() / 1000);
                    break;
                }
                case "OpenUri": break;
                default: context.ReplyUnknownMethodError(); return default;
            }
            ReplyEmpty(context);
            return default;
        }

        context.ReplyUnknownMethodError();
        return default;
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) return;
        using var w = context.CreateReplyWriter(null!);
        context.Reply(w.CreateMessage());
    }

    private static readonly ReadOnlyMemory<byte> IntrospectXml = Encoding.UTF8.GetBytes("""
        <interface name="org.mpris.MediaPlayer2">
          <method name="Raise"/><method name="Quit"/>
          <property name="CanQuit" type="b" access="read"/><property name="CanRaise" type="b" access="read"/>
          <property name="HasTrackList" type="b" access="read"/><property name="Identity" type="s" access="read"/>
          <property name="DesktopEntry" type="s" access="read"/>
          <property name="SupportedUriSchemes" type="as" access="read"/><property name="SupportedMimeTypes" type="as" access="read"/>
        </interface>
        <interface name="org.mpris.MediaPlayer2.Player">
          <method name="Next"/><method name="Previous"/><method name="Pause"/><method name="PlayPause"/>
          <method name="Stop"/><method name="Play"/>
          <method name="Seek"><arg name="Offset" type="x" direction="in"/></method>
          <method name="SetPosition"><arg name="TrackId" type="o" direction="in"/><arg name="Position" type="x" direction="in"/></method>
          <method name="OpenUri"><arg name="Uri" type="s" direction="in"/></method>
          <signal name="Seeked"><arg name="Position" type="x"/></signal>
          <property name="PlaybackStatus" type="s" access="read"/><property name="LoopStatus" type="s" access="readwrite"/>
          <property name="Rate" type="d" access="readwrite"/><property name="Shuffle" type="b" access="readwrite"/>
          <property name="Metadata" type="a{sv}" access="read"/><property name="Volume" type="d" access="readwrite"/>
          <property name="Position" type="x" access="read"/>
          <property name="MinimumRate" type="d" access="read"/><property name="MaximumRate" type="d" access="read"/>
          <property name="CanGoNext" type="b" access="read"/><property name="CanGoPrevious" type="b" access="read"/>
          <property name="CanPlay" type="b" access="read"/><property name="CanPause" type="b" access="read"/>
          <property name="CanSeek" type="b" access="read"/><property name="CanControl" type="b" access="read"/>
        </interface>
        """);

    public void Dispose()
    {
        try { _bus.Dispose(); } catch { }
    }
}
