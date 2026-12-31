using System.Net;

namespace RemoteConnect.Core.Tests;

public class ShortcutTests : TempFolderTest
{
    private string RecentPath => Path.Combine(Folder, "recent.json");

    [Fact]
    public void Recent_connections_are_ordered_unique_and_limited()
    {
        var ids = Enumerable.Range(0, 25).Select(_ => Guid.NewGuid()).ToList();
        var recent = new RecentConnections(RecentPath);
        ids.ForEach(recent.Add);
        recent.Add(ids[10]);

        var reloaded = new RecentConnections(RecentPath).Ids;

        Assert.Equal(20, reloaded.Count);
        Assert.Equal([ids[10], ids[24], ids[23]], reloaded.Take(3));
        Assert.Single(reloaded, id => id == ids[10]);
    }

    [Fact]
    public void Damaged_or_unwritable_recent_files_are_not_a_problem()
    {
        File.WriteAllText(RecentPath, "{");
        Assert.Empty(new RecentConnections(RecentPath).Ids);

        var recent = new RecentConnections(Path.Combine(Folder, "no existe", "recent.json"));
        recent.Add(Guid.NewGuid());
        Assert.Single(recent.Ids);
    }

    [Fact]
    public void Favorites_are_personal_when_exporting_and_importing()
    {
        var protector = new FakeProtector();
        var theirs = new Category { Name = "A", Connections = [new() { Name = "x", Host = "x", Favorite = true }, new() { Name = "y", Host = "y" }] };
        var file = CollectionFile.Import(CollectionFile.Export([theirs], [], protector, null, out _), null);
        var store = ConnectionStore.Load(StorePath);
        store.Put(new ConnectionProfile { Name = "y", Host = "y", Favorite = true }, "A");

        CollectionImporter.Merge(store, file, protector, DuplicateAction.Replace);

        Assert.Equal("y", Assert.Single(store.Categories[0].Connections, c => c.Favorite).Name);
    }

    [Fact]
    public void Importing_keeps_the_notes_unless_the_file_brings_others()
    {
        var protector = new FakeProtector();
        var theirs = new Category { Name = "A", Connections = [new() { Name = "x", Host = "x", Notes = "suyas\nñ" }, new() { Name = "y", Host = "y" }] };
        var file = CollectionFile.Import(CollectionFile.Export([theirs], [], protector, null, out _), null);
        var store = ConnectionStore.Load(StorePath);
        store.Put(new ConnectionProfile { Name = "x", Host = "x", Notes = "mías" }, "A");
        store.Put(new ConnectionProfile { Name = "y", Host = "y", Notes = "mías" }, "A");

        CollectionImporter.Merge(store, file, protector, DuplicateAction.Replace);

        Assert.Equal(["suyas\nñ", "mías"], store.Categories[0].Connections.OrderBy(c => c.Name).Select(c => c.Notes));
    }

    [Theory]
    [InlineData("00:1a:2B:3c:4D:5e")]
    [InlineData("00-1A-2B-3C-4D-5E")]
    [InlineData("001a.2b3c.4d5e")]
    [InlineData("001A2B3C4D5E")]
    public void Accepts_the_usual_mac_formats(string text) =>
        Assert.Equal([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E], WakeOnLan.ParseMac(text)!);

    [Theory]
    [InlineData("00:1a:2b:3c:4d")]
    [InlineData("00:1a:2b:3c:4d:5g")]
    [InlineData("hola")]
    public void Rejects_other_macs(string text)
    {
        Assert.Null(WakeOnLan.ParseMac(text));
        Assert.NotNull(new ConnectionProfile { Name = "x", Host = "x", MacAddress = text }.Validate());
    }

    [Fact]
    public void Builds_the_magic_packet_and_the_broadcast_address()
    {
        byte[] mac = [1, 2, 3, 4, 5, 6];
        var packet = WakeOnLan.BuildPacket(mac);

        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xFF, b));
        Assert.All(packet[6..].Chunk(6), chunk => Assert.Equal(mac, chunk));
        Assert.Equal(IPAddress.Parse("10.1.3.255"), WakeOnLan.GetBroadcast(IPAddress.Parse("10.1.2.7"), IPAddress.Parse("255.255.254.0")));
    }
}
