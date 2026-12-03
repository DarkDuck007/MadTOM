using System;
using Avalonia.Controls;
using MADTOM.Plugins.NoxAI.ViewModels;

namespace MADTOM.Plugins.NoxAI.Views.Tabs;

public partial class ModerationTabView : UserControl
{
    public ModerationTabView()
    {
        InitializeComponent();
    }

    private void OnAutonomySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not ModerationTabViewModel vm) return;
        if (sender is not ComboBox combo) return;
        if (combo.SelectedItem is not string selected || string.IsNullOrWhiteSpace(selected)) return;
        if (vm.SelectedChat == null) return;
        if (string.Equals(selected, vm.SelectedChat.Autonomy, StringComparison.Ordinal)) return;

        _ = vm.SetAutonomyAsync(selected);
    }
}
