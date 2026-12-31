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
        var content = CollectionFile.Export([Sample()], [], _protector, null, out _);

        Assert.False(CollectionFile.IsEncrypted(content));
        var text = Encoding.UTF8.GetString(content);
        Assert.DoesNotContain("s3creta", text);
        Assert.DoesNotContain(_protector.Protect("s3creta"), text);
        var category = Assert.Single(CollectionFile.Import(content, null).Categories);
        Assert.Equal(["test", "prod1"], category.Connections.Select(c => c.Connection.Name));
        Assert.All(category.Connections, c => Assert.Null(c.Password));
    }

    [Fact]
    public void With_password_round_trips_credentials_to_another_user()
    {
        var content = CollectionFile.Export([Sample()], [], _protector, "clave", out var unreadable);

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
        var content = CollectionFile.Export([Sample()], [], _protector, "clave", out _);
        Assert.Throws<CollectionPasswordException>(() => CollectionFile.Import(content, password));
    }

    [Fact]
    public void Reports_credentials_that_cannot_be_decrypted()
    {
        CollectionFile.Export([Sample()], [], new FakeProtector("otro"), "clave", out var unreadable);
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
        var imported = CollectionFile.Import(CollectionFile.Export([Sample()], [], _protector, null, out _), null);

        Assert.Equal(1, CollectionImporter.CountDuplicates(store, imported.Categories));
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
        var imported = CollectionFile.Import(CollectionFile.Export([Sample()], [], _protector, null, out _), null);

        CollectionImporter.Merge(store, imported, _protector, DuplicateAction.Replace);

        var replaced = store.FindCategory("Cliente 1")!.Connections[0];
        Assert.Equal("srv-test", replaced.Host);
        Assert.Null(replaced.ProtectedPassword);
    }

    [Fact]
    public void Opens_encrypted_files_from_version_3()
    {
        // Generado con RemoteConnect 0.3.0.
        const string Content = "{\"format\":\"RemoteConnect.Collection\",\"version\":3,\"encrypted\":{\"iterations\":600000,\"salt\":\"jTRHbmAnyaF2cJHO0SNXYw==\",\"nonce\":\"ei0pAAQ1eR4g4O9o\",\"tag\":\"ELB2HUtBOV/SJHUGjQjZhw==\",\"data\":\""
            + "0VruSLUjf6UAdxQQkfyA6fCJI1ZV9E5mX/dKjMWvB+bt/8myGjimk4l11qzv3++qHn0/VK5BIIJ0S7G6UaHj0bD/EetPAKcy2mRq0zgwEZl02u"
            + "PL6Fb4FTTCnmGC5i1iFzzE49p8Z+93ELWItB4bM854KEkYuMVgDyxkIyudU4oDZA5LYIxjmC3sTvyEgs7GzUvS7A14ccgInCitWvHwAeL7/SIu"
            + "HFCjXzMfM1I3Dc1pbfrdFwgo4wy6H+MZYI0zzQuXtwzXFBdDdYl14XJhXRBQfPGJPdXqo5Msm3XnaLiGoufzxBfrOzQnBT6pDunWQh12ZxWtA8"
            + "vfjrVNefcLnWciZV/Ax2uag8X1SvNFkHmr8ntWDV53OfbYww7bQ8LftSHQb3OZazjRFzXnNe3leit1zXz9dGU6PkLM0c8EKsDMTMImf/12BfiP"
            + "k/V+EPPVf/UO1NCqhIwZ29KT8P1eYE9YcGhb0rUrF3iL0sy1NleFyJAHcDUDclN6S+TFj9jvqZyZ8op1Ykjvw4yQKKF52qTuLX6IM/6C4eXQgV"
            + "Y1h9kWdCTfPVNrfj5Rg+niQAcUNb1KRZN6FZRvc5D5IENmd1gBYTIPYruxbSHsjnchhCYqcv8fM9exYPXClHSKjAppEFqLzkliJGWRzqKhXz+G"
            + "jwc7V0DWyjnUeR2nYnlwcEr68PpUNwdUlJEMliTtRqrr+RE3rSOXurcQrodgZcXD+x7f5fBV5SItBXDL9GvExqYS8Wr8MSxxIg8b8LHUQ76Uok"
            + "p1OZIxsTSSazrMB9VfWM+68PycP/9f1EbkIb65LDEzdMNEyrAGrYBOD87l8blFzVmEH+Ua3m4/BUHUMpPYT7RQYyPAhEtyX55dZLNJd+OkAqtC"
            + """oig0ePaxERtO4P65EtNtcPdGOx24wCCNCnDkkEwZIIe1/RlxxqhOqEMLXIGsgx0q9iB6mkYOAP5N2U/eVPQ3EpADoLh/"}}""";

        var imported = CollectionFile.Import(Encoding.UTF8.GetBytes(Content), "clave");

        var category = Assert.Single(imported.Categories);
        Assert.Equal("s3creta", Assert.Single(category.Connections).Password);
    }
}
