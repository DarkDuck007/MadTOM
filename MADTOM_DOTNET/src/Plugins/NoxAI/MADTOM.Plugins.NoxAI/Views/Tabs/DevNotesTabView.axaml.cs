using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace MADTOM.Plugins.NoxAI.Views.Tabs;

public partial class DevNotesTabView : UserControl
{
    public static readonly IValueConverter InvertBoolConverter = new InverseBoolValueConverter();

    public DevNotesTabView()
    {
        InitializeComponent();
    }

    private sealed class InverseBoolValueConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool b ? !b : value;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool b ? !b : value;
    }
}
