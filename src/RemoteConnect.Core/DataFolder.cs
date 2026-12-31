namespace RemoteConnect.Core;

/// <summary>Dónde se guardan las conexiones.</summary>
/// <param name="IsPortable">Están junto al programa, para llevarlas de un equipo a otro.</param>
public sealed record DataFolder(string Path, bool IsPortable)
{
    /// <summary>Si existe junto al programa, activa el modo portable.</summary>
    public const string PortableName = "RemoteConnect-datos";

    public static DataFolder Find(string? programFolder, string userFolder)
    {
        var portable = System.IO.Path.Combine(programFolder ?? "", PortableName);
        return programFolder is not null && Directory.Exists(portable)
            ? new DataFolder(portable, true)
            : new DataFolder(System.IO.Path.Combine(userFolder, "RemoteConnect"), false);
    }
}
