using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace RemoteConnect.Sessions;

/// <summary>Lo que ocupa una pestaña: la sesión y, con la pantalla dividida, un título para saber cuál es.</summary>
public sealed class SessionView : DockPanel
{
    private readonly Border _header;

    public SessionView(SessionTab tab)
    {
        IsVisible = false;
        var state = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        state.Bind(Shape.FillProperty, new ReflectionBinding(nameof(SessionTab.StateBrush)) { Source = tab });
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Bind(TextBlock.TextProperty, new ReflectionBinding(nameof(SessionTab.Title)) { Source = tab });
        _header = new Border
        {
            IsVisible = false, Padding = new Thickness(8, 3),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { state, title } },
        };
        SetDock(_header, Dock.Top);
        Children.Add(_header);
        Children.Add(Body);
    }

    /// <summary>Donde va la sesión, o el motivo por el que ha terminado.</summary>
    public Panel Body { get; } = new() { Background = Brushes.Black };

    public bool ShowsHeader
    {
        get => _header.IsVisible;
        set => _header.IsVisible = value;
    }

    /// <summary>Es la que se está usando, de las que están a la vista: solo ella puede tomar el teclado.</summary>
    public bool IsActive
    {
        get;
        set
        {
            field = value;
            _header[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(
                value ? "SystemControlHighlightAccentBrush" : "SystemControlBackgroundBaseLowBrush");
            _header[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(
                value ? "SystemControlForegroundChromeWhiteBrush" : "SystemControlForegroundBaseHighBrush");
        }
    } = true;
}
