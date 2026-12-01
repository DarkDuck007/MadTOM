using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace MADTOM.PluginContracts.Controls;

/// <summary>Fits an image to the preview viewport and provides scrollable magnification.</summary>
public sealed class ZoomableImageViewer : UserControl
{
    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<ZoomableImageViewer, IImage?>(nameof(Source));

    private readonly Image _image;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _zoomLabel;
    private double _zoom = 1;

    public IImage? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public ZoomableImageViewer()
    {
        _image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _image,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        _scroll.SizeChanged += (_, _) => UpdateSize();
        _scroll.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        _zoomLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 5),
            Children =
            {
                ZoomButton("−", "Zoom out", () => SetZoom(_zoom / 1.25)),
                _zoomLabel,
                ZoomButton("+", "Zoom in", () => SetZoom(_zoom * 1.25)),
                ZoomButton("Fit", "Fit image to preview", () => SetZoom(1))
            }
        };
        Grid.SetRow(_scroll, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { toolbar, _scroll } };
        SetZoom(1);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SourceProperty) return;
        _image.Source = Source;
        if (change.OldValue is not IImage || Source == null) SetZoom(1);
        else UpdateSize();
    }

    private static Button ZoomButton(string content, string name, Action action)
    {
        var button = new Button { Content = content, Padding = new Thickness(9, 3) };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Source == null || e.Delta.Y == 0) return;
        SetZoom(_zoom * Math.Pow(1.25, e.Delta.Y));
        e.Handled = true;
    }

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 0.25, 8);
        _zoomLabel.Text = $"{_zoom:P0}";
        if (_zoom == 1) _scroll.Offset = default;
        UpdateSize();
    }

    private void UpdateSize()
    {
        if (Source is not { } image || image.Size.Width <= 0 || image.Size.Height <= 0 ||
            _scroll.Bounds.Width <= 0 || _scroll.Bounds.Height <= 0) return;
        double fit = Math.Min(_scroll.Bounds.Width / image.Size.Width, _scroll.Bounds.Height / image.Size.Height);
        _image.Width = image.Size.Width * fit * _zoom;
        _image.Height = image.Size.Height * fit * _zoom;
    }
}
