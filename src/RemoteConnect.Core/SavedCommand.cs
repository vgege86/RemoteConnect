namespace RemoteConnect.Core;

/// <summary>Orden que se repite en los servidores SSH.</summary>
public sealed record SavedCommand
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";

    /// <summary>Una o varias líneas; no va cifrado.</summary>
    public string Text { get; init; } = "";

    /// <summary>Devuelve el primer problema que impide guardarlo o importarlo, o <c>null</c>.</summary>
    public string? Validate() =>
        string.IsNullOrWhiteSpace(Name) ? "El nombre es obligatorio."
        : string.IsNullOrWhiteSpace(Text) ? "Escribe el comando."
        // Un carácter de control podría hacer en la consola algo distinto de lo que se ve.
        : Text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ? "El comando contiene caracteres no válidos."
        : null;
}
