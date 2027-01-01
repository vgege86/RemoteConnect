using System.Globalization;
using System.Text;
using Xunit;

namespace RemoteConnect.Core.Tests;

public sealed class ScheduleAndLogTests : TempFolderTest
{
    private static readonly DateTimeOffset Nine = new(2027, 1, 4, 9, 0, 0, TimeSpan.FromHours(1));

    private static ConnectionProfile Web(string address) =>
        new ConnectionProfile { Name = "router", Protocol = ConnectionProtocol.Web }.WithWebAddress(address)!;

    [Theory]
    [InlineData("https://192.168.1.1", "192.168.1.1", 443, "")]
    [InlineData("http://nas:5000/webman/?a=1#x", "nas", 5000, "/webman/?a=1#x")]
    [InlineData("https://[fe80::1]:8443/", "fe80::1", 8443, "")]
    public void Web_addresses_are_split_and_rebuilt(string address, string host, int port, string path)
    {
        var web = Web(address);
        Assert.Equal((host, port, path), (web.Host, web.Port, web.WebPath));
        Assert.Null(web.Validate());
        Assert.Equal(address.TrimEnd('/'), web.Address);
    }

    [Theory]
    [InlineData("192.168.1.1")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://ana:secreto@nas/")]
    [InlineData("")]
    public void Other_addresses_are_rejected(string address) =>
        Assert.Null(new ConnectionProfile().WithWebAddress(address));

    [Theory]
    [InlineData("@otro.com/")]
    [InlineData(".otro.com")]
    [InlineData("/a b")]
    [InlineData("/\"&calc")]
    public void A_path_cannot_change_the_host(string path) =>
        Assert.NotNull((Web("https://nas") with { WebPath = path }).Validate());

    [Fact]
    public void A_password_for_https_is_not_kept_for_http()
    {
        Assert.True(Web("https://nas/a").HasSameTarget(Web("https://nas/b")));
        Assert.False(Web("https://nas:8080").HasSameTarget(Web("http://nas:8080")));
    }

    [Fact]
    public void Only_collections_with_webs_need_the_new_version()
    {
        string Export(ConnectionProfile c) => Encoding.UTF8.GetString(CollectionFile.Export(
            [new Category { Name = "A", Connections = [c] }], [], new FakeProtector(), null, out _));
        Assert.Contains("\"version\": 4", Export(new ConnectionProfile { Name = "a", Host = "a" }));
        var web = Export(Web("http://nas:5000/x"));
        Assert.Contains("\"version\": 5", web);
        Assert.Equal("http://nas:5000/x", CollectionFile.Import(Encoding.UTF8.GetBytes(web), null).Categories[0].Connections[0].Connection.Address);
    }

    [Fact]
    public void Schedules_are_saved_with_the_connections()
    {
        var store = ConnectionStore.Load(StorePath);
        store.Schedules.Add(new ScheduledCommand { Name = "Disco", Text = "df", Servers = [Guid.NewGuid()], Interval = 60 });
        store.Save();
        var loaded = Assert.Single(ConnectionStore.Load(StorePath).Schedules);
        Assert.Equal(("Disco", 60, 1), (loaded.Name, loaded.Interval, loaded.Servers.Count));
        Assert.Null(loaded.Validate());
        Assert.NotNull((loaded with { Servers = [] }).Validate());
        Assert.NotNull((loaded with { Interval = 0 }).Validate());
    }

    [Fact]
    public void The_log_pairs_starts_and_ends_and_survives_damage()
    {
        var path = Path.Combine(Folder, "accesos.jsonl");
        var log = new AccessLog(path);
        var first = log.Start("ACME", "servidor", "RDP", "srv", Nine);
        log.Start("ACME", "web", "SSH", "web", Nine.AddMinutes(5));
        log.End(first, Nine.AddMinutes(30));
        File.AppendAllText(path, "{dañada\n\n");

        var entries = log.Read();
        Assert.Equal(["web", "servidor"], entries.Select(e => e.Name));
        Assert.True(log.IsOpen(entries[0]));
        Assert.Equal(Nine.AddMinutes(30), entries[1].End);
        // Si se vuelve a abrir la aplicación, la que no se cerró no sigue abierta.
        Assert.False(new AccessLog(path).IsOpen(entries[0]));

        log.Clear();
        Assert.Equal("web", Assert.Single(log.Read()).Name);
    }

    [Fact]
    public void Simultaneous_sessions_count_once()
    {
        static Access Entry(int start, int? end) =>
            new(Guid.NewGuid(), Nine.AddMinutes(start), end is { } e ? Nine.AddMinutes(e) : null, "", "", "", "");
        Access[] entries = [Entry(0, 60), Entry(10, 20), Entry(50, 90), Entry(120, 130), Entry(200, null)];
        Assert.Equal(TimeSpan.FromMinutes(100), AccessLog.GetTotalTime(entries, a => a.End));
        Assert.Equal(TimeSpan.Zero, AccessLog.GetTotalTime([], a => a.End));
    }

    [Fact]
    public void Csv_opens_in_excel_without_running_formulas()
    {
        var csv = Encoding.UTF8.GetString(AccessLog.ToCsv(
            [new Access(Guid.NewGuid(), Nine, Nine.AddSeconds(90), "Peña \"SL\"", "=1+1", "RDP", "srv")], new CultureInfo("es-ES")));
        Assert.StartsWith("\uFEFF\"Inicio\";\"Fin\"", csv);
        Assert.Contains(";\"1,5\";\"Peña \"\"SL\"\"\";\"'=1+1\";", csv);
    }

    [Theory]
    [InlineData("\e[1;31mrojo\e[0m normal\r\n", "rojo normal")]
    [InlineData("\e]0;título\a$ ls\r\n", "$ ls")]
    [InlineData("\e]0;título\e\\$ ls\r\n", "$ ls")]
    [InlineData("$ lsx\b\e[K -l\r\n", "$ ls -l")]
    [InlineData("10%\r50%\r100%\r\n", "100%")]
    [InlineData("a\tb\r\n", "a       b")]
    [InlineData("\e(Bhola\r\n", "hola")]
    [InlineData("antes\e[?1049hpantalla\r\n\e[?1049l después\r\n", "antes después")]
    [InlineData("$ hla\e[2D\e[1@o\r\n", "$ hola")]
    public void Console_output_becomes_plain_text(string output, string expected)
    {
        Assert.Equal(expected + Environment.NewLine, new TerminalText().Append(Encoding.UTF8.GetBytes(output)));
        // Igual si llega en trozos, también a mitad de un carácter o de una secuencia.
        var pieces = new TerminalText();
        Assert.Equal(expected + Environment.NewLine, string.Concat(Encoding.UTF8.GetBytes(output).Select(b => pieces.Append([b]))));
    }

    [Fact]
    public void The_last_line_is_not_lost()
    {
        var text = new TerminalText();
        Assert.Equal("", text.Append("sin terminar"u8));
        Assert.Equal("sin terminar" + Environment.NewLine, text.Flush());
        Assert.Equal("", text.Flush());
    }
}
