namespace RemoteConnect.Core;

/// <summary>Comando que se lanza cada cierto tiempo en varios servidores para avisar si falla.</summary>
public sealed record ScheduledCommand
{
    public const int MinInterval = 1;
    public const int MaxInterval = 7 * 24 * 60;

    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";

    /// <summary>Una o varias líneas; no va cifrado. Falla si termina con un código distinto de 0.</summary>
    public string Text { get; init; } = "";

    /// <summary>Conexiones SSH en las que se lanza; puede haber alguna que ya no exista.</summary>
    public IReadOnlyList<Guid> Servers { get; init; } = [];

    /// <summary>Minutos entre una vez y la siguiente.</summary>
    public int Interval { get; init; } = 15;

    public bool Enabled { get; init; } = true;

    /// <summary>Devuelve el primer problema que impide guardarlo, o <c>null</c>.</summary>
    public string? Validate() =>
        new SavedCommand { Name = Name, Text = Text }.Validate()
        ?? (Servers.Count == 0 ? "Marca al menos un servidor."
            : Interval is < MinInterval or > MaxInterval ? "El intervalo debe estar entre un minuto y una semana."
            : null);
}
