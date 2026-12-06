using Tmds.DBus.Protocol;

namespace VoltKey;

/// <summary>
/// The freedesktop.org Secret Service (org.freedesktop.secrets), which libsecret, Chromium, Electron and most Linux programs use
/// to keep passwords and tokens. One collection, "login" (also the "default" alias), backed by <see cref="Vault"/>, always
/// unlocked: there is nothing to unlock and no prompt. Sessions use the "plain" algorithm; the bus is the user's own session bus.
/// </summary>
internal sealed class SecretService : IPathMethodHandler, IDisposable
{
    public const string BusName = "org.freedesktop.secrets";
    private const string Root = "/org/freedesktop/secrets";
    private const string CollectionPath = Root + "/collection/login";
    private const string AliasPrefix = Root + "/aliases/";
    private const string SessionPrefix = Root + "/session/";
    private const string NoPrompt = "/";

    private const string ServiceInterface = "org.freedesktop.Secret.Service";
    private const string CollectionInterface = "org.freedesktop.Secret.Collection";
    private const string ItemInterface = "org.freedesktop.Secret.Item";
    private const string SessionInterface = "org.freedesktop.Secret.Session";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    private readonly Vault _vault;
    private readonly DBusConnection _bus;
    private readonly HashSet<string> _sessions = [];
    private readonly object _lock = new();
    private int _nextSession;
    private readonly TaskCompletionSource _ready = new();

    public SecretService(Vault vault)
    {
        _vault = vault;
        _bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("There is no session D-Bus address."));
    }

    /// <summary>Connects and takes the bus name. Fails (with a message) when another keyring already owns it.</summary>
    public async Task StartAsync()
    {
        await _bus.ConnectAsync();
        _bus.AddMethodHandler(this);
        try
        {
            await _bus.RequestNameAsync(BusName, RequestNameOptions.None);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new InvalidOperationException($"{BusName} could not be taken; another keyring (KDE Wallet, gnome-keyring ...) probably owns it ({error.Message}).");
        }
        _ready.TrySetResult();
    }

    public Task Ready => _ready.Task;

    string IPathMethodHandler.Path => Root;
    bool IPathMethodHandler.HandlesChildPaths => true;

    // ------------------------------------------------------------------------------------------------ routing

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        try
        {
            Dispatch(context);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("voltkey: " + error.Message);
            if (!context.NoReplyExpected) context.ReplyError("org.freedesktop.DBus.Error.Failed", error.Message);
        }
        return default;
    }

    private enum Kind { None, Service, Collection, Item, Session }

    private (Kind Kind, string Id) Resolve(string path)
    {
        if (path == Root) return (Kind.Service, "");
        if (path == CollectionPath || path == AliasPrefix + "default" || path == AliasPrefix + "login") return (Kind.Collection, "");
        foreach (var prefix in new[] { CollectionPath + "/", AliasPrefix + "default/", AliasPrefix + "login/" })
            if (path.StartsWith(prefix, StringComparison.Ordinal)) return (Kind.Item, path[prefix.Length..]);
        if (path.StartsWith(SessionPrefix, StringComparison.Ordinal)) return (Kind.Session, path);
        return (Kind.None, "");
    }

    private static string ItemPath(SecretItem item) => $"{CollectionPath}/{item.Id}";

    private void Dispatch(MethodContext context)
    {
        var request = context.Request;
        var (kind, id) = Resolve(request.PathAsString ?? "");
        if (kind == Kind.None) { context.ReplyError("org.freedesktop.DBus.Error.UnknownObject", "No such object."); return; }
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml([IntrospectionFor(kind)], (ReadOnlySpan<string>)Array.Empty<string>());
            return;
        }
        var interfaceName = request.InterfaceAsString;
        var member = request.MemberAsString;
        if (interfaceName == PropertiesInterface) { HandleProperties(context, kind, id, member!); return; }
        switch (kind)
        {
            case Kind.Service when interfaceName == ServiceInterface: HandleService(context, member!); return;
            case Kind.Collection when interfaceName == CollectionInterface: HandleCollection(context, member!); return;
            case Kind.Item when interfaceName == ItemInterface: HandleItem(context, id, member!); return;
            case Kind.Session when interfaceName == SessionInterface: HandleSession(context, id, member!); return;
        }
        context.ReplyUnknownMethodError();
    }

    // ------------------------------------------------------------------------------------------------ the service

    private void HandleService(MethodContext context, string member)
    {
        var reader = context.Request.GetBodyReader();
        switch (member)
        {
            case "OpenSession":
            {
                var algorithm = reader.ReadString();
                _ = reader.ReadVariantValue();
                if (algorithm != "plain")
                {
                    // libsecret tries an encrypted algorithm first and falls back to "plain" on this error.
                    context.ReplyError("org.freedesktop.DBus.Error.NotSupported", $"Only the plain algorithm is supported, not {algorithm}.");
                    return;
                }
                string path;
                lock (_lock) { path = SessionPrefix + "s" + ++_nextSession; _sessions.Add(path); }
                using var writer = context.CreateReplyWriter("vo");
                writer.WriteSignature("s");
                writer.WriteString("");
                writer.WriteObjectPath(path);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "CreateCollection":
            {
                // There is exactly one collection; asking for the default one returns it.
                using var writer = context.CreateReplyWriter("oo");
                writer.WriteObjectPath(CollectionPath);
                writer.WriteObjectPath(NoPrompt);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "SearchItems":
            {
                var found = _vault.Search(ReadStringDictionary(ref reader)).Select(ItemPath).ToArray();
                using var writer = context.CreateReplyWriter("aoao");
                WritePaths(writer, found);
                WritePaths(writer, []);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "Unlock":
            {
                var objects = ReadPaths(ref reader);
                using var writer = context.CreateReplyWriter("aoo");
                WritePaths(writer, objects);   // always unlocked
                writer.WriteObjectPath(NoPrompt);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "Lock":
            {
                _ = ReadPaths(ref reader);
                using var writer = context.CreateReplyWriter("aoo");
                WritePaths(writer, []);        // the keyring never locks
                writer.WriteObjectPath(NoPrompt);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "GetSecrets":
            {
                var items = ReadPaths(ref reader);
                var session = reader.ReadObjectPath().ToString();
                using var writer = context.CreateReplyWriter("a{o(oayays)}");
                var start = writer.WriteDictionaryStart();
                foreach (var path in items)
                {
                    var (kind, id) = Resolve(path);
                    if (kind != Kind.Item || _vault.Get(id) is not { } item) continue;
                    writer.WriteDictionaryEntryStart();
                    writer.WriteObjectPath(path);
                    WriteSecret(writer, session, item);
                }
                writer.WriteDictionaryEnd(start);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "ReadAlias":
            {
                var name = reader.ReadString();
                using var writer = context.CreateReplyWriter("o");
                writer.WriteObjectPath(name is "default" or "login" ? CollectionPath : NoPrompt);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "SetAlias":
                ReplyEmpty(context);
                return;
        }
        context.ReplyUnknownMethodError();
    }

    // ------------------------------------------------------------------------------------------------ the collection

    private void HandleCollection(MethodContext context, string member)
    {
        var reader = context.Request.GetBodyReader();
        switch (member)
        {
            case "SearchItems":
            {
                var found = _vault.Search(ReadStringDictionary(ref reader)).Select(ItemPath).ToArray();
                using var writer = context.CreateReplyWriter("ao");
                WritePaths(writer, found);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "CreateItem":
            {
                string label = "";
                var attributes = new Dictionary<string, string>();
                var properties = reader.ReadDictionaryOfStringToVariantValue();
                foreach (var pair in properties)
                {
                    if (pair.Key == ItemInterface + ".Label") label = pair.Value.GetString();
                    else if (pair.Key == ItemInterface + ".Attributes") attributes = ToStringDictionary(pair.Value);
                }
                var (_, value, contentType) = ReadSecret(ref reader);
                var replace = reader.ReadBool();
                var item = _vault.Create(label, attributes, value, contentType, replace);
                using var writer = context.CreateReplyWriter("oo");
                writer.WriteObjectPath(ItemPath(item));
                writer.WriteObjectPath(NoPrompt);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "Delete":
            {
                // The one collection cannot be removed.
                context.ReplyError("org.freedesktop.Secret.Error.IsLocked", "The login keyring cannot be deleted.");
                return;
            }
        }
        context.ReplyUnknownMethodError();
    }

    // ------------------------------------------------------------------------------------------------ items and sessions

    private void HandleItem(MethodContext context, string id, string member)
    {
        var reader = context.Request.GetBodyReader();
        var item = _vault.Get(id);
        if (item is null) { context.ReplyError("org.freedesktop.Secret.Error.NoSuchObject", "No such item."); return; }
        switch (member)
        {
            case "GetSecret":
            {
                var session = reader.ReadObjectPath().ToString();
                using var writer = context.CreateReplyWriter("(oayays)");
                WriteSecret(writer, session, item);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "SetSecret":
            {
                var (_, value, contentType) = ReadSecret(ref reader);
                _vault.Update(id, i => { i.Secret = value; i.ContentType = contentType; });
                ReplyEmpty(context);
                return;
            }
            case "Delete":
            {
                _vault.Delete(id);
                using var writer = context.CreateReplyWriter("o");
                writer.WriteObjectPath(NoPrompt);
                context.Reply(writer.CreateMessage());
                return;
            }
        }
        context.ReplyUnknownMethodError();
    }

    private void HandleSession(MethodContext context, string path, string member)
    {
        if (member != "Close") { context.ReplyUnknownMethodError(); return; }
        lock (_lock) _sessions.Remove(path);
        ReplyEmpty(context);
    }

    // ------------------------------------------------------------------------------------------------ properties

    private void HandleProperties(MethodContext context, Kind kind, string id, string member)
    {
        var reader = context.Request.GetBodyReader();
        switch (member)
        {
            case "Get":
            {
                var interfaceName = reader.ReadString();
                var name = reader.ReadString();
                using var writer = context.CreateReplyWriter("v");
                if (!WriteProperty(writer, kind, id, interfaceName, name))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", $"No property {name}.");
                    return;
                }
                context.Reply(writer.CreateMessage());
                return;
            }
            case "GetAll":
            {
                var interfaceName = reader.ReadString();
                using var writer = context.CreateReplyWriter("a{sv}");
                var start = writer.WriteDictionaryStart();
                foreach (var name in PropertyNames(kind, interfaceName))
                {
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString(name);
                    WriteProperty(writer, kind, id, interfaceName, name);
                }
                writer.WriteDictionaryEnd(start);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "Set":
            {
                var interfaceName = reader.ReadString();
                var name = reader.ReadString();
                var value = reader.ReadVariantValue();
                if (kind == Kind.Item && interfaceName == ItemInterface && name == "Label") _vault.Update(id, i => i.Label = value.GetString());
                else if (kind == Kind.Item && interfaceName == ItemInterface && name == "Attributes") _vault.Update(id, i => i.Attributes = ToStringDictionary(value));
                else if (kind == Kind.Collection && interfaceName == CollectionInterface && name == "Label") _vault.Label = value.GetString();
                else { context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", $"{name} cannot be set."); return; }
                ReplyEmpty(context);
                return;
            }
        }
        context.ReplyUnknownMethodError();
    }

    private static string[] PropertyNames(Kind kind, string interfaceName) => (kind, interfaceName) switch
    {
        (Kind.Service, ServiceInterface) => ["Collections"],
        (Kind.Collection, CollectionInterface) => ["Items", "Label", "Locked", "Created", "Modified"],
        (Kind.Item, ItemInterface) => ["Locked", "Attributes", "Label", "Created", "Modified"],
        _ => [],
    };

    /// <summary>Writes the value of a property as a D-Bus variant (its signature, then the value).</summary>
    private bool WriteProperty(MessageWriter writer, Kind kind, string id, string interfaceName, string name)
    {
        switch (kind, interfaceName, name)
        {
            case (Kind.Service, ServiceInterface, "Collections"):
                writer.WriteSignature("ao"); WritePaths(writer, [CollectionPath]); return true;
            case (Kind.Collection, CollectionInterface, "Items"):
                writer.WriteSignature("ao"); WritePaths(writer, _vault.Items.Select(ItemPath).ToArray()); return true;
            case (Kind.Collection, CollectionInterface, "Label"):
                writer.WriteSignature("s"); writer.WriteString(_vault.Label); return true;
            case (Kind.Collection, CollectionInterface, "Locked"):
                writer.WriteSignature("b"); writer.WriteBool(false); return true;
            case (Kind.Collection, CollectionInterface, "Created"):
                writer.WriteSignature("t"); writer.WriteUInt64(_vault.Created); return true;
            case (Kind.Collection, CollectionInterface, "Modified"):
                writer.WriteSignature("t"); writer.WriteUInt64(_vault.Modified); return true;
        }
        if (kind == Kind.Item && interfaceName == ItemInterface && _vault.Get(id) is { } item)
        {
            switch (name)
            {
                case "Locked": writer.WriteSignature("b"); writer.WriteBool(false); return true;
                case "Attributes": writer.WriteSignature("a{ss}"); WriteStringDictionary(writer, item.Attributes); return true;
                case "Label": writer.WriteSignature("s"); writer.WriteString(item.Label); return true;
                case "Created": writer.WriteSignature("t"); writer.WriteUInt64(item.Created); return true;
                case "Modified": writer.WriteSignature("t"); writer.WriteUInt64(item.Modified); return true;
            }
        }
        return false;
    }

    // ------------------------------------------------------------------------------------------------ wire helpers

    private static void WritePaths(MessageWriter writer, string[] paths)
    {
        var start = writer.WriteArrayStart(DBusType.ObjectPath);
        foreach (var path in paths) writer.WriteObjectPath(path);
        writer.WriteArrayEnd(start);
    }

    private static string[] ReadPaths(ref Reader reader)
    {
        var paths = new List<string>();
        var end = reader.ReadArrayStart(DBusType.ObjectPath);
        while (reader.HasNext(end)) paths.Add(reader.ReadObjectPath().ToString());
        return [.. paths];
    }

    private static void WriteStringDictionary(MessageWriter writer, IReadOnlyDictionary<string, string> values)
    {
        var start = writer.WriteDictionaryStart();
        foreach (var pair in values)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString(pair.Key);
            writer.WriteString(pair.Value);
        }
        writer.WriteDictionaryEnd(start);
    }

    private static Dictionary<string, string> ReadStringDictionary(ref Reader reader)
    {
        var values = new Dictionary<string, string>();
        var end = reader.ReadDictionaryStart();
        while (reader.HasNext(end)) { var key = reader.ReadString(); values[key] = reader.ReadString(); }
        return values;
    }

    private static Dictionary<string, string> ToStringDictionary(VariantValue value)
    {
        var result = new Dictionary<string, string>();
        for (var i = 0; i < value.Count; i++)
        {
            var entry = value.GetDictionaryEntry(i);
            result[entry.Key.GetString()] = entry.Value.GetString();
        }
        return result;
    }

    /// <summary>The secret as the struct (session, parameters, value, content type).</summary>
    private static void WriteSecret(MessageWriter writer, string session, SecretItem item)
    {
        writer.WriteStructureStart();
        writer.WriteObjectPath(session);
        writer.WriteArray(Array.Empty<byte>());
        writer.WriteArray(item.Secret);
        writer.WriteString(item.ContentType);
    }

    private static (string Session, byte[] Value, string ContentType) ReadSecret(ref Reader reader)
    {
        reader.AlignStruct();
        var session = reader.ReadObjectPath().ToString();
        _ = reader.ReadArrayOfByte();
        var value = reader.ReadArrayOfByte();
        var contentType = reader.ReadString();
        return (session, value, contentType);
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) return;
        using var writer = context.CreateReplyWriter(null!);
        context.Reply(writer.CreateMessage());
    }

    // ------------------------------------------------------------------------------------------------ introspection

    private static ReadOnlyMemory<byte> IntrospectionFor(Kind kind) => System.Text.Encoding.UTF8.GetBytes(kind switch
    {
        Kind.Service => """
            <interface name="org.freedesktop.Secret.Service">
              <method name="OpenSession"><arg direction="in" type="s"/><arg direction="in" type="v"/><arg direction="out" type="v"/><arg direction="out" type="o"/></method>
              <method name="CreateCollection"><arg direction="in" type="a{sv}"/><arg direction="in" type="s"/><arg direction="out" type="o"/><arg direction="out" type="o"/></method>
              <method name="SearchItems"><arg direction="in" type="a{ss}"/><arg direction="out" type="ao"/><arg direction="out" type="ao"/></method>
              <method name="Unlock"><arg direction="in" type="ao"/><arg direction="out" type="ao"/><arg direction="out" type="o"/></method>
              <method name="Lock"><arg direction="in" type="ao"/><arg direction="out" type="ao"/><arg direction="out" type="o"/></method>
              <method name="GetSecrets"><arg direction="in" type="ao"/><arg direction="in" type="o"/><arg direction="out" type="a{o(oayays)}"/></method>
              <method name="ReadAlias"><arg direction="in" type="s"/><arg direction="out" type="o"/></method>
              <method name="SetAlias"><arg direction="in" type="s"/><arg direction="in" type="o"/></method>
              <property name="Collections" type="ao" access="read"/>
            </interface>
            """,
        Kind.Collection => """
            <interface name="org.freedesktop.Secret.Collection">
              <method name="Delete"><arg direction="out" type="o"/></method>
              <method name="SearchItems"><arg direction="in" type="a{ss}"/><arg direction="out" type="ao"/></method>
              <method name="CreateItem"><arg direction="in" type="a{sv}"/><arg direction="in" type="(oayays)"/><arg direction="in" type="b"/><arg direction="out" type="o"/><arg direction="out" type="o"/></method>
              <property name="Items" type="ao" access="read"/><property name="Label" type="s" access="readwrite"/>
              <property name="Locked" type="b" access="read"/><property name="Created" type="t" access="read"/><property name="Modified" type="t" access="read"/>
            </interface>
            """,
        Kind.Item => """
            <interface name="org.freedesktop.Secret.Item">
              <method name="Delete"><arg direction="out" type="o"/></method>
              <method name="GetSecret"><arg direction="in" type="o"/><arg direction="out" type="(oayays)"/></method>
              <method name="SetSecret"><arg direction="in" type="(oayays)"/></method>
              <property name="Locked" type="b" access="read"/><property name="Attributes" type="a{ss}" access="readwrite"/>
              <property name="Label" type="s" access="readwrite"/><property name="Created" type="t" access="read"/><property name="Modified" type="t" access="read"/>
            </interface>
            """,
        _ => """<interface name="org.freedesktop.Secret.Session"><method name="Close"/></interface>""",
    });

    public void Dispose()
    {
        try { _bus.Dispose(); } catch { }
    }
}
