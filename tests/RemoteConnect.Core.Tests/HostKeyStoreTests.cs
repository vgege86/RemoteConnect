namespace RemoteConnect.Core.Tests;

public class HostKeyStoreTests : TempFolderTest
{
    [Fact]
    public void Remembers_trusted_keys_per_host_and_port()
    {
        var path = Path.Combine(Folder, "known_hosts.json");
        var store = new HostKeyStore(path);
        Assert.Equal(HostKeyStatus.Unknown, store.Check("srv", 22, "abc"));

        store.Trust("srv", 22, "abc");

        var reopened = new HostKeyStore(path);
        Assert.Equal(HostKeyStatus.Trusted, reopened.Check("SRV", 22, "abc"));
        Assert.Equal(HostKeyStatus.Changed, reopened.Check("srv", 22, "otra"));
        Assert.Equal(HostKeyStatus.Unknown, reopened.Check("srv", 2222, "abc"));
    }

    [Fact]
    public void Damaged_file_is_not_treated_as_empty()
    {
        var path = Path.Combine(Folder, "known_hosts.json");
        File.WriteAllText(path, "{");

        Assert.Throws<InvalidDataException>(() => new HostKeyStore(path).Check("srv", 22, "abc"));
    }
}
