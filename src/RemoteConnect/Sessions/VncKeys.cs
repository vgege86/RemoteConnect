using Avalonia.Input;

namespace RemoteConnect.Sessions;

/// <summary>Traducción de teclas a los códigos de X11 (keysyms) que usa VNC.</summary>
internal static class VncKeys
{
    public const uint LeftControl = 0xFFE3;

    /// <summary>Teclas que no escriben texto; 0 si no es una de ellas.</summary>
    public static uint FromSpecial(Key key) => key switch
    {
        >= Key.F1 and <= Key.F24 => 0xFFBE + (uint)(key - Key.F1),
        Key.Back => 0xFF08,
        Key.Tab => 0xFF09,
        Key.Enter => 0xFF0D,
        Key.Pause => 0xFF13,
        Key.Scroll => 0xFF14,
        Key.Escape => 0xFF1B,
        Key.Home => 0xFF50,
        Key.Left => 0xFF51,
        Key.Up => 0xFF52,
        Key.Right => 0xFF53,
        Key.Down => 0xFF54,
        Key.PageUp => 0xFF55,
        Key.PageDown => 0xFF56,
        Key.End => 0xFF57,
        Key.PrintScreen => 0xFF61,
        Key.Insert => 0xFF63,
        Key.Apps => 0xFF67,
        Key.NumLock => 0xFF7F,
        Key.LeftShift => 0xFFE1,
        Key.RightShift => 0xFFE2,
        Key.LeftCtrl => LeftControl,
        Key.RightCtrl => 0xFFE4,
        Key.CapsLock => 0xFFE5,
        Key.LeftAlt => 0xFFE9,
        Key.LWin => 0xFFEB,
        Key.RWin => 0xFFEC,
        Key.Delete => 0xFFFF,
        _ => 0,
    };

    public static uint FromCharacter(int codePoint) =>
        codePoint is >= 0x20 and <= 0x7E or >= 0xA0 and <= 0xFF ? (uint)codePoint : 0x01000000 | (uint)codePoint;

    /// <summary>Tecla de un atajo como Ctrl+C, donde el sistema no da texto o da un carácter de control.</summary>
    public static uint FromShortcut(KeyEventArgs e)
    {
        if (e.KeySymbol is { Length: > 0 } symbol && !char.IsControl(symbol, 0))
            return FromCharacter(char.ConvertToUtf32(symbol, 0));
        return e.Key switch
        {
            >= Key.A and <= Key.Z => (uint)('a' + (e.Key - Key.A)),
            >= Key.D0 and <= Key.D9 => (uint)('0' + (e.Key - Key.D0)),
            Key.Space => ' ',
            _ => 0,
        };
    }
}
