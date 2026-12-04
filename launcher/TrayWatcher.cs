using System.Diagnostics;
using System.Text.RegularExpressions;
using Tmds.DBus.Protocol;

namespace VoltDsk;

internal sealed record TrayIconItem(string Id, string BusName, string ObjectPath, string Title, string IconName);
internal sealed record TrayMenuEntry(int Id, int ParentId, int Depth, string Label, string IconName, bool Enabled, bool IsSeparator, bool HasChildren, bool IsCloseAction = false);

/// <summary>Hosts the freedesktop StatusNotifierWatcher used by session tray applications.</summary>
internal sealed class TrayWatcher : IDisposable, IPathMethodHandler
{
    private const string BusName = "org.kde.StatusNotifierWatcher";
    private const string FreedesktopBusName = "org.freedesktop.StatusNotifierWatcher";
    private const string ObjectPath = "/StatusNotifierWatcher";
    private const string Interface = "org.kde.StatusNotifierWatcher";
    private const string FreedesktopInterface = "org.freedesktop.StatusNotifierWatcher";
    private readonly DBusConnection _bus;
    private readonly object _gate = new();
    private readonly Dictionary<string, TrayIconItem> _items = new(StringComparer.Ordinal);
    private bool _disposed;
    private IDisposable? _ownerWatch;

    public event Action<IReadOnlyList<TrayIconItem>>? ItemsChanged;
    string IPathMethodHandler.Path => ObjectPath;
    bool IPathMethodHandler.HandlesChildPaths => false;

    /// <summary>The registered items, kept for the next shell: many apps never register again after `vlt reload`.</summary>
    private static readonly string SavedItems = System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? System.IO.Path.GetTempPath(), "voltrix-tray-items");

    public TrayWatcher()
    {
        _bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("No session D-Bus address."));
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            // Read before anything is published, because publishing rewrites the file.
            var saved = Array.Empty<string>();
            try { if (System.IO.File.Exists(SavedItems)) saved = System.IO.File.ReadAllLines(SavedItems); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { }
            await _bus.ConnectAsync();
            _bus.AddMethodHandler(this);
            _ownerWatch = await _bus.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged" },
                (message, _) => { var reader = message.GetBodyReader(); return (reader.ReadString(), reader.ReadString(), reader.ReadString()); },
                (error, change, _, _) =>
                {
                    if (error is not null) return;
                    if (change.Item3.Length != 0)
                    {
                        // Auto-detect apps (e.g. Discord/Electron/AppIndicator) that claim a
                        // StatusNotifierItem bus name without calling org.kde.StatusNotifierWatcher.
                        var name = change.Item1;
                        if (name.StartsWith("org.freedesktop.StatusNotifierItem-", StringComparison.Ordinal)
                            || name.StartsWith("org.kde.StatusNotifierItem-", StringComparison.Ordinal))
                        {
                            bool known;
                            lock (_gate) known = _items.ContainsKey(name + "/StatusNotifierItem")
                                || _items.ContainsKey(change.Item3 + "/StatusNotifierItem");
                            if (!known) Register(name, "/StatusNotifierItem");
                        }
                        return;
                    }
                    string[] removed;
                    lock (_gate)
                    {
                        removed = _items.Values.Where(item => item.BusName == change.Item1).Select(item => item.Id).ToArray();
                        foreach (var id in removed) _items.Remove(id);
                    }
                    foreach (var id in removed) EmitSignal("StatusNotifierItemUnregistered", "s", id);
                    if (removed.Length > 0) PublishItems();
                }, ObserverFlags.None, null, null, false);
            await _bus.RequestNameAsync(BusName, RequestNameOptions.Default);
            try { await _bus.RequestNameAsync(FreedesktopBusName, RequestNameOptions.Default); } catch { }
            EmitSignal("StatusNotifierHostRegistered", null, null);
            await RestoreItemsAsync(saved);
        }
        catch (Exception error)
        {
            Debug.WriteLine("[Voltrix] Could not own the StatusNotifierWatcher bus name: " + error.Message);
        }
    }

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new[] { IntrospectXml }, (ReadOnlySpan<string>)Array.Empty<string>());
            return default;
        }
        if (context.IsPropertiesInterfaceRequest)
        {
            var reader = request.GetBodyReader();
            var propertyInterface = reader.ReadString();
            if (request.MemberAsString == "Get" && (propertyInterface == Interface || propertyInterface == FreedesktopInterface))
            {
                var property = reader.ReadString();
                if (property is not ("RegisteredStatusNotifierItems" or "IsStatusNotifierHostRegistered" or "ProtocolVersion"))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", "Unknown StatusNotifierWatcher property.");
                    return default;
                }
                using var writer = context.CreateReplyWriter("v");
                writer.WriteVariant(GetProperty(property));
                context.Reply(writer.CreateMessage());
                return default;
            }
            if (request.MemberAsString == "GetAll" && (propertyInterface == Interface || propertyInterface == FreedesktopInterface))
            {
                using var writer = context.CreateReplyWriter("a{sv}");
                writer.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["RegisteredStatusNotifierItems"] = VariantValue.Array(RegisteredItemIds()),
                    ["IsStatusNotifierHostRegistered"] = VariantValue.Bool(true),
                    ["ProtocolVersion"] = VariantValue.Int32(0)
                });
                context.Reply(writer.CreateMessage());
                return default;
            }
            if (request.MemberAsString == "Set")
            {
                context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", "StatusNotifierWatcher properties are read-only.");
                return default;
            }
            context.ReplyUnknownMethodError();
            return default;
        }
        if (request.InterfaceAsString != Interface && request.InterfaceAsString != FreedesktopInterface)
        {
            context.ReplyUnknownMethodError();
            return default;
        }

        var args = request.GetBodyReader();
        switch (request.MemberAsString)
        {
            case "RegisterStatusNotifierItem":
            {
                var value = args.ReadString();
                var sender = request.SenderAsString ?? string.Empty;
                var bus = value.StartsWith('/') ? sender : value;
                var path = value.StartsWith('/') ? value : "/StatusNotifierItem";
                if (bus.Length == 0 || !path.StartsWith('/'))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", "A valid StatusNotifierItem service or object path is required.");
                    return default;
                }
                Register(bus, path);
                ReplyEmpty(context);
                return default;
            }
            case "RegisterStatusNotifierHost":
                _ = args.ReadString();
                EmitSignal("StatusNotifierHostRegistered", null, null);
                ReplyEmpty(context);
                return default;
            default:
                context.ReplyUnknownMethodError();
                return default;
        }
    }

    private void Register(string bus, string path)
    {
        var id = bus + path;
        lock (_gate)
        {
            if (!_items.ContainsKey(id))
                _items[id] = new TrayIconItem(id, bus, path, FriendlyTitle(bus), "");
        }
        EmitSignal("StatusNotifierItemRegistered", "s", id);
        PublishItems();
        _ = RefreshItemAsync(id);
    }

    /// <summary>Brings back the items of apps that were already running: the saved list, plus any item that owns a standard
    /// bus name. RefreshItemAsync drops the ones that no longer answer.</summary>
    private async Task RestoreItemsAsync(string[] saved)
    {
        foreach (var id in saved)
        {
            var slash = id.IndexOf('/');
            if (slash > 0) Register(id[..slash], id[slash..]);
        }
        var names = await RunGdbusAsync(["call", "--session", "--dest", "org.freedesktop.DBus", "--object-path", "/org/freedesktop/DBus",
            "--method", "org.freedesktop.DBus.ListNames"]);
        foreach (Match name in Regex.Matches(names, @"'(org\.(?:kde|freedesktop)\.StatusNotifierItem-[^']+)'"))
        {
            var owner = await RunGdbusAsync(["call", "--session", "--dest", "org.freedesktop.DBus", "--object-path", "/org/freedesktop/DBus",
                "--method", "org.freedesktop.DBus.GetNameOwner", name.Groups[1].Value]);
            var unique = Regex.Match(owner, "'(:[^']+)'").Groups[1].Value;
            bool known;
            lock (_gate) known = _items.ContainsKey(unique + "/StatusNotifierItem");   // already listed under its private bus name
            if (!known) Register(name.Groups[1].Value, "/StatusNotifierItem");
        }
    }

    public IReadOnlyList<TrayIconItem> Snapshot()
    {
        lock (_gate) return _items.Values.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task RefreshItemsAsync()
    {
        foreach (var item in Snapshot()) await RefreshItemAsync(item.Id);
    }

    public async Task ActivateAsync(string id, int x = 0, int y = 0)
    {
        TrayIconItem? item;
        lock (_gate) _items.TryGetValue(id, out item);
        if (item is null) return;
        try
        {
            await StartupApps.RestoreAsync(item.BusName, RunGdbusAsync);
            // Apps like Telegram/Electron/AppIndicators expose an explicit "Open ..." / "Show ..." DBusMenu item
            // when closed to tray, whereas StatusNotifierItem.Activate can be a no-op or toggle unexpectedly.
            var entries = await ReadMenuAsync(id);
            var showEntry = entries.FirstOrDefault(e => e.Enabled && !e.IsSeparator &&
                (e.Label.Contains("show", StringComparison.OrdinalIgnoreCase) ||
                 e.Label.Contains("open", StringComparison.OrdinalIgnoreCase) ||
                 e.Label.Contains("restore", StringComparison.OrdinalIgnoreCase) ||
                 e.Label.Contains("unhide", StringComparison.OrdinalIgnoreCase)));
            if (showEntry is not null)
            {
                await ActivateMenuItemAsync(id, showEntry.Id);
            }
            else
            {
                await RunGdbusAsync(["call", "--session", "--dest", item.BusName, "--object-path", item.ObjectPath,
                    "--method", "org.kde.StatusNotifierItem.Activate", x.ToString(), y.ToString()]);
            }
            if (item.Title.Contains("telegram", StringComparison.OrdinalIgnoreCase) ||
                item.IconName.Contains("telegram", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await RunGdbusAsync(["call", "--session", "--dest", "org.telegram.desktop", "--object-path", "/org/telegram/desktop",
                        "--method", "org.freedesktop.Application.Activate", "{}"]);
                }
                catch (Exception) { }
            }
        }
        catch (Exception error) { Debug.WriteLine("[Voltrix] Tray activation failed: " + error.Message); }
    }

    public async Task ShowNativeContextMenuAsync(string id, int x, int y)
    {
        TrayIconItem? item;
        lock (_gate) _items.TryGetValue(id, out item);
        if (item is null) return;
        try
        {
            await RunGdbusAsync(["call", "--session", "--dest", item.BusName, "--object-path", item.ObjectPath,
                "--method", "org.kde.StatusNotifierItem.ContextMenu", x.ToString(), y.ToString()]);
        }
        catch (Exception error) { Debug.WriteLine("[Voltrix] Tray context-menu request failed: " + error.Message); }
    }

    public async Task<IReadOnlyList<TrayMenuEntry>> ReadMenuAsync(string id)
    {
        TrayIconItem? item;
        lock (_gate) _items.TryGetValue(id, out item);
        if (item is null) return [];
        try
        {
            var menuProperty = await ReadRawPropertyAsync(item, "Menu");
            var pathMatch = Regex.Match(menuProperty, "objectpath '([^']*)'");
            if (!pathMatch.Success || pathMatch.Groups[1].Value == "/") return [];
            var menuPath = pathMatch.Groups[1].Value;
            try { await RunGdbusAsync(["call", "--session", "--dest", item.BusName, "--object-path", menuPath,
                "--method", "com.canonical.dbusmenu.AboutToShow", "0"]); }
            catch (Exception) { /* Optional preparation must not prevent reading the menu. */ }
            var layout = await RunGdbusAsync(["call", "--session", "--dest", item.BusName, "--object-path", menuPath,
                "--method", "com.canonical.dbusmenu.GetLayout", "--", "0", "-1", "[]"]);
            var root = ParseMenuRoot(layout);
            var entries = new List<TrayMenuEntry>();
            AddMenuEntries(root, parentId: -1, depth: 0, entries);
            return entries;
        }
        catch (Exception error)
        {
            Debug.WriteLine("[Voltrix] Could not read tray app menu: " + error.Message);
            return [];
        }
    }

    public async Task ActivateMenuItemAsync(string id, int menuItemId)
    {
        TrayIconItem? item;
        lock (_gate) _items.TryGetValue(id, out item);
        if (item is null) return;
        try
        {
            var menuProperty = await ReadRawPropertyAsync(item, "Menu");
            var pathMatch = Regex.Match(menuProperty, "objectpath '([^']*)'");
            if (!pathMatch.Success || pathMatch.Groups[1].Value == "/") return;
            await RunGdbusAsync(["call", "--session", "--dest", item.BusName, "--object-path", pathMatch.Groups[1].Value,
                "--method", "com.canonical.dbusmenu.Event", menuItemId.ToString(), "clicked", "<''>", "0"]);
        }
        catch (Exception error) { Debug.WriteLine("[Voltrix] Tray menu action failed: " + error.Message); }
    }

    public async Task CloseTrayAppAsync(string id)
    {
        try
        {
            var processId = await GetProcessIdAsync(id);
            if (processId is null)
                throw new InvalidOperationException("Could not resolve the tray application's process.");
            using var process = Process.Start(new ProcessStartInfo("kill")
            {
                UseShellExecute = false,
                ArgumentList = { "-TERM", "--", processId.Value.ToString() }
            });
            if (process is not null) await process.WaitForExitAsync();
            if (process?.ExitCode != 0) throw new InvalidOperationException("The tray application did not accept the close request.");
        }
        catch (Exception error) { Debug.WriteLine("[Voltrix] Tray application close failed: " + error.Message); }
    }

    public async Task<int?> GetProcessIdAsync(string id)
    {
        TrayIconItem? item;
        lock (_gate) _items.TryGetValue(id, out item);
        if (item is null) return null;
        try
        {
            var owner = await RunGdbusAsync(["call", "--session", "--dest", "org.freedesktop.DBus", "--object-path", "/org/freedesktop/DBus",
                "--method", "org.freedesktop.DBus.GetConnectionUnixProcessID", item.BusName]);
            var match = Regex.Match(owner, @"uint32\s+(\d+)");
            return match.Success && int.TryParse(match.Groups[1].Value, out var processId) && processId > 1 ? processId : null;
        }
        catch (Exception error)
        {
            Debug.WriteLine("[Voltrix] Could not resolve tray application process: " + error.Message);
            return null;
        }
    }

    private async Task RefreshItemAsync(string id)
    {
        TrayIconItem? item;
        lock (_gate) _items.TryGetValue(id, out item);
        if (item is null) return;
        try
        {
            var icon = await ReadPropertyAsync(item, "IconName");
            var title = await ReadPropertyAsync(item, "Title");
            lock (_gate)
            {
                if (_items.TryGetValue(id, out var current))
                    _items[id] = current with
                    {
                        IconName = string.IsNullOrWhiteSpace(icon) ? current.IconName : icon,
                        Title = string.IsNullOrWhiteSpace(title) ? current.Title : title
                    };
            }
            await StartupApps.TrayRegisteredAsync(item.BusName, RunGdbusAsync);
            PublishItems();
        }
        catch (Exception error)
        {
            Debug.WriteLine("[Voltrix] Could not refresh tray item: " + error.Message);
            var removed = false;
            lock (_gate) removed = _items.Remove(id);
            if (removed)
            {
                EmitSignal("StatusNotifierItemUnregistered", "s", id);
                PublishItems();
            }
        }
    }

    private static async Task<string?> ReadPropertyAsync(TrayIconItem item, string property)
    {
        var output = await ReadRawPropertyAsync(item, property);
        var match = Regex.Match(output, "<'((?:[^']|'')*)'>");
        return match.Success ? match.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal) : null;
    }

    private static Task<string> ReadRawPropertyAsync(TrayIconItem item, string property) =>
        RunGdbusAsync(["call", "--session", "--dest", item.BusName, "--object-path", item.ObjectPath,
            "--method", "org.freedesktop.DBus.Properties.Get", "org.kde.StatusNotifierItem", property]);

    private static ParsedMenuNode ParseMenuRoot(string layout)
    {
        layout = Regex.Replace(layout, @"@a\{sv\}\s*", "");
        layout = Regex.Replace(layout, @"@av\s*", "");
        var firstComma = layout.IndexOf(',');
        var rootOpen = firstComma < 0 ? -1 : layout.IndexOf('(', firstComma + 1);
        if (rootOpen < 0) throw new FormatException("DBusMenu returned an invalid layout.");
        var cursor = rootOpen;
        return ParseMenuNode(layout, ref cursor);
    }

    private static ParsedMenuNode ParseMenuNode(string text, ref int cursor)
    {
        SkipWhitespace(text, ref cursor);
        Expect(text, ref cursor, '(');
        SkipWhitespace(text, ref cursor);
        var idStart = cursor;
        while (cursor < text.Length && (char.IsDigit(text[cursor]) || text[cursor] == '-')) cursor++;
        if (!int.TryParse(text.AsSpan(idStart, cursor - idStart), out var id))
            throw new FormatException("DBusMenu returned a node without an id.");
        SkipWhitespace(text, ref cursor);
        Expect(text, ref cursor, ',');
        SkipWhitespace(text, ref cursor);
        var propertiesText = ReadBalanced(text, ref cursor, '{', '}');
        var label = ReadPropertyString(propertiesText, "label") ?? string.Empty;
        var icon = ReadPropertyString(propertiesText, "icon-name") ?? string.Empty;
        var enabled = !Regex.IsMatch(propertiesText, "'enabled'\\s*:\\s*<false>");
        var visible = !Regex.IsMatch(propertiesText, "'visible'\\s*:\\s*<false>");
        var type = ReadPropertyString(propertiesText, "type");
        SkipWhitespace(text, ref cursor);
        Expect(text, ref cursor, ',');
        SkipWhitespace(text, ref cursor);
        Expect(text, ref cursor, '[');
        var children = new List<ParsedMenuNode>();
        while (true)
        {
            SkipWhitespace(text, ref cursor);
            if (cursor >= text.Length) throw new FormatException("DBusMenu returned an unterminated child list.");
            if (text[cursor] == ']') { cursor++; break; }
            if (text[cursor] == ',') { cursor++; continue; }
            if (text[cursor] == '(') children.Add(ParseMenuNode(text, ref cursor));
            else cursor++;
        }
        SkipWhitespace(text, ref cursor);
        Expect(text, ref cursor, ')');
        return new ParsedMenuNode(id, label, icon, enabled, visible, type == "separator", children);
    }

    private static void AddMenuEntries(ParsedMenuNode parent, int parentId, int depth, List<TrayMenuEntry> entries)
    {
        foreach (var child in parent.Children)
        {
            if (!child.Visible) continue;
            entries.Add(new TrayMenuEntry(child.Id, parentId, depth, child.Label, child.IconName, child.Enabled,
                child.IsSeparator, child.Children.Count > 0));
            AddMenuEntries(child, child.Id, depth + 1, entries);
        }
    }

    private static string? ReadPropertyString(string properties, string name)
    {
        var match = Regex.Match(properties, $"'{Regex.Escape(name)}'\\s*:\\s*<\\s*'((?:\\\\.|[^'])*)'\\s*>");
        if (!match.Success) return null;
        return match.Groups[1].Value.Replace("\\'", "'", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
    }

    private static string ReadBalanced(string text, ref int cursor, char open, char close)
    {
        Expect(text, ref cursor, open);
        var start = cursor;
        var depth = 1;
        var quoted = false;
        var escaped = false;
        while (cursor < text.Length)
        {
            var ch = text[cursor++];
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '\'') quoted = false;
                continue;
            }
            if (ch == '\'') quoted = true;
            else if (ch == open) depth++;
            else if (ch == close && --depth == 0) return text[start..(cursor - 1)];
        }
        throw new FormatException("DBusMenu returned an unterminated property map.");
    }

    private static void SkipWhitespace(string text, ref int cursor)
    {
        while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
    }

    private static void Expect(string text, ref int cursor, char expected)
    {
        if (cursor >= text.Length || text[cursor] != expected)
            throw new FormatException($"Expected '{expected}' in DBusMenu layout.");
        cursor++;
    }

    private sealed record ParsedMenuNode(int Id, string Label, string IconName, bool Enabled, bool Visible, bool IsSeparator, List<ParsedMenuNode> Children);

    private static async Task<string> RunGdbusAsync(string[] args)
    {
        var start = new ProcessStartInfo("gdbus") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start gdbus.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException(error.Trim());
        return output;
    }

    private VariantValue GetProperty(string property) => property switch
    {
        "RegisteredStatusNotifierItems" => VariantValue.Array(RegisteredItemIds()),
        "IsStatusNotifierHostRegistered" => VariantValue.Bool(true),
        "ProtocolVersion" => VariantValue.Int32(0),
        _ => VariantValue.String(string.Empty)
    };

    private string[] RegisteredItemIds()
    {
        lock (_gate) return _items.Values.Select(item => item.BusName + item.ObjectPath).ToArray();
    }

    private void PublishItems()
    {
        if (_disposed) return;
        var items = Snapshot();
        try { lock (_gate) System.IO.File.WriteAllLines(SavedItems, _items.Keys); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { }
        ItemsChanged?.Invoke(items);
    }

    private void EmitSignal(string member, string? signature, string? value)
    {
        try
        {
            using var writer = _bus.GetMessageWriter();
            writer.WriteSignalHeader(null, ObjectPath, Interface, member, signature);
            if (signature == "s") writer.WriteString(value ?? string.Empty);
            _bus.TrySendMessage(writer.CreateMessage());
        }
        catch (Exception error) { Debug.WriteLine("[Voltrix] StatusNotifierWatcher signal failed: " + error.Message); }
    }

    private static string FriendlyTitle(string bus) => bus.Split('.').LastOrDefault() is { Length: > 0 } name
        ? Regex.Replace(name, "[-_]\\d+.*$", string.Empty)
        : "Tray application";

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) return;
        using var writer = context.CreateReplyWriter(null!);
        context.Reply(writer.CreateMessage());
    }

    private static readonly ReadOnlyMemory<byte> IntrospectXml = System.Text.Encoding.UTF8.GetBytes("""
        <interface name="org.kde.StatusNotifierWatcher">
          <method name="RegisterStatusNotifierItem"><arg direction="in" type="s"/></method>
          <method name="RegisterStatusNotifierHost"><arg direction="in" type="s"/></method>
          <signal name="StatusNotifierItemRegistered"><arg type="s"/></signal>
          <signal name="StatusNotifierItemUnregistered"><arg type="s"/></signal>
          <signal name="StatusNotifierHostRegistered"/>
          <property name="RegisteredStatusNotifierItems" type="as" access="read"/>
          <property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
          <property name="ProtocolVersion" type="i" access="read"/>
        </interface>
        """);

    public void Dispose()
    {
        _disposed = true;
        _ownerWatch?.Dispose();
        try { _bus.Dispose(); } catch { }
    }
}
