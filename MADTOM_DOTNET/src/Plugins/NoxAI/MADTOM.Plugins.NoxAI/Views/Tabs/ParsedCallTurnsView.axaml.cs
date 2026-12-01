using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MADTOM.Plugins.NoxAI.ViewModels;

namespace MADTOM.Plugins.NoxAI.Views.Tabs;

public partial class ParsedCallTurnsView : UserControl
{
    public ParsedCallTurnsView() => InitializeComponent();

    private void OnPreviewImage(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RawApiCallImageItem image })
            this.FindAncestorOfType<RawLogsApiTabView>()?.OpenImagePreview(image);
    }
}
