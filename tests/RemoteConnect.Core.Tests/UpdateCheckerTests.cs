namespace RemoteConnect.Core.Tests;

public class UpdateCheckerTests
{
    private static readonly Version Current = new(0, 9, 0, 0);

    [Theory]
    [InlineData("""{"tag_name":"v0.10.0"}""", "0.10.0")]
    [InlineData("""{"tag_name":"1.0.0"}""", "1.0.0")]
    [InlineData("""{"tag_name":"v0.9.0"}""", null)]
    [InlineData("""{"tag_name":"v0.8.5"}""", null)]
    [InlineData("""{"tag_name":"prueba"}""", null)]
    [InlineData("""{"tag_name":null}""", null)]
    [InlineData("""{"message":"Not Found"}""", null)]
    [InlineData("[]", null)]
    [InlineData("<html>Inicia sesión en la wifi</html>", null)]
    public void Only_reports_newer_versions(string json, string? expected) =>
        Assert.Equal(expected, UpdateChecker.ParseNewer(json, Current)?.ToString());

    [Fact]
    public async Task Being_offline_is_not_an_error() =>
        Assert.Null(await UpdateChecker.GetNewerAsync(Current, "http://127.0.0.1:1/"));
}
