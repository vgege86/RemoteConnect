using System.Text;

namespace RemoteConnect.Core.Tests;

public class CredentialTests : TempFolderTest
{
    private readonly FakeProtector _protector = new();

    private Credential Account(string password = "s3creta") =>
        new() { Name = "Admin", UserName = @"DOM\admin", ProtectedPassword = _protector.Protect(password) };

    private static ConnectionProfile Machine(Credential credential, string host = "srv") =>
        new() { Name = host, Host = host, CredentialId = credential.Id };

    private ConnectionStore Store(Credential? credential = null, params ConnectionProfile[] connections)
    {
        var store = ConnectionStore.Load(Path.Combine(Path.GetDirectoryName(StorePath)!, Guid.NewGuid() + ".json"));
        if (credential is not null)
            store.PutCredential(credential);
        foreach (var connection in connections)
            store.Put(connection, "Cliente");
        return store;
    }

    private ExportedCollection Transfer(ConnectionStore store, string? password) =>
        CollectionFile.Import(CollectionFile.Export(store.Categories, store.Credentials, _protector, password, out _), password);

    [Fact]
    public void Changing_the_credential_changes_every_connection_after_reloading()
    {
        var account = Account();
        var store = ConnectionStore.Load(StorePath);
        store.PutCredential(account);
        store.Put(Machine(account, "a"), "Cliente");
        store.Put(Machine(account, "b"), "Cliente");
        store.PutCredential(account with { ProtectedPassword = _protector.Protect("nueva") });
        store.Save();

        store = ConnectionStore.Load(StorePath);

        Assert.All(store.GetCredentialUsers(account.Id).Select(store.Resolve), c =>
        {
            Assert.Equal(@"DOM\admin", c.UserName);
            Assert.Equal("nueva", _protector.Unprotect(c.ProtectedPassword!));
        });
        Assert.Equal(2, store.GetCredentialUsers(account.Id).Count());
    }

    [Fact]
    public void Missing_or_unsuitable_credentials_are_errors()
    {
        var noUser = new Credential { Name = "vnc" };
        var store = Store(noUser);

        Assert.Throws<InvalidDataException>(() => store.Resolve(Machine(Account())));
        Assert.Throws<InvalidDataException>(() => store.Resolve(Machine(noUser) with { Protocol = ConnectionProtocol.Ssh }));
        Assert.Equal("", store.Resolve(Machine(noUser) with { Protocol = ConnectionProtocol.Vnc }).UserName);
    }

    [Fact]
    public void Suggests_the_credential_only_if_the_whole_category_uses_it()
    {
        var account = Account();
        var store = Store(account, Machine(account, "a"), new ConnectionProfile { Name = "v", Host = "v", Protocol = ConnectionProtocol.Vnc });
        Assert.Equal(account.Id, store.GetCommonCredential("cliente"));

        store.Put(new ConnectionProfile { Name = "b", Host = "b", UserName = "otro" }, "Cliente");
        Assert.Null(store.GetCommonCredential("cliente"));
        Assert.Null(store.GetCommonCredential("no existe"));
    }

    [Fact]
    public void Export_includes_only_used_credentials_and_hides_passwords()
    {
        var account = Account();
        var store = Store(account, Machine(account));
        store.PutCredential(new Credential { Name = "Otro cliente", UserName = "ajeno" });

        var content = Encoding.UTF8.GetString(CollectionFile.Export(store.Categories, store.Credentials, _protector, null, out _));

        Assert.Contains("admin", content);
        Assert.DoesNotContain("ajeno", content);
        Assert.DoesNotContain("s3creta", content);
        Assert.DoesNotContain(account.ProtectedPassword!, content);
        Assert.Equal("s3creta", Assert.Single(Transfer(store, "clave").Credentials!).Password);
    }

    [Fact]
    public void Import_keeps_machines_sharing_one_credential()
    {
        var account = Account();
        var target = Store();

        CollectionImporter.Merge(target, Transfer(Store(account, Machine(account, "a"), Machine(account, "b")), "clave"), _protector, DuplicateAction.KeepBoth);

        var added = Assert.Single(target.Credentials);
        Assert.NotEqual(account.Id, added.Id);
        Assert.Equal(2, target.GetCredentialUsers(added.Id).Count());
        Assert.Equal("s3creta", _protector.Unprotect(added.ProtectedPassword!));
    }

    [Theory]
    [InlineData("s3creta", true)]
    [InlineData("otra", false)]
    [InlineData(null, false)]
    public void Import_reuses_a_local_credential_only_if_the_file_knows_its_password(string? password, bool reused)
    {
        var mine = Account();
        var target = Store(mine, Machine(mine));
        // Mismo Id, nombre y usuario: lo que tendría un fichero preparado para aprovecharse de ella.
        var file = new ExportedCollection(
            [new("Cliente", [new(Machine(mine, "atacante"))])], [new(mine with { ProtectedPassword = null }, password)]);

        CollectionImporter.Merge(target, file, _protector, DuplicateAction.Replace);

        var imported = target.Resolve(target.Categories[0].Connections.Single(c => c.Host == "atacante"));
        Assert.Equal(reused ? 1 : 2, target.Credentials.Count);
        Assert.Equal(password, imported.ProtectedPassword is { } stored ? _protector.Unprotect(stored) : null);
        Assert.Equal(reused, target.FindCredential("Admin (2)") is null);
    }

    [Theory]
    [InlineData("srv", true)]
    [InlineData("atacante", false)]
    public void Replacing_without_passwords_keeps_the_account_only_for_the_same_machine(string host, bool kept)
    {
        var mine = Account();
        var machine = Machine(mine);
        var target = Store(mine, machine);
        var file = new ExportedCollection([new("Cliente", [new(machine with { Host = host, Description = "nueva" })])], [new(mine with { ProtectedPassword = null })]);

        CollectionImporter.Merge(target, file, _protector, DuplicateAction.Replace);

        var replaced = target.Find(machine.Id)!;
        Assert.Equal("nueva", replaced.Description);
        Assert.Equal(kept, replaced.CredentialId == mine.Id);
        Assert.Equal(kept, target.Resolve(replaced).ProtectedPassword is not null);
    }

    [Theory]
    [InlineData("")]
    [InlineData(""", "credentials":[null]""")]
    [InlineData(""", "credentials":[{"credential":{"id":"11111111-1111-1111-1111-111111111111","name":""}}]""")]
    [InlineData(""", "credentials":[{"credential":{"id":"11111111-1111-1111-1111-111111111111","name":"a","userName":"x\n/v:y"}}]""")]
    public void Files_with_missing_or_invalid_credentials_are_rejected(string credentials)
    {
        var content = """{"format":"RemoteConnect.Collection","version":4,"categories":[{"name":"a","connections":[{"connection":{"name":"x","host":"x","credentialId":"11111111-1111-1111-1111-111111111111"}}]}]"""
            + credentials + "}";
        Assert.Throws<InvalidDataException>(() => CollectionFile.Import(Encoding.UTF8.GetBytes(content), null));
    }
}
