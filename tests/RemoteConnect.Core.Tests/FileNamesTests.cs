namespace RemoteConnect.Core.Tests;

public class FileNamesTests
{
    [Theory]
    [InlineData("/", "a", "/a")]
    [InlineData("/home/ana", "a b", "/home/ana/a b")]
    public void Combines_remote_paths(string folder, string name, string expected) =>
        Assert.Equal(expected, FileNames.CombineRemote(folder, name));

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/home", "/")]
    [InlineData("/home/ana/", "/home")]
    public void Finds_the_parent(string path, string expected) => Assert.Equal(expected, FileNames.RemoteParent(path));

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("../../etc/passwd")]
    [InlineData("/etc/passwd")]
    public void Names_that_could_leave_the_folder_are_rejected(string name)
    {
        Assert.Null(FileNames.ToLocal(name, windows: false, []));
        Assert.Null(FileNames.ToLocal(name, windows: true, []));
        Assert.False(FileNames.IsValidRemote(name));
    }

    [Theory]
    [InlineData(@"..\..\x", ".._.._x")]
    [InlineData("C:x", "C_x")]
    [InlineData("a:b?.txt", "a_b_.txt")]
    [InlineData("nota. ", "nota__")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("normal ñ.txt", "normal ñ.txt")]
    public void Names_are_adapted_to_windows(string name, string expected)
    {
        Assert.Equal(expected, FileNames.ToLocal(name, windows: true, FileNames.CreateUsedSet(true)));
        Assert.Equal(name, FileNames.ToLocal(name, windows: false, FileNames.CreateUsedSet(false)));
    }

    [Fact]
    public void Different_remote_files_never_share_a_local_name()
    {
        var used = FileNames.CreateUsedSet(windows: true);
        Assert.Equal(["Nota.txt", "nota (2).txt", "a_b", "a_b (2)"],
            new[] { "Nota.txt", "nota.txt", "a:b", "a?b" }.Select(n => FileNames.ToLocal(n, true, used)));
    }

    [Fact]
    public void Formats_sizes()
    {
        Assert.Equal("0 B", FileNames.FormatSize(0));
        Assert.Equal("1023 B", FileNames.FormatSize(1023));
        Assert.Equal("1 KB", FileNames.FormatSize(1024));
        Assert.Equal("3 GB", FileNames.FormatSize(3L << 30));
    }
}
