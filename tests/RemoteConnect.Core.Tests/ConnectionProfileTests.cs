namespace RemoteConnect.Core.Tests;

public class ConnectionProfileTests : TempFolderTest
{
    [Theory]
    [InlineData(ConnectionProtocol.Rdp, 3389)]
    [InlineData(ConnectionProtocol.Vnc, 5900)]
    [InlineData(ConnectionProtocol.Ssh, 22)]
    public void Address_omits_the_usual_port_of_each_protocol(ConnectionProtocol protocol, int port)
    {
        var connection = new ConnectionProfile { Protocol = protocol, Host = "srv", Port = port };

        Assert.Equal("srv", connection.Address);
        Assert.Equal($"srv:{port + 1}", (connection with { Port = port + 1 }).Address);
    }

    [Fact]
    public void Ssh_requires_a_user()
    {
        var connection = new ConnectionProfile { Protocol = ConnectionProtocol.Ssh, Name = "a", Host = "srv", Port = 22 };

        Assert.NotNull(connection.Validate());
        Assert.Null((connection with { UserName = "ana" }).Validate());
    }

    [Fact]
    public void Password_of_one_protocol_is_not_reused_for_another()
    {
        var rdp = new ConnectionProfile { Host = "srv", Port = 5000 };

        Assert.False(rdp.HasSameTarget(rdp with { Protocol = ConnectionProtocol.Vnc }));
    }

    [Fact]
    public void Files_from_the_first_version_load_as_rdp()
    {
        var path = Path.Combine(Folder, "connections.json");
        File.WriteAllText(path, """{"version":1,"categories":[{"name":"A","connections":[{"name":"x","host":"srv","port":3389}]}]}""");

        var connection = ConnectionStore.Load(path).Categories.Single().Connections.Single();

        Assert.Equal(ConnectionProtocol.Rdp, connection.Protocol);
        Assert.Equal("", connection.PrivateKeyPath);
    }
}
