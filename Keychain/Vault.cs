using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VoltKey;

/// <summary>One stored secret: a label, the attributes it is found by, and the secret itself.</summary>
internal sealed class SecretItem
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = new();
    public byte[] Secret { get; set; } = [];
    public string ContentType { get; set; } = "text/plain";
    public ulong Created { get; set; }
    public ulong Modified { get; set; }
}

/// <summary>The vault file cannot be read: it was changed, damaged, or belongs to a different key.</summary>
internal sealed class VaultCorruptException(string message) : Exception(message);

/// <summary>
/// The Voltrix keyring's storage: every secret in one file, encrypted with AES-256-GCM (confidential, and any change to the file
/// is detected). The key is a random 256-bit master key kept in its own file, away from the vault, readable only by the user.
/// This keeps the secrets out of backups, copies of the vault file and other users' reach; it does not protect them from a
/// program that runs as the same user and can read both files, which is also true of every keyring that opens without asking
/// for a password.
/// </summary>
internal sealed class Vault
{
    private const string Magic = "VKR1";
    private const int NonceSize = 12, TagSize = 16, KeySize = 32;

    private readonly object _lock = new();
    private readonly string _file;
    private readonly byte[] _key;
    private readonly List<SecretItem> _items = [];

    public Vault(string dataDirectory, byte[] masterKey, string name = "login")
    {
        if (masterKey.Length != KeySize) throw new ArgumentException("The master key must be 32 bytes.", nameof(masterKey));
        Directory.CreateDirectory(dataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _file = Path.Combine(dataDirectory, name + ".vkr");
        _key = masterKey;
        Load();
    }

    public string Label { get; set; } = "Login";
    public ulong Created { get; private set; } = Now();
    public ulong Modified { get; private set; } = Now();
    public string FilePath => _file;

    public static ulong Now() => (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>The master key from <paramref name="keyFile"/>, created (random, mode 0600) when it does not exist yet.</summary>
    public static byte[] LoadOrCreateMasterKey(string keyFile)
    {
        var directory = Path.GetDirectoryName(keyFile)!;
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (File.Exists(keyFile))
        {
            var existing = File.ReadAllBytes(keyFile);
            if (existing.Length != KeySize) throw new VaultCorruptException($"{keyFile} is not a 32 byte key; refusing to replace it.");
            return existing;
        }
        var key = RandomNumberGenerator.GetBytes(KeySize);
        var temporary = keyFile + ".tmp";
        File.WriteAllBytes(temporary, key);
        File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, keyFile, true);
        return key;
    }

    public IReadOnlyList<SecretItem> Items { get { lock (_lock) return _items.ToList(); } }

    public SecretItem? Get(string id) { lock (_lock) return _items.FirstOrDefault(item => item.Id == id); }

    /// <summary>The items whose attributes include every given pair (no attributes: all items).</summary>
    public List<SecretItem> Search(IReadOnlyDictionary<string, string> attributes)
    {
        lock (_lock)
            return _items.Where(item => attributes.All(pair => item.Attributes.TryGetValue(pair.Key, out var value) && value == pair.Value)).ToList();
    }

    /// <summary>Stores a secret. With <paramref name="replace"/>, an item that has exactly the same attributes is updated instead.</summary>
    public SecretItem Create(string label, Dictionary<string, string> attributes, byte[] secret, string contentType, bool replace)
    {
        lock (_lock)
        {
            var existing = replace ? _items.FirstOrDefault(item => SameAttributes(item.Attributes, attributes)) : null;
            var now = Now();
            if (existing is not null)
            {
                existing.Label = label; existing.Secret = secret; existing.ContentType = contentType; existing.Modified = now;
            }
            else
            {
                existing = new SecretItem
                {
                    Id = "i" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
                    Label = label, Attributes = new Dictionary<string, string>(attributes), Secret = secret,
                    ContentType = contentType, Created = now, Modified = now,
                };
                _items.Add(existing);
            }
            Modified = now;
            Save();
            return existing;
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            var removed = _items.RemoveAll(item => item.Id == id) > 0;
            if (removed) { Modified = Now(); Save(); }
            return removed;
        }
    }

    /// <summary>Applies a change to one item and saves.</summary>
    public bool Update(string id, Action<SecretItem> change)
    {
        lock (_lock)
        {
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item is null) return false;
            change(item);
            item.Modified = Modified = Now();
            Save();
            return true;
        }
    }

    private static bool SameAttributes(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private sealed record Stored(string Label, ulong Created, ulong Modified, List<SecretItem> Items);

    private void Save()
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(new Stored(Label, Created, Modified, _items));
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        var header = Encoding.ASCII.GetBytes(Magic);
        using (var aes = new AesGcm(_key, TagSize)) aes.Encrypt(nonce, plain, cipher, tag, header);
        CryptographicOperations.ZeroMemory(plain);

        var temporary = _file + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            stream.Write(header); stream.Write(nonce); stream.Write(tag); stream.Write(cipher);
            stream.Flush(true);
        }
        File.Move(temporary, _file, true);
    }

    private void Load()
    {
        if (!File.Exists(_file)) return;
        var data = File.ReadAllBytes(_file);
        if (data.Length < Magic.Length + NonceSize + TagSize || Encoding.ASCII.GetString(data, 0, Magic.Length) != Magic)
            throw new VaultCorruptException($"{_file} is not a Voltrix keyring file.");
        var nonce = data.AsSpan(Magic.Length, NonceSize);
        var tag = data.AsSpan(Magic.Length + NonceSize, TagSize);
        var cipher = data.AsSpan(Magic.Length + NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain, Encoding.ASCII.GetBytes(Magic));
        }
        catch (CryptographicException)
        {
            throw new VaultCorruptException($"{_file} was changed or belongs to another key; it is left as it is.");
        }
        var stored = JsonSerializer.Deserialize<Stored>(plain) ?? throw new VaultCorruptException($"{_file} holds no data.");
        CryptographicOperations.ZeroMemory(plain);
        Label = stored.Label; Created = stored.Created; Modified = stored.Modified;
        _items.AddRange(stored.Items);
    }
}
