using RemoteConnect.Core;

namespace RemoteConnect.Core.Tests;

public class FreeRdpTests
{
    private static readonly ConnectionProfile Connection = new() { Name = "Test", Host = "srv", UserName = @"DOM\ana" };

    private static IReadOnlyList<string> Build(ConnectionProfile connection, int scale = 100) =>
        FreeRdp.BuildArguments(connection, "p \"ñ\"", null, 42, 1000, 700, scale);

    [Fact]
    public void Adaptive_connection_follows_the_window()
    {
        var arguments = Build(Connection);
        Assert.Contains("/v:srv:3389", arguments);
        Assert.Contains(@"/u:DOM\ana", arguments);
        Assert.Contains("/p:p \"ñ\"", arguments);
        Assert.Contains("/parent-window:42", arguments);
        Assert.Contains("+dynamic-resolution", arguments);
        Assert.Contains("/w:1000", arguments);
        Assert.Contains("+clipboard", arguments);
        Assert.Contains("/cert:tofu", arguments);
        Assert.DoesNotContain(arguments, a => a.StartsWith("/drive") || a.StartsWith("/scale"));
    }

    [Fact]
    public void Fixed_resolution_is_scaled_instead()
    {
        var arguments = Build(Connection with { ResolutionMode = ResolutionMode.Fixed, FixedWidth = 1280, FixedHeight = 720 });
        Assert.Contains("/w:1280", arguments);
        Assert.Contains("/smart-sizing:1000x700", arguments);
        Assert.DoesNotContain("+dynamic-resolution", arguments);
    }

    [Fact]
    public void Shares_only_selected_folders_that_exist()
    {
        var folder = Directory.CreateTempSubdirectory("con espacio");
        try
        {
            var arguments = Build(Connection with
            {
                DriveSharing = DriveSharing.Selected, SharedFolders = [folder.FullName, folder.FullName, "/no/existe"],
            });
            var drives = arguments.Where(a => a.StartsWith("/drive:")).ToList();
            Assert.Equal(2, drives.Count);
            Assert.All(drives, d => Assert.EndsWith("," + folder.FullName, d));
            Assert.Equal(2, drives.Distinct().Count());
        }
        finally
        {
            folder.Delete();
        }
    }

    [Fact]
    public void Line_breaks_cannot_add_options()
    {
        Assert.Throws<ArgumentException>(() => Build(Connection with { UserName = "a\n/cert:ignore" }));
        Assert.Throws<ArgumentException>(() => FreeRdp.BuildArguments(Connection, "a\n/cert:ignore", null, 1, 1, 1, 100));
        Assert.All(Build(Connection with { Name = "a\n/cert:ignore" }), a => Assert.DoesNotContain('\n', a));
    }

    [Fact]
    public void Scales_on_high_density_screens() => Assert.Contains("/scale-desktop:150", Build(Connection, 150));

    [Theory]
    [InlineData(12, true)]
    [InlineData(134, false)]
    [InlineData(999, false)]
    public void Only_normal_endings_have_no_message(int code, bool normal) =>
        Assert.Equal(normal, FreeRdp.DescribeExit(code) is null);
}
