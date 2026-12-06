using VoltKey;

// voltkey: the Voltrix keyring. Runs as the Secret Service (org.freedesktop.secrets) on the session bus, started by D-Bus when a
// program first asks for it. Data: ~/.local/share/voltrix/keyring/login.vkr (encrypted); key: ~/.config/voltrix/keyring/master.key.
static string Home(string environment, string fallback) =>
    Environment.GetEnvironmentVariable(environment) is { Length: > 0 } value ? value
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback);

var dataDirectory = Environment.GetEnvironmentVariable("VOLTKEY_DATA")
    ?? Path.Combine(Home("XDG_DATA_HOME", ".local/share"), "voltrix", "keyring");
var keyFile = Environment.GetEnvironmentVariable("VOLTKEY_KEY")
    ?? Path.Combine(Home("XDG_CONFIG_HOME", ".config"), "voltrix", "keyring", "master.key");

if (args.Length > 0 && args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("""
        voltkey: the Voltrix keyring (Secret Service for libsecret, Chromium, Electron ...).
          voltkey            run the keyring (normally started by D-Bus on first use)
          voltkey status     show where the keyring lives and how many entries it holds
          voltkey list       list the entries (labels and attributes, never the secrets)
        """);
    return 0;
}

try
{
    var vault = new Vault(dataDirectory, Vault.LoadOrCreateMasterKey(keyFile));
    if (args.Length > 0 && args[0] == "status")
    {
        Console.WriteLine($"keyring file : {vault.FilePath}\nmaster key   : {keyFile}\nentries      : {vault.Items.Count}");
        return 0;
    }
    if (args.Length > 0 && args[0] == "list")
    {
        foreach (var item in vault.Items)
            Console.WriteLine($"{item.Label}  [{string.Join(", ", item.Attributes.Select(a => a.Key + "=" + a.Value))}]");
        return 0;
    }

    using var service = new SecretService(vault);
    await service.StartAsync();
    Console.Error.WriteLine($"voltkey: serving {vault.Items.Count} entries as {SecretService.BusName}");
    var quit = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.TrySetResult(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => quit.TrySetResult();
    await quit.Task;
    return 0;
}
catch (Exception error) when (error is VaultCorruptException or InvalidOperationException)
{
    Console.Error.WriteLine("voltkey: " + error.Message);
    return 2;
}
