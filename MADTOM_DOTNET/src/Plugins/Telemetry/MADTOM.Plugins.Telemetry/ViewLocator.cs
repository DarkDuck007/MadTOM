using System;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using MadTOM.ViewModels;
using MadTOM.Views;
using MadTOM.Views.Fleet;
using MadTOM.Views.HostDetail;
using MadTOM.Views.Radar;

namespace MadTOM;

public class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        if (param is null)
            return null;

        // Direct strongly-typed mappings (fast, trim-safe, zero reflection failure)
        return param switch
        {
            FleetViewModel vm => new FleetView { DataContext = vm },
            HostDetailViewModel vm => new HostDetailView { DataContext = vm },
            GlobalRadarViewModel vm => new GlobalRadarView { DataContext = vm },
            HeaderViewModel vm => new HeaderView { DataContext = vm },
            SidebarViewModel vm => new SidebarView { DataContext = vm },
            _ => new TextBlock { Text = "View Not Found: " + param.GetType().Name.Replace("ViewModel", "View", StringComparison.Ordinal) }
        };
    }

    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }
}
