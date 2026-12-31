namespace RemoteConnect.Core.Tests;

public class PortableTests : TempFolderTest
{
    private const string Master = "contraseña maestra";

    private (ConnectionStore Store, SecretVault Vault) Open()
    {
        var store = ConnectionStore.Load(StorePath);
        return (store, new SecretVault(store, null));
    }

    [Fact]
    public void Data_is_next_to_the_program_only_if_its_folder_is_there()
    {
        Assert.Equal(new DataFolder(Path.Combine("usuario", "RemoteConnect"), false), DataFolder.Find(Folder, "usuario"));
        Assert.False(DataFolder.Find(null, "usuario").IsPortable);

        var portable = Directory.CreateDirectory(Path.Combine(Folder, DataFolder.PortableName)).FullName;
        Assert.Equal(new DataFolder(portable, true), DataFolder.Find(Folder, "usuario"));
    }

    [Fact]
    public void Passwords_need_a_master_password_that_cannot_be_removed()
    {
        var (_, vault) = Open();
        Assert.True(vault.NeedsMasterPassword);
        Assert.Throws<InvalidOperationException>(() => vault.Protect("x"));

        vault.SetMasterPassword(Master);

        Assert.False(vault.NeedsMasterPassword);
        Assert.Throws<InvalidOperationException>(() => vault.SetMasterPassword(null));
        Assert.True(vault.HasMasterPassword);
    }

    [Fact]
    public void Passwords_only_depend_on_the_master_password()
    {
        var (store, vault) = Open();
        vault.SetMasterPassword(Master);
        store.PutCredential(new Credential { Name = "c", ProtectedPassword = vault.Protect("s3creta") });
        store.Save();
        Assert.DoesNotContain("s3creta", File.ReadAllText(StorePath));

        (store, vault) = Open();
        Assert.True(vault.Unlock(Master));
        Assert.Empty(vault.SetMasterPassword("otra nueva"));

        (store, vault) = Open();
        Assert.False(vault.Unlock(Master));
        Assert.True(vault.Unlock("otra nueva"));
        Assert.Equal("s3creta", vault.Unprotect(store.Credentials[0].ProtectedPassword!));
    }

    [Fact]
    public void Forgetting_it_asks_for_a_new_one()
    {
        Open().Vault.SetMasterPassword(Master);
        var (_, vault) = Open();
        vault.Forget();
        Assert.True(vault.NeedsMasterPassword);
        Assert.Null(vault.Unprotect("cualquiera"));
    }
}
