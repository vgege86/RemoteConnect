namespace RemoteConnect.Core.Tests;

public class TunnelTests : TempFolderTest
{
    private readonly FakeProtector _protector = new();

    private static ConnectionProfile Ssh(string name, Guid? tunnel = null) =>
        new() { Protocol = ConnectionProtocol.Ssh, Name = name, Host = name, Port = 22, UserName = "u", TunnelId = tunnel };

    private ConnectionStore Store(params ConnectionProfile[] connections)
    {
        var store = ConnectionStore.Load(StorePath);
        foreach (var connection in connections)
            store.Put(connection, "A");
        return store;
    }

    [Fact]
    public void Path_goes_from_this_computer_to_the_target()
    {
        var outer = Ssh("fuera");
        var inner = Ssh("dentro", outer.Id);
        var target = new ConnectionProfile { Name = "rdp", Host = "srv", TunnelId = inner.Id };
        var store = Store(target, inner, outer);

        Assert.Equal(["fuera", "dentro"], store.GetTunnelPath(target).Select(c => c.Name));
        Assert.Empty(store.GetTunnelPath(outer));
    }

    [Fact]
    public void Missing_non_ssh_or_circular_tunnels_are_errors()
    {
        var rdp = new ConnectionProfile { Name = "rdp", Host = "srv" };
        var a = Ssh("a");
        var b = Ssh("b", a.Id);
        a = a with { TunnelId = b.Id };
        var store = Store(rdp, a, b);

        Assert.Throws<InvalidDataException>(() => store.GetTunnelPath(Ssh("x", Guid.NewGuid())));
        Assert.Throws<InvalidDataException>(() => store.GetTunnelPath(Ssh("x", rdp.Id)));
        Assert.Throws<InvalidDataException>(() => store.GetTunnelPath(Ssh("x", a.Id)));
    }

    [Fact]
    public void Offers_only_tunnels_that_do_not_form_a_circle()
    {
        var a = Ssh("a");
        var b = Ssh("b", a.Id);
        var c = Ssh("c", b.Id);
        var store = Store(a, b, c, new ConnectionProfile { Name = "rdp", Host = "srv" });

        Assert.Empty(store.GetPossibleTunnels(a));
        Assert.Equal(["a"], store.GetPossibleTunnels(b).Select(t => t.Name));
        Assert.Equal(["b"], store.GetTunnelUsers(a.Id).Select(t => t.Name));
    }

    [Theory]
    [InlineData(DuplicateAction.KeepBoth)]
    [InlineData(DuplicateAction.Replace)]
    [InlineData(DuplicateAction.Skip)]
    public void Import_links_connections_to_the_imported_or_existing_tunnel(DuplicateAction action)
    {
        var tunnel = Ssh("puente");
        var target = new ConnectionProfile { Name = "rdp", Host = "srv", TunnelId = tunnel.Id };
        var source = new Category { Name = "A", Connections = [target, tunnel] };
        var imported = CollectionFile.Import(CollectionFile.Export([source], [], _protector, null, out _), null);
        var existing = Ssh("puente");
        var store = Store(existing);

        CollectionImporter.Merge(store, imported, _protector, action);

        var linked = Assert.Single(store.GetTunnelPath(store.Categories[0].Connections.Single(c => c.Name == "rdp")));
        Assert.Equal("puente", linked.Name);
        Assert.Equal(action != DuplicateAction.KeepBoth, linked.Id == existing.Id);
    }

    [Fact]
    public void Import_never_turns_a_tunnelled_connection_into_a_direct_one()
    {
        var lost = new ConnectionProfile { Name = "rdp", Host = "srv", TunnelId = Guid.NewGuid() };
        var store = Store();

        CollectionImporter.Merge(store, new([new("A", [new(lost)])]), _protector, DuplicateAction.KeepBoth);

        Assert.Throws<InvalidDataException>(() => store.GetTunnelPath(store.Categories[0].Connections[0]));
    }

    [Fact]
    public void Replacing_the_tunnel_does_not_keep_the_saved_password()
    {
        var mine = new ConnectionProfile { Name = "rdp", Host = "srv", ProtectedPassword = _protector.Protect("s3creta") };
        var store = Store(mine);
        var other = Ssh("ajeno");

        CollectionImporter.Merge(store,
            new([new("A", [new(mine with { TunnelId = other.Id, ProtectedPassword = null }), new(other)])]), _protector, DuplicateAction.Replace);

        Assert.Null(store.Find(mine.Id)!.ProtectedPassword);
    }

    [Fact]
    public void Local_address_is_stable_per_target()
    {
        var connection = new ConnectionProfile { Host = "srv" };
        var (host, port) = LocalTunnelAddress.For(connection);

        Assert.Equal((host, port), LocalTunnelAddress.For(connection with { Name = "otro", Host = "SRV" }));
        Assert.NotEqual((host, port), LocalTunnelAddress.For(connection with { Host = "srv2" }));
        Assert.StartsWith("127.", host);
        Assert.InRange(port, 20_000, 32_000);
    }
}
