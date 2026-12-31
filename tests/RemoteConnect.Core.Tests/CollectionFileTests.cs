using System.Text;
using RemoteConnect.Core;

namespace RemoteConnect.Core.Tests;

public class CollectionFileTests : TempFolderTest
{
    private readonly FakeProtector _protector = new();

    private Category Sample() => new()
    {
        Name = "Cliente 1",
        Connections =
        [
            new() { Name = "test", Host = "srv-test", UserName = "ana", Description = "Pruebas", ProtectedPassword = _protector.Protect("s3creta") },
            new() { Name = "prod1", Host = "srv-prod1" },
        ],
    };

    [Fact]
    public void Without_password_exports_no_credentials()
    {
        var content = CollectionFile.Export([Sample()], _protector, null, out _);

        Assert.False(CollectionFile.IsEncrypted(content));
        var text = Encoding.UTF8.GetString(content);
        Assert.DoesNotContain("s3creta", text);
        Assert.DoesNotContain(_protector.Protect("s3creta"), text);
        var category = Assert.Single(CollectionFile.Import(content, null));
        Assert.Equal(["test", "prod1"], category.Connections.Select(c => c.Connection.Name));
        Assert.All(category.Connections, c => Assert.Null(c.Password));
    }

    [Fact]
    public void With_password_round_trips_credentials_to_another_user()
    {
        var content = CollectionFile.Export([Sample()], _protector, "clave", out var unreadable);

        Assert.Empty(unreadable);
        Assert.True(CollectionFile.IsEncrypted(content));
        Assert.DoesNotContain("srv-test", Encoding.UTF8.GetString(content));

        var other = new FakeProtector("otro");
        var store = ConnectionStore.Load(StorePath);
        var result = CollectionImporter.Merge(store, CollectionFile.Import(content, "clave"), other, DuplicateAction.Skip);

        Assert.Equal(new ImportResult(2, 0, 0), result);
        var imported = store.FindCategory("Cliente 1")!.Connections;
        Assert.Equal("s3creta", other.Unprotect(imported[0].ProtectedPassword!));
        Assert.Equal("Pruebas", imported[0].Description);
        Assert.Null(imported[1].ProtectedPassword);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("otra")]
    public void Wrong_or_missing_password_is_rejected(string? password)
    {
        var content = CollectionFile.Export([Sample()], _protector, "clave", out _);
        Assert.Throws<CollectionPasswordException>(() => CollectionFile.Import(content, password));
    }

    [Fact]
    public void Reports_credentials_that_cannot_be_decrypted()
    {
        CollectionFile.Export([Sample()], new FakeProtector("otro"), "clave", out var unreadable);
        Assert.Equal(["test"], unreadable);
    }

    [Theory]
    [InlineData("no es json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"format":"RemoteConnect.Collection","version":1}""")]
    [InlineData("""{"format":"RemoteConnect.Collection","version":99,"categories":[]}""")]
    [InlineData("""{"format":"RemoteConnect.Collection","version":1,"categories":[{"name":"a","connections":[{"connection":{"name":"x","host":"mal host"}}]}]}""")]
    [InlineData("""{"format":"RemoteConnect.Collection","version":1,"categories":[null]}""")]
    [InlineData("""{"format":"RemoteConnect.Collection","version":1,"categories":[{"name":"a","connections":[null]}]}""")]
    [InlineData("""{"format":"RemoteConnect.Collection","version":1,"encrypted":{"iterations":2000000000,"salt":"","nonce":"","tag":"","data":""}}""")]
    public void Invalid_files_are_rejected(string content) =>
        Assert.Throws<InvalidDataException>(() => CollectionFile.Import(Encoding.UTF8.GetBytes(content), "clave"));

    [Theory]
    [InlineData(DuplicateAction.KeepBoth, 3)]
    [InlineData(DuplicateAction.Replace, 2)]
    [InlineData(DuplicateAction.Skip, 2)]
    public void Duplicates_follow_the_chosen_action(DuplicateAction action, int expected)
    {
        var store = ConnectionStore.Load(StorePath);
        var existing = new ConnectionProfile { Name = "TEST", Host = "srv-test", UserName = "ana", ProtectedPassword = "guardada" };
        store.Put(existing, "cliente 1");
        var imported = CollectionFile.Import(CollectionFile.Export([Sample()], _protector, null, out _), null);

        Assert.Equal(1, CollectionImporter.CountDuplicates(store, imported));
        CollectionImporter.Merge(store, imported, _protector, action);

        var connections = Assert.Single(store.Categories).Connections;
        Assert.Equal(expected, connections.Count);
        var kept = Assert.Single(connections, c => c.Id == existing.Id);
        Assert.Equal("guardada", kept.ProtectedPassword);
        Assert.Equal(action == DuplicateAction.Replace ? "Pruebas" : "", kept.Description);
    }

    [Fact]
    public void Replacing_with_another_host_drops_the_saved_password()
    {
        var store = ConnectionStore.Load(StorePath);
        store.Put(new ConnectionProfile { Name = "test", Host = "original", UserName = "ana", ProtectedPassword = "guardada" }, "Cliente 1");
        var imported = CollectionFile.Import(CollectionFile.Export([Sample()], _protector, null, out _), null);

        CollectionImporter.Merge(store, imported, _protector, DuplicateAction.Replace);

        var replaced = store.FindCategory("Cliente 1")!.Connections[0];
        Assert.Equal("srv-test", replaced.Host);
        Assert.Null(replaced.ProtectedPassword);
    }
}
