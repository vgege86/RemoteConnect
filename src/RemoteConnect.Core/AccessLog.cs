using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RemoteConnect.Core;

/// <summary>Una sesión con un equipo.</summary>
/// <param name="End"><c>null</c> si sigue abierta o si la aplicación no llegó a apuntar el final.</param>
/// <param name="Category">Nombre del cliente o categoría en aquel momento.</param>
/// <param name="Kind">RDP, SSH, ficheros…</param>
public sealed record Access(Guid Id, DateTimeOffset Start, DateTimeOffset? End, string Category, string Name, string Kind, string Address);

/// <summary>
/// Cuándo se ha entrado en cada equipo. Solo se añaden líneas, una al empezar y otra al terminar, para no perder nada si
/// la aplicación se cierra de golpe.
/// </summary>
public sealed class AccessLog(string path)
{
    private static readonly JsonSerializerOptions LineOptions = new(JsonDefaults.Options) { WriteIndented = false };

    private readonly HashSet<Guid> _open = [];

    /// <summary>Por qué no se ha podido guardar lo último, o <c>null</c>.</summary>
    public string? Problem { get; private set; }

    public bool IsOpen(Access access) => access.End is null && _open.Contains(access.Id);

    /// <returns>Identificador con el que llamar a <see cref="End"/>.</returns>
    public Guid Start(string category, string name, string kind, string address, DateTimeOffset now)
    {
        var id = Guid.NewGuid();
        _open.Add(id);
        Append(new Line(id, Start: now, Category: category, Name: name, Kind: kind, Address: address));
        return id;
    }

    public void End(Guid id, DateTimeOffset now)
    {
        if (_open.Remove(id))
            Append(new Line(id, End: now));
    }

    /// <summary>Del más reciente al más antiguo. Las líneas dañadas se saltan.</summary>
    /// <exception cref="IOException">No se puede leer.</exception>
    public List<Access> Read()
    {
        if (!File.Exists(path))
            return [];
        var entries = new Dictionary<Guid, Access>();
        foreach (var text in File.ReadLines(path))
        {
            Line? line;
            try
            {
                line = JsonSerializer.Deserialize<Line>(text, LineOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            if (line is { Start: { } start })
                entries[line.Id] = new Access(line.Id, start, null, line.Category ?? "", line.Name ?? "", line.Kind ?? "", line.Address ?? "");
            else if (line is { End: { } end } && entries.TryGetValue(line.Id, out var access))
                entries[line.Id] = access with { End = end };
        }

        return [.. entries.Values.OrderByDescending(a => a.Start)];
    }

    /// <summary>Borra todo menos las sesiones abiertas.</summary>
    /// <exception cref="IOException">No se puede escribir.</exception>
    public void Clear()
    {
        var open = Read().Where(IsOpen).OrderBy(a => a.Start).Select(a =>
            JsonSerializer.Serialize(new Line(a.Id, a.Start, null, a.Category, a.Name, a.Kind, a.Address), LineOptions)).ToList();
        File.WriteAllLines(path, open);
    }

    /// <summary>Tiempo con alguna sesión abierta: el que coincide en varias cuenta una sola vez.</summary>
    public static TimeSpan GetTotalTime(IEnumerable<Access> accesses, Func<Access, DateTimeOffset?> getEnd)
    {
        var total = TimeSpan.Zero;
        var covered = DateTimeOffset.MinValue;
        foreach (var access in accesses.OrderBy(a => a.Start))
        {
            if (getEnd(access) is not { } end || end <= covered)
                continue;
            total += end - (access.Start > covered ? access.Start : covered);
            covered = end;
        }

        return total < TimeSpan.Zero ? TimeSpan.Zero : total;
    }

    /// <summary>Tabla para Excel, con el separador que espera en la configuración regional del equipo.</summary>
    public static byte[] ToCsv(IEnumerable<Access> accesses, CultureInfo culture)
    {
        var separator = culture.TextInfo.ListSeparator;
        var text = new StringBuilder();
        AddRow("Inicio", "Fin", "Minutos", "Cliente", "Conexión", "Tipo", "Dirección");
        foreach (var a in accesses)
        {
            AddRow(Format(a.Start), a.End is { } end ? Format(end) : "",
                a.End is { } last ? Math.Round((last - a.Start).TotalMinutes, 1).ToString(culture) : "", a.Category, a.Name, a.Kind, a.Address);
        }

        // Sin la marca inicial, Excel no reconoce los acentos.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];

        static string Format(DateTimeOffset time) => time.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        void AddRow(params string[] cells) => text.Append(string.Join(separator, cells.Select(Quote))).Append("\r\n");

        // Excel ejecutaría como fórmula un nombre que empiece así, y puede venir de una colección ajena.
        static string Quote(string cell) => $"\"{(cell.Length > 0 && cell[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" : "")}{cell.Replace("\"", "\"\"")}\"";
    }

    private void Append(Line line)
    {
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(path, options))
                file.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line, LineOptions) + "\n"));
            Problem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No debe impedir trabajar; la ventana del registro lo explica.
            Problem = ex.Message;
        }
    }

    private sealed record Line(
        Guid Id, DateTimeOffset? Start = null, DateTimeOffset? End = null, string? Category = null, string? Name = null, string? Kind = null,
        string? Address = null);
}
