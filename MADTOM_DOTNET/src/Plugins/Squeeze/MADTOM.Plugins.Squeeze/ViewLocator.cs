using System;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using SQUEEZE.ViewModels;
using SQUEEZE.Views;

namespace SQUEEZE;

/// <summary>
/// Given a view model, returns the corresponding view if possible.
/// </summary>
public class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        if (param is null)
            return null;

        return param is MainViewModel vm
            ? new MainView { DataContext = vm }
            : new TextBlock { Text = "Not Found: " + param.GetType().FullName!.Replace("ViewModel", "View", StringComparison.Ordinal) };
    }

    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }
}
