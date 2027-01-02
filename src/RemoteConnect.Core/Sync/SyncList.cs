namespace RemoteConnect.Core;

/// <summary>Lista que se mantiene igual en varios equipos a través de una carpeta; véase <see cref="SyncFolder"/>.</summary>
public sealed record SyncList
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Folder { get; init; }

    /// <summary>Contraseña de la lista, cifrada con <see cref="ISecretProtector"/>; si falta, hay que volver a escribirla.</summary>
    public string? ProtectedPassword { get; init; }

    public required int Iterations { get; init; }
    public required byte[] Salt { get; init; }

    /// <summary>Lista personal: todo lo que no esté en otra lista. Si no, solo <see cref="Categories"/>.</summary>
    public bool Everything { get; init; }

    public bool SharePasswords { get; init; }

    public IReadOnlyList<Guid> Categories { get; init; } = [];

    /// <summary>Distingue a este equipo entre los que usan la lista.</summary>
    public Guid Device { get; init; } = Guid.NewGuid();
}
