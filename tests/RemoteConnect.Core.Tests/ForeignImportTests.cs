using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace RemoteConnect.Core.Tests;

public class ForeignImportTests : TempFolderTest
{
    private static ConnectionProfile Single(ForeignCollection read) => Assert.Single(Assert.Single(read.Categories).Connections).Connection;

    /// <summary>Como cifra mRemoteNG.</summary>
    private static string Encrypt(string text, string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16), nonce = RandomNumberGenerator.GetBytes(16), plain = Encoding.UTF8.GetBytes(text);
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 1000, HashAlgorithmName.SHA1, 32);
        var cipher = new GcmBlockCipher(new AesEngine());
        cipher.Init(true, new AeadParameters(new KeyParameter(key), 128, nonce, salt));
        var data = new byte[cipher.GetOutputSize(plain.Length)];
        cipher.DoFinal(data, cipher.ProcessBytes(plain, 0, plain.Length, data, 0));
        return Convert.ToBase64String([.. salt, .. nonce, .. data]);
    }

    private static string MRemote(string nodes, string password = "mR3m", bool full = false) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <mrng:Connections xmlns:mrng="http://mremoteng.org" Name="Connections" Export="false" EncryptionEngine="AES" BlockCipherMode="GCM"
          KdfIterations="1000" FullFileEncryption="{full}" Protected="{Encrypt("ThisIsNotProtected", password)}" ConfVersion="2.6">{(full ? Encrypt(nodes, password) : nodes)}</mrng:Connections>
        """;

    private static string Nodes(string password = "mR3m") => $"""
        <Node Name="ACME" Type="Container" Username="admin" Domain="CORP" Password="{Encrypt("de la carpeta", password)}" InheritUsername="false">
          <Node Name="Producción" Type="Container" Username="otro" Domain="X" InheritUsername="true" InheritDomain="true" InheritPassword="true">
            <Node Name="srv1" Type="Connection" Descr="Ficheros" Hostname="10.0.0.1" Protocol="RDP" Port="3390" Username="" Password=""
              InheritUsername="true" InheritDomain="true" InheritPassword="true" RedirectDiskDrives="true" RedirectClipboard="False" MacAddress="00:1a:2b:3c:4d:5e" />
          </Node>
          <Node Name="web" Type="Connection" Hostname="web.acme.com" Protocol="SSH2" Port="22" Username="root" Password="{Encrypt("s3creta ñ", password)}" />
        </Node>
        <Node Name="suelta" Type="Connection" Hostname="pc" Protocol="VNC" Port="5901" Username="ignorado" Password="" />
        <Node Name="router" Type="Connection" Hostname="10.0.0.254" Protocol="HTTPS" Port="443" />
        <Node Name="antigua" Type="Connection" Hostname="10.0.0.9" Protocol="Telnet" Port="23" />
        <Node Name="rota" Type="Connection" Hostname="no válido!" Protocol="RDP" Port="3389" />
        """;

    private static void AssertNodes(ForeignCollection read)
    {
        Assert.Equal(["ACME / Producción", "ACME", "mRemoteNG"], read.Categories.Select(c => c.Name));
        var (srv, password) = read.Categories[0].Connections[0];
        Assert.Equal((ConnectionProtocol.Rdp, "srv1", "Ficheros", "10.0.0.1", 3390, @"CORP\admin"),
            (srv.Protocol, srv.Name, srv.Description, srv.Host, srv.Port, srv.UserName));
        Assert.Equal((DriveSharing.All, false, "00:1a:2b:3c:4d:5e"), (srv.DriveSharing, srv.ShareClipboard, srv.MacAddress));
        Assert.Equal("de la carpeta", password);
        Assert.Equal(("root", "s3creta ñ"), (read.Categories[1].Connections[0].Connection.UserName, read.Categories[1].Connections[0].Password));
        var vnc = read.Categories[2].Connections[0];
        Assert.Equal((ConnectionProtocol.Vnc, 5901, "", null), (vnc.Connection.Protocol, vnc.Connection.Port, vnc.Connection.UserName, vnc.Password));
        Assert.Equal("https://10.0.0.254", read.Categories[2].Connections[1].Connection.Address);
        Assert.Equal(["antigua", "rota"], read.Skipped.Select(s => s.Split(':')[0]));
        Assert.Empty(read.Unreadable);
    }

    [Fact]
    public void Reads_mremote_folders_inheritance_and_passwords()
    {
        Assert.True(MRemoteFile.IsMRemoteFile(MRemote(Nodes())));
        AssertNodes(MRemoteFile.Read(MRemote(Nodes()), null));
        AssertNodes(MRemoteFile.Read(MRemote(Nodes(), full: true), null));
    }

    [Fact]
    public void Asks_for_the_mremote_password_when_it_is_not_the_usual_one()
    {
        var file = MRemote(Nodes("mía"), "mía");
        Assert.Throws<CollectionPasswordException>(() => MRemoteFile.Read(file, null));
        Assert.Throws<CollectionPasswordException>(() => MRemoteFile.Read(file, "otra"));
        AssertNodes(MRemoteFile.Read(file, "mía"));
    }

    [Fact]
    public void Old_mremote_files_are_read_without_passwords()
    {
        var read = MRemoteFile.Read("""
            <Connections Name="C" Protected="AAAA" ConfVersion="2.5">
              <Node Name="a" Type="Connection" Hostname="a" Protocol="RDP" Port="3389" Password="AAAA" />
            </Connections>
            """, null);
        Assert.Equal("a", Single(read).Name);
        Assert.Equal(["a"], read.Unreadable);
    }

    [Fact]
    public void Reads_mremote_gateways_and_their_accounts()
    {
        var read = MRemoteFile.Read(MRemote($"""
            <Node Name="a" Type="Connection" Hostname="a" Protocol="RDP" Port="3389" RDGatewayUsageMethod="Always" RDGatewayHostname="gw:8443"
              RDGatewayUseConnectionCredentials="No" RDGatewayUsername="puerta" RDGatewayDomain="CORP" RDGatewayPassword="{Encrypt("clave", "mR3m")}" />
            <Node Name="b" Type="Connection" Hostname="b" Protocol="RDP" Port="3389" RDGatewayUsageMethod="Detect" RDGatewayHostname="gw"
              RDGatewayUseConnectionCredentials="Yes" RDGatewayUsername="puerta" />
            <Node Name="c" Type="Connection" Hostname="c" Protocol="RDP" Port="3389" RDGatewayUsageMethod="Never" RDGatewayHostname="gw" />
            """), null).Complete(null);
        var all = read.Categories[0].Connections.ConvertAll(c => c.Connection);
        var (credential, password) = Assert.Single(read.Credentials!);
        Assert.Equal((@"CORP\puerta", "clave"), (credential.UserName, password));
        Assert.Equal(("gw", 8443, credential.Id), (all[0].GatewayHost, all[0].GatewayPort, all[0].GatewayCredentialId));
        Assert.Equal(("gw", 443, null), (all[1].GatewayHost, all[1].GatewayPort, all[1].GatewayCredentialId));
        Assert.Equal("", all[2].GatewayHost);
    }

    [Theory]
    [InlineData("<otro/>")]
    [InlineData("{}")]
    [InlineData("<Connections")]
    [InlineData("<!DOCTYPE a [<!ENTITY b \"c\">]><Connections>&b;</Connections>")]
    public void Other_files_are_not_from_mremote(string text) => Assert.False(MRemoteFile.IsMRemoteFile(text));

    [Fact]
    public void Reads_rdp_files()
    {
        var read = RdpFile.Read(
        [
            ("Servidor 1.rdp", "screen mode id:i:2\r\nfull address:s:10.0.0.5:3390\r\nusername:s:ana\r\ndomain:s:CORP\r\nredirectprinters:i:1\r\nredirectclipboard:i:0\r\ndrivestoredirect:s:C:\\;d:;DynamicDrives\r\n"),
            ("b.rdp", "full address:s:[::1]:3391\nserver port:i:1\nusername:s:X\\ana\ndomain:s:CORP\ndrivestoredirect:s:*"),
            ("c.rdp", "full address:s:srv\nserver port:i:4000"),
            ("vacío.rdp", "x"),
            ("puerta.rdp", "full address:s:srv\ngatewayhostname:s:gw\ngatewayusagemethod:i:1"),
            ("directa.rdp", "full address:s:srv\ngatewayhostname:s:gw\ngatewayusagemethod:i:4"),
        ]);
        var all = Assert.Single(read.Categories).Connections.ConvertAll(c => c.Connection);
        Assert.Equal(("Servidor 1", "10.0.0.5", 3390, @"CORP\ana", true, false), (all[0].Name, all[0].Host, all[0].Port, all[0].UserName, all[0].SharePrinters, all[0].ShareClipboard));
        Assert.Equal([@"C:\", @"D:\"], all[0].SharedFolders);
        Assert.Equal(("::1", 3391, @"X\ana", DriveSharing.All), (all[1].Host, all[1].Port, all[1].UserName, all[1].DriveSharing));
        Assert.Equal(("srv", 4000, DriveSharing.None), (all[2].Host, all[2].Port, all[2].DriveSharing));
        Assert.Equal(("gw", 443), (all[3].GatewayHost, all[3].GatewayPort));
        Assert.Equal("", all[4].GatewayHost);
        Assert.Equal(["vacío"], read.Skipped.Select(s => s.Split(':')[0]));
    }

    [Fact]
    public void Reads_putty_registry_files_and_completes_the_user()
    {
        const string File = """
            Windows Registry Editor Version 5.00

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions]

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\Default%20Settings]
            "HostName"=""

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\Web%20ACME]
            "HostName"="ana@web.acme.com"
            "Protocol"="ssh"
            "PortNumber"=dword:000008ae
            "PublicKeyFile"="C:\\claves\\ana.ppk"

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\sin]
            "HostName"="10.0.0.9"

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\viejo]
            "HostName"="10.0.0.8"
            "Protocol"="telnet"
            """;
        Assert.True(PuttySessions.IsRegistryFile(File));
        var read = PuttySessions.ReadRegistryFile(File);
        Assert.Equal(1, read.MissingUsers);
        Assert.Equal("viejo: es de tipo telnet.", Assert.Single(read.Skipped));

        var all = Assert.Single(read.Complete("root").Categories).Connections.ConvertAll(c => c.Connection);
        Assert.Equal(("Web ACME", "web.acme.com", 2222, "ana", @"C:\claves\ana.ppk"), (all[0].Name, all[0].Host, all[0].Port, all[0].UserName, all[0].PrivateKeyPath));
        Assert.Equal(("sin", 22, "root"), (all[1].Name, all[1].Port, all[1].UserName));
        Assert.All(all, c => Assert.Null(c.Validate()));
        Assert.Equal("Web ACME", Assert.Single(Assert.Single(read.Complete(null).Categories).Connections).Connection.Name);
    }

    [Fact]
    public void Reads_the_putty_folder_of_linux()
    {
        Assert.Empty(PuttySessions.ReadFolder(Path.Combine(Folder, "no existe")).Categories);
        File.WriteAllText(Path.Combine(Folder, "mi%20web"), "Present=1\nHostName=web\nProtocol=ssh\nPortNumber=2200\nUserName=ana\n");
        var connection = Single(PuttySessions.ReadFolder(Folder));
        Assert.Equal(("mi web", "web", 2200, "ana"), (connection.Name, connection.Host, connection.Port, connection.UserName));
    }

    [Fact]
    public void Settings_survive_and_damaged_ones_are_ignored()
    {
        var path = Path.Combine(Folder, "settings.json");
        Assert.Equal(new AppSettings(), AppSettings.Load(path));
        new AppSettings { AutoLockMinutes = 5, CheckHosts = false }.Save(path);
        Assert.Equal(new AppSettings { AutoLockMinutes = 5, CheckHosts = false }, AppSettings.Load(path));
        File.WriteAllText(path, "{");
        Assert.Equal(new AppSettings(), AppSettings.Load(path));
    }

    [Fact]
    public async Task Hosts_are_checked_without_logging_in()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var rdp = new ConnectionProfile { Name = "x", Host = "127.0.0.1", Port = port };
        Assert.Equal(HostStatus.Online, await HostProbe.CheckAsync(rdp));
        listener.Stop();
        Assert.Equal(HostStatus.Offline, await HostProbe.CheckAsync(rdp));
        Assert.Equal(HostStatus.Unknown, await HostProbe.CheckAsync(rdp with { TunnelId = Guid.NewGuid() }));
    }

    [Fact]
    public void Decrypts_a_password_written_by_mremote() => Assert.Equal("thXLHM96BeKL0ER2", MRemoteFile.Decrypt(
        "aEWNFV5uGcjUHF0uS17QTdT9kVqtKCPeoC0Nw5dmaPFjNQ2kt/zO5xDqE4HdVmHAowVRdC7emf7lWWA10dQKiw==", "mR3m", 1000));
}
