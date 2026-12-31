using RemoteConnect.Core;

namespace RemoteConnect.Core.Tests;

public class KeyFileProtectorTests : TempFolderTest
{
    private string KeyPath => StorePath + ".key";

    [Fact]
    public void Round_trips_with_the_same_key_file()
    {
        var secret = new KeyFileProtector(KeyPath).Protect("contraseña ñ");
        Assert.Equal("contraseña ñ", new KeyFileProtector(KeyPath).Unprotect(secret));
        Assert.NotEqual(secret, new KeyFileProtector(KeyPath).Protect("contraseña ñ"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("%%%")]
    [InlineData("AAAA")]
    public void Garbage_is_not_decrypted(string value) => Assert.Null(new KeyFileProtector(KeyPath).Unprotect(value));

    [Fact]
    public void Another_key_cannot_decrypt()
    {
        var secret = new KeyFileProtector(KeyPath).Protect("x");
        Assert.Null(new KeyFileProtector(KeyPath + "2").Unprotect(secret));
    }

    [Fact]
    public void Key_file_is_private()
    {
        _ = new KeyFileProtector(KeyPath);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(KeyPath));
    }

    [Fact]
    public void Damaged_key_is_reported_and_not_replaced()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        File.WriteAllText(KeyPath, "corta");
        Assert.Throws<InvalidDataException>(() => new KeyFileProtector(KeyPath));
        Assert.Equal("corta", File.ReadAllText(KeyPath));
    }
}
