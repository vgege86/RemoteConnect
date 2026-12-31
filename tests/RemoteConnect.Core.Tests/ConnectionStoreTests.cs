using RemoteConnect.Core;

namespace RemoteConnect.Core.Tests;

public class ConnectionStoreTests : TempFolderTest
{
    [Fact]
    public void Missing_file_starts_empty() => Assert.Empty(ConnectionStore.Load(StorePath).Categories);

    [Fact]
    public void Saves_and_loads_every_setting()
    {
        var connection = new ConnectionProfile
        {
            Name = "Servidor ñ", Description = "Línea 1\r\nLínea 2", Host = "10.0.0.5", Port = 3390,
            UserName = @"DOM\ana", ProtectedPassword = "abc", ShareClipboard = false, SharePrinters = true,
            DriveSharing = DriveSharing.Selected, SharedFolders = [@"C:\", "/home/ana"], ResolutionMode = ResolutionMode.Fixed,
            FixedWidth = 1280, FixedHeight = 720, VerifyServer = false, SendWindowsKeys = true,
        };
        var store = ConnectionStore.Load(StorePath);
        store.Put(connection, "Cliente 1");
        store.Save();

        var category = Assert.Single(ConnectionStore.Load(StorePath).Categories);
        Assert.Equal("Cliente 1", category.Name);
        var loaded = Assert.Single(category.Connections);
        Assert.Equal(connection.SharedFolders, loaded.SharedFolders);
        Assert.Equal(connection, loaded with { SharedFolders = connection.SharedFolders });
    }

    [Fact]
    public void Save_keeps_previous_version_as_backup()
    {
        var store = ConnectionStore.Load(StorePath);
        store.GetOrAddCategory("A");
        store.Save();
        store.GetOrAddCategory("B");
        store.Save();

        Assert.Single(ConnectionStore.Load(ConnectionStore.BackupPath(StorePath)).Categories);
        Assert.Equal(2, ConnectionStore.Load(StorePath).Categories.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ roto")]
    [InlineData("{}")]
    [InlineData("""{"version":1,"categories":null}""")]
    [InlineData("""{"version":1,"categories":[null]}""")]
    [InlineData("""{"version":99,"categories":[]}""")]
    public void Unreadable_file_is_reported_and_left_untouched(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, content);

        Assert.Throws<InvalidDataException>(() => ConnectionStore.Load(StorePath));
        Assert.Equal(content, File.ReadAllText(StorePath));
    }

    [Fact]
    public void Put_with_existing_id_moves_between_categories()
    {
        var store = ConnectionStore.Load(StorePath);
        var connection = new ConnectionProfile { Name = "s", Host = "h" };
        store.Put(connection, "A");
        store.Put(connection with { Name = "s2" }, "B");

        Assert.Empty(store.FindCategory("a")!.Connections);
        Assert.Equal("s2", Assert.Single(store.FindCategory("b")!.Connections).Name);
    }

    [Fact]
    public void Rejects_line_breaks_that_would_inject_options()
    {
        var valid = new ConnectionProfile { Name = "x", Host = "h", UserName = "ana" };
        Assert.Null(valid.Validate());
        Assert.NotNull((valid with { UserName = "ana\n/drive:x,/" }).Validate());
        Assert.NotNull((valid with { SharedFolders = ["/a\n/cert:ignore"] }).Validate());
    }

    [Theory]
    [InlineData("servidor1", 3389, true)]
    [InlineData("srv.cliente.local", 3390, true)]
    [InlineData("192.168.1.10", 3389, true)]
    [InlineData("fe80::1", 3389, true)]
    [InlineData("", 3389, false)]
    [InlineData("host con espacios", 3389, false)]
    [InlineData("host:3390", 3389, false)]
    [InlineData("servidor1", 0, false)]
    public void Validates_host_and_port(string host, int port, bool valid) =>
        Assert.Equal(valid, new ConnectionProfile { Name = "x", Host = host, Port = port }.Validate() is null);
}
