using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace RemoteConnect.Sessions;

/// <summary>Copia contraseñas sin que se queden en el portapapeles.</summary>
internal static class SecretClipboard
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    /// <summary>Piden al historial del portapapeles de Windows y de KDE que no lo guarden.</summary>
    private static readonly (DataFormat<byte[]> Format, byte[] Value)[] Hints =
    [
        (DataFormat.CreateBytesPlatformFormat("ExcludeClipboardContentFromMonitorProcessing"), [0, 0, 0, 0]),
        (DataFormat.CreateBytesPlatformFormat("CanIncludeInClipboardHistory"), [0, 0, 0, 0]),
        (DataFormat.CreateBytesPlatformFormat("x-kde-passwordManagerHint"), [.. "secret"u8]),
    ];

    private static (IClipboard Clipboard, string Text)? _pending;

    /// <summary>Hay una que todavía no se ha borrado.</summary>
    public static bool IsPending => _pending is not null;

    public static async Task CopyAsync(TopLevel window, string secret)
    {
        if (window.Clipboard is not { } clipboard)
            return;
        var item = DataTransferItem.CreateText(secret);
        foreach (var (format, value) in Hints)
            item.Set(format, value);
        var data = new DataTransfer();
        data.Add(item);
        await clipboard.SetDataAsync(data);
        var copied = (clipboard, secret);
        _pending = copied;
        DispatcherTimer.RunOnce(async () =>
        {
            if (_pending == copied)
                await ClearAsync();
        }, Lifetime);
    }

    /// <summary>La borra, salvo que ya se haya copiado otra cosa.</summary>
    public static async Task ClearAsync()
    {
        if (_pending is not var (clipboard, text))
            return;
        _pending = null;
        if (await clipboard.TryGetTextAsync() == text)
            await clipboard.ClearAsync();
    }
}
