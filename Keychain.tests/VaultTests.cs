using System.Security.Cryptography;
using VoltKey;
using Xunit;

public sealed class VaultTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "voltkey-test-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static Dictionary<string, string> Attrs(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void SecretsSurviveARestartAndAreNotInTheFileInTheClear()
    {
        var first = new Vault(_dir, _key);
        first.Create("Claude Safe Storage", Attrs(("application", "Claude")), "hunter2-secret-value"u8.ToArray(), "text/plain", false);
        var raw = File.ReadAllBytes(first.FilePath);
        Assert.DoesNotContain("hunter2", System.Text.Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain("Claude Safe Storage", System.Text.Encoding.UTF8.GetString(raw));
        var second = new Vault(_dir, _key);
        var item = Assert.Single(second.Items);
        Assert.Equal("Claude Safe Storage", item.Label);
        Assert.Equal("hunter2-secret-value", System.Text.Encoding.UTF8.GetString(item.Secret));
    }

    [Fact]
    public void ATamperedFileIsRejectedAndLeftAlone()
    {
        var vault = new Vault(_dir, _key);
        vault.Create("a", Attrs(("k", "v")), [1, 2, 3], "text/plain", false);
        var bytes = File.ReadAllBytes(vault.FilePath);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(vault.FilePath, bytes);
        Assert.Throws<VaultCorruptException>(() => new Vault(_dir, _key));
        Assert.Equal(bytes, File.ReadAllBytes(vault.FilePath));
    }

    [Fact]
    public void AnotherKeyCannotOpenTheVault()
    {
        new Vault(_dir, _key).Create("a", Attrs(("k", "v")), [9], "text/plain", false);
        Assert.Throws<VaultCorruptException>(() => new Vault(_dir, RandomNumberGenerator.GetBytes(32)));
    }

    [Fact]
    public void SearchMatchesAllGivenAttributes()
    {
        var vault = new Vault(_dir, _key);
        vault.Create("one", Attrs(("app", "claude"), ("user", "a")), [1], "text/plain", false);
        vault.Create("two", Attrs(("app", "claude"), ("user", "b")), [2], "text/plain", false);
        vault.Create("three", Attrs(("app", "other")), [3], "text/plain", false);
        Assert.Equal(2, vault.Search(Attrs(("app", "claude"))).Count);
        Assert.Single(vault.Search(Attrs(("app", "claude"), ("user", "b"))));
        Assert.Empty(vault.Search(Attrs(("app", "nobody"))));
        Assert.Equal(3, vault.Search(Attrs()).Count);
    }

    [Fact]
    public void ReplaceUpdatesTheItemWithTheSameAttributes()
    {
        var vault = new Vault(_dir, _key);
        var a = vault.Create("old", Attrs(("k", "v")), [1], "text/plain", true);
        var b = vault.Create("new", Attrs(("k", "v")), [2], "text/plain", true);
        Assert.Equal(a.Id, b.Id);
        var item = Assert.Single(vault.Items);
        Assert.Equal("new", item.Label);
        Assert.Equal(new byte[] { 2 }, item.Secret);
        vault.Create("another", Attrs(("k", "v")), [3], "text/plain", false);   // without replace there are two
        Assert.Equal(2, vault.Items.Count);
    }

    [Fact]
    public void DeleteAndUpdatePersist()
    {
        var vault = new Vault(_dir, _key);
        var a = vault.Create("a", Attrs(("k", "1")), [1], "text/plain", false);
        var b = vault.Create("b", Attrs(("k", "2")), [2], "text/plain", false);
        Assert.True(vault.Delete(a.Id));
        Assert.False(vault.Delete(a.Id));
        Assert.True(vault.Update(b.Id, item => item.Secret = [7, 7]));
        var again = new Vault(_dir, _key);
        var item = Assert.Single(again.Items);
        Assert.Equal(new byte[] { 7, 7 }, item.Secret);
    }

    [Fact]
    public void FilesAreOnlyReadableByTheUser()
    {
        var vault = new Vault(_dir, _key);
        vault.Create("a", Attrs(("k", "v")), [1], "text/plain", false);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(vault.FilePath));
        var keyFile = Path.Combine(_dir, "keys", "master.key");
        var key = Vault.LoadOrCreateMasterKey(keyFile);
        Assert.Equal(32, key.Length);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keyFile));
        Assert.Equal(key, Vault.LoadOrCreateMasterKey(keyFile));                 // the same key again
        File.WriteAllBytes(keyFile, [1, 2, 3]);
        Assert.Throws<VaultCorruptException>(() => Vault.LoadOrCreateMasterKey(keyFile));   // never silently replaced
    }
}
