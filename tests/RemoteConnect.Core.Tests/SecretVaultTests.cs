namespace RemoteConnect.Core.Tests;

public class SecretVaultTests : TempFolderTest
{
    private const string Master = "contraseña maestra";

    private readonly FakeProtector _system = new();

    private (ConnectionStore Store, SecretVault Vault) Open()
    {
        var store = ConnectionStore.Load(StorePath);
        return (store, new SecretVault(store, _system));
    }

    private (ConnectionStore Store, SecretVault Vault) Create()
    {
        var (store, vault) = Open();
        store.Put(new ConnectionProfile { Name = "a", Host = "a", ProtectedPassword = vault.Protect("s3creta") }, "Cliente");
        store.Put(new ConnectionProfile { Name = "b", Host = "b" }, "Cliente");
        store.PutCredential(new Credential { Name = "c", ProtectedPassword = vault.Protect("compartida") });
        store.Save();
        store.Save();
        return (store, vault);
    }

    private static IEnumerable<string?> Secrets(ConnectionStore store, ISecretProtector protector) =>
        [.. new[] { store.Categories[0].Connections[0].ProtectedPassword, store.Credentials[0].ProtectedPassword }
            .Select(s => s is null ? null : protector.Unprotect(s))];

    [Fact]
    public void Setting_it_locks_the_saved_passwords_until_it_is_given()
    {
        var (store, vault) = Create();
        Assert.Empty(vault.SetMasterPassword(Master));
        Assert.False(vault.IsLocked);
        Assert.Equal(["s3creta", "compartida"], Secrets(store, vault));

        (store, vault) = Open();
        Assert.True(vault.IsLocked);
        Assert.Throws<InvalidOperationException>(() => vault.Protect("x"));
        Assert.Throws<InvalidOperationException>(() => vault.SetMasterPassword(null));
        Assert.False(vault.Unlock("otra"));
        Assert.True(vault.IsLocked);
        Assert.True(vault.Unlock(Master));
        Assert.Equal(["s3creta", "compartida"], Secrets(store, vault));
        Assert.Null(store.Categories[0].Connections[1].ProtectedPassword);
    }

    [Fact]
    public void Nothing_readable_with_only_the_system_protector_stays_on_disk()
    {
        var (store, vault) = Create();
        var before = store.Credentials[0].ProtectedPassword!;
        vault.SetMasterPassword(Master);

        Assert.All(Directory.GetFiles(Path.GetDirectoryName(StorePath)!), file => Assert.DoesNotContain(before, File.ReadAllText(file)));
        Assert.DoesNotContain("compartida", Secrets(store, _system));
    }

    [Fact]
    public void Can_be_changed_and_removed()
    {
        var (_, vault) = Create();
        vault.SetMasterPassword(Master);
        vault.SetMasterPassword("otra nueva");

        (var store, vault) = Open();
        Assert.False(vault.Unlock(Master));
        Assert.True(vault.Unlock("otra nueva"));
        vault.SetMasterPassword(null);

        (store, vault) = Open();
        Assert.False(vault.HasMasterPassword);
        Assert.Equal(["s3creta", "compartida"], Secrets(store, vault));
    }

    [Fact]
    public void Forgetting_it_deletes_passwords_but_keeps_connections()
    {
        Create().Vault.SetMasterPassword(Master);
        var (_, vault) = Open();
        vault.Forget();

        var (store, reopened) = Open();
        Assert.False(reopened.HasMasterPassword);
        Assert.Equal(["a", "b"], store.Categories[0].Connections.Select(c => c.Name));
        Assert.All(Secrets(store, reopened), Assert.Null);
    }

    [Fact]
    public void Reports_and_keeps_passwords_that_could_not_be_read()
    {
        var (store, vault) = Create();
        store.PutCredential(new Credential { Name = "ajena", ProtectedPassword = "otro:x" });

        Assert.Equal(["ajena"], vault.SetMasterPassword(Master));
        Assert.Equal("otro:x", store.FindCredential("ajena")!.ProtectedPassword);
    }

    [Fact]
    public void Everything_stays_as_it_was_if_it_cannot_be_saved()
    {
        var (store, vault) = Create();
        // Una carpeta con el nombre del fichero temporal impide guardar.
        Directory.CreateDirectory(Path.Combine(StorePath + ".tmp", "x"));

        Assert.ThrowsAny<Exception>(() => vault.SetMasterPassword(Master));

        Assert.False(vault.HasMasterPassword);
        Assert.Equal(["s3creta", "compartida"], Secrets(store, vault));
        Assert.True(File.Exists(ConnectionStore.BackupPath(StorePath)));
        (store, vault) = Open();
        Assert.Equal(["s3creta", "compartida"], Secrets(store, vault));
    }

    [Fact]
    public void Damaged_data_is_rejected()
    {
        var (store, _) = Create();
        store.Master = new MasterKey(2_000_000_000, [], "");
        Assert.Throws<InvalidDataException>(() => new SecretVault(store, _system));
    }
}
