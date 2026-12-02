using Tmds.DBus.Protocol;

namespace VoltDsk;

internal sealed record DesktopNotification(uint Id, string AppName, string AppIcon, string Summary, string Body, DateTime ReceivedAt, string[]? Actions = null);

/// <summary>Owns org.freedesktop.Notifications on the Voltrix session bus.</summary>
internal sealed class NotificationServer : IDisposable, IPathMethodHandler
{
    private const string BusName = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";
    private const string Interface = "org.freedesktop.Notifications";
    private readonly DBusConnection _bus;
    private readonly Action<DesktopNotification> _received;
    private int _nextId;

    public NotificationServer(Action<DesktopNotification> received)
    {
        _received = received;
        _bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("No session D-Bus address."));
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            await _bus.ConnectAsync();
            _bus.AddMethodHandler(this);
            await _bus.RequestNameAsync(BusName, RequestNameOptions.Default);
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine("[Voltrix] Could not own the desktop notification bus name: " + error.Message);
        }
    }

    string IPathMethodHandler.Path => ObjectPath;
    bool IPathMethodHandler.HandlesChildPaths => false;

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new[] { IntrospectXml }, (ReadOnlySpan<string>)Array.Empty<string>());
            return default;
        }
        if (request.InterfaceAsString != Interface)
        {
            context.ReplyUnknownMethodError();
            return default;
        }

        var reader = request.GetBodyReader();
        switch (request.MemberAsString)
        {
            case "GetCapabilities":
                using (var writer = context.CreateReplyWriter("as"))
                {
                    writer.WriteArray(new[] { "body", "body-markup", "persistence" });
                    context.Reply(writer.CreateMessage());
                }
                return default;
            case "GetServerInformation":
                using (var writer = context.CreateReplyWriter("ssss"))
                {
                    writer.WriteString("Voltrix");
                    writer.WriteString("Voltrix");
                    writer.WriteString("1.0");
                    writer.WriteString("1.2");
                    context.Reply(writer.CreateMessage());
                }
                return default;
            case "Notify":
            {
                var app = reader.ReadString();
                var replacesId = reader.ReadUInt32();
                var icon = reader.ReadString();
                var summary = reader.ReadString();
                var body = reader.ReadString();
                var actions = reader.ReadArrayOfString();
                _ = reader.ReadDictionaryOfStringToVariantValue(); // hints
                _ = reader.ReadInt32(); // expiration timeout
                var id = replacesId == 0 ? (uint)Interlocked.Increment(ref _nextId) : replacesId;
                _received(new DesktopNotification(id, app, icon, summary, body, DateTime.Now, actions));
                using var writer = context.CreateReplyWriter("u");
                writer.WriteUInt32(id);
                context.Reply(writer.CreateMessage());
                return default;
            }
            case "CloseNotification":
            {
                var id = reader.ReadUInt32();
                EmitClosed(id, 3); // dismissed by user
                ReplyEmpty(context);
                return default;
            }
            default:
                context.ReplyUnknownMethodError();
                return default;
        }
    }

    public void EmitActionInvoked(uint id, string actionKey)
    {
        try
        {
            using var writer = _bus.GetMessageWriter();
            writer.WriteSignalHeader(null, ObjectPath, Interface, "ActionInvoked", "us");
            writer.WriteUInt32(id);
            writer.WriteString(actionKey);
            _bus.TrySendMessage(writer.CreateMessage());
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine("[Voltrix] ActionInvoked signal failed: " + error.Message); }
    }

    public void EmitClosed(uint id, uint reason)
    {
        try
        {
            using var writer = _bus.GetMessageWriter();
            writer.WriteSignalHeader(null, ObjectPath, Interface, "NotificationClosed", "uu");
            writer.WriteUInt32(id);
            writer.WriteUInt32(reason);
            _bus.TrySendMessage(writer.CreateMessage());
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine("[Voltrix] NotificationClosed signal failed: " + error.Message); }
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) return;
        using var writer = context.CreateReplyWriter(null!);
        context.Reply(writer.CreateMessage());
    }

    private static readonly ReadOnlyMemory<byte> IntrospectXml = System.Text.Encoding.UTF8.GetBytes("""
        <interface name="org.freedesktop.Notifications">
          <method name="GetCapabilities"><arg direction="out" type="as"/></method>
          <method name="Notify"><arg direction="in" type="s"/><arg direction="in" type="u"/><arg direction="in" type="s"/><arg direction="in" type="s"/><arg direction="in" type="s"/><arg direction="in" type="as"/><arg direction="in" type="a{sv}"/><arg direction="in" type="i"/><arg direction="out" type="u"/></method>
          <method name="CloseNotification"><arg direction="in" type="u"/></method>
          <method name="GetServerInformation"><arg direction="out" type="s"/><arg direction="out" type="s"/><arg direction="out" type="s"/><arg direction="out" type="s"/></method>
          <signal name="NotificationClosed"><arg type="u"/><arg type="u"/></signal>
          <signal name="ActionInvoked"><arg type="u"/><arg type="s"/></signal>
        </interface>
        """);

    public void Dispose()
    {
        try { _bus.Dispose(); } catch { }
    }
}
