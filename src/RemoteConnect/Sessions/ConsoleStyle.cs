using Avalonia;
using Avalonia.Media;

namespace RemoteConnect.Sessions;

/// <summary>Letra y colores de todas las consolas SSH.</summary>
public sealed class ConsoleStyle
{
    private const double DefaultFontSize = 14;
    private const double MinFontSize = 8;
    private const double MaxFontSize = 36;

    /// <summary>
    /// Los 16 colores básicos. El terminal usa el primero como fondo y el último como texto normal. El azul habitual no
    /// se lee sobre negro.
    /// </summary>
    private static readonly (string Name, string[] Colors)[] Palettes =
    [
        ("Oscuro", ["#000000", "#C50F1F", "#13A10E", "#C19C00", "#3B78FF", "#B4009E", "#3A96DD", "#CCCCCC",
            "#767676", "#E74856", "#16C60C", "#F9F1A5", "#6CA0FF", "#D670D6", "#61D6D6", "#F2F2F2"]),
        ("Gris", ["#282C34", "#E06C75", "#98C379", "#D19A66", "#61AFEF", "#C678DD", "#56B6C2", "#ABB2BF",
            "#7F8796", "#F0868F", "#B2D69A", "#E5C07B", "#82C4F8", "#D9A0E8", "#7FD1DB", "#DCDFE4"]),
        ("Azul", ["#012456", "#FF6B70", "#4EE06A", "#E6C84C", "#7FB4FF", "#E08CF0", "#55D6E0", "#CCCCCC",
            "#8C9BB5", "#FF9196", "#86F29A", "#FFF29A", "#A9CCFF", "#F0B4FA", "#96F0F5", "#EEEDF0"]),
        ("Claro", ["#FFFFFF", "#B3001B", "#0B6E0B", "#7A5B00", "#0B4FC4", "#8A0F8A", "#006A80", "#4D4D4D",
            "#6E6E6E", "#C4162C", "#0E7A0E", "#8A6700", "#1F5FD6", "#A01FA0", "#007A94", "#1A1A1A"]),
    ];

    /// <param name="colors">Uno de <see cref="ColorNames"/>; otro vale como el primero.</param>
    public ConsoleStyle(double fontSize = DefaultFontSize, string colors = "")
    {
        FontSize = Math.Clamp(fontSize, MinFontSize, MaxFontSize);
        ApplyColors(colors);
    }

    public event Action? Changed;

    public static IEnumerable<string> ColorNames => Palettes.Select(p => p.Name);

    public double FontSize { get; private set; }

    public string Colors { get; private set; } = "";

    /// <param name="steps">Puntos que aumentar; <c>null</c> para volver al tamaño inicial.</param>
    public void ChangeFontSize(int? steps)
    {
        FontSize = steps is { } s ? Math.Clamp(FontSize + s, MinFontSize, MaxFontSize) : DefaultFontSize;
        Changed?.Invoke();
    }

    public void ChangeColors(string name)
    {
        ApplyColors(name);
        Changed?.Invoke();
    }

    private void ApplyColors(string name)
    {
        var palette = Palettes.FirstOrDefault(p => p.Name == name, Palettes[0]);
        Colors = palette.Name;
        var resources = Application.Current!.Resources;
        for (var i = 0; i < palette.Colors.Length; i++)
        {
            var color = Color.Parse(palette.Colors[i]);
            var key = $"SvcSystems.UI.TerminalColor{i}";
            // Se cambia el mismo pincel: el terminal los conserva en el texto que ya ha dibujado.
            if (resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
                brush.Color = color;
            else
                resources[key] = new SolidColorBrush(color);
        }
    }
}
