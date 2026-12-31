using System.Text.Json;

namespace RemoteConnect.Core;

/// <summary>Mira si hay una versión publicada más nueva. No envía ningún dato ni descarga nada.</summary>
public static class UpdateChecker
{
    public const string LatestReleasePage = "https://github.com/vgege86/RemoteConnect/releases/latest";

    private const string LatestReleaseApi = "https://api.github.com/repos/vgege86/RemoteConnect/releases/latest";

    /// <returns>La versión nueva; <c>null</c> si no la hay o no se ha podido saber (sin conexión, por ejemplo).</returns>
    public static async Task<Version?> GetNewerAsync(Version current, string api = LatestReleaseApi)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            // GitHub rechaza las peticiones que no se identifican.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RemoteConnect");
            return ParseNewer(await client.GetStringAsync(api), current);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    internal static Version? ParseNewer(string json, Version current)
    {
        try
        {
            using var release = JsonDocument.Parse(json);
            return release.RootElement.ValueKind == JsonValueKind.Object
                && release.RootElement.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String
                && Version.TryParse(tag.GetString()!.TrimStart('v'), out var latest)
                && latest > new Version(current.Major, current.Minor, Math.Max(current.Build, 0))
                    ? latest
                    : null;
        }
        catch (JsonException)
        {
            // Una red con página de acceso, por ejemplo, contesta con HTML.
            return null;
        }
    }
}
