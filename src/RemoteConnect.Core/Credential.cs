namespace RemoteConnect.Core;

/// <summary>Usuario y contraseña que comparten varias conexiones.</summary>
public sealed record Credential
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";

    /// <summary>Como <see cref="ConnectionProfile.UserName"/>; puede faltar, porque VNC no lo usa.</summary>
    public string UserName { get; init; } = "";

    /// <summary>Contraseña cifrada con <see cref="ISecretProtector"/>; sin ella se pregunta al conectar.</summary>
    public string? ProtectedPassword { get; init; }

    /// <summary>Devuelve el primer problema que impide guardarla o importarla, o <c>null</c>.</summary>
    public string? Validate() =>
        string.IsNullOrWhiteSpace(Name) ? "El nombre es obligatorio."
        : UserName.Any(char.IsControl) ? "El usuario contiene caracteres no válidos."
        : null;
}
